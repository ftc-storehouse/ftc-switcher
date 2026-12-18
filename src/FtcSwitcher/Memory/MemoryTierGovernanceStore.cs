using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FtcSwitcher.Memory;

/// <summary>
/// Three-tier memory isolation model per Project AETHER 00 §6:
/// <list type="bullet">
///   <item><see cref="SessionEphemeral"/>: in-memory only, never persisted, cleared at session end.</item>
///   <item><see cref="WorkspaceEvent"/>: opt-in persisted, must never mix in full command lines or credentials.</item>
///   <item><see cref="LongTermPreference"/>: opt-in persisted user preferences.</item>
/// </list>
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum MemoryTier
{
    SessionEphemeral = 0,
    WorkspaceEvent = 1,
    LongTermPreference = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum MemoryGovernanceError
{
    None = 0,
    InvalidArgument = 1,
    NotFound = 2,
    Disabled = 3,
    BlockedTombstoned = 4,
    BlockedCommandLine = 5,
    BlockedCredential = 6,
    BlockedExcludedArtifact = 7,
    BlockedDeviceIdentifier = 8,
    SessionTierNotSyncable = 9
}

internal sealed record MemoryGovernancePolicy(
    bool GlobalEnabled = true,
    bool SessionEphemeralEnabled = true,
    bool WorkspaceEventEnabled = false,
    bool LongTermPreferenceEnabled = false)
{
    public bool IsTierEnabled(MemoryTier tier) => GlobalEnabled && tier switch
    {
        MemoryTier.SessionEphemeral => SessionEphemeralEnabled,
        MemoryTier.WorkspaceEvent => WorkspaceEventEnabled,
        MemoryTier.LongTermPreference => LongTermPreferenceEnabled,
        _ => false
    };
}

internal sealed record MemoryEntry(
    string Id,
    MemoryTier Tier,
    string Title,
    string Content,
    IReadOnlyList<string> Tags,
    IReadOnlyDictionary<string, string> Metadata,
    string? WorkspaceAlias,
    bool Syncable,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

internal sealed record MemoryTombstone(
    string EntryId,
    MemoryTier Tier,
    DateTimeOffset RevokedAtUtc,
    string Reason,
    bool Irreversible = true);

internal sealed record MemoryOperationResult<T>(
    bool Success,
    MemoryGovernanceError Error,
    string Message,
    T? Value = default)
{
    public static MemoryOperationResult<T> Ok(T? value, string message = "ok") =>
        new(true, MemoryGovernanceError.None, message, value);

    public static MemoryOperationResult<T> Fail(MemoryGovernanceError error, string message) =>
        new(false, error, message, default);
}

internal sealed record TombstoneFirstSyncResult(
    int AppliedTombstoneCount,
    int PurgedLocalCount,
    int UpsertedCount,
    IReadOnlyList<string> SuppressedResurrectionIds,
    IReadOnlyList<string> RejectedEntryIds,
    IReadOnlyDictionary<string, string> RejectionReasons);

internal sealed record SyncedDeviceRecord(
    string DeviceId,
    string DisplayName,
    bool IsOnline,
    DateTimeOffset LastSeenUtc,
    IReadOnlyList<string> AcknowledgedTombstoneIds,
    bool HasLocalBackup = false);

internal sealed record BackupRetentionRecord(
    string BackupId,
    string LocationLabel,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? ExpiresUtc,
    IReadOnlyList<MemoryTier> IncludedTiers,
    bool IsImmutableSnapshot,
    IReadOnlyList<string> ContainedEntryIds,
    bool ExactInventoryKnown = true);

internal sealed record OfflineDevicePendingRevocation(
    string DeviceId,
    string DisplayName,
    bool IsOnline,
    DateTimeOffset LastSeenUtc,
    IReadOnlyList<string> PendingTombstoneIds,
    bool HasLocalBackup,
    string StatusNote);

internal sealed record BackupRetentionScope(
    string BackupId,
    string LocationLabel,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? ExpiresUtc,
    bool IsExpired,
    bool IsImmutableSnapshot,
    IReadOnlyList<MemoryTier> IncludedTiers,
    IReadOnlyList<string> AffectedTombstoneIds,
    bool MayContainRevokedData,
    string RetentionNote);

internal sealed record RevocationRetentionReport(
    DateTimeOffset GeneratedAtUtc,
    int TotalTombstoneCount,
    IReadOnlyList<MemoryTombstone> Tombstones,
    IReadOnlyList<OfflineDevicePendingRevocation> OfflineDevices,
    IReadOnlyList<OfflineDevicePendingRevocation> OnlineDevicesPendingAck,
    IReadOnlyList<BackupRetentionScope> BackupScopes,
    bool HasPendingOfflineRevocations);

internal sealed record MemoryExportEnvelope(
    string Schema,
    bool SyncableOnly,
    DateTimeOffset ExportedAtUtc,
    IReadOnlyList<MemoryEntry> Entries,
    IReadOnlyList<MemoryTombstone> Tombstones,
    int ExcludedCount,
    IReadOnlyDictionary<string, int> ExcludedReasonCounts,
    int RedactedCount);

/// <summary>
/// Shared credential redaction, excluded-artifact filtering, and full-command-line detection
/// reused across memory governance and CRDT mirror adapters.
/// </summary>
internal static class MemorySanitizer
{
    public const string RedactedSecretPlaceholder = "[REDACTED_SECRET]";
    public const string RedactedPathPlaceholder = "[REDACTED_PATH]";

    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly HashSet<string> ExtraExcludedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "auth.json",
        "credentials.json",
        "embeddedauth.json",
        "embeddedoauthclients.json",
        "id_rsa",
        "id_ed25519",
        "id_ecdsa",
        ".env",
        ".env.local",
        ".npmrc",
        ".pypirc",
        ".netrc",
        "state.vscdb",
        "revocation-ledger.json",
        "stage-calibration.json"
    };

    private static readonly HashSet<string> DeviceIdentifierKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "deviceid", "device_id", "sourcedeviceid", "source_device_id",
        "machinename", "machine_name", "machineguid", "machine_guid",
        "computername", "computer_name", "hostname", "host_name",
        "adapterluid", "adapter_luid", "luid",
        "hardwareid", "hardware_id", "hwid", "hw_id",
        "gpuid", "gpu_id", "displayid", "display_id", "monitorid", "monitor_id", "edid",
        "macaddress", "mac_address", "mac",
        "serialnumber", "serial_number",
        "sensorpermission", "sensor_permission",
        "localcachepath", "local_cache_path"
    };

    private static readonly HashSet<string> CommandMetadataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "command", "commandline", "command_line", "cmd", "cmdline",
        "rawcommand", "raw_command", "shellcommand", "shell_command",
        "argv", "args", "arguments"
    };

    private static readonly HashSet<string> CredentialMetadataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "pwd", "secret", "clientsecret", "client_secret",
        "apikey", "api_key", "token", "accesstoken", "access_token",
        "refreshtoken", "refresh_token", "idtoken", "id_token",
        "authorization", "auth", "cookie", "set-cookie",
        "privatekey", "private_key", "credential", "credentials",
        "sessionid", "session_id", "bearer", "connectionstring", "connection_string", "dsn", "env"
    };

    private static readonly Regex[] ExtraSecretPatterns =
    [
        new(@"\b(?:ntn_|secret_)[A-Za-z0-9\-_]{16,}\b", RegexOptions.None, RxTimeout),
        new(@"\bxox[baprs]-[A-Za-z0-9\-]{10,}\b", RegexOptions.None, RxTimeout),
        new(@"\bBasic\s+[A-Za-z0-9+/=]{12,}\b", RegexOptions.IgnoreCase, RxTimeout),
        new(@"(?i)\b(authorization)\s*:\s*([^\r\n]{8,})", RegexOptions.None, RxTimeout),
        new(@"(?i)\b(cookie)\s*:\s*([^\r\n]{8,})", RegexOptions.None, RxTimeout),
        new(@"(?i)\b(token|secret|apikey|api_key|api-key|pwd|passwd|password|id_token|access_token|refresh_token|client_secret|private_key|session_id|connection_string|dsn)\s*[:=]\s*[""']?([^\s""'`,;]{6,})[""']?", RegexOptions.None, RxTimeout),
        new(@"\b[a-zA-Z][a-zA-Z0-9+\-.]*://[^\s:/@]+:[^\s/@]+@[^\s]+", RegexOptions.None, RxTimeout),
        new(@"-----BEGIN\s+[A-Z0-9 ]*KEY-----", RegexOptions.None, RxTimeout)
    ];

    private static readonly Regex DeviceIdAssignmentRx = new(
        @"(?i)\b(?:device[_-]?id|machine[_-]?guid|machine[_-]?name|adapter[_-]?luid|hardware[_-]?id|hw[_-]?id|monitor[_-]?id|display[_-]?id|gpu[_-]?id|serial[_-]?number|mac[_-]?address|edid)\s*[:=]\s*[^\s,;""']+",
        RegexOptions.None, RxTimeout);

    private static readonly Regex MacAddressRx = new(
        @"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ExcludedFileRefRx = new(
        @"(?i)(?:^|[\s\\/'""`(\[{,;])(stage-calibration\.json|auth\.json|credentials\.json|embeddedauth\.json|embeddedoauthclients\.json|id_rsa|id_ed25519|id_ecdsa|\.env(?:\.local)?|\.npmrc|\.pypirc|\.netrc|state\.vscdb|revocation-ledger\.json)(?:$|[\s\\/'""`)\]},;:])",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ShellOperatorRx = new(
        @"(?:&&|\|\||2>&1|\s\|\s|;\s+\S|\$\([^\)]+\)|`[^`]+`|\s>>?\s|\s<\s)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex CommandPrefixRx = new(
        @"(?i)(?:^|[\r\n])\s*(?:[""']?(?:[A-Za-z]:\\[^\s""']+|/(?:usr|bin|sbin|opt)/[^\s""']+)[""']?\s+(?:--?[A-Za-z0-9]|\S+\s+\S)|(?:cmd(?:\.exe)?|powershell(?:\.exe)?|pwsh(?:\.exe)?|bash|sh|zsh|wsl(?:\.exe)?|curl(?:\.exe)?|wget(?:\.exe)?|git(?:\.exe)?|dotnet(?:\.exe)?|npm|npx|pnpm|yarn|node(?:\.exe)?|python(?:3)?(?:\.exe)?|pip(?:3)?|cargo|rustc|go|java|ssh|scp|sftp|docker|kubectl|helm|aws|az|gcloud|sqlcmd|psql|mysql|sqlite3|rm|del|rmdir|copy|xcopy|robocopy|mv|move|cp|chmod|chown|sudo|runas|certutil|reg(?:\.exe)?|schtasks|sc(?:\.exe)?|net(?:\.exe)?|netsh|env|export|setx|cat|type|Get-Content|Set-Content|Invoke-WebRequest|Invoke-RestMethod|Invoke-Expression|Start-Process)\s+\S+)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex MultiCliFlagRx = new(
        @"(?:^|\s)(?:--[A-Za-z][A-Za-z0-9\-]{1,}|-[A-Za-z]{1,2}\s+[^\s\-])",
        RegexOptions.None, RxTimeout);

    private static readonly Regex WindowsAbsPathRx = new(
        @"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n\s]+\\)*[^\\/:*?""<>|\r\n\s]*",
        RegexOptions.None, RxTimeout);

    private static readonly Regex UnixHomePathRx = new(
        @"/(?:Users|home|root|etc)/[^\s""'`,;)\]}]+",
        RegexOptions.None, RxTimeout);

    public static bool IsExcludedArtifactFileName(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return false;
        var fileName = Path.GetFileName(nameOrPath.Trim());
        if (string.IsNullOrEmpty(fileName)) return false;
        return CloudSyncFilter.DefaultExcludedFileNames.Contains(fileName)
            || ExtraExcludedFileNames.Contains(fileName);
    }

    public static bool ReferencesExcludedArtifact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (IsExcludedArtifactFileName(text)) return true;
        foreach (var excluded in CloudSyncFilter.DefaultExcludedFileNames)
        {
            if (text.Contains(excluded, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return ExcludedFileRefRx.IsMatch(text);
    }

    public static bool IsDeviceIdentifierKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && DeviceIdentifierKeys.Contains(key.Trim());

    public static bool IsCommandMetadataKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && CommandMetadataKeys.Contains(key.Trim());

    public static bool IsCredentialMetadataKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && CredentialMetadataKeys.Contains(key.Trim());

    public static bool ContainsDeviceIdentifier(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return DeviceIdAssignmentRx.IsMatch(text) || MacAddressRx.IsMatch(text);
    }

    public static bool ContainsCredential(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var (_, count) = RedactSecrets(text);
        return count > 0;
    }

    public static bool LooksLikeFullCommandLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (ShellOperatorRx.IsMatch(text)) return true;
        if (CommandPrefixRx.IsMatch(text)) return true;
        return MultiCliFlagRx.Matches(text).Count >= 2;
    }

    public static (string Redacted, int Count) RedactSecrets(string? input)
    {
        if (string.IsNullOrEmpty(input)) return (string.Empty, 0);
        var (cur, total) = ContextBeamService.RedactAllSecrets(input);
        foreach (var rx in ExtraSecretPatterns)
        {
            cur = rx.Replace(cur, m =>
            {
                if (m.Value.Contains(RedactedSecretPlaceholder, StringComparison.Ordinal))
                    return m.Value;
                total++;
                return m.Groups.Count >= 3
                    ? $"{m.Groups[1].Value}={RedactedSecretPlaceholder}"
                    : RedactedSecretPlaceholder;
            });
        }
        return (cur, total);
    }

    public static (string Sanitized, int RedactedCount) RedactForExport(string? input, string? userHomeOverride = null)
    {
        if (string.IsNullOrEmpty(input)) return (string.Empty, 0);
        var (cur, count) = RedactSecrets(input);

        var normalized = CloudSyncFilter.NormalizeUserHomeForUpload(cur, userHomeOverride);
        if (!string.Equals(normalized, cur, StringComparison.Ordinal))
        {
            count++;
            cur = normalized;
        }

        cur = WindowsAbsPathRx.Replace(cur, _ => { count++; return RedactedPathPlaceholder; });
        cur = UnixHomePathRx.Replace(cur, _ => { count++; return RedactedPathPlaceholder; });
        cur = DeviceIdAssignmentRx.Replace(cur, _ => { count++; return "[REDACTED_DEVICE_ID]"; });
        cur = MacAddressRx.Replace(cur, _ => { count++; return "[REDACTED_DEVICE_ID]"; });
        return (cur, count);
    }
}

/// <summary>
/// Manages physically isolated three-tier memory storage (<see cref="MemoryTier"/>),
/// full user governance (list/get/update/redacted export/delete/tier &amp; global toggles),
/// tombstone-first revocation on sync/backup restore, and offline device + backup retention reports.
/// </summary>
internal sealed class MemoryTierGovernanceStore
{
    public const string ExportSchema = "ftc-memory-export/v1";
    public const string PolicyFileName = "governance-policy.json";
    public const string WorkspaceEventsFileName = "workspace-events.json";
    public const string LongTermPreferencesFileName = "long-term-preferences.json";
    public const string TombstonesFileName = "tombstones.json";
    public const string RevocationLedgerFileName = "revocation-ledger.json";

    private readonly object _gate = new();
    private readonly string? _storageDir;
    private readonly Func<DateTimeOffset> _clock;

    // Physically segregated tier stores. SessionEphemeral has NO file backing anywhere.
    private readonly Dictionary<string, MemoryEntry> _sessionEntries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemoryTombstone> _sessionTombstones = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemoryEntry> _workspaceEntries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemoryEntry> _longTermEntries = new(StringComparer.Ordinal);

    // Persisted irreversible tombstones for WorkspaceEvent and LongTermPreference.
    private readonly Dictionary<string, MemoryTombstone> _tombstones = new(StringComparer.Ordinal);

    // Local-only revocation tracking ledger (never emitted into syncable exports).
    private readonly Dictionary<string, SyncedDeviceRecord> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BackupRetentionRecord> _backups = new(StringComparer.Ordinal);

    private MemoryGovernancePolicy _policy;

    public MemoryTierGovernanceStore(
        string? storageDirectory = null,
        MemoryGovernancePolicy? initialPolicy = null,
        Func<DateTimeOffset>? clock = null)
    {
        _storageDir = string.IsNullOrWhiteSpace(storageDirectory) ? null : Path.GetFullPath(storageDirectory);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _policy = initialPolicy ?? new MemoryGovernancePolicy();

        if (_storageDir is not null)
            LoadFromDisk();
    }

    public MemoryGovernancePolicy GetPolicy()
    {
        lock (_gate) return _policy;
    }

    public void SetGlobalEnabled(bool enabled)
    {
        lock (_gate)
        {
            _policy = _policy with { GlobalEnabled = enabled };
            SavePolicy();
        }
    }

    public void SetTierEnabled(MemoryTier tier, bool enabled, bool purgeExisting = false)
    {
        lock (_gate)
        {
            _policy = tier switch
            {
                MemoryTier.SessionEphemeral => _policy with { SessionEphemeralEnabled = enabled },
                MemoryTier.WorkspaceEvent => _policy with { WorkspaceEventEnabled = enabled },
                MemoryTier.LongTermPreference => _policy with { LongTermPreferenceEnabled = enabled },
                _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, null)
            };

            if (purgeExisting)
            {
                var bucket = GetBucket(tier);
                if (tier == MemoryTier.SessionEphemeral)
                {
                    bucket.Clear();
                }
                else
                {
                    var now = _clock();
                    foreach (var entry in bucket.Values)
                        RecordTombstoneLocked(entry.Id, tier, now, "tier-purged");
                    bucket.Clear();
                    SaveTier(tier);
                    SaveTombstones();
                }
            }

            SavePolicy();
        }
    }

    /// <summary>
    /// Clears all in-memory <see cref="MemoryTier.SessionEphemeral"/> data and session tombstones.
    /// Never writes to disk.
    /// </summary>
    public int EndSession()
    {
        lock (_gate)
        {
            var cleared = _sessionEntries.Count;
            _sessionEntries.Clear();
            _sessionTombstones.Clear();
            return cleared;
        }
    }

    public MemoryOperationResult<MemoryEntry> Add(
        MemoryTier tier,
        string title,
        string content,
        string? id = null,
        IReadOnlyList<string>? tags = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        string? workspaceAlias = null,
        bool syncable = true)
    {
        var cleanTitle = (title ?? string.Empty).Trim();
        var cleanContent = (content ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanTitle) && string.IsNullOrEmpty(cleanContent))
            return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.InvalidArgument, "标题和内容不能同时为空。");

        var entryId = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id.Trim();
        var cleanTags = NormalizeTags(tags);
        var cleanMeta = NormalizeMetadata(metadata);
        var cleanAlias = string.IsNullOrWhiteSpace(workspaceAlias) ? null : workspaceAlias.Trim();
        var effectiveSyncable = tier != MemoryTier.SessionEphemeral && syncable;

        var validation = ValidateForTier(tier, entryId, cleanTitle, cleanContent, cleanMeta);
        if (validation.Error != MemoryGovernanceError.None)
            return MemoryOperationResult<MemoryEntry>.Fail(validation.Error, validation.Message);

        lock (_gate)
        {
            if (!_policy.IsTierEnabled(tier))
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.Disabled, $"记忆层 {tier} 或全局记忆开关已关闭。");

            if (IsTombstonedLocked(entryId, tier))
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.BlockedTombstoned, $"条目 {entryId} 已被不可逆撤销，禁止复活。");

            // Ensure ID uniqueness across tiers.
            if (FindEntryTierLocked(entryId) is { } existingTier && existingTier != tier)
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.InvalidArgument, $"条目 {entryId} 已存在于 {existingTier} 层，禁止跨层覆盖。");

            var now = _clock();
            var bucket = GetBucket(tier);
            var created = bucket.TryGetValue(entryId, out var prev) ? prev.CreatedUtc : now;
            var entry = new MemoryEntry(entryId, tier, cleanTitle, cleanContent, cleanTags, cleanMeta, cleanAlias, effectiveSyncable, created, now);
            bucket[entryId] = entry;

            if (tier != MemoryTier.SessionEphemeral)
                SaveTier(tier);

            return MemoryOperationResult<MemoryEntry>.Ok(CloneEntry(entry));
        }
    }

    public MemoryEntry? Get(string id, MemoryTier? tier = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        lock (_gate)
        {
            if (_tombstones.ContainsKey(key)) return null;
            if (tier is { } t)
            {
                if (t == MemoryTier.SessionEphemeral && _sessionTombstones.ContainsKey(key)) return null;
                return GetBucket(t).TryGetValue(key, out var e) ? CloneEntry(e) : null;
            }

            if (!_sessionTombstones.ContainsKey(key) && _sessionEntries.TryGetValue(key, out var s)) return CloneEntry(s);
            if (_workspaceEntries.TryGetValue(key, out var w)) return CloneEntry(w);
            if (_longTermEntries.TryGetValue(key, out var l)) return CloneEntry(l);
            return null;
        }
    }

    public IReadOnlyList<MemoryEntry> List(
        MemoryTier? tier = null,
        string? tag = null,
        string? workspaceAlias = null)
    {
        lock (_gate)
        {
            IEnumerable<MemoryEntry> source = tier switch
            {
                MemoryTier.SessionEphemeral => _sessionEntries.Values,
                MemoryTier.WorkspaceEvent => _workspaceEntries.Values,
                MemoryTier.LongTermPreference => _longTermEntries.Values,
                null => _sessionEntries.Values.Concat(_workspaceEntries.Values).Concat(_longTermEntries.Values),
                _ => []
            };

            if (!string.IsNullOrWhiteSpace(tag))
            {
                var targetTag = tag.Trim();
                source = source.Where(e => e.Tags.Contains(targetTag, StringComparer.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(workspaceAlias))
            {
                var alias = workspaceAlias.Trim();
                source = source.Where(e => string.Equals(e.WorkspaceAlias, alias, StringComparison.OrdinalIgnoreCase));
            }

            return source
                .OrderBy(e => e.Tier)
                .ThenBy(e => e.CreatedUtc)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(CloneEntry)
                .ToList();
        }
    }

    public MemoryOperationResult<MemoryEntry> Update(
        string id,
        string? title = null,
        string? content = null,
        IReadOnlyList<string>? tags = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        string? workspaceAlias = null,
        bool? syncable = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.InvalidArgument, "条目 ID 不能为空。");
        var key = id.Trim();

        lock (_gate)
        {
            if (_tombstones.ContainsKey(key) || _sessionTombstones.ContainsKey(key))
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.BlockedTombstoned, $"条目 {key} 已被撤销，无法修改。");

            var foundTier = FindEntryTierLocked(key);
            if (foundTier is null)
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.NotFound, $"未找到条目 {key}。");

            var tier = foundTier.Value;
            if (!_policy.IsTierEnabled(tier))
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.Disabled, $"记忆层 {tier} 或全局记忆开关已关闭。");

            var bucket = GetBucket(tier);
            var existing = bucket[key];
            var nextTitle = title is null ? existing.Title : title.Trim();
            var nextContent = content is null ? existing.Content : content.Trim();
            if (string.IsNullOrEmpty(nextTitle) && string.IsNullOrEmpty(nextContent))
                return MemoryOperationResult<MemoryEntry>.Fail(MemoryGovernanceError.InvalidArgument, "标题和内容不能同时为空。");

            var nextTags = tags is null ? existing.Tags : NormalizeTags(tags);
            var nextMeta = metadata is null ? existing.Metadata : NormalizeMetadata(metadata);
            var nextAlias = workspaceAlias is null ? existing.WorkspaceAlias : (string.IsNullOrWhiteSpace(workspaceAlias) ? null : workspaceAlias.Trim());
            var nextSyncable = tier != MemoryTier.SessionEphemeral && (syncable ?? existing.Syncable);

            var validation = ValidateForTier(tier, key, nextTitle, nextContent, nextMeta);
            if (validation.Error != MemoryGovernanceError.None)
                return MemoryOperationResult<MemoryEntry>.Fail(validation.Error, validation.Message);

            var updated = new MemoryEntry(key, tier, nextTitle, nextContent, nextTags, nextMeta, nextAlias, nextSyncable, existing.CreatedUtc, _clock());
            bucket[key] = updated;

            if (tier != MemoryTier.SessionEphemeral)
                SaveTier(tier);

            return MemoryOperationResult<MemoryEntry>.Ok(CloneEntry(updated));
        }
    }

    /// <summary>
    /// Deletes an entry and writes an irreversible tombstone (in-memory only for <see cref="MemoryTier.SessionEphemeral"/>,
    /// persisted for <see cref="MemoryTier.WorkspaceEvent"/> and <see cref="MemoryTier.LongTermPreference"/>).
    /// Remains callable even when capture switches are turned off so users always retain deletion rights.
    /// </summary>
    public MemoryOperationResult<MemoryTombstone> Delete(
        string id,
        string reason = "user-deleted",
        MemoryTier? defaultPersistentTierIfMissing = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            return MemoryOperationResult<MemoryTombstone>.Fail(MemoryGovernanceError.InvalidArgument, "条目 ID 不能为空。");

        var key = id.Trim();
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "user-deleted" : reason.Trim();

        lock (_gate)
        {
            if (_tombstones.TryGetValue(key, out var existingTombstone))
                return MemoryOperationResult<MemoryTombstone>.Ok(existingTombstone, "already-revoked");

            var foundTier = FindEntryTierLocked(key);
            if (foundTier == MemoryTier.SessionEphemeral)
            {
                _sessionEntries.Remove(key);
                var sessionTombstone = new MemoryTombstone(key, MemoryTier.SessionEphemeral, _clock(), cleanReason, Irreversible: true);
                _sessionTombstones[key] = sessionTombstone;
                return MemoryOperationResult<MemoryTombstone>.Ok(sessionTombstone, "session-deleted");
            }

            if (foundTier is { } persistentTier)
            {
                GetBucket(persistentTier).Remove(key);
                var tombstone = RecordTombstoneLocked(key, persistentTier, _clock(), cleanReason);
                SaveTier(persistentTier);
                SaveTombstones();
                return MemoryOperationResult<MemoryTombstone>.Ok(tombstone, "deleted-with-tombstone");
            }

            if (defaultPersistentTierIfMissing is { } fallback && fallback != MemoryTier.SessionEphemeral)
            {
                var tombstone = RecordTombstoneLocked(key, fallback, _clock(), cleanReason);
                SaveTombstones();
                return MemoryOperationResult<MemoryTombstone>.Ok(tombstone, "revoked-by-tombstone");
            }

            return MemoryOperationResult<MemoryTombstone>.Fail(MemoryGovernanceError.NotFound, $"未找到条目 {key}。");
        }
    }

    public IReadOnlyList<MemoryTombstone> GetTombstones(bool includeSession = false)
    {
        lock (_gate)
        {
            IEnumerable<MemoryTombstone> all = _tombstones.Values;
            if (includeSession) all = all.Concat(_sessionTombstones.Values);
            return all.OrderBy(t => t.RevokedAtUtc).ThenBy(t => t.EntryId, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// Exports a redacted JSON snapshot. When <paramref name="syncableOnly"/> is <c>true</c>,
    /// strictly excludes <see cref="MemoryTier.SessionEphemeral"/>, non-syncable entries,
    /// <c>stage-calibration.json</c> and other excluded artifacts, device identifiers, and credentials.
    /// </summary>
    public string ExportJson(bool syncableOnly = true, bool includeSession = false, string? userHomeOverride = null)
    {
        var envelope = BuildExportEnvelope(syncableOnly, includeSession, userHomeOverride);
        return JsonSerializer.Serialize(envelope, JsonRead.Indented);
    }

    public MemoryExportEnvelope BuildExportEnvelope(bool syncableOnly = true, bool includeSession = false, string? userHomeOverride = null)
    {
        var allowSession = !syncableOnly && includeSession;
        var exportedEntries = new List<MemoryEntry>();
        var excludedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        int excludedTotal = 0;
        int redactedTotal = 0;

        void CountExclusion(string reason)
        {
            excludedTotal++;
            excludedCounts[reason] = excludedCounts.TryGetValue(reason, out var c) ? c + 1 : 1;
        }

        lock (_gate)
        {
            var candidates = _workspaceEntries.Values
                .Concat(_longTermEntries.Values)
                .Concat(_sessionEntries.Values)
                .OrderBy(e => e.Tier)
                .ThenBy(e => e.Id, StringComparer.Ordinal);

            foreach (var entry in candidates)
            {
                if (_tombstones.ContainsKey(entry.Id))
                    continue;

                if (entry.Tier == MemoryTier.SessionEphemeral && !allowSession)
                {
                    CountExclusion("session-ephemeral");
                    continue;
                }

                if (syncableOnly && !entry.Syncable)
                {
                    CountExclusion("marked-non-syncable");
                    continue;
                }

                if (ContainsExcludedArtifact(entry))
                {
                    CountExclusion("excluded-artifact");
                    continue;
                }

                var hasCred = ContainsCredential(entry);
                var hasDeviceId = ContainsDeviceIdentifier(entry);
                if (syncableOnly && hasCred)
                {
                    CountExclusion("credential-excluded");
                    continue;
                }
                if (syncableOnly && hasDeviceId)
                {
                    CountExclusion("device-identifier-excluded");
                    continue;
                }

                var (cleanTitle, r1) = MemorySanitizer.RedactForExport(entry.Title, userHomeOverride);
                var (cleanContent, r2) = MemorySanitizer.RedactForExport(entry.Content, userHomeOverride);
                redactedTotal += r1 + r2;

                string? cleanAlias = null;
                if (!string.IsNullOrWhiteSpace(entry.WorkspaceAlias))
                {
                    var (a, ra) = MemorySanitizer.RedactForExport(entry.WorkspaceAlias, userHomeOverride);
                    cleanAlias = a;
                    redactedTotal += ra;
                }

                var cleanMeta = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in entry.Metadata.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (MemorySanitizer.IsDeviceIdentifierKey(kv.Key)
                        || MemorySanitizer.IsCredentialMetadataKey(kv.Key)
                        || MemorySanitizer.IsCommandMetadataKey(kv.Key))
                    {
                        redactedTotal++;
                        continue;
                    }
                    var (mv, rm) = MemorySanitizer.RedactForExport(kv.Value, userHomeOverride);
                    cleanMeta[kv.Key] = mv;
                    redactedTotal += rm;
                }

                var cleanTags = new List<string>(entry.Tags.Count);
                foreach (var tag in entry.Tags)
                {
                    var (tv, rt) = MemorySanitizer.RedactForExport(tag, userHomeOverride);
                    cleanTags.Add(tv);
                    redactedTotal += rt;
                }

                exportedEntries.Add(new MemoryEntry(
                    entry.Id,
                    entry.Tier,
                    cleanTitle,
                    cleanContent,
                    cleanTags,
                    cleanMeta,
                    cleanAlias,
                    entry.Syncable,
                    entry.CreatedUtc,
                    entry.UpdatedUtc));
            }

            var exportedTombstones = _tombstones.Values
                .OrderBy(t => t.EntryId, StringComparer.Ordinal)
                .Select(t =>
                {
                    var (cleanReason, rr) = MemorySanitizer.RedactForExport(t.Reason, userHomeOverride);
                    redactedTotal += rr;
                    return t with { Reason = cleanReason };
                })
                .ToList();

            return new MemoryExportEnvelope(
                ExportSchema,
                syncableOnly,
                _clock(),
                exportedEntries,
                exportedTombstones,
                excludedTotal,
                excludedCounts,
                redactedTotal);
        }
    }

    public void RegisterDevice(
        string deviceId,
        string displayName,
        bool isOnline,
        DateTimeOffset lastSeenUtc,
        IEnumerable<string>? acknowledgedTombstoneIds = null,
        bool hasLocalBackup = false)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new ArgumentException("deviceId 不能为空。", nameof(deviceId));

        var id = deviceId.Trim();
        var acks = (acknowledgedTombstoneIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        lock (_gate)
        {
            _devices[id] = new SyncedDeviceRecord(
                id,
                string.IsNullOrWhiteSpace(displayName) ? id : displayName.Trim(),
                isOnline,
                lastSeenUtc,
                acks,
                hasLocalBackup);
            SaveRevocationLedger();
        }
    }

    public void UpdateDeviceStatus(
        string deviceId,
        bool isOnline,
        DateTimeOffset? lastSeenUtc = null,
        IEnumerable<string>? acknowledgedTombstoneIds = null,
        bool? hasLocalBackup = null)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;
        var id = deviceId.Trim();
        lock (_gate)
        {
            if (!_devices.TryGetValue(id, out var existing)) return;
            var mergedAcks = new HashSet<string>(existing.AcknowledgedTombstoneIds, StringComparer.Ordinal);
            if (acknowledgedTombstoneIds is not null)
            {
                foreach (var tid in acknowledgedTombstoneIds)
                {
                    if (!string.IsNullOrWhiteSpace(tid)) mergedAcks.Add(tid.Trim());
                }
            }

            _devices[id] = existing with
            {
                IsOnline = isOnline,
                LastSeenUtc = lastSeenUtc ?? _clock(),
                AcknowledgedTombstoneIds = mergedAcks.OrderBy(s => s, StringComparer.Ordinal).ToList(),
                HasLocalBackup = hasLocalBackup ?? existing.HasLocalBackup
            };
            SaveRevocationLedger();
        }
    }

    public void RegisterBackup(
        string backupId,
        string locationLabel,
        DateTimeOffset createdUtc,
        DateTimeOffset? expiresUtc,
        IReadOnlyList<MemoryTier> includedTiers,
        bool isImmutableSnapshot = false,
        IEnumerable<string>? containedEntryIds = null)
    {
        if (string.IsNullOrWhiteSpace(backupId))
            throw new ArgumentException("backupId 不能为空。", nameof(backupId));

        var id = backupId.Trim();
        var exact = containedEntryIds is not null;
        var ids = (containedEntryIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        lock (_gate)
        {
            _backups[id] = new BackupRetentionRecord(
                id,
                string.IsNullOrWhiteSpace(locationLabel) ? id : locationLabel.Trim(),
                createdUtc,
                expiresUtc,
                (includedTiers ?? []).Distinct().OrderBy(t => t).ToList(),
                isImmutableSnapshot,
                ids,
                exact);
            SaveRevocationLedger();
        }
    }

    /// <summary>
    /// Applies revocation tombstones strictly BEFORE ingesting entries.
    /// Neither stale remote entries nor older backups can resurrect revoked entries.
    /// </summary>
    public TombstoneFirstSyncResult ApplySyncPayloadTombstoneFirst(
        IEnumerable<MemoryEntry>? incomingEntries,
        IEnumerable<MemoryTombstone>? incomingTombstones)
    {
        int appliedTombstones = 0;
        int purgedLocal = 0;
        int upserted = 0;
        var suppressed = new List<string>();
        var rejected = new List<string>();
        var rejectionReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        bool workspaceDirty = false;
        bool longTermDirty = false;
        bool tombstonesDirty = false;

        lock (_gate)
        {
            // Phase 1: ingest all persistent tombstones first and purge any matching local entries.
            if (incomingTombstones is not null)
            {
                foreach (var t in incomingTombstones)
                {
                    if (t is null || string.IsNullOrWhiteSpace(t.EntryId) || t.Tier == MemoryTier.SessionEphemeral)
                        continue;

                    var key = t.EntryId.Trim();
                    if (!_tombstones.TryGetValue(key, out var existing) || t.RevokedAtUtc > existing.RevokedAtUtc)
                    {
                        _tombstones[key] = t with { EntryId = key, Irreversible = true };
                        appliedTombstones++;
                        tombstonesDirty = true;
                    }

                    if (_workspaceEntries.Remove(key)) { purgedLocal++; workspaceDirty = true; }
                    if (_longTermEntries.Remove(key)) { purgedLocal++; longTermDirty = true; }
                    _sessionEntries.Remove(key);
                }
            }

            // Phase 2: ingest entries, blocking resurrection of any tombstoned ID.
            if (incomingEntries is not null)
            {
                foreach (var raw in incomingEntries)
                {
                    if (raw is null || string.IsNullOrWhiteSpace(raw.Id))
                        continue;

                    var key = raw.Id.Trim();
                    if (raw.Tier == MemoryTier.SessionEphemeral)
                    {
                        rejected.Add(key);
                        rejectionReasons[key] = MemoryGovernanceError.SessionTierNotSyncable.ToString();
                        continue;
                    }

                    if (_tombstones.ContainsKey(key))
                    {
                        suppressed.Add(key);
                        continue;
                    }

                    if (ContainsExcludedArtifact(raw))
                    {
                        rejected.Add(key);
                        rejectionReasons[key] = MemoryGovernanceError.BlockedExcludedArtifact.ToString();
                        continue;
                    }

                    if (ContainsCredential(raw))
                    {
                        rejected.Add(key);
                        rejectionReasons[key] = MemoryGovernanceError.BlockedCredential.ToString();
                        continue;
                    }

                    if (ContainsDeviceIdentifier(raw))
                    {
                        rejected.Add(key);
                        rejectionReasons[key] = MemoryGovernanceError.BlockedDeviceIdentifier.ToString();
                        continue;
                    }

                    var validation = ValidateForTier(raw.Tier, key, raw.Title, raw.Content, raw.Metadata);
                    if (validation.Error != MemoryGovernanceError.None)
                    {
                        rejected.Add(key);
                        rejectionReasons[key] = validation.Error.ToString();
                        continue;
                    }

                    var bucket = GetBucket(raw.Tier);
                    var normalized = CloneEntry(raw) with
                    {
                        Id = key,
                        Tags = NormalizeTags(raw.Tags),
                        Metadata = NormalizeMetadata(raw.Metadata),
                        Syncable = true
                    };

                    if (!bucket.TryGetValue(key, out var existing) || CompareForTieBreak(normalized, existing) > 0)
                    {
                        bucket[key] = normalized;
                        upserted++;
                        if (raw.Tier == MemoryTier.WorkspaceEvent) workspaceDirty = true;
                        else if (raw.Tier == MemoryTier.LongTermPreference) longTermDirty = true;
                    }
                }
            }

            if (tombstonesDirty) SaveTombstones();
            if (workspaceDirty) SaveTier(MemoryTier.WorkspaceEvent);
            if (longTermDirty) SaveTier(MemoryTier.LongTermPreference);
        }

        return new TombstoneFirstSyncResult(
            appliedTombstones,
            purgedLocal,
            upserted,
            suppressed,
            rejected,
            rejectionReasons);
    }

    /// <summary>
    /// Restores entries from a historical backup using tombstone-first semantics so revoked entries never resurrect.
    /// </summary>
    public TombstoneFirstSyncResult RestoreBackup(
        IEnumerable<MemoryEntry>? backupEntries,
        IEnumerable<MemoryTombstone>? backupTombstones = null) =>
        ApplySyncPayloadTombstoneFirst(backupEntries, backupTombstones);

    public RevocationRetentionReport GenerateRevocationRetentionReport(DateTimeOffset? asOfUtc = null)
    {
        var now = asOfUtc ?? _clock();
        lock (_gate)
        {
            var allTombstones = _tombstones.Values
                .OrderBy(t => t.RevokedAtUtc)
                .ThenBy(t => t.EntryId, StringComparer.Ordinal)
                .ToList();
            var allTombstoneIds = allTombstones.Select(t => t.EntryId).ToHashSet(StringComparer.Ordinal);

            var offlineDevices = new List<OfflineDevicePendingRevocation>();
            var onlinePending = new List<OfflineDevicePendingRevocation>();

            foreach (var device in _devices.Values.OrderBy(d => d.DeviceId, StringComparer.Ordinal))
            {
                var ackSet = device.AcknowledgedTombstoneIds.ToHashSet(StringComparer.Ordinal);
                var pending = allTombstoneIds
                    .Where(tid => !ackSet.Contains(tid))
                    .OrderBy(tid => tid, StringComparer.Ordinal)
                    .ToList();

                if (!device.IsOnline)
                {
                    var note = pending.Count > 0
                        ? $"离线设备尚有 {pending.Count} 条撤销墓碑待联网同步应用。"
                        : "离线设备已确认全部当前撤销墓碑。";
                    offlineDevices.Add(new OfflineDevicePendingRevocation(
                        device.DeviceId, device.DisplayName, false, device.LastSeenUtc, pending, device.HasLocalBackup, note));
                }
                else if (pending.Count > 0)
                {
                    onlinePending.Add(new OfflineDevicePendingRevocation(
                        device.DeviceId, device.DisplayName, true, device.LastSeenUtc, pending, device.HasLocalBackup,
                        $"在线设备尚有 {pending.Count} 条撤销墓碑待确认。"));
                }
            }

            var backupScopes = new List<BackupRetentionScope>();
            foreach (var backup in _backups.Values.OrderBy(b => b.CreatedUtc).ThenBy(b => b.BackupId, StringComparer.Ordinal))
            {
                var expired = backup.ExpiresUtc is { } exp && exp <= now;
                var containedSet = backup.ContainedEntryIds.ToHashSet(StringComparer.Ordinal);
                List<string> affected;
                bool mayContain;

                if (backup.ExactInventoryKnown)
                {
                    affected = allTombstones
                        .Where(t => containedSet.Contains(t.EntryId))
                        .Select(t => t.EntryId)
                        .OrderBy(s => s, StringComparer.Ordinal)
                        .ToList();
                    mayContain = affected.Count > 0;
                }
                else
                {
                    affected = allTombstones
                        .Where(t => backup.IncludedTiers.Contains(t.Tier) && backup.CreatedUtc <= t.RevokedAtUtc)
                        .Select(t => t.EntryId)
                        .OrderBy(s => s, StringComparer.Ordinal)
                        .ToList();
                    mayContain = affected.Count > 0;
                }

                string note;
                if (!mayContain)
                    note = "该备份不包含受当前撤销影响的条目。";
                else if (expired)
                    note = "该备份已过期，建议清理；即使尝试恢复也会被墓碑优先拦截。";
                else if (backup.IsImmutableSnapshot)
                    note = backup.ExpiresUtc is { } e
                        ? $"不可变快照（保留至 {e:yyyy-MM-ddTHH:mm:ssZ}），恢复时将由墓碑优先拦截，禁止复活已撤销条目。"
                        : "不可变快照（无自动过期时间），恢复时将由墓碑优先拦截，禁止复活已撤销条目。";
                else
                    note = backup.ExpiresUtc is { } e
                        ? $"可变备份（保留至 {e:yyyy-MM-ddTHH:mm:ssZ}），包含已撤销条目，建议重写或等待过期。"
                        : "可变备份（无自动过期时间），包含已撤销条目，建议立即清理或重写。";

                backupScopes.Add(new BackupRetentionScope(
                    backup.BackupId,
                    backup.LocationLabel,
                    backup.CreatedUtc,
                    backup.ExpiresUtc,
                    expired,
                    backup.IsImmutableSnapshot,
                    backup.IncludedTiers,
                    affected,
                    mayContain,
                    note));
            }

            var hasPendingOffline = offlineDevices.Any(d => d.PendingTombstoneIds.Count > 0);
            return new RevocationRetentionReport(
                now,
                allTombstones.Count,
                allTombstones,
                offlineDevices,
                onlinePending,
                backupScopes,
                hasPendingOffline);
        }
    }

    private Dictionary<string, MemoryEntry> GetBucket(MemoryTier tier) => tier switch
    {
        MemoryTier.SessionEphemeral => _sessionEntries,
        MemoryTier.WorkspaceEvent => _workspaceEntries,
        MemoryTier.LongTermPreference => _longTermEntries,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, null)
    };

    private MemoryTier? FindEntryTierLocked(string id)
    {
        if (_sessionEntries.ContainsKey(id)) return MemoryTier.SessionEphemeral;
        if (_workspaceEntries.ContainsKey(id)) return MemoryTier.WorkspaceEvent;
        if (_longTermEntries.ContainsKey(id)) return MemoryTier.LongTermPreference;
        return null;
    }

    private bool IsTombstonedLocked(string id, MemoryTier tier) =>
        _tombstones.ContainsKey(id) || (tier == MemoryTier.SessionEphemeral && _sessionTombstones.ContainsKey(id));

    private MemoryTombstone RecordTombstoneLocked(string id, MemoryTier tier, DateTimeOffset now, string reason)
    {
        var tombstone = new MemoryTombstone(id, tier, now, reason, Irreversible: true);
        _tombstones[id] = tombstone;
        return tombstone;
    }

    private static (MemoryGovernanceError Error, string Message) ValidateForTier(
        MemoryTier tier,
        string id,
        string title,
        string content,
        IReadOnlyDictionary<string, string> metadata)
    {
        if (MemorySanitizer.ReferencesExcludedArtifact(id)
            || MemorySanitizer.ReferencesExcludedArtifact(title)
            || MemorySanitizer.ReferencesExcludedArtifact(content))
        {
            return (MemoryGovernanceError.BlockedExcludedArtifact, "禁止将本机校准文件或凭据文件（如 stage-calibration.json / auth.json）写入记忆库。");
        }

        foreach (var kv in metadata)
        {
            if (MemorySanitizer.ReferencesExcludedArtifact(kv.Key) || MemorySanitizer.ReferencesExcludedArtifact(kv.Value))
                return (MemoryGovernanceError.BlockedExcludedArtifact, $"元数据键 {kv.Key} 引用了被排除的本机私有或凭据文件。");
        }

        if (tier == MemoryTier.WorkspaceEvent)
        {
            if (MemorySanitizer.ContainsCredential(title) || MemorySanitizer.ContainsCredential(content))
                return (MemoryGovernanceError.BlockedCredential, "WorkspaceEvent 层严格禁止混入凭据或密钥。");

            if (MemorySanitizer.LooksLikeFullCommandLine(title) || MemorySanitizer.LooksLikeFullCommandLine(content))
                return (MemoryGovernanceError.BlockedCommandLine, "WorkspaceEvent 层严格禁止混入完整命令行。");

            if (MemorySanitizer.ContainsDeviceIdentifier(title) || MemorySanitizer.ContainsDeviceIdentifier(content))
                return (MemoryGovernanceError.BlockedDeviceIdentifier, "WorkspaceEvent 层禁止混入设备标识符。");

            foreach (var kv in metadata)
            {
                if (MemorySanitizer.IsCredentialMetadataKey(kv.Key) || MemorySanitizer.ContainsCredential(kv.Value))
                    return (MemoryGovernanceError.BlockedCredential, $"WorkspaceEvent 层禁止包含凭据元数据键 {kv.Key}。");
                if (MemorySanitizer.IsCommandMetadataKey(kv.Key) || MemorySanitizer.LooksLikeFullCommandLine(kv.Value))
                    return (MemoryGovernanceError.BlockedCommandLine, $"WorkspaceEvent 层禁止包含命令行元数据键 {kv.Key}。");
                if (MemorySanitizer.IsDeviceIdentifierKey(kv.Key) || MemorySanitizer.ContainsDeviceIdentifier(kv.Value))
                    return (MemoryGovernanceError.BlockedDeviceIdentifier, $"WorkspaceEvent 层禁止包含设备标识元数据键 {kv.Key}。");
            }
        }

        return (MemoryGovernanceError.None, string.Empty);
    }

    private static bool ContainsExcludedArtifact(MemoryEntry entry) =>
        MemorySanitizer.ReferencesExcludedArtifact(entry.Id)
        || MemorySanitizer.ReferencesExcludedArtifact(entry.Title)
        || MemorySanitizer.ReferencesExcludedArtifact(entry.Content)
        || MemorySanitizer.ReferencesExcludedArtifact(entry.WorkspaceAlias)
        || entry.Tags.Any(MemorySanitizer.ReferencesExcludedArtifact)
        || entry.Metadata.Any(kv => MemorySanitizer.ReferencesExcludedArtifact(kv.Key) || MemorySanitizer.ReferencesExcludedArtifact(kv.Value));

    private static bool ContainsCredential(MemoryEntry entry) =>
        MemorySanitizer.ContainsCredential(entry.Title)
        || MemorySanitizer.ContainsCredential(entry.Content)
        || MemorySanitizer.ContainsCredential(entry.WorkspaceAlias)
        || entry.Tags.Any(MemorySanitizer.ContainsCredential)
        || entry.Metadata.Any(kv => MemorySanitizer.IsCredentialMetadataKey(kv.Key) || MemorySanitizer.ContainsCredential(kv.Value));

    private static bool ContainsDeviceIdentifier(MemoryEntry entry) =>
        MemorySanitizer.ContainsDeviceIdentifier(entry.Title)
        || MemorySanitizer.ContainsDeviceIdentifier(entry.Content)
        || MemorySanitizer.ContainsDeviceIdentifier(entry.WorkspaceAlias)
        || entry.Tags.Any(MemorySanitizer.ContainsDeviceIdentifier)
        || entry.Metadata.Any(kv => MemorySanitizer.IsDeviceIdentifierKey(kv.Key) || MemorySanitizer.ContainsDeviceIdentifier(kv.Value));

    private static int CompareForTieBreak(MemoryEntry a, MemoryEntry b)
    {
        var cmp = a.UpdatedUtc.CompareTo(b.UpdatedUtc);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(a.Content, b.Content);
        if (cmp != 0) return cmp;
        return StringComparer.Ordinal.Compare(a.Title, b.Title);
    }

    private static IReadOnlyList<string> NormalizeTags(IReadOnlyList<string>? tags) =>
        tags is null
            ? []
            : tags.Where(t => !string.IsNullOrWhiteSpace(t))
                  .Select(t => t.Trim())
                  .Distinct(StringComparer.OrdinalIgnoreCase)
                  .OrderBy(t => t, StringComparer.Ordinal)
                  .ToList();

    private static IReadOnlyDictionary<string, string> NormalizeMetadata(IReadOnlyDictionary<string, string>? metadata)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (metadata is null) return dict;
        foreach (var kv in metadata)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            dict[kv.Key.Trim()] = kv.Value ?? string.Empty;
        }
        return dict;
    }

    private static MemoryEntry CloneEntry(MemoryEntry entry) => new(
        entry.Id,
        entry.Tier,
        entry.Title,
        entry.Content,
        entry.Tags.ToList(),
        new Dictionary<string, string>(entry.Metadata, StringComparer.Ordinal),
        entry.WorkspaceAlias,
        entry.Syncable,
        entry.CreatedUtc,
        entry.UpdatedUtc);

    private void LoadFromDisk()
    {
        if (_storageDir is null || !Directory.Exists(_storageDir)) return;

        var policyPath = Path.Combine(_storageDir, PolicyFileName);
        if (File.Exists(policyPath))
        {
            var loadedPolicy = JsonSerializer.Deserialize<MemoryGovernancePolicy>(AtomicIo.ReadTextShared(policyPath), JsonRead.Indented);
            if (loadedPolicy is not null) _policy = loadedPolicy;
        }

        var tombstonesPath = Path.Combine(_storageDir, TombstonesFileName);
        if (File.Exists(tombstonesPath))
        {
            var loaded = JsonSerializer.Deserialize<List<MemoryTombstone>>(AtomicIo.ReadTextShared(tombstonesPath), JsonRead.Indented);
            if (loaded is not null)
            {
                foreach (var t in loaded)
                {
                    if (!string.IsNullOrWhiteSpace(t.EntryId) && t.Tier != MemoryTier.SessionEphemeral)
                        _tombstones[t.EntryId] = t with { Irreversible = true };
                }
            }
        }

        LoadTierFile(WorkspaceEventsFileName, MemoryTier.WorkspaceEvent, _workspaceEntries);
        LoadTierFile(LongTermPreferencesFileName, MemoryTier.LongTermPreference, _longTermEntries);

        var ledgerPath = Path.Combine(_storageDir, RevocationLedgerFileName);
        if (File.Exists(ledgerPath))
        {
            var ledger = JsonSerializer.Deserialize<RevocationLedgerDto>(AtomicIo.ReadTextShared(ledgerPath), JsonRead.Indented);
            if (ledger is not null)
            {
                foreach (var d in ledger.Devices ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(d.DeviceId))
                        _devices[d.DeviceId] = d;
                }
                foreach (var b in ledger.Backups ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(b.BackupId))
                        _backups[b.BackupId] = b;
                }
            }
        }
    }

    private void LoadTierFile(string fileName, MemoryTier expectedTier, Dictionary<string, MemoryEntry> target)
    {
        if (_storageDir is null) return;
        var path = Path.Combine(_storageDir, fileName);
        if (!File.Exists(path)) return;
        var loaded = JsonSerializer.Deserialize<List<MemoryEntry>>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
        if (loaded is null) return;
        foreach (var entry in loaded)
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || entry.Tier != expectedTier || _tombstones.ContainsKey(entry.Id))
                continue;
            target[entry.Id] = CloneEntry(entry);
        }
    }

    private void SavePolicy()
    {
        if (_storageDir is null) return;
        AtomicIo.WriteText(Path.Combine(_storageDir, PolicyFileName), JsonSerializer.Serialize(_policy, JsonRead.Indented));
    }

    private void SaveTier(MemoryTier tier)
    {
        if (_storageDir is null || tier == MemoryTier.SessionEphemeral) return;
        var fileName = tier == MemoryTier.WorkspaceEvent ? WorkspaceEventsFileName : LongTermPreferencesFileName;
        var items = GetBucket(tier).Values.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        AtomicIo.WriteText(Path.Combine(_storageDir, fileName), JsonSerializer.Serialize(items, JsonRead.Indented));
    }

    private void SaveTombstones()
    {
        if (_storageDir is null) return;
        var items = _tombstones.Values.OrderBy(t => t.EntryId, StringComparer.Ordinal).ToList();
        AtomicIo.WriteText(Path.Combine(_storageDir, TombstonesFileName), JsonSerializer.Serialize(items, JsonRead.Indented));
    }

    private void SaveRevocationLedger()
    {
        if (_storageDir is null) return;
        var dto = new RevocationLedgerDto(
            _devices.Values.OrderBy(d => d.DeviceId, StringComparer.Ordinal).ToList(),
            _backups.Values.OrderBy(b => b.BackupId, StringComparer.Ordinal).ToList());
        AtomicIo.WriteText(Path.Combine(_storageDir, RevocationLedgerFileName), JsonSerializer.Serialize(dto, JsonRead.Indented));
    }

    private sealed record RevocationLedgerDto(
        List<SyncedDeviceRecord>? Devices,
        List<BackupRetentionRecord>? Backups);
}
