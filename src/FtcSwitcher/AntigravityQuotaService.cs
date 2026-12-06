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
    IReadOnlyList<AntigravityQuotaBucket>? Buckets = null)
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
        "antigravity/hub/2.33.0 (aidev_client; os_type=windows; arch=amd64; cl=1023160026)";

    private static readonly string[] LoadCodeAssistEndpoints =
    [
        "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist",
        "https://daily-cloudcode-pa.sandbox.googleapis.com/v1internal:loadCodeAssist",
        "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist"
    ];

    private static readonly string[] QuotaSummaryEndpoints =
    [
        "https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary",
        "https://daily-cloudcode-pa.sandbox.googleapis.com/v1internal:retrieveUserQuotaSummary"
    ];

    private static readonly string[] FetchModelsEndpoints =
    [
        "https://daily-cloudcode-pa.googleapis.com/v1internal:fetchAvailableModels",
        "https://daily-cloudcode-pa.sandbox.googleapis.com/v1internal:fetchAvailableModels"
    ];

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
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        // 1. Load Code Assist metadata -> authoritative subscription tier + project_id
        var (freshProjectId, freshTier) = await FetchProjectAndTierAsync(accessToken, cancellationToken).ConfigureAwait(false);
        var projectId = !string.IsNullOrWhiteSpace(freshProjectId) ? freshProjectId : cachedProjectId;
        var tier = !string.IsNullOrWhiteSpace(freshTier) ? freshTier : cachedTier;

        // 2. Retrieve grouped quota summary (5h + weekly windows)
        var summaryResult = await FetchQuotaSummaryAsync(accessToken, projectId, cancellationToken).ConfigureAwait(false);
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
                SampledAtUtc: DateTime.UtcNow);
        }

        // 3. Fallback / supplement with fetchAvailableModels
        var modelsResult = await FetchAvailableModelsQuotaAsync(accessToken, projectId, cancellationToken).ConfigureAwait(false);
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
                SampledAtUtc: DateTime.UtcNow);
        }

        if (summaryResult.Buckets.Count == 0 && modelsResult.PrimaryRemainingPercent is null && tier is null && projectId is null)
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
            Buckets: summaryResult.Buckets);
    }

    private static async Task<(string? ProjectId, string? Tier)> FetchProjectAndTierAsync(
        string accessToken,
        CancellationToken ct)
    {
        const string body = "{\"metadata\":{\"ideType\":\"ANTIGRAVITY\"}}";
        foreach (var ep in LoadCodeAssistEndpoints)
        {
            try
            {
                using var req = BuildPostRequest(ep, accessToken, body);
                using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    continue;
                }

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (TryParseLoadCodeAssistResponse(json, out var projectId, out var tier))
                {
                    return (projectId, tier);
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

        return (null, null);
    }

    private static async Task<(List<AntigravityQuotaBucket> Buckets, bool IsForbidden, string? ForbiddenReason)> FetchQuotaSummaryAsync(
        string accessToken,
        string? projectId,
        CancellationToken ct)
    {
        var body = string.IsNullOrWhiteSpace(projectId)
            ? "{}"
            : JsonSerializer.Serialize(new { project = projectId });

        foreach (var ep in QuotaSummaryEndpoints)
        {
            try
            {
                using var req = BuildPostRequest(ep, accessToken, body);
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
        CancellationToken ct)
    {
        var body = string.IsNullOrWhiteSpace(projectId)
            ? "{}"
            : JsonSerializer.Serialize(new { project = projectId });

        foreach (var ep in FetchModelsEndpoints)
        {
            try
            {
                using var req = BuildPostRequest(ep, accessToken, body);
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

    internal static bool TryParseLoadCodeAssistResponse(string json, out string? projectId, out string? tier)
    {
        projectId = null;
        tier = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("cloudaicompanionProject", out var projEl) && projEl.ValueKind == JsonValueKind.String)
            {
                var p = projEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(p))
                {
                    projectId = p;
                }
            }

            var rawTier = ExtractTierIdOrName(root, "paidTier")
                ?? ExtractTierIdOrName(root, "currentTier")
                ?? ExtractDefaultAllowedTier(root)
                ?? "free-tier";

            tier = NormalizeSubscriptionTier(rawTier);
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
