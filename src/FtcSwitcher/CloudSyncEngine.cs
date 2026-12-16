using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal enum CloudSyncDirection
{
    Auto = 0,
    Push = 1,
    Pull = 2
}

/// <summary>
/// Orchestrates 3-state incremental synchronization between local multi-agent assets,
/// Google Drive (<see cref="ICloudStorageProvider"/>), optional Notion personal memory mirror,
/// optional AES-256-GCM E2E encryption, entry-level memory merging, automatic local rollback snapshots,
/// and cross-agent personal memory injection.
/// </summary>
internal static class CloudSyncEngine
{
    public const string ManifestRelPath = "manifest.json";
    public const string PassphraseCheckRelPath = "passphrase-check.enc";
    public const string AboutMeJsonRelPath = "memory/about-me.json";
    public const string AboutMeMdRelPath = "memory/about-me.md";

    private static readonly SemaphoreSlim SyncGate = new(1, 1);
    private const int MaxParallelTransfers = 6;
    private static DateTime _lastSuccessUtc = DateTime.MinValue;

    public static bool IsSyncRunning => SyncGate.CurrentCount == 0;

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

        try
        {
            var config = CloudSyncConfig.Load(appDataOverride);
            ICloudStorageProvider? storage = storageOverride;
            var account = GoogleCloudAuthService.LoadAccount(appDataOverride);

            // Allow Notion-only personal memory sync even when Google account is not signed in
            if (storage is null && account is null)
            {
                if (config.Notion.Enabled && config.Notion.IsConfigured)
                {
                    onProgress?.Invoke("未登录 Google 云盘，仅执行 Notion 个人记忆同步…");
                    var notionOnly = await RunNotionAndInjectOnlyAsync(config, result, onProgress, ct, appDataOverride, userHomeOverride, notionOverride).ConfigureAwait(false);
                    AppendHistory(notionOnly, trigger, appDataOverride);
                    return notionOnly;
                }

                result.Success = false;
                result.Message = "尚未登录 Google 云同步账号。请先登录账号后再执行同步。";
                result.FinishedUtc = DateTime.UtcNow;
                return result;
            }

            storage ??= new GoogleDriveSyncProvider(appDataOverride);
            onProgress?.Invoke($"正在连接 {storage.ProviderName}…");
            await storage.EnsureRootAsync(ct).ConfigureAwait(false);

            // 1. Load remote manifest & local baseline
            onProgress?.Invoke("正在拉取云端同步清单 manifest.json…");
            var remoteManifestBytes = await storage.DownloadByRelPathAsync(ManifestRelPath, null, ct).ConfigureAwait(false);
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

            // 2. Check optional E2E passphrase encryption readiness
            byte[]? encryptionKey = null;
            byte[]? encryptionSalt = null;
            bool remoteRequiresKey = remoteManifest.PassphraseEnabled || remoteManifest.Files.Any(f => f.Encrypted && !f.Deleted);

            if (CloudSyncCrypto.TryGetCachedPassphraseKey(config, out var cachedKey))
            {
                encryptionKey = cachedKey;
                if (!string.IsNullOrWhiteSpace(config.PassphraseSaltBase64))
                    try { encryptionSalt = Convert.FromBase64String(config.PassphraseSaltBase64); } catch { }
            }
            else if (remoteRequiresKey)
            {
                result.Success = false;
                result.NeedsPassphraseUnlock = true;
                result.Message = "云端 MCP 密钥已启用主密码端到端加密，请先输入同步主密码解锁。";
                result.FinishedUtc = DateTime.UtcNow;
                return result;
            }

            if (config.EncryptMcpSecrets && encryptionKey is { Length: CloudSyncCrypto.KeySizeBytes } && encryptionSalt is { Length: >= 8 })
            {
                // Ensure remote verifier exists for new machines
                if (!remoteManifest.PassphraseEnabled)
                {
                    var verifier = CloudSyncCrypto.CreatePassphraseVerifier(encryptionKey, encryptionSalt);
                    await storage.UploadByRelPathAsync(PassphraseCheckRelPath, verifier, "application/json", null, ct).ConfigureAwait(false);
                    remoteManifest.PassphraseEnabled = true;
                    remoteManifest.PassphraseSaltBase64 = Convert.ToBase64String(encryptionSalt);
                }
            }

            var snapshotSession = new LocalSnapshotSession(appDataOverride, $"sync-{trigger}");
            var remoteMap = remoteManifest.Files.ToDictionary(f => f.RelPath, StringComparer.OrdinalIgnoreCase);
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
                    && !k.Equals(AboutMeMdRelPath, StringComparison.OrdinalIgnoreCase))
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

            // Pre-index all required folders in batch (~5 HTTP calls total instead of 170+ per-file queries!)
            if (workItems.Count > 0)
            {
                var relDirs = workItems
                    .Select(w =>
                    {
                        var norm = w.RelPath.Replace('\\', '/').Trim('/');
                        var slash = norm.LastIndexOf('/');
                        return slash > 0 ? norm[..slash] : string.Empty;
                    })
                    .Where(d => !string.IsNullOrWhiteSpace(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                onProgress?.Invoke($"正在批量索引云端目录与校验和（待同步 {workItems.Count} 项，6 路并发加速）…");
                await storage.PreloadFoldersAsync(relDirs, ct).ConfigureAwait(false);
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
                        outManifest = new CloudSyncManifest
                        {
                            SchemaVersion = 1,
                            UpdatedUtc = DateTime.UtcNow,
                            LastDeviceId = config.DeviceId,
                            PassphraseEnabled = remoteManifest.PassphraseEnabled || (config.EncryptMcpSecrets && encryptionKey is not null),
                            PassphraseSaltBase64 = remoteManifest.PassphraseSaltBase64 ?? (config.EncryptMcpSecrets ? config.PassphraseSaltBase64 : null),
                            Files = newManifestMap.Values.OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).ToList()
                        };
                        outBase = new CloudSyncBaselineState
                        {
                            LastSyncUtc = DateTime.UtcNow,
                            DeviceId = config.DeviceId,
                            Files = new Dictionary<string, CloudSyncFileEntry>(newBaselineMap, StringComparer.OrdinalIgnoreCase)
                        };
                        dirtySinceCheckpoint = 0;
                    }

                    outBase.Save(appDataOverride);
                    if (uploadRemoteManifest)
                    {
                        var manifestBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(outManifest, JsonRead.Indented));
                        await storage.UploadByRelPathAsync(ManifestRelPath, manifestBytes, "application/json", null, flushCt).ConfigureAwait(false);
                    }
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
                            bool encryptNow = local.ShouldEncryptWhenPassphraseEnabled && config.EncryptMcpSecrets && encryptionKey is not null;
                            var payloadBytes = encryptNow
                                ? CloudSyncCrypto.EncryptEnvelope(local.Bytes, encryptionKey!, relPath, encryptionSalt)
                                : local.Bytes;
                            var mime = GuessMimeType(relPath, encryptNow);
                            var uploaded = await storage.UploadByRelPathAsync(relPath, payloadBytes, mime, remote?.DriveFileId, ct).ConfigureAwait(false);

                            var updatedEntry = new CloudSyncFileEntry
                            {
                                RelPath = relPath,
                                Category = local.Category,
                                Sha256 = local.Sha256,
                                MtimeUtc = local.MtimeUtc,
                                Size = local.Bytes.Length,
                                Encrypted = encryptNow,
                                DriveFileId = uploaded.FileId,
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
                                    uploaded.SkippedIdenticalRemote ? "云端已存在一致文件，已秒级复用" : (encryptNow ? "已加密上传" : "已上传至云端")));
                                shouldCheckpoint = dirtySinceCheckpoint >= 20;
                            }
                            if (!uploaded.SkippedIdenticalRemote || doneNow == totalWork || doneNow % 10 == 0)
                                onProgress?.Invoke($"[{doneNow}/{totalWork}] {(uploaded.SkippedIdenticalRemote ? "秒级复用" : "已上传")} {relPath}");
                            if (shouldCheckpoint)
                                await FlushCheckpointAsync(uploadRemoteManifest: true, ct).ConfigureAwait(false);
                        }
                        else if (item.Decision == SyncOp.Download && remote is not null && !remote.Deleted)
                        {
                            var rawRemote = await storage.DownloadByRelPathAsync(relPath, remote.DriveFileId, ct).ConfigureAwait(false);
                            if (rawRemote is null)
                            {
                                Interlocked.Increment(ref completed);
                                return;
                            }

                            byte[] plainBytes = rawRemote;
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
                                if (!CloudSyncCrypto.TryDecryptEnvelope(rawRemote, encryptionKey, relPath, out plainBytes, out var decErr))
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
                            await storage.DeleteByRelPathAsync(relPath, remote.DriveFileId, ct).ConfigureAwait(false);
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
                                result.Changes.Add(new CloudSyncChangeItem(relPath, "delete_remote", "本地已移除，云端已移至回收站"));
                            }
                            onProgress?.Invoke($"[{doneNow}/{totalWork}] 已标记移除 {relPath}");
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception itemEx)
                    {
                        // Fault isolation: never discard 100 successful uploads because 1 file failed!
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
            catch
            {
                // Best-effort checkpoint flush on unexpected abort so completed uploads are NEVER re-uploaded next time!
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

            // 6. Finalize snapshot, upload updated manifest, save baseline & history
            var finalizedSnap = snapshotSession.FinalizeAndPrune(config.MaxSnapshotsToKeep);
            if (finalizedSnap is not null)
                result.SnapshotId = finalizedSnap.SnapshotId;

            if (manifestDirty || remoteManifestBytes is null)
            {
                onProgress?.Invoke("正在更新云端清单 manifest.json…");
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
            SyncGate.Release();
        }
    }

    public static async Task<(bool Ok, string Message)> EnablePassphraseAsync(
        string passphrase,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < 6)
            return (false, "同步主密码长度至少为 6 位。");

        var config = CloudSyncConfig.Load(appDataOverride);
        var salt = CloudSyncCrypto.GenerateSalt();
        var key = CloudSyncCrypto.DeriveKey(passphrase, salt);
        CloudSyncCrypto.CachePassphraseKey(config, key, salt);

        var storage = storageOverride ?? (GoogleCloudAuthService.LoadAccount(appDataOverride) is not null ? new GoogleDriveSyncProvider(appDataOverride) : null);
        if (storage is not null)
        {
            try
            {
                await storage.EnsureRootAsync(ct).ConfigureAwait(false);
                var verifier = CloudSyncCrypto.CreatePassphraseVerifier(key, salt);
                await storage.UploadByRelPathAsync(PassphraseCheckRelPath, verifier, "application/json", null, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return (false, $"上传主密码校验块至云端失败：{ex.Message}");
            }
        }

        config.TrySave(appDataOverride);
        return (true, "已启用 MCP 端到端加密（AES-256-GCM），本机已安全记住派生密钥，日常开机同步免输密码。");
    }

    public static async Task<(bool Ok, string Message)> UnlockPassphraseAsync(
        string passphrase,
        CancellationToken ct = default,
        string? appDataOverride = null,
        ICloudStorageProvider? storageOverride = null)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
            return (false, "请输入同步主密码。");

        var storage = storageOverride ?? new GoogleDriveSyncProvider(appDataOverride);
        await storage.EnsureRootAsync(ct).ConfigureAwait(false);
        var verifier = await storage.DownloadByRelPathAsync(PassphraseCheckRelPath, null, ct).ConfigureAwait(false);
        if (verifier is null || verifier.Length == 0)
            return (false, "云端未找到主密码校验文件（passphrase-check.enc）。");

        if (!CloudSyncCrypto.VerifyPassphrase(verifier, passphrase, out var key, out var salt))
            return (false, "主密码不正确，请重试。");

        var config = CloudSyncConfig.Load(appDataOverride);
        CloudSyncCrypto.CachePassphraseKey(config, key, salt);
        config.TrySave(appDataOverride);
        return (true, "主密码校验通过，已解锁端到端加密同步！");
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

    private static async Task<bool> SyncPersonalMemoryAsync(
        CloudSyncConfig config,
        CloudSyncDirection direction,
        ICloudStorageProvider storage,
        NotionMemorySyncProvider? notionOverride,
        Dictionary<string, CloudSyncFileEntry> remoteMap,
        Dictionary<string, CloudSyncFileEntry> newManifestMap,
        Dictionary<string, CloudSyncFileEntry> newBaselineMap,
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
            var remoteMemBytes = await storage.DownloadByRelPathAsync(AboutMeJsonRelPath, remoteMemEntry?.DriveFileId, ct).ConfigureAwait(false);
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

        // Upload about-me.json & human-readable about-me.md to Google Drive if changed
        if (direction == CloudSyncDirection.Pull)
            return false;

        var memJsonBytes = File.Exists(localMemPath)
            ? AtomicIo.ReadBytesShared(localMemPath)
            : AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(localDoc, JsonRead.Indented));
        var memJsonSha = CloudSyncCrypto.ComputeSha256Hex(memJsonBytes);

        bool uploadedAny = false;
        if (remoteMemEntry is null || !string.Equals(remoteMemEntry.Sha256, memJsonSha, StringComparison.OrdinalIgnoreCase))
        {
            var upJson = await storage.UploadByRelPathAsync(AboutMeJsonRelPath, memJsonBytes, "application/json", remoteMemEntry?.DriveFileId, ct).ConfigureAwait(false);
            var entry = new CloudSyncFileEntry
            {
                RelPath = AboutMeJsonRelPath,
                Category = "memory",
                Sha256 = memJsonSha,
                MtimeUtc = localDoc.UpdatedUtc,
                Size = memJsonBytes.Length,
                Encrypted = false,
                DriveFileId = upJson.FileId
            };
            newManifestMap[AboutMeJsonRelPath] = entry;
            newBaselineMap[AboutMeJsonRelPath] = CloneFileEntry(entry);
            result.UploadedCount++;
            uploadedAny = true;

            // Also upload readable about-me.md so user can browse their memories directly in Google Drive web/mobile!
            var mdBytes = AtomicIo.Utf8NoBom.GetBytes(PersonalMemoryService.RenderStandaloneMarkdown(localDoc));
            remoteMap.TryGetValue(AboutMeMdRelPath, out var remoteMdEntry);
            var upMd = await storage.UploadByRelPathAsync(AboutMeMdRelPath, mdBytes, "text/markdown", remoteMdEntry?.DriveFileId, ct).ConfigureAwait(false);
            var mdEntry = new CloudSyncFileEntry
            {
                RelPath = AboutMeMdRelPath,
                Category = "memory",
                Sha256 = CloudSyncCrypto.ComputeSha256Hex(mdBytes),
                MtimeUtc = localDoc.UpdatedUtc,
                Size = mdBytes.Length,
                Encrypted = false,
                DriveFileId = upMd.FileId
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
            // If remote explicitly deleted it after baseline and local didn't change -> keep local safe or re-upload only if local changed
            if (remote is { Deleted: true } && baseline is not null && !localChanged)
                return SyncOp.None;
            return SyncOp.Upload;
        }

        if (local is null && remoteActive)
        {
            // Local file was deleted since last sync while remote was unchanged -> propagate soft delete to cloud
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

    private static CloudSyncFileEntry CloneFileEntry(CloudSyncFileEntry src) => new()
    {
        RelPath = src.RelPath,
        Category = src.Category,
        Sha256 = src.Sha256,
        MtimeUtc = src.MtimeUtc,
        Size = src.Size,
        Encrypted = src.Encrypted,
        DriveFileId = src.DriveFileId,
        Deleted = src.Deleted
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
