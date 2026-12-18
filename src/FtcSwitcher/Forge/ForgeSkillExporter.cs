using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Forge;

internal enum AssetLicenseStatus
{
    PendingReview = 0,
    LocalOnly = 1,
    ApprovedForRedistribution = 2,
    Rejected = 3
}

internal enum AssetAuditStatus
{
    Pending = 0,
    Passed = 1,
    Failed = 2
}

/// <summary>
/// Five separate usage rights audited per asset (02-角色与演出制作规范 §6):
/// local use, modification, recorded video output, raw file redistribution, and commercial use.
/// </summary>
internal sealed record AssetUsageRights(
    bool AllowLocalUse = true,
    bool AllowModification = false,
    bool AllowRecordedVideoOutput = false,
    bool AllowRawRedistribution = false,
    bool AllowCommercialUse = false);

internal sealed record ForgeAssetProcessingRecord(
    string OriginalSha256,
    string? ToolVersion = null,
    string? Parameters = null,
    string? DerivedVersion = null,
    string? Reviewer = null,
    string? ReviewDate = null);

internal sealed record ForgePackageAssetInput(
    string AssetId,
    string? PackagePath,
    byte[]? ContentBytes,
    string SourceOrigin,
    string? SourceProof = null,
    string? LicenseSpdxOrId = null,
    AssetLicenseStatus LicenseStatus = AssetLicenseStatus.PendingReview,
    bool AllowRedistribution = false,
    AssetUsageRights? UsageRights = null,
    AssetAuditStatus FormatCompatibilityStatus = AssetAuditStatus.Pending,
    AssetAuditStatus QualityAcceptanceStatus = AssetAuditStatus.Pending,
    ForgeAssetProcessingRecord? ProcessingRecord = null,
    int AssetVersion = 1,
    string? Anchor = null,
    string? FallbackAssetRef = null,
    bool IsReferenceOnly = false,
    string? ApprovedReplacementRef = null);

internal sealed record ForgeBinaryAttachment(
    string PackagePath,
    byte[] ContentBytes);

/// <summary>
/// Redaction canary profile for 02-角色与演出制作规范 §6 reverse-checking:
/// fictional account markers, usernames, local paths, and machine profile path.
/// </summary>
internal sealed record ForgeRedactionCanaryProfile(
    IReadOnlyList<string>? CanaryAccountTokens = null,
    IReadOnlyList<string>? CanaryUsernames = null,
    IReadOnlyList<string>? CanaryPaths = null,
    IReadOnlyList<string>? ExtraForbiddenTokens = null,
    bool IncludeLocalProfilePathCanary = true)
{
    public static ForgeRedactionCanaryProfile Default { get; } = new();

    public IReadOnlyList<string> BuildEffectiveCanaryTokens()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IReadOnlyList<string>? list)
        {
            if (list is null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (!string.IsNullOrWhiteSpace(item))
                    set.Add(item.Trim());
            }
        }

        AddRange(CanaryAccountTokens);
        AddRange(CanaryUsernames);
        AddRange(CanaryPaths);
        AddRange(ExtraForbiddenTokens);

        if (IncludeLocalProfilePathCanary)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                set.Add(profile);
                set.Add(profile.Replace('\\', '/'));
            }
        }

        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

internal enum ForgeExportBlockCode
{
    None = 0,
    MissingLicenseEvidence = 1,
    UnauthorizedRedistribution = 2,
    AuditIncomplete = 3,
    MissingAssetReference = 4,
    SensitiveDataLeak = 5,
    AbsolutePathDetected = 6,
    ExternalUrlDetected = 7,
    ScriptContentDetected = 8,
    ForbiddenPrivateFile = 9,
    UnsafeEntryPath = 10,
    DuplicatePackageEntry = 11,
    BudgetExceeded = 12,
    TimelineInvalid = 13,
    PackageValidationFailed = 14
}

internal sealed record ForgeExportBlockReason(
    ForgeExportBlockCode Code,
    string Target,
    string Message,
    SkillPackageErrorCode? ValidatorErrorCode = null);

internal sealed record ForgeManifestAssetAuditRecord(
    string AssetId,
    int AssetVersion,
    string? PackagePath,
    string? Sha256,
    string? OriginalSha256,
    string SourceOrigin,
    string? SourceProof,
    string? LicenseSpdxOrId,
    AssetLicenseStatus LicenseStatus,
    bool AllowRedistribution,
    AssetUsageRights UsageRights,
    AssetAuditStatus FormatCompatibilityStatus,
    AssetAuditStatus QualityAcceptanceStatus,
    string? Anchor,
    string? FallbackAssetRef,
    ForgeAssetProcessingRecord? ProcessingRecord,
    bool IsReferenceOnly,
    string? ApprovedReplacementRef,
    string PublishDecision);

internal sealed record ForgeExportRequest(
    NineTrackWork Work,
    int ProjectVersion = 1,
    IReadOnlyList<ForgePackageAssetInput>? Assets = null,
    ForgeBinaryAttachment? CoverImage = null,
    ForgeBinaryAttachment? ThumbnailImage = null,
    IReadOnlyList<ForgeBinaryAttachment>? ExtraAttachments = null,
    IReadOnlyDictionary<string, string>? Metadata = null,
    IReadOnlyList<string>? ExportLogs = null,
    ForgeRedactionCanaryProfile? CanaryProfile = null,
    SkillPackageValidationOptions? ValidationOptions = null,
    bool RequirePassedFormatAndQualityAudit = true);

internal sealed record ForgeExportResult(
    bool Success,
    byte[]? PackageBytes,
    string? PackageSha256,
    string? Ftcs2Code,
    string? ManifestJson,
    string? OutputFilePath,
    IReadOnlyList<ForgeManifestAssetAuditRecord> AuditedAssets,
    IReadOnlyDictionary<string, string> Checksums,
    ForgeDowngradePreview DowngradeToFtcs1Preview,
    SkillPackageValidationResult? ValidatorResult,
    IReadOnlyList<ForgeExportBlockReason> BlockingReasons);

/// <summary>
/// Exports a Forge project into a deterministic, pre-validated <c>.ftcskill</c> ZIP archive and
/// lightweight <c>FTCS2:</c> code. Enforces full <see cref="SkillPackageValidator"/> pre-extraction
/// checks, 02 §6 rights/provenance evidence (SHA-256 + original hash + LicenseStatus/AllowRedistribution),
/// and canary/credential/path redaction reverse-scanning across manifest, metadata, cover/thumbnail,
/// attachments, and export logs.
/// </summary>
internal static class ForgeSkillExporter
{
    private static readonly DateTimeOffset DeterministicZipTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Regex HexSha256Rx = new("^[0-9a-fA-F]{64}$", RegexOptions.None, TimeSpan.FromMilliseconds(100));

    private static readonly JsonSerializerOptions ManifestJsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static ForgeExportResult Export(ForgeProjectSession session, ForgeExportRequest? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var req = overrides is null
            ? new ForgeExportRequest(session.CurrentWork, session.SavedVersion)
            : overrides with { Work = session.CurrentWork, ProjectVersion = session.SavedVersion };
        return Export(req);
    }

    public static ForgeExportResult ExportToFile(ForgeExportRequest request, string outputFilePath)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
            throw new ArgumentException("导出目标路径不能为空。", nameof(outputFilePath));

        var result = Export(request);
        if (!result.Success || result.PackageBytes is null)
            return result;

        string fullPath = Path.GetFullPath(outputFilePath.Trim());
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, result.PackageBytes);
        File.Move(tmp, fullPath, overwrite: true);

        return result with { OutputFilePath = fullPath };
    }

    public static ForgeExportResult Export(ForgeExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Work);

        var work = request.Work;
        var blocks = new List<ForgeExportBlockReason>();
        var canaryProfile = request.CanaryProfile ?? ForgeRedactionCanaryProfile.Default;
        var effectiveCanaries = MergeCanaryTokens(canaryProfile.BuildEffectiveCanaryTokens(), request.ValidationOptions?.ForbiddenCanaryTokens);
        var baseOpts = request.ValidationOptions ?? SkillPackageValidationOptions.Default;
        var effectiveValidationOpts = new SkillPackageValidationOptions
        {
            MaxArchiveBytes = baseOpts.MaxArchiveBytes,
            MaxTotalUncompressedBytes = baseOpts.MaxTotalUncompressedBytes,
            MaxSingleEntryBytes = baseOpts.MaxSingleEntryBytes,
            MaxFileCount = baseOpts.MaxFileCount,
            MaxCompressionRatio = baseOpts.MaxCompressionRatio,
            CompressionRatioMinBytes = baseOpts.CompressionRatioMinBytes,
            MaxManifestBytes = baseOpts.MaxManifestBytes,
            MaxDurationUs = baseOpts.MaxDurationUs,
            MaxParticlesPerCue = baseOpts.MaxParticlesPerCue,
            RequireSha256Manifest = true,
            ForbiddenCanaryTokens = effectiveCanaries,
            AllowedAnchors = baseOpts.AllowedAnchors
        };

        var downgradePreview = ForgeProjectStore.AnalyzeDowngradeToFtcs1(work, work.LegacySourceCode, work.ManualEquipOrder);

        // 1. Scan export logs (never bundled into .ftcskill; any leak blocks export per 02 §6).
        ScanExportLogs(request.ExportLogs, effectiveCanaries, blocks);

        // 2. Scan metadata strings before packaging.
        Dictionary<string, string>? cleanMetadata = null;
        if (request.Metadata is { Count: > 0 })
        {
            cleanMetadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in request.Metadata.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                ScanTextField(kv.Key, $"metadata.key:{kv.Key}", effectiveCanaries, blocks);
                ScanTextField(kv.Value, $"metadata.{kv.Key}", effectiveCanaries, blocks);
                cleanMetadata[kv.Key] = kv.Value;
            }
        }

        // 3. Audit every declared asset's SHA-256, original hash, provenance, and redistribution rights (02 §6).
        var auditedAssets = new List<ForgeManifestAssetAuditRecord>();
        var bundledEntries = new List<(string RawPath, string NormalizedPath, byte[] Bytes, string Sha256)>();
        var bundledPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var declaredAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string virtualRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ftc-forge-export-virtual"));

        void RegisterBundledFile(string rawPath, byte[] bytes, string label)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                blocks.Add(new(ForgeExportBlockCode.UnsafeEntryPath, label, $"{label} 缺少有效的包内相对路径。"));
                return;
            }

            if (!SkillPackageValidator.TryNormalizeSafeEntryPath(rawPath, virtualRoot, out var normalized, out var pathErr))
            {
                blocks.Add(new(ForgeExportBlockCode.UnsafeEntryPath, rawPath, $"{label} 路径非法：{pathErr}"));
                // Keep raw entry in candidate list only if distinct so validator can also see it when safe to pack.
                normalized = rawPath;
            }

            if (string.Equals(normalized, SkillPackageValidator.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                blocks.Add(new(ForgeExportBlockCode.DuplicatePackageEntry, normalized, "禁止覆盖根目录 manifest.json。"));
                return;
            }

            if (!bundledPathSet.Add(normalized))
            {
                blocks.Add(new(ForgeExportBlockCode.DuplicatePackageEntry, normalized, $"包内存在重复文件路径：{normalized}"));
                return;
            }

            string sha = ComputeSha256Hex(bytes);
            bundledEntries.Add((rawPath, normalized, bytes, sha));
        }

        if (request.Assets is not null)
        {
            foreach (var asset in request.Assets)
            {
                if (asset is null) continue;
                var auditRecord = AuditAsset(asset, request.RequirePassedFormatAndQualityAudit, effectiveCanaries, blocks);
                auditedAssets.Add(auditRecord);

                if (!string.IsNullOrWhiteSpace(asset.AssetId))
                    declaredAssetIds.Add(asset.AssetId.Trim());

                if (!asset.IsReferenceOnly)
                {
                    if (asset.ContentBytes is null || asset.ContentBytes.Length == 0)
                    {
                        blocks.Add(new(ForgeExportBlockCode.MissingAssetReference, asset.AssetId,
                            $"待随包打包的素材 {asset.AssetId} 缺少有效二进制内容。"));
                    }
                    else if (string.IsNullOrWhiteSpace(asset.PackagePath))
                    {
                        blocks.Add(new(ForgeExportBlockCode.MissingAssetReference, asset.AssetId,
                            $"待随包打包的素材 {asset.AssetId} 缺少包内相对路径 PackagePath。"));
                    }
                    else
                    {
                        RegisterBundledFile(asset.PackagePath, asset.ContentBytes, $"asset:{asset.AssetId}");
                        if (SkillPackageValidator.TryNormalizeSafeEntryPath(asset.PackagePath, virtualRoot, out var normPkgPath, out _))
                            declaredAssetIds.Add(normPkgPath);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(asset.PackagePath))
                {
                    declaredAssetIds.Add(asset.PackagePath.Replace('\\', '/').Trim());
                }
            }
        }

        // 4. Register cover, thumbnail, and any extra attachments (so validator scans all of them too).
        string? coverRelPath = null;
        if (request.CoverImage is not null)
        {
            RegisterBundledFile(request.CoverImage.PackagePath, request.CoverImage.ContentBytes, "cover");
            coverRelPath = SkillPackageValidator.TryNormalizeSafeEntryPath(request.CoverImage.PackagePath, virtualRoot, out var nc, out _)
                ? nc
                : request.CoverImage.PackagePath;
        }

        string? thumbRelPath = null;
        if (request.ThumbnailImage is not null)
        {
            RegisterBundledFile(request.ThumbnailImage.PackagePath, request.ThumbnailImage.ContentBytes, "thumbnail");
            thumbRelPath = SkillPackageValidator.TryNormalizeSafeEntryPath(request.ThumbnailImage.PackagePath, virtualRoot, out var nt, out _)
                ? nt
                : request.ThumbnailImage.PackagePath;
        }

        if (request.ExtraAttachments is not null)
        {
            foreach (var extra in request.ExtraAttachments)
            {
                if (extra is null) continue;
                RegisterBundledFile(extra.PackagePath, extra.ContentBytes, $"attachment:{extra.PackagePath}");
            }
        }

        // 5. Verify track references & timeline invariants.
        ValidateWorkCompletenessAndRefs(work, declaredAssetIds, effectiveValidationOpts, blocks);

        // 6. Build checksums map & manifest JSON.
        var orderedEntries = bundledEntries
            .OrderBy(e => e.NormalizedPath, StringComparer.Ordinal)
            .ToArray();

        var checksums = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in orderedEntries)
            checksums[entry.NormalizedPath] = entry.Sha256;

        var manifestPayload = new ForgeSkillManifestDocument(
            Schema: string.IsNullOrWhiteSpace(work.Schema) ? NineTrackWork.CurrentSchema : work.Schema,
            WorkId: work.WorkId,
            Title: work.Title,
            CharacterId: work.CharacterId,
            ProjectVersion: Math.Max(1, request.ProjectVersion),
            DurationUs: work.DurationUs,
            MarkersUs: new Dictionary<string, long>(work.MarkersUs, StringComparer.Ordinal),
            Tracks: new ForgeManifestTracks(
                Motion: work.Motion,
                Expression: work.Expression,
                Weapon: work.Weapon,
                Vfx: work.Vfx,
                Camera: work.Camera,
                Lighting: work.Lighting,
                Time: work.Time,
                DesktopInteraction: work.DesktopInteraction,
                Audio: work.Audio),
            Cover: coverRelPath,
            Thumbnail: thumbRelPath,
            Metadata: cleanMetadata,
            Assets: auditedAssets,
            Checksums: checksums);

        string manifestJson = JsonSerializer.Serialize(manifestPayload, ManifestJsonOpts);

        // 7. Assemble deterministic ZIP in memory and ALWAYS run full SkillPackageValidator pre-extraction verification.
        byte[] candidateZip = BuildDeterministicZip(manifestJson, orderedEntries);
        string candidatePkgSha = ComputeSha256Hex(candidateZip);
        var validationResult = SkillPackageValidator.ValidateBytes(candidateZip, effectiveValidationOpts, candidatePkgSha);

        if (!validationResult.IsValid)
        {
            foreach (var issue in validationResult.Issues)
                blocks.Add(MapValidatorIssue(issue));
        }

        // 8. Encode & round-trip verify FTCS2 lightweight code and scan it for any canary/secret leak.
        string? ftcs2Code = null;
        if (blocks.Count == 0)
        {
            ftcs2Code = FtcsUpgradeMapper.EncodeFtcs2(work);
            if (!FtcsUpgradeMapper.TryDecodeFtcs2(ftcs2Code, out var decodedRoundTrip, out var decodeErr) || decodedRoundTrip is null)
            {
                blocks.Add(new(ForgeExportBlockCode.TimelineInvalid, "FTCS2", $"FTCS2 轻量码往返校验失败：{decodeErr}"));
                ftcs2Code = null;
            }
            else
            {
                var ftcs2Json = JsonSerializer.Serialize(decodedRoundTrip, ManifestJsonOpts);
                var ftcs2Leaks = SkillPackageValidator.ScanTextForLeaks(ftcs2Json, "FTCS2", effectiveCanaries);
                foreach (var leak in ftcs2Leaks)
                    blocks.Add(MapValidatorIssue(leak));
            }
        }

        if (blocks.Count > 0)
        {
            return new ForgeExportResult(
                Success: false,
                PackageBytes: null,
                PackageSha256: null,
                Ftcs2Code: null,
                ManifestJson: null,
                OutputFilePath: null,
                AuditedAssets: auditedAssets,
                Checksums: checksums,
                DowngradeToFtcs1Preview: downgradePreview,
                ValidatorResult: validationResult,
                BlockingReasons: DeduplicateReasons(blocks));
        }

        return new ForgeExportResult(
            Success: true,
            PackageBytes: candidateZip,
            PackageSha256: candidatePkgSha,
            Ftcs2Code: ftcs2Code,
            ManifestJson: manifestJson,
            OutputFilePath: null,
            AuditedAssets: auditedAssets,
            Checksums: checksums,
            DowngradeToFtcs1Preview: downgradePreview,
            ValidatorResult: validationResult,
            BlockingReasons: Array.Empty<ForgeExportBlockReason>());
    }

    private static ForgeManifestAssetAuditRecord AuditAsset(
        ForgePackageAssetInput asset,
        bool requirePassedFormatAndQualityAudit,
        IReadOnlyList<string> canaries,
        List<ForgeExportBlockReason> blocks)
    {
        string assetId = string.IsNullOrWhiteSpace(asset.AssetId) ? "<unnamed-asset>" : asset.AssetId.Trim();
        var rights = asset.UsageRights ?? new AssetUsageRights();
        string? contentSha = asset.ContentBytes is { Length: > 0 } ? ComputeSha256Hex(asset.ContentBytes) : null;
        string? originalSha = asset.ProcessingRecord?.OriginalSha256?.Trim();

        ScanTextField(asset.AssetId, $"asset:{assetId}.assetId", canaries, blocks);
        ScanTextField(asset.SourceOrigin, $"asset:{assetId}.sourceOrigin", canaries, blocks);
        ScanTextField(asset.SourceProof, $"asset:{assetId}.sourceProof", canaries, blocks);
        ScanTextField(asset.LicenseSpdxOrId, $"asset:{assetId}.licenseSpdxOrId", canaries, blocks);
        ScanTextField(asset.ProcessingRecord?.ToolVersion, $"asset:{assetId}.processingRecord.toolVersion", canaries, blocks);
        ScanTextField(asset.ProcessingRecord?.Parameters, $"asset:{assetId}.processingRecord.parameters", canaries, blocks);
        ScanTextField(asset.ProcessingRecord?.Reviewer, $"asset:{assetId}.processingRecord.reviewer", canaries, blocks);
        ScanTextField(asset.ApprovedReplacementRef, $"asset:{assetId}.approvedReplacementRef", canaries, blocks);

        var missingEvidence = new List<string>();
        if (string.IsNullOrWhiteSpace(asset.SourceOrigin)) missingEvidence.Add("来源说明(SourceOrigin)");
        if (string.IsNullOrWhiteSpace(asset.SourceProof)) missingEvidence.Add("来源证明(SourceProof)");
        if (string.IsNullOrWhiteSpace(asset.LicenseSpdxOrId)) missingEvidence.Add("授权协议/依据(LicenseSpdxOrId)");
        if (string.IsNullOrWhiteSpace(originalSha) || !HexSha256Rx.IsMatch(originalSha))
            missingEvidence.Add("原件 64 位 SHA-256 哈希(ProcessingRecord.OriginalSha256)");

        bool licenseFullyProven = missingEvidence.Count == 0
            && asset.LicenseStatus == AssetLicenseStatus.ApprovedForRedistribution
            && rights.AllowRawRedistribution;

        bool auditPassed = !requirePassedFormatAndQualityAudit
            || (asset.FormatCompatibilityStatus == AssetAuditStatus.Passed
                && asset.QualityAcceptanceStatus == AssetAuditStatus.Passed);

        // Enforce 02 §6 invariant: missing license evidence MUST NEVER be marked as publicly redistributable.
        bool effectiveAllowRedistribution = asset.AllowRedistribution && licenseFullyProven && auditPassed;

        if (asset.AllowRedistribution && !licenseFullyProven)
        {
            string missingDesc = missingEvidence.Count > 0 ? $"缺失：{string.Join("、", missingEvidence)}" : "权利状态未获批准";
            blocks.Add(new(
                ForgeExportBlockCode.MissingLicenseEvidence,
                assetId,
                $"素材 {assetId} 缺少完整授权依据，禁止标记为可公开随包分发（LicenseStatus={asset.LicenseStatus}，AllowRawRedistribution={rights.AllowRawRedistribution}；{missingDesc}）。"));
        }

        if (!asset.IsReferenceOnly)
        {
            if (!asset.AllowRedistribution
                || asset.LicenseStatus != AssetLicenseStatus.ApprovedForRedistribution
                || !rights.AllowRawRedistribution)
            {
                blocks.Add(new(
                    ForgeExportBlockCode.UnauthorizedRedistribution,
                    assetId,
                    $"素材 {assetId} 未获随包再分发授权（LicenseStatus={asset.LicenseStatus}，AllowRedistribution={asset.AllowRedistribution}，AllowRawRedistribution={rights.AllowRawRedistribution}），禁止打入 .ftcskill；请补齐授权依据、改用已批准替代品或设为仅列依赖(IsReferenceOnly)。"));
            }

            if (missingEvidence.Count > 0)
            {
                blocks.Add(new(
                    ForgeExportBlockCode.MissingLicenseEvidence,
                    assetId,
                    $"素材 {assetId} 缺少随包发布必核字段：{string.Join("、", missingEvidence)}。"));
            }

            if (requirePassedFormatAndQualityAudit
                && (asset.FormatCompatibilityStatus != AssetAuditStatus.Passed
                    || asset.QualityAcceptanceStatus != AssetAuditStatus.Passed))
            {
                blocks.Add(new(
                    ForgeExportBlockCode.AuditIncomplete,
                    assetId,
                    $"素材 {assetId} 尚未全部通过分项验收（格式兼容={asset.FormatCompatibilityStatus}，画质验收={asset.QualityAcceptanceStatus}），暂缓随包发布。"));
            }
        }

        string publishDecision = asset.IsReferenceOnly
            ? "reference_only"
            : (effectiveAllowRedistribution ? "approved_bundled" : "blocked_pending_review");

        return new ForgeManifestAssetAuditRecord(
            AssetId: assetId,
            AssetVersion: Math.Max(1, asset.AssetVersion),
            PackagePath: asset.IsReferenceOnly ? null : asset.PackagePath?.Replace('\\', '/'),
            Sha256: asset.IsReferenceOnly ? null : contentSha,
            OriginalSha256: originalSha,
            SourceOrigin: asset.SourceOrigin ?? string.Empty,
            SourceProof: asset.SourceProof,
            LicenseSpdxOrId: asset.LicenseSpdxOrId,
            LicenseStatus: asset.LicenseStatus,
            AllowRedistribution: effectiveAllowRedistribution,
            UsageRights: rights,
            FormatCompatibilityStatus: asset.FormatCompatibilityStatus,
            QualityAcceptanceStatus: asset.QualityAcceptanceStatus,
            Anchor: asset.Anchor,
            FallbackAssetRef: asset.FallbackAssetRef,
            ProcessingRecord: asset.ProcessingRecord,
            IsReferenceOnly: asset.IsReferenceOnly,
            ApprovedReplacementRef: asset.ApprovedReplacementRef,
            PublishDecision: publishDecision);
    }

    private static void ValidateWorkCompletenessAndRefs(
        NineTrackWork work,
        HashSet<string> declaredAssetIds,
        SkillPackageValidationOptions opts,
        List<ForgeExportBlockReason> blocks)
    {
        if (string.IsNullOrWhiteSpace(work.Title))
            blocks.Add(new(ForgeExportBlockCode.TimelineInvalid, "title", "作品标题不能为空。"));
        if (work.DurationUs <= 0 || work.DurationUs > opts.MaxDurationUs)
            blocks.Add(new(ForgeExportBlockCode.BudgetExceeded, "durationUs",
                $"作品时长 {work.DurationUs} us 超出允许范围 [1, {opts.MaxDurationUs}]。"));

        bool IsResolvedRef(string? assetRef)
        {
            if (string.IsNullOrWhiteSpace(assetRef)) return false;
            string r = assetRef.Trim();
            if (r.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)
                || r.StartsWith("synthetic:", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return declaredAssetIds.Contains(r.Replace('\\', '/'));
        }

        foreach (var m in work.Motion)
        {
            if (!IsResolvedRef(m.ClipRef))
            {
                blocks.Add(new(ForgeExportBlockCode.MissingAssetReference, $"motion:{m.Id}",
                    $"动作片段 {m.Id} 引用的素材 {m.ClipRef} 既非内置资源也未在资产清单中声明。"));
            }
            if (!string.IsNullOrWhiteSpace(m.ContactMarker) && !work.MarkersUs.ContainsKey(m.ContactMarker))
            {
                blocks.Add(new(ForgeExportBlockCode.TimelineInvalid, $"motion:{m.Id}",
                    $"动作片段 {m.Id} 引用了未知命中标记：{m.ContactMarker}。"));
            }
        }

        foreach (var v in work.Vfx)
        {
            if (!IsResolvedRef(v.AssetRef))
            {
                blocks.Add(new(ForgeExportBlockCode.MissingAssetReference, $"vfx:{v.Id}",
                    $"特效片段 {v.Id} 引用的主素材 {v.AssetRef} 缺失。"));
            }
            if (!string.IsNullOrWhiteSpace(v.FallbackAssetRef) && !IsResolvedRef(v.FallbackAssetRef))
            {
                blocks.Add(new(ForgeExportBlockCode.MissingAssetReference, $"vfx:{v.Id}",
                    $"特效片段 {v.Id} 引用的低配替代素材 {v.FallbackAssetRef} 缺失。"));
            }
            if (v.MaxParticles > opts.MaxParticlesPerCue || v.MaxParticles < 0)
            {
                blocks.Add(new(ForgeExportBlockCode.BudgetExceeded, $"vfx:{v.Id}",
                    $"特效片段 {v.Id} 粒子预算 {v.MaxParticles} 超出上限 {opts.MaxParticlesPerCue}。"));
            }
            if (!opts.AllowedAnchors.Contains(v.Anchor))
            {
                blocks.Add(new(ForgeExportBlockCode.TimelineInvalid, $"vfx:{v.Id}",
                    $"特效片段 {v.Id} 使用了未知挂点：{v.Anchor}。"));
            }
        }

        foreach (var a in work.Audio)
        {
            if (!IsResolvedRef(a.CueRef))
            {
                blocks.Add(new(ForgeExportBlockCode.MissingAssetReference, $"audio:{a.Id}",
                    $"音频片段 {a.Id} 引用的素材 {a.CueRef} 缺失。"));
            }
        }
    }

    private static void ScanExportLogs(
        IReadOnlyList<string>? exportLogs,
        IReadOnlyList<string> canaries,
        List<ForgeExportBlockReason> blocks)
    {
        if (exportLogs is null || exportLogs.Count == 0) return;

        for (int i = 0; i < exportLogs.Count; i++)
        {
            string line = exportLogs[i];
            if (string.IsNullOrEmpty(line)) continue;

            var leaks = SkillPackageValidator.ScanTextForLeaks(line, $"export-log[{i}]", canaries);
            foreach (var leak in leaks)
            {
                blocks.Add(new(
                    ForgeExportBlockCode.SensitiveDataLeak,
                    leak.EntryPath,
                    $"导出日志脱敏反查未通过：{leak.Message}",
                    leak.Code));
            }
        }
    }

    private static void ScanTextField(
        string? value,
        string fieldPath,
        IReadOnlyList<string> canaries,
        List<ForgeExportBlockReason> blocks)
    {
        if (string.IsNullOrEmpty(value)) return;
        var leaks = SkillPackageValidator.ScanTextForLeaks(value, fieldPath, canaries);
        foreach (var leak in leaks)
        {
            var code = leak.Message.Contains("绝对路径", StringComparison.Ordinal)
                ? ForgeExportBlockCode.AbsolutePathDetected
                : ForgeExportBlockCode.SensitiveDataLeak;
            blocks.Add(new(code, fieldPath, $"{fieldPath} 脱敏反查未通过：{leak.Message}", leak.Code));
        }
    }

    private static byte[] BuildDeterministicZip(
        string manifestJson,
        (string RawPath, string NormalizedPath, byte[] Bytes, string Sha256)[] orderedEntries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, SkillPackageValidator.ManifestFileName, Encoding.UTF8.GetBytes(manifestJson));
            for (int i = 0; i < orderedEntries.Length; i++)
            {
                var item = orderedEntries[i];
                WriteEntry(zip, item.NormalizedPath, item.Bytes);
            }
        }
        return ms.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string entryName, byte[] data)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        entry.LastWriteTime = DeterministicZipTimestamp;
        using var s = entry.Open();
        s.Write(data, 0, data.Length);
    }

    private static ForgeExportBlockReason MapValidatorIssue(SkillPackageIssue issue)
    {
        ForgeExportBlockCode code = issue.Code switch
        {
            SkillPackageErrorCode.SensitiveDataLeak => ForgeExportBlockCode.SensitiveDataLeak,
            SkillPackageErrorCode.AbsolutePathForbidden => ForgeExportBlockCode.AbsolutePathDetected,
            SkillPackageErrorCode.ExternalUrlForbidden => ForgeExportBlockCode.ExternalUrlDetected,
            SkillPackageErrorCode.ScriptContentForbidden => ForgeExportBlockCode.ScriptContentDetected,
            SkillPackageErrorCode.ForbiddenFileName or SkillPackageErrorCode.ForbiddenFileType => ForgeExportBlockCode.ForbiddenPrivateFile,
            SkillPackageErrorCode.UnsafeEntryPath or SkillPackageErrorCode.SymlinkEntry => ForgeExportBlockCode.UnsafeEntryPath,
            SkillPackageErrorCode.DuplicateEntry => ForgeExportBlockCode.DuplicatePackageEntry,
            SkillPackageErrorCode.BudgetExceeded or SkillPackageErrorCode.ArchiveSizeExceeded
                or SkillPackageErrorCode.SizeLimitExceeded or SkillPackageErrorCode.FileCountExceeded
                or SkillPackageErrorCode.CompressionRatioExceeded => ForgeExportBlockCode.BudgetExceeded,
            SkillPackageErrorCode.TimeOutOfBounds or SkillPackageErrorCode.UnknownMarker
                or SkillPackageErrorCode.UnknownAnchor or SkillPackageErrorCode.UnsafeTrackFlag => ForgeExportBlockCode.TimelineInvalid,
            _ => ForgeExportBlockCode.PackageValidationFailed
        };

        return new ForgeExportBlockReason(code, issue.EntryPath, issue.Message, issue.Code);
    }

    private static IReadOnlyList<ForgeExportBlockReason> DeduplicateReasons(List<ForgeExportBlockReason> reasons)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ForgeExportBlockReason>(reasons.Count);
        foreach (var r in reasons)
        {
            string key = $"{r.Code}|{r.Target}|{r.Message}";
            if (seen.Add(key))
                result.Add(r);
        }
        return result;
    }

    private static IReadOnlyList<string> MergeCanaryTokens(IReadOnlyList<string> a, IReadOnlyList<string>? b)
    {
        var set = new HashSet<string>(a, StringComparer.OrdinalIgnoreCase);
        if (b is not null)
        {
            foreach (var t in b)
            {
                if (!string.IsNullOrWhiteSpace(t))
                    set.Add(t.Trim());
            }
        }
        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private sealed record ForgeManifestTracks(
        IReadOnlyList<MotionTrackClip> Motion,
        IReadOnlyList<ExpressionTrackSegment> Expression,
        IReadOnlyList<WeaponTrackSegment> Weapon,
        IReadOnlyList<VfxTrackCue> Vfx,
        IReadOnlyList<CameraTrackSegment> Camera,
        IReadOnlyList<LightingTrackSegment> Lighting,
        IReadOnlyList<TimeTrackSegment> Time,
        IReadOnlyList<DesktopInteractionSegment> DesktopInteraction,
        IReadOnlyList<AudioTrackCue> Audio);

    private sealed record ForgeSkillManifestDocument(
        string Schema,
        string WorkId,
        string Title,
        string CharacterId,
        int ProjectVersion,
        long DurationUs,
        Dictionary<string, long> MarkersUs,
        ForgeManifestTracks Tracks,
        string? Cover,
        string? Thumbnail,
        Dictionary<string, string>? Metadata,
        IReadOnlyList<ForgeManifestAssetAuditRecord> Assets,
        Dictionary<string, string> Checksums);
}
