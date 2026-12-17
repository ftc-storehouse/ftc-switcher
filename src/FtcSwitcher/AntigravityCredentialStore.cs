using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredFree")] private static extern void CredFree(IntPtr buf);

    public static AntigravityCredentialApplyResult ApplyAccountCredentials(AntigravityAccountRecord account, AntigravityEnvironmentPaths env)
    {
        var isGcp = account.IsGcpTosProbed ? account.IsGcpTos : AntigravityOAuthService.IsGcpEnterpriseClient(account.OAuthClientKey) || account.IsGcpTos;
        var payload = BuildKeyringPayloadJson(account);
        if (!WriteKeyringPayload(payload, env, out var keyringErr))
            return new(false, false, 0, 0, 0, $"写入反重力系统凭据失败：{keyringErr}");
        var fallbackCount = WriteFallbackCredentialFiles(payload, env, out var fbErr);

        int dbCount = 0; string? dbErr = null;
        foreach (var db in env.GetCandidateStateDbPaths())
            if (File.Exists(db)) { if (InjectIntoStateDb(db, account, isGcp, out var e)) dbCount++; else dbErr = e; }

        var storageCount = 0;
        string? storageError = null;
        foreach (var path in env.GetCandidateAppStoragePaths().Where(File.Exists))
        {
            try
            {
                var data = JsonNode.Parse(AtomicIo.ReadTextShared(path))?.AsObject()
                    ?? throw new JsonException("无法解析登录设置");
                bool changed = false;
                foreach (var prefix in new[] { "agy", "jetski" })
                {
                    string key = $"{prefix}.onboarding.lastLoginUsername";
                    if (!data.ContainsKey(key) && !data.ContainsKey($"{prefix}.onboarding.lastLoginIsGcpTos")) continue;
                    data[key] = account.Email.Trim();
                    data[$"{prefix}.onboarding.lastLoginIsGcpTos"] = isGcp ? "true" : "false";
                    changed = true;
                }
                if (changed)
                {
                    AtomicIo.WriteText(path, data.ToJsonString(JsonRead.Indented));
                    storageCount++;
                }
            }
            catch (Exception ex) { storageError = $"同步 app_storage.json 失败：{ex.Message}"; }
        }

        var error = fbErr ?? dbErr ?? storageError;
        var ok = error is null && fallbackCount > 0;
        return new(ok, true, dbCount, storageCount, fallbackCount,
            ok ? "已同步反重力凭据。" : $"反重力凭据未完全同步：{error ?? "未写入回退文件"}");
    }

    internal static string? VerifySwitchedAccount(AntigravityAccountRecord account, AntigravityEnvironmentPaths env, bool afterRestart)
    {
        // A fallback file can still contain our write after the actual client has
        // rejected the session and cleared the system credential.
        if (ReadKeyringPayload(env) is not { Length: > 0 } raw || !TryParseKeyringOrFileJson(raw, out var applied))
            return "客户端没有保留系统登录凭据，请重新授权目标账号。";
        if (applied.RefreshToken != account.RefreshToken ||
            (!string.IsNullOrEmpty(applied.Email) && !string.Equals(applied.Email, account.Email, StringComparison.OrdinalIgnoreCase)))
            return "系统凭据与目标账号不一致，请检查是否有其他工具同时在切换账号。";
        if (!afterRestart && account.HasUsableAccessTokenNow && applied.AccessToken != account.AccessToken)
            return "未能核对目标账号的访问令牌。";
        if (afterRestart && (string.IsNullOrWhiteSpace(applied.AccessToken) ||
            applied.ExpiryTimestampSeconds.GetValueOrDefault() <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            return "客户端重启后未取得有效访问令牌，请重新授权。";

        foreach (var path in env.GetCandidateAppStoragePaths().Where(File.Exists))
        {
            try
            {
                using var doc = JsonDocument.Parse(AtomicIo.ReadTextShared(path));
                foreach (var key in new[] { "agy.onboarding.lastLoginUsername", "jetski.onboarding.lastLoginUsername" })
                    if (doc.RootElement.TryGetProperty(key, out var email)
                        && !string.Equals(email.GetString()?.Trim(), account.Email.Trim(), StringComparison.OrdinalIgnoreCase))
                        return "客户端登录邮箱与目标账号不一致，请检查是否有其他切号工具覆盖登录状态。";
            }
            catch (Exception ex) { return $"无法核对客户端登录设置：{ex.Message}"; }
        }
        return null;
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
            var obj = new Dictionary<string, object?> { ["token"] = new Dictionary<string, object?> { ["access_token"] = a.AccessToken, ["token_type"] = "Bearer", ["refresh_token"] = a.RefreshToken, ["expiry"] = expStr }, ["auth_method"] = a.IsGcpTos || (!a.IsGcpTosProbed && AntigravityOAuthService.IsGcpEnterpriseClient(a.OAuthClientKey)) ? "enterprise" : "consumer" };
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
        var code = WriteWindowsCredential(KeyringTarget, Encoding.UTF8.GetBytes(payloadJson));
        error = DescribeCredentialError(code);
        return code == 0;
    }

    internal const int NoLogonSession = 1312;

    internal static string? DescribeCredentialError(int code) => code switch
    {
        0 => null,
        NoLogonSession => "当前 Windows 登录会话无法访问凭据库（1312）。请退出 FTC Switcher，用普通桌面模式重新打开。",
        8 => "Windows 凭据库内存不足（Win32=8）。",
        1784 => "凭据超过 Windows 的 2560 字节限制。",
        13 => "无法核对 Windows 凭据库写入结果。",
        _ => $"Windows 凭据库操作失败（Win32={code}）。"
    };

    internal static int CheckDesktopKeyring(string stage, int size = 564)
    {
        var code = ProbeWindowsCredentialStore(size);
        try
        {
            // Keep just the latest outcome. No credential data, account identifiers or paths.
            var result = new { checkedUtc = DateTime.UtcNow, pid = Environment.ProcessId, stage,
                elevated = StartupElevationService.IsCurrentProcessElevated(), win32 = code };
            AtomicIo.WriteText(Path.Combine(SwitcherSettings.GetAppDataRoot(), "cache", "keyring-check.json"),
                JsonSerializer.Serialize(result));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return code;
    }

    // Use a random target and synthetic bytes only. Reading a fallback file, or
    // checking the Windows session ID, does not establish CredWrite access.
    internal static int ProbeWindowsCredentialStore(int size = 564)
    {
        if (size <= 0 || size > WindowsMaxCredentialBlobBytes) return 1784;
        var target = $"FtcSwitcher:probe:{Guid.NewGuid():N}";
        var sample = new string('x', size);
        var code = WriteWindowsCredential(target, Encoding.ASCII.GetBytes(sample));
        if (code != 0) return code;
        try
        {
            if (ReadWindowsCredential(target, out code) != sample && code == 0) code = 13;
        }
        finally
        {
            if (!CredDeleteW(target, CredGeneric, 0) && code == 0) code = Marshal.GetLastWin32Error();
        }
        return code;
    }

    private static int WriteWindowsCredential(string target, byte[] bytes)
    {
        if (bytes.Length > WindowsMaxCredentialBlobBytes) return 1784;
        IntPtr tp = IntPtr.Zero, up = IntPtr.Zero, bp = IntPtr.Zero;
        try
        {
            tp = Marshal.StringToCoTaskMemUni(target); up = Marshal.StringToCoTaskMemUni(KeyringUser);
            bp = Marshal.AllocCoTaskMem(bytes.Length); Marshal.Copy(bytes, 0, bp, bytes.Length);
            var cred = new NativeCredential { Type = CredGeneric, TargetName = tp, CredentialBlobSize = (uint)bytes.Length, CredentialBlob = bp, Persist = CredPersistLocal, UserName = up };
            return CredWriteW(ref cred, 0) ? 0 : Marshal.GetLastWin32Error();
        }
        finally
        {
            if (tp != IntPtr.Zero) Marshal.FreeCoTaskMem(tp);
            if (up != IntPtr.Zero) Marshal.FreeCoTaskMem(up);
            if (bp != IntPtr.Zero) Marshal.FreeCoTaskMem(bp);
        }
    }

    private static string? ReadKeyringPayload(AntigravityEnvironmentPaths env)
    {
        if (!env.UseRealWindowsKeyring) return File.Exists(env.MockKeyringFilePath) ? AtomicIo.ReadTextShared(env.MockKeyringFilePath) : null;
        return ReadWindowsCredential(KeyringTarget, out _);
    }

    private static string? ReadWindowsCredential(string target, out int error)
    {
        error = 0;
        if (!CredReadW(target, CredGeneric, 0, out var ptr))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var c = Marshal.PtrToStructure<NativeCredential>(ptr);
            if (c.CredentialBlob == IntPtr.Zero || c.CredentialBlobSize == 0) return null;
            return Marshal.PtrToStringUTF8(c.CredentialBlob, checked((int)c.CredentialBlobSize));
        }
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
