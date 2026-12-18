using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FtcSwitcher.Release;

namespace FtcSwitcher.Tests;

internal static class ReleaseReadinessTests
{
    private const string ValidSampleSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("RELEASE_READINESS_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"RELEASE_READINESS_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        TestEditionFeatureMatrixThreeEditionsAndStripBoundaries();
        TestAssetDistributionGateRealRepositoryInventory();
        TestAssetDistributionGateSyntheticLicenseAndHashRules();
        TestExportBundleMetadataRedactionGate();
        TestPercentilesAndFourColumnTestCounts();
        TestDualMachineSignOffGate();
        TestDeterministicEnduranceSuiteAndReporting();
        TestVerifyReleaseReadinessScriptAstAndExecution();
    }

    // ==================== 1. EditionFeatureMatrix ====================

    private static void TestEditionFeatureMatrixThreeEditionsAndStripBoundaries()
    {
        // Default build without STORE_EDITION / PUBLIC_DISTRIBUTION symbols must match FullEdition.
        var compiled = EditionFeatureMatrix.Current;
        Assert(compiled.Edition == EditionFeatureMatrix.CompiledEdition, "编译期版本快照应与 CompiledEdition 一致");
        Assert(EditionFeatureMatrix.CompiledEdition == ReleaseEditionKind.FullEdition,
            $"默认未注入编译常量时应为 FullEdition，实际 {EditionFeatureMatrix.CompiledEdition}");
        Assert(!EditionFeatureMatrix.IsStoreEditionCompiled && !EditionFeatureMatrix.IsPublicDistributionCompiled,
            "默认构建不应启用 STORE_EDITION 或 PUBLIC_DISTRIBUTION");

        // Compile-time constants must agree with pure-function evaluator.
        Assert(EditionFeatureMatrix.AllowAccountSwitching == EditionFeatureMatrix.IsEnabled(FeatureModule.AccountSwitching),
            "AllowAccountSwitching 常量应与 IsEnabled 一致");
        Assert(EditionFeatureMatrix.AllowCredentialVault == EditionFeatureMatrix.IsEnabled(FeatureModule.CredentialVault),
            "AllowCredentialVault 常量应与 IsEnabled 一致");
        Assert(EditionFeatureMatrix.AllowMobileRemoteControl == EditionFeatureMatrix.IsEnabled(FeatureModule.MobileRemoteControl),
            "AllowMobileRemoteControl 常量应与 IsEnabled 一致");
        Assert(EditionFeatureMatrix.AllowCredentialCloudSync == EditionFeatureMatrix.IsEnabled(FeatureModule.CredentialCloudSync),
            "AllowCredentialCloudSync 常量应与 IsEnabled 一致");
        Assert(EditionFeatureMatrix.AllowEmbeddedUnverifiedPortraits == EditionFeatureMatrix.IsEnabled(FeatureModule.EmbeddedUnverifiedPortraits),
            "AllowEmbeddedUnverifiedPortraits 常量应与 IsEnabled 一致");

        var restricted = EditionFeatureMatrix.GetRestrictedModules();
        Assert(restricted.Count == 5
            && restricted.Contains(FeatureModule.AccountSwitching)
            && restricted.Contains(FeatureModule.CredentialVault)
            && restricted.Contains(FeatureModule.MobileRemoteControl)
            && restricted.Contains(FeatureModule.CredentialCloudSync)
            && restricted.Contains(FeatureModule.EmbeddedUnverifiedPortraits),
            "受限/待剥离模块清单必须精确包含 5 个指定高敏模块");

        FeatureModule[] cleanCoreModules =
        [
            FeatureModule.DesktopCompanion,
            FeatureModule.Stage3D,
            FeatureModule.Stage2D,
            FeatureModule.CreationForge,
            FeatureModule.LocalTools,
            FeatureModule.TrustedEventReadOnly,
            FeatureModule.LocalAssetImport
        ];

        // (a) FullEdition
        var full = EditionFeatureMatrix.Evaluate(EditionFlags.FullEdition);
        Assert(full.Edition == ReleaseEditionKind.FullEdition && full.AllowEmbeddedAuthSeeds, "FullEdition 判定异常");
        foreach (var m in restricted)
            Assert(full.IsEnabled(m), $"FullEdition 下应启用 {m}");
        foreach (var m in cleanCoreModules)
            Assert(full.IsEnabled(m), $"FullEdition 下应保留 {m}");

        // (b) PublicDistribution: strips unverified portraits & embedded auth seeds, preserves local import & core tools.
        var pub = EditionFeatureMatrix.Evaluate(EditionFlags.PublicDistribution);
        Assert(pub.Edition == ReleaseEditionKind.PublicDistribution && !pub.AllowEmbeddedAuthSeeds,
            "PublicDistribution 不得允许内置凭据种子");
        Assert(!pub.IsEnabled(FeatureModule.EmbeddedUnverifiedPortraits),
            "PublicDistribution 必须禁用 EmbeddedUnverifiedPortraits");
        Assert(pub.IsEnabled(FeatureModule.AccountSwitching)
            && pub.IsEnabled(FeatureModule.CredentialVault)
            && pub.IsEnabled(FeatureModule.MobileRemoteControl)
            && pub.IsEnabled(FeatureModule.CredentialCloudSync),
            "PublicDistribution 应保留公开工具版既有切号/保险箱/远控/云同步能力");
        foreach (var m in cleanCoreModules)
            Assert(pub.IsEnabled(m), $"PublicDistribution 下应保留 {m}");

        // (c) StoreEdition: ALL 5 restricted modules disabled; clean companion/stage/forge/local tools retained.
        var store = EditionFeatureMatrix.Evaluate(EditionFlags.StoreEdition);
        Assert(store.Edition == ReleaseEditionKind.StoreEdition && !store.AllowEmbeddedAuthSeeds,
            "StoreEdition 不得允许内置凭据种子");
        foreach (var m in restricted)
        {
            Assert(!store.IsEnabled(m) && store.DisabledModules.Contains(m),
                $"StoreEdition 下高敏模块 {m} 必须为 false");
        }
        foreach (var m in cleanCoreModules)
            Assert(store.IsEnabled(m), $"StoreEdition 下必须保留纯净能力 {m}");

        // (d) Combined StoreEdition | PublicDistribution -> strictest (StoreEdition) wins.
        var combined = EditionFeatureMatrix.Evaluate(EditionFlags.StoreEdition | EditionFlags.PublicDistribution);
        Assert(combined.Edition == ReleaseEditionKind.StoreEdition, "同时传入 StoreEdition 与 PublicDistribution 时应取最严格的 StoreEdition");
        foreach (var m in restricted)
            Assert(!combined.IsEnabled(m), $"组合标志下高敏模块 {m} 必须为 false");

        // (e) Store strip patterns
        var stripPatterns = EditionFeatureMatrix.GetStripFilePatternsForStoreEdition();
        Assert(stripPatterns.Count >= 20, $"商店版物理剥离清单过短：{stripPatterns.Count}");
        Assert(stripPatterns.Distinct(StringComparer.OrdinalIgnoreCase).Count() == stripPatterns.Count,
            "商店版剥离清单不得存在重复模式");
        Assert(stripPatterns.Contains("src/FtcSwitcher/Assets/AnimePortraits/*.jpg"), "应包含未核验肖像图包");
        Assert(stripPatterns.Contains("src/FtcSwitcher/EmbeddedAuth.json"), "应包含 EmbeddedAuth.json");
        Assert(stripPatterns.Contains("src/FtcSwitcher/Assets/MobileRemoteApp.html"), "应包含手机远控前端");
        Assert(stripPatterns.Contains("src/FtcSwitcher/Remote/**"), "应包含 Remote 目录");
        Assert(stripPatterns.Contains("src/FtcSwitcher/Sync/**"), "应包含 Sync 目录");

        foreach (var pattern in stripPatterns)
        {
            Assert(!Path.IsPathRooted(pattern) && !pattern.Contains('\\', StringComparison.Ordinal) && !pattern.Contains(':', StringComparison.Ordinal),
                $"剥离模式必须为正斜杠仓库相对路径：{pattern}");
            Assert(!pattern.StartsWith("src/FtcSwitcher/True3D/", StringComparison.OrdinalIgnoreCase)
                && !pattern.StartsWith("src/FtcSwitcher/Forge/", StringComparison.OrdinalIgnoreCase)
                && !pattern.StartsWith("src/FtcSwitcher/Release/", StringComparison.OrdinalIgnoreCase),
                $"商店版剥离清单不得误伤纯净舞台/工坊/发布门禁模块：{pattern}");
        }

        var byModule = EditionFeatureMatrix.GetStripFilePatternsByModule();
        foreach (var m in restricted)
            Assert(byModule.TryGetValue(m, out var list) && list.Count > 0, $"受限模块 {m} 缺少对应剥离文件模式");

        // (f) Source-level verification of #if STORE_EDITION compile-time constants
        string srcPath = P0FoundationTests.LocateRepoFile("src", "FtcSwitcher", "Release", "EditionFeatureMatrix.cs");
        string src = File.ReadAllText(srcPath);
        int storeStart = src.IndexOf("#if STORE_EDITION", StringComparison.Ordinal);
        int pubStart = src.IndexOf("#elif PUBLIC_DISTRIBUTION", storeStart, StringComparison.Ordinal);
        Assert(storeStart >= 0 && pubStart > storeStart, "EditionFeatureMatrix.cs 缺少 #if STORE_EDITION / #elif PUBLIC_DISTRIBUTION 分支");
        string storeBlock = src[storeStart..pubStart];
        string[] expectedFalseConsts =
        [
            "AllowAccountSwitching = false",
            "AllowCredentialVault = false",
            "AllowMobileRemoteControl = false",
            "AllowCredentialCloudSync = false",
            "AllowEmbeddedUnverifiedPortraits = false",
            "AllowEmbeddedAuthSeeds = false"
        ];
        foreach (var token in expectedFalseConsts)
            Assert(storeBlock.Contains(token, StringComparison.Ordinal), $"#if STORE_EDITION 分支必须包含 `{token}`");
    }

    // ==================== 2. AssetDistributionGate (Real Inventory) ====================

    private static void TestAssetDistributionGateRealRepositoryInventory()
    {
        string inventoryPath = P0FoundationTests.LocateRepoFile(
            "docs", "superpowers", "plans", "aether", "reports", "asset-license-inventory.md");
        string repoRoot = LocateRepoRoot(inventoryPath);

        string portraitsDir = Path.Combine(repoRoot, "src", "FtcSwitcher", "Assets", "AnimePortraits");
        string dawnDir = Path.Combine(repoRoot, "src", "FtcSwitcher", "Assets", "DawnArt");
        string modelsDir = Path.Combine(repoRoot, "assets", "models");

        var portraitsBefore = Directory.GetFiles(portraitsDir, "*.jpg").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var dawnBefore = Directory.GetFiles(dawnDir, "*.png").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var modelsBefore = Directory.GetFiles(modelsDir, "*.vrm").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert(portraitsBefore.Length == 56, $"仓库本地肖像应为 56 张，实际 {portraitsBefore.Length}");
        Assert(dawnBefore.Length == 6, $"仓库本地原画应为 6 张，实际 {dawnBefore.Length}");
        Assert(modelsBefore.Length == 3, $"仓库本地 VRM 应为 3 个，实际 {modelsBefore.Length}");

        var report = AssetDistributionGate.EvaluateInventoryFile(inventoryPath, repoRoot, verifyHashesOnDisk: true);
        Assert(report.TotalEntries == 65, $"asset-license-inventory.md 应解析出 65 条资产，实际 {report.TotalEntries}");
        Assert(report.DiskHashesVerified, "应已执行磁盘只读 SHA-256 核验");
        Assert(report.AllowedCount == 0 && report.BlockedCount == 65,
            $"当前清单缺少来源链接或待核，公开包放行数应为 0 / 拦截 65，实际 {report.AllowedCount} / {report.BlockedCount}");

        // 56 AnimePortraits blocked (PendingReview + LocalOnly), local copy preserved
        var portraitVerdicts = report.Verdicts
            .Where(v => v.Entry.RelativePath.StartsWith("src/FtcSwitcher/Assets/AnimePortraits/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert(portraitVerdicts.Length == 56, $"肖像拦截数应为 56，实际 {portraitVerdicts.Length}");
        foreach (var v in portraitVerdicts)
        {
            Assert(v.Decision == AssetDistributionDecision.BlockedFromPublicPackage, $"肖像 {v.Entry.RelativePath} 必须被拦截");
            Assert(v.BlockReasons.HasFlag(AssetBlockReason.PendingReview) && v.BlockReasons.HasFlag(AssetBlockReason.LocalOnly),
                $"肖像 {v.Entry.RelativePath} 应标 PendingReview | LocalOnly，实际 {v.BlockReasons}");
            Assert(v.HashVerified, $"肖像 {v.Entry.RelativePath} 磁盘 SHA-256 应与清单一致");
            Assert(v.PreserveLocalCopy, "绝不能标记删除本地肖像");
        }

        // 6 DawnArt blocked (PendingReview)
        var dawnVerdicts = report.Verdicts
            .Where(v => v.Entry.RelativePath.StartsWith("src/FtcSwitcher/Assets/DawnArt/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert(dawnVerdicts.Length == 6, $"原画条目数应为 6，实际 {dawnVerdicts.Length}");
        foreach (var v in dawnVerdicts)
        {
            Assert(v.Decision == AssetDistributionDecision.BlockedFromPublicPackage, $"原画 {v.Entry.RelativePath} 必须被拦截");
            Assert(v.BlockReasons.HasFlag(AssetBlockReason.PendingReview), $"原画 {v.Entry.RelativePath} 应标 PendingReview");
            Assert(v.HashVerified, $"原画 {v.Entry.RelativePath} 磁盘 SHA-256 应与清单一致");
        }

        // 3 CC0 VRM models recognized as permissive CC0 pending official source link
        var vrmVerdicts = report.Verdicts
            .Where(v => v.Entry.RelativePath.StartsWith("assets/models/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert(vrmVerdicts.Length == 3, $"VRM 模型条目数应为 3，实际 {vrmVerdicts.Length}");
        foreach (var v in vrmVerdicts)
        {
            Assert(v.IsPermissiveLicense, $"VRM {v.Entry.RelativePath} 应识别为 CC0 宽松许可");
            Assert(v.NeedsSourceLink && v.BlockReasons == AssetBlockReason.MissingSourceLink,
                $"VRM {v.Entry.RelativePath} 应精确识别为仅缺官方来源链接（MissingSourceLink），实际 {v.BlockReasons}");
            Assert(v.Decision == AssetDistributionDecision.BlockedFromPublicPackage,
                $"缺少官方来源链接前，VRM {v.Entry.RelativePath} 暂不进入公开包");
            Assert(v.HashVerified, $"VRM {v.Entry.RelativePath} 磁盘 SHA-256 应与清单一致");
        }

        // Ensure zero local files were deleted or added
        var portraitsAfter = Directory.GetFiles(portraitsDir, "*.jpg").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var dawnAfter = Directory.GetFiles(dawnDir, "*.png").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var modelsAfter = Directory.GetFiles(modelsDir, "*.vrm").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert(portraitsBefore.SequenceEqual(portraitsAfter, StringComparer.OrdinalIgnoreCase), "评估不得删改本地肖像");
        Assert(dawnBefore.SequenceEqual(dawnAfter, StringComparer.OrdinalIgnoreCase), "评估不得删改本地原画");
        Assert(modelsBefore.SequenceEqual(modelsAfter, StringComparer.OrdinalIgnoreCase), "评估不得删改本地 VRM");
    }

    // ==================== 3. AssetDistributionGate (Synthetic Rules) ====================

    private static void TestAssetDistributionGateSyntheticLicenseAndHashRules()
    {
        // CC BY-NC must ALWAYS be blocked even with URL, hash, and "允许随包" wording
        var ccByNc = new AssetInventoryEntry(1, "Test", "assets/motions/dance.vrma", 1024, ValidSampleSha256,
            "CC BY-NC 4.0", "允许随包", "https://example.org/motions/dance");
        var ncVerdict = AssetDistributionGate.EvaluateEntry(ccByNc, hashVerifiedOnDisk: true);
        Assert(ncVerdict.Decision == AssetDistributionDecision.BlockedFromPublicPackage
            && ncVerdict.BlockReasons.HasFlag(AssetBlockReason.NonCommercialLicense)
            && !ncVerdict.IsPermissiveLicense,
            $"CC BY-NC 资产必须被拦截，实际 {ncVerdict.Decision} / {ncVerdict.BlockReasons}");

        // Mixamo must ALWAYS be blocked
        var mixamo = new AssetInventoryEntry(2, "Test", "assets/motions/walk.fbx", 2048, ValidSampleSha256,
            "Mixamo", "允许随包", "https://example.org/mixamo");
        var mixVerdict = AssetDistributionGate.EvaluateEntry(mixamo, hashVerifiedOnDisk: true);
        Assert(!mixVerdict.IncludeInPublicPackage && mixVerdict.BlockReasons.HasFlag(AssetBlockReason.NonCommercialLicense),
            "Mixamo 资产必须被拦截");

        // CC0 with official URL + verified SHA-256 + explicit allow -> AllowedInPublicPackage
        var approved = new AssetInventoryEntry(3, "Test", "assets/models/Sendagaya_Shibu.vrm", 7582220, ValidSampleSha256,
            "CC0-1.0", "允许随包", "https://github.com/vrm-c/vrm-specification/releases");
        var okVerdict = AssetDistributionGate.EvaluateEntry(approved, hashVerifiedOnDisk: true);
        Assert(okVerdict.Decision == AssetDistributionDecision.AllowedInPublicPackage
            && okVerdict.BlockReasons == AssetBlockReason.None
            && okVerdict.HashVerified
            && !okVerdict.NeedsSourceLink,
            $"具备 CC0 + 官方来源链接 + 已核验哈希的资产应放行，实际 {okVerdict.ReasonSummary}");

        // Same entry with disk hash mismatch -> Blocked
        var mismatch = AssetDistributionGate.EvaluateEntry(approved, hashVerifiedOnDisk: false);
        Assert(!mismatch.IncludeInPublicPackage && mismatch.BlockReasons.HasFlag(AssetBlockReason.HashMismatch),
            "哈希不匹配必须拦截");

        // Malformed hash -> Blocked
        var badHash = approved with { Sha256 = "not-a-sha256" };
        var badHashVerdict = AssetDistributionGate.EvaluateEntry(badHash, hashVerifiedOnDisk: null);
        Assert(!badHashVerdict.IncludeInPublicPackage && badHashVerdict.BlockReasons.HasFlag(AssetBlockReason.InvalidOrMissingHash),
            "非法 SHA-256 必须拦截");

        // CC BY 4.0 (non-NC) with inline URL in 7-column markdown -> Allowed
        string md = """
            ## 2　已核验资产
            | # | 相对路径 | 字节数 | SHA-256 | 许可标注 | 随包决策 | 来源链接 |
            |---:|---|---:|---|---|---|---|
            | 1 | `assets/sfx/chime.wav` | 4096 | `0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef` | CC BY 4.0 | 允许再分发 | `https://example.org/sfx/chime` |
            | 2 | `../escape.vrm` | 100 | `0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef` | CC0 | 允许随包 | `https://example.org/escape` |
            """;
        var parsed = AssetDistributionGate.ParseInventoryMarkdown(md);
        Assert(parsed.Count == 2, $"应解析 2 条 7 列表格行，实际 {parsed.Count}");
        var rep = AssetDistributionGate.EvaluateInventory(parsed);
        Assert(rep.AllowedCount == 1 && rep.Verdicts[0].IncludeInPublicPackage, "CC BY 4.0 + 来源链接 + 哈希应放行");
        Assert(!rep.Verdicts[1].IncludeInPublicPackage && rep.Verdicts[1].BlockReasons.HasFlag(AssetBlockReason.UnsafeOrAbsolutePath),
            "越界路径 ../escape.vrm 必须拦截");
    }

    // ==================== 4. Export Bundle Metadata Redaction Gate ====================

    private static void TestExportBundleMetadataRedactionGate()
    {
        string cleanManifest = """
            {
              "schema": "ftcskill/v2",
              "workId": "dawn_r",
              "title": "一羽破晓",
              "version": "1.0.0",
              "author": "dawn-studio",
              "license": "CC0-1.0",
              "licenseUrl": "https://creativecommons.org/publicdomain/zero/1.0/",
              "assets": [
                { "path": "models/dawn.vrm", "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef" },
                { "path": "audio/impact.wav", "sha256": "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210" }
              ]
            }
            """;
        string[] cleanFiles = ["manifest.json", "models/dawn.vrm", "audio/impact.wav", "covers/dawn.png"];
        var cleanRes = AssetDistributionGate.ValidateExportBundleMetadata(cleanManifest, cleanFiles, ["CANARY-SECRET-42"]);
        Assert(cleanRes.IsValid && cleanRes.Violations.Count == 0,
            $"干净发行清单应通过，实际违规：{string.Join(" | ", cleanRes.Violations.Select(v => v.Message))}");

        // Account markers
        AssertViolation("""{"account_id":"acc-demo-1","note":"contact demo.user@example.com"}""", null, ExportViolationKind.AccountMarker, "账号字段/邮箱");

        // Personal memory
        AssertViolation("""{"note":"<!-- FTC-SWITCHER-PERSONAL-MEMORY:START -->"}""", ["memory/memories.json", "GEMINI.md"],
            ExportViolationKind.PersonalMemory, "个人记忆");

        // Credentials
        string fakeJwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJkZW1vMTIzNDUifQ.signaturePlaceholder12345";
        AssertViolation($$"""{"refresh_token":"demo-rt","payload":"{{fakeJwt}}"}""", ["auth.json", "vault/seed.bin", "EmbeddedAuth.json"],
            ExportViolationKind.Credential, "凭据/令牌");

        // Device calibration file
        AssertViolation(cleanManifest, ["stage-calibration.json"], ExportViolationKind.ForbiddenFile, "本机校准文件");

        // Raw recordings
        AssertViolation("""{"rawRecording":"clip.mp4"}""", ["captures/screen_rec.mp4", "raw.mkv", "audio/mic_capture.wav"],
            ExportViolationKind.RawRecording, "原始录像/录音");

        // Absolute paths: Windows drive, UNC, Unix /home/ and /Users/ (all synthetic)
        string winPath = "D:" + "\\" + "DemoWork" + "\\" + "model.vrm";
        string uncPath = "\\\\" + "sample-server" + "\\" + "share" + "\\" + "model.vrm";
        AssertViolation(JsonSerializer.Serialize(new { src = winPath }), null, ExportViolationKind.AbsolutePath, "Windows 盘符路径");
        AssertViolation(JsonSerializer.Serialize(new { src = uncPath }), null, ExportViolationKind.AbsolutePath, "UNC 路径");
        AssertViolation("""{"src":"/home/demo-user/work/model.vrm"}""", null, ExportViolationKind.AbsolutePath, "Unix /home/ 路径");
        AssertViolation("""{"src":"/Users/demo-user/work/model.vrm"}""", null, ExportViolationKind.AbsolutePath, "Unix /Users/ 路径");
        AssertViolation(cleanManifest, ["/home/demo-user/leak.png"], ExportViolationKind.AbsolutePath, "文件列表绝对路径");

        // Canary token hit
        var canaryRes = AssetDistributionGate.ValidateExportBundleMetadata("""{"title":"CANARY-SECRET-42"}""", null, ["canary-secret-42"]);
        Assert(!canaryRes.IsValid && canaryRes.Violations.Any(v => v.Kind == ExportViolationKind.CanaryHit), "金丝雀反查标记应命中拦截");

        // Malformed JSON still flags invalid JSON and embedded escaped path
        var badJson = "{\"src\":\"C:\\\\DemoUser\\\\x.png\"";
        var badJsonRes = AssetDistributionGate.ValidateExportBundleMetadata(badJson);
        Assert(!badJsonRes.IsValid
            && badJsonRes.Violations.Any(v => v.Kind == ExportViolationKind.InvalidManifestJson)
            && badJsonRes.Violations.Any(v => v.Kind == ExportViolationKind.AbsolutePath),
            "非法 JSON 应同时报告解析失败与其中残留的绝对路径");
    }

    private static void AssertViolation(string? manifest, IEnumerable<string>? files, ExportViolationKind expectedKind, string label)
    {
        var res = AssetDistributionGate.ValidateExportBundleMetadata(manifest, files);
        Assert(!res.IsValid && res.Violations.Any(v => v.Kind == expectedKind),
            $"导出包门禁应拦截 {label}（期望 {expectedKind}），实际：[{string.Join(", ", res.Violations.Select(v => v.Kind))}]");
    }

    // ==================== 5. Percentiles & Four-Column Test Counts ====================

    private static void TestPercentilesAndFourColumnTestCounts()
    {
        var empty = AetherAcceptanceBenchmark.ComputePercentiles(Array.Empty<double>());
        Assert(!empty.HasSamples && empty.Count == 0 && empty.Max == 0, "空样本分位数应返回 Empty");

        var single = AetherAcceptanceBenchmark.ComputePercentiles([12.5]);
        Assert(single.HasSamples && single.P50 == 12.5 && single.P95 == 12.5 && single.P99 == 12.5 && single.Max == 12.5,
            "单样本分位数应全部等于该样本");

        var reversed = Enumerable.Range(1, 100).Reverse().Select(i => (double)i).ToArray();
        var stats = AetherAcceptanceBenchmark.ComputePercentiles(reversed);
        Assert(reversed[0] == 100.0 && reversed[^1] == 1.0, "ComputePercentiles 不得原地修改调用方数组");
        Assert(stats.Count == 100 && stats.Min == 1.0 && stats.P50 == 50.0 && stats.P95 == 95.0 && stats.P99 == 99.0 && stats.Max == 100.0,
            $"1..100 分位数不正确：{stats}");

        // Strict four-column separation: Skipped NEVER merged into Passed
        var counts = new TestOutcomeCounts(passed: 90, failed: 1, skipped: 1, notRun: 0);
        Assert(counts.Passed == 90 && counts.Failed == 1 && counts.Skipped == 1 && counts.NotRun == 0, "四分列计数不匹配");
        Assert(counts.Total == 92 && counts.Executed == 91 && counts.HasFailures && !counts.AllPassedStrict, "四分列汇总异常");
        Assert(counts.FormatSummary() == "90 通过 / 1 失败 / 1 跳过 / 0 未执行", $"格式化摘要不匹配：{counts.FormatSummary()}");

        var withSkipped = new TestOutcomeCounts(passed: 10, failed: 0, skipped: 2, notRun: 0);
        Assert(withSkipped.Passed == 10 && !withSkipped.AllPassedStrict && !withSkipped.HasFailures,
            "存在 Skipped 时不得混入 Passed 或判定 AllPassedStrict");

        var strictOk = new TestOutcomeCounts(passed: 10, failed: 0, skipped: 0, notRun: 0);
        Assert(strictOk.AllPassedStrict, "全通过且零跳过/未执行应为 AllPassedStrict");

        bool threw = false;
        try { _ = new TestOutcomeCounts(1, -1, 0, 0); }
        catch (ArgumentOutOfRangeException) { threw = true; }
        Assert(threw, "负数测试计数应抛出 ArgumentOutOfRangeException");
    }

    // ==================== 6. Dual-Machine Sign-Off Gate ====================

    private static void TestDualMachineSignOffGate()
    {
        var okCounts = new TestOutcomeCounts(92, 0, 0, 0);
        var homeOk = new MachineAcceptanceReport(
            MachineRole.Home, "家用机", "RTX 5070 Ti 16GB",
            "Win11 / RTX 5070 Ti 16GB / 2560x1440 @ 240 Hz",
            MachineVerificationStatus.Passed, okCounts,
            IsSoftwareRendering: false, IsRealHardwareEvidence: true,
            AverageVisibleFps: 238.74, PrivateWorkingSetP95MiB: 199.87);

        // Home only, Office missing -> ineligible + 待回公司补测
        var homeOnly = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(homeOk, null);
        Assert(!homeOnly.DualMachineSignOffEligible && homeOnly.HomePassed && !homeOnly.OfficePassed,
            "仅家用机结果不得宣称双机达标");
        Assert(homeOnly.OfficeStatusLabel == AetherAcceptanceBenchmark.OfficePendingRetestLabel,
            $"缺失公司机报告时应标 `待回公司补测`，实际 `{homeOnly.OfficeStatusLabel}`");
        Assert(homeOnly.Summary.Contains(AetherAcceptanceBenchmark.OfficePendingRetestLabel, StringComparison.Ordinal)
            && homeOnly.BlockingReasons.Count > 0,
            "单机签收摘要应明确标注待回公司补测及阻断原因");

        // Home passed, Office PendingRetest -> ineligible
        var officePending = new MachineAcceptanceReport(
            MachineRole.Office, "公司机", "GT 730 4 GiB",
            "i5-12400F / GT 730 4 GiB / 1920x1080 @ 99 Hz",
            MachineVerificationStatus.PendingRetest, new TestOutcomeCounts(0, 0, 0, 92));
        var pendingRes = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff([homeOk, officePending]);
        Assert(!pendingRes.DualMachineSignOffEligible && pendingRes.OfficeStatusLabel == "待回公司补测",
            "公司机待回公司补测时禁止双机签收");

        // Office software rendering -> ineligible
        var officeSw = officePending with { Status = MachineVerificationStatus.Passed, IsSoftwareRendering = true, TestCounts = okCounts };
        var swRes = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(homeOk, officeSw);
        Assert(!swRes.DualMachineSignOffEligible, "软渲染样本不得替代硬件签收");

        // Office synthetic (non-real hardware) -> ineligible
        var officeSynth = officePending with { Status = MachineVerificationStatus.Passed, IsRealHardwareEvidence = false, TestCounts = okCounts };
        var synthRes = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(homeOk, officeSynth);
        Assert(!synthRes.DualMachineSignOffEligible, "人工注入非真机样本不得替代真机签收");

        // Home missing, Office passed -> ineligible
        var officeOk = officePending with { Status = MachineVerificationStatus.Passed, TestCounts = okCounts };
        var officeOnly = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(null, officeOk);
        Assert(!officeOnly.DualMachineSignOffEligible && !officeOnly.HomePassed && officeOnly.OfficePassed,
            "缺少家用机报告时不得宣称双机达标");

        // Home has a failure -> ineligible
        var homeFail = homeOk with { TestCounts = new TestOutcomeCounts(90, 1, 1, 0) };
        Assert(!AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(homeFail, officeOk).DualMachineSignOffEligible,
            "存在失败项时不得宣称双机达标");

        // Both real hardware passed, zero failures/notRun -> eligible
        var bothOk = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(homeOk, officeOk);
        Assert(bothOk.DualMachineSignOffEligible && bothOk.HomePassed && bothOk.OfficePassed && bothOk.BlockingReasons.Count == 0,
            "双机均以真机硬件通过时应满足双机签收");
    }

    // ==================== 7. 50-Round Deterministic Endurance & Reporting ====================

    private static void TestDeterministicEnduranceSuiteAndReporting()
    {
        var endurance = AetherAcceptanceBenchmark.RunDeterministicEnduranceSuite(warmupRounds: 5, measuredRounds: 50);
        Assert(endurance.EndurancePassed,
            $"50 轮耐久确定性基准未通过：{string.Join("；", endurance.FailureReasons)}");

        Assert(endurance.WarmupRounds == 5 && endurance.MeasuredRounds == 50, "预热/实测轮次不匹配");
        Assert(endurance.TimelineFrameCount == 312, $"《一羽破晓》60fps 帧数应为 312，实际 {endurance.TimelineFrameCount}");
        Assert(endurance.TimelineDurationUs == 5_200_000L && endurance.TimelineImpactUs == 2_920_000L,
            "《一羽破晓》总时长或 2.92s 命中点不正确");
        Assert(endurance.TimelineImpactDispatchedFrame is >= 175 and <= 176,
            $"2.92s 命中帧应落在 175..176，实际 {endurance.TimelineImpactDispatchedFrame}");
        Assert(endurance.TimelineFrameDigestSha256.Length == 64 && endurance.TimelineDigestMismatches == 0 && endurance.TimelineDuplicateEvents == 0,
            "50 轮时间轴确定性摘要应完全一致且零重复事件");

        Assert(endurance.MotionRoundsCompleted == 50 && endurance.MotionPopCount == 0 && endurance.MotionStateDriftCount == 0,
            $"动作状态机 50 轮应零突变零漂移（pop={endurance.MotionPopCount}, drift={endurance.MotionStateDriftCount}, maxTransPop={endurance.MotionMaxTransitionPopRad}, maxFrameJ={endurance.MotionMaxFrameJointDeltaRad}）");
        Assert(endurance.MotionMaxTransitionPopRad < 1e-4f,
            $"瞬时切换突变过大：{endurance.MotionMaxTransitionPopRad}");

        Assert(endurance.GovernorDowngradeCount == 50
            && endurance.GovernorTrialUpgradeCount == 100
            && endurance.GovernorEmergencyReliefCount == 50
            && endurance.GovernorUnexpectedDecisionCount == 0,
            $"质量控制器 50 轮决策计数异常：down={endurance.GovernorDowngradeCount}, up={endurance.GovernorTrialUpgradeCount}, emerg={endurance.GovernorEmergencyReliefCount}, unexp={endurance.GovernorUnexpectedDecisionCount}");
        Assert(endurance.GovernorHistoryCount <= endurance.GovernorMaxHistoryEntries
            && endurance.GovernorMaxObservedHistoryCount <= endurance.GovernorMaxHistoryEntries
            && endurance.GovernorHistoryLeakCount == 0,
            $"质量控制器历史泄露：{endurance.GovernorMaxObservedHistoryCount} > {endurance.GovernorMaxHistoryEntries}");

        Assert(endurance.CancelLatencyMs.Count == 50
            && endurance.CancelLatencyMs.P95 <= 50.0
            && endurance.AllCancelledStoppedAudio
            && !string.IsNullOrWhiteSpace(endurance.CancelMeasurementOrigin),
            $"取消延迟基准异常：P95={endurance.CancelLatencyMs.P95:F3} ms, count={endurance.CancelLatencyMs.Count}");

        // Cross-run determinism check: second short run must produce identical 312-frame digest
        var endurance2 = AetherAcceptanceBenchmark.RunDeterministicEnduranceSuite(warmupRounds: 1, measuredRounds: 3);
        Assert(endurance2.TimelineFrameDigestSha256 == endurance.TimelineFrameDigestSha256,
            "跨次运行的《一羽破晓》确定性摘要必须完全一致");

        // Markdown 8-column header & row alignment (03 §5)
        string header = AetherAcceptanceBenchmark.FormatMarkdownTableHeader();
        string[] headerLines = header.Split('\n');
        Assert(headerLines.Length == 2, "Markdown 表头应为 2 行（列名 + 分隔线）");
        Assert(CountUnescapedMarkdownColumns(headerLines[0]) == 8 && CountUnescapedMarkdownColumns(headerLines[1]) == 8,
            "Markdown 表头必须严格为 8 列");

        var doc03Path = P0FoundationTests.LocateRepoFile("docs", "superpowers", "plans", "aether", "03-原型验证与发布验收.md");
        var doc03 = File.ReadAllText(doc03Path);
        Assert(doc03.Contains(headerLines[0], StringComparison.Ordinal),
            $"生成的 Markdown 表头与 03 §5 不一致：{headerLines[0]}");

        var homeRep = new MachineAcceptanceReport(
            MachineRole.Home, "家用机", "RTX 5070 Ti 16GB",
            "digest | multiline\nRTX 5070 Ti",
            MachineVerificationStatus.Passed, new TestOutcomeCounts(92, 0, 1, 0),
            CancelLatencyMs: endurance.CancelLatencyMs);
        var signOff = AetherAcceptanceBenchmark.EvaluateDualMachineSignOff(homeRep, null);
        var row = AetherAcceptanceBenchmark.BuildAcceptanceRow("`v3.4.0` / W3-6", "基准 | 耐久", homeRep, signOff);
        string formattedRow = AetherAcceptanceBenchmark.FormatMarkdownAcceptanceRow(row);
        Assert(!formattedRow.Contains('\n', StringComparison.Ordinal) && !formattedRow.Contains('\r', StringComparison.Ordinal),
            "Markdown 验收行不得包含换行符");
        Assert(CountUnescapedMarkdownColumns(formattedRow) == 8,
            $"Markdown 验收行必须严格为 8 列（含管道转义后），实际 {CountUnescapedMarkdownColumns(formattedRow)}：{formattedRow}");

        var report = new AcceptanceBenchmarkReport(
            "v3.4.0 / W3-6",
            "2026-12-18T00:00:00Z",
            new TestOutcomeCounts(92, 0, 1, 0),
            signOff,
            endurance,
            [row]);
        string json = AetherAcceptanceBenchmark.ToJsonSummary(report);
        using var doc = JsonDocument.Parse(json);
        Assert(doc.RootElement.GetProperty("dualMachineSignOff").GetProperty("dualMachineSignOffEligible").GetBoolean() == false,
            "JSON 摘要中 dualMachineSignOffEligible 应为 false");
        Assert(doc.RootElement.GetProperty("endurance").GetProperty("timelineFrameCount").GetInt32() == 312,
            "JSON 摘要中 timelineFrameCount 应为 312");
        Assert(doc.RootElement.GetProperty("testCounts").GetProperty("skipped").GetInt32() == 1,
            "JSON 摘要中 skipped 应独立分列为 1");
    }

    // ==================== 8. Verify-ReleaseReadiness.ps1 AST & Execution ====================

    private static void TestVerifyReleaseReadinessScriptAstAndExecution()
    {
        string scriptPath = P0FoundationTests.LocateRepoFile("scripts", "Verify-ReleaseReadiness.ps1");
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-release-gate-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // (a) PowerShell AST syntax parse check (zero parse errors)
            var astPsi = new ProcessStartInfo("powershell")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            astPsi.Environment["FTC_AST_TARGET"] = scriptPath;
            astPsi.ArgumentList.Add("-NoProfile");
            astPsi.ArgumentList.Add("-ExecutionPolicy");
            astPsi.ArgumentList.Add("Bypass");
            astPsi.ArgumentList.Add("-Command");
            astPsi.ArgumentList.Add(
                "$t=$null; $e=$null; " +
                "[void][System.Management.Automation.Language.Parser]::ParseFile($env:FTC_AST_TARGET,[ref]$t,[ref]$e); " +
                "if ($e.Count -gt 0) { $e | ForEach-Object { Write-Error $_.Message }; exit 2 }; " +
                "Write-Output 'AST_OK'");
            var (astExit, astOut, astErr) = RunProcess(astPsi);
            Assert(astExit == 0 && astOut.Contains("AST_OK", StringComparison.Ordinal),
                $"Verify-ReleaseReadiness.ps1 AST 语法校验失败（exit={astExit}）：{astErr} {astOut}");

            // (b) Execute script with JSON report output
            string jsonReport = Path.Combine(tempDir, "readiness.json");
            var runJsonPsi = BuildScriptPsi(scriptPath, jsonReport);
            var (jsonExit, jsonOut, jsonErr) = RunProcess(runJsonPsi);
            Assert(jsonExit == 0, $"Verify-ReleaseReadiness.ps1 实跑失败（exit={jsonExit}）：{jsonOut}\n{jsonErr}");
            Assert(File.Exists(jsonReport), "应写出 JSON 体检报告");

            string jsonText = File.ReadAllText(jsonReport);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                Assert(!jsonText.Contains(userProfile, StringComparison.OrdinalIgnoreCase)
                    && !jsonText.Contains(userProfile.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase),
                    "生成的 JSON 体检报告不得泄露本机用户目录路径");
            }

            using (var doc = JsonDocument.Parse(jsonText))
            {
                Assert(doc.RootElement.GetProperty("allPassed").GetBoolean(), "JSON 报告 allPassed 应为 true");
                Assert(doc.RootElement.GetProperty("readOnly").GetBoolean(), "JSON 报告 readOnly 应为 true");
                Assert(doc.RootElement.GetProperty("counts").GetProperty("failed").GetInt32() == 0, "JSON 报告失败数应为 0");
                var checks = doc.RootElement.GetProperty("checks");
                Assert(checks.GetArrayLength() >= 6, $"应至少包含 6 项发布体检，实际 {checks.GetArrayLength()}");
            }

            // (c) Execute script with Markdown report output
            string mdReport = Path.Combine(tempDir, "readiness.md");
            var (mdExit, mdOut, mdErr) = RunProcess(BuildScriptPsi(scriptPath, mdReport));
            Assert(mdExit == 0 && File.Exists(mdReport), $"Verify-ReleaseReadiness.ps1 Markdown 报告失败（exit={mdExit}）：{mdOut}\n{mdErr}");
            string mdText = File.ReadAllText(mdReport);
            Assert(mdText.Contains("nuget-zero-main", StringComparison.Ordinal)
                && mdText.Contains("no-cross-process-injection", StringComparison.Ordinal)
                && mdText.Contains("edition-feature-matrix-boundaries", StringComparison.Ordinal),
                "Markdown 体检报告缺少关键检查项");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore temp cleanup errors */ }
        }
    }

    private static ProcessStartInfo BuildScriptPsi(string scriptPath, string? reportPath)
    {
        var psi = new ProcessStartInfo("powershell")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        if (!string.IsNullOrEmpty(reportPath))
        {
            psi.ArgumentList.Add("-ReportPath");
            psi.ArgumentList.Add(reportPath);
        }
        return psi;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(ProcessStartInfo psi)
    {
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 powershell 进程");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException("powershell 执行超时（>30s）");
        }
        return (proc.ExitCode, stdout, stderr);
    }

    private static int CountUnescapedMarkdownColumns(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal)) trimmed = trimmed[..^1];
        var parts = Regex.Split(trimmed, @"(?<!\\)\|");
        return parts.Length;
    }

    private static string LocateRepoRoot(string inventoryFilePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(inventoryFilePath)!);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "FtcSwitcher", "FtcSwitcher.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("无法从清单路径反推仓库根目录");
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }
}
