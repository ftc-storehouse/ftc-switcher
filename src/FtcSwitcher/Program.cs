using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal static class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    internal static int Main(string[] args)
    {
        var parsed = CliOptions.Parse(args);
        if (parsed.IsCliCommand)
        {
            AttachConsole(AttachParentProcess);
            try { Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false); } catch { }
            try
            {
                return ExecuteCliAsync(parsed).GetAwaiter().GetResult();
            }
            catch
            {
                return 1;
            }
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogUnhandledException(e.Exception, parsed.AppDataRoot);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                LogUnhandledException(ex, parsed.AppDataRoot);
            }
        };

        using var mutex = new Mutex(
            initiallyOwned: true,
            name: @"Local\FtcSwitcher.SingleInstance",
            createdNew: out var createdNew);

        if (!createdNew)
        {
            TrySignalExistingInstance();
            return 0;
        }

        try
        {
            Application.Run(new SwitcherTrayContext(
                parsed.CodexHome,
                parsed.AppDataRoot,
                parsed.AntigravityHome,
                showPanelOnStartup: !parsed.StartInBackground));
        }
        catch (Exception ex)
        {
            LogUnhandledException(ex, parsed.AppDataRoot);
            MessageBox.Show(
                $"FTC Switcher 启动失败：\n{ex.Message}\n\n详细日志已保存至：\n{Path.Combine(SwitcherSettings.GetAppDataRoot(parsed.AppDataRoot), "crash.log")}",
                "FTC Switcher 启动异常",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }

        GC.KeepAlive(mutex);
        return 0;
    }

    private static void LogUnhandledException(Exception ex, string? appDataRoot)
    {
        try
        {
            var dir = SwitcherSettings.GetAppDataRoot(appDataRoot);
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "crash.log");
            File.AppendAllText(
                logPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch
        {
        }
    }

    internal static async Task<int> ExecuteCliAsync(CliOptions options, TextWriter? output = null)
    {
        var writer = output ?? Console.Out;
        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var settings = SwitcherSettings.Load(options.AppDataRoot);

        if (options.ShowHelp)
        {
            writer.WriteLine("FtcSwitcher - Codex & 反重力 (Antigravity) 多账号一键切换与多开工具");
            writer.WriteLine("用法:");
            writer.WriteLine("  FtcSwitcher.exe                                    启动托盘与桌面悬浮胶囊界面");
            writer.WriteLine("  --- Codex 命令 ---");
            writer.WriteLine("  FtcSwitcher.exe --status                           输出当前 Codex 模式、5h 额度与网关健康状态 JSON");
            writer.WriteLine("  FtcSwitcher.exe --switch chatgpt                   切换到 ChatGPT 登录账号模式");
            writer.WriteLine("  FtcSwitcher.exe --switch <provider-id>             切换到指定自定义网关 (如 custom / company-gw)");
            writer.WriteLine("  FtcSwitcher.exe --toggle                           在 ChatGPT 账号与默认网关间翻转");
            writer.WriteLine("  FtcSwitcher.exe --check-quota-failover             检测 Codex 账号额度，受限时自动切号或回退网关");
            writer.WriteLine("  FtcSwitcher.exe --import-auth <file>               导入 Codex auth.json 到多账号列表");
            writer.WriteLine("  FtcSwitcher.exe --repair-sessions                  解锁 Codex 旧对话并清理跨账号加密块");
            writer.WriteLine("  --- 反重力 (Antigravity) 命令 ---");
            writer.WriteLine("  FtcSwitcher.exe --ag-status                        输出反重力当前账号、额度与已存账号列表 JSON");
            writer.WriteLine("  FtcSwitcher.exe --ag-switch <email-or-key>         切换到指定反重力账号（支持 --hot-switch / --restart-desktop）");
            writer.WriteLine("  FtcSwitcher.exe --ag-switch-next                   一键切换到剩余额度最高的备用反重力账号");
            writer.WriteLine("  FtcSwitcher.exe --ag-import-token <token|json|file> 批量导入 refresh_token / JSON 账号");
            writer.WriteLine("  FtcSwitcher.exe --ag-import-local                  扫描本机凭据库与 state.vscdb 导入反重力账号");
            writer.WriteLine("  FtcSwitcher.exe --import-cockpit [--cockpit-dir]   从 Cockpit Tools (~/.cockpit_tools) 导入全部反重力与 Codex 账号");
            writer.WriteLine("  FtcSwitcher.exe --ag-import-cockpit [--cockpit-dir] 仅从 Cockpit Tools 导入反重力账号");
            writer.WriteLine("  FtcSwitcher.exe --codex-import-cockpit [--cockpit-dir] 仅从 Cockpit Tools 导入 Codex 账号");
            writer.WriteLine("  FtcSwitcher.exe --ag-check-quota-failover          检测反重力额度，为 0% 时自动切换最佳账号");
            writer.WriteLine("  --- 反重力 → Gemini 额度接力命令 ---");
            writer.WriteLine("  FtcSwitcher.exe --gemini-relay-pack <workspace>    提取反重力最近会话与 Git 状态并脱敏生成 HANDOFF.md");
            writer.WriteLine("  FtcSwitcher.exe --gemini-relay-cli <workspace>     打包上下文并启动 Gemini CLI 接力继续执行任务");
            writer.WriteLine("  FtcSwitcher.exe --gemini-mcp-serve <workspace>     启动零依赖本地 HTTP MCP 桥供 Gemini 网页版读写目录");
            writer.WriteLine("  --- Token 使用量统计命令 ---");
            writer.WriteLine("  FtcSwitcher.exe --token-usage                      输出近 30 天反重力与 Codex Token 用量 JSON（支持 --source antigravity|codex|all 与 --range today|7d|30d|month|all）");
            writer.WriteLine("  --- 应用多开命令 ---");
            writer.WriteLine("  FtcSwitcher.exe --multi-list                       列出已配置的多开实例及运行状态");
            writer.WriteLine("  FtcSwitcher.exe --multi-launch <instance-id>       启动或置顶指定多开实例");
            writer.WriteLine("  FtcSwitcher.exe --multi-stop <instance-id>         停止指定多开实例");
            return 0;
        }

        // ==================== Token Usage Statistics CLI Command ====================

        if (options.TokenUsage)
        {
            var srcFilter = TokenUsageService.ParseSourceFilter(options.UsageSource);
            var rngPreset = TokenUsageService.ParseRangePreset(options.UsageRange);
            var usage = TokenUsageService.QueryUsage(
                srcFilter,
                rngPreset,
                antigravityDataDirOverride: options.AntigravityDataDir,
                codexHomeOverride: options.CodexHome,
                appDataOverride: options.AppDataRoot);

            writer.WriteLine(JsonSerializer.Serialize(new
            {
                source = usage.Source.ToString().ToLowerInvariant(),
                range = usage.Range.ToString().ToLowerInvariant(),
                isHourly = usage.IsHourly,
                startDate = usage.StartDateLocal.ToString("yyyy-MM-dd"),
                endDate = usage.EndDateLocal.ToString("yyyy-MM-dd"),
                totals = new
                {
                    inputTokens = usage.Totals.InputTokens,
                    outputTokens = usage.Totals.OutputTokens,
                    thinkingTokens = usage.Totals.ThinkingTokens,
                    cacheReadTokens = usage.Totals.CacheReadTokens,
                    cacheWriteTokens = usage.Totals.CacheWriteTokens,
                    totalTokens = usage.Totals.TotalTokens,
                    totalFormatted = TokenUsageService.FormatCompactTokens(usage.Totals.TotalTokens, 2),
                    cacheHitRatePercent = usage.Totals.CacheHitRatePercent,
                    turns = usage.TotalTurns,
                    sessions = usage.TotalSessions,
                    activeDays = usage.ActiveDays,
                    estimatedCostUsd = usage.EstimatedCostUsd,
                    cacheSavingsUsd = usage.CacheSavingsUsd
                },
                scan = new
                {
                    filesScanned = usage.FilesScanned,
                    cacheHits = usage.CacheHits,
                    durationMs = usage.ScanDurationMs
                },
                series = usage.Series.Select(p => new
                {
                    key = p.BucketKey,
                    label = p.Label,
                    date = p.DateKey,
                    inputTokens = p.Tokens.InputTokens,
                    outputTokens = p.Tokens.OutputTokens,
                    thinkingTokens = p.Tokens.ThinkingTokens,
                    cacheTokens = p.Tokens.CacheTokens,
                    totalTokens = p.Tokens.TotalTokens,
                    turns = p.TurnCount,
                    sessions = p.SessionCount,
                    estimatedCostUsd = p.EstimatedCostUsd
                }),
                byModel = usage.ByModel.Select(m => new
                {
                    modelId = m.ModelId,
                    displayName = m.DisplayName,
                    source = m.SourceTag,
                    sharePercent = m.SharePercent,
                    totalTokens = m.Tokens.TotalTokens,
                    inputTokens = m.Tokens.InputTokens,
                    thinkingTokens = m.Tokens.ThinkingTokens,
                    outputTokens = m.Tokens.OutputTokens,
                    cacheTokens = m.Tokens.CacheTokens,
                    turns = m.TurnCount,
                    sessions = m.SessionCount,
                    estimatedCostUsd = m.EstimatedCostUsd
                })
            }, jsonOptions));
            return 0;
        }

        // ==================== Antigravity CLI Commands ====================

        if (options.AgStatus)
        {
            var isIsolated = !string.IsNullOrWhiteSpace(options.AntigravityHome);
            var ag = await AntigravitySwitchCoordinator.QueryStatusAsync(
                settings,
                options.AntigravityHome,
                options.AppDataRoot,
                probeQuotaLive: !options.SkipQuotaProbe && !isIsolated,
                checkRealProcesses: !isIsolated).ConfigureAwait(false);

            writer.WriteLine(JsonSerializer.Serialize(new
            {
                isDesktopRunning = ag.IsDesktopRunning,
                clientLabel = ag.ClientLabel,
                isHealthy = ag.IsHealthy,
                hasUsableLocalCredential = ag.HasUsableLocalCredential,
                activeAccount = ag.ActiveAccount is null ? null : new
                {
                    ag.ActiveAccount.AccountKey,
                    ag.ActiveAccount.Email,
                    ag.ActiveAccount.SubscriptionTier,
                    ag.ActiveAccount.ProjectId,
                    ag.ActiveAccount.IsForbidden,
                    ag.ActiveAccount.ForbiddenReason
                },
                activeQuota = ag.ActiveQuota is null ? null : new
                {
                    ag.ActiveQuota.EffectiveFiveHourRemainingPercent,
                    ag.ActiveQuota.EffectiveWeeklyRemainingPercent,
                    ag.ActiveQuota.EffectivePrimaryRemainingPercent,
                    ag.ActiveQuota.IsQuotaExhausted,
                    summary = ag.ActiveQuota.FormatDetailedSummary()
                },
                savedAccounts = ag.SavedAccounts.Select(a => new
                {
                    a.AccountKey,
                    a.Email,
                    a.SubscriptionTier,
                    a.IsSelected,
                    a.IsForbidden
                })
            }, jsonOptions));
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.AgImportToken))
        {
            var rawArg = options.AgImportToken.Trim();
            AntigravityBatchImportResult importRes;
            if (File.Exists(rawArg))
            {
                importRes = await AntigravitySwitchCoordinator.ImportFromFileAsync(
                    rawArg,
                    settings,
                    options.AppDataRoot,
                    fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);
            }
            else
            {
                importRes = await AntigravitySwitchCoordinator.ImportFromTextAsync(
                    rawArg,
                    AntigravityOAuthService.StandardClientKey,
                    settings,
                    options.AppDataRoot,
                    fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);
            }

            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = importRes.ImportedCount > 0,
                totalCandidates = importRes.TotalCandidates,
                importedCount = importRes.ImportedCount,
                failedCount = importRes.FailedCount,
                lastError = importRes.LastError,
                accounts = importRes.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier })
            }, jsonOptions));
            return importRes.ImportedCount > 0 ? 0 : 1;
        }

        if (options.ImportCockpitAll || options.AgImportCockpit || options.CodexImportCockpit)
        {
            if (options.ImportCockpitAll)
            {
                var combined = await CockpitToolsImporter.ImportAllAsync(
                    settings,
                    options.CodexHome,
                    options.CockpitDataDir,
                    options.AppDataRoot,
                    fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);

                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    success = combined.TotalImported > 0,
                    dataDir = combined.DataDir,
                    totalImported = combined.TotalImported,
                    antigravity = new
                    {
                        totalCandidates = combined.Antigravity.TotalCandidates,
                        importedCount = combined.Antigravity.ImportedCount,
                        failedCount = combined.Antigravity.FailedCount,
                        lastError = combined.Antigravity.LastError,
                        accounts = combined.Antigravity.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier })
                    },
                    codex = new
                    {
                        totalCandidates = combined.Codex.TotalCandidates,
                        importedCount = combined.Codex.ImportedCount,
                        skippedCount = combined.Codex.SkippedCount,
                        lastError = combined.Codex.LastError,
                        accounts = combined.Codex.ImportedLabels
                    }
                }, jsonOptions));
                return combined.TotalImported > 0 ? 0 : 1;
            }

            if (options.AgImportCockpit)
            {
                var agRes = await CockpitToolsImporter.ImportAntigravityAccountsAsync(
                    settings,
                    options.CockpitDataDir,
                    options.AppDataRoot,
                    fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);

                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    success = agRes.ImportedCount > 0,
                    totalCandidates = agRes.TotalCandidates,
                    importedCount = agRes.ImportedCount,
                    failedCount = agRes.FailedCount,
                    lastError = agRes.LastError,
                    accounts = agRes.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier })
                }, jsonOptions));
                return agRes.ImportedCount > 0 ? 0 : 1;
            }

            var codexHome = CodexConfigService.ResolveCodexHome(options.CodexHome);
            var cxRes = CockpitToolsImporter.ImportCodexAccounts(
                codexHome,
                settings,
                options.CockpitDataDir,
                options.AppDataRoot);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = cxRes.ImportedCount > 0,
                totalCandidates = cxRes.TotalCandidates,
                importedCount = cxRes.ImportedCount,
                skippedCount = cxRes.SkippedCount,
                lastError = cxRes.LastError,
                accounts = cxRes.ImportedLabels
            }, jsonOptions));
            return cxRes.ImportedCount > 0 ? 0 : 1;
        }

        if (options.AgImportLocal)
        {
            var importRes = await AntigravitySwitchCoordinator.ImportFromLocalClientAsync(
                settings,
                options.AntigravityHome,
                options.AppDataRoot,
                fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);

            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = importRes.ImportedCount > 0,
                importedCount = importRes.ImportedCount,
                failedCount = importRes.FailedCount,
                lastError = importRes.LastError,
                accounts = importRes.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier })
            }, jsonOptions));
            return importRes.ImportedCount > 0 ? 0 : 1;
        }

        if (options.AgSwitchNext || !string.IsNullOrWhiteSpace(options.AgSwitchTarget))
        {
            var isIsolated = !string.IsNullOrWhiteSpace(options.AntigravityHome);
            string? target = options.AgSwitchTarget;
            if (options.AgSwitchNext)
            {
                var st = await AntigravitySwitchCoordinator.QueryStatusAsync(
                    settings, options.AntigravityHome, options.AppDataRoot, probeQuotaLive: false, checkRealProcesses: !isIsolated).ConfigureAwait(false);
                target = st.GetBestStandbyAccount()?.AccountKey;
                if (string.IsNullOrWhiteSpace(target))
                {
                    writer.WriteLine(JsonSerializer.Serialize(new { success = false, message = "未找到可用的备用反重力账号。" }, jsonOptions));
                    return 1;
                }
            }

            var sw = await AntigravitySwitchCoordinator.ExecuteSwitchAsync(
                target!,
                preferHotSwitch: options.HotSwitch || settings.PreferHotSwitchAntigravity,
                restartRunningDesktop: options.RestartDesktop || options.HotSwitch,
                launchDesktopIfClosed: false,
                settings: settings,
                antigravityHomeOverride: options.AntigravityHome,
                appDataOverride: options.AppDataRoot,
                refreshTokenBeforeSwitch: !options.SkipLiveRefresh,
                syncRealSystemProcesses: !isIsolated).ConfigureAwait(false);

            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = sw.Success,
                message = sw.Message,
                hotSwitched = sw.HotSwitched,
                desktopRestarted = sw.DesktopRestarted,
                activeEmail = sw.UpdatedStatus.ActiveAccount?.Email
            }, jsonOptions));
            return sw.Success ? 0 : 1;
        }

        if (options.AgCheckQuotaFailover)
        {
            var isIsolated = !string.IsNullOrWhiteSpace(options.AntigravityHome);
            var failover = await AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                settings,
                preferHotSwitch: options.HotSwitch || settings.PreferHotSwitchAntigravity,
                restartRunningDesktop: options.RestartDesktop || options.HotSwitch,
                antigravityHomeOverride: options.AntigravityHome,
                appDataOverride: options.AppDataRoot,
                syncRealSystemProcesses: !isIsolated).ConfigureAwait(false);

            writer.WriteLine(JsonSerializer.Serialize(new
            {
                triggered = failover.Triggered,
                switched = failover.Switched,
                targetEmail = failover.TargetEmail,
                message = failover.Message
            }, jsonOptions));
            return 0;
        }

        // ==================== Gemini Quota Relay CLI Commands ====================

        if (!string.IsNullOrWhiteSpace(options.GeminiRelayPackWorkspace))
        {
            var latestSession = GeminiRelayService.DiscoverRecentAntigravitySessions(1, options.AntigravityBrainRoot).FirstOrDefault();
            var packet = GeminiRelayService.BuildAndWriteHandoffPacket(
                options.GeminiRelayPackWorkspace,
                latestSession,
                options.RelayPrompt,
                writeFile: true);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = true,
                workspacePath = packet.WorkspacePath,
                handoffPath = packet.HandoffFilePath,
                sourceConversationId = packet.SourceConversationId,
                estimatedTokens = packet.EstimatedTokens,
                redactedSecretCount = packet.RedactedSecretCount
            }, jsonOptions));
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.GeminiRelayCliWorkspace))
        {
            var latestSession = GeminiRelayService.DiscoverRecentAntigravitySessions(1, options.AntigravityBrainRoot).FirstOrDefault();
            var res = GeminiRelayService.LaunchGeminiCliInteractiveRelay(
                options.GeminiRelayCliWorkspace,
                latestSession,
                options.RelayPrompt,
                options.RelayApprovalMode ?? settings.GeminiRelayApprovalMode,
                options.RelayModel ?? settings.GeminiRelayModel);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = res.Success,
                message = res.Message,
                spawnedPid = res.SpawnedPid,
                handoffPath = res.Packet?.HandoffFilePath
            }, jsonOptions));
            return res.Success ? 0 : 1;
        }

        if (!string.IsNullOrWhiteSpace(options.GeminiMcpServeWorkspace))
        {
            using var server = new GeminiWebMcpServer();
            server.SetMountedWorkspaces([options.GeminiMcpServeWorkspace]);
            var (ok, msg) = server.Start(options.GeminiMcpPort ?? settings.GeminiMcpPort);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = ok,
                message = msg,
                endpoint = server.LocalEndpointUrl,
                workspaces = server.GetMountedWorkspaces()
            }, jsonOptions));
            if (!ok) return 1;
            using var stopCts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopCts.Cancel(); };
            try { await Task.Delay(Timeout.Infinite, stopCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            return 0;
        }

        // ==================== Multi-Instance CLI Commands ====================

        if (options.MultiList)
        {
            var views = MultiInstanceManager.ListRuntimeViews(options.AppDataRoot);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                count = views.Count,
                runningCount = views.Count(v => v.IsRunning),
                instances = views.Select(v => new
                {
                    v.Profile.InstanceId,
                    appKind = v.Profile.AppKind.ToString().ToLowerInvariant(),
                    v.Profile.Name,
                    v.BindingSummary,
                    v.IsRunning,
                    v.RunningPid,
                    v.Profile.UserDataDir
                })
            }, jsonOptions));
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.MultiLaunchId))
        {
            var res = await MultiInstanceManager.LaunchInstanceAsync(
                options.MultiLaunchId,
                settings,
                options.CodexHome,
                options.AppDataRoot).ConfigureAwait(false);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = res.Success,
                message = res.Message,
                pid = res.LaunchedPid
            }, jsonOptions));
            return res.Success ? 0 : 1;
        }

        if (!string.IsNullOrWhiteSpace(options.MultiStopId))
        {
            var res = MultiInstanceManager.StopInstance(options.MultiStopId, options.AppDataRoot);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = res.Success,
                message = res.Message
            }, jsonOptions));
            return res.Success ? 0 : 1;
        }

        // ==================== Existing Codex CLI Commands ====================

        if (options.CheckQuotaFailover)
        {
            var isIsolated = !string.IsNullOrWhiteSpace(options.CodexHome);
            var failover = await SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                settings,
                restartRunningDesktop: options.RestartDesktop,
                options.CodexHome,
                options.AppDataRoot,
                syncRealSystemProcesses: !isIsolated).ConfigureAwait(false);

            try
            {
                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    triggered = failover.Triggered,
                    switched = failover.Switched,
                    switchedToMode = failover.SwitchedToMode switch
                    {
                        CodexModeKind.CustomGateway => "gateway",
                        CodexModeKind.ChatGptAccount => "chatgpt",
                        _ => null
                    },
                    target = failover.TargetIdentifier,
                    message = failover.Message,
                    activeMode = failover.Status.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
                    activeProviderId = failover.Status.Config.ActiveProviderId
                }, jsonOptions));
            }
            catch
            {
            }

            return 0;
        }

        if (options.RepairSessions)
        {
            var snap = CodexConfigService.ReadSnapshot(options.CodexHome, options.AppDataRoot);
            CodexAuthVault.InspectAndSyncBackup(snap.CodexHome, options.AppDataRoot, allowEmbeddedSeed: null, settings);
            var targetProvider = snap.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(snap.ActiveProviderId)
                ? snap.ActiveProviderId
                : "openai";

            var cleanedCount = 0;
            var desktopRestarted = false;
            if (options.RestartDesktop)
            {
                var outcome = await CodexDesktopController.RestartOrLaunchCodexDesktopAsync(
                    launchWhenNotRunning: false,
                    onAfterStoppedBeforeRelaunch: () =>
                    {
                        cleanedCount = CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, targetProvider);
                    }).ConfigureAwait(false);
                desktopRestarted = outcome.Launched;
            }
            else
            {
                cleanedCount = CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, targetProvider);
            }

            try
            {
                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    success = true,
                    repairedRolloutFiles = cleanedCount,
                    targetProvider,
                    desktopRestarted
                }, jsonOptions));
            }
            catch
            {
            }

            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.ImportAuthPath))
        {
            var codexHome = CodexConfigService.ResolveCodexHome(options.CodexHome);
            var activeMode = CodexConfigService.ReadSnapshot(codexHome, options.AppDataRoot).ActiveMode;
            var ok = CodexAuthVault.TryImportAuthFile(
                options.ImportAuthPath,
                codexHome,
                activeMode,
                options.AppDataRoot,
                out var msg,
                settings);
            var summary = CodexAuthVault.InspectAndSyncBackup(codexHome, options.AppDataRoot, allowEmbeddedSeed: null, settings);
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                success = ok,
                message = msg,
                savedAccountsCount = summary.SavedAccounts?.Count ?? 0,
                selectedAccountKey = summary.SelectedAccountKey
            }, jsonOptions));
            return ok ? 0 : 1;
        }

        if (options.StatusOnly)
        {
            var report = await SwitchCoordinator.QueryStatusAsync(
                settings,
                options.CodexHome,
                options.AppDataRoot,
                probeNetwork: !options.SkipNetworkProbe,
                probeQuotaLive: !options.SkipQuotaProbe).ConfigureAwait(false);

            var payload = new
            {
                activeMode = report.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
                activeProviderId = report.Config.ActiveProviderId,
                activeModel = report.Config.ActiveModel,
                reasoningEffort = report.Config.ReasoningEffort,
                codexHome = report.Config.CodexHome,
                isDesktopRunning = report.IsDesktopRunning,
                isHealthy = report.IsCurrentModeHealthy,
                autoFailoverOnQuotaZero = settings.AutoFailoverOnQuotaZero,
                account = new
                {
                    report.Account.IsLoggedIn,
                    report.Account.IsExpired,
                    report.Account.Email,
                    report.Account.PlanType,
                    report.Account.HasVaultBackup,
                    savedAccountsCount = report.Account.SavedAccounts?.Count ?? 0,
                    report.Account.StatusText
                },
                quota = report.ActiveQuota is null ? null : new
                {
                    fiveHourRemainingPercent = report.ActiveQuota.EffectiveFiveHourRemainingPercent,
                    fiveHourUsedPercent = report.ActiveQuota.FiveHourUsedPercent,
                    fiveHourResetsAtUnix = report.ActiveQuota.FiveHourResetsAtUnix,
                    weeklyRemainingPercent = report.ActiveQuota.EffectiveWeeklyRemainingPercent.HasValue
                        ? Math.Round(report.ActiveQuota.EffectiveWeeklyRemainingPercent.Value, 1)
                        : (double?)null,
                    isQuotaExhausted = report.ActiveQuota.IsQuotaExhausted,
                    summary = report.ActiveQuota.FormatDetailedSummary()
                },
                gateways = report.Gateways.Select(g => new
                {
                    g.ProviderId,
                    g.DisplayName,
                    g.BaseUrl,
                    g.EnvKeyName,
                    g.EnvKeyPresent,
                    g.EndpointReachable,
                    g.LatencyMs,
                    g.StatusText
                })
            };

            writer.WriteLine(JsonSerializer.Serialize(payload, jsonOptions));
            return 0;
        }

        CodexModeKind targetMode;
        string? targetProviderId = null;

        if (options.Toggle)
        {
            var current = CodexConfigService.ReadSnapshot(options.CodexHome, options.AppDataRoot);
            if (current.ActiveMode == CodexModeKind.CustomGateway)
            {
                targetMode = CodexModeKind.ChatGptAccount;
            }
            else
            {
                targetMode = CodexModeKind.CustomGateway;
                targetProviderId = SwitchCoordinator.SelectDefaultGatewayId(current, settings);
            }
        }
        else
        {
            var target = options.SwitchTarget?.Trim() ?? string.Empty;
            if (target.Equals("chatgpt", StringComparison.OrdinalIgnoreCase)
                || target.Equals("account", StringComparison.OrdinalIgnoreCase)
                || target.Equals("openai", StringComparison.OrdinalIgnoreCase))
            {
                targetMode = CodexModeKind.ChatGptAccount;
            }
            else
            {
                targetMode = CodexModeKind.CustomGateway;
                targetProviderId = target.Equals("api", StringComparison.OrdinalIgnoreCase)
                    || target.Equals("gateway", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : target;
            }
        }

        var isIsolatedTest = !string.IsNullOrWhiteSpace(options.CodexHome);
        var result = await SwitchCoordinator.ExecuteSwitchAsync(
            targetMode,
            targetProviderId,
            restartRunningDesktop: options.RestartDesktop,
            launchDesktopIfClosed: false,
            settings,
            options.CodexHome,
            options.AppDataRoot,
            validateWithCli: options.CliValidate,
            probeNetworkAfter: !options.SkipNetworkProbe,
            isolateGatewayBlocksInAccountMode: true,
            syncRealSystemProcesses: !isIsolatedTest).ConfigureAwait(false);

        var response = new
        {
            success = result.Success,
            message = result.Message,
            activeMode = result.UpdatedStatus.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
            activeProviderId = result.UpdatedStatus.Config.ActiveProviderId,
            activeModel = result.UpdatedStatus.Config.ActiveModel,
            stoppedCcSwitchCount = result.StoppedCcSwitchCount,
            needsChatGptBrowserLogin = result.NeedsChatGptBrowserLogin,
            desktopRestarted = result.DesktopRestarted
        };

        try { writer.WriteLine(JsonSerializer.Serialize(response, jsonOptions)); } catch { }
        return result.Success ? 0 : 1;
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", SwitcherTrayContext.WakePipeName, PipeDirection.Out);
            client.Connect(400);
            client.WriteByte(1);
        }
        catch
        {
        }
    }
}

internal sealed class CliOptions
{
    public bool ShowHelp { get; private set; }
    public bool StartInBackground { get; private set; }
    public bool StatusOnly { get; private set; }
    public bool Toggle { get; private set; }
    public bool RepairSessions { get; private set; }
    public bool CheckQuotaFailover { get; private set; }
    public string? SwitchTarget { get; private set; }
    public string? ImportAuthPath { get; private set; }
    public bool RestartDesktop { get; private set; }
    public bool SkipNetworkProbe { get; private set; }
    public bool SkipQuotaProbe { get; private set; }
    public bool SkipLiveRefresh { get; private set; }
    public bool HotSwitch { get; private set; }
    public bool CliValidate { get; private set; }
    public string? CodexHome { get; private set; }
    public string? AntigravityHome { get; private set; }
    public string? AppDataRoot { get; private set; }

    // Antigravity commands
    public bool AgStatus { get; private set; }
    public string? AgSwitchTarget { get; private set; }
    public bool AgSwitchNext { get; private set; }
    public string? AgImportToken { get; private set; }
    public bool AgImportLocal { get; private set; }
    public bool ImportCockpitAll { get; private set; }
    public bool AgImportCockpit { get; private set; }
    public bool CodexImportCockpit { get; private set; }
    public string? CockpitDataDir { get; private set; }
    public bool AgCheckQuotaFailover { get; private set; }

    // Gemini Quota Relay commands
    public string? GeminiRelayPackWorkspace { get; private set; }
    public string? GeminiRelayCliWorkspace { get; private set; }
    public string? GeminiMcpServeWorkspace { get; private set; }
    public string? AntigravityBrainRoot { get; private set; }
    public string? RelayPrompt { get; private set; }
    public string? RelayApprovalMode { get; private set; }
    public string? RelayModel { get; private set; }
    public int? GeminiMcpPort { get; private set; }

    // Multi-instance commands
    public bool MultiList { get; private set; }
    public string? MultiLaunchId { get; private set; }
    public string? MultiStopId { get; private set; }

    // Token usage commands
    public bool TokenUsage { get; private set; }
    public string? UsageSource { get; private set; }
    public string? UsageRange { get; private set; }
    public string? AntigravityDataDir { get; private set; }

    public bool IsCliCommand => ShowHelp || StatusOnly || Toggle || RepairSessions || CheckQuotaFailover
        || !string.IsNullOrWhiteSpace(SwitchTarget)
        || !string.IsNullOrWhiteSpace(ImportAuthPath)
        || AgStatus || AgSwitchNext || AgImportLocal || AgCheckQuotaFailover
        || ImportCockpitAll || AgImportCockpit || CodexImportCockpit
        || !string.IsNullOrWhiteSpace(AgSwitchTarget)
        || !string.IsNullOrWhiteSpace(AgImportToken)
        || !string.IsNullOrWhiteSpace(GeminiRelayPackWorkspace)
        || !string.IsNullOrWhiteSpace(GeminiRelayCliWorkspace)
        || !string.IsNullOrWhiteSpace(GeminiMcpServeWorkspace)
        || MultiList || !string.IsNullOrWhiteSpace(MultiLaunchId) || !string.IsNullOrWhiteSpace(MultiStopId)
        || TokenUsage;

    public static CliOptions Parse(IReadOnlyList<string> args)
    {
        var opts = new CliOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase)) opts.ShowHelp = true;
            else if (arg.Equals("--background", StringComparison.OrdinalIgnoreCase) || arg.Equals("--silent", StringComparison.OrdinalIgnoreCase)) opts.StartInBackground = true;
            else if (arg.Equals("--status", StringComparison.OrdinalIgnoreCase)) opts.StatusOnly = true;
            else if (arg.Equals("--toggle", StringComparison.OrdinalIgnoreCase)) opts.Toggle = true;
            else if (arg.Equals("--repair-sessions", StringComparison.OrdinalIgnoreCase)) opts.RepairSessions = true;
            else if (arg.Equals("--check-quota-failover", StringComparison.OrdinalIgnoreCase)) opts.CheckQuotaFailover = true;
            else if (arg.Equals("--switch", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.SwitchTarget = args[++i];
            else if (arg.Equals("--import-auth", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.ImportAuthPath = args[++i];
            else if (arg.Equals("--restart-desktop", StringComparison.OrdinalIgnoreCase)) opts.RestartDesktop = true;
            else if (arg.Equals("--hot-switch", StringComparison.OrdinalIgnoreCase)) opts.HotSwitch = true;
            else if (arg.Equals("--no-network-probe", StringComparison.OrdinalIgnoreCase)) opts.SkipNetworkProbe = true;
            else if (arg.Equals("--no-quota-probe", StringComparison.OrdinalIgnoreCase)) opts.SkipQuotaProbe = true;
            else if (arg.Equals("--no-live-refresh", StringComparison.OrdinalIgnoreCase)) opts.SkipLiveRefresh = true;
            else if (arg.Equals("--cli-validate", StringComparison.OrdinalIgnoreCase)) opts.CliValidate = true;
            else if (arg.Equals("--no-cli-validate", StringComparison.OrdinalIgnoreCase)) opts.CliValidate = false;
            else if (arg.Equals("--codex-home", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.CodexHome = args[++i];
            else if (arg.Equals("--ag-home", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.AntigravityHome = args[++i];
            else if (arg.Equals("--appdata", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.AppDataRoot = args[++i];
            else if (arg.Equals("--ag-status", StringComparison.OrdinalIgnoreCase)) opts.AgStatus = true;
            else if (arg.Equals("--ag-switch", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.AgSwitchTarget = args[++i];
            else if (arg.Equals("--ag-switch-next", StringComparison.OrdinalIgnoreCase)) opts.AgSwitchNext = true;
            else if (arg.Equals("--ag-import-token", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.AgImportToken = args[++i];
            else if (arg.Equals("--ag-import-local", StringComparison.OrdinalIgnoreCase)) opts.AgImportLocal = true;
            else if (arg.Equals("--import-cockpit", StringComparison.OrdinalIgnoreCase))
            {
                opts.ImportCockpitAll = true;
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) opts.CockpitDataDir = args[++i];
            }
            else if (arg.Equals("--ag-import-cockpit", StringComparison.OrdinalIgnoreCase))
            {
                opts.AgImportCockpit = true;
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) opts.CockpitDataDir = args[++i];
            }
            else if (arg.Equals("--codex-import-cockpit", StringComparison.OrdinalIgnoreCase))
            {
                opts.CodexImportCockpit = true;
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) opts.CockpitDataDir = args[++i];
            }
            else if (arg.Equals("--cockpit-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.CockpitDataDir = args[++i];
            else if (arg.Equals("--ag-check-quota-failover", StringComparison.OrdinalIgnoreCase)) opts.AgCheckQuotaFailover = true;
            else if (arg.Equals("--multi-list", StringComparison.OrdinalIgnoreCase)) opts.MultiList = true;
            else if (arg.Equals("--multi-launch", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.MultiLaunchId = args[++i];
            else if (arg.Equals("--multi-stop", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.MultiStopId = args[++i];
            else if (arg.Equals("--gemini-relay-pack", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.GeminiRelayPackWorkspace = args[++i];
            else if (arg.Equals("--gemini-relay-cli", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.GeminiRelayCliWorkspace = args[++i];
            else if (arg.Equals("--gemini-mcp-serve", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.GeminiMcpServeWorkspace = args[++i];
            else if (arg.Equals("--ag-brain", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.AntigravityBrainRoot = args[++i];
            else if (arg.Equals("--prompt", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.RelayPrompt = args[++i];
            else if (arg.Equals("--approval-mode", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.RelayApprovalMode = args[++i];
            else if (arg.Equals("--model", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.RelayModel = args[++i];
            else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count && int.TryParse(args[++i], out var p)) opts.GeminiMcpPort = p;
            else if (arg.Equals("--token-usage", StringComparison.OrdinalIgnoreCase)) opts.TokenUsage = true;
            else if (arg.Equals("--source", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.UsageSource = args[++i];
            else if (arg.Equals("--range", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.UsageRange = args[++i];
            else if (arg.Equals("--ag-data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) opts.AntigravityDataDir = args[++i];
        }

        return opts;
    }
}
