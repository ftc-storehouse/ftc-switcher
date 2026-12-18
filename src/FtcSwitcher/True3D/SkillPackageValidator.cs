using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher.True3D;

internal enum SkillPackageErrorCode
{
    InvalidArchive = 0,
    ArchiveSizeExceeded = 1,
    FileCountExceeded = 2,
    SizeLimitExceeded = 3,
    CompressionRatioExceeded = 4,
    UnsafeEntryPath = 5,
    DuplicateEntry = 6,
    SymlinkEntry = 7,
    ForbiddenFileType = 8,
    ForbiddenFileName = 9,
    MissingManifest = 10,
    InvalidManifest = 11,
    ExternalUrlForbidden = 12,
    AbsolutePathForbidden = 13,
    ScriptContentForbidden = 14,
    TimeOutOfBounds = 15,
    UnknownMarker = 16,
    UnknownAnchor = 17,
    BudgetExceeded = 18,
    UnsafeTrackFlag = 19,
    PackageHashMismatch = 20,
    MissingChecksums = 21,
    EntryHashMismatch = 22,
    MissingDeclaredEntry = 23,
    UndeclaredEntry = 24,
    SensitiveDataLeak = 25
}

internal sealed record SkillPackageIssue(
    SkillPackageErrorCode Code,
    string EntryPath,
    string Message);

internal sealed class SkillPackageValidationOptions
{
    public long MaxArchiveBytes { get; init; } = 64L * 1024 * 1024;
    public long MaxTotalUncompressedBytes { get; init; } = 128L * 1024 * 1024;
    public long MaxSingleEntryBytes { get; init; } = 32L * 1024 * 1024;
    public int MaxFileCount { get; init; } = 256;
    public double MaxCompressionRatio { get; init; } = 100.0;
    public long CompressionRatioMinBytes { get; init; } = 64L * 1024;
    public long MaxManifestBytes { get; init; } = 2L * 1024 * 1024;
    public long MaxDurationUs { get; init; } = 60_000_000L;
    public int MaxParticlesPerCue { get; init; } = 3000;
    public bool RequireSha256Manifest { get; init; } = true;
    public IReadOnlyList<string>? ForbiddenCanaryTokens { get; init; }
    public IReadOnlySet<string> AllowedAnchors { get; init; } = DefaultAllowedAnchors;

    public static readonly IReadOnlySet<string> DefaultAllowedAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "root", "hips", "spine", "chest", "upperChest", "neck", "head",
        "eye.left", "eye.right",
        "shoulder.left", "shoulder.right",
        "hand.left", "hand.right",
        "foot.left", "foot.right",
        "back.wings", "back.center",
        "blade.hilt", "blade.mid", "blade.tip",
        "weapon.primary", "weapon.secondary",
        "prop.sign", "stage.origin", "stage.camera", "desktop.plane"
    };

    public static SkillPackageValidationOptions Default { get; } = new();
}

internal sealed record SkillPackageValidationResult(
    bool IsValid,
    string PackageSha256,
    int FileCount,
    long TotalUncompressedBytes,
    IReadOnlyDictionary<string, string> EntrySha256Map,
    IReadOnlyList<SkillPackageIssue> Issues,
    StageWorkManifest? Manifest);

/// <summary>
/// Pre-extraction security validator for <c>.ftcskill</c> ZIP packages (per 02-角色与演出制作规范 §4/§6
/// and P-10). Inspects archive streams strictly in memory without writing any entry to disk:
/// enforces file count, uncompressed size &amp; zip-bomb limits (verified against actual decompressed
/// bytes), Zip-Slip / symlink protection, extension allowlist, manifest schema &amp; bounds (no external
/// URLs, absolute paths, scripts, out-of-range timestamps, or unknown anchors), SHA-256 verification,
/// and cross-file privacy/redaction reverse scanning (including binary thumbnails and audio metadata).
/// </summary>
internal static class SkillPackageValidator
{
    public const string ManifestFileName = "manifest.json";

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".vrm", ".vrma", ".glb", ".gltf", ".ktx2",
        ".png", ".jpg", ".jpeg", ".webp",
        ".wav", ".ogg", ".flac", ".mp3",
        ".efkefc", ".efkmat", ".efkmodel", ".riv",
        ".txt", ".md"
    };

    private static readonly HashSet<string> ScriptOrDangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".mjs", ".cjs", ".ts", ".jsx", ".tsx",
        ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".bash", ".zsh",
        ".vbs", ".vbe", ".wsf", ".wsh", ".hta",
        ".py", ".pyc", ".pyo", ".rb", ".pl", ".php", ".lua",
        ".exe", ".dll", ".com", ".scr", ".msi", ".msp", ".sys", ".so", ".dylib", ".wasm", ".jar", ".class",
        ".html", ".htm", ".xhtml", ".svg"
    };

    private static readonly HashSet<string> ForbiddenFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "stage-calibration.json", "auth.json", "local-settings.json",
        "embeddedauth.json", "embeddedoauthclients.json", "oauth-clients.json",
        ".env", "state.vscdb", "config.toml"
    };

    private static readonly HashSet<string> ForbiddenFolderSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "vault", "memory", "memories", "logs", ".git", ".codex", ".gemini"
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly HashSet<string> PathLikeJsonKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "path", "file", "uri", "url", "src", "href",
        "asset", "assetRef", "fallback", "fallbackAssetRef",
        "clip", "clipRef", "cue", "cueRef",
        "cover", "thumbnail", "icon", "model", "source", "sourcePath"
    };

    private static readonly Regex ExternalUrlRx = new(
        @"(?i)\b(?:https?|ftps?|wss?|file|javascript|vbscript|data|blob|gopher|ldaps?|mailto|smb|ssh)\s*:",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex AbsoluteLocalPathRx = new(
        @"(?:[A-Za-z]:[/\\]|\\\\\?\\|\\\\[^\\/\s]+\\[^\\/\s]+|/(?:Users|home|etc|var|root|Volumes|opt)/|%USERPROFILE%|%APPDATA%|%LOCALAPPDATA%|~[/\\])",
        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));

    private static readonly Regex ScriptContentRx = new(
        @"(?i)(?:<\s*script\b|</\s*script\s*>|\beval\s*\(|\bnew\s+Function\s*\(|\bFunction\s*\(|\bimport\s*\(|\brequire\s*\(|\bpowershell(?:\.exe)?\b|\bcmd\.exe\b|__proto__|constructor\.prototype|javascript\s*:)",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex PrivateMarkerRx = new(
        @"(?i)(?:FTC-SWITCHER-PERSONAL-MEMORY|-----\s*BEGIN\s+[A-Z0-9 ]*PRIVATE KEY\s*-----|EmbeddedAuth|oauth-clients)",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex HexSha256Rx = new("^[0-9a-fA-F]{64}$", RegexOptions.None, TimeSpan.FromMilliseconds(100));

    public static SkillPackageValidationResult ValidateFile(
        string filePath,
        SkillPackageValidationOptions? options = null,
        string? expectedPackageSha256 = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new SkillPackageValidationResult(
                false, string.Empty, 0, 0, new Dictionary<string, string>(),
                [new(SkillPackageErrorCode.InvalidArchive, filePath ?? string.Empty, "技能包文件不存在。")],
                null);
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ValidateStream(fs, options, expectedPackageSha256);
    }

    public static SkillPackageValidationResult ValidateBytes(
        byte[] packageBytes,
        SkillPackageValidationOptions? options = null,
        string? expectedPackageSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(packageBytes);
        using var ms = new MemoryStream(packageBytes, writable: false);
        return ValidateStream(ms, options, expectedPackageSha256);
    }

    public static SkillPackageValidationResult ValidateStream(
        Stream packageStream,
        SkillPackageValidationOptions? options = null,
        string? expectedPackageSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(packageStream);
        options ??= SkillPackageValidationOptions.Default;

        var issues = new List<SkillPackageIssue>();
        var entryHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!packageStream.CanSeek)
        {
            using var copy = new MemoryStream();
            var buf = new byte[65536];
            long readTotal = 0;
            int n;
            while ((n = packageStream.Read(buf, 0, buf.Length)) > 0)
            {
                readTotal += n;
                if (readTotal > options.MaxArchiveBytes)
                {
                    issues.Add(new(SkillPackageErrorCode.ArchiveSizeExceeded, string.Empty,
                        $"归档体积超过上限（>{options.MaxArchiveBytes} 字节）。"));
                    return new(false, string.Empty, 0, 0, entryHashes, issues, null);
                }
                copy.Write(buf, 0, n);
            }
            copy.Position = 0;
            return ValidateSeekableStream(copy, options, expectedPackageSha256);
        }

        return ValidateSeekableStream(packageStream, options, expectedPackageSha256);
    }

    private static SkillPackageValidationResult ValidateSeekableStream(
        Stream stream,
        SkillPackageValidationOptions options,
        string? expectedPackageSha256)
    {
        var issues = new List<SkillPackageIssue>();
        var entryHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (stream.Length <= 0)
        {
            issues.Add(new(SkillPackageErrorCode.InvalidArchive, string.Empty, "归档为空。"));
            return new(false, string.Empty, 0, 0, entryHashes, issues, null);
        }

        if (stream.Length > options.MaxArchiveBytes)
        {
            issues.Add(new(SkillPackageErrorCode.ArchiveSizeExceeded, string.Empty,
                $"归档体积超限（{stream.Length} > {options.MaxArchiveBytes} 字节）。"));
            return new(false, string.Empty, 0, 0, entryHashes, issues, null);
        }

        stream.Position = 0;
        string packageSha256 = ComputeSha256Hex(stream);
        if (!string.IsNullOrWhiteSpace(expectedPackageSha256)
            && !string.Equals(packageSha256, expectedPackageSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new(SkillPackageErrorCode.PackageHashMismatch, string.Empty,
                $"整包 SHA-256 校验失败（期望 {expectedPackageSha256.Trim()}，实际 {packageSha256}）。"));
        }

        var canaryMatchers = BuildCanaryMatchers(options.ForbiddenCanaryTokens);
        int fileCount = 0;
        long declaredTotal = 0;
        long actualTotal = 0;
        byte[]? manifestBytes = null;
        string virtualRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ftcskill-virtual-root"));

        ZipArchive archive;
        try
        {
            stream.Position = 0;
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            issues.Add(new(SkillPackageErrorCode.InvalidArchive, string.Empty, $"无效的 ZIP 归档：{ex.Message}"));
            return new(false, packageSha256, 0, 0, entryHashes, issues, null);
        }

        using (archive)
        {
            if (archive.Entries.Count > options.MaxFileCount * 2)
            {
                issues.Add(new(SkillPackageErrorCode.FileCountExceeded, string.Empty,
                    $"归档总条目数过多（{archive.Entries.Count}）。"));
                return new(false, packageSha256, archive.Entries.Count, 0, entryHashes, issues, null);
            }

            foreach (var entry in archive.Entries)
            {
                string rawName = entry.FullName;

                // Reject Unix symlink entries (S_IFLNK = 0xA000)
                int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
                if (unixMode == 0xA000)
                {
                    issues.Add(new(SkillPackageErrorCode.SymlinkEntry, rawName, $"禁止包含符号链接条目：{rawName}"));
                    continue;
                }

                bool isDir = rawName.EndsWith('/') || rawName.EndsWith('\\');
                if (isDir)
                {
                    if (!TryNormalizeSafeEntryPath(rawName.TrimEnd('/', '\\'), virtualRoot, out _, out var dirErr)
                        && !string.IsNullOrEmpty(rawName.TrimEnd('/', '\\')))
                    {
                        issues.Add(new(SkillPackageErrorCode.UnsafeEntryPath, rawName, dirErr));
                    }
                    continue;
                }

                fileCount++;
                if (fileCount > options.MaxFileCount)
                {
                    issues.Add(new(SkillPackageErrorCode.FileCountExceeded, rawName,
                        $"归档文件数超过上限（>{options.MaxFileCount}）。"));
                    break;
                }

                if (!TryNormalizeSafeEntryPath(rawName, virtualRoot, out var normalized, out var pathErr))
                {
                    issues.Add(new(SkillPackageErrorCode.UnsafeEntryPath, rawName, pathErr));
                    continue;
                }

                if (entryHashes.ContainsKey(normalized))
                {
                    issues.Add(new(SkillPackageErrorCode.DuplicateEntry, normalized, $"存在重复（或仅大小写不同）条目：{normalized}"));
                    continue;
                }

                // Folder & filename policy
                var segments = normalized.Split('/');
                bool blockedFolder = false;
                for (int i = 0; i < segments.Length - 1; i++)
                {
                    if (ForbiddenFolderSegments.Contains(segments[i]))
                    {
                        issues.Add(new(SkillPackageErrorCode.ForbiddenFileName, normalized, $"禁止包含私密/受限目录：{segments[i]}"));
                        blockedFolder = true;
                        break;
                    }
                }
                if (blockedFolder) continue;

                string fileName = segments[^1];
                if (ForbiddenFileNames.Contains(fileName))
                {
                    issues.Add(new(SkillPackageErrorCode.ForbiddenFileName, normalized, $"禁止打包本机敏感配置文件：{fileName}"));
                    continue;
                }

                string ext = Path.GetExtension(fileName);
                if (ScriptOrDangerousExtensions.Contains(ext))
                {
                    issues.Add(new(SkillPackageErrorCode.ForbiddenFileType, normalized, $"禁止包含脚本或可执行文件：{normalized}"));
                    continue;
                }
                if (string.IsNullOrEmpty(ext) || !AllowedExtensions.Contains(ext))
                {
                    issues.Add(new(SkillPackageErrorCode.ForbiddenFileType, normalized, $"不允许的资产扩展名（{ext}）：{normalized}"));
                    continue;
                }

                // Declared header size pre-check
                if (entry.Length < 0 || entry.Length > options.MaxSingleEntryBytes)
                {
                    issues.Add(new(SkillPackageErrorCode.SizeLimitExceeded, normalized,
                        $"单文件声明解压体积超限（{entry.Length} > {options.MaxSingleEntryBytes} 字节）。"));
                    continue;
                }
                declaredTotal += entry.Length;
                if (declaredTotal > options.MaxTotalUncompressedBytes)
                {
                    issues.Add(new(SkillPackageErrorCode.SizeLimitExceeded, normalized,
                        $"归档声明总解压体积超限（>{options.MaxTotalUncompressedBytes} 字节）。"));
                    break;
                }

                // Stream actual bytes: verify true size, compression ratio, SHA-256, and privacy leaks in one pass.
                bool isManifest = string.Equals(normalized, ManifestFileName, StringComparison.OrdinalIgnoreCase);
                bool isJsonLike = ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".gltf", StringComparison.OrdinalIgnoreCase);
                bool isText = isJsonLike || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".md", StringComparison.OrdinalIgnoreCase);

                if (isManifest && entry.Length > options.MaxManifestBytes)
                {
                    issues.Add(new(SkillPackageErrorCode.SizeLimitExceeded, normalized,
                        $"manifest.json 体积超限（>{options.MaxManifestBytes} 字节）。"));
                    continue;
                }

                var (okRead, entryHash, entryBytesRead, capturedManifest) = ReadHashAndScanEntry(
                    entry, normalized, options, ref actualTotal, isManifest, isText, isJsonLike, canaryMatchers, issues);
                if (!okRead)
                    continue;

                if (entry.CompressedLength > 0 && entryBytesRead >= options.CompressionRatioMinBytes)
                {
                    double ratio = (double)entryBytesRead / entry.CompressedLength;
                    if (ratio > options.MaxCompressionRatio)
                    {
                        issues.Add(new(SkillPackageErrorCode.CompressionRatioExceeded, normalized,
                            $"检测到疑似压缩炸弹（压缩比 {ratio:F1}x > {options.MaxCompressionRatio:F1}x）。"));
                    }
                }
                else if (entry.CompressedLength == 0 && entryBytesRead > 0)
                {
                    issues.Add(new(SkillPackageErrorCode.CompressionRatioExceeded, normalized,
                        "检测到异常压缩头（CompressedLength=0 但解压后非空）。"));
                }

                entryHashes[normalized] = entryHash;
                if (isManifest && capturedManifest is not null)
                    manifestBytes = capturedManifest;
            }
        }

        StageWorkManifest? parsedManifest = null;
        if (manifestBytes is null)
        {
            if (!issues.Any(i => i.EntryPath.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase)))
                issues.Add(new(SkillPackageErrorCode.MissingManifest, ManifestFileName, "技能包缺少根目录 manifest.json。"));
        }
        else
        {
            string manifestJson = Encoding.UTF8.GetString(manifestBytes);
            parsedManifest = ValidateManifestAndChecksums(manifestJson, options, entryHashes, issues);
        }

        return new SkillPackageValidationResult(
            IsValid: issues.Count == 0,
            PackageSha256: packageSha256,
            FileCount: fileCount,
            TotalUncompressedBytes: actualTotal,
            EntrySha256Map: entryHashes,
            Issues: issues,
            Manifest: issues.Count == 0 ? parsedManifest : null);
    }

    public static IReadOnlyList<SkillPackageIssue> ValidateManifestJson(
        string manifestJson,
        SkillPackageValidationOptions? options = null)
    {
        options ??= SkillPackageValidationOptions.Default;
        var issues = new List<SkillPackageIssue>();
        ValidateManifestAndChecksums(manifestJson, options, entryHashes: null, issues);
        return issues;
    }

    public static IReadOnlyList<SkillPackageIssue> ScanTextForLeaks(
        string text,
        string entryName,
        IReadOnlyList<string>? canaryTokens = null)
    {
        var issues = new List<SkillPackageIssue>();
        if (string.IsNullOrEmpty(text)) return issues;

        if (canaryTokens is not null)
        {
            foreach (var token in canaryTokens)
            {
                if (!string.IsNullOrEmpty(token) && text.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new(SkillPackageErrorCode.SensitiveDataLeak, entryName,
                        $"检测到未脱敏反查标记命中（长度 {token.Length}）。"));
                }
            }
        }

        var (_, secretCount) = ContextBeamService.RedactAllSecrets(text);
        if (secretCount > 0)
        {
            issues.Add(new(SkillPackageErrorCode.SensitiveDataLeak, entryName,
                $"检测到 {secretCount} 处疑似密钥/Token/凭据。"));
        }

        if (PrivateMarkerRx.IsMatch(text))
        {
            issues.Add(new(SkillPackageErrorCode.SensitiveDataLeak, entryName,
                "检测到个人记忆/私钥/凭据标记。"));
        }

        if (AbsoluteLocalPathRx.IsMatch(text))
        {
            issues.Add(new(SkillPackageErrorCode.SensitiveDataLeak, entryName,
                "检测到本机绝对路径残留。"));
        }

        return issues;
    }

    private static (bool Ok, string Sha256, long BytesRead, byte[]? ManifestBytes) ReadHashAndScanEntry(
        ZipArchiveEntry entry,
        string normalizedPath,
        SkillPackageValidationOptions options,
        ref long actualTotal,
        bool isManifest,
        bool isText,
        bool isJsonLike,
        List<CanaryMatcher> canaries,
        List<SkillPackageIssue> issues)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var manifestBuf = isManifest ? new MemoryStream() : null;
        var buffer = new byte[65536];
        int overlapCap = Math.Max(256, canaries.Count > 0 ? canaries.Max(c => c.MaxByteLength) : 0);
        byte[] tail = Array.Empty<byte>();
        bool leakReportedForCanary = false;
        bool leakReportedForSecret = false;
        bool leakReportedForScript = false;
        bool urlReported = false;
        long entryRead = 0;

        try
        {
            using var es = entry.Open();
            int n;
            while ((n = es.Read(buffer, 0, buffer.Length)) > 0)
            {
                entryRead += n;
                actualTotal += n;
                if (entryRead > options.MaxSingleEntryBytes || actualTotal > options.MaxTotalUncompressedBytes)
                {
                    issues.Add(new(SkillPackageErrorCode.SizeLimitExceeded, normalizedPath,
                        "实际解压字节数超过安全上限（已中止读取）。"));
                    return (false, string.Empty, entryRead, null);
                }

                if (manifestBuf is not null)
                {
                    if (entryRead > options.MaxManifestBytes)
                    {
                        issues.Add(new(SkillPackageErrorCode.SizeLimitExceeded, normalizedPath,
                            $"manifest.json 实际体积超限（>{options.MaxManifestBytes} 字节）。"));
                        return (false, string.Empty, entryRead, null);
                    }
                    manifestBuf.Write(buffer, 0, n);
                }

                hasher.AppendData(buffer, 0, n);

                // Build sliding window [tail + current chunk] so tokens spanning chunk boundaries are caught.
                byte[] window;
                if (tail.Length > 0)
                {
                    window = new byte[tail.Length + n];
                    Buffer.BlockCopy(tail, 0, window, 0, tail.Length);
                    Buffer.BlockCopy(buffer, 0, window, tail.Length, n);
                }
                else
                {
                    window = new byte[n];
                    Buffer.BlockCopy(buffer, 0, window, 0, n);
                }

                if (!leakReportedForCanary && MatchesAnyCanary(window, canaries))
                {
                    issues.Add(new(SkillPackageErrorCode.SensitiveDataLeak, normalizedPath,
                        $"脱敏反查失败：在 {normalizedPath} 中命中敏感标记（含二进制/元数据扫描）。"));
                    leakReportedForCanary = true;
                }

                if (!leakReportedForSecret || !leakReportedForScript || (isJsonLike && !isManifest && !urlReported))
                {
                    string asciiView = isText
                        ? Encoding.UTF8.GetString(window)
                        : ExtractPrintableAscii(window);

                    if (!leakReportedForSecret && asciiView.Length > 0)
                    {
                        if (ContextBeamService.RedactAllSecrets(asciiView).RedactedCount > 0
                            || PrivateMarkerRx.IsMatch(asciiView)
                            || AbsoluteLocalPathRx.IsMatch(asciiView))
                        {
                            issues.Add(new(SkillPackageErrorCode.SensitiveDataLeak, normalizedPath,
                                $"脱敏反查失败：在 {normalizedPath} 中检测到密钥、私钥或本机绝对路径残留。"));
                            leakReportedForSecret = true;
                        }
                    }

                    if (!leakReportedForScript && (isText || asciiView.Length > 0) && ScriptContentRx.IsMatch(asciiView))
                    {
                        issues.Add(new(SkillPackageErrorCode.ScriptContentForbidden, normalizedPath,
                            $"在 {normalizedPath} 中检测到疑似嵌入式脚本内容。"));
                        leakReportedForScript = true;
                    }

                    if (isJsonLike && !isManifest && !urlReported && ExternalUrlRx.IsMatch(asciiView))
                    {
                        issues.Add(new(SkillPackageErrorCode.ExternalUrlForbidden, normalizedPath,
                            $"在 {normalizedPath} 中检测到禁止的外部 URL。"));
                        urlReported = true;
                    }
                }

                int keep = Math.Min(overlapCap, window.Length);
                tail = new byte[keep];
                Buffer.BlockCopy(window, window.Length - keep, tail, 0, keep);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            issues.Add(new(SkillPackageErrorCode.InvalidArchive, normalizedPath, $"读取条目失败：{ex.Message}"));
            return (false, string.Empty, entryRead, null);
        }

        string sha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        return (true, sha, entryRead, manifestBuf?.ToArray());
    }

    private static StageWorkManifest? ValidateManifestAndChecksums(
        string manifestJson,
        SkillPackageValidationOptions options,
        Dictionary<string, string>? entryHashes,
        List<SkillPackageIssue> issues)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(manifestJson, new JsonDocumentOptions
            {
                MaxDepth = 32,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
        }
        catch (JsonException ex)
        {
            issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName, $"manifest.json 解析失败：{ex.Message}"));
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName, "manifest.json 根节点必须为 JSON 对象。"));
                return null;
            }

            // 1. Recursive scan for external URLs, absolute paths, traversal, and scripts.
            ScanJsonElementForUnsafeStrings(root, "$", string.Empty, issues);

            // 2. Schema & duration
            string schema = TryGetString(root, "schema") ?? string.Empty;
            if (!schema.Equals("ftcskill/v2", StringComparison.Ordinal) && !schema.Equals("ftcskill/v2-draft", StringComparison.Ordinal))
            {
                issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName,
                    $"不支持的 schema（仅允许 ftcskill/v2 或 ftcskill/v2-draft）：{schema}"));
            }

            if (!TryGetInt64(root, "durationUs", out long durationUs) || durationUs <= 0 || durationUs > options.MaxDurationUs)
            {
                issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName,
                    $"durationUs 越界（必须在 1..{options.MaxDurationUs} 微秒之间）。"));
                durationUs = 0;
            }

            // 3. Markers ("markers" or "markersUs")
            var markers = new Dictionary<string, long>(StringComparer.Ordinal);
            if (TryGetPropertyCI(root, "markersUs", out var markersEl) || TryGetPropertyCI(root, "markers", out markersEl))
            {
                if (markersEl.ValueKind != JsonValueKind.Object)
                {
                    issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName, "markers 必须为对象。"));
                }
                else
                {
                    foreach (var prop in markersEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt64(out long mUs))
                        {
                            issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName, $"标记 {prop.Name} 必须为整数微秒。"));
                            continue;
                        }
                        if (mUs < 0 || (durationUs > 0 && mUs > durationUs))
                        {
                            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName,
                                $"标记 {prop.Name}={mUs} 超出 [0, {durationUs}]。"));
                            continue;
                        }
                        markers[prop.Name] = mUs;
                    }
                }
            }

            // 4. Tracks (either nested under "tracks" or flat properties matching NineTrackWork)
            var tracksContainer = TryGetPropertyCI(root, "tracks", out var tEl) && tEl.ValueKind == JsonValueKind.Object
                ? tEl
                : root;

            string[] trackNames =
            [
                "motion", "expression", "weapon", "vfx", "camera",
                "lighting", "time", "desktopInteraction", "audio"
            ];

            string defaultMotionId = TryGetString(root, "defaultMotionId") ?? "idle_base";
            string? primaryAudioCue = TryGetString(root, "audioCueId");

            foreach (var trackName in trackNames)
            {
                if (!TryGetPropertyCI(tracksContainer, trackName, out var arr)) continue;
                if (arr.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName, $"轨道 {trackName} 必须为数组。"));
                    continue;
                }

                int idx = 0;
                foreach (var item in arr.EnumerateArray())
                {
                    string ctx = $"{trackName}[{idx++}]";
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(SkillPackageErrorCode.InvalidManifest, ManifestFileName, $"{ctx} 必须为对象。"));
                        continue;
                    }

                    ValidateTrackItem(trackName, ctx, item, durationUs, markers, options, issues);

                    if (trackName == "motion" && defaultMotionId == "idle_base")
                        defaultMotionId = TryGetString(item, "clipRef") ?? TryGetString(item, "clip") ?? defaultMotionId;
                    if (trackName == "audio" && primaryAudioCue is null)
                        primaryAudioCue = TryGetString(item, "cueRef") ?? TryGetString(item, "cue");
                }
            }

            // 5. SHA-256 checksums verification (only when validating a full archive)
            if (entryHashes is not null)
                ValidateChecksums(root, options, entryHashes, issues);

            string characterId = TryGetString(root, "characterId") ?? "custom";
            return new StageWorkManifest(
                Schema: schema,
                CharacterId: characterId,
                DefaultMotionId: defaultMotionId,
                DurationUs: durationUs,
                MarkersUs: markers,
                AudioCueId: primaryAudioCue);
        }
    }

    private static void ValidateTrackItem(
        string trackName,
        string ctx,
        JsonElement item,
        long durationUs,
        Dictionary<string, long> markers,
        SkillPackageValidationOptions options,
        List<SkillPackageIssue> issues)
    {
        bool hasStart = TryGetInt64(item, "startUs", out long startUs);
        bool hasEnd = TryGetInt64(item, "endUs", out long endUs);

        if (hasStart && (startUs < 0 || (durationUs > 0 && startUs > durationUs)))
            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.startUs={startUs} 越界。"));
        if (hasEnd && (endUs < 0 || (durationUs > 0 && endUs > durationUs)))
            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.endUs={endUs} 越界。"));
        if (hasStart && hasEnd && endUs < startUs)
            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.endUs ({endUs}) 小于 startUs ({startUs})。"));

        if (TryGetInt64(item, "atUs", out long atUs) && (atUs < 0 || (durationUs > 0 && atUs >= durationUs)))
            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.atUs={atUs} 不在 [0, {durationUs})。"));

        if (TryGetInt64(item, "timeUs", out long timeUs) && (timeUs < 0 || (durationUs > 0 && timeUs >= durationUs)))
            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.timeUs={timeUs} 不在 [0, {durationUs})。"));

        if (TryGetInt64(item, "restoreAtUs", out long restoreUs)
            && (restoreUs < 0 || (durationUs > 0 && restoreUs > durationUs) || (hasStart && restoreUs < startUs)))
        {
            issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.restoreAtUs={restoreUs} 越界。"));
        }

        // Marker references
        foreach (var markerField in new[] { "at", "contactAt", "markerRef" })
        {
            if (TryGetPropertyCI(item, markerField, out var mv) && mv.ValueKind != JsonValueKind.Null)
            {
                if (mv.ValueKind == JsonValueKind.String)
                {
                    string name = mv.GetString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(name) && !markers.ContainsKey(name))
                        issues.Add(new(SkillPackageErrorCode.UnknownMarker, ManifestFileName, $"{ctx}.{markerField} 引用未知标记：{name}"));
                }
                else if (mv.ValueKind == JsonValueKind.Number && mv.TryGetInt64(out long rawUs))
                {
                    if (rawUs < 0 || (durationUs > 0 && rawUs > durationUs))
                        issues.Add(new(SkillPackageErrorCode.TimeOutOfBounds, ManifestFileName, $"{ctx}.{markerField}={rawUs} 越界。"));
                }
            }
        }

        // Anchor / slot whitelist
        foreach (var anchorField in new[] { "anchor", "slot" })
        {
            var anchor = TryGetString(item, anchorField);
            if (!string.IsNullOrWhiteSpace(anchor) && !options.AllowedAnchors.Contains(anchor.Trim()))
            {
                issues.Add(new(SkillPackageErrorCode.UnknownAnchor, ManifestFileName, $"{ctx}.{anchorField} 为未知挂点：{anchor}"));
            }
        }

        // Particle budget
        foreach (var pField in new[] { "maxParticles", "particleCount" })
        {
            if (TryGetInt64(item, pField, out long pCount) && (pCount < 0 || pCount > options.MaxParticlesPerCue))
                issues.Add(new(SkillPackageErrorCode.BudgetExceeded, ManifestFileName, $"{ctx}.{pField}={pCount} 超过预算 {options.MaxParticlesPerCue}。"));
        }

        // Security invariants
        if (trackName == "lighting" && TryGetPropertyCI(item, "stageOnly", out var so) && so.ValueKind == JsonValueKind.False)
            issues.Add(new(SkillPackageErrorCode.UnsafeTrackFlag, ManifestFileName, $"{ctx}.stageOnly 不得为 false（禁止修改系统亮度）。"));

        if (trackName == "desktopInteraction" && TryGetPropertyCI(item, "syntheticOnly", out var syn) && syn.ValueKind == JsonValueKind.False)
            issues.Add(new(SkillPackageErrorCode.UnsafeTrackFlag, ManifestFileName, $"{ctx}.syntheticOnly 不得为 false（禁止操作真实桌面文件/窗口）。"));
    }

    private static void ValidateChecksums(
        JsonElement root,
        SkillPackageValidationOptions options,
        Dictionary<string, string> entryHashes,
        List<SkillPackageIssue> issues)
    {
        var declared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (TryGetPropertyCI(root, "checksums", out var csEl) && csEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in csEl.EnumerateObject())
                declared[prop.Name.Replace('\\', '/')] = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? string.Empty : string.Empty;
        }
        else if (TryGetPropertyCI(root, "files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in filesEl.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object) continue;
                var p = TryGetString(f, "path")?.Replace('\\', '/');
                var h = TryGetString(f, "sha256") ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(p))
                    declared[p] = h;
            }
        }
        else if (options.RequireSha256Manifest && entryHashes.Count > 1)
        {
            issues.Add(new(SkillPackageErrorCode.MissingChecksums, ManifestFileName,
                "manifest.json 缺少 checksums / files SHA-256 校验表。"));
            return;
        }

        if (declared.Count == 0 && entryHashes.Count > 1 && options.RequireSha256Manifest)
        {
            issues.Add(new(SkillPackageErrorCode.MissingChecksums, ManifestFileName,
                "SHA-256 校验表为空，无法验证包内依赖文件。"));
            return;
        }

        foreach (var kv in declared)
        {
            string rel = kv.Key;
            string expected = kv.Value.Trim();
            if (!HexSha256Rx.IsMatch(expected))
            {
                issues.Add(new(SkillPackageErrorCode.EntryHashMismatch, rel, $"无效的 SHA-256 格式：{rel}"));
                continue;
            }
            if (!entryHashes.TryGetValue(rel, out var actual))
            {
                issues.Add(new(SkillPackageErrorCode.MissingDeclaredEntry, rel, $"校验表声明的文件缺失：{rel}"));
                continue;
            }
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new(SkillPackageErrorCode.EntryHashMismatch, rel,
                    $"文件 SHA-256 不匹配：{rel}（期望 {expected}，实际 {actual}）。"));
            }
        }

        if (options.RequireSha256Manifest)
        {
            foreach (var rel in entryHashes.Keys)
            {
                if (rel.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!declared.ContainsKey(rel))
                    issues.Add(new(SkillPackageErrorCode.UndeclaredEntry, rel, $"存在未在 SHA-256 校验表中声明的额外文件：{rel}"));
            }
        }
    }

    private static void ScanJsonElementForUnsafeStrings(JsonElement el, string jsonPath, string keyName, List<SkillPackageIssue> issues)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                    ScanJsonElementForUnsafeStrings(prop.Value, $"{jsonPath}.{prop.Name}", prop.Name, issues);
                break;

            case JsonValueKind.Array:
                int i = 0;
                foreach (var item in el.EnumerateArray())
                    ScanJsonElementForUnsafeStrings(item, $"{jsonPath}[{i++}]", keyName, issues);
                break;

            case JsonValueKind.String:
                string val = el.GetString() ?? string.Empty;
                if (val.Length == 0) break;

                if (ExternalUrlRx.IsMatch(val) || val.StartsWith("//", StringComparison.Ordinal))
                {
                    issues.Add(new(SkillPackageErrorCode.ExternalUrlForbidden, ManifestFileName,
                        $"{jsonPath} 包含禁止的外部 URL/协议。"));
                }

                if (AbsoluteLocalPathRx.IsMatch(val)
                    || (PathLikeJsonKeys.Contains(keyName) && (val.StartsWith('/') || val.StartsWith('\\') || HasParentTraversal(val))))
                {
                    issues.Add(new(SkillPackageErrorCode.AbsolutePathForbidden, ManifestFileName,
                        $"{jsonPath} 包含禁止的绝对路径或目录穿越。"));
                }

                if (ScriptContentRx.IsMatch(val))
                {
                    issues.Add(new(SkillPackageErrorCode.ScriptContentForbidden, ManifestFileName,
                        $"{jsonPath} 包含禁止的脚本/代码执行片段。"));
                }
                break;
        }
    }

    private static bool HasParentTraversal(string value)
    {
        var parts = value.Split('/', '\\');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "..") return true;
        }
        return false;
    }

    public static bool TryNormalizeSafeEntryPath(string rawName, string virtualRoot, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(rawName))
        {
            error = "条目路径为空。";
            return false;
        }

        if (rawName.IndexOf('\0') >= 0 || rawName.Any(ch => char.IsControl(ch)))
        {
            error = $"条目路径包含控制字符：{rawName}";
            return false;
        }

        if (rawName.StartsWith('/') || rawName.StartsWith('\\') || rawName.Contains(':'))
        {
            error = $"条目路径不得为绝对路径或包含盘符/ADS 冒号：{rawName}";
            return false;
        }

        string slash = rawName.Replace('\\', '/');
        var segments = slash.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0 || seg == "." || seg == "..")
            {
                error = $"检测到非法路径穿越或空段：{rawName}";
                return false;
            }
            if (seg.EndsWith(' ') || seg.EndsWith('.'))
            {
                error = $"条目段不得以空格或点结尾：{rawName}";
                return false;
            }
            string stem = Path.GetFileNameWithoutExtension(seg);
            if (ReservedWindowsNames.Contains(stem))
            {
                error = $"条目名命中 Windows 保留设备名：{rawName}";
                return false;
            }
        }

        string rootPrefix = virtualRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(virtualRoot, string.Join(Path.DirectorySeparatorChar, segments)));
        }
        catch (Exception)
        {
            error = $"无法规范化条目路径：{rawName}";
            return false;
        }

        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"检测到 Zip-Slip 越界路径：{rawName}";
            return false;
        }

        normalized = string.Join('/', segments);
        return true;
    }

    private readonly record struct CanaryMatcher(byte[] Utf8Lower, byte[] Utf16LeLower, int MaxByteLength);

    private static List<CanaryMatcher> BuildCanaryMatchers(IReadOnlyList<string>? tokens)
    {
        var list = new List<CanaryMatcher>();
        if (tokens is null) return list;
        foreach (var t in tokens)
        {
            if (string.IsNullOrEmpty(t)) continue;
            var lower = t.ToLowerInvariant();
            var u8 = Encoding.UTF8.GetBytes(lower);
            var u16 = Encoding.Unicode.GetBytes(lower);
            list.Add(new CanaryMatcher(u8, u16, Math.Max(u8.Length, u16.Length)));
        }
        return list;
    }

    private static bool MatchesAnyCanary(byte[] data, List<CanaryMatcher> canaries)
    {
        if (canaries.Count == 0 || data.Length == 0) return false;
        // Fold ASCII A-Z -> a-z for UTF-8 (high-bit multi-byte UTF-8 sequences are untouched).
        var foldedUtf8 = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            foldedUtf8[i] = b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
        }

        // Fold ASCII A-Z only when immediately followed by 0x00 (UTF-16LE code unit U+0041..U+005A).
        var foldedUtf16 = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            bool isUtf16AsciiUpper = b is >= (byte)'A' and <= (byte)'Z' && i + 1 < data.Length && data[i + 1] == 0;
            foldedUtf16[i] = isUtf16AsciiUpper ? (byte)(b + 32) : b;
        }

        var span8 = foldedUtf8.AsSpan();
        var span16 = foldedUtf16.AsSpan();
        foreach (var c in canaries)
        {
            if (c.Utf8Lower.Length > 0 && span8.IndexOf(c.Utf8Lower) >= 0) return true;
            if (c.Utf16LeLower.Length > 0 && span16.IndexOf(c.Utf16LeLower) >= 0) return true;
        }
        return false;
    }

    private static string ExtractPrintableAscii(byte[] data)
    {
        var sb = new StringBuilder(Math.Min(data.Length, 4096));
        int run = 0;
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b is >= 32 and <= 126 or (byte)'\t' or (byte)'\n' or (byte)'\r')
            {
                sb.Append((char)b);
                run++;
            }
            else if (run > 0)
            {
                sb.Append(' ');
                run = 0;
            }
        }
        return sb.ToString();
    }

    private static string ComputeSha256Hex(Stream stream)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static bool TryGetPropertyCI(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        TryGetPropertyCI(obj, name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool TryGetInt64(JsonElement obj, string name, out long value)
    {
        if (TryGetPropertyCI(obj, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value))
            return true;
        value = 0;
        return false;
    }
}
