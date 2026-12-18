using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenFileDialog = System.Windows.Forms.OpenFileDialog;
using SaveFileDialog = System.Windows.Forms.SaveFileDialog;

namespace FtcSwitcher;

internal sealed class SwitcherTrayContext : ApplicationContext
{
    public const string WakePipeName = "FtcSwitcher.Wake";

    private readonly string? _codexHomeOverride, _antigravityHomeOverride, _appDataOverride;
    private readonly SwitcherSettings _settings;
    private readonly ModeBadgeForm _badgeForm = new();
    private readonly SwitcherFlyoutForm _flyoutForm = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _menu = new(), _popupMenu = new(), _badgeContextMenu = new();
    private readonly SynchronizationContext _uiContext;
    private readonly WinEventWindowTracker _winEventTracker;

    private readonly ToolStripMenuItem _codexAccountsSubMenu, _agAccountsSubMenu;
    private readonly ToolStripMenuItem _multiInstanceMenuItem, _toggleBadgeStyleMenuItem;
    private readonly ToolStripMenuItem _orbAlwaysVisibleMenuItem, _meetingModeMenuItem, _startupMenuItem, _adminStatusMenuItem;
    private bool _syncingStartupCheck;

    private readonly System.Windows.Forms.Timer _fallbackWindowTimer, _statusPollTimer, _rolloutDebounceTimer, _idleMemoryTrimTimer;
    private System.Windows.Forms.Timer? _startupCloudSyncTimer;
    private TaskbarCreatedWatcher? _taskbarWatcher;
    private readonly ConcurrentDictionary<string, byte> _dirtyRolloutPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private FileSystemWatcher? _sessionsWatcher;

    private GeminiWebMcpServer? _geminiMcpServer;
    private MobileAgentSessionManager? _mobileAgents;
    private MobileRemoteServer? _mobileRemoteServer;
    private ScreenshotPinManager? _screenshotPinManager;
    private readonly CompanionStateEngine _companionEngine = new();
    private readonly CompanionEventAggregator _companionEvents = new();
    private readonly True3D.StageQualityGovernor _stageQualityGovernor = new(True3D.StageQualityTier.Balanced);
    private readonly Companion.MeetingModeController _meetingMode = new();
    private Companion.AetherCompanionRuntime? _aetherRuntime;
    private LocalOtlpEventReceiver? _localOtlpReceiver;
    private bool _antiCheatSuppressed;
    private readonly Dictionary<string, string> _lastExternalApprovalTools = new(StringComparer.OrdinalIgnoreCase);
    private long _companionPollSeq;
    private CompanionBubbleForm? _companionBubble;
    private OrbRadialWheelForm? _activeRadialWheel;
    private True3D.AudioSpectrumPulseService? _audioPulseService;
    private System.Windows.Forms.Timer? _pulseTimer;
    private SkillHotkeyWindow? _skillHotkeyWindow;
    private CompanionLiveState _lastCompanionAnimState = CompanionLiveState.Idle;
    private bool _lastPulseNonZero;
    private int _companionPollTicks, _companionProbeInFlight, _memoryGuardTicks;
    private bool _trimForceNext, _initialRefreshTrimmed;
    private GeminiRelayForm? _geminiRelayForm;
    private MobileRemoteForm? _mobileRemoteForm;
    private StyleStudioForm? _styleStudioForm;
    private TokenUsageForm? _tokenUsageForm;
    private AccountManagerForm? _accountManagerForm;
    private CloudSyncForm? _cloudSyncForm;
    private Forge.ForgeWorkshopForm? _forgeWorkshopForm;
    private Companion.AetherControlCenterForm? _aetherControlCenterForm;
    private readonly object _usageCacheLock = new();
    private readonly Dictionary<(TokenUsageSourceFilter Source, TokenUsageRangePreset Range), TokenUsageSummaryReport> _usageCache = new();
    private readonly Dictionary<TokenUsageRangePreset, DateTime> _usageRangeRefreshedUtc = new();
    private int _usageRefreshSeq, _failoverInFlight, _agFailoverInFlight, _trackQueued, _pollBusy, _disposed;

    private SwitcherPalette _palette = SwitcherPalette.Current();
    private SwitcherStatusReport? _codexStatus;
    private AntigravityStatusReport? _agStatus;
    private IReadOnlyList<MultiInstanceRuntimeView> _instances = [];
    private CodexHostWindow? _currentHostWindow;
    private SwitcherAppTarget _attachedBadgeApp = SwitcherAppTarget.Codex;

    private DateTime _lastModeOrAccountSwitchUtc;
    private DateTime _lastAutoFailoverUtc = DateTime.MinValue, _lastAgAutoFailoverUtc = DateTime.MinValue;
    private DateTime _lastQuotaAlertUtc = DateTime.MinValue, _lastAgQuotaAlertUtc = DateTime.MinValue;
    private DateTime _lastLiveQuotaProbeUtc = DateTime.MinValue, _lastAgLiveQuotaProbeUtc = DateTime.MinValue, _lastAgKeepAliveUtc = DateTime.MinValue;
    private DateTime _lastGeminiRelayAutoOpenUtc = DateTime.MinValue;
    private bool _isSwitching;

    public SwitcherTrayContext(
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        string? antigravityHomeOverride = null,
        bool showPanelOnStartup = true,
        bool openAccountManagerOnStartup = false)
    {
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        _antigravityHomeOverride = antigravityHomeOverride;
        _settings = SwitcherSettings.Load(_appDataOverride);
        _palette = SwitcherPalette.FromSettings(_settings);
        ModernFormBase.SetGlobalStyle(_palette, _settings.CornerStyle, _settings.UiWindowOpacityPercent);
        _lastModeOrAccountSwitchUtc = _settings.LastAccountOrModeSwitchUtc ?? DateTime.UtcNow.AddHours(-6);
        _ = _badgeForm.Handle;
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        ModernMenuStyling.Apply(_menu, _palette, _settings.CornerStyle);
        ModernMenuStyling.Apply(_popupMenu, _palette, _settings.CornerStyle);
        ModernMenuStyling.Apply(_badgeContextMenu, _palette, _settings.CornerStyle);

        _flyoutForm.SelectTab(_settings.LastActiveAppTab == SwitcherAppTarget.Antigravity ? FlyoutSectionTab.Antigravity : FlyoutSectionTab.Codex);

        // Streamlined lazy submenus (placeholder guarantees submenu arrow + zero idle allocations until opened)
        _agAccountsSubMenu = LazySubMenu("反重力账号切换", PopulateAntigravityAccountMenuItems);
        _codexAccountsSubMenu = LazySubMenu("Codex 账号切换", PopulateCodexAccountMenuItems);
        _multiInstanceMenuItem = MenuItem("🚀 应用多开管理器…", OpenMultiInstanceManager);
        _toggleBadgeStyleMenuItem = MenuItem(_settings.BadgeStyle == BadgeVisualMode.CuteOrb ? "💊 切回胶囊横条" : "🔮 切为可爱悬浮球", ToggleBadgeStyle);

        _orbAlwaysVisibleMenuItem = CheckItem("悬浮球桌面全局常驻", _settings.OrbAlwaysVisible, v => { _settings.OrbAlwaysVisible = v; _settings.TrySave(_appDataOverride); TrackHostWindow(); });
        _meetingModeMenuItem = CheckItem("🤫 会议/演示模式（隐藏伴侣与停采）", false, v => SetMeetingMode(v));
        _startupMenuItem = CheckItem("开机极速自启（管理员最高优先级）", SwitcherSettings.IsRunAtStartupEnabled(), HandleToggleRunAtStartup);
        var isAdminNow = StartupElevationService.IsCurrentProcessElevated();
        _adminStatusMenuItem = isAdminNow
            ? new ToolStripMenuItem("🛡 当前已运行于管理员最高权限") { Enabled = false }
            : MenuItem("🛡 以管理员身份重启", HandleRelaunchAsAdministrator);

        _menu.Opening += (_, _) => SyncStartupCheckFromRegistry();
        _menu.Items.AddRange(new ToolStripItem[]
        {
            MenuItem("打开主面板…", ShowFlyoutAtBestAnchor),
            MenuItem("🗂 账号管理中心…", () => OpenAccountManagerDialog(_flyoutForm.ActiveTab == FlyoutSectionTab.Codex ? AccountManagerPlatform.Codex : AccountManagerPlatform.Antigravity)),
            MenuItem("☁️ 云同步与我的记忆…", OpenCloudSyncDialog),
            _multiInstanceMenuItem,
            MenuItem("🧺 桌面晾衣架", () => _screenshotPinManager?.ToggleClothesline()),
            new ToolStripSeparator(),
            _agAccountsSubMenu,
            _codexAccountsSubMenu,
            LazySubMenu("🛡 刷新与防封策略", PopulateQuotaPolicyMenuItems),
            new ToolStripSeparator(),
            MenuItem("🎨 外观与样式工坊…", OpenStyleStudioDialog),
            MenuItem("✨ Project AETHER 控制中心…", OpenAetherControlCenterDialog),
            MenuItem("🎬 创作工坊 (Forge)…", OpenForgeWorkshopDialog),
            _meetingModeMenuItem,
            _toggleBadgeStyleMenuItem,
            _orbAlwaysVisibleMenuItem,
            _startupMenuItem,
            _adminStatusMenuItem,
            new ToolStripSeparator(),
            MenuItem("退出 FTC Switcher", ExitCleanly)
        });
        ModernMenuStyling.Apply(_menu, _palette, _settings.CornerStyle);

        _popupMenu.Closed += (_, _) => _uiContext.Post(_ => _flyoutForm.SuppressAutoClose = false, null);

        _badgeContextMenu.Closed += (_, _) => ScheduleIdleMemoryTrim(2500);
        _menu.Closed += (_, _) => ScheduleIdleMemoryTrim(2500);

        _trayIcon = new NotifyIcon
        {
            Icon = TrayIconFactory.GetCachedAppIcon(_settings.LastActiveAppTab, CodexModeKind.ChatGptAccount, healthy: true),
            Text = "FTC Switcher · Codex & 反重力多账号切换",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (_flyoutForm.Visible) _flyoutForm.Hide();
            else _flyoutForm.ShowNearCursor();
        };

        WireBadgeAndFlyoutEvents();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _winEventTracker = new WinEventWindowTracker(ScheduleWindowTrack);
        _fallbackWindowTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _fallbackWindowTimer.Tick += (_, _) =>
        {
            TrackHostWindow();
            if (++_companionPollTicks >= 5) // ~3.75s lightweight companion activity check (zero extra timers!)
            {
                _companionPollTicks = 0;
                PollCompanionLiveStateAsync();
            }
            if (++_memoryGuardTicks >= 8) // ~6s working-set guard keeping live 3D companion strictly < 50 MB
            {
                _memoryGuardTicks = 0;
                if (!_badgeForm.IsDragging && !HasOpenSecondaryDialog() && !UiMotionClock.IsActive
                    && (ProcessMemoryTrimmer.GetCurrentWorkingSetBytes() > 42L * 1024 * 1024
                        || ProcessMemoryTrimmer.GetCurrentPrivateWorkingSetBytes() > 30L * 1024 * 1024))
                {
                    _badgeForm.LiveViewport?.RequestGpuMemoryTrim();
                    ProcessMemoryTrimmer.TrimIdleMemory(force: false, minCooldownMs: 10_000);
                }
            }
        };
        _fallbackWindowTimer.Start();

        _rolloutDebounceTimer = new System.Windows.Forms.Timer { Interval = 450 };
        _rolloutDebounceTimer.Tick += async (_, _) => { _rolloutDebounceTimer.Stop(); await OnCodexRolloutActivityDebouncedAsync(); };
        SetupSessionsRolloutWatcher();

        _idleMemoryTrimTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        _idleMemoryTrimTimer.Tick += (_, _) =>
        {
            _idleMemoryTrimTimer.Stop();
            TryTrimMemoryWhenIdle();
        };

        _flyoutForm.VisibleChanged += (_, _) =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (_flyoutForm.Visible) TriggerTokenUsageRefreshInBackground(force: false);
            else ScheduleIdleMemoryTrim(4000);
        };

        _statusPollTimer = new System.Windows.Forms.Timer { Interval = 20000 };
        _statusPollTimer.Tick += async (_, _) =>
        {
            var cxKey = _codexStatus?.Account.SelectedAccountKey ?? _settings.SelectedChatGptAccountKey ?? "active";
            var cxDec = _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount
                ? QuotaRequestGuard.EvaluateAutoPoll(
                    "codex", cxKey, _settings,
                    isClientRunning: _codexStatus.IsDesktopRunning,
                    lastSampledUtc: _codexStatus.ActiveQuota?.SampledAtUtc,
                    isExhausted: _codexStatus.ActiveQuota?.IsQuotaExhausted == true,
                    nextResetUnix: _codexStatus.ActiveQuota?.FiveHourResetsAtUnix ?? _codexStatus.ActiveQuota?.WeeklyResetsAtUnix,
                    isAccountLocked: _codexStatus.Account.IsExpired,
                    lockReason: _codexStatus.Account.IsExpired ? "令牌已过期" : null)
                : new QuotaGuardDecision(false, QuotaGuardBlockReason.PassiveOnlyMode);

            var agAcc = _agStatus?.ActiveAccount;
            var agDec = agAcc is not null
                ? QuotaRequestGuard.EvaluateAutoPoll(
                    "antigravity", agAcc.AccountKey, _settings,
                    isClientRunning: _agStatus!.IsDesktopRunning,
                    lastSampledUtc: _agStatus.ActiveQuota?.SampledAtUtc ?? agAcc.PersistedQuota?.SampledAtUtc,
                    isExhausted: _agStatus.ActiveQuota?.IsQuotaExhausted == true,
                    nextResetUnix: _agStatus.ActiveQuota?.FiveHourResetsAtUnix ?? _agStatus.ActiveQuota?.WeeklyResetsAtUnix,
                    isAccountLocked: agAcc.IsCircuitLocked,
                    lockReason: agAcc.EffectiveLockReason)
                : new QuotaGuardDecision(false, QuotaGuardBlockReason.PassiveOnlyMode);

            await RefreshAllStatusesAsync(
                probeNetwork: true,
                probeCodexQuotaLive: cxDec.Allowed,
                probeAgQuotaLive: agDec.Allowed,
                isManualProbe: false);

            // Background full-vault token keep-alive is disabled by default (Stage 2: lazy on-demand only).
            if (_settings.AntigravityBackgroundTokenKeepAlive && DateTime.UtcNow - _lastAgKeepAliveUtc >= TimeSpan.FromMinutes(30))
            {
                _lastAgKeepAliveUtc = DateTime.UtcNow;
                _ = KeepAntigravityVaultTokensFreshInBackgroundAsync();
            }

            // Guard idle working set strictly below 50 MB without interrupting active dragging/dialogs
            if (!_badgeForm.IsDragging && !HasOpenSecondaryDialog() && !UiMotionClock.IsActive
                && (ProcessMemoryTrimmer.GetCurrentWorkingSetBytes() > 40L * 1024 * 1024
                    || ProcessMemoryTrimmer.GetCurrentPrivateWorkingSetBytes() > 30L * 1024 * 1024))
            {
                _badgeForm.LiveViewport?.RequestGpuMemoryTrim();
                ProcessMemoryTrimmer.TrimIdleMemory(force: false, minCooldownMs: 15_000);
            }
        };
        _statusPollTimer.Start();

        TrackHostWindow();
        SyncFlyout("正在读取本地账号与缓存额度…");
        if (openAccountManagerOnStartup)
            _uiContext.Post(_ => { if (Volatile.Read(ref _disposed) == 0) OpenAccountManagerDialog(_settings.LastActiveAppTab == SwitcherAppTarget.Codex ? AccountManagerPlatform.Codex : AccountManagerPlatform.Antigravity); }, null);
        else if (showPanelOnStartup)
            _uiContext.Post(_ => { if (Volatile.Read(ref _disposed) == 0) ShowFlyoutAtBestAnchor(); }, null);

        // Stage 1: Startup reads local PersistedQuota & Codex rollout logs only (zero automatic network quota probe on boot).
        _ = RefreshAllStatusesAsync(probeNetwork: false, probeCodexQuotaLive: false, probeAgQuotaLive: false);
        if (showPanelOnStartup) TriggerTokenUsageRefreshInBackground(force: false);
        _ = RunWakePipeServerAsync(_cts.Token);
        if (_settings.MobileRemoteAutoStart)
        {
            var srv = GetOrCreateMobileRemoteServer();
            var (mOk, _) = srv.Start();
            if (mOk && !string.IsNullOrWhiteSpace(_settings.MobileRemoteTunnelToken)
                && !string.IsNullOrWhiteSpace(_settings.MobileRemotePublicBaseUrl)
                && GeminiRelayService.ResolveCloudflaredExecutable() is not null)
                srv.StartCloudflareTunnel();
        }
        ScheduleIdleMemoryTrim(showPanelOnStartup ? 8000 : 3200, force: true);
        _screenshotPinManager = new ScreenshotPinManager(
            () => _palette,
            () => _settings.CornerStyle,
            () => ScheduleIdleMemoryTrim(2200, force: true),
            registerSystemHotkeys: true,
            appDataOverride: _appDataOverride,
            showClotheslineHandleOnStart: string.IsNullOrWhiteSpace(_appDataOverride));

        // Re-register tray icon automatically if Explorer starts after our zero-delay ONLOGON elevated launch
        _taskbarWatcher = new TaskbarCreatedWatcher(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _uiContext.Post(_ =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                try { _trayIcon.Visible = false; _trayIcon.Visible = true; } catch { }
                TrackHostWindow();
            }, null);
        });

        ScheduleStartupCloudSyncIfConfigured();
        ScreenshotAiDiagnoseService.ErrorDiagnosedForBugSlash += OnErrorDiagnosedForBugSlash;
        SyncV4CompanionSystems();
    }

    private GeminiWebMcpServer GetOrCreateGeminiMcpServer() => _geminiMcpServer ??= new GeminiWebMcpServer();

    private MobileRemoteServer GetOrCreateMobileRemoteServer()
    {
        if (_mobileRemoteServer is not null) return _mobileRemoteServer;
        _mobileAgents = new MobileAgentSessionManager(_appDataOverride, _codexHomeOverride);
        _mobileRemoteServer = new MobileRemoteServer(_settings, _mobileAgents, _codexHomeOverride, _antigravityHomeOverride, _appDataOverride,
            onDesktopStateMutated: () => { _uiContext.Post(_ => _ = RefreshAllStatusesAsync(probeNetwork: false), null); return Task.CompletedTask; });
        _mobileRemoteServer.StatusChanged += (_, _) => _uiContext.Post(_ => SyncUiFromStatus(), null);
        return _mobileRemoteServer;
    }

    private bool HasOpenSecondaryDialog() =>
        _geminiRelayForm is { IsDisposed: false } || _mobileRemoteForm is { IsDisposed: false }
        || _styleStudioForm is { IsDisposed: false } || _tokenUsageForm is { IsDisposed: false }
        || _accountManagerForm is { IsDisposed: false } || _cloudSyncForm is { IsDisposed: false }
        || _forgeWorkshopForm is { IsDisposed: false } || _aetherControlCenterForm is { IsDisposed: false }
        || _activeRadialWheel is { IsDisposed: false }
        || _screenshotPinManager?.IsSnipOverlayActive == true;

    private void ScheduleIdleMemoryTrim(int delayMs, bool force = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (force) _trimForceNext = true;
        _idleMemoryTrimTimer.Stop();
        _idleMemoryTrimTimer.Interval = Math.Max(800, delayMs);
        _idleMemoryTrimTimer.Start();
    }

    private void TryTrimMemoryWhenIdle()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_badgeForm.IsDragging || HasOpenSecondaryDialog()) return;
        if (_flyoutForm.Visible && !_trimForceNext) return;
        if (UiMotionClock.IsActive)
        {
            // Never interrupt an active animation — retry gently right after it settles
            ScheduleIdleMemoryTrim(1500, force: _trimForceNext);
            return;
        }
        var force = _trimForceNext;
        _trimForceNext = false;
        _badgeForm.LiveViewport?.RequestGpuMemoryTrim();
        ProcessMemoryTrimmer.TrimIdleMemory(force: force, minCooldownMs: 12_000);
    }

    private void WireBadgeAndFlyoutEvents()
    {
        _badgeForm.BadgeClicked += (_, _) =>
        {
            if (_flyoutForm.Visible) { _flyoutForm.Hide(); return; }
            _flyoutForm.SelectTab(_attachedBadgeApp == SwitcherAppTarget.Antigravity ? FlyoutSectionTab.Antigravity : FlyoutSectionTab.Codex);
            _flyoutForm.ShowAnchored(_badgeForm.Bounds);
        };
        _badgeForm.BadgeRightClicked += (_, pt) => ShowCompactBadgeMenu(pt);
        _badgeForm.RadialWheelRequested += (_, center) => OpenOrbRadialWheel(center);
        _badgeForm.ToggleStyleRequested += (_, _) => ToggleBadgeStyle();
        _badgeForm.TriplePokeTriggered += (_, pt) => TriggerAnimeSkill(isUltimate: false, customOrigin: pt);
        _badgeForm.BadgeDragCompleted += (_, topLeft) =>
        {
            if (_badgeForm.DockMode != True3D.OrbDockMode.FreeFloat)
            {
                _settings.True3DDockMode = 0;
                _badgeForm.SetDockMode(True3D.OrbDockMode.FreeFloat);
            }
            if (_settings.BadgeStyle == BadgeVisualMode.CuteOrb && _settings.OrbAlwaysVisible)
            {
                _settings.OrbScreenX = topLeft.X;
                _settings.OrbScreenY = topLeft.Y;
                _settings.TrySave(_appDataOverride);
                TrackHostWindow();
                ScheduleIdleMemoryTrim(2500);
                return;
            }
            if (_currentHostWindow is null) return;
            if (_attachedBadgeApp == SwitcherAppTarget.Antigravity)
                AntigravityDesktopController.CaptureDraggedPlacement(_currentHostWindow, topLeft, _badgeForm.Size, _settings);
            else
                CodexDesktopController.CaptureDraggedPlacement(_currentHostWindow, topLeft, _badgeForm.Size, _settings);
            _settings.TrySave(_appDataOverride);
            TrackHostWindow();
            ScheduleIdleMemoryTrim(2500);
        };

        // Shared flyout events
        _flyoutForm.ActiveTabChanged += (_, tab) =>
        {
            if (tab is FlyoutSectionTab.Codex or FlyoutSectionTab.Antigravity)
            {
                _settings.LastActiveAppTab = tab == FlyoutSectionTab.Antigravity ? SwitcherAppTarget.Antigravity : SwitcherAppTarget.Codex;
                _settings.TrySave(_appDataOverride);
            }
            if (tab == FlyoutSectionTab.MultiInstance) _ = RefreshInstancesAsync();
            SyncUiFromStatus();
        };
        _flyoutForm.StyleStudioRequested += (_, _) => OpenStyleStudioDialog();
        _flyoutForm.MobileRemoteRequested += (_, _) => OpenMobileRemoteDialog();
        _flyoutForm.CloudSyncRequested += (_, _) => OpenCloudSyncDialog();
        _flyoutForm.AccountManagerRequested += (_, plat) => OpenAccountManagerDialog(plat);
        _flyoutForm.RefreshRequested += async (_, _) =>
        {
            TriggerTokenUsageRefreshInBackground(force: true);
            await RefreshAllStatusesAsync(probeNetwork: true, probeCodexQuotaLive: true, probeAgQuotaLive: true, isManualProbe: true);
        };
        _flyoutForm.TokenUsageRequested += (_, req) => OpenTokenUsageDialog(req.Source, req.Range);
        _flyoutForm.TokenUsageRangeChanged += (_, range) => OnFlyoutTokenUsageRangeChanged(range);

        // Codex flyout events
        _flyoutForm.SwitchRequested += async (_, req) => await ExecuteCodexSwitchAsync(req.TargetMode, req.ProviderId);
        _flyoutForm.AccountSwitchMenuRequested += (_, rect) => ShowPopup(rect, PopulateCodexAccountMenuItems);
        _flyoutForm.BrowserLoginRequested += async (_, _) => await HandleCodexBrowserLoginAsync();
        _flyoutForm.RestartDesktopRequested += async (_, _) => await HandleManualRestartCodexAsync();
        _flyoutForm.AutoRestartChanged += (_, v) => { _settings.AutoRestartDesktop = v; _settings.TrySave(_appDataOverride); };
        _flyoutForm.AutoFailoverChanged += (_, v) =>
        {
            _settings.AutoFailoverOnQuotaZero = v;
            _settings.TrySave(_appDataOverride);
            if (v && _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount && _codexStatus.ActiveQuota?.IsQuotaExhausted == true)
                _ = TriggerCodexAutoQuotaFailoverAsync(_codexStatus.ActiveQuota);
        };

        // Antigravity flyout events
        _flyoutForm.AntigravityAccountMenuRequested += (_, rect) => ShowPopup(rect, PopulateAntigravityAccountMenuItems);
        _flyoutForm.AntigravityAddAccountRequested += async (_, _) => await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth);
        _flyoutForm.AntigravityAuthorizeRequested += async (_, _) =>
            await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth, _agStatus?.ActiveAccount?.IsGcpTos == true ? AntigravityOAuthService.GcpEnterpriseClientKey : AntigravityOAuthService.StandardClientKey);
        _flyoutForm.SavedAntigravitySwitchRequested += async (_, key) => await ExecuteAntigravitySwitchAsync(key);
        _flyoutForm.AntigravityRestartRequested += async (_, _) => await HandleManualRestartAntigravityAsync();
        _flyoutForm.AntigravityAutoRestartChanged += (_, v) => { _settings.AutoRestartAntigravity = v; _settings.TrySave(_appDataOverride); };
        _flyoutForm.AntigravityAutoFailoverChanged += (_, v) =>
        {
            _settings.AutoFailoverAntigravityOnQuotaZero = v;
            _settings.TrySave(_appDataOverride);
            if (v && _agStatus?.ActiveQuota?.IsQuotaExhausted == true) _ = TriggerAntigravityAutoQuotaFailoverAsync(_agStatus.ActiveQuota);
        };
        _flyoutForm.GeminiRelayRequested += (_, _) => OpenGeminiRelayDialog(false);

        // Multi-instance flyout events
        _flyoutForm.QuickMultiOpenAntigravityRequested += async (_, _) => await HandleQuickMultiOpenAntigravityAsync(null);
        _flyoutForm.MultiOpenAntigravityMenuRequested += (_, rect) => ShowPopup(rect, PopulateMultiOpenAntigravityMenu);
        _flyoutForm.QuickMultiOpenCodexRequested += async (_, _) => await HandleQuickMultiOpenCodexAsync(null, null);
        _flyoutForm.MultiOpenCodexMenuRequested += (_, rect) => ShowPopup(rect, PopulateMultiOpenCodexMenu);
        _flyoutForm.OpenMultiInstanceManagerRequested += (_, _) => OpenMultiInstanceManager();
        _flyoutForm.AddCustomMultiInstanceRequested += (_, _) => HandleQuickAddCustomAppMultiOpen();
    }

    // ==================== Helpers ====================

    private static ToolStripMenuItem MenuItem(string text, Action onClick, bool check = false)
    {
        var item = new ToolStripMenuItem(text) { Checked = check };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static ToolStripMenuItem MenuItemAsync(string text, Func<Task> onClick, bool check = false)
    {
        var item = new ToolStripMenuItem(text) { Checked = check };
        item.Click += async (_, _) => await onClick();
        return item;
    }

    private static ToolStripMenuItem CheckItem(string text, bool isChecked, Action<bool> onChanged)
    {
        var item = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = isChecked };
        item.CheckedChanged += (_, _) => onChanged(item.Checked);
        return item;
    }

    private static ToolStripMenuItem LazySubMenu(string text, Action<ToolStripItemCollection> populate)
    {
        var item = new ToolStripMenuItem(text);
        item.DropDownItems.Add(new ToolStripMenuItem("加载中…") { Enabled = false });
        item.DropDownOpening += (_, _) =>
        {
            populate(item.DropDownItems);
            if (item.DropDown is { } dd)
                ModernMenuStyling.RefreshDropDown(dd);
        };
        return item;
    }

    private void SyncStartupCheckFromRegistry()
    {
        var enabled = SwitcherSettings.IsRunAtStartupEnabled();
        _syncingStartupCheck = true;
        try { _startupMenuItem.Checked = enabled; }
        finally { _syncingStartupCheck = false; }
    }

    private void HandleToggleRunAtStartup(bool enabled)
    {
        if (_syncingStartupCheck) return;
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) exePath = Application.ExecutablePath;
        var ok = SwitcherSettings.SetRunAtStartup(enabled, exePath, out var msg, preferElevatedTask: _settings.AlwaysRunAsAdministrator);
        SyncStartupCheckFromRegistry();
        NotifyBalloon("开机极速自启", msg, ok ? ToolTipIcon.Info : ToolTipIcon.Warning, 3000);
    }

    private void HandleRelaunchAsAdministrator()
    {
        if (StartupElevationService.TryRelaunchElevated("--startup-boost", out var err))
        {
            ExitCleanly();
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            NotifyBalloon("管理员权限重启", err, ToolTipIcon.Warning, 2800);
        }
    }

    private void ScheduleStartupCloudSyncIfConfigured()
    {
        try
        {
            var cfg = CloudSyncConfig.Load(_appDataOverride);
            if (!cfg.AutoSyncOnStartup) return;
            var hasGoogle = GoogleCloudAuthService.LoadAccount(_appDataOverride) is not null;
            var hasNotion = cfg.Notion.Enabled && cfg.Notion.IsConfigured;
            if (!hasGoogle && !hasNotion) return;

            var delayMs = Math.Clamp(cfg.StartupDelaySeconds, 2, 60) * 1000;
            _startupCloudSyncTimer = new System.Windows.Forms.Timer { Interval = delayMs };
            _startupCloudSyncTimer.Tick += async (_, _) =>
            {
                _startupCloudSyncTimer?.Stop();
                _startupCloudSyncTimer?.Dispose();
                _startupCloudSyncTimer = null;
                await RunBackgroundStartupCloudSyncWithRetryAsync();
            };
            _startupCloudSyncTimer.Start();
        }
        catch { }
    }

    private async Task RunBackgroundStartupCloudSyncWithRetryAsync()
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            if (Volatile.Read(ref _disposed) != 0 || _cts.IsCancellationRequested) return;
            var res = await CloudSyncEngine.SyncAsync(
                CloudSyncDirection.Auto,
                trigger: "startup",
                onProgress: null,
                ct: _cts.Token,
                appDataOverride: _appDataOverride);

            if (res.Success)
            {
                _uiContext.Post(_ =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    if (res.DownloadedCount > 0)
                        _ = RefreshAllStatusesAsync(probeNetwork: false);
                    else
                        SyncFlyout();
                    if (res.UploadedCount + res.DownloadedCount + res.MergedCount + res.NotionPulledCount > 0)
                        NotifyBalloon("云端同步已完成", res.Message, ToolTipIcon.Info, 2600);
                    ScheduleIdleMemoryTrim(2500, force: true);
                }, null);
                return;
            }

            if (res.NeedsPassphraseUnlock)
            {
                _uiContext.Post(_ =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    NotifyBalloon("云同步需要主密码解锁", res.Message, ToolTipIcon.Warning, 4200);
                }, null);
                return;
            }

            // Stop immediately on permanent config/auth errors or if a manual sync is already running
            if (res.Message.Contains("403", StringComparison.OrdinalIgnoreCase)
                || res.Message.Contains("401", StringComparison.OrdinalIgnoreCase)
                || res.Message.Contains("尚未登录", StringComparison.Ordinal)
                || res.Message.Contains("正在运行中", StringComparison.Ordinal))
            {
                return;
            }

            if (attempt < 3)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(5 * attempt), _cts.Token); }
                catch { return; }
            }
        }
    }

    private void ShowCompactBadgeMenu(Point screenPt)
    {
        _badgeContextMenu.Items.Clear();
        _badgeContextMenu.Items.Add(MenuItem("打开主面板", () =>
        {
            _flyoutForm.SelectTab(_attachedBadgeApp == SwitcherAppTarget.Antigravity ? FlyoutSectionTab.Antigravity : FlyoutSectionTab.Codex);
            _flyoutForm.ShowAnchored(_badgeForm.Bounds);
        }));

        var quickSwitch = LazySubMenu(
            _attachedBadgeApp == SwitcherAppTarget.Antigravity ? "快速切换反重力账号" : "快速切换 Codex 账号",
            _attachedBadgeApp == SwitcherAppTarget.Antigravity ? PopulateAntigravityAccountMenuItems : PopulateCodexAccountMenuItems);
        _badgeContextMenu.Items.Add(quickSwitch);
        _badgeContextMenu.Items.Add(MenuItemAsync("🔄 刷新额度", () => RefreshAllStatusesAsync(probeNetwork: true, probeCodexQuotaLive: true, probeAgQuotaLive: true, isManualProbe: true)));
        _badgeContextMenu.Items.Add(LazySubMenu("🛡 刷新与防封策略", PopulateQuotaPolicyMenuItems));
        _badgeContextMenu.Items.Add(new ToolStripSeparator());
        _badgeContextMenu.Items.Add(MenuItem("☁️ 云同步与我的记忆…", OpenCloudSyncDialog));
        _badgeContextMenu.Items.Add(MenuItem("🧺 桌面晾衣架", () => _screenshotPinManager?.ToggleClothesline()));
        _badgeContextMenu.Items.Add(MenuItem("🎨 外观与样式工坊…", OpenStyleStudioDialog));
        _badgeContextMenu.Items.Add(LazySubMenu("⚡ 动作与技能演武", PopulateSkillArenaMenuItems));
        _badgeContextMenu.Items.Add(MenuItem(_settings.BadgeStyle == BadgeVisualMode.CuteOrb ? "💊 切回胶囊横条" : "🔮 切为可爱悬浮球", ToggleBadgeStyle));
        _badgeContextMenu.Items.Add(CheckItem("悬浮球桌面全局常驻", _settings.OrbAlwaysVisible, v =>
        {
            _settings.OrbAlwaysVisible = v;
            _settings.TrySave(_appDataOverride);
            _orbAlwaysVisibleMenuItem.Checked = v;
            TrackHostWindow();
        }));
        _badgeContextMenu.Items.Add(CheckItem("伴侣状态气泡提醒（任务完成 / 切号）", _settings.CompanionStatusBubblesEnabled, v =>
        {
            _settings.CompanionStatusBubblesEnabled = v;
            _settings.TrySave(_appDataOverride);
        }));
        _badgeContextMenu.Items.Add(CheckItem("角色性格关怀台词（久坐 / 深夜提醒）", _settings.CompanionCareLinesEnabled, v =>
        {
            _settings.CompanionCareLinesEnabled = v;
            _settings.TrySave(_appDataOverride);
        }));
        if (_settings.OrbMascot == OrbMascotKind.CustomAvatar && _settings.CustomAvatar?.IsTrue3D == true)
        {
            _badgeContextMenu.Items.Add(CheckItem("左键拖动改为移动悬浮球（关闭则左键360°旋转）", _settings.OrbLeftDragMovesWindow, v =>
            {
                _settings.OrbLeftDragMovesWindow = v;
                _settings.TrySave(_appDataOverride);
                _badgeForm.ConfigureTrue3DPreferences(_settings.OrbLeftDragMovesWindow, !_settings.True3DLowRamStaticMode, _appDataOverride);
            }));
            _badgeContextMenu.Items.Add(CheckItem("极速硬件 GPU 常驻渲染（0ms 丝滑旋转，推荐开启）", !_settings.True3DLowRamStaticMode, v =>
            {
                _settings.True3DLowRamStaticMode = !v;
                _settings.True3DPersistentGpuOrb = v;
                _settings.TrySave(_appDataOverride);
                _badgeForm.ConfigureTrue3DPreferences(_settings.OrbLeftDragMovesWindow, !_settings.True3DLowRamStaticMode, _appDataOverride);
            }));
        }
        _badgeContextMenu.Items.Add(CheckItem("开机极速自启（管理员最高优先级）", SwitcherSettings.IsRunAtStartupEnabled(), HandleToggleRunAtStartup));
        _badgeContextMenu.Items.Add(new ToolStripSeparator());
        _badgeContextMenu.Items.Add(MenuItem("退出 FTC Switcher", ExitCleanly));

        ModernMenuStyling.Apply(_badgeContextMenu, _palette, _settings.CornerStyle);
        _badgeContextMenu.Show(screenPt);
    }

    private void OpenOrbRadialWheel(Point centerScreen)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_activeRadialWheel is { IsDisposed: false })
        {
            try { _activeRadialWheel.Close(); _activeRadialWheel.Dispose(); } catch { }
            _activeRadialWheel = null;
        }
        _flyoutForm.Hide();
        var wheel = new OrbRadialWheelForm(_palette, centerScreen, ExecuteRadialWheelAction, holdToReleaseMode: true);
        wheel.Disposed += (_, _) => { if (ReferenceEquals(_activeRadialWheel, wheel)) _activeRadialWheel = null; };
        _activeRadialWheel = wheel;
        wheel.BeginSession();
    }

    private void ExecuteRadialWheelAction(RadialWheelAction action)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        switch (action)
        {
            case RadialWheelAction.SwitchBestAccount:
                _ = ExecuteQuickSwitchBestAccountAsync();
                break;
            case RadialWheelAction.OcrScreenshot:
                _screenshotPinManager?.StartSnip();
                break;
            case RadialWheelAction.ToggleClothesline:
                _screenshotPinManager?.ToggleClothesline();
                break;
            case RadialWheelAction.ContextBeamRelay:
                OpenGeminiRelayDialog(false);
                break;
            case RadialWheelAction.TokenBattleReport:
                OpenTokenUsageDialog(_attachedBadgeApp == SwitcherAppTarget.Codex ? TokenUsageSourceFilter.Codex : TokenUsageSourceFilter.Antigravity);
                break;
            case RadialWheelAction.MobileRemoteControl:
                OpenMobileRemoteDialog();
                break;
        }
    }

    private async Task ExecuteQuickSwitchBestAccountAsync()
    {
        if (_isSwitching) return;
        if (_attachedBadgeApp == SwitcherAppTarget.Antigravity)
        {
            var best = _agStatus?.GetBestStandbyAccount();
            if (best is not null)
            {
                await ExecuteAntigravitySwitchAsync(best.AccountKey, "⚡ 轮盘一键切最优号");
                ShowCompanionNotification(CompanionStateEngine.CreateFailoverNotification(best.DisplayLabel, switched: true));
            }
            else
            {
                ShowCompanionNotification(new CompanionNotification(CompanionLiveState.Idle, "当前已是最佳反重力号", _palette.AccentAntigravity, 3000));
            }
        }
        else
        {
            var saved = _codexStatus?.Account.SavedAccounts ?? CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
            var curKey = _codexStatus?.Account.SelectedAccountKey ?? _settings.SelectedChatGptAccountKey;
            var best = saved
                .Where(a => !a.IsExpired && !string.Equals(a.AccountKey, curKey, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => CodexQuotaService.GetCachedQuota(a.AccountKey)?.EffectiveFiveHourRemainingPercent ?? 50.0)
                .FirstOrDefault();
            if (best is not null)
            {
                await ExecuteCodexSwitchAsync(CodexModeKind.ChatGptAccount, null, best.AccountKey);
                ShowCompanionNotification(CompanionStateEngine.CreateFailoverNotification(best.DisplayLabel, switched: true));
            }
            else
            {
                ShowCompanionNotification(new CompanionNotification(CompanionLiveState.Idle, "当前已是最佳 Codex 号", _palette.AccentAccount, 3000));
            }
        }
    }

    private void PollCompanionLiveStateAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || (!_badgeForm.Visible && !_antiCheatSuppressed) || _settings.BadgeStyle != BadgeVisualMode.CuteOrb) return;
        if (Interlocked.CompareExchange(ref _companionProbeInFlight, 1, 0) != 0) return;

        var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
        var mobileRunning = _mobileAgents?.HasAnyRunningSession() == true;
        var externalApprovals = _mobileRemoteServer?.GetPendingExternalApprovals() ?? [];
        _ = Task.Run(() =>
        {
            try
            {
                var cxAct = CodexDesktopController.CheckRecentSessionActivity(codexHome, TimeSpan.FromSeconds(8));
                var agBusy = CompanionStateEngine.ProbeAntigravityRecentActivity(TimeSpan.FromSeconds(8));
                var antiCheat = True3D.AntiCheatVisibilityGuard.EvaluateRunningProcesses();
                _uiContext.Post(_ =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    var nowUtc = DateTime.UtcNow;
                    var runStateDecision = _stageQualityGovernor.EvaluateRunState(new True3D.StageRunStateInput(
                        HasRecentInteractionOrSkill: cxAct.IsLikelyBusy || agBusy || mobileRunning,
                        IsMeetingMode: _meetingMode.IsActive,
                        IsAntiCheatActive: antiCheat.IsDetected));
                    if (antiCheat.ShouldHideAllTopMostWindows || _meetingMode.IsActive)
                    {
                        if (!_antiCheatSuppressed)
                        {
                            _antiCheatSuppressed = true;
                            True3D.PerformanceStage.Stop();
                            True3D.DesktopVfxStage.AbortActiveStage();
                            _companionBubble?.Hide();
                            _badgeForm.Hide();
                        }
                        return;
                    }
                    if (_antiCheatSuppressed)
                    {
                        _antiCheatSuppressed = false;
                        TrackHostWindow();
                    }
                    _ = runStateDecision;
                    long seq = Interlocked.Increment(ref _companionPollSeq);

                    // 1. Ingest trusted external approvals (strictly excluding companion self-broadcasts)
                    var currentApprovals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var apr in externalApprovals)
                    {
                        var tool = string.IsNullOrWhiteSpace(apr.Source) ? "mobile" : apr.Source;
                        currentApprovals[apr.ApprovalId] = tool;
                        _companionEvents.Ingest(new CompanionTaskEvent(
                            Tool: tool,
                            WorkspaceAlias: apr.PtyId ?? apr.SessionId ?? "remote",
                            SessionId: apr.ApprovalId,
                            TurnId: apr.ApprovalId,
                            Seq: seq,
                            Status: CompanionTaskStatus.AwaitingApproval,
                            Confidence: CompanionEventConfidence.Explicit,
                            ObservedUtc: nowUtc,
                            ExpiresAtUtc: nowUtc.AddSeconds(15),
                            Summary: apr.Summary,
                            SourceProtocol: "mobile-approval"));
                    }
                    foreach (var prev in _lastExternalApprovalTools)
                    {
                        if (!currentApprovals.ContainsKey(prev.Key))
                            _companionEvents.ExpireSession(prev.Value, prev.Key);
                    }
                    _lastExternalApprovalTools.Clear();
                    foreach (var cur in currentApprovals)
                        _lastExternalApprovalTools[cur.Key] = cur.Value;

                    // 2. Ingest heuristic live activity signals (never emit synthetic completion on expiry)
                    if (cxAct.IsLikelyBusy)
                    {
                        _companionEvents.Ingest(new CompanionTaskEvent(
                            Tool: "codex",
                            WorkspaceAlias: "codex-local",
                            SessionId: "codex-probe",
                            TurnId: "live",
                            Seq: seq,
                            Status: CompanionTaskStatus.Running,
                            Confidence: CompanionEventConfidence.Heuristic,
                            ObservedUtc: nowUtc,
                            ExpiresAtUtc: nowUtc.AddSeconds(12),
                            SourceProtocol: "heuristic-rollout"));
                    }
                    if (agBusy)
                    {
                        _companionEvents.Ingest(new CompanionTaskEvent(
                            Tool: "antigravity",
                            WorkspaceAlias: "antigravity-local",
                            SessionId: "ag-probe",
                            TurnId: "live",
                            Seq: seq,
                            Status: CompanionTaskStatus.Running,
                            Confidence: CompanionEventConfidence.Heuristic,
                            ObservedUtc: nowUtc,
                            ExpiresAtUtc: nowUtc.AddSeconds(12),
                            SourceProtocol: "heuristic-brain"));
                    }
                    if (mobileRunning)
                    {
                        _companionEvents.Ingest(new CompanionTaskEvent(
                            Tool: "mobile-agent",
                            WorkspaceAlias: "mobile-session",
                            SessionId: "mobile-agent-probe",
                            TurnId: "live",
                            Seq: seq,
                            Status: CompanionTaskStatus.Running,
                            Confidence: CompanionEventConfidence.Heuristic,
                            ObservedUtc: nowUtc,
                            ExpiresAtUtc: nowUtc.AddSeconds(12),
                            SourceProtocol: "mobile-agent"));
                    }

                    var activeQuota = _attachedBadgeApp == SwitcherAppTarget.Antigravity
                        ? (_agStatus?.ActiveQuota?.EffectiveFiveHourRemainingPercent ?? _agStatus?.ActiveQuota?.EffectivePrimaryRemainingPercent)
                        : _codexStatus?.ActiveQuota?.EffectiveFiveHourRemainingPercent;
                    var snapshot = _companionEvents.Snapshot(nowUtc);
                    var note = _companionEngine.EvaluateSnapshot(
                        in snapshot,
                        activeQuotaPct: activeQuota,
                        statusBubblesEnabled: _settings.CompanionStatusBubblesEnabled,
                        careLinesEnabled: _settings.CompanionCareLinesEnabled,
                        portraitId: _settings.CustomAvatar?.PortraitId,
                        characterName: _settings.CustomAvatar?.Name,
                        accent: _palette.AccentAntigravity);
                    _badgeForm.SetCompanionLiveState(_companionEngine.CurrentState);
                    SyncCompanionSkeletonReaction(_companionEngine.CurrentState);
                    if (note.HasValue)
                    {
                        ShowCompanionNotification(note.Value);
                        _mobileRemoteServer?.PublishCompanionAlert(note.Value.State, note.Value.Text);
                    }
                }, null);
            }
            catch { }
            finally { Interlocked.Exchange(ref _companionProbeInFlight, 0); }
        });
    }

    private void ShowCompanionNotification(CompanionNotification note)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_badgeForm.Visible || _meetingMode.IsActive) return;
        if (note.BounceOrb)
            _badgeForm.TriggerCompanionBounce(note.FlashHalo ? note.AccentColor : null);
        if (note.State == CompanionLiveState.TaskCompleted)
            _badgeForm.LiveViewport?.PlayOneShotActionById("happy_jump", allowUpperMask: false);
        else if (note.FlashHalo)
            _badgeForm.LiveViewport?.PlayOneShotActionById("spin_hero", allowUpperMask: false);
        if (_companionBubble is null || _companionBubble.IsDisposed)
        {
            _companionBubble = new CompanionBubbleForm();
            _companionBubble.BubbleClicked += (_, _) => ShowFlyoutAtBestAnchor();
        }
        _companionBubble.ShowBubble(_badgeForm.Bounds, note.Text, note.AccentColor, _palette.IsDark, note.DurationMs);
    }

    // ==================== V4 Action, 56-Character Skills, Window Docking & Rhythm Pulse ====================

    private void SyncV4CompanionSystems()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var targetDock = (True3D.OrbDockMode)Math.Clamp(_settings.True3DDockMode, 0, 3);
        if (_badgeForm.DockMode != targetDock)
            _badgeForm.SetDockMode(targetDock);

        _badgeForm.LiveViewport?.SetEnvironmentToggles(_settings.True3DDesktopGiEnabled, _settings.True3DFullscreenYieldEnabled);

        // Global skill hotkeys (Ctrl+Shift+Q / R / G) — skip during isolated test overrides
        bool wantHotkeys = _settings.SkillGlobalHotkeysEnabled && string.IsNullOrWhiteSpace(_appDataOverride);
        if (wantHotkeys && _skillHotkeyWindow is null)
        {
            _skillHotkeyWindow = new SkillHotkeyWindow(OnGlobalSkillHotkeyPressed);
        }
        else if (!wantHotkeys && _skillHotkeyWindow is not null)
        {
            _skillHotkeyWindow.Dispose();
            _skillHotkeyWindow = null;
        }

        // WASAPI music beat & zero-privacy typing cadence pulse timer (strictly on-demand!)
        bool wantPulse = _settings.True3DMusicPulseEnabled || _settings.True3DTypingAuraEnabled;
        if (wantPulse)
        {
            if (_pulseTimer is null)
            {
                _pulseTimer = new System.Windows.Forms.Timer { Interval = 55 };
                _pulseTimer.Tick += (_, _) => TickAudioAndTypingPulse();
            }
            if (!_pulseTimer.Enabled) _pulseTimer.Start();
            if (_audioPulseService is not null)
            {
                _audioPulseService.MusicPulseEnabled = _settings.True3DMusicPulseEnabled;
                _audioPulseService.TypingAuraEnabled = _settings.True3DTypingAuraEnabled;
            }
        }
        else
        {
            _pulseTimer?.Stop();
            if (_audioPulseService is not null)
            {
                _audioPulseService.Dispose();
                _audioPulseService = null;
            }
            if (_lastPulseNonZero)
            {
                _lastPulseNonZero = false;
                _badgeForm.LiveViewport?.SetMusicAndTypingPulse(0f, 0f);
            }
        }
    }

    private void TickAudioAndTypingPulse()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var vp = _badgeForm.LiveViewport;
        if (vp is null || !_badgeForm.Visible || _settings.BadgeStyle != BadgeVisualMode.CuteOrb)
            return;

        if (_audioPulseService is null)
        {
            _audioPulseService = new True3D.AudioSpectrumPulseService
            {
                MusicPulseEnabled = _settings.True3DMusicPulseEnabled,
                TypingAuraEnabled = _settings.True3DTypingAuraEnabled
            };
        }

        var (beat, typing) = _audioPulseService.Sample(0.055f);
        bool nonZero = beat > 0.01f || typing > 0.01f;
        if (nonZero || _lastPulseNonZero)
        {
            _lastPulseNonZero = nonZero;
            vp.SetMusicAndTypingPulse(beat, typing);
        }
    }

    private void SyncCompanionSkeletonReaction(CompanionLiveState nextState)
    {
        if (nextState == _lastCompanionAnimState) return;
        _lastCompanionAnimState = nextState;
        var vp = _badgeForm.LiveViewport;
        if (vp is null || !_badgeForm.Visible) return;

        if (nextState == CompanionLiveState.AiThinking)
            vp.PlayOneShotActionById("thinking_chin", allowUpperMask: true);
        else if (nextState == CompanionLiveState.TaskCompleted)
            vp.PlayOneShotActionById("happy_jump", allowUpperMask: false);
    }

    private void OnErrorDiagnosedForBugSlash(Point dialogCenter)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_settings.AiBugSlashEnabled) return;
        _uiContext.Post(_ =>
        {
            if (Volatile.Read(ref _disposed) == 0 && _settings.AiBugSlashEnabled)
                TriggerAnimeSkill(isUltimate: true, customSkill: True3D.AnimeSkillCatalog.BugSlashSkill, customOrigin: dialogCenter);
        }, null);
    }

    private void OnGlobalSkillHotkeyPressed(int hotkeyId)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_settings.SkillGlobalHotkeysEnabled) return;
        switch (hotkeyId)
        {
            case SkillHotkeyWindow.IdBasicCombo:
                TriggerAnimeSkill(isUltimate: false);
                break;
            case SkillHotkeyWindow.IdUltimate:
                TriggerAnimeSkill(isUltimate: true);
                break;
            case SkillHotkeyWindow.IdGravitySandbox:
                TriggerAnimeSkill(isUltimate: false, customSkill: True3D.AnimeSkillCatalog.GravityCollapseSandboxSkill);
                break;
        }
    }

    private void TriggerAnimeSkill(bool isUltimate, True3D.SkillVfxDescriptor? customSkill = null, Point? customOrigin = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var pack = True3D.AnimeSkillCatalog.ResolveForRecipe(_settings.CustomAvatar);
        var skill = customSkill ?? (isUltimate ? pack.UltimateSkill : pack.BasicSkill);
        var origin = customOrigin ?? (_badgeForm.Visible
            ? new Point(_badgeForm.Left + _badgeForm.Width / 2, _badgeForm.Top + _badgeForm.Height / 2)
            : Cursor.Position);

        var vp = _badgeForm.LiveViewport;
        True3D.PerformanceStage.Stop();
        if (skill.Archetype != True3D.VfxMacroArchetype.GravityCollapseSandbox)
        {
            if (vp is not null && _badgeForm.Visible && _settings.CustomAvatar is { } recipe)
            {
                True3D.DesktopVfxStage.AbortActiveStage();
                if (isUltimate && customSkill is null)
                    True3D.PerformanceStage.Play(recipe,skill,vp,origin,_settings.SkillSfxEnabled,
                        _settings.PerformanceReduceFlash,_settings.PerformanceQuality);
                else
                    vp.PlayPerformance(skill,false,_settings.SkillSfxEnabled,_settings.PerformanceReduceFlash,_settings.PerformanceQuality);
                return;
            }
            if (!isUltimate || customSkill!=null) return;
            if (_settings.CustomAvatar is { IsTrue3D:true } fallback)
            {
                True3D.PerformanceStage.Play(fallback,skill,null,origin,_settings.SkillSfxEnabled,
                    _settings.PerformanceReduceFlash,_settings.PerformanceQuality);
                return;
            }
        }
        vp?.StopPerformance();
        var opts = new True3D.SkillPlaybackOptions(
            _settings.SkillCutInBannerEnabled,
            _settings.SkillSfxEnabled,
            _settings.SkillScreenShatterEnabled,
            _settings.SkillFileIllusionEnabled);
        True3D.DesktopVfxStage.LaunchFullscreenSkill(skill, origin, opts, vp);
    }

    private void PopulateSkillArenaMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var pack = True3D.AnimeSkillCatalog.ResolveForRecipe(_settings.CustomAvatar);
        target.Add(new ToolStripMenuItem($"当前角色：{pack.CharacterName}（{pack.Series}）") { Enabled = false });
        target.Add(new ToolStripSeparator());
        target.Add(MenuItem($"⚔ 释放小技 / 连招：{pack.BasicSkill.SkillTitle} (Ctrl+Shift+Q)", () => TriggerAnimeSkill(isUltimate: false)));
        target.Add(MenuItem($"🔥 释放全屏奥义：{pack.UltimateSkill.SkillTitle} (Ctrl+Shift+R)", () => TriggerAnimeSkill(isUltimate: true)));
        target.Add(MenuItem("🌌 桌面重力坍缩沙盒（Ctrl+Shift+G · 鼠标抓扔图标）", () => TriggerAnimeSkill(isUltimate: false, customSkill: True3D.AnimeSkillCatalog.GravityCollapseSandboxSkill)));
        target.Add(MenuItem("⚡ 次元居合 · 一刀斩 BUG！", () => TriggerAnimeSkill(isUltimate: true, customSkill: True3D.AnimeSkillCatalog.BugSlashSkill)));
        target.Add(new ToolStripSeparator());

        var dockMenu = new ToolStripMenuItem("🪟 桌面窗口物理停靠");
        dockMenu.DropDownItems.Add(MenuItem("自由悬浮", () => SetDockModeAndPersist(0), _settings.True3DDockMode == 0));
        dockMenu.DropDownItems.Add(MenuItem("坐活动窗口顶边", () => SetDockModeAndPersist(1), _settings.True3DDockMode == 1));
        dockMenu.DropDownItems.Add(MenuItem("扒窗口侧边偷看", () => SetDockModeAndPersist(2), _settings.True3DDockMode == 2));
        dockMenu.DropDownItems.Add(MenuItem("贴靠任务栏坐姿", () => SetDockModeAndPersist(3), _settings.True3DDockMode == 3));
        target.Add(dockMenu);

        target.Add(CheckItem("🎵 WASAPI 桌面音乐频谱律动", _settings.True3DMusicPulseEnabled, v =>
        {
            _settings.True3DMusicPulseEnabled = v;
            _settings.TrySave(_appDataOverride);
            SyncV4CompanionSystems();
        }));
        target.Add(CheckItem("⌨ 零隐私打字节拍充能光晕", _settings.True3DTypingAuraEnabled, v =>
        {
            _settings.True3DTypingAuraEnabled = v;
            _settings.TrySave(_appDataOverride);
            SyncV4CompanionSystems();
        }));
        target.Add(new ToolStripSeparator());
        target.Add(MenuItem("⛔ 立即停止当前特效与动作 (Esc)", () =>
        {
            True3D.PerformanceStage.Stop();
            True3D.DesktopVfxStage.AbortActiveStage();
            _badgeForm.LiveViewport?.CancelActionsAndSkill();
        }));
    }

    private void SetDockModeAndPersist(int modeVal)
    {
        _settings.True3DDockMode = Math.Clamp(modeVal, 0, 3);
        _settings.TrySave(_appDataOverride);
        _badgeForm.SetDockMode((True3D.OrbDockMode)_settings.True3DDockMode);
        SyncV4CompanionSystems();
        if (_settings.True3DDockMode == 0) TrackHostWindow();
    }

    private sealed class SkillHotkeyWindow : NativeWindow, IDisposable
    {
        public const int IdBasicCombo = 0x4660;
        public const int IdUltimate = 0x4661;
        public const int IdGravitySandbox = 0x4662;

        private const int WmHotkey = 0x0312;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint ModNoRepeat = 0x4000;
        private const uint VkQ = 0x51;
        private const uint VkR = 0x52;
        private const uint VkG = 0x47;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly Action<int> _onHotkey;
        private readonly bool _regQ, _regR, _regG;
        private bool _disposed;

        public SkillHotkeyWindow(Action<int> onHotkey)
        {
            _onHotkey = onHotkey;
            CreateHandle(new CreateParams { Caption = "FtcSwitcherSkillHotkeys" });
            if (Handle != IntPtr.Zero)
            {
                const uint mods = ModControl | ModShift | ModNoRepeat;
                _regQ = RegisterHotKey(Handle, IdBasicCombo, mods, VkQ);
                _regR = RegisterHotKey(Handle, IdUltimate, mods, VkR);
                _regG = RegisterHotKey(Handle, IdGravitySandbox, mods, VkG);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey && !_disposed)
            {
                try { _onHotkey((int)m.WParam); } catch { }
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Handle != IntPtr.Zero)
            {
                if (_regQ) UnregisterHotKey(Handle, IdBasicCombo);
                if (_regR) UnregisterHotKey(Handle, IdUltimate);
                if (_regG) UnregisterHotKey(Handle, IdGravitySandbox);
                DestroyHandle();
            }
        }
    }

    private void ShowPopup(Rectangle anchor, Action<ToolStripItemCollection> populate)
    {
        populate(_popupMenu.Items);
        ModernMenuStyling.Apply(_popupMenu, _palette, _settings.CornerStyle);
        _flyoutForm.SuppressAutoClose = true;
        _popupMenu.Show(new Point(anchor.Left, anchor.Bottom + 4));
    }

    private T WithSuppressAutoClose<T>(Func<T> action)
    {
        _flyoutForm.SuppressAutoClose = true;
        try { return action(); }
        finally { _flyoutForm.SuppressAutoClose = false; }
    }

    private void NotifyBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info, int ms = 3200)
        => _trayIcon.ShowBalloonTip(ms, title, text, icon);

    private async Task RunBusyAsync(string busyText, Func<Task<string?>> work, bool syncFullUi = false)
    {
        if (_isSwitching) return;
        _isSwitching = true;
        if (syncFullUi) SyncUiFromStatus(busyText); else SyncFlyout(busyText);
        try
        {
            var feedback = await work();
            _isSwitching = false;
            if (feedback is not null) await RefreshAllStatusesAsync(probeNetwork: false, feedbackOverride: feedback);
        }
        finally { _isSwitching = false; }
    }

    private bool TryPickCockpitDirIfMissing(bool foundLocally, string appLabel, out string? customDir)
    {
        customDir = null;
        if (foundLocally) return true;
        var picked = WithSuppressAutoClose(() =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = $"未在默认路径 ~/.cockpit_tools 发现{appLabel}账号，请选择 Cockpit Tools 数据目录",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            return dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath) ? dlg.SelectedPath : null;
        });
        if (picked is null) return false;
        customDir = picked;
        return true;
    }

    // ==================== Window Tracking ====================

    private void ScheduleWindowTrack()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _trackQueued, 1, 0) != 0) return;
        _uiContext.Post(_ => { Interlocked.Exchange(ref _trackQueued, 0); TrackHostWindow(); }, null);
    }

    private void TrackHostWindow()
    {
        if (Volatile.Read(ref _disposed) != 0 || _badgeForm.IsDragging) return;
        var retainedCx = _attachedBadgeApp == SwitcherAppTarget.Codex ? (_currentHostWindow?.Handle ?? IntPtr.Zero) : IntPtr.Zero;
        var retainedAg = _attachedBadgeApp == SwitcherAppTarget.Antigravity ? (_currentHostWindow?.Handle ?? IntPtr.Zero) : IntPtr.Zero;

        var hasCxHost = CodexDesktopController.TryGetForegroundOrRetainedCodexWindow(retainedCx, out var cxHost);
        var hasAgHost = AntigravityDesktopController.TryGetForegroundOrRetainedAntigravityWindow(retainedAg, out var agHost);

        // Global desktop Cute Floating Orb mode: visible everywhere (desktop, browser, any app!),
        // automatically reflecting Codex or Antigravity quota when focused (or last active app otherwise).
        if (_settings.BadgeStyle == BadgeVisualMode.CuteOrb && _settings.OrbAlwaysVisible)
        {
            var app = hasCxHost && !hasAgHost
                ? SwitcherAppTarget.Codex
                : hasAgHost && !hasCxHost
                    ? SwitcherAppTarget.Antigravity
                    : _settings.LastActiveAppTab;
            _attachedBadgeApp = app;
            _currentHostWindow = app == SwitcherAppTarget.Codex ? (hasCxHost ? cxHost : null) : (hasAgHost ? agHost : null);

            var dpi = (uint)Math.Max(96, _badgeForm.DeviceDpi);
            _badgeForm.ConfigureTrue3DPreferences(_settings.OrbLeftDragMovesWindow, !_settings.True3DLowRamStaticMode, _appDataOverride);
            if (app == SwitcherAppTarget.Codex)
            {
                var cxPct = (_codexStatus?.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus?.Account.SelectedAccountKey))?.EffectiveFiveHourRemainingPercent;
                _badgeForm.UpdateState(_codexStatus?.Config.ActiveMode ?? CodexModeKind.ChatGptAccount,
                    _codexStatus?.BadgeShortText ?? "Codex",
                    _codexStatus?.IsCurrentModeHealthy ?? true,
                    _isSwitching, _palette, dpi, SwitcherAppTarget.Codex,
                    BadgeVisualMode.CuteOrb, _settings.OrbMascot, cxPct, _settings.UiWindowOpacityPercent, _settings.CustomAvatar);
            }
            else
            {
                var agQ = _agStatus?.ActiveQuota ?? (_agStatus?.ActiveAccount is { } act ? AntigravityQuotaService.GetCachedQuota(act.AccountKey) ?? act.PersistedQuota : null);
                var agPct = agQ?.EffectiveFiveHourRemainingPercent ?? agQ?.EffectivePrimaryRemainingPercent;
                _badgeForm.UpdateState(CodexModeKind.ChatGptAccount,
                    _agStatus?.BadgeShortText ?? "反重力",
                    _agStatus?.IsHealthy ?? true,
                    _isSwitching, _palette, dpi, SwitcherAppTarget.Antigravity,
                    BadgeVisualMode.CuteOrb, _settings.OrbMascot, agPct, _settings.UiWindowOpacityPercent, _settings.CustomAvatar);
            }

            if (_badgeForm.DockMode == True3D.OrbDockMode.FreeFloat)
            {
                var loc = ResolveGlobalOrbLocation(_badgeForm.Size);
                if (_badgeForm.Location != loc)
                    CodexDesktopController.MoveTopMostNoActivate(_badgeForm.Handle, loc.X, loc.Y);
            }
            if (!_badgeForm.Visible) _badgeForm.Show();
            _badgeForm.LiveViewport?.SetEnvironmentToggles(_settings.True3DDesktopGiEnabled, _settings.True3DFullscreenYieldEnabled);
            return;
        }

        if (_settings.ShowWindowBadge && hasCxHost)
        {
            var cxPct = (_codexStatus?.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus?.Account.SelectedAccountKey))?.EffectiveFiveHourRemainingPercent;
            AttachBadge(SwitcherAppTarget.Codex, cxHost,
                _codexStatus?.Config.ActiveMode ?? CodexModeKind.ChatGptAccount,
                _codexStatus?.BadgeShortText,
                _codexStatus?.IsCurrentModeHealthy ?? true,
                cxPct,
                updateBadge: _codexStatus is not null);
            return;
        }

        if (_settings.ShowAntigravityBadge && hasAgHost)
        {
            var agQ = _agStatus?.ActiveQuota ?? (_agStatus?.ActiveAccount is { } act ? AntigravityQuotaService.GetCachedQuota(act.AccountKey) ?? act.PersistedQuota : null);
            var agPct = agQ?.EffectiveFiveHourRemainingPercent ?? agQ?.EffectivePrimaryRemainingPercent;
            AttachBadge(SwitcherAppTarget.Antigravity, agHost,
                CodexModeKind.ChatGptAccount,
                _agStatus?.BadgeShortText ?? "反重力 · 检测中",
                _agStatus?.IsHealthy ?? false,
                agPct,
                updateBadge: true);
            return;
        }

        _currentHostWindow = null;
        if (_badgeForm.Visible) _badgeForm.Hide();
    }

    private Point ResolveGlobalOrbLocation(Size orbSize)
    {
        var primaryWa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int x, y;
        if (_settings.OrbScreenX.HasValue && _settings.OrbScreenY.HasValue)
        {
            x = _settings.OrbScreenX.Value;
            y = _settings.OrbScreenY.Value;
        }
        else
        {
            x = primaryWa.Right - orbSize.Width - 26;
            y = primaryWa.Top + Math.Max(48, Math.Min(168, primaryWa.Height / 5));
        }

        var scr = Screen.FromPoint(new Point(x + orbSize.Width / 2, y + orbSize.Height / 2)).WorkingArea;
        var minX = scr.Left + 4;
        var maxX = Math.Max(minX, scr.Right - orbSize.Width - 4);
        var minY = scr.Top + 4;
        var maxY = Math.Max(minY, scr.Bottom - orbSize.Height - 4);
        return new Point(Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }

    private void AttachBadge(SwitcherAppTarget app, CodexHostWindow host, CodexModeKind mode, string? text, bool healthy, double? quotaPercent, bool updateBadge)
    {
        _attachedBadgeApp = app;
        _currentHostWindow = host;
        if (updateBadge && text is not null)
            _badgeForm.UpdateState(mode, text, healthy, _isSwitching, _palette, host.Dpi, app,
                _settings.BadgeStyle, _settings.OrbMascot, quotaPercent, _settings.UiWindowOpacityPercent, _settings.CustomAvatar);
        var nextLoc = app == SwitcherAppTarget.Antigravity
            ? AntigravityDesktopController.CalculateBadgeLocation(host, _badgeForm.Size, _settings)
            : CodexDesktopController.CalculateBadgeLocation(host, _badgeForm.Size, _settings);
        if (_badgeForm.Location != nextLoc)
            CodexDesktopController.MoveTopMostNoActivate(_badgeForm.Handle, nextLoc.X, nextLoc.Y);
        if (!_badgeForm.Visible) _badgeForm.Show();
    }

    // ==================== Status Refresh ====================

    private async Task KeepAntigravityVaultTokensFreshInBackgroundAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_settings.AntigravityBackgroundTokenKeepAlive) return;
        try
        {
            await Task.Run(async () =>
            {
                var records = AntigravityVault.LoadAllRecords(_appDataOverride, includePendingOAuth: false);
                foreach (var rec in records)
                {
                    if (_cts.IsCancellationRequested || rec.IsAccessTokenFresh || rec.IsCircuitLocked) continue;
                    if (AntigravityOAuthService.CanRefreshInCurrentEnvironment(rec.OAuthClientKey, _appDataOverride))
                    {
                        var (tok, err) = await AntigravityOAuthService.RefreshAccessTokenSmartAsync(
                            rec.RefreshToken, rec.OAuthClientKey, rec.IdToken, rec.Email, rec.IsGcpTos, _cts.Token, _appDataOverride).ConfigureAwait(false);
                        if (tok is not null)
                        {
                            rec.AccessToken = tok.AccessToken;
                            rec.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + tok.ExpiresInSeconds;
                            rec.OAuthClientKey = tok.ClientKey;
                            if (!string.IsNullOrWhiteSpace(tok.RefreshToken)) rec.RefreshToken = tok.RefreshToken;
                            if (!string.IsNullOrWhiteSpace(tok.IdToken)) rec.IdToken = tok.IdToken;
                            AntigravityVault.SaveAccount(rec, _appDataOverride);
                            continue;
                        }
                        if (AntigravityOAuthService.IsPermanentAuthLockError(err))
                        {
                            rec.AuthLocked = true;
                            rec.AuthLockReason = err;
                            rec.AuthLockedAtUtc = QuotaRequestGuard.UtcNow;
                            AntigravityVault.SaveAccount(rec, _appDataOverride);
                            QuotaRequestGuard.RecordHardLock("antigravity", rec.AccountKey, err!);
                            continue;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(_appDataOverride))
                        AntigravitySwitchCoordinator.TrySyncFreshTokenFromLocalCockpit(rec, _appDataOverride);
                }
            }, _cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    private void PopulateQuotaPolicyMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var (lockedCnt, boCnt) = QuotaRequestGuard.GetStatusCounts();
        var summary = $"模式：{FormatPollMode(_settings.QuotaPollMode)} · 间隔 {_settings.QuotaAutoPollIntervalMinutes}m"
            + (lockedCnt > 0 || boCnt > 0 ? $" · 熔断 {lockedCnt} / 退避 {boCnt}" : "");
        target.Add(new ToolStripMenuItem(summary) { Enabled = false });
        target.Add(new ToolStripSeparator());

        target.Add(MenuItem("低频自动刷新（推荐）", () => SetQuotaPollMode(QuotaPollMode.LowFrequency), _settings.QuotaPollMode == QuotaPollMode.LowFrequency));
        target.Add(MenuItem("仅被动读本地缓存与日志", () => SetQuotaPollMode(QuotaPollMode.PassiveOnly), _settings.QuotaPollMode == QuotaPollMode.PassiveOnly));
        target.Add(MenuItem("仅手动刷新（零自动联网）", () => SetQuotaPollMode(QuotaPollMode.ManualOnly), _settings.QuotaPollMode == QuotaPollMode.ManualOnly));
        target.Add(new ToolStripSeparator());

        foreach (var mins in new[] { 15, 30, 60, 120 })
        {
            var m = mins;
            target.Add(MenuItem(m == 30 ? $"自动刷新间隔：{m} 分钟（推荐）" : $"自动刷新间隔：{m} 分钟", () =>
            {
                _settings.QuotaAutoPollIntervalMinutes = m;
                _settings.TrySave(_appDataOverride);
                SyncUiFromStatus($"已将自动配额刷新间隔设为 {m} 分钟（叠加 ±15% 抖动）。");
            }, _settings.QuotaAutoPollIntervalMinutes == m));
        }

        target.Add(new ToolStripSeparator());
        target.Add(CheckItem("仅在对应客户端运行时自动刷新", _settings.PollOnlyWhenClientRunning, v =>
        {
            _settings.PollOnlyWhenClientRunning = v;
            _settings.TrySave(_appDataOverride);
        }));
        target.Add(CheckItem("优先调用官方 agy CLI 查询活跃额度", _settings.AntigravityPreferOfficialCliQuota, v =>
        {
            _settings.AntigravityPreferOfficialCliQuota = v;
            _settings.TrySave(_appDataOverride);
        }));
        target.Add(CheckItem("反重力 0% 自动切号（默认关闭 · 仅提醒）", _settings.AutoFailoverAntigravityOnQuotaZero, v =>
        {
            _settings.AutoFailoverAntigravityOnQuotaZero = v;
            _settings.TrySave(_appDataOverride);
            SyncUiFromStatus(v ? "已开启反重力自动切号（仅用本地缓存，冷却 ≥15m）。" : "已改为反重力 0% 仅提醒模式。");
        }));
        target.Add(CheckItem("Codex 0% 自动切号（默认关闭 · 仅提醒）", _settings.AutoFailoverOnQuotaZero, v =>
        {
            _settings.AutoFailoverOnQuotaZero = v;
            _settings.TrySave(_appDataOverride);
            SyncUiFromStatus(v ? "已开启 Codex 自动切号（仅用本地缓存，冷却 ≥15m）。" : "已改为 Codex 0% 仅提醒模式。");
        }));

        if (boCnt > 0)
        {
            target.Add(new ToolStripSeparator());
            target.Add(MenuItem($"清除全部临时限流退避（{boCnt} 个账号）", () =>
            {
                QuotaRequestGuard.ClearAllBackoffs();
                SyncUiFromStatus("已清除所有临时限流退避计时。");
            }));
        }
    }

    private void SetQuotaPollMode(QuotaPollMode mode)
    {
        _settings.QuotaPollMode = mode;
        _settings.TrySave(_appDataOverride);
        SyncUiFromStatus($"配额刷新模式已切换为：{FormatPollMode(mode)}。");
    }

    private static string FormatPollMode(QuotaPollMode mode) => mode switch
    {
        QuotaPollMode.ManualOnly => "仅手动",
        QuotaPollMode.PassiveOnly => "仅被动缓存",
        _ => "低频自动"
    };

    private async Task RefreshInstancesAsync()
    {
        var views = await Task.Run(() => MultiInstanceManager.ListRuntimeViews(_appDataOverride));
        if (Volatile.Read(ref _disposed) != 0) return;
        _instances = views;
        SyncUiFromStatus();
    }

    private async Task RefreshAllStatusesAsync(bool probeNetwork, bool probeCodexQuotaLive = false, bool probeAgQuotaLive = false, string? feedbackOverride = null, bool isManualProbe = false)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;
        try
        {
            if (probeCodexQuotaLive) _lastLiveQuotaProbeUtc = DateTime.UtcNow;
            if (probeAgQuotaLive) _lastAgLiveQuotaProbeUtc = DateTime.UtcNow;

            var minEventUtc = _lastModeOrAccountSwitchUtc;
            var lastAgSwitch = _settings.LastAntigravitySwitchUtc;
            var cxTask = Task.Run(() => SwitchCoordinator.QueryStatusAsync(_settings, _codexHomeOverride, _appDataOverride, probeNetwork, probeCodexQuotaLive, minEventUtc, _cts.Token, isManualProbe));
            var agTask = Task.Run(() => AntigravitySwitchCoordinator.QueryStatusAsync(_settings, _antigravityHomeOverride, _appDataOverride, probeQuotaLive: probeAgQuotaLive, checkRealProcesses: true, cancellationToken: _cts.Token, isManualProbe: isManualProbe));
            var instTask = Task.Run(() => MultiInstanceManager.ListRuntimeViews(_appDataOverride));

            await Task.WhenAll(cxTask, agTask, instTask);
            if (Volatile.Read(ref _disposed) != 0) return;

            if (minEventUtc == _lastModeOrAccountSwitchUtc)
            {
                var report = cxTask.Result;
                var merged = report.ActiveQuota is not null
                    ? CodexQuotaService.UpdateCachedQuota(report.Account.SelectedAccountKey, report.ActiveQuota)
                    : CodexQuotaService.GetCachedQuota(report.Account.SelectedAccountKey);
                _codexStatus = merged is not null && merged != report.ActiveQuota ? report with { ActiveQuota = merged } : report;
            }

            if (!_isSwitching && lastAgSwitch == _settings.LastAntigravitySwitchUtc)
                _agStatus = agTask.Result;
            _instances = instTask.Result;
            SyncUiFromStatus(feedbackOverride);
            if (_flyoutForm.Visible || _tokenUsageForm is { IsDisposed: false, Visible: true })
                TriggerTokenUsageRefreshInBackground(force: false);

            if (_codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount && _codexStatus.ActiveQuota?.IsQuotaExhausted == true)
            {
                if (_settings.AutoFailoverOnQuotaZero)
                    _ = TriggerCodexAutoQuotaFailoverAsync(_codexStatus.ActiveQuota);
                else if (DateTime.UtcNow - _lastQuotaAlertUtc >= TimeSpan.FromMinutes(15))
                {
                    _lastQuotaAlertUtc = DateTime.UtcNow;
                    NotifyBalloon("Codex 额度已耗尽（手动确认模式）", "当前 Codex 账号额度已归零，请点击托盘或面板手动切换备用账号/网关。", ToolTipIcon.Warning, 4500);
                }
            }
            if (_agStatus?.HasUsableLocalCredential == true && _agStatus.ActiveQuota?.IsQuotaExhausted == true)
            {
                if (_settings.AutoFailoverAntigravityOnQuotaZero && _agStatus.SavedAccounts.Count > 1)
                    _ = TriggerAntigravityAutoQuotaFailoverAsync(_agStatus.ActiveQuota);
                else if (DateTime.UtcNow - _lastAgQuotaAlertUtc >= TimeSpan.FromMinutes(15))
                {
                    _lastAgQuotaAlertUtc = DateTime.UtcNow;
                    NotifyBalloon("反重力额度已耗尽（手动确认模式）", "当前反重力账号额度已归零，建议使用 Gemini 接力台或手动切换账号。", ToolTipIcon.Warning, 4500);
                }
            }

            if (!_flyoutForm.Visible && !HasOpenSecondaryDialog())
            {
                if (!_initialRefreshTrimmed)
                {
                    _initialRefreshTrimmed = true;
                    ScheduleIdleMemoryTrim(1800, force: true);
                }
                else if (ProcessMemoryTrimmer.GetCurrentWorkingSetBytes() > 26L * 1024 * 1024)
                {
                    ScheduleIdleMemoryTrim(2200);
                }
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref _pollBusy, 0); }
    }

    // ==================== Antigravity Actions ====================

    private void PopulateAntigravityAccountMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var saved = _agStatus?.SavedAccounts ?? AntigravityVault.ListSavedAccounts(_settings.SelectedAntigravityAccountKey, _appDataOverride);
        if (saved.Count == 0)
            target.Add(new ToolStripMenuItem("暂无已保存的反重力账号") { Enabled = false });
        else
            foreach (var acc in saved)
            {
                var q = (acc.IsSelected ? _agStatus?.ActiveQuota : null) ?? acc.CachedQuota ?? AntigravityQuotaService.GetCachedQuota(acc.AccountKey);
                var key = acc.AccountKey;
                target.Add(MenuItemAsync(acc.DisplayLabel + (q is not null ? $" · {q.FormatMenuQuotaSuffix()}" : ""), () => ExecuteAntigravitySwitchAsync(key), acc.IsSelected));
            }

        target.Add(new ToolStripSeparator());
        target.Add(MenuItem("🗂 打开账号管理中心 (卡片视图)…", () => OpenAccountManagerDialog(AccountManagerPlatform.Antigravity)));

        if (saved.Count > 0)
        {
            target.Add(MenuItemAsync("🔄 按需串行检测过期账号额度", ProbeAllAntigravityAccountsQuotaAsync));
            target.Add(LazySubMenu("🛡 刷新与防封策略", PopulateQuotaPolicyMenuItems));
            var multiMenu = new ToolStripMenuItem("🚀 多开指定反重力账号窗口");
            foreach (var acc in saved) { var k = acc.AccountKey; multiMenu.DropDownItems.Add(MenuItemAsync(acc.DisplayLabel, () => HandleQuickMultiOpenAntigravityAsync(k))); }
            target.Add(multiMenu);
        }

        target.Add(MenuItemAsync("🔑 Token / JSON 批量导入账号…", () => OpenAntigravityAddAccountDialogAsync(AddAccountTab.TokenJson)));
        target.Add(MenuItemAsync("🌐 Google OAuth 浏览器授权新增…", () => OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth)));
        target.Add(MenuItemAsync("📥 扫描本机反重力客户端导入", HandleQuickScanLocalAntigravityAsync));
        target.Add(MenuItemAsync("🚀 从 Cockpit Tools 一键导入账号", HandleImportAntigravityFromCockpitToolsAsync));
        target.Add(MenuItem("⚡ 启动 Gemini 额度接力台（CLI / 网页 MCP / API）…", () => OpenGeminiRelayDialog(false)));

        if (saved.Count > 0)
        {
            var delMenu = new ToolStripMenuItem("移除已存反重力账号");
            foreach (var acc in saved)
            {
                var k = acc.AccountKey;
                delMenu.DropDownItems.Add(MenuItemAsync($"移除 {acc.DisplayLabel}", async () =>
                {
                    AntigravityVault.RemoveAccount(k, _settings, _appDataOverride);
                    await RefreshAllStatusesAsync(false, feedbackOverride: "已移除该反重力账号。");
                }));
            }
            target.Add(delMenu);
        }
    }

    private async Task OpenAntigravityAddAccountDialogAsync(AddAccountTab initialTab, string? startOAuthClientKey = null, string? prefillEmail = null, string? prefillNotes = null)
    {
        var (imported, switchNow, pendingSaved) = WithSuppressAutoClose(() =>
        {
            using var dlg = new AntigravityAddAccountForm(_settings, _palette, initialTab, _antigravityHomeOverride, _appDataOverride, startOAuthClientKey, prefillEmail, prefillNotes);
            var ok = dlg.ShowDialog() == DialogResult.OK;
            return (ok ? dlg.ImportedAccounts : (IReadOnlyList<AntigravityAccountRecord>)[], ok && dlg.ShouldSwitchToFirstImported, dlg.PendingCardSaved);
        });

        if (imported.Count == 0)
        {
            await RefreshAllStatusesAsync(false, feedbackOverride: pendingSaved ? "已保存待授权账号卡片。" : null);
            return;
        }

        if (switchNow)
            await ExecuteAntigravitySwitchAsync(imported[0].AccountKey, $"已导入 {imported.Count} 个反重力账号。");
        else
        {
            await RefreshAllStatusesAsync(false, feedbackOverride: $"成功导入 {imported.Count} 个反重力账号！");
            NotifyBalloon("反重力账号导入成功", $"已添加 {imported.Count} 个反重力账号到保险箱。", ToolTipIcon.Info, 3000);
        }
    }

    private async Task HandleImportAntigravityFromCockpitToolsAsync()
    {
        if (_isSwitching) return;
        var disc = CockpitToolsImporter.InspectLocalInstallation();
        if (!TryPickCockpitDirIfMissing(disc.Found && disc.AntigravityFileCount > 0, "反重力", out var customDir)) return;

        await RunBusyAsync("正在从 Cockpit Tools 导入反重力账号…", async () =>
        {
            var res = await Task.Run(() => CockpitToolsImporter.ImportAntigravityAccountsAsync(
                _settings, customDir, _appDataOverride, fetchLiveTokenAndQuota: true,
                onProgress: (_, _, m) => _uiContext.Post(_ => SyncFlyout(m), null), cancellationToken: _cts.Token));
            var msg = res.ImportedCount > 0
                ? (res.FailedCount == 0 ? $"已从 Cockpit Tools 成功导入 {res.ImportedCount} 个反重力账号。" : $"已从 Cockpit Tools 导入 {res.ImportedCount} 个反重力账号（跳过 {res.FailedCount} 个）。")
                : res.LastError ?? "未在 Cockpit Tools 中找到有效的反重力账号。";
            NotifyBalloon(res.ImportedCount > 0 ? "Cockpit Tools 导入成功" : "Cockpit Tools 导入提示", msg, res.ImportedCount > 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
            return msg;
        });
    }

    private async Task HandleImportCodexFromCockpitToolsAsync()
    {
        if (_isSwitching) return;
        var disc = CockpitToolsImporter.InspectLocalInstallation();
        if (!TryPickCockpitDirIfMissing(disc.Found && disc.CodexFileCount > 0, "Codex", out var customDir)) return;

        await RunBusyAsync("正在从 Cockpit Tools 导入 Codex 账号…", async () =>
        {
            var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
            var res = await Task.Run(() => CockpitToolsImporter.ImportCodexAccounts(codexHome, _settings, customDir, _appDataOverride));
            var msg = res.ImportedCount > 0 ? $"已从 Cockpit Tools 导入 {res.ImportedCount} 个 Codex 账号。" : res.LastError ?? "未在 Cockpit Tools 中找到可导入的 Codex 账号。";
            NotifyBalloon(res.ImportedCount > 0 ? "Cockpit Tools 导入成功" : "Cockpit Tools 导入提示", msg, res.ImportedCount > 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
            return msg;
        });
    }

    private Task HandleQuickScanLocalAntigravityAsync() => RunBusyAsync("正在扫描本机反重力登录凭据…", async () =>
    {
        var res = await Task.Run(() => AntigravitySwitchCoordinator.ImportFromLocalClientAsync(_settings, _antigravityHomeOverride, _appDataOverride, fetchLiveTokenAndQuota: true, cancellationToken: _cts.Token));
        return res.ImportedCount > 0 ? $"已从本机导入 {res.ImportedCount} 个反重力账号。" : res.LastError ?? "未在本机发现可用的反重力登录凭据。";
    });

    private async Task ProbeAllAntigravityAccountsQuotaAsync()
    {
        var all = AntigravityVault.LoadAllRecords(_appDataOverride);
        if (all.Count == 0) return;
        SyncFlyout($"正在按需串行检测未受限账号额度（共 {all.Count} 个）…");
        int checkedCount = 0, availCount = 0, skippedCount = 0;
        var activeKey = _agStatus?.ActiveAccount?.AccountKey ?? _settings.SelectedAntigravityAccountKey;
        await Task.Run(async () =>
        {
            foreach (var rec in all)
            {
                if (_cts.IsCancellationRequested) break;
                if (rec.IsCircuitLocked) { Interlocked.Increment(ref skippedCount); continue; }
                var isActive = !string.IsNullOrWhiteSpace(activeKey) && rec.AccountKey.Equals(activeKey, StringComparison.OrdinalIgnoreCase);
                var (_, q, err) = await AntigravitySwitchCoordinator.RefreshAccountTokenAndQuotaAsync(
                    rec, _appDataOverride, _cts.Token, isManual: false, isActiveDesktopAccount: isActive, settings: _settings).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(err) && (err.Contains("冷却") || err.Contains("熔断") || err.Contains("退避")))
                { Interlocked.Increment(ref skippedCount); continue; }
                if (q is null) continue;
                Interlocked.Increment(ref checkedCount);
                if (!q.IsForbidden && !q.IsQuotaExhausted) Interlocked.Increment(ref availCount);
            }
        });
        await RefreshAllStatusesAsync(false, feedbackOverride: $"已串行检测 {checkedCount} 个账号（{availCount} 可用，跳过 {skippedCount} 冷却/受限）。");
    }

    private async Task ExecuteAntigravitySwitchAsync(string accountKey, string? prefixMessage = null)
    {
        if (_isSwitching) return;
        _isSwitching = true;
        SyncUiFromStatus("正在切换反重力账号并同步凭据…");
        try
        {
            var res = await Task.Run(() => AntigravitySwitchCoordinator.ExecuteSwitchAsync(
                accountKey, preferHotSwitch: _settings.PreferHotSwitchAntigravity, restartRunningDesktop: _settings.AutoRestartAntigravity,
                launchDesktopIfClosed: false, settings: _settings, antigravityHomeOverride: _antigravityHomeOverride, appDataOverride: _appDataOverride,
                refreshTokenBeforeSwitch: true, syncRealSystemProcesses: string.IsNullOrWhiteSpace(_antigravityHomeOverride), cancellationToken: _cts.Token));
            _agStatus = res.UpdatedStatus;
            _isSwitching = false;
            var msg = string.IsNullOrWhiteSpace(prefixMessage) ? res.Message : $"{prefixMessage} {res.Message}";
            SyncUiFromStatus(msg);
            NotifyBalloon(res.Success ? "反重力账号已切换" : "反重力账号切换失败", msg, res.Success ? ToolTipIcon.Info : ToolTipIcon.Error);
            // Stage 3: Reuse existing cached quota after switch; do NOT fire an immediate redundant live probe.
            if (res.Success) _ = RefreshAllStatusesAsync(false, false, probeAgQuotaLive: false, feedbackOverride: msg);
        }
        catch (Exception ex) { _isSwitching = false; SyncUiFromStatus($"反重力切换异常：{ex.Message}"); }
    }

    private async Task TriggerAntigravityAutoQuotaFailoverAsync(AntigravityQuotaSnapshot observedQuota)
    {
        var cooldownDec = QuotaRequestGuard.EvaluateFailoverCooldown("antigravity", _settings);
        if (Volatile.Read(ref _disposed) != 0 || _isSwitching || !_settings.AutoFailoverAntigravityOnQuotaZero
            || !cooldownDec.Allowed
            || DateTime.UtcNow - _lastAgAutoFailoverUtc < TimeSpan.FromMinutes(QuotaRequestGuard.ClampFailoverCooldownMinutes(_settings.AutoFailoverCooldownMinutes))
            || Interlocked.CompareExchange(ref _agFailoverInFlight, 1, 0) != 0) return;

        _isSwitching = true;
        SyncUiFromStatus("检测到反重力账号额度耗尽，正在按本地缓存查找可用账号…");
        try
        {
            var fo = await Task.Run(() => AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                _settings, preferHotSwitch: _settings.PreferHotSwitchAntigravity, restartRunningDesktop: _settings.AutoRestartAntigravity,
                antigravityHomeOverride: _antigravityHomeOverride, appDataOverride: _appDataOverride,
                syncRealSystemProcesses: string.IsNullOrWhiteSpace(_antigravityHomeOverride), preObservedQuota: observedQuota, cancellationToken: _cts.Token));
            _lastAgAutoFailoverUtc = DateTime.UtcNow;
            QuotaRequestGuard.RecordFailoverTriggered("antigravity");
            _agStatus = fo.Status;
            _isSwitching = false;

            if (fo.Switched)
            {
                _lastAgLiveQuotaProbeUtc = DateTime.UtcNow;
                SyncUiFromStatus(fo.Message);
                NotifyBalloon("反重力额度受限 · 已自动切换备用账号", fo.Message, ToolTipIcon.Info, 4500);
                if (_settings.CompanionStatusBubblesEnabled)
                    ShowCompanionNotification(CompanionStateEngine.CreateFailoverNotification(fo.TargetEmail ?? "备用账号", switched: true));
                if (_settings.MobileNotifyOnQuotaZero && !string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl)) _ = GetOrCreateMobileRemoteServer().SendNotificationAsync("⚡ 反重力额度归零 · 已自动切号", fo.Message, MobileNotifyLevel.Warning);
            }
            else if (fo.Triggered)
            {
                SyncUiFromStatus(fo.Message);
                NotifyBalloon("反重力额度受限", fo.Message, ToolTipIcon.Warning, 4500);
                if (_settings.CompanionStatusBubblesEnabled)
                    ShowCompanionNotification(CompanionStateEngine.CreateFailoverNotification("反重力额度耗尽", switched: false));
                if (_settings.MobileNotifyOnQuotaZero && !string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl)) _ = GetOrCreateMobileRemoteServer().SendNotificationAsync("⚠️ 反重力额度耗尽（无可用备用号）", fo.Message, MobileNotifyLevel.Error);
                if (_settings.AutoOpenGeminiRelayOnQuotaZero && DateTime.UtcNow - _lastGeminiRelayAutoOpenUtc >= TimeSpan.FromMinutes(15))
                {
                    _lastGeminiRelayAutoOpenUtc = DateTime.UtcNow;
                    OpenGeminiRelayDialog(true);
                }
            }
            else SyncUiFromStatus();
        }
        catch (Exception ex) { _isSwitching = false; SyncUiFromStatus($"反重力自动切号失败：{ex.Message}"); }
        finally { _isSwitching = false; Interlocked.Exchange(ref _agFailoverInFlight, 0); }
    }

    private Task HandleManualRestartAntigravityAsync() => RunBusyAsync("正在启动 / 重启反重力客户端…", async () =>
        (await Task.Run(() => AntigravityDesktopController.RestartOrLaunchManualAsync(launchWhenNotRunning: true))).Message);

    // ==================== Secondary Dialogs ====================

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void BringDialogToForeground(Form form)
    {
        if (form.IsDisposed) return;
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        if (!form.Visible || !wa.IntersectsWith(form.Bounds))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(wa.Left + Math.Max(0, (wa.Width - form.Width) / 2), wa.Top + Math.Max(0, (wa.Height - form.Height) / 2));
            if (!form.Visible) form.Show();
        }

        var prev = form.TopMost;
        try { form.TopMost = true; form.BringToFront(); form.Activate(); if (form.IsHandleCreated) _ = SetForegroundWindow(form.Handle); }
        finally { form.TopMost = prev; }
    }

    private void ToggleBadgeStyle()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _settings.BadgeStyle = _settings.BadgeStyle == BadgeVisualMode.CuteOrb ? BadgeVisualMode.PillBar : BadgeVisualMode.CuteOrb;
        _settings.TrySave(_appDataOverride);
        ApplyStyleSettingsChanged();
    }

    private void OpenStyleStudioDialog()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        WithSuppressAutoClose(() =>
        {
            try
            {
                if (_styleStudioForm is not { IsDisposed: false })
                {
                    var f = new StyleStudioForm(_settings, _palette, ApplyStyleSettingsChanged, _appDataOverride);
                    f.FormClosed += (_, _) => { if (ReferenceEquals(_styleStudioForm, f)) _styleStudioForm = null; SyncUiFromStatus(); ScheduleIdleMemoryTrim(2200, force: true); };
                    _styleStudioForm = f;
                }
                var target = _styleStudioForm;
                BringDialogToForeground(target);
                _flyoutForm.Hide();
                BringDialogToForeground(target);
            }
            catch (Exception ex) { SyncFlyout($"打开外观样式工坊失败：{ex.Message}"); }
            return 0;
        });
    }

    private void OpenAetherControlCenterDialog()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        WithSuppressAutoClose(() =>
        {
            try
            {
                if (_aetherControlCenterForm is not { IsDisposed: false })
                {
                    var runtime = EnsureAetherRuntime();
                    var services = runtime.BuildControlCenterServices(
                        initialRemoteControlEnabled: _mobileRemoteServer?.IsRunning == true,
                        isExistingUser: true);
                    var f = new Companion.AetherControlCenterForm(_palette, _settings.CornerStyle, services);
                    f.FormClosed += (_, _) => { if (ReferenceEquals(_aetherControlCenterForm, f)) _aetherControlCenterForm = null; ScheduleIdleMemoryTrim(2200, force: true); };
                    _aetherControlCenterForm = f;
                }
                var target = _aetherControlCenterForm;
                BringDialogToForeground(target);
                _flyoutForm.Hide();
                BringDialogToForeground(target);
            }
            catch (Exception ex) { SyncFlyout($"打开 Project AETHER 控制中心失败：{ex.Message}"); }
            return 0;
        });
    }

    private void OpenForgeWorkshopDialog()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        WithSuppressAutoClose(() =>
        {
            try
            {
                if (_forgeWorkshopForm is not { IsDisposed: false })
                {
                    var f = new Forge.ForgeWorkshopForm(_palette);
                    f.FormClosed += (_, _) => { if (ReferenceEquals(_forgeWorkshopForm, f)) _forgeWorkshopForm = null; ScheduleIdleMemoryTrim(2200, force: true); };
                    _forgeWorkshopForm = f;
                }
                var target = _forgeWorkshopForm;
                BringDialogToForeground(target);
                _flyoutForm.Hide();
                BringDialogToForeground(target);
            }
            catch (Exception ex) { SyncFlyout($"打开创作工坊失败：{ex.Message}"); }
            return 0;
        });
    }

    private void ApplyStyleSettingsChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _palette = SwitcherPalette.FromSettings(_settings);
        ModernFormBase.SetGlobalStyle(_palette, _settings.CornerStyle, _settings.UiWindowOpacityPercent);
        ModernMenuStyling.Apply(_menu, _palette, _settings.CornerStyle);
        ModernMenuStyling.Apply(_popupMenu, _palette, _settings.CornerStyle);
        ModernMenuStyling.Apply(_badgeContextMenu, _palette, _settings.CornerStyle);
        _toggleBadgeStyleMenuItem.Text = _settings.BadgeStyle == BadgeVisualMode.CuteOrb ? "💊 切回胶囊横条" : "🔮 切为可爱悬浮球";
        _orbAlwaysVisibleMenuItem.Checked = _settings.OrbAlwaysVisible;
        SyncUiFromStatus();
        SyncV4CompanionSystems();
    }

    private void OpenCloudSyncDialog()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        WithSuppressAutoClose(() =>
        {
            try
            {
                if (_cloudSyncForm is not { IsDisposed: false })
                {
                    var f = new CloudSyncForm(_settings, _palette, _appDataOverride, () =>
                    {
                        _uiContext.Post(_ =>
                        {
                            SyncStartupCheckFromRegistry();
                            _ = RefreshAllStatusesAsync(probeNetwork: false);
                        }, null);
                    });
                    f.FormClosed += (_, _) => { if (ReferenceEquals(_cloudSyncForm, f)) _cloudSyncForm = null; SyncFlyout(); ScheduleIdleMemoryTrim(2200, force: true); };
                    _cloudSyncForm = f;
                }
                var target = _cloudSyncForm;
                target.RefreshAllTabs();
                BringDialogToForeground(target);
                _flyoutForm.Hide();
                BringDialogToForeground(target);
            }
            catch (Exception ex) { SyncFlyout($"打开云同步中心失败：{ex.Message}"); NotifyBalloon("云同步中心打开失败", ex.Message, ToolTipIcon.Error, 4000); }
            return 0;
        });
    }

    private void OpenMobileRemoteDialog()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        WithSuppressAutoClose(() =>
        {
            try
            {
                if (_mobileRemoteForm is not { IsDisposed: false })
                {
                    var f = new MobileRemoteForm(_settings, _palette, GetOrCreateMobileRemoteServer(), _appDataOverride);
                    f.FormClosed += (_, _) => { if (ReferenceEquals(_mobileRemoteForm, f)) _mobileRemoteForm = null; SyncUiFromStatus(); ScheduleIdleMemoryTrim(2200, force: true); };
                    _mobileRemoteForm = f;
                }
                var target = _mobileRemoteForm;
                BringDialogToForeground(target);
                _flyoutForm.Hide();
                BringDialogToForeground(target);
            }
            catch (Exception ex) { SyncFlyout($"打开手机远程控制失败：{ex.Message}"); NotifyBalloon("手机远程控制打开失败", ex.Message, ToolTipIcon.Error, 4000); }
            return 0;
        });
    }

    private void OpenGeminiRelayDialog(bool autoTriggered)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        WithSuppressAutoClose(() =>
        {
            try
            {
                if (_geminiRelayForm is not { IsDisposed: false })
                {
                    var f = new GeminiRelayForm(_settings, _palette, GetOrCreateGeminiMcpServer(), _appDataOverride, autoTriggered);
                    f.FormClosed += (_, _) => { if (ReferenceEquals(_geminiRelayForm, f)) _geminiRelayForm = null; SyncUiFromStatus(); ScheduleIdleMemoryTrim(2200, force: true); };
                    _geminiRelayForm = f;
                }
                var target = _geminiRelayForm;
                BringDialogToForeground(target);
                _flyoutForm.Hide();
                BringDialogToForeground(target);
                _uiContext.Post(_ => { if (Volatile.Read(ref _disposed) == 0 && !target.IsDisposed && target.Visible) BringDialogToForeground(target); }, null);
            }
            catch (Exception ex) { SyncFlyout($"打开 Gemini 接力台失败：{ex.Message}"); NotifyBalloon("Gemini 接力台打开失败", ex.Message, ToolTipIcon.Error, 4000); }
            return 0;
        });
    }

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
            _usageCache.TryGetValue((TokenUsageSourceFilter.Codex, range), out var cx);
            _usageCache.TryGetValue((TokenUsageSourceFilter.Antigravity, range), out var ag);
            return (cx, ag);
        }
    }

    private void TriggerTokenUsageRefreshInBackground(bool force, TokenUsageRangePreset? targetRange = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var range = targetRange ?? _settings.TokenUsageRange;
        if (!force)
        {
            lock (_usageCacheLock)
                if (_usageRangeRefreshedUtc.TryGetValue(range, out var t) && DateTime.UtcNow - t < TimeSpan.FromSeconds(60)
                    && _usageCache.ContainsKey((TokenUsageSourceFilter.Antigravity, range))
                    && _usageCache.ContainsKey((TokenUsageSourceFilter.Codex, range))) return;
        }

        var seq = Interlocked.Increment(ref _usageRefreshSeq);
        _ = Task.Run(() =>
        {
            try
            {
                if (Volatile.Read(ref _disposed) != 0 || (!force && seq != Volatile.Read(ref _usageRefreshSeq) && range != _settings.TokenUsageRange)) return;
                var agU = TokenUsageService.QueryUsage(TokenUsageSourceFilter.Antigravity, range, codexHomeOverride: _codexHomeOverride, appDataOverride: _appDataOverride, forceRescan: force);
                var cxU = TokenUsageService.QueryUsage(TokenUsageSourceFilter.Codex, range, codexHomeOverride: _codexHomeOverride, appDataOverride: _appDataOverride, forceRescan: force);
                TokenUsageService.ReleaseMemoryCache();
                lock (_usageCacheLock)
                {
                    if (force) _usageRangeRefreshedUtc.Clear();
                    _usageCache[(TokenUsageSourceFilter.Antigravity, range)] = agU;
                    _usageCache[(TokenUsageSourceFilter.Codex, range)] = cxU;
                    _usageRangeRefreshedUtc[range] = DateTime.UtcNow;
                }
                if (Volatile.Read(ref _disposed) == 0) _uiContext.Post(_ =>
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        SyncFlyout();
                        ScheduleIdleMemoryTrim(1200, force: true);
                    }
                }, null);
            }
            catch { }
        });
    }

    private void OpenTokenUsageDialog(TokenUsageSourceFilter source, TokenUsageRangePreset? range = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var effectiveRange = range ?? _settings.TokenUsageRange;
        if (_tokenUsageForm is { IsDisposed: false })
        {
            _tokenUsageForm.UpdatePalette(_palette);
            _tokenUsageForm.FocusFilter(source, effectiveRange);
            BringDialogToForeground(_tokenUsageForm);
            return;
        }

        _flyoutForm.Hide();
        TokenUsageSummaryReport? preloaded;
        lock (_usageCacheLock) _usageCache.TryGetValue((source, effectiveRange), out preloaded);

        var f = new TokenUsageForm(_palette, source, effectiveRange, codexHomeOverride: _codexHomeOverride, appDataOverride: _appDataOverride, preloadedReport: preloaded);
        f.FormClosed += (_, _) => { if (ReferenceEquals(_tokenUsageForm, f)) _tokenUsageForm = null; ScheduleIdleMemoryTrim(2200, force: true); };
        _tokenUsageForm = f;
        BringDialogToForeground(f);
    }

    private void OpenAccountManagerDialog(AccountManagerPlatform platform)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_accountManagerForm is { IsDisposed: false })
        {
            _accountManagerForm.UpdatePalette(_palette);
            _accountManagerForm.FocusPlatform(platform);
            _accountManagerForm.RefreshState(_agStatus, _codexStatus);
            BringDialogToForeground(_accountManagerForm);
            return;
        }

        _flyoutForm.Hide();
        var f = new AccountManagerForm(_palette, platform, appDataOverride: _appDataOverride, codexHomeOverride: _codexHomeOverride);
        f.RefreshState(_agStatus, _codexStatus);
        f.SwitchAntigravityRequested += async (_, k) => await ExecuteAntigravitySwitchAsync(k);
        f.SwitchCodexRequested += async (_, k) => { if (!_isSwitching) await ExecuteCodexSwitchAsync(CodexModeKind.ChatGptAccount, null, k); };
        f.AddAntigravityAccountRequested += async (_, r) => await OpenAntigravityAddAccountDialogAsync(AddAccountTab.OAuth, null, r.PrefillEmail, r.PrefillNotes);
        f.AddCodexAccountRequested += async (_, _) => await HandleImportCodexAuthJsonAsync();
        f.LoginCodexBrowserRequested += async (_, _) => await HandleCodexBrowserLoginAsync();
        f.ImportCockpitToolsRequested += async (_, p) => { if (p == AccountManagerPlatform.Antigravity) await HandleImportAntigravityFromCockpitToolsAsync(); else await HandleImportCodexFromCockpitToolsAsync(); };
        f.MultiOpenAntigravityRequested += async (_, k) => await HandleQuickMultiOpenAntigravityAsync(k);
        f.MultiOpenCodexRequested += async (_, k) => await HandleQuickMultiOpenCodexAsync(k, null);
        f.RefreshCodexStatusRequested += async (_, _) => await ProbeAllCodexAccountsQuotaAsync();
        f.AccountsMutated += async (_, _) => await RefreshAllStatusesAsync(false);
        f.FormClosed += (_, _) => { if (ReferenceEquals(_accountManagerForm, f)) _accountManagerForm = null; ScheduleIdleMemoryTrim(2200, force: true); };
        _accountManagerForm = f;
        BringDialogToForeground(f);
    }

    // ==================== Multi-Instance Actions ====================

    private void OpenMultiInstanceManager()
    {
        WithSuppressAutoClose(() =>
        {
            using var dlg = new MultiInstanceManagerForm(_settings, _palette, _codexHomeOverride, _appDataOverride);
            dlg.InstancesChanged += (_, _) => _ = RefreshInstancesAsync();
            dlg.ShowDialog();
            return 0;
        });
        _ = RefreshInstancesAsync();
        ScheduleIdleMemoryTrim(2200, force: true);
    }

    private void PopulateMultiOpenAntigravityMenu(ToolStripItemCollection items)
    {
        items.Clear();
        var saved = _agStatus?.SavedAccounts ?? AntigravityVault.ListSavedAccounts(_settings.SelectedAntigravityAccountKey, _appDataOverride);
        foreach (var acc in saved) { var k = acc.AccountKey; items.Add(MenuItemAsync($"🚀 多开 {acc.DisplayLabel}", () => HandleQuickMultiOpenAntigravityAsync(k))); }
        if (saved.Count > 0) items.Add(new ToolStripSeparator());
        items.Add(MenuItemAsync("✨ 多开纯净反重力空白窗口", () => HandleQuickMultiOpenAntigravityAsync(string.Empty)));
    }

    private void PopulateMultiOpenCodexMenu(ToolStripItemCollection items)
    {
        items.Clear();
        var accounts = _codexStatus?.Account.SavedAccounts ?? CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        foreach (var acc in accounts) { var k = acc.AccountKey; items.Add(MenuItemAsync($"🚀 多开账号 · {acc.DisplayLabel}", () => HandleQuickMultiOpenCodexAsync(k, null))); }
        var providers = _codexStatus?.Config.CustomProviders ?? [];
        if (accounts.Count > 0 && providers.Count > 0) items.Add(new ToolStripSeparator());
        foreach (var gw in providers) { var id = gw.Id; items.Add(MenuItemAsync($"🚀 多开网关 · {gw.DisplayName} ({gw.Id})", () => HandleQuickMultiOpenCodexAsync(null, id))); }
        if (items.Count == 0) items.Add(MenuItemAsync("✨ 多开独立 Codex 窗口", () => HandleQuickMultiOpenCodexAsync(null, null)));
    }

    private async Task HandleQuickMultiOpenAntigravityAsync(string? accountKeyOverride)
    {
        string? chosenKey, chosenLabel = null;
        if (accountKeyOverride is not null)
        {
            chosenKey = string.IsNullOrWhiteSpace(accountKeyOverride) ? null : accountKeyOverride;
            if (chosenKey is not null) chosenLabel = AntigravityVault.LoadAccount(chosenKey, _appDataOverride)?.Email;
        }
        else
        {
            var runningKeys = new HashSet<string>(
                MultiInstanceManager.ListRuntimeViews(_appDataOverride)
                    .Where(v => v.IsRunning && v.Profile.AppKind == MultiInstanceAppKind.Antigravity && !string.IsNullOrWhiteSpace(v.Profile.BoundAccountKey))
                    .Select(v => v.Profile.BoundAccountKey!),
                StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(_agStatus?.ActiveAccount?.AccountKey))
                runningKeys.Add(_agStatus.ActiveAccount.AccountKey);

            var nextFree = _agStatus?.SavedAccounts
                .Where(a => !a.IsForbidden && !runningKeys.Contains(a.AccountKey))
                .OrderByDescending(a => a.CachedQuota?.EffectivePrimaryRemainingPercent ?? 50.0)
                .ThenByDescending(a => AntigravityStatusReport.TierRank(a.SubscriptionTier))
                .FirstOrDefault()
                ?? _agStatus?.GetBestStandbyAccount();

            chosenKey = nextFree?.AccountKey ?? _agStatus?.ActiveAccount?.AccountKey;
            chosenLabel = nextFree?.Email ?? _agStatus?.ActiveAccount?.Email;
        }

        var profile = MultiInstanceManager.CreateOrGetProfile(MultiInstanceAppKind.Antigravity,
            string.IsNullOrWhiteSpace(chosenLabel) ? "反重力独立窗口" : $"反重力 · {chosenLabel}",
            boundAccountKey: chosenKey, boundAccountLabel: chosenLabel, appDataOverride: _appDataOverride, reuseExistingForBinding: chosenKey is not null);
        await LaunchMultiInstanceAndNotifyAsync(profile, "反重力多开已启动");
    }

    private async Task HandleQuickMultiOpenCodexAsync(string? accountKeyOverride, string? gatewayOverride)
    {
        if (string.IsNullOrWhiteSpace(accountKeyOverride) && string.IsNullOrWhiteSpace(gatewayOverride))
        {
            var runningKeys = new HashSet<string>(
                MultiInstanceManager.ListRuntimeViews(_appDataOverride)
                    .Where(v => v.IsRunning && v.Profile.AppKind == MultiInstanceAppKind.Codex && !string.IsNullOrWhiteSpace(v.Profile.BoundAccountKey))
                    .Select(v => v.Profile.BoundAccountKey!),
                StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(_codexStatus?.Account.SelectedAccountKey))
                runningKeys.Add(_codexStatus.Account.SelectedAccountKey);

            var nextCx = (_codexStatus?.Account.SavedAccounts ?? CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride))
                .FirstOrDefault(a => !a.IsExpired && !runningKeys.Contains(a.AccountKey));
            if (nextCx is not null) accountKeyOverride = nextCx.AccountKey;
        }

        var saved = !string.IsNullOrWhiteSpace(accountKeyOverride)
            ? CodexAuthVault.ListSavedAccounts(null, _appDataOverride).FirstOrDefault(a => a.AccountKey == accountKeyOverride)
            : null;
        var name = !string.IsNullOrWhiteSpace(gatewayOverride) ? $"Codex 网关 · {gatewayOverride}"
            : !string.IsNullOrWhiteSpace(accountKeyOverride) ? $"Codex · {saved?.DisplayLabel ?? accountKeyOverride}"
            : $"Codex 多开 #{_instances.Count(i => i.Profile.AppKind == MultiInstanceAppKind.Codex) + 1}";

        var profile = MultiInstanceManager.CreateOrGetProfile(MultiInstanceAppKind.Codex, name,
            boundAccountKey: accountKeyOverride, boundAccountLabel: saved?.Email, boundGatewayProviderId: gatewayOverride,
            appDataOverride: _appDataOverride, reuseExistingForBinding: !string.IsNullOrWhiteSpace(accountKeyOverride) || !string.IsNullOrWhiteSpace(gatewayOverride));
        await LaunchMultiInstanceAndNotifyAsync(profile, "Codex 多开已启动");
    }

    private async void HandleQuickAddCustomAppMultiOpen()
    {
        var exe = WithSuppressAutoClose(() =>
        {
            using var ofd = new OpenFileDialog { Title = "选择需要隔离多开的桌面应用程序 (.exe)", Filter = "应用程序 (*.exe)|*.exe|所有文件 (*.*)|*.*", CheckFileExists = true };
            return ofd.ShowDialog() == DialogResult.OK ? ofd.FileName : null;
        });
        if (string.IsNullOrWhiteSpace(exe)) return;
        var profile = MultiInstanceManager.CreateOrGetProfile(MultiInstanceAppKind.CustomApp, Path.GetFileNameWithoutExtension(exe) + " 多开", customExePath: exe, appDataOverride: _appDataOverride, reuseExistingForBinding: false);
        await LaunchMultiInstanceAndNotifyAsync(profile, "多开已启动", showBalloon: false);
    }

    private async Task LaunchMultiInstanceAndNotifyAsync(MultiInstanceProfile profile, string successTitle, bool showBalloon = true)
    {
        SyncFlyout($"正在启动多开实例「{profile.Name}」…");
        var res = await Task.Run(() => MultiInstanceManager.LaunchInstanceAsync(profile.InstanceId, _settings, _codexHomeOverride, _appDataOverride));
        _instances = await Task.Run(() => MultiInstanceManager.ListRuntimeViews(_appDataOverride));
        SyncUiFromStatus(res.Message);
        if (showBalloon) NotifyBalloon(res.Success ? successTitle : "多开启动失败", res.Message, res.Success ? ToolTipIcon.Info : ToolTipIcon.Error, 3000);
    }

    // ==================== Codex Actions ====================

    private void SetupSessionsRolloutWatcher()
    {
        try
        {
            var root = Path.Combine(CodexConfigService.ResolveCodexHome(_codexHomeOverride), "sessions");
            Directory.CreateDirectory(root);
            var w = new FileSystemWatcher(root, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler onChanged = (_, e) =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (!string.IsNullOrWhiteSpace(e.FullPath)) _dirtyRolloutPaths[e.FullPath] = 1;
                _uiContext.Post(_ => { if (Volatile.Read(ref _disposed) == 0) { _rolloutDebounceTimer.Stop(); _rolloutDebounceTimer.Start(); } }, null);
            };
            w.Changed += onChanged;
            w.Created += onChanged;
            _sessionsWatcher = w;
        }
        catch { }
    }

    private async Task OnCodexRolloutActivityDebouncedAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || _isSwitching) return;
        var mode = _codexStatus?.Config.ActiveMode ?? CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride).ActiveMode;
        if (mode != CodexModeKind.ChatGptAccount) return;

        var codexHome = CodexConfigService.ResolveCodexHome(_codexHomeOverride);
        var minUtc = _settings.LastAccountOrModeSwitchUtc is { } p && p > _lastModeOrAccountSwitchUtc ? p : _lastModeOrAccountSwitchUtc;
        var accountKey = _codexStatus?.Account.SelectedAccountKey ?? _settings.SelectedChatGptAccountKey;
        var dirty = _dirtyRolloutPaths.Keys.ToArray();
        foreach (var k in dirty) _dirtyRolloutPaths.TryRemove(k, out _);

        var quota = await Task.Run(() => CodexQuotaService.TryReadLatestQuotaFromRollouts(codexHome, minUtc, dirty));
        if (quota is null || Volatile.Read(ref _disposed) != 0 || _isSwitching || minUtc < _lastModeOrAccountSwitchUtc
            || accountKey != (_codexStatus?.Account.SelectedAccountKey ?? _settings.SelectedChatGptAccountKey)) return;

        if (quota.IsQuotaExhausted && !quota.IsAuthoritativeLive)
        {
            if (_settings.AutoFailoverOnQuotaZero) { await TriggerCodexAutoQuotaFailoverAsync(quota); return; }
            var cxKey = accountKey ?? "active";
            if (_settings.QuotaPollMode == QuotaPollMode.LowFrequency
                && QuotaRequestGuard.EvaluateAccountProbe("codex", cxKey, isManual: false, quota.SampledAtUtc, false, null).Allowed)
            {
                using var lease = await QuotaRequestGuard.AcquireSerialSlotAsync(_cts.Token);
                QuotaRequestGuard.RecordProbeAttempt("codex", cxKey);
                var live = await Task.Run(() => CodexQuotaService.ProbeLiveQuotaAsync(codexHome, _cts.Token));
                if (live is not null) { _lastLiveQuotaProbeUtc = DateTime.UtcNow; QuotaRequestGuard.RecordProbeSuccess("codex", cxKey, _settings); quota = live; }
            }
        }

        quota = CodexQuotaService.UpdateCachedQuota(accountKey, quota);
        if (_codexStatus?.ActiveQuota is { } cur && !quota.IsAuthoritativeLive && cur.SampledAtUtc >= quota.SampledAtUtc) return;
        if (_codexStatus is not null) { _codexStatus = _codexStatus with { ActiveQuota = quota }; SyncUiFromStatus(); }
        if (quota.IsQuotaExhausted)
        {
            if (_settings.AutoFailoverOnQuotaZero) await TriggerCodexAutoQuotaFailoverAsync(quota);
            else if (DateTime.UtcNow - _lastQuotaAlertUtc >= TimeSpan.FromMinutes(15))
            {
                _lastQuotaAlertUtc = DateTime.UtcNow;
                NotifyBalloon("Codex 额度已耗尽（手动确认模式）", "检测到 Codex 5h/周额度已耗尽，请手动切换备用账号或 API 网关。", ToolTipIcon.Warning, 4500);
            }
        }
    }

    private async Task TriggerCodexAutoQuotaFailoverAsync(AccountQuotaSnapshot? observedQuota)
    {
        var cooldownDec = QuotaRequestGuard.EvaluateFailoverCooldown("codex", _settings);
        if (Volatile.Read(ref _disposed) != 0 || _isSwitching || !_settings.AutoFailoverOnQuotaZero
            || !cooldownDec.Allowed
            || DateTime.UtcNow - _lastAutoFailoverUtc < TimeSpan.FromMinutes(QuotaRequestGuard.ClampFailoverCooldownMinutes(_settings.AutoFailoverCooldownMinutes))
            || Interlocked.CompareExchange(ref _failoverInFlight, 1, 0) != 0) return;

        _isSwitching = true;
        SyncUiFromStatus("检测到 Codex 账号额度受限，正在按本地缓存查找可用账号或网关…");
        try
        {
            var fo = await Task.Run(() => SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
                _settings, restartRunningDesktop: _settings.AutoRestartDesktop && CodexDesktopController.IsCodexDesktopRunning(),
                _codexHomeOverride, _appDataOverride, syncRealSystemProcesses: true, preObservedQuota: observedQuota, cancellationToken: _cts.Token));
            _lastAutoFailoverUtc = DateTime.UtcNow;
            QuotaRequestGuard.RecordFailoverTriggered("codex");
            _codexStatus = fo.Status;
            _isSwitching = false;

            if (fo.Switched)
            {
                _lastModeOrAccountSwitchUtc = _lastLiveQuotaProbeUtc = DateTime.UtcNow;
                _settings.LastAccountOrModeSwitchUtc = _lastModeOrAccountSwitchUtc;
                _settings.TrySave(_appDataOverride);
                SyncUiFromStatus(fo.Message);
                NotifyBalloon("Codex 额度受限 · 已自动切换", fo.Message, ToolTipIcon.Info, 4500);
                if (_settings.CompanionStatusBubblesEnabled)
                    ShowCompanionNotification(CompanionStateEngine.CreateFailoverNotification(fo.TargetIdentifier ?? "备用号/网关", switched: true));
                if (_settings.MobileNotifyOnQuotaZero && !string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl)) _ = GetOrCreateMobileRemoteServer().SendNotificationAsync("⚡ Codex 额度归零 · 已自动切换", fo.Message, MobileNotifyLevel.Warning);
            }
            else if (fo.Triggered)
            {
                SyncUiFromStatus(fo.Message);
                NotifyBalloon("Codex 额度受限", fo.Message, ToolTipIcon.Warning, 4500);
                if (_settings.CompanionStatusBubblesEnabled)
                    ShowCompanionNotification(CompanionStateEngine.CreateFailoverNotification("Codex 额度耗尽", switched: false));
                if (_settings.MobileNotifyOnQuotaZero && !string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl)) _ = GetOrCreateMobileRemoteServer().SendNotificationAsync("⚠️ Codex 额度耗尽", fo.Message, MobileNotifyLevel.Error);
            }
            else SyncUiFromStatus();
        }
        catch (Exception ex) { _isSwitching = false; SyncUiFromStatus($"自动切换失败：{ex.Message}"); }
        finally { _isSwitching = false; Interlocked.Exchange(ref _failoverInFlight, 0); }
    }

    private void PopulateCodexAccountMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var saved = _codexStatus?.Account.SavedAccounts ?? CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        var isAccMode = _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount;
        if (saved.Count == 0)
            target.Add(new ToolStripMenuItem("暂无已保存的 Codex 账号") { Enabled = false });
        else
            foreach (var acc in saved)
            {
                var q = (isAccMode && acc.IsSelected ? _codexStatus?.ActiveQuota : null) ?? CodexQuotaService.GetCachedQuota(acc.AccountKey);
                var k = acc.AccountKey;
                target.Add(MenuItemAsync(acc.DisplayLabel + (q is not null ? $" · {q.FormatMenuQuotaSuffix()}" : ""),
                    () => _isSwitching ? Task.CompletedTask : ExecuteCodexSwitchAsync(CodexModeKind.ChatGptAccount, null, k), isAccMode && acc.IsSelected));
            }

        target.Add(new ToolStripSeparator());
        target.Add(LazySubMenu("⚡ 自定义 API 网关", PopulateGatewayMenuItems));
        target.Add(MenuItem("🗂 打开账号管理中心 (卡片视图)…", () => OpenAccountManagerDialog(AccountManagerPlatform.Codex)));

        if (saved.Count > 0)
        {
            target.Add(MenuItemAsync("🔄 检测全部 Codex 账号 5h 额度", ProbeAllCodexAccountsQuotaAsync));
            var multi = new ToolStripMenuItem("🚀 多开指定 Codex 账号窗口");
            foreach (var acc in saved) { var k = acc.AccountKey; multi.DropDownItems.Add(MenuItemAsync(acc.DisplayLabel, () => HandleQuickMultiOpenCodexAsync(k, null))); }
            target.Add(multi);
        }

        target.Add(MenuItemAsync("➕ 导入新账号 (选择 auth.json)…", HandleImportCodexAuthJsonAsync));
        target.Add(MenuItemAsync("🚀 从 Cockpit Tools 导入 Codex 账号", HandleImportCodexFromCockpitToolsAsync));

        var exportMenu = new ToolStripMenuItem("导出 auth.json") { Enabled = saved.Count > 0 };
        foreach (var acc in saved) { var captured = acc; exportMenu.DropDownItems.Add(MenuItem(acc.DisplayLabel + "…", () => HandleExportCodexAuthJson(captured))); }
        target.Add(exportMenu);

        target.Add(MenuItemAsync("🌐 浏览器登录新账号 (codex login)…", HandleCodexBrowserLoginAsync));
        target.Add(MenuItemAsync("🔧 修复旧对话跨账号报错并重启桌面端", HandleRepairCodexSessionsAsync));

        if (saved.Count > 1)
        {
            var delMenu = new ToolStripMenuItem("移除已存 Codex 账号");
            foreach (var acc in saved)
            {
                var k = acc.AccountKey;
                delMenu.DropDownItems.Add(MenuItemAsync($"移除 {acc.DisplayLabel}", async () =>
                {
                    CodexAuthVault.RemoveSavedAccount(k, _settings, _appDataOverride);
                    await RefreshAllStatusesAsync(false, feedbackOverride: "已移除该保存的 Codex 账号。");
                }));
            }
            target.Add(delMenu);
        }
    }

    private void PopulateGatewayMenuItems(ToolStripItemCollection target)
    {
        target.Clear();
        var report = _codexStatus;
        if (report is null || report.Config.CustomProviders.Count == 0)
        {
            target.Add(new ToolStripMenuItem("未在 config.toml 中配置网关") { Enabled = false });
            return;
        }
        foreach (var p in report.Config.CustomProviders)
        {
            var current = report.Config.ActiveMode == CodexModeKind.CustomGateway && string.Equals(report.Config.ActiveProviderId, p.Id, StringComparison.OrdinalIgnoreCase);
            var health = report.Gateways.FirstOrDefault(g => g.ProviderId.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
            var id = p.Id;
            target.Add(MenuItemAsync($"{p.DisplayName} ({p.Id}){(health is not null ? $" · {health.StatusText}" : "")}", () => ExecuteCodexSwitchAsync(CodexModeKind.CustomGateway, id), current));
        }
    }

    private async Task ProbeAllCodexAccountsQuotaAsync()
    {
        var saved = CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        if (saved.Count == 0) return;
        SyncFlyout($"正在按需串行检测未冷却 Codex 账号（共 {saved.Count} 个）…");
        int checkedCount = 0, availCount = 0, skippedCount = 0;
        await Task.Run(async () =>
        {
            foreach (var acc in saved)
            {
                if (acc.IsExpired || _cts.IsCancellationRequested) { Interlocked.Increment(ref skippedCount); continue; }
                var cached = CodexQuotaService.GetCachedQuota(acc.AccountKey);
                if (!QuotaRequestGuard.EvaluateAccountProbe("codex", acc.AccountKey, isManual: false, cached?.SampledAtUtc, false, null).Allowed)
                { Interlocked.Increment(ref skippedCount); continue; }
                using var lease = await QuotaRequestGuard.AcquireSerialSlotAsync(_cts.Token).ConfigureAwait(false);
                QuotaRequestGuard.RecordProbeAttempt("codex", acc.AccountKey);
                var snap = await CodexQuotaService.ProbeSavedVaultAccountQuotaAsync(acc.AccountKey, _appDataOverride, _cts.Token).ConfigureAwait(false);
                if (snap is null) continue;
                QuotaRequestGuard.RecordProbeSuccess("codex", acc.AccountKey, _settings);
                Interlocked.Increment(ref checkedCount);
                if (!snap.IsQuotaExhausted && snap.EffectiveFiveHourRemainingPercent is > 0) Interlocked.Increment(ref availCount);
            }
        });
        await RefreshAllStatusesAsync(false, feedbackOverride: $"已串行检测 {checkedCount} 个 Codex 账号（{availCount} 可用，跳过 {skippedCount} 冷却/过期）。");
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
                var choice = WithSuppressAutoClose(() => MessageBox.Show(
                    $"检测到 Codex 会话文件在 {activity.SecondsSinceLastWrite:0} 秒前仍有写入。\n注意：必须重启 Codex 桌面端才能断开旧连接！\n\n【是】立即重启（推荐）  【否】仅写配置  【取消】放弃切换",
                    "需要重启 Codex 桌面端", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning));
                if (choice == DialogResult.Cancel) return;
                if (choice == DialogResult.No) shouldRestart = false;
            }
        }

        _isSwitching = true;
        SyncUiFromStatus("正在切换 Codex 配置并同步进程…");
        try
        {
            string? prefix = null;
            if (savedAccountKey is not null && !CodexAuthVault.TrySelectSavedAccount(savedAccountKey, codexHome, _settings, _appDataOverride, out prefix))
            {
                _isSwitching = false;
                SyncFlyout(prefix);
                return;
            }

            var res = await Task.Run(() => SwitchCoordinator.ExecuteSwitchAsync(
                targetMode, providerId, restartRunningDesktop: shouldRestart, launchDesktopIfClosed: false,
                _settings, _codexHomeOverride, _appDataOverride, validateWithCli: false, probeNetworkAfter: false));

            if (res.Success)
            {
                _lastModeOrAccountSwitchUtc = DateTime.UtcNow;
                _settings.LastAccountOrModeSwitchUtc = _lastModeOrAccountSwitchUtc;
                _settings.TrySave(_appDataOverride);
            }

            _codexStatus = res.UpdatedStatus;
            _isSwitching = false;
            var msg = string.IsNullOrWhiteSpace(prefix) ? res.Message : $"{prefix} {res.Message}";
            SyncUiFromStatus(msg);
            NotifyBalloon(res.Success ? "Codex 模式已切换" : "Codex 模式切换失败", msg,
                res.Success ? (res.NeedsChatGptBrowserLogin ? ToolTipIcon.Warning : ToolTipIcon.Info) : ToolTipIcon.Error, 3000);

            if (targetMode == CodexModeKind.CustomGateway)
                _ = RefreshAllStatusesAsync(probeNetwork: true, feedbackOverride: msg);
            else if (res.Success && !res.NeedsChatGptBrowserLogin)
                _ = RefreshAllStatusesAsync(probeNetwork: false, probeCodexQuotaLive: true, feedbackOverride: msg);
        }
        catch (Exception ex) { _isSwitching = false; SyncUiFromStatus($"切换异常：{ex.Message}"); }
    }

    private void HandleExportCodexAuthJson(SavedChatGptAccount account) => WithSuppressAutoClose(() =>
    {
        using var dlg = new SaveFileDialog { Title = $"导出 Codex 登录凭据 · {account.DisplayLabel}", FileName = "auth.json", Filter = "JSON 凭据文件 (*.json)|*.json", DefaultExt = "json", OverwritePrompt = true, CheckPathExists = true, RestoreDirectory = true };
        if (dlg.ShowDialog() != DialogResult.OK) return 0;
        var ok = CodexAuthVault.TryExportSavedAccount(account.AccountKey, dlg.FileName, CodexConfigService.ResolveCodexHome(_codexHomeOverride), _appDataOverride, out var msg);
        SyncFlyout(msg);
        NotifyBalloon("Codex 凭据导出", msg, ok ? ToolTipIcon.Info : ToolTipIcon.Error, 3500);
        return 0;
    });

    private async Task HandleImportCodexAuthJsonAsync()
    {
        var file = WithSuppressAutoClose(() =>
        {
            using var dlg = new OpenFileDialog { Title = "选择 ChatGPT 登录凭证文件 (auth.json)", Filter = "JSON 凭证文件 (auth.json;*.json)|auth.json;*.json|所有文件 (*.*)|*.*", CheckFileExists = true, RestoreDirectory = true };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
        });
        if (string.IsNullOrWhiteSpace(file)) return;
        var ok = CodexAuthVault.TryImportAuthFile(file, CodexConfigService.ResolveCodexHome(_codexHomeOverride), CodexModeKind.ChatGptAccount, _appDataOverride, out var msg, saveOnly: true);
        await RefreshAllStatusesAsync(false, feedbackOverride: msg);
        NotifyBalloon(ok ? "凭证已导入" : "凭证导入失败", msg, ok ? ToolTipIcon.Info : ToolTipIcon.Error, 3500);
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
            await RefreshAllStatusesAsync(false, feedbackOverride: msg);
            return;
        }
        await RefreshAllStatusesAsync(false, feedbackOverride: msg);
        NotifyBalloon("ChatGPT 账号登录", msg, ToolTipIcon.Info, 3000);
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
            long ticks; try { ticks = File.GetLastWriteTimeUtc(authPath).Ticks; } catch { continue; }
            if (ticks <= beforeTicks) continue;

            var summary = CodexAuthVault.InspectAndSyncBackup(codexHome, _appDataOverride, allowEmbeddedSeed: null, _settings);
            if (!summary.IsLoggedIn) continue;
            if (!string.IsNullOrWhiteSpace(summary.SelectedAccountKey)) _settings.SelectedChatGptAccountKey = summary.SelectedAccountKey;
            _lastModeOrAccountSwitchUtc = DateTime.UtcNow;
            _settings.LastAccountOrModeSwitchUtc = _lastModeOrAccountSwitchUtc;
            _settings.TrySave(_appDataOverride);
            CodexDesktopController.StopCcSwitchProcesses();
            if (_settings.AutoRestartDesktop && CodexDesktopController.IsCodexDesktopRunning())
                await CodexDesktopController.RestartOrLaunchCodexDesktopAsync(false, () => CodexDesktopController.SyncLocalThreadProviders(codexHome, "openai")).ConfigureAwait(false);
            else
                CodexDesktopController.SyncLocalThreadProviders(codexHome, "openai");

            _uiContext.Post(async _ =>
            {
                await RefreshAllStatusesAsync(false, probeCodexQuotaLive: true, feedbackOverride: $"新账号登录成功：{summary.StatusText}");
                NotifyBalloon("新账号已保存并生效", summary.StatusText, ToolTipIcon.Info, 3500);
            }, null);
            return;
        }
    }

    private Task HandleRepairCodexSessionsAsync() => RunBusyAsync("正在解锁历史会话并清理跨账号加密块…", async () =>
    {
        var snap = CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride);
        CodexAuthVault.InspectAndSyncBackup(snap.CodexHome, _appDataOverride, allowEmbeddedSeed: null, _settings);
        var provider = snap.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(snap.ActiveProviderId) ? snap.ActiveProviderId : "openai";
        if (snap.ActiveMode == CodexModeKind.ChatGptAccount) CodexDesktopController.StopCcSwitchProcesses();
        int cleaned = 0;
        var wasRunning = CodexDesktopController.IsCodexDesktopRunning();
        await Task.Run(() => CodexDesktopController.RestartOrLaunchCodexDesktopAsync(false, () => cleaned = CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, provider)));
        return $"已修复 {cleaned} 个会话文件并解除账号绑定。" + (wasRunning ? " 已重启桌面端。" : "");
    });

    private Task HandleManualRestartCodexAsync() => RunBusyAsync("正在启动 / 重启 Codex 桌面端…", async () =>
    {
        var snap = CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride);
        var provider = snap.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(snap.ActiveProviderId) ? snap.ActiveProviderId : "openai";
        if (snap.ActiveMode == CodexModeKind.ChatGptAccount) CodexDesktopController.StopCcSwitchProcesses();
        return (await Task.Run(() => CodexDesktopController.RestartOrLaunchCodexDesktopAsync(true, () => CodexDesktopController.SyncLocalThreadProviders(snap.CodexHome, provider)))).Message;
    });

    // ==================== Shared UI Sync & Pipe ====================

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        ApplyStyleSettingsChanged();
    }

    private void ShowFlyoutAtBestAnchor()
    {
        if (_badgeForm.Visible)
        {
            _flyoutForm.SelectTab(_attachedBadgeApp == SwitcherAppTarget.Antigravity ? FlyoutSectionTab.Antigravity : FlyoutSectionTab.Codex);
            _flyoutForm.ShowAnchored(_badgeForm.Bounds);
        }
        else _flyoutForm.ShowNearCursor();
    }

    private void SyncUiFromStatus(string? feedback = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var activeApp = _flyoutForm.ActiveTab == FlyoutSectionTab.Antigravity ? SwitcherAppTarget.Antigravity : SwitcherAppTarget.Codex;
        var healthy = activeApp == SwitcherAppTarget.Antigravity ? (_agStatus?.IsHealthy ?? false) : (_codexStatus?.IsCurrentModeHealthy ?? true);

        _trayIcon.Icon = TrayIconFactory.GetCachedAppIcon(activeApp, _codexStatus?.Config.ActiveMode ?? CodexModeKind.ChatGptAccount, healthy);
        var tip = activeApp == SwitcherAppTarget.Antigravity && _agStatus is not null
            ? _agStatus.TrayTooltipText
            : _codexStatus?.TrayTooltipText ?? "FTC Switcher · Codex & 反重力多账号切换";
        _trayIcon.Text = tip.Length <= 63 ? tip : tip[..63];

        var running = _instances.Count(i => i.IsRunning);
        _multiInstanceMenuItem.Text = running > 0 ? $"🚀 应用多开管理器 ({running} 运行中)…" : "🚀 应用多开管理器…";

        SyncFlyout(feedback);
        if (_accountManagerForm is { IsDisposed: false }) _accountManagerForm.RefreshState(_agStatus, _codexStatus, feedback);
        _mobileRemoteServer?.NotifyStateChanged();
        TrackHostWindow();
    }

    private void SyncFlyout(string? feedback = null)
    {
        var (cxU, agU) = GetCachedFlyoutUsage(_settings.TokenUsageRange);
        var cloudSignedIn = GoogleCloudAuthService.LoadAccount(_appDataOverride) is not null;
        _flyoutForm.BindState(_codexStatus, _settings, _palette, _isSwitching, feedback, _agStatus, _instances, cxU, agU, _mobileRemoteServer?.IsRunning == true, cloudSignedIn);
    }

    private async Task RunWakePipeServerAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var cmd = await StartupElevationService.ListenSingleWakeByteAsync(WakePipeName, token).ConfigureAwait(false);
                if (cmd <= 0 || token.IsCancellationRequested) continue;
                if (cmd == 2)
                    _uiContext.Post(_ => OpenAccountManagerDialog(_settings.LastActiveAppTab == SwitcherAppTarget.Codex ? AccountManagerPlatform.Codex : AccountManagerPlatform.Antigravity), null);
                else if (cmd == 3)
                    _uiContext.Post(_ => OpenCloudSyncDialog(), null);
                else
                    _uiContext.Post(_ => ShowFlyoutAtBestAnchor(), null);
            }
            catch (OperationCanceledException) { break; }
            catch { try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; } }
        }
    }

    internal True3D.StageQualityGovernor StageQualityGovernor => _stageQualityGovernor;
    internal Companion.MeetingModeController MeetingMode => _meetingMode;
    internal Companion.AetherCompanionRuntime? AetherRuntime => _aetherRuntime;

    private Companion.AetherCompanionRuntime EnsureAetherRuntime()
    {
        if (_aetherRuntime is { IsDisposed: false })
            return _aetherRuntime;

        var runtime = new Companion.AetherCompanionRuntime(new Companion.AetherCompanionRuntimeOptions(
            InitialRemoteControlEnabled: _mobileRemoteServer?.IsRunning == true,
            StageRouterOptions: new True3D.StageBackendRouterOptions(MeetingController: _meetingMode),
            OnHideAllTopMostWindows: () =>
            {
                try
                {
                    True3D.PerformanceStage.Stop();
                    True3D.DesktopVfxStage.AbortActiveStage();
                    _companionBubble?.Hide();
                    _badgeForm.Hide();
                }
                catch { }
            }));
        if (_meetingMode.IsActive)
            runtime.SetMeetingMode(true, "托盘会议模式同步");
        _aetherRuntime = runtime;
        return runtime;
    }

    internal Companion.MeetingExitSummary? SetMeetingMode(bool active, string? reason = null)
    {
        if (_meetingModeMenuItem.Checked != active)
            _meetingModeMenuItem.Checked = active;
        if (active)
        {
            if (_aetherRuntime is { IsDisposed: false } rt)
                rt.SetMeetingMode(true, reason);
            else
                _meetingMode.Enter(reason);
            True3D.PerformanceStage.Stop();
            True3D.DesktopVfxStage.AbortActiveStage();
            _companionBubble?.Hide();
            _badgeForm.Hide();
            return null;
        }

        var summary = _aetherRuntime is { IsDisposed: false } activeRt
            ? activeRt.SetMeetingMode(false, reason).ExitSummary
            : _meetingMode.Exit();
        if (!_antiCheatSuppressed)
            TrackHostWindow();
        return summary;
    }

    internal bool SetLocalOtlpReceiverEnabled(bool enabled, out string message, int port = LocalOtlpEventReceiver.DefaultPort)
    {
        if (!enabled)
        {
            _localOtlpReceiver?.Dispose();
            _localOtlpReceiver = null;
            _aetherRuntime?.Dispose();
            _aetherRuntime = null;
            message = "本地 OTLP/Hook 接收器已关闭。";
            return true;
        }
        _localOtlpReceiver ??= new LocalOtlpEventReceiver(_companionEvents);
        return _localOtlpReceiver.Start(port, out message);
    }

    private void ExitCleanly() { Dispose(true); ExitThread(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            ScreenshotAiDiagnoseService.ErrorDiagnosedForBugSlash -= OnErrorDiagnosedForBugSlash;
            True3D.PerformanceStage.Stop();
            True3D.DesktopVfxStage.AbortActiveStage();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _cts.Cancel();
            if (_sessionsWatcher is not null) { try { _sessionsWatcher.EnableRaisingEvents = false; } catch { } _sessionsWatcher.Dispose(); _sessionsWatcher = null; }
            _winEventTracker.Dispose();
            foreach (var t in new[] { _fallbackWindowTimer, _statusPollTimer, _rolloutDebounceTimer, _idleMemoryTrimTimer }) { t.Stop(); t.Dispose(); }
            if (_startupCloudSyncTimer is not null) { _startupCloudSyncTimer.Stop(); _startupCloudSyncTimer.Dispose(); _startupCloudSyncTimer = null; }
            if (_pulseTimer is not null) { _pulseTimer.Stop(); _pulseTimer.Dispose(); _pulseTimer = null; }
            _audioPulseService?.Dispose();
            _audioPulseService = null;
            _skillHotkeyWindow?.Dispose();
            _skillHotkeyWindow = null;
            _taskbarWatcher?.Dispose();
            _taskbarWatcher = null;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            TrayIconFactory.DisposeCachedIcons();
            _badgeContextMenu.Dispose();
            _popupMenu.Dispose();
            _menu.Dispose();
            _flyoutForm.Dispose();
            _badgeForm.Dispose();
            foreach (Form? f in new Form?[] { _geminiRelayForm, _mobileRemoteForm, _styleStudioForm, _tokenUsageForm, _accountManagerForm, _cloudSyncForm, _forgeWorkshopForm, _aetherControlCenterForm, _companionBubble, _activeRadialWheel })
                try { f?.Close(); f?.Dispose(); } catch { }
            _screenshotPinManager?.Dispose();
            _screenshotPinManager = null;
            _localOtlpReceiver?.Dispose();
            _localOtlpReceiver = null;
            _aetherRuntime?.Dispose();
            _aetherRuntime = null;
            _mobileRemoteServer?.Dispose();
            _mobileAgents?.Dispose();
            _geminiMcpServer?.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
