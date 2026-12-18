using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace FtcSwitcher.Remote;

internal sealed record IrohSidecarHelloInfo(
    string NodeId,
    string Alpn,
    string UdpEndpoint,
    int ProtocolVersion,
    int ProcessId,
    int MaxDatagramBytes,
    IReadOnlyList<string> Codecs,
    IReadOnlyList<string> DerpUrls);

internal sealed record IrohSidecarPongInfo(
    string UdpEndpoint,
    int ProcessId,
    long TxDatagrams,
    long TxFrames,
    long RxDatagrams,
    long Migrations,
    long CasCompressCalls,
    long CasDecompressCalls);

internal sealed record IrohSidecarSendFrameResult(
    ulong FrameSeq,
    int FragmentCount,
    int TotalBytesSent,
    string TargetUdp);

internal sealed record IrohSidecarPathMigrationResult(
    string PathId,
    string OldUdpEndpoint,
    string NewUdpEndpoint,
    IrohNetworkInterfaceKind InterfaceKind,
    string Reason,
    string? LogicalSessionId,
    int SidecarMigrationCount,
    IrohSessionSnapshot MigrationSnapshot);

internal sealed record IrohSidecarCasCompressionResult(
    string Codec,
    int RawBytes,
    int CompressedBytes,
    double Ratio,
    byte[] Data);

internal sealed record IrohSidecarDatagramEvent(
    string RemoteUdp,
    string LocalUdp,
    byte[] RawDatagram,
    IrohDatagramIngestResult IngestResult);

/// <summary>
/// Full-duplex JSON-Line NamedPipe IPC session attached to a running <see cref="IrohSidecarBridge"/>.
/// Feeds incoming Rust <c>datagram_rx</c> UDP packets directly into <see cref="IrohSidecarBridge.VideoReassembler"/>
/// to guarantee cross-language binary interoperability for the 32-byte <c>FTDG</c> header, and exposes
/// async RPC wrappers for UDP frame transmit, live UDP path migration, and Rust CAS compression.
/// </summary>
internal sealed class IrohSidecarLiveSession : IDisposable, IAsyncDisposable
{
    private const int MaxIpcLineBytes = 32 * 1024 * 1024;
    private static readonly TimeSpan DefaultRpcTimeout = TimeSpan.FromSeconds(10);

    private readonly IrohSidecarBridge _bridge;
    private readonly NamedPipeServerStream _pipe;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _loopCts = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IrohSidecarIpcEnvelope>> _pending = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<IrohSidecarHelloInfo> _helloTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<IrohReassembledFrame> _reassembledFrames = Channel.CreateBounded<IrohReassembledFrame>(
        new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = true
        });
    private readonly Task _readerTask;

    private long _reqSeq;
    private int _migrationSeq;
    private volatile IrohSidecarHelloInfo? _helloInfo;
    private volatile string? _currentUdpEndpoint;
    private volatile bool _closed;
    private int _disposed;

    public IrohSidecarLiveSession(IrohSidecarBridge bridge)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        if (!bridge.TryGetConnectedPipe(out var pipe) || pipe is null)
            throw new InvalidOperationException("Iroh 侧车尚未运行或 IPC 命名管道未连接。");

        _pipe = pipe;
        _readerTask = Task.Run(() => ReadLoopAsync(_loopCts.Token));
    }

    public IrohSidecarBridge Bridge => _bridge;
    public IrohSidecarHelloInfo? HelloInfo => _helloInfo;
    public string? CurrentUdpEndpoint => _currentUdpEndpoint;
    public bool IsConnected =>
        Volatile.Read(ref _disposed) == 0
        && !_closed
        && _pipe.IsConnected
        && _bridge.State == IrohSidecarState.Running;

    public event Action<IrohSidecarDatagramEvent>? DatagramReceived;
    public event Action<IrohReassembledFrame>? VideoFrameReassembled;

    public async Task<IrohSidecarHelloInfo> HandshakeHelloAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        using var linked = CreateLinkedTimeoutCts(ct, DefaultRpcTimeout);
        var hello = await _helloTcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        if (!string.Equals(hello.NodeId, _bridge.LocalNodeId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"侧车 hello NodeId 不匹配：期望 {_bridge.LocalNodeId}，实际 {hello.NodeId}。");
        if (string.IsNullOrWhiteSpace(hello.UdpEndpoint))
            throw new InvalidDataException("侧车 hello 缺少有效的 udpEndpoint。");

        _bridge.ReportDirectUdpMode($"Iroh 侧车握手完成（UDP={hello.UdpEndpoint}, PID={hello.ProcessId}）。");
        return hello;
    }

    public async Task<IrohSidecarPongInfo> PingAsync(CancellationToken ct = default)
    {
        var reqId = NextReqId("ping");
        var reply = await SendRequestAsync("ping", reqId, new { reqId }, ct: ct).ConfigureAwait(false);
        using var doc = ParsePayloadOrThrow(reply, "pong");
        var root = doc.RootElement;
        EnsurePayloadOk(root, "ping");

        var udp = JsonRead.Str(root, "udpEndpoint") ?? _currentUdpEndpoint ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(udp))
            _currentUdpEndpoint = udp;

        return new IrohSidecarPongInfo(
            UdpEndpoint: udp,
            ProcessId: (int)(JsonRead.Long(root, "pid") ?? 0),
            TxDatagrams: JsonRead.Long(root, "txDatagrams") ?? 0,
            TxFrames: JsonRead.Long(root, "txFrames") ?? 0,
            RxDatagrams: JsonRead.Long(root, "rxDatagrams") ?? 0,
            Migrations: JsonRead.Long(root, "migrations") ?? 0,
            CasCompressCalls: JsonRead.Long(root, "casCompressCalls") ?? 0,
            CasDecompressCalls: JsonRead.Long(root, "casDecompressCalls") ?? 0);
    }

    public async Task<IrohSidecarSendFrameResult> SendVideoFrameOverUdpAsync(
        string targetUdpEndpoint,
        ulong frameSeq,
        ReadOnlyMemory<byte> payload,
        bool isKeyFrame,
        long timestampUs = 0,
        byte channel = IrohDatagramHeader.VideoChannel,
        int? maxDatagramBytes = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetUdpEndpoint))
            throw new ArgumentException("targetUdpEndpoint 不能为空。", nameof(targetUdpEndpoint));
        if (payload.IsEmpty)
            throw new ArgumentException("视频帧载荷不能为空。", nameof(payload));

        var reqId = NextReqId("tx");
        var reqPayload = new
        {
            reqId,
            targetUdp = targetUdpEndpoint.Trim(),
            frameSeq,
            isKeyFrame,
            timestampUs,
            channel,
            maxDatagramBytes = maxDatagramBytes ?? _bridge.MaxDatagramBytes,
            payloadBase64 = Convert.ToBase64String(payload.Span)
        };

        var reply = await SendRequestAsync("send_datagram", reqId, reqPayload, ct: ct).ConfigureAwait(false);
        using var doc = ParsePayloadOrThrow(reply, "send_datagram_ack");
        var root = doc.RootElement;
        EnsurePayloadOk(root, "send_datagram");

        return new IrohSidecarSendFrameResult(
            FrameSeq: (ulong)(JsonRead.Long(root, "frameSeq") ?? (long)frameSeq),
            FragmentCount: (int)(JsonRead.Long(root, "fragmentCount") ?? 0),
            TotalBytesSent: (int)(JsonRead.Long(root, "totalBytesSent") ?? 0),
            TargetUdp: JsonRead.Str(root, "targetUdp") ?? targetUdpEndpoint.Trim());
    }

    public async Task<IrohSidecarPathMigrationResult> MigrateUdpPathAsync(
        string newBindAddr = "127.0.0.1:0",
        IrohNetworkInterfaceKind interfaceKind = IrohNetworkInterfaceKind.Cellular5G,
        string? reason = null,
        int measuredRttMs = 15,
        CancellationToken ct = default)
    {
        var bind = string.IsNullOrWhiteSpace(newBindAddr) ? "127.0.0.1:0" : newBindAddr.Trim();
        var effectiveReason = string.IsNullOrWhiteSpace(reason) ? "live_udp_path_migration" : reason.Trim();
        var newPathId = $"udp-mig-{Interlocked.Increment(ref _migrationSeq)}";

        var beforeSnap = _bridge.Migration.GetSnapshot();
        if (beforeSnap.IsLogicalSessionAlive)
        {
            var candidate = new IrohNetworkPath(
                PathId: newPathId,
                Kind: IrohPathKind.DirectUdp,
                InterfaceKind: interfaceKind,
                Endpoint: bind,
                RttMs: Math.Max(0, measuredRttMs),
                IsValidated: false);
            _bridge.Migration.BeginPathMigration(candidate, effectiveReason);
        }

        var reqId = NextReqId("mig");
        var reqPayload = new
        {
            reqId,
            newBindAddr = bind,
            interfaceKind = interfaceKind.ToString(),
            reason = effectiveReason,
            logicalSessionId = string.IsNullOrEmpty(beforeSnap.SessionId) ? null : beforeSnap.SessionId
        };

        var reply = await SendRequestAsync("migrate_path", reqId, reqPayload, pathId: newPathId, ct: ct).ConfigureAwait(false);
        using var doc = ParsePayloadOrThrow(reply, "path_migrated");
        var root = doc.RootElement;
        EnsurePayloadOk(root, "migrate_path");

        var oldUdp = JsonRead.Str(root, "oldUdpEndpoint") ?? _currentUdpEndpoint ?? string.Empty;
        var newUdp = JsonRead.Str(root, "newUdpEndpoint")
            ?? throw new InvalidDataException("path_migrated 缺少 newUdpEndpoint。");
        var sidecarMigCount = (int)(JsonRead.Long(root, "migrationCount") ?? 0);
        var resolvedPathId = string.IsNullOrWhiteSpace(reply.PathId) ? newPathId : reply.PathId!;

        _currentUdpEndpoint = newUdp;

        IrohSessionSnapshot afterSnap;
        if (beforeSnap.IsLogicalSessionAlive)
        {
            var validated = new IrohNetworkPath(
                PathId: resolvedPathId,
                Kind: IrohPathKind.DirectUdp,
                InterfaceKind: interfaceKind,
                Endpoint: newUdp,
                RttMs: Math.Max(0, measuredRttMs),
                IsValidated: true);
            afterSnap = _bridge.Migration.SwitchPath(validated, effectiveReason);
        }
        else
        {
            afterSnap = _bridge.Migration.GetSnapshot();
        }

        _bridge.ReportDirectUdpMode($"Iroh 侧车已完成真实 UDP 路径迁移（{oldUdp} -> {newUdp}）。");

        return new IrohSidecarPathMigrationResult(
            PathId: resolvedPathId,
            OldUdpEndpoint: oldUdp,
            NewUdpEndpoint: newUdp,
            InterfaceKind: interfaceKind,
            Reason: effectiveReason,
            LogicalSessionId: string.IsNullOrEmpty(afterSnap.SessionId) ? null : afterSnap.SessionId,
            SidecarMigrationCount: sidecarMigCount,
            MigrationSnapshot: afterSnap);
    }

    public async Task<IrohSidecarCasCompressionResult> CompressChunkAsync(
        ReadOnlyMemory<byte> rawData,
        int level = 3,
        CancellationToken ct = default)
    {
        var reqId = NextReqId("zc");
        var reqPayload = new
        {
            reqId,
            level = Math.Clamp(level, 1, 9),
            dataBase64 = Convert.ToBase64String(rawData.Span)
        };

        var reply = await SendRequestAsync("cas_compress", reqId, reqPayload, ct: ct).ConfigureAwait(false);
        using var doc = ParsePayloadOrThrow(reply, "cas_compress_ack");
        var root = doc.RootElement;
        EnsurePayloadOk(root, "cas_compress");

        var b64 = root.TryGetProperty("dataBase64", out var dataProp) && dataProp.ValueKind == JsonValueKind.String
            ? dataProp.GetString() ?? string.Empty
            : throw new InvalidDataException("cas_compress_ack 缺少 dataBase64。");
        var bytes = string.IsNullOrEmpty(b64) ? Array.Empty<byte>() : Convert.FromBase64String(b64);
        var codec = JsonRead.Str(root, "codec") ?? "ftc-zstd-lz";
        var rawBytes = (int)(JsonRead.Long(root, "rawBytes") ?? rawData.Length);
        var compressedBytes = (int)(JsonRead.Long(root, "compressedBytes") ?? bytes.Length);
        var ratio = JsonRead.Double(root, "ratio") ?? (rawBytes == 0 ? 0.0 : (double)compressedBytes / rawBytes);

        return new IrohSidecarCasCompressionResult(codec, rawBytes, compressedBytes, ratio, bytes);
    }

    public async Task<byte[]> DecompressChunkAsync(
        ReadOnlyMemory<byte> compressedData,
        int expectedRawLength,
        CancellationToken ct = default)
    {
        if (expectedRawLength < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedRawLength));

        var reqId = NextReqId("zd");
        var reqPayload = new
        {
            reqId,
            expectedRawLength,
            dataBase64 = Convert.ToBase64String(compressedData.Span)
        };

        var reply = await SendRequestAsync("cas_decompress", reqId, reqPayload, ct: ct).ConfigureAwait(false);
        using var doc = ParsePayloadOrThrow(reply, "cas_decompress_ack");
        var root = doc.RootElement;
        EnsurePayloadOk(root, "cas_decompress");

        var b64 = root.TryGetProperty("dataBase64", out var dataProp) && dataProp.ValueKind == JsonValueKind.String
            ? dataProp.GetString() ?? string.Empty
            : throw new InvalidDataException("cas_decompress_ack 缺少 dataBase64。");
        var bytes = string.IsNullOrEmpty(b64) ? Array.Empty<byte>() : Convert.FromBase64String(b64);
        if (bytes.Length != expectedRawLength)
            throw new InvalidDataException($"侧车解压长度不匹配：期望 {expectedRawLength}，实际 {bytes.Length}。");
        return bytes;
    }

    public ValueTask<IrohReassembledFrame> ReadNextReassembledFrameAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return _reassembledFrames.Reader.ReadAsync(ct);
    }

    public async Task<bool> ShutdownAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || _closed)
            return true;

        var wait = timeout ?? TimeSpan.FromSeconds(2);
        bool acked = false;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(wait);
            var reqId = NextReqId("bye");
            var reply = await SendRequestAsync("shutdown", reqId, new { reqId }, ct: linked.Token).ConfigureAwait(false);
            acked = string.Equals(reply.Type, "bye", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            acked = false;
        }
        finally
        {
            _closed = true;
            try { _loopCts.Cancel(); } catch { }
            try { await _readerTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        }

        return acked;
    }

    private async Task<IrohSidecarIpcEnvelope> SendRequestAsync(
        string type,
        string reqId,
        object payloadObj,
        string? nodeId = null,
        string? pathId = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (_closed || !_pipe.IsConnected)
            throw new IOException("Iroh 侧车 IPC 会话已关闭。");

        var tcs = new TaskCompletionSource<IrohSidecarIpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(reqId, tcs))
            throw new InvalidOperationException($"重复的 IPC 请求 ID：{reqId}");

        using var linked = CreateLinkedTimeoutCts(ct, DefaultRpcTimeout);
        try
        {
            var payloadJson = JsonSerializer.Serialize(payloadObj, JsonRead.Compact);
            var envelope = new IrohSidecarIpcEnvelope(
                Type: type,
                SessionId: reqId,
                NodeId: nodeId ?? _bridge.LocalNodeId,
                PathId: pathId,
                PayloadJson: payloadJson,
                TimestampUnixMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var lineBytes = AtomicIo.Utf8NoBom.GetBytes(envelope.ToJsonLine() + "\n");

            await _writeLock.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await _pipe.WriteAsync(lineBytes, linked.Token).ConfigureAwait(false);
                await _pipe.FlushAsync(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            return await tcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(reqId, out _);
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var chunkBuf = new byte[16 * 1024];
        using var lineBuf = new MemoryStream(4096);

        try
        {
            while (!ct.IsCancellationRequested && _pipe.IsConnected)
            {
                int read = await _pipe.ReadAsync(chunkBuf.AsMemory(0, chunkBuf.Length), ct).ConfigureAwait(false);
                if (read <= 0)
                    break;

                int start = 0;
                for (int i = 0; i < read; i++)
                {
                    if (chunkBuf[i] == (byte)'\n')
                    {
                        int segLen = i - start;
                        if (segLen > 0)
                            lineBuf.Write(chunkBuf, start, segLen);

                        ProcessRawLine(lineBuf);
                        lineBuf.SetLength(0);
                        start = i + 1;
                    }
                }

                if (start < read)
                {
                    int rem = read - start;
                    if (lineBuf.Length + rem > MaxIpcLineBytes)
                        throw new InvalidDataException("侧车 IPC 单行超出最大允许大小。");
                    lineBuf.Write(chunkBuf, start, rem);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _closed = true;
            var disconnectEx = new IOException("Iroh 侧车 IPC 命名管道已关闭或断开。");
            _helloTcs.TrySetException(disconnectEx);
            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var waiter))
                    waiter.TrySetException(disconnectEx);
            }
            _reassembledFrames.Writer.TryComplete();
        }
    }

    private void ProcessRawLine(MemoryStream lineBuf)
    {
        int len = (int)lineBuf.Length;
        if (len == 0) return;

        var raw = lineBuf.GetBuffer();
        if (raw[len - 1] == (byte)'\r')
            len--;
        if (len == 0) return;

        var line = Encoding.UTF8.GetString(raw, 0, len);
        IrohSidecarIpcEnvelope? env;
        try
        {
            env = IrohSidecarIpcEnvelope.FromJsonLine(line);
        }
        catch
        {
            return;
        }
        if (env is null || string.IsNullOrWhiteSpace(env.Type))
            return;

        switch (env.Type.ToLowerInvariant())
        {
            case "hello":
                HandleHelloEnvelope(env);
                break;
            case "datagram_rx":
                HandleDatagramRxEnvelope(env);
                break;
            default:
                if (string.Equals(env.Type, "bye", StringComparison.OrdinalIgnoreCase))
                    _closed = true;
                CompletePendingRequest(env);
                break;
        }
    }

    private void HandleHelloEnvelope(IrohSidecarIpcEnvelope env)
    {
        try
        {
            using var doc = ParsePayloadOrThrow(env, "hello");
            var root = doc.RootElement;
            var nodeId = JsonRead.Str(root, "nodeId") ?? env.NodeId ?? string.Empty;
            var alpn = JsonRead.Str(root, "alpn") ?? string.Empty;
            var udp = JsonRead.Str(root, "udpEndpoint") ?? string.Empty;
            var proto = (int)(JsonRead.Long(root, "protocolVersion") ?? 1);
            var pid = (int)(JsonRead.Long(root, "pid") ?? 0);
            var maxDgram = (int)(JsonRead.Long(root, "maxDatagramBytes") ?? _bridge.MaxDatagramBytes);
            var codecs = ReadStringArray(root, "codecs");
            var derpUrls = ReadStringArray(root, "derpUrls");

            var info = new IrohSidecarHelloInfo(nodeId, alpn, udp, proto, pid, maxDgram, codecs, derpUrls);
            _helloInfo = info;
            if (!string.IsNullOrWhiteSpace(udp))
                _currentUdpEndpoint = udp;
            _helloTcs.TrySetResult(info);
        }
        catch (Exception ex)
        {
            _helloTcs.TrySetException(ex);
        }
    }

    private void HandleDatagramRxEnvelope(IrohSidecarIpcEnvelope env)
    {
        if (string.IsNullOrWhiteSpace(env.PayloadJson))
            return;

        try
        {
            using var doc = JsonDocument.Parse(env.PayloadJson);
            var root = doc.RootElement;
            var b64 = JsonRead.Str(root, "datagramBase64");
            if (string.IsNullOrWhiteSpace(b64))
                return;

            var rawDatagram = Convert.FromBase64String(b64);
            var remoteUdp = JsonRead.Str(root, "remoteUdp") ?? string.Empty;
            var localUdp = JsonRead.Str(root, "localUdp") ?? _currentUdpEndpoint ?? string.Empty;

            var ingest = _bridge.VideoReassembler.Ingest(rawDatagram);
            var ev = new IrohSidecarDatagramEvent(remoteUdp, localUdp, rawDatagram, ingest);
            try { DatagramReceived?.Invoke(ev); } catch { }

            if (ingest.Status == IrohDatagramIngestStatus.Completed && ingest.Frame is not null)
            {
                _reassembledFrames.Writer.TryWrite(ingest.Frame);
                try { VideoFrameReassembled?.Invoke(ingest.Frame); } catch { }
            }
        }
        catch
        {
        }
    }

    private void CompletePendingRequest(IrohSidecarIpcEnvelope env)
    {
        string? reqId = env.SessionId;
        if (string.IsNullOrWhiteSpace(reqId) && !string.IsNullOrWhiteSpace(env.PayloadJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(env.PayloadJson);
                reqId = JsonRead.Str(doc.RootElement, "reqId");
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(reqId) && _pending.TryRemove(reqId, out var tcs))
            tcs.TrySetResult(env);
    }

    private string NextReqId(string prefix) =>
        $"{prefix}-{Interlocked.Increment(ref _reqSeq):x8}";

    private static JsonDocument ParsePayloadOrThrow(IrohSidecarIpcEnvelope env, string expectedType)
    {
        if (string.IsNullOrWhiteSpace(env.PayloadJson))
            throw new InvalidDataException($"侧车回复 {expectedType} 缺少 PayloadJson。");
        return JsonDocument.Parse(env.PayloadJson);
    }

    private static void EnsurePayloadOk(JsonElement root, string command)
    {
        if (root.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.False)
        {
            var err = JsonRead.Str(root, "error") ?? "未知侧车错误";
            throw new InvalidOperationException($"Iroh 侧车执行 {command} 失败：{err}");
        }
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                list.Add(s);
        }
        return list;
    }

    private static CancellationTokenSource CreateLinkedTimeoutCts(CancellationToken ct, TimeSpan timeout)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!ct.CanBeCanceled)
            linked.CancelAfter(timeout);
        return linked;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _closed = true;
        try { _loopCts.Cancel(); } catch { }
        try { _readerTask.Wait(300); } catch { }
        try { _loopCts.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _closed = true;
        try { _loopCts.Cancel(); } catch { }
        try { await _readerTask.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
        try { _loopCts.Dispose(); } catch { }
    }
}
