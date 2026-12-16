using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher;

internal enum MultiInstanceAppKind { Codex = 0, Antigravity = 1, CustomApp = 2 }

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

internal sealed record MultiInstanceRuntimeView(MultiInstanceProfile Profile, bool IsRunning, int? RunningPid)
{
    public string AppBadgeText => Profile.AppKind switch { MultiInstanceAppKind.Codex => "Codex", MultiInstanceAppKind.Antigravity => "反重力", _ => "自定义" };
    public string BindingSummary => Profile.AppKind switch
    {
        MultiInstanceAppKind.Codex => !string.IsNullOrWhiteSpace(Profile.BoundGatewayProviderId) ? $"网关: {Profile.BoundGatewayProviderId}" : !string.IsNullOrWhiteSpace(Profile.BoundAccountLabel) ? $"账号: {Profile.BoundAccountLabel}" : "独立 Codex 实例",
        MultiInstanceAppKind.Antigravity => !string.IsNullOrWhiteSpace(Profile.BoundAccountLabel) ? $"账号: {Profile.BoundAccountLabel}" : "独立反重力实例",
        _ => !string.IsNullOrWhiteSpace(Profile.CustomExecutablePath) ? Path.GetFileName(Profile.CustomExecutablePath) : "自定义应用"
    };
}

internal sealed record MultiInstanceActionResult(bool Success, string Message, MultiInstanceProfile? Profile = null, int? LaunchedPid = null);

internal static class MultiInstanceManager
{
    private static readonly object RegistryLock = new();

    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const uint GenericWrite = 0x40000000;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint IoReparseTagMountPoint = 0xA0000003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode, byte[] lpInBuffer, int nInBufferSize,
        IntPtr lpOutBuffer, int nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    private static readonly string[] AntigravityConfigJunctionDirs =
    [
        "plugins", "skills", "sidecars", "node_modules", "projects",
        "rules", "agents", "workflows", "commands", "prompts", "hooks"
    ];

    private static readonly string[] AntigravityConfigSyncFiles =
    [
        "config.json", "mcp_config.json", "GEMINI.md", "hooks.json", ".migrated"
    ];

    private static readonly string[] AntigravityHostHomeJunctionDirs =
    [
        ".agents", ".ssh", ".config", ".local", ".cache", ".platformio", ".android",
        ".dotnet", ".nuget", ".cargo", ".rustup", ".bun", ".m2", ".gradle",
        ".orca", ".claude", ".codex", ".vscode"
    ];

    private static readonly string[] AntigravityHostRoamingJunctionDirs =
    [
        "npm", "npm-cache", "Python", "uv", "pip", "GitHub CLI", "gcloud", "gnupg", "NuGet", "orca", "Code", "Cursor"
    ];

    private static readonly string[] AntigravitySafeUiStorageKeys =
    [
        "ide-install-wizard-shown", "hubSurfaceBackgroundColor", "browserSubagentWebviewUx",
        "onboardingPersonaId", "projectsOrder", "projectsGroupBy", "keepComputerAwake",
        "runInBackground", "didAskForNotificationPermission", "enable-custom-window-controls",
        "enable-agy-hub-cua-fg-screen-indicator", "enable-agy-hub-cua-bg-passthrough",
        "enable-agy-hub-cua-bg-input", "enable-agy-hub-cua-ax-diff", "enable-agy-hub-cua-tray",
        "auxPaneWidth", "new-convo-last-selected-project"
    ];

    private static readonly string[] CodexSharedJunctionDirs =
    [
        "skills", "plugins", "rules", "mcp-servers", "mcp-tools", "restored-marketplaces", "vendor_imports"
    ];

    private static readonly string[] CodexSharedSyncFiles = ["AGENTS.md", "hooks.json"];

    public static string GetInstancesRoot(string? appDataOverride = null) => Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "instances");
    public static string GetRegistryPath(string? appDataOverride = null) => Path.Combine(GetInstancesRoot(appDataOverride), "instances.json");

    public static List<MultiInstanceProfile> LoadProfiles(string? appDataOverride = null)
    {
        lock (RegistryLock)
        {
            var p = GetRegistryPath(appDataOverride);
            try { return File.Exists(p) ? JsonSerializer.Deserialize<List<MultiInstanceProfile>>(AtomicIo.ReadTextShared(p), JsonRead.Indented) ?? [] : []; }
            catch { return []; }
        }
    }

    public static void SaveProfiles(List<MultiInstanceProfile> profiles, string? appDataOverride = null)
    {
        lock (RegistryLock) AtomicIo.WriteText(GetRegistryPath(appDataOverride), JsonSerializer.Serialize(profiles, JsonRead.Indented));
    }

    public static IReadOnlyList<MultiInstanceRuntimeView> ListRuntimeViews(string? appDataOverride = null)
    {
        var snap = ProcessSnapshotCache.GetSnapshot();
        var byPid = new Dictionary<int, string>(snap.Length);
        foreach (var p in snap) byPid[p.Id] = p.Name;
        return LoadProfiles(appDataOverride).Select(p =>
        {
            var run = IsAliveFromMap(p.LastPid, p.AppKind, p.CustomExecutablePath, byPid);
            return new MultiInstanceRuntimeView(p, run, run ? p.LastPid : null);
        }).ToArray();
    }

    public static MultiInstanceProfile CreateOrGetProfile(MultiInstanceAppKind appKind, string name, string? boundAccountKey = null, string? boundAccountLabel = null, string? boundGatewayProviderId = null, string? customExePath = null, string? extraArgs = null, string? appDataOverride = null, bool reuseExistingForBinding = true)
    {
        var profiles = LoadProfiles(appDataOverride);
        if (reuseExistingForBinding && appKind != MultiInstanceAppKind.CustomApp)
        {
            var ex = profiles.FirstOrDefault(p => p.AppKind == appKind && string.Equals(p.BoundAccountKey ?? "", boundAccountKey ?? "", StringComparison.OrdinalIgnoreCase) && string.Equals(p.BoundGatewayProviderId ?? "", boundGatewayProviderId ?? "", StringComparison.OrdinalIgnoreCase));
            if (ex is not null)
            {
                if (!string.IsNullOrWhiteSpace(boundAccountLabel)) { ex.BoundAccountLabel = boundAccountLabel; SaveProfiles(profiles, appDataOverride); }
                return ex;
            }
        }

        var slug = appKind switch { MultiInstanceAppKind.Codex => "codex", MultiInstanceAppKind.Antigravity => "antigravity", _ => "custom" };
        var id = $"{slug}-{Guid.NewGuid().ToString("N")[..8]}";
        var baseDir = Path.Combine(GetInstancesRoot(appDataOverride), slug, id);
        var profile = new MultiInstanceProfile
        {
            InstanceId = id, AppKind = appKind, Name = string.IsNullOrWhiteSpace(name) ? $"{slug} 实例 #{profiles.Count(p => p.AppKind == appKind) + 1}" : name.Trim(),
            BoundAccountKey = string.IsNullOrWhiteSpace(boundAccountKey) ? null : boundAccountKey.Trim(),
            BoundAccountLabel = string.IsNullOrWhiteSpace(boundAccountLabel) ? null : boundAccountLabel.Trim(),
            BoundGatewayProviderId = string.IsNullOrWhiteSpace(boundGatewayProviderId) ? null : boundGatewayProviderId.Trim(),
            CustomExecutablePath = string.IsNullOrWhiteSpace(customExePath) ? null : customExePath.Trim(),
            ExtraArguments = string.IsNullOrWhiteSpace(extraArgs) ? null : extraArgs.Trim(),
            UserDataDir = Path.Combine(baseDir, "user-data"),
            IsolatedHomeDir = Path.Combine(baseDir, appKind == MultiInstanceAppKind.Codex ? "codex-home" : "gemini-home"),
            CreatedAtUtc = DateTime.UtcNow
        };
        profiles.Add(profile); SaveProfiles(profiles, appDataOverride);
        return profile;
    }

    public static MultiInstanceActionResult PrepareInstanceEnvironment(MultiInstanceProfile profile, SwitcherSettings settings, string? sourceCodexHome = null, string? appDataOverride = null, string? sourceUserHomeOverride = null)
    {
        try
        {
            Directory.CreateDirectory(profile.UserDataDir); Directory.CreateDirectory(profile.IsolatedHomeDir);
            return profile.AppKind == MultiInstanceAppKind.Codex ? PrepareCodex(profile, settings, sourceCodexHome, appDataOverride)
                : profile.AppKind == MultiInstanceAppKind.Antigravity ? PrepareAntigravity(profile, appDataOverride, sourceUserHomeOverride)
                : new(true, $"已就绪自定义实例目录：{profile.UserDataDir}", profile);
        }
        catch (Exception ex) { return new(false, $"准备多开实例环境失败：{ex.Message}", profile); }
    }

    public static async Task<MultiInstanceActionResult> LaunchInstanceAsync(string instanceId, SwitcherSettings settings, string? sourceCodexHome = null, string? appDataOverride = null, bool syncAntigravityKeyringOnLaunch = false, bool refreshAntigravityToken = true, CancellationToken cancellationToken = default)
    {
        _ = syncAntigravityKeyringOnLaunch; // Isolated multi-open instances must NEVER overwrite the main client's state.vscdb or global Windows Credential Manager.
        var profiles = LoadProfiles(appDataOverride);
        var profile = profiles.FirstOrDefault(p => p.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return new(false, $"找不到多开实例：{instanceId}");

        if (IsProcessAlive(profile.LastPid, profile.AppKind, profile.CustomExecutablePath))
        {
            FocusPid(profile.LastPid!.Value);
            return new(true, $"实例「{profile.Name}」已在运行中 (PID {profile.LastPid})，已置顶窗口。", profile, profile.LastPid);
        }

        if (profile.AppKind == MultiInstanceAppKind.Antigravity && !string.IsNullOrWhiteSpace(profile.BoundAccountKey) && refreshAntigravityToken)
        {
            var rec = AntigravityVault.LoadAccount(profile.BoundAccountKey, appDataOverride);
            if (rec is not null && !rec.IsAccessTokenFresh)
            {
                if (AntigravityOAuthService.CanRefreshInCurrentEnvironment(rec.OAuthClientKey, appDataOverride))
                {
                    var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenSmartAsync(
                        rec.RefreshToken, rec.OAuthClientKey, rec.IdToken, rec.Email, rec.IsGcpTos, cancellationToken, appDataOverride).ConfigureAwait(false);
                    if (tok is not null)
                    {
                        rec.AccessToken = tok.AccessToken; rec.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds; rec.OAuthClientKey = tok.ClientKey;
                        if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) rec.RefreshToken = tok.RefreshToken;
                        if (!string.IsNullOrWhiteSpace(tok.IdToken)) rec.IdToken = tok.IdToken;
                        AntigravityVault.SaveAccount(rec, appDataOverride);
                    }
                    else if (!AntigravitySwitchCoordinator.TrySyncFreshTokenFromLocalCockpit(rec, appDataOverride)
                        && !(AntigravityOAuthService.IsClientMismatchError(err) && rec.RefreshToken.Trim().StartsWith("1//", StringComparison.Ordinal))
                        && !string.IsNullOrWhiteSpace(err))
                        return new(false, $"刷新反重力账号令牌失败：{err}", profile);
                }
                else if (string.IsNullOrWhiteSpace(appDataOverride))
                {
                    AntigravitySwitchCoordinator.TrySyncFreshTokenFromLocalCockpit(rec, appDataOverride);
                }
            }
        }

        var prep = PrepareInstanceEnvironment(profile, settings, sourceCodexHome, appDataOverride);
        if (!prep.Success) return prep;

        var psi = BuildLaunchProcessStartInfo(profile, out var resolveErr);
        if (psi is null) return new(false, resolveErr, profile);
        try
        {
            StartupElevationService.TryLaunchAsDesktopUser(psi, out var proc);
            if (proc is null) return new(false, $"无法启动进程：{psi.FileName}", profile);
            profile.LastPid = proc.Id; profile.LastLaunchedAtUtc = DateTime.UtcNow; SaveProfiles(profiles, appDataOverride);
            ProcessSnapshotCache.Invalidate();
            var accNote = profile.AppKind == MultiInstanceAppKind.Antigravity && !string.IsNullOrWhiteSpace(profile.BoundAccountLabel)
                ? $"（独立凭据隔离：{profile.BoundAccountLabel}，不影响原窗口）"
                : string.Empty;
            return new(true, $"已启动多开实例「{profile.Name}」(PID {proc.Id}){accNote}。", profile, proc.Id);
        }
        catch (Exception ex) { return new(false, $"启动多开实例失败：{ex.Message}", profile); }
    }

    public static MultiInstanceActionResult StopInstance(string instanceId, string? appDataOverride = null)
    {
        var profiles = LoadProfiles(appDataOverride);
        var p = profiles.FirstOrDefault(x => x.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (p is null) return new(false, $"找不到多开实例：{instanceId}");
        if (!IsProcessAlive(p.LastPid, p.AppKind, p.CustomExecutablePath)) { p.LastPid = null; SaveProfiles(profiles, appDataOverride); return new(true, $"实例「{p.Name}」当前未运行。", p); }
        try
        {
            using var proc = Process.GetProcessById(p.LastPid!.Value); proc.Kill(true); proc.WaitForExit(1500);
            p.LastPid = null; SaveProfiles(profiles, appDataOverride); ProcessSnapshotCache.Invalidate();
            return new(true, $"已停止实例「{p.Name}」。", p);
        }
        catch (Exception ex) { return new(false, $"停止实例失败：{ex.Message}", p); }
    }

    public static MultiInstanceActionResult DeleteInstance(string instanceId, bool deleteDataDirectory = true, string? appDataOverride = null)
    {
        var profiles = LoadProfiles(appDataOverride);
        var idx = profiles.FindIndex(p => p.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return new(false, $"找不到多开实例：{instanceId}");
        var p = profiles[idx];
        if (IsProcessAlive(p.LastPid, p.AppKind, p.CustomExecutablePath)) { StopInstance(instanceId, appDataOverride); profiles = LoadProfiles(appDataOverride); idx = profiles.FindIndex(x => x.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase)); }
        if (idx >= 0) { profiles.RemoveAt(idx); SaveProfiles(profiles, appDataOverride); }
        if (deleteDataDirectory && Path.GetDirectoryName(p.UserDataDir) is { Length: > 0 } dir && Directory.Exists(dir) && dir.StartsWith(GetInstancesRoot(appDataOverride), StringComparison.OrdinalIgnoreCase))
            try { RemoveDirectoryJunctionsSafely(dir); Directory.Delete(dir, true); } catch { }
        return new(true, $"已删除多开实例「{p.Name}」。");
    }

    public static string? FindCodexDesktopExecutablePath()
    {
        try
        {
            var wa = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            if (Directory.Exists(wa))
                foreach (var d in Directory.EnumerateDirectories(wa, "OpenAI.Codex_*").OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (File.Exists(Path.Combine(d, "app", "Codex.exe"))) return Path.Combine(d, "app", "Codex.exe");
                    if (File.Exists(Path.Combine(d, "app", "ChatGPT.exe"))) return Path.Combine(d, "app", "ChatGPT.exe");
                }
        }
        catch { }
        foreach (var p in ProcessSnapshotCache.GetSnapshot())
            if (p.Name.Equals("Codex", StringComparison.OrdinalIgnoreCase) && DesktopWin32.TryGetProcessImagePath((uint)p.Id) is { Length: > 0 } ep && File.Exists(ep)) return ep;
        return null;
    }

    internal static bool IsAntigravityHubV2Executable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            return !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "resources", "bin", "language_server.exe"));
        }
        catch { return false; }
    }

    internal static ProcessStartInfo? BuildLaunchProcessStartInfo(MultiInstanceProfile p, out string error)
    {
        error = string.Empty;
        string? exe = p.AppKind switch
        {
            MultiInstanceAppKind.Codex => !string.IsNullOrWhiteSpace(p.CustomExecutablePath) && File.Exists(p.CustomExecutablePath) ? p.CustomExecutablePath : FindCodexDesktopExecutablePath(),
            MultiInstanceAppKind.Antigravity => !string.IsNullOrWhiteSpace(p.CustomExecutablePath) && File.Exists(p.CustomExecutablePath) ? p.CustomExecutablePath : AntigravityDesktopController.FindInstalledExecutablePath(),
            _ => !string.IsNullOrWhiteSpace(p.CustomExecutablePath) && File.Exists(p.CustomExecutablePath) ? p.CustomExecutablePath : null
        };
        if (string.IsNullOrWhiteSpace(exe))
        {
            error = p.AppKind == MultiInstanceAppKind.Codex ? "未找到 Codex 桌面端可执行文件（Codex.exe）。" : p.AppKind == MultiInstanceAppKind.Antigravity ? "未找到反重力客户端可执行文件（Antigravity.exe）。" : "自定义应用可执行文件不存在，请重新选择 .exe 路径。";
            return null;
        }
        var psi = new ProcessStartInfo { FileName = exe, WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), UseShellExecute = false };
        if (!string.IsNullOrWhiteSpace(p.UserDataDir)) psi.ArgumentList.Add($"--user-data-dir={p.UserDataDir}");
        if (p.AppKind == MultiInstanceAppKind.Antigravity)
        {
            psi.ArgumentList.Add("--new-window");
            var profileRoot = Path.GetFullPath(p.IsolatedHomeDir);
            var roamingDir = Path.Combine(profileRoot, "AppData", "Roaming");
            var dotGeminiDir = Path.Combine(profileRoot, ".gemini");
            Directory.CreateDirectory(roamingDir);
            Directory.CreateDirectory(dotGeminiDir);

            // Isolate USERPROFILE / HOME / APPDATA + trigger file-based token storage in language_server.exe
            // so each Antigravity 2.0 Hub instance authenticates from its own <profile>\.gemini\jetski-standalone-oauth-token
            // without touching the global Windows Credential Manager (`gemini:antigravity`) or disturbing the main window!
            psi.Environment["USERPROFILE"] = profileRoot;
            psi.Environment["HOME"] = profileRoot;
            if (profileRoot.Length >= 2 && profileRoot[1] == ':')
            {
                psi.Environment["HOMEDRIVE"] = profileRoot[..2];
                psi.Environment["HOMEPATH"] = profileRoot[2..];
            }
            psi.Environment["APPDATA"] = roamingDir;
            psi.Environment["GEMINI_HOME"] = dotGeminiDir;
            psi.Environment["ANTIGRAVITY_CLI_CONFIG_DIR"] = Path.Combine(dotGeminiDir, "antigravity-cli");
            psi.Environment["SSH_CONNECTION"] = "127.0.0.1 1234 127.0.0.1 22";
        }
        else if (p.AppKind == MultiInstanceAppKind.Codex) psi.Environment["CODEX_HOME"] = p.IsolatedHomeDir;
        if (!string.IsNullOrWhiteSpace(p.ExtraArguments)) foreach (var t in SplitCommandLineArgs(p.ExtraArguments)) psi.ArgumentList.Add(t);
        return psi;
    }

    private static MultiInstanceActionResult PrepareCodex(MultiInstanceProfile p, SwitcherSettings s, string? srcHome, string? appDataOverride)
    {
        var realHome = CodexConfigService.ResolveCodexHome(srcHome);
        var isolatedRoot = Path.GetFullPath(p.IsolatedHomeDir);
        SyncCodexExtensionsAndRules(realHome, isolatedRoot);

        var (srcCfg, dstCfg) = (Path.Combine(realHome, "config.toml"), Path.Combine(isolatedRoot, "config.toml"));
        var stashPath = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "vault", "gateway-stash.json");
        var canRefreshConfig = File.Exists(srcCfg) && (
            !File.Exists(dstCfg)
            || string.IsNullOrWhiteSpace(p.BoundGatewayProviderId)
            || File.Exists(stashPath)
            || SafeFileContains(srcCfg, "[model_providers."));
        if (canRefreshConfig) AtomicIo.CopyFile(srcCfg, dstCfg);

        var instSet = new SwitcherSettings { PreferredGatewayProviderId = p.BoundGatewayProviderId ?? s.PreferredGatewayProviderId };
        var instAppData = Path.Combine(isolatedRoot, ".ftc-instance-appdata");

        if (!string.IsNullOrWhiteSpace(p.BoundGatewayProviderId))
        {
            var srcSnap = CodexConfigService.ReadSnapshot(realHome, appDataOverride);
            if (File.Exists(dstCfg))
            {
                if (!File.ReadAllText(dstCfg, Encoding.UTF8).Contains("[model_providers.", StringComparison.Ordinal))
                {
                    if (File.Exists(stashPath)) { AtomicIo.CopyFile(stashPath, Path.Combine(instAppData, "vault", "gateway-stash.json")); CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, p.BoundGatewayProviderId, instSet, isolatedRoot, instAppData, false, true); }
                    else if (srcSnap.CustomProviders.Count > 0) CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, p.BoundGatewayProviderId, instSet, isolatedRoot, appDataOverride, false, false);
                }
                else CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, p.BoundGatewayProviderId, instSet, isolatedRoot, instAppData, false, true);
            }
            if (Path.Combine(isolatedRoot, "auth.json") is var gAuth && File.Exists(gAuth)) try { File.Delete(gAuth); } catch { }
        }
        else
        {
            CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, instSet, isolatedRoot, instAppData, false, true);
            if (!string.IsNullOrWhiteSpace(p.BoundAccountKey) && Path.Combine(CodexAuthVault.GetAccountsDir(appDataOverride), p.BoundAccountKey + ".json") is var sf && File.Exists(sf))
                AtomicIo.CopyFile(sf, Path.Combine(isolatedRoot, "auth.json"));
        }
        return new(true, $"已准备 Codex 多开环境（已同步原版 Skills/插件/MCP）：{p.Name}", p);
    }

    private static MultiInstanceActionResult PrepareAntigravity(MultiInstanceProfile p, string? appDataOverride, string? sourceUserHomeOverride = null)
    {
        var profileRoot = Path.GetFullPath(p.IsolatedHomeDir);
        var dotGeminiDir = Path.Combine(profileRoot, ".gemini");
        var roamingDir = Path.Combine(profileRoot, "AppData", "Roaming");
        Directory.CreateDirectory(dotGeminiDir);
        Directory.CreateDirectory(roamingDir);

        var hostHome = !string.IsNullOrWhiteSpace(sourceUserHomeOverride)
            ? Path.GetFullPath(sourceUserHomeOverride)
            : string.IsNullOrWhiteSpace(appDataOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : null;
        var hostRoamingAppData = !string.IsNullOrWhiteSpace(sourceUserHomeOverride)
            ? Path.Combine(Path.GetFullPath(sourceUserHomeOverride), "AppData", "Roaming")
            : string.IsNullOrWhiteSpace(appDataOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : null;

        if (!string.IsNullOrWhiteSpace(hostHome) && Directory.Exists(hostHome) && !PathsEqual(hostHome, profileRoot))
            SyncAntigravityHostPluginsSkillsAndMcp(hostHome, hostRoamingAppData, profileRoot, p.UserDataDir);

        if (string.IsNullOrWhiteSpace(p.BoundAccountKey))
        {
            MergeSafeAntigravityAppStorage(hostRoamingAppData, p.UserDataDir, roamingDir, boundEmail: null, boundIsGcp: false);
            return new(true, $"已准备反重力多开目录（已同步原版插件/Skills/MCP）：{p.Name}", p);
        }

        var acc = AntigravityVault.LoadAccount(p.BoundAccountKey, appDataOverride);
        if (acc is null) return new(false, $"未找到绑定的反重力账号：{p.BoundAccountKey}", p);
        var isGcp = AntigravityOAuthService.IsGcpEnterpriseClient(acc.OAuthClientKey) || acc.IsGcpTos;
        var payload = AntigravityCredentialStore.BuildKeyringPayloadJson(acc);

        // Antigravity 2.0 Hub (file-based token storage under isolated USERPROFILE\.gemini\)
        AtomicIo.WriteText(Path.Combine(dotGeminiDir, "jetski-standalone-oauth-token"), payload);
        AtomicIo.WriteText(Path.Combine(dotGeminiDir, "antigravity", "antigravity-oauth-token"), payload);
        AtomicIo.WriteText(Path.Combine(dotGeminiDir, "antigravity-cli", "antigravity-oauth-token"), payload);

        // Legacy GEMINI_HOME layout compatibility
        AtomicIo.WriteText(Path.Combine(profileRoot, "jetski-standalone-oauth-token"), payload);
        AtomicIo.WriteText(Path.Combine(profileRoot, "antigravity", "antigravity-oauth-token"), payload);
        AtomicIo.WriteText(Path.Combine(profileRoot, "antigravity-cli", "antigravity-oauth-token"), payload);

        MergeSafeAntigravityAppStorage(hostRoamingAppData, p.UserDataDir, roamingDir, acc.Email, isGcp);
        AntigravityCredentialStore.InjectIntoStateDb(Path.Combine(p.UserDataDir, "User", "globalStorage", "state.vscdb"), acc, isGcp, out _, true);
        return new(true, $"已准备反重力多开独立账号环境（已同步原版插件/Skills/MCP）：{p.Name} ({acc.Email})", p);
    }

    private static void SyncCodexExtensionsAndRules(string realCodexHome, string isolatedCodexHome)
    {
        if (string.IsNullOrWhiteSpace(realCodexHome) || !Directory.Exists(realCodexHome) || PathsEqual(realCodexHome, isolatedCodexHome))
            return;

        foreach (var dirName in CodexSharedJunctionDirs)
        {
            var srcDir = Path.Combine(realCodexHome, dirName);
            if (Directory.Exists(srcDir))
                TryEnsureDirectoryJunction(Path.Combine(isolatedCodexHome, dirName), srcDir, isolatedCodexHome);
        }

        foreach (var fileName in CodexSharedSyncFiles)
            TrySyncFileIfChanged(Path.Combine(realCodexHome, fileName), Path.Combine(isolatedCodexHome, fileName));
    }

    private static void SyncAntigravityHostPluginsSkillsAndMcp(string hostHome, string? hostRoamingAppData, string profileRoot, string userDataDir)
    {
        var hostGemini = Path.Combine(hostHome, ".gemini");
        var hostConfig = Path.Combine(hostGemini, "config");
        var hostAg = Path.Combine(hostGemini, "antigravity");

        var isoGemini = Path.Combine(profileRoot, ".gemini");
        var isoConfig = Path.Combine(isoGemini, "config");
        var isoAg = Path.Combine(isoGemini, "antigravity");
        var isoRoaming = Path.Combine(profileRoot, "AppData", "Roaming");

        Directory.CreateDirectory(isoConfig);
        Directory.CreateDirectory(isoAg);
        Directory.CreateDirectory(isoRoaming);

        // 1. Zero-copy real-time directory junctions for Antigravity plugins, skills, sidecars, node_modules, projects, rules & hooks
        foreach (var dirName in AntigravityConfigJunctionDirs)
        {
            var srcDir = Path.Combine(hostConfig, dirName);
            if (Directory.Exists(srcDir))
                TryEnsureDirectoryJunction(Path.Combine(isoConfig, dirName), srcDir, profileRoot);
        }

        // 2. Sync Antigravity config files (plugins registry, MCP servers, global rules, hooks, settings) via atomic copy to avoid cross-instance locks
        foreach (var fileName in AntigravityConfigSyncFiles)
            TrySyncFileIfChanged(Path.Combine(hostConfig, fileName), Path.Combine(isoConfig, fileName));

        TrySyncFileIfChanged(Path.Combine(hostGemini, "settings.json"), Path.Combine(isoGemini, "settings.json"));
        TrySyncFileIfChanged(Path.Combine(hostGemini, "GEMINI.md"), Path.Combine(isoGemini, "GEMINI.md"));
        TrySyncFileIfChanged(Path.Combine(hostHome, ".gitconfig"), Path.Combine(profileRoot, ".gitconfig"));
        TrySyncFileIfChanged(Path.Combine(hostHome, ".npmrc"), Path.Combine(profileRoot, ".npmrc"));

        // 3. Share plugin_data & annotations (settings/state only; conversations, brain, daemon, sidecar_data & oauth tokens stay strictly isolated!)
        if (Directory.Exists(Path.Combine(hostAg, "plugin_data")))
            TryEnsureDirectoryJunction(Path.Combine(isoAg, "plugin_data"), Path.Combine(hostAg, "plugin_data"), profileRoot);
        if (Directory.Exists(Path.Combine(hostAg, "annotations")))
            TryEnsureDirectoryJunction(Path.Combine(isoAg, "annotations"), Path.Combine(hostAg, "annotations"), profileRoot);

        // Seed cached MCP tool schemas via non-locking copy so schemas are available immediately without cross-instance write contention
        var hostMcpSchemas = Path.Combine(hostAg, "mcp");
        if (Directory.Exists(hostMcpSchemas))
            CopyDirectoryFilesNonLocking(hostMcpSchemas, Path.Combine(isoAg, "mcp"));

        // 4. Share Antigravity IDE extensions (VS Code fork layout, if installed)
        var hostIdeExt = Path.Combine(hostHome, ".antigravity", "extensions");
        if (Directory.Exists(hostIdeExt))
            TryEnsureDirectoryJunction(Path.Combine(profileRoot, ".antigravity", "extensions"), hostIdeExt, profileRoot);

        // 5. Share global Agent Skills (.agents) and common CLI/dev tool dot-dirs so MCP servers, skills, hooks & compilers work identically
        foreach (var dotDir in AntigravityHostHomeJunctionDirs)
        {
            var srcDir = Path.Combine(hostHome, dotDir);
            if (Directory.Exists(srcDir))
                TryEnsureDirectoryJunction(Path.Combine(profileRoot, dotDir), srcDir, profileRoot);
        }

        // 6. Share non-Antigravity Roaming CLI tool directories (uv, npm, Python, GitHub CLI, etc.) while keeping Roaming\Antigravity isolated
        if (!string.IsNullOrWhiteSpace(hostRoamingAppData) && Directory.Exists(hostRoamingAppData))
        {
            foreach (var toolDir in AntigravityHostRoamingJunctionDirs)
            {
                var srcDir = Path.Combine(hostRoamingAppData, toolDir);
                if (Directory.Exists(srcDir))
                    TryEnsureDirectoryJunction(Path.Combine(isoRoaming, toolDir), srcDir, profileRoot);
            }

            // Copy non-auth Antigravity IDE User settings/keybindings/mcp.json if present (NEVER state.vscdb!)
            var hostIdeUser = Path.Combine(hostRoamingAppData, "Antigravity", "User");
            if (Directory.Exists(hostIdeUser))
            {
                var isoIdeUser = Path.Combine(userDataDir, "User");
                foreach (var f in new[] { "settings.json", "keybindings.json", "mcp.json" })
                    TrySyncFileIfChanged(Path.Combine(hostIdeUser, f), Path.Combine(isoIdeUser, f));
                if (Directory.Exists(Path.Combine(hostIdeUser, "snippets")))
                    CopyDirectoryFilesNonLocking(Path.Combine(hostIdeUser, "snippets"), Path.Combine(isoIdeUser, "snippets"));
            }
        }
    }

    private static void MergeSafeAntigravityAppStorage(string? hostRoamingAppData, string userDataDir, string isoRoamingDir, string? boundEmail, bool boundIsGcp)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        var existingUserDataStorage = Path.Combine(userDataDir, "app_storage.json");
        var existingRoamingStorage = Path.Combine(isoRoamingDir, "Antigravity", "app_storage.json");

        // 1. Pull safe non-auth UI preferences from host Antigravity first (theme, projects order, persona, CUA prefs)
        if (!string.IsNullOrWhiteSpace(hostRoamingAppData))
        {
            var hostStorage = ReadStringMapSafe(Path.Combine(hostRoamingAppData, "Antigravity", "app_storage.json"));
            foreach (var key in AntigravitySafeUiStorageKeys)
                if (hostStorage.TryGetValue(key, out var val)) merged[key] = val;
        }

        // 2. Preserve existing instance-local non-auth keys on subsequent launches
        foreach (var (k, v) in ReadStringMapSafe(existingUserDataStorage))
        {
            if (IsAuthStorageKey(k)) continue;
            merged[k] = v;
        }

        merged["ide-install-wizard-shown"] = "true";

        // 3. Enforce bound account identity (strictly isolated from host login)
        if (!string.IsNullOrWhiteSpace(boundEmail))
        {
            var tos = boundIsGcp ? "true" : "false";
            merged["agy.onboarding.lastLoginUsername"] = boundEmail;
            merged["agy.onboarding.lastLoginIsGcpTos"] = tos;
            merged["jetski.onboarding.lastLoginUsername"] = boundEmail;
            merged["jetski.onboarding.lastLoginIsGcpTos"] = tos;
        }

        var json = JsonSerializer.Serialize(merged, JsonRead.Indented);
        AtomicIo.WriteText(existingUserDataStorage, json);
        AtomicIo.WriteText(existingRoamingStorage, json);
    }

    private static bool IsAuthStorageKey(string key) =>
        key.Contains("lastLogin", StringComparison.OrdinalIgnoreCase)
        || key.Contains("token", StringComparison.OrdinalIgnoreCase)
        || key.Contains("oauth", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> ReadStringMapSafe(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return map;
        try
        {
            using var doc = JsonDocument.Parse(AtomicIo.ReadTextShared(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (var prop in doc.RootElement.EnumerateObject())
                map[prop.Name] = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.GetRawText();
        }
        catch { }
        return map;
    }

    private static void TrySyncFileIfChanged(string srcPath, string dstPath)
    {
        try
        {
            if (!File.Exists(srcPath) || PathsEqual(srcPath, dstPath)) return;
            var srcBytes = AtomicIo.ReadBytesShared(srcPath);
            if (File.Exists(dstPath))
            {
                try
                {
                    var dstBytes = AtomicIo.ReadBytesShared(dstPath);
                    if (srcBytes.AsSpan().SequenceEqual(dstBytes)) return;
                }
                catch { }
            }
            AtomicIo.WriteBytes(dstPath, srcBytes);
        }
        catch { }
    }

    private static void CopyDirectoryFilesNonLocking(string srcDir, string dstDir)
    {
        try
        {
            if (!Directory.Exists(srcDir) || PathsEqual(srcDir, dstDir)) return;
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(srcDir, file);
                if (string.IsNullOrWhiteSpace(rel) || rel.StartsWith("..", StringComparison.Ordinal)) continue;
                TrySyncFileIfChanged(file, Path.Combine(dstDir, rel));
            }
        }
        catch { }
    }

    private static bool SafeFileContains(string path, string needle)
    {
        try { return File.Exists(path) && AtomicIo.ReadTextShared(path).Contains(needle, StringComparison.Ordinal); }
        catch { return false; }
    }

    internal static bool TryEnsureDirectoryJunction(string linkPath, string targetPath, string allowedSandboxRoot)
    {
        try
        {
            var fullLink = NormalizeDirPath(linkPath);
            var fullTarget = NormalizeDirPath(targetPath);
            var fullSandbox = NormalizeDirPath(allowedSandboxRoot);

            if (!Directory.Exists(fullTarget) || PathsEqual(fullLink, fullTarget)) return false;
            if (!IsPathInside(fullLink, fullSandbox) || IsPathInside(fullTarget, fullLink)) return false;

            if (Directory.Exists(fullLink))
            {
                var attrs = File.GetAttributes(fullLink);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    var existingTarget = NormalizeReparseTarget(new DirectoryInfo(fullLink).LinkTarget);
                    if (!string.IsNullOrWhiteSpace(existingTarget) && PathsEqual(existingTarget, fullTarget))
                        return true;

                    // Unlink stale junction only (NEVER touches target)
                    Directory.Delete(fullLink, false);
                }
                else
                {
                    // Replace auto-generated empty/stub dir inside the isolated sandbox with a live junction
                    RemoveDirectoryJunctionsSafely(fullLink);
                    Directory.Delete(fullLink, true);
                }
            }
            else if (File.Exists(fullLink))
            {
                File.Delete(fullLink);
            }

            if (Path.GetDirectoryName(fullLink) is { Length: > 0 } parent)
                Directory.CreateDirectory(parent);

            return CreateNtfsDirectoryJunction(fullLink, fullTarget);
        }
        catch { return false; }
    }

    private static bool CreateNtfsDirectoryJunction(string fullLink, string fullTarget)
    {
        Directory.CreateDirectory(fullLink);
        var cleanTarget = fullTarget.Length == 2 && fullTarget[1] == ':' ? fullTarget + "\\" : fullTarget;
        var substituteName = cleanTarget.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? @"\??\" + cleanTarget[4..]
            : @"\??\" + cleanTarget;
        var printName = cleanTarget;

        var subBytes = Encoding.Unicode.GetBytes(substituteName);
        var printBytes = Encoding.Unicode.GetBytes(printName);
        var reparseDataLength = checked((ushort)(8 + subBytes.Length + 2 + printBytes.Length + 2));
        var buffer = new byte[8 + reparseDataLength];

        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), IoReparseTagMountPoint);
        BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), reparseDataLength);
        BitConverter.TryWriteBytes(buffer.AsSpan(6, 2), (ushort)0);
        BitConverter.TryWriteBytes(buffer.AsSpan(8, 2), (ushort)0);
        BitConverter.TryWriteBytes(buffer.AsSpan(10, 2), checked((ushort)subBytes.Length));
        BitConverter.TryWriteBytes(buffer.AsSpan(12, 2), checked((ushort)(subBytes.Length + 2)));
        BitConverter.TryWriteBytes(buffer.AsSpan(14, 2), checked((ushort)printBytes.Length));
        Buffer.BlockCopy(subBytes, 0, buffer, 16, subBytes.Length);
        Buffer.BlockCopy(printBytes, 0, buffer, 16 + subBytes.Length + 2, printBytes.Length);

        using var handle = CreateFileW(
            fullLink, GenericWrite, FileShareAll, IntPtr.Zero,
            OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid && DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            return true;

        try { Directory.Delete(fullLink, false); } catch { }
        return false;
    }

    internal static void RemoveDirectoryJunctionsSafely(string rootDir)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return;
        var stack = new Stack<string>();
        stack.Push(rootDir);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            try
            {
                if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0)
                {
                    // Unlink the mount point ONLY — never recurse into host target directory!
                    Directory.Delete(cur, false);
                    continue;
                }
                foreach (var sub in Directory.EnumerateDirectories(cur))
                    stack.Push(sub);
            }
            catch { }
        }
    }

    private static string NormalizeDirPath(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    private static string? NormalizeReparseTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.StartsWith(@"\??\", StringComparison.Ordinal) || s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[4..];
        try { return NormalizeDirPath(s); }
        catch { return s.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(NormalizeDirPath(a), NormalizeDirPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsPathInside(string candidate, string root)
    {
        var normCand = NormalizeDirPath(candidate);
        var normRoot = NormalizeDirPath(root);
        if (string.Equals(normCand, normRoot, StringComparison.OrdinalIgnoreCase)) return false;
        var prefix = normRoot.EndsWith(Path.DirectorySeparatorChar) ? normRoot : normRoot + Path.DirectorySeparatorChar;
        return normCand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAliveFromMap(int? pid, MultiInstanceAppKind kind, string? exe, Dictionary<int, string> map) =>
        pid is > 0 && map.TryGetValue(pid.Value, out var n) && NameMatches(n, kind, exe);

    private static bool IsProcessAlive(int? pid, MultiInstanceAppKind kind, string? exe)
    {
        if (pid is not > 0) return false;
        try { using var p = Process.GetProcessById(pid.Value); return !p.HasExited && NameMatches(p.ProcessName, kind, exe); }
        catch { return false; }
    }

    private static bool NameMatches(string name, MultiInstanceAppKind kind, string? exe) => kind switch
    {
        MultiInstanceAppKind.Codex => name.Equals("Codex", StringComparison.OrdinalIgnoreCase) || name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase),
        MultiInstanceAppKind.Antigravity => name.Equals("Antigravity", StringComparison.OrdinalIgnoreCase),
        _ => string.IsNullOrWhiteSpace(exe) || name.Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase)
    };

    private static void FocusPid(int pid)
    {
        try { using var p = Process.GetProcessById(pid); var h = p.MainWindowHandle; if (h != IntPtr.Zero) { if (IsIconic(h)) ShowWindow(h, 9); SetForegroundWindow(h); } } catch { }
    }

    internal static List<string> SplitCommandLineArgs(string input)
    {
        var res = new List<string>(); var cur = new StringBuilder(); bool inQ = false;
        foreach (var ch in input)
        {
            if (ch == '"') inQ = !inQ;
            else if (char.IsWhiteSpace(ch) && !inQ) { if (cur.Length > 0) { res.Add(cur.ToString()); cur.Clear(); } }
            else cur.Append(ch);
        }
        if (cur.Length > 0) res.Add(cur.ToString());
        return res;
    }
}
