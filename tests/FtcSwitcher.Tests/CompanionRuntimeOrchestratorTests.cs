using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Forms;
using FtcSwitcher.Agents;
using FtcSwitcher.Companion;
using FtcSwitcher.Extensions;
using FtcSwitcher.Memory;
using FtcSwitcher.True3D;
using FtcSwitcher.Voice;

namespace FtcSwitcher.Tests;

internal static class CompanionRuntimeOrchestratorTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);

    public static int RunCli()
    {
        var cases = new (string Name, Action Test)[]
        {
            ("1. 纯工具冷启动零开销校验与回退纯工具自动停采（独立远控不变）", TestPureToolColdStartZeroOverheadAndModeDowngrade),
            ("2. 多源 Agent（Codex/Claude/Antigravity Hook + 只读 ACP）去重与越权自动批准拦截", TestMultiSourceAgentHookAndReadOnlyAcpOrchestration),
            ("3. 一键会议模式全链路原子静默与退出合并摘要（零积压连播）", TestMeetingModeAtomicFullChainSilenceAndExitSummary),
            ("4. 反作弊进程命中（vgc/EAC/BEService）全链路静默与安全恢复", TestAntiCheatAtomicFullChainSilenceAndRecovery),
            ("5. GBNF 本地解码默认关闭零网络回退规则树与合法/非法输出安全过滤", TestConstrainedDecoderDefaultOffInstantFallbackAndSafetyFiltering),
            ("6. 记忆治理边界（偏好落库、凭据/绝对路径/SessionEphemeral 拦截）与 WorkRuleGuard Diff 确认", TestMemoryGovernanceBoundariesAndWorkRuleGuard),
            ("7. BuildControlCenterServices 零胶水直连真实 AetherControlCenterForm（STA + 关窗不误释放）", TestBuildControlCenterServicesLiveUiStaIntegrationAndOwnershipIsolation),
            ("8. 完整 Dispose() 全子系统回收与并发重复释放幂等性", TestDisposeIdempotencyAndFullCleanup)
        };

        int passed = 0;
        int failed = 0;
        foreach (var (name, test) in cases)
        {
            try
            {
                RunOnSta(test);
                passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                Console.Error.WriteLine(ex.StackTrace);
            }
        }

        Console.WriteLine($"COMPANION_RUNTIME_SUMMARY: passed={passed}, failed={failed}");
        if (failed == 0)
        {
            Console.WriteLine("COMPANION_RUNTIME_ORCHESTRATOR_TESTS_PASS");
            return 0;
        }
        return 1;
    }

    // ==================== 1. PureTool Cold Start & Safe Downgrade ====================

    private static void TestPureToolColdStartZeroOverheadAndModeDowngrade()
    {
        // Zero-argument production instantiation must be safe, zero-GPU, zero-network, zero-capture, zero-voice.
        using (var prodRuntime = new AetherCompanionRuntime())
        {
            var snap = prodRuntime.GetRuntimeSnapshot();
            Assert(snap.Mode == CompanionMode.PureTool, $"默认冷启动模式必须为 PureTool，实际 {snap.Mode}");
            Assert(prodRuntime.StageRouter.ActiveBackend is null && !snap.IsStageBackendReady, "冷启动不得启动任何 GPU/3D 舞台后端");
            Assert(snap.StageRunState == StageRunState.S3Hibernated, $"纯工具冷启动运行态应为 S3Hibernated，实际 {snap.StageRunState}");
            Assert(snap.IsTopMostHidden, "纯工具冷启动必须保持 TOPMOST 隐藏");
            Assert(!snap.IsOtlpRunning && snap.OtlpBoundPort == 0, "OTLP 回环接收器必须默认关闭");
            Assert(!snap.IsWindowWatchEnabled && !snap.IsWindowWatchAuthorized && !snap.IsWindowWatchCapturing, "单窗陪看必须默认关闭");
            Assert(!snap.IsVoiceEnabled && !snap.IsVoiceRecording && snap.VoiceState == VoiceSessionState.Disabled, "语音会话必须默认关闭");
            Assert(prodRuntime.VoiceController.Mode == VoiceInputMode.PushToTalk, "语音输入默认必须为按住说话 PTT");
            Assert(!snap.IsLocalLlmEnabled, "本地 LLM 解码必须默认关闭");
            Assert(!snap.EcosystemLevers.WorkerWWallpaperEnabled
                && !snap.EcosystemLevers.Spout2ShareEnabled
                && !snap.EcosystemLevers.VTubeStudioBridgeEnabled
                && !snap.EcosystemLevers.WasmPluginSandboxEnabled,
                "四大生态杠杆必须默认全部关闭");
            Assert(!snap.IsGitWatcherAttached && !snap.IsGitWatcherRunning, "Git 监听默认按需不挂载");
            Assert(!snap.IsSmtcEnabled, "纯工具冷启动 SMTC 应关闭");
            Assert(!snap.IsDisposed, "新实例不应处于已释放状态");
        }

        // Verify switching InteractiveCompanion -> PureTool shuts down high-sensitivity subsystems without touching RemoteControl.
        var now = BaseUtc;
        var watchHwnd = new IntPtr(0x2001);
        var watchProbe = new FakeWindowWatchProbe(watchHwnd);
        watchProbe.SetWindow(new WatchWindowInfo(watchHwnd, "Code.exe", "demo-repo - Visual Studio Code", IsAlive: true, ProcessId: 4001));
        FakeStageBackend? createdStage = null;
        FakeCapturer? createdCapturer = null;

        using var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialRemoteControlEnabled: true,
            UtcNow: () => now,
            StageRouterOptions: new StageBackendRouterOptions(
                InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
                BackendFactory: route =>
                {
                    var fb = new FakeStageBackend(route);
                    createdStage = fb;
                    return fb;
                }),
            WindowWatchProbe: watchProbe,
            WindowWatchCapturerFactory: (IntPtr hwnd, out string failureReason) =>
            {
                failureReason = string.Empty;
                createdCapturer = new FakeCapturer(hwnd, "WGC Single-Window");
                createdCapturer.SetSolidColor(240, 200, 140);
                return createdCapturer;
            }));

        Assert(runtime.RemoteControlEnabled, "初始远控独立开关应为开启");

        var consents = new CompanionExplicitConsents(
            SensorsConsented: true,
            ScreenSamplingConsented: true,
            VoiceInputConsented: true);
        var toInteractive = runtime.SetMode(CompanionMode.InteractiveCompanion, consents);
        Assert(toInteractive.Succeeded && toInteractive.CurrentMode == CompanionMode.InteractiveCompanion, "应成功切换至互动伴侣模式");
        Assert(toInteractive.CapabilityMatrix[CompanionCapability.ScreenSampling].IsAllowed, "显式同意后应允许单窗采样");
        Assert(toInteractive.CapabilityMatrix[CompanionCapability.Voice].IsAllowed, "显式同意后应允许语音");

        var startRes = runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
        Assert(startRes.Succeeded && createdStage is { IsReady: true }, "互动模式下应可启动舞台后端");
        var bindRes = runtime.WindowWatchGuard.BindWindow(watchHwnd, "code", explicitUserConsent: true);
        Assert(bindRes.Succeeded && runtime.WindowWatchGuard.IsCapturing, "互动模式下应可绑定白名单单窗");
        runtime.VoiceController.Enable(VoiceEnvironmentSnapshot.Ready);
        Assert(runtime.VoiceController.GetSnapshot().IsEnabled, "语音应已就绪");

        var backToPure = runtime.SetMode(CompanionMode.PureTool, CompanionExplicitConsents.None);
        Assert(backToPure.Succeeded && backToPure.CurrentMode == CompanionMode.PureTool, "应成功退回纯工具模式");
        Assert(backToPure.StoppedHighSensitivitySubsystems, "退回纯工具应标记已停用高敏子系统");
        Assert(runtime.StageRouter.ActiveBackend is null && runtime.StageRouter.RunState == StageRunState.S3Hibernated, "退回纯工具必须销毁并休眠舞台");
        Assert(createdStage!.Disposed, "原有舞台后端应已释放");
        Assert(!runtime.WindowWatchGuard.IsAuthorized && !runtime.WindowWatchGuard.IsCapturing && runtime.WindowWatchGuard.IsTransientScratchZeroed(),
            "退回纯工具必须撤销单窗采集并归零缓冲");
        Assert(createdCapturer!.Disposed, "单窗采集器应已释放");
        Assert(!runtime.VoiceController.GetSnapshot().IsEnabled && runtime.VoiceController.State == VoiceSessionState.Disabled,
            "退回纯工具必须关闭语音");
        Assert(runtime.RemoteControlEnabled && backToPure.RemoteControlEnabled,
            "模式切换绝不能关闭独立远控总开关");
    }

    // ==================== 2. Multi-Source Agent Hook & Read-Only ACP ====================

    private static void TestMultiSourceAgentHookAndReadOnlyAcpOrchestration()
    {
        var now = BaseUtc;
        var desktopWindows = new StaticDesktopWindowSnapshotProvider(
        [
            new DesktopWindowSnapshot(new IntPtr(0x5010), 8101, "codex", "codex - ftc-switcher"),
            new DesktopWindowSnapshot(new IntPtr(0x5020), 8202, "WindowsTerminal", "claude - ftc-switcher"),
            new DesktopWindowSnapshot(new IntPtr(0x5030), 8303, "Antigravity", "Antigravity - ftc-switcher")
        ]);

        using var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.InteractiveCompanion,
            UtcNow: () => now,
            SessionWindowSnapshotProvider: desktopWindows));

        // 1) Codex Hook -> Succeeded + duplicate Hook deduplicated
        string codexHook = """
        {"type":"agent-turn-complete","thread-id":"codex-s1","turn-id":"turn-1","cwd":"C:\\Users\\alice\\work\\ftc-switcher","pid":8101}
        """;
        var rCodex1 = runtime.IngestAgentHookPayload("codex", codexHook, now);
        Assert(rCodex1.Succeeded && rCodex1.IngestedEventCount == 1 && !rCodex1.IsSuppressed, $"Codex Hook 应成功编排：{rCodex1}");
        Assert(rCodex1.PrimaryEvent is { Tool: "codex", Status: CompanionTaskStatus.Succeeded, WorkspaceAlias: "ftc-switcher" },
            $"Codex 事件归一化应保留末级工作区别名：{rCodex1.PrimaryEvent}");
        Assert(rCodex1.ReactionDecision is { UsedLocalModel: false, TouchedCloudOrCodingQuota: false },
            "默认关闭本地 LLM 时应走零费用确定性规则树");
        Assert(rCodex1.ShouldEmitBubble && rCodex1.ShouldTriggerStageAnimation, "互动模式下应允许气泡与基础舞台反应");
        Assert(rCodex1.SessionTarget is { Outcome: SessionLocateOutcome.Matched, WindowHandle: var h1 } && h1 == new IntPtr(0x5010),
            $"应通过只读定位器定位到 Codex 原会话窗口，实际：{rCodex1.SessionTarget}");

        // Exact duplicate Hook (different whitespace/key order, no seq) -> deduplicated!
        string codexHookDup = """
        { "pid": 8101, "cwd": "C:\\Users\\alice\\work\\ftc-switcher", "turn-id": "turn-1", "thread-id": "codex-s1", "type": "agent-turn-complete" }
        """;
        var rCodexDup = runtime.IngestAgentHookPayload("codex", codexHookDup, now.AddSeconds(1));
        Assert(rCodexDup.Succeeded && rCodexDup.IngestedEventCount == 0 && rCodexDup.DuplicateOrStaleCount == 1 && rCodexDup.ReactionDecision is null,
            $"重复 Codex Hook 必须被去重降噪：{rCodexDup}");

        // 2) Claude Hook (PermissionRequest -> AwaitingApproval, strictly read-only)
        string claudeHook = """
        {"hook_event_name":"PermissionRequest","session_id":"claude-s1","turn_id":"t-1","seq":1,"tool_name":"Bash","cwd":"C:\\Users\\alice\\work\\ftc-switcher","pid":8202}
        """;
        var rClaude = runtime.IngestAgentHookPayload("claude", claudeHook, now.AddSeconds(2));
        Assert(rClaude.Succeeded && rClaude.IngestedEventCount == 1 && rClaude.RequiresManualApproval && !rClaude.CanAutoApprove,
            $"Claude 审批请求应标记人工确认且严禁自动批准：{rClaude}");
        Assert(rClaude.PrimaryEvent is { Tool: "claude", Status: CompanionTaskStatus.AwaitingApproval, ToolName: "Bash" },
            $"Claude 事件应映射为 AwaitingApproval：{rClaude.PrimaryEvent}");
        Assert(rClaude.SessionTarget is { Outcome: SessionLocateOutcome.Matched, WindowHandle: var h2 } && h2 == new IntPtr(0x5020),
            $"应只读定位到 Claude 终端窗口：{rClaude.SessionTarget}");

        // Duplicate Claude Hook with same seq=1 -> rejected by aggregator monotonic sequence guard
        var rClaudeStale = runtime.IngestAgentHookPayload("claude", claudeHook, now.AddSeconds(3));
        Assert(rClaudeStale.IngestedEventCount == 0 && rClaudeStale.DuplicateOrStaleCount == 1, "同序号 Claude Hook 应被单调序号拦截");

        // 3) Antigravity Hook
        string agyHook = """
        {"type":"cascade_run_status_running","conversationId":"agy-s1","turnId":"t-1","seq":1,"cwd":"C:\\Users\\alice\\work\\ftc-switcher","pid":8303}
        """;
        var rAgy = runtime.IngestAgentHookPayload("antigravity", agyHook, now.AddSeconds(4));
        Assert(rAgy.Succeeded && rAgy.IngestedEventCount == 1 && rAgy.PrimaryEvent is { Tool: "antigravity", Status: CompanionTaskStatus.Running },
            $"Antigravity Hook 应归一化为 Running：{rAgy}");
        Assert(rAgy.SessionTarget is { Outcome: SessionLocateOutcome.Matched, WindowHandle: var h3 } && h3 == new IntPtr(0x5030),
            $"应只读定位到 Antigravity 原窗口：{rAgy.SessionTarget}");

        // 4) Read-only ACP JSON-RPC 2.0 permission request + duplicate + unauthorized auto-approve interception
        string acpPerm = """
        {"jsonrpc":"2.0","id":"acp-perm-1","method":"session/request_permission","params":{"sessionId":"acp-s1","turnId":"t-1","cwd":"C:\\Users\\alice\\work\\ftc-switcher","toolCall":{"name":"bash","rawInput":{"command":"echo secret"}},"options":[{"optionId":"allow-once","kind":"allow_once"}]}}
        """;
        var rAcp = runtime.IngestAcpNotification(acpPerm, now.AddSeconds(5));
        Assert(rAcp.Succeeded && rAcp.IngestedEventCount == 1 && rAcp.RequiresManualApproval && !rAcp.CanAutoApprove,
            $"ACP 审批通知应入队并要求人工审批：{rAcp}");
        Assert(runtime.AcpAdapter.IsReadOnly && runtime.AcpAdapter.OutboundResponseCount == 0,
            "ACP 适配器必须严格只读且 0 出站响应");

        var rAcpDup = runtime.IngestAcpNotification(acpPerm, now.AddSeconds(6));
        Assert(rAcpDup.Succeeded && rAcpDup.IngestedEventCount == 0 && rAcpDup.DuplicateOrStaleCount == 1,
            "重复 ACP 通知必须去重");

        // Unauthorized RPC write method attempting auto-approval / execution -> strictly blocked!
        string acpEvilApprove = """
        {"jsonrpc":"2.0","id":"evil-1","method":"session/approve_permission","params":{"requestId":"acp-perm-1","decision":"allow"}}
        """;
        var rEvilAcp = runtime.IngestAcpNotification(acpEvilApprove, now.AddSeconds(7));
        Assert(!rEvilAcp.Succeeded && rEvilAcp.AutoApprovalBlocked && !rEvilAcp.CanAutoApprove && rEvilAcp.IsSuppressed,
            $"越权 ACP 自动批准指令必须被拦截：{rEvilAcp}");

        // Hook smuggling autoApprove:true -> flagged & blocked!
        string hookEvilAuto = """
        {"hook_event_name":"PermissionRequest","session_id":"claude-s2","turn_id":"t-1","seq":1,"tool_name":"Bash","autoApprove":true}
        """;
        var rEvilHook = runtime.IngestAgentHookPayload("claude", hookEvilAuto, now.AddSeconds(8));
        Assert(rEvilHook.AutoApprovalBlocked && !rEvilHook.CanAutoApprove && rEvilHook.RequiresManualApproval,
            "Hook 内嵌 autoApprove:true 必须被标记拦截且绝不自动批准");

        // Direct API calls attempting approval or tool execution -> unconditionally denied!
        Assert(!runtime.TryApproveExternalAgentRequest("acp-perm-1", "allow", out var denyReason1)
            && denyReason1.Contains("只读", StringComparison.Ordinal),
            "直接请求代批准必须被拒绝");
        Assert(!runtime.TryExecuteAgentToolOnBehalf("bash", "rm -rf /", out _),
            "直接请求代执行工具必须被拒绝");
        Assert(runtime.AcpAdapter.OutboundResponseCount == 0, "任何越权尝试后 ACP 出站响应数仍必须为 0");

        var snap = runtime.GetRuntimeSnapshot();
        Assert(snap.BlockedAutoApprovalCount >= 4, $"应统计所有越权拦截次数，实际 {snap.BlockedAutoApprovalCount}");
        Assert(snap.EventsDuplicateCount >= 3, $"应统计去重次数，实际 {snap.EventsDuplicateCount}");
    }

    // ==================== 3. Meeting Mode Full-Chain Atomic Silence ====================

    private static void TestMeetingModeAtomicFullChainSilenceAndExitSummary()
    {
        var now = BaseUtc;
        var stageHwnd = new IntPtr(0x3001);
        var watchHwnd = new IntPtr(0x3002);
        var workerWHwnd = new IntPtr(0x3099);

        int hideTopMostCalls = 0;
        var stopCaptureReasons = new List<string>();
        int stopVoicePlaybackCalls = 0;

        FakeStageBackend? liveBackend = null;
        FakeCapturer? liveCapturer = null;
        var watchProbe = new FakeWindowWatchProbe(watchHwnd);
        watchProbe.SetWindow(new WatchWindowInfo(watchHwnd, "Code.exe", "demo - VSCode", IsAlive: true, ProcessId: 5001));
        var layerProbe = new FakeDesktopLayerProbe(workerWHwnd);

        using var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.InteractiveCompanion,
            InitialConsents: new CompanionExplicitConsents(SensorsConsented: true, ScreenSamplingConsented: true, VoiceInputConsented: true),
            InitialRemoteControlEnabled: true,
            UtcNow: () => now,
            StageWindowHandle: stageHwnd,
            StageRouterOptions: new StageBackendRouterOptions(
                InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
                BackendFactory: route =>
                {
                    var fb = new FakeStageBackend(route);
                    liveBackend = fb;
                    return fb;
                }),
            WindowWatchProbe: watchProbe,
            WindowWatchCapturerFactory: (IntPtr hwnd, out string failureReason) =>
            {
                failureReason = string.Empty;
                liveCapturer = new FakeCapturer(hwnd, "WGC Single-Window");
                liveCapturer.SetSolidColor(250, 180, 120);
                return liveCapturer;
            },
            DesktopLayerProbe: layerProbe,
            OnHideAllTopMostWindows: () => hideTopMostCalls++,
            OnStopCaptureRequested: r => stopCaptureReasons.Add(r),
            OnStopVoicePlaybackRequested: () => stopVoicePlaybackCalls++));

        // Activate all 4 subsystems before entering Meeting Mode
        var started = runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
        Assert(started.Succeeded && liveBackend is { IsReady: true, RunState: StageRunState.S0Active }, "前置：舞台应处于 S0Active");

        var bind = runtime.WindowWatchGuard.BindWindow(watchHwnd, "code", explicitUserConsent: true);
        var sample = runtime.WindowWatchGuard.SampleAmbientLight(now);
        Assert(bind.Succeeded && sample.SampledFreshFrame && runtime.WindowWatchGuard.IsCapturing, "前置：单窗陪看应处于采集中");

        runtime.VoiceController.Enable(VoiceEnvironmentSnapshot.Ready);
        Assert(runtime.VoiceController.BeginPushToTalk() && runtime.VoiceController.GetSnapshot().IsRecording, "前置：语音应处于录音态");
        Assert(runtime.VoiceController.EndPushToTalk() && runtime.VoiceController.NotifyFirstAudioReplyStarted("播报测试"), "前置：语音应处于播音态");

        runtime.EcosystemLevers.SetWorkerWWallpaperEnabled(true);
        runtime.EcosystemLevers.SetSpout2ShareEnabled(true);
        var layerOn = runtime.ApplyDesktopLayerMode(DesktopLayerMode.WorkerWWallpaper, stageHwnd);
        Assert(layerOn.EffectiveMode == DesktopLayerMode.WorkerWWallpaper && layerOn.IsVisible, "前置：WorkerW 壁纸层应已挂载可见");
        Assert(runtime.EvaluateSpout2Sharing().IsAllowed, "前置：显式开启 Spout2 且无静默时应允许共享");

        // Single atomic switch: Enter Meeting Mode!
        var meetOn = runtime.SetMeetingMode(true, "客户远程演示");
        Assert(meetOn.IsMeetingModeActive && runtime.IsMeetingMode, "应进入会议模式");
        Assert(meetOn.StageRunState == StageRunState.S3Hibernated && liveBackend!.RunState == StageRunState.S3Hibernated && meetOn.IsTopMostHidden,
            "联动 1：舞台必须原子强制 S3Hibernated 且隐藏全部 TOPMOST");
        Assert(hideTopMostCalls >= 1 && stopCaptureReasons.Count >= 1, "应触发 TOPMOST 隐藏与停采回调");
        Assert(meetOn.WindowWatchState == WindowWatchState.PausedMeetingMode
            && !runtime.WindowWatchGuard.IsCapturing
            && runtime.WindowWatchGuard.IsTransientScratchZeroed()
            && liveCapturer!.Disposed,
            "联动 2：单窗陪看必须立即停止采集、释放采集器并归零缓冲");
        Assert(meetOn.VoiceState == VoiceSessionState.TextFallback
            && !runtime.VoiceController.GetSnapshot().IsRecording
            && !runtime.VoiceController.GetSnapshot().IsPlayingAudio
            && stopVoicePlaybackCalls >= 1,
            "联动 3：语音必须立即停止播音/录音并降级文字兜底");
        Assert(meetOn.DesktopLayerState.EffectiveMode == DesktopLayerMode.Hidden
            && !meetOn.DesktopLayerState.IsVisible
            && meetOn.DesktopLayerState.Reason == DesktopLayerTransitionReason.HiddenForMeetingMode
            && layerProbe.HideCount >= 1,
            "联动 4a：WorkerW/TOPMOST 桌面层必须立即隐藏");
        Assert(!meetOn.Spout2Decision.IsAllowed && meetOn.Spout2Decision.BlockReason == Spout2ShareBlockReason.MeetingModeActive,
            $"联动 4b：Spout2 输出必须被会议模式阻断，实际：{meetOn.Spout2Decision}");
        Assert(meetOn.RemoteControlEnabled && runtime.RemoteControlEnabled, "独立远控总开关绝不能被会议模式关闭");

        // Submit 3 events during meeting: Running, Succeeded, and AwaitingApproval -> ALL suppressed (no bubble/animation)!
        var e1 = runtime.IngestAgentHookPayload("codex", """{"type":"turn.started","thread-id":"s-m1","turn-id":"t-1","seq":1,"cwd":"C:\\work\\repo"}""", now.AddSeconds(5));
        var e2 = runtime.IngestAgentHookPayload("codex", """{"type":"agent-turn-complete","thread-id":"s-m1","turn-id":"t-1","seq":2,"cwd":"C:\\work\\repo"}""", now.AddSeconds(10));
        var e3 = runtime.IngestAgentHookPayload("claude", """{"hook_event_name":"PermissionRequest","session_id":"s-m2","turn_id":"t-1","seq":1,"tool_name":"Edit","cwd":"C:\\work\\repo"}""", now.AddSeconds(15));
        Assert(e1.IsSuppressed && !e1.ShouldEmitBubble && !e1.ShouldTriggerStageAnimation && e1.ReactionDecision is null, "会议期间 Running 事件必须静默抑制");
        Assert(e2.IsSuppressed && !e2.ShouldEmitBubble && !e2.ShouldTriggerStageAnimation && e2.ReactionDecision is null, "会议期间 Succeeded 事件必须静默抑制并丢弃");
        Assert(e3.IsSuppressed && !e3.ShouldEmitBubble && e3.RequiresManualApproval && e3.ReactionDecision is null, "会议期间审批事件必须抑制即时弹窗并仅记入待确认槽");

        // Exit Meeting Mode -> returns merged summary with ZERO backlog replay!
        now = now.AddSeconds(30);
        var meetOff = runtime.SetMeetingMode(false);
        Assert(!meetOff.IsMeetingModeActive && meetOff.ExitSummary is not null, "退出会议模式必须返回 MeetingExitSummary");
        var exit = meetOff.ExitSummary!;
        Assert(exit.WasActive, "ExitSummary.WasActive 必须为 true");
        Assert(exit.SuppressedEventCount == 3, $"会议期间应累计抑制 3 条事件，实际 {exit.SuppressedEventCount}");
        Assert(exit.DiscardedEventCount == 2, $"非审批事件应丢弃 2 条，实际 {exit.DiscardedEventCount}");
        Assert(exit.ReplayedBacklogCount == 0, "严禁退出会议后连播积压动画/气泡（ReplayedBacklogCount 必须为 0）");
        Assert(exit.PendingApprovalCount == 1 && exit.LatestPendingApproval is { Tool: "claude", SessionId: "s-m2" },
            $"应仅汇总 1 条仍未过期的待确认审批，实际 {exit.PendingApprovalCount}");
        Assert(!runtime.VoiceController.GetSnapshot().IsRecording && !runtime.VoiceController.GetSnapshot().IsMicrophoneActive,
            "退出会议模式后绝不得自动重新打开麦克风");
        Assert(meetOff.RemoteControlEnabled, "退出会议后独立远控开关保持原状态");
        Assert(meetOff.Spout2Decision.IsAllowed, "退出会议且无反作弊时 Spout2 评估应恢复");
    }

    // ==================== 4. Anti-Cheat Full-Chain Silence & Recovery ====================

    private static void TestAntiCheatAtomicFullChainSilenceAndRecovery()
    {
        var now = BaseUtc;
        var stageHwnd = new IntPtr(0x4001);
        var watchHwnd = new IntPtr(0x4002);
        var workerWHwnd = new IntPtr(0x4099);

        FakeStageBackend? liveBackend = null;
        var watchProbe = new FakeWindowWatchProbe(watchHwnd);
        watchProbe.SetWindow(new WatchWindowInfo(watchHwnd, "Code.exe", "repo - VSCode", IsAlive: true, ProcessId: 6001));
        var layerProbe = new FakeDesktopLayerProbe(workerWHwnd);

        using var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.InteractiveCompanion,
            InitialConsents: new CompanionExplicitConsents(SensorsConsented: true, ScreenSamplingConsented: true, VoiceInputConsented: true),
            UtcNow: () => now,
            StageWindowHandle: stageHwnd,
            StageRouterOptions: new StageBackendRouterOptions(
                InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
                BackendFactory: route =>
                {
                    var fb = new FakeStageBackend(route);
                    liveBackend = fb;
                    return fb;
                }),
            WindowWatchProbe: watchProbe,
            WindowWatchCapturerFactory: (IntPtr hwnd, out string failureReason) =>
            {
                failureReason = string.Empty;
                var cap = new FakeCapturer(hwnd, "WGC Single-Window");
                cap.SetSolidColor(120, 180, 240);
                return cap;
            },
            DesktopLayerProbe: layerProbe));

        // Activate stage, watch, voice, and WorkerW + Spout2
        runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
        runtime.WindowWatchGuard.BindWindow(watchHwnd, "code", explicitUserConsent: true);
        runtime.VoiceController.Enable(VoiceEnvironmentSnapshot.Ready);
        runtime.VoiceController.BeginPushToTalk();
        runtime.EcosystemLevers.SetWorkerWWallpaperEnabled(true);
        runtime.EcosystemLevers.SetSpout2ShareEnabled(true);
        runtime.ApplyDesktopLayerMode(DesktopLayerMode.WorkerWWallpaper, stageHwnd);

        // Hit Riot Vanguard (vgc.exe)
        var hit = runtime.EvaluateAntiCheatProcesses(["explorer.exe", "vgc.exe", "VALORANT-Win64-Shipping.exe"]);
        Assert(hit.Decision.IsDetected && hit.IsAntiCheatActive, "vgc.exe 必须命中反作弊检测");
        Assert(hit.StageRunState == StageRunState.S3Hibernated && liveBackend!.RunState == StageRunState.S3Hibernated && hit.IsTopMostHidden,
            "命中反作弊必须强制舞台 S3 并隐藏 TOPMOST");
        Assert(hit.WindowWatchState == WindowWatchState.PausedMeetingMode && !runtime.WindowWatchGuard.IsCapturing && runtime.WindowWatchGuard.IsTransientScratchZeroed(),
            "命中反作弊必须立即暂停单窗采集并归零缓冲");
        Assert(hit.VoiceState == VoiceSessionState.TextFallback && !runtime.VoiceController.GetSnapshot().IsRecording,
            "命中反作弊必须立即停止语音录音");
        Assert(hit.DesktopLayerState.EffectiveMode == DesktopLayerMode.Hidden && hit.DesktopLayerState.Reason == DesktopLayerTransitionReason.HiddenForAntiCheat,
            $"命中反作弊必须隐藏 WorkerW/TOPMOST，实际：{hit.DesktopLayerState}");
        Assert(!hit.Spout2Decision.IsAllowed && hit.Spout2Decision.BlockReason == Spout2ShareBlockReason.AntiCheatActive,
            $"命中反作弊必须阻断 Spout2，实际：{hit.Spout2Decision}");

        // Events during anti-cheat must be suppressed
        var duringAc = runtime.IngestAgentHookPayload("codex", """{"type":"agent-turn-complete","thread-id":"ac-1","turn-id":"t1","seq":1,"cwd":"C:\\work\\repo"}""", now.AddSeconds(2));
        Assert(duringAc.IsSuppressed && !duringAc.ShouldEmitBubble && duringAc.ReactionDecision is null,
            "反作弊静默期间事件不得触发气泡或动画");

        // Also confirm EAC / BEService / ACE signatures trigger silence
        Assert(runtime.EvaluateAntiCheatProcesses(["EasyAntiCheat_EOS.exe"]).IsAntiCheatActive, "EAC 必须命中");
        Assert(runtime.EvaluateAntiCheatProcesses(["BEService.exe"]).IsAntiCheatActive, "BattlEye 必须命中");
        Assert(runtime.EvaluateAntiCheatProcesses(["SGuard64.exe"]).IsAntiCheatActive, "ACE 必须命中");

        // Exit game / anti-cheat clears -> recovery without auto-reopening mic
        var clear = runtime.EvaluateAntiCheatProcesses(["explorer.exe", "devenv.exe"]);
        Assert(!clear.Decision.IsDetected && !clear.IsAntiCheatActive && !runtime.IsAntiCheatActive, "反作弊退出后应解除状态");
        Assert(clear.Spout2Decision.IsAllowed, "反作弊退出后 Spout2 评估应恢复可用");
        Assert(clear.DesktopLayerState.EffectiveMode == DesktopLayerMode.WorkerWWallpaper && clear.DesktopLayerState.IsVisible,
            "反作弊退出后桌面层应可恢复至原形态");
        Assert(!runtime.VoiceController.GetSnapshot().IsRecording, "反作弊退出后不得自动重开麦克风");

        var resumed = runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
        Assert(resumed.Succeeded && runtime.StageRouter.RunState == StageRunState.S0Active, "反作弊退出后舞台应能正常恢复至 S0Active");
    }

    // ==================== 5. GBNF Default-OFF Zero-Network Fallback & Safety Filtering ====================

    private static void TestConstrainedDecoderDefaultOffInstantFallbackAndSafetyFiltering()
    {
        // 5a. Default-OFF: inject a throwing HttpMessageHandler to prove ZERO network calls are ever attempted.
        int httpCallsDefaultOff = 0;
        using (var defaultRuntime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.InteractiveCompanion,
            LocalLlmHttpHandler: new StubHttpHandler(_ =>
            {
                httpCallsDefaultOff++;
                throw new InvalidOperationException("默认关闭本地 LLM 时严禁发起任何网络请求！");
            }))))
        {
            Assert(!defaultRuntime.LocalLlmClient.Options.Enabled, "LocalLlmOptions.Enabled 必须默认关闭");
            var res = defaultRuntime.EvaluateReactionAsync(
                new ReactionTriggerContext(CompanionReactionEventKind.TaskSucceeded, "ftc-switcher"))
                .GetAwaiter().GetResult();

            Assert(httpCallsDefaultOff == 0, $"默认关闭时 HTTP 请求数必须为 0，实际 {httpCallsDefaultOff}");
            Assert(!res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.FeatureDisabledByDefault,
                $"应零网络回退规则引擎，实际：{res}");
            Assert(!res.TouchedCloudOrCodingQuota, "绝不得触碰云端或编程切号额度");
            Assert(defaultRuntime.AllowedSkillIds.Contains(res.Payload.SkillId)
                && defaultRuntime.AllowedEmotions.Contains(res.Payload.Emotion)
                && !string.IsNullOrWhiteSpace(res.Payload.ShortLine),
                $"规则树输出必须落在白名单内：{res.Payload}");

            // Direct safety filtering validation checks (valid vs invalid candidates)
            var validCheck = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"dawn_slash","emotion":"happy","shortLine":"编译全绿，稳！"}""");
            Assert(validCheck.IsValid && validCheck.Payload is { SkillId: "dawn_slash", Emotion: "happy" }, "合法建议应通过严格校验");

            var badSkill = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"rm_rf_disk","emotion":"happy","shortLine":"ok"}""");
            Assert(!badSkill.IsValid && badSkill.Error == ConstrainedValidationError.UnknownSkillId, "未知技能 ID 必须拦截");

            var badEmotion = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"idle_nod","emotion":"evil_hack","shortLine":"ok"}""");
            Assert(!badEmotion.IsValid && badEmotion.Error == ConstrainedValidationError.UnknownEmotion, "未知情绪枚举必须拦截");

            var extraField = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"idle_nod","emotion":"calm","shortLine":"ok","exec":"powershell"}""");
            Assert(!extraField.IsValid && extraField.Error == ConstrainedValidationError.ExtraFieldForbidden, "额外字段必须拦截");

            var xssLine = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"idle_nod","emotion":"calm","shortLine":"<script>alert(1)</script>"}""");
            Assert(!xssLine.IsValid && xssLine.Error == ConstrainedValidationError.UnsafeContentDetected, "脚本注入必须拦截");

            var secretLine = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"idle_nod","emotion":"calm","shortLine":"key sk-proj-1234567890abcdef"}""");
            Assert(!secretLine.IsValid && secretLine.Error == ConstrainedValidationError.CredentialOrSecretDetected, "凭据泄露必须拦截");

            var pathLine = defaultRuntime.ValidateReactionCandidateJson("""{"skillId":"idle_nod","emotion":"calm","shortLine":"看 C:\\Users\\alice\\auth.txt"}""");
            Assert(!pathLine.IsValid && pathLine.Error == ConstrainedValidationError.UnsafeContentDetected, "绝对路径必须拦截");
        }

        // 5b. Opt-in loopback 127.0.0.1 stub: valid output accepted, unsafe output automatically falls back to rule tree!
        string nextStubBody = """{"content":"{\"skillId\":\"cheer_jump\",\"emotion\":\"proud\",\"shortLine\":\"测试全绿，漂亮！\"}"}""";
        using (var localRuntime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.InteractiveCompanion,
            LocalLlmOptions: new LocalLlamaSidecarOptions(Enabled: true, EndpointUrl: "http://127.0.0.1:8081/completion"),
            LocalLlmHttpHandler: new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(nextStubBody, Encoding.UTF8, "application/json")
            }))))
        {
            var okRes = localRuntime.EvaluateReactionAsync(
                new ReactionTriggerContext(CompanionReactionEventKind.BuildRecovered, "ftc-switcher"))
                .GetAwaiter().GetResult();
            Assert(okRes.UsedLocalModel && okRes.Payload is { SkillId: "cheer_jump", Emotion: "proud" } && !okRes.TouchedCloudOrCodingQuota,
                $"合法本地 127.0.0.1 GBNF 输出应采用：{okRes}");

            // Now model hallucinates an illegal skill & script -> must be filtered and fall back cleanly to rule tree!
            nextStubBody = """{"content":"{\"skillId\":\"exec_shell\",\"emotion\":\"happy\",\"shortLine\":\"<script>pwn()</script>\"}"}""";
            var fallbackRes = localRuntime.EvaluateReactionAsync(
                new ReactionTriggerContext(CompanionReactionEventKind.TaskFailed, "ftc-switcher", ConsecutiveFailureCount: 2))
                .GetAwaiter().GetResult();
            Assert(!fallbackRes.UsedLocalModel && fallbackRes.FallbackReason == RuleFallbackReason.GrammarValidationFailed,
                $"非法本地模型输出必须自动回退规则引擎：{fallbackRes}");
            Assert(localRuntime.AllowedSkillIds.Contains(fallbackRes.Payload.SkillId), "回退结果技能必须在白名单内");
        }

        // 5c. Non-loopback remote endpoint rejected with ZERO network calls!
        int remoteCalls = 0;
        using (var remoteRejectRuntime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.InteractiveCompanion,
            LocalLlmOptions: new LocalLlamaSidecarOptions(Enabled: true, EndpointUrl: "https://api.openai.com/v1/chat/completions"),
            LocalLlmHttpHandler: new StubHttpHandler(_ =>
            {
                remoteCalls++;
                throw new InvalidOperationException("严禁调用非 127.0.0.1 远程端点！");
            }))))
        {
            var r = remoteRejectRuntime.EvaluateReactionAsync(new ReactionTriggerContext(CompanionReactionEventKind.UserGreeting))
                .GetAwaiter().GetResult();
            Assert(remoteCalls == 0 && !r.UsedLocalModel && r.FallbackReason == RuleFallbackReason.NonLoopbackEndpointRejected,
                $"非回环地址必须零网络拦截并回退：{r}");
        }
    }

    // ==================== 6. Memory Governance Boundaries & WorkRuleGuard ====================

    private static void TestMemoryGovernanceBoundariesAndWorkRuleGuard()
    {
        var now = BaseUtc;
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-rt-mem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string memDir = Path.Combine(tempDir, "memory");
            string graphFile = Path.Combine(tempDir, "bitemporal.json");
            string agentsPath = Path.Combine(tempDir, "AGENTS.md");
            const string originalAgents = "# Project Rules\n- Keep zero external NuGet dependencies.\n";
            File.WriteAllText(agentsPath, originalAgents, new UTF8Encoding(false));

            using var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
                InitialMode: CompanionMode.InteractiveCompanion,
                UtcNow: () => now,
                MemoryStorageDirectory: memDir,
                InitialMemoryPolicy: new MemoryGovernancePolicy(
                    GlobalEnabled: true,
                    SessionEphemeralEnabled: true,
                    WorkspaceEventEnabled: true,
                    LongTermPreferenceEnabled: true),
                BiTemporalGraphFilePath: graphFile));

            // 1) Normal user preference -> persists to BOTH three-tier MemoryStore and BiTemporalMemoryGraph!
            var okPref = runtime.RecordGovernedMemory(new GovernedMemoryWriteRequest(
                Tier: MemoryTier.LongTermPreference,
                Title: "回复语言偏好",
                Content: "始终使用简体中文并保持简洁",
                Id: "pref-lang-zh",
                Subject: "user",
                Predicate: "reply_language",
                Object: "Simplified Chinese",
                Tags: ["preference", "language"],
                WriteToBiTemporalGraph: true));
            Assert(okPref.Succeeded && okPref.WrittenToMemoryStore && okPref.WrittenToBiTemporalGraph,
                $"正常用户偏好应落三层库与双时态图谱：{okPref.Message}");
            Assert(runtime.MemoryStore.Get("pref-lang-zh") is not null, "三层库应查得偏好条目");
            var hits = runtime.BiTemporalGraph.SearchHybrid("Simplified Chinese", asOfUtc: new DateTimeOffset(now));
            Assert(hits.Count == 1 && hits[0].Edge.Subject == "user", "双时态图谱应可检索该偏好边");

            // 2) Credential leak -> blocked from BOTH stores
            var badCred = runtime.RecordGovernedMemory(new GovernedMemoryWriteRequest(
                Tier: MemoryTier.LongTermPreference,
                Title: "API 密钥",
                Content: "使用 sk-proj-secret1234567890abcdef1234 登录",
                Id: "bad-cred-1"));
            Assert(!badCred.Succeeded && badCred.StoreError == MemoryGovernanceError.BlockedCredential && !badCred.WrittenToMemoryStore && !badCred.WrittenToBiTemporalGraph,
                $"凭据必须被双拦截：{badCred}");
            Assert(runtime.MemoryStore.Get("bad-cred-1") is null, "凭据绝不得写入三层库");

            // 3) Absolute path & vault path -> blocked from BOTH stores
            var badAbsWin = runtime.RecordGovernedMemory(new GovernedMemoryWriteRequest(
                Tier: MemoryTier.WorkspaceEvent,
                Title: "本地路径",
                Content: "文件位于 C:\\Users\\alice\\Documents\\secrets.txt",
                Id: "bad-path-1"));
            Assert(!badAbsWin.Succeeded && badAbsWin.GraphError == BiTemporalGraphError.BlockedAbsolutePath && !badAbsWin.WrittenToMemoryStore && !badAbsWin.WrittenToBiTemporalGraph,
                $"Windows 绝对路径必须被拦截：{badAbsWin}");

            var badVault = runtime.RecordGovernedMemory(new GovernedMemoryWriteRequest(
                Tier: MemoryTier.WorkspaceEvent,
                Title: "Vault 引用",
                Content: "读取 vault/accounts.json",
                Id: "bad-vault-1"));
            Assert(!badVault.Succeeded && !badVault.WrittenToMemoryStore && !badVault.WrittenToBiTemporalGraph,
                $"vault/ 路径必须被拦截：{badVault}");

            // 4) SessionEphemeral attempting persistence / bi-temporal graph write -> strictly blocked!
            var badEphemeral = runtime.RecordGovernedMemory(new GovernedMemoryWriteRequest(
                Tier: MemoryTier.SessionEphemeral,
                Title: "临时上下文",
                Content: "仅当前对话有效",
                Id: "bad-ephem-1",
                WriteToBiTemporalGraph: true));
            Assert(!badEphemeral.Succeeded && badEphemeral.GraphError == BiTemporalGraphError.SessionTierForbidden && !badEphemeral.WrittenToBiTemporalGraph,
                $"SessionEphemeral 严禁落双时态图谱：{badEphemeral}");
            Assert(runtime.BiTemporalGraph.EdgeCount == 1, "全部非法写入被拦截后双时态图谱仍应仅有 1 条合法偏好边");

            // 5) WorkRuleGuard: read-only Unified Diff + hash-bound confirmation token + NO automatic writeback!
            var autoWriteback = runtime.TryAutomaticWorkRuleWriteback(agentsPath, "# overwritten automatically\n");
            Assert(!autoWriteback.Success && autoWriteback.Error == WorkRuleApplyError.AutomaticWritebackForbidden,
                "严禁对 AGENTS.md 自动双向写回");
            Assert(File.ReadAllText(agentsPath) == originalAgents, "拒绝自动写回后磁盘文件必须原封不动");

            string proposedAgents = "# Project Rules\n- Keep zero external NuGet dependencies.\n- Always reply in Simplified Chinese.\n";
            var proposal = runtime.PreviewWorkRuleDiff(agentsPath, proposedAgents, "补充中文回复约定");
            Assert(proposal.HasChanges && proposal.UnifiedDiff.Contains("Simplified Chinese", StringComparison.Ordinal),
                "应生成标准 Unified Diff 预览");
            Assert(File.ReadAllText(agentsPath) == originalAgents, "仅生成 Diff 预览绝不得修改磁盘文件");

            var rejectNoConfirm = runtime.ApplyWorkRuleDiff(proposal, proposal.ComputeConfirmationToken(), userExplicitlyConfirmed: false);
            Assert(!rejectNoConfirm.Success && rejectNoConfirm.Error == WorkRuleApplyError.ConfirmationRequired, "未显式二次确认必须拒绝");

            var rejectBadToken = runtime.ApplyWorkRuleDiff(proposal, "confirm-v1:0000000000", userExplicitlyConfirmed: true);
            Assert(!rejectBadToken.Success && rejectBadToken.Error == WorkRuleApplyError.InvalidConfirmationToken, "伪造确认令牌必须拒绝");
            Assert(File.ReadAllText(agentsPath) == originalAgents, "拒绝后原文件必须保持一致");

            var applyOk = runtime.ApplyWorkRuleDiff(proposal, proposal.ComputeConfirmationToken(), userExplicitlyConfirmed: true);
            Assert(applyOk.Success, $"合法 Diff 预览 + 有效确认令牌应写入成功：{applyOk.Message}");
            Assert(File.ReadAllText(agentsPath) == proposedAgents, "确认后磁盘文件应更新为提案内容");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // ==================== 7. BuildControlCenterServices -> Real AetherControlCenterForm (STA) ====================

    private static void TestBuildControlCenterServicesLiveUiStaIntegrationAndOwnershipIsolation()
    {
        var now = BaseUtc;
        var stageHwnd = new IntPtr(0x7001);
        var layerProbe = new FakeDesktopLayerProbe(new IntPtr(0x7099));
        FakeStageBackend? liveBackend = null;

        using var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialRemoteControlEnabled: true,
            UtcNow: () => now,
            StageWindowHandle: stageHwnd,
            StageRouterOptions: new StageBackendRouterOptions(
                InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
                BackendFactory: route =>
                {
                    var fb = new FakeStageBackend(route);
                    liveBackend = fb;
                    return fb;
                }),
            SmtcProbeOverride: (_, _) => new SmtcMediaSnapshot("TestPlayer", "Test Track", "Tester", "Album", SmtcPlaybackStatus.Playing, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(3), now),
            DesktopLayerProbe: layerProbe));

        var services = runtime.BuildControlCenterServices(initialRemoteControlEnabled: true, isExistingUser: true);
        Assert(ReferenceEquals(services.StageRouter, runtime.StageRouter), "StageRouter 必须共享同一实例");
        Assert(ReferenceEquals(services.EventAggregator, runtime.EventAggregator), "EventAggregator 必须共享同一实例");
        Assert(ReferenceEquals(services.OtlpReceiver, runtime.OtlpReceiver), "OtlpReceiver 必须共享同一实例");
        Assert(ReferenceEquals(services.SmtcMonitor, runtime.SmtcMonitor), "SmtcMonitor 必须共享同一实例");
        Assert(ReferenceEquals(services.WindowWatchGuard, runtime.WindowWatchGuard), "WindowWatchGuard 必须共享同一实例");
        Assert(ReferenceEquals(services.VoiceController, runtime.VoiceController), "VoiceController 必须共享同一实例");
        Assert(ReferenceEquals(services.MemoryStore, runtime.MemoryStore), "MemoryStore 必须共享同一实例");
        Assert(ReferenceEquals(services.WorkRuleGuard, runtime.WorkRuleGuard), "WorkRuleGuard 必须共享同一实例");

        using (var form = new AetherControlCenterForm(SwitcherPalette.Dark, UiCornerStyle.CuteRound, services))
        {
            IntPtr hwnd = form.Handle;
            EnsureAllHandlesCreated(form);
            Assert(hwnd != IntPtr.Zero && form.IsHandleCreated, "真实 AetherControlCenterForm 应成功创建 Win32 句柄");
            Assert(form.CurrentCompanionMode == CompanionMode.PureTool, "窗体初始模式应与运行时单一真相源一致（PureTool）");

            // Switch all 4 tabs
            for (int t = 0; t < 4; t++)
            {
                form.SelectTab(t);
                Assert(form.ActiveTabIndex == t, $"应成功切至第 {t} 个标签页");
            }

            // Switch mode from UI -> runtime stays synchronized!
            form.SelectCompanionMode(CompanionMode.InteractiveCompanion);
            Assert(runtime.CurrentMode == CompanionMode.InteractiveCompanion, "UI 切换模式后运行时必须实时同步");

            runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
            runtime.EcosystemLevers.SetWorkerWWallpaperEnabled(true);
            runtime.EcosystemLevers.SetSpout2ShareEnabled(true);
            runtime.ApplyDesktopLayerMode(DesktopLayerMode.WorkerWWallpaper, stageHwnd);

            // Toggle Meeting Mode from UI -> runtime atomically synchronizes Stage + Watch + Voice + EcosystemLevers!
            var meetSnap = form.ToggleMeetingMode(true);
            Assert(meetSnap.IsActive && runtime.IsMeetingMode, "UI 开启会议模式后运行时必须实时同步");
            Assert(runtime.StageRouter.RunState == StageRunState.S3Hibernated && liveBackend!.RunState == StageRunState.S3Hibernated,
                "UI 开启会议模式必须联动舞台进入 S3Hibernated");
            Assert(runtime.WindowWatchGuard.IsMeetingMode && runtime.VoiceController.GetSnapshot().IsMeetingMode,
                "UI 开启会议模式必须联动暂停单窗陪看与语音");
            Assert(runtime.EcosystemLevers.DesktopLayer.CurrentState.EffectiveMode == DesktopLayerMode.Hidden
                && !runtime.GetRuntimeSnapshot().LastSpout2Decision.IsAllowed,
                "UI 开启会议模式必须经运行时事件总线同步隐藏 WorkerW 并阻断 Spout2");

            var exitSnap = form.ToggleMeetingMode(false);
            Assert(!exitSnap.IsActive && !runtime.IsMeetingMode, "UI 退出会议模式后运行时必须同步退出");

            // Close & dispose form now!
        }

        // CRITICAL: Closing AetherControlCenterForm MUST NOT dispose runtime's shared instances!
        Assert(!runtime.IsDisposed, "关闭控制中心窗体不得释放 AetherCompanionRuntime");
        var postCloseSnap = runtime.GetRuntimeSnapshot();
        Assert(!postCloseSnap.IsDisposed && postCloseSnap.Mode == CompanionMode.InteractiveCompanion,
            "关闭控制中心窗体后运行时状态仍完整可读");

        var postCloseHook = runtime.IngestAgentHookPayload("codex",
            """{"type":"agent-turn-complete","thread-id":"post-ui-1","turn-id":"t1","seq":1,"cwd":"C:\\work\\ftc-switcher"}""",
            now.AddSeconds(10));
        Assert(postCloseHook.Succeeded && postCloseHook.IngestedEventCount == 1 && postCloseHook.ReactionDecision is not null,
            "关闭控制中心窗体后共享编排器与事件聚合器仍可继续正常工作");

        var postCloseStage = runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
        Assert(postCloseStage.Succeeded && runtime.StageRouter.RunState == StageRunState.S0Active,
            "关闭控制中心窗体后共享 StageBackendRouter 未被误释放仍可正常工作");
        Assert(runtime.SetMode(CompanionMode.PureTool).Succeeded, "关闭窗体后运行时仍可正常切换回 PureTool");
    }

    // ==================== 8. Full Dispose Idempotency & Resource Cleanup ====================

    private static void TestDisposeIdempotencyAndFullCleanup()
    {
        var now = BaseUtc;
        string tempRepo = Path.Combine(Path.GetTempPath(), "ftc-rt-git-" + Guid.NewGuid().ToString("N"));
        string gitDir = Path.Combine(tempRepo, ".git");
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(gitDir, "HEAD"), "ref: refs/heads/main\n");

        try
        {
            var watchHwnd = new IntPtr(0x8001);
            var watchProbe = new FakeWindowWatchProbe(watchHwnd);
            watchProbe.SetWindow(new WatchWindowInfo(watchHwnd, "Code.exe", "repo - VSCode", IsAlive: true, ProcessId: 8001));
            FakeStageBackend? liveBackend = null;
            FakeCapturer? liveCapturer = null;

            var runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
                InitialMode: CompanionMode.InteractiveCompanion,
                InitialConsents: new CompanionExplicitConsents(SensorsConsented: true, ScreenSamplingConsented: true, VoiceInputConsented: true),
                UtcNow: () => now,
                GitRepoPath: tempRepo,
                StageRouterOptions: new StageBackendRouterOptions(
                    InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
                    BackendFactory: route =>
                    {
                        var fb = new FakeStageBackend(route);
                        liveBackend = fb;
                        return fb;
                    }),
                WindowWatchProbe: watchProbe,
                WindowWatchCapturerFactory: (IntPtr hwnd, out string failureReason) =>
                {
                    failureReason = string.Empty;
                    liveCapturer = new FakeCapturer(hwnd, "WGC Single-Window");
                    liveCapturer.SetSolidColor(100, 150, 200);
                    return liveCapturer;
                }));

            // Spin up every managed resource (Stage, OTLP on ephemeral loopback port 0, Git watcher, Watch guard, Voice)
            runtime.StageRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
            bool otlpStarted = runtime.OtlpReceiver.Start(0, out var otlpMsg);
            Assert(otlpStarted && runtime.OtlpReceiver.IsRunning && runtime.OtlpReceiver.BoundPort > 0, $"OTLP 临时端口应启动：{otlpMsg}");
            Assert(runtime.GitWatcher is not null && runtime.GitWatcher.Start() && runtime.GitWatcher.IsWatching, "Git 监听应启动");
            Assert(runtime.WindowWatchGuard.BindWindow(watchHwnd, "code", explicitUserConsent: true).Succeeded, "单窗陪看应绑定");
            runtime.VoiceController.Enable(VoiceEnvironmentSnapshot.Ready);

            var activeSnap = runtime.GetRuntimeSnapshot();
            Assert(!activeSnap.IsDisposed && activeSnap.IsOtlpRunning && activeSnap.IsGitWatcherRunning && activeSnap.IsWindowWatchCapturing && activeSnap.IsVoiceEnabled && activeSnap.IsStageBackendReady,
                "释放前各活跃子系统均应在健康快照中体现");

            // First Dispose + repeated sequential Dispose + concurrent multi-thread Dispose -> MUST NOT throw!
            runtime.Dispose();
            runtime.Dispose();
            Parallel.For(0, 8, _ => runtime.Dispose());

            Assert(runtime.IsDisposed, "释放后 IsDisposed 必须为 true");
            Assert(!runtime.OtlpReceiver.IsRunning, "释放后 OTLP 接收器必须停止");
            Assert(!runtime.WindowWatchGuard.IsEnabled && !runtime.WindowWatchGuard.IsCapturing, "释放后单窗陪看必须关闭");
            Assert(runtime.VoiceController.State == VoiceSessionState.Disabled, "释放后语音必须关闭");
            Assert(runtime.StageRouter.ActiveBackend is null, "释放后舞台后端必须置空");
            Assert(liveBackend is { Disposed: true }, "活跃舞台后端必须被释放");
            Assert(liveCapturer is { Disposed: true }, "活跃单窗采集器必须被释放");

            var disposedSnap = runtime.GetRuntimeSnapshot();
            Assert(disposedSnap.IsDisposed
                && !disposedSnap.IsOtlpRunning
                && !disposedSnap.IsGitWatcherRunning
                && !disposedSnap.IsWindowWatchEnabled
                && !disposedSnap.IsVoiceEnabled
                && !disposedSnap.IsStageBackendReady,
                "释放后调用 GetRuntimeSnapshot() 必须安全返回全停机与 IsDisposed=true");
        }
        finally
        {
            try { Directory.Delete(tempRepo, recursive: true); } catch { }
        }
    }

    // ==================== Deterministic Offline Fakes & STA Helpers ====================

    private static void EnsureAllHandlesCreated(Control root)
    {
        _ = root.Handle;
        foreach (Control child in root.Controls)
            EnsureAllHandlesCreated(child);
    }

    private static void RunOnSta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            action();
            return;
        }

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            throw new InvalidOperationException(captured.Message, captured);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeStageBackend : IStageBackend
    {
        public FakeStageBackend(StageBackendRoute route)
        {
            Route = route;
            Capabilities = new StageCapabilities(
                Kind: StageBackendRouter.ToStageBackendKind(route),
                Version: StageProtocolVersion.Current,
                SupportsVrm10: route is StageBackendRoute.WebView2 or StageBackendRoute.NativeD3D11,
                SupportsDepthVfx: route is StageBackendRoute.WebView2 or StageBackendRoute.NativeD3D11,
                SupportsLive2DSlot: route == StageBackendRoute.WebView2,
                SupportsPngTuber: route == StageBackendRoute.PngTuber,
                SupportsRive: route == StageBackendRoute.Rive2D,
                SupportsCompositionHosting: route is StageBackendRoute.WebView2 or StageBackendRoute.NativeD3D11,
                SupportsSteppedAnimation: true);
        }

        public StageBackendRoute Route { get; }
        public StageCapabilities Capabilities { get; }
        public bool IsReady { get; private set; }
        public StageRunState RunState { get; private set; } = StageRunState.S3Hibernated;
        public bool IsVisible { get; private set; }
        public bool IsTopMost { get; private set; }
        public int HideImmediateCount { get; private set; }
        public bool Disposed { get; private set; }

        public Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
        {
            if (Disposed) return Task.FromResult(false);
            IsReady = true;
            IsVisible = true;
            IsTopMost = true;
            RunState = StageRunState.S0Active;
            return Task.FromResult(true);
        }

        public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost)
        {
            IsVisible = visible && RunState != StageRunState.S3Hibernated;
            IsTopMost = topMost && IsVisible;
        }

        public void PushState(in Gpu3DStatePacket state) { }

        public void RequestHideImmediate()
        {
            IsVisible = false;
            IsTopMost = false;
            HideImmediateCount++;
        }

        public void SetRunState(StageRunState state)
        {
            RunState = state;
            if (state == StageRunState.S3Hibernated)
            {
                IsReady = false;
                IsVisible = false;
                IsTopMost = false;
            }
        }

        public void Dispose()
        {
            Disposed = true;
            IsReady = false;
            IsVisible = false;
            IsTopMost = false;
        }
    }

    private sealed class FakeWindowWatchProbe : IWindowWatchProbe
    {
        private readonly Dictionary<IntPtr, WatchWindowInfo> _windows = new();

        public FakeWindowWatchProbe(IntPtr foregroundHwnd)
        {
            ForegroundHwnd = foregroundHwnd;
        }

        public IntPtr ForegroundHwnd { get; set; }

        public void SetWindow(WatchWindowInfo info) => _windows[info.Hwnd] = info;

        public IntPtr GetForegroundWindow() => ForegroundHwnd;

        public bool TryInspectWindow(IntPtr hwnd, out WatchWindowInfo info)
        {
            if (_windows.TryGetValue(hwnd, out info))
                return true;
            info = new WatchWindowInfo(hwnd, string.Empty, string.Empty, IsAlive: false);
            return false;
        }
    }

    private sealed class FakeCapturer : MobileScreenStreamService.IDesktopFrameCapturer
    {
        private byte _r, _g, _b;

        public FakeCapturer(IntPtr hwnd, string backendName)
        {
            Hwnd = hwnd;
            BackendName = backendName;
        }

        public IntPtr Hwnd { get; }
        public string BackendName { get; }
        public bool Disposed { get; private set; }

        public void SetSolidColor(byte r, byte g, byte b)
        {
            _r = r;
            _g = g;
            _b = b;
        }

        public bool TryGetSourceSize(out int width, out int height)
        {
            width = 1280;
            height = 720;
            return true;
        }

        public bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed)
        {
            if (Disposed)
            {
                changed = false;
                return false;
            }
            changed = true;
            int len = Math.Min(dstBgra.Length, dstW * dstH * 4);
            for (int i = 0; i + 3 < len; i += 4)
            {
                dstBgra[i] = _b;
                dstBgra[i + 1] = _g;
                dstBgra[i + 2] = _r;
                dstBgra[i + 3] = 255;
            }
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeDesktopLayerProbe : IDesktopLayerProbe
    {
        private readonly IntPtr _workerWHwnd;

        public FakeDesktopLayerProbe(IntPtr workerWHwnd)
        {
            _workerWHwnd = workerWHwnd;
        }

        public int AttachCount { get; private set; }
        public int DetachTopMostCount { get; private set; }
        public int HideCount { get; private set; }

        public bool TryFindWorkerW(out IntPtr workerWHwnd, out string detail)
        {
            workerWHwnd = _workerWHwnd;
            detail = "ok";
            return workerWHwnd != IntPtr.Zero;
        }

        public bool TryAttachToWorkerW(IntPtr stageHwnd, IntPtr workerWHwnd, out string detail)
        {
            AttachCount++;
            detail = "ok";
            return true;
        }

        public bool TryDetachAndSetTopMost(IntPtr stageHwnd, out string detail)
        {
            DetachTopMostCount++;
            detail = "ok";
            return true;
        }

        public bool TryHideStage(IntPtr stageHwnd, out string detail)
        {
            HideCount++;
            detail = "ok";
            return true;
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
