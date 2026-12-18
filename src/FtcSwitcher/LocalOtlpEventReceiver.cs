using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

/// <summary>
/// Opt-in (disabled by default), loopback-only (<c>127.0.0.1</c>) lightweight <see cref="HttpListener"/>
/// receiver for native Agent JSON Hooks and OTLP/HTTP JSON trace spans (<c>/v1/traces</c>, <c>/hooks</c>).
/// Maps incoming payloads to <see cref="CompanionTaskEvent"/> (including <c>SourceProtocol</c>,
/// <c>ToolName</c>, <c>TraceId</c>, and <c>SpanId</c>) and feeds <see cref="CompanionEventAggregator.Ingest"/>.
/// Never modifies any user agent configuration files or environment variables.
/// </summary>
internal sealed class LocalOtlpEventReceiver : IDisposable
{
    public const int DefaultPort = 43180;
    public const int DefaultMaxPayloadBytes = 256 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly CompanionEventAggregator _aggregator;
    private readonly Func<DateTime> _utcNow;
    private readonly int _maxPayloadBytes;
    private readonly object _gate = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _boundPort;
    private long _seqCounter;
    private long _receivedEvents;
    private long _ingestedEvents;
    private bool _disposed;

    public LocalOtlpEventReceiver(
        CompanionEventAggregator aggregator,
        Func<DateTime>? utcNow = null,
        int maxPayloadBytes = DefaultMaxPayloadBytes)
    {
        ArgumentNullException.ThrowIfNull(aggregator);
        _aggregator = aggregator;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _maxPayloadBytes = Math.Clamp(maxPayloadBytes, 1024, 4 * 1024 * 1024);
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return !_disposed && _listener is { IsListening: true };
        }
    }

    public int BoundPort
    {
        get
        {
            lock (_gate)
                return _boundPort;
        }
    }

    public string BaseUrl
    {
        get
        {
            lock (_gate)
                return _boundPort > 0 ? $"http://127.0.0.1:{_boundPort}/" : string.Empty;
        }
    }

    public long ReceivedEventCount => Interlocked.Read(ref _receivedEvents);
    public long IngestedEventCount => Interlocked.Read(ref _ingestedEvents);

    public event Action<CompanionTaskEvent>? EventReceived;

    /// <summary>
    /// Starts listening strictly on <c>127.0.0.1</c> on <see cref="DefaultPort"/>.
    /// </summary>
    public bool Start(out string message) => Start(DefaultPort, out message);

    /// <summary>
    /// Starts listening strictly on <c>127.0.0.1</c>. Pass <paramref name="port"/> = 0 to pick an ephemeral free loopback port.
    /// </summary>
    public bool Start(int port, out string message)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                message = "接收器已释放，无法启动。";
                return false;
            }
            if (_listener is { IsListening: true })
            {
                message = $"本地 OTLP/Hook 接收器已在运行：http://127.0.0.1:{_boundPort}/";
                return true;
            }
            if (port < 0 || port > 65535)
            {
                message = $"端口超出范围：{port}";
                return false;
            }

            int maxAttempts = port == 0 ? 6 : 1;
            Exception? lastError = null;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                int candidatePort = port == 0 ? AllocateFreeLoopbackPort() : port;
                if (candidatePort <= 0)
                {
                    lastError = new InvalidOperationException("无法分配空闲回环端口。");
                    continue;
                }

                var listener = new HttpListener();
                try
                {
                    // Strictly bind 127.0.0.1 only — never *, +, or LAN interfaces.
                    listener.Prefixes.Add($"http://127.0.0.1:{candidatePort}/");
                    listener.Start();

                    var cts = new CancellationTokenSource();
                    _listener = listener;
                    _cts = cts;
                    _boundPort = candidatePort;
                    _loopTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
                    message = $"本地 OTLP/Hook 接收器已启动：http://127.0.0.1:{candidatePort}/";
                    return true;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    try { listener.Close(); } catch { }
                }
            }

            message = $"无法启动本地回环监听：{lastError?.Message ?? "未知错误"}";
            return false;
        }
    }

    public void Stop()
    {
        HttpListener? listener;
        CancellationTokenSource? cts;
        Task? loop;

        lock (_gate)
        {
            listener = _listener;
            cts = _cts;
            loop = _loopTask;
            _listener = null;
            _cts = null;
            _loopTask = null;
            _boundPort = 0;
        }

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        try { listener?.Close(); } catch { }

        if (loop is not null)
        {
            try { loop.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        }

        cts?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    /// <summary>
    /// Ingests raw JSON (Hook or OTLP trace payload) directly into the bound <see cref="CompanionEventAggregator"/>.
    /// Useful for both HTTP handling and deterministic offline replay.
    /// </summary>
    public (int Parsed, int Ingested) IngestJson(string json, bool forceOtlp = false, bool forceHook = false)
    {
        var now = _utcNow();
        IReadOnlyList<CompanionTaskEvent> events;
        using var doc = JsonDocument.Parse(json);
        if (forceOtlp)
            events = ParseOtlpTracesPayload(doc.RootElement, now, NextSeq);
        else if (forceHook)
            events = ParseHookPayload(doc.RootElement, now, NextSeq);
        else
            events = ParseJsonElement(doc.RootElement, now, NextSeq);

        int ingested = 0;
        foreach (var ev in events)
        {
            Interlocked.Increment(ref _receivedEvents);
            if (_aggregator.Ingest(in ev))
            {
                Interlocked.Increment(ref _ingestedEvents);
                ingested++;
            }
            try { EventReceived?.Invoke(ev); } catch { }
        }
        return (events.Count, ingested);
    }

    public static IReadOnlyList<CompanionTaskEvent> ParseJsonPayload(
        string json,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<CompanionTaskEvent>();

        using var doc = JsonDocument.Parse(json);
        return ParseJsonElement(doc.RootElement, observedUtc, nextSeq);
    }

    public static IReadOnlyList<CompanionTaskEvent> ParseJsonElement(
        JsonElement root,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("resourceSpans", out _))
            return ParseOtlpTracesPayload(root, observedUtc, nextSeq);

        return ParseHookPayload(root, observedUtc, nextSeq);
    }

    public static IReadOnlyList<CompanionTaskEvent> ParseHookPayload(
        JsonElement root,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        long localSeq = 0;
        Func<long> seqProvider = nextSeq ?? (() => ++localSeq);
        var results = new List<CompanionTaskEvent>();

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && TryMapHookObject(item, observedUtc, seqProvider, out var ev))
                    results.Add(ev);
            }
            return results;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("events", out var eventsArray) && eventsArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in eventsArray.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && TryMapHookObject(item, observedUtc, seqProvider, out var ev))
                        results.Add(ev);
                }
                return results;
            }

            if (TryMapHookObject(root, observedUtc, seqProvider, out var single))
                results.Add(single);
        }

        return results;
    }

    public static IReadOnlyList<CompanionTaskEvent> ParseOtlpTracesPayload(
        JsonElement root,
        DateTime observedUtc,
        Func<long>? nextSeq = null)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("resourceSpans", out var resourceSpans)
            || resourceSpans.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<CompanionTaskEvent>();
        }

        long localSeq = 0;
        Func<long> seqProvider = nextSeq ?? (() => ++localSeq);
        var results = new List<CompanionTaskEvent>();

        foreach (var rs in resourceSpans.EnumerateArray())
        {
            if (rs.ValueKind != JsonValueKind.Object) continue;

            var resourceAttrs = ExtractOtlpAttributes(
                rs.TryGetProperty("resource", out var resEl) && resEl.ValueKind == JsonValueKind.Object
                    ? resEl
                    : default);

            if (!rs.TryGetProperty("scopeSpans", out var scopeSpans) || scopeSpans.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var ss in scopeSpans.EnumerateArray())
            {
                if (ss.ValueKind != JsonValueKind.Object) continue;

                string? scopeName = null;
                if (ss.TryGetProperty("scope", out var scopeEl) && scopeEl.ValueKind == JsonValueKind.Object)
                    scopeName = TryGetString(scopeEl, "name");

                if (!ss.TryGetProperty("spans", out var spans) || spans.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var span in spans.EnumerateArray())
                {
                    if (span.ValueKind != JsonValueKind.Object) continue;
                    if (TryMapOtlpSpan(span, resourceAttrs, scopeName, observedUtc, seqProvider, out var ev))
                        results.Add(ev);
                }
            }
        }

        return results;
    }

    private long NextSeq() => Interlocked.Increment(ref _seqCounter);

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx, ct), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var remoteIp = ctx.Request.RemoteEndPoint?.Address;
            if (remoteIp is null || !IPAddress.IsLoopback(remoteIp))
            {
                await WriteJsonResponseAsync(ctx.Response, 403, """{"ok":false,"error":"loopback_only"}""").ConfigureAwait(false);
                return;
            }

            var path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path.Length == 0) path = "/";

            if (ctx.Request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase)
                && path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                var health = $"{{\"ok\":true,\"protocol\":\"local-otlp-hook\",\"received\":{ReceivedEventCount},\"ingested\":{IngestedEventCount}}}";
                await WriteJsonResponseAsync(ctx.Response, 200, health).ConfigureAwait(false);
                return;
            }

            if (!ctx.Request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(ctx.Response, 405, """{"ok":false,"error":"method_not_allowed"}""").ConfigureAwait(false);
                return;
            }

            bool isOtlpRoute = path.Equals("/v1/traces", StringComparison.OrdinalIgnoreCase);
            bool isHookRoute = path.Equals("/hooks", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/hook", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/v1/hooks", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/events", StringComparison.OrdinalIgnoreCase);
            bool isAutoRoute = path.Equals("/", StringComparison.Ordinal);

            if (!isOtlpRoute && !isHookRoute && !isAutoRoute)
            {
                await WriteJsonResponseAsync(ctx.Response, 404, """{"ok":false,"error":"not_found"}""").ConfigureAwait(false);
                return;
            }

            if (ctx.Request.ContentLength64 > _maxPayloadBytes)
            {
                await WriteJsonResponseAsync(ctx.Response, 413, """{"ok":false,"error":"payload_too_large"}""").ConfigureAwait(false);
                return;
            }

            var (okRead, body) = await ReadBodyBoundedAsync(ctx.Request.InputStream, _maxPayloadBytes, ct).ConfigureAwait(false);
            if (!okRead)
            {
                await WriteJsonResponseAsync(ctx.Response, 413, """{"ok":false,"error":"payload_too_large"}""").ConfigureAwait(false);
                return;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                await WriteJsonResponseAsync(ctx.Response, 400, """{"ok":false,"error":"empty_body"}""").ConfigureAwait(false);
                return;
            }

            try
            {
                var (parsed, ingested) = IngestJson(body, forceOtlp: isOtlpRoute, forceHook: isHookRoute);
                var reply = $"{{\"ok\":true,\"accepted\":{parsed},\"ingested\":{ingested}}}";
                await WriteJsonResponseAsync(ctx.Response, 200, reply).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                await WriteJsonResponseAsync(ctx.Response, 400, """{"ok":false,"error":"invalid_json"}""").ConfigureAwait(false);
            }
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private static async Task<(bool Ok, string Text)> ReadBodyBoundedAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read <= 0) break;

            total += read;
            if (total > maxBytes)
                return (false, string.Empty);

            ms.Write(buffer, 0, read);
        }

        return (true, Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length));
    }

    private static async Task WriteJsonResponseAsync(HttpListenerResponse response, int statusCode, string json)
    {
        var bytes = Utf8NoBom.GetBytes(json);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }

    private static int AllocateFreeLoopbackPort()
    {
        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        catch
        {
            return 0;
        }
    }

    private static bool TryMapHookObject(
        JsonElement obj,
        DateTime observedUtc,
        Func<long> nextSeq,
        out CompanionTaskEvent ev)
    {
        ev = default;

        // Unwrap nested ACP params if present (e.g. { "jsonrpc":"2.0", "method":"session/update", "params":{...} })
        string? acpMethod = TryGetString(obj, "method");
        JsonElement payload = obj;
        if (!string.IsNullOrWhiteSpace(acpMethod)
            && obj.TryGetProperty("params", out var paramsEl)
            && paramsEl.ValueKind == JsonValueKind.Object)
        {
            payload = paramsEl;
        }

        string? eventName = TryGetFirstString(payload, "hook_event_name", "hookEventName", "event", "event_type", "type")
            ?? TryGetFirstString(obj, "hook_event_name", "hookEventName", "event", "type")
            ?? acpMethod;
        string? explicitStatus = TryGetFirstString(payload, "status", "state")
            ?? TryGetFirstString(obj, "status", "state");
        string? reason = TryGetFirstString(payload, "reason", "stop_reason", "stopReason");
        bool hasError = TryGetBool(payload, "is_error") == true
            || TryGetBool(payload, "isError") == true
            || !string.IsNullOrWhiteSpace(TryGetFirstString(payload, "error", "error_message", "errorMessage"))
            || (TryGetInt64(payload, "exit_code", "exitCode") is long exitCode && exitCode != 0);

        var status = MapHookStatus(eventName, explicitStatus, reason, hasError);

        string tool = TryGetFirstString(payload, "tool", "agent", "source", "client", "service")
            ?? TryGetFirstString(obj, "tool", "agent", "source", "client")
            ?? (!string.IsNullOrWhiteSpace(acpMethod) ? "acp" : "hook");

        string? toolName = TryGetFirstString(payload, "toolName", "tool_name", "function_name", "functionName");
        if (string.IsNullOrWhiteSpace(toolName)
            && payload.TryGetProperty("tool_input", out var ti)
            && ti.ValueKind == JsonValueKind.Object)
        {
            toolName = TryGetFirstString(ti, "name", "tool");
        }

        string? traceId = TryGetFirstString(payload, "traceId", "trace_id")
            ?? TryGetFirstString(obj, "traceId", "trace_id");
        string? spanId = TryGetFirstString(payload, "spanId", "span_id")
            ?? TryGetFirstString(obj, "spanId", "span_id");

        string sessionId = TryGetFirstString(payload, "sessionId", "session_id", "conversationId", "conversation_id")
            ?? TryGetFirstString(obj, "sessionId", "session_id", "conversationId")
            ?? (!string.IsNullOrWhiteSpace(traceId) ? traceId : "default");

        string turnId = TryGetFirstString(payload, "turnId", "turn_id", "requestId", "request_id")
            ?? TryGetFirstString(obj, "turnId", "turn_id", "id")
            ?? (!string.IsNullOrWhiteSpace(spanId) ? spanId : "turn-1");

        string workspaceAlias = ResolveSafeWorkspaceAlias(
            TryGetFirstString(payload, "workspaceAlias", "workspace_alias", "workspace", "project")
                ?? TryGetFirstString(obj, "workspaceAlias", "workspace_alias", "workspace"),
            TryGetFirstString(payload, "cwd", "workspacePath", "workspace_path")
                ?? TryGetFirstString(obj, "cwd", "workspacePath"));

        string sourceProtocol = TryGetFirstString(payload, "sourceProtocol", "source_protocol", "protocol")
            ?? TryGetFirstString(obj, "sourceProtocol", "source_protocol", "protocol")
            ?? (!string.IsNullOrWhiteSpace(acpMethod) ? "acp" : "hook");

        long seq = TryGetInt64(payload, "seq", "sequence")
            ?? TryGetInt64(obj, "seq", "sequence")
            ?? nextSeq();
        if (seq <= 0) seq = nextSeq();

        var confidenceRaw = TryGetFirstString(payload, "confidence") ?? TryGetFirstString(obj, "confidence");
        var confidence = string.Equals(confidenceRaw, "heuristic", StringComparison.OrdinalIgnoreCase)
            ? CompanionEventConfidence.Heuristic
            : CompanionEventConfidence.Explicit;

        var obs = TryParseTimestamp(TryGetFirstString(payload, "observedUtc", "timestamp", "observed_at"))
            ?? observedUtc;

        DateTime? expiresAt = TryParseTimestamp(TryGetFirstString(payload, "expiresAtUtc", "expires_at"));
        if (!expiresAt.HasValue && TryGetInt64(payload, "ttlSeconds", "ttl_seconds") is long ttl && ttl > 0)
            expiresAt = obs.AddSeconds(Math.Min(ttl, 3600));

        string? summary = SanitizeSummary(
            TryGetFirstString(payload, "summary", "message", "title")
            ?? (!string.IsNullOrWhiteSpace(toolName) && !string.IsNullOrWhiteSpace(eventName)
                ? $"{eventName}: {toolName}"
                : eventName));

        ev = new CompanionTaskEvent(
            Tool: tool,
            WorkspaceAlias: workspaceAlias,
            SessionId: sessionId,
            TurnId: turnId,
            Seq: seq,
            Status: status,
            Confidence: confidence,
            ObservedUtc: obs,
            ExpiresAtUtc: expiresAt,
            Summary: summary,
            SourceProtocol: sourceProtocol,
            ToolName: toolName,
            TraceId: traceId,
            SpanId: spanId);
        return true;
    }

    private static bool TryMapOtlpSpan(
        JsonElement span,
        Dictionary<string, string> resourceAttrs,
        string? scopeName,
        DateTime observedUtc,
        Func<long> nextSeq,
        out CompanionTaskEvent ev)
    {
        ev = default;

        var spanAttrs = ExtractOtlpAttributes(span);
        string? spanName = TryGetString(span, "name");
        string? traceId = TryGetString(span, "traceId");
        string? spanId = TryGetString(span, "spanId");

        string tool = FirstNonEmpty(
            GetAttr(spanAttrs, "agent.name", "agent.tool", "gen_ai.system"),
            GetAttr(resourceAttrs, "service.name", "agent.name", "gen_ai.system"),
            scopeName,
            "otlp")!;

        string workspaceAlias = ResolveSafeWorkspaceAlias(
            FirstNonEmpty(
                GetAttr(spanAttrs, "workspace.alias", "project.name", "repo.name"),
                GetAttr(resourceAttrs, "workspace.alias", "project.name", "repo.name")),
            FirstNonEmpty(
                GetAttr(spanAttrs, "workspace.path", "cwd"),
                GetAttr(resourceAttrs, "workspace.path", "cwd")));

        string sessionId = FirstNonEmpty(
            GetAttr(spanAttrs, "session.id", "gen_ai.conversation.id", "conversation.id"),
            GetAttr(resourceAttrs, "session.id", "gen_ai.conversation.id"),
            traceId,
            "default")!;

        string turnId = FirstNonEmpty(
            GetAttr(spanAttrs, "turn.id", "gen_ai.request.id", "request.id"),
            spanId,
            "turn-1")!;

        string? toolName = FirstNonEmpty(
            GetAttr(spanAttrs, "gen_ai.tool.name", "tool.name", "mcp.tool.name", "code.function"),
            spanName is not null && spanName.StartsWith("tool.", StringComparison.OrdinalIgnoreCase)
                ? spanName[5..]
                : spanName);

        string sourceProtocol = FirstNonEmpty(
            GetAttr(spanAttrs, "source.protocol", "sourceProtocol"),
            "otlp/http-json")!;

        long? explicitSeq = TryParseLong(GetAttr(spanAttrs, "companion.seq", "seq"));
        long seq = explicitSeq is > 0 ? explicitSeq.Value : nextSeq();

        var (status, statusSummary) = MapOtlpSpanStatus(span, spanName, spanAttrs);
        var obs = TryParseUnixNano(TryGetFirstStringOrNumber(span, "endTimeUnixNano", "startTimeUnixNano"))
            ?? observedUtc;

        DateTime? expiresAt = null;
        if (TryParseLong(GetAttr(spanAttrs, "companion.ttl_seconds", "ttl_seconds")) is long ttl && ttl > 0)
            expiresAt = obs.AddSeconds(Math.Min(ttl, 3600));

        string? summary = SanitizeSummary(FirstNonEmpty(
            GetAttr(spanAttrs, "companion.summary", "summary"),
            statusSummary,
            !string.IsNullOrWhiteSpace(toolName) ? $"{spanName ?? "span"} ({toolName})" : spanName));

        ev = new CompanionTaskEvent(
            Tool: tool,
            WorkspaceAlias: workspaceAlias,
            SessionId: sessionId,
            TurnId: turnId,
            Seq: seq,
            Status: status,
            Confidence: CompanionEventConfidence.Explicit,
            ObservedUtc: obs,
            ExpiresAtUtc: expiresAt,
            Summary: summary,
            SourceProtocol: sourceProtocol,
            ToolName: toolName,
            TraceId: traceId,
            SpanId: spanId);
        return true;
    }

    private static CompanionTaskStatus MapHookStatus(
        string? eventName,
        string? explicitStatus,
        string? reason,
        bool hasError)
    {
        if (hasError)
            return CompanionTaskStatus.Failed;

        // Check explicit status field first if unambiguous.
        if (!string.IsNullOrWhiteSpace(explicitStatus))
        {
            var normStatus = NormalizeToken(explicitStatus);
            switch (normStatus)
            {
                case "awaitingapproval":
                case "permissionrequest":
                case "approvalrequired":
                case "waitingforapproval":
                case "needsapproval":
                    return CompanionTaskStatus.AwaitingApproval;
                case "failed":
                case "error":
                case "failure":
                    return CompanionTaskStatus.Failed;
                case "succeeded":
                case "success":
                case "completed":
                    if (IsNonSuccessReason(reason))
                        return CompanionTaskStatus.Unknown;
                    return CompanionTaskStatus.Succeeded;
                case "running":
                case "inprogress":
                case "active":
                case "working":
                    return CompanionTaskStatus.Running;
                case "idle":
                    return CompanionTaskStatus.Idle;
                case "unknown":
                case "cancelled":
                case "canceled":
                case "disconnected":
                case "timeout":
                    return CompanionTaskStatus.Unknown;
            }
        }

        var normEvent = NormalizeToken(eventName);
        return normEvent switch
        {
            "permissionrequest" or "approvalrequired" or "approvalrequest" or "awaitingapproval"
                or "sessionrequestpermission" or "requestpermission"
                => CompanionTaskStatus.AwaitingApproval,

            "posttoolusefailure" or "toolfailure" or "toolerror" or "turnfailed" or "taskfailed" or "error" or "failed"
                => CompanionTaskStatus.Failed,

            // Tool start / tool completion alone MUST NOT mark the entire task as Succeeded (00 §5.2).
            "pretooluse" or "posttooluse" or "toolstart" or "toolend" or "toolcall"
                or "userpromptsubmit" or "turnstarted" or "taskstarted" or "running" or "sessionupdate"
                => CompanionTaskStatus.Running,

            "taskcompleted" or "turncompleted" or "turnsucceeded" or "succeeded" or "stop"
                => IsNonSuccessReason(reason) ? CompanionTaskStatus.Unknown : CompanionTaskStatus.Succeeded,

            "sessionend" or "idle"
                => CompanionTaskStatus.Idle,

            _ => CompanionTaskStatus.Unknown
        };
    }

    private static (CompanionTaskStatus Status, string? Summary) MapOtlpSpanStatus(
        JsonElement span,
        string? spanName,
        Dictionary<string, string> spanAttrs)
    {
        // 1. Check span events (e.g., PermissionRequest) and explicit status attribute.
        string? attrStatus = GetAttr(spanAttrs, "companion.status", "agent.status", "hook.event", "hook_event_name");
        if (!string.IsNullOrWhiteSpace(attrStatus))
        {
            var mapped = MapHookStatus(attrStatus, attrStatus, GetAttr(spanAttrs, "stop.reason"), hasError: false);
            if (mapped != CompanionTaskStatus.Unknown)
                return (mapped, attrStatus);
        }

        if (span.TryGetProperty("events", out var eventsEl) && eventsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var evEl in eventsEl.EnumerateArray())
            {
                if (evEl.ValueKind != JsonValueKind.Object) continue;
                var evName = TryGetString(evEl, "name");
                var normEv = NormalizeToken(evName);
                if (normEv is "permissionrequest" or "approvalrequired" or "approvalrequested" or "awaitingapproval")
                    return (CompanionTaskStatus.AwaitingApproval, evName);
                if (normEv is "toolfailure" or "exception" or "error")
                    return (CompanionTaskStatus.Failed, evName);
            }
        }

        // 2. Check OTLP span status block (code: 0=UNSET, 1=OK, 2=ERROR).
        int statusCode = 0;
        string? statusMessage = null;
        if (span.TryGetProperty("status", out var statusEl) && statusEl.ValueKind == JsonValueKind.Object)
        {
            statusMessage = TryGetString(statusEl, "message");
            if (statusEl.TryGetProperty("code", out var codeEl))
            {
                if (codeEl.ValueKind == JsonValueKind.Number && codeEl.TryGetInt32(out int num))
                {
                    statusCode = num;
                }
                else if (codeEl.ValueKind == JsonValueKind.String)
                {
                    var codeStr = NormalizeToken(codeEl.GetString());
                    if (codeStr is "statuscodeerror" or "error" or "2") statusCode = 2;
                    else if (codeStr is "statuscodeok" or "ok" or "1") statusCode = 1;
                }
            }
        }

        if (statusCode == 2 || string.Equals(GetAttr(spanAttrs, "error"), "true", StringComparison.OrdinalIgnoreCase))
            return (CompanionTaskStatus.Failed, statusMessage);

        // 3. Explicit permission span name.
        var normSpanName = NormalizeToken(spanName);
        if (normSpanName.Contains("permission", StringComparison.Ordinal)
            || normSpanName.Contains("approval", StringComparison.Ordinal))
        {
            return (CompanionTaskStatus.AwaitingApproval, statusMessage ?? spanName);
        }

        // 4. Only explicit turn/task completion spans with OK status map to Succeeded; tool spans stay Running (00 §5.2).
        bool isExplicitTurnCompletion =
            string.Equals(GetAttr(spanAttrs, "turn.completed"), "true", StringComparison.OrdinalIgnoreCase)
            || normSpanName is "agentturn" or "taskcomplete" or "taskcompleted" or "turncomplete" or "turncompleted";
        if (isExplicitTurnCompletion && statusCode == 1)
            return (CompanionTaskStatus.Succeeded, statusMessage ?? spanName);

        bool isToolOrActiveSpan =
            !string.IsNullOrWhiteSpace(GetAttr(spanAttrs, "gen_ai.tool.name", "tool.name", "mcp.tool.name"))
            || normSpanName.StartsWith("tool", StringComparison.Ordinal)
            || normSpanName.StartsWith("genai", StringComparison.Ordinal)
            || normSpanName.StartsWith("agent", StringComparison.Ordinal);

        return isToolOrActiveSpan
            ? (CompanionTaskStatus.Running, statusMessage)
            : (CompanionTaskStatus.Unknown, statusMessage);
    }

    private static bool IsNonSuccessReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return false;
        var norm = NormalizeToken(reason);
        return norm is "cancelled" or "canceled" or "aborted" or "interrupted" or "timeout" or "disconnected" or "unknown" or "error" or "failed";
    }

    private static Dictionary<string, string> ExtractOtlpAttributes(JsonElement container)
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
            var key = TryGetString(item, "key");
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (!item.TryGetProperty("value", out var valEl) || valEl.ValueKind != JsonValueKind.Object) continue;

            string? extracted = TryGetString(valEl, "stringValue");
            if (extracted is null && valEl.TryGetProperty("intValue", out var intVal))
                extracted = intVal.ValueKind == JsonValueKind.String ? intVal.GetString() : intVal.GetRawText();
            if (extracted is null && valEl.TryGetProperty("boolValue", out var boolVal))
                extracted = boolVal.ValueKind == JsonValueKind.True ? "true" : boolVal.ValueKind == JsonValueKind.False ? "false" : null;
            if (extracted is null && valEl.TryGetProperty("doubleValue", out var dblVal))
                extracted = dblVal.GetRawText();

            if (!string.IsNullOrWhiteSpace(extracted))
                map[key] = extracted;
        }

        return map;
    }

    private static string? GetAttr(Dictionary<string, string> map, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (map.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return null;
    }

    private static string ResolveSafeWorkspaceAlias(string? explicitAlias, string? pathCandidate)
    {
        if (!string.IsNullOrWhiteSpace(explicitAlias))
            return SanitizeAlias(explicitAlias);

        if (!string.IsNullOrWhiteSpace(pathCandidate))
        {
            var trimmed = pathCandidate.Trim().TrimEnd('\\', '/');
            int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            var leaf = slash >= 0 && slash + 1 < trimmed.Length ? trimmed[(slash + 1)..] : trimmed;
            if (!string.IsNullOrWhiteSpace(leaf))
                return SanitizeAlias(leaf);
        }

        return "default";
    }

    private static string SanitizeAlias(string raw)
    {
        var s = raw.Trim();
        if (s.Length > 64) s = s[..64];
        return s;
    }

    private static string? SanitizeSummary(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length > 160 ? clean[..160] : clean;
    }

    private static string NormalizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
                return c.Trim();
        }
        return null;
    }

    private static string? TryGetString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        if (!obj.TryGetProperty(name, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    private static string? TryGetFirstString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            var val = TryGetString(obj, name);
            if (!string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return null;
    }

    private static string? TryGetFirstStringOrNumber(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var el)) continue;
            if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                return el.GetString()!.Trim();
            if (el.ValueKind == JsonValueKind.Number)
                return el.GetRawText();
        }
        return null;
    }

    private static bool? TryGetBool(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        return null;
    }

    private static long? TryGetInt64(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var el)) continue;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v))
                return v;
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long parsed))
                return parsed;
        }
        return null;
    }

    private static long? TryParseLong(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && long.TryParse(raw.Trim(), out long val) ? val : null;

    private static DateTime? TryParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTime.TryParse(raw, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var dt))
            return dt.ToUniversalTime();
        return null;
    }

    private static DateTime? TryParseUnixNano(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !long.TryParse(raw.Trim(), out long nanos) || nanos <= 0)
            return null;
        try
        {
            long ticks = nanos / 100;
            return DateTime.UnixEpoch.AddTicks(ticks);
        }
        catch
        {
            return null;
        }
    }
}
