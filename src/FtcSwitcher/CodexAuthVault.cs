using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed class CodexAccountMetadata { public string? Notes { get; set; } public List<string> Tags { get; set; } = []; }

internal sealed record SavedChatGptAccount(string AccountKey, string DisplayLabel, string? Email, string? PlanType, bool IsExpired, bool IsSelected);

internal sealed record ChatGptAccountSummary(
    bool IsLoggedIn, bool IsExpired, string? Email, string? PlanType, bool HasRefreshToken,
    bool HasVaultBackup, string StatusText, string? SelectedAccountKey = null, IReadOnlyList<SavedChatGptAccount>? SavedAccounts = null);

internal sealed record GatewayHealthSummary(string ProviderId, string DisplayName, string? BaseUrl, string? EnvKeyName, bool EnvKeyPresent, bool? EndpointReachable, int? LatencyMs, string StatusText)
{
    public bool IsHealthy => (string.IsNullOrWhiteSpace(EnvKeyName) || EnvKeyPresent) && EndpointReachable != false;
}

internal sealed record VaultRestoreResult(bool IsAuthenticatedNow, bool RestoredFromBackup, bool NeedsBrowserLogin, ChatGptAccountSummary AccountSummary);

internal static class CodexAuthVault
{
    private const string EmbeddedAuthResourceName = "FtcSwitcher.EmbeddedAuth.json";
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(1.5), AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(1.8) };
    private static readonly ConcurrentDictionary<string, (long Ticks, long Len, ParsedAuthInfo Info)> ParseCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (long Ticks, long Len, Dictionary<string, CodexAccountMetadata> Map)> MetaCache = new(StringComparer.OrdinalIgnoreCase);

    public static string GetAuthJsonPath(string codexHome) => Path.Combine(codexHome, "auth.json");
    public static string GetBackupAuthPath(string? appDataOverride = null) => Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "vault", "auth.chatgpt.bak.json");
    public static string GetAccountsDir(string? appDataOverride = null) => Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "vault", "accounts");
    private static string GetMetadataPath(string? appDataOverride = null) => Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "vault", "codex-meta.json");

    public static bool TrySeedVaultFromEmbeddedResource(string? appDataOverride = null)
    {
        var backup = GetBackupAuthPath(appDataOverride);
        if (File.Exists(backup) && ParseAuthFile(backup).IsChatGptAuthenticated) { EnsureAccountSlotStored(backup, appDataOverride); return true; }
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedAuthResourceName);
            if (stream is null) return false;
            using var ms = new MemoryStream(); stream.CopyTo(ms);
            var bytes = ms.ToArray();
            if (!ParseAuth(bytes).IsChatGptAuthenticated) return false;
            AtomicIo.WriteBytes(backup, bytes); ParseCache.TryRemove(backup, out _);
            EnsureAccountSlotStored(backup, appDataOverride);
            return true;
        }
        catch { return false; }
    }

    public static bool TryImportAuthFile(string sourceFilePath, string codexHome, CodexModeKind activeMode, string? appDataOverride, out string message, SwitcherSettings? settings = null, bool saveOnly = false)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath)) { message = "找不到指定的 auth.json 文件。"; return false; }
        try
        {
            var raw = AtomicIo.ReadNormalizedUtf8BytesShared(sourceFilePath);
            var parsed = ParseAuth(raw, allowSalvage: true);
            if (!parsed.IsChatGptAuthenticated || (string.IsNullOrWhiteSpace(parsed.AccessToken) && !parsed.HasRefreshToken))
            { message = "该文件缺少有效的 ChatGPT 登录令牌。请选择从已登录的 Codex 导出的 auth.json。"; return false; }

            var authBytes = parsed.IsCanonicalChatGptJson ? raw : BuildPortableAuthJsonBytes(parsed);
            var norm = parsed.IsCanonicalChatGptJson ? parsed : ParseAuth(authBytes, allowSalvage: false);
            if (!norm.IsChatGptAuthenticated) { message = "该文件缺少有效的 ChatGPT 登录令牌。请选择从已登录的 Codex 导出的 auth.json。"; return false; }

            var slotKey = StoreAccountSlot(authBytes, norm, appDataOverride);
            var who = FormatDetail(norm.Email, norm.PlanType) is { Length: > 0 } d ? d : "ChatGPT 账号";
            var expHint = norm.IsExpired ? " 登录令牌已过期，切换后可能需要在 Codex 重新登录。" : norm.AccessTokenExpired ? " 访问令牌已过期，切换后由 Codex 尝试刷新。" : "";
            if (saveOnly) { message = $"已导入账号 ({who})，可从「切换账号」菜单选择。{expHint}"; return true; }

            var backup = GetBackupAuthPath(appDataOverride);
            AtomicIo.CopyFile(Path.Combine(GetAccountsDir(appDataOverride), slotKey + ".json"), backup);
            ParseCache.TryRemove(backup, out _);
            if (settings is not null && !string.IsNullOrWhiteSpace(slotKey))
            {
                if (!string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey) && !settings.SelectedChatGptAccountKey.Equals(slotKey, StringComparison.OrdinalIgnoreCase))
                    settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow;
                settings.SelectedChatGptAccountKey = slotKey;
                settings.TrySave(appDataOverride);
            }
            if (activeMode == CodexModeKind.ChatGptAccount)
            {
                var live = GetAuthJsonPath(codexHome);
                AtomicIo.CopyFile(backup, live); ParseCache.TryRemove(live, out _);
            }
            message = $"已导入并选中账号 ({who})。{expHint}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or JsonException)
        {
            message = ex is DecoderFallbackException or JsonException ? "auth.json 的编码或 JSON 格式无效。" : $"导入 auth.json 失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryImportAuthJsonContent(string jsonContent, string codexHome, string? appDataOverride, SwitcherSettings? settings, bool selectIfNoneSelected, out string message) =>
        TryImportAuthJsonContent(jsonContent, codexHome, appDataOverride, settings, selectIfNoneSelected, out message, out _);

    public static bool TryImportAuthJsonContent(string jsonContent, string codexHome, string? appDataOverride, SwitcherSettings? settings, bool selectIfNoneSelected, out string message, out string? importedAccountKey)
    {
        importedAccountKey = null;
        if (string.IsNullOrWhiteSpace(jsonContent)) { message = "空的 Codex 凭证内容。"; return false; }
        try
        {
            var raw = Encoding.UTF8.GetBytes(jsonContent.TrimStart('\uFEFF'));
            var parsed = ParseAuth(raw, allowSalvage: true);
            if (!parsed.IsChatGptAuthenticated || (string.IsNullOrWhiteSpace(parsed.AccessToken) && !parsed.HasRefreshToken))
            { message = "不是有效的 ChatGPT 登录凭证。"; return false; }

            var authBytes = parsed.IsCanonicalChatGptJson ? raw : BuildPortableAuthJsonBytes(parsed);
            var norm = parsed.IsCanonicalChatGptJson ? parsed : ParseAuth(authBytes, allowSalvage: false);
            var slotKey = StoreAccountSlot(authBytes, norm, appDataOverride, preserveNewer: true);
            if (string.IsNullOrWhiteSpace(slotKey)) { message = "保存 Codex 账号到保险箱失败。"; return false; }

            importedAccountKey = slotKey;
            var backup = GetBackupAuthPath(appDataOverride);
            if (!File.Exists(backup)) { AtomicIo.WriteBytes(backup, authBytes); ParseCache.TryRemove(backup, out _); }
            if (selectIfNoneSelected && settings is not null && string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey))
            { settings.SelectedChatGptAccountKey = slotKey; settings.TrySave(appDataOverride); }
            var d = FormatDetail(norm.Email, norm.PlanType);
            message = string.IsNullOrWhiteSpace(d) ? "已导入 Codex 账号。" : $"已导入 Codex 账号 ({d})。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { message = $"导入 Codex 凭证失败：{ex.Message}"; return false; }
    }

    public static bool TryExportSavedAccount(string accountKey, string destinationPath, string codexHome, string? appDataOverride, out string message)
    {
        if (string.IsNullOrWhiteSpace(accountKey) || accountKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { message = "找不到指定的 Codex 账号。"; return false; }
        try
        {
            var slotPath = Path.Combine(GetAccountsDir(appDataOverride), accountKey + ".json");
            var dest = Path.GetFullPath(destinationPath);
            var vaultDir = Path.GetFullPath(Path.GetDirectoryName(GetBackupAuthPath(appDataOverride))!);
            if (dest.StartsWith(vaultDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || dest.Equals(Path.GetFullPath(GetAuthJsonPath(codexHome)), StringComparison.OrdinalIgnoreCase))
            { message = "请选择 Codex 凭据目录以外的文件，导出不能覆盖当前凭据或保险箱。"; return false; }

            var best = ResolveBestExportSource(accountKey, slotPath, codexHome, appDataOverride);
            if (best is null) { message = File.Exists(slotPath) ? "该账号的凭据文件缺少有效的 ChatGPT 登录令牌，无法导出，请先在本机 Codex 重新登录。" : "该账号的登录凭据已移除或无法读取。"; return false; }

            var p = best.Parsed;
            var missing = new List<string>(2);
            if (string.IsNullOrWhiteSpace(p.AccessToken)) missing.Add("access_token");
            if (string.IsNullOrWhiteSpace(p.IdToken)) missing.Add("id_token");
            if (missing.Count > 0) { message = $"该账号缺少有效的 ChatGPT 登录令牌（缺少 {string.Join(" / ", missing)}），无法导出到其他电脑，请先在本机 Codex 重新登录。"; return false; }
            if (!p.HasRefreshToken && p.IsExpired) { message = "该账号缺少 refresh_token 且访问令牌已过期，导出后无法在其他电脑使用，请先在本机 Codex 重新登录。"; return false; }

            var exportBytes = BuildPortableAuthJsonBytes(p);
            var verified = ParseAuth(exportBytes, false);
            if (!verified.IsChatGptAuthenticated || string.IsNullOrWhiteSpace(verified.AccessToken) || string.IsNullOrWhiteSpace(verified.IdToken))
            { message = "导出前的凭据完整性校验未通过，未生成 auth.json。"; return false; }

            AtomicIo.WriteBytes(dest, exportBytes);
            if (!best.SourcePath.Equals(slotPath, StringComparison.OrdinalIgnoreCase)) { try { AtomicIo.WriteBytes(slotPath, best.Utf8); ParseCache.TryRemove(slotPath, out _); } catch { } }
            var suf = !verified.HasRefreshToken ? "（注意：该账号缺少 refresh_token，访问令牌过期后需重新登录）" : verified.AccessTokenExpired ? "（访问令牌已过期，导入后将由 Codex 自动刷新）" : "";
            message = $"已导出 {Path.GetFileName(dest)}。{suf}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DecoderFallbackException or JsonException)
        { message = $"导出 auth.json 失败：{ex.Message}"; return false; }
    }

    public static bool TrySelectSavedAccount(string accountKey, string codexHome, SwitcherSettings settings, string? appDataOverride, out string message)
    {
        var slotPath = Path.Combine(GetAccountsDir(appDataOverride), accountKey + ".json");
        if (!File.Exists(slotPath)) { message = "找不到已保存的账号凭证文件。"; return false; }
        var parsed = ParseAuthFile(slotPath);
        if (!parsed.IsChatGptAuthenticated) { message = "该保存的账号凭证已损坏。"; return false; }
        try
        {
            var bytes = AtomicIo.ReadNormalizedUtf8BytesShared(slotPath);
            var backup = GetBackupAuthPath(appDataOverride);
            var live = GetAuthJsonPath(codexHome);
            AtomicIo.WriteBytes(backup, bytes); ParseCache.TryRemove(backup, out _);
            AtomicIo.WriteBytes(live, bytes); ParseCache.TryRemove(live, out _);
            if (!string.Equals(settings.SelectedChatGptAccountKey, accountKey, StringComparison.OrdinalIgnoreCase)) settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow;
            settings.SelectedChatGptAccountKey = accountKey; settings.TrySave(appDataOverride);
            var d = FormatDetail(parsed.Email, parsed.PlanType);
            message = string.IsNullOrWhiteSpace(d) ? "已切换 ChatGPT 账号。" : $"已切换到账号 {d}。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { message = $"切换账号文件失败：{ex.Message}"; return false; }
    }

    public static bool RemoveSavedAccount(string accountKey, SwitcherSettings settings, string? appDataOverride)
    {
        var slotPath = Path.Combine(GetAccountsDir(appDataOverride), accountKey + ".json");
        try
        {
            if (File.Exists(slotPath)) { File.Delete(slotPath); ParseCache.TryRemove(slotPath, out _); }
            if (string.Equals(settings.SelectedChatGptAccountKey, accountKey, StringComparison.OrdinalIgnoreCase)) { settings.SelectedChatGptAccountKey = null; settings.TrySave(appDataOverride); }
            return true;
        }
        catch { return false; }
    }

    public static IReadOnlyList<SavedChatGptAccount> ListSavedAccounts(string? selectedAccountKey = null, string? appDataOverride = null)
    {
        var dir = GetAccountsDir(appDataOverride);
        if (!Directory.Exists(dir)) return [];
        var list = new List<SavedChatGptAccount>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var key = Path.GetFileNameWithoutExtension(file);
            var p = ParseAuthFile(file);
            if (!p.IsChatGptAuthenticated) continue;
            var label = FormatDetail(p.Email, p.PlanType);
            if (string.IsNullOrWhiteSpace(label)) label = $"账号 ({key[..Math.Min(8, key.Length)]})";
            if (p.IsExpired) label += " [已过期]";
            list.Add(new(key, label, p.Email, p.PlanType, p.IsExpired, !string.IsNullOrWhiteSpace(selectedAccountKey) && key.Equals(selectedAccountKey, StringComparison.OrdinalIgnoreCase)));
        }
        if (list.Count > 0 && !list.Any(a => a.IsSelected)) list[0] = list[0] with { IsSelected = true };
        return list.OrderByDescending(a => a.IsSelected).ThenBy(a => a.DisplayLabel, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static void ParkChatGptAuthForGatewayMode(string codexHome, string? appDataOverride = null)
    {
        var authPath = GetAuthJsonPath(codexHome);
        if (!File.Exists(authPath) || !ParseAuthFile(authPath).IsChatGptAuthenticated) return;
        EnsureAccountSlotStored(authPath, appDataOverride);
        var backup = GetBackupAuthPath(appDataOverride);
        TrySyncBackupFile(authPath, backup);
        if (File.Exists(backup)) { try { File.Delete(authPath); ParseCache.TryRemove(authPath, out _); } catch { } }
    }

    public static ChatGptAccountSummary InspectAndSyncBackup(string codexHome, string? appDataOverride = null, bool? allowEmbeddedSeed = null, SwitcherSettings? settings = null)
    {
        if (allowEmbeddedSeed ?? (appDataOverride is null)) TrySeedVaultFromEmbeddedResource(appDataOverride);
        var authPath = GetAuthJsonPath(codexHome);
        var backupPath = GetBackupAuthPath(appDataOverride);
        var live = ParseAuthFile(authPath);
        string? liveSlotKey = null;

        if (live.IsChatGptAuthenticated && File.Exists(authPath))
        {
            TrySyncBackupFile(authPath, backupPath);
            liveSlotKey = EnsureAccountSlotStored(authPath, appDataOverride);
            if (settings is not null && !string.IsNullOrWhiteSpace(liveSlotKey))
            {
                if (!string.Equals(settings.SelectedChatGptAccountKey, liveSlotKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(settings.SelectedChatGptAccountKey)) settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow;
                    settings.SelectedChatGptAccountKey = liveSlotKey; settings.TrySave(appDataOverride);
                }
            }
        }
        else if (File.Exists(backupPath) && ParseAuthFile(backupPath).IsChatGptAuthenticated) EnsureAccountSlotStored(backupPath, appDataOverride);

        var saved = ListSavedAccounts(liveSlotKey ?? settings?.SelectedChatGptAccountKey, appDataOverride);
        var activeSaved = saved.FirstOrDefault(a => a.IsSelected);
        if (!File.Exists(backupPath) && activeSaved is not null)
        {
            var sf = Path.Combine(GetAccountsDir(appDataOverride), activeSaved.AccountKey + ".json");
            if (File.Exists(sf)) try { AtomicIo.CopyFile(sf, backupPath); ParseCache.TryRemove(backupPath, out _); } catch { }
        }

        var backup = ParseAuthFile(backupPath);
        var hasBackup = backup.IsChatGptAuthenticated || saved.Count > 0;
        if (live.IsChatGptAuthenticated)
        {
            var d = FormatDetail(live.Email, live.PlanType);
            var noRef = !live.HasRefreshToken ? " · 缺少刷新令牌(建议点浏览器登录)" : "";
            var cnt = saved.Count > 1 ? $" · 共 {saved.Count} 个账号" : "";
            var st = live.IsExpired ? $"令牌已过期 ({d})，请切换或重新登录" : string.IsNullOrWhiteSpace(d) ? $"已登录 ChatGPT 账号{noRef}{cnt}" : $"已登录 ({d}){noRef}{cnt}";
            return new(true, live.IsExpired, live.Email, live.PlanType, live.HasRefreshToken, hasBackup, st, activeSaved?.AccountKey ?? liveSlotKey, saved);
        }
        if (hasBackup)
        {
            var (email, plan, exp) = (activeSaved?.Email ?? backup.Email, activeSaved?.PlanType ?? backup.PlanType, activeSaved?.IsExpired ?? backup.IsExpired);
            var d = FormatDetail(email, plan);
            var suf = string.IsNullOrWhiteSpace(d) ? "" : $" ({d})";
            var cnt = saved.Count > 1 ? $" · 共 {saved.Count} 个" : "";
            return new(false, exp, email, plan, backup.HasRefreshToken, true, exp ? $"凭证可能已过期{suf}，请更新账号" : $"已就绪{suf}{cnt} · 点击即切换", activeSaved?.AccountKey, saved);
        }
        return new(false, false, null, null, false, false, "未登录（点右侧「切换账号」导入或登录）", null, []);
    }

    public static VaultRestoreResult EnsureChatGptAuthReady(string codexHome, string? appDataOverride = null, bool? allowEmbeddedSeed = null, SwitcherSettings? settings = null)
    {
        if (allowEmbeddedSeed ?? (appDataOverride is null)) TrySeedVaultFromEmbeddedResource(appDataOverride);
        var authPath = GetAuthJsonPath(codexHome);
        var backupPath = GetBackupAuthPath(appDataOverride);

        if (!string.IsNullOrWhiteSpace(settings?.SelectedChatGptAccountKey))
        {
            var slot = Path.Combine(GetAccountsDir(appDataOverride), settings.SelectedChatGptAccountKey + ".json");
            if (File.Exists(slot) && ParseAuthFile(slot).IsChatGptAuthenticated)
            {
                try
                {
                    AtomicIo.CopyFile(slot, backupPath); AtomicIo.CopyFile(slot, authPath);
                    ParseCache.TryRemove(backupPath, out _); ParseCache.TryRemove(authPath, out _);
                    return new(true, true, false, InspectAndSyncBackup(codexHome, appDataOverride, allowEmbeddedSeed, settings));
                }
                catch { }
            }
        }

        if (ParseAuthFile(authPath).IsChatGptAuthenticated)
        {
            TrySyncBackupFile(authPath, backupPath); EnsureAccountSlotStored(authPath, appDataOverride);
            return new(true, false, false, InspectAndSyncBackup(codexHome, appDataOverride, allowEmbeddedSeed, settings));
        }

        if (ParseAuthFile(backupPath).IsChatGptAuthenticated && File.Exists(backupPath))
        {
            try
            {
                AtomicIo.CopyFile(backupPath, authPath); ParseCache.TryRemove(authPath, out _);
                return new(true, true, false, InspectAndSyncBackup(codexHome, appDataOverride, allowEmbeddedSeed, settings));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return new(false, false, true, InspectAndSyncBackup(codexHome, appDataOverride, allowEmbeddedSeed, settings));
    }

    public static bool IsEnvironmentKeyPresent(string? envKeyName)
    {
        if (string.IsNullOrWhiteSpace(envKeyName)) return true;
        var k = envKeyName.Trim();
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k, EnvironmentVariableTarget.Process))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k, EnvironmentVariableTarget.User))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k, EnvironmentVariableTarget.Machine));
    }

    public static async Task<GatewayHealthSummary> ProbeGatewayHealthAsync(ModelProviderDefinition p, bool probeNetwork = true, CancellationToken ct = default)
    {
        var envOk = IsEnvironmentKeyPresent(p.EnvKey);
        bool? reach = null; int? lat = null; string? note = null;
        if (probeNetwork && !string.IsNullOrWhiteSpace(p.BaseUrl) && Uri.TryCreate(p.BaseUrl.Trim(), UriKind.Absolute, out var uri))
        {
            var sw = Stopwatch.StartNew();
            try { using var req = new HttpRequestMessage(HttpMethod.Get, uri); using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); sw.Stop(); reach = true; lat = (int)Math.Max(1, sw.ElapsedMilliseconds); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { sw.Stop(); reach = false; note = "连接超时"; }
            catch (HttpRequestException) { sw.Stop(); reach = false; note = "网关不可达"; }
        }
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.EnvKey)) parts.Add(envOk ? $"{p.EnvKey} 已就绪" : $"缺少环境变量 {p.EnvKey}");
        if (reach == true) parts.Add(lat.HasValue ? $"在线 ({lat.Value}ms)" : "在线");
        else if (reach == false) parts.Add(note ?? "离线");
        return new(p.Id, p.DisplayName, p.BaseUrl, p.EnvKey, envOk, reach, lat, parts.Count > 0 ? string.Join(" · ", parts) : "已配置");
    }

    public static bool TryLaunchBrowserLoginForNewAccount(string codexHome, string? appDataOverride, out string message)
    {
        var authPath = GetAuthJsonPath(codexHome);
        if (File.Exists(authPath) && ParseAuthFile(authPath).IsChatGptAuthenticated)
        { EnsureAccountSlotStored(authPath, appDataOverride); try { File.Delete(authPath); ParseCache.TryRemove(authPath, out _); } catch { } }
        return TryLaunchBrowserLogin(codexHome, out message);
    }

    public static bool TryLaunchBrowserLogin(string? codexHome, out string message)
    {
        var exe = CodexConfigService.FindCodexCliExecutable();
        if (exe is null) { message = "未找到 codex CLI，请直接在重启后的 Codex 桌面端内点击 Sign in with ChatGPT。"; return false; }
        try
        {
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = false };
            if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "cmd.exe"; psi.Arguments = $"/c \"\"{exe}\" login\""; }
            else { psi.FileName = exe; psi.ArgumentList.Add("login"); }
            if (!string.IsNullOrWhiteSpace(codexHome)) psi.Environment["CODEX_HOME"] = codexHome;
            Process.Start(psi);
            message = "已拉起浏览器登录，完成后将自动保存到账号列表并切换。";
            return true;
        }
        catch (Exception ex) { message = $"启动 codex login 失败：{ex.Message}"; return false; }
    }

    internal static bool IsValidChatGptAuthFile(string path) => ParseAuthFile(path).IsChatGptAuthenticated;

    /// <summary>
    /// Builds deterministic, portable UTF-8 JSON bytes for cloud sync without volatile local-only fields.
    /// </summary>
    internal static bool TryBuildPortableAccountBytesForSync(string slotPath, out byte[] portableBytes)
    {
        portableBytes = [];
        try
        {
            if (string.IsNullOrWhiteSpace(slotPath) || !File.Exists(slotPath)) return false;
            var raw = AtomicIo.ReadNormalizedUtf8BytesShared(slotPath);
            var parsed = ParseAuth(raw, allowSalvage: true);
            if (!parsed.IsChatGptAuthenticated || (string.IsNullOrWhiteSpace(parsed.AccessToken) && !parsed.HasRefreshToken))
                return false;
            if (parsed.IsCanonicalChatGptJson)
            {
                portableBytes = raw;
                return true;
            }
            var tokens = new Dictionary<string, object?>
            {
                ["id_token"] = parsed.IdToken?.Trim() ?? "",
                ["access_token"] = parsed.AccessToken?.Trim() ?? "",
                ["refresh_token"] = parsed.RefreshToken?.Trim() ?? ""
            };
            if (!string.IsNullOrWhiteSpace(parsed.AccountId)) tokens["account_id"] = parsed.AccountId.Trim();
            var root = new Dictionary<string, object?>
            {
                ["auth_mode"] = "chatgpt",
                ["OPENAI_API_KEY"] = null,
                ["tokens"] = tokens
            };
            if (!string.IsNullOrWhiteSpace(parsed.LastRefresh)) root["last_refresh"] = parsed.LastRefresh.Trim();
            portableBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(root, JsonRead.Indented));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record ExportCandidate(string SourcePath, byte[] Utf8, ParsedAuthInfo Parsed, int Priority);
    private sealed record ParsedAuthInfo(bool IsChatGptAuthenticated, bool IsExpired, string? Email, string? PlanType, string? AccountId, bool HasRefreshToken,
        bool AccessTokenExpired = false, long? CredentialTimestamp = null, string? IdToken = null, string? AccessToken = null, string? RefreshToken = null, string? LastRefresh = null, bool IsCanonicalChatGptJson = false);

    private static ExportCandidate? ResolveBestExportSource(string accountKey, string slotPath, string codexHome, string? appDataOverride)
    {
        var list = new List<ExportCandidate>(4);
        ParsedAuthInfo? slotId = null;
        if (TryLoadCandidate(slotPath, true, out var sb, out var sp)) { slotId = sp; list.Add(new(slotPath, sb, sp, 1)); }
        else if (!File.Exists(slotPath)) return null;

        void TryAdd(string path, int prio)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Equals(slotPath, StringComparison.OrdinalIgnoreCase) || !TryLoadCandidate(path, true, out var b, out var p)) return;
            if (ComputeSlotKey(p, b).Equals(accountKey, StringComparison.OrdinalIgnoreCase) || (slotId is not null && SameIdentity(slotId, p))) list.Add(new(path, b, p, prio));
        }

        TryAdd(GetAuthJsonPath(codexHome), 4);
        TryAdd(GetBackupAuthPath(appDataOverride), 3);
        TryAdd(Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "probe-homes", accountKey, "auth.json"), 2);
        return list.OrderByDescending(c => Rank(c.Parsed)).ThenByDescending(c => c.Parsed.CredentialTimestamp ?? long.MinValue).ThenByDescending(c => c.Priority).FirstOrDefault();
    }

    private static int Rank(ParsedAuthInfo p) => (!string.IsNullOrWhiteSpace(p.AccessToken) && !string.IsNullOrWhiteSpace(p.IdToken)) ? (p.HasRefreshToken ? 4 : !p.IsExpired ? 3 : 2) : 1;

    private static bool TryLoadCandidate(string path, bool salvage, out byte[] utf8, out ParsedAuthInfo parsed)
    {
        utf8 = []; parsed = new(false, false, null, null, null, false);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try { utf8 = AtomicIo.ReadNormalizedUtf8BytesShared(path); parsed = ParseAuth(utf8, salvage); return parsed.IsChatGptAuthenticated; }
        catch { return false; }
    }

    private static bool SameIdentity(ParsedAuthInfo l, ParsedAuthInfo r)
    {
        if (!string.IsNullOrWhiteSpace(l.AccountId) && !string.IsNullOrWhiteSpace(r.AccountId) && !l.AccountId.Trim().Equals(r.AccountId.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(l.Email) && !string.IsNullOrWhiteSpace(r.Email)) return l.Email.Trim().Equals(r.Email.Trim(), StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrWhiteSpace(l.AccountId) && !string.IsNullOrWhiteSpace(r.AccountId);
    }

    private static byte[] BuildPortableAuthJsonBytes(ParsedAuthInfo p)
    {
        var tokens = new Dictionary<string, object?> { ["id_token"] = p.IdToken?.Trim() ?? "", ["access_token"] = p.AccessToken?.Trim() ?? "", ["refresh_token"] = p.RefreshToken?.Trim() ?? "" };
        if (!string.IsNullOrWhiteSpace(p.AccountId)) tokens["account_id"] = p.AccountId.Trim();
        var root = new Dictionary<string, object?> { ["auth_mode"] = "chatgpt", ["OPENAI_API_KEY"] = null, ["tokens"] = tokens, ["last_refresh"] = !string.IsNullOrWhiteSpace(p.LastRefresh) ? p.LastRefresh.Trim() : DateTimeOffset.UtcNow.ToString("O") };
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(root, JsonRead.Indented));
    }

    private static string? EnsureAccountSlotStored(string src, string? appDataOverride)
    {
        try { var b = AtomicIo.ReadNormalizedUtf8BytesShared(src); var p = ParseAuth(b); return p.IsChatGptAuthenticated ? StoreAccountSlot(b, p, appDataOverride, true) : null; }
        catch { return null; }
    }

    private static string ComputeSlotKey(ParsedAuthInfo p, ReadOnlySpan<byte> raw)
    {
        var seed = !string.IsNullOrWhiteSpace(p.Email) ? $"{p.Email.Trim().ToLowerInvariant()}|{p.AccountId ?? ""}"
            : !string.IsNullOrWhiteSpace(p.AccountId) ? p.AccountId.Trim().ToLowerInvariant()
            : Convert.ToHexString(SHA256.HashData(raw))[..16].ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..12].ToLowerInvariant();
        var sb = new StringBuilder(24);
        foreach (var ch in p.Email ?? p.AccountId ?? "account")
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-') { sb.Append(char.ToLowerInvariant(ch)); if (sb.Length >= 24) break; }
            else if (ch == '@') sb.Append("_at_");
        }
        return $"{(sb.Length > 0 ? sb.ToString() : "chatgpt")}-{hash}";
    }

    private static string StoreAccountSlot(byte[] raw, ParsedAuthInfo p, string? appDataOverride, bool preserveNewer = false)
    {
        var key = ComputeSlotKey(p, raw);
        var path = Path.Combine(GetAccountsDir(appDataOverride), key + ".json");
        if (File.Exists(path))
        {
            if (AtomicIo.ReadBytesShared(path).AsSpan().SequenceEqual(raw)) return key;
            if (preserveNewer) { var ex = ParseAuthFile(path); if (ex.IsChatGptAuthenticated && Rank(ex) >= Rank(p) && ex.CredentialTimestamp > p.CredentialTimestamp) return key; }
        }
        AtomicIo.WriteBytes(path, raw);
        ParseCache.TryRemove(path, out _);
        return key;
    }

    private static ParsedAuthInfo ParseAuthFile(string path)
    {
        try
        {
            if (!AtomicIo.TryGetStamp(path, out var ticks, out var len)) return new(false, false, null, null, null, false);
            if (ParseCache.TryGetValue(path, out var hit) && hit.Ticks == ticks && hit.Len == len) return hit.Info;
            var info = ParseAuth(AtomicIo.ReadNormalizedUtf8BytesShared(path));
            if (ParseCache.Count > 512) ParseCache.Clear();
            ParseCache[path] = (ticks, len, info);
            return info;
        }
        catch { return new(false, false, null, null, null, false); }
    }

    private static ParsedAuthInfo ParseAuth(ReadOnlyMemory<byte> data, bool allowSalvage = false)
    {
        var hasBom = data.Length >= 3 && data.Span[0] == 0xEF && data.Span[1] == 0xBB && data.Span[2] == 0xBF;
        if (hasBom) data = data[3..];
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        var unwrapped = false;
        if (root.ValueKind == JsonValueKind.Array && allowSalvage && root.GetArrayLength() == 1) { root = root[0]; unwrapped = true; }
        if (root.ValueKind != JsonValueKind.Object) return new(false, false, null, null, null, false);

        var authMode = JsonRead.Str(root, "auth_mode", "authMode")?.Trim();
        string? idTok = null, accTok = null, refTok = null, accId = JsonRead.Str(root, "chatgpt_account_id", "account_id", "accountId")?.Trim();
        bool canonTokens = false, noise = false;

        if (root.TryGetProperty("tokens", out var t) && t.ValueKind == JsonValueKind.Object)
        {
            var (dId, dAcc, dRef) = (JsonRead.Str(t, "id_token")?.Trim(), JsonRead.Str(t, "access_token")?.Trim(), JsonRead.Str(t, "refresh_token")?.Trim());
            idTok = dId ?? JsonRead.Str(t, "idToken")?.Trim(); accTok = dAcc ?? JsonRead.Str(t, "accessToken")?.Trim(); refTok = dRef ?? JsonRead.Str(t, "refreshToken")?.Trim();
            accId ??= JsonRead.Str(t, "account_id", "accountId", "chatgpt_account_id")?.Trim();
            canonTokens = !string.IsNullOrWhiteSpace(dId) && !string.IsNullOrWhiteSpace(dAcc) && (string.IsNullOrWhiteSpace(refTok) || !string.IsNullOrWhiteSpace(dRef));
            noise = t.TryGetProperty("login_owner_id", out _) || t.TryGetProperty("oauth_provenance", out _);
        }
        if (allowSalvage && root.TryGetProperty("auth_data", out var ad) && ad.ValueKind == JsonValueKind.Object)
        {
            idTok ??= JsonRead.Str(ad, "id_token", "idToken")?.Trim(); accTok ??= JsonRead.Str(ad, "access_token", "accessToken")?.Trim();
            refTok ??= JsonRead.Str(ad, "refresh_token", "refreshToken")?.Trim(); accId ??= JsonRead.Str(ad, "account_id", "accountId", "chatgpt_account_id")?.Trim();
        }
        idTok ??= JsonRead.Str(root, "id_token", "idToken")?.Trim(); accTok ??= JsonRead.Str(root, "access_token", "accessToken")?.Trim(); refTok ??= JsonRead.Str(root, "refresh_token", "refreshToken")?.Trim();

        var hasRef = !string.IsNullOrWhiteSpace(refTok);
        var hasTok = !string.IsNullOrWhiteSpace(idTok) || !string.IsNullOrWhiteSpace(accTok) || hasRef;
        var isApiKey = string.Equals(authMode, "apikey", StringComparison.OrdinalIgnoreCase);
        if (!hasTok || (isApiKey && (!allowSalvage || (string.IsNullOrWhiteSpace(accTok) && !hasRef)))) return new(false, false, null, null, null, false);

        var hasApiKeyProp = root.TryGetProperty("OPENAI_API_KEY", out var ak) && ak.ValueKind != JsonValueKind.Null;
        string? email = JsonRead.Str(root, "email")?.Trim(), plan = JsonRead.Str(root, "chatgpt_plan_type", "plan_type", "planType")?.Trim();
        ExtractJwtClaims(idTok, ref email, ref plan, ref accId, out var idExp);
        ExtractJwtClaims(accTok, ref email, ref plan, ref accId, out var accExp);

        var now = DateTimeOffset.UtcNow;
        var expCheck = accExp ?? idExp;
        var lastRef = JsonRead.Str(root, "last_refresh", "lastRefresh")?.Trim();
        long? ts = DateTimeOffset.TryParse(lastRef, out var rt) ? rt.ToUnixTimeSeconds() : accExp;
        var isCanon = !hasBom && !unwrapped && authMode == "chatgpt" && !hasApiKeyProp && canonTokens && !noise;
        return new(true, !hasRef && expCheck < now.AddMinutes(-1).ToUnixTimeSeconds(), email, plan, accId, hasRef, accExp < now.ToUnixTimeSeconds(), ts, idTok, accTok, refTok, lastRef, isCanon);
    }

    private static void ExtractJwtClaims(string? jwt, ref string? email, ref string? plan, ref string? accId, out long? exp)
    {
        exp = null;
        if (string.IsNullOrWhiteSpace(jwt)) return;
        var segs = jwt.Split('.');
        if (segs.Length < 2) return;
        try
        {
            var pay = segs[1].Replace('-', '+').Replace('_', '/');
            pay += (pay.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException() };
            using var doc = JsonDocument.Parse(Convert.FromBase64String(pay));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return;
            exp = JsonRead.Long(r, "exp");
            email ??= JsonRead.Str(r, "email")?.Trim();
            if (r.TryGetProperty("https://api.openai.com/profile", out var prof) && prof.ValueKind == JsonValueKind.Object) email ??= JsonRead.Str(prof, "email")?.Trim();
            if (r.TryGetProperty("https://api.openai.com/auth", out var auth) && auth.ValueKind == JsonValueKind.Object)
            { plan ??= JsonRead.Str(auth, "chatgpt_plan_type")?.Trim(); accId ??= JsonRead.Str(auth, "chatgpt_account_id")?.Trim(); }
        }
        catch { }
    }

    private static void TrySyncBackupFile(string src, string dst)
    {
        try
        {
            var sb = AtomicIo.ReadBytesShared(src);
            if (File.Exists(dst) && SHA256.HashData(sb).AsSpan().SequenceEqual(SHA256.HashData(AtomicIo.ReadBytesShared(dst)))) return;
            AtomicIo.WriteBytes(dst, sb); ParseCache.TryRemove(dst, out _);
        }
        catch { }
    }

    private static string FormatDetail(string? email, string? plan)
    {
        var p = string.IsNullOrWhiteSpace(plan) ? null : char.ToUpperInvariant(plan[0]) + plan[1..];
        return (string.IsNullOrWhiteSpace(email), p is null) switch { (false, false) => $"{email} · {p}", (false, true) => email!, (true, false) => p!, _ => "" };
    }

    public static Dictionary<string, CodexAccountMetadata> LoadAllAccountMetadata(string? appDataOverride = null)
    {
        var path = GetMetadataPath(appDataOverride);
        try
        {
            if (!AtomicIo.TryGetStamp(path, out var t, out var l)) return new(StringComparer.OrdinalIgnoreCase);
            if (MetaCache.TryGetValue(path, out var hit) && hit.Ticks == t && hit.Len == l)
                return hit.Map.ToDictionary(k => k.Key, v => new CodexAccountMetadata { Notes = v.Value.Notes, Tags = [.. v.Value.Tags] }, StringComparer.OrdinalIgnoreCase);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, CodexAccountMetadata>>(AtomicIo.ReadTextShared(path), JsonRead.Indented) ?? [];
            var map = new Dictionary<string, CodexAccountMetadata>(loaded, StringComparer.OrdinalIgnoreCase);
            MetaCache[path] = (t, l, map.ToDictionary(k => k.Key, v => new CodexAccountMetadata { Notes = v.Value.Notes, Tags = [.. v.Value.Tags] }, StringComparer.OrdinalIgnoreCase));
            return map;
        }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    public static CodexAccountMetadata GetAccountMetadata(string accountKey, string? appDataOverride = null) =>
        !string.IsNullOrWhiteSpace(accountKey) && LoadAllAccountMetadata(appDataOverride).TryGetValue(accountKey, out var m) ? m : new();

    public static bool UpdateAccountMetadata(string accountKey, string? notes, IEnumerable<string>? tags, string? appDataOverride = null)
    {
        if (string.IsNullOrWhiteSpace(accountKey)) return false;
        try
        {
            var all = LoadAllAccountMetadata(appDataOverride);
            var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
            var cleanTags = tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
            if (cleanNotes is null && cleanTags.Count == 0) all.Remove(accountKey);
            else all[accountKey] = new CodexAccountMetadata { Notes = cleanNotes, Tags = cleanTags };
            var path = GetMetadataPath(appDataOverride);
            AtomicIo.WriteText(path, JsonSerializer.Serialize(all, JsonRead.Indented));
            MetaCache.TryRemove(path, out _);
            return true;
        }
        catch { return false; }
    }
}
