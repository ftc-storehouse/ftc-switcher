using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.Tests;

internal static class CloudSyncSr0Tests
{
    private static readonly Argon2Params FastTestArgon2 = new(1024, 2, 2);

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("CLOUD_SYNC_SR0_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"CLOUD_SYNC_SR0_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        RunCase("RFC 9106 Argon2d / Argon2i / Argon2id & RFC 7693 BLAKE2b 官方测试向量", TestRfc9106Argon2idOfficialVectors);
        RunCase("2SKD 双密钥策略（<12位拦截、Secret Key 绑定与校验）", TestTwoSkdPassphrasePolicyAndSecretKeyBinding);
        RunCase("强制凭据加密：明文模式拒绝上传账号/OAuth 令牌/MCP 密钥", TestMandatoryCredentialEncryptionBlocksPlaintext);
        RunCase("DEK 信封加密（改主密码 0 重传云文件）+ 文件名/目录密文封装", TestEnvelopeDekRotationAndEncryptedPaths);
        RunCase("旧版 PBKDF2-SHA256 只读解密 + 迁移前本地只读备份与平滑升级 v2", TestLegacyPbkdf2ReadOnlyAndMigrationBackup);
        RunCase("本地 HttpListener Mock WebDAV & S3 (SigV4 验签) + If-Match 412 冲突快照回放", TestMockWebDavAndS3SigV4AndIfMatch412);
    }

    private static void RunCase(string name, Action body)
    {
        body();
        Console.WriteLine($"  [PASS] {name}");
    }

    // ==================== 1. RFC 9106 Official Test Vectors ====================

    internal static void TestRfc9106Argon2idOfficialVectors()
    {
        // RFC 7693 BLAKE2b-512("abc")
        Span<byte> b2Out = stackalloc byte[64];
        Argon2idKdf.Blake2bHash(Encoding.ASCII.GetBytes("abc"), b2Out);
        AssertEq(
            "ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d17d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923",
            Convert.ToHexString(b2Out).ToLowerInvariant());

        // RFC 9106 Section 5 (Appendix A) test vector inputs:
        // t=3, m=32 KiB, p=4, T=32, v=0x13
        var password = new byte[32];
        Array.Fill(password, (byte)0x01);
        var salt = new byte[16];
        Array.Fill(salt, (byte)0x02);
        var secret = new byte[8];
        Array.Fill(secret, (byte)0x03);
        var assocData = new byte[12];
        Array.Fill(assocData, (byte)0x04);

        var tagArgon2d = Argon2idKdf.Hash(Argon2Variant.Argon2d, password, salt, 32, 32, 3, 4, secret, assocData);
        AssertEq("512b391b6f1162975371d30919734294f868e3be3984f3c1a13a4db9fabe4acb", Convert.ToHexString(tagArgon2d).ToLowerInvariant());

        var tagArgon2i = Argon2idKdf.Hash(Argon2Variant.Argon2i, password, salt, 32, 32, 3, 4, secret, assocData);
        AssertEq("c814d9d1dc7f37aa13f0d77f2494bda1c8de6b016dd388d29952a4c4672b6ce8", Convert.ToHexString(tagArgon2i).ToLowerInvariant());

        var tagArgon2id = Argon2idKdf.DeriveKey(password, salt, 32, 32, 3, 4, secret, assocData);
        AssertEq("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659", Convert.ToHexString(tagArgon2id).ToLowerInvariant());

        // Changing 1 bit in secret K must produce a completely different key
        var altSecret = (byte[])secret.Clone();
        altSecret[0] ^= 0x01;
        var altTag = Argon2idKdf.DeriveKey(password, salt, 32, 32, 3, 4, altSecret, assocData);
        Assert(!tagArgon2id.SequenceEqual(altTag), "Secret Key 变更 1 bit 必须产生不同派生密钥");
    }

    // ==================== 2. 2SKD Policy & Secret Key Binding ====================

    internal static void TestTwoSkdPassphrasePolicyAndSecretKeyBinding()
    {
        using var dir = new TempDir();
        var appA = Path.Combine(dir.Root, "appA");
        var appB = Path.Combine(dir.Root, "appB");
        var cloud = new CountingInMemoryCloudStorage();

        // < 12-character passphrases MUST be rejected
        Assert(!CloudSyncCrypto.ValidateNewPassphrase("123456", out _), "6 位短口令必须拦截");
        Assert(!CloudSyncCrypto.ValidateNewPassphrase("Eleven11111", out _), "11 位短口令必须拦截");
        Assert(CloudSyncCrypto.ValidateNewPassphrase("TwelveChar#1", out _), "12 位口令应允许");

        var shortLegacyApi = CloudSyncEngine.EnablePassphraseAsync("123456", default, appA, cloud).GetAwaiter().GetResult();
        Assert(!shortLegacyApi.Ok, "EnablePassphraseAsync 必须拦截 <12 位口令");

        var shortV2 = CloudSyncEngine.EnablePassphraseV2Async("Short11Char", requireSecretKey: true, argon2Params: FastTestArgon2, appDataOverride: appA, storageOverride: cloud).GetAwaiter().GetResult();
        Assert(!shortV2.Ok, "EnablePassphraseV2Async 必须拦截 <12 位口令");

        // Enable 2SKD with auto-generated 128-bit Secret Key
        var setup = CloudSyncEngine.EnablePassphraseV2Async(
            "ValidMasterPass#2026",
            requireSecretKey: true,
            secretKey: null,
            encryptRemotePaths: true,
            argon2Params: FastTestArgon2,
            appDataOverride: appA,
            storageOverride: cloud).GetAwaiter().GetResult();

        Assert(setup.Ok, setup.Message);
        AssertEq(CloudSyncCrypto.FormatVersionV2, setup.FormatVersion);
        Assert(!string.IsNullOrWhiteSpace(setup.SecretKey) && setup.SecretKey.StartsWith("FTC2-", StringComparison.Ordinal), "应生成标准 FTC2- 格式 128-bit Secret Key");
        Assert(CloudSyncCrypto.TryParseSecretKey(setup.SecretKey, out var skBytes) && skBytes.Length == 16, "Secret Key 必须为 128-bit (16 字节)");
        AssertEq(setup.SecretKey, CloudSyncCrypto.FormatSecretKey(skBytes));

        // Machine B: right passphrase WITHOUT Secret Key MUST fail
        var noSk = CloudSyncEngine.UnlockPassphraseAsync("ValidMasterPass#2026", secretKey: null, default, appB, cloud).GetAwaiter().GetResult();
        Assert(!noSk.Ok && noSk.Message.Contains("Secret Key", StringComparison.Ordinal), $"缺少 Secret Key 必须拒绝解锁：{noSk.Message}");

        // Machine B: right passphrase + WRONG Secret Key MUST fail
        var wrongSk = CloudSyncEngine.UnlockPassphraseAsync("ValidMasterPass#2026", CloudSyncCrypto.GenerateSecretKey(), default, appB, cloud).GetAwaiter().GetResult();
        Assert(!wrongSk.Ok, "错误 Secret Key 必须拒绝解锁");

        // Machine B: wrong passphrase + right Secret Key MUST fail
        var wrongPw = CloudSyncEngine.UnlockPassphraseAsync("WrongMasterPass#2026", setup.SecretKey, default, appB, cloud).GetAwaiter().GetResult();
        Assert(!wrongPw.Ok, "错误主密码必须拒绝解锁");

        // Machine B: right passphrase + right Secret Key (case/whitespace-tolerant) MUST succeed
        var okUnlock = CloudSyncEngine.UnlockPassphraseAsync("ValidMasterPass#2026", setup.SecretKey!.ToLowerInvariant().Replace("-", " "), default, appB, cloud).GetAwaiter().GetResult();
        Assert(okUnlock.Ok, okUnlock.Message);
    }

    // ==================== 3. Mandatory Credential Encryption ====================

    internal static void TestMandatoryCredentialEncryptionBlocksPlaintext()
    {
        using var dir = new TempDir();
        var home = Path.Combine(dir.Root, "home");
        var appData = Path.Combine(dir.Root, "appdata");
        var cloud = new CountingInMemoryCloudStorage();

        SeedSensitiveAndNonSensitiveAssets(home, appData, out var codexKey, out var agKey, out var agRefreshToken, out var mcpSecret);

        // Plaintext mode: EncryptMcpSecrets = false, SyncAccounts + SyncAntigravityAccounts + SyncMcp + SyncSkills = true
        var cfg = CloudSyncConfig.Load(appData);
        cfg.EncryptMcpSecrets = false;
        cfg.SyncSkills = true;
        cfg.SyncMcp = true;
        cfg.SyncAccounts = true;
        cfg.SyncAntigravityAccounts = true;
        cfg.SyncPersonalMemory = true;
        cfg.TrySave(appData);

        var res = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test-plain", null, default, appData, home, cloud).GetAwaiter().GetResult();
        Assert(res.BlockedSensitiveCount >= 4, $"明文模式必须拦截 MCP + Codex 账号/元数据 + 反重力 OAuth 令牌，实际拦截 {res.BlockedSensitiveCount}");
        Assert(res.BlockedSensitivePaths.Any(p => p.StartsWith("mcp/", StringComparison.OrdinalIgnoreCase)), "必须拦截 MCP 密钥");
        Assert(res.BlockedSensitivePaths.Any(p => p.Equals($"accounts/codex/{codexKey}.json", StringComparison.OrdinalIgnoreCase)), "必须拦截 Codex 账号");
        Assert(res.BlockedSensitivePaths.Any(p => p.Equals($"accounts/antigravity/{agKey}.json", StringComparison.OrdinalIgnoreCase)), "必须拦截反重力 OAuth 刷新令牌");

        // Non-sensitive skill & personal memory are still allowed to sync
        Assert(cloud.Files.ContainsKey("skills/antigravity/demo-skill.zip"), "非敏感 Skill 仍应可正常同步");
        Assert(!cloud.Files.Keys.Any(k => k.StartsWith("mcp/", StringComparison.OrdinalIgnoreCase)), "云端绝不能出现明文 MCP 文件");
        Assert(!cloud.Files.Keys.Any(k => k.StartsWith("accounts/", StringComparison.OrdinalIgnoreCase)), "云端绝不能出现明文账号/OAuth 文件");

        // Verify zero secret leakage anywhere in cloud blobs or change logs
        foreach (var kv in cloud.Files)
        {
            var txt = Encoding.UTF8.GetString(kv.Value);
            Assert(!txt.Contains(mcpSecret, StringComparison.Ordinal), $"云端文件 {kv.Key} 不得泄露 MCP 密钥明文");
            Assert(!txt.Contains(agRefreshToken, StringComparison.Ordinal), $"云端文件 {kv.Key} 不得泄露 OAuth 刷新令牌明文");
        }
        foreach (var ch in res.Changes)
        {
            Assert(!ch.Detail.Contains(mcpSecret, StringComparison.Ordinal), "同步日志不得泄露 MCP 密钥");
            Assert(!ch.Detail.Contains(agRefreshToken, StringComparison.Ordinal), "同步日志不得泄露 OAuth 令牌");
        }

        // Sensitive-only Push in plaintext mode MUST fail cleanly without uploading anything
        var cloud2 = new CountingInMemoryCloudStorage();
        cfg.SyncPersonalMemory = false;
        cfg.SyncSkills = false;
        cfg.TrySave(appData);
        var blockedOnly = CloudSyncEngine.SyncAsync(CloudSyncDirection.Push, "test-plain-only", null, default, appData, home, cloud2).GetAwaiter().GetResult();
        Assert(!blockedOnly.Success && blockedOnly.BlockedSensitiveCount >= 4, "仅含敏感凭据的明文推送必须拒绝并失败");
        AssertEq(0, cloud2.Files.Count);
    }

    // ==================== 4. Envelope DEK Rotation (0 Re-upload) & Encrypted Paths ====================

    internal static void TestEnvelopeDekRotationAndEncryptedPaths()
    {
        using var dir = new TempDir();
        var homeA = Path.Combine(dir.Root, "homeA");
        var appA = Path.Combine(dir.Root, "appA");
        var homeB = Path.Combine(dir.Root, "homeB");
        var appB = Path.Combine(dir.Root, "appB");
        var cloud = new CountingInMemoryCloudStorage();

        SeedSensitiveAndNonSensitiveAssets(homeA, appA, out _, out _, out var agRefreshToken, out var mcpSecret);

        var setup = CloudSyncEngine.EnablePassphraseV2Async(
            "InitialMasterKey#2026",
            requireSecretKey: true,
            secretKey: null,
            encryptRemotePaths: true,
            argon2Params: FastTestArgon2,
            appDataOverride: appA,
            storageOverride: cloud).GetAwaiter().GetResult();
        Assert(setup.Ok && !string.IsNullOrWhiteSpace(setup.SecretKey), setup.Message);

        var cfgA = CloudSyncConfig.Load(appA);
        cfgA.SyncAccounts = true;
        cfgA.SyncAntigravityAccounts = true;
        cfgA.TrySave(appA);

        var pushA = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test-v2", null, default, appA, homeA, cloud).GetAwaiter().GetResult();
        Assert(pushA.Success, pushA.Message);
        AssertEq(0, pushA.BlockedSensitiveCount);

        // Verify opaque remote paths & ciphertext encapsulation in both object keys and manifest.json
        var dataKeys = cloud.Files.Keys
            .Where(k => !k.Equals(CloudSyncEngine.ManifestRelPath, StringComparison.OrdinalIgnoreCase)
                     && !k.Equals(CloudSyncEngine.PassphraseCheckRelPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert(dataKeys.Count >= 6, $"应上传记忆+Skill+MCP+账号对象，实际 {dataKeys.Count}");
        foreach (var k in dataKeys)
        {
            Assert(k.StartsWith("objects/", StringComparison.Ordinal) && k.EndsWith(".enc", StringComparison.Ordinal),
                $"启用密文路径后云端对象路径必须为不透明密文格式，实际：{k}");
        }

        var rawManifestText = Encoding.UTF8.GetString(cloud.Files[CloudSyncEngine.ManifestRelPath]);
        Assert(!rawManifestText.Contains("mcp/antigravity", StringComparison.OrdinalIgnoreCase), "云端 manifest.json 不得泄露 MCP 明文路径");
        Assert(!rawManifestText.Contains("accounts/codex", StringComparison.OrdinalIgnoreCase), "云端 manifest.json 不得泄露 Codex 账号明文路径");
        Assert(!rawManifestText.Contains("accounts/antigravity", StringComparison.OrdinalIgnoreCase), "云端 manifest.json 不得泄露反重力账号明文路径");
        Assert(!rawManifestText.Contains("demo-skill", StringComparison.OrdinalIgnoreCase), "云端 manifest.json 不得泄露 Skill 明文名称");
        Assert(!rawManifestText.Contains("about-me.json", StringComparison.OrdinalIgnoreCase), "云端 manifest.json 不得泄露记忆文件名");

        var parsedManifest = JsonSerializer.Deserialize<CloudSyncManifest>(rawManifestText, JsonRead.Indented)!;
        Assert(parsedManifest.RemotePathsEncrypted, "manifest 应标记 RemotePathsEncrypted=true");
        AssertEq(CloudSyncCrypto.FormatVersionV2, parsedManifest.EncryptionVersion);
        Assert(parsedManifest.SecretKeyRequired, "manifest 应标记 SecretKeyRequired=true");
        var wrappedDekCts = parsedManifest.Files.Where(f => f.Encrypted).Select(f => f.WrappedDek?.Ct).ToList();
        Assert(wrappedDekCts.Count >= 4 && wrappedDekCts.All(c => !string.IsNullOrWhiteSpace(c)), "每个敏感对象必须拥有独立 WrappedDek");
        AssertEq(wrappedDekCts.Count, wrappedDekCts.Distinct(StringComparer.Ordinal).Count());

        // Snapshot data object upload counts & exact byte content BEFORE rotating master passphrase
        var dataUploadsBefore = dataKeys.ToDictionary(k => k, k => cloud.GetUploadCount(k), StringComparer.OrdinalIgnoreCase);
        var dataHashesBefore = dataKeys.ToDictionary(k => k, k => CloudSyncCrypto.ComputeSha256Hex(cloud.Files[k]), StringComparer.OrdinalIgnoreCase);

        // Short new password must be rejected
        var shortRot = CloudSyncEngine.RotateMasterPassphraseAsync(
            "InitialMasterKey#2026", "short11char", setup.SecretKey, argon2Params: FastTestArgon2, appDataOverride: appA, storageOverride: cloud).GetAwaiter().GetResult();
        Assert(!shortRot.Ok, "轮换主密码必须拦截 <12 位新口令");

        // Rotate master passphrase -> MUST rewrap DEKs & paths ONLY with ZERO cloud data file re-uploads!
        var rot = CloudSyncEngine.RotateMasterPassphraseAsync(
            "InitialMasterKey#2026",
            "RotatedMasterKey#2027",
            setup.SecretKey,
            argon2Params: FastTestArgon2,
            appDataOverride: appA,
            storageOverride: cloud).GetAwaiter().GetResult();
        Assert(rot.Ok, rot.Message);
        Assert(rot.RewrappedDekCount >= 4, $"应重包至少 4 个对象 DEK，实际 {rot.RewrappedDekCount}");
        Assert(rot.ReencryptedPathCount >= 6, $"应重加密所有密文路径，实际 {rot.ReencryptedPathCount}");

        foreach (var k in dataKeys)
        {
            AssertEq(dataUploadsBefore[k], cloud.GetUploadCount(k));
            AssertEq(dataHashesBefore[k], CloudSyncCrypto.ComputeSha256Hex(cloud.Files[k]));
        }

        // Prepare fresh Machine B
        Directory.CreateDirectory(Path.Combine(homeB, ".gemini", "config"));
        Directory.CreateDirectory(Path.Combine(homeB, ".codex"));
        var cfgB = CloudSyncConfig.Load(appB);
        cfgB.SyncAccounts = true;
        cfgB.SyncAntigravityAccounts = true;
        cfgB.TrySave(appB);

        // Old passphrase MUST fail unlock on Machine B
        var oldUnlock = CloudSyncEngine.UnlockPassphraseAsync("InitialMasterKey#2026", setup.SecretKey, default, appB, cloud).GetAwaiter().GetResult();
        Assert(!oldUnlock.Ok, "轮换后旧主密码必须失效");

        // New passphrase + Secret Key unlocks cleanly and decrypts ALL untouched data blobs!
        var newUnlock = CloudSyncEngine.UnlockPassphraseAsync("RotatedMasterKey#2027", setup.SecretKey, default, appB, cloud).GetAwaiter().GetResult();
        Assert(newUnlock.Ok, newUnlock.Message);

        var pullB = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test-pull-rotated", null, default, appB, homeB, cloud).GetAwaiter().GetResult();
        Assert(pullB.Success, pullB.Message);

        var restoredMcp = File.ReadAllText(Path.Combine(homeB, ".gemini", "config", "mcp_config.json"));
        Assert(restoredMcp.Contains(mcpSecret, StringComparison.Ordinal), "轮换主密码后新设备应使用重包 DEK 解密完整 MCP 密钥");
        Assert(File.Exists(Path.Combine(homeB, ".gemini", "config", "skills", "demo-skill", "SKILL.md")), "新设备应从密文路径还原 Skill");
        AssertEq(1, CodexAuthVault.ListSavedAccounts(null, appB).Count);
        var restoredAg = AntigravityVault.LoadAllRecords(appB, includePendingOAuth: false);
        AssertEq(1, restoredAg.Count);
        AssertEq(agRefreshToken, restoredAg[0].RefreshToken);
    }

    // ==================== 5. Legacy PBKDF2-SHA256 Read-Only & Pre-Migration Backup ====================

    internal static void TestLegacyPbkdf2ReadOnlyAndMigrationBackup()
    {
        using var dir = new TempDir();
        var homeB = Path.Combine(dir.Root, "homeB");
        var appB = Path.Combine(dir.Root, "appB");
        var homeC = Path.Combine(dir.Root, "homeC");
        var appC = Path.Combine(dir.Root, "appC");
        Directory.CreateDirectory(Path.Combine(homeB, ".gemini", "config"));
        Directory.CreateDirectory(Path.Combine(homeC, ".gemini", "config"));

        // Construct an authentic legacy v1 PBKDF2-SHA256 cloud vault (short 8-char legacy password)
        var cloud = new CountingInMemoryCloudStorage();
        const string legacyPass = "OldPass1";
        var legacySalt = CloudSyncCrypto.GenerateSalt();
        var legacyKey = CloudSyncCrypto.DeriveKey(legacyPass, legacySalt, iterations: 10_000);

        // Create v1 verifier (with custom Iter=10_000 via raw envelope serialization matching v1 format)
        var v1Verifier = BuildLegacyVerifierWithIter(legacyKey, legacySalt, 10_000);
        cloud.UploadByRelPathAsync(CloudSyncEngine.PassphraseCheckRelPath, v1Verifier, "application/json").GetAwaiter().GetResult();

        var mcpPlain = Encoding.UTF8.GetBytes("{\"mcpServers\":{\"legacySrv\":{\"command\":\"node\",\"env\":{\"API_KEY\":\"legacy-mcp-key-777\"}}}}");
        var mcpEnc = CloudSyncCrypto.EncryptEnvelope(mcpPlain, legacyKey, "mcp/antigravity.mcp.json", legacySalt);
        cloud.UploadByRelPathAsync("mcp/antigravity.mcp.json", mcpEnc, "application/json").GetAwaiter().GetResult();

        var agPlainJson = JsonSerializer.Serialize(new
        {
            AccountKey = "ag-legacy-01",
            Email = "legacy@example.com",
            DisplayName = "Legacy AG",
            RefreshToken = "1//0e_legacy_refresh_token_888",
            AccessToken = "ya29.legacy",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "PRO",
            AddedAtUtc = DateTime.UtcNow
        });
        var agPlainBytes = Encoding.UTF8.GetBytes(agPlainJson);
        var agEnc = CloudSyncCrypto.EncryptEnvelope(agPlainBytes, legacyKey, "accounts/antigravity/ag-legacy-01.json", legacySalt);
        cloud.UploadByRelPathAsync("accounts/antigravity/ag-legacy-01.json", agEnc, "application/json").GetAwaiter().GetResult();

        var legacyManifest = new CloudSyncManifest
        {
            SchemaVersion = 1,
            UpdatedUtc = DateTime.UtcNow,
            LastDeviceId = "LEGACY-PC",
            PassphraseEnabled = true,
            PassphraseSaltBase64 = Convert.ToBase64String(legacySalt),
            EncryptionVersion = 1,
            KdfAlgorithm = CloudSyncCrypto.KdfPbkdf2,
            Files =
            [
                new CloudSyncFileEntry
                {
                    RelPath = "mcp/antigravity.mcp.json",
                    Category = "mcp",
                    Sha256 = CloudSyncCrypto.ComputeSha256Hex(mcpPlain),
                    Size = mcpPlain.Length,
                    Encrypted = true,
                    EncryptionVersion = 1,
                    DriveFileId = "id:mcp/antigravity.mcp.json"
                },
                new CloudSyncFileEntry
                {
                    RelPath = "accounts/antigravity/ag-legacy-01.json",
                    Category = "accounts",
                    Sha256 = CloudSyncCrypto.ComputeSha256Hex(agPlainBytes),
                    Size = agPlainBytes.Length,
                    Encrypted = true,
                    EncryptionVersion = 1,
                    DriveFileId = "id:accounts/antigravity/ag-legacy-01.json"
                }
            ]
        };
        cloud.UploadByRelPathAsync(CloudSyncEngine.ManifestRelPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacyManifest, JsonRead.Indented)), "application/json").GetAwaiter().GetResult();

        // 1. Unlock legacy v1 vault on Machine B & verify read-only decryption Pull works!
        var cfgB = CloudSyncConfig.Load(appB);
        cfgB.SyncAntigravityAccounts = true;
        cfgB.SyncPersonalMemory = false;
        cfgB.TrySave(appB);

        var unlockLegacy = CloudSyncEngine.UnlockPassphraseAsync(legacyPass, default, appB, cloud).GetAwaiter().GetResult();
        Assert(unlockLegacy.Ok && unlockLegacy.Message.Contains("只读解密", StringComparison.Ordinal), unlockLegacy.Message);

        var pullLegacy = CloudSyncEngine.SyncAsync(CloudSyncDirection.Pull, "test-legacy-pull", null, default, appB, homeB, cloud).GetAwaiter().GetResult();
        Assert(pullLegacy.Success, pullLegacy.Message);
        Assert(pullLegacy.LegacyEncryptionDetected, "拉取旧版 v1 密文必须设置 LegacyEncryptionDetected=true");
        Assert(File.ReadAllText(Path.Combine(homeB, ".gemini", "config", "mcp_config.json")).Contains("legacy-mcp-key-777", StringComparison.Ordinal), "旧版 PBKDF2-SHA256 MCP 必须可只读解密");
        var agB = AntigravityVault.LoadAllRecords(appB, includePendingOAuth: false);
        AssertEq(1, agB.Count);
        AssertEq("1//0e_legacy_refresh_token_888", agB[0].RefreshToken);

        // 2. Attempting to Push new sensitive changes under legacy v1 MUST be blocked (read-only!)
        File.WriteAllText(Path.Combine(homeB, ".gemini", "config", "mcp_config.json"),
            "{\"mcpServers\":{\"newSrv\":{\"command\":\"node\",\"env\":{\"API_KEY\":\"should-not-write-v1\"}}}}", new UTF8Encoding(false));
        var pushInV1 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Push, "test-legacy-push-block", null, default, appB, homeB, cloud).GetAwaiter().GetResult();
        Assert(!pushInV1.Success && pushInV1.BlockedSensitiveCount >= 1, "旧版 PBKDF2 模式必须保持只读，禁止写入新敏感凭据");
        Assert(cloud.Files["mcp/antigravity.mcp.json"].SequenceEqual(mcpEnc), "旧版只读模式下远端旧密文不得被改写");

        // 3. Migrate legacy v1 -> SR-0 v2 (Argon2id-2SKD + DEK + Encrypted Paths) with pre-migration local read-only backup!
        var mig = CloudSyncEngine.MigrateLegacyVaultToV2Async(
            legacyPass,
            "MigratedStrong#2026",
            requireSecretKey: true,
            secretKey: null,
            encryptRemotePaths: true,
            argon2Params: FastTestArgon2,
            appDataOverride: appB,
            storageOverride: cloud).GetAwaiter().GetResult();

        Assert(mig.Ok, mig.Message);
        AssertEq(2, mig.MigratedFileCount);
        Assert(!string.IsNullOrWhiteSpace(mig.SecretKey), "迁移启用 2SKD 必须返回 Secret Key");
        Assert(!string.IsNullOrWhiteSpace(mig.BackupDirectory) && Directory.Exists(mig.BackupDirectory), "迁移前必须生成本地备份目录");

        var backupFiles = Directory.EnumerateFiles(mig.BackupDirectory!, "*", SearchOption.AllDirectories).ToList();
        Assert(backupFiles.Count >= 5, $"本地迁移备份应包含 verifier + manifest + backup-meta + 原始远端密文，实际 {backupFiles.Count}");
        foreach (var bf in backupFiles)
        {
            var attrs = File.GetAttributes(bf);
            Assert((attrs & FileAttributes.ReadOnly) != 0, $"迁移备份文件必须为只读属性：{bf}");
        }

        // Verify backed-up v1 ciphertext is genuinely intact and decryptable with legacy key
        var backedMcpBytes = File.ReadAllBytes(Path.Combine(mig.BackupDirectory!, "raw-remote", "mcp", "antigravity.mcp.json"));
        Assert(CloudSyncCrypto.TryDecryptEnvelope(backedMcpBytes, legacyKey, "mcp/antigravity.mcp.json", out var backedPlain, out _), "本地只读备份中的旧密文应完整可解密");
        Assert(Encoding.UTF8.GetString(backedPlain).Contains("legacy-mcp-key-777", StringComparison.Ordinal), "本地只读备份内容应与迁移前一致");

        // Verify cloud was migrated cleanly to v2 with opaque paths & Machine C can unlock and restore
        Assert(!cloud.Files.ContainsKey("mcp/antigravity.mcp.json"), "启用密文路径迁移后旧明文路径对象应已清理");
        var cfgC = CloudSyncConfig.Load(appC);
        cfgC.SyncAntigravityAccounts = true;
        cfgC.SyncPersonalMemory = false;
        cfgC.TrySave(appC);

        var unlockC = CloudSyncEngine.UnlockPassphraseAsync("MigratedStrong#2026", mig.SecretKey, default, appC, cloud).GetAwaiter().GetResult();
        Assert(unlockC.Ok, unlockC.Message);
        var pullC = CloudSyncEngine.SyncAsync(CloudSyncDirection.Pull, "test-post-migration-pull", null, default, appC, homeC, cloud).GetAwaiter().GetResult();
        Assert(pullC.Success && !pullC.LegacyEncryptionDetected, pullC.Message);
        Assert(File.ReadAllText(Path.Combine(homeC, ".gemini", "config", "mcp_config.json")).Contains("legacy-mcp-key-777", StringComparison.Ordinal), "迁移至 v2 后新设备应完整解密恢复旧数据");
        AssertEq("1//0e_legacy_refresh_token_888", AntigravityVault.LoadAllRecords(appC, includePendingOAuth: false)[0].RefreshToken);
    }

    // ==================== 6. Local HttpListener Mock WebDAV & S3 (SigV4) + 412 Conflict ====================

    internal static void TestMockWebDavAndS3SigV4AndIfMatch412()
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };

        // --- Part A: WebDAV Mock Server + Push/Pull + PROPFIND + If-Match 412 Conflict Snapshot ---
        using (var davServer = new MockWebDavHttpServer("dav-user", "dav-pass-secret"))
        using (var dir = new TempDir())
        {
            var homeA = Path.Combine(dir.Root, "davHomeA");
            var appA = Path.Combine(dir.Root, "davAppA");
            var homeB = Path.Combine(dir.Root, "davHomeB");
            var appB = Path.Combine(dir.Root, "davAppB");
            SeedSensitiveAndNonSensitiveAssets(homeA, appA, out _, out _, out var agToken, out var mcpSecret);

            var davProvider = new WebDavSyncProvider(davServer.BaseUrl, "dav-user", "dav-pass-secret", "FTC-Sync", http);
            var root = davProvider.EnsureRootAsync().GetAwaiter().GetResult();
            AssertEq("FTC-Sync", root);

            var setup = CloudSyncEngine.EnablePassphraseV2Async(
                "WebDavMasterPass#2026",
                requireSecretKey: true,
                encryptRemotePaths: true,
                argon2Params: FastTestArgon2,
                appDataOverride: appA,
                storageOverride: davProvider).GetAwaiter().GetResult();
            Assert(setup.Ok && !string.IsNullOrWhiteSpace(setup.SecretKey), setup.Message);

            var cfgA = CloudSyncConfig.Load(appA);
            cfgA.SyncAntigravityAccounts = true;
            cfgA.TrySave(appA);

            var pushA = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "dav-push", null, default, appA, homeA, davProvider).GetAwaiter().GetResult();
            Assert(pushA.Success, pushA.Message);
            Assert(davServer.SeenMethods.Contains("MKCOL"), "WebDAV 必须发起 MKCOL 创建目录");
            Assert(davServer.SeenMethods.Contains("PROPFIND"), "WebDAV 必须发起 PROPFIND 探测目录");
            Assert(davServer.SeenMethods.Contains("PUT"), "WebDAV 必须发起 PUT 上传对象");

            var listed = davProvider.ListDirectoryAsync("").GetAwaiter().GetResult();
            Assert(listed.Any(i => i.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)), "PROPFIND 列表应解析出 manifest.json");

            // Machine B pulls from WebDAV
            Directory.CreateDirectory(Path.Combine(homeB, ".gemini", "config"));
            Directory.CreateDirectory(Path.Combine(homeB, ".codex"));
            var cfgB = CloudSyncConfig.Load(appB);
            cfgB.SyncAntigravityAccounts = true;
            cfgB.TrySave(appB);

            var davProviderB = new WebDavSyncProvider(davServer.BaseUrl, "dav-user", "dav-pass-secret", "FTC-Sync", http);
            var unlockB = CloudSyncEngine.UnlockPassphraseAsync("WebDavMasterPass#2026", setup.SecretKey, default, appB, davProviderB).GetAwaiter().GetResult();
            Assert(unlockB.Ok, unlockB.Message);
            var pullB = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "dav-pull", null, default, appB, homeB, davProviderB).GetAwaiter().GetResult();
            Assert(pullB.Success, pullB.Message);
            Assert(File.ReadAllText(Path.Combine(homeB, ".gemini", "config", "mcp_config.json")).Contains(mcpSecret, StringComparison.Ordinal), "WebDAV 拉取后应还原 MCP 密钥");
            AssertEq(agToken, AntigravityVault.LoadAllRecords(appB, includePendingOAuth: false)[0].RefreshToken);

            // Inject concurrent manifest.json modification right after GET manifest.json -> triggers HTTP 412!
            File.WriteAllText(Path.Combine(homeA, ".gemini", "config", "skills", "demo-skill", "SKILL.md"), "# Updated skill for 412 race", new UTF8Encoding(false));
            davServer.ArmConcurrentManifestRace("OTHER-DEVICE-DAV-RACE");

            var conflictRes = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "dav-412", null, default, appA, homeA, davProvider).GetAwaiter().GetResult();
            Assert(!conflictRes.Success && conflictRes.ManifestConflict, $"遇到 412 冲突必须返回 ManifestConflict=true：{conflictRes.Message}");
            Assert(!string.IsNullOrWhiteSpace(conflictRes.ConflictSnapshotPath) && Directory.Exists(conflictRes.ConflictSnapshotPath), "遇到 412 必须生成本地冲突快照目录");
            Assert(File.Exists(Path.Combine(conflictRes.ConflictSnapshotPath!, "local-pending-manifest.json")), "冲突快照应含 local-pending-manifest.json");
            Assert(File.Exists(Path.Combine(conflictRes.ConflictSnapshotPath!, "remote-latest-manifest.json")), "冲突快照应含 remote-latest-manifest.json");
            Assert(File.Exists(Path.Combine(conflictRes.ConflictSnapshotPath!, "conflict-meta.json")), "冲突快照应含 conflict-meta.json");

            // Remote manifest on WebDAV MUST NOT have been silently overwritten!
            var latestRemoteDav = davProvider.DownloadWithETagAsync(CloudSyncEngine.ManifestRelPath).GetAwaiter().GetResult();
            Assert(latestRemoteDav is not null && Encoding.UTF8.GetString(latestRemoteDav.Bytes).Contains("OTHER-DEVICE-DAV-RACE", StringComparison.Ordinal),
                "412 冲突后远端 manifest.json 绝不可被静默覆盖");
            Assert(File.ReadAllText(Path.Combine(conflictRes.ConflictSnapshotPath!, "remote-latest-manifest.json")).Contains("OTHER-DEVICE-DAV-RACE", StringComparison.Ordinal),
                "冲突快照中的 remote-latest-manifest.json 应记录远端并发版本");
        }

        // --- Part B: S3 / R2 Mock Server with STRICT AWS SigV4 Verification + Push/Pull + If-Match 412 ---
        const string s3AccessKey = "TESTAKIA1234567890";
        const string s3SecretKey = "test-r2-secret-access-key-0123456789abcdef";
        const string s3Region = "auto";
        const string s3Bucket = "ftc-sync-bucket";

        using (var s3Server = new MockS3SigV4HttpServer(s3Bucket, s3AccessKey, s3SecretKey, s3Region))
        using (var dir = new TempDir())
        {
            var homeA = Path.Combine(dir.Root, "s3HomeA");
            var appA = Path.Combine(dir.Root, "s3AppA");
            var homeB = Path.Combine(dir.Root, "s3HomeB");
            var appB = Path.Combine(dir.Root, "s3AppB");
            SeedSensitiveAndNonSensitiveAssets(homeA, appA, out _, out _, out var agToken, out var mcpSecret);

            var s3Provider = new S3CompatibleSyncProvider(s3Server.BaseUrl, s3Bucket, s3AccessKey, s3SecretKey, s3Region, "FTC-R2", forcePathStyle: true, httpOverride: http);
            var root = s3Provider.EnsureRootAsync().GetAwaiter().GetResult();
            AssertEq($"s3://{s3Bucket}/FTC-R2", root);

            var setup = CloudSyncEngine.EnablePassphraseV2Async(
                "CloudflareR2Master#2026",
                requireSecretKey: true,
                encryptRemotePaths: true,
                argon2Params: FastTestArgon2,
                appDataOverride: appA,
                storageOverride: s3Provider).GetAwaiter().GetResult();
            Assert(setup.Ok && !string.IsNullOrWhiteSpace(setup.SecretKey), setup.Message);

            var cfgA = CloudSyncConfig.Load(appA);
            cfgA.SyncAntigravityAccounts = true;
            cfgA.TrySave(appA);

            var pushA = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "s3-push", null, default, appA, homeA, s3Provider).GetAwaiter().GetResult();
            Assert(pushA.Success, pushA.Message);

            var objects = s3Provider.ListObjectsAsync().GetAwaiter().GetResult();
            Assert(objects.Any(o => o.Key.EndsWith("/manifest.json", StringComparison.Ordinal)), "S3 ListObjectsV2 应返回 manifest.json");

            // Machine B pulls from S3 / R2
            Directory.CreateDirectory(Path.Combine(homeB, ".gemini", "config"));
            Directory.CreateDirectory(Path.Combine(homeB, ".codex"));
            var cfgB = CloudSyncConfig.Load(appB);
            cfgB.SyncAntigravityAccounts = true;
            cfgB.TrySave(appB);

            var s3ProviderB = new S3CompatibleSyncProvider(s3Server.BaseUrl, s3Bucket, s3AccessKey, s3SecretKey, s3Region, "FTC-R2", forcePathStyle: true, httpOverride: http);
            var unlockB = CloudSyncEngine.UnlockPassphraseAsync("CloudflareR2Master#2026", setup.SecretKey, default, appB, s3ProviderB).GetAwaiter().GetResult();
            Assert(unlockB.Ok, unlockB.Message);
            var pullB = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "s3-pull", null, default, appB, homeB, s3ProviderB).GetAwaiter().GetResult();
            Assert(pullB.Success, pullB.Message);
            Assert(File.ReadAllText(Path.Combine(homeB, ".gemini", "config", "mcp_config.json")).Contains(mcpSecret, StringComparison.Ordinal), "S3 拉取后应还原 MCP 密钥");
            AssertEq(agToken, AntigravityVault.LoadAllRecords(appB, includePendingOAuth: false)[0].RefreshToken);

            // Verify Delete works with SigV4
            Assert(s3Provider.DeleteByRelPathAsync("tmp-probe.txt").GetAwaiter().GetResult(), "S3 DELETE 应通过 SigV4 校验");

            // Trigger HTTP 412 If-Match conflict on S3 manifest.json (with SigV4 signing the If-Match header too!)
            File.WriteAllText(Path.Combine(homeA, ".gemini", "config", "skills", "demo-skill", "SKILL.md"), "# S3 412 conflict edit", new UTF8Encoding(false));
            s3Server.ArmConcurrentManifestRace("OTHER-DEVICE-S3-RACE");

            var s3Conflict = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "s3-412", null, default, appA, homeA, s3Provider).GetAwaiter().GetResult();
            Assert(!s3Conflict.Success && s3Conflict.ManifestConflict, $"S3 412 冲突必须返回 ManifestConflict=true：{s3Conflict.Message}");
            Assert(!string.IsNullOrWhiteSpace(s3Conflict.ConflictSnapshotPath) && File.Exists(Path.Combine(s3Conflict.ConflictSnapshotPath!, "conflict-meta.json")), "S3 412 必须生成本地冲突快照");
            Assert(s3Server.SawSignedIfMatchHeader, "S3 If-Match 请求头必须参与 AWS SigV4 签名并送达服务端");

            var latestRemoteS3 = s3Provider.DownloadWithETagAsync(CloudSyncEngine.ManifestRelPath).GetAwaiter().GetResult();
            Assert(latestRemoteS3 is not null && Encoding.UTF8.GetString(latestRemoteS3.Bytes).Contains("OTHER-DEVICE-S3-RACE", StringComparison.Ordinal),
                "S3 412 冲突后远端 manifest.json 绝不可被静默覆盖");

            Assert(s3Server.SeenMethods.Contains("HEAD"), "S3 应发起 HEAD 探测桶");
            Assert(s3Server.SeenMethods.Contains("PUT"), "S3 应发起 PUT 上传");
            Assert(s3Server.SeenMethods.Contains("GET"), "S3 应发起 GET 下载/列举");
            Assert(s3Server.SeenMethods.Contains("DELETE"), "S3 应发起 DELETE 删除");
            AssertEq(0, s3Server.SigV4FailureCount);
            Assert(s3Server.SigV4VerifiedCount >= 12, $"S3 所有请求必须通过严格 SigV4 服务端验签，实际 {s3Server.SigV4VerifiedCount}");
        }
    }

    // ==================== Seed Helpers & Test Doubles ====================

    private static void SeedSensitiveAndNonSensitiveAssets(
        string home,
        string appData,
        out string codexKey,
        out string agKey,
        out string agRefreshToken,
        out string mcpSecret)
    {
        mcpSecret = "mcp-api-key-sr0-test-98765";
        agRefreshToken = "1//0e_sr0_oauth_refresh_token_123456";

        Directory.CreateDirectory(Path.Combine(home, ".gemini", "config", "skills", "demo-skill"));
        File.WriteAllText(Path.Combine(home, ".gemini", "config", "skills", "demo-skill", "SKILL.md"), "# Demo Skill SR0", new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(home, ".gemini", "config", "mcp_config.json"),
            $"{{\"mcpServers\":{{\"sr0Srv\":{{\"command\":\"node\",\"env\":{{\"API_KEY\":\"{mcpSecret}\"}}}}}}}}",
            new UTF8Encoding(false));

        var codexHome = Path.Combine(home, ".codex");
        Directory.CreateDirectory(codexHome);
        var settings = new SwitcherSettings();
        var codexAuthJson = BuildFakeCodexAuthJson("sr0-codex@example.com", "pro", "cx-sr0-1");
        Assert(CodexAuthVault.TryImportAuthJsonContent(codexAuthJson, codexHome, appData, settings, true, out _, out var importedCodexKey), "导入测试 Codex 账号");
        codexKey = importedCodexKey!;
        CodexAuthVault.UpdateAccountMetadata(codexKey, "SR0 测试号", ["SR0"], appData);

        var agRec = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "sr0-ag@example.com",
            DisplayName = "SR0 AG",
            RefreshToken = agRefreshToken,
            AccessToken = "ya29.sr0-access",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "PRO"
        }, appData);
        agKey = agRec.AccountKey;

        var mem = PersonalMemoryService.Load(appData);
        PersonalMemoryService.UpsertEntry(mem, "sr0-mem-1", PersonalMemoryCategory.Preferences, "安全偏好", "凭据必须端到端加密");
        PersonalMemoryService.Save(mem, appData);
    }

    private static string BuildFakeCodexAuthJson(string email, string plan, string accId)
    {
        static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var pay = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["email"] = email,
            ["exp"] = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds(),
            ["https://api.openai.com/auth"] = new Dictionary<string, string> { ["chatgpt_plan_type"] = plan, ["chatgpt_account_id"] = accId }
        });
        var jwt = $"{B64Url("{\"alg\":\"none\"}")}.{B64Url(pay)}.sig";
        return JsonSerializer.Serialize(new
        {
            auth_mode = "chatgpt",
            OPENAI_API_KEY = (string?)null,
            tokens = new { id_token = jwt, access_token = jwt, refresh_token = "rt-" + accId, account_id = accId },
            last_refresh = "2026-12-18T00:00:00Z"
        });
    }

    private static byte[] BuildLegacyVerifierWithIter(byte[] key, byte[] salt, int iterations)
    {
        var nonce = new byte[CloudSyncCrypto.NonceSizeBytes];
        RandomNumberGenerator.Fill(nonce);
        var pt = Encoding.UTF8.GetBytes("FTC-SWITCHER-E2E-KEY-CHECK-V1");
        var ct = new byte[pt.Length];
        var tag = new byte[CloudSyncCrypto.TagSizeBytes];
        var aad = Encoding.UTF8.GetBytes("passphrase-check.enc");
        using (var gcm = new AesGcm(key, CloudSyncCrypto.TagSizeBytes))
            gcm.Encrypt(nonce, pt, ct, tag, aad);

        var env = new
        {
            V = 1,
            Alg = "AES-256-GCM",
            Kdf = "PBKDF2-SHA256",
            Iter = iterations,
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ct = Convert.ToBase64String(ct)
        };
        return AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(env, JsonRead.Compact));
    }

    private sealed class CountingInMemoryCloudStorage : ICloudStorageProvider
    {
        private readonly ConcurrentDictionary<string, int> _uploadCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _etags = new(StringComparer.OrdinalIgnoreCase);
        private int _etagSeq;

        public string ProviderName => "CountingInMemoryCloud";
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int GetUploadCount(string relPath) => _uploadCounts.TryGetValue(Norm(relPath), out var c) ? c : 0;

        public Task<string> EnsureRootAsync(CancellationToken ct = default) => Task.FromResult("mock-root");

        public Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            var k = Norm(relPath);
            lock (Files)
                return Task.FromResult(Files.TryGetValue(k, out var b) ? b.ToArray() : null);
        }

        public Task<RemoteDownloadResult?> DownloadWithETagAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            var k = Norm(relPath);
            lock (Files)
            {
                if (!Files.TryGetValue(k, out var b)) return Task.FromResult<RemoteDownloadResult?>(null);
                _etags.TryGetValue(k, out var et);
                return Task.FromResult<RemoteDownloadResult?>(new RemoteDownloadResult(b.ToArray(), et, $"id:{k}"));
            }
        }

        public Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default) =>
            UploadWithIfMatchAsync(relPath, bytes, mimeType, expectedETag: null, existingFileId, ct);

        public Task<RemoteFileRef> UploadWithIfMatchAsync(string relPath, byte[] bytes, string mimeType, string? expectedETag, string? existingFileId = null, CancellationToken ct = default)
        {
            var k = Norm(relPath);
            lock (Files)
            {
                if (!string.IsNullOrWhiteSpace(expectedETag))
                {
                    _etags.TryGetValue(k, out var current);
                    if (!string.Equals(current, expectedETag, StringComparison.Ordinal))
                        throw new CloudSyncPreconditionFailedException(k, expectedETag, current);
                }

                Files[k] = bytes.ToArray();
                var nextTag = $"\"mem-{Interlocked.Increment(ref _etagSeq)}\"";
                _etags[k] = nextTag;
                _uploadCounts.AddOrUpdate(k, 1, (_, c) => c + 1);
                return Task.FromResult(new RemoteFileRef(existingFileId ?? $"id:{k}", k, bytes.Length, DateTime.UtcNow, false, nextTag));
            }
        }

        public Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            var k = Norm(relPath);
            lock (Files)
            {
                _etags.TryRemove(k, out _);
                return Task.FromResult(Files.Remove(k));
            }
        }

        private static string Norm(string p) => p.Replace('\\', '/').Trim('/');
    }

    // ==================== Dynamic-Port Loopback HttpListener Base ====================

    private static (HttpListener Listener, int Port) StartLoopbackHttpListener()
    {
        Exception? lastErr = null;
        for (int i = 0; i < 8; i++)
        {
            int port;
            using (var tcp = new TcpListener(IPAddress.Loopback, 0))
            {
                tcp.Start();
                port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            }

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (Exception ex)
            {
                lastErr = ex;
                try { listener.Close(); } catch { }
            }
        }
        throw new InvalidOperationException($"无法绑定动态回环端口：{lastErr?.Message}");
    }

    // ==================== Mock WebDAV HttpListener Server ====================

    private sealed class MockWebDavHttpServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private readonly string _expectedAuthHeader;
        private readonly object _lock = new();
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase) { "" };
        private readonly Dictionary<string, (byte[] Bytes, string ETag, DateTime ModifiedUtc)> _files = new(StringComparer.OrdinalIgnoreCase);
        private int _etagSeq;
        private string? _armedRaceDeviceId;

        public string BaseUrl { get; }
        public ConcurrentBag<string> SeenMethods { get; } = [];

        public MockWebDavHttpServer(string username, string password)
        {
            (_listener, var port) = StartLoopbackHttpListener();
            BaseUrl = $"http://127.0.0.1:{port}";
            _expectedAuthHeader = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            _loopTask = Task.Run(ServeLoopAsync);
        }

        public void ArmConcurrentManifestRace(string remoteDeviceId)
        {
            lock (_lock) _armedRaceDeviceId = remoteDeviceId;
        }

        private async Task ServeLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { break; }

                try { Handle(ctx); }
                catch
                {
                    try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                }
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            var method = req.HttpMethod.ToUpperInvariant();
            SeenMethods.Add(method);

            if (!string.Equals(req.Headers["Authorization"], _expectedAuthHeader, StringComparison.Ordinal))
            {
                resp.StatusCode = 401;
                resp.Close();
                return;
            }

            var path = Uri.UnescapeDataString(req.Url!.AbsolutePath).Trim('/');
            lock (_lock)
            {
                if (method == "MKCOL")
                {
                    if (_dirs.Contains(path))
                    {
                        resp.StatusCode = 405;
                        resp.Close();
                        return;
                    }
                    _dirs.Add(path);
                    resp.StatusCode = 201;
                    resp.Close();
                    return;
                }

                if (method == "PROPFIND")
                {
                    var depth = req.Headers["Depth"] ?? "0";
                    if (!_dirs.Contains(path) && !_files.ContainsKey(path))
                    {
                        resp.StatusCode = 404;
                        resp.Close();
                        return;
                    }

                    var sb = new StringBuilder();
                    sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><d:multistatus xmlns:d=\"DAV:\">");
                    if (_dirs.Contains(path))
                    {
                        sb.Append($"<d:response><d:href>/{path}/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                        if (depth != "0")
                        {
                            var prefix = string.IsNullOrEmpty(path) ? "" : path + "/";
                            foreach (var d in _dirs)
                            {
                                if (string.IsNullOrEmpty(d) || !d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                                var tail = d[prefix.Length..];
                                if (string.IsNullOrEmpty(tail) || tail.Contains('/')) continue;
                                sb.Append($"<d:response><d:href>/{d}/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                            }
                            foreach (var kv in _files)
                            {
                                if (!kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                                var tail = kv.Key[prefix.Length..];
                                if (string.IsNullOrEmpty(tail) || tail.Contains('/')) continue;
                                sb.Append($"<d:response><d:href>/{kv.Key}</d:href><d:propstat><d:prop><d:resourcetype/><d:getetag>{kv.Value.ETag}</d:getetag><d:getcontentlength>{kv.Value.Bytes.Length}</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                            }
                        }
                    }
                    sb.Append("</d:multistatus>");
                    var xmlBytes = Encoding.UTF8.GetBytes(sb.ToString());
                    resp.StatusCode = 207;
                    resp.ContentType = "application/xml; charset=utf-8";
                    resp.ContentLength64 = xmlBytes.Length;
                    resp.OutputStream.Write(xmlBytes, 0, xmlBytes.Length);
                    resp.Close();
                    return;
                }

                if (method == "GET")
                {
                    if (!_files.TryGetValue(path, out var entry))
                    {
                        resp.StatusCode = 404;
                        resp.Close();
                        return;
                    }
                    resp.StatusCode = 200;
                    resp.AddHeader("ETag", entry.ETag);
                    resp.ContentLength64 = entry.Bytes.Length;
                    resp.OutputStream.Write(entry.Bytes, 0, entry.Bytes.Length);
                    resp.Close();
                    return;
                }

                if (method == "PUT")
                {
                    using var ms = new MemoryStream();
                    req.InputStream.CopyTo(ms);
                    var body = ms.ToArray();

                    // Simulate concurrent remote device updating manifest.json right before this PUT arrives
                    if (path.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase) && _armedRaceDeviceId is not null)
                    {
                        var raceDev = _armedRaceDeviceId;
                        _armedRaceDeviceId = null;
                        var raceJson = Encoding.UTF8.GetBytes($"{{\"SchemaVersion\":2,\"LastDeviceId\":\"{raceDev}\",\"Files\":[]}}");
                        var raceEtag = $"\"dav-race-{Interlocked.Increment(ref _etagSeq)}\"";
                        _files[path] = (raceJson, raceEtag, DateTime.UtcNow);
                    }

                    var ifMatch = req.Headers["If-Match"];
                    if (!string.IsNullOrWhiteSpace(ifMatch))
                    {
                        var currentEtag = _files.TryGetValue(path, out var cur) ? cur.ETag : null;
                        if (!string.Equals(currentEtag, ifMatch, StringComparison.Ordinal))
                        {
                            resp.StatusCode = 412;
                            if (!string.IsNullOrWhiteSpace(currentEtag))
                                resp.AddHeader("ETag", currentEtag);
                            resp.Close();
                            return;
                        }
                    }

                    var newEtag = $"\"dav-{Interlocked.Increment(ref _etagSeq)}\"";
                    _files[path] = (body, newEtag, DateTime.UtcNow);
                    resp.StatusCode = 201;
                    resp.AddHeader("ETag", newEtag);
                    resp.Close();
                    return;
                }

                if (method == "DELETE")
                {
                    _files.Remove(path);
                    resp.StatusCode = 204;
                    resp.Close();
                    return;
                }
            }

            resp.StatusCode = 405;
            resp.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            try { _loopTask.Wait(1500); } catch { }
            _cts.Dispose();
        }
    }

    // ==================== Mock S3 / R2 HttpListener Server with Full SigV4 Verification ====================

    private sealed class MockS3SigV4HttpServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private readonly string _bucket;
        private readonly string _accessKeyId;
        private readonly string _secretAccessKey;
        private readonly string _region;
        private readonly object _lock = new();
        private readonly Dictionary<string, (byte[] Bytes, string ETag, DateTime ModifiedUtc)> _objects = new(StringComparer.Ordinal);
        private int _etagSeq;
        private string? _armedRaceDeviceId;

        public string BaseUrl { get; }
        public ConcurrentBag<string> SeenMethods { get; } = [];
        public int SigV4VerifiedCount;
        public int SigV4FailureCount;
        public bool SawSignedIfMatchHeader;

        public MockS3SigV4HttpServer(string bucket, string accessKeyId, string secretAccessKey, string region)
        {
            _bucket = bucket;
            _accessKeyId = accessKeyId;
            _secretAccessKey = secretAccessKey;
            _region = region;
            (_listener, var port) = StartLoopbackHttpListener();
            BaseUrl = $"http://127.0.0.1:{port}";
            _loopTask = Task.Run(ServeLoopAsync);
        }

        public void ArmConcurrentManifestRace(string remoteDeviceId)
        {
            lock (_lock) _armedRaceDeviceId = remoteDeviceId;
        }

        private async Task ServeLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { break; }

                try { Handle(ctx); }
                catch
                {
                    try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                }
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            var method = req.HttpMethod.ToUpperInvariant();
            SeenMethods.Add(method);

            byte[] body;
            using (var ms = new MemoryStream())
            {
                req.InputStream.CopyTo(ms);
                body = ms.ToArray();
            }

            if (!VerifyAwsSigV4(req, body))
            {
                Interlocked.Increment(ref SigV4FailureCount);
                resp.StatusCode = 403;
                resp.Close();
                return;
            }
            Interlocked.Increment(ref SigV4VerifiedCount);

            var rawPath = req.Url!.AbsolutePath.TrimStart('/');
            var slash = rawPath.IndexOf('/');
            var reqBucket = slash >= 0 ? Uri.UnescapeDataString(rawPath[..slash]) : Uri.UnescapeDataString(rawPath);
            var key = slash >= 0 ? Uri.UnescapeDataString(rawPath[(slash + 1)..]) : string.Empty;

            if (!string.Equals(reqBucket, _bucket, StringComparison.Ordinal))
            {
                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            lock (_lock)
            {
                if (method == "HEAD" && string.IsNullOrEmpty(key))
                {
                    resp.StatusCode = 200;
                    resp.ContentLength64 = 0;
                    resp.Close();
                    return;
                }

                if (method == "GET" && string.IsNullOrEmpty(key))
                {
                    var prefix = req.QueryString["prefix"] ?? string.Empty;
                    var sb = new StringBuilder();
                    sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?><ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
                    sb.Append($"<Name>{_bucket}</Name>");
                    foreach (var kv in _objects.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(prefix) && !kv.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        sb.Append($"<Contents><Key>{System.Security.SecurityElement.Escape(kv.Key)}</Key><LastModified>{kv.Value.ModifiedUtc:O}</LastModified><ETag>{kv.Value.ETag}</ETag><Size>{kv.Value.Bytes.Length}</Size></Contents>");
                    }
                    sb.Append("</ListBucketResult>");
                    var xmlBytes = Encoding.UTF8.GetBytes(sb.ToString());
                    resp.StatusCode = 200;
                    resp.ContentType = "application/xml";
                    resp.ContentLength64 = xmlBytes.Length;
                    resp.OutputStream.Write(xmlBytes, 0, xmlBytes.Length);
                    resp.Close();
                    return;
                }

                if (method == "GET")
                {
                    if (!_objects.TryGetValue(key, out var obj))
                    {
                        resp.StatusCode = 404;
                        resp.Close();
                        return;
                    }
                    resp.StatusCode = 200;
                    resp.AddHeader("ETag", obj.ETag);
                    resp.ContentLength64 = obj.Bytes.Length;
                    resp.OutputStream.Write(obj.Bytes, 0, obj.Bytes.Length);
                    resp.Close();
                    return;
                }

                if (method == "PUT")
                {
                    if (key.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase) && _armedRaceDeviceId is not null)
                    {
                        var raceDev = _armedRaceDeviceId;
                        _armedRaceDeviceId = null;
                        var raceJson = Encoding.UTF8.GetBytes($"{{\"SchemaVersion\":2,\"LastDeviceId\":\"{raceDev}\",\"Files\":[]}}");
                        var raceEtag = $"\"s3-race-{Interlocked.Increment(ref _etagSeq)}\"";
                        _objects[key] = (raceJson, raceEtag, DateTime.UtcNow);
                    }

                    var ifMatch = req.Headers["If-Match"];
                    if (!string.IsNullOrWhiteSpace(ifMatch))
                    {
                        var currentEtag = _objects.TryGetValue(key, out var cur) ? cur.ETag : null;
                        if (!string.Equals(currentEtag, ifMatch, StringComparison.Ordinal))
                        {
                            resp.StatusCode = 412;
                            if (!string.IsNullOrWhiteSpace(currentEtag))
                                resp.AddHeader("ETag", currentEtag);
                            resp.Close();
                            return;
                        }
                    }

                    var newEtag = $"\"s3-{Interlocked.Increment(ref _etagSeq)}\"";
                    _objects[key] = (body, newEtag, DateTime.UtcNow);
                    resp.StatusCode = 200;
                    resp.AddHeader("ETag", newEtag);
                    resp.Close();
                    return;
                }

                if (method == "DELETE")
                {
                    _objects.Remove(key);
                    resp.StatusCode = 204;
                    resp.Close();
                    return;
                }
            }

            resp.StatusCode = 405;
            resp.Close();
        }

        private bool VerifyAwsSigV4(HttpListenerRequest req, byte[] body)
        {
            var auth = req.Headers["Authorization"];
            if (string.IsNullOrWhiteSpace(auth) || !auth.StartsWith("AWS4-HMAC-SHA256 ", StringComparison.Ordinal))
                return false;

            string? credential = null;
            string? signedHeaders = null;
            string? signature = null;
            foreach (var part in auth["AWS4-HMAC-SHA256 ".Length..].Split(',', StringSplitOptions.TrimEntries))
            {
                if (part.StartsWith("Credential=", StringComparison.Ordinal)) credential = part["Credential=".Length..];
                else if (part.StartsWith("SignedHeaders=", StringComparison.Ordinal)) signedHeaders = part["SignedHeaders=".Length..];
                else if (part.StartsWith("Signature=", StringComparison.Ordinal)) signature = part["Signature=".Length..];
            }

            if (string.IsNullOrWhiteSpace(credential) || string.IsNullOrWhiteSpace(signedHeaders) || string.IsNullOrWhiteSpace(signature))
                return false;

            var credParts = credential.Split('/');
            if (credParts.Length != 5 || credParts[0] != _accessKeyId || credParts[2] != _region || credParts[3] != "s3" || credParts[4] != "aws4_request")
                return false;

            var dateStamp = credParts[1];
            var amzDate = req.Headers["x-amz-date"];
            var payloadHashHeader = req.Headers["x-amz-content-sha256"];
            if (string.IsNullOrWhiteSpace(amzDate) || !amzDate.StartsWith(dateStamp, StringComparison.Ordinal))
                return false;

            var expectedPayloadHash = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
            if (!string.Equals(payloadHashHeader, expectedPayloadHash, StringComparison.Ordinal))
                return false;

            var headerNames = signedHeaders.Split(';', StringSplitOptions.RemoveEmptyEntries);
            if (!headerNames.Contains("host") || !headerNames.Contains("x-amz-date") || !headerNames.Contains("x-amz-content-sha256"))
                return false;

            if (headerNames.Contains("if-match") && !string.IsNullOrWhiteSpace(req.Headers["If-Match"]))
                SawSignedIfMatchHeader = true;

            var canonicalHeaders = new StringBuilder();
            foreach (var hName in headerNames)
            {
                string val = hName switch
                {
                    "host" => req.Headers["Host"] ?? string.Empty,
                    "content-type" => req.ContentType ?? req.Headers["Content-Type"] ?? string.Empty,
                    _ => req.Headers[hName] ?? string.Empty
                };
                canonicalHeaders.Append(hName).Append(':').Append(val.Trim()).Append('\n');
            }

            var canonicalUri = S3CompatibleSyncProvider.BuildCanonicalUri(req.Url!.AbsolutePath);
            var canonicalQuery = S3CompatibleSyncProvider.BuildCanonicalQueryString(req.Url!.Query);
            var canonicalRequest = $"{req.HttpMethod.ToUpperInvariant()}\n{canonicalUri}\n{canonicalQuery}\n{canonicalHeaders}\n{signedHeaders}\n{expectedPayloadHash}";
            var canonicalRequestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))).ToLowerInvariant();
            var scope = $"{dateStamp}/{_region}/s3/aws4_request";
            var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{canonicalRequestHash}";

            var kDate = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + _secretAccessKey), Encoding.UTF8.GetBytes(dateStamp));
            var kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(_region));
            var kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes("s3"));
            var kSigning = HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
            var expectedSig = Convert.ToHexString(HMACSHA256.HashData(kSigning, Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();

            return string.Equals(expectedSig, signature, StringComparison.Ordinal);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            try { _loopTask.Wait(1500); } catch { }
            _cts.Dispose();
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private static void AssertEq<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"期望 {expected}，实际 {actual}");
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ftc-sr0-test-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);
        public void Dispose()
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(Root, true);
            }
            catch { }
        }
    }
}
