using System.Globalization;
using System.Text.Json;

namespace FtcSwitcher.Agents;

internal enum SupportedAgentKind
{
    Codex = 0,
    Claude = 1,
    Antigravity = 2
}

internal readonly record struct AgentNormalizedEvent(
    CompanionTaskEvent Event,
    int? SourcePid = null,
    bool IsSingleToolCompletion = false,
    bool IsDisconnectOrTimeout = false,
    string? RawEventKind = null);

internal sealed record OptInHookSnippet(
    SupportedAgentKind AgentKind,
    string TargetConfigHint,
    string Format,
    string Snippet,
    string Instructions,
    bool ModifiesUserFiles);

internal interface IAgentEventNormalizer
{
    SupportedAgentKind AgentKind { get; }
    string CanonicalToolId { get; }
    IReadOnlyList<AgentNormalizedEvent> Normalize(string json, DateTime observedUtc, Func<long>? nextSeq = null);
    IReadOnlyList<AgentNormalizedEvent> NormalizeElement(JsonElement root, DateTime observedUtc, Func<long>? nextSeq = null);
}

/// <summary>
/// Registry and read-only entry point for native Hook / OTLP / CLI event normalization across
/// <c>codex</c>, <c>claude</c>, and <c>antigravity</c> (00 §5.2, 06 P-06 / T-01).
/// Reuses <see cref="LocalOtlpEventReceiver"/> parsing semantics while enforcing leaf-only workspace
/// aliases, secret/path redaction, default <c>ExpiresAtUtc</c>, and strict zero-false-completion rules.
/// Never modifies any user agent configuration file or global rules file.
/// </summary>
internal static class AgentHookNormalizers
{
    public static IAgentEventNormalizer Codex { get; } = new CodexEventNormalizer();
    public static IAgentEventNormalizer Claude { get; } = new ClaudeEventNormalizer();
    public static IAgentEventNormalizer Antigravity { get; } = new AntigravityEventNormalizer();

    public static IAgentEventNormalizer GetNormalizer(SupportedAgentKind kind) => kind switch
    {
        SupportedAgentKind.Codex => Codex,
        SupportedAgentKind.Claude => Claude,
        SupportedAgentKind.Antigravity => Antigravity,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "不支持的代理类型。")
    };

    public static bool TryGetNormalizer(string? toolOrAlias, out IAgentEventNormalizer normalizer)
    {
        var canonical = AgentPrivacySanitizer.NormalizeToolId(toolOrAlias, string.Empty);
        switch (canonical)
        {
            case "codex":
                normalizer = Codex;
                return true;
            case "claude":
                normalizer = Claude;
                return true;
            case "antigravity":
                normalizer = Antigravity;
                return true;
            default:
                normalizer = Codex;
                return false;
        }
    }

    public static IReadOnlyList<AgentNormalizedEvent> Normalize(
        SupportedAgentKind kind,
        string json,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        return GetNormalizer(kind).Normalize(json, observedUtc, nextSeq);
    }

    public static IReadOnlyList<AgentNormalizedEvent> NormalizeAuto(
        string json,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<AgentNormalizedEvent>();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var detected = DetectAgentKind(root);
        if (detected.HasValue)
            return GetNormalizer(detected.Value).NormalizeElement(root, observedUtc, nextSeq);

        // Fallback: reuse LocalOtlpEventReceiver and apply the same privacy + strict status hardening.
        var raw = LocalOtlpEventReceiver.ParseJsonElement(root, observedUtc, nextSeq);
        var list = new List<AgentNormalizedEvent>(raw.Count);
        foreach (var ev in raw)
        {
            var tool = AgentPrivacySanitizer.NormalizeToolId(ev.Tool, "hook");
            if (TryGetNormalizer(tool, out var matched))
                tool = matched.CanonicalToolId;
            list.Add(new AgentNormalizedEvent(
                Event: HardenFallbackEvent(ev, tool),
                SourcePid: root.ValueKind == JsonValueKind.Object ? TryExtractPid(root) : null,
                IsSingleToolCompletion: false,
                IsDisconnectOrTimeout: false,
                RawEventKind: null));
        }
        return list;
    }

    public static (int Parsed, int Ingested, IReadOnlyList<AgentNormalizedEvent> Events) IngestIntoAggregator(
        CompanionEventAggregator aggregator,
        SupportedAgentKind kind,
        string json,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        ArgumentNullException.ThrowIfNull(aggregator);
        var events = Normalize(kind, json, observedUtc, nextSeq);
        int ingested = 0;
        for (int i = 0; i < events.Count; i++)
        {
            var ev = events[i].Event;
            if (aggregator.Ingest(in ev))
                ingested++;
        }
        return (events.Count, ingested, events);
    }

    /// <summary>
    /// Generates a read-only, opt-in configuration snippet for the user to copy manually.
    /// Strictly binds <c>127.0.0.1</c> and NEVER writes or modifies any user file.
    /// </summary>
    public static OptInHookSnippet GenerateOptInHookSnippet(
        SupportedAgentKind agentKind,
        int loopbackPort = LocalOtlpEventReceiver.DefaultPort)
    {
        int port = loopbackPort is >= 1024 and <= 65535
            ? loopbackPort
            : LocalOtlpEventReceiver.DefaultPort;

        return agentKind switch
        {
            SupportedAgentKind.Codex => new OptInHookSnippet(
                AgentKind: SupportedAgentKind.Codex,
                TargetConfigHint: "~/.codex/config.toml (手动添加，FTC Switcher 不会自动写入)",
                Format: "toml",
                Snippet: string.Join(Environment.NewLine,
                    "# 仅本机回环 127.0.0.1；请按需手动复制到 ~/.codex/config.toml",
                    "# 或通过环境变量启用 OTLP/HTTP JSON：",
                    $"#   OTEL_EXPORTER_OTLP_PROTOCOL=http/json",
                    $"#   OTEL_EXPORTER_OTLP_TRACES_ENDPOINT=http://127.0.0.1:{port}/v1/traces",
                    "[otel]",
                    "exporter = \"otlp-http\"",
                    $"endpoint = \"http://127.0.0.1:{port}/v1/traces\""),
                Instructions: "1. 在 FTC Switcher 中手动开启本地 OTLP/Hook 回环接收器（默认关闭）。2. 将上述片段手动复制到 ~/.codex/config.toml 或在终端中设置 OTLP 环境变量。3. FTC Switcher 绝不自动修改你的代理配置或 AGENTS.md。",
                ModifiesUserFiles: false),

            SupportedAgentKind.Claude => new OptInHookSnippet(
                AgentKind: SupportedAgentKind.Claude,
                TargetConfigHint: "~/.claude/settings.json (手动添加，FTC Switcher 不会自动写入)",
                Format: "json",
                Snippet: string.Join(Environment.NewLine,
                    "{",
                    "  \"hooks\": {",
                    $"    \"PermissionRequest\": [{{ \"type\": \"http\", \"url\": \"http://127.0.0.1:{port}/hooks\" }}],",
                    $"    \"PreToolUse\": [{{ \"type\": \"http\", \"url\": \"http://127.0.0.1:{port}/hooks\" }}],",
                    $"    \"PostToolUse\": [{{ \"type\": \"http\", \"url\": \"http://127.0.0.1:{port}/hooks\" }}],",
                    $"    \"PostToolUseFailure\": [{{ \"type\": \"http\", \"url\": \"http://127.0.0.1:{port}/hooks\" }}],",
                    $"    \"Notification\": [{{ \"type\": \"http\", \"url\": \"http://127.0.0.1:{port}/hooks\" }}],",
                    $"    \"Stop\": [{{ \"type\": \"http\", \"url\": \"http://127.0.0.1:{port}/hooks\" }}]",
                    "  }",
                    "}"),
                Instructions: "1. 在 FTC Switcher 中手动开启本地回环接收器（默认关闭）。2. 按需将 hooks 字段手动合并到 ~/.claude/settings.json（不会覆盖既有配置）。3. 接收器严格只读，不会代你批准任何权限请求。",
                ModifiesUserFiles: false),

            SupportedAgentKind.Antigravity => new OptInHookSnippet(
                AgentKind: SupportedAgentKind.Antigravity,
                TargetConfigHint: "会话环境变量 / 本地 Hook 设置 (手动添加，FTC Switcher 不会自动写入)",
                Format: "env",
                Snippet: string.Join(Environment.NewLine,
                    "# 仅本机回环 127.0.0.1；请按需在启动会话前手动设置",
                    "OTEL_EXPORTER_OTLP_PROTOCOL=http/json",
                    $"OTEL_EXPORTER_OTLP_TRACES_ENDPOINT=http://127.0.0.1:{port}/v1/traces",
                    $"FTC_COMPANION_HOOK_URL=http://127.0.0.1:{port}/hooks"),
                Instructions: "1. 在 FTC Switcher 中手动开启本地回环接收器（默认关闭）。2. 将上述环境变量手动配置到 Antigravity / agy 启动环境或本地 Hook 目标。3. FTC Switcher 绝不自动修改 ~/.gemini/GEMINI.md 或代理配置。",
                ModifiesUserFiles: false),

            _ => throw new ArgumentOutOfRangeException(nameof(agentKind), agentKind, "不支持的代理类型。")
        };
    }

    internal static SupportedAgentKind? DetectAgentKind(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("resourceSpans", out var rsArr) && rsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var rs in rsArr.EnumerateArray())
            {
                if (rs.ValueKind != JsonValueKind.Object) continue;
                var attrs = ReadOtlpAttrMap(rs.TryGetProperty("resource", out var res) ? res : default);
                if (TryGetOtlpAttr(attrs, "service.name", "agent.name", "agent.tool") is { } svc)
                {
                    if (TryMatchKind(svc) is { } k) return k;
                }
            }
            return null;
        }

        string? hint = TryGetFirstString(root, "tool", "agent", "source", "client", "service", "service_name");
        if (TryMatchKind(hint) is { } direct)
            return direct;

        if (root.TryGetProperty("hook_event_name", out _))
            return SupportedAgentKind.Claude;

        string? type = TryGetFirstString(root, "type", "event", "event_type");
        if (!string.IsNullOrWhiteSpace(type))
        {
            var lower = type.ToLowerInvariant();
            if (lower.StartsWith("thread.", StringComparison.Ordinal)
                || lower.StartsWith("turn.", StringComparison.Ordinal)
                || lower.StartsWith("item.", StringComparison.Ordinal)
                || lower is "agent-turn-complete" or "turn-ended" or "exec_approval_request" or "apply_patch_approval_request" or "exec_command_begin" or "exec_command_end")
            {
                return SupportedAgentKind.Codex;
            }
            if (lower.StartsWith("cascade_run_status_", StringComparison.Ordinal)
                || lower is "user_input" or "planner_response" or "waiting_for_user")
            {
                return SupportedAgentKind.Antigravity;
            }
        }

        if (root.TryGetProperty("thread-id", out _) || root.TryGetProperty("thread_id", out _))
            return SupportedAgentKind.Codex;

        if (root.TryGetProperty("conversationId", out _) || root.TryGetProperty("conversation_id", out _))
            return SupportedAgentKind.Antigravity;

        return null;
    }

    private static SupportedAgentKind? TryMatchKind(string? raw)
    {
        return AgentPrivacySanitizer.NormalizeToolId(raw, string.Empty) switch
        {
            "codex" => SupportedAgentKind.Codex,
            "claude" => SupportedAgentKind.Claude,
            "antigravity" => SupportedAgentKind.Antigravity,
            _ => null
        };
    }

    private static CompanionTaskEvent HardenFallbackEvent(CompanionTaskEvent ev, string tool)
    {
        var safeWs = AgentPrivacySanitizer.ResolveWorkspaceAlias(ev.WorkspaceAlias, null);
        var safeToolName = AgentPrivacySanitizer.SanitizeToolName(ev.ToolName);
        var safeSummary = ev.Status == CompanionTaskStatus.Unknown
            ? (AgentPrivacySanitizer.SanitizeSummary(ev.Summary) is { } s && s.Contains(AcpProtocolAdapter.UnconfirmedStatusText, StringComparison.Ordinal)
                ? s
                : AcpProtocolAdapter.UnconfirmedStatusText)
            : AgentPrivacySanitizer.SanitizeSummary(ev.Summary);
        var expiresAt = ev.ExpiresAtUtc ?? AgentPrivacySanitizer.ComputeDefaultExpiry(ev.ObservedUtc, ev.Status);
        var proto = string.IsNullOrWhiteSpace(ev.SourceProtocol) ? "hook" : ev.SourceProtocol.Trim();

        return ev with
        {
            Tool = tool,
            WorkspaceAlias = safeWs,
            ToolName = safeToolName,
            Summary = safeSummary,
            ExpiresAtUtc = expiresAt,
            SourceProtocol = proto,
            TraceId = AgentPrivacySanitizer.SanitizeIdentifier(ev.TraceId, 64),
            SpanId = AgentPrivacySanitizer.SanitizeIdentifier(ev.SpanId, 32)
        };
    }

    internal abstract class AgentEventNormalizerBase : IAgentEventNormalizer
    {
        public abstract SupportedAgentKind AgentKind { get; }
        public abstract string CanonicalToolId { get; }
        protected abstract string DefaultHookProtocol { get; }
        protected abstract string DefaultCliProtocol { get; }

        public IReadOnlyList<AgentNormalizedEvent> Normalize(string json, DateTime observedUtc, Func<long>? nextSeq = null)
        {
            if (string.IsNullOrWhiteSpace(json))
                return Array.Empty<AgentNormalizedEvent>();

            using var doc = JsonDocument.Parse(json);
            return NormalizeElement(doc.RootElement, observedUtc, nextSeq);
        }

        public IReadOnlyList<AgentNormalizedEvent> NormalizeElement(JsonElement root, DateTime observedUtc, Func<long>? nextSeq = null)
        {
            long localSeq = 0;
            Func<long> seqProvider = nextSeq ?? (() => ++localSeq);

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("resourceSpans", out _))
                return NormalizeOtlpTraces(root, observedUtc, seqProvider);

            var results = new List<AgentNormalizedEvent>();
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && TryNormalizeSingle(item, observedUtc, seqProvider, out var ev))
                        results.Add(ev);
                }
                return results;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("events", out var eventsArr) && eventsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in eventsArr.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object && TryNormalizeSingle(item, observedUtc, seqProvider, out var ev))
                            results.Add(ev);
                    }
                    return results;
                }

                if (TryNormalizeSingle(root, observedUtc, seqProvider, out var single))
                    results.Add(single);
            }

            return results;
        }

        protected IReadOnlyList<AgentNormalizedEvent> NormalizeOtlpTraces(
            JsonElement root,
            DateTime observedUtc,
            Func<long> seqProvider)
        {
            // Reuse LocalOtlpEventReceiver.ParseOtlpTracesPayload directly for OTLP envelope semantics.
            var baseEvents = LocalOtlpEventReceiver.ParseOtlpTracesPayload(root, observedUtc, seqProvider);
            var spanMeta = ExtractOtlpSpanMetadata(root);
            var results = new List<AgentNormalizedEvent>(baseEvents.Count);

            for (int i = 0; i < baseEvents.Count; i++)
            {
                var ev = baseEvents[i];
                var meta = i < spanMeta.Count ? spanMeta[i] : default;

                bool isSingleTool = meta.IsToolSpan;
                var status = ev.Status;
                bool isSingleToolCompletion = false;
                bool isDisconnect = false;

                if (isSingleTool && status == CompanionTaskStatus.Succeeded)
                {
                    // Single tool completion span MUST NOT report Succeeded (00 §5.2).
                    status = CompanionTaskStatus.Running;
                    isSingleToolCompletion = true;
                }

                if (meta.IsDisconnectOrCancel && status != CompanionTaskStatus.Failed)
                {
                    status = CompanionTaskStatus.Unknown;
                    isDisconnect = true;
                }

                var safeWs = AgentPrivacySanitizer.ResolveWorkspaceAlias(ev.WorkspaceAlias, meta.RawPath);
                var safeToolName = AgentPrivacySanitizer.SanitizeToolName(ev.ToolName);
                var summary = BuildSafeStatusSummary(status, safeToolName, isSingleToolCompletion, isDisconnect, explicitSafeHint: null);
                var expiresAt = ev.ExpiresAtUtc ?? AgentPrivacySanitizer.ComputeDefaultExpiry(ev.ObservedUtc, status);
                var proto = string.IsNullOrWhiteSpace(ev.SourceProtocol) ? "otlp/http-json" : ev.SourceProtocol.Trim();
                var confidence = status == CompanionTaskStatus.Unknown && !isDisconnect
                    ? CompanionEventConfidence.Heuristic
                    : ev.Confidence;

                var hardened = ev with
                {
                    Tool = CanonicalToolId,
                    WorkspaceAlias = safeWs,
                    Status = status,
                    Confidence = confidence,
                    ExpiresAtUtc = expiresAt,
                    Summary = summary,
                    SourceProtocol = proto,
                    ToolName = safeToolName,
                    TraceId = AgentPrivacySanitizer.SanitizeIdentifier(ev.TraceId, 64),
                    SpanId = AgentPrivacySanitizer.SanitizeIdentifier(ev.SpanId, 32)
                };

                results.Add(new AgentNormalizedEvent(
                    Event: hardened,
                    SourcePid: meta.Pid,
                    IsSingleToolCompletion: isSingleToolCompletion,
                    IsDisconnectOrTimeout: isDisconnect,
                    RawEventKind: meta.SpanName));
            }

            return results;
        }

        protected abstract bool TryNormalizeSingle(
            JsonElement obj,
            DateTime observedUtc,
            Func<long> seqProvider,
            out AgentNormalizedEvent normalized);

        protected CompanionTaskEvent BuildEvent(
            JsonElement obj,
            string? sessionId,
            string? turnId,
            string? toolName,
            string? traceId,
            string? spanId,
            string? sourceProtocol,
            CompanionTaskStatus status,
            CompanionEventConfidence confidence,
            DateTime observedUtc,
            Func<long> seqProvider,
            bool isSingleToolCompletion,
            bool isDisconnectOrTimeout,
            string? explicitSafeHint = null,
            JsonElement envelope = default)
        {
            if (string.IsNullOrWhiteSpace(traceId) || string.IsNullOrWhiteSpace(spanId))
            {
                var (tpTrace, tpSpan) = AcpProtocolAdapter.ParseTraceParent(
                    TryGetFirstString(obj, "traceparent", "trace_parent")
                    ?? TryGetFirstString(envelope, "traceparent", "trace_parent"));
                traceId ??= tpTrace;
                spanId ??= tpSpan;
            }

            var safeTrace = AgentPrivacySanitizer.SanitizeIdentifier(traceId, 64);
            var safeSpan = AgentPrivacySanitizer.SanitizeIdentifier(spanId, 32);
            var safeSession = AgentPrivacySanitizer.SanitizeIdentifier(sessionId) ?? safeTrace ?? "default";
            var safeTurn = AgentPrivacySanitizer.SanitizeIdentifier(turnId) ?? safeSpan ?? "turn-1";
            var safeToolName = AgentPrivacySanitizer.SanitizeToolName(toolName);
            var safeWs = AgentPrivacySanitizer.ResolveWorkspaceAlias(
                TryGetFirstString(obj, "workspaceAlias", "workspace_alias", "workspace", "project", "repo")
                    ?? TryGetFirstString(envelope, "workspaceAlias", "workspace_alias", "workspace", "project", "repo"),
                TryGetFirstString(obj, "cwd", "workspacePath", "workspace_path", "working_directory", "project_dir", "workdir")
                    ?? TryGetFirstString(envelope, "cwd", "workspacePath", "workspace_path", "working_directory", "project_dir", "workdir"));

            var obs = TryParseTimestamp(
                    TryGetFirstString(obj, "observedUtc", "timestamp", "observed_at", "created_at")
                    ?? TryGetFirstString(envelope, "observedUtc", "timestamp", "observed_at", "created_at"))
                ?? observedUtc;

            long seq = TryGetInt64(obj, "seq", "sequence")
                ?? TryGetInt64(envelope, "seq", "sequence")
                ?? seqProvider();
            if (seq <= 0) seq = seqProvider();

            var confidenceRaw = TryGetFirstString(obj, "confidence") ?? TryGetFirstString(envelope, "confidence");
            var finalConfidence = string.Equals(confidenceRaw, "heuristic", StringComparison.OrdinalIgnoreCase)
                ? CompanionEventConfidence.Heuristic
                : confidence;

            DateTime expiresAt = TryParseTimestamp(
                    TryGetFirstString(obj, "expiresAtUtc", "expires_at")
                    ?? TryGetFirstString(envelope, "expiresAtUtc", "expires_at"))
                ?? ((TryGetInt64(obj, "ttlSeconds", "ttl_seconds") ?? TryGetInt64(envelope, "ttlSeconds", "ttl_seconds")) is long ttl && ttl > 0
                    ? obs.AddSeconds(Math.Clamp(ttl, 1, 3600))
                    : AgentPrivacySanitizer.ComputeDefaultExpiry(obs, status));

            var summary = BuildSafeStatusSummary(status, safeToolName, isSingleToolCompletion, isDisconnectOrTimeout, explicitSafeHint);
            var proto = string.IsNullOrWhiteSpace(sourceProtocol) ? DefaultHookProtocol : sourceProtocol.Trim();

            return new CompanionTaskEvent(
                Tool: CanonicalToolId,
                WorkspaceAlias: safeWs,
                SessionId: safeSession,
                TurnId: safeTurn,
                Seq: seq,
                Status: status,
                Confidence: finalConfidence,
                ObservedUtc: obs,
                ExpiresAtUtc: expiresAt,
                Summary: summary,
                SourceProtocol: proto,
                ToolName: safeToolName,
                TraceId: safeTrace,
                SpanId: safeSpan);
        }

        protected string BuildSafeStatusSummary(
            CompanionTaskStatus status,
            string? safeToolName,
            bool isSingleToolCompletion,
            bool isDisconnectOrTimeout,
            string? explicitSafeHint)
        {
            string? sanitizedHint = AgentPrivacySanitizer.SanitizeSummary(explicitSafeHint, 64);
            string baseText = status switch
            {
                CompanionTaskStatus.AwaitingApproval => safeToolName is not null
                    ? $"等待确认：{safeToolName}"
                    : (sanitizedHint is not null ? $"等待确认：{sanitizedHint}" : "等待确认"),
                CompanionTaskStatus.Failed => safeToolName is not null
                    ? $"工具失败：{safeToolName}"
                    : "任务失败",
                CompanionTaskStatus.Succeeded => "任务已完成",
                CompanionTaskStatus.Idle => "会话空闲",
                CompanionTaskStatus.Unknown => isDisconnectOrTimeout
                    ? $"{AcpProtocolAdapter.UnconfirmedStatusText}：连接中断或超时"
                    : (sanitizedHint is not null
                        ? $"{AcpProtocolAdapter.UnconfirmedStatusText}：{sanitizedHint}"
                        : AcpProtocolAdapter.UnconfirmedStatusText),
                _ => isSingleToolCompletion
                    ? (safeToolName is not null ? $"工具完成（继续）：{safeToolName}" : "工具完成（继续）")
                    : (safeToolName is not null ? $"执行工具：{safeToolName}" : "任务运行中")
            };

            return AgentPrivacySanitizer.SanitizeSummary(baseText) ?? AcpProtocolAdapter.UnconfirmedStatusText;
        }
    }

    private sealed class CodexEventNormalizer : AgentEventNormalizerBase
    {
        public override SupportedAgentKind AgentKind => SupportedAgentKind.Codex;
        public override string CanonicalToolId => "codex";
        protected override string DefaultHookProtocol => "codex/hook-json";
        protected override string DefaultCliProtocol => "codex/cli-jsonl";

        protected override bool TryNormalizeSingle(
            JsonElement obj,
            DateTime observedUtc,
            Func<long> seqProvider,
            out AgentNormalizedEvent normalized)
        {
            normalized = default;

            // Unwrap nested payload wrapper if present (e.g. rollout/event_msg).
            JsonElement payload = obj.TryGetProperty("payload", out var pEl) && pEl.ValueKind == JsonValueKind.Object
                ? pEl
                : obj;
            JsonElement item = payload.TryGetProperty("item", out var iEl) && iEl.ValueKind == JsonValueKind.Object
                ? iEl
                : default;

            string? rawType = TryGetFirstString(payload, "type", "event", "event_type", "hook_event_name")
                ?? TryGetFirstString(obj, "type", "event", "event_type");
            string normType = AgentPrivacySanitizer.NormalizeAlphaNum(rawType);
            string? itemType = TryGetFirstString(item, "type");
            string? itemStatus = TryGetFirstString(item, "status");
            string? explicitStatus = TryGetFirstString(payload, "status", "state")
                ?? TryGetFirstString(obj, "status", "state")
                ?? itemStatus;
            string? reason = TryGetFirstString(payload, "reason", "stop_reason", "stopReason")
                ?? TryGetFirstString(obj, "reason", "stop_reason");

            bool hasError =
                HasErrorIndicator(payload)
                || HasErrorIndicator(obj)
                || (item.ValueKind == JsonValueKind.Object && HasErrorIndicator(item))
                || (TryGetInt64(item, "exit_code", "exitCode") is long itemExit && itemExit != 0);

            string? toolName =
                TryGetFirstString(item, "tool", "tool_name", "name", "type")
                ?? TryGetFirstString(payload, "tool_name", "toolName", "name", "call_name")
                ?? itemType;

            string? sessionId =
                TryGetFirstString(payload, "thread-id", "thread_id", "threadId", "session_id", "sessionId", "conversation_id")
                ?? TryGetFirstString(obj, "thread-id", "thread_id", "threadId", "session_id", "sessionId");

            string? turnId =
                TryGetFirstString(payload, "turn-id", "turn_id", "turnId", "request_id", "requestId")
                ?? TryGetFirstString(obj, "turn-id", "turn_id", "turnId");

            string? traceId = TryGetFirstString(payload, "traceId", "trace_id") ?? TryGetFirstString(obj, "traceId", "trace_id");
            string? spanId = TryGetFirstString(payload, "spanId", "span_id") ?? TryGetFirstString(obj, "spanId", "span_id");

            bool isCliEvent = rawType is not null && (rawType.Contains('.', StringComparison.Ordinal) || normType.StartsWith("execcommand", StringComparison.Ordinal) || normType.StartsWith("mcptoolcall", StringComparison.Ordinal));
            string? sourceProtocol = TryGetFirstString(payload, "sourceProtocol", "source_protocol", "protocol")
                ?? TryGetFirstString(obj, "sourceProtocol", "source_protocol", "protocol")
                ?? (isCliEvent ? DefaultCliProtocol : DefaultHookProtocol);

            var (status, confidence, isSingleToolCompletion, isDisconnect, hint) = MapCodexStatus(normType, explicitStatus, reason, hasError);

            // Never pass item.command, item.aggregated_output, or last-assistant-message into Summary.
            var ev = BuildEvent(
                obj: payload,
                sessionId: sessionId,
                turnId: turnId,
                toolName: toolName,
                traceId: traceId,
                spanId: spanId,
                sourceProtocol: sourceProtocol,
                status: status,
                confidence: confidence,
                observedUtc: observedUtc,
                seqProvider: seqProvider,
                isSingleToolCompletion: isSingleToolCompletion,
                isDisconnectOrTimeout: isDisconnect,
                explicitSafeHint: hint,
                envelope: obj);

            normalized = new AgentNormalizedEvent(
                Event: ev,
                SourcePid: TryExtractPid(payload) ?? TryExtractPid(obj),
                IsSingleToolCompletion: isSingleToolCompletion,
                IsDisconnectOrTimeout: isDisconnect,
                RawEventKind: rawType);
            return true;
        }

        private static (CompanionTaskStatus Status, CompanionEventConfidence Confidence, bool SingleToolDone, bool Disconnect, string? Hint) MapCodexStatus(
            string normType,
            string? explicitStatus,
            string? reason,
            bool hasError)
        {
            var normStatus = AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus);
            var normReason = AgentPrivacySanitizer.NormalizeAlphaNum(reason);

            if (normType is "streamerror" or "disconnected" or "connectionlost" or "reconnecting" or "timeout"
                || normStatus is "disconnected" or "timeout"
                || normReason is "disconnected" or "timeout")
            {
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, true, "连接中断或超时");
            }

            if (hasError || normType is "turnfailed" or "taskfailed" or "error" or "toolerror" or "toolfailure" or "failed"
                || normStatus is "failed" or "error" or "failure")
            {
                return (CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "execapprovalrequest" or "applypatchapprovalrequest" or "approvalrequest" or "requestapproval" or "permissionrequest" or "requestuserinput" or "awaitingapproval"
                || normStatus is "awaitingapproval" or "needsapproval" or "permissionrequest")
            {
                return (CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "turnaborted" or "turncancelled" or "turncanceled" or "threadclosed" or "cancelled" or "canceled" or "aborted"
                || IsNonSuccessReason(normReason)
                || normStatus is "cancelled" or "canceled" or "aborted" or "interrupted")
            {
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, false, "已取消或中止");
            }

            if (normType is "idle" or "sessionend" or "sessionended" || normStatus is "idle")
            {
                return (CompanionTaskStatus.Idle, CompanionEventConfidence.Explicit, false, false, null);
            }

            // Single tool / item completion NEVER counts as Succeeded (00 §5.2).
            if (normType is "itemcompleted" or "execcommandend" or "mcptoolcallend" or "patchapplyend" or "functioncalloutput" or "posttooluse" or "toolend" or "toolcompleted")
            {
                return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, true, false, null);
            }

            if (normType is "threadstarted" or "turnstarted" or "taskstarted" or "itemstarted" or "itemupdated"
                or "execcommandbegin" or "execcommandoutputdelta" or "mcptoolcallbegin" or "patchapplybegin"
                or "functioncall" or "pretooluse" or "toolstart" or "toolcall" or "running" or "agentmessage" or "agentreasoning")
            {
                return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "turncompleted" or "turnended" or "agentturncomplete" or "taskcomplete" or "taskcompleted" or "turnsucceeded" or "succeeded")
            {
                return (CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, false, false, null);
            }

            return normStatus switch
            {
                "running" or "inprogress" or "active" => (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, false, false, null),
                _ => (CompanionTaskStatus.Unknown, CompanionEventConfidence.Heuristic, false, false, "未知事件")
            };
        }
    }

    private sealed class ClaudeEventNormalizer : AgentEventNormalizerBase
    {
        public override SupportedAgentKind AgentKind => SupportedAgentKind.Claude;
        public override string CanonicalToolId => "claude";
        protected override string DefaultHookProtocol => "claude/hook-json";
        protected override string DefaultCliProtocol => "claude/cli-jsonl";

        protected override bool TryNormalizeSingle(
            JsonElement obj,
            DateTime observedUtc,
            Func<long> seqProvider,
            out AgentNormalizedEvent normalized)
        {
            normalized = default;

            string? hookEvent = TryGetFirstString(obj, "hook_event_name", "hookEventName");
            string? cliType = TryGetFirstString(obj, "type", "event", "event_type");
            string? rawType = hookEvent ?? cliType;
            string normType = AgentPrivacySanitizer.NormalizeAlphaNum(rawType);
            string? subtype = TryGetFirstString(obj, "subtype");
            string? notificationType = TryGetFirstString(obj, "notification_type", "notificationType");
            string? explicitStatus = TryGetFirstString(obj, "status", "state");
            string? reason = TryGetFirstString(obj, "reason", "stop_reason", "stopReason");
            bool hasError = HasErrorIndicator(obj);

            // Never pull tool_input / tool_response / transcript_path / result text into Summary.
            string? toolName = TryGetFirstString(obj, "tool_name", "toolName", "name");
            if (toolName is null && obj.TryGetProperty("tool_input", out var ti) && ti.ValueKind == JsonValueKind.Object)
                toolName = TryGetFirstString(ti, "name");

            string? sessionId = TryGetFirstString(obj, "session_id", "sessionId", "conversation_id");
            string? turnId = TryGetFirstString(obj, "turn_id", "turnId", "tool_use_id", "request_id", "uuid");
            string? traceId = TryGetFirstString(obj, "trace_id", "traceId");
            string? spanId = TryGetFirstString(obj, "span_id", "spanId");

            string? sourceProtocol = TryGetFirstString(obj, "sourceProtocol", "source_protocol", "protocol")
                ?? (hookEvent is not null ? DefaultHookProtocol : DefaultCliProtocol);

            var (status, confidence, isSingleToolCompletion, isDisconnect, hint) =
                MapClaudeStatus(normType, subtype, notificationType, explicitStatus, reason, hasError);

            var ev = BuildEvent(
                obj: obj,
                sessionId: sessionId,
                turnId: turnId,
                toolName: toolName,
                traceId: traceId,
                spanId: spanId,
                sourceProtocol: sourceProtocol,
                status: status,
                confidence: confidence,
                observedUtc: observedUtc,
                seqProvider: seqProvider,
                isSingleToolCompletion: isSingleToolCompletion,
                isDisconnectOrTimeout: isDisconnect,
                explicitSafeHint: hint,
                envelope: obj);

            normalized = new AgentNormalizedEvent(
                Event: ev,
                SourcePid: TryExtractPid(obj),
                IsSingleToolCompletion: isSingleToolCompletion,
                IsDisconnectOrTimeout: isDisconnect,
                RawEventKind: rawType);
            return true;
        }

        private static (CompanionTaskStatus Status, CompanionEventConfidence Confidence, bool SingleToolDone, bool Disconnect, string? Hint) MapClaudeStatus(
            string normType,
            string? subtype,
            string? notificationType,
            string? explicitStatus,
            string? reason,
            bool hasError)
        {
            var normSub = AgentPrivacySanitizer.NormalizeAlphaNum(subtype);
            var normNotif = AgentPrivacySanitizer.NormalizeAlphaNum(notificationType);
            var normStatus = AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus);
            var normReason = AgentPrivacySanitizer.NormalizeAlphaNum(reason);

            if (normType is "disconnected" or "timeout" or "connectionlost"
                || normStatus is "disconnected" or "timeout"
                || normReason is "disconnected" or "timeout")
            {
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, true, "连接中断或超时");
            }

            if (hasError || normType is "posttoolusefailure" or "toolfailure" or "toolerror" or "error" or "failed" or "taskfailed"
                || normStatus is "failed" or "error" or "failure"
                || normSub.StartsWith("error", StringComparison.Ordinal))
            {
                return (CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "permissionrequest" or "approvalrequest" or "awaitingapproval"
                || normStatus is "awaitingapproval" or "permissionrequest")
            {
                return (CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "notification")
            {
                if (normNotif is "permissionprompt" or "elicitationdialog" or "approvalrequired")
                    return (CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, false, false, null);
                if (normNotif is "idleprompt" or "idle")
                    return (CompanionTaskStatus.Idle, CompanionEventConfidence.Explicit, false, false, null);
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Heuristic, false, false, "通知待确认");
            }

            // Single tool / subagent completion MUST NOT mark the overall task Succeeded (00 §5.2).
            if (normType is "posttooluse" or "toolresult" or "toolend" or "toolcompleted" or "subagentstop")
            {
                return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, true, false, null);
            }

            if (normType is "pretooluse" or "tooluse" or "userpromptsubmit" or "sessionstart" or "precompact" or "compact" or "subagentstart" or "assistant" or "user" or "system")
            {
                return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "sessionend" or "idle" || normStatus is "idle")
            {
                return (CompanionTaskStatus.Idle, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (IsNonSuccessReason(normReason) || normType is "cancelled" or "canceled" || normStatus is "cancelled" or "canceled")
            {
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, false, "已取消或中止");
            }

            if (normType is "stop" or "taskcompleted" or "turncompleted" or "succeeded")
            {
                return (CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "result")
            {
                if (normSub is "success" or "succeeded" or "completed")
                    return (CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, false, false, null);
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, false, "结果未确认");
            }

            return normStatus switch
            {
                "running" or "inprogress" or "active" => (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, false, false, null),
                _ => (CompanionTaskStatus.Unknown, CompanionEventConfidence.Heuristic, false, false, "未知事件")
            };
        }
    }

    private sealed class AntigravityEventNormalizer : AgentEventNormalizerBase
    {
        public override SupportedAgentKind AgentKind => SupportedAgentKind.Antigravity;
        public override string CanonicalToolId => "antigravity";
        protected override string DefaultHookProtocol => "antigravity/hook-json";
        protected override string DefaultCliProtocol => "antigravity/cli-jsonl";

        protected override bool TryNormalizeSingle(
            JsonElement obj,
            DateTime observedUtc,
            Func<long> seqProvider,
            out AgentNormalizedEvent normalized)
        {
            normalized = default;

            string? rawType = TryGetFirstString(obj, "event", "event_type", "hook_event_name", "type");
            string? explicitStatus = TryGetFirstString(obj, "status", "runStatus", "run_status", "state");
            string? reason = TryGetFirstString(obj, "reason", "stop_reason", "stopReason");
            bool hasError = HasErrorIndicator(obj);

            string normType = AgentPrivacySanitizer.NormalizeAlphaNum(rawType);
            string normStatus = AgentPrivacySanitizer.NormalizeAlphaNum(explicitStatus);

            // Never pull content / response / commandLine / diff / prompt into Summary.
            string? toolName = TryGetFirstString(obj, "toolName", "tool_name", "functionName", "function_name");
            if (toolName is null && obj.TryGetProperty("toolCall", out var tc) && tc.ValueKind == JsonValueKind.Object)
                toolName = TryGetFirstString(tc, "name", "toolName", "tool_name");

            string? sessionId = TryGetFirstString(obj, "conversationId", "conversation_id", "cascadeId", "cascade_id", "sessionId", "session_id");
            string? turnId = TryGetFirstString(obj, "turnId", "turn_id", "stepId", "step_id", "requestId", "request_id");
            string? traceId = TryGetFirstString(obj, "traceId", "trace_id");
            string? spanId = TryGetFirstString(obj, "spanId", "span_id");

            bool isCli = rawType is not null && rawType.All(c => char.IsUpper(c) || c == '_' || char.IsDigit(c));
            string? sourceProtocol = TryGetFirstString(obj, "sourceProtocol", "source_protocol", "protocol")
                ?? (isCli ? DefaultCliProtocol : DefaultHookProtocol);

            var (status, confidence, isSingleToolCompletion, isDisconnect, hint) =
                MapAntigravityStatus(normType, normStatus, reason, hasError);

            var ev = BuildEvent(
                obj: obj,
                sessionId: sessionId,
                turnId: turnId,
                toolName: toolName,
                traceId: traceId,
                spanId: spanId,
                sourceProtocol: sourceProtocol,
                status: status,
                confidence: confidence,
                observedUtc: observedUtc,
                seqProvider: seqProvider,
                isSingleToolCompletion: isSingleToolCompletion,
                isDisconnectOrTimeout: isDisconnect,
                explicitSafeHint: hint,
                envelope: obj);

            normalized = new AgentNormalizedEvent(
                Event: ev,
                SourcePid: TryExtractPid(obj),
                IsSingleToolCompletion: isSingleToolCompletion,
                IsDisconnectOrTimeout: isDisconnect,
                RawEventKind: rawType ?? explicitStatus);
            return true;
        }

        private static (CompanionTaskStatus Status, CompanionEventConfidence Confidence, bool SingleToolDone, bool Disconnect, string? Hint) MapAntigravityStatus(
            string normType,
            string normStatus,
            string? reason,
            bool hasError)
        {
            var normReason = AgentPrivacySanitizer.NormalizeAlphaNum(reason);

            if (normType is "disconnected" or "timeout" or "connectionlost"
                || normStatus is "disconnected" or "timeout"
                || normReason is "disconnected" or "timeout")
            {
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, true, "连接中断或超时");
            }

            if (hasError
                || normType is "error" or "failed" or "turnfailed" or "toolfailed" or "cascaderunstatusfailed" or "cascaderunstatuserror"
                || normStatus is "failed" or "error" or "cascaderunstatusfailed" or "cascaderunstatuserror")
            {
                return (CompanionTaskStatus.Failed, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "waitingforuser" or "approvalrequest" or "permissionrequest" or "commandapprovalrequired" or "awaitingapproval" or "cascaderunstatuswaitingforuser"
                || normStatus is "waitingforuser" or "awaitingapproval" or "permissionrequest" or "cascaderunstatuswaitingforuser")
            {
                return (CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "cancelled" or "canceled" or "aborted" or "cascaderunstatuscancelled" or "cascaderunstatuscanceled"
                || normStatus is "cancelled" or "canceled" or "aborted" or "cascaderunstatuscancelled" or "cascaderunstatuscanceled"
                || IsNonSuccessReason(normReason))
            {
                return (CompanionTaskStatus.Unknown, CompanionEventConfidence.Explicit, false, false, "已取消或中止");
            }

            if (normType is "idle" or "sessionend" or "sessionended" or "cascaderunstatusidle"
                || normStatus is "idle" or "cascaderunstatusidle")
            {
                return (CompanionTaskStatus.Idle, CompanionEventConfidence.Explicit, false, false, null);
            }

            // Single tool / step / planner response MUST NOT count as Succeeded (00 §5.2).
            if (normType is "toolresult" or "toolend" or "toolcompleted" or "posttooluse" or "stepcompleted")
            {
                return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, true, false, null);
            }

            if (normType is "userinput" or "plannerresponse" or "toolcall" or "tooluse" or "pretooluse" or "stepstarted" or "turnstarted" or "running" or "cascaderunstatusrunning")
            {
                return (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, false, false, null);
            }

            if (normType is "turncompleted" or "taskcompleted" or "runcompleted" or "cascaderunstatuscompleted" or "cascaderunstatusdone" or "succeeded"
                || normStatus is "cascaderunstatuscompleted" or "cascaderunstatusdone")
            {
                return (CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, false, false, null);
            }

            return normStatus switch
            {
                "running" or "inprogress" or "active" or "cascaderunstatusrunning" => (CompanionTaskStatus.Running, CompanionEventConfidence.Explicit, false, false, null),
                "completed" or "succeeded" or "done" when normType.Length == 0 => (CompanionTaskStatus.Succeeded, CompanionEventConfidence.Explicit, false, false, null),
                _ => (CompanionTaskStatus.Unknown, CompanionEventConfidence.Heuristic, false, false, "未知事件")
            };
        }
    }

    private readonly record struct OtlpSpanMeta(int? Pid, bool IsToolSpan, bool IsDisconnectOrCancel, string? RawPath, string? SpanName);

    private static List<OtlpSpanMeta> ExtractOtlpSpanMetadata(JsonElement root)
    {
        var list = new List<OtlpSpanMeta>();
        if (!root.TryGetProperty("resourceSpans", out var rsArr) || rsArr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var rs in rsArr.EnumerateArray())
        {
            if (rs.ValueKind != JsonValueKind.Object) continue;
            var resAttrs = ReadOtlpAttrMap(rs.TryGetProperty("resource", out var resEl) ? resEl : default);
            int? resPid = TryParsePositiveInt(TryGetOtlpAttr(resAttrs, "process.pid", "process.parent_pid"));
            string? resPath = TryGetOtlpAttr(resAttrs, "workspace.path", "cwd");

            if (!rs.TryGetProperty("scopeSpans", out var ssArr) || ssArr.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var ss in ssArr.EnumerateArray())
            {
                if (ss.ValueKind != JsonValueKind.Object) continue;
                if (!ss.TryGetProperty("spans", out var spansArr) || spansArr.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var span in spansArr.EnumerateArray())
                {
                    if (span.ValueKind != JsonValueKind.Object) continue;
                    var spanAttrs = ReadOtlpAttrMap(span);
                    var spanName = TryGetFirstString(span, "name");
                    var normSpan = AgentPrivacySanitizer.NormalizeAlphaNum(spanName);

                    bool isTurnSpan = string.Equals(TryGetOtlpAttr(spanAttrs, "turn.completed"), "true", StringComparison.OrdinalIgnoreCase)
                        || normSpan is "agentturn" or "taskcomplete" or "taskcompleted" or "turncomplete" or "turncompleted";
                    bool isToolSpan = !isTurnSpan && (
                        !string.IsNullOrWhiteSpace(TryGetOtlpAttr(spanAttrs, "gen_ai.tool.name", "tool.name", "mcp.tool.name"))
                        || normSpan.StartsWith("tool", StringComparison.Ordinal)
                        || normSpan is "executetool" or "genaitool");

                    var stopReason = AgentPrivacySanitizer.NormalizeAlphaNum(TryGetOtlpAttr(spanAttrs, "stop.reason", "reason", "gen_ai.response.finish_reasons"));
                    var attrStatus = AgentPrivacySanitizer.NormalizeAlphaNum(TryGetOtlpAttr(spanAttrs, "companion.status", "agent.status"));
                    bool isDisconnect = IsNonSuccessReason(stopReason) || attrStatus is "disconnected" or "timeout" or "cancelled" or "canceled";

                    int? pid = TryParsePositiveInt(TryGetOtlpAttr(spanAttrs, "process.pid", "source.pid")) ?? resPid;
                    string? rawPath = TryGetOtlpAttr(spanAttrs, "workspace.path", "cwd") ?? resPath;
                    list.Add(new OtlpSpanMeta(pid, isToolSpan, isDisconnect, rawPath, spanName));
                }
            }
        }

        return list;
    }

    private static Dictionary<string, string> ReadOtlpAttrMap(JsonElement container)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (container.ValueKind != JsonValueKind.Object
            || !container.TryGetProperty("attributes", out var attrsEl)
            || attrsEl.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var item in attrsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var key = TryGetFirstString(item, "key");
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (!item.TryGetProperty("value", out var valEl) || valEl.ValueKind != JsonValueKind.Object) continue;

            string? val = TryGetFirstString(valEl, "stringValue");
            if (val is null && valEl.TryGetProperty("intValue", out var iv))
                val = iv.ValueKind == JsonValueKind.String ? iv.GetString() : iv.GetRawText();
            if (val is null && valEl.TryGetProperty("boolValue", out var bv))
                val = bv.ValueKind == JsonValueKind.True ? "true" : bv.ValueKind == JsonValueKind.False ? "false" : null;
            if (!string.IsNullOrWhiteSpace(val))
                map[key] = val.Trim();
        }
        return map;
    }

    private static string? TryGetOtlpAttr(Dictionary<string, string> map, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (map.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v))
                return v;
        }
        return null;
    }

    private static bool IsNonSuccessReason(string normReason) =>
        normReason is "cancelled" or "canceled" or "aborted" or "interrupted" or "userabort" or "timeout" or "disconnected" or "unknown" or "maxtokens" or "refusal";

    private static bool HasErrorIndicator(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return false;
        if (TryGetBool(obj, "is_error") == true || TryGetBool(obj, "isError") == true)
            return true;
        if (TryGetInt64(obj, "exit_code", "exitCode") is long code && code != 0)
            return true;
        if (obj.TryGetProperty("error", out var errEl) && errEl.ValueKind != JsonValueKind.Null && errEl.ValueKind != JsonValueKind.False)
        {
            if (errEl.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(errEl.GetString()))
                return false;
            return true;
        }
        if (!string.IsNullOrWhiteSpace(TryGetFirstString(obj, "error_message", "errorMessage")))
            return true;
        return false;
    }

    private static int? TryExtractPid(JsonElement obj)
    {
        var raw = TryGetInt64(obj, "source_pid", "sourcePid", "pid", "process_id", "processId");
        if (raw is > 0 and <= int.MaxValue)
            return (int)raw.Value;
        return null;
    }

    private static int? TryParsePositiveInt(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0
            ? v
            : null;

    private static string? TryGetFirstString(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var el)) continue;
            if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                return el.GetString()!.Trim();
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
