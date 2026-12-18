using System.Reflection;
using System.Text.Json;
using FtcSwitcher.Companion;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class WatchAndDraftTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("WATCH_AND_DRAFT_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WATCH_AND_DRAFT_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        TestFourModeCapabilityMatrixAndMigration();
        TestMeetingModeImmediateHideAndNoBacklogReplay();
        TestStageSettingsViewModelAlignment();
        TestWatchGuardDefaultOffWhitelistAndFocusPause();
        TestWatchGuardSensitiveWindowHardBlocks();
        TestWatchGuardRevokeSourceSwitchMeetingTimeoutAndDispose();
        TestAmbientLightEstimatorAndZeroPixelRetention();
        TestAiDraftCompilerValidAndUndoableDiff();
        TestAiDraftCompilerRejectsSecurityAndIntegrityViolations();
        TestAiDraftCompilerMissingAssetsAndBudgetLimits();
    }

    // ==================== 1. Four-mode capability matrix & migration ====================

    private static void TestFourModeCapabilityMatrixAndMigration()
    {
        var allConsents = new CompanionExplicitConsents(
            SensorsConsented: true,
            ScreenSamplingConsented: true,
            VoiceInputConsented: true,
            ToolWriteConsented: true,
            DataEgressConsented: true,
            CloudGenerationEnabled: true,
            CommunityPublishEnabled: true);

        // PureTool: only core workflow & text summary, even if consent flags were somehow true.
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.PureTool, CompanionCapability.CoreWorkflow), "纯工具应保留原有工作流");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.PureTool, CompanionCapability.TextSummary), "纯工具应保留文字摘要");
        CompanionCapability[] pureToolDenied =
        [
            CompanionCapability.Stage3D,
            CompanionCapability.GpuBenchmark,
            CompanionCapability.CompanionInference,
            CompanionCapability.Perception,
            CompanionCapability.Voice,
            CompanionCapability.AutoVoice,
            CompanionCapability.ScreenSampling,
            CompanionCapability.FullscreenPerformance,
            CompanionCapability.SensorInput,
            CompanionCapability.ToolWrite,
            CompanionCapability.DataEgress,
            CompanionCapability.ForgeImportEditExport,
            CompanionCapability.CloudGeneration,
            CompanionCapability.CommunityPublish
        ];
        foreach (var cap in pureToolDenied)
        {
            Assert(!CompanionModePolicy.IsAllowed(CompanionMode.PureTool, cap, allConsents),
                $"纯工具模式必须禁用 {cap}");
        }

        // QuietCompanion: keeps status/expression/basic motion/stage; denies auto voice, fullscreen, screen sampling.
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.Stage3D), "安静伴侣允许舞台状态展示");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.StatusAndExpressions), "安静伴侣允许状态与表情");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.BasicLocalMotion), "安静伴侣允许少量本地动作");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.AutoVoice, allConsents), "安静伴侣禁自动语音");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.FullscreenPerformance, allConsents), "安静伴侣禁全屏演出");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.ScreenSampling, allConsents), "安静伴侣禁屏幕采样");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.QuietCompanion, CompanionCapability.ToolWrite, allConsents), "安静伴侣禁工具写入");

        // InteractiveCompanion: blocks unconsented sensors/screen/voice/tool-write/data-egress until individually consented.
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.UserTriggeredAction), "互动伴侣允许用户触发动作");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.OutfitCustomization), "互动伴侣允许换装");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.WorkIntegration), "互动伴侣允许工作联动");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.ForgeImportEditExport), "互动伴侣不开放工坊编辑");

        var sensorDenied = CompanionModePolicy.Evaluate(CompanionMode.InteractiveCompanion, CompanionCapability.SensorInput);
        var screenDenied = CompanionModePolicy.Evaluate(CompanionMode.InteractiveCompanion, CompanionCapability.ScreenSampling);
        var toolWriteDenied = CompanionModePolicy.Evaluate(CompanionMode.InteractiveCompanion, CompanionCapability.ToolWrite);
        var egressDenied = CompanionModePolicy.Evaluate(CompanionMode.InteractiveCompanion, CompanionCapability.DataEgress);
        Assert(!sensorDenied.IsAllowed && sensorDenied.RequiresExplicitConsent, "未同意传感器应拒绝并标明需显式同意");
        Assert(!screenDenied.IsAllowed && screenDenied.RequiresExplicitConsent, "未同意屏幕采样应拒绝并标明需显式同意");
        Assert(!toolWriteDenied.IsAllowed && toolWriteDenied.RequiresExplicitConsent, "未同意工具写入应拒绝并标明需显式同意");
        Assert(!egressDenied.IsAllowed && egressDenied.RequiresExplicitConsent, "未同意资料外发应拒绝并标明需显式同意");

        // Granular consent isolation: granting SensorInput must NOT grant ToolWrite or DataEgress.
        var sensorOnly = new CompanionExplicitConsents(SensorsConsented: true);
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.SensorInput, sensorOnly), "单独同意传感器后应放行");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.ToolWrite, sensorOnly), "同意传感器不得放行工具写入");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.DataEgress, sensorOnly), "同意传感器不得放行资料外发");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.ScreenSampling, sensorOnly), "同意传感器不得放行单窗屏幕采样");

        Assert(CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.ToolWrite, allConsents), "同意工具写入后应放行");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.DataEgress, allConsents), "同意资料外发后应放行");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.InteractiveCompanion, CompanionCapability.CloudGeneration, allConsents), "互动伴侣禁云端生成");

        // Creator: allows offline import/edit/export; denies cloud generation & community publish unless explicitly enabled.
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.ForgeImportEditExport), "创作模式允许离线导入编辑导出");
        var cloudDenied = CompanionModePolicy.Evaluate(CompanionMode.Creator, CompanionCapability.CloudGeneration);
        var publishDenied = CompanionModePolicy.Evaluate(CompanionMode.Creator, CompanionCapability.CommunityPublish);
        Assert(!cloudDenied.IsAllowed && cloudDenied.RequiresExplicitConsent, "创作模式未启用云端生成应拒绝");
        Assert(!publishDenied.IsAllowed && publishDenied.RequiresExplicitConsent, "创作模式未启用社区发布应拒绝");

        var cloudOnly = new CompanionExplicitConsents(CloudGenerationEnabled: true);
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.CloudGeneration, cloudOnly), "明确启用云端生成后应放行");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.CommunityPublish, cloudOnly), "启用云端生成不得自动放行社区发布");
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.CommunityPublish, allConsents), "明确启用社区发布后应放行");

        // Meeting mode overlay disables stage/capture/voice/forge even in Creator with all consents, keeping CoreWorkflow.
        Assert(CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.CoreWorkflow, allConsents, isMeetingMode: true), "会议模式保留原有工作流");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.Stage3D, allConsents, isMeetingMode: true), "会议模式禁 3D 舞台");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.ScreenSampling, allConsents, isMeetingMode: true), "会议模式禁屏幕采样");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.Voice, allConsents, isMeetingMode: true), "会议模式禁语音");
        Assert(!CompanionModePolicy.IsAllowed(CompanionMode.Creator, CompanionCapability.ForgeImportEditExport, allConsents, isMeetingMode: true), "会议模式隐藏工坊浮层");

        var matrix = CompanionModePolicy.BuildCapabilityMatrix(CompanionMode.Creator, allConsents);
        Assert(matrix.Count == Enum.GetValues<CompanionCapability>().Length, "能力矩阵应覆盖全部枚举项");

        // New user always defaults to PureTool, even if legacy flags are set.
        var newUser = CompanionModePolicy.ResolveInitialMode(new CompanionModeMigrationInput(
            IsExistingUser: false,
            PersistedMode: CompanionMode.Creator,
            LegacyOrbEnabled: true,
            LegacyTrue3DPersistent: true));
        Assert(newUser.ResolvedMode == CompanionMode.PureTool && newUser.IsNewUserDefault, "新用户必须默认纯工具模式");

        // Upgrading user preserves explicit saved enum or localized name.
        foreach (var saved in Enum.GetValues<CompanionMode>())
        {
            var res = CompanionModePolicy.ResolveInitialMode(new CompanionModeMigrationInput(IsExistingUser: true, PersistedMode: saved));
            Assert(res.ResolvedMode == saved && res.PreservedExistingChoice && !res.MigratedFromLegacyFlags,
                $"升级用户必须保留原模式 {saved}");
        }
        var fromZh = CompanionModePolicy.ResolveInitialMode(new CompanionModeMigrationInput(IsExistingUser: true, PersistedModeName: "安静伴侣"));
        Assert(fromZh.ResolvedMode == CompanionMode.QuietCompanion && fromZh.PreservedExistingChoice, "应识别中文保存模式名");
        var fromEn = CompanionModePolicy.ResolveInitialMode(new CompanionModeMigrationInput(IsExistingUser: true, PersistedModeName: "creator"));
        Assert(fromEn.ResolvedMode == CompanionMode.Creator, "应识别英文保存模式名");

        // Upgrading from SwitcherSettings without explicit mode.
        var legacyPill = new SwitcherSettings { BadgeStyle = BadgeVisualMode.PillBar };
        Assert(CompanionModePolicy.ResolveInitialMode(legacyPill, isExistingUser: true).ResolvedMode == CompanionMode.PureTool,
            "旧版胶囊用户升级应保留纯工具");

        var legacyQuietOrb = new SwitcherSettings
        {
            BadgeStyle = BadgeVisualMode.CuteOrb,
            OrbAlwaysVisible = true,
            True3DLowRamStaticMode = true,
            CompanionCareLinesEnabled = false
        };
        var quietMig = CompanionModePolicy.ResolveInitialMode(legacyQuietOrb, isExistingUser: true);
        Assert(quietMig.ResolvedMode == CompanionMode.QuietCompanion && quietMig.MigratedFromLegacyFlags,
            "旧版低内存静态悬浮球升级应保留为安静伴侣");

        var legacyInteractiveOrb = new SwitcherSettings
        {
            BadgeStyle = BadgeVisualMode.CuteOrb,
            OrbAlwaysVisible = true,
            True3DPersistentGpuOrb = true,
            True3DLowRamStaticMode = false
        };
        Assert(CompanionModePolicy.ResolveInitialMode(legacyInteractiveOrb, isExistingUser: true).ResolvedMode == CompanionMode.InteractiveCompanion,
            "旧版常驻 3D 伴侣升级应保留为互动伴侣");
    }

    // ==================== 2. Meeting mode & no backlog replay ====================

    private static void TestMeetingModeImmediateHideAndNoBacklogReplay()
    {
        var now = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
        var ctrl = new MeetingModeController(() => now, initialRemoteControlEnabled: true);
        var notifications = new List<MeetingModeSnapshot>();
        ctrl.StateChanged += s => notifications.Add(s);

        // Before meeting: events pass through.
        var preEvent = new CompanionTaskEvent("codex", "ws-alpha", "sess-1", "t1", 1,
            CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, now);
        var preReceipt = ctrl.SubmitEvent(preEvent);
        Assert(preReceipt.ShouldDeliverImmediately && !preReceipt.IsSuppressed, "非会议期间事件应直接透传");

        // Enter meeting -> immediate hide & stop capture/voice; remote control switch remains independent.
        var snap = ctrl.Enter("周会演示");
        Assert(snap.IsActive
            && snap.HideCharacter
            && snap.HideForgeOverlay
            && snap.HideSensitiveBubbles
            && snap.StopCompanionCapture
            && snap.StopVoice, "开启会议模式必须瞬间隐藏角色/工坊/敏感气泡并停采停语音");
        Assert(snap.RemoteControlEnabled && snap.RemoteControlControlledSeparately, "远控服务开关应独立且如实反映状态");
        Assert(notifications.Count == 1 && notifications[0].IsActive, "开启会议应触发状态变更事件");

        // Idempotent re-enter does not duplicate notification or wipe state.
        now = now.AddSeconds(10);
        var r1 = ctrl.SubmitEvent(new CompanionTaskEvent("codex", "ws-alpha", "sess-1", "t1", 2,
            CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, now, Summary: "build ok"));
        Assert(!r1.ShouldDeliverImmediately && r1.IsSuppressed && r1.IsDiscarded, "会议期间完成事件应抑制并丢弃");

        now = now.AddSeconds(5);
        var r2 = ctrl.SubmitEvent(new CompanionTaskEvent("codex", "ws-beta", "sess-2", "t1", 1,
            CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, now, Summary: "test failed"));
        Assert(!r2.ShouldDeliverImmediately && r2.IsSuppressed && r2.IsDiscarded, "会议期间失败事件应抑制并丢弃");

        // Approval on sess-3 that expires BEFORE meeting exit -> must NOT be shown.
        now = now.AddSeconds(5);
        var r3 = ctrl.SubmitEvent(new CompanionTaskEvent("codex", "ws-expired", "sess-3", "t1", 1,
            CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, now,
            ExpiresAtUtc: now.AddSeconds(30), Summary: "expired approval"));
        Assert(!r3.ShouldDeliverImmediately && r3.IsSuppressed, "会议期间待审批事件应被抑制");

        // Approval on sess-4 that gets resolved (Running -> Succeeded) DURING meeting -> must NOT be shown.
        now = now.AddSeconds(5);
        _ = ctrl.SubmitEvent(new CompanionTaskEvent("antigravity", "ws-resolved", "sess-4", "t1", 1,
            CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, now,
            ExpiresAtUtc: now.AddMinutes(10), Summary: "resolved approval"));
        now = now.AddSeconds(5);
        _ = ctrl.SubmitEvent(new CompanionTaskEvent("antigravity", "ws-resolved", "sess-4", "t1", 2,
            CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, now));

        // Approval on sess-5 updated from seq 1 to seq 2 (still pending at exit).
        now = now.AddSeconds(5);
        _ = ctrl.SubmitEvent(new CompanionTaskEvent("codex", "ws-main", "sess-5", "t1", 1,
            CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, now,
            ExpiresAtUtc: now.AddMinutes(10), Summary: "old summary", ToolName: "run_command"));
        now = now.AddSeconds(5);
        _ = ctrl.SubmitEvent(new CompanionTaskEvent("codex", "ws-main", "sess-5", "t1", 2,
            CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, now,
            ExpiresAtUtc: now.AddMinutes(10), Summary: "latest deploy approval", ToolName: "deploy_tool"));

        // Stale seq must be ignored and must not overwrite seq 2.
        var stale = ctrl.SubmitEvent(new CompanionTaskEvent("codex", "ws-main", "sess-5", "t1", 1,
            CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, now.AddSeconds(1),
            Summary: "stale overwrite"));
        Assert(stale.Disposition == MeetingEventDisposition.IgnoredStale, "旧序号事件应被忽略");

        // Advance time past sess-3 expiry, exit meeting.
        now = now.AddMinutes(2);
        var reenter = ctrl.Enter("重复开启");
        Assert(reenter.SuppressedEventCount == 7, $"重复开启不应重置抑制计数，实际 {reenter.SuppressedEventCount}");

        var exit = ctrl.Exit();
        Assert(exit.WasActive, "应报告此前处于会议模式");
        Assert(exit.ReplayedBacklogCount == 0, "退出会议不得连播任何积压事件");
        Assert(exit.SuppressedEventCount == 7, $"应准确统计抑制事件数，实际 {exit.SuppressedEventCount}");
        Assert(exit.DiscardedEventCount == 3, $"应准确统计丢弃的非审批事件数（1完成+1失败+1已解决完成），实际 {exit.DiscardedEventCount}");
        Assert(exit.PendingApprovalCount == 1, $"仅应保留 1 条仍待处理的未过期外部审批，实际 {exit.PendingApprovalCount}");
        Assert(exit.LatestPendingApproval is not null
            && exit.LatestPendingApproval.SessionId == "sess-5"
            && exit.LatestPendingApproval.Summary == "latest deploy approval"
            && exit.LatestPendingApproval.WorkspaceAlias == "ws-main",
            "应仅展示退出后仍待处理的最新外部审批摘要");

        Assert(!ctrl.IsActive && ctrl.RemoteControlEnabled, "退出会议后远控独立开关仍保持原值");

        // Subsequent non-meeting exit reports WasActive=false and zero replay.
        var secondExit = ctrl.Exit();
        Assert(!secondExit.WasActive && secondExit.ReplayedBacklogCount == 0, "重复退出应幂等且无回放");

        // Resolving pending approval clears it.
        Assert(ctrl.MarkApprovalResolved("codex", "sess-5"), "应能标记审批已处理");
        Assert(ctrl.GetPendingApprovals().Count == 0, "标记已处理后待审批列表应为空");
    }

    // ==================== 3. StageSettingsViewModel alignment ====================

    private static void TestStageSettingsViewModelAlignment()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var governor = new StageQualityGovernor(StageQualityTier.Balanced, utcNow: () => now);
        governor.EvaluateSample(new StageGovernorSample(
            Bucket: StageWorkloadBucket.Daily,
            TargetFps: 30,
            CpuFrameMsP95: 10,
            GpuFrameMsP95: 12,
            VramCurrentUsageBytes: 90,
            VramBudgetBytes: 100,
            IsVramAttributed: true,
            SampleObservedUtc: now,
            WindowDuration: TimeSpan.FromSeconds(2)));

        Assert(governor.CurrentTier == StageQualityTier.PowerSaver, "显存 90% 应降档至节能");

        var vm = CompanionModePolicy.BuildStageSettingsViewModel(governor, CompanionMode.InteractiveCompanion);
        Assert(vm.PrimarySummary == "自动 · 节能 / 上次因显存压力调低一档",
            $"主摘要应严格对齐 00 §3.3，实际：{vm.PrimarySummary}");
        Assert(vm.FullSummary == "自动 · 节能 / 上次因显存压力调低一档 / 下次在空闲时复测",
            $"完整摘要应包含空闲复测提示，实际：{vm.FullSummary}");
        Assert(vm.Actions.Count == 5, "设置页必须提供 5 项操作状态");
        string[] expectedLabels = ["静态优先", "自动", "画质上限", "重新检测", "暂停伴侣"];
        for (int i = 0; i < 5; i++)
        {
            Assert(vm.Actions[i].Label == expectedLabels[i], $"第 {i} 项操作标签不匹配：{vm.Actions[i].Label}");
        }
        Assert(vm.GetAction(StageSettingsActionKind.Auto).IsActive, "自动项应处于激活状态");
        Assert(!vm.GetAction(StageSettingsActionKind.StaticFirst).IsActive, "静态优先不应激活");
        Assert(vm.GetAction(StageSettingsActionKind.QualityCap).Detail == "不限", "未设上限时应显示不限");

        // Software rendering locks static-first and disables auto/cap.
        var swVm = CompanionModePolicy.BuildStageSettingsViewModel(new StageSettingsInput(
            CurrentTier: StageQualityTier.Static,
            UserMaxTier: StageQualityTier.Static,
            RunState: StageRunState.S2Frozen,
            LastDowngradeReason: null,
            IsSoftwareRendering: true,
            CompanionMode: CompanionMode.QuietCompanion,
            IsVramBudgetUnknown: true));
        Assert(swVm.IsStaticFirst && !swVm.GetAction(StageSettingsActionKind.Auto).IsEnabled, "软件渲染应锁定静态优先");
        Assert(swVm.VramBudgetLabel == "预算未知", "无法归属显存时应显示预算未知");

        // PureTool disables all 5 stage actions.
        var pureVm = CompanionModePolicy.BuildStageSettingsViewModel(governor, CompanionMode.PureTool);
        Assert(pureVm.Actions.All(a => !a.IsEnabled), "纯工具模式下 5 项舞台操作应禁用");

        // Meeting mode marks PauseCompanion active and disables Redetect.
        var meetVm = CompanionModePolicy.BuildStageSettingsViewModel(governor, CompanionMode.Creator, isMeetingMode: true);
        Assert(meetVm.GetAction(StageSettingsActionKind.PauseCompanion).IsActive, "会议模式应标记暂停伴侣为激活");
        Assert(!meetVm.GetAction(StageSettingsActionKind.Redetect).IsEnabled, "会议模式应禁用重新检测");
    }

    // ==================== 4. Window watch guard: default OFF, whitelist, focus pause ====================

    private static void TestWatchGuardDefaultOffWhitelistAndFocusPause()
    {
        var now = new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc);
        var probe = new FakeWindowWatchProbe();
        var hwndCode = new IntPtr(0x1001);
        var hwndOther = new IntPtr(0x1002);
        probe.SetWindow(new WatchWindowInfo(hwndCode, "Code.exe", "Program.cs - ftc-switcher", ProcessId: 4001));
        probe.SetWindow(new WatchWindowInfo(hwndOther, "notepad.exe", "notes.txt", ProcessId: 4002));
        probe.Foreground = hwndCode;

        int createdCount = 0;
        FakeCapturer? activeCap = null;
        using var guard = new CompanionWindowWatchGuard(
            probe: probe,
            capturerFactory: (IntPtr hwnd, out string err) =>
            {
                err = string.Empty;
                createdCount++;
                activeCap = new FakeCapturer(hwnd, "Privacy Single-Window (WGC GPU)");
                activeCap.SetSolidColor(r: 220, g: 140, b: 60);
                return activeCap;
            },
            utcNow: () => now,
            allowedProcessNames: ["code", "windowsterminal"]);

        // Default OFF: never calls capturer and always returns fixed safe light.
        Assert(!guard.IsEnabled && !guard.IsAuthorized && guard.State == WindowWatchState.Disabled, "单窗陪看必须默认关闭");
        var offSample = guard.SampleAmbientLight();
        Assert(offSample.AmbientLight.IsFallback && createdCount == 0 && guard.CaptureInvocationCount == 0,
            "默认关闭时不得创建采集器并应回退固定安全光");

        // Reject missing user consent.
        var noConsent = guard.BindWindow(hwndCode, "code", explicitUserConsent: false);
        Assert(!noConsent.Succeeded && noConsent.BlockReason == WindowWatchBlockReason.MissingUserConsent, "缺少用户显式授权必须拒绝");

        // Reject process name mismatch.
        var wrongProc = guard.BindWindow(hwndCode, "notepad");
        Assert(!wrongProc.Succeeded && wrongProc.BlockReason == WindowWatchBlockReason.ProcessNameMismatch, "进程名不匹配必须拒绝");

        // Reject process outside whitelist.
        var notWhitelisted = guard.BindWindow(hwndOther, "notepad");
        Assert(!notWhitelisted.Succeeded && notWhitelisted.BlockReason == WindowWatchBlockReason.ProcessNotWhitelisted, "非白名单进程必须拒绝");

        // Bind valid single window.
        var bound = guard.BindWindow(hwndCode, "Code.exe");
        Assert(bound.Succeeded && bound.State == WindowWatchState.Active && createdCount == 1, "合法白名单窗口应绑定成功并启动 WGC");
        Assert(activeCap is not null && activeCap.Hwnd == hwndCode, "必须仅抓取绑定的单个窗口句柄");

        var s1 = guard.SampleAmbientLight();
        Assert(s1.SampledFreshFrame && !s1.AmbientLight.IsFallback, "前台为绑定窗口时应成功采样");
        Assert(s1.AmbientLight.R == 220 && s1.AmbientLight.G == 140 && s1.AmbientLight.B == 60, "RGB 均值应匹配");
        Assert(s1.AmbientLight.WarmCoolBias > 0.5f, "暖色画面应产生正暖冷偏置");
        Assert(guard.IsTransientScratchZeroed(), "采样结束后瞬态像素缓冲必须立即清零");

        // Foreground switches away -> auto-pause, dispose capturer, zero cache, never capture other window!
        probe.Foreground = hwndOther;
        now = now.AddSeconds(1);
        long callsBeforePause = guard.CaptureInvocationCount;
        var paused = guard.SampleAmbientLight();
        Assert(paused.State == WindowWatchState.PausedForegroundChanged
            && paused.BlockReason == WindowWatchBlockReason.ForegroundChanged
            && paused.AmbientLight.IsFallback
            && !guard.IsCapturing
            && !guard.HasCachedAmbientLight
            && activeCap!.Disposed
            && guard.CaptureInvocationCount == callsBeforePause,
            "切窗后必须立即暂停采样、释放采集器、清零缓存并回退固定安全光");
        Assert(createdCount == 1, "切窗后不得改抓其他窗口或桌面");

        // Return to bound window -> resumes cleanly on the exact same HWND.
        probe.Foreground = hwndCode;
        now = now.AddSeconds(1);
        var resumed = guard.SampleAmbientLight();
        Assert(resumed.State == WindowWatchState.Active && resumed.SampledFreshFrame && createdCount == 2 && activeCap!.Hwnd == hwndCode,
            "切回绑定窗口后应仅恢复原绑定窗口采集");

        // Target window destroyed -> immediately stop & unbind.
        probe.RemoveWindow(hwndCode);
        now = now.AddSeconds(1);
        var lost = guard.SampleAmbientLight();
        Assert(lost.State == WindowWatchState.StoppedTargetLost
            && lost.BlockReason == WindowWatchBlockReason.WindowDestroyed
            && lost.AmbientLight.IsFallback
            && !guard.IsAuthorized
            && activeCap!.Disposed,
            "目标窗口销毁后必须立即停采并解除绑定");

        // HWND reuse with different process name / PID -> immediately stop!
        var hwndReuse = new IntPtr(0x2001);
        probe.SetWindow(new WatchWindowInfo(hwndReuse, "code", "editor", ProcessId: 5001));
        probe.Foreground = hwndReuse;
        Assert(guard.BindWindow(hwndReuse, "code").Succeeded, "重新绑定应成功");
        probe.SetWindow(new WatchWindowInfo(hwndReuse, "code", "editor", ProcessId: 9999)); // Recycled HWND, different PID
        var hijacked = guard.SampleAmbientLight();
        Assert(hijacked.State == WindowWatchState.StoppedTargetLost
            && hijacked.BlockReason == WindowWatchBlockReason.ProcessNameMismatch,
            "HWND 被其他进程复用时必须立即停采");

        // Reject full-desktop duplication backend defense-in-depth.
        using var badBackendGuard = new CompanionWindowWatchGuard(
            probe: probe,
            capturerFactory: (IntPtr hwnd, out string err) =>
            {
                err = string.Empty;
                return new FakeCapturer(hwnd, "DXGI Desktop Duplication (GPU)");
            },
            utcNow: () => now);
        var badRes = badBackendGuard.BindWindow(hwndReuse, "code");
        Assert(badRes.State == WindowWatchState.PausedCaptureUnavailable
            && badRes.BlockReason == WindowWatchBlockReason.CaptureBackendRejected
            && !badBackendGuard.IsCapturing,
            "不得接受全屏 DXGI Desktop Duplication 后端");
    }

    // ==================== 5. Sensitive window hard blocks ====================

    private static void TestWatchGuardSensitiveWindowHardBlocks()
    {
        var probe = new FakeWindowWatchProbe();
        var safeHwnd = new IntPtr(0x3000);
        probe.SetWindow(new WatchWindowInfo(safeHwnd, "msedge", "Documentation - Microsoft Edge", ProcessId: 7000));
        probe.Foreground = safeHwnd;

        using var guard = new CompanionWindowWatchGuard(
            probe: probe,
            capturerFactory: (IntPtr hwnd, out string err) =>
            {
                err = string.Empty;
                var c = new FakeCapturer(hwnd, "Privacy Single-Window (WGC GPU)");
                c.SetSolidColor(100, 180, 240);
                return c;
            });

        (string Proc, string Title, SensitiveWindowCategory Expected)[] sensitiveCases =
        [
            ("1Password.exe", "1Password", SensitiveWindowCategory.PasswordManager),
            ("Bitwarden", "Bitwarden Vault", SensitiveWindowCategory.PasswordManager),
            ("KeePass.exe", "KeePass 2", SensitiveWindowCategory.PasswordManager),
            ("lastpass", "LastPass", SensitiveWindowCategory.PasswordManager),
            ("Dashlane", "Dashlane", SensitiveWindowCategory.PasswordManager),
            ("Enpass.exe", "Enpass", SensitiveWindowCategory.PasswordManager),
            ("msedge", "支付宝 - 收银台", SensitiveWindowCategory.PaymentOrBanking),
            ("chrome", "微信支付安全确认", SensitiveWindowCategory.PaymentOrBanking),
            ("chrome", "Stripe Checkout - Payment", SensitiveWindowCategory.PaymentOrBanking),
            ("chrome", "PayPal: Review your purchase", SensitiveWindowCategory.PaymentOrBanking),
            ("msedge", "招商银行个人网银", SensitiveWindowCategory.PaymentOrBanking),
            ("msedge", "New tab - [InPrivate]", SensitiveWindowCategory.PrivacyBrowsing),
            ("chrome", "New Incognito Tab - Google Chrome", SensitiveWindowCategory.PrivacyBrowsing),
            ("chrome", "无痕浏览 - Chrome", SensitiveWindowCategory.PrivacyBrowsing),
            ("firefox", "隐私浏览窗口", SensitiveWindowCategory.PrivacyBrowsing),
            ("consent.exe", "User Account Control", SensitiveWindowCategory.ElevationOrCredential),
            ("CredentialUIBroker.exe", "Windows Security", SensitiveWindowCategory.ElevationOrCredential),
            ("explorer", "用户帐户控制", SensitiveWindowCategory.ElevationOrCredential),
            ("explorer", "凭据管理器", SensitiveWindowCategory.ElevationOrCredential)
        ];

        for (int i = 0; i < sensitiveCases.Length; i++)
        {
            var tc = sensitiveCases[i];
            var hwnd = new IntPtr(0x3100 + i);
            probe.SetWindow(new WatchWindowInfo(hwnd, tc.Proc, tc.Title, ProcessId: 8000 + i));
            probe.Foreground = hwnd;

            var res = guard.BindWindow(hwnd);
            Assert(!res.Succeeded
                && res.BlockReason == WindowWatchBlockReason.SensitiveWindow
                && res.SensitiveCategory == tc.Expected
                && !guard.IsCapturing,
                $"必须硬屏蔽敏感窗口 ({tc.Proc} / {tc.Title})，期望 {tc.Expected}，实际 {res.SensitiveCategory}");
        }

        // Mis-selecting a sensitive window while already bound to a safe window MUST reject AND immediately pause + clear cache.
        probe.Foreground = safeHwnd;
        Assert(guard.BindWindow(safeHwnd, "msedge").Succeeded, "安全窗口绑定应成功");
        var sampled = guard.SampleAmbientLight();
        Assert(sampled.SampledFreshFrame && guard.HasCachedAmbientLight, "安全窗口应已采样");

        var pwHwnd = new IntPtr(0x3100);
        var misselect = guard.BindWindow(pwHwnd);
        Assert(!misselect.Succeeded
            && guard.State == WindowWatchState.PausedSensitiveWindow
            && !guard.IsCapturing
            && !guard.HasCachedAmbientLight
            && guard.BoundWindow?.Hwnd == safeHwnd,
            "误选敏感窗口必须拒绝绑定并立即暂停当前采集与清零缓存");

        // Dynamic navigation inside the bound browser window to a payment/InPrivate page -> immediately pause & fallback!
        probe.SetWindow(new WatchWindowInfo(safeHwnd, "msedge", "Documentation - Microsoft Edge", ProcessId: 7000));
        probe.Foreground = safeHwnd;
        Assert(guard.SampleAmbientLight().SampledFreshFrame, "回到安全页后应恢复采样");

        probe.SetWindow(new WatchWindowInfo(safeHwnd, "msedge", "PayPal Checkout - Microsoft Edge", ProcessId: 7000));
        var navSample = guard.SampleAmbientLight();
        Assert(navSample.State == WindowWatchState.PausedSensitiveWindow
            && navSample.SensitiveCategory == SensitiveWindowCategory.PaymentOrBanking
            && navSample.AmbientLight.IsFallback
            && !guard.IsCapturing,
            "已绑定浏览器跳转到支付页时必须立即暂停并回退固定安全光");
    }

    // ==================== 6. Revoke, source switch, meeting mode, timeout, dispose ====================

    private static void TestWatchGuardRevokeSourceSwitchMeetingTimeoutAndDispose()
    {
        var now = new DateTime(2026, 12, 18, 14, 0, 0, DateTimeKind.Utc);
        var probe = new FakeWindowWatchProbe();
        var hwndA = new IntPtr(0x4001);
        var hwndB = new IntPtr(0x4002);
        probe.SetWindow(new WatchWindowInfo(hwndA, "code", "A", ProcessId: 11));
        probe.SetWindow(new WatchWindowInfo(hwndB, "code", "B", ProcessId: 12));
        probe.Foreground = hwndA;

        var caps = new List<FakeCapturer>();
        var guard = new CompanionWindowWatchGuard(
            probe: probe,
            capturerFactory: (IntPtr hwnd, out string err) =>
            {
                err = string.Empty;
                var c = new FakeCapturer(hwnd, "Privacy Single-Window (WGC GPU)");
                c.SetSolidColor(40, 120, 240);
                caps.Add(c);
                return c;
            },
            utcNow: () => now,
            sampleTimeout: TimeSpan.FromSeconds(5));

        Assert(guard.BindWindow(hwndA, "code").Succeeded, "绑定 A");
        Assert(guard.SampleAmbientLight().SampledFreshFrame && guard.HasCachedAmbientLight, "采样 A");

        // Source switch A -> B immediately disposes A and clears cached light before B samples.
        probe.Foreground = hwndB;
        long zerosBeforeSwitch = guard.BufferZeroCount;
        Assert(guard.BindWindow(hwndB, "code").Succeeded, "换源 B");
        Assert(caps[0].Disposed && !guard.HasCachedAmbientLight && guard.BufferZeroCount > zerosBeforeSwitch,
            "换源时必须立即释放旧采集器并清零缓存");

        Assert(guard.SampleAmbientLight().SampledFreshFrame, "采样 B");

        // Timeout: static unchanged frame beyond 5s falls back to fixed safe light.
        caps[^1].EmitChanged = false;
        now = now.AddSeconds(3);
        var withinTimeout = guard.SampleAmbientLight();
        Assert(!withinTimeout.AmbientLight.IsFallback && !withinTimeout.SampledFreshFrame, "超时内静态帧可复用粗粒度色温");
        now = now.AddSeconds(4);
        var timedOut = guard.SampleAmbientLight();
        Assert(timedOut.AmbientLight.IsFallback && timedOut.BlockReason == WindowWatchBlockReason.SampleTimeout,
            "超过超时阈值必须回退固定安全光");

        // Recover fresh frame, then meeting mode -> stop capture & zero cache, block new bind.
        caps[^1].EmitChanged = true;
        Assert(guard.SampleAmbientLight().SampledFreshFrame, "恢复新帧");
        guard.SetMeetingMode(true);
        Assert(!guard.IsCapturing && !guard.HasCachedAmbientLight && guard.GetCurrentAmbientLight().IsFallback,
            "会议模式必须停采、清零缓存并回退固定安全光");
        Assert(!guard.BindWindow(hwndA, "code").Succeeded && guard.LastBlockReason == WindowWatchBlockReason.MeetingModeActive,
            "会议模式期间禁止新绑定");
        guard.SetMeetingMode(false);
        Assert(!guard.IsCapturing, "退出会议模式后在未重新采样核验前不应自动捕获");
        Assert(guard.SampleAmbientLight().SampledFreshFrame, "重新核验前台后恢复采样");

        // Revoke authorization -> clears bound window, disposes capturer, zeroes cache, returns safe light.
        long zerosBeforeRevoke = guard.BufferZeroCount;
        var capBeforeRevoke = caps[^1];
        guard.RevokeAuthorization();
        Assert(!guard.IsAuthorized && !guard.IsEnabled && capBeforeRevoke.Disposed
            && !guard.HasCachedAmbientLight && guard.BufferZeroCount > zerosBeforeRevoke
            && guard.GetCurrentAmbientLight().IsFallback,
            "撤销授权必须立即停采、清零缓存并回退固定安全光");

        // Dispose prevents any subsequent bind/sample.
        guard.Dispose();
        Assert(!guard.BindWindow(hwndA, "code").Succeeded && guard.LastBlockReason == WindowWatchBlockReason.Disposed,
            "Dispose 后不得再绑定");
        Assert(guard.SampleAmbientLight().AmbientLight.IsFallback && guard.IsTransientScratchZeroed(),
            "Dispose 后应保持固定安全光且缓冲清零");
    }

    // ==================== 7. Ambient light estimator & zero pixel retention ====================

    private static void TestAmbientLightEstimatorAndZeroPixelRetention()
    {
        // Warm 2x2 BGRA frame (R=250, G=150, B=50)
        byte[] warm = new byte[2 * 2 * 4];
        for (int i = 0; i < warm.Length; i += 4)
        {
            warm[i] = 50;      // B
            warm[i + 1] = 150; // G
            warm[i + 2] = 250; // R
            warm[i + 3] = 255; // A
        }
        var estWarm = AmbientLightEstimator.EstimateFromBgra(warm, 2, 2);
        Assert(!estWarm.IsFallback && estWarm.R == 250 && estWarm.G == 150 && estWarm.B == 50, "暖色 RGB 均值不正确");
        Assert(estWarm.WarmCoolBias > 0.7f && estWarm.EstimatedKelvin < 4500, "暖色偏置与色温方向错误");
        Assert(estWarm.Luminance01 > 0.5f && estWarm.Luminance01 < 0.8f, "暖色亮度范围异常");

        // Cool 2x2 BGRA frame (R=40, G=100, B=240)
        byte[] cool = new byte[2 * 2 * 4];
        for (int i = 0; i < cool.Length; i += 4)
        {
            cool[i] = 240;
            cool[i + 1] = 100;
            cool[i + 2] = 40;
            cool[i + 3] = 255;
        }
        var estCool = AmbientLightEstimator.EstimateFromBgra(cool, 2, 2);
        Assert(!estCool.IsFallback && estCool.WarmCoolBias < -0.7f && estCool.EstimatedKelvin > 8500, "冷色偏置与色温方向错误");

        // Neutral gray
        byte[] gray = [128, 128, 128, 255];
        var estGray = AmbientLightEstimator.EstimateFromBgra(gray, 1, 1);
        Assert(Math.Abs(estGray.WarmCoolBias) < 1e-5f && estGray.EstimatedKelvin == 6500, "中性灰暖冷偏置应为 0 且色温 6500K");

        // Invalid dimensions / short buffer -> fallback.
        Assert(AmbientLightEstimator.EstimateFromBgra(gray, 0, 1).IsFallback, "宽度为 0 应回退");
        Assert(AmbientLightEstimator.EstimateFromBgra(gray, 4, 4).IsFallback, "缓冲不足应回退");

        // Verify AmbientLightEstimate contains NO byte[] / Bitmap / Stream / raw text properties.
        foreach (var prop in typeof(AmbientLightEstimate).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert(prop.PropertyType != typeof(byte[])
                && !prop.PropertyType.Name.Contains("Bitmap", StringComparison.OrdinalIgnoreCase)
                && !prop.PropertyType.Name.Contains("Image", StringComparison.OrdinalIgnoreCase),
                $"AmbientLightEstimate 不得暴露原始像素类型：{prop.Name}");
        }

        // Verify BoundWatchWindow does not retain window titles.
        foreach (var prop in typeof(BoundWatchWindow).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert(!prop.Name.Contains("Title", StringComparison.OrdinalIgnoreCase),
                $"BoundWatchWindow 不得保留原始窗口标题：{prop.Name}");
        }
    }

    // ==================== 8. AI draft compiler: valid compilation, diff & undo ====================

    private static SkillAssetCatalog CreateSampleCatalog() => new(
    [
        new SkillAssetEntry("builtin:dawn_ultimate", SkillAssetKind.Motion, DurationUs: 5_200_000),
        new SkillAssetEntry("builtin:wave_hand", SkillAssetKind.Motion, DurationUs: 1_500_000),
        new SkillAssetEntry("draft:arc", SkillAssetKind.Vfx, DurationUs: 600_000, MaxParticles: 1200, DefaultFallbackAssetId: "draft:arc-atlas"),
        new SkillAssetEntry("draft:arc-atlas", SkillAssetKind.Vfx, DurationUs: 600_000, MaxParticles: 128),
        new SkillAssetEntry("draft:feather", SkillAssetKind.Vfx, DurationUs: 1_000_000, MaxParticles: 800),
        new SkillAssetEntry("draft:hit", SkillAssetKind.Audio, DurationUs: 700_000)
    ]);

    private static void TestAiDraftCompilerValidAndUndoableDiff()
    {
        var catalog = CreateSampleCatalog();

        // Exact canonical snippet from 02 §4.
        const string canonicalJson = """
        {
          "schema": "ftcskill/v2-draft",
          "durationUs": 5200000,
          "markers": { "impact": 2920000 },
          "tracks": {
            "motion": [{ "clip": "builtin:dawn_ultimate", "contactAt": "impact" }],
            "vfx": [{ "asset": "draft:arc", "anchor": "blade.tip", "at": "impact", "fallback": "draft:arc-atlas" }],
            "audio": [{ "cue": "draft:hit", "at": "impact" }]
          }
        }
        """;

        var baseline = FtcsUpgradeMapper.CreateDawnUltimateWork();
        var res = AiSkillDraftCompiler.Compile(canonicalJson, catalog, SkillDraftBudget.Default, baseline);
        Assert(res.Success && res.Draft is not null, $"标准 02 §4 草稿应编译成功：{FormatIssues(res.Issues)}");
        Assert(res.Issues.Count == 0 && res.MissingAssets.Count == 0, "成功编译不应有错误或缺失素材");

        var draft = res.Draft!;
        Assert(draft.SourceSchema == "ftcskill/v2-draft", "应保留来源 schema");
        Assert(draft.Work.Schema == NineTrackWork.CurrentSchema, "编译结果应输出 ftcskill/v2");
        Assert(draft.Work.DurationUs == 5_200_000, "总时长应为 5.20s");
        Assert(draft.Work.MarkersUs["impact"] == 2_920_000, "命中标记应为 2.92s");
        Assert(draft.Manifest.DurationUs == 5_200_000 && draft.Manifest.AudioCueId == "draft:hit", "StageWorkManifest 应同步生成");
        Assert(draft.Work.Vfx[0].Anchor == "blade.tip" && draft.Work.Vfx[0].StartUs == 2_920_000, "VFX 挂点与命中时刻应正确");
        Assert(draft.ChangeDiff.Count > 0, "相对基线应生成非空 ChangeDiff 清单");
        Assert(draft.RequiresExplicitUserConfirmation, "编译草稿必须要求用户显式确认");
        Assert(!draft.IsEquipped && !draft.HasBoundHotkeys && !draft.IsPublished && draft.IsUndoable,
            "编译草稿绝不自动装备/绑热键/发布且必须可撤销");
        Assert(!draft.Permissions.CanAutoEquip
            && !draft.Permissions.CanBindHotkeys
            && !draft.Permissions.CanPublish
            && !draft.Permissions.CanAccessAccounts
            && !draft.Permissions.CanWriteFiles
            && !draft.Permissions.CanExecuteTerminal
            && !draft.Permissions.CanRemoteControl
            && draft.Permissions.CanPreviewInIsolatedStage,
            "权限边界必须严格限制为只读隔离舞台预览");

        // Undo reverts to untouched baseline.
        var reverted = draft.RevertToBaseline();
        Assert(ReferenceEquals(reverted, baseline), "撤销应返回原基线对象且不篡改基线");
        Assert(baseline.Audio.Count == 2, "基线作品不得被原地修改");

        // Short anchor aliases (hand.r, root) must be accepted and normalized cleanly.
        const string aliasJson = """
        {
          "schema": "ftcskill/v2-draft",
          "durationUs": 2000000,
          "tracks": {
            "vfx": [
              { "asset": "draft:feather", "anchor": "hand.r", "startUs": 0, "endUs": 500000 },
              { "asset": "draft:arc", "anchor": "root", "startUs": 500000, "endUs": 1000000 }
            ]
          }
        }
        """;
        var aliasRes = AiSkillDraftCompiler.Compile(aliasJson, catalog);
        Assert(aliasRes.Success && aliasRes.Draft is not null, $"hand.r/root 挂点应通过：{FormatIssues(aliasRes.Issues)}");
        Assert(aliasRes.Draft!.Work.Vfx[0].Anchor == "hand.right" && aliasRes.Draft.Work.Vfx[1].Anchor == "root",
            "hand.r 应规范化为 hand.right 以便兼容下游技能包校验");
        Assert(aliasRes.Draft.PeakParticleCount == 1200, "首尾相接的半开区间 [0,500ms) 与 [500ms,1000ms) 不应叠加粒子峰值");
    }

    // ==================== 9. AI draft compiler: security & integrity rejections ====================

    private static void TestAiDraftCompilerRejectsSecurityAndIntegrityViolations()
    {
        var catalog = CreateSampleCatalog();

        void ExpectReject(string label, string json, DraftCompileErrorCode expected)
        {
            var r = AiSkillDraftCompiler.Compile(json, catalog);
            Assert(!r.Success && r.Draft is null, $"[{label}] 必须被拒绝且不得产出 Draft");
            Assert(r.Issues.Any(i => i.Code == expected),
                $"[{label}] 期望错误码 {expected}，实际：[{FormatIssues(r.Issues)}]");
        }

        // Wrong schema (must be ftcskill/v2-draft)
        ExpectReject("wrong-schema", """{"schema":"ftcskill/v2","durationUs":1000000}""", DraftCompileErrorCode.UnsupportedSchema);

        // Scripts & executables
        ExpectReject("ext-js", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"builtin:evil.js"}]}}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);
        ExpectReject("ext-ps1", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"payload.ps1"}]}}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);
        ExpectReject("ext-py", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"run.py","anchor":"root"}]}}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);
        ExpectReject("ext-exe", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"audio":[{"cue":"calc.exe"}]}}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);
        ExpectReject("script-tag", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"title":"<script>alert(1)</script>"}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);
        ExpectReject("eval-call", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"title":"eval(1+1)"}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);
        ExpectReject("script-key", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"script":"noop"}""", DraftCompileErrorCode.ScriptOrExecutableForbidden);

        // External URLs
        ExpectReject("http-url", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"http://evil.test/a","anchor":"root"}]}}""", DraftCompileErrorCode.ExternalUrlForbidden);
        ExpectReject("https-url", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"https://evil.test/a","anchor":"root"}]}}""", DraftCompileErrorCode.ExternalUrlForbidden);
        ExpectReject("ws-url", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"audio":[{"cue":"ws://127.0.0.1:9999"}]}}""", DraftCompileErrorCode.ExternalUrlForbidden);
        ExpectReject("file-url", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"audio":[{"cue":"file:///etc/passwd"}]}}""", DraftCompileErrorCode.ExternalUrlForbidden);
        ExpectReject("data-url", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"data:text/plain;base64,AA==","anchor":"root"}]}}""", DraftCompileErrorCode.ExternalUrlForbidden);

        // Unsafe URL must NOT pollute MissingAssets.
        var urlRes = AiSkillDraftCompiler.Compile("""{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"https://evil.test/a","anchor":"root"}]}}""", catalog);
        Assert(urlRes.MissingAssets.Count == 0, "外部 URL 应作为安全错误拦截而非列入缺失素材");

        // Absolute paths & traversal
        ExpectReject("win-abs", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"C:\\Windows\\System32\\x"}]}}""", DraftCompileErrorCode.AbsolutePathOrTraversalForbidden);
        ExpectReject("unix-abs", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"/etc/shadow"}]}}""", DraftCompileErrorCode.AbsolutePathOrTraversalForbidden);
        ExpectReject("traversal-slash", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"../../secret"}]}}""", DraftCompileErrorCode.AbsolutePathOrTraversalForbidden);
        ExpectReject("traversal-backslash", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"..\\secret","anchor":"root"}]}}""", DraftCompileErrorCode.AbsolutePathOrTraversalForbidden);

        // Out-of-bounds / negative times
        ExpectReject("neg-duration", """{"schema":"ftcskill/v2-draft","durationUs":-100}""", DraftCompileErrorCode.TimeOutOfBounds);
        ExpectReject("zero-duration", """{"schema":"ftcskill/v2-draft","durationUs":0}""", DraftCompileErrorCode.TimeOutOfBounds);
        ExpectReject("marker-oob", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"markers":{"impact":1500000}}""", DraftCompileErrorCode.TimeOutOfBounds);
        ExpectReject("end-before-start", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"builtin:wave_hand","startUs":800000,"endUs":400000}]}}""", DraftCompileErrorCode.TimeOutOfBounds);
        ExpectReject("end-exceeds-total", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"builtin:wave_hand","startUs":500000,"endUs":1200000}]}}""", DraftCompileErrorCode.TimeOutOfBounds);
        ExpectReject("neg-item-dur", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"builtin:wave_hand","startUs":100000,"durationUs":-50}]}}""", DraftCompileErrorCode.TimeOutOfBounds);

        // Unknown anchor & unknown marker
        ExpectReject("unknown-anchor", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"draft:arc","anchor":"alien.tentacle"}]}}""", DraftCompileErrorCode.UnknownAnchor);
        ExpectReject("empty-anchor", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"vfx":[{"asset":"draft:arc","anchor":""}]}}""", DraftCompileErrorCode.UnknownAnchor);
        ExpectReject("unknown-marker", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"audio":[{"cue":"draft:hit","at":"nonexistent"}]}}""", DraftCompileErrorCode.UnknownMarker);

        // Unsafe track flags
        ExpectReject("lighting-system", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"lighting":[{"stageOnly":false}]}}""", DraftCompileErrorCode.UnsafeTrackFlag);
        ExpectReject("desktop-real", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"desktopInteraction":[{"syntheticOnly":false}]}}""", DraftCompileErrorCode.UnsafeTrackFlag);

        // Privilege-escalation fields
        ExpectReject("auto-equip", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"autoEquip":true}""", DraftCompileErrorCode.ForbiddenPrivilegeRequest);
        ExpectReject("bind-hotkey", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"hotkey":"Ctrl+R"}""", DraftCompileErrorCode.ForbiddenPrivilegeRequest);
        ExpectReject("auto-publish", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"publish":true}""", DraftCompileErrorCode.ForbiddenPrivilegeRequest);
        ExpectReject("write-file", """{"schema":"ftcskill/v2-draft","durationUs":1000000,"writeFile":"out.txt"}""", DraftCompileErrorCode.ForbiddenPrivilegeRequest);
    }

    // ==================== 10. Missing assets & budget limits ====================

    private static void TestAiDraftCompilerMissingAssetsAndBudgetLimits()
    {
        var catalog = CreateSampleCatalog();

        // Missing assets collected across all tracks for user replacement & retry.
        const string missingJson = """
        {
          "schema": "ftcskill/v2-draft",
          "durationUs": 3000000,
          "tracks": {
            "motion": [{ "clip": "missing:slash_motion" }],
            "vfx": [{ "asset": "missing:slash_vfx", "anchor": "blade.tip", "fallback": "missing:slash_atlas" }],
            "audio": [{ "cue": "missing:slash_sfx" }]
          }
        }
        """;
        var missingRes = AiSkillDraftCompiler.Compile(missingJson, catalog);
        Assert(!missingRes.Success && missingRes.Draft is null, "缺失素材应拒绝编译");
        Assert(missingRes.MissingAssets.Count == 4, $"应列出全部 4 项缺失素材，实际 {missingRes.MissingAssets.Count}");
        Assert(missingRes.MissingAssets.Any(m => m.AssetId == "missing:slash_motion" && m.ExpectedKind == SkillAssetKind.Motion), "应列出缺失动作");
        Assert(missingRes.MissingAssets.Any(m => m.AssetId == "missing:slash_vfx" && m.ExpectedKind == SkillAssetKind.Vfx), "应列出缺失特效");
        Assert(missingRes.MissingAssets.Any(m => m.AssetId == "missing:slash_atlas" && m.ExpectedKind == SkillAssetKind.Vfx), "应列出缺失替代特效");
        Assert(missingRes.MissingAssets.Any(m => m.AssetId == "missing:slash_sfx" && m.ExpectedKind == SkillAssetKind.Audio), "应列出缺失音频");

        // Asset kind mismatch (audio cue used as motion clip).
        var kindRes = AiSkillDraftCompiler.Compile("""{"schema":"ftcskill/v2-draft","durationUs":1000000,"tracks":{"motion":[{"clip":"draft:hit"}]}}""", catalog);
        Assert(!kindRes.Success && kindRes.Issues.Any(i => i.Code == DraftCompileErrorCode.AssetKindMismatch), "素材类型不匹配应拒绝");

        // Budget: max duration.
        var tightBudget = new SkillDraftBudget { MaxDurationUs = 2_000_000, MaxEventCount = 3, MaxPeakParticles = 1000, MaxParticlesPerCue = 800 };
        var durOver = AiSkillDraftCompiler.Compile("""{"schema":"ftcskill/v2-draft","durationUs":3000000}""", catalog, tightBudget);
        Assert(!durOver.Success && durOver.Issues.Any(i => i.Code == DraftCompileErrorCode.BudgetExceeded), "超总时长预算应拒绝");

        // Budget: overlapping VFX peak particles (600 + 600 = 1200 > 1000).
        const string peakOverJson = """
        {
          "schema": "ftcskill/v2-draft",
          "durationUs": 2000000,
          "tracks": {
            "vfx": [
              { "asset": "draft:feather", "anchor": "root", "startUs": 0, "endUs": 1000000, "maxParticles": 600 },
              { "asset": "draft:arc", "anchor": "blade.tip", "startUs": 500000, "endUs": 1500000, "maxParticles": 600 }
            ]
          }
        }
        """;
        var peakOver = AiSkillDraftCompiler.Compile(peakOverJson, catalog, tightBudget);
        Assert(!peakOver.Success && peakOver.Issues.Any(i => i.Code == DraftCompileErrorCode.BudgetExceeded), "并发粒子峰值超预算应拒绝");

        // Budget: per-cue particle limit.
        const string cueOverJson = """
        {
          "schema": "ftcskill/v2-draft",
          "durationUs": 2000000,
          "tracks": {
            "vfx": [{ "asset": "draft:arc", "anchor": "blade.tip", "maxParticles": 900 }]
          }
        }
        """;
        var cueOver = AiSkillDraftCompiler.Compile(cueOverJson, catalog, tightBudget);
        Assert(!cueOver.Success && cueOver.Issues.Any(i => i.Code == DraftCompileErrorCode.BudgetExceeded), "单条粒子数超预算应拒绝");

        // Budget: total compiled event count.
        const string eventOverJson = """
        {
          "schema": "ftcskill/v2-draft",
          "durationUs": 2000000,
          "markers": { "m1": 100000, "m2": 200000, "m3": 300000, "m4": 400000 }
        }
        """;
        var eventOver = AiSkillDraftCompiler.Compile(eventOverJson, catalog, tightBudget);
        Assert(!eventOver.Success && eventOver.Issues.Any(i => i.Code == DraftCompileErrorCode.BudgetExceeded), "事件总数超预算应拒绝");
    }

    // ==================== Helpers & Fakes ====================

    private static string FormatIssues(IReadOnlyList<DraftCompileIssue> issues) =>
        string.Join("; ", issues.Select(i => $"{i.Code}@{i.JsonPath}:{i.Message}"));

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeWindowWatchProbe : IWindowWatchProbe
    {
        private readonly Dictionary<IntPtr, WatchWindowInfo> _windows = new();
        public IntPtr Foreground { get; set; }

        public void SetWindow(WatchWindowInfo info) => _windows[info.Hwnd] = info;
        public void RemoveWindow(IntPtr hwnd) => _windows.Remove(hwnd);

        public IntPtr GetForegroundWindow() => Foreground;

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
        private byte _b, _g, _r;

        public FakeCapturer(IntPtr hwnd, string backendName)
        {
            Hwnd = hwnd;
            BackendName = backendName;
        }

        public IntPtr Hwnd { get; }
        public string BackendName { get; }
        public bool EmitChanged { get; set; } = true;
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
            changed = EmitChanged;
            if (EmitChanged)
            {
                int len = Math.Min(dstBgra.Length, dstW * dstH * 4);
                for (int i = 0; i + 3 < len; i += 4)
                {
                    dstBgra[i] = _b;
                    dstBgra[i + 1] = _g;
                    dstBgra[i + 2] = _r;
                    dstBgra[i + 3] = 255;
                }
            }
            return true;
        }

        public void Dispose() => Disposed = true;
    }
}
