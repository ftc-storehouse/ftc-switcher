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
    private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int plCookie);
        void RegisterPending(int lThreadId, ref object pvarloc, ref object pvarlocRoot, int swClass, out int plCookie);
        void Revoke(int lCookie);
        void OnNavigate(int lCookie, ref object pvarloc);
        void OnActivated(int lCookie, [MarshalAs(UnmanagedType.VariantBool)] bool fActive);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW(ref object pvarloc, ref object pvarlocRoot, int swClass, out int pHWND, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProviderCom
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
        [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
        [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string? pszStatusText);
        [PreserveSig] int EnableModelessSB(int fEnable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object? ppshv);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint viewMode);
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT ppt);
        [PreserveSig] int GetSpacing(ref POINT ppt);
        [PreserveSig] int GetDefaultSpacing(out POINT ppt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);
        [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);
    }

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
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT pt);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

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

        // Fast Path A: True zero-copy GPU DXGI Desktop Duplication matched strictly to target monitorBounds
        if (dxgiDevice != IntPtr.Zero
            && TryCaptureViaDxgiDuplication(device, ctx, dxgiDevice, monitorBounds, w, h, out texOut, out srvOut))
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
        IntPtr device, IntPtr ctx, IntPtr dxgiDevice, Rectangle monitorBounds, int expectedW, int expectedH,
        out IntPtr texOut, out IntPtr srvOut)
    {
        texOut = IntPtr.Zero;
        srvOut = IntPtr.Zero;
        IntPtr adapter = IntPtr.Zero, output = IntPtr.Zero, output1 = IntPtr.Zero, dupl = IntPtr.Zero, deskRes = IntPtr.Zero, deskTex = IntPtr.Zero;
        bool frameAcquired = false;
        try
        {
            var adapters = DxgiAdapterSelector.EnumerateAdapters();
            var target = DxgiAdapterSelector.SelectCaptureTarget(adapters, monitorBounds);
            if (target is null) return false;

            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)dxgiDevice)[7])(dxgiDevice, &adapter) < 0 || adapter == IntPtr.Zero) return false;
            if (!DxgiAdapterSelector.TryGetAdapterLuid(adapter, out long devLuid)) return false;

            // Never capture across mismatched GPUs; fall back cleanly to GDI instead of grabbing another display
            var targetAdapter = adapters[target.Value.AdapterIndex];
            if (targetAdapter.Luid != devLuid) return false;

            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)adapter)[7])(adapter, (uint)target.Value.OutputIndex, &output) < 0 || output == IntPtr.Zero) return false;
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
    /// Reads visible desktop icon rectangles strictly via official read-only Windows Shell COM
    /// (<c>IShellWindows</c> -> <c>IShellBrowser</c> -> <c>IFolderView::GetItemPosition</c>).
    /// Never opens <c>explorer.exe</c> or touches cross-process memory; returns <c>false</c> on any failure.
    /// </summary>
    internal static bool TryReadDesktopIconRectsViaShellCom(
        IntPtr listViewHwnd,
        Rectangle monitorBounds,
        int maxItems,
        List<Rectangle> rectsOut)
    {
        if (listViewHwnd == IntPtr.Zero || maxItems <= 0 || rectsOut is null)
            return false;

        var collected = new List<Rectangle>();
        bool succeeded = false;

        void ExecuteSta()
        {
            object? shellWindowsObj = null;
            object? desktopDisp = null;
            object? browserObj = null;
            object? shellViewObj = null;
            try
            {
                var swType = Type.GetTypeFromCLSID(CLSID_ShellWindows);
                if (swType is null) return;
                shellWindowsObj = Activator.CreateInstance(swType);
                if (shellWindowsObj is not IShellWindows shellWindows) return;

                object loc = Type.Missing;
                object root = Type.Missing;
                desktopDisp = shellWindows.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
                if (desktopDisp is not IServiceProviderCom serviceProvider) return;

                Guid sid = SID_STopLevelBrowser;
                Guid iidBrowser = IID_IShellBrowser;
                if (serviceProvider.QueryService(ref sid, ref iidBrowser, out browserObj) < 0 || browserObj is not IShellBrowser shellBrowser)
                    return;

                if (shellBrowser.QueryActiveShellView(out shellViewObj) < 0 || shellViewObj is not IFolderView folderView)
                    return;

                if (folderView.ItemCount(SVGIO_ALLVIEW, out int count) < 0 || count <= 0)
                    return;

                var spacing = new POINT();
                int iconW = 76;
                int iconH = 88;
                if (folderView.GetSpacing(ref spacing) >= 0 && spacing.X >= 32 && spacing.Y >= 32)
                {
                    iconW = Math.Clamp(spacing.X - 8, 48, 160);
                    iconH = Math.Clamp(spacing.Y - 8, 56, 160);
                }
                else if (folderView.GetDefaultSpacing(out var defSpacing) >= 0 && defSpacing.X >= 32 && defSpacing.Y >= 32)
                {
                    iconW = Math.Clamp(defSpacing.X - 8, 48, 160);
                    iconH = Math.Clamp(defSpacing.Y - 8, 56, 160);
                }

                int cap = Math.Min(count, Math.Max(maxItems, 160));
                for (int i = 0; i < cap; i++)
                {
                    IntPtr pidl = IntPtr.Zero;
                    try
                    {
                        if (folderView.Item(i, out pidl) < 0 || pidl == IntPtr.Zero)
                            continue;
                        if (folderView.GetItemPosition(pidl, out var pt) < 0)
                            continue;

                        ClientToScreen(listViewHwnd, ref pt);
                        var screenRc = new Rectangle(pt.X, pt.Y, iconW, iconH);
                        if (!monitorBounds.Contains(screenRc))
                            continue;

                        var midPt = new POINT { X = screenRc.Left + iconW / 2, Y = screenRc.Top + iconH / 2 };
                        IntPtr topWnd = WindowFromPoint(midPt);
                        if (topWnd != listViewHwnd && !IsChild(listViewHwnd, topWnd))
                            continue;

                        collected.Add(screenRc);
                    }
                    finally
                    {
                        if (pidl != IntPtr.Zero)
                            Marshal.FreeCoTaskMem(pidl);
                    }
                }

                succeeded = collected.Count > 0;
            }
            catch
            {
                succeeded = false;
            }
            finally
            {
                ReleaseComQuietly(shellViewObj);
                ReleaseComQuietly(browserObj);
                ReleaseComQuietly(desktopDisp);
                ReleaseComQuietly(shellWindowsObj);
            }
        }

        try
        {
            var staThread = new Thread(ExecuteSta)
            {
                IsBackground = true,
                Name = "ShellFolderViewReader"
            };
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            if (!staThread.Join(250))
                return false;

            if (succeeded && collected.Count > 0)
            {
                rectsOut.AddRange(collected);
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static void ReleaseComQuietly(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            try { Marshal.FinalReleaseComObject(obj); } catch { }
        }
    }

    /// <summary>
    /// 100% READ-ONLY discovery of visible desktop file/folder icon rectangles near impactCenter!
    /// Never deletes, renames, or modifies any file on disk, and never injects memory into explorer.exe.
    /// Automatically falls back to live screen UI slices when the desktop is covered by an IDE/browser!
    /// </summary>
    public static List<DesktopTargetRect> CollectReadOnlyTargets(
        Rectangle monitorBounds, Point impactCenterScreen,
        byte[]? probeBgra, int probeW, int probeH, int maxTargets = 12)
    {
        var results = new List<DesktopTargetRect>(maxTargets);

        // 1. Try reading real visible desktop icons via official COM IFolderView (strictly read-only, zero injection)
        try
        {
            IntPtr listView = FindDesktopListViewHwnd();
            var rawRects = new List<Rectangle>();
            if (listView != IntPtr.Zero && TryReadDesktopIconRectsViaShellCom(listView, monitorBounds, 160, rawRects))
            {
                var candidates = new List<(Rectangle Rect, double DistSq)>(rawRects.Count);
                foreach (var screenRc in rawRects)
                {
                    double dx = (screenRc.Left + screenRc.Width / 2.0) - impactCenterScreen.X;
                    double dy = (screenRc.Top + screenRc.Height / 2.0) - impactCenterScreen.Y;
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
