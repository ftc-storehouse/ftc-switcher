using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AccountQuotaSnapshot(double? FiveHourUsedPercent, long? FiveHourResetsAtUnix, double? WeeklyUsedPercent, long? WeeklyResetsAtUnix, bool? OrdinaryUsageAllowed, string? RateLimitReachedType, DateTime SampledAtUtc, bool IsAuthoritativeLive = false)
{
    private static bool HasReset(long? unix) => unix is { } r && r <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public bool IsFiveHourWindowResetNow => HasReset(FiveHourResetsAtUnix);
    public double? EffectiveFiveHourRemainingPercent => FiveHourUsedPercent.HasValue ? (IsFiveHourWindowResetNow ? 100.0 : Math.Clamp(100.0 - FiveHourUsedPercent.Value, 0, 100)) : null;
    public double? EffectiveWeeklyRemainingPercent => WeeklyUsedPercent.HasValue ? (HasReset(WeeklyResetsAtUnix) ? 100.0 : Math.Clamp(100.0 - WeeklyUsedPercent.Value, 0, 100)) : null;

    public bool IsQuotaExhausted
    {
        get
        {
            if (EffectiveFiveHourRemainingPercent <= 0 || EffectiveWeeklyRemainingPercent <= 0) return true;
            if (IsFiveHourWindowResetNow || HasReset(WeeklyResetsAtUnix)) return false;
            if (FiveHourUsedPercent is null && WeeklyUsedPercent is null && FiveHourResetsAtUnix is null && WeeklyResetsAtUnix is null && (DateTime.UtcNow - SampledAtUtc) >= TimeSpan.FromHours(5)) return false;
            return OrdinaryUsageAllowed == false || !string.IsNullOrWhiteSpace(RateLimitReachedType);
        }
    }

    public string FormatCompactBadgeSuffix() => EffectiveFiveHourRemainingPercent is > 0 && EffectiveWeeklyRemainingPercent <= 0 ? $"5h {Fmt(EffectiveFiveHourRemainingPercent)} · 周 0%" : $"5h {Fmt(EffectiveFiveHourRemainingPercent)}";
    public string FormatMenuQuotaSuffix()
    {
        var head = $"5h {Fmt(EffectiveFiveHourRemainingPercent)}";
        return EffectiveWeeklyRemainingPercent is { } wk ? $"{head} · 周 {Fmt(wk)}" : head;
    }
    private static string Fmt(double? p) => p is null ? "未知" : p is > 0 and < 1 ? "<1%" : $"{p:0}%";

    public string FormatDetailedSummary()
    {
        var p0 = (EffectiveFiveHourRemainingPercent is { } rem ? $"5h剩 {Fmt(rem)}" : "5h 未知")
            + (FiveHourResetsAtUnix.HasValue && !IsFiveHourWindowResetNow ? $" ({DateTimeOffset.FromUnixTimeSeconds(FiveHourResetsAtUnix.Value).ToLocalTime():HH:mm}重置)" : "");
        return EffectiveWeeklyRemainingPercent.HasValue ? $"{p0} · 周剩 {Fmt(EffectiveWeeklyRemainingPercent)}" : p0;
    }
}

internal static class CodexQuotaService
{
    private const int TailScanBytes = 256 * 1024, FallbackCount = 24;
    private static readonly ConcurrentDictionary<string, AccountQuotaSnapshot> CachedBySlot = new(StringComparer.OrdinalIgnoreCase);

    public static AccountQuotaSnapshot? GetCachedQuota(string? key) => !string.IsNullOrWhiteSpace(key) && CachedBySlot.TryGetValue(key, out var q) ? q : null;
    public static AccountQuotaSnapshot UpdateCachedQuota(string? key, AccountQuotaSnapshot s) => string.IsNullOrWhiteSpace(key) ? s : CachedBySlot.AddOrUpdate(key, s, (_, c) => Merge(c, s));

    private static AccountQuotaSnapshot Merge(AccountQuotaSnapshot c, AccountQuotaSnapshot inc)
    {
        if (inc.IsAuthoritativeLive) return !c.IsAuthoritativeLive || inc.SampledAtUtc >= c.SampledAtUtc ? inc : c;
        if (inc.SampledAtUtc < c.SampledAtUtc) return c;
        if (c.IsAuthoritativeLive && !c.IsQuotaExhausted && !c.IsFiveHourWindowResetNow && c.FiveHourResetsAtUnix is { } cr && inc.IsQuotaExhausted && (inc.FiveHourResetsAtUnix is not { } ir || Math.Abs(ir - cr) > 120) && (inc.SampledAtUtc - c.SampledAtUtc) < TimeSpan.FromMinutes(3))
            return c;
        return inc;
    }

    public static AccountQuotaSnapshot? TryReadLatestQuotaFromRollouts(string codexHome, DateTime? minUtc = null, IEnumerable<string>? priorityPaths = null)
    {
        var root = Path.Combine(codexHome, "sessions");
        if (!Directory.Exists(root)) return null;
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (priorityPaths is not null) foreach (var p in priorityPaths) if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) files.Add(p);

        var dirs = new[] { DateTime.Now, DateTime.UtcNow, DateTime.Now.AddDays(-1), DateTime.UtcNow.AddDays(-1) }
            .Select(d => Path.Combine(root, d.Year.ToString("0000"), d.Month.ToString("00"), d.Day.ToString("00"))).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        AccountQuotaSnapshot? latest = null;
        try
        {
            if (dirs.Length > 0) foreach (var d in dirs) foreach (var f in Directory.EnumerateFiles(d, "*.jsonl", SearchOption.TopDirectoryOnly)) files.Add(f);
            else foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories).OrderByDescending(SafeRecentTime).Take(FallbackCount)) files.Add(f);
            foreach (var f in files) if (TryParseLatestQuotaFromRolloutFile(f, minUtc) is { } s && (latest is null || s.SampledAtUtc > latest.SampledAtUtc)) latest = s;
        }
        catch { }
        return latest;
    }

    private static DateTime SafeRecentTime(string p) { try { var (w, c) = (File.GetLastWriteTimeUtc(p), File.GetCreationTimeUtc(p)); return w >= c ? w : c; } catch { return DateTime.MinValue; } }

    internal static AccountQuotaSnapshot? TryParseLatestQuotaFromRolloutFile(string path, DateTime? minUtc = null)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length == 0) return null;
            var start = Math.Max(0, fs.Length - TailScanBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[(int)(fs.Length - start)]; int read = 0;
            while (read < buf.Length) { var r = fs.Read(buf, read, buf.Length - read); if (r == 0) break; read += r; }
            var text = Encoding.UTF8.GetString(buf, 0, read);
            if (start > 0 && text.IndexOf('\n') is >= 0 and var nl) text = text[(nl + 1)..];

            var lines = text.Split('\n'); DateTime? errAt = null;
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i].Trim(); if (line.Length == 0) continue;
                if (errAt is null && line.Contains("\"error\"", StringComparison.Ordinal) && TryParseLimitError(line, minUtc, out var et)) errAt = et;
                if (!line.Contains("\"rate_limits\"", StringComparison.Ordinal)) continue;
                if (TryParseRolloutRateLimitsLine(line, minUtc, out var parsed))
                    return errAt is { } e && e >= parsed!.SampledAtUtc ? parsed with { OrdinaryUsageAllowed = false, RateLimitReachedType = "rate_limit_reached", SampledAtUtc = e } : parsed;
            }
            return errAt is { } ea ? new(null, null, null, null, false, "rate_limit_reached", ea) : null;
        }
        catch { return null; }
    }

    internal static bool TryParseRolloutRateLimitsLine(string jsonLine, DateTime? minUtc, out AccountQuotaSnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            return ReadEvent(doc.RootElement, minUtc, out var ts, out var pay) && JsonRead.Str(pay, "type") == "token_count" && pay.TryGetProperty("rate_limits", out var rl) && ParseRateLimits(rl, null, ts, false, out snapshot);
        }
        catch { return false; }
    }

    private static bool TryParseLimitError(string line, DateTime? minUtc, out DateTime ts)
    {
        ts = DateTime.MinValue;
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (!ReadEvent(doc.RootElement, minUtc, out ts, out var pay)) return false;
            var pt = JsonRead.Str(pay, "type");
            if (pt == "error")
            {
                var et = JsonRead.Str(pay, "codex_error_info"); var m = JsonRead.Str(pay, "message");
                return et is "usage_limit_exceeded" or "usageLimitExceeded" || (et is null && (m?.StartsWith("usage_limit_reached", StringComparison.OrdinalIgnoreCase) == true || m?.StartsWith("You've hit your usage limit", StringComparison.OrdinalIgnoreCase) == true || m?.StartsWith("You\u2019ve hit your usage limit", StringComparison.OrdinalIgnoreCase) == true));
            }
            return pt == "task_complete" && pay.TryGetProperty("error", out var te) && JsonRead.Str(te, "codex_error_info") is "usage_limit_exceeded" or "usageLimitExceeded";
        }
        catch { return false; }
    }

    private static bool ReadEvent(JsonElement r, DateTime? minUtc, out DateTime ts, out JsonElement pay)
    {
        ts = default; pay = default;
        if (r.ValueKind != JsonValueKind.Object || JsonRead.Str(r, "type") != "event_msg" || !DateTimeOffset.TryParse(JsonRead.Str(r, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto) || !r.TryGetProperty("payload", out pay) || pay.ValueKind != JsonValueKind.Object) return false;
        ts = dto.UtcDateTime; return !minUtc.HasValue || ts >= minUtc.Value;
    }

    public static async Task<AccountQuotaSnapshot?> ProbeLiveQuotaAsync(string codexHome, CancellationToken ct = default)
    {
        if (!File.Exists(CodexAuthVault.GetAuthJsonPath(codexHome)) || CodexConfigService.FindCodexCliExecutable() is not { } exe) return null;
        var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = AtomicIo.Utf8NoBom, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "cmd.exe"; psi.Arguments = $"/d /s /c \"\"{exe}\" app-server\""; }
        else { psi.FileName = exe; psi.ArgumentList.Add("app-server"); }
        psi.Environment["CODEX_HOME"] = codexHome;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(10));
        Process? proc = null;
        try
        {
            if ((proc = Process.Start(psi)) is null) return null;
            await proc.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"codex-mode-switcher\",\"version\":\"0.2.2\"}}}".AsMemory(), cts.Token).ConfigureAwait(false);
            await proc.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}".AsMemory(), cts.Token).ConfigureAwait(false);
            await proc.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{\"excludeResetCreditDetails\":true}}".AsMemory(), cts.Token).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(cts.Token).ConfigureAwait(false);
            for (var i = 0; i < 80 && !cts.IsCancellationRequested; i++)
            {
                var line = await proc.StandardOutput.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is null) break;
                if ((line.Contains("\"id\":2", StringComparison.Ordinal) || line.Contains("\"id\": 2", StringComparison.Ordinal)) && TryParseAppServerRateLimitsResponse(line, out var s)) return s;
            }
        }
        catch { }
        finally { if (proc is not null) { try { if (!proc.HasExited) proc.Kill(true); } catch { } proc.Dispose(); } }
        return null;
    }

    public static async Task<AccountQuotaSnapshot?> ProbeSavedVaultAccountQuotaAsync(string accountKey, string? appDataOverride = null, CancellationToken ct = default)
    {
        var slot = Path.Combine(CodexAuthVault.GetAccountsDir(appDataOverride), accountKey + ".json");
        if (!File.Exists(slot)) return null;
        var home = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "probe-homes", accountKey);
        try
        {
            Directory.CreateDirectory(home);
            var (pAuth, pCfg) = (Path.Combine(home, "auth.json"), Path.Combine(home, "config.toml"));
            File.Copy(slot, pAuth, true);
            if (!File.Exists(pCfg)) AtomicIo.WriteText(pCfg, "cli_auth_credentials_store = \"file\"\n");
            var before = File.GetLastWriteTimeUtc(pAuth);
            var snap = await ProbeLiveQuotaAsync(home, ct).ConfigureAwait(false);
            if (File.Exists(pAuth) && File.GetLastWriteTimeUtc(pAuth) > before && CodexAuthVault.IsValidChatGptAuthFile(pAuth))
                try { AtomicIo.CopyFile(pAuth, slot); } catch { }
            return snap is not null ? UpdateCachedQuota(accountKey, snap) : null;
        }
        catch { return null; }
    }

    internal static bool TryParseAppServerRateLimitsResponse(string rpcJsonLine, out AccountQuotaSnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            using var doc = JsonDocument.Parse(rpcJsonLine);
            if (!doc.RootElement.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Object) return false;
            var allowed = JsonRead.Bool(res, "ordinaryUsageAllowed");
            var now = DateTime.UtcNow;
            if (res.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object && byId.TryGetProperty("codex", out var cb) && ParseRateLimits(cb, allowed, now, true, out snapshot)) return true;
            return res.TryGetProperty("rateLimits", out var single) && ParseRateLimits(single, allowed, now, true, out snapshot);
        }
        catch { return false; }
    }

    private static bool ParseRateLimits(JsonElement rl, bool? allowed, DateTime sampled, bool live, out AccountQuotaSnapshot? snapshot)
    {
        snapshot = null;
        if (rl.ValueKind != JsonValueKind.Object) return false;
        if (JsonRead.Str(rl, "limitId", "limit_id") is { } lid && !lid.Equals("codex", StringComparison.OrdinalIgnoreCase)) return false;
        var p = ReadWin(rl, "primary"); var s = ReadWin(rl, "secondary");
        var fh = p?.M == 300 ? p : s?.M == 300 ? s : p?.M is null ? p : null;
        var wk = p?.M == 10080 ? p : s?.M == 10080 ? s : s?.M is null ? s : null;
        var rType = JsonRead.Str(rl, "rateLimitReachedType", "rate_limit_reached_type");
        if (fh is null && wk is null && allowed != false && string.IsNullOrWhiteSpace(rType)) return false;
        snapshot = new(fh?.U, fh?.R, wk?.U, wk?.R, allowed, rType, sampled, live);
        return true;
    }

    private static (double U, long? R, long? M)? ReadWin(JsonElement rl, string prop)
    {
        if (!rl.TryGetProperty(prop, out var w) || w.ValueKind != JsonValueKind.Object) return null;
        if (JsonRead.Double(w, "usedPercent", "used_percent") is not { } u || u is < 0 or > 100) return null;
        var rst = JsonRead.Long(w, "resetsAt", "resets_at");
        return (u, rst > 0 && rst <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() ? rst : null, JsonRead.Long(w, "windowDurationMins", "window_minutes"));
    }
}
