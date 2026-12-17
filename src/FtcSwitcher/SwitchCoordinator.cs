namespace FtcSwitcher;

internal sealed record SwitcherStatusReport(CodexConfigSnapshot Config, ChatGptAccountSummary Account, AccountQuotaSnapshot? ActiveQuota, IReadOnlyList<GatewayHealthSummary> Gateways, bool IsDesktopRunning, DateTime CheckedAtLocal)
{
    public GatewayHealthSummary? ActiveGatewayHealth =>
        Config.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(Config.ActiveProviderId)
            ? Gateways.FirstOrDefault(g => g.ProviderId.Equals(Config.ActiveProviderId, StringComparison.OrdinalIgnoreCase)) : null;

    public bool IsCurrentModeHealthy => Config.ActiveMode == CodexModeKind.CustomGateway
        ? (ActiveGatewayHealth?.IsHealthy ?? false)
        : (Account.IsLoggedIn && !Account.IsExpired && ActiveQuota?.IsQuotaExhausted != true && !(ActiveQuota?.EffectiveFiveHourRemainingPercent <= 10.0));

    public string BadgeShortText => Config.ActiveMode == CodexModeKind.CustomGateway ? $"API · {Config.ActiveProviderId}"
        : !Account.IsLoggedIn ? "账号 · 待登录" : ActiveQuota is not null ? $"ChatGPT · {ActiveQuota.FormatCompactBadgeSuffix()}" : "账号 · ChatGPT";

    public string TrayTooltipText
    {
        get
        {
            var mode = Config.ActiveMode == CodexModeKind.CustomGateway ? $"API ({Config.ActiveProviderId})" : ActiveQuota is not null ? $"ChatGPT ({ActiveQuota.FormatCompactBadgeSuffix()})" : "ChatGPT 账号";
            var raw = $"Codex：{mode}{(string.IsNullOrWhiteSpace(Config.ActiveModel) ? "" : $" · {Config.ActiveModel}")}";
            return raw.Length <= 63 ? raw : raw[..63];
        }
    }
}

internal sealed record SwitchExecutionResult(bool Success, string Message, bool NeedsChatGptBrowserLogin, bool DesktopRestarted, int StoppedCcSwitchCount, SwitcherStatusReport UpdatedStatus);
internal sealed record QuotaFailoverResult(bool Triggered, bool Switched, CodexModeKind? SwitchedToMode, string? TargetIdentifier, string Message, SwitcherStatusReport Status);

internal static class SwitchCoordinator
{
    public static async Task<SwitcherStatusReport> QueryStatusAsync(
        SwitcherSettings settings,
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        bool probeNetwork = true,
        bool probeQuotaLive = false,
        DateTime? minRolloutEventUtc = null,
        CancellationToken cancellationToken = default,
        bool isManualProbe = false)
    {
        var config = CodexConfigService.ReadSnapshot(codexHomeOverride, appDataOverride);
        settings.RememberModel(config.ActiveModeKey, config.ActiveModel);
        var account = CodexAuthVault.InspectAndSyncBackup(config.CodexHome, appDataOverride, null, settings);
        var minUtc = minRolloutEventUtc ?? settings.LastAccountOrModeSwitchUtc;
        var quota = CodexQuotaService.GetCachedQuota(account.SelectedAccountKey);

        if (config.ActiveMode == CodexModeKind.ChatGptAccount && account.IsLoggedIn)
        {
            // Passive-first: always read local session rollouts before considering any live app-server call.
            if (CodexQuotaService.TryReadLatestQuotaFromRollouts(config.CodexHome, minUtc) is { } ro)
                quota = CodexQuotaService.UpdateCachedQuota(account.SelectedAccountKey, ro);

            var acctKey = account.SelectedAccountKey ?? "active";
            bool localRolloutFresh = !isManualProbe
                && quota is not null
                && (QuotaRequestGuard.UtcNow - quota.SampledAtUtc) < TimeSpan.FromMinutes(QuotaRequestGuard.ClampAutoPollMinutes(settings.QuotaAutoPollIntervalMinutes));

            if (probeQuotaLive && !localRolloutFresh)
            {
                var decision = QuotaRequestGuard.EvaluateAccountProbe("codex", acctKey, isManualProbe, quota?.SampledAtUtc, false, null);
                if (decision.Allowed)
                {
                    using var serial = await QuotaRequestGuard.AcquireSerialSlotAsync(cancellationToken).ConfigureAwait(false);
                    QuotaRequestGuard.RecordProbeAttempt("codex", acctKey);
                    if (await CodexQuotaService.ProbeLiveQuotaAsync(config.CodexHome, cancellationToken).ConfigureAwait(false) is { } live)
                    {
                        quota = CodexQuotaService.UpdateCachedQuota(account.SelectedAccountKey, live);
                        QuotaRequestGuard.RecordProbeSuccess("codex", acctKey, settings);
                    }
                }
            }
        }
        else if (probeQuotaLive && isManualProbe && !string.IsNullOrWhiteSpace(account.SelectedAccountKey))
        {
            var decision = QuotaRequestGuard.EvaluateAccountProbe("codex", account.SelectedAccountKey, isManual: true, quota?.SampledAtUtc, false, null);
            if (decision.Allowed)
            {
                using var serial = await QuotaRequestGuard.AcquireSerialSlotAsync(cancellationToken).ConfigureAwait(false);
                QuotaRequestGuard.RecordProbeAttempt("codex", account.SelectedAccountKey);
                if (await CodexQuotaService.ProbeSavedVaultAccountQuotaAsync(account.SelectedAccountKey, appDataOverride, cancellationToken).ConfigureAwait(false) is { } vq)
                {
                    quota = vq;
                    QuotaRequestGuard.RecordProbeSuccess("codex", account.SelectedAccountKey, settings);
                }
            }
        }

        var prefId = config.ActiveProviderId ?? SelectDefaultGatewayId(config, settings);
        var gwTasks = config.CustomProviders.Select(p => CodexAuthVault.ProbeGatewayHealthAsync(p, probeNetwork && !string.IsNullOrWhiteSpace(prefId) && p.Id.Equals(prefId, StringComparison.OrdinalIgnoreCase), cancellationToken)).ToArray();
        var gateways = gwTasks.Length > 0 ? await Task.WhenAll(gwTasks).ConfigureAwait(false) : [];
        return new(config, account, quota, gateways, CodexDesktopController.IsCodexDesktopRunning(), DateTime.Now);
    }

    public static async Task<QuotaFailoverResult> CheckAndFailoverIfQuotaExhaustedAsync(SwitcherSettings settings, bool restartRunningDesktop, string? codexHomeOverride = null, string? appDataOverride = null, bool syncRealSystemProcesses = true, AccountQuotaSnapshot? preObservedQuota = null, Func<string, CancellationToken, Task<AccountQuotaSnapshot?>>? vaultAccountProber = null, Func<ModelProviderDefinition, CancellationToken, Task<GatewayHealthSummary>>? gatewayProber = null, CancellationToken cancellationToken = default)
    {
        var codexHome = CodexConfigService.ResolveCodexHome(codexHomeOverride);
        var snap = CodexConfigService.ReadSnapshot(codexHome, appDataOverride);
        if (snap.ActiveMode != CodexModeKind.ChatGptAccount) return new(false, false, null, null, "当前处于网关模式，无需检测账号额度。", await QueryStatusAsync(settings, codexHome, appDataOverride, false, cancellationToken: cancellationToken).ConfigureAwait(false));

        var acc = CodexAuthVault.InspectAndSyncBackup(codexHome, appDataOverride, false, settings);
        if (!acc.IsLoggedIn) return new(false, false, null, null, "当前尚未登录 ChatGPT 账号。", await QueryStatusAsync(settings, codexHome, appDataOverride, false, cancellationToken: cancellationToken).ConfigureAwait(false));

        var activeQ = preObservedQuota ?? CodexQuotaService.TryReadLatestQuotaFromRollouts(codexHome, settings.LastAccountOrModeSwitchUtc);
        if (activeQ is null && syncRealSystemProcesses && vaultAccountProber is null && CodexConfigService.FindCodexCliExecutable() is not null)
        {
            if (await CodexQuotaService.ProbeLiveQuotaAsync(codexHome, cancellationToken).ConfigureAwait(false) is { } lv)
                activeQ = lv;
        }
        if (activeQ is not null) activeQ = CodexQuotaService.UpdateCachedQuota(acc.SelectedAccountKey, activeQ);

        if (activeQ is null || !activeQ.IsQuotaExhausted)
        {
            var ok = await QueryStatusAsync(settings, codexHome, appDataOverride, false, false, settings.LastAccountOrModeSwitchUtc, cancellationToken).ConfigureAwait(false);
            if (activeQ is not null) ok = ok with { ActiveQuota = activeQ };
            return new(false, false, null, null, (activeQ?.EffectiveFiveHourRemainingPercent is > 0 || activeQ?.EffectiveWeeklyRemainingPercent is > 0) ? $"当前账号额度可用（{activeQ.FormatDetailedSummary()}）。" : "当前账号的 5h/周额度未知。", ok);
        }

        // Production default (vaultAccountProber == null) selects candidates from local cache only; no full-vault app-server scanning.
        var saved = acc.SavedAccounts ?? CodexAuthVault.ListSavedAccounts(acc.SelectedAccountKey, appDataOverride);
        SavedChatGptAccount? best = null; AccountQuotaSnapshot? bestQ = null;
        foreach (var c in saved)
        {
            if (c.IsExpired || (!string.IsNullOrWhiteSpace(acc.SelectedAccountKey) && c.AccountKey.Equals(acc.SelectedAccountKey, StringComparison.OrdinalIgnoreCase))) continue;
            var cq = vaultAccountProber is not null
                ? await vaultAccountProber(c.AccountKey, cancellationToken).ConfigureAwait(false)
                : CodexQuotaService.GetCachedQuota(c.AccountKey);
            if (cq is null || cq.IsQuotaExhausted || cq.EffectiveWeeklyRemainingPercent is <= 0) continue;
            var hasPositiveQuota = cq.EffectiveFiveHourRemainingPercent is > 0
                || (cq.EffectiveFiveHourRemainingPercent is null && cq.EffectiveWeeklyRemainingPercent is > 0);
            if (!hasPositiveQuota) continue;

            var cPrimary = Math.Min(cq.EffectiveFiveHourRemainingPercent ?? 100.0, cq.EffectiveWeeklyRemainingPercent ?? 100.0);
            var bPrimary = bestQ is null ? -1.0 : Math.Min(bestQ.EffectiveFiveHourRemainingPercent ?? 100.0, bestQ.EffectiveWeeklyRemainingPercent ?? 100.0);
            var cFh = cq.EffectiveFiveHourRemainingPercent ?? cPrimary;
            var bFh = bestQ?.EffectiveFiveHourRemainingPercent ?? bPrimary;
            var cWk = cq.EffectiveWeeklyRemainingPercent ?? cPrimary;
            var bWk = bestQ?.EffectiveWeeklyRemainingPercent ?? bPrimary;
            if (bestQ is null
                || cFh > bFh + 0.01
                || (Math.Abs(cFh - bFh) < 0.01 && cWk > bWk + 0.01))
            { best = c; bestQ = cq; }
        }

        if (best is not null && bestQ is not null && CodexAuthVault.TrySelectSavedAccount(best.AccountKey, codexHome, settings, appDataOverride, out _))
        {
            CodexQuotaService.UpdateCachedQuota(best.AccountKey, bestQ);
            var sw = await ExecuteSwitchAsync(CodexModeKind.ChatGptAccount, null, restartRunningDesktop, false, settings, codexHome, appDataOverride, false, false, true, syncRealSystemProcesses).ConfigureAwait(false);
            if (sw.Success) return new(true, true, CodexModeKind.ChatGptAccount, best.DisplayLabel, $"原账号额度受限，已自动切换到账号 {best.DisplayLabel}（{bestQ.FormatCompactBadgeSuffix()}）。", sw.UpdatedStatus with { ActiveQuota = bestQ });
        }

        if (snap.CustomProviders.Count > 0)
        {
            var gwProber = gatewayProber ?? ((p, ct) => CodexAuthVault.ProbeGatewayHealthAsync(p, true, ct));
            var ordered = snap.CustomProviders.OrderByDescending(p => p.Id.Equals(settings.PreferredGatewayProviderId, StringComparison.OrdinalIgnoreCase)).ToArray();
            ModelProviderDefinition? chosen = null;
            foreach (var p in ordered) if ((await gwProber(p, cancellationToken).ConfigureAwait(false)).IsHealthy) { chosen = p; break; }
            chosen ??= ordered.FirstOrDefault(p => CodexAuthVault.IsEnvironmentKeyPresent(p.EnvKey)) ?? ordered[0];
            var gsw = await ExecuteSwitchAsync(CodexModeKind.CustomGateway, chosen.Id, restartRunningDesktop, false, settings, codexHome, appDataOverride, false, false, true, syncRealSystemProcesses).ConfigureAwait(false);
            if (gsw.Success) return new(true, true, CodexModeKind.CustomGateway, chosen.Id, $"当前账号额度受限，未找到其他可用账号，已自动切换到自定义网关 {chosen.DisplayName} ({chosen.Id})。", gsw.UpdatedStatus);
        }

        return new(true, false, null, null, $"当前账号额度受限（{activeQ.FormatDetailedSummary()}），未找到其他有额度的账号或可用网关。", await QueryStatusAsync(settings, codexHome, appDataOverride, false, cancellationToken: cancellationToken).ConfigureAwait(false));
    }

    public static async Task<SwitchExecutionResult> ExecuteSwitchAsync(CodexModeKind targetMode, string? providerId, bool restartRunningDesktop, bool launchDesktopIfClosed, SwitcherSettings settings, string? codexHomeOverride = null, string? appDataOverride = null, bool validateWithCli = false, bool probeNetworkAfter = false, bool isolateGatewayBlocksInAccountMode = true, bool syncRealSystemProcesses = true)
    {
        var codexHome = CodexConfigService.ResolveCodexHome(codexHomeOverride);
        var isReal = string.IsNullOrWhiteSpace(codexHomeOverride) && syncRealSystemProcesses;
        int stoppedCc = targetMode == CodexModeKind.ChatGptAccount && isReal ? CodexDesktopController.StopCcSwitchProcesses() : 0;
        CodexAuthVault.InspectAndSyncBackup(codexHome, appDataOverride, null, settings);

        if (targetMode == CodexModeKind.CustomGateway && string.IsNullOrWhiteSpace(providerId))
        {
            providerId = SelectDefaultGatewayId(CodexConfigService.ReadSnapshot(codexHome, appDataOverride), settings);
            if (string.IsNullOrWhiteSpace(providerId))
                return new(false, "config.toml 中尚未配置任何 [model_providers.*] 自定义网关。", false, false, stoppedCc, await QueryStatusAsync(settings, codexHome, appDataOverride, probeNetworkAfter).ConfigureAwait(false));
        }

        var cfg = CodexConfigService.SwitchMode(targetMode, providerId, settings, codexHome, appDataOverride, validateWithCli, isolateGatewayBlocksInAccountMode);
        if (!cfg.Success) return new(false, cfg.Message, false, false, stoppedCc, await QueryStatusAsync(settings, codexHome, appDataOverride, probeNetworkAfter).ConfigureAwait(false));

        bool needsLogin = false, restarted = false;
        var notes = new List<string> { cfg.Message };
        if (stoppedCc > 0) notes.Add("已自动退出本地 CC Switch。");
        if (targetMode == CodexModeKind.ChatGptAccount) { needsLogin = CodexAuthVault.EnsureChatGptAuthReady(codexHome, appDataOverride, null, settings).NeedsBrowserLogin; if (needsLogin) notes.Add("请点「浏览器登录账号」完成首次授权。"); }
        else CodexAuthVault.ParkChatGptAuthForGatewayMode(codexHome, appDataOverride);

        var threadProv = targetMode == CodexModeKind.CustomGateway ? providerId! : "openai";
        if (restartRunningDesktop || launchDesktopIfClosed)
        {
            var o = await CodexDesktopController.RestartOrLaunchCodexDesktopAsync(launchDesktopIfClosed, isReal ? () => CodexDesktopController.SyncLocalThreadProviders(codexHome, threadProv) : null).ConfigureAwait(false);
            restarted = o.Launched; notes.Add(o.Message);
        }
        else if (isReal) CodexDesktopController.SyncLocalThreadProviders(codexHome, threadProv);

        var now = DateTime.UtcNow; settings.LastAccountOrModeSwitchUtc = now; settings.TrySave(appDataOverride);
        var upd = await QueryStatusAsync(settings, codexHome, appDataOverride, probeNetworkAfter, false, now).ConfigureAwait(false);
        return new(true, string.Join(" ", notes), needsLogin, restarted, stoppedCc, upd);
    }

    public static string? SelectDefaultGatewayId(CodexConfigSnapshot s, SwitcherSettings cfg) =>
        (!string.IsNullOrWhiteSpace(cfg.PreferredGatewayProviderId) ? s.CustomProviders.FirstOrDefault(p => p.Id.Equals(cfg.PreferredGatewayProviderId, StringComparison.OrdinalIgnoreCase))?.Id : null) ?? s.CustomProviders.FirstOrDefault()?.Id;
}
