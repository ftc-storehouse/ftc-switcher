using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FtcSwitcher.Voice;

internal sealed record LocalAiServiceProbeResult(
    bool T20Online,
    bool VoiceOnline,
    string KokoroZhVoice,
    string WhisperModel);

internal sealed record LocalAiReactionResult(
    string Motion,
    string Emotion,
    string Reply);

internal enum VoiceInteractionOutcomeKind
{
    Completed = 0,
    StartedRecording = 1,
    BlockedByMeetingMode = 2,
    VoiceServiceOffline = 3,
    MicOpenFailed = 4,
    AudioTooShort = 5,
    EmptyTranscript = 6,
    CancelledOrStale = 7,
    ExplicitStopCancelled = 8,
    MaxDurationAutoStopped = 9,
    Ignored = 10
}

internal sealed record VoiceInteractionOutcome(
    VoiceInteractionOutcomeKind Kind,
    string? RecognizedText = null,
    string? Motion = null,
    string? Emotion = null,
    string? Reply = null,
    string? Message = null);

/// <summary>
/// Dependency boundary for <see cref="PlaygroundVoiceInteractionController"/> so production WinForms UI
/// and offline regression tests (fake microphone + delayed mock responses) execute the exact same state machine.
/// </summary>
internal interface IPlaygroundVoiceBackend
{
    Task<LocalAiServiceProbeResult> ProbeServicesAsync(CancellationToken ct);
    Task<string?> TranscribeAsync(byte[] wavBytes, string whisperModel, CancellationToken ct);
    Task<LocalAiReactionResult?> QueryReactionAsync(string userText, CancellationToken ct);
    Task<byte[]?> SynthesizeTtsAsync(string replyText, string kokoroVoice, CancellationToken ct);
    Task PlaySpeechWithLipSyncAsync(byte[] wavBytes, Func<bool> shouldContinue, CancellationToken ct);
    void StopSpeechPlayback();
    Task SendStageMotionAsync(string motionId, string emotion, string logMessage, CancellationToken ct);
    Task SendStageCancelAsync(string reason, CancellationToken ct);
    void OnServiceStatusUpdated(LocalAiServiceProbeResult probe);
    void OnTranscriptRecognized(string text, long asrElapsedMs);
    void OnReplyStatusUpdated(string text);
    void OnLogMessage(string text);
    void OnRecordingUiStateChanged(bool isRecording, bool isTranscribing);
}

/// <summary>
/// Epoch-guarded voice &amp; AI interaction controller for the AETHER interactive playground.
/// Guarantees:
/// 1. F2 release, window focus loss, meeting mode, and explicit cancel invalidate ALL pending probe /
///    ASR / LLM / TTS / playback tasks via monotonic epoch + CTS (zero late mic open, zero late audio/motion).
/// 2. Recording is strictly forbidden while in meeting mode.
/// 3. Explicit stop intents ("停止", "停止停止", "别动", etc.) intercept BEFORE the LLM &amp; heuristic fallback,
///    cancelling performance and audio immediately without ever falling back to <c>wave_hello</c>.
/// 4. Integrates with <see cref="WinMmMicrophoneRecorder"/>'s true 30-second hardware close callback.
/// </summary>
internal sealed class PlaygroundVoiceInteractionController : IDisposable
{
    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex StripPunctuationAndSpaceRx = new(
        @"[\s\p{P}\p{S}]+",
        RegexOptions.Compiled, RxTimeout);

    private static readonly Regex PolitePrefixRx = new(
        @"^(?:请你|请|帮我|给我|先|快|赶紧|马上|立刻|全部|都)+",
        RegexOptions.Compiled, RxTimeout);

    private static readonly Regex TrailingParticleRx = new(
        @"(?:吧|呀|啊|了|哦|啦|呗|哈|嘛)+$",
        RegexOptions.Compiled, RxTimeout);

    private static readonly Regex RepeatedExplicitStopAtomsRx = new(
        @"^(?:停止演出|停止动作|停止播放|停止播报|取消演出|取消动作|停止|停下来|停一下|停下|不要动|不许动|别动了|别动|定住|站住|闭嘴|不要说话|别说话|别说了|别说|安静点|安静一下|安静|静音|消音|取消|打断|停|shutup|stop|cancel|halt|quiet|freeze)+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RxTimeout);

    private readonly WinMmMicrophoneRecorder _recorder;
    private readonly IPlaygroundVoiceBackend _backend;
    private readonly object _stateGate = new();

    private CancellationTokenSource? _activeOpCts;
    private long _epoch;
    private bool _inMeetingMode;
    private bool _f2Held;
    private bool _isMuted;
    private bool _t20Online;
    private bool _voiceOnline;
    private string _kokoroZhVoice = "zf_xiaoxiao";
    private string _whisperModel = "faster-whisper-small";
    private bool _disposed;

    public PlaygroundVoiceInteractionController(
        WinMmMicrophoneRecorder recorder,
        IPlaygroundVoiceBackend backend)
    {
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _recorder.MaxDurationAutoStopped += HandleMaxDurationAutoStopped;
    }

    public long CurrentEpoch => Volatile.Read(ref _epoch);
    public bool IsInMeetingMode => Volatile.Read(ref _inMeetingMode);
    public bool IsRecording => _recorder.IsRecording;
    public bool IsHardwareHandleOpen => _recorder.IsHardwareHandleOpen;
    public bool IsF2Held => Volatile.Read(ref _f2Held);
    public bool IsT20Online => Volatile.Read(ref _t20Online);
    public bool IsVoiceOnline => Volatile.Read(ref _voiceOnline);
    public string KokoroZhVoice => _kokoroZhVoice;
    public string WhisperModel => _whisperModel;

    public void SetMuted(bool muted)
    {
        Volatile.Write(ref _isMuted, muted);
        if (muted)
            _backend.StopSpeechPlayback();
    }

    /// <summary>
    /// Classifies unambiguous user stop commands BEFORE calling any LLM or heuristic fallback.
    /// Matches single and repeated forms such as "停止", "停止停止", "别动", "别动了", "停下来", "闭嘴", "取消", "stop".
    /// </summary>
    public static bool IsExplicitStopIntent(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return false;

        string compact = StripPunctuationAndSpaceRx.Replace(rawText.Trim(), string.Empty).ToLowerInvariant();
        if (string.IsNullOrEmpty(compact) || compact.Length > 32) return false;

        if (RepeatedExplicitStopAtomsRx.IsMatch(compact))
            return true;

        string trimmed = PolitePrefixRx.Replace(compact, string.Empty);
        trimmed = TrailingParticleRx.Replace(trimmed, string.Empty);
        if (!string.IsNullOrEmpty(trimmed) && RepeatedExplicitStopAtomsRx.IsMatch(trimmed))
            return true;

        return false;
    }

    /// <summary>
    /// Heuristic fallback used only when local T-20 is offline AND the input is NOT an explicit stop intent.
    /// </summary>
    public static LocalAiReactionResult HeuristicFallbackReaction(string text)
    {
        if (text.Contains("破晓") || text.Contains("大招") || text.Contains("奥义") || text.Contains("拔刀"))
            return new("dawn_r", "excited", "晨光落羽，一羽破晓！");
        if (text.Contains("连击") || text.Contains("砍") || text.Contains("斩"))
            return new("dawn_q", "focused", "看招，掠羽连斩！");
        if (text.Contains("跳") || text.Contains("棒") || text.Contains("开心") || text.Contains("耶"))
            return new("happy_jump", "happy", "太棒啦，继续冲鸭！");
        if (text.Contains("舞") || text.Contains("音乐") || text.Contains("摇"))
            return new("dance_groove", "happy", "跟着节拍动起来！");
        if (text.Contains("坐") || text.Contains("歇") || text.Contains("休息"))
            return new("sit_edge", "relaxed", "好呀，我先坐窗沿晃晃腿～");
        if (text.Contains("想") || text.Contains("思考") || text.Contains("bug"))
            return new("thinking_chin", "focused", "唔，让我仔细想想怎么解…");
        if (text.Contains("转") || text.Contains("帅"))
            return new("spin_hero", "excited", "华丽转身定势！");
        return new("wave_hello", "happy", "嗨！今天也一起轻松写代码吧～");
    }

    public async Task<LocalAiServiceProbeResult> RefreshLocalServicesAsync(CancellationToken ct = default)
    {
        var probe = await _backend.ProbeServicesAsync(ct).ConfigureAwait(false);
        ApplyProbeResult(probe);
        return probe;
    }

    public Task<VoiceInteractionOutcome> ToggleRecordingAsync(uint deviceId, string? deviceLabel = null)
    {
        if (_recorder.IsRecording)
            return StopRecordingAndProcessAsync();
        return StartRecordingAsync(deviceId, deviceLabel, requireF2Hold: false);
    }

    public Task<VoiceInteractionOutcome> OnF2KeyDownAsync(uint deviceId, string? deviceLabel = null)
    {
        if (_disposed) return Task.FromResult(new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale));
        if (Volatile.Read(ref _inMeetingMode))
        {
            _backend.OnReplyStatusUpdated("会议隐身期间严禁开启麦克风录音。");
            _backend.OnLogMessage("会议模式中已拦截 F2 语音录音请求。");
            return Task.FromResult(new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.BlockedByMeetingMode, Message: "会议模式禁止录音"));
        }

        lock (_stateGate)
        {
            if (_f2Held || _recorder.IsRecording)
                return Task.FromResult(new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.Ignored));
            _f2Held = true;
        }

        return StartRecordingAsync(deviceId, deviceLabel, requireF2Hold: true);
    }

    public Task<VoiceInteractionOutcome> OnF2KeyUpAsync()
    {
        bool wasHeld;
        lock (_stateGate)
        {
            wasHeld = _f2Held;
            _f2Held = false;
        }

        if (!wasHeld)
            return Task.FromResult(new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.Ignored));

        if (_recorder.IsRecording)
            return StopRecordingAndProcessAsync();

        // F2 released while probe was still awaiting: invalidate epoch immediately so mic NEVER opens late!
        InvalidateActiveOperations("f2_released_before_mic_open", clearF2Hold: true);
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
        _backend.OnLogMessage("F2 在探测完成前已松开，已取消开麦。");
        return Task.FromResult(new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "F2 松开取消等待中的开麦"));
    }

    /// <summary>
    /// Window focus loss (Deactivate): immediately cancels pending probe, active recording, ASR, LLM, and speech playback.
    /// </summary>
    public void OnFocusLost()
    {
        InvalidateActiveOperations("focus_lost", clearF2Hold: true);
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
        _backend.OnLogMessage("窗口失焦，已立即停止录音并使在途语音/AI 响应失效。");
    }

    /// <summary>
    /// Enters or exits meeting mode. Entering immediately closes mic, cancels all in-flight async work, and stops speech.
    /// Exiting NEVER replays any cancelled operations or auto-opens the mic.
    /// </summary>
    public void SetMeetingMode(bool active)
    {
        Volatile.Write(ref _inMeetingMode, active);
        if (active)
        {
            InvalidateActiveOperations("meeting_mode", clearF2Hold: true);
            _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
            _backend.OnReplyStatusUpdated("会议隐身中：已停止一切录音与播报，且禁止开启麦克风。");
        }
    }

    /// <summary>
    /// Explicit user cancel (Cancel button or teardown): invalidates all pending async work, closes mic, stops speech,
    /// and optionally sends <c>cancel: true</c> to StageHost.
    /// </summary>
    public async Task CancelAllAsync(bool cancelStage = true, string reason = "user_cancel")
    {
        InvalidateActiveOperations(reason, clearF2Hold: true);
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
        if (cancelStage)
        {
            try { await _backend.SendStageCancelAsync(reason, CancellationToken.None).ConfigureAwait(false); } catch { }
        }
    }

    public async Task<VoiceInteractionOutcome> StartRecordingAsync(
        uint deviceId,
        string? deviceLabel = null,
        bool requireF2Hold = false)
    {
        if (_disposed)
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);

        if (Volatile.Read(ref _inMeetingMode))
        {
            if (requireF2Hold) Volatile.Write(ref _f2Held, false);
            _backend.OnReplyStatusUpdated("会议隐身期间严禁开启麦克风录音。");
            _backend.OnLogMessage("会议模式中已拦截录音请求（0 开麦）。");
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.BlockedByMeetingMode, Message: "会议模式禁止录音");
        }

        if (_recorder.IsRecording)
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.Ignored);

        long myEpoch = BeginNewOperation(out CancellationToken ct, clearF2Hold: !requireF2Hold);
        // Real barge-in: immediately interrupt ongoing TTS playback before probing or opening mic
        _backend.StopSpeechPlayback();

        if (!Volatile.Read(ref _voiceOnline))
        {
            try
            {
                var probe = await _backend.ProbeServicesAsync(ct).ConfigureAwait(false);
                if (!IsEpochStillValid(myEpoch, ct, requireF2Hold))
                    return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "探测返回前已取消/松开/失焦/进入会议");
                ApplyProbeResult(probe);
            }
            catch (OperationCanceledException)
            {
                return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "探测已取消");
            }
            catch
            {
                if (!IsEpochStillValid(myEpoch, ct, requireF2Hold))
                    return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);
            }
        }

        // Strict re-check right before touching hardware!
        if (!IsEpochStillValid(myEpoch, ct, requireF2Hold))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "开麦前状态已失效，禁止晚开麦");

        if (!Volatile.Read(ref _voiceOnline))
        {
            if (requireF2Hold) Volatile.Write(ref _f2Held, false);
            _backend.OnReplyStatusUpdated("本地语音服务 127.0.0.1:8191 未启动：离线 Whisper 语音识别不可用（可先启动本地服务或直接打字）。");
            _backend.OnLogMessage("语音输入需要本机 127.0.0.1:8191 语音服务在线。");
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.VoiceServiceOffline);
        }

        if (!_recorder.TryStart(deviceId, onLevel: null, out string? err))
        {
            if (requireF2Hold) Volatile.Write(ref _f2Held, false);
            string msg = err ?? "打开麦克风失败，请切换麦克风设备或检查 Windows 麦克风权限。";
            _backend.OnReplyStatusUpdated(msg);
            _backend.OnLogMessage(msg);
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.MicOpenFailed, Message: msg);
        }

        // Double-check race: if invalidated concurrently while TryStart was executing, close immediately!
        if (!IsEpochStillValid(myEpoch, ct, requireF2Hold))
        {
            _recorder.Cancel();
            _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "开麦并发失效，已立即关闭麦克风");
        }

        _backend.OnRecordingUiStateChanged(isRecording: true, isTranscribing: false);
        _backend.OnReplyStatusUpdated("🎙 正在聆听你的声音… 说完后再点一次按钮（或松开 F2）即可离线识别并联动动作。");
        _backend.OnLogMessage($"已开启按需录音（设备={deviceLabel ?? deviceId.ToString()} · 30秒上限真关闭 · 零后台常驻）。");
        return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.StartedRecording);
    }

    public async Task<VoiceInteractionOutcome> StopRecordingAndProcessAsync()
    {
        if (_disposed)
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);

        if (!_recorder.IsRecording)
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.Ignored);

        var rec = _recorder.StopAndBuildWav();
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);

        if (Volatile.Read(ref _inMeetingMode))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.BlockedByMeetingMode);

        if (!rec.HasAudio || rec.DurationSec < 0.22)
        {
            _backend.OnReplyStatusUpdated("录音时间太短（< 0.25 秒），请说完整一句再停止。");
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.AudioTooShort);
        }

        long myEpoch = BeginNewOperation(out CancellationToken ct, clearF2Hold: true);
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: true);
        _backend.OnReplyStatusUpdated($"🎙 录音完成（{rec.DurationSec:F1}s），正在调用本地 127.0.0.1:8191 Faster-Whisper 转文字…");

        string? recognizedText;
        long asrMs;
        try
        {
            var sw = Stopwatch.StartNew();
            recognizedText = await _backend.TranscribeAsync(rec.WavBytes, _whisperModel, ct).ConfigureAwait(false);
            asrMs = sw.ElapsedMilliseconds;
        }
        catch (OperationCanceledException)
        {
            _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "语音识别已取消");
        }
        catch
        {
            recognizedText = null;
            asrMs = 0;
        }
        finally
        {
            if (IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
                _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
        }

        if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "识别回包晚于取消/失焦/会议隐藏，已丢弃");

        recognizedText = (recognizedText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(recognizedText))
        {
            _backend.OnReplyStatusUpdated($"🎙 未识别到清晰语音（录音 {rec.DurationSec:F1}s · 峰值 {rec.PeakLevel:P0}），可切换上方麦克风设备重试。");
            _backend.OnLogMessage("Whisper 未检测到有效人声，请确认麦克风未静音或切换正确设备。");
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.EmptyTranscript);
        }

        _backend.OnTranscriptRecognized(recognizedText, asrMs);
        return await ProcessUserUtteranceCoreAsync(recognizedText, $"🎙「{recognizedText}」({asrMs}ms) → ", myEpoch, ct).ConfigureAwait(false);
    }

    public async Task<VoiceInteractionOutcome> SubmitTextAsync(string? rawText)
    {
        if (_disposed)
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);

        string text = (rawText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.Ignored);

        // Explicit stop intent always works immediately, even before creating an AI turn!
        if (IsExplicitStopIntent(text))
            return await HandleExplicitStopIntentAsync(text, prefix: null).ConfigureAwait(false);

        if (Volatile.Read(ref _inMeetingMode))
        {
            _backend.OnReplyStatusUpdated("会议隐身期间已暂停伴侣演出与播报。");
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.BlockedByMeetingMode);
        }

        long myEpoch = BeginNewOperation(out CancellationToken ct, clearF2Hold: true);
        _backend.StopSpeechPlayback();
        return await ProcessUserUtteranceCoreAsync(text, prefix: null, myEpoch, ct).ConfigureAwait(false);
    }

    private async Task<VoiceInteractionOutcome> ProcessUserUtteranceCoreAsync(
        string text,
        string? prefix,
        long myEpoch,
        CancellationToken ct)
    {
        // CRITICAL: Explicit stop intents MUST intercept strictly BEFORE calling LLM or heuristic fallback!
        if (IsExplicitStopIntent(text))
            return await HandleExplicitStopIntentAsync(text, prefix).ConfigureAwait(false);

        if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);

        _backend.OnReplyStatusUpdated($"{prefix}思考中…（调用本地 127.0.0.1 服务）");

        var sw = Stopwatch.StartNew();
        LocalAiReactionResult? reaction = null;
        string source = "离线规则";

        if (Volatile.Read(ref _t20Online))
        {
            try
            {
                reaction = await _backend.QueryReactionAsync(text, ct).ConfigureAwait(false);
                if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
                    return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "AI 回包晚于取消/失焦/会议隐藏，已丢弃");

                if (reaction is not null)
                    source = $"本地 Qwen3 ({sw.ElapsedMilliseconds}ms)";
            }
            catch (OperationCanceledException)
            {
                return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "AI 请求已取消");
            }
            catch
            {
                if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
                    return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);
            }
        }

        reaction ??= HeuristicFallbackReaction(text);

        if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "动作下发前已失效，已丢弃");

        _backend.OnReplyStatusUpdated($"{prefix}[{source} · 动作={reaction.Motion} · 表情={reaction.Emotion}] {reaction.Reply}");

        try
        {
            await _backend.SendStageMotionAsync(
                reaction.Motion,
                reaction.Emotion,
                $"伴侣回应（{source}）：已执行 {reaction.Motion} + {reaction.Emotion}",
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);
        }

        if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false))
            return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);

        if (Volatile.Read(ref _voiceOnline) && !Volatile.Read(ref _isMuted) && !string.IsNullOrWhiteSpace(reaction.Reply))
        {
            byte[]? wavBytes = null;
            try
            {
                wavBytes = await _backend.SynthesizeTtsAsync(reaction.Reply, _kokoroZhVoice, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "TTS 合成已取消");
            }
            catch
            {
                wavBytes = null;
            }

            // Re-verify epoch + meeting + mute strictly AFTER delayed TTS response arrives!
            if (!IsEpochStillValid(myEpoch, ct, requireF2Hold: false) || Volatile.Read(ref _isMuted))
                return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale, Message: "TTS 晚到回包已被拦截，禁止继续播报");

            if (wavBytes is { Length: >= 44 })
            {
                try
                {
                    await _backend.PlaySpeechWithLipSyncAsync(
                        wavBytes,
                        () => IsEpochStillValid(myEpoch, ct, requireF2Hold: false) && !Volatile.Read(ref _isMuted),
                        ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _backend.StopSpeechPlayback();
                    return new VoiceInteractionOutcome(VoiceInteractionOutcomeKind.CancelledOrStale);
                }
            }
        }

        return new VoiceInteractionOutcome(
            VoiceInteractionOutcomeKind.Completed,
            RecognizedText: text,
            Motion: reaction.Motion,
            Emotion: reaction.Emotion,
            Reply: reaction.Reply);
    }

    private async Task<VoiceInteractionOutcome> HandleExplicitStopIntentAsync(string matchedText, string? prefix)
    {
        // Invalidate everything, stop mic and playback immediately, and send cancel:true to stage (never wave_hello, never call LLM/TTS!)
        InvalidateActiveOperations("explicit_stop_intent", clearF2Hold: true);
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
        try
        {
            await _backend.SendStageCancelAsync($"explicit_stop:{matchedText}", CancellationToken.None).ConfigureAwait(false);
        }
        catch { }

        string msg = $"{prefix}已识别停止指令（「{matchedText}」）：已立即取消演出与全部语音播报。";
        _backend.OnReplyStatusUpdated(msg);
        _backend.OnLogMessage($"明确停止意图命中（「{matchedText}」），已前置拦截并取消演出与声音。");
        return new VoiceInteractionOutcome(
            VoiceInteractionOutcomeKind.ExplicitStopCancelled,
            RecognizedText: matchedText,
            Message: msg);
    }

    private void HandleMaxDurationAutoStopped(MicRecordingResult result)
    {
        // Hardware handle is already genuinely closed by WinMmMicrophoneRecorder before this callback fires!
        InvalidateActiveOperations("max_duration_30s", clearF2Hold: true);
        _backend.OnRecordingUiStateChanged(isRecording: false, isTranscribing: false);
        _backend.OnReplyStatusUpdated($"已达 {_recorder.MaxRecordSeconds} 秒录音上限，已自动关闭麦克风并释放设备。");
        _backend.OnLogMessage($"麦克风达到 {_recorder.MaxRecordSeconds} 秒安全上限，硬件句柄已关闭。");
    }

    private void ApplyProbeResult(LocalAiServiceProbeResult probe)
    {
        Volatile.Write(ref _t20Online, probe.T20Online);
        Volatile.Write(ref _voiceOnline, probe.VoiceOnline);
        if (!string.IsNullOrWhiteSpace(probe.KokoroZhVoice)) _kokoroZhVoice = probe.KokoroZhVoice;
        if (!string.IsNullOrWhiteSpace(probe.WhisperModel)) _whisperModel = probe.WhisperModel;
        _backend.OnServiceStatusUpdated(probe);
    }

    private long BeginNewOperation(out CancellationToken ct, bool clearF2Hold)
    {
        lock (_stateGate)
        {
            if (clearF2Hold) _f2Held = false;
            long nextEpoch = Interlocked.Increment(ref _epoch);
            try { _activeOpCts?.Cancel(); } catch { }
            try { _activeOpCts?.Dispose(); } catch { }
            _activeOpCts = new CancellationTokenSource();
            ct = _activeOpCts.Token;
            return nextEpoch;
        }
    }

    private void InvalidateActiveOperations(string reason, bool clearF2Hold)
    {
        _ = reason;
        CancellationTokenSource? oldCts;
        lock (_stateGate)
        {
            if (clearF2Hold) _f2Held = false;
            Interlocked.Increment(ref _epoch);
            oldCts = _activeOpCts;
            _activeOpCts = null;
        }

        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        try { _recorder.Cancel(); } catch { }
        try { _backend.StopSpeechPlayback(); } catch { }
    }

    private bool IsEpochStillValid(long expectedEpoch, CancellationToken ct, bool requireF2Hold)
    {
        if (_disposed || ct.IsCancellationRequested) return false;
        if (Volatile.Read(ref _epoch) != expectedEpoch) return false;
        if (Volatile.Read(ref _inMeetingMode)) return false;
        if (requireF2Hold && !Volatile.Read(ref _f2Held)) return false;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _recorder.MaxDurationAutoStopped -= HandleMaxDurationAutoStopped;
        InvalidateActiveOperations("dispose", clearF2Hold: true);
    }
}
