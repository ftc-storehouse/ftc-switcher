using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher.Agents;

internal enum SessionLocateOutcome
{
    Matched = 0,
    ManualFallback = 1
}

internal enum SessionLocateMatchStage
{
    None = 0,
    Pid = 1,
    ProcessAndWorkspace = 2,
    ToolName = 3
}

internal enum SessionLocateFallbackReason
{
    None = 0,
    InvalidQuery = 1,
    NoCandidateWindows = 2,
    NoMatchingWindow = 3,
    AmbiguousPidWindows = 4,
    AmbiguousWorkspaceWindows = 5,
    AmbiguousToolWindows = 6
}

internal readonly record struct DesktopWindowSnapshot(
    nint Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    bool IsVisible = true,
    bool IsMinimized = false,
    string? ClassName = null);

internal readonly record struct SessionLocateQuery(
    string Tool,
    string? WorkspaceAlias = null,
    string? SessionId = null,
    int? SourcePid = null)
{
    public static SessionLocateQuery FromEvent(in CompanionTaskEvent ev, int? sourcePid = null) =>
        new(ev.Tool, ev.WorkspaceAlias, ev.SessionId, sourcePid);
}

internal sealed record SessionLocateResult(
    SessionLocateOutcome Outcome,
    nint WindowHandle,
    double Confidence,
    SessionLocateMatchStage MatchStage,
    SessionLocateFallbackReason FallbackReason,
    int CandidateCount,
    string SafeHint,
    string? MatchedProcessName = null,
    int? MatchedProcessId = null);

internal interface IDesktopWindowSnapshotProvider
{
    IReadOnlyList<DesktopWindowSnapshot> CaptureWindows();
}

internal sealed class StaticDesktopWindowSnapshotProvider : IDesktopWindowSnapshotProvider
{
    private readonly IReadOnlyList<DesktopWindowSnapshot> _windows;

    public StaticDesktopWindowSnapshotProvider(IReadOnlyList<DesktopWindowSnapshot>? windows)
    {
        _windows = windows ?? Array.Empty<DesktopWindowSnapshot>();
    }

    public IReadOnlyList<DesktopWindowSnapshot> CaptureWindows() => _windows;
}

/// <summary>
/// Read-only Win32 top-level window snapshot enumerator (zero cross-process memory access).
/// </summary>
internal sealed class Win32DesktopWindowSnapshotProvider : IDesktopWindowSnapshotProvider
{
    private const uint GwOwner = 4;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    public IReadOnlyList<DesktopWindowSnapshot> CaptureWindows()
    {
        var list = new List<DesktopWindowSnapshot>();
        var pidNameCache = new Dictionary<int, string>();

        EnumWindows((hwnd, lParam) =>
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero)
                return true;

            _ = lParam;
            _ = GetWindowThreadProcessId(hwnd, out uint rawPid);
            if (rawPid == 0 || rawPid > int.MaxValue)
                return true;

            int pid = (int)rawPid;
            if (!pidNameCache.TryGetValue(pid, out var procName))
            {
                procName = ResolveProcessName(pid);
                pidNameCache[pid] = procName;
            }

            string title = ReadWindowText(hwnd);
            string className = ReadClassName(hwnd);
            bool minimized = IsIconic(hwnd);
            list.Add(new DesktopWindowSnapshot(hwnd, pid, procName, title, IsVisible: true, IsMinimized: minimized, ClassName: className));
            return true;
        }, IntPtr.Zero);

        return list;
    }

    private static string ResolveProcessName(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.ProcessName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadWindowText(IntPtr hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return string.Empty;
        int cap = Math.Min(len + 1, 512);
        var sb = new StringBuilder(cap);
        _ = GetWindowTextW(hwnd, sb, cap);
        return sb.ToString();
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int read = GetClassNameW(hwnd, sb, sb.Capacity);
        return read > 0 ? sb.ToString(0, read) : string.Empty;
    }
}

/// <summary>
/// Deterministic, read-only original-session window locator (00 §2, §5.2; 06 T-01).
/// Resolves a unique target window strictly in order:
/// <c>PID → ProcessName + WorkspaceAlias → ToolName</c>.
/// When multiple windows are ambiguous or no window matches, returns
/// <see cref="SessionLocateOutcome.ManualFallback"/> with a safe hint (never raw titles or secrets).
/// </summary>
internal sealed class AgentSessionLocator
{
    private static readonly HashSet<string> SharedHostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "windowsterminal", "wt", "pwsh", "powershell", "cmd", "conhost",
        "wezterm-gui", "alacritty", "mintty", "warp",
        "code", "code - insiders", "cursor", "windsurf"
    };

    private static readonly Dictionary<string, string[]> DedicatedToolProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["codex"] = ["codex", "openai.codex", "codex-desktop", "codex-cli"],
        ["claude"] = ["claude", "claude-code", "claude-desktop"],
        ["antigravity"] = ["antigravity", "agy"]
    };

    private static readonly Dictionary<string, string[]> ToolTitleKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["codex"] = ["codex"],
        ["claude"] = ["claude"],
        ["antigravity"] = ["antigravity"]
    };

    private readonly Func<IReadOnlyList<DesktopWindowSnapshot>> _snapshotProvider;

    public AgentSessionLocator(IDesktopWindowSnapshotProvider? provider = null)
    {
        var effective = provider ?? new Win32DesktopWindowSnapshotProvider();
        _snapshotProvider = effective.CaptureWindows;
    }

    public AgentSessionLocator(Func<IReadOnlyList<DesktopWindowSnapshot>> snapshotProvider)
    {
        ArgumentNullException.ThrowIfNull(snapshotProvider);
        _snapshotProvider = snapshotProvider;
    }

    public SessionLocateResult Locate(in CompanionTaskEvent ev, int? sourcePid = null) =>
        Locate(SessionLocateQuery.FromEvent(in ev, sourcePid));

    public SessionLocateResult Locate(string tool, string? workspaceAlias, string? sessionId, int? sourcePid = null) =>
        Locate(new SessionLocateQuery(tool, workspaceAlias, sessionId, sourcePid));

    public SessionLocateResult Locate(in SessionLocateQuery query)
    {
        IReadOnlyList<DesktopWindowSnapshot> windows;
        try
        {
            windows = _snapshotProvider() ?? Array.Empty<DesktopWindowSnapshot>();
        }
        catch
        {
            windows = Array.Empty<DesktopWindowSnapshot>();
        }
        return Locate(in query, windows);
    }

    public static SessionLocateResult Locate(
        in CompanionTaskEvent ev,
        IReadOnlyList<DesktopWindowSnapshot>? windows,
        int? sourcePid = null)
    {
        return Locate(SessionLocateQuery.FromEvent(in ev, sourcePid), windows);
    }

    public static SessionLocateResult Locate(
        in SessionLocateQuery query,
        IReadOnlyList<DesktopWindowSnapshot>? windows)
    {
        string tool = AgentPrivacySanitizer.NormalizeToolId(query.Tool, string.Empty);
        string safeWs = AgentPrivacySanitizer.ResolveWorkspaceAlias(query.WorkspaceAlias, null);
        bool hasSpecificWorkspace = !string.IsNullOrWhiteSpace(query.WorkspaceAlias)
            && !safeWs.Equals(AgentPrivacySanitizer.DefaultWorkspaceAlias, StringComparison.OrdinalIgnoreCase);
        string? safeSession = SanitizeSessionToken(query.SessionId);
        int? sourcePid = query.SourcePid is > 0 ? query.SourcePid.Value : null;

        string toolLabel = FormatToolLabel(tool);

        if (tool.Length == 0 && !hasSpecificWorkspace && !sourcePid.HasValue)
        {
            return ManualFallback(
                SessionLocateFallbackReason.InvalidQuery,
                candidateCount: 0,
                "缺少定位所需的工具、工作区或进程信息，请手动切换到原会话窗口。");
        }

        var eligible = FilterEligibleWindows(windows);
        if (eligible.Count == 0)
        {
            return ManualFallback(
                SessionLocateFallbackReason.NoCandidateWindows,
                candidateCount: 0,
                BuildSafeFallbackHint(SessionLocateFallbackReason.NoCandidateWindows, toolLabel, hasSpecificWorkspace ? safeWs : null, 0));
        }

        // Stage 1: PID match
        if (sourcePid.HasValue)
        {
            var pidMatches = eligible.Where(w => w.ProcessId == sourcePid.Value).ToList();
            if (pidMatches.Count == 1)
            {
                var win = pidMatches[0];
                double conf = 0.95;
                if (tool.Length > 0 && IsDedicatedProcess(tool, win.ProcessName)) conf += 0.03;
                if ((safeSession is not null && ContainsTokenIgnoreCase(win.Title, safeSession))
                    || (hasSpecificWorkspace && ContainsTokenIgnoreCase(win.Title, safeWs)))
                {
                    conf += 0.02;
                }
                return Matched(win, Math.Min(1.0, conf), SessionLocateMatchStage.Pid, toolLabel);
            }

            if (pidMatches.Count > 1)
            {
                if (safeSession is not null)
                {
                    var bySession = pidMatches.Where(w => ContainsTokenIgnoreCase(w.Title, safeSession)).ToList();
                    if (bySession.Count == 1)
                        return Matched(bySession[0], 0.96, SessionLocateMatchStage.Pid, toolLabel);
                }

                if (hasSpecificWorkspace)
                {
                    var byWs = pidMatches.Where(w => ContainsTokenIgnoreCase(w.Title, safeWs)).ToList();
                    if (byWs.Count == 1)
                        return Matched(byWs[0], 0.94, SessionLocateMatchStage.Pid, toolLabel);
                }

                return ManualFallback(
                    SessionLocateFallbackReason.AmbiguousPidWindows,
                    pidMatches.Count,
                    BuildSafeFallbackHint(SessionLocateFallbackReason.AmbiguousPidWindows, toolLabel, hasSpecificWorkspace ? safeWs : null, pidMatches.Count));
            }
        }

        // Stage 2: ProcessName + WorkspaceAlias
        if (hasSpecificWorkspace)
        {
            var procWsMatches = eligible
                .Where(w => (tool.Length == 0 || IsEligibleProcessForTool(tool, w.ProcessName))
                            && ContainsTokenIgnoreCase(w.Title, safeWs))
                .ToList();

            if (procWsMatches.Count == 1)
            {
                var win = procWsMatches[0];
                bool strong = tool.Length > 0 && (IsDedicatedProcess(tool, win.ProcessName) || TitleMentionsTool(tool, win.Title));
                double conf = strong ? 0.86 : 0.80;
                return Matched(win, conf, SessionLocateMatchStage.ProcessAndWorkspace, toolLabel);
            }

            if (procWsMatches.Count > 1)
            {
                if (safeSession is not null)
                {
                    var bySession = procWsMatches.Where(w => ContainsTokenIgnoreCase(w.Title, safeSession)).ToList();
                    if (bySession.Count == 1)
                        return Matched(bySession[0], 0.90, SessionLocateMatchStage.ProcessAndWorkspace, toolLabel);
                }

                if (tool.Length > 0)
                {
                    var dedicated = procWsMatches.Where(w => IsDedicatedProcess(tool, w.ProcessName)).ToList();
                    if (dedicated.Count == 1)
                        return Matched(dedicated[0], 0.86, SessionLocateMatchStage.ProcessAndWorkspace, toolLabel);
                    if (dedicated.Count > 1)
                    {
                        return ManualFallback(
                            SessionLocateFallbackReason.AmbiguousWorkspaceWindows,
                            dedicated.Count,
                            BuildSafeFallbackHint(SessionLocateFallbackReason.AmbiguousWorkspaceWindows, toolLabel, safeWs, dedicated.Count));
                    }

                    var titleTagged = procWsMatches.Where(w => TitleMentionsTool(tool, w.Title)).ToList();
                    if (titleTagged.Count == 1)
                        return Matched(titleTagged[0], 0.84, SessionLocateMatchStage.ProcessAndWorkspace, toolLabel);
                    if (titleTagged.Count > 1)
                    {
                        return ManualFallback(
                            SessionLocateFallbackReason.AmbiguousWorkspaceWindows,
                            titleTagged.Count,
                            BuildSafeFallbackHint(SessionLocateFallbackReason.AmbiguousWorkspaceWindows, toolLabel, safeWs, titleTagged.Count));
                    }
                }

                return ManualFallback(
                    SessionLocateFallbackReason.AmbiguousWorkspaceWindows,
                    procWsMatches.Count,
                    BuildSafeFallbackHint(SessionLocateFallbackReason.AmbiguousWorkspaceWindows, toolLabel, safeWs, procWsMatches.Count));
            }
        }

        // Stage 3: ToolName match (dedicated process or explicit tool keyword in title)
        if (tool.Length > 0)
        {
            var dedicatedOnly = eligible.Where(w => IsDedicatedProcess(tool, w.ProcessName)).ToList();
            var toolMatches = dedicatedOnly.Count > 0
                ? dedicatedOnly
                : eligible.Where(w => TitleMentionsTool(tool, w.Title)).ToList();

            if (toolMatches.Count == 1)
            {
                double conf = hasSpecificWorkspace ? 0.55 : 0.65;
                return Matched(toolMatches[0], conf, SessionLocateMatchStage.ToolName, toolLabel);
            }

            if (toolMatches.Count > 1)
            {
                return ManualFallback(
                    SessionLocateFallbackReason.AmbiguousToolWindows,
                    toolMatches.Count,
                    BuildSafeFallbackHint(SessionLocateFallbackReason.AmbiguousToolWindows, toolLabel, hasSpecificWorkspace ? safeWs : null, toolMatches.Count));
            }
        }

        return ManualFallback(
            SessionLocateFallbackReason.NoMatchingWindow,
            candidateCount: 0,
            BuildSafeFallbackHint(SessionLocateFallbackReason.NoMatchingWindow, toolLabel, hasSpecificWorkspace ? safeWs : null, 0));
    }

    private static List<DesktopWindowSnapshot> FilterEligibleWindows(IReadOnlyList<DesktopWindowSnapshot>? windows)
    {
        var list = new List<DesktopWindowSnapshot>();
        if (windows is null || windows.Count == 0)
            return list;

        var seen = new HashSet<nint>();
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.Handle == 0 || !w.IsVisible)
                continue;
            if (seen.Add(w.Handle))
                list.Add(w);
        }
        return list;
    }

    private static bool IsDedicatedProcess(string canonicalTool, string? processName)
    {
        var normProc = NormalizeProcessName(processName);
        if (normProc.Length == 0) return false;

        if (DedicatedToolProcesses.TryGetValue(canonicalTool, out var known))
        {
            for (int i = 0; i < known.Length; i++)
            {
                if (normProc.Equals(known[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        return normProc.Equals(canonicalTool, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEligibleProcessForTool(string canonicalTool, string? processName)
    {
        if (IsDedicatedProcess(canonicalTool, processName))
            return true;

        var normProc = NormalizeProcessName(processName);
        if (normProc.Length == 0)
            return false;

        return SharedHostProcesses.Contains(normProc);
    }

    private static bool TitleMentionsTool(string canonicalTool, string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;

        if (ToolTitleKeywords.TryGetValue(canonicalTool, out var keywords))
        {
            for (int i = 0; i < keywords.Length; i++)
            {
                if (ContainsTokenIgnoreCase(title, keywords[i]))
                    return true;
            }
            return false;
        }

        return ContainsTokenIgnoreCase(title, canonicalTool);
    }

    private static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim().Trim('"', '\'');
        int slash = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
        if (slash >= 0 && slash + 1 < s.Length)
            s = s[(slash + 1)..];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
            s = s[..^4];
        return s.Trim().ToLowerInvariant();
    }

    private static string? SanitizeSessionToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = AgentPrivacySanitizer.SanitizeIdentifier(raw, 64);
        if (string.IsNullOrWhiteSpace(s) || s.Length < 6 || s.Equals("default", StringComparison.OrdinalIgnoreCase))
            return null;
        return s;
    }

    internal static bool ContainsTokenIgnoreCase(string? haystack, string needle)
    {
        if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(needle))
            return false;

        int index = 0;
        while (index <= haystack.Length - needle.Length)
        {
            int found = haystack.IndexOf(needle, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                return false;

            bool leftOk = found == 0 || !IsTokenWordChar(haystack[found - 1]);
            int after = found + needle.Length;
            bool rightOk = after == haystack.Length || !IsTokenWordChar(haystack[after]);
            if (leftOk && rightOk)
                return true;

            index = found + 1;
        }
        return false;
    }

    private static bool IsTokenWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    private static string FormatToolLabel(string canonicalTool) => canonicalTool switch
    {
        "codex" => "Codex",
        "claude" => "Claude",
        "antigravity" => "Antigravity",
        "" => "目标代理",
        _ => AgentPrivacySanitizer.SanitizeToolName(canonicalTool) ?? "目标代理"
    };

    private static string BuildSafeFallbackHint(
        SessionLocateFallbackReason reason,
        string toolLabel,
        string? safeWorkspaceAlias,
        int candidateCount)
    {
        string wsPart = !string.IsNullOrWhiteSpace(safeWorkspaceAlias)
            ? $"（工作区：{safeWorkspaceAlias}）"
            : string.Empty;

        string raw = reason switch
        {
            SessionLocateFallbackReason.NoCandidateWindows =>
                $"当前未检测到可用桌面窗口，请手动切换到 {toolLabel} 原会话窗口{wsPart}。",
            SessionLocateFallbackReason.AmbiguousPidWindows =>
                $"检测到 {candidateCount} 个同进程（{toolLabel}）窗口，为避免误跳请手动切换到原会话窗口{wsPart}。",
            SessionLocateFallbackReason.AmbiguousWorkspaceWindows =>
                $"检测到 {candidateCount} 个匹配的 {toolLabel} 候选窗口{wsPart}，存在歧义，请手动切换并核对原会话。",
            SessionLocateFallbackReason.AmbiguousToolWindows =>
                $"检测到 {candidateCount} 个 {toolLabel} 窗口且无法唯一区分，请手动切换到对应原会话窗口{wsPart}。",
            SessionLocateFallbackReason.NoMatchingWindow =>
                $"未找到匹配的 {toolLabel} 窗口{wsPart}，请手动打开或切换到对应原会话窗口。",
            _ => "无法唯一定位目标窗口，请手动切换到原会话窗口。"
        };

        return AgentPrivacySanitizer.SanitizeSummary(raw, 160) ?? "无法唯一定位目标窗口，请手动切换到原会话窗口。";
    }

    private static SessionLocateResult Matched(
        DesktopWindowSnapshot window,
        double confidence,
        SessionLocateMatchStage stage,
        string toolLabel)
    {
        var proc = NormalizeProcessName(window.ProcessName);
        return new SessionLocateResult(
            Outcome: SessionLocateOutcome.Matched,
            WindowHandle: window.Handle,
            Confidence: Math.Round(Math.Clamp(confidence, 0.0, 1.0), 3),
            MatchStage: stage,
            FallbackReason: SessionLocateFallbackReason.None,
            CandidateCount: 1,
            SafeHint: $"已唯一定位 {toolLabel} 窗口。",
            MatchedProcessName: proc.Length > 0 ? proc : null,
            MatchedProcessId: window.ProcessId > 0 ? window.ProcessId : null);
    }

    private static SessionLocateResult ManualFallback(
        SessionLocateFallbackReason reason,
        int candidateCount,
        string safeHint)
    {
        return new SessionLocateResult(
            Outcome: SessionLocateOutcome.ManualFallback,
            WindowHandle: 0,
            Confidence: 0.0,
            MatchStage: SessionLocateMatchStage.None,
            FallbackReason: reason,
            CandidateCount: candidateCount,
            SafeHint: safeHint,
            MatchedProcessName: null,
            MatchedProcessId: null);
    }
}
