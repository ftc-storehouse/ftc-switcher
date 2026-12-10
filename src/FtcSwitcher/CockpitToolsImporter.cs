using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record CockpitToolsDiscoverySummary(
    string? DataDir,
    int AntigravityFileCount,
    int CodexFileCount)
{
    public bool Found => !string.IsNullOrWhiteSpace(DataDir);
}

internal sealed record CockpitToolsCodexImportResult(
    int TotalCandidates,
    int ImportedCount,
    int SkippedCount,
    string? LastError,
    IReadOnlyList<string> ImportedLabels);

internal sealed record CockpitToolsCombinedImportResult(
    string? DataDir,
    AntigravityBatchImportResult Antigravity,
    CockpitToolsCodexImportResult Codex)
{
    public int TotalImported => Antigravity.ImportedCount + Codex.ImportedCount;
}

/// <summary>
/// Read-only importer for Cockpit Tools (`jlcodes99/cockpit-tools`) local account vaults.
/// Supports:
/// - Default directories: `%USERPROFILE%\.cockpit_tools` and legacy `%USERPROFILE%\.antigravity_cockpit`
/// - Modern AES-256-GCM envelope (`secure-account-storage.key`), legacy `token_encrypted` (`account-token.key`),
///   and plaintext JSON exports
/// - Both Antigravity accounts (`accounts/*.json`) and Codex OAuth accounts (`codex_accounts/*.json`).
/// Never mutates or locks Cockpit Tools files.
/// </summary>
internal static class CockpitToolsImporter
{
    private const string StorageKeyFileName = "secure-account-storage.key";
    private const string LegacyTokenKeyFileName = "account-token.key";
    private const int GcmNonceBytes = 12;
    private const int GcmTagBytes = 16;

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static IReadOnlyList<string> ResolveCandidateDataDirs(string? customDirOverride = null)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDir(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path.Trim()).TrimEnd('\\', '/');
                if (Directory.Exists(full) && seen.Add(full))
                {
                    dirs.Add(full);
                }
            }
            catch
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(customDirOverride))
        {
            var normalized = Path.GetFullPath(customDirOverride.Trim()).TrimEnd('\\', '/');
            TryAddDir(normalized);
            // If caller pointed directly at `accounts` or `codex_accounts`, also recognize its parent data root.
            var leaf = Path.GetFileName(normalized);
            if (leaf.Equals("accounts", StringComparison.OrdinalIgnoreCase)
                || leaf.Equals("codex_accounts", StringComparison.OrdinalIgnoreCase))
            {
                TryAddDir(Path.GetDirectoryName(normalized));
            }

            return dirs;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        TryAddDir(Path.Combine(userProfile, ".cockpit_tools"));
        TryAddDir(Path.Combine(userProfile, ".antigravity_cockpit"));
        return dirs;
    }

    public static CockpitToolsDiscoverySummary InspectLocalInstallation(string? customDirOverride = null)
    {
        foreach (var root in ResolveCandidateDataDirs(customDirOverride))
        {
            var agDir = ResolveAccountsSubDir(root, "accounts");
            var cxDir = ResolveAccountsSubDir(root, "codex_accounts");
            var agCount = CountJsonAccountFiles(agDir);
            var cxCount = CountJsonAccountFiles(cxDir);
            if (agCount > 0 || cxCount > 0 || File.Exists(Path.Combine(root, StorageKeyFileName)))
            {
                return new CockpitToolsDiscoverySummary(root, agCount, cxCount);
            }
        }

        return new CockpitToolsDiscoverySummary(null, 0, 0);
    }

    public static List<AntigravityImportCandidate> ScanAntigravityAccounts(
        string? customDirOverride,
        out string? resolvedDataDir,
        out int skippedCount,
        out string? lastError)
    {
        resolvedDataDir = null;
        skippedCount = 0;
        lastError = null;

        var results = new List<AntigravityImportCandidate>();
        var seenRefreshTokens = new HashSet<string>(StringComparer.Ordinal);
        var dirs = ResolveCandidateDataDirs(customDirOverride);
        if (dirs.Count == 0)
        {
            lastError = "未在本机发现 Cockpit Tools 数据目录（~/.cockpit_tools 或 ~/.antigravity_cockpit）。";
            return results;
        }

        foreach (var root in dirs)
        {
            var accountsDir = ResolveAccountsSubDir(root, "accounts");
            if (accountsDir is null || !Directory.Exists(accountsDir))
            {
                continue;
            }

            resolvedDataDir ??= root;
            var keyRoot = FindKeyRoot(root, accountsDir);

            foreach (var file in EnumerateAccountJsonFiles(accountsDir))
            {
                if (!TryDecodeAccountJsonFile(keyRoot, file, out var plaintextJson, out var decodeErr))
                {
                    skippedCount++;
                    lastError = decodeErr;
                    continue;
                }

                if (TryExtractAntigravityCandidatesFromPlaintext(plaintextJson, out var extracted, out var skippedHere))
                {
                    foreach (var cand in extracted)
                    {
                        if (!string.IsNullOrWhiteSpace(cand.RefreshToken)
                            && seenRefreshTokens.Add(cand.RefreshToken.Trim()))
                        {
                            results.Add(cand);
                        }
                    }

                    skippedCount += skippedHere;
                }
                else
                {
                    skippedCount++;
                }
            }
        }

        if (results.Count == 0 && string.IsNullOrWhiteSpace(lastError))
        {
            lastError = resolvedDataDir is null
                ? "未在 Cockpit Tools 目录中找到 accounts 文件夹。"
                : "Cockpit Tools 中未找到包含有效 OAuth 刷新令牌的反重力账号。";
        }

        return results;
    }

    public static bool TryExtractAntigravityFromSingleFile(
        string filePath,
        out List<AntigravityImportCandidate> candidates,
        out string? error)
    {
        candidates = [];
        error = null;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        var parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        var keyRoot = FindKeyRoot(parent, parent);
        if (!TryDecodeAccountJsonFile(keyRoot, filePath, out var plaintextJson, out error))
        {
            return false;
        }

        return TryExtractAntigravityCandidatesFromPlaintext(plaintextJson, out candidates, out _)
            && candidates.Count > 0;
    }

    public static CockpitToolsCodexImportResult ImportCodexAccounts(
        string codexHome,
        SwitcherSettings settings,
        string? customDirOverride = null,
        string? appDataOverride = null)
    {
        var dirs = ResolveCandidateDataDirs(customDirOverride);
        if (dirs.Count == 0)
        {
            return new CockpitToolsCodexImportResult(
                0, 0, 0,
                "未在本机发现 Cockpit Tools 数据目录（~/.cockpit_tools）。",
                []);
        }

        var importedLabels = new List<string>();
        var totalCandidates = 0;
        var skipped = 0;
        string? lastError = null;
        var seenEmailsOrTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in dirs)
        {
            var codexDir = ResolveAccountsSubDir(root, "codex_accounts");
            if (codexDir is null || !Directory.Exists(codexDir))
            {
                continue;
            }

            var keyRoot = FindKeyRoot(root, codexDir);
            foreach (var file in EnumerateAccountJsonFiles(codexDir))
            {
                if (!TryDecodeAccountJsonFile(keyRoot, file, out var plaintextJson, out var decodeErr))
                {
                    skipped++;
                    lastError = decodeErr;
                    continue;
                }

                if (!TryConvertCodexPlaintextToAuthJson(plaintextJson, out var authJson, out var dedupeKey, out var label))
                {
                    skipped++;
                    continue;
                }

                if (!seenEmailsOrTokens.Add(dedupeKey))
                {
                    continue;
                }

                totalCandidates++;
                var shouldSelect = string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey);
                if (CodexAuthVault.TryImportAuthJsonContent(
                    authJson,
                    codexHome,
                    appDataOverride,
                    settings,
                    selectIfNoneSelected: shouldSelect,
                    out var msg))
                {
                    importedLabels.Add(string.IsNullOrWhiteSpace(label) ? msg : label);
                }
                else
                {
                    skipped++;
                    lastError = msg;
                }
            }
        }

        if (totalCandidates == 0 && string.IsNullOrWhiteSpace(lastError))
        {
            lastError = "Cockpit Tools 中未找到可导入的 Codex OAuth 登录账号。";
        }

        return new CockpitToolsCodexImportResult(
            totalCandidates,
            importedLabels.Count,
            skipped,
            lastError,
            importedLabels);
    }

    public static async Task<AntigravityBatchImportResult> ImportAntigravityAccountsAsync(
        SwitcherSettings settings,
        string? customDirOverride = null,
        string? appDataOverride = null,
        bool fetchLiveTokenAndQuota = true,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var candidates = ScanAntigravityAccounts(customDirOverride, out _, out _, out var scanError);
        if (candidates.Count == 0)
        {
            return new AntigravityBatchImportResult(0, 0, 0, scanError ?? "Cockpit Tools 中未发现可导入的反重力账号。", []);
        }

        return await AntigravitySwitchCoordinator.ImportCandidatesAsync(
            candidates,
            AntigravityOAuthService.StandardClientKey,
            settings,
            appDataOverride,
            fetchLiveTokenAndQuota,
            onProgress,
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<CockpitToolsCombinedImportResult> ImportAllAsync(
        SwitcherSettings settings,
        string? codexHomeOverride = null,
        string? customDirOverride = null,
        string? appDataOverride = null,
        bool fetchLiveTokenAndQuota = true,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var discovery = InspectLocalInstallation(customDirOverride);
        var agRes = await ImportAntigravityAccountsAsync(
            settings,
            customDirOverride,
            appDataOverride,
            fetchLiveTokenAndQuota,
            onProgress,
            cancellationToken).ConfigureAwait(false);

        var codexHome = CodexConfigService.ResolveCodexHome(codexHomeOverride);
        var cxRes = ImportCodexAccounts(codexHome, settings, customDirOverride, appDataOverride);

        return new CockpitToolsCombinedImportResult(discovery.DataDir, agRes, cxRes);
    }

    /// <summary>
    /// Helper exposed for unit tests and encryption compatibility checks: encrypts a JSON string using
    /// Cockpit Tools' exact AES-256-GCM envelope format (`version=1, algorithm=AES-256-GCM`).
    /// </summary>
    internal static string EncryptAsCockpitEnvelope(string kind, string plaintextJson, byte[] key32)
    {
        if (key32.Length != 32)
        {
            throw new ArgumentException("AES-256 key must be 32 bytes.", nameof(key32));
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintextJson);
        var nonce = RandomNumberGenerator.GetBytes(GcmNonceBytes);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[GcmTagBytes];

        using (var aesGcm = new AesGcm(key32, GcmTagBytes))
        {
            aesGcm.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var combined = new byte[cipher.Length + tag.Length];
        Buffer.BlockCopy(cipher, 0, combined, 0, cipher.Length);
        Buffer.BlockCopy(tag, 0, combined, cipher.Length, tag.Length);

        return JsonSerializer.Serialize(new
        {
            version = 1,
            kind,
            algorithm = "AES-256-GCM",
            key_id = "local-secure-account-storage-v1",
            nonce = Convert.ToBase64String(nonce),
            ciphertext = Convert.ToBase64String(combined),
            encrypted_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        }, CompactJsonOptions);
    }

    internal static bool TryDecodeAccountJsonFile(
        string? keyRoot,
        string filePath,
        out string plaintextJson,
        out string? error)
    {
        plaintextJson = string.Empty;
        error = null;

        if (TryDecodeRawFile(keyRoot, filePath, out plaintextJson, out error))
        {
            return true;
        }

        // Read-only recovery fallback matching Cockpit's `secure_account_storage.rs` `.bak` behavior.
        var bakPath = filePath + ".bak";
        if (File.Exists(bakPath) && TryDecodeRawFile(keyRoot, bakPath, out plaintextJson, out _))
        {
            error = null;
            return true;
        }

        return false;
    }

    private static bool TryDecodeRawFile(
        string? keyRoot,
        string filePath,
        out string plaintextJson,
        out string? error)
    {
        plaintextJson = string.Empty;
        error = null;

        try
        {
            string raw;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                raw = sr.ReadToEnd();
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "账号文件为空。";
                return false;
            }

            raw = raw.TrimStart('\uFEFF').Trim();
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            // Case 1: Modern Cockpit Tools AES-256-GCM full-file envelope
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ciphertext", out var ctEl))
            {
                var version = root.TryGetProperty("version", out var vEl) && vEl.TryGetInt32(out var v) ? v : 0;
                var alg = ReadStr(root, "algorithm") ?? string.Empty;
                var nonceB64 = ReadStr(root, "nonce") ?? string.Empty;
                var ctB64 = ctEl.ValueKind == JsonValueKind.String ? ctEl.GetString() ?? string.Empty : string.Empty;

                if (version != 1 || !alg.Equals("AES-256-GCM", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"不支持的 Cockpit 加密格式（version={version}, algorithm={alg}）。";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(keyRoot)
                    || !TryReadAes256Key(Path.Combine(keyRoot, StorageKeyFileName), out var keyBytes, out error))
                {
                    error ??= "找不到 Cockpit Tools 加密密钥文件 secure-account-storage.key。";
                    return false;
                }

                return TryDecryptAes256GcmToString(keyBytes, nonceB64, ctB64, out plaintextJson, out error);
            }

            // Case 2: Legacy Cockpit Tools `token_encrypted` field inside plaintext account JSON
            if (root.ValueKind == JsonValueKind.Object
                && !root.TryGetProperty("token", out _)
                && root.TryGetProperty("token_encrypted", out var legacyEl)
                && legacyEl.ValueKind == JsonValueKind.Object)
            {
                var legacyVersion = legacyEl.TryGetProperty("version", out var lvEl) && lvEl.TryGetInt32(out var lv) ? lv : 0;
                var nonceB64 = ReadStr(legacyEl, "nonce") ?? string.Empty;
                var ctB64 = ReadStr(legacyEl, "ciphertext") ?? string.Empty;

                if (legacyVersion != 1)
                {
                    error = "不支持的历史 Cockpit token 加密版本。";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(keyRoot)
                    || !TryReadAes256Key(Path.Combine(keyRoot, LegacyTokenKeyFileName), out var legacyKey, out error))
                {
                    error ??= "找不到历史 Cockpit 加密密钥文件 account-token.key。";
                    return false;
                }

                if (!TryDecryptAes256GcmToString(legacyKey, nonceB64, ctB64, out var tokenPlainJson, out error))
                {
                    return false;
                }

                // Merge decrypted `token` back alongside top-level account fields.
                using var tokenDoc = JsonDocument.Parse(tokenPlainJson);
                var merged = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in root.EnumerateObject())
                {
                    if (!prop.Name.Equals("token_encrypted", StringComparison.OrdinalIgnoreCase))
                    {
                        merged[prop.Name] = prop.Value.Clone();
                    }
                }

                merged["token"] = tokenDoc.RootElement.Clone();
                plaintextJson = JsonSerializer.Serialize(merged);
                return true;
            }

            // Case 3: Plaintext JSON (older Cockpit versions or exported JSON files)
            plaintextJson = raw;
            return true;
        }
        catch (Exception ex)
        {
            error = $"读取 Cockpit 账号文件失败 ({Path.GetFileName(filePath)})：{ex.Message}";
            return false;
        }
    }

    private static bool TryReadAes256Key(string keyPath, out byte[] keyBytes, out string? error)
    {
        keyBytes = [];
        error = null;
        if (!File.Exists(keyPath))
        {
            error = $"缺少密钥文件：{Path.GetFileName(keyPath)}";
            return false;
        }

        try
        {
            string raw;
            using (var fs = new FileStream(keyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                raw = sr.ReadToEnd().Trim();
            }

            var decoded = Convert.FromBase64String(raw);
            if (decoded.Length != 32)
            {
                error = $"密钥长度无效（期望 32 字节，实际 {decoded.Length} 字节）。";
                return false;
            }

            keyBytes = decoded;
            return true;
        }
        catch (Exception ex)
        {
            error = $"解析 Cockpit 密钥失败：{ex.Message}";
            return false;
        }
    }

    private static bool TryDecryptAes256GcmToString(
        byte[] key32,
        string nonceB64,
        string ciphertextB64,
        out string plaintext,
        out string? error)
    {
        plaintext = string.Empty;
        error = null;
        try
        {
            var nonce = Convert.FromBase64String(nonceB64.Trim());
            if (nonce.Length != GcmNonceBytes)
            {
                error = "AES-GCM nonce 长度无效。";
                return false;
            }

            var rawCipher = Convert.FromBase64String(ciphertextB64.Trim());
            if (rawCipher.Length < GcmTagBytes)
            {
                error = "AES-GCM 密文长度无效。";
                return false;
            }

            var cipherLen = rawCipher.Length - GcmTagBytes;
            var cipherSpan = rawCipher.AsSpan(0, cipherLen);
            var tagSpan = rawCipher.AsSpan(cipherLen, GcmTagBytes);
            var plainBytes = new byte[cipherLen];

            using var aesGcm = new AesGcm(key32, GcmTagBytes);
            aesGcm.Decrypt(nonce, cipherSpan, tagSpan, plainBytes);
            plaintext = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch (Exception ex)
        {
            error = $"解密 Cockpit 账号密文失败：{ex.Message}";
            return false;
        }
    }

    private static bool TryExtractAntigravityCandidatesFromPlaintext(
        string json,
        out List<AntigravityImportCandidate> candidates,
        out int skippedCount)
    {
        candidates = [];
        skippedCount = 0;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    TryCollectOneAntigravityObject(item, candidates, ref skippedCount);
                }

                return candidates.Count > 0;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("accounts", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        TryCollectOneAntigravityObject(item, candidates, ref skippedCount);
                    }

                    return candidates.Count > 0;
                }

                TryCollectOneAntigravityObject(root, candidates, ref skippedCount);
                return candidates.Count > 0;
            }
        }
        catch
        {
        }

        return false;
    }

    private static void TryCollectOneAntigravityObject(
        JsonElement obj,
        List<AntigravityImportCandidate> bucket,
        ref int skippedCount)
    {
        if (obj.ValueKind != JsonValueKind.Object) return;

        // Skip pending-OAuth placeholder cards in Cockpit Tools.
        if (ReadBool(obj, "pending_oauth") == true)
        {
            skippedCount++;
            return;
        }

        var tokenEl = obj.TryGetProperty("token", out var tEl) && tEl.ValueKind == JsonValueKind.Object
            ? tEl
            : obj;

        var refreshToken = ReadStr(tokenEl, "refresh_token", "refreshToken");
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            skippedCount++;
            return;
        }

        var email = ReadStr(obj, "email") ?? ReadStr(tokenEl, "email");
        var displayName = ReadStr(obj, "name", "display_name", "displayName");
        var accessToken = ReadStr(tokenEl, "access_token", "accessToken");
        var expiry = ReadLong(tokenEl, "expiry_timestamp", "expiryTimestamp", "expires_at", "expiresAt");
        var idToken = ReadStr(tokenEl, "id_token", "idToken");
        var projectId = AntigravityVault.NormalizeProjectId(ReadStr(tokenEl, "project_id", "projectId") ?? ReadStr(obj, "project_id", "projectId"));
        var oauthClientKey = ReadStr(tokenEl, "oauth_client_key", "oauthClientKey") ?? ReadStr(obj, "oauth_client_key", "oauthClientKey");
        var isGcpTos = ReadBool(tokenEl, "is_gcp_tos", "isGcpTos") ?? ReadBool(obj, "is_gcp_tos", "isGcpTos");
        var grantedScopes = ReadStr(tokenEl, "granted_scopes", "grantedScopes");

        string? subscriptionTier = null;
        if (obj.TryGetProperty("quota", out var qEl) && qEl.ValueKind == JsonValueKind.Object)
        {
            subscriptionTier = NormalizeCockpitTier(ReadStr(qEl, "subscription_tier", "subscriptionTier"));
        }

        bucket.Add(new AntigravityImportCandidate(
            RefreshToken: refreshToken.Trim(),
            Email: string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            AccessToken: string.IsNullOrWhiteSpace(accessToken) ? null : accessToken.Trim(),
            ExpiryTimestampSeconds: expiry,
            IdToken: string.IsNullOrWhiteSpace(idToken) ? null : idToken.Trim(),
            ProjectId: projectId,
            OAuthClientKey: string.IsNullOrWhiteSpace(oauthClientKey) ? null : oauthClientKey.Trim(),
            IsGcpTos: isGcpTos,
            GrantedScopes: string.IsNullOrWhiteSpace(grantedScopes) ? null : grantedScopes.Trim(),
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            SubscriptionTier: subscriptionTier));
    }

    private static bool TryConvertCodexPlaintextToAuthJson(
        string json,
        out string authJson,
        out string dedupeKey,
        out string label)
    {
        authJson = string.Empty;
        dedupeKey = string.Empty;
        label = string.Empty;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var authMode = ReadStr(root, "auth_mode");
            if (string.Equals(authMode, "apikey", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!root.TryGetProperty("tokens", out var tokensEl) || tokensEl.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var accessToken = ReadStr(tokensEl, "access_token");
            var idToken = ReadStr(tokensEl, "id_token");
            var refreshToken = ReadStr(tokensEl, "refresh_token");
            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(idToken))
            {
                return false;
            }

            var accountId = ReadStr(root, "account_id") ?? ReadStr(tokensEl, "account_id");
            var email = ReadStr(root, "email");
            var planType = ReadStr(root, "plan_type", "auth_file_plan_type");

            var tokensObj = new Dictionary<string, object?>
            {
                ["id_token"] = idToken.Trim(),
                ["access_token"] = accessToken.Trim()
            };
            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                tokensObj["refresh_token"] = refreshToken.Trim();
            }

            if (!string.IsNullOrWhiteSpace(accountId))
            {
                tokensObj["account_id"] = accountId.Trim();
            }

            authJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["auth_mode"] = "chatgpt",
                ["OPENAI_API_KEY"] = null,
                ["tokens"] = tokensObj,
                ["last_refresh"] = DateTime.UtcNow.ToString("O")
            }, CompactJsonOptions);

            dedupeKey = !string.IsNullOrWhiteSpace(email)
                ? email.Trim()
                : (!string.IsNullOrWhiteSpace(accountId) ? accountId.Trim() : accessToken.Trim());
            label = !string.IsNullOrWhiteSpace(email)
                ? (string.IsNullOrWhiteSpace(planType) ? email.Trim() : $"{email.Trim()} ({planType.Trim()})")
                : "Codex 账号";
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveAccountsSubDir(string root, string subDirName)
    {
        var direct = Path.Combine(root, subDirName);
        if (Directory.Exists(direct))
        {
            return direct;
        }

        if (Path.GetFileName(root).Equals(subDirName, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return null;
    }

    private static string? FindKeyRoot(string? preferredRoot, string? fallbackDir)
    {
        foreach (var start in new[] { preferredRoot, fallbackDir })
        {
            var cur = start;
            for (var depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(cur); depth++)
            {
                if (File.Exists(Path.Combine(cur, StorageKeyFileName))
                    || File.Exists(Path.Combine(cur, LegacyTokenKeyFileName)))
                {
                    return cur;
                }

                cur = Path.GetDirectoryName(cur);
            }
        }

        return preferredRoot ?? fallbackDir;
    }

    private static IEnumerable<string> EnumerateAccountJsonFiles(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return file;
        }
    }

    private static int CountJsonAccountFiles(string? dir) =>
        string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) ? 0 : EnumerateAccountJsonFiles(dir).Count();

    private static string? NormalizeCockpitTier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var upper = raw.Trim().ToUpperInvariant();
        if (upper.Contains("ULTRA", StringComparison.Ordinal)) return "ULTRA";
        if (upper.Contains("PRO", StringComparison.Ordinal)) return "PRO";
        if (upper.Contains("PLUS", StringComparison.Ordinal)) return "PLUS";
        if (upper.Contains("FREE", StringComparison.Ordinal)) return "FREE";
        return raw.Trim();
    }

    private static string? ReadStr(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }

        return null;
    }

    private static long? ReadLong(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var val))
            {
                return val;
            }
        }

        return null;
    }

    private static bool? ReadBool(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el))
            {
                if (el.ValueKind == JsonValueKind.True) return true;
                if (el.ValueKind == JsonValueKind.False) return false;
            }
        }

        return null;
    }
}
