using System.Diagnostics;

namespace FtcSwitcher.True3D;

internal readonly record struct AntiCheatMatch(
    string ProcessName,
    string Family);

internal readonly record struct AntiCheatGuardDecision(
    bool IsDetected,
    StageRunState? ForcedRunState,
    bool ShouldHideAllTopMostWindows,
    bool ShouldPauseInputHooks,
    IReadOnlyList<AntiCheatMatch> Matches,
    string? Reason);

/// <summary>
/// Detects kernel/user-mode anti-cheat processes (Vanguard, EAC, ACE, BattlEye, etc.)
/// so the stage immediately transitions to <see cref="StageRunState.S3Hibernated"/>,
/// hides all <c>TOPMOST</c> windows, and pauses input hooks (06 P-09).
/// </summary>
internal static class AntiCheatVisibilityGuard
{
    private static readonly Dictionary<string, string> ExactSignatures = new(StringComparer.OrdinalIgnoreCase)
    {
        // Riot Vanguard
        ["vgc"] = "Vanguard",
        ["vgtray"] = "Vanguard",
        ["vanguard"] = "Vanguard",
        ["vanguardtray"] = "Vanguard",

        // Easy Anti-Cheat (EAC)
        ["eac"] = "EAC",
        ["easyanticheat"] = "EAC",
        ["easyanticheat_eos"] = "EAC",
        ["easyanticheat_launcher"] = "EAC",

        // Tencent Anti-Cheat Expert (ACE)
        ["ace"] = "ACE",
        ["anticheatexpert"] = "ACE",
        ["anticheatexpertservice"] = "ACE",
        ["sguard32"] = "ACE",
        ["sguard64"] = "ACE",
        ["sguardsvc32"] = "ACE",
        ["sguardsvc64"] = "ACE",
        ["sguardupdate64"] = "ACE",
        ["ace-guard"] = "ACE",
        ["ace-guardclient"] = "ACE",
        ["ace-service64"] = "ACE",
        ["ace-tray"] = "ACE",

        // BattlEye
        ["battleye"] = "BattlEye",
        ["beservice"] = "BattlEye",
        ["beservice_x64"] = "BattlEye",
        ["beclient"] = "BattlEye",
        ["beclient_x64"] = "BattlEye",
        ["bedaisy"] = "BattlEye",

        // FACEIT & nProtect GameGuard (common companion anti-cheats)
        ["faceitservice"] = "FACEIT",
        ["faceitclient"] = "FACEIT",
        ["gamemon"] = "GameGuard",
        ["gamemon64"] = "GameGuard"
    };

    private static readonly (string Prefix, string Family)[] PrefixSignatures =
    [
        ("easyanticheat_", "EAC"),
        ("beservice_", "BattlEye"),
        ("ace-guard", "ACE"),
        ("ace-service", "ACE")
    ];

    public static IReadOnlyDictionary<string, string> DefaultSignatures => ExactSignatures;

    public static bool IsAntiCheatProcess(
        string? processName,
        out string family,
        IReadOnlySet<string>? extraNormalizedNames = null)
    {
        var normalized = NormalizeProcessName(processName);
        if (normalized.Length == 0)
        {
            family = string.Empty;
            return false;
        }

        if (ExactSignatures.TryGetValue(normalized, out var found))
        {
            family = found;
            return true;
        }

        foreach (var (prefix, fam) in PrefixSignatures)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                family = fam;
                return true;
            }
        }

        if (extraNormalizedNames is not null && extraNormalizedNames.Contains(normalized))
        {
            family = "Custom";
            return true;
        }

        family = string.Empty;
        return false;
    }

    /// <summary>
    /// Pure deterministic overload for offline unit tests.
    /// </summary>
    public static AntiCheatGuardDecision Evaluate(
        IEnumerable<string>? runningProcessNames,
        IEnumerable<string>? extraProcessNames = null)
    {
        if (runningProcessNames is null)
            return ClearDecision;

        HashSet<string>? extras = null;
        if (extraProcessNames is not null)
        {
            foreach (var raw in extraProcessNames)
            {
                var norm = NormalizeProcessName(raw);
                if (norm.Length > 0)
                {
                    extras ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    extras.Add(norm);
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<AntiCheatMatch>? matches = null;

        foreach (var raw in runningProcessNames)
        {
            var normalized = NormalizeProcessName(raw);
            if (normalized.Length == 0 || !seen.Add(normalized))
                continue;

            if (IsAntiCheatProcess(normalized, out var family, extras))
            {
                matches ??= new List<AntiCheatMatch>();
                matches.Add(new AntiCheatMatch(normalized, family));
            }
        }

        if (matches is null || matches.Count == 0)
            return ClearDecision;

        var families = matches
            .Select(m => m.Family)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var names = matches
            .Select(m => m.ProcessName)
            .ToArray();

        string reason = $"检测到反作弊进程（{string.Join(", ", families)}: {string.Join(", ", names)}），强制进入 S3 休眠并隐藏全部 TOPMOST 窗口";
        return new AntiCheatGuardDecision(
            IsDetected: true,
            ForcedRunState: StageRunState.S3Hibernated,
            ShouldHideAllTopMostWindows: true,
            ShouldPauseInputHooks: true,
            Matches: matches,
            Reason: reason);
    }

    /// <summary>
    /// Scans currently running local processes safely without requesting elevated handles or opening process memory.
    /// </summary>
    public static AntiCheatGuardDecision EvaluateRunningProcesses(IEnumerable<string>? extraProcessNames = null)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return ClearDecision;
        }

        var names = new List<string>(processes.Length);
        foreach (var proc in processes)
        {
            try
            {
                var name = proc.ProcessName;
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name);
            }
            catch
            {
                // Process may have exited or denied access; ignore cleanly.
            }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        return Evaluate(names, extraProcessNames);
    }

    private static readonly AntiCheatGuardDecision ClearDecision = new(
        IsDetected: false,
        ForcedRunState: null,
        ShouldHideAllTopMostWindows: false,
        ShouldPauseInputHooks: false,
        Matches: Array.Empty<AntiCheatMatch>(),
        Reason: null);

    internal static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = raw.Trim().Trim('"').Trim();
        int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        if (slash >= 0 && slash + 1 < trimmed.Length)
            trimmed = trimmed[(slash + 1)..];
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4)
            trimmed = trimmed[..^4];
        return trimmed.Trim();
    }
}
