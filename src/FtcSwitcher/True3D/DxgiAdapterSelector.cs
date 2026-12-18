using System.Drawing;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

internal readonly record struct DxgiOutputInfo(
    int OutputIndex,
    string DeviceName,
    Rectangle DesktopCoordinates,
    bool AttachedToDesktop);

internal readonly record struct DxgiAdapterInfo(
    int AdapterIndex,
    string Description,
    uint VendorId,
    uint DeviceId,
    ulong DedicatedVideoMemory,
    bool IsSoftware,
    long Luid,
    IReadOnlyList<DxgiOutputInfo> Outputs);

internal readonly record struct RenderAdapterSelection(
    int AdapterIndex,
    bool IsVirtualOnly,
    bool IsSoftwareFallback,
    string Reason);

internal readonly record struct CaptureTargetSelection(
    int AdapterIndex,
    int OutputIndex,
    Rectangle OutputBounds,
    string Reason);

/// <summary>
/// Separates DXGI render GPU selection from Desktop Duplication capture output selection.
/// IMPORTANT: Only call native enumeration methods inside isolated GPU/stream paths (never on main tray startup)
/// so the main process never loads <c>dxgi.dll</c> or <c>d3d11.dll</c>.
/// </summary>
internal static unsafe class DxgiAdapterSelector
{
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

    /// <summary>
    /// Pure deterministic render adapter selection (unit-testable offline without touching DXGI).
    /// 1. Prefer non-software adapters over software fallback.
    /// 2. Among non-software adapters, prefer dedicated VRAM (&gt; 0) over zero-VRAM virtual adapters,
    ///    ordered by DedicatedVideoMemory descending, then having an active attached output.
    /// 3. If the only non-software candidates have DedicatedVideoMemory == 0 (e.g. remote virtual-only session),
    ///    return the best candidate with <c>IsVirtualOnly = true</c> without blacklisting by name.
    /// </summary>
    public static RenderAdapterSelection SelectRenderAdapter(IReadOnlyList<DxgiAdapterInfo> adapters)
    {
        if (adapters is null || adapters.Count == 0)
            return new RenderAdapterSelection(-1, IsVirtualOnly: false, IsSoftwareFallback: true, "未枚举到任何 DXGI 适配器");

        var hardwareWithVram = adapters
            .Where(a => !a.IsSoftware && a.DedicatedVideoMemory > 0)
            .OrderByDescending(a => a.DedicatedVideoMemory)
            .ThenByDescending(a => HasAttachedOutput(a))
            .ThenBy(a => a.AdapterIndex)
            .ToList();

        if (hardwareWithVram.Count > 0)
        {
            var pick = hardwareWithVram[0];
            return new RenderAdapterSelection(
                pick.AdapterIndex,
                IsVirtualOnly: false,
                IsSoftwareFallback: false,
                $"选中专有显存硬件适配器 #{pick.AdapterIndex} ({pick.Description}, {pick.DedicatedVideoMemory / (1024UL * 1024UL)} MiB)");
        }

        // Review Focus #1: remote session with only zero-VRAM virtual adapter(s)
        var virtualNonSoftware = adapters
            .Where(a => !a.IsSoftware)
            .OrderByDescending(a => HasAttachedOutput(a))
            .ThenByDescending(a => a.Outputs.Count)
            .ThenBy(a => a.AdapterIndex)
            .ToList();

        if (virtualNonSoftware.Count > 0)
        {
            var pick = virtualNonSoftware[0];
            return new RenderAdapterSelection(
                pick.AdapterIndex,
                IsVirtualOnly: true,
                IsSoftwareFallback: false,
                $"无专有显存硬件适配器，保留唯一/首选虚拟适配器 #{pick.AdapterIndex} ({pick.Description}) 供降级静态/兼容路径");
        }

        var sw = adapters.OrderBy(a => a.AdapterIndex).First();
        return new RenderAdapterSelection(
            sw.AdapterIndex,
            IsVirtualOnly: false,
            IsSoftwareFallback: true,
            $"仅检测到软件适配器 #{sw.AdapterIndex} ({sw.Description})");
    }

    /// <summary>
    /// Pure deterministic capture output matcher: selects the attached DXGI output whose
    /// desktop bounds have the largest non-zero intersection area with <paramref name="targetBounds"/>.
    /// Never falls back to an unrelated monitor when there is no intersection.
    /// </summary>
    public static CaptureTargetSelection? SelectCaptureTarget(IReadOnlyList<DxgiAdapterInfo> adapters, Rectangle targetBounds)
    {
        if (adapters is null || adapters.Count == 0 || targetBounds.Width <= 0 || targetBounds.Height <= 0)
            return null;

        long bestArea = 0;
        CaptureTargetSelection? best = null;

        foreach (var adapter in adapters)
        {
            foreach (var output in adapter.Outputs)
            {
                if (!output.AttachedToDesktop) continue;
                var inter = Rectangle.Intersect(output.DesktopCoordinates, targetBounds);
                if (inter.Width <= 0 || inter.Height <= 0) continue;

                long area = (long)inter.Width * inter.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = new CaptureTargetSelection(
                        adapter.AdapterIndex,
                        output.OutputIndex,
                        output.DesktopCoordinates,
                        $"匹配适配器 #{adapter.AdapterIndex} ({adapter.Description}) 输出 #{output.OutputIndex} ({output.DeviceName})，交集面积 {area}");
                }
            }
        }

        return best;
    }

    public static IReadOnlyList<DxgiAdapterInfo> EnumerateAdapters()
    {
        var list = new List<DxgiAdapterInfo>();
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iidFactory1 = D3D11Native.IID_IDXGIFactory1;
            int hr = D3D11Native.CreateDXGIFactory1(ref iidFactory1, out factory);
            if (hr < 0 || factory == IntPtr.Zero) return list;

            for (uint idx = 0; idx < 32; idx++)
            {
                IntPtr adapter = IntPtr.Zero;
                // IDXGIFactory1::EnumAdapters1 (vtable index 12)
                int ahr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)factory)[12])(factory, idx, &adapter);
                if (ahr < 0 || adapter == IntPtr.Zero) break;

                try
                {
                    var info = ReadAdapterInfo((int)idx, adapter);
                    list.Add(info);
                }
                finally
                {
                    D3D11Native.SafeRelease(ref adapter);
                }
            }
        }
        catch { }
        finally
        {
            D3D11Native.SafeRelease(ref factory);
        }
        return list;
    }

    public static bool TryOpenRenderAdapter(
        out IntPtr adapterOut,
        out DxgiAdapterInfo infoOut,
        out RenderAdapterSelection selectionOut)
    {
        adapterOut = IntPtr.Zero;
        infoOut = default;
        selectionOut = new RenderAdapterSelection(-1, false, true, "未初始化");

        IntPtr factory = IntPtr.Zero;
        var opened = new List<(IntPtr Ptr, DxgiAdapterInfo Info)>();
        try
        {
            Guid iidFactory1 = D3D11Native.IID_IDXGIFactory1;
            int hr = D3D11Native.CreateDXGIFactory1(ref iidFactory1, out factory);
            if (hr < 0 || factory == IntPtr.Zero)
            {
                selectionOut = new RenderAdapterSelection(-1, false, true, $"CreateDXGIFactory1 失败 (0x{hr:X8})");
                return false;
            }

            for (uint idx = 0; idx < 32; idx++)
            {
                IntPtr adapter = IntPtr.Zero;
                int ahr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)factory)[12])(factory, idx, &adapter);
                if (ahr < 0 || adapter == IntPtr.Zero) break;
                opened.Add((adapter, ReadAdapterInfo((int)idx, adapter)));
            }

            if (opened.Count == 0)
            {
                selectionOut = new RenderAdapterSelection(-1, false, true, "未枚举到 DXGI 适配器");
                return false;
            }

            selectionOut = SelectRenderAdapter(opened.Select(x => x.Info).ToList());
            if (selectionOut.AdapterIndex < 0 || selectionOut.AdapterIndex >= opened.Count)
                return false;

            var chosen = opened[selectionOut.AdapterIndex];
            adapterOut = chosen.Ptr;
            infoOut = chosen.Info;
            opened[selectionOut.AdapterIndex] = (IntPtr.Zero, chosen.Info);
            return adapterOut != IntPtr.Zero;
        }
        catch (Exception ex)
        {
            selectionOut = new RenderAdapterSelection(-1, false, true, $"枚举渲染适配器异常：{ex.Message}");
            D3D11Native.SafeRelease(ref adapterOut);
            return false;
        }
        finally
        {
            for (int i = 0; i < opened.Count; i++)
            {
                IntPtr p = opened[i].Ptr;
                D3D11Native.SafeRelease(ref p);
            }
            D3D11Native.SafeRelease(ref factory);
        }
    }

    public static bool TryOpenCaptureOutput(
        Rectangle targetBounds,
        out IntPtr adapterOut,
        out IntPtr output1Out,
        out Rectangle outputBoundsOut)
    {
        adapterOut = IntPtr.Zero;
        output1Out = IntPtr.Zero;
        outputBoundsOut = Rectangle.Empty;

        IntPtr factory = IntPtr.Zero;
        IntPtr chosenAdapter = IntPtr.Zero;
        IntPtr output = IntPtr.Zero;
        try
        {
            Guid iidFactory1 = D3D11Native.IID_IDXGIFactory1;
            if (D3D11Native.CreateDXGIFactory1(ref iidFactory1, out factory) < 0 || factory == IntPtr.Zero)
                return false;

            var infos = new List<DxgiAdapterInfo>();
            for (uint idx = 0; idx < 32; idx++)
            {
                IntPtr adapter = IntPtr.Zero;
                int ahr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)factory)[12])(factory, idx, &adapter);
                if (ahr < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    infos.Add(ReadAdapterInfo((int)idx, adapter));
                }
                finally
                {
                    D3D11Native.SafeRelease(ref adapter);
                }
            }

            var target = SelectCaptureTarget(infos, targetBounds);
            if (target is null)
                return false;

            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)factory)[12])(factory, (uint)target.Value.AdapterIndex, &chosenAdapter) < 0
                || chosenAdapter == IntPtr.Zero)
                return false;

            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)chosenAdapter)[7])(chosenAdapter, (uint)target.Value.OutputIndex, &output) < 0
                || output == IntPtr.Zero)
                return false;

            if (D3D11Native.QueryInterface(output, D3D11Native.IID_IDXGIOutput1, out output1Out) < 0 || output1Out == IntPtr.Zero)
                return false;

            adapterOut = chosenAdapter;
            chosenAdapter = IntPtr.Zero;
            outputBoundsOut = target.Value.OutputBounds;
            return true;
        }
        catch
        {
            D3D11Native.SafeRelease(ref output1Out);
            D3D11Native.SafeRelease(ref adapterOut);
            return false;
        }
        finally
        {
            D3D11Native.SafeRelease(ref output);
            D3D11Native.SafeRelease(ref chosenAdapter);
            D3D11Native.SafeRelease(ref factory);
        }
    }

    public static bool TryGetAdapterLuid(IntPtr adapter, out long luid)
    {
        luid = 0;
        if (adapter == IntPtr.Zero) return false;
        IntPtr adapter1 = IntPtr.Zero;
        try
        {
            if (D3D11Native.QueryInterface(adapter, D3D11Native.IID_IDXGIAdapter1, out adapter1) < 0 || adapter1 == IntPtr.Zero)
                return false;
            D3D11Native.DXGI_ADAPTER_DESC1 desc;
            // IDXGIAdapter1::GetDesc1 (vtable index 10)
            if (((delegate* unmanaged[Stdcall]<IntPtr, D3D11Native.DXGI_ADAPTER_DESC1*, int>)(*(void***)adapter1)[10])(adapter1, &desc) < 0)
                return false;
            luid = PackLuid(desc.AdapterLuidLowPart, desc.AdapterLuidHighPart);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            D3D11Native.SafeRelease(ref adapter1);
        }
    }

    private static DxgiAdapterInfo ReadAdapterInfo(int adapterIndex, IntPtr adapter1)
    {
        D3D11Native.DXGI_ADAPTER_DESC1 desc;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Native.DXGI_ADAPTER_DESC1*, int>)(*(void***)adapter1)[10])(adapter1, &desc);
        string name = hr >= 0 ? ReadFixedString(desc.Description, 128) : $"Adapter#{adapterIndex}";
        bool isSoftware = hr >= 0 && ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0);
        long luid = hr >= 0 ? PackLuid(desc.AdapterLuidLowPart, desc.AdapterLuidHighPart) : 0;

        var outputs = new List<DxgiOutputInfo>();
        for (uint oIdx = 0; oIdx < 16; oIdx++)
        {
            IntPtr output = IntPtr.Zero;
            // IDXGIAdapter::EnumOutputs (vtable index 7)
            int ohr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)adapter1)[7])(adapter1, oIdx, &output);
            if (ohr < 0 || output == IntPtr.Zero) break;
            try
            {
                D3D11Native.DXGI_OUTPUT_DESC oDesc;
                // IDXGIOutput::GetDesc (vtable index 7)
                if (((delegate* unmanaged[Stdcall]<IntPtr, D3D11Native.DXGI_OUTPUT_DESC*, int>)(*(void***)output)[7])(output, &oDesc) >= 0)
                {
                    var rc = Rectangle.FromLTRB(oDesc.Left, oDesc.Top, oDesc.Right, oDesc.Bottom);
                    outputs.Add(new DxgiOutputInfo(
                        (int)oIdx,
                        ReadFixedString(oDesc.DeviceName, 32),
                        rc,
                        oDesc.AttachedToDesktop != 0));
                }
            }
            finally
            {
                D3D11Native.SafeRelease(ref output);
            }
        }

        return new DxgiAdapterInfo(
            adapterIndex,
            name,
            hr >= 0 ? desc.VendorId : 0,
            hr >= 0 ? desc.DeviceId : 0,
            hr >= 0 ? (ulong)desc.DedicatedVideoMemory : 0UL,
            isSoftware,
            luid,
            outputs);
    }

    private static bool HasAttachedOutput(DxgiAdapterInfo a)
    {
        for (int i = 0; i < a.Outputs.Count; i++)
            if (a.Outputs[i].AttachedToDesktop) return true;
        return false;
    }

    private static long PackLuid(uint low, int high) => ((long)high << 32) | low;

    private static string ReadFixedString(char* buffer, int maxLen)
    {
        int len = 0;
        while (len < maxLen && buffer[len] != '\0') len++;
        return new string(buffer, 0, len).Trim();
    }
}
