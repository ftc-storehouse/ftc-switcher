using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher.Agents;

/// <summary>
/// Shared privacy, path-stripping, and secret-redaction helpers for Project AETHER P4
/// agent adapters, hook normalizers, and session locator hints (00 §5.2, §6).
/// </summary>
internal static class AgentPrivacySanitizer
{
    public const int DefaultMaxSummaryLength = 120;
    public const int DefaultMaxAliasLength = 64;
    public const string DefaultWorkspaceAlias = "default";
    public const string RedactedSecretToken = "[REDACTED_SECRET]";
    public const string RedactedPathToken = "[REDACTED_PATH]";
    public const string RedactedCommandToken = "[命令已省略]";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);

    private static readonly Regex[] ExtraSecretPatterns =
    [
        new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*", RegexOptions.None, RegexTimeout),
        new(@"sk-(?:proj-|svcacct-)?[A-Za-z0-9\-_]{16,}", RegexOptions.None, RegexTimeout),
        new(@"gh[pousr]_[A-Za-z0-9_]{16,}", RegexOptions.None, RegexTimeout),
        new(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.None, RegexTimeout),
        new(@"AIza[0-9A-Za-z\-_]{20,}", RegexOptions.None, RegexTimeout),
        new(@"xox[baprs]-[A-Za-z0-9\-]{10,}", RegexOptions.None, RegexTimeout),
        new(@"ASIA[0-9A-Z]{16}", RegexOptions.None, RegexTimeout),
        new(@"(?i)https?://[^/\s:@]+:[^/\s@]+@", RegexOptions.None, RegexTimeout),
        new(@"(?i)\bBearer\s+[A-Za-z0-9\-_\.=~+/]{8,}", RegexOptions.None, RegexTimeout),
        new(@"(?i)\bBasic\s+[A-Za-z0-9+/=]{8,}", RegexOptions.None, RegexTimeout),
        new(@"(?i)\b(authorization|proxy-authorization|x-api-key|cookie|set-cookie)\s*:\s*[^\s,;]+(?:\s+[^\s,;]+)?", RegexOptions.None, RegexTimeout),
        new(@"(?i)\b(token|auth[_-]?token|apikey|secret|pwd|private[_-]?key|session[_-]?token|webhook[_-]?secret|signing[_-]?key)\s*[:=]\s*[""']?([^\s""'`,;]{4,})[""']?", RegexOptions.None, RegexTimeout),
        new(@"(?i)(--?(?:token|api-?key|password|passwd|secret|auth|bearer|private-?key|cookie|header))(?:\s+|=)[""']?([^\s""']{4,})[""']?", RegexOptions.None, RegexTimeout),
        new(@"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}(?![A-Za-z0-9._%+-])", RegexOptions.None, RegexTimeout)
    ];

    private static readonly Regex[] PathPatterns =
    [
        new(@"\\\\\?\\[A-Za-z]:\\[^\s""'`,;)\]]+", RegexOptions.None, RegexTimeout),
        new(@"\\\\[A-Za-z0-9._-]+\\[^\s""'`,;)\]]+", RegexOptions.None, RegexTimeout),
        new(@"(?<![A-Za-z0-9_])[A-Za-z]:[\\/][^\s""'`,;)\]]*", RegexOptions.None, RegexTimeout),
        new(@"(?i)file://[^\s""'`,;)\]]+", RegexOptions.None, RegexTimeout),
        new(@"(?i)%(?:USERPROFILE|APPDATA|LOCALAPPDATA|HOMEPATH|TEMP|TMP|PROGRAMFILES|PROGRAMDATA)%[^\s""'`,;)\]]*", RegexOptions.None, RegexTimeout),
        new(@"(?<![A-Za-z0-9_])~/(?:[^\s""'`,;)\]]*)", RegexOptions.None, RegexTimeout),
        new(@"(?<![A-Za-z0-9_:/])/(?:Users|home|root|etc|var|tmp|opt|mnt|private|srv|usr|proc|sys|Library|Applications)(?:/[^\s""'`,;)\]]*)+", RegexOptions.None, RegexTimeout),
        new(@"(?i)(?<![A-Za-z0-9_])(?:Users|home)[\\/][A-Za-z0-9._-]+(?:[\\/][^\s""'`,;)\]]*)?", RegexOptions.None, RegexTimeout)
    ];

    private static readonly Regex ShellChainPattern =
        new(@"(?:\s*(?:&&|\|\||;|\|)\s*|\$\(|`)", RegexOptions.None, RegexTimeout);

    private static readonly Regex CommandInvocationPattern =
        new(@"(?i)^(?:(?:run|running|execute|executing|exec|运行|执行)\s*[:：]?\s*)?(cmd(?:\.exe)?|powershell(?:\.exe)?|pwsh(?:\.exe)?|bash|sh|zsh|wsl(?:\.exe)?|sudo|curl|wget|rm|del|rmdir|chmod|chown|ssh|scp|git|npm|npx|pnpm|yarn|pip|python(?:\d?(?:\.\d+)?)?|node|dotnet|docker|kubectl|cat|type|ls|dir|find|grep|rg|sed|awk|echo)\s+(?:[-/]|""|'|https?://|\S)", RegexOptions.None, RegexTimeout);

    private static readonly Regex MultiWhitespacePattern =
        new(@"\s+", RegexOptions.None, RegexTimeout);

    /// <summary>
    /// Extracts a public-safe leaf directory name for workspace display.
    /// Never exposes full local paths, UNC paths, or OS user account names.
    /// </summary>
    public static string ResolveWorkspaceAlias(string? explicitAlias, string? pathCandidate)
    {
        var candidate = ExtractSafeLeaf(explicitAlias);
        if (candidate is not null)
            return candidate;

        candidate = ExtractSafeLeaf(pathCandidate);
        if (candidate is not null)
            return candidate;

        return DefaultWorkspaceAlias;
    }

    private static string? ExtractSafeLeaf(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = StripControlChars(raw).Trim();
        if (s.Length == 0)
            return null;

        if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.IsFile)
                    s = uri.LocalPath;
                else
                    s = s[7..];
            }
            catch
            {
                s = s[7..];
            }
        }

        while (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal))
            s = s[4..];

        s = s.Trim('"', '\'', ' ').TrimEnd('\\', '/');
        if (s.Length == 0 || s == "~" || s == "." || s == "..")
            return null;

        // Drive root (e.g. "C:")
        if (s.Length == 2 && char.IsLetter(s[0]) && s[1] == ':')
            return null;

        var parts = s.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;

        var leaf = parts[^1].Trim();
        if (leaf.Length == 0 || leaf == "." || leaf == ".." || leaf == "~")
            return null;

        if (leaf.Length == 2 && char.IsLetter(leaf[0]) && leaf[1] == ':')
            return null;

        // Never return a username when the path points directly at a home directory (e.g. C:\Users\alice, /home/bob).
        if (parts.Length >= 2)
        {
            var parent = parts[^2];
            if (parent.Equals("Users", StringComparison.OrdinalIgnoreCase)
                || parent.Equals("home", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        // Also guard against bare environment variable placeholders or current user name.
        if (leaf.StartsWith('%') && leaf.EndsWith('%'))
            return null;

        var currentUser = SafeGetCurrentUserName();
        if (currentUser.Length >= 2 && leaf.Equals(currentUser, StringComparison.OrdinalIgnoreCase))
            return null;

        // If the leaf itself contains a colon (e.g. unsplit drive/scheme) or secret, drop it.
        if (leaf.Contains(':'))
            return null;

        var (redacted, count) = RedactSecretsOnly(leaf);
        if (count > 0 || redacted.Contains(RedactedSecretToken, StringComparison.Ordinal))
            return null;

        leaf = MultiWhitespacePattern.Replace(redacted, " ").Trim();
        if (leaf.Length == 0)
            return null;

        return leaf.Length > DefaultMaxAliasLength ? leaf[..DefaultMaxAliasLength].TrimEnd() : leaf;
    }

    /// <summary>
    /// Normalizes a tool or agent identifier into a canonical lowercase token.
    /// </summary>
    public static string NormalizeToolId(string? raw, string fallback = "unknown")
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var trimmed = StripControlChars(raw).Trim().Trim('"', '\'');
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        var compact = NormalizeAlphaNum(trimmed);
        if (compact.Length == 0)
            return fallback;

        if (compact is "codex" or "codexcli" or "openaicodex" or "codexdesktop" or "codexapp" or "codexagent")
            return "codex";

        if (compact is "claude" or "claudecode" or "claudecli" or "anthropicclaude" or "claudedesktop" or "claudeagent")
            return "claude";

        if (compact is "antigravity" or "agy" or "agycli" or "agyagent" or "geminiantigravity" or "googleantigravity" or "antigravityide" or "antigravityagent")
            return "antigravity";

        if (compact is "acp" or "acpclient" or "acpagent")
            return "acp";

        var sb = new StringBuilder(Math.Min(trimmed.Length, 32));
        foreach (char c in trimmed.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            {
                sb.Append(c);
                if (sb.Length >= 32) break;
            }
        }
        return sb.Length > 0 ? sb.ToString() : fallback;
    }

    /// <summary>
    /// Sanitizes a tool/function name so full command lines, file paths, or tokens cannot leak into it.
    /// </summary>
    public static string? SanitizeToolName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = FirstNonEmptyLine(raw).Trim().Trim('"', '\'');
        if (s.Length == 0)
            return null;

        // If a command line was stuffed into toolName, take only the leading executable/verb token.
        int spaceIdx = s.IndexOfAny([' ', '\t']);
        if (spaceIdx > 0)
            s = s[..spaceIdx];

        int slashIdx = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
        if (slashIdx >= 0 && slashIdx + 1 < s.Length)
            s = s[(slashIdx + 1)..];

        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
            s = s[..^4];

        var (redacted, count) = RedactSecretsOnly(s);
        if (count > 0)
            return null;

        var sb = new StringBuilder(Math.Min(redacted.Length, 64));
        foreach (char c in redacted)
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':')
            {
                sb.Append(c);
                if (sb.Length >= 64) break;
            }
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>
    /// Sanitizes free-form text for display summaries: keeps only the first line, redacts secrets,
    /// tokens, emails, URL credentials, local paths, and chained/raw shell commands, then truncates.
    /// </summary>
    public static string? SanitizeSummary(string? raw, int maxLength = DefaultMaxSummaryLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        int limit = Math.Clamp(maxLength, 16, 240);
        var line = FirstNonEmptyLine(raw);
        if (line.Length == 0)
            return null;

        // Redact secrets BEFORE stripping paths or truncating so partial token prefixes never survive.
        var (text, _) = RedactSecretsOnly(line);

        // Strip local paths and home directories.
        foreach (var rx in PathPatterns)
        {
            text = SafeReplace(rx, text, RedactedPathToken);
        }

        // Collapse whitespace.
        text = MultiWhitespacePattern.Replace(text, " ").Trim();
        if (text.Length == 0)
            return null;

        // Strip chained shell pipelines/command lists (&&, ||, ;, |, $(, backticks).
        try
        {
            var chainMatch = ShellChainPattern.Match(text);
            if (chainMatch.Success)
            {
                var prefix = text[..chainMatch.Index].Trim();
                text = prefix.Length > 0 ? $"{prefix} {RedactedCommandToken}" : RedactedCommandToken;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            text = RedactedCommandToken;
        }

        // Avoid exposing raw shell command invocations with arguments.
        try
        {
            var cmdMatch = CommandInvocationPattern.Match(text);
            if (cmdMatch.Success)
            {
                var verb = cmdMatch.Groups[1].Value;
                var safeVerb = SanitizeToolName(verb) ?? "command";
                text = $"{safeVerb} {RedactedCommandToken}";
            }
        }
        catch (RegexMatchTimeoutException)
        {
            text = RedactedCommandToken;
        }

        text = MultiWhitespacePattern.Replace(text, " ").Trim();
        if (text.Length == 0)
            return null;

        if (text.Length <= limit)
            return text;

        return text[..(limit - 3)].TrimEnd() + "...";
    }

    public static (string RedactedText, int RedactedCount) RedactSecretsOnly(string input)
    {
        if (string.IsNullOrEmpty(input))
            return (string.Empty, 0);

        var (cur, total) = ContextBeamService.RedactAllSecrets(input);
        foreach (var rx in ExtraSecretPatterns)
        {
            try
            {
                cur = rx.Replace(cur, m =>
                {
                    total++;
                    if (m.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase) && m.Value.EndsWith('@'))
                        return "https://[REDACTED_SECRET]@";
                    if (m.Groups.Count >= 3 && m.Groups[1].Success && m.Groups[2].Success)
                        return $"{m.Groups[1].Value}={RedactedSecretToken}";
                    return RedactedSecretToken;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                total++;
                return (RedactedSecretToken, total);
            }
        }
        return (cur, total);
    }

    public static string? SanitizeIdentifier(string? raw, int maxLength = 128)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = StripControlChars(raw).Trim();
        if (s.Length == 0)
            return null;

        var (redacted, count) = RedactSecretsOnly(s);
        if (count > 0)
            return null;

        return redacted.Length > maxLength ? redacted[..maxLength] : redacted;
    }

    public static string NormalizeAlphaNum(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static DateTime ComputeDefaultExpiry(DateTime observedUtc, CompanionTaskStatus status) => status switch
    {
        CompanionTaskStatus.AwaitingApproval => observedUtc.AddMinutes(30),
        CompanionTaskStatus.Failed => observedUtc.AddMinutes(15),
        CompanionTaskStatus.Running => observedUtc.AddMinutes(10),
        CompanionTaskStatus.Unknown => observedUtc.AddMinutes(10),
        CompanionTaskStatus.Succeeded => observedUtc.AddMinutes(5),
        _ => observedUtc.AddMinutes(2)
    };

    private static string FirstNonEmptyLine(string raw)
    {
        var lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var cleaned = StripControlChars(line).Trim();
            if (cleaned.Length > 0)
                return cleaned;
        }
        return string.Empty;
    }

    private static string StripControlChars(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c == '\t')
                sb.Append(' ');
            else if (!char.IsControl(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string SafeReplace(Regex rx, string input, string replacement)
    {
        try
        {
            return rx.Replace(input, replacement);
        }
        catch (RegexMatchTimeoutException)
        {
            return replacement;
        }
    }

    private static string SafeGetCurrentUserName()
    {
        try { return Environment.UserName ?? string.Empty; }
        catch { return string.Empty; }
    }
}

internal enum AcpConnectionState
{
    Disconnected = 0,
    Connected = 1,
    TimedOut = 2,
    Faulted = 3
}

internal enum AcpIngestOutcome
{
    Parsed = 0,
    Ingested = 1,
    Duplicate = 2,
    StaleSequence = 3,
    MalformedJson = 4,
    InvalidProtocol = 5,
    LineTooLong = 6,
    Ignored = 7
}

internal sealed record AcpAdapterOptions(
    string DefaultTool = "acp",
    string? DefaultWorkspaceAlias = null,
    string DefaultSessionId = "default",
    int MaxLineBytes = AcpProtocolAdapter.DefaultMaxLineBytes,
    int MaxRememberedDedupKeys = 1024,
    int MaxTrackedTurns = 512,
    int MaxTrackedPromptRequests = 256);

internal readonly record struct AcpIngestResult(
    AcpIngestOutcome Outcome,
    CompanionTaskEvent? Event = null,
    string? Method = null,
    string? RequestId = null,
    bool IsPermissionRequest = false,
    bool RequiresManualApproval = false,
    string? Message = null);

internal sealed record AcpStreamReadSummary(
    int LinesRead,
    int EventsParsed,
    int EventsIngested,
    int DuplicatesSkipped,
    int InvalidLines,
    int DisconnectEventsEmitted,
    bool TimedOut,
    bool EndedWithEof,
    bool Faulted,
    AcpConnectionState FinalState,
    IReadOnlyList<CompanionTaskEvent> Events);

internal sealed record AcpProcessLaunchOptions(
    string ExecutablePath,
    IReadOnlyList<string>? Arguments = null,
    string? WorkingDirectory = null,
    string Tool = "acp",
    string? WorkspaceAlias = null,
    bool UseNamedPipe = false,
    string PipeArgumentFlag = "--pipe",
    bool RedirectStandardOutput = true,
    TimeSpan? ReadTimeout = null,
    int ConnectTimeoutMs = 5000);

internal sealed record AcpProcessStartResult(
    bool Started,
    int? ProcessId,
    bool IsDeElevated,
    bool IsJobAssigned,
    bool UsesNamedPipe,
    string? PipeName,
    string Message);

/// <summary>
/// Lightweight, strictly read-only ACP (Agent Client Protocol) JSON-RPC 2.0 client/parser (T-01).
/// <list type="bullet">
/// <item>Parses <c>session/request_permission</c>, <c>session/update</c>, <c>tool_call</c>,
/// <c>tool_call_update</c>, <c>session/cancel</c>, and <c>session/prompt</c> completion/failure/cancellation.</item>
/// <item>Supports bounded NDJSON streaming for offline stdio/pipe replay and external read-only proxies.</item>
/// <item>Launches external processes exclusively via <see cref="StartupElevationService.TryStartDeElevated"/>
/// and binds them to <see cref="HiddenChildProcessJob"/> (never elevates or inherits Admin tokens).</item>
/// <item>Strictly read-only: unconditionally blocks sending <c>allow</c>/<c>approve</c> or any outbound approval response.</item>
/// <item>Maps disconnect, timeout, cancellation, and unknown states to <see cref="CompanionTaskStatus.Unknown"/>
/// (<c>状态待确认</c>); never falsely reports <see cref="CompanionTaskStatus.Succeeded"/>.</item>
/// </list>
/// </summary>
internal sealed class AcpProtocolAdapter : IDisposable
{
    public const string ProtocolName = "acp/jsonrpc-2.0";
    public const string JsonRpcVersion = "2.0";
    public const string UnconfirmedStatusText = "状态待确认";
    public const int DefaultMaxLineBytes = 256 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly CompanionEventAggregator? _aggregator;
    private readonly AcpAdapterOptions _options;
    private readonly Func<DateTime> _utcNow;
    private readonly int _maxLineBytes;
    private readonly int _maxDedupKeys;
    private readonly int _maxTrackedTurns;
    private readonly int _maxTrackedPrompts;
    private readonly object _gate = new();

    private readonly Dictionary<TurnKey, long> _lastSeqByTurn = new();
    private readonly Queue<TurnKey> _turnOrder = new();
    private readonly HashSet<string> _seenDedupKeys = new(StringComparer.Ordinal);
    private readonly Queue<string> _dedupOrder = new();
    private readonly Dictionary<string, TrackedPrompt> _pendingPrompts = new(StringComparer.Ordinal);
    private readonly Queue<string> _promptOrder = new();
    private readonly Dictionary<string, SessionState> _sessions = new(StringComparer.OrdinalIgnoreCase);

    private AcpConnectionState _connectionState = AcpConnectionState.Disconnected;
    private Process? _childProcess;
    private HiddenChildProcessJob? _childJob;
    private NamedPipeServerStream? _inboundPipe;
    private CancellationTokenSource? _processCts;
    private bool _disposed;

    private long _permissionRequestsObserved;
    private long _blockedApprovalAttempts;
    private long _eventsParsed;
    private long _eventsIngested;
    private long _duplicatesSkipped;

    private readonly record struct TurnKey(string Tool, string SessionId, string TurnId);

    private sealed record TrackedPrompt(string Tool, string SessionId, string TurnId, string WorkspaceAlias);

    private sealed class SessionState
    {
        public string Tool { get; set; } = "acp";
        public string SessionId { get; set; } = "default";
        public string LastTurnId { get; set; } = "turn-1";
        public string WorkspaceAlias { get; set; } = AgentPrivacySanitizer.DefaultWorkspaceAlias;
        public CompanionTaskStatus LastStatus { get; set; } = CompanionTaskStatus.Unknown;
        public string? LastTraceId { get; set; }
    }

    public AcpProtocolAdapter(
        CompanionEventAggregator? aggregator = null,
        AcpAdapterOptions? options = null,
        Func<DateTime>? utcNow = null)
    {
        _aggregator = aggregator;
        _options = options ?? new AcpAdapterOptions();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _maxLineBytes = Math.Clamp(_options.MaxLineBytes, 1024, 4 * 1024 * 1024);
        _maxDedupKeys = Math.Clamp(_options.MaxRememberedDedupKeys, 64, 16_384);
        _maxTrackedTurns = Math.Clamp(_options.MaxTrackedTurns, 32, 8192);
        _maxTrackedPrompts = Math.Clamp(_options.MaxTrackedPromptRequests, 16, 4096);
    }

    public bool IsReadOnly => true;
    public long OutboundResponseCount => 0;
    public long PermissionRequestsObservedCount => Interlocked.Read(ref _permissionRequestsObserved);
    public long BlockedApprovalAttemptCount => Interlocked.Read(ref _blockedApprovalAttempts);
    public long EventsParsedCount => Interlocked.Read(ref _eventsParsed);
    public long EventsIngestedCount => Interlocked.Read(ref _eventsIngested);
    public long DuplicatesSkippedCount => Interlocked.Read(ref _duplicatesSkipped);

    public AcpConnectionState ConnectionState
    {
        get
        {
            lock (_gate) return _connectionState;
        }
    }

    public bool IsDisconnected => ConnectionState != AcpConnectionState.Connected;

    public string ConnectionStatusLabel =>
        ConnectionState == AcpConnectionState.Connected ? "已连接（只读）" : UnconfirmedStatusText;

    public bool IsDeElevated { get; private set; }
    public bool IsJobAssigned { get; private set; }
    public int? ChildProcessId { get; private set; }

    public event Action<CompanionTaskEvent>? EventObserved;

    /// <summary>
    /// Strictly read-only guard: always rejects sending any <c>allow</c>/<c>approve</c>
    /// or other permission decision on behalf of the user.
    /// </summary>
    public bool TrySendPermissionResponse(string? requestId, string? decision, out string reason)
    {
        _ = requestId;
        _ = decision;
        Interlocked.Increment(ref _blockedApprovalAttempts);
        reason = "ACP 适配器处于严格只读模式，禁止代用户发送任何审批（allow/approve）响应，请回到原会话确认。";
        return false;
    }

    /// <summary>
    /// Strictly read-only guard: always rejects writing outbound JSON-RPC responses.
    /// </summary>
    public bool TrySendJsonRpcResponse(string? requestId, string? resultJson, out string reason)
    {
        _ = requestId;
        _ = resultJson;
        Interlocked.Increment(ref _blockedApprovalAttempts);
        reason = "ACP 适配器处于严格只读模式，禁止发送任何 JSON-RPC 写入响应。";
        return false;
    }

    /// <summary>
    /// Marks the adapter as connected (used when attaching an external transport or replay stream).
    /// </summary>
    public void MarkConnected()
    {
        lock (_gate)
        {
            if (!_disposed)
                _connectionState = AcpConnectionState.Connected;
        }
    }

    /// <summary>
    /// Registers an in-flight <c>session/prompt</c> JSON-RPC request ID so its subsequent
    /// JSON-RPC response can be correlated back to the right session and turn.
    /// </summary>
    public void TrackPromptRequest(
        string requestId,
        string sessionId,
        string? turnId = null,
        string? workspaceAlias = null,
        string? tool = null)
    {
        var safeId = AgentPrivacySanitizer.SanitizeIdentifier(requestId);
        if (string.IsNullOrWhiteSpace(safeId))
            return;

        var safeTool = AgentPrivacySanitizer.NormalizeToolId(tool ?? _options.DefaultTool, "acp");
        var safeSession = AgentPrivacySanitizer.SanitizeIdentifier(sessionId) ?? _options.DefaultSessionId;
        var safeTurn = AgentPrivacySanitizer.SanitizeIdentifier(turnId) ?? $"prompt-{safeId}";
        var safeWs = AgentPrivacySanitizer.ResolveWorkspaceAlias(workspaceAlias ?? _options.DefaultWorkspaceAlias, null);

        lock (_gate)
        {
            TrackPromptLocked(safeId, new TrackedPrompt(safeTool, safeSession, safeTurn, safeWs));
        }
    }

    /// <summary>
    /// Parses a single JSON-RPC 2.0 ACP line, deduplicating notifications, assigning monotonic
    /// sequence numbers, redacting secrets/paths/command lines, and forwarding to the aggregator if bound.
    /// </summary>
    public AcpIngestResult ProcessLine(string? line, DateTime? observedUtcOverride = null)
    {
        if (string.IsNullOrWhiteSpace(line))
            return new AcpIngestResult(AcpIngestOutcome.Ignored, Message: "空行已忽略。");

        if (Utf8NoBom.GetByteCount(line) > _maxLineBytes)
            return new AcpIngestResult(AcpIngestOutcome.LineTooLong, Message: "单行 ACP 载荷超过最大字节上限。");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return new AcpIngestResult(AcpIngestOutcome.MalformedJson, Message: "ACP JSON 解析失败。");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new AcpIngestResult(AcpIngestOutcome.InvalidProtocol, Message: "ACP 消息根节点必须为 JSON 对象。");

            var rpcVersion = TryGetString(root, "jsonrpc");
            if (!string.Equals(rpcVersion, JsonRpcVersion, StringComparison.Ordinal))
                return new AcpIngestResult(AcpIngestOutcome.InvalidProtocol, Message: "缺少或非法的 jsonrpc=\"2.0\" 版本声明。");

            var now = observedUtcOverride ?? _utcNow();
            var rawHash = ComputeCanonicalHash(root);
            string? id = TryGetIdString(root);
            string? method = TryGetString(root, "method")?.Trim();
            bool hasResult = root.TryGetProperty("result", out var resultEl);
            bool hasError = root.TryGetProperty("error", out var errorEl);

            if (!string.IsNullOrEmpty(method))
            {
                return ProcessMethodMessage(root, method, id, rawHash, now);
            }

            if (hasResult || hasError)
            {
                return ProcessResponseMessage(root, id, hasResult, resultEl, hasError, errorEl, rawHash, now);
            }

            return new AcpIngestResult(AcpIngestOutcome.InvalidProtocol, Message: "JSON-RPC 2.0 对象既无 method 也无 result/error。");
        }
    }

    /// <summary>
    /// Reads newline-delimited JSON (NDJSON) ACP frames from <paramref name="stream"/>.
    /// Converts timeouts, I/O faults, and (when <paramref name="reportDisconnectOnEof"/> is true)
    /// unexpected EOF on non-terminal sessions into <see cref="CompanionTaskStatus.Unknown"/> (<c>状态待确认</c>).
    /// </summary>
    public async Task<AcpStreamReadSummary> ReadNdjsonStreamAsync(
        Stream stream,
        CancellationToken ct = default,
        TimeSpan? readTimeout = null,
        bool reportDisconnectOnEof = true)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        return await ReadNdjsonLinesAsync(reader, ct, readTimeout, reportDisconnectOnEof).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads NDJSON ACP frames from a <see cref="TextReader"/> with optional per-line read timeout.
    /// </summary>
    public async Task<AcpStreamReadSummary> ReadNdjsonLinesAsync(
        TextReader reader,
        CancellationToken ct = default,
        TimeSpan? readTimeout = null,
        bool reportDisconnectOnEof = true)
    {
        ArgumentNullException.ThrowIfNull(reader);
        MarkConnected();

        int linesRead = 0;
        int parsed = 0;
        int ingested = 0;
        int duplicates = 0;
        int invalid = 0;
        int disconnectEmitted = 0;
        bool timedOut = false;
        bool endedWithEof = false;
        bool faulted = false;
        var events = new List<CompanionTaskEvent>();

        while (!ct.IsCancellationRequested)
        {
            string? line;
            CancellationTokenSource? timeoutCts = null;
            CancellationTokenSource? linkedCts = null;
            try
            {
                if (readTimeout.HasValue && readTimeout.Value > TimeSpan.Zero && readTimeout.Value != Timeout.InfiniteTimeSpan)
                {
                    timeoutCts = new CancellationTokenSource(readTimeout.Value);
                    linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                    var readTask = ReadLineBoundedAsync(reader, _maxLineBytes, linkedCts.Token);
                    line = await readTask.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                }
                else
                {
                    line = await ReadLineBoundedAsync(reader, _maxLineBytes, ct).ConfigureAwait(false);
                }
            }
            catch (LineLengthExceededException)
            {
                linesRead++;
                invalid++;
                continue;
            }
            catch (OperationCanceledException) when (timeoutCts is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
            {
                timedOut = true;
                var emitted = EmitDisconnectForSessions(AcpConnectionState.TimedOut, sessionId: null, workspaceAlias: null, reasonLabel: "读取超时", nonTerminalOnly: false);
                disconnectEmitted += emitted.Count;
                events.AddRange(emitted);
                break;
            }
            catch (OperationCanceledException)
            {
                lock (_gate) _connectionState = AcpConnectionState.Disconnected;
                break;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                faulted = true;
                var emitted = EmitDisconnectForSessions(AcpConnectionState.Faulted, sessionId: null, workspaceAlias: null, reasonLabel: "连接异常中断", nonTerminalOnly: false);
                disconnectEmitted += emitted.Count;
                events.AddRange(emitted);
                break;
            }
            finally
            {
                linkedCts?.Dispose();
                timeoutCts?.Dispose();
            }

            if (line is null)
            {
                endedWithEof = true;
                if (reportDisconnectOnEof)
                {
                    var emitted = EmitDisconnectForSessions(AcpConnectionState.Disconnected, sessionId: null, workspaceAlias: null, reasonLabel: "连接中断", nonTerminalOnly: true);
                    disconnectEmitted += emitted.Count;
                    events.AddRange(emitted);
                }
                else
                {
                    lock (_gate) _connectionState = AcpConnectionState.Disconnected;
                }
                break;
            }

            linesRead++;
            var res = ProcessLine(line);
            switch (res.Outcome)
            {
                case AcpIngestOutcome.Ingested:
                    parsed++;
                    ingested++;
                    if (res.Event.HasValue) events.Add(res.Event.Value);
                    break;
                case AcpIngestOutcome.Parsed:
                    parsed++;
                    if (res.Event.HasValue) events.Add(res.Event.Value);
                    break;
                case AcpIngestOutcome.Duplicate:
                case AcpIngestOutcome.StaleSequence:
                    duplicates++;
                    break;
                case AcpIngestOutcome.MalformedJson:
                case AcpIngestOutcome.InvalidProtocol:
                case AcpIngestOutcome.LineTooLong:
                    invalid++;
                    break;
            }
        }

        return new AcpStreamReadSummary(
            LinesRead: linesRead,
            EventsParsed: parsed,
            EventsIngested: ingested,
            DuplicatesSkipped: duplicates,
            InvalidLines: invalid,
            DisconnectEventsEmitted: disconnectEmitted,
            TimedOut: timedOut,
            EndedWithEof: endedWithEof,
            Faulted: faulted,
            FinalState: ConnectionState,
            Events: events);
    }

    /// <summary>
    /// Marks the connection as disconnected and emits an <see cref="CompanionTaskStatus.Unknown"/>
    /// (<c>状态待确认</c>) event for the specified session (or the primary tracked session).
    /// Never emits <see cref="CompanionTaskStatus.Succeeded"/>.
    /// </summary>
    public CompanionTaskEvent ReportDisconnect(string? sessionId = null, string? reason = null, string? workspaceAlias = null)
    {
        var label = string.IsNullOrWhiteSpace(reason)
            ? "连接中断"
            : (AgentPrivacySanitizer.SanitizeSummary(reason, 48) ?? "连接中断");
        var emitted = EmitDisconnectForSessions(AcpConnectionState.Disconnected, sessionId, workspaceAlias, label, nonTerminalOnly: false);
        return emitted[0];
    }

    /// <summary>
    /// Marks the connection as timed out and emits an <see cref="CompanionTaskStatus.Unknown"/>
    /// (<c>状态待确认</c>) event. Never emits <see cref="CompanionTaskStatus.Succeeded"/>.
    /// </summary>
    public CompanionTaskEvent ReportTimeout(string? sessionId = null, string? workspaceAlias = null)
    {
        var emitted = EmitDisconnectForSessions(AcpConnectionState.TimedOut, sessionId, workspaceAlias, "响应超时", nonTerminalOnly: false);
        return emitted[0];
    }

    /// <summary>
    /// Builds a hardened, non-shell, hidden, stdin-closed <see cref="ProcessStartInfo"/>
    /// for an external read-only ACP proxy process.
    /// </summary>
    public static ProcessStartInfo BuildReadOnlyProcessStartInfo(AcpProcessLaunchOptions options, string? pipeName = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ExecutablePath))
            throw new ArgumentException("ACP 代理可执行文件路径不能为空。", nameof(options));

        var exe = options.ExecutablePath.Trim();
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = false,
            RedirectStandardOutput = !options.UseNamedPipe && options.RedirectStandardOutput,
            RedirectStandardError = false,
            WorkingDirectory = string.IsNullOrWhiteSpace(options.WorkingDirectory)
                ? (Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory)
                : options.WorkingDirectory.Trim()
        };

        if (psi.RedirectStandardOutput)
            psi.StandardOutputEncoding = Utf8NoBom;

        if (options.Arguments is not null)
        {
            foreach (var arg in options.Arguments)
            {
                if (arg is not null)
                    psi.ArgumentList.Add(arg);
            }
        }

        if (options.UseNamedPipe && !string.IsNullOrWhiteSpace(pipeName))
        {
            var flag = string.IsNullOrWhiteSpace(options.PipeArgumentFlag) ? "--pipe" : options.PipeArgumentFlag.Trim();
            psi.ArgumentList.Add(flag);
            psi.ArgumentList.Add(pipeName);
        }

        return psi;
    }

    /// <summary>
    /// Launches an external read-only ACP proxy strictly via <see cref="StartupElevationService.TryStartDeElevated"/>
    /// and binds it to a <see cref="HiddenChildProcessJob"/> (KillOnJobClose).
    /// </summary>
    public AcpProcessStartResult TryStartReadOnlyProcess(AcpProcessLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_gate)
        {
            if (_disposed)
            {
                return new AcpProcessStartResult(false, null, false, false, options.UseNamedPipe, null, "ACP 适配器已释放，无法启动外部代理。");
            }
        }

        if (string.IsNullOrWhiteSpace(options.ExecutablePath) || !File.Exists(options.ExecutablePath.Trim()))
        {
            return new AcpProcessStartResult(false, null, false, false, options.UseNamedPipe, null, "未找到指定的只读 ACP 代理可执行文件。");
        }

        if (!options.UseNamedPipe && options.RedirectStandardOutput && StartupElevationService.IsCurrentProcessElevated())
        {
            return new AcpProcessStartResult(
                false,
                null,
                false,
                false,
                false,
                null,
                "当前主进程处于管理员权限，降权启动无法直接桥接 stdout 重定向；请改用只读命名管道模式（UseNamedPipe=true）。");
        }

        StopProcess();

        string? pipeName = null;
        NamedPipeServerStream? pipe = null;
        if (options.UseNamedPipe)
        {
            pipeName = $"FtcSwitcher.AcpReadOnly.{Environment.ProcessId}.{Guid.NewGuid():N}";
            try
            {
                // Strictly inbound-only pipe: OS prevents sending any approval bytes back to the child.
                pipe = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    inBufferSize: 16 * 1024,
                    outBufferSize: 0);
            }
            catch (Exception ex)
            {
                return new AcpProcessStartResult(false, null, false, false, true, null, $"创建只读 ACP 命名管道失败：{ex.GetType().Name}");
            }
        }

        var psi = BuildReadOnlyProcessStartInfo(options, pipeName);
        if (!StartupElevationService.TryStartDeElevated(psi, out var child, out var launchReason) || child is null)
        {
            try { pipe?.Dispose(); } catch { }
            IsDeElevated = false;
            IsJobAssigned = false;
            ChildProcessId = null;
            return new AcpProcessStartResult(false, null, false, false, options.UseNamedPipe, null, $"降权启动只读 ACP 代理失败：{launchReason}");
        }

        var job = new HiddenChildProcessJob();
        bool assigned = job.TryAssign(child);

        int pid;
        try { pid = child.Id; }
        catch { pid = 0; }

        lock (_gate)
        {
            if (_disposed)
            {
                try { pipe?.Dispose(); } catch { }
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
                try { child.Dispose(); } catch { }
                try { job.Dispose(); } catch { }
                return new AcpProcessStartResult(false, null, false, false, options.UseNamedPipe, null, "ACP 适配器已释放。");
            }

            _childProcess = child;
            _childJob = job;
            _inboundPipe = pipe;
            _processCts = new CancellationTokenSource();
            _connectionState = AcpConnectionState.Connected;
            IsDeElevated = true;
            IsJobAssigned = assigned;
            ChildProcessId = pid > 0 ? pid : null;
        }

        return new AcpProcessStartResult(true, ChildProcessId, true, assigned, options.UseNamedPipe, pipeName, "已以普通降权权限启动只读 ACP 代理进程。");
    }

    public Stream? TryGetReadOnlyChildStream()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_inboundPipe is not null) return _inboundPipe;
            if (_childProcess is null) return null;
            try
            {
                return _childProcess.StartInfo.RedirectStandardOutput
                    ? _childProcess.StandardOutput.BaseStream
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public void StopProcess()
    {
        Process? child;
        HiddenChildProcessJob? job;
        NamedPipeServerStream? pipe;
        CancellationTokenSource? cts;

        lock (_gate)
        {
            child = _childProcess;
            job = _childJob;
            pipe = _inboundPipe;
            cts = _processCts;
            _childProcess = null;
            _childJob = null;
            _inboundPipe = null;
            _processCts = null;
            _connectionState = AcpConnectionState.Disconnected;
            IsDeElevated = false;
            IsJobAssigned = false;
            ChildProcessId = null;
        }

        try { cts?.Cancel(); } catch { }
        try { pipe?.Dispose(); } catch { }
        if (child is not null)
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            try { child.Dispose(); } catch { }
        }
        try { job?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        StopProcess();
    }

    private AcpIngestResult ProcessMethodMessage(
        JsonElement root,
        string method,
        string? requestId,
        string rawHash,
        DateTime now)
    {
        JsonElement payload = root.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object
            ? paramsEl
            : default;

        JsonElement updateEl = payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("update", out var upd)
            && upd.ValueKind == JsonValueKind.Object
            ? upd
            : default;

        JsonElement toolCallEl = payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("toolCall", out var tc)
            && tc.ValueKind == JsonValueKind.Object
            ? tc
            : (updateEl.ValueKind == JsonValueKind.Object
               && updateEl.TryGetProperty("toolCall", out var utc)
               && utc.ValueKind == JsonValueKind.Object
                ? utc
                : default);

        string normMethod = method.ToLowerInvariant();
        string? sessionUpdate = TryGetFirstString(updateEl, "sessionUpdate", "session_update", "type", "kind")
            ?? TryGetFirstString(payload, "sessionUpdate", "session_update");
        string normUpdate = AgentPrivacySanitizer.NormalizeAlphaNum(sessionUpdate);

        string tool = AgentPrivacySanitizer.NormalizeToolId(
            TryGetFirstString(payload, "tool", "agent", "source", "client")
            ?? TryGetFirstString(root, "tool", "agent", "source")
            ?? _options.DefaultTool,
            "acp");

        string sessionId = AgentPrivacySanitizer.SanitizeIdentifier(
            TryGetFirstString(payload, "sessionId", "session_id", "conversationId", "conversation_id")
            ?? TryGetFirstString(updateEl, "sessionId", "session_id")
            ?? TryGetFirstString(root, "sessionId", "session_id"))
            ?? ResolveDefaultSessionId();

        string? traceId = AgentPrivacySanitizer.SanitizeIdentifier(
            TryGetFirstString(payload, "traceId", "trace_id")
            ?? TryGetMetaString(payload, "traceId", "trace_id")
            ?? TryGetFirstString(root, "traceId", "trace_id"), 64);

        string? spanId = AgentPrivacySanitizer.SanitizeIdentifier(
            TryGetFirstString(payload, "spanId", "span_id")
            ?? TryGetMetaString(payload, "spanId", "span_id")
            ?? TryGetFirstString(root, "spanId", "span_id"), 32);

        if (traceId is null || spanId is null)
        {
            var tp = TryGetFirstString(payload, "traceparent") ?? TryGetMetaString(payload, "traceparent");
            var (tpTrace, tpSpan) = ParseTraceParent(tp);
            traceId ??= tpTrace;
            spanId ??= tpSpan;
        }

        string? toolCallId = AgentPrivacySanitizer.SanitizeIdentifier(
            TryGetFirstString(toolCallEl, "toolCallId", "tool_call_id", "id")
            ?? TryGetFirstString(updateEl, "toolCallId", "tool_call_id")
            ?? TryGetFirstString(payload, "toolCallId", "tool_call_id"), 64);

        string? explicitWorkspace = TryGetFirstString(payload, "workspaceAlias", "workspace_alias", "workspace", "project")
            ?? TryGetMetaString(payload, "workspaceAlias", "workspace_alias");
        string? pathCandidate = TryGetFirstString(payload, "cwd", "workspacePath", "workspace_path")
            ?? TryGetMetaString(payload, "cwd", "workspacePath");
        string workspaceAlias = AgentPrivacySanitizer.ResolveWorkspaceAlias(explicitWorkspace, pathCandidate);

        string? turnId = AgentPrivacySanitizer.SanitizeIdentifier(
            TryGetFirstString(payload, "turnId", "turn_id", "promptId", "prompt_id")
            ?? TryGetMetaString(payload, "turnId", "turn_id")
            ?? TryGetFirstString(updateEl, "turnId", "turn_id"));

        if (turnId is null)
        {
            if (normMethod is "session/prompt" && !string.IsNullOrWhiteSpace(requestId))
                turnId = $"prompt-{requestId}";
            else
                turnId = ResolveLastTurnIdOrDefault(sessionId, !string.IsNullOrWhiteSpace(requestId) ? $"req-{requestId}" : "turn-1");
        }

        if (workspaceAlias == AgentPrivacySanitizer.DefaultWorkspaceAlias)
            workspaceAlias = ResolveLastWorkspaceOrDefault(sessionId, AgentPrivacySanitizer.ResolveWorkspaceAlias(_options.DefaultWorkspaceAlias, null));

        // Extract safe tool name only (never rawInput, command, argv, args, output, content, or logs).
        string? rawToolName =
            TryGetFirstString(toolCallEl, "toolName", "tool_name", "name")
            ?? TryGetFirstString(updateEl, "toolName", "tool_name", "name")
            ?? TryGetFirstString(payload, "toolName", "tool_name", "name")
            ?? TryGetFirstString(toolCallEl, "kind")
            ?? TryGetFirstString(updateEl, "kind");
        string? safeToolName = AgentPrivacySanitizer.SanitizeToolName(rawToolName);

        string? rawTitle =
            TryGetFirstString(toolCallEl, "title")
            ?? TryGetFirstString(updateEl, "title")
            ?? TryGetFirstString(payload, "title", "summary");
        string? explicitStatus =
            TryGetFirstString(toolCallEl, "status")
            ?? TryGetFirstString(updateEl, "status", "state")
            ?? TryGetFirstString(payload, "status", "state");
        string? stopReason =
            TryGetFirstString(payload, "stopReason", "stop_reason", "reason")
            ?? TryGetFirstString(updateEl, "stopReason", "stop_reason", "reason");
        bool hasError =
            TryGetBool(payload, "isError") == true
            || TryGetBool(payload, "is_error") == true
            || TryGetBool(updateEl, "isError") == true
            || TryGetBool(toolCallEl, "isError") == true
            || (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("error", out var pe) && pe.ValueKind != JsonValueKind.Null)
            || (updateEl.ValueKind == JsonValueKind.Object && updateEl.TryGetProperty("error", out var ue) && ue.ValueKind != JsonValueKind.Null)
            || (toolCallEl.ValueKind == JsonValueKind.Object && toolCallEl.TryGetProperty("error", out var te) && te.ValueKind != JsonValueKind.Null);

        CompanionTaskStatus status;
        CompanionEventConfidence confidence = CompanionEventConfidence.Explicit;
        bool isPermissionRequest = false;
        string summary;

        if (normMethod is "session/request_permission" or "request_permission"
            || (normMethod is "session/update" && normUpdate is "requestpermission" or "permissionrequest" or "awaitingapproval"))
        {
            isPermissionRequest = true;
            status = CompanionTaskStatus.AwaitingApproval;
            summary = BuildStructuredSummary("等待确认", safeToolName, rawTitle);
        }
        else if (normMethod is "tool_call" or "session/tool_call" or "tool_call_update" or "session/tool_call_update"
            || (normMethod is "session/update" && normUpdate is "toolcall" or "toolcallupdate"))
        {
            // Per 00 §5.2: a single tool call completing MUST NOT mark the task as Succeeded.
            status = MapToolCallStatus(explicitStatus, stopReason, hasError);
            summary = status switch
            {
                CompanionTaskStatus.AwaitingApproval => BuildStructuredSummary("等待确认", safeToolName, rawTitle),
                CompanionTaskStatus.Failed => BuildStructuredSummary("工具失败", safeToolName, rawTitle),
                CompanionTaskStatus.Unknown => $"{UnconfirmedStatusText}：{(safeToolName is not null ? $"{safeToolName} 已中止或未知" : "工具状态未知")}",
                _ => BuildStructuredSummary(
                    AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus) is "completed" or "done" or "succeeded" ? "工具完成（继续）" : "执行工具",
                    safeToolName,
                    rawTitle)
            };
        }
        else if (normMethod is "session/cancel")
        {
            status = CompanionTaskStatus.Unknown;
            summary = $"{UnconfirmedStatusText}：会话已取消";
        }
        else if (normMethod is "session/prompt" or "session/prompt/complete" or "session/prompt/completed")
        {
            if (!string.IsNullOrWhiteSpace(requestId) && string.IsNullOrWhiteSpace(explicitStatus) && string.IsNullOrWhiteSpace(stopReason) && !hasError)
            {
                lock (_gate)
                {
                    TrackPromptLocked(requestId, new TrackedPrompt(tool, sessionId, turnId, workspaceAlias));
                }
                status = CompanionTaskStatus.Running;
                summary = "会话执行中";
            }
            else
            {
                (status, summary) = MapPromptTerminalOrProgressStatus(explicitStatus, stopReason, hasError, isExplicitCompleteMethod: normMethod.Contains("complete", StringComparison.Ordinal));
            }
        }
        else if (normMethod is "session/update")
        {
            (status, confidence, summary) = MapSessionUpdate(normUpdate, explicitStatus, stopReason, hasError, safeToolName, rawTitle);
        }
        else
        {
            // Unknown ACP method -> Unknown (never Succeeded).
            status = hasError ? CompanionTaskStatus.Failed : CompanionTaskStatus.Unknown;
            confidence = CompanionEventConfidence.Heuristic;
            summary = status == CompanionTaskStatus.Failed
                ? "ACP 通知报告错误"
                : $"{UnconfirmedStatusText}：未知 ACP 事件";
        }

        var confidenceRaw = TryGetFirstString(payload, "confidence") ?? TryGetFirstString(root, "confidence");
        if (string.Equals(confidenceRaw, "heuristic", StringComparison.OrdinalIgnoreCase))
            confidence = CompanionEventConfidence.Heuristic;

        long? explicitSeq = TryGetInt64(payload, "seq", "sequence")
            ?? TryGetInt64(updateEl, "seq", "sequence")
            ?? TryGetInt64(root, "seq", "sequence");

        string dedupKey = BuildDedupKey(normMethod, requestId, sessionId, turnId, normUpdate, toolCallId, payload, rawHash);

        var obs = TryParseTimestamp(TryGetFirstString(payload, "observedUtc", "timestamp") ?? TryGetFirstString(updateEl, "timestamp"))
            ?? now;
        var expiresAt = ResolveExpiry(payload, obs, status);

        if (isPermissionRequest)
            Interlocked.Increment(ref _permissionRequestsObserved);

        return FinalizeAndIngest(
            tool: tool,
            workspaceAlias: workspaceAlias,
            sessionId: sessionId,
            turnId: turnId,
            explicitSeq: explicitSeq,
            dedupKey: dedupKey,
            status: status,
            confidence: confidence,
            observedUtc: obs,
            expiresAtUtc: expiresAt,
            summary: AgentPrivacySanitizer.SanitizeSummary(summary),
            toolName: safeToolName,
            traceId: traceId,
            spanId: spanId,
            method: method,
            requestId: requestId,
            isPermissionRequest: isPermissionRequest);
    }

    private AcpIngestResult ProcessResponseMessage(
        JsonElement root,
        string? requestId,
        bool hasResult,
        JsonElement resultEl,
        bool hasError,
        JsonElement errorEl,
        string rawHash,
        DateTime now)
    {
        TrackedPrompt? tracked = null;
        if (!string.IsNullOrWhiteSpace(requestId))
        {
            lock (_gate)
            {
                if (_pendingPrompts.Remove(requestId, out var found))
                    tracked = found;
            }
        }

        string? resultSession = resultEl.ValueKind == JsonValueKind.Object
            ? TryGetFirstString(resultEl, "sessionId", "session_id")
            : null;
        string? errorSession = errorEl.ValueKind == JsonValueKind.Object
            && errorEl.TryGetProperty("data", out var errData)
            && errData.ValueKind == JsonValueKind.Object
            ? TryGetFirstString(errData, "sessionId", "session_id")
            : null;

        string tool = tracked?.Tool
            ?? AgentPrivacySanitizer.NormalizeToolId(TryGetFirstString(root, "tool", "agent") ?? _options.DefaultTool, "acp");
        string sessionId = tracked?.SessionId
            ?? AgentPrivacySanitizer.SanitizeIdentifier(resultSession ?? errorSession ?? TryGetFirstString(root, "sessionId", "session_id"))
            ?? ResolveDefaultSessionId();
        string turnId = tracked?.TurnId
            ?? AgentPrivacySanitizer.SanitizeIdentifier(resultEl.ValueKind == JsonValueKind.Object ? TryGetFirstString(resultEl, "turnId", "turn_id") : null)
            ?? ResolveLastTurnIdOrDefault(sessionId, !string.IsNullOrWhiteSpace(requestId) ? $"prompt-{requestId}" : "turn-1");
        string workspaceAlias = tracked?.WorkspaceAlias
            ?? AgentPrivacySanitizer.ResolveWorkspaceAlias(
                resultEl.ValueKind == JsonValueKind.Object ? TryGetFirstString(resultEl, "workspaceAlias", "workspace_alias") : null,
                resultEl.ValueKind == JsonValueKind.Object ? TryGetFirstString(resultEl, "cwd", "workspacePath") : null);
        if (workspaceAlias == AgentPrivacySanitizer.DefaultWorkspaceAlias)
            workspaceAlias = ResolveLastWorkspaceOrDefault(sessionId, AgentPrivacySanitizer.ResolveWorkspaceAlias(_options.DefaultWorkspaceAlias, null));

        string? traceId = AgentPrivacySanitizer.SanitizeIdentifier(
            (resultEl.ValueKind == JsonValueKind.Object ? TryGetMetaString(resultEl, "traceId", "trace_id") ?? TryGetFirstString(resultEl, "traceId", "trace_id") : null)
            ?? TryGetFirstString(root, "traceId", "trace_id"), 64);
        string? spanId = AgentPrivacySanitizer.SanitizeIdentifier(
            (resultEl.ValueKind == JsonValueKind.Object ? TryGetMetaString(resultEl, "spanId", "span_id") ?? TryGetFirstString(resultEl, "spanId", "span_id") : null)
            ?? TryGetFirstString(root, "spanId", "span_id"), 32);

        CompanionTaskStatus status;
        string summary;

        if (hasError && errorEl.ValueKind != JsonValueKind.Null)
        {
            long? code = errorEl.ValueKind == JsonValueKind.Object ? TryGetInt64(errorEl, "code") : null;
            string? errMsg = errorEl.ValueKind == JsonValueKind.Object ? TryGetFirstString(errorEl, "message") : null;
            string normErr = AgentPrivacySanitizer.NormalizeAlphaNum(errMsg);
            if (code == -32800 || normErr.Contains("cancel", StringComparison.Ordinal))
            {
                status = CompanionTaskStatus.Unknown;
                summary = $"{UnconfirmedStatusText}：请求已取消";
            }
            else
            {
                status = CompanionTaskStatus.Failed;
                var safeCode = code.HasValue ? $"（错误码 {code.Value}）" : string.Empty;
                summary = $"任务失败{safeCode}";
            }
        }
        else if (hasResult && resultEl.ValueKind == JsonValueKind.Object)
        {
            string? stopReason = TryGetFirstString(resultEl, "stopReason", "stop_reason", "reason");
            string? explicitStatus = TryGetFirstString(resultEl, "status", "state");
            bool isErr = TryGetBool(resultEl, "isError") == true || TryGetBool(resultEl, "is_error") == true;
            (status, summary) = MapPromptTerminalOrProgressStatus(explicitStatus, stopReason, isErr, isExplicitCompleteMethod: false);
        }
        else
        {
            status = CompanionTaskStatus.Unknown;
            summary = $"{UnconfirmedStatusText}：空响应";
        }

        string dedupKey = !string.IsNullOrWhiteSpace(requestId)
            ? $"resp:{requestId}"
            : $"resp:{rawHash}";

        long? explicitSeq = TryGetInt64(root, "seq", "sequence")
            ?? (resultEl.ValueKind == JsonValueKind.Object ? TryGetInt64(resultEl, "seq", "sequence") : null);

        var expiresAt = AgentPrivacySanitizer.ComputeDefaultExpiry(now, status);

        return FinalizeAndIngest(
            tool: tool,
            workspaceAlias: workspaceAlias,
            sessionId: sessionId,
            turnId: turnId,
            explicitSeq: explicitSeq,
            dedupKey: dedupKey,
            status: status,
            confidence: CompanionEventConfidence.Explicit,
            observedUtc: now,
            expiresAtUtc: expiresAt,
            summary: AgentPrivacySanitizer.SanitizeSummary(summary),
            toolName: null,
            traceId: traceId,
            spanId: spanId,
            method: tracked is not null ? "session/prompt" : "response",
            requestId: requestId,
            isPermissionRequest: false);
    }

    private AcpIngestResult FinalizeAndIngest(
        string tool,
        string workspaceAlias,
        string sessionId,
        string turnId,
        long? explicitSeq,
        string dedupKey,
        CompanionTaskStatus status,
        CompanionEventConfidence confidence,
        DateTime observedUtc,
        DateTime expiresAtUtc,
        string? summary,
        string? toolName,
        string? traceId,
        string? spanId,
        string method,
        string? requestId,
        bool isPermissionRequest)
    {
        var tKey = new TurnKey(tool.ToLowerInvariant(), sessionId.ToLowerInvariant(), turnId.ToLowerInvariant());
        long assignedSeq;

        lock (_gate)
        {
            if (explicitSeq.HasValue && explicitSeq.Value > 0)
            {
                if (_lastSeqByTurn.TryGetValue(tKey, out long prev) && explicitSeq.Value <= prev)
                {
                    Interlocked.Increment(ref _duplicatesSkipped);
                    return new AcpIngestResult(AcpIngestOutcome.StaleSequence, Method: method, RequestId: requestId, Message: "序号过期或重复，已跳过。");
                }
                assignedSeq = explicitSeq.Value;
                RecordTurnSeqLocked(tKey, assignedSeq);
                RememberDedupKeyLocked(dedupKey);
            }
            else
            {
                if (!_seenDedupKeys.Add(dedupKey))
                {
                    Interlocked.Increment(ref _duplicatesSkipped);
                    return new AcpIngestResult(AcpIngestOutcome.Duplicate, Method: method, RequestId: requestId, Message: "重复通知，已去重跳过。");
                }
                TrimDedupQueueLocked(dedupKey);

                long prev = _lastSeqByTurn.TryGetValue(tKey, out long existing) ? existing : 0;
                assignedSeq = prev + 1;
                RecordTurnSeqLocked(tKey, assignedSeq);
            }

            if (!_sessions.TryGetValue(sessionId, out var st))
            {
                st = new SessionState { SessionId = sessionId };
                _sessions[sessionId] = st;
            }
            st.Tool = tool;
            st.LastTurnId = turnId;
            if (workspaceAlias != AgentPrivacySanitizer.DefaultWorkspaceAlias)
                st.WorkspaceAlias = workspaceAlias;
            st.LastStatus = status;
            if (traceId is not null)
                st.LastTraceId = traceId;
        }

        var ev = new CompanionTaskEvent(
            Tool: tool,
            WorkspaceAlias: workspaceAlias,
            SessionId: sessionId,
            TurnId: turnId,
            Seq: assignedSeq,
            Status: status,
            Confidence: confidence,
            ObservedUtc: observedUtc,
            ExpiresAtUtc: expiresAtUtc,
            Summary: summary,
            SourceProtocol: ProtocolName,
            ToolName: toolName,
            TraceId: traceId,
            SpanId: spanId);

        Interlocked.Increment(ref _eventsParsed);
        bool ingested = false;
        if (_aggregator is not null)
        {
            ingested = _aggregator.Ingest(in ev);
            if (ingested)
                Interlocked.Increment(ref _eventsIngested);
        }

        try { EventObserved?.Invoke(ev); } catch { }

        return new AcpIngestResult(
            Outcome: ingested ? AcpIngestOutcome.Ingested : AcpIngestOutcome.Parsed,
            Event: ev,
            Method: method,
            RequestId: requestId,
            IsPermissionRequest: isPermissionRequest,
            RequiresManualApproval: isPermissionRequest,
            Message: null);
    }

    private List<CompanionTaskEvent> EmitDisconnectForSessions(
        AcpConnectionState newState,
        string? sessionId,
        string? workspaceAlias,
        string reasonLabel,
        bool nonTerminalOnly)
    {
        var now = _utcNow();
        var targets = new List<(string Tool, string SessionId, string TurnId, string WorkspaceAlias, string? TraceId, long Seq)>();

        lock (_gate)
        {
            _connectionState = newState;

            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                var safeSid = AgentPrivacySanitizer.SanitizeIdentifier(sessionId) ?? _options.DefaultSessionId;
                _sessions.TryGetValue(safeSid, out var st);
                var tool = st?.Tool ?? AgentPrivacySanitizer.NormalizeToolId(_options.DefaultTool, "acp");
                var turnId = st?.LastTurnId ?? "turn-1";
                var ws = !string.IsNullOrWhiteSpace(workspaceAlias)
                    ? AgentPrivacySanitizer.ResolveWorkspaceAlias(workspaceAlias, null)
                    : (st?.WorkspaceAlias ?? AgentPrivacySanitizer.ResolveWorkspaceAlias(_options.DefaultWorkspaceAlias, null));
                var tKey = new TurnKey(tool.ToLowerInvariant(), safeSid.ToLowerInvariant(), turnId.ToLowerInvariant());
                long nextSeq = (_lastSeqByTurn.TryGetValue(tKey, out long prev) ? prev : 0) + 1;
                RecordTurnSeqLocked(tKey, nextSeq);
                if (st is not null) st.LastStatus = CompanionTaskStatus.Unknown;
                targets.Add((tool, safeSid, turnId, ws, st?.LastTraceId, nextSeq));
            }
            else
            {
                foreach (var st in _sessions.Values)
                {
                    if (nonTerminalOnly && st.LastStatus is CompanionTaskStatus.Succeeded or CompanionTaskStatus.Failed or CompanionTaskStatus.Idle or CompanionTaskStatus.Unknown)
                        continue;

                    var tKey = new TurnKey(st.Tool.ToLowerInvariant(), st.SessionId.ToLowerInvariant(), st.LastTurnId.ToLowerInvariant());
                    long nextSeq = (_lastSeqByTurn.TryGetValue(tKey, out long prev) ? prev : 0) + 1;
                    RecordTurnSeqLocked(tKey, nextSeq);
                    st.LastStatus = CompanionTaskStatus.Unknown;
                    targets.Add((st.Tool, st.SessionId, st.LastTurnId, st.WorkspaceAlias, st.LastTraceId, nextSeq));
                }

                if (targets.Count == 0 && !nonTerminalOnly)
                {
                    var tool = AgentPrivacySanitizer.NormalizeToolId(_options.DefaultTool, "acp");
                    var safeSid = _options.DefaultSessionId;
                    var ws = AgentPrivacySanitizer.ResolveWorkspaceAlias(workspaceAlias ?? _options.DefaultWorkspaceAlias, null);
                    var tKey = new TurnKey(tool.ToLowerInvariant(), safeSid.ToLowerInvariant(), "turn-1");
                    long nextSeq = (_lastSeqByTurn.TryGetValue(tKey, out long prev) ? prev : 0) + 1;
                    RecordTurnSeqLocked(tKey, nextSeq);
                    targets.Add((tool, safeSid, "turn-1", ws, null, nextSeq));
                }
            }
        }

        var results = new List<CompanionTaskEvent>(targets.Count);
        var summary = AgentPrivacySanitizer.SanitizeSummary($"{UnconfirmedStatusText}：ACP {reasonLabel}");
        foreach (var t in targets)
        {
            var ev = new CompanionTaskEvent(
                Tool: t.Tool,
                WorkspaceAlias: t.WorkspaceAlias,
                SessionId: t.SessionId,
                TurnId: t.TurnId,
                Seq: t.Seq,
                Status: CompanionTaskStatus.Unknown,
                Confidence: CompanionEventConfidence.Explicit,
                ObservedUtc: now,
                ExpiresAtUtc: AgentPrivacySanitizer.ComputeDefaultExpiry(now, CompanionTaskStatus.Unknown),
                Summary: summary,
                SourceProtocol: ProtocolName,
                ToolName: null,
                TraceId: t.TraceId,
                SpanId: null);

            Interlocked.Increment(ref _eventsParsed);
            if (_aggregator is not null && _aggregator.Ingest(in ev))
                Interlocked.Increment(ref _eventsIngested);
            try { EventObserved?.Invoke(ev); } catch { }
            results.Add(ev);
        }

        return results;
    }

    private static CompanionTaskStatus MapToolCallStatus(string? explicitStatus, string? reason, bool hasError)
    {
        if (hasError)
            return CompanionTaskStatus.Failed;

        var norm = AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus);
        var normReason = AgentPrivacySanitizer.NormalizeAlphaNum(reason);

        if (norm is "failed" or "error" or "failure" || normReason is "failed" or "error")
            return CompanionTaskStatus.Failed;

        if (norm is "awaitingapproval" or "permissionrequired" or "permissionrequest" or "needsapproval")
            return CompanionTaskStatus.AwaitingApproval;

        if (norm is "cancelled" or "canceled" or "aborted" or "interrupted" or "timeout" or "disconnected"
            || normReason is "cancelled" or "canceled" or "aborted" or "interrupted" or "timeout" or "disconnected")
        {
            return CompanionTaskStatus.Unknown;
        }

        // Pending, in_progress, running, or completed single tool call all remain Running (00 §5.2).
        if (norm.Length == 0 || norm is "pending" or "inprogress" or "running" or "started" or "completed" or "complete" or "done" or "ok" or "succeeded" or "success")
            return CompanionTaskStatus.Running;

        return CompanionTaskStatus.Unknown;
    }

    private static (CompanionTaskStatus Status, string Summary) MapPromptTerminalOrProgressStatus(
        string? explicitStatus,
        string? stopReason,
        bool hasError,
        bool isExplicitCompleteMethod)
    {
        if (hasError)
            return (CompanionTaskStatus.Failed, "会话执行失败");

        var normStop = AgentPrivacySanitizer.NormalizeAlphaNum(stopReason);
        var normStatus = AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus);

        if (normStatus is "failed" or "error" or "failure" || normStop is "failed" or "error")
            return (CompanionTaskStatus.Failed, "会话执行失败");

        if (normStatus is "awaitingapproval" or "permissionrequest" or "needsapproval")
            return (CompanionTaskStatus.AwaitingApproval, "等待确认");

        if (normStop is "cancelled" or "canceled" or "aborted" or "interrupted"
            || normStatus is "cancelled" or "canceled" or "aborted" or "interrupted")
        {
            return (CompanionTaskStatus.Unknown, $"{UnconfirmedStatusText}：会话已取消");
        }

        if (normStop is "timeout" or "disconnected" or "maxtokens" or "maxturnrequests" or "refusal" or "unknown"
            || normStatus is "timeout" or "disconnected" or "unknown")
        {
            return (CompanionTaskStatus.Unknown, $"{UnconfirmedStatusText}：会话未正常完成");
        }

        if (normStatus is "running" or "inprogress" or "started" or "active")
            return (CompanionTaskStatus.Running, "会话执行中");

        if (normStatus is "idle")
            return (CompanionTaskStatus.Idle, "会话空闲");

        if (normStop is "endturn" or "completed" or "complete" or "done" or "succeeded" or "success" or "stop"
            || normStatus is "completed" or "complete" or "done" or "succeeded" or "success"
            || (isExplicitCompleteMethod && normStop.Length == 0 && normStatus.Length == 0))
        {
            return (CompanionTaskStatus.Succeeded, "会话已完成");
        }

        return (CompanionTaskStatus.Unknown, $"{UnconfirmedStatusText}：未确认终止原因");
    }

    private static (CompanionTaskStatus Status, CompanionEventConfidence Confidence, string Summary) MapSessionUpdate(
        string normUpdate,
        string? explicitStatus,
        string? stopReason,
        bool hasError,
        string? safeToolName,
        string? rawTitle)
    {
        if (hasError)
            return (CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, BuildStructuredSummary("执行失败", safeToolName, null));

        if (normUpdate is "agentmessagechunk" or "agentthoughtchunk" or "thoughtmessagechunk" or "usermessagechunk" or "plan" or "progress")
            return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, "会话进行中");

        if (normUpdate is "currentmodeupdate" or "availablecommandsupdate" or "configoptionupdate" or "sessioninfoupdate" or "usageupdate")
            return (CompanionTaskStatus.Running, CompanionEventConfidence.Heuristic, "会话状态更新");

        if (normUpdate is "turncompleted" or "promptcompleted" or "taskcompleted")
        {
            var (st, sum) = MapPromptTerminalOrProgressStatus(explicitStatus ?? "completed", stopReason, hasError: false, isExplicitCompleteMethod: true);
            return (st, CompanionEventConfidence.Explicit, sum);
        }

        if (normUpdate is "turnfailed" or "promptfailed" or "taskfailed" or "error")
            return (CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, "会话执行失败");

        if (normUpdate is "turncancelled" or "turncanceled" or "cancelled" or "canceled" or "disconnected" or "timeout")
            return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, $"{UnconfirmedStatusText}：会话中断或取消");

        if (normUpdate is "idle" or "sessionend" or "sessionended")
            return (CompanionTaskStatus.Idle, CompanionEventConfidence.Explicit, "会话空闲");

        // Fallback to explicit status if provided; otherwise Unknown (never Succeeded).
        if (!string.IsNullOrWhiteSpace(explicitStatus))
        {
            var normSt = AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus);
            return normSt switch
            {
                "awaitingapproval" or "permissionrequest" or "needsapproval" => (CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, BuildStructuredSummary("等待确认", safeToolName, rawTitle)),
                "failed" or "error" => (CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, "会话执行失败"),
                "running" or "inprogress" or "active" => (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, "会话进行中"),
                "idle" => (CompanionTaskStatus.Idle, CompanionEventConfidence.Explicit, "会话空闲"),
                _ => (CompanionTaskStatus.Unknown, CompanionEventConfidence.Heuristic, $"{UnconfirmedStatusText}：未知会话状态")
            };
        }

        return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Heuristic, $"{UnconfirmedStatusText}：未知更新类型");
    }

    private static string BuildStructuredSummary(string prefix, string? safeToolName, string? rawTitle)
    {
        if (!string.IsNullOrWhiteSpace(safeToolName))
            return $"{prefix}：{safeToolName}";

        var sanitizedTitle = AgentPrivacySanitizer.SanitizeSummary(rawTitle, 64);
        if (!string.IsNullOrWhiteSpace(sanitizedTitle))
            return $"{prefix}：{sanitizedTitle}";

        return prefix;
    }

    private static string BuildDedupKey(
        string normMethod,
        string? requestId,
        string sessionId,
        string turnId,
        string normUpdate,
        string? toolCallId,
        JsonElement payload,
        string rawHash)
    {
        string? explicitEventId = TryGetFirstString(payload, "eventId", "event_id", "notificationId", "notification_id", "dedupKey", "dedup_key");
        if (!string.IsNullOrWhiteSpace(explicitEventId))
            return $"ev:{normMethod}:{explicitEventId}";

        if (!string.IsNullOrWhiteSpace(requestId))
            return $"req:{normMethod}:{requestId}";

        return $"msg:{normMethod}:{sessionId}:{turnId}:{normUpdate}:{toolCallId ?? string.Empty}:{rawHash}";
    }

    private void RecordTurnSeqLocked(TurnKey key, long seq)
    {
        if (!_lastSeqByTurn.ContainsKey(key))
            _turnOrder.Enqueue(key);
        _lastSeqByTurn[key] = seq;

        while (_lastSeqByTurn.Count > _maxTrackedTurns && _turnOrder.Count > 0)
        {
            var old = _turnOrder.Dequeue();
            if (old != key)
                _lastSeqByTurn.Remove(old);
        }
    }

    private void RememberDedupKeyLocked(string key)
    {
        if (_seenDedupKeys.Add(key))
            TrimDedupQueueLocked(key);
    }

    private void TrimDedupQueueLocked(string newestKey)
    {
        _dedupOrder.Enqueue(newestKey);
        while (_seenDedupKeys.Count > _maxDedupKeys && _dedupOrder.Count > 0)
        {
            var old = _dedupOrder.Dequeue();
            if (!string.Equals(old, newestKey, StringComparison.Ordinal))
                _seenDedupKeys.Remove(old);
        }
    }

    private void TrackPromptLocked(string requestId, TrackedPrompt prompt)
    {
        if (!_pendingPrompts.ContainsKey(requestId))
            _promptOrder.Enqueue(requestId);
        _pendingPrompts[requestId] = prompt;

        while (_pendingPrompts.Count > _maxTrackedPrompts && _promptOrder.Count > 0)
        {
            var old = _promptOrder.Dequeue();
            if (!string.Equals(old, requestId, StringComparison.Ordinal))
                _pendingPrompts.Remove(old);
        }
    }

    private string ResolveDefaultSessionId()
    {
        lock (_gate)
        {
            if (_sessions.Count == 1)
            {
                foreach (var k in _sessions.Keys) return k;
            }
        }
        return string.IsNullOrWhiteSpace(_options.DefaultSessionId) ? "default" : _options.DefaultSessionId;
    }

    private string ResolveLastTurnIdOrDefault(string sessionId, string fallback)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var st) && !string.IsNullOrWhiteSpace(st.LastTurnId))
                return st.LastTurnId;
        }
        return fallback;
    }

    private string ResolveLastWorkspaceOrDefault(string sessionId, string fallback)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var st) && st.WorkspaceAlias != AgentPrivacySanitizer.DefaultWorkspaceAlias)
                return st.WorkspaceAlias;
        }
        return fallback;
    }

    private static DateTime ResolveExpiry(JsonElement payload, DateTime obs, CompanionTaskStatus status)
    {
        var explicitExp = TryParseTimestamp(TryGetFirstString(payload, "expiresAtUtc", "expires_at"));
        if (explicitExp.HasValue && explicitExp.Value > obs)
            return explicitExp.Value;

        if (TryGetInt64(payload, "ttlSeconds", "ttl_seconds") is long ttl && ttl > 0)
            return obs.AddSeconds(Math.Clamp(ttl, 1, 3600));

        return AgentPrivacySanitizer.ComputeDefaultExpiry(obs, status);
    }

    private static async Task<string?> ReadLineBoundedAsync(TextReader reader, int maxBytes, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new char[1];
        bool sawAny = false;
        int approxBytes = 0;

        while (true)
        {
            int read = await reader.ReadAsync(buf.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read <= 0)
                return sawAny ? sb.ToString() : null;

            sawAny = true;
            char ch = buf[0];
            if (ch == '\n')
                return sb.ToString();
            if (ch == '\r')
                continue;

            approxBytes += ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3);
            if (approxBytes > maxBytes)
            {
                // Drain until newline or EOF so the next frame starts cleanly.
                while (true)
                {
                    int skip = await reader.ReadAsync(buf.AsMemory(0, 1), ct).ConfigureAwait(false);
                    if (skip <= 0 || buf[0] == '\n')
                        break;
                }
                throw new LineLengthExceededException();
            }

            sb.Append(ch);
        }
    }

    private sealed class LineLengthExceededException : Exception;

    private static string ComputeCanonicalHash(JsonElement root)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            WriteCanonicalElement(writer, root);
        }
        var hash = SHA256.HashData(ms.GetBuffer().AsSpan(0, (int)ms.Length));
        return Convert.ToHexString(hash.AsSpan(0, 12));
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var props = new List<JsonProperty>();
                foreach (var p in el.EnumerateObject())
                    props.Add(p);
                props.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                foreach (var p in props)
                {
                    writer.WritePropertyName(p.Name);
                    WriteCanonicalElement(writer, p.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in el.EnumerateArray())
                    WriteCanonicalElement(writer, item);
                writer.WriteEndArray();
                break;
            default:
                el.WriteTo(writer);
                break;
        }
    }

    internal static (string? TraceId, string? SpanId) ParseTraceParent(string? traceparent)
    {
        if (string.IsNullOrWhiteSpace(traceparent))
            return (null, null);

        var parts = traceparent.Trim().Split('-');
        if (parts.Length < 3)
            return (null, null);

        var trace = parts[1].Trim();
        var span = parts[2].Trim();
        if (trace.Length != 32 || !IsLowerOrHex(trace) || trace.All(c => c == '0'))
            trace = string.Empty;
        if (span.Length != 16 || !IsLowerOrHex(span) || span.All(c => c == '0'))
            span = string.Empty;

        return (trace.Length == 32 ? trace.ToLowerInvariant() : null,
                span.Length == 16 ? span.ToLowerInvariant() : null);
    }

    private static bool IsLowerOrHex(string s)
    {
        foreach (char c in s)
        {
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    private static string? TryGetIdString(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("id", out var el))
            return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(el.GetString()) ? null : el.GetString()!.Trim(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null
        };
    }

    private static string? TryGetMetaString(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        if (!obj.TryGetProperty("_meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
            return null;
        return TryGetFirstString(meta, names);
    }

    private static string? TryGetString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el))
            return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    private static string? TryGetFirstString(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            var val = TryGetString(obj, name);
            if (!string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return null;
    }

    private static bool? TryGetBool(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el))
            return null;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static long? TryGetInt64(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var el)) continue;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v))
                return v;
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                return parsed;
        }
        return null;
    }

    private static DateTime? TryParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
            return dt.ToUniversalTime();
        return null;
    }
}
