using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record IceCandidateInfo(string Type, string Ip, int Port, int Priority, string? Protocol = "udp");

internal sealed record StunMappedAddress(string Ip, int Port, bool Success, string? Error = null);

/// <summary>
/// RFC 5389 STUN + RFC 5766 TURN wire-level codec (zero external NuGet dependencies).
/// Supports public XOR-MAPPED-ADDRESS discovery for UDP hole-punching and authenticated TURN Allocate /
/// CreatePermission / SendIndication / DataIndication for symmetric NAT seamless fallback.
/// </summary>
internal static class MobileStunTurnCodec
{
    public const uint MagicCookie = 0x2112A442;
    public const ushort MsgBindingRequest = 0x0001;
    public const ushort MsgBindingResponse = 0x0101;
    public const ushort MsgAllocateRequest = 0x0003;
    public const ushort MsgAllocateResponse = 0x0103;
    public const ushort MsgAllocateError = 0x0113;
    public const ushort MsgCreatePermissionRequest = 0x0008;
    public const ushort MsgCreatePermissionResponse = 0x0108;
    public const ushort MsgSendIndication = 0x0016;
    public const ushort MsgDataIndication = 0x0017;

    public const ushort AttrMappedAddress = 0x0001;
    public const ushort AttrUsername = 0x0006;
    public const ushort AttrMessageIntegrity = 0x0008;
    public const ushort AttrErrorCode = 0x0009;
    public const ushort AttrXorPeerAddress = 0x0012;
    public const ushort AttrData = 0x0013;
    public const ushort AttrRealm = 0x0014;
    public const ushort AttrNonce = 0x0015;
    public const ushort AttrXorRelayedAddress = 0x0016;
    public const ushort AttrRequestedTransport = 0x0019;
    public const ushort AttrXorMappedAddress = 0x0020;

    public static byte[] BuildBindingRequest(out byte[] transactionId)
    {
        transactionId = RandomNumberGenerator.GetBytes(12);
        var pkt = new byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(0, 2), MsgBindingRequest);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), MagicCookie);
        transactionId.CopyTo(pkt.AsSpan(8, 12));
        return pkt;
    }

    public static bool TryParseStunPacket(ReadOnlySpan<byte> data, out ushort msgType, out byte[] txId, out Dictionary<ushort, byte[]> attrs)
    {
        msgType = 0;
        txId = Array.Empty<byte>();
        attrs = new Dictionary<ushort, byte[]>();
        if (data.Length < 20) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(data[4..8]) != MagicCookie) return false;

        msgType = BinaryPrimitives.ReadUInt16BigEndian(data[0..2]);
        int bodyLen = BinaryPrimitives.ReadUInt16BigEndian(data[2..4]);
        if (20 + bodyLen > data.Length) return false;
        txId = data[8..20].ToArray();

        int pos = 20;
        int end = 20 + bodyLen;
        while (pos + 4 <= end)
        {
            var attrType = BinaryPrimitives.ReadUInt16BigEndian(data[pos..(pos + 2)]);
            var attrLen = BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 2)..(pos + 4)]);
            pos += 4;
            if (pos + attrLen > end) break;
            attrs[attrType] = data[pos..(pos + attrLen)].ToArray();
            pos += (attrLen + 3) & ~3;
        }
        return true;
    }

    public static bool TryParseXorAddress(ReadOnlySpan<byte> attr, out string ip, out int port)
    {
        ip = string.Empty;
        port = 0;
        if (attr.Length < 8 || attr[1] != 0x01) return false; // IPv4
        var xPort = BinaryPrimitives.ReadUInt16BigEndian(attr[2..4]);
        port = xPort ^ (int)(MagicCookie >> 16);
        Span<byte> cookie = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(cookie, MagicCookie);
        Span<byte> ipBytes = stackalloc byte[4];
        for (int i = 0; i < 4; i++) ipBytes[i] = (byte)(attr[4 + i] ^ cookie[i]);
        ip = new IPAddress(ipBytes).ToString();
        return true;
    }

    public static byte[] EncodeXorAddress(IPAddress addr, int port)
    {
        var ipBytes = addr.GetAddressBytes();
        if (ipBytes.Length != 4) throw new ArgumentException("Only IPv4 is supported for XOR address.");
        var buf = new byte[8];
        buf[0] = 0x00;
        buf[1] = 0x01; // IPv4
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), (ushort)(port ^ (int)(MagicCookie >> 16)));
        Span<byte> cookie = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(cookie, MagicCookie);
        for (int i = 0; i < 4; i++) buf[4 + i] = (byte)(ipBytes[i] ^ cookie[i]);
        return buf;
    }

    public static byte[] BuildTurnAllocateRequest(out byte[] txId, string? username = null, string? realm = null, string? nonce = null, string? password = null)
    {
        txId = RandomNumberGenerator.GetBytes(12);
        var attrs = new List<(ushort Type, byte[] Value)>
        {
            (AttrRequestedTransport, [17, 0, 0, 0]) // UDP = 17
        };
        return BuildStunMessage(MsgAllocateRequest, txId, attrs, username, realm, nonce, password);
    }

    public static byte[] BuildTurnCreatePermissionRequest(IPAddress peerIp, int peerPort, string username, string realm, string nonce, string password, out byte[] txId)
    {
        txId = RandomNumberGenerator.GetBytes(12);
        var attrs = new List<(ushort Type, byte[] Value)>
        {
            (AttrXorPeerAddress, EncodeXorAddress(peerIp, peerPort))
        };
        return BuildStunMessage(MsgCreatePermissionRequest, txId, attrs, username, realm, nonce, password);
    }

    public static byte[] BuildTurnSendIndication(IPAddress peerIp, int peerPort, ReadOnlySpan<byte> payload)
    {
        var txId = RandomNumberGenerator.GetBytes(12);
        var attrs = new List<(ushort Type, byte[] Value)>
        {
            (AttrXorPeerAddress, EncodeXorAddress(peerIp, peerPort)),
            (AttrData, payload.ToArray())
        };
        return BuildStunMessage(MsgSendIndication, txId, attrs);
    }

    public static bool TryExtractTurnDataIndication(ReadOnlySpan<byte> packet, out IPEndPoint? peer, out byte[] payload)
    {
        peer = null;
        payload = Array.Empty<byte>();
        if (!TryParseStunPacket(packet, out var msgType, out _, out var attrs) || msgType != MsgDataIndication)
            return false;
        if (!attrs.TryGetValue(AttrXorPeerAddress, out var peerAttr) || !TryParseXorAddress(peerAttr, out var ip, out var port))
            return false;
        if (!attrs.TryGetValue(AttrData, out var data)) return false;
        peer = new IPEndPoint(IPAddress.Parse(ip), port);
        payload = data;
        return true;
    }

    private static byte[] BuildStunMessage(
        ushort msgType,
        byte[] txId,
        List<(ushort Type, byte[] Value)> attrs,
        string? username = null,
        string? realm = null,
        string? nonce = null,
        string? password = null)
    {
        using var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(header[0..2], msgType);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], 0);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..8], MagicCookie);
        txId.CopyTo(header[8..20]);
        ms.Write(header);

        void WriteAttr(ushort type, ReadOnlySpan<byte> val)
        {
            Span<byte> ah = stackalloc byte[4];
            BinaryPrimitives.WriteUInt16BigEndian(ah[0..2], type);
            BinaryPrimitives.WriteUInt16BigEndian(ah[2..4], (ushort)val.Length);
            ms.Write(ah);
            ms.Write(val);
            int pad = (4 - (val.Length % 4)) % 4;
            for (int i = 0; i < pad; i++) ms.WriteByte(0);
        }

        foreach (var (t, v) in attrs) WriteAttr(t, v);

        var useAuth = !string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(realm) && !string.IsNullOrEmpty(nonce) && password is not null;
        if (useAuth)
        {
            WriteAttr(AttrUsername, Encoding.UTF8.GetBytes(username!));
            WriteAttr(AttrRealm, Encoding.UTF8.GetBytes(realm!));
            WriteAttr(AttrNonce, Encoding.UTF8.GetBytes(nonce!));

            // Set STUN length INCLUDING MESSAGE-INTEGRITY (24 bytes) before computing HMAC-SHA1
            var bufBeforeHmac = ms.ToArray();
            var lengthWithIntegrity = (ushort)(bufBeforeHmac.Length - 20 + 24);
            BinaryPrimitives.WriteUInt16BigEndian(bufBeforeHmac.AsSpan(2, 2), lengthWithIntegrity);

            var key = MD5.HashData(Encoding.UTF8.GetBytes($"{username}:{realm}:{password}"));
            var hmac = HMACSHA1.HashData(key, bufBeforeHmac);
            WriteAttr(AttrMessageIntegrity, hmac);
        }

        var finalBytes = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(finalBytes.AsSpan(2, 2), (ushort)(finalBytes.Length - 20));
        return finalBytes;
    }

    public static async Task<StunMappedAddress> QueryStunMappedAddressAsync(UdpClient udp, string stunHostPort, CancellationToken ct)
    {
        try
        {
            var (host, port) = ParseHostPort(stunHostPort, 3478);
            var ips = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            var ipv4 = ips.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 is null) return new StunMappedAddress("", 0, false, "DNS no IPv4");

            var req = BuildBindingRequest(out var txId);
            var ep = new IPEndPoint(ipv4, port);
            await udp.SendAsync(req, req.Length, ep).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1800));
            while (!timeoutCts.IsCancellationRequested)
            {
                var recv = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                if (TryParseStunPacket(recv.Buffer, out var mType, out var rTx, out var attrs)
                    && mType == MsgBindingResponse && rTx.AsSpan().SequenceEqual(txId))
                {
                    if (attrs.TryGetValue(AttrXorMappedAddress, out var xorAttr) && TryParseXorAddress(xorAttr, out var ip, out var mPort))
                        return new StunMappedAddress(ip, mPort, true);
                }
            }
            return new StunMappedAddress("", 0, false, "STUN timeout");
        }
        catch (Exception ex)
        {
            return new StunMappedAddress("", 0, false, ex.Message);
        }
    }

    public static (string Host, int Port) ParseHostPort(string raw, int defaultPort)
    {
        var s = raw.Trim();
        if (s.StartsWith("stun:", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        else if (s.StartsWith("turn:", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        else if (s.StartsWith("turns:", StringComparison.OrdinalIgnoreCase)) s = s[6..];
        var q = s.IndexOf('?');
        if (q >= 0) s = s[..q];
        var colon = s.LastIndexOf(':');
        if (colon > 0 && int.TryParse(s[(colon + 1)..], out var p)) return (s[..colon], p);
        return (s, defaultPort);
    }
}

/// <summary>
/// Tier 3 WebRTC-compatible ICE/STUN UDP P2P hole-punching + domestic TURN automatic relay engine.
/// Connects outbound to the lightweight self-hosted Signaling WebSocket server (only when SignalingUrl is configured),
/// authenticates peers via Ed25519 + ephemeral ECDH AES-256-GCM session key, and carries both control JSON and
/// low-latency H.264 video chunks over direct UDP P2P or automatic TURN relay fallback.
/// </summary>
internal sealed class MobileIceP2pEngine : IDisposable
{
    public static readonly string[] DefaultDomesticStunServers =
    [
        "stun.miwifi.com:3478",
        "stun.chat.bilibili.com:3478",
        "stun.qq.com:3478",
        "stun.cloudflare.com:3478"
    ];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Custom encrypted UDP framing: "FTCP"(4) + Kind(1: 1=TextJson, 2=VideoBinary, 3=Keepalive) + Nonce(12) + Tag(16) + Ciphertext
    private static readonly byte[] MagicP2p = "FTCP"u8.ToArray();

    private readonly MobileHostIdentity _identity;
    private readonly SwitcherSettings _settings;
    private readonly Func<string, byte[]?> _lookupDevicePublicKey;
    private readonly Func<string, string, Func<string, Task>, Func<byte[], Task>, Task> _onControlMessage;
    private readonly Action<string>? _log;

    private readonly ConcurrentDictionary<string, P2pPeerSession> _peers = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private MobileRawWebSocket? _signalWs;
    private bool _disposed;

    public MobileIceP2pEngine(
        MobileHostIdentity identity,
        SwitcherSettings settings,
        Func<string, byte[]?> lookupDevicePublicKey,
        Func<string, string, Func<string, Task>, Func<byte[], Task>, Task> onControlMessage,
        Action<string>? log = null)
    {
        _identity = identity;
        _settings = settings;
        _lookupDevicePublicKey = lookupDevicePublicKey;
        _onControlMessage = onControlMessage;
        _log = log;
    }

    public bool IsSignalingConnected => _signalWs?.IsOpen == true;
    public int ActivePeerCount => _peers.Count;
    public string ActiveModeSummary => _peers.Values.FirstOrDefault()?.TransportMode ?? (IsSignalingConnected ? "信令在线待命" : "未配置信令");

    public void StartIfConfigured()
    {
        Stop();
        var url = _settings.MobileRemoteSignalingUrl?.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;
        _cts = new CancellationTokenSource();
        _ = SignalingLoopAsync(url, _cts.Token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _signalWs?.Dispose(); } catch { }
        _signalWs = null;
        foreach (var kv in _peers) kv.Value.Dispose();
        _peers.Clear();
        _cts?.Dispose();
        _cts = null;
    }

    public IReadOnlyList<string> GetEffectiveStunServers()
    {
        var custom = (_settings.MobileRemoteStunServers ?? string.Empty)
            .Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return custom.Length > 0 ? custom : DefaultDomesticStunServers;
    }

    public async Task BroadcastVideoFrameToPeersAsync(byte[] framePacket, CancellationToken ct)
    {
        if (_peers.IsEmpty) return;
        foreach (var kv in _peers)
        {
            if (kv.Value.VideoSubscribed)
                await kv.Value.SendEncryptedAsync(2, framePacket, ct).ConfigureAwait(false);
        }
    }

    public async Task BroadcastControlJsonToPeersAsync(string json, CancellationToken ct)
    {
        if (_peers.IsEmpty) return;
        var bytes = Encoding.UTF8.GetBytes(json);
        foreach (var kv in _peers)
            await kv.Value.SendEncryptedAsync(1, bytes, ct).ConfigureAwait(false);
    }

    public void SetPeerVideoSubscribed(string deviceId, bool subscribed)
    {
        if (_peers.TryGetValue(deviceId, out var p)) p.VideoSubscribed = subscribed;
    }

    private async Task SignalingLoopAsync(string url, CancellationToken ct)
    {
        var wsUri = url.Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase)
                       .Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase);
        var delayMs = 2000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = await MobileRawWebSocket.ConnectClientAsync(new Uri(wsUri), ct).ConfigureAwait(false);
                _signalWs = ws;
                delayMs = 2000;

                var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var regSig = _identity.SignUtf8Base64Url($"ftc-signal-host|{_identity.HostId}|{ts}");
                await SendWsJsonAsync(ws, new
                {
                    type = "register_host",
                    hostId = _identity.HostId,
                    hostName = _identity.HostName,
                    hostPubKey = _identity.PublicKeyBase64,
                    ts,
                    sig = regSig
                }, ct).ConfigureAwait(false);
                _log?.Invoke($"[Route-T3] 已连接信令服务器：{wsUri}（支持 ICE/STUN 打洞 + TURN 自动中继）");

                while (ws.IsOpen && !ct.IsCancellationRequested)
                {
                    var msg = await ws.ReceiveMessageAsync(ct, 512 * 1024).ConfigureAwait(false);
                    if (msg is null) break;
                    if (msg.Value.Opcode != RawWsOpcode.Text) continue;
                    var msgText = Encoding.UTF8.GetString(msg.Value.Payload);
                    _ = HandleSignalingMessageAsync(ws, msgText, ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log?.Invoke($"[Route-T3] 信令断开（{delayMs / 1000}s 后重试）：{ex.Message}");
            }
            finally { _signalWs = null; }

            try { await Task.Delay(delayMs, ct).ConfigureAwait(false); } catch { break; }
            delayMs = Math.Min(delayMs * 2, 15000);
        }
    }

    private async Task HandleSignalingMessageAsync(MobileRawWebSocket ws, string json, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = JsonRead.Str(root, "type") ?? "";
            var deviceId = JsonRead.Str(root, "deviceId") ?? "";

            if (type == "ice_offer")
            {
                var devPub = _lookupDevicePublicKey(deviceId);
                if (devPub is null) return;
                var offerNonce = JsonRead.Str(root, "nonce") ?? "";
                var offerTs = root.TryGetProperty("ts", out var tsEl) && tsEl.TryGetInt64(out var tVal) ? tVal : 0;
                var sigStr = JsonRead.Str(root, "sig") ?? "";
                var peerEcdhPub = JsonRead.Str(root, "ecdhPub") ?? "";
                if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - offerTs) > 120) return;
                if (!MobileEd25519.TryDecodeBase64Key(sigStr, 64, out var sigBytes)) return;
                var verifyText = $"ftc-ice-offer|{_identity.HostId}|{deviceId}|{peerEcdhPub}|{offerNonce}|{offerTs}";
                if (!MobileEd25519.Verify(devPub, Encoding.UTF8.GetBytes(verifyText), sigBytes)) return;

                var remoteCandidates = new List<IceCandidateInfo>();
                if (root.TryGetProperty("candidates", out var candArr) && candArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in candArr.EnumerateArray())
                    {
                        var cIp = JsonRead.Str(c, "ip") ?? "";
                        var cType = JsonRead.Str(c, "type") ?? "srflx";
                        var cPort = c.TryGetProperty("port", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
                        var cPrio = c.TryGetProperty("priority", out var prEl) && prEl.TryGetInt32(out var prv) ? prv : 100;
                        if (!string.IsNullOrWhiteSpace(cIp) && cPort > 0)
                            remoteCandidates.Add(new IceCandidateInfo(cType, cIp, cPort, cPrio));
                    }
                }

                await AcceptIceOfferAsync(ws, deviceId, peerEcdhPub, offerNonce, remoteCandidates, ct).ConfigureAwait(false);
            }
            else if (type == "relay_envelope" && _peers.TryGetValue(deviceId, out var peer))
            {
                // Fallback signaling-assisted encrypted relay when even UDP TURN is blocked
                var b64 = JsonRead.Str(root, "data");
                if (!string.IsNullOrWhiteSpace(b64))
                    await peer.HandleIncomingEncryptedPacketAsync(Convert.FromBase64String(b64), null, ct).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private async Task AcceptIceOfferAsync(
        MobileRawWebSocket ws,
        string deviceId,
        string peerEcdhPubB64,
        string offerNonce,
        List<IceCandidateInfo> remoteCandidates,
        CancellationToken ct)
    {
        if (_peers.TryRemove(deviceId, out var oldPeer)) oldPeer.Dispose();

        // Derive ephemeral AES-256-GCM shared key via ECDH P-256
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var myEcdhPub = Convert.ToBase64String(ecdh.ExportSubjectPublicKeyInfo());
        using var peerKey = ECDiffieHellman.Create();
        peerKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(peerEcdhPubB64), out _);
        var rawSecret = ecdh.DeriveKeyMaterial(peerKey.PublicKey);
        var aesKey = SHA256.HashData(rawSecret);

        var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var localPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;

        var myCandidates = new List<IceCandidateInfo>();
        if (MobileNetworkDiscoveryService.DetectPhysicalLanIpv4() is { } lanIp)
            myCandidates.Add(new IceCandidateInfo("host", lanIp, localPort, 200));

        // Gather server-reflexive candidate via domestic STUN
        foreach (var stun in GetEffectiveStunServers().Take(2))
        {
            var mapped = await MobileStunTurnCodec.QueryStunMappedAddressAsync(udp, stun, ct).ConfigureAwait(false);
            if (mapped.Success)
            {
                myCandidates.Add(new IceCandidateInfo("srflx", mapped.Ip, mapped.Port, 150));
                break;
            }
        }

        // Allocate TURN relay candidate if configured
        TurnAllocation? turnAlloc = null;
        if (!string.IsNullOrWhiteSpace(_settings.MobileRemoteTurnUrl) && !string.IsNullOrWhiteSpace(_settings.MobileRemoteTurnUsername))
        {
            turnAlloc = await TryAllocateTurnAsync(udp, _settings.MobileRemoteTurnUrl, _settings.MobileRemoteTurnUsername, _settings.MobileRemoteTurnPassword ?? "", ct).ConfigureAwait(false);
            if (turnAlloc is not null)
                myCandidates.Add(new IceCandidateInfo("relay", turnAlloc.RelayedIp, turnAlloc.RelayedPort, 80));
        }

        var peer = new P2pPeerSession(deviceId, udp, aesKey, turnAlloc, ws, _onControlMessage, _log);
        _peers[deviceId] = peer;
        peer.StartReceiveLoop(remoteCandidates, ct);

        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var ansSig = _identity.SignUtf8Base64Url($"ftc-ice-answer|{_identity.HostId}|{deviceId}|{myEcdhPub}|{offerNonce}|{ts}");
        await SendWsJsonAsync(ws, new
        {
            type = "ice_answer",
            hostId = _identity.HostId,
            deviceId,
            ecdhPub = myEcdhPub,
            nonce = offerNonce,
            ts,
            sig = ansSig,
            candidates = myCandidates.Select(c => new { type = c.Type, ip = c.Ip, port = c.Port, priority = c.Priority }).ToList()
        }, ct).ConfigureAwait(false);

        _log?.Invoke($"[Route-T3] 已向设备 {deviceId} 返回 {myCandidates.Count} 个 ICE 候选（含 STUN{(turnAlloc is not null ? "+TURN" : "")}），开始 UDP 打洞…");
    }

    private static async Task<TurnAllocation?> TryAllocateTurnAsync(UdpClient udp, string turnUrl, string username, string password, CancellationToken ct)
    {
        try
        {
            var (host, port) = MobileStunTurnCodec.ParseHostPort(turnUrl, 3478);
            var ips = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            var ipv4 = ips.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 is null) return null;
            var serverEp = new IPEndPoint(ipv4, port);

            // Step 1: unauthenticated Allocate to fetch 401 Realm & Nonce
            var req1 = MobileStunTurnCodec.BuildTurnAllocateRequest(out var tx1);
            await udp.SendAsync(req1, req1.Length, serverEp).ConfigureAwait(false);

            string? realm = null, nonce = null;
            using (var t1 = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                t1.CancelAfter(2000);
                while (!t1.IsCancellationRequested)
                {
                    var r = await udp.ReceiveAsync(t1.Token).ConfigureAwait(false);
                    if (MobileStunTurnCodec.TryParseStunPacket(r.Buffer, out var mt, out var rtx, out var attrs) && rtx.AsSpan().SequenceEqual(tx1))
                    {
                        if (mt == MobileStunTurnCodec.MsgAllocateResponse && attrs.TryGetValue(MobileStunTurnCodec.AttrXorRelayedAddress, out var ra)
                            && MobileStunTurnCodec.TryParseXorAddress(ra, out var rip, out var rport))
                            return new TurnAllocation(serverEp, rip, rport, username, "", "", password);
                        if (mt == MobileStunTurnCodec.MsgAllocateError)
                        {
                            if (attrs.TryGetValue(MobileStunTurnCodec.AttrRealm, out var rb)) realm = Encoding.UTF8.GetString(rb);
                            if (attrs.TryGetValue(MobileStunTurnCodec.AttrNonce, out var nb)) nonce = Encoding.UTF8.GetString(nb);
                            break;
                        }
                    }
                }
            }
            if (string.IsNullOrEmpty(realm) || string.IsNullOrEmpty(nonce)) return null;

            // Step 2: authenticated Allocate with HMAC-SHA1 MESSAGE-INTEGRITY
            var req2 = MobileStunTurnCodec.BuildTurnAllocateRequest(out var tx2, username, realm, nonce, password);
            await udp.SendAsync(req2, req2.Length, serverEp).ConfigureAwait(false);
            using var t2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t2.CancelAfter(2000);
            while (!t2.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(t2.Token).ConfigureAwait(false);
                if (MobileStunTurnCodec.TryParseStunPacket(r.Buffer, out var mt, out var rtx, out var attrs)
                    && mt == MobileStunTurnCodec.MsgAllocateResponse && rtx.AsSpan().SequenceEqual(tx2)
                    && attrs.TryGetValue(MobileStunTurnCodec.AttrXorRelayedAddress, out var ra)
                    && MobileStunTurnCodec.TryParseXorAddress(ra, out var rip, out var rport))
                    return new TurnAllocation(serverEp, rip, rport, username, realm, nonce, password);
            }
        }
        catch { }
        return null;
    }

    private static Task SendWsJsonAsync(MobileRawWebSocket ws, object payload, CancellationToken ct) =>
        ws.SendTextAsync(JsonSerializer.Serialize(payload, JsonOpts), ct);

    public static byte[] EncryptPacket(byte[] aesKey, byte kind, ReadOnlySpan<byte> plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var gcm = new AesGcm(aesKey, 16);
        gcm.Encrypt(nonce, plain, cipher, tag);
        var pkt = new byte[4 + 1 + 12 + 16 + cipher.Length];
        MagicP2p.CopyTo(pkt, 0);
        pkt[4] = kind;
        nonce.CopyTo(pkt, 5);
        tag.CopyTo(pkt, 17);
        cipher.CopyTo(pkt, 33);
        return pkt;
    }

    public static bool TryDecryptPacket(byte[] aesKey, ReadOnlySpan<byte> pkt, out byte kind, out byte[] plain)
    {
        kind = 0;
        plain = Array.Empty<byte>();
        if (pkt.Length < 33 || !pkt[..4].SequenceEqual(MagicP2p)) return false;
        kind = pkt[4];
        var nonce = pkt[5..17];
        var tag = pkt[17..33];
        var cipher = pkt[33..];
        var output = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(aesKey, 16);
            gcm.Decrypt(nonce, cipher, tag, output);
            plain = output;
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private sealed record TurnAllocation(IPEndPoint ServerEndPoint, string RelayedIp, int RelayedPort, string Username, string Realm, string Nonce, string Password);

    private sealed class P2pPeerSession : IDisposable
    {
        private readonly string _deviceId;
        private readonly UdpClient _udp;
        private readonly byte[] _aesKey;
        private readonly TurnAllocation? _turn;
        private readonly MobileRawWebSocket _signalWs;
        private readonly Func<string, string, Func<string, Task>, Func<byte[], Task>, Task> _onControl;
        private readonly Action<string>? _log;
        private readonly CancellationTokenSource _cts = new();

        private IPEndPoint? _activePeerEp;
        private bool _usingTurnRelay;
        private IPEndPoint? _turnTargetPeerEp;
        public bool VideoSubscribed { get; set; }
        public string TransportMode => _activePeerEp is not null ? (_usingTurnRelay ? "TURN 中继" : "P2P UDP 直连") : "信令中继";

        public P2pPeerSession(
            string deviceId, UdpClient udp, byte[] aesKey, TurnAllocation? turn, MobileRawWebSocket signalWs,
            Func<string, string, Func<string, Task>, Func<byte[], Task>, Task> onControl, Action<string>? log)
        {
            _deviceId = deviceId;
            _udp = udp;
            _aesKey = aesKey;
            _turn = turn;
            _signalWs = signalWs;
            _onControl = onControl;
            _log = log;
        }

        public void StartReceiveLoop(List<IceCandidateInfo> remoteCandidates, CancellationToken outerCt)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(outerCt, _cts.Token);
            _ = Task.Run(async () =>
            {
                using (linked)
                {
                    // Send initial UDP hole-punching keepalives to all remote candidates
                    var pingPkt = EncryptPacket(_aesKey, 3, "punch"u8);
                    foreach (var c in remoteCandidates)
                    {
                        if (!IPAddress.TryParse(c.Ip, out var ip)) continue;
                        var ep = new IPEndPoint(ip, c.Port);
                        try { await _udp.SendAsync(pingPkt, pingPkt.Length, ep).ConfigureAwait(false); } catch { }
                        if (_turn is not null && !string.IsNullOrEmpty(_turn.Realm))
                        {
                            try
                            {
                                var perm = MobileStunTurnCodec.BuildTurnCreatePermissionRequest(ip, c.Port, _turn.Username, _turn.Realm, _turn.Nonce, _turn.Password, out _);
                                await _udp.SendAsync(perm, perm.Length, _turn.ServerEndPoint).ConfigureAwait(false);
                                var ind = MobileStunTurnCodec.BuildTurnSendIndication(ip, c.Port, pingPkt);
                                await _udp.SendAsync(ind, ind.Length, _turn.ServerEndPoint).ConfigureAwait(false);
                            }
                            catch { }
                        }
                    }

                    while (!linked.IsCancellationRequested)
                    {
                        try
                        {
                            var res = await _udp.ReceiveAsync(linked.Token).ConfigureAwait(false);
                            if (MobileStunTurnCodec.TryExtractTurnDataIndication(res.Buffer, out var relayedPeer, out var inner))
                            {
                                if (_activePeerEp is null)
                                {
                                    _usingTurnRelay = true;
                                    _turnTargetPeerEp = relayedPeer;
                                    _activePeerEp = _turn?.ServerEndPoint ?? res.RemoteEndPoint;
                                    _log?.Invoke($"[Route-T3] 设备 {_deviceId} 已无感切换至 TURN 中继 ({relayedPeer})");
                                }
                                await HandleIncomingEncryptedPacketAsync(inner, relayedPeer, linked.Token).ConfigureAwait(false);
                            }
                            else
                            {
                                await HandleIncomingEncryptedPacketAsync(res.Buffer, res.RemoteEndPoint, linked.Token).ConfigureAwait(false);
                            }
                        }
                        catch (OperationCanceledException) { break; }
                        catch { }
                    }
                }
            }, CancellationToken.None);
        }

        public async Task HandleIncomingEncryptedPacketAsync(byte[] raw, IPEndPoint? sourceEp, CancellationToken ct)
        {
            if (!TryDecryptPacket(_aesKey, raw, out var kind, out var plain)) return;
            if (sourceEp is not null && (_activePeerEp is null || (_usingTurnRelay && sourceEp.Address.ToString() != _turn?.ServerEndPoint.Address.ToString())))
            {
                _activePeerEp = sourceEp;
                _usingTurnRelay = false;
                _log?.Invoke($"[Route-T3] 设备 {_deviceId} UDP P2P 打洞直连成功：{sourceEp}");
            }
            if (kind == 3)
            {
                await SendEncryptedAsync(3, "pong"u8.ToArray(), ct).ConfigureAwait(false);
                return;
            }
            if (kind == 1)
            {
                var json = Encoding.UTF8.GetString(plain);
                await _onControl(_deviceId, json,
                    replyJson => SendEncryptedAsync(1, Encoding.UTF8.GetBytes(replyJson), ct),
                    replyBin => SendEncryptedAsync(2, replyBin, ct)).ConfigureAwait(false);
            }
        }

        public async Task SendEncryptedAsync(byte kind, byte[] plain, CancellationToken ct)
        {
            try
            {
                var pkt = EncryptPacket(_aesKey, kind, plain);
                if (_activePeerEp is not null)
                {
                    if (_usingTurnRelay && _turn is not null && _turnTargetPeerEp is not null)
                    {
                        var ind = MobileStunTurnCodec.BuildTurnSendIndication(_turnTargetPeerEp.Address, _turnTargetPeerEp.Port, pkt);
                        await _udp.SendAsync(ind, ind.Length, _turn.ServerEndPoint).ConfigureAwait(false);
                    }
                    else
                    {
                        await _udp.SendAsync(pkt, pkt.Length, _activePeerEp).ConfigureAwait(false);
                    }
                }
                else if (_signalWs.IsOpen && pkt.Length <= 192 * 1024)
                {
                    await SendWsJsonAsync(_signalWs, new { type = "relay_envelope", deviceId = _deviceId, data = Convert.ToBase64String(pkt) }, ct).ConfigureAwait(false);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _udp.Close(); } catch { }
            try { _udp.Dispose(); } catch { }
            _cts.Dispose();
        }
    }
}
