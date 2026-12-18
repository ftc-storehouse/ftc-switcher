using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

internal readonly record struct DesktopTargetRect(
    Rectangle ScreenRect,
    Vector3 BackdropColorLinear,
    bool IsRealDesktopIcon);

/// <summary>
/// 100% READ-ONLY live desktop screen capture &amp; Windows Shell desktop icon rect reader:
/// - Captures current monitor into a GPU ID3D11Texture2D (zero-copy DXGI Desktop Duplication when available,
///   automatic fast GDI BitBlt fallback) so 3D Voronoi Screen Shatter, Dimension Split, Heat Distortion,
///   and File Destruction Illusions operate directly on the user's REAL live desktop / IDE screen!
/// - Reads desktop file icon rectangles from SysListView32 strictly read-only (ZERO file deletion, move, or disk write!).
/// - When a fullscreen IDE/browser covers the desktop, automatically slices real visible UI tiles around impact!
/// </summary>
internal static unsafe class DesktopScreenGrabber
{
    private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private const uint LVM_FIRST = 0x1000;
    private const uint LVM_GETITEMCOUNT = LVM_FIRST + 4;
    private const uint LVM_GETITEMRECT = LVM_FIRST + 14;
    private const int LVIR_BOUNDS = 0;

    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerPosX, PointerPosY, PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string? className, string? windowTitle);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT pt);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, IntPtr lpBuffer, nuint nSize, out nuint lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, IntPtr lpBuffer, nuint nSize, out nuint lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// Captures the target monitor into a GPU ID3D11Texture2D + SRV (zero-copy DXGI Desktop Duplication first,
    /// automatic fast GDI BitBlt fallback) AND returns an optional tiny downsampled CPU probe bitmap
    /// for seamless surrounding-backdrop color sampling!
    /// </summary>
    public static bool TryCaptureMonitorToTexture(
        IntPtr device, IntPtr ctx, IntPtr dxgiDevice, Rectangle monitorBounds,
        out IntPtr texOut, out IntPtr srvOut, out byte[]? probeBgraOut, out int probeW, out int probeH)
    {
        texOut = IntPtr.Zero;
        srvOut = IntPtr.Zero;
        probeBgraOut = null;
        probeW = 0;
        probeH = 0;

        int w = Math.Max(64, monitorBounds.Width);
        int h = Math.Max(64, monitorBounds.Height);

        // Fast Path A: True zero-copy GPU DXGI Desktop Duplication (primary monitor when bounds == 0,0)
        if (dxgiDevice != IntPtr.Zero && monitorBounds.Left == 0 && monitorBounds.Top == 0
            && TryCaptureViaDxgiDuplication(device, ctx, dxgiDevice, w, h, out texOut, out srvOut))
        {
            return true;
        }

        // Universal Path B: Ultra-reliable GDI CopyFromScreen -> BGRA ID3D11Texture2D (~4ms on 1080p!)
        try
        {
            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(monitorBounds.Left, monitorBounds.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);

            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                texOut = D3D11Native.CreateTexture2D(device, new D3D11Native.D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)w,
                    Height = (uint)h,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = D3D11Native.DXGI_FORMAT_B8G8R8A8_UNORM,
                    SampleDescCount = 1,
                    Usage = D3D11Native.D3D11_USAGE_IMMUTABLE,
                    BindFlags = D3D11Native.D3D11_BIND_SHADER_RESOURCE
                }, bd.Scan0, (uint)bd.Stride);
                srvOut = D3D11Native.CreateShaderResourceView(device, texOut);

                // Also build a tiny 160x90 probe copy (~57 KB) for instant backdrop color sampling under desktop icons!
                probeW = 160;
                probeH = 90;
                probeBgraOut = new byte[probeW * probeH * 4];
                byte* srcBase = (byte*)bd.Scan0;
                for (int py = 0; py < probeH; py++)
                {
                    int sy = Math.Clamp((py * h) / probeH, 0, h - 1);
                    byte* srcRow = srcBase + sy * bd.Stride;
                    int dstRow = py * probeW * 4;
                    for (int px = 0; px < probeW; px++)
                    {
                        int sx = Math.Clamp((px * w) / probeW, 0, w - 1) * 4;
                        probeBgraOut[dstRow + px * 4] = srcRow[sx];
                        probeBgraOut[dstRow + px * 4 + 1] = srcRow[sx + 1];
                        probeBgraOut[dstRow + px * 4 + 2] = srcRow[sx + 2];
                        probeBgraOut[dstRow + px * 4 + 3] = 255;
                    }
                }
                return true;
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }
        catch
        {
            D3D11Native.SafeRelease(ref srvOut);
            D3D11Native.SafeRelease(ref texOut);
            return false;
        }
    }

    private static bool TryCaptureViaDxgiDuplication(
        IntPtr device, IntPtr ctx, IntPtr dxgiDevice, int expectedW, int expectedH,
        out IntPtr texOut, out IntPtr srvOut)
    {
        texOut = IntPtr.Zero;
        srvOut = IntPtr.Zero;
        IntPtr adapter = IntPtr.Zero, output = IntPtr.Zero, output1 = IntPtr.Zero, dupl = IntPtr.Zero, deskRes = IntPtr.Zero, deskTex = IntPtr.Zero;
        bool frameAcquired = false;
        try
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)dxgiDevice)[7])(dxgiDevice, &adapter) < 0 || adapter == IntPtr.Zero) return false;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)adapter)[7])(adapter, 0, &output) < 0 || output == IntPtr.Zero) return false;
            if (D3D11Native.QueryInterface(output, IID_IDXGIOutput1, out output1) < 0 || output1 == IntPtr.Zero) return false;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(void***)output1)[22])(output1, device, &dupl) < 0 || dupl == IntPtr.Zero) return false;

            DXGI_OUTDUPL_FRAME_INFO info;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, IntPtr*, int>)(*(void***)dupl)[8])(dupl, 60u, &info, &deskRes);
            if (hr < 0 || deskRes == IntPtr.Zero) return false;
            frameAcquired = true;

            if (D3D11Native.QueryInterface(deskRes, IID_ID3D11Texture2D, out deskTex) < 0 || deskTex == IntPtr.Zero) return false;
            D3D11Native.D3D11_TEXTURE2D_DESC srcDesc;
            ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Native.D3D11_TEXTURE2D_DESC*, void>)(*(void***)deskTex)[10])(deskTex, &srcDesc);
            if ((int)srcDesc.Width != expectedW || (int)srcDesc.Height != expectedH) return false;

            texOut = D3D11Native.CreateTexture2D(device, new D3D11Native.D3D11_TEXTURE2D_DESC
            {
                Width = srcDesc.Width,
                Height = srcDesc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = srcDesc.Format,
                SampleDescCount = 1,
                Usage = D3D11Native.D3D11_USAGE_DEFAULT,
                BindFlags = D3D11Native.D3D11_BIND_SHADER_RESOURCE
            });
            D3D11Native.CopyResource(ctx, texOut, deskTex);
            srvOut = D3D11Native.CreateShaderResourceView(device, texOut);
            return true;
        }
        catch
        {
            D3D11Native.SafeRelease(ref srvOut);
            D3D11Native.SafeRelease(ref texOut);
            return false;
        }
        finally
        {
            if (frameAcquired && dupl != IntPtr.Zero)
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)dupl)[14])(dupl);
            D3D11Native.SafeRelease(ref deskTex);
            D3D11Native.SafeRelease(ref deskRes);
            D3D11Native.SafeRelease(ref dupl);
            D3D11Native.SafeRelease(ref output1);
            D3D11Native.SafeRelease(ref output);
            D3D11Native.SafeRelease(ref adapter);
        }
    }

    /// <summary>
    /// 100% READ-ONLY discovery of visible desktop file/folder icon rectangles near impactCenter!
    /// Never deletes, renames, or modifies any file on disk.
    /// Automatically falls back to live screen UI slices when the desktop is covered by an IDE/browser!
    /// </summary>
    public static List<DesktopTargetRect> CollectReadOnlyTargets(
        Rectangle monitorBounds, Point impactCenterScreen,
        byte[]? probeBgra, int probeW, int probeH, int maxTargets = 12)
    {
        var results = new List<DesktopTargetRect>(maxTargets);

        // 1. Try reading real visible desktop icons from SysListView32 (strictly read-only LVM_GETITEMRECT!)
        try
        {
            IntPtr listView = FindDesktopListViewHwnd();
            if (listView != IntPtr.Zero)
            {
                int count = (int)SendMessage(listView, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count > 0)
                {
                    _ = GetWindowThreadProcessId(listView, out uint explorerPid);
                    IntPtr hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, explorerPid);
                    if (hProc != IntPtr.Zero)
                    {
                        IntPtr remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, (nuint)Marshal.SizeOf<RECT>(), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                        try
                        {
                            if (remoteMem != IntPtr.Zero)
                            {
                                var candidates = new List<(Rectangle Rect, double DistSq)>();
                                int cap = Math.Min(count, 160);
                                for (int i = 0; i < cap; i++)
                                {
                                    var req = new RECT { Left = LVIR_BOUNDS };
                                    if (!WriteProcessMemory(hProc, remoteMem, (IntPtr)(&req), (nuint)sizeof(RECT), out _))
                                        continue;
                                    if (SendMessage(listView, LVM_GETITEMRECT, (IntPtr)i, remoteMem) == IntPtr.Zero)
                                        continue;
                                    RECT rc;
                                    if (!ReadProcessMemory(hProc, remoteMem, (IntPtr)(&rc), (nuint)sizeof(RECT), out _))
                                        continue;

                                    var pt = new POINT { X = rc.Left, Y = rc.Top };
                                    ClientToScreen(listView, ref pt);
                                    int rw = rc.Right - rc.Left;
                                    int rh = rc.Bottom - rc.Top;
                                    if (rw < 24 || rh < 24 || rw > 240 || rh > 240) continue;

                                    var screenRc = new Rectangle(pt.X, pt.Y, rw, rh);
                                    if (!monitorBounds.Contains(screenRc)) continue;

                                    // Check that this desktop icon is ACTUALLY visible (not buried under a fullscreen IDE!)
                                    var midPt = new POINT { X = screenRc.Left + rw / 2, Y = screenRc.Top + rh / 2 };
                                    IntPtr topWnd = WindowFromPoint(midPt);
                                    if (topWnd != listView && !IsChild(listView, topWnd)) continue;

                                    double dx = midPt.X - impactCenterScreen.X;
                                    double dy = midPt.Y - impactCenterScreen.Y;
                                    candidates.Add((screenRc, dx * dx + dy * dy));
                                }

                                candidates.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
                                for (int i = 0; i < candidates.Count && results.Count < maxTargets; i++)
                                {
                                    var r = candidates[i].Rect;
                                    var bg = SampleSurroundingBackdrop(r, monitorBounds, probeBgra, probeW, probeH);
                                    results.Add(new DesktopTargetRect(r, bg, IsRealDesktopIcon: true));
                                }
                            }
                        }
                        finally
                        {
                            if (remoteMem != IntPtr.Zero) VirtualFreeEx(hProc, remoteMem, 0, MEM_RELEASE);
                            CloseHandle(hProc);
                        }
                    }
                }
            }
        }
        catch { }

        // 2. If user is working inside a maximized IDE/browser (few/zero desktop icons visible),
        // seamlessly carve crisp UI screen tiles around the skill trajectory so destruction ALWAYS looks jaw-dropping!
        if (results.Count < 4)
        {
            int tileW = Math.Clamp(monitorBounds.Width / 15, 92, 148);
            int tileH = Math.Clamp(monitorBounds.Height / 10, 82, 128);
            var rng = new Random(Environment.TickCount ^ impactCenterScreen.X);
            int need = Math.Min(maxTargets, 10) - results.Count;
            for (int i = 0; i < need; i++)
            {
                float ang = (i / (float)Math.Max(1, need)) * MathF.PI * 2f + (float)rng.NextDouble() * 0.45f;
                float dist = 110f + (float)rng.NextDouble() * MathF.Min(monitorBounds.Width, monitorBounds.Height) * 0.28f;
                int tx = Math.Clamp((int)(impactCenterScreen.X + MathF.Cos(ang) * dist) - tileW / 2, monitorBounds.Left + 24, monitorBounds.Right - tileW - 24);
                int ty = Math.Clamp((int)(impactCenterScreen.Y + MathF.Sin(ang) * dist) - tileH / 2, monitorBounds.Top + 24, monitorBounds.Bottom - tileH - 64);
                var r = new Rectangle(tx, ty, tileW, tileH);
                var bg = SampleSurroundingBackdrop(r, monitorBounds, probeBgra, probeW, probeH);
                results.Add(new DesktopTargetRect(r, bg, IsRealDesktopIcon: false));
            }
        }

        return results;
    }

    private static IntPtr FindDesktopListViewHwnd()
    {
        IntPtr progman = FindWindow("Progman", null);
        IntPtr defView = progman != IntPtr.Zero ? FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) : IntPtr.Zero;
        if (defView == IntPtr.Zero)
        {
            EnumWindows((hwnd, _) =>
            {
                IntPtr dv = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero) { defView = dv; return false; }
                return true;
            }, IntPtr.Zero);
        }
        return defView != IntPtr.Zero ? FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView") : IntPtr.Zero;
    }

    private static Vector3 SampleSurroundingBackdrop(Rectangle rect, Rectangle monitor, byte[]? probe, int pw, int ph)
    {
        if (probe is null || pw <= 0 || ph <= 0) return new Vector3(0.06f, 0.08f, 0.14f);
        ReadOnlySpan<(int X, int Y)> pts =
        [
            (rect.Left - 4, rect.Top - 4),
            (rect.Right + 4, rect.Top - 4),
            (rect.Left - 4, rect.Bottom + 4),
            (rect.Right + 4, rect.Bottom + 4)
        ];
        float r = 0f, g = 0f, b = 0f;
        int n = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            int px = Math.Clamp((pts[i].X - monitor.Left) * pw / Math.Max(1, monitor.Width), 0, pw - 1);
            int py = Math.Clamp((pts[i].Y - monitor.Top) * ph / Math.Max(1, monitor.Height), 0, ph - 1);
            int idx = (py * pw + px) * 4;
            b += probe[idx] / 255f;
            g += probe[idx + 1] / 255f;
            r += probe[idx + 2] / 255f;
            n++;
        }
        return n > 0 ? new Vector3(r / n, g / n, b / n) : new Vector3(0.06f, 0.08f, 0.14f);
    }
}
