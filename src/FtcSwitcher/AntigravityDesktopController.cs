using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher;

internal sealed record AntigravityDesktopOutcome(
    bool Success,
    bool WasRunning,
    bool HotSwitched,
    bool Restarted,
    string Message);

/// <summary>
/// Tracks Antigravity desktop windows (Antigravity 2.0 Electron app and Antigravity IDE)
/// for 144Hz title-bar capsule attachment, and performs hot-switch (`language_server` child respawn)
/// with automatic graceful full-restart fallback.
/// </summary>
internal static class AntigravityDesktopController
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint GaRoot = 2;
    private const uint GwOwner = 4;
    private const int DwmwaCaptionButtonBounds = 5;
    private const int DwmwaExtendedFrameBounds = 9;
    private const uint WmClose = 0x0010;

    private static readonly ConcurrentDictionary<uint, (long CachedTick, bool IsUi, string? ExePath)> ProcessCache = new();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out NativeRect pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint DwSize;
        public uint CntUsage;
        public uint Th32ProcessID;
        public IntPtr Th32DefaultHeapID;
        public uint Th32ModuleID;
        public uint CntThreads;
        public uint Th32ParentProcessID;
        public int PcPriClassBase;
        public uint DwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzExeFile;
    }

    public static bool TryGetForegroundOrRetainedAntigravityWindow(
        IntPtr retainedHandle,
        out CodexHostWindow hostWindow)
    {
        hostWindow = null!;
        var fg = GetAncestor(GetForegroundWindow(), GaRoot);
        if (fg == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == 0)
        {
            return false;
        }

        if (fgPid == (uint)Environment.ProcessId && retainedHandle != IntPtr.Zero)
        {
            if (TryReadAntigravityWindow(retainedHandle, out hostWindow))
            {
                return true;
            }
        }

        if (!IsAntigravityUiProcessCached(fgPid))
        {
            return false;
        }

        if (TryReadAntigravityWindow(fg, out hostWindow))
        {
            return true;
        }

        var bestHandle = FindBestAntigravityMainWindow(fgPid);
        return bestHandle != IntPtr.Zero && TryReadAntigravityWindow(bestHandle, out hostWindow);
    }

    public static bool IsAntigravityRunning() => GetAntigravityUiProcessIds().Count > 0;

    public static string DetectClientLabel()
    {
        foreach (var pid in GetAntigravityUiProcessIds())
        {
            var path = TryGetProcessImagePath(pid);
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path.Contains("Antigravity IDE", StringComparison.OrdinalIgnoreCase)
                    || path.Contains("antigravity-ide", StringComparison.OrdinalIgnoreCase)
                    ? "Antigravity IDE"
                    : "反重力 2.0";
            }
        }

        return FindInstalledExecutablePath() is { } installed
            && installed.Contains("IDE", StringComparison.OrdinalIgnoreCase)
            ? "Antigravity IDE"
            : "反重力客户端";
    }

    public static string? FindInstalledExecutablePath()
    {
        // Prefer currently running instance's exact executable path first.
        foreach (var pid in GetAntigravityUiProcessIds())
        {
            var runningPath = TryGetProcessImagePath(pid);
            if (!string.IsNullOrWhiteSpace(runningPath) && File.Exists(runningPath))
            {
                return runningPath;
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var candidate in new[]
        {
            Path.Combine(localAppData, "Programs", "antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "Programs", "Antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "Programs", "Antigravity IDE", "Antigravity.exe"),
            Path.Combine(localAppData, "Antigravity", "Antigravity.exe"),
            Path.Combine(programFiles, "Antigravity", "Antigravity.exe"),
            Path.Combine(programFiles, "Antigravity IDE", "Antigravity.exe")
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Applies account credentials and seamlessly refreshes the running Antigravity client:
    /// - When `preferHotSwitch` is true and a descendant `language_server` process is found, terminates only
    ///   `language_server` children (keeping main window alive) and re-asserts credentials so supervisor respawns
    ///   with the new account in ~1.5-2s.
    /// - Falls back to clean full restart when hot-switch is unavailable or disabled.
    /// </summary>
    public static async Task<AntigravityDesktopOutcome> ApplyAndRefreshClientAsync(
        bool preferHotSwitch,
        bool restartWhenRunning,
        bool launchWhenNotRunning,
        Action applyCredentialsAction)
    {
        ProcessCache.Clear();
        var uiPids = GetAntigravityUiProcessIds();
        var wasRunning = uiPids.Count > 0;
        var capturedExe = FindInstalledExecutablePath();

        if (!wasRunning)
        {
            applyCredentialsAction();
            if (!launchWhenNotRunning)
            {
                return new AntigravityDesktopOutcome(
                    Success: true,
                    WasRunning: false,
                    HotSwitched: false,
                    Restarted: false,
                    Message: "反重力客户端未运行，凭据已写入，下次打开即按新账号生效。");
            }

            if (TryLaunchAntigravity(capturedExe, out var launchErr))
            {
                return new AntigravityDesktopOutcome(true, false, false, true, "已启动反重力客户端。");
            }

            return new AntigravityDesktopOutcome(false, false, false, false, $"启动反重力客户端失败：{launchErr}");
        }

        if (!restartWhenRunning)
        {
            applyCredentialsAction();
            return new AntigravityDesktopOutcome(
                Success: true,
                WasRunning: true,
                HotSwitched: false,
                Restarted: false,
                Message: "凭据已写入，请稍后手动重启反重力客户端生效。");
        }

        // Attempt zero-downtime hot switch first (keep window open, bounce language_server child)
        if (preferHotSwitch)
        {
            applyCredentialsAction();
            var lsPids = FindDescendantLanguageServerPids(uiPids);
            if (lsPids.Count > 0)
            {
                var killed = new HashSet<uint>();
                foreach (var lsPid in lsPids)
                {
                    try
                    {
                        using var p = Process.GetProcessById((int)lsPid);
                        p.Kill(entireProcessTree: false);
                        killed.Add(lsPid);
                    }
                    catch
                    {
                    }
                }

                if (killed.Count > 0)
                {
                    await Task.Delay(120).ConfigureAwait(false);
                    // Re-assert credentials after child kill so a dying language_server cannot overwrite with stale token.
                    applyCredentialsAction();

                    // Wait up to 8s for Antigravity supervisor to respawn a fresh language_server PID.
                    var respawnDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
                    while (DateTime.UtcNow < respawnDeadline)
                    {
                        await Task.Delay(250).ConfigureAwait(false);
                        var currentLs = FindDescendantLanguageServerPids(GetAntigravityUiProcessIds());
                        if (currentLs.Any(pid => !killed.Contains(pid)))
                        {
                            return new AntigravityDesktopOutcome(
                                Success: true,
                                WasRunning: true,
                                HotSwitched: true,
                                Restarted: false,
                                Message: "已无感热切换反重力账号（窗口未关闭）。");
                        }
                    }
                }
            }
        }

        // Full graceful restart fallback
        foreach (var hwnd in FindTopLevelWindowsForProcesses(uiPids))
        {
            PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        var closeDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(1200);
        while (DateTime.UtcNow < closeDeadline && GetAntigravityUiProcessIds().Count > 0)
        {
            await Task.Delay(60).ConfigureAwait(false);
        }

        foreach (var pid in GetAntigravityUiProcessIds())
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                proc.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }

        var killDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(1200);
        while (DateTime.UtcNow < killDeadline && GetAntigravityUiProcessIds().Count > 0)
        {
            await Task.Delay(60).ConfigureAwait(false);
        }

        await Task.Delay(120).ConfigureAwait(false);

        // Re-assert credentials when Antigravity is fully stopped (zero write contention or shutdown flush race).
        applyCredentialsAction();

        if (!TryLaunchAntigravity(capturedExe, out var relaunchErr))
        {
            return new AntigravityDesktopOutcome(
                Success: false,
                WasRunning: true,
                HotSwitched: false,
                Restarted: false,
                Message: $"凭据已写入，但重启反重力客户端失败：{relaunchErr}");
        }

        return new AntigravityDesktopOutcome(
            Success: true,
            WasRunning: true,
            HotSwitched: false,
            Restarted: true,
            Message: "已重启反重力客户端并切换新账号。");
    }

    public static async Task<AntigravityDesktopOutcome> RestartOrLaunchManualAsync(bool launchWhenNotRunning)
    {
        return await ApplyAndRefreshClientAsync(
            preferHotSwitch: false,
            restartWhenRunning: true,
            launchWhenNotRunning: launchWhenNotRunning,
            applyCredentialsAction: static () => { }).ConfigureAwait(false);
    }

    public static Point CalculateBadgeLocation(
        CodexHostWindow host,
        Size badgeSize,
        SwitcherSettings settings)
    {
        var tempSettings = new SwitcherSettings
        {
            BadgeAnchor = settings.AntigravityBadgeAnchor,
            BadgeOffsetXDip = settings.AntigravityBadgeOffsetXDip,
            BadgeOffsetYDip = settings.AntigravityBadgeOffsetYDip
        };
        return CodexDesktopController.CalculateBadgeLocation(host, badgeSize, tempSettings);
    }

    public static void CaptureDraggedPlacement(
        CodexHostWindow host,
        Point badgeTopLeft,
        Size badgeSize,
        SwitcherSettings settings)
    {
        var tempSettings = new SwitcherSettings
        {
            BadgeAnchor = settings.AntigravityBadgeAnchor,
            BadgeOffsetXDip = settings.AntigravityBadgeOffsetXDip,
            BadgeOffsetYDip = settings.AntigravityBadgeOffsetYDip
        };
        CodexDesktopController.CaptureDraggedPlacement(host, badgeTopLeft, badgeSize, tempSettings);
        settings.AntigravityBadgeAnchor = tempSettings.BadgeAnchor;
        settings.AntigravityBadgeOffsetXDip = tempSettings.BadgeOffsetXDip;
        settings.AntigravityBadgeOffsetYDip = tempSettings.BadgeOffsetYDip;
    }

    private static bool TryLaunchAntigravity(string? exePath, out string error)
    {
        error = string.Empty;
        var resolved = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            ? exePath
            : FindInstalledExecutablePath();
        if (string.IsNullOrWhiteSpace(resolved))
        {
            error = "未找到 Antigravity.exe 安装路径";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = resolved,
                WorkingDirectory = Path.GetDirectoryName(resolved) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static List<uint> FindDescendantLanguageServerPids(HashSet<uint> rootUiPids)
    {
        var results = new List<uint>();
        if (rootUiPids.Count == 0)
        {
            return results;
        }

        var childrenByParent = new Dictionary<uint, List<(uint Pid, string ExeName)>>();
        var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
        {
            return results;
        }

        try
        {
            var entry = new ProcessEntry32W { DwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    if (!childrenByParent.TryGetValue(entry.Th32ParentProcessID, out var list))
                    {
                        list = [];
                        childrenByParent[entry.Th32ParentProcessID] = list;
                    }

                    list.Add((entry.Th32ProcessID, entry.SzExeFile ?? string.Empty));
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        var queue = new Queue<uint>(rootUiPids);
        var visited = new HashSet<uint>(rootUiPids);
        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (!childrenByParent.TryGetValue(curr, out var children))
            {
                continue;
            }

            foreach (var (childPid, childName) in children)
            {
                if (!visited.Add(childPid))
                {
                    continue;
                }

                if (childName.Contains("language_server", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(childPid);
                }

                queue.Enqueue(childPid);
            }
        }

        return results;
    }

    private static HashSet<uint> GetAntigravityUiProcessIds()
    {
        var result = new HashSet<uint>();
        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    var pid = (uint)proc.Id;
                    if (IsAntigravityUiProcessUncached(pid, out _))
                    {
                        result.Add(pid);
                    }
                }
                catch
                {
                }
            }
        }

        return result;
    }

    private static bool IsAntigravityUiProcessCached(uint processId)
    {
        var nowTick = Environment.TickCount64;
        if (ProcessCache.TryGetValue(processId, out var entry) && nowTick - entry.CachedTick < 4000)
        {
            return entry.IsUi;
        }

        if (ProcessCache.Count > 256)
        {
            ProcessCache.Clear();
        }

        var isUi = IsAntigravityUiProcessUncached(processId, out var path);
        ProcessCache[processId] = (nowTick, isUi, path);
        return isUi;
    }

    internal static bool IsAntigravityExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fileName = Path.GetFileName(path);
        // Strictly match Antigravity.exe and exclude Antigravity Tools / WebView2 / Switcher / language_server
        if (!fileName.Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var lower = path.ToLowerInvariant();
        if (lower.Contains("antigravity tools") || lower.Contains("antigravity-manager") || lower.Contains("antigravity-updater"))
        {
            return false;
        }

        return true;
    }

    private static bool IsAntigravityUiProcessUncached(uint processId, out string? path)
    {
        path = TryGetProcessImagePath(processId);
        return IsAntigravityExecutablePath(path);
    }

    private static List<IntPtr> FindTopLevelWindowsForProcesses(HashSet<uint> targetPids)
    {
        var handles = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (targetPids.Contains(pid) && GetWindow(hwnd, GwOwner) == IntPtr.Zero)
            {
                handles.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);
        return handles;
    }

    private static IntPtr FindBestAntigravityMainWindow(uint processId)
    {
        IntPtr best = IntPtr.Zero;
        var bestArea = 0L;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != processId || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero)
            {
                return true;
            }

            if (!GetWindowRect(hwnd, out var rect))
            {
                return true;
            }

            var r = rect.ToRectangle();
            var area = (long)Math.Max(0, r.Width) * Math.Max(0, r.Height);
            if (area > bestArea)
            {
                bestArea = area;
                best = hwnd;
            }

            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static bool TryReadAntigravityWindow(IntPtr hwnd, out CodexHostWindow info)
    {
        info = null!;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || !IsAntigravityUiProcessCached(pid))
        {
            return false;
        }

        if (!GetWindowRect(hwnd, out var rawRect))
        {
            return false;
        }

        var windowBounds = rawRect.ToRectangle();
        var extendedBounds = DwmGetWindowAttribute(
            hwnd,
            DwmwaExtendedFrameBounds,
            out var extRect,
            Marshal.SizeOf<NativeRect>()) == 0
            ? extRect.ToRectangle()
            : windowBounds;

        if (extendedBounds.Width < 480 || extendedBounds.Height < 360)
        {
            return false;
        }

        Rectangle? captionButtons = null;
        if (DwmGetWindowAttribute(
                hwnd,
                DwmwaCaptionButtonBounds,
                out var capRect,
                Marshal.SizeOf<NativeRect>()) == 0)
        {
            var rel = capRect.ToRectangle();
            if (rel.Width > 0 && rel.Height > 0 && rel.Right <= windowBounds.Width && rel.Bottom <= windowBounds.Height)
            {
                captionButtons = new Rectangle(
                    windowBounds.X + rel.X,
                    windowBounds.Y + rel.Y,
                    rel.Width,
                    rel.Height);
            }
        }

        uint dpi = 96;
        try
        {
            var readDpi = GetDpiForWindow(hwnd);
            if (readDpi > 0) dpi = readDpi;
        }
        catch
        {
        }

        var workingArea = Screen.FromHandle(hwnd).WorkingArea;
        info = new CodexHostWindow(hwnd, pid, windowBounds, extendedBounds, captionButtons, workingArea, dpi);
        return true;
    }

    private static string? TryGetProcessImagePath(uint processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var size = 2048u;
            var sb = new StringBuilder((int)size);
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
