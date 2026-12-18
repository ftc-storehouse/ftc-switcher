using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FtcSwitcher;

internal static class Program
{
    private const int AttachParentProcess = -1;
    private static readonly JsonSerializerOptions CliJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    internal static int Main(string[] args)
    {
        // Isolated GPU 3D subprocess fast path (runs BEFORE mutex/settings/elevation so main tray process NEVER loads d3d11.dll!)
        if (args.Length > 0 && string.Equals(args[0], "--gpu-3d-host", StringComparison.OrdinalIgnoreCase))
            return True3D.Gpu3DHostProcess.Run(args);
        if (args.Length > 0 && string.Equals(args[0], "--stream-host", StringComparison.OrdinalIgnoreCase))
            return StreamHostProcess.Run(args);

        // Standalone rehearsal. No tray mutex, saved settings, hotkeys, or account services.
        if (args is ["--dawn-preview"])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            var recipe=True3DCatalog.BuildPresets()[0];
            StyleStudioForm.ShowPerformancePlayer(null,recipe,True3D.AnimeSkillCatalog.ResolveForRecipe(recipe),new SwitcherSettings());
            return 0;
        }
        if (args is ["--aether-playground"])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var playground = new Companion.AetherInteractivePlaygroundForm();
            Application.Run(playground);
            return 0;
        }
        if (args is ["--aether-control"])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var runtime = new Companion.AetherCompanionRuntime();
            using var controlCenter = new Companion.AetherControlCenterForm(
                SwitcherPalette.Current(), UiCornerStyle.CuteRound,
                runtime.BuildControlCenterServices(initialRemoteControlEnabled: false, isExistingUser: true));
            Application.Run(controlCenter);
            return 0;
        }
        if (args is ["--forge-workshop"])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var forge = new Forge.ForgeWorkshopForm(SwitcherPalette.Current());
            Application.Run(forge);
            return 0;
        }

        var parsed = CliOptions.Parse(args);
        if (parsed.IsCliCommand)
        {
            AttachConsole(AttachParentProcess);
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            try { return ExecuteCliAsync(parsed).GetAwaiter().GetResult(); } catch { return 1; }
        }

        var startupSettings = SwitcherSettings.Load(parsed.AppDataRoot);
        if (parsed.StartupBoost || startupSettings.StartupBoostEnabled)
            StartupElevationService.ApplyStartupPriorityBoost(TimeSpan.FromSeconds(5));

        if (!parsed.NoElevate && startupSettings.AlwaysRunAsAdministrator && !StartupElevationService.IsCurrentProcessElevated())
        {
            var forwardArgs = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a).Append("--no-elevate"));
            if (StartupElevationService.TryRelaunchElevated(forwardArgs, out _))
                return 0;
        }

        // Task Scheduler can supply an elevated logon without the interactive
        // user's credential set. Fall back once, without changing startup preferences.
        if (string.IsNullOrWhiteSpace(parsed.AntigravityHome) && string.IsNullOrWhiteSpace(parsed.AppDataRoot)
            && (parsed.NoElevate || StartupElevationService.IsCurrentProcessElevated())
            && AntigravityCredentialStore.CheckDesktopKeyring("startup") == AntigravityCredentialStore.NoLogonSession
            && StartupElevationService.IsCurrentProcessElevated()
            && StartupElevationService.TryRestartInDesktopSession(args))
            return 0;

        TrayIconFactory.EnsureWindowsNotificationIdentity(parsed.AppDataRoot);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogUnhandledException(e.Exception, parsed.AppDataRoot);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) LogUnhandledException(ex, parsed.AppDataRoot); };

        using var mutex = new Mutex(true, @"Local\FtcSwitcher.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            TrySignalExistingInstance(parsed.OpenCloudSyncOnStartup ? (byte)3 : parsed.OpenAccountsOnStartup ? (byte)2 : (byte)1);
            return 0;
        }

        try
        {
            Application.Run(new SwitcherTrayContext(
                parsed.CodexHome, parsed.AppDataRoot, parsed.AntigravityHome,
                showPanelOnStartup: !parsed.StartInBackground && !parsed.OpenAccountsOnStartup,
                openAccountManagerOnStartup: parsed.OpenAccountsOnStartup));
        }
        catch (Exception ex)
        {
            LogUnhandledException(ex, parsed.AppDataRoot);
            MessageBox.Show(
                $"FTC Switcher 启动失败：\n{ex.Message}\n\n详细日志已保存至：\n{Path.Combine(SwitcherSettings.GetAppDataRoot(parsed.AppDataRoot), "crash.log")}",
                "FTC Switcher 启动异常", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { }
    }

    private static void WriteJson(TextWriter writer, object payload)
    {
        try { writer.WriteLine(JsonSerializer.Serialize(payload, CliJson)); } catch { }
    }

    internal static async Task<int> ExecuteCliAsync(CliOptions options, TextWriter? output = null)
    {
        var w = output ?? Console.Out;
        var settings = SwitcherSettings.Load(options.AppDataRoot);

        if (options.ShowHelp)
        {
            w.WriteLine("""
                FtcSwitcher - Codex & 反重力 (Antigravity) 多账号一键切换与多开工具
                用法:
                  FtcSwitcher.exe                                    启动托盘与桌面悬浮胶囊界面
                  FtcSwitcher.exe --accounts                         直接打开账号管理中心（卡片总览界面）
                  --- Codex 命令 ---
                  FtcSwitcher.exe --status                           输出当前 Codex 模式、5h 额度与网关健康状态 JSON
                  FtcSwitcher.exe --switch chatgpt                   切换到 ChatGPT 登录账号模式
                  FtcSwitcher.exe --switch <provider-id>             切换到指定自定义网关 (如 custom / company-gw)
                  FtcSwitcher.exe --toggle                           在 ChatGPT 账号与默认网关间翻转
                  FtcSwitcher.exe --check-quota-failover             检测 Codex 账号额度，受限时自动切号或回退网关
                  FtcSwitcher.exe --import-auth <file>               导入 Codex auth.json 到多账号列表
                  FtcSwitcher.exe --repair-sessions                  解锁 Codex 旧对话并清理跨账号加密块
                  --- 反重力 (Antigravity) 命令 ---
                  FtcSwitcher.exe --ag-check-keyring                 用临时数据检查当前 Windows 会话的凭据读写
                  FtcSwitcher.exe --ag-status                        输出反重力当前账号、额度与已存账号列表 JSON
                  FtcSwitcher.exe --ag-switch <email-or-key>         切换到指定反重力账号（支持 --hot-switch / --restart-desktop）
                  FtcSwitcher.exe --ag-switch-next                   一键切换到剩余额度最高的备用反重力账号
                  FtcSwitcher.exe --ag-import-token <token|json|file> 批量导入 refresh_token / JSON 账号
                  FtcSwitcher.exe --ag-import-local                  扫描本机凭据库与 state.vscdb 导入反重力账号
                  FtcSwitcher.exe --import-cockpit [--cockpit-dir]   从 Cockpit Tools (~/.cockpit_tools) 导入全部反重力与 Codex 账号
                  FtcSwitcher.exe --ag-import-cockpit [--cockpit-dir] 仅从 Cockpit Tools 导入反重力账号
                  FtcSwitcher.exe --codex-import-cockpit [--cockpit-dir] 仅从 Cockpit Tools 导入 Codex 账号
                  FtcSwitcher.exe --ag-check-quota-failover          检测反重力额度，为 0% 时自动切换最佳账号
                  --- 反重力 → Gemini 额度接力命令 ---
                  FtcSwitcher.exe --gemini-relay-pack <workspace>    提取反重力最近会话与 Git 状态并脱敏生成 HANDOFF.md
                  FtcSwitcher.exe --gemini-relay-cli <workspace>     打包上下文并启动 Gemini CLI 接力继续执行任务
                  FtcSwitcher.exe --gemini-mcp-serve <workspace>     启动零依赖本地 HTTP MCP 桥供 Gemini 网页版读写目录
                  --- Token 使用量统计命令 ---
                  FtcSwitcher.exe --token-usage                      输出近 30 天反重力与 Codex Token 用量 JSON（支持 --source / --range）
                  --- 应用多开命令 ---
                  FtcSwitcher.exe --multi-list                       列出已配置的多开实例及运行状态
                  FtcSwitcher.exe --multi-launch <instance-id>       启动或置顶指定多开实例
                  FtcSwitcher.exe --multi-stop <instance-id>         停止指定多开实例
                  --- 手机远程控制 (Orca 模式) ---
                  FtcSwitcher.exe --mobile-serve [--port 8790] [--tunnel] 启动手机远程控制网关并输出配对码与访问地址
                  --- 云同步与个人记忆中心 ---
                  FtcSwitcher.exe --cloud-status                     输出 Google 云账号、Notion 与各 Agent 资产状态 JSON
                  FtcSwitcher.exe --cloud-sync [--direction auto|push|pull] 执行一次云端同步与个人记忆注入
                  FtcSwitcher.exe --memory-list                      输出当前「关于我的记忆」条目列表 JSON
                  FtcSwitcher.exe --memory-add --category <cat> --title <t> --content <c> 新增个人记忆并立即注入各 Agent
                  FtcSwitcher.exe --memory-inject                    将个人记忆无损注入所有已启用的 Agent 规则文件
                  --- 管理员零延迟开机自启 ---
                  FtcSwitcher.exe --startup-status                   查看当前开机自启模式、权限级别与 CPU 优先级 JSON
                  FtcSwitcher.exe --install-startup-task             注册管理员零延迟任务计划（ONLOGON 0s · Priority=1）
                  FtcSwitcher.exe --remove-startup-task              移除管理员开机自启任务计划
                """);
            return 0;
        }

        if (options.AgCheckKeyring)
        {
            var code = AntigravityCredentialStore.ProbeWindowsCredentialStore();
            WriteJson(w, new { success = code == 0, elevated = StartupElevationService.IsCurrentProcessElevated(),
                win32 = code, message = AntigravityCredentialStore.DescribeCredentialError(code) });
            return code == 0 ? 0 : 1;
        }

        if (options.StartupStatus)
        {
            var st = StartupElevationService.QueryStatus(Environment.ProcessPath);
            WriteJson(w, new { st.Enabled, mode = st.Mode.ToString(), st.IsCurrentProcessElevated, st.CurrentPriorityClass, st.TaskName, st.ExecutablePath, st.Message });
            return 0;
        }

        if (options.InstallStartupTask)
        {
            var exe = !string.IsNullOrWhiteSpace(options.StartupExeOverride) ? options.StartupExeOverride : (Environment.ProcessPath ?? Application.ExecutablePath);
            var ok = StartupElevationService.EnableElevatedStartup(exe, out var msg, allowUacPrompt: false);
            WriteJson(w, new { success = ok, message = msg, executablePath = exe });
            return ok ? 0 : 1;
        }

        if (options.RemoveStartupTask)
        {
            var ok = StartupElevationService.DisableElevatedStartup(out var msg, allowUacPrompt: false);
            WriteJson(w, new { success = ok, message = msg });
            return ok ? 0 : 1;
        }

        if (options.CloudStatus)
        {
            var cfg = CloudSyncConfig.Load(options.AppDataRoot);
            var acc = GoogleCloudAuthService.LoadAccount(options.AppDataRoot);
            var mem = PersonalMemoryService.Load(options.AppDataRoot);
            var agents = AgentSyncAdapters.InspectAgents(cfg);
            WriteJson(w, new
            {
                signedIn = acc is not null,
                email = acc?.Email,
                displayName = acc?.DisplayName,
                oauthClientConfigured = GoogleCloudAuthService.LoadOAuthClientConfig(options.AppDataRoot)?.IsValid == true,
                encryptMcpSecrets = cfg.EncryptMcpSecrets,
                passphraseUnlocked = CloudSyncCrypto.TryGetCachedPassphraseKey(cfg, out _),
                notionEnabled = cfg.Notion.Enabled,
                notionConfigured = cfg.Notion.IsConfigured,
                autoSyncOnStartup = cfg.AutoSyncOnStartup,
                lastSyncUtc = settings.CloudSyncLastUtc,
                lastSyncSummary = settings.CloudSyncLastSummary,
                memoryActiveCount = mem.Entries.Count(e => !e.Deleted && e.Enabled),
                memoryTotalCount = mem.Entries.Count(e => !e.Deleted),
                agents = agents.Select(a => new
                {
                    id = a.Descriptor.Id,
                    name = a.Descriptor.DisplayName,
                    detected = a.IsDetected,
                    enabled = a.IsEnabled,
                    skillCount = a.SkillCount,
                    hasMcp = a.HasMcpConfig,
                    nativeMemoryFiles = a.NativeMemoryFileCount
                })
            });
            return 0;
        }

        if (options.CloudSync)
        {
            var dir = (options.CloudSyncDirection ?? "auto").Trim().ToLowerInvariant() switch
            {
                "push" => CloudSyncDirection.Push,
                "pull" => CloudSyncDirection.Pull,
                _ => CloudSyncDirection.Auto
            };
            var res = await CloudSyncEngine.SyncAsync(dir, trigger: "cli", onProgress: null, ct: CancellationToken.None, appDataOverride: options.AppDataRoot).ConfigureAwait(false);
            WriteJson(w, new
            {
                res.Success, res.Message, res.UploadedCount, res.DownloadedCount, res.MergedCount, res.ConflictCount,
                res.NotionPulledCount, res.NotionPushedCount, res.NeedsPassphraseUnlock, res.SnapshotId,
                injectedTargets = res.InjectedTargets,
                skippedLargeFilesCount = res.SkippedLargeFiles.Count
            });
            return res.Success ? 0 : 1;
        }

        if (options.MemoryList)
        {
            var mem = PersonalMemoryService.Load(options.AppDataRoot);
            WriteJson(w, new
            {
                updatedUtc = mem.UpdatedUtc,
                entries = mem.Entries.Where(e => !e.Deleted).Select(e => new
                {
                    e.Id, category = e.Category.ToString(), categoryLabel = PersonalMemoryService.GetCategoryDisplayName(e.Category),
                    e.Title, e.Content, e.Tags, e.Pinned, e.Enabled, e.UpdatedUtc, e.Source
                })
            });
            return 0;
        }

        if (options.MemoryAdd)
        {
            if (string.IsNullOrWhiteSpace(options.MemoryTitle) && string.IsNullOrWhiteSpace(options.MemoryContent))
            {
                WriteJson(w, new { success = false, message = "请提供 --title 或 --content。" });
                return 1;
            }
            var mem = PersonalMemoryService.Load(options.AppDataRoot);
            var cfg = CloudSyncConfig.Load(options.AppDataRoot);
            var tags = (options.MemoryTags ?? string.Empty).Split([',', '，'], StringSplitOptions.RemoveEmptyEntries);
            var entry = PersonalMemoryService.UpsertEntry(
                mem, null, PersonalMemoryService.ParseCategory(options.MemoryCategory),
                options.MemoryTitle ?? string.Empty, options.MemoryContent ?? string.Empty,
                tags, options.MemoryPinned, enabled: true, source: "cli");
            PersonalMemoryService.Save(mem, options.AppDataRoot);
            var injected = PersonalMemoryService.InjectIntoAllEnabledAgents(mem, cfg);
            WriteJson(w, new { success = true, id = entry.Id, title = entry.Title, injectedTargets = injected });
            return 0;
        }

        if (options.MemoryInject)
        {
            var mem = PersonalMemoryService.Load(options.AppDataRoot);
            var cfg = CloudSyncConfig.Load(options.AppDataRoot);
            PersonalMemoryService.Save(mem, options.AppDataRoot);
            var injected = PersonalMemoryService.InjectIntoAllEnabledAgents(mem, cfg);
            WriteJson(w, new { success = true, injectedCount = injected.Count, injectedTargets = injected });
            return 0;
        }

        if (options.TokenUsage)
        {
            var u = TokenUsageService.QueryUsage(TokenUsageService.ParseSourceFilter(options.UsageSource), TokenUsageService.ParseRangePreset(options.UsageRange),
                antigravityDataDirOverride: options.AntigravityDataDir, codexHomeOverride: options.CodexHome, appDataOverride: options.AppDataRoot);
            WriteJson(w, new
            {
                source = u.Source.ToString().ToLowerInvariant(), range = u.Range.ToString().ToLowerInvariant(), isHourly = u.IsHourly,
                startDate = u.StartDateLocal.ToString("yyyy-MM-dd"), endDate = u.EndDateLocal.ToString("yyyy-MM-dd"),
                totals = new
                {
                    inputTokens = u.Totals.InputTokens, outputTokens = u.Totals.OutputTokens, thinkingTokens = u.Totals.ThinkingTokens,
                    cacheReadTokens = u.Totals.CacheReadTokens, cacheWriteTokens = u.Totals.CacheWriteTokens, totalTokens = u.Totals.TotalTokens,
                    totalFormatted = TokenUsageService.FormatCompactTokens(u.Totals.TotalTokens, 2), cacheHitRatePercent = u.Totals.CacheHitRatePercent,
                    turns = u.TotalTurns, sessions = u.TotalSessions, activeDays = u.ActiveDays,
                    estimatedCostUsd = u.EstimatedCostUsd, cacheSavingsUsd = u.CacheSavingsUsd
                },
                scan = new { filesScanned = u.FilesScanned, cacheHits = u.CacheHits, durationMs = u.ScanDurationMs },
                series = u.Series.Select(p => new
                {
                    key = p.BucketKey, label = p.Label, date = p.DateKey, inputTokens = p.Tokens.InputTokens, outputTokens = p.Tokens.OutputTokens,
                    thinkingTokens = p.Tokens.ThinkingTokens, cacheTokens = p.Tokens.CacheTokens, totalTokens = p.Tokens.TotalTokens,
                    turns = p.TurnCount, sessions = p.SessionCount, estimatedCostUsd = p.EstimatedCostUsd
                }),
                byModel = u.ByModel.Select(m => new
                {
                    modelId = m.ModelId, displayName = m.DisplayName, source = m.SourceTag, sharePercent = m.SharePercent,
                    totalTokens = m.Tokens.TotalTokens, inputTokens = m.Tokens.InputTokens, thinkingTokens = m.Tokens.ThinkingTokens,
                    outputTokens = m.Tokens.OutputTokens, cacheTokens = m.Tokens.CacheTokens,
                    turns = m.TurnCount, sessions = m.SessionCount, estimatedCostUsd = m.EstimatedCostUsd
                })
            });
            return 0;
        }

        if (options.AgStatus)
        {
            var iso = !string.IsNullOrWhiteSpace(options.AntigravityHome);
            var ag = await AntigravitySwitchCoordinator.QueryStatusAsync(settings, options.AntigravityHome, options.AppDataRoot,
                probeQuotaLive: !options.SkipQuotaProbe && !iso, checkRealProcesses: !iso, isManualProbe: true).ConfigureAwait(false);
            WriteJson(w, new
            {
                isDesktopRunning = ag.IsDesktopRunning, clientLabel = ag.ClientLabel, isHealthy = ag.IsHealthy, hasUsableLocalCredential = ag.HasUsableLocalCredential,
                activeAccount = ag.ActiveAccount is null ? null : new { ag.ActiveAccount.AccountKey, ag.ActiveAccount.Email, ag.ActiveAccount.SubscriptionTier, ag.ActiveAccount.ProjectId, ag.ActiveAccount.IsForbidden, ag.ActiveAccount.ForbiddenReason },
                activeQuota = ag.ActiveQuota is null ? null : new { ag.ActiveQuota.EffectiveFiveHourRemainingPercent, ag.ActiveQuota.EffectiveWeeklyRemainingPercent, ag.ActiveQuota.EffectivePrimaryRemainingPercent, ag.ActiveQuota.IsQuotaExhausted, summary = ag.ActiveQuota.FormatDetailedSummary() },
                savedAccounts = ag.SavedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier, a.IsSelected, a.IsForbidden })
            });
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.AgImportToken))
        {
            var raw = options.AgImportToken.Trim();
            var r = File.Exists(raw)
                ? await AntigravitySwitchCoordinator.ImportFromFileAsync(raw, settings, options.AppDataRoot, fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false)
                : await AntigravitySwitchCoordinator.ImportFromTextAsync(raw, AntigravityOAuthService.StandardClientKey, settings, options.AppDataRoot, fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);
            WriteJson(w, new { success = r.ImportedCount > 0, totalCandidates = r.TotalCandidates, importedCount = r.ImportedCount, failedCount = r.FailedCount, lastError = r.LastError, accounts = r.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier }) });
            return r.ImportedCount > 0 ? 0 : 1;
        }

        if (options.ImportCockpitAll || options.AgImportCockpit || options.CodexImportCockpit)
            return await ExecuteCockpitImportCliAsync(options, settings, w).ConfigureAwait(false);

        if (options.AgImportLocal)
        {
            var r = await AntigravitySwitchCoordinator.ImportFromLocalClientAsync(settings, options.AntigravityHome, options.AppDataRoot, fetchLiveTokenAndQuota: !options.SkipLiveRefresh).ConfigureAwait(false);
            WriteJson(w, new { success = r.ImportedCount > 0, importedCount = r.ImportedCount, failedCount = r.FailedCount, lastError = r.LastError, accounts = r.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier }) });
            return r.ImportedCount > 0 ? 0 : 1;
        }

        if (options.AgSwitchNext || !string.IsNullOrWhiteSpace(options.AgSwitchTarget))
        {
            var iso = !string.IsNullOrWhiteSpace(options.AntigravityHome);
            var target = options.AgSwitchTarget;
            if (options.AgSwitchNext)
            {
                var st = await AntigravitySwitchCoordinator.QueryStatusAsync(settings, options.AntigravityHome, options.AppDataRoot, probeQuotaLive: false, checkRealProcesses: !iso).ConfigureAwait(false);
                target = st.GetBestStandbyAccount()?.AccountKey;
                if (string.IsNullOrWhiteSpace(target)) { WriteJson(w, new { success = false, message = "未找到可用的备用反重力账号。" }); return 1; }
            }
            var sw = await AntigravitySwitchCoordinator.ExecuteSwitchAsync(target!, preferHotSwitch: options.HotSwitch || settings.PreferHotSwitchAntigravity,
                restartRunningDesktop: options.RestartDesktop || options.HotSwitch, launchDesktopIfClosed: false, settings: settings,
                antigravityHomeOverride: options.AntigravityHome, appDataOverride: options.AppDataRoot, refreshTokenBeforeSwitch: !options.SkipLiveRefresh, syncRealSystemProcesses: !iso).ConfigureAwait(false);
            WriteJson(w, new { success = sw.Success, message = sw.Message, hotSwitched = sw.HotSwitched, desktopRestarted = sw.DesktopRestarted, activeEmail = sw.UpdatedStatus.ActiveAccount?.Email });
            return sw.Success ? 0 : 1;
        }

        if (options.AgCheckQuotaFailover)
        {
            var iso = !string.IsNullOrWhiteSpace(options.AntigravityHome);
            var fo = await AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(settings, preferHotSwitch: options.HotSwitch || settings.PreferHotSwitchAntigravity,
                restartRunningDesktop: options.RestartDesktop || options.HotSwitch, antigravityHomeOverride: options.AntigravityHome, appDataOverride: options.AppDataRoot, syncRealSystemProcesses: !iso).ConfigureAwait(false);
            WriteJson(w, new { triggered = fo.Triggered, switched = fo.Switched, targetEmail = fo.TargetEmail, message = fo.Message });
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.GeminiRelayPackWorkspace))
        {
            var p = GeminiRelayService.BuildAndWriteHandoffPacket(options.GeminiRelayPackWorkspace,
                GeminiRelayService.DiscoverRecentAntigravitySessions(1, options.AntigravityBrainRoot).FirstOrDefault(), options.RelayPrompt, writeFile: true);
            WriteJson(w, new { success = true, workspacePath = p.WorkspacePath, handoffPath = p.HandoffFilePath, sourceConversationId = p.SourceConversationId, estimatedTokens = p.EstimatedTokens, redactedSecretCount = p.RedactedSecretCount });
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.GeminiRelayCliWorkspace))
        {
            var r = GeminiRelayService.LaunchGeminiCliInteractiveRelay(options.GeminiRelayCliWorkspace,
                GeminiRelayService.DiscoverRecentAntigravitySessions(1, options.AntigravityBrainRoot).FirstOrDefault(),
                options.RelayPrompt, options.RelayApprovalMode ?? settings.GeminiRelayApprovalMode, options.RelayModel ?? settings.GeminiRelayModel);
            WriteJson(w, new { success = r.Success, message = r.Message, spawnedPid = r.SpawnedPid, handoffPath = r.Packet?.HandoffFilePath });
            return r.Success ? 0 : 1;
        }

        if (!string.IsNullOrWhiteSpace(options.GeminiMcpServeWorkspace))
        {
            using var srv = new GeminiWebMcpServer();
            srv.SetMountedWorkspaces([options.GeminiMcpServeWorkspace]);
            var (ok, msg) = srv.Start(options.GeminiMcpPort ?? settings.GeminiMcpPort);
            WriteJson(w, new { success = ok, message = msg, endpoint = srv.LocalEndpointUrl, workspaces = srv.GetMountedWorkspaces() });
            if (!ok) return 1;
            using var stopCts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopCts.Cancel(); };
            try { await Task.Delay(Timeout.Infinite, stopCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            return 0;
        }

        if (options.MobileServe)
        {
            using var agents = new MobileAgentSessionManager(options.AppDataRoot, options.CodexHome);
            using var srv = new MobileRemoteServer(settings, agents, options.CodexHome, options.AntigravityHome, options.AppDataRoot);
            var (ok, msg) = srv.Start(options.GeminiMcpPort ?? settings.MobileRemotePort, allowLan: settings.MobileRemoteAllowLan);
            string? tunnelMsg = null;
            if (ok && options.MobileTunnel)
            {
                var (_, tm) = srv.StartCloudflareTunnel();
                tunnelMsg = tm;
                var deadline = DateTime.UtcNow.AddSeconds(12);
                while (string.IsNullOrWhiteSpace(srv.PublicTunnelUrl) && DateTime.UtcNow < deadline && srv.IsTunnelRunning)
                    await Task.Delay(250).ConfigureAwait(false);
            }
            WriteJson(w, new
            {
                success = ok, message = msg, tunnelMessage = tunnelMsg,
                localUrl = srv.LocalUrl, lanUrl = srv.LanUrl, publicUrl = srv.PublicTunnelUrl,
                pairingUrl = srv.GetPairingUrl(), pairingPin = srv.PairingPin,
                agentClis = MobileAgentSessionManager.DetectInstalledAgents().Select(c => new { c.Id, c.Label, c.Installed })
            });
            if (!ok) return 1;
            using var stopCts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopCts.Cancel(); };
            try { await Task.Delay(Timeout.Infinite, stopCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            return 0;
        }

        if (options.MultiList)
        {
            var views = MultiInstanceManager.ListRuntimeViews(options.AppDataRoot);
            WriteJson(w, new
            {
                count = views.Count, runningCount = views.Count(v => v.IsRunning),
                instances = views.Select(v => new { v.Profile.InstanceId, appKind = v.Profile.AppKind.ToString().ToLowerInvariant(), v.Profile.Name, v.BindingSummary, v.IsRunning, v.RunningPid, v.Profile.UserDataDir })
            });
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(options.MultiLaunchId))
        {
            var r = await MultiInstanceManager.LaunchInstanceAsync(options.MultiLaunchId, settings, options.CodexHome, options.AppDataRoot).ConfigureAwait(false);
            WriteJson(w, new { success = r.Success, message = r.Message, pid = r.LaunchedPid });
            return r.Success ? 0 : 1;
        }

        if (!string.IsNullOrWhiteSpace(options.MultiStopId))
        {
            var r = MultiInstanceManager.StopInstance(options.MultiStopId, options.AppDataRoot);
            WriteJson(w, new { success = r.Success, message = r.Message });
            return r.Success ? 0 : 1;
        }

        return await ExecuteCodexCliAsync(options, settings, w).ConfigureAwait(false);
    }

    private static async Task<int> ExecuteCockpitImportCliAsync(CliOptions o, SwitcherSettings settings, TextWriter w)
    {
        if (o.ImportCockpitAll)
        {
            var c = await CockpitToolsImporter.ImportAllAsync(settings, o.CodexHome, o.CockpitDataDir, o.AppDataRoot, fetchLiveTokenAndQuota: !o.SkipLiveRefresh).ConfigureAwait(false);
            WriteJson(w, new
            {
                success = c.TotalImported > 0, dataDir = c.DataDir, totalImported = c.TotalImported,
                antigravity = new { totalCandidates = c.Antigravity.TotalCandidates, importedCount = c.Antigravity.ImportedCount, failedCount = c.Antigravity.FailedCount, lastError = c.Antigravity.LastError, accounts = c.Antigravity.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier }) },
                codex = new { totalCandidates = c.Codex.TotalCandidates, importedCount = c.Codex.ImportedCount, skippedCount = c.Codex.SkippedCount, lastError = c.Codex.LastError, accounts = c.Codex.ImportedLabels }
            });
            return c.TotalImported > 0 ? 0 : 1;
        }
        if (o.AgImportCockpit)
        {
            var r = await CockpitToolsImporter.ImportAntigravityAccountsAsync(settings, o.CockpitDataDir, o.AppDataRoot, fetchLiveTokenAndQuota: !o.SkipLiveRefresh).ConfigureAwait(false);
            WriteJson(w, new { success = r.ImportedCount > 0, totalCandidates = r.TotalCandidates, importedCount = r.ImportedCount, failedCount = r.FailedCount, lastError = r.LastError, accounts = r.ImportedAccounts.Select(a => new { a.AccountKey, a.Email, a.SubscriptionTier }) });
            return r.ImportedCount > 0 ? 0 : 1;
        }
        var cx = CockpitToolsImporter.ImportCodexAccounts(CodexConfigService.ResolveCodexHome(o.CodexHome), settings, o.CockpitDataDir, o.AppDataRoot);
        WriteJson(w, new { success = cx.ImportedCount > 0, totalCandidates = cx.TotalCandidates, importedCount = cx.ImportedCount, skippedCount = cx.SkippedCount, lastError = cx.LastError, accounts = cx.ImportedLabels });
        return cx.ImportedCount > 0 ? 0 : 1;
    }

    private static async Task<int> ExecuteCodexCliAsync(CliOptions o, SwitcherSettings settings, TextWriter w)
    {
        if (o.CheckQuotaFailover)
        {
            var fo = await SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(settings, restartRunningDesktop: o.RestartDesktop, o.CodexHome, o.AppDataRoot, syncRealSystemProcesses: string.IsNullOrWhiteSpace(o.CodexHome)).ConfigureAwait(false);
            WriteJson(w, new
            {
                triggered = fo.Triggered, switched = fo.Switched,
                switchedToMode = fo.SwitchedToMode switch { CodexModeKind.CustomGateway => "gateway", CodexModeKind.ChatGptAccount => "chatgpt", _ => null },
                target = fo.TargetIdentifier, message = fo.Message,
                activeMode = fo.Status.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
                activeProviderId = fo.Status.Config.ActiveProviderId
            });
            return 0;
        }

        if (o.RepairSessions)
        {
            var snap = CodexConfigService.ReadSnapshot(o.CodexHome, o.AppDataRoot);
            CodexAuthVault.InspectAndSyncBackup(snap.CodexHome, o.AppDataRoot, allowEmbeddedSeed: null, settings);
            var targetProv = snap.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(snap.ActiveProviderId) ? snap.ActiveProviderId : "openai";
            int cleaned = 0; bool restarted = false;
            if (o.RestartDesktop)
                restarted = (await CodexDesktopController.RestartOrLaunchCodexDesktopAsync(false, () => cleaned = CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, targetProv)).ConfigureAwait(false)).Launched;
            else
                cleaned = CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, targetProv);
            WriteJson(w, new { success = true, repairedRolloutFiles = cleaned, targetProvider = targetProv, desktopRestarted = restarted });
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(o.ImportAuthPath))
        {
            var home = CodexConfigService.ResolveCodexHome(o.CodexHome);
            var ok = CodexAuthVault.TryImportAuthFile(o.ImportAuthPath, home, CodexConfigService.ReadSnapshot(home, o.AppDataRoot).ActiveMode, o.AppDataRoot, out var msg, settings);
            var sum = CodexAuthVault.InspectAndSyncBackup(home, o.AppDataRoot, allowEmbeddedSeed: null, settings);
            WriteJson(w, new { success = ok, message = msg, savedAccountsCount = sum.SavedAccounts?.Count ?? 0, selectedAccountKey = sum.SelectedAccountKey });
            return ok ? 0 : 1;
        }

        if (o.StatusOnly)
        {
            var r = await SwitchCoordinator.QueryStatusAsync(settings, o.CodexHome, o.AppDataRoot, probeNetwork: !o.SkipNetworkProbe, probeQuotaLive: !o.SkipQuotaProbe).ConfigureAwait(false);
            WriteJson(w, new
            {
                activeMode = r.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
                activeProviderId = r.Config.ActiveProviderId, activeModel = r.Config.ActiveModel, reasoningEffort = r.Config.ReasoningEffort,
                codexHome = r.Config.CodexHome, isDesktopRunning = r.IsDesktopRunning, isHealthy = r.IsCurrentModeHealthy, autoFailoverOnQuotaZero = settings.AutoFailoverOnQuotaZero,
                account = new { r.Account.IsLoggedIn, r.Account.IsExpired, r.Account.Email, r.Account.PlanType, r.Account.HasVaultBackup, savedAccountsCount = r.Account.SavedAccounts?.Count ?? 0, r.Account.StatusText },
                quota = r.ActiveQuota is null ? null : new
                {
                    fiveHourRemainingPercent = r.ActiveQuota.EffectiveFiveHourRemainingPercent, fiveHourUsedPercent = r.ActiveQuota.FiveHourUsedPercent,
                    fiveHourResetsAtUnix = r.ActiveQuota.FiveHourResetsAtUnix,
                    weeklyRemainingPercent = r.ActiveQuota.EffectiveWeeklyRemainingPercent is { } wk ? Math.Round(wk, 1) : (double?)null,
                    isQuotaExhausted = r.ActiveQuota.IsQuotaExhausted, summary = r.ActiveQuota.FormatDetailedSummary()
                },
                gateways = r.Gateways.Select(g => new { g.ProviderId, g.DisplayName, g.BaseUrl, g.EnvKeyName, g.EnvKeyPresent, g.EndpointReachable, g.LatencyMs, g.StatusText })
            });
            return 0;
        }

        CodexModeKind mode; string? provId = null;
        if (o.Toggle)
        {
            var cur = CodexConfigService.ReadSnapshot(o.CodexHome, o.AppDataRoot);
            mode = cur.ActiveMode == CodexModeKind.CustomGateway ? CodexModeKind.ChatGptAccount : CodexModeKind.CustomGateway;
            if (mode == CodexModeKind.CustomGateway) provId = SwitchCoordinator.SelectDefaultGatewayId(cur, settings);
        }
        else
        {
            var t = o.SwitchTarget?.Trim() ?? "";
            if (t.Equals("chatgpt", StringComparison.OrdinalIgnoreCase) || t.Equals("account", StringComparison.OrdinalIgnoreCase) || t.Equals("openai", StringComparison.OrdinalIgnoreCase))
                mode = CodexModeKind.ChatGptAccount;
            else
            {
                mode = CodexModeKind.CustomGateway;
                provId = t.Equals("api", StringComparison.OrdinalIgnoreCase) || t.Equals("gateway", StringComparison.OrdinalIgnoreCase) ? null : t;
            }
        }

        var sw = await SwitchCoordinator.ExecuteSwitchAsync(mode, provId, restartRunningDesktop: o.RestartDesktop, launchDesktopIfClosed: false,
            settings, o.CodexHome, o.AppDataRoot, validateWithCli: o.CliValidate, probeNetworkAfter: !o.SkipNetworkProbe,
            isolateGatewayBlocksInAccountMode: true, syncRealSystemProcesses: string.IsNullOrWhiteSpace(o.CodexHome)).ConfigureAwait(false);
        WriteJson(w, new
        {
            success = sw.Success, message = sw.Message,
            activeMode = sw.UpdatedStatus.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
            activeProviderId = sw.UpdatedStatus.Config.ActiveProviderId, activeModel = sw.UpdatedStatus.Config.ActiveModel,
            stoppedCcSwitchCount = sw.StoppedCcSwitchCount, needsChatGptBrowserLogin = sw.NeedsChatGptBrowserLogin, desktopRestarted = sw.DesktopRestarted
        });
        return sw.Success ? 0 : 1;
    }

    private static void TrySignalExistingInstance(byte command = 1)
    {
        StartupElevationService.TrySendWakeByte(SwitcherTrayContext.WakePipeName, command, 400);
    }
}

internal sealed class CliOptions
{
    public bool ShowHelp { get; private set; }
    public bool StartInBackground { get; private set; }
    public bool OpenAccountsOnStartup { get; private set; }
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
    public bool AgStatus { get; private set; }
    public bool AgCheckKeyring { get; private set; }
    public string? AgSwitchTarget { get; private set; }
    public bool AgSwitchNext { get; private set; }
    public string? AgImportToken { get; private set; }
    public bool AgImportLocal { get; private set; }
    public bool ImportCockpitAll { get; private set; }
    public bool AgImportCockpit { get; private set; }
    public bool CodexImportCockpit { get; private set; }
    public string? CockpitDataDir { get; private set; }
    public bool AgCheckQuotaFailover { get; private set; }
    public string? GeminiRelayPackWorkspace { get; private set; }
    public string? GeminiRelayCliWorkspace { get; private set; }
    public string? GeminiMcpServeWorkspace { get; private set; }
    public string? AntigravityBrainRoot { get; private set; }
    public string? RelayPrompt { get; private set; }
    public string? RelayApprovalMode { get; private set; }
    public string? RelayModel { get; private set; }
    public int? GeminiMcpPort { get; private set; }
    public bool MultiList { get; private set; }
    public string? MultiLaunchId { get; private set; }
    public string? MultiStopId { get; private set; }
    public bool TokenUsage { get; private set; }
    public string? UsageSource { get; private set; }
    public string? UsageRange { get; private set; }
    public string? AntigravityDataDir { get; private set; }
    public bool MobileServe { get; private set; }
    public bool MobileTunnel { get; private set; }
    public bool OpenCloudSyncOnStartup { get; private set; }
    public bool StartupBoost { get; private set; }
    public bool NoElevate { get; private set; }
    public bool StartupStatus { get; private set; }
    public bool InstallStartupTask { get; private set; }
    public bool RemoveStartupTask { get; private set; }
    public string? StartupExeOverride { get; private set; }
    public bool CloudStatus { get; private set; }
    public bool CloudSync { get; private set; }
    public string? CloudSyncDirection { get; private set; }
    public bool MemoryList { get; private set; }
    public bool MemoryAdd { get; private set; }
    public bool MemoryInject { get; private set; }
    public string? MemoryCategory { get; private set; }
    public string? MemoryTitle { get; private set; }
    public string? MemoryContent { get; private set; }
    public string? MemoryTags { get; private set; }
    public bool MemoryPinned { get; private set; }

    public bool IsCliCommand => ShowHelp || StatusOnly || Toggle || RepairSessions || CheckQuotaFailover
        || !string.IsNullOrWhiteSpace(SwitchTarget) || !string.IsNullOrWhiteSpace(ImportAuthPath)
        || AgStatus || AgCheckKeyring || AgSwitchNext || AgImportLocal || AgCheckQuotaFailover
        || ImportCockpitAll || AgImportCockpit || CodexImportCockpit
        || !string.IsNullOrWhiteSpace(AgSwitchTarget) || !string.IsNullOrWhiteSpace(AgImportToken)
        || !string.IsNullOrWhiteSpace(GeminiRelayPackWorkspace) || !string.IsNullOrWhiteSpace(GeminiRelayCliWorkspace) || !string.IsNullOrWhiteSpace(GeminiMcpServeWorkspace)
        || MultiList || !string.IsNullOrWhiteSpace(MultiLaunchId) || !string.IsNullOrWhiteSpace(MultiStopId) || TokenUsage || MobileServe
        || StartupStatus || InstallStartupTask || RemoveStartupTask
        || CloudStatus || CloudSync || MemoryList || MemoryAdd || MemoryInject;

    public static CliOptions Parse(IReadOnlyList<string> args)
    {
        var o = new CliOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string? Next() => i + 1 < args.Count ? args[++i] : null;
            string? NextOptDir() => i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;

            switch (args[i].ToLowerInvariant())
            {
                case "--help" or "-h": o.ShowHelp = true; break;
                case "--background" or "--silent": o.StartInBackground = true; break;
                case "--accounts" or "--dashboard": o.OpenAccountsOnStartup = true; break;
                case "--status": o.StatusOnly = true; break;
                case "--toggle": o.Toggle = true; break;
                case "--repair-sessions": o.RepairSessions = true; break;
                case "--check-quota-failover": o.CheckQuotaFailover = true; break;
                case "--switch": o.SwitchTarget = Next(); break;
                case "--import-auth": o.ImportAuthPath = Next(); break;
                case "--restart-desktop": o.RestartDesktop = true; break;
                case "--hot-switch": o.HotSwitch = true; break;
                case "--no-network-probe": o.SkipNetworkProbe = true; break;
                case "--no-quota-probe": o.SkipQuotaProbe = true; break;
                case "--no-live-refresh": o.SkipLiveRefresh = true; break;
                case "--cli-validate": o.CliValidate = true; break;
                case "--no-cli-validate": o.CliValidate = false; break;
                case "--codex-home": o.CodexHome = Next(); break;
                case "--ag-home": o.AntigravityHome = Next(); break;
                case "--appdata": o.AppDataRoot = Next(); break;
                case "--ag-status": o.AgStatus = true; break;
                case "--ag-check-keyring": o.AgCheckKeyring = true; break;
                case "--ag-switch": o.AgSwitchTarget = Next(); break;
                case "--ag-switch-next": o.AgSwitchNext = true; break;
                case "--ag-import-token": o.AgImportToken = Next(); break;
                case "--ag-import-local": o.AgImportLocal = true; break;
                case "--import-cockpit": o.ImportCockpitAll = true; o.CockpitDataDir = NextOptDir() ?? o.CockpitDataDir; break;
                case "--ag-import-cockpit": o.AgImportCockpit = true; o.CockpitDataDir = NextOptDir() ?? o.CockpitDataDir; break;
                case "--codex-import-cockpit": o.CodexImportCockpit = true; o.CockpitDataDir = NextOptDir() ?? o.CockpitDataDir; break;
                case "--cockpit-dir": o.CockpitDataDir = Next(); break;
                case "--ag-check-quota-failover": o.AgCheckQuotaFailover = true; break;
                case "--multi-list": o.MultiList = true; break;
                case "--multi-launch": o.MultiLaunchId = Next(); break;
                case "--multi-stop": o.MultiStopId = Next(); break;
                case "--gemini-relay-pack": o.GeminiRelayPackWorkspace = Next(); break;
                case "--gemini-relay-cli": o.GeminiRelayCliWorkspace = Next(); break;
                case "--gemini-mcp-serve": o.GeminiMcpServeWorkspace = Next(); break;
                case "--ag-brain": o.AntigravityBrainRoot = Next(); break;
                case "--prompt": o.RelayPrompt = Next(); break;
                case "--approval-mode": o.RelayApprovalMode = Next(); break;
                case "--model": o.RelayModel = Next(); break;
                case "--port": if (int.TryParse(Next(), out var p)) o.GeminiMcpPort = p; break;
                case "--token-usage": o.TokenUsage = true; break;
                case "--source": o.UsageSource = Next(); break;
                case "--range": o.UsageRange = Next(); break;
                case "--ag-data-dir": o.AntigravityDataDir = Next(); break;
                case "--mobile-serve": o.MobileServe = true; break;
                case "--tunnel": o.MobileTunnel = true; break;
                case "--cloud": o.OpenCloudSyncOnStartup = true; break;
                case "--startup-boost": o.StartupBoost = true; break;
                case "--no-elevate": o.NoElevate = true; break;
                case "--startup-status": o.StartupStatus = true; break;
                case "--install-startup-task": o.InstallStartupTask = true; break;
                case "--remove-startup-task": o.RemoveStartupTask = true; break;
                case "--startup-exe": o.StartupExeOverride = Next(); break;
                case "--cloud-status": o.CloudStatus = true; break;
                case "--cloud-sync": o.CloudSync = true; break;
                case "--direction": o.CloudSyncDirection = Next(); break;
                case "--memory-list": o.MemoryList = true; break;
                case "--memory-add": o.MemoryAdd = true; break;
                case "--memory-inject": o.MemoryInject = true; break;
                case "--category": o.MemoryCategory = Next(); break;
                case "--title": o.MemoryTitle = Next(); break;
                case "--content": o.MemoryContent = Next(); break;
                case "--tags": o.MemoryTags = Next(); break;
                case "--pinned": o.MemoryPinned = true; break;
            }
        }
        return o;
    }
}
