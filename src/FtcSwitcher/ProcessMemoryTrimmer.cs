using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

/// <summary>
/// Zero-stutter idle memory manager for FTC Switcher.
/// Releases cold caches, compacts the managed heap (including LOH), and trims cold startup/JIT pages
/// out of the Windows process working set ONLY when the UI is completely idle (never during animations
/// or user interactions) so Task Manager memory stays ultra-low (&lt; 10 MB) while keeping 200+ FPS.
/// </summary>
internal static class ProcessMemoryTrimmer
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

    private static long _lastTrimTick;

    public static long GetCurrentWorkingSetBytes()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            return p.WorkingSet64;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Releases cold caches, compacts managed memory, and trims cold OS working-set pages.
    /// Must be called on the UI thread when animations are idle (safe to call from tests too).
    /// </summary>
    public static bool TrimIdleMemory(bool force = false, int minCooldownMs = 15_000)
    {
        if (!force && UiMotionClock.IsActive) return false;
        var now = Environment.TickCount64;
        if (!force && _lastTrimTick != 0 && now - _lastTrimTick < minCooldownMs) return false;
        _lastTrimTick = now;

        try
        {
            TokenUsageService.ReleaseMemoryCache();
            SwitcherSettings.ClearLoadCache();
            AnimePortraitLibrary.TrimToActivePortraitOnly();
            UiPaintCache.TrimTransientResources();

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            var proc = GetCurrentProcess();
            if (!K32EmptyWorkingSet(proc))
                _ = SetProcessWorkingSetSizeEx(proc, new IntPtr(-1), new IntPtr(-1), 0);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
