using System.Runtime.InteropServices;

namespace FtcSwitcher.StageHost;

/// <summary>
/// Minimal DirectComposition visual-tree host for <c>CoreWebView2CompositionController</c> (P-08 #6 / T-08).
/// Strictly scoped to the isolated <c>FtcSwitcher.StageHost</c> child process; never referenced by the main tray process.
/// </summary>
internal sealed unsafe class DirectCompositionHost : IDisposable
{
    private static readonly Guid IID_IDCompositionDevice = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3");

    [DllImport("dcomp.dll", ExactSpelling = true)]
    private static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr dcompositionDevice);

    private IntPtr _device;
    private IntPtr _target;
    private IntPtr _rootVisual;
    private bool _disposed;

    private DirectCompositionHost(IntPtr device, IntPtr target, IntPtr rootVisual)
    {
        _device = device;
        _target = target;
        _rootVisual = rootVisual;
    }

    public static bool TryCreate(IntPtr hwnd, out DirectCompositionHost? host, out string? error)
    {
        host = null;
        error = null;
        IntPtr device = IntPtr.Zero;
        IntPtr target = IntPtr.Zero;
        IntPtr visual = IntPtr.Zero;
        try
        {
            Guid iid = IID_IDCompositionDevice;
            int hr = DCompositionCreateDevice(IntPtr.Zero, ref iid, out device);
            if (hr < 0 || device == IntPtr.Zero)
            {
                error = $"DCompositionCreateDevice failed (HR=0x{hr:X8})";
                return false;
            }

            // IDCompositionDevice::CreateTargetForHwnd (vtable index 6)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(void***)device)[6])(device, hwnd, 1, &target);
            if (hr < 0 || target == IntPtr.Zero)
            {
                error = $"IDCompositionDevice.CreateTargetForHwnd failed (HR=0x{hr:X8})";
                ReleaseAll(ref visual, ref target, ref device);
                return false;
            }

            // IDCompositionDevice::CreateVisual (vtable index 7)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)device)[7])(device, &visual);
            if (hr < 0 || visual == IntPtr.Zero)
            {
                error = $"IDCompositionDevice.CreateVisual failed (HR=0x{hr:X8})";
                ReleaseAll(ref visual, ref target, ref device);
                return false;
            }

            // IDCompositionTarget::SetRoot (vtable index 3)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)target)[3])(target, visual);
            if (hr < 0)
            {
                error = $"IDCompositionTarget.SetRoot failed (HR=0x{hr:X8})";
                ReleaseAll(ref visual, ref target, ref device);
                return false;
            }

            // IDCompositionDevice::Commit (vtable index 3)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)device)[3])(device);
            if (hr < 0)
            {
                error = $"IDCompositionDevice.Commit failed (HR=0x{hr:X8})";
                ReleaseAll(ref visual, ref target, ref device);
                return false;
            }

            host = new DirectCompositionHost(device, target, visual);
            return true;
        }
        catch (Exception ex)
        {
            error = $"DirectComposition init exception: {ex.Message}";
            ReleaseAll(ref visual, ref target, ref device);
            return false;
        }
    }

    public object GetRootVisualObject()
    {
        if (_disposed || _rootVisual == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(DirectCompositionHost));
        return Marshal.GetObjectForIUnknown(_rootVisual);
    }

    public void Commit()
    {
        if (_disposed || _device == IntPtr.Zero) return;
        _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)_device)[3])(_device);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseAll(ref _rootVisual, ref _target, ref _device);
    }

    private static void ReleaseAll(ref IntPtr visual, ref IntPtr target, ref IntPtr device)
    {
        if (target != IntPtr.Zero)
        {
            try { _ = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)target)[3])(target, IntPtr.Zero); } catch { }
        }
        if (device != IntPtr.Zero)
        {
            try { _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)device)[3])(device); } catch { }
        }
        if (visual != IntPtr.Zero) { try { Marshal.Release(visual); } catch { } visual = IntPtr.Zero; }
        if (target != IntPtr.Zero) { try { Marshal.Release(target); } catch { } target = IntPtr.Zero; }
        if (device != IntPtr.Zero) { try { Marshal.Release(device); } catch { } device = IntPtr.Zero; }
    }
}
