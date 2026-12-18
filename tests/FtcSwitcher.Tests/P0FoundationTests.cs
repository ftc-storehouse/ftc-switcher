using System.Diagnostics;
using System.Drawing;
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
