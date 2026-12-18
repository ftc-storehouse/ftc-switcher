using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FtcSwitcher.True3D;

/// <summary>
/// Pure native zero-NuGet Windows Direct3D 11 + DXGI + DirectComposition + D3DCompile bindings.
/// IMPORTANT: This class MUST ONLY be touched inside the isolated `--gpu-3d-host` child process
/// (or explicit GPU tests) so the main tray process NEVER loads d3d11.dll / GPU vendor drivers!
/// </summary>
internal static unsafe class D3D11Native
{
    public static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid IID_IDXGIDevice3 = new("6007896c-3244-4afd-bf18-a6d3beda5023");
    public static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    public static readonly Guid IID_IDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    public static readonly Guid IID_IDXGIAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    public static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    public static readonly Guid IID_IDXGISwapChain2 = new("a8be2ac4-199f-4946-b331-79599fb98de7");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid IID_IDCompositionDevice = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3");

    // DXGI Formats
    public const uint DXGI_FORMAT_UNKNOWN = 0;
    public const uint DXGI_FORMAT_R32G32B32A32_FLOAT = 2;
    public const uint DXGI_FORMAT_R32G32B32A32_UINT = 3;
    public const uint DXGI_FORMAT_R32G32B32_FLOAT = 6;
    public const uint DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    public const uint DXGI_FORMAT_R32G32_FLOAT = 16;
    public const uint DXGI_FORMAT_R8G8B8A8_UNORM = 28;
    public const uint DXGI_FORMAT_R32_TYPELESS = 39;
    public const uint DXGI_FORMAT_D32_FLOAT = 40;
    public const uint DXGI_FORMAT_R32_FLOAT = 41;
    public const uint DXGI_FORMAT_R32_UINT = 42;
    public const uint DXGI_FORMAT_R16_UINT = 57;
    public const uint DXGI_FORMAT_R8_UNORM = 61;
    public const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    public const uint D3D11_INPUT_PER_VERTEX_DATA = 0;
    public const uint D3D11_INPUT_PER_INSTANCE_DATA = 1;

    // D3D11 Usage & BindFlags
    public const uint D3D11_USAGE_DEFAULT = 0;
    public const uint D3D11_USAGE_IMMUTABLE = 1;
    public const uint D3D11_USAGE_DYNAMIC = 2;
    public const uint D3D11_USAGE_STAGING = 3;

    public const uint D3D11_BIND_VERTEX_BUFFER = 0x1;
    public const uint D3D11_BIND_INDEX_BUFFER = 0x2;
    public const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    public const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    public const uint D3D11_BIND_RENDER_TARGET = 0x20;
    public const uint D3D11_BIND_DEPTH_STENCIL = 0x40;

    public const uint D3D11_CPU_ACCESS_WRITE = 0x10000;
    public const uint D3D11_CPU_ACCESS_READ = 0x20000;

    public const uint D3D11_MAP_READ = 1;
    public const uint D3D11_MAP_WRITE_DISCARD = 4;

    public const uint D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST = 4;
    public const uint D3D11_CLEAR_DEPTH = 0x1;

    public const uint D3D11_SRV_DIMENSION_TEXTURE2D = 4;
    public const uint D3D11_SRV_DIMENSION_TEXTURE2DMS = 6;
    public const uint D3D11_DSV_DIMENSION_TEXTURE2D = 3;
    public const uint D3D11_DSV_DIMENSION_TEXTURE2DMS = 5;

    // Comparison functions
    public const uint D3D11_COMPARISON_LESS = 2;
    public const uint D3D11_COMPARISON_LESS_EQUAL = 4;
    public const uint D3D11_COMPARISON_ALWAYS = 8;

    // Cull / Fill modes
    public const uint D3D11_FILL_WIREFRAME = 2;
    public const uint D3D11_FILL_SOLID = 3;
    public const uint D3D11_CULL_NONE = 1;
    public const uint D3D11_CULL_FRONT = 2;
    public const uint D3D11_CULL_BACK = 3;

    // Blend factors / ops
    public const uint D3D11_BLEND_ZERO = 1;
    public const uint D3D11_BLEND_ONE = 2;
    public const uint D3D11_BLEND_SRC_ALPHA = 5;
    public const uint D3D11_BLEND_INV_SRC_ALPHA = 6;
    public const uint D3D11_BLEND_OP_ADD = 1;

    // Sampler filters / address modes
    public const uint D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    public const uint D3D11_FILTER_COMPARISON_MIN_MAG_LINEAR_MIP_POINT = 0x94;
    public const uint D3D11_TEXTURE_ADDRESS_WRAP = 1;
    public const uint D3D11_TEXTURE_ADDRESS_CLAMP = 3;
    public const uint D3D11_TEXTURE_ADDRESS_BORDER = 4;

    // DXGI SwapChain flags
    public const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    public const uint DXGI_SCALING_STRETCH = 0;
    public const uint DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL = 3;
    public const uint DXGI_SWAP_EFFECT_FLIP_DISCARD = 4;
    public const uint DXGI_ALPHA_MODE_PREMULTIPLIED = 1;
    public const uint DXGI_ALPHA_MODE_IGNORE = 3;
    public const uint DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObjectEx(IntPtr hHandle, uint dwMilliseconds, [MarshalAs(UnmanagedType.Bool)] bool bAlertable);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    public static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint AdapterLuidLowPart;
        public int AdapterLuidHighPart;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DXGI_OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    public static extern int D3D11CreateDevice(
        IntPtr pAdapter, uint driverType, IntPtr software, uint flags,
        uint* pFeatureLevels, uint featureLevels, uint sdkVersion,
        out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    public static extern int D3DCompile(
        byte* pSrcData, nuint srcDataSize, byte* pSourceName,
        IntPtr pDefines, IntPtr pInclude, byte* pEntrypoint, byte* pTarget,
        uint flags1, uint flags2, out IntPtr ppCode, out IntPtr ppErrorMsgs);

    [DllImport("dcomp.dll", ExactSpelling = true)]
    public static extern int DCompositionCreateDevice(
        IntPtr dxgiDevice, ref Guid iid, out IntPtr dcompositionDevice);

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
        public uint StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SUBRESOURCE_DATA
    {
        public IntPtr pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleDescCount;
        public uint SampleDescQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SHADER_RESOURCE_VIEW_DESC
    {
        public uint Format;
        public uint ViewDimension;
        public uint MostDetailedMip;
        public uint MipLevels;
        public uint Pad0;
        public uint Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_DEPTH_STENCIL_VIEW_DESC
    {
        public uint Format;
        public uint ViewDimension;
        public uint Flags;
        public uint MipSlice;
        public uint Pad0;
        public uint Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_INPUT_ELEMENT_DESC
    {
        public IntPtr SemanticName;
        public uint SemanticIndex;
        public uint Format;
        public uint InputSlot;
        public uint AlignedByteOffset;
        public uint InputSlotClass;
        public uint InstanceDataStepRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_VIEWPORT
    {
        public float TopLeftX;
        public float TopLeftY;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_RENDER_TARGET_BLEND_DESC
    {
        public int BlendEnable;
        public uint SrcBlend;
        public uint DestBlend;
        public uint BlendOp;
        public uint SrcBlendAlpha;
        public uint DestBlendAlpha;
        public uint BlendOpAlpha;
        public byte RenderTargetWriteMask;
        public byte Pad0, Pad1, Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BLEND_DESC
    {
        public int AlphaToCoverageEnable;
        public int IndependentBlendEnable;
        public D3D11_RENDER_TARGET_BLEND_DESC RT0;
        public D3D11_RENDER_TARGET_BLEND_DESC RT1;
        public D3D11_RENDER_TARGET_BLEND_DESC RT2;
        public D3D11_RENDER_TARGET_BLEND_DESC RT3;
        public D3D11_RENDER_TARGET_BLEND_DESC RT4;
        public D3D11_RENDER_TARGET_BLEND_DESC RT5;
        public D3D11_RENDER_TARGET_BLEND_DESC RT6;
        public D3D11_RENDER_TARGET_BLEND_DESC RT7;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_DEPTH_STENCILOP_DESC
    {
        public uint StencilFailOp;
        public uint StencilDepthFailOp;
        public uint StencilPassOp;
        public uint StencilFunc;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_DEPTH_STENCIL_DESC
    {
        public int DepthEnable;
        public uint DepthWriteMask;
        public uint DepthFunc;
        public int StencilEnable;
        public byte StencilReadMask;
        public byte StencilWriteMask;
        public byte Pad0, Pad1;
        public D3D11_DEPTH_STENCILOP_DESC FrontFace;
        public D3D11_DEPTH_STENCILOP_DESC BackFace;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_RASTERIZER_DESC
    {
        public uint FillMode;
        public uint CullMode;
        public int FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp;
        public float SlopeScaledDepthBias;
        public int DepthClipEnable;
        public int ScissorEnable;
        public int MultisampleEnable;
        public int AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SAMPLER_DESC
    {
        public uint Filter;
        public uint AddressU;
        public uint AddressV;
        public uint AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public uint ComparisonFunc;
        public float BorderR, BorderG, BorderB, BorderA;
        public float MinLOD;
        public float MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SWAP_CHAIN_DESC1
    {
        public uint Width;
        public uint Height;
        public uint Format;
        public int Stereo;
        public uint SampleDescCount;
        public uint SampleDescQuality;
        public uint BufferUsage;
        public uint BufferCount;
        public uint Scaling;
        public uint SwapEffect;
        public uint AlphaMode;
        public uint Flags;
    }

    // ==================== COM Helpers ====================

    public static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)ptr)[2])(ptr);
            ptr = IntPtr.Zero;
        }
    }

    public static int QueryInterface(IntPtr unk, Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (unk == IntPtr.Zero) return unchecked((int)0x80004003);
        IntPtr tmp = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)unk)[0])(unk, &iid, &tmp);
        result = tmp;
        return hr;
    }

    public static void ThrowIfFailed(int hr, string op)
    {
        if (hr < 0) throw new COMException($"{op} failed (0x{hr:X8})", hr);
    }

    private static readonly ConcurrentDictionary<string, byte[]> ShaderBytecodeCache = new(StringComparer.Ordinal);

    public static void ClearMemoryBytecodeCache() => ShaderBytecodeCache.Clear();

    public static byte[] GetOrCompileShaderBytecode(string hlsl, string entryPoint, string target)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{entryPoint}|{target}|{hlsl}")))[..16];
        string key = $"{entryPoint}_{target}_{hash}";
        if (ShaderBytecodeCache.TryGetValue(key, out var cached))
            return cached;

        // Check persistent local disk cache so cold launches skip 280ms D3DCompile!
        string? cacheFile = null;
        try
        {
            var dir = Path.Combine(SwitcherSettings.GetAppDataRoot(), "cache", "dxbc");
            Directory.CreateDirectory(dir);
            cacheFile = Path.Combine(dir, key + ".dxbc");
            if (File.Exists(cacheFile))
            {
                var diskBytes = File.ReadAllBytes(cacheFile);
                if (diskBytes.Length >= 32 && diskBytes[0] == (byte)'D' && diskBytes[1] == (byte)'X' && diskBytes[2] == (byte)'B' && diskBytes[3] == (byte)'C')
                {
                    ShaderBytecodeCache[key] = diskBytes;
                    return diskBytes;
                }
            }
        }
        catch { }

        IntPtr blob = CompileShader(hlsl, entryPoint, target);
        try
        {
            IntPtr ptr = BlobGetPointer(blob);
            int len = (int)BlobGetSize(blob);
            var bytes = new byte[len];
            Marshal.Copy(ptr, bytes, 0, len);
            ShaderBytecodeCache[key] = bytes;
            if (!string.IsNullOrEmpty(cacheFile))
            {
                try { File.WriteAllBytes(cacheFile, bytes); } catch { }
            }
            return bytes;
        }
        finally
        {
            SafeRelease(ref blob);
        }
    }

    public static IntPtr CreateInputLayoutFromBytes(IntPtr dev, D3D11_INPUT_ELEMENT_DESC* elems, uint count, byte[] vsBytecode)
    {
        IntPtr res = IntPtr.Zero;
        fixed (byte* p = vsBytecode)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_INPUT_ELEMENT_DESC*, uint, IntPtr, nuint, IntPtr*, int>)(*(void***)dev)[11])(
                dev, elems, count, (IntPtr)p, (nuint)vsBytecode.Length, &res);
            ThrowIfFailed(hr, "CreateInputLayout");
        }
        return res;
    }

    public static IntPtr CreateVertexShaderFromBytes(IntPtr dev, byte[] vsBytecode)
    {
        IntPtr res = IntPtr.Zero;
        fixed (byte* p = vsBytecode)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)(*(void***)dev)[12])(
                dev, (IntPtr)p, (nuint)vsBytecode.Length, IntPtr.Zero, &res);
            ThrowIfFailed(hr, "CreateVertexShader");
        }
        return res;
    }

    public static IntPtr CreatePixelShaderFromBytes(IntPtr dev, byte[] psBytecode)
    {
        IntPtr res = IntPtr.Zero;
        fixed (byte* p = psBytecode)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)(*(void***)dev)[15])(
                dev, (IntPtr)p, (nuint)psBytecode.Length, IntPtr.Zero, &res);
            ThrowIfFailed(hr, "CreatePixelShader");
        }
        return res;
    }

    public static IntPtr CompileShader(string hlsl, string entryPoint, string target)
    {
        var srcBytes = Encoding.UTF8.GetBytes(hlsl);
        var entryBytes = Encoding.ASCII.GetBytes(entryPoint + "\0");
        var targetBytes = Encoding.ASCII.GetBytes(target + "\0");
        var nameBytes = Encoding.ASCII.GetBytes("Anime3D.hlsl\0");

        IntPtr code = IntPtr.Zero, err = IntPtr.Zero;
        int hr;
        fixed (byte* pSrc = srcBytes, pEntry = entryBytes, pTarget = targetBytes, pName = nameBytes)
        {
            // D3DCOMPILE_OPTIMIZATION_LEVEL3 = (1 << 15) = 0x8000
            hr = D3DCompile(pSrc, (nuint)srcBytes.Length, pName, IntPtr.Zero, IntPtr.Zero, pEntry, pTarget, 0x8000u, 0, out code, out err);
        }

        if (hr < 0 || code == IntPtr.Zero)
        {
            string msg = "Unknown HLSL compile error";
            if (err != IntPtr.Zero)
            {
                var pErr = BlobGetPointer(err);
                var len = (int)BlobGetSize(err);
                if (pErr != IntPtr.Zero && len > 0)
                    msg = Marshal.PtrToStringUTF8(pErr, len) ?? msg;
                SafeRelease(ref err);
            }
            SafeRelease(ref code);
            throw new InvalidOperationException($"HLSL compile ({entryPoint}/{target}) failed: {msg}");
        }
        SafeRelease(ref err);
        return code;
    }

    public static IntPtr BlobGetPointer(IntPtr blob) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)(*(void***)blob)[3])(blob);

    public static nuint BlobGetSize(IntPtr blob) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)(*(void***)blob)[4])(blob);

    // ==================== ID3D11Device Methods ====================

    public static IntPtr CreateBuffer(IntPtr dev, in D3D11_BUFFER_DESC desc, IntPtr initDataPtr = default)
    {
        D3D11_BUFFER_DESC d = desc;
        D3D11_SUBRESOURCE_DATA sd = new() { pSysMem = initDataPtr };
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, IntPtr*, int>)(*(void***)dev)[3])(
            dev, &d, initDataPtr != IntPtr.Zero ? &sd : null, &res);
        ThrowIfFailed(hr, "CreateBuffer");
        return res;
    }

    public static IntPtr CreateTexture2D(IntPtr dev, in D3D11_TEXTURE2D_DESC desc, IntPtr initData = default, uint rowPitch = 0)
    {
        D3D11_TEXTURE2D_DESC d = desc;
        D3D11_SUBRESOURCE_DATA sd = new() { pSysMem = initData, SysMemPitch = rowPitch };
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, D3D11_SUBRESOURCE_DATA*, IntPtr*, int>)(*(void***)dev)[5])(
            dev, &d, initData != IntPtr.Zero ? &sd : null, &res);
        ThrowIfFailed(hr, "CreateTexture2D");
        return res;
    }

    public static IntPtr CreateShaderResourceView(IntPtr dev, IntPtr tex, D3D11_SHADER_RESOURCE_VIEW_DESC* desc = null)
    {
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D3D11_SHADER_RESOURCE_VIEW_DESC*, IntPtr*, int>)(*(void***)dev)[7])(dev, tex, desc, &res);
        ThrowIfFailed(hr, "CreateShaderResourceView");
        return res;
    }

    public static IntPtr CreateRenderTargetView(IntPtr dev, IntPtr tex)
    {
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)(*(void***)dev)[9])(dev, tex, IntPtr.Zero, &res);
        ThrowIfFailed(hr, "CreateRenderTargetView");
        return res;
    }

    public static IntPtr CreateDepthStencilView(IntPtr dev, IntPtr tex, D3D11_DEPTH_STENCIL_VIEW_DESC* desc = null)
    {
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D3D11_DEPTH_STENCIL_VIEW_DESC*, IntPtr*, int>)(*(void***)dev)[10])(dev, tex, desc, &res);
        ThrowIfFailed(hr, "CreateDepthStencilView");
        return res;
    }

    public static IntPtr CreateInputLayout(IntPtr dev, D3D11_INPUT_ELEMENT_DESC* elems, uint count, IntPtr vsBlob)
    {
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_INPUT_ELEMENT_DESC*, uint, IntPtr, nuint, IntPtr*, int>)(*(void***)dev)[11])(
            dev, elems, count, BlobGetPointer(vsBlob), BlobGetSize(vsBlob), &res);
        ThrowIfFailed(hr, "CreateInputLayout");
        return res;
    }

    public static IntPtr CreateVertexShader(IntPtr dev, IntPtr vsBlob)
    {
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)(*(void***)dev)[12])(
            dev, BlobGetPointer(vsBlob), BlobGetSize(vsBlob), IntPtr.Zero, &res);
        ThrowIfFailed(hr, "CreateVertexShader");
        return res;
    }

    public static IntPtr CreatePixelShader(IntPtr dev, IntPtr psBlob)
    {
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)(*(void***)dev)[15])(
            dev, BlobGetPointer(psBlob), BlobGetSize(psBlob), IntPtr.Zero, &res);
        ThrowIfFailed(hr, "CreatePixelShader");
        return res;
    }

    public static IntPtr CreateBlendState(IntPtr dev, in D3D11_BLEND_DESC desc)
    {
        D3D11_BLEND_DESC d = desc;
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_BLEND_DESC*, IntPtr*, int>)(*(void***)dev)[20])(dev, &d, &res);
        ThrowIfFailed(hr, "CreateBlendState");
        return res;
    }

    public static IntPtr CreateDepthStencilState(IntPtr dev, in D3D11_DEPTH_STENCIL_DESC desc)
    {
        D3D11_DEPTH_STENCIL_DESC d = desc;
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_DEPTH_STENCIL_DESC*, IntPtr*, int>)(*(void***)dev)[21])(dev, &d, &res);
        ThrowIfFailed(hr, "CreateDepthStencilState");
        return res;
    }

    public static IntPtr CreateRasterizerState(IntPtr dev, in D3D11_RASTERIZER_DESC desc)
    {
        D3D11_RASTERIZER_DESC d = desc;
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_RASTERIZER_DESC*, IntPtr*, int>)(*(void***)dev)[22])(dev, &d, &res);
        ThrowIfFailed(hr, "CreateRasterizerState");
        return res;
    }

    public static IntPtr CreateSamplerState(IntPtr dev, in D3D11_SAMPLER_DESC desc)
    {
        D3D11_SAMPLER_DESC d = desc;
        IntPtr res = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_SAMPLER_DESC*, IntPtr*, int>)(*(void***)dev)[23])(dev, &d, &res);
        ThrowIfFailed(hr, "CreateSamplerState");
        return res;
    }

    public static uint CheckMultisampleQualityLevels(IntPtr dev, uint format, uint sampleCount)
    {
        uint levels = 0;
        // ID3D11Device::CheckMultisampleQualityLevels = vtable index 30 (29 is CheckFormatSupport)
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, int>)(*(void***)dev)[30])(dev, format, sampleCount, &levels);
        return hr >= 0 ? levels : 0u;
    }

    // ==================== ID3D11DeviceContext Methods ====================

    public static void VSSetConstantBuffers(IntPtr ctx, uint slot, IntPtr buf) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)(*(void***)ctx)[7])(ctx, slot, 1, &buf);

    public static void PSSetShaderResources(IntPtr ctx, uint slot, IntPtr srv) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)(*(void***)ctx)[8])(ctx, slot, 1, &srv);

    public static void PSSetShaderResources(IntPtr ctx, uint slot, uint count, IntPtr* srvs) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)(*(void***)ctx)[8])(ctx, slot, count, srvs);

    public static void PSSetShader(IntPtr ctx, IntPtr ps) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)(*(void***)ctx)[9])(ctx, ps, IntPtr.Zero, 0);

    public static void PSSetSamplers(IntPtr ctx, uint slot, IntPtr smp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)(*(void***)ctx)[10])(ctx, slot, 1, &smp);

    public static void VSSetShader(IntPtr ctx, IntPtr vs) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)(*(void***)ctx)[11])(ctx, vs, IntPtr.Zero, 0);

    public static void DrawIndexed(IntPtr ctx, uint indexCount, uint startIdx = 0, int baseVert = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int, void>)(*(void***)ctx)[12])(ctx, indexCount, startIdx, baseVert);

    public static void Draw(IntPtr ctx, uint vertCount, uint startVert = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)(*(void***)ctx)[13])(ctx, vertCount, startVert);

    public static void DrawInstanced(IntPtr ctx, uint vertCountPerInstance, uint instanceCount, uint startVert = 0, uint startInstance = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)(*(void***)ctx)[21])(ctx, vertCountPerInstance, instanceCount, startVert, startInstance);

    public static void DrawIndexedInstanced(IntPtr ctx, uint idxCountPerInstance, uint instanceCount, uint startIdx = 0, int baseVert = 0, uint startInstance = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, int, uint, void>)(*(void***)ctx)[20])(ctx, idxCountPerInstance, instanceCount, startIdx, baseVert, startInstance);

    public static void VSSetShaderResources(IntPtr ctx, uint slot, IntPtr srv) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)(*(void***)ctx)[25])(ctx, slot, 1, &srv);

    public static void IASetVertexBuffers(IntPtr ctx, uint startSlot, uint numBuffers, IntPtr* vbs, uint* strides, uint* offsets) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, uint*, void>)(*(void***)ctx)[18])(ctx, startSlot, numBuffers, vbs, strides, offsets);

    public static int Map(IntPtr ctx, IntPtr res, uint sub, uint mapType, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        D3D11_MAPPED_SUBRESOURCE m;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)(*(void***)ctx)[14])(ctx, res, sub, mapType, 0, &m);
        mapped = m;
        return hr;
    }

    public static void Unmap(IntPtr ctx, IntPtr res, uint sub = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)(*(void***)ctx)[15])(ctx, res, sub);

    public static void PSSetConstantBuffers(IntPtr ctx, uint slot, IntPtr buf) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)(*(void***)ctx)[16])(ctx, slot, 1, &buf);

    public static void IASetInputLayout(IntPtr ctx, IntPtr layout) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)(*(void***)ctx)[17])(ctx, layout);

    public static void IASetVertexBuffer(IntPtr ctx, IntPtr vb, uint stride, uint offset = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, uint*, void>)(*(void***)ctx)[18])(ctx, 0, 1, &vb, &stride, &offset);

    public static void IASetIndexBuffer(IntPtr ctx, IntPtr ib, uint format = DXGI_FORMAT_R32_UINT, uint offset = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, void>)(*(void***)ctx)[19])(ctx, ib, format, offset);

    public static void IASetPrimitiveTopology(IntPtr ctx, uint topo = D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)(*(void***)ctx)[24])(ctx, topo);

    public static void OMSetRenderTargets(IntPtr ctx, IntPtr rtv, IntPtr dsv)
    {
        if (rtv == IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)(*(void***)ctx)[33])(ctx, 0, null, dsv);
        else
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)(*(void***)ctx)[33])(ctx, 1, &rtv, dsv);
    }

    public static void OMSetBlendState(IntPtr ctx, IntPtr blend, uint sampleMask = 0xFFFFFFFF)
    {
        float* factor = stackalloc float[4] { 0f, 0f, 0f, 0f };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)(*(void***)ctx)[35])(ctx, blend, factor, sampleMask);
    }

    public static void OMSetDepthStencilState(IntPtr ctx, IntPtr dss, uint stencilRef = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)(*(void***)ctx)[36])(ctx, dss, stencilRef);

    public static void RSSetState(IntPtr ctx, IntPtr rs) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)(*(void***)ctx)[43])(ctx, rs);

    public static void RSSetViewport(IntPtr ctx, float w, float h, float x = 0f, float y = 0f)
    {
        D3D11_VIEWPORT vp = new() { TopLeftX = x, TopLeftY = y, Width = w, Height = h, MinDepth = 0f, MaxDepth = 1f };
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11_VIEWPORT*, void>)(*(void***)ctx)[44])(ctx, 1, &vp);
    }

    public static void CopyResource(IntPtr ctx, IntPtr dst, IntPtr src) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)(*(void***)ctx)[47])(ctx, dst, src);

    public static void UpdateSubresource(IntPtr ctx, IntPtr dst, IntPtr srcData, uint rowPitch = 0, uint depthPitch = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr, uint, uint, void>)(*(void***)ctx)[48])(ctx, dst, 0, IntPtr.Zero, srcData, rowPitch, depthPitch);

    public static void ClearRenderTargetView(IntPtr ctx, IntPtr rtv, float r, float g, float b, float a)
    {
        float* col = stackalloc float[4] { r, g, b, a };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)(*(void***)ctx)[50])(ctx, rtv, col);
    }

    public static void ClearDepthStencilView(IntPtr ctx, IntPtr dsv, float depth = 1f) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, float, byte, void>)(*(void***)ctx)[53])(ctx, dsv, D3D11_CLEAR_DEPTH, depth, 0);

    public static void ResolveSubresource(IntPtr ctx, IntPtr dst, IntPtr src, uint format) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, uint, uint, void>)(*(void***)ctx)[57])(ctx, dst, 0, src, 0, format);

    public static void Flush(IntPtr ctx) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)(*(void***)ctx)[111])(ctx);

    // ==================== DXGI + DirectComposition Methods ====================

    public static void TrimDxgiDevice(IntPtr device)
    {
        if (device == IntPtr.Zero) return;
        IntPtr dxgi3 = IntPtr.Zero;
        try
        {
            if (QueryInterface(device, IID_IDXGIDevice3, out dxgi3) >= 0 && dxgi3 != IntPtr.Zero)
            {
                // IDXGIDevice3::Trim (vtable slot 17): releases temporary D3D11/DXGI staging heaps back to OS
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)(*(void***)dxgi3)[17])(dxgi3);
            }
        }
        catch { }
        finally
        {
            SafeRelease(ref dxgi3);
        }
    }

    public static IntPtr CreateSwapChainForComposition(
        IntPtr dev, uint width, uint height,
        out IntPtr dxgiDeviceOut, out IntPtr frameLatencyWaitableOut, out uint appliedFlagsOut)
    {
        dxgiDeviceOut = IntPtr.Zero;
        frameLatencyWaitableOut = IntPtr.Zero;
        appliedFlagsOut = 0;
        IntPtr adapter = IntPtr.Zero, factory = IntPtr.Zero, sc = IntPtr.Zero;
        try
        {
            ThrowIfFailed(QueryInterface(dev, IID_IDXGIDevice, out dxgiDeviceOut), "QI IDXGIDevice");
            ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)dxgiDeviceOut)[7])(dxgiDeviceOut, &adapter), "GetAdapter");
            Guid fid = IID_IDXGIFactory2;
            ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)adapter)[6])(adapter, &fid, &factory), "GetParent IDXGIFactory2");

            // Triple-buffered FLIP_DISCARD + Frame Latency Waitable Object (max latency = 1 -> 1-frame ultra-low input lag!)
            var desc = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = Math.Max(1u, width),
                Height = Math.Max(1u, height),
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                Stereo = 0,
                SampleDescCount = 1,
                SampleDescQuality = 0,
                BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD,
                AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED,
                Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT
            };

            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, DXGI_SWAP_CHAIN_DESC1*, IntPtr, IntPtr*, int>)(*(void***)factory)[24])(factory, dev, &desc, IntPtr.Zero, &sc);
            if (hr < 0 || sc == IntPtr.Zero)
            {
                // Fallback to FLIP_SEQUENTIAL without waitable flag on older systems
                desc.BufferCount = 2;
                desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
                desc.Flags = 0;
                ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, DXGI_SWAP_CHAIN_DESC1*, IntPtr, IntPtr*, int>)(*(void***)factory)[24])(factory, dev, &desc, IntPtr.Zero, &sc), "CreateSwapChainForComposition");
            }
            appliedFlagsOut = desc.Flags;

            if ((appliedFlagsOut & DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT) != 0)
            {
                if (QueryInterface(sc, IID_IDXGISwapChain2, out var sc2) >= 0 && sc2 != IntPtr.Zero)
                {
                    try
                    {
                        // IDXGISwapChain2::SetMaximumFrameLatency (vtable index 31) -> 1 frame max latency!
                        _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)(*(void***)sc2)[31])(sc2, 1u);
                        // IDXGISwapChain2::GetFrameLatencyWaitableObject (vtable index 33)
                        frameLatencyWaitableOut = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)(*(void***)sc2)[33])(sc2);
                    }
                    finally
                    {
                        SafeRelease(ref sc2);
                    }
                }
            }

            return sc;
        }
        finally
        {
            SafeRelease(ref factory);
            SafeRelease(ref adapter);
        }
    }

    public static IntPtr SwapChainGetBackBuffer(IntPtr swapChain)
    {
        Guid tid = IID_ID3D11Texture2D;
        IntPtr tex = IntPtr.Zero;
        ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)(*(void***)swapChain)[9])(swapChain, 0, &tid, &tex), "SwapChain.GetBuffer");
        return tex;
    }

    public static int SwapChainPresent(IntPtr swapChain, uint syncInterval = 1) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)(*(void***)swapChain)[8])(swapChain, syncInterval, 0);

    public static int SwapChainResizeBuffers(IntPtr swapChain, uint width, uint height, uint swapChainFlags = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, int>)(*(void***)swapChain)[13])(swapChain, 0, Math.Max(1u, width), Math.Max(1u, height), DXGI_FORMAT_B8G8R8A8_UNORM, swapChainFlags);

    public static void CreateDirectCompositionTree(IntPtr dxgiDevice, IntPtr hwnd, IntPtr swapChain, out IntPtr dcompDev, out IntPtr target, out IntPtr visual)
    {
        dcompDev = target = visual = IntPtr.Zero;
        Guid id = IID_IDCompositionDevice;
        ThrowIfFailed(DCompositionCreateDevice(dxgiDevice, ref id, out dcompDev), "DCompositionCreateDevice");
        IntPtr t = IntPtr.Zero, v = IntPtr.Zero;
        ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(void***)dcompDev)[6])(dcompDev, hwnd, 1, &t), "DComp.CreateTargetForHwnd");
        target = t;
        ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)dcompDev)[7])(dcompDev, &v), "DComp.CreateVisual");
        visual = v;
        // IDCompositionVisual::SetContent (vtable index 15)
        ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)visual)[15])(visual, swapChain), "DCompVisual.SetContent");
        // IDCompositionTarget::SetRoot (vtable index 3)
        ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)target)[3])(target, visual), "DCompTarget.SetRoot");
        // IDCompositionDevice::Commit (vtable index 3)
        ThrowIfFailed(((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)dcompDev)[3])(dcompDev), "DComp.Commit");
    }

    public static void DCompCommit(IntPtr dcompDev)
    {
        if (dcompDev != IntPtr.Zero)
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)dcompDev)[3])(dcompDev);
    }

    public static void CreateDeviceWithFallback(out IntPtr device, out IntPtr context, out bool isWarp)
    {
        uint[] levels = [0xb100, 0xb000, 0xa100, 0xa000];
        device = IntPtr.Zero;
        context = IntPtr.Zero;
        isWarp = false;
        int hr = -1;

        IntPtr preferredAdapter = IntPtr.Zero;
        try
        {
            if (DxgiAdapterSelector.TryOpenRenderAdapter(out preferredAdapter, out _, out var sel)
                && preferredAdapter != IntPtr.Zero
                && !sel.IsSoftwareFallback)
            {
                fixed (uint* pLevels = levels)
                {
                    // D3D11 spec: DriverType MUST be D3D_DRIVER_TYPE_UNKNOWN (0) when passing non-null pAdapter.
                    hr = D3D11CreateDevice(preferredAdapter, 0 /*UNKNOWN*/, IntPtr.Zero, 0x21 /*SINGLETHREADED | BGRA_SUPPORT*/,
                        pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
                    if (hr < 0 || device == IntPtr.Zero)
                    {
                        hr = D3D11CreateDevice(preferredAdapter, 0 /*UNKNOWN*/, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/,
                            pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
                    }
                }
            }
        }
        finally
        {
            SafeRelease(ref preferredAdapter);
        }

        if (hr >= 0 && device != IntPtr.Zero)
            return;

        fixed (uint* pLevels = levels)
        {
            hr = D3D11CreateDevice(IntPtr.Zero, 1 /*HARDWARE*/, IntPtr.Zero, 0x21 /*SINGLETHREADED | BGRA_SUPPORT*/,
                pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
            if (hr < 0 || device == IntPtr.Zero)
            {
                hr = D3D11CreateDevice(IntPtr.Zero, 1 /*HARDWARE*/, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/,
                    pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
            }
            if (hr < 0 || device == IntPtr.Zero)
            {
                isWarp = true;
                hr = D3D11CreateDevice(IntPtr.Zero, 5 /*WARP*/, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/,
                    pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out device, out _, out context);
            }
        }
        ThrowIfFailed(hr, "D3D11CreateDevice");
    }
}
