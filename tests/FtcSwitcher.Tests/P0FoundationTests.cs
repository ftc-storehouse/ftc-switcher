using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class P0FoundationTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("P0_FOUNDATION_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"P0_FOUNDATION_TESTS_FAIL: {ex.Message}");
            return 1;
        }
    }

    public static void Run()
    {
        TestNoCrossProcessMemoryInjectionInSource();
        TestStartupDefaultsToNonElevatedAndSafeDisable();
        TestDxgiAdapterSelectionRules();
        TestCompanionEventAggregatorAndNoSilenceCompletion();
        TestExternalApprovalsFilterCompanionSelfTrigger();
        TestStageContractsAndCalibrationIsolation();
        PhaseUpgradeTests.RunPhase2CompanionStateMachineAndRadialWheelTest();
    }

    internal static void TestNoCrossProcessMemoryInjectionInSource()
    {
        string path = LocateRepoFile("src", "FtcSwitcher", "True3D", "DesktopScreenGrabber.cs");
        string src = File.ReadAllText(path);
        string[] banned = ["VirtualAllocEx", "VirtualFreeEx", "WriteProcessMemory", "ReadProcessMemory", "PROCESS_VM_WRITE"];
        foreach (var token in banned)
            Assert(!src.Contains(token, StringComparison.Ordinal), $"DesktopScreenGrabber.cs 仍包含禁用跨进程注入符号：{token}");

        var targets = DesktopScreenGrabber.CollectReadOnlyTargets(
            new Rectangle(0, 0, 1920, 1080), new Point(960, 540), null, 0, 0, maxTargets: 8);
        Assert(targets.Count >= 4 && targets.Count <= 8, $"无论桌面是否被遮挡都应安全返回 4..8 个只读目标，实际 {targets.Count}");
    }

    internal static void TestStartupDefaultsToNonElevatedAndSafeDisable()
    {
        var method = typeof(SwitcherSettings).GetMethod(
            nameof(SwitcherSettings.SetRunAtStartup),
            [typeof(bool), typeof(string), typeof(string).MakeByRefType(), typeof(bool)]);
        Assert(method is not null, "未找到 SetRunAtStartup 4 参重载");
        var p = method!.GetParameters()[3];
        Assert(p.HasDefaultValue && Equals(p.DefaultValue, false),
            $"SetRunAtStartup 默认 preferElevatedTask 必须为 false，实际 {p.DefaultValue}");

        var traySrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "SwitcherTrayContext.cs"));
        Assert(!traySrc.Contains("SetRunAtStartup(enabled, exePath, out var msg, preferElevatedTask: true)", StringComparison.Ordinal),
            "托盘默认开机自启不得硬编码 preferElevatedTask: true");

        // Verify disabling without elevated task does not require UAC (Review Focus #4)
        if (!StartupElevationService.IsElevatedTaskRegistered())
        {
            bool ok = StartupElevationService.DisableElevatedStartup(out _, allowUacPrompt: false);
            Assert(ok, "无管理员计划任务时关闭自启不得因缺少 UAC 失败");
        }

        // Verify Gpu3DClientBridge routes startup through TryStartDeElevated (Review Focus #3)
        var bridgeSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "True3D", "Gpu3DClientBridge.cs"));
        Assert(bridgeSrc.Contains("TryStartDeElevated(", StringComparison.Ordinal), "Gpu3DClientBridge 必须经 TryStartDeElevated 启动子进程");
        Assert(!bridgeSrc.Contains("Process.Start(psi)", StringComparison.Ordinal), "Gpu3DClientBridge 不得绕过降权直接 Process.Start(psi)");

        // Verify CloudSyncForm explicit elevated toggle still exists
        var cloudSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "CloudSyncForm.cs"));
        Assert(cloudSrc.Contains("HandleElevatedStartupToggle", StringComparison.Ordinal), "显式管理员自启入口应保留");
    }

    internal static void TestDxgiAdapterSelectionRules()
    {
        var full = new Rectangle(0, 0, 1920, 1080);
        var side = new Rectangle(1920, 0, 1920, 1080);
        var adapters = new[]
        {
            new DxgiAdapterInfo(0, "OrayIddDriver Device", 0, 0, 0, false, 1, [new(0, "DISPLAY1", side, true)]),
            new DxgiAdapterInfo(1, "GameViewer Virtual Display Adapter", 0, 0, 0, false, 2, []),
            new DxgiAdapterInfo(2, "NVIDIA GeForce GT 730", 0x10DE, 0x1287, 4UL << 30, false, 3, [new(0, "DISPLAY2", full, true)]),
            new DxgiAdapterInfo(3, "Microsoft Basic Render Driver", 0x1414, 0x008C, 0, true, 4, [])
        };
        var render = DxgiAdapterSelector.SelectRenderAdapter(adapters);
        Assert(render.AdapterIndex == 2 && !render.IsVirtualOnly && !render.IsSoftwareFallback, $"应选中 GT 730，实际 {render}");

        // Capture must follow target monitor's owning adapter, NOT fastest GPU
        var capSide = DxgiAdapterSelector.SelectCaptureTarget(adapters, side);
        Assert(capSide is { AdapterIndex: 0, OutputIndex: 0 }, $"副屏抓屏应匹配适配器 0，实际 {capSide}");
        Assert(DxgiAdapterSelector.SelectCaptureTarget(adapters, new Rectangle(-9999, 0, 100, 100)) is null, "无交集屏应返回 null");

        // Review Focus #1: remote session with only virtual adapter
        var remoteOnly = new[] { adapters[0], adapters[3] };
        var remoteRender = DxgiAdapterSelector.SelectRenderAdapter(remoteOnly);
        Assert(remoteRender.AdapterIndex == 0 && remoteRender.IsVirtualOnly, $"远程唯一虚拟屏应选中并标 IsVirtualOnly，实际 {remoteRender}");
    }

    internal static void TestCompanionEventAggregatorAndNoSilenceCompletion()
    {
        var agg = new CompanionEventAggregator();
        var t0 = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);

        // Session A awaiting approval; Session B running -> succeeded must NOT overwrite A
        Assert(agg.Ingest(new("codex", "ws-a", "A", "t1", 1, CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, t0, t0.AddMinutes(5), "确认命令")), "应接收 A");
        Assert(!agg.Ingest(new("codex", "ws-a", "A", "t1", 1, CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, t0)), "重复 seq 应去重");
        Assert(agg.Ingest(new("codex", "ws-b", "B", "t1", 1, CompanionTaskStatus.Running, CompanionEventConfidence.Heuristic, t0)), "应接收 B running");
        Assert(agg.Ingest(new("codex", "ws-b", "B", "t1", 2, CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, t0.AddSeconds(2))), "应接收 B succeeded");

        var s1 = agg.Snapshot(t0.AddSeconds(3));
        Assert(s1.EffectiveStatus == CompanionTaskStatus.AwaitingApproval && s1.PrimarySessionId == "A" && s1.PendingApprovalCount == 1,
            $"B 完成不得覆盖 A 待审批，实际 {s1}");

        // Silence / expiry must NOT fire completion
        var agg2 = new CompanionEventAggregator();
        agg2.Ingest(new("codex", "ws-c", "C", "t1", 1, CompanionTaskStatus.Running, CompanionEventConfidence.Heuristic, t0, t0.AddSeconds(5)));
        var s2 = agg2.Snapshot(t0.AddSeconds(20));
        Assert(!s2.HasExplicitNewCompletion && s2.EffectiveStatus is CompanionTaskStatus.Idle or CompanionTaskStatus.Unknown,
            $"静默/过期不得误报完成，实际 {s2}");

        // Explicit failure emits Failed, not Succeeded
        agg2.Ingest(new("codex", "ws-c", "C", "t1", 2, CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, t0.AddSeconds(21)));
        Assert(agg2.Snapshot(t0.AddSeconds(22)).EffectiveStatus == CompanionTaskStatus.Failed, "明确失败应保持 Failed");

        // Explicit Succeeded fires HasExplicitNewCompletion exactly once per (SessionId, TurnId)
        var agg3 = new CompanionEventAggregator();
        agg3.Ingest(new("codex", "ws-d", "D", "turn-9", 1, CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, t0));
        var once = agg3.Snapshot(t0.AddSeconds(1));
        var twice = agg3.Snapshot(t0.AddSeconds(2));
        Assert(once.HasExplicitNewCompletion && once.CompletedSessionId == "D", $"显式完成应触发一次完成信号，实际 {once}");
        Assert(!twice.HasExplicitNewCompletion, "同一 (SessionId, TurnId) 显式完成不得重复触发");

        // Static check: no hardcoded isAwaitingApproval: false in tray polling
        var traySrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "SwitcherTrayContext.cs"));
        Assert(!traySrc.Contains("isAwaitingApproval: false", StringComparison.Ordinal), "SwitcherTrayContext.cs 不得硬编码 isAwaitingApproval: false");
    }

    internal static void TestExternalApprovalsFilterCompanionSelfTrigger()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-p0-apr-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpRoot);
        try
        {
            var settings = new SwitcherSettings { MobileRemotePort = 0, MobileRemoteAllowLan = false };
            using var agents = new MobileAgentSessionManager(tmpRoot);
            using var srv = new MobileRemoteServer(settings, agents, tmpRoot, tmpRoot, tmpRoot);

            srv.PublishApprovalRequest("伴侣回推", "self-loop", source: "companion");
            var ext = srv.PublishApprovalRequest("终端确认", "allow rm?", source: "pty", sessionId: "s-pty", ptyId: "pty-1");

            var pending = srv.GetPendingExternalApprovals();
            Assert(pending.Count == 1 && pending[0].ApprovalId == ext.ApprovalId && pending[0].Source == "pty",
                $"GetPendingExternalApprovals 必须过滤 companion 自激审批并保留 pty，实际数量 {pending.Count}");
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }

    internal static void TestStageContractsAndCalibrationIsolation()
    {
        Assert(StageProtocolVersion.Current.IsCompatibleWith(new(1, 3)), "同主版本应兼容");
        Assert(!StageProtocolVersion.Current.IsCompatibleWith(new(2, 0)), "跨主版本应拒绝");

        var gt730 = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce GT 730", 0x10DE, 4UL << 30, 99);
        Assert(gt730.InitialTier == StageQualityTier.PowerSaver, $"GT 730 应从节能起测，实际 {gt730.InitialTier}");
        Assert(Math.Abs(gt730.TargetIdleFps - 24.75) < 0.01 && Math.Abs(gt730.TargetInteractFps - 49.5) < 0.01 && Math.Abs(gt730.TargetSkillFps - 33.0) < 0.01,
            $"99Hz 应使用整数分频，实际 idle={gt730.TargetIdleFps}, interact={gt730.TargetInteractFps}, skill={gt730.TargetSkillFps}");

        var rtx = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120);
        Assert(rtx.InitialTier == StageQualityTier.Quality, $"5070 Ti 应从画质起测，实际 {rtx.InitialTier}");

        // Ensure calibration file is excluded from CloudSyncFilter
        Assert(CloudSyncFilter.ShouldExcludeFile("stage-calibration.json", 512, 1024 * 1024, out _),
            "stage-calibration.json 必须被云同步过滤排除");
        Assert(!CloudSyncFilter.ShouldExcludeFile("dawn-manifest.json", 512, 1024 * 1024, out _),
            "普通作品清单不应被误排除");

        // Round-trip serialization
        var json = LocalDeviceCalibration.Serialize(gt730);
        var back = LocalDeviceCalibration.Deserialize(json);
        Assert(back is not null && back.CurrentTier == gt730.CurrentTier && back.DisplayRefreshHz == 99, "校准往返失败");
    }

    /// <summary>
    /// Runs a 5-round post-stream memory recovery diagnostic (<c>--bench-stream-ram</c>):
    /// starts <see cref="MobileScreenStreamService"/> for 5s, stops, samples natural fallback at t+1s/t+10s/t+30s
    /// (WorkingSet, PrivateWorkingSet, PrivateCommit, HandleCount), then applies <c>ProcessMemoryTrimmer.TrimIdleMemory</c>
    /// and reports whether <c>d3d11.dll</c>/<c>dxgi.dll</c>/<c>mfplat.dll</c> remain resident.
    /// </summary>
    public static int RunStreamIdleRamBenchmarkCli()
    {
        const int rounds = 5;
        const int streamSeconds = 5;

        static double ToMb(long bytes) => bytes / (1024.0 * 1024.0);

        static (double WsMb, double PrivWsMb, double PrivCommitMb, int Handles) SampleSelf()
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            double ws = ToMb(proc.WorkingSet64);
            double privCommit = ToMb(proc.PrivateMemorySize64);
            int handles = proc.HandleCount;
            double privWs = TryGetSelfPrivateWorkingSetBytes(out long pws) ? ToMb(pws) : ws;
            return (ws, privWs, privCommit, handles);
        }

        static (bool D3d11, bool Dxgi, bool Mfplat) CheckResidentDlls()
        {
            bool d3d11 = false, dxgi = false, mfplat = false;
            using var proc = Process.GetCurrentProcess();
            foreach (ProcessModule m in proc.Modules)
            {
                if (m.ModuleName.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)) d3d11 = true;
                else if (m.ModuleName.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase)) dxgi = true;
                else if (m.ModuleName.Equals("mfplat.dll", StringComparison.OrdinalIgnoreCase)) mfplat = true;
            }
            return (d3d11, dxgi, mfplat);
        }

        var baseline = SampleSelf();
        var baseDlls = CheckResidentDlls();
        Console.WriteLine($"BASELINE | WS={baseline.WsMb:F2} MiB | PrivWS={baseline.PrivWsMb:F2} MiB | PrivCommit={baseline.PrivCommitMb:F2} MiB | Handles={baseline.Handles} | DLLs(d3d11={baseDlls.D3d11},dxgi={baseDlls.Dxgi},mfplat={baseDlls.Mfplat})");
        Console.WriteLine("| Round | Frames | Capture / Encoder | t+1s WS / PrivWS / Commit / H | t+10s WS / PrivWS / Commit / H | t+30s WS / PrivWS / Commit / H | Trimmed WS / PrivWS | Resident DLLs |");
        Console.WriteLine("|---:|---:|---|---|---|---|---|---|");
        Console.Out.Flush();

        var trimmedWsRounds = new List<double>(rounds);
        var trimmedPrivWsRounds = new List<double>(rounds);
        var handleRounds = new List<int>(rounds);
        (bool D3d11, bool Dxgi, bool Mfplat) lastDlls = default;

        for (int r = 1; r <= rounds; r++)
        {
            long frames = 0;
            string cap = "unknown", enc = "unknown";
            using (var svc = new MobileScreenStreamService())
            {
                svc.FrameEncoded += _ => Interlocked.Increment(ref frames);
                var (ok, msg) = svc.Start(new ScreenStreamOptions(Mode: "desktop", TargetFps: 30, MaxWidth: 960, BitrateKbps: 2000));
                if (!ok)
                {
                    Console.Error.WriteLine($"Round {r} start failed: {msg}");
                    return 2;
                }
                Thread.Sleep(streamSeconds * 1000);
                var stats = svc.GetStats();
                cap = stats.CaptureBackend;
                enc = stats.EncoderBackend;
                svc.Stop();
            }

            Thread.Sleep(1000);
            var s1 = SampleSelf();
            Thread.Sleep(9000);
            var s10 = SampleSelf();
            Thread.Sleep(20000);
            var s30 = SampleSelf();

            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            ProcessMemoryTrimmer.TrimIdleMemory(force: true);
            var sTrim = SampleSelf();
            lastDlls = CheckResidentDlls();

            trimmedWsRounds.Add(sTrim.WsMb);
            trimmedPrivWsRounds.Add(sTrim.PrivWsMb);
            handleRounds.Add(s30.Handles);

            Console.WriteLine(
                $"| {r} | {frames} | {cap} / {enc} " +
                $"| {s1.WsMb:F2} / {s1.PrivWsMb:F2} / {s1.PrivCommitMb:F2} / {s1.Handles} " +
                $"| {s10.WsMb:F2} / {s10.PrivWsMb:F2} / {s10.PrivCommitMb:F2} / {s10.Handles} " +
                $"| {s30.WsMb:F2} / {s30.PrivWsMb:F2} / {s30.PrivCommitMb:F2} / {s30.Handles} " +
                $"| {sTrim.WsMb:F2} / {sTrim.PrivWsMb:F2} " +
                $"| d3d11={lastDlls.D3d11}, dxgi={lastDlls.Dxgi}, mfplat={lastDlls.Mfplat} |");
            Console.Out.Flush();
        }

        double deltaWs = trimmedWsRounds[^1] - trimmedWsRounds[0];
        double maxTrimWs = trimmedWsRounds.Max();
        int deltaHandles = handleRounds[^1] - handleRounds[0];
        string verdict;
        if (deltaWs > 2.0 || deltaHandles > 40)
            verdict = $"LEAK_WARNING (deltaTrimWS={deltaWs:+0.00;-0.00} MiB, deltaHandles={deltaHandles:+0;-0})";
        else if (maxTrimWs < 10.0)
            verdict = $"PASS_UNDER_10MIB (maxTrimWS={maxTrimWs:F2} MiB, deltaTrimWS={deltaWs:+0.00;-0.00} MiB)";
        else
            verdict = $"RESIDENT_NATIVE_DLL_OVER_10MIB (maxTrimWS={maxTrimWs:F2} MiB, deltaTrimWS={deltaWs:+0.00;-0.00} MiB, d3d11={lastDlls.D3d11}, dxgi={lastDlls.Dxgi}, mfplat={lastDlls.Mfplat})";

        Console.WriteLine($"VERDICT: {verdict}");
        return 0;
    }

    private static bool TryGetSelfPrivateWorkingSetBytes(out long bytes)
    {
        bytes = 0;
        var ex2 = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
        if (K32GetProcessMemoryInfo(GetCurrentProcess(), out ex2, ex2.cb) && ex2.PrivateWorkingSetSize > 0)
        {
            bytes = (long)ex2.PrivateWorkingSetSize;
            return true;
        }
        return false;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
        public UIntPtr PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    internal static string LocateRepoFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate))
                return candidate;
        }
        var fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relativeParts).ToArray());
        if (File.Exists(fromCwd))
            return fromCwd;
        throw new FileNotFoundException($"无法定位仓库文件：{Path.Combine(relativeParts)}");
    }

    internal static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }
}
