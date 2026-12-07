using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace FtcSwitcher;

internal enum SwitcherAppTarget
{
    Codex = 0,
    Antigravity = 1
}

internal enum BadgeAnchorCorner
{
    TitleBarRight = 0,
    TopLeft = 1,
    TopRight = 2,
    BottomRight = 3,
    BottomLeft = 4
}

internal sealed class SwitcherSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static int _legacyMigrated;

    public const string ChatGptModeKey = "chatgpt";
    public const int DefaultTitleBarRightOffsetDip = 258;
    public const int DefaultTitleBarVerticalOffsetDip = 0;
    public const int DefaultAntigravityTitleBarRightOffsetDip = 180;
    public const int DefaultAntigravityTitleBarVerticalOffsetDip = 0;

    public int Version { get; set; } = 3;

    // Codex preferences
    public bool AutoRestartDesktop { get; set; } = true;
    public bool AutoFailoverOnQuotaZero { get; set; } = true;
    public bool ShowWindowBadge { get; set; } = true;
    public string PreferredGatewayProviderId { get; set; } = "company-gw";
    public string? SelectedChatGptAccountKey { get; set; }
    public DateTime? LastAccountOrModeSwitchUtc { get; set; }
    public BadgeAnchorCorner BadgeAnchor { get; set; } = BadgeAnchorCorner.TitleBarRight;
    public double BadgeOffsetXDip { get; set; } = DefaultTitleBarRightOffsetDip;
    public double BadgeOffsetYDip { get; set; } = DefaultTitleBarVerticalOffsetDip;
    public Dictionary<string, string> LastModelByMode { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Antigravity preferences
    public string? SelectedAntigravityAccountKey { get; set; }
    public DateTime? LastAntigravitySwitchUtc { get; set; }
    public bool AutoRestartAntigravity { get; set; } = true;
    public bool PreferHotSwitchAntigravity { get; set; } = false;
    public bool AutoFailoverAntigravityOnQuotaZero { get; set; } = true;
    public bool AutoOpenGeminiRelayOnQuotaZero { get; set; } = true;
    public bool ShowAntigravityBadge { get; set; } = true;
    public BadgeAnchorCorner AntigravityBadgeAnchor { get; set; } = BadgeAnchorCorner.TitleBarRight;
    public double AntigravityBadgeOffsetXDip { get; set; } = DefaultAntigravityTitleBarRightOffsetDip;
    public double AntigravityBadgeOffsetYDip { get; set; } = DefaultAntigravityTitleBarVerticalOffsetDip;

    // Gemini Quota Relay preferences (Antigravity -> Gemini CLI / Web MCP / API)
    public string? LastGeminiRelayWorkspace { get; set; }
    public string GeminiRelayApprovalMode { get; set; } = "auto_edit";
    public string GeminiRelayModel { get; set; } = string.Empty;
    public int GeminiMcpPort { get; set; } = 8787;

    // Shared UI state
    public SwitcherAppTarget LastActiveAppTab { get; set; } = SwitcherAppTarget.Codex;
    public TokenUsageRangePreset TokenUsageRange { get; set; } = TokenUsageRangePreset.Days30;

    public static string GetAppDataRoot(string? overrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return Path.GetFullPath(overrideRoot);
        }

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FtcSwitcher");

        EnsureLegacyCodexDataMigrated(root);
        return root;
    }

    /// <summary>
    /// Seamless one-time migration from legacy `%LOCALAPPDATA%\CodexModeSwitcher` to `%LOCALAPPDATA%\FtcSwitcher`
    /// so upgrading users keep all saved Codex accounts, gateway stashes, and preferences.
    /// </summary>
    private static void EnsureLegacyCodexDataMigrated(string newRoot)
    {
        if (Interlocked.CompareExchange(ref _legacyMigrated, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (File.Exists(Path.Combine(newRoot, "settings.json"))
                || Directory.Exists(Path.Combine(newRoot, "vault")))
            {
                return;
            }

            var legacyRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexModeSwitcher");
            if (!Directory.Exists(legacyRoot))
            {
                return;
            }

            CopyDirectoryIfMissing(legacyRoot, newRoot);
        }
        catch
        {
        }
    }

    private static void CopyDirectoryIfMissing(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            var target = Path.Combine(destDir, name);
            if (!File.Exists(target))
            {
                try { File.Copy(file, target, overwrite: false); } catch { }
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(subDir);
            if (name.Equals("probe-homes", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyDirectoryIfMissing(subDir, Path.Combine(destDir, name));
        }
    }

    public static string GetSettingsPath(string? appDataRoot = null) =>
        Path.Combine(GetAppDataRoot(appDataRoot), "settings.json");

    public static SwitcherSettings Load(string? appDataRoot = null)
    {
        var path = GetSettingsPath(appDataRoot);
        try
        {
            if (!File.Exists(path))
            {
                return new SwitcherSettings();
            }

            var json = File.ReadAllText(path, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<SwitcherSettings>(json, JsonOptions);
            if (loaded is null)
            {
                return new SwitcherSettings();
            }

            loaded.LastModelByMode = loaded.LastModelByMode is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(loaded.LastModelByMode, StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(loaded.PreferredGatewayProviderId))
            {
                loaded.PreferredGatewayProviderId = "company-gw";
            }

            if (loaded.Version < 3)
            {
                // Migrate legacy hot-switch default to Cockpit-style close -> inject -> relaunch
                // because Antigravity Desktop 2.0+ requires a clean restart to reload Electron/UI auth state.
                loaded.PreferHotSwitchAntigravity = false;
                loaded.Version = 3;
            }

            return loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SwitcherSettings();
        }
    }

    public bool TrySave(string? appDataRoot = null)
    {
        var path = GetSettingsPath(appDataRoot);
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tempPath = path + ".tmp." + Guid.NewGuid().ToString("N");
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void ResetBadgePlacement()
    {
        BadgeAnchor = BadgeAnchorCorner.TitleBarRight;
        BadgeOffsetXDip = DefaultTitleBarRightOffsetDip;
        BadgeOffsetYDip = DefaultTitleBarVerticalOffsetDip;
    }

    public void ResetAntigravityBadgePlacement()
    {
        AntigravityBadgeAnchor = BadgeAnchorCorner.TitleBarRight;
        AntigravityBadgeOffsetXDip = DefaultAntigravityTitleBarRightOffsetDip;
        AntigravityBadgeOffsetYDip = DefaultAntigravityTitleBarVerticalOffsetDip;
    }

    public void RememberModel(string modeKey, string? model)
    {
        if (string.IsNullOrWhiteSpace(modeKey) || string.IsNullOrWhiteSpace(model))
        {
            return;
        }

        LastModelByMode[modeKey.Trim()] = model.Trim();
    }

    public string? GetRememberedModel(string modeKey)
    {
        if (string.IsNullOrWhiteSpace(modeKey))
        {
            return null;
        }

        return LastModelByMode.TryGetValue(modeKey.Trim(), out var model) && !string.IsNullOrWhiteSpace(model)
            ? model
            : null;
    }

    public static bool IsRunAtStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            var value = key?.GetValue("FtcSwitcher") as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetRunAtStartup(bool enabled, string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null)
            {
                return false;
            }

            // Clean up legacy registry value if present so both don't auto-start together.
            key.DeleteValue("CodexModeSwitcher", throwOnMissingValue: false);

            if (enabled)
            {
                key.SetValue("FtcSwitcher", $"\"{executablePath}\" --background");
            }
            else
            {
                key.DeleteValue("FtcSwitcher", throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
