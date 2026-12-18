using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FtcSwitcher.Remote;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class RemoteRuntimeWiringTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 18, 14, 0, 0, TimeSpan.Zero);

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("REMOTE_RUNTIME_WIRING_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"REMOTE_RUNTIME_WIRING_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        TestConPtyVtSnapshotEngineWiringAndCleanup();
        TestUnauthenticatedWsRejectedBeforeControlDispatch();
        TestEndToEndWsMutualAuthConPtySnapshotAuthScopesVDisplayAndTransport();
        TestEmbeddedMobileRemoteHtmlContract();
        MobileRemoteV34Tests.RunWebSocketConPtyApprovalTransferAndStreamIdleRamTest();
        Console.WriteLine();
    }

    private static void TestConPtyVtSnapshotEngineWiringAndCleanup()
    {
        using var tmp = new TempDir();
        using var conPty = new MobileConPtyService();

        var received = new StringBuilder();
        var gotOutput = new ManualResetEventSlim(false);
        var gotApproval = new ManualResetEventSlim(false);
        const string marker = "FTC_CONPTY_VT_DIRECT_COLOR_OK";

        conPty.OutputReceived += (_, ev) =>
        {
            lock (received)
            {
                received.Append(ev.Data);
                if (received.ToString().Contains(marker, StringComparison.Ordinal))
                    gotOutput.Set();
            }
        };
        conPty.ApprovalPromptDetected += (_, ev) =>
        {
            if (ev.Snippet.Contains("[y/N]", StringComparison.OrdinalIgnoreCase))
                gotApproval.Set();
        };

        var (ok, msg, sum, _) = conPty.OpenSession(tmp.Root, "cmd", cols: 92, rows: 24, title: "DirectTest");
        Assert(ok && sum is not null, $"打开 ConPTY 失败：{msg}");
        var ptyId = sum!.PtyId;

        Assert(conPty.Resize(ptyId, 108, 28), "ConPTY Resize 应返回 true");

        // Emit true ANSI colored output and an approval prompt via native cmd.exe inside ConPTY
        var ansiCmd = $"for /f \"delims=\" %e in ('echo prompt $E^|cmd') do @echo %e[1;32m{marker}%e[0m & echo Proceed? [y/N]\r";
        Assert(conPty.WriteInput(ptyId, ansiCmd), "写入 ConPTY 命令应成功");
        Assert(gotOutput.Wait(8000), $"未在超时内收到 ConPTY 输出：{received}");
        Assert(gotApproval.Wait(4000), "既有 ConPTY 审批提示检测逻辑不得被破坏");

        // Give ConPTY a brief moment to finish flushing trailing line attributes
        Thread.Sleep(150);

        Assert(conPty.TryCaptureScreenSnapshot(ptyId, out var screenSnap) && screenSnap is not null,
            "TryCaptureScreenSnapshot 应返回有效屏幕快照");
        Assert(screenSnap!.Cols == 108 && screenSnap.Rows == 28 && screenSnap.StateEpoch > 0,
            $"快照尺寸或 Epoch 异常：{screenSnap.Cols}x{screenSnap.Rows} epoch={screenSnap.StateEpoch}");

        Assert(conPty.TryCaptureAnsiSnapshot(ptyId, out var ansiFrame, out var stateEpoch, out var cols, out var rows),
            "TryCaptureAnsiSnapshot 应返回 true");
        Assert(cols == 108 && rows == 28 && stateEpoch >= screenSnap.StateEpoch,
            $"ANSI 快照元数据不匹配：{cols}x{rows} epoch={stateEpoch}");
        Assert(ansiFrame.Contains(marker, StringComparison.Ordinal),
            $"ANSI 快照未包含真实 ConPTY 输出文本：{ansiFrame}");
        Assert(HasAnsiColorSgr(ansiFrame),
            $"ANSI 快照应包含彩色 SGR 转义序列：{EscapeForLog(ansiFrame)}");

        // Verify 1-frame restore into a fresh VtScreenSnapshotEngine preserves marker text & color
        var restored = new VtScreenSnapshotEngine(cols, rows);
        restored.Feed(ansiFrame);
        var restoredSnap = restored.ExportSnapshot();
        Assert(SnapshotContainsColoredMarker(restoredSnap, marker),
            "将 1 帧 ANSI 快照喂入新终端状态机后，应完整恢复历史文本与彩色样式");

        // Verify CloseSession automatically cleans up VT snapshot state
        Assert(conPty.CloseSession(ptyId), "关闭 ConPTY 会话应成功");
        Assert(!conPty.TryCaptureScreenSnapshot(ptyId, out var afterScreen) && afterScreen is null,
            "关闭会话后 TryCaptureScreenSnapshot 应返回 false");
        Assert(!conPty.TryCaptureAnsiSnapshot(ptyId, out _, out _, out _, out _),
            "关闭会话后 TryCaptureAnsiSnapshot 应返回 false");

        Console.WriteLine($"[PASS] ConPTY+VT direct snapshot: {cols}x{rows} epoch={stateEpoch} len={ansiFrame.Length}");
    }

    private static void TestUnauthenticatedWsRejectedBeforeControlDispatch()
    {
        using var tmp = new TempDir();
        var settings = new SwitcherSettings { MobileRemotePort = 0, MobileRemoteAllowLan = false };
        using var agents = new MobileAgentSessionManager(tmp.Root);
        using var srv = new MobileRemoteServer(settings, agents, tmp.Root, tmp.Root, tmp.Root);
        var (okStart, startMsg) = srv.Start(preferredPort: 0, allowLan: false, enableDiscovery: false);
        Assert(okStart, startMsg);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var ws = MobileRawWebSocket.ConnectClientAsync(new Uri($"ws://127.0.0.1:{srv.Port}/ws"), cts.Token).GetAwaiter().GetResult();

        var challenge = RecvWsText(ws, cts.Token);
        Assert(challenge.Contains("\"type\":\"auth_challenge\"", StringComparison.Ordinal), "未鉴权连接应首先收到 auth_challenge");

        // Attempt to invoke new SR-2/SR-3 commands without completing Ed25519 auth
        ws.SendTextAsync(JsonSerializer.Serialize(new { type = "auth_scope_issue", data = new { scope = "pet_visitor" } }), cts.Token).GetAwaiter().GetResult();
        var reply = RecvWsText(ws, cts.Token);
        Assert(reply.Contains("\"type\":\"auth_error\"", StringComparison.Ordinal), $"未鉴权命令必须被 auth_error 拒绝，实际：{reply}");

        // Server must close connection right after auth_error (either clean EOF -> null or TCP close -> IOException)
        bool closedByServer = false;
        try
        {
            var next = ws.ReceiveMessageAsync(cts.Token).GetAwaiter().GetResult();
            closedByServer = next is null;
        }
        catch (IOException)
        {
            closedByServer = true;
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException($"Timeout waiting for server close! ConnectedWebSocketCount={srv.ConnectedWebSocketCount}, ws.IsOpen={ws.IsOpen}");
        }
        Assert(closedByServer, "未鉴权违规后服务端应立即关闭 WebSocket 连接");

        Console.WriteLine("[PASS] Unauthenticated WS control dispatch strictly rejected");
    }

    private static void TestEndToEndWsMutualAuthConPtySnapshotAuthScopesVDisplayAndTransport()
    {
        using var tmp = new TempDir();
        var settings = new SwitcherSettings { MobileRemotePort = 0, MobileRemoteAllowLan = false };
        using var agents = new MobileAgentSessionManager(tmp.Root);
        var srv = new MobileRemoteServer(settings, agents, tmp.Root, tmp.Root, tmp.Root);
        FakeVirtualDisplayDriver? fakeDriver = null;
        try
        {
            var (okStart, startMsg) = srv.Start(preferredPort: 0, allowLan: false, enableDiscovery: false);
            Assert(okStart, startMsg);

            // Verify RemoteAuthScopeRegistry is lazily loaded (not created on disk at idle startup)
            var scopeRegFile = Path.Combine(tmp.Root, RemoteAuthScopeRegistry.RegistryFileName);
            Assert(!File.Exists(scopeRegFile), "RemoteAuthScopeRegistry 必须懒加载，待机启动时不应提前落盘");

            // 1. Pair device with Ed25519 keypair
            var (devSeed, devPub) = MobileEd25519.GenerateKeyPair();
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(srv.LocalUrl), Timeout = TimeSpan.FromSeconds(10) };
            var pairBody = JsonSerializer.Serialize(new { code = srv.PairingPin, deviceName = "WireTestPhone", publicKey = MobileEd25519.ToBase64Url(devPub) });
            var pairResp = http.PostAsync("/api/pair", new StringContent(pairBody, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(pairResp.StatusCode == HttpStatusCode.OK, $"配对失败：{pairResp.StatusCode}");
            using var pairDoc = JsonDocument.Parse(pairResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var deviceId = pairDoc.RootElement.GetProperty("deviceId").GetString()!;
            var hostId = pairDoc.RootElement.GetProperty("hostId").GetString()!;
            var hostPubB64 = pairDoc.RootElement.GetProperty("hostPubKey").GetString()!;
            Assert(MobileEd25519.TryDecodeBase64Key(hostPubB64, 32, out var hostPub), "主机公钥无效");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));

            // 2. Connect WS #1 with mutual Ed25519 auth -> open real ConPTY -> run ANSI color command
            string ptyId;
            const string wsMarker = "FTC_WS_RECONNECT_ANSI_OK";
            using (var ws1 = ConnectAndMutualAuthWs(srv.Port, hostId, hostPub, deviceId, devSeed, cts.Token))
            {
                SendWsJson(ws1, new { type = "pty_open", reqId = "open-1", data = new { shell = "cmd", workingDir = tmp.Root, cols = 90, rows = 24 } }, cts.Token);
                using (var opened = WaitForWsMessageType(ws1, "pty_opened", cts.Token))
                {
                    var d = opened.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), "WS pty_open 应成功");
                    ptyId = d.GetProperty("session").GetProperty("ptyId").GetString()!;
                }

                SendWsJson(ws1, new { type = "pty_resize", data = new { ptyId, cols = 104, rows = 28 } }, cts.Token);
                var cmd = $"for /f \"delims=\" %e in ('echo prompt $E^|cmd') do @echo %e[1;36m{wsMarker}%e[0m\r";
                SendWsJson(ws1, new { type = "pty_input", data = new { ptyId, data = cmd } }, cts.Token);

                var outBuf = new StringBuilder();
                var dl = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < dl && !outBuf.ToString().Contains(wsMarker, StringComparison.Ordinal))
                {
                    var txt = RecvWsText(ws1, cts.Token);
                    if (!txt.Contains("\"type\":\"pty_output\"", StringComparison.Ordinal)) continue;
                    using var od = JsonDocument.Parse(txt);
                    outBuf.Append(od.RootElement.GetProperty("data").GetProperty("data").GetString());
                }
                Assert(outBuf.ToString().Contains(wsMarker, StringComparison.Ordinal), $"WS #1 未收到 ConPTY 命令输出：{outBuf}");

                // Allow final attribute flush then intentionally disconnect WS #1
                Thread.Sleep(150);
                ws1.CloseAsync(cts.Token).GetAwaiter().GetResult();
            }

            // 3. Reconnect with brand-new WS #2 + mutual Ed25519 auth -> 1-frame pty_snapshot restore!
            using (var ws2 = ConnectAndMutualAuthWs(srv.Port, hostId, hostPub, deviceId, devSeed, cts.Token))
            {
                SendWsJson(ws2, new { type = "pty_snapshot", reqId = "snap-1", data = new { ptyId } }, cts.Token);
                using (var snapDoc = WaitForWsMessageType(ws2, "pty_snapshot", cts.Token))
                {
                    var d = snapDoc.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), "重连后 pty_snapshot 应返回 success=true");
                    Assert(d.GetProperty("ptyId").GetString() == ptyId, "pty_snapshot ptyId 不匹配");
                    var ansiFrame = d.GetProperty("ansiFrame").GetString() ?? "";
                    var stateEpoch = d.GetProperty("stateEpoch").GetInt64();
                    var cols = d.GetProperty("cols").GetInt32();
                    var rows = d.GetProperty("rows").GetInt32();

                    Assert(cols == 104 && rows == 28 && stateEpoch > 0, $"快照维度/Epoch 异常：{cols}x{rows} epoch={stateEpoch}");
                    Assert(ansiFrame.Contains(wsMarker, StringComparison.Ordinal), $"断线重连 1 帧快照未恢复历史输出：{ansiFrame}");
                    Assert(HasAnsiColorSgr(ansiFrame), $"断线重连 1 帧快照应包含 ANSI 彩色转义：{EscapeForLog(ansiFrame)}");

                    var clientVt = new VtScreenSnapshotEngine(cols, rows);
                    clientVt.Feed(ansiFrame);
                    Assert(SnapshotContainsColoredMarker(clientVt.ExportSnapshot(), wsMarker),
                        "客户端 1 帧恢复后终端网格应同时还原历史文本与彩色样式");
                    Console.WriteLine($"[PASS] WS reconnect pty_snapshot 1-frame restore: {cols}x{rows} epoch={stateEpoch}");
                }

                // Close ConPTY and confirm snapshot returns success=false
                SendWsJson(ws2, new { type = "pty_close", data = new { ptyId } }, cts.Token);
                using (var closedDoc = WaitForWsMessageType(ws2, "pty_closed", cts.Token))
                {
                    Assert(closedDoc.RootElement.GetProperty("data").GetProperty("success").GetBoolean(), "pty_close 应成功");
                }
                SendWsJson(ws2, new { type = "pty_snapshot", reqId = "snap-gone", data = new { ptyId } }, cts.Token);
                using (var goneDoc = WaitForWsMessageType(ws2, "pty_snapshot", cts.Token))
                {
                    Assert(!goneDoc.RootElement.GetProperty("data").GetProperty("success").GetBoolean(), "关闭终端后 pty_snapshot 应返回 success=false");
                }

                // 4. auth_scopes_list + auth_scope_issue (pet_visitor + escalation block) + auth_scope_revoke
                long initialEpoch;
                SendWsJson(ws2, new { type = "auth_scopes_list", reqId = "sc-1", data = new { } }, cts.Token);
                using (var listDoc = WaitForWsMessageType(ws2, "auth_scopes_list", cts.Token))
                {
                    var d = listDoc.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), "auth_scopes_list 应成功");
                    initialEpoch = d.GetProperty("revocationEpoch").GetInt64();
                    Assert(initialEpoch >= 1, "初始 RevocationEpoch 应 >= 1");

                    var scopesArr = d.GetProperty("scopes");
                    Assert(scopesArr.GetArrayLength() == 3, "必须严格包含 3 个隔离作用域");
                    var pubSet = new HashSet<string>(StringComparer.Ordinal);
                    var wireSet = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var s in scopesArr.EnumerateArray())
                    {
                        wireSet.Add(s.GetProperty("scope").GetString()!);
                        pubSet.Add(s.GetProperty("publicKeyBase64").GetString()!);
                    }
                    Assert(wireSet.Contains("remote_control") && wireSet.Contains("p2p_sync") && wireSet.Contains("pet_visitor"),
                        "三作用域名称必须完整包含 remote_control/p2p_sync/pet_visitor");
                    Assert(pubSet.Count == 3, "三作用域 Ed25519 签发公钥必须物理隔离互不相同");
                    Assert(File.Exists(scopeRegFile), "首次使用后应持久化至 _appDataOverride 隔离目录");
                }

                // 4a. Escalation attempt: requesting RemoteTerminal inside pet_visitor MUST be blocked
                var (_, guestPub) = MobileEd25519.GenerateKeyPair();
                var guestPubB64 = MobileEd25519.ToBase64Url(guestPub);
                SendWsJson(ws2, new
                {
                    type = "auth_scope_issue",
                    reqId = "sc-esc",
                    data = new
                    {
                        scope = "pet_visitor",
                        subjectPublicKey = guestPubB64,
                        capabilities = new[] { "RemoteTerminal" },
                        ttlSeconds = 600
                    }
                }, cts.Token);
                using (var escDoc = WaitForWsMessageType(ws2, "auth_scope_issued", cts.Token))
                {
                    var d = escDoc.RootElement.GetProperty("data");
                    Assert(!d.GetProperty("success").GetBoolean() && d.GetProperty("error").GetString() == "capability_out_of_scope",
                        "pet_visitor 申请 RemoteTerminal 越权必须被拦截");
                }

                // 4b. Legitimate pet_visitor token issuance
                string issuedTokenId;
                RemoteScopedToken issuedToken;
                SendWsJson(ws2, new
                {
                    type = "auth_scope_issue",
                    reqId = "sc-iss",
                    data = new
                    {
                        scope = "pet_visitor",
                        subjectPublicKey = guestPubB64,
                        subjectLabel = "FriendGuest",
                        capabilities = new[] { "PetVisitorPresenceRead", "PetVisitorEmoteSend" },
                        ttlSeconds = 1800
                    }
                }, cts.Token);
                using (var issDoc = WaitForWsMessageType(ws2, "auth_scope_issued", cts.Token))
                {
                    var d = issDoc.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), $"签发 pet_visitor 令牌失败：{d}");
                    Assert(d.GetProperty("scope").GetString() == "pet_visitor", "令牌作用域应为 pet_visitor");
                    var tokEl = d.GetProperty("token");
                    issuedToken = JsonSerializer.Deserialize<RemoteScopedToken>(tokEl.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
                    Assert(issuedToken is not null && !string.IsNullOrWhiteSpace(issuedToken.TokenId), "应返回完整 RemoteScopedToken");
                    issuedTokenId = issuedToken!.TokenId;
                }

                // Verify issued token against reloaded isolated registry
                var verifyRegBefore = RemoteAuthScopeRegistry.LoadOrCreate(tmp.Root);
                var okPet = verifyRegBefore.VerifyToken(issuedToken, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorPresenceRead, guestPub);
                Assert(okPet.IsValid, $"合法 pet_visitor 令牌应校验通过：{okPet.Message}");
                var denyCross = verifyRegBefore.VerifyToken(issuedToken, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, guestPub);
                Assert(!denyCross.IsValid && denyCross.RejectReason == RemoteTokenRejectReason.ScopeMismatch,
                    "pet_visitor 令牌严禁跨作用域访问 RemoteControl");
                var denyUnissuedBit = verifyRegBefore.VerifyToken(issuedToken, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorLookRead, guestPub);
                Assert(!denyUnissuedBit.IsValid && denyUnissuedBit.RejectReason == RemoteTokenRejectReason.CapabilityDenied,
                    "未授予的能力位应被拒绝");

                // 4c. Irreversible revoke via WS auth_scope_revoke -> RevocationEpoch increments
                long revokedEpoch;
                SendWsJson(ws2, new
                {
                    type = "auth_scope_revoke",
                    reqId = "sc-rev",
                    data = new { scope = "pet_visitor", tokenId = issuedTokenId, reason = "wire_e2e_test" }
                }, cts.Token);
                using (var revDoc = WaitForWsMessageType(ws2, "auth_scope_revoked", cts.Token))
                {
                    var d = revDoc.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), "auth_scope_revoke 应成功");
                    revokedEpoch = d.GetProperty("revocationEpoch").GetInt64();
                    Assert(revokedEpoch > initialEpoch, $"撤销后 RevocationEpoch 必须递增：{revokedEpoch} <= {initialEpoch}");
                }

                var verifyRegAfter = RemoteAuthScopeRegistry.LoadOrCreate(tmp.Root);
                var afterRev = verifyRegAfter.VerifyToken(issuedToken, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorPresenceRead, guestPub);
                Assert(!afterRev.IsValid && afterRev.RejectReason == RemoteTokenRejectReason.TokenRevoked,
                    $"撤销后令牌必须被不可逆拒绝，实际：{afterRev}");
                Console.WriteLine($"[PASS] WS auth_scope issue/isolate/revoke: token={issuedTokenId} epoch={initialEpoch}->{revokedEpoch}");

                // 5. stream_transport_status (Iroh NodeId derived from _hostIdentity + WebSocket fallback)
                SendWsJson(ws2, new { type = "stream_transport_status", reqId = "tr-1", data = new { } }, cts.Token);
                using (var trDoc = WaitForWsMessageType(ws2, "stream_transport_status", cts.Token))
                {
                    var d = trDoc.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), "stream_transport_status 应成功");
                    var expectedNodeId = IrohNodeIdCodec.FromHostIdentity(srv.HostIdentity);
                    var actualNodeId = d.GetProperty("nodeId").GetString() ?? "";
                    Assert(actualNodeId == expectedNodeId && IrohNodeIdCodec.IsValid(actualNodeId),
                        $"NodeId 应由 _hostIdentity Ed25519 公钥经 IrohNodeIdCodec 推导：{actualNodeId} != {expectedNodeId}");
                    Assert(d.GetProperty("nodeFingerprint").GetString() == srv.HostIdentity.Fingerprint,
                        "NodeId 指纹应与主机 Ed25519 指纹一致");
                    Assert(d.GetProperty("transportMode").GetString() == TransportFallbackMode.WebSocketFallback.ToString(),
                        $"无侧车二进制时应回退 WebSocketFallback，实际：{d.GetProperty("transportMode").GetString()}");
                    Assert(d.GetProperty("isWebSocketFallback").GetBoolean(), "isWebSocketFallback 应为 true");
                    Console.WriteLine($"[PASS] WS stream_transport_status: mode=WebSocketFallback nodeId={d.GetProperty("shortNodeId").GetString()} fp={srv.HostIdentity.Fingerprint}");
                }

                // 6. vdisplay_status (read-only IDD probe + banner state) & vdisplay_emergency_restore
                SendWsJson(ws2, new { type = "vdisplay_status", reqId = "vd-1", data = new { } }, cts.Token);
                using (var vdDoc = WaitForWsMessageType(ws2, "vdisplay_status", cts.Token))
                {
                    var d = vdDoc.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean(), "vdisplay_status 应成功");
                    var drv = d.GetProperty("driver");
                    Assert(drv.GetProperty("status").GetString() == VirtualDisplayDriverStatus.NotInstalled.ToString(),
                        $"只读探测应安全返回 NotInstalled（不加载 dxgi.dll），实际：{drv.GetProperty("status").GetString()}");
                    Assert(drv.GetProperty("requiresManualInstall").GetBoolean(), "未安装驱动时应提示手动安装");
                    Assert(!d.GetProperty("session").GetProperty("isActive").GetBoolean(), "默认会话应为非活跃");
                    Assert(!d.GetProperty("banner").GetProperty("isVisible").GetBoolean(), "默认隐私屏横幅应不可见");
                }

                // Verify idle emergency restore succeeds cleanly
                SendWsJson(ws2, new { type = "vdisplay_emergency_restore", reqId = "vd-er-idle", data = new { } }, cts.Token);
                using (var erIdle = WaitForWsMessageType(ws2, "vdisplay_emergency_restore", cts.Token))
                {
                    var d = erIdle.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean() && d.GetProperty("isFullyClean").GetBoolean(),
                        $"空闲紧急恢复应干净通过：{d}");
                }

                // Attach an active privacy display controller to verify live banner reporting, WS emergency restore, and Dispose cleanup
                var primaryDisplay = new PhysicalDisplayInfo("DISP_MAIN", @"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), 96, IsPrimary: true);
                fakeDriver = new FakeVirtualDisplayDriver([primaryDisplay]);
                var privacyCtrl = new PrivacyDisplaySessionController(
                    fakeDriver,
                    windowHost: null,
                    ledger: WindowMigrationLedger.LoadOrCreate(Path.Combine(tmp.Root, "cache", "vdisp-wire-ledger.json")),
                    clock: () => BaseTime);
                srv.AttachPrivacyDisplayController(privacyCtrl);

                var startRes = privacyCtrl.StartSession(new PrivacyDisplayStartRequest
                {
                    SessionId = "wire-vdisp-01",
                    PhoneSpec = new PhoneDisplaySpec(1080, 2400, 420, VirtualDisplayOrientation.Portrait, 60),
                    ClientLabel = "WireTestPhone",
                    BlankPhysicalDisplays = true,
                    CallerScope = RemoteAuthScope.RemoteControl
                });
                Assert(startRes.Success && privacyCtrl.IsActive && privacyCtrl.PhysicalDisplaysBlanked,
                    $"测试用活跃隐私屏会话启动失败：{startRes.Message}");

                SendWsJson(ws2, new { type = "vdisplay_status", reqId = "vd-active", data = new { } }, cts.Token);
                using (var vdActive = WaitForWsMessageType(ws2, "vdisplay_status", cts.Token))
                {
                    var d = vdActive.RootElement.GetProperty("data");
                    Assert(d.GetProperty("session").GetProperty("isActive").GetBoolean(), "活跃隐私屏会话应反映在 vdisplay_status");
                    var banner = d.GetProperty("banner");
                    Assert(banner.GetProperty("isVisible").GetBoolean() && !banner.GetProperty("canDismiss").GetBoolean() && banner.GetProperty("physicalDisplaysBlanked").GetBoolean(),
                        "活跃隐私屏横幅必须可见、不可关闭且标明实体屏已关闭");
                }

                SendWsJson(ws2, new { type = "vdisplay_emergency_restore", reqId = "vd-er-active", data = new { } }, cts.Token);
                using (var erActive = WaitForWsMessageType(ws2, "vdisplay_emergency_restore", cts.Token))
                {
                    var d = erActive.RootElement.GetProperty("data");
                    Assert(d.GetProperty("success").GetBoolean()
                        && d.GetProperty("isFullyClean").GetBoolean()
                        && d.GetProperty("physicalDisplaysWereBlanked").GetBoolean()
                        && d.GetProperty("physicalDisplaysRestored").GetBoolean()
                        && d.GetProperty("virtualDisplayDestroyed").GetBoolean(),
                        $"活跃隐私屏 WS 紧急恢复应完整恢复实体屏并销毁虚拟副屏：{d}");
                    Assert(!d.GetProperty("banner").GetProperty("isVisible").GetBoolean(), "紧急恢复后横幅应隐藏");
                }
                Assert(fakeDriver.EnablePhysicalCalls >= 1 && fakeDriver.ActiveVirtualDisplays.Count == 0,
                    "WS 紧急恢复应实际恢复实体屏输出并销毁虚拟屏");

                // Start a second active privacy session and verify MobileRemoteServer.Dispose() unconditionally restores & cleans it up!
                var startRes2 = privacyCtrl.StartSession(new PrivacyDisplayStartRequest
                {
                    SessionId = "wire-vdisp-dispose",
                    PhoneSpec = new PhoneDisplaySpec(1080, 2400, 420, VirtualDisplayOrientation.Portrait, 60),
                    ClientLabel = "WireTestPhone",
                    BlankPhysicalDisplays = true,
                    CallerScope = RemoteAuthScope.RemoteControl
                });
                Assert(startRes2.Success && fakeDriver.ActiveVirtualDisplays.Count == 1, "第二轮活跃隐私屏会话启动失败");

                ws2.CloseAsync(cts.Token).GetAwaiter().GetResult();
            }
        }
        finally
        {
            srv.Dispose();
        }

        Assert(fakeDriver is not null && fakeDriver.EnablePhysicalCalls >= 2 && fakeDriver.ActiveVirtualDisplays.Count == 0,
            "MobileRemoteServer.Dispose() 必须在存在活跃隐私屏会话时强制恢复实体屏并销毁虚拟副屏");
        Console.WriteLine("[PASS] WS vdisplay_status / vdisplay_emergency_restore / Dispose teardown verified");
    }

    private static void TestEmbeddedMobileRemoteHtmlContract()
    {
        // 1. Inspect embedded resource directly from FtcSwitcher assembly
        var asm = typeof(MobileRemoteServer).Assembly;
        using var stream = asm.GetManifestResourceStream("FtcSwitcher.Assets.MobileRemoteApp.html");
        Assert(stream is not null, "FtcSwitcher 程序集缺少内嵌资源 FtcSwitcher.Assets.MobileRemoteApp.html");
        string html;
        using (var sr = new StreamReader(stream!, Encoding.UTF8))
            html = sr.ReadToEnd();

        Assert(html.Contains("pty_snapshot", StringComparison.Ordinal), "MobileRemoteApp.html 必须包含 pty_snapshot 终端 1 帧恢复逻辑");
        Assert(html.Contains("FTV1", StringComparison.Ordinal), "MobileRemoteApp.html 必须包含 FTV1 帧头解析");
        Assert(html.Contains("H.264", StringComparison.Ordinal)
            && html.Contains("JPEG", StringComparison.Ordinal)
            && html.Contains("HEVC", StringComparison.Ordinal)
            && html.Contains("AV1", StringComparison.Ordinal),
            "MobileRemoteApp.html 必须识别并展示 H.264 / JPEG / HEVC / AV1 编解码器名称");
        Assert(html.Contains("auth_scopes_list", StringComparison.Ordinal)
            && html.Contains("vdisplay_status", StringComparison.Ordinal)
            && html.Contains("vdisplay_emergency_restore", StringComparison.Ordinal)
            && html.Contains("stream_transport_status", StringComparison.Ordinal),
            "MobileRemoteApp.html 必须包含作用域、传输与隐私屏状态/紧急恢复触发函数");
        Assert(!Regex.IsMatch(html, @"<(script|link)[^>]+https?://", RegexOptions.IgnoreCase),
            "MobileRemoteApp.html 必须保持单文件零外部 CDN 依赖");

        // 2. Also verify live HTTP GET / serves the upgraded HTML
        using var tmp = new TempDir();
        var settings = new SwitcherSettings { MobileRemotePort = 0, MobileRemoteAllowLan = false };
        using var agents = new MobileAgentSessionManager(tmp.Root);
        using var srv = new MobileRemoteServer(settings, agents, tmp.Root, tmp.Root, tmp.Root);
        var (okStart, startMsg) = srv.Start(preferredPort: 0, allowLan: false, enableDiscovery: false);
        Assert(okStart, startMsg);

        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(srv.LocalUrl), Timeout = TimeSpan.FromSeconds(5) };
        var fetched = http.GetStringAsync("/").GetAwaiter().GetResult();
        Assert(fetched == html, "HTTP GET / 返回内容应与内嵌 MobileRemoteApp.html 一致");

        Console.WriteLine($"[PASS] Embedded MobileRemoteApp.html verified ({Encoding.UTF8.GetByteCount(html)} bytes, zero CDN)");
    }

    // ==================== Helpers ====================

    private static MobileRawWebSocket ConnectAndMutualAuthWs(
        int port,
        string hostId,
        byte[] hostPub,
        string deviceId,
        byte[] devSeed,
        CancellationToken ct)
    {
        var ws = MobileRawWebSocket.ConnectClientAsync(new Uri($"ws://127.0.0.1:{port}/ws"), ct).GetAwaiter().GetResult();
        try
        {
            var chJson = RecvWsText(ws, ct);
            using var chDoc = JsonDocument.Parse(chJson);
            Assert(chDoc.RootElement.GetProperty("type").GetString() == "auth_challenge", "首帧应为 auth_challenge");
            var nonce = chDoc.RootElement.GetProperty("data").GetProperty("nonce").GetString()!;
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var sig = MobileEd25519.ToBase64Url(MobileEd25519.Sign(devSeed, Encoding.UTF8.GetBytes(MobileEd25519.BuildAuthPayload("client_ws", hostId, deviceId, nonce, ts))));
            SendWsJson(ws, new { type = "auth_response", data = new { deviceId, ts, sig } }, ct);

            var okJson = RecvWsText(ws, ct);
            using var okDoc = JsonDocument.Parse(okJson);
            Assert(okDoc.RootElement.GetProperty("type").GetString() == "auth_ok", $"双向鉴权失败：{okJson}");
            var okData = okDoc.RootElement.GetProperty("data");
            var hostSig = okData.GetProperty("hostSig").GetString()!;
            var hostTs = okData.GetProperty("ts").GetInt64();
            Assert(MobileEd25519.TryDecodeBase64Key(hostSig, 64, out var hostSigBytes), "主机回签编码无效");
            Assert(MobileEd25519.Verify(hostPub, Encoding.UTF8.GetBytes(MobileEd25519.BuildAuthPayload("host_ok", hostId, deviceId, nonce, hostTs)), hostSigBytes),
                "WebSocket 主机 Ed25519 回签校验失败");
            return ws;
        }
        catch
        {
            ws.Dispose();
            throw;
        }
    }

    private static void SendWsJson(MobileRawWebSocket ws, object payload, CancellationToken ct)
        => ws.SendTextAsync(JsonSerializer.Serialize(payload), ct).GetAwaiter().GetResult();

    private static string RecvWsText(MobileRawWebSocket ws, CancellationToken ct)
    {
        while (true)
        {
            var msg = ws.ReceiveMessageAsync(ct).GetAwaiter().GetResult() ?? throw new IOException("WS closed unexpectedly");
            if (msg.Opcode == RawWsOpcode.Text)
                return Encoding.UTF8.GetString(msg.Payload);
        }
    }

    private static JsonDocument WaitForWsMessageType(MobileRawWebSocket ws, string expectedType, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var txt = RecvWsText(ws, ct);
            var doc = JsonDocument.Parse(txt);
            if (doc.RootElement.TryGetProperty("type", out var tEl)
                && string.Equals(tEl.GetString(), expectedType, StringComparison.Ordinal))
            {
                return doc;
            }
            doc.Dispose();
        }
        throw new TimeoutException($"等待 WebSocket 消息 type={expectedType} 超时");
    }

    private static bool HasAnsiColorSgr(string ansiFrame)
        => Regex.IsMatch(ansiFrame, @"\x1b\[[0-9;]*(3[0-8]|4[0-8]|9[0-7]|10[0-7])[0-9;]*m");

    private static bool SnapshotContainsColoredMarker(VtScreenSnapshot snap, string marker)
    {
        bool CheckLines(IReadOnlyList<VtSnapshotLine> lines, Func<int, int, VtCell> cellGetter)
        {
            for (int r = 0; r < lines.Count; r++)
            {
                var idx = lines[r].Text.IndexOf(marker, StringComparison.Ordinal);
                if (idx < 0) continue;
                for (int c = idx; c < idx + marker.Length && c < snap.Cols; c++)
                {
                    var cell = cellGetter(r, c);
                    if (cell.Style.Foreground != VtColor.Default || cell.Style.Background != VtColor.Default)
                        return true;
                }
            }
            return false;
        }

        return CheckLines(snap.ScreenLines, snap.GetScreenCell)
            || CheckLines(snap.Scrollback, snap.GetScrollbackCell);
    }

    private static string EscapeForLog(string s)
        => s.Replace("\x1b", "\\x1b").Replace("\r", "\\r").Replace("\n", "\\n");

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private sealed class FakeVirtualDisplayDriver : IVirtualDisplayDriver
    {
        private readonly List<PhysicalDisplayInfo> _physical;
        private int _nextId;

        public HashSet<string> ActiveVirtualDisplays { get; } = new(StringComparer.Ordinal);
        public int EnablePhysicalCalls { get; private set; }
        public int DisablePhysicalCalls { get; private set; }

        public FakeVirtualDisplayDriver(IEnumerable<PhysicalDisplayInfo> physical)
            => _physical = physical.ToList();

        public VirtualDisplayDriverProbeResult Probe() => new(
            VirtualDisplayDriverStatus.Available,
            VirtualDisplayDriverKind.MttVDD,
            "Virtual-Display-Driver (MttVDD)",
            "MttVDD Virtual Display Adapter",
            [new DetectedVirtualDisplayDriver(VirtualDisplayDriverKind.MttVDD, "Virtual-Display-Driver (MttVDD)", "MttVDD Virtual Display Adapter", 0, 1L, 90)],
            "Fake IDD available",
            RequiresManualInstall: false,
            InstallGuidance: null);

        public IReadOnlyList<PhysicalDisplayInfo> GetPhysicalDisplays() => _physical;

        public bool TryCreateVirtualDisplay(string sessionId, VirtualDisplayProfile profile, VirtualDisplayLayout layout, out string virtualDisplayId, out string error)
        {
            virtualDisplayId = $"vdisp-fake-{++_nextId}";
            ActiveVirtualDisplays.Add(virtualDisplayId);
            error = string.Empty;
            return true;
        }

        public bool TryDestroyVirtualDisplay(string virtualDisplayId, out string error)
        {
            ActiveVirtualDisplays.Remove(virtualDisplayId);
            error = string.Empty;
            return true;
        }

        public bool TrySetPhysicalDisplaysOutputEnabled(IReadOnlyList<string> displayIds, bool enabled, out string error)
        {
            if (enabled) EnablePhysicalCalls++;
            else DisablePhysicalCalls++;
            error = string.Empty;
            return true;
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ftc-remote-wire-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }
}
