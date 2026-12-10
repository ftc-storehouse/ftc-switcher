using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenFileDialog = System.Windows.Forms.OpenFileDialog;
using SaveFileDialog = System.Windows.Forms.SaveFileDialog;

namespace FtcSwitcher;

internal sealed class SwitcherTrayContext : ApplicationContext
{
    public const string WakePipeName = "FtcSwitcher.Wake";

    private readonly string? _codexHomeOverride;
    private readonly string? _antigravityHomeOverride;
    private readonly string? _appDataOverride;
    private readonly SwitcherSettings _settings;
    private readonly ModeBadgeForm _badgeForm = new();
    private readonly SwitcherFlyoutForm _flyoutForm = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _menu = new();
    private readonly ContextMenuStrip _popupMenu = new();
    private readonly SynchronizationContext _uiContext;
    private readonly WinEventWindowTracker _winEventTracker;

    // Tray menu items
    private readonly ToolStripMenuItem _codexHeaderItem;
    private readonly ToolStripMenuItem _quickToggleCodexItem;
    private readonly ToolStripMenuItem _codexAccountsSubMenu;
    private readonly ToolStripMenuItem _gatewaysRootItem;
    private readonly ToolStripMenuItem _agHeaderItem;
    private readonly ToolStripMenuItem _agAccountsSubMenu;
    private readonly ToolStripMenuItem _geminiRelayMenuItem;
    private readonly ToolStripMenuItem _multiInstanceMenuItem;
    private readonly ToolStripMenuItem _autoRestartMenuItem;
    private readonly ToolStripMenuItem _autoFailoverMenuItem;
    private readonly ToolStripMenuItem _showCodexBadgeMenuItem;
    private readonly ToolStripMenuItem _showAgBadgeMenuItem;
    private readonly ToolStripMenuItem _startupMenuItem;

    private readonly System.Windows.Forms.Timer _fallbackWindowTimer;
    private readonly System.Windows.Forms.Timer _statusPollTimer;
    private readonly System.Windows.Forms.Timer _rolloutDebounceTimer;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _dirtyRolloutPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private FileSystemWatcher? _sessionsWatcher;

    private readonly GeminiWebMcpServer _geminiMcpServer = new();
    private GeminiRelayForm? _geminiRelayForm;
    private TokenUsageForm? _tokenUsageForm;
    private readonly object _usageCacheLock = new();
    private readonly Dictionary<(TokenUsageSourceFilter Source, TokenUsageRangePreset Range), TokenUsageSummaryReport> _usageCache = new();
    private readonly Dictionary<TokenUsageRangePreset, DateTime> _usageRangeRefreshedUtc = new();
    private int _usageRefreshSeq;
    private DateTime _lastGeminiRelayAutoOpenUtc = DateTime.MinValue;
    private SwitcherPalette _palette = SwitcherPalette.Current();
    private SwitcherStatusReport? _codexStatus;
    private AntigravityStatusReport? _agStatus;
    private IReadOnlyList<MultiInstanceRuntimeView> _instances = [];
    private CodexHostWindow? _currentHostWindow;
    private SwitcherAppTarget _attachedBadgeApp = SwitcherAppTarget.Codex;

    private DateTime _lastModeOrAccountSwitchUtc;
    private DateTime _lastAutoFailoverUtc = DateTime.MinValue;
    private DateTime _lastAgAutoFailoverUtc = DateTime.MinValue;
    private DateTime _lastLiveQuotaProbeUtc = DateTime.MinValue;
    private DateTime _lastAgLiveQuotaProbeUtc = DateTime.MinValue;

    private bool _isSwitching;
    private int _failoverInFlight;
    private int _agFailoverInFlight;
    private int _trackQueued;
    private int _pollBusy;
    private int _disposed;

    public SwitcherTrayContext(
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        string? antigravityHomeOverride = null,
        bool showPanelOnStartup = true)
    {
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        _antigravityHomeOverride = antigravityHomeOverride;
        _settings = SwitcherSettings.Load(_appDataOverride);
        _lastModeOrAccountSwitchUtc = _settings.LastAccountOrModeSwitchUtc ?? DateTime.UtcNow.AddHours(-6);
        _ = _badgeForm.Handle;
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _menu.Font = UiTypography.CreatePointFont(9.5f);
        _popupMenu.Font = UiTypography.CreatePointFont(9.5f);

        _flyoutForm.SelectTab(
            _settings.LastActiveAppTab == SwitcherAppTarget.Antigravity
                ? FlyoutSectionTab.Antigravity
                : FlyoutSectionTab.Codex);

        // Build tray menu
        _codexHeaderItem = new ToolStripMenuItem("Codex：正在读取…") { Enabled = false };
        _quickToggleCodexItem = new ToolStripMenuItem("⚡ Codex：一键切换模式");
        _quickToggleCodexItem.Click += async (_, _) => await HandleQuickToggleCodexAsync();
        _codexAccountsSubMenu = new ToolStripMenuItem("Codex 账号切换 / 管理");
        _gatewaysRootItem = new ToolStripMenuItem("Codex 自定义 API 网关");

        _agHeaderItem = new ToolStripMenuItem("反重力：正在读取…") { Enabled = false };
        _agAccountsSubMenu = new ToolStripMenuItem("反重力账号切换 / 管理");
        var agAddMenuItem = new ToolStripMenuItem("➕ 添加 / 导入反重力账号 (OAuth / Token / JSON)…");
        agAddMenuItem.Click += async (_, _) => await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth);
        var agImportCockpitMenuItem = new ToolStripMenuItem("🚀 从 Cockpit Tools 导入反重力账号");
        agImportCockpitMenuItem.Click += async (_, _) => await HandleImportAntigravityFromCockpitToolsAsync();
        _geminiRelayMenuItem = new ToolStripMenuItem("⚡ 反重力 → Gemini 额度接力台…");
        _geminiRelayMenuItem.Click += (_, _) => OpenGeminiRelayDialog(autoTriggered: false);
        var agRestartMenuItem = new ToolStripMenuItem("🔄 重启反重力客户端");
        agRestartMenuItem.Click += async (_, _) => await HandleManualRestartAntigravityAsync();

        _multiInstanceMenuItem = new ToolStripMenuItem("🚀 应用多开管理器…");
        _multiInstanceMenuItem.Click += (_, _) => OpenMultiInstanceManager();

        var openPanelItem = new ToolStripMenuItem("打开 FTC Switcher 主面板…");
        openPanelItem.Click += (_, _) => ShowFlyoutAtBestAnchor();

        var tokenUsageMenuItem = new ToolStripMenuItem("📊 Token 使用量统计…");
        tokenUsageMenuItem.Click += (_, _) => OpenTokenUsageDialog(
            _flyoutForm.ActiveTab == FlyoutSectionTab.Codex
                ? TokenUsageSourceFilter.Codex
                : TokenUsageSourceFilter.Antigravity,
            _settings.TokenUsageRange);

        var importCodexAuthItem = new ToolStripMenuItem("导入 Codex 账号 (auth.json)…");
        importCodexAuthItem.Click += async (_, _) => await HandleImportCodexAuthJsonAsync();
        var importCodexCockpitItem = new ToolStripMenuItem("🚀 从 Cockpit Tools 导入 Codex 账号");
        importCodexCockpitItem.Click += async (_, _) => await HandleImportCodexFromCockpitToolsAsync();
        var loginCodexItem = new ToolStripMenuItem("浏览器登录 Codex 新账号…");
        loginCodexItem.Click += async (_, _) => await HandleCodexBrowserLoginAsync();
        var repairSessionsItem = new ToolStripMenuItem("修复 Codex 旧对话跨账号报错");
        repairSessionsItem.Click += async (_, _) => await HandleRepairCodexSessionsAsync();
        var restartCodexItem = new ToolStripMenuItem("启动 / 重启 Codex 桌面端");
        restartCodexItem.Click += async (_, _) => await HandleManualRestartCodexAsync();

        _autoRestartMenuItem = new ToolStripMenuItem("Codex 切换后自动重启桌面端")
        {
            CheckOnClick = true,
            Checked = _settings.AutoRestartDesktop
        };
        _autoRestartMenuItem.CheckedChanged += (_, _) =>
        {
            _settings.AutoRestartDesktop = _autoRestartMenuItem.Checked;
            _settings.TrySave(_appDataOverride);
            SyncFlyout();
        };

        _autoFailoverMenuItem = new ToolStripMenuItem("额度为 0 时自动切换可用账号")
        {
            CheckOnClick = true,
            Checked = _settings.AutoFailoverOnQuotaZero && _settings.AutoFailoverAntigravityOnQuotaZero
        };
        _autoFailoverMenuItem.CheckedChanged += (_, _) =>
        {
            _settings.AutoFailoverOnQuotaZero = _autoFailoverMenuItem.Checked;
            _settings.AutoFailoverAntigravityOnQuotaZero = _autoFailoverMenuItem.Checked;
            _settings.TrySave(_appDataOverride);
            SyncFlyout();
        };

        _showCodexBadgeMenuItem = new ToolStripMenuItem("在 Codex 窗口显示悬浮胶囊")
        {
            CheckOnClick = true,
            Checked = _settings.ShowWindowBadge
        };
        _showCodexBadgeMenuItem.CheckedChanged += (_, _) =>
        {
            _settings.ShowWindowBadge = _showCodexBadgeMenuItem.Checked;
            _settings.TrySave(_appDataOverride);
            TrackHostWindow();
        };

        _showAgBadgeMenuItem = new ToolStripMenuItem("在反重力窗口显示悬浮胶囊")
        {
            CheckOnClick = true,
            Checked = _settings.ShowAntigravityBadge
        };
        _showAgBadgeMenuItem.CheckedChanged += (_, _) =>
        {
            _settings.ShowAntigravityBadge = _showAgBadgeMenuItem.Checked;
            _settings.TrySave(_appDataOverride);
            TrackHostWindow();
        };

        var resetBadgePosItem = new ToolStripMenuItem("重置悬浮胶囊位置");
        resetBadgePosItem.Click += (_, _) =>
        {
            _settings.ResetBadgePlacement();
            _settings.ResetAntigravityBadgePlacement();
            _settings.TrySave(_appDataOverride);
            TrackHostWindow();
        };

        _startupMenuItem = new ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = SwitcherSettings.IsRunAtStartupEnabled()
        };
        _startupMenuItem.CheckedChanged += (_, _) =>
        {
            SwitcherSettings.SetRunAtStartup(_startupMenuItem.Checked, Application.ExecutablePath);
        };

        var exitItem = new ToolStripMenuItem("退出 FTC Switcher");
        exitItem.Click += (_, _) => ExitCleanly();

        _menu.Items.Add(openPanelItem);
        _menu.Items.Add(tokenUsageMenuItem);
        _menu.Items.Add(_multiInstanceMenuItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_agHeaderItem);
        _menu.Items.Add(_agAccountsSubMenu);
        _menu.Items.Add(agAddMenuItem);
        _menu.Items.Add(agImportCockpitMenuItem);
        _menu.Items.Add(_geminiRelayMenuItem);
        _menu.Items.Add(agRestartMenuItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_codexHeaderItem);
        _menu.Items.Add(_quickToggleCodexItem);
        _menu.Items.Add(_codexAccountsSubMenu);
        _menu.Items.Add(_gatewaysRootItem);
        _menu.Items.Add(importCodexAuthItem);
        _menu.Items.Add(importCodexCockpitItem);
        _menu.Items.Add(loginCodexItem);
        _menu.Items.Add(repairSessionsItem);
        _menu.Items.Add(restartCodexItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autoRestartMenuItem);
        _menu.Items.Add(_autoFailoverMenuItem);
        _menu.Items.Add(_showCodexBadgeMenuItem);
        _menu.Items.Add(_showAgBadgeMenuItem);
        _menu.Items.Add(resetBadgePosItem);
        _menu.Items.Add(_startupMenuItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _popupMenu.Closed += (_, _) =>
        {
            _uiContext.Post(_ => _flyoutForm.SuppressAutoClose = false, null);
        };

        _trayIcon = new NotifyIcon
        {
            Icon = TrayIconFactory.GetCachedAppIcon(_settings.LastActiveAppTab, CodexModeKind.ChatGptAccount, healthy: true),
            Text = "FTC Switcher · Codex & 反重力多账号切换",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_flyoutForm.Visible)
                {
                    _flyoutForm.Hide();
                }
                else
                {
                    _flyoutForm.ShowNearCursor();
                }
            }
        };

        // Badge events
        _badgeForm.BadgeClicked += (_, _) =>
        {
            if (_flyoutForm.Visible)
            {
                _flyoutForm.Hide();
            }
            else
            {
                _flyoutForm.SelectTab(_attachedBadgeApp == SwitcherAppTarget.Antigravity
                    ? FlyoutSectionTab.Antigravity
                    : FlyoutSectionTab.Codex);
                _flyoutForm.ShowAnchored(_badgeForm.Bounds);
            }
        };
        _badgeForm.BadgeRightClicked += (_, screenPoint) => _menu.Show(screenPoint);
        _badgeForm.BadgeDragCompleted += (_, topLeft) =>
        {
            if (_currentHostWindow is not null)
            {
                if (_attachedBadgeApp == SwitcherAppTarget.Antigravity)
                {
                    AntigravityDesktopController.CaptureDraggedPlacement(_currentHostWindow, topLeft, _badgeForm.Size, _settings);
                }
                else
                {
                    CodexDesktopController.CaptureDraggedPlacement(_currentHostWindow, topLeft, _badgeForm.Size, _settings);
                }

                _settings.TrySave(_appDataOverride);
                TrackHostWindow();
            }
        };

        // Flyout events - shared
        _flyoutForm.ActiveTabChanged += (_, tab) =>
        {
            if (tab == FlyoutSectionTab.Codex)
            {
                _settings.LastActiveAppTab = SwitcherAppTarget.Codex;
                _settings.TrySave(_appDataOverride);
            }
            else if (tab == FlyoutSectionTab.Antigravity)
            {
                _settings.LastActiveAppTab = SwitcherAppTarget.Antigravity;
                _settings.TrySave(_appDataOverride);
            }

            _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
            SyncUiFromStatus();
        };
        _flyoutForm.RefreshRequested += async (_, _) =>
        {
            TriggerTokenUsageRefreshInBackground(force: true);
            await RefreshAllStatusesAsync(probeNetwork: true, probeCodexQuotaLive: true, probeAgQuotaLive: true);
        };
        _flyoutForm.TokenUsageRequested += (_, req) => OpenTokenUsageDialog(req.Source, req.Range);
        _flyoutForm.TokenUsageRangeChanged += (_, range) => OnFlyoutTokenUsageRangeChanged(range);

        // Flyout events - Codex
        _flyoutForm.SwitchRequested += async (_, req) =>
            await ExecuteCodexSwitchAsync(req.TargetMode, req.ProviderId);
        _flyoutForm.AccountSwitchMenuRequested += (_, rect) => ShowCodexAccountPopup(rect);
        _flyoutForm.BrowserLoginRequested += async (_, _) => await HandleCodexBrowserLoginAsync();
        _flyoutForm.RestartDesktopRequested += async (_, _) => await HandleManualRestartCodexAsync();
        _flyoutForm.AutoRestartChanged += (_, enabled) =>
        {
            _settings.AutoRestartDesktop = enabled;
            _autoRestartMenuItem.Checked = enabled;
            _settings.TrySave(_appDataOverride);
        };
        _flyoutForm.AutoFailoverChanged += (_, enabled) =>
        {
            _settings.AutoFailoverOnQuotaZero = enabled;
            _settings.TrySave(_appDataOverride);
            if (enabled
                && _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount
                && _codexStatus.ActiveQuota?.IsQuotaExhausted == true)
            {
                _ = TriggerCodexAutoQuotaFailoverAsync(_codexStatus.ActiveQuota);
            }
        };

        // Flyout events - Antigravity
        _flyoutForm.AntigravityAccountMenuRequested += (_, rect) => ShowAntigravityAccountPopup(rect);
        _flyoutForm.AntigravityAddAccountRequested += async (_, _) =>
            await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth);
        _flyoutForm.AntigravityAuthorizeRequested += async (_, _) => await OpenAntigravityAuthorizationAsync();
        _flyoutForm.SavedAntigravitySwitchRequested += async (_, key) => await ExecuteAntigravitySwitchAsync(key);
        _flyoutForm.AntigravityRestartRequested += async (_, _) =>
            await HandleManualRestartAntigravityAsync();
        _flyoutForm.AntigravityAutoRestartChanged += (_, enabled) =>
        {
            _settings.AutoRestartAntigravity = enabled;
            _settings.TrySave(_appDataOverride);
        };
        _flyoutForm.AntigravityAutoFailoverChanged += (_, enabled) =>
        {
            _settings.AutoFailoverAntigravityOnQuotaZero = enabled;
            _settings.TrySave(_appDataOverride);
            if (enabled && _agStatus?.ActiveQuota?.IsQuotaExhausted == true)
            {
                _ = TriggerAntigravityAutoQuotaFailoverAsync(_agStatus.ActiveQuota);
            }
        };
        _flyoutForm.GeminiRelayRequested += (_, _) => OpenGeminiRelayDialog(autoTriggered: false);

        // Flyout events - Multi-Instance
        _flyoutForm.QuickMultiOpenAntigravityRequested += async (_, _) =>
            await HandleQuickMultiOpenAntigravityAsync(accountKeyOverride: null);
        _flyoutForm.MultiOpenAntigravityMenuRequested += (_, rect) => ShowMultiOpenAntigravityPopup(rect);
        _flyoutForm.QuickMultiOpenCodexRequested += async (_, _) =>
            await HandleQuickMultiOpenCodexAsync(accountKeyOverride: null, gatewayOverride: null);
        _flyoutForm.MultiOpenCodexMenuRequested += (_, rect) => ShowMultiOpenCodexPopup(rect);
        _flyoutForm.OpenMultiInstanceManagerRequested += (_, _) => OpenMultiInstanceManager();
        _flyoutForm.AddCustomMultiInstanceRequested += (_, _) => HandleQuickAddCustomAppMultiOpen();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // 144Hz event-driven window tracker (tracks BOTH Codex and Antigravity!)
        _winEventTracker = new WinEventWindowTracker(ScheduleWindowTrack);
        _fallbackWindowTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _fallbackWindowTimer.Tick += (_, _) => TrackHostWindow();
        _fallbackWindowTimer.Start();

        _rolloutDebounceTimer = new System.Windows.Forms.Timer { Interval = 450 };
        _rolloutDebounceTimer.Tick += async (_, _) =>
        {
            _rolloutDebounceTimer.Stop();
            await OnCodexRolloutActivityDebouncedAsync();
        };
        SetupSessionsRolloutWatcher();

        _statusPollTimer = new System.Windows.Forms.Timer { Interval = 20000 };
        _statusPollTimer.Tick += async (_, _) =>
        {
            var probeCodexLive = _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount
                && (_codexStatus.ActiveQuota is null || (DateTime.UtcNow - _lastLiveQuotaProbeUtc) >= TimeSpan.FromMinutes(2));
            var probeAgLive = _agStatus?.ActiveAccount is not null
                && (_agStatus.ActiveQuota is null || (DateTime.UtcNow - _lastAgLiveQuotaProbeUtc) >= TimeSpan.FromMinutes(2));
            await RefreshAllStatusesAsync(probeNetwork: true, probeCodexQuotaLive: probeCodexLive, probeAgQuotaLive: probeAgLive);
        };
        _statusPollTimer.Start();

        TrackHostWindow();
        SyncFlyout("正在读取账号与额度…");
        if (showPanelOnStartup)
        {
            _uiContext.Post(_ =>
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    ShowFlyoutAtBestAnchor();
                }
            }, null);
        }

        _ = RefreshAllStatusesAsync(probeNetwork: true, probeCodexQuotaLive: true, probeAgQuotaLive: true);
        TriggerTokenUsageRefreshInBackground(force: false);
        _ = RunWakePipeServerAsync(_cts.Token);
    }

    // ==================== Window Tracking (Codex + Antigravity) ====================

    private void ScheduleWindowTrack()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Interlocked.CompareExchange(ref _trackQueued, 1, 0) != 0) return;
        _uiContext.Post(_ =>
        {
            Interlocked.Exchange(ref _trackQueued, 0);
            TrackHostWindow();
        }, null);
    }

    private void TrackHostWindow()
    {
        if (Volatile.Read(ref _disposed) != 0 || _badgeForm.IsDragging)
        {
            return;
        }

        var retainedCodex = _attachedBadgeApp == SwitcherAppTarget.Codex ? (_currentHostWindow?.Handle ?? IntPtr.Zero) : IntPtr.Zero;
        var retainedAg = _attachedBadgeApp == SwitcherAppTarget.Antigravity ? (_currentHostWindow?.Handle ?? IntPtr.Zero) : IntPtr.Zero;

        if (_settings.ShowWindowBadge
            && CodexDesktopController.TryGetForegroundOrRetainedCodexWindow(retainedCodex, out var codexHost))
        {
            _attachedBadgeApp = SwitcherAppTarget.Codex;
            _currentHostWindow = codexHost;
            if (_codexStatus is not null)
            {
                _badgeForm.UpdateState(
                    _codexStatus.Config.ActiveMode,
                    _codexStatus.BadgeShortText,
                    _codexStatus.IsCurrentModeHealthy,
                    _isSwitching,
                    _palette,
                    codexHost.Dpi,
                    SwitcherAppTarget.Codex);
            }

            var nextLoc = CodexDesktopController.CalculateBadgeLocation(codexHost, _badgeForm.Size, _settings);
            if (_badgeForm.Location != nextLoc)
            {
                CodexDesktopController.MoveTopMostNoActivate(_badgeForm.Handle, nextLoc.X, nextLoc.Y);
            }

            if (!_badgeForm.Visible) _badgeForm.Show();
            return;
        }

        if (_settings.ShowAntigravityBadge
            && AntigravityDesktopController.TryGetForegroundOrRetainedAntigravityWindow(retainedAg, out var agHost))
        {
            _attachedBadgeApp = SwitcherAppTarget.Antigravity;
            _currentHostWindow = agHost;
            var agText = _agStatus?.BadgeShortText ?? "反重力 · 检测中";
            var agHealthy = _agStatus?.IsHealthy ?? false;
            _badgeForm.UpdateState(
                CodexModeKind.ChatGptAccount,
                agText,
                agHealthy,
                _isSwitching,
                _palette,
                agHost.Dpi,
                SwitcherAppTarget.Antigravity);

            var nextLoc = AntigravityDesktopController.CalculateBadgeLocation(agHost, _badgeForm.Size, _settings);
            if (_badgeForm.Location != nextLoc)
            {
                CodexDesktopController.MoveTopMostNoActivate(_badgeForm.Handle, nextLoc.X, nextLoc.Y);
            }

            if (!_badgeForm.Visible) _badgeForm.Show();
            return;
        }

        _currentHostWindow = null;
        if (_badgeForm.Visible)
        {
            _badgeForm.Hide();
        }
    }

    // ==================== Status Refresh ====================

    private async Task RefreshAllStatusesAsync(
        bool probeNetwork,
        bool probeCodexQuotaLive = false,
        bool probeAgQuotaLive = false,
        string? feedbackOverride = null)
    {
        if (Volatile.Read(ref _disposed) != 0
            || Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (probeCodexQuotaLive) _lastLiveQuotaProbeUtc = DateTime.UtcNow;
            if (probeAgQuotaLive) _lastAgLiveQuotaProbeUtc = DateTime.UtcNow;

            var minEventUtc = _lastModeOrAccountSwitchUtc;
            var codexTask = Task.Run(() => SwitchCoordinator.QueryStatusAsync(
                _settings,
                _codexHomeOverride,
                _appDataOverride,
                probeNetwork,
                probeCodexQuotaLive,
                minEventUtc,
                _cts.Token));

            var agTask = Task.Run(() => AntigravitySwitchCoordinator.QueryStatusAsync(
                _settings,
                _antigravityHomeOverride,
                _appDataOverride,
                probeQuotaLive: probeAgQuotaLive,
                checkRealProcesses: true,
                cancellationToken: _cts.Token));

            await Task.WhenAll(codexTask, agTask);
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (minEventUtc == _lastModeOrAccountSwitchUtc)
            {
                var report = codexTask.Result;
                var mergedQuota = report.ActiveQuota is not null
                    ? CodexQuotaService.UpdateCachedQuota(report.Account.SelectedAccountKey, report.ActiveQuota)
                    : CodexQuotaService.GetCachedQuota(report.Account.SelectedAccountKey);
                if (mergedQuota is not null && mergedQuota != report.ActiveQuota)
                {
                    report = report with { ActiveQuota = mergedQuota };
                }

                _codexStatus = report;
            }

            _agStatus = agTask.Result;
            _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
            SyncUiFromStatus(feedbackOverride);
            TriggerTokenUsageRefreshInBackground(force: false);

            if (_settings.AutoFailoverOnQuotaZero
                && _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount
                && _codexStatus.ActiveQuota?.IsQuotaExhausted == true)
            {
                _ = TriggerCodexAutoQuotaFailoverAsync(_codexStatus.ActiveQuota);
            }

            if (_settings.AutoFailoverAntigravityOnQuotaZero
                && _agStatus?.HasUsableLocalCredential == true
                && _agStatus.ActiveQuota?.IsQuotaExhausted == true
                && (_agStatus.SavedAccounts.Count > 1))
            {
                _ = TriggerAntigravityAutoQuotaFailoverAsync(_agStatus.ActiveQuota);
            }
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _pollBusy, 0);
        }
    }

    // ==================== Antigravity Actions ====================

    private void ShowAntigravityAccountPopup(Rectangle anchorScreenBounds)
    {
        PopulateAntigravityAccountMenuItems(_popupMenu.Items);
        _flyoutForm.SuppressAutoClose = true;
        _popupMenu.Show(new Point(anchorScreenBounds.Left, anchorScreenBounds.Bottom + 4));
    }

    private void PopulateAntigravityAccountMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var saved = _agStatus?.SavedAccounts
            ?? AntigravityVault.ListSavedAccounts(_settings.SelectedAntigravityAccountKey, _appDataOverride);

        if (saved.Count == 0)
        {
            target.Add(new ToolStripMenuItem("暂无已保存的反重力账号") { Enabled = false });
        }
        else
        {
            foreach (var acc in saved)
            {
                var q = acc.CachedQuota ?? AntigravityQuotaService.GetCachedQuota(acc.AccountKey);
                var suffix = q is not null ? $" · {q.FormatCompactBadgeSuffix()}" : string.Empty;
                var item = new ToolStripMenuItem(acc.DisplayLabel + suffix)
                {
                    Checked = acc.IsSelected
                };
                var capturedKey = acc.AccountKey;
                item.Click += async (_, _) => await ExecuteAntigravitySwitchAsync(capturedKey);
                target.Add(item);
            }
        }

        target.Add(new ToolStripSeparator());

        if (saved.Count > 0)
        {
            var probeAllItem = new ToolStripMenuItem("🔄 检测全部反重力账号额度");
            probeAllItem.Click += async (_, _) => await ProbeAllAntigravityAccountsQuotaAsync();
            target.Add(probeAllItem);

            var multiMenu = new ToolStripMenuItem("🚀 多开指定反重力账号窗口");
            foreach (var acc in saved)
            {
                var mi = new ToolStripMenuItem(acc.DisplayLabel);
                var capturedKey = acc.AccountKey;
                mi.Click += async (_, _) => await HandleQuickMultiOpenAntigravityAsync(capturedKey);
                multiMenu.DropDownItems.Add(mi);
            }

            target.Add(multiMenu);
        }

        var addTokenItem = new ToolStripMenuItem("🔑 Token / JSON 批量导入账号…");
        addTokenItem.Click += async (_, _) => await OpenAntigravityAddAccountDialogAsync(AddAccountTab.TokenJson);
        target.Add(addTokenItem);

        var oauthItem = new ToolStripMenuItem("🌐 Google OAuth 浏览器授权新增…");
        oauthItem.Click += async (_, _) => await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth);
        target.Add(oauthItem);

        var scanLocalItem = new ToolStripMenuItem("📥 扫描本机反重力客户端导入");
        scanLocalItem.Click += async (_, _) => await HandleQuickScanLocalAntigravityAsync();
        target.Add(scanLocalItem);

        var importCockpitAgItem = new ToolStripMenuItem("🚀 从 Cockpit Tools 一键导入账号");
        importCockpitAgItem.Click += async (_, _) => await HandleImportAntigravityFromCockpitToolsAsync();
        target.Add(importCockpitAgItem);

        var relayItem = new ToolStripMenuItem("⚡ 启动 Gemini 额度接力台（CLI / 网页 MCP / API）…");
        relayItem.Click += (_, _) => OpenGeminiRelayDialog(autoTriggered: false);
        target.Add(relayItem);

        if (saved.Count > 0)
        {
            var deleteMenu = new ToolStripMenuItem("移除已存反重力账号");
            foreach (var acc in saved)
            {
                var delItem = new ToolStripMenuItem($"移除 {acc.DisplayLabel}");
                var capturedKey = acc.AccountKey;
                delItem.Click += async (_, _) =>
                {
                    AntigravityVault.RemoveAccount(capturedKey, _settings, _appDataOverride);
                    await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: "已移除该反重力账号。");
                };
                deleteMenu.DropDownItems.Add(delItem);
            }

            target.Add(deleteMenu);
        }
    }

    private async Task OpenAntigravityAuthorizationAsync()
    {
        var useBusinessAccount = _agStatus?.ActiveAccount?.IsGcpTos == true;
        var clientKey = useBusinessAccount
            ? AntigravityOAuthService.GcpEnterpriseClientKey
            : AntigravityOAuthService.StandardClientKey;
        await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth, clientKey);
    }

    private async Task OpenAntigravityAddAccountDialogAsync(AddAccountTab initialTab, string? startOAuthClientKey = null)
    {
        _flyoutForm.SuppressAutoClose = true;
        IReadOnlyList<AntigravityAccountRecord> imported = [];
        var switchNow = false;
        try
        {
            using var dlg = new AntigravityAddAccountForm(
                _settings,
                _palette,
                initialTab,
                _antigravityHomeOverride,
                _appDataOverride,
                startOAuthClientKey);
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                imported = dlg.ImportedAccounts;
                switchNow = dlg.ShouldSwitchToFirstImported;
            }
        }
        finally
        {
            _flyoutForm.SuppressAutoClose = false;
        }

        if (imported.Count == 0)
        {
            await RefreshAllStatusesAsync(probeNetwork: false);
            return;
        }

        if (switchNow)
        {
            await ExecuteAntigravitySwitchAsync(imported[0].AccountKey, prefixMessage: $"已导入 {imported.Count} 个反重力账号。");
        }
        else
        {
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: $"成功导入 {imported.Count} 个反重力账号！");
            _trayIcon.ShowBalloonTip(3000, "反重力账号导入成功", $"已添加 {imported.Count} 个反重力账号到保险箱。", ToolTipIcon.Info);
        }
    }

    private async Task HandleImportAntigravityFromCockpitToolsAsync()
    {
        if (_isSwitching) return;

        string? customDir = null;
        var discovery = CockpitToolsImporter.InspectLocalInstallation();
        if (!discovery.Found || discovery.AntigravityFileCount == 0)
        {
            _flyoutForm.SuppressAutoClose = true;
            try
            {
                using var folderDialog = new FolderBrowserDialog
                {
                    Description = "未在默认路径 ~/.cockpit_tools 发现反重力账号，请选择 Cockpit Tools 数据目录",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = false
                };
                if (folderDialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(folderDialog.SelectedPath))
                {
                    return;
                }

                customDir = folderDialog.SelectedPath;
            }
            finally
            {
                _flyoutForm.SuppressAutoClose = false;
            }
        }

        _isSwitching = true;
        SyncFlyout("正在从 Cockpit Tools 导入反重力账号…");
        try
        {
            var res = await Task.Run(() => CockpitToolsImporter.ImportAntigravityAccountsAsync(
                _settings,
                customDir,
                _appDataOverride,
                fetchLiveTokenAndQuota: true,
                onProgress: (c, t, m) => _uiContext.Post(_ => SyncFlyout(m), null),
                cancellationToken: _cts.Token));
            _isSwitching = false;
            var msg = res.ImportedCount > 0
                ? (res.FailedCount == 0
                    ? $"已从 Cockpit Tools 成功导入 {res.ImportedCount} 个反重力账号。"
                    : $"已从 Cockpit Tools 导入 {res.ImportedCount} 个反重力账号（跳过 {res.FailedCount} 个）。")
                : res.LastError ?? "未在 Cockpit Tools 中找到有效的反重力账号。";
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
            _trayIcon.ShowBalloonTip(
                3200,
                res.ImportedCount > 0 ? "Cockpit Tools 导入成功" : "Cockpit Tools 导入提示",
                msg,
                res.ImportedCount > 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        finally
        {
            _isSwitching = false;
        }
    }

    private async Task HandleImportCodexFromCockpitToolsAsync()
    {
        if (_isSwitching) return;

        string? customDir = null;
        var discovery = CockpitToolsImporter.InspectLocalInstallation();
        if (!discovery.Found || discovery.CodexFileCount == 0)
        {
            _flyoutForm.SuppressAutoClose = true;
            try
            {
                using var folderDialog = new FolderBrowserDialog
                {
                    Description = "未在默认路径 ~/.cockpit_tools 发现 Codex 账号，请选择 Cockpit Tools 数据目录",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = false
                };
                if (folderDialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(folderDialog.SelectedPath))
                {
                    return;
                }

                customDir = folderDialog.SelectedPath;
            }
            finally
            {
                _flyoutForm.SuppressAutoClose = false;
            }
        }

        _isSwitching = true;
        SyncFlyout("正在从 Cockpit Tools 导入 Codex 账号…");
        try
        {
            var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
            var res = await Task.Run(() => CockpitToolsImporter.ImportCodexAccounts(
                codexHome,
                _settings,
                customDir,
                _appDataOverride));
            _isSwitching = false;
            var msg = res.ImportedCount > 0
                ? $"已从 Cockpit Tools 导入 {res.ImportedCount} 个 Codex 账号。"
                : res.LastError ?? "未在 Cockpit Tools 中找到可导入的 Codex 账号。";
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
            _trayIcon.ShowBalloonTip(
                3200,
                res.ImportedCount > 0 ? "Cockpit Tools 导入成功" : "Cockpit Tools 导入提示",
                msg,
                res.ImportedCount > 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        finally
        {
            _isSwitching = false;
        }
    }

    private async Task HandleQuickScanLocalAntigravityAsync()
    {
        if (_isSwitching) return;
        _isSwitching = true;
        SyncFlyout("正在扫描本机反重力登录凭据…");
        try
        {
            var res = await Task.Run(() => AntigravitySwitchCoordinator.ImportFromLocalClientAsync(
                _settings,
                _antigravityHomeOverride,
                _appDataOverride,
                fetchLiveTokenAndQuota: true,
                cancellationToken: _cts.Token));
            _isSwitching = false;
            var msg = res.ImportedCount > 0
                ? $"已从本机导入 {res.ImportedCount} 个反重力账号。"
                : res.LastError ?? "未在本机发现可用的反重力登录凭据。";
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
        }
        finally
        {
            _isSwitching = false;
        }
    }

    private async Task ProbeAllAntigravityAccountsQuotaAsync()
    {
        var all = AntigravityVault.LoadAllRecords(_appDataOverride);
        if (all.Count == 0) return;

        SyncFlyout($"正在检测 {all.Count} 个反重力账号实时额度…");
        var checkedCount = 0;
        var availableCount = 0;
        await Task.Run(async () =>
        {
            foreach (var rec in all)
            {
                if (_cts.IsCancellationRequested) break;
                var (_, quota, _) = await AntigravitySwitchCoordinator.RefreshAccountTokenAndQuotaAsync(
                    rec,
                    _appDataOverride,
                    _cts.Token).ConfigureAwait(false);
                if (quota is not null)
                {
                    Interlocked.Increment(ref checkedCount);
                    if (!quota.IsForbidden && !quota.IsQuotaExhausted)
                    {
                        Interlocked.Increment(ref availableCount);
                    }
                }
            }
        });

        await RefreshAllStatusesAsync(
            probeNetwork: false,
            feedbackOverride: $"已检测 {checkedCount} 个反重力账号，其中 {availableCount} 个额度可用。");
    }

    private async Task ExecuteAntigravitySwitchAsync(string accountKey, string? prefixMessage = null)
    {
        if (_isSwitching) return;
        _isSwitching = true;
        SyncUiFromStatus("正在切换反重力账号并同步凭据…");

        try
        {
            var result = await Task.Run(() => AntigravitySwitchCoordinator.ExecuteSwitchAsync(
                accountKey,
                preferHotSwitch: _settings.PreferHotSwitchAntigravity,
                restartRunningDesktop: _settings.AutoRestartAntigravity,
                launchDesktopIfClosed: false,
                settings: _settings,
                antigravityHomeOverride: _antigravityHomeOverride,
                appDataOverride: _appDataOverride,
                refreshTokenBeforeSwitch: true,
                syncRealSystemProcesses: string.IsNullOrWhiteSpace(_antigravityHomeOverride),
                cancellationToken: _cts.Token));

            _agStatus = result.UpdatedStatus;
            _isSwitching = false;
            var finalMsg = string.IsNullOrWhiteSpace(prefixMessage)
                ? result.Message
                : $"{prefixMessage} {result.Message}";
            SyncUiFromStatus(finalMsg);

            _trayIcon.ShowBalloonTip(
                3200,
                result.Success ? "反重力账号已切换" : "反重力账号切换失败",
                finalMsg,
                result.Success ? ToolTipIcon.Info : ToolTipIcon.Error);

            if (result.Success)
            {
                _ = RefreshAllStatusesAsync(probeNetwork: false, probeCodexQuotaLive: false, probeAgQuotaLive: true, feedbackOverride: finalMsg);
            }
        }
        catch (Exception ex)
        {
            _isSwitching = false;
            SyncUiFromStatus($"反重力切换异常：{ex.Message}");
        }
    }

    private async Task TriggerAntigravityAutoQuotaFailoverAsync(AntigravityQuotaSnapshot observedQuota)
    {
        if (Volatile.Read(ref _disposed) != 0
            || _isSwitching
            || !_settings.AutoFailoverAntigravityOnQuotaZero
            || (DateTime.UtcNow - _lastAgAutoFailoverUtc) < TimeSpan.FromSeconds(30))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _agFailoverInFlight, 1, 0) != 0)
        {
            return;
        }

        _isSwitching = true;
        SyncUiFromStatus("检测到反重力账号额度耗尽，正在查找剩余额度最高的账号…");
        try
        {
            var failover = await Task.Run(() => AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                _settings,
                preferHotSwitch: _settings.PreferHotSwitchAntigravity,
                restartRunningDesktop: _settings.AutoRestartAntigravity,
                antigravityHomeOverride: _antigravityHomeOverride,
                appDataOverride: _appDataOverride,
                syncRealSystemProcesses: string.IsNullOrWhiteSpace(_antigravityHomeOverride),
                preObservedQuota: observedQuota,
                cancellationToken: _cts.Token));

            _lastAgAutoFailoverUtc = DateTime.UtcNow;
            _agStatus = failover.Status;
            _isSwitching = false;

            if (failover.Switched)
            {
                _lastAgLiveQuotaProbeUtc = DateTime.UtcNow;
                SyncUiFromStatus(failover.Message);
                _trayIcon.ShowBalloonTip(4500, "反重力额度受限 · 已自动切换备用账号", failover.Message, ToolTipIcon.Info);
            }
            else if (failover.Triggered)
            {
                SyncUiFromStatus(failover.Message);
                _trayIcon.ShowBalloonTip(4500, "反重力额度受限", failover.Message, ToolTipIcon.Warning);

                if (_settings.AutoOpenGeminiRelayOnQuotaZero
                    && (DateTime.UtcNow - _lastGeminiRelayAutoOpenUtc) >= TimeSpan.FromMinutes(15))
                {
                    _lastGeminiRelayAutoOpenUtc = DateTime.UtcNow;
                    OpenGeminiRelayDialog(autoTriggered: true);
                }
            }
            else
            {
                SyncUiFromStatus();
            }
        }
        catch (Exception ex)
        {
            _isSwitching = false;
            SyncUiFromStatus($"反重力自动切号失败：{ex.Message}");
        }
        finally
        {
            _isSwitching = false;
            Interlocked.Exchange(ref _agFailoverInFlight, 0);
        }
    }

    private async Task HandleManualRestartAntigravityAsync()
    {
        if (_isSwitching) return;
        _isSwitching = true;
        SyncFlyout("正在启动 / 重启反重力客户端…");
        try
        {
            var outcome = await Task.Run(() => AntigravityDesktopController.RestartOrLaunchManualAsync(launchWhenNotRunning: true));
            _isSwitching = false;
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: outcome.Message);
        }
        finally
        {
            _isSwitching = false;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void BringDialogToForeground(Form form)
    {
        if (form.IsDisposed) return;

        if (form.WindowState == FormWindowState.Minimized)
        {
            form.WindowState = FormWindowState.Normal;
        }

        // Ensure window is visible on an active monitor working area (prevents off-screen stuck windows).
        var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        if (!form.Visible)
        {
            var x = workArea.Left + Math.Max(0, (workArea.Width - form.Width) / 2);
            var y = workArea.Top + Math.Max(0, (workArea.Height - form.Height) / 2);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(x, y);
            form.Show();
        }
        else if (!workArea.IntersectsWith(form.Bounds))
        {
            var x = workArea.Left + Math.Max(0, (workArea.Width - form.Width) / 2);
            var y = workArea.Top + Math.Max(0, (workArea.Height - form.Height) / 2);
            form.Location = new Point(x, y);
        }

        var prevTopMost = form.TopMost;
        try
        {
            form.TopMost = true;
            form.BringToFront();
            form.Activate();
            if (form.IsHandleCreated)
            {
                _ = SetForegroundWindow(form.Handle);
            }
        }
        finally
        {
            form.TopMost = prevTopMost;
        }
    }

    // ==================== Gemini Quota Relay Actions ====================

    private void OpenGeminiRelayDialog(bool autoTriggered)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        _flyoutForm.SuppressAutoClose = true;
        try
        {
            Form targetForm;
            if (_geminiRelayForm is { IsDisposed: false })
            {
                targetForm = _geminiRelayForm;
            }
            else
            {
                var form = new GeminiRelayForm(_settings, _palette, _geminiMcpServer, _appDataOverride, autoTriggered);
                form.FormClosed += (_, _) =>
                {
                    if (ReferenceEquals(_geminiRelayForm, form))
                    {
                        _geminiRelayForm = null;
                    }

                    SyncUiFromStatus();
                };
                _geminiRelayForm = form;
                targetForm = form;
            }

            // Show target BEFORE hiding flyout so our process never drops foreground ownership mid-transition,
            // then reinforce foreground activation after both flyout hide and any ContextMenuStrip teardown.
            BringDialogToForeground(targetForm);
            _flyoutForm.Hide();
            BringDialogToForeground(targetForm);
            _uiContext.Post(_ =>
            {
                if (Volatile.Read(ref _disposed) == 0 && !targetForm.IsDisposed && targetForm.Visible)
                {
                    BringDialogToForeground(targetForm);
                }
            }, null);
        }
        catch (Exception ex)
        {
            SyncFlyout($"打开 Gemini 接力台失败：{ex.Message}");
            _trayIcon.ShowBalloonTip(4000, "Gemini 接力台打开失败", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            _flyoutForm.SuppressAutoClose = false;
        }
    }

    // ==================== Token Usage Dashboard & Flyout Range Switcher ====================

    private void OnFlyoutTokenUsageRangeChanged(TokenUsageRangePreset range)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        _settings.TokenUsageRange = range;
        _settings.TrySave(_appDataOverride);
        SyncFlyout();
        TriggerTokenUsageRefreshInBackground(force: false, targetRange: range);
    }

    private (TokenUsageSummaryReport? Codex, TokenUsageSummaryReport? Antigravity) GetCachedFlyoutUsage(TokenUsageRangePreset range)
    {
        lock (_usageCacheLock)
        {
            _usageCache.TryGetValue((TokenUsageSourceFilter.Codex, range), out var codex);
            _usageCache.TryGetValue((TokenUsageSourceFilter.Antigravity, range), out var ag);
            return (codex, ag);
        }
    }

    private void TriggerTokenUsageRefreshInBackground(bool force, TokenUsageRangePreset? targetRange = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var range = targetRange ?? _settings.TokenUsageRange;

        if (!force)
        {
            lock (_usageCacheLock)
            {
                if (_usageRangeRefreshedUtc.TryGetValue(range, out var lastRefreshed)
                    && (DateTime.UtcNow - lastRefreshed) < TimeSpan.FromSeconds(60)
                    && _usageCache.ContainsKey((TokenUsageSourceFilter.Antigravity, range))
                    && _usageCache.ContainsKey((TokenUsageSourceFilter.Codex, range)))
                {
                    return;
                }
            }
        }

        var seq = Interlocked.Increment(ref _usageRefreshSeq);
        _ = Task.Run(() =>
        {
            try
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (!force && seq != Volatile.Read(ref _usageRefreshSeq) && range != _settings.TokenUsageRange)
                {
                    return;
                }

                var agUsage = TokenUsageService.QueryUsage(
                    TokenUsageSourceFilter.Antigravity,
                    range,
                    codexHomeOverride: _codexHomeOverride,
                    appDataOverride: _appDataOverride,
                    forceRescan: force);
                var codexUsage = TokenUsageService.QueryUsage(
                    TokenUsageSourceFilter.Codex,
                    range,
                    codexHomeOverride: _codexHomeOverride,
                    appDataOverride: _appDataOverride,
                    forceRescan: force);

                lock (_usageCacheLock)
                {
                    if (force)
                    {
                        _usageRangeRefreshedUtc.Clear();
                    }

                    _usageCache[(TokenUsageSourceFilter.Antigravity, range)] = agUsage;
                    _usageCache[(TokenUsageSourceFilter.Codex, range)] = codexUsage;
                    _usageRangeRefreshedUtc[range] = DateTime.UtcNow;
                }

                if (Volatile.Read(ref _disposed) == 0)
                {
                    _uiContext.Post(_ =>
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                        {
                            SyncFlyout();
                        }
                    }, null);
                }
            }
            catch
            {
            }
        });
    }

    private void OpenTokenUsageDialog(TokenUsageSourceFilter source, TokenUsageRangePreset? range = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var effectiveRange = range ?? _settings.TokenUsageRange;

        if (_tokenUsageForm is { IsDisposed: false })
        {
            if (_tokenUsageForm.WindowState == FormWindowState.Minimized)
            {
                _tokenUsageForm.WindowState = FormWindowState.Normal;
            }

            _tokenUsageForm.UpdatePalette(_palette);
            _tokenUsageForm.FocusFilter(source, effectiveRange);
            _tokenUsageForm.Show();
            _tokenUsageForm.BringToFront();
            _tokenUsageForm.Activate();
            return;
        }

        _flyoutForm.Hide();
        TokenUsageSummaryReport? preloaded;
        lock (_usageCacheLock)
        {
            _usageCache.TryGetValue((source, effectiveRange), out preloaded);
        }

        var form = new TokenUsageForm(
            _palette,
            source,
            effectiveRange,
            codexHomeOverride: _codexHomeOverride,
            appDataOverride: _appDataOverride,
            preloadedReport: preloaded);
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_tokenUsageForm, form))
            {
                _tokenUsageForm = null;
            }
        };
        _tokenUsageForm = form;
        form.Show();
        form.Activate();
    }

    // ==================== Multi-Instance Actions ====================

    private void OpenMultiInstanceManager()
    {
        _flyoutForm.SuppressAutoClose = true;
        try
        {
            using var dlg = new MultiInstanceManagerForm(_settings, _palette, _codexHomeOverride, _appDataOverride);
            dlg.InstancesChanged += (_, _) =>
            {
                _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
                SyncUiFromStatus();
            };
            dlg.ShowDialog();
        }
        finally
        {
            _flyoutForm.SuppressAutoClose = false;
            _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
            SyncUiFromStatus();
        }
    }

    private void ShowMultiOpenAntigravityPopup(Rectangle anchorScreenBounds)
    {
        _popupMenu.Items.Clear();
        var saved = _agStatus?.SavedAccounts
            ?? AntigravityVault.ListSavedAccounts(_settings.SelectedAntigravityAccountKey, _appDataOverride);
        foreach (var acc in saved)
        {
            var item = new ToolStripMenuItem($"🚀 多开 {acc.DisplayLabel}");
            var capturedKey = acc.AccountKey;
            item.Click += async (_, _) => await HandleQuickMultiOpenAntigravityAsync(capturedKey);
            _popupMenu.Items.Add(item);
        }

        if (saved.Count > 0) _popupMenu.Items.Add(new ToolStripSeparator());
        var cleanItem = new ToolStripMenuItem("✨ 多开纯净反重力空白窗口");
        cleanItem.Click += async (_, _) => await HandleQuickMultiOpenAntigravityAsync(string.Empty);
        _popupMenu.Items.Add(cleanItem);

        _flyoutForm.SuppressAutoClose = true;
        _popupMenu.Show(new Point(anchorScreenBounds.Left, anchorScreenBounds.Bottom + 4));
    }

    private void ShowMultiOpenCodexPopup(Rectangle anchorScreenBounds)
    {
        _popupMenu.Items.Clear();
        var accounts = _codexStatus?.Account.SavedAccounts
            ?? CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        foreach (var acc in accounts)
        {
            var item = new ToolStripMenuItem($"🚀 多开账号 · {acc.DisplayLabel}");
            var capturedKey = acc.AccountKey;
            item.Click += async (_, _) => await HandleQuickMultiOpenCodexAsync(capturedKey, null);
            _popupMenu.Items.Add(item);
        }

        var providers = _codexStatus?.Config.CustomProviders ?? [];
        if (accounts.Count > 0 && providers.Count > 0) _popupMenu.Items.Add(new ToolStripSeparator());
        foreach (var gw in providers)
        {
            var item = new ToolStripMenuItem($"🚀 多开网关 · {gw.DisplayName} ({gw.Id})");
            var capturedGw = gw.Id;
            item.Click += async (_, _) => await HandleQuickMultiOpenCodexAsync(null, capturedGw);
            _popupMenu.Items.Add(item);
        }

        if (_popupMenu.Items.Count == 0)
        {
            var blank = new ToolStripMenuItem("✨ 多开独立 Codex 窗口");
            blank.Click += async (_, _) => await HandleQuickMultiOpenCodexAsync(null, null);
            _popupMenu.Items.Add(blank);
        }

        _flyoutForm.SuppressAutoClose = true;
        _popupMenu.Show(new Point(anchorScreenBounds.Left, anchorScreenBounds.Bottom + 4));
    }

    private async Task HandleQuickMultiOpenAntigravityAsync(string? accountKeyOverride)
    {
        string? chosenKey;
        string? chosenLabel = null;
        if (accountKeyOverride is not null)
        {
            chosenKey = string.IsNullOrWhiteSpace(accountKeyOverride) ? null : accountKeyOverride;
            if (chosenKey is not null)
            {
                chosenLabel = AntigravityVault.LoadAccount(chosenKey, _appDataOverride)?.Email;
            }
        }
        else
        {
            var standby = _agStatus?.GetBestStandbyAccount();
            chosenKey = standby?.AccountKey ?? _agStatus?.ActiveAccount?.AccountKey;
            chosenLabel = standby?.Email ?? _agStatus?.ActiveAccount?.Email;
        }

        var name = string.IsNullOrWhiteSpace(chosenLabel) ? "反重力独立窗口" : $"反重力 · {chosenLabel}";
        var profile = MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Antigravity,
            name,
            boundAccountKey: chosenKey,
            boundAccountLabel: chosenLabel,
            appDataOverride: _appDataOverride,
            reuseExistingForBinding: chosenKey is not null);

        SyncFlyout($"正在启动多开实例「{profile.Name}」…");
        var res = await Task.Run(() => MultiInstanceManager.LaunchInstanceAsync(
            profile.InstanceId,
            _settings,
            _codexHomeOverride,
            _appDataOverride));
        _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
        SyncUiFromStatus(res.Message);
        _trayIcon.ShowBalloonTip(3000, res.Success ? "反重力多开已启动" : "多开启动失败", res.Message, res.Success ? ToolTipIcon.Info : ToolTipIcon.Error);
    }

    private async Task HandleQuickMultiOpenCodexAsync(string? accountKeyOverride, string? gatewayOverride)
    {
        var name = !string.IsNullOrWhiteSpace(gatewayOverride)
            ? $"Codex 网关 · {gatewayOverride}"
            : !string.IsNullOrWhiteSpace(accountKeyOverride)
                ? $"Codex · {CodexAuthVault.ListSavedAccounts(null, _appDataOverride).FirstOrDefault(a => a.AccountKey == accountKeyOverride)?.DisplayLabel ?? accountKeyOverride}"
                : $"Codex 多开 #{_instances.Count(i => i.Profile.AppKind == MultiInstanceAppKind.Codex) + 1}";

        var label = !string.IsNullOrWhiteSpace(accountKeyOverride)
            ? CodexAuthVault.ListSavedAccounts(null, _appDataOverride).FirstOrDefault(a => a.AccountKey == accountKeyOverride)?.Email
            : null;

        var profile = MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Codex,
            name,
            boundAccountKey: accountKeyOverride,
            boundAccountLabel: label,
            boundGatewayProviderId: gatewayOverride,
            appDataOverride: _appDataOverride,
            reuseExistingForBinding: !string.IsNullOrWhiteSpace(accountKeyOverride) || !string.IsNullOrWhiteSpace(gatewayOverride));

        SyncFlyout($"正在启动多开实例「{profile.Name}」…");
        var res = await Task.Run(() => MultiInstanceManager.LaunchInstanceAsync(
            profile.InstanceId,
            _settings,
            _codexHomeOverride,
            _appDataOverride));
        _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
        SyncUiFromStatus(res.Message);
        _trayIcon.ShowBalloonTip(3000, res.Success ? "Codex 多开已启动" : "多开启动失败", res.Message, res.Success ? ToolTipIcon.Info : ToolTipIcon.Error);
    }

    private async void HandleQuickAddCustomAppMultiOpen()
    {
        _flyoutForm.SuppressAutoClose = true;
        string? exePath = null;
        try
        {
            using var ofd = new OpenFileDialog
            {
                Title = "选择需要隔离多开的桌面应用程序 (.exe)",
                Filter = "应用程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (ofd.ShowDialog() == DialogResult.OK)
            {
                exePath = ofd.FileName;
            }
        }
        finally
        {
            _flyoutForm.SuppressAutoClose = false;
        }

        if (string.IsNullOrWhiteSpace(exePath)) return;
        var profile = MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.CustomApp,
            Path.GetFileNameWithoutExtension(exePath) + " 多开",
            customExePath: exePath,
            appDataOverride: _appDataOverride,
            reuseExistingForBinding: false);
        var res = await Task.Run(() => MultiInstanceManager.LaunchInstanceAsync(profile.InstanceId, _settings, _codexHomeOverride, _appDataOverride));
        _instances = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
        SyncUiFromStatus(res.Message);
    }

    // ==================== Codex Actions (100% Preserved) ====================

    private void SetupSessionsRolloutWatcher()
    {
        try
        {
            var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
            var sessionsRoot = Path.Combine(codexHome, "sessions");
            Directory.CreateDirectory(sessionsRoot);

            var watcher = new FileSystemWatcher(sessionsRoot, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };

            FileSystemEventHandler onChanged = (_, e) =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (!string.IsNullOrWhiteSpace(e.FullPath)) _dirtyRolloutPaths[e.FullPath] = 1;
                _uiContext.Post(_ =>
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        _rolloutDebounceTimer.Stop();
                        _rolloutDebounceTimer.Start();
                    }
                }, null);
            };

            watcher.Changed += onChanged;
            watcher.Created += onChanged;
            _sessionsWatcher = watcher;
        }
        catch
        {
        }
    }

    private async Task OnCodexRolloutActivityDebouncedAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || _isSwitching) return;
        var activeMode = _codexStatus?.Config.ActiveMode
            ?? CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride).ActiveMode;
        if (activeMode != CodexModeKind.ChatGptAccount) return;

        var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
        var minEventUtc = _settings.LastAccountOrModeSwitchUtc is { } persistedUtc && persistedUtc > _lastModeOrAccountSwitchUtc
            ? persistedUtc
            : _lastModeOrAccountSwitchUtc;
        var accountKey = _codexStatus?.Account.SelectedAccountKey ?? _settings.SelectedChatGptAccountKey;
        var dirtySnapshot = _dirtyRolloutPaths.Keys.ToArray();
        foreach (var k in dirtySnapshot) _dirtyRolloutPaths.TryRemove(k, out _);

        var rolloutQuota = await Task.Run(() => CodexQuotaService.TryReadLatestQuotaFromRollouts(codexHome, minEventUtc, dirtySnapshot));
        if (rolloutQuota is null || Volatile.Read(ref _disposed) != 0
            || _isSwitching || minEventUtc < _lastModeOrAccountSwitchUtc
            || accountKey != (_codexStatus?.Account.SelectedAccountKey ?? _settings.SelectedChatGptAccountKey))
        {
            return;
        }

        if (rolloutQuota.IsQuotaExhausted && !rolloutQuota.IsAuthoritativeLive)
        {
            if (_settings.AutoFailoverOnQuotaZero)
            {
                await TriggerCodexAutoQuotaFailoverAsync(rolloutQuota);
                return;
            }

            var liveVerify = await Task.Run(() => CodexQuotaService.ProbeLiveQuotaAsync(codexHome, _cts.Token));
            if (liveVerify is not null)
            {
                _lastLiveQuotaProbeUtc = DateTime.UtcNow;
                rolloutQuota = liveVerify;
            }
        }

        rolloutQuota = CodexQuotaService.UpdateCachedQuota(accountKey, rolloutQuota);
        if (_codexStatus?.ActiveQuota is { } currentQuota
            && !rolloutQuota.IsAuthoritativeLive
            && currentQuota.SampledAtUtc >= rolloutQuota.SampledAtUtc)
        {
            return;
        }

        if (_codexStatus is not null)
        {
            _codexStatus = _codexStatus with { ActiveQuota = rolloutQuota };
            SyncUiFromStatus();
        }

        if (_settings.AutoFailoverOnQuotaZero && rolloutQuota.IsQuotaExhausted)
        {
            await TriggerCodexAutoQuotaFailoverAsync(rolloutQuota);
        }
    }

    private async Task TriggerCodexAutoQuotaFailoverAsync(AccountQuotaSnapshot? observedQuota)
    {
        if (Volatile.Read(ref _disposed) != 0
            || _isSwitching
            || !_settings.AutoFailoverOnQuotaZero
            || (DateTime.UtcNow - _lastAutoFailoverUtc) < TimeSpan.FromSeconds(25))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _failoverInFlight, 1, 0) != 0) return;

        _isSwitching = true;
        SyncUiFromStatus("检测到 Codex 账号额度受限，正在查找可用账号或网关…");
        try
        {
            var shouldRestart = _settings.AutoRestartDesktop && CodexDesktopController.IsCodexDesktopRunning();
            var failover = await Task.Run(() => SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                _settings,
                restartRunningDesktop: shouldRestart,
                _codexHomeOverride,
                _appDataOverride,
                syncRealSystemProcesses: true,
                preObservedQuota: observedQuota,
                cancellationToken: _cts.Token));

            _lastAutoFailoverUtc = DateTime.UtcNow;
            _codexStatus = failover.Status;
            _isSwitching = false;

            if (failover.Switched)
            {
                _lastModeOrAccountSwitchUtc = DateTime.UtcNow;
                _settings.LastAccountOrModeSwitchUtc = _lastModeOrAccountSwitchUtc;
                _settings.TrySave(_appDataOverride);
                _lastLiveQuotaProbeUtc = DateTime.UtcNow;
                SyncUiFromStatus(failover.Message);
                _trayIcon.ShowBalloonTip(4500, "Codex 额度受限 · 已自动切换", failover.Message, ToolTipIcon.Info);
            }
            else if (failover.Triggered)
            {
                SyncUiFromStatus(failover.Message);
                _trayIcon.ShowBalloonTip(4500, "Codex 额度受限", failover.Message, ToolTipIcon.Warning);
            }
            else
            {
                SyncUiFromStatus();
            }
        }
        catch (Exception ex)
        {
            _isSwitching = false;
            SyncUiFromStatus($"自动切换失败：{ex.Message}");
        }
        finally
        {
            _isSwitching = false;
            Interlocked.Exchange(ref _failoverInFlight, 0);
        }
    }

    private void ShowCodexAccountPopup(Rectangle anchorScreenBounds)
    {
        PopulateCodexAccountMenuItems(_popupMenu.Items);
        _flyoutForm.SuppressAutoClose = true;
        _popupMenu.Show(new Point(anchorScreenBounds.Left, anchorScreenBounds.Bottom + 4));
    }

    private void PopulateCodexAccountMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var saved = _codexStatus?.Account.SavedAccounts
            ?? CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        var isAccountMode = _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount;

        if (saved.Count == 0)
        {
            target.Add(new ToolStripMenuItem("暂无已保存的 Codex 账号") { Enabled = false });
        }
        else
        {
            foreach (var acc in saved)
            {
                var cachedQuota = (isAccountMode && acc.IsSelected ? _codexStatus?.ActiveQuota : null)
                    ?? CodexQuotaService.GetCachedQuota(acc.AccountKey);
                var quotaSuffix = cachedQuota is not null ? $" · {cachedQuota.FormatCompactBadgeSuffix()}" : string.Empty;
                var item = new ToolStripMenuItem(acc.DisplayLabel + quotaSuffix)
                {
                    Checked = isAccountMode && acc.IsSelected
                };
                var capturedKey = acc.AccountKey;
                item.Click += async (_, _) => await SwitchToSavedCodexAccountAsync(capturedKey);
                target.Add(item);
            }
        }

        target.Add(new ToolStripSeparator());
        if (saved.Count > 0)
        {
            var probeAllItem = new ToolStripMenuItem("🔄 检测全部 Codex 账号 5h 额度");
            probeAllItem.Click += async (_, _) => await ProbeAllCodexAccountsQuotaAsync();
            target.Add(probeAllItem);

            var multiSub = new ToolStripMenuItem("🚀 多开指定 Codex 账号窗口");
            foreach (var acc in saved)
            {
                var mi = new ToolStripMenuItem(acc.DisplayLabel);
                var capturedKey = acc.AccountKey;
                mi.Click += async (_, _) => await HandleQuickMultiOpenCodexAsync(capturedKey, null);
                multiSub.DropDownItems.Add(mi);
            }

            target.Add(multiSub);
        }

        var importItem = new ToolStripMenuItem("➕ 导入新账号 (选择 auth.json)…");
        importItem.Click += async (_, _) => await HandleImportCodexAuthJsonAsync();
        target.Add(importItem);

        var importCockpitCodexItem = new ToolStripMenuItem("🚀 从 Cockpit Tools 导入 Codex 账号");
        importCockpitCodexItem.Click += async (_, _) => await HandleImportCodexFromCockpitToolsAsync();
        target.Add(importCockpitCodexItem);

        var exportMenu = new ToolStripMenuItem("导出 auth.json") { Enabled = saved.Count > 0 };
        foreach (var account in saved)
        {
            var item = new ToolStripMenuItem(account.DisplayLabel + "…");
            item.Click += (_, _) => HandleExportCodexAuthJson(account);
            exportMenu.DropDownItems.Add(item);
        }
        target.Add(exportMenu);

        var browserItem = new ToolStripMenuItem("🌐 浏览器登录新账号 (codex login)…");
        browserItem.Click += async (_, _) => await HandleCodexBrowserLoginAsync();
        target.Add(browserItem);

        var repairItem = new ToolStripMenuItem("🔧 修复旧对话跨账号报错并重启桌面端");
        repairItem.Click += async (_, _) => await HandleRepairCodexSessionsAsync();
        target.Add(repairItem);

        if (saved.Count > 1)
        {
            var deleteMenu = new ToolStripMenuItem("移除已存 Codex 账号");
            foreach (var acc in saved)
            {
                var delItem = new ToolStripMenuItem($"移除 {acc.DisplayLabel}");
                var capturedKey = acc.AccountKey;
                delItem.Click += async (_, _) =>
                {
                    CodexAuthVault.RemoveSavedAccount(capturedKey, _settings, _appDataOverride);
                    await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: "已移除该保存的 Codex 账号。");
                };
                deleteMenu.DropDownItems.Add(delItem);
            }

            target.Add(deleteMenu);
        }
    }

    private async Task ProbeAllCodexAccountsQuotaAsync()
    {
        var saved = CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        if (saved.Count == 0) return;
        SyncFlyout($"正在检测 {saved.Count} 个 Codex 账号的 5h 额度…");
        var checkedCount = 0;
        var availableCount = 0;
        await Task.Run(async () =>
        {
            foreach (var acc in saved)
            {
                if (acc.IsExpired || _cts.IsCancellationRequested) continue;
                var snap = await CodexQuotaService.ProbeSavedVaultAccountQuotaAsync(acc.AccountKey, _appDataOverride, _cts.Token)
                    .ConfigureAwait(false);
                if (snap is not null)
                {
                    Interlocked.Increment(ref checkedCount);
                    if (!snap.IsQuotaExhausted && snap.EffectiveFiveHourRemainingPercent is > 0)
                    {
                        Interlocked.Increment(ref availableCount);
                    }
                }
            }
        });

        await RefreshAllStatusesAsync(
            probeNetwork: false,
            feedbackOverride: $"已检测 {checkedCount} 个 Codex 账号，其中 {availableCount} 个仍有 5h 额度。");
    }

    private async Task SwitchToSavedCodexAccountAsync(string accountKey)
    {
        if (_isSwitching) return;
        await ExecuteCodexSwitchAsync(CodexModeKind.ChatGptAccount, null, savedAccountKey: accountKey);
    }

    private async Task HandleQuickToggleCodexAsync()
    {
        var current = _codexStatus?.Config ?? CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride);
        if (current.ActiveMode == CodexModeKind.CustomGateway)
        {
            await ExecuteCodexSwitchAsync(CodexModeKind.ChatGptAccount, null);
        }
        else
        {
            var gwId = SwitchCoordinator.SelectDefaultGatewayId(current, _settings);
            await ExecuteCodexSwitchAsync(CodexModeKind.CustomGateway, gwId);
        }
    }

    private async Task ExecuteCodexSwitchAsync(CodexModeKind targetMode, string? providerId, string? savedAccountKey = null)
    {
        if (_isSwitching) return;
        var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
        var shouldRestart = _settings.AutoRestartDesktop && CodexDesktopController.IsCodexDesktopRunning();

        if (shouldRestart)
        {
            var activity = CodexDesktopController.CheckRecentSessionActivity(codexHome, TimeSpan.FromSeconds(6));
            if (activity.IsLikelyBusy)
            {
                _flyoutForm.SuppressAutoClose = true;
                try
                {
                    var choice = MessageBox.Show(
                        $"检测到 Codex 会话文件在 {activity.SecondsSinceLastWrite:0} 秒前仍有写入。\n" +
                        "注意：必须重启 Codex 桌面端才能断开旧连接！\n\n【是】立即重启（推荐）  【否】仅写配置  【取消】放弃切换",
                        "需要重启 Codex 桌面端",
                        MessageBoxButtons.YesNoCancel,
                        MessageBoxIcon.Warning);
                    if (choice == DialogResult.Cancel) return;
                    if (choice == DialogResult.No) shouldRestart = false;
                }
                finally
                {
                    _flyoutForm.SuppressAutoClose = false;
                }
            }
        }

        _isSwitching = true;
        SyncUiFromStatus("正在切换 Codex 配置并同步进程…");
        try
        {
            string? prefixMessage = null;
            if (savedAccountKey is not null
                && !CodexAuthVault.TrySelectSavedAccount(savedAccountKey, codexHome, _settings, _appDataOverride, out prefixMessage))
            {
                _isSwitching = false;
                SyncFlyout(prefixMessage);
                return;
            }

            var result = await Task.Run(() => SwitchCoordinator.ExecuteSwitchAsync(
                targetMode,
                providerId,
                restartRunningDesktop: shouldRestart,
                launchDesktopIfClosed: false,
                _settings,
                _codexHomeOverride,
                _appDataOverride,
                validateWithCli: false,
                probeNetworkAfter: false));

            if (result.Success)
            {
                _lastModeOrAccountSwitchUtc = DateTime.UtcNow;
                _settings.LastAccountOrModeSwitchUtc = _lastModeOrAccountSwitchUtc;
                _settings.TrySave(_appDataOverride);
            }

            _codexStatus = result.UpdatedStatus;
            _isSwitching = false;
            var finalMsg = string.IsNullOrWhiteSpace(prefixMessage) ? result.Message : $"{prefixMessage} {result.Message}";
            SyncUiFromStatus(finalMsg);

            _trayIcon.ShowBalloonTip(
                3000,
                result.Success ? "Codex 模式已切换" : "Codex 模式切换失败",
                finalMsg,
                result.Success ? (result.NeedsChatGptBrowserLogin ? ToolTipIcon.Warning : ToolTipIcon.Info) : ToolTipIcon.Error);

            if (targetMode == CodexModeKind.CustomGateway)
            {
                _ = RefreshAllStatusesAsync(probeNetwork: true, probeCodexQuotaLive: false, probeAgQuotaLive: false, feedbackOverride: finalMsg);
            }
            else if (result.Success && !result.NeedsChatGptBrowserLogin)
            {
                _ = RefreshAllStatusesAsync(probeNetwork: false, probeCodexQuotaLive: true, probeAgQuotaLive: false, feedbackOverride: finalMsg);
            }
        }
        catch (Exception ex)
        {
            _isSwitching = false;
            SyncUiFromStatus($"切换异常：{ex.Message}");
        }
    }

    private void HandleExportCodexAuthJson(SavedChatGptAccount account)
    {
        _flyoutForm.SuppressAutoClose = true;
        try
        {
            using var dialog = new SaveFileDialog
            {
                Title = $"导出 Codex 登录凭据 · {account.DisplayLabel}",
                FileName = "auth.json",
                Filter = "JSON 凭据文件 (*.json)|*.json",
                DefaultExt = "json",
                OverwritePrompt = true,
                CheckPathExists = true,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
            var exported = CodexAuthVault.TryExportSavedAccount(
                account.AccountKey, dialog.FileName, codexHome, _appDataOverride, out var message);
            SyncFlyout(message);
            _trayIcon.ShowBalloonTip(3500, "Codex 凭据导出", message, exported ? ToolTipIcon.Info : ToolTipIcon.Error);
        }
        finally
        {
            _flyoutForm.SuppressAutoClose = false;
        }
    }

    private async Task HandleImportCodexAuthJsonAsync()
    {
        _flyoutForm.SuppressAutoClose = true;
        string? selectedFile = null;
        try
        {
            using var dialog = new OpenFileDialog
            {
                Title = "选择 ChatGPT 登录凭证文件 (auth.json)",
                Filter = "JSON 凭证文件 (auth.json;*.json)|auth.json;*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog() == DialogResult.OK) selectedFile = dialog.FileName;
        }
        finally
        {
            _flyoutForm.SuppressAutoClose = false;
        }

        if (string.IsNullOrWhiteSpace(selectedFile)) return;
        var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
        var ok = CodexAuthVault.TryImportAuthFile(selectedFile, codexHome, CodexModeKind.ChatGptAccount, _appDataOverride, out var msg, saveOnly: true);
        await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
        _trayIcon.ShowBalloonTip(3500, ok ? "凭证已导入" : "凭证导入失败", msg, ok ? ToolTipIcon.Info : ToolTipIcon.Error);
    }

    private async Task HandleCodexBrowserLoginAsync()
    {
        var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
        await Task.Run(() =>
        {
            CodexDesktopController.StopCcSwitchProcesses();
            CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, _settings, codexHome, _appDataOverride, false, true);
        });

        var authPath = CodexAuthVault.GetAuthJsonPath(codexHome);
        var beforeTicks = File.Exists(authPath) ? File.GetLastWriteTimeUtc(authPath).Ticks : 0L;
        if (!CodexAuthVault.TryLaunchBrowserLoginForNewAccount(codexHome, _appDataOverride, out var msg))
        {
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
            return;
        }

        await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
        _trayIcon.ShowBalloonTip(3000, "ChatGPT 账号登录", msg, ToolTipIcon.Info);
        _ = WatchCodexBrowserLoginCompletionAsync(codexHome, beforeTicks, _cts.Token);
    }

    private async Task WatchCodexBrowserLoginCompletionAsync(string codexHome, long beforeTicks, CancellationToken token)
    {
        var authPath = CodexAuthVault.GetAuthJsonPath(codexHome);
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
        while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
        {
            await Task.Delay(1000, token).ConfigureAwait(false);
            if (!File.Exists(authPath)) continue;
            long writeTicks;
            try { writeTicks = File.GetLastWriteTimeUtc(authPath).Ticks; } catch { continue; }
            if (writeTicks <= beforeTicks) continue;

            var summary = CodexAuthVault.InspectAndSyncBackup(codexHome, _appDataOverride, allowEmbeddedSeed: null, _settings);
            if (!summary.IsLoggedIn) continue;

            if (!string.IsNullOrWhiteSpace(summary.SelectedAccountKey))
            {
                _settings.SelectedChatGptAccountKey = summary.SelectedAccountKey;
            }

            _lastModeOrAccountSwitchUtc = DateTime.UtcNow;
            _settings.LastAccountOrModeSwitchUtc = _lastModeOrAccountSwitchUtc;
            _settings.TrySave(_appDataOverride);
            CodexDesktopController.StopCcSwitchProcesses();
            if (_settings.AutoRestartDesktop && CodexDesktopController.IsCodexDesktopRunning())
            {
                await CodexDesktopController.RestartOrLaunchCodexDesktopAsync(
                    false, () => CodexDesktopController.SyncLocalThreadProviders(codexHome, "openai")).ConfigureAwait(false);
            }
            else
            {
                CodexDesktopController.SyncLocalThreadProviders(codexHome, "openai");
            }

            _uiContext.Post(async _ =>
            {
                await RefreshAllStatusesAsync(probeNetwork: false, probeCodexQuotaLive: true, feedbackOverride: $"新账号登录成功：{summary.StatusText}");
                _trayIcon.ShowBalloonTip(3500, "新账号已保存并生效", summary.StatusText, ToolTipIcon.Info);
            }, null);
            return;
        }
    }

    private async Task HandleRepairCodexSessionsAsync()
    {
        if (_isSwitching) return;
        _isSwitching = true;
        SyncFlyout("正在解锁历史会话并清理跨账号加密块…");
        try
        {
            var snap = CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride);
            CodexAuthVault.InspectAndSyncBackup(snap.CodexHome, _appDataOverride, allowEmbeddedSeed: null, _settings);
            var targetProvider = snap.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(snap.ActiveProviderId)
                ? snap.ActiveProviderId : "openai";
            if (snap.ActiveMode == CodexModeKind.ChatGptAccount) CodexDesktopController.StopCcSwitchProcesses();

            var cleanedFiles = 0;
            var wasRunning = CodexDesktopController.IsCodexDesktopRunning();
            await Task.Run(() => CodexDesktopController.RestartOrLaunchCodexDesktopAsync(
                false, () => { cleanedFiles = CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, targetProvider); }));
            _isSwitching = false;
            var msg = $"已修复 {cleanedFiles} 个会话文件并解除账号绑定。" + (wasRunning ? " 已重启桌面端。" : string.Empty);
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: msg);
        }
        finally
        {
            _isSwitching = false;
        }
    }

    private async Task HandleManualRestartCodexAsync()
    {
        if (_isSwitching) return;
        _isSwitching = true;
        SyncFlyout("正在启动 / 重启 Codex 桌面端…");
        try
        {
            var snap = CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride);
            var targetProvider = snap.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(snap.ActiveProviderId)
                ? snap.ActiveProviderId : "openai";
            if (snap.ActiveMode == CodexModeKind.ChatGptAccount) CodexDesktopController.StopCcSwitchProcesses();
            var outcome = await Task.Run(() => CodexDesktopController.RestartOrLaunchCodexDesktopAsync(
                true, () => CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, targetProvider)));
            _isSwitching = false;
            await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: outcome.Message);
        }
        finally
        {
            _isSwitching = false;
        }
    }

    // ==================== Shared UI Sync & Pipe ====================

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        _palette = SwitcherPalette.Current();
        if (_tokenUsageForm is { IsDisposed: false })
        {
            _tokenUsageForm.UpdatePalette(_palette);
        }
        SyncUiFromStatus();
    }

    private void ShowFlyoutAtBestAnchor()
    {
        if (_badgeForm.Visible)
        {
            _flyoutForm.SelectTab(_attachedBadgeApp == SwitcherAppTarget.Antigravity
                ? FlyoutSectionTab.Antigravity
                : FlyoutSectionTab.Codex);
            _flyoutForm.ShowAnchored(_badgeForm.Bounds);
        }
        else
        {
            _flyoutForm.ShowNearCursor();
        }
    }

    private void SyncUiFromStatus(string? feedback = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var activeAppForIcon = _flyoutForm.ActiveTab == FlyoutSectionTab.Antigravity
            ? SwitcherAppTarget.Antigravity
            : SwitcherAppTarget.Codex;
        var iconHealthy = activeAppForIcon == SwitcherAppTarget.Antigravity
            ? (_agStatus?.IsHealthy ?? false)
            : (_codexStatus?.IsCurrentModeHealthy ?? true);

        _trayIcon.Icon = TrayIconFactory.GetCachedAppIcon(
            activeAppForIcon,
            _codexStatus?.Config.ActiveMode ?? CodexModeKind.ChatGptAccount,
            iconHealthy);

        var tooltip = activeAppForIcon == SwitcherAppTarget.Antigravity && _agStatus is not null
            ? _agStatus.TrayTooltipText
            : _codexStatus?.TrayTooltipText ?? "FTC Switcher · Codex & 反重力多账号切换";
        _trayIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];

        if (_codexStatus is not null)
        {
            _codexHeaderItem.Text = $"Codex：{_codexStatus.BadgeShortText}";
            _quickToggleCodexItem.Text = _codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway
                ? "⚡ Codex：切换到 ChatGPT 账号"
                : $"⚡ Codex：切换到自定义网关 ({SwitchCoordinator.SelectDefaultGatewayId(_codexStatus.Config, _settings) ?? "API"})";
            PopulateCodexAccountMenuItems(_codexAccountsSubMenu.DropDownItems);
            RebuildGatewayMenuItems(_codexStatus);
        }

        if (_agStatus is not null)
        {
            _agHeaderItem.Text = $"反重力：{_agStatus.BadgeShortText}";
            PopulateAntigravityAccountMenuItems(_agAccountsSubMenu.DropDownItems);
        }

        var runningInstances = _instances.Count(i => i.IsRunning);
        _multiInstanceMenuItem.Text = runningInstances > 0
            ? $"🚀 应用多开管理器 ({runningInstances} 运行中)…"
            : "🚀 应用多开管理器…";
        _geminiRelayMenuItem.Text = _geminiMcpServer.IsRunning
            ? $"⚡ 反重力 → Gemini 额度接力台 (MCP:{_geminiMcpServer.Port} 运行中)…"
            : "⚡ 反重力 → Gemini 额度接力台…";

        SyncFlyout(feedback);
        TrackHostWindow();
    }

    private void SyncFlyout(string? feedback = null)
    {
        var (codexUsage, agUsage) = GetCachedFlyoutUsage(_settings.TokenUsageRange);
        _flyoutForm.BindState(_codexStatus, _settings, _palette, _isSwitching, feedback, _agStatus, _instances, codexUsage, agUsage);
    }

    private void RebuildGatewayMenuItems(SwitcherStatusReport report)
    {
        _gatewaysRootItem.DropDownItems.Clear();
        if (report.Config.CustomProviders.Count == 0)
        {
            _gatewaysRootItem.DropDownItems.Add(new ToolStripMenuItem("未在 config.toml 中配置网关") { Enabled = false });
            return;
        }

        foreach (var provider in report.Config.CustomProviders)
        {
            var isCurrent = report.Config.ActiveMode == CodexModeKind.CustomGateway
                && string.Equals(report.Config.ActiveProviderId, provider.Id, StringComparison.OrdinalIgnoreCase);
            var health = report.Gateways.FirstOrDefault(g => g.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase));
            var healthNote = health is not null ? $" · {health.StatusText}" : string.Empty;
            var item = new ToolStripMenuItem($"{provider.DisplayName} ({provider.Id}){healthNote}") { Checked = isCurrent };
            var capturedId = provider.Id;
            item.Click += async (_, _) => await ExecuteCodexSwitchAsync(CodexModeKind.CustomGateway, capturedId);
            _gatewaysRootItem.DropDownItems.Add(item);
        }
    }

    private async Task RunWakePipeServerAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    WakePipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                _uiContext.Post(_ => ShowFlyoutAtBestAnchor(), null);
            }
            catch (OperationCanceledException) { break; }
            catch { try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; } }
        }
    }

    private void ExitCleanly()
    {
        Dispose(true);
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _cts.Cancel();
            if (_sessionsWatcher is not null)
            {
                try { _sessionsWatcher.EnableRaisingEvents = false; } catch { }
                _sessionsWatcher.Dispose();
                _sessionsWatcher = null;
            }

            _winEventTracker.Dispose();
            _fallbackWindowTimer.Stop();
            _statusPollTimer.Stop();
            _rolloutDebounceTimer.Stop();
            _fallbackWindowTimer.Dispose();
            _statusPollTimer.Dispose();
            _rolloutDebounceTimer.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            TrayIconFactory.DisposeCachedIcons();
            _popupMenu.Dispose();
            _menu.Dispose();
            _flyoutForm.Dispose();
            _badgeForm.Dispose();
            try { _geminiRelayForm?.Close(); _geminiRelayForm?.Dispose(); } catch { }
            try { _tokenUsageForm?.Close(); _tokenUsageForm?.Dispose(); } catch { }
            _geminiMcpServer.Dispose();
            _cts.Dispose();
        }

        base.Dispose(disposing);
    }
}
