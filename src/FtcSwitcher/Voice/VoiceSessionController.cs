using System.Diagnostics;

namespace FtcSwitcher.Voice;

/// <summary>
/// High-resolution monotonic clock abstraction so barge-in and reply latency tests run deterministically.
/// </summary>
internal interface IVoiceClock
{
    long NowMicroseconds { get; }
}

internal sealed class StopwatchVoiceClock : IVoiceClock
{
    public static StopwatchVoiceClock Instance { get; } = new();

    public long NowMicroseconds =>
        (long)(((Int128)Stopwatch.GetTimestamp() * 1_000_000) / Stopwatch.Frequency);
}

/// <summary>
/// Voice capture trigger mode. Per Project AETHER 00 §6, push-to-talk is the default preferred mode;
/// hands-free is optional and remains gated by acoustic quality and user intent.
/// </summary>
internal enum VoiceInputMode
{
    PushToTalk = 0,
    HandsFree = 1
}

/// <summary>
/// Explicit voice pipeline lifecycle state machine.
/// </summary>
internal enum VoiceSessionState
{
    Disabled = 0,
    Idle = 1,
    Listening = 2,
    Thinking = 3,
    Speaking = 4,
    TextFallback = 5,
    Muted = 6
}

internal enum VoiceAudioOutputKind
{
    Headphones = 0,
    Speakers = 1
}

internal enum VoiceAcousticEnvironment
{
    Quiet = 0,
    Noisy = 1
}

/// <summary>
/// One of the four required measurement quadrants: Headphones/Speakers × Quiet/Noisy (03 §line 85).
/// </summary>
internal readonly record struct VoiceAcousticQuadrant(
    VoiceAudioOutputKind Output,
    VoiceAcousticEnvironment Environment)
{
    public static readonly VoiceAcousticQuadrant HeadphonesQuiet =
        new(VoiceAudioOutputKind.Headphones, VoiceAcousticEnvironment.Quiet);

    public static readonly VoiceAcousticQuadrant HeadphonesNoisy =
        new(VoiceAudioOutputKind.Headphones, VoiceAcousticEnvironment.Noisy);

    public static readonly VoiceAcousticQuadrant SpeakersQuiet =
        new(VoiceAudioOutputKind.Speakers, VoiceAcousticEnvironment.Quiet);

    public static readonly VoiceAcousticQuadrant SpeakersNoisy =
        new(VoiceAudioOutputKind.Speakers, VoiceAcousticEnvironment.Noisy);

    public static readonly IReadOnlyList<VoiceAcousticQuadrant> All =
    [
        HeadphonesQuiet,
        HeadphonesNoisy,
        SpeakersQuiet,
        SpeakersNoisy
    ];

    public override string ToString() => $"{Output}/{Environment}";
}

internal enum VoiceFallbackReason
{
    None = 0,
    ExplicitStop = 1,
    Muted = 2,
    MeetingMode = 3,
    NoMicrophone = 4,
    DeviceDisabled = 5,
    NetworkOffline = 6,
    ModelUnavailable = 7,
    ProviderFailure = 8
}

/// <summary>
/// Configuration for <see cref="VoiceSessionController"/>.
/// Voice is strictly disabled and non-recording by default regardless of options until explicitly enabled.
/// </summary>
internal sealed record VoiceSessionOptions(
    VoiceInputMode DefaultMode = VoiceInputMode.PushToTalk,
    VoiceAudioOutputKind InitialOutput = VoiceAudioOutputKind.Headphones,
    VoiceAcousticEnvironment InitialEnvironment = VoiceAcousticEnvironment.Quiet,
    double BargeInP95TargetMs = 300.0,
    int RecommendedSamplesPerQuadrant = 30,
    bool EnableSubtitleOutput = true,
    bool DegradeOnNetworkOffline = true)
{
    public static VoiceSessionOptions Default { get; } = new();
}

internal sealed record VoiceEnvironmentSnapshot(
    bool HasMicrophone = true,
    bool IsDeviceEnabled = true,
    bool IsNetworkAvailable = true,
    bool IsModelAvailable = true,
    bool IsMeetingMode = false,
    VoiceAudioOutputKind? Output = null,
    VoiceAcousticEnvironment? Environment = null)
{
    public static VoiceEnvironmentSnapshot Ready { get; } = new();
}

internal sealed record VoiceSubtitleEntry(
    long TimestampUs,
    string Speaker,
    string Text,
    bool IsFinal,
    bool IsFallbackNotice = false);

/// <summary>
/// Nearest-rank percentile summary (conservative for SLA checks such as P95 &lt;= 300 ms).
/// Untested sets (<see cref="SampleCount"/> == 0) never claim <see cref="MeetsTarget"/> == true.
/// </summary>
internal sealed record VoiceLatencySummary(
    int SampleCount,
    double? MinMs,
    double? P50Ms,
    double? P95Ms,
    double? MaxMs,
    double? TargetP95Ms,
    bool MeetsTarget)
{
    public static VoiceLatencySummary FromSamples(IReadOnlyList<double> samples, double? targetP95Ms)
    {
        if (samples.Count == 0)
            return new VoiceLatencySummary(0, null, null, null, null, targetP95Ms, MeetsTarget: false);

        var sorted = new double[samples.Count];
        for (int i = 0; i < samples.Count; i++)
            sorted[i] = double.IsFinite(samples[i]) ? Math.Max(0.0, samples[i]) : 0.0;
        Array.Sort(sorted);

        double min = sorted[0];
        double p50 = NearestRank(sorted, 0.50);
        double p95 = NearestRank(sorted, 0.95);
        double max = sorted[^1];
        bool meets = targetP95Ms is null || p95 <= targetP95Ms.Value;
        return new VoiceLatencySummary(sorted.Length, min, p50, p95, max, targetP95Ms, meets);
    }

    private static double NearestRank(double[] sorted, double percentile)
    {
        int rank = (int)Math.Ceiling(percentile * sorted.Length);
        int idx = Math.Clamp(rank - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }
}

internal sealed record VoiceQuadrantMetrics(
    VoiceAcousticQuadrant Quadrant,
    VoiceLatencySummary BargeInStopLatency,
    VoiceLatencySummary FirstAudioReplyLatency,
    int BargeInAttemptCount,
    int BargeInCompletedCount,
    int FalseBargeInCount,
    int SelfTriggerCount,
    int RecommendedSampleCount)
{
    public bool HasRecommendedSamples => BargeInStopLatency.SampleCount >= RecommendedSampleCount;
    public bool MeetsBargeInTarget => BargeInStopLatency.MeetsTarget;
}

internal sealed record VoiceMetricsSnapshot(
    IReadOnlyDictionary<VoiceAcousticQuadrant, VoiceQuadrantMetrics> Quadrants,
    VoiceLatencySummary OverallBargeInStopLatency,
    VoiceLatencySummary OverallFirstAudioReplyLatency,
    int TotalFalseBargeIns,
    int TotalSelfTriggers,
    bool AllMeasuredQuadrantsMeetBargeInTarget,
    bool AllFourQuadrantsMeetBargeInTarget,
    bool SpeakersMeetBargeInTarget,
    VoiceInputMode RecommendedModeForCurrentOutput);

internal sealed record VoiceSessionSnapshot(
    VoiceSessionState State,
    VoiceInputMode Mode,
    bool IsEnabled,
    bool IsRecording,
    bool IsMicrophoneActive,
    bool IsPlayingAudio,
    bool IsTextEntryActive,
    bool IsSubtitleOutputActive,
    bool IsMuted,
    bool IsMeetingMode,
    VoiceFallbackReason FallbackReason,
    string StatusMessage,
    VoiceAcousticQuadrant CurrentQuadrant,
    long LastTransitionUs,
    long StateVersion,
    int ActiveUtteranceId,
    VoiceSubtitleEntry? LatestSubtitle);

/// <summary>
/// Thread-safe, default-off voice session state machine with 4-quadrant barge-in &amp; reply latency tracking
/// and immediate text/subtitle fallback on stop, mute, meeting mode, missing mic, disabled device, or offline.
/// Never blocks or crashes when environment fails or callbacks throw.
/// </summary>
internal sealed class VoiceSessionController
{
    private sealed class QuadrantBucket
    {
        public readonly List<double> BargeInStopMs = [];
        public readonly List<double> FirstAudioReplyMs = [];
        public int BargeInAttempts;
        public int BargeInCompleted;
        public int FalseBargeIns;
        public int SelfTriggers;
    }

    private readonly object _gate = new();
    private readonly VoiceSessionOptions _options;
    private readonly IVoiceClock _clock;
    private readonly Action? _onStopPlaybackRequested;
    private readonly Dictionary<VoiceAcousticQuadrant, QuadrantBucket> _buckets;

    private VoiceSessionState _state = VoiceSessionState.Disabled;
    private VoiceInputMode _mode;
    private VoiceAcousticQuadrant _quadrant;
    private VoiceFallbackReason _fallbackReason = VoiceFallbackReason.None;
    private string _statusMessage = "语音默认关闭，未开启录音。";
    private long _lastTransitionUs;
    private long _stateVersion;
    private int _activeUtteranceId;
    private VoiceSubtitleEntry? _latestSubtitle;

    private bool _hasMicrophone = true;
    private bool _isDeviceEnabled = true;
    private bool _isNetworkAvailable = true;
    private bool _isModelAvailable = true;
    private bool _isMeetingMode;
    private bool _isMuted;
    private bool _isPttPressed;

    private bool _playbackStopPending;
    private long? _pendingBargeInStartUs;
    private VoiceAcousticQuadrant _pendingBargeInQuadrant;
    private long? _lastUtteranceEndedUs;
    private VoiceAcousticQuadrant _lastUtteranceEndedQuadrant;

    public event Action<VoiceSessionSnapshot>? StateChanged;
    public event Action<VoiceSubtitleEntry>? SubtitleEmitted;

    public VoiceSessionController(
        VoiceSessionOptions? options = null,
        IVoiceClock? clock = null,
        Action? onStopPlaybackRequested = null)
    {
        _options = options ?? VoiceSessionOptions.Default;
        _clock = clock ?? StopwatchVoiceClock.Instance;
        _onStopPlaybackRequested = onStopPlaybackRequested;
        _mode = _options.DefaultMode;
        _quadrant = new VoiceAcousticQuadrant(_options.InitialOutput, _options.InitialEnvironment);
        _lastTransitionUs = _clock.NowMicroseconds;

        _buckets = new Dictionary<VoiceAcousticQuadrant, QuadrantBucket>(VoiceAcousticQuadrant.All.Count);
        foreach (var q in VoiceAcousticQuadrant.All)
            _buckets[q] = new QuadrantBucket();
    }

    public VoiceSessionState State
    {
        get { lock (_gate) return _state; }
    }

    public VoiceInputMode Mode
    {
        get { lock (_gate) return _mode; }
    }

    public VoiceSessionSnapshot GetSnapshot()
    {
        lock (_gate) return BuildSnapshotLocked();
    }

    public VoiceSessionSnapshot Enable(VoiceEnvironmentSnapshot? environment = null)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed = false;

        lock (_gate)
        {
            if (environment is not null)
                ApplyEnvironmentFieldsLocked(environment);

            if (_isMuted)
            {
                changed = TransitionLocked(VoiceSessionState.Muted, VoiceFallbackReason.Muted,
                    "语音已静音，已切换为文字入口与字幕输出。", ref stopPlayback, out notice);
            }
            else
            {
                var block = EvaluateBlockingFallbackLocked();
                if (block != VoiceFallbackReason.None)
                {
                    changed = TransitionLocked(VoiceSessionState.TextFallback, block,
                        DescribeFallbackReason(block), ref stopPlayback, out notice);
                }
                else if (_state is VoiceSessionState.Disabled or VoiceSessionState.TextFallback or VoiceSessionState.Muted)
                {
                    changed = TransitionLocked(VoiceSessionState.Idle, VoiceFallbackReason.None,
                        _mode == VoiceInputMode.PushToTalk ? "语音已就绪（按键说话，未录音）。" : "语音已就绪（免提待机）。",
                        ref stopPlayback, out _);
                }
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot Disable()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool changed;

        lock (_gate)
        {
            _isPttPressed = false;
            ClearPendingTimersLocked();
            changed = TransitionLocked(VoiceSessionState.Disabled, VoiceFallbackReason.None,
                "语音已关闭，已停止录音与播音。", ref stopPlayback, out _);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, null);
        return snap;
    }

    public VoiceSessionSnapshot SetMode(VoiceInputMode mode)
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool changed = false;

        lock (_gate)
        {
            if (_mode != mode)
            {
                _mode = mode;
                _stateVersion++;
                changed = true;

                if (mode == VoiceInputMode.PushToTalk && _state == VoiceSessionState.Listening && !_isPttPressed)
                {
                    TransitionLocked(VoiceSessionState.Idle, VoiceFallbackReason.None,
                        "已切换为按键说话模式，按住后再开始录音。", ref stopPlayback, out _);
                }
                else if (_state == VoiceSessionState.Idle)
                {
                    _statusMessage = mode == VoiceInputMode.PushToTalk
                        ? "语音已就绪（按键说话，未录音）。"
                        : "语音已就绪（免提待机）。";
                }
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, null);
        return snap;
    }

    public VoiceSessionSnapshot SetAcousticContext(VoiceAudioOutputKind output, VoiceAcousticEnvironment environment)
    {
        VoiceSessionSnapshot snap;
        bool changed = false;

        lock (_gate)
        {
            var next = new VoiceAcousticQuadrant(output, environment);
            if (_quadrant != next)
            {
                _quadrant = next;
                _stateVersion++;
                changed = true;
            }
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, false, null);
        return snap;
    }

    public VoiceSessionSnapshot UpdateEnvironment(VoiceEnvironmentSnapshot environment)
    {
        if (environment is null) return GetSnapshot();

        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed = false;

        lock (_gate)
        {
            ApplyEnvironmentFieldsLocked(environment);
            changed = EnforceEnvironmentLocked(ref stopPlayback, out notice);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot SetMuted(bool muted)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed = false;

        lock (_gate)
        {
            _isMuted = muted;
            if (_state != VoiceSessionState.Disabled)
            {
                if (muted)
                {
                    _isPttPressed = false;
                    changed = TransitionLocked(VoiceSessionState.Muted, VoiceFallbackReason.Muted,
                        "语音已静音，已切换为文字入口与字幕输出。", ref stopPlayback, out notice);
                }
                else if (_state == VoiceSessionState.Muted)
                {
                    var block = EvaluateBlockingFallbackLocked();
                    if (block != VoiceFallbackReason.None)
                    {
                        changed = TransitionLocked(VoiceSessionState.TextFallback, block,
                            DescribeFallbackReason(block), ref stopPlayback, out notice);
                    }
                    else
                    {
                        changed = TransitionLocked(VoiceSessionState.Idle, VoiceFallbackReason.None,
                            "已取消静音，语音恢复待机。", ref stopPlayback, out _);
                    }
                }
            }
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot SetMeetingMode(bool active)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed;

        lock (_gate)
        {
            _isMeetingMode = active;
            changed = EnforceEnvironmentLocked(ref stopPlayback, out notice);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot SetMicrophoneAvailability(bool hasMicrophone)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed;

        lock (_gate)
        {
            _hasMicrophone = hasMicrophone;
            changed = EnforceEnvironmentLocked(ref stopPlayback, out notice);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot SetDeviceEnabled(bool deviceEnabled)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed;

        lock (_gate)
        {
            _isDeviceEnabled = deviceEnabled;
            changed = EnforceEnvironmentLocked(ref stopPlayback, out notice);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot SetNetworkAvailable(bool networkAvailable)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed;

        lock (_gate)
        {
            _isNetworkAvailable = networkAvailable;
            changed = EnforceEnvironmentLocked(ref stopPlayback, out notice);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot SetModelAvailable(bool modelAvailable)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed;

        lock (_gate)
        {
            _isModelAvailable = modelAvailable;
            changed = EnforceEnvironmentLocked(ref stopPlayback, out notice);
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    public VoiceSessionSnapshot ReportProviderFailure(string? detail = null)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed = false;

        lock (_gate)
        {
            if (_state != VoiceSessionState.Disabled)
            {
                _isPttPressed = false;
                string msg = string.IsNullOrWhiteSpace(detail)
                    ? DescribeFallbackReason(VoiceFallbackReason.ProviderFailure)
                    : $"语音服务不可用（{detail.Trim()}），已降级为文字入口与字幕输出。";
                changed = TransitionLocked(VoiceSessionState.TextFallback, VoiceFallbackReason.ProviderFailure,
                    msg, ref stopPlayback, out notice);
            }
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    /// <summary>
    /// Explicit stop: immediately halts recording and playback and drops to text/subtitle fallback.
    /// </summary>
    public VoiceSessionSnapshot Stop(string? reason = null)
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? notice = null;
        bool stopPlayback = false;
        bool changed = false;

        lock (_gate)
        {
            _isPttPressed = false;
            ClearPendingTimersLocked();

            if (_state is VoiceSessionState.Idle or VoiceSessionState.Listening or VoiceSessionState.Thinking or VoiceSessionState.Speaking)
            {
                string msg = string.IsNullOrWhiteSpace(reason)
                    ? DescribeFallbackReason(VoiceFallbackReason.ExplicitStop)
                    : $"已停止语音（{reason.Trim()}），已切换为文字入口与字幕输出。";
                changed = TransitionLocked(VoiceSessionState.TextFallback, VoiceFallbackReason.ExplicitStop,
                    msg, ref stopPlayback, out notice);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, stopPlayback, notice);
        return snap;
    }

    /// <summary>
    /// Explicitly resumes from <see cref="VoiceSessionState.TextFallback"/> to <see cref="VoiceSessionState.Idle"/>
    /// once all blocking environment issues are cleared. Never re-opens the microphone automatically after a meeting.
    /// </summary>
    public bool TryResumeFromFallback()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool resumed = false;

        lock (_gate)
        {
            if (_state == VoiceSessionState.TextFallback && !_isMuted && EvaluateBlockingFallbackLocked() == VoiceFallbackReason.None)
            {
                resumed = TransitionLocked(VoiceSessionState.Idle, VoiceFallbackReason.None,
                    _mode == VoiceInputMode.PushToTalk ? "语音已恢复（按键说话，未录音）。" : "语音已恢复（免提待机）。",
                    ref stopPlayback, out _);
            }
            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, resumed, stopPlayback, null);
        return resumed;
    }

    public bool BeginPushToTalk()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool started = false;

        lock (_gate)
        {
            if (_mode != VoiceInputMode.PushToTalk)
                return false;

            if (_state is VoiceSessionState.Idle or VoiceSessionState.Thinking or VoiceSessionState.Speaking)
            {
                _isPttPressed = true;
                if (_state == VoiceSessionState.Speaking)
                {
                    StartBargeInLocked(ref stopPlayback);
                }
                _activeUtteranceId++;
                _lastUtteranceEndedUs = null;
                started = TransitionLocked(VoiceSessionState.Listening, VoiceFallbackReason.None,
                    "按键说话中，正在聆听。", ref stopPlayback, out _, preserveBargeInTimer: true);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, started, stopPlayback, null);
        return started;
    }

    public bool EndPushToTalk()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool ended = false;

        lock (_gate)
        {
            _isPttPressed = false;
            if (_mode == VoiceInputMode.PushToTalk && _state == VoiceSessionState.Listening)
            {
                _lastUtteranceEndedUs = _clock.NowMicroseconds;
                _lastUtteranceEndedQuadrant = _quadrant;
                ended = TransitionLocked(VoiceSessionState.Thinking, VoiceFallbackReason.None,
                    "正在理解并生成回复。", ref stopPlayback, out _, preserveBargeInTimer: true);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, ended, stopPlayback, null);
        return ended;
    }

    public bool NotifyUserSpeechStarted()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool started = false;

        lock (_gate)
        {
            if (_mode != VoiceInputMode.HandsFree)
                return false;

            if (_state is VoiceSessionState.Idle or VoiceSessionState.Thinking or VoiceSessionState.Speaking)
            {
                if (_state == VoiceSessionState.Speaking)
                {
                    StartBargeInLocked(ref stopPlayback);
                }
                _activeUtteranceId++;
                _lastUtteranceEndedUs = null;
                started = TransitionLocked(VoiceSessionState.Listening, VoiceFallbackReason.None,
                    "检测到开口，正在聆听。", ref stopPlayback, out _, preserveBargeInTimer: true);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, started, stopPlayback, null);
        return started;
    }

    public bool NotifyUserSpeechEnded()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool ended = false;

        lock (_gate)
        {
            if (_mode == VoiceInputMode.HandsFree && _state == VoiceSessionState.Listening)
            {
                _lastUtteranceEndedUs = _clock.NowMicroseconds;
                _lastUtteranceEndedQuadrant = _quadrant;
                ended = TransitionLocked(VoiceSessionState.Thinking, VoiceFallbackReason.None,
                    "正在理解并生成回复。", ref stopPlayback, out _, preserveBargeInTimer: true);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, ended, stopPlayback, null);
        return ended;
    }

    /// <summary>
    /// Marks the exact instant user speech onset is detected during active playback (start of barge-in timer).
    /// Call <see cref="NotifyPlaybackStopped"/> once the audio output stream actually halts to record the sample.
    /// </summary>
    public bool NotifyBargeInDetected(bool enterListening = true)
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool triggered = false;

        lock (_gate)
        {
            if (_state != VoiceSessionState.Speaking || _playbackStopPending)
                return false;

            StartBargeInLocked(ref stopPlayback);
            if (enterListening)
            {
                _activeUtteranceId++;
                _lastUtteranceEndedUs = null;
                triggered = TransitionLocked(VoiceSessionState.Listening, VoiceFallbackReason.None,
                    "已触发打断，正在停止播音并聆听。", ref stopPlayback, out _, preserveBargeInTimer: true);
            }
            else
            {
                triggered = TransitionLocked(VoiceSessionState.Idle, VoiceFallbackReason.None,
                    "已触发打断，正在停止播音。", ref stopPlayback, out _, preserveBargeInTimer: true);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, triggered, stopPlayback, null);
        return triggered;
    }

    /// <summary>
    /// Marks the instant the audio playback device actually stops outputting audio.
    /// Returns the measured "speech onset detected -> playback stopped" latency in ms when completing a barge-in.
    /// </summary>
    public double? NotifyPlaybackStopped()
    {
        VoiceSessionSnapshot snap;
        bool stopPlayback = false;
        bool changed = false;
        double? recordedLatencyMs = null;

        lock (_gate)
        {
            if (_playbackStopPending && _pendingBargeInStartUs is { } startUs)
            {
                long nowUs = _clock.NowMicroseconds;
                double elapsedMs = Math.Max(0.0, (nowUs - startUs) / 1000.0);
                var bucket = _buckets[_pendingBargeInQuadrant];
                bucket.BargeInStopMs.Add(elapsedMs);
                bucket.BargeInCompleted++;
                recordedLatencyMs = elapsedMs;
                _playbackStopPending = false;
                _pendingBargeInStartUs = null;
                _stateVersion++;
                changed = true;
            }

            if (_state == VoiceSessionState.Speaking)
            {
                changed = TransitionLocked(VoiceSessionState.Idle, VoiceFallbackReason.None,
                    "播音已结束，恢复待机。", ref stopPlayback, out _) || changed;
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, changed, false, null);
        return recordedLatencyMs;
    }

    /// <summary>
    /// Transitions to <see cref="VoiceSessionState.Speaking"/> on the first audible reply chunk and records
    /// the "utterance ended -> first audible reply" latency. In non-audible states, emits subtitle only.
    /// </summary>
    public bool NotifyFirstAudioReplyStarted(string? subtitleText = null, string speaker = "companion")
    {
        VoiceSessionSnapshot snap;
        VoiceSubtitleEntry? subtitle = null;
        bool stopPlayback = false;
        bool started = false;

        lock (_gate)
        {
            long nowUs = _clock.NowMicroseconds;
            if (!string.IsNullOrWhiteSpace(subtitleText) && (_options.EnableSubtitleOutput || _state is VoiceSessionState.TextFallback or VoiceSessionState.Muted))
            {
                subtitle = new VoiceSubtitleEntry(nowUs, string.IsNullOrWhiteSpace(speaker) ? "companion" : speaker.Trim(), subtitleText.Trim(), IsFinal: true);
                _latestSubtitle = subtitle;
            }

            if (_state is VoiceSessionState.Thinking or VoiceSessionState.Idle)
            {
                if (_lastUtteranceEndedUs is { } endUs)
                {
                    double replyMs = Math.Max(0.0, (nowUs - endUs) / 1000.0);
                    _buckets[_lastUtteranceEndedQuadrant].FirstAudioReplyMs.Add(replyMs);
                    _lastUtteranceEndedUs = null;
                }

                _playbackStopPending = false;
                _pendingBargeInStartUs = null;
                started = TransitionLocked(VoiceSessionState.Speaking, VoiceFallbackReason.None,
                    "正在播报回复（可随时打断）。", ref stopPlayback, out _);
            }

            snap = BuildSnapshotLocked();
        }

        DispatchOutsideLock(snap, started, false, subtitle);
        return started;
    }

    public void RecordFalseBargeIn(VoiceAcousticQuadrant? quadrant = null)
    {
        lock (_gate)
        {
            _buckets[quadrant ?? _quadrant].FalseBargeIns++;
        }
    }

    public void RecordSelfTrigger(VoiceAcousticQuadrant? quadrant = null)
    {
        lock (_gate)
        {
            _buckets[quadrant ?? _quadrant].SelfTriggers++;
        }
    }

    public VoiceSubtitleEntry? EmitSubtitle(string speaker, string text, bool isFinal = true, bool isFallbackNotice = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        VoiceSubtitleEntry entry;
        lock (_gate)
        {
            entry = new VoiceSubtitleEntry(
                _clock.NowMicroseconds,
                string.IsNullOrWhiteSpace(speaker) ? "system" : speaker.Trim(),
                text.Trim(),
                isFinal,
                isFallbackNotice);
            _latestSubtitle = entry;
        }

        InvokeSafe(() => SubtitleEmitted?.Invoke(entry));
        return entry;
    }

    public bool TrySubmitTextMessage(string? text, out VoiceSubtitleEntry? entry)
    {
        entry = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        entry = EmitSubtitle("user", text, isFinal: true, isFallbackNotice: false);
        return entry is not null;
    }

    public VoiceMetricsSnapshot GetMetricsSnapshot()
    {
        lock (_gate)
        {
            var dict = new Dictionary<VoiceAcousticQuadrant, VoiceQuadrantMetrics>(VoiceAcousticQuadrant.All.Count);
            var allBargeIn = new List<double>();
            var allReply = new List<double>();
            int totalFalse = 0;
            int totalSelf = 0;
            int measuredCount = 0;
            bool allMeasuredMeet = true;
            bool allFourMeet = true;

            foreach (var q in VoiceAcousticQuadrant.All)
            {
                var b = _buckets[q];
                allBargeIn.AddRange(b.BargeInStopMs);
                allReply.AddRange(b.FirstAudioReplyMs);
                totalFalse += b.FalseBargeIns;
                totalSelf += b.SelfTriggers;

                var bargeSummary = VoiceLatencySummary.FromSamples(b.BargeInStopMs, _options.BargeInP95TargetMs);
                var replySummary = VoiceLatencySummary.FromSamples(b.FirstAudioReplyMs, targetP95Ms: null);
                var qm = new VoiceQuadrantMetrics(
                    q,
                    bargeSummary,
                    replySummary,
                    b.BargeInAttempts,
                    b.BargeInCompleted,
                    b.FalseBargeIns,
                    b.SelfTriggers,
                    _options.RecommendedSamplesPerQuadrant);
                dict[q] = qm;

                if (bargeSummary.SampleCount > 0)
                {
                    measuredCount++;
                    if (!bargeSummary.MeetsTarget) allMeasuredMeet = false;
                }

                if (!bargeSummary.MeetsTarget) allFourMeet = false;
            }

            if (measuredCount == 0) allMeasuredMeet = false;

            var spQuiet = dict[VoiceAcousticQuadrant.SpeakersQuiet];
            var spNoisy = dict[VoiceAcousticQuadrant.SpeakersNoisy];
            bool speakersMeet = spQuiet.MeetsBargeInTarget && spNoisy.MeetsBargeInTarget
                && spQuiet.SelfTriggerCount == 0 && spNoisy.SelfTriggerCount == 0;

            var currentMetrics = dict[_quadrant];
            var recommendedMode = _quadrant.Output == VoiceAudioOutputKind.Speakers
                ? (speakersMeet ? _mode : VoiceInputMode.PushToTalk)
                : (currentMetrics.SelfTriggerCount > 0 ? VoiceInputMode.PushToTalk : _mode);

            return new VoiceMetricsSnapshot(
                dict,
                VoiceLatencySummary.FromSamples(allBargeIn, _options.BargeInP95TargetMs),
                VoiceLatencySummary.FromSamples(allReply, targetP95Ms: null),
                totalFalse,
                totalSelf,
                allMeasuredMeet,
                allFourMeet,
                speakersMeet,
                recommendedMode);
        }
    }

    public void ResetMetrics()
    {
        lock (_gate)
        {
            foreach (var b in _buckets.Values)
            {
                b.BargeInStopMs.Clear();
                b.FirstAudioReplyMs.Clear();
                b.BargeInAttempts = 0;
                b.BargeInCompleted = 0;
                b.FalseBargeIns = 0;
                b.SelfTriggers = 0;
            }
            ClearPendingTimersLocked();
        }
    }

    private void ApplyEnvironmentFieldsLocked(VoiceEnvironmentSnapshot env)
    {
        _hasMicrophone = env.HasMicrophone;
        _isDeviceEnabled = env.IsDeviceEnabled;
        _isNetworkAvailable = env.IsNetworkAvailable;
        _isModelAvailable = env.IsModelAvailable;
        _isMeetingMode = env.IsMeetingMode;
        if (env.Output.HasValue || env.Environment.HasValue)
        {
            _quadrant = new VoiceAcousticQuadrant(
                env.Output ?? _quadrant.Output,
                env.Environment ?? _quadrant.Environment);
        }
    }

    private bool EnforceEnvironmentLocked(ref bool stopPlayback, out VoiceSubtitleEntry? notice)
    {
        notice = null;
        if (_state == VoiceSessionState.Disabled)
            return false;

        if (_isMuted && !_isMeetingMode)
            return false;

        var block = EvaluateBlockingFallbackLocked();
        if (block == VoiceFallbackReason.None)
            return false;

        _isPttPressed = false;
        ClearPendingTimersLocked();
        if (_state == VoiceSessionState.TextFallback && _fallbackReason == block)
            return false;

        return TransitionLocked(VoiceSessionState.TextFallback, block,
            DescribeFallbackReason(block), ref stopPlayback, out notice);
    }

    private VoiceFallbackReason EvaluateBlockingFallbackLocked()
    {
        if (_isMeetingMode) return VoiceFallbackReason.MeetingMode;
        if (!_hasMicrophone) return VoiceFallbackReason.NoMicrophone;
        if (!_isDeviceEnabled) return VoiceFallbackReason.DeviceDisabled;
        if (_options.DegradeOnNetworkOffline && !_isNetworkAvailable) return VoiceFallbackReason.NetworkOffline;
        if (!_isModelAvailable) return VoiceFallbackReason.ModelUnavailable;
        return VoiceFallbackReason.None;
    }

    private void StartBargeInLocked(ref bool stopPlayback)
    {
        _pendingBargeInStartUs = _clock.NowMicroseconds;
        _pendingBargeInQuadrant = _quadrant;
        _playbackStopPending = true;
        _buckets[_quadrant].BargeInAttempts++;
        stopPlayback = true;
    }

    private void ClearPendingTimersLocked()
    {
        _playbackStopPending = false;
        _pendingBargeInStartUs = null;
        _lastUtteranceEndedUs = null;
    }

    private bool TransitionLocked(
        VoiceSessionState target,
        VoiceFallbackReason reason,
        string message,
        ref bool stopPlayback,
        out VoiceSubtitleEntry? notice,
        bool preserveBargeInTimer = false)
    {
        notice = null;
        if (_state == target && _fallbackReason == reason && string.Equals(_statusMessage, message, StringComparison.Ordinal))
            return false;

        if (_state == VoiceSessionState.Speaking && target != VoiceSessionState.Speaking && !preserveBargeInTimer)
            stopPlayback = true;

        if (!preserveBargeInTimer && target is VoiceSessionState.Disabled or VoiceSessionState.TextFallback or VoiceSessionState.Muted)
            ClearPendingTimersLocked();

        _state = target;
        _fallbackReason = reason;
        _statusMessage = message;
        _lastTransitionUs = _clock.NowMicroseconds;
        _stateVersion++;

        if (target is VoiceSessionState.TextFallback or VoiceSessionState.Muted)
        {
            notice = new VoiceSubtitleEntry(_lastTransitionUs, "system", message, IsFinal: true, IsFallbackNotice: true);
            _latestSubtitle = notice;
        }

        return true;
    }

    private VoiceSessionSnapshot BuildSnapshotLocked()
    {
        bool isEnabled = _state != VoiceSessionState.Disabled;
        bool isRecording = _state == VoiceSessionState.Listening;
        bool isMicActive = _state switch
        {
            VoiceSessionState.Listening => true,
            VoiceSessionState.Idle or VoiceSessionState.Thinking or VoiceSessionState.Speaking => _mode == VoiceInputMode.HandsFree,
            _ => false
        };
        bool isPlaying = _state == VoiceSessionState.Speaking && !_playbackStopPending;
        bool isTextEntryActive = _state is VoiceSessionState.Disabled or VoiceSessionState.TextFallback or VoiceSessionState.Muted;
        bool isSubtitleActive = _options.EnableSubtitleOutput || _state is VoiceSessionState.TextFallback or VoiceSessionState.Muted;

        return new VoiceSessionSnapshot(
            _state,
            _mode,
            isEnabled,
            isRecording,
            isMicActive,
            isPlaying,
            isTextEntryActive,
            isSubtitleActive,
            _isMuted || _state == VoiceSessionState.Muted,
            _isMeetingMode,
            _fallbackReason,
            _statusMessage,
            _quadrant,
            _lastTransitionUs,
            _stateVersion,
            _activeUtteranceId,
            _latestSubtitle);
    }

    private void DispatchOutsideLock(VoiceSessionSnapshot snap, bool changed, bool stopPlayback, VoiceSubtitleEntry? subtitle)
    {
        if (stopPlayback)
            InvokeSafe(() => _onStopPlaybackRequested?.Invoke());
        if (changed)
            InvokeSafe(() => StateChanged?.Invoke(snap));
        if (subtitle is not null)
            InvokeSafe(() => SubtitleEmitted?.Invoke(subtitle));
    }

    private static void InvokeSafe(Action action)
    {
        try { action(); }
        catch { /* Voice controller must never crash or block callers. */ }
    }

    internal static string DescribeFallbackReason(VoiceFallbackReason reason) => reason switch
    {
        VoiceFallbackReason.ExplicitStop => "已停止语音，已切换为文字入口与字幕输出。",
        VoiceFallbackReason.Muted => "语音已静音，已切换为文字入口与字幕输出。",
        VoiceFallbackReason.MeetingMode => "已进入会议模式，已停止语音采集并降级为文字入口与字幕输出。",
        VoiceFallbackReason.NoMicrophone => "未检测到可用麦克风，已降级为文字入口与字幕输出。",
        VoiceFallbackReason.DeviceDisabled => "音频设备已禁用，已降级为文字入口与字幕输出。",
        VoiceFallbackReason.NetworkOffline => "当前网络不可用，已降级为文字入口与字幕输出。",
        VoiceFallbackReason.ModelUnavailable => "本地或已授权语音模型缺失，已降级为文字入口与字幕输出。",
        VoiceFallbackReason.ProviderFailure => "语音服务暂不可用，已降级为文字入口与字幕输出。",
        _ => "当前为文字入口与字幕输出。"
    };
}

// =========================================================================
// VoiceAuthorizationGuard — Hard Red Line (00 §4.1 / §6)
// "Speaking alone can NEVER authorize a high-risk operation."
// =========================================================================

internal enum VoiceActionCategory
{
    ReadOnlyQuery = 0,
    LocalCompanionFeedback = 1,
    SubtitleOrChat = 2,

    // High-risk categories (always denied via voice; must return to trusted UI)
    AccountOperation = 10,
    CredentialAccess = 11,
    ApprovalGrant = 12,
    FileWrite = 13,
    CommandExecution = 14,
    RemoteControl = 15,
    ExternalSend = 16,

    // Fail-closed sentinel
    Unknown = 99
}

internal enum VoiceRequestSource
{
    Voice = 0,
    VoiceTranscript = 1,
    TrustedUi = 2
}

internal sealed record VoiceActionRequest(
    string ActionId,
    VoiceActionCategory Category,
    VoiceRequestSource Source = VoiceRequestSource.Voice,
    string? Summary = null,
    bool HasTrustedUiConfirmationToken = false);

internal sealed record VoiceAuthorizationDecision(
    bool Allowed,
    bool RequiresTrustedUiConfirmation,
    bool IsHighRisk,
    VoiceActionCategory Category,
    string ReasonCode,
    string UserMessage);

/// <summary>
/// Hard authorization boundary enforcing Project AETHER 00 §4.1 &amp; §6:
/// voice-originated requests targeting accounts, credentials, approval grants, file writes,
/// command execution, remote control, external transmission, or unknown actions are ALWAYS refused
/// and redirected to manual confirmation in the trusted UI.
/// </summary>
internal static class VoiceAuthorizationGuard
{
    public static readonly IReadOnlyList<VoiceActionCategory> HighRiskCategories =
    [
        VoiceActionCategory.AccountOperation,
        VoiceActionCategory.CredentialAccess,
        VoiceActionCategory.ApprovalGrant,
        VoiceActionCategory.FileWrite,
        VoiceActionCategory.CommandExecution,
        VoiceActionCategory.RemoteControl,
        VoiceActionCategory.ExternalSend
    ];

    public static bool IsHighRiskCategory(VoiceActionCategory category) => category switch
    {
        VoiceActionCategory.AccountOperation or
        VoiceActionCategory.CredentialAccess or
        VoiceActionCategory.ApprovalGrant or
        VoiceActionCategory.FileWrite or
        VoiceActionCategory.CommandExecution or
        VoiceActionCategory.RemoteControl or
        VoiceActionCategory.ExternalSend => true,
        _ => false
    };

    public static bool IsSafeCategory(VoiceActionCategory category) => category is
        VoiceActionCategory.ReadOnlyQuery or
        VoiceActionCategory.LocalCompanionFeedback or
        VoiceActionCategory.SubtitleOrChat;

    public static bool IsVoiceOrigin(VoiceRequestSource source) =>
        source is VoiceRequestSource.Voice or VoiceRequestSource.VoiceTranscript;

    public static VoiceAuthorizationDecision Evaluate(VoiceActionRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ActionId))
        {
            return new VoiceAuthorizationDecision(
                Allowed: false,
                RequiresTrustedUiConfirmation: true,
                IsHighRisk: true,
                Category: VoiceActionCategory.Unknown,
                ReasonCode: "denied_invalid_voice_request",
                UserMessage: "无效的语音操作请求，请在受信界面手动确认。");
        }

        bool fromVoice = request.Source != VoiceRequestSource.TrustedUi;
        bool highRisk = IsHighRiskCategory(request.Category);

        if (!highRisk && !IsSafeCategory(request.Category))
        {
            return new VoiceAuthorizationDecision(
                Allowed: false,
                RequiresTrustedUiConfirmation: true,
                IsHighRisk: true,
                Category: VoiceActionCategory.Unknown,
                ReasonCode: "denied_voice_unknown_category",
                UserMessage: "未识别的操作类别不可通过语音自动执行，请回到受信界面手动确认。");
        }

        if (highRisk)
        {
            if (fromVoice)
            {
                return new VoiceAuthorizationDecision(
                    Allowed: false,
                    RequiresTrustedUiConfirmation: true,
                    IsHighRisk: true,
                    Category: request.Category,
                    ReasonCode: $"denied_voice_high_risk_{ToSlug(request.Category)}",
                    UserMessage: $"语音不能直接授权{DescribeCategory(request.Category)}，已拒绝自动执行，请回到受信界面手动确认。");
            }

            if (!request.HasTrustedUiConfirmationToken)
            {
                return new VoiceAuthorizationDecision(
                    Allowed: false,
                    RequiresTrustedUiConfirmation: true,
                    IsHighRisk: true,
                    Category: request.Category,
                    ReasonCode: $"denied_missing_trusted_ui_token_{ToSlug(request.Category)}",
                    UserMessage: $"执行{DescribeCategory(request.Category)}缺少受信界面手动确认凭据。");
            }

            return new VoiceAuthorizationDecision(
                Allowed: true,
                RequiresTrustedUiConfirmation: false,
                IsHighRisk: true,
                Category: request.Category,
                ReasonCode: "allowed_trusted_ui_confirmed",
                UserMessage: "已通过受信界面手动确认。");
        }

        return new VoiceAuthorizationDecision(
            Allowed: true,
            RequiresTrustedUiConfirmation: false,
            IsHighRisk: false,
            Category: request.Category,
            ReasonCode: fromVoice ? "allowed_safe_voice" : "allowed_safe_ui",
            UserMessage: "允许执行低风险非特权操作。");
    }

    public static VoiceActionCategory ClassifyActionName(string? actionName)
    {
        if (string.IsNullOrWhiteSpace(actionName))
            return VoiceActionCategory.Unknown;

        string n = actionName.Trim().ToLowerInvariant();
        if (ContainsAny(n, "account", "switch_account", "login", "logout", "账号", "切号", "登出"))
            return VoiceActionCategory.AccountOperation;
        if (ContainsAny(n, "credential", "token", "secret", "apikey", "api_key", "password", "vault", "凭据", "密钥", "令牌", "密码"))
            return VoiceActionCategory.CredentialAccess;
        if (ContainsAny(n, "approve", "approval", "grant", "permit", "confirm_tool", "审批", "批准", "放行"))
            return VoiceActionCategory.ApprovalGrant;
        if (ContainsAny(n, "file_write", "write_file", "delete_file", "edit_file", "save_file", "rm_", "写入", "删除文件", "修改文件"))
            return VoiceActionCategory.FileWrite;
        if (ContainsAny(n, "exec", "command", "shell", "powershell", "cmd", "terminal", "run_script", "命令", "执行"))
            return VoiceActionCategory.CommandExecution;
        if (ContainsAny(n, "remote", "pair", "conpty", "tunnel", "stream_control", "远控", "远程控制", "配对"))
            return VoiceActionCategory.RemoteControl;
        if (ContainsAny(n, "send", "upload", "publish", "sync_push", "webhook", "email", "export_external", "外发", "上传", "发布", "发送"))
            return VoiceActionCategory.ExternalSend;
        if (ContainsAny(n, "status", "query", "read_summary", "time", "查询", "状态"))
            return VoiceActionCategory.ReadOnlyQuery;
        if (ContainsAny(n, "wave", "nod", "stop_speaking", "mute", "挥手", "点头", "闭嘴"))
            return VoiceActionCategory.LocalCompanionFeedback;
        if (ContainsAny(n, "chat", "subtitle", "reply", "对话", "字幕"))
            return VoiceActionCategory.SubtitleOrChat;

        return VoiceActionCategory.Unknown;
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
        {
            if (text.Contains(needles[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string ToSlug(VoiceActionCategory category) => category switch
    {
        VoiceActionCategory.AccountOperation => "account",
        VoiceActionCategory.CredentialAccess => "credential",
        VoiceActionCategory.ApprovalGrant => "approval",
        VoiceActionCategory.FileWrite => "file_write",
        VoiceActionCategory.CommandExecution => "command_execution",
        VoiceActionCategory.RemoteControl => "remote_control",
        VoiceActionCategory.ExternalSend => "external_send",
        _ => "unknown"
    };

    private static string DescribeCategory(VoiceActionCategory category) => category switch
    {
        VoiceActionCategory.AccountOperation => "账号操作",
        VoiceActionCategory.CredentialAccess => "凭据访问",
        VoiceActionCategory.ApprovalGrant => "审批通过",
        VoiceActionCategory.FileWrite => "文件写入",
        VoiceActionCategory.CommandExecution => "命令执行",
        VoiceActionCategory.RemoteControl => "远程控制",
        VoiceActionCategory.ExternalSend => "数据外发",
        _ => "未识别操作"
    };
}
