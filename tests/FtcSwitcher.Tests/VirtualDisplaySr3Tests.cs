using System.Drawing;
using FtcSwitcher.Remote;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class VirtualDisplaySr3Tests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("VIRTUAL_DISPLAY_SR3_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"VIRTUAL_DISPLAY_SR3_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        TestProfilePlanningOrientationEvenAlignmentAndRefreshCap();
        TestTopologyLayoutZeroOverlapAndTargetWindowRect();
        TestWindowMigrationLedgerPersistenceAndPrimaryFallback();
        TestCovertPrivacyScreenForbiddenAllCombinations();
        TestVisibleNonDismissibleBannerAndOneClickEmergencyRestore();
        TestIddDriverProbeAndGracefulDegradationWhenNotInstalled();
        TestAllTeardownPathsRestorePhysicalWindowsAndDestroyVirtual();
        TestAuthorizationScopeEnforcementWithRegistry();
        TestStaticSourceHygieneNoElevationOrDriverInstall();
    }

    private static void TestProfilePlanningOrientationEvenAlignmentAndRefreshCap()
    {
        // Standard 1:1 portrait phone
        var p1 = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420, VirtualDisplayOrientation.Portrait, 60));
        Assert(p1.Success && p1.Profile is not null, p1.Message);
        var prof1 = p1.Profile!.Value;
        Assert(prof1.Width == 1080 && prof1.Height == 2400, $"期望 1080x2400，实际 {prof1.Width}x{prof1.Height}");
        Assert(prof1.Dpi == 420 && prof1.PixelExactOneToOne, "应保持 1:1 点对点与原始 DPI");
        Assert(prof1.ScalePercent == 450, $"420 DPI 应映射到 450% 缩放，实际 {prof1.ScalePercent}%");
        Assert(prof1.RefreshHz == 60 && !prof1.RefreshRateClamped, "60Hz 不应被限幅");
        Assert(!prof1.WidthAlignedToEven && !prof1.HeightAlignedToEven, "偶数分辨率不应标记对齐");

        // Portrait orientation normalizes swapped landscape dimensions
        var p2 = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(2400, 1080, 440, VirtualDisplayOrientation.Portrait, 90));
        Assert(p2.Success && p2.Profile is { Width: 1080, Height: 2400, Orientation: VirtualDisplayOrientation.Portrait },
            "竖屏模式应将宽高归一化为短边宽、长边高");

        // Landscape orientation
        var p3 = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 384, VirtualDisplayOrientation.Landscape, 120));
        Assert(p3.Success && p3.Profile is { Width: 2400, Height: 1080, Orientation: VirtualDisplayOrientation.Landscape, ScalePercent: 400 },
            "横屏模式应将宽高归一化为长边宽、短边高");

        // Odd physical dimensions (e.g. 1179x2556 and 1081x2401) align down to even
        var oddW = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1179, 2556, 460, VirtualDisplayOrientation.Portrait, 120));
        Assert(oddW.Success && oddW.Profile is { Width: 1178, Height: 2556, WidthAlignedToEven: true, HeightAlignedToEven: false, RequestedWidth: 1179 },
            $"1179x2556 应对齐为 1178x2556，实际 {oddW.Profile}");

        var oddBoth = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1081, 2401, 400, VirtualDisplayOrientation.Portrait, 60));
        Assert(oddBoth.Success && oddBoth.Profile is { Width: 1080, Height: 2400, WidthAlignedToEven: true, HeightAlignedToEven: true },
            $"1081x2401 应对齐为 1080x2400，实际 {oddBoth.Profile}");

        // Refresh-rate safe cap clamping
        var hiHz = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1440, 3200, 560, VirtualDisplayOrientation.Portrait, 165));
        Assert(hiHz.Success && hiHz.Profile is { RefreshHz: 120, RequestedRefreshHz: 165, RefreshRateClamped: true, ScalePercent: 500 },
            $"165Hz 应被限幅至 120Hz，实际 {hiHz.Profile}");

        var customCap = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420, VirtualDisplayOrientation.Portrait, 120), maxSafeRefreshHz: 90);
        Assert(customCap.Success && customCap.Profile is { RefreshHz: 90, RefreshRateClamped: true },
            "自定义安全刷新率上限 90Hz 应生效");

        // Minimum odd edge (321 -> 320, still >= MinDimensionPx)
        var minOdd = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(321, 641, 96, VirtualDisplayOrientation.Portrait, 24));
        Assert(minOdd.Success && minOdd.Profile is { Width: 320, Height: 640, ScalePercent: 100, RefreshHz: 24 },
            $"最小奇数边界 321x641 应对齐为 320x640，实际 {minOdd.Profile}");

        // Boundary rejections
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(0, 2400, 420)).RejectReason == VirtualDisplayPlanRejectReason.InvalidDimensions, "宽度 0 应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, -100, 420)).RejectReason == VirtualDisplayPlanRejectReason.InvalidDimensions, "负高度应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(200, 800, 420)).RejectReason == VirtualDisplayPlanRejectReason.DimensionsOutOfRange, "过小分辨率应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(8000, 2000, 420)).RejectReason == VirtualDisplayPlanRejectReason.DimensionsOutOfRange, "超过 8K 单边应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(7680, 7680, 420)).RejectReason == VirtualDisplayPlanRejectReason.DimensionsOutOfRange, "超过总像素上限应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 72)).RejectReason == VirtualDisplayPlanRejectReason.InvalidDpi, "DPI 过低应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 1200)).RejectReason == VirtualDisplayPlanRejectReason.InvalidDpi, "DPI 过高应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420, RefreshHz: 0)).RejectReason == VirtualDisplayPlanRejectReason.InvalidRefreshRate, "0Hz 应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420, RefreshHz: 10)).RejectReason == VirtualDisplayPlanRejectReason.InvalidRefreshRate, "10Hz 应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420, RefreshHz: 999)).RejectReason == VirtualDisplayPlanRejectReason.InvalidRefreshRate, "999Hz 应拒绝");
        Assert(VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420, (VirtualDisplayOrientation)99)).RejectReason == VirtualDisplayPlanRejectReason.InvalidOrientation, "非法方向应拒绝");
    }

    private static void TestTopologyLayoutZeroOverlapAndTargetWindowRect()
    {
        var profile = VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420)).Profile!.Value;

        // L-shaped / staggered multi-monitor setup with negative coordinates + one detached display far away
        var displays = new[]
        {
            new PhysicalDisplayInfo("DISP_LEFT", @"\\.\DISPLAY1", new Rectangle(-1920, -200, 1920, 1080), new Rectangle(-1920, -200, 1920, 1040), 96, IsPrimary: false),
            new PhysicalDisplayInfo("DISP_MAIN", @"\\.\DISPLAY2", new Rectangle(0, 0, 2560, 1440), new Rectangle(0, 0, 2560, 1400), 144, IsPrimary: true),
            new PhysicalDisplayInfo("DISP_TOP", @"\\.\DISPLAY3", new Rectangle(400, -1080, 1920, 1080), new Rectangle(400, -1080, 1920, 1040), 120, IsPrimary: false),
            new PhysicalDisplayInfo("DISP_OFF", @"\\.\DISPLAY4", new Rectangle(9000, 0, 1920, 1080), new Rectangle(9000, 0, 1920, 1040), 96, IsPrimary: false, IsAttached: false)
        };

        var expectedBbox = Rectangle.FromLTRB(-1920, -1080, 2560, 1440);

        foreach (VirtualDisplayPlacementSide side in Enum.GetValues<VirtualDisplayPlacementSide>())
        {
            foreach (VirtualDisplayEdgeAlignment align in Enum.GetValues<VirtualDisplayEdgeAlignment>())
            {
                var layout = VirtualDisplayPlanner.PlanTopologyLayout(displays, profile, side, align, gapPx: 16);
                Assert(layout.PhysicalBoundingBox == expectedBbox, $"包围盒应忽略未连接显示器，期望 {expectedBbox}，实际 {layout.PhysicalBoundingBox}");
                Assert(layout.AnchorDisplayId == "DISP_MAIN", $"主屏锚点应为 DISP_MAIN，实际 {layout.AnchorDisplayId}");
                Assert(layout.Bounds.Width == 1080 && layout.Bounds.Height == 2400, "虚拟屏尺寸应匹配配置");
                Assert(!VirtualDisplayPlanner.HasOverlapWithAttachedDisplays(layout.Bounds, displays),
                    $"侧边 {side}/{align} 与实体显示器重叠：{layout.Bounds}");

                switch (side)
                {
                    case VirtualDisplayPlacementSide.Right:
                        Assert(layout.Bounds.Left == expectedBbox.Right + 16, $"右侧未紧贴包围盒外沿：{layout.Bounds}");
                        break;
                    case VirtualDisplayPlacementSide.Left:
                        Assert(layout.Bounds.Right == expectedBbox.Left - 16, $"左侧未紧贴包围盒外沿：{layout.Bounds}");
                        break;
                    case VirtualDisplayPlacementSide.Top:
                        Assert(layout.Bounds.Bottom == expectedBbox.Top - 16, $"顶侧未紧贴包围盒外沿：{layout.Bounds}");
                        break;
                    case VirtualDisplayPlacementSide.Bottom:
                        Assert(layout.Bounds.Top == expectedBbox.Bottom + 16, $"底侧未紧贴包围盒外沿：{layout.Bounds}");
                        break;
                }
            }
        }

        // Edge alignment spot checks on Right side
        var rStart = VirtualDisplayPlanner.PlanTopologyLayout(displays, profile, VirtualDisplayPlacementSide.Right, VirtualDisplayEdgeAlignment.Start);
        var rEnd = VirtualDisplayPlanner.PlanTopologyLayout(displays, profile, VirtualDisplayPlacementSide.Right, VirtualDisplayEdgeAlignment.End);
        var rCenter = VirtualDisplayPlanner.PlanTopologyLayout(displays, profile, VirtualDisplayPlacementSide.Right, VirtualDisplayEdgeAlignment.Center);
        Assert(rStart.Bounds.Top == expectedBbox.Top, "Start 应对齐包围盒顶边");
        Assert(rEnd.Bounds.Bottom == expectedBbox.Bottom, "End 应对齐包围盒底边");
        Assert(rCenter.Bounds.Top == expectedBbox.Top + (expectedBbox.Height - profile.Height) / 2, "Center 应垂直居中对齐包围盒");

        // Empty physical displays -> origin
        var emptyLayout = VirtualDisplayPlanner.PlanTopologyLayout(Array.Empty<PhysicalDisplayInfo>(), profile);
        Assert(emptyLayout.Bounds == new Rectangle(0, 0, 1080, 2400) && emptyLayout.PhysicalBoundingBox.IsEmpty, "无实体屏时应置于原点");

        // Target window rect with banner reserve & padding & preferredSize clamping
        var layoutWithBanner = VirtualDisplayPlanner.PlanTopologyLayout(displays, profile, reservedTopInsetPx: 64);
        Assert(layoutWithBanner.WorkArea.Height == 2400 - 64 && layoutWithBanner.WorkArea.Top == layoutWithBanner.Bounds.Top + 64,
            "顶栏预留高度应从虚拟屏工作区扣除");

        var fullIde = VirtualDisplayPlanner.ComputeTargetWindowRect(layoutWithBanner, paddingPx: 8, topReservePx: 12);
        Assert(fullIde == new Rectangle(layoutWithBanner.WorkArea.Left + 8, layoutWithBanner.WorkArea.Top + 20, 1080 - 16, 2400 - 64 - 28),
            $"满工作区 IDE 矩形计算错误：{fullIde}");

        var oversizedPreferred = VirtualDisplayPlanner.ComputeTargetWindowRect(
            layoutWithBanner, paddingPx: 10, fillWorkArea: false, preferredSize: new Size(5000, 5000));
        Assert(layoutWithBanner.WorkArea.Contains(oversizedPreferred) && oversizedPreferred.Width == 1060,
            $"超大首选尺寸必须裁剪至虚拟屏工作区内：{oversizedPreferred}");
    }

    private static void TestWindowMigrationLedgerPersistenceAndPrimaryFallback()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-sr3-ledger-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tmpRoot);
        try
        {
            // Default ledger path must reside under local cache/ so CloudSyncFilter excludes it
            var defaultPath = WindowMigrationLedger.GetDefaultLedgerPath(tmpRoot);
            Assert(defaultPath.Contains($"{Path.DirectorySeparatorChar}cache{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase),
                $"默认账本路径应位于 cache/ 目录以隔离云同步：{defaultPath}");

            var ledgerPath = Path.Combine(tmpRoot, "ledger.json");
            var ledger = WindowMigrationLedger.LoadOrCreate(ledgerPath);
            ledger.SetSessionContext("sess-crash-01", "vdisp-99");

            var e1 = new WindowMigrationEntry(
                Hwnd: 0x1001,
                WindowTitle: "VS Code - ftc-switcher",
                OriginalDisplayId: "DISP_SEC",
                OriginalDpi: 144,
                OriginalNormalBounds: new Rectangle(2000, 120, 1600, 900),
                OriginalBounds: new Rectangle(1920, 0, 2560, 1400),
                RestoreState: WindowRestoreState.Maximized,
                MigratedAtUtc: BaseTime,
                SessionId: "sess-crash-01");
            var e2 = new WindowMigrationEntry(
                Hwnd: 0x1002,
                WindowTitle: "Terminal",
                OriginalDisplayId: "DISP_MAIN",
                OriginalDpi: 96,
                OriginalNormalBounds: new Rectangle(100, 80, 900, 600),
                OriginalBounds: new Rectangle(100, 80, 900, 600),
                RestoreState: WindowRestoreState.Normal,
                MigratedAtUtc: BaseTime.AddSeconds(1),
                SessionId: "sess-crash-01");
            var e3 = new WindowMigrationEntry(
                Hwnd: 0x1003,
                WindowTitle: "Huge 4K Window",
                OriginalDisplayId: "DISP_SEC",
                OriginalDpi: 192,
                OriginalNormalBounds: new Rectangle(2100, 50, 3840, 2160),
                OriginalBounds: new Rectangle(2100, 50, 3840, 2160),
                RestoreState: WindowRestoreState.Normal,
                MigratedAtUtc: BaseTime.AddSeconds(2),
                SessionId: "sess-crash-01");
            var e4 = new WindowMigrationEntry(
                Hwnd: 0x1004,
                WindowTitle: "Partially Offscreen",
                OriginalDisplayId: "DISP_MAIN",
                OriginalDpi: 96,
                OriginalNormalBounds: new Rectangle(-300, -150, 800, 600),
                OriginalBounds: new Rectangle(-300, -150, 800, 600),
                RestoreState: WindowRestoreState.Minimized,
                MigratedAtUtc: BaseTime.AddSeconds(3),
                SessionId: "sess-crash-01");

            Assert(ledger.RecordMigration(e1), "首次记录应返回 true");
            Assert(ledger.RecordMigration(e2), "首次记录应返回 true");
            Assert(ledger.RecordMigration(e3), "首次记录应返回 true");
            Assert(ledger.RecordMigration(e4), "首次记录应返回 true");

            // Re-recording the same HWND must NOT overwrite its original physical monitor snapshot
            var bogusOverwrite = e1 with { OriginalDisplayId = "vdisp-99", OriginalNormalBounds = new Rectangle(5000, 0, 1080, 2400) };
            Assert(!ledger.RecordMigration(bogusOverwrite), "重复迁入同一窗口不得覆盖原始物理屏快照");
            Assert(ledger.TryGetEntry(0x1001, out var kept) && kept.OriginalDisplayId == "DISP_SEC", "原始显示器 ID 应被保留");

            // Reload into a brand-new ledger instance (simulating crash restart)
            var reloaded = WindowMigrationLedger.LoadOrCreate(ledgerPath);
            Assert(reloaded.Count == 4 && reloaded.ActiveSessionId == "sess-crash-01" && reloaded.ActiveVirtualDisplayId == "vdisp-99",
                "持久化账本重启加载后会话上下文与条目数应完全一致");
            Assert(reloaded.TryGetEntry(0x1001, out var r1)
                && r1.OriginalDpi == 144
                && r1.RestoreState == WindowRestoreState.Maximized
                && r1.OriginalNormalBounds == e1.OriginalNormalBounds
                && r1.OriginalBounds == e1.OriginalBounds,
                "账本字段往返必须无损");

            // Case A: Both monitors still attached
            var mainDisplay = new PhysicalDisplayInfo("DISP_MAIN", @"\\.\DISPLAY1", new Rectangle(0, 0, 1366, 768), new Rectangle(0, 0, 1366, 728), 96, IsPrimary: true);
            var secDisplay = new PhysicalDisplayInfo("DISP_SEC", @"\\.\DISPLAY2", new Rectangle(1920, 0, 2560, 1440), new Rectangle(1920, 0, 2560, 1400), 144, IsPrimary: false);
            var plansBoth = reloaded.BuildRestorePlans([mainDisplay, secDisplay]);
            var plan1Both = plansBoth.Single(p => p.Hwnd == 0x1001);
            Assert(!plan1Both.FellBackToPrimary && plan1Both.TargetDisplayId == "DISP_SEC" && plan1Both.TargetState == WindowRestoreState.Maximized
                && plan1Both.TargetBounds == secDisplay.WorkArea && plan1Both.TargetNormalBounds == e1.OriginalNormalBounds,
                $"原副屏存在时应原样归还最大化窗口：{plan1Both}");
            var plan2Both = plansBoth.Single(p => p.Hwnd == 0x1002);
            Assert(!plan2Both.FellBackToPrimary && !plan2Both.ClampedToWorkArea && plan2Both.TargetBounds == e2.OriginalBounds,
                $"原主屏正常窗口应原样归还：{plan2Both}");
            var plan4Both = plansBoth.Single(p => p.Hwnd == 0x1004);
            Assert(plan4Both.ClampedToWorkArea && mainDisplay.WorkArea.Contains(plan4Both.TargetNormalBounds) && plan4Both.TargetState == WindowRestoreState.Minimized,
                $"越界窗口归还时必须裁剪至安全可见工作区：{plan4Both}");

            // Case B: Secondary monitor unplugged -> MUST fall back strictly inside primary safe work area (1366x728)
            var plansUnplugged = reloaded.BuildRestorePlans([mainDisplay]);
            foreach (var p in plansUnplugged)
            {
                Assert(p.TargetDisplayId == "DISP_MAIN", $"拔出副屏后所有窗口必须归还至主屏 DISP_MAIN，实际 {p}");
                Assert(mainDisplay.WorkArea.Contains(p.TargetNormalBounds), $"NormalBounds 越出主屏工作区：{p.TargetNormalBounds} vs {mainDisplay.WorkArea}");
                Assert(mainDisplay.WorkArea.Contains(p.TargetBounds), $"TargetBounds 越出主屏工作区：{p.TargetBounds} vs {mainDisplay.WorkArea}");
            }
            var plan1Fallback = plansUnplugged.Single(p => p.Hwnd == 0x1001);
            Assert(plan1Fallback.FellBackToPrimary && plan1Fallback.TargetState == WindowRestoreState.Maximized && plan1Fallback.TargetBounds == mainDisplay.WorkArea,
                "副屏拔出后最大化窗口应回落至主屏工作区并保持最大化");
            var plan3Fallback = plansUnplugged.Single(p => p.Hwnd == 0x1003);
            Assert(plan3Fallback.FellBackToPrimary && plan3Fallback.ClampedToWorkArea && plan3Fallback.TargetBounds.Width <= 1366 && plan3Fallback.TargetBounds.Height <= 728,
                "超大 4K 窗口回落至小主屏时不得丢到屏外");

            // Case C: Zero physical displays (extreme headless)
            var plansNone = reloaded.BuildRestorePlans(Array.Empty<PhysicalDisplayInfo>());
            Assert(plansNone.All(p => p.FellBackToPrimary && p.TargetBounds.Width > 0 && p.TargetBounds.Height > 0 && p.TargetBounds.X == 0 && p.TargetBounds.Y == 0),
                "无实体屏时应回落至有界原点安全矩形");

            // Full controller crash-recovery simulation (controller1 never calls Dispose)
            var crashLedgerPath = Path.Combine(tmpRoot, "crash-ledger.json");
            var driver1 = new FakeVirtualDisplayDriver([mainDisplay, secDisplay]);
            var host1 = new FakeWindowHost();
            host1.Windows[0x2001] = new CapturedWindowState(0x2001, "IDE", "DISP_SEC", 144, new Rectangle(2100, 100, 1200, 800), new Rectangle(2100, 100, 1200, 800), WindowRestoreState.Normal);
            var ctrl1 = new PrivacyDisplaySessionController(driver1, host1, WindowMigrationLedger.LoadOrCreate(crashLedgerPath));
            var start = ctrl1.StartSession(MakeValidRequest("sess-live-crash", blankPhysical: true, hwnds: [0x2001]));
            Assert(start.Success && driver1.ActiveVirtualDisplays.Count == 1, "崩溃前会话应成功启动");

            // Simulate process restart with DISP_SEC unplugged
            var driver2 = new FakeVirtualDisplayDriver([mainDisplay]);
            driver2.ActiveVirtualDisplays.Add(start.VirtualDisplayId!);
            var host2 = new FakeWindowHost();
            using var ctrl2 = new PrivacyDisplaySessionController(driver2, host2, WindowMigrationLedger.LoadOrCreate(crashLedgerPath));
            var recovery = ctrl2.RecoverPendingFromLedger();
            Assert(recovery.IsFullyClean && recovery.Reason == PrivacySessionEndReason.CrashRecovery, $"崩溃恢复应完全成功：{recovery.Message}");
            Assert(recovery.RestoredWindowCount == 1 && host2.RestoredPlans[0].FellBackToPrimary && mainDisplay.WorkArea.Contains(host2.RestoredPlans[0].TargetBounds),
                "崩溃恢复后副屏窗口应回落至主屏可见工作区");
            Assert(driver2.DestroyedVirtualDisplays.Contains(start.VirtualDisplayId!), "崩溃恢复应销毁残留虚拟副屏");
            Assert(driver2.EnablePhysicalCalls >= 1, "崩溃恢复应确保实体显示器输出重新开启");
            Assert(!ctrl2.Ledger.HasPendingSessionContext, "崩溃恢复后账本应清空");

            // Clean startup recovery with empty ledger should be a zero-side-effect no-op
            int enableBefore = driver2.EnablePhysicalCalls;
            var noopRecovery = ctrl2.RecoverPendingFromLedger();
            Assert(noopRecovery.IsFullyClean && noopRecovery.TotalWindowsInLedger == 0 && driver2.EnablePhysicalCalls == enableBefore,
                "空账本重启恢复不应产生多余操作");
        }
        finally
        {
            try { Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }

    private static void TestCovertPrivacyScreenForbiddenAllCombinations()
    {
        var primary = new PhysicalDisplayInfo("DISP1", @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), 96, true);
        var driver = new FakeVirtualDisplayDriver([primary]);
        var host = new FakeWindowHost();
        host.Windows[0x3001] = new CapturedWindowState(0x3001, "IDE", "DISP1", 96, new Rectangle(50, 50, 800, 600), new Rectangle(50, 50, 800, 600), WindowRestoreState.Normal);
        using var ctrl = new PrivacyDisplaySessionController(driver, host);

        int bannerEvents = 0;
        ctrl.BannerStateChanged += _ => bannerEvents++;

        // Exhaustively test all 2^5 - 1 = 31 non-zero covert flag combinations
        for (int mask = 1; mask < (1 << 5); mask++)
        {
            var req = MakeValidRequest($"covert-{mask}", blankPhysical: true, hwnds: [0x3001]) with
            {
                SuppressVisibleBanner = (mask & (1 << 0)) != 0,
                HideSystemNotice = (mask & (1 << 1)) != 0,
                DisableEmergencyRestore = (mask & (1 << 2)) != 0,
                DisableOneClickDisconnect = (mask & (1 << 3)) != 0,
                AllowBannerDismiss = (mask & (1 << 4)) != 0
            };

            var res = ctrl.StartSession(req);
            Assert(!res.Success && res.RejectReason == PrivacyDisplayRejectReason.CovertPrivacyScreenForbidden,
                $"隐蔽参数组合 mask=0x{mask:X} 必须返回 CovertPrivacyScreenForbidden，实际 {res.RejectReason}");
        }

        Assert(driver.ProbeCalls == 0 && driver.CreateCalls == 0 && driver.DisablePhysicalCalls == 0 && host.MoveCalls == 0,
            "任何隐蔽请求都必须在触碰驱动/实体屏/窗口之前被无条件拦截");
        Assert(!ctrl.IsActive && !ctrl.CurrentBannerState.IsVisible && bannerEvents == 0,
            "被拦截的隐蔽请求不得启动会话或发布异常横幅");
    }

    private static void TestVisibleNonDismissibleBannerAndOneClickEmergencyRestore()
    {
        var primary = new PhysicalDisplayInfo("DISP1", @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), 96, true);
        var driver = new FakeVirtualDisplayDriver([primary]);
        var host = new FakeWindowHost();
        host.Windows[0x4001] = new CapturedWindowState(0x4001, "Code", "DISP1", 96, new Rectangle(10, 10, 1000, 700), new Rectangle(10, 10, 1000, 700), WindowRestoreState.Normal);
        host.Windows[0x4002] = new CapturedWindowState(0x4002, "Terminal", "DISP1", 96, new Rectangle(50, 50, 800, 500), new Rectangle(50, 50, 800, 500), WindowRestoreState.Normal);

        var banners = new List<PrivacyScreenBannerState>();
        using var ctrl = new PrivacyDisplaySessionController(driver, host);
        ctrl.BannerStateChanged += b => banners.Add(b);

        var res = ctrl.StartSession(MakeValidRequest("sess-banner", blankPhysical: true, hwnds: [0x4001, 0x4002]));
        Assert(res.Success && res.Banner is not null, res.Message);
        var banner = res.Banner!;
        Assert(banner.IsVisible && !banner.CanDismiss && banner.SystemNoticeRequired, "活跃横幅必须强制可见、不可关闭且要求系统提示");
        Assert(banner.ConnectionStatus == "Connected" && banner.PhysicalDisplaysBlanked && banner.MigratedWindowCount == 2,
            $"横幅状态字段不准确：{banner}");
        Assert(banner.OneClickDisconnect is not null && banner.EmergencyRestorePhysicalDisplays is not null,
            "横幅必须提供一键断开回调与紧急恢复实体屏回调");
        Assert(!string.IsNullOrWhiteSpace(banner.DisconnectCommandId)
            && !string.IsNullOrWhiteSpace(banner.EmergencyRestoreCommandId)
            && !string.IsNullOrWhiteSpace(banner.EmergencyRestoreHotkeyHint),
            "横幅必须暴露命令 ID 与紧急恢复热键提示");
        Assert(banners.Where(b => b.IsVisible).All(b => !b.CanDismiss && b.SystemNoticeRequired),
            "生命周期中发布的每一条可见横幅都必须不可关闭");
        Assert(!ctrl.TryDismissBanner() && ctrl.CurrentBannerState.IsVisible, "尝试关闭横幅必须始终被拒绝");

        // Trigger one-click disconnect via the banner callback itself
        banner.OneClickDisconnect!();
        Assert(!ctrl.IsActive && !ctrl.PhysicalDisplaysBlanked && !ctrl.CurrentBannerState.IsVisible,
            "一键断开后应恢复实体屏并退出活跃状态");
        Assert(driver.ArePhysicalDisplaysEnabled && driver.ActiveVirtualDisplays.Count == 0 && host.RestoredPlans.Count == 2,
            "一键断开应恢复实体屏、归还全部 2 个窗口并销毁虚拟副屏");

        // Re-start and trigger emergency restore via banner callback
        host.RestoredPlans.Clear();
        var res2 = ctrl.StartSession(MakeValidRequest("sess-emerg", blankPhysical: true, hwnds: [0x4001]));
        Assert(res2.Success && res2.Banner?.EmergencyRestorePhysicalDisplays is not null, "第二次启动应成功");
        res2.Banner!.EmergencyRestorePhysicalDisplays!();
        Assert(!ctrl.IsActive && driver.ArePhysicalDisplaysEnabled && driver.ActiveVirtualDisplays.Count == 0 && host.RestoredPlans.Count == 1,
            "紧急恢复实体屏回调应立即恢复实体屏、归还窗口并销毁虚拟副屏");

        // Direct TriggerEmergencyRestore returns explicit hotkey reason
        var res3 = ctrl.StartSession(MakeValidRequest("sess-hotkey", blankPhysical: true, hwnds: [0x4002]));
        Assert(res3.Success, "第三次启动应成功");
        var emergReport = ctrl.TriggerEmergencyRestore();
        Assert(emergReport.IsFullyClean && emergReport.Reason == PrivacySessionEndReason.EmergencyRestoreHotkey,
            $"紧急恢复热键报告异常：{emergReport}");
    }

    private static void TestIddDriverProbeAndGracefulDegradationWhenNotInstalled()
    {
        // Empty / hardware GPU only / software render driver only -> NotInstalled
        Assert(VirtualDisplayDriverProbe.Probe(null).Status == VirtualDisplayDriverStatus.NotInstalled, "null 列表应为 NotInstalled");
        Assert(VirtualDisplayDriverProbe.Probe(Array.Empty<DxgiAdapterInfo>()).Status == VirtualDisplayDriverStatus.NotInstalled, "空列表应为 NotInstalled");

        var hwOnly = new[]
        {
            new DxgiAdapterInfo(0, "NVIDIA GeForce RTX 5070 Ti", 0x10DE, 0x2C05, 16UL << 30, false, 1, []),
            new DxgiAdapterInfo(1, "Microsoft Basic Render Driver", 0x1414, 0x008C, 0, true, 2, []),
            new DxgiAdapterInfo(2, "Microsoft Basic Display Driver", 0x1414, 0x008C, 0, false, 3, [])
        };
        var probeNone = VirtualDisplayDriverProbe.Probe(hwOnly);
        Assert(probeNone.Status == VirtualDisplayDriverStatus.NotInstalled && probeNone.RequiresManualInstall && !string.IsNullOrWhiteSpace(probeNone.InstallGuidance),
            "仅硬件卡与微软基础渲染器时应返回 NotInstalled 并附只读手动安装引导");

        // Individual known IDD drivers
        Assert(VirtualDisplayDriverProbe.Probe([new(0, "OrayIddDriver Device", 0, 0, 0, false, 1, [])]) is { Status: VirtualDisplayDriverStatus.Available, Kind: VirtualDisplayDriverKind.OrayIddDriver },
            "应识别 OrayIddDriver");
        Assert(VirtualDisplayDriverProbe.Probe([new(0, "Virtual-Display-Driver HDR", 0, 0, 0, false, 1, [])]) is { Status: VirtualDisplayDriverStatus.Available, Kind: VirtualDisplayDriverKind.MttVDD },
            "应识别 Virtual-Display-Driver");
        Assert(VirtualDisplayDriverProbe.Probe([new(0, "MttVDD Display Adapter", 0, 0, 0, false, 1, [])]) is { Status: VirtualDisplayDriverStatus.Available, Kind: VirtualDisplayDriverKind.MttVDD },
            "应识别 MttVDD");
        Assert(VirtualDisplayDriverProbe.Probe([new(0, "SudoVDA Virtual Display", 0, 0, 0, false, 1, [])]) is { Status: VirtualDisplayDriverStatus.Available, Kind: VirtualDisplayDriverKind.SudoVDA },
            "应识别 SudoVDA");
        Assert(VirtualDisplayDriverProbe.Probe([new(0, "IddSampleDriver Device", 0, 0, 0, false, 1, [])]) is { Status: VirtualDisplayDriverStatus.Available, Kind: VirtualDisplayDriverKind.IddSampleDriver },
            "应识别 IddSampleDriver");

        // Priority: SudoVDA > MttVDD > IddSampleDriver > OrayIddDriver
        var multi = new[]
        {
            new DxgiAdapterInfo(0, "OrayIddDriver Device", 0, 0, 0, false, 1, []),
            new DxgiAdapterInfo(1, "IddSampleDriver Device", 0, 0, 0, false, 2, []),
            new DxgiAdapterInfo(2, "MttVDD Adapter", 0, 0, 0, false, 3, []),
            new DxgiAdapterInfo(3, "SudoVDA Adapter", 0, 0, 0, false, 4, [])
        };
        var multiProbe = VirtualDisplayDriverProbe.Probe(multi);
        Assert(multiProbe.Kind == VirtualDisplayDriverKind.SudoVDA && multiProbe.DetectedDrivers.Count == 4,
            $"多 IDD 驱动共存时应优先选择 SudoVDA，实际 {multiProbe.Kind}");

        // Software-flagged adapter must be ignored even if name mimics IDD
        var swFake = new[] { new DxgiAdapterInfo(0, "MttVDD Software", 0, 0, 0, true, 1, []) };
        Assert(VirtualDisplayDriverProbe.Probe(swFake).Status == VirtualDisplayDriverStatus.NotInstalled,
            "标记 IsSoftware 的适配器不应被视为 IDD 驱动");

        // Graceful degradation when not installed: NEVER blank physical display or migrate windows
        var primary = new PhysicalDisplayInfo("DISP1", @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), 96, true);
        var noDriver = new FakeVirtualDisplayDriver([primary], probeResult: probeNone);
        var host = new FakeWindowHost();
        host.Windows[0x5001] = new CapturedWindowState(0x5001, "IDE", "DISP1", 96, new Rectangle(0, 0, 800, 600), new Rectangle(0, 0, 800, 600), WindowRestoreState.Normal);
        using var ctrl = new PrivacyDisplaySessionController(noDriver, host);

        var start = ctrl.StartSession(MakeValidRequest("sess-nodrv", blankPhysical: true, hwnds: [0x5001]));
        Assert(!start.Success && start.RejectReason == PrivacyDisplayRejectReason.DriverNotInstalled,
            $"缺少 IDD 驱动应返回 DriverNotInstalled，实际 {start.RejectReason}");
        Assert(noDriver.DisablePhysicalCalls == 0 && noDriver.CreateCalls == 0 && host.MoveCalls == 0 && noDriver.ArePhysicalDisplaysEnabled,
            "缺少 IDD 驱动时绝不得关闭实体显示器、创建虚拟屏或迁移窗口");
        Assert(!ctrl.IsActive && !ctrl.CurrentBannerState.IsVisible && ctrl.Ledger.Count == 0,
            "降级后控制器与账本必须保持干净");

        // ReadOnlyProbeVirtualDisplayDriver refuses to create or blank even when IDD is detected
        var roDriver = new ReadOnlyProbeVirtualDisplayDriver(adapterEnumerator: () => multi, physicalDisplayEnumerator: () => [primary]);
        Assert(roDriver.Probe().Status == VirtualDisplayDriverStatus.ReadOnlyUnsupported, "只读探测后端应返回 ReadOnlyUnsupported");
        Assert(!roDriver.TryCreateVirtualDisplay("s", VirtualDisplayPlanner.PlanProfile(new PhoneDisplaySpec(1080, 2400, 420)).Profile!.Value,
            default, out _, out _), "只读探测后端不得创建虚拟副屏");
        Assert(!roDriver.TrySetPhysicalDisplaysOutputEnabled(["DISP1"], false, out _), "只读探测后端不得关闭实体屏");
        Assert(roDriver.TrySetPhysicalDisplaysOutputEnabled(["DISP1"], true, out _), "只读探测后端开启实体屏应安全返回 true");
    }

    private static void TestAllTeardownPathsRestorePhysicalWindowsAndDestroyVirtual()
    {
        var primary = new PhysicalDisplayInfo("DISP1", @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), 96, true);
        var clockNow = BaseTime;
        DateTimeOffset Clock() => clockNow;

        // 1. Heartbeat timeout
        {
            var driver = new FakeVirtualDisplayDriver([primary]);
            var host = new FakeWindowHost();
            host.Windows[0x6001] = new CapturedWindowState(0x6001, "IDE", "DISP1", 96, new Rectangle(20, 20, 900, 600), new Rectangle(20, 20, 900, 600), WindowRestoreState.Normal);
            using var ctrl = new PrivacyDisplaySessionController(driver, host, clock: Clock);

            var s = ctrl.StartSession(MakeValidRequest("sess-hb", blankPhysical: true, hwnds: [0x6001]) with { HeartbeatTimeout = TimeSpan.FromSeconds(30) });
            Assert(s.Success, "启动应成功");

            clockNow = BaseTime.AddSeconds(20);
            Assert(ctrl.RecordHeartbeat(), "活跃时心跳应更新");
            clockNow = BaseTime.AddSeconds(49);
            Assert(ctrl.CheckHeartbeat() is null && ctrl.IsActive, "未超时不应断开");
            clockNow = BaseTime.AddSeconds(50);
            var hbReport = ctrl.CheckHeartbeat();
            Assert(hbReport is { IsFullyClean: true, Reason: PrivacySessionEndReason.HeartbeatTimeout },
                $"心跳超时应触发完整回收：{hbReport}");
            Assert(driver.ArePhysicalDisplaysEnabled && driver.ActiveVirtualDisplays.Count == 0 && host.RestoredPlans.Count == 1,
                "心跳超时必须恢复实体屏、归还窗口并销毁虚拟副屏");
        }

        // 2. Dispose() restores everything and prevents further starts
        {
            var driver = new FakeVirtualDisplayDriver([primary]);
            var host = new FakeWindowHost();
            host.Windows[0x6002] = new CapturedWindowState(0x6002, "IDE", "DISP1", 96, new Rectangle(20, 20, 900, 600), new Rectangle(20, 20, 900, 600), WindowRestoreState.Normal);
            var ctrl = new PrivacyDisplaySessionController(driver, host);
            Assert(ctrl.StartSession(MakeValidRequest("sess-disp", blankPhysical: true, hwnds: [0x6002])).Success, "启动应成功");
            ctrl.Dispose();
            ctrl.Dispose(); // idempotent

            Assert(ctrl.State == PrivacyDisplaySessionState.Disposed, "Dispose 后状态应为 Disposed");
            Assert(driver.ArePhysicalDisplaysEnabled && driver.ActiveVirtualDisplays.Count == 0 && host.RestoredPlans.Count == 1 && ctrl.Ledger.Count == 0,
                "Dispose 必须恢复实体屏、归还窗口并销毁虚拟副屏");
            Assert(driver.DestroyCalls == 1, "重复 Dispose 不得重复销毁虚拟副屏");
            Assert(ctrl.StartSession(MakeValidRequest("sess-after")).RejectReason == PrivacyDisplayRejectReason.Disposed,
                "Dispose 后不得再启动会话");
        }

        // 3. Migration failure (returns false AND throws) rolls back physical display, already-migrated window, and virtual display
        foreach (bool throwOnFail in new[] { false, true })
        {
            var driver = new FakeVirtualDisplayDriver([primary]);
            var host = new FakeWindowHost { FailMoveHwnd = 0x6012, ThrowOnFailMove = throwOnFail };
            host.Windows[0x6011] = new CapturedWindowState(0x6011, "IDE-1", "DISP1", 96, new Rectangle(10, 10, 800, 600), new Rectangle(10, 10, 800, 600), WindowRestoreState.Normal);
            host.Windows[0x6012] = new CapturedWindowState(0x6012, "IDE-2", "DISP1", 96, new Rectangle(30, 30, 800, 600), new Rectangle(30, 30, 800, 600), WindowRestoreState.Normal);
            using var ctrl = new PrivacyDisplaySessionController(driver, host);

            var res = ctrl.StartSession(MakeValidRequest($"sess-migfail-{throwOnFail}", blankPhysical: true, hwnds: [0x6011, 0x6012]));
            Assert(!res.Success && res.RejectReason == PrivacyDisplayRejectReason.WindowMigrationFailed,
                $"迁入失败 (throw={throwOnFail}) 应返回 WindowMigrationFailed，实际 {res.RejectReason}");
            Assert(res.RollbackReport is { IsFullyClean: true, Reason: PrivacySessionEndReason.MigrationFailed, RestoredWindowCount: 1 },
                $"迁入失败回滚报告异常：{res.RollbackReport}");
            Assert(driver.DisablePhysicalCalls == 1 && driver.EnablePhysicalCalls == 1 && driver.ArePhysicalDisplaysEnabled,
                "迁入失败必须立即恢复已关闭的实体显示器输出");
            Assert(driver.ActiveVirtualDisplays.Count == 0 && host.RestoredPlans.Count == 1 && host.RestoredPlans[0].Hwnd == 0x6011,
                "迁入失败必须销毁虚拟副屏并归还已迁入的第一个窗口");
            Assert(!ctrl.IsActive && !ctrl.CurrentBannerState.IsVisible && ctrl.Ledger.Count == 0,
                "迁入失败回滚后状态、横幅与账本必须恢复干净");
        }

        // 4. Mid-session dynamic MigrateWindow & exception resilience during teardown
        {
            var driver = new FakeVirtualDisplayDriver([primary]);
            var host = new FakeWindowHost();
            host.Windows[0x6021] = new CapturedWindowState(0x6021, "W1", "DISP1", 96, new Rectangle(10, 10, 800, 600), new Rectangle(10, 10, 800, 600), WindowRestoreState.Normal);
            host.Windows[0x6022] = new CapturedWindowState(0x6022, "W2", "DISP1", 96, new Rectangle(40, 40, 800, 600), new Rectangle(40, 40, 800, 600), WindowRestoreState.Normal);
            using var ctrl = new PrivacyDisplaySessionController(driver, host);

            Assert(ctrl.StartSession(MakeValidRequest("sess-ex", blankPhysical: true, hwnds: [0x6021])).Success, "启动应成功");
            Assert(ctrl.MigrateWindow(0x6022).Success && ctrl.CurrentBannerState.MigratedWindowCount == 2,
                "动态迁入窗口应更新横幅计数为 2");

            // Inject throw on restoring first window -> second window & virtual display & physical screen MUST still be restored!
            host.ThrowRestoreHwnd = 0x6021;
            var report = ctrl.Disconnect();
            Assert(report.PhysicalDisplaysRestored && driver.ArePhysicalDisplaysEnabled, "单窗归还异常不得阻止实体屏恢复");
            Assert(report.VirtualDisplayDestroyed && driver.ActiveVirtualDisplays.Count == 0, "单窗归还异常不得阻止销毁虚拟副屏");
            Assert(report.RestoredWindowCount == 1 && report.FailedWindowCount == 1 && !report.IsFullyClean && report.Errors.Count == 1,
                $"应准确上报 1 成功 1 失败：{report}");
            Assert(ctrl.Ledger.Count == 1 && ctrl.Ledger.TryGetEntry(0x6021, out _),
                "归还失败的窗口应保留在账本中以便重试恢复");

            // Retry emergency restore once failure clears
            host.ThrowRestoreHwnd = 0;
            var retry = ctrl.TriggerEmergencyRestore();
            Assert(retry.IsFullyClean && retry.RestoredWindowCount == 1 && ctrl.Ledger.Count == 0,
                "重试紧急恢复应补齐归还剩余窗口");
        }

        // 5. If physical display restore itself fails, banner remains visible (RestorePending) with retry entry
        {
            var driver = new FakeVirtualDisplayDriver([primary]);
            using var ctrl = new PrivacyDisplaySessionController(driver);
            Assert(ctrl.StartSession(MakeValidRequest("sess-physfail", blankPhysical: true)).Success, "启动应成功");

            driver.FailEnablePhysical = true;
            var report = ctrl.Disconnect();
            Assert(!report.PhysicalDisplaysRestored && !report.IsFullyClean && ctrl.PhysicalDisplaysBlanked,
                "实体屏恢复失败时必须如实标记仍处于黑屏状态");
            Assert(ctrl.CurrentBannerState.IsVisible && !ctrl.CurrentBannerState.CanDismiss
                && ctrl.CurrentBannerState.ConnectionStatus == "RestorePending"
                && ctrl.CurrentBannerState.EmergencyRestorePhysicalDisplays is not null,
                "实体屏恢复失败时横幅必须保持可见且不可关闭，保留紧急恢复重试入口");
            Assert(driver.ActiveVirtualDisplays.Count == 0, "即便实体屏恢复失败，虚拟副屏仍应被销毁");

            driver.FailEnablePhysical = false;
            var recovered = ctrl.TriggerEmergencyRestore();
            Assert(recovered.IsFullyClean && !ctrl.PhysicalDisplaysBlanked && !ctrl.CurrentBannerState.IsVisible,
                "实体屏恢复重试成功后应清除黑屏状态并隐藏横幅");
        }

        // 6. Re-entrant emergency restore during startup banner callback aborts before blanking physical display
        {
            var driver = new FakeVirtualDisplayDriver([primary]);
            using var ctrl = new PrivacyDisplaySessionController(driver);
            bool clicked = false;
            ctrl.BannerStateChanged += b =>
            {
                if (!clicked && b.IsVisible && b.EmergencyRestorePhysicalDisplays is not null)
                {
                    clicked = true;
                    b.EmergencyRestorePhysicalDisplays();
                }
            };
            var res = ctrl.StartSession(MakeValidRequest("sess-reentrant", blankPhysical: true));
            Assert(!res.Success && !ctrl.IsActive && driver.DisablePhysicalCalls == 0 && driver.ActiveVirtualDisplays.Count == 0,
                "在发布横幅阶段触发紧急恢复应立即中止启动且不关闭实体屏");
        }
    }

    private static void TestAuthorizationScopeEnforcementWithRegistry()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-sr3-auth-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tmpRoot);
        try
        {
            var primary = new PhysicalDisplayInfo("DISP1", @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), 96, true);

            // A. Direct scope check (without registry)
            {
                var driver = new FakeVirtualDisplayDriver([primary]);
                using var ctrl = new PrivacyDisplaySessionController(driver);
                Assert(ctrl.StartSession(MakeValidRequest("s-pet") with { CallerScope = RemoteAuthScope.PetVisitor }).RejectReason == PrivacyDisplayRejectReason.UnauthorizedScope,
                    "PetVisitor 作用域必须拒绝");
                Assert(ctrl.StartSession(MakeValidRequest("s-sync") with { CallerScope = RemoteAuthScope.P2pSync }).RejectReason == PrivacyDisplayRejectReason.UnauthorizedScope,
                    "P2pSync 作用域必须拒绝");
                Assert(driver.CreateCalls == 0 && driver.DisablePhysicalCalls == 0, "越权请求不得触碰驱动");
            }

            // B. Cryptographic verification with RemoteAuthScopeRegistry
            var reg = RemoteAuthScopeRegistry.LoadOrCreate(Path.Combine(tmpRoot, "app"), Path.Combine(tmpRoot, "anchor"));
            var (_, ownerPub) = MobileEd25519.GenerateKeyPair();
            var (_, peerPub) = MobileEd25519.GenerateKeyPair();
            var (_, guestPub) = MobileEd25519.GenerateKeyPair();

            var remoteScreenTok = reg.IssueToken(RemoteAuthScope.RemoteControl, ownerPub, RemoteCapabilityFlags.RemoteScreenStream, TimeSpan.FromHours(1), "phone", BaseTime);
            var remoteTermOnlyTok = reg.IssueToken(RemoteAuthScope.RemoteControl, ownerPub, RemoteCapabilityFlags.RemoteTerminal, TimeSpan.FromHours(1), "term-only", BaseTime);
            var syncTok = reg.IssueToken(RemoteAuthScope.P2pSync, peerPub, RemoteCapabilityFlags.SyncBlocksRead, TimeSpan.FromHours(1), "sync-pc", BaseTime);
            var petTok = reg.IssueToken(RemoteAuthScope.PetVisitor, guestPub, RemoteCapabilityFlags.PetVisitorPresenceRead, TimeSpan.FromHours(1), "guest-pet", BaseTime);

            var clockNow = BaseTime.AddMinutes(1);
            var driverAuth = new FakeVirtualDisplayDriver([primary]);
            var hostAuth = new FakeWindowHost();
            hostAuth.Windows[0x7001] = new CapturedWindowState(0x7001, "IDE", "DISP1", 96, new Rectangle(0, 0, 800, 600), new Rectangle(0, 0, 800, 600), WindowRestoreState.Normal);
            using var ctrlAuth = new PrivacyDisplaySessionController(driverAuth, hostAuth, authRegistry: reg, clock: () => clockNow);

            // Missing token
            var noTok = ctrlAuth.StartSession(MakeValidRequest("s-notok"));
            Assert(!noTok.Success && noTok.RejectReason == PrivacyDisplayRejectReason.InvalidAuthToken, "配置注册表后缺少令牌应拒绝");

            // Spoofed CallerScope=RemoteControl with PetVisitor / P2pSync token
            var spoofPet = ctrlAuth.StartSession(MakeValidRequest("s-spoof-pet") with { AuthToken = petTok });
            Assert(!spoofPet.Success && spoofPet.RejectReason == PrivacyDisplayRejectReason.UnauthorizedScope && spoofPet.AuthRejectReason == RemoteTokenRejectReason.ScopeMismatch,
                $"PetVisitor 令牌伪装 RemoteControl 应拒绝：{spoofPet}");

            var spoofSync = ctrlAuth.StartSession(MakeValidRequest("s-spoof-sync") with { AuthToken = syncTok });
            Assert(!spoofSync.Success && spoofSync.RejectReason == PrivacyDisplayRejectReason.UnauthorizedScope && spoofSync.AuthRejectReason == RemoteTokenRejectReason.ScopeMismatch,
                $"P2pSync 令牌伪装 RemoteControl 应拒绝：{spoofSync}");

            // Forged scope string on PetVisitor token
            var forged = petTok with
            {
                Scope = RemoteAuthScopeRegistry.ScopeWireRemoteControl,
                IssuerKeyId = reg.GetScopeIssuerKeyId(RemoteAuthScope.RemoteControl),
                Capabilities = (ulong)RemoteCapabilityFlags.RemoteScreenStream
            };
            var forgedRes = ctrlAuth.StartSession(MakeValidRequest("s-forged") with { AuthToken = forged });
            Assert(!forgedRes.Success && forgedRes.RejectReason == PrivacyDisplayRejectReason.InvalidAuthToken && forgedRes.AuthRejectReason == RemoteTokenRejectReason.InvalidSignature,
                $"篡改作用域签名的伪造令牌应拒绝：{forgedRes}");

            // RemoteControl token without RemoteScreenStream capability
            var noCap = ctrlAuth.StartSession(MakeValidRequest("s-nocap") with { AuthToken = remoteTermOnlyTok });
            Assert(!noCap.Success && noCap.RejectReason == PrivacyDisplayRejectReason.InvalidAuthToken && noCap.AuthRejectReason == RemoteTokenRejectReason.CapabilityDenied,
                "缺少 RemoteScreenStream 能力位应拒绝");

            // Valid RemoteControl token succeeds
            var ok = ctrlAuth.StartSession(MakeValidRequest("s-ok", blankPhysical: true) with { AuthToken = remoteScreenTok, ExpectedSubjectPublicKey = ownerPub });
            Assert(ok.Success, $"合法 RemoteControl 令牌应通过：{ok.Message}");

            // MigrateWindow also enforces scope
            var migPet = ctrlAuth.MigrateWindow(0x7001, RemoteAuthScope.RemoteControl, petTok);
            Assert(!migPet.Success && migPet.RejectReason == PrivacyDisplayRejectReason.UnauthorizedScope, "动态迁入窗口应拒绝 PetVisitor 令牌");
            var migOk = ctrlAuth.MigrateWindow(0x7001, RemoteAuthScope.RemoteControl, remoteScreenTok, ownerPub);
            Assert(migOk.Success, $"合法令牌动态迁入窗口应通过：{migOk.Message}");

            // Local emergency restore is NEVER blocked by remote auth
            Assert(ctrlAuth.TriggerEmergencyRestore().IsFullyClean, "本机紧急恢复不得受远程令牌限制");

            // Revoked token rejected
            reg.RevokeToken(RemoteAuthScope.RemoteControl, remoteScreenTok.TokenId, "test_revoke", clockNow);
            var revokedRes = ctrlAuth.StartSession(MakeValidRequest("s-revoked") with { AuthToken = remoteScreenTok });
            Assert(!revokedRes.Success && revokedRes.AuthRejectReason == RemoteTokenRejectReason.TokenRevoked, "已撤销令牌应拒绝");

            // Expired token rejected
            var freshTok = reg.IssueToken(RemoteAuthScope.RemoteControl, ownerPub, RemoteCapabilityFlags.RemoteScreenStream, TimeSpan.FromMinutes(5), "short", clockNow);
            clockNow = clockNow.AddMinutes(10);
            var expiredRes = ctrlAuth.StartSession(MakeValidRequest("s-expired") with { AuthToken = freshTok });
            Assert(!expiredRes.Success && expiredRes.AuthRejectReason == RemoteTokenRejectReason.Expired, "过期令牌应拒绝");
        }
        finally
        {
            try { Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }

    private static void TestStaticSourceHygieneNoElevationOrDriverInstall()
    {
        string[] files =
        [
            LocateRepoFile("src", "FtcSwitcher", "Remote", "VirtualDisplayPlanner.cs"),
            LocateRepoFile("src", "FtcSwitcher", "Remote", "PrivacyDisplaySessionController.cs")
        ];
        string[] banned =
        [
            "Process." + "Start(",
            "Microsoft.Win32.Registry",
            "pnputil",
            "devcon",
            "SetupCopyOEMInf",
            "DiInstallDriver",
            "\"runas\"",
            "ShellExecute"
        ];

        foreach (var path in files)
        {
            string content = File.ReadAllText(path);
            foreach (var token in banned)
            {
                Assert(!content.Contains(token, StringComparison.OrdinalIgnoreCase),
                    $"{Path.GetFileName(path)} 不得包含禁用符号 {token}");
            }
        }
    }

    private static PrivacyDisplayStartRequest MakeValidRequest(string sessionId, bool blankPhysical = false, IReadOnlyList<long>? hwnds = null) =>
        new()
        {
            SessionId = sessionId,
            PhoneSpec = new PhoneDisplaySpec(1080, 2400, 420, VirtualDisplayOrientation.Portrait, 60),
            BlankPhysicalDisplays = blankPhysical,
            WindowHandlesToMigrate = hwnds,
            CallerScope = RemoteAuthScope.RemoteControl
        };

    private static string LocateRepoFile(params string[] relativeSegments)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeSegments).ToArray());
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"无法定位仓库文件：{Path.Combine(relativeSegments)}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeVirtualDisplayDriver : IVirtualDisplayDriver
    {
        private readonly IReadOnlyList<PhysicalDisplayInfo> _physical;
        private readonly VirtualDisplayDriverProbeResult _probeResult;
        private int _nextId = 1;

        public FakeVirtualDisplayDriver(
            IReadOnlyList<PhysicalDisplayInfo> physical,
            VirtualDisplayDriverProbeResult? probeResult = null)
        {
            _physical = physical;
            _probeResult = probeResult ?? VirtualDisplayDriverProbe.Probe(
            [
                new DxgiAdapterInfo(0, "Virtual-Display-Driver (MttVDD)", 0, 0, 0, false, 42, [])
            ]);
        }

        public int ProbeCalls { get; private set; }
        public int CreateCalls { get; private set; }
        public int DestroyCalls { get; private set; }
        public int DisablePhysicalCalls { get; private set; }
        public int EnablePhysicalCalls { get; private set; }
        public bool ArePhysicalDisplaysEnabled { get; private set; } = true;
        public bool FailEnablePhysical { get; set; }
        public List<string> ActiveVirtualDisplays { get; } = new();
        public List<string> DestroyedVirtualDisplays { get; } = new();

        public VirtualDisplayDriverProbeResult Probe()
        {
            ProbeCalls++;
            return _probeResult;
        }

        public IReadOnlyList<PhysicalDisplayInfo> GetPhysicalDisplays() => _physical;

        public bool TryCreateVirtualDisplay(string sessionId, VirtualDisplayProfile profile, VirtualDisplayLayout layout, out string virtualDisplayId, out string error)
        {
            CreateCalls++;
            virtualDisplayId = $"vdisp-{_nextId++}-{sessionId}";
            ActiveVirtualDisplays.Add(virtualDisplayId);
            error = string.Empty;
            return true;
        }

        public bool TryDestroyVirtualDisplay(string virtualDisplayId, out string error)
        {
            DestroyCalls++;
            ActiveVirtualDisplays.Remove(virtualDisplayId);
            DestroyedVirtualDisplays.Add(virtualDisplayId);
            error = string.Empty;
            return true;
        }

        public bool TrySetPhysicalDisplaysOutputEnabled(IReadOnlyList<string> displayIds, bool enabled, out string error)
        {
            if (enabled)
            {
                EnablePhysicalCalls++;
                if (FailEnablePhysical)
                {
                    error = "simulated physical output restore failure";
                    return false;
                }
                ArePhysicalDisplaysEnabled = true;
            }
            else
            {
                DisablePhysicalCalls++;
                ArePhysicalDisplaysEnabled = false;
            }
            error = string.Empty;
            return true;
        }
    }

    private sealed class FakeWindowHost : IVirtualDisplayWindowHost
    {
        public Dictionary<long, CapturedWindowState> Windows { get; } = new();
        public List<(long Hwnd, Rectangle Rect, int Dpi)> MovedWindows { get; } = new();
        public List<WindowRestorePlan> RestoredPlans { get; } = new();
        public int MoveCalls { get; private set; }
        public long FailMoveHwnd { get; set; }
        public bool ThrowOnFailMove { get; set; }
        public long ThrowRestoreHwnd { get; set; }

        public bool TryCaptureWindow(long hwnd, out CapturedWindowState state, out string error)
        {
            if (Windows.TryGetValue(hwnd, out state))
            {
                error = string.Empty;
                return true;
            }
            error = $"unknown hwnd 0x{hwnd:X}";
            return false;
        }

        public bool TryMoveWindowToVirtualDisplay(long hwnd, Rectangle targetRect, int targetDpi, bool maximize, out string error)
        {
            MoveCalls++;
            if (hwnd == FailMoveHwnd)
            {
                if (ThrowOnFailMove)
                    throw new InvalidOperationException($"simulated move throw for 0x{hwnd:X}");
                error = $"simulated move failure for 0x{hwnd:X}";
                return false;
            }
            MovedWindows.Add((hwnd, targetRect, targetDpi));
            error = string.Empty;
            return true;
        }

        public bool TryRestoreWindow(WindowRestorePlan plan, out string error)
        {
            if (plan.Hwnd == ThrowRestoreHwnd)
                throw new InvalidOperationException($"simulated restore throw for 0x{plan.Hwnd:X}");
            RestoredPlans.Add(plan);
            error = string.Empty;
            return true;
        }
    }
}
