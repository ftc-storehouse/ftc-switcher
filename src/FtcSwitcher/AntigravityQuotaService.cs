using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AntigravityQuotaBucket(string BucketId, string Window, double RemainingPercent, long? ResetsAtUnix, string? DisplayName);
internal sealed record AntigravityProjectMetadata(
    string? ProjectId,
    string? SubscriptionTier,
    bool? IsGcpTos,
    long? AvailableAiCredits = null,
    string? ValidationUrl = null,
    string? IneligibleReason = null,
    HttpStatusCode? ErrorStatusCode = null,
    TimeSpan? RetryAfter = null,
    bool IsForbidden = false);

internal sealed record AntigravityQuotaSnapshot(
    double? FiveHourRemainingPercent, long? FiveHourResetsAtUnix, double? WeeklyRemainingPercent, long? WeeklyResetsAtUnix,
    double? PrimaryModelRemainingPercent, long? PrimaryModelResetsAtUnix, string? SubscriptionTier, string? ProjectId,
    bool IsForbidden, string? ForbiddenReason, DateTime SampledAtUtc, IReadOnlyList<AntigravityQuotaBucket>? Buckets = null,
    bool? IsGcpTos = null, long? AvailableAiCredits = null, string? ValidationUrl = null)
{
    private static bool HasReset(long? unix) => unix is { } r && r <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static string NormalizeBucketGroupKey(AntigravityQuotaBucket b)
    {
        var key = (b.BucketId ?? "").Trim().ToLowerInvariant();
        var win = (b.Window ?? "").Trim().ToLowerInvariant();
        if (win.Length > 0 && key.EndsWith(win, StringComparison.Ordinal)) key = key[..^win.Length].TrimEnd(':', '-', '_');
        else if (key.EndsWith(":5h") || key.EndsWith("-5h")) key = key[..^3];
        else if (key.EndsWith(":weekly") || key.EndsWith("-weekly")) key = key[..^7];
        if (key == "3p" || key.Contains("claude") || b.DisplayName?.Contains("claude", StringComparison.OrdinalIgnoreCase) == true) return "claude";
        if (key is "gemini-carbon-wtu" or "gemini-carbon" || key.Contains("carbon")) return "carbon";
        return key.Contains("gemini") || b.DisplayName?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true ? "gemini" : key;
    }

    public static bool IsFiveHourBucket(AntigravityQuotaBucket b) => (b.Window ?? "").Contains("5h", StringComparison.OrdinalIgnoreCase) || (b.BucketId ?? "").Contains("5h", StringComparison.OrdinalIgnoreCase) || (b.Window ?? "").Contains("hour", StringComparison.OrdinalIgnoreCase) || (b.BucketId ?? "").Contains("hour", StringComparison.OrdinalIgnoreCase);
    public static bool IsWeeklyBucket(AntigravityQuotaBucket b) => (b.Window ?? "").Contains("week", StringComparison.OrdinalIgnoreCase) || (b.BucketId ?? "").Contains("week", StringComparison.OrdinalIgnoreCase) || (b.Window ?? "").Contains("7d", StringComparison.OrdinalIgnoreCase) || (b.BucketId ?? "").Contains("7d", StringComparison.OrdinalIgnoreCase);
    public static bool IsClaudeBucket(AntigravityQuotaBucket b) => NormalizeBucketGroupKey(b).Equals("claude", StringComparison.OrdinalIgnoreCase);

    public AntigravityQuotaBucket? FindGroupBucket(string groupKey, bool weekly) =>
        Buckets?.FirstOrDefault(b => NormalizeBucketGroupKey(b).Equals(groupKey, StringComparison.OrdinalIgnoreCase) && (weekly ? IsWeeklyBucket(b) : IsFiveHourBucket(b)));

    public AntigravityQuotaBucket? GetGeminiFiveHourBucket() => FindGroupBucket("gemini", false);
    public AntigravityQuotaBucket? GetGeminiWeeklyBucket() => FindGroupBucket("gemini", true);
    public AntigravityQuotaBucket? GetClaudeFiveHourBucket() => FindGroupBucket("claude", false);
    public AntigravityQuotaBucket? GetClaudeWeeklyBucket() => FindGroupBucket("claude", true);

    public static double GetEffectiveBucketPercent(AntigravityQuotaBucket b) => HasReset(b.ResetsAtUnix) ? 100.0 : Math.Clamp(b.RemainingPercent, 0, 100);

    public static string FormatResetCountdown(long? resetsAtUnix)
    {
        if (!resetsAtUnix.HasValue || resetsAtUnix.Value <= 0) return "已重置";
        var diff = resetsAtUnix.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (diff <= 0) return "已重置";
        var ts = TimeSpan.FromSeconds(diff);
        return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours}h {ts.Minutes}m" : ts.TotalHours >= 1 ? $"{ts.Hours}h {ts.Minutes}m" : $"{Math.Max(1, ts.Minutes)}m";
    }

    public double ComputeCompositeScore()
    {
        if (IsForbidden) return -1;
        var vals = new[] { GetGeminiFiveHourBucket(), GetGeminiWeeklyBucket(), GetClaudeFiveHourBucket(), GetClaudeWeeklyBucket() }.Where(b => b is not null).Select(b => GetEffectiveBucketPercent(b!)).ToList();
        if (vals.Count > 0) return vals.Average();
        if (EffectiveFiveHourRemainingPercent.HasValue) vals.Add(EffectiveFiveHourRemainingPercent.Value);
        if (EffectiveWeeklyRemainingPercent.HasValue) vals.Add(EffectiveWeeklyRemainingPercent.Value);
        return vals.Count > 0 ? vals.Average() : (EffectivePrimaryRemainingPercent ?? -1);
    }

    public double? EffectiveFiveHourRemainingPercent => FiveHourRemainingPercent.HasValue ? (HasReset(FiveHourResetsAtUnix) ? 100.0 : Math.Clamp(FiveHourRemainingPercent.Value, 0, 100)) : null;
    public double? EffectiveWeeklyRemainingPercent => WeeklyRemainingPercent.HasValue ? (HasReset(WeeklyResetsAtUnix) ? 100.0 : Math.Clamp(WeeklyRemainingPercent.Value, 0, 100)) : null;

    /// <summary>
    /// 5h remaining percent used for health and auto-failover checks.
    /// Prefers non-Claude (Gemini / Carbon) 5h buckets when present so an exhausted Claude quota never triggers false failover.
    /// </summary>
    public double? EffectiveNonClaudeFiveHourRemainingPercent
    {
        get
        {
            if (Buckets is { Count: > 0 })
            {
                var nonClaudeFh = Buckets.Where(b => IsFiveHourBucket(b) && !IsClaudeBucket(b)).ToList();
                if (nonClaudeFh.Count > 0)
                    return nonClaudeFh.Min(GetEffectiveBucketPercent);
            }
            return EffectiveFiveHourRemainingPercent;
        }
    }

    /// <summary>
    /// Weekly remaining percent used for health and auto-failover checks.
    /// Explicitly EXCLUDES Claude (3p) weekly buckets so Claude weekly exhaustion NEVER causes false account failovers!
    /// </summary>
    public double? EffectiveNonClaudeWeeklyRemainingPercent
    {
        get
        {
            if (Buckets is { Count: > 0 })
            {
                var nonClaudeWk = Buckets.Where(b => IsWeeklyBucket(b) && !IsClaudeBucket(b)).ToList();
                if (nonClaudeWk.Count > 0)
                    return nonClaudeWk.Min(GetEffectiveBucketPercent);
                // If weekly buckets exist in Buckets but all of them belong to Claude, intentionally ignore them!
                if (Buckets.Any(IsWeeklyBucket))
                    return null;
            }
            return EffectiveWeeklyRemainingPercent;
        }
    }

    public double? EffectivePrimaryRemainingPercent
    {
        get
        {
            var fh = EffectiveNonClaudeFiveHourRemainingPercent;
            var wk = EffectiveNonClaudeWeeklyRemainingPercent;
            var list = new List<double>(3);
            if (fh.HasValue) list.Add(fh.Value);
            if (wk.HasValue) list.Add(wk.Value);
            // Only incorporate PrimaryModelRemainingPercent when bucket summary is absent or non-Claude buckets weren't provided,
            // so a 0% Claude model entry in fetchAvailableModels never drags down healthy Gemini accounts.
            bool hasNonClaudeBucketBreakdown = Buckets is { Count: > 0 } && (fh.HasValue || wk.HasValue);
            if (!hasNonClaudeBucketBreakdown && PrimaryModelRemainingPercent.HasValue)
                list.Add(HasReset(PrimaryModelResetsAtUnix) ? 100.0 : Math.Clamp(PrimaryModelRemainingPercent.Value, 0, 100));
            return list.Count > 0 ? list.Min() : null;
        }
    }

    /// <summary>
    /// Triggers auto-failover when forbidden, 5h quota is 0%, or non-Claude (Gemini) weekly quota is 0%.
    /// Explicitly ignores Claude weekly quota to avoid false switches.
    /// </summary>
    public bool IsQuotaExhausted
    {
        get
        {
            if (IsForbidden) return true;
            var fh = EffectiveNonClaudeFiveHourRemainingPercent;
            var wk = EffectiveNonClaudeWeeklyRemainingPercent;
            if (fh <= 0 || wk <= 0) return true;
            return fh is null && wk is null && EffectivePrimaryRemainingPercent <= 0;
        }
    }

    public string FormatCompactBadgeSuffix()
    {
        if (IsForbidden) return "受限";
        var fh = EffectiveNonClaudeFiveHourRemainingPercent ?? EffectiveFiveHourRemainingPercent;
        var wk = EffectiveNonClaudeWeeklyRemainingPercent;
        if (fh.HasValue)
            return fh > 0 && wk <= 0 ? $"5h {Fmt(fh)} · 周 0%" : $"5h {Fmt(fh)}";
        return EffectivePrimaryRemainingPercent.HasValue ? $"剩 {Fmt(EffectivePrimaryRemainingPercent)}" : string.IsNullOrWhiteSpace(SubscriptionTier) ? "已就绪" : SubscriptionTier;
    }

    public string FormatMenuQuotaSuffix()
    {
        if (IsForbidden) return "受限";
        var parts = new List<string>(2);
        if (EffectiveFiveHourRemainingPercent is { } fh) parts.Add($"5h {Fmt(fh)}");
        else if (EffectivePrimaryRemainingPercent is { } prim) parts.Add($"剩 {Fmt(prim)}");

        var gw = GetGeminiWeeklyBucket();
        var cw = GetClaudeWeeklyBucket();
        if (gw is not null && cw is not null)
        {
            var gp = GetEffectiveBucketPercent(gw);
            var cp = GetEffectiveBucketPercent(cw);
            parts.Add(Math.Round(gp) != Math.Round(cp) ? $"周 G{Fmt(gp)}/C{Fmt(cp)}" : $"周 {Fmt(Math.Min(gp, cp))}");
        }
        else if (gw is not null || cw is not null)
        {
            parts.Add($"周 {Fmt(GetEffectiveBucketPercent((gw ?? cw)!))}");
        }
        else if (EffectiveWeeklyRemainingPercent is { } wk)
        {
            parts.Add($"周 {Fmt(wk)}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : (string.IsNullOrWhiteSpace(SubscriptionTier) ? "已就绪" : SubscriptionTier);
    }

    public string FormatDetailedSummary()
    {
        if (IsForbidden) return string.IsNullOrWhiteSpace(ForbiddenReason) ? "账号受限/需验证" : $"受限 ({ForbiddenReason})";
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(SubscriptionTier)) parts.Add(SubscriptionTier);
        if (EffectiveFiveHourRemainingPercent is { } fh) parts.Add($"5h剩 {Fmt(fh)}" + (FiveHourResetsAtUnix.HasValue && !HasReset(FiveHourResetsAtUnix) ? $" ({DateTimeOffset.FromUnixTimeSeconds(FiveHourResetsAtUnix.Value).ToLocalTime():HH:mm}重置)" : ""));
        var gw = GetGeminiWeeklyBucket();
        var cw = GetClaudeWeeklyBucket();
        if (gw is not null && cw is not null && Math.Round(GetEffectiveBucketPercent(gw)) != Math.Round(GetEffectiveBucketPercent(cw)))
            parts.Add($"周剩 G{Fmt(GetEffectiveBucketPercent(gw))}/C{Fmt(GetEffectiveBucketPercent(cw))}");
        else if (EffectiveNonClaudeWeeklyRemainingPercent is { } nwk)
            parts.Add($"周剩 {Fmt(nwk)}");
        else if (EffectiveWeeklyRemainingPercent is { } wk)
            parts.Add($"周剩 {Fmt(wk)}");
        if (EffectiveFiveHourRemainingPercent is null && EffectiveWeeklyRemainingPercent is null && EffectivePrimaryRemainingPercent is { } prim)
            parts.Add($"模型剩 {Fmt(prim)}" + (PrimaryModelResetsAtUnix.HasValue && !HasReset(PrimaryModelResetsAtUnix) ? $" ({DateTimeOffset.FromUnixTimeSeconds(PrimaryModelResetsAtUnix.Value).ToLocalTime():HH:mm}重置)" : ""));
        return parts.Count > 0 ? string.Join(" · ", parts) : "额度未知";
    }

    private static string Fmt(double? p) => p is null ? "未知" : p is > 0 and < 1 ? "<1%" : $"{p:0}%";
}

internal static class AntigravityQuotaService
{
    public const string OfficialHubUserAgent = "antigravity/2.25.0 (aidev_client; os_type=windows; arch=amd64; cl=1003475615)";
    public const string LoadCodeAssistUserAgent = "antigravity/2.25.0 windows/amd64 google-api-nodejs-client/10.3.0";
    private const string DailyBaseUrl = "https://daily-cloudcode-pa.googleapis.com", ProdBaseUrl = "https://cloudcode-pa.googleapis.com";

    private static readonly ConcurrentDictionary<string, AntigravityQuotaSnapshot> CachedByKey = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), UseProxy = true, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = TimeSpan.FromSeconds(18) };
    internal static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TestHttpHandlerOverride { get; set; }

    private static Task<HttpResponseMessage> SendHttpAsync(HttpRequestMessage req, CancellationToken ct) =>
        TestHttpHandlerOverride is { } h ? h(req, ct) : SharedHttp.SendAsync(req, ct);

    public static AntigravityQuotaSnapshot? GetCachedQuota(string? key) => !string.IsNullOrWhiteSpace(key) && CachedByKey.TryGetValue(key, out var q) ? q : null;
    public static AntigravityQuotaSnapshot UpdateCachedQuota(string? key, AntigravityQuotaSnapshot s) => string.IsNullOrWhiteSpace(key) ? s : (CachedByKey[key] = s);

    public static void ClearCachedForbiddenState(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (CachedByKey.TryGetValue(key, out var existing) && (existing.IsForbidden || !string.IsNullOrWhiteSpace(existing.ValidationUrl)))
        {
            CachedByKey[key] = existing with { IsForbidden = false, ForbiddenReason = null, ValidationUrl = null };
        }
    }

    public static Task<AntigravityQuotaSnapshot?> ProbeLiveQuotaAsync(
        string accessToken,
        string? cachedProjectId = null,
        string? cachedTier = null,
        CancellationToken ct = default,
        bool? cachedIsGcpTos = null) =>
        ProbeLiveQuotaWithDetailsAsync(accessToken, cachedProjectId, cachedTier, ct, cachedIsGcpTos, null, null, false)
            .ContinueWith(t => t.Result.Snapshot, TaskContinuationOptions.ExecuteSynchronously);

    internal sealed record AntigravityQuotaProbeOutcome(
        AntigravityQuotaSnapshot? Snapshot,
        bool MetadataRefreshed,
        HttpStatusCode? ErrorStatusCode = null,
        TimeSpan? RetryAfter = null,
        string? ErrorMessage = null);

    internal static async Task<AntigravityQuotaProbeOutcome> ProbeLiveQuotaWithDetailsAsync(
        string accessToken,
        string? cachedProjectId = null,
        string? cachedTier = null,
        CancellationToken ct = default,
        bool? cachedIsGcpTos = null,
        DateTime? metadataSyncedAtUtc = null,
        string? accountKeyForGuard = null,
        bool forceMetadataRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) return new(null, false);
        var normCachedProj = AntigravityVault.NormalizeProjectId(cachedProjectId);
        var hasFreshMetadata = !forceMetadataRefresh
            && normCachedProj is not null
            && !string.IsNullOrWhiteSpace(cachedTier)
            && cachedIsGcpTos.HasValue
            && metadataSyncedAtUtc.HasValue
            && (QuotaRequestGuard.UtcNow - metadataSyncedAtUtc.Value) < QuotaRequestGuard.MetadataCacheTtl;

        var proj = normCachedProj;
        var tier = cachedTier;
        var isGcp = cachedIsGcpTos;
        long? credits = null;
        string? valUrl = null;
        string? ineligibleReason = null;
        bool metadataRefreshed = false;

        if (!hasFreshMetadata)
        {
            var meta = await FetchProjectMetadataAsync(accessToken, normCachedProj, cachedIsGcpTos ?? false, ct).ConfigureAwait(false);
            if (meta.ErrorStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests || (int?)meta.ErrorStatusCode >= 500)
            {
                RecordHttpGuardFeedback(accountKeyForGuard, meta.ErrorStatusCode, meta.RetryAfter, meta.IneligibleReason);
                return new(null, false, meta.ErrorStatusCode, meta.RetryAfter, meta.IneligibleReason ?? $"HTTP {(int)meta.ErrorStatusCode.Value}");
            }
            if (meta.IsForbidden)
            {
                var forbSnap = new AntigravityQuotaSnapshot(0, null, 0, null, 0, null, tier, proj, true, meta.IneligibleReason ?? "403 Forbidden", QuotaRequestGuard.UtcNow, null, isGcp, meta.AvailableAiCredits, meta.ValidationUrl);
                if (!string.IsNullOrWhiteSpace(accountKeyForGuard))
                    QuotaRequestGuard.RecordHardLock("antigravity", accountKeyForGuard, forbSnap.ForbiddenReason ?? "403 Forbidden");
                return new(forbSnap, false, HttpStatusCode.Forbidden, null, forbSnap.ForbiddenReason);
            }
            proj = AntigravityVault.NormalizeProjectId(meta.ProjectId) ?? normCachedProj;
            tier = !string.IsNullOrWhiteSpace(meta.SubscriptionTier) ? meta.SubscriptionTier : cachedTier;
            isGcp = meta.IsGcpTos ?? cachedIsGcpTos;
            credits = meta.AvailableAiCredits;
            valUrl = meta.ValidationUrl;
            ineligibleReason = meta.IneligibleReason;
            metadataRefreshed = proj is not null || !string.IsNullOrWhiteSpace(tier) || isGcp.HasValue;
        }

        var sum = await FetchQuotaSummaryAsync(accessToken, proj, isGcp == true, ct).ConfigureAwait(false);
        valUrl ??= sum.ValUrl;
        if (sum.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests || (int?)sum.StatusCode >= 500)
        {
            RecordHttpGuardFeedback(accountKeyForGuard, sum.StatusCode, sum.RetryAfter, sum.Reason);
            return new(null, metadataRefreshed, sum.StatusCode, sum.RetryAfter, sum.Reason ?? $"HTTP {(int)sum.StatusCode.Value}");
        }
        if (sum.Forbidden)
        {
            var snap = new AntigravityQuotaSnapshot(0, null, 0, null, 0, null, tier, proj, true, sum.Reason, QuotaRequestGuard.UtcNow, null, isGcp, credits, valUrl);
            if (!string.IsNullOrWhiteSpace(accountKeyForGuard))
                QuotaRequestGuard.RecordHardLock("antigravity", accountKeyForGuard, snap.ForbiddenReason ?? "403 Forbidden");
            return new(snap, metadataRefreshed, HttpStatusCode.Forbidden, null, snap.ForbiddenReason);
        }

        // Only call fetchAvailableModels when retrieveUserQuotaSummary did NOT return buckets!
        // Compresses standard single quota probe from 3 requests down to 1 request.
        double? modPct = null;
        long? modReset = null;
        if (sum.Buckets.Count == 0)
        {
            var mods = await FetchAvailableModelsQuotaAsync(accessToken, proj, isGcp == true, ct).ConfigureAwait(false);
            valUrl ??= mods.ValUrl;
            if (mods.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests || (int?)mods.StatusCode >= 500)
            {
                RecordHttpGuardFeedback(accountKeyForGuard, mods.StatusCode, mods.RetryAfter, mods.Reason);
                return new(null, metadataRefreshed, mods.StatusCode, mods.RetryAfter, mods.Reason ?? $"HTTP {(int)mods.StatusCode.Value}");
            }
            if (mods.Forbidden)
            {
                var snap = new AntigravityQuotaSnapshot(0, null, 0, null, 0, null, tier, proj, true, mods.Reason, QuotaRequestGuard.UtcNow, null, isGcp, credits, valUrl);
                if (!string.IsNullOrWhiteSpace(accountKeyForGuard))
                    QuotaRequestGuard.RecordHardLock("antigravity", accountKeyForGuard, snap.ForbiddenReason ?? "403 Forbidden");
                return new(snap, metadataRefreshed, HttpStatusCode.Forbidden, null, snap.ForbiddenReason);
            }
            modPct = mods.Pct;
            modReset = mods.Reset;
        }

        if (!string.IsNullOrWhiteSpace(valUrl))
        {
            var snap = new AntigravityQuotaSnapshot(null, null, null, null, null, null, tier, proj, true, ineligibleReason ?? "需要人机验证", QuotaRequestGuard.UtcNow, sum.Buckets.Count > 0 ? sum.Buckets : null, isGcp, credits, valUrl);
            if (!string.IsNullOrWhiteSpace(accountKeyForGuard))
                QuotaRequestGuard.RecordHardLock("antigravity", accountKeyForGuard, snap.ForbiddenReason ?? "需要人机验证");
            return new(snap, metadataRefreshed, HttpStatusCode.Forbidden, null, snap.ForbiddenReason);
        }
        if (sum.Buckets.Count == 0 && modPct is null && tier is null && proj is null && isGcp is null)
            return new(null, metadataRefreshed);

        var (fh, fhR, wk, wkR) = SummarizeBuckets(sum.Buckets);
        var okSnap = new AntigravityQuotaSnapshot(fh, fhR, wk, wkR, modPct, modReset, tier, proj, false, null, QuotaRequestGuard.UtcNow, sum.Buckets, isGcp, credits, valUrl);
        return new(okSnap, metadataRefreshed);
    }

    private static void RecordHttpGuardFeedback(string? accountKey, HttpStatusCode? status, TimeSpan? retryAfter, string? reason)
    {
        if (string.IsNullOrWhiteSpace(accountKey) || status is null) return;
        if (status == HttpStatusCode.Unauthorized)
            QuotaRequestGuard.RecordHardLock("antigravity", accountKey, reason ?? "访问令牌未授权 (HTTP 401)");
        else if (status == HttpStatusCode.TooManyRequests || (int)status.Value >= 500)
            QuotaRequestGuard.RecordRateLimitOrTransientFailure("antigravity", accountKey, status, retryAfter, reason);
    }

    public static async Task<AntigravityProjectMetadata> FetchProjectMetadataAsync(string accessToken, string? preferredProj = null, bool isGcpHint = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) return new(null, null, null);
        var validProj = AntigravityVault.NormalizeProjectId(preferredProj);
        var meta = new Dictionary<string, object?> { ["ideName"] = "antigravity", ["ideType"] = "ANTIGRAVITY", ["ideVersion"] = "2.25.0", ["platform"] = "WINDOWS_AMD64", ["updateChannel"] = "stable", ["pluginType"] = "GEMINI" };
        if (validProj is not null) meta["duetProject"] = validProj;
        var pay = new Dictionary<string, object?> { ["metadata"] = meta, ["mode"] = "FULL_ELIGIBILITY_CHECK" };
        if (validProj is not null) pay["cloudaicompanionProject"] = validProj;
        var body = JsonSerializer.Serialize(pay);

        HttpStatusCode? lastTransientStatus = null;
        TimeSpan? lastRetryAfter = null;
        foreach (var url in ResolveBaseUrls(isGcpHint, validProj))
        {
            try
            {
                using var req = BuildReq($"{url}/v1internal:loadCodeAssist", accessToken, body, loadCodeAssist: true);
                using var resp = await SendHttpAsync(req, ct).ConfigureAwait(false);
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Forbidden)
                    return new(null, null, null, null, ExtractValUrl(json), ClassifyForbidden(json) ?? "403 Forbidden", HttpStatusCode.Forbidden, null, true);
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                    return new(null, null, null, null, null, resp.StatusCode == HttpStatusCode.TooManyRequests ? "请求过于频繁 (HTTP 429)" : "令牌未授权 (HTTP 401)", resp.StatusCode, QuotaRequestGuard.ParseRetryAfter(resp.Headers));
                if ((int)resp.StatusCode >= 500)
                {
                    lastTransientStatus = resp.StatusCode;
                    lastRetryAfter = QuotaRequestGuard.ParseRetryAfter(resp.Headers);
                    continue;
                }
                if (!resp.IsSuccessStatusCode) continue;
                if (TryParseLoadCodeAssistResponse(json, out var pid, out var tier, out var gcp, out var cred, out var vu, out var ir))
                    return new(pid, tier, gcp, cred, vu, ir);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { }
        }
        return lastTransientStatus is not null
            ? new(null, null, null, null, null, $"服务暂不可用 (HTTP {(int)lastTransientStatus.Value})", lastTransientStatus, lastRetryAfter)
            : new(null, null, null);
    }

    internal static string[] ResolveBaseUrls(bool isGcp, string? validProj) =>
        isGcp && !string.IsNullOrWhiteSpace(validProj) ? [ProdBaseUrl, DailyBaseUrl] : [DailyBaseUrl, ProdBaseUrl];

    private static async Task<(List<AntigravityQuotaBucket> Buckets, bool Forbidden, string? Reason, string? ValUrl, HttpStatusCode? StatusCode, TimeSpan? RetryAfter)> FetchQuotaSummaryAsync(string tok, string? proj, bool isGcp, CancellationToken ct)
    {
        var vp = AntigravityVault.NormalizeProjectId(proj);
        var body = vp is null ? "{}" : JsonSerializer.Serialize(new { project = vp });
        HttpStatusCode? lastTransientStatus = null;
        TimeSpan? lastRetryAfter = null;
        foreach (var url in ResolveBaseUrls(isGcp, vp))
        {
            try
            {
                using var req = BuildReq($"{url}/v1internal:retrieveUserQuotaSummary", tok, body, false);
                using var resp = await SendHttpAsync(req, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    var vu = ExtractValUrl(text); var r = ClassifyForbidden(text);
                    return ([], true, r ?? (vu is not null ? "需要网页验证" : "403 Forbidden"), vu, HttpStatusCode.Forbidden, null);
                }
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                    return ([], false, resp.StatusCode == HttpStatusCode.TooManyRequests ? "请求过于频繁 (HTTP 429)" : "令牌未授权 (HTTP 401)", null, resp.StatusCode, QuotaRequestGuard.ParseRetryAfter(resp.Headers));
                if ((int)resp.StatusCode >= 500)
                {
                    lastTransientStatus = resp.StatusCode;
                    lastRetryAfter = QuotaRequestGuard.ParseRetryAfter(resp.Headers);
                    continue;
                }
                if (resp.IsSuccessStatusCode && ParseQuotaSummaryResponse(text) is { Count: > 0 } b)
                    return (b, false, null, null, resp.StatusCode, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { }
        }
        return ([], false, lastTransientStatus is not null ? $"服务暂不可用 (HTTP {(int)lastTransientStatus.Value})" : null, null, lastTransientStatus, lastRetryAfter);
    }

    private static async Task<(double? Pct, long? Reset, bool Forbidden, string? Reason, string? ValUrl, HttpStatusCode? StatusCode, TimeSpan? RetryAfter)> FetchAvailableModelsQuotaAsync(string tok, string? proj, bool isGcp, CancellationToken ct)
    {
        var vp = AntigravityVault.NormalizeProjectId(proj);
        var body = vp is null ? "{}" : JsonSerializer.Serialize(new { project = vp });
        HttpStatusCode? lastTransientStatus = null;
        TimeSpan? lastRetryAfter = null;
        foreach (var url in ResolveBaseUrls(isGcp, vp))
        {
            try
            {
                using var req = BuildReq($"{url}/v1internal:fetchAvailableModels", tok, body, false);
                using var resp = await SendHttpAsync(req, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Forbidden)
                    return (null, null, true, ClassifyForbidden(text) ?? "403 Forbidden", ExtractValUrl(text), HttpStatusCode.Forbidden, null);
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                    return (null, null, false, resp.StatusCode == HttpStatusCode.TooManyRequests ? "请求过于频繁 (HTTP 429)" : "令牌未授权 (HTTP 401)", null, resp.StatusCode, QuotaRequestGuard.ParseRetryAfter(resp.Headers));
                if ((int)resp.StatusCode >= 500)
                {
                    lastTransientStatus = resp.StatusCode;
                    lastRetryAfter = QuotaRequestGuard.ParseRetryAfter(resp.Headers);
                    continue;
                }
                if (resp.IsSuccessStatusCode && TryParseAvailableModelsResponse(text, out var pct, out var rst))
                    return (pct, rst, false, null, null, resp.StatusCode, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { }
        }
        return (null, null, false, lastTransientStatus is not null ? $"服务暂不可用 (HTTP {(int)lastTransientStatus.Value})" : null, null, lastTransientStatus, lastRetryAfter);
    }

    internal static bool TryParseLoadCodeAssistResponse(string json, out string? projectId, out string? tier) => TryParseLoadCodeAssistResponse(json, out projectId, out tier, out _, out _, out _, out _);
    internal static bool TryParseLoadCodeAssistResponse(string json, out string? projectId, out string? tier, out bool? isGcpTos) => TryParseLoadCodeAssistResponse(json, out projectId, out tier, out isGcpTos, out _, out _, out _);

    internal static bool TryParseLoadCodeAssistResponse(string json, out string? projectId, out string? tier, out bool? isGcpTos, out long? availableAiCredits, out string? validationUrl, out string? ineligibleReason)
    {
        projectId = tier = validationUrl = ineligibleReason = null; isGcpTos = null; availableAiCredits = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return false;
            if (r.TryGetProperty("cloudaicompanionProject", out var pe))
                projectId = AntigravityVault.NormalizeProjectId(pe.ValueKind == JsonValueKind.String ? pe.GetString() : JsonRead.Str(pe, "id"));

            var rawTier = TierIdOrName(r, "paidTier") ?? TierIdOrName(r, "currentTier") ?? DefaultAllowedTier(r) ?? "free-tier";
            tier = NormalizeSubscriptionTier(rawTier);
            isGcpTos = ExtractGcpTos(r);
            availableAiCredits = ExtractCredits(r);
            if (r.TryGetProperty("ineligibleTiers", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    if (it.ValueKind != JsonValueKind.Object) continue;
                    var u = JsonRead.Str(it, "validationUrl", "validation_url");
                    var c = JsonRead.Str(it, "reasonCode", "reason_code");
                    var m = JsonRead.Str(it, "reasonMessage", "reason_message");
                    if (!string.IsNullOrWhiteSpace(u) || string.Equals(c, "VALIDATION_REQUIRED", StringComparison.OrdinalIgnoreCase))
                    { validationUrl = u; ineligibleReason = string.IsNullOrWhiteSpace(m) ? "需完成网页验证" : m; break; }
                }
            }
            return true;
        }
        catch { return false; }
    }

    public static string FormatGoogleValidationUrl(string rawUrl, string? email)
    {
        var (u, e) = (rawUrl?.Trim() ?? "", email?.Trim() ?? "");
        if (u.Length == 0 || e.Length == 0 || !Uri.TryCreate(u, UriKind.Absolute, out var uri)) return u;
        var host = uri.Host.ToLowerInvariant();
        if (host != "accounts.google.com" && host != "google.com" && !host.EndsWith(".google.com")) return u;
        var q = AntigravityOAuthService.ParseQueryString(uri.Query);
        if (!q.TryGetValue("authuser", out var au) || string.IsNullOrWhiteSpace(au) || au.All(char.IsDigit)) q["authuser"] = e;
        if (!q.TryGetValue("login_hint", out var lh) || string.IsNullOrWhiteSpace(lh)) q["login_hint"] = e;
        if (!q.TryGetValue("Email", out var em) || string.IsNullOrWhiteSpace(em)) q["Email"] = e;
        return new UriBuilder(uri) { Query = string.Join("&", q.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}")) }.Uri.AbsoluteUri;
    }

    private static long? ExtractCredits(JsonElement r)
    {
        foreach (var tp in new[] { "paidTier", "currentTier" })
        {
            if (!r.TryGetProperty(tp, out var to) || !to.TryGetProperty("availableCredits", out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            long sum = 0; bool any = false;
            foreach (var it in arr.EnumerateArray())
                if (it.ValueKind == JsonValueKind.Object && it.TryGetProperty("creditAmount", out var a))
                {
                    if (a.ValueKind == JsonValueKind.Number && a.TryGetInt64(out var n)) { sum += n; any = true; }
                    else if (a.ValueKind == JsonValueKind.String && long.TryParse(a.GetString()?.Trim(), out var p)) { sum += p; any = true; }
                }
            if (any) return sum;
        }
        return null;
    }

    private static string? ExtractValUrl(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { using var d = JsonDocument.Parse(body); return FindValUrl(d.RootElement); } catch { return null; }
    }

    private static string? FindValUrl(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
            foreach (var p in el.EnumerateObject())
            {
                if ((p.Name.Equals("validationUrl", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("validation_url", StringComparison.OrdinalIgnoreCase)) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
                if (FindValUrl(p.Value) is { } n) return n;
            }
        else if (el.ValueKind == JsonValueKind.Array)
            foreach (var it in el.EnumerateArray()) if (FindValUrl(it) is { } n) return n;
        return null;
    }

    internal static List<AntigravityQuotaBucket> ParseQuotaSummaryResponse(string json)
    {
        var list = new List<AntigravityQuotaBucket>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return list;
            foreach (var g in groups.EnumerateArray())
            {
                var gName = JsonRead.Str(g, "displayName");
                if (!g.TryGetProperty("buckets", out var bs) || bs.ValueKind != JsonValueKind.Array) continue;
                foreach (var b in bs.EnumerateArray())
                {
                    var bid = JsonRead.Str(b, "bucketId") ?? "";
                    var lb = bid.Trim().ToLowerInvariant();
                    if (lb is "argon:weekly" or "argon:5h" || (lb.StartsWith("gemini-argon-") && (lb.EndsWith("-weekly") || lb.EndsWith("-5h")))) continue;
                    var win = JsonRead.Str(b, "window") ?? "";
                    var rstStr = JsonRead.Str(b, "resetTime");
                    double? rem = JsonRead.Double(b, "remainingFraction") is { } rf ? Math.Clamp(rf, 0, 1)
                        : (!string.IsNullOrWhiteSpace(rstStr) || (bid.Length > 0 && win.Length > 0)) ? 0.0 : null;
                    if (!rem.HasValue) continue;
                    list.Add(new(bid, win, Math.Round(rem.Value * 100.0, 1), JsonRead.UnixSeconds(b, "resetTime"), JsonRead.Str(b, "displayName") ?? gName));
                }
            }
        }
        catch { }
        return list;
    }

    internal static bool TryParseAvailableModelsResponse(string json, out double? primaryRemainingPercent, out long? primaryResetsAtUnix)
    {
        primaryRemainingPercent = null; primaryResetsAtUnix = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var mods) || mods.ValueKind != JsonValueKind.Object) return false;
            double? nonClaudeMin = null; long? nonClaudeReset = null;
            double? allMin = null; long? allReset = null;
            foreach (var p in mods.EnumerateObject())
            {
                var nl = p.Name.ToLowerInvariant();
                if (nl.Contains("disabled") || nl.StartsWith("chat_") || nl.Contains("worker-agy") || p.Value.ValueKind != JsonValueKind.Object || JsonRead.Bool(p.Value, "disabled") == true) continue;
                if (!p.Value.TryGetProperty("quotaInfo", out var qi) || qi.ValueKind != JsonValueKind.Object) continue;
                var rstStr = JsonRead.Str(qi, "resetTime");
                double? pct = JsonRead.Double(qi, "remainingFraction") is { } rf ? Math.Round(Math.Clamp(rf, 0, 1) * 100.0, 1) : !string.IsNullOrWhiteSpace(rstStr) ? 0.0 : null;
                if (!pct.HasValue) continue;
                var rst = JsonRead.UnixSeconds(qi, "resetTime");
                if (allMin is null || pct.Value < allMin.Value) { allMin = pct.Value; allReset = rst; }
                if (!nl.Contains("claude", StringComparison.Ordinal) && (nonClaudeMin is null || pct.Value < nonClaudeMin.Value))
                {
                    nonClaudeMin = pct.Value;
                    nonClaudeReset = rst;
                }
            }
            var chosenMin = nonClaudeMin ?? allMin;
            if (!chosenMin.HasValue) return false;
            primaryRemainingPercent = chosenMin; primaryResetsAtUnix = nonClaudeMin.HasValue ? nonClaudeReset : allReset; return true;
        }
        catch { return false; }
    }

    internal static (double? FiveHourPct, long? FiveHourReset, double? WeeklyPct, long? WeeklyReset) SummarizeBuckets(IReadOnlyList<AntigravityQuotaBucket> buckets)
    {
        // Prefer non-Claude (Gemini / Carbon) buckets for summary 5h & weekly values so Claude weekly = 0%
        // never poisons top-level summary/failover while per-bucket UI still renders Claude weekly verbatim.
        double? ncFh = null, ncWk = null; long? ncFhR = null, ncWkR = null;
        double? allFh = null, allWk = null; long? allFhR = null, allWkR = null;
        foreach (var b in buckets)
        {
            bool isClaude = AntigravityQuotaSnapshot.IsClaudeBucket(b);
            if (AntigravityQuotaSnapshot.IsFiveHourBucket(b))
            {
                if (allFh is null || b.RemainingPercent < allFh.Value) { allFh = b.RemainingPercent; allFhR = b.ResetsAtUnix; }
                if (!isClaude && (ncFh is null || b.RemainingPercent < ncFh.Value)) { ncFh = b.RemainingPercent; ncFhR = b.ResetsAtUnix; }
            }
            else if (AntigravityQuotaSnapshot.IsWeeklyBucket(b))
            {
                if (allWk is null || b.RemainingPercent < allWk.Value) { allWk = b.RemainingPercent; allWkR = b.ResetsAtUnix; }
                if (!isClaude && (ncWk is null || b.RemainingPercent < ncWk.Value)) { ncWk = b.RemainingPercent; ncWkR = b.ResetsAtUnix; }
            }
        }
        return (ncFh ?? allFh, ncFh.HasValue ? ncFhR : allFhR, ncWk ?? allWk, ncWk.HasValue ? ncWkR : allWkR);
    }

    public static string NormalizeSubscriptionTier(string raw)
    {
        var l = raw.Trim().ToLowerInvariant();
        return l.Contains("ultra") ? "ULTRA" : (l.Contains("pro") || l.Contains("enterprise")) ? "PRO" : l.Contains("plus") ? "PLUS" : "FREE";
    }

    private static string? ClassifyForbidden(string body)
    {
        var l = body.ToLowerInvariant();
        if (l.Contains("tos_violation") || l.Contains("terms of service") || l.Contains("suspended")) return "账号已被封禁 (TOS)";
        if (l.Contains("validation_required") || l.Contains("validation_url") || l.Contains("verify your account")) return "需要人机验证";
        if (l.Contains("not eligible") || l.Contains("location") || l.Contains("region")) return "地区不支持";
        return null;
    }

    private static HttpRequestMessage BuildReq(string url, string token, string json, bool loadCodeAssist)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("User-Agent", loadCodeAssist ? LoadCodeAssistUserAgent : OfficialHubUserAgent);
        if (loadCodeAssist) { req.Headers.TryAddWithoutValidation("x-goog-api-client", "gl-node/22.21.1"); req.Headers.TryAddWithoutValidation("Accept", "*/*"); }
        return req;
    }

    private static bool? ExtractGcpTos(JsonElement r)
    {
        if (r.TryGetProperty("currentTier", out var ct) && ct.ValueKind == JsonValueKind.Object)
        {
            if (JsonRead.Bool(ct, "usesGcpTos") is { } b) return b;
            var cid = JsonRead.Str(ct, "id");
            if (!string.IsNullOrWhiteSpace(cid) && r.TryGetProperty("allowedTiers", out var al) && al.ValueKind == JsonValueKind.Array)
                foreach (var it in al.EnumerateArray())
                    if (string.Equals(JsonRead.Str(it, "id"), cid, StringComparison.OrdinalIgnoreCase) && JsonRead.Bool(it, "usesGcpTos") is { } m) return m;
        }
        return r.TryGetProperty("paidTier", out var pt) ? JsonRead.Bool(pt, "usesGcpTos") : null;
    }

    private static string? TierIdOrName(JsonElement r, string prop) => r.TryGetProperty(prop, out var o) ? JsonRead.Str(o, "id", "name") : null;
    private static string? DefaultAllowedTier(JsonElement r) => r.TryGetProperty("allowedTiers", out var a) && a.ValueKind == JsonValueKind.Array
        ? a.EnumerateArray().Where(it => JsonRead.Bool(it, "isDefault") == true || string.Equals(JsonRead.Str(it, "id"), "free-tier", StringComparison.OrdinalIgnoreCase)).Select(it => JsonRead.Str(it, "id", "name")).FirstOrDefault(s => s is not null) : null;
}
