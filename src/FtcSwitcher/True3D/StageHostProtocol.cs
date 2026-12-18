using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher.True3D;

/// <summary>
/// Shared wire protocol, 3-bucket fixed window layout, async 64x64 hit-mask container,
/// control deduplication, and strict virtual-host security policy for <c>FtcSwitcher.StageHost</c>.
/// Linked directly into <c>StageHost.csproj</c> and compiled inside <c>FtcSwitcher.csproj</c>.
/// Intentionally keeps ZERO references to WebView2, WinForms, D3D11, DXGI, or DirectComposition.
/// </summary>
internal enum StageWireKind : byte
{
    Handshake = 1,
    HandshakeAck = 2,
    Control = 3,
    ControlAck = 4,
    Bounds = 5,
    UpdateState = 6,
    RunState = 7,
    RenderOptions = 8,
    HideImmediate = 9,
    Quit = 10,
    RequestTelemetry = 11,
    Ready = 100,
    Telemetry = 101,
    HitMask = 102
}

/// <summary>
/// Fixed transparent-padded window size tiers (P-08 #5).
/// Routine movement translates only (SWP_NOSIZE) without resizing the swapchain.
/// </summary>
internal enum StageWindowBucket
{
    Compact = 0,
    Standard = 1,
    Expanded = 2
}

internal readonly record struct StageBucketSpec(StageWindowBucket Bucket, int Width, int Height);

internal static class StageBucketLayout
{
    public const int HysteresisPx = 24;

    public static readonly StageBucketSpec[] Buckets =
    [
        new(StageWindowBucket.Compact, 320, 384),
        new(StageWindowBucket.Standard, 512, 608),
        new(StageWindowBucket.Expanded, 768, 896)
    ];

    public static StageBucketSpec GetSpec(StageWindowBucket bucket)
    {
        int idx = (int)bucket;
        if ((uint)idx >= (uint)Buckets.Length) return Buckets[1];
        return Buckets[idx];
    }

    public static StageWindowBucket SelectBucket(int requestedWidth, int requestedHeight, StageWindowBucket? current = null)
    {
        int w = Math.Max(1, requestedWidth);
        int h = Math.Max(1, requestedHeight);

        StageWindowBucket raw =
            w <= Buckets[0].Width && h <= Buckets[0].Height ? StageWindowBucket.Compact :
            w <= Buckets[1].Width && h <= Buckets[1].Height ? StageWindowBucket.Standard :
            StageWindowBucket.Expanded;

        if (current is not { } cur || raw == cur)
            return raw;

        // Grow immediately when content exceeds current bucket; shrink only after clearing hysteresis.
        if (raw > cur)
            return raw;

        var target = GetSpec(raw);
        if (w <= target.Width - HysteresisPx && h <= target.Height - HysteresisPx)
            return raw;

        // If shrinking 2 tiers, still allow dropping 1 tier when well below Standard.
        if (cur == StageWindowBucket.Expanded && raw == StageWindowBucket.Compact)
        {
            var mid = GetSpec(StageWindowBucket.Standard);
            if (w <= mid.Width - HysteresisPx && h <= mid.Height - HysteresisPx)
                return StageWindowBucket.Standard;
        }

        return cur;
    }

    /// <summary>
    /// Computes the centered fixed-bucket screen rectangle around the requested anchor bounds.
    /// </summary>
    public static (StageWindowBucket Bucket, int X, int Y, int Width, int Height, bool Resized) ResolveWindowRect(
        int reqX, int reqY, int reqWidth, int reqHeight, StageWindowBucket? currentBucket)
    {
        var next = SelectBucket(reqWidth, reqHeight, currentBucket);
        var spec = GetSpec(next);
        int centerX = reqX + reqWidth / 2;
        int centerY = reqY + reqHeight / 2;
        int x = centerX - spec.Width / 2;
        int y = centerY - spec.Height / 2;
        bool resized = currentBucket is null || currentBucket.Value != next;
        return (next, x, y, spec.Width, spec.Height, resized);
    }
}

/// <summary>
/// Strict origin and read-only asset subpath policy (P-08 #7).
/// </summary>
internal static class StageHostSecurityPolicy
{
    public const string VirtualHostName = "stage.local";
    public const string VirtualOrigin = "https://stage.local";
    public const string VirtualOriginPrefix = "https://stage.local/";
    public const string RequiredConnectSrc = "connect-src 'self' blob: https://stage.local";

    public static bool IsAllowedNavigationUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var parsed)) return false;
        return parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            && parsed.Host.Equals(VirtualHostName, StringComparison.OrdinalIgnoreCase)
            && parsed.IsDefaultPort
            && string.IsNullOrEmpty(parsed.UserInfo);
    }

    public static bool IsAllowedResourceUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        var trimmed = uri.Trim();
        if (trimmed.StartsWith("blob:https://stage.local/", StringComparison.OrdinalIgnoreCase))
            return true;
        if (trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("data:application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return true;
        return IsAllowedNavigationUri(trimmed);
    }

    public static bool TryResolveSafeSubPath(string? rootDirectory, string? relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(relativePath))
            return false;
        if (relativePath.IndexOf('\0') >= 0 || relativePath.Contains(':', StringComparison.Ordinal))
            return false;

        string normalizedRel = relativePath.Replace('\\', '/').Trim();
        while (normalizedRel.StartsWith('/'))
            normalizedRel = normalizedRel[1..];
        if (normalizedRel.Length == 0)
            return false;

        foreach (var seg in normalizedRel.Split('/'))
        {
            if (seg.Length == 0 || seg == "." || seg == "..")
                return false;
        }

        try
        {
            string fullRoot = Path.GetFullPath(rootDirectory);
            if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
                fullRoot += Path.DirectorySeparatorChar;

            string candidate = Path.GetFullPath(Path.Combine(fullRoot, normalizedRel.Replace('/', Path.DirectorySeparatorChar)));
            if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                return false;

            // Reject reparse points / symlinks (both intermediate directories and leaf file) escaping the root directory.
            string rootTrimmed = fullRoot.TrimEnd(Path.DirectorySeparatorChar);
            var walk = Path.GetDirectoryName(candidate);
            while (!string.IsNullOrEmpty(walk) && walk.Length >= rootTrimmed.Length
                   && walk.StartsWith(rootTrimmed, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(walk))
                {
                    var dirInfo = new DirectoryInfo(walk);
                    if (dirInfo.LinkTarget is not null)
                    {
                        var resolvedDir = dirInfo.ResolveLinkTarget(returnFinalTarget: true);
                        if (resolvedDir is null || !resolvedDir.FullName.StartsWith(rootTrimmed, StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
                if (walk.Equals(rootTrimmed, StringComparison.OrdinalIgnoreCase))
                    break;
                walk = Path.GetDirectoryName(walk);
            }

            if (File.Exists(candidate))
            {
                var info = new FileInfo(candidate);
                if (info.LinkTarget is not null)
                {
                    var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (resolved is null || !resolved.FullName.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }

            fullPath = candidate;
            return true;
        }
        catch
        {
            fullPath = string.Empty;
            return false;
        }
    }
}

/// <summary>
/// 64x64 1-bit packed async alpha hit mask (P-08 #4).
/// Expired masks fail open (pass-through) for non-drag input; fine edges report <c>isBoundaryEdge</c>.
/// </summary>
internal sealed class StageHitMask
{
    public const int DefaultSize = 64;
    public const int PackedByteLength = (DefaultSize * DefaultSize) / 8; // 512 bytes

    public long Sequence { get; }
    public int Width { get; }
    public int Height { get; }
    public int TtlMs { get; }
    public int AlphaThreshold { get; }
    public DateTime ObservedUtc { get; }
    private readonly byte[] _bits;

    public StageHitMask(long sequence, int width, int height, int ttlMs, int alphaThreshold, DateTime observedUtc, byte[] bits)
    {
        Sequence = sequence;
        Width = Math.Clamp(width, 1, 256);
        Height = Math.Clamp(height, 1, 256);
        TtlMs = Math.Clamp(ttlMs, 50, 10_000);
        AlphaThreshold = Math.Clamp(alphaThreshold, 1, 255);
        ObservedUtc = observedUtc;
        _bits = bits ?? Array.Empty<byte>();
    }

    public bool IsExpired(DateTime utcNow) => (utcNow - ObservedUtc).TotalMilliseconds > TtlMs;

    public bool IsOpaque(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return false;
        int bitIndex = y * Width + x;
        int byteIndex = bitIndex >> 3;
        if ((uint)byteIndex >= (uint)_bits.Length) return false;
        return (_bits[byteIndex] & (1 << (bitIndex & 7))) != 0;
    }

    public bool IsBoundary(int x, int y)
    {
        bool c = IsOpaque(x, y);
        return IsOpaque(x - 1, y) != c
            || IsOpaque(x + 1, y) != c
            || IsOpaque(x, y - 1) != c
            || IsOpaque(x, y + 1) != c;
    }

    /// <summary>
    /// Evaluates normalized client coordinates (0..1, top-down).
    /// Returns <c>true</c> to capture input (<c>HTCLIENT</c>), <c>false</c> to pass through (<c>HTTRANSPARENT</c>).
    /// </summary>
    public bool HitTestNormalized(float u, float v, bool isDragging, DateTime utcNow, out bool isBoundaryEdge)
    {
        isBoundaryEdge = false;
        if (isDragging) return true;
        if (IsExpired(utcNow)) return false; // Fail open on stale mask for non-drag input
        if (u < 0f || v < 0f || u >= 1f || v >= 1f) return false;

        int x = Math.Clamp((int)(u * Width), 0, Width - 1);
        int y = Math.Clamp((int)(v * Height), 0, Height - 1);
        isBoundaryEdge = IsBoundary(x, y);
        return IsOpaque(x, y);
    }

    public static byte[] PackAlphaGrid(ReadOnlySpan<byte> rgbaTopDown, int width, int height, byte threshold = 16)
    {
        int totalBits = width * height;
        var bits = new byte[(totalBits + 7) >> 3];
        for (int i = 0; i < totalBits; i++)
        {
            int aIdx = i * 4 + 3;
            if (aIdx < rgbaTopDown.Length && rgbaTopDown[aIdx] >= threshold)
                bits[i >> 3] |= (byte)(1 << (i & 7));
        }
        return bits;
    }

    public string ToBase64() => Convert.ToBase64String(_bits);

    public static StageHitMask? FromMessage(StageHitMaskMessage msg, DateTime? fallbackUtc = null)
    {
        if (msg is null || string.IsNullOrEmpty(msg.BitsBase64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(msg.BitsBase64);
            var expected = ((Math.Clamp(msg.Width, 1, 256) * Math.Clamp(msg.Height, 1, 256)) + 7) >> 3;
            if (bytes.Length < expected) return null;
            var observed = msg.ObservedUnixMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(msg.ObservedUnixMs).UtcDateTime
                : (fallbackUtc ?? DateTime.UtcNow);
            return new StageHitMask(msg.Seq, msg.Width, msg.Height, msg.TtlMs, msg.AlphaThreshold, observed, bytes);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Bounded idempotent request-ID deduplicator for ordered control commands (00 §4.3).
/// Cancel commands always supersede matching active loads.
/// </summary>
internal sealed class StageControlDeduplicator
{
    private readonly int _capacity;
    private readonly Dictionary<string, StageControlAckMessage> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private string? _activePlayInstanceId;
    private bool _activeCancelled;

    public StageControlDeduplicator(int capacity = 256)
    {
        _capacity = Math.Clamp(capacity, 16, 4096);
    }

    public string? ActivePlayInstanceId => _activePlayInstanceId;
    public bool ActiveCancelled => _activeCancelled;

    public (bool IsDuplicate, StageControlAckMessage Ack) Process(StageControlMessage msg)
    {
        if (string.IsNullOrWhiteSpace(msg.RequestId))
        {
            return (false, new StageControlAckMessage(
                RequestId: msg.RequestId ?? string.Empty,
                PlayInstanceId: msg.PlayInstanceId ?? string.Empty,
                Accepted: false,
                Deduplicated: false,
                Cancelled: false,
                Reason: "empty_request_id"));
        }

        if (_seen.TryGetValue(msg.RequestId, out var prev))
        {
            return (true, prev with { Deduplicated = true });
        }

        bool cancelled = msg.Cancel;
        if (msg.Cancel)
        {
            if (string.IsNullOrEmpty(msg.PlayInstanceId) || string.Equals(_activePlayInstanceId, msg.PlayInstanceId, StringComparison.Ordinal))
            {
                _activeCancelled = true;
                _activePlayInstanceId = null;
            }
        }
        else
        {
            _activePlayInstanceId = msg.PlayInstanceId;
            _activeCancelled = false;
        }

        var ack = new StageControlAckMessage(
            RequestId: msg.RequestId,
            PlayInstanceId: msg.PlayInstanceId ?? string.Empty,
            Accepted: true,
            Deduplicated: false,
            Cancelled: cancelled,
            Reason: cancelled ? "cancelled" : "ok");

        _seen[msg.RequestId] = ack;
        _order.Enqueue(msg.RequestId);
        while (_order.Count > _capacity)
        {
            var oldest = _order.Dequeue();
            _seen.Remove(oldest);
        }

        return (false, ack);
    }

    public void MarkHiddenImmediate()
    {
        _activeCancelled = true;
        _activePlayInstanceId = null;
    }
}

/// <summary>
/// Render options covering P-08 #3 and T-02 (NPR smooth-normal outline, SDF face shadow, 12fps stepped skeleton).
/// </summary>
internal sealed record StageRenderOptions(
    bool NprEnabled = false,
    bool OutlineEnabled = true,
    float OutlineWidth = 0.0028f,
    string OutlineColorHex = "#24192b",
    bool SdfFaceShadowEnabled = true,
    float SdfSoftness = 0.06f,
    string SdfShadowTintHex = "#d8b4c8",
    string? SdfFaceMapRelativePath = null,
    bool SteppedAnimationEnabled = false,
    int SteppedAnimationFps = 12,
    bool FxaaEnabled = true,
    bool LumaToAlphaEnabled = true,
    bool DarkUnderlayEnabled = true,
    float DarkUnderlayStrength = 0.55f,
    string? ModelRelativePath = null,
    bool TransparentBackdrop = true,
    string BackdropHex = "#000000")
{
    public static StageRenderOptions Default { get; } = new();
}

internal sealed record StageHandshakeMessage(
    int Major,
    int Minor,
    int ParentPid,
    StageWindowBucket InitialBucket,
    bool ForceHwndFallback,
    StageRenderOptions RenderOptions);

internal sealed record StageHandshakeAckMessage(
    bool Accepted,
    int Major,
    int Minor,
    string? RejectReason,
    int HostPid,
    uint BrowserPid,
    bool SupportsVrm10,
    bool SupportsDepthVfx,
    bool SupportsLive2DSlot,
    bool SupportsPngTuber,
    bool SupportsRive,
    bool SupportsCompositionHosting,
    bool SupportsSteppedAnimation,
    string DisplayPath,
    string? CompositionFallbackReason,
    StageWindowBucket Bucket,
    int BucketWidth,
    int BucketHeight);

internal sealed record StageControlMessage(
    string RequestId,
    string PlayInstanceId,
    string WorkVersion,
    string MotionId,
    long StartTimeUs,
    bool Cancel);

internal sealed record StageControlAckMessage(
    string RequestId,
    string PlayInstanceId,
    bool Accepted,
    bool Deduplicated,
    bool Cancelled,
    string? Reason);

internal sealed record StageBoundsMessage(
    int X,
    int Y,
    int Width,
    int Height,
    long OwnerHwnd,
    bool Visible,
    bool TopMost);

internal sealed record StageRunStateMessage(int RunState);

internal sealed record StageReadyMessage(
    bool FirstFramePresented,
    string Renderer,
    string Vendor,
    bool IsSwiftShader,
    bool VrmLoaded,
    string? VrmError,
    bool EffekseerLoaded,
    bool SupportsCompositionHosting,
    string DisplayPath,
    string? CompositionFallbackReason,
    uint BrowserPid,
    StageWindowBucket Bucket,
    int BucketWidth,
    int BucketHeight,
    double FirstFrameMs);

internal sealed record StageTelemetryMessage(
    bool IsReady,
    bool FirstFramePresented,
    int RunState,
    int ActiveTier,
    double CpuFrameMsP95,
    double GpuFrameMsP95,
    double PrivateWorkingSetMb,
    int ProcessCount,
    long RenderFrameCount,
    long BoneStepCount,
    int ResizeCount,
    int TranslateCount,
    StageWindowBucket Bucket,
    int BucketWidth,
    int BucketHeight,
    string DisplayPath,
    bool NprEnabled,
    bool SteppedAnimationEnabled,
    int SteppedAnimationFps,
    string? DowngradeReason,
    string? ErrorCategory,
    DateTime ObservedUtc,
    bool VrmLoaded = false);

internal sealed record StageHitMaskMessage(
    long Seq,
    int Width,
    int Height,
    int TtlMs,
    int AlphaThreshold,
    long ObservedUnixMs,
    string BitsBase64);

/// <summary>
/// 64-byte binary wire representation matching <c>Gpu3DStatePacket</c> for zero-allocation high-frequency updates.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct StageStateWire
{
    public float YawDeg;
    public float PitchDeg;
    public float Zoom;
    public float TargetY;
    public float SwayX;
    public float SwayZ;
    public float WingFlap;
    public float HoverBounce;
    public float QuotaRatio;
    public float EnergyPulse;
    public float BlinkT;
    public float GazeX;
    public float GazeY;
    public float SmileDelta;
    public uint BgArgb;
    public uint Flags;
}

internal static class StageHostWire
{
    public const int ProtocolMajor = 1;
    public const int ProtocolMinor = 0;
    public const int MaxPayloadBytes = 4 * 1024 * 1024;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool IsVersionCompatible(int major, int minor) => major == ProtocolMajor;

    public static void WriteJson<T>(Stream stream, StageWireKind kind, T payload)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        WriteFrame(stream, kind, json);
    }

    public static void WriteEmpty(Stream stream, StageWireKind kind)
    {
        WriteFrame(stream, kind, ReadOnlySpan<byte>.Empty);
    }

    public static void WriteStruct<T>(Stream stream, StageWireKind kind, in T value) where T : unmanaged
    {
        int size = Marshal.SizeOf<T>();
        byte[] rented = ArrayPool<byte>.Shared.Rent(5 + size);
        try
        {
            rented[0] = (byte)kind;
            BitConverter.TryWriteBytes(rented.AsSpan(1, 4), size);
            MemoryMarshal.Write(rented.AsSpan(5, size), in value);
            stream.Write(rented, 0, 5 + size);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static void WriteFrame(Stream stream, StageWireKind kind, ReadOnlySpan<byte> payload)
    {
        int total = 5 + payload.Length;
        byte[] packet = ArrayPool<byte>.Shared.Rent(total);
        try
        {
            packet[0] = (byte)kind;
            BitConverter.TryWriteBytes(packet.AsSpan(1, 4), payload.Length);
            if (!payload.IsEmpty)
                payload.CopyTo(packet.AsSpan(5));
            stream.Write(packet, 0, total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }

    public static bool TryReadFrame(Stream stream, out StageWireKind kind, out byte[] payload)
    {
        kind = 0;
        payload = Array.Empty<byte>();
        Span<byte> header = stackalloc byte[5];
        if (!ReadExact(stream, header)) return false;

        kind = (StageWireKind)header[0];
        int len = BitConverter.ToInt32(header[1..]);
        if (len < 0 || len > MaxPayloadBytes) return false;
        if (len == 0) return true;

        payload = new byte[len];
        return ReadExact(stream, payload);
    }

    public static T? ReadJson<T>(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty) return default;
        try { return JsonSerializer.Deserialize<T>(payload, JsonOptions); }
        catch { return default; }
    }

    public static bool TryReadStruct<T>(ReadOnlySpan<byte> payload, out T value) where T : unmanaged
    {
        int size = Marshal.SizeOf<T>();
        if (payload.Length < size)
        {
            value = default;
            return false;
        }
        value = MemoryMarshal.Read<T>(payload[..size]);
        return true;
    }

    private static bool ReadExact(Stream stream, Span<byte> dest)
    {
        int total = 0;
        while (total < dest.Length)
        {
            int n = stream.Read(dest[total..]);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }
}
