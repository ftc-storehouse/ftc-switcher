using System.Net;
using System.Text;

namespace FtcSwitcher;

internal sealed record AntigravityStatusReport(
    AntigravityAccountRecord? ActiveAccount, AntigravityQuotaSnapshot? ActiveQuota, IReadOnlyList<SavedAntigravityAccount> SavedAccounts,
    bool IsDesktopRunning, string ClientLabel, DateTime CheckedAtLocal, bool HasUsableLocalCredential = false)
{
    public bool HasSavedRefreshToken => !string.IsNullOrWhiteSpace(ActiveAccount?.RefreshToken);
    public bool CanSwitchToSavedAccount => !HasUsableLocalCredential && HasSavedRefreshToken && ActiveAccount?.HasUsableAccessTokenNow == true;
    public string SavedCredentialLabel => CanSwitchToSavedAccount ? "已导入" : HasSavedRefreshToken ? "待刷新" : "待授权";
    public bool IsHealthy => ActiveAccount is not null && HasUsableLocalCredential && !ActiveAccount.IsForbidden && ActiveQuota?.IsForbidden != true && ActiveQuota?.IsQuotaExhausted != true && !(ActiveQuota?.EffectivePrimaryRemainingPercent <= 10.0);

    public string BadgeShortText => ActiveAccount is null ? "反重力 · 待导入"
        : !HasUsableLocalCredential ? $"反重力 · {SavedCredentialLabel}"
        : ActiveQuota is not null ? $"反重力 · {ActiveQuota.FormatCompactBadgeSuffix()}"
        : !string.IsNullOrWhiteSpace(ActiveAccount.SubscriptionTier) ? $"反重力 · {ActiveAccount.SubscriptionTier}" : "反重力 · 已登录";

    public string TrayTooltipText
    {
        get
        {
            var d = ActiveAccount is null ? "待导入" : !HasUsableLocalCredential ? SavedCredentialLabel : ActiveQuota is not null ? $"{ActiveAccount.Email} ({ActiveQuota.FormatCompactBadgeSuffix()})" : ActiveAccount.Email;
            var raw = $"反重力：{d}"; return raw.Length <= 63 ? raw : raw[..63];
        }
    }

    public SavedAntigravityAccount? GetBestStandbyAccount() =>
        SavedAccounts.Where(a => !a.IsForbidden && a.CachedQuota?.IsQuotaExhausted != true && !string.Equals(a.AccountKey, ActiveAccount?.AccountKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.CachedQuota?.EffectivePrimaryRemainingPercent ?? 50.0)
            .ThenByDescending(a => a.CachedQuota?.EffectiveNonClaudeWeeklyRemainingPercent ?? 50.0)
            .ThenByDescending(a => TierRank(a.SubscriptionTier)).FirstOrDefault();

    internal static int TierRank(string? tier) => tier?.ToUpperInvariant() switch { "ULTRA" => 4, "PRO" => 3, "PLUS" => 2, "FREE" => 1, _ => 0 };
}

internal sealed record AntigravitySwitchResult(bool Success, string Message, bool HotSwitched, bool DesktopRestarted, AntigravityStatusReport UpdatedStatus);
internal sealed record AntigravityBatchImportResult(int TotalCandidates, int ImportedCount, int FailedCount, string? LastError, IReadOnlyList<AntigravityAccountRecord> ImportedAccounts);
internal sealed record AntigravityFailoverResult(bool Triggered, bool Switched, string? TargetEmail, string Message, AntigravityStatusReport Status);

internal static class AntigravitySwitchCoordinator
{
    private static readonly SemaphoreSlim SwitchGate = new(1, 1);

    public static async Task<AntigravityStatusReport> QueryStatusAsync(
        SwitcherSettings settings, string? antigravityHomeOverride = null, string? appDataOverride = null,
        bool probeQuotaLive = false, bool checkRealProcesses = true, CancellationToken cancellationToken = default,
        bool isManualProbe = false, bool bypassManualDebounce = false)
    {
        var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);
        var liveCred = AntigravityCredentialStore.ReadActiveClientCredential(env);
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool liveHasRt = !string.IsNullOrWhiteSpace(liveCred?.RefreshToken), liveHasAt = !string.IsNullOrWhiteSpace(liveCred?.AccessToken);
        bool liveFresh = liveHasAt && (liveCred?.ExpiryTimestampSeconds ?? 0) > nowUnix;

        AntigravityAccountRecord? matchedActive = null;
        if (liveCred is not null && liveHasRt)
        {
            matchedActive = AntigravityVault.FindByRefreshToken(liveCred.RefreshToken, appDataOverride) ?? (!string.IsNullOrWhiteSpace(liveCred.Email) ? AntigravityVault.FindByEmail(liveCred.Email, appDataOverride) : null);
            if (matchedActive is null && !string.IsNullOrWhiteSpace(liveCred.Email) && liveHasAt)
            {
                matchedActive = new() { Email = liveCred.Email, RefreshToken = liveCred.RefreshToken, AccessToken = liveCred.AccessToken!, ExpiryTimestampSeconds = liveCred.ExpiryTimestampSeconds ?? 0, IdToken = liveCred.IdToken, ProjectId = AntigravityVault.NormalizeProjectId(liveCred.ProjectId), IsGcpTos = liveCred.IsGcpTos ?? false, OAuthClientKey = liveCred.OAuthClientKey ?? AntigravityOAuthService.StandardClientKey };
                AntigravityVault.SaveAccount(matchedActive, appDataOverride);
            }
            else if (matchedActive is not null)
            {
                bool changed = false;
                var normProj = AntigravityVault.NormalizeProjectId(matchedActive.ProjectId);
                if (matchedActive.ProjectId != normProj) { matchedActive.ProjectId = normProj; changed = true; }
                var liveExp = liveCred.ExpiryTimestampSeconds ?? 0;
                // Never mix a stale desktop refresh token with a newer OAuth grant for the same email.
                if (liveHasAt && (string.IsNullOrWhiteSpace(matchedActive.AccessToken) || liveExp > matchedActive.ExpiryTimestampSeconds))
                {
                    bool tokenReplaced = !string.Equals(matchedActive.RefreshToken, liveCred.RefreshToken, StringComparison.Ordinal)
                        || !string.Equals(matchedActive.AccessToken, liveCred.AccessToken, StringComparison.Ordinal);
                    if (matchedActive.RefreshToken != liveCred.RefreshToken)
                    {
                        matchedActive.RefreshToken = liveCred.RefreshToken;
                        matchedActive.IdToken = liveCred.IdToken;
                    }
                    matchedActive.AccessToken = liveCred.AccessToken!;
                    matchedActive.ExpiryTimestampSeconds = liveExp;
                    if (tokenReplaced && (matchedActive.IsCircuitLocked || matchedActive.NeedsWebValidation))
                    {
                        ClearLocalLockAndValidationState(matchedActive);
                    }
                    changed = true;
                }
                if (AntigravityVault.NormalizeProjectId(liveCred.ProjectId) is { } lp && string.IsNullOrWhiteSpace(matchedActive.ProjectId)) { matchedActive.ProjectId = lp; changed = true; }
                if (changed) AntigravityVault.SaveAccount(matchedActive, appDataOverride);
            }
            if (matchedActive is not null && !string.Equals(settings.SelectedAntigravityAccountKey, matchedActive.AccountKey, StringComparison.OrdinalIgnoreCase))
            { settings.SelectedAntigravityAccountKey = matchedActive.AccountKey; settings.TrySave(appDataOverride); }
        }

        var selKey = settings.SelectedAntigravityAccountKey ?? matchedActive?.AccountKey;
        var active = !string.IsNullOrWhiteSpace(selKey) ? AntigravityVault.LoadAccount(selKey, appDataOverride) : AntigravityVault.LoadAllRecords(appDataOverride).FirstOrDefault();
        if (active is not null && string.IsNullOrWhiteSpace(settings.SelectedAntigravityAccountKey)) { settings.SelectedAntigravityAccountKey = active.AccountKey; settings.TrySave(appDataOverride); }
        if (active is not null && !active.IsAccessTokenFresh && string.IsNullOrWhiteSpace(appDataOverride))
            TrySyncFreshTokenFromLocalCockpit(active, appDataOverride);

        var quota = active is not null ? (AntigravityQuotaService.GetCachedQuota(active.AccountKey) ?? active.PersistedQuota) : null;
        if (active is not null && quota is not null && AntigravityQuotaService.GetCachedQuota(active.AccountKey) is null) AntigravityQuotaService.UpdateCachedQuota(active.AccountKey, quota);
        var matchesLive = active is not null && matchedActive is not null && active.AccountKey.Equals(matchedActive.AccountKey, StringComparison.OrdinalIgnoreCase);
        if (probeQuotaLive && active is not null)
        {
            var r = await RefreshAccountTokenAndQuotaAsync(
                active, appDataOverride, cancellationToken,
                isManual: isManualProbe,
                bypassManualDebounce: bypassManualDebounce,
                isActiveDesktopAccount: matchesLive && string.IsNullOrWhiteSpace(antigravityHomeOverride),
                settings: settings).ConfigureAwait(false);
            active = r.Account; if (r.Quota is not null) quota = r.Quota;
        }

        var saved = AntigravityVault.ListSavedAccounts(active?.AccountKey, appDataOverride);
        var running = checkRealProcesses && AntigravityDesktopController.IsAntigravityRunning();
        var clientLabel = checkRealProcesses ? AntigravityDesktopController.DetectClientLabel() : "反重力客户端";
        var usable = matchesLive && (liveFresh || active!.HasUsableAccessTokenNow || (liveHasAt && liveHasRt));
        return new(active, quota, saved, running, clientLabel, DateTime.Now, usable);
    }

    internal static AntigravityQuotaSnapshot MergeQuotaPreservingLastSuccess(AntigravityQuotaSnapshot inc, AntigravityQuotaSnapshot? prev, string? email)
    {
        var url = !string.IsNullOrWhiteSpace(inc.ValidationUrl) ? AntigravityQuotaService.FormatGoogleValidationUrl(inc.ValidationUrl, email) : null;
        var prevHas = prev is not null && (prev.Buckets is { Count: > 0 } || prev.FiveHourRemainingPercent.HasValue || prev.WeeklyRemainingPercent.HasValue || prev.PrimaryModelRemainingPercent.HasValue);
        if (inc.IsForbidden && inc.Buckets is not { Count: > 0 } && prevHas)
            return inc with { FiveHourRemainingPercent = prev!.FiveHourRemainingPercent, FiveHourResetsAtUnix = prev.FiveHourResetsAtUnix, WeeklyRemainingPercent = prev.WeeklyRemainingPercent, WeeklyResetsAtUnix = prev.WeeklyResetsAtUnix, PrimaryModelRemainingPercent = prev.PrimaryModelRemainingPercent, PrimaryModelResetsAtUnix = prev.PrimaryModelResetsAtUnix, Buckets = prev.Buckets, AvailableAiCredits = inc.AvailableAiCredits ?? prev.AvailableAiCredits, ValidationUrl = url ?? prev.ValidationUrl };
        return inc with { AvailableAiCredits = inc.AvailableAiCredits ?? prev?.AvailableAiCredits, ValidationUrl = url ?? (inc.IsForbidden ? prev?.ValidationUrl : null) };
    }

    internal static bool TrySyncFreshTokenFromLocalCockpit(AntigravityAccountRecord rec, string? appDataOverride, string? customCockpitDir = null)
    {
        if (customCockpitDir is null && !string.IsNullOrWhiteSpace(appDataOverride)) return false;
        if (!CockpitToolsImporter.TryFindFreshAntigravityCandidate(rec.Email, rec.RefreshToken, out var c, customCockpitDir) || c is null) return false;

        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var cExp = c.ExpiryTimestampSeconds ?? 0;
        if (cExp > 10_000_000_000L) cExp /= 1000L;
        var hasNewerToken = !string.IsNullOrWhiteSpace(c.AccessToken)
            && cExp > nowUnix + 30
            && (!rec.HasUsableAccessTokenNow || cExp > rec.ExpiryTimestampSeconds + 30);

        bool changed = false;
        if (hasNewerToken)
        {
            rec.AccessToken = c.AccessToken!.Trim();
            rec.ExpiryTimestampSeconds = cExp;
            if (!string.IsNullOrWhiteSpace(c.RefreshToken)) rec.RefreshToken = c.RefreshToken.Trim();
            if (!string.IsNullOrWhiteSpace(c.IdToken)) rec.IdToken = c.IdToken.Trim();
            if (!string.IsNullOrWhiteSpace(c.GrantedScopes)) rec.GrantedScopes = c.GrantedScopes.Trim();
            changed = true;
        }
        if (AntigravityVault.NormalizeProjectId(c.ProjectId) is { } np && string.IsNullOrWhiteSpace(rec.ProjectId)) { rec.ProjectId = np; changed = true; }
        if (!string.IsNullOrWhiteSpace(c.SubscriptionTier) && string.IsNullOrWhiteSpace(rec.SubscriptionTier)) { rec.SubscriptionTier = c.SubscriptionTier; changed = true; }
        if (c.InitialQuota is not null && (rec.PersistedQuota is null || c.InitialQuota.SampledAtUtc > rec.PersistedQuota.SampledAtUtc))
        {
            rec.PersistedQuota = c.InitialQuota;
            AntigravityQuotaService.UpdateCachedQuota(rec.AccountKey, c.InitialQuota);
            changed = true;
        }
        if (changed) AntigravityVault.SaveAccount(rec, appDataOverride);
        return hasNewerToken;
    }

    private static void ClearLocalLockAndValidationState(AntigravityAccountRecord acc)
    {
        QuotaRequestGuard.UnlockAccount("antigravity", acc.AccountKey);
        AntigravityQuotaService.ClearCachedForbiddenState(acc.AccountKey);
        acc.AuthLocked = false;
        acc.AuthLockReason = null;
        acc.AuthLockedAtUtc = null;
        acc.IsForbidden = false;
        acc.ForbiddenReason = null;
        acc.ValidationUrl = null;
        acc.LastQuotaError = null;
        acc.LastQuotaErrorAtUtc = null;
        acc.MetadataSyncedAtUtc = null;
        if (acc.PersistedQuota is { } pq && (pq.IsForbidden || !string.IsNullOrWhiteSpace(pq.ValidationUrl)))
            acc.PersistedQuota = pq with { IsForbidden = false, ForbiddenReason = null, ValidationUrl = null };
    }

    public static bool UnlockAccountForRetry(string accountKey, string? appDataOverride = null)
    {
        if (string.IsNullOrWhiteSpace(accountKey)) return false;
        QuotaRequestGuard.UnlockAccount("antigravity", accountKey);
        AntigravityQuotaService.ClearCachedForbiddenState(accountKey);
        var acc = AntigravityVault.LoadAccount(accountKey, appDataOverride);
        if (acc is null) return false;
        ClearLocalLockAndValidationState(acc);
        AntigravityVault.SaveAccount(acc, appDataOverride);
        return true;
    }

    public static async Task<(AntigravityAccountRecord Account, AntigravityQuotaSnapshot? Quota, string? Error)> RefreshAccountTokenAndQuotaAsync(
        AntigravityAccountRecord acc,
        string? appDataOverride = null,
        CancellationToken ct = default,
        bool isManual = false,
        bool bypassManualDebounce = false,
        bool isActiveDesktopAccount = false,
        SwitcherSettings? settings = null,
        bool enforceGuard = true)
    {
        var cachedQuota = AntigravityQuotaService.GetCachedQuota(acc.AccountKey) ?? acc.PersistedQuota;
        if (enforceGuard)
        {
            var decision = QuotaRequestGuard.EvaluateAccountProbe(
                "antigravity", acc.AccountKey, isManual, cachedQuota?.SampledAtUtc,
                acc.IsCircuitLocked, acc.EffectiveLockReason, bypassManualDebounce);
            if (!decision.Allowed)
                return (acc, cachedQuota, decision.UserMessage);
        }

        using var serialLease = await QuotaRequestGuard.AcquireSerialSlotAsync(ct).ConfigureAwait(false);
        QuotaRequestGuard.RecordProbeAttempt("antigravity", acc.AccountKey);

        acc.ProjectId = AntigravityVault.NormalizeProjectId(acc.ProjectId);

        // Prefer unmodified official agy.exe usage --json for the active desktop account (zero third-party API / zero temp installation_id churn).
        if (isActiveDesktopAccount
            && string.IsNullOrWhiteSpace(appDataOverride)
            && (settings?.AntigravityPreferOfficialCliQuota ?? true)
            && AntigravityNativeCliAuthService.IsAvailable(appDataOverride))
        {
            var cli = await AntigravityNativeCliAuthService.QueryActiveOfficialUsageAsync(
                ct, fallbackTier: acc.SubscriptionTier, fallbackProjectId: acc.ProjectId,
                fallbackIsGcpTos: acc.IsGcpTosProbed ? acc.IsGcpTos : null).ConfigureAwait(false);

            if (cli.Success && cli.Snapshot is not null)
            {
                var merged = MergeQuotaPreservingLastSuccess(cli.Snapshot, acc.PersistedQuota ?? cachedQuota, acc.Email);
                acc.IsForbidden = merged.IsForbidden;
                acc.ForbiddenReason = merged.ForbiddenReason;
                acc.ValidationUrl = merged.IsForbidden ? (merged.ValidationUrl ?? acc.ValidationUrl) : null;
                acc.AuthLocked = false;
                acc.AuthLockReason = null;
                acc.AuthLockedAtUtc = null;
                acc.LastQuotaError = null;
                acc.LastQuotaErrorAtUtc = null;
                acc.PersistedQuota = merged;
                AntigravityQuotaService.UpdateCachedQuota(acc.AccountKey, merged);
                AntigravityVault.SaveAccount(acc, appDataOverride);
                QuotaRequestGuard.RecordProbeSuccess("antigravity", acc.AccountKey, settings);
                return (acc, merged, null);
            }
            if (cli.IsHardLocked)
            {
                var reason = cli.ErrorMessage ?? "账号受限/需验证";
                if (cli.IsAuthError)
                {
                    acc.AuthLocked = true;
                    acc.AuthLockReason = reason;
                    acc.AuthLockedAtUtc = QuotaRequestGuard.UtcNow;
                }
                else
                {
                    acc.IsForbidden = true;
                    acc.ForbiddenReason = reason;
                }
                acc.LastQuotaError = reason;
                acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
                if (cli.Snapshot is not null)
                {
                    var merged = MergeQuotaPreservingLastSuccess(cli.Snapshot, acc.PersistedQuota ?? cachedQuota, acc.Email);
                    acc.PersistedQuota = merged;
                    AntigravityQuotaService.UpdateCachedQuota(acc.AccountKey, merged);
                    cachedQuota = merged;
                }
                AntigravityVault.SaveAccount(acc, appDataOverride);
                QuotaRequestGuard.RecordHardLock("antigravity", acc.AccountKey, reason);
                return (acc, cachedQuota, reason);
            }
            if (cli.IsRateLimited)
            {
                var delay = QuotaRequestGuard.RecordRateLimitOrTransientFailure("antigravity", acc.AccountKey, HttpStatusCode.TooManyRequests, null, cli.ErrorMessage);
                var msg = $"{cli.ErrorMessage ?? "请求限流"}（已退避 {QuotaRequestGuard.FormatDuration(delay)}）";
                acc.LastQuotaError = msg;
                acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
                AntigravityVault.SaveAccount(acc, appDataOverride);
                return (acc, cachedQuota, msg);
            }
        }

        if (!acc.IsAccessTokenFresh)
        {
            if (AntigravityOAuthService.CanRefreshInCurrentEnvironment(acc.OAuthClientKey, appDataOverride))
            {
                var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenSmartAsync(
                    acc.RefreshToken, acc.OAuthClientKey, acc.IdToken, acc.Email, acc.IsGcpTos, ct, appDataOverride).ConfigureAwait(false);
                if (tok is null)
                {
                    if (AntigravityOAuthService.IsPermanentAuthLockError(err))
                    {
                        var lockMsg = string.IsNullOrWhiteSpace(err) ? "OAuth 授权失效，需要手动重新授权" : err;
                        acc.AuthLocked = true;
                        acc.AuthLockReason = lockMsg;
                        acc.AuthLockedAtUtc = QuotaRequestGuard.UtcNow;
                        acc.LastQuotaError = lockMsg;
                        acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
                        AntigravityVault.SaveAccount(acc, appDataOverride);
                        QuotaRequestGuard.RecordHardLock("antigravity", acc.AccountKey, lockMsg);
                        return (acc, cachedQuota, lockMsg);
                    }
                    if (!TrySyncFreshTokenFromLocalCockpit(acc, appDataOverride)
                        && !AntigravityOAuthService.CanReuseAccessTokenOnRefreshError(acc.AccessToken, acc.ExpiryTimestampSeconds, err))
                    {
                        acc.LastQuotaError = string.IsNullOrWhiteSpace(err) ? "刷新令牌失败" : err; acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
                        AntigravityVault.SaveAccount(acc, appDataOverride);
                        QuotaRequestGuard.RecordRateLimitOrTransientFailure("antigravity", acc.AccountKey, null, null, acc.LastQuotaError);
                        return (acc, cachedQuota, err);
                    }
                }
                else ApplyToken(acc, tok);
            }
            else if (!TrySyncFreshTokenFromLocalCockpit(acc, appDataOverride) && !acc.HasUsableAccessTokenNow)
            {
                var msg = AntigravityOAuthService.GetMissingConfigMessage(appDataOverride);
                acc.LastQuotaError = msg; acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
                AntigravityVault.SaveAccount(acc, appDataOverride);
                return (acc, cachedQuota, msg);
            }
        }

        if (string.IsNullOrWhiteSpace(acc.Email) && await AntigravityOAuthService.FetchUserInfoAsync(acc.AccessToken, ct).ConfigureAwait(false) is { } ui)
        {
            acc.Email = ui.Email;
            acc.DisplayName ??= ui.DisplayName;
            acc.MarkIdentityVerified();
        }

        var probe = await AntigravityQuotaService.ProbeLiveQuotaWithDetailsAsync(
            acc.AccessToken, acc.ProjectId, acc.SubscriptionTier, ct,
            acc.IsGcpTosProbed ? acc.IsGcpTos : null,
            acc.MetadataSyncedAtUtc, acc.AccountKey).ConfigureAwait(false);
        if (probe.MetadataRefreshed)
            acc.MetadataSyncedAtUtc = QuotaRequestGuard.UtcNow;

        if (probe.Snapshot is { } quota)
        {
            var merged = MergeQuotaPreservingLastSuccess(quota, acc.PersistedQuota ?? cachedQuota, acc.Email);
            if (AntigravityVault.NormalizeProjectId(merged.ProjectId) is { } p) acc.ProjectId = p;
            if (!string.IsNullOrWhiteSpace(merged.SubscriptionTier)) acc.SubscriptionTier = merged.SubscriptionTier;
            if (merged.IsGcpTos.HasValue) { acc.IsGcpTos = merged.IsGcpTos.Value; acc.IsGcpTosProbed = true; }
            if (merged.AvailableAiCredits.HasValue) acc.AvailableAiCredits = merged.AvailableAiCredits;
            acc.IsForbidden = merged.IsForbidden; acc.ForbiddenReason = merged.ForbiddenReason;
            acc.ValidationUrl = !string.IsNullOrWhiteSpace(merged.ValidationUrl) ? merged.ValidationUrl : merged.IsForbidden ? acc.ValidationUrl : null;
            acc.LastQuotaError = merged.IsForbidden ? (string.IsNullOrWhiteSpace(merged.ForbiddenReason) ? "账号受限或需验证" : merged.ForbiddenReason) : null;
            acc.LastQuotaErrorAtUtc = merged.IsForbidden ? QuotaRequestGuard.UtcNow : null;
            if (!merged.IsForbidden)
            {
                acc.AuthLocked = false;
                acc.AuthLockReason = null;
                acc.AuthLockedAtUtc = null;
                QuotaRequestGuard.RecordProbeSuccess("antigravity", acc.AccountKey, settings);
            }
            else
            {
                QuotaRequestGuard.RecordHardLock("antigravity", acc.AccountKey, acc.LastQuotaError ?? "账号受限或需验证");
            }
            acc.PersistedQuota = merged;
            AntigravityQuotaService.UpdateCachedQuota(acc.AccountKey, merged);
            AntigravityVault.SaveAccount(acc, appDataOverride);
            return (acc, merged, merged.IsForbidden ? acc.LastQuotaError : null);
        }

        if (probe.ErrorStatusCode == HttpStatusCode.Unauthorized)
        {
            var lockMsg = probe.ErrorMessage ?? "访问令牌未授权 (HTTP 401)，请手动重新授权";
            acc.AuthLocked = true;
            acc.AuthLockReason = lockMsg;
            acc.AuthLockedAtUtc = QuotaRequestGuard.UtcNow;
            acc.LastQuotaError = lockMsg;
            acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
            AntigravityVault.SaveAccount(acc, appDataOverride);
            return (acc, cachedQuota, lockMsg);
        }

        if (probe.ErrorStatusCode == HttpStatusCode.TooManyRequests || (int?)probe.ErrorStatusCode >= 500)
        {
            var snap = QuotaRequestGuard.GetAccountStateSnapshot("antigravity", acc.AccountKey);
            var untilText = snap.BackoffUntilUtc.HasValue ? $"，将于 {snap.BackoffUntilUtc.Value.ToLocalTime():HH:mm:ss} 后重试" : "";
            acc.LastQuotaError = $"{probe.ErrorMessage ?? $"HTTP {(int)probe.ErrorStatusCode!.Value}"}{untilText}";
            acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
            AntigravityVault.SaveAccount(acc, appDataOverride);
            return (acc, cachedQuota, acc.LastQuotaError);
        }

        acc.LastQuotaError = "配额查询失败（接口未返回有效数据）"; acc.LastQuotaErrorAtUtc = QuotaRequestGuard.UtcNow;
        AntigravityVault.SaveAccount(acc, appDataOverride);
        return (acc, cachedQuota, acc.LastQuotaError);
    }

    public static async Task<AntigravityBatchImportResult> ImportCandidatesAsync(IReadOnlyList<AntigravityImportCandidate> candidates, string? defaultClientKey, SwitcherSettings settings, string? appDataOverride = null, bool fetchLiveTokenAndQuota = true, Action<int, int, string>? onProgress = null, CancellationToken ct = default)
    {
        var imported = new List<AntigravityAccountRecord>(); int failed = 0; string? lastErr = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var c = candidates[i];
            onProgress?.Invoke(i + 1, candidates.Count, $"正在导入 {(string.IsNullOrWhiteSpace(c.Email) ? $"第 {i + 1}/{candidates.Count} 个账号" : c.Email)} ({i + 1}/{candidates.Count})…");
            try
            {
                string ck = c.OAuthClientKey ?? defaultClientKey ?? AntigravityOAuthService.StandardClientKey, rt = c.RefreshToken.Trim(), at = c.AccessToken ?? "", email = c.Email ?? "";
                long exp = c.ExpiryTimestampSeconds ?? 0;
                string? idTok = c.IdToken, scopes = c.GrantedScopes, name = c.DisplayName, proj = AntigravityVault.NormalizeProjectId(c.ProjectId), tier = c.SubscriptionTier;
                bool? probedGcp = c.IsGcpTos; bool gcpProbed = c.IsGcpTos.HasValue;
                AntigravityQuotaSnapshot? quota = null;

                var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (exp > 10_000_000_000L) exp /= 1000L;
                var candidateAccessFresh = !string.IsNullOrWhiteSpace(at) && exp > nowUnix + 60;

                if (fetchLiveTokenAndQuota && !candidateAccessFresh && AntigravityOAuthService.CanRefreshInCurrentEnvironment(ck, appDataOverride))
                {
                    var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenSmartAsync(
                        rt, ck, idTok, email, probedGcp ?? false, ct, appDataOverride).ConfigureAwait(false);
                    if (tok is null)
                    {
                        var canReuseExistingAt = !string.IsNullOrWhiteSpace(at) && exp > nowUnix + 30
                            && (AntigravityOAuthService.CanReuseAccessTokenOnRefreshError(at, exp, err) || AntigravityOAuthService.IsClientMismatchError(err));
                        var canImportOfflineSnapshot = AntigravityOAuthService.IsClientMismatchError(err)
                            && rt.StartsWith("1//", StringComparison.Ordinal)
                            && (!string.IsNullOrWhiteSpace(email) || c.InitialQuota is not null);
                        if (!canReuseExistingAt && !canImportOfflineSnapshot)
                        { failed++; lastErr = err ?? "刷新令牌无效"; continue; }
                    }
                    else
                    {
                        at = tok.AccessToken; exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds; ck = tok.ClientKey;
                        if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) rt = tok.RefreshToken;
                        if (!string.IsNullOrWhiteSpace(tok.IdToken)) idTok = tok.IdToken;
                        if (!string.IsNullOrWhiteSpace(tok.GrantedScopes)) scopes = tok.GrantedScopes;
                        candidateAccessFresh = true;
                    }
                }

                if (fetchLiveTokenAndQuota && !string.IsNullOrWhiteSpace(at) && (candidateAccessFresh || exp <= 0 || exp > nowUnix + 30))
                {
                    if ((string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(name))
                        && await AntigravityOAuthService.FetchUserInfoAsync(at, ct).ConfigureAwait(false) is { } ui)
                    {
                        if (!string.IsNullOrWhiteSpace(ui.Email)) email = ui.Email;
                        if (!string.IsNullOrWhiteSpace(ui.DisplayName)) name = ui.DisplayName;
                    }
                    quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(at, proj, null, ct, probedGcp).ConfigureAwait(false);
                }

                if (quota is not null)
                {
                    proj = AntigravityVault.NormalizeProjectId(quota.ProjectId) ?? proj; tier = quota.SubscriptionTier;
                    if (quota.IsGcpTos.HasValue) { probedGcp = quota.IsGcpTos.Value; gcpProbed = true; }
                }
                if (string.IsNullOrWhiteSpace(email)) email = $"antigravity-{AntigravityVault.ComputeAccountKey(null, rt)[..8]}@imported.local";

                var ex = AntigravityVault.FindByEmail(email, appDataOverride) ?? AntigravityVault.FindByRefreshToken(rt, appDataOverride);
                var effQ = quota is not null ? MergeQuotaPreservingLastSuccess(quota, c.InitialQuota ?? ex?.PersistedQuota, email) : (c.InitialQuota ?? ex?.PersistedQuota);
                var rawVu = effQ?.ValidationUrl ?? c.ValidationUrl ?? (effQ?.IsForbidden == false ? null : ex?.ValidationUrl);
                var valUrl = !string.IsNullOrWhiteSpace(rawVu) ? AntigravityQuotaService.FormatGoogleValidationUrl(rawVu, email) : null;
                var forb = quota is not null ? effQ!.IsForbidden : (effQ?.IsForbidden ?? (!string.IsNullOrWhiteSpace(valUrl) || (ex?.IsForbidden ?? false)));
                var forbRsn = quota is not null ? effQ!.ForbiddenReason : (effQ?.ForbiddenReason ?? (!string.IsNullOrWhiteSpace(valUrl) ? "需要人机验证" : ex?.ForbiddenReason));
                var lastQErr = quota is not null ? (effQ!.IsForbidden ? (string.IsNullOrWhiteSpace(effQ.ForbiddenReason) ? "账号受限或需验证" : effQ.ForbiddenReason) : null) : (c.LastQuotaError ?? ex?.LastQuotaError);
                var tags = c.Tags is { Count: > 0 } ? c.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : (ex?.Tags is { Count: > 0 } ? [.. ex.Tags] : new List<string>());

                var rec = new AntigravityAccountRecord
                {
                    AccountKey = ex?.AccountKey ?? AntigravityVault.ComputeAccountKey(email, rt), Email = email, DisplayName = name ?? ex?.DisplayName,
                    RefreshToken = rt, AccessToken = at, IdToken = idTok ?? ex?.IdToken, ExpiryTimestampSeconds = exp > 0 ? exp : DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
                    ProjectId = AntigravityVault.NormalizeProjectId(proj ?? ex?.ProjectId), SubscriptionTier = tier ?? effQ?.SubscriptionTier ?? ex?.SubscriptionTier,
                    IsGcpTos = probedGcp ?? ex?.IsGcpTos ?? AntigravityOAuthService.IsGcpEnterpriseClient(ck), IsGcpTosProbed = gcpProbed || (ex?.IsGcpTosProbed ?? false),
                    OAuthClientKey = ck, GrantedScopes = scopes ?? ex?.GrantedScopes, IsForbidden = forb, ForbiddenReason = forbRsn, ValidationUrl = valUrl,
                    Notes = !string.IsNullOrWhiteSpace(c.Notes) ? c.Notes.Trim() : ex?.Notes, Tags = tags, LastQuotaError = lastQErr,
                    LastQuotaErrorAtUtc = !string.IsNullOrWhiteSpace(lastQErr) ? (ex?.LastQuotaErrorAtUtc ?? DateTime.UtcNow) : null,
                    AvailableAiCredits = effQ?.AvailableAiCredits ?? c.AvailableAiCredits ?? ex?.AvailableAiCredits, PersistedQuota = effQ,
                    AddedAtUtc = ex?.AddedAtUtc ?? DateTime.UtcNow, LastUsedAtUtc = ex?.LastUsedAtUtc
                };
                AntigravityVault.SaveAccount(rec, appDataOverride);
                if (effQ is not null) AntigravityQuotaService.UpdateCachedQuota(rec.AccountKey, effQ);
                imported.Add(rec);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { failed++; lastErr = ex.Message; }
        }
        if (imported.Count > 0 && string.IsNullOrWhiteSpace(settings.SelectedAntigravityAccountKey)) { settings.SelectedAntigravityAccountKey = imported[0].AccountKey; settings.TrySave(appDataOverride); }
        return new(candidates.Count, imported.Count, failed, lastErr, imported);
    }

    public static Task<AntigravityBatchImportResult> ImportFromTextAsync(string rawInput, string? defaultClientKey, SwitcherSettings settings, string? appDataOverride = null, bool fetchLiveTokenAndQuota = true, Action<int, int, string>? onProgress = null, CancellationToken ct = default)
    {
        var cands = AntigravityVault.ParseBatchTokenImportInput(rawInput);
        return cands.Count == 0 ? Task.FromResult(new AntigravityBatchImportResult(0, 0, 0, "未识别到有效的 refresh_token（需以 1// 开头）或账号 JSON。", []))
            : ImportCandidatesAsync(cands, defaultClientKey, settings, appDataOverride, fetchLiveTokenAndQuota, onProgress, ct);
    }

    public static Task<AntigravityBatchImportResult> ImportFromLocalClientAsync(SwitcherSettings settings, string? antigravityHomeOverride = null, string? appDataOverride = null, bool fetchLiveTokenAndQuota = true, Action<int, int, string>? onProgress = null, CancellationToken cancellationToken = default)
    {
        var cands = AntigravityCredentialStore.ScanAllLocalCredentials(new AntigravityEnvironmentPaths(antigravityHomeOverride));
        return cands.Count == 0 ? Task.FromResult(new AntigravityBatchImportResult(0, 0, 0, "未在本机反重力客户端或系统凭据库中检测到已登录账号。", []))
            : ImportCandidatesAsync(cands, AntigravityOAuthService.StandardClientKey, settings, appDataOverride, fetchLiveTokenAndQuota, onProgress, cancellationToken);
    }

    public static async Task<AntigravityBatchImportResult> ImportFromFileAsync(string filePath, SwitcherSettings settings, string? appDataOverride = null, bool fetchLiveTokenAndQuota = true, Action<int, int, string>? onProgress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return new(0, 0, 0, "找不到指定的文件。", []);
        if (filePath.EndsWith(".vscdb", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            var ex = AntigravityCredentialStore.ExtractCredentialFromStateDb(filePath);
            return ex is null ? new(0, 0, 0, "该数据库文件中未找到反重力 OAuth 登录凭据。", []) : await ImportCandidatesAsync([ex], AntigravityOAuthService.StandardClientKey, settings, appDataOverride, fetchLiveTokenAndQuota, onProgress, ct).ConfigureAwait(false);
        }
        if (CockpitToolsImporter.TryExtractAntigravityFromSingleFile(filePath, out var cc, out _))
            return await ImportCandidatesAsync(cc, AntigravityOAuthService.StandardClientKey, settings, appDataOverride, fetchLiveTokenAndQuota, onProgress, ct).ConfigureAwait(false);
        return await ImportFromTextAsync(await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false), AntigravityOAuthService.StandardClientKey, settings, appDataOverride, fetchLiveTokenAndQuota, onProgress, ct).ConfigureAwait(false);
    }

    public static async Task<(AntigravityAccountRecord? Account, string Message)> CompleteOAuthCodeImportAsync(string authCode, string redirectUri, string clientKey, SwitcherSettings settings, string? appDataOverride = null, CancellationToken ct = default)
    {
        var (tok, err) = await AntigravityOAuthService.ExchangeAuthCodeAsync(authCode, redirectUri, clientKey, ct, appDataOverride).ConfigureAwait(false);
        if (tok is null || string.IsNullOrWhiteSpace(tok.RefreshToken)) return (null, err ?? "OAuth 换取令牌失败。");
        return await CompleteTokenImportAsync(tok, null, clientKey, settings, appDataOverride, ct).ConfigureAwait(false);
    }

    public static async Task<(AntigravityAccountRecord? Account, string Message)> CompleteTokenImportAsync(
        AntigravityTokenResponse tok,
        string? emailHint,
        string? clientKeyOverride,
        SwitcherSettings settings,
        string? appDataOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tok.RefreshToken)) return (null, "授权响应缺少 refresh_token。");
        var clientKey = !string.IsNullOrWhiteSpace(clientKeyOverride) ? clientKeyOverride : tok.ClientKey;
        using var identityTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        identityTimeout.CancelAfter(TimeSpan.FromSeconds(6));
        var ui = await AntigravityOAuthService.FetchUserInfoAsync(tok.AccessToken, identityTimeout.Token).ConfigureAwait(false);
        var email = !string.IsNullOrWhiteSpace(ui?.Email) ? ui.Email : emailHint?.Trim();
        if (string.IsNullOrWhiteSpace(email))
            return (null, "未能读取 Google 登录邮箱，请检查网络后重新授权。");
        using var quotaTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quotaTimeout.CancelAfter(TimeSpan.FromSeconds(4));
        var q = await AntigravityQuotaService.ProbeLiveQuotaAsync(tok.AccessToken, null, null, quotaTimeout.Token).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var ex = AntigravityVault.FindByEmail(email, appDataOverride) ?? AntigravityVault.FindByRefreshToken(tok.RefreshToken, appDataOverride);
        var sanitizedPrevQuota = ex?.PersistedQuota is { } prevQ
            ? prevQ with { IsForbidden = false, ForbiddenReason = null, ValidationUrl = null }
            : null;
        var mq = q is not null ? MergeQuotaPreservingLastSuccess(q, sanitizedPrevQuota, email) : sanitizedPrevQuota;

        var rec = new AntigravityAccountRecord
        {
            AccountKey = ex?.AccountKey ?? AntigravityVault.ComputeAccountKey(email, tok.RefreshToken), Email = email, DisplayName = ui?.DisplayName ?? ex?.DisplayName,
            RefreshToken = tok.RefreshToken, AccessToken = tok.AccessToken, IdToken = tok.IdToken, ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds,
            ProjectId = AntigravityVault.NormalizeProjectId(mq?.ProjectId ?? ex?.ProjectId), SubscriptionTier = mq?.SubscriptionTier ?? ex?.SubscriptionTier,
            IsGcpTos = mq?.IsGcpTos ?? AntigravityOAuthService.IsGcpEnterpriseClient(clientKey), IsGcpTosProbed = mq?.IsGcpTos.HasValue == true || (ex?.IsGcpTosProbed ?? false),
            OAuthClientKey = tok.ClientKey, GrantedScopes = tok.GrantedScopes ?? ex?.GrantedScopes, IsForbidden = mq?.IsForbidden ?? false, ForbiddenReason = mq?.ForbiddenReason,
            ValidationUrl = mq?.IsForbidden == true ? mq.ValidationUrl : null, Notes = ex?.Notes, Tags = ex?.Tags is { Count: > 0 } ? [.. ex.Tags] : [],
            LastQuotaError = mq?.IsForbidden == true ? mq.ForbiddenReason : null, LastQuotaErrorAtUtc = mq?.IsForbidden == true ? DateTime.UtcNow : null,
            AvailableAiCredits = mq?.AvailableAiCredits ?? ex?.AvailableAiCredits, PersistedQuota = mq,
            MetadataSyncedAtUtc = q is not null ? QuotaRequestGuard.UtcNow : null,
            AuthLocked = false, AuthLockReason = null, AuthLockedAtUtc = null,
            AddedAtUtc = ex?.AddedAtUtc ?? DateTime.UtcNow, LastUsedAtUtc = ex?.LastUsedAtUtc
        };
        if (!string.IsNullOrWhiteSpace(ui?.Email)) rec.MarkIdentityVerified();
        QuotaRequestGuard.UnlockAccount("antigravity", rec.AccountKey);
        AntigravityQuotaService.ClearCachedForbiddenState(rec.AccountKey);
        AntigravityVault.SaveAccount(rec, appDataOverride);
        if (mq is not null) AntigravityQuotaService.UpdateCachedQuota(rec.AccountKey, mq);
        settings.SelectedAntigravityAccountKey = rec.AccountKey; settings.TrySave(appDataOverride);
        return (rec, $"OAuth 授权成功：{rec.DisplayLabel}");
    }

    internal static async Task<(bool Ok, AntigravityAccountRecord Record, string? Error)> PrepareAccountForSwitchAsync(AntigravityAccountRecord rec, string? appDataOverride, bool refreshToken, CancellationToken ct)
    {
        bool changed = false;
        var normP = AntigravityVault.NormalizeProjectId(rec.ProjectId);
        if (rec.ProjectId != normP) { rec.ProjectId = normP; changed = true; }
        if (refreshToken && !rec.IsAccessTokenFresh && AntigravityOAuthService.CanRefreshInCurrentEnvironment(rec.OAuthClientKey, appDataOverride))
        {
            var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenSmartAsync(
                rec.RefreshToken, rec.OAuthClientKey, rec.IdToken, rec.Email, rec.IsGcpTos, ct, appDataOverride).ConfigureAwait(false);
            if (tok is null)
            {
                if (AntigravityOAuthService.IsPermanentAuthLockError(err))
                {
                    rec.AuthLocked = true;
                    rec.AuthLockReason = err;
                    rec.AuthLockedAtUtc = QuotaRequestGuard.UtcNow;
                    AntigravityVault.SaveAccount(rec, appDataOverride);
                    QuotaRequestGuard.RecordHardLock("antigravity", rec.AccountKey, err!);
                }
                var syncedCockpit = string.IsNullOrWhiteSpace(appDataOverride) && TrySyncFreshTokenFromLocalCockpit(rec, appDataOverride);
                if (!syncedCockpit
                    && !AntigravityOAuthService.CanReuseAccessTokenOnRefreshError(rec.AccessToken, rec.ExpiryTimestampSeconds, err)
                    && !(AntigravityOAuthService.IsClientMismatchError(err) && string.IsNullOrWhiteSpace(appDataOverride) && rec.RefreshToken.Trim().StartsWith("1//", StringComparison.Ordinal)))
                    return (false, rec, $"刷新账号 {rec.Email} 令牌失败：{err}{(err?.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) == true ? "（授权已失效，请通过 OAuth 重新授权该账号）" : "")}");
            }
            else { ApplyToken(rec, tok); rec.AuthLocked = false; rec.AuthLockReason = null; rec.AuthLockedAtUtc = null; changed = true; }
        }
        if (refreshToken && !rec.IsAccessTokenFresh && string.IsNullOrWhiteSpace(appDataOverride))
            TrySyncFreshTokenFromLocalCockpit(rec, appDataOverride);
        if (refreshToken && rec.HasUsableAccessTokenNow && !rec.HasFreshMetadata()
            && ((rec.IsGcpTos && string.IsNullOrWhiteSpace(rec.ProjectId)) || string.IsNullOrWhiteSpace(rec.SubscriptionTier)))
        {
            using var metadataTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            metadataTimeout.CancelAfter(TimeSpan.FromSeconds(4));
            var m = await AntigravityQuotaService.FetchProjectMetadataAsync(rec.AccessToken, rec.ProjectId, rec.IsGcpTos, metadataTimeout.Token).ConfigureAwait(false);
            if (AntigravityVault.NormalizeProjectId(m.ProjectId) is { } vp && rec.ProjectId != vp) { rec.ProjectId = vp; changed = true; }
            if (!string.IsNullOrWhiteSpace(m.SubscriptionTier) && !string.Equals(rec.SubscriptionTier, m.SubscriptionTier, StringComparison.OrdinalIgnoreCase)) { rec.SubscriptionTier = m.SubscriptionTier; changed = true; }
            if (m.IsGcpTos.HasValue && (rec.IsGcpTos != m.IsGcpTos.Value || !rec.IsGcpTosProbed)) { rec.IsGcpTos = m.IsGcpTos.Value; rec.IsGcpTosProbed = true; changed = true; }
            if (m.ProjectId is not null || !string.IsNullOrWhiteSpace(m.SubscriptionTier) || m.IsGcpTos.HasValue) { rec.MetadataSyncedAtUtc = QuotaRequestGuard.UtcNow; changed = true; }
        }
        if (changed) AntigravityVault.SaveAccount(rec, appDataOverride);
        return (true, rec, null);
    }

    public static async Task<AntigravitySwitchResult> ExecuteSwitchAsync(string accountKeyOrEmail, bool preferHotSwitch, bool restartRunningDesktop, bool launchDesktopIfClosed, SwitcherSettings settings, string? antigravityHomeOverride = null, string? appDataOverride = null, bool refreshTokenBeforeSwitch = true, bool syncRealSystemProcesses = true, CancellationToken cancellationToken = default)
    {
        Task<AntigravityStatusReport> Query() => QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, false, syncRealSystemProcesses, cancellationToken);
        if (!await SwitchGate.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return new(false, "反重力切号正在进行中，请稍候…", false, false, await Query().ConfigureAwait(false));
        try
        {
            var rec = AntigravityVault.LoadAccount(accountKeyOrEmail, appDataOverride) ?? AntigravityVault.FindByEmail(accountKeyOrEmail, appDataOverride);
            if (rec is null) return new(false, $"未在反重力保险箱中找到账号：{accountKeyOrEmail}", false, false, await Query().ConfigureAwait(false));

            var (prepOk, prepRec, prepErr) = await PrepareAccountForSwitchAsync(rec, appDataOverride, refreshTokenBeforeSwitch, cancellationToken).ConfigureAwait(false);
            rec = prepRec;
            if (!prepOk) return new(false, prepErr ?? $"准备账号 {rec.Email} 失败。", false, false, await Query().ConfigureAwait(false));

            var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);
            if (rec.IsPendingAuthorization || (!rec.HasUsableAccessTokenNow && (env.UseRealWindowsKeyring || refreshTokenBeforeSwitch)))
                return new(false, rec.IsPendingAuthorization ? "目标账号缺少授权凭据，请先登录。" : "目标账号的访问令牌已过期或缺失，请先刷新或重新授权。", false, false, await Query().ConfigureAwait(false));
            if (env.UseRealWindowsKeyring && refreshTokenBeforeSwitch
                && !rec.Email.EndsWith("@google.oauth", StringComparison.OrdinalIgnoreCase)
                && !rec.IsIdentityVerifiedForCurrentToken())
            {
                using var identityTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                identityTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                var identity = await AntigravityOAuthService.FetchUserInfoAsync(rec.AccessToken, identityTimeout.Token).ConfigureAwait(false);
                if (identity is not null && !string.Equals(identity.Email, rec.Email.Trim(), StringComparison.OrdinalIgnoreCase))
                    return new(false, "目标凭据属于另一个 Google 账号，请重新授权。已保留当前登录。", false, false, await Query().ConfigureAwait(false));
                if (identity is not null) rec.MarkIdentityVerified();
            }
            cancellationToken.ThrowIfCancellationRequested();

            AntigravityCredentialApplyResult? lastApply = null;
            bool Apply() { lastApply = AntigravityCredentialStore.ApplyAccountCredentials(rec, env); return lastApply.Success; }
            bool hot = false, restarted = false; string desktopMsg;

            if (syncRealSystemProcesses && string.IsNullOrWhiteSpace(antigravityHomeOverride))
            {
                // Check the same Windows session and payload size before closing the desktop.
                var size = Encoding.UTF8.GetByteCount(AntigravityCredentialStore.BuildKeyringPayloadJson(rec));
                var probe = AntigravityCredentialStore.CheckDesktopKeyring("before-switch", size);
                if (probe != 0)
                    return new(false, $"未重启反重力。{AntigravityCredentialStore.DescribeCredentialError(probe)}", false, false, await Query().ConfigureAwait(false));
                cancellationToken.ThrowIfCancellationRequested();
                var o = await AntigravityDesktopController.ApplyAndRefreshClientAsync(preferHotSwitch, restartRunningDesktop, launchDesktopIfClosed, Apply).ConfigureAwait(false);
                (hot, restarted, desktopMsg) = (o.HotSwitched, o.Restarted, o.Message);
                if (!o.Success)
                    return new(false, lastApply is { Success: false } ? lastApply.Message : o.Message, false, restarted, await Query().ConfigureAwait(false));
            }
            else { Apply(); desktopMsg = lastApply?.Message ?? "已写入反重力凭据。"; }

            if (lastApply?.Success != true) return new(false, lastApply?.Message ?? "未写入反重力账号凭据。", false, false, await Query().ConfigureAwait(false));
            if (restarted || hot)
            {
                // Give the new language server time to read/refresh the credentials
                // and write its own login state before reporting success.
                await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
                if (!AntigravityDesktopController.IsAntigravityRunning())
                    return new(false, "反重力启动后已退出，未能确认登录状态。", hot, restarted, await Query().ConfigureAwait(false));
            }
            var verificationError = AntigravityCredentialStore.VerifySwitchedAccount(rec, env, restarted || hot);
            if (verificationError is not null)
                return new(false, verificationError, hot, restarted, await Query().ConfigureAwait(false));

            rec.LastUsedAtUtc = DateTime.UtcNow; AntigravityVault.SaveAccount(rec, appDataOverride);
            settings.SelectedAntigravityAccountKey = rec.AccountKey; settings.LastAntigravitySwitchUtc = rec.LastUsedAtUtc; settings.TrySave(appDataOverride);
            var upd = await Query().ConfigureAwait(false);
            return new(true, $"已切换到反重力账号 {rec.DisplayLabel}。{desktopMsg}{(rec.LacksAiCodeScope ? "（提示：该账号缺少 aicode 权限，如客户端自动登出请使用 OAuth 重新授权）" : "")}", hot, restarted, upd);
        }
        finally { SwitchGate.Release(); }
    }

    public static async Task<AntigravityFailoverResult> CheckAndFailoverIfQuotaExhaustedAsync(SwitcherSettings settings, bool preferHotSwitch, bool restartRunningDesktop, string? antigravityHomeOverride = null, string? appDataOverride = null, bool syncRealSystemProcesses = true, AntigravityQuotaSnapshot? preObservedQuota = null, Func<AntigravityAccountRecord, CancellationToken, Task<AntigravityQuotaSnapshot?>>? quotaProber = null, CancellationToken cancellationToken = default)
    {
        var status = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, false, syncRealSystemProcesses, cancellationToken).ConfigureAwait(false);
        if (status.ActiveAccount is null) return new(false, false, null, "当前尚未导入反重力账号。", status);
        var activeQ = preObservedQuota;
        if (activeQ is null)
        {
            activeQ = quotaProber is not null
                ? await quotaProber(status.ActiveAccount, cancellationToken).ConfigureAwait(false)
                : status.ActiveQuota;
        }
        if (activeQ is not null) { AntigravityQuotaService.UpdateCachedQuota(status.ActiveAccount.AccountKey, activeQ); status = status with { ActiveQuota = activeQ }; }
        if (activeQ is null || !activeQ.IsQuotaExhausted) return new(false, false, null, activeQ is not null ? $"当前反重力账号额度正常（{activeQ.FormatDetailedSummary()}）。" : "当前反重力账号额度未知。", status);

        // Production default (quotaProber == null) NEVER triggers full-vault online probing;
        // candidates are selected strictly from local cached quotas and locked accounts are hard-skipped.
        AntigravityAccountRecord? best = null; AntigravityQuotaSnapshot? bestQ = null;
        foreach (var c in AntigravityVault.LoadAllRecords(appDataOverride))
        {
            if (c.AccountKey.Equals(status.ActiveAccount.AccountKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (c.IsCircuitLocked || QuotaRequestGuard.GetAccountStateSnapshot("antigravity", c.AccountKey).IsHardLocked) continue;

            var q = quotaProber is not null
                ? await quotaProber(c, cancellationToken).ConfigureAwait(false)
                : (AntigravityQuotaService.GetCachedQuota(c.AccountKey) ?? c.PersistedQuota);
            if (q is null || q.IsForbidden || q.IsQuotaExhausted || (q.EffectivePrimaryRemainingPercent ?? 0) <= 0) continue;
            AntigravityQuotaService.UpdateCachedQuota(c.AccountKey, q);
            var (cp, bp) = (q.EffectivePrimaryRemainingPercent ?? 0, bestQ?.EffectivePrimaryRemainingPercent ?? -1);
            var (cw, bw) = (q.EffectiveNonClaudeWeeklyRemainingPercent ?? cp, bestQ?.EffectiveNonClaudeWeeklyRemainingPercent ?? bp);
            if (best is null
                || cp > bp
                || (Math.Abs(cp - bp) < 0.01 && cw > bw + 0.01)
                || (Math.Abs(cp - bp) < 0.01 && Math.Abs(cw - bw) < 0.01 && AntigravityStatusReport.TierRank(q.SubscriptionTier) > AntigravityStatusReport.TierRank(bestQ?.SubscriptionTier)))
            { best = c; bestQ = q; }
        }
        if (best is null || bestQ is null) return new(true, false, null, $"当前反重力账号额度受限（{activeQ.FormatDetailedSummary()}），本地缓存中未找到其他可用账号。", status);
        var sw = await ExecuteSwitchAsync(best.AccountKey, preferHotSwitch, restartRunningDesktop, false, settings, antigravityHomeOverride, appDataOverride, quotaProber is null, syncRealSystemProcesses, cancellationToken).ConfigureAwait(false);
        return sw.Success ? new(true, true, best.Email, $"原反重力账号额度受限。{sw.Message}", sw.UpdatedStatus with { ActiveQuota = bestQ }) : new(true, false, best.Email, $"自动切换反重力账号失败：{sw.Message}", sw.UpdatedStatus);
    }

    private static void ApplyToken(AntigravityAccountRecord t, AntigravityTokenResponse tok)
    {
        t.AccessToken = tok.AccessToken; t.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds; t.OAuthClientKey = tok.ClientKey;
        if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) t.RefreshToken = tok.RefreshToken;
        if (!string.IsNullOrWhiteSpace(tok.IdToken)) t.IdToken = tok.IdToken;
        if (!string.IsNullOrWhiteSpace(tok.GrantedScopes)) t.GrantedScopes = tok.GrantedScopes;
    }
}
