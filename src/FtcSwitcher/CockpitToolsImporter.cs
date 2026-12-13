using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record CockpitToolsDiscoverySummary(string? DataDir, int AntigravityFileCount, int CodexFileCount) { public bool Found => !string.IsNullOrWhiteSpace(DataDir); }
internal sealed record CockpitToolsCodexImportResult(int TotalCandidates, int ImportedCount, int SkippedCount, string? LastError, IReadOnlyList<string> ImportedLabels);
internal sealed record CockpitToolsCombinedImportResult(string? DataDir, AntigravityBatchImportResult Antigravity, CockpitToolsCodexImportResult Codex) { public int TotalImported => Antigravity.ImportedCount + Codex.ImportedCount; }

internal static class CockpitToolsImporter
{
    private const string StorageKeyFile = "secure-account-storage.key", LegacyKeyFile = "account-token.key";
    private const int NonceLen = 12, TagLen = 16;
    private static readonly object SyncCacheLock = new();
    private static DateTime _syncCacheAtUtc = DateTime.MinValue;
    private static string? _syncCacheDir;
    private static List<AntigravityImportCandidate> _syncCacheItems = [];

    /// <summary>
    /// Fast 5-second TTL lookup into local Cockpit Tools decrypted accounts so FtcSwitcher
    /// silently picks up freshly renewed access tokens without forcing manual re-imports.
    /// </summary>
    public static bool TryFindFreshAntigravityCandidate(string? email, string? refreshToken, out AntigravityImportCandidate? match, string? customDir = null)
    {
        match = null;
        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(refreshToken)) return false;

        List<AntigravityImportCandidate> snapshot;
        lock (SyncCacheLock)
        {
            var sameDir = string.Equals(_syncCacheDir, customDir, StringComparison.OrdinalIgnoreCase);
            if (!sameDir || DateTime.UtcNow - _syncCacheAtUtc > TimeSpan.FromSeconds(5))
            {
                _syncCacheItems = ScanAntigravityAccounts(customDir, out _, out _, out _);
                _syncCacheDir = customDir;
                _syncCacheAtUtc = DateTime.UtcNow;
            }
            snapshot = _syncCacheItems;
        }

        if (snapshot.Count == 0) return false;
        var normRt = refreshToken?.Trim();
        var normEmail = email?.Trim();
        match = snapshot.FirstOrDefault(c =>
            (!string.IsNullOrWhiteSpace(normRt) && string.Equals(c.RefreshToken?.Trim(), normRt, StringComparison.Ordinal))
            || (!string.IsNullOrWhiteSpace(normEmail) && string.Equals(c.Email?.Trim(), normEmail, StringComparison.OrdinalIgnoreCase)));
        return match is not null;
    }

    public static IReadOnlyList<string> ResolveCandidateDataDirs(string? customDir = null)
    {
        var dirs = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p) { if (string.IsNullOrWhiteSpace(p)) return; try { var f = Path.GetFullPath(p.Trim()).TrimEnd('\\', '/'); if (Directory.Exists(f) && seen.Add(f)) dirs.Add(f); } catch { } }
        if (!string.IsNullOrWhiteSpace(customDir))
        {
            var norm = Path.GetFullPath(customDir.Trim()).TrimEnd('\\', '/'); Add(norm);
            if (Path.GetFileName(norm) is var leaf && (leaf.Equals("accounts", StringComparison.OrdinalIgnoreCase) || leaf.Equals("codex_accounts", StringComparison.OrdinalIgnoreCase))) Add(Path.GetDirectoryName(norm));
            return dirs;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(home, ".cockpit_tools")); Add(Path.Combine(home, ".antigravity_cockpit"));
        return dirs;
    }

    public static CockpitToolsDiscoverySummary InspectLocalInstallation(string? customDir = null)
    {
        foreach (var root in ResolveCandidateDataDirs(customDir))
        {
            int ag = CountJson(SubDir(root, "accounts")), cx = CountJson(SubDir(root, "codex_accounts"));
            if (ag > 0 || cx > 0 || File.Exists(Path.Combine(root, StorageKeyFile))) return new(root, ag, cx);
        }
        return new(null, 0, 0);
    }

    public static List<AntigravityImportCandidate> ScanAntigravityAccounts(string? customDir, out string? resolvedDataDir, out int skippedCount, out string? lastError)
    {
        resolvedDataDir = lastError = null; skippedCount = 0;
        var res = new List<AntigravityImportCandidate>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        var dirs = ResolveCandidateDataDirs(customDir);
        if (dirs.Count == 0) { lastError = "未在本机发现 Cockpit Tools 数据目录（~/.cockpit_tools 或 ~/.antigravity_cockpit）。"; return res; }

        foreach (var root in dirs)
        {
            if (SubDir(root, "accounts") is not { } dir) continue;
            resolvedDataDir ??= root;
            var keyRoot = FindKeyRoot(root, dir);
            foreach (var file in EnumAccountFiles(dir))
            {
                if (!TryDecodeAccountJsonFile(keyRoot, file, out var plain, out var err)) { skippedCount++; lastError = err; continue; }
                if (ExtractAgCandidates(plain, out var ext, out var sk))
                { foreach (var c in ext) if (!string.IsNullOrWhiteSpace(c.RefreshToken) && seen.Add(c.RefreshToken.Trim())) res.Add(c); skippedCount += sk; }
                else skippedCount++;
            }
        }
        if (res.Count == 0 && string.IsNullOrWhiteSpace(lastError))
            lastError = resolvedDataDir is null ? "未在 Cockpit Tools 目录中找到 accounts 文件夹。" : "Cockpit Tools 中未找到包含有效 OAuth 刷新令牌的反重力账号。";
        return res;
    }

    public static bool TryExtractAntigravityFromSingleFile(string filePath, out List<AntigravityImportCandidate> candidates, out string? error)
    {
        candidates = []; error = null;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        var parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        return TryDecodeAccountJsonFile(FindKeyRoot(parent, parent), filePath, out var plain, out error) && ExtractAgCandidates(plain, out candidates, out _) && candidates.Count > 0;
    }

    public static CockpitToolsCodexImportResult ImportCodexAccounts(string codexHome, SwitcherSettings settings, string? customDir = null, string? appDataOverride = null)
    {
        var dirs = ResolveCandidateDataDirs(customDir);
        if (dirs.Count == 0) return new(0, 0, 0, "未在本机发现 Cockpit Tools 数据目录（~/.cockpit_tools）。", []);
        var labels = new List<string>(); int total = 0, skipped = 0; string? lastErr = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in dirs)
        {
            if (SubDir(root, "codex_accounts") is not { } dir) continue;
            var keyRoot = FindKeyRoot(root, dir);
            foreach (var file in EnumAccountFiles(dir))
            {
                if (!TryDecodeAccountJsonFile(keyRoot, file, out var plain, out var err)) { skipped++; lastErr = err; continue; }
                if (!ConvertCodexJson(plain, out var authJson, out var dk, out var lbl, out var notes, out var tags)) { skipped++; continue; }
                if (!seen.Add(dk)) continue;
                total++;
                if (CodexAuthVault.TryImportAuthJsonContent(authJson, codexHome, appDataOverride, settings, string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey), out var msg, out var slotKey))
                {
                    if (!string.IsNullOrWhiteSpace(slotKey) && (!string.IsNullOrWhiteSpace(notes) || tags.Count > 0)) CodexAuthVault.UpdateAccountMetadata(slotKey, notes, tags, appDataOverride);
                    labels.Add(string.IsNullOrWhiteSpace(lbl) ? msg : lbl);
                }
                else { skipped++; lastErr = msg; }
            }
        }
        if (total == 0 && string.IsNullOrWhiteSpace(lastErr)) lastErr = "Cockpit Tools 中未找到可导入的 Codex OAuth 登录账号。";
        return new(total, labels.Count, skipped, lastErr, labels);
    }

    public static Task<AntigravityBatchImportResult> ImportAntigravityAccountsAsync(SwitcherSettings settings, string? customDirOverride = null, string? appDataOverride = null, bool fetchLiveTokenAndQuota = true, Action<int, int, string>? onProgress = null, CancellationToken cancellationToken = default)
    {
        var cands = ScanAntigravityAccounts(customDirOverride, out _, out _, out var err);
        return cands.Count == 0 ? Task.FromResult(new AntigravityBatchImportResult(0, 0, 0, err ?? "Cockpit Tools 中未发现可导入的反重力账号。", []))
            : AntigravitySwitchCoordinator.ImportCandidatesAsync(cands, AntigravityOAuthService.StandardClientKey, settings, appDataOverride, fetchLiveTokenAndQuota, onProgress, cancellationToken);
    }

    public static async Task<CockpitToolsCombinedImportResult> ImportAllAsync(SwitcherSettings settings, string? codexHomeOverride = null, string? customDirOverride = null, string? appDataOverride = null, bool fetchLiveTokenAndQuota = true, Action<int, int, string>? onProgress = null, CancellationToken cancellationToken = default)
    {
        var disc = InspectLocalInstallation(customDirOverride);
        var ag = await ImportAntigravityAccountsAsync(settings, customDirOverride, appDataOverride, fetchLiveTokenAndQuota, onProgress, cancellationToken).ConfigureAwait(false);
        var cx = ImportCodexAccounts(CodexConfigService.ResolveCodexHome(codexHomeOverride), settings, customDirOverride, appDataOverride);
        return new(disc.DataDir, ag, cx);
    }

    internal static string EncryptAsCockpitEnvelope(string kind, string plainJson, byte[] key32)
    {
        if (key32.Length != 32) throw new ArgumentException("AES-256 key must be 32 bytes.", nameof(key32));
        var plain = Encoding.UTF8.GetBytes(plainJson); var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var cipher = new byte[plain.Length]; var tag = new byte[TagLen];
        using (var gcm = new AesGcm(key32, TagLen)) gcm.Encrypt(nonce, plain, cipher, tag);
        var comb = new byte[cipher.Length + tag.Length]; Buffer.BlockCopy(cipher, 0, comb, 0, cipher.Length); Buffer.BlockCopy(tag, 0, comb, cipher.Length, tag.Length);
        return JsonSerializer.Serialize(new { version = 1, kind, algorithm = "AES-256-GCM", key_id = "local-secure-account-storage-v1", nonce = Convert.ToBase64String(nonce), ciphertext = Convert.ToBase64String(comb), encrypted_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }, JsonRead.Indented);
    }

    internal static bool TryDecodeAccountJsonFile(string? keyRoot, string filePath, out string plaintextJson, out string? error)
    {
        if (TryDecodeRaw(keyRoot, filePath, out plaintextJson, out error)) return true;
        if (File.Exists(filePath + ".bak") && TryDecodeRaw(keyRoot, filePath + ".bak", out plaintextJson, out _)) { error = null; return true; }
        return false;
    }

    private static bool TryDecodeRaw(string? keyRoot, string path, out string plain, out string? error)
    {
        plain = ""; error = null;
        try
        {
            var raw = AtomicIo.ReadTextShared(path).Trim();
            if (raw.Length == 0) { error = "账号文件为空。"; return false; }
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;

            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("ciphertext", out var ctEl))
            {
                var ver = JsonRead.Long(r, "version") ?? 0; var alg = JsonRead.Str(r, "algorithm") ?? "";
                if (ver != 1 || !alg.Equals("AES-256-GCM", StringComparison.OrdinalIgnoreCase)) { error = $"不支持的 Cockpit 加密格式（version={ver}, algorithm={alg}）。"; return false; }
                if (string.IsNullOrWhiteSpace(keyRoot) || !ReadKey(Path.Combine(keyRoot, StorageKeyFile), out var key, out error)) { error ??= "找不到 Cockpit Tools 加密密钥文件 secure-account-storage.key。"; return false; }
                return DecryptGcm(key, JsonRead.Str(r, "nonce") ?? "", ctEl.ValueKind == JsonValueKind.String ? ctEl.GetString() ?? "" : "", out plain, out error);
            }

            if (r.ValueKind == JsonValueKind.Object && !r.TryGetProperty("token", out _) && r.TryGetProperty("token_encrypted", out var leg) && leg.ValueKind == JsonValueKind.Object)
            {
                if ((JsonRead.Long(leg, "version") ?? 0) != 1) { error = "不支持的历史 Cockpit token 加密版本。"; return false; }
                if (string.IsNullOrWhiteSpace(keyRoot) || !ReadKey(Path.Combine(keyRoot, LegacyKeyFile), out var lKey, out error)) { error ??= "找不到历史 Cockpit 加密密钥文件 account-token.key。"; return false; }
                if (!DecryptGcm(lKey, JsonRead.Str(leg, "nonce") ?? "", JsonRead.Str(leg, "ciphertext") ?? "", out var tokJson, out error)) return false;
                using var td = JsonDocument.Parse(tokJson);
                var merged = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in r.EnumerateObject()) if (!p.Name.Equals("token_encrypted", StringComparison.OrdinalIgnoreCase)) merged[p.Name] = p.Value.Clone();
                merged["token"] = td.RootElement.Clone();
                plain = JsonSerializer.Serialize(merged);
                return true;
            }

            plain = raw; return true;
        }
        catch (Exception ex) { error = $"读取 Cockpit 账号文件失败 ({Path.GetFileName(path)})：{ex.Message}"; return false; }
    }

    private static bool ReadKey(string keyPath, out byte[] key, out string? error)
    {
        key = []; error = null;
        if (!File.Exists(keyPath)) { error = $"缺少密钥文件：{Path.GetFileName(keyPath)}"; return false; }
        try { key = Convert.FromBase64String(AtomicIo.ReadTextShared(keyPath).Trim()); if (key.Length != 32) { error = $"密钥长度无效（期望 32 字节，实际 {key.Length} 字节）。"; return false; } return true; }
        catch (Exception ex) { error = $"解析 Cockpit 密钥失败：{ex.Message}"; return false; }
    }

    private static bool DecryptGcm(byte[] key32, string nonceB64, string ctB64, out string plain, out string? error)
    {
        plain = ""; error = null;
        try
        {
            var nonce = Convert.FromBase64String(nonceB64.Trim()); if (nonce.Length != NonceLen) { error = "AES-GCM nonce 长度无效。"; return false; }
            var raw = Convert.FromBase64String(ctB64.Trim()); if (raw.Length < TagLen) { error = "AES-GCM 密文长度无效。"; return false; }
            var pBytes = new byte[raw.Length - TagLen];
            using var gcm = new AesGcm(key32, TagLen); gcm.Decrypt(nonce, raw.AsSpan(0, pBytes.Length), raw.AsSpan(pBytes.Length, TagLen), pBytes);
            plain = Encoding.UTF8.GetString(pBytes); return true;
        }
        catch (Exception ex) { error = $"解密 Cockpit 账号密文失败：{ex.Message}"; return false; }
    }

    private static bool ExtractAgCandidates(string json, out List<AntigravityImportCandidate> cands, out int skipped)
    {
        cands = []; skipped = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind == JsonValueKind.Array) foreach (var it in r.EnumerateArray()) CollectAg(it, cands, ref skipped);
            else if (r.ValueKind == JsonValueKind.Object)
            {
                if (r.TryGetProperty("accounts", out var arr) && arr.ValueKind == JsonValueKind.Array) foreach (var it in arr.EnumerateArray()) CollectAg(it, cands, ref skipped);
                else CollectAg(r, cands, ref skipped);
            }
            return cands.Count > 0;
        }
        catch { return false; }
    }

    private static void CollectAg(JsonElement obj, List<AntigravityImportCandidate> list, ref int skipped)
    {
        if (obj.ValueKind != JsonValueKind.Object || JsonRead.Bool(obj, "pending_oauth") == true) { skipped++; return; }
        var tok = obj.TryGetProperty("token", out var te) && te.ValueKind == JsonValueKind.Object ? te : obj;
        var rt = JsonRead.Str(tok, "refresh_token", "refreshToken");
        if (string.IsNullOrWhiteSpace(rt)) { skipped++; return; }

        var email = JsonRead.Str(obj, "email") ?? JsonRead.Str(tok, "email");
        var proj = AntigravityVault.NormalizeProjectId(JsonRead.Str(tok, "project_id", "projectId") ?? JsonRead.Str(obj, "project_id", "projectId"));
        var isGcp = JsonRead.Bool(tok, "is_gcp_tos", "isGcpTos") ?? JsonRead.Bool(obj, "is_gcp_tos", "isGcpTos");
        var tags = JsonRead.StrList(obj, "tags");

        string? valUrl = null, lastErr = null, tier = null; long? credits = null; AntigravityQuotaSnapshot? initQ = null;
        if ((obj.TryGetProperty("quota_error", out var qe) || obj.TryGetProperty("quotaError", out qe)) && qe.ValueKind == JsonValueKind.Object)
        { valUrl = JsonRead.Str(qe, "validation_url", "validationUrl"); lastErr = JsonRead.Str(qe, "message", "error", "reason"); }
        if (obj.TryGetProperty("quota", out var qEl) && qEl.ValueKind == JsonValueKind.Object)
        {
            tier = NormTier(JsonRead.Str(qEl, "subscription_tier", "subscriptionTier"));
            valUrl ??= JsonRead.Str(qEl, "validation_url", "validationUrl");
            credits = ExtractCockpitCredits(qEl);
            initQ = ExtractCockpitQuota(qEl, tier, proj, isGcp, credits, valUrl, email);
        }
        if (!string.IsNullOrWhiteSpace(valUrl)) valUrl = AntigravityQuotaService.FormatGoogleValidationUrl(valUrl, email);

        list.Add(new(rt.Trim(), email?.Trim(), JsonRead.Str(tok, "access_token", "accessToken")?.Trim(), JsonRead.Long(tok, "expiry_timestamp", "expiryTimestamp", "expires_at", "expiresAt"),
            JsonRead.Str(tok, "id_token", "idToken")?.Trim(), proj, (JsonRead.Str(tok, "oauth_client_key", "oauthClientKey") ?? JsonRead.Str(obj, "oauth_client_key", "oauthClientKey"))?.Trim(),
            isGcp, JsonRead.Str(tok, "granted_scopes", "grantedScopes")?.Trim(), JsonRead.Str(obj, "name", "display_name", "displayName")?.Trim(), tier,
            JsonRead.Str(obj, "notes", "note")?.Trim(), tags.Count > 0 ? tags : null, valUrl, lastErr?.Trim(), credits, initQ));
    }

    private static long? ExtractCockpitCredits(JsonElement q)
    {
        foreach (var an in new[] { "credits", "available_credits", "availableCredits" })
        {
            if (!q.TryGetProperty(an, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            long sum = 0; bool any = false;
            foreach (var it in arr.EnumerateArray())
                if (it.ValueKind == JsonValueKind.Object)
                    foreach (var f in new[] { "credit_amount", "creditAmount", "amount" })
                        if (it.TryGetProperty(f, out var ve))
                        {
                            if (ve.ValueKind == JsonValueKind.Number && ve.TryGetInt64(out var n)) { sum += n; any = true; break; }
                            if (ve.ValueKind == JsonValueKind.String && long.TryParse(ve.GetString()?.Trim(), out var p)) { sum += p; any = true; break; }
                        }
            if (any) return sum;
        }
        return null;
    }

    private static AntigravityQuotaSnapshot? ExtractCockpitQuota(JsonElement q, string? tier, string? proj, bool? gcp, long? credits, string? valUrl, string? email)
    {
        bool forb = JsonRead.Bool(q, "is_forbidden", "isForbidden") ?? false;
        var forbRsn = JsonRead.Str(q, "forbidden_reason", "forbiddenReason");
        var lu = JsonRead.UnixSeconds(q, "last_updated", "lastUpdated");
        var sampled = lu is > 0 ? DateTimeOffset.FromUnixTimeSeconds(lu.Value).UtcDateTime : DateTime.UtcNow;
        var buckets = new List<AntigravityQuotaBucket>();

        foreach (var gp in new[] { "quota_summary_groups", "quotaSummaryGroups" })
            if (q.TryGetProperty(gp, out var gs) && gs.ValueKind == JsonValueKind.Array)
                foreach (var g in gs.EnumerateArray())
                {
                    var gk = (JsonRead.Str(g, "group_key", "groupKey", "id") ?? "").Trim().ToLowerInvariant();
                    if (gk.Contains("argon") || !g.TryGetProperty("windows", out var ws) || ws.ValueKind != JsonValueKind.Array) continue;
                    var dn = JsonRead.Str(g, "display_name", "displayName") ?? gk;
                    foreach (var w in ws.EnumerateArray())
                    {
                        var wk = JsonRead.Str(w, "window_key", "windowKey", "window") ?? "";
                        var bid = JsonRead.Str(w, "bucket_id", "bucketId") ?? (gk.Length == 0 ? wk : $"{gk}:{wk}");
                        if (bid.Contains("argon", StringComparison.OrdinalIgnoreCase) || JsonRead.Double(w, "remaining_percentage", "remainingPercentage", "percentage") is not { } pct) continue;
                        buckets.Add(new(bid, wk.Length > 0 ? wk : bid, Math.Round(Math.Clamp(pct, 0, 100), 1), JsonRead.UnixSeconds(w, "reset_time", "resetTime", "resets_at", "resetsAt"), dn));
                    }
                }

        double? primPct = null; long? primRst = null;
        if (q.TryGetProperty("models", out var ms) && ms.ValueKind == JsonValueKind.Array)
        {
            double? gP = null, cP = null; long? gR = null, cR = null;
            foreach (var m in ms.EnumerateArray())
            {
                if (JsonRead.Double(m, "percentage", "remaining_percentage", "remainingPercentage") is not { } p) continue;
                var cl = Math.Round(Math.Clamp(p, 0, 100), 1); var r = JsonRead.UnixSeconds(m, "reset_time", "resetTime", "resets_at");
                if (primPct is null || cl < primPct) { primPct = cl; primRst = r; }
                var nm = (JsonRead.Str(m, "name", "id", "model") ?? "").ToLowerInvariant();
                if (nm.Contains("claude") && (cP is null || cl < cP)) { cP = cl; cR = r; }
                else if (nm.Contains("gemini") && (gP is null || cl < gP)) { gP = cl; gR = r; }
            }
            if (buckets.Count == 0) { if (gP.HasValue) buckets.Add(new("gemini:5h", "5h", gP.Value, gR, "Gemini")); if (cP.HasValue) buckets.Add(new("claude:5h", "5h", cP.Value, cR, "Claude")); }
        }

        var fUrl = !string.IsNullOrWhiteSpace(valUrl) ? AntigravityQuotaService.FormatGoogleValidationUrl(valUrl, email) : null;
        if (!string.IsNullOrWhiteSpace(fUrl)) { forb = true; forbRsn ??= "需要人机验证"; }
        if (buckets.Count == 0 && !primPct.HasValue && !forb && !credits.HasValue && string.IsNullOrWhiteSpace(tier)) return null;
        var (fh, fhR, wk2, wkR) = AntigravityQuotaService.SummarizeBuckets(buckets);
        return new(fh, fhR, wk2, wkR, primPct, primRst, tier, proj, forb, forbRsn, sampled, buckets.Count > 0 ? buckets : null, gcp, credits, fUrl);
    }

    private static bool ConvertCodexJson(string json, out string authJson, out string dedupeKey, out string label, out string? notes, out List<string> tags)
    {
        authJson = dedupeKey = label = ""; notes = null; tags = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || string.Equals(JsonRead.Str(r, "auth_mode"), "apikey", StringComparison.OrdinalIgnoreCase) || !r.TryGetProperty("tokens", out var t) || t.ValueKind != JsonValueKind.Object) return false;
            var (at, idt, rt) = (JsonRead.Str(t, "access_token"), JsonRead.Str(t, "id_token"), JsonRead.Str(t, "refresh_token"));
            if (string.IsNullOrWhiteSpace(at) || string.IsNullOrWhiteSpace(idt)) return false;
            var accId = JsonRead.Str(r, "account_id") ?? JsonRead.Str(t, "account_id");
            var email = JsonRead.Str(r, "email"); var plan = JsonRead.Str(r, "plan_type", "auth_file_plan_type");
            notes = JsonRead.Str(r, "notes", "note"); tags = JsonRead.StrList(r, "tags");
            var tokObj = new Dictionary<string, object?> { ["id_token"] = idt.Trim(), ["access_token"] = at.Trim() };
            if (!string.IsNullOrWhiteSpace(rt)) tokObj["refresh_token"] = rt.Trim();
            if (!string.IsNullOrWhiteSpace(accId)) tokObj["account_id"] = accId.Trim();
            authJson = JsonSerializer.Serialize(new Dictionary<string, object?> { ["auth_mode"] = "chatgpt", ["OPENAI_API_KEY"] = null, ["tokens"] = tokObj, ["last_refresh"] = DateTime.UtcNow.ToString("O") }, JsonRead.Indented);
            dedupeKey = email?.Trim() ?? accId?.Trim() ?? at.Trim();
            label = !string.IsNullOrWhiteSpace(email) ? (string.IsNullOrWhiteSpace(plan) ? email.Trim() : $"{email.Trim()} ({plan.Trim()})") : "Codex 账号";
            return true;
        }
        catch { return false; }
    }

    private static string? SubDir(string root, string sub) => Directory.Exists(Path.Combine(root, sub)) ? Path.Combine(root, sub) : Path.GetFileName(root).Equals(sub, StringComparison.OrdinalIgnoreCase) ? root : null;
    private static string? FindKeyRoot(string? pref, string? fb)
    {
        foreach (var start in new[] { pref, fb })
            for (var (cur, d) = (start, 0); d < 3 && !string.IsNullOrWhiteSpace(cur); cur = Path.GetDirectoryName(cur), d++)
                if (File.Exists(Path.Combine(cur, StorageKeyFile)) || File.Exists(Path.Combine(cur, LegacyKeyFile))) return cur;
        return pref ?? fb;
    }
    private static IEnumerable<string> EnumAccountFiles(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly).Where(f => !f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) : [];
    private static int CountJson(string? dir) => string.IsNullOrWhiteSpace(dir) ? 0 : EnumAccountFiles(dir).Count();
    private static string? NormTier(string? raw) { if (string.IsNullOrWhiteSpace(raw)) return null; var u = raw.Trim().ToUpperInvariant(); return u.Contains("ULTRA") ? "ULTRA" : u.Contains("PRO") ? "PRO" : u.Contains("PLUS") ? "PLUS" : u.Contains("FREE") ? "FREE" : raw.Trim(); }
}
