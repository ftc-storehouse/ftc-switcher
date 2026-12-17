using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.Tests;

internal static class MobileRemoteV34Tests
{
    public static void RunEd25519AndFourTierRoutingTest()
    {
        // 1. Official RFC 8032 Section 7.1 Test Vector 1 (empty message) & Test Vector 2 (0x72)
        var sk1 = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
        var expectedPk1 = "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a";
        var expectedSig1 = "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e06522490155"
                         + "5fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b";
        var pk1 = MobileEd25519.DerivePublicKey(sk1);
        AssertEq(expectedPk1, Convert.ToHexString(pk1).ToLowerInvariant());
        var sig1 = MobileEd25519.Sign(sk1, ReadOnlySpan<byte>.Empty);
        AssertEq(expectedSig1, Convert.ToHexString(sig1).ToLowerInvariant());
        Assert(MobileEd25519.Verify(pk1, ReadOnlySpan<byte>.Empty, sig1), "RFC 8032 向量 1 验签应通过");
        Assert(!MobileEd25519.Verify(pk1, new byte[] { 1 }, sig1), "篡改消息应拒绝验签");

        var sk2 = Convert.FromHexString("4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb");
        var expectedPk2 = "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c";
        var expectedSig2 = "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da"
                         + "085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00";
        var pk2 = MobileEd25519.DerivePublicKey(sk2);
        AssertEq(expectedPk2, Convert.ToHexString(pk2).ToLowerInvariant());
        var sig2 = MobileEd25519.Sign(sk2, new byte[] { 0x72 });
        AssertEq(expectedSig2, Convert.ToHexString(sig2).ToLowerInvariant());
        Assert(MobileEd25519.Verify(pk2, new byte[] { 0x72 }, sig2), "RFC 8032 向量 2 验签应通过");

        // 2. Temporary trycloudflare.com tunnel must be rejected
        using var tmp = new TempDir();
        var settings = new SwitcherSettings
        {
            MobileRemotePort = 0,
            MobileRemoteAllowLan = false,
            MobileRemoteSignalingUrl = "wss://signal.example.cn:8799/?token=abc",
            MobileRemoteTurnUrl = "turn:1.2.3.4:3478",
            MobileRemoteTurnUsername = "ftc",
            MobileRemotePublicBaseUrl = "https://remote.example.cn"
        };
        using var agents = new MobileAgentSessionManager(tmp.Root);
        using var srv = new MobileRemoteServer(settings, agents, tmp.Root, tmp.Root, tmp.Root);
        var (okStart, startMsg) = srv.Start(preferredPort: 0, allowLan: false, enableDiscovery: false);
        Assert(okStart, startMsg);

        var (tEmptyOk, tEmptyMsg) = srv.StartCloudflareTunnel("", "");
        Assert(!tEmptyOk && tEmptyMsg.Contains("trycloudflare", StringComparison.OrdinalIgnoreCase), "未配置固定隧道时应拒绝启动临时 trycloudflare");
        var (tBadOk, _) = srv.StartCloudflareTunnel("tok", "https://abc.trycloudflare.com");
        Assert(!tBadOk, "应显式拒绝 trycloudflare.com 临时域名");

        // 3. Multi-route QR URI v2 (must stay compact enough for QR V10-L even with all routes configured)
        var qrUri = srv.GetPairingUrl();
        Assert(qrUri.StartsWith("ftcremote://pair?v=2&", StringComparison.Ordinal), $"配对二维码应使用 v2 多路由 URI：{qrUri}");
        Assert(qrUri.Contains("hostId=", StringComparison.Ordinal) && qrUri.Contains("pub=", StringComparison.Ordinal)
            && qrUri.Contains("signal=", StringComparison.Ordinal) && qrUri.Contains("public=", StringComparison.Ordinal),
            "v2 配对 URI 应携带主机公钥与多级路由信息");
        Assert(Encoding.UTF8.GetByteCount(qrUri) <= 270, $"多路由二维码 URI 超出 V10-L 容量：{Encoding.UTF8.GetByteCount(qrUri)} bytes");
        var qrMat = QrCodeMatrix.Encode(qrUri);
        Assert(qrMat.Size >= 21, "多路由配对二维码应可直接编码生成矩阵");

        // 4. Tier 1 LAN UDP discovery signed round-trip
        using var disc = new MobileNetworkDiscoveryService(srv.HostIdentity, srv.GetRouteTopology);
        Assert(disc.Start(0), "局域网 UDP 发现应能绑定端口");
        using var probeUdp = new UdpClient(AddressFamily.InterNetwork);
        probeUdp.Client.ReceiveTimeout = 2000;
        var nonce = "probe987654";
        var probeBytes = Encoding.UTF8.GetBytes($"{MobileNetworkDiscoveryService.ProbePrefix}|{srv.HostIdentity.HostId}|{nonce}");
        var swDisc = Stopwatch.StartNew();
        probeUdp.Send(probeBytes, probeBytes.Length, new IPEndPoint(IPAddress.Loopback, disc.BoundPort));
        IPEndPoint? ep = null;
        var replyBytes = probeUdp.Receive(ref ep);
        swDisc.Stop();
        using var replyDoc = JsonDocument.Parse(replyBytes);
        var root = replyDoc.RootElement;
        AssertEq("ftc_discover_reply_v2", root.GetProperty("type").GetString());
        AssertEq(srv.HostIdentity.HostId, root.GetProperty("hostId").GetString());
        AssertEq(nonce, root.GetProperty("nonce").GetString());
        var discSig = root.GetProperty("sig").GetString()!;
        var discTs = root.GetProperty("ts").GetInt64();
        var discLanIp = root.TryGetProperty("lanIp", out var lip) && lip.ValueKind == JsonValueKind.String ? lip.GetString()! : "";
        var discPort = root.GetProperty("port").GetInt32();
        Assert(MobileEd25519.TryDecodeBase64Key(discSig, 64, out var discSigBytes), "发现回包签名格式应有效");
        Assert(MobileEd25519.Verify(srv.HostIdentity.GetPublicKeyBytes(), Encoding.UTF8.GetBytes($"ftc-discover-v2|{srv.HostIdentity.HostId}|{discPort}|{discLanIp}|{nonce}|{discTs}"), discSigBytes),
            "发现回包 Ed25519 签名应验签通过");

        // 5. Tier 3 STUN/TURN & AES-256-GCM P2P packet codec
        var stunReq = MobileStunTurnCodec.BuildBindingRequest(out var txId);
        Assert(MobileStunTurnCodec.TryParseStunPacket(stunReq, out var mType, out var parsedTx, out _)
            && mType == MobileStunTurnCodec.MsgBindingRequest && parsedTx.AsSpan().SequenceEqual(txId), "STUN Binding 编解码应一致");
        var xor = MobileStunTurnCodec.EncodeXorAddress(IPAddress.Parse("114.114.114.114"), 45678);
        Assert(MobileStunTurnCodec.TryParseXorAddress(xor, out var xIp, out var xPort) && xIp == "114.114.114.114" && xPort == 45678, "XOR-MAPPED-ADDRESS 编解码应一致");
        var sendInd = MobileStunTurnCodec.BuildTurnSendIndication(IPAddress.Parse("8.8.8.8"), 5000, "hello-turn"u8);
        Assert(MobileStunTurnCodec.TryParseStunPacket(sendInd, out var sType, out _, out var sAttrs)
            && sType == MobileStunTurnCodec.MsgSendIndication && Encoding.UTF8.GetString(sAttrs[MobileStunTurnCodec.AttrData]) == "hello-turn",
            "TURN SendIndication 编解码应一致");

        var aesKey = RandomNumberGenerator.GetBytes(32);
        var enc = MobileIceP2pEngine.EncryptPacket(aesKey, 1, "p2p-secret"u8);
        Assert(MobileIceP2pEngine.TryDecryptPacket(aesKey, enc, out var decKind, out var decPlain)
            && decKind == 1 && Encoding.UTF8.GetString(decPlain) == "p2p-secret", "P2P AES-256-GCM 封装应往返一致");

        Console.Write($" [LAN-Discovery:{swDisc.Elapsed.TotalMilliseconds:F2}ms]");
    }

    public static void RunWebSocketConPtyApprovalTransferAndStreamIdleRamTest()
    {
        using var tmp = new TempDir();
        var settings = new SwitcherSettings { MobileRemotePort = 0, MobileRemoteAllowLan = false };
        using var agents = new MobileAgentSessionManager(tmp.Root);
        using var srv = new MobileRemoteServer(settings, agents, tmp.Root, tmp.Root, tmp.Root);
        var (okStart, startMsg) = srv.Start(preferredPort: 0, allowLan: false, enableDiscovery: false);
        Assert(okStart, startMsg);

        // 1. Pair with Phone Ed25519 public key
        var (devSeed, devPub) = MobileEd25519.GenerateKeyPair();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(srv.LocalUrl), Timeout = TimeSpan.FromSeconds(10) };
        var pairBody = JsonSerializer.Serialize(new { code = srv.PairingPin, deviceName = "FlagshipAndroid", publicKey = MobileEd25519.ToBase64Url(devPub) });
        var pairResp = http.PostAsync("/api/pair", new StringContent(pairBody, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.OK, pairResp.StatusCode);
        using var pairDoc = JsonDocument.Parse(pairResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        var deviceId = pairDoc.RootElement.GetProperty("deviceId").GetString()!;
        var hostId = pairDoc.RootElement.GetProperty("hostId").GetString()!;
        var hostPubB64 = pairDoc.RootElement.GetProperty("hostPubKey").GetString()!;
        Assert(pairDoc.RootElement.GetProperty("ed25519Enabled").GetBoolean(), "应启用 Ed25519 公钥配对");
        Assert(MobileEd25519.TryDecodeBase64Key(hostPubB64, 32, out var hostPub), "主机公钥应有效");

        // 2. Stateless Ed25519-signed HTTP request (NO Bearer token!) + verify X-FTC-Server-Time header
        var httpTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var httpNonce = Guid.NewGuid().ToString("N")[..12];
        var httpSig = MobileEd25519.ToBase64Url(MobileEd25519.Sign(devSeed, Encoding.UTF8.GetBytes(MobileEd25519.BuildHttpAuthPayload("GET", "/api/routes", deviceId, httpNonce, httpTs))));
        using var signedReq = new HttpRequestMessage(HttpMethod.Get, "/api/routes");
        signedReq.Headers.Add("X-FTC-DeviceId", deviceId);
        signedReq.Headers.Add("X-FTC-Timestamp", httpTs.ToString());
        signedReq.Headers.Add("X-FTC-Nonce", httpNonce);
        signedReq.Headers.Add("X-FTC-Signature", httpSig);
        var routesResp = http.SendAsync(signedReq).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.OK, routesResp.StatusCode);
        Assert(routesResp.Headers.TryGetValues("X-FTC-Server-Time", out var stVals) && long.TryParse(stVals.FirstOrDefault(), out var srvTimeVal) && srvTimeVal > 1_600_000_000L,
            "HTTP 响应应携带 X-FTC-Server-Time 头供手机端时钟同步");

        // 2b. Re-pairing same phone Ed25519 public key must deduplicate stale entries instead of piling up duplicates
        var rePairBody = JsonSerializer.Serialize(new { code = srv.PairingPin, deviceName = "FlagshipAndroid", publicKey = MobileEd25519.ToBase64Url(devPub) });
        var rePairResp = http.PostAsync("/api/pair", new StringContent(rePairBody, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.OK, rePairResp.StatusCode);
        using (var rePairDoc = JsonDocument.Parse(rePairResp.Content.ReadAsStringAsync().GetAwaiter().GetResult()))
        {
            deviceId = rePairDoc.RootElement.GetProperty("deviceId").GetString()!;
            Assert(rePairDoc.RootElement.GetProperty("serverTs").GetInt64() > 1_600_000_000L, "配对响应应返回 serverTs");
        }
        AssertEq(1, srv.ListPairedDevices().Count);

        // 3. Upload a real PNG image via Ed25519-signed HTTP to workspace
        byte[] tinyPng;
        using (var bmp = new Bitmap(8, 8))
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            tinyPng = ms.ToArray();
        }
        var imgTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var imgNonce = Guid.NewGuid().ToString("N")[..12];
        var imgSig = MobileEd25519.ToBase64Url(MobileEd25519.Sign(devSeed, Encoding.UTF8.GetBytes(MobileEd25519.BuildHttpAuthPayload("POST", "/api/transfer/image", deviceId, imgNonce, imgTs))));
        using var imgReq = new HttpRequestMessage(HttpMethod.Post, "/api/transfer/image")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { base64 = Convert.ToBase64String(tinyPng), fileName = "screen.png", target = "workspace", workspace = tmp.Root }), Encoding.UTF8, "application/json")
        };
        imgReq.Headers.Add("X-FTC-DeviceId", deviceId);
        imgReq.Headers.Add("X-FTC-Timestamp", imgTs.ToString());
        imgReq.Headers.Add("X-FTC-Nonce", imgNonce);
        imgReq.Headers.Add("X-FTC-Signature", imgSig);
        var imgResp = http.SendAsync(imgReq).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.OK, imgResp.StatusCode);
        using (var imgDoc = JsonDocument.Parse(imgResp.Content.ReadAsStringAsync().GetAwaiter().GetResult()))
        {
            var saved = imgDoc.RootElement.GetProperty("savedPath").GetString()!;
            Assert(File.Exists(saved) && new FileInfo(saved).Length == tinyPng.Length, "上传图片应完整保存至工作区");
        }

        // 4. Full-duplex WebSocket (/ws) + Mutual Ed25519 Auth + Ping RTT + ConPTY + Approval + Hardware Stream + Idle RAM
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var ws = MobileRawWebSocket.ConnectClientAsync(new Uri($"ws://127.0.0.1:{srv.Port}/ws"), cts.Token).GetAwaiter().GetResult();

        string RecvText()
        {
            while (true)
            {
                var m = ws.ReceiveMessageAsync(cts.Token).GetAwaiter().GetResult() ?? throw new IOException("WS closed");
                if (m.Opcode == RawWsOpcode.Text) return Encoding.UTF8.GetString(m.Payload);
            }
        }
        void SendText(object o) => ws.SendTextAsync(JsonSerializer.Serialize(o), cts.Token).GetAwaiter().GetResult();

        // 4a. Mutual Ed25519 challenge-response
        var chJson = RecvText();
        using (var chDoc = JsonDocument.Parse(chJson))
        {
            AssertEq("auth_challenge", chDoc.RootElement.GetProperty("type").GetString());
            var nonce = chDoc.RootElement.GetProperty("data").GetProperty("nonce").GetString()!;
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var sig = MobileEd25519.ToBase64Url(MobileEd25519.Sign(devSeed, Encoding.UTF8.GetBytes(MobileEd25519.BuildAuthPayload("client_ws", hostId, deviceId, nonce, ts))));
            SendText(new { type = "auth_response", data = new { deviceId, ts, sig } });
            var okJson = RecvText();
            using var okDoc = JsonDocument.Parse(okJson);
            AssertEq("auth_ok", okDoc.RootElement.GetProperty("type").GetString());
            var okData = okDoc.RootElement.GetProperty("data");
            var hostSig = okData.GetProperty("hostSig").GetString()!;
            var hostTs = okData.GetProperty("ts").GetInt64();
            Assert(MobileEd25519.TryDecodeBase64Key(hostSig, 64, out var hostSigBytes), "主机回签格式有效");
            Assert(MobileEd25519.Verify(hostPub, Encoding.UTF8.GetBytes(MobileEd25519.BuildAuthPayload("host_ok", hostId, deviceId, nonce, hostTs)), hostSigBytes),
                "WebSocket 双向 Ed25519 主机回签校验应通过");
        }

        // 4b. Measure WebSocket Ping/Pong RTT
        var rttSw = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++)
        {
            SendText(new { type = "ping", data = new { clientTs = i + 1 } });
            while (true)
            {
                var msg = RecvText();
                if (msg.Contains("\"type\":\"pong\"", StringComparison.Ordinal)) break;
            }
        }
        rttSw.Stop();
        var avgWsRttMs = rttSw.Elapsed.TotalMilliseconds / 20.0;
        Assert(avgWsRttMs < 15.0, $"本地 WebSocket RTT 应低于 15ms，实际 {avgWsRttMs:F2}ms");

        // 4c. Real Windows ConPTY interactive session over WebSocket
        SendText(new { type = "pty_open", data = new { shell = "cmd", workingDir = tmp.Root, cols = 90, rows = 24 } });
        string? ptyId = null;
        while (ptyId is null)
        {
            var msg = RecvText();
            if (!msg.Contains("\"type\":\"pty_opened\"", StringComparison.Ordinal)) continue;
            using var d = JsonDocument.Parse(msg);
            Assert(d.RootElement.GetProperty("data").GetProperty("success").GetBoolean(), "ConPTY 应成功打开");
            ptyId = d.RootElement.GetProperty("data").GetProperty("session").GetProperty("ptyId").GetString();
        }
        SendText(new { type = "pty_resize", data = new { ptyId, cols = 108, rows = 30 } });
        SendText(new { type = "pty_input", data = new { ptyId, data = "echo FTC_CONPTY_VERIFIED_34\r" } });
        var ptyOutputBuf = new StringBuilder();
        var ptyDeadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < ptyDeadline && !ptyOutputBuf.ToString().Contains("FTC_CONPTY_VERIFIED_34", StringComparison.Ordinal))
        {
            var msg = RecvText();
            if (msg.Contains("\"type\":\"pty_output\"", StringComparison.Ordinal))
            {
                using var d = JsonDocument.Parse(msg);
                ptyOutputBuf.Append(d.RootElement.GetProperty("data").GetProperty("data").GetString());
            }
        }
        Assert(ptyOutputBuf.ToString().Contains("FTC_CONPTY_VERIFIED_34", StringComparison.Ordinal), $"ConPTY 应实时返回命令输出：{ptyOutputBuf}");

        // 4d. Approval push & remote response
        var apr = srv.PublishApprovalRequest("测试确认", "允许执行命令吗？ [y/N]", "pty", null, ptyId);
        SendText(new { type = "approval_respond", data = new { approvalId = apr.ApprovalId, action = "approve" } });
        bool gotResolved = false;
        var aprDl = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < aprDl && !gotResolved)
        {
            var msg = RecvText();
            if (msg.Contains("\"type\":\"approval_resolved\"", StringComparison.Ordinal) && msg.Contains(apr.ApprovalId, StringComparison.Ordinal))
                gotResolved = true;
        }
        Assert(gotResolved, "审批响应应实时广播 approval_resolved");
        SendText(new { type = "pty_close", data = new { ptyId } });

        // 4e. On-demand hardware screen stream -> receive FTV1 binary frame -> stop -> verify idle RAM < 10 MB!
        var streamSw = Stopwatch.StartNew();
        SendText(new { type = "stream_start", data = new { mode = "desktop", fps = 30, maxWidth = 960, bitrateKbps = 2000 } });
        byte[]? firstVideoPacket = null;
        string encBackend = "";
        string capBackend = "";
        var vidDeadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < vidDeadline && firstVideoPacket is null)
        {
            var m = ws.ReceiveMessageAsync(cts.Token).GetAwaiter().GetResult();
            if (m is null) break;
            if (m.Value.Opcode == RawWsOpcode.Binary)
            {
                var pkt = m.Value.Payload;
                if (pkt.Length > MobileScreenStreamService.PacketHeaderSize && pkt[0] == (byte)'F' && pkt[1] == (byte)'T' && pkt[2] == (byte)'V' && pkt[3] == (byte)'1')
                {
                    firstVideoPacket = pkt;
                }
            }
            else if (m.Value.Opcode == RawWsOpcode.Text)
            {
                var txt = Encoding.UTF8.GetString(m.Value.Payload);
                if (txt.Contains("\"stream_stats\"", StringComparison.Ordinal))
                {
                    using var sd = JsonDocument.Parse(txt);
                    var st = sd.RootElement.GetProperty("data");
                    capBackend = st.GetProperty("captureBackend").GetString() ?? "";
                    encBackend = st.GetProperty("encoderBackend").GetString() ?? "";
                }
            }
        }
        streamSw.Stop();
        Assert(firstVideoPacket is not null, "按需启动实景串流应收到 FTV1 二进制视频帧");
        var codecId = firstVideoPacket![5];
        var vWidth = BinaryPrimitives.ReadUInt16LittleEndian(firstVideoPacket.AsSpan(8, 2));
        var vHeight = BinaryPrimitives.ReadUInt16LittleEndian(firstVideoPacket.AsSpan(10, 2));
        Assert(vWidth >= 320 && vHeight >= 180, $"视频帧分辨率异常：{vWidth}x{vHeight}");

        // Stop stream & verify immediate 0-idle resource release + working set < 10 MB
        SendText(new { type = "stream_stop", data = new { } });
        Thread.Sleep(350);
        ws.CloseAsync(cts.Token).GetAwaiter().GetResult();
        Thread.Sleep(400);
        Assert(!srv.IsScreenStreaming, "退出实景后必须立即停止串流并释放硬件编码器与抓屏对象");

        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        ProcessMemoryTrimmer.TrimIdleMemory(force: true);
        var idleMb = ProcessMemoryTrimmer.GetCurrentWorkingSetBytes() / (1024.0 * 1024.0);
        Assert(idleMb < 10.0, $"退出实景串流后 PC 端待机工作集必须守住 < 10 MB 红线，实测 {idleMb:F2} MB");

        Console.Write($" [WS-RTT:{avgWsRttMs:F2}ms | FirstFrame:{streamSw.ElapsedMilliseconds}ms ({vWidth}x{vHeight} codec={codecId} {capBackend}/{encBackend}) | PostStreamIdleRAM:{idleMb:F2}MB]");
    }

    private static void Assert(bool cond, string msg) { if (!cond) throw new InvalidOperationException(msg); }
    private static void AssertEq<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"期望 {expected}，实际 {actual}"); }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ftc-remote-v34-test-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }
}
