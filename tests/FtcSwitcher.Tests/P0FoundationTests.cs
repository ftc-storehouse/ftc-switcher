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
