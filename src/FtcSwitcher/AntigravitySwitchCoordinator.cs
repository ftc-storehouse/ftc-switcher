using System.Text;

namespace FtcSwitcher;

internal sealed record AntigravityStatusReport(
    AntigravityAccountRecord? ActiveAccount,
    AntigravityQuotaSnapshot? ActiveQuota,
    IReadOnlyList<SavedAntigravityAccount> SavedAccounts,
    bool IsDesktopRunning,
    string ClientLabel,
    DateTime CheckedAtLocal,
    bool HasUsableLocalCredential = false)
{
    public bool HasSavedRefreshToken => !string.IsNullOrWhiteSpace(ActiveAccount?.RefreshToken);

    public bool CanSwitchToSavedAccount =>
        !HasUsableLocalCredential && HasSavedRefreshToken && ActiveAccount?.HasUsableAccessTokenNow == true;

    public string SavedCredentialLabel => CanSwitchToSavedAccount ? "已导入" : HasSavedRefreshToken ? "待刷新" : "待授权";

    public bool IsHealthy =>
        ActiveAccount is not null
        && HasUsableLocalCredential
        && !ActiveAccount.IsForbidden
        && ActiveQuota?.IsForbidden != true
        && ActiveQuota?.IsQuotaExhausted != true
        && !(ActiveQuota?.EffectivePrimaryRemainingPercent <= 10.0);

    public string BadgeShortText =>
        ActiveAccount is null
            ? "反重力 · 待导入"
            : !HasUsableLocalCredential
                ? $"反重力 · {SavedCredentialLabel}"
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
                ? "待导入"
                : !HasUsableLocalCredential
                    ? SavedCredentialLabel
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
    // Match Cockpit's ANTIGRAVITY_SWITCH_GATE: prevent concurrent competing credential writes.
    private static readonly SemaphoreSlim SwitchGate = new(1, 1);

    public static async Task<AntigravityStatusReport> QueryStatusAsync(
        SwitcherSettings settings,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        bool probeQuotaLive = false,
        bool checkRealProcesses = true,
        CancellationToken cancellationToken = default)
    {
        var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);

        // Inspect active local Antigravity credential (Windows Credential Manager -> jetski-standalone fallback -> state.vscdb).
        var liveCred = AntigravityCredentialStore.ReadActiveClientCredential(env);
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var liveHasRefreshToken = !string.IsNullOrWhiteSpace(liveCred?.RefreshToken);
        var liveHasAccessToken = !string.IsNullOrWhiteSpace(liveCred?.AccessToken);
        var liveAccessTokenFresh = liveHasAccessToken && (liveCred?.ExpiryTimestampSeconds ?? 0) > nowUnix;

        AntigravityAccountRecord? matchedActive = null;
        if (liveCred is not null && liveHasRefreshToken)
        {
            matchedActive = AntigravityVault.FindByRefreshToken(liveCred.RefreshToken, appDataOverride)
                ?? (!string.IsNullOrWhiteSpace(liveCred.Email)
                    ? AntigravityVault.FindByEmail(liveCred.Email, appDataOverride)
                    : null);

            if (matchedActive is null && !string.IsNullOrWhiteSpace(liveCred.Email) && liveHasAccessToken)
            {
                matchedActive = new AntigravityAccountRecord
                {
                    Email = liveCred.Email,
                    RefreshToken = liveCred.RefreshToken,
                    AccessToken = liveCred.AccessToken!,
                    ExpiryTimestampSeconds = liveCred.ExpiryTimestampSeconds ?? 0,
                    IdToken = liveCred.IdToken,
                    ProjectId = AntigravityVault.NormalizeProjectId(liveCred.ProjectId),
                    IsGcpTos = liveCred.IsGcpTos ?? false,
                    OAuthClientKey = liveCred.OAuthClientKey ?? AntigravityOAuthService.StandardClientKey
                };
                AntigravityVault.SaveAccount(matchedActive, appDataOverride);
            }
            else if (matchedActive is not null)
            {
                var changed = false;
                var normalizedStoredProj = AntigravityVault.NormalizeProjectId(matchedActive.ProjectId);
                if (!string.Equals(matchedActive.ProjectId, normalizedStoredProj, StringComparison.Ordinal))
                {
                    matchedActive.ProjectId = normalizedStoredProj;
                    changed = true;
                }

                // Sync rotated refresh_token from live native client into vault (only when live cred carries a real access token).
                if (liveHasAccessToken && !string.Equals(matchedActive.RefreshToken, liveCred.RefreshToken, StringComparison.Ordinal))
                {
                    matchedActive.RefreshToken = liveCred.RefreshToken;
                    matchedActive.IdToken = liveCred.IdToken ?? matchedActive.IdToken;
                    changed = true;
                }

                // Sync fresher access_token from live client into vault without ever overwriting a newer vault access_token.
                var liveExp = liveCred.ExpiryTimestampSeconds ?? 0;
                if (liveHasAccessToken && (string.IsNullOrWhiteSpace(matchedActive.AccessToken) || liveExp > matchedActive.ExpiryTimestampSeconds))
                {
                    matchedActive.AccessToken = liveCred.AccessToken!;
                    matchedActive.ExpiryTimestampSeconds = liveExp;
                    changed = true;
                }

                var liveProj = AntigravityVault.NormalizeProjectId(liveCred.ProjectId);
                if (liveProj is not null && string.IsNullOrWhiteSpace(matchedActive.ProjectId))
                {
                    matchedActive.ProjectId = liveProj;
                    changed = true;
                }

                if (changed)
                {
                    AntigravityVault.SaveAccount(matchedActive, appDataOverride);
                }
            }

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

        // A live client session whose 1-hour access_token expired while idle is STILL logged in
        // (Antigravity language_server refreshes it via refresh_token on demand). Only treat as
        // missing authorization when there is no matching live credential on disk.
        var matchesLiveClient = activeRecord is not null
            && matchedActive is not null
            && string.Equals(activeRecord.AccountKey, matchedActive.AccountKey, StringComparison.OrdinalIgnoreCase);
        var hasUsableLocalCredential = matchesLiveClient
            && (liveAccessTokenFresh
                || activeRecord!.HasUsableAccessTokenNow
                || (liveHasAccessToken && liveHasRefreshToken));

        return new AntigravityStatusReport(
            activeRecord,
            activeQuota,
            saved,
            running,
            clientLabel,
            DateTime.Now,
            hasUsableLocalCredential);
    }

    public static async Task<(AntigravityAccountRecord Account, AntigravityQuotaSnapshot? Quota, string? Error)> RefreshAccountTokenAndQuotaAsync(
        AntigravityAccountRecord account,
        string? appDataOverride = null,
        CancellationToken cancellationToken = default)
    {
        var updated = account;
        updated.ProjectId = AntigravityVault.NormalizeProjectId(updated.ProjectId);

        if (!updated.IsAccessTokenFresh)
        {
            var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenAsync(
                updated.RefreshToken,
                updated.OAuthClientKey,
                cancellationToken,
                appDataOverride).ConfigureAwait(false);
            if (tok is null)
            {
                if (!AntigravityOAuthService.CanReuseAccessTokenOnRefreshError(
                    updated.AccessToken,
                    updated.ExpiryTimestampSeconds,
                    err))
                {
                    return (updated, AntigravityQuotaService.GetCachedQuota(updated.AccountKey), err);
                }
            }
            else
            {
                ApplyRefreshedToken(updated, tok);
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
            cancellationToken,
            updated.IsGcpTosProbed ? updated.IsGcpTos : null).ConfigureAwait(false);

        if (quota is not null)
        {
            var normalizedProj = AntigravityVault.NormalizeProjectId(quota.ProjectId);
            if (normalizedProj is not null)
            {
                updated.ProjectId = normalizedProj;
            }

            if (!string.IsNullOrWhiteSpace(quota.SubscriptionTier))
            {
                updated.SubscriptionTier = quota.SubscriptionTier;
            }

            if (quota.IsGcpTos.HasValue)
            {
                updated.IsGcpTos = quota.IsGcpTos.Value;
                updated.IsGcpTosProbed = true;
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
            var hintWho = string.IsNullOrWhiteSpace(cand.Email) ? $"第 {i + 1}/{candidates.Count} 个账号" : cand.Email;
            onProgress?.Invoke(i + 1, candidates.Count, $"正在导入 {hintWho} ({i + 1}/{candidates.Count})…");

            try
            {
                var clientKey = cand.OAuthClientKey ?? defaultClientKey ?? AntigravityOAuthService.StandardClientKey;
                var refreshToken = cand.RefreshToken.Trim();
                var accessToken = cand.AccessToken ?? string.Empty;
                var expirySec = cand.ExpiryTimestampSeconds ?? 0;
                var idToken = cand.IdToken;
                var grantedScopes = cand.GrantedScopes;
                var email = cand.Email ?? string.Empty;
                var displayName = cand.DisplayName;
                var projectId = AntigravityVault.NormalizeProjectId(cand.ProjectId);
                var tier = cand.SubscriptionTier;
                bool? probedGcpTos = cand.IsGcpTos;
                var isGcpTosProbed = cand.IsGcpTos.HasValue;
                var isForbidden = false;
                string? forbiddenReason = null;
                AntigravityQuotaSnapshot? quota = null;

                if (fetchLiveTokenAndQuota && AntigravityOAuthService.HasConfiguredClient(clientKey, appDataOverride))
                {
                    // Match Cockpit import.rs: always exchange refresh_token -> fresh access_token + userinfo + metadata.
                    var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenAsync(
                        refreshToken,
                        clientKey,
                        cancellationToken,
                        appDataOverride).ConfigureAwait(false);
                    if (tok is null)
                    {
                        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        var canFallbackLocalToken = !string.IsNullOrWhiteSpace(accessToken)
                            && expirySec > nowUnix + 30
                            && AntigravityOAuthService.CanReuseAccessTokenOnRefreshError(accessToken, expirySec, err);
                        if (!canFallbackLocalToken)
                        {
                            failed++;
                            lastError = err ?? "刷新令牌无效";
                            continue;
                        }
                    }
                    else
                    {
                        accessToken = tok.AccessToken;
                        expirySec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds;
                        clientKey = tok.ClientKey;
                        if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) refreshToken = tok.RefreshToken;
                        if (!string.IsNullOrWhiteSpace(tok.IdToken)) idToken = tok.IdToken;
                        if (!string.IsNullOrWhiteSpace(tok.GrantedScopes)) grantedScopes = tok.GrantedScopes;
                    }

                    var userInfo = await AntigravityOAuthService.FetchUserInfoAsync(accessToken, cancellationToken)
                        .ConfigureAwait(false);
                    if (userInfo is not null)
                    {
                        email = userInfo.Email;
                        displayName = userInfo.DisplayName;
                    }

                    quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(
                        accessToken,
                        projectId,
                        null,
                        cancellationToken,
                        probedGcpTos).ConfigureAwait(false);
                    if (quota is not null)
                    {
                        projectId = AntigravityVault.NormalizeProjectId(quota.ProjectId) ?? projectId;
                        tier = quota.SubscriptionTier;
                        if (quota.IsGcpTos.HasValue)
                        {
                            probedGcpTos = quota.IsGcpTos.Value;
                            isGcpTosProbed = true;
                        }

                        isForbidden = quota.IsForbidden;
                        forbiddenReason = quota.ForbiddenReason;
                    }
                }
                else if (fetchLiveTokenAndQuota && !string.IsNullOrWhiteSpace(accessToken))
                {
                    quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(
                        accessToken,
                        projectId,
                        null,
                        cancellationToken,
                        probedGcpTos).ConfigureAwait(false);
                    if (quota is not null)
                    {
                        projectId = AntigravityVault.NormalizeProjectId(quota.ProjectId) ?? projectId;
                        tier = quota.SubscriptionTier;
                        if (quota.IsGcpTos.HasValue)
                        {
                            probedGcpTos = quota.IsGcpTos.Value;
                            isGcpTosProbed = true;
                        }

                        isForbidden = quota.IsForbidden;
                        forbiddenReason = quota.ForbiddenReason;
                    }
                }

                if (string.IsNullOrWhiteSpace(email))
                {
                    email = $"antigravity-{AntigravityVault.ComputeAccountKey(null, refreshToken)[..8]}@imported.local";
                }

                var existing = AntigravityVault.FindByEmail(email, appDataOverride)
                    ?? AntigravityVault.FindByRefreshToken(refreshToken, appDataOverride);
                var accountKey = existing?.AccountKey ?? AntigravityVault.ComputeAccountKey(email, refreshToken);

                var record = new AntigravityAccountRecord
                {
                    AccountKey = accountKey,
                    Email = email,
                    DisplayName = displayName ?? existing?.DisplayName,
                    RefreshToken = refreshToken,
                    AccessToken = accessToken,
                    IdToken = idToken ?? existing?.IdToken,
                    ExpiryTimestampSeconds = expirySec > 0 ? expirySec : DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
                    ProjectId = AntigravityVault.NormalizeProjectId(projectId ?? existing?.ProjectId),
                    SubscriptionTier = tier ?? existing?.SubscriptionTier,
                    IsGcpTos = probedGcpTos ?? existing?.IsGcpTos ?? AntigravityOAuthService.IsGcpEnterpriseClient(clientKey),
                    IsGcpTosProbed = isGcpTosProbed || (existing?.IsGcpTosProbed ?? false),
                    OAuthClientKey = clientKey,
                    GrantedScopes = grantedScopes ?? existing?.GrantedScopes,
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

        // Support encrypted or plain Cockpit Tools JSON files picked directly via file dialog.
        if (CockpitToolsImporter.TryExtractAntigravityFromSingleFile(filePath, out var cockpitCandidates, out _))
        {
            return await ImportCandidatesAsync(
                cockpitCandidates,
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

        var quota = await AntigravityQuotaService.ProbeLiveQuotaAsync(
            token.AccessToken,
            null,
            null,
            cancellationToken).ConfigureAwait(false);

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
            ProjectId = AntigravityVault.NormalizeProjectId(quota?.ProjectId ?? existing?.ProjectId),
            SubscriptionTier = quota?.SubscriptionTier ?? existing?.SubscriptionTier,
            IsGcpTos = quota?.IsGcpTos ?? AntigravityOAuthService.IsGcpEnterpriseClient(clientKey),
            IsGcpTosProbed = quota?.IsGcpTos.HasValue == true || (existing?.IsGcpTosProbed ?? false),
            OAuthClientKey = token.ClientKey,
            GrantedScopes = token.GrantedScopes ?? existing?.GrantedScopes,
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

    /// <summary>
    /// Cockpit-style pre-switch preparation (`prepare_account_for_injection`):
    /// refreshes access_token (with 15-min skew and transient-error reuse), probes missing
    /// `project_id` / `is_gcp_tos` / tier metadata from loadCodeAssist, and persists to vault
    /// BEFORE closing the running client or modifying any local credentials.
    /// </summary>
    internal static async Task<(bool Ok, AntigravityAccountRecord Record, string? Error)> PrepareAccountForSwitchAsync(
        AntigravityAccountRecord record,
        string? appDataOverride,
        bool refreshTokenBeforeSwitch,
        CancellationToken cancellationToken)
    {
        var changed = false;
        var normalizedProj = AntigravityVault.NormalizeProjectId(record.ProjectId);
        if (!string.Equals(record.ProjectId, normalizedProj, StringComparison.Ordinal))
        {
            record.ProjectId = normalizedProj;
            changed = true;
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
                if (!AntigravityOAuthService.CanReuseAccessTokenOnRefreshError(
                    record.AccessToken,
                    record.ExpiryTimestampSeconds,
                    err))
                {
                    var hint = err is not null && err.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase)
                        ? "（授权已失效，请通过 OAuth 重新授权该账号）"
                        : string.Empty;
                    return (false, record, $"刷新账号 {record.Email} 令牌失败：{err}{hint}");
                }
            }
            else
            {
                ApplyRefreshedToken(record, tok);
                changed = true;
            }
        }

        // Probe missing GCP ToS / ProjectId / SubscriptionTier metadata while token is fresh (best effort).
        var needsMetadataProbe = refreshTokenBeforeSwitch
            && record.HasUsableAccessTokenNow
            && (!record.IsGcpTosProbed
                || (record.IsGcpTos && string.IsNullOrWhiteSpace(record.ProjectId))
                || string.IsNullOrWhiteSpace(record.SubscriptionTier));
        if (needsMetadataProbe)
        {
            var meta = await AntigravityQuotaService.FetchProjectMetadataAsync(
                record.AccessToken,
                record.ProjectId,
                record.IsGcpTos,
                cancellationToken).ConfigureAwait(false);
            var validProj = AntigravityVault.NormalizeProjectId(meta.ProjectId);
            if (validProj is not null && !string.Equals(record.ProjectId, validProj, StringComparison.Ordinal))
            {
                record.ProjectId = validProj;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(meta.SubscriptionTier)
                && !string.Equals(record.SubscriptionTier, meta.SubscriptionTier, StringComparison.OrdinalIgnoreCase))
            {
                record.SubscriptionTier = meta.SubscriptionTier;
                changed = true;
            }

            if (meta.IsGcpTos.HasValue)
            {
                if (record.IsGcpTos != meta.IsGcpTos.Value || !record.IsGcpTosProbed)
                {
                    record.IsGcpTos = meta.IsGcpTos.Value;
                    record.IsGcpTosProbed = true;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            AntigravityVault.SaveAccount(record, appDataOverride);
        }

        return (true, record, null);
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
        if (!await SwitchGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            var busyStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                .ConfigureAwait(false);
            return new AntigravitySwitchResult(false, "反重力切号正在进行中，请稍候…", false, false, busyStatus);
        }

        try
        {
            var record = AntigravityVault.LoadAccount(accountKeyOrEmail, appDataOverride)
                ?? AntigravityVault.FindByEmail(accountKeyOrEmail, appDataOverride);

            if (record is null)
            {
                var cur = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                    .ConfigureAwait(false);
                return new AntigravitySwitchResult(false, $"未在反重力保险箱中找到账号：{accountKeyOrEmail}", false, false, cur);
            }

            // Step 1: Prepare account (refresh access_token + probe project/ToS metadata) BEFORE closing client.
            var (prepOk, preparedRecord, prepError) = await PrepareAccountForSwitchAsync(
                record,
                appDataOverride,
                refreshTokenBeforeSwitch,
                cancellationToken).ConfigureAwait(false);
            record = preparedRecord;
            if (!prepOk)
            {
                var failedStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                    .ConfigureAwait(false);
                return new AntigravitySwitchResult(false, prepError ?? $"准备账号 {record.Email} 失败。", false, false, failedStatus);
            }

            var env = new AntigravityEnvironmentPaths(antigravityHomeOverride);
            // A refresh-only import is useful for offline fixtures, but cannot establish a live desktop session.
            if (!record.HasUsableAccessTokenNow && (env.UseRealWindowsKeyring || refreshTokenBeforeSwitch))
            {
                var status = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride,
                    probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken).ConfigureAwait(false);
                return new AntigravitySwitchResult(false,
                    string.IsNullOrWhiteSpace(record.RefreshToken)
                        ? "目标账号缺少授权凭据，请先登录。"
                        : "目标账号的访问令牌已过期或缺失。若来自 Cockpit Tools，请在 Cockpit 中刷新该账号后重新导入。",
                    false, false, status);
            }

            AntigravityCredentialApplyResult? lastApply = null;

            bool ApplyAction()
            {
                lastApply = AntigravityCredentialStore.ApplyAccountCredentials(record, env);
                return lastApply.Success;
            }

            bool hotSwitched = false;
            bool restarted = false;
            string desktopMsg;
            string? launchFailureMsg = null;

            // Step 2: Close running default client -> write credentials -> relaunch (matching Cockpit).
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
                if (!outcome.Success)
                {
                    if (!outcome.CredentialsApplied || lastApply?.Success != true)
                    {
                        var failStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                            .ConfigureAwait(false);
                        return new AntigravitySwitchResult(false, lastApply?.Message ?? outcome.Message, false, restarted, failStatus);
                    }

                    // Credentials succeeded; only relaunch failed -> still commit switched identity (matching Cockpit account_desktop_switch.rs).
                    launchFailureMsg = outcome.Message;
                }
            }
            else
            {
                ApplyAction();
                desktopMsg = lastApply?.Message ?? "已写入反重力凭据。";
            }

            if (lastApply?.Success != true)
            {
                var failStatus = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride, probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken)
                    .ConfigureAwait(false);
                return new AntigravitySwitchResult(false, lastApply?.Message ?? "未写入反重力账号凭据。", false, false, failStatus);
            }

            // Step 3: Verify written credential matches target account.
            var appliedCredential = AntigravityCredentialStore.ReadActiveClientCredential(env);
            if (!string.Equals(appliedCredential?.RefreshToken, record.RefreshToken, StringComparison.Ordinal)
                || (record.HasUsableAccessTokenNow
                    && !string.Equals(appliedCredential?.AccessToken, record.AccessToken, StringComparison.Ordinal)))
            {
                var status = await QueryStatusAsync(settings, antigravityHomeOverride, appDataOverride,
                    probeQuotaLive: false, checkRealProcesses: syncRealSystemProcesses, cancellationToken).ConfigureAwait(false);
                return new AntigravitySwitchResult(false, "无法核对写入的目标账号凭据，请检查系统凭据库或回退文件权限。",
                    hotSwitched, restarted, status);
            }

            // Step 4: Commit switched account state AFTER real credentials are verified.
            record.LastUsedAtUtc = DateTime.UtcNow;
            AntigravityVault.SaveAccount(record, appDataOverride);
            settings.SelectedAntigravityAccountKey = record.AccountKey;
            settings.LastAntigravitySwitchUtc = record.LastUsedAtUtc;
            settings.TrySave(appDataOverride);

            var updatedStatus = await QueryStatusAsync(
                settings,
                antigravityHomeOverride,
                appDataOverride,
                probeQuotaLive: false,
                checkRealProcesses: syncRealSystemProcesses,
                cancellationToken).ConfigureAwait(false);

            if (launchFailureMsg is not null)
            {
                return new AntigravitySwitchResult(
                    Success: false,
                    Message: launchFailureMsg,
                    HotSwitched: hotSwitched,
                    DesktopRestarted: false,
                    UpdatedStatus: updatedStatus);
            }

            var scopeWarn = record.LacksAiCodeScope
                ? "（提示：该账号缺少 aicode 权限，如客户端自动登出请使用 OAuth 重新授权）"
                : string.Empty;

            return new AntigravitySwitchResult(
                Success: true,
                Message: $"已切换到反重力账号 {record.DisplayLabel}。{desktopMsg}{scopeWarn}",
                HotSwitched: hotSwitched,
                DesktopRestarted: restarted,
                UpdatedStatus: updatedStatus);
        }
        finally
        {
            SwitchGate.Release();
        }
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
            var msg = $"原反重力账号额度受限。{sw.Message}";
            return new AntigravityFailoverResult(true, true, best.Email, msg, sw.UpdatedStatus with { ActiveQuota = bestQuota });
        }

        return new AntigravityFailoverResult(true, false, best.Email, $"自动切换反重力账号失败：{sw.Message}", sw.UpdatedStatus);
    }

    private static void ApplyRefreshedToken(AntigravityAccountRecord target, AntigravityTokenResponse token)
    {
        target.AccessToken = token.AccessToken;
        target.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + token.ExpiresInSeconds;
        target.OAuthClientKey = token.ClientKey;
        if (!string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            target.RefreshToken = token.RefreshToken;
        }

        if (!string.IsNullOrWhiteSpace(token.IdToken))
        {
            target.IdToken = token.IdToken;
        }

        if (!string.IsNullOrWhiteSpace(token.GrantedScopes))
        {
            target.GrantedScopes = token.GrantedScopes;
        }
    }
}
