using System.Drawing;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

/// <summary>
/// Zero-NuGet native COM/WinRT <c>Windows.Graphics.Capture</c> (WGC) single-window capturer.
/// Uses <c>IDirect3D11CaptureFramePoolStatics2::CreateFreeThreaded</c> so it can run directly on
/// the streaming worker thread inside <c>--stream-host</c> without a <c>DispatcherQueue</c>, and can
/// capture occluded single windows while preserving the system capture border indicator.
/// Any unsupported OS/window or initialization failure returns <see langword="null"/> from
/// <see cref="TryCreate"/> so callers immediately fall back to <c>SingleWindowPrivacyCapturer</c>.
/// IMPORTANT: Only instantiate inside the isolated <c>--stream-host</c> child process (never in the
/// main tray process) when <paramref name="hwnd"/> is valid, because valid initialization loads
/// <c>d3d11.dll</c> / <c>dxgi.dll</c>.
/// </summary>
internal sealed unsafe class WgcWindowCapturer : MobileScreenStreamService.IDesktopFrameCapturer
{
    private const int RoInitMultithreaded = 1;
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const int DirectXPixelFormatB8G8R8A8UIntNormalized = 87;
    private const int FramePoolBufferCount = 2;

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_ID3D10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    private static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    private static readonly Guid IID_IDirect3DDevice = new("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IDirect3D11CaptureFramePoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid IID_IGraphicsCaptureSessionStatics = new("2224a540-5974-49aa-b232-0882536f4cb5");

    private const string ClassGraphicsCaptureItem = "Windows.Graphics.Capture.GraphicsCaptureItem";
    private const string ClassDirect3D11CaptureFramePool = "Windows.Graphics.Capture.Direct3D11CaptureFramePool";
    private const string ClassGraphicsCaptureSession = "Windows.Graphics.Capture.GraphicsCaptureSession";

    private readonly IntPtr _hwnd;
    private readonly int _initThreadId;
    private readonly bool _ownsRoInit;

    private IntPtr _device;
    private IntPtr _context;
    private IntPtr _dxgiDevice;
    private IntPtr _winrtDevice;
    private IntPtr _item;
    private IntPtr _framePool;
    private IntPtr _session;
    private IntPtr _stagingTex;
    private int _stagingW;
    private int _stagingH;
    private SizeInt32 _poolSize;
    private bool _hasFirstFrame;
    private bool _disposed;

    public string BackendName => "Privacy Single-Window (WGC GPU)";

    private WgcWindowCapturer(
        IntPtr hwnd,
        int initThreadId,
        bool ownsRoInit,
        IntPtr device,
        IntPtr context,
        IntPtr dxgiDevice,
        IntPtr winrtDevice,
        IntPtr item,
        IntPtr framePool,
        IntPtr session,
        SizeInt32 initialSize)
    {
        _hwnd = hwnd;
        _initThreadId = initThreadId;
        _ownsRoInit = ownsRoInit;
        _device = device;
        _context = context;
        _dxgiDevice = dxgiDevice;
        _winrtDevice = winrtDevice;
        _item = item;
        _framePool = framePool;
        _session = session;
        _poolSize = initialSize;
    }

    public static WgcWindowCapturer? TryCreate(IntPtr hwnd, out string failureReason)
    {
        failureReason = string.Empty;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            failureReason = "目标窗口句柄无效。";
            return null;
        }
        if (IsIconic(hwnd))
        {
            failureReason = "目标窗口已最小化，WGC 无法采集。";
            return null;
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            failureReason = "当前 Windows 版本低于 10.0.18362，不支持 CreateFreeThreaded WGC。";
            return null;
        }

        bool ownsRoInit = false;
        IntPtr device = IntPtr.Zero;
        IntPtr context = IntPtr.Zero;
        IntPtr dxgiDevice = IntPtr.Zero;
        IntPtr inspectableDevice = IntPtr.Zero;
        IntPtr winrtDevice = IntPtr.Zero;
        IntPtr itemInterop = IntPtr.Zero;
        IntPtr item = IntPtr.Zero;
        IntPtr poolStatics = IntPtr.Zero;
        IntPtr framePool = IntPtr.Zero;
        IntPtr session = IntPtr.Zero;

        try
        {
            int roHr = RoInitialize(RoInitMultithreaded);
            if (roHr >= 0)
            {
                ownsRoInit = true;
            }
            else if (roHr != RpcEChangedMode)
            {
                failureReason = $"RoInitialize 失败 (0x{roHr:X8})。";
                return null;
            }

            if (!IsCaptureSupported())
            {
                failureReason = "系统报告 GraphicsCaptureSession.IsSupported() 为 false。";
                return null;
            }

            int hr = TryGetActivationFactory(ClassGraphicsCaptureItem, IID_IGraphicsCaptureItemInterop, out itemInterop);
            if (hr < 0 || itemInterop == IntPtr.Zero)
            {
                failureReason = $"获取 IGraphicsCaptureItemInterop 失败 (0x{hr:X8})。";
                return null;
            }

            Guid iidItem = IID_IGraphicsCaptureItem;
            // IGraphicsCaptureItemInterop::CreateForWindow (vtable index 3, inherits IUnknown)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)itemInterop)[3])(itemInterop, hwnd, &iidItem, &item);
            if (hr < 0 || item == IntPtr.Zero)
            {
                failureReason = $"CreateForWindow 失败 (0x{hr:X8})。";
                return null;
            }

            SizeInt32 size;
            // IGraphicsCaptureItem::get_Size (vtable index 7, inherits IInspectable)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)(*(void***)item)[7])(item, &size);
            if (hr < 0 || size.Width <= 0 || size.Height <= 0)
            {
                failureReason = $"读取 WGC 捕获尺寸失败 (0x{hr:X8}, {size.Width}x{size.Height})。";
                return null;
            }

            if (!TryCreateD3D11DeviceForWindow(hwnd, out device, out context))
            {
                failureReason = "创建 WGC D3D11 设备失败。";
                return null;
            }

            // Enable multithread protection for free-threaded frame pool access
            if (MobileScreenStreamService.ComQueryInterface(device, IID_ID3D10Multithread, out var mt) >= 0 && mt != IntPtr.Zero)
            {
                try
                {
                    // ID3D10Multithread::SetMultithreadProtected (vtable index 5)
                    ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)(*(void***)mt)[5])(mt, 1);
                }
                finally { MobileScreenStreamService.ComRelease(mt); }
            }

            hr = MobileScreenStreamService.ComQueryInterface(device, IID_IDXGIDevice, out dxgiDevice);
            if (hr < 0 || dxgiDevice == IntPtr.Zero)
            {
                failureReason = $"QueryInterface(IDXGIDevice) 失败 (0x{hr:X8})。";
                return null;
            }

            hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectableDevice);
            if (hr < 0 || inspectableDevice == IntPtr.Zero)
            {
                failureReason = $"CreateDirect3D11DeviceFromDXGIDevice 失败 (0x{hr:X8})。";
                return null;
            }

            hr = MobileScreenStreamService.ComQueryInterface(inspectableDevice, IID_IDirect3DDevice, out winrtDevice);
            if (hr < 0 || winrtDevice == IntPtr.Zero)
            {
                failureReason = $"QueryInterface(IDirect3DDevice) 失败 (0x{hr:X8})。";
                return null;
            }

            hr = TryGetActivationFactory(ClassDirect3D11CaptureFramePool, IID_IDirect3D11CaptureFramePoolStatics2, out poolStatics);
            if (hr < 0 || poolStatics == IntPtr.Zero)
            {
                failureReason = $"获取 IDirect3D11CaptureFramePoolStatics2 失败 (0x{hr:X8})。";
                return null;
            }

            // IDirect3D11CaptureFramePoolStatics2::CreateFreeThreaded (vtable index 6)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, IntPtr*, int>)(*(void***)poolStatics)[6])(
                poolStatics, winrtDevice, DirectXPixelFormatB8G8R8A8UIntNormalized, FramePoolBufferCount, size, &framePool);
            if (hr < 0 || framePool == IntPtr.Zero)
            {
                failureReason = $"CreateFreeThreaded 失败 (0x{hr:X8})。";
                return null;
            }

            // IDirect3D11CaptureFramePool::CreateCaptureSession (vtable index 10)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(void***)framePool)[10])(framePool, item, &session);
            if (hr < 0 || session == IntPtr.Zero)
            {
                failureReason = $"CreateCaptureSession 失败 (0x{hr:X8})。";
                return null;
            }

            // Keep default Windows capture border enabled for user privacy visibility (SR-1 redline).
            // IGraphicsCaptureSession::StartCapture (vtable index 6)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)session)[6])(session);
            if (hr < 0)
            {
                failureReason = $"StartCapture 失败 (0x{hr:X8})。";
                return null;
            }

            var capturer = new WgcWindowCapturer(
                hwnd, Environment.CurrentManagedThreadId, ownsRoInit,
                device, context, dxgiDevice, winrtDevice, item, framePool, session, size);

            // Ownership transferred
            ownsRoInit = false;
            device = context = dxgiDevice = winrtDevice = item = framePool = session = IntPtr.Zero;
            return capturer;
        }
        catch (Exception ex)
        {
            failureReason = $"WGC 初始化异常：{ex.Message}";
            return null;
        }
        finally
        {
            CloseAndRelease(ref session);
            CloseAndRelease(ref framePool);
            MobileScreenStreamService.ComRelease(poolStatics);
            MobileScreenStreamService.ComRelease(item);
            MobileScreenStreamService.ComRelease(itemInterop);
            CloseAndRelease(ref winrtDevice);
            MobileScreenStreamService.ComRelease(inspectableDevice);
            MobileScreenStreamService.ComRelease(dxgiDevice);
            MobileScreenStreamService.ComRelease(context);
            MobileScreenStreamService.ComRelease(device);
            if (ownsRoInit)
            {
                try { RoUninitialize(); } catch { }
            }
        }
    }

    public bool TryGetSourceSize(out int width, out int height)
    {
        if (!_disposed && _poolSize.Width > 0 && _poolSize.Height > 0)
        {
            width = _poolSize.Width;
            height = _poolSize.Height;
            return true;
        }
        if (GetWindowRect(_hwnd, out var rc))
        {
            width = Math.Max(160, rc.Right - rc.Left);
            height = Math.Max(100, rc.Bottom - rc.Top);
            return true;
        }
        width = 1280;
        height = 720;
        return false;
    }

    public bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed)
    {
        changed = false;
        if (_disposed || _framePool == IntPtr.Zero || !IsWindow(_hwnd))
            return false;

        IntPtr latestFrame = DrainLatestFrame();
        if (latestFrame == IntPtr.Zero && !_hasFirstFrame)
        {
            for (int wait = 0; wait < 20 && latestFrame == IntPtr.Zero; wait++)
            {
                Thread.Sleep(10);
                latestFrame = DrainLatestFrame();
            }
        }

        if (latestFrame == IntPtr.Zero)
            return _hasFirstFrame; // true + changed=false when window is static (0 FPS idle); false while awaiting first frame

        IntPtr surface = IntPtr.Zero;
        IntPtr access = IntPtr.Zero;
        IntPtr frameTex = IntPtr.Zero;
        try
        {
            SizeInt32 contentSize;
            // IDirect3D11CaptureFrame::get_ContentSize (vtable index 8)
            if (((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)(*(void***)latestFrame)[8])(latestFrame, &contentSize) < 0
                || contentSize.Width <= 0 || contentSize.Height <= 0)
            {
                return _hasFirstFrame;
            }

            if (contentSize.Width != _poolSize.Width || contentSize.Height != _poolSize.Height)
            {
                // IDirect3D11CaptureFramePool::Recreate (vtable index 6)
                int rhr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, int>)(*(void***)_framePool)[6])(
                    _framePool, _winrtDevice, DirectXPixelFormatB8G8R8A8UIntNormalized, FramePoolBufferCount, contentSize);
                if (rhr >= 0)
                    _poolSize = contentSize;
            }

            // IDirect3D11CaptureFrame::get_Surface (vtable index 6)
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)latestFrame)[6])(latestFrame, &surface) < 0
                || surface == IntPtr.Zero)
            {
                return false;
            }

            if (MobileScreenStreamService.ComQueryInterface(surface, IID_IDirect3DDxgiInterfaceAccess, out access) < 0
                || access == IntPtr.Zero)
            {
                return false;
            }

            Guid iidTex = IID_ID3D11Texture2D;
            // IDirect3DDxgiInterfaceAccess::GetInterface (vtable index 3)
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3])(access, &iidTex, &frameTex) < 0
                || frameTex == IntPtr.Zero)
            {
                return false;
            }

            D3D11_TEXTURE2D_DESC desc;
            // ID3D11Texture2D::GetDesc (vtable index 10)
            ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, void>)(*(void***)frameTex)[10])(frameTex, &desc);
            int texW = (int)desc.Width;
            int texH = (int)desc.Height;
            if (texW <= 0 || texH <= 0)
                return false;

            if (!EnsureStagingTexture(texW, texH))
                return false;

            // ID3D11DeviceContext::CopyResource (vtable index 47)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)(*(void***)_context)[47])(_context, _stagingTex, frameTex);

            D3D11_MAPPED_SUBRESOURCE mapped;
            // ID3D11DeviceContext::Map (vtable index 14)
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)(*(void***)_context)[14])(
                _context, _stagingTex, 0, 1 /*READ*/, 0, &mapped) < 0)
            {
                return false;
            }

            try
            {
                int copyW = Math.Clamp(contentSize.Width, 1, texW);
                int copyH = Math.Clamp(contentSize.Height, 1, texH);
                MobileScreenStreamService.ScaleBgraNearestOrBox((byte*)mapped.pData, (int)mapped.RowPitch, copyW, copyH, dstBgra, dstW, dstH);
            }
            finally
            {
                // ID3D11DeviceContext::Unmap (vtable index 15)
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)(*(void***)_context)[15])(_context, _stagingTex, 0);
            }

            _hasFirstFrame = true;
            changed = true;
            return true;
        }
        finally
        {
            MobileScreenStreamService.ComRelease(frameTex);
            MobileScreenStreamService.ComRelease(access);
            MobileScreenStreamService.ComRelease(surface);
            CloseAndRelease(ref latestFrame);
        }
    }

    private IntPtr DrainLatestFrame()
    {
        IntPtr latest = IntPtr.Zero;
        for (int i = 0; i < 4; i++)
        {
            IntPtr next = IntPtr.Zero;
            // IDirect3D11CaptureFramePool::TryGetNextFrame (vtable index 7)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)_framePool)[7])(_framePool, &next);
            if (hr < 0 || next == IntPtr.Zero)
                break;
            CloseAndRelease(ref latest);
            latest = next;
        }
        return latest;
    }

    private bool EnsureStagingTexture(int w, int h)
    {
        if (_stagingTex != IntPtr.Zero && _stagingW == w && _stagingH == h)
            return true;

        MobileScreenStreamService.ComRelease(_stagingTex);
        _stagingTex = IntPtr.Zero;
        _stagingW = _stagingH = 0;

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = DirectXPixelFormatB8G8R8A8UIntNormalized,
            SampleDescCount = 1,
            SampleDescQuality = 0,
            Usage = 3, // D3D11_USAGE_STAGING
            BindFlags = 0,
            CPUAccessFlags = 0x20000, // D3D11_CPU_ACCESS_READ
            MiscFlags = 0
        };

        IntPtr tex = IntPtr.Zero;
        // ID3D11Device::CreateTexture2D (vtable index 5)
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)(*(void***)_device)[5])(_device, &desc, IntPtr.Zero, &tex);
        if (hr < 0 || tex == IntPtr.Zero)
            return false;

        _stagingTex = tex;
        _stagingW = w;
        _stagingH = h;
        return true;
    }

    private static bool IsCaptureSupported()
    {
        if (TryGetActivationFactory(ClassGraphicsCaptureSession, IID_IGraphicsCaptureSessionStatics, out var statics) < 0
            || statics == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            byte supported = 0;
            // IGraphicsCaptureSessionStatics::IsSupported (vtable index 6)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(void***)statics)[6])(statics, &supported);
            return hr >= 0 && supported != 0;
        }
        finally
        {
            MobileScreenStreamService.ComRelease(statics);
        }
    }

    private static bool TryCreateD3D11DeviceForWindow(IntPtr hwnd, out IntPtr device, out IntPtr context)
    {
        device = IntPtr.Zero;
        context = IntPtr.Zero;
        uint[] levels = [0xb100, 0xb000, 0xa100, 0xa000];

        IntPtr adapter = IntPtr.Zero;
        IntPtr output1 = IntPtr.Zero;
        try
        {
            if (GetWindowRect(hwnd, out var rc))
            {
                var bounds = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
                if (True3D.DxgiAdapterSelector.TryOpenCaptureOutput(bounds, out adapter, out output1, out _)
                    && adapter != IntPtr.Zero)
                {
                    fixed (uint* pLevels = levels)
                    {
                        int hr = D3D11CreateDevice(adapter, 0 /*UNKNOWN*/, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/,
                            pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
                        if (hr >= 0 && device != IntPtr.Zero && context != IntPtr.Zero)
                            return true;
                    }
                    MobileScreenStreamService.ComRelease(context);
                    MobileScreenStreamService.ComRelease(device);
                    device = context = IntPtr.Zero;
                }
            }
        }
        catch
        {
            MobileScreenStreamService.ComRelease(context);
            MobileScreenStreamService.ComRelease(device);
            device = context = IntPtr.Zero;
        }
        finally
        {
            MobileScreenStreamService.ComRelease(output1);
            MobileScreenStreamService.ComRelease(adapter);
        }

        // Fallback: default hardware adapter, then WARP
        uint[] drivers = [1 /*HARDWARE*/, 5 /*WARP*/];
        fixed (uint* pLevels = levels)
        {
            foreach (uint driver in drivers)
            {
                int hr = D3D11CreateDevice(IntPtr.Zero, driver, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/,
                    pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
                if (hr >= 0 && device != IntPtr.Zero && context != IntPtr.Zero)
                    return true;
                MobileScreenStreamService.ComRelease(context);
                MobileScreenStreamService.ComRelease(device);
                device = context = IntPtr.Zero;
            }
        }
        return false;
    }

    private static int TryGetActivationFactory(string runtimeClass, Guid iid, out IntPtr factory)
    {
        factory = IntPtr.Zero;
        int hr = WindowsCreateString(runtimeClass, (uint)runtimeClass.Length, out var hstr);
        if (hr < 0) return hr;
        try
        {
            var g = iid;
            return RoGetActivationFactory(hstr, ref g, out factory);
        }
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    private static void CloseAndRelease(ref IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        try
        {
            if (MobileScreenStreamService.ComQueryInterface(obj, IID_IClosable, out var closable) >= 0 && closable != IntPtr.Zero)
            {
                try
                {
                    // IClosable::Close (vtable index 6)
                    ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)closable)[6])(closable);
                }
                finally { MobileScreenStreamService.ComRelease(closable); }
            }
        }
        catch { }
        MobileScreenStreamService.ComRelease(obj);
        obj = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAndRelease(ref _session);
        CloseAndRelease(ref _framePool);
        MobileScreenStreamService.ComRelease(_item); _item = IntPtr.Zero;
        MobileScreenStreamService.ComRelease(_stagingTex); _stagingTex = IntPtr.Zero;
        CloseAndRelease(ref _winrtDevice);
        MobileScreenStreamService.ComRelease(_dxgiDevice); _dxgiDevice = IntPtr.Zero;
        MobileScreenStreamService.ComRelease(_context); _context = IntPtr.Zero;
        MobileScreenStreamService.ComRelease(_device); _device = IntPtr.Zero;
        if (_ownsRoInit && Environment.CurrentManagedThreadId == _initThreadId)
        {
            try { RoUninitialize(); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeInt32 { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleDescCount, SampleDescQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", PreserveSig = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter, uint driverType, IntPtr software, uint flags,
        uint* pFeatureLevels, uint featureLevels, uint sdkVersion,
        out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
