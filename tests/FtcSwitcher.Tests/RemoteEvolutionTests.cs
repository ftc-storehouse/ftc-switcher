using System.Diagnostics;
using System.Text;
using FtcSwitcher.Remote;

namespace FtcSwitcher.Tests;

internal static class RemoteEvolutionTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("REMOTE_EVOLUTION_SR2_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"REMOTE_EVOLUTION_SR2_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        TestVtScreenSnapshotAndAnsiOneFrameRestore();
        TestMoshPredictionConfirmSuppressAndRollback();
        TestRemoteAuthThreeScopesIsolationAndAntiResurrection();
        TestIrohNodeIdDatagramMigrationAndFallback();
    }

    private static void TestVtScreenSnapshotAndAnsiOneFrameRestore()
    {
        var vt = new VtScreenSnapshotEngine(cols: 40, rows: 5, maxScrollbackLines: 3);

        // Push 4 lines that will scroll off into ring-buffer (capacity 3 -> oldest evicted)
        vt.Feed("\x1b[31mold-dropped-0\x1b[0m\r\n");
        vt.Feed("\x1b[32mhist-1-green\x1b[0m\r\n");
        vt.Feed("\x1b[38;5;208mhist-2-idx208\x1b[0m\r\n");
        vt.Feed("\x1b[1;4;38;2;12;180;245mhist-3-rgb\x1b[0m\r\n");

        // Viewport rows 0..4 with ANSI16 bright, 256-color, TrueColor (semicolon + colon), attributes, trailing colored spaces
        vt.Feed("\x1b[93;44mrow0-bright\x1b[0m  \r\n");
        vt.Feed("\x1b[3;9;38;5;46;48;5;236mrow1-256\x1b[48;5;236m   \x1b[0m\r\n");
        vt.Feed("\x1b[38;2;255;100;50;48;2;10;20;30mrow2-tc\x1b[0m \x1b[38:2::77:188:99mcolon\x1b[0m\r\n");

        // Split UTF-8 3-byte Chinese character '中' (0xE4 0xB8 0xAD) across two FeedUtf8 calls
        byte[] zhBytes = Encoding.UTF8.GetBytes("中");
        Assert(zhBytes.Length == 3, "UTF-8 '中' 应为 3 字节");
        vt.FeedUtf8(zhBytes.AsSpan(0, 2));
        vt.FeedUtf8(zhBytes.AsSpan(2, 1));
        vt.Feed("文OK");

        // Test DCH and cursor positioning + active style + hidden cursor
        vt.Feed("\r\nABCDE\x1b[3D\x1b[2P"); // ABCDE -> cursor on C -> delete CD -> ABE
        vt.Feed("\x1b[2;6H"); // 1-based row 2, col 6 -> 0-based (1, 5)
        vt.Feed("\x1b[1;38;2;99;88;77m");
        vt.Feed("\x1b[?25l");

        var snap = vt.ExportSnapshot();
        Assert(snap.Scrollback.Count == 3, $"滚动历史环形缓冲上限应为 3，实际 {snap.Scrollback.Count}");
        Assert(snap.Scrollback[0].GetTrimmedText() == "hist-1-green", $"最旧历史行应被淘汰，实际 {snap.Scrollback[0].GetTrimmedText()}");
        Assert(snap.Scrollback[1].GetTrimmedText() == "hist-2-idx208", $"历史第 2 行不匹配：{snap.Scrollback[1].GetTrimmedText()}");
        Assert(snap.Scrollback[2].GetTrimmedText() == "hist-3-rgb", $"历史第 3 行不匹配：{snap.Scrollback[2].GetTrimmedText()}");
        Assert(snap.GetScreenLineText(0) == "row0-bright", $"第 0 行文本不匹配：{snap.GetScreenLineText(0)}");
        Assert(snap.GetScreenLineText(2) == "row2-tc colon", $"第 2 行文本不匹配：{snap.GetScreenLineText(2)}");
        Assert(snap.GetScreenLineText(3) == "中文OK", $"分片 UTF-8 中文解析失败：{snap.GetScreenLineText(3)}");
        Assert(snap.GetScreenLineText(4) == "ABE", $"DCH 删除字符结果错误：{snap.GetScreenLineText(4)}");
        Assert(snap.CursorRow == 1 && snap.CursorCol == 5, $"光标位置应为 (1,5)，实际 ({snap.CursorRow},{snap.CursorCol})");
        Assert(!snap.CursorVisible, "光标应为隐藏状态");

        // Verify colon TrueColor cell
        var colonCell = snap.GetScreenCell(2, 8);
        Assert(colonCell.Glyph == 'c' && colonCell.Style.Foreground == VtColor.FromRgb(77, 188, 99),
            $"冒号 TrueColor 解析失败：{colonCell}");

        // Single-frame ANSI restore into a brand-new engine
        string ansiFrame = snap.ToAnsiFrame(includeScrollback: true);
        byte[] ansiBytes = snap.ToAnsiFrameBytes(includeScrollback: true);
        Assert(ansiBytes.SequenceEqual(AtomicIo.Utf8NoBom.GetBytes(ansiFrame)), "ToAnsiFrameBytes 应为无 BOM UTF-8");

        var restoredEngine = new VtScreenSnapshotEngine(cols: 40, rows: 5, maxScrollbackLines: 3);
        restoredEngine.Feed("dirty-previous-content\r\n");
        restoredEngine.Feed(ansiFrame);
        var restored = restoredEngine.ExportSnapshot();

        Assert(restored.Scrollback.Count == snap.Scrollback.Count,
            $"1 帧恢复后滚回行数不匹配：{restored.Scrollback.Count} != {snap.Scrollback.Count}");
        for (int i = 0; i < snap.Scrollback.Count; i++)
        {
            for (int c = 0; c < snap.Cols; c++)
            {
                var origCell = snap.GetScrollbackCell(i, c);
                var restCell = restored.GetScrollbackCell(i, c);
                Assert(origCell == restCell, $"滚回行 {i} 列 {c} 恢复不一致：{restCell} != {origCell}");
            }
        }

        for (int r = 0; r < snap.Rows; r++)
        {
            for (int c = 0; c < snap.Cols; c++)
            {
                var origCell = snap.GetScreenCell(r, c);
                var restCell = restored.GetScreenCell(r, c);
                Assert(origCell == restCell, $"视口行 {r} 列 {c} 恢复不一致：{restCell} != {origCell}");
            }
        }

        Assert(restored.CursorRow == snap.CursorRow && restored.CursorCol == snap.CursorCol,
            $"恢复光标不一致：({restored.CursorRow},{restored.CursorCol}) != ({snap.CursorRow},{snap.CursorCol})");
        Assert(restored.CursorVisible == snap.CursorVisible, "恢复光标可见性不一致");
        Assert(restored.ActiveStyle == snap.ActiveStyle, $"恢复 ActiveStyle 不一致：{restored.ActiveStyle} != {snap.ActiveStyle}");

        // JSON snapshot round-trip
        var json = snap.ToJson();
        var fromJson = VtScreenSnapshot.FromJson(json);
        Assert(fromJson is not null && fromJson.StateEpoch == snap.StateEpoch && fromJson.GetScreenCell(2, 0) == snap.GetScreenCell(2, 0),
            "VtScreenSnapshot JSON 往返失败");

        // Alternate screen save/restore does not pollute scrollback
        int sbBeforeAlt = vt.ScrollbackCount;
        vt.Feed("\x1b[?1049h\x1b[36malt-vim-screen\r\nline2\r\nline3\r\nline4\r\nline5\r\nline6");
        Assert(vt.ExportSnapshot().AlternateScreenActive, "应已进入备用屏");
        Assert(vt.ScrollbackCount == sbBeforeAlt, "备用屏滚屏不得污染主屏滚动历史");
        vt.Feed("\x1b[?1049l");
        var backPrimary = vt.ExportSnapshot();
        Assert(!backPrimary.AlternateScreenActive && backPrimary.GetScreenLineText(0) == "row0-bright",
            "退出备用屏后应完整还原主屏内容");
    }

    private static void TestMoshPredictionConfirmSuppressAndRollback()
    {
        var serverVt = new VtScreenSnapshotEngine(cols: 40, rows: 4);
        serverVt.Feed("$ ");
        var proto = new MoshPredictionProtocol(serverVt.ExportSnapshot(), noEchoSuppressionThreshold: 2);

        // 1. 0ms speculative echo + backspace + partial/full confirmation
        var p1 = proto.EnqueueLocalInput("g");
        var p2 = proto.EnqueueLocalInput("i");
        var p3 = proto.EnqueueLocalInput("x");
        var p4 = proto.EnqueueLocalInput("\b");
        var p5 = proto.EnqueueLocalInput("t");
        Assert(p1.InputSeq == 1 && p5.InputSeq == 5, "InputSeq 必须严格单调递增");
        Assert(p1.LocallyPredicted && p4.LocallyPredicted && p5.LocallyPredicted, "普通按键与退格应立即本地预测");
        Assert(p5.Overlay.GetLine(0) == "$ git", $"本地预测行应为 '$ git'，实际 '{p5.Overlay.GetLine(0)}'");
        Assert(p5.Overlay.CursorCol == 5 && p5.Overlay.PendingCount == 5, "预测光标与待确认数不匹配");

        // Partial ack of seq 1..2 ("gi")
        serverVt.Feed("gi");
        var ackPartial = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: 2);
        Assert(!ackPartial.MismatchDetected && ackPartial.CommittedCount == 2,
            $"部分确认应提交 2 项且无失配，实际 committed={ackPartial.CommittedCount}, mismatch={ackPartial.MismatchDetected}");
        Assert(ackPartial.Overlay.GetLine(0) == "$ git" && ackPartial.Overlay.PendingCount == 3,
            "部分确认后剩余未确认预测应继续保留");

        // Full ack of seq 3..5 ("x\b \b" + "t" -> "t")
        serverVt.Feed("x\b \bt");
        var ackFull = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: 5);
        Assert(!ackFull.MismatchDetected && ackFull.CommittedCount == 3 && !ackFull.Overlay.HasPendingPredictions,
            "全部确认后应清空待确认队列");
        Assert(proto.ConfirmedPredictionsCount == 5, $"累计确认数应为 5，实际 {proto.ConfirmedPredictionsCount}");

        // Stale frame ignored
        var stale = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: 1);
        Assert(stale.AckInputSeq == 5 && !stale.MismatchDetected && stale.CommittedCount == 0, "过期 ack 帧应被忽略");

        // 2. Mismatch immediate rollback (e.g. server expanded/substituted text)
        _ = proto.EnqueueLocalInput(" ");
        var pm2 = proto.EnqueueLocalInput("s");
        Assert(pm2.Overlay.GetLine(0) == "$ git s", "失配前应显示本地预测");
        serverVt.Feed(" status");
        var rollback = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: pm2.InputSeq);
        Assert(rollback.MismatchDetected && rollback.RolledBackCount == 2 && proto.RollbackCount == 1,
            $"失配应立即回滚，实际 {rollback}");
        Assert(rollback.Overlay.GetLine(0) == "$ git status" && rollback.Overlay.PendingCount == 0,
            $"回滚后应完全等于权威快照，实际 '{rollback.Overlay.GetLine(0)}'");

        // 3a. Extended 256-color / TrueColor containing '8' or '0' must NOT falsely suppress prediction
        serverVt.Feed("\x1b[38;5;8m\x1b[38;2;0;8;28m");
        var colorUpdate = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: pm2.InputSeq, rawAnsiChunk: "\x1b[38;5;8m\x1b[38;2;0;8;28m");
        Assert(colorUpdate.State == MoshPredictionState.Active, $"扩展颜色 38;5;8 不得误触发 SGR 8 抑制，实际 {colorUpdate.State}");

        // 3b. SGR 8 conceal & recovery via SGR 28
        serverVt.Feed("\x1b[8m");
        var sgr8 = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: pm2.InputSeq, rawAnsiChunk: "\x1b[8m");
        Assert(sgr8.State == MoshPredictionState.SuppressedControlSequence && sgr8.EchoSuppressionTriggered, "SGR 8 应触发预测抑制");
        var hiddenKey = proto.EnqueueLocalInput("p");
        Assert(!hiddenKey.LocallyPredicted && !hiddenKey.Overlay.GetLine(0).EndsWith("p", StringComparison.Ordinal),
            "SGR 8 抑制期间绝不得本地回显字符");
        serverVt.Feed("\x1b[28m");
        var sgr28 = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: hiddenKey.InputSeq, rawAnsiChunk: "\x1b[28m");
        Assert(sgr28.State == MoshPredictionState.Active, "SGR 28 应恢复本地预测");

        // 3c. Password prompt auto-suppression (English & Chinese)
        serverVt.Feed("\r\nPassword: ");
        var pwdFrame = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: hiddenKey.InputSeq);
        Assert(pwdFrame.State == MoshPredictionState.SuppressedControlSequence, "Password: 提示应自动暂停预测");
        var sec = proto.EnqueueLocalInput("s");
        Assert(!sec.LocallyPredicted && sec.Overlay.GetLine(1) == "Password:", "密码提示行不得泄露预测字符");
        var secEnter = proto.EnqueueLocalInput("\r");
        serverVt.Feed("\r\nEnter key> ");
        var afterPwd = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: secEnter.InputSeq);
        Assert(afterPwd.State == MoshPredictionState.Active, "离开密码提示行后应自动恢复预测");

        // 3d. Consecutive no-echo probing (threshold = 2) without password prompt text
        var ne1 = proto.EnqueueLocalInput("a");
        Assert(ne1.LocallyPredicted, "无提示首字符先尝试预测");
        var ne1Res = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: ne1.InputSeq);
        Assert(ne1Res.MismatchDetected && ne1Res.State == MoshPredictionState.Active, "第 1 次无回显应回滚但尚未达阈值 2");

        var ne2 = proto.EnqueueLocalInput("b");
        var ne2Res = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: ne2.InputSeq);
        Assert(ne2Res.MismatchDetected && ne2Res.EchoSuppressionTriggered && ne2Res.State == MoshPredictionState.SuppressedNoEchoDetected,
            $"连续 2 次无回显应自动抑制预测，实际 {ne2Res}");

        var ne3 = proto.EnqueueLocalInput("c");
        Assert(!ne3.LocallyPredicted && ne3.Overlay.GetLine(2) == "Enter key>", "探测抑制后不再回显后续字符");

        var neEnter = proto.EnqueueLocalInput("\r");
        serverVt.Feed("\r\n$ ");
        var recovered = proto.ApplyAuthoritativeFrame(serverVt.ExportSnapshot(), ackInputSeq: neEnter.InputSeq);
        Assert(recovered.State == MoshPredictionState.Active, "提交回车并换行后应恢复自动预测");

        // 3e. Explicit suppression hides pending speculative visuals
        var expPending = proto.EnqueueLocalInput("z");
        Assert(expPending.Overlay.HasPendingPredictions, "显式抑制前应有待确认预测");
        proto.SetEchoSuppressed(true);
        var expOverlay = proto.GetOverlay();
        Assert(proto.State == MoshPredictionState.SuppressedExplicit && !expOverlay.HasPendingPredictions && expOverlay.GetLine(3) == "$",
            "显式抑制后应立即隐藏待确认预测字符");
        proto.SetEchoSuppressed(false);
        Assert(proto.State == MoshPredictionState.Active, "取消显式抑制后应恢复 Active");
    }

    private static void TestRemoteAuthThreeScopesIsolationAndAntiResurrection()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-sr2-auth-" + Guid.NewGuid().ToString("N")[..10]);
        var appData = Path.Combine(tmpRoot, "appdata");
        var anchorDir = Path.Combine(tmpRoot, "anchor");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(anchorDir);

        try
        {
            var t0 = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
            var reg = RemoteAuthScopeRegistry.LoadOrCreate(appData, anchorDir);
            Assert(!reg.RollbackDetectedOnLoad && reg.RevocationEpoch == 1, "首次初始化 epoch 应为 1 且无回滚");

            // 1. Physically isolated Ed25519 issuer keypairs for all three scopes
            var pubRemote = reg.GetScopePublicKey(RemoteAuthScope.RemoteControl);
            var pubSync = reg.GetScopePublicKey(RemoteAuthScope.P2pSync);
            var pubPet = reg.GetScopePublicKey(RemoteAuthScope.PetVisitor);
            Assert(!pubRemote.SequenceEqual(pubSync) && !pubRemote.SequenceEqual(pubPet) && !pubSync.SequenceEqual(pubPet),
                "三作用域必须持有彼此完全独立的 Ed25519 签发公钥");
            Assert(reg.GetScopeIssuerKeyId(RemoteAuthScope.RemoteControl) != reg.GetScopeIssuerKeyId(RemoteAuthScope.PetVisitor),
                "三作用域 IssuerKeyId 必须不同");

            var (ownerSeed, ownerPub) = MobileEd25519.GenerateKeyPair();
            var (_, peerPub) = MobileEd25519.GenerateKeyPair();
            var (friendSeed, friendPub) = MobileEd25519.GenerateKeyPair();

            // 2. Mint-time cross-scope privilege escalation must throw
            AssertThrows<InvalidOperationException>(() =>
                reg.IssueToken(RemoteAuthScope.PetVisitor, friendPub, RemoteCapabilityFlags.RemoteScreenStream, TimeSpan.FromHours(1), nowUtc: t0),
                "pet_visitor 严禁签发 RemoteScreenStream");
            AssertThrows<InvalidOperationException>(() =>
                reg.IssueToken(RemoteAuthScope.PetVisitor, friendPub, RemoteCapabilityFlags.SyncEncryptedCredentials, TimeSpan.FromHours(1), nowUtc: t0),
                "pet_visitor 严禁签发 SyncEncryptedCredentials");
            AssertThrows<InvalidOperationException>(() =>
                reg.IssueToken(RemoteAuthScope.P2pSync, peerPub, RemoteCapabilityFlags.RemoteTerminal, TimeSpan.FromHours(1), nowUtc: t0),
                "p2p_sync 严禁签发 RemoteTerminal");
            AssertThrows<InvalidOperationException>(() =>
                reg.IssueToken(RemoteAuthScope.RemoteControl, ownerPub, RemoteCapabilityFlags.SyncBlocksWrite, TimeSpan.FromHours(1), nowUtc: t0),
                "remote_control 严禁签发 SyncBlocksWrite");

            // 3. Valid token issuance + proof-of-possession signature verification
            var ownerTok = reg.IssueToken(RemoteAuthScope.RemoteControl, ownerPub,
                RemoteCapabilityFlags.RemoteScreenStream | RemoteCapabilityFlags.RemoteTerminal,
                TimeSpan.FromHours(1), "owner-phone", t0);
            var syncTok = reg.IssueToken(RemoteAuthScope.P2pSync, peerPub,
                RemoteCapabilityFlags.SyncBlocksRead | RemoteCapabilityFlags.SyncCrdtMemory,
                TimeSpan.FromHours(1), "home-pc", t0);
            var petTok = reg.IssueToken(RemoteAuthScope.PetVisitor, friendPub,
                RemoteCapabilityFlags.PetVisitorPresenceRead | RemoteCapabilityFlags.PetVisitorEmoteSend,
                TimeSpan.FromHours(1), "friend-pet", t0);
            var petTok2 = reg.IssueToken(RemoteAuthScope.PetVisitor, peerPub,
                RemoteCapabilityFlags.PetVisitorPresenceRead,
                TimeSpan.FromHours(1), "peer-as-guest", t0);

            Assert(reg.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddMinutes(1)).IsValid,
                "owner remote_control 令牌应校验通过");
            Assert(reg.VerifyToken(syncTok, RemoteAuthScope.P2pSync, RemoteCapabilityFlags.SyncCrdtMemory, peerPub, t0.AddMinutes(1)).IsValid,
                "peer p2p_sync 令牌应校验通过");
            Assert(reg.VerifyToken(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, friendPub, t0.AddMinutes(1)).IsValid,
                "friend pet_visitor 令牌应校验通过");

            const string action = "pet:wave:nonce-42";
            var friendSig = MobileEd25519.Sign(friendSeed, Encoding.UTF8.GetBytes(action));
            var ownerSig = MobileEd25519.Sign(ownerSeed, Encoding.UTF8.GetBytes(action));
            Assert(reg.VerifySignedRequest(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, action, friendSig, t0.AddMinutes(1)).IsValid,
                "主体 Ed25519 持有证明签名应通过");
            Assert(reg.VerifySignedRequest(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, action + "!", friendSig, t0.AddMinutes(1)).RejectReason == RemoteTokenRejectReason.InvalidSubjectSignature,
                "篡改载荷应返回 InvalidSubjectSignature");
            Assert(reg.VerifySignedRequest(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, action, ownerSig, t0.AddMinutes(1)).RejectReason == RemoteTokenRejectReason.InvalidSubjectSignature,
                "他人签名应返回 InvalidSubjectSignature");

            // 4. Cross-scope, capability-denied, tampered, subject-mismatch, and expired rejections
            Assert(reg.VerifyToken(petTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteScreenStream, nowUtc: t0.AddMinutes(1)).RejectReason == RemoteTokenRejectReason.ScopeMismatch,
                "pet_visitor 令牌访问 remote_control 应拦截");
            var forgedScope = petTok with
            {
                Scope = RemoteAuthScopeRegistry.ScopeWireRemoteControl,
                IssuerKeyId = reg.GetScopeIssuerKeyId(RemoteAuthScope.RemoteControl),
                Capabilities = (ulong)RemoteCapabilityFlags.RemoteScreenStream
            };
            Assert(reg.VerifyToken(forgedScope, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteScreenStream, nowUtc: t0.AddMinutes(1)).RejectReason == RemoteTokenRejectReason.InvalidSignature,
                "伪造作用域/IssuerKeyId/能力位必须因隔离签名失败被拦截");
            Assert(reg.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteGitOperate, ownerPub, t0.AddMinutes(1)).RejectReason == RemoteTokenRejectReason.CapabilityDenied,
                "未授予的能力位应返回 CapabilityDenied");
            Assert(reg.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, peerPub, t0.AddMinutes(1)).RejectReason == RemoteTokenRejectReason.SubjectPublicKeyMismatch,
                "错误主体公钥应返回 SubjectPublicKeyMismatch");
            Assert(reg.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddHours(2)).RejectReason == RemoteTokenRejectReason.Expired,
                "过期令牌应返回 Expired");

            // Snapshot clean pre-revocation backup JSON (epoch = 1)
            string preRevokeBackup = reg.ExportConfigSnapshotJson();

            // 5. Token revoke, subject revoke (scope-isolated), and scope-wide epoch revoke
            long e2 = reg.RevokeToken(RemoteAuthScope.PetVisitor, $"  {petTok.TokenId}  ", "guest_left", t0.AddMinutes(2));
            Assert(e2 == 2 && reg.VerifyToken(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, nowUtc: t0.AddMinutes(3)).RejectReason == RemoteTokenRejectReason.TokenRevoked,
                "单令牌撤销应立即生效（含去空格规范化）");
            Assert(reg.GetRevokedTokens(RemoteAuthScope.PetVisitor).Count == 1, "撤销表应记录 1 条");

            long e3 = reg.RevokeSubject(RemoteAuthScope.PetVisitor, peerPub, "remove_guest", t0.AddMinutes(3));
            Assert(e3 == 3 && reg.VerifyToken(petTok2, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorPresenceRead, nowUtc: t0.AddMinutes(4)).RejectReason == RemoteTokenRejectReason.SubjectRevoked,
                "主体在 pet_visitor 被撤销后应拒绝");
            Assert(reg.VerifyToken(syncTok, RemoteAuthScope.P2pSync, RemoteCapabilityFlags.SyncCrdtMemory, peerPub, t0.AddMinutes(4)).IsValid,
                "撤销 peer 在 pet_visitor 的权限不得影响其 p2p_sync 作用域");

            long e4 = reg.RevokeAllTokensInScope(RemoteAuthScope.RemoteControl, "panic_reset");
            Assert(e4 == 4 && reg.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddMinutes(5)).RejectReason == RemoteTokenRejectReason.RevocationEpochStale,
                "全作用域撤销后旧令牌应返回 RevocationEpochStale");
            var ownerTokNew = reg.IssueToken(RemoteAuthScope.RemoteControl, ownerPub, RemoteCapabilityFlags.RemoteTerminal, TimeSpan.FromHours(1), "owner-new", t0.AddMinutes(5));
            Assert(reg.VerifyToken(ownerTokNew, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddMinutes(6)).IsValid,
                "撤销世代提升后新签发令牌应有效");
            Assert(reg.VerifyToken(syncTok, RemoteAuthScope.P2pSync, RemoteCapabilityFlags.SyncCrdtMemory, peerPub, t0.AddMinutes(6)).IsValid,
                "remote_control 全撤销不得影响 p2p_sync");

            // 6a. Anti-resurrection via RestoreFromConfigBackup(oldEpoch=1)
            var restoreReport = reg.RestoreFromConfigBackup(preRevokeBackup);
            Assert(restoreReport.RollbackPrevented && restoreReport.BackupEpoch == 1 && restoreReport.EffectiveEpoch >= 4,
                $"恢复旧备份必须触发防复活拦截，实际 {restoreReport}");
            Assert(reg.VerifyToken(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, nowUtc: t0.AddMinutes(7)).RejectReason == RemoteTokenRejectReason.TokenRevoked,
                "恢复旧备份后已撤销令牌绝不得复活");
            Assert(reg.VerifyToken(petTok2, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorPresenceRead, nowUtc: t0.AddMinutes(7)).RejectReason == RemoteTokenRejectReason.SubjectRevoked,
                "恢复旧备份后已撤销主体绝不得复活");
            Assert(reg.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddMinutes(7)).RejectReason == RemoteTokenRejectReason.RevocationEpochStale,
                "恢复旧备份后旧世代 remote_control 令牌绝不得复活");

            // 6b. Anti-resurrection when attacker overwrites primary registry file on disk directly
            File.WriteAllText(reg.RegistryPath, preRevokeBackup, AtomicIo.Utf8NoBom);
            var reloaded = RemoteAuthScopeRegistry.LoadOrCreate(appData, anchorDir);
            Assert(reloaded.RollbackDetectedOnLoad && reloaded.RevocationEpoch >= 4,
                $"磁盘旧文件覆盖重启加载必须检测到回滚，epoch={reloaded.RevocationEpoch}");
            Assert(reloaded.VerifyToken(petTok, RemoteAuthScope.PetVisitor, RemoteCapabilityFlags.PetVisitorEmoteSend, nowUtc: t0.AddMinutes(8)).RejectReason == RemoteTokenRejectReason.TokenRevoked,
                "磁盘回滚重启后已撤销令牌绝不得复活");
            Assert(reloaded.VerifyToken(ownerTok, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddMinutes(8)).RejectReason == RemoteTokenRejectReason.RevocationEpochStale,
                "磁盘回滚重启后旧世代令牌绝不得复活");
            Assert(reloaded.VerifyToken(ownerTokNew, RemoteAuthScope.RemoteControl, RemoteCapabilityFlags.RemoteTerminal, ownerPub, t0.AddMinutes(8)).IsValid,
                "磁盘回滚恢复后新世代合法令牌应仍有效");
        }
        finally
        {
            try { Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }

    private static void TestIrohNodeIdDatagramMigrationAndFallback()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-sr2-iroh-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tmpRoot);
        try
        {
            // 1. NodeId derivation reusing MobileEd25519
            var (seed, pub) = MobileEd25519.GenerateKeyPair();
            string fromPub = IrohNodeIdCodec.FromPublicKey(pub);
            string fromSeed = IrohNodeIdCodec.FromPrivateSeed(seed);
            Assert(fromPub == fromSeed && fromPub.Length == IrohNodeIdCodec.EncodedHexLength && fromPub == fromPub.ToLowerInvariant(),
                $"NodeId 应为 64 位小写十六进制且公钥/种子推导一致：{fromPub}");
            Assert(IrohNodeIdCodec.TryFromBase64PublicKey(MobileEd25519.ToBase64Url(pub), out var fromB64) && fromB64 == fromPub,
                "Base64Url 公钥转 NodeId 应一致");
            Assert(IrohNodeIdCodec.TryParse(fromPub.ToUpperInvariant(), out var parsedPub) && parsedPub.SequenceEqual(pub),
                "NodeId 大小写不敏感解析应还原原始 32 字节公钥");
            Assert(IrohNodeIdCodec.ComputeFingerprint(fromPub) == MobileEd25519.ComputeFingerprint(pub),
                "NodeId 指纹应复用 MobileEd25519.ComputeFingerprint");
            Assert(!IrohNodeIdCodec.IsValid("not-a-valid-node-id") && !IrohNodeIdCodec.IsValid(fromPub[..62]),
                "非法 NodeId 应被拒绝");

            var msg = Encoding.UTF8.GetBytes("iroh-handshake-challenge");
            var sig = MobileEd25519.Sign(seed, msg);
            Assert(IrohNodeIdCodec.VerifySignature(fromPub, msg, sig), "NodeId 验签应通过");
            Assert(!IrohNodeIdCodec.VerifySignature(fromPub, Encoding.UTF8.GetBytes("tampered"), sig), "篡改消息验签应失败");

            var hostIdentity = MobileHostIdentity.LoadOrCreate(Path.Combine(tmpRoot, "host-appdata"));
            Assert(IrohNodeIdCodec.FromHostIdentity(hostIdentity) == IrohNodeIdCodec.FromPublicKey(hostIdentity.GetPublicKeyBytes()),
                "FromHostIdentity 应与宿主 Ed25519 公钥完全一致");

            // 2. QUIC Datagram fragmentation & strict zero-HoL reassembly
            var reasm = new IrohDatagramFrameReassembler();
            var frame1Payload = MakePatternBytes(5000, seedByte: 0x11);
            var frags1 = IrohDatagramFrameFragmenter.Fragment(frameSeq: 1, frame1Payload, isKeyFrame: true, maxDatagramBytes: 512, timestampUs: 1000);
            Assert(frags1.Count == 11 && frags1.All(d => d.Length <= 512), $"分片数/MTU 异常：count={frags1.Count}");

            // Deliver out of order + duplicate
            var rLast = reasm.Ingest(frags1[^1]);
            Assert(rLast.Status == IrohDatagramIngestStatus.Buffered, "乱序末片应先缓冲");
            var rDup = reasm.Ingest(frags1[^1]);
            Assert(rDup.Status == IrohDatagramIngestStatus.Duplicate, "重复分片应标记 Duplicate");
            IrohDatagramIngestResult? completed1 = null;
            for (int i = 0; i < frags1.Count - 1; i++)
            {
                var res = reasm.Ingest(frags1[i]);
                if (res.Status == IrohDatagramIngestStatus.Completed) completed1 = res;
            }
            Assert(completed1 is not null && completed1.Frame is not null && completed1.Frame.Payload.SequenceEqual(frame1Payload) && completed1.Frame.IsKeyFrame,
                "乱序分片重组后载荷应完全一致");

            // Frame 10 incomplete -> Frame 11 (newer delta) arrives -> immediately drops Frame 10
            var frags10 = IrohDatagramFrameFragmenter.Fragment(10, MakePatternBytes(2000, 0x22), isKeyFrame: false, maxDatagramBytes: 512);
            var frags11 = IrohDatagramFrameFragmenter.Fragment(11, MakePatternBytes(2000, 0x33), isKeyFrame: false, maxDatagramBytes: 512);
            var frame12Payload = MakePatternBytes(320, 0x44); // single-datagram keyframe
            var frags12 = IrohDatagramFrameFragmenter.Fragment(12, frame12Payload, isKeyFrame: true, maxDatagramBytes: 512);
            Assert(frags12.Count == 1, "小关键帧应为单分片");

            Assert(reasm.Ingest(frags10[0]).Status == IrohDatagramIngestStatus.Buffered, "帧 10 分片 0 应缓冲");
            // Inject malformed datagram -> must NOT evict active frame 10
            Assert(reasm.Ingest(new byte[] { 1, 2, 3, 4 }).Status == IrohDatagramIngestStatus.Malformed, "畸形包应返回 Malformed");
            Assert(reasm.GetStats().ActiveFrameSeq == 10, "畸形包不得驱逐正在重组的有效帧 10");

            var jump11 = reasm.Ingest(frags11[0]);
            Assert(jump11.Status == IrohDatagramIngestStatus.Buffered && jump11.DroppedIncompleteFrameSeq == 10,
                $"更新帧 11 到达必须立即丢弃不完整旧帧 10，实际 {jump11}");
            Assert(reasm.Ingest(frags10[1]).Status == IrohDatagramIngestStatus.DroppedStaleFrame,
                "帧 10 迟到分片必须直接丢弃");

            // Keyframe 12 arrives (single datagram) -> immediately drops incomplete frame 11 and emits frame 12
            var jump12 = reasm.Ingest(frags12[0]);
            Assert(jump12.Status == IrohDatagramIngestStatus.Completed
                && jump12.DroppedIncompleteFrameSeq == 11
                && jump12.Frame is { FrameSeq: 12, IsKeyFrame: true }
                && jump12.Frame.Payload.SequenceEqual(frame12Payload),
                $"新关键帧 12 必须立即丢弃旧帧 11 并直跳完成，实际 {jump12}");
            Assert(reasm.Ingest(frags11[1]).Status == IrohDatagramIngestStatus.DroppedStaleFrame,
                "帧 11 迟到分片必须直接丢弃");

            // Deterministic expiry eviction
            var baseTime = new DateTimeOffset(2026, 12, 18, 12, 30, 0, TimeSpan.Zero);
            var frags13 = IrohDatagramFrameFragmenter.Fragment(13, MakePatternBytes(1500, 0x55), isKeyFrame: false, maxDatagramBytes: 512);
            reasm.Ingest(frags13[0], baseTime);
            Assert(!reasm.EvictExpired(TimeSpan.FromMilliseconds(200), baseTime.AddMilliseconds(100)), "未超时不得驱逐");
            Assert(reasm.EvictExpired(TimeSpan.FromMilliseconds(200), baseTime.AddMilliseconds(250)), "超时不完整帧应被驱逐");

            var stats = reasm.GetStats();
            Assert(stats.DeliveredFrames == 2 && stats.KeyFramesDelivered == 2 && stats.DroppedIncompleteFrames == 3 && stats.DroppedStaleDatagrams == 2 && stats.DuplicateDatagrams == 1 && stats.MalformedDatagrams == 1 && stats.ExpiredIncompleteFrames == 1,
                $"Datagram 统计不匹配：{stats}");

            // 3. Wi-Fi <-> 5G connection migration state machine (logical session stays alive)
            var (_, remotePub) = MobileEd25519.GenerateKeyPair();
            string remoteNodeId = IrohNodeIdCodec.FromPublicKey(remotePub);
            var fsm = new IrohConnectionMigrationStateMachine(fromPub);
            var wifiDirect = new IrohNetworkPath("p-wifi-1", IrohPathKind.DirectUdp, IrohNetworkInterfaceKind.Wifi, "198.51.100.10:51820", 12);
            var cell5gCandidate = new IrohNetworkPath("p-5g-udp-1", IrohPathKind.DirectUdp, IrohNetworkInterfaceKind.Cellular5G, "203.0.113.20:44001", 35, IsValidated: false);
            var cell5gDerp = new IrohNetworkPath("p-5g-derp-1", IrohPathKind.DerpRelay, IrohNetworkInterfaceKind.Cellular5G, "https://derp-tokyo.example.invalid", 68, IsValidated: true, DerpRegion: "ap-northeast");
            var cell5gDirect = new IrohNetworkPath("p-5g-udp-2", IrohPathKind.DirectUdp, IrohNetworkInterfaceKind.Cellular5G, "203.0.113.20:44002", 29);
            var wifiReturn = new IrohNetworkPath("p-wifi-2", IrohPathKind.DirectUdp, IrohNetworkInterfaceKind.Wifi, "198.51.100.10:51821", 10, IsValidated: false);

            var s1 = fsm.Connect(remoteNodeId, wifiDirect, baseTime);
            string sessionId = s1.SessionId;
            Assert(!string.IsNullOrEmpty(sessionId) && s1.IsLogicalSessionAlive && s1.State == IrohMigrationState.ConnectedDirect && s1.TransportMode == TransportFallbackMode.IrohQuicDirect,
                $"初始 Wi-Fi 直连状态异常：{s1}");

            var s2 = fsm.BeginPathMigration(cell5gCandidate, nowUtc: baseTime.AddSeconds(1));
            Assert(s2.SessionId == sessionId && s2.IsLogicalSessionAlive && s2.State == IrohMigrationState.Migrating && s2.CandidatePath?.PathId == "p-5g-udp-1",
                $"开始 Wi-Fi->5G 迁移时逻辑会话必须保持不断连：{s2}");

            var s3 = fsm.FailMigrationAndFallbackToDerp(cell5gDerp, nowUtc: baseTime.AddSeconds(2));
            Assert(s3.SessionId == sessionId && s3.IsLogicalSessionAlive && s3.State == IrohMigrationState.ConnectedDerpRelay && s3.TransportMode == TransportFallbackMode.IrohDerpRelay && s3.DerpFallbackCount == 1 && s3.DroppedSessionCount == 0,
                $"5G 对称 NAT 降级 DERP 必须保持逻辑会话不断连：{s3}");

            var s4 = fsm.UpgradeToDirectPath(cell5gDirect, nowUtc: baseTime.AddSeconds(5));
            Assert(s4.SessionId == sessionId && s4.IsLogicalSessionAlive && s4.State == IrohMigrationState.ConnectedDirect && s4.TransportMode == TransportFallbackMode.IrohQuicDirect && s4.DirectUpgradeCount == 1 && s4.DroppedSessionCount == 0,
                $"5G 打洞成功升级 Direct UDP 必须保持逻辑会话不断连：{s4}");

            fsm.BeginPathMigration(wifiReturn, nowUtc: baseTime.AddSeconds(10));
            var s5 = fsm.CompletePathMigration("p-wifi-2", measuredRttMs: 9, nowUtc: baseTime.AddSeconds(11));
            Assert(s5.SessionId == sessionId && s5.IsLogicalSessionAlive && s5.ActivePath?.RttMs == 9 && s5.MigrationCount == 3 && s5.DroppedSessionCount == 0,
                $"5G->Wi-Fi 迁移完成应保留会话且累计 3 次迁移：{s5}");
            Assert(fsm.GetHistory().Skip(1).All(e => e.LogicalSessionPreserved), "所有迁移事件必须保持 LogicalSessionPreserved=true");

            var sFb = fsm.EnterWebSocketFallback("udp_blocked", baseTime.AddSeconds(12));
            Assert(sFb.State == IrohMigrationState.FallbackWebSocket && sFb.TransportMode == TransportFallbackMode.WebSocketFallback,
                "应支持切入 WebSocketFallback");

            // Connect & explicit disconnect increments DroppedSessionCount
            fsm.Connect(remoteNodeId, wifiDirect, baseTime.AddSeconds(20));
            var sDisc = fsm.Disconnect("user_closed", baseTime.AddSeconds(25));
            Assert(!sDisc.IsLogicalSessionAlive && sDisc.State == IrohMigrationState.Disconnected && sDisc.DroppedSessionCount == 1,
                $"显式断开应标记 Disconnected 且 DroppedSessionCount=1：{sDisc}");

            // 4. Static security contract & graceful WebSocketFallback when sidecar binary is missing
            string contractSrc = File.ReadAllText(P0FoundationTests.LocateRepoFile("src", "FtcSwitcher", "Remote", "IrohSidecarContract.cs"));
            Assert(contractSrc.Contains("StartupElevationService.TryStartDeElevated(", StringComparison.Ordinal),
                "IrohSidecarContract 必须经 StartupElevationService.TryStartDeElevated 降权启动");
            Assert(contractSrc.Contains("HiddenChildProcessJob", StringComparison.Ordinal),
                "IrohSidecarContract 必须绑定 HiddenChildProcessJob (KillOnJobClose)");
            Assert(!contractSrc.Contains("Process.Start(", StringComparison.Ordinal),
                "IrohSidecarContract 严禁绕过降权直接调用 Process.Start");
            Assert(!contractSrc.Contains("d3d11.dll", StringComparison.OrdinalIgnoreCase)
                && !contractSrc.Contains("dxgi.dll", StringComparison.OrdinalIgnoreCase)
                && !contractSrc.Contains("mfplat.dll", StringComparison.OrdinalIgnoreCase),
                "IrohSidecarContract 不得引入图形/媒体原生 DLL");

            var missingPath = Path.Combine(tmpRoot, "does-not-exist", IrohSidecarBridge.DefaultBinaryName);
            using (var bridge = new IrohSidecarBridge(hostIdentity, new IrohSidecarOptions(BinaryPathOverride: missingPath)))
            {
                var startRes = bridge.StartOrFallback();
                Assert(!startRes.Started && startRes.IsFallback && startRes.Mode == TransportFallbackMode.WebSocketFallback && startRes.ProcessId is null,
                    $"缺失侧车二进制必须无感回退 WebSocketFallback，实际 {startRes}");
                Assert(bridge.CurrentMode == TransportFallbackMode.WebSocketFallback && bridge.State == IrohSidecarState.FallbackWebSocket,
                    "桥接状态应为 FallbackWebSocket");
                Assert(bridge.Migration.GetSnapshot().TransportMode == TransportFallbackMode.WebSocketFallback,
                    "状态机应同步记录 WebSocketFallback");
            }

            using (var bridgeNoSearch = new IrohSidecarBridge(fromPub, new IrohSidecarOptions(SearchDefaultLocations: false)))
            {
                var startRes = bridgeNoSearch.StartOrFallback();
                Assert(!startRes.Started && startRes.IsFallback && startRes.Mode == TransportFallbackMode.WebSocketFallback,
                    "禁用默认扫描且无显式路径时应回退 WebSocketFallback");
            }

            // Invalid 0-byte executable -> TryStartDeElevated fails gracefully -> WebSocketFallback, zero throw
            var invalidExe = Path.Combine(tmpRoot, IrohSidecarBridge.DefaultBinaryName);
            File.WriteAllBytes(invalidExe, Array.Empty<byte>());
            using (var bridgeInvalid = new IrohSidecarBridge(fromPub, new IrohSidecarOptions(BinaryPathOverride: invalidExe, StartupTimeoutMs: 500)))
            {
                var startRes = bridgeInvalid.StartOrFallback();
                Assert(!startRes.Started && startRes.IsFallback && startRes.Mode == TransportFallbackMode.WebSocketFallback && startRes.ProcessId is null,
                    $"损坏侧车启动失败应无感回退 WebSocketFallback，实际 {startRes}");
            }

            // Launch plan & ProcessStartInfo verification
            var plan = IrohSidecarBridge.BuildLaunchPlan(invalidExe, fromPub, "FtcSwitcher.IrohSidecar.Test",
                new IrohSidecarOptions(Alpn: "ftc-switcher/remote/1", DerpRelayUrls: new[] { "https://derp.example.invalid" }, MaxDatagramBytes: 1200));
            var psi = IrohSidecarBridge.BuildLaunchProcessStartInfo(plan);
            Assert(!psi.UseShellExecute && psi.CreateNoWindow && psi.WindowStyle == ProcessWindowStyle.Hidden,
                "侧车 ProcessStartInfo 必须无窗口静默启动");
            Assert(psi.ArgumentList.Contains("--pipe") && psi.ArgumentList.Contains("--node-id") && psi.ArgumentList.Contains(fromPub)
                && psi.ArgumentList.Contains("--parent-pid") && psi.ArgumentList.Contains("--derp-url"),
                "侧车启动参数缺失必要契约项");

            // IPC envelope round-trip
            var env = new IrohSidecarIpcEnvelope("path_migrated", sessionId, remoteNodeId, "p-5g-udp-2", "{\"rttMs\":29}", 1700000000000);
            var envBack = IrohSidecarIpcEnvelope.FromJsonLine(env.ToJsonLine());
            Assert(envBack is not null && envBack == env, "IPC 信封 JSONL 往返不一致");
        }
        finally
        {
            try { Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }

    private static byte[] MakePatternBytes(int length, byte seedByte)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)((seedByte + i * 31) & 0xFF);
        return data;
    }

    private static void Assert(bool cond, string msg) => P0FoundationTests.Assert(cond, msg);

    private static void AssertThrows<TException>(Action action, string msg) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"预期抛出 {typeof(TException).Name}：{msg}");
    }
}
