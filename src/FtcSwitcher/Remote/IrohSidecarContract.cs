using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher.Remote;

/// <summary>
/// Active transport mode negotiated for remote control and P2P sync (R-01).
/// </summary>
internal enum TransportFallbackMode
{
    IrohQuicDirect = 0,
    IrohDerpRelay = 1,
    WebSocketFallback = 2
}

internal enum IrohNetworkInterfaceKind
{
    Unknown = 0,
    Ethernet = 1,
    Wifi = 2,
    Cellular5G = 3,
    Cellular4G = 4,
    Vpn = 5
}

internal enum IrohPathKind
{
    None = 0,
    DirectUdp = 1,
    DerpRelay = 2
}

internal enum IrohMigrationState
{
    Disconnected = 0,
    Connecting = 1,
    ConnectedDirect = 2,
    ConnectedDerpRelay = 3,
    Migrating = 4,
    FallbackWebSocket = 5
}

internal enum IrohSidecarState
{
    Stopped = 0,
    Starting = 1,
    Running = 2,
    FallbackWebSocket = 3
}

[Flags]
internal enum IrohDatagramFlags : byte
{
    None = 0,
    KeyFrame = 1 << 0,
    EndOfFrame = 1 << 1,
    PriorityControl = 1 << 2
}

internal enum IrohDatagramIngestStatus
{
    Buffered = 0,
    Completed = 1,
    DroppedStaleFrame = 2,
    Duplicate = 3,
    Malformed = 4
}

/// <summary>
/// Encodes and validates Iroh <c>NodeId</c> values directly from existing 32-byte RFC 8032 Ed25519
/// public keys (canonical lowercase 64-character hex, matching iroh's <c>PublicKey</c> representation),
/// reusing <see cref="MobileEd25519"/> without introducing any external NuGet dependency.
/// </summary>
internal static class IrohNodeIdCodec
{
    public const int PublicKeyLength = 32;
    public const int EncodedHexLength = PublicKeyLength * 2;

    public static string FromPublicKey(ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != PublicKeyLength)
            throw new ArgumentException($"Ed25519 public key must be {PublicKeyLength} bytes.", nameof(publicKey));
        return Convert.ToHexString(publicKey).ToLowerInvariant();
    }

    public static string FromPrivateSeed(ReadOnlySpan<byte> privateSeed)
    {
        var pub = MobileEd25519.DerivePublicKey(privateSeed);
        return FromPublicKey(pub);
    }

    public static string FromHostIdentity(MobileHostIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return FromPublicKey(identity.GetPublicKeyBytes());
    }

    public static bool TryFromBase64PublicKey(string? base64Key, out string nodeId)
    {
        nodeId = string.Empty;
        if (!MobileEd25519.TryDecodeBase64Key(base64Key, PublicKeyLength, out var pub))
            return false;
        nodeId = FromPublicKey(pub);
        return true;
    }

    public static bool TryParse(string? nodeId, out byte[] publicKey)
    {
        publicKey = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(nodeId)) return false;
        var trimmed = nodeId.Trim();
        if (trimmed.Length != EncodedHexLength) return false;

        try
        {
            var decoded = Convert.FromHexString(trimmed);
            if (decoded.Length != PublicKeyLength) return false;
            publicKey = decoded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValid(string? nodeId) => TryParse(nodeId, out _);

    public static string ToShortId(string nodeId, int prefixLength = 12)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return string.Empty;
        var trimmed = nodeId.Trim();
        int len = Math.Clamp(prefixLength, 4, trimmed.Length);
        return trimmed[..len];
    }

    public static string ComputeFingerprint(string nodeId)
    {
        if (!TryParse(nodeId, out var pub))
            throw new ArgumentException("Invalid Iroh NodeId.", nameof(nodeId));
        return MobileEd25519.ComputeFingerprint(pub);
    }

    public static bool VerifySignature(string nodeId, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (!TryParse(nodeId, out var pub)) return false;
        return MobileEd25519.Verify(pub, message, signature);
    }
}

/// <summary>
/// Fixed 32-byte little-endian header prepended to each unreliable QUIC Datagram fragment (<c>FTDG</c>).
/// </summary>
internal readonly record struct IrohDatagramHeader(
    byte Version,
    IrohDatagramFlags Flags,
    byte Channel,
    ulong FrameSeq,
    ushort FragmentIndex,
    ushort FragmentCount,
    uint TotalPayloadLength,
    long TimestampUs)
{
    public const int Size = 32;
    public const byte CurrentVersion = 1;
    public const byte VideoChannel = 0;
    public static ReadOnlySpan<byte> Magic => "FTDG"u8;

    public bool IsKeyFrame => (Flags & IrohDatagramFlags.KeyFrame) != 0;
    public bool IsEndOfFrame => (Flags & IrohDatagramFlags.EndOfFrame) != 0;

    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < Size)
            throw new ArgumentException($"Destination buffer must be at least {Size} bytes.", nameof(destination));

        Magic.CopyTo(destination);
        destination[4] = Version;
        destination[5] = (byte)Flags;
        destination[6] = Channel;
        destination[7] = 0; // reserved
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(8, 8), FrameSeq);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(16, 2), FragmentIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(18, 2), FragmentCount);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(20, 4), TotalPayloadLength);
        BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(24, 8), TimestampUs);
    }

    public static bool TryRead(ReadOnlySpan<byte> source, out IrohDatagramHeader header)
    {
        header = default;
        if (source.Length < Size) return false;
        if (!source[..4].SequenceEqual(Magic)) return false;

        byte version = source[4];
        if (version != CurrentVersion) return false;

        var flags = (IrohDatagramFlags)source[5];
        byte channel = source[6];
        ulong frameSeq = BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(8, 8));
        ushort fragIndex = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(16, 2));
        ushort fragCount = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(18, 2));
        uint totalLen = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(20, 4));
        long timestampUs = BinaryPrimitives.ReadInt64LittleEndian(source.Slice(24, 8));

        if (fragCount == 0 || fragIndex >= fragCount || totalLen == 0)
            return false;

        header = new IrohDatagramHeader(version, flags, channel, frameSeq, fragIndex, fragCount, totalLen, timestampUs);
        return true;
    }
}

/// <summary>
/// Splits encoded video frames (e.g. <c>FTV1</c> packets) into MTU-safe QUIC Datagram fragments.
/// </summary>
internal static class IrohDatagramFrameFragmenter
{
    public const int DefaultMaxDatagramBytes = 1200;
    public const int MinMaxDatagramBytes = IrohDatagramHeader.Size + 1;
    public const int MaxPayloadBytesPerFrame = 8 * 1024 * 1024;

    public static IReadOnlyList<byte[]> Fragment(
        ulong frameSeq,
        ReadOnlySpan<byte> payload,
        bool isKeyFrame,
        int maxDatagramBytes = DefaultMaxDatagramBytes,
        long timestampUs = 0,
        byte channel = IrohDatagramHeader.VideoChannel,
        IrohDatagramFlags extraFlags = IrohDatagramFlags.None)
    {
        if (payload.IsEmpty)
            throw new ArgumentException("Frame payload cannot be empty.", nameof(payload));
        if (payload.Length > MaxPayloadBytesPerFrame)
            throw new ArgumentOutOfRangeException(nameof(payload), $"Frame payload exceeds {MaxPayloadBytesPerFrame} bytes.");
        if (maxDatagramBytes < MinMaxDatagramBytes)
            throw new ArgumentOutOfRangeException(nameof(maxDatagramBytes), $"Max datagram size must be at least {MinMaxDatagramBytes} bytes.");

        int maxChunk = maxDatagramBytes - IrohDatagramHeader.Size;
        int fragCount = (payload.Length + maxChunk - 1) / maxChunk;
        if (fragCount > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(payload), $"Frame requires {fragCount} fragments, exceeding ushort.MaxValue.");

        var baseFlags = extraFlags & ~IrohDatagramFlags.EndOfFrame;
        if (isKeyFrame) baseFlags |= IrohDatagramFlags.KeyFrame;

        var datagrams = new List<byte[]>(fragCount);
        int offset = 0;
        for (int i = 0; i < fragCount; i++)
        {
            int chunkLen = Math.Min(maxChunk, payload.Length - offset);
            var flags = i == fragCount - 1 ? (baseFlags | IrohDatagramFlags.EndOfFrame) : baseFlags;
            var header = new IrohDatagramHeader(
                Version: IrohDatagramHeader.CurrentVersion,
                Flags: flags,
                Channel: channel,
                FrameSeq: frameSeq,
                FragmentIndex: (ushort)i,
                FragmentCount: (ushort)fragCount,
                TotalPayloadLength: (uint)payload.Length,
                TimestampUs: timestampUs);

            var packet = new byte[IrohDatagramHeader.Size + chunkLen];
            header.WriteTo(packet);
            payload.Slice(offset, chunkLen).CopyTo(packet.AsSpan(IrohDatagramHeader.Size));
            datagrams.Add(packet);
            offset += chunkLen;
        }

        return datagrams;
    }
}

internal sealed record IrohReassembledFrame(
    ulong FrameSeq,
    byte Channel,
    bool IsKeyFrame,
    long TimestampUs,
    ushort FragmentCount,
    byte[] Payload);

internal sealed record IrohDatagramIngestResult(
    IrohDatagramIngestStatus Status,
    IrohReassembledFrame? Frame,
    ulong? DroppedIncompleteFrameSeq,
    string? Reason);

internal sealed record IrohDatagramStats(
    long ReceivedDatagrams,
    long DeliveredFrames,
    long KeyFramesDelivered,
    long DroppedIncompleteFrames,
    long DroppedStaleDatagrams,
    long DuplicateDatagrams,
    long MalformedDatagrams,
    long ExpiredIncompleteFrames,
    ulong? ActiveFrameSeq,
    ulong? LastDeliveredFrameSeq);

/// <summary>
/// Strict zero-head-of-line-blocking (no-HoL) QUIC Datagram frame reassembler (R-01 / R-02).
/// Tolerates out-of-order and duplicate fragments within the current newest frame, while immediately
/// discarding any stale or incomplete older frame the moment a newer frame or keyframe arrives.
/// </summary>
internal sealed class IrohDatagramFrameReassembler
{
    private sealed class AssemblySlot
    {
        public required ulong FrameSeq { get; init; }
        public required byte Channel { get; init; }
        public required bool IsKeyFrame { get; init; }
        public required ushort FragmentCount { get; init; }
        public required uint TotalPayloadLength { get; init; }
        public required long TimestampUs { get; init; }
        public required DateTimeOffset StartedUtc { get; init; }
        public required byte[]?[] Fragments { get; init; }
        public int ReceivedCount { get; set; }
        public int ReceivedBytes { get; set; }
    }

    private readonly object _gate = new();
    private readonly int _maxPayloadBytes;

    private AssemblySlot? _active;
    private ulong? _lastDeliveredFrameSeq;
    private long _receivedDatagrams;
    private long _deliveredFrames;
    private long _keyFramesDelivered;
    private long _droppedIncompleteFrames;
    private long _droppedStaleDatagrams;
    private long _duplicateDatagrams;
    private long _malformedDatagrams;
    private long _expiredIncompleteFrames;

    public IrohDatagramFrameReassembler(int maxPayloadBytes = IrohDatagramFrameFragmenter.MaxPayloadBytesPerFrame)
    {
        _maxPayloadBytes = Math.Clamp(maxPayloadBytes, 1, IrohDatagramFrameFragmenter.MaxPayloadBytesPerFrame);
    }

    public IrohDatagramIngestResult Ingest(ReadOnlySpan<byte> datagram, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            _receivedDatagrams++;

            if (!IrohDatagramHeader.TryRead(datagram, out var header)
                || header.TotalPayloadLength > (uint)_maxPayloadBytes
                || datagram.Length <= IrohDatagramHeader.Size)
            {
                _malformedDatagrams++;
                return new(IrohDatagramIngestStatus.Malformed, null, null, "无效的 FTDG Datagram 头或空载荷。");
            }

            if (_lastDeliveredFrameSeq.HasValue && header.FrameSeq <= _lastDeliveredFrameSeq.Value)
            {
                _droppedStaleDatagrams++;
                return new(IrohDatagramIngestStatus.DroppedStaleFrame, null, null,
                    $"已丢弃过期帧分片（frameSeq={header.FrameSeq} <= lastDelivered={_lastDeliveredFrameSeq.Value}）。");
            }

            ulong? droppedSeq = null;
            if (_active is not null)
            {
                if (header.FrameSeq < _active.FrameSeq)
                {
                    _droppedStaleDatagrams++;
                    return new(IrohDatagramIngestStatus.DroppedStaleFrame, null, null,
                        $"已丢弃落后于当前最新帧的分片（frameSeq={header.FrameSeq} < active={_active.FrameSeq}）。");
                }

                if (header.FrameSeq > _active.FrameSeq)
                {
                    // Strict zero-HoL: immediately abandon incomplete older frame and jump to the newer frame.
                    droppedSeq = _active.FrameSeq;
                    _droppedIncompleteFrames++;
                    _active = null;
                }
            }

            if (_active is null)
            {
                _active = new AssemblySlot
                {
                    FrameSeq = header.FrameSeq,
                    Channel = header.Channel,
                    IsKeyFrame = header.IsKeyFrame,
                    FragmentCount = header.FragmentCount,
                    TotalPayloadLength = header.TotalPayloadLength,
                    TimestampUs = header.TimestampUs,
                    StartedUtc = now,
                    Fragments = new byte[]?[header.FragmentCount]
                };
            }
            else if (_active.FragmentCount != header.FragmentCount
                     || _active.TotalPayloadLength != header.TotalPayloadLength
                     || _active.Channel != header.Channel
                     || _active.IsKeyFrame != header.IsKeyFrame)
            {
                _malformedDatagrams++;
                return new(IrohDatagramIngestStatus.Malformed, null, droppedSeq,
                    $"同帧分片元数据不一致（frameSeq={header.FrameSeq}）。");
            }

            if (_active.Fragments[header.FragmentIndex] is not null)
            {
                _duplicateDatagrams++;
                return new(IrohDatagramIngestStatus.Duplicate, null, droppedSeq,
                    $"已忽略重复分片（frameSeq={header.FrameSeq}, frag={header.FragmentIndex}）。");
            }

            var chunk = datagram.Slice(IrohDatagramHeader.Size).ToArray();
            if ((long)_active.ReceivedBytes + chunk.Length > _active.TotalPayloadLength)
            {
                _malformedDatagrams++;
                _droppedIncompleteFrames++;
                ulong badSeq = _active.FrameSeq;
                _active = null;
                return new(IrohDatagramIngestStatus.Malformed, null, badSeq,
                    $"帧分片累计长度超出声明总长（frameSeq={badSeq}）。");
            }

            _active.Fragments[header.FragmentIndex] = chunk;
            _active.ReceivedCount++;
            _active.ReceivedBytes += chunk.Length;

            if (_active.ReceivedCount < _active.FragmentCount)
            {
                return new(IrohDatagramIngestStatus.Buffered, null, droppedSeq,
                    droppedSeq.HasValue ? $"已丢弃过期不完整帧 {droppedSeq.Value}，切换接收最新帧 {header.FrameSeq}。" : null);
            }

            if ((uint)_active.ReceivedBytes != _active.TotalPayloadLength)
            {
                _malformedDatagrams++;
                _droppedIncompleteFrames++;
                ulong badSeq = _active.FrameSeq;
                _active = null;
                return new(IrohDatagramIngestStatus.Malformed, null, badSeq,
                    $"帧重组后字节数与声明总长不匹配（frameSeq={badSeq}）。");
            }

            var assembled = new byte[_active.TotalPayloadLength];
            int writeOffset = 0;
            for (int i = 0; i < _active.FragmentCount; i++)
            {
                var part = _active.Fragments[i]!;
                Buffer.BlockCopy(part, 0, assembled, writeOffset, part.Length);
                writeOffset += part.Length;
            }

            var completed = new IrohReassembledFrame(
                FrameSeq: _active.FrameSeq,
                Channel: _active.Channel,
                IsKeyFrame: _active.IsKeyFrame,
                TimestampUs: _active.TimestampUs,
                FragmentCount: _active.FragmentCount,
                Payload: assembled);

            _lastDeliveredFrameSeq = completed.FrameSeq;
            _active = null;
            _deliveredFrames++;
            if (completed.IsKeyFrame) _keyFramesDelivered++;

            return new(IrohDatagramIngestStatus.Completed, completed, droppedSeq,
                droppedSeq.HasValue ? $"已丢弃不完整旧帧 {droppedSeq.Value} 并直跳完成最新帧 {completed.FrameSeq}。" : null);
        }
    }

    public bool EvictExpired(TimeSpan maxAssemblyAge, DateTimeOffset? nowUtc = null)
    {
        if (maxAssemblyAge <= TimeSpan.Zero) return false;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_active is not null && now - _active.StartedUtc >= maxAssemblyAge)
            {
                _active = null;
                _droppedIncompleteFrames++;
                _expiredIncompleteFrames++;
                return true;
            }
            return false;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _active = null;
            _lastDeliveredFrameSeq = null;
            _receivedDatagrams = 0;
            _deliveredFrames = 0;
            _keyFramesDelivered = 0;
            _droppedIncompleteFrames = 0;
            _droppedStaleDatagrams = 0;
            _duplicateDatagrams = 0;
            _malformedDatagrams = 0;
            _expiredIncompleteFrames = 0;
        }
    }

    public IrohDatagramStats GetStats()
    {
        lock (_gate)
        {
            return new IrohDatagramStats(
                ReceivedDatagrams: _receivedDatagrams,
                DeliveredFrames: _deliveredFrames,
                KeyFramesDelivered: _keyFramesDelivered,
                DroppedIncompleteFrames: _droppedIncompleteFrames,
                DroppedStaleDatagrams: _droppedStaleDatagrams,
                DuplicateDatagrams: _duplicateDatagrams,
                MalformedDatagrams: _malformedDatagrams,
                ExpiredIncompleteFrames: _expiredIncompleteFrames,
                ActiveFrameSeq: _active?.FrameSeq,
                LastDeliveredFrameSeq: _lastDeliveredFrameSeq);
        }
    }
}

internal sealed record IrohNetworkPath(
    string PathId,
    IrohPathKind Kind,
    IrohNetworkInterfaceKind InterfaceKind,
    string Endpoint,
    int RttMs,
    bool IsValidated = true,
    string? DerpRegion = null);

internal sealed record IrohMigrationEvent(
    long Sequence,
    DateTimeOffset TimestampUtc,
    IrohMigrationState FromState,
    IrohMigrationState ToState,
    IrohNetworkPath? PreviousPath,
    IrohNetworkPath? ActivePath,
    bool LogicalSessionPreserved,
    int MigrationGeneration,
    string Reason);

internal sealed record IrohSessionSnapshot(
    string SessionId,
    string LocalNodeId,
    string RemoteNodeId,
    bool IsLogicalSessionAlive,
    IrohMigrationState State,
    TransportFallbackMode TransportMode,
    IrohNetworkPath? ActivePath,
    IrohNetworkPath? CandidatePath,
    int MigrationCount,
    int DirectUpgradeCount,
    int DerpFallbackCount,
    int DroppedSessionCount,
    DateTimeOffset ConnectedUtc,
    DateTimeOffset LastTransitionUtc);

/// <summary>
/// QUIC connection-migration state machine for Wi-Fi &lt;-&gt; 5G handovers (R-01).
/// Keeps the logical session ID alive across Direct UDP and stateless DERP relay transitions
/// without tearing down streams or forcing a full re-handshake.
/// </summary>
internal sealed class IrohConnectionMigrationStateMachine
{
    private const int MaxHistoryEntries = 128;

    private readonly object _gate = new();
    private readonly List<IrohMigrationEvent> _history = new();

    private string _sessionId = string.Empty;
    private string _remoteNodeId = string.Empty;
    private IrohMigrationState _state = IrohMigrationState.Disconnected;
    private TransportFallbackMode _transportMode = TransportFallbackMode.WebSocketFallback;
    private IrohNetworkPath? _activePath;
    private IrohNetworkPath? _candidatePath;
    private int _migrationCount;
    private int _directUpgradeCount;
    private int _derpFallbackCount;
    private int _droppedSessionCount;
    private long _eventSeq;
    private DateTimeOffset _connectedUtc;
    private DateTimeOffset _lastTransitionUtc;

    public string LocalNodeId { get; }

    public IrohConnectionMigrationStateMachine(string localNodeId)
    {
        if (!IrohNodeIdCodec.IsValid(localNodeId))
            throw new ArgumentException("LocalNodeId must be a valid 64-hex Ed25519 Iroh NodeId.", nameof(localNodeId));
        LocalNodeId = localNodeId.Trim().ToLowerInvariant();
    }

    public IrohSessionSnapshot Connect(string remoteNodeId, IrohNetworkPath initialPath, DateTimeOffset? nowUtc = null)
    {
        if (!IrohNodeIdCodec.IsValid(remoteNodeId))
            throw new ArgumentException("RemoteNodeId must be a valid 64-hex Ed25519 Iroh NodeId.", nameof(remoteNodeId));
        ValidatePath(initialPath);

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            var prevState = _state;
            var prevPath = _activePath;
            _sessionId = $"iroh-sess-{Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()}";
            _remoteNodeId = remoteNodeId.Trim().ToLowerInvariant();
            _activePath = initialPath with { IsValidated = true };
            _candidatePath = null;
            _state = StateForPath(_activePath.Kind);
            _transportMode = ModeForPath(_activePath.Kind);
            _migrationCount = 0;
            _directUpgradeCount = 0;
            _derpFallbackCount = 0;
            _connectedUtc = now;
            _lastTransitionUtc = now;

            RecordEventLocked(prevState, _state, prevPath, _activePath, logicalSessionPreserved: false,
                $"已建立逻辑会话 {_sessionId}（{DescribePath(_activePath)}）。", now);
            return BuildSnapshotLocked();
        }
    }

    public IrohSessionSnapshot BeginPathMigration(IrohNetworkPath candidatePath, string? reason = null, DateTimeOffset? nowUtc = null)
    {
        ValidatePath(candidatePath);
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            EnsureLogicalSessionAliveLocked();
            var prevState = _state;
            var prevPath = _activePath;
            _candidatePath = candidatePath with { IsValidated = false };
            _state = IrohMigrationState.Migrating;
            _lastTransitionUtc = now;

            RecordEventLocked(prevState, _state, prevPath, _activePath, logicalSessionPreserved: true,
                string.IsNullOrWhiteSpace(reason)
                    ? $"开始 QUIC 路径探测/迁移：目标 {DescribePath(candidatePath)}（逻辑会话保持在线）。"
                    : reason.Trim(),
                now);
            return BuildSnapshotLocked();
        }
    }

    public IrohSessionSnapshot CompletePathMigration(string candidatePathId, int measuredRttMs, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(candidatePathId))
            throw new ArgumentException("Candidate pathId cannot be empty.", nameof(candidatePathId));
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            EnsureLogicalSessionAliveLocked();
            if (_candidatePath is null || !string.Equals(_candidatePath.PathId, candidatePathId, StringComparison.Ordinal))
                throw new InvalidOperationException($"未找到待确认的迁移候选路径：{candidatePathId}。");

            var promoted = _candidatePath with { IsValidated = true, RttMs = Math.Max(0, measuredRttMs) };
            return CommitPathSwitchLocked(promoted, $"路径迁移验证通过，已无感切换至 {DescribePath(promoted)}。", now);
        }
    }

    public IrohSessionSnapshot SwitchPath(IrohNetworkPath validatedPath, string? reason = null, DateTimeOffset? nowUtc = null)
    {
        ValidatePath(validatedPath);
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            EnsureLogicalSessionAliveLocked();
            var promoted = validatedPath with { IsValidated = true };
            return CommitPathSwitchLocked(
                promoted,
                string.IsNullOrWhiteSpace(reason) ? $"已切换至新路径 {DescribePath(promoted)}（不断连）。" : reason.Trim(),
                now);
        }
    }

    public IrohSessionSnapshot FailMigrationAndFallbackToDerp(IrohNetworkPath derpPath, string? reason = null, DateTimeOffset? nowUtc = null)
    {
        ValidatePath(derpPath);
        if (derpPath.Kind != IrohPathKind.DerpRelay)
            throw new ArgumentException("Fallback path must use IrohPathKind.DerpRelay.", nameof(derpPath));

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            EnsureLogicalSessionAliveLocked();
            var promoted = derpPath with { IsValidated = true };
            return CommitPathSwitchLocked(
                promoted,
                string.IsNullOrWhiteSpace(reason) ? $"UDP 直连探测失败，已无缝保持会话并切入 DERP 中继（{DescribePath(promoted)}）。" : reason.Trim(),
                now);
        }
    }

    public IrohSessionSnapshot UpgradeToDirectPath(IrohNetworkPath directPath, string? reason = null, DateTimeOffset? nowUtc = null)
    {
        ValidatePath(directPath);
        if (directPath.Kind != IrohPathKind.DirectUdp)
            throw new ArgumentException("Upgrade path must use IrohPathKind.DirectUdp.", nameof(directPath));

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            EnsureLogicalSessionAliveLocked();
            var promoted = directPath with { IsValidated = true };
            return CommitPathSwitchLocked(
                promoted,
                string.IsNullOrWhiteSpace(reason) ? $"UDP 打洞成功，已从 DERP 无感升级至直连（{DescribePath(promoted)}）。" : reason.Trim(),
                now);
        }
    }

    public IrohSessionSnapshot EnterWebSocketFallback(string reason, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            var prevState = _state;
            var prevPath = _activePath;
            bool hadSession = IsAliveState(prevState);
            _activePath = null;
            _candidatePath = null;
            _state = IrohMigrationState.FallbackWebSocket;
            _transportMode = TransportFallbackMode.WebSocketFallback;
            _lastTransitionUtc = now;

            RecordEventLocked(prevState, _state, prevPath, null, logicalSessionPreserved: hadSession,
                string.IsNullOrWhiteSpace(reason) ? "已回退至既有 WebSocket 通道。" : reason.Trim(), now);
            return BuildSnapshotLocked();
        }
    }

    public IrohSessionSnapshot Disconnect(string? reason = null, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            var prevState = _state;
            var prevPath = _activePath;
            if (IsAliveState(prevState))
                _droppedSessionCount++;

            _activePath = null;
            _candidatePath = null;
            _state = IrohMigrationState.Disconnected;
            _transportMode = TransportFallbackMode.WebSocketFallback;
            _lastTransitionUtc = now;

            RecordEventLocked(prevState, _state, prevPath, null, logicalSessionPreserved: false,
                string.IsNullOrWhiteSpace(reason) ? "逻辑会话已断开。" : reason.Trim(), now);
            return BuildSnapshotLocked();
        }
    }

    public IrohSessionSnapshot GetSnapshot()
    {
        lock (_gate)
            return BuildSnapshotLocked();
    }

    public IReadOnlyList<IrohMigrationEvent> GetHistory()
    {
        lock (_gate)
            return _history.ToList();
    }

    private IrohSessionSnapshot CommitPathSwitchLocked(IrohNetworkPath newPath, string reason, DateTimeOffset now)
    {
        var prevState = _state;
        var prevPath = _activePath;

        if (prevPath is not null)
        {
            if (prevPath.Kind == IrohPathKind.DirectUdp && newPath.Kind == IrohPathKind.DerpRelay)
                _derpFallbackCount++;
            else if (prevPath.Kind == IrohPathKind.DerpRelay && newPath.Kind == IrohPathKind.DirectUdp)
                _directUpgradeCount++;
        }

        _activePath = newPath;
        _candidatePath = null;
        _state = StateForPath(newPath.Kind);
        _transportMode = ModeForPath(newPath.Kind);
        _migrationCount++;
        _lastTransitionUtc = now;

        RecordEventLocked(prevState, _state, prevPath, _activePath, logicalSessionPreserved: true, reason, now);
        return BuildSnapshotLocked();
    }

    private void EnsureLogicalSessionAliveLocked()
    {
        if (!IsAliveState(_state) || string.IsNullOrEmpty(_sessionId))
            throw new InvalidOperationException($"当前状态 {_state} 无活跃的 Iroh 逻辑会话，无法执行路径迁移。");
    }

    private void RecordEventLocked(
        IrohMigrationState from,
        IrohMigrationState to,
        IrohNetworkPath? prevPath,
        IrohNetworkPath? activePath,
        bool logicalSessionPreserved,
        string reason,
        DateTimeOffset now)
    {
        _eventSeq++;
        _history.Add(new IrohMigrationEvent(
            Sequence: _eventSeq,
            TimestampUtc: now,
            FromState: from,
            ToState: to,
            PreviousPath: prevPath,
            ActivePath: activePath,
            LogicalSessionPreserved: logicalSessionPreserved,
            MigrationGeneration: _migrationCount,
            Reason: reason));
        if (_history.Count > MaxHistoryEntries)
            _history.RemoveAt(0);
    }

    private IrohSessionSnapshot BuildSnapshotLocked() => new(
        SessionId: _sessionId,
        LocalNodeId: LocalNodeId,
        RemoteNodeId: _remoteNodeId,
        IsLogicalSessionAlive: IsAliveState(_state),
        State: _state,
        TransportMode: _transportMode,
        ActivePath: _activePath,
        CandidatePath: _candidatePath,
        MigrationCount: _migrationCount,
        DirectUpgradeCount: _directUpgradeCount,
        DerpFallbackCount: _derpFallbackCount,
        DroppedSessionCount: _droppedSessionCount,
        ConnectedUtc: _connectedUtc,
        LastTransitionUtc: _lastTransitionUtc);

    private static bool IsAliveState(IrohMigrationState state)
        => state is IrohMigrationState.ConnectedDirect
            or IrohMigrationState.ConnectedDerpRelay
            or IrohMigrationState.Migrating;

    private static IrohMigrationState StateForPath(IrohPathKind kind) => kind switch
    {
        IrohPathKind.DirectUdp => IrohMigrationState.ConnectedDirect,
        IrohPathKind.DerpRelay => IrohMigrationState.ConnectedDerpRelay,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Path kind must be DirectUdp or DerpRelay.")
    };

    private static TransportFallbackMode ModeForPath(IrohPathKind kind) => kind switch
    {
        IrohPathKind.DirectUdp => TransportFallbackMode.IrohQuicDirect,
        IrohPathKind.DerpRelay => TransportFallbackMode.IrohDerpRelay,
        _ => TransportFallbackMode.WebSocketFallback
    };

    private static void ValidatePath(IrohNetworkPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path.PathId))
            throw new ArgumentException("PathId cannot be empty.", nameof(path));
        if (path.Kind is not (IrohPathKind.DirectUdp or IrohPathKind.DerpRelay))
            throw new ArgumentException("Path kind must be DirectUdp or DerpRelay.", nameof(path));
        if (string.IsNullOrWhiteSpace(path.Endpoint))
            throw new ArgumentException("Path endpoint cannot be empty.", nameof(path));
    }

    private static string DescribePath(IrohNetworkPath p)
        => p.Kind == IrohPathKind.DerpRelay
            ? $"{p.InterfaceKind}/DERP({p.DerpRegion ?? "auto"})@{p.Endpoint} {p.RttMs}ms"
            : $"{p.InterfaceKind}/DirectUDP@{p.Endpoint} {p.RttMs}ms";
}

internal sealed record IrohSidecarOptions(
    string? BinaryPathOverride = null,
    string? AppDataOverride = null,
    string Alpn = "ftc-switcher/remote/1",
    IReadOnlyList<string>? DerpRelayUrls = null,
    int StartupTimeoutMs = 3000,
    int MaxDatagramBytes = IrohDatagramFrameFragmenter.DefaultMaxDatagramBytes,
    bool SearchDefaultLocations = true);

internal sealed record IrohSidecarLaunchPlan(
    string BinaryPath,
    string PipeName,
    string LocalNodeId,
    string Alpn,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory);

internal sealed record IrohSidecarStartResult(
    bool Started,
    bool IsFallback,
    TransportFallbackMode Mode,
    int? ProcessId,
    bool IsDeElevated,
    bool IsJobAssigned,
    string? BinaryPath,
    string? PipeName,
    string LocalNodeId,
    string Message);

internal sealed record IrohSidecarStatus(
    IrohSidecarState State,
    TransportFallbackMode Mode,
    string LocalNodeId,
    int? ProcessId,
    bool IsDeElevated,
    bool IsJobAssigned,
    string? BinaryPath,
    string? LastMessage);

internal sealed record IrohSidecarIpcEnvelope(
    string Type,
    string? SessionId = null,
    string? NodeId = null,
    string? PathId = null,
    string? PayloadJson = null,
    long TimestampUnixMs = 0)
{
    public string ToJsonLine() => JsonSerializer.Serialize(this, JsonRead.Compact);

    public static IrohSidecarIpcEnvelope? FromJsonLine(string? line)
        => string.IsNullOrWhiteSpace(line) ? null : JsonSerializer.Deserialize<IrohSidecarIpcEnvelope>(line, JsonRead.Compact);
}

/// <summary>
/// Thin process-lifecycle and IPC contract bridge for the optional out-of-process <c>Iroh</c> sidecar (R-01).
/// Strictly launches the sidecar via <see cref="StartupElevationService.TryStartDeElevated"/> (never inheriting
/// an elevated Administrator token) and assigns it to <see cref="HiddenChildProcessJob"/> (<c>KillOnJobClose</c>).
/// When the optional sidecar binary is absent on the machine (or fails to start), silently and gracefully reports
/// <see cref="TransportFallbackMode.WebSocketFallback"/> without throwing or leaving lingering child processes.
/// </summary>
internal sealed class IrohSidecarBridge : IDisposable
{
    public const string DefaultBinaryName = "ftc-iroh-sidecar.exe";
    public const string DefaultSidecarSubDir = "sidecars";

    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeBufferBytes = 64 * 1024;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SecurityAttributes lpSecurityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private readonly object _gate = new();
    private readonly IrohSidecarOptions _options;

    private NamedPipeServerStream? _pipe;
    private Process? _child;
    private HiddenChildProcessJob? _job;
    private IrohSidecarState _state = IrohSidecarState.Stopped;
    private TransportFallbackMode _mode = TransportFallbackMode.WebSocketFallback;
    private string? _resolvedBinaryPath;
    private string? _lastMessage;
    private bool _isDeElevated;
    private bool _isJobAssigned;
    private volatile bool _disposed;

    public string LocalNodeId { get; }
    public IrohConnectionMigrationStateMachine Migration { get; }
    public IrohDatagramFrameReassembler VideoReassembler { get; }

    public IrohSidecarBridge(MobileHostIdentity identity, IrohSidecarOptions? options = null)
        : this(IrohNodeIdCodec.FromHostIdentity(identity), options)
    {
    }

    public IrohSidecarBridge(ReadOnlySpan<byte> localEd25519PublicKey, IrohSidecarOptions? options = null)
        : this(IrohNodeIdCodec.FromPublicKey(localEd25519PublicKey), options)
    {
    }

    public IrohSidecarBridge(string localNodeId, IrohSidecarOptions? options = null)
    {
        if (!IrohNodeIdCodec.IsValid(localNodeId))
            throw new ArgumentException("LocalNodeId must be a valid 64-hex Ed25519 Iroh NodeId.", nameof(localNodeId));

        LocalNodeId = localNodeId.Trim().ToLowerInvariant();
        _options = options ?? new IrohSidecarOptions();
        Migration = new IrohConnectionMigrationStateMachine(LocalNodeId);
        VideoReassembler = new IrohDatagramFrameReassembler();
    }

    public TransportFallbackMode CurrentMode
    {
        get { lock (_gate) return _mode; }
    }

    public IrohSidecarState State
    {
        get { lock (_gate) return _state; }
    }

    public IrohSidecarStatus GetStatus()
    {
        lock (_gate)
        {
            int? pid = null;
            try { if (_child is { HasExited: false } p) pid = p.Id; } catch { }
            return new IrohSidecarStatus(_state, _mode, LocalNodeId, pid, _isDeElevated, _isJobAssigned, _resolvedBinaryPath, _lastMessage);
        }
    }

    internal int MaxDatagramBytes =>
        Math.Clamp(_options.MaxDatagramBytes, IrohDatagramFrameFragmenter.MinMaxDatagramBytes, 65507);

    internal bool TryGetConnectedPipe(out NamedPipeServerStream? pipe)
    {
        lock (_gate)
        {
            if (!_disposed && _state == IrohSidecarState.Running && _pipe is { IsConnected: true } connected)
            {
                pipe = connected;
                return true;
            }
            pipe = null;
            return false;
        }
    }

    internal void ReportDirectUdpMode(string? message = null)
    {
        lock (_gate)
        {
            if (_disposed || _state != IrohSidecarState.Running) return;
            _mode = TransportFallbackMode.IrohQuicDirect;
            if (!string.IsNullOrWhiteSpace(message))
                _lastMessage = message;
        }
    }

    internal IrohSidecarLiveSession OpenLiveSession() => new(this);

    public static string? ResolveSidecarBinaryPath(IrohSidecarOptions? options = null)
    {
        if (!string.IsNullOrWhiteSpace(options?.BinaryPathOverride))
        {
            var explicitPath = Path.GetFullPath(options.BinaryPathOverride.Trim());
            return File.Exists(explicitPath) ? explicitPath : null;
        }

        if (options is { SearchDefaultLocations: false })
            return null;

        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, DefaultSidecarSubDir, DefaultBinaryName),
            Path.Combine(baseDir, DefaultBinaryName)
        };

        try
        {
            var appData = SwitcherSettings.GetAppDataRoot(options?.AppDataOverride);
            candidates.Add(Path.Combine(appData, DefaultSidecarSubDir, DefaultBinaryName));
        }
        catch { }

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    public static IrohSidecarLaunchPlan BuildLaunchPlan(string binaryPath, string localNodeId, string pipeName, IrohSidecarOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(binaryPath))
            throw new ArgumentException("BinaryPath cannot be empty.", nameof(binaryPath));
        if (!IrohNodeIdCodec.IsValid(localNodeId))
            throw new ArgumentException("LocalNodeId must be valid.", nameof(localNodeId));
        if (string.IsNullOrWhiteSpace(pipeName))
            throw new ArgumentException("PipeName cannot be empty.", nameof(pipeName));

        var opts = options ?? new IrohSidecarOptions();
        var alpn = string.IsNullOrWhiteSpace(opts.Alpn) ? "ftc-switcher/remote/1" : opts.Alpn.Trim();
        var fullBinary = Path.GetFullPath(binaryPath);
        var args = new List<string>
        {
            "--pipe", pipeName,
            "--node-id", localNodeId.Trim().ToLowerInvariant(),
            "--alpn", alpn,
            "--parent-pid", Environment.ProcessId.ToString(),
            "--max-datagram", Math.Clamp(opts.MaxDatagramBytes, IrohDatagramFrameFragmenter.MinMaxDatagramBytes, 65507).ToString()
        };

        if (opts.DerpRelayUrls is not null)
        {
            foreach (var url in opts.DerpRelayUrls)
            {
                if (!string.IsNullOrWhiteSpace(url))
                {
                    args.Add("--derp-url");
                    args.Add(url.Trim());
                }
            }
        }

        var workDir = Path.GetDirectoryName(fullBinary) ?? AppContext.BaseDirectory;
        return new IrohSidecarLaunchPlan(fullBinary, pipeName, localNodeId.Trim().ToLowerInvariant(), alpn, args, workDir);
    }

    public static ProcessStartInfo BuildLaunchProcessStartInfo(IrohSidecarLaunchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var psi = new ProcessStartInfo
        {
            FileName = plan.BinaryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = plan.WorkingDirectory
        };
        foreach (var arg in plan.Arguments)
            psi.ArgumentList.Add(arg);
        return psi;
    }

    public IrohSidecarStartResult StartOrFallback()
    {
        if (_disposed)
            return EnterFallbackState(null, "Iroh 侧车桥接已释放，回退至既有 WebSocket 通道。");

        Stop();

        var binaryPath = ResolveSidecarBinaryPath(_options);
        if (string.IsNullOrWhiteSpace(binaryPath) || !File.Exists(binaryPath))
        {
            return EnterFallbackState(
                null,
                $"本机未部署可选 Iroh 侧车二进制（{DefaultBinaryName}），已无感回退至既有 WebSocket 通道。");
        }

        var pipeName = $"FtcSwitcher.IrohSidecar.{Environment.ProcessId}.{Guid.NewGuid():N}";
        NamedPipeServerStream pipe;
        try
        {
            pipe = CreateServerPipe(pipeName);
        }
        catch (Exception ex)
        {
            return EnterFallbackState(binaryPath, $"创建 Iroh 侧车 IPC 命名管道失败（{ex.Message}），已回退至 WebSocket。");
        }

        var plan = BuildLaunchPlan(binaryPath, LocalNodeId, pipeName, _options);
        var psi = BuildLaunchProcessStartInfo(plan);

        // Security invariant: NEVER inherit elevated Administrator token; always launch de-elevated.
        if (!StartupElevationService.TryStartDeElevated(psi, out var child, out var launchReason) || child is null)
        {
            try { pipe.Dispose(); } catch { }
            return EnterFallbackState(binaryPath, $"降权启动 Iroh 侧车失败（{launchReason}），已回退至 WebSocket。");
        }

        // Security & lifecycle invariant: bind to KillOnJobClose Job Object so no orphan sidecar survives.
        var job = new HiddenChildProcessJob();
        bool assigned = job.TryAssign(child);

        bool disposedDuringStart = false;
        lock (_gate)
        {
            if (_disposed)
            {
                disposedDuringStart = true;
            }
            else
            {
                _pipe = pipe;
                _child = child;
                _job = job;
                _resolvedBinaryPath = binaryPath;
                _isDeElevated = true;
                _isJobAssigned = assigned;
                _state = IrohSidecarState.Starting;
            }
        }

        if (disposedDuringStart)
        {
            CleanupHandles(pipe, child, job);
            return EnterFallbackState(binaryPath, "Iroh 侧车桥接已释放，回退至既有 WebSocket 通道。");
        }

        int timeoutMs = Math.Clamp(_options.StartupTimeoutMs, 250, 30_000);
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var connectTask = pipe.WaitForConnectionAsync(cts.Token);
            var exitTask = child.WaitForExitAsync(cts.Token);
            var winner = Task.WhenAny(connectTask, exitTask).GetAwaiter().GetResult();
            if (winner != connectTask || !connectTask.IsCompletedSuccessfully)
            {
                cts.Cancel();
                Stop();
                return EnterFallbackState(binaryPath, "Iroh 侧车未在超时内完成 IPC 握手或提前退出，已回退至 WebSocket。");
            }

            int pid = child.Id;
            lock (_gate)
            {
                _state = IrohSidecarState.Running;
                _mode = TransportFallbackMode.IrohDerpRelay;
                _lastMessage = $"Iroh 侧车已降权启动并握手就绪（PID={pid}, JobAssigned={assigned}）。";
            }

            return new IrohSidecarStartResult(
                Started: true,
                IsFallback: false,
                Mode: TransportFallbackMode.IrohDerpRelay,
                ProcessId: pid,
                IsDeElevated: true,
                IsJobAssigned: assigned,
                BinaryPath: binaryPath,
                PipeName: pipeName,
                LocalNodeId: LocalNodeId,
                Message: $"Iroh 侧车已降权启动并握手就绪（PID={pid}, JobAssigned={assigned}）。");
        }
        catch (Exception ex)
        {
            Stop();
            return EnterFallbackState(binaryPath, $"启动 Iroh 侧车异常（{ex.Message}），已回退至 WebSocket。");
        }
    }

    public void Stop()
    {
        NamedPipeServerStream? pipe;
        Process? child;
        HiddenChildProcessJob? job;

        lock (_gate)
        {
            pipe = _pipe; _pipe = null;
            child = _child; _child = null;
            job = _job; _job = null;
            _isDeElevated = false;
            _isJobAssigned = false;
            if (_state != IrohSidecarState.FallbackWebSocket)
                _state = IrohSidecarState.Stopped;
        }

        CleanupHandles(pipe, child, job);
    }

    private IrohSidecarStartResult EnterFallbackState(string? binaryPath, string reason)
    {
        lock (_gate)
        {
            _resolvedBinaryPath = binaryPath;
            _state = IrohSidecarState.FallbackWebSocket;
            _mode = TransportFallbackMode.WebSocketFallback;
            _isDeElevated = false;
            _isJobAssigned = false;
            _lastMessage = reason;
        }

        Migration.EnterWebSocketFallback(reason);

        return new IrohSidecarStartResult(
            Started: false,
            IsFallback: true,
            Mode: TransportFallbackMode.WebSocketFallback,
            ProcessId: null,
            IsDeElevated: false,
            IsJobAssigned: false,
            BinaryPath: binaryPath,
            PipeName: null,
            LocalNodeId: LocalNodeId,
            Message: reason);
    }

    private static void CleanupHandles(NamedPipeServerStream? pipe, Process? child, HiddenChildProcessJob? job)
    {
        if (pipe is not null)
        {
            try { pipe.Dispose(); } catch { }
        }

        if (child is not null)
        {
            try
            {
                if (!child.HasExited && !child.WaitForExit(300))
                {
                    try { child.Kill(entireProcessTree: true); } catch { }
                    try { child.WaitForExit(800); } catch { }
                }
            }
            catch { }
            finally
            {
                try { child.Dispose(); } catch { }
            }
        }

        try { job?.Dispose(); } catch { }
    }

    private static NamedPipeServerStream CreateServerPipe(string pipeName)
    {
        if (StartupElevationService.IsCurrentProcessElevated())
        {
            var fullName = $@"\\.\pipe\{pipeName}";
            var sid = StartupElevationService.GetCurrentUserSid();
            var sddl = $"D:(A;;GA;;;BA)(A;;GRGW;;;{sid})S:(ML;;NW;;;ME)";
            IntPtr sdPtr = IntPtr.Zero;
            try
            {
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sdPtr, out _))
                    ConvertStringSecurityDescriptorToSecurityDescriptorW("D:(A;;GRGW;;;AU)S:(ML;;NW;;;ME)", 1, out sdPtr, out _);

                if (sdPtr != IntPtr.Zero)
                {
                    var sa = new SecurityAttributes
                    {
                        nLength = Marshal.SizeOf<SecurityAttributes>(),
                        lpSecurityDescriptor = sdPtr,
                        bInheritHandle = false
                    };
                    IntPtr h = CreateNamedPipeW(
                        fullName,
                        PipeAccessDuplex | FileFlagOverlapped | FileFlagFirstPipeInstance,
                        PipeTypeByte | PipeReadModeByte | PipeWait,
                        1,
                        PipeBufferBytes,
                        PipeBufferBytes,
                        0,
                        ref sa);
                    if (h != InvalidHandleValue && h != IntPtr.Zero)
                    {
                        var safeHandle = new SafePipeHandle(h, ownsHandle: true);
                        return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, safeHandle);
                    }
                }
            }
            catch { }
            finally
            {
                if (sdPtr != IntPtr.Zero)
                    try { LocalFree(sdPtr); } catch { }
            }
        }

        return new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: (int)PipeBufferBytes,
            outBufferSize: (int)PipeBufferBytes);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
