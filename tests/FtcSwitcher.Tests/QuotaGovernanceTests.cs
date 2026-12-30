using System.Net;
using System.Net.Http;
using System.Text;

namespace FtcSwitcher.Tests;

internal static class QuotaGovernanceTests
{
    public static void RunComplianceThrottlingAndGuardTest()
    {
        QuotaRequestGuard.ResetForTest();
        try
        {
            var t0 = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
            QuotaRequestGuard.UtcNowProvider = () => t0;
            QuotaRequestGuard.JitterUnitProvider = () => 0.0; // deterministic zero jitter for exact boundary assertions

            // 1. Settings v4 defaults & legacy migration
            using var env = new TempDir();
            var legacyPath = SwitcherSettings.GetSettingsPath(env.Root);
            File.WriteAllText(legacyPath,
                "{\"Version\":3,\"PreferHotSwitchAntigravity\":true,\"AutoFailoverAntigravityOnQuotaZero\":true,\"AutoFailoverOnQuotaZero\":true}",
                new UTF8Encoding(false));
            var migrated = SwitcherSettings.Load(env.Root);
            AssertEq(4, migrated.Version);
            AssertEq(QuotaPollMode.LowFrequency, migrated.QuotaPollMode);
            AssertEq(30, migrated.QuotaAutoPollIntervalMinutes);
            Assert(migrated.PollOnlyWhenClientRunning, "应默认开启仅客户端运行时刷新");
            Assert(!migrated.AntigravityBackgroundTokenKeepAlive, "应默认停用后台全库令牌保活");
            Assert(migrated.AntigravityPreferOfficialCliQuota, "应默认优先官方 agy CLI 查活跃额度");
            Assert(!migrated.AutoFailoverAntigravityOnQuotaZero, "应默认关闭反重力 0% 自动切号");
            Assert(!migrated.AutoFailoverOnQuotaZero, "应默认关闭 Codex 0% 自动切号");
            AssertEq(15, migrated.AutoFailoverCooldownMinutes);

            // Clamping tiny interval below 15m floor
            AssertEq(15, QuotaRequestGuard.ClampAutoPollMinutes(2));
            AssertEq(10, QuotaRequestGuard.ClampFailoverCooldownMinutes(1));

            // 2. Auto-poll gate: mode / running / cache TTL / reset window skip
            var settings = new SwitcherSettings { QuotaPollMode = QuotaPollMode.ManualOnly };
            var dManual = QuotaRequestGuard.EvaluateAutoPoll("antigravity", "acc1", settings, true, null, false, null, false, null);
            Assert(!dManual.Allowed && dManual.Reason == QuotaGuardBlockReason.ManualOnlyMode, "ManualOnly 模式必须禁止自动轮询");

            settings.QuotaPollMode = QuotaPollMode.PassiveOnly;
            var dPassive = QuotaRequestGuard.EvaluateAutoPoll("antigravity", "acc1", settings, true, null, false, null, false, null);
            Assert(!dPassive.Allowed && dPassive.Reason == QuotaGuardBlockReason.PassiveOnlyMode, "PassiveOnly 模式必须禁止自动轮询");

            settings.QuotaPollMode = QuotaPollMode.LowFrequency;
            settings.PollOnlyWhenClientRunning = true;
            var dStopped = QuotaRequestGuard.EvaluateAutoPoll("antigravity", "acc1", settings, isClientRunning: false, null, false, null, false, null);
            Assert(!dStopped.Allowed && dStopped.Reason == QuotaGuardBlockReason.ClientNotRunning, "客户端未运行时必须跳过自动轮询");

            // Fresh cache (<30m) blocked; >=30m allowed
            var dFresh = QuotaRequestGuard.EvaluateAutoPoll("antigravity", "acc1", settings, true, t0.AddMinutes(-12), false, null, false, null);
            Assert(!dFresh.Allowed && dFresh.Reason == QuotaGuardBlockReason.IntervalNotElapsed, "缓存 12 分钟仍在 30 分钟窗口内应拦截");

            QuotaRequestGuard.ResetForTest();
            QuotaRequestGuard.UtcNowProvider = () => t0;
            QuotaRequestGuard.JitterUnitProvider = () => 0.0;
            var dStale = QuotaRequestGuard.EvaluateAutoPoll("antigravity", "acc1", settings, true, t0.AddMinutes(-35), false, null, false, null);
            Assert(dStale.Allowed, "缓存超过 30 分钟且客户端运行时应放行");

            // Exhausted waiting for future reset window -> skipped until resetTime + offset
            var futureResetUnix = new DateTimeOffset(t0.AddHours(2)).ToUnixTimeSeconds();
            var dWaitReset = QuotaRequestGuard.EvaluateAutoPoll("antigravity", "acc1", settings, true, t0.AddMinutes(-45), isExhausted: true, futureResetUnix, false, null);
            Assert(!dWaitReset.Allowed && dWaitReset.Reason == QuotaGuardBlockReason.WaitingForQuotaReset, "已耗尽且未到重置窗口前必须跳过自动轮询");

            // 3. Per-account cooldown (10m auto, 60s manual debounce)
            QuotaRequestGuard.RecordProbeSuccess("antigravity", "acc2", settings);
            var dAutoCool = QuotaRequestGuard.EvaluateAccountProbe("antigravity", "acc2", isManual: false, t0, false, null);
            Assert(!dAutoCool.Allowed && dAutoCool.Reason == QuotaGuardBlockReason.PerAccountCooldown, "自动/批量刷新必须遵守 10 分钟单账号冷却");

            var dManDebounce = QuotaRequestGuard.EvaluateAccountProbe("antigravity", "acc2", isManual: true, t0, false, null);
            Assert(!dManDebounce.Allowed && dManDebounce.Reason == QuotaGuardBlockReason.ManualDebounce, "手动刷新 60 秒内应触发防抖");

            t0 = t0.AddSeconds(65);
            var dManOk = QuotaRequestGuard.EvaluateAccountProbe("antigravity", "acc2", isManual: true, t0.AddSeconds(-65), false, null);
            Assert(dManOk.Allowed, "超过 60 秒防抖后应允许手动刷新");
            var dAutoStillCool = QuotaRequestGuard.EvaluateAccountProbe("antigravity", "acc2", isManual: false, t0.AddSeconds(-65), false, null);
            Assert(!dAutoStillCool.Allowed, "仅过 65 秒仍不得放行自动/批量刷新");

            // 4. 429 Retry-After parsing & 5m -> 15m -> 60m exponential backoff
            using var respWithRa = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            respWithRa.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(180));
            var parsedRa = QuotaRequestGuard.ParseRetryAfter(respWithRa.Headers, t0);
            AssertEq(TimeSpan.FromSeconds(180), parsedRa);

            var b1 = QuotaRequestGuard.RecordRateLimitOrTransientFailure("antigravity", "acc-bo", HttpStatusCode.TooManyRequests, null, "429");
            AssertEq(TimeSpan.FromMinutes(5), b1);
            var b2 = QuotaRequestGuard.RecordRateLimitOrTransientFailure("antigravity", "acc-bo", HttpStatusCode.TooManyRequests, null, "429");
            AssertEq(TimeSpan.FromMinutes(15), b2);
            var b3 = QuotaRequestGuard.RecordRateLimitOrTransientFailure("antigravity", "acc-bo", HttpStatusCode.ServiceUnavailable, null, "503");
            AssertEq(TimeSpan.FromMinutes(60), b3);
            var dBo = QuotaRequestGuard.EvaluateAccountProbe("antigravity", "acc-bo", isManual: true, null, false, null);
            Assert(!dBo.Allowed && dBo.Reason == QuotaGuardBlockReason.RateLimitBackoff, "退避期间应拦截后续探测并告知下次时间");
            Assert(dBo.NextAllowedUtc.HasValue && dBo.NextAllowedUtc.Value > t0, "应暴露透明的下次允许刷新时间");

            // 5. Failover cooldown >= 15m
            Assert(QuotaRequestGuard.EvaluateFailoverCooldown("antigravity", settings).Allowed, "首次切号不应被冷却拦截");
            QuotaRequestGuard.RecordFailoverTriggered("antigravity");
            Assert(!QuotaRequestGuard.EvaluateFailoverCooldown("antigravity", settings).Allowed, "切号后 15 分钟内应处于冷却");
            t0 = t0.AddMinutes(16);
            Assert(QuotaRequestGuard.EvaluateFailoverCooldown("antigravity", settings).Allowed, "超过 15 分钟冷却后应解除");
        }
        finally
        {
            QuotaRequestGuard.ResetForTest();
        }
    }

    public static void RunAmplificationCircuitBreakerAndOfficialCliTest()
    {
        QuotaRequestGuard.ResetForTest();
        try
        {
            var t0 = DateTime.UtcNow;
            QuotaRequestGuard.UtcNowProvider = () => t0;
            QuotaRequestGuard.JitterUnitProvider = () => 0.0;

            // 1. TokenRefreshSkewSeconds tightened to 180-300s (240s)
            long skew = AntigravityOAuthService.TokenRefreshSkewSeconds;
            Assert(skew >= 180 && skew <= 300,
                $"TokenRefreshSkewSeconds 应收紧到 180-300 秒，实际 {skew}");

            // 2. Sandbox domain completely removed from ResolveBaseUrls
            var urlsConsumer = AntigravityQuotaService.ResolveBaseUrls(false, null);
            var urlsGcp = AntigravityQuotaService.ResolveBaseUrls(true, "proj-1");
            Assert(urlsConsumer.All(u => !u.Contains("sandbox", StringComparison.OrdinalIgnoreCase)), "ResolveBaseUrls 不得包含 sandbox 域名");
            Assert(urlsGcp.All(u => !u.Contains("sandbox", StringComparison.OrdinalIgnoreCase)), "GCP ResolveBaseUrls 不得包含 sandbox 域名");

            // 3. Fresh 24h metadata skips loadCodeAssist + valid summary skips fetchAvailableModels => 1 single HTTP request!
            var requestedUrls = new List<string>();
            var futureIso = t0.AddHours(3).ToString("O");
            var summaryJson = $"{{\"groups\":[{{\"displayName\":\"Gemini\",\"buckets\":[{{\"bucketId\":\"gemini:5h\",\"window\":\"5h\",\"remainingFraction\":0.75,\"resetTime\":\"{futureIso}\"}}]}}]}}";
            AntigravityQuotaService.TestHttpHandlerOverride = (req, _) =>
            {
                requestedUrls.Add(req.RequestUri!.ToString());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(summaryJson, Encoding.UTF8, "application/json")
                });
            };
            var singleOutcome = AntigravityQuotaService.ProbeLiveQuotaWithDetailsAsync(
                "ya29.test-access", "proj-cached", "PRO", CancellationToken.None,
                cachedIsGcpTos: false, metadataSyncedAtUtc: t0.AddHours(-2), accountKeyForGuard: "acc-1req").GetAwaiter().GetResult();
            Assert(singleOutcome.Snapshot is not null && !singleOutcome.Snapshot.IsForbidden, "单次配额查询应成功");
            AssertEq(1, requestedUrls.Count);
            Assert(requestedUrls[0].Contains("retrieveUserQuotaSummary", StringComparison.Ordinal), "缓存元数据有效且摘要成功时仅应发起 1 次 retrieveUserQuotaSummary");
            Assert(!singleOutcome.MetadataRefreshed, "跳过 loadCodeAssist 时不应误标 MetadataRefreshed");

            // 4. 403 / 429 aborts immediately without falling back to secondary domain!
            requestedUrls.Clear();
            AntigravityQuotaService.TestHttpHandlerOverride = (req, _) =>
            {
                requestedUrls.Add(req.RequestUri!.ToString());
                var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"rate limited\"}}", Encoding.UTF8, "application/json")
                };
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(300));
                return Task.FromResult(r);
            };
            var rlOutcome = AntigravityQuotaService.ProbeLiveQuotaWithDetailsAsync(
                "ya29.test-access", "proj-cached", "PRO", CancellationToken.None,
                cachedIsGcpTos: false, metadataSyncedAtUtc: t0.AddHours(-1), accountKeyForGuard: "acc-429").GetAwaiter().GetResult();
            AssertEq(1, requestedUrls.Count);
            AssertEq(HttpStatusCode.TooManyRequests, rlOutcome.ErrorStatusCode);
            var boSnap = QuotaRequestGuard.GetAccountStateSnapshot("antigravity", "acc-429");
            Assert(boSnap.IsInBackoff(t0) && boSnap.BackoffUntilUtc >= t0.AddSeconds(295), "429 Retry-After 应立即触发对应退避");

            requestedUrls.Clear();
            AntigravityQuotaService.TestHttpHandlerOverride = (req, _) =>
            {
                requestedUrls.Add(req.RequestUri!.ToString());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"TOS_VIOLATION\"}}", Encoding.UTF8, "application/json")
                });
            };
            var forbOutcome = AntigravityQuotaService.ProbeLiveQuotaWithDetailsAsync(
                "ya29.test-access", "proj-cached", "PRO", CancellationToken.None,
                cachedIsGcpTos: false, metadataSyncedAtUtc: t0.AddHours(-1), accountKeyForGuard: "acc-403").GetAwaiter().GetResult();
            AssertEq(1, requestedUrls.Count);
            Assert(forbOutcome.Snapshot?.IsForbidden == true, "403 应立即中止且标记受限");
            Assert(QuotaRequestGuard.GetAccountStateSnapshot("antigravity", "acc-403").IsHardLocked, "403 应触发硬熔断");

            // 5. invalid_grant makes ONLY 1 request (no 500ms retry) and locks the account until manual unlock!
            using var env = new TempDir();
            AntigravityOAuthService.SaveLocalClientsConfig("test-client-id.apps.googleusercontent.com", "test-secret", appDataRoot: env.Root);
            int oauthCalls = 0;
            AntigravityOAuthService.TestHttpHandlerOverride = (req, _) =>
            {
                oauthCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":\"invalid_grant\",\"error_description\":\"Token has been expired or revoked.\"}", Encoding.UTF8, "application/json")
                });
            };
            var recLocked = AntigravityVault.SaveAccount(new AntigravityAccountRecord
            {
                Email = "revoked@gmail.com",
                RefreshToken = "1//0eRevokedToken11111111111111",
                AccessToken = "ya29.expired",
                ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds(),
                OAuthClientKey = AntigravityOAuthService.StandardClientKey
            }, env.Root);

            var r1 = AntigravitySwitchCoordinator.RefreshAccountTokenAndQuotaAsync(recLocked, env.Root, CancellationToken.None, isManual: true).GetAwaiter().GetResult();
            AssertEq(1, oauthCalls);
            var reloaded = AntigravityVault.LoadAccount(recLocked.AccountKey, env.Root)!;
            Assert(reloaded.AuthLocked && reloaded.IsCircuitLocked, "遇到 invalid_grant 后必须持久化 AuthLocked 熔断状态");

            // Subsequent auto/manual refresh must make 0 HTTP calls until explicitly unlocked
            var r2 = AntigravitySwitchCoordinator.RefreshAccountTokenAndQuotaAsync(reloaded, env.Root, CancellationToken.None, isManual: false).GetAwaiter().GetResult();
            AssertEq(1, oauthCalls);
            Assert(r2.Error?.Contains("熔断锁定", StringComparison.Ordinal) == true, "熔断账号再次刷新应直接跳过");

            // Manual unlock clears lock
            Assert(AntigravitySwitchCoordinator.UnlockAccountForRetry(reloaded.AccountKey, env.Root), "解除锁定应成功");
            var unlocked = AntigravityVault.LoadAccount(reloaded.AccountKey, env.Root)!;
            Assert(!unlocked.AuthLocked && !unlocked.IsCircuitLocked, "手动解除锁定后应恢复可重试状态");

            // 6. Cache-only failover when quotaProber == null makes 0 HTTP requests & skips locked accounts
            int failoverHttpCalls = 0;
            AntigravityQuotaService.TestHttpHandlerOverride = (_, _) =>
            {
                failoverHttpCalls++;
                throw new InvalidOperationException("默认故障转移不得对备用账号发起在线探测");
            };
            using var agHome = new TempDir();
            using var agApp = new TempDir();
            var s = new SwitcherSettings();
            var expFuture = new DateTimeOffset(t0.AddHours(2)).ToUnixTimeSeconds();
            var aAct = AntigravityVault.SaveAccount(new AntigravityAccountRecord
            {
                Email = "act0@gmail.com", RefreshToken = "1//0eAct00000000000000000000", AccessToken = "ya29.a0", ExpiryTimestampSeconds = expFuture,
                PersistedQuota = new(0, expFuture, 50, expFuture, 0, expFuture, "PRO", "p0", false, null, t0)
            }, agApp.Root);
            var aLocked = AntigravityVault.SaveAccount(new AntigravityAccountRecord
            {
                Email = "locked-ultra@gmail.com", RefreshToken = "1//0eLock1111111111111111111", AccessToken = "ya29.lk", ExpiryTimestampSeconds = expFuture,
                AuthLocked = true, AuthLockReason = "invalid_grant", SubscriptionTier = "ULTRA",
                PersistedQuota = new(100, expFuture, 100, expFuture, 100, expFuture, "ULTRA", "pl", false, null, t0)
            }, agApp.Root);
            var aGood = AntigravityVault.SaveAccount(new AntigravityAccountRecord
            {
                Email = "cached-good@gmail.com", RefreshToken = "1//0eGood2222222222222222222", AccessToken = "ya29.gd", ExpiryTimestampSeconds = expFuture,
                SubscriptionTier = "PRO",
                PersistedQuota = new(82, expFuture, 90, expFuture, 82, expFuture, "PRO", "pg", false, null, t0)
            }, agApp.Root);
            s.SelectedAntigravityAccountKey = aAct.AccountKey;
            s.TrySave(agApp.Root);

            var fo = AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                s, false, false, agHome.Root, agApp.Root, syncRealSystemProcesses: false,
                preObservedQuota: aAct.PersistedQuota, quotaProber: null).GetAwaiter().GetResult();
            Assert(fo.Triggered && fo.Switched, fo.Message);
            AssertEq("cached-good@gmail.com", fo.TargetEmail);
            AssertEq(0, failoverHttpCalls);

            // 7. Official agy.exe usage --json parser + stable per-account installation_id + identity verification cache
            var weeklyResetIso = t0.AddDays(3).ToString("yyyy-MM-ddTHH:mm:ssZ");
            var fiveHourResetIso = t0.AddHours(4).ToString("yyyy-MM-ddTHH:mm:ssZ");
            var officialJson = "{\"status\":\"SUCCESS\",\"command\":{\"name\":\"usage\",\"data\":{\"groups\":[" +
                $"{{\"name\":\"Gemini Models\",\"buckets\":[{{\"id\":\"gemini-weekly\",\"name\":\"Weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.34,\"reset_time\":\"{weeklyResetIso}\"}},{{\"id\":\"gemini-5h\",\"name\":\"5h\",\"window\":\"5h\",\"remaining_fraction\":0.66,\"reset_time\":\"{fiveHourResetIso}\"}}]}}," +
                "{\"name\":\"Claude and GPT models\",\"buckets\":[{\"id\":\"3p-weekly\",\"name\":\"Weekly\",\"window\":\"weekly\",\"remaining_fraction\":1,\"reset_time\":\"1970-01-01T00:00:00Z\"},{\"id\":\"3p-5h\",\"name\":\"5h\",\"window\":\"5h\",\"remaining_fraction\":1,\"reset_time\":\"1970-01-01T00:00:00Z\"}]}]}}}";
            Assert(AntigravityNativeCliAuthService.TryParseOfficialUsageJson(
                officialJson, "", "PRO", "proj-1", false, out var cliSnap, out _, out var cliLocked, out _, out var cliRl), "应解析官方 agy usage --json 输出");
            Assert(cliSnap is not null && !cliLocked && !cliRl, "正常官方输出不得误判熔断或限流");
            AssertEq(66.0, cliSnap!.FiveHourRemainingPercent);
            AssertEq(34.0, cliSnap.WeeklyRemainingPercent);

            Assert(!AntigravityNativeCliAuthService.TryParseOfficialUsageJson(
                "", "Error: TOS_VIOLATION: suspended", "PRO", "proj-1", false, out _, out var tosErr, out var tosLocked, out _, out _), "TOS 错误应返回失败");
            Assert(tosLocked && tosErr!.Contains("TOS", StringComparison.Ordinal), "TOS 错误必须触发熔断锁定");

            var id1 = AntigravityNativeCliAuthService.GetOrCreateStableInstallationId("stable@gmail.com", "1//rt1", env.Root);
            var id2 = AntigravityNativeCliAuthService.GetOrCreateStableInstallationId("stable@gmail.com", "1//rt1", env.Root);
            AssertEq(id1, id2);
            Assert(Guid.TryParse(id1, out _), "installation_id 应为有效 UUID");

            aGood.MarkIdentityVerified(t0);
            Assert(aGood.IsIdentityVerifiedForCurrentToken(), "核验过的 refresh_token 不应重复调用 userinfo");
            aGood.RefreshToken = "1//0eRotatedToken3333333333333";
            Assert(!aGood.IsIdentityVerifiedForCurrentToken(), "refresh_token 轮换后应重新校验身份");

            // 8. CloudSyncConfig defaults SyncAntigravityAccounts = false (cross-device OAuth token protection)
            var defaultCloudCfg = new CloudSyncConfig();
            Assert(defaultCloudCfg.SyncAccounts, "Codex 账号云同步应保持可用");
            Assert(!defaultCloudCfg.SyncAntigravityAccounts, "反重力 OAuth 令牌跨设备云同步必须默认关闭以降低多 IP 复用风险");

            // 9. Web-validation unlock clears BOTH persisted record AND in-memory CachedByKey, and re-auth clears stale forbidden state
            using var valDir = new TempDir();
            var valUrl = "https://accounts.google.com/signin/continue?sarp=1&scc=1";
            var valQuota = new AntigravityQuotaSnapshot(
                0, null, 0, null, 0, null, "FREE", "proj-val",
                IsForbidden: true, ForbiddenReason: "需要网页验证", SampledAtUtc: t0,
                Buckets: null, IsGcpTos: false, AvailableAiCredits: null, ValidationUrl: valUrl);
            var valRec = AntigravityVault.SaveAccount(new AntigravityAccountRecord
            {
                Email = "verified-user@gmail.com",
                RefreshToken = "1//0eVerifiedOld11111111111111",
                AccessToken = "ya29.verified-old",
                ExpiryTimestampSeconds = expFuture,
                IsForbidden = true,
                ForbiddenReason = "需要网页验证",
                ValidationUrl = valUrl,
                AuthLocked = true,
                AuthLockReason = "需要网页验证",
                MetadataSyncedAtUtc = t0,
                PersistedQuota = valQuota
            }, valDir.Root);
            AntigravityQuotaService.UpdateCachedQuota(valRec.AccountKey, valQuota);
            QuotaRequestGuard.RecordHardLock("antigravity", valRec.AccountKey, "需要网页验证");

            // Unlock clears disk record, MetadataSyncedAtUtc, QuotaRequestGuard, AND in-memory CachedByKey
            Assert(AntigravitySwitchCoordinator.UnlockAccountForRetry(valRec.AccountKey, valDir.Root), "网页验证账号解锁应成功");
            var valAfterUnlock = AntigravityVault.LoadAccount(valRec.AccountKey, valDir.Root)!;
            var cachedAfterUnlock = AntigravityQuotaService.GetCachedQuota(valRec.AccountKey);
            Assert(!valAfterUnlock.IsForbidden && !valAfterUnlock.AuthLocked && string.IsNullOrWhiteSpace(valAfterUnlock.ValidationUrl),
                "解锁后磁盘记录不得残留 IsForbidden / AuthLocked / ValidationUrl");
            Assert(valAfterUnlock.MetadataSyncedAtUtc is null, "解锁后应清空 MetadataSyncedAtUtc 以便重新探测资格");
            Assert(cachedAfterUnlock is null || (!cachedAfterUnlock.IsForbidden && string.IsNullOrWhiteSpace(cachedAfterUnlock.ValidationUrl)),
                "解锁后内存 CachedByKey 不得残留 IsForbidden 或 ValidationUrl");
            var vmAfterUnlock = AccountManagerForm.BuildAntigravityViewModel(valAfterUnlock, cachedAfterUnlock ?? valAfterUnlock.PersistedQuota, isActive: true);
            Assert(!vmAfterUnlock.NeedsWebValidation && !vmAfterUnlock.IsForbidden && !vmAfterUnlock.AuthLocked,
                "解锁后卡片视图不得再显示需网页验证或熔断锁定");

            // Re-authorizing via CompleteTokenImportAsync must NOT inherit old IsForbidden/ValidationUrl when live quota probe returns empty/null
            valAfterUnlock.IsForbidden = true;
            valAfterUnlock.ValidationUrl = valUrl;
            valAfterUnlock.PersistedQuota = valQuota;
            AntigravityVault.SaveAccount(valAfterUnlock, valDir.Root);
            AntigravityQuotaService.UpdateCachedQuota(valAfterUnlock.AccountKey, valQuota);
            QuotaRequestGuard.RecordHardLock("antigravity", valAfterUnlock.AccountKey, "需要网页验证");

            AntigravityOAuthService.TestHttpHandlerOverride = (req, _) =>
            {
                if (req.RequestUri!.AbsoluteUri.Contains("userinfo", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"email\":\"verified-user@gmail.com\",\"name\":\"Verified\"}", Encoding.UTF8, "application/json")
                    });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            };
            AntigravityQuotaService.TestHttpHandlerOverride = (_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            var reauthTok = new AntigravityTokenResponse(
                AccessToken: "ya29.fresh-reauth-token",
                ExpiresInSeconds: 3600,
                TokenType: "Bearer",
                RefreshToken: "1//0eVerifiedNew22222222222222",
                IdToken: null,
                ClientKey: AntigravityOAuthService.StandardClientKey,
                GrantedScopes: "openid email");
            var (reauthAcc, _) = AntigravitySwitchCoordinator.CompleteTokenImportAsync(
                reauthTok, "verified-user@gmail.com", AntigravityOAuthService.StandardClientKey,
                new SwitcherSettings(), valDir.Root, CancellationToken.None).GetAwaiter().GetResult();
            Assert(reauthAcc is not null, "重新授权保存账号不应失败");
            Assert(!reauthAcc!.IsForbidden && !reauthAcc.AuthLocked && string.IsNullOrWhiteSpace(reauthAcc.ValidationUrl) && !reauthAcc.NeedsWebValidation,
                "重新授权后即使首次配额探测失败也不得继承旧的需网页验证/熔断状态");
            var reauthGuard = QuotaRequestGuard.GetAccountStateSnapshot("antigravity", reauthAcc.AccountKey);
            Assert(!reauthGuard.IsHardLocked, "重新授权后必须解除 QuotaRequestGuard 硬熔断");
            var reauthCached = AntigravityQuotaService.GetCachedQuota(reauthAcc.AccountKey);
            Assert(reauthCached is null || (!reauthCached.IsForbidden && string.IsNullOrWhiteSpace(reauthCached.ValidationUrl)),
                "重新授权后内存配额缓存不得残留旧的 IsForbidden 或 ValidationUrl");
        }
        finally
        {
            AntigravityQuotaService.TestHttpHandlerOverride = null;
            AntigravityOAuthService.TestHttpHandlerOverride = null;
            QuotaRequestGuard.ResetForTest();
        }
    }

    private static void Assert(bool cond, string msg) { if (!cond) throw new InvalidOperationException(msg); }
    private static void AssertEq<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"期望 {expected}，实际 {actual}"); }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ftc-quota-gov-test-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }
}
