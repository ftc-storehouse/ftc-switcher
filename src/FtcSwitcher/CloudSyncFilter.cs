using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FtcSwitcher;

/// <summary>
/// Smart filtering, deterministic Skill ZIP bundling, Zip-Slip-safe extraction,
/// and cross-machine <c>${FTC_USER_HOME}</c> path normalization.
/// </summary>
internal static class CloudSyncFilter
{
    public const string UserHomePlaceholder = "${FTC_USER_HOME}";
    private static readonly DateTimeOffset FixedZipEntryTimestamp = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly HashSet<string> DefaultExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".venv", "venv", "__pycache__", ".git", ".svn", ".hg",
        ".codex-baseline", "dist", "build", ".next", ".nuxt", ".turbo",
        ".cache", "cache", "compile-cache", "bin", "obj", ".pnpm-store",
        "playwright-browsers", "playwright-report", "test-results", ".playwright",
        "chromium", "chrome-win", "firefox", "webkit",
        "logs", "tmp", ".tmp", "temp", "crashes", "downloads", "attachments",
        "test", "tests", "__tests__", "fixtures", "vendor", "third_party", "target", "coverage",
        ".cursor", ".opencode", ".factory", ".gbrain", ".hermes", ".kiro", ".slate", ".openclaw"
    };

    public static readonly HashSet<string> DefaultExcludedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pyd", ".so", ".dylib", ".pdb", ".wasm", ".bin", ".msi", ".cab",
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".whl", ".apk", ".dmg", ".iso",
        ".sqlite-wal", ".sqlite-shm", ".log", ".tmp", ".bak", ".lock"
    };

    public static readonly HashSet<string> DefaultExcludedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "stage-calibration.json"
    };

    public static readonly HashSet<string> AllowedLockFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".skill-lock.json", "skills-lock.json"
    };

    public static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    public static bool ShouldExcludeDirectory(string dirName, IReadOnlySet<string>? extraExcludedDirs = null)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return true;
        if (DefaultExcludedDirNames.Contains(dirName)) return true;
        if (extraExcludedDirs is not null && extraExcludedDirs.Contains(dirName)) return true;
        return false;
    }

    public static bool ShouldExcludeFile(string filePath, long fileSizeBytes, long maxFileSizeBytes, out string reason)
    {
        reason = string.Empty;
        var name = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(name)) { reason = "空文件名"; return true; }
        if (DefaultExcludedFileNames.Contains(name))
        {
            reason = $"已过滤本机校准/设备私有文件 ({name})";
            return true;
        }
        if (AllowedLockFileNames.Contains(name))
        {
            if (fileSizeBytes > maxFileSizeBytes) { reason = $"超过大小上限 ({FormatBytes(fileSizeBytes)})"; return true; }
            return false;
        }
        var ext = Path.GetExtension(name);
        if (!string.IsNullOrEmpty(ext) && DefaultExcludedExtensions.Contains(ext))
        {
            reason = $"已过滤二进制/缓存扩展名 ({ext})";
            return true;
        }
        if (fileSizeBytes > maxFileSizeBytes)
        {
            reason = $"超大文件已自动跳过 ({FormatBytes(fileSizeBytes)} > {FormatBytes(maxFileSizeBytes)})";
            return true;
        }
        return false;
    }

    /// <summary>
    /// Scans a skill directory recursively (never following NTFS junctions/symlinks, excluding heavy
    /// dependencies and large binaries) and builds a deterministic ZIP archive plus content SHA-256.
    /// </summary>
    public static bool TryPackSkillDirectory(
        string skillDirPath,
        string agentId,
        string skillName,
        long maxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs,
        out byte[] zipBytes,
        out string contentSha256,
        out DateTime latestMtimeUtc,
        out int includedFileCount,
        List<CloudSyncSkippedFile> skippedFiles)
    {
        zipBytes = [];
        contentSha256 = string.Empty;
        latestMtimeUtc = DateTime.MinValue;
        includedFileCount = 0;

        if (!Directory.Exists(skillDirPath) || IsReparsePoint(skillDirPath))
            return false;

        var fullRoot = Path.GetFullPath(skillDirPath);
        var entries = new List<(string RelPath, string FullPath, DateTime MtimeUtc, long SizeBytes)>();
        CollectFilteredFiles(fullRoot, fullRoot, agentId, skillName, maxFileSizeBytes, extraExcludedDirs, entries, skippedFiles);

        if (entries.Count == 0)
            return false;

        // Hard cap total packed skill ZIP size (default 10 MB when MaxSingleFileMb=5) so mega-repo skills never stall cloud sync
        var maxZipBytes = Math.Max(4L * 1024 * 1024, maxFileSizeBytes * 2L);
        long totalRawBytes = 0;
        for (int i = 0; i < entries.Count; i++) totalRawBytes += entries[i].SizeBytes;
        if (totalRawBytes > maxZipBytes * 6L)
        {
            skippedFiles.Add(new CloudSyncSkippedFile(
                agentId, skillName, "(整包)", totalRawBytes,
                $"技能源码总体积过大 ({FormatBytes(totalRawBytes)})，已自动跳过以保障云同步秒级完成"));
            return false;
        }

        entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelPath, b.RelPath));

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var item in entries)
            {
                byte[] fileBytes;
                try { fileBytes = AtomicIo.ReadBytesShared(item.FullPath); }
                catch { continue; }

                if (item.MtimeUtc > latestMtimeUtc) latestMtimeUtc = item.MtimeUtc;

                var relBytes = AtomicIo.Utf8NoBom.GetBytes(item.RelPath + "\0");
                hasher.AppendData(relBytes);
                hasher.AppendData(fileBytes);
                hasher.AppendData(BitConverter.GetBytes(fileBytes.Length));

                var ze = archive.CreateEntry(item.RelPath, CompressionLevel.Fastest);
                ze.LastWriteTime = FixedZipEntryTimestamp;
                using var es = ze.Open();
                es.Write(fileBytes, 0, fileBytes.Length);
                includedFileCount++;
            }
        }

        if (includedFileCount == 0)
            return false;

        var packed = ms.ToArray();
        if (packed.Length > maxZipBytes)
        {
            skippedFiles.Add(new CloudSyncSkippedFile(
                agentId, skillName, $"{skillName}.zip", packed.Length,
                $"技能压缩包超过同步上限 ({FormatBytes(packed.Length)} > {FormatBytes(maxZipBytes)})，已自动跳过避免上传超时"));
            return false;
        }

        if (latestMtimeUtc == DateTime.MinValue) latestMtimeUtc = DateTime.UtcNow;
        zipBytes = packed;
        contentSha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        return true;
    }

    private static void CollectFilteredFiles(
        string rootDir,
        string currentDir,
        string agentId,
        string skillName,
        long maxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs,
        List<(string RelPath, string FullPath, DateTime MtimeUtc, long SizeBytes)> results,
        List<CloudSyncSkippedFile> skippedFiles)
    {
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(currentDir); }
        catch { return; }

        foreach (var file in files)
        {
            try
            {
                if (IsReparsePoint(file)) continue;
                var fi = new FileInfo(file);
                if (!fi.Exists) continue;
                var rel = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
                if (ShouldExcludeFile(file, fi.Length, maxFileSizeBytes, out var reason))
                {
                    if (fi.Length > maxFileSizeBytes)
                        skippedFiles.Add(new CloudSyncSkippedFile(agentId, skillName, rel, fi.Length, reason));
                    continue;
                }
                results.Add((rel, file, fi.LastWriteTimeUtc, fi.Length));
            }
            catch { }
        }

        IEnumerable<string> subDirs;
        try { subDirs = Directory.EnumerateDirectories(currentDir); }
        catch { return; }

        foreach (var sub in subDirs)
        {
            try
            {
                if (IsReparsePoint(sub)) continue;
                var name = Path.GetFileName(sub);
                if (ShouldExcludeDirectory(name, extraExcludedDirs))
                    continue;
                CollectFilteredFiles(rootDir, sub, agentId, skillName, maxFileSizeBytes, extraExcludedDirs, results, skippedFiles);
            }
            catch { }
        }
    }

    /// <summary>
    /// Safely extracts a Skill ZIP into <paramref name="targetDir"/> with strict Zip-Slip protection.
    /// Preserves excluded local runtime folders (e.g. <c>node_modules</c>, <c>.venv</c>) while
    /// updating/adding all synced skill files.
    /// </summary>
    public static int ExtractSkillZipSafely(byte[] zipBytes, string targetDir)
    {
        var fullTarget = Path.GetFullPath(targetDir);
        Directory.CreateDirectory(fullTarget);
        var targetPrefix = fullTarget.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        int written = 0;
        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            var entryName = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(entryName) || entryName.EndsWith('/')) continue;
            if (entryName.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException($"检测到非法 ZIP 路径穿越条目：{entry.FullName}");

            var destPath = Path.GetFullPath(Path.Combine(fullTarget, entryName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"检测到非法 ZIP 解压目标：{entry.FullName}");

            using var es = entry.Open();
            using var buf = new MemoryStream();
            es.CopyTo(buf);
            AtomicIo.WriteBytes(destPath, buf.ToArray());
            written++;
        }

        return written;
    }

    /// <summary>
    /// Replaces machine-specific user profile paths with portable <c>${FTC_USER_HOME}</c>
    /// before uploading MCP configs, preserving JSON escaped backslashes and forward slashes.
    /// </summary>
    public static string NormalizeUserHomeForUpload(string content, string? userHomeOverride = null)
    {
        if (string.IsNullOrEmpty(content)) return content;
        var home = Path.GetFullPath(string.IsNullOrWhiteSpace(userHomeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHomeOverride).TrimEnd('\\', '/');
        if (home.Length < 3) return content;

        var escapedBackslash = home.Replace("\\", "\\\\");
        var forwardSlash = home.Replace('\\', '/');

        var result = content;
        // Replace JSON-escaped \\ first (longer match), then raw \ and /
        result = ReplaceIgnoreCase(result, escapedBackslash, UserHomePlaceholder);
        result = ReplaceIgnoreCase(result, home, UserHomePlaceholder);
        result = ReplaceIgnoreCase(result, forwardSlash, UserHomePlaceholder);
        return result;
    }

    /// <summary>
    /// Restores <c>${FTC_USER_HOME}</c> back into the local machine's user home path,
    /// adapting slash style to JSON vs TOML/YAML safely.
    /// </summary>
    public static string ExpandUserHomeOnDownload(string content, bool jsonEscapeBackslashes, string? userHomeOverride = null)
    {
        if (string.IsNullOrEmpty(content) || !content.Contains(UserHomePlaceholder, StringComparison.Ordinal))
            return content;
        var home = Path.GetFullPath(string.IsNullOrWhiteSpace(userHomeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHomeOverride).TrimEnd('\\', '/');

        var sb = new StringBuilder(content.Length + 64);
        int idx = 0;
        var escapedBackslashHome = home.Replace("\\", "\\\\");
        var forwardHome = home.Replace('\\', '/');

        while (idx < content.Length)
        {
            var hit = content.IndexOf(UserHomePlaceholder, idx, StringComparison.Ordinal);
            if (hit < 0)
            {
                sb.Append(content, idx, content.Length - idx);
                break;
            }
            sb.Append(content, idx, hit - idx);
            var after = hit + UserHomePlaceholder.Length;
            var hasDoubleBackslash = after + 1 < content.Length && content[after] == '\\' && content[after + 1] == '\\';
            var hasForwardSlash = after < content.Length && content[after] == '/';
            var hasSingleBackslash = !hasDoubleBackslash && after < content.Length && content[after] == '\\';

            if (hasDoubleBackslash) sb.Append(escapedBackslashHome);
            else if (hasForwardSlash) sb.Append(forwardHome);
            else if (hasSingleBackslash) sb.Append(jsonEscapeBackslashes ? escapedBackslashHome : home);
            else sb.Append(jsonEscapeBackslashes ? escapedBackslashHome : home);

            idx = after;
        }
        return sb.ToString();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    private static string ReplaceIgnoreCase(string input, string search, string replacement)
    {
        if (string.IsNullOrEmpty(search)) return input;
        int idx = input.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return input;
        var sb = new StringBuilder(input.Length);
        int pos = 0;
        while (idx >= 0)
        {
            sb.Append(input, pos, idx - pos);
            sb.Append(replacement);
            pos = idx + search.Length;
            idx = input.IndexOf(search, pos, StringComparison.OrdinalIgnoreCase);
        }
        sb.Append(input, pos, input.Length - pos);
        return sb.ToString();
    }
}
