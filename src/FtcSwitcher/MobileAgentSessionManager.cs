using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal enum MobileAgentProvider { Codex = 0, Gemini = 1, Claude = 2, DeepSeekHarness = 3, FastApi = 4 }
internal enum MobileAgentPermissionMode { AutoEdit = 0, PlanReadOnly = 1, FullAutoYolo = 2 }
internal enum MobileAgentSessionStatus { Idle = 0, Running = 1, Completed = 2, Failed = 3, Stopped = 4 }

internal sealed record MobileAgentCliInfo(
    string Id,
    MobileAgentProvider Provider,
    string Label,
    string ShortLabel,
    bool Installed,
    string? ExecutablePath,
    string AccentColor);

internal sealed record FastApiEndpointConfig(string BaseUrl, string ApiKey, string DefaultModel, string SourceLabel);

internal sealed class MobileAgentLogEntry
{
    public long Seq { get; set; }
    public string Kind { get; set; } = "system"; // user | assistant | tool | thinking | stderr | system
    public string Text { get; set; } = string.Empty;
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

internal sealed class MobileAgentSessionRecord
{
    public string SessionId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public MobileAgentProvider Provider { get; set; }
    public string WorkspacePath { get; set; } = string.Empty;
    public string EffectiveWorkingDir { get; set; } = string.Empty;
    public bool IsWorktree { get; set; }
    public string? WorktreeBranch { get; set; }
    public string? SharedGitDir { get; set; }
    public MobileAgentPermissionMode PermissionMode { get; set; } = MobileAgentPermissionMode.AutoEdit;
    public bool TurboMode { get; set; } = true;
    public string Model { get; set; } = string.Empty;
    public string? ExternalSessionId { get; set; }
    public MobileAgentSessionStatus Status { get; set; } = MobileAgentSessionStatus.Idle;
    public int TurnCount { get; set; }
    public int? LastExitCode { get; set; }
    public string LastSummary { get; set; } = string.Empty;
    public long LastDurationMs { get; set; }
    public long LastFirstTokenMs { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<MobileAgentLogEntry> Logs { get; set; } = [];
}

internal sealed record MobileAgentGitDiffResult(
    bool IsGitRepo,
    string Branch,
    string WorkingDir,
    string StatusShort,
    string DiffStat,
    string UnifiedDiff,
    bool Truncated,
    string? Error);

internal sealed record MobileAgentStreamEvent(
    string EventType, // "agent_log" | "agent_session" | "agent_finished"
    string SessionId,
    MobileAgentLogEntry? LogEntry,
    bool CoalescedUpdate,
    object? SessionSnapshot);

/// <summary>
/// High-performance Orca-style Agent orchestrator supporting:
/// - Fast API (0ms process boot direct streaming over local LAN/OpenAI-compatible gateway + lightweight workspace tools)
/// - Codex CLI, Gemini CLI, Claude Code, and DeepSeek Harness (dsh) with Turbo mode (strips bloat plugins/skills &amp; enables partial streaming)
/// - Per-session git worktree isolation, multi-turn resume, real-time SSE streaming, and live git diff.
/// </summary>
internal sealed class MobileAgentSessionManager : IDisposable
{
    private const int MaxLogEntriesPerSession = 600;
    private const int MaxTextPerEntry = 16000;
    private static readonly Regex AnsiEscapeRx = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]");
    private static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Lazy<HttpClient> FastStreamHttp = new(() => new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(3),
        UseProxy = false, // Local LAN gateway (e.g. 192.168.1.4:4000) should never detour through system proxy
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromMinutes(5) });

    private static readonly Lazy<HttpClient> FastStreamHttpProxy = new(() => new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromMinutes(5) });

    private static readonly string[] DshTurboDisabledPlugins =
    [
        "skill-filesystem", "upstream-skills", "tool-skill", "skill",
        "session-title-llm", "otel", "session-telemetry-otel", "hmr",
        "tool-plugin-manager", "plugin-manager", "remote-access",
        "typert-gateway", "typert-loader", "typert",
        "agent-team", "tool-agent-team", "workflow-ptc", "tool-workflow",
        "goal", "goal-round-driver", "command-goal", "tool-goal", "command-feedback"
    ];

    private static readonly object CliCacheLock = new();
    private static IReadOnlyList<MobileAgentCliInfo>? _cachedClis;
    private static long _cliCacheTicks;

    private readonly string? _appDataOverride;
    private readonly string? _codexHomeOverride;
    private readonly object _sync = new();
    private readonly Dictionary<string, MobileAgentSessionRecord> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Process> _runningProcs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _runningCts = new(StringComparer.OrdinalIgnoreCase);
    private long _nextSeq;
    private bool _disposed;

    public MobileAgentSessionManager(string? appDataOverride = null, string? codexHomeOverride = null)
    {
        _appDataOverride = appDataOverride;
        _codexHomeOverride = codexHomeOverride;
        LoadPersistedSessions();
    }

    public event EventHandler<MobileAgentStreamEvent>? StreamEventEmitted;
    public event EventHandler<(MobileAgentSessionRecord Session, bool Succeeded, string Summary)>? TurnCompleted;

    // ==================== CLI & Fast API Discovery (60s cached) ====================

    public static IReadOnlyList<MobileAgentCliInfo> DetectInstalledAgents(bool forceRefresh = false, string? codexHomeOverride = null, string? appDataOverride = null)
    {
        var now = Environment.TickCount64;
        if (!forceRefresh && string.IsNullOrWhiteSpace(codexHomeOverride) && string.IsNullOrWhiteSpace(appDataOverride)
            && _cachedClis is not null && now - Volatile.Read(ref _cliCacheTicks) < 60_000)
            return _cachedClis;

        var list = new List<MobileAgentCliInfo>
        {
            BuildFastApiInfo(codexHomeOverride, appDataOverride),
            BuildCliInfo(MobileAgentProvider.Codex),
            BuildCliInfo(MobileAgentProvider.Gemini),
            BuildCliInfo(MobileAgentProvider.Claude),
            BuildCliInfo(MobileAgentProvider.DeepSeekHarness)
        };

        if (string.IsNullOrWhiteSpace(codexHomeOverride) && string.IsNullOrWhiteSpace(appDataOverride))
        {
            lock (CliCacheLock)
            {
                _cachedClis = list;
                Volatile.Write(ref _cliCacheTicks, now);
            }
        }
        return list;
    }

    public static MobileAgentCliInfo BuildFastApiInfo(string? codexHomeOverride = null, string? appDataOverride = null)
    {
        var ep = ResolveFastApiEndpoint(codexHomeOverride, appDataOverride);
        return new("fast", MobileAgentProvider.FastApi,
            ep is not null ? $"⚡ 极速直连 ({ep.DefaultModel})" : "⚡ 极速直连 (Fast API)",
            "极速直连", ep is not null, ep?.BaseUrl, "#06b6d4");
    }

    public static FastApiEndpointConfig? ResolveFastApiEndpoint(string? codexHomeOverride = null, string? appDataOverride = null)
    {
        try
        {
            var snap = CodexConfigService.ReadSnapshot(codexHomeOverride, appDataOverride);
            var activeModel = string.IsNullOrWhiteSpace(snap.ActiveModel) ? "sensitive-domestic" : snap.ActiveModel.Trim();
            foreach (var p in snap.CustomProviders)
            {
                if (string.IsNullOrWhiteSpace(p.BaseUrl) || string.IsNullOrWhiteSpace(p.EnvKey)) continue;
                var key = Environment.GetEnvironmentVariable(p.EnvKey);
                if (!string.IsNullOrWhiteSpace(key))
                    return new(p.BaseUrl.Trim().TrimEnd('/'), key.Trim(), activeModel, $"Codex 网关 ({p.Id})");
            }
            var gwKey = Environment.GetEnvironmentVariable("GATEWAY_API_KEY");
            var firstUrl = snap.CustomProviders.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.BaseUrl))?.BaseUrl;
            if (!string.IsNullOrWhiteSpace(gwKey) && !string.IsNullOrWhiteSpace(firstUrl))
                return new(firstUrl.Trim().TrimEnd('/'), gwKey.Trim(), activeModel, "本地中转网关");
        }
        catch { }

        var oaiUrl = Environment.GetEnvironmentVariable("OPENAI_BASE_URL");
        var oaiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(oaiUrl) && !string.IsNullOrWhiteSpace(oaiKey))
            return new(oaiUrl.Trim().TrimEnd('/'), oaiKey.Trim(), "gpt-4o-mini", "OPENAI_BASE_URL");

        var dsKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        if (!string.IsNullOrWhiteSpace(dsKey))
            return new("https://api.deepseek.com/v1", dsKey.Trim(), "deepseek-chat", "DeepSeek API");

        return null;
    }

    public static MobileAgentCliInfo BuildCliInfo(MobileAgentProvider provider)
    {
        if (provider == MobileAgentProvider.FastApi) return BuildFastApiInfo();
        var exe = ResolveAgentExecutable(provider);
        return provider switch
        {
            MobileAgentProvider.Codex => new("codex", provider, "Codex CLI", "Codex", exe is not null, exe, "#10b981"),
            MobileAgentProvider.Gemini => new("gemini", provider, "Gemini CLI", "Gemini", exe is not null, exe, "#3b82f6"),
            MobileAgentProvider.Claude => new("claude", provider, "Claude Code", "Claude", exe is not null, exe, "#f59e0b"),
            _ => new("dsh", provider, "DeepSeek Harness", "DSH", exe is not null, exe, "#8b5cf6")
        };
    }

    public static bool TryParseProvider(string? raw, out MobileAgentProvider provider)
    {
        provider = MobileAgentProvider.Codex;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "fast" or "fastapi" or "fast-api" or "direct" or "api": provider = MobileAgentProvider.FastApi; return true;
            case "codex" or "openai": provider = MobileAgentProvider.Codex; return true;
            case "gemini" or "gemini-cli": provider = MobileAgentProvider.Gemini; return true;
            case "claude" or "claude-code" or "claudecode": provider = MobileAgentProvider.Claude; return true;
            case "dsh" or "deepseek" or "deepseek-harness" or "deepseekharness": provider = MobileAgentProvider.DeepSeekHarness; return true;
            default: return false;
        }
    }

    public static string ProviderId(MobileAgentProvider p) => p switch
    {
        MobileAgentProvider.FastApi => "fast",
        MobileAgentProvider.Codex => "codex",
        MobileAgentProvider.Gemini => "gemini",
        MobileAgentProvider.Claude => "claude",
        _ => "dsh"
    };

    public static string ProviderDisplayName(MobileAgentProvider p) => p switch
    {
        MobileAgentProvider.FastApi => "⚡ 极速直连",
        MobileAgentProvider.Codex => "Codex CLI",
        MobileAgentProvider.Gemini => "Gemini CLI",
        MobileAgentProvider.Claude => "Claude Code",
        _ => "DeepSeek Harness"
    };

    public static MobileAgentPermissionMode ParsePermissionMode(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "plan" or "readonly" or "read-only" or "planreadonly" => MobileAgentPermissionMode.PlanReadOnly,
        "yolo" or "full" or "danger" or "fullautoyolo" => MobileAgentPermissionMode.FullAutoYolo,
        _ => MobileAgentPermissionMode.AutoEdit
    };

    public static string? ResolveAgentExecutable(MobileAgentProvider provider)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return provider switch
        {
            MobileAgentProvider.Codex => FirstExisting(
                FindInPath("codex.exe"), FindInPath("codex.cmd"),
                Path.Combine(appData, "npm", "codex.cmd"),
                Path.Combine(profile, ".local", "bin", "codex.exe")),
            MobileAgentProvider.Gemini => FirstExisting(
                GeminiRelayService.ResolveGeminiCliExecutable(),
                FindInPath("gemini.cmd"), FindInPath("gemini.exe"),
                Path.Combine(appData, "npm", "gemini.cmd")),
            MobileAgentProvider.Claude => FirstExisting(
                FindInPath("claude.exe"), FindInPath("claude.cmd"),
                Path.Combine(appData, "npm", "claude.cmd"),
                Path.Combine(profile, ".local", "bin", "claude.exe")),
            MobileAgentProvider.DeepSeekHarness => FirstExisting(
                FindInPath("dsh.cmd"), FindInPath("dsh.exe"),
                Path.Combine(localApp, "Programs", "DeepSeek Harness", "resources", "runtime", "cli", "bin", "dsh.cmd"),
                Path.Combine(profile, ".dsh", "bin", "dsh.cmd")),
            _ => null
        };
    }

    // ==================== Session CRUD ====================

    public bool HasAnyRunningSession()
    {
        lock (_sync)
        {
            foreach (var s in _sessions.Values)
                if (s.Status == MobileAgentSessionStatus.Running) return true;
            return false;
        }
    }

    public IReadOnlyList<object> ListSessionSummaries()
    {
        lock (_sync)
        {
            return _sessions.Values
                .OrderByDescending(s => s.Status == MobileAgentSessionStatus.Running)
                .ThenByDescending(s => s.UpdatedUtc)
                .Select(BuildSummaryDto)
                .ToList();
        }
    }

    public object? GetSessionDetail(string sessionId, long afterSeq = 0)
    {
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out var s)) return null;
            return BuildDetailDto(s, afterSeq);
        }
    }

    public (bool Success, string Message, MobileAgentSessionRecord? Session) CreateSession(
        MobileAgentProvider provider,
        string workspacePath,
        string? title = null,
        bool useWorktree = false,
        MobileAgentPermissionMode permissionMode = MobileAgentPermissionMode.AutoEdit,
        string? model = null,
        bool turboMode = true)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
            return (false, "请先选择项目工作目录。", null);

        string fullWs;
        try { fullWs = Path.GetFullPath(workspacePath.Trim()).TrimEnd('\\', '/'); }
        catch (Exception ex) { return (false, $"目录路径无效：{ex.Message}", null); }
        if (!Directory.Exists(fullWs))
            return (false, $"工作目录不存在：{fullWs}", null);

        var shortId = Guid.NewGuid().ToString("N")[..8];
        var folderName = Path.GetFileName(fullWs);
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "workspace";
        var effectiveDir = fullWs;
        bool isWt = false;
        string? wtBranch = null;
        string? sharedGitDir = null;
        string? wtNote = null;

        if (useWorktree)
        {
            var (wtOk, wtDir, branch, gitCommon, wtErr) = TryCreateGitWorktree(fullWs, shortId, folderName);
            if (wtOk && wtDir is not null)
            {
                effectiveDir = wtDir;
                isWt = true;
                wtBranch = branch;
                sharedGitDir = gitCommon;
                wtNote = $"已创建独立 Git Worktree：{wtDir}（分支 {branch}）";
            }
            else
            {
                wtNote = $"未启用 Worktree（{wtErr}），已直接在原目录运行。";
            }
        }

        var session = new MobileAgentSessionRecord
        {
            SessionId = shortId,
            Title = string.IsNullOrWhiteSpace(title) ? $"{ProviderDisplayName(provider)} · {folderName}" : title.Trim(),
            Provider = provider,
            WorkspacePath = fullWs,
            EffectiveWorkingDir = effectiveDir,
            IsWorktree = isWt,
            WorktreeBranch = wtBranch,
            SharedGitDir = sharedGitDir,
            PermissionMode = permissionMode,
            TurboMode = turboMode,
            Model = (model ?? string.Empty).Trim(),
            Status = MobileAgentSessionStatus.Idle,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        };

        AppendLogLocked(session, "system",
            $"会话已创建：{ProviderDisplayName(provider)}{(turboMode ? " [极速模式]" : "")} · 目录 {effectiveDir}" + (wtNote is not null ? $"\n{wtNote}" : ""),
            emit: false);

        lock (_sync)
        {
            _sessions[session.SessionId] = session;
            SavePersistedSessionsLocked();
        }

        EmitSessionSnapshot(session);
        return (true, "Agent 会话已创建。", session);
    }

    public (bool Success, string Message) SendTurn(string sessionId, string prompt, string? customExecutableOverride = null, FastApiEndpointConfig? fastApiOverride = null)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return (false, "请输入要发给 Agent 的指令。");

        MobileAgentSessionRecord? session;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out session))
                return (false, $"未找到会话：{sessionId}");
            if (session.Status == MobileAgentSessionStatus.Running || _runningProcs.ContainsKey(sessionId) || _runningCts.ContainsKey(sessionId))
                return (false, "当前会话正在执行中，请等待完成或先点击停止。");
        }

        if (!Directory.Exists(session.EffectiveWorkingDir))
            return (false, $"会话工作目录不存在：{session.EffectiveWorkingDir}");

        if (session.Provider == MobileAgentProvider.FastApi)
        {
            var ep = fastApiOverride ?? ResolveFastApiEndpoint(_codexHomeOverride, _appDataOverride);
            if (ep is null)
                return (false, "未检测到可用的中转 API 网关（需在 Codex config.toml 配置网关并设置对应环境变量，或设置 OPENAI_BASE_URL / OPENAI_API_KEY）。");

            lock (_sync)
            {
                session.Status = MobileAgentSessionStatus.Running;
                session.TurnCount++;
                session.UpdatedUtc = DateTime.UtcNow;
                AppendLogLocked(session, "user", prompt.Trim(), emit: true);
                SavePersistedSessionsLocked();
            }
            EmitSessionSnapshot(session);

            var fCts = new CancellationTokenSource();
            _runningCts[sessionId] = fCts;
            _ = Task.Run(() => RunFastApiTurnWorkerAsync(session, ep, fCts.Token));
            return (true, "已通过极速直连发送，正在流式接收…");
        }

        var exe = !string.IsNullOrWhiteSpace(customExecutableOverride)
            ? customExecutableOverride
            : ResolveAgentExecutable(session.Provider);
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return (false, $"未检测到本机 {ProviderDisplayName(session.Provider)} 可执行文件，请确认已安装并在 PATH 中。");

        lock (_sync)
        {
            session.Status = MobileAgentSessionStatus.Running;
            session.TurnCount++;
            session.UpdatedUtc = DateTime.UtcNow;
            AppendLogLocked(session, "user", prompt.Trim(), emit: true);
            SavePersistedSessionsLocked();
        }
        EmitSessionSnapshot(session);

        var cts = new CancellationTokenSource();
        _runningCts[sessionId] = cts;
        _ = Task.Run(() => RunTurnWorkerAsync(session, exe, prompt.Trim(), cts.Token));
        return (true, "指令已发送，Agent 正在执行…");
    }

    public (bool Success, string Message) StopSession(string sessionId)
    {
        if (_runningCts.TryRemove(sessionId, out var cts))
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }

        bool killed = false;
        if (_runningProcs.TryRemove(sessionId, out var proc))
        {
            try
            {
                if (!proc.HasExited) { proc.Kill(entireProcessTree: true); killed = true; }
            }
            catch { }
            finally { try { proc.Dispose(); } catch { } }
        }

        MobileAgentSessionRecord? session;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out session)) return (false, "未找到该会话。");
            if (session.Status == MobileAgentSessionStatus.Running)
            {
                session.Status = MobileAgentSessionStatus.Stopped;
                session.LastSummary = "已手动停止";
                session.UpdatedUtc = DateTime.UtcNow;
                AppendLogLocked(session, "system", "⏹ 已从远程手动终止当前任务。", emit: true);
                SavePersistedSessionsLocked();
            }
        }
        EmitSessionSnapshot(session);
        return (true, killed ? "已终止运行中的 Agent 进程。" : "当前会话已停止。");
    }

    public (bool Success, string Message, MobileAgentSessionRecord? Session) UpdateSessionOptions(
        string sessionId,
        MobileAgentPermissionMode? permissionMode = null,
        string? model = null,
        bool? turboMode = null)
    {
        MobileAgentSessionRecord? session;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out session))
                return (false, "未找到该会话。", null);
            if (permissionMode.HasValue) session.PermissionMode = permissionMode.Value;
            if (model is not null) session.Model = model.Trim();
            if (turboMode.HasValue) session.TurboMode = turboMode.Value;
            session.UpdatedUtc = DateTime.UtcNow;
            SavePersistedSessionsLocked();
        }
        EmitSessionSnapshot(session);
        return (true, "已更新会话运行策略。", session);
    }

    public (bool Success, string Message) CommitSessionChanges(string sessionId, string commitMessage)
    {
        if (string.IsNullOrWhiteSpace(commitMessage))
            return (false, "请输入提交说明（Commit Message）。");

        string dir;
        MobileAgentPermissionMode perm;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out var s))
                return (false, "未找到该会话。");
            dir = s.EffectiveWorkingDir;
            perm = s.PermissionMode;
        }
        if (perm == MobileAgentPermissionMode.PlanReadOnly)
            return (false, "当前会话处于只读规划模式，已阻止 Git 提交。请先切为自动编辑模式。");
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return (false, "会话目录不存在。");

        var git = FindInPath("git.exe");
        if (string.IsNullOrWhiteSpace(git))
            return (false, "本机未检测到 git.exe。");

        var (okAdd, _, errAdd) = RunGitCapture(git, dir, "add -A");
        if (!okAdd) return (false, $"git add 失败：{errAdd.Trim()}");

        var cleanMsg = commitMessage.Trim().Replace("\r", " ").Replace("\n", " ");
        var (okCommit, outCommit, errCommit) = RunGitCapture(git, dir, $"commit -m {QuoteArg(cleanMsg)}");
        if (!okCommit)
        {
            var combined = (outCommit + " " + errCommit).Trim();
            return (false, combined.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase)
                ? "工作区暂无需要提交的改动。"
                : $"git commit 失败：{Truncate(combined, 240)}");
        }

        lock (_sync)
        {
            if (_sessions.TryGetValue(sessionId, out var s))
                AppendLogLocked(s, "system", $"✓ 已在手机端完成 Git 提交：{cleanMsg}", emit: true);
        }
        return (true, $"已提交：{cleanMsg}");
    }

    public (bool Success, string Message) DeleteSession(string sessionId, bool removeWorktree = true)
    {
        StopSession(sessionId);
        MobileAgentSessionRecord? removed;
        lock (_sync)
        {
            if (!_sessions.Remove(sessionId, out removed)) return (false, "未找到该会话。");
            SavePersistedSessionsLocked();
        }

        string wtMsg = "";
        if (removeWorktree && removed.IsWorktree && Directory.Exists(removed.EffectiveWorkingDir))
        {
            var (ok, err) = TryRemoveGitWorktree(removed.WorkspacePath, removed.EffectiveWorkingDir);
            wtMsg = ok ? "（已清理隔离 Git Worktree）" : $"（Worktree 清理提示：{err}）";
        }
        return (true, $"已删除会话「{removed.Title}」{wtMsg}");
    }

    // ==================== Fast API Direct Streaming Worker (0ms boot + lightweight tools) ====================

    private async Task RunFastApiTurnWorkerAsync(MobileAgentSessionRecord session, FastApiEndpointConfig ep, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long firstTokenMs = 0;
        var model = string.IsNullOrWhiteSpace(session.Model) ? ep.DefaultModel : session.Model.Trim();
        var client = IsLocalOrLanUrl(ep.BaseUrl) ? FastStreamHttp.Value : FastStreamHttpProxy.Value;
        var endpoint = ep.BaseUrl.TrimEnd('/') + "/chat/completions";

        try
        {
            // Build compact conversation history from recent user/assistant messages
            var messages = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["role"] = "system",
                    ["content"] = $"你是运行在用户 Windows 本机目录 `{session.EffectiveWorkingDir}` 的极速开发助手。简洁直接回答，必要时调用提供的轻量工具读写文件或执行命令。"
                }
            };

            lock (_sync)
            {
                foreach (var log in session.Logs.Where(l => l.Kind is "user" or "assistant").TakeLast(16))
                    messages.Add(new() { ["role"] = log.Kind == "user" ? "user" : "assistant", ["content"] = log.Text });
            }

            var tools = BuildLightweightToolsSchema(session.PermissionMode);
            var finalAssistant = new StringBuilder();

            for (var step = 0; step < 6; step++)
            {
                ct.ThrowIfCancellationRequested();
                var reqPayload = new Dictionary<string, object?>
                {
                    ["model"] = model,
                    ["stream"] = true,
                    ["messages"] = messages
                };
                if (!session.TurboMode || step > 0 || NeedsWorkspaceToolsHint(messages))
                {
                    reqPayload["tools"] = tools;
                    reqPayload["tool_choice"] = "auto";
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(JsonSerializer.Serialize(reqPayload, CompactJson), AtomicIo.Utf8NoBom, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ep.ApiKey);

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    FinishTurn(session, (int)resp.StatusCode, false, BuildSummaryText($"HTTP {(int)resp.StatusCode}: {errBody}", "直连 API 请求失败"), sw.ElapsedMilliseconds, firstTokenMs);
                    return;
                }

                using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                var stepText = new StringBuilder();
                var toolCalls = new SortedDictionary<int, (string Id, string Name, StringBuilder Args)>();
                string? rawLine;
                while ((rawLine = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                {
                    if (!rawLine.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var data = rawLine[5..].Trim();
                    if (string.IsNullOrEmpty(data) || data == "[DONE]") continue;

                    try
                    {
                        using var doc = JsonDocument.Parse(data);
                        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                            continue;
                        var ch0 = choices[0];
                        if (!ch0.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object) continue;

                        if (delta.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String && rc.GetString() is { Length: > 0 } thinkDelta)
                        {
                            if (firstTokenMs == 0) firstTokenMs = sw.ElapsedMilliseconds;
                            lock (_sync) AppendOrCoalesceLogLocked(session, "thinking", thinkDelta, isDelta: true);
                        }

                        if (delta.TryGetProperty("content", out var cc) && cc.ValueKind == JsonValueKind.String && cc.GetString() is { Length: > 0 } textDelta)
                        {
                            if (firstTokenMs == 0) firstTokenMs = sw.ElapsedMilliseconds;
                            stepText.Append(textDelta);
                            finalAssistant.Append(textDelta);
                            lock (_sync) AppendOrCoalesceLogLocked(session, "assistant", textDelta, isDelta: true);
                        }

                        if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tc in tcs.EnumerateArray())
                            {
                                var idx = (int)(JsonRead.Long(tc, "index") ?? 0);
                                if (!toolCalls.TryGetValue(idx, out var acc)) acc = ("", "", new StringBuilder());
                                if (JsonRead.Str(tc, "id") is { } tid) acc.Id = tid;
                                if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                                {
                                    if (JsonRead.Str(fn, "name") is { } fnName) acc.Name += fnName;
                                    if (fn.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.String) acc.Args.Append(aEl.GetString());
                                }
                                toolCalls[idx] = acc;
                            }
                        }
                    }
                    catch { }
                }

                if (toolCalls.Count == 0) break;

                // Execute lightweight workspace tools locally (0ms external boot!)
                var tcPayloads = toolCalls.Values.Select(tc => new Dictionary<string, object?>
                {
                    ["id"] = string.IsNullOrEmpty(tc.Id) ? $"call_{Guid.NewGuid():N}"[..16] : tc.Id,
                    ["type"] = "function",
                    ["function"] = new { name = tc.Name, arguments = tc.Args.ToString() }
                }).ToList();

                messages.Add(new()
                {
                    ["role"] = "assistant",
                    ["content"] = stepText.Length > 0 ? stepText.ToString() : null,
                    ["tool_calls"] = tcPayloads
                });

                for (var i = 0; i < tcPayloads.Count; i++)
                {
                    var tcId = (string)tcPayloads[i]["id"]!;
                    var tcVal = toolCalls.Values.ElementAt(i);
                    var argsJson = tcVal.Args.ToString();
                    lock (_sync) AppendLogLocked(session, "tool", $"🔧 {tcVal.Name} {Truncate(argsJson, 300)}", emit: true);
                    var toolResult = ExecuteLightweightWorkspaceTool(session.EffectiveWorkingDir, session.PermissionMode, tcVal.Name, argsJson);
                    lock (_sync) AppendLogLocked(session, "tool", $"↳ {Truncate(toolResult, 1200)}", emit: true);
                    messages.Add(new() { ["role"] = "tool", ["tool_call_id"] = tcId, ["content"] = Truncate(toolResult, 6000) });
                }
            }

            FinishTurn(session, 0, true, BuildSummaryText(finalAssistant.ToString(), "本轮任务已完成"), sw.ElapsedMilliseconds, firstTokenMs);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            FinishTurn(session, -1, false, $"极速直连异常：{ex.Message}", sw.ElapsedMilliseconds, firstTokenMs);
        }
        finally
        {
            if (_runningCts.TryRemove(session.SessionId, out var c)) try { c.Dispose(); } catch { }
        }
    }

    private static bool NeedsWorkspaceToolsHint(List<Dictionary<string, object?>> messages)
    {
        var last = messages.LastOrDefault(m => Equals(m["role"], "user"))?["content"]?.ToString() ?? "";
        if (last.Length > 45) return true;
        var l = last.ToLowerInvariant();
        string[] cues = ["文件", "代码", "目录", "修改", "修复", "bug", "测试", "编译", "运行", "git", "diff", "搜索", "查", "看", "写", "删", "build", "test", "read", "file", "code", "fix", "run", ".cs", ".ts", ".js", ".py", ".json"];
        return cues.Any(l.Contains);
    }

    private static object[] BuildLightweightToolsSchema(MobileAgentPermissionMode perm)
    {
        var list = new List<object>
        {
            new { type = "function", function = new { name = "list_files", description = "List files in workspace relative dir.", parameters = new { type = "object", properties = new { path = new { type = "string" } } } } },
            new { type = "function", function = new { name = "read_file", description = "Read UTF-8 file lines.", parameters = new { type = "object", required = new[] { "path" }, properties = new { path = new { type = "string" }, start_line = new { type = "integer" }, end_line = new { type = "integer" } } } } },
            new { type = "function", function = new { name = "search_text", description = "Search text in workspace.", parameters = new { type = "object", required = new[] { "query" }, properties = new { query = new { type = "string" } } } } }
        };
        if (perm != MobileAgentPermissionMode.PlanReadOnly)
        {
            list.Add(new { type = "function", function = new { name = "write_file", description = "Write UTF-8 file inside workspace.", parameters = new { type = "object", required = new[] { "path", "content" }, properties = new { path = new { type = "string" }, content = new { type = "string" } } } } });
            list.Add(new { type = "function", function = new { name = "run_command", description = "Run PowerShell command in workspace.", parameters = new { type = "object", required = new[] { "command" }, properties = new { command = new { type = "string" } } } } });
        }
        return list.ToArray();
    }

    private static string ExecuteLightweightWorkspaceTool(string rootDir, MobileAgentPermissionMode perm, string name, string argsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
            var a = doc.RootElement;
            string normRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
            bool SafePath(string? rel, out string full)
            {
                full = string.IsNullOrWhiteSpace(rel) ? normRoot : Path.GetFullPath(Path.Combine(normRoot, rel.Trim()));
                return full.Equals(normRoot, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }

            switch (name)
            {
                case "list_files":
                    if (!SafePath(JsonRead.Str(a, "path"), out var dir) || !Directory.Exists(dir)) return "目录无效或越界";
                    var entries = Directory.EnumerateDirectories(dir).Select(d => "[dir] " + Path.GetFileName(d) + "/")
                        .Concat(Directory.EnumerateFiles(dir).Select(f => "[file] " + Path.GetFileName(f))).Take(120);
                    return string.Join("\n", entries);
                case "read_file":
                    if (!SafePath(JsonRead.Str(a, "path"), out var rf) || !File.Exists(rf)) return "文件不存在或越界";
                    var lines = File.ReadAllLines(rf, Encoding.UTF8);
                    int s = Math.Max(1, (int)(JsonRead.Long(a, "start_line") ?? 1));
                    int e = Math.Clamp((int)(JsonRead.Long(a, "end_line") ?? Math.Min(lines.Length, s + 199)), s, Math.Max(s, lines.Length));
                    return string.Join("\n", Enumerable.Range(s, Math.Max(0, e - s + 1)).Select(i => $"{i}: {lines[i - 1]}"));
                case "search_text":
                    var q = JsonRead.Str(a, "query"); if (string.IsNullOrWhiteSpace(q)) return "缺少 query";
                    var hits = new List<string>();
                    foreach (var f in Directory.EnumerateFiles(normRoot, "*", SearchOption.AllDirectories))
                    {
                        if (hits.Count >= 40) break;
                        if (f.Contains("\\.git\\") || f.Contains("\\node_modules\\") || f.Contains("\\bin\\") || f.Contains("\\obj\\")) continue;
                        try
                        {
                            var fi = new FileInfo(f); if (fi.Length > 256 * 1024) continue;
                            int ln = 0;
                            foreach (var l in File.ReadLines(f, Encoding.UTF8))
                            {
                                ln++;
                                if (l.Contains(q, StringComparison.OrdinalIgnoreCase)) { hits.Add($"{Path.GetRelativePath(normRoot, f)}:{ln}: {l.Trim()}"); if (hits.Count >= 40) break; }
                            }
                        }
                        catch { }
                    }
                    return hits.Count == 0 ? "无匹配结果" : string.Join("\n", hits);
                case "write_file":
                    if (perm == MobileAgentPermissionMode.PlanReadOnly) return "只读模式禁止写入";
                    if (!SafePath(JsonRead.Str(a, "path"), out var wf)) return "路径越界";
                    var content = a.TryGetProperty("content", out var ce) && ce.ValueKind == JsonValueKind.String ? ce.GetString() ?? "" : "";
                    AtomicIo.WriteText(wf, content);
                    return $"已写入 {Path.GetRelativePath(normRoot, wf)} ({content.Length} chars)";
                case "run_command":
                    if (perm == MobileAgentPermissionMode.PlanReadOnly) return "只读模式禁止执行命令";
                    var cmd = JsonRead.Str(a, "command") ?? "";
                    using (var p = Process.Start(new ProcessStartInfo { FileName = "powershell.exe", Arguments = $"-NoProfile -NonInteractive -Command \"{cmd.Replace("\"", "\\\"")}\"", WorkingDirectory = normRoot, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true }))
                    {
                        if (p is null) return "无法启动命令";
                        var so = p.StandardOutput.ReadToEnd(); var se = p.StandardError.ReadToEnd();
                        if (!p.WaitForExit(30000)) { try { p.Kill(true); } catch { } return "命令超时 (>30s)"; }
                        return $"exit={p.ExitCode}\n{so}{(string.IsNullOrWhiteSpace(se) ? "" : "\n[stderr]\n" + se)}";
                    }
                default: return $"未知工具：{name}";
            }
        }
        catch (Exception ex) { return $"工具异常：{ex.Message}"; }
    }

    private static bool IsLocalOrLanUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var h = u.Host;
        return h.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || h.StartsWith("127.", StringComparison.Ordinal)
            || h.StartsWith("192.168.", StringComparison.Ordinal)
            || h.StartsWith("10.", StringComparison.Ordinal)
            || h.StartsWith("172.", StringComparison.Ordinal);
    }

    // ==================== CLI Invocation & Streaming ====================

    internal static (string FileName, string Arguments) BuildCliInvocation(
        MobileAgentProvider provider,
        string executablePath,
        MobileAgentPermissionMode permissionMode,
        string? model,
        string? externalSessionId,
        int turnCount,
        string? sharedGitDir,
        string? dshPatchOverlayPath = null,
        bool turboMode = true)
    {
        var isResume = turnCount > 1;
        var args = new List<string>();
        var trimmedModel = (model ?? string.Empty).Trim();

        switch (provider)
        {
            case MobileAgentProvider.Codex:
                args.Add("exec");
                if (isResume)
                {
                    args.Add("resume");
                    if (!string.IsNullOrWhiteSpace(externalSessionId)) args.Add(QuoteArg(externalSessionId));
                    else args.Add("--last");
                }
                args.Add("--skip-git-repo-check");
                args.Add("--json");
                if (turboMode)
                {
                    args.Add("-c");
                    args.Add("model_reasoning_effort=\"low\"");
                }
                if (!isResume)
                {
                    if (permissionMode == MobileAgentPermissionMode.FullAutoYolo)
                        args.Add("--dangerously-bypass-approvals-and-sandbox");
                    else
                    {
                        args.Add("-s");
                        args.Add(permissionMode == MobileAgentPermissionMode.PlanReadOnly ? "read-only" : "workspace-write");
                    }
                }
                else if (permissionMode == MobileAgentPermissionMode.FullAutoYolo)
                {
                    args.Add("--dangerously-bypass-approvals-and-sandbox");
                }
                if (!string.IsNullOrWhiteSpace(trimmedModel)) { args.Add("-m"); args.Add(QuoteArg(trimmedModel)); }
                args.Add("-");
                break;

            case MobileAgentProvider.Gemini:
                if (isResume)
                {
                    args.Add("--resume");
                    args.Add(string.IsNullOrWhiteSpace(externalSessionId) ? "latest" : QuoteArg(externalSessionId));
                }
                args.Add("--skip-trust");
                args.Add("--approval-mode");
                args.Add(permissionMode switch
                {
                    MobileAgentPermissionMode.PlanReadOnly => "plan",
                    MobileAgentPermissionMode.FullAutoYolo => "yolo",
                    _ => "auto_edit"
                });
                args.Add("--output-format");
                args.Add("stream-json");
                if (!string.IsNullOrWhiteSpace(trimmedModel)) { args.Add("-m"); args.Add(QuoteArg(trimmedModel)); }
                args.Add("-p");
                args.Add("\"\"");
                break;

            case MobileAgentProvider.Claude:
                args.Add("-p");
                if (isResume)
                {
                    if (!string.IsNullOrWhiteSpace(externalSessionId)) { args.Add("--resume"); args.Add(QuoteArg(externalSessionId)); }
                    else args.Add("--continue");
                }
                args.Add("--output-format");
                args.Add("stream-json");
                args.Add("--include-partial-messages");
                args.Add("--verbose");
                if (turboMode) args.Add("--disable-slash-commands");
                if (permissionMode == MobileAgentPermissionMode.FullAutoYolo)
                    args.Add("--dangerously-skip-permissions");
                else
                {
                    args.Add("--permission-mode");
                    args.Add(permissionMode == MobileAgentPermissionMode.PlanReadOnly ? "plan" : "acceptEdits");
                }
                if (!string.IsNullOrWhiteSpace(trimmedModel)) { args.Add("--model"); args.Add(QuoteArg(trimmedModel)); }
                break;

            case MobileAgentProvider.DeepSeekHarness:
                args.Add("--profile");
                args.Add("headless");
                if (!string.IsNullOrWhiteSpace(dshPatchOverlayPath) && File.Exists(dshPatchOverlayPath))
                {
                    args.Add("--patch");
                    args.Add(QuoteArg(dshPatchOverlayPath));
                }
                args.Add("--json");
                if (isResume && !string.IsNullOrWhiteSpace(externalSessionId))
                {
                    args.Add("--session-id");
                    args.Add(QuoteArg(externalSessionId));
                }
                args.Add("--permission-mode");
                args.Add(permissionMode switch
                {
                    MobileAgentPermissionMode.PlanReadOnly => "read-only",
                    MobileAgentPermissionMode.FullAutoYolo => "danger-full-access",
                    _ => "workspace-write"
                });
                args.Add("--approval-policy");
                args.Add("never");
                if (!string.IsNullOrWhiteSpace(sharedGitDir) && Directory.Exists(sharedGitDir))
                {
                    args.Add("--add-dir");
                    args.Add(QuoteArg(sharedGitDir));
                }
                args.Add("-");
                break;
        }

        var joined = string.Join(" ", args);
        var ext = Path.GetExtension(executablePath).ToLowerInvariant();
        if (ext is ".cmd" or ".bat")
            return ("cmd.exe", $"/d /s /c \"\"{executablePath}\" {joined}\"");
        return (executablePath, joined);
    }

    internal static string? BuildDshOverlayYaml(string desktopPatchYaml, string? requestedModel = null, bool turboStripBloatPlugins = true)
    {
        if (string.IsNullOrWhiteSpace(desktopPatchYaml)) return null;
        var lines = desktopPatchYaml.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>();
        bool keep = false;
        bool inDefaultModel = false;
        bool hasDefaultModel = false;
        bool replacedModel = false;
        var overrideModel = (requestedModel ?? string.Empty).Trim();

        foreach (var raw in lines)
        {
            var m = Regex.Match(raw, @"^\-\s+id:\s*(.+)$");
            if (m.Success)
            {
                var id = m.Groups[1].Value.Trim().Trim('"', '\'');
                keep = id.Equals("llm-pi-ai", StringComparison.OrdinalIgnoreCase)
                    || id.Equals("agent-default-model", StringComparison.OrdinalIgnoreCase);
                inDefaultModel = id.Equals("agent-default-model", StringComparison.OrdinalIgnoreCase);
                if (inDefaultModel) hasDefaultModel = true;
            }
            if (!keep) continue;

            if (inDefaultModel && !string.IsNullOrEmpty(overrideModel) && Regex.IsMatch(raw, @"^\s+model:\s*"))
            {
                var indent = raw[..raw.IndexOf("model:", StringComparison.Ordinal)];
                kept.Add($"{indent}model: {overrideModel}");
                replacedModel = true;
            }
            else
            {
                kept.Add(raw);
            }
        }

        if (!hasDefaultModel && !string.IsNullOrEmpty(overrideModel))
        {
            kept.Add("- id: agent-default-model");
            kept.Add("  name: \"@deepseek-ai/dsh-agent-default-model\"");
            kept.Add("  config:");
            kept.Add($"    model: {overrideModel}");
        }
        else if (hasDefaultModel && !replacedModel && !string.IsNullOrEmpty(overrideModel))
        {
            kept.Add($"    model: {overrideModel}");
        }

        if (turboStripBloatPlugins)
        {
            foreach (var pluginId in DshTurboDisabledPlugins)
            {
                kept.Add($"- id: {pluginId}");
                kept.Add("  disabled: true");
            }
        }

        return kept.Count == 0 ? null : string.Join("\n", kept).TrimEnd() + "\n";
    }

    private string? PrepareDshDesktopOverlay(string? requestedModel, bool turboMode)
    {
        try
        {
            var dshHome = Environment.GetEnvironmentVariable("DSH_HOME");
            if (string.IsNullOrWhiteSpace(dshHome))
                dshHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh");
            var candidates = new[]
            {
                Path.Combine(dshHome, "profiles", "desktop", "cordis.patch.yml"),
                Path.Combine(dshHome, "profiles", "web", "cordis.patch.yml")
            };
            var src = candidates.FirstOrDefault(File.Exists);
            if (src is null) return null;
            var overlayYaml = BuildDshOverlayYaml(AtomicIo.ReadTextShared(src), requestedModel, turboMode);
            if (string.IsNullOrWhiteSpace(overlayYaml)) return null;
            var outPath = Path.Combine(SwitcherSettings.GetAppDataRoot(_appDataOverride), turboMode ? "dsh-headless-turbo.yml" : "dsh-headless-overlay.yml");
            AtomicIo.WriteText(outPath, overlayYaml);
            return outPath;
        }
        catch { return null; }
    }

    private async Task RunTurnWorkerAsync(MobileAgentSessionRecord session, string executablePath, string prompt, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long firstTokenMs = 0;
        var dshOverlay = session.Provider == MobileAgentProvider.DeepSeekHarness ? PrepareDshDesktopOverlay(session.Model, session.TurboMode) : null;
        var (fileName, arguments) = BuildCliInvocation(
            session.Provider, executablePath, session.PermissionMode, session.Model,
            session.ExternalSessionId, session.TurnCount, session.SharedGitDir, dshOverlay, session.TurboMode);

        Process? proc = null;
        var lastAssistantText = string.Empty;
        var lastErrorText = string.Empty;
        var hasStreamedAssistant = false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = session.EffectiveWorkingDir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = AtomicIo.Utf8NoBom,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.Environment["NO_COLOR"] = "1";
            psi.Environment["FORCE_COLOR"] = "0";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";

            proc = Process.Start(psi);
            if (proc is null)
            {
                FinishTurn(session, -1, false, "无法启动 Agent 子进程。", sw.ElapsedMilliseconds, 0);
                return;
            }
            _runningProcs[session.SessionId] = proc;

            try
            {
                await proc.StandardInput.WriteAsync(prompt).ConfigureAwait(false);
                await proc.StandardInput.WriteLineAsync().ConfigureAwait(false);
                await proc.StandardInput.FlushAsync().ConfigureAwait(false);
                proc.StandardInput.Close();
            }
            catch { }

            var outTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                {
                    var parsed = ParseCliStreamLine(session.Provider, line);
                    if (!string.IsNullOrWhiteSpace(parsed.ExternalSessionId))
                    {
                        lock (_sync) session.ExternalSessionId = parsed.ExternalSessionId;
                    }
                    foreach (var item in parsed.Items)
                    {
                        if (string.IsNullOrWhiteSpace(item.Text)) continue;
                        if (item.IsFinalFallback && hasStreamedAssistant) continue;
                        if (item.Kind == "assistant")
                        {
                            if (firstTokenMs == 0) firstTokenMs = sw.ElapsedMilliseconds;
                            hasStreamedAssistant = true;
                            lastAssistantText = item.IsDelta ? lastAssistantText + item.Text : item.Text;
                        }
                        else if (item.Kind == "stderr")
                        {
                            lastErrorText = item.Text;
                        }
                        lock (_sync)
                        {
                            AppendOrCoalesceLogLocked(session, item.Kind, item.Text, item.IsDelta);
                        }
                    }
                }
            }, ct);

            var errTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                {
                    var clean = StripAnsi(line).Trim();
                    if (string.IsNullOrWhiteSpace(clean)) continue;
                    lastErrorText = clean;
                    lock (_sync) AppendLogLocked(session, "stderr", clean, emit: true);
                }
            }, ct);

            await Task.WhenAll(outTask, errTask, proc.WaitForExitAsync(ct)).ConfigureAwait(false);
            var exitCode = proc.ExitCode;
            var summary = exitCode == 0
                ? BuildSummaryText(lastAssistantText, "本轮任务已完成")
                : BuildSummaryText(!string.IsNullOrWhiteSpace(lastErrorText) ? lastErrorText : lastAssistantText, $"任务退出（exit={exitCode}）");
            FinishTurn(session, exitCode, exitCode == 0, summary, sw.ElapsedMilliseconds, firstTokenMs);
        }
        catch (OperationCanceledException)
        {
            try { if (proc is { HasExited: false }) proc.Kill(entireProcessTree: true); } catch { }
        }
        catch (Exception ex)
        {
            FinishTurn(session, -1, false, $"执行异常：{ex.Message}", sw.ElapsedMilliseconds, firstTokenMs);
        }
        finally
        {
            _runningProcs.TryRemove(session.SessionId, out _);
            if (_runningCts.TryRemove(session.SessionId, out var c)) try { c.Dispose(); } catch { }
            try { proc?.Dispose(); } catch { }
        }
    }

    private void FinishTurn(MobileAgentSessionRecord session, int exitCode, bool succeeded, string summary, long durationMs = 0, long firstTokenMs = 0)
    {
        lock (_sync)
        {
            if (session.Status == MobileAgentSessionStatus.Stopped) return;
            session.Status = succeeded ? MobileAgentSessionStatus.Completed : MobileAgentSessionStatus.Failed;
            session.LastExitCode = exitCode;
            session.LastSummary = summary;
            session.LastDurationMs = durationMs;
            session.LastFirstTokenMs = firstTokenMs;
            session.UpdatedUtc = DateTime.UtcNow;
            var perfSuffix = durationMs > 0
                ? (firstTokenMs > 0 ? $" · 首字 {firstTokenMs / 1000.0:F2}s / 总计 {durationMs / 1000.0:F2}s" : $" · 用时 {durationMs / 1000.0:F2}s")
                : "";
            AppendLogLocked(session, "system", succeeded
                ? $"✓ 第 {session.TurnCount} 轮完成{perfSuffix}"
                : $"✗ 第 {session.TurnCount} 轮失败 (exit={exitCode}){perfSuffix}：{summary}", emit: true);
            SavePersistedSessionsLocked();
        }
        EmitSessionSnapshot(session, isFinished: true);
        TurnCompleted?.Invoke(this, (session, succeeded, summary));
    }

    internal sealed record ParsedStreamItem(string Kind, string Text, bool IsDelta = false, bool IsFinalFallback = false);
    internal sealed record ParsedStreamLine(string? ExternalSessionId, IReadOnlyList<ParsedStreamItem> Items);

    /// <summary>
    /// Parses NDJSON streaming events from Codex, Gemini CLI, Claude Code (including --include-partial-messages),
    /// and DeepSeek Harness, falling back gracefully to plain text lines.
    /// </summary>
    internal static ParsedStreamLine ParseCliStreamLine(MobileAgentProvider provider, string rawLine)
    {
        var trimmed = StripAnsi(rawLine ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return new(null, []);

        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
            return new(null, [new("assistant", trimmed, false)]);

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(null, [new("assistant", trimmed, false)]);

            var extId = JsonRead.Str(root, "session_id", "sessionId", "thread_id", "threadId");
            if (extId is null && root.TryGetProperty("session", out var sessObj) && sessObj.ValueKind == JsonValueKind.Object)
                extId = JsonRead.Str(sessObj, "id", "session_id", "sessionId");

            var type = (JsonRead.Str(root, "type", "event") ?? string.Empty).ToLowerInvariant();
            var items = new List<ParsedStreamItem>();

            // 0. Claude --include-partial-messages token-by-token stream_event
            if (type == "stream_event" && root.TryGetProperty("event", out var evEl) && evEl.ValueKind == JsonValueKind.Object)
            {
                var evType = (JsonRead.Str(evEl, "type") ?? string.Empty).ToLowerInvariant();
                if (evType == "content_block_delta" && evEl.TryGetProperty("delta", out var dEl) && dEl.ValueKind == JsonValueKind.Object)
                {
                    var dType = (JsonRead.Str(dEl, "type") ?? string.Empty).ToLowerInvariant();
                    if (dType == "text_delta" && dEl.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String && tEl.GetString() is { Length: > 0 } td)
                        items.Add(new("assistant", td, IsDelta: true));
                    else if (dType == "thinking_delta" && dEl.TryGetProperty("thinking", out var thEl) && thEl.ValueKind == JsonValueKind.String && thEl.GetString() is { Length: > 0 } thd)
                        items.Add(new("thinking", thd, IsDelta: true));
                }
                return new(extId, items);
            }

            // 1. Codex JSONL: thread.started / item.completed / item.updated / error / turn.failed
            if (type is "thread.started" or "turn.started" or "turn.completed" or "status" or "session")
                return new(extId, items);

            if (root.TryGetProperty("item", out var itemEl) && itemEl.ValueKind == JsonValueKind.Object)
            {
                var iType = (JsonRead.Str(itemEl, "type") ?? string.Empty).ToLowerInvariant();
                if (iType is "agent_message" or "message")
                {
                    var txt = JsonRead.Str(itemEl, "text", "content");
                    if (!string.IsNullOrWhiteSpace(txt)) items.Add(new("assistant", txt));
                }
                else if (iType is "reasoning" or "thinking")
                {
                    var txt = JsonRead.Str(itemEl, "text", "summary");
                    if (!string.IsNullOrWhiteSpace(txt)) items.Add(new("thinking", txt));
                }
                else if (iType is "command_execution" or "tool_call" or "function_call")
                {
                    var cmd = JsonRead.Str(itemEl, "command", "name", "tool_name") ?? iType;
                    var outStr = JsonRead.Str(itemEl, "aggregated_output", "output");
                    var body = string.IsNullOrWhiteSpace(outStr) ? $"$ {cmd}" : $"$ {cmd}\n{Truncate(outStr, 1500)}";
                    if (type != "item.started" || string.IsNullOrWhiteSpace(outStr))
                        items.Add(new("tool", body));
                }
                if (items.Count > 0) return new(extId, items);
            }

            // 2. Claude Code stream-json: assistant / system / result
            if (type == "assistant" && root.TryGetProperty("message", out var claudeMsg) && claudeMsg.ValueKind == JsonValueKind.Object)
            {
                if (claudeMsg.TryGetProperty("content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var blk in contentArr.EnumerateArray())
                    {
                        var bt = (JsonRead.Str(blk, "type") ?? string.Empty).ToLowerInvariant();
                        if (bt == "text" && JsonRead.Str(blk, "text") is { } t) items.Add(new("assistant", t, IsDelta: false, IsFinalFallback: true));
                        else if (bt == "thinking" && JsonRead.Str(blk, "thinking") is { } th) items.Add(new("thinking", Truncate(th, 1500), IsDelta: false, IsFinalFallback: true));
                        else if (bt == "tool_use")
                        {
                            var name = JsonRead.Str(blk, "name") ?? "tool";
                            var inp = blk.TryGetProperty("input", out var inEl) ? Truncate(inEl.GetRawText(), 600) : "";
                            items.Add(new("tool", $"🔧 {name} {inp}".Trim()));
                        }
                    }
                    return new(extId, items);
                }
            }
            if (type == "system")
            {
                var sub = JsonRead.Str(root, "subtype");
                if (string.Equals(sub, "init", StringComparison.OrdinalIgnoreCase))
                    return new(extId, []);
            }

            // 3. Gemini stream-json: init / message / tool_use / tool_result / result
            if (type == "init") return new(extId, []);
            if (type == "message")
            {
                var role = (JsonRead.Str(root, "role") ?? "assistant").ToLowerInvariant();
                if (role == "user") return new(extId, []);
                var content = JsonRead.Str(root, "content", "text", "delta");
                var isDelta = JsonRead.Bool(root, "delta") == true;
                if (!string.IsNullOrEmpty(content))
                    items.Add(new("assistant", content, isDelta));
                return new(extId, items);
            }
            if (type is "tool_use" or "tool_call" or "tool.started" or "tool.call")
            {
                var tn = JsonRead.Str(root, "tool_name", "name", "tool") ?? "tool";
                string argsText = "";
                if (root.TryGetProperty("parameters", out var p1)) argsText = Truncate(p1.GetRawText(), 500);
                else if (root.TryGetProperty("arguments", out var p2)) argsText = Truncate(p2.GetRawText(), 500);
                else if (root.TryGetProperty("input", out var p3)) argsText = Truncate(p3.GetRawText(), 500);
                items.Add(new("tool", $"🔧 {tn} {argsText}".Trim()));
                return new(extId, items);
            }
            if (type is "tool_result" or "tool.completed" or "tool.result")
            {
                var st = JsonRead.Str(root, "status") ?? "done";
                var output = JsonRead.Str(root, "output", "content", "result");
                if (!string.IsNullOrWhiteSpace(output))
                    items.Add(new("tool", $"↳ [{st}] {Truncate(output, 1200)}"));
                return new(extId, items);
            }

            // 4. DeepSeek Harness & generic streaming deltas / thinking / final results / errors
            if (type is "error" or "turn.failed" or "run.failed")
            {
                var err = JsonRead.Str(root, "message", "error");
                if (err is null && root.TryGetProperty("error", out var eo) && eo.ValueKind == JsonValueKind.Object)
                    err = JsonRead.Str(eo, "message");
                if (!string.IsNullOrWhiteSpace(err)) items.Add(new("stderr", err));
                return new(extId, items);
            }
            if (type == "thinking")
            {
                var th = JsonRead.Str(root, "text", "thinking", "content");
                if (!string.IsNullOrWhiteSpace(th)) items.Add(new("thinking", Truncate(th, 1500)));
                return new(extId, items);
            }
            if (type == "text")
            {
                var txt = JsonRead.Str(root, "text", "content");
                if (!string.IsNullOrEmpty(txt))
                    items.Add(new("assistant", txt, IsDelta: true));
                return new(extId, items);
            }
            if (type.Contains("delta", StringComparison.Ordinal) || type.Contains("chunk", StringComparison.Ordinal))
            {
                var d = JsonRead.Str(root, "delta", "text", "content");
                if (!string.IsNullOrEmpty(d))
                    items.Add(new(type.Contains("think", StringComparison.Ordinal) || type.Contains("reason", StringComparison.Ordinal) ? "thinking" : "assistant", d, IsDelta: true));
                return new(extId, items);
            }
            if (type is "result" or "final" or "run.completed" or "response")
            {
                var res = JsonRead.Str(root, "result", "text", "content", "output", "message");
                if (!string.IsNullOrWhiteSpace(res) && provider == MobileAgentProvider.DeepSeekHarness)
                    items.Add(new("assistant", res, IsDelta: false, IsFinalFallback: true));
                return new(extId, items);
            }

            var fallbackText = JsonRead.Str(root, "text", "content", "delta", "output");
            if (!string.IsNullOrWhiteSpace(fallbackText))
                items.Add(new("assistant", fallbackText, IsDelta: root.TryGetProperty("delta", out _)));
            return new(extId, items);
        }
        catch
        {
            return new(null, [new("assistant", trimmed, false)]);
        }
    }

    // ==================== Git Worktree & Diff ====================

    private (bool Success, string? WorktreeDir, string? Branch, string? GitCommonDir, string? Error) TryCreateGitWorktree(string workspacePath, string shortId, string folderName)
    {
        var git = FindInPath("git.exe");
        if (string.IsNullOrWhiteSpace(git)) return (false, null, null, null, "未检测到 git");

        var (okTop, topOut, _) = RunGitCapture(git, workspacePath, "rev-parse --show-toplevel");
        if (!okTop || string.IsNullOrWhiteSpace(topOut)) return (false, null, null, null, "当前目录不是 Git 仓库");
        var repoRoot = topOut.Trim().Replace('/', Path.DirectorySeparatorChar);

        var (okCommon, commonOut, _) = RunGitCapture(git, repoRoot, "rev-parse --path-format=absolute --git-common-dir");
        var commonDir = okCommon && !string.IsNullOrWhiteSpace(commonOut) ? commonOut.Trim().Replace('/', Path.DirectorySeparatorChar) : Path.Combine(repoRoot, ".git");

        var safeName = Regex.Replace(folderName, @"[^a-zA-Z0-9\-_]+", "-").Trim('-');
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "repo";
        var wtRoot = Path.Combine(SwitcherSettings.GetAppDataRoot(_appDataOverride), "mobile-worktrees");
        Directory.CreateDirectory(wtRoot);
        var wtDir = Path.Combine(wtRoot, $"{safeName}-{shortId}");
        var branch = $"ftc/mobile-{shortId}";

        var (okAdd, _, addErr) = RunGitCapture(git, repoRoot, $"worktree add -b {branch} {QuoteArg(wtDir)} HEAD");
        if (!okAdd) return (false, null, null, null, string.IsNullOrWhiteSpace(addErr) ? "git worktree add 失败（仓库可能尚无提交）" : addErr.Trim());
        return (true, wtDir, branch, commonDir, null);
    }

    private static (bool Success, string? Error) TryRemoveGitWorktree(string repoPath, string worktreeDir)
    {
        var git = FindInPath("git.exe");
        if (string.IsNullOrWhiteSpace(git)) return (false, "未找到 git");
        var (ok, _, err) = RunGitCapture(git, Directory.Exists(repoPath) ? repoPath : worktreeDir, $"worktree remove --force {QuoteArg(worktreeDir)}");
        if (ok) return (true, null);
        try { if (Directory.Exists(worktreeDir)) Directory.Delete(worktreeDir, true); return (true, null); }
        catch (Exception ex) { return (false, string.IsNullOrWhiteSpace(err) ? ex.Message : err.Trim()); }
    }

    public MobileAgentGitDiffResult GetGitDiff(string sessionId)
    {
        string dir;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out var s))
                return new(false, "", "", "", "", "", false, "未找到会话。");
            dir = s.EffectiveWorkingDir;
        }
        return InspectDirectoryGitDiff(dir);
    }

    public static MobileAgentGitDiffResult InspectDirectoryGitDiff(string workingDir)
    {
        if (string.IsNullOrWhiteSpace(workingDir) || !Directory.Exists(workingDir))
            return new(false, "", workingDir ?? "", "", "", "", false, "目录不存在。");
        var git = FindInPath("git.exe");
        if (string.IsNullOrWhiteSpace(git))
            return new(false, "", workingDir, "", "", "", false, "未检测到 git.exe。");

        var (okBranch, branchOut, _) = RunGitCapture(git, workingDir, "rev-parse --abbrev-ref HEAD");
        if (!okBranch)
            return new(false, "", workingDir, "", "", "", false, "当前目录不是 Git 仓库。");

        var (_, statusOut, _) = RunGitCapture(git, workingDir, "status --short");
        var (_, statOut, _) = RunGitCapture(git, workingDir, "diff --stat");
        var (_, diffUnstaged, _) = RunGitCapture(git, workingDir, "diff --no-color");
        var (_, diffStaged, _) = RunGitCapture(git, workingDir, "diff --cached --no-color");

        var combined = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(diffStaged))
        {
            combined.AppendLine("# === Staged Changes ===");
            combined.AppendLine(diffStaged.TrimEnd());
        }
        if (!string.IsNullOrWhiteSpace(diffUnstaged))
        {
            if (combined.Length > 0) combined.AppendLine();
            combined.AppendLine("# === Unstaged Changes ===");
            combined.AppendLine(diffUnstaged.TrimEnd());
        }

        const int maxDiffChars = 120_000;
        var diffStr = combined.ToString();
        bool trunc = diffStr.Length > maxDiffChars;
        if (trunc) diffStr = diffStr[..maxDiffChars] + "\n... (diff 已截断)";

        return new(true, branchOut.Trim(), workingDir, statusOut.TrimEnd(), statOut.TrimEnd(), diffStr, trunc, null);
    }

    private static (bool Ok, string StdOut, string StdErr) RunGitCapture(string gitExe, string workDir, string args)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = gitExe,
                Arguments = args,
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) return (false, "", "failed to spawn git");
            var so = proc.StandardOutput.ReadToEnd();
            var se = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(15000)) { try { proc.Kill(true); } catch { } return (false, so, "git timed out"); }
            return (proc.ExitCode == 0, so, se);
        }
        catch (Exception ex) { return (false, "", ex.Message); }
    }

    // ==================== Workspace Discovery ====================

    public static IReadOnlyList<string> DiscoverRecentWorkspaces(SwitcherSettings settings)
    {
        var list = new List<string>();
        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var full = Path.GetFullPath(dir.Trim()).TrimEnd('\\', '/');
                if (Directory.Exists(full) && !list.Contains(full, StringComparer.OrdinalIgnoreCase))
                    list.Add(full);
            }
            catch { }
        }

        if (settings.MobileRecentWorkspaces is not null)
            foreach (var w in settings.MobileRecentWorkspaces) TryAdd(w);
        TryAdd(settings.LastGeminiRelayWorkspace);

        try
        {
            foreach (var s in GeminiRelayService.DiscoverRecentAntigravitySessions(8))
                TryAdd(s.InferredWorkspace);
        }
        catch { }

        var reposDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");
        if (Directory.Exists(reposDir))
        {
            try
            {
                foreach (var d in Directory.EnumerateDirectories(reposDir).Take(10))
                    TryAdd(d);
            }
            catch { }
        }

        return list.Take(20).ToList();
    }

    // ==================== Logging, DTOs & Persistence ====================

    private void AppendLogLocked(MobileAgentSessionRecord session, string kind, string text, bool emit)
    {
        var entry = new MobileAgentLogEntry
        {
            Seq = Interlocked.Increment(ref _nextSeq),
            Kind = kind,
            Text = Truncate(text, MaxTextPerEntry),
            TimestampUtc = DateTime.UtcNow
        };
        session.Logs.Add(entry);
        if (session.Logs.Count > MaxLogEntriesPerSession)
            session.Logs.RemoveRange(0, session.Logs.Count - MaxLogEntriesPerSession);
        session.UpdatedUtc = entry.TimestampUtc;
        if (emit)
            StreamEventEmitted?.Invoke(this, new("agent_log", session.SessionId, entry, false, null));
    }

    private void AppendOrCoalesceLogLocked(MobileAgentSessionRecord session, string kind, string text, bool isDelta)
    {
        if (isDelta && session.Logs.Count > 0 && session.Logs[^1].Kind == kind && session.Logs[^1].Text.Length + text.Length <= MaxTextPerEntry)
        {
            var last = session.Logs[^1];
            last.Text += text;
            last.TimestampUtc = DateTime.UtcNow;
            session.UpdatedUtc = last.TimestampUtc;
            StreamEventEmitted?.Invoke(this, new("agent_log", session.SessionId, last, true, null));
            return;
        }
        AppendLogLocked(session, kind, text, emit: true);
    }

    private void EmitSessionSnapshot(MobileAgentSessionRecord session, bool isFinished = false)
    {
        object snap;
        lock (_sync) snap = BuildSummaryDto(session);
        StreamEventEmitted?.Invoke(this, new(isFinished ? "agent_finished" : "agent_session", session.SessionId, null, false, snap));
    }

    private static object BuildSummaryDto(MobileAgentSessionRecord s) => new
    {
        sessionId = s.SessionId,
        title = s.Title,
        provider = ProviderId(s.Provider),
        providerLabel = ProviderDisplayName(s.Provider),
        workspacePath = s.WorkspacePath,
        effectiveWorkingDir = s.EffectiveWorkingDir,
        isWorktree = s.IsWorktree,
        worktreeBranch = s.WorktreeBranch,
        permissionMode = s.PermissionMode.ToString().ToLowerInvariant(),
        turboMode = s.TurboMode,
        model = s.Model,
        externalSessionId = s.ExternalSessionId,
        status = s.Status.ToString().ToLowerInvariant(),
        turnCount = s.TurnCount,
        lastExitCode = s.LastExitCode,
        lastSummary = s.LastSummary,
        lastDurationMs = s.LastDurationMs,
        lastFirstTokenMs = s.LastFirstTokenMs,
        logCount = s.Logs.Count,
        createdUtc = s.CreatedUtc.ToString("O"),
        updatedUtc = s.UpdatedUtc.ToString("O")
    };

    private static object BuildDetailDto(MobileAgentSessionRecord s, long afterSeq = 0) => new
    {
        sessionId = s.SessionId,
        title = s.Title,
        provider = ProviderId(s.Provider),
        providerLabel = ProviderDisplayName(s.Provider),
        workspacePath = s.WorkspacePath,
        effectiveWorkingDir = s.EffectiveWorkingDir,
        isWorktree = s.IsWorktree,
        worktreeBranch = s.WorktreeBranch,
        permissionMode = s.PermissionMode.ToString().ToLowerInvariant(),
        turboMode = s.TurboMode,
        model = s.Model,
        externalSessionId = s.ExternalSessionId,
        status = s.Status.ToString().ToLowerInvariant(),
        turnCount = s.TurnCount,
        lastExitCode = s.LastExitCode,
        lastSummary = s.LastSummary,
        lastDurationMs = s.LastDurationMs,
        lastFirstTokenMs = s.LastFirstTokenMs,
        createdUtc = s.CreatedUtc.ToString("O"),
        updatedUtc = s.UpdatedUtc.ToString("O"),
        logs = (afterSeq > 0 ? s.Logs.Where(l => l.Seq >= afterSeq) : s.Logs)
            .Select(l => new { seq = l.Seq, kind = l.Kind, text = l.Text, timestampUtc = l.TimestampUtc.ToString("O") })
            .ToList()
    };

    private string GetSessionsStorePath() => Path.Combine(SwitcherSettings.GetAppDataRoot(_appDataOverride), "mobile-sessions.json");

    private void LoadPersistedSessions()
    {
        try
        {
            var path = GetSessionsStorePath();
            if (!File.Exists(path)) return;
            var loaded = JsonSerializer.Deserialize<List<MobileAgentSessionRecord>>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
            if (loaded is null) return;
            lock (_sync)
            {
                foreach (var s in loaded)
                {
                    if (string.IsNullOrWhiteSpace(s.SessionId)) continue;
                    if (s.Status == MobileAgentSessionStatus.Running) s.Status = MobileAgentSessionStatus.Stopped;
                    s.Logs ??= [];
                    foreach (var l in s.Logs) if (l.Seq > _nextSeq) _nextSeq = l.Seq;
                    _sessions[s.SessionId] = s;
                }
            }
        }
        catch { }
    }

    private void SavePersistedSessionsLocked()
    {
        try
        {
            var list = _sessions.Values.OrderByDescending(s => s.UpdatedUtc).Take(40).ToList();
            AtomicIo.WriteText(GetSessionsStorePath(), JsonSerializer.Serialize(list, JsonRead.Indented));
        }
        catch { }
    }

    private static string BuildSummaryText(string text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var clean = Regex.Replace(text.Trim(), @"\s+", " ");
        return clean.Length > 140 ? clean[..140] + "…" : clean;
    }

    private static string StripAnsi(string s) => string.IsNullOrEmpty(s) ? string.Empty : AnsiEscapeRx.Replace(s, string.Empty);
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "\n...(已截断)";
    private static string QuoteArg(string a) => $"\"{a.Replace("\"", "\\\"")}\"";

    private static string? FirstExisting(params string?[] candidates)
    {
        foreach (var c in candidates)
            if (!string.IsNullOrWhiteSpace(c) && File.Exists(c)) return c;
        return null;
    }

    private static string? FindInPath(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cand = Path.Combine(dir.Trim().Trim('"'), fileName);
                if (File.Exists(cand)) return cand;
            }
            catch { }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var kv in _runningCts) { try { kv.Value.Cancel(); kv.Value.Dispose(); } catch { } }
        _runningCts.Clear();
        foreach (var kv in _runningProcs) { try { if (!kv.Value.HasExited) kv.Value.Kill(true); kv.Value.Dispose(); } catch { } }
        _runningProcs.Clear();
    }
}
