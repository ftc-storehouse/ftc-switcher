using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FtcSwitcher.Memory;

namespace FtcSwitcher.Extensions;

/// <summary>
/// Validation error classification for GBNF-constrained JSON companion micro-reactions (06 §3.3 T-20).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum ConstrainedValidationError
{
    None = 0,
    EmptyOrOversized = 1,
    InvalidJson = 2,
    NonObjectRoot = 3,
    DuplicateField = 4,
    ExtraFieldForbidden = 5,
    MissingOrInvalidField = 6,
    UnknownSkillId = 7,
    UnknownEmotion = 8,
    ShortLineEmptyOrTooLong = 9,
    UnsafeContentDetected = 10,
    CredentialOrSecretDetected = 11
}

/// <summary>
/// Explicit diagnostic reason whenever local constrained decoding falls back to the deterministic rule tree.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum RuleFallbackReason
{
    None = 0,
    FeatureDisabledByDefault = 1,
    NonLoopbackEndpointRejected = 2,
    EmptyAllowlist = 3,
    EndpointUnavailable = 4,
    RequestTimeout = 5,
    CallerCancelled = 6,
    HttpErrorStatus = 7,
    RedirectBlocked = 8,
    EmptyModelResponse = 9,
    GrammarValidationFailed = 10,
    UnexpectedTransportError = 11
}

/// <summary>
/// High-level local trigger events routed to either the opt-in local 0.6B-1.7B model or deterministic rule tree.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum CompanionReactionEventKind
{
    IdleTick = 0,
    ApprovalPending = 1,
    TaskSucceeded = 2,
    TaskFailed = 3,
    BuildRecovered = 4,
    QuotaLow = 5,
    UserGreeting = 6
}

/// <summary>
/// Strictly schema-bounded reaction payload produced by GBNF decoding or deterministic rule fallback.
/// </summary>
internal sealed record ConstrainedReactionPayload(
    [property: JsonPropertyName("skillId")] string SkillId,
    [property: JsonPropertyName("emotion")] string Emotion,
    [property: JsonPropertyName("shortLine")] string ShortLine);

/// <summary>
/// Result of strict JSON schema and allowlist verification.
/// </summary>
internal sealed record ConstrainedOutputValidationResult(
    bool IsValid,
    ConstrainedReactionPayload? Payload,
    ConstrainedValidationError Error,
    string Message)
{
    public static ConstrainedOutputValidationResult Ok(ConstrainedReactionPayload payload) =>
        new(true, payload, ConstrainedValidationError.None, "ok");

    public static ConstrainedOutputValidationResult Fail(ConstrainedValidationError error, string message) =>
        new(false, null, error, message);
}

/// <summary>
/// Context passed to the local reaction decision pipeline (contains no raw code, no secrets, no credentials).
/// </summary>
internal sealed record ReactionTriggerContext(
    CompanionReactionEventKind EventKind,
    string? WorkspaceAlias = null,
    int ConsecutiveFailureCount = 0,
    bool IsOffline = true);

/// <summary>
/// Opt-in configuration for the local loopback <c>llama.cpp</c> sidecar (0.6B-1.7B quantized model).
/// Disabled by default, zero cost, offline-capable, strictly loopback (<c>127.0.0.1</c>) only,
/// and physically isolated from coding account switching quota pools.
/// </summary>
internal sealed record LocalLlamaSidecarOptions(
    bool Enabled = false,
    string EndpointUrl = "http://127.0.0.1:8081/completion",
    string ModelLabel = "qwen3-0.6b-q4_k_m",
    int TimeoutMs = 1500,
    int MaxTokens = 96,
    int MaxShortLineChars = 48,
    double Temperature = 0.1)
{
    public static LocalLlamaSidecarOptions Default { get; } = new();
}

/// <summary>
/// Final reaction decision returned to the companion runtime, guaranteed valid and zero-cloud-cost.
/// </summary>
internal sealed record ConstrainedDecisionResult(
    ConstrainedReactionPayload Payload,
    bool UsedLocalModel,
    RuleFallbackReason FallbackReason,
    ConstrainedValidationError ValidationError,
    string DiagnosticMessage,
    long ElapsedMs,
    bool TouchedCloudOrCodingQuota = false);

/// <summary>
/// Generates standard <c>llama.cpp</c> GBNF grammars and performs strict post-decode allowlist
/// and safety verification for <c>{ "skillId", "emotion", "shortLine" }</c> JSON outputs.
/// </summary>
internal static class ConstrainedJsonDecoderContract
{
    public const int DefaultMaxShortLineChars = 48;
    public const int HardMaxShortLineChars = 128;
    public const int MaxJsonPayloadBytes = 4096;

    /// <summary>
    /// Contract invariants guaranteeing T-20 never touches coding account switching quotas or paid cloud models.
    /// </summary>
    public const bool ZeroCostLocalOnly = true;
    public const bool NeverTouchesCodingQuotaPool = true;
    public const bool OfflineCapable = true;

    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex SafeEnumTokenRx = new(
        @"^[A-Za-z0-9_.\-]{1,64}$",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ScriptOrHtmlRx = new(
        @"(?i)(?:<\s*/?\s*(?:script|iframe|svg|img|object|embed|style|link|meta)\b|javascript\s*:|vbscript\s*:|data\s*:\s*text/html|\bon(?:error|load|click|mouseover|focus)\s*=|\beval\s*\(|\bnew\s+Function\s*\()",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ShellInjectionRx = new(
        @"(?i)(?:\$\([^)]*\)|`[^`]*`|&&|\|\||\s\|\s*(?:sh|bash|zsh|pwsh|powershell|cmd)\b|;\s*(?:rm|del|curl|wget|powershell|pwsh|cmd|bash|sh)\b|\b(?:cmd\.exe|powershell(?:\.exe)?|pwsh(?:\.exe)?|Invoke-Expression|Start-Process|certutil|mshta|wscript|cscript)\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex UrlOrSchemeRx = new(
        @"(?i)\b(?:https?|ftp|file|ws|wss)://\S+",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ExtraSecretTokenRx = new(
        @"(?i)(?:\bsk-[A-Za-z0-9_\-]{8,}\b|\bghp_[A-Za-z0-9]{12,}\b|\bAKIA[0-9A-Z]{16}\b|\bBearer\s+[A-Za-z0-9._\-+/=]{8,})",
        RegexOptions.None, RxTimeout);

    /// <summary>
    /// Generates a standard <c>llama.cpp</c> GBNF grammar constraining model output strictly to:
    /// <c>{ "skillId": "&lt;allowed-id&gt;", "emotion": "&lt;allowed-enum&gt;", "shortLine": "&lt;safe-short-text&gt;" }</c>.
    /// </summary>
    public static string GenerateReactionGbnf(
        IEnumerable<string> allowedSkillIds,
        IEnumerable<string> allowedEmotions,
        int maxShortLineChars = DefaultMaxShortLineChars)
    {
        var skills = NormalizeSafeEnumTokens(allowedSkillIds, nameof(allowedSkillIds));
        var emotions = NormalizeSafeEnumTokens(allowedEmotions, nameof(allowedEmotions));
        int clampedMaxChars = Math.Clamp(maxShortLineChars, 4, HardMaxShortLineChars);

        var sb = new StringBuilder(512);
        sb.AppendLine("# Project AETHER T-20 GBNF Grammar: strict single-object companion reaction JSON");
        sb.AppendLine(@"root ::= ""{"" ws ""\""skillId\"""" ws "":"" ws skill-id ws "","" ws ""\""emotion\"""" ws "":"" ws emotion ws "","" ws ""\""shortLine\"""" ws "":"" ws short-line ws ""}"" ws");
        sb.Append("skill-id ::= ");
        sb.AppendLine(string.Join(" | ", skills.Select(FormatGbnfJsonStringLiteral)));
        sb.Append("emotion ::= ");
        sb.AppendLine(string.Join(" | ", emotions.Select(FormatGbnfJsonStringLiteral)));
        sb.AppendLine($"short-line ::= \"\\\"\" safe-char{{1,{clampedMaxChars}}} \"\\\"\"");
        sb.AppendLine(@"safe-char ::= [^""\\<>`$\x00-\x1f\x7f]");
        sb.AppendLine(@"ws ::= [ \t\r\n]*");
        return sb.ToString();
    }

    /// <summary>
    /// Strictly validates a candidate JSON payload against exact field schema, skill/emotion allowlists,
    /// maximum text length, and anti-script / anti-command-injection / anti-credential rules.
    /// </summary>
    public static ConstrainedOutputValidationResult ValidateConstrainedOutput(
        string? json,
        IReadOnlyCollection<string>? allowedSkillIds,
        IReadOnlyCollection<string>? allowedEmotions,
        int maxShortLineChars = DefaultMaxShortLineChars)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.EmptyOrOversized, "模型输出为空。");

        int byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > MaxJsonPayloadBytes)
            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.EmptyOrOversized, $"输出字节数超过上限（{byteCount} > {MaxJsonPayloadBytes}）。");

        if (allowedSkillIds is null || allowedSkillIds.Count == 0 || allowedEmotions is null || allowedEmotions.Count == 0)
            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.MissingOrInvalidField, "技能或情绪白名单不能为空。");

        var skillSet = new HashSet<string>(allowedSkillIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()), StringComparer.Ordinal);
        var emotionSet = new HashSet<string>(allowedEmotions.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()), StringComparer.Ordinal);
        if (skillSet.Count == 0 || emotionSet.Count == 0)
            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.MissingOrInvalidField, "技能或情绪白名单有效项为空。");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 4
            });
        }
        catch (JsonException ex)
        {
            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.InvalidJson, $"非法 JSON：{ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.NonObjectRoot, "根节点必须是 JSON 对象。");

            string? skillId = null;
            string? emotion = null;
            string? shortLine = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!seen.Add(prop.Name))
                    return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.DuplicateField, $"检测到重复字段：{prop.Name}");

                switch (prop.Name)
                {
                    case "skillId":
                        if (prop.Value.ValueKind != JsonValueKind.String)
                            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.MissingOrInvalidField, "skillId 必须是字符串。");
                        skillId = prop.Value.GetString();
                        break;
                    case "emotion":
                        if (prop.Value.ValueKind != JsonValueKind.String)
                            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.MissingOrInvalidField, "emotion 必须是字符串。");
                        emotion = prop.Value.GetString();
                        break;
                    case "shortLine":
                        if (prop.Value.ValueKind != JsonValueKind.String)
                            return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.MissingOrInvalidField, "shortLine 必须是字符串。");
                        shortLine = prop.Value.GetString();
                        break;
                    default:
                        return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.ExtraFieldForbidden, $"禁止额外字段：{prop.Name}");
                }
            }

            if (skillId is null || emotion is null || shortLine is null)
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.MissingOrInvalidField, "缺少必填字段（skillId / emotion / shortLine）。");

            if (!skillSet.Contains(skillId))
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.UnknownSkillId, $"未知技能 ID：{skillId}");

            if (!emotionSet.Contains(emotion))
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.UnknownEmotion, $"未知情绪枚举：{emotion}");

            var trimmedLine = shortLine.Trim();
            int effectiveMaxChars = Math.Clamp(maxShortLineChars, 4, HardMaxShortLineChars);
            if (trimmedLine.Length == 0 || trimmedLine.Length > effectiveMaxChars)
                return ConstrainedOutputValidationResult.Fail(
                    ConstrainedValidationError.ShortLineEmptyOrTooLong,
                    $"shortLine 长度必须在 1..{effectiveMaxChars} 之间，实际 {trimmedLine.Length}。");

            if (ContainsControlChar(shortLine))
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.UnsafeContentDetected, "shortLine 禁止包含控制字符或换行符。");

            if (MemorySanitizer.ContainsCredential(trimmedLine)
                || MemorySanitizer.ReferencesExcludedArtifact(trimmedLine)
                || ExtraSecretTokenRx.IsMatch(trimmedLine))
            {
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.CredentialOrSecretDetected, "shortLine 命中凭据、令牌或敏感文件拦截规则。");
            }

            if (ScriptOrHtmlRx.IsMatch(trimmedLine)
                || ShellInjectionRx.IsMatch(trimmedLine)
                || MemorySanitizer.LooksLikeFullCommandLine(trimmedLine)
                || UrlOrSchemeRx.IsMatch(trimmedLine)
                || BiTemporalMemoryGraph.ContainsAbsoluteOrVaultPath(trimmedLine))
            {
                return ConstrainedOutputValidationResult.Fail(ConstrainedValidationError.UnsafeContentDetected, "shortLine 命中脚本、命令注入、外链或绝对路径拦截规则。");
            }

            return ConstrainedOutputValidationResult.Ok(new ConstrainedReactionPayload(skillId, emotion, trimmedLine));
        }
    }

    /// <summary>
    /// Validates that a <c>llama.cpp</c> sidecar URL is strictly an HTTP <c>127.0.0.1</c> loopback address
    /// with no userinfo and a valid port. Rejects all remote hosts, DNS names, LAN IPs, and cloud endpoints.
    /// </summary>
    public static bool TryValidateLoopbackEndpoint(string? endpointUrl, out Uri? uri, out string error)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(endpointUrl))
        {
            error = "端点 URL 不能为空。";
            return false;
        }

        if (!Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out var parsed))
        {
            error = "端点 URL 格式无效。";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            error = $"仅允许本地 http 回环协议，拒绝 {parsed.Scheme}。";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "端点 URL 禁止携带凭据 UserInfo。";
            return false;
        }

        if (!IPAddress.TryParse(parsed.Host, out var ip) || !IPAddress.Loopback.Equals(ip))
        {
            error = $"严格仅允许 127.0.0.1 本地回环地址，已拒绝主机：{parsed.Host}。";
            return false;
        }

        if (parsed.Port < 1 || parsed.Port > 65535)
        {
            error = $"端口无效：{parsed.Port}。";
            return false;
        }

        uri = parsed;
        error = string.Empty;
        return true;
    }

    private static List<string> NormalizeSafeEnumTokens(IEnumerable<string>? rawTokens, string paramName)
    {
        if (rawTokens is null)
            throw new ArgumentException("白名单枚举集合不能为空。", paramName);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in rawTokens)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var token = raw.Trim();
            if (!SafeEnumTokenRx.IsMatch(token))
                throw new ArgumentException($"白名单标识包含非法字符：{token}", paramName);
            if (seen.Add(token))
                result.Add(token);
        }

        if (result.Count == 0)
            throw new ArgumentException("白名单枚举集合至少需要 1 个有效项。", paramName);

        return result;
    }

    private static string FormatGbnfJsonStringLiteral(string token) =>
        $"\"\\\"{token}\\\"\"";

    private static bool ContainsControlChar(string text)
    {
        foreach (var ch in text)
        {
            if (ch < 0x20 || ch == 0x7F)
                return true;
        }
        return false;
    }
}

/// <summary>
/// Zero-latency, offline deterministic behavior tree used whenever the optional local 0.6B-1.7B model
/// is disabled, unavailable, slow, or produces invalid output.
/// </summary>
internal static class DeterministicReactionRuleTree
{
    public static ConstrainedReactionPayload Evaluate(
        ReactionTriggerContext context,
        IReadOnlyList<string> allowedSkillIds,
        IReadOnlyList<string> allowedEmotions,
        int maxShortLineChars = ConstrainedJsonDecoderContract.DefaultMaxShortLineChars)
    {
        var (preferredSkills, preferredEmotions, defaultLine) = context.EventKind switch
        {
            CompanionReactionEventKind.ApprovalPending => (
                new[] { "alert_ping", "attention_wave", "idle_nod" },
                new[] { "alert", "focused", "calm" },
                "有待确认的操作，等你点头。"),
            CompanionReactionEventKind.TaskSucceeded => (
                new[] { "dawn_slash", "cheer_jump", "victory_bow" },
                new[] { "happy", "proud", "excited" },
                "搞定收工，这波很稳。"),
            CompanionReactionEventKind.TaskFailed => (
                new[] { "encourage_pat", "shield_guard", "calm_breath" },
                new[] { "concerned", "focused", "calm" },
                context.ConsecutiveFailureCount >= 2 ? "连错两次了，先看第一条报错。" : "出错了，一起定位一下根因。"),
            CompanionReactionEventKind.BuildRecovered => (
                new[] { "dawn_slash", "cheer_jump", "relief_sigh" },
                new[] { "happy", "relieved", "excited" },
                "连红转绿，测试全过了！"),
            CompanionReactionEventKind.QuotaLow => (
                new[] { "quota_notice", "shield_guard", "idle_nod" },
                new[] { "alert", "concerned", "calm" },
                "当前额度见底，注意按需切换。"),
            CompanionReactionEventKind.UserGreeting => (
                new[] { "wave_hello", "idle_nod" },
                new[] { "happy", "warm", "calm" },
                "在呢，今天从哪项开始？"),
            _ => (
                new[] { "idle_nod", "calm_breath" },
                new[] { "calm", "neutral", "focused" },
                "一切平静，随时待命。")
        };

        string chosenSkill = PickAllowed(preferredSkills, allowedSkillIds);
        string chosenEmotion = PickAllowed(preferredEmotions, allowedEmotions);

        int limit = Math.Clamp(maxShortLineChars, 4, ConstrainedJsonDecoderContract.HardMaxShortLineChars);
        string safeLine = defaultLine.Length <= limit ? defaultLine : defaultLine[..limit];

        return new ConstrainedReactionPayload(chosenSkill, chosenEmotion, safeLine);
    }

    private static string PickAllowed(string[] preferred, IReadOnlyList<string> allowed)
    {
        foreach (var candidate in preferred)
        {
            for (int i = 0; i < allowed.Count; i++)
            {
                if (string.Equals(allowed[i], candidate, StringComparison.Ordinal))
                    return allowed[i];
            }
        }
        return allowed[0];
    }
}

/// <summary>
/// Optional local <c>llama.cpp</c> loopback client (0.6B-1.7B + GBNF grammar) with zero-delay
/// deterministic behavior-tree fallback. Never calls any paid cloud LLM or coding quota pool.
/// </summary>
internal sealed class LocalLlamaConstrainedClient : IDisposable
{
    private readonly LocalLlamaSidecarOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private int _disposed;

    public LocalLlamaConstrainedClient(
        LocalLlamaSidecarOptions? options = null,
        HttpMessageHandler? customHandler = null)
    {
        _options = options ?? LocalLlamaSidecarOptions.Default;

        if (customHandler is not null)
        {
            _http = new HttpClient(customHandler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _ownsHttp = true;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromMilliseconds(Math.Clamp(_options.TimeoutMs, 100, 10_000))
            };
            _http = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _ownsHttp = true;
        }
    }

    public LocalLlamaSidecarOptions Options => _options;

    public async Task<ConstrainedDecisionResult> DecideAsync(
        ReactionTriggerContext context,
        IReadOnlyList<string> allowedSkillIds,
        IReadOnlyList<string> allowedEmotions,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();

        var cleanSkills = (allowedSkillIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var cleanEmotions = (allowedEmotions ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (cleanSkills.Count == 0 || cleanEmotions.Count == 0)
        {
            sw.Stop();
            return new ConstrainedDecisionResult(
                Payload: new ConstrainedReactionPayload("idle_nod", "calm", "待命中。"),
                UsedLocalModel: false,
                FallbackReason: RuleFallbackReason.EmptyAllowlist,
                ValidationError: ConstrainedValidationError.MissingOrInvalidField,
                DiagnosticMessage: "技能或情绪白名单为空，返回安全兜底动作。",
                ElapsedMs: sw.ElapsedMilliseconds,
                TouchedCloudOrCodingQuota: false);
        }

        ConstrainedDecisionResult Fallback(
            RuleFallbackReason reason,
            string diagnostic,
            ConstrainedValidationError validationError = ConstrainedValidationError.None)
        {
            sw.Stop();
            var fallbackPayload = DeterministicReactionRuleTree.Evaluate(
                context,
                cleanSkills,
                cleanEmotions,
                _options.MaxShortLineChars);
            return new ConstrainedDecisionResult(
                Payload: fallbackPayload,
                UsedLocalModel: false,
                FallbackReason: reason,
                ValidationError: validationError,
                DiagnosticMessage: diagnostic,
                ElapsedMs: sw.ElapsedMilliseconds,
                TouchedCloudOrCodingQuota: false);
        }

        if (!_options.Enabled)
        {
            return Fallback(
                RuleFallbackReason.FeatureDisabledByDefault,
                "端侧超小模型默认关闭，直接使用确定性规则行为树（0 费用 / 0 网络）。");
        }

        if (!ConstrainedJsonDecoderContract.TryValidateLoopbackEndpoint(_options.EndpointUrl, out var endpointUri, out var uriErr)
            || endpointUri is null)
        {
            return Fallback(
                RuleFallbackReason.NonLoopbackEndpointRejected,
                $"已拒绝非 127.0.0.1 回环端点并立即回退规则行为树：{uriErr}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Fallback(
                RuleFallbackReason.CallerCancelled,
                "调用方已取消请求，立即回退确定性规则行为树。");
        }

        string grammar;
        try
        {
            grammar = ConstrainedJsonDecoderContract.GenerateReactionGbnf(
                cleanSkills,
                cleanEmotions,
                _options.MaxShortLineChars);
        }
        catch (ArgumentException ex)
        {
            return Fallback(
                RuleFallbackReason.GrammarValidationFailed,
                $"白名单无法生成 GBNF 语法：{ex.Message}",
                ConstrainedValidationError.MissingOrInvalidField);
        }

        var requestPayload = new Dictionary<string, object?>
        {
            ["model"] = _options.ModelLabel,
            ["prompt"] = BuildCompactPrompt(context, cleanSkills, cleanEmotions),
            ["grammar"] = grammar,
            ["n_predict"] = Math.Clamp(_options.MaxTokens, 16, 256),
            ["temperature"] = Math.Clamp(_options.Temperature, 0.0, 1.0),
            ["stream"] = false
        };

        var requestJson = JsonSerializer.Serialize(requestPayload, JsonRead.Compact);
        int timeoutMs = Math.Clamp(_options.TimeoutMs, 100, 10_000);

        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = new StringContent(requestJson, AtomicIo.Utf8NoBom, "application/json")
            };

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, linkedCts.Token)
                .ConfigureAwait(false);

            int status = (int)resp.StatusCode;
            if (status >= 300 && status < 400)
            {
                return Fallback(
                    RuleFallbackReason.RedirectBlocked,
                    $"检测到本地端点返回重定向 HTTP {status}，已拦截并回退规则行为树。");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return Fallback(
                    RuleFallbackReason.HttpErrorStatus,
                    $"本地 llama.cpp 端点返回 HTTP {status}，已回退规则行为树。");
            }

            var rawBody = await resp.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(rawBody))
            {
                return Fallback(
                    RuleFallbackReason.EmptyModelResponse,
                    "本地 llama.cpp 返回空响应体，已回退规则行为树。");
            }

            var candidateJson = ExtractCandidateJson(rawBody);
            if (string.IsNullOrWhiteSpace(candidateJson))
            {
                return Fallback(
                    RuleFallbackReason.EmptyModelResponse,
                    "无法从本地响应中提取 JSON 内容，已回退规则行为树。");
            }

            var validation = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
                candidateJson,
                cleanSkills,
                cleanEmotions,
                _options.MaxShortLineChars);

            if (!validation.IsValid || validation.Payload is null)
            {
                return Fallback(
                    RuleFallbackReason.GrammarValidationFailed,
                    $"模型输出未通过严格白名单校验（{validation.Error}：{validation.Message}），已回退规则行为树。",
                    validation.Error);
            }

            sw.Stop();
            return new ConstrainedDecisionResult(
                Payload: validation.Payload,
                UsedLocalModel: true,
                FallbackReason: RuleFallbackReason.None,
                ValidationError: ConstrainedValidationError.None,
                DiagnosticMessage: $"端侧 {_options.ModelLabel} GBNF 约束解码通过（127.0.0.1 回环，0 费用）。",
                ElapsedMs: sw.ElapsedMilliseconds,
                TouchedCloudOrCodingQuota: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Fallback(
                RuleFallbackReason.CallerCancelled,
                "本地推理已被显式取消，立即回退规则行为树。");
        }
        catch (OperationCanceledException)
        {
            return Fallback(
                RuleFallbackReason.RequestTimeout,
                $"本地 llama.cpp 推理超时（>{timeoutMs}ms），已瞬间回退规则行为树。");
        }
        catch (HttpRequestException ex)
        {
            return Fallback(
                RuleFallbackReason.EndpointUnavailable,
                $"本地 llama.cpp 未运行或连接被拒绝（{ex.Message}），已回退规则行为树。");
        }
        catch (Exception ex)
        {
            return Fallback(
                RuleFallbackReason.UnexpectedTransportError,
                $"本地推理异常（{ex.GetType().Name}），已安全回退规则行为树。");
        }
    }

    private static string BuildCompactPrompt(
        ReactionTriggerContext context,
        IReadOnlyList<string> skills,
        IReadOnlyList<string> emotions)
    {
        var alias = string.IsNullOrWhiteSpace(context.WorkspaceAlias) ? "default" : context.WorkspaceAlias.Trim();
        return $"Event={context.EventKind};Workspace={alias};Failures={context.ConsecutiveFailureCount};"
             + $"Skills=[{string.Join(',', skills)}];Emotions=[{string.Join(',', emotions)}]. Return JSON only.";
    }

    private static string? ExtractCandidateJson(string rawBody)
    {
        var trimmed = rawBody.Trim();
        if (trimmed.Length == 0) return null;

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return trimmed;

            // 1) Standard llama.cpp /completion response: { "content": "{...}" }
            if (doc.RootElement.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                return contentEl.GetString()?.Trim();

            // 2) OpenAI-compatible local llama-server /v1/chat/completions response
            if (doc.RootElement.TryGetProperty("choices", out var choicesEl)
                && choicesEl.ValueKind == JsonValueKind.Array
                && choicesEl.GetArrayLength() > 0)
            {
                var first = choicesEl[0];
                if (first.TryGetProperty("message", out var msgEl)
                    && msgEl.TryGetProperty("content", out var msgContent)
                    && msgContent.ValueKind == JsonValueKind.String)
                {
                    return msgContent.GetString()?.Trim();
                }
                if (first.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                {
                    return textEl.GetString()?.Trim();
                }
            }

            // 3) Direct reaction payload object
            return trimmed;
        }
        catch (JsonException)
        {
            // Preserve invalid raw text so ValidateConstrainedOutput emits InvalidJson clearly.
            return trimmed;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsHttp)
            _http.Dispose();
    }
}
