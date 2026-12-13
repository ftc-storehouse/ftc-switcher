using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed class AntigravityEnvironmentPaths
{
    public string? IsolatedRoot { get; }
    public bool UseRealWindowsKeyring => string.IsNullOrWhiteSpace(IsolatedRoot);
    public string GeminiDir { get; }
    public string RoamingAppDataDir { get; }
    public string MockKeyringFilePath { get; }
    public string? AntigravityToolsDir { get; }

    public AntigravityEnvironmentPaths(string? isolatedRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(isolatedRoot))
        {
            IsolatedRoot = Path.GetFullPath(isolatedRoot);
            GeminiDir = Path.Combine(IsolatedRoot, ".gemini");
            RoamingAppDataDir = Path.Combine(IsolatedRoot, "AppDataRoaming");
            MockKeyringFilePath = Path.Combine(IsolatedRoot, "mock-keyring-gemini-antigravity.json");
            AntigravityToolsDir = Path.Combine(IsolatedRoot, ".antigravity_tools");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            GeminiDir = Path.Combine(home, ".gemini");
            RoamingAppDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            MockKeyringFilePath = string.Empty;
            AntigravityToolsDir = Path.Combine(home, ".antigravity_tools");
        }
    }

    public IReadOnlyList<string> GetCandidateAppStoragePaths() =>
    [
        Path.Combine(RoamingAppDataDir, "Antigravity", "app_storage.json"),
        Path.Combine(RoamingAppDataDir, "Antigravity IDE", "app_storage.json"),
        Path.Combine(RoamingAppDataDir, "antigravity-ide", "app_storage.json")
    ];

    public IReadOnlyList<string> GetCandidateStateDbPaths() =>
    [
        Path.Combine(RoamingAppDataDir, "Antigravity", "User", "globalStorage", "state.vscdb"),
        Path.Combine(RoamingAppDataDir, "Antigravity IDE", "User", "globalStorage", "state.vscdb"),
        Path.Combine(RoamingAppDataDir, "antigravity-ide", "User", "globalStorage", "state.vscdb"),
        Path.Combine(RoamingAppDataDir, "antigravity_ide", "User", "globalStorage", "state.vscdb")
    ];
}

internal sealed record AntigravityCredentialApplyResult(bool Success, bool KeyringWritten, int StateDbUpdatedCount, int AppStorageUpdatedCount, int FallbackFilesWrittenCount, string Message);

internal static class AntigravityCredentialStore
{
    private const string KeyringTarget = "gemini:antigravity", KeyringUser = "antigravity";
    private const uint CredGeneric = 1, CredPersistLocal = 2;
    internal const int WindowsMaxCredentialBlobBytes = 5 * 512;
    internal const string IdeAuthSyncSecretKey = "secret://{\"extensionId\":\"google.google-antigravity\",\"key\":\"antigravity.authSync\"}";

    [StructLayout(LayoutKind.Sequential)] private struct NativeFileTime { public uint Low, High; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags, Type;
        public IntPtr TargetName, Comment;
        public NativeFileTime LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(ref NativeCredential cred, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string target, uint type, uint reserved, out IntPtr credPtr);
    [DllImport("advapi32.dll", EntryPoint = "CredFree")] private static extern void CredFree(IntPtr buf);

    public static AntigravityCredentialApplyResult ApplyAccountCredentials(AntigravityAccountRecord account, AntigravityEnvironmentPaths env)
    {
        var isGcp = account.IsGcpTosProbed ? account.IsGcpTos : AntigravityOAuthService.IsGcpEnterpriseClient(account.OAuthClientKey) || account.IsGcpTos;
        var payload = BuildKeyringPayloadJson(account);
        var keyringOk = WriteKeyringPayload(payload, env, out var keyringErr);
        var fallbackCount = WriteFallbackCredentialFiles(payload, env, out var fbErr);

        int dbCount = 0; string? dbErr = null;
        foreach (var db in env.GetCandidateStateDbPaths())
            if (File.Exists(db)) { if (InjectIntoStateDb(db, account, isGcp, out var e)) dbCount++; else dbErr = e; }

        var ok = keyringOk && string.IsNullOrWhiteSpace(fbErr) && fallbackCount > 0;
        var parts = new List<string>(3);
        if (keyringOk) parts.Add("系统凭据库");
        if (fallbackCount > 0) parts.Add($"桌面回退文件 ({fallbackCount})");
        if (dbCount > 0) parts.Add($"state.vscdb ({dbCount})");
        var reason = !keyringOk ? keyringErr : !string.IsNullOrWhiteSpace(fbErr) ? $"系统凭据已写入，但同步桌面回退凭据失败：{fbErr}" : dbErr;
        return new(ok, keyringOk, dbCount, 0, fallbackCount, ok ? $"已同步反重力凭据（{string.Join(" / ", parts)}）。" : $"写入反重力凭据失败：{reason ?? "未知错误"}");
    }

    public static bool InjectIntoStateDb(string dbPath, AntigravityAccountRecord account, bool isGcpTos, out string error, bool createIfMissing = false)
    {
        error = string.Empty;
        try
        {
            if (File.Exists(dbPath)) try { File.Copy(dbPath, dbPath + ".ftc.bak", true); } catch { }
            var rawExp = account.ExpiryTimestampSeconds > 10_000_000_000L ? account.ExpiryTimestampSeconds / 1000L : account.ExpiryTimestampSeconds;
            var expSec = account.HasUsableAccessTokenNow ? rawExp
                : !string.IsNullOrWhiteSpace(account.AccessToken) && rawExp > 0 ? rawExp
                : 1577836800L; // 2020-01-01T00:00:00Z -> signals client OAuth2 TokenSource to immediately refresh via refresh_token
            var oauthInfo = AntigravityProtobuf.CreateOAuthInfo(account.AccessToken, account.RefreshToken, expSec, isGcpTos, account.IdToken, account.Email);

            byte[] curTopic = [];
            if (File.Exists(dbPath) && AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.oauthToken") is { Length: > 0 } b64)
                try { curTopic = Convert.FromBase64String(b64.Trim()); } catch { }

            var cleaned = AntigravityProtobuf.RemoveUnifiedTopicEntry(AntigravityProtobuf.RemoveUnifiedTopicEntry(curTopic, AntigravityProtobuf.OAuthTokenSentinelKey), AntigravityProtobuf.AuthStateWithContextSentinelKey);
            var newTopicB64 = Convert.ToBase64String(AntigravityProtobuf.Concat(cleaned, AntigravityProtobuf.CreateUnifiedTopicEntry(AntigravityProtobuf.OAuthTokenSentinelKey, oauthInfo)));

            var validProj = AntigravityVault.NormalizeProjectId(account.ProjectId);
            var existingEmail = File.Exists(dbPath) ? AntigravityProtobuf.TryExtractEmailFromUnifiedUserStatus(AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.userStatus")) : null;
            var sameEmail = !string.IsNullOrWhiteSpace(existingEmail) && !string.IsNullOrWhiteSpace(account.Email) && existingEmail.Trim().Equals(account.Email.Trim(), StringComparison.OrdinalIgnoreCase);

            var cloudJson = JsonSerializer.Serialize(new { state = "signedIn", context = new { project = validProj ?? "", showProjectError = false, errorMessage = "" }, user = new { email = account.Email, name = account.DisplayName ?? account.Email } }, JsonRead.Compact);
            var tos = isGcpTos ? "true" : "false";
            var ops = new List<(string Key, string? Val)>
            {
                ("antigravityUnifiedStateSync.oauthToken", newTopicB64), ("cloudcode.userState", cloudJson), ("antigravityOnboarding", "true"),
                ("agy.onboarding.lastLoginUsername", account.Email), ("agy.onboarding.lastLoginIsGcpTos", tos),
                ("jetski.onboarding.lastLoginUsername", account.Email), ("jetski.onboarding.lastLoginIsGcpTos", tos),
                ("jetskiStateSync.agentManagerInitState", null)
            };

            if (!sameEmail && !string.IsNullOrWhiteSpace(account.Email))
            {
                ops.Add(("antigravityUnifiedStateSync.userStatus", AntigravityProtobuf.CreateUnifiedStateEntry(AntigravityProtobuf.UserStatusSentinelKey, AntigravityProtobuf.CreateMinimalUserStatusPayload(account.Email.Trim()))));
                ops.Add((IdeAuthSyncSecretKey, null));
            }
            ops.Add(("antigravityUnifiedStateSync.enterprisePreferences", validProj is not null ? AntigravityProtobuf.CreateUnifiedStateEntry(AntigravityProtobuf.EnterpriseGcpProjectIdKey, AntigravityProtobuf.CreateStringValuePayload(validProj)) : null));
            return AntigravitySqliteHelper.TryExecuteBatch(dbPath, ops, out error, createIfMissing);
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static AntigravityImportCandidate? ReadActiveClientCredential(AntigravityEnvironmentPaths env)
    {
        if (ReadKeyringPayload(env) is { Length: > 0 } kj && TryParseKeyringOrFileJson(kj, out var kc)) return kc;
        foreach (var p in new[] { Path.Combine(env.GeminiDir, "jetski-standalone-oauth-token"), Path.Combine(env.GeminiDir, "antigravity-cli", "antigravity-oauth-token"), Path.Combine(env.GeminiDir, "antigravity", "antigravity-oauth-token") })
            if (File.Exists(p)) { try { if (TryParseKeyringOrFileJson(AtomicIo.ReadTextShared(p), out var fc)) return fc; } catch { } }
        foreach (var db in env.GetCandidateStateDbPaths()) if (ExtractCredentialFromStateDb(db) is { } ex) return ex;
        return null;
    }

    public static List<AntigravityImportCandidate> ScanAllLocalCredentials(AntigravityEnvironmentPaths env)
    {
        var results = new List<AntigravityImportCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(AntigravityImportCandidate? c) { if (c is not null && !string.IsNullOrWhiteSpace(c.RefreshToken) && seen.Add(c.RefreshToken.Trim())) results.Add(c); }

        if (ReadKeyringPayload(env) is { Length: > 0 } kj && TryParseKeyringOrFileJson(kj, out var kc)) Add(kc);
        foreach (var p in new[] { Path.Combine(env.GeminiDir, "jetski-standalone-oauth-token"), Path.Combine(env.GeminiDir, "antigravity-cli", "antigravity-oauth-token"), Path.Combine(env.GeminiDir, "antigravity-cli", "antigravity-oauth-token.bak"), Path.Combine(env.GeminiDir, "antigravity", "antigravity-oauth-token") })
            if (File.Exists(p)) { try { if (TryParseKeyringOrFileJson(AtomicIo.ReadTextShared(p), out var c)) Add(c); } catch { } }
        foreach (var db in env.GetCandidateStateDbPaths()) Add(ExtractCredentialFromStateDb(db));

        if (!string.IsNullOrWhiteSpace(env.AntigravityToolsDir) && Path.Combine(env.AntigravityToolsDir, "accounts") is var tDir && Directory.Exists(tDir))
            foreach (var f in Directory.EnumerateFiles(tDir, "*.json", SearchOption.TopDirectoryOnly))
                try { foreach (var c in AntigravityVault.ParseBatchTokenImportInput(AtomicIo.ReadTextShared(f))) Add(c); } catch { }

        foreach (var c in CockpitToolsImporter.ScanAntigravityAccounts(!string.IsNullOrWhiteSpace(env.IsolatedRoot) ? Path.Combine(env.IsolatedRoot, ".cockpit_tools") : null, out _, out _, out _))
            Add(c);
        return results;
    }

    public static AntigravityImportCandidate? ExtractCredentialFromStateDb(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return null;
        try
        {
            var ex = AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.oauthToken") is { Length: > 0 } u ? AntigravityProtobuf.TryExtractOAuthFromUnifiedTopic(u) : null;
            ex ??= AntigravitySqliteHelper.TryReadItem(dbPath, "jetskiStateSync.agentManagerInitState") is { Length: > 0 } leg ? AntigravityProtobuf.TryExtractOAuthFromLegacyAgentInitState(leg) : null;
            if (ex is null || string.IsNullOrWhiteSpace(ex.RefreshToken)) return null;

            var email = ex.Email ?? AntigravitySqliteHelper.TryReadItem(dbPath, "agy.onboarding.lastLoginUsername") ?? AntigravitySqliteHelper.TryReadItem(dbPath, "jetski.onboarding.lastLoginUsername");
            if (string.IsNullOrWhiteSpace(email) && AntigravitySqliteHelper.TryReadItem(dbPath, "cloudcode.userState") is { Length: > 0 } cs)
                try { using var doc = JsonDocument.Parse(cs); if (doc.RootElement.TryGetProperty("user", out var uo)) email = JsonRead.Str(uo, "email"); } catch { }
            return new(ex.RefreshToken, string.IsNullOrWhiteSpace(email) ? null : email.Trim(), ex.AccessToken, ex.ExpirySeconds, ex.IdToken, ex.ProjectId, IsGcpTos: ex.IsGcpTos);
        }
        catch { return null; }
    }

    internal static string BuildKeyringPayloadJson(AntigravityAccountRecord a)
    {
        var rawExp = a.ExpiryTimestampSeconds > 10_000_000_000L ? a.ExpiryTimestampSeconds / 1000L : a.ExpiryTimestampSeconds;
        var expSec = a.HasUsableAccessTokenNow ? rawExp
            : !string.IsNullOrWhiteSpace(a.AccessToken) && rawExp > 0 ? rawExp
            : 1577836800L; // Explicitly expired when access_token is stale/empty so Antigravity refreshes via refresh_token immediately
        var expStr = DateTimeOffset.FromUnixTimeSeconds(expSec).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

        string Build(bool withId)
        {
            var obj = new Dictionary<string, object?> { ["token"] = new Dictionary<string, object?> { ["access_token"] = a.AccessToken, ["token_type"] = "Bearer", ["refresh_token"] = a.RefreshToken, ["expiry"] = expStr }, ["auth_method"] = "consumer" };
            if (!string.IsNullOrWhiteSpace(a.Email)) obj["id_token_email"] = a.Email.Trim();
            if (withId && !string.IsNullOrWhiteSpace(a.IdToken)) obj["id_token"] = a.IdToken.Trim();
            return JsonSerializer.Serialize(obj, JsonRead.Compact);
        }

        var full = Build(true);
        return Encoding.UTF8.GetByteCount(full) <= WindowsMaxCredentialBlobBytes ? full : Build(false);
    }

    internal static bool TryParseKeyringOrFileJson(string json, out AntigravityImportCandidate candidate)
    {
        candidate = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var tok = root.TryGetProperty("token", out var te) && te.ValueKind == JsonValueKind.Object ? te : root;
            var rt = JsonRead.Str(tok, "refresh_token") ?? JsonRead.Str(root, "refresh_token");
            if (string.IsNullOrWhiteSpace(rt)) return false;

            var at = JsonRead.Str(tok, "access_token") ?? JsonRead.Str(root, "access_token");
            var email = JsonRead.Str(root, "id_token_email", "email");
            var idTok = JsonRead.Str(root, "id_token") ?? JsonRead.Str(tok, "id_token");
            var proj = AntigravityVault.NormalizeProjectId(JsonRead.Str(root, "project_id") ?? JsonRead.Str(tok, "project_id"));
            var exp = JsonRead.UnixSeconds(tok, "expiry", "expiry_date");
            candidate = new(rt.Trim(), email?.Trim(), at?.Trim(), exp, idTok?.Trim(), proj?.Trim());
            return true;
        }
        catch { return false; }
    }

    private static bool WriteKeyringPayload(string payloadJson, AntigravityEnvironmentPaths env, out string? error)
    {
        error = null;
        if (!env.UseRealWindowsKeyring)
        {
            try { AtomicIo.WriteText(env.MockKeyringFilePath, payloadJson); return true; }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        var bytes = Encoding.UTF8.GetBytes(payloadJson);
        if (bytes.Length > WindowsMaxCredentialBlobBytes) { error = $"反重力系统凭据大小超出 Windows Credential Manager 上限（{bytes.Length} > {WindowsMaxCredentialBlobBytes} 字节）"; return false; }

        IntPtr tp = IntPtr.Zero, up = IntPtr.Zero, bp = IntPtr.Zero;
        try
        {
            tp = Marshal.StringToCoTaskMemUni(KeyringTarget); up = Marshal.StringToCoTaskMemUni(KeyringUser);
            bp = Marshal.AllocCoTaskMem(bytes.Length); Marshal.Copy(bytes, 0, bp, bytes.Length);
            var cred = new NativeCredential { Type = CredGeneric, TargetName = tp, CredentialBlobSize = (uint)bytes.Length, CredentialBlob = bp, Persist = CredPersistLocal, UserName = up };
            if (!CredWriteW(ref cred, 0))
            {
                var w = Marshal.GetLastWin32Error();
                error = w == 8 ? "Windows Credential Manager 容量不足 (Win32=8)，请清理系统凭据后重试" : $"Windows CredWriteW 失败 (Win32={w})";
                return false;
            }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
        finally { if (tp != IntPtr.Zero) Marshal.FreeCoTaskMem(tp); if (up != IntPtr.Zero) Marshal.FreeCoTaskMem(up); if (bp != IntPtr.Zero) Marshal.FreeCoTaskMem(bp); }
    }

    private static string? ReadKeyringPayload(AntigravityEnvironmentPaths env)
    {
        if (!env.UseRealWindowsKeyring) return File.Exists(env.MockKeyringFilePath) ? AtomicIo.ReadTextShared(env.MockKeyringFilePath) : null;
        if (!CredReadW(KeyringTarget, CredGeneric, 0, out var ptr) || ptr == IntPtr.Zero) return null;
        try
        {
            var c = Marshal.PtrToStructure<NativeCredential>(ptr);
            if (c.CredentialBlob == IntPtr.Zero || c.CredentialBlobSize == 0) return null;
            var buf = new byte[c.CredentialBlobSize]; Marshal.Copy(c.CredentialBlob, buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf);
        }
        catch { return null; }
        finally { CredFree(ptr); }
    }

    private static int WriteFallbackCredentialFiles(string payloadJson, AntigravityEnvironmentPaths env, out string? error)
    {
        error = null; var count = 0;
        try
        {
            AtomicIo.WriteText(Path.Combine(env.GeminiDir, "jetski-standalone-oauth-token"), payloadJson); count++;
            var cliDir = Path.Combine(env.GeminiDir, "antigravity-cli");
            if (Directory.Exists(cliDir)) { AtomicIo.WriteText(Path.Combine(cliDir, "antigravity-oauth-token"), payloadJson); count++; }
            var hubDir = Path.Combine(env.GeminiDir, "antigravity");
            var hubFile = Path.Combine(hubDir, "antigravity-oauth-token");
            if (File.Exists(hubFile) || (!env.UseRealWindowsKeyring && Directory.Exists(hubDir))) { AtomicIo.WriteText(hubFile, payloadJson); count++; }
        }
        catch (Exception ex) { error = ex.Message; }
        return count;
    }
}
