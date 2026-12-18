using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Win32;

namespace FtcSwitcher;

internal enum SwitcherAppTarget { Codex = 0, Antigravity = 1 }
internal enum QuotaPollMode { LowFrequency = 0, PassiveOnly = 1, ManualOnly = 2 }
internal enum BadgeAnchorCorner { TitleBarRight = 0, TopLeft = 1, TopRight = 2, BottomRight = 3, BottomLeft = 4 }
internal enum BadgeVisualMode { PillBar = 0, CuteOrb = 1 }
internal enum OrbMascotKind { MochiCat = 0, StarBunny = 1, HoneyBear = 2, MinimalRing = 3, CustomAvatar = 4 }
internal enum UiCornerStyle { CuteRound = 0, Refined = 1, Crisp = 2 }

internal sealed class SwitcherSettings
{
    private static readonly ConcurrentDictionary<string, (long Ticks, long Len, string RawJson)> LoadCache = new(StringComparer.OrdinalIgnoreCase);
    private static int _legacyMigrated;

    public const string ChatGptModeKey = "chatgpt";
    public const int DefaultTitleBarRightOffsetDip = 258;
    public const int DefaultTitleBarVerticalOffsetDip = 0;
    public const int DefaultAntigravityTitleBarRightOffsetDip = 180;
    public const int DefaultAntigravityTitleBarVerticalOffsetDip = 0;

    public int Version { get; set; } = 4;
    public bool AutoRestartDesktop { get; set; } = true;
    public bool AutoFailoverOnQuotaZero { get; set; } = false;
    public bool ShowWindowBadge { get; set; } = true;
    public QuotaPollMode QuotaPollMode { get; set; } = QuotaPollMode.LowFrequency;
    public int QuotaAutoPollIntervalMinutes { get; set; } = QuotaRequestGuard.DefaultAutoPollIntervalMinutes;
    public bool PollOnlyWhenClientRunning { get; set; } = true;
    public int AutoFailoverCooldownMinutes { get; set; } = QuotaRequestGuard.DefaultFailoverCooldownMinutes;
    public bool AntigravityBackgroundTokenKeepAlive { get; set; } = false;
    public bool AntigravityPreferOfficialCliQuota { get; set; } = true;
    public string PreferredGatewayProviderId { get; set; } = "company-gw";
    public string? SelectedChatGptAccountKey { get; set; }
    public DateTime? LastAccountOrModeSwitchUtc { get; set; }
    public BadgeAnchorCorner BadgeAnchor { get; set; } = BadgeAnchorCorner.TitleBarRight;
    public double BadgeOffsetXDip { get; set; } = DefaultTitleBarRightOffsetDip;
    public double BadgeOffsetYDip { get; set; } = DefaultTitleBarVerticalOffsetDip;
    public Dictionary<string, string> LastModelByMode { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? SelectedAntigravityAccountKey { get; set; }
    public DateTime? LastAntigravitySwitchUtc { get; set; }
    public bool AutoRestartAntigravity { get; set; } = true;
    public bool PreferHotSwitchAntigravity { get; set; } = false;
    public bool AutoFailoverAntigravityOnQuotaZero { get; set; } = false;
    public bool AutoOpenGeminiRelayOnQuotaZero { get; set; } = true;
    public bool ShowAntigravityBadge { get; set; } = true;
    public BadgeAnchorCorner AntigravityBadgeAnchor { get; set; } = BadgeAnchorCorner.TitleBarRight;
    public double AntigravityBadgeOffsetXDip { get; set; } = DefaultAntigravityTitleBarRightOffsetDip;
    public double AntigravityBadgeOffsetYDip { get; set; } = DefaultAntigravityTitleBarVerticalOffsetDip;

    public string? LastGeminiRelayWorkspace { get; set; }
    public string GeminiRelayApprovalMode { get; set; } = "auto_edit";
    public string GeminiRelayModel { get; set; } = string.Empty;
    public int GeminiMcpPort { get; set; } = 8787;

    public int MobileRemotePort { get; set; } = MobileRemoteServer.DefaultPort;
    public int MobileRemoteDiscoveryPort { get; set; } = MobileNetworkDiscoveryService.DefaultDiscoveryPort;
    public bool MobileRemoteAllowLan { get; set; } = true;
    public bool MobileRemoteAutoStart { get; set; } = false;
    public string MobileRemoteSignalingUrl { get; set; } = string.Empty;
    public string MobileRemoteStunServers { get; set; } = string.Empty;
    public string MobileRemoteTurnUrl { get; set; } = string.Empty;
    public string MobileRemoteTurnUsername { get; set; } = string.Empty;
    public string MobileRemoteTurnPassword { get; set; } = string.Empty;
    public string MobileRemoteTunnelToken { get; set; } = string.Empty;
    public string MobileRemotePublicBaseUrl { get; set; } = string.Empty;
    public string MobileNotifyWebhookUrl { get; set; } = string.Empty;
    public string MobileNotifyWebhookSecret { get; set; } = string.Empty;
    public bool MobileNotifyOnAgentFinish { get; set; } = true;
    public bool MobileNotifyOnQuotaZero { get; set; } = true;
    public List<string> MobileRecentWorkspaces { get; set; } = [];

    public SwitcherAppTarget LastActiveAppTab { get; set; } = SwitcherAppTarget.Codex;
    public TokenUsageRangePreset TokenUsageRange { get; set; } = TokenUsageRangePreset.Days30;

    // UI Appearance & Cute Orb Style Customization
    public string UiThemePreset { get; set; } = "cloud_cream";
    public string? UiCustomAccentHex { get; set; }
    public BadgeVisualMode BadgeStyle { get; set; } = BadgeVisualMode.PillBar;
    public OrbMascotKind OrbMascot { get; set; } = OrbMascotKind.MochiCat;
    public UiCornerStyle CornerStyle { get; set; } = UiCornerStyle.CuteRound;
    public int UiWindowOpacityPercent { get; set; } = 100;
    public bool OrbAlwaysVisible { get; set; } = true;
    public int? OrbScreenX { get; set; }
    public int? OrbScreenY { get; set; }
    public AvatarRecipe? CustomAvatar { get; set; }
    public bool CompanionStatusBubblesEnabled { get; set; } = true;
    public bool CompanionCareLinesEnabled { get; set; } = true;
    public bool True3DPersistentGpuOrb { get; set; } = true;
    public bool True3DLowRamStaticMode { get; set; } = false;
    public bool OrbLeftDragMovesWindow { get; set; } = false;

    // Startup Elevation & Cloud Sync Quick Preferences
    public bool AlwaysRunAsAdministrator { get; set; } = false;
    public bool StartupBoostEnabled { get; set; } = true;
    public bool CloudSyncAutoOnStartup { get; set; } = true;
    public int CloudSyncStartupDelaySeconds { get; set; } = 5;
    public DateTime? CloudSyncLastUtc { get; set; }
    public string? CloudSyncLastSummary { get; set; }

    // V4 True 3D Action, Theatrical Skill VFX, Window Dock, Desktop GI & Audio/Typing Pulse Preferences
    public bool SkillCutInBannerEnabled { get; set; } = true;
    public int PerformanceQuality { get; set; }
    public bool PerformanceReduceFlash { get; set; }
    public bool SkillSfxEnabled { get; set; } = true;
    public bool SkillScreenShatterEnabled { get; set; } = true;
    public bool SkillFileIllusionEnabled { get; set; } = true;
    public bool SkillGlobalHotkeysEnabled { get; set; } = true;
    public bool True3DDesktopGiEnabled { get; set; } = true;
    public bool True3DFullscreenYieldEnabled { get; set; } = true;
    public bool True3DMusicPulseEnabled { get; set; } = false;
    public bool True3DTypingAuraEnabled { get; set; } = true;
    public int True3DDockMode { get; set; } = 0; // 0=FreeFloat, 1=SitOnWindowTop, 2=PeekWindowSide, 3=SitOnTaskbar
    public bool AiBugSlashEnabled { get; set; } = true;

    public static string GetAppDataRoot(string? overrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return Path.GetFullPath(overrideRoot);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FtcSwitcher");
        EnsureLegacyCodexDataMigrated(root);
        return root;
    }

    private static void EnsureLegacyCodexDataMigrated(string newRoot)
    {
        if (Interlocked.CompareExchange(ref _legacyMigrated, 1, 0) != 0) return;
        try
        {
            if (File.Exists(Path.Combine(newRoot, "settings.json")) || Directory.Exists(Path.Combine(newRoot, "vault"))) return;
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexModeSwitcher");
            if (Directory.Exists(legacy)) CopyDirectoryIfMissing(legacy, newRoot);
        }
        catch { }
    }

    private static void CopyDirectoryIfMissing(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src))
        {
            var t = Path.Combine(dst, Path.GetFileName(f));
            if (!File.Exists(t)) try { File.Copy(f, t, false); } catch { }
        }

        foreach (var d in Directory.EnumerateDirectories(src))
        {
            var n = Path.GetFileName(d);
            if (!n.Equals("probe-homes", StringComparison.OrdinalIgnoreCase)) CopyDirectoryIfMissing(d, Path.Combine(dst, n));
        }
    }

    public static void ClearLoadCache() => LoadCache.Clear();

    public static string GetSettingsPath(string? appDataRoot = null) => Path.Combine(GetAppDataRoot(appDataRoot), "settings.json");

    public static SwitcherSettings Load(string? appDataRoot = null)
    {
        var path = GetSettingsPath(appDataRoot);
        try
        {
            if (!AtomicIo.TryGetStamp(path, out var ticks, out var len)) return new SwitcherSettings();
            string json;
            if (LoadCache.TryGetValue(path, out var hit) && hit.Ticks == ticks && hit.Len == len)
            {
                json = hit.RawJson;
            }
            else
            {
                json = AtomicIo.ReadTextShared(path);
                LoadCache[path] = (ticks, len, json);
            }

            var loaded = JsonSerializer.Deserialize<SwitcherSettings>(json, JsonRead.Indented);
            if (loaded is null) return new SwitcherSettings();
            loaded.LastModelByMode = loaded.LastModelByMode is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(loaded.LastModelByMode, StringComparer.OrdinalIgnoreCase);
            loaded.MobileRecentWorkspaces ??= [];
            if (loaded.MobileRemotePort <= 0) loaded.MobileRemotePort = MobileRemoteServer.DefaultPort;
            if (string.IsNullOrWhiteSpace(loaded.PreferredGatewayProviderId)) loaded.PreferredGatewayProviderId = "company-gw";
            if (string.IsNullOrWhiteSpace(loaded.UiThemePreset)) loaded.UiThemePreset = "cloud_cream";
            loaded.UiWindowOpacityPercent = Math.Clamp(loaded.UiWindowOpacityPercent <= 0 ? 100 : loaded.UiWindowOpacityPercent, 75, 100);
            loaded.CustomAvatar?.Clamp();
            if (loaded.Version < 3) { loaded.PreferHotSwitchAntigravity = false; }
            if (loaded.Version < 4)
            {
                loaded.QuotaPollMode = QuotaPollMode.LowFrequency;
                loaded.QuotaAutoPollIntervalMinutes = QuotaRequestGuard.DefaultAutoPollIntervalMinutes;
                loaded.PollOnlyWhenClientRunning = true;
                loaded.AutoFailoverCooldownMinutes = QuotaRequestGuard.DefaultFailoverCooldownMinutes;
                loaded.AntigravityBackgroundTokenKeepAlive = false;
                loaded.AntigravityPreferOfficialCliQuota = true;
                loaded.AutoFailoverAntigravityOnQuotaZero = false;
                loaded.AutoFailoverOnQuotaZero = false;
                loaded.PreferHotSwitchAntigravity = false;
                loaded.Version = 4;
            }
            loaded.QuotaAutoPollIntervalMinutes = QuotaRequestGuard.ClampAutoPollMinutes(loaded.QuotaAutoPollIntervalMinutes);
            loaded.AutoFailoverCooldownMinutes = QuotaRequestGuard.ClampFailoverCooldownMinutes(loaded.AutoFailoverCooldownMinutes);
            return loaded;
        }
        catch { return new SwitcherSettings(); }
    }

    public bool TrySave(string? appDataRoot = null)
    {
        var path = GetSettingsPath(appDataRoot);
        try
        {
            var json = JsonSerializer.Serialize(this, JsonRead.Indented);
            AtomicIo.WriteText(path, json);
            if (AtomicIo.TryGetStamp(path, out var ticks, out var len)) LoadCache[path] = (ticks, len, json);
            return true;
        }
        catch { return false; }
    }

    public void ResetBadgePlacement() { BadgeAnchor = BadgeAnchorCorner.TitleBarRight; BadgeOffsetXDip = DefaultTitleBarRightOffsetDip; BadgeOffsetYDip = DefaultTitleBarVerticalOffsetDip; }
    public void ResetAntigravityBadgePlacement() { AntigravityBadgeAnchor = BadgeAnchorCorner.TitleBarRight; AntigravityBadgeOffsetXDip = DefaultAntigravityTitleBarRightOffsetDip; AntigravityBadgeOffsetYDip = DefaultAntigravityTitleBarVerticalOffsetDip; }
    public void ResetOrbPlacement() { OrbScreenX = null; OrbScreenY = null; }
    public void RememberModel(string modeKey, string? model) { if (!string.IsNullOrWhiteSpace(modeKey) && !string.IsNullOrWhiteSpace(model)) LastModelByMode[modeKey.Trim()] = model.Trim(); }
    public string? GetRememberedModel(string modeKey) => !string.IsNullOrWhiteSpace(modeKey) && LastModelByMode.TryGetValue(modeKey.Trim(), out var m) && !string.IsNullOrWhiteSpace(m) ? m : null;

    public static bool IsRunAtStartupEnabled()
    {
        return StartupElevationService.IsElevatedTaskRegistered() || StartupElevationService.IsLegacyRegistryStartupEnabled();
    }

    public static bool SetRunAtStartup(bool enabled, string executablePath) =>
        SetRunAtStartup(enabled, executablePath, out _);

    public static bool SetRunAtStartup(bool enabled, string executablePath, out string message, bool preferElevatedTask = false)
    {
        if (enabled)
        {
            if (preferElevatedTask)
                return StartupElevationService.EnableElevatedStartup(executablePath, out message, allowUacPrompt: true);
            return SetLegacyRegistryStartup(true, executablePath, out message);
        }

        return StartupElevationService.DisableElevatedStartup(out message, allowUacPrompt: true);
    }

    public static bool SetLegacyRegistryStartup(bool enabled, string executablePath, out string message)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key is null) { message = "无法访问启动项注册表。"; return false; }
            key.DeleteValue("CodexModeSwitcher", false);
            if (enabled)
            {
                key.SetValue("FtcSwitcher", $"\"{executablePath}\" --background --startup-boost");
                message = "已启用普通注册表开机自启。";
            }
            else
            {
                key.DeleteValue("FtcSwitcher", false);
                message = "已清理注册表开机自启。";
            }
            return true;
        }
        catch (Exception ex)
        {
            message = $"写入注册表开机自启失败：{ex.Message}";
            return false;
        }
    }
}
