using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using FtcSwitcher.Agents;
using FtcSwitcher.Companion;
using FtcSwitcher.Memory;
using FtcSwitcher.True3D;
using FtcSwitcher.Voice;

namespace FtcSwitcher.Tests;

internal static class AetherControlCenterTests
{
    private const uint GrGdiObjects = 0;
    private const uint GrUserObjects = 1;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    public static int RunCli()
    {
        var cases = new (string Name, Action Test)[]
        {
            ("舞台路由：按本机校准选档、软渲染锁定与仅本机持久化（不进云同步）", TestRouterCalibrationInitializationAndLocalOnlyPersistence),
            ("舞台路由：异常仅重试一次、连续失败单会话熔断停用并自动回落保底", TestRouterCircuitBreakerSingleRetryAndSessionDisableFallback),
            ("舞台路由：反作弊/会议/锁屏瞬时强制 S3 休眠并隐藏全部 TOPMOST 窗口", TestRouterAntiCheatMeetingAndLockImmediateS3AndTopMostHide),
            ("舞台路由：异构 DPI Portal Hop >=1.0s 防抖与拔屏立即回退联动", TestRouterPortalHopCrossMonitorDebounceAndOutputLost),
            ("舞台路由：00 §3.3 状态条与五项必留画质操作闭环", TestRouterFiveQualityUserActionsAndStatusBarAlignment),
            ("控制中心 UI：STA 句柄、明暗换肤、四模式/会议/画质/只读 Hook/三层记忆/规则 Diff 全闭环", TestControlCenterFormEndToEndStaWorkflows),
            ("控制中心 UI：连续 16 轮创建/切页/换肤/释放零 GDI 泄漏与零异常", TestControlCenterFormRepeatedCreateDisposeZeroGdiLeak)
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

        Console.WriteLine($"AETHER_UI_SUMMARY: passed={passed}, failed={failed}");
        if (failed == 0)
        {
            Console.WriteLine("AETHER_CONTROL_CENTER_TESTS_PASS");
            return 0;
        }
        return 1;
    }

    // ==================== 1. Calibration Initialization & Local-Only Persistence ====================

    private static void TestRouterCalibrationInitializationAndLocalOnlyPersistence()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-aether-cal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Home RTX 5070 Ti 16GB -> Quality tier
            var calHome = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120);
            using (var homeRouter = new StageBackendRouter(new StageBackendRouterOptions(
                InitialCalibration: calHome,
                CalibrationFilePath: tempDir,
                PersistLocalCalibration: true,
                InitialCompanionMode: CompanionMode.InteractiveCompanion,
                UtcNow: () => now)))
            {
                Assert(homeRouter.CurrentTier == StageQualityTier.Quality, $"RTX 5070 Ti 应初始化为画质档，实际 {homeRouter.CurrentTier}");
                Assert(homeRouter.IsCalibrationLocalOnly, "校准必须标记为仅本机");
                Assert(Path.GetFileName(homeRouter.CalibrationPath) == LocalDeviceCalibration.DefaultFileName,
                    $"校准文件名应为 {LocalDeviceCalibration.DefaultFileName}，实际 {homeRouter.CalibrationPath}");
                Assert(CloudSyncFilter.DefaultExcludedFileNames.Contains(LocalDeviceCalibration.DefaultFileName),
                    "stage-calibration.json 必须在 CloudSyncFilter 默认排除清单内，绝不进云同步");

                var redetect = homeRouter.TriggerRedetect(calHome);
                Assert(redetect.Succeeded && redetect.CalibrationSavedLocally, "应成功将校准仅保存至本机路径");
                Assert(File.Exists(homeRouter.CalibrationPath), "本机校准文件应已写入本地目录");
            }

            // 2. Office GT 730 4GB 99Hz -> PowerSaver with exact integer divisors (24.75 / 49.5 / 33.0)
            var calOffice = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce GT 730", 0x10DE, 4UL << 30, 99);
            using (var officeRouter = new StageBackendRouter(new StageBackendRouterOptions(
                InitialCalibration: calOffice,
                InitialCompanionMode: CompanionMode.QuietCompanion,
                UtcNow: () => now)))
            {
                Assert(officeRouter.CurrentTier == StageQualityTier.PowerSaver, $"GT 730 应初始化为节能档，实际 {officeRouter.CurrentTier}");
                Assert(Math.Abs(officeRouter.LocalCalibration.TargetIdleFps - 24.75) < 0.01, "99Hz 节能日常应为 24.75 FPS");
                Assert(Math.Abs(officeRouter.LocalCalibration.TargetInteractFps - 49.5) < 0.01, "99Hz 节能互动应为 49.5 FPS");
                Assert(Math.Abs(officeRouter.LocalCalibration.TargetSkillFps - 33.0) < 0.01, "99Hz 节能全屏应为 33.0 FPS");
            }

            // 3. Missing calibration -> conservative PowerSaver start
            using (var unknownRouter = new StageBackendRouter(new StageBackendRouterOptions(
                InitialCompanionMode: CompanionMode.QuietCompanion,
                UtcNow: () => now)))
            {
                Assert(unknownRouter.CurrentTier == StageQualityTier.PowerSaver,
                    $"无校准记录时应保守从节能档起测，实际 {unknownRouter.CurrentTier}");
            }

            // 4. Software rendering -> locked Static tier & Static route
            using (var swRouter = new StageBackendRouter(new StageBackendRouterOptions(
                InitialCalibration: calHome,
                IsSoftwareRendering: true,
                InitialCompanionMode: CompanionMode.InteractiveCompanion,
                BackendFactory: route => new FakeStageBackend(route),
                UtcNow: () => now)))
            {
                Assert(swRouter.CurrentTier == StageQualityTier.Static, "软渲染必须锁定静态档");
                var startRes = swRouter.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 224, 224)).GetAwaiter().GetResult();
                Assert(startRes.Succeeded && startRes.ActiveRoute == StageBackendRoute.Static,
                    $"软渲染必须落入静态路径，实际 {startRes}");
                var prefRes = swRouter.SwitchBackendPreferenceAsync(StageBackendPreference.WebView2).GetAwaiter().GetResult();
                Assert(prefRes.ActiveRoute == StageBackendRoute.Static && prefRes.FellBack,
                    "软渲染下尝试切 WebView2 仍应强制保持静态路径");
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // ==================== 2. Circuit Breaker: Single Retry & Session Disable ====================

    private static void TestRouterCircuitBreakerSingleRetryAndSessionDisableFallback()
    {
        var now = new DateTime(2026, 12, 18, 12, 10, 0, DateTimeKind.Utc);
        var attempts = new Dictionary<StageBackendRoute, int>
        {
            [StageBackendRoute.WebView2] = 0,
            [StageBackendRoute.NativeD3D11] = 0,
            [StageBackendRoute.Rive2D] = 0,
            [StageBackendRoute.PngTuber] = 0,
            [StageBackendRoute.Static] = 0
        };
        var created = new List<FakeStageBackend>();

        // WebView2 fails permanently (startup), NativeD3D11 succeeds, Rive2D fails (missing asset), PngTuber succeeds.
        bool webView2ShouldFail = true;
        bool dx11ShouldFail = false;
        bool riveShouldFail = true;
        bool pngTuberShouldFail = false;

        IStageBackend Factory(StageBackendRoute route)
        {
            attempts[route]++;
            bool fail = route switch
            {
                StageBackendRoute.WebView2 => webView2ShouldFail,
                StageBackendRoute.NativeD3D11 => dx11ShouldFail,
                StageBackendRoute.Rive2D => riveShouldFail,
                StageBackendRoute.PngTuber => pngTuberShouldFail,
                _ => false
            };
            var b = new FakeStageBackend(route, failStart: fail, throwOnStart: route == StageBackendRoute.WebView2 && attempts[route] == 1);
            created.Add(b);
            return b;
        }

        using var router = new StageBackendRouter(new StageBackendRouterOptions(
            InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
            InitialCompanionMode: CompanionMode.InteractiveCompanion,
            InitialPreference: StageBackendPreference.Auto,
            MaxRetriesPerCandidate: 1,
            BackendFactory: Factory,
            UtcNow: () => now));

        // 1. Startup: WebView2 throws on attempt #1, retries ONCE (attempt #2 fails) -> disabled for session -> auto-fallback to NativeD3D11!
        var r1 = router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 320, 420)).GetAwaiter().GetResult();
        Assert(r1.Succeeded && r1.FellBack, $"主候选连败后应成功回退，实际 {r1}");
        Assert(r1.ActiveRoute == StageBackendRoute.NativeD3D11 && r1.ActiveBackendKind == StageBackendKind.LegacyD3D11,
            $"WebView2 熔断后应自动回落 A 组 DX11，实际 {r1.ActiveRoute}");
        Assert(attempts[StageBackendRoute.WebView2] == 2,
            $"WebView2 启动异常应仅重试 1 次（共 2 次尝试），实际 {attempts[StageBackendRoute.WebView2]}");
        Assert(router.IsRouteDisabledForSession(StageBackendRoute.WebView2), "WebView2 连续 2 次失败后必须在本次会话停用");
        Assert(!router.IsRouteDisabledForSession(StageBackendRoute.NativeD3D11), "A 组 DX11 应保持可用");
        Assert(router.GetFallbackHistory().Count == 1 && router.GetFallbackHistory()[0].CircuitTripped,
            "回退历史应记录本次熔断与回退链路");

        // Re-requesting WebView2 in the same session MUST skip it (attempt count stays 2!).
        webView2ShouldFail = false;
        var rSkip = router.SwitchBackendPreferenceAsync(StageBackendPreference.WebView2).GetAwaiter().GetResult();
        Assert(attempts[StageBackendRoute.WebView2] == 2,
            $"本次会话已停用的 WebView2 不得再次被调度，实际尝试数 {attempts[StageBackendRoute.WebView2]}");
        Assert(rSkip.ActiveRoute == StageBackendRoute.NativeD3D11, "跳过已停用 C 组后应继续稳定落在 A 组 DX11");

        // 2. Runtime crash #1 on NativeD3D11 -> retries ONCE and recovers on NativeD3D11
        now = now.AddSeconds(5);
        int dx11Before = attempts[StageBackendRoute.NativeD3D11];
        var rt1 = router.ReportRuntimeFailureAsync("gpu_device_removed", "DXGI_ERROR_DEVICE_REMOVED").GetAwaiter().GetResult();
        Assert(rt1.Succeeded && !rt1.FellBack && rt1.ActiveRoute == StageBackendRoute.NativeD3D11,
            $"首次运行异常应单次重试恢复 A 组，实际 {rt1}");
        Assert(attempts[StageBackendRoute.NativeD3D11] == dx11Before + 1, "首次运行异常应恰好重试 1 次");
        Assert(!router.IsRouteDisabledForSession(StageBackendRoute.NativeD3D11), "单次重试成功后尚未停用 A 组");

        // 3. Consecutive runtime crash #2 (before healthy mark) -> trips breaker for NativeD3D11, skips failed Rive2D, falls back to PngTuber!
        now = now.AddSeconds(2);
        var rt2 = router.ReportRuntimeFailureAsync("gpu_device_removed", "second consecutive crash").GetAwaiter().GetResult();
        Assert(rt2.Succeeded && rt2.FellBack, $"连续第 2 次异常应触发自动回落，实际 {rt2}");
        Assert(router.IsRouteDisabledForSession(StageBackendRoute.NativeD3D11), "A 组连续失败应本会话停用");
        Assert(router.IsRouteDisabledForSession(StageBackendRoute.Rive2D), "无资产失败的 Rive2D 连败 2 次后应本会话停用");
        Assert(rt2.ActiveRoute == StageBackendRoute.PngTuber, $"应沿轻量 2D 链自动回落至 PNGTuber，实际 {rt2.ActiveRoute}");

        // 4. PngTuber consecutive runtime crashes -> ultimate fallback to Static!
        pngTuberShouldFail = true;
        now = now.AddSeconds(2);
        var rt3 = router.ReportRuntimeFailureAsync("2d_runtime_fault", "pngtuber fault").GetAwaiter().GetResult();
        Assert(rt3.Succeeded && rt3.ActiveRoute == StageBackendRoute.Static,
            $"轻量 2D 连败后必须自动落入静态兜底，实际 {rt3}");
        Assert(router.IsRouteDisabledForSession(StageBackendRoute.PngTuber), "PngTuber 连续失败应本会话停用");
        Assert(!router.IsRouteDisabledForSession(StageBackendRoute.Static), "静态兜底路径永不被停用");
    }

    // ==================== 3. Anti-Cheat / Meeting / Lock Immediate S3 & TOPMOST Hide ====================

    private static void TestRouterAntiCheatMeetingAndLockImmediateS3AndTopMostHide()
    {
        var now = new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc);
        int topMostHiddenCallbacks = 0;
        var stopCaptureReasons = new List<string>();
        FakeStageBackend? liveBackend = null;

        using var router = new StageBackendRouter(new StageBackendRouterOptions(
            InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
            InitialCompanionMode: CompanionMode.InteractiveCompanion,
            InitialRemoteControlEnabled: true,
            BackendFactory: route =>
            {
                var fb = new FakeStageBackend(route);
                if (route == StageBackendRoute.WebView2)
                    liveBackend = fb;
                return fb;
            },
            OnHideAllTopMostWindows: () => topMostHiddenCallbacks++,
            OnStopCaptureRequested: r => stopCaptureReasons.Add(r),
            UtcNow: () => now));

        var started = router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 300, 400)).GetAwaiter().GetResult();
        Assert(started.Succeeded && started.ActiveRoute == StageBackendRoute.WebView2 && liveBackend is { IsReady: true },
            "前置：WebView2 应成功启动并就绪");
        Assert(!router.IsTopMostHidden && router.RunState == StageRunState.S0Active, "启动后应为 S0 活跃且可见");

        // 1. Anti-cheat detection (Riot Vanguard vgc.exe) -> immediate S3 + hide TOPMOST
        var ac = router.EvaluateAntiCheat(["explorer.exe", "vgc.exe", "devenv.exe"]);
        Assert(ac.IsDetected && ac.ForcedRunState == StageRunState.S3Hibernated && ac.ShouldHideAllTopMostWindows,
            "命中 Vanguard 必须触发反作弊保护");
        Assert(router.RunState == StageRunState.S3Hibernated, $"命中反作弊必须立即进入 S3Hibernated，实际 {router.RunState}");
        Assert(liveBackend!.RunState == StageRunState.S3Hibernated && !liveBackend.IsReady && !liveBackend.IsTopMost && liveBackend.HideImmediateCount >= 1,
            "活跃 IStageBackend 必须立即收到 RequestHideImmediate 与 S3Hibernated（释放/终止进程树）");
        Assert(router.IsTopMostHidden && topMostHiddenCallbacks >= 1 && stopCaptureReasons.Count >= 1,
            "必须立即隐藏所有 TOPMOST 窗口并停止采集");

        var proAc = router.EvaluateProactiveBehavior(new ProactiveDecisionInput(TaskStatus: CompanionTaskStatus.AwaitingApproval));
        Assert(proAc.SelectedAction == CompanionBehaviorAction.SuppressHidden && proAc.ShouldHideVisual,
            "反作弊期间主动行为引擎必须在 Stage 1 抑制为隐藏");

        // Clear anti-cheat and re-activate
        router.EvaluateAntiCheat(["explorer.exe", "devenv.exe"]);
        var resumed = router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 300, 400)).GetAwaiter().GetResult();
        Assert(resumed.Succeeded && router.RunState == StageRunState.S0Active, "反作弊退出后应能恢复舞台");

        // 2. Meeting mode -> immediate S3, independent remote control untouched, zero backlog replay on exit
        int hideBeforeMeeting = topMostHiddenCallbacks;
        var meetSnap = router.EnterMeetingMode("客户屏幕共享");
        Assert(meetSnap.IsActive && meetSnap.RemoteControlEnabled && meetSnap.RemoteControlControlledSeparately,
            "开启会议模式不得关闭独立远控总开关");
        Assert(router.RunState == StageRunState.S3Hibernated && liveBackend!.RunState == StageRunState.S3Hibernated,
            "开启会议模式必须瞬时强制 S3Hibernated");
        Assert(topMostHiddenCallbacks == hideBeforeMeeting + 1, "开启会议模式应准确触发一次全局 TOPMOST 隐藏");

        router.MeetingController.SubmitEvent(new CompanionTaskEvent("codex", "ws-demo", "s1", "t1", 1,
            CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, now));
        var exitSummary = router.ExitMeetingMode();
        Assert(exitSummary.WasActive && exitSummary.SuppressedEventCount == 1 && exitSummary.ReplayedBacklogCount == 0,
            "退出会议模式不得连播积压事件");
        Assert(router.MeetingController.RemoteControlEnabled, "退出会议后远控开关保持原状态");

        // 3. Session lock -> immediate S3 + TOPMOST hide
        router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 300, 400)).GetAwaiter().GetResult();
        var lockDecision = router.SetSessionLocked(true);
        Assert(lockDecision.CurrentState == StageRunState.S3Hibernated && router.RunState == StageRunState.S3Hibernated,
            "锁屏必须瞬时强制 S3Hibernated");
        Assert(liveBackend!.RunState == StageRunState.S3Hibernated && router.IsTopMostHidden,
            "锁屏后活跃后端必须处于 S3 且隐藏 TOPMOST");

        // 4. PureTool mode -> disposes active stage and refuses launching 3D
        router.SetSessionLocked(false);
        router.SetCompanionMode(CompanionMode.PureTool);
        var pureStart = router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 300, 400)).GetAwaiter().GetResult();
        Assert(pureStart.RunState == StageRunState.S3Hibernated && router.ActiveBackend is null,
            "纯工具模式下不得启动任何 3D 舞台后端");
    }

    // ==================== 4. Portal Hop Cross-Monitor >= 1.0s Debounce ====================

    private static void TestRouterPortalHopCrossMonitorDebounceAndOutputLost()
    {
        var now = new DateTime(2026, 12, 18, 14, 0, 0, DateTimeKind.Utc);
        FakeStageBackend? activeBackend = null;

        using var router = new StageBackendRouter(new StageBackendRouterOptions(
            InitialCalibration: LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120),
            InitialCompanionMode: CompanionMode.InteractiveCompanion,
            BackendFactory: route =>
            {
                var fb = new FakeStageBackend(route);
                if (route == StageBackendRoute.WebView2) activeBackend = fb;
                return fb;
            },
            UtcNow: () => now));

        var started = router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 200, 240)).GetAwaiter().GetResult();
        Assert(started.Succeeded && activeBackend is not null, "舞台应已启动");

        var monA = new SpatialMonitorInfo("MON-A", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), Dpi: 96, IsPrimary: true);
        var monB = new SpatialMonitorInfo("MON-B", new Rectangle(1920, 0, 2560, 1440), new Rectangle(1920, 0, 2560, 1400), Dpi: 144, IsPrimary: false);
        var winOnA = new SpatialWindowInfo("win-code", new Rectangle(300, 240, 1000, 640), ZIndex: 10, IsActive: true);
        var winOnB = new SpatialWindowInfo("win-code", new Rectangle(2200, 260, 1200, 720), ZIndex: 10, IsActive: true);

        // Initial bind on MON-A (96 DPI)
        var p0 = router.UpdateSpatialLayout(new DesktopSpatialSnapshot([monA, monB], [winOnA], new Point(50, 50), "win-code", ObservedUtc: now));
        Assert(p0.ActiveMonitorId == "MON-A" && p0.ActiveDpi == 96 && p0.IsStrictlyWithinSingleMonitor,
            $"初始应落在 MON-A (96 DPI)，实际 {p0.ActiveMonitorId}/{p0.ActiveDpi}");

        // Move window to MON-B (144 DPI): t = +0.0s -> Pending
        now = now.AddMilliseconds(200);
        var pPending1 = router.UpdateSpatialLayout(new DesktopSpatialSnapshot([monA, monB], [winOnB], new Point(50, 50), "win-code", ObservedUtc: now));
        Assert(pPending1.PortalHop.Kind == PortalHopKind.Pending && pPending1.ActiveMonitorId == "MON-A",
            $"刚跨屏不应立即跳屏，应为 Pending，实际 {pPending1.PortalHop.Kind}");

        // t = +0.6s (< 1.0s) -> STILL Pending, zero commit, bounds strictly inside MON-A
        now = now.AddMilliseconds(600);
        var pPending2 = router.UpdateSpatialLayout(new DesktopSpatialSnapshot([monA, monB], [winOnB], new Point(50, 50), "win-code", ObservedUtc: now));
        Assert(pPending2.PortalHop.Kind == PortalHopKind.Pending && pPending2.ActiveMonitorId == "MON-A" && router.PortalHopCommitCount == 0,
            $"稳定不足 1.0s 时必须防抖停留在原屏，实际 dwell={pPending2.PortalHop.DwellDurationSec:F2}s, commits={router.PortalHopCommitCount}");
        Assert(monA.Bounds.Contains(pPending2.ViewportBounds), "防抖期间视口必须严格位于单屏内，严禁跨屏拼接");

        // t = +1.05s (>= 1.0s) -> CommitHop atomically to MON-B (144 DPI)
        now = now.AddMilliseconds(450);
        int hidesBeforeCommit = activeBackend!.HideImmediateCount;
        var pCommit = router.UpdateSpatialLayout(new DesktopSpatialSnapshot([monA, monB], [winOnB], new Point(50, 50), "win-code", ObservedUtc: now));
        Assert(pCommit.PortalHop.Kind == PortalHopKind.CommitHop && pCommit.PortalHop.DpiChanged,
            $"稳定 >=1.0s 后应提交异构 DPI Portal Hop，实际 {pCommit.PortalHop}");
        Assert(pCommit.ActiveMonitorId == "MON-B" && pCommit.ActiveDpi == 144 && router.PortalHopCommitCount == 1,
            $"提交后应切至 MON-B (144 DPI) 且计数为 1，实际 {pCommit.ActiveMonitorId}/{pCommit.ActiveDpi}");
        Assert(monB.Bounds.Contains(pCommit.ViewportBounds) && monB.Bounds.Contains(activeBackend.LastBounds),
            "跳屏后后端视口必须严格落入目标单屏内");
        Assert(activeBackend.HideImmediateCount > hidesBeforeCommit, "跳屏提交时必须先立即停用/隐藏旧输出");

        // Unplug MON-B -> immediate OutputLostFallback back to MON-A with 0s wait
        now = now.AddMilliseconds(100);
        var pLost = router.UpdateSpatialLayout(new DesktopSpatialSnapshot([monA, monB], [winOnA], new Point(50, 50), "win-code", OutputLostMonitorId: "MON-B", ObservedUtc: now));
        Assert(pLost.PortalHop.Kind == PortalHopKind.OutputLostFallback && pLost.ActiveMonitorId == "MON-A" && router.PortalHopOutputLostCount == 1,
            $"拔屏/输出丢失应 0 秒立即回退安全显示器 MON-A，实际 {pLost.PortalHop}");
    }

    // ==================== 5. Five Quality User Actions & 00 §3.3 Alignment ====================

    private static void TestRouterFiveQualityUserActionsAndStatusBarAlignment()
    {
        var now = new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);
        var balancedCal = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 4060", 0x10DE, 8UL << 30, 120);
        Assert(balancedCal.InitialTier == StageQualityTier.Balanced, "8GB 显卡应推荐均衡档起测");

        using var router = new StageBackendRouter(new StageBackendRouterOptions(
            InitialCalibration: balancedCal,
            InitialCompanionMode: CompanionMode.InteractiveCompanion,
            BackendFactory: route => new FakeStageBackend(route),
            UtcNow: () => now));

        router.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();

        // Trigger VRAM 90% pressure downgrade: Balanced -> PowerSaver
        router.EvaluateTelemetrySample(new StageGovernorSample(
            Bucket: StageWorkloadBucket.Daily,
            TargetFps: 30,
            CpuFrameMsP95: 8,
            GpuFrameMsP95: 10,
            VramCurrentUsageBytes: 90,
            VramBudgetBytes: 100,
            IsVramAttributed: true,
            SampleObservedUtc: now,
            WindowDuration: TimeSpan.FromSeconds(2)));

        var vm = router.GetSettingsViewModel();
        Assert(vm.PrimarySummary == "自动 · 节能 / 上次因显存压力调低一档",
            $"主状态条应严格符合 00 §3.3，实际：{vm.PrimarySummary}");
        Assert(vm.FullSummary == "自动 · 节能 / 上次因显存压力调低一档 / 下次在空闲时复测",
            $"完整状态条应含空闲复测提示，实际：{vm.FullSummary}");
        Assert(vm.Actions.Count == 5, "必须暴露 5 项必留画质操作");

        // 1. 静态优先
        router.ApplyStaticFirst();
        var vmStatic = router.GetSettingsViewModel();
        Assert(vmStatic.IsStaticFirst && vmStatic.CurrentTier == StageQualityTier.Static && router.ActiveRoute == StageBackendRoute.Static,
            "点击静态优先后应切换至静态档与静态后端");

        // 2. 自动
        router.ApplyAutoQuality();
        var vmAuto = router.GetSettingsViewModel();
        Assert(vmAuto.IsAutoMode && vmAuto.UserMaxTier is null && vmAuto.CurrentTier == StageQualityTier.Balanced,
            $"切回自动后应清除上限并恢复本机校准档，实际 tier={vmAuto.CurrentTier}, cap={vmAuto.UserMaxTier}");
        Assert(router.ActiveRoute == StageBackendRoute.WebView2, "切回自动后应恢复主候选后端");

        // 3. 画质上限
        router.ApplyUserMaxTier(StageQualityTier.PowerSaver);
        Assert(router.CurrentTier == StageQualityTier.PowerSaver && router.UserMaxTier == StageQualityTier.PowerSaver,
            "设置画质上限为节能应立即生效");

        // 4. 重新检测
        var rtx5070 = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 144);
        router.ApplyUserMaxTier(null);
        var redetect = router.TriggerRedetect(rtx5070);
        Assert(redetect.Succeeded && redetect.CurrentTier == StageQualityTier.Quality,
            $"重新检测高配设备后应更新至画质档，实际 {redetect.CurrentTier}");

        // 5. 暂停伴侣 / 恢复伴侣
        var pauseDec = router.PauseCompanion();
        Assert(pauseDec.CurrentState == StageRunState.S3Hibernated && router.IsUserPaused && router.GetSettingsViewModel().IsPaused,
            "暂停伴侣应立即进入 S3 休眠");
        var resumeDec = router.ResumeCompanion();
        Assert(resumeDec.CurrentState == StageRunState.S0Active && !router.IsUserPaused,
            "恢复伴侣应回到 S0 活跃");
    }

    // ==================== 6. AetherControlCenterForm Full STA Workflow ====================

    private static void TestControlCenterFormEndToEndStaWorkflows()
    {
        var now = new DateTime(2026, 12, 18, 16, 0, 0, DateTimeKind.Utc);
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-aether-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string ruleFilePath = Path.Combine(tempDir, "AGENTS.md");
            File.WriteAllText(ruleFilePath, "# Workspace Rules\n- Keep builds clean.\n", new UTF8Encoding(false));

            var cal = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120);
            using var router = new StageBackendRouter(new StageBackendRouterOptions(
                InitialCalibration: cal,
                InitialCompanionMode: CompanionMode.PureTool,
                InitialRemoteControlEnabled: true,
                BackendFactory: route => new FakeStageBackend(route),
                UtcNow: () => now));

            var memoryStore = new MemoryTierGovernanceStore(
                storageDirectory: Path.Combine(tempDir, "memory"),
                initialPolicy: new MemoryGovernancePolicy(
                    GlobalEnabled: true,
                    SessionEphemeralEnabled: true,
                    WorkspaceEventEnabled: true,
                    LongTermPreferenceEnabled: true));
            Assert(memoryStore.Add(MemoryTier.SessionEphemeral, "临时调试上下文", "当前会话断点", id: "mem-sess-1").Success, "应写入临时层");
            Assert(memoryStore.Add(MemoryTier.WorkspaceEvent, "构建记录", "Release 编译通过", id: "mem-ws-1", workspaceAlias: "ftc-switcher").Success, "应写入工作区层");
            Assert(memoryStore.Add(MemoryTier.LongTermPreference, "语言偏好", "始终使用简体中文回复", id: "mem-pref-1").Success, "应写入长期偏好层");

            var smtc = new SmtcMediaMonitor((_, _) => new SmtcMediaSnapshot(
                SourceAppId: "Spotify.exe",
                Title: "Dawn Overture",
                Artist: "AETHER Studio",
                AlbumTitle: "OST",
                PlaybackStatus: SmtcPlaybackStatus.Playing,
                Position: TimeSpan.FromSeconds(42),
                Duration: TimeSpan.FromMinutes(3),
                ObservedUtc: now));

            var services = new AetherControlCenterServices
            {
                StageRouter = router,
                MemoryStore = memoryStore,
                WorkRuleGuard = new WorkRuleGuard(),
                SmtcMonitor = smtc,
                InitialRemoteControlEnabled = true,
                AnimateEntrance = false
            };

            using var form = new AetherControlCenterForm(SwitcherPalette.Dark, UiCornerStyle.CuteRound, services);
            IntPtr hwnd = form.Handle;
            EnsureAllHandlesCreated(form);
            Assert(hwnd != IntPtr.Zero && form.IsHandleCreated, "AetherControlCenterForm 应成功创建 Win32 句柄");

            // Default mode for new user is PureTool
            Assert(form.CurrentCompanionMode == CompanionMode.PureTool, "新用户控制中心默认应为纯工具模式");
            Assert(!form.OtlpReceiver.IsRunning, "本地 OTLP 接收器必须默认关闭");
            Assert(!form.WindowWatchGuard.IsEnabled, "单窗陪看守卫必须默认关闭");
            Assert(!form.VoiceController.GetSnapshot().IsEnabled, "语音会话必须默认关闭");
            Assert(form.VoiceController.Mode == VoiceInputMode.PushToTalk, "语音默认必须为按住说话 PTT 首选");
            Assert(form.VoiceSecurityNoticeText.Contains("说话本身不能授权高危操作", StringComparison.Ordinal),
                "界面必须明示“说话本身不能授权高危操作”安全红线");
            Assert(form.WorkRuleNoAutoWritebackNoticeText.Contains("禁止自动双向写回", StringComparison.Ordinal),
                "界面必须明示禁止对 AGENTS.md/GEMINI.md 自动双向写回");

            // Switch all 4 tabs and verify handle creation
            for (int t = 0; t < 4; t++)
            {
                form.SelectTab(t);
                Assert(form.ActiveTabIndex == t, $"应切换至 Tab {t}");
            }

            // Light / Dark theme switching
            Assert(form.IsDarkTheme && form.BackColor == SwitcherPalette.Dark.Surface, "初始应为深色主题");
            form.ApplyStyleUpdate(SwitcherPalette.Light, UiCornerStyle.Crisp, 100);
            Assert(!form.IsDarkTheme && form.BackColor == SwitcherPalette.Light.Surface, "切换浅色主题后 Surface 应更新");
            form.ApplyStyleUpdate(SwitcherPalette.Dark, UiCornerStyle.CuteRound, 100);
            Assert(form.IsDarkTheme && form.BackColor == SwitcherPalette.Dark.Surface, "切回深色主题后 Surface 应恢复");

            // Switch through all 4 companion modes & verify live capability matrix matches CompanionModePolicy
            foreach (var mode in new[] { CompanionMode.PureTool, CompanionMode.QuietCompanion, CompanionMode.InteractiveCompanion, CompanionMode.Creator })
            {
                form.SelectCompanionMode(mode);
                Assert(form.CurrentCompanionMode == mode, $"应切换至模式 {mode}");
                var expected = CompanionModePolicy.BuildCapabilityMatrix(mode, CompanionExplicitConsents.None, form.IsMeetingModeActive);
                var actual = form.CurrentCapabilityMatrix;
                Assert(actual.Count == expected.Count, "能力矩阵数量必须一致");
                foreach (var kv in expected)
                    Assert(actual[kv.Key].IsAllowed == kv.Value.IsAllowed, $"模式 {mode} 能力 {kv.Key} 决策不一致");
            }

            // Activate stage in InteractiveCompanion and test Meeting Mode toggle
            form.SelectCompanionMode(CompanionMode.InteractiveCompanion);
            router.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 420)).GetAwaiter().GetResult();
            var meetOn = form.ToggleMeetingMode(true);
            Assert(meetOn.IsActive && form.IsMeetingModeActive, "应成功开启会议模式");
            Assert(router.RunState == StageRunState.S3Hibernated, "控制中心开启会议模式必须瞬间驱动路由器进入 S3");
            Assert(meetOn.RemoteControlEnabled && meetOn.RemoteControlControlledSeparately,
                "会议模式必须保留远控独立总开关状态");
            Assert(form.WindowWatchGuard.IsMeetingMode && form.VoiceController.GetSnapshot().IsMeetingMode,
                "会议模式必须联动暂停单窗陪看与语音");

            router.MeetingController.SubmitEvent(new CompanionTaskEvent("codex", "ws-ui", "s-ui", "t1", 1,
                CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, now));
            var meetOff = form.ToggleMeetingMode(false);
            Assert(!meetOff.IsActive && !form.IsMeetingModeActive, "应成功退出会议模式");

            // Operate all 5 stage quality actions via form methods
            form.SelectTab(1);
            var st1 = form.ClickStaticFirst();
            Assert(st1.CurrentTier == StageQualityTier.Static && form.StageStatusSummaryText.Contains("静态优先", StringComparison.Ordinal),
                $"点击静态优先后状态条应更新，实际：{form.StageStatusSummaryText}");

            var st2 = form.ClickAutoQuality();
            Assert(form.CurrentStageSettingsViewModel.IsAutoMode && st2.CurrentTier == StageQualityTier.Quality,
                $"点击自动后应恢复画质档，实际：{st2.CurrentTier}");

            form.SetUserMaxTier(StageQualityTier.Balanced);
            Assert(form.CurrentStageSettingsViewModel.UserMaxTier == StageQualityTier.Balanced
                && form.CurrentStageSettingsViewModel.CurrentTier == StageQualityTier.Balanced,
                "画质上限调整为均衡应即时生效");

            form.SetUserMaxTier(null);
            var redet = form.ClickRedetect(LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce GT 730", 0x10DE, 4UL << 30, 99));
            Assert(redet.Succeeded && redet.CurrentTier == StageQualityTier.PowerSaver,
                "重新检测 GT 730 应更新至节能档");

            var paused = form.ClickPauseOrResumeCompanion();
            Assert(paused.CurrentState == StageRunState.S3Hibernated && router.IsUserPaused, "点击暂停伴侣应进入 S3");
            var resumed = form.ClickPauseOrResumeCompanion();
            Assert(resumed.CurrentState == StageRunState.S0Active && !router.IsUserPaused, "再次点击应恢复伴侣");

            // Generate read-only Hook snippets for Codex, Claude, Antigravity
            form.SelectTab(2);
            foreach (var kind in new[] { SupportedAgentKind.Codex, SupportedAgentKind.Claude, SupportedAgentKind.Antigravity })
            {
                var snip = form.GenerateHookSnippetFor(kind, 43188);
                Assert(!snip.ModifiesUserFiles, $"{kind} 片段必须严格只读（ModifiesUserFiles=false）");
                Assert(snip.Snippet.Contains("127.0.0.1:43188", StringComparison.Ordinal), $"{kind} 片段必须仅绑定 127.0.0.1:43188");
                Assert(form.CurrentHookSnippetText.Contains("127.0.0.1:43188", StringComparison.Ordinal), "UI 预览框应展示最新片段");
            }

            // Three-tier memory inspection, redacted export, and single-entry irreversible tombstone deletion
            form.SelectTab(3);
            string exported = form.ExportRedactedMemoryJson(syncableOnly: true);
            Assert(exported.Contains("mem-ws-1", StringComparison.Ordinal) && exported.Contains("mem-pref-1", StringComparison.Ordinal),
                "脱敏导出应包含工作区事件与长期偏好");
            Assert(!exported.Contains("mem-sess-1", StringComparison.Ordinal),
                "可同步脱敏导出绝不能包含会话临时层条目");

            var delRes = form.DeleteMemoryEntry("mem-ws-1");
            Assert(delRes.Success && delRes.Value is { Irreversible: true }, "单条删除必须生成不可逆墓碑");
            Assert(memoryStore.Get("mem-ws-1") is null, "删除后条目应立即消失");
            var resurrect = memoryStore.Add(MemoryTier.WorkspaceEvent, "复活测试", "不应成功", id: "mem-ws-1");
            Assert(!resurrect.Success && resurrect.Error == MemoryGovernanceError.BlockedTombstoned,
                "墓碑删除后的条目必须禁止复活");

            // WorkRuleGuard read-only Diff preview & explicit confirmation token flow
            string originalDisk = File.ReadAllText(ruleFilePath);
            var proposal = form.CreateWorkRuleDiffPreview(
                ruleFilePath,
                "# Workspace Rules\n- Keep builds clean.\n- Use Simplified Chinese.\n",
                "新增语言约定");
            Assert(proposal.HasChanges && proposal.UnifiedDiff.Contains("+ - Use Simplified Chinese.", StringComparison.Ordinal)
                || proposal.UnifiedDiff.Contains("+- Use Simplified Chinese.", StringComparison.Ordinal),
                $"应生成标准 Unified Diff，实际：\n{proposal.UnifiedDiff}");
            Assert(File.ReadAllText(ruleFilePath) == originalDisk, "生成只读 Diff 预览绝不能修改磁盘文件");
            Assert(form.CurrentWorkRuleDiffText.Contains("AGENTS.md", StringComparison.Ordinal), "UI 应展示 Diff 预览");

            // Reject apply without explicit confirmation or with wrong token
            var badApply1 = form.ApplyPendingWorkRuleProposal(proposal.ComputeConfirmationToken(), userExplicitlyConfirmed: false);
            Assert(!badApply1.Success && badApply1.Error == WorkRuleApplyError.ConfirmationRequired, "未显式确认必须拒绝写入");
            var badApply2 = form.ApplyPendingWorkRuleProposal("confirm-v1:wrongtoken", userExplicitlyConfirmed: true);
            Assert(!badApply2.Success && badApply2.Error == WorkRuleApplyError.InvalidConfirmationToken, "错误令牌必须拒绝写入");
            Assert(File.ReadAllText(ruleFilePath) == originalDisk, "拒绝写入后原文件必须分毫不差");

            // Apply with valid hash-bound confirmation token + explicit confirmation
            var goodApply = form.ApplyPendingWorkRuleProposal(form.CurrentConfirmationTokenHint, userExplicitlyConfirmed: true);
            Assert(goodApply.Success, $"有效确认令牌应成功写入：{goodApply.Message}");
            Assert(File.ReadAllText(ruleFilePath).Contains("Use Simplified Chinese.", StringComparison.Ordinal), "确认后文件应已更新");

            // Verify automatic bidirectional writeback stays strictly forbidden
            var autoBlocked = form.WorkRuleGuard.TryAutomaticBidirectionalWriteback(ruleFilePath, "auto");
            Assert(!autoBlocked.Success && autoBlocked.Error == WorkRuleApplyError.AutomaticWritebackForbidden,
                "自动双向写回必须永久拒绝");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // ==================== 7. Repeated Create/Dispose Zero GDI Handle Leak ====================

    private static void TestControlCenterFormRepeatedCreateDisposeZeroGdiLeak()
    {
        IntPtr procHandle = Process.GetCurrentProcess().Handle;

        // Warm up singleton caches (UiPaintCache fonts/brushes/pens, TrayIconFactory icon)
        RunOneUiCycle();
        ForceGc();

        uint gdiBefore = GetGuiResources(procHandle, GrGdiObjects);
        uint userBefore = GetGuiResources(procHandle, GrUserObjects);

        const int cycles = 16;
        for (int i = 0; i < cycles; i++)
        {
            RunOneUiCycle();
        }

        ForceGc();

        uint gdiAfter = GetGuiResources(procHandle, GrGdiObjects);
        uint userAfter = GetGuiResources(procHandle, GrUserObjects);

        long gdiDelta = (long)gdiAfter - gdiBefore;
        long userDelta = (long)userAfter - userBefore;

        Assert(gdiDelta <= 4, $"连续 {cycles} 轮创建/换肤/释放发生 GDI 句柄泄漏：before={gdiBefore}, after={gdiAfter}, delta={gdiDelta}");
        Assert(userDelta <= 4, $"连续 {cycles} 轮创建/换肤/释放发生 USER 句柄泄漏：before={userBefore}, after={userAfter}, delta={userDelta}");
    }

    private static void RunOneUiCycle()
    {
        using var form = new AetherControlCenterForm(
            SwitcherPalette.Dark,
            UiCornerStyle.CuteRound,
            new AetherControlCenterServices { AnimateEntrance = false });
        _ = form.Handle;
        EnsureAllHandlesCreated(form);
        for (int t = 0; t < 4; t++)
            form.SelectTab(t);
        form.SelectCompanionMode(CompanionMode.InteractiveCompanion);
        form.ToggleMeetingMode(true);
        form.ToggleMeetingMode(false);
        form.ApplyStyleUpdate(SwitcherPalette.Light, UiCornerStyle.Crisp, 100);
        using (var bmpLight = new Bitmap(Math.Max(1, form.Width), Math.Max(1, form.Height)))
            form.DrawToBitmap(bmpLight, new Rectangle(0, 0, bmpLight.Width, bmpLight.Height));
        form.ApplyStyleUpdate(SwitcherPalette.Dark, UiCornerStyle.CuteRound, 100);
        using (var bmpDark = new Bitmap(Math.Max(1, form.Width), Math.Max(1, form.Height)))
            form.DrawToBitmap(bmpDark, new Rectangle(0, 0, bmpDark.Width, bmpDark.Height));
        form.GenerateHookSnippetFor(SupportedAgentKind.Claude);
        form.Dispose();
    }

    private static void EnsureAllHandlesCreated(Control root)
    {
        _ = root.Handle;
        foreach (Control child in root.Controls)
            EnsureAllHandlesCreated(child);
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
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

    // ==================== Deterministic Offline Stub Backend ====================

    private sealed class FakeStageBackend : IStageBackend
    {
        private readonly StageBackendRoute _route;
        private readonly bool _failStart;
        private readonly bool _throwOnStart;
        private bool _isReady;
        private bool _isVisible;
        private bool _isTopMost;
        private StageRunState _runState = StageRunState.S0Active;
        private Rectangle _lastBounds;
        private int _hideImmediateCount;
        private bool _disposed;

        public FakeStageBackend(StageBackendRoute route, bool failStart = false, bool throwOnStart = false)
        {
            _route = route;
            _failStart = failStart;
            _throwOnStart = throwOnStart;
            Capabilities = new StageCapabilities(
                Kind: StageBackendRouter.ToStageBackendKind(route),
                Version: StageProtocolVersion.Current,
                SupportsVrm10: route == StageBackendRoute.WebView2,
                SupportsDepthVfx: route == StageBackendRoute.WebView2,
                SupportsLive2DSlot: false,
                SupportsPngTuber: route == StageBackendRoute.PngTuber,
                SupportsRive: route == StageBackendRoute.Rive2D,
                SupportsCompositionHosting: route == StageBackendRoute.WebView2,
                SupportsSteppedAnimation: route is StageBackendRoute.WebView2 or StageBackendRoute.NativeD3D11);
        }

        public StageCapabilities Capabilities { get; }
        public bool IsReady => !_disposed && _isReady;
        public StageRunState RunState => _runState;
        public Rectangle LastBounds => _lastBounds;
        public bool IsVisible => _isVisible;
        public bool IsTopMost => _isTopMost;
        public int HideImmediateCount => _hideImmediateCount;

        public Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
        {
            if (_throwOnStart)
                throw new InvalidOperationException($"simulated startup crash on {_route}");
            if (_failStart || _disposed)
                return Task.FromResult(false);

            _lastBounds = initialBounds;
            _isReady = true;
            _isVisible = true;
            _isTopMost = true;
            _runState = StageRunState.S0Active;
            return Task.FromResult(true);
        }

        public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost)
        {
            _lastBounds = bounds;
            _isVisible = visible && _runState != StageRunState.S3Hibernated;
            _isTopMost = topMost && _isVisible;
        }

        public void PushState(in Gpu3DStatePacket state)
        {
            _ = state;
        }

        public void RequestHideImmediate()
        {
            _isVisible = false;
            _isTopMost = false;
            _hideImmediateCount++;
        }

        public void SetRunState(StageRunState state)
        {
            _runState = state;
            if (state == StageRunState.S3Hibernated)
            {
                _isReady = false;
                _isVisible = false;
                _isTopMost = false;
            }
            else if (state == StageRunState.S2Frozen)
            {
                _isVisible = false;
                _isTopMost = false;
            }
            else if (state is StageRunState.S0Active or StageRunState.S1Idle && !_disposed)
            {
                _isReady = true;
                _isVisible = true;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _isReady = false;
            _isVisible = false;
            _isTopMost = false;
        }
    }
}
