using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal enum TokenUsageSourceFilter
{
    All = 0,
    Antigravity = 1,
    Codex = 2
}

internal enum TokenUsageRangePreset
{
    Today = 0,
    Days7 = 1,
    Days30 = 2,
    Month = 3,
    All = 4
}

internal readonly record struct TokenBreakdown(
    ulong InputTokens,
    ulong OutputTokens,
    ulong ThinkingTokens,
    ulong CacheReadTokens,
    ulong CacheWriteTokens)
{
    public ulong TotalTokens =>
        SaturatingAdd(
            SaturatingAdd(InputTokens, OutputTokens),
            SaturatingAdd(ThinkingTokens, SaturatingAdd(CacheReadTokens, CacheWriteTokens)));

    public ulong CacheTokens => SaturatingAdd(CacheReadTokens, CacheWriteTokens);

    public double? CacheHitRatePercent
    {
        get
        {
            var denom = SaturatingAdd(InputTokens, SaturatingAdd(CacheWriteTokens, CacheReadTokens));
            if (denom == 0)
            {
                return null;
            }

            return Math.Round((double)CacheReadTokens * 100.0 / denom, 1);
        }
    }

    public TokenBreakdown Add(TokenBreakdown other) => new(
        SaturatingAdd(InputTokens, other.InputTokens),
        SaturatingAdd(OutputTokens, other.OutputTokens),
        SaturatingAdd(ThinkingTokens, other.ThinkingTokens),
        SaturatingAdd(CacheReadTokens, other.CacheReadTokens),
        SaturatingAdd(CacheWriteTokens, other.CacheWriteTokens));

    private static ulong SaturatingAdd(ulong a, ulong b)
    {
        var sum = a + b;
        return sum < a ? ulong.MaxValue : sum;
    }
}

internal sealed record TokenUsageBucketPoint(
    string BucketKey,
    string Label,
    string DateKey,
    TokenBreakdown Tokens,
    int TurnCount,
    int SessionCount,
    double EstimatedCostUsd,
    double CacheSavingsUsd);

internal sealed record TokenUsageModelRow(
    string ModelId,
    string DisplayName,
    string SourceTag,
    TokenBreakdown Tokens,
    int TurnCount,
    int SessionCount,
    double SharePercent,
    double EstimatedCostUsd,
    double CacheSavingsUsd);

internal sealed record TokenUsageSummaryReport(
    TokenUsageSourceFilter Source,
    TokenUsageRangePreset Range,
    bool IsHourly,
    DateOnly StartDateLocal,
    DateOnly EndDateLocal,
    TokenBreakdown Totals,
    int TotalTurns,
    int TotalSessions,
    int ActiveDays,
    double EstimatedCostUsd,
    double CacheSavingsUsd,
    IReadOnlyList<TokenUsageBucketPoint> Series,
    IReadOnlyList<TokenUsageModelRow> ByModel,
    DateTime ScannedAtUtc,
    long ScanDurationMs,
    int FilesScanned,
    int CacheHits);

/// <summary>
/// Cockpit-inspired local token usage scanner and 30-day aggregator for both
/// Google Antigravity (`~/.gemini/antigravity/conversations/*.db`) and OpenAI Codex
/// (`~/.codex/sessions/**/*.jsonl` + `archived_sessions`).
/// Strictly read-only against source files, zero double-counting of thinking/cached tokens,
/// with an incremental fingerprint cache in `%LOCALAPPDATA%\FtcSwitcher\cache`.
/// </summary>
internal static class TokenUsageService
{
    private const int CacheSchemaVersion = 1;
    private const ulong MaxPositiveInt64 = 0x7FFF_FFFF_FFFF_FFFF;
    private const long TsDec1_2026Ms = 1_796_083_200_000;
    private const long TsJan1_2027Ms = 1_798_761_600_000;
    private const long TsJan12_2027Ms = 1_799_712_000_000;

    private static readonly object CacheGate = new();
    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Dictionary<string, string> BuiltInAntigravityEnumModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["246"] = "gemini-2.5-pro", ["327"] = "gemini-2.5-pro", ["331"] = "gemini-2.5-pro",
        ["281"] = "claude-sonnet-4", ["282"] = "claude-sonnet-4",
        ["290"] = "claude-opus-4", ["291"] = "claude-opus-4",
        ["312"] = "gemini-2.5-flash", ["313"] = "gemini-2.5-flash", ["329"] = "gemini-2.5-flash", ["332"] = "gemini-2.5-flash",
        ["330"] = "gemini-2.5-flash-lite",
        ["333"] = "claude-sonnet-4-5-thinking", ["334"] = "claude-sonnet-4-5-thinking",
        ["340"] = "claude-haiku-4-5", ["341"] = "claude-haiku-4-5",
        ["342"] = "gpt-oss-120b-medium", ["MODEL_OPENAI_GPT_OSS_120B_MEDIUM"] = "gpt-oss-120b-medium",
        ["1007"] = "gemini-3-pro-high", ["MODEL_PLACEHOLDER_M7"] = "gemini-3-pro-high",
        ["1008"] = "gemini-3-pro-low", ["MODEL_PLACEHOLDER_M8"] = "gemini-3-pro-low",
        ["1012"] = "claude-opus-4-5-thinking", ["MODEL_PLACEHOLDER_M12"] = "claude-opus-4-5-thinking",
        ["1018"] = "gemini-3-flash", ["MODEL_PLACEHOLDER_M18"] = "gemini-3-flash",
        ["1026"] = "claude-opus-4-6-thinking", ["MODEL_PLACEHOLDER_M26"] = "claude-opus-4-6-thinking",
        ["1035"] = "claude-sonnet-4-6-thinking", ["MODEL_PLACEHOLDER_M35"] = "claude-sonnet-4-6-thinking",
        ["1036"] = "gemini-3.1-pro-low", ["MODEL_PLACEHOLDER_M36"] = "gemini-3.1-pro-low",
        ["1037"] = "gemini-3.1-pro-high", ["MODEL_PLACEHOLDER_M37"] = "gemini-3.1-pro-high",
        ["1318"] = "gemini-3.8-flash-high", ["1319"] = "gemini-3.8-flash-high", ["1320"] = "gemini-3.8-flash-high",
        ["MODEL_PLACEHOLDER_M318"] = "gemini-3.8-flash-high", ["MODEL_PLACEHOLDER_M319"] = "gemini-3.8-flash-high", ["MODEL_PLACEHOLDER_M320"] = "gemini-3.8-flash-high",
        ["1322"] = "gemini-3.8-flash-tiered", ["MODEL_PLACEHOLDER_M322"] = "gemini-3.8-flash-tiered",
        ["1400"] = "claude-opus-5-5-low", ["MODEL_PLACEHOLDER_M400"] = "claude-opus-5-5-low",
        ["1401"] = "claude-opus-5-5-medium", ["MODEL_PLACEHOLDER_M401"] = "claude-opus-5-5-medium",
        ["1402"] = "claude-opus-5-5-high", ["MODEL_PLACEHOLDER_M402"] = "claude-opus-5-5-high",
        ["1403"] = "claude-sonnet-5-5-low", ["MODEL_PLACEHOLDER_M403"] = "claude-sonnet-5-5-low",
        ["1404"] = "claude-sonnet-5-5-medium", ["MODEL_PLACEHOLDER_M404"] = "claude-sonnet-5-5-medium",
        ["1405"] = "claude-sonnet-5-5-high", ["MODEL_PLACEHOLDER_M405"] = "claude-sonnet-5-5-high",
        ["1417"] = "gemini-4-argon-high", ["MODEL_PLACEHOLDER_M417"] = "gemini-4-argon-high",
        ["1418"] = "gemini-4-argon-medium", ["MODEL_PLACEHOLDER_M418"] = "gemini-4-argon-medium",
        ["1419"] = "gemini-4-argon-low", ["MODEL_PLACEHOLDER_M419"] = "gemini-4-argon-low",
        ["1427"] = "gemini-4-carbon-high", ["1670"] = "gemini-4-carbon-high",
        ["MODEL_PLACEHOLDER_M427"] = "gemini-4-carbon-high", ["MODEL_PLACEHOLDER_M670"] = "gemini-4-carbon-high",
        ["1437"] = "gemini-4-neon-high", ["MODEL_PLACEHOLDER_M437"] = "gemini-4-neon-high",
        ["1438"] = "gemini-4-neon-medium", ["MODEL_PLACEHOLDER_M438"] = "gemini-4-neon-medium",
        ["1525"] = "gemini-4-hydrogen-high", ["1530"] = "gemini-4-hydrogen-high",
        ["MODEL_PLACEHOLDER_M525"] = "gemini-4-hydrogen-high", ["MODEL_PLACEHOLDER_M530"] = "gemini-4-hydrogen-high",
        ["1526"] = "gemini-4-hydrogen-medium", ["MODEL_PLACEHOLDER_M526"] = "gemini-4-hydrogen-medium",
        ["1527"] = "gemini-4-hydrogen-low", ["MODEL_PLACEHOLDER_M527"] = "gemini-4-hydrogen-low",
        ["1528"] = "gemini-4-hydrogen", ["1578"] = "gemini-4-hydrogen",
        ["MODEL_PLACEHOLDER_M528"] = "gemini-4-hydrogen", ["MODEL_PLACEHOLDER_M578"] = "gemini-4-hydrogen",
        ["1531"] = "gemini-4-hydrogen-xhigh", ["MODEL_PLACEHOLDER_M531"] = "gemini-4-hydrogen-xhigh",
        ["1532"] = "gemini-4-neon-high", ["1533"] = "gemini-4-neon-medium", ["1535"] = "gemini-4-neon-xhigh",
        ["1667"] = "gemini-pro-orchestrator", ["MODEL_PLACEHOLDER_M667"] = "gemini-pro-orchestrator",
        ["1668"] = "gemini-argon-orchestrator", ["1681"] = "gemini-argon-orchestrator",
        ["MODEL_PLACEHOLDER_M668"] = "gemini-argon-orchestrator", ["MODEL_PLACEHOLDER_M681"] = "gemini-argon-orchestrator",
        ["1669"] = "gemini-flash-worker-agy", ["MODEL_PLACEHOLDER_M669"] = "gemini-flash-worker-agy"
    };

    private static PersistedUsageCache? _memoryCache;
    private static string? _memoryCachePath;

    public static TokenUsageSummaryReport QueryUsage(
        TokenUsageSourceFilter source = TokenUsageSourceFilter.All,
        TokenUsageRangePreset range = TokenUsageRangePreset.Days30,
        string? antigravityDataDirOverride = null,
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        DateTime? nowLocalOverride = null,
        bool forceRescan = false)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var nowLocal = nowLocalOverride ?? DateTime.Now;
        var todayLocal = DateOnly.FromDateTime(nowLocal);

        var cachePath = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cache", "token-usage-cache-v1.json");
        var cache = LoadOrInitCache(cachePath, forceRescan);
        var cacheDirty = false;
        var filesScanned = 0;
        var cacheHits = 0;

        var records = new List<(string SourceTag, string SessionKey, CachedUsageEntry Entry)>();

        if (source is TokenUsageSourceFilter.All or TokenUsageSourceFilter.Antigravity)
        {
            var agDir = ResolveAntigravityDataDir(antigravityDataDirOverride);
            var agConvsDir = Path.Combine(agDir, "conversations");
            if (Directory.Exists(agConvsDir))
            {
                foreach (var dbFile in EnumerateFilesSafe(agConvsDir, "*.db", SearchOption.TopDirectoryOnly))
                {
                    filesScanned++;
                    var key = "ag:" + dbFile.ToLowerInvariant();
                    var fp = BuildFingerprint(dbFile, includeWal: true);
                    if (!forceRescan
                        && cache.Entries.TryGetValue(key, out var existing)
                        && existing.FingerprintEquals(fp))
                    {
                        cacheHits++;
                        records.Add(("Antigravity", key, existing));
                        continue;
                    }

                    var parsed = ParseAntigravityConversationDb(dbFile, fp);
                    cache.Entries[key] = parsed;
                    cacheDirty = true;
                    records.Add(("Antigravity", key, parsed));
                }
            }
        }

        if (source is TokenUsageSourceFilter.All or TokenUsageSourceFilter.Codex)
        {
            var codexHome = CodexConfigService.ResolveCodexHome(codexHomeOverride);
            foreach (var jsonlFile in DiscoverCodexRolloutFiles(codexHome))
            {
                filesScanned++;
                var key = "codex:" + jsonlFile.ToLowerInvariant();
                var fp = BuildFingerprint(jsonlFile, includeWal: false);
                if (!forceRescan
                    && cache.Entries.TryGetValue(key, out var existing)
                    && existing.FingerprintEquals(fp))
                {
                    cacheHits++;
                    records.Add(("Codex", key, existing));
                    continue;
                }

                var parsed = ParseCodexRolloutFile(jsonlFile, fp);
                cache.Entries[key] = parsed;
                cacheDirty = true;
                records.Add(("Codex", key, parsed));
            }
        }

        if (cacheDirty)
        {
            SaveCacheSafe(cachePath, cache);
        }

        var (startDate, endDate, isHourly) = ResolveDateWindow(range, todayLocal);

        var totals = new TokenBreakdown();
        var totalTurns = 0;
        var totalCost = 0.0;
        var totalSavings = 0.0;
        var matchedSessions = new HashSet<string>(StringComparer.Ordinal);
        var activeDates = new HashSet<DateOnly>();

        var bucketAccum = new Dictionary<string, BucketAccumulator>(StringComparer.Ordinal);
        var modelAccum = new Dictionary<string, ModelAccumulator>(StringComparer.OrdinalIgnoreCase);

        foreach (var (sourceTag, sessionKey, entry) in records)
        {
            if (entry.Groups is null || entry.Groups.Count == 0)
            {
                continue;
            }

            foreach (var grp in entry.Groups)
            {
                if (grp.TimestampMs <= 0)
                {
                    continue;
                }

                var localDt = DateTimeOffset.FromUnixTimeMilliseconds(grp.TimestampMs).LocalDateTime;
                var localDate = DateOnly.FromDateTime(localDt);

                if (range != TokenUsageRangePreset.All && (localDate < startDate || localDate > endDate))
                {
                    continue;
                }

                var tok = new TokenBreakdown(grp.Input, grp.Output, grp.Thinking, grp.CacheRead, grp.CacheWrite);
                if (tok.TotalTokens == 0 && grp.Turns == 0)
                {
                    continue;
                }

                var modelId = string.IsNullOrWhiteSpace(grp.ModelId) ? "unknown" : grp.ModelId;
                var (costUsd, savingsUsd) = EstimateCostUsd(modelId, tok, grp.TimestampMs);

                totals = totals.Add(tok);
                totalTurns += grp.Turns;
                totalCost += costUsd;
                totalSavings += savingsUsd;
                matchedSessions.Add(sessionKey);
                activeDates.Add(localDate);

                var bucketKey = isHourly
                    ? $"{localDate:yyyy-MM-dd}T{localDt.Hour:D2}"
                    : localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

                if (!bucketAccum.TryGetValue(bucketKey, out var bAcc))
                {
                    bAcc = new BucketAccumulator(
                        bucketKey,
                        isHourly ? $"{localDt.Hour:D2}:00" : localDate.ToString("MM-dd", CultureInfo.InvariantCulture),
                        localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    bucketAccum[bucketKey] = bAcc;
                }

                bAcc.Tokens = bAcc.Tokens.Add(tok);
                bAcc.Turns += grp.Turns;
                bAcc.Sessions.Add(sessionKey);
                bAcc.CostUsd += costUsd;
                bAcc.SavingsUsd += savingsUsd;

                var modelKey = $"{sourceTag}|{modelId}";
                if (!modelAccum.TryGetValue(modelKey, out var mAcc))
                {
                    mAcc = new ModelAccumulator(modelId, FormatModelDisplayName(modelId), sourceTag);
                    modelAccum[modelKey] = mAcc;
                }

                mAcc.Tokens = mAcc.Tokens.Add(tok);
                mAcc.Turns += grp.Turns;
                mAcc.Sessions.Add(sessionKey);
                mAcc.CostUsd += costUsd;
                mAcc.SavingsUsd += savingsUsd;
            }
        }

        // Determine concrete start/end dates for `All`
        if (range == TokenUsageRangePreset.All)
        {
            if (activeDates.Count > 0)
            {
                startDate = activeDates.Min();
                endDate = activeDates.Max() > todayLocal ? activeDates.Max() : todayLocal;
            }
            else
            {
                startDate = todayLocal.AddDays(-29);
                endDate = todayLocal;
            }
        }

        // Build continuous zero-filled series (24 hourly buckets for Today, daily buckets for 7d/30d/Month/All)
        var series = BuildContinuousSeries(startDate, endDate, isHourly, bucketAccum);

        var grandTotalTokens = totals.TotalTokens;
        var byModel = modelAccum.Values
            .OrderByDescending(m => m.Tokens.TotalTokens)
            .ThenByDescending(m => m.Turns)
            .Select(m => new TokenUsageModelRow(
                m.ModelId,
                m.DisplayName,
                m.SourceTag,
                m.Tokens,
                m.Turns,
                m.Sessions.Count,
                grandTotalTokens > 0 ? Math.Round((double)m.Tokens.TotalTokens * 100.0 / grandTotalTokens, 1) : 0.0,
                RoundUsd(m.CostUsd),
                RoundUsd(m.SavingsUsd)))
            .ToList();

        sw.Stop();
        return new TokenUsageSummaryReport(
            source,
            range,
            isHourly,
            startDate,
            endDate,
            totals,
            totalTurns,
            matchedSessions.Count,
            activeDates.Count,
            RoundUsd(totalCost),
            RoundUsd(totalSavings),
            series,
            byModel,
            DateTime.UtcNow,
            sw.ElapsedMilliseconds,
            filesScanned,
            cacheHits);
    }

    public static string FormatCompactTokens(ulong tokens, int decimals = 1)
    {
        if (tokens >= 1_000_000_000UL)
        {
            return (tokens / 1_000_000_000.0).ToString($"F{Math.Max(decimals, 2)}", CultureInfo.InvariantCulture) + "B";
        }

        if (tokens >= 1_000_000UL)
        {
            return (tokens / 1_000_000.0).ToString($"F{decimals}", CultureInfo.InvariantCulture) + "M";
        }

        if (tokens >= 1_000UL)
        {
            return (tokens / 1_000.0).ToString($"F{decimals}", CultureInfo.InvariantCulture) + "K";
        }

        return tokens.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatUsdShort(double usd)
    {
        if (!double.IsFinite(usd) || usd <= 0.0)
        {
            return "$0.00";
        }

        if (usd >= 1000.0)
        {
            return "$" + (usd / 1000.0).ToString("F2", CultureInfo.InvariantCulture) + "K";
        }

        if (usd >= 100.0)
        {
            return "$" + usd.ToString("F1", CultureInfo.InvariantCulture);
        }

        if (usd >= 0.01)
        {
            return "$" + usd.ToString("F2", CultureInfo.InvariantCulture);
        }

        return "<$0.01";
    }

    public static string FormatRangeLabel(TokenUsageRangePreset range) => range switch
    {
        TokenUsageRangePreset.Today => "今天",
        TokenUsageRangePreset.Days7 => "近 7 天",
        TokenUsageRangePreset.Days30 => "近 30 天",
        TokenUsageRangePreset.Month => "本月",
        TokenUsageRangePreset.All => "全部",
        _ => "近 30 天"
    };

    public static TokenUsageRangePreset ParseRangePreset(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "today" or "1d" => TokenUsageRangePreset.Today,
        "7d" or "7" or "week" => TokenUsageRangePreset.Days7,
        "month" or "this-month" => TokenUsageRangePreset.Month,
        "all" => TokenUsageRangePreset.All,
        _ => TokenUsageRangePreset.Days30
    };

    public static TokenUsageSourceFilter ParseSourceFilter(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "antigravity" or "ag" => TokenUsageSourceFilter.Antigravity,
        "codex" => TokenUsageSourceFilter.Codex,
        _ => TokenUsageSourceFilter.All
    };

    private static (DateOnly Start, DateOnly End, bool IsHourly) ResolveDateWindow(
        TokenUsageRangePreset range,
        DateOnly todayLocal) => range switch
    {
        TokenUsageRangePreset.Today => (todayLocal, todayLocal, true),
        TokenUsageRangePreset.Days7 => (todayLocal.AddDays(-6), todayLocal, false),
        TokenUsageRangePreset.Days30 => (todayLocal.AddDays(-29), todayLocal, false),
        TokenUsageRangePreset.Month => (new DateOnly(todayLocal.Year, todayLocal.Month, 1), todayLocal, false),
        TokenUsageRangePreset.All => (DateOnly.MinValue, DateOnly.MaxValue, false),
        _ => (todayLocal.AddDays(-29), todayLocal, false)
    };

    private static List<TokenUsageBucketPoint> BuildContinuousSeries(
        DateOnly startDate,
        DateOnly endDate,
        bool isHourly,
        Dictionary<string, BucketAccumulator> bucketAccum)
    {
        var list = new List<TokenUsageBucketPoint>();
        if (isHourly)
        {
            var dateStr = startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            for (var h = 0; h < 24; h++)
            {
                var key = $"{dateStr}T{h:D2}";
                if (bucketAccum.TryGetValue(key, out var acc))
                {
                    list.Add(new TokenUsageBucketPoint(key, $"{h:D2}:00", dateStr, acc.Tokens, acc.Turns, acc.Sessions.Count, RoundUsd(acc.CostUsd), RoundUsd(acc.SavingsUsd)));
                }
                else
                {
                    list.Add(new TokenUsageBucketPoint(key, $"{h:D2}:00", dateStr, default, 0, 0, 0, 0));
                }
            }

            return list;
        }

        // Guard against pathological date spans (>366 days in `All`): collapse to active days if too wide.
        var spanDays = endDate.DayNumber - startDate.DayNumber + 1;
        if (spanDays > 366)
        {
            return bucketAccum.Values
                .OrderBy(b => b.Key, StringComparer.Ordinal)
                .Select(b => new TokenUsageBucketPoint(b.Key, b.Label, b.DateKey, b.Tokens, b.Turns, b.Sessions.Count, RoundUsd(b.CostUsd), RoundUsd(b.SavingsUsd)))
                .ToList();
        }

        for (var d = startDate; d <= endDate; d = d.AddDays(1))
        {
            var dateStr = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var label = d.ToString("MM-dd", CultureInfo.InvariantCulture);
            if (bucketAccum.TryGetValue(dateStr, out var acc))
            {
                list.Add(new TokenUsageBucketPoint(dateStr, label, dateStr, acc.Tokens, acc.Turns, acc.Sessions.Count, RoundUsd(acc.CostUsd), RoundUsd(acc.SavingsUsd)));
            }
            else
            {
                list.Add(new TokenUsageBucketPoint(dateStr, label, dateStr, default, 0, 0, 0, 0));
            }
        }

        return list;
    }

    // ==================== Antigravity SQLite + Protobuf Telemetry Scanner ====================

    internal static CachedUsageEntry ParseAntigravityConversationDb(string dbPath, FileFingerprint fp)
    {
        var entry = new CachedUsageEntry
        {
            Size = fp.Size,
            MtimeMs = fp.MtimeMs,
            WalSize = fp.WalSize,
            WalMtimeMs = fp.WalMtimeMs,
            Groups = []
        };

        if (!AntigravitySqliteHelper.TryReadConversationTelemetryBlobs(
                dbPath,
                out var plannerSteps,
                out var genBlobs,
                readGenMetadata: true)
            || plannerSteps.Count == 0)
        {
            return entry;
        }

        var genByStep = new Dictionary<int, GenMetaParsed>();
        foreach (var gBlob in genBlobs)
        {
            var parsedGen = ParseGenMetadataProto(gBlob);
            foreach (var sIdx in parsedGen.StepIndices)
            {
                genByStep[sIdx] = parsedGen;
            }
        }

        var fallbackFileTsMs = fp.WalMtimeMs > 0 ? (long)fp.WalMtimeMs : (long)fp.MtimeMs;
        // Group into 1-hour slots by model so cache stays tiny while supporting both hourly (`today`) and daily (`30d`) queries!
        var grouped = new Dictionary<(long HourSlot, string ModelId), CachedUsageGroup>();

        foreach (var (stepIdx, metaBlob) in plannerSteps)
        {
            var stepMeta = ParseStepMetadataProto(metaBlob);
            genByStep.TryGetValue(stepIdx, out var genMeta);

            var usage = stepMeta.Usage ?? genMeta?.Usage;
            if (usage is null)
            {
                continue;
            }

            var rawEnum = usage.Value.ModelEnum?.ToString(CultureInfo.InvariantCulture)
                ?? genMeta?.ModelEnumPlaceholder
                ?? genMeta?.ModelEnumNumeric?.ToString(CultureInfo.InvariantCulture)
                ?? stepMeta.FallbackModelEnum?.ToString(CultureInfo.InvariantCulture);

            var modelId = ResolveAntigravityModelId(rawEnum, genMeta?.ResponseModel);
            var tsMs = stepMeta.TimestampMs ?? fallbackFileTsMs;
            if (tsMs <= 0)
            {
                continue;
            }

            var hourSlot = tsMs / 3_600_000L;
            var key = (hourSlot, modelId);
            if (!grouped.TryGetValue(key, out var acc))
            {
                acc = new CachedUsageGroup { TimestampMs = tsMs, ModelId = modelId };
                grouped[key] = acc;
            }
            else if (tsMs > acc.TimestampMs)
            {
                acc.TimestampMs = tsMs;
            }

            acc.Turns += 1;
            acc.Input = SaturatingAdd(acc.Input, usage.Value.InputTokens);
            acc.Output = SaturatingAdd(acc.Output, usage.Value.OutputTokens);
            acc.Thinking = SaturatingAdd(acc.Thinking, usage.Value.ThinkingTokens);
            acc.CacheRead = SaturatingAdd(acc.CacheRead, usage.Value.CacheReadTokens);
            acc.CacheWrite = SaturatingAdd(acc.CacheWrite, usage.Value.CacheWriteTokens);
        }

        entry.Groups = grouped.Values.OrderBy(g => g.TimestampMs).ToList();
        return entry;
    }

    internal readonly record struct ProtoUsageParsed(
        ulong? ModelEnum,
        ulong InputTokens,
        ulong OutputTokens,
        ulong ThinkingTokens,
        ulong CacheReadTokens,
        ulong CacheWriteTokens);

    internal readonly record struct StepMetaParsed(
        long? TimestampMs,
        ProtoUsageParsed? Usage,
        ulong? FallbackModelEnum);

    internal sealed class GenMetaParsed
    {
        public List<int> StepIndices { get; } = [];
        public ulong? ModelEnumNumeric { get; set; }
        public string? ModelEnumPlaceholder { get; set; }
        public string? ResponseModel { get; set; }
        public ProtoUsageParsed? Usage { get; set; }
    }

    internal static ProtoUsageParsed? TryParseUsageProto(ReadOnlySpan<byte> buf)
    {
        if (buf.IsEmpty)
        {
            return null;
        }

        ulong? modelEnum = null;
        ulong inputTokens = 0;
        ulong? rawCombinedOutput = null;
        ulong cacheWriteTokens = 0;
        ulong cacheReadTokens = 0;
        ulong thinkingTokens = 0;
        ulong? responseOutputTokens = null;
        var sawRecognized = false;

        var offset = 0;
        while (offset < buf.Length)
        {
            if (!TryReadVarint(buf, ref offset, out var tag))
            {
                break;
            }

            var fieldNum = (uint)(tag >> 3);
            var wireType = (int)(tag & 0x07);
            if (fieldNum == 0)
            {
                break;
            }

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(buf, ref offset, out var v))
                    {
                        offset = buf.Length;
                        break;
                    }

                    switch (fieldNum)
                    {
                        case 1:
                            sawRecognized = true;
                            if (v > 0 && v <= MaxPositiveInt64) modelEnum = v;
                            break;
                        case 2:
                            sawRecognized = true;
                            inputTokens = ClampPositiveToken(v);
                            break;
                        case 3:
                            sawRecognized = true;
                            rawCombinedOutput = ClampPositiveToken(v);
                            break;
                        case 4:
                            sawRecognized = true;
                            cacheWriteTokens = ClampPositiveToken(v);
                            break;
                        case 5:
                            sawRecognized = true;
                            cacheReadTokens = ClampPositiveToken(v);
                            break;
                        case 6:
                            sawRecognized = true;
                            break;
                        case 9:
                            sawRecognized = true;
                            thinkingTokens = ClampPositiveToken(v);
                            break;
                        case 10:
                            sawRecognized = true;
                            responseOutputTokens = ClampPositiveToken(v);
                            break;
                    }
                    break;
                case 1:
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadLengthDelimited(buf, ref offset, out _))
                    {
                        offset = buf.Length;
                        break;
                    }

                    if (fieldNum == 7)
                    {
                        sawRecognized = true;
                    }
                    break;
                case 5:
                    offset += 4;
                    break;
                default:
                    offset = buf.Length;
                    break;
            }
        }

        if (!sawRecognized)
        {
            return null;
        }

        // Cockpit zero double-counting invariant:
        // f3 (`raw_combined_output`) = f9 (`thinking`) + f10 (`response_output`).
        var outputTokens = responseOutputTokens
            ?? (rawCombinedOutput.HasValue && rawCombinedOutput.Value >= thinkingTokens
                ? rawCombinedOutput.Value - thinkingTokens
                : 0UL);

        return new ProtoUsageParsed(
            modelEnum,
            inputTokens,
            outputTokens,
            thinkingTokens,
            cacheReadTokens,
            cacheWriteTokens);
    }

    internal static StepMetaParsed ParseStepMetadataProto(ReadOnlySpan<byte> buf)
    {
        long? tsMs = null;
        ProtoUsageParsed? usage = null;
        ulong? fallbackModelEnum = null;

        var offset = 0;
        while (offset < buf.Length)
        {
            if (!TryReadVarint(buf, ref offset, out var tag))
            {
                break;
            }

            var fieldNum = (uint)(tag >> 3);
            var wireType = (int)(tag & 0x07);
            if (fieldNum == 0)
            {
                break;
            }

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(buf, ref offset, out var v))
                    {
                        offset = buf.Length;
                        break;
                    }

                    if (fieldNum == 11 && v > 0 && v <= MaxPositiveInt64)
                    {
                        fallbackModelEnum = v;
                    }
                    break;
                case 1:
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadLengthDelimited(buf, ref offset, out var slice))
                    {
                        offset = buf.Length;
                        break;
                    }

                    if (fieldNum == 1)
                    {
                        var parsedTs = TryParseProtoTimestampMs(slice);
                        if (parsedTs.HasValue) tsMs = parsedTs;
                    }
                    else if (fieldNum == 9)
                    {
                        var parsedUsage = TryParseUsageProto(slice);
                        if (parsedUsage.HasValue) usage = parsedUsage;
                    }
                    break;
                case 5:
                    offset += 4;
                    break;
                default:
                    offset = buf.Length;
                    break;
            }
        }

        return new StepMetaParsed(tsMs, usage, fallbackModelEnum);
    }

    internal static GenMetaParsed ParseGenMetadataProto(ReadOnlySpan<byte> buf)
    {
        var result = new GenMetaParsed();
        var offset = 0;
        while (offset < buf.Length)
        {
            if (!TryReadVarint(buf, ref offset, out var tag))
            {
                break;
            }

            var fieldNum = (uint)(tag >> 3);
            var wireType = (int)(tag & 0x07);
            if (fieldNum == 0)
            {
                break;
            }

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(buf, ref offset, out var v))
                    {
                        offset = buf.Length;
                        break;
                    }

                    if (fieldNum == 2 && v <= int.MaxValue)
                    {
                        result.StepIndices.Add((int)v);
                    }
                    break;
                case 1:
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadLengthDelimited(buf, ref offset, out var slice))
                    {
                        offset = buf.Length;
                        break;
                    }

                    if (fieldNum == 2)
                    {
                        var pOff = 0;
                        while (pOff < slice.Length && TryReadVarint(slice, ref pOff, out var idx))
                        {
                            if (idx <= int.MaxValue)
                            {
                                result.StepIndices.Add((int)idx);
                            }
                        }
                    }
                    else if (fieldNum == 1)
                    {
                        ParseGenMetadataInner(slice, result);
                    }
                    break;
                case 5:
                    offset += 4;
                    break;
                default:
                    offset = buf.Length;
                    break;
            }
        }

        return result;
    }

    private static void ParseGenMetadataInner(ReadOnlySpan<byte> inner, GenMetaParsed result)
    {
        var offset = 0;
        while (offset < inner.Length)
        {
            if (!TryReadVarint(inner, ref offset, out var tag))
            {
                break;
            }

            var fieldNum = (uint)(tag >> 3);
            var wireType = (int)(tag & 0x07);
            if (fieldNum == 0)
            {
                break;
            }

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(inner, ref offset, out var v))
                    {
                        offset = inner.Length;
                        break;
                    }

                    if (fieldNum == 3 && v > 0 && v <= MaxPositiveInt64)
                    {
                        result.ModelEnumNumeric = v;
                    }
                    break;
                case 1:
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadLengthDelimited(inner, ref offset, out var slice))
                    {
                        offset = inner.Length;
                        break;
                    }

                    if (fieldNum == 4 && !slice.IsEmpty)
                    {
                        result.Usage = TryParseUsageProto(slice);
                    }
                    else if (fieldNum == 19 && !slice.IsEmpty)
                    {
                        var rm = Encoding.UTF8.GetString(slice).Trim();
                        if (!string.IsNullOrEmpty(rm))
                        {
                            result.ResponseModel = rm;
                        }
                    }
                    else if (fieldNum == 20 && !slice.IsEmpty)
                    {
                        string? k = null;
                        string? val = null;
                        var kvOff = 0;
                        while (kvOff < slice.Length && TryReadVarint(slice, ref kvOff, out var kvTag))
                        {
                            var kvField = (uint)(kvTag >> 3);
                            var kvWire = (int)(kvTag & 0x07);
                            if (kvWire == 2 && TryReadLengthDelimited(slice, ref kvOff, out var kvBytes))
                            {
                                if (kvField == 1) k = Encoding.UTF8.GetString(kvBytes);
                                else if (kvField == 2) val = Encoding.UTF8.GetString(kvBytes).Trim();
                            }
                            else if (kvWire == 0)
                            {
                                TryReadVarint(slice, ref kvOff, out _);
                            }
                            else if (kvWire == 1) kvOff += 8;
                            else if (kvWire == 5) kvOff += 4;
                            else break;
                        }

                        if (k == "model_enum" && !string.IsNullOrEmpty(val))
                        {
                            result.ModelEnumPlaceholder = val;
                        }
                    }
                    break;
                case 5:
                    offset += 4;
                    break;
                default:
                    offset = inner.Length;
                    break;
            }
        }
    }

    private static long? TryParseProtoTimestampMs(ReadOnlySpan<byte> buf)
    {
        ulong? secs = null;
        ulong nanos = 0;
        var offset = 0;
        while (offset < buf.Length && TryReadVarint(buf, ref offset, out var tag))
        {
            var fieldNum = (uint)(tag >> 3);
            var wireType = (int)(tag & 0x07);
            if (wireType == 0 && TryReadVarint(buf, ref offset, out var v))
            {
                if (fieldNum == 1 && v > 0 && v <= MaxPositiveInt64) secs = v;
                else if (fieldNum == 2 && v <= MaxPositiveInt64) nanos = v;
            }
            else if (wireType == 1) offset += 8;
            else if (wireType == 2 && !TryReadLengthDelimited(buf, ref offset, out _)) break;
            else if (wireType == 5) offset += 4;
            else break;
        }

        if (!secs.HasValue || secs.Value == 0)
        {
            return null;
        }

        try
        {
            return checked((long)secs.Value * 1000L + (long)(nanos / 1_000_000UL));
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> buf, ref int offset, out ulong value)
    {
        value = 0;
        for (var i = 0; i < 10; i++)
        {
            if (offset >= buf.Length)
            {
                return false;
            }

            var b = buf[offset++];
            if (i == 9)
            {
                if (b > 0x01)
                {
                    return false;
                }

                value |= (ulong)b << 63;
                return true;
            }

            value |= (ulong)(b & 0x7F) << (i * 7);
            if ((b & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadLengthDelimited(ReadOnlySpan<byte> buf, ref int offset, out ReadOnlySpan<byte> slice)
    {
        slice = default;
        if (!TryReadVarint(buf, ref offset, out var rawLen) || rawLen > (ulong)(buf.Length - offset))
        {
            return false;
        }

        var len = (int)rawLen;
        slice = buf.Slice(offset, len);
        offset += len;
        return true;
    }

    private static ulong ClampPositiveToken(ulong raw) => raw > MaxPositiveInt64 ? 0UL : raw;

    // ==================== Codex JSONL Rollout Telemetry Scanner ====================

    internal static CachedUsageEntry ParseCodexRolloutFile(string filePath, FileFingerprint fp)
    {
        var entry = new CachedUsageEntry
        {
            Size = fp.Size,
            MtimeMs = fp.MtimeMs,
            WalSize = 0,
            WalMtimeMs = 0,
            Groups = []
        };

        var grouped = new Dictionary<(long HourSlot, string ModelId), CachedUsageGroup>();
        var currentModel = "codex-unknown";
        string? prevSignature = null;
        ulong highWaterInput = 0;
        ulong highWaterCached = 0;
        ulong highWaterCacheWrite = 0;
        ulong highWaterOutput = 0;
        ulong highWaterReasoning = 0;
        var hasHighWater = false;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length < 20)
                {
                    continue;
                }

                // Fast string pre-filter before allocating JsonDocument
                var isTokenLine = line.Contains("\"token_count\"", StringComparison.Ordinal);
                var isModelLine = !isTokenLine
                    && (line.Contains("\"turn_context\"", StringComparison.Ordinal)
                        || line.Contains("\"session_meta\"", StringComparison.Ordinal));
                if (!isTokenLine && !isModelLine)
                {
                    continue;
                }

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(line);
                }
                catch
                {
                    continue;
                }

                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var type = ReadJsonString(root, "type");
                    if (isModelLine && root.TryGetProperty("payload", out var mPayload) && mPayload.ValueKind == JsonValueKind.Object)
                    {
                        var modelStr = ReadJsonString(mPayload, "model")
                            ?? ReadJsonString(mPayload, "model_name");
                        if (!string.IsNullOrWhiteSpace(modelStr))
                        {
                            currentModel = NormalizeCodexModelId(modelStr);
                        }

                        continue;
                    }

                    if (!string.Equals(type, "event_msg", StringComparison.Ordinal)
                        || !root.TryGetProperty("payload", out var payload)
                        || payload.ValueKind != JsonValueKind.Object
                        || !string.Equals(ReadJsonString(payload, "type"), "token_count", StringComparison.Ordinal)
                        || !payload.TryGetProperty("info", out var info)
                        || info.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var infoModel = ReadJsonString(info, "model")
                        ?? ReadJsonString(info, "model_name")
                        ?? ReadJsonString(payload, "model");
                    if (!string.IsNullOrWhiteSpace(infoModel))
                    {
                        currentModel = NormalizeCodexModelId(infoModel);
                    }

                    var hasTotal = TryReadCodexCounters(info, "total_token_usage", out var totIn, out var totCached, out var totCacheWrite, out var totOut, out var totReason);
                    var hasLast = TryReadCodexCounters(info, "last_token_usage", out var lastIn, out var lastCached, out var lastCacheWrite, out var lastOut, out var lastReason);
                    if (!hasTotal && !hasLast)
                    {
                        continue;
                    }

                    var sig = $"{(hasTotal ? $"{totIn}:{totCached}:{totCacheWrite}:{totOut}:{totReason}" : "-")}|{(hasLast ? $"{lastIn}:{lastCached}:{lastCacheWrite}:{lastOut}:{lastReason}" : "-")}";
                    var isDuplicate = hasTotal && string.Equals(prevSignature, sig, StringComparison.Ordinal);
                    prevSignature = sig;

                    ulong dIn = 0, dCached = 0, dCacheWrite = 0, dOut = 0, dReason = 0;
                    if (!isDuplicate)
                    {
                        if (hasLast)
                        {
                            dIn = lastIn;
                            dCached = lastCached;
                            dCacheWrite = lastCacheWrite;
                            dOut = lastOut;
                            dReason = lastReason;
                        }
                        else if (hasTotal)
                        {
                            if (hasHighWater)
                            {
                                dIn = totIn > highWaterInput ? totIn - highWaterInput : 0;
                                dCached = totCached > highWaterCached ? totCached - highWaterCached : 0;
                                dCacheWrite = totCacheWrite > highWaterCacheWrite ? totCacheWrite - highWaterCacheWrite : 0;
                                dOut = totOut > highWaterOutput ? totOut - highWaterOutput : 0;
                                dReason = totReason > highWaterReasoning ? totReason - highWaterReasoning : 0;
                            }
                            else
                            {
                                dIn = totIn;
                                dCached = totCached;
                                dCacheWrite = totCacheWrite;
                                dOut = totOut;
                                dReason = totReason;
                            }
                        }
                    }

                    if (hasTotal)
                    {
                        if (!hasHighWater)
                        {
                            highWaterInput = totIn;
                            highWaterCached = totCached;
                            highWaterCacheWrite = totCacheWrite;
                            highWaterOutput = totOut;
                            highWaterReasoning = totReason;
                            hasHighWater = true;
                        }
                        else
                        {
                            highWaterInput = Math.Max(highWaterInput, totIn);
                            highWaterCached = Math.Max(highWaterCached, totCached);
                            highWaterCacheWrite = Math.Max(highWaterCacheWrite, totCacheWrite);
                            highWaterOutput = Math.Max(highWaterOutput, totOut);
                            highWaterReasoning = Math.Max(highWaterReasoning, totReason);
                        }
                    }

                    if (dIn == 0 && dCached == 0 && dCacheWrite == 0 && dOut == 0 && dReason == 0)
                    {
                        continue;
                    }

                    // Codex `input_tokens` includes `cached_input_tokens`, and `output_tokens` includes `reasoning_output_tokens`.
                    // Split cleanly so TotalTokens = uncachedInput + pureOutput + thinking + cacheRead + cacheWrite with ZERO double-counting.
                    var clampedCached = Math.Min(dCached, dIn);
                    var uncachedInput = dIn - clampedCached;
                    var clampedThinking = Math.Min(dReason, dOut);
                    var pureOutput = dOut - clampedThinking;

                    var tsMs = TryParseJsonTimestampMs(root, "timestamp") ?? (long)fp.MtimeMs;
                    if (tsMs <= 0)
                    {
                        continue;
                    }

                    var hourSlot = tsMs / 3_600_000L;
                    var key = (hourSlot, currentModel);
                    if (!grouped.TryGetValue(key, out var acc))
                    {
                        acc = new CachedUsageGroup { TimestampMs = tsMs, ModelId = currentModel };
                        grouped[key] = acc;
                    }
                    else if (tsMs > acc.TimestampMs)
                    {
                        acc.TimestampMs = tsMs;
                    }

                    acc.Turns += 1;
                    acc.Input = SaturatingAdd(acc.Input, uncachedInput);
                    acc.Output = SaturatingAdd(acc.Output, pureOutput);
                    acc.Thinking = SaturatingAdd(acc.Thinking, clampedThinking);
                    acc.CacheRead = SaturatingAdd(acc.CacheRead, clampedCached);
                    acc.CacheWrite = SaturatingAdd(acc.CacheWrite, dCacheWrite);
                }
            }
        }
        catch
        {
        }

        entry.Groups = grouped.Values.OrderBy(g => g.TimestampMs).ToList();
        return entry;
    }

    private static bool TryReadCodexCounters(
        JsonElement info,
        string propName,
        out ulong input,
        out ulong cached,
        out ulong cacheWrite,
        out ulong output,
        out ulong reasoning)
    {
        input = cached = cacheWrite = output = reasoning = 0;
        if (!info.TryGetProperty(propName, out var obj) || obj.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var any = false;
        if (TryReadJsonUInt64(obj, "input_tokens", out input)) any = true;
        if (TryReadJsonUInt64(obj, "cached_input_tokens", out cached)) any = true;
        if (TryReadJsonUInt64(obj, "cache_write_input_tokens", out cacheWrite)) any = true;
        if (TryReadJsonUInt64(obj, "output_tokens", out output)) any = true;
        if (TryReadJsonUInt64(obj, "reasoning_output_tokens", out reasoning)) any = true;
        return any;
    }

    // ==================== Model Resolution & Reference Pricing (Cockpit-aligned) ====================

    internal static string ResolveAntigravityModelId(string? rawModelEnum, string? responseModel)
    {
        if (!string.IsNullOrWhiteSpace(rawModelEnum)
            && BuiltInAntigravityEnumModels.TryGetValue(rawModelEnum.Trim(), out var mappedEnum))
        {
            return mappedEnum;
        }

        if (!string.IsNullOrWhiteSpace(responseModel))
        {
            var resp = responseModel.Trim().ToLowerInvariant();
            if (resp is "gemini-3.8-flash" or "gemini-3.8-flash-n" or "gemini-3.8-flash-control") return "gemini-3.8-flash-high";
            if (resp == "gemini-4-argon") return "gemini-4-argon-high";
            if (resp == "gemini-4-carbon") return "gemini-4-carbon-high";
            if (resp == "gemini-4-neon") return "gemini-4-neon-high";
            if (resp is "gemini-4-hydrogen-extra-high" or "gemini-4-hydrogen-tiered-xhigh") return "gemini-4-hydrogen-xhigh";
            if (resp is "gemini-4-hydrogen-tiered-high") return "gemini-4-hydrogen-high";
            if (!IsNumericOrPlaceholder(resp)) return resp;
        }

        if (!string.IsNullOrWhiteSpace(rawModelEnum))
        {
            var raw = rawModelEnum.Trim();
            if (ulong.TryParse(raw, out var n))
            {
                return n >= 1000 ? $"model-m{n - 1000}" : $"model-{n}";
            }

            if (raw.StartsWith("MODEL_PLACEHOLDER_", StringComparison.OrdinalIgnoreCase))
            {
                return "model-" + raw["MODEL_PLACEHOLDER_".Length..].ToLowerInvariant();
            }

            return raw.ToLowerInvariant();
        }

        return "unknown";
    }

    private static string NormalizeCodexModelId(string raw)
    {
        var trimmed = raw.Trim();
        var slash = trimmed.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < trimmed.Length)
        {
            trimmed = trimmed[(slash + 1)..];
        }

        return trimmed.ToLowerInvariant();
    }

    internal static string FormatModelDisplayName(string modelId)
    {
        var trimmed = (modelId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Equals("unknown", StringComparison.OrdinalIgnoreCase))
        {
            return "Unknown";
        }

        return trimmed.ToLowerInvariant() switch
        {
            "gemini-3.8-flash-high" => "Gemini 3.8 Flash (High)",
            "gemini-3.8-flash-tiered" => "Gemini 3.8 Flash (Tiered)",
            "gemini-4-argon-high" => "Gemini 4 Argon (High)",
            "gemini-4-carbon-high" => "Gemini 4 Carbon (High)",
            "gemini-4-neon-high" => "Gemini 4 Neon (High)",
            "gemini-4-neon-medium" => "Gemini 4 Neon (Medium)",
            "gemini-4-neon-xhigh" => "Gemini 4 Neon (XHigh)",
            "claude-opus-5-5-high" => "Claude Opus 5.5 (High)",
            "claude-opus-5-5-medium" => "Claude Opus 5.5 (Medium)",
            "gpt-oss-120b-medium" => "GPT-OSS 120B (Medium)",
            _ => FormatGenericModelName(trimmed)
        };
    }

    private static string FormatGenericModelName(string trimmed)
    {
        var parts = trimmed.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "Unknown";
        }

        string? suffix = null;
        var count = parts.Length;
        if (count >= 2)
        {
            suffix = parts[^1].ToLowerInvariant() switch
            {
                "high" => "(High)",
                "medium" => "(Medium)",
                "low" => "(Low)",
                "xhigh" => "(XHigh)",
                "tiered" => "(Tiered)",
                "minimal" => "(Minimal)",
                _ => null
            };
            if (suffix is not null) count--;
        }

        var tokens = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var tok = parts[i];
            var lower = tok.ToLowerInvariant();
            if (tok.All(char.IsAsciiDigit) && i + 1 < count && parts[i + 1].All(char.IsAsciiDigit))
            {
                tokens.Add($"{tok}.{parts[i + 1]}");
                i++;
                continue;
            }

            tokens.Add(lower switch
            {
                "gpt" => "GPT",
                "oss" => "OSS",
                "ai" => "AI",
                "llm" => "LLM",
                "codex" => "Codex",
                _ => char.ToUpperInvariant(tok[0]) + tok[1..]
            });
        }

        var label = string.Join(' ', tokens);
        return suffix is null ? label : $"{label} {suffix}";
    }

    internal static (double CostUsd, double SavingsUsd) EstimateCostUsd(string modelId, TokenBreakdown tokens, long? tsMs = null)
    {
        var (inRate, outRate, cacheReadRate, cacheWriteRate) = ResolveModelPricingRate(modelId, tsMs);
        var combinedOutput = SaturatingAdd(tokens.OutputTokens, tokens.ThinkingTokens);
        var cost = (tokens.InputTokens * inRate
            + combinedOutput * outRate
            + tokens.CacheReadTokens * cacheReadRate
            + tokens.CacheWriteTokens * cacheWriteRate) / 1_000_000.0;
        var savings = tokens.CacheReadTokens * Math.Max(0.0, inRate - cacheReadRate) / 1_000_000.0;
        return (RoundUsd(cost), RoundUsd(savings));
    }

    private static (double InRate, double OutRate, double CacheReadRate, double CacheWriteRate) ResolveModelPricingRate(
        string modelId,
        long? tsMs)
    {
        var lower = (modelId ?? string.Empty).Trim().ToLowerInvariant();
        if (lower.StartsWith("claude-opus-5-5")) return (4.00, 20.00, 0.20, 5.00);
        if (lower.StartsWith("claude-opus-4-5") || lower.StartsWith("claude-opus-4-6")) return (5.00, 25.00, 0.50, 6.25);
        if (lower.StartsWith("claude-opus-4")) return (15.00, 75.00, 1.50, 18.75);
        if (lower.StartsWith("claude-opus-")) return (4.00, 20.00, 0.20, 5.00);
        if (lower.StartsWith("claude-sonnet-5-5")) return (2.00, 10.00, 0.10, 2.50);
        if (lower.StartsWith("claude-sonnet-")) return (3.00, 15.00, 0.30, 3.75);
        if (lower.StartsWith("claude-haiku-")) return (1.00, 5.00, 0.10, 1.25);

        if (lower.Contains("argon") || lower.Contains("carbon") || lower.Contains("pro-orchestrator"))
        {
            return tsMs.HasValue && tsMs.Value < TsDec1_2026Ms
                ? (2.00, 10.00, 0.10, 0.0)
                : (4.00, 20.00, 0.20, 0.0);
        }

        if (lower.Contains("neon"))
        {
            return (3.00, 15.00, 0.15, tsMs.HasValue && tsMs.Value >= TsJan12_2027Ms ? 3.75 : 0.0);
        }

        if (lower.Contains("hydrogen") || lower.Contains("flash-worker"))
        {
            return (1.50, 7.50, 0.075, tsMs.HasValue && tsMs.Value >= TsJan12_2027Ms ? 1.875 : 0.0);
        }

        if (lower.Contains("3.1-pro") || lower.Contains("3-pro")) return (2.00, 12.00, 0.20, 2.00);
        if (lower.Contains("2.5-pro")) return (1.25, 10.00, 0.125, 1.25);
        if (lower.Contains("2.5-flash-lite")) return (0.10, 0.40, 0.01, 0.10);
        if (lower.Contains("3.8-flash"))
        {
            return tsMs.HasValue && tsMs.Value >= TsJan1_2027Ms
                ? (1.50, 7.50, 0.15, 0.0)
                : (0.75, 3.75, 0.075, 0.0);
        }

        if (lower.Contains("3.1-flash") || lower.Contains("3-flash")) return (0.50, 3.00, 0.05, 0.50);
        if (lower.StartsWith("gpt-5") || lower.StartsWith("gpt-6") || lower.Contains("codex")) return (1.25, 10.00, 0.125, 0.0);
        if (lower.StartsWith("o3") || lower.StartsWith("o4")) return (2.00, 8.00, 0.50, 0.0);
        if (lower.StartsWith("gpt-oss-120b")) return (0.15, 0.60, 0.075, 0.15);
        if (lower.StartsWith("gpt-")) return (2.50, 10.00, 1.25, 0.0);
        return (0.30, 2.50, 0.03, 0.30);
    }

    // ==================== Discovery, Fingerprints & Incremental Cache ====================

    private static string ResolveAntigravityDataDir(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return Path.GetFullPath(overrideDir);
        }

        var envDir = Environment.GetEnvironmentVariable("ANTIGRAVITY_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return Path.GetFullPath(envDir.Trim());
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".gemini",
            "antigravity");
    }

    private static List<string> DiscoverCodexRolloutFiles(string codexHome)
    {
        var files = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var sessionsDir = Path.Combine(codexHome, "sessions");
        if (Directory.Exists(sessionsDir))
        {
            foreach (var f in EnumerateFilesSafe(sessionsDir, "*.jsonl", SearchOption.AllDirectories))
            {
                if (seenNames.Add(Path.GetFileName(f)))
                {
                    files.Add(f);
                }
            }
        }

        var archivedDir = Path.Combine(codexHome, "archived_sessions");
        if (Directory.Exists(archivedDir))
        {
            foreach (var f in EnumerateFilesSafe(archivedDir, "*.jsonl", SearchOption.TopDirectoryOnly))
            {
                if (seenNames.Add(Path.GetFileName(f)))
                {
                    files.Add(f);
                }
            }
        }

        return files;
    }

    private static IEnumerable<string> EnumerateFilesSafe(string dir, string pattern, SearchOption option)
    {
        try
        {
            return Directory.EnumerateFiles(dir, pattern, option).ToList();
        }
        catch
        {
            return [];
        }
    }

    internal readonly record struct FileFingerprint(ulong Size, ulong MtimeMs, ulong WalSize, ulong WalMtimeMs);

    internal static FileFingerprint BuildFingerprint(string path, bool includeWal)
    {
        var (size, mtime) = StatFile(path);
        ulong walSize = 0, walMtime = 0;
        if (includeWal)
        {
            (walSize, walMtime) = StatFile(path + "-wal");
        }

        return new FileFingerprint(size, mtime, walSize, walMtime);
    }

    private static (ulong Size, ulong MtimeMs) StatFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists)
            {
                return (0, 0);
            }

            var ms = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            return ((ulong)Math.Max(0, fi.Length), ms > 0 ? (ulong)ms : 0UL);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static PersistedUsageCache LoadOrInitCache(string cachePath, bool forceRescan)
    {
        lock (CacheGate)
        {
            if (forceRescan)
            {
                var fresh = new PersistedUsageCache { SchemaVersion = CacheSchemaVersion };
                _memoryCache = fresh;
                _memoryCachePath = cachePath;
                return fresh;
            }

            if (_memoryCache is not null && string.Equals(_memoryCachePath, cachePath, StringComparison.OrdinalIgnoreCase))
            {
                return _memoryCache;
            }

            try
            {
                if (File.Exists(cachePath))
                {
                    var json = File.ReadAllText(cachePath, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<PersistedUsageCache>(json, CacheJsonOptions);
                    if (loaded is not null && loaded.SchemaVersion == CacheSchemaVersion)
                    {
                        loaded.Entries ??= new Dictionary<string, CachedUsageEntry>(StringComparer.OrdinalIgnoreCase);
                        _memoryCache = loaded;
                        _memoryCachePath = cachePath;
                        return loaded;
                    }
                }
            }
            catch
            {
            }

            var created = new PersistedUsageCache { SchemaVersion = CacheSchemaVersion };
            _memoryCache = created;
            _memoryCachePath = cachePath;
            return created;
        }
    }

    private static void SaveCacheSafe(string cachePath, PersistedUsageCache cache)
    {
        lock (CacheGate)
        {
            try
            {
                var dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var temp = cachePath + ".tmp." + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, JsonSerializer.Serialize(cache, CacheJsonOptions), new UTF8Encoding(false));
                File.Move(temp, cachePath, overwrite: true);
            }
            catch
            {
            }
        }
    }

    private static bool IsNumericOrPlaceholder(string s) =>
        string.IsNullOrWhiteSpace(s)
        || s.Equals("unknown", StringComparison.OrdinalIgnoreCase)
        || s.StartsWith("model_placeholder_", StringComparison.OrdinalIgnoreCase)
        || s.All(char.IsAsciiDigit);

    private static string? ReadJsonString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;

    private static bool TryReadJsonUInt64(JsonElement obj, string prop, out ulong value)
    {
        value = 0;
        if (obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetUInt64(out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static long? TryParseJsonTimestampMs(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(el.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            return dto.ToUnixTimeMilliseconds();
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n) && n > 0)
        {
            return n > 10_000_000_000L ? n : n * 1000L;
        }

        return null;
    }

    private static ulong SaturatingAdd(ulong a, ulong b)
    {
        var s = a + b;
        return s < a ? ulong.MaxValue : s;
    }

    private static double RoundUsd(double val) =>
        !double.IsFinite(val) || val <= 0.0 ? 0.0 : Math.Round(val, 4, MidpointRounding.AwayFromZero);

    private sealed class BucketAccumulator(string key, string label, string dateKey)
    {
        public string Key { get; } = key;
        public string Label { get; } = label;
        public string DateKey { get; } = dateKey;
        public TokenBreakdown Tokens { get; set; }
        public int Turns { get; set; }
        public HashSet<string> Sessions { get; } = new(StringComparer.Ordinal);
        public double CostUsd { get; set; }
        public double SavingsUsd { get; set; }
    }

    private sealed class ModelAccumulator(string modelId, string displayName, string sourceTag)
    {
        public string ModelId { get; } = modelId;
        public string DisplayName { get; } = displayName;
        public string SourceTag { get; } = sourceTag;
        public TokenBreakdown Tokens { get; set; }
        public int Turns { get; set; }
        public HashSet<string> Sessions { get; } = new(StringComparer.Ordinal);
        public double CostUsd { get; set; }
        public double SavingsUsd { get; set; }
    }

    internal sealed class PersistedUsageCache
    {
        public int SchemaVersion { get; set; } = CacheSchemaVersion;
        public Dictionary<string, CachedUsageEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class CachedUsageEntry
    {
        public ulong Size { get; set; }
        public ulong MtimeMs { get; set; }
        public ulong WalSize { get; set; }
        public ulong WalMtimeMs { get; set; }
        public List<CachedUsageGroup> Groups { get; set; } = [];

        public bool FingerprintEquals(FileFingerprint fp) =>
            Size == fp.Size && MtimeMs == fp.MtimeMs && WalSize == fp.WalSize && WalMtimeMs == fp.WalMtimeMs;
    }

    internal sealed class CachedUsageGroup
    {
        public long TimestampMs { get; set; }
        public string ModelId { get; set; } = "unknown";
        public int Turns { get; set; }
        public ulong Input { get; set; }
        public ulong Output { get; set; }
        public ulong Thinking { get; set; }
        public ulong CacheRead { get; set; }
        public ulong CacheWrite { get; set; }
    }
}
