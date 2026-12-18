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
