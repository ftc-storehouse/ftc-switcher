using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace FtcSwitcher;

internal enum QuotaGuardBlockReason
{
    Allowed = 0,
    ManualOnlyMode,
    PassiveOnlyMode,
    ClientNotRunning,
    HardLocked,
    RateLimitBackoff,
    WaitingForQuotaReset,
    IntervalNotElapsed,
    PerAccountCooldown,
    ManualDebounce,
    FailoverCooldown
}

internal sealed record QuotaGuardDecision(
    bool Allowed,
    QuotaGuardBlockReason Reason,
    TimeSpan? RetryAfter = null,
    DateTime? NextAllowedUtc = null,
    string? UserMessage = null);

internal sealed record QuotaGuardAccountSnapshot(
    bool IsHardLocked,
    string? HardLockReason,
    DateTime? HardLockedAtUtc,
    DateTime? BackoffUntilUtc,
    string? BackoffReason,
    int ConsecutiveTransientFailures,
    DateTime? LastOnlineProbeUtc,
    DateTime? NextScheduledAutoPollUtc)
{
    public bool IsInBackoff(DateTime utcNow) => BackoffUntilUtc.HasValue && BackoffUntilUtc.Value > utcNow;
}

/// <summary>
/// Centralized compliance rate-limiter, per-account cooldown tracker, 429/5xx exponential backoff,
/// 403/invalid_grant circuit breaker, and global serial execution lock for Antigravity and Codex quota probes.
/// </summary>
internal static class QuotaRequestGuard
{
    public const int MinAutoPollIntervalMinutes = 15;
    public const int DefaultAutoPollIntervalMinutes = 30;
    public const int MaxAutoPollIntervalMinutes = 240;
    public const int MinFailoverCooldownMinutes = 10;
    public const int DefaultFailoverCooldownMinutes = 15;
    public static readonly TimeSpan MinAutoAccountCooldown = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ManualAccountDebounce = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MetadataCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(60)
    ];

    private sealed class AccountState
    {
        public DateTime? LastOnlineProbeUtc;
        public DateTime? NextScheduledAutoPollUtc;
        public DateTime? BackoffUntilUtc;
        public string? BackoffReason;
        public int ConsecutiveTransientFailures;
        public bool IsHardLocked;
        public string? HardLockReason;
        public DateTime? HardLockedAtUtc;
    }

    private sealed class GateLease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }

    private static readonly SemaphoreSlim GlobalSerialGate = new(1, 1);
    private static readonly ConcurrentDictionary<string, AccountState> States = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTime> LastFailoverByPlatform = new(StringComparer.OrdinalIgnoreCase);

    internal static Func<DateTime> UtcNowProvider { get; set; } = static () => DateTime.UtcNow;
    internal static Func<double>? JitterUnitProvider { get; set; }

    public static DateTime UtcNow => UtcNowProvider();

    public static string MakeKey(string platform, string accountKey) =>
        $"{(platform ?? "default").Trim().ToLowerInvariant()}:{(accountKey ?? "active").Trim().ToLowerInvariant()}";

    public static int ClampAutoPollMinutes(int minutes) =>
        Math.Clamp(minutes <= 0 ? DefaultAutoPollIntervalMinutes : minutes, MinAutoPollIntervalMinutes, MaxAutoPollIntervalMinutes);

    public static int ClampFailoverCooldownMinutes(int minutes) =>
        Math.Clamp(minutes <= 0 ? DefaultFailoverCooldownMinutes : minutes, MinFailoverCooldownMinutes, 120);

    public static async Task<IDisposable> AcquireSerialSlotAsync(CancellationToken ct = default)
    {
        await GlobalSerialGate.WaitAsync(ct).ConfigureAwait(false);
        return new GateLease(GlobalSerialGate);
    }

    public static QuotaGuardDecision EvaluateAutoPoll(
        string platform,
        string accountKey,
        SwitcherSettings settings,
        bool isClientRunning,
        DateTime? lastSampledUtc,
        bool isExhausted,
        long? nextResetUnix,
        bool isAccountLocked,
        string? lockReason)
    {
        if (settings.QuotaPollMode == QuotaPollMode.ManualOnly)
            return new(false, QuotaGuardBlockReason.ManualOnlyMode, UserMessage: "当前为仅手动刷新模式");
        if (settings.QuotaPollMode == QuotaPollMode.PassiveOnly)
            return new(false, QuotaGuardBlockReason.PassiveOnlyMode, UserMessage: "当前为仅被动读缓存/日志模式");
        if (settings.PollOnlyWhenClientRunning && !isClientRunning)
            return new(false, QuotaGuardBlockReason.ClientNotRunning, UserMessage: "客户端未运行，跳过自动轮询");

        var now = UtcNow;
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            if (isAccountLocked || st.IsHardLocked)
            {
                var r = !string.IsNullOrWhiteSpace(lockReason) ? lockReason : st.HardLockReason ?? "账号已熔断锁定";
                return new(false, QuotaGuardBlockReason.HardLocked, UserMessage: $"已熔断跳过（{r}）");
            }

            if (st.BackoffUntilUtc is { } bo && bo > now)
            {
                var rem = bo - now;
                return new(false, QuotaGuardBlockReason.RateLimitBackoff, rem, bo,
                    $"限流退避中，将于 {bo.ToLocalTime():HH:mm:ss} 后恢复（{st.BackoffReason ?? "429/5xx"}）");
            }

            if (isExhausted && nextResetUnix is { } rst && rst > 0)
            {
                var resetUtc = DateTimeOffset.FromUnixTimeSeconds(rst).UtcDateTime;
                var targetUtc = resetUtc + TimeSpan.FromSeconds(120 + (int)Math.Round(NextJitterUnit() * 60.0));
                if (targetUtc > now)
                {
                    var rem = targetUtc - now;
                    return new(false, QuotaGuardBlockReason.WaitingForQuotaReset, rem, targetUtc,
                        $"额度已耗尽，等待重置窗口（{resetUtc.ToLocalTime():HH:mm}）后再刷新");
                }
            }

            var intervalMin = ClampAutoPollMinutes(settings.QuotaAutoPollIntervalMinutes);
            var baseInterval = TimeSpan.FromMinutes(intervalMin);

            if (st.NextScheduledAutoPollUtc is { } scheduled && scheduled > now)
            {
                var rem = scheduled - now;
                return new(false, QuotaGuardBlockReason.IntervalNotElapsed, rem, scheduled,
                    $"距离下次自动刷新还有 {FormatDuration(rem)}");
            }

            var latestActivity = MaxUtc(lastSampledUtc, st.LastOnlineProbeUtc);
            if (latestActivity is { } last)
            {
                var minCooling = baseInterval > MinAutoAccountCooldown ? baseInterval : MinAutoAccountCooldown;
                var jittered = ApplyJitter(minCooling, 0.15);
                var dueAt = last + jittered;
                if (dueAt > now)
                {
                    st.NextScheduledAutoPollUtc = dueAt;
                    var rem = dueAt - now;
                    return new(false, QuotaGuardBlockReason.IntervalNotElapsed, rem, dueAt,
                        $"缓存仍新鲜，将于 {dueAt.ToLocalTime():HH:mm:ss} 后自动刷新");
                }
            }

            return new(true, QuotaGuardBlockReason.Allowed);
        }
    }

    public static QuotaGuardDecision EvaluateAccountProbe(
        string platform,
        string accountKey,
        bool isManual,
        DateTime? lastSampledUtc,
        bool isAccountLocked,
        string? lockReason,
        bool bypassManualDebounce = false)
    {
        var now = UtcNow;
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            if (isAccountLocked || st.IsHardLocked)
            {
                var r = !string.IsNullOrWhiteSpace(lockReason) ? lockReason : st.HardLockReason ?? "账号已熔断锁定";
                return new(false, QuotaGuardBlockReason.HardLocked,
                    UserMessage: $"账号已熔断锁定（{r}），请人工处理后右键选择「解除锁定并重试」");
            }

            if (st.BackoffUntilUtc is { } bo && bo > now)
            {
                var rem = bo - now;
                return new(false, QuotaGuardBlockReason.RateLimitBackoff, rem, bo,
                    $"限流退避中，请于 {bo.ToLocalTime():HH:mm:ss} 后再试（剩余 {FormatDuration(rem)}）");
            }

            var latestActivity = MaxUtc(lastSampledUtc, st.LastOnlineProbeUtc);
            if (latestActivity is { } last)
            {
                if (isManual)
                {
                    if (!bypassManualDebounce)
                    {
                        var due = last + ManualAccountDebounce;
                        if (due > now)
                        {
                            var rem = due - now;
                            return new(false, QuotaGuardBlockReason.ManualDebounce, rem, due,
                                $"刷新冷却中，请 {Math.Max(1, (int)Math.Ceiling(rem.TotalSeconds))} 秒后再试");
                        }
                    }
                }
                else
                {
                    var due = last + MinAutoAccountCooldown;
                    if (due > now)
                    {
                        var rem = due - now;
                        return new(false, QuotaGuardBlockReason.PerAccountCooldown, rem, due,
                            $"单账号冷却中，剩余 {FormatDuration(rem)}");
                    }
                }
            }

            return new(true, QuotaGuardBlockReason.Allowed);
        }
    }

    public static QuotaGuardDecision EvaluateFailoverCooldown(string platform, SwitcherSettings settings)
    {
        var now = UtcNow;
        var key = (platform ?? "default").Trim().ToLowerInvariant();
        if (LastFailoverByPlatform.TryGetValue(key, out var last))
        {
            var cooldown = TimeSpan.FromMinutes(ClampFailoverCooldownMinutes(settings.AutoFailoverCooldownMinutes));
            var due = last + cooldown;
            if (due > now)
            {
                var rem = due - now;
                return new(false, QuotaGuardBlockReason.FailoverCooldown, rem, due,
                    $"切号冷却中，剩余 {FormatDuration(rem)}");
            }
        }
        return new(true, QuotaGuardBlockReason.Allowed);
    }

    public static void RecordFailoverTriggered(string platform)
    {
        var key = (platform ?? "default").Trim().ToLowerInvariant();
        LastFailoverByPlatform[key] = UtcNow;
    }

    public static void RecordProbeAttempt(string platform, string accountKey)
    {
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            st.LastOnlineProbeUtc = UtcNow;
        }
    }

    public static void RecordProbeSuccess(string platform, string accountKey, SwitcherSettings? settings = null)
    {
        var now = UtcNow;
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            st.LastOnlineProbeUtc = now;
            st.ConsecutiveTransientFailures = 0;
            st.BackoffUntilUtc = null;
            st.BackoffReason = null;
            var interval = TimeSpan.FromMinutes(ClampAutoPollMinutes(settings?.QuotaAutoPollIntervalMinutes ?? DefaultAutoPollIntervalMinutes));
            st.NextScheduledAutoPollUtc = now + ApplyJitter(interval, 0.15);
        }
    }

    public static void RecordHardLock(string platform, string accountKey, string reason)
    {
        var now = UtcNow;
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            st.LastOnlineProbeUtc = now;
            st.IsHardLocked = true;
            st.HardLockReason = string.IsNullOrWhiteSpace(reason) ? "账号受限/需重新授权" : reason.Trim();
            st.HardLockedAtUtc = now;
            st.BackoffUntilUtc = null;
            st.BackoffReason = null;
        }
    }

    public static TimeSpan RecordRateLimitOrTransientFailure(
        string platform,
        string accountKey,
        HttpStatusCode? statusCode = null,
        TimeSpan? retryAfter = null,
        string? reason = null)
    {
        var now = UtcNow;
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            st.LastOnlineProbeUtc = now;
            var step = Math.Min(st.ConsecutiveTransientFailures, BackoffSchedule.Length - 1);
            st.ConsecutiveTransientFailures++;

            TimeSpan delay;
            if (retryAfter is { } ra && ra > TimeSpan.Zero)
                delay = ClampBackoffDelay(ra);
            else
                delay = BackoffSchedule[step];

            st.BackoffUntilUtc = now + delay;
            st.NextScheduledAutoPollUtc = st.BackoffUntilUtc;
            st.BackoffReason = !string.IsNullOrWhiteSpace(reason)
                ? reason.Trim()
                : statusCode is { } sc ? $"HTTP {(int)sc}" : "临时网络/限流异常";
            return delay;
        }
    }

    public static TimeSpan? ParseRetryAfter(HttpResponseHeaders? headers, DateTime? utcNowOverride = null)
    {
        var ra = headers?.RetryAfter;
        if (ra is null) return null;
        if (ra.Delta is { } delta && delta > TimeSpan.Zero)
            return ClampBackoffDelay(delta);
        if (ra.Date is { } date)
        {
            var now = utcNowOverride ?? UtcNow;
            var diff = date.UtcDateTime - now;
            if (diff > TimeSpan.Zero)
                return ClampBackoffDelay(diff);
        }
        return null;
    }

    public static void UnlockAccount(string platform, string accountKey)
    {
        var st = GetOrCreateState(platform, accountKey);
        lock (st)
        {
            st.IsHardLocked = false;
            st.HardLockReason = null;
            st.HardLockedAtUtc = null;
            st.BackoffUntilUtc = null;
            st.BackoffReason = null;
            st.ConsecutiveTransientFailures = 0;
            st.NextScheduledAutoPollUtc = null;
        }
    }

    public static void ClearAllBackoffs()
    {
        foreach (var st in States.Values)
        {
            lock (st)
            {
                st.BackoffUntilUtc = null;
                st.BackoffReason = null;
                st.ConsecutiveTransientFailures = 0;
                st.NextScheduledAutoPollUtc = null;
            }
        }
    }

    public static QuotaGuardAccountSnapshot GetAccountStateSnapshot(string platform, string accountKey)
    {
        if (!States.TryGetValue(MakeKey(platform, accountKey), out var st))
            return new(false, null, null, null, null, 0, null, null);
        lock (st)
        {
            return new(
                st.IsHardLocked,
                st.HardLockReason,
                st.HardLockedAtUtc,
                st.BackoffUntilUtc,
                st.BackoffReason,
                st.ConsecutiveTransientFailures,
                st.LastOnlineProbeUtc,
                st.NextScheduledAutoPollUtc);
        }
    }

    public static (int LockedCount, int BackoffCount) GetStatusCounts(string? platform = null)
    {
        var now = UtcNow;
        var prefix = string.IsNullOrWhiteSpace(platform) ? null : platform.Trim().ToLowerInvariant() + ":";
        int locked = 0, backoff = 0;
        foreach (var kv in States)
        {
            if (prefix is not null && !kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            lock (kv.Value)
            {
                if (kv.Value.IsHardLocked) locked++;
                else if (kv.Value.BackoffUntilUtc is { } bo && bo > now) backoff++;
            }
        }
        return (locked, backoff);
    }

    public static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}h {ts.Minutes}m";
        if (ts.TotalMinutes >= 1) return $"{(int)Math.Ceiling(ts.TotalMinutes)} 分钟";
        return $"{Math.Max(1, (int)Math.Ceiling(ts.TotalSeconds))} 秒";
    }

    internal static void ResetForTest()
    {
        States.Clear();
        LastFailoverByPlatform.Clear();
        UtcNowProvider = static () => DateTime.UtcNow;
        JitterUnitProvider = null;
    }

    private static AccountState GetOrCreateState(string platform, string accountKey) =>
        States.GetOrAdd(MakeKey(platform, accountKey), static _ => new AccountState());

    private static DateTime? MaxUtc(DateTime? a, DateTime? b) =>
        a is null ? b : b is null ? a : (a.Value >= b.Value ? a : b);

    private static double NextJitterUnit()
    {
        var val = JitterUnitProvider is not null ? JitterUnitProvider() : (Random.Shared.NextDouble() * 2.0 - 1.0);
        return Math.Clamp(val, -1.0, 1.0);
    }

    private static TimeSpan ApplyJitter(TimeSpan baseSpan, double ratio)
    {
        var factor = 1.0 + NextJitterUnit() * Math.Clamp(ratio, 0.0, 0.5);
        return TimeSpan.FromSeconds(Math.Max(30.0, baseSpan.TotalSeconds * factor));
    }

    private static TimeSpan ClampBackoffDelay(TimeSpan raw)
    {
        var min = TimeSpan.FromSeconds(60);
        var max = TimeSpan.FromHours(6);
        return raw < min ? min : raw > max ? max : raw;
    }
}
