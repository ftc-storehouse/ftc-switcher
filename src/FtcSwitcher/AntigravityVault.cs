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
    string? SubscriptionTier = null);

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
    public bool IsForbidden { get; set; }
    public string? ForbiddenReason { get; set; }
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAtUtc { get; set; }

    // Match Cockpit's 900-second (15-min) proactive refresh skew.
    public bool IsAccessTokenFresh =>
        !string.IsNullOrWhiteSpace(AccessToken)
        && ExpiryTimestampSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + AntigravityOAuthService.TokenRefreshSkewSeconds;

    public bool HasUsableAccessTokenNow =>
        !string.IsNullOrWhiteSpace(AccessToken)
        && ExpiryTimestampSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30;

    public bool LacksAiCodeScope =>
        AntigravityOAuthService.ScopeLacksAiCode(GrantedScopes);

    public string DisplayLabel
    {
        get
        {
            var who = !string.IsNullOrWhiteSpace(Email)
                ? Email
                : !string.IsNullOrWhiteSpace(DisplayName)
                    ? DisplayName
                    : $"Antigravity ({AccountKey[..Math.Min(8, AccountKey.Length)]})";
            if (!string.IsNullOrWhiteSpace(SubscriptionTier))
            {
                who += $" ({SubscriptionTier})";
            }

            if (IsForbidden)
            {
                who += " [受限]";
            }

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
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex RefreshTokenRegex = new(
        @"1//[A-Za-z0-9_\-\.]{20,}",
        RegexOptions.Compiled);

    public static string? NormalizeProjectId(string? projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return null;
        }

        var trimmed = projectId.Trim();
        return string.Equals(trimmed, "aicode-consumers", StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }

    public static string GetAccountsDir(string? appDataRootOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRootOverride), "vault", "antigravity", "accounts");

    public static string ComputeAccountKey(string? email, string refreshToken)
    {
        var seed = !string.IsNullOrWhiteSpace(email)
            ? email.Trim().ToLowerInvariant()
            : refreshToken.Trim();
        var hashShort = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..12].ToLowerInvariant();
        var slug = SanitizeFileSlug(!string.IsNullOrWhiteSpace(email) ? email : "ag");
        return $"{slug}-{hashShort}";
    }

    public static AntigravityAccountRecord SaveAccount(
        AntigravityAccountRecord record,
        string? appDataRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(record.AccountKey))
        {
            record.AccountKey = ComputeAccountKey(record.Email, record.RefreshToken);
        }

        record.ProjectId = NormalizeProjectId(record.ProjectId);

        var dir = GetAccountsDir(appDataRootOverride);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, record.AccountKey + ".json");
        var temp = path + ".tmp." + Guid.NewGuid().ToString("N");
        var json = JsonSerializer.Serialize(record, JsonOptions);
        File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
        return record;
    }

    public static AntigravityAccountRecord? LoadAccount(
        string accountKey,
        string? appDataRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(accountKey))
        {
            return null;
        }

        var path = Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json");
        return TryLoadFromPath(path);
    }

    public static List<AntigravityAccountRecord> LoadAllRecords(string? appDataRootOverride = null)
    {
        var dir = GetAccountsDir(appDataRootOverride);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var list = new List<AntigravityAccountRecord>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var rec = TryLoadFromPath(file);
            if (rec is not null && !string.IsNullOrWhiteSpace(rec.RefreshToken))
            {
                if (string.IsNullOrWhiteSpace(rec.AccountKey))
                {
                    rec.AccountKey = Path.GetFileNameWithoutExtension(file);
                }

                list.Add(rec);
            }
        }

        return list;
    }

    public static IReadOnlyList<SavedAntigravityAccount> ListSavedAccounts(
        string? selectedAccountKey = null,
        string? appDataRootOverride = null)
    {
        var records = LoadAllRecords(appDataRootOverride);
        if (records.Count == 0)
        {
            return [];
        }

        var list = records.Select(rec =>
        {
            var isSelected = !string.IsNullOrWhiteSpace(selectedAccountKey)
                && rec.AccountKey.Equals(selectedAccountKey, StringComparison.OrdinalIgnoreCase);
            var quota = AntigravityQuotaService.GetCachedQuota(rec.AccountKey);
            return new SavedAntigravityAccount(
                rec.AccountKey,
                rec.DisplayLabel,
                rec.Email,
                quota?.SubscriptionTier ?? rec.SubscriptionTier,
                rec.IsForbidden || quota?.IsForbidden == true,
                quota?.ForbiddenReason ?? rec.ForbiddenReason,
                isSelected,
                quota);
        }).ToList();

        if (!list.Any(a => a.IsSelected))
        {
            list[0] = list[0] with { IsSelected = true };
        }

        return list
            .OrderByDescending(a => a.IsSelected)
            .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static AntigravityAccountRecord? FindByRefreshToken(
        string refreshToken,
        string? appDataRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return null;
        }

        var target = refreshToken.Trim();
        return LoadAllRecords(appDataRootOverride)
            .FirstOrDefault(r => string.Equals(r.RefreshToken?.Trim(), target, StringComparison.Ordinal));
    }

    public static AntigravityAccountRecord? FindByEmail(
        string email,
        string? appDataRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var target = email.Trim();
        return LoadAllRecords(appDataRootOverride)
            .FirstOrDefault(r => string.Equals(r.Email?.Trim(), target, StringComparison.OrdinalIgnoreCase));
    }

    public static bool RemoveAccount(
        string accountKey,
        SwitcherSettings settings,
        string? appDataRootOverride = null)
    {
        try
        {
            var path = Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json");
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            if (string.Equals(settings.SelectedAntigravityAccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
            {
                var remaining = LoadAllRecords(appDataRootOverride);
                settings.SelectedAntigravityAccountKey = remaining.FirstOrDefault()?.AccountKey;
                settings.TrySave(appDataRootOverride);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Parses batch Token / JSON input matching the "添加账号 -> Token / JSON" dialog:
    /// 1) JSON array: `[{"email":"xxx","refresh_token":"1//..."}]`
    /// 2) Single JSON object: `{"email":"xxx","refresh_token":"1//..."}` or `{"token":{"refresh_token":"1//..."}}`
    /// 3) Wrapped export object: `{"accounts":[...]}`
    /// 4) Raw refresh_token(s) separated by newlines, spaces, commas, or embedded inside arbitrary text (`1//...`).
    /// Deduplicates by refresh_token while preserving insertion order.
    /// </summary>
    public static List<AntigravityImportCandidate> ParseBatchTokenImportInput(string rawInput)
    {
        var results = new List<AntigravityImportCandidate>();
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return results;
        }

        // 1. Try Cockpit delimited account lines: email----password----2fa----1//token or email----password----aux----2fa----1//token
        if (trimmed.Contains("----", StringComparison.Ordinal)
            && !trimmed.StartsWith('{')
            && !trimmed.StartsWith('['))
        {
            foreach (var rawLine in trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (!line.Contains("----", StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = line.Split("----", StringSplitOptions.None).Select(p => p.Trim()).ToArray();
                if (parts.Length is < 4 or > 5)
                {
                    continue;
                }

                var emailPart = parts[0];
                var tokenPart = parts[^1];
                if (!tokenPart.StartsWith("1//", StringComparison.Ordinal) || !seenTokens.Add(tokenPart))
                {
                    continue;
                }

                var validEmail = emailPart.Contains('@', StringComparison.Ordinal) && emailPart.Contains('.', StringComparison.Ordinal)
                    ? emailPart
                    : null;
                results.Add(new AntigravityImportCandidate(tokenPart, Email: validEmail));
            }
        }

        // 2. Try structured JSON parsing (array, single object, or wrapper object with `accounts`).
        if (results.Count == 0
            && ((trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                || (trimmed.StartsWith('{') && trimmed.EndsWith('}'))))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                ExtractCandidatesFromJsonElement(doc.RootElement, results, seenTokens);
            }
            catch
            {
                // Fall through to regex extraction for malformed/partial JSON or mixed pastes.
            }
        }

        // 3. Fallback / supplement: regex extraction of any `1//...` Google OAuth refresh tokens.
        if (results.Count == 0)
        {
            foreach (Match match in RefreshTokenRegex.Matches(trimmed))
            {
                var token = match.Value.Trim().TrimEnd('.', ',', ';', '"', '\'', ')', ']', '}');
                if (token.StartsWith("1//", StringComparison.Ordinal) && seenTokens.Add(token))
                {
                    results.Add(new AntigravityImportCandidate(token));
                }
            }
        }

        return results;
    }

    private static void ExtractCandidatesFromJsonElement(
        JsonElement element,
        List<AntigravityImportCandidate> results,
        HashSet<string> seenTokens)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                ExtractCandidatesFromJsonElement(item, results, seenTokens);
            }

            return;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var str = element.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(str) && str.StartsWith("1//", StringComparison.Ordinal) && seenTokens.Add(str))
            {
                results.Add(new AntigravityImportCandidate(str));
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (element.TryGetProperty("accounts", out var accountsArr) && accountsArr.ValueKind == JsonValueKind.Array)
        {
            ExtractCandidatesFromJsonElement(accountsArr, results, seenTokens);
            return;
        }

        var tokenObj = element.TryGetProperty("token", out var nestedToken) && nestedToken.ValueKind == JsonValueKind.Object
            ? nestedToken
            : element;

        var refreshToken = ReadString(tokenObj, "refresh_token")
            ?? ReadString(tokenObj, "refreshToken")
            ?? ReadString(element, "refresh_token")
            ?? ReadString(element, "refreshToken");

        if (string.IsNullOrWhiteSpace(refreshToken) || !refreshToken.Trim().StartsWith("1//", StringComparison.Ordinal))
        {
            return;
        }

        refreshToken = refreshToken.Trim();
        if (!seenTokens.Add(refreshToken))
        {
            return;
        }

        var email = ReadString(element, "email")
            ?? ReadString(element, "id_token_email")
            ?? ReadString(tokenObj, "email");
        var accessToken = ReadString(tokenObj, "access_token")
            ?? ReadString(tokenObj, "accessToken")
            ?? ReadString(element, "access_token");
        var idToken = ReadString(element, "id_token")
            ?? ReadString(tokenObj, "id_token");
        var projectId = NormalizeProjectId(
            ReadString(tokenObj, "project_id")
            ?? ReadString(tokenObj, "projectId")
            ?? ReadString(element, "project_id")
            ?? ReadString(element, "projectId"));
        var clientKey = ReadString(tokenObj, "oauth_client_key")
            ?? ReadString(element, "oauth_client_key");
        var grantedScopes = ReadString(tokenObj, "granted_scopes")
            ?? ReadString(tokenObj, "scope")
            ?? ReadString(element, "granted_scopes")
            ?? ReadString(element, "scope");
        bool? isGcpTos = ReadBool(tokenObj, "is_gcp_tos") ?? ReadBool(element, "is_gcp_tos");
        long? expiry = ReadInt64(tokenObj, "expiry_timestamp")
            ?? ReadInt64(tokenObj, "expires_at")
            ?? ReadInt64(element, "expiry_timestamp")
            ?? ReadInt64(element, "expires_at");
        if (expiry is > 10_000_000_000L)
        {
            expiry /= 1000L;
        }

        results.Add(new AntigravityImportCandidate(
            RefreshToken: refreshToken,
            Email: string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            AccessToken: string.IsNullOrWhiteSpace(accessToken) ? null : accessToken.Trim(),
            ExpiryTimestampSeconds: expiry,
            IdToken: string.IsNullOrWhiteSpace(idToken) ? null : idToken.Trim(),
            ProjectId: projectId,
            OAuthClientKey: string.IsNullOrWhiteSpace(clientKey) ? null : clientKey.Trim(),
            IsGcpTos: isGcpTos,
            GrantedScopes: string.IsNullOrWhiteSpace(grantedScopes) ? null : grantedScopes.Trim()));
    }

    private static AntigravityAccountRecord? TryLoadFromPath(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<AntigravityAccountRecord>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? ReadBool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : null;

    private static long? ReadInt64(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
            ? n
            : null;

    private static string SanitizeFileSlug(string input)
    {
        var sb = new StringBuilder(24);
        foreach (var ch in input)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-')
            {
                sb.Append(char.ToLowerInvariant(ch));
                if (sb.Length >= 24) break;
            }
            else if (ch == '@')
            {
                sb.Append("_at_");
            }
        }

        return sb.Length > 0 ? sb.ToString() : "antigravity";
    }
}
