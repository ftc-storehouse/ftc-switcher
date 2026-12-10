using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record SavedChatGptAccount(
    string AccountKey,
    string DisplayLabel,
    string? Email,
    string? PlanType,
    bool IsExpired,
    bool IsSelected);

internal sealed record ChatGptAccountSummary(
    bool IsLoggedIn,
    bool IsExpired,
    string? Email,
    string? PlanType,
    bool HasRefreshToken,
    bool HasVaultBackup,
    string StatusText,
    string? SelectedAccountKey = null,
    IReadOnlyList<SavedChatGptAccount>? SavedAccounts = null);

internal sealed record GatewayHealthSummary(
    string ProviderId,
    string DisplayName,
    string? BaseUrl,
    string? EnvKeyName,
    bool EnvKeyPresent,
    bool? EndpointReachable,
    int? LatencyMs,
    string StatusText)
{
    public bool IsHealthy => (string.IsNullOrWhiteSpace(EnvKeyName) || EnvKeyPresent)
        && EndpointReachable != false;
}

internal sealed record VaultRestoreResult(
    bool IsAuthenticatedNow,
    bool RestoredFromBackup,
    bool NeedsBrowserLogin,
    ChatGptAccountSummary AccountSummary);

internal static class CodexAuthVault
{
    private const string EmbeddedAuthResourceName = "FtcSwitcher.EmbeddedAuth.json";
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly JsonSerializerOptions PortableAuthJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(1.5),
            AllowAutoRedirect = false,
            UseCookies = false
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(1.8)
        };
    }

    public static string GetAuthJsonPath(string codexHome) =>
        Path.Combine(codexHome, "auth.json");

    public static string GetBackupAuthPath(string? appDataRootOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRootOverride), "vault", "auth.chatgpt.bak.json");

    public static string GetAccountsDir(string? appDataRootOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRootOverride), "vault", "accounts");

    public static bool TrySeedVaultFromEmbeddedResource(string? appDataRootOverride = null)
    {
        var backupPath = GetBackupAuthPath(appDataRootOverride);
        if (File.Exists(backupPath) && ParseAuthFile(backupPath).IsChatGptAuthenticated)
        {
            EnsureAccountSlotStored(backupPath, appDataRootOverride);
            return true;
        }

        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedAuthResourceName);
            if (stream is null)
            {
                return false;
            }

            var vaultDir = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrWhiteSpace(vaultDir))
            {
                Directory.CreateDirectory(vaultDir);
            }

            var tempPath = backupPath + ".seed." + Guid.NewGuid().ToString("N");
            using (var outFs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.CopyTo(outFs);
            }

            if (!ParseAuthFile(tempPath).IsChatGptAuthenticated)
            {
                try { File.Delete(tempPath); } catch { }
                return false;
            }

            File.Move(tempPath, backupPath, overwrite: true);
            EnsureAccountSlotStored(backupPath, appDataRootOverride);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryImportAuthFile(
        string sourceFilePath,
        string codexHome,
        CodexModeKind activeMode,
        string? appDataRootOverride,
        out string message,
        SwitcherSettings? settings = null,
        bool saveOnly = false)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            message = "找不到指定的 auth.json 文件。";
            return false;
        }

        try
        {
            var rawUtf8Bytes = ReadNormalizedUtf8BytesShared(sourceFilePath);
            var parsed = ParseAuth(rawUtf8Bytes, allowSalvageFromApiKeyMode: true);
            if (!parsed.IsChatGptAuthenticated || (string.IsNullOrWhiteSpace(parsed.AccessToken) && !parsed.HasRefreshToken))
            {
                message = "该文件缺少有效的 ChatGPT 登录令牌。请选择从已登录的 Codex 导出的 auth.json。";
                return false;
            }

            var authBytes = parsed.IsCanonicalChatGptJson
                ? rawUtf8Bytes
                : BuildPortableAuthJsonBytes(parsed);
            var normalizedParsed = parsed.IsCanonicalChatGptJson
                ? parsed
                : ParseAuth(authBytes, allowSalvageFromApiKeyMode: false);
            if (!normalizedParsed.IsChatGptAuthenticated)
            {
                message = "该文件缺少有效的 ChatGPT 登录令牌。请选择从已登录的 Codex 导出的 auth.json。";
                return false;
            }

            var slotKey = StoreAccountSlot(authBytes, normalizedParsed, appDataRootOverride);
            var detail = FormatAccountDetail(normalizedParsed.Email, normalizedParsed.PlanType);
            var who = string.IsNullOrWhiteSpace(detail) ? "ChatGPT 账号" : detail;
            var expiryHint = normalizedParsed.IsExpired
                ? " 登录令牌已过期，切换后可能需要在 Codex 重新登录。"
                : normalizedParsed.AccessTokenExpired ? " 访问令牌已过期，切换后由 Codex 尝试刷新。" : string.Empty;
            if (saveOnly)
            {
                message = $"已导入账号 ({who})，可从「切换账号」菜单选择。{expiryHint}";
                return true;
            }

            var backupPath = GetBackupAuthPath(appDataRootOverride);
            var slotPath = Path.Combine(GetAccountsDir(appDataRootOverride), slotKey + ".json");
            AtomicCopyFile(slotPath, backupPath);

            if (settings is not null && !string.IsNullOrWhiteSpace(slotKey))
            {
                if (!string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey)
                    && !string.Equals(settings.SelectedChatGptAccountKey, slotKey, StringComparison.OrdinalIgnoreCase))
                {
                    settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow;
                }

                settings.SelectedChatGptAccountKey = slotKey;
                settings.TrySave(appDataRootOverride);
            }

            if (activeMode == CodexModeKind.ChatGptAccount)
            {
                Directory.CreateDirectory(codexHome);
                AtomicCopyFile(backupPath, GetAuthJsonPath(codexHome));
            }

            message = $"已导入并选中账号 ({who})。{expiryHint}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or JsonException)
        {
            message = ex is DecoderFallbackException or JsonException
                ? "auth.json 的编码或 JSON 格式无效。"
                : $"导入 auth.json 失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryImportAuthJsonContent(
        string jsonContent,
        string codexHome,
        string? appDataRootOverride,
        SwitcherSettings? settings,
        bool selectIfNoneSelected,
        out string message)
    {
        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            message = "空的 Codex 凭证内容。";
            return false;
        }

        try
        {
            var rawUtf8Bytes = Encoding.UTF8.GetBytes(jsonContent.TrimStart('\uFEFF'));
            var parsed = ParseAuth(rawUtf8Bytes, allowSalvageFromApiKeyMode: true);
            if (!parsed.IsChatGptAuthenticated || (string.IsNullOrWhiteSpace(parsed.AccessToken) && !parsed.HasRefreshToken))
            {
                message = "不是有效的 ChatGPT 登录凭证。";
                return false;
            }

            var authBytes = parsed.IsCanonicalChatGptJson
                ? rawUtf8Bytes
                : BuildPortableAuthJsonBytes(parsed);
            var normalizedParsed = parsed.IsCanonicalChatGptJson
                ? parsed
                : ParseAuth(authBytes, allowSalvageFromApiKeyMode: false);
            var slotKey = StoreAccountSlot(authBytes, normalizedParsed, appDataRootOverride, preserveNewer: true);
            if (string.IsNullOrWhiteSpace(slotKey))
            {
                message = "保存 Codex 账号到保险箱失败。";
                return false;
            }

            var backupPath = GetBackupAuthPath(appDataRootOverride);
            if (!File.Exists(backupPath))
            {
                AtomicWriteBytes(backupPath, authBytes);
            }

            if (selectIfNoneSelected && settings is not null && string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey))
            {
                settings.SelectedChatGptAccountKey = slotKey;
                settings.TrySave(appDataRootOverride);
            }

            var detail = FormatAccountDetail(normalizedParsed.Email, normalizedParsed.PlanType);
            message = string.IsNullOrWhiteSpace(detail) ? "已导入 Codex 账号。" : $"已导入 Codex 账号 ({detail})。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            message = $"导入 Codex 凭证失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryExportSavedAccount(
        string accountKey,
        string destinationPath,
        string codexHome,
        string? appDataRootOverride,
        out string message)
    {
        if (string.IsNullOrWhiteSpace(accountKey) || accountKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            message = "找不到指定的 Codex 账号。";
            return false;
        }

        try
        {
            var slotPath = Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json");
            var destination = Path.GetFullPath(destinationPath);
            var vaultDir = Path.GetFullPath(Path.GetDirectoryName(GetBackupAuthPath(appDataRootOverride))!);
            if (destination.StartsWith(vaultDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(destination, Path.GetFullPath(GetAuthJsonPath(codexHome)), StringComparison.OrdinalIgnoreCase))
            {
                message = "请选择 Codex 凭据目录以外的文件，导出不能覆盖当前凭据或保险箱。";
                return false;
            }

            var best = ResolveBestExportSource(accountKey, slotPath, codexHome, appDataRootOverride);
            if (best is null)
            {
                message = File.Exists(slotPath)
                    ? "该账号的凭据文件缺少有效的 ChatGPT 登录令牌，无法导出，请先在本机 Codex 重新登录。"
                    : "该账号的登录凭据已移除或无法读取。";
                return false;
            }

            var parsed = best.Parsed;
            var missingFields = new List<string>(2);
            if (string.IsNullOrWhiteSpace(parsed.AccessToken)) missingFields.Add("access_token");
            if (string.IsNullOrWhiteSpace(parsed.IdToken)) missingFields.Add("id_token");
            if (missingFields.Count > 0)
            {
                message = $"该账号缺少有效的 ChatGPT 登录令牌（缺少 {string.Join(" / ", missingFields)}），无法导出到其他电脑，请先在本机 Codex 重新登录。";
                return false;
            }

            if (!parsed.HasRefreshToken && parsed.IsExpired)
            {
                message = "该账号缺少 refresh_token 且访问令牌已过期，导出后无法在其他电脑使用，请先在本机 Codex 重新登录。";
                return false;
            }

            var exportBytes = BuildPortableAuthJsonBytes(parsed);
            var verified = ParseAuth(exportBytes, allowSalvageFromApiKeyMode: false);
            if (!verified.IsChatGptAuthenticated
                || string.IsNullOrWhiteSpace(verified.AccessToken)
                || string.IsNullOrWhiteSpace(verified.IdToken))
            {
                message = "导出前的凭据完整性校验未通过，未生成 auth.json。";
                return false;
            }

            AtomicWriteBytes(destination, exportBytes);

            // If live/backup/probe had fresher or cleaner credentials for the same account, heal the vault slot too.
            if (!string.Equals(best.SourcePath, slotPath, StringComparison.OrdinalIgnoreCase))
            {
                try { AtomicWriteBytes(slotPath, best.NormalizedUtf8Bytes); } catch { }
            }

            var suffix = !verified.HasRefreshToken
                ? "（注意：该账号缺少 refresh_token，访问令牌过期后需重新登录）"
                : verified.AccessTokenExpired
                    ? "（访问令牌已过期，导入后将由 Codex 自动刷新）"
                    : string.Empty;
            message = $"已导出 {Path.GetFileName(destination)}。{suffix}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DecoderFallbackException or JsonException)
        {
            message = $"导出 auth.json 失败：{ex.Message}";
            return false;
        }
    }

    public static bool TrySelectSavedAccount(
        string accountKey,
        string codexHome,
        SwitcherSettings settings,
        string? appDataRootOverride,
        out string message)
    {
        var slotPath = Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json");
        if (!File.Exists(slotPath))
        {
            message = "找不到已保存的账号凭证文件。";
            return false;
        }

        var parsed = ParseAuthFile(slotPath);
        if (!parsed.IsChatGptAuthenticated)
        {
            message = "该保存的账号凭证已损坏。";
            return false;
        }

        try
        {
            var normalizedBytes = ReadNormalizedUtf8BytesShared(slotPath);
            var backupPath = GetBackupAuthPath(appDataRootOverride);
            AtomicWriteBytes(backupPath, normalizedBytes);
            Directory.CreateDirectory(codexHome);
            AtomicWriteBytes(GetAuthJsonPath(codexHome), normalizedBytes);

            if (!string.Equals(settings.SelectedChatGptAccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
            {
                settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow;
            }

            settings.SelectedChatGptAccountKey = accountKey;
            settings.TrySave(appDataRootOverride);

            var detail = FormatAccountDetail(parsed.Email, parsed.PlanType);
            message = string.IsNullOrWhiteSpace(detail)
                ? "已切换 ChatGPT 账号。"
                : $"已切换到账号 {detail}。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            message = $"切换账号文件失败：{ex.Message}";
            return false;
        }
    }

    public static bool RemoveSavedAccount(
        string accountKey,
        SwitcherSettings settings,
        string? appDataRootOverride)
    {
        var slotPath = Path.Combine(GetAccountsDir(appDataRootOverride), accountKey + ".json");
        try
        {
            if (File.Exists(slotPath))
            {
                File.Delete(slotPath);
            }

            if (string.Equals(settings.SelectedChatGptAccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
            {
                settings.SelectedChatGptAccountKey = null;
                settings.TrySave(appDataRootOverride);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<SavedChatGptAccount> ListSavedAccounts(
        string? selectedAccountKey = null,
        string? appDataRootOverride = null)
    {
        var dir = GetAccountsDir(appDataRootOverride);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var list = new List<SavedChatGptAccount>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var key = Path.GetFileNameWithoutExtension(file);
            var parsed = ParseAuthFile(file);
            if (!parsed.IsChatGptAuthenticated)
            {
                continue;
            }

            var label = FormatAccountDetail(parsed.Email, parsed.PlanType);
            if (string.IsNullOrWhiteSpace(label))
            {
                label = $"账号 ({key[..Math.Min(8, key.Length)]})";
            }

            if (parsed.IsExpired)
            {
                label += " [已过期]";
            }

            var isSelected = !string.IsNullOrWhiteSpace(selectedAccountKey)
                && key.Equals(selectedAccountKey, StringComparison.OrdinalIgnoreCase);

            list.Add(new SavedChatGptAccount(
                key,
                label,
                parsed.Email,
                parsed.PlanType,
                parsed.IsExpired,
                isSelected));
        }

        if (list.Count > 0 && !list.Any(a => a.IsSelected))
        {
            list[0] = list[0] with { IsSelected = true };
        }

        return list
            .OrderByDescending(a => a.IsSelected)
            .ThenBy(a => a.DisplayLabel, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static void ParkChatGptAuthForGatewayMode(
        string codexHome,
        string? appDataRootOverride = null)
    {
        var authPath = GetAuthJsonPath(codexHome);
        if (!File.Exists(authPath))
        {
            return;
        }

        var live = ParseAuthFile(authPath);
        if (!live.IsChatGptAuthenticated)
        {
            return;
        }

        EnsureAccountSlotStored(authPath, appDataRootOverride);
        var backupPath = GetBackupAuthPath(appDataRootOverride);
        TrySyncBackupFile(authPath, backupPath);

        if (File.Exists(backupPath))
        {
            try
            {
                File.Delete(authPath);
            }
            catch
            {
            }
        }
    }

    public static ChatGptAccountSummary InspectAndSyncBackup(
        string codexHome,
        string? appDataRootOverride = null,
        bool? allowEmbeddedSeed = null,
        SwitcherSettings? settings = null)
    {
        if (allowEmbeddedSeed ?? (appDataRootOverride is null))
        {
            TrySeedVaultFromEmbeddedResource(appDataRootOverride);
        }

        var authPath = GetAuthJsonPath(codexHome);
        var backupPath = GetBackupAuthPath(appDataRootOverride);

        var live = ParseAuthFile(authPath);
        string? liveSlotKey = null;
        if (live.IsChatGptAuthenticated && File.Exists(authPath))
        {
            TrySyncBackupFile(authPath, backupPath);
            liveSlotKey = EnsureAccountSlotStored(authPath, appDataRootOverride);
            if (settings is not null && !string.IsNullOrWhiteSpace(liveSlotKey))
            {
                if (!string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey)
                    && !string.Equals(settings.SelectedChatGptAccountKey, liveSlotKey, StringComparison.OrdinalIgnoreCase))
                {
                    settings.SelectedChatGptAccountKey = liveSlotKey;
                    settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow;
                    settings.TrySave(appDataRootOverride);
                }
                else if (string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey))
                {
                    settings.SelectedChatGptAccountKey = liveSlotKey;
                    settings.TrySave(appDataRootOverride);
                }
            }
        }
        else if (File.Exists(backupPath) && ParseAuthFile(backupPath).IsChatGptAuthenticated)
        {
            EnsureAccountSlotStored(backupPath, appDataRootOverride);
        }

        var preferredKey = liveSlotKey ?? settings?.SelectedChatGptAccountKey;
        var savedAccounts = ListSavedAccounts(preferredKey, appDataRootOverride);
        var activeSaved = savedAccounts.FirstOrDefault(a => a.IsSelected);

        // Ensure primary backup file reflects selected account slot if backup was missing.
        if (!File.Exists(backupPath) && activeSaved is not null)
        {
            var slotFile = Path.Combine(GetAccountsDir(appDataRootOverride), activeSaved.AccountKey + ".json");
            if (File.Exists(slotFile))
            {
                try { AtomicCopyFile(slotFile, backupPath); } catch { }
            }
        }

        var backup = ParseAuthFile(backupPath);
        var hasBackup = backup.IsChatGptAuthenticated || savedAccounts.Count > 0;

        if (live.IsChatGptAuthenticated)
        {
            var detail = FormatAccountDetail(live.Email, live.PlanType);
            var noRefreshWarn = !live.HasRefreshToken ? " · 缺少刷新令牌(建议点浏览器登录)" : string.Empty;
            var countSuffix = savedAccounts.Count > 1 ? $" · 共 {savedAccounts.Count} 个账号" : string.Empty;
            var status = live.IsExpired
                ? $"令牌已过期 ({detail})，请切换或重新登录"
                : string.IsNullOrWhiteSpace(detail)
                    ? $"已登录 ChatGPT 账号{noRefreshWarn}{countSuffix}"
                    : $"已登录 ({detail}){noRefreshWarn}{countSuffix}";
            return new ChatGptAccountSummary(
                IsLoggedIn: true,
                IsExpired: live.IsExpired,
                live.Email,
                live.PlanType,
                live.HasRefreshToken,
                HasVaultBackup: hasBackup,
                StatusText: status,
                SelectedAccountKey: activeSaved?.AccountKey ?? liveSlotKey,
                SavedAccounts: savedAccounts);
        }

        if (hasBackup)
        {
            var email = activeSaved?.Email ?? backup.Email;
            var plan = activeSaved?.PlanType ?? backup.PlanType;
            var expired = activeSaved?.IsExpired ?? backup.IsExpired;
            var detail = FormatAccountDetail(email, plan);
            var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" ({detail})";
            var countSuffix = savedAccounts.Count > 1 ? $" · 共 {savedAccounts.Count} 个" : string.Empty;
            var status = expired
                ? $"凭证可能已过期{suffix}，请更新账号"
                : $"已就绪{suffix}{countSuffix} · 点击即切换";
            return new ChatGptAccountSummary(
                IsLoggedIn: false,
                IsExpired: expired,
                email,
                plan,
                backup.HasRefreshToken,
                HasVaultBackup: true,
                StatusText: status,
                SelectedAccountKey: activeSaved?.AccountKey,
                SavedAccounts: savedAccounts);
        }

        return new ChatGptAccountSummary(
            IsLoggedIn: false,
            IsExpired: false,
            Email: null,
            PlanType: null,
            HasRefreshToken: false,
            HasVaultBackup: false,
            StatusText: "未登录（点右侧「切换账号」导入或登录）",
            SelectedAccountKey: null,
            SavedAccounts: []);
    }

    public static VaultRestoreResult EnsureChatGptAuthReady(
        string codexHome,
        string? appDataRootOverride = null,
        bool? allowEmbeddedSeed = null,
        SwitcherSettings? settings = null)
    {
        if (allowEmbeddedSeed ?? (appDataRootOverride is null))
        {
            TrySeedVaultFromEmbeddedResource(appDataRootOverride);
        }

        var authPath = GetAuthJsonPath(codexHome);
        var backupPath = GetBackupAuthPath(appDataRootOverride);

        // If user explicitly selected a saved account slot, prefer that slot file!
        if (!string.IsNullOrWhiteSpace(settings?.SelectedChatGptAccountKey))
        {
            var selectedSlot = Path.Combine(
                GetAccountsDir(appDataRootOverride),
                settings.SelectedChatGptAccountKey + ".json");
            if (File.Exists(selectedSlot) && ParseAuthFile(selectedSlot).IsChatGptAuthenticated)
            {
                try
                {
                    AtomicCopyFile(selectedSlot, backupPath);
                    Directory.CreateDirectory(codexHome);
                    AtomicCopyFile(selectedSlot, authPath);
                    var selectedSummary = InspectAndSyncBackup(codexHome, appDataRootOverride, allowEmbeddedSeed, settings);
                    return new VaultRestoreResult(
                        IsAuthenticatedNow: true,
                        RestoredFromBackup: true,
                        NeedsBrowserLogin: false,
                        selectedSummary);
                }
                catch
                {
                }
            }
        }

        var live = ParseAuthFile(authPath);
        if (live.IsChatGptAuthenticated)
        {
            TrySyncBackupFile(authPath, backupPath);
            EnsureAccountSlotStored(authPath, appDataRootOverride);
            var summary = InspectAndSyncBackup(codexHome, appDataRootOverride, allowEmbeddedSeed, settings);
            return new VaultRestoreResult(
                IsAuthenticatedNow: true,
                RestoredFromBackup: false,
                NeedsBrowserLogin: false,
                summary);
        }

        var backup = ParseAuthFile(backupPath);
        if (backup.IsChatGptAuthenticated && File.Exists(backupPath))
        {
            try
            {
                Directory.CreateDirectory(codexHome);
                AtomicCopyFile(backupPath, authPath);

                var restoredSummary = InspectAndSyncBackup(codexHome, appDataRootOverride, allowEmbeddedSeed, settings);
                return new VaultRestoreResult(
                    IsAuthenticatedNow: true,
                    RestoredFromBackup: true,
                    NeedsBrowserLogin: false,
                    restoredSummary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var missingSummary = InspectAndSyncBackup(codexHome, appDataRootOverride, allowEmbeddedSeed, settings);
        return new VaultRestoreResult(
            IsAuthenticatedNow: false,
            RestoredFromBackup: false,
            NeedsBrowserLogin: true,
            missingSummary);
    }

    public static bool IsEnvironmentKeyPresent(string? envKeyName)
    {
        if (string.IsNullOrWhiteSpace(envKeyName))
        {
            return true;
        }

        var key = envKeyName.Trim();
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Process))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.User))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Machine));
    }

    public static async Task<GatewayHealthSummary> ProbeGatewayHealthAsync(
        ModelProviderDefinition provider,
        bool probeNetwork = true,
        CancellationToken cancellationToken = default)
    {
        var envKeyPresent = IsEnvironmentKeyPresent(provider.EnvKey);
        bool? reachable = null;
        int? latencyMs = null;
        string? networkNote = null;

        if (probeNetwork && !string.IsNullOrWhiteSpace(provider.BaseUrl)
            && Uri.TryCreate(provider.BaseUrl.Trim(), UriKind.Absolute, out var baseUri))
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, baseUri);
                using var response = await SharedHttp.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                sw.Stop();
                reachable = true;
                latencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                reachable = false;
                networkNote = "连接超时";
            }
            catch (HttpRequestException)
            {
                sw.Stop();
                reachable = false;
                networkNote = "网关不可达";
            }
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(provider.EnvKey))
        {
            parts.Add(envKeyPresent ? $"{provider.EnvKey} 已就绪" : $"缺少环境变量 {provider.EnvKey}");
        }

        if (reachable == true)
        {
            parts.Add(latencyMs.HasValue ? $"在线 ({latencyMs.Value}ms)" : "在线");
        }
        else if (reachable == false)
        {
            parts.Add(networkNote ?? "离线");
        }

        return new GatewayHealthSummary(
            provider.Id,
            provider.DisplayName,
            provider.BaseUrl,
            provider.EnvKey,
            envKeyPresent,
            reachable,
            latencyMs,
            parts.Count > 0 ? string.Join(" · ", parts) : "已配置");
    }

    public static bool TryLaunchBrowserLoginForNewAccount(
        string codexHome,
        string? appDataRootOverride,
        out string message)
    {
        // Save any existing live auth into its slot first, then remove live auth.json so `codex login` starts fresh.
        var authPath = GetAuthJsonPath(codexHome);
        if (File.Exists(authPath) && ParseAuthFile(authPath).IsChatGptAuthenticated)
        {
            EnsureAccountSlotStored(authPath, appDataRootOverride);
            try { File.Delete(authPath); } catch { }
        }

        return TryLaunchBrowserLogin(codexHome, out message);
    }

    public static bool TryLaunchBrowserLogin(string? codexHome, out string message)
    {
        var codexExe = CodexConfigService.FindCodexCliExecutable();
        if (codexExe is null)
        {
            message = "未找到 codex CLI，请直接在重启后的 Codex 桌面端内点击 Sign in with ChatGPT。";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = false
            };

            if (codexExe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || codexExe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = $"/c \"\"{codexExe}\" login\"";
            }
            else
            {
                psi.FileName = codexExe;
                psi.ArgumentList.Add("login");
            }

            if (!string.IsNullOrWhiteSpace(codexHome))
            {
                psi.Environment["CODEX_HOME"] = codexHome;
            }

            Process.Start(psi);
            message = "已拉起浏览器登录，完成后将自动保存到账号列表并切换。";
            return true;
        }
        catch (Exception ex)
        {
            message = $"启动 codex login 失败：{ex.Message}";
            return false;
        }
    }

    internal static bool IsValidChatGptAuthFile(string path) =>
        ParseAuthFile(path).IsChatGptAuthenticated;

    private sealed record ExportCandidate(
        string SourcePath,
        byte[] NormalizedUtf8Bytes,
        ParsedAuthInfo Parsed,
        int Priority);

    private static ExportCandidate? ResolveBestExportSource(
        string accountKey,
        string slotPath,
        string codexHome,
        string? appDataRootOverride)
    {
        var candidates = new List<ExportCandidate>(4);

        ParsedAuthInfo? slotIdentity = null;
        if (TryLoadCandidate(slotPath, allowSalvage: true, out var slotBytes, out var slotParsed))
        {
            slotIdentity = slotParsed;
            candidates.Add(new ExportCandidate(slotPath, slotBytes, slotParsed, Priority: 1));
        }
        else if (!File.Exists(slotPath))
        {
            // Account slot was removed; do not fabricate an export from unrelated files.
            return null;
        }

        void TryAddMatchingSource(string candidatePath, int priority)
        {
            if (string.IsNullOrWhiteSpace(candidatePath)
                || string.Equals(candidatePath, slotPath, StringComparison.OrdinalIgnoreCase)
                || !TryLoadCandidate(candidatePath, allowSalvage: true, out var bytes, out var parsed))
            {
                return;
            }

            var candidateKey = ComputeSlotKey(parsed, bytes);
            var sameIdentity = string.Equals(candidateKey, accountKey, StringComparison.OrdinalIgnoreCase)
                || (slotIdentity is not null && IsSameAccountIdentity(slotIdentity, parsed));
            if (sameIdentity)
            {
                candidates.Add(new ExportCandidate(candidatePath, bytes, parsed, priority));
            }
        }

        TryAddMatchingSource(GetAuthJsonPath(codexHome), priority: 4);
        TryAddMatchingSource(GetBackupAuthPath(appDataRootOverride), priority: 3);
        var probeAuthPath = Path.Combine(
            SwitcherSettings.GetAppDataRoot(appDataRootOverride),
            "probe-homes",
            accountKey,
            "auth.json");
        TryAddMatchingSource(probeAuthPath, priority: 2);

        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(c => CompletenessRank(c.Parsed))
            .ThenByDescending(c => c.Parsed.CredentialTimestamp ?? long.MinValue)
            .ThenByDescending(c => c.Priority)
            .First();
    }

    private static int CompletenessRank(ParsedAuthInfo p)
    {
        var hasAccess = !string.IsNullOrWhiteSpace(p.AccessToken);
        var hasId = !string.IsNullOrWhiteSpace(p.IdToken);
        if (hasAccess && hasId && p.HasRefreshToken) return 4;
        if (hasAccess && hasId && !p.IsExpired) return 3;
        if (hasAccess && hasId) return 2;
        return 1;
    }

    private static bool TryLoadCandidate(
        string path,
        bool allowSalvage,
        out byte[] normalizedUtf8Bytes,
        out ParsedAuthInfo parsed)
    {
        normalizedUtf8Bytes = [];
        parsed = new ParsedAuthInfo(false, false, null, null, null, false);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var utf8 = ReadNormalizedUtf8BytesShared(path);
            var info = ParseAuth(utf8, allowSalvageFromApiKeyMode: allowSalvage);
            if (!info.IsChatGptAuthenticated)
            {
                return false;
            }

            normalizedUtf8Bytes = utf8;
            parsed = info;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or JsonException)
        {
            return false;
        }
    }

    private static bool IsSameAccountIdentity(ParsedAuthInfo left, ParsedAuthInfo right)
    {
        if (!string.IsNullOrWhiteSpace(left.AccountId) && !string.IsNullOrWhiteSpace(right.AccountId))
        {
            if (!string.Equals(left.AccountId.Trim(), right.AccountId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(left.Email) && !string.IsNullOrWhiteSpace(right.Email))
        {
            return string.Equals(left.Email.Trim(), right.Email.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return !string.IsNullOrWhiteSpace(left.AccountId)
            && !string.IsNullOrWhiteSpace(right.AccountId)
            && string.Equals(left.AccountId.Trim(), right.AccountId.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] BuildPortableAuthJsonBytes(ParsedAuthInfo parsed)
    {
        var tokensObj = new Dictionary<string, object?>
        {
            ["id_token"] = parsed.IdToken?.Trim() ?? string.Empty,
            ["access_token"] = parsed.AccessToken?.Trim() ?? string.Empty,
            ["refresh_token"] = parsed.RefreshToken?.Trim() ?? string.Empty
        };

        if (!string.IsNullOrWhiteSpace(parsed.AccountId))
        {
            tokensObj["account_id"] = parsed.AccountId.Trim();
        }

        var lastRefresh = !string.IsNullOrWhiteSpace(parsed.LastRefresh)
            ? parsed.LastRefresh.Trim()
            : DateTimeOffset.UtcNow.ToString("O");

        var rootObj = new Dictionary<string, object?>
        {
            ["auth_mode"] = "chatgpt",
            ["OPENAI_API_KEY"] = null,
            ["tokens"] = tokensObj,
            ["last_refresh"] = lastRefresh
        };

        var json = JsonSerializer.Serialize(rootObj, PortableAuthJsonOptions);
        return Encoding.UTF8.GetBytes(json);
    }

    private static string? EnsureAccountSlotStored(string sourceAuthFile, string? appDataRootOverride)
    {
        try
        {
            var rawBytes = ReadNormalizedUtf8BytesShared(sourceAuthFile);
            var parsed = ParseAuth(rawBytes);
            return parsed.IsChatGptAuthenticated ? StoreAccountSlot(rawBytes, parsed, appDataRootOverride, preserveNewer: true) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeSlotKey(ParsedAuthInfo parsed, ReadOnlySpan<byte> rawBytes)
    {
        var identitySeed = !string.IsNullOrWhiteSpace(parsed.Email)
            ? $"{parsed.Email.Trim().ToLowerInvariant()}|{parsed.AccountId ?? string.Empty}"
            : !string.IsNullOrWhiteSpace(parsed.AccountId)
                ? parsed.AccountId.Trim().ToLowerInvariant()
                : Convert.ToHexString(SHA256.HashData(rawBytes))[..16].ToLowerInvariant();

        var hashShort = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identitySeed)))[..12].ToLowerInvariant();
        var safePrefix = SanitizeFileSlug(parsed.Email ?? parsed.AccountId ?? "account");
        return $"{safePrefix}-{hashShort}";
    }

    private static string StoreAccountSlot(byte[] rawBytes, ParsedAuthInfo parsed, string? appDataRootOverride, bool preserveNewer = false)
    {
        var slotKey = ComputeSlotKey(parsed, rawBytes);

        var dir = GetAccountsDir(appDataRootOverride);
        Directory.CreateDirectory(dir);
        var slotPath = Path.Combine(dir, slotKey + ".json");

        if (File.Exists(slotPath))
        {
            var existing = ReadAllBytesShared(slotPath);
            if (existing.AsSpan().SequenceEqual(rawBytes))
            {
                return slotKey;
            }

            if (preserveNewer)
            {
                var existingParsed = ParseAuthFile(slotPath);
                if (existingParsed.IsChatGptAuthenticated
                    && CompletenessRank(existingParsed) >= CompletenessRank(parsed)
                    && existingParsed.CredentialTimestamp > parsed.CredentialTimestamp)
                {
                    return slotKey;
                }
            }
        }

        AtomicWriteBytes(slotPath, rawBytes);
        return slotKey;
    }

    private static void AtomicWriteBytes(string destinationPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var temp = destinationPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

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

        return sb.Length > 0 ? sb.ToString() : "chatgpt";
    }

    private static void AtomicCopyFile(string sourcePath, string destinationPath)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var temp = destinationPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(sourcePath, temp);
            File.Move(temp, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private sealed record ParsedAuthInfo(
        bool IsChatGptAuthenticated,
        bool IsExpired,
        string? Email,
        string? PlanType,
        string? AccountId,
        bool HasRefreshToken,
        bool AccessTokenExpired = false,
        long? CredentialTimestamp = null,
        string? IdToken = null,
        string? AccessToken = null,
        string? RefreshToken = null,
        string? LastRefresh = null,
        bool IsCanonicalChatGptJson = false);

    private static ParsedAuthInfo ParseAuthFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new ParsedAuthInfo(false, false, null, null, null, false);
            }

            return ParseAuth(ReadNormalizedUtf8BytesShared(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or JsonException)
        {
            return new ParsedAuthInfo(false, false, null, null, null, false);
        }
    }

    private static ParsedAuthInfo ParseAuth(ReadOnlyMemory<byte> data, bool allowSalvageFromApiKeyMode = false)
    {
        var hasUtf8Bom = data.Length >= 3
            && data.Span[0] == 0xEF
            && data.Span[1] == 0xBB
            && data.Span[2] == 0xBF;
        if (hasUtf8Bom)
        {
            data = data[3..];
        }

        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        var wasUnwrapped = false;
        if (root.ValueKind == JsonValueKind.Array && allowSalvageFromApiKeyMode && root.GetArrayLength() == 1)
        {
            root = root[0];
            wasUnwrapped = true;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return new ParsedAuthInfo(false, false, null, null, null, false);
        }

        var authMode = TryGetNonEmptyString(root, "auth_mode", "authMode");
        string? idToken = null;
        string? accessToken = null;
        string? refreshToken = null;
        string? accountId = TryGetNonEmptyString(root, "chatgpt_account_id", "account_id", "accountId");

        var hasCanonicalTokensObject = false;
        var hasPortableNoise = false;

        if (root.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object)
        {
            var directId = TryGetNonEmptyString(tokens, "id_token");
            var directAccess = TryGetNonEmptyString(tokens, "access_token");
            var directRefresh = TryGetNonEmptyString(tokens, "refresh_token");

            idToken = directId ?? TryGetNonEmptyString(tokens, "idToken");
            accessToken = directAccess ?? TryGetNonEmptyString(tokens, "accessToken");
            refreshToken = directRefresh ?? TryGetNonEmptyString(tokens, "refreshToken");
            accountId ??= TryGetNonEmptyString(tokens, "account_id", "accountId", "chatgpt_account_id");

            hasCanonicalTokensObject = !string.IsNullOrWhiteSpace(directId)
                && !string.IsNullOrWhiteSpace(directAccess)
                && (string.IsNullOrWhiteSpace(refreshToken) || !string.IsNullOrWhiteSpace(directRefresh));
            hasPortableNoise = tokens.TryGetProperty("login_owner_id", out _)
                || tokens.TryGetProperty("oauth_provenance", out _);
        }

        if (allowSalvageFromApiKeyMode
            && root.TryGetProperty("auth_data", out var authData)
            && authData.ValueKind == JsonValueKind.Object)
        {
            idToken ??= TryGetNonEmptyString(authData, "id_token", "idToken");
            accessToken ??= TryGetNonEmptyString(authData, "access_token", "accessToken");
            refreshToken ??= TryGetNonEmptyString(authData, "refresh_token", "refreshToken");
            accountId ??= TryGetNonEmptyString(authData, "account_id", "accountId", "chatgpt_account_id");
        }

        idToken ??= TryGetNonEmptyString(root, "id_token", "idToken");
        accessToken ??= TryGetNonEmptyString(root, "access_token", "accessToken");
        refreshToken ??= TryGetNonEmptyString(root, "refresh_token", "refreshToken");

        var hasRefreshToken = !string.IsNullOrWhiteSpace(refreshToken);
        var hasOAuthToken = !string.IsNullOrWhiteSpace(idToken)
            || !string.IsNullOrWhiteSpace(accessToken)
            || hasRefreshToken;

        var isApiKeyMode = string.Equals(authMode, "apikey", StringComparison.OrdinalIgnoreCase);
        if (!hasOAuthToken || (isApiKeyMode && !allowSalvageFromApiKeyMode))
        {
            return new ParsedAuthInfo(false, false, null, null, null, false);
        }

        if (isApiKeyMode && allowSalvageFromApiKeyMode && string.IsNullOrWhiteSpace(accessToken) && !hasRefreshToken)
        {
            return new ParsedAuthInfo(false, false, null, null, null, false);
        }

        var hasNonNullApiKey = root.TryGetProperty("OPENAI_API_KEY", out var apiKeyProp)
            && apiKeyProp.ValueKind != JsonValueKind.Null;

        string? email = TryGetNonEmptyString(root, "email");
        string? planType = TryGetNonEmptyString(root, "chatgpt_plan_type", "plan_type", "planType");
        ExtractJwtDisplayClaims(idToken, ref email, ref planType, ref accountId, out var idExp);
        ExtractJwtDisplayClaims(accessToken, ref email, ref planType, ref accountId, out var accessExp);

        var expToCheck = accessExp ?? idExp;
        var now = DateTimeOffset.UtcNow;
        var isExpired = !hasRefreshToken && expToCheck < now.AddMinutes(-1).ToUnixTimeSeconds();
        var lastRefresh = TryGetNonEmptyString(root, "last_refresh", "lastRefresh");
        long? credentialTimestamp = DateTimeOffset.TryParse(lastRefresh, out var refreshTime)
            ? refreshTime.ToUnixTimeSeconds()
            : accessExp;

        var isCanonical = !hasUtf8Bom
            && !wasUnwrapped
            && string.Equals(authMode, "chatgpt", StringComparison.Ordinal)
            && !hasNonNullApiKey
            && hasCanonicalTokensObject
            && !hasPortableNoise;

        return new ParsedAuthInfo(
            true,
            isExpired,
            email,
            planType,
            accountId,
            hasRefreshToken,
            accessExp < now.ToUnixTimeSeconds(),
            credentialTimestamp,
            idToken,
            accessToken,
            refreshToken,
            lastRefresh,
            isCanonical);
    }

    private static void ExtractJwtDisplayClaims(
        string? jwt,
        ref string? email,
        ref string? planType,
        ref string? accountId,
        out long? expUnixSeconds)
    {
        expUnixSeconds = null;
        if (string.IsNullOrWhiteSpace(jwt))
        {
            return;
        }

        var segments = jwt.Split('.');
        if (segments.Length < 2)
        {
            return;
        }

        try
        {
            var payload = segments[1].Replace('-', '+').Replace('_', '/');
            var mod = payload.Length % 4;
            if (mod == 2) payload += "==";
            else if (mod == 3) payload += "=";
            else if (mod == 1) return;

            var bytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("exp", out var expProp) && expProp.TryGetInt64(out var expVal))
            {
                expUnixSeconds = expVal;
            }

            email ??= TryGetNonEmptyString(root, "email");
            if (root.TryGetProperty("https://api.openai.com/profile", out var profile)
                && profile.ValueKind == JsonValueKind.Object)
            {
                email ??= TryGetNonEmptyString(profile, "email");
            }

            if (root.TryGetProperty("https://api.openai.com/auth", out var authClaim)
                && authClaim.ValueKind == JsonValueKind.Object)
            {
                planType ??= TryGetNonEmptyString(authClaim, "chatgpt_plan_type");
                accountId ??= TryGetNonEmptyString(authClaim, "chatgpt_account_id");
            }
        }
        catch
        {
        }
    }

    private static void TrySyncBackupFile(string sourceAuthPath, string backupPath)
    {
        try
        {
            var sourceBytes = ReadAllBytesShared(sourceAuthPath);
            if (File.Exists(backupPath))
            {
                var existingBytes = ReadAllBytesShared(backupPath);
                if (SHA256.HashData(sourceBytes).AsSpan().SequenceEqual(SHA256.HashData(existingBytes)))
                {
                    return;
                }
            }

            var vaultDir = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrWhiteSpace(vaultDir))
            {
                Directory.CreateDirectory(vaultDir);
            }

            var tempPath = backupPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tempPath, sourceBytes);
            File.Move(tempPath, backupPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    private static byte[] ReadNormalizedUtf8BytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(
            fs,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true);
        var text = sr.ReadToEnd().TrimStart('\uFEFF');
        return Encoding.UTF8.GetBytes(text);
    }

    private static string? TryGetNonEmptyString(JsonElement obj, params string[] propertyNames)
    {
        foreach (var propertyName in propertyNames)
        {
            if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }

    private static string FormatAccountDetail(string? email, string? planType)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(email))
        {
            parts.Add(email);
        }

        if (!string.IsNullOrWhiteSpace(planType))
        {
            parts.Add(CultureUppercaseFirst(planType));
        }

        return string.Join(" · ", parts);
    }

    private static string CultureUppercaseFirst(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
