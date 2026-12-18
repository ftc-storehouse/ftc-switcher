using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FtcSwitcher.True3D;
using FtcSwitcher.Voice;

namespace FtcSwitcher.Tests;

internal static class VoicePipelineTests
{
    private sealed class FakeVoiceClock : IVoiceClock
    {
        private long _nowUs;

        public FakeVoiceClock(long initialUs = 1_000_000) => _nowUs = initialUs;

        public long NowMicroseconds => Interlocked.Read(ref _nowUs);

        public void AdvanceMs(double ms) => Interlocked.Add(ref _nowUs, (long)Math.Round(ms * 1_000.0));
    }

    private sealed class LoopbackMockHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<string, string, CancellationToken, Task<(int StatusCode, string Body)>> _handler;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private int _requestCount;

        public int Port { get; }
        public int RequestCount => Volatile.Read(ref _requestCount);

        public LoopbackMockHttpServer(Func<string, string, CancellationToken, Task<(int StatusCode, string Body)>> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
                }
                catch (OperationCanceledException)
                {
                    client?.Dispose();
                    break;
                }
                catch (ObjectDisposedException)
                {
                    client?.Dispose();
                    break;
                }
                catch
                {
                    client?.Dispose();
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var buf = new byte[16 * 1024];
                    int total = 0;
                    int headerEnd = -1;
                    while (total < buf.Length)
                    {
                        int n = await stream.ReadAsync(buf.AsMemory(total), ct).ConfigureAwait(false);
                        if (n <= 0) return;
                        total += n;
                        headerEnd = FindHeaderEnd(buf, total);
                        if (headerEnd >= 0) break;
                    }
                    if (headerEnd < 0) return;

                    string headerText = Encoding.ASCII.GetString(buf, 0, headerEnd);
                    string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;
                    string[] reqLine = lines[0].Split(' ');
                    string method = reqLine.Length > 0 ? reqLine[0] : "GET";
                    string path = reqLine.Length > 1 ? reqLine[1] : "/";

                    int contentLength = 0;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(lines[i]["Content-Length:".Length..].Trim(), out contentLength);
                    }

                    int bodyStart = headerEnd + 4;
                    int alreadyRead = total - bodyStart;
                    var bodyBytes = new byte[Math.Max(0, contentLength)];
                    if (alreadyRead > 0 && contentLength > 0)
                        Buffer.BlockCopy(buf, bodyStart, bodyBytes, 0, Math.Min(alreadyRead, contentLength));
                    int remaining = contentLength - alreadyRead;
                    int offset = alreadyRead;
                    while (remaining > 0)
                    {
                        int n = await stream.ReadAsync(bodyBytes.AsMemory(offset, remaining), ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        offset += n;
                        remaining -= n;
                    }

                    Interlocked.Increment(ref _requestCount);
                    var (status, respBody) = await _handler($"{method} {path}", Encoding.UTF8.GetString(bodyBytes), ct).ConfigureAwait(false);
                    byte[] respBytes = Encoding.UTF8.GetBytes(respBody);
                    string reason = status == 200 ? "OK" : status == 503 ? "Service Unavailable" : "Error";
                    string respHeader = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                    byte[] respHeaderBytes = Encoding.ASCII.GetBytes(respHeader);
                    await stream.WriteAsync(respHeaderBytes, ct).ConfigureAwait(false);
                    await stream.WriteAsync(respBytes, ct).ConfigureAwait(false);
                }
                catch
                {
                    // Client disconnected or test cancelled.
                }
            }
        }

        private static int FindHeaderEnd(byte[] buf, int len)
        {
            for (int i = 0; i <= len - 4; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
            _cts.Dispose();
        }
    }

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("VOICE_P5_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"VOICE_P5_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        TestDefaultOffAndNonRecording();
        TestPushToTalkAndHandsFreeStateMachine();
        TestFourQuadrantBargeInMetricsAndTargetValidation();
        TestImmediateDegradationToTextAndSubtitles();
        TestVoiceAuthorizationGuardHardRedLine();
        TestBackendSelectorTieringAndNoSilentPaidCloud();
        TestAudio2FaceParsingClampingSortingSmoothingAndSafety();
        TestAudio2FaceDegradationToFiveVowelsAndSubtitleOnly();
        TestLocalVoiceSidecarClientLoopbackAndMockServerAsync().GetAwaiter().GetResult();
    }

    private static void TestDefaultOffAndNonRecording()
    {
        var clock = new FakeVoiceClock();
        var ctrl = new VoiceSessionController(clock: clock);
        var snap = ctrl.GetSnapshot();

        Assert(snap.State == VoiceSessionState.Disabled, $"默认状态应为 Disabled，实际 {snap.State}");
        Assert(!snap.IsEnabled, "默认应关闭");
        Assert(!snap.IsRecording, "默认绝不可录音");
        Assert(!snap.IsMicrophoneActive, "默认绝不可打开麦克风");
        Assert(!snap.IsPlayingAudio, "默认绝不可播音");
        Assert(snap.Mode == VoiceInputMode.PushToTalk, "默认首选模式应为 PushToTalk");
        Assert(snap.IsTextEntryActive, "默认关闭时文字入口应可用");

        Assert(!ctrl.BeginPushToTalk(), "Disabled 时按键说话应被忽略");
        Assert(!ctrl.NotifyUserSpeechStarted(), "Disabled 时开口检测应被忽略");
        Assert(ctrl.State == VoiceSessionState.Disabled, "Disabled 状态不得被隐式激活");

        var metrics = ctrl.GetMetricsSnapshot();
        Assert(metrics.Quadrants.Count == 4, "应包含 4 个声学象限");
        Assert(!metrics.AllMeasuredQuadrantsMeetBargeInTarget, "未测试时不得宣称打断达标");
        Assert(!metrics.AllFourQuadrantsMeetBargeInTarget, "未测试时四象限不得宣称达标");
    }

    private static void TestPushToTalkAndHandsFreeStateMachine()
    {
        var clock = new FakeVoiceClock();
        int stopPlaybackCalls = 0;
        var ctrl = new VoiceSessionController(clock: clock, onStopPlaybackRequested: () => stopPlaybackCalls++);

        // Push-to-talk flow
        var s1 = ctrl.Enable();
        Assert(s1.State == VoiceSessionState.Idle && !s1.IsRecording && !s1.IsMicrophoneActive,
            "PTT 启用后待机不应开启麦克风");
        Assert(!ctrl.NotifyUserSpeechStarted(), "PTT 模式下不应响应免提开口事件");

        Assert(ctrl.BeginPushToTalk(), "PTT 按下应进入 Listening");
        Assert(ctrl.GetSnapshot() is { State: VoiceSessionState.Listening, IsRecording: true, IsMicrophoneActive: true },
            "PTT 按下后应正在录音");

        clock.AdvanceMs(400);
        Assert(ctrl.EndPushToTalk(), "PTT 松开应进入 Thinking");
        Assert(ctrl.GetSnapshot() is { State: VoiceSessionState.Thinking, IsRecording: false, IsMicrophoneActive: false },
            "PTT 松开后应立即停止录音");

        clock.AdvanceMs(180);
        Assert(ctrl.NotifyFirstAudioReplyStarted("收到，正在查看。"), "首个可听回复应进入 Speaking");
        Assert(ctrl.GetSnapshot() is { State: VoiceSessionState.Speaking, IsPlayingAudio: true },
            "Speaking 状态应标记正在播音");
        Assert(ctrl.GetSnapshot().LatestSubtitle?.Text == "收到，正在查看。", "应同步记录字幕");

        // Barge-in via PTT press while speaking
        clock.AdvanceMs(250);
        Assert(ctrl.BeginPushToTalk(), "Speaking 中按下 PTT 应可随时打断并进入 Listening");
        Assert(stopPlaybackCalls == 1, $"打断应请求停止播音，实际 {stopPlaybackCalls}");
        clock.AdvanceMs(95.5);
        double? bargeMs = ctrl.NotifyPlaybackStopped();
        Assert(bargeMs.HasValue && Math.Abs(bargeMs.Value - 95.5) < 0.01, $"打断耗时应为 95.5ms，实际 {bargeMs}");

        Assert(ctrl.EndPushToTalk(), "松开 PTT 进入 Thinking");
        Assert(ctrl.NotifyFirstAudioReplyStarted("好的。"), "进入 Speaking");
        Assert(ctrl.NotifyPlaybackStopped() is null, "正常播音结束不应记为打断样本");
        Assert(ctrl.State == VoiceSessionState.Idle, "正常播音结束应回到 Idle");

        // Hands-free flow
        ctrl.SetMode(VoiceInputMode.HandsFree);
        Assert(ctrl.GetSnapshot() is { Mode: VoiceInputMode.HandsFree, State: VoiceSessionState.Idle, IsRecording: false, IsMicrophoneActive: true },
            "免提待机应开放麦克风待命但不处于录音");
        Assert(!ctrl.BeginPushToTalk(), "免提模式下不应响应 PTT 按下");

        Assert(ctrl.NotifyUserSpeechStarted(), "免提开口应进入 Listening");
        // Switching back to PTT while listening without key held should safely drop to Idle
        ctrl.SetMode(VoiceInputMode.PushToTalk);
        Assert(ctrl.State == VoiceSessionState.Idle && !ctrl.GetSnapshot().IsRecording,
            "切回 PTT 且未按键时应退出 Listening");

        ctrl.SetMode(VoiceInputMode.HandsFree);
        Assert(ctrl.NotifyUserSpeechStarted(), "免提再次开口进入 Listening");
        clock.AdvanceMs(300);
        Assert(ctrl.NotifyUserSpeechEnded(), "免提说完进入 Thinking");
        clock.AdvanceMs(120);
        Assert(ctrl.NotifyFirstAudioReplyStarted("免提回复"), "进入 Speaking");
        clock.AdvanceMs(100);
        Assert(ctrl.NotifyUserSpeechStarted(), "免提播音中开口应立即打断");
        Assert(stopPlaybackCalls == 2, $"免提打断应请求停止播音，实际 {stopPlaybackCalls}");
        clock.AdvanceMs(60);
        Assert(Math.Abs((ctrl.NotifyPlaybackStopped() ?? -1) - 60.0) < 0.01, "免提打断耗时应为 60ms");

        // Disable stops everything cleanly
        ctrl.NotifyUserSpeechEnded();
        ctrl.NotifyFirstAudioReplyStarted("再见");
        var disabled = ctrl.Disable();
        Assert(disabled.State == VoiceSessionState.Disabled && !disabled.IsRecording && !disabled.IsPlayingAudio,
            "Disable 应彻底停止录音与播音");
        Assert(stopPlaybackCalls == 3, "Speaking 中 Disable 应请求停止播音");
    }

    private static void TestFourQuadrantBargeInMetricsAndTargetValidation()
    {
        var clock = new FakeVoiceClock();
        var ctrl = new VoiceSessionController(
            new VoiceSessionOptions(DefaultMode: VoiceInputMode.HandsFree, BargeInP95TargetMs: 300.0, RecommendedSamplesPerQuadrant: 30),
            clock);
        ctrl.Enable();

        void RecordRound(VoiceAcousticQuadrant q, double replyMs, double bargeMs)
        {
            ctrl.SetAcousticContext(q.Output, q.Environment);
            Assert(ctrl.NotifyUserSpeechStarted() || ctrl.State == VoiceSessionState.Listening, "进入 Listening");
            clock.AdvanceMs(50);
            Assert(ctrl.NotifyUserSpeechEnded(), "进入 Thinking");
            clock.AdvanceMs(replyMs);
            Assert(ctrl.NotifyFirstAudioReplyStarted(), "进入 Speaking");
            clock.AdvanceMs(20);
            Assert(ctrl.NotifyBargeInDetected(enterListening: false), "触发打断");
            clock.AdvanceMs(bargeMs);
            double? actual = ctrl.NotifyPlaybackStopped();
            Assert(actual.HasValue && Math.Abs(actual.Value - bargeMs) < 0.01, $"期望 {bargeMs}ms，实际 {actual}");
        }

        // 30 samples per quadrant:
        // For n=30, nearest-rank P50 = index 14 (15th), P95 = ceil(28.5)-1 = index 28 (29th)
        for (int i = 1; i <= 30; i++)
        {
            RecordRound(VoiceAcousticQuadrant.HeadphonesQuiet, replyMs: 100 + i, bargeMs: 50 + i * 2);     // 15th=80, 29th=108 <= 300
            RecordRound(VoiceAcousticQuadrant.HeadphonesNoisy, replyMs: 150 + i, bargeMs: 80 + i * 4);     // 15th=140, 29th=196 <= 300
            RecordRound(VoiceAcousticQuadrant.SpeakersQuiet, replyMs: 200 + i, bargeMs: 100 + i * 6);      // 15th=190, 29th=274 <= 300
            RecordRound(VoiceAcousticQuadrant.SpeakersNoisy, replyMs: 250 + i, bargeMs: 100 + i * 8);      // 15th=220, 29th=332 > 300 (FAIL)
        }

        ctrl.RecordFalseBargeIn(VoiceAcousticQuadrant.HeadphonesNoisy);
        ctrl.RecordFalseBargeIn(VoiceAcousticQuadrant.SpeakersNoisy);
        ctrl.RecordFalseBargeIn(VoiceAcousticQuadrant.SpeakersNoisy);
        ctrl.RecordSelfTrigger(VoiceAcousticQuadrant.SpeakersNoisy);

        var m = ctrl.GetMetricsSnapshot();
        var hq = m.Quadrants[VoiceAcousticQuadrant.HeadphonesQuiet];
        var hn = m.Quadrants[VoiceAcousticQuadrant.HeadphonesNoisy];
        var sq = m.Quadrants[VoiceAcousticQuadrant.SpeakersQuiet];
        var sn = m.Quadrants[VoiceAcousticQuadrant.SpeakersNoisy];

        Assert(hq.HasRecommendedSamples && hq.BargeInStopLatency.P50Ms == 80 && hq.BargeInStopLatency.P95Ms == 108 && hq.MeetsBargeInTarget,
            $"耳机安静统计异常：P50={hq.BargeInStopLatency.P50Ms}, P95={hq.BargeInStopLatency.P95Ms}");
        Assert(hq.FirstAudioReplyLatency.P50Ms == 115 && hq.FirstAudioReplyLatency.P95Ms == 129,
            $"首音延迟统计异常：P50={hq.FirstAudioReplyLatency.P50Ms}, P95={hq.FirstAudioReplyLatency.P95Ms}");
        Assert(hn.BargeInStopLatency.P95Ms == 196 && hn.MeetsBargeInTarget && hn.FalseBargeInCount == 1,
            "耳机有背景声统计异常");
        Assert(sq.BargeInStopLatency.P95Ms == 274 && sq.MeetsBargeInTarget,
            "外放安静统计异常");
        Assert(sn.BargeInStopLatency.P95Ms == 332 && !sn.MeetsBargeInTarget && sn.FalseBargeInCount == 2 && sn.SelfTriggerCount == 1,
            $"外放有背景声应判定未达标：P95={sn.BargeInStopLatency.P95Ms}");

        Assert(m.TotalFalseBargeIns == 3 && m.TotalSelfTriggers == 1, "误打断与自激总计数错误");
        Assert(!m.AllFourQuadrantsMeetBargeInTarget && !m.SpeakersMeetBargeInTarget, "外放未达标时整体与外放标记必须为 false");
        ctrl.SetAcousticContext(VoiceAudioOutputKind.Speakers, VoiceAcousticEnvironment.Noisy);
        Assert(ctrl.GetMetricsSnapshot().RecommendedModeForCurrentOutput == VoiceInputMode.PushToTalk,
            "外放不合格时应建议保留按键说话模式");

        // All four pass when reset with fast samples
        ctrl.ResetMetrics();
        foreach (var q in VoiceAcousticQuadrant.All)
            RecordRound(q, replyMs: 120, bargeMs: 180);
        var mPass = ctrl.GetMetricsSnapshot();
        Assert(mPass.AllFourQuadrantsMeetBargeInTarget && mPass.AllMeasuredQuadrantsMeetBargeInTarget && mPass.SpeakersMeetBargeInTarget,
            "四象限全部 <=300ms 且零自激时应全部达标");
    }

    private static void TestImmediateDegradationToTextAndSubtitles()
    {
        var clock = new FakeVoiceClock();
        int stopCalls = 0;
        var subtitles = new List<VoiceSubtitleEntry>();
        var ctrl = new VoiceSessionController(clock: clock, onStopPlaybackRequested: () =>
        {
            stopCalls++;
            throw new InvalidOperationException("模拟回调异常，不应导致崩溃");
        });
        ctrl.StateChanged += _ => throw new InvalidOperationException("模拟监听器异常");
        ctrl.SubtitleEmitted += s => subtitles.Add(s);

        void AssertFallback(VoiceSessionSnapshot s, VoiceSessionState expectedState, VoiceFallbackReason expectedReason, string label)
        {
            Assert(s.State == expectedState, $"{label}: 期望 {expectedState}，实际 {s.State}");
            Assert(s.FallbackReason == expectedReason, $"{label}: 期望原因 {expectedReason}，实际 {s.FallbackReason}");
            Assert(!s.IsRecording && !s.IsMicrophoneActive && !s.IsPlayingAudio, $"{label}: 降级后不得继续录音或播音");
            Assert(s.IsTextEntryActive && s.IsSubtitleOutputActive, $"{label}: 降级后必须启用文字入口与字幕输出");
            Assert(s.LatestSubtitle is { IsFallbackNotice: true }, $"{label}: 降级后应输出字幕提示");
        }

        // 1. Explicit Stop during Speaking
        ctrl.Enable();
        ctrl.BeginPushToTalk();
        ctrl.EndPushToTalk();
        ctrl.NotifyFirstAudioReplyStarted("正在播报");
        AssertFallback(ctrl.Stop(), VoiceSessionState.TextFallback, VoiceFallbackReason.ExplicitStop, "明确停止");
        Assert(stopCalls == 1, "明确停止时应触发停播回调且吞掉回调异常不崩溃");
        Assert(ctrl.TryResumeFromFallback() && ctrl.State == VoiceSessionState.Idle, "停止后应可显式恢复");

        // 2. Mute & Unmute
        AssertFallback(ctrl.SetMuted(true), VoiceSessionState.Muted, VoiceFallbackReason.Muted, "静音");
        Assert(!ctrl.NotifyFirstAudioReplyStarted("仅字幕输出"), "静音期间不得进入 Speaking");
        Assert(ctrl.GetSnapshot().LatestSubtitle?.Text == "仅字幕输出", "静音期间仍应输出字幕");
        Assert(ctrl.SetMuted(false).State == VoiceSessionState.Idle, "取消静音应回到 Idle");

        // 3. Meeting mode (must NOT auto-reopen mic when ended)
        ctrl.BeginPushToTalk();
        AssertFallback(ctrl.SetMeetingMode(true), VoiceSessionState.TextFallback, VoiceFallbackReason.MeetingMode, "会议模式");
        Assert(ctrl.SetMeetingMode(false).State == VoiceSessionState.TextFallback, "退出会议模式不应自动重开麦克风");
        Assert(ctrl.TryResumeFromFallback(), "退出会议模式后可显式恢复");

        // 4. Missing microphone
        AssertFallback(ctrl.SetMicrophoneAvailability(false), VoiceSessionState.TextFallback, VoiceFallbackReason.NoMicrophone, "无麦克风");
        ctrl.SetMicrophoneAvailability(true);
        Assert(ctrl.TryResumeFromFallback(), "恢复麦克风后可显式恢复");

        // 5. Device disabled
        AssertFallback(ctrl.SetDeviceEnabled(false), VoiceSessionState.TextFallback, VoiceFallbackReason.DeviceDisabled, "设备禁用");
        ctrl.SetDeviceEnabled(true);
        Assert(ctrl.TryResumeFromFallback(), "重新启用设备后可显式恢复");

        // 6. Network offline
        AssertFallback(ctrl.SetNetworkAvailable(false), VoiceSessionState.TextFallback, VoiceFallbackReason.NetworkOffline, "断网");
        Assert(ctrl.TrySubmitTextMessage("断网时用文字输入", out var userSub) && userSub?.Speaker == "user", "断网退文字后文字输入应可用");
        ctrl.SetNetworkAvailable(true);
        Assert(ctrl.TryResumeFromFallback(), "恢复网络后可显式恢复");

        // 7. Model unavailable & provider failure
        AssertFallback(ctrl.SetModelAvailable(false), VoiceSessionState.TextFallback, VoiceFallbackReason.ModelUnavailable, "模型缺失");
        ctrl.SetModelAvailable(true);
        Assert(ctrl.TryResumeFromFallback(), "模型就绪后可恢复");
        AssertFallback(ctrl.ReportProviderFailure("sidecar exited"), VoiceSessionState.TextFallback, VoiceFallbackReason.ProviderFailure, "服务异常");

        Assert(subtitles.Count >= 8, "应记录各次降级字幕提示");
    }

    private static void TestVoiceAuthorizationGuardHardRedLine()
    {
        Assert(VoiceAuthorizationGuard.HighRiskCategories.Count == 7, "应包含全部 7 类高危操作");

        foreach (var cat in VoiceAuthorizationGuard.HighRiskCategories)
        {
            foreach (var src in new[] { VoiceRequestSource.Voice, VoiceRequestSource.VoiceTranscript })
            {
                // Even with a spoofed HasTrustedUiConfirmationToken = true, voice origin MUST be denied!
                var decision = VoiceAuthorizationGuard.Evaluate(
                    new VoiceActionRequest($"act-{cat}", cat, src, "voice attempt", HasTrustedUiConfirmationToken: true));
                Assert(!decision.Allowed, $"语音来源的高危操作 {cat}({src}) 必须一律拒绝");
                Assert(decision.RequiresTrustedUiConfirmation, $"语音高危操作 {cat} 必须返回 RequiresTrustedUiConfirmation=true");
                Assert(decision.IsHighRisk, $"{cat} 必须标记 IsHighRisk=true");
            }

            var uiNoToken = VoiceAuthorizationGuard.Evaluate(
                new VoiceActionRequest($"ui-{cat}", cat, VoiceRequestSource.TrustedUi, HasTrustedUiConfirmationToken: false));
            Assert(!uiNoToken.Allowed && uiNoToken.RequiresTrustedUiConfirmation, $"受信界面无确认令牌时 {cat} 必须拒绝");

            var uiWithToken = VoiceAuthorizationGuard.Evaluate(
                new VoiceActionRequest($"ui-ok-{cat}", cat, VoiceRequestSource.TrustedUi, HasTrustedUiConfirmationToken: true));
            Assert(uiWithToken.Allowed && !uiWithToken.RequiresTrustedUiConfirmation, $"受信界面携带确认令牌时 {cat} 应放行");
        }

        // Fail-closed on Unknown, out-of-range enum, null, empty ActionId
        var unknown = VoiceAuthorizationGuard.Evaluate(new VoiceActionRequest("x", VoiceActionCategory.Unknown, VoiceRequestSource.TrustedUi, HasTrustedUiConfirmationToken: true));
        Assert(!unknown.Allowed && unknown.RequiresTrustedUiConfirmation, "Unknown 必须 fail-closed");

        var bogus = VoiceAuthorizationGuard.Evaluate(new VoiceActionRequest("y", (VoiceActionCategory)777, VoiceRequestSource.Voice));
        Assert(!bogus.Allowed && bogus.RequiresTrustedUiConfirmation, "越界枚举值必须 fail-closed");

        var empty = VoiceAuthorizationGuard.Evaluate(new VoiceActionRequest(" ", VoiceActionCategory.ReadOnlyQuery, VoiceRequestSource.Voice));
        Assert(!empty.Allowed && empty.RequiresTrustedUiConfirmation, "空 ActionId 必须 fail-closed");

        // Safe non-privileged categories allowed via voice
        foreach (var safe in new[] { VoiceActionCategory.ReadOnlyQuery, VoiceActionCategory.LocalCompanionFeedback, VoiceActionCategory.SubtitleOrChat })
        {
            var ok = VoiceAuthorizationGuard.Evaluate(new VoiceActionRequest($"safe-{safe}", safe, VoiceRequestSource.Voice));
            Assert(ok.Allowed && !ok.RequiresTrustedUiConfirmation && !ok.IsHighRisk, $"低风险 {safe} 应允许语音执行");
        }

        // Action name classifier sanity
        Assert(VoiceAuthorizationGuard.ClassifyActionName("switch_account") == VoiceActionCategory.AccountOperation, "切号识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("读取凭据") == VoiceActionCategory.CredentialAccess, "凭据识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("approve_tool") == VoiceActionCategory.ApprovalGrant, "审批识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("write_file") == VoiceActionCategory.FileWrite, "写入识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("run_powershell_command") == VoiceActionCategory.CommandExecution, "命令识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("开启远控") == VoiceActionCategory.RemoteControl, "远控识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("upload_logs") == VoiceActionCategory.ExternalSend, "外发识别错误");
        Assert(VoiceAuthorizationGuard.ClassifyActionName("mystery_op") == VoiceActionCategory.Unknown, "未知操作应归类为 Unknown");
    }

    private static void TestBackendSelectorTieringAndNoSilentPaidCloud()
    {
        var rtx5070Ti = VoiceHardwareProfile.FromDxgiAdapter(
            new DxgiAdapterInfo(0, "NVIDIA GeForce RTX 5070 Ti", 0x10DE, 0x2C05, 16UL * 1024 * 1024 * 1024, false, 1, Array.Empty<DxgiOutputInfo>()),
            isNetworkAvailable: true);
        var gt730 = new VoiceHardwareProfile("NVIDIA GeForce GT 730", 4UL * 1024 * 1024 * 1024, false, IsNetworkAvailable: true);
        var gt730Offline = gt730 with { IsNetworkAvailable = false };
        var noGpuOffline = new VoiceHardwareProfile("Microsoft Basic Render Driver", 0, IsSoftwareAdapter: true, IsNetworkAvailable: false);

        var miniCpm = new VoiceModelCandidate("minicpm-o-q4", "MiniCPM-o 8B Q4", true, VoiceBillingClass.FreeLocal, IsReady: true, RequiresNetwork: false, DuplexKind: VoiceDuplexModelKind.MiniCpmOQuantized, MinimumVramMiB: 12 * 1024);
        var personaPlex = new VoiceModelCandidate("personaplex-7b", "PersonaPlex 7B", true, VoiceBillingClass.FreeLocal, IsReady: true, RequiresNetwork: false, DuplexKind: VoiceDuplexModelKind.PersonaPlex7B, MinimumVramMiB: 12 * 1024);
        var edgeTts = new VoiceModelCandidate("edge-tts", "Edge TTS", false, VoiceBillingClass.FreeService, IsReady: true, RequiresNetwork: true, TtsKind: VoiceTtsEngineKind.EdgeTts);
        var kokoro = new VoiceModelCandidate("kokoro-82m", "Kokoro Offline", true, VoiceBillingClass.FreeLocal, IsReady: true, RequiresNetwork: false, TtsKind: VoiceTtsEngineKind.KokoroOffline);
        var whisper = new VoiceModelCandidate("whisper-small", "Whisper Small", true, VoiceBillingClass.FreeLocal, IsReady: true, RequiresNetwork: false, AsrKind: VoiceAsrEngineKind.LocalWhisper);
        var paidTtsUnauthorized = new VoiceModelCandidate("paid-cloud-tts", "Paid Cloud TTS", false, VoiceBillingClass.PaidCloud, IsReady: true, RequiresNetwork: true, TtsKind: VoiceTtsEngineKind.CosyVoice, IsUserExplicitlyAuthorized: false);
        var paidTtsAuthorized = paidTtsUnauthorized with { IsUserExplicitlyAuthorized = true };

        // 1. RTX 5070 Ti + ready local duplex -> FullDuplexLocal (prefers MiniCPM-o)
        var sHome = VoiceBackendSelector.Select(rtx5070Ti, new VoiceModelInventory([personaPlex, miniCpm], [whisper], [edgeTts]));
        Assert(sHome.Tier == VoicePipelineTier.FullDuplexLocal && sHome.SelectedDuplex?.ModelId == "minicpm-o-q4" && !sHome.UseTextFallback && !sHome.UsedPaidCloud,
            $"5070 Ti 应选全双工 MiniCPM-o，实际 {sHome.Tier}/{sHome.SelectedDuplex?.ModelId}");
        Assert(sHome.RecommendedInputMode == VoiceInputMode.PushToTalk, "全双工默认仍推荐按键说话起步");

        // 2. RTX 5070 Ti + only PersonaPlex ready
        var sHome2 = VoiceBackendSelector.Select(rtx5070Ti, new VoiceModelInventory([miniCpm with { IsReady = false }, personaPlex]));
        Assert(sHome2.Tier == VoicePipelineTier.FullDuplexLocal && sHome2.SelectedDuplex?.ModelId == "personaplex-7b",
            "5070 Ti 应选就绪的 PersonaPlex 7B");

        // 3. GT 730 + duplex present -> must drop to SerialStreaming
        var sOffice = VoiceBackendSelector.Select(gt730, new VoiceModelInventory([miniCpm], [whisper], [edgeTts]));
        Assert(sOffice.Tier == VoicePipelineTier.SerialStreaming && sOffice.SelectedTts?.ModelId == "edge-tts" && sOffice.SelectedAsr?.ModelId == "whisper-small",
            $"GT 730 应选串行流式，实际 {sOffice.Tier}");

        // 4. Offline GT 730 / no dGPU -> skips online Edge TTS, uses offline Kokoro
        var sOffline = VoiceBackendSelector.Select(noGpuOffline, new VoiceModelInventory([miniCpm], [whisper], [edgeTts, kokoro]));
        Assert(sOffline.Tier == VoicePipelineTier.SerialStreaming && sOffline.SelectedTts?.ModelId == "kokoro-82m",
            $"断网无独显应选离线 Kokoro，实际 {sOffline.Tier}/{sOffline.SelectedTts?.ModelId}");

        // 5. Missing models + ONLY unauthorized paid cloud -> MUST fall back to TextOnly!
        var sNoSilentPaid = VoiceBackendSelector.Select(rtx5070Ti, new VoiceModelInventory(
            [miniCpm with { IsReady = false }],
            [whisper with { IsReady = false }],
            [edgeTts with { IsReady = false }, paidTtsUnauthorized]));
        Assert(sNoSilentPaid.Tier == VoicePipelineTier.TextOnly && sNoSilentPaid.UseTextFallback && !sNoSilentPaid.UsedPaidCloud,
            "模型缺失时严禁静默切到收费云接口，必须退文字");
        Assert(sNoSilentPaid.SkippedReasons.Any(r => r.Contains("paid_cloud_blocked", StringComparison.Ordinal)),
            "跳过原因应明确记录拦截收费云接口");

        // Even if candidate flag is true, global AllowUserAuthorizedPaidCloud=false still blocks
        var sBlockedByGlobal = VoiceBackendSelector.Select(gt730, new VoiceModelInventory(null, null, [paidTtsAuthorized], AllowUserAuthorizedPaidCloud: false));
        Assert(sBlockedByGlobal.Tier == VoicePipelineTier.TextOnly && !sBlockedByGlobal.UsedPaidCloud,
            "未开启 AllowUserAuthorizedPaidCloud 时不得使用收费云接口");

        // Explicit user authorization on both inventory & candidate allows paid cloud
        var sAuthorized = VoiceBackendSelector.Select(gt730, new VoiceModelInventory(null, null, [paidTtsAuthorized], AllowUserAuthorizedPaidCloud: true));
        Assert(sAuthorized.Tier == VoicePipelineTier.SerialStreaming && sAuthorized.UsedPaidCloud,
            "用户显式双确认授权后才可使用自配收费云 TTS");

        // Offline with only online Edge TTS -> TextOnly
        var sOfflineMissing = VoiceBackendSelector.Select(gt730Offline, new VoiceModelInventory(null, [whisper], [edgeTts]));
        Assert(sOfflineMissing.Tier == VoicePipelineTier.TextOnly && sOfflineMissing.UseTextFallback, "断网且无离线 TTS 应退文字");
    }

    private static void TestAudio2FaceParsingClampingSortingSmoothingAndSafety()
    {
        // Out-of-order frames, duplicate timestamp (latest wins), out-of-range weights,
        // and tainted audio/credential fields that MUST be stripped.
        string json = """
        {
          "blendshapeNames": ["jawOpen", "mouthPucker", "eyeBlinkLeft"],
          "audioBase64": "AAAA////RAW_AUDIO_MUST_DROP",
          "apiKey": "secret-must-drop",
          "frames": [
            { "timestampMs": 66.6, "weights": [1.8, -0.4, 0.5], "emotions": { "joy": 2.5, "anger": -0.2, "token": 1.0 }, "waveform": [0.1, -0.2] },
            { "timeCode": 0.0, "weights": [0.2, 0.0, 0.0], "token": "tok-must-drop" },
            { "timestampUs": 33300, "weights": [0.4, 0.1, 0.0], "pcm": "dropme" },
            { "timestampUs": 33300, "weights": [0.9, 0.0, 0.0] }
          ]
        }
        """;

        Assert(Audio2FaceVisemeMapper.TryParseFramesJson(json, out var frames, out var err), $"解析失败：{err}");
        Assert(frames.Count == 3, $"重复时间戳合并后应为 3 帧，实际 {frames.Count}");
        Assert(frames[0].TimestampUs == 0 && frames[1].TimestampUs == 33_300 && frames[2].TimestampUs == 66_600,
            "帧时间戳未按升序排列");
        Assert(MathF.Abs(frames[1].GetChannel("jawOpen") - 0.9f) < 1e-5f, "同时间戳应保留最新帧 (0.9)");
        Assert(frames[2].GetChannel("jawOpen") == 1.0f && frames[2].GetChannel("mouthPucker") == 0.0f,
            "权重必须钳制到 [0, 1]");
        Assert(frames[2].Emotion is { } emo && emo.Get("joy") == 1.0f && emo.Get("anger") == 0.0f && !emo.Scores.ContainsKey("token"),
            "Audio2Emotion 必须钳制到 [0, 1] 且忽略非白名单键");

        // NaN / Infinity safety on raw array
        var nanFrame = Audio2FaceVisemeMapper.FromArray(-500, [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1.5f, 0.3f]);
        Assert(nanFrame.TimestampUs == 0, "负时间戳应钳制为 0");
        Assert(nanFrame.GetChannel(0) == 0f && nanFrame.GetChannel(1) == 0f && nanFrame.GetChannel(2) == 0f && nanFrame.GetChannel(3) == 1f,
            "NaN/Infinity 必须清理为 0，超上限钳制为 1");

        // Exponential smoothing (attack=0.5, release=0.25)
        var mapper = new Audio2FaceVisemeMapper(new VisemeSmoothingOptions(AttackAlpha: 0.5f, ReleaseAlpha: 0.25f));
        var f0 = mapper.SmoothFrame(Audio2FaceVisemeMapper.FromDictionary(0, new Dictionary<string, float> { ["jawOpen"] = 0.2f }));
        var f1 = mapper.SmoothFrame(Audio2FaceVisemeMapper.FromDictionary(33_300, new Dictionary<string, float> { ["jawOpen"] = 1.0f }));
        var f2 = mapper.SmoothFrame(Audio2FaceVisemeMapper.FromDictionary(66_600, new Dictionary<string, float> { ["jawOpen"] = 0.2f }));
        Assert(MathF.Abs(f0.GetChannel("jawOpen") - 0.2f) < 1e-5f, "首帧不应滞后衰减");
        Assert(MathF.Abs(f1.GetChannel("jawOpen") - 0.6f) < 1e-5f, $"上升平滑期望 0.6，实际 {f1.GetChannel("jawOpen")}");
        Assert(MathF.Abs(f2.GetChannel("jawOpen") - 0.5f) < 1e-5f, $"下降平滑期望 0.5，实际 {f2.GetChannel("jawOpen")}");

        // Outbound stage JSON must pass safety validator & reject tainted payloads
        var packet = mapper.MapFrame("utt-1", frames[2], VoiceVisemeCapabilityProfile.FullArkit52, applySmoothing: false);
        string safeJson = packet.ToSafeStageJson();
        Assert(StageVisemePacket.ValidateSafeStagePayloadJson(safeJson, out var v1), $"安全舞台载荷未通过校验：{v1}");
        Assert(!safeJson.Contains("RAW_AUDIO", StringComparison.Ordinal) && !safeJson.Contains("secret-must-drop", StringComparison.Ordinal),
            "舞台载荷绝不得携带原始音频或凭据");
        Assert(!StageVisemePacket.ValidateSafeStagePayloadJson("""{"timestampUs":0,"audioBase64":"AA=="}""", out _), "应拦截 audioBase64");
        Assert(!StageVisemePacket.ValidateSafeStagePayloadJson("""{"timestampUs":0,"nested":{"access_token":"abc"}}""", out _), "应拦截 access_token");
        Assert(!StageVisemePacket.ValidateSafeStagePayloadJson("""{"timestampUs":0,"waveform":[0.1]}""", out _), "应拦截 waveform");

        // Top-level array + dictionary blendShapes format
        string arrayJson = """[{"timeCode":0.05,"blendShapes":{"jawOpen":0.7,"mouth_funnel":0.6}}]""";
        Assert(Audio2FaceVisemeMapper.TryParseFramesJson(arrayJson, out var arrFrames, out _) && arrFrames.Count == 1,
            "应支持顶层数组 + blendShapes 字典格式");
        Assert(arrFrames[0].TimestampUs == 50_000 && MathF.Abs(arrFrames[0].GetChannel("mouthFunnel") - 0.6f) < 1e-5f,
            "应归一化识别 mouth_funnel");
    }

    private static void TestAudio2FaceDegradationToFiveVowelsAndSubtitleOnly()
    {
        var mapper = new Audio2FaceVisemeMapper(VisemeSmoothingOptions.None);

        var frameAa = Audio2FaceVisemeMapper.FromDictionary(1000, new Dictionary<string, float> { ["jawOpen"] = 0.95f });
        var frameIh = Audio2FaceVisemeMapper.FromDictionary(2000, new Dictionary<string, float> { ["mouthStretchLeft"] = 0.9f, ["mouthStretchRight"] = 0.9f, ["jawOpen"] = 0.15f });
        var frameOu = Audio2FaceVisemeMapper.FromDictionary(3000, new Dictionary<string, float> { ["mouthPucker"] = 0.9f });
        var frameEe = Audio2FaceVisemeMapper.FromDictionary(4000, new Dictionary<string, float> { ["mouthLowerDownLeft"] = 0.8f, ["mouthLowerDownRight"] = 0.8f, ["mouthUpperUpLeft"] = 0.8f, ["mouthUpperUpRight"] = 0.8f, ["mouthStretchLeft"] = 0.5f, ["mouthStretchRight"] = 0.5f, ["jawOpen"] = 0.4f });
        var frameOh = Audio2FaceVisemeMapper.FromDictionary(5000, new Dictionary<string, float> { ["mouthFunnel"] = 0.9f, ["jawOpen"] = 0.4f });

        // VRM 5 vowels
        var vrmCap = VoiceVisemeCapabilityProfile.VrmStandardFiveVowels;
        Assert(mapper.MapFrame("u", frameAa, vrmCap).DominantPhoneme == "aa", "应映射为主元音 aa");
        Assert(mapper.MapFrame("u", frameIh, vrmCap).DominantPhoneme == "ih", "应映射为主元音 ih");
        Assert(mapper.MapFrame("u", frameOu, vrmCap).DominantPhoneme == "ou", "应映射为主元音 ou");
        Assert(mapper.MapFrame("u", frameEe, vrmCap).DominantPhoneme == "ee", "应映射为主元音 ee");
        Assert(mapper.MapFrame("u", frameOh, vrmCap).DominantPhoneme == "oh", "应映射为主元音 oh");

        var pAa = mapper.MapFrame("u", frameAa, vrmCap);
        Assert(pAa.OutputMode == VoiceExpressionOutputMode.VrmFiveVowels && !pAa.NeedsSubtitleOnly && pAa.ChannelWeights.Count == 5,
            "VRM 能力应输出 5 个标准元音通道");

        // Interop with FiveLayerPoseBlender contract
        var lipSync = pAa.ToSpeechLipSyncInput(0.8f);
        Assert(MathF.Abs(lipSync.OverallWeight01 - 0.8f) < 1e-5f && lipSync.MouthWeights.ContainsKey("aa"),
            "ToSpeechLipSyncInput 应兼容 FiveLayerPoseBlender");

        // Partial vowels via missingChannels
        var partialCap = VoiceVisemeCapabilityProfile.FromTierAndMissingChannels(CharacterCapabilityTier.Expression, ["ou", "ee"]);
        var pPartial = mapper.MapFrame("u", frameOu, partialCap);
        Assert(pPartial.OutputMode == VoiceExpressionOutputMode.VrmFiveVowels && !pPartial.ChannelWeights.ContainsKey("ou") && !pPartial.ChannelWeights.ContainsKey("ee"),
            "缺失的 ou/ee 通道不应被发出");

        // MouthOpenOnly fallback
        var openOnly = mapper.MapFrame("u", frameAa, VoiceVisemeCapabilityProfile.MouthOpenOnly);
        Assert(openOnly.OutputMode == VoiceExpressionOutputMode.MouthOpenness && !openOnly.NeedsSubtitleOnly && openOnly.ChannelWeights.ContainsKey("mouthOpen"),
            "仅嘴部开度能力应降级为 MouthOpenness");

        // Missing lip sync -> NeedsSubtitleOnly = true
        var noLip = mapper.MapFrame("u", frameAa, VoiceVisemeCapabilityProfile.FromTierAndMissingChannels(CharacterCapabilityTier.Expression, ["lip_sync"]));
        Assert(noLip.OutputMode == VoiceExpressionOutputMode.SubtitleOnly && noLip.NeedsSubtitleOnly && noLip.ChannelWeights.Count == 0,
            "缺口型通道必须标记 NeedsSubtitleOnly=true");

        var humanoidOnly = mapper.MapFrame("u", frameAa, VoiceVisemeCapabilityProfile.FromTierAndMissingChannels(CharacterCapabilityTier.Humanoid));
        Assert(humanoidOnly.NeedsSubtitleOnly && humanoidOnly.OutputMode == VoiceExpressionOutputMode.SubtitleOnly,
            "Humanoid 级别无表情能力必须标记 NeedsSubtitleOnly=true");

        // Envelope / phoneme hint fallback (no raw audio waveform)
        var envPkt = mapper.MapEnvelopeOrPhoneme("u", 9000, 0.72f, "o", vrmCap);
        Assert(envPkt.DominantPhoneme == "oh" && envPkt.OutputMode == VoiceExpressionOutputMode.VrmFiveVowels,
            "音素提示 o 应映射为 oh");

        // Full ARKit 52
        var fullPkt = mapper.MapFrame("u", frameAa, VoiceVisemeCapabilityProfile.FullArkit52);
        Assert(fullPkt.OutputMode == VoiceExpressionOutputMode.Arkit52Full && fullPkt.ChannelWeights.Count == 52 && !fullPkt.NeedsSubtitleOnly,
            $"FullArkit52 应输出 52 通道，实际 {fullPkt.ChannelWeights.Count}");

        // Real built-in VRM integration (located relative to AppContext.BaseDirectory)
        string? vrmPath = TryFindBuiltInVrm("Sendagaya_Shibu.vrm");
        if (vrmPath is not null)
        {
            Assert(CharacterCapabilityInspector.TryInspectFile(vrmPath, out var report, out var rErr) && report is not null, $"体检内置 VRM 失败：{rErr}");
            var realCap = VoiceVisemeCapabilityProfile.FromCapabilityReport(report!);
            var realPkt = mapper.MapFrame("u", frameAa, realCap);
            Assert(!realCap.SupportsFullArkit52 && realPkt.OutputMode == VoiceExpressionOutputMode.VrmFiveVowels && !realPkt.NeedsSubtitleOnly,
                $"内置 VRM 应自动降级为五元音模式，实际 {realPkt.OutputMode}");
        }
    }

    private static async Task TestLocalVoiceSidecarClientLoopbackAndMockServerAsync()
    {
        // Loopback-only validation
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("0.0.0.0", 8080, out _, out var f1, out _) && f1 == VoiceSidecarFailureKind.NonLoopbackRejected, "应拒绝 0.0.0.0");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("192.168.1.5", 8080, out _, out var f2, out _) && f2 == VoiceSidecarFailureKind.NonLoopbackRejected, "应拒绝局域网 IP");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("example.com", 8080, out _, out var f3, out _) && f3 == VoiceSidecarFailureKind.NonLoopbackRejected, "应拒绝公网域名");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("localhost", 8080, out _, out var f4, out _) && f4 == VoiceSidecarFailureKind.NonLoopbackRejected, "应严格限定 127.0.0.1");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("::1", 8080, out _, out var f5, out _) && f5 == VoiceSidecarFailureKind.NonLoopbackRejected, "应严格限定 127.0.0.1");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("127.0.0.2", 8080, out _, out var f6, out _) && f6 == VoiceSidecarFailureKind.NonLoopbackRejected, "应严格限定 127.0.0.1");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackEndpoint("127.0.0.1", 0, out _, out var f7, out _) && f7 == VoiceSidecarFailureKind.InvalidEndpoint, "应拒绝端口 0");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackUri("https://127.0.0.1:8080/", out _, out _, out _), "应拒绝非 http");
        Assert(!LocalVoiceSidecarClient.TryValidateLoopbackUri("http://user:pass@127.0.0.1:8080/", out _, out _, out _), "应拒绝带凭据 URI");

        // StartInfo hygiene
        var psi = LocalVoiceSidecarClient.BuildSidecarStartInfo(new VoiceSidecarOptions(Enabled: true, Port: 12345, ExecutablePath: "voice-sidecar.exe", Arguments: ["--port", "12345"]));
        Assert(!psi.UseShellExecute && psi.CreateNoWindow && psi.WindowStyle == ProcessWindowStyle.Hidden, "侧车启动参数必须隐藏无窗口且禁用 ShellExecute");

        await using var server = new LoopbackMockHttpServer(async (route, body, ct) =>
        {
            if (route == "GET /health")
                return (200, """{"status":"ok","modelId":"minicpm-o-q4","ready":true,"supportsDuplex":true,"supportsAudio2Face":true}""");
            if (route == "POST /v1/voice/interrupt")
                return (200, """{"interrupted":true}""");
            if (route == "POST /v1/voice/tts")
            {
                string b64 = Convert.ToBase64String([1, 2, 3, 4]);
                return (200, $"{{\"audioBase64\":\"{b64}\",\"sampleRateHz\":24000,\"subtitleSegment\":\"你好\",\"timestampUs\":12000}}");
            }
            if (route == "POST /v1/voice/a2f")
                return (200, """{"frames":[{"timestampUs":0,"blendShapes":{"jawOpen":0.85}},{"timestampUs":33333,"blendShapes":{"mouthPucker":0.75}}]}""");
            if (route == "GET /slow")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                return (200, "{}");
            }
            if (route == "GET /error")
                return (503, """{"error":"busy"}""");
            return (404, "{}");
        });

        // Default-off client must NOT hit server or spawn processes
        using (var disabled = new LocalVoiceSidecarClient(new VoiceSidecarOptions(Enabled: false, Port: server.Port)))
        {
            var h = await disabled.CheckHealthAsync();
            Assert(!h.Success && h.FailureKind == VoiceSidecarFailureKind.Disabled && h.FallbackToText, "默认关闭不得发起请求");
            Assert(!disabled.TryStartProcess(out _, out var pf, out _) && pf == VoiceSidecarFailureKind.Disabled, "默认关闭不得启动子进程");
            Assert(server.RequestCount == 0, "默认关闭时 Mock 服务器不应收到任何请求");
        }

        // Enabled client on dynamic ephemeral loopback port
        using var client = new LocalVoiceSidecarClient(new VoiceSidecarOptions(
            Enabled: true,
            Host: "127.0.0.1",
            Port: server.Port,
            ExecutablePath: "nonexistent-voice-sidecar-binary.exe",
            RequestTimeout: TimeSpan.FromSeconds(3)));

        Assert(!client.TryStartProcess(out _, out var missFail, out _) && missFail == VoiceSidecarFailureKind.ExecutableMissing,
            "缺失可执行文件应返回 ExecutableMissing");

        var health = await client.CheckHealthAsync();
        Assert(health.Success && health.Value is { Ready: true, SupportsDuplex: true, SupportsAudio2Face: true, ModelId: "minicpm-o-q4" },
            $"健康检查失败：{health.Message}");

        var interrupt = await client.InterruptAsync("sess-1");
        Assert(interrupt.Success && interrupt.Value!.Contains("interrupted", StringComparison.Ordinal), $"打断请求失败：{interrupt.Message}");

        var tts = await client.SynthesizeAsync(new VoiceTtsRequest("你好", "zh-female", 1.0f, "zh-CN"));
        Assert(tts.Success && tts.Value is { SampleRateHz: 24000, SubtitleSegment: "你好" } && tts.Value.AudioBytes.Length == 4,
            $"TTS 请求失败：{tts.Message}");

        var a2f = await client.RequestAudio2FaceJsonAsync("utt-42", 30);
        Assert(a2f.Success && Audio2FaceVisemeMapper.TryParseFramesJson(a2f.Value!, out var a2fFrames, out _) && a2fFrames.Count == 2,
            $"A2F 侧车响应解析失败：{a2f.Message}");

        var errResp = await client.SendAsync(HttpMethod.Get, "/error");
        Assert(!errResp.Success && errResp.FailureKind == VoiceSidecarFailureKind.HttpError && errResp.HttpStatusCode == 503 && errResp.FallbackToText,
            "HTTP 503 应返回 HttpError 并指示回退文字");

        // Path traversal / scheme escape rejected before network
        int countBefore = server.RequestCount;
        var badPath = await client.SendAsync(HttpMethod.Get, "/../secret");
        Assert(!badPath.Success && badPath.FailureKind == VoiceSidecarFailureKind.InvalidEndpoint, "应拒绝路径穿越");
        var badProto = await client.SendAsync(HttpMethod.Get, "//example.com/x");
        Assert(!badProto.Success && badProto.FailureKind == VoiceSidecarFailureKind.InvalidEndpoint, "应拒绝协议相对 URL");
        Assert(server.RequestCount == countBefore, "非法路径不得发起任何网络请求");

        // Explicit cancellation
        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        var sw = Stopwatch.StartNew();
        var slowResp = await client.SendAsync(HttpMethod.Get, "/slow", ct: cancelCts.Token);
        sw.Stop();
        Assert(!slowResp.Success && slowResp.FailureKind == VoiceSidecarFailureKind.Cancelled && slowResp.FallbackToText,
            $"显式取消应返回 Cancelled，实际 {slowResp.FailureKind}");
        Assert(sw.ElapsedMilliseconds < 2000, $"显式取消耗时过长：{sw.ElapsedMilliseconds}ms");
    }

    private static string? TryFindBuiltInVrm(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir.FullName, "assets", "models", fileName);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        string local = Path.Combine(AppContext.BaseDirectory, "models", fileName);
        return File.Exists(local) ? local : null;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
