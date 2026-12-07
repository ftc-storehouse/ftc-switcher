using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AntigravityQuotaBucket(
    string BucketId,
    string Window,
    double RemainingPercent,
    long? ResetsAtUnix,
    string? DisplayName);

internal sealed record AntigravityProjectMetadata(
    string? ProjectId,
    string? SubscriptionTier,
    bool? IsGcpTos);

internal sealed record AntigravityQuotaSnapshot(
    double? FiveHourRemainingPercent,
    long? FiveHourResetsAtUnix,
    double? WeeklyRemainingPercent,
    long? WeeklyResetsAtUnix,
    double? PrimaryModelRemainingPercent,
    long? PrimaryModelResetsAtUnix,
    string? SubscriptionTier,
    string? ProjectId,
    bool IsForbidden,
    string? ForbiddenReason,
    DateTime SampledAtUtc,
    IReadOnlyList<AntigravityQuotaBucket>? Buckets = null,
    bool? IsGcpTos = null)
{
    private static bool HasWindowReset(long? resetsAtUnix) =>
        resetsAtUnix is { } reset && reset <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public double? EffectiveFiveHourRemainingPercent =>
        FiveHourRemainingPercent.HasValue
            ? (HasWindowReset(FiveHourResetsAtUnix) ? 100.0 : Math.Clamp(FiveHourRemainingPercent.Value, 0.0, 100.0))
            : null;

    public double? EffectiveWeeklyRemainingPercent =>
        WeeklyRemainingPercent.HasValue
            ? (HasWindowReset(WeeklyResetsAtUnix) ? 100.0 : Math.Clamp(WeeklyRemainingPercent.Value, 0.0, 100.0))
            : null;

    public double? EffectivePrimaryRemainingPercent
    {
        get
        {
            var candidates = new List<double>(3);
            if (EffectiveFiveHourRemainingPercent.HasValue) candidates.Add(EffectiveFiveHourRemainingPercent.Value);
            if (EffectiveWeeklyRemainingPercent.HasValue) candidates.Add(EffectiveWeeklyRemainingPercent.Value);
            if (PrimaryModelRemainingPercent.HasValue)
            {
                var modelRem = HasWindowReset(PrimaryModelResetsAtUnix)
                    ? 100.0
                    : Math.Clamp(PrimaryModelRemainingPercent.Value, 0.0, 100.0);
                candidates.Add(modelRem);
            }

            return candidates.Count > 0 ? candidates.Min() : null;
        }
    }

    public bool IsQuotaExhausted =>
        IsForbidden
        || EffectiveFiveHourRemainingPercent <= 0
        || EffectiveWeeklyRemainingPercent <= 0
        || (EffectiveFiveHourRemainingPercent is null
            && EffectiveWeeklyRemainingPercent is null
            && EffectivePrimaryRemainingPercent <= 0);

    public string FormatCompactBadgeSuffix()
    {
        if (IsForbidden)
        {
            return "受限";
        }

        if (EffectiveFiveHourRemainingPercent.HasValue)
        {
            if (EffectiveFiveHourRemainingPercent > 0 && EffectiveWeeklyRemainingPercent <= 0)
            {
                return $"5h {FormatPct(EffectiveFiveHourRemainingPercent)} · 周 0%";
            }

            return $"5h {FormatPct(EffectiveFiveHourRemainingPercent)}";
        }

        if (EffectivePrimaryRemainingPercent.HasValue)
        {
            return $"剩 {FormatPct(EffectivePrimaryRemainingPercent)}";
        }

        return string.IsNullOrWhiteSpace(SubscriptionTier) ? "已就绪" : SubscriptionTier;
    }

    public string FormatDetailedSummary()
    {
        if (IsForbidden)
        {
            return string.IsNullOrWhiteSpace(ForbiddenReason) ? "账号受限/需验证" : $"受限 ({ForbiddenReason})";
        }

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(SubscriptionTier))
        {
            parts.Add(SubscriptionTier);
        }

        if (EffectiveFiveHourRemainingPercent is { } fh)
        {
            var text = $"5h剩 {FormatPct(fh)}";
            if (FiveHourResetsAtUnix.HasValue && !HasWindowReset(FiveHourResetsAtUnix))
            {
                var resetLocal = DateTimeOffset.FromUnixTimeSeconds(FiveHourResetsAtUnix.Value).ToLocalTime();
                text += $" ({resetLocal:HH:mm}重置)";
            }

            parts.Add(text);
        }

        if (EffectiveWeeklyRemainingPercent is { } wk)
        {
            parts.Add($"周剩 {FormatPct(wk)}");
        }

        if (EffectiveFiveHourRemainingPercent is null
            && EffectiveWeeklyRemainingPercent is null
            && EffectivePrimaryRemainingPercent is { } prim)
        {
            var text = $"模型剩 {FormatPct(prim)}";
            if (PrimaryModelResetsAtUnix.HasValue && !HasWindowReset(PrimaryModelResetsAtUnix))
            {
                var resetLocal = DateTimeOffset.FromUnixTimeSeconds(PrimaryModelResetsAtUnix.Value).ToLocalTime();
                text += $" ({resetLocal:HH:mm}重置)";
            }

            parts.Add(text);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "额度未知";
    }

    private static string FormatPct(double? pct) =>
        pct is null ? "未知" : pct is > 0 and < 1 ? "<1%" : $"{pct:0}%";
}

internal static class AntigravityQuotaService
{
    public const string OfficialHubUserAgent =
        "antigravity/2.25.0 (aidev_client; os_type=windows; arch=amd64; cl=1003475615)";

    public const string LoadCodeAssistUserAgent =
        "antigravity/2.25.0 windows/amd64 google-api-nodejs-client/10.3.0";

    private const string LoadCodeAssistApiClient = "gl-node/22.21.1";

    private const string DailyBaseUrl = "https://daily-cloudcode-pa.googleapis.com";
    private const string ProdBaseUrl = "https://cloudcode-pa.googleapis.com";
    private const string SandboxBaseUrl = "https://daily-cloudcode-pa.sandbox.googleapis.com";

    private static readonly ConcurrentDictionary<string, AntigravityQuotaSnapshot> CachedByAccountKey =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(18)
        };
    }

    public static AntigravityQuotaSnapshot? GetCachedQuota(string? accountKey)
    {
        if (string.IsNullOrWhiteSpace(accountKey))
        {
            return null;
        }

        return CachedByAccountKey.TryGetValue(accountKey, out var q) ? q : null;
    }

    public static AntigravityQuotaSnapshot UpdateCachedQuota(string? accountKey, AntigravityQuotaSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(accountKey))
        {
            return snapshot;
        }

        CachedByAccountKey[accountKey] = snapshot;
        return snapshot;
    }

    public static async Task<AntigravityQuotaSnapshot?> ProbeLiveQuotaAsync(
        string accessToken,
        string? cachedProjectId = null,
        string? cachedTier = null,
        CancellationToken cancellationToken = default,
        bool? cachedIsGcpTos = null)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        var normalizedCachedProject = AntigravityVault.NormalizeProjectId(cachedProjectId);

        // 1. Load Code Assist metadata -> authoritative subscription tier, project_id, and usesGcpTos
        var meta = await FetchProjectMetadataAsync(
            accessToken,
            normalizedCachedProject,
            cachedIsGcpTos ?? false,
            cancellationToken).ConfigureAwait(false);
        var projectId = AntigravityVault.NormalizeProjectId(meta.ProjectId) ?? normalizedCachedProject;
        var tier = !string.IsNullOrWhiteSpace(meta.SubscriptionTier) ? meta.SubscriptionTier : cachedTier;
        var effectiveIsGcpTos = meta.IsGcpTos ?? cachedIsGcpTos;

        // 2. Retrieve grouped quota summary (5h + weekly windows)
        var summaryResult = await FetchQuotaSummaryAsync(
            accessToken,
            projectId,
            effectiveIsGcpTos == true,
            cancellationToken).ConfigureAwait(false);
        if (summaryResult.IsForbidden)
        {
            return new AntigravityQuotaSnapshot(
                FiveHourRemainingPercent: 0,
                FiveHourResetsAtUnix: null,
                WeeklyRemainingPercent: 0,
                WeeklyResetsAtUnix: null,
                PrimaryModelRemainingPercent: 0,
                PrimaryModelResetsAtUnix: null,
                SubscriptionTier: tier,
                ProjectId: projectId,
                IsForbidden: true,
                ForbiddenReason: summaryResult.ForbiddenReason,
                SampledAtUtc: DateTime.UtcNow,
                IsGcpTos: effectiveIsGcpTos);
        }

        // 3. Fallback / supplement with fetchAvailableModels
        var modelsResult = await FetchAvailableModelsQuotaAsync(
            accessToken,
            projectId,
            effectiveIsGcpTos == true,
            cancellationToken).ConfigureAwait(false);
        if (modelsResult.IsForbidden)
        {
            return new AntigravityQuotaSnapshot(
                FiveHourRemainingPercent: 0,
                FiveHourResetsAtUnix: null,
                WeeklyRemainingPercent: 0,
                WeeklyResetsAtUnix: null,
                PrimaryModelRemainingPercent: 0,
                PrimaryModelResetsAtUnix: null,
                SubscriptionTier: tier,
                ProjectId: projectId,
                IsForbidden: true,
                ForbiddenReason: modelsResult.ForbiddenReason,
                SampledAtUtc: DateTime.UtcNow,
                IsGcpTos: effectiveIsGcpTos);
        }

        if (summaryResult.Buckets.Count == 0
            && modelsResult.PrimaryRemainingPercent is null
            && tier is null
            && projectId is null
            && effectiveIsGcpTos is null)
        {
            return null;
        }

        var (fiveHourPct, fiveHourReset, weeklyPct, weeklyReset) = SummarizeBuckets(summaryResult.Buckets);

        return new AntigravityQuotaSnapshot(
            FiveHourRemainingPercent: fiveHourPct,
            FiveHourResetsAtUnix: fiveHourReset,
            WeeklyRemainingPercent: weeklyPct,
            WeeklyResetsAtUnix: weeklyReset,
            PrimaryModelRemainingPercent: modelsResult.PrimaryRemainingPercent,
            PrimaryModelResetsAtUnix: modelsResult.PrimaryResetsAtUnix,
            SubscriptionTier: tier,
            ProjectId: projectId,
            IsForbidden: false,
            ForbiddenReason: null,
            SampledAtUtc: DateTime.UtcNow,
            Buckets: summaryResult.Buckets,
            IsGcpTos: effectiveIsGcpTos);
    }

    public static async Task<AntigravityProjectMetadata> FetchProjectMetadataAsync(
        string accessToken,
        string? preferredProjectId = null,
        bool isGcpTosHint = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new AntigravityProjectMetadata(null, null, null);
        }

        var validProject = AntigravityVault.NormalizeProjectId(preferredProjectId);
        var metadataObj = new Dictionary<string, object?>
        {
            ["ideName"] = "antigravity",
            ["ideType"] = "ANTIGRAVITY",
            ["ideVersion"] = "2.25.0",
            ["platform"] = "WINDOWS_AMD64",
            ["updateChannel"] = "stable",
            ["pluginType"] = "GEMINI"
        };
        if (validProject is not null)
        {
            metadataObj["duetProject"] = validProject;
        }

        var payloadObj = new Dictionary<string, object?>
        {
            ["metadata"] = metadataObj,
            ["mode"] = "FULL_ELIGIBILITY_CHECK"
        };
        if (validProject is not null)
        {
            payloadObj["cloudaicompanionProject"] = validProject;
        }

        var body = JsonSerializer.Serialize(payloadObj);
        foreach (var baseUrl in ResolveBaseUrls(isGcpTosHint, validProject))
        {
            try
            {
                using var req = BuildLoadCodeAssistRequest($"{baseUrl}/v1internal:loadCodeAssist", accessToken, body);
                using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    continue;
                }

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (TryParseLoadCodeAssistResponse(json, out var projectId, out var tier, out var isGcpTos))
                {
                    return new AntigravityProjectMetadata(projectId, tier, isGcpTos);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
            }
        }

        return new AntigravityProjectMetadata(null, null, null);
    }

    private static string[] ResolveBaseUrls(bool isGcpTos, string? validProjectId) =>
        isGcpTos && !string.IsNullOrWhiteSpace(validProjectId)
            ? [ProdBaseUrl, DailyBaseUrl, SandboxBaseUrl]
            : [DailyBaseUrl, ProdBaseUrl, SandboxBaseUrl];

    private static async Task<(List<AntigravityQuotaBucket> Buckets, bool IsForbidden, string? ForbiddenReason)> FetchQuotaSummaryAsync(
        string accessToken,
        string? projectId,
        bool isGcpTos,
        CancellationToken ct)
    {
        var validProject = AntigravityVault.NormalizeProjectId(projectId);
        var body = validProject is null
            ? "{}"
            : JsonSerializer.Serialize(new { project = validProject });

        foreach (var baseUrl in ResolveBaseUrls(isGcpTos, validProject))
        {
            try
            {
                using var req = BuildPostRequest($"{baseUrl}/v1internal:retrieveUserQuotaSummary", accessToken, body);
                using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    var reason = ClassifyForbiddenReason(text);
                    if (reason is not null)
                    {
                        return ([], true, reason);
                    }

                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    continue;
                }

                var buckets = ParseQuotaSummaryResponse(text);
                if (buckets.Count > 0)
                {
                    return (buckets, false, null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
            }
        }

        return ([], false, null);
    }

    private static async Task<(double? PrimaryRemainingPercent, long? PrimaryResetsAtUnix, bool IsForbidden, string? ForbiddenReason)> FetchAvailableModelsQuotaAsync(
        string accessToken,
        string? projectId,
        bool isGcpTos,
        CancellationToken ct)
    {
        var validProject = AntigravityVault.NormalizeProjectId(projectId);
        var body = validProject is null
            ? "{}"
            : JsonSerializer.Serialize(new { project = validProject });

        foreach (var baseUrl in ResolveBaseUrls(isGcpTos, validProject))
        {
            try
            {
                using var req = BuildPostRequest($"{baseUrl}/v1internal:fetchAvailableModels", accessToken, body);
                using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    return (null, null, true, ClassifyForbiddenReason(text) ?? "403 Forbidden");
                }

                if (!resp.IsSuccessStatusCode)
                {
                    continue;
                }

                if (TryParseAvailableModelsResponse(text, out var pct, out var resetUnix))
                {
                    return (pct, resetUnix, false, null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
            }
        }

        return (null, null, false, null);
    }

    internal static bool TryParseLoadCodeAssistResponse(string json, out string? projectId, out string? tier) =>
        TryParseLoadCodeAssistResponse(json, out projectId, out tier, out _);

    internal static bool TryParseLoadCodeAssistResponse(
        string json,
        out string? projectId,
        out string? tier,
        out bool? isGcpTos)
    {
        projectId = null;
        tier = null;
        isGcpTos = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("cloudaicompanionProject", out var projEl))
            {
                string? rawProj = projEl.ValueKind switch
                {
                    JsonValueKind.String => projEl.GetString(),
                    JsonValueKind.Object => ReadString(projEl, "id"),
                    _ => null
                };
                projectId = AntigravityVault.NormalizeProjectId(rawProj);
            }

            var rawTier = ExtractTierIdOrName(root, "paidTier")
                ?? ExtractTierIdOrName(root, "currentTier")
                ?? ExtractDefaultAllowedTier(root)
                ?? "free-tier";

            tier = NormalizeSubscriptionTier(rawTier);
            isGcpTos = ExtractCurrentGcpTos(root);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static List<AntigravityQuotaBucket> ParseQuotaSummaryResponse(string json)
    {
        var result = new List<AntigravityQuotaBucket>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var group in groups.EnumerateArray())
            {
                var groupName = ReadString(group, "displayName");
                if (!group.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var bucket in buckets.EnumerateArray())
                {
                    var bucketId = ReadString(bucket, "bucketId") ?? string.Empty;
                    var window = ReadString(bucket, "window") ?? string.Empty;
                    var resetTimeStr = ReadString(bucket, "resetTime");
                    var displayName = ReadString(bucket, "displayName") ?? groupName;

                    double? remainingFraction = null;
                    if (bucket.TryGetProperty("remainingFraction", out var rfEl)
                        && rfEl.ValueKind == JsonValueKind.Number
                        && rfEl.TryGetDouble(out var rfVal))
                    {
                        remainingFraction = Math.Clamp(rfVal, 0.0, 1.0);
                    }
                    else if (!string.IsNullOrWhiteSpace(resetTimeStr)
                        || (!string.IsNullOrWhiteSpace(bucketId) && !string.IsNullOrWhiteSpace(window)))
                    {
                        // Proto3 JSON omits zero-valued float fields: an exhausted bucket carries resetTime/window without remainingFraction.
                        remainingFraction = 0.0;
                    }

                    if (!remainingFraction.HasValue)
                    {
                        continue;
                    }

                    long? resetsAtUnix = null;
                    if (!string.IsNullOrWhiteSpace(resetTimeStr)
                        && DateTimeOffset.TryParse(resetTimeStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    {
                        resetsAtUnix = dto.ToUnixTimeSeconds();
                    }

                    result.Add(new AntigravityQuotaBucket(
                        bucketId,
                        window,
                        Math.Round(remainingFraction.Value * 100.0, 1),
                        resetsAtUnix,
                        displayName));
                }
            }
        }
        catch
        {
        }

        return result;
    }

    internal static bool TryParseAvailableModelsResponse(
        string json,
        out double? primaryRemainingPercent,
        out long? primaryResetsAtUnix)
    {
        primaryRemainingPercent = null;
        primaryResetsAtUnix = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            double? minPct = null;
            long? earliestReset = null;
            foreach (var prop in models.EnumerateObject())
            {
                var nameLower = prop.Name.ToLowerInvariant();
                if (nameLower.Contains("disabled") || nameLower.StartsWith("chat_") || nameLower.Contains("worker-agy"))
                {
                    continue;
                }

                if (prop.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (prop.Value.TryGetProperty("disabled", out var disEl) && disEl.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (!prop.Value.TryGetProperty("quotaInfo", out var qi) || qi.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var resetStr = ReadString(qi, "resetTime");
                double? pct = null;
                if (qi.TryGetProperty("remainingFraction", out var rfEl)
                    && rfEl.ValueKind == JsonValueKind.Number
                    && rfEl.TryGetDouble(out var rfVal))
                {
                    pct = Math.Round(Math.Clamp(rfVal, 0.0, 1.0) * 100.0, 1);
                }
                else if (!string.IsNullOrWhiteSpace(resetStr))
                {
                    pct = 0.0;
                }

                if (!pct.HasValue)
                {
                    continue;
                }

                long? resetUnix = null;
                if (!string.IsNullOrWhiteSpace(resetStr)
                    && DateTimeOffset.TryParse(resetStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                {
                    resetUnix = dto.ToUnixTimeSeconds();
                }

                if (minPct is null || pct.Value < minPct.Value)
                {
                    minPct = pct.Value;
                    earliestReset = resetUnix;
                }
            }

            if (minPct.HasValue)
            {
                primaryRemainingPercent = minPct;
                primaryResetsAtUnix = earliestReset;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    internal static (double? FiveHourPct, long? FiveHourReset, double? WeeklyPct, long? WeeklyReset) SummarizeBuckets(
        IReadOnlyList<AntigravityQuotaBucket> buckets)
    {
        double? fiveHourPct = null;
        long? fiveHourReset = null;
        double? weeklyPct = null;
        long? weeklyReset = null;

        foreach (var b in buckets)
        {
            var win = b.Window.ToLowerInvariant();
            var bid = b.BucketId.ToLowerInvariant();
            var is5h = win.Contains("5h") || bid.Contains("5h") || win.Contains("hour") || bid.Contains("hour");
            var isWeekly = win.Contains("week") || bid.Contains("week") || win.Contains("7d") || bid.Contains("7d");

            if (is5h)
            {
                if (fiveHourPct is null || b.RemainingPercent < fiveHourPct.Value)
                {
                    fiveHourPct = b.RemainingPercent;
                    fiveHourReset = b.ResetsAtUnix;
                }
            }
            else if (isWeekly)
            {
                if (weeklyPct is null || b.RemainingPercent < weeklyPct.Value)
                {
                    weeklyPct = b.RemainingPercent;
                    weeklyReset = b.ResetsAtUnix;
                }
            }
        }

        return (fiveHourPct, fiveHourReset, weeklyPct, weeklyReset);
    }

    public static string NormalizeSubscriptionTier(string raw)
    {
        var lower = raw.Trim().ToLowerInvariant();
        if (lower.Contains("ultra")) return "ULTRA";
        if (lower.Contains("pro") || lower.Contains("enterprise")) return "PRO";
        if (lower.Contains("plus")) return "PLUS";
        return "FREE";
    }

    private static string? ClassifyForbiddenReason(string body)
    {
        var lower = body.ToLowerInvariant();
        if (lower.Contains("tos_violation") || lower.Contains("terms of service") || lower.Contains("suspended"))
        {
            return "账号已被封禁 (TOS)";
        }

        if (lower.Contains("validation_required") || lower.Contains("validation_url") || lower.Contains("verify your account"))
        {
            return "需要人机验证";
        }

        if (lower.Contains("not eligible") || lower.Contains("location") || lower.Contains("region"))
        {
            return "地区不支持";
        }

        return null;
    }

    private static HttpRequestMessage BuildLoadCodeAssistRequest(string url, string accessToken, string jsonBody)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.TryAddWithoutValidation("User-Agent", LoadCodeAssistUserAgent);
        req.Headers.TryAddWithoutValidation("x-goog-api-client", LoadCodeAssistApiClient);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        return req;
    }

    private static HttpRequestMessage BuildPostRequest(string url, string accessToken, string jsonBody)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.TryAddWithoutValidation("User-Agent", OfficialHubUserAgent);
        return req;
    }

    private static bool? ExtractCurrentGcpTos(JsonElement root)
    {
        if (root.TryGetProperty("currentTier", out var currentTier) && currentTier.ValueKind == JsonValueKind.Object)
        {
            if (TryReadBool(currentTier, "usesGcpTos", out var currentTos))
            {
                return currentTos;
            }

            var currentId = ReadString(currentTier, "id");
            if (!string.IsNullOrWhiteSpace(currentId)
                && root.TryGetProperty("allowedTiers", out var allowed)
                && allowed.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in allowed.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && string.Equals(ReadString(item, "id"), currentId, StringComparison.OrdinalIgnoreCase)
                        && TryReadBool(item, "usesGcpTos", out var matchedTos))
                    {
                        return matchedTos;
                    }
                }
            }
        }

        if (root.TryGetProperty("paidTier", out var paidTier)
            && paidTier.ValueKind == JsonValueKind.Object
            && TryReadBool(paidTier, "usesGcpTos", out var paidTos))
        {
            return paidTos;
        }

        return null;
    }

    private static bool TryReadBool(JsonElement obj, string propName, out bool value)
    {
        value = false;
        if (obj.TryGetProperty(propName, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }

        return false;
    }

    private static string? ExtractTierIdOrName(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out var obj) || obj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ReadString(obj, "id") ?? ReadString(obj, "name");
    }

    private static string? ExtractDefaultAllowedTier(JsonElement root)
    {
        if (!root.TryGetProperty("allowedTiers", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = ReadString(item, "id");
            var isDef = item.TryGetProperty("isDefault", out var dEl) && dEl.ValueKind == JsonValueKind.True;
            if (isDef || string.Equals(id, "free-tier", StringComparison.OrdinalIgnoreCase))
            {
                return id ?? ReadString(item, "name");
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;
}
