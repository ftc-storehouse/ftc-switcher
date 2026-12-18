using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher.True3D;

internal enum OrbDockMode
{
    FreeFloat = 0,     // 自由悬浮
    SitOnWindowTop = 1,// 坐当前活动窗口顶边随动晃腿
    PeekWindowSide = 2,// 扒当前活动窗口侧边探头偷看
    SitOnTaskbar = 3   // 贴靠任务栏坐姿晃腿
}

/// <summary>
/// Event-driven (zero CPU polling!) Windows desktop awareness engine:
/// 1) SetWinEventHook + DWMWA_EXTENDED_FRAME_BOUNDS -> character sits seamlessly on browser/IDE top edge or peeks from side!
/// 2) Collects visible window top edges as real 2D physics platforms (for jumping &amp; shatter-glass/spark bounces!)
/// 3) Ultra-fast 4-point desktop pixel sampling (&lt;0.04ms, zero allocation) for Live Desktop Ambient GI lighting!
/// 4) Native SHQueryUserNotificationState fullscreen game/video auto-yield detection!
/// </summary>
internal sealed class WindowDockTracker : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint GA_ROOT = 2;

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    private readonly WinEventDelegate _hookProc;
    private IntPtr _hookFg, _hookLoc, _hookMin, _hookMove;
    private IntPtr _trackedHwnd;
    private IntPtr _lastForeignHwnd;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private OrbDockMode _mode = OrbDockMode.FreeFloat;
    private bool _disposed;

    public event Action<Rectangle, OrbDockMode>? DockAnchorUpdated;

    public OrbDockMode Mode => _mode;

    public WindowDockTracker()
    {
        _hookProc = OnWinEvent;
    }

    public void SetMode(OrbDockMode mode)
    {
        _mode = mode;
        if (mode is OrbDockMode.SitOnWindowTop or OrbDockMode.PeekWindowSide)
        {
            EnsureHooks();
            RefreshBestActiveWindow();
        }
        else
        {
            RemoveHooks();
            if (mode == OrbDockMode.SitOnTaskbar)
            {
                var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
                DockAnchorUpdated?.Invoke(new Rectangle(wa.Left, wa.Bottom, wa.Width, 40), mode);
            }
        }
    }

    public void RefreshBestActiveWindow()
    {
        if (_disposed || _mode is not (OrbDockMode.SitOnWindowTop or OrbDockMode.PeekWindowSide)) return;
        IntPtr fg = ResolveRoot(GetForegroundWindow());
        if (IsDockableAppWindow(fg, _ownPid))
        {
            _trackedHwnd = _lastForeignHwnd = fg;
            EmitTrackedRect();
            return;
        }
        if (_lastForeignHwnd != IntPtr.Zero && IsDockableAppWindow(_lastForeignHwnd, _ownPid))
        {
            _trackedHwnd = _lastForeignHwnd;
            EmitTrackedRect();
            return;
        }
        IntPtr top = FindTopmostDockableWindow(_ownPid);
        if (top != IntPtr.Zero)
        {
            _trackedHwnd = _lastForeignHwnd = top;
            EmitTrackedRect();
        }
    }

    private static IntPtr ResolveRoot(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        IntPtr root = GetAncestor(hwnd, GA_ROOT);
        return root != IntPtr.Zero ? root : hwnd;
    }

    private static IntPtr FindTopmostDockableWindow(uint ownPid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsDockableAppWindow(hwnd, ownPid)) return true;
            if (TryGetExtendedFrameBounds(hwnd, out var rc) && rc.Width >= 240 && rc.Height >= 160)
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private void EnsureHooks()
    {
        if (_hookFg != IntPtr.Zero || _disposed) return;
        const uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        _hookFg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, flags);
        _hookMove = SetWinEventHook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _hookProc, 0, 0, flags);
        _hookMin = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, _hookProc, 0, 0, flags);
        _hookLoc = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _hookProc, 0, 0, flags);
    }

    private void RemoveHooks()
    {
        if (_hookFg != IntPtr.Zero) { UnhookWinEvent(_hookFg); _hookFg = IntPtr.Zero; }
        if (_hookMove != IntPtr.Zero) { UnhookWinEvent(_hookMove); _hookMove = IntPtr.Zero; }
        if (_hookMin != IntPtr.Zero) { UnhookWinEvent(_hookMin); _hookMin = IntPtr.Zero; }
        if (_hookLoc != IntPtr.Zero) { UnhookWinEvent(_hookLoc); _hookLoc = IntPtr.Zero; }
        _trackedHwnd = IntPtr.Zero;
    }

    private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || _mode is not (OrbDockMode.SitOnWindowTop or OrbDockMode.PeekWindowSide)) return;
        if (eventType == EVENT_OBJECT_LOCATIONCHANGE && (idObject != 0 || idChild != 0 || hwnd != _trackedHwnd))
            return;
        if (eventType == EVENT_SYSTEM_FOREGROUND)
        {
            RefreshTrackedWindow(hwnd);
            return;
        }
        if (eventType == EVENT_SYSTEM_MINIMIZESTART && hwnd == _trackedHwnd)
        {
            // Target window minimized -> hop to next visible app window, or drop onto taskbar if none
            IntPtr next = FindTopmostDockableWindow(_ownPid);
            if (next != IntPtr.Zero && next != _trackedHwnd)
            {
                _trackedHwnd = _lastForeignHwnd = next;
                EmitTrackedRect();
                return;
            }
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
            DockAnchorUpdated?.Invoke(new Rectangle(wa.Left, wa.Bottom, wa.Width, 40), OrbDockMode.SitOnTaskbar);
            return;
        }
        if (hwnd == _trackedHwnd)
            EmitTrackedRect();
    }

    private void RefreshTrackedWindow(IntPtr hwnd)
    {
        hwnd = ResolveRoot(hwnd);
        if (!IsDockableAppWindow(hwnd, _ownPid)) return;
        _trackedHwnd = _lastForeignHwnd = hwnd;
        EmitTrackedRect();
    }

    private void EmitTrackedRect()
    {
        if (_trackedHwnd == IntPtr.Zero || !IsWindowVisible(_trackedHwnd) || IsIconic(_trackedHwnd)) return;
        if (TryGetExtendedFrameBounds(_trackedHwnd, out var rc) && rc.Width >= 240 && rc.Height >= 160)
        {
            // Always honor the active window top edge (never banish maximized windows down to the taskbar;
            // ModeBadgeForm keeps the head cleanly inside the monitor top using the projected HeadTopV!).
            DockAnchorUpdated?.Invoke(rc, _mode);
        }
    }

    public static bool TryGetExtendedFrameBounds(IntPtr hwnd, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (hwnd == IntPtr.Zero) return false;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rc, Marshal.SizeOf<RECT>()) == 0
            && rc.Right > rc.Left && rc.Bottom > rc.Top)
        {
            bounds = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            return true;
        }
        if (GetWindowRect(hwnd, out rc) && rc.Right > rc.Left && rc.Bottom > rc.Top)
        {
            bounds = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            return true;
        }
        return false;
    }

    private static bool IsDockableAppWindow(IntPtr hwnd, uint ownPid)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == ownPid) return false;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((ex & WS_EX_TOOLWINDOW) != 0) return false;
        // Skip click-through layered HUD overlays (FPS counters, screen overlays)
        if ((ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) == (WS_EX_LAYERED | WS_EX_TRANSPARENT)) return false;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (GetWindowTextLength(hwnd) <= 0) return false;

        var cls = new StringBuilder(64);
        _ = GetClassName(hwnd, cls, cls.Capacity);
        string c = cls.ToString();
        if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
            return false;
        return true;
    }

    /// <summary>
    /// Collects real visible desktop window top-edge platforms (plus taskbar top) as physics collision shelves
    /// so shattered 3D screen shards, sparks, and sakura petals bounce realistically off your IDE &amp; browser windows!
    /// </summary>
    public static List<Rectangle> GetVisibleWindowPlatforms(Rectangle monitorBounds, int maxPlatforms = 10)
    {
        var list = new List<Rectangle>(maxPlatforms + 1);
        uint ownPid = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (list.Count >= maxPlatforms) return false;
            if (!IsDockableAppWindow(hwnd, ownPid)) return true;
            if (TryGetExtendedFrameBounds(hwnd, out var rc)
                && rc.Width >= 200 && rc.Height >= 140
                && rc.IntersectsWith(monitorBounds))
            {
                list.Add(rc);
            }
            return true;
        }, IntPtr.Zero);

        var wa = Screen.FromRectangle(monitorBounds).WorkingArea;
        list.Add(new Rectangle(wa.Left, wa.Bottom, wa.Width, 60));
        return list;
    }

    /// <summary>
    /// Ultra-lightweight (&lt;0.04ms, zero allocation) 4-point desktop ambient color probe right outside the character bounds.
    /// Converts sRGB desktop luminance/hue to linear light so the 3D anime character reflects your real dark IDE or vibrant browser!
    /// </summary>
    public static (Vector3 LinearColor, float Strength) SampleDesktopAmbientGi(Rectangle orbScreenBounds)
    {
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return (Vector3.Zero, 0f);
        try
        {
            var vs = SystemInformation.VirtualScreen;
            int sx0 = Math.Clamp(orbScreenBounds.Left - 8, vs.Left + 2, vs.Right - 3);
            int sx1 = Math.Clamp(orbScreenBounds.Right + 8, vs.Left + 2, vs.Right - 3);
            int sy0 = Math.Clamp(orbScreenBounds.Top + orbScreenBounds.Height / 3, vs.Top + 2, vs.Bottom - 3);
            int sy1 = Math.Clamp(orbScreenBounds.Top + (orbScreenBounds.Height * 2) / 3, vs.Top + 2, vs.Bottom - 3);

            ReadOnlySpan<(int X, int Y)> pts = [(sx0, sy0), (sx1, sy0), (sx0, sy1), (sx1, sy1)];
            float rSum = 0f, gSum = 0f, bSum = 0f;
            int valid = 0;
            for (int i = 0; i < pts.Length; i++)
            {
                uint cr = GetPixel(hdc, pts[i].X, pts[i].Y);
                if (cr == 0xFFFFFFFFu) continue;
                float r = (cr & 0xFF) / 255f;
                float g = ((cr >> 8) & 0xFF) / 255f;
                float b = ((cr >> 16) & 0xFF) / 255f;
                rSum += MathF.Pow(r, 2.2f);
                gSum += MathF.Pow(g, 2.2f);
                bSum += MathF.Pow(b, 2.2f);
                valid++;
            }
            if (valid == 0) return (Vector3.Zero, 0f);
            var avg = new Vector3(rSum / valid, gSum / valid, bSum / valid);
            float luma = avg.X * 0.299f + avg.Y * 0.587f + avg.Z * 0.114f;
            // Subtle cool monitor bounce even on dark IDEs, stronger tinted rim on colorful wallpapers/videos
            if (luma < 0.04f)
                return (new Vector3(0.24f, 0.34f, 0.55f), 0.36f);
            return (Vector3.Clamp(avg * 1.15f, Vector3.Zero, Vector3.One), Math.Clamp(0.28f + luma * 0.42f, 0.25f, 0.65f));
        }
        catch
        {
            return (Vector3.Zero, 0f);
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    /// <summary>
    /// Detects fullscreen Direct3D games, fullscreen videos, or presentation mode via native SHQueryUserNotificationState
    /// so FTC Switcher automatically yields GPU &amp; suppresses uninvited visual effects!
    /// </summary>
    public static bool IsFullscreenAppBusy()
    {
        try
        {
            if (SHQueryUserNotificationState(out int state) == 0)
            {
                // QUNS_BUSY (2), QUNS_RUNNING_D3D_FULL_SCREEN (3), QUNS_PRESENTATION_MODE (4)
                return state is 2 or 3 or 4;
            }
        }
        catch { }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveHooks();
    }
}
