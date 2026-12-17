using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace FtcSwitcher;

internal enum RawWsOpcode : byte
{
    Continuation = 0x0,
    Text = 0x1,
    Binary = 0x2,
    Close = 0x8,
    Ping = 0x9,
    Pong = 0xA
}

internal readonly record struct RawWsMessage(RawWsOpcode Opcode, byte[] Payload);

/// <summary>
/// Pure zero-dependency RFC 6455 WebSocket implementation (both Server over existing NetworkStream and Client over ws:// or wss://).
/// Works in trimmed/portable .NET 10 runtimes with zero dependency on System.Net.WebSockets.dll and minimal GC footprint.
/// </summary>
internal sealed class MobileRawWebSocket : IDisposable
{
    private const string WsMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private readonly Stream _stream;
    private readonly TcpClient? _ownedClient;
    private readonly bool _isClient;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _open = true;
    private bool _disposed;

    public bool IsOpen => _open && !_disposed;

    public MobileRawWebSocket(Stream stream, bool isClient, TcpClient? ownedClient = null)
    {
        _stream = stream;
        _isClient = isClient;
        _ownedClient = ownedClient;
    }

    public static string ComputeAcceptKey(string secWebSocketKey) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(secWebSocketKey.Trim() + WsMagicGuid)));

    public static async Task<MobileRawWebSocket> ConnectClientAsync(Uri uri, CancellationToken ct, Dictionary<string, string>? extraHeaders = null)
    {
        var isTls = uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        var port = uri.IsDefaultPort ? (isTls ? 443 : 80) : uri.Port;
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(uri.Host, port, ct).ConfigureAwait(false);
            Stream stream = tcp.GetStream();
            if (isTls)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = uri.Host }, ct).ConfigureAwait(false);
                stream = ssl;
            }

            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            var expectedAccept = ComputeAcceptKey(key);
            var pathAndQuery = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;
            var hostHeader = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{port}";

            var sb = new StringBuilder()
                .Append($"GET {pathAndQuery} HTTP/1.1\r\n")
                .Append($"Host: {hostHeader}\r\n")
                .Append("Upgrade: websocket\r\n")
                .Append("Connection: Upgrade\r\n")
                .Append($"Sec-WebSocket-Key: {key}\r\n")
                .Append("Sec-WebSocket-Version: 13\r\n");
            if (extraHeaders is not null)
                foreach (var kv in extraHeaders) sb.Append($"{kv.Key}: {kv.Value}\r\n");
            sb.Append("\r\n");

            var reqBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(reqBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            // Read HTTP 101 response header
            using var hdrMs = new MemoryStream();
            var b1 = new byte[1];
            int matched = 0;
            while (hdrMs.Length < 16384)
            {
                var r = await stream.ReadAsync(b1, ct).ConfigureAwait(false);
                if (r <= 0) throw new IOException("WebSocket handshake EOF");
                hdrMs.WriteByte(b1[0]);
                matched = (b1[0], matched) switch
                {
                    (13, 0) or (13, 2) => matched + 1,
                    (10, 1) or (10, 3) => matched + 1,
                    (13, _) => 1,
                    _ => 0
                };
                if (matched == 4) break;
            }
            var respText = Encoding.ASCII.GetString(hdrMs.ToArray());
            if (!respText.StartsWith("HTTP/1.1 101", StringComparison.OrdinalIgnoreCase) || !respText.Contains(expectedAccept, StringComparison.Ordinal))
                throw new IOException("WebSocket upgrade rejected: " + respText.Split("\r\n")[0]);

            return new MobileRawWebSocket(stream, isClient: true, ownedClient: tcp);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public Task SendTextAsync(string text, CancellationToken ct) =>
        SendFrameAsync(RawWsOpcode.Text, Encoding.UTF8.GetBytes(text), ct);

    public Task SendBinaryAsync(ReadOnlyMemory<byte> payload, CancellationToken ct) =>
        SendFrameAsync(RawWsOpcode.Binary, payload, ct);

    public async Task SendFrameAsync(RawWsOpcode opcode, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (!IsOpen) return;
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsOpen) return;
            var len = payload.Length;
            int hdrSize = 2 + (len < 126 ? 0 : len <= 65535 ? 2 : 8) + (_isClient ? 4 : 0);
            var frame = new byte[hdrSize + len];
            frame[0] = (byte)(0x80 | (byte)opcode);
            int pos = 2;
            byte maskBit = _isClient ? (byte)0x80 : (byte)0x00;
            if (len < 126)
            {
                frame[1] = (byte)(maskBit | len);
            }
            else if (len <= 65535)
            {
                frame[1] = (byte)(maskBit | 126);
                BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), (ushort)len);
                pos = 4;
            }
            else
            {
                frame[1] = (byte)(maskBit | 127);
                BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(2, 8), (ulong)len);
                pos = 10;
            }

            if (_isClient)
            {
                Span<byte> mask = stackalloc byte[4];
                RandomNumberGenerator.Fill(mask);
                mask.CopyTo(frame.AsSpan(pos, 4));
                pos += 4;
                var src = payload.Span;
                for (int i = 0; i < len; i++)
                    frame[pos + i] = (byte)(src[i] ^ mask[i & 3]);
            }
            else if (len > 0)
            {
                payload.Span.CopyTo(frame.AsSpan(pos));
            }

            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            _open = false;
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<RawWsMessage?> ReceiveMessageAsync(CancellationToken ct, int maxPayloadBytes = 16 * 1024 * 1024)
    {
        using var assembled = new MemoryStream();
        RawWsOpcode initialOpcode = RawWsOpcode.Text;
        bool hasInitial = false;
        var hdr = new byte[2];
        var ext = new byte[8];
        var mask = new byte[4];

        while (IsOpen && !ct.IsCancellationRequested)
        {
            if (!await ReadExactAsync(hdr, 0, 2, ct).ConfigureAwait(false)) { _open = false; return null; }
            bool fin = (hdr[0] & 0x80) != 0;
            var opcode = (RawWsOpcode)(hdr[0] & 0x0F);
            bool masked = (hdr[1] & 0x80) != 0;
            long len = hdr[1] & 0x7F;
            if (len == 126)
            {
                if (!await ReadExactAsync(ext, 0, 2, ct).ConfigureAwait(false)) { _open = false; return null; }
                len = BinaryPrimitives.ReadUInt16BigEndian(ext.AsSpan(0, 2));
            }
            else if (len == 127)
            {
                if (!await ReadExactAsync(ext, 0, 8, ct).ConfigureAwait(false)) { _open = false; return null; }
                len = (long)BinaryPrimitives.ReadUInt64BigEndian(ext.AsSpan(0, 8));
            }

            if (len < 0 || len > maxPayloadBytes || assembled.Length + len > maxPayloadBytes)
            {
                _open = false;
                return null;
            }

            if (masked && !await ReadExactAsync(mask, 0, 4, ct).ConfigureAwait(false)) { _open = false; return null; }

            var payload = len > 0 ? new byte[len] : Array.Empty<byte>();
            if (len > 0 && !await ReadExactAsync(payload, 0, (int)len, ct).ConfigureAwait(false)) { _open = false; return null; }
            if (masked)
            {
                for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];
            }

            if (opcode == RawWsOpcode.Close)
            {
                _open = false;
                try { await SendFrameAsync(RawWsOpcode.Close, ReadOnlyMemory<byte>.Empty, CancellationToken.None).ConfigureAwait(false); } catch { }
                return null;
            }
            if (opcode == RawWsOpcode.Ping)
            {
                try { await SendFrameAsync(RawWsOpcode.Pong, payload, ct).ConfigureAwait(false); } catch { }
                continue;
            }
            if (opcode == RawWsOpcode.Pong) continue;

            if (!hasInitial && opcode != RawWsOpcode.Continuation)
            {
                initialOpcode = opcode;
                hasInitial = true;
            }
            if (payload.Length > 0) assembled.Write(payload, 0, payload.Length);
            if (fin && hasInitial) return new RawWsMessage(initialOpcode, assembled.ToArray());
        }
        return null;
    }

    public async Task CloseAsync(CancellationToken ct = default)
    {
        if (!_open) return;
        try { await SendFrameAsync(RawWsOpcode.Close, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false); } catch { }
        _open = false;
    }

    private async Task<bool> ReadExactAsync(byte[] buf, int offset, int count, CancellationToken ct)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            int n = await _stream.ReadAsync(buf.AsMemory(offset + readTotal, count - readTotal), ct).ConfigureAwait(false);
            if (n <= 0) return false;
            readTotal += n;
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _open = false;
        try { if (_ownedClient is not null) { _stream.Dispose(); _ownedClient.Dispose(); } } catch { }
        _writeLock.Dispose();
    }
}
