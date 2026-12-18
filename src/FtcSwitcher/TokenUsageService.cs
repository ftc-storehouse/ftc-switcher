using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal enum TokenUsageSourceFilter { All = 0, Antigravity = 1, Codex = 2 }
internal enum TokenUsageRangePreset { Today = 0, Days7 = 1, Days30 = 2, Month = 3, All = 4 }

internal readonly record struct TokenBreakdown(ulong InputTokens, ulong OutputTokens, ulong ThinkingTokens, ulong CacheReadTokens, ulong CacheWriteTokens)
{
    public ulong TotalTokens => SatAdd(SatAdd(InputTokens, OutputTokens), SatAdd(ThinkingTokens, SatAdd(CacheReadTokens, CacheWriteTokens)));
    public ulong CacheTokens => SatAdd(CacheReadTokens, CacheWriteTokens);
    public double? CacheHitRatePercent { get { var d = SatAdd(InputTokens, SatAdd(CacheWriteTokens, CacheReadTokens)); return d == 0 ? null : Math.Round((double)CacheReadTokens * 100.0 / d, 1); } }
    public TokenBreakdown Add(TokenBreakdown o) => new(SatAdd(InputTokens, o.InputTokens), SatAdd(OutputTokens, o.OutputTokens), SatAdd(ThinkingTokens, o.ThinkingTokens), SatAdd(CacheReadTokens, o.CacheReadTokens), SatAdd(CacheWriteTokens, o.CacheWriteTokens));
    internal static ulong SatAdd(ulong a, ulong b) => a + b < a ? ulong.MaxValue : a + b;
}

internal sealed record TokenUsageBucketPoint(string BucketKey, string Label, string DateKey, TokenBreakdown Tokens, int TurnCount, int SessionCount, double EstimatedCostUsd, double CacheSavingsUsd);
internal sealed record TokenUsageModelRow(string ModelId, string DisplayName, string SourceTag, TokenBreakdown Tokens, int TurnCount, int SessionCount, double SharePercent, double EstimatedCostUsd, double CacheSavingsUsd);
internal sealed record TokenUsageSummaryReport(TokenUsageSourceFilter Source, TokenUsageRangePreset Range, bool IsHourly, DateOnly StartDateLocal, DateOnly EndDateLocal, TokenBreakdown Totals, int TotalTurns, int TotalSessions, int ActiveDays, double EstimatedCostUsd, double CacheSavingsUsd, IReadOnlyList<TokenUsageBucketPoint> Series, IReadOnlyList<TokenUsageModelRow> ByModel, DateTime ScannedAtUtc, long ScanDurationMs, int FilesScanned, int CacheHits);

internal static class TokenUsageService
{
    private const int CacheSchemaVersion = 1;
    private const ulong MaxPosI64 = 0x7FFF_FFFF_FFFF_FFFF;
    private const long TsDec1_2026Ms = 1_796_083_200_000, TsJan1_2027Ms = 1_798_761_600_000, TsJan12_2027Ms = 1_799_712_000_000;
    private static readonly object CacheGate = new();
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static PersistedUsageCache? _memoryCache;
    private static string? _memoryCachePath;

    private static readonly Dictionary<string, string> BuiltInEnumModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["246"] = "gemini-2.5-pro", ["327"] = "gemini-2.5-pro", ["331"] = "gemini-2.5-pro",
        ["281"] = "claude-sonnet-4", ["282"] = "claude-sonnet-4", ["290"] = "claude-opus-4", ["291"] = "claude-opus-4",
        ["312"] = "gemini-2.5-flash", ["313"] = "gemini-2.5-flash", ["329"] = "gemini-2.5-flash", ["332"] = "gemini-2.5-flash", ["330"] = "gemini-2.5-flash-lite",
        ["333"] = "claude-sonnet-4-5-thinking", ["334"] = "claude-sonnet-4-5-thinking", ["340"] = "claude-haiku-4-5", ["341"] = "claude-haiku-4-5",
        ["342"] = "gpt-oss-120b-medium", ["MODEL_OPENAI_GPT_OSS_120B_MEDIUM"] = "gpt-oss-120b-medium",
        ["1007"] = "gemini-3-pro-high", ["MODEL_PLACEHOLDER_M7"] = "gemini-3-pro-high", ["1008"] = "gemini-3-pro-low", ["MODEL_PLACEHOLDER_M8"] = "gemini-3-pro-low",
        ["1012"] = "claude-opus-4-5-thinking", ["MODEL_PLACEHOLDER_M12"] = "claude-opus-4-5-thinking", ["1018"] = "gemini-3-flash", ["MODEL_PLACEHOLDER_M18"] = "gemini-3-flash",
        ["1026"] = "claude-opus-4-6-thinking", ["MODEL_PLACEHOLDER_M26"] = "claude-opus-4-6-thinking", ["1035"] = "claude-sonnet-4-6-thinking", ["MODEL_PLACEHOLDER_M35"] = "claude-sonnet-4-6-thinking",
        ["1036"] = "gemini-3.1-pro-low", ["MODEL_PLACEHOLDER_M36"] = "gemini-3.1-pro-low", ["1037"] = "gemini-3.1-pro-high", ["MODEL_PLACEHOLDER_M37"] = "gemini-3.1-pro-high",
        ["1318"] = "gemini-3.8-flash-high", ["1319"] = "gemini-3.8-flash-high", ["1320"] = "gemini-3.8-flash-high", ["MODEL_PLACEHOLDER_M318"] = "gemini-3.8-flash-high", ["MODEL_PLACEHOLDER_M319"] = "gemini-3.8-flash-high", ["MODEL_PLACEHOLDER_M320"] = "gemini-3.8-flash-high",
        ["1322"] = "gemini-3.8-flash-tiered", ["MODEL_PLACEHOLDER_M322"] = "gemini-3.8-flash-tiered",
        ["1400"] = "claude-opus-5-5-low", ["MODEL_PLACEHOLDER_M400"] = "claude-opus-5-5-low", ["1401"] = "claude-opus-5-5-medium", ["MODEL_PLACEHOLDER_M401"] = "claude-opus-5-5-medium", ["1402"] = "claude-opus-5-5-high", ["MODEL_PLACEHOLDER_M402"] = "claude-opus-5-5-high",
        ["1403"] = "claude-sonnet-5-5-low", ["MODEL_PLACEHOLDER_M403"] = "claude-sonnet-5-5-low", ["1404"] = "claude-sonnet-5-5-medium", ["MODEL_PLACEHOLDER_M404"] = "claude-sonnet-5-5-medium", ["1405"] = "claude-sonnet-5-5-high", ["MODEL_PLACEHOLDER_M405"] = "claude-sonnet-5-5-high",
        ["1417"] = "gemini-4-argon-high", ["MODEL_PLACEHOLDER_M417"] = "gemini-4-argon-high", ["1418"] = "gemini-4-argon-medium", ["MODEL_PLACEHOLDER_M418"] = "gemini-4-argon-medium", ["1419"] = "gemini-4-argon-low", ["MODEL_PLACEHOLDER_M419"] = "gemini-4-argon-low",
        ["1427"] = "gemini-4-carbon-high", ["1670"] = "gemini-4-carbon-high", ["MODEL_PLACEHOLDER_M427"] = "gemini-4-carbon-high", ["MODEL_PLACEHOLDER_M670"] = "gemini-4-carbon-high",
        ["1437"] = "gemini-4-neon-high", ["MODEL_PLACEHOLDER_M437"] = "gemini-4-neon-high", ["1438"] = "gemini-4-neon-medium", ["MODEL_PLACEHOLDER_M438"] = "gemini-4-neon-medium",
        ["1525"] = "gemini-4-hydrogen-high", ["1530"] = "gemini-4-hydrogen-high", ["MODEL_PLACEHOLDER_M525"] = "gemini-4-hydrogen-high", ["MODEL_PLACEHOLDER_M530"] = "gemini-4-hydrogen-high",
        ["1526"] = "gemini-4-hydrogen-medium", ["MODEL_PLACEHOLDER_M526"] = "gemini-4-hydrogen-medium", ["1527"] = "gemini-4-hydrogen-low", ["MODEL_PLACEHOLDER_M527"] = "gemini-4-hydrogen-low",
        ["1528"] = "gemini-4-hydrogen", ["1578"] = "gemini-4-hydrogen", ["MODEL_PLACEHOLDER_M528"] = "gemini-4-hydrogen", ["MODEL_PLACEHOLDER_M578"] = "gemini-4-hydrogen",
        ["1531"] = "gemini-4-hydrogen-xhigh", ["MODEL_PLACEHOLDER_M531"] = "gemini-4-hydrogen-xhigh", ["1532"] = "gemini-4-neon-high", ["1533"] = "gemini-4-neon-medium", ["1535"] = "gemini-4-neon-xhigh",
        ["1667"] = "gemini-pro-orchestrator", ["MODEL_PLACEHOLDER_M667"] = "gemini-pro-orchestrator", ["1668"] = "gemini-argon-orchestrator", ["1681"] = "gemini-argon-orchestrator",
        ["MODEL_PLACEHOLDER_M668"] = "gemini-argon-orchestrator", ["MODEL_PLACEHOLDER_M681"] = "gemini-argon-orchestrator", ["1669"] = "gemini-flash-worker-agy", ["MODEL_PLACEHOLDER_M669"] = "gemini-flash-worker-agy"
    };

    public static TokenUsageSummaryReport QueryUsage(
        TokenUsageSourceFilter source = TokenUsageSourceFilter.All, TokenUsageRangePreset range = TokenUsageRangePreset.Days30,
        string? antigravityDataDirOverride = null, string? codexHomeOverride = null, string? appDataOverride = null,
        DateTime? nowLocalOverride = null, bool forceRescan = false)
    {
        var sw = Stopwatch.StartNew();
        var today = DateOnly.FromDateTime(nowLocalOverride ?? DateTime.Now);
        var cachePath = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cache", "token-usage-cache-v1.json");
        var cache = LoadOrInitCache(cachePath, forceRescan);
        bool dirty = false; int scanned = 0, hits = 0;
        var records = new List<(string Tag, string Key, CachedUsageEntry Entry)>();

        void ScanSource(string tag, string prefix, IEnumerable<string> files, bool wal, Func<string, FileFingerprint, CachedUsageEntry> parser)
        {
            foreach (var f in files)
            {
                scanned++;
                var k = prefix + f.ToLowerInvariant();
                var fp = BuildFingerprint(f, wal);
                if (!forceRescan && cache.Entries.TryGetValue(k, out var ex) && ex.FingerprintEquals(fp)) { hits++; records.Add((tag, k, ex)); continue; }
                var parsed = parser(f, fp);
                cache.Entries[k] = parsed; dirty = true; records.Add((tag, k, parsed));
            }
        }

        if (source is TokenUsageSourceFilter.All or TokenUsageSourceFilter.Antigravity)
        {
            var convDir = Path.Combine(ResolveAntigravityDataDir(antigravityDataDirOverride), "conversations");
            if (Directory.Exists(convDir)) ScanSource("Antigravity", "ag:", EnumerateSafe(convDir, "*.db", SearchOption.TopDirectoryOnly), true, ParseAntigravityConversationDb);
        }
        if (source is TokenUsageSourceFilter.All or TokenUsageSourceFilter.Codex)
            ScanSource("Codex", "codex:", DiscoverCodexRollouts(CodexConfigService.ResolveCodexHome(codexHomeOverride)), false, ParseCodexRolloutFile);
        if (dirty) SaveCacheSafe(cachePath, cache);

        var (startDate, endDate, isHourly) = range switch
        {
            TokenUsageRangePreset.Today => (today, today, true),
            TokenUsageRangePreset.Days7 => (today.AddDays(-6), today, false),
            TokenUsageRangePreset.Month => (new DateOnly(today.Year, today.Month, 1), today, false),
            TokenUsageRangePreset.All => (DateOnly.MinValue, DateOnly.MaxValue, false),
            _ => (today.AddDays(-29), today, false)
        };

        TokenBreakdown totals = default; int totalTurns = 0; double totalCost = 0, totalSav = 0;
        var sessions = new HashSet<string>(StringComparer.Ordinal);
        var activeDates = new HashSet<DateOnly>();
        var buckets = new Dictionary<string, Accum>(StringComparer.Ordinal);
        var models = new Dictionary<string, Accum>(StringComparer.OrdinalIgnoreCase);

        foreach (var (tag, sKey, entry) in records)
        {
            if (entry.Groups is null) continue;
            foreach (var g in entry.Groups)
            {
                if (g.TimestampMs <= 0) continue;
                var ldt = DateTimeOffset.FromUnixTimeMilliseconds(g.TimestampMs).LocalDateTime;
                var ld = DateOnly.FromDateTime(ldt);
                if (range != TokenUsageRangePreset.All && (ld < startDate || ld > endDate)) continue;
                var tok = new TokenBreakdown(g.Input, g.Output, g.Thinking, g.CacheRead, g.CacheWrite);
                if (tok.TotalTokens == 0 && g.Turns == 0) continue;

                var mid = string.IsNullOrWhiteSpace(g.ModelId) ? "unknown" : g.ModelId;
                var (cost, sav) = EstimateCostUsd(mid, tok, g.TimestampMs);
                totals = totals.Add(tok); totalTurns += g.Turns; totalCost += cost; totalSav += sav;
                sessions.Add(sKey); activeDates.Add(ld);

                var bKey = isHourly ? $"{ld:yyyy-MM-dd}T{ldt.Hour:D2}" : ld.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!buckets.TryGetValue(bKey, out var ba)) buckets[bKey] = ba = new(bKey, isHourly ? $"{ldt.Hour:D2}:00" : ld.ToString("MM-dd", CultureInfo.InvariantCulture), ld.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                ba.Add(tok, g.Turns, sKey, cost, sav);

                var mKey = $"{tag}|{mid}";
                if (!models.TryGetValue(mKey, out var ma)) models[mKey] = ma = new(mid, FormatModelDisplayName(mid), tag);
                ma.Add(tok, g.Turns, sKey, cost, sav);
            }
        }

        if (range == TokenUsageRangePreset.All)
            (startDate, endDate) = activeDates.Count > 0 ? (activeDates.Min(), activeDates.Max() > today ? activeDates.Max() : today) : (today.AddDays(-29), today);

        var series = BuildSeries(startDate, endDate, isHourly, buckets);
        var grand = totals.TotalTokens;
        var byModel = models.Values.OrderByDescending(m => m.Tokens.TotalTokens).ThenByDescending(m => m.Turns)
            .Select(m => new TokenUsageModelRow(m.A, m.B, m.C, m.Tokens, m.Turns, m.Sessions.Count, grand > 0 ? Math.Round((double)m.Tokens.TotalTokens * 100.0 / grand, 1) : 0, RoundUsd(m.Cost), RoundUsd(m.Sav))).ToList();
        sw.Stop();
        return new(source, range, isHourly, startDate, endDate, totals, totalTurns, sessions.Count, activeDates.Count, RoundUsd(totalCost), RoundUsd(totalSav), series, byModel, DateTime.UtcNow, sw.ElapsedMilliseconds, scanned, hits);
    }

    public static string FormatCompactTokens(ulong t, int dec = 1) =>
        t >= 1_000_000_000UL ? (t / 1_000_000_000.0).ToString($"F{Math.Max(dec, 2)}", CultureInfo.InvariantCulture) + "B"
        : t >= 1_000_000UL ? (t / 1_000_000.0).ToString($"F{dec}", CultureInfo.InvariantCulture) + "M"
        : t >= 1_000UL ? (t / 1_000.0).ToString($"F{dec}", CultureInfo.InvariantCulture) + "K"
        : t.ToString(CultureInfo.InvariantCulture);

    public static string FormatUsdShort(double u) =>
        !double.IsFinite(u) || u <= 0 ? "$0.00" : u >= 1000 ? $"${u / 1000.0:F2}K" : u >= 100 ? $"${u:F1}" : u >= 0.01 ? $"${u:F2}" : "<$0.01";

    public static string FormatRangeLabel(TokenUsageRangePreset r) => r switch { TokenUsageRangePreset.Today => "今天", TokenUsageRangePreset.Days7 => "近 7 天", TokenUsageRangePreset.Month => "本月", TokenUsageRangePreset.All => "全部", _ => "近 30 天" };
    public static TokenUsageRangePreset ParseRangePreset(string? s) => (s ?? "").Trim().ToLowerInvariant() switch { "today" or "1d" => TokenUsageRangePreset.Today, "7d" or "7" or "week" => TokenUsageRangePreset.Days7, "month" or "this-month" => TokenUsageRangePreset.Month, "all" => TokenUsageRangePreset.All, _ => TokenUsageRangePreset.Days30 };
    public static TokenUsageSourceFilter ParseSourceFilter(string? s) => (s ?? "").Trim().ToLowerInvariant() switch { "antigravity" or "ag" => TokenUsageSourceFilter.Antigravity, "codex" => TokenUsageSourceFilter.Codex, _ => TokenUsageSourceFilter.All };

    private static List<TokenUsageBucketPoint> BuildSeries(DateOnly start, DateOnly end, bool hourly, Dictionary<string, Accum> map)
    {
        var list = new List<TokenUsageBucketPoint>();
        if (hourly)
        {
            var ds = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            for (var h = 0; h < 24; h++)
            {
                var k = $"{ds}T{h:D2}";
                list.Add(map.TryGetValue(k, out var a) ? new(k, $"{h:D2}:00", ds, a.Tokens, a.Turns, a.Sessions.Count, RoundUsd(a.Cost), RoundUsd(a.Sav)) : new(k, $"{h:D2}:00", ds, default, 0, 0, 0, 0));
            }
            return list;
        }
        if (end.DayNumber - start.DayNumber + 1 > 366)
            return map.Values.OrderBy(b => b.A, StringComparer.Ordinal).Select(b => new TokenUsageBucketPoint(b.A, b.B, b.C, b.Tokens, b.Turns, b.Sessions.Count, RoundUsd(b.Cost), RoundUsd(b.Sav))).ToList();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            var ds = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var lb = d.ToString("MM-dd", CultureInfo.InvariantCulture);
            list.Add(map.TryGetValue(ds, out var a) ? new(ds, lb, ds, a.Tokens, a.Turns, a.Sessions.Count, RoundUsd(a.Cost), RoundUsd(a.Sav)) : new(ds, lb, ds, default, 0, 0, 0, 0));
        }
        return list;
    }

    internal readonly record struct ProtoUsageParsed(ulong? ModelEnum, ulong InputTokens, ulong OutputTokens, ulong ThinkingTokens, ulong CacheReadTokens, ulong CacheWriteTokens);
    internal readonly record struct StepMetaParsed(long? TimestampMs, ProtoUsageParsed? Usage, ulong? FallbackModelEnum);
    internal sealed class GenMetaParsed { public List<int> StepIndices { get; } = []; public ulong? ModelEnumNumeric { get; set; } public string? ModelEnumPlaceholder { get; set; } public string? ResponseModel { get; set; } public ProtoUsageParsed? Usage { get; set; } }

    internal static CachedUsageEntry ParseAntigravityConversationDb(string dbPath, FileFingerprint fp)
    {
        var entry = new CachedUsageEntry { Size = fp.Size, MtimeMs = fp.MtimeMs, WalSize = fp.WalSize, WalMtimeMs = fp.WalMtimeMs };
        if (!AntigravitySqliteHelper.TryReadConversationTelemetryBlobs(dbPath, out var steps, out var gens, true) || steps.Count == 0) return entry;
        var genMap = new Dictionary<int, GenMetaParsed>();
        foreach (var gb in gens) { var g = ParseGenMetadataProto(gb); foreach (var si in g.StepIndices) genMap[si] = g; }

        var fbTs = fp.WalMtimeMs > 0 ? (long)fp.WalMtimeMs : (long)fp.MtimeMs;
        var grouped = new Dictionary<(long, string), CachedUsageGroup>();
        foreach (var (idx, blob) in steps)
        {
            var sm = ParseStepMetadataProto(blob);
            genMap.TryGetValue(idx, out var gm);
            var u = sm.Usage ?? gm?.Usage;
            if (u is null) continue;
            var rawEnum = u.Value.ModelEnum?.ToString(CultureInfo.InvariantCulture) ?? gm?.ModelEnumPlaceholder ?? gm?.ModelEnumNumeric?.ToString(CultureInfo.InvariantCulture) ?? sm.FallbackModelEnum?.ToString(CultureInfo.InvariantCulture);
            var mid = ResolveAntigravityModelId(rawEnum, gm?.ResponseModel);
            var ts = sm.TimestampMs ?? fbTs;
            if (ts <= 0) continue;
            AddGroup(grouped, ts, mid, u.Value.InputTokens, u.Value.OutputTokens, u.Value.ThinkingTokens, u.Value.CacheReadTokens, u.Value.CacheWriteTokens);
        }
        entry.Groups = grouped.Values.OrderBy(g => g.TimestampMs).ToList();
        return entry;
    }

    internal static ProtoUsageParsed? TryParseUsageProto(ReadOnlySpan<byte> buf)
    {
        if (buf.IsEmpty) return null;
        ulong? modelEnum = null, rawOut = null, respOut = null; ulong inp = 0, cw = 0, cr = 0, thk = 0; bool seen = false;
        for (var off = 0; off < buf.Length;)
        {
            if (!TryVarint(buf, ref off, out var tag)) break;
            uint fn = (uint)(tag >> 3); int wt = (int)(tag & 7); if (fn == 0) break;
            if (wt == 0)
            {
                if (!TryVarint(buf, ref off, out var v)) break;
                switch (fn)
                {
                    case 1: seen = true; if (v is > 0 and <= MaxPosI64) modelEnum = v; break;
                    case 2: seen = true; inp = v > MaxPosI64 ? 0 : v; break;
                    case 3: seen = true; rawOut = v > MaxPosI64 ? 0 : v; break;
                    case 4: seen = true; cw = v > MaxPosI64 ? 0 : v; break;
                    case 5: seen = true; cr = v > MaxPosI64 ? 0 : v; break;
                    case 6: seen = true; break;
                    case 9: seen = true; thk = v > MaxPosI64 ? 0 : v; break;
                    case 10: seen = true; respOut = v > MaxPosI64 ? 0 : v; break;
                }
            }
            else if (wt == 2) { if (!TryLen(buf, ref off, out _)) break; if (fn == 7) seen = true; }
            else if (!SkipFixed(wt, ref off)) break;
        }
        if (!seen) return null;
        return new(modelEnum, inp, respOut ?? (rawOut >= thk ? rawOut.Value - thk : 0UL), thk, cr, cw);
    }

    internal static StepMetaParsed ParseStepMetadataProto(ReadOnlySpan<byte> buf)
    {
        long? ts = null; ProtoUsageParsed? usage = null; ulong? fbModel = null;
        for (var off = 0; off < buf.Length;)
        {
            if (!TryVarint(buf, ref off, out var tag)) break;
            uint fn = (uint)(tag >> 3); int wt = (int)(tag & 7); if (fn == 0) break;
            if (wt == 0) { if (!TryVarint(buf, ref off, out var v)) break; if (fn == 11 && v is > 0 and <= MaxPosI64) fbModel = v; }
            else if (wt == 2) { if (!TryLen(buf, ref off, out var sl)) break; if (fn == 1 && TryTsMs(sl) is { } t) ts = t; else if (fn == 9 && TryParseUsageProto(sl) is { } u) usage = u; }
            else if (!SkipFixed(wt, ref off)) break;
        }
        return new(ts, usage, fbModel);
    }

    internal static GenMetaParsed ParseGenMetadataProto(ReadOnlySpan<byte> buf)
    {
        var r = new GenMetaParsed();
        for (var off = 0; off < buf.Length;)
        {
            if (!TryVarint(buf, ref off, out var tag)) break;
            uint fn = (uint)(tag >> 3); int wt = (int)(tag & 7); if (fn == 0) break;
            if (wt == 0) { if (!TryVarint(buf, ref off, out var v)) break; if (fn == 2 && v <= int.MaxValue) r.StepIndices.Add((int)v); }
            else if (wt == 2)
            {
                if (!TryLen(buf, ref off, out var sl)) break;
                if (fn == 2) { for (var po = 0; po < sl.Length && TryVarint(sl, ref po, out var idx);) if (idx <= int.MaxValue) r.StepIndices.Add((int)idx); }
                else if (fn == 1) ParseGenInner(sl, r);
            }
            else if (!SkipFixed(wt, ref off)) break;
        }
        return r;
    }

    private static void ParseGenInner(ReadOnlySpan<byte> inner, GenMetaParsed r)
    {
        for (var off = 0; off < inner.Length;)
        {
            if (!TryVarint(inner, ref off, out var tag)) break;
            uint fn = (uint)(tag >> 3); int wt = (int)(tag & 7); if (fn == 0) break;
            if (wt == 0) { if (!TryVarint(inner, ref off, out var v)) break; if (fn == 3 && v is > 0 and <= MaxPosI64) r.ModelEnumNumeric = v; }
            else if (wt == 2)
            {
                if (!TryLen(inner, ref off, out var sl)) break;
                if (fn == 4 && !sl.IsEmpty) r.Usage = TryParseUsageProto(sl);
                else if (fn == 19 && !sl.IsEmpty) { var rm = Encoding.UTF8.GetString(sl).Trim(); if (rm.Length > 0) r.ResponseModel = rm; }
                else if (fn == 20 && !sl.IsEmpty)
                {
                    string? k = null, val = null;
                    for (var ko = 0; ko < sl.Length && TryVarint(sl, ref ko, out var kt);)
                    {
                        uint kf = (uint)(kt >> 3); int kw = (int)(kt & 7);
                        if (kw == 2 && TryLen(sl, ref ko, out var kb)) { if (kf == 1) k = Encoding.UTF8.GetString(kb); else if (kf == 2) val = Encoding.UTF8.GetString(kb).Trim(); }
                        else if (kw == 0) TryVarint(sl, ref ko, out _);
                        else if (!SkipFixed(kw, ref ko)) break;
                    }
                    if (k == "model_enum" && !string.IsNullOrEmpty(val)) r.ModelEnumPlaceholder = val;
                }
            }
            else if (!SkipFixed(wt, ref off)) break;
        }
    }

    private static long? TryTsMs(ReadOnlySpan<byte> buf)
    {
        ulong? secs = null; ulong nanos = 0;
        for (var off = 0; off < buf.Length && TryVarint(buf, ref off, out var tag);)
        {
            uint fn = (uint)(tag >> 3); int wt = (int)(tag & 7);
            if (wt == 0 && TryVarint(buf, ref off, out var v)) { if (fn == 1 && v is > 0 and <= MaxPosI64) secs = v; else if (fn == 2 && v <= MaxPosI64) nanos = v; }
            else if (wt == 2 && !TryLen(buf, ref off, out _)) break;
            else if (wt is not (0 or 2) && !SkipFixed(wt, ref off)) break;
        }
        try { return secs is > 0 ? checked((long)secs.Value * 1000L + (long)(nanos / 1_000_000UL)) : null; } catch { return null; }
    }

    private static bool SkipFixed(int wt, ref int off) { if (wt == 1) { off += 8; return true; } if (wt == 5) { off += 4; return true; } return false; }

    private static bool TryVarint(ReadOnlySpan<byte> b, ref int off, out ulong v)
    {
        v = 0;
        for (var i = 0; i < 10 && off < b.Length; i++)
        {
            var x = b[off++];
            if (i == 9) { if (x > 1) return false; v |= (ulong)x << 63; return true; }
            v |= (ulong)(x & 0x7F) << (i * 7);
            if ((x & 0x80) == 0) return true;
        }
        return false;
    }

    private static bool TryLen(ReadOnlySpan<byte> b, ref int off, out ReadOnlySpan<byte> s)
    {
        s = default;
        if (!TryVarint(b, ref off, out var len) || len > (ulong)(b.Length - off)) return false;
        s = b.Slice(off, (int)len); off += (int)len; return true;
    }

    private static void EnumerateCodexJsonlLines(FileStream fs, Action<byte[], int, int> onLine)
    {
        const int MaxLineBytes = 512 * 1024;
        var readBuf = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        var lineBuf = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        int lineLen = 0;
        bool skippingLongLine = false;
        try
        {
            int n;
            while ((n = fs.Read(readBuf, 0, readBuf.Length)) > 0)
            {
                int pos = 0;
                while (pos < n)
                {
                    int nl = Array.IndexOf(readBuf, (byte)'\n', pos, n - pos);
                    int segEnd = nl >= 0 ? nl : n;
                    int segLen = segEnd - pos;

                    if (!skippingLongLine && segLen > 0)
                    {
                        if (lineLen + segLen > MaxLineBytes)
                        {
                            skippingLongLine = true;
                            lineLen = 0;
                        }
                        else
                        {
                            if (lineLen + segLen > lineBuf.Length)
                            {
                                var bigger = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Min(MaxLineBytes, Math.Max(lineBuf.Length * 2, lineLen + segLen)));
                                Buffer.BlockCopy(lineBuf, 0, bigger, 0, lineLen);
                                System.Buffers.ArrayPool<byte>.Shared.Return(lineBuf);
                                lineBuf = bigger;
                            }
                            Buffer.BlockCopy(readBuf, pos, lineBuf, lineLen, segLen);
                            lineLen += segLen;
                        }
                    }

                    if (nl >= 0)
                    {
                        if (!skippingLongLine && lineLen >= 20)
                        {
                            int trimLen = lineLen;
                            if (trimLen > 0 && lineBuf[trimLen - 1] == (byte)'\r') trimLen--;
                            if (trimLen >= 20) onLine(lineBuf, 0, trimLen);
                        }
                        lineLen = 0;
                        skippingLongLine = false;
                        pos = nl + 1;
                    }
                    else
                    {
                        pos = n;
                    }
                }
            }
            if (!skippingLongLine && lineLen >= 20)
            {
                int trimLen = lineLen;
                if (trimLen > 0 && lineBuf[trimLen - 1] == (byte)'\r') trimLen--;
                if (trimLen >= 20) onLine(lineBuf, 0, trimLen);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(readBuf);
            System.Buffers.ArrayPool<byte>.Shared.Return(lineBuf);
        }
    }

    internal static CachedUsageEntry ParseCodexRolloutFile(string path, FileFingerprint fp)
    {
        var entry = new CachedUsageEntry { Size = fp.Size, MtimeMs = fp.MtimeMs };
        var grouped = new Dictionary<(long, string), CachedUsageGroup>();
        string model = "codex-unknown"; string? prevSig = null;
        ulong hwIn = 0, hwCr = 0, hwCw = 0, hwOut = 0, hwRsn = 0; bool hasHw = false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            EnumerateCodexJsonlLines(fs, (buf, off, len) =>
            {
                ReadOnlySpan<byte> span = buf.AsSpan(off, len);
                var isTok = span.IndexOf("\"token_count\""u8) >= 0;
                var isMod = !isTok && (span.IndexOf("\"turn_context\""u8) >= 0 || span.IndexOf("\"session_meta\""u8) >= 0);
                if (!isTok && !isMod) return;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(buf, off, len)); } catch { return; }
                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return;
                    if (isMod && root.TryGetProperty("payload", out var mp) && mp.ValueKind == JsonValueKind.Object)
                    {
                        if (JsonRead.Str(mp, "model", "model_name") is { } ms) model = NormalizeCodexModel(ms);
                        return;
                    }
                    if (JsonRead.Str(root, "type") != "event_msg" || !root.TryGetProperty("payload", out var pay) || pay.ValueKind != JsonValueKind.Object || JsonRead.Str(pay, "type") != "token_count" || !pay.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) return;
                    if ((JsonRead.Str(info, "model", "model_name") ?? JsonRead.Str(pay, "model")) is { } im) model = NormalizeCodexModel(im);

                    var hasTot = ReadCodexCounters(info, "total_token_usage", out var tIn, out var tCr, out var tCw, out var tOut, out var tRsn);
                    var hasLast = ReadCodexCounters(info, "last_token_usage", out var lIn, out var lCr, out var lCw, out var lOut, out var lRsn);
                    if (!hasTot && !hasLast) return;

                    var sig = $"{(hasTot ? $"{tIn}:{tCr}:{tCw}:{tOut}:{tRsn}" : "-")}|{(hasLast ? $"{lIn}:{lCr}:{lCw}:{lOut}:{lRsn}" : "-")}";
                    var dup = hasTot && sig == prevSig; prevSig = sig;
                    ulong dIn = 0, dCr = 0, dCw = 0, dOut = 0, dRsn = 0;
                    if (!dup)
                    {
                        if (hasLast) (dIn, dCr, dCw, dOut, dRsn) = (lIn, lCr, lCw, lOut, lRsn);
                        else if (hasTot) (dIn, dCr, dCw, dOut, dRsn) = hasHw ? (tIn > hwIn ? tIn - hwIn : 0, tCr > hwCr ? tCr - hwCr : 0, tCw > hwCw ? tCw - hwCw : 0, tOut > hwOut ? tOut - hwOut : 0, tRsn > hwRsn ? tRsn - hwRsn : 0) : (tIn, tCr, tCw, tOut, tRsn);
                    }
                    if (hasTot) { if (!hasHw) { (hwIn, hwCr, hwCw, hwOut, hwRsn, hasHw) = (tIn, tCr, tCw, tOut, tRsn, true); } else { hwIn = Math.Max(hwIn, tIn); hwCr = Math.Max(hwCr, tCr); hwCw = Math.Max(hwCw, tCw); hwOut = Math.Max(hwOut, tOut); hwRsn = Math.Max(hwRsn, tRsn); } }
                    if ((dIn | dCr | dCw | dOut | dRsn) == 0) return;

                    var cr = Math.Min(dCr, dIn); var thk = Math.Min(dRsn, dOut);
                    var ts = TryJsonTsMs(root, "timestamp") ?? (long)fp.MtimeMs;
                    if (ts > 0) AddGroup(grouped, ts, model, dIn - cr, dOut - thk, thk, cr, dCw);
                }
            });
        }
        catch { }
        entry.Groups = grouped.Values.OrderBy(g => g.TimestampMs).ToList();
        return entry;
    }

    private static void AddGroup(Dictionary<(long, string), CachedUsageGroup> map, long ts, string mid, ulong inp, ulong outp, ulong thk, ulong cr, ulong cw)
    {
        var k = (ts / 3_600_000L, mid);
        if (!map.TryGetValue(k, out var acc)) map[k] = acc = new() { TimestampMs = ts, ModelId = mid };
        else if (ts > acc.TimestampMs) acc.TimestampMs = ts;
        acc.Turns++; acc.Input = TokenBreakdown.SatAdd(acc.Input, inp); acc.Output = TokenBreakdown.SatAdd(acc.Output, outp);
        acc.Thinking = TokenBreakdown.SatAdd(acc.Thinking, thk); acc.CacheRead = TokenBreakdown.SatAdd(acc.CacheRead, cr); acc.CacheWrite = TokenBreakdown.SatAdd(acc.CacheWrite, cw);
    }

    private static bool ReadCodexCounters(JsonElement info, string prop, out ulong inp, out ulong cr, out ulong cw, out ulong outp, out ulong rsn)
    {
        inp = cr = cw = outp = rsn = 0;
        if (!info.TryGetProperty(prop, out var o) || o.ValueKind != JsonValueKind.Object) return false;
        bool U(string n, out ulong v) { v = 0; return o.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetUInt64(out v); }
        return U("input_tokens", out inp) | U("cached_input_tokens", out cr) | U("cache_write_input_tokens", out cw) | U("output_tokens", out outp) | U("reasoning_output_tokens", out rsn);
    }

    internal static string ResolveAntigravityModelId(string? rawEnum, string? respModel)
    {
        if (!string.IsNullOrWhiteSpace(rawEnum) && BuiltInEnumModels.TryGetValue(rawEnum.Trim(), out var mapped)) return mapped;
        if (!string.IsNullOrWhiteSpace(respModel))
        {
            var r = respModel.Trim().ToLowerInvariant();
            if (r is "gemini-3.8-flash" or "gemini-3.8-flash-n" or "gemini-3.8-flash-control") return "gemini-3.8-flash-high";
            if (r is "gemini-4-argon" or "gemini-4-carbon" or "gemini-4-neon") return r + "-high";
            if (r is "gemini-4-hydrogen-extra-high" or "gemini-4-hydrogen-tiered-xhigh") return "gemini-4-hydrogen-xhigh";
            if (r == "gemini-4-hydrogen-tiered-high") return "gemini-4-hydrogen-high";
            if (!string.IsNullOrWhiteSpace(r) && r != "unknown" && !r.StartsWith("model_placeholder_") && !r.All(char.IsAsciiDigit)) return r;
        }
        if (!string.IsNullOrWhiteSpace(rawEnum))
        {
            var raw = rawEnum.Trim();
            if (ulong.TryParse(raw, out var n)) return n >= 1000 ? $"model-m{n - 1000}" : $"model-{n}";
            return raw.StartsWith("MODEL_PLACEHOLDER_", StringComparison.OrdinalIgnoreCase) ? "model-" + raw[18..].ToLowerInvariant() : raw.ToLowerInvariant();
        }
        return "unknown";
    }

    private static string NormalizeCodexModel(string raw) { var t = raw.Trim(); var i = t.LastIndexOf('/'); return (i >= 0 && i + 1 < t.Length ? t[(i + 1)..] : t).ToLowerInvariant(); }

    internal static string FormatModelDisplayName(string id)
    {
        var t = (id ?? "").Trim();
        if (t.Length == 0 || t.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return "Unknown";
        return t.ToLowerInvariant() switch
        {
            "gemini-3.8-flash-high" => "Gemini 3.8 Flash (High)", "gemini-3.8-flash-tiered" => "Gemini 3.8 Flash (Tiered)",
            "gemini-4-argon-high" => "Gemini 4 Argon (High)", "gemini-4-carbon-high" => "Gemini 4 Carbon (High)",
            "gemini-4-neon-high" => "Gemini 4 Neon (High)", "gemini-4-neon-medium" => "Gemini 4 Neon (Medium)", "gemini-4-neon-xhigh" => "Gemini 4 Neon (XHigh)",
            "claude-opus-5-5-high" => "Claude Opus 5.5 (High)", "claude-opus-5-5-medium" => "Claude Opus 5.5 (Medium)", "gpt-oss-120b-medium" => "GPT-OSS 120B (Medium)",
            _ => FormatGenericModel(t)
        };
    }

    private static string FormatGenericModel(string t)
    {
        var parts = t.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "Unknown";
        int cnt = parts.Length;
        string? suf = cnt >= 2 ? parts[^1].ToLowerInvariant() switch { "high" => "(High)", "medium" => "(Medium)", "low" => "(Low)", "xhigh" => "(XHigh)", "tiered" => "(Tiered)", "minimal" => "(Minimal)", _ => null } : null;
        if (suf is not null) cnt--;
        var toks = new List<string>(cnt);
        for (var i = 0; i < cnt; i++)
        {
            if (parts[i].All(char.IsAsciiDigit) && i + 1 < cnt && parts[i + 1].All(char.IsAsciiDigit)) { toks.Add($"{parts[i]}.{parts[++i]}"); continue; }
            toks.Add(parts[i].ToLowerInvariant() switch { "gpt" => "GPT", "oss" => "OSS", "ai" => "AI", "llm" => "LLM", "codex" => "Codex", _ => char.ToUpperInvariant(parts[i][0]) + parts[i][1..] });
        }
        return suf is null ? string.Join(' ', toks) : $"{string.Join(' ', toks)} {suf}";
    }

    internal static (double CostUsd, double SavingsUsd) EstimateCostUsd(string modelId, TokenBreakdown t, long? tsMs = null)
    {
        var (iR, oR, crR, cwR) = ResolvePricing(modelId, tsMs);
        var cost = (t.InputTokens * iR + TokenBreakdown.SatAdd(t.OutputTokens, t.ThinkingTokens) * oR + t.CacheReadTokens * crR + t.CacheWriteTokens * cwR) / 1_000_000.0;
        return (RoundUsd(cost), RoundUsd(t.CacheReadTokens * Math.Max(0, iR - crR) / 1_000_000.0));
    }

    private static (double I, double O, double CR, double CW) ResolvePricing(string modelId, long? tsMs)
    {
        var l = (modelId ?? "").Trim().ToLowerInvariant();
        if (l.StartsWith("claude-opus-5-5")) return (4, 20, 0.2, 5);
        if (l.StartsWith("claude-opus-4-5") || l.StartsWith("claude-opus-4-6")) return (5, 25, 0.5, 6.25);
        if (l.StartsWith("claude-opus-4")) return (15, 75, 1.5, 18.75);
        if (l.StartsWith("claude-opus-")) return (4, 20, 0.2, 5);
        if (l.StartsWith("claude-sonnet-5-5")) return (2, 10, 0.1, 2.5);
        if (l.StartsWith("claude-sonnet-")) return (3, 15, 0.3, 3.75);
        if (l.StartsWith("claude-haiku-")) return (1, 5, 0.1, 1.25);
        if (l.Contains("argon") || l.Contains("carbon") || l.Contains("pro-orchestrator")) return tsMs < TsDec1_2026Ms ? (2, 10, 0.1, 0) : (4, 20, 0.2, 0);
        if (l.Contains("neon")) return (3, 15, 0.15, tsMs >= TsJan12_2027Ms ? 3.75 : 0);
        if (l.Contains("hydrogen") || l.Contains("flash-worker")) return (1.5, 7.5, 0.075, tsMs >= TsJan12_2027Ms ? 1.875 : 0);
        if (l.Contains("3.1-pro") || l.Contains("3-pro")) return (2, 12, 0.2, 2);
        if (l.Contains("2.5-pro")) return (1.25, 10, 0.125, 1.25);
        if (l.Contains("2.5-flash-lite")) return (0.1, 0.4, 0.01, 0.1);
        if (l.Contains("3.8-flash")) return tsMs >= TsJan1_2027Ms ? (1.5, 7.5, 0.15, 0) : (0.75, 3.75, 0.075, 0);
        if (l.Contains("3.1-flash") || l.Contains("3-flash")) return (0.5, 3, 0.05, 0.5);
        if (l.StartsWith("gpt-5") || l.StartsWith("gpt-6") || l.Contains("codex")) return (1.25, 10, 0.125, 0);
        if (l.StartsWith("o3") || l.StartsWith("o4")) return (2, 8, 0.5, 0);
        if (l.StartsWith("gpt-oss-120b")) return (0.15, 0.6, 0.075, 0.15);
        return l.StartsWith("gpt-") ? (2.5, 10, 1.25, 0) : (0.3, 2.5, 0.03, 0.3);
    }

    private static string ResolveAntigravityDataDir(string? ov) =>
        !string.IsNullOrWhiteSpace(ov) ? Path.GetFullPath(ov)
        : Environment.GetEnvironmentVariable("ANTIGRAVITY_DATA_DIR") is { Length: > 0 } e && !string.IsNullOrWhiteSpace(e) ? Path.GetFullPath(e.Trim())
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity");

    private static List<string> DiscoverCodexRollouts(string codexHome)
    {
        var files = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sub, opt) in new[] { ("sessions", SearchOption.AllDirectories), ("archived_sessions", SearchOption.TopDirectoryOnly) })
            if (Path.Combine(codexHome, sub) is var d && Directory.Exists(d))
                foreach (var f in EnumerateSafe(d, "*.jsonl", opt)) if (seen.Add(Path.GetFileName(f))) files.Add(f);
        return files;
    }

    private static IEnumerable<string> EnumerateSafe(string dir, string pat, SearchOption opt) { try { return Directory.EnumerateFiles(dir, pat, opt).ToList(); } catch { return []; } }

    internal readonly record struct FileFingerprint(ulong Size, ulong MtimeMs, ulong WalSize, ulong WalMtimeMs);
    internal static FileFingerprint BuildFingerprint(string path, bool includeWal)
    {
        var (s, m) = Stat(path); var (ws, wm) = includeWal ? Stat(path + "-wal") : (0UL, 0UL);
        return new(s, m, ws, wm);
    }

    private static (ulong, ulong) Stat(string path)
    {
        try { var fi = new FileInfo(path); if (!fi.Exists) return (0, 0); var ms = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds(); return ((ulong)Math.Max(0, fi.Length), ms > 0 ? (ulong)ms : 0UL); }
        catch { return (0, 0); }
    }

    public static void ReleaseMemoryCache()
    {
        lock (CacheGate)
        {
            _memoryCache = null;
            _memoryCachePath = null;
        }
    }

    private static PersistedUsageCache LoadOrInitCache(string path, bool force)
    {
        lock (CacheGate)
        {
            if (force) return (_memoryCache = new() { SchemaVersion = CacheSchemaVersion }, _memoryCachePath = path).Item1;
            if (_memoryCache is not null && string.Equals(_memoryCachePath, path, StringComparison.OrdinalIgnoreCase)) return _memoryCache;
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<PersistedUsageCache>(AtomicIo.ReadTextShared(path), CacheJsonOptions) is { SchemaVersion: CacheSchemaVersion } l)
                { l.Entries ??= new(StringComparer.OrdinalIgnoreCase); _memoryCache = l; _memoryCachePath = path; return l; }
            }
            catch { }
            _memoryCache = new() { SchemaVersion = CacheSchemaVersion }; _memoryCachePath = path;
            return _memoryCache;
        }
    }

    private static void SaveCacheSafe(string path, PersistedUsageCache cache) { lock (CacheGate) { try { AtomicIo.WriteText(path, JsonSerializer.Serialize(cache, CacheJsonOptions)); } catch { } } }

    private static long? TryJsonTsMs(JsonElement o, string prop)
    {
        if (!o.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(el.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) return dto.ToUnixTimeMilliseconds();
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n) && n > 0 ? (n > 10_000_000_000L ? n : n * 1000L) : null;
    }

    private static double RoundUsd(double v) => !double.IsFinite(v) || v <= 0 ? 0 : Math.Round(v, 4, MidpointRounding.AwayFromZero);

    private sealed class Accum(string a, string b, string c)
    {
        public string A { get; } = a; public string B { get; } = b; public string C { get; } = c;
        public TokenBreakdown Tokens; public int Turns; public double Cost, Sav; public HashSet<string> Sessions { get; } = new(StringComparer.Ordinal);
        public void Add(TokenBreakdown t, int turns, string sKey, double cost, double sav) { Tokens = Tokens.Add(t); Turns += turns; Sessions.Add(sKey); Cost += cost; Sav += sav; }
    }

    internal sealed class PersistedUsageCache { public int SchemaVersion { get; set; } = CacheSchemaVersion; public Dictionary<string, CachedUsageEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase); }
    internal sealed class CachedUsageEntry { public ulong Size { get; set; } public ulong MtimeMs { get; set; } public ulong WalSize { get; set; } public ulong WalMtimeMs { get; set; } public List<CachedUsageGroup> Groups { get; set; } = []; public bool FingerprintEquals(FileFingerprint fp) => Size == fp.Size && MtimeMs == fp.MtimeMs && WalSize == fp.WalSize && WalMtimeMs == fp.WalMtimeMs; }
    internal sealed class CachedUsageGroup { public long TimestampMs { get; set; } public string ModelId { get; set; } = "unknown"; public int Turns { get; set; } public ulong Input { get; set; } public ulong Output { get; set; } public ulong Thinking { get; set; } public ulong CacheRead { get; set; } public ulong CacheWrite { get; set; } }
}
