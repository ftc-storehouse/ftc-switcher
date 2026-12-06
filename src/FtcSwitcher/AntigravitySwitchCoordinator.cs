using System.Text;

namespace FtcSwitcher;

internal sealed record AntigravityStatusReport(
    AntigravityAccountRecord? ActiveAccount,
    AntigravityQuotaSnapshot? ActiveQuota,
    IReadOnlyList<SavedAntigravityAccount> SavedAccounts,
    bool IsDesktopRunning,
    string ClientLabel,
    DateTime CheckedAtLocal)
{
    public bool IsHealthy =>
        ActiveAccount is not null
        && !ActiveAccount.IsForbidden
        && ActiveQuota?.IsForbidden != true
        && ActiveQuota?.IsQuotaExhausted != true
        && !(ActiveQuota?.EffectivePrimaryRemainingPercent <= 10.0);

    public string BadgeShortText =>
        ActiveAccount is null
            ? "反重力 · 待导入"
            : ActiveQuota is not null
                ? $"反重力 · {ActiveQuota.FormatCompactBadgeSuffix()}"
                : !string.IsNullOrWhiteSpace(ActiveAccount.SubscriptionTier)
                    ? $"反重力 · {ActiveAccount.SubscriptionTier}"
                    : "反重力 · 已登录";

    public string TrayTooltipText
    {
        get
        {
            var detail = ActiveAccount is null
                ? "未登录"
                : ActiveQuota is not null
                    ? $"{ActiveAccount.Email} ({ActiveQuota.FormatCompactBadgeSuffix()})"
                    : ActiveAccount.Email;
            var raw = $"反重力：{detail}";
            return raw.Length <= 63 ? raw : raw[..63];
        }
    }

    public SavedAntigravityAccount? GetBestStandbyAccount()
    {
        var activeKey = ActiveAccount?.AccountKey;
        return SavedAccounts
            .Where(a => !a.IsForbidden && !string.Equals(a.AccountKey, activeKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.CachedQuota?.EffectivePrimaryRemainingPercent ?? 50.0)
            .ThenByDescending(a => TierRank(a.SubscriptionTier))
            .FirstOrDefault();
    }

    internal static int TierRank(string? tier) => (tier?.ToUpperInvariant()) switch
    {
        "ULTRA" => 4,
        "PRO" => 3,
        "PLUS" => 2,
        "FREE" => 1,
        _ => 0
    };
}

internal sealed record AntigravitySwitchResult(
    bool Success,
    string Message,
    bool HotSwitched,
    bool DesktopRestarted,
    AntigravityStatusReport UpdatedStatus);

internal sealed record AntigravityBatchImportResult(
    int TotalCandidates,
    int ImportedCount,
    int FailedCount,
    string? LastError,
    IReadOnlyList<AntigravityAccountRecord> ImportedAccounts);

internal sealed record AntigravityFailoverResult(
    bool Triggered,
    bool Switched,
    string? TargetEmail,
    string Message,
    AntigravityStatusReport Status);

internal static class AntigravitySwitchCoordinator
{
    public static async Task<AntigravityStatusReport> QueryStatusAsync(
        SwitcherSettings settings,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        bool probeQuotaLive = false,
        bool checkRealProcesses = true,
        CancellationToken cancellationToken = default)
    {
        var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);

        // Passively align selected account with whatever is currently active in the local client (if in vault).
        var liveCred = AntigravityCredentialStore.ReadActiveClientCredential(env);
        AntigravityAccountRecord? matchedActive = null;
        if (liveCred is not null)
        {
            matchedActive = AntigravityVault.FindByRefreshToken(liveCred.RefreshToken, appDataOverride)
                ?? (!string.IsNullOrWhiteSpace(liveCred.Email)
                    ? AntigravityVault.FindByEmail(liveCred.Email, appDataOverride)
                    : null);
            if (matchedActive is not null
                && !string.Equals(settings.SelectedAntigravityAccountKey, matchedActive.AccountKey, StringComparison.OrdinalIgnoreCase))
            {
                settings.SelectedAntigravityAccountKey = matchedActive.AccountKey;
                settings.TrySave(appDataOverride);
            }
        }

        var selectedKey = settings.SelectedAntigravityAccountKey ?? matchedActive?.AccountKey;
        var activeRecord = !string.IsNullOrWhiteSpace(selectedKey)
            ? AntigravityVault.LoadAccount(selectedKey, appDataOverride)
            : AntigravityVault.LoadAllRecords(appDataOverride).FirstOrDefault();

        if (activeRecord is not null && string.IsNullOrWhiteSpace(settings.SelectedAntigravityAccountKey))
        {
            settings.SelectedAntigravityAccountKey = activeRecord.AccountKey;
            settings.TrySave(appDataOverride);
        }

        var activeQuota = activeRecord is not null
            ? AntigravityQuotaService.GetCachedQuota(activeRecord.AccountKey)
            : null;

        if (probeQuotaLive && activeRecord is not null)
        {
            var refreshed = await RefreshAccountTokenAndQuotaAsync(activeRecord, appDataOverride, cancellationToken)
                .ConfigureAwait(false);
            activeRecord = refreshed.Account;
            if (refreshed.Quota is not null)
            {
                activeQuota = refreshed.Quota;
            }
        }

        var saved = AntigravityVault.ListSavedAccounts(activeRecord?.AccountKey, appDataOverride);
        var running = checkRealProcesses && AntigravityDesktopController.IsAntigravityRunning();
        var clientLabel = checkRealProcesses ? AntigravityDesktopController.DetectClientLabel() : "反重力客户端";

        return new AntigravityStatusReport(
            activeRecord,
            activeQuota,
            saved,
            running,
            clientLabel,
            DateTime.Now);
    }

    public static async Task<(AntigravityAccountRecord Account, AntigravityQuotaSnapshot? Quota, string? Error)> RefreshAccountTokenAndQuotaAsync(
        AntigravityAccountRecord account,
        string? appDataOverride = null,
        CancellationToken cancellationToken = default)
    {
        var updated = account;
        if (!updated.IsAccessTokenFresh)
        {
            var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenAsync(
                updated.RefreshToken,
                updated.OAuthClientKey,
                cancellationToken,
                appDataOverride).ConfigureAwait(false);
            if (tok is null)
            {
                return (updated, AntigravityQuotaService.GetCachedQuota(updated.AccountKey), err);
            }

            updated.AccessToken = tok.AccessToken;
            updated.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds;
            updated.OAuthClientKey = tok.ClientKey;
            if (!string.IsNullOrWhiteSpace(tok.RefreshToken))
            {
                updated.RefreshToken = tok.RefreshToken;
            }

            if (!string.IsNullOrWhiteSpace(tok.IdToken))
            {
                updated.IdToken = tok.IdToken;
            }
        }

        if (string.IsNullOrWhiteSpace(updated.Email))
        {
            var userInfo = await AntigravityOAuthService.FetchUserInfoAsync(updated.AccessToken, cancellationToken)
                .ConfigureAwait(false);
            if (userInfo is not null)
            {
                updated.Email = userInfo.Email;
                updated.DisplayName ??= userInfo.DisplayName;
            }
        }

        var quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(
            updated.AccessToken,
            updated.ProjectId,
            updated.SubscriptionTier,
            cancellationToken).ConfigureAwait(false);

        if (quota is not null)
        {
            if (!string.IsNullOrWhiteSpace(quota.ProjectId))
            {
                updated.ProjectId = quota.ProjectId;
            }

            if (!string.IsNullOrWhiteSpace(quota.SubscriptionTier))
            {
                updated.SubscriptionTier = quota.SubscriptionTier;
            }

            updated.IsForbidden = quota.IsForbidden;
            updated.ForbiddenReason = quota.ForbiddenReason;
            AntigravityQuotaService.UpdateCachedQuota(updated.AccountKey, quota);
        }

        AntigravityVault.SaveAccount(updated, appDataOverride);
        return (updated, quota ?? AntigravityQuotaService.GetCachedQuota(updated.AccountKey), null);
    }

    public static async Task<AntigravityBatchImportResult> ImportCandidatesAsync(
        IReadOnlyList<AntigravityImportCandidate> candidates,
        string? defaultClientKey,
        SwitcherSettings settings,
        string? appDataOverride = null,
        bool fetchLiveTokenAndQuota = true,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var imported = new List<AntigravityAccountRecord>();
        var failed = 0;
        string? lastError = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cand = candidates[i];
            onProgress?.Invoke(i + 1, candidates.Count, $"正在导入第 {i + 1}/{candidates.Count} 个账号…");

            try
            {
                var clientKey = cand.OAuthClientKey ?? defaultClientKey ?? AntigravityOAuthService.StandardClientKey;
                var accessToken = cand.AccessToken ?? string.Empty;
                var expirySec = cand.ExpiryTimestampSeconds ?? 0;
                var idToken = cand.IdToken;
                var email = cand.Email ?? string.Empty;
                string? displayName = null;
                var projectId = cand.ProjectId;
                string? tier = null;
                var isForbidden = false;
                string? forbiddenReason = null;
                AntigravityQuotaSnapshot? quota = null;

                if (fetchLiveTokenAndQuota && AntigravityOAuthService.HasConfiguredClient(clientKey, appDataOverride))
                {
                    var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenAsync(
                        cand.RefreshToken,
                        clientKey,
                        cancellationToken,
                        appDataOverride).ConfigureAwait(false);
                    if (tok is null)
                    {
                        failed++;
                        lastError = err ?? "刷新令牌无效";
                        continue;
                    }

                    accessToken = tok.AccessToken;
                    expirySec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds;
                    clientKey = tok.ClientKey;
                    idToken ??= tok.IdToken;

                    var userInfo = await AntigravityOAuthService.FetchUserInfoAsync(accessToken, cancellationToken)
                        .ConfigureAwait(false);
                    if (userInfo is not null)
                    {
                        email = userInfo.Email;
                        displayName = userInfo.DisplayName;
                    }

                    quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(accessToken, projectId, null, cancellationToken)
                        .ConfigureAwait(false);
                    if (quota is not null)
                    {
                        projectId ??= quota.ProjectId;
                        tier = quota.SubscriptionTier;
                        isForbidden = quota.IsForbidden;
                        forbiddenReason = quota.ForbiddenReason;
                    }
                }
                else if (fetchLiveTokenAndQuota && !string.IsNullOrWhiteSpace(accessToken))
                {
                    quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(accessToken, projectId, null, cancellationToken)
                        .ConfigureAwait(false);
                    if (quota is not null)
                    {
                        projectId ??= quota.ProjectId;
                        tier = quota.SubscriptionTier;
                        isForbidden = quota.IsForbidden;
                        forbiddenReason = quota.ForbiddenReason;
                    }
                }

                if (string.IsNullOrWhiteSpace(email))
                {
                    email = $"antigravity-{AntigravityVault.ComputeAccountKey(null, cand.RefreshToken)[..8]}@imported.local";
                }

                var existing = AntigravityVault.FindByEmail(email, appDataOverride)
                    ?? AntigravityVault.FindByRefreshToken(cand.RefreshToken, appDataOverride);
                var accountKey = existing?.AccountKey ?? AntigravityVault.ComputeAccountKey(email, cand.RefreshToken);

                var record = new AntigravityAccountRecord
                {
                    AccountKey = accountKey,
                    Email = email,
                    DisplayName = displayName ?? existing?.DisplayName,
                    RefreshToken = cand.RefreshToken,
                    AccessToken = accessToken,
                    IdToken = idToken ?? existing?.IdToken,
                    ExpiryTimestampSeconds = expirySec > 0 ? expirySec : DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
                    ProjectId = projectId ?? existing?.ProjectId,
                    SubscriptionTier = tier ?? existing?.SubscriptionTier,
                    IsGcpTos = cand.IsGcpTos ?? AntigravityOAuthService.IsGcpEnterpriseClient(clientKey),
                    OAuthClientKey = clientKey,
                    IsForbidden = isForbidden,
                    ForbiddenReason = forbiddenReason,
                    AddedAtUtc = existing?.AddedAtUtc ?? DateTime.UtcNow,
                    LastUsedAtUtc = existing?.LastUsedAtUtc
                };

                AntigravityVault.SaveAccount(record, appDataOverride);
                if (quota is not null)
                {
                    AntigravityQuotaService.UpdateCachedQuota(record.AccountKey, quota);
                }

                imported.Add(record);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                lastError = ex.Message;
            }
        }

        if (imported.Count > 0 && string.IsNullOrWhiteSpace(settings.SelectedAntigravityAccountKey))
        {
            settings.SelectedAntigravityAccountKey = imported[0].AccountKey;
            settings.TrySave(appDataOverride);
        }

        return new AntigravityBatchImportResult(candidates.Count, imported.Count, failed, lastError, imported);
    }

    public static async Task<AntigravityBatchImportResult> ImportFromTextAsync(
        string rawInput,
        string? defaultClientKey,
        SwitcherSettings settings,
        string? appDataOverride = null,
        bool fetchLiveTokenAndQuota = true,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var candidates = AntigravityVault.ParseBatchTokenImportInput(rawInput);
        if (candidates.Count == 0)
        {
            return new AntigravityBatchImportResult(0, 0, 0, "未识别到有效的 refresh_token（需以 1// 开头）或账号 JSON。", []);
        }

        return await ImportCandidatesAsync(
            candidates,
            defaultClientKey,
            settings,
            appDataOverride,
            fetchLiveTokenAndQuota,
            onProgress,
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<AntigravityBatchImportResult> ImportFromLocalClientAsync(
        SwitcherSettings settings,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        bool fetchLiveTokenAndQuota = true,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);
        var candidates = AntigravityCredentialStore.ScanAllLocalCredentials(env);
        if (candidates.Count == 0)
        {
            return new AntigravityBatchImportResult(0, 0, 0, "未在本机反重力客户端或系统凭据库中检测到已登录账号。", []);
        }

        return await ImportCandidatesAsync(
            candidates,
            AntigravityOAuthService.StandardClientKey,
            settings,
            appDataOverride,
            fetchLiveTokenAndQuota,
            onProgress,
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<AntigravityBatchImportResult> ImportFromFileAsync(
        string filePath,
        SwitcherSettings settings,
        string? appDataOverride = null,
        bool fetchLiveTokenAndQuota = true,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new AntigravityBatchImportResult(0, 0, 0, "找不到指定的文件。", []);
        }

        if (filePath.EndsWith(".vscdb", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            var extracted = AntigravityCredentialStore.ExtractCredentialFromStateDb(filePath);
            if (extracted is null)
            {
                return new AntigravityBatchImportResult(0, 0, 0, "该数据库文件中未找到反重力 OAuth 登录凭据。", []);
            }

            return await ImportCandidatesAsync(
                [extracted],
                AntigravityOAuthService.StandardClientKey,
                settings,
                appDataOverride,
                fetchLiveTokenAndQuota,
                onProgress,
                cancellationToken).ConfigureAwait(false);
        }

        var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return await ImportFromTextAsync(
            content,
            AntigravityOAuthService.StandardClientKey,
            settings,
            appDataOverride,
            fetchLiveTokenAndQuota,
            onProgress,
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<(AntigravityAccountRecord? Account, string Message)> CompleteOAuthCodeImportAsync(
        string authCode,
        string redirectUri,
        string clientKey,
        SwitcherSettings settings,
        string? appDataOverride = null,
        CancellationToken cancellationToken = default)
    {
        var (token, err) = await AntigravityOAuthService.ExchangeAuthCodeAsync(
            authCode,
            redirectUri,
            clientKey,
            cancellationToken,
            appDataOverride).ConfigureAwait(false);
        if (token is null || string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            return (null, err ?? "OAuth 换取令牌失败。");
        }

        var userInfo = await AntigravityOAuthService.FetchUserInfoAsync(token.AccessToken, cancellationToken)
            .ConfigureAwait(false);
        var email = userInfo?.Email ?? $"antigravity-{AntigravityVault.ComputeAccountKey(null, token.RefreshToken)[..8]}@google.oauth";

        var quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(token.AccessToken, null, null, cancellationToken)
            .ConfigureAwait(false);

        var existing = AntigravityVault.FindByEmail(email, appDataOverride)
            ?? AntigravityVault.FindByRefreshToken(token.RefreshToken, appDataOverride);
        var key = existing?.AccountKey ?? AntigravityVault.ComputeAccountKey(email, token.RefreshToken);

        var record = new AntigravityAccountRecord
        {
            AccountKey = key,
            Email = email,
            DisplayName = userInfo?.DisplayName ?? existing?.DisplayName,
            RefreshToken = token.RefreshToken,
            AccessToken = token.AccessToken,
            IdToken = token.IdToken ?? existing?.IdToken,
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + token.ExpiresInSeconds,
            ProjectId = quota?.ProjectId ?? existing?.ProjectId,
            SubscriptionTier = quota?.SubscriptionTier ?? existing?.SubscriptionTier,
            IsGcpTos = AntigravityOAuthService.IsGcpEnterpriseClient(clientKey),
            OAuthClientKey = clientKey,
            IsForbidden = quota?.IsForbidden ?? false,
            ForbiddenReason = quota?.ForbiddenReason,
            AddedAtUtc = existing?.AddedAtUtc ?? DateTime.UtcNow,
            LastUsedAtUtc = existing?.LastUsedAtUtc
        };

        AntigravityVault.SaveAccount(record, appDataOverride);
        if (quota is not null)
        {
            AntigravityQuotaService.UpdateCachedQuota(record.AccountKey, quota);
        }

        settings.SelectedAntigravityAccountKey = record.AccountKey;
        settings.TrySave(appDataOverride);
        return (record, $"OAuth 授权成功：{record.DisplayLabel}");
    }

    public static async Task<AntigravitySwitchResult> ExecuteSwitchAsync(
        string accountKeyOrEmail,
        bool preferHotSwitch,
        bool restartRunningDesktop,
        bool launchDesktopIfClosed,
        SwitcherSettings settings,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        bool refreshTokenBeforeSwitch = true,
        bool syncRealSystemProcesses = true,
        CancellationToken cancellationToken = default)
    {
        var record = AntigravityVault.LoadAccount(accountKeyOrEmail, appDataOverride)
            ?? AntigravityVault.FindByEmail(accountKeyOrEmail, appDataOverride);

        if (record is null)
        {
            var cur = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                .ConfigureAwait(false);
            return new AntigravitySwitchResult(false, $"未在反重力保险箱中找到账号：{accountKeyOrEmail}", false, false, cur);
        }

        if (refreshTokenBeforeSwitch
            && !record.IsAccessTokenFresh
            && AntigravityOAuthService.HasConfiguredClient(record.OAuthClientKey, appDataOverride))
        {
            var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenAsync(
                record.RefreshToken,
                record.OAuthClientKey,
                cancellationToken,
                appDataOverride).ConfigureAwait(false);
            if (tok is null)
            {
                var failedStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                    .ConfigureAwait(false);
                return new AntigravitySwitchResult(false, $"刷新账号 {record.Email} 令牌失败：{err}", false, false, failedStatus);
            }

            record.AccessToken = tok.AccessToken;
            record.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds;
            record.OAuthClientKey = tok.ClientKey;
            if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) record.RefreshToken = tok.RefreshToken;
            if (!string.IsNullOrWhiteSpace(tok.IdToken)) record.IdToken = tok.IdToken;
        }

        record.LastUsedAtUtc = DateTime.UtcNow;
        AntigravityVault.SaveAccount(record, appDataOverride);

        var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);
        AntigravityCredentialApplyResult? lastApply = null;

        void ApplyAction()
        {
            lastApply = AntigravityCredentialStore.ApplyAccountCredentials(record, env);
        }

        bool hotSwitched = false;
        bool restarted = false;
        string desktopMsg;

        if (syncRealSystemProcesses && string.IsNullOrWhiteSpace(antigravityHomeOverride))
        {
            var outcome = await AntigravityDesktopController.ApplyAndRefreshClientAsync(
                preferHotSwitch: preferHotSwitch,
                restartWhenRunning: restartRunningDesktop,
                launchWhenNotRunning: launchDesktopIfClosed,
                applyCredentialsAction: ApplyAction).ConfigureAwait(false);
            hotSwitched = outcome.HotSwitched;
            restarted = outcome.Restarted;
            desktopMsg = outcome.Message;
            if (!outcome.Success && lastApply?.Success != true)
            {
                var failStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                    .ConfigureAwait(false);
                return new AntigravitySwitchResult(false, outcome.Message, false, false, failStatus);
            }
        }
        else
        {
            ApplyAction();
            desktopMsg = lastApply?.Message ?? "已写入反重力凭据。";
        }

        if (lastApply is { Success: false })
        {
            var failStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                .ConfigureAwait(false);
            return new AntigravitySwitchResult(false, lastApply.Message, false, false, failStatus);
        }

        settings.SelectedAntigravityAccountKey = record.AccountKey;
        settings.LastAntigravitySwitchUtc = DateTime.UtcNow;
        settings.TrySave(appDataOverride);

        var updatedStatus = await QueryStatusAsync(
            settings,
            antigravityHomeOverride,
            appDataOverride,
            probeQuotaLive: false,
            checkRealProcesses: syncRealSystemProcesses,
            cancellationToken).ConfigureAwait(false);

        return new AntigravitySwitchResult(
            Success: true,
            Message: $"已切换到反重力账号 {record.DisplayLabel}。{desktopMsg}",
            HotSwitched: hotSwitched,
            DesktopRestarted: restarted,
            UpdatedStatus: updatedStatus);
    }

    public static async Task<AntigravityFailoverResult> CheckAndFailoverIfQuotaExhaustedAsync(
        SwitcherSettings settings,
        bool preferHotSwitch,
        bool restartRunningDesktop,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        bool syncRealSystemProcesses = true,
        AntigravityQuotaSnapshot? preObservedQuota = null,
        Func<AntigravityAccountRecord, CancellationToken, Task<AntigravityQuotaSnapshot?>>? quotaProber = null,
        CancellationToken cancellationToken = default)
    {
        var status = await QueryStatusAsync(
            settings,
            antigravityHomeOverride,
            appDataOverride,
            probeQuotaLive: false,
            checkRealProcesses: syncRealSystemProcesses,
            cancellationToken).ConfigureAwait(false);

        if (status.ActiveAccount is null)
        {
            return new AntigravityFailoverResult(false, false, null, "当前尚未导入反重力账号。", status);
        }

        var prober = quotaProber ?? (async (acc, ct) =>
        {
            var res = await RefreshAccountTokenAndQuotaAsync(acc, appDataOverride, ct).ConfigureAwait(false);
            return res.Quota;
        });

        var activeQuota = preObservedQuota
            ?? await prober(status.ActiveAccount, cancellationToken).ConfigureAwait(false);
        if (activeQuota is not null)
        {
            AntigravityQuotaService.UpdateCachedQuota(status.ActiveAccount.AccountKey, activeQuota);
            status = status with { ActiveQuota = activeQuota };
        }

        if (activeQuota is null || !activeQuota.IsQuotaExhausted)
        {
            var msg = activeQuota is not null
                ? $"当前反重力账号额度正常（{activeQuota.FormatDetailedSummary()}）。"
                : "当前反重力账号额度未知。";
            return new AntigravityFailoverResult(false, false, null, msg, status);
        }

        var allRecords = AntigravityVault.LoadAllRecords(appDataOverride);
        AntigravityAccountRecord? best = null;
        AntigravityQuotaSnapshot? bestQuota = null;

        foreach (var cand in allRecords)
        {
            if (cand.AccountKey.Equals(status.ActiveAccount.AccountKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var q = await prober(cand, cancellationToken).ConfigureAwait(false);
            if (q is null || q.IsForbidden || q.IsQuotaExhausted)
            {
                continue;
            }

            var candPct = q.EffectivePrimaryRemainingPercent ?? 0;
            if (candPct <= 0)
            {
                continue;
            }

            AntigravityQuotaService.UpdateCachedQuota(cand.AccountKey, q);
            var bestPct = bestQuota?.EffectivePrimaryRemainingPercent ?? -1;
            if (best is null
                || candPct > bestPct
                || (Math.Abs(candPct - bestPct) < 0.01
                    && AntigravityStatusReport.TierRank(q.SubscriptionTier) > AntigravityStatusReport.TierRank(bestQuota?.SubscriptionTier)))
            {
                best = cand;
                bestQuota = q;
            }
        }

        if (best is null || bestQuota is null)
        {
            return new AntigravityFailoverResult(
                Triggered: true,
                Switched: false,
                TargetEmail: null,
                Message: $"当前反重力账号额度受限（{activeQuota.FormatDetailedSummary()}），未找到其他可用账号。",
                Status: status);
        }

        var sw = await ExecuteSwitchAsync(
            best.AccountKey,
            preferHotSwitch: preferHotSwitch,
            restartRunningDesktop: restartRunningDesktop,
            launchDesktopIfClosed: false,
            settings: settings,
            antigravityHomeOverride: antigravityHomeOverride,
            appDataOverride: appDataOverride,
            refreshTokenBeforeSwitch: quotaProber is null,
            syncRealSystemProcesses: syncRealSystemProcesses,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (sw.Success)
        {
            var msg = $"原反重力账号额度受限，已自动切换到 {best.DisplayLabel}（{bestQuota.FormatCompactBadgeSuffix()}）。";
            return new AntigravityFailoverResult(true, true, best.Email, msg, sw.UpdatedStatus with { ActiveQuota = bestQuota });
        }

        return new AntigravityFailoverResult(true, false, best.Email, $"自动切换反重力账号失败：{sw.Message}", sw.UpdatedStatus);
    }
}
