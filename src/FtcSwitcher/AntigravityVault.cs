using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record AntigravityImportCandidate(
    string RefreshToken,
    string? Email = null,
    string? AccessToken = null,
    long? ExpiryTimestampSeconds = null,
    string? IdToken = null,
    string? ProjectId = null,
    string? OAuthClientKey = null,
    bool? IsGcpTos = null,
    string? GrantedScopes = null,
    string? DisplayName = null,
    string? SubscriptionTier = null,
    string? Notes = null,
    IReadOnlyList<string>? Tags = null,
    string? ValidationUrl = null,
    string? LastQuotaError = null,
    long? AvailableAiCredits = null,
    AntigravityQuotaSnapshot? InitialQuota = null);

internal sealed class AntigravityAccountRecord
{
    public string AccountKey { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string RefreshToken { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string? IdToken { get; set; }
    public long ExpiryTimestampSeconds { get; set; }
    public string? ProjectId { get; set; }
    public string? SubscriptionTier { get; set; }
    public bool IsGcpTos { get; set; }
    public bool IsGcpTosProbed { get; set; }
    public string? OAuthClientKey { get; set; }
    public string? GrantedScopes { get; set; }
    public bool IsPendingOAuth { get; set; }
    public bool IsForbidden { get; set; }
    public string? ForbiddenReason { get; set; }
    public string? ValidationUrl { get; set; }
    public bool AuthLocked { get; set; }
    public string? AuthLockReason { get; set; }
    public DateTime? AuthLockedAtUtc { get; set; }
    public DateTime? MetadataSyncedAtUtc { get; set; }
    public DateTime? IdentityVerifiedAtUtc { get; set; }
    public string? IdentityVerifiedRefreshTokenHash { get; set; }
    public string? Notes { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? LastQuotaError { get; set; }
    public DateTime? LastQuotaErrorAtUtc { get; set; }
    public long? AvailableAiCredits { get; set; }
    public AntigravityQuotaSnapshot? PersistedQuota { get; set; }
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAtUtc { get; set; }

    public bool IsPendingAuthorization => IsPendingOAuth || string.IsNullOrWhiteSpace(RefreshToken);

    public bool NeedsWebValidation =>
        !string.IsNullOrWhiteSpace(ValidationUrl)
        || (IsForbidden && !string.IsNullOrWhiteSpace(ForbiddenReason)
            && (ForbiddenReason.Contains("验证", StringComparison.OrdinalIgnoreCase)
                || ForbiddenReason.Contains("validation", StringComparison.OrdinalIgnoreCase)));

    public bool IsCircuitLocked => IsForbidden || NeedsWebValidation || AuthLocked;

    public string? EffectiveLockReason =>
        AuthLocked ? (string.IsNullOrWhiteSpace(AuthLockReason) ? "授权失效，需要手动重新授权" : AuthLockReason)
        : IsForbidden ? (string.IsNullOrWhiteSpace(ForbiddenReason) ? "账号受限/需验证" : ForbiddenReason)
        : NeedsWebValidation ? "需要网页验证" : null;

    public bool HasFreshMetadata(DateTime? utcNowOverride = null)
    {
        var now = utcNowOverride ?? QuotaRequestGuard.UtcNow;
        return !string.IsNullOrWhiteSpace(AntigravityVault.NormalizeProjectId(ProjectId))
            && !string.IsNullOrWhiteSpace(SubscriptionTier)
            && IsGcpTosProbed
            && MetadataSyncedAtUtc.HasValue
            && (now - MetadataSyncedAtUtc.Value) < QuotaRequestGuard.MetadataCacheTtl;
    }

    public bool IsIdentityVerifiedForCurrentToken() =>
        !string.IsNullOrWhiteSpace(Email)
        && !string.IsNullOrWhiteSpace(RefreshToken)
        && IdentityVerifiedAtUtc.HasValue
        && string.Equals(IdentityVerifiedRefreshTokenHash, ComputeRefreshTokenFingerprint(RefreshToken), StringComparison.Ordinal);

    public void MarkIdentityVerified(DateTime? utcNowOverride = null)
    {
        IdentityVerifiedAtUtc = utcNowOverride ?? QuotaRequestGuard.UtcNow;
        IdentityVerifiedRefreshTokenHash = ComputeRefreshTokenFingerprint(RefreshToken);
    }

    public static string ComputeRefreshTokenFingerprint(string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return string.Empty;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken.Trim())))[..16].ToLowerInvariant();
    }

    public bool IsAccessTokenFresh =>
        !string.IsNullOrWhiteSpace(AccessToken)
        && ExpiryTimestampSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + AntigravityOAuthService.TokenRefreshSkewSeconds;

    public bool HasUsableAccessTokenNow =>
        !string.IsNullOrWhiteSpace(AccessToken)
        && ExpiryTimestampSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30;

    public bool LacksAiCodeScope => AntigravityOAuthService.ScopeLacksAiCode(GrantedScopes);

    public string DisplayLabel
    {
        get
        {
            var who = !string.IsNullOrWhiteSpace(Email)
                ? Email
                : !string.IsNullOrWhiteSpace(DisplayName)
                    ? DisplayName
                    : $"Antigravity ({AccountKey[..Math.Min(8, AccountKey.Length)]})";
            if (!string.IsNullOrWhiteSpace(SubscriptionTier)) who += $" ({SubscriptionTier})";
            if (IsPendingAuthorization) who += " [待授权]";
            else if (AuthLocked) who += " [需重授权]";
            else if (IsForbidden) who += " [受限]";
            return who;
        }
    }
}

internal sealed record SavedAntigravityAccount(
    string AccountKey,
    string DisplayLabel,
    string Email,
    string? SubscriptionTier,
    bool IsForbidden,
    string? ForbiddenReason,
    bool IsSelected,
    AntigravityQuotaSnapshot? CachedQuota);

internal static class AntigravityVault
{
    private static readonly Regex RefreshTokenRegex = new(@"1//[A-Za-z0-9_\-\.]{20,}");
    private static readonly ConcurrentDictionary<string, (long Ticks, long Len, string RawJson)> FileJsonCache = new(StringComparer.OrdinalIgnoreCase);

    public static string? NormalizeProjectId(string? projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return null;
        var trimmed = projectId.Trim();
        return string.Equals(trimmed, "aicode-consumers", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    public static string GetAccountsDir(string? appDataRootOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRootOverride), "vault", "antigravity", "accounts");

    public static string ComputeAccountKey(string? email, string refreshToken)
    {
        var seed = !string.IsNullOrWhiteSpace(email) ? email.Trim().ToLowerInvariant() : refreshToken.Trim();
        var hashShort = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..12].ToLowerInvariant();
        return $"{SanitizeFileSlug(!string.IsNullOrWhiteSpace(email) ? email : "ag")}-{hashShort}";
    }

    public static AntigravityAccountRecord SaveAccount(AntigravityAccountRecord record, string? appDataRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(record.AccountKey)) record.AccountKey = ComputeAccountKey(record.Email, record.RefreshToken);
        record.ProjectId = NormalizeProjectId(record.ProjectId);
        if (!string.IsNullOrWhiteSpace(record.RefreshToken)) record.IsPendingOAuth = false;

        var path = Path.Combine(GetAccountsDir(appDataRootOverride), record.AccountKey + ".json");
        var json = JsonSerializer.Serialize(record, JsonRead.Indented);
        AtomicIo.WriteText(path, json);
        if (AtomicIo.TryGetStamp(path, out var ticks, out var len)) FileJsonCache[path] = (ticks, len, json);
        return record;
    }

    /// <summary>
    /// Cockpit-style Pending OAuth placeholder card (`pending_oauth = true`).
    /// Never downgrades an already authorized account with the same email.
    /// </summary>
    public static AntigravityAccountRecord SavePendingOAuthCard(string email, string? notes = null, string? appDataRootOverride = null)
    {
        var cleanEmail = (email ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail) || !cleanEmail.Contains('@', StringComparison.Ordinal))
            throw new ArgumentException("请输入有效的 Google 账号邮箱。", nameof(email));

        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        var existing = FindByEmail(cleanEmail, appDataRootOverride, includePendingOAuth: true);
        if (existing is not null)
        {
            if (cleanNotes is not null) { existing.Notes = cleanNotes; SaveAccount(existing, appDataRootOverride); }
            return existing;
        }

        var rec = new AntigravityAccountRecord
        {
            AccountKey = ComputeAccountKey(cleanEmail, cleanEmail),
            Email = cleanEmail,
            RefreshToken = string.Empty,
            AccessToken = string.Empty,
            IsPendingOAuth = true,
            Notes = cleanNotes,
            AddedAtUtc = DateTime.UtcNow
        };
        return SaveAccount(rec, appDataRootOverride);
    }

    public static AntigravityAccountRecord? LoadAccount(string accountKey, string? appDataRootOverride = null) =>
        string.IsNullOrWhiteSpace(accountKey) ? null : TryLoadFromPath(Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json"));

    public static List<AntigravityAccountRecord> LoadAllRecords(string? appDataRootOverride = null, bool includePendingOAuth = false)
    {
        var dir = GetAccountsDir(appDataRootOverride);
        if (!Directory.Exists(dir)) return [];

        var list = new List<AntigravityAccountRecord>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var rec = TryLoadFromPath(file);
            if (rec is null) continue;
            var isPending = rec.IsPendingAuthorization;
            if (isPending && (!includePendingOAuth || string.IsNullOrWhiteSpace(rec.Email))) continue;
            if (string.IsNullOrWhiteSpace(rec.AccountKey)) rec.AccountKey = Path.GetFileNameWithoutExtension(file);
            list.Add(rec);
        }

        return list;
    }

    public static IReadOnlyList<SavedAntigravityAccount> ListSavedAccounts(string? selectedAccountKey = null, string? appDataRootOverride = null)
    {
        var records = LoadAllRecords(appDataRootOverride, includePendingOAuth: false);
        if (records.Count == 0) return [];

        var list = records.Select(rec =>
        {
            var isSelected = !string.IsNullOrWhiteSpace(selectedAccountKey)
                && rec.AccountKey.Equals(selectedAccountKey, StringComparison.OrdinalIgnoreCase);
            var quota = AntigravityQuotaService.GetCachedQuota(rec.AccountKey);
            if (quota is null && rec.PersistedQuota is not null)
                quota = AntigravityQuotaService.UpdateCachedQuota(rec.AccountKey, rec.PersistedQuota);

            return new SavedAntigravityAccount(
                rec.AccountKey, rec.DisplayLabel, rec.Email,
                quota?.SubscriptionTier ?? rec.SubscriptionTier,
                rec.IsForbidden || quota?.IsForbidden == true,
                quota?.ForbiddenReason ?? rec.ForbiddenReason,
                isSelected, quota);
        }).ToList();

        if (!list.Any(a => a.IsSelected)) list[0] = list[0] with { IsSelected = true };
        return list.OrderByDescending(a => a.IsSelected).ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static AntigravityAccountRecord? FindByRefreshToken(string refreshToken, string? appDataRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return null;
        var target = refreshToken.Trim();
        return LoadAllRecords(appDataRootOverride).FirstOrDefault(r => string.Equals(r.RefreshToken?.Trim(), target, StringComparison.Ordinal));
    }

    public static AntigravityAccountRecord? FindByEmail(string email, string? appDataRootOverride = null, bool includePendingOAuth = true)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var target = email.Trim();
        return LoadAllRecords(appDataRootOverride, includePendingOAuth)
            .FirstOrDefault(r => string.Equals(r.Email?.Trim(), target, StringComparison.OrdinalIgnoreCase));
    }

    public static bool UpdateAccountMetadata(string accountKey, string? notes, IEnumerable<string>? tags, string? appDataRootOverride = null)
    {
        var rec = LoadAccount(accountKey, appDataRootOverride);
        if (rec is null) return false;
        rec.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        rec.Tags = tags is null ? [] : tags.Select(t => t?.Trim() ?? string.Empty).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        SaveAccount(rec, appDataRootOverride);
        return true;
    }

    public static string SerializeAccountsForExport(IEnumerable<AntigravityAccountRecord> accounts) =>
        JsonSerializer.Serialize(accounts.Select(a => new
        {
            email = a.Email, name = a.DisplayName, refresh_token = a.RefreshToken, access_token = a.AccessToken,
            expiry_timestamp = a.ExpiryTimestampSeconds, project_id = a.ProjectId, subscription_tier = a.SubscriptionTier,
            is_gcp_tos = a.IsGcpTos, oauth_client_key = a.OAuthClientKey, notes = a.Notes, tags = a.Tags
        }).ToList(), JsonRead.Indented);

    public static bool RemoveAccount(string accountKey, SwitcherSettings settings, string? appDataRootOverride = null)
    {
        try
        {
            var path = Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json");
            if (File.Exists(path)) File.Delete(path);
            FileJsonCache.TryRemove(path, out _);
            if (string.Equals(settings.SelectedAntigravityAccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
            {
                settings.SelectedAntigravityAccountKey = LoadAllRecords(appDataRootOverride).FirstOrDefault()?.AccountKey;
                settings.TrySave(appDataRootOverride);
            }
            return true;
        }
        catch { return false; }
    }

    public static List<AntigravityImportCandidate> ParseBatchTokenImportInput(string rawInput)
    {
        var results = new List<AntigravityImportCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed)) return results;

        if (trimmed.Contains("----", StringComparison.Ordinal) && !trimmed.StartsWith('{') && !trimmed.StartsWith('['))
        {
            foreach (var rawLine in trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Trim().Split("----", StringSplitOptions.None).Select(p => p.Trim()).ToArray();
                if (parts.Length is >= 4 and <= 5 && parts[^1].StartsWith("1//", StringComparison.Ordinal) && seen.Add(parts[^1]))
                    results.Add(new AntigravityImportCandidate(parts[^1], Email: parts[0].Contains('@') && parts[0].Contains('.') ? parts[0] : null));
            }
        }

        if (results.Count == 0 && ((trimmed.StartsWith('[') && trimmed.EndsWith(']')) || (trimmed.StartsWith('{') && trimmed.EndsWith('}'))))
        {
            try { using var doc = JsonDocument.Parse(trimmed); ExtractCandidates(doc.RootElement, results, seen); } catch { }
        }

        if (results.Count == 0)
        {
            foreach (Match m in RefreshTokenRegex.Matches(trimmed))
            {
                var tok = m.Value.Trim().TrimEnd('.', ',', ';', '"', '\'', ')', ']', '}');
                if (tok.StartsWith("1//", StringComparison.Ordinal) && seen.Add(tok))
                    results.Add(new AntigravityImportCandidate(tok));
            }
        }

        return results;
    }

    private static void ExtractCandidates(JsonElement el, List<AntigravityImportCandidate> results, HashSet<string> seen)
    {
        if (el.ValueKind == JsonValueKind.Array) { foreach (var item in el.EnumerateArray()) ExtractCandidates(item, results, seen); return; }
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(s) && s.StartsWith("1//", StringComparison.Ordinal) && seen.Add(s)) results.Add(new AntigravityImportCandidate(s));
            return;
        }
        if (el.ValueKind != JsonValueKind.Object) return;
        if (el.TryGetProperty("accounts", out var arr) && arr.ValueKind == JsonValueKind.Array) { ExtractCandidates(arr, results, seen); return; }

        var tokObj = el.TryGetProperty("token", out var nt) && nt.ValueKind == JsonValueKind.Object ? nt : el;
        var rt = JsonRead.Str(tokObj, "refresh_token", "refreshToken") ?? JsonRead.Str(el, "refresh_token", "refreshToken");
        if (string.IsNullOrWhiteSpace(rt) || !rt.Trim().StartsWith("1//", StringComparison.Ordinal) || !seen.Add(rt.Trim())) return;

        var expiry = JsonRead.Long(tokObj, "expiry_timestamp", "expires_at") ?? JsonRead.Long(el, "expiry_timestamp", "expires_at");
        if (expiry is > 10_000_000_000L) expiry /= 1000L;

        results.Add(new AntigravityImportCandidate(
            RefreshToken: rt.Trim(),
            Email: (JsonRead.Str(el, "email", "id_token_email") ?? JsonRead.Str(tokObj, "email"))?.Trim(),
            AccessToken: (JsonRead.Str(tokObj, "access_token", "accessToken") ?? JsonRead.Str(el, "access_token"))?.Trim(),
            ExpiryTimestampSeconds: expiry,
            IdToken: (JsonRead.Str(el, "id_token") ?? JsonRead.Str(tokObj, "id_token"))?.Trim(),
            ProjectId: NormalizeProjectId(JsonRead.Str(tokObj, "project_id", "projectId") ?? JsonRead.Str(el, "project_id", "projectId")),
            OAuthClientKey: (JsonRead.Str(tokObj, "oauth_client_key") ?? JsonRead.Str(el, "oauth_client_key"))?.Trim(),
            IsGcpTos: JsonRead.Bool(tokObj, "is_gcp_tos") ?? JsonRead.Bool(el, "is_gcp_tos"),
            GrantedScopes: (JsonRead.Str(tokObj, "granted_scopes", "scope") ?? JsonRead.Str(el, "granted_scopes", "scope"))?.Trim()));
    }

    private static AntigravityAccountRecord? TryLoadFromPath(string path)
    {
        try
        {
            if (!AtomicIo.TryGetStamp(path, out var ticks, out var len)) { FileJsonCache.TryRemove(path, out _); return null; }
            string json;
            if (FileJsonCache.TryGetValue(path, out var cached) && cached.Ticks == ticks && cached.Len == len) json = cached.RawJson;
            else { json = AtomicIo.ReadTextShared(path); FileJsonCache[path] = (ticks, len, json); }
            return JsonSerializer.Deserialize<AntigravityAccountRecord>(json, JsonRead.Indented);
        }
        catch { return null; }
    }

    private static string SanitizeFileSlug(string input)
    {
        var sb = new StringBuilder(24);
        foreach (var ch in input)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-') { sb.Append(char.ToLowerInvariant(ch)); if (sb.Length >= 24) break; }
            else if (ch == '@') sb.Append("_at_");
        }
        return sb.Length > 0 ? sb.ToString() : "antigravity";
    }
}
