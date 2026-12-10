using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

/// <summary>
/// Environment path resolution for Antigravity storage targets.
/// When <see cref="IsolatedRoot"/> is set (tests / CLI `--ag-home`), all file and mock-keyring
/// reads/writes remain strictly inside the isolated root and never touch the host Windows Keyring,
/// `%APPDATA%\Antigravity`, or `%USERPROFILE%\.gemini`.
/// </summary>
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
            IsolatedRoot = null;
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

internal sealed record AntigravityCredentialApplyResult(
    bool Success,
    bool KeyringWritten,
    int StateDbUpdatedCount,
    int AppStorageUpdatedCount,
    int FallbackFilesWrittenCount,
    string Message);

internal static class AntigravityCredentialStore
{
    private const string WindowsKeyringTarget = "gemini:antigravity";
    private const string WindowsKeyringUser = "antigravity";
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    internal const int WindowsMaxCredentialBlobBytes = 5 * 512;
    private const int Win32ErrorNotEnoughMemory = 8;
    internal const string IdeAuthSyncSecretKey =
        "secret://{\"extensionId\":\"google.google-antigravity\",\"key\":\"antigravity.authSync\"}";

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime
    {
        public uint DwLowDateTime;
        public uint DwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public NativeFileTime LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(ref NativeCredential userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr buffer);

    public static AntigravityCredentialApplyResult ApplyAccountCredentials(
        AntigravityAccountRecord account,
        AntigravityEnvironmentPaths env)
    {
        var isGcpTos = ResolveEffectiveGcpTos(account);
        var payloadJson = BuildKeyringPayloadJson(account);

        // 1. Write Windows Credential Manager (`gemini:antigravity`) or isolated mock keyring in-place
        var keyringOk = WriteKeyringPayload(payloadJson, env, out var keyringError);

        // 2. Write desktop fallback & optional initialized CLI token files under `~/.gemini`
        // (matching Cockpit antigravity_credential.rs: never overwrite Gemini CLI's oauth_creds.json,
        // and never report a partial sync as success if the standalone fallback write fails).
        var fallbackCount = WriteFallbackCredentialFiles(payloadJson, env, out var fallbackError);

        // 3. Do NOT touch Electron `app_storage.json` during account switching (matching Cockpit):
        // `app_storage.json` stores UI/pane/layout/theme preferences and is owned by Antigravity itself.
        const int appStorageCount = 0;

        // 4. Inject into any existing `state.vscdb` (Antigravity IDE / Classic < 2.0 only)
        var dbUpdatedCount = 0;
        string? lastDbError = null;
        foreach (var dbPath in env.GetCandidateStateDbPaths())
        {
            if (!File.Exists(dbPath))
            {
                continue;
            }

            if (InjectIntoStateDb(dbPath, account, isGcpTos, out var dbErr))
            {
                dbUpdatedCount++;
            }
            else
            {
                lastDbError = dbErr;
            }
        }

        // Match Cockpit: primary keyring AND jetski-standalone fallback must both succeed.
        var succeeded = keyringOk && string.IsNullOrWhiteSpace(fallbackError) && fallbackCount > 0;
        var summaryParts = new List<string>(3);
        if (keyringOk) summaryParts.Add("系统凭据库");
        if (fallbackCount > 0) summaryParts.Add($"桌面回退文件 ({fallbackCount})");
        if (dbUpdatedCount > 0) summaryParts.Add($"state.vscdb ({dbUpdatedCount})");

        var errorReason = !keyringOk
            ? keyringError
            : !string.IsNullOrWhiteSpace(fallbackError)
                ? $"系统凭据已写入，但同步桌面回退凭据失败：{fallbackError}"
                : lastDbError;

        var message = succeeded
            ? $"已同步反重力凭据（{string.Join(" / ", summaryParts)}）。"
            : $"写入反重力凭据失败：{errorReason ?? "未知错误"}";

        return new AntigravityCredentialApplyResult(
            succeeded,
            keyringOk,
            dbUpdatedCount,
            appStorageCount,
            fallbackCount,
            message);
    }

    public static bool InjectIntoStateDb(
        string dbPath,
        AntigravityAccountRecord account,
        bool isGcpTos,
        out string error,
        bool createIfMissing = false)
    {
        error = string.Empty;
        try
        {
            if (File.Exists(dbPath))
            {
                try { File.Copy(dbPath, dbPath + ".ftc.bak", overwrite: true); } catch { }
            }

            var expirySec = account.ExpiryTimestampSeconds > 10_000_000_000L
                ? account.ExpiryTimestampSeconds / 1000L
                : (account.ExpiryTimestampSeconds > 0
                    ? account.ExpiryTimestampSeconds
                    : DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
            var expiryMs = expirySec * 1000L;

            var oauthInfoBytes = AntigravityProtobuf.CreateOAuthInfo(
                account.AccessToken,
                account.RefreshToken,
                expirySec,
                isGcpTos,
                account.IdToken,
                account.Email);

            var currentTopicB64 = File.Exists(dbPath)
                ? AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.oauthToken")
                : null;
            byte[] currentTopic = [];
            if (!string.IsNullOrWhiteSpace(currentTopicB64))
            {
                try { currentTopic = Convert.FromBase64String(currentTopicB64.Trim()); } catch { currentTopic = []; }
            }

            var cleanedTopic = AntigravityProtobuf.RemoveUnifiedTopicEntry(currentTopic, AntigravityProtobuf.OAuthTokenSentinelKey);
            cleanedTopic = AntigravityProtobuf.RemoveUnifiedTopicEntry(cleanedTopic, AntigravityProtobuf.AuthStateWithContextSentinelKey);

            // Match Cockpit db.rs: inject oauthTokenInfoSentinelKey only (strip stale authStateWithContextSentinelKey).
            var oauthEntry = AntigravityProtobuf.CreateUnifiedTopicEntry(
                AntigravityProtobuf.OAuthTokenSentinelKey,
                oauthInfoBytes);

            var newTopic = AntigravityProtobuf.Concat(cleanedTopic, oauthEntry);
            var newTopicB64 = Convert.ToBase64String(newTopic);

            var validProjectId = AntigravityVault.NormalizeProjectId(account.ProjectId);
            var existingUserStatusB64 = File.Exists(dbPath)
                ? AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.userStatus")
                : null;
            var existingUserEmail = AntigravityProtobuf.TryExtractEmailFromUnifiedUserStatus(existingUserStatusB64);
            var sameEmailUserStatus = !string.IsNullOrWhiteSpace(existingUserEmail)
                && !string.IsNullOrWhiteSpace(account.Email)
                && string.Equals(existingUserEmail.Trim(), account.Email.Trim(), StringComparison.OrdinalIgnoreCase);

            var cloudCodeStateJson = JsonSerializer.Serialize(new
            {
                state = "signedIn",
                context = new
                {
                    project = validProjectId ?? string.Empty,
                    showProjectError = false,
                    errorMessage = string.Empty
                },
                user = new
                {
                    email = account.Email,
                    name = account.DisplayName ?? account.Email
                }
            }, CompactJsonOptions);

            var tosStr = isGcpTos ? "true" : "false";
            var ops = new List<(string Key, string? Value)>
            {
                ("antigravityUnifiedStateSync.oauthToken", newTopicB64),
                ("cloudcode.userState", cloudCodeStateJson),
                ("antigravityOnboarding", "true"),
                ("agy.onboarding.lastLoginUsername", account.Email),
                ("agy.onboarding.lastLoginIsGcpTos", tosStr),
                ("jetski.onboarding.lastLoginUsername", account.Email),
                ("jetski.onboarding.lastLoginIsGcpTos", tosStr),
                ("jetskiStateSync.agentManagerInitState", null) // Remove stale legacy state
            };

            // Preserve existing userStatus cache when switching/re-applying the same email; rebuild otherwise.
            if (!sameEmailUserStatus && !string.IsNullOrWhiteSpace(account.Email))
            {
                var userStatusPayload = AntigravityProtobuf.CreateMinimalUserStatusPayload(account.Email.Trim());
                var userStatusB64 = AntigravityProtobuf.CreateUnifiedStateEntry(AntigravityProtobuf.UserStatusSentinelKey, userStatusPayload);
                ops.Add(("antigravityUnifiedStateSync.userStatus", userStatusB64));
                ops.Add((IdeAuthSyncSecretKey, null)); // Clear stale IDE authSync notification for previous account
            }

            if (validProjectId is not null)
            {
                var entPayload = AntigravityProtobuf.CreateStringValuePayload(validProjectId);
                var entB64 = AntigravityProtobuf.CreateUnifiedStateEntry(AntigravityProtobuf.EnterpriseGcpProjectIdKey, entPayload);
                ops.Add(("antigravityUnifiedStateSync.enterprisePreferences", entB64));
            }
            else
            {
                ops.Add(("antigravityUnifiedStateSync.enterprisePreferences", null));
            }

            return AntigravitySqliteHelper.TryExecuteBatch(dbPath, ops, out error, createIfMissing);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static AntigravityImportCandidate? ReadActiveClientCredential(AntigravityEnvironmentPaths env)
    {
        // 1. Primary source for Antigravity 2.0 & agy CLI: Windows Credential Manager (`gemini:antigravity`)
        var keyringJson = ReadKeyringPayload(env);
        if (!string.IsNullOrWhiteSpace(keyringJson)
            && TryParseKeyringOrFileJson(keyringJson, out var keyringCandidate))
        {
            return keyringCandidate;
        }

        // 2. Fallback token files under `~/.gemini` (prioritize jetski-standalone-oauth-token matching Cockpit)
        foreach (var candidatePath in new[]
        {
            Path.Combine(env.GeminiDir, "jetski-standalone-oauth-token"),
            Path.Combine(env.GeminiDir, "antigravity-cli", "antigravity-oauth-token"),
            Path.Combine(env.GeminiDir, "antigravity", "antigravity-oauth-token")
        })
        {
            if (File.Exists(candidatePath))
            {
                try
                {
                    var text = File.ReadAllText(candidatePath, Encoding.UTF8);
                    if (TryParseKeyringOrFileJson(text, out var fileCandidate))
                    {
                        return fileCandidate;
                    }
                }
                catch
                {
                }
            }
        }

        // 3. Antigravity IDE / Classic `state.vscdb`
        foreach (var dbPath in env.GetCandidateStateDbPaths())
        {
            var extracted = ExtractCredentialFromStateDb(dbPath);
            if (extracted is not null)
            {
                return extracted;
            }
        }

        return null;
    }

    public static List<AntigravityImportCandidate> ScanAllLocalCredentials(AntigravityEnvironmentPaths env)
    {
        var results = new List<AntigravityImportCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(AntigravityImportCandidate? c)
        {
            if (c is not null
                && !string.IsNullOrWhiteSpace(c.RefreshToken)
                && seen.Add(c.RefreshToken.Trim()))
            {
                results.Add(c);
            }
        }

        // 1. Windows Credential Manager
        var keyringJson = ReadKeyringPayload(env);
        if (!string.IsNullOrWhiteSpace(keyringJson)
            && TryParseKeyringOrFileJson(keyringJson, out var keyringCandidate))
        {
            TryAdd(keyringCandidate);
        }

        // 2. Local `.gemini` Antigravity token files (exclude Gemini CLI's separate oauth_creds.json)
        foreach (var candidatePath in new[]
        {
            Path.Combine(env.GeminiDir, "jetski-standalone-oauth-token"),
            Path.Combine(env.GeminiDir, "antigravity-cli", "antigravity-oauth-token"),
            Path.Combine(env.GeminiDir, "antigravity-cli", "antigravity-oauth-token.bak"),
            Path.Combine(env.GeminiDir, "antigravity", "antigravity-oauth-token")
        })
        {
            if (!File.Exists(candidatePath))
            {
                continue;
            }

            try
            {
                var content = File.ReadAllText(candidatePath, Encoding.UTF8);
                if (TryParseKeyringOrFileJson(content, out var parsed))
                {
                    TryAdd(parsed);
                }
            }
            catch
            {
            }
        }

        // 3. Antigravity & Antigravity IDE `state.vscdb`
        foreach (var dbPath in env.GetCandidateStateDbPaths())
        {
            TryAdd(ExtractCredentialFromStateDb(dbPath));
        }

        // 4. Existing Antigravity Tools (`~/.antigravity_tools/accounts/*.json`)
        if (!string.IsNullOrWhiteSpace(env.AntigravityToolsDir))
        {
            var toolsAccountsDir = Path.Combine(env.AntigravityToolsDir, "accounts");
            if (Directory.Exists(toolsAccountsDir))
            {
                foreach (var jsonFile in Directory.EnumerateFiles(toolsAccountsDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var text = File.ReadAllText(jsonFile, Encoding.UTF8);
                        foreach (var c in AntigravityVault.ParseBatchTokenImportInput(text))
                        {
                            TryAdd(c);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        // 5. Cockpit Tools (`~/.cockpit_tools/accounts/*.json` & legacy `~/.antigravity_cockpit`)
        var cockpitOverride = !string.IsNullOrWhiteSpace(env.IsolatedRoot)
            ? Path.Combine(env.IsolatedRoot, ".cockpit_tools")
            : null;
        foreach (var c in CockpitToolsImporter.ScanAntigravityAccounts(cockpitOverride, out _, out _, out _))
        {
            TryAdd(c);
        }

        return results;
    }

    public static AntigravityImportCandidate? ExtractCredentialFromStateDb(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return null;
        }

        try
        {
            var unifiedB64 = AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.oauthToken");
            AntigravityExtractedOAuth? extracted = null;
            if (!string.IsNullOrWhiteSpace(unifiedB64))
            {
                extracted = AntigravityProtobuf.TryExtractOAuthFromUnifiedTopic(unifiedB64);
            }

            if (extracted is null)
            {
                var legacyB64 = AntigravitySqliteHelper.TryReadItem(dbPath, "jetskiStateSync.agentManagerInitState");
                if (!string.IsNullOrWhiteSpace(legacyB64))
                {
                    extracted = AntigravityProtobuf.TryExtractOAuthFromLegacyAgentInitState(legacyB64);
                }
            }

            if (extracted is null || string.IsNullOrWhiteSpace(extracted.RefreshToken))
            {
                return null;
            }

            var email = extracted.Email;
            if (string.IsNullOrWhiteSpace(email))
            {
                email = AntigravitySqliteHelper.TryReadItem(dbPath, "agy.onboarding.lastLoginUsername")
                    ?? AntigravitySqliteHelper.TryReadItem(dbPath, "jetski.onboarding.lastLoginUsername");
            }

            if (string.IsNullOrWhiteSpace(email))
            {
                var cloudState = AntigravitySqliteHelper.TryReadItem(dbPath, "cloudcode.userState");
                if (!string.IsNullOrWhiteSpace(cloudState))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(cloudState);
                        if (doc.RootElement.TryGetProperty("user", out var u)
                            && u.TryGetProperty("email", out var em)
                            && em.ValueKind == JsonValueKind.String)
                        {
                            email = em.GetString();
                        }
                    }
                    catch
                    {
                    }
                }
            }

            return new AntigravityImportCandidate(
                RefreshToken: extracted.RefreshToken,
                Email: string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
                AccessToken: extracted.AccessToken,
                ExpiryTimestampSeconds: extracted.ExpirySeconds,
                IdToken: extracted.IdToken,
                ProjectId: extracted.ProjectId,
                IsGcpTos: extracted.IsGcpTos);
        }
        catch
        {
            return null;
        }
    }

    internal static string BuildKeyringPayloadJson(AntigravityAccountRecord account)
    {
        var expirySec = account.ExpiryTimestampSeconds > 10_000_000_000L
            ? account.ExpiryTimestampSeconds / 1000L
            : (account.ExpiryTimestampSeconds > 0
                ? account.ExpiryTimestampSeconds
                : DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        var expiryStr = DateTimeOffset.FromUnixTimeSeconds(expirySec)
            .UtcDateTime
            .ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

        string SerializePayload(bool includeIdToken)
        {
            var obj = new Dictionary<string, object?>
            {
                ["token"] = new Dictionary<string, object?>
                {
                    ["access_token"] = account.AccessToken,
                    ["token_type"] = "Bearer",
                    ["refresh_token"] = account.RefreshToken,
                    ["expiry"] = expiryStr
                },
                ["auth_method"] = "consumer"
            };

            if (!string.IsNullOrWhiteSpace(account.Email))
            {
                obj["id_token_email"] = account.Email.Trim();
            }

            if (includeIdToken && !string.IsNullOrWhiteSpace(account.IdToken))
            {
                obj["id_token"] = account.IdToken.Trim();
            }

            return JsonSerializer.Serialize(obj, CompactJsonOptions);
        }

        // Match Cockpit Windows Credential Manager 2560-byte blob limit:
        // include id_token when it fits, otherwise omit id_token automatically so CredWriteW never overflows.
        var withIdToken = SerializePayload(includeIdToken: true);
        if (Encoding.UTF8.GetByteCount(withIdToken) <= WindowsMaxCredentialBlobBytes)
        {
            return withIdToken;
        }

        return SerializePayload(includeIdToken: false);
    }

    internal static bool TryParseKeyringOrFileJson(string json, out AntigravityImportCandidate candidate)
    {
        candidate = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var tokenObj = root.TryGetProperty("token", out var tEl) && tEl.ValueKind == JsonValueKind.Object
                ? tEl
                : root;

            var refreshToken = ReadString(tokenObj, "refresh_token") ?? ReadString(root, "refresh_token");
            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                return false;
            }

            var accessToken = ReadString(tokenObj, "access_token") ?? ReadString(root, "access_token");
            var email = ReadString(root, "id_token_email") ?? ReadString(root, "email");
            var idToken = ReadString(root, "id_token") ?? ReadString(tokenObj, "id_token");
            var projectId = AntigravityVault.NormalizeProjectId(
                ReadString(root, "project_id") ?? ReadString(tokenObj, "project_id"));

            long? expirySec = null;
            var expiryStr = ReadString(tokenObj, "expiry");
            if (!string.IsNullOrWhiteSpace(expiryStr)
                && DateTimeOffset.TryParse(expiryStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            {
                expirySec = dto.ToUnixTimeSeconds();
            }
            else if (tokenObj.TryGetProperty("expiry_date", out var edEl) && edEl.TryGetInt64(out var edMs))
            {
                expirySec = edMs > 10_000_000_000L ? edMs / 1000L : edMs;
            }

            candidate = new AntigravityImportCandidate(
                RefreshToken: refreshToken.Trim(),
                Email: string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
                AccessToken: string.IsNullOrWhiteSpace(accessToken) ? null : accessToken.Trim(),
                ExpiryTimestampSeconds: expirySec,
                IdToken: string.IsNullOrWhiteSpace(idToken) ? null : idToken.Trim(),
                ProjectId: string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool WriteKeyringPayload(string payloadJson, AntigravityEnvironmentPaths env, out string? error)
    {
        error = null;
        if (!env.UseRealWindowsKeyring)
        {
            try
            {
                var dir = Path.GetDirectoryName(env.MockKeyringFilePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(env.MockKeyringFilePath, payloadJson, new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        var secretBytes = Encoding.UTF8.GetBytes(payloadJson);
        if (secretBytes.Length > WindowsMaxCredentialBlobBytes)
        {
            error = $"反重力系统凭据大小超出 Windows Credential Manager 上限（{secretBytes.Length} > {WindowsMaxCredentialBlobBytes} 字节）";
            return false;
        }

        var targetPtr = IntPtr.Zero;
        var userPtr = IntPtr.Zero;
        var blobPtr = IntPtr.Zero;
        try
        {
            targetPtr = Marshal.StringToCoTaskMemUni(WindowsKeyringTarget);
            userPtr = Marshal.StringToCoTaskMemUni(WindowsKeyringUser);
            blobPtr = Marshal.AllocCoTaskMem(secretBytes.Length);
            Marshal.Copy(secretBytes, 0, blobPtr, secretBytes.Length);

            var cred = new NativeCredential
            {
                Flags = 0,
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                Comment = IntPtr.Zero,
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                TargetAlias = IntPtr.Zero,
                UserName = userPtr
            };

            // Match Cockpit: CredWriteW atomically replaces an existing generic credential in-place (no CredDeleteW gap).
            if (!CredWriteW(ref cred, 0))
            {
                var win32 = Marshal.GetLastWin32Error();
                error = win32 == Win32ErrorNotEnoughMemory
                    ? "Windows Credential Manager 容量不足 (Win32=8)，请清理系统凭据后重试"
                    : $"Windows CredWriteW 失败 (Win32={win32})";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (targetPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(targetPtr);
            if (userPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(userPtr);
            if (blobPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(blobPtr);
        }
    }

    private static string? ReadKeyringPayload(AntigravityEnvironmentPaths env)
    {
        if (!env.UseRealWindowsKeyring)
        {
            return File.Exists(env.MockKeyringFilePath)
                ? File.ReadAllText(env.MockKeyringFilePath, Encoding.UTF8)
                : null;
        }

        if (!CredReadW(WindowsKeyringTarget, CredTypeGeneric, 0, out var credPtr) || credPtr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var cred = Marshal.PtrToStructure<NativeCredential>(credPtr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0)
            {
                return null;
            }

            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    private static int WriteFallbackCredentialFiles(
        string payloadJson,
        AntigravityEnvironmentPaths env,
        out string? error)
    {
        error = null;
        var count = 0;
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            Directory.CreateDirectory(env.GeminiDir);

            // 1. Standalone Desktop language_server fallback (always synced atomically with the exact same payload as Keyring)
            var standalonePath = Path.Combine(env.GeminiDir, "jetski-standalone-oauth-token");
            AtomicWriteText(standalonePath, payloadJson, utf8NoBom);
            count++;

            // 2. Antigravity CLI (`agy`) session file (sync only if ~/.gemini/antigravity-cli is already initialized)
            var cliDir = Path.Combine(env.GeminiDir, "antigravity-cli");
            if (Directory.Exists(cliDir))
            {
                AtomicWriteText(Path.Combine(cliDir, "antigravity-oauth-token"), payloadJson, utf8NoBom);
                count++;
            }

            // 3. Keep legacy Hub fallback file in sync ONLY if it already exists on disk (or in isolated test dirs)
            // so stale/empty-token copies written by older FtcSwitcher builds never linger.
            var hubDir = Path.Combine(env.GeminiDir, "antigravity");
            var hubTokenPath = Path.Combine(hubDir, "antigravity-oauth-token");
            if (File.Exists(hubTokenPath) || (!env.UseRealWindowsKeyring && Directory.Exists(hubDir)))
            {
                Directory.CreateDirectory(hubDir);
                AtomicWriteText(hubTokenPath, payloadJson, utf8NoBom);
                count++;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        return count;
    }

    private static bool ResolveEffectiveGcpTos(AntigravityAccountRecord account)
    {
        if (account.IsGcpTosProbed)
        {
            return account.IsGcpTos;
        }

        if (AntigravityOAuthService.IsGcpEnterpriseClient(account.OAuthClientKey))
        {
            return true;
        }

        return account.IsGcpTos;
    }

    private static void AtomicWriteText(string path, string content, Encoding encoding)
    {
        var temp = path + ".ftc." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, content, encoding);
        File.Move(temp, path, overwrite: true);
    }

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
