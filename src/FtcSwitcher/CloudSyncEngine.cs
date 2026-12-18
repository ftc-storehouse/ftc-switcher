using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FtcSwitcher.Sync;

namespace FtcSwitcher;

internal enum CloudSyncDirection
{
    Auto = 0,
    Push = 1,
    Pull = 2
}

internal sealed record CloudSyncVaultSetupResult(
    bool Ok,
    string Message,
    string? SecretKey,
    string? KeyId,
    int FormatVersion,
    bool RemotePathsEncrypted);

internal sealed record CloudSyncRotateKeyResult(
    bool Ok,
    string Message,
    int RewrappedDekCount,
    int ReencryptedPathCount,
    string? SecretKey,
    string? ConflictSnapshotPath = null);

internal sealed record CloudSyncMigrationResult(
    bool Ok,
    string Message,
    string? BackupDirectory,
    int MigratedFileCount,
    string? SecretKey,
    string? ConflictSnapshotPath = null);

/// <summary>
/// Orchestrates 3-state incremental synchronization between local multi-agent assets,
/// pluggable storage backends (<see cref="ICloudStorageProvider"/>: Google Drive / WebDAV / S3-compatible R2),
/// optional Notion personal memory mirror, mandatory SR-0 v2 E2E encryption for credentials
/// (Argon2id 2SKD + per-object DEK envelope + encrypted remote paths + read-only legacy PBKDF2-SHA256 fallback),
/// <c>ETag</c>/<c>If-Match</c> optimistic locking on <c>manifest.json</c> with local conflict snapshots,
/// entry-level memory merging, automatic local rollback snapshots, and cross-agent personal memory injection.
/// </summary>
internal static class CloudSyncEngine
{
    public const string ManifestRelPath = "manifest.json";
    public const string PassphraseCheckRelPath = "passphrase-check.enc";
    public const string AboutMeJsonRelPath = "memory/about-me.json";
    public const string AboutMeMdRelPath = "memory/about-me.md";
    public const string CasRootPrefix = "cas";

    private static readonly SemaphoreSlim SyncGate = new(1, 1);
    private static readonly object WatcherLifecycleLock = new();
    private static LocalSyncChangeWatcher? _activeChangeWatcher;
    private const int MaxParallelTransfers = 6;
    private static DateTime _lastSuccessUtc = DateTime.MinValue;

    public static bool IsSyncRunning => SyncGate.CurrentCount == 0;

    public static bool IsChangeWatcherRunning
    {
        get
        {
            lock (WatcherLifecycleLock)
                return _activeChangeWatcher is { IsWatching: true };
        }
    }

    internal static bool IsSensitiveCredentialAsset(string relPath, string? category, bool markedSensitive)
    {
        if (markedSensitive) return true;

        var cat = (category ?? string.Empty).Trim();
        if (cat.Equals("accounts", StringComparison.OrdinalIgnoreCase)
            || cat.Equals("mcp", StringComparison.OrdinalIgnoreCase)
            || cat.Equals("oauth", StringComparison.OrdinalIgnoreCase)
            || cat.Equals("credentials", StringComparison.OrdinalIgnoreCase))
            return true;

        var norm = (relPath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        if (norm.StartsWith("accounts/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("mcp/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("oauth/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("credentials/", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!norm.StartsWith("skills/", StringComparison.OrdinalIgnoreCase)
            && !norm.StartsWith("memory/", StringComparison.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(norm);
            if (fileName.Equals("auth.json", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("oauth", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("token", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("secret", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("credential", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static (ICloudStorageProvider? Provider, string? NotConfiguredReason) ResolveStorageProvider(
        CloudSyncConfig config,
        string? appDataOverride,
        ICloudStorageProvider? storageOverride = null)
    {
        if (storageOverride is not null)
            return (storageOverride, null);

        switch (config.StorageBackend)
        {
            case CloudStorageBackendKind.WebDav:
                if (!config.WebDav.IsConfigured)
                    return (null, "尚未配置 WebDAV 服务地址。请先填写 WebDAV 配置后再执行同步。");
                try
                {
                    return (new WebDavSyncProvider(config.WebDav), null);
                }
                catch (Exception ex)
                {
                    return (null, $"WebDAV 配置无效：{ex.Message}");
                }

            case CloudStorageBackendKind.S3Compatible:
                if (!config.S3.IsConfigured)
                    return (null, "尚未完整配置 S3 / Cloudflare R2 参数（Endpoint、Bucket、Access Key ID、Secret Access Key）。");
                try
                {
                    return (new S3CompatibleSyncProvider(config.S3), null);
                }
                catch (Exception ex)
                {
                    return (null, $"S3 / R2 配置无效：{ex.Message}");
                }

            case CloudStorageBackendKind.GoogleDrive:
            default:
                var account = GoogleCloudAuthService.LoadAccount(appDataOverride);
                if (account is null)
                    return (null, "尚未登录 Google 云同步账号。请先登录账号，或切换至 WebDAV / S3 (R2) 存储后端后再执行同步。");
                return (new GoogleDriveSyncProvider(appDataOverride), null);
        }
    }

    public static async Task<(bool Ok, string Message)> TestStorageConnectionAsync(
        CloudSyncConfig config,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        var (storage, err) = ResolveStorageProvider(config, appDataOverride, storageOverride);
        if (storage is null)
            return (false, err ?? "尚未配置云存储后端。");

        try
        {
            var root = await storage.EnsureRootAsync(ct).ConfigureAwait(false);
            return (true, $"已成功连接 {storage.ProviderName}（根目录：{root}）。");
        }
        catch (Exception ex)
        {
            return (false, $"连接 {storage.ProviderName} 失败：{ex.Message}");
        }
    }

    public static async Task<CloudSyncRunResult> SyncAsync(
        CloudSyncDirection direction = CloudSyncDirection.Auto,
        string trigger = "manual",
        Action<string>? onProgress = null,
        CancellationToken ct = default,
        string? appDataOverride = null,
        string? userHomeOverride = null,
        ICloudStorageProvider? storageOverride = null,
        NotionMemorySyncProvider? notionOverride = null)
    {
        var result = new CloudSyncRunResult { StartedUtc = DateTime.UtcNow };
        if (string.Equals(trigger, "startup", StringComparison.OrdinalIgnoreCase)
            && storageOverride is null
            && (DateTime.UtcNow - _lastSuccessUtc) < TimeSpan.FromSeconds(45))
        {
            result.Success = true;
            result.Message = "刚刚已完成同步，已跳过重复开机同步。";
            result.FinishedUtc = DateTime.UtcNow;
            return result;
        }

        if (!await SyncGate.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))
        {
            result.Success = false;
            result.Message = "已有云同步任务正在运行中，请稍候。";
            result.FinishedUtc = DateTime.UtcNow;
            return result;
        }

        byte[]? encryptionKey = null;
        byte[]? pathKey = null;
        byte[]? runCasDek = null;
        CasChunkStore? runEncryptedCasStore = null;
        CasChunkStore? runPlainCasStore = null;
        using var casInitLock = new SemaphoreSlim(1, 1);

        try
        {
            var config = CloudSyncConfig.Load(appDataOverride);
            var (storage, notConfiguredReason) = ResolveStorageProvider(config, appDataOverride, storageOverride);

            // Allow Notion-only personal memory sync even when primary cloud storage is not configured
            if (storage is null)
            {
                if (config.Notion.Enabled && config.Notion.IsConfigured)
                {
                    onProgress?.Invoke("未配置主云存储后端，仅执行 Notion 个人记忆同步…");
                    var notionOnly = await RunNotionAndInjectOnlyAsync(config, result, onProgress, ct, appDataOverride, userHomeOverride, notionOverride).ConfigureAwait(false);
                    AppendHistory(notionOnly, trigger, appDataOverride);
                    return notionOnly;
                }

                result.Success = false;
                result.Message = notConfiguredReason ?? "尚未配置云同步后端。";
                result.FinishedUtc = DateTime.UtcNow;
                return result;
            }

            onProgress?.Invoke($"正在连接 {storage.ProviderName}…");
            await storage.EnsureRootAsync(ct).ConfigureAwait(false);

            // 1. Load remote manifest (with ETag for S-04 If-Match optimistic locking) & local baseline
            onProgress?.Invoke("正在拉取云端同步清单 manifest.json…");
            var remoteManifestDownload = await storage.DownloadWithETagAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
            var remoteManifestBytes = remoteManifestDownload?.Bytes;
            string? currentManifestETag = remoteManifestDownload?.ETag;
            string? currentManifestFileId = remoteManifestDownload?.FileId;

            CloudSyncManifest remoteManifest;
            if (remoteManifestBytes is { Length: > 0 })
            {
                remoteManifest = JsonSerializer.Deserialize<CloudSyncManifest>(remoteManifestBytes, JsonRead.Indented) ?? new CloudSyncManifest();
                remoteManifest.Files ??= [];
            }
            else
            {
                remoteManifest = new CloudSyncManifest { LastDeviceId = config.DeviceId };
            }

            var baseline = CloudSyncBaselineState.Load(appDataOverride);
            bool isFirstSyncOnDevice = baseline is null;
            baseline ??= new CloudSyncBaselineState { DeviceId = config.DeviceId };

            // 2. Check E2E encryption vault readiness (SR-0 v2 Argon2id+DEK & legacy v1 PBKDF2 read-only)
            byte[]? encryptionSalt = null;
            int localVaultFormatVersion = 0;

            bool remoteHasLegacyV1 = (remoteManifest.PassphraseEnabled && remoteManifest.EncryptionVersion <= CloudSyncCrypto.FormatVersionLegacy)
                || remoteManifest.Files.Any(f => f.Encrypted && !f.Deleted && (f.EncryptionVersion <= CloudSyncCrypto.FormatVersionLegacy || f.WrappedDek is null));
            if (remoteHasLegacyV1)
                result.LegacyEncryptionDetected = true;

            bool remoteRequiresKey = remoteManifest.PassphraseEnabled
                || remoteManifest.RemotePathsEncrypted
                || remoteManifest.Files.Any(f => (f.Encrypted || !string.IsNullOrWhiteSpace(f.EncryptedRelPath)) && !f.Deleted);

            if (CloudSyncCrypto.TryGetCachedVaultKeys(config, out var cachedKek, out var cachedPathKey, out var cachedVer, out _))
            {
                encryptionKey = cachedKek;
                pathKey = cachedPathKey.Length == CloudSyncCrypto.KeySizeBytes ? cachedPathKey : null;
                localVaultFormatVersion = cachedVer;
                if (localVaultFormatVersion == CloudSyncCrypto.FormatVersionLegacy)
                    result.LegacyEncryptionDetected = true;
                if (!string.IsNullOrWhiteSpace(config.PassphraseSaltBase64))
                    try { encryptionSalt = Convert.FromBase64String(config.PassphraseSaltBase64); } catch { }
            }
            else if (remoteRequiresKey)
            {
                result.Success = false;
                result.NeedsPassphraseUnlock = true;
                result.Message = remoteManifest.SecretKeyRequired
                    ? "云端保险库已启用 2SKD 端到端加密，请先输入同步主密码与 128-bit Secret Key 解锁。"
                    : "云端已启用主密码端到端加密，请先输入同步主密码解锁。";
                result.FinishedUtc = DateTime.UtcNow;
                return result;
            }

            // Detect master password rotation on another device via KeyId mismatch
            if (remoteManifest.EncryptionVersion == CloudSyncCrypto.FormatVersionV2
                && !string.IsNullOrWhiteSpace(remoteManifest.KeyId)
                && !string.IsNullOrWhiteSpace(config.KeyId)
                && !string.Equals(remoteManifest.KeyId, config.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                result.Success = false;
                result.NeedsPassphraseUnlock = true;
                result.Message = "云端主密码已在其他设备变更，请使用新主密码重新解锁。";
                result.FinishedUtc = DateTime.UtcNow;
                return result;
            }

            bool effectiveEncryptRemotePaths = (remoteManifest.RemotePathsEncrypted || config.EncryptRemotePaths)
                && localVaultFormatVersion == CloudSyncCrypto.FormatVersionV2
                && pathKey is { Length: CloudSyncCrypto.KeySizeBytes };

            if (remoteManifest.RemotePathsEncrypted && pathKey is not { Length: CloudSyncCrypto.KeySizeBytes })
            {
                result.Success = false;
                result.NeedsPassphraseUnlock = true;
                result.Message = "云端已启用文件名/目录密文封装，请重新输入主密码（及 Secret Key）解锁路径密钥。";
                result.FinishedUtc = DateTime.UtcNow;
                return result;
            }

            if (config.EncryptMcpSecrets
                && localVaultFormatVersion == CloudSyncCrypto.FormatVersionV2
                && encryptionKey is { Length: CloudSyncCrypto.KeySizeBytes }
                && encryptionSalt is { Length: >= 8 }
                && !remoteManifest.PassphraseEnabled)
            {
                var p = new Argon2Params(config.Argon2MemoryKiB, config.Argon2Iterations, config.Argon2Parallelism);
                var keyId = string.IsNullOrWhiteSpace(config.KeyId) ? CloudSyncCrypto.ComputeKeyId(encryptionKey) : config.KeyId;
                var verifier = CloudSyncCrypto.CreatePassphraseVerifierV2(encryptionKey, encryptionSalt, p, config.RequireSecretKey, keyId);
                await storage.UploadByRelPathAsync(PassphraseCheckRelPath, verifier, "application/json", null, ct).ConfigureAwait(false);
                remoteManifest.SchemaVersion = 2;
                remoteManifest.PassphraseEnabled = true;
                remoteManifest.PassphraseSaltBase64 = Convert.ToBase64String(encryptionSalt);
                remoteManifest.EncryptionVersion = CloudSyncCrypto.FormatVersionV2;
                remoteManifest.KdfAlgorithm = string.IsNullOrWhiteSpace(config.KdfAlgorithm)
                    ? (config.RequireSecretKey ? CloudSyncCrypto.KdfArgon2id2Skd : CloudSyncCrypto.KdfArgon2id)
                    : config.KdfAlgorithm;
                remoteManifest.Argon2MemoryKiB = p.MemoryKiB;
                remoteManifest.Argon2Iterations = p.Iterations;
                remoteManifest.Argon2Parallelism = p.Parallelism;
                remoteManifest.SecretKeyRequired = config.RequireSecretKey;
                remoteManifest.RemotePathsEncrypted = effectiveEncryptRemotePaths;
                remoteManifest.KeyId = keyId;
            }

            // Decrypt opaque remote paths in manifest into canonical logical paths in memory
            var remoteMap = new Dictionary<string, CloudSyncFileEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawEntry in remoteManifest.Files)
            {
                var entry = CloneFileEntry(rawEntry);
                if (!string.IsNullOrWhiteSpace(entry.EncryptedRelPath))
                {
                    if (pathKey is not { Length: CloudSyncCrypto.KeySizeBytes }
                        || string.IsNullOrWhiteSpace(entry.StorageRelPath)
                        || !CloudSyncCrypto.TryDecryptRelPath(entry.EncryptedRelPath, pathKey, entry.StorageRelPath, out var decryptedRelPath))
                    {
                        result.Success = false;
                        result.NeedsPassphraseUnlock = true;
                        result.Message = "无法解密云端密文文件名，请确认主密码与 Secret Key 是否正确。";
                        result.FinishedUtc = DateTime.UtcNow;
                        return result;
                    }
                    entry.RelPath = decryptedRelPath;
                }

                if (!string.IsNullOrWhiteSpace(entry.RelPath))
                    remoteMap[entry.RelPath] = entry;
            }

            var snapshotSession = new LocalSnapshotSession(appDataOverride, $"sync-{trigger}");
            var newManifestMap = new Dictionary<string, CloudSyncFileEntry>(remoteMap, StringComparer.OrdinalIgnoreCase);
            var newBaselineMap = new Dictionary<string, CloudSyncFileEntry>(baseline.Files, StringComparer.OrdinalIgnoreCase);
            bool manifestDirty = false;

            // 3. Synchronize Unified "About Me" Personal Memory (entry-level merge + optional Notion + Agent injection)
            if (config.SyncPersonalMemory)
            {
                onProgress?.Invoke("正在合并「关于我的记忆」…");
                var memDirty = await SyncPersonalMemoryAsync(
                    config, direction, storage, notionOverride,
                    remoteMap, newManifestMap, newBaselineMap,
                    effectiveEncryptRemotePaths, pathKey,
                    snapshotSession, result, onProgress, ct, appDataOverride, userHomeOverride).ConfigureAwait(false);
                if (memDirty) manifestDirty = true;
            }

            // 4. Scan local Skills, MCP, Native Memories, Rules & Hooks, and Saved Accounts
            onProgress?.Invoke("正在扫描本机各 Agent 的 Skill / MCP / 记忆 / 已登录账号…");
            var localAssets = AgentSyncAdapters.ScanLocalAssets(config, result.SkippedLargeFiles, userHomeOverride, appDataOverride);

            // 5. Three-state diff & parallel reconcile across all non-about-me assets
            var allPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in localAssets.Keys) allPaths.Add(k);
            foreach (var k in remoteMap.Keys)
            {
                if (!k.Equals(AboutMeJsonRelPath, StringComparison.OrdinalIgnoreCase)
                    && !k.Equals(AboutMeMdRelPath, StringComparison.OrdinalIgnoreCase)
                    && IsAgentManagedSyncPath(k))
                    allPaths.Add(k);
            }

            var workItems = new List<(string RelPath, SyncOp Decision, LocalSyncAsset? Local, CloudSyncFileEntry? Remote, CloudSyncFileEntry? BaseEntry)>();
            foreach (var relPath in allPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                localAssets.TryGetValue(relPath, out var local);
                remoteMap.TryGetValue(relPath, out var remote);
                baseline.Files.TryGetValue(relPath, out var baseEntry);

                bool remoteActive = remote is not null && !remote.Deleted;
                bool localExists = local is not null;

                if (localExists && remoteActive && string.Equals(local!.Sha256, remote!.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    newBaselineMap[relPath] = CloneFileEntry(remote);
                    continue;
                }

                var decision = DecideAction(direction, isFirstSyncOnDevice, local, remote, baseEntry);
                if (decision != SyncOp.None)
                    workItems.Add((relPath, decision, local, remote, baseEntry));
            }

            bool canEncryptV2 = config.EncryptMcpSecrets
                && localVaultFormatVersion == CloudSyncCrypto.FormatVersionV2
                && encryptionKey is { Length: CloudSyncCrypto.KeySizeBytes };
            long casThresholdBytes = ResolveCasThresholdBytes(config);

            async Task<(CasChunkStore Store, byte[]? CasDek)> GetOrCreateRunCasStoreAsync(bool encrypted, CancellationToken token)
            {
                await casInitLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (encrypted)
                    {
                        if (runEncryptedCasStore is null)
                        {
                            runCasDek = ResolveOrCreateVaultCasDek(remoteMap, encryptionKey!);
                            runEncryptedCasStore = new CasChunkStore(storage, new CasStoreOptions
                            {
                                RootPrefix = CasRootPrefix,
                                EncryptionKey = runCasDek,
                                SkipCompressionIfLarger = true,
                                LocalIndexPath = CloudSyncPaths.GetCasIndexPath(appDataOverride)
                            });
                            await runEncryptedCasStore.InitializeAsync(token).ConfigureAwait(false);
                        }
                        return (runEncryptedCasStore, runCasDek);
                    }

                    if (runPlainCasStore is null)
                    {
                        runPlainCasStore = new CasChunkStore(storage, new CasStoreOptions
                        {
                            RootPrefix = CasRootPrefix,
                            EncryptionKey = null,
                            SkipCompressionIfLarger = true,
                            LocalIndexPath = CloudSyncPaths.GetCasIndexPath(appDataOverride)
                        });
                        await runPlainCasStore.InitializeAsync(token).ConfigureAwait(false);
                    }
                    return (runPlainCasStore, null);
                }
                finally
                {
                    casInitLock.Release();
                }
            }

            // Pre-index required folders in batch (skip blocked plaintext sensitive paths and respect opaque object dirs)
            if (workItems.Count > 0)
            {
                var relDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var w in workItems)
                {
                    if (w.Decision == SyncOp.Upload && w.Local is not null)
                    {
                        bool sensitive = IsSensitiveCredentialAsset(w.RelPath, w.Local.Category, w.Local.ShouldEncryptWhenPassphraseEnabled);
                        if (sensitive && !canEncryptV2) continue;
                        if (config.EnableCasChunkingForLargeAssets && w.Local.Bytes.Length >= casThresholdBytes)
                        {
                            relDirs.Add($"{CasRootPrefix}/recipes");
                            continue;
                        }
                        if (effectiveEncryptRemotePaths)
                        {
                            if (!string.IsNullOrWhiteSpace(w.Remote?.StorageRelPath))
                                AddParentDir(relDirs, w.Remote.StorageRelPath);
                            else
                                relDirs.Add("objects");
                            continue;
                        }
                    }

                    if (w.Decision == SyncOp.Download && w.Remote is { IsCasChunked: true })
                    {
                        var recipePath = !string.IsNullOrWhiteSpace(w.Remote.CasRecipeRelPath)
                            ? w.Remote.CasRecipeRelPath
                            : w.Remote.StorageRelPath;
                        AddParentDir(relDirs, recipePath);
                        continue;
                    }

                    var target = w.Remote?.StorageRelPath ?? w.RelPath;
                    AddParentDir(relDirs, target);
                }

                if (relDirs.Count > 0)
                {
                    onProgress?.Invoke($"正在批量索引云端目录与校验和（待同步 {workItems.Count} 项，6 路并发加速）…");
                    await storage.PreloadFoldersAsync(relDirs, ct).ConfigureAwait(false);
                }
            }

            var stateLock = new object();
            var checkpointLock = new SemaphoreSlim(1, 1);
            int completed = 0;
            int reusedIdentical = 0;
            int failedFiles = 0;
            int totalWork = workItems.Count;
            int dirtySinceCheckpoint = 0;

            async Task FlushCheckpointAsync(bool uploadRemoteManifest, CancellationToken flushCt)
            {
                await checkpointLock.WaitAsync(flushCt).ConfigureAwait(false);
                try
                {
                    CloudSyncManifest outManifest;
                    CloudSyncBaselineState outBase;
                    lock (stateLock)
                    {
                        int outEncVer = remoteManifest.EncryptionVersion > 0
                            ? remoteManifest.EncryptionVersion
                            : (config.EncryptMcpSecrets ? localVaultFormatVersion : 0);
                        bool outPassEnabled = remoteManifest.PassphraseEnabled || (config.EncryptMcpSecrets && encryptionKey is not null);
                        string? outSalt = !string.IsNullOrWhiteSpace(remoteManifest.PassphraseSaltBase64)
                            ? remoteManifest.PassphraseSaltBase64
                            : (config.EncryptMcpSecrets && !string.IsNullOrWhiteSpace(config.PassphraseSaltBase64) ? config.PassphraseSaltBase64 : null);
                        string? outKdf = !string.IsNullOrWhiteSpace(remoteManifest.KdfAlgorithm)
                            ? remoteManifest.KdfAlgorithm
                            : (config.EncryptMcpSecrets && !string.IsNullOrWhiteSpace(config.KdfAlgorithm) ? config.KdfAlgorithm : null);
                        string? outKeyId = !string.IsNullOrWhiteSpace(remoteManifest.KeyId)
                            ? remoteManifest.KeyId
                            : (config.EncryptMcpSecrets && !string.IsNullOrWhiteSpace(config.KeyId) ? config.KeyId : null);

                        var orderedEntries = newManifestMap.Values
                            .OrderBy(f => effectiveEncryptRemotePaths ? (f.StorageRelPath ?? f.RelPath) : f.RelPath, StringComparer.OrdinalIgnoreCase)
                            .Select(f => PrepareEntryForRemoteManifest(f, effectiveEncryptRemotePaths, pathKey))
                            .ToList();

                        outManifest = new CloudSyncManifest
                        {
                            SchemaVersion = (effectiveEncryptRemotePaths || outEncVer == CloudSyncCrypto.FormatVersionV2) ? 2 : 1,
                            UpdatedUtc = DateTime.UtcNow,
                            LastDeviceId = config.DeviceId,
                            PassphraseEnabled = outPassEnabled,
                            PassphraseSaltBase64 = outSalt,
                            EncryptionVersion = outEncVer,
                            KdfAlgorithm = outKdf,
                            Argon2MemoryKiB = remoteManifest.Argon2MemoryKiB > 0 ? remoteManifest.Argon2MemoryKiB : (outEncVer == CloudSyncCrypto.FormatVersionV2 ? config.Argon2MemoryKiB : 0),
                            Argon2Iterations = remoteManifest.Argon2Iterations > 0 ? remoteManifest.Argon2Iterations : (outEncVer == CloudSyncCrypto.FormatVersionV2 ? config.Argon2Iterations : 0),
                            Argon2Parallelism = remoteManifest.Argon2Parallelism > 0 ? remoteManifest.Argon2Parallelism : (outEncVer == CloudSyncCrypto.FormatVersionV2 ? config.Argon2Parallelism : 0),
                            SecretKeyRequired = remoteManifest.SecretKeyRequired || (outEncVer == CloudSyncCrypto.FormatVersionV2 && config.RequireSecretKey),
                            RemotePathsEncrypted = effectiveEncryptRemotePaths,
                            KeyId = outKeyId,
                            Files = orderedEntries
                        };
                        outBase = new CloudSyncBaselineState
                        {
                            LastSyncUtc = DateTime.UtcNow,
                            DeviceId = config.DeviceId,
                            Files = new Dictionary<string, CloudSyncFileEntry>(newBaselineMap, StringComparer.OrdinalIgnoreCase)
                        };
                        dirtySinceCheckpoint = 0;
                    }

                    if (uploadRemoteManifest)
                    {
                        var manifestBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(outManifest, JsonRead.Indented));
                        try
                        {
                            var uploadedManifest = await storage.UploadWithIfMatchAsync(
                                ManifestRelPath,
                                manifestBytes,
                                "application/json",
                                currentManifestETag,
                                currentManifestFileId,
                                flushCt).ConfigureAwait(false);
                            currentManifestETag = uploadedManifest.ETag ?? currentManifestETag;
                            if (!string.IsNullOrWhiteSpace(uploadedManifest.FileId))
                                currentManifestFileId = uploadedManifest.FileId;
                        }
                        catch (CloudSyncPreconditionFailedException pex)
                        {
                            var conflictDir = await SaveManifestConflictSnapshotAsync(
                                storage, manifestBytes, config.DeviceId, pex, appDataOverride, flushCt).ConfigureAwait(false);
                            lock (stateLock)
                            {
                                result.ManifestConflict = true;
                                result.ConflictSnapshotPath = conflictDir;
                                result.ConflictCount++;
                                result.Changes.Add(new CloudSyncChangeItem(
                                    ManifestRelPath,
                                    "manifest_conflict",
                                    $"HTTP 412 乐观锁冲突，已保留远端清单并保存冲突快照：{Path.GetFileName(conflictDir)}"));
                            }
                            throw;
                        }
                    }

                    outBase.Save(appDataOverride);
                }
                finally
                {
                    checkpointLock.Release();
                }
            }

            try
            {
                using var workers = new SemaphoreSlim(MaxParallelTransfers, MaxParallelTransfers);
                var tasks = workItems.Select(async item =>
                {
                    await workers.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        var relPath = item.RelPath;
                        var local = item.Local;
                        var remote = item.Remote;
                        var baseEntry = item.BaseEntry;
                        bool remoteActive = remote is not null && !remote.Deleted;

                        if (item.Decision == SyncOp.Upload && local is not null)
                        {
                            bool isSensitive = IsSensitiveCredentialAsset(relPath, local.Category, local.ShouldEncryptWhenPassphraseEnabled);
                            if (isSensitive && !canEncryptV2)
                            {
                                int blockedDoneNow;
                                lock (stateLock)
                                {
                                    result.BlockedSensitiveCount++;
                                    result.BlockedSensitivePaths.Add(relPath);
                                    blockedDoneNow = ++completed;
                                    var blockDetail = localVaultFormatVersion == CloudSyncCrypto.FormatVersionLegacy
                                        ? "旧版 PBKDF2-SHA256 仅支持只读解密，已拒绝上传敏感凭据（请先迁移至 SR-0 v2）"
                                        : $"安全策略已拦截：账号、OAuth 令牌与 MCP 密钥禁止明文上传，请先启用至少 {CloudSyncCrypto.MinPassphraseLength} 位主密码端到端加密";
                                    result.Changes.Add(new CloudSyncChangeItem(relPath, "blocked_plaintext", blockDetail));
                                }
                                onProgress?.Invoke($"[{blockedDoneNow}/{totalWork}] 🔒 已拦截敏感凭据明文上传：{relPath}");
                                return;
                            }

                            bool useCas = config.EnableCasChunkingForLargeAssets && local.Bytes.Length >= casThresholdBytes;
                            if (useCas)
                            {
                                bool encryptCas = canEncryptV2;
                                var (casStore, casDek) = await GetOrCreateRunCasStoreAsync(encryptCas, ct).ConfigureAwait(false);
                                var recipeId = ComputeCasRecipeId(relPath);
                                var casRecipeRelPath = casStore.GetRecipeRelPath(recipeId);
                                var recipeLogicalPath = effectiveEncryptRemotePaths ? recipeId : relPath;

                                var casUpload = await casStore.UploadBytesAsync(recipeLogicalPath, local.Bytes, ct).ConfigureAwait(false);
                                var recipeRef = await casStore.SaveRecipeAsync(recipeId, casUpload.Recipe, ct).ConfigureAwait(false);

                                WrappedDekInfo? casWrappedDek = null;
                                int casEncVersion = 0;
                                if (encryptCas)
                                {
                                    var keyId = string.IsNullOrWhiteSpace(config.KeyId)
                                        ? CloudSyncCrypto.ComputeKeyId(encryptionKey!)
                                        : config.KeyId;
                                    casWrappedDek = CloudSyncCrypto.WrapDek(casDek!, encryptionKey!, relPath, keyId);
                                    casEncVersion = CloudSyncCrypto.FormatVersionV2;
                                }

                                string? casEncryptedRelPath = effectiveEncryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
                                    ? CloudSyncCrypto.EncryptRelPath(relPath, pathKey, casRecipeRelPath)
                                    : null;

                                var casEntry = new CloudSyncFileEntry
                                {
                                    RelPath = relPath,
                                    Category = local.Category,
                                    Sha256 = local.Sha256,
                                    MtimeUtc = local.MtimeUtc,
                                    Size = local.Bytes.Length,
                                    Encrypted = encryptCas,
                                    EncryptionVersion = casEncVersion,
                                    DriveFileId = recipeRef.FileId,
                                    StorageRelPath = effectiveEncryptRemotePaths ? casRecipeRelPath : null,
                                    EncryptedRelPath = casEncryptedRelPath,
                                    WrappedDek = casWrappedDek,
                                    Deleted = false,
                                    IsCasChunked = true,
                                    CasRecipeRelPath = casRecipeRelPath
                                };

                                bool fullyReused = casUpload.UploadedChunks == 0 && recipeRef.SkippedIdenticalRemote;
                                bool shouldCheckpointCas = false;
                                int casDoneNow;
                                lock (stateLock)
                                {
                                    newManifestMap[relPath] = casEntry;
                                    newBaselineMap[relPath] = CloneFileEntry(casEntry);
                                    manifestDirty = true;
                                    dirtySinceCheckpoint++;
                                    casDoneNow = ++completed;
                                    if (fullyReused)
                                        reusedIdentical++;
                                    else
                                        result.UploadedCount++;
                                    if (remoteActive && baseEntry is not null && !string.Equals(remote!.Sha256, baseEntry.Sha256, StringComparison.OrdinalIgnoreCase))
                                        result.ConflictCount++;
                                    var casDetail = casUpload.UploadedChunks == 0
                                        ? $"CAS 块级全量复用（0/{casUpload.TotalChunks} 块重传）"
                                        : $"CAS 增量分块上传（新传 {casUpload.UploadedChunks}/{casUpload.TotalChunks} 块，复用 {casUpload.DeduplicatedChunks} 块，增量 {casUpload.UploadedRawRatio:P1}{(encryptCas ? "，AES-256-GCM" : string.Empty)}）";
                                    result.Changes.Add(new CloudSyncChangeItem(
                                        relPath,
                                        fullyReused ? "reuse" : "upload_cas",
                                        casDetail));
                                    shouldCheckpointCas = dirtySinceCheckpoint >= 20;
                                }
                                onProgress?.Invoke($"[{casDoneNow}/{totalWork}] CAS 分块同步 {relPath}（新传 {casUpload.UploadedChunks}/{casUpload.TotalChunks} 块）");
                                if (shouldCheckpointCas)
                                    await FlushCheckpointAsync(uploadRemoteManifest: true, ct).ConfigureAwait(false);
                                return;
                            }

                            bool encryptNow = isSensitive && canEncryptV2;
                            byte[] payloadBytes;
                            WrappedDekInfo? wrappedDek = null;
                            int entryEncVersion = 0;

                            if (encryptNow)
                            {
                                var kdfLabel = string.IsNullOrWhiteSpace(config.KdfAlgorithm)
                                    ? (config.RequireSecretKey ? CloudSyncCrypto.KdfArgon2id2Skd : CloudSyncCrypto.KdfArgon2id)
                                    : config.KdfAlgorithm;
                                var keyId = string.IsNullOrWhiteSpace(config.KeyId)
                                    ? CloudSyncCrypto.ComputeKeyId(encryptionKey!)
                                    : config.KeyId;
                                (payloadBytes, wrappedDek) = CloudSyncCrypto.EncryptEnvelopeV2(
                                    local.Bytes, encryptionKey!, relPath, keyId, kdfLabel);
                                entryEncVersion = CloudSyncCrypto.FormatVersionV2;
                            }
                            else
                            {
                                payloadBytes = local.Bytes;
                            }

                            string targetStoragePath;
                            string? encryptedRelPath = null;
                            if (effectiveEncryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes })
                            {
                                targetStoragePath = ResolveOrCreateOpaqueStoragePath(remote);
                                encryptedRelPath = CloudSyncCrypto.EncryptRelPath(relPath, pathKey, targetStoragePath);
                            }
                            else
                            {
                                targetStoragePath = relPath;
                            }

                            var mime = GuessMimeType(targetStoragePath, encryptNow);
                            var existingRemoteId = (remote is not null && string.Equals(remote.StorageRelPath ?? remote.RelPath, targetStoragePath, StringComparison.OrdinalIgnoreCase))
                                ? remote.DriveFileId
                                : null;
                            var uploaded = await storage.UploadByRelPathAsync(targetStoragePath, payloadBytes, mime, existingRemoteId, ct).ConfigureAwait(false);

                            var updatedEntry = new CloudSyncFileEntry
                            {
                                RelPath = relPath,
                                Category = local.Category,
                                Sha256 = local.Sha256,
                                MtimeUtc = local.MtimeUtc,
                                Size = local.Bytes.Length,
                                Encrypted = encryptNow,
                                EncryptionVersion = entryEncVersion,
                                DriveFileId = uploaded.FileId,
                                StorageRelPath = effectiveEncryptRemotePaths ? targetStoragePath : null,
                                EncryptedRelPath = encryptedRelPath,
                                WrappedDek = wrappedDek,
                                Deleted = false
                            };
                            bool shouldCheckpoint = false;
                            int doneNow;
                            lock (stateLock)
                            {
                                newManifestMap[relPath] = updatedEntry;
                                newBaselineMap[relPath] = CloneFileEntry(updatedEntry);
                                manifestDirty = true;
                                dirtySinceCheckpoint++;
                                doneNow = ++completed;
                                if (uploaded.SkippedIdenticalRemote)
                                {
                                    reusedIdentical++;
                                }
                                else
                                {
                                    result.UploadedCount++;
                                }
                                if (remoteActive && baseEntry is not null && !string.Equals(remote!.Sha256, baseEntry.Sha256, StringComparison.OrdinalIgnoreCase))
                                    result.ConflictCount++;
                                result.Changes.Add(new CloudSyncChangeItem(
                                    relPath,
                                    uploaded.SkippedIdenticalRemote ? "reuse" : "upload",
                                    uploaded.SkippedIdenticalRemote
                                        ? "云端已存在一致文件，已秒级复用"
                                        : (encryptNow ? "已 DEK 信封加密上传" : "已上传至云端")));
                                shouldCheckpoint = dirtySinceCheckpoint >= 20;
                            }
                            if (!uploaded.SkippedIdenticalRemote || doneNow == totalWork || doneNow % 10 == 0)
                                onProgress?.Invoke($"[{doneNow}/{totalWork}] {(uploaded.SkippedIdenticalRemote ? "秒级复用" : "已上传")} {relPath}");
                            if (shouldCheckpoint)
                                await FlushCheckpointAsync(uploadRemoteManifest: true, ct).ConfigureAwait(false);
                        }
                        else if (item.Decision == SyncOp.Download && remote is not null && !remote.Deleted)
                        {
                            byte[] plainBytes;
                            if (remote.IsCasChunked)
                            {
                                var (casOk, casBytes, casNeedsUnlock, casErr) = await TryDownloadCasAssetBytesAsync(
                                    storage, remote, relPath, encryptionKey, appDataOverride, ct).ConfigureAwait(false);
                                if (!casOk || casBytes is null)
                                {
                                    lock (stateLock)
                                    {
                                        if (casNeedsUnlock)
                                        {
                                            result.NeedsPassphraseUnlock = true;
                                            result.Changes.Add(new CloudSyncChangeItem(relPath, "skip", casErr));
                                        }
                                        else
                                        {
                                            result.Changes.Add(new CloudSyncChangeItem(relPath, "error", $"CAS 分块下载失败：{casErr}"));
                                            failedFiles++;
                                        }
                                        completed++;
                                    }
                                    return;
                                }
                                plainBytes = casBytes;
                            }
                            else
                            {
                                var remoteStoragePath = !string.IsNullOrWhiteSpace(remote.StorageRelPath) ? remote.StorageRelPath : relPath;
                                var rawRemote = await storage.DownloadByRelPathAsync(remoteStoragePath, remote.DriveFileId, ct).ConfigureAwait(false);
                                if (rawRemote is null)
                                {
                                    Interlocked.Increment(ref completed);
                                    return;
                                }

                                plainBytes = rawRemote;
                                if (remote.Encrypted)
                                {
                                    if (encryptionKey is null)
                                    {
                                        lock (stateLock)
                                        {
                                            result.NeedsPassphraseUnlock = true;
                                            result.Changes.Add(new CloudSyncChangeItem(relPath, "skip", "需要主密码解锁才能解密"));
                                            completed++;
                                        }
                                        return;
                                    }

                                    bool decOk;
                                    string decErr;
                                    if (remote.EncryptionVersion == CloudSyncCrypto.FormatVersionV2 && remote.WrappedDek is not null)
                                    {
                                        decOk = CloudSyncCrypto.TryDecryptEnvelopeV2(rawRemote, remote.WrappedDek, encryptionKey, relPath, out plainBytes, out decErr);
                                    }
                                    else
                                    {
                                        lock (stateLock) { result.LegacyEncryptionDetected = true; }
                                        decOk = CloudSyncCrypto.TryDecryptEnvelope(rawRemote, encryptionKey, relPath, out plainBytes, out decErr);
                                    }

                                    if (!decOk)
                                    {
                                        lock (stateLock)
                                        {
                                            result.Changes.Add(new CloudSyncChangeItem(relPath, "error", $"解密失败：{decErr}"));
                                            failedFiles++;
                                            completed++;
                                        }
                                        return;
                                    }
                                }
                            }

                            bool isConflict = local is not null && baseEntry is not null
                                && !string.Equals(local.Sha256, baseEntry.Sha256, StringComparison.OrdinalIgnoreCase);

                            bool applied;
                            string applyDetail;
                            lock (stateLock)
                            {
                                applied = AgentSyncAdapters.TryApplyRemoteAsset(relPath, plainBytes, config, snapshotSession.BackupFile, out applyDetail, userHomeOverride, appDataOverride);
                            }

                            int doneNow;
                            lock (stateLock)
                            {
                                doneNow = ++completed;
                                if (applied)
                                {
                                    newBaselineMap[relPath] = CloneFileEntry(remote);
                                    result.DownloadedCount++;
                                    if (isConflict) result.ConflictCount++;
                                    result.Changes.Add(new CloudSyncChangeItem(relPath, isConflict ? "conflict_resolved" : "download", applyDetail));
                                }
                                else
                                {
                                    result.Changes.Add(new CloudSyncChangeItem(relPath, "skip", applyDetail));
                                }
                            }
                            onProgress?.Invoke($"[{doneNow}/{totalWork}] 已拉取 {relPath}");
                        }
                        else if (item.Decision == SyncOp.DeleteRemote && remote is not null && !remote.Deleted)
                        {
                            var remoteStoragePath = remote.IsCasChunked && !string.IsNullOrWhiteSpace(remote.CasRecipeRelPath)
                                ? remote.CasRecipeRelPath
                                : (!string.IsNullOrWhiteSpace(remote.StorageRelPath) ? remote.StorageRelPath : relPath);
                            await storage.DeleteByRelPathAsync(remoteStoragePath, remote.DriveFileId, ct).ConfigureAwait(false);
                            var tomb = CloneFileEntry(remote);
                            tomb.Deleted = true;
                            tomb.MtimeUtc = DateTime.UtcNow;
                            int doneNow;
                            lock (stateLock)
                            {
                                newManifestMap[relPath] = tomb;
                                newBaselineMap.Remove(relPath);
                                manifestDirty = true;
                                dirtySinceCheckpoint++;
                                doneNow = ++completed;
                                result.DeletedCount++;
                                result.Changes.Add(new CloudSyncChangeItem(relPath, "delete_remote", "本地已移除，云端已删除/移至回收站"));
                            }
                            onProgress?.Invoke($"[{doneNow}/{totalWork}] 已标记移除 {relPath}");
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (CloudSyncPreconditionFailedException) { throw; }
                    catch (Exception itemEx)
                    {
                        // Fault isolation: never discard successful uploads because 1 file failed
                        int doneNow;
                        lock (stateLock)
                        {
                            failedFiles++;
                            doneNow = ++completed;
                            result.Changes.Add(new CloudSyncChangeItem(item.RelPath, "error", itemEx.Message));
                        }
                        onProgress?.Invoke($"[{doneNow}/{totalWork}] ⚠ 跳过失败项 {item.RelPath}：{itemEx.Message}");
                    }
                    finally
                    {
                        workers.Release();
                    }
                }).ToList();

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (CloudSyncPreconditionFailedException)
            {
                throw;
            }
            catch
            {
                // Best-effort checkpoint flush on unexpected abort so completed uploads are not re-uploaded next time
                if (manifestDirty)
                {
                    try
                    {
                        using var flushCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await FlushCheckpointAsync(uploadRemoteManifest: true, flushCts.Token).ConfigureAwait(false);
                    }
                    catch { }
                }
                throw;
            }

            // 6. Finalize snapshot, upload updated manifest (with If-Match), save baseline & history
            var finalizedSnap = snapshotSession.FinalizeAndPrune(config.MaxSnapshotsToKeep);
            if (finalizedSnap is not null)
                result.SnapshotId = finalizedSnap.SnapshotId;

            bool onlyBlockedSensitive = result.BlockedSensitiveCount > 0
                && result.UploadedCount == 0
                && result.DownloadedCount == 0
                && result.MergedCount == 0
                && result.DeletedCount == 0
                && !manifestDirty;

            if (onlyBlockedSensitive)
            {
                result.Success = false;
                result.FinishedUtc = DateTime.UtcNow;
                result.Message = localVaultFormatVersion == CloudSyncCrypto.FormatVersionLegacy
                    ? $"旧版 PBKDF2-SHA256 仅支持只读解密，已拒绝上传 {result.BlockedSensitiveCount} 项敏感凭据，请先升级迁移至 SR-0 v2。"
                    : $"安全策略已拒绝明文上传 {result.BlockedSensitiveCount} 项敏感凭据（账号/OAuth 令牌/MCP 密钥），请先启用至少 {CloudSyncCrypto.MinPassphraseLength} 位主密码端到端加密。";
                AppendHistory(result, trigger, appDataOverride);
                onProgress?.Invoke($"🔒 {result.Message}");
                return result;
            }

            if (manifestDirty || remoteManifestBytes is null)
            {
                onProgress?.Invoke("正在更新云端清单 manifest.json（If-Match 乐观锁校验）…");
                await FlushCheckpointAsync(uploadRemoteManifest: true, ct).ConfigureAwait(false);
            }
            else
            {
                await FlushCheckpointAsync(uploadRemoteManifest: false, ct).ConfigureAwait(false);
            }

            config.TrySave(appDataOverride);

            result.Success = true;
            result.FinishedUtc = DateTime.UtcNow;
            var baseMsg = result.FormatShortSummary();
            if (reusedIdentical > 0) baseMsg += $" · 秒级复用 {reusedIdentical} 项";
            if (failedFiles > 0) baseMsg += $" · {failedFiles} 项异常已跳过";
            result.Message = baseMsg;
            if (storageOverride is null) _lastSuccessUtc = result.FinishedUtc;

            // Persist quick status onto SwitcherSettings for tray/flyout summary
            var mainSettings = SwitcherSettings.Load(appDataOverride);
            mainSettings.CloudSyncLastUtc = result.FinishedUtc;
            mainSettings.CloudSyncLastSummary = result.Message;
            mainSettings.TrySave(appDataOverride);

            AppendHistory(result, trigger, appDataOverride);
            onProgress?.Invoke($"同步完成：{result.Message}");
            return result;
        }
        catch (CloudSyncPreconditionFailedException pex)
        {
            result.Success = false;
            result.ManifestConflict = true;
            result.Message = string.IsNullOrWhiteSpace(result.ConflictSnapshotPath)
                ? $"云端 manifest.json 已被其他设备并发修改（HTTP 412 乐观锁冲突）：{pex.Message}"
                : $"云端 manifest.json 已被其他设备并发修改（HTTP 412 乐观锁冲突），已保留远端版本并在本地生成冲突快照（{Path.GetFileName(result.ConflictSnapshotPath)}），未静默覆盖。请重新同步合并。";
            result.FinishedUtc = DateTime.UtcNow;
            AppendHistory(result, trigger, appDataOverride);
            onProgress?.Invoke($"⚠ {result.Message}");
            return result;
        }
        catch (OperationCanceledException)
        {
            result.Success = false;
            result.Message = "云同步已取消。";
            result.FinishedUtc = DateTime.UtcNow;
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = ex.Message;
            result.FinishedUtc = DateTime.UtcNow;
            AppendHistory(result, trigger, appDataOverride);
            return result;
        }
        finally
        {
            runEncryptedCasStore?.Dispose();
            runPlainCasStore?.Dispose();
            if (runCasDek is not null) CryptographicOperations.ZeroMemory(runCasDek);
            if (encryptionKey is not null) CryptographicOperations.ZeroMemory(encryptionKey);
            if (pathKey is not null) CryptographicOperations.ZeroMemory(pathKey);
            SyncGate.Release();
        }
    }

    // =========================================================================
    // SR-2 CAS Large-Asset Sync & S-04 Debounced Local Change Watcher Wiring
    // =========================================================================

    /// <summary>
    /// Uploads an asset (e.g. large VRM / KTX2 / SQLite file) via <see cref="CloudSyncEngine"/>.
    /// Uses <see cref="CasChunkStore"/> (FastCDC + BLAKE3 + Brotli + optional per-chunk AES-256-GCM)
    /// when <see cref="CloudSyncConfig.EnableCasChunkingForLargeAssets"/> is enabled and payload size
    /// meets or exceeds <see cref="CloudSyncConfig.CasChunkThresholdBytes"/>, and commits the updated
    /// <c>manifest.json</c> with <c>If-Match</c> optimistic locking.
    /// Enforces <see cref="CloudSyncFilter"/> (excluding <c>stage-calibration.json</c>) and S-01
    /// mandatory credential encryption.
    /// </summary>
    public static async Task<CloudSyncCasUploadResult> UploadAssetViaCasAsync(
        string relPath,
        byte[] payloadBytes,
        string category = "asset",
        bool markedSensitive = false,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        ArgumentNullException.ThrowIfNull(payloadBytes);

        var normRel = NormalizeAssetRelPath(relPath);
        if (string.IsNullOrWhiteSpace(normRel))
        {
            return new CloudSyncCasUploadResult(
                false, "无效的云端相对路径。", false, relPath ?? string.Empty,
                null, null, payloadBytes.Length, 0, 0, 0, 0, 0, ExcludedByFilter: true);
        }

        var config = CloudSyncConfig.Load(appDataOverride);
        var extraExcluded = config.ExtraExcludedDirNames is { Count: > 0 }
            ? new HashSet<string>(config.ExtraExcludedDirNames, StringComparer.OrdinalIgnoreCase)
            : null;
        if (IsPathExcludedForAssetSync(normRel, category, extraExcluded, out var filterReason))
        {
            return new CloudSyncCasUploadResult(
                false, filterReason, false, normRel,
                null, null, payloadBytes.Length, 0, 0, 0, 0, 0, ExcludedByFilter: true);
        }

        if (!await SyncGate.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false))
        {
            return new CloudSyncCasUploadResult(
                false, "已有云同步任务正在运行中，请稍候。", false, normRel,
                null, null, payloadBytes.Length, 0, 0, 0, 0, 0);
        }

        byte[]? encryptionKey = null;
        byte[]? pathKey = null;
        byte[]? casDek = null;

        try
        {
            var (storage, notConfiguredReason) = ResolveStorageProvider(config, appDataOverride, storageOverride);
            if (storage is null)
            {
                return new CloudSyncCasUploadResult(
                    false, notConfiguredReason ?? "尚未配置云存储后端。", false, normRel,
                    null, null, payloadBytes.Length, 0, 0, 0, 0, 0);
            }

            await storage.EnsureRootAsync(ct).ConfigureAwait(false);

            var remoteManifestDownload = await storage.DownloadWithETagAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
            var remoteManifestBytes = remoteManifestDownload?.Bytes;
            string? currentManifestETag = remoteManifestDownload?.ETag;
            string? currentManifestFileId = remoteManifestDownload?.FileId;

            CloudSyncManifest remoteManifest;
            if (remoteManifestBytes is { Length: > 0 })
            {
                remoteManifest = JsonSerializer.Deserialize<CloudSyncManifest>(remoteManifestBytes, JsonRead.Indented) ?? new CloudSyncManifest();
                remoteManifest.Files ??= [];
            }
            else
            {
                remoteManifest = new CloudSyncManifest { LastDeviceId = config.DeviceId };
            }

            byte[]? encryptionSalt = null;
            int localVaultFormatVersion = 0;
            if (CloudSyncCrypto.TryGetCachedVaultKeys(config, out var cachedKek, out var cachedPathKey, out var cachedVer, out _))
            {
                encryptionKey = cachedKek;
                pathKey = cachedPathKey.Length == CloudSyncCrypto.KeySizeBytes ? cachedPathKey : null;
                localVaultFormatVersion = cachedVer;
                if (!string.IsNullOrWhiteSpace(config.PassphraseSaltBase64))
                    try { encryptionSalt = Convert.FromBase64String(config.PassphraseSaltBase64); } catch { }
            }

            bool canEncryptV2 = config.EncryptMcpSecrets
                && localVaultFormatVersion == CloudSyncCrypto.FormatVersionV2
                && encryptionKey is { Length: CloudSyncCrypto.KeySizeBytes };

            bool isSensitive = IsSensitiveCredentialAsset(normRel, category, markedSensitive);
            if (isSensitive && !canEncryptV2)
            {
                var blockMsg = localVaultFormatVersion == CloudSyncCrypto.FormatVersionLegacy
                    ? "旧版 PBKDF2-SHA256 仅支持只读解密，已拒绝上传敏感凭据（请先迁移至 SR-0 v2）。"
                    : $"安全策略已拦截：敏感凭据禁止明文上传，请先启用至少 {CloudSyncCrypto.MinPassphraseLength} 位主密码端到端加密。";
                return new CloudSyncCasUploadResult(
                    false, blockMsg, false, normRel,
                    null, null, payloadBytes.Length, 0, 0, 0, 0, 0, BlockedSensitive: true);
            }

            if (remoteManifest.EncryptionVersion == CloudSyncCrypto.FormatVersionV2
                && !string.IsNullOrWhiteSpace(remoteManifest.KeyId)
                && !string.IsNullOrWhiteSpace(config.KeyId)
                && !string.Equals(remoteManifest.KeyId, config.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                return new CloudSyncCasUploadResult(
                    false, "云端主密码已在其他设备变更，请使用新主密码重新解锁。", false, normRel,
                    null, null, payloadBytes.Length, 0, 0, 0, 0, 0);
            }

            bool effectiveEncryptRemotePaths = (remoteManifest.RemotePathsEncrypted || config.EncryptRemotePaths)
                && localVaultFormatVersion == CloudSyncCrypto.FormatVersionV2
                && pathKey is { Length: CloudSyncCrypto.KeySizeBytes };

            if (remoteManifest.RemotePathsEncrypted && pathKey is not { Length: CloudSyncCrypto.KeySizeBytes })
            {
                return new CloudSyncCasUploadResult(
                    false, "云端已启用文件名/目录密文封装，请先解锁路径密钥。", false, normRel,
                    null, null, payloadBytes.Length, 0, 0, 0, 0, 0);
            }

            if (canEncryptV2 && encryptionSalt is { Length: >= 8 } && !remoteManifest.PassphraseEnabled)
            {
                var p = new Argon2Params(config.Argon2MemoryKiB, config.Argon2Iterations, config.Argon2Parallelism);
                var keyId = string.IsNullOrWhiteSpace(config.KeyId) ? CloudSyncCrypto.ComputeKeyId(encryptionKey!) : config.KeyId;
                var verifier = CloudSyncCrypto.CreatePassphraseVerifierV2(encryptionKey!, encryptionSalt, p, config.RequireSecretKey, keyId);
                await storage.UploadByRelPathAsync(PassphraseCheckRelPath, verifier, "application/json", null, ct).ConfigureAwait(false);
                remoteManifest.SchemaVersion = 2;
                remoteManifest.PassphraseEnabled = true;
                remoteManifest.PassphraseSaltBase64 = Convert.ToBase64String(encryptionSalt);
                remoteManifest.EncryptionVersion = CloudSyncCrypto.FormatVersionV2;
                remoteManifest.KdfAlgorithm = string.IsNullOrWhiteSpace(config.KdfAlgorithm)
                    ? (config.RequireSecretKey ? CloudSyncCrypto.KdfArgon2id2Skd : CloudSyncCrypto.KdfArgon2id)
                    : config.KdfAlgorithm;
                remoteManifest.Argon2MemoryKiB = p.MemoryKiB;
                remoteManifest.Argon2Iterations = p.Iterations;
                remoteManifest.Argon2Parallelism = p.Parallelism;
                remoteManifest.SecretKeyRequired = config.RequireSecretKey;
                remoteManifest.RemotePathsEncrypted = effectiveEncryptRemotePaths;
                remoteManifest.KeyId = keyId;
            }

            var remoteMap = new Dictionary<string, CloudSyncFileEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawEntry in remoteManifest.Files)
            {
                var entry = CloneFileEntry(rawEntry);
                if (!string.IsNullOrWhiteSpace(entry.EncryptedRelPath))
                {
                    if (pathKey is not { Length: CloudSyncCrypto.KeySizeBytes }
                        || string.IsNullOrWhiteSpace(entry.StorageRelPath)
                        || !CloudSyncCrypto.TryDecryptRelPath(entry.EncryptedRelPath, pathKey, entry.StorageRelPath, out var decryptedRelPath))
                    {
                        return new CloudSyncCasUploadResult(
                            false, "无法解密云端密文文件名，请确认主密码与 Secret Key 是否正确。", false, normRel,
                            null, null, payloadBytes.Length, 0, 0, 0, 0, 0);
                    }
                    entry.RelPath = decryptedRelPath;
                }
                if (!string.IsNullOrWhiteSpace(entry.RelPath))
                    remoteMap[entry.RelPath] = entry;
            }

            var sha256 = CloudSyncCrypto.ComputeSha256Hex(payloadBytes);
            long casThreshold = ResolveCasThresholdBytes(config);
            bool useCas = config.EnableCasChunkingForLargeAssets && payloadBytes.Length >= casThreshold;
            remoteMap.TryGetValue(normRel, out var existingEntry);

            CloudSyncFileEntry updatedEntry;
            int totalChunks;
            int uploadedChunks;
            int deduplicatedChunks;
            long uploadedRawBytes;
            long uploadedStoredBytes;
            bool entryEncrypted;

            if (useCas)
            {
                bool encryptCas = canEncryptV2;
                entryEncrypted = encryptCas;
                WrappedDekInfo? casWrappedDek = null;
                int casEncVersion = 0;

                if (encryptCas)
                {
                    casDek = ResolveOrCreateVaultCasDek(remoteMap, encryptionKey!, normRel);
                    var keyId = string.IsNullOrWhiteSpace(config.KeyId)
                        ? CloudSyncCrypto.ComputeKeyId(encryptionKey!)
                        : config.KeyId;
                    casWrappedDek = CloudSyncCrypto.WrapDek(casDek, encryptionKey!, normRel, keyId);
                    casEncVersion = CloudSyncCrypto.FormatVersionV2;
                }

                using var casStore = new CasChunkStore(storage, new CasStoreOptions
                {
                    RootPrefix = CasRootPrefix,
                    EncryptionKey = encryptCas ? casDek : null,
                    SkipCompressionIfLarger = true,
                    LocalIndexPath = CloudSyncPaths.GetCasIndexPath(appDataOverride)
                });

                var recipeId = ComputeCasRecipeId(normRel);
                var casRecipeRelPath = casStore.GetRecipeRelPath(recipeId);
                var recipeLogicalPath = effectiveEncryptRemotePaths ? recipeId : normRel;

                var casUpload = await casStore.UploadBytesAsync(recipeLogicalPath, payloadBytes, ct).ConfigureAwait(false);
                var recipeRef = await casStore.SaveRecipeAsync(recipeId, casUpload.Recipe, ct).ConfigureAwait(false);

                string? casEncryptedRelPath = effectiveEncryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
                    ? CloudSyncCrypto.EncryptRelPath(normRel, pathKey, casRecipeRelPath)
                    : null;

                updatedEntry = new CloudSyncFileEntry
                {
                    RelPath = normRel,
                    Category = string.IsNullOrWhiteSpace(category) ? "asset" : category.Trim(),
                    Sha256 = sha256,
                    MtimeUtc = DateTime.UtcNow,
                    Size = payloadBytes.Length,
                    Encrypted = encryptCas,
                    EncryptionVersion = casEncVersion,
                    DriveFileId = recipeRef.FileId,
                    StorageRelPath = effectiveEncryptRemotePaths ? casRecipeRelPath : null,
                    EncryptedRelPath = casEncryptedRelPath,
                    WrappedDek = casWrappedDek,
                    Deleted = false,
                    IsCasChunked = true,
                    CasRecipeRelPath = casRecipeRelPath
                };

                totalChunks = casUpload.TotalChunks;
                uploadedChunks = casUpload.UploadedChunks;
                deduplicatedChunks = casUpload.DeduplicatedChunks;
                uploadedRawBytes = casUpload.UploadedRawBytes;
                uploadedStoredBytes = casUpload.UploadedStoredBytes;
            }
            else
            {
                bool encryptNow = isSensitive && canEncryptV2;
                entryEncrypted = encryptNow;
                byte[] wireBytes;
                WrappedDekInfo? wrappedDek = null;
                int encVer = 0;

                if (encryptNow)
                {
                    var kdfLabel = string.IsNullOrWhiteSpace(config.KdfAlgorithm)
                        ? (config.RequireSecretKey ? CloudSyncCrypto.KdfArgon2id2Skd : CloudSyncCrypto.KdfArgon2id)
                        : config.KdfAlgorithm;
                    var keyId = string.IsNullOrWhiteSpace(config.KeyId)
                        ? CloudSyncCrypto.ComputeKeyId(encryptionKey!)
                        : config.KeyId;
                    (wireBytes, wrappedDek) = CloudSyncCrypto.EncryptEnvelopeV2(payloadBytes, encryptionKey!, normRel, keyId, kdfLabel);
                    encVer = CloudSyncCrypto.FormatVersionV2;
                }
                else
                {
                    wireBytes = payloadBytes;
                }

                string targetStoragePath;
                string? encryptedRelPath = null;
                if (effectiveEncryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes })
                {
                    targetStoragePath = ResolveOrCreateOpaqueStoragePath(existingEntry);
                    encryptedRelPath = CloudSyncCrypto.EncryptRelPath(normRel, pathKey, targetStoragePath);
                }
                else
                {
                    targetStoragePath = normRel;
                }

                var mime = GuessMimeType(targetStoragePath, encryptNow);
                var existingRemoteId = (existingEntry is not null && string.Equals(existingEntry.StorageRelPath ?? existingEntry.RelPath, targetStoragePath, StringComparison.OrdinalIgnoreCase))
                    ? existingEntry.DriveFileId
                    : null;
                var uploaded = await storage.UploadByRelPathAsync(targetStoragePath, wireBytes, mime, existingRemoteId, ct).ConfigureAwait(false);

                updatedEntry = new CloudSyncFileEntry
                {
                    RelPath = normRel,
                    Category = string.IsNullOrWhiteSpace(category) ? "asset" : category.Trim(),
                    Sha256 = sha256,
                    MtimeUtc = DateTime.UtcNow,
                    Size = payloadBytes.Length,
                    Encrypted = encryptNow,
                    EncryptionVersion = encVer,
                    DriveFileId = uploaded.FileId,
                    StorageRelPath = effectiveEncryptRemotePaths ? targetStoragePath : null,
                    EncryptedRelPath = encryptedRelPath,
                    WrappedDek = wrappedDek,
                    Deleted = false,
                    IsCasChunked = false,
                    CasRecipeRelPath = null
                };

                totalChunks = 1;
                uploadedChunks = uploaded.SkippedIdenticalRemote ? 0 : 1;
                deduplicatedChunks = uploaded.SkippedIdenticalRemote ? 1 : 0;
                uploadedRawBytes = uploaded.SkippedIdenticalRemote ? 0 : payloadBytes.Length;
                uploadedStoredBytes = uploaded.SkippedIdenticalRemote ? 0 : wireBytes.Length;
            }

            remoteMap[normRel] = updatedEntry;

            int outEncVer = remoteManifest.EncryptionVersion > 0
                ? remoteManifest.EncryptionVersion
                : (config.EncryptMcpSecrets ? localVaultFormatVersion : 0);
            bool outPassEnabled = remoteManifest.PassphraseEnabled || (config.EncryptMcpSecrets && encryptionKey is not null);
            string? outSalt = !string.IsNullOrWhiteSpace(remoteManifest.PassphraseSaltBase64)
                ? remoteManifest.PassphraseSaltBase64
                : (config.EncryptMcpSecrets && !string.IsNullOrWhiteSpace(config.PassphraseSaltBase64) ? config.PassphraseSaltBase64 : null);
            string? outKdf = !string.IsNullOrWhiteSpace(remoteManifest.KdfAlgorithm)
                ? remoteManifest.KdfAlgorithm
                : (config.EncryptMcpSecrets && !string.IsNullOrWhiteSpace(config.KdfAlgorithm) ? config.KdfAlgorithm : null);
            string? outKeyId = !string.IsNullOrWhiteSpace(remoteManifest.KeyId)
                ? remoteManifest.KeyId
                : (config.EncryptMcpSecrets && !string.IsNullOrWhiteSpace(config.KeyId) ? config.KeyId : null);

            var outManifest = new CloudSyncManifest
            {
                SchemaVersion = (effectiveEncryptRemotePaths || outEncVer == CloudSyncCrypto.FormatVersionV2) ? 2 : 1,
                UpdatedUtc = DateTime.UtcNow,
                LastDeviceId = config.DeviceId,
                PassphraseEnabled = outPassEnabled,
                PassphraseSaltBase64 = outSalt,
                EncryptionVersion = outEncVer,
                KdfAlgorithm = outKdf,
                Argon2MemoryKiB = remoteManifest.Argon2MemoryKiB > 0 ? remoteManifest.Argon2MemoryKiB : (outEncVer == CloudSyncCrypto.FormatVersionV2 ? config.Argon2MemoryKiB : 0),
                Argon2Iterations = remoteManifest.Argon2Iterations > 0 ? remoteManifest.Argon2Iterations : (outEncVer == CloudSyncCrypto.FormatVersionV2 ? config.Argon2Iterations : 0),
                Argon2Parallelism = remoteManifest.Argon2Parallelism > 0 ? remoteManifest.Argon2Parallelism : (outEncVer == CloudSyncCrypto.FormatVersionV2 ? config.Argon2Parallelism : 0),
                SecretKeyRequired = remoteManifest.SecretKeyRequired || (outEncVer == CloudSyncCrypto.FormatVersionV2 && config.RequireSecretKey),
                RemotePathsEncrypted = effectiveEncryptRemotePaths,
                KeyId = outKeyId,
                Files = remoteMap.Values
                    .OrderBy(f => effectiveEncryptRemotePaths ? (f.StorageRelPath ?? f.RelPath) : f.RelPath, StringComparer.OrdinalIgnoreCase)
                    .Select(f => PrepareEntryForRemoteManifest(f, effectiveEncryptRemotePaths, pathKey))
                    .ToList()
            };

            var manifestBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(outManifest, JsonRead.Indented));
            try
            {
                await storage.UploadWithIfMatchAsync(
                    ManifestRelPath,
                    manifestBytes,
                    "application/json",
                    currentManifestETag,
                    currentManifestFileId,
                    ct).ConfigureAwait(false);
            }
            catch (CloudSyncPreconditionFailedException pex)
            {
                var conflictDir = await SaveManifestConflictSnapshotAsync(
                    storage, manifestBytes, config.DeviceId, pex, appDataOverride, ct).ConfigureAwait(false);
                return new CloudSyncCasUploadResult(
                    false,
                    $"上传资产清单时检测到 HTTP 412 乐观锁冲突，已保留远端清单并生成本地冲突快照（{Path.GetFileName(conflictDir)}）。",
                    useCas,
                    normRel,
                    updatedEntry.CasRecipeRelPath,
                    sha256,
                    payloadBytes.Length,
                    totalChunks,
                    uploadedChunks,
                    deduplicatedChunks,
                    uploadedRawBytes,
                    uploadedStoredBytes,
                    ManifestConflict: true,
                    ConflictSnapshotPath: conflictDir,
                    Encrypted: entryEncrypted);
            }

            if (IsAgentManagedSyncPath(normRel))
            {
                var baseline = CloudSyncBaselineState.Load(appDataOverride) ?? new CloudSyncBaselineState { DeviceId = config.DeviceId };
                baseline.LastSyncUtc = DateTime.UtcNow;
                baseline.DeviceId = config.DeviceId;
                baseline.Files[normRel] = CloneFileEntry(updatedEntry);
                baseline.Save(appDataOverride);
            }

            var summary = useCas
                ? $"已通过 CAS 分块上传 {normRel}（总块 {totalChunks}，新传 {uploadedChunks}，复用 {deduplicatedChunks}）"
                : $"已整文件上传 {normRel}";
            return new CloudSyncCasUploadResult(
                true,
                summary,
                useCas,
                normRel,
                updatedEntry.CasRecipeRelPath,
                sha256,
                payloadBytes.Length,
                totalChunks,
                uploadedChunks,
                deduplicatedChunks,
                uploadedRawBytes,
                uploadedStoredBytes,
                Encrypted: entryEncrypted);
        }
        finally
        {
            if (casDek is not null) CryptographicOperations.ZeroMemory(casDek);
            if (encryptionKey is not null) CryptographicOperations.ZeroMemory(encryptionKey);
            if (pathKey is not null) CryptographicOperations.ZeroMemory(pathKey);
            SyncGate.Release();
        }
    }

    public static async Task<CloudSyncCasUploadResult> UploadFileViaCasAsync(
        string relPath,
        string localFilePath,
        string category = "asset",
        bool markedSensitive = false,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
        {
            return new CloudSyncCasUploadResult(
                false, "本地文件不存在。", false, relPath ?? string.Empty,
                null, null, 0, 0, 0, 0, 0, 0);
        }

        if (CloudSyncFilter.IsReparsePoint(localFilePath))
        {
            return new CloudSyncCasUploadResult(
                false, "已跳过符号链接/联接文件。", false, relPath ?? string.Empty,
                null, null, 0, 0, 0, 0, 0, 0, ExcludedByFilter: true);
        }

        var bytes = AtomicIo.ReadBytesShared(localFilePath);
        return await UploadAssetViaCasAsync(relPath, bytes, category, markedSensitive, ct, appDataOverride, storageOverride).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads an asset tracked in <c>manifest.json</c>, transparently reassembling CAS-chunked
    /// assets via <see cref="CasChunkStore"/> (verifying per-chunk AES-256-GCM tags, BLAKE3, and
    /// whole-file SHA-256) or falling back to standard single-object download (including SR-0 v2
    /// DEK and legacy PBKDF2-SHA256 read-only decryption).
    /// </summary>
    public static async Task<CloudSyncCasDownloadResult> DownloadAssetViaCasAsync(
        string relPath,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        var normRel = NormalizeAssetRelPath(relPath);
        if (string.IsNullOrWhiteSpace(normRel))
            return new CloudSyncCasDownloadResult(false, "无效的云端相对路径。", false, relPath ?? string.Empty, null, null, ExcludedByFilter: true);

        if (CloudSyncFilter.DefaultExcludedFileNames.Contains(Path.GetFileName(normRel)))
            return new CloudSyncCasDownloadResult(false, $"已过滤本机校准/设备私有文件 ({Path.GetFileName(normRel)})", false, normRel, null, null, ExcludedByFilter: true);

        var config = CloudSyncConfig.Load(appDataOverride);
        var (storage, notConfiguredReason) = ResolveStorageProvider(config, appDataOverride, storageOverride);
        if (storage is null)
            return new CloudSyncCasDownloadResult(false, notConfiguredReason ?? "尚未配置云存储后端。", false, normRel, null, null);

        byte[]? encryptionKey = null;
        byte[]? pathKey = null;

        try
        {
            await storage.EnsureRootAsync(ct).ConfigureAwait(false);
            var remoteManifestDownload = await storage.DownloadWithETagAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
            if (remoteManifestDownload is not { Bytes.Length: > 0 })
                return new CloudSyncCasDownloadResult(false, "云端尚无 manifest.json 清单。", false, normRel, null, null);

            var remoteManifest = JsonSerializer.Deserialize<CloudSyncManifest>(remoteManifestDownload.Bytes, JsonRead.Indented) ?? new CloudSyncManifest();
            remoteManifest.Files ??= [];

            if (CloudSyncCrypto.TryGetCachedVaultKeys(config, out var cachedKek, out var cachedPathKey, out _, out _))
            {
                encryptionKey = cachedKek;
                pathKey = cachedPathKey.Length == CloudSyncCrypto.KeySizeBytes ? cachedPathKey : null;
            }

            if (remoteManifest.RemotePathsEncrypted && pathKey is not { Length: CloudSyncCrypto.KeySizeBytes })
                return new CloudSyncCasDownloadResult(false, "云端已启用文件名密文封装，请先解锁同步主密码。", false, normRel, null, null, NeedsPassphraseUnlock: true);

            CloudSyncFileEntry? target = null;
            foreach (var rawEntry in remoteManifest.Files)
            {
                var entry = CloneFileEntry(rawEntry);
                if (!string.IsNullOrWhiteSpace(entry.EncryptedRelPath))
                {
                    if (pathKey is not { Length: CloudSyncCrypto.KeySizeBytes }
                        || string.IsNullOrWhiteSpace(entry.StorageRelPath)
                        || !CloudSyncCrypto.TryDecryptRelPath(entry.EncryptedRelPath, pathKey, entry.StorageRelPath, out var decryptedRel))
                    {
                        return new CloudSyncCasDownloadResult(false, "无法解密云端密文文件名，请确认主密码与 Secret Key 是否正确。", false, normRel, null, null, NeedsPassphraseUnlock: true);
                    }
                    entry.RelPath = decryptedRel;
                }

                if (string.Equals(entry.RelPath, normRel, StringComparison.OrdinalIgnoreCase))
                {
                    target = entry;
                    break;
                }
            }

            if (target is null || target.Deleted)
                return new CloudSyncCasDownloadResult(false, $"云端清单未找到有效资产：{normRel}", false, normRel, null, null);

            if (target.IsCasChunked)
            {
                var (casOk, casBytes, needsUnlock, err) = await TryDownloadCasAssetBytesAsync(
                    storage, target, normRel, encryptionKey, appDataOverride, ct).ConfigureAwait(false);
                return new CloudSyncCasDownloadResult(
                    casOk,
                    casOk ? $"已通过 CAS 重组下载 {normRel}（{casBytes!.Length} 字节）" : err,
                    true,
                    normRel,
                    casBytes,
                    target.CasRecipeRelPath ?? target.StorageRelPath,
                    NeedsPassphraseUnlock: needsUnlock);
            }

            var remoteStoragePath = !string.IsNullOrWhiteSpace(target.StorageRelPath) ? target.StorageRelPath : normRel;
            var rawRemote = await storage.DownloadByRelPathAsync(remoteStoragePath, target.DriveFileId, ct).ConfigureAwait(false);
            if (rawRemote is null)
                return new CloudSyncCasDownloadResult(false, $"云端对象缺失：{remoteStoragePath}", false, normRel, null, null);

            byte[] plainBytes = rawRemote;
            if (target.Encrypted)
            {
                if (encryptionKey is null)
                    return new CloudSyncCasDownloadResult(false, "该资产已端到端加密，请先解锁同步主密码。", false, normRel, null, null, NeedsPassphraseUnlock: true);

                bool decOk;
                string decErr;
                if (target.EncryptionVersion == CloudSyncCrypto.FormatVersionV2 && target.WrappedDek is not null)
                    decOk = CloudSyncCrypto.TryDecryptEnvelopeV2(rawRemote, target.WrappedDek, encryptionKey, normRel, out plainBytes, out decErr);
                else
                    decOk = CloudSyncCrypto.TryDecryptEnvelope(rawRemote, encryptionKey, normRel, out plainBytes, out decErr);

                if (!decOk)
                    return new CloudSyncCasDownloadResult(false, $"解密失败：{decErr}", false, normRel, null, null);
            }

            if (!string.IsNullOrWhiteSpace(target.Sha256))
            {
                var actualSha = CloudSyncCrypto.ComputeSha256Hex(plainBytes);
                if (!string.Equals(actualSha, target.Sha256, StringComparison.OrdinalIgnoreCase))
                    return new CloudSyncCasDownloadResult(false, $"资产 SHA-256 校验失败（期望 {target.Sha256}，实际 {actualSha}）。", false, normRel, null, null);
            }

            return new CloudSyncCasDownloadResult(true, $"已下载 {normRel}（{plainBytes.Length} 字节）", false, normRel, plainBytes, null);
        }
        finally
        {
            if (encryptionKey is not null) CryptographicOperations.ZeroMemory(encryptionKey);
            if (pathKey is not null) CryptographicOperations.ZeroMemory(pathKey);
        }
    }

    /// <summary>
    /// Creates a debounced <see cref="LocalSyncChangeWatcher"/> configured from <see cref="CloudSyncConfig"/>
    /// (default 2s sliding debounce, injectable for tests). Every emitted change batch is strictly
    /// re-filtered through <see cref="CloudSyncFilter"/> before invoking <paramref name="onFilteredBatch"/>,
    /// guaranteeing <c>stage-calibration.json</c> and excluded paths never enter the sync queue.
    /// </summary>
    public static LocalSyncChangeWatcher CreateChangeWatcher(
        string watchRootDir,
        CloudSyncConfig? config = null,
        Action<LocalSyncChangeBatch>? onFilteredBatch = null,
        TimeSpan? debounceWindow = null,
        string? appDataOverride = null,
        string? cursorFilePath = null,
        Func<DateTime>? utcNow = null)
    {
        var effectiveConfig = config ?? CloudSyncConfig.Load(appDataOverride);
        long maxFileSizeBytes = Math.Max(1, effectiveConfig.MaxSingleFileMb) * 1024L * 1024L;
        HashSet<string>? extraExcluded = effectiveConfig.ExtraExcludedDirNames is { Count: > 0 }
            ? new HashSet<string>(effectiveConfig.ExtraExcludedDirNames, StringComparer.OrdinalIgnoreCase)
            : null;
        string? resolvedCursor = !string.IsNullOrWhiteSpace(cursorFilePath)
            ? cursorFilePath
            : (!string.IsNullOrWhiteSpace(appDataOverride) ? CloudSyncPaths.GetDeltaCursorPath(appDataOverride) : null);

        var watcher = new LocalSyncChangeWatcher(
            watchRootDir,
            debounceWindow ?? LocalSyncChangeWatcher.DefaultDebounceWindow,
            maxFileSizeBytes,
            extraExcluded,
            resolvedCursor,
            utcNow);

        if (onFilteredBatch is not null)
        {
            watcher.ChangesDetected += rawBatch =>
            {
                var filtered = FilterChangeBatch(watcher.WatchRootDir, rawBatch, maxFileSizeBytes, extraExcluded);
                if (filtered is not null)
                    onFilteredBatch(filtered);
            };
        }

        return watcher;
    }

    /// <summary>
    /// Starts and tracks the engine-managed debounced <see cref="LocalSyncChangeWatcher"/> when
    /// <see cref="CloudSyncConfig.EnableDebouncedAutoWatch"/> is enabled (or when <paramref name="forceStart"/> is <c>true</c>).
    /// </summary>
    public static LocalSyncChangeWatcher? TryStartChangeWatcher(
        string watchRootDir,
        Action<LocalSyncChangeBatch> onFilteredBatch,
        CloudSyncConfig? config = null,
        TimeSpan? debounceWindow = null,
        bool forceStart = false,
        string? appDataOverride = null,
        string? cursorFilePath = null,
        Func<DateTime>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(onFilteredBatch);

        var effectiveConfig = config ?? CloudSyncConfig.Load(appDataOverride);
        if (!forceStart && !effectiveConfig.EnableDebouncedAutoWatch)
            return null;

        var watcher = CreateChangeWatcher(
            watchRootDir,
            effectiveConfig,
            onFilteredBatch,
            debounceWindow,
            appDataOverride,
            cursorFilePath,
            utcNow);

        if (!watcher.Start())
        {
            watcher.Dispose();
            return null;
        }

        LocalSyncChangeWatcher? previous;
        lock (WatcherLifecycleLock)
        {
            previous = _activeChangeWatcher;
            _activeChangeWatcher = watcher;
        }
        previous?.Dispose();
        return watcher;
    }

    public static void StopChangeWatcher()
    {
        LocalSyncChangeWatcher? previous;
        lock (WatcherLifecycleLock)
        {
            previous = _activeChangeWatcher;
            _activeChangeWatcher = null;
        }
        previous?.Dispose();
    }

    internal static LocalSyncChangeBatch? FilterChangeBatch(
        string watchRootDir,
        LocalSyncChangeBatch rawBatch,
        long maxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs = null)
    {
        ArgumentNullException.ThrowIfNull(rawBatch);

        var kept = new List<LocalSyncChange>(rawBatch.Changes.Count);
        foreach (var ch in rawBatch.Changes)
        {
            var relFileName = Path.GetFileName(ch.RelPath);
            var fullFileName = Path.GetFileName(ch.FullPath);
            if (CloudSyncFilter.DefaultExcludedFileNames.Contains(relFileName)
                || CloudSyncFilter.DefaultExcludedFileNames.Contains(fullFileName))
                continue;

            long sizeForCheck = ch.Kind == LocalSyncChangeKind.Deleted ? 0 : ch.SizeBytes;
            if (LocalSyncChangeWatcher.ShouldExcludePath(
                watchRootDir, ch.FullPath, sizeForCheck, maxFileSizeBytes, extraExcludedDirs, out _, out _))
                continue;

            kept.Add(ch);
        }

        if (kept.Count == 0 && !rawBatch.OverflowRescanRecommended)
            return null;

        return rawBatch with { Changes = kept };
    }

    internal static long ResolveCasThresholdBytes(CloudSyncConfig config) =>
        config.CasChunkThresholdBytes <= 0
            ? CloudSyncConfig.DefaultCasChunkThresholdBytes
            : Math.Clamp(config.CasChunkThresholdBytes, CloudSyncConfig.MinCasChunkThresholdBytes, CloudSyncConfig.MaxCasChunkThresholdBytes);

    internal static string ComputeCasRecipeId(string logicalRelPath)
    {
        var norm = NormalizeAssetRelPath(logicalRelPath).ToLowerInvariant();
        return CloudSyncCrypto.ComputeSha256Hex(AtomicIo.Utf8NoBom.GetBytes("cas-recipe-v1:" + norm))[..32];
    }

    private static string NormalizeAssetRelPath(string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return string.Empty;
        var norm = relPath.Replace('\\', '/').Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(norm) || Path.IsPathRooted(norm)) return string.Empty;
        var segments = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return string.Empty;
        foreach (var seg in segments)
        {
            if (seg == "." || seg == "..")
                return string.Empty;
        }
        return string.Join('/', segments);
    }

    private static bool IsAgentManagedSyncPath(string relPath)
    {
        var norm = (relPath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        return norm.StartsWith("accounts/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("skills/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("mcp/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("memory/native/", StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith("rules-hooks/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPathExcludedForAssetSync(
        string normRelPath,
        string? category,
        IReadOnlySet<string>? extraExcludedDirs,
        out string reason)
    {
        reason = string.Empty;
        var segments = normRelPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            reason = "空相对路径";
            return true;
        }

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (CloudSyncFilter.ShouldExcludeDirectory(segments[i], extraExcludedDirs))
            {
                reason = $"位于排除目录 ({segments[i]})";
                return true;
            }
        }

        var fileName = segments[^1];
        if (CloudSyncFilter.DefaultExcludedFileNames.Contains(fileName))
        {
            reason = $"已过滤本机校准/设备私有文件 ({fileName})";
            return true;
        }

        bool isSkillArchive = string.Equals(category, "skill", StringComparison.OrdinalIgnoreCase)
            || (normRelPath.StartsWith("skills/", StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (!isSkillArchive && CloudSyncFilter.ShouldExcludeFile(fileName, 0, long.MaxValue, out reason))
            return true;

        return false;
    }

    private static byte[] ResolveOrCreateVaultCasDek(
        Dictionary<string, CloudSyncFileEntry> remoteMap,
        byte[] kek,
        string? preferredRelPath = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredRelPath)
            && remoteMap.TryGetValue(preferredRelPath, out var preferred)
            && preferred.IsCasChunked
            && preferred.Encrypted
            && preferred.WrappedDek is not null
            && CloudSyncCrypto.TryUnwrapDek(preferred.WrappedDek, kek, preferred.RelPath, out var existingPreferredDek, out _))
        {
            return existingPreferredDek;
        }

        foreach (var candidate in remoteMap.Values)
        {
            if (!candidate.IsCasChunked || !candidate.Encrypted || candidate.WrappedDek is null || string.IsNullOrWhiteSpace(candidate.RelPath))
                continue;
            if (CloudSyncCrypto.TryUnwrapDek(candidate.WrappedDek, kek, candidate.RelPath, out var sharedDek, out _))
                return sharedDek;
        }

        var fresh = new byte[CloudSyncCrypto.KeySizeBytes];
        RandomNumberGenerator.Fill(fresh);
        return fresh;
    }

    private static async Task<(bool Ok, byte[]? Bytes, bool NeedsPassphraseUnlock, string Error)> TryDownloadCasAssetBytesAsync(
        ICloudStorageProvider storage,
        CloudSyncFileEntry remote,
        string logicalRelPath,
        byte[]? encryptionKey,
        string? appDataOverride,
        CancellationToken ct)
    {
        var recipeRelPath = !string.IsNullOrWhiteSpace(remote.CasRecipeRelPath)
            ? remote.CasRecipeRelPath
            : remote.StorageRelPath;
        if (string.IsNullOrWhiteSpace(recipeRelPath))
            return (false, null, false, "CAS 清单条目缺少配方路径（CasRecipeRelPath）。");

        var recipeBytes = await storage.DownloadByRelPathAsync(recipeRelPath, remote.DriveFileId, ct).ConfigureAwait(false);
        if (recipeBytes is null || recipeBytes.Length == 0)
            return (false, null, false, $"远端 CAS 配方缺失：{recipeRelPath}");

        CasFileRecipe recipe;
        try
        {
            recipe = CasFileRecipe.FromJson(AtomicIo.Utf8NoBom.GetString(recipeBytes));
        }
        catch (Exception ex)
        {
            return (false, null, false, $"解析 CAS 配方失败：{ex.Message}");
        }

        byte[]? entryCasDek = null;
        try
        {
            bool needsDecrypt = remote.Encrypted || recipe.Encrypted;
            if (needsDecrypt)
            {
                if (encryptionKey is null)
                    return (false, null, true, "该 CAS 资产已端到端加密，需要主密码解锁才能解密。");
                if (remote.WrappedDek is null)
                    return (false, null, false, "加密 CAS 条目缺少 WrappedDek 密钥封装。");
                if (!CloudSyncCrypto.TryUnwrapDek(remote.WrappedDek, encryptionKey, logicalRelPath, out entryCasDek, out var unwrapErr))
                    return (false, null, true, $"无法解包 CAS 资产密钥：{unwrapErr}");
            }

            using var dlStore = new CasChunkStore(storage, new CasStoreOptions
            {
                RootPrefix = CasRootPrefix,
                EncryptionKey = entryCasDek,
                LocalIndexPath = CloudSyncPaths.GetCasIndexPath(appDataOverride)
            });
            var plainBytes = await dlStore.DownloadBytesAsync(recipe, ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(remote.Sha256))
            {
                var actualSha = CloudSyncCrypto.ComputeSha256Hex(plainBytes);
                if (!string.Equals(actualSha, remote.Sha256, StringComparison.OrdinalIgnoreCase))
                    return (false, null, false, $"CAS 重组文件 SHA-256 校验失败（期望 {remote.Sha256}，实际 {actualSha}）。");
            }

            return (true, plainBytes, false, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, null, false, ex.Message);
        }
        finally
        {
            if (entryCasDek is not null) CryptographicOperations.ZeroMemory(entryCasDek);
        }
    }

    public static async Task<(bool Ok, string Message)> EnablePassphraseAsync(
        string passphrase,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        var res = await EnablePassphraseV2Async(
            passphrase,
            requireSecretKey: false,
            secretKey: null,
            encryptRemotePaths: false,
            argon2Params: null,
            ct: ct,
            appDataOverride: appDataOverride,
            storageOverride: storageOverride).ConfigureAwait(false);
        return (res.Ok, res.Message);
    }

    public static async Task<CloudSyncVaultSetupResult> EnablePassphraseV2Async(
        string passphrase,
        bool requireSecretKey = true,
        string? secretKey = null,
        bool encryptRemotePaths = false,
        Argon2Params? argon2Params = null,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (!CloudSyncCrypto.ValidateNewPassphrase(passphrase, out var pwErr))
            return new CloudSyncVaultSetupResult(false, pwErr, null, null, 0, false);

        string? formattedSk = null;
        byte[]? skBytes = null;
        if (requireSecretKey)
        {
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                formattedSk = CloudSyncCrypto.GenerateSecretKey();
                CloudSyncCrypto.TryParseSecretKey(formattedSk, out skBytes);
            }
            else
            {
                if (!CloudSyncCrypto.TryParseSecretKey(secretKey, out skBytes))
                    return new CloudSyncVaultSetupResult(false, "Secret Key 格式无效（应为 128-bit 十六进制，如 FTC2-XXXX-...）。", null, null, 0, false);
                formattedSk = CloudSyncCrypto.FormatSecretKey(skBytes);
            }
        }

        var config = CloudSyncConfig.Load(appDataOverride);
        var salt = CloudSyncCrypto.GenerateSalt();
        var effectiveParams = argon2Params ?? Argon2Params.Default;

        byte[] kek = [];
        byte[] pathKey = [];
        string keyId;
        try
        {
            (kek, pathKey, keyId) = CloudSyncCrypto.DeriveMasterKeysV2(passphrase, salt, skBytes, effectiveParams);

            var (storage, _) = ResolveStorageProvider(config, appDataOverride, storageOverride);
            if (storage is not null)
            {
                try
                {
                    await storage.EnsureRootAsync(ct).ConfigureAwait(false);
                    var existingVerifier = await storage.DownloadByRelPathAsync(PassphraseCheckRelPath, null, ct).ConfigureAwait(false);
                    if (existingVerifier is { Length: > 0 }
                        && CloudSyncCrypto.TryReadVerifierMetadata(existingVerifier, out var existingVer, out _, out _)
                        && existingVer == CloudSyncCrypto.FormatVersionLegacy)
                    {
                        return new CloudSyncVaultSetupResult(
                            false,
                            "云端已存在旧版 PBKDF2-SHA256 保险库，为防止覆盖旧数据，请使用「迁移旧版 v1」流程先生成只读备份后再升级。",
                            null,
                            null,
                            existingVer,
                            false);
                    }

                    var verifier = CloudSyncCrypto.CreatePassphraseVerifierV2(kek, salt, effectiveParams, requireSecretKey, keyId);
                    await storage.UploadByRelPathAsync(PassphraseCheckRelPath, verifier, "application/json", null, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    return new CloudSyncVaultSetupResult(false, $"上传主密码校验块至云端失败：{ex.Message}", null, null, 0, false);
                }
            }

            CloudSyncCrypto.CachePassphraseKeysV2(config, kek, pathKey, salt, effectiveParams, keyId, formattedSk);
            config.EncryptRemotePaths = encryptRemotePaths;
            config.TrySave(appDataOverride);

            var modeDesc = requireSecretKey ? "Argon2id-2SKD + DEK 信封" : "Argon2id + DEK 信封";
            var pathDesc = encryptRemotePaths ? " + 文件名密文封装" : string.Empty;
            var msg = $"已启用 SR-0 v2 端到端加密（{modeDesc}{pathDesc}），本机 DPAPI 已安全记住密钥，日常开机同步免输密码。";
            return new CloudSyncVaultSetupResult(true, msg, formattedSk, keyId, CloudSyncCrypto.FormatVersionV2, encryptRemotePaths);
        }
        finally
        {
            if (kek.Length > 0) CryptographicOperations.ZeroMemory(kek);
            if (pathKey.Length > 0) CryptographicOperations.ZeroMemory(pathKey);
            if (skBytes is not null) CryptographicOperations.ZeroMemory(skBytes);
        }
    }

    public static Task<(bool Ok, string Message)> UnlockPassphraseAsync(
        string passphrase,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null) =>
        UnlockPassphraseAsync(passphrase, secretKey: null, ct, appDataOverride, storageOverride);

    public static async Task<(bool Ok, string Message)> UnlockPassphraseAsync(
        string passphrase,
        string? secretKey,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
            return (false, "请输入同步主密码。");

        var config = CloudSyncConfig.Load(appDataOverride);
        var (storage, notConfiguredReason) = ResolveStorageProvider(config, appDataOverride, storageOverride);
        if (storage is null)
            return (false, notConfiguredReason ?? "尚未配置云存储后端。");

        await storage.EnsureRootAsync(ct).ConfigureAwait(false);
        var verifier = await storage.DownloadByRelPathAsync(PassphraseCheckRelPath, null, ct).ConfigureAwait(false);
        if (verifier is null || verifier.Length == 0)
            return (false, "云端未找到主密码校验文件（passphrase-check.enc）。");

        var effectiveSecretKey = secretKey;
        if (string.IsNullOrWhiteSpace(effectiveSecretKey) && !string.IsNullOrWhiteSpace(config.ProtectedSecretKey))
            effectiveSecretKey = CloudSyncCrypto.UnprotectLocalString(config.ProtectedSecretKey);

        if (!CloudSyncCrypto.TryVerifyPassphraseAny(
            verifier,
            passphrase,
            effectiveSecretKey,
            out var kek,
            out var pathKey,
            out var salt,
            out var formatVersion,
            out var argon2Params,
            out var secretKeyRequired,
            out var keyId,
            out _,
            out var verifyErr))
        {
            return (false, verifyErr);
        }

        try
        {
            if (formatVersion == CloudSyncCrypto.FormatVersionV2)
            {
                string? normalizedSk = null;
                if (secretKeyRequired && CloudSyncCrypto.TryParseSecretKey(effectiveSecretKey, out var parsedSk))
                {
                    try { normalizedSk = CloudSyncCrypto.FormatSecretKey(parsedSk); }
                    finally { CryptographicOperations.ZeroMemory(parsedSk); }
                }

                CloudSyncCrypto.CachePassphraseKeysV2(
                    config,
                    kek,
                    pathKey,
                    salt,
                    argon2Params ?? Argon2Params.Default,
                    keyId,
                    normalizedSk);

                // Adopt RemotePathsEncrypted flag from remote manifest when available
                try
                {
                    var manifestBytes = await storage.DownloadByRelPathAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
                    if (manifestBytes is { Length: > 0 })
                    {
                        var mf = JsonSerializer.Deserialize<CloudSyncManifest>(manifestBytes, JsonRead.Indented);
                        if (mf is not null)
                            config.EncryptRemotePaths = mf.RemotePathsEncrypted;
                    }
                }
                catch { }

                config.TrySave(appDataOverride);
                return (true, secretKeyRequired
                    ? "主密码与 128-bit Secret Key (2SKD) 校验通过，已解锁端到端加密同步！"
                    : "主密码校验通过（Argon2id + DEK），已解锁端到端加密同步！");
            }

            // Legacy v1 PBKDF2-SHA256 read-only decryption unlock
            config.EncryptionFormatVersion = CloudSyncCrypto.FormatVersionLegacy;
            config.KdfAlgorithm = CloudSyncCrypto.KdfPbkdf2;
            config.RequireSecretKey = false;
            config.EncryptRemotePaths = false;
            config.KeyId = keyId;
            CloudSyncCrypto.CachePassphraseKey(config, kek, salt);
            config.TrySave(appDataOverride);
            return (true, "已解锁旧版 PBKDF2-SHA256 云端密文（只读解密模式），建议执行「迁移旧版 v1」升级至 SR-0 v2。");
        }
        finally
        {
            if (kek.Length > 0) CryptographicOperations.ZeroMemory(kek);
            if (pathKey.Length > 0) CryptographicOperations.ZeroMemory(pathKey);
        }
    }

    /// <summary>
    /// Rotates the master passphrase (and optionally Secret Key / Argon2id parameters) on a v2 vault
    /// by re-wrapping every object's DEK (and re-encrypting path entries if enabled) inside <c>manifest.json</c>
    /// with <c>If-Match</c> optimistic locking — re-uploading ZERO cloud data objects.
    /// </summary>
    public static async Task<CloudSyncRotateKeyResult> RotateMasterPassphraseAsync(
        string currentPassphrase,
        string newPassphrase,
        string? currentSecretKey = null,
        bool? requireSecretKey = null,
        string? newSecretKey = null,
        Argon2Params? argon2Params = null,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (!CloudSyncCrypto.ValidateNewPassphrase(newPassphrase, out var pwErr))
            return new CloudSyncRotateKeyResult(false, pwErr, 0, 0, null);

        var config = CloudSyncConfig.Load(appDataOverride);
        var (storage, notConfiguredReason) = ResolveStorageProvider(config, appDataOverride, storageOverride);
        if (storage is null)
            return new CloudSyncRotateKeyResult(false, notConfiguredReason ?? "尚未配置云存储后端。", 0, 0, null);

        await storage.EnsureRootAsync(ct).ConfigureAwait(false);
        var verifier = await storage.DownloadByRelPathAsync(PassphraseCheckRelPath, null, ct).ConfigureAwait(false);
        if (verifier is null || verifier.Length == 0)
            return new CloudSyncRotateKeyResult(false, "云端未找到主密码校验文件，无法轮换主密码。", 0, 0, null);

        var effCurrentSk = currentSecretKey;
        if (string.IsNullOrWhiteSpace(effCurrentSk) && !string.IsNullOrWhiteSpace(config.ProtectedSecretKey))
            effCurrentSk = CloudSyncCrypto.UnprotectLocalString(config.ProtectedSecretKey);

        if (!CloudSyncCrypto.TryVerifyPassphraseAny(
            verifier,
            currentPassphrase,
            effCurrentSk,
            out var oldKek,
            out var oldPathKey,
            out _,
            out var formatVersion,
            out var oldArgon2Params,
            out var oldSkRequired,
            out _,
            out _,
            out var verifyErr))
        {
            return new CloudSyncRotateKeyResult(false, $"当前主密码校验失败：{verifyErr}", 0, 0, null);
        }

        byte[] newKek = [];
        byte[] newPathKey = [];
        byte[]? newSkBytes = null;
        try
        {
            if (formatVersion != CloudSyncCrypto.FormatVersionV2)
                return new CloudSyncRotateKeyResult(false, "当前云端保险库为旧版 PBKDF2-SHA256，请先执行「迁移旧版 v1」后再轮换主密码。", 0, 0, null);

            var manifestDownload = await storage.DownloadWithETagAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
            CloudSyncManifest manifest;
            if (manifestDownload is { Bytes.Length: > 0 })
            {
                manifest = JsonSerializer.Deserialize<CloudSyncManifest>(manifestDownload.Bytes, JsonRead.Indented) ?? new CloudSyncManifest();
                manifest.Files ??= [];
            }
            else
            {
                manifest = new CloudSyncManifest { LastDeviceId = config.DeviceId, SchemaVersion = 2 };
            }

            bool targetSkRequired = requireSecretKey ?? oldSkRequired;
            string? formattedNewSk = null;
            if (targetSkRequired)
            {
                if (!string.IsNullOrWhiteSpace(newSecretKey))
                {
                    if (!CloudSyncCrypto.TryParseSecretKey(newSecretKey, out newSkBytes))
                        return new CloudSyncRotateKeyResult(false, "新的 Secret Key 格式无效。", 0, 0, null);
                    formattedNewSk = CloudSyncCrypto.FormatSecretKey(newSkBytes);
                }
                else if (oldSkRequired && CloudSyncCrypto.TryParseSecretKey(effCurrentSk, out newSkBytes))
                {
                    formattedNewSk = CloudSyncCrypto.FormatSecretKey(newSkBytes);
                }
                else
                {
                    formattedNewSk = CloudSyncCrypto.GenerateSecretKey();
                    CloudSyncCrypto.TryParseSecretKey(formattedNewSk, out newSkBytes);
                }
            }

            var newSalt = CloudSyncCrypto.GenerateSalt();
            var targetParams = argon2Params ?? oldArgon2Params ?? Argon2Params.Default;
            (newKek, newPathKey, var newKeyId) = CloudSyncCrypto.DeriveMasterKeysV2(newPassphrase, newSalt, newSkBytes, targetParams);

            int rewrappedCount = 0;
            int reencryptedPathCount = 0;

            foreach (var entry in manifest.Files)
            {
                var logicalPath = entry.RelPath;
                if (!string.IsNullOrWhiteSpace(entry.EncryptedRelPath))
                {
                    if (string.IsNullOrWhiteSpace(entry.StorageRelPath)
                        || !CloudSyncCrypto.TryDecryptRelPath(entry.EncryptedRelPath, oldPathKey, entry.StorageRelPath, out logicalPath))
                    {
                        return new CloudSyncRotateKeyResult(false, "解包云端密文路径失败，已中止主密码轮换。", 0, 0, null);
                    }
                }

                if (!entry.Deleted && entry.Encrypted)
                {
                    if (entry.EncryptionVersion != CloudSyncCrypto.FormatVersionV2 || entry.WrappedDek is null)
                        return new CloudSyncRotateKeyResult(false, $"文件 {logicalPath} 仍为旧版 v1 加密，请先执行完整迁移后再轮换主密码。", 0, 0, null);

                    if (!CloudSyncCrypto.TryRewrapDek(entry.WrappedDek, oldKek, newKek, logicalPath, newKeyId, out var newWrapped, out var rwErr)
                        || newWrapped is null)
                    {
                        return new CloudSyncRotateKeyResult(false, $"重包 DEK 失败（{logicalPath}）：{rwErr}", 0, 0, null);
                    }

                    entry.WrappedDek = newWrapped;
                    rewrappedCount++;
                }

                if (manifest.RemotePathsEncrypted && !string.IsNullOrWhiteSpace(entry.StorageRelPath))
                {
                    entry.EncryptedRelPath = CloudSyncCrypto.EncryptRelPath(logicalPath, newPathKey, entry.StorageRelPath);
                    entry.RelPath = string.Empty;
                    reencryptedPathCount++;
                }
            }

            manifest.SchemaVersion = 2;
            manifest.UpdatedUtc = DateTime.UtcNow;
            manifest.LastDeviceId = config.DeviceId;
            manifest.PassphraseEnabled = true;
            manifest.PassphraseSaltBase64 = Convert.ToBase64String(newSalt);
            manifest.EncryptionVersion = CloudSyncCrypto.FormatVersionV2;
            manifest.KdfAlgorithm = targetSkRequired ? CloudSyncCrypto.KdfArgon2id2Skd : CloudSyncCrypto.KdfArgon2id;
            manifest.Argon2MemoryKiB = targetParams.MemoryKiB;
            manifest.Argon2Iterations = targetParams.Iterations;
            manifest.Argon2Parallelism = targetParams.Parallelism;
            manifest.SecretKeyRequired = targetSkRequired;
            manifest.KeyId = newKeyId;

            var updatedManifestBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(manifest, JsonRead.Indented));
            try
            {
                await storage.UploadWithIfMatchAsync(
                    ManifestRelPath,
                    updatedManifestBytes,
                    "application/json",
                    manifestDownload?.ETag,
                    manifestDownload?.FileId,
                    ct).ConfigureAwait(false);
            }
            catch (CloudSyncPreconditionFailedException pex)
            {
                var conflictDir = await SaveManifestConflictSnapshotAsync(
                    storage, updatedManifestBytes, config.DeviceId, pex, appDataOverride, ct).ConfigureAwait(false);
                return new CloudSyncRotateKeyResult(
                    false,
                    $"轮换主密码时检测到云端 manifest.json 并发冲突（HTTP 412），已保留远端并生成冲突快照（{Path.GetFileName(conflictDir)}），请重新同步后再试。",
                    0,
                    0,
                    null,
                    conflictDir);
            }

            var newVerifier = CloudSyncCrypto.CreatePassphraseVerifierV2(newKek, newSalt, targetParams, targetSkRequired, newKeyId);
            await storage.UploadByRelPathAsync(PassphraseCheckRelPath, newVerifier, "application/json", null, ct).ConfigureAwait(false);

            CloudSyncCrypto.CachePassphraseKeysV2(config, newKek, newPathKey, newSalt, targetParams, newKeyId, formattedNewSk);
            config.EncryptRemotePaths = manifest.RemotePathsEncrypted;
            config.TrySave(appDataOverride);

            return new CloudSyncRotateKeyResult(
                true,
                $"已轮换主密码：重包 {rewrappedCount} 个对象 DEK（重加密 {reencryptedPathCount} 条密文路径），云端数据文件 0 重传。",
                rewrappedCount,
                reencryptedPathCount,
                formattedNewSk);
        }
        finally
        {
            if (oldKek.Length > 0) CryptographicOperations.ZeroMemory(oldKek);
            if (oldPathKey.Length > 0) CryptographicOperations.ZeroMemory(oldPathKey);
            if (newKek.Length > 0) CryptographicOperations.ZeroMemory(newKek);
            if (newPathKey.Length > 0) CryptographicOperations.ZeroMemory(newPathKey);
            if (newSkBytes is not null) CryptographicOperations.ZeroMemory(newSkBytes);
        }
    }

    /// <summary>
    /// Smoothly migrates a legacy v1 (<c>PBKDF2-SHA256</c>) encrypted vault to SR-0 v2
    /// (<c>Argon2id</c> + optional 128-bit Secret Key + per-object DEK envelope + optional encrypted paths).
    /// Always verifies decryption of every remote v1 object and creates a local read-only backup BEFORE mutating cloud state.
    /// </summary>
    public static async Task<CloudSyncMigrationResult> MigrateLegacyVaultToV2Async(
        string legacyPassphrase,
        string newPassphrase,
        bool requireSecretKey = true,
        string? secretKey = null,
        bool encryptRemotePaths = true,
        Argon2Params? argon2Params = null,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (string.IsNullOrWhiteSpace(legacyPassphrase))
            return new CloudSyncMigrationResult(false, "请输入旧版同步主密码。", null, 0, null);
        if (!CloudSyncCrypto.ValidateNewPassphrase(newPassphrase, out var pwErr))
            return new CloudSyncMigrationResult(false, pwErr, null, 0, null);

        string? formattedSk = null;
        byte[]? skBytes = null;
        if (requireSecretKey)
        {
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                formattedSk = CloudSyncCrypto.GenerateSecretKey();
                CloudSyncCrypto.TryParseSecretKey(formattedSk, out skBytes);
            }
            else
            {
                if (!CloudSyncCrypto.TryParseSecretKey(secretKey, out skBytes))
                    return new CloudSyncMigrationResult(false, "Secret Key 格式无效（应为 128-bit 十六进制，如 FTC2-XXXX-...）。", null, 0, null);
                formattedSk = CloudSyncCrypto.FormatSecretKey(skBytes);
            }
        }

        var config = CloudSyncConfig.Load(appDataOverride);
        var (storage, notConfiguredReason) = ResolveStorageProvider(config, appDataOverride, storageOverride);
        if (storage is null)
            return new CloudSyncMigrationResult(false, notConfiguredReason ?? "尚未配置云存储后端。", null, 0, null);

        await storage.EnsureRootAsync(ct).ConfigureAwait(false);
        var legacyVerifier = await storage.DownloadByRelPathAsync(PassphraseCheckRelPath, null, ct).ConfigureAwait(false);
        if (legacyVerifier is null || legacyVerifier.Length == 0)
            return new CloudSyncMigrationResult(false, "云端未找到旧版主密码校验文件（passphrase-check.enc）。", null, 0, null);

        if (!CloudSyncCrypto.TryVerifyPassphraseAny(
            legacyVerifier,
            legacyPassphrase,
            secretKey: null,
            out var legacyKey,
            out _,
            out _,
            out var formatVersion,
            out _,
            out _,
            out _,
            out _,
            out var verifyErr))
        {
            return new CloudSyncMigrationResult(false, $"旧版主密码校验失败：{verifyErr}", null, 0, null);
        }

        byte[] newKek = [];
        byte[] newPathKey = [];
        var decryptedPayloads = new List<(CloudSyncFileEntry Entry, byte[] RawRemote, byte[] Plaintext)>();
        try
        {
            if (formatVersion != CloudSyncCrypto.FormatVersionLegacy)
                return new CloudSyncMigrationResult(false, "云端保险库已是 SR-0 v2，无需旧版迁移（如需更改主密码请使用轮换功能）。", null, 0, null);

            var manifestDownload = await storage.DownloadWithETagAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
            var rawManifestBytes = manifestDownload?.Bytes;
            var manifest = rawManifestBytes is { Length: > 0 }
                ? (JsonSerializer.Deserialize<CloudSyncManifest>(rawManifestBytes, JsonRead.Indented) ?? new CloudSyncManifest())
                : new CloudSyncManifest { LastDeviceId = config.DeviceId };
            manifest.Files ??= [];

            // 1. Download & verify decryption of EVERY active file BEFORE any mutation
            foreach (var entry in manifest.Files)
            {
                if (entry.Deleted || string.IsNullOrWhiteSpace(entry.RelPath)) continue;
                var remotePath = !string.IsNullOrWhiteSpace(entry.StorageRelPath) ? entry.StorageRelPath : entry.RelPath;
                var raw = await storage.DownloadByRelPathAsync(remotePath, entry.DriveFileId, ct).ConfigureAwait(false);
                if (raw is null)
                    return new CloudSyncMigrationResult(false, $"迁移前校验失败：云端缺少文件 {entry.RelPath}，已中止迁移。", null, 0, null);

                byte[] plain = raw;
                if (entry.Encrypted)
                {
                    if (!CloudSyncCrypto.TryDecryptEnvelope(raw, legacyKey, entry.RelPath, out plain, out var decErr))
                        return new CloudSyncMigrationResult(false, $"迁移前校验失败：无法解密旧版文件 {entry.RelPath}（{decErr}），已中止迁移。", null, 0, null);
                }

                decryptedPayloads.Add((CloneFileEntry(entry), raw, plain));
            }

            // 2. Create local READ-ONLY backup BEFORE touching any remote object or local config
            var backupDir = CreateLegacyMigrationReadOnlyBackup(
                appDataOverride,
                legacyVerifier,
                rawManifestBytes,
                decryptedPayloads);

            // 3. Derive v2 keys and re-encrypt objects into v2 DEK envelopes (+ opaque paths if requested)
            var newSalt = CloudSyncCrypto.GenerateSalt();
            var targetParams = argon2Params ?? Argon2Params.Default;
            (newKek, newPathKey, var newKeyId) = CloudSyncCrypto.DeriveMasterKeysV2(newPassphrase, newSalt, skBytes, targetParams);
            var kdfLabel = requireSecretKey ? CloudSyncCrypto.KdfArgon2id2Skd : CloudSyncCrypto.KdfArgon2id;

            var migratedEntries = new List<CloudSyncFileEntry>();
            var obsoletePlainPaths = new List<(string RelPath, string? FileId)>();

            foreach (var item in decryptedPayloads)
            {
                var logicalPath = item.Entry.RelPath;
                bool shouldEncryptContent = item.Entry.Encrypted || IsSensitiveCredentialAsset(logicalPath, item.Entry.Category, markedSensitive: false);

                byte[] uploadBytes;
                WrappedDekInfo? wrappedDek = null;
                int encVer = 0;

                if (shouldEncryptContent)
                {
                    (uploadBytes, wrappedDek) = CloudSyncCrypto.EncryptEnvelopeV2(item.Plaintext, newKek, logicalPath, newKeyId, kdfLabel);
                    encVer = CloudSyncCrypto.FormatVersionV2;
                }
                else
                {
                    uploadBytes = item.Plaintext;
                }

                string targetStoragePath = encryptRemotePaths ? CloudSyncCrypto.GenerateOpaqueStorageRelPath() : logicalPath;
                string? encryptedRelPath = encryptRemotePaths ? CloudSyncCrypto.EncryptRelPath(logicalPath, newPathKey, targetStoragePath) : null;
                var mime = GuessMimeType(targetStoragePath, shouldEncryptContent);
                var existingId = string.Equals(item.Entry.StorageRelPath ?? item.Entry.RelPath, targetStoragePath, StringComparison.OrdinalIgnoreCase)
                    ? item.Entry.DriveFileId
                    : null;

                var uploaded = await storage.UploadByRelPathAsync(targetStoragePath, uploadBytes, mime, existingId, ct).ConfigureAwait(false);
                if (encryptRemotePaths && !string.Equals(item.Entry.RelPath, targetStoragePath, StringComparison.OrdinalIgnoreCase))
                    obsoletePlainPaths.Add((item.Entry.StorageRelPath ?? item.Entry.RelPath, item.Entry.DriveFileId));

                migratedEntries.Add(new CloudSyncFileEntry
                {
                    RelPath = logicalPath,
                    Category = item.Entry.Category,
                    Sha256 = item.Entry.Sha256,
                    MtimeUtc = item.Entry.MtimeUtc,
                    Size = item.Plaintext.Length,
                    Encrypted = shouldEncryptContent,
                    EncryptionVersion = encVer,
                    DriveFileId = uploaded.FileId,
                    StorageRelPath = encryptRemotePaths ? targetStoragePath : null,
                    EncryptedRelPath = encryptedRelPath,
                    WrappedDek = wrappedDek,
                    Deleted = false
                });
            }

            // Preserve deleted tombstones (with opaque StorageRelPath when RemotePathsEncrypted is enabled)
            foreach (var tomb in manifest.Files.Where(f => f.Deleted))
            {
                var clonedTomb = CloneFileEntry(tomb);
                if (encryptRemotePaths && !string.IsNullOrWhiteSpace(clonedTomb.RelPath))
                {
                    var opaquePath = ResolveOrCreateOpaqueStoragePath(clonedTomb);
                    clonedTomb.StorageRelPath = opaquePath;
                    clonedTomb.EncryptedRelPath = CloudSyncCrypto.EncryptRelPath(clonedTomb.RelPath, newPathKey, opaquePath);
                }
                migratedEntries.Add(clonedTomb);
            }

            var wireFiles = migratedEntries
                .OrderBy(f => encryptRemotePaths ? (f.StorageRelPath ?? f.RelPath) : f.RelPath, StringComparer.OrdinalIgnoreCase)
                .Select(f => PrepareEntryForRemoteManifest(f, encryptRemotePaths, newPathKey))
                .ToList();

            var newManifest = new CloudSyncManifest
            {
                SchemaVersion = 2,
                UpdatedUtc = DateTime.UtcNow,
                LastDeviceId = config.DeviceId,
                PassphraseEnabled = true,
                PassphraseSaltBase64 = Convert.ToBase64String(newSalt),
                EncryptionVersion = CloudSyncCrypto.FormatVersionV2,
                KdfAlgorithm = kdfLabel,
                Argon2MemoryKiB = targetParams.MemoryKiB,
                Argon2Iterations = targetParams.Iterations,
                Argon2Parallelism = targetParams.Parallelism,
                SecretKeyRequired = requireSecretKey,
                RemotePathsEncrypted = encryptRemotePaths,
                KeyId = newKeyId,
                Files = wireFiles
            };

            var newManifestBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(newManifest, JsonRead.Indented));
            try
            {
                await storage.UploadWithIfMatchAsync(
                    ManifestRelPath,
                    newManifestBytes,
                    "application/json",
                    manifestDownload?.ETag,
                    manifestDownload?.FileId,
                    ct).ConfigureAwait(false);
            }
            catch (CloudSyncPreconditionFailedException pex)
            {
                var conflictDir = await SaveManifestConflictSnapshotAsync(
                    storage, newManifestBytes, config.DeviceId, pex, appDataOverride, ct).ConfigureAwait(false);
                return new CloudSyncMigrationResult(
                    false,
                    $"迁移提交 manifest.json 时检测到 HTTP 412 并发冲突，已保留本地只读备份与冲突快照（{Path.GetFileName(conflictDir)}）。",
                    backupDir,
                    0,
                    null,
                    conflictDir);
            }

            var newVerifier = CloudSyncCrypto.CreatePassphraseVerifierV2(newKek, newSalt, targetParams, requireSecretKey, newKeyId);
            await storage.UploadByRelPathAsync(PassphraseCheckRelPath, newVerifier, "application/json", null, ct).ConfigureAwait(false);

            // Best-effort cleanup of old plaintext-named remote objects after v2 manifest & verifier are safely committed
            foreach (var oldObj in obsoletePlainPaths)
            {
                try { await storage.DeleteByRelPathAsync(oldObj.RelPath, oldObj.FileId, ct).ConfigureAwait(false); }
                catch { }
            }

            CloudSyncCrypto.CachePassphraseKeysV2(config, newKek, newPathKey, newSalt, targetParams, newKeyId, formattedSk);
            config.EncryptRemotePaths = encryptRemotePaths;
            config.TrySave(appDataOverride);

            var baseline = CloudSyncBaselineState.Load(appDataOverride) ?? new CloudSyncBaselineState { DeviceId = config.DeviceId };
            baseline.LastSyncUtc = DateTime.UtcNow;
            baseline.DeviceId = config.DeviceId;
            foreach (var entry in migratedEntries.Where(e => !e.Deleted && !string.IsNullOrWhiteSpace(e.RelPath)))
                baseline.Files[entry.RelPath] = CloneFileEntry(entry);
            baseline.Save(appDataOverride);

            return new CloudSyncMigrationResult(
                true,
                $"已将 {decryptedPayloads.Count} 个旧版文件无损迁移至 SR-0 v2（{kdfLabel}），迁移前本地只读备份：{backupDir}",
                backupDir,
                decryptedPayloads.Count,
                formattedSk);
        }
        finally
        {
            foreach (var item in decryptedPayloads)
            {
                if (item.Entry.Encrypted && item.Plaintext.Length > 0)
                    CryptographicOperations.ZeroMemory(item.Plaintext);
            }
            if (legacyKey.Length > 0) CryptographicOperations.ZeroMemory(legacyKey);
            if (newKek.Length > 0) CryptographicOperations.ZeroMemory(newKek);
            if (newPathKey.Length > 0) CryptographicOperations.ZeroMemory(newPathKey);
            if (skBytes is not null) CryptographicOperations.ZeroMemory(skBytes);
        }
    }

    public static List<CloudSyncSnapshotMeta> ListSnapshots(string? appDataOverride = null)
    {
        var root = CloudSyncPaths.GetSnapshotsRoot(appDataOverride);
        var list = new List<CloudSyncSnapshotMeta>();
        if (!Directory.Exists(root)) return list;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var metaPath = Path.Combine(dir, "meta.json");
            if (!File.Exists(metaPath)) continue;
            try
            {
                var meta = JsonSerializer.Deserialize<CloudSyncSnapshotMeta>(AtomicIo.ReadTextShared(metaPath), JsonRead.Indented);
                if (meta is not null && meta.Files.Count > 0)
                    list.Add(meta);
            }
            catch { }
        }

        return list.OrderByDescending(m => m.CreatedUtc).ToList();
    }

    public static (bool Ok, int RestoredCount, string Message) RestoreSnapshot(string snapshotId, string? appDataOverride = null)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
            return (false, 0, "快照 ID 不能为空。");

        var snapDir = Path.Combine(CloudSyncPaths.GetSnapshotsRoot(appDataOverride), snapshotId.Trim());
        var metaPath = Path.Combine(snapDir, "meta.json");
        if (!File.Exists(metaPath))
            return (false, 0, $"找不到快照：{snapshotId}");

        try
        {
            var meta = JsonSerializer.Deserialize<CloudSyncSnapshotMeta>(AtomicIo.ReadTextShared(metaPath), JsonRead.Indented);
            if (meta is null || meta.Files.Count == 0)
                return (false, 0, "该快照不含可恢复的文件。");

            int restored = 0;
            foreach (var f in meta.Files)
            {
                var backupFull = Path.Combine(snapDir, f.BackupRelPath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(backupFull) || string.IsNullOrWhiteSpace(f.OriginalPath)) continue;
                AtomicIo.CopyFile(backupFull, f.OriginalPath);
                restored++;
            }

            return (true, restored, $"已从快照 {snapshotId} 成功恢复 {restored} 个本地文件。");
        }
        catch (Exception ex)
        {
            return (false, 0, $"恢复快照失败：{ex.Message}");
        }
    }

    public static List<CloudSyncHistoryEntry> LoadHistory(string? appDataOverride = null)
    {
        var path = CloudSyncPaths.GetHistoryPath(appDataOverride);
        try
        {
            if (!File.Exists(path)) return [];
            return JsonSerializer.Deserialize<List<CloudSyncHistoryEntry>>(AtomicIo.ReadTextShared(path), JsonRead.Indented) ?? [];
        }
        catch { return []; }
    }

    private static void AppendHistory(CloudSyncRunResult res, string trigger, string? appDataOverride)
    {
        try
        {
            var list = LoadHistory(appDataOverride);
            list.Insert(0, new CloudSyncHistoryEntry
            {
                TimestampUtc = res.FinishedUtc,
                Success = res.Success,
                Trigger = trigger,
                Summary = res.Message,
                SnapshotId = res.SnapshotId,
                Uploaded = res.UploadedCount,
                Downloaded = res.DownloadedCount,
                Merged = res.MergedCount,
                Conflicts = res.ConflictCount
            });
            if (list.Count > 50) list.RemoveRange(50, list.Count - 50);
            AtomicIo.WriteText(CloudSyncPaths.GetHistoryPath(appDataOverride), JsonSerializer.Serialize(list, JsonRead.Indented));
        }
        catch { }
    }

    private static async Task<string> SaveManifestConflictSnapshotAsync(
        ICloudStorageProvider storage,
        byte[] pendingLocalManifestBytes,
        string deviceId,
        CloudSyncPreconditionFailedException pex,
        string? appDataOverride,
        CancellationToken ct)
    {
        var conflictId = $"manifest-conflict-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var conflictDir = Path.Combine(CloudSyncPaths.GetConflictRoot(appDataOverride), conflictId);
        Directory.CreateDirectory(conflictDir);

        AtomicIo.WriteBytes(Path.Combine(conflictDir, "local-pending-manifest.json"), pendingLocalManifestBytes);

        string? latestRemoteETag = pex.CurrentETag;
        try
        {
            var latest = await storage.DownloadWithETagAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
            if (latest is { Bytes.Length: > 0 })
            {
                AtomicIo.WriteBytes(Path.Combine(conflictDir, "remote-latest-manifest.json"), latest.Bytes);
                if (!string.IsNullOrWhiteSpace(latest.ETag))
                    latestRemoteETag = latest.ETag;
            }
        }
        catch { }

        var meta = new
        {
            conflictId,
            createdUtc = DateTime.UtcNow,
            provider = storage.ProviderName,
            deviceId,
            relPath = pex.RelPath,
            expectedETag = pex.ExpectedETag,
            observedRemoteETag = latestRemoteETag,
            reason = pex.Message
        };
        AtomicIo.WriteText(Path.Combine(conflictDir, "conflict-meta.json"), JsonSerializer.Serialize(meta, JsonRead.Indented));
        return conflictDir;
    }

    private static string CreateLegacyMigrationReadOnlyBackup(
        string? appDataOverride,
        byte[] legacyVerifierBytes,
        byte[]? rawManifestBytes,
        List<(CloudSyncFileEntry Entry, byte[] RawRemote, byte[] Plaintext)> payloads)
    {
        var backupId = $"legacy-v1-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var backupDir = Path.Combine(CloudSyncPaths.GetMigrationBackupRoot(appDataOverride), backupId);
        Directory.CreateDirectory(backupDir);

        void WriteReadOnlyBytes(string relTarget, byte[] data)
        {
            var full = Path.Combine(backupDir, relTarget.Replace('/', Path.DirectorySeparatorChar));
            AtomicIo.WriteBytes(full, data);
            File.SetAttributes(full, File.GetAttributes(full) | FileAttributes.ReadOnly);
        }

        WriteReadOnlyBytes(PassphraseCheckRelPath, legacyVerifierBytes);
        if (rawManifestBytes is { Length: > 0 })
            WriteReadOnlyBytes(ManifestRelPath, rawManifestBytes);

        var cfgPath = CloudSyncPaths.GetConfigPath(appDataOverride);
        if (File.Exists(cfgPath))
            WriteReadOnlyBytes("local/config.json", AtomicIo.ReadBytesShared(cfgPath));

        var basePath = CloudSyncPaths.GetBaselineStatePath(appDataOverride);
        if (File.Exists(basePath))
            WriteReadOnlyBytes("local/sync-state.json", AtomicIo.ReadBytesShared(basePath));

        var backedFiles = new List<string>();
        foreach (var item in payloads)
        {
            var norm = item.Entry.RelPath.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(norm) || norm.Contains("..", StringComparison.Ordinal)) continue;
            var target = $"raw-remote/{norm}";
            WriteReadOnlyBytes(target, item.RawRemote);
            backedFiles.Add(norm);
        }

        var metaObj = new
        {
            backupId,
            createdUtc = DateTime.UtcNow,
            sourceFormatVersion = CloudSyncCrypto.FormatVersionLegacy,
            sourceKdf = CloudSyncCrypto.KdfPbkdf2,
            targetFormatVersion = CloudSyncCrypto.FormatVersionV2,
            readOnly = true,
            fileCount = backedFiles.Count,
            files = backedFiles
        };
        WriteReadOnlyBytes("backup-meta.json", AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(metaObj, JsonRead.Indented)));
        return backupDir;
    }

    private static async Task<bool> SyncPersonalMemoryAsync(
        CloudSyncConfig config,
        CloudSyncDirection direction,
        ICloudStorageProvider storage,
        NotionMemorySyncProvider? notionOverride,
        Dictionary<string, CloudSyncFileEntry> remoteMap,
        Dictionary<string, CloudSyncFileEntry> newManifestMap,
        Dictionary<string, CloudSyncFileEntry> newBaselineMap,
        bool encryptRemotePaths,
        byte[]? pathKey,
        LocalSnapshotSession snapshotSession,
        CloudSyncRunResult result,
        Action<string>? onProgress,
        CancellationToken ct,
        string? appDataOverride,
        string? userHomeOverride)
    {
        var localDoc = PersonalMemoryService.Load(appDataOverride);
        var localMemPath = CloudSyncPaths.GetMemoryJsonPath(appDataOverride);
        bool remoteChangedLocal = false;

        remoteMap.TryGetValue(AboutMeJsonRelPath, out var remoteMemEntry);
        PersonalMemoryDocument? remoteDoc = null;
        if (direction != CloudSyncDirection.Push)
        {
            var remoteMemStoragePath = !string.IsNullOrWhiteSpace(remoteMemEntry?.StorageRelPath)
                ? remoteMemEntry.StorageRelPath
                : AboutMeJsonRelPath;
            var remoteMemBytes = await storage.DownloadByRelPathAsync(remoteMemStoragePath, remoteMemEntry?.DriveFileId, ct).ConfigureAwait(false);
            if (remoteMemBytes is { Length: > 0 })
            {
                try { remoteDoc = JsonSerializer.Deserialize<PersonalMemoryDocument>(remoteMemBytes, JsonRead.Indented); }
                catch { }
            }
        }

        if (remoteDoc is not null)
        {
            if (direction == CloudSyncDirection.Pull)
            {
                if (File.Exists(localMemPath)) snapshotSession.BackupFile(localMemPath);
                localDoc = remoteDoc;
                remoteChangedLocal = true;
                result.DownloadedCount++;
                result.Changes.Add(new CloudSyncChangeItem(AboutMeJsonRelPath, "download", $"已从云端拉取 {remoteDoc.Entries.Count} 条个人记忆"));
            }
            else
            {
                var merge = PersonalMemoryService.MergeDocuments(localDoc, remoteDoc);
                if (merge.LocalChanged)
                {
                    if (File.Exists(localMemPath)) snapshotSession.BackupFile(localMemPath);
                    localDoc = merge.MergedDocument;
                    remoteChangedLocal = true;
                    result.MergedCount += Math.Max(1, merge.AddedFromRemote + merge.UpdatedFromRemote);
                    result.ConflictCount += merge.ConflictsResolved;
                    result.Changes.Add(new CloudSyncChangeItem(
                        AboutMeJsonRelPath,
                        "merge",
                        $"条目级合并个人记忆（新增 {merge.AddedFromRemote} / 更新 {merge.UpdatedFromRemote}）"));
                }
            }
        }

        // Optional Notion bidirectional mirror for "About Me" personal memories
        if (config.Notion.Enabled && config.Notion.IsConfigured)
        {
            onProgress?.Invoke("正在与 Notion 双向同步「关于我的记忆」…");
            try
            {
                var notion = notionOverride ?? new NotionMemorySyncProvider();
                var nRes = await notion.SyncBidirectionalAsync(localDoc, config.Notion, ct).ConfigureAwait(false);
                if (nRes.Success)
                {
                    result.NotionPulledCount = nRes.PulledCount;
                    result.NotionPushedCount = nRes.PushedCount;
                    if (nRes.PulledCount > 0)
                    {
                        remoteChangedLocal = true;
                        result.MergedCount += nRes.PulledCount;
                    }
                    result.Changes.Add(new CloudSyncChangeItem("notion/personal-memory", "merge", nRes.Message));
                }
                else
                {
                    result.Changes.Add(new CloudSyncChangeItem("notion/personal-memory", "warn", $"Notion 镜像跳过：{nRes.Message}"));
                }
            }
            catch (Exception ex)
            {
                result.Changes.Add(new CloudSyncChangeItem("notion/personal-memory", "warn", $"Notion 同步异常：{ex.Message}"));
            }
        }

        // Persist merged personal memory ONLY when changed or missing (avoid mutating UpdatedUtc on no-op sync!)
        if (remoteChangedLocal || !File.Exists(localMemPath))
            PersonalMemoryService.Save(localDoc, appDataOverride);

        result.InjectedTargets = PersonalMemoryService.InjectIntoAllEnabledAgents(localDoc, config, snapshotSession.BackupFile, userHomeOverride);
        if (result.InjectedTargets.Count > 0)
            result.Changes.Add(new CloudSyncChangeItem(AboutMeMdRelPath, "inject", $"已无损注入：{string.Join("、", result.InjectedTargets)}"));

        // Upload about-me.json & human-readable about-me.md to cloud storage if changed
        if (direction == CloudSyncDirection.Pull)
            return false;

        var memJsonBytes = File.Exists(localMemPath)
            ? AtomicIo.ReadBytesShared(localMemPath)
            : AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(localDoc, JsonRead.Indented));
        var memJsonSha = CloudSyncCrypto.ComputeSha256Hex(memJsonBytes);

        bool needsPathMigration = encryptRemotePaths
            && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
            && (remoteMemEntry is null || string.IsNullOrWhiteSpace(remoteMemEntry.EncryptedRelPath));

        bool uploadedAny = false;
        if (remoteMemEntry is null || needsPathMigration || !string.Equals(remoteMemEntry.Sha256, memJsonSha, StringComparison.OrdinalIgnoreCase))
        {
            string jsonTargetPath = encryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
                ? ResolveOrCreateOpaqueStoragePath(remoteMemEntry)
                : AboutMeJsonRelPath;
            string? jsonEncRelPath = encryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
                ? CloudSyncCrypto.EncryptRelPath(AboutMeJsonRelPath, pathKey, jsonTargetPath)
                : null;
            var jsonExistingId = (remoteMemEntry is not null && string.Equals(remoteMemEntry.StorageRelPath ?? remoteMemEntry.RelPath, jsonTargetPath, StringComparison.OrdinalIgnoreCase))
                ? remoteMemEntry.DriveFileId
                : null;

            var upJson = await storage.UploadByRelPathAsync(jsonTargetPath, memJsonBytes, "application/json", jsonExistingId, ct).ConfigureAwait(false);
            var entry = new CloudSyncFileEntry
            {
                RelPath = AboutMeJsonRelPath,
                Category = "memory",
                Sha256 = memJsonSha,
                MtimeUtc = localDoc.UpdatedUtc,
                Size = memJsonBytes.Length,
                Encrypted = false,
                DriveFileId = upJson.FileId,
                StorageRelPath = encryptRemotePaths ? jsonTargetPath : null,
                EncryptedRelPath = jsonEncRelPath
            };
            newManifestMap[AboutMeJsonRelPath] = entry;
            newBaselineMap[AboutMeJsonRelPath] = CloneFileEntry(entry);
            result.UploadedCount++;
            uploadedAny = true;

            var mdBytes = AtomicIo.Utf8NoBom.GetBytes(PersonalMemoryService.RenderStandaloneMarkdown(localDoc));
            remoteMap.TryGetValue(AboutMeMdRelPath, out var remoteMdEntry);
            string mdTargetPath = encryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
                ? ResolveOrCreateOpaqueStoragePath(remoteMdEntry)
                : AboutMeMdRelPath;
            string? mdEncRelPath = encryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes }
                ? CloudSyncCrypto.EncryptRelPath(AboutMeMdRelPath, pathKey, mdTargetPath)
                : null;
            var mdExistingId = (remoteMdEntry is not null && string.Equals(remoteMdEntry.StorageRelPath ?? remoteMdEntry.RelPath, mdTargetPath, StringComparison.OrdinalIgnoreCase))
                ? remoteMdEntry.DriveFileId
                : null;

            var upMd = await storage.UploadByRelPathAsync(mdTargetPath, mdBytes, "text/markdown", mdExistingId, ct).ConfigureAwait(false);
            var mdEntry = new CloudSyncFileEntry
            {
                RelPath = AboutMeMdRelPath,
                Category = "memory",
                Sha256 = CloudSyncCrypto.ComputeSha256Hex(mdBytes),
                MtimeUtc = localDoc.UpdatedUtc,
                Size = mdBytes.Length,
                Encrypted = false,
                DriveFileId = upMd.FileId,
                StorageRelPath = encryptRemotePaths ? mdTargetPath : null,
                EncryptedRelPath = mdEncRelPath
            };
            newManifestMap[AboutMeMdRelPath] = mdEntry;
            newBaselineMap[AboutMeMdRelPath] = CloneFileEntry(mdEntry);
        }

        return uploadedAny;
    }

    private static async Task<CloudSyncRunResult> RunNotionAndInjectOnlyAsync(
        CloudSyncConfig config,
        CloudSyncRunResult result,
        Action<string>? onProgress,
        CancellationToken ct,
        string? appDataOverride,
        string? userHomeOverride,
        NotionMemorySyncProvider? notionOverride)
    {
        var snapshot = new LocalSnapshotSession(appDataOverride, "notion-only");
        var localDoc = PersonalMemoryService.Load(appDataOverride);
        var notion = notionOverride ?? new NotionMemorySyncProvider();
        var nRes = await notion.SyncBidirectionalAsync(localDoc, config.Notion, ct).ConfigureAwait(false);
        if (!nRes.Success)
        {
            result.Success = false;
            result.Message = nRes.Message;
            result.FinishedUtc = DateTime.UtcNow;
            return result;
        }

        PersonalMemoryService.Save(localDoc, appDataOverride);
        result.InjectedTargets = PersonalMemoryService.InjectIntoAllEnabledAgents(localDoc, config, snapshot.BackupFile, userHomeOverride);
        var finalized = snapshot.FinalizeAndPrune(config.MaxSnapshotsToKeep);
        if (finalized is not null) result.SnapshotId = finalized.SnapshotId;
        config.TrySave(appDataOverride);

        result.Success = true;
        result.NotionPulledCount = nRes.PulledCount;
        result.NotionPushedCount = nRes.PushedCount;
        result.MergedCount = nRes.PulledCount;
        result.FinishedUtc = DateTime.UtcNow;
        result.Message = result.FormatShortSummary();
        onProgress?.Invoke(result.Message);
        return result;
    }

    private enum SyncOp { None, Upload, Download, DeleteRemote }

    private static SyncOp DecideAction(
        CloudSyncDirection direction,
        bool isFirstSyncOnDevice,
        LocalSyncAsset? local,
        CloudSyncFileEntry? remote,
        CloudSyncFileEntry? baseline)
    {
        bool remoteActive = remote is not null && !remote.Deleted;

        if (direction == CloudSyncDirection.Push)
            return local is not null ? SyncOp.Upload : SyncOp.None;
        if (direction == CloudSyncDirection.Pull)
            return remoteActive ? SyncOp.Download : SyncOp.None;

        // Auto bidirectional 3-state sync
        if (isFirstSyncOnDevice)
        {
            if (local is null && remoteActive) return SyncOp.Download;
            if (local is not null && !remoteActive) return SyncOp.Upload;
            if (local is not null && remoteActive)
                return remote!.MtimeUtc >= local.MtimeUtc ? SyncOp.Download : SyncOp.Upload;
            return SyncOp.None;
        }

        bool localChanged = local is not null && (baseline is null || !string.Equals(local.Sha256, baseline.Sha256, StringComparison.OrdinalIgnoreCase));
        bool remoteChanged = remoteActive && (baseline is null || !string.Equals(remote!.Sha256, baseline.Sha256, StringComparison.OrdinalIgnoreCase));

        if (local is not null && !remoteActive)
        {
            if (remote is { Deleted: true } && baseline is not null && !localChanged)
                return SyncOp.None;
            return SyncOp.Upload;
        }

        if (local is null && remoteActive)
        {
            if (baseline is not null && !remoteChanged)
                return SyncOp.DeleteRemote;
            return SyncOp.Download;
        }

        if (local is not null && remoteActive)
        {
            if (localChanged && !remoteChanged) return SyncOp.Upload;
            if (!localChanged && remoteChanged) return SyncOp.Download;
            if (localChanged && remoteChanged)
                return remote!.MtimeUtc >= local.MtimeUtc ? SyncOp.Download : SyncOp.Upload;
        }

        return SyncOp.None;
    }

    private static CloudSyncFileEntry PrepareEntryForRemoteManifest(
        CloudSyncFileEntry src,
        bool encryptRemotePaths,
        byte[]? pathKey)
    {
        var copy = CloneFileEntry(src);
        if (encryptRemotePaths && pathKey is { Length: CloudSyncCrypto.KeySizeBytes })
        {
            if (string.IsNullOrWhiteSpace(copy.StorageRelPath))
                copy.StorageRelPath = copy.RelPath;
            if (string.IsNullOrWhiteSpace(copy.EncryptedRelPath) && !string.IsNullOrWhiteSpace(copy.RelPath))
                copy.EncryptedRelPath = CloudSyncCrypto.EncryptRelPath(copy.RelPath, pathKey, copy.StorageRelPath);
            copy.RelPath = string.Empty;
        }
        return copy;
    }

    private static string ResolveOrCreateOpaqueStoragePath(CloudSyncFileEntry? existing)
    {
        if (!string.IsNullOrWhiteSpace(existing?.StorageRelPath)
            && existing.StorageRelPath.StartsWith("objects/", StringComparison.OrdinalIgnoreCase))
            return existing.StorageRelPath;
        return CloudSyncCrypto.GenerateOpaqueStorageRelPath();
    }

    private static void AddParentDir(HashSet<string> dirs, string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return;
        var norm = relPath.Replace('\\', '/').Trim('/');
        var slash = norm.LastIndexOf('/');
        if (slash > 0)
            dirs.Add(norm[..slash]);
    }

    private static CloudSyncFileEntry CloneFileEntry(CloudSyncFileEntry src) => new()
    {
        RelPath = src.RelPath,
        Category = src.Category,
        Sha256 = src.Sha256,
        MtimeUtc = src.MtimeUtc,
        Size = src.Size,
        Encrypted = src.Encrypted,
        EncryptionVersion = src.EncryptionVersion,
        DriveFileId = src.DriveFileId,
        StorageRelPath = src.StorageRelPath,
        EncryptedRelPath = src.EncryptedRelPath,
        WrappedDek = src.WrappedDek?.Clone(),
        Deleted = src.Deleted,
        IsCasChunked = src.IsCasChunked,
        CasRecipeRelPath = src.CasRecipeRelPath
    };

    private static string GuessMimeType(string relPath, bool encrypted)
    {
        if (encrypted) return "application/json";
        if (relPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return "application/zip";
        if (relPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return "application/json";
        if (relPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return "text/markdown";
        return "text/plain";
    }

    /// <summary>
    /// Lazily records pre-overwrite backups of any local file modified during a sync run.
    /// Creates zero directories on disk if nothing is overwritten.
    /// </summary>
    private sealed class LocalSnapshotSession
    {
        private readonly string _snapshotsRoot;
        private readonly string _snapshotId;
        private readonly string _snapshotDir;
        private readonly string _reason;
        private readonly HashSet<string> _backedUp = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<CloudSyncSnapshotFileRecord> _records = [];
        private int _seq;

        public LocalSnapshotSession(string? appDataOverride, string reason)
        {
            _snapshotsRoot = CloudSyncPaths.GetSnapshotsRoot(appDataOverride);
            _snapshotId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
            _snapshotDir = Path.Combine(_snapshotsRoot, _snapshotId);
            _reason = reason;
        }

        public void BackupFile(string originalPath)
        {
            if (string.IsNullOrWhiteSpace(originalPath) || !File.Exists(originalPath)) return;
            var full = Path.GetFullPath(originalPath);
            if (!_backedUp.Add(full)) return;

            try
            {
                Directory.CreateDirectory(Path.Combine(_snapshotDir, "files"));
                var idx = Interlocked.Increment(ref _seq);
                var safeName = $"{idx:D3}_{Path.GetFileName(full)}";
                var backupRel = $"files/{safeName}";
                var dest = Path.Combine(_snapshotDir, "files", safeName);
                AtomicIo.CopyFile(full, dest);
                var len = new FileInfo(dest).Length;
                _records.Add(new CloudSyncSnapshotFileRecord
                {
                    OriginalPath = full,
                    BackupRelPath = backupRel,
                    SizeBytes = len
                });
            }
            catch { }
        }

        public CloudSyncSnapshotMeta? FinalizeAndPrune(int maxKeep)
        {
            if (_records.Count == 0) return null;
            var meta = new CloudSyncSnapshotMeta
            {
                SnapshotId = _snapshotId,
                CreatedUtc = DateTime.UtcNow,
                Reason = _reason,
                Files = _records
            };
            AtomicIo.WriteText(Path.Combine(_snapshotDir, "meta.json"), JsonSerializer.Serialize(meta, JsonRead.Indented));
            PruneOldSnapshots(_snapshotsRoot, maxKeep);
            return meta;
        }

        private static void PruneOldSnapshots(string root, int maxKeep)
        {
            try
            {
                if (!Directory.Exists(root)) return;
                var dirs = Directory.EnumerateDirectories(root)
                    .Select(d => new DirectoryInfo(d))
                    .OrderByDescending(d => d.CreationTimeUtc)
                    .ToList();
                for (int i = maxKeep; i < dirs.Count; i++)
                {
                    try { dirs[i].Delete(recursive: true); } catch { }
                }
            }
            catch { }
        }
    }
}
