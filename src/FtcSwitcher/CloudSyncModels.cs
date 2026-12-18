using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal static class CloudSyncPaths
{
    public static string GetRoot(string? appDataOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cloud-sync");

    public static string GetAuthPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "auth.json");
    public static string GetOAuthClientPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "oauth-client.json");
    public static string GetConfigPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "config.json");
    public static string GetMemoryJsonPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "about-me.json");
    public static string GetMemoryMarkdownPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "about-me.md");
    public static string GetBaselineStatePath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "sync-state.json");
    public static string GetHistoryPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "sync-history.json");
    public static string GetSnapshotsRoot(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "snapshots");
    public static string GetMigrationBackupRoot(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "migration-backups");
    public static string GetConflictRoot(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "conflicts");
    public static string GetCasIndexPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "cas-index.json");
    public static string GetDeltaCursorPath(string? appDataOverride = null) => Path.Combine(GetRoot(appDataOverride), "delta-cursor.json");
}

internal sealed class CloudSyncOAuthClientConfig
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

internal sealed class CloudSyncAccountState
{
    public string Email { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? PictureUrl { get; set; }
    public string? UserId { get; set; }
    public string ProtectedAccessToken { get; set; } = string.Empty;
    public string ProtectedRefreshToken { get; set; } = string.Empty;
    public long ExpiryUnixSeconds { get; set; }
    public string? GrantedScopes { get; set; }
    public string? DriveRootFolderId { get; set; }
    public DateTime SignedInUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public bool IsSignedIn => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(ProtectedRefreshToken);
}

internal sealed class NotionSyncConfig
{
    public bool Enabled { get; set; } = false;
    public string ProtectedToken { get; set; } = string.Empty;
    public string ParentPageId { get; set; } = string.Empty;
    public string DatabaseId { get; set; } = string.Empty;
    public DateTime? LastSyncUtc { get; set; }

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ProtectedToken) && (!string.IsNullOrWhiteSpace(ParentPageId) || !string.IsNullOrWhiteSpace(DatabaseId));
}

internal sealed class SyncAgentToggle
{
    public bool Enabled { get; set; } = true;
    public bool SyncSkills { get; set; } = true;
    public bool SyncMcp { get; set; } = true;
    public bool InjectPersonalMemory { get; set; } = true;
    public bool SyncNativeMemories { get; set; } = true;
    public bool SyncRulesAndHooks { get; set; } = true;
}

internal sealed class CustomAgentDefinition
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string SkillsDir { get; set; } = string.Empty;
    public string McpFilePath { get; set; } = string.Empty;
    public string McpFormat { get; set; } = "json"; // json | toml | yaml | raw
    public string MemoryFilePath { get; set; } = string.Empty;
    public string NativeMemoriesDir { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

internal enum CloudStorageBackendKind
{
    GoogleDrive = 0,
    WebDav = 1,
    S3Compatible = 2
}

internal sealed class WebDavSyncConfig
{
    public string EndpointUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string ProtectedPassword { get; set; } = string.Empty;
    public string RootFolder { get; set; } = "FTC-Switcher-Sync";

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(EndpointUrl);
}

internal sealed class S3CompatibleSyncConfig
{
    public string EndpointUrl { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string Region { get; set; } = "auto";
    public string Prefix { get; set; } = "FTC-Switcher-Sync";
    public string AccessKeyId { get; set; } = string.Empty;
    public string ProtectedSecretAccessKey { get; set; } = string.Empty;
    public bool ForcePathStyle { get; set; } = true;

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(EndpointUrl)
        && !string.IsNullOrWhiteSpace(Bucket)
        && !string.IsNullOrWhiteSpace(AccessKeyId)
        && !string.IsNullOrWhiteSpace(ProtectedSecretAccessKey);
}

internal sealed class CloudSyncConfig
{
    public const long DefaultCasChunkThresholdBytes = 512L * 1024L;
    public const long MinCasChunkThresholdBytes = 16L * 1024L;
    public const long MaxCasChunkThresholdBytes = 64L * 1024L * 1024L;

    public int Version { get; set; } = 1;
    public string DeviceId { get; set; } = $"{Environment.MachineName}-{Guid.NewGuid().ToString("N")[..6]}";
    public string DeviceLabel { get; set; } = Environment.MachineName;
    public bool AutoSyncOnStartup { get; set; } = true;
    public int StartupDelaySeconds { get; set; } = 5;
    public int PeriodicSyncMinutes { get; set; } = 30;
    public int MaxSingleFileMb { get; set; } = 5;
    public int MaxSnapshotsToKeep { get; set; } = 20;

    // SR-2 CAS large-asset chunking & S-04 debounced auto-watch
    public bool EnableCasChunkingForLargeAssets { get; set; } = true;
    public long CasChunkThresholdBytes { get; set; } = DefaultCasChunkThresholdBytes;
    public bool EnableDebouncedAutoWatch { get; set; } = false;

    // Asset category toggles
    public bool SyncPersonalMemory { get; set; } = true;
    public bool SyncSkills { get; set; } = true;
    public bool SyncMcp { get; set; } = true;
    public bool SyncNativeMemories { get; set; } = true;
    public bool SyncRulesAndHooks { get; set; } = true;
    public bool SyncAccounts { get; set; } = true;
    public bool SyncAntigravityAccounts { get; set; } = false;

    // Storage backend (Google Drive / WebDAV / S3-compatible)
    public CloudStorageBackendKind StorageBackend { get; set; } = CloudStorageBackendKind.GoogleDrive;
    public WebDavSyncConfig WebDav { get; set; } = new();
    public S3CompatibleSyncConfig S3 { get; set; } = new();

    // End-to-End Encryption (mandatory for accounts / OAuth tokens / MCP secrets)
    public bool EncryptMcpSecrets { get; set; } = false;
    public string PassphraseSaltBase64 { get; set; } = string.Empty;
    public string ProtectedDerivedKey { get; set; } = string.Empty;
    public int EncryptionFormatVersion { get; set; } = 0; // 0 = unset, 1 = legacy PBKDF2, 2 = Argon2id + DEK envelope
    public string KdfAlgorithm { get; set; } = string.Empty;
    public int Argon2MemoryKiB { get; set; } = Argon2idKdf.DefaultMemorySizeKiB;
    public int Argon2Iterations { get; set; } = Argon2idKdf.DefaultIterations;
    public int Argon2Parallelism { get; set; } = Argon2idKdf.DefaultParallelism;
    public bool RequireSecretKey { get; set; } = false;
    public string ProtectedSecretKey { get; set; } = string.Empty;
    public string ProtectedPathKey { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public bool EncryptRemotePaths { get; set; } = false;

    public List<string> ExtraExcludedDirNames { get; set; } = [];
    public Dictionary<string, SyncAgentToggle> AgentToggles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<CustomAgentDefinition> CustomAgents { get; set; } = [];
    public NotionSyncConfig Notion { get; set; } = new();

    public SyncAgentToggle GetOrCreateAgentToggle(string agentId)
    {
        if (!AgentToggles.TryGetValue(agentId, out var t) || t is null)
        {
            t = new SyncAgentToggle();
            AgentToggles[agentId] = t;
        }
        return t;
    }

    public static CloudSyncConfig Load(string? appDataOverride = null)
    {
        var path = CloudSyncPaths.GetConfigPath(appDataOverride);
        try
        {
            if (!File.Exists(path)) return new CloudSyncConfig();
            var raw = AtomicIo.ReadTextShared(path);
            var cfg = JsonSerializer.Deserialize<CloudSyncConfig>(raw, JsonRead.Indented) ?? new CloudSyncConfig();
            cfg.AgentToggles = cfg.AgentToggles is null
                ? new Dictionary<string, SyncAgentToggle>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, SyncAgentToggle>(cfg.AgentToggles, StringComparer.OrdinalIgnoreCase);
            cfg.CustomAgents ??= [];
            cfg.ExtraExcludedDirNames ??= [];
            cfg.Notion ??= new NotionSyncConfig();
            cfg.WebDav ??= new WebDavSyncConfig();
            cfg.S3 ??= new S3CompatibleSyncConfig();
            if (cfg.Argon2MemoryKiB <= 0) cfg.Argon2MemoryKiB = Argon2idKdf.DefaultMemorySizeKiB;
            if (cfg.Argon2Iterations <= 0) cfg.Argon2Iterations = Argon2idKdf.DefaultIterations;
            if (cfg.Argon2Parallelism <= 0) cfg.Argon2Parallelism = Argon2idKdf.DefaultParallelism;
            cfg.MaxSingleFileMb = Math.Clamp(cfg.MaxSingleFileMb <= 0 ? 5 : cfg.MaxSingleFileMb, 1, 50);
            cfg.StartupDelaySeconds = Math.Clamp(cfg.StartupDelaySeconds < 0 ? 5 : cfg.StartupDelaySeconds, 1, 60);
            cfg.MaxSnapshotsToKeep = Math.Clamp(cfg.MaxSnapshotsToKeep <= 0 ? 20 : cfg.MaxSnapshotsToKeep, 5, 100);
            cfg.CasChunkThresholdBytes = cfg.CasChunkThresholdBytes <= 0
                ? DefaultCasChunkThresholdBytes
                : Math.Clamp(cfg.CasChunkThresholdBytes, MinCasChunkThresholdBytes, MaxCasChunkThresholdBytes);
            if (string.IsNullOrWhiteSpace(cfg.DeviceId))
                cfg.DeviceId = $"{Environment.MachineName}-{Guid.NewGuid().ToString("N")[..6]}";
            return cfg;
        }
        catch
        {
            return new CloudSyncConfig();
        }
    }

    public bool TrySave(string? appDataOverride = null)
    {
        try
        {
            AtomicIo.WriteText(CloudSyncPaths.GetConfigPath(appDataOverride), JsonSerializer.Serialize(this, JsonRead.Indented));
            return true;
        }
        catch
        {
            return false;
        }
    }
}

internal enum PersonalMemoryCategory
{
    Identity = 0,
    Preferences = 1,
    Projects = 2,
    Workflow = 3,
    Facts = 4
}

internal sealed class PersonalMemoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public PersonalMemoryCategory Category { get; set; } = PersonalMemoryCategory.Preferences;
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public bool Pinned { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public bool Deleted { get; set; }
    public string? NotionPageId { get; set; }
    public string Source { get; set; } = "local";

    public PersonalMemoryEntry Clone() => new()
    {
        Id = Id,
        Category = Category,
        Title = Title,
        Content = Content,
        Tags = [.. (Tags ?? [])],
        Pinned = Pinned,
        Enabled = Enabled,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
        Deleted = Deleted,
        NotionPageId = NotionPageId,
        Source = Source
    };
}

internal sealed class PersonalMemoryDocument
{
    public int Version { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<PersonalMemoryEntry> Entries { get; set; } = [];
}

internal sealed class WrappedDekInfo
{
    public string Alg { get; set; } = "AES-256-GCM";
    public string Nonce { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Ct { get; set; } = string.Empty;
    public string? KeyId { get; set; }

    public WrappedDekInfo Clone() => new()
    {
        Alg = Alg,
        Nonce = Nonce,
        Tag = Tag,
        Ct = Ct,
        KeyId = KeyId
    };
}

internal sealed class CloudSyncFileEntry
{
    public string RelPath { get; set; } = string.Empty;
    public string Category { get; set; } = "general"; // memory | mcp | skill | native_memory | rules
    public string Sha256 { get; set; } = string.Empty;
    public DateTime MtimeUtc { get; set; } = DateTime.UtcNow;
    public long Size { get; set; }
    public bool Encrypted { get; set; }
    public int EncryptionVersion { get; set; } // 0/1 = legacy PBKDF2, 2 = Argon2id + per-object DEK
    public string? DriveFileId { get; set; }
    public string? StorageRelPath { get; set; }
    public string? EncryptedRelPath { get; set; }
    public WrappedDekInfo? WrappedDek { get; set; }
    public bool Deleted { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsCasChunked { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CasRecipeRelPath { get; set; }
}

internal sealed class CloudSyncManifest
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string LastDeviceId { get; set; } = string.Empty;
    public bool PassphraseEnabled { get; set; }
    public string? PassphraseSaltBase64 { get; set; }
    public int EncryptionVersion { get; set; }
    public string? KdfAlgorithm { get; set; }
    public int Argon2MemoryKiB { get; set; }
    public int Argon2Iterations { get; set; }
    public int Argon2Parallelism { get; set; }
    public bool SecretKeyRequired { get; set; }
    public bool RemotePathsEncrypted { get; set; }
    public string? KeyId { get; set; }
    public List<CloudSyncFileEntry> Files { get; set; } = [];
}

internal sealed class CloudSyncBaselineState
{
    public DateTime LastSyncUtc { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public Dictionary<string, CloudSyncFileEntry> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static CloudSyncBaselineState? Load(string? appDataOverride = null)
    {
        var path = CloudSyncPaths.GetBaselineStatePath(appDataOverride);
        try
        {
            if (!File.Exists(path)) return null;
            var s = JsonSerializer.Deserialize<CloudSyncBaselineState>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
            if (s is null) return null;
            s.Files = s.Files is null
                ? new Dictionary<string, CloudSyncFileEntry>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, CloudSyncFileEntry>(s.Files, StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch { return null; }
    }

    public void Save(string? appDataOverride = null)
    {
        AtomicIo.WriteText(CloudSyncPaths.GetBaselineStatePath(appDataOverride), JsonSerializer.Serialize(this, JsonRead.Indented));
    }
}

internal sealed record CloudSyncSkippedFile(string AgentId, string SkillName, string RelPath, long SizeBytes, string Reason);

internal sealed record CloudSyncChangeItem(string RelPath, string Action, string Detail);

internal sealed record CloudSyncCasUploadResult(
    bool Success,
    string Message,
    bool UsedCasChunking,
    string RelPath,
    string? CasRecipeRelPath,
    string? Sha256,
    long RawBytes,
    int TotalChunks,
    int UploadedChunks,
    int DeduplicatedChunks,
    long UploadedRawBytes,
    long UploadedStoredBytes,
    bool BlockedSensitive = false,
    bool ExcludedByFilter = false,
    bool ManifestConflict = false,
    string? ConflictSnapshotPath = null,
    bool Encrypted = false)
{
    public double UploadedRawRatio => RawBytes == 0 ? 0.0 : (double)UploadedRawBytes / RawBytes;
    public double UploadedStoredRatio => RawBytes == 0 ? 0.0 : (double)UploadedStoredBytes / RawBytes;
}

internal sealed record CloudSyncCasDownloadResult(
    bool Success,
    string Message,
    bool UsedCasChunking,
    string RelPath,
    byte[]? Bytes,
    string? CasRecipeRelPath,
    bool NeedsPassphraseUnlock = false,
    bool ExcludedByFilter = false);

internal sealed class CloudSyncSnapshotFileRecord
{
    public string OriginalPath { get; set; } = string.Empty;
    public string BackupRelPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}

internal sealed class CloudSyncSnapshotMeta
{
    public string SnapshotId { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string Reason { get; set; } = string.Empty;
    public List<CloudSyncSnapshotFileRecord> Files { get; set; } = [];
}

internal sealed class CloudSyncRunResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime FinishedUtc { get; set; } = DateTime.UtcNow;
    public int UploadedCount { get; set; }
    public int DownloadedCount { get; set; }
    public int MergedCount { get; set; }
    public int ConflictCount { get; set; }
    public int DeletedCount { get; set; }
    public int NotionPulledCount { get; set; }
    public int NotionPushedCount { get; set; }
    public string? SnapshotId { get; set; }
    public bool NeedsPassphraseUnlock { get; set; }
    public int BlockedSensitiveCount { get; set; }
    public List<string> BlockedSensitivePaths { get; set; } = [];
    public bool ManifestConflict { get; set; }
    public string? ConflictSnapshotPath { get; set; }
    public bool LegacyEncryptionDetected { get; set; }
    public List<string> InjectedTargets { get; set; } = [];
    public List<CloudSyncSkippedFile> SkippedLargeFiles { get; set; } = [];
    public List<CloudSyncChangeItem> Changes { get; set; } = [];

    public string FormatShortSummary()
    {
        if (!Success) return $"同步失败：{Message}";
        var parts = new List<string>();
        if (UploadedCount > 0) parts.Add($"↑{UploadedCount}");
        if (DownloadedCount > 0) parts.Add($"↓{DownloadedCount}");
        if (MergedCount > 0) parts.Add($"⇄{MergedCount}");
        if (NotionPulledCount + NotionPushedCount > 0) parts.Add($"Notion {NotionPulledCount}/{NotionPushedCount}");
        if (InjectedTargets.Count > 0) parts.Add($"已注入 {InjectedTargets.Count} 个 Agent");
        if (BlockedSensitiveCount > 0) parts.Add($"已拦截 {BlockedSensitiveCount} 项敏感明文");
        return parts.Count == 0 ? "已是最新（0 变更）" : string.Join(" · ", parts);
    }
}

internal sealed class CloudSyncHistoryEntry
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public bool Success { get; set; }
    public string Trigger { get; set; } = "manual";
    public string Summary { get; set; } = string.Empty;
    public string? SnapshotId { get; set; }
    public int Uploaded { get; set; }
    public int Downloaded { get; set; }
    public int Merged { get; set; }
    public int Conflicts { get; set; }
}
