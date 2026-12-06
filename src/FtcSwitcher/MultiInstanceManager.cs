using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal enum MultiInstanceAppKind
{
    Codex = 0,
    Antigravity = 1,
    CustomApp = 2
}

internal sealed class MultiInstanceProfile
{
    public string InstanceId { get; set; } = string.Empty;
    public MultiInstanceAppKind AppKind { get; set; } = MultiInstanceAppKind.Antigravity;
    public string Name { get; set; } = string.Empty;
    public string? BoundAccountKey { get; set; }
    public string? BoundAccountLabel { get; set; }
    public string? BoundGatewayProviderId { get; set; }
    public string? CustomExecutablePath { get; set; }
    public string? ExtraArguments { get; set; }
    public string UserDataDir { get; set; } = string.Empty;
    public string IsolatedHomeDir { get; set; } = string.Empty;
    public int? LastPid { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLaunchedAtUtc { get; set; }
}

internal sealed record MultiInstanceRuntimeView(
    MultiInstanceProfile Profile,
    bool IsRunning,
    int? RunningPid)
{
    public string AppBadgeText => Profile.AppKind switch
    {
        MultiInstanceAppKind.Codex => "Codex",
        MultiInstanceAppKind.Antigravity => "反重力",
        _ => "自定义"
    };

    public string BindingSummary
    {
        get
        {
            if (Profile.AppKind == MultiInstanceAppKind.Codex)
            {
                if (!string.IsNullOrWhiteSpace(Profile.BoundGatewayProviderId))
                {
                    return $"网关: {Profile.BoundGatewayProviderId}";
                }

                return !string.IsNullOrWhiteSpace(Profile.BoundAccountLabel)
                    ? $"账号: {Profile.BoundAccountLabel}"
                    : "独立 Codex 实例";
            }

            if (Profile.AppKind == MultiInstanceAppKind.Antigravity)
            {
                return !string.IsNullOrWhiteSpace(Profile.BoundAccountLabel)
                    ? $"账号: {Profile.BoundAccountLabel}"
                    : "独立反重力实例";
            }

            return !string.IsNullOrWhiteSpace(Profile.CustomExecutablePath)
                ? Path.GetFileName(Profile.CustomExecutablePath)
                : "自定义应用";
        }
    }
}

internal sealed record MultiInstanceActionResult(
    bool Success,
    string Message,
    MultiInstanceProfile? Profile = null,
    int? LaunchedPid = null);

/// <summary>
/// Manages isolated multi-instance profiles for Codex Desktop, Antigravity (2.0 / IDE), and arbitrary Windows apps.
/// Each instance owns an isolated `--user-data-dir` (bypassing Chromium/Electron single-instance lockfiles)
/// plus an isolated credential home (`CODEX_HOME` for Codex, `GEMINI_HOME` + `state.vscdb` + `app_storage.json` for Antigravity).
/// </summary>
internal static class MultiInstanceManager
{
    private const int SwRestore = 9;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly object RegistryLock = new();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public static string GetInstancesRoot(string? appDataOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "instances");

    public static string GetRegistryPath(string? appDataOverride = null) =>
        Path.Combine(GetInstancesRoot(appDataOverride), "instances.json");

    public static List<MultiInstanceProfile> LoadProfiles(string? appDataOverride = null)
    {
        lock (RegistryLock)
        {
            var path = GetRegistryPath(appDataOverride);
            try
            {
                if (!File.Exists(path))
                {
                    return [];
                }

                var json = File.ReadAllText(path, Encoding.UTF8);
                return JsonSerializer.Deserialize<List<MultiInstanceProfile>>(json, JsonOptions) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public static void SaveProfiles(List<MultiInstanceProfile> profiles, string? appDataOverride = null)
    {
        lock (RegistryLock)
        {
            var path = GetRegistryPath(appDataOverride);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var temp = path + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(profiles, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
    }

    public static IReadOnlyList<MultiInstanceRuntimeView> ListRuntimeViews(string? appDataOverride = null)
    {
        var profiles = LoadProfiles(appDataOverride);
        return profiles.Select(p =>
        {
            var running = IsProcessAlive(p.LastPid, p.AppKind, p.CustomExecutablePath);
            return new MultiInstanceRuntimeView(p, running, running ? p.LastPid : null);
        }).ToArray();
    }

    public static MultiInstanceProfile CreateOrGetProfile(
        MultiInstanceAppKind appKind,
        string name,
        string? boundAccountKey = null,
        string? boundAccountLabel = null,
        string? boundGatewayProviderId = null,
        string? customExePath = null,
        string? extraArgs = null,
        string? appDataOverride = null,
        bool reuseExistingForBinding = true)
    {
        var profiles = LoadProfiles(appDataOverride);

        if (reuseExistingForBinding && appKind != MultiInstanceAppKind.CustomApp)
        {
            var existing = profiles.FirstOrDefault(p =>
                p.AppKind == appKind
                && string.Equals(p.BoundAccountKey ?? string.Empty, boundAccountKey ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.BoundGatewayProviderId ?? string.Empty, boundGatewayProviderId ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(boundAccountLabel))
                {
                    existing.BoundAccountLabel = boundAccountLabel;
                    SaveProfiles(profiles, appDataOverride);
                }

                return existing;
            }
        }

        var kindSlug = appKind switch
        {
            MultiInstanceAppKind.Codex => "codex",
            MultiInstanceAppKind.Antigravity => "antigravity",
            _ => "custom"
        };
        var id = $"{kindSlug}-{Guid.NewGuid().ToString("N")[..8]}";
        var baseDir = Path.Combine(GetInstancesRoot(appDataOverride), kindSlug, id);

        var profile = new MultiInstanceProfile
        {
            InstanceId = id,
            AppKind = appKind,
            Name = string.IsNullOrWhiteSpace(name) ? $"{kindSlug} 实例 #{profiles.Count(p => p.AppKind == appKind) + 1}" : name.Trim(),
            BoundAccountKey = string.IsNullOrWhiteSpace(boundAccountKey) ? null : boundAccountKey.Trim(),
            BoundAccountLabel = string.IsNullOrWhiteSpace(boundAccountLabel) ? null : boundAccountLabel.Trim(),
            BoundGatewayProviderId = string.IsNullOrWhiteSpace(boundGatewayProviderId) ? null : boundGatewayProviderId.Trim(),
            CustomExecutablePath = string.IsNullOrWhiteSpace(customExePath) ? null : customExePath.Trim(),
            ExtraArguments = string.IsNullOrWhiteSpace(extraArgs) ? null : extraArgs.Trim(),
            UserDataDir = Path.Combine(baseDir, "user-data"),
            IsolatedHomeDir = Path.Combine(baseDir, appKind == MultiInstanceAppKind.Codex ? "codex-home" : "gemini-home"),
            CreatedAtUtc = DateTime.UtcNow
        };

        profiles.Add(profile);
        SaveProfiles(profiles, appDataOverride);
        return profile;
    }

    /// <summary>
    /// Prepares all isolated directories, config files, and bound account credentials for the profile
    /// without starting any process (fully unit-testable in isolated temp directories!).
    /// </summary>
    public static MultiInstanceActionResult PrepareInstanceEnvironment(
        MultiInstanceProfile profile,
        SwitcherSettings settings,
        string? sourceCodexHome = null,
        string? appDataOverride = null)
    {
        try
        {
            Directory.CreateDirectory(profile.UserDataDir);
            Directory.CreateDirectory(profile.IsolatedHomeDir);

            if (profile.AppKind == MultiInstanceAppKind.Codex)
            {
                return PrepareCodexInstance(profile, settings, sourceCodexHome, appDataOverride);
            }

            if (profile.AppKind == MultiInstanceAppKind.Antigravity)
            {
                return PrepareAntigravityInstance(profile, appDataOverride);
            }

            return new MultiInstanceActionResult(true, $"已就绪自定义实例目录：{profile.UserDataDir}", profile);
        }
        catch (Exception ex)
        {
            return new MultiInstanceActionResult(false, $"准备多开实例环境失败：{ex.Message}", profile);
        }
    }

    public static async Task<MultiInstanceActionResult> LaunchInstanceAsync(
        string instanceId,
        SwitcherSettings settings,
        string? sourceCodexHome = null,
        string? appDataOverride = null,
        bool syncAntigravityKeyringOnLaunch = true,
        bool refreshAntigravityToken = true,
        CancellationToken cancellationToken = default)
    {
        var profiles = LoadProfiles(appDataOverride);
        var profile = profiles.FirstOrDefault(p => p.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return new MultiInstanceActionResult(false, $"找不到多开实例：{instanceId}");
        }

        if (IsProcessAlive(profile.LastPid, profile.AppKind, profile.CustomExecutablePath))
        {
            TryFocusProcessWindow(profile.LastPid!.Value);
            return new MultiInstanceActionResult(
                true,
                $"实例「{profile.Name}」已在运行中 (PID {profile.LastPid})，已置顶窗口。",
                profile,
                profile.LastPid);
        }

        // Refresh Antigravity OAuth token before injecting if needed
        if (profile.AppKind == MultiInstanceAppKind.Antigravity
            && !string.IsNullOrWhiteSpace(profile.BoundAccountKey)
            && refreshAntigravityToken)
        {
            var rec = AntigravityVault.LoadAccount(profile.BoundAccountKey, appDataOverride);
            if (rec is not null
                && !rec.IsAccessTokenFresh
                && AntigravityOAuthService.HasConfiguredClient(rec.OAuthClientKey, appDataOverride))
            {
                var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenAsync(
                    rec.RefreshToken,
                    rec.OAuthClientKey,
                    cancellationToken,
                    appDataOverride).ConfigureAwait(false);
                if (tok is not null)
                {
                    rec.AccessToken = tok.AccessToken;
                    rec.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds;
                    rec.OAuthClientKey = tok.ClientKey;
                    if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) rec.RefreshToken = tok.RefreshToken;
                    if (!string.IsNullOrWhiteSpace(tok.IdToken)) rec.IdToken = tok.IdToken;
                    AntigravityVault.SaveAccount(rec, appDataOverride);
                }
                else if (!string.IsNullOrWhiteSpace(err))
                {
                    return new MultiInstanceActionResult(false, $"刷新反重力账号令牌失败：{err}", profile);
                }
            }
        }

        var prep = PrepareInstanceEnvironment(profile, settings, sourceCodexHome, appDataOverride);
        if (!prep.Success)
        {
            return prep;
        }

        // For Antigravity 2.0 native app, optionally align Windows Keyring right before spawning the new window
        // so the newly booted language_server signs in as the bound account while existing windows keep their live sessions.
        if (profile.AppKind == MultiInstanceAppKind.Antigravity
            && syncAntigravityKeyringOnLaunch
            && !string.IsNullOrWhiteSpace(profile.BoundAccountKey)
            && string.IsNullOrWhiteSpace(appDataOverride))
        {
            var rec = AntigravityVault.LoadAccount(profile.BoundAccountKey, appDataOverride);
            if (rec is not null)
            {
                AntigravityCredentialStore.ApplyAccountCredentials(rec, new AntigravityEnvironmentPaths(isolatedRoot: null));
            }
        }

        var startInfo = BuildLaunchProcessStartInfo(profile, out var resolveError);
        if (startInfo is null)
        {
            return new MultiInstanceActionResult(false, resolveError, profile);
        }

        try
        {
            var proc = Process.Start(startInfo);
            if (proc is null)
            {
                return new MultiInstanceActionResult(false, $"无法启动进程：{startInfo.FileName}", profile);
            }

            profile.LastPid = proc.Id;
            profile.LastLaunchedAtUtc = DateTime.UtcNow;
            SaveProfiles(profiles, appDataOverride);

            return new MultiInstanceActionResult(
                true,
                $"已启动多开实例「{profile.Name}」(PID {proc.Id})。",
                profile,
                proc.Id);
        }
        catch (Exception ex)
        {
            return new MultiInstanceActionResult(false, $"启动多开实例失败：{ex.Message}", profile);
        }
    }

    public static MultiInstanceActionResult StopInstance(string instanceId, string? appDataOverride = null)
    {
        var profiles = LoadProfiles(appDataOverride);
        var profile = profiles.FirstOrDefault(p => p.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return new MultiInstanceActionResult(false, $"找不到多开实例：{instanceId}");
        }

        if (!IsProcessAlive(profile.LastPid, profile.AppKind, profile.CustomExecutablePath))
        {
            profile.LastPid = null;
            SaveProfiles(profiles, appDataOverride);
            return new MultiInstanceActionResult(true, $"实例「{profile.Name}」当前未运行。", profile);
        }

        try
        {
            using var proc = Process.GetProcessById(profile.LastPid!.Value);
            proc.Kill(entireProcessTree: true);
            proc.WaitForExit(1500);
            profile.LastPid = null;
            SaveProfiles(profiles, appDataOverride);
            return new MultiInstanceActionResult(true, $"已停止实例「{profile.Name}」。", profile);
        }
        catch (Exception ex)
        {
            return new MultiInstanceActionResult(false, $"停止实例失败：{ex.Message}", profile);
        }
    }

    public static MultiInstanceActionResult DeleteInstance(
        string instanceId,
        bool deleteDataDirectory = true,
        string? appDataOverride = null)
    {
        var profiles = LoadProfiles(appDataOverride);
        var idx = profiles.FindIndex(p => p.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return new MultiInstanceActionResult(false, $"找不到多开实例：{instanceId}");
        }

        var profile = profiles[idx];
        if (IsProcessAlive(profile.LastPid, profile.AppKind, profile.CustomExecutablePath))
        {
            StopInstance(instanceId, appDataOverride);
            profiles = LoadProfiles(appDataOverride);
            idx = profiles.FindIndex(p => p.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        }

        if (idx >= 0)
        {
            profiles.RemoveAt(idx);
            SaveProfiles(profiles, appDataOverride);
        }

        if (deleteDataDirectory && !string.IsNullOrWhiteSpace(profile.UserDataDir))
        {
            var instanceFolder = Path.GetDirectoryName(profile.UserDataDir);
            if (!string.IsNullOrWhiteSpace(instanceFolder)
                && Directory.Exists(instanceFolder)
                && instanceFolder.StartsWith(GetInstancesRoot(appDataOverride), StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(instanceFolder, recursive: true); } catch { }
            }
        }

        return new MultiInstanceActionResult(true, $"已删除多开实例「{profile.Name}」。");
    }

    public static string? FindCodexDesktopExecutablePath()
    {
        // 1. Check WindowsApps\OpenAI.Codex_* for newest installed Codex.exe / ChatGPT.exe
        try
        {
            var winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            if (Directory.Exists(winApps))
            {
                foreach (var pkgDir in Directory.EnumerateDirectories(winApps, "OpenAI.Codex_*")
                             .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var codexExe = Path.Combine(pkgDir, "app", "Codex.exe");
                    if (File.Exists(codexExe)) return codexExe;
                    var chatGptExe = Path.Combine(pkgDir, "app", "ChatGPT.exe");
                    if (File.Exists(chatGptExe)) return chatGptExe;
                }
            }
        }
        catch
        {
        }

        // 2. Fallback: scan currently running Codex process
        try
        {
            foreach (var proc in Process.GetProcessesByName("Codex"))
            {
                using (proc)
                {
                    try
                    {
                        var path = proc.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    internal static ProcessStartInfo? BuildLaunchProcessStartInfo(
        MultiInstanceProfile profile,
        out string error)
    {
        error = string.Empty;
        string? exePath;

        if (profile.AppKind == MultiInstanceAppKind.Codex)
        {
            exePath = !string.IsNullOrWhiteSpace(profile.CustomExecutablePath) && File.Exists(profile.CustomExecutablePath)
                ? profile.CustomExecutablePath
                : FindCodexDesktopExecutablePath();
            if (string.IsNullOrWhiteSpace(exePath))
            {
                error = "未找到 Codex 桌面端可执行文件（Codex.exe）。";
                return null;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = false
            };
            psi.ArgumentList.Add($"--user-data-dir={profile.UserDataDir}");
            AppendExtraArguments(psi, profile.ExtraArguments);
            psi.Environment["CODEX_HOME"] = profile.IsolatedHomeDir;
            return psi;
        }

        if (profile.AppKind == MultiInstanceAppKind.Antigravity)
        {
            exePath = !string.IsNullOrWhiteSpace(profile.CustomExecutablePath) && File.Exists(profile.CustomExecutablePath)
                ? profile.CustomExecutablePath
                : AntigravityDesktopController.FindInstalledExecutablePath();
            if (string.IsNullOrWhiteSpace(exePath))
            {
                error = "未找到反重力客户端可执行文件（Antigravity.exe）。";
                return null;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = false
            };
            psi.ArgumentList.Add($"--user-data-dir={profile.UserDataDir}");
            psi.ArgumentList.Add("--new-window");
            AppendExtraArguments(psi, profile.ExtraArguments);
            psi.Environment["GEMINI_HOME"] = profile.IsolatedHomeDir;
            return psi;
        }

        // Custom Windows App
        exePath = profile.CustomExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            error = "自定义应用可执行文件不存在，请重新选择 .exe 路径。";
            return null;
        }

        var customPsi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false
        };
        if (!string.IsNullOrWhiteSpace(profile.UserDataDir))
        {
            customPsi.ArgumentList.Add($"--user-data-dir={profile.UserDataDir}");
        }

        AppendExtraArguments(customPsi, profile.ExtraArguments);
        return customPsi;
    }

    private static MultiInstanceActionResult PrepareCodexInstance(
        MultiInstanceProfile profile,
        SwitcherSettings settings,
        string? sourceCodexHome,
        string? appDataOverride)
    {
        var realCodexHome = CodexConfigService.ResolveCodexHome(sourceCodexHome);
        var srcConfig = Path.Combine(realCodexHome, "config.toml");
        var dstConfig = Path.Combine(profile.IsolatedHomeDir, "config.toml");

        // Copy base config.toml on first launch (so plugins / mcp_servers / preferences carry over)
        if (!File.Exists(dstConfig) && File.Exists(srcConfig))
        {
            File.Copy(srcConfig, dstConfig, overwrite: true);
        }

        var instanceSettings = new SwitcherSettings
        {
            PreferredGatewayProviderId = profile.BoundGatewayProviderId ?? settings.PreferredGatewayProviderId
        };

        var targetMode = !string.IsNullOrWhiteSpace(profile.BoundGatewayProviderId)
            ? CodexModeKind.CustomGateway
            : CodexModeKind.ChatGptAccount;

        // If gateway mode is requested and source config had stashed gateways, ensure providers are available in isolated config.
        if (targetMode == CodexModeKind.CustomGateway)
        {
            var srcSnap = CodexConfigService.ReadSnapshot(realCodexHome, appDataOverride);
            if (File.Exists(dstConfig))
            {
                var dstText = File.ReadAllText(dstConfig, Encoding.UTF8);
                if (!dstText.Contains("[model_providers.", StringComparison.Ordinal))
                {
                    var stashPath = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "vault", "gateway-stash.json");
                    if (File.Exists(stashPath))
                    {
                        var tempAppData = Path.Combine(profile.IsolatedHomeDir, ".ftc-instance-appdata");
                        Directory.CreateDirectory(Path.Combine(tempAppData, "vault"));
                        File.Copy(stashPath, Path.Combine(tempAppData, "vault", "gateway-stash.json"), overwrite: true);
                        CodexConfigService.SwitchMode(
                            CodexModeKind.CustomGateway,
                            profile.BoundGatewayProviderId,
                            instanceSettings,
                            profile.IsolatedHomeDir,
                            tempAppData,
                            validateWithCodexCli: false,
                            isolateGatewayBlocksInAccountMode: true);
                    }
                    else if (srcSnap.CustomProviders.Count > 0)
                    {
                        CodexConfigService.SwitchMode(
                            CodexModeKind.CustomGateway,
                            profile.BoundGatewayProviderId,
                            instanceSettings,
                            profile.IsolatedHomeDir,
                            appDataOverride,
                            validateWithCodexCli: false,
                            isolateGatewayBlocksInAccountMode: false);
                    }
                }
                else
                {
                    CodexConfigService.SwitchMode(
                        CodexModeKind.CustomGateway,
                        profile.BoundGatewayProviderId,
                        instanceSettings,
                        profile.IsolatedHomeDir,
                        Path.Combine(profile.IsolatedHomeDir, ".ftc-instance-appdata"),
                        validateWithCodexCli: false,
                        isolateGatewayBlocksInAccountMode: true);
                }
            }

            // Remove auth.json inside gateway instance so it never accidentally hits ChatGPT account
            var gwAuth = Path.Combine(profile.IsolatedHomeDir, "auth.json");
            if (File.Exists(gwAuth))
            {
                try { File.Delete(gwAuth); } catch { }
            }
        }
        else
        {
            CodexConfigService.SwitchMode(
                CodexModeKind.ChatGptAccount,
                null,
                instanceSettings,
                profile.IsolatedHomeDir,
                Path.Combine(profile.IsolatedHomeDir, ".ftc-instance-appdata"),
                validateWithCodexCli: false,
                isolateGatewayBlocksInAccountMode: true);

            // Seed bound ChatGPT account auth.json from main vault
            if (!string.IsNullOrWhiteSpace(profile.BoundAccountKey))
            {
                var slotFile = Path.Combine(CodexAuthVault.GetAccountsDir(appDataOverride), profile.BoundAccountKey + ".json");
                if (File.Exists(slotFile))
                {
                    File.Copy(slotFile, Path.Combine(profile.IsolatedHomeDir, "auth.json"), overwrite: true);
                }
            }
        }

        return new MultiInstanceActionResult(true, $"已准备 Codex 多开环境：{profile.Name}", profile);
    }

    private static MultiInstanceActionResult PrepareAntigravityInstance(
        MultiInstanceProfile profile,
        string? appDataOverride)
    {
        if (string.IsNullOrWhiteSpace(profile.BoundAccountKey))
        {
            return new MultiInstanceActionResult(true, $"已准备纯净反重力多开目录：{profile.Name}", profile);
        }

        var account = AntigravityVault.LoadAccount(profile.BoundAccountKey, appDataOverride);
        if (account is null)
        {
            return new MultiInstanceActionResult(false, $"未找到绑定的反重力账号：{profile.BoundAccountKey}", profile);
        }

        var isGcpTos = AntigravityOAuthService.IsGcpEnterpriseClient(account.OAuthClientKey) || account.IsGcpTos;
        var payloadJson = AntigravityCredentialStore.BuildKeyringPayloadJson(account);
        var utf8NoBom = new UTF8Encoding(false);

        // 1. Write isolated GEMINI_HOME fallback token files
        var hubSubDir = Path.Combine(profile.IsolatedHomeDir, "antigravity");
        Directory.CreateDirectory(hubSubDir);
        File.WriteAllText(Path.Combine(profile.IsolatedHomeDir, "jetski-standalone-oauth-token"), payloadJson, utf8NoBom);
        File.WriteAllText(Path.Combine(hubSubDir, "antigravity-oauth-token"), payloadJson, utf8NoBom);

        // 2. Seed isolated Electron `app_storage.json` onboarding flags
        var appStoragePath = Path.Combine(profile.UserDataDir, "app_storage.json");
        var tosStr = isGcpTos ? "true" : "false";
        var appStorageObj = new Dictionary<string, string>
        {
            ["agy.onboarding.lastLoginUsername"] = account.Email,
            ["agy.onboarding.lastLoginIsGcpTos"] = tosStr,
            ["jetski.onboarding.lastLoginUsername"] = account.Email,
            ["jetski.onboarding.lastLoginIsGcpTos"] = tosStr,
            ["ide-install-wizard-shown"] = "true"
        };
        File.WriteAllText(appStoragePath, JsonSerializer.Serialize(appStorageObj, JsonOptions), utf8NoBom);

        // 3. Seed isolated `User\globalStorage\state.vscdb` for VS Code / IDE architecture
        var stateDbPath = Path.Combine(profile.UserDataDir, "User", "globalStorage", "state.vscdb");
        AntigravityCredentialStore.InjectIntoStateDb(stateDbPath, account, isGcpTos, out _, createIfMissing: true);

        return new MultiInstanceActionResult(true, $"已准备反重力多开环境：{profile.Name} ({account.Email})", profile);
    }

    private static bool IsProcessAlive(int? pid, MultiInstanceAppKind kind, string? customExe)
    {
        if (pid is not > 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid.Value);
            if (proc.HasExited) return false;
            var name = proc.ProcessName;
            return kind switch
            {
                MultiInstanceAppKind.Codex => name.Equals("Codex", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase),
                MultiInstanceAppKind.Antigravity => name.Equals("Antigravity", StringComparison.OrdinalIgnoreCase),
                _ => string.IsNullOrWhiteSpace(customExe)
                    || name.Equals(Path.GetFileNameWithoutExtension(customExe), StringComparison.OrdinalIgnoreCase)
            };
        }
        catch
        {
            return false;
        }
    }

    private static void TryFocusProcessWindow(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            var hwnd = proc.MainWindowHandle;
            if (hwnd != IntPtr.Zero)
            {
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SwRestore);
                }

                SetForegroundWindow(hwnd);
            }
        }
        catch
        {
        }
    }

    private static void AppendExtraArguments(ProcessStartInfo psi, string? extraArgs)
    {
        if (string.IsNullOrWhiteSpace(extraArgs))
        {
            return;
        }

        foreach (var token in SplitCommandLineArgs(extraArgs))
        {
            psi.ArgumentList.Add(token);
        }
    }

    internal static List<string> SplitCommandLineArgs(string input)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var ch in input)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
