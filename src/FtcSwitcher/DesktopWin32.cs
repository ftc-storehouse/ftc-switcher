using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher;

/// <summary>
/// Event-driven Win32 window hook for zero-lag (120/144Hz) badge following with near-zero idle CPU.
/// </summary>
internal sealed class WinEventWindowTracker : IDisposable
{
    private const uint EvForeground = 0x0003, EvMoveSizeEnd = 0x000B, EvMinStart = 0x0016, EvMinEnd = 0x0017, EvLocChange = 0x800B;
    private delegate void WinEventProc(IntPtr hHook, uint evType, IntPtr hwnd, int idObj, int idChild, uint dwThread, uint dwTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint evMin, uint evMax, IntPtr hmod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hHook);

    private readonly WinEventProc _callback;
    private readonly Action _onEvent;
    private IntPtr _fgHook, _locHook;
    private int _disposed;

    public WinEventWindowTracker(Action onWindowEvent)
    {
        _onEvent = onWindowEvent;
        _callback = OnWinEvent;
        _fgHook = SetWinEventHook(EvForeground, EvMinEnd, IntPtr.Zero, _callback, 0, 0, 0x0002);
        _locHook = SetWinEventHook(EvLocChange, EvLocChange, IntPtr.Zero, _callback, 0, 0, 0x0002);
    }

    private void OnWinEvent(IntPtr hHook, uint evType, IntPtr hwnd, int idObj, int idChild, uint dwThread, uint dwTime)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (evType == EvLocChange && idObj != 0) return;
        if (evType is EvForeground or EvMoveSizeEnd or EvMinStart or EvMinEnd or EvLocChange) _onEvent();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_fgHook != IntPtr.Zero) { UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
        if (_locHook != IntPtr.Zero) { UnhookWinEvent(_locHook); _locHook = IntPtr.Zero; }
    }
}

/// <summary>
/// Shared Win32 window, DWM, DPI, and process-tree helpers used by both Codex and Antigravity controllers.
/// </summary>
internal static class DesktopWin32
{
    private const uint QueryLimited = 0x1000, VmRead = 0x0010, GaRoot = 2, GwOwner = 4, WmClose = 0x0010, SnapProcess = 2;
    private static readonly IntPtr HwndTopMost = new(-1);

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; public Rectangle ToRect() => Rectangle.FromLTRB(Left, Top, Right, Bottom); }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInfo { public IntPtr R1, PebBase, R2_0, R2_1, Pid, R3; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint DwSize, CntUsage, Th32ProcessID;
        public IntPtr Th32DefaultHeapID;
        public uint Th32ModuleID, CntThreads, Th32ParentProcessID;
        public int PcPriClassBase;
        public uint DwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string SzExeFile;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect r);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out NativeRect pv, int cb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref uint sz);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, [Out] byte[] buf, IntPtr sz, out IntPtr read);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, ref ProcessBasicInfo pbi, int len, out int ret);
    [DllImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32FirstW(IntPtr snap, ref ProcessEntry32W pe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32NextW(IntPtr snap, ref ProcessEntry32W pe);

    public static void MoveTopMostNoActivate(IntPtr hwnd, int x, int y)
    {
        if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HwndTopMost, x, y, 0, 0, 0x0001 | 0x0010 | 0x0200);
    }

    public static void PostCloseWindow(IntPtr hwnd) { if (hwnd != IntPtr.Zero) PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero); }

    public static string? TryGetProcessImagePath(uint pid)
    {
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try { uint sz = 2048; var sb = new StringBuilder((int)sz); return QueryFullProcessImageName(h, 0, sb, ref sz) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    public static string? TryGetProcessCommandLine(uint pid)
    {
        if (!Environment.Is64BitProcess) return null;
        var h = OpenProcess(QueryLimited | VmRead, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var pbi = new ProcessBasicInfo();
            if (NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf<ProcessBasicInfo>(), out _) != 0 || pbi.PebBase == IntPtr.Zero) return null;
            var ptrBuf = new byte[8];
            if (!ReadProcessMemory(h, IntPtr.Add(pbi.PebBase, 0x20), ptrBuf, (IntPtr)8, out _)) return null;
            var procParams = new IntPtr(BitConverter.ToInt64(ptrBuf, 0));
            if (procParams == IntPtr.Zero) return null;
            var uniBuf = new byte[16];
            if (!ReadProcessMemory(h, IntPtr.Add(procParams, 0x70), uniBuf, (IntPtr)16, out _)) return null;
            var lenBytes = BitConverter.ToUInt16(uniBuf, 0);
            var cmdPtr = new IntPtr(BitConverter.ToInt64(uniBuf, 8));
            if (lenBytes == 0 || lenBytes > 32768 || cmdPtr == IntPtr.Zero) return null;
            var cmdBuf = new byte[lenBytes];
            return ReadProcessMemory(h, cmdPtr, cmdBuf, (IntPtr)lenBytes, out var read) && read != IntPtr.Zero
                ? Encoding.Unicode.GetString(cmdBuf, 0, (int)read).TrimEnd('\0') : null;
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    public static Dictionary<uint, List<(uint Pid, string ExeName)>> BuildProcessChildrenMap()
    {
        var map = new Dictionary<uint, List<(uint Pid, string ExeName)>>();
        var snap = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var pe = new ProcessEntry32W { DwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (Process32FirstW(snap, ref pe))
            {
                do
                {
                    if (!map.TryGetValue(pe.Th32ParentProcessID, out var list)) map[pe.Th32ParentProcessID] = list = [];
                    list.Add((pe.Th32ProcessID, pe.SzExeFile ?? string.Empty));
                } while (Process32NextW(snap, ref pe));
            }
        }
        finally { CloseHandle(snap); }
        return map;
    }

    public static void TryKillProcess(uint pid, bool entireTree)
    {
        try { using var p = Process.GetProcessById((int)pid); if (!p.HasExited) p.Kill(entireTree); } catch { }
    }

    public static bool AnyProcessAlive(IEnumerable<uint> pids)
    {
        foreach (var pid in pids) { try { using var p = Process.GetProcessById((int)pid); if (!p.HasExited) return true; } catch { } }
        return false;
    }

    public static List<IntPtr> FindTopLevelWindowsForProcesses(HashSet<uint> targetPids)
    {
        var list = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == IntPtr.Zero)
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (targetPids.Contains(pid)) list.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IntPtr FindBestMainWindow(uint processId)
    {
        IntPtr best = IntPtr.Zero; long bestArea = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != processId || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero || !GetWindowRect(hwnd, out var nr)) return true;
            var r = nr.ToRect();
            var area = (long)Math.Max(0, r.Width) * Math.Max(0, r.Height);
            if (area > bestArea) { bestArea = area; best = hwnd; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    public static bool TryReadHostWindow(IntPtr hwnd, Func<uint, bool> isTargetPid, out CodexHostWindow info)
    {
        info = null!;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || !isTargetPid(pid) || !GetWindowRect(hwnd, out var raw)) return false;

        var bounds = raw.ToRect();
        var ext = DwmGetWindowAttribute(hwnd, 9, out var er, Marshal.SizeOf<NativeRect>()) == 0 ? er.ToRect() : bounds;
        if (ext.Width < 480 || ext.Height < 360) return false;

        Rectangle? cap = null;
        if (DwmGetWindowAttribute(hwnd, 5, out var cr, Marshal.SizeOf<NativeRect>()) == 0)
        {
            var rel = cr.ToRect();
            if (rel.Width > 0 && rel.Height > 0 && rel.Right <= bounds.Width && rel.Bottom <= bounds.Height)
                cap = new Rectangle(bounds.X + rel.X, bounds.Y + rel.Y, rel.Width, rel.Height);
        }

        uint dpi = 96;
        try { var d = GetDpiForWindow(hwnd); if (d > 0) dpi = d; } catch { }
        info = new CodexHostWindow(hwnd, pid, bounds, ext, cap, Screen.FromHandle(hwnd).WorkingArea, dpi);
        return true;
    }

    public static bool TryGetForegroundOrRetainedWindow(IntPtr retainedHandle, Func<uint, bool> isTargetPid, out CodexHostWindow hostWindow)
    {
        hostWindow = null!;
        var fg = GetAncestor(GetForegroundWindow(), GaRoot);
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == 0) return false;
        if (fgPid == (uint)Environment.ProcessId && retainedHandle != IntPtr.Zero && TryReadHostWindow(retainedHandle, isTargetPid, out hostWindow))
            return true;
        if (!isTargetPid(fgPid)) return false;
        if (TryReadHostWindow(fg, isTargetPid, out hostWindow)) return true;
        var best = FindBestMainWindow(fgPid);
        return best != IntPtr.Zero && TryReadHostWindow(best, isTargetPid, out hostWindow);
    }
}
