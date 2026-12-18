using System.Drawing.Drawing2D;
using System.Text;
using FtcSwitcher.Agents;
using FtcSwitcher.Memory;
using FtcSwitcher.True3D;
using FtcSwitcher.Voice;

namespace FtcSwitcher.Companion;

/// <summary>
/// Optional dependency bag for <see cref="AetherControlCenterForm"/>.
/// Any omitted component is created locally with safe default-OFF, zero-GPU, zero-network settings
/// and disposed together with the form; caller-supplied components remain caller-owned.
/// </summary>
internal sealed class AetherControlCenterServices
{
    public StageBackendRouter? StageRouter { get; init; }
    public CompanionEventAggregator? EventAggregator { get; init; }
    public LocalOtlpEventReceiver? OtlpReceiver { get; init; }
    public GitRepoActivityWatcher? GitWatcher { get; init; }
    public SmtcMediaMonitor? SmtcMonitor { get; init; }
    public CompanionWindowWatchGuard? WindowWatchGuard { get; init; }
    public VoiceSessionController? VoiceController { get; init; }
    public VoiceHardwareProfile? VoiceHardwareProfile { get; init; }
    public VoiceModelInventory? VoiceModelInventory { get; init; }
    public MemoryTierGovernanceStore? MemoryStore { get; init; }
    public WorkRuleGuard? WorkRuleGuard { get; init; }
    public bool InitialRemoteControlEnabled { get; init; }
    public bool IsExistingUser { get; init; }
    public CompanionMode? PersistedMode { get; init; }
    public bool AnimateEntrance { get; init; }
}

/// <summary>
/// Unified Project AETHER Companion &amp; Stage Control Center UI.
/// Inherits <see cref="ModernFormBase"/>, honors <see cref="SwitcherPalette"/> light/dark themes,
/// strictly avoids GDI handle leaks via <see cref="UiPaintCache"/>, and organizes all governance entry points
/// into 4 tabs:
/// <list type="number">
///   <item>Mode &amp; Meeting Master Control (4 modes, live capability matrix, one-click meeting hide, independent remote switch).</item>
///   <item>Stage Quality &amp; Backend Routing (00 §3.3 status bar, 5 mandatory actions, active backend, circuit-breaker history, local calibration).</item>
///   <item>Zero-Intrusion Signals &amp; Single-Window Watch (default-OFF OTLP loopback + read-only Hook snippets, .git, SMTC, WGC watch guard).</item>
///   <item>Voice, Three-Tier Memory &amp; Work-Rule Safety (default-OFF PTT voice, 3-tier memory + tombstone delete, read-only Diff preview &amp; token confirm).</item>
/// </list>
/// </summary>
internal sealed class AetherControlCenterForm : ModernFormBase
{
    private readonly StageBackendRouter _router;
    private readonly bool _ownsRouter;
    private readonly CompanionEventAggregator _eventAggregator;
    private readonly LocalOtlpEventReceiver _otlpReceiver;
    private readonly bool _ownsOtlpReceiver;
    private readonly GitRepoActivityWatcher? _gitWatcher;
    private readonly SmtcMediaMonitor _smtcMonitor;
    private readonly CompanionWindowWatchGuard _windowWatchGuard;
    private readonly bool _ownsWindowWatchGuard;
    private readonly VoiceSessionController _voiceController;
    private readonly VoiceHardwareProfile _voiceHardware;
    private readonly VoiceModelInventory _voiceInventory;
    private readonly MemoryTierGovernanceStore _memoryStore;
    private readonly WorkRuleGuard _workRuleGuard;

    private CompanionExplicitConsents _consents = CompanionExplicitConsents.None;
    private MeetingExitSummary? _lastMeetingExit;
    private OptInHookSnippet? _lastHookSnippet;
    private WorkRuleDiffProposal? _pendingWorkRuleProposal;
    private string _lastMemoryExportJson = string.Empty;
    private int _activeTab;
    private bool _suppressUiEvents;

    // Top navigation & footer
    private readonly Panel[] _tabPages = new Panel[4];
    private readonly ModernRoundedButton[] _tabButtons = new ModernRoundedButton[4];
    private readonly Label _footerStatusLbl = new();

    // Tab 0: Mode & Meeting Control
    private readonly ModernRoundedButton[] _modeButtons = new ModernRoundedButton[4];
    private readonly Label _modeSummaryLbl = new();
    private readonly CheckBox _chkConsentSensors = new();
    private readonly CheckBox _chkConsentScreen = new();
    private readonly CheckBox _chkConsentVoice = new();
    private readonly CheckBox _chkConsentToolWrite = new();
    private readonly CheckBox _chkConsentEgress = new();
    private readonly CheckBox _chkConsentCloudGen = new();
    private readonly CheckBox _chkConsentPublish = new();
    private readonly ModernRoundedButton _meetingToggleBtn;
    private readonly Label _meetingStatusLbl = new();
    private readonly Label _meetingExitLbl = new();
    private readonly CheckBox _remoteControlIndependentCheck = new();
    private readonly Label _remoteControlNoticeLbl = new();
    private readonly ListView _allowedCapabilitiesList = new();
    private readonly ListView _deniedCapabilitiesList = new();

    // Tab 1: Stage Quality & Backend Routing
    private readonly Panel _stageBannerPanel = new();
    private readonly Label _stageStatusBannerLbl = new();
    private readonly Label _stageMetaLineLbl = new();
    private readonly ModernRoundedButton _btnStaticFirst;
    private readonly ModernRoundedButton _btnAutoQuality;
    private readonly ComboBox _qualityCapCombo = new();
    private readonly ModernRoundedButton _btnRedetect;
    private readonly ModernRoundedButton _btnPauseCompanion;
    private readonly Label _activeBackendLbl = new();
    private readonly ComboBox _backendPrefCombo = new();
    private readonly ModernRoundedButton _btnApplyBackendPref;
    private readonly ListView _circuitStatusList = new();
    private readonly Label _calibrationSummaryLbl = new();
    private readonly Label _calibrationLocalOnlyBadgeLbl = new();
    private readonly Label _guardSpatialSummaryLbl = new();
    private readonly ListView _fallbackHistoryList = new();

    // Tab 2: Signals & Single-Window Watch
    private readonly Label _otlpStatusLbl = new();
    private readonly NumericUpDown _otlpPortUpDown = new();
    private readonly ModernRoundedButton _btnToggleOtlp;
    private readonly ComboBox _hookAgentCombo = new();
    private readonly ModernRoundedButton _btnGenerateSnippet;
    private readonly ModernRoundedButton _btnCopySnippet;
    private readonly Label _hookTargetHintLbl = new();
    private readonly Label _hookReadOnlyBadgeLbl = new();
    private readonly TextBox _hookSnippetBox = new();
    private readonly Label _gitWatcherStatusLbl = new();
    private readonly Label _smtcStatusLbl = new();
    private readonly Label _smtcPrivacyBadgeLbl = new();
    private readonly ModernRoundedButton _btnRefreshSmtc;
    private readonly Label _watchStateLbl = new();
    private readonly Label _watchBoundLbl = new();
    private readonly Label _watchLightLbl = new();
    private readonly Label _watchSensitiveRulesLbl = new();
    private readonly ModernRoundedButton _btnRevokeWatch;

    // Tab 3: Voice, Memory & Work-Rule Safety
    private readonly Label _voiceSecurityBannerLbl = new();
    private readonly Label _voiceStatusLbl = new();
    private readonly ComboBox _voiceModeCombo = new();
    private readonly ComboBox _voiceOutputCombo = new();
    private readonly ModernRoundedButton _btnToggleVoice;
    private readonly ModernRoundedButton _btnMuteVoice;
    private readonly ModernRoundedButton _btnStopVoice;
    private readonly Label _voiceTierSelectionLbl = new();
    private readonly CheckBox _chkMemGlobal = new();
    private readonly CheckBox _chkMemSession = new();
    private readonly CheckBox _chkMemWorkspace = new();
    private readonly CheckBox _chkMemLongTerm = new();
    private readonly ComboBox _memTierFilterCombo = new();
    private readonly Label _memStatsLbl = new();
    private readonly ListView _memListView = new();
    private readonly ModernRoundedButton _btnMemExport;
    private readonly ModernRoundedButton _btnMemDelete;
    private readonly ModernRoundedButton _btnMemEndSession;
    private readonly TextBox _memPreviewBox = new();
    private readonly Label _workRuleNoAutoWritebackLbl = new();
    private readonly ComboBox _workRuleTargetCombo = new();
    private readonly TextBox _workRulePathBox = new();
    private readonly TextBox _workRuleProposedBox = new();
    private readonly ModernRoundedButton _btnPreviewWorkRuleDiff;
    private readonly ModernRoundedButton _btnApplyWorkRuleDiff;
    private readonly TextBox _workRuleDiffBox = new();
    private readonly CheckBox _workRuleExplicitConfirmCheck = new();
    private readonly Label _workRuleTokenDisplayLbl = new();
    private readonly TextBox _workRuleConfirmTokenBox = new();
    private readonly Label _workRuleStatusLbl = new();

    private readonly List<Panel> _cardPanels = new();
    private readonly List<Label> _accentBannerLabels = new();

    public AetherControlCenterForm(
        SwitcherPalette? palette = null,
        UiCornerStyle cornerStyle = UiCornerStyle.CuteRound,
        AetherControlCenterServices? services = null)
        : base(palette ?? SwitcherPalette.Dark)
    {
        services ??= new AetherControlCenterServices();

        CornerStyle = cornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(cornerStyle);
        AnimateEntrance = services.AnimateEntrance;
        ShowInTaskbar = true;
        DragHeaderHeight = 60;
        Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        Text = "FTC Switcher · Project AETHER 控制中心";
        ClientSize = new Size(S(980), S(760));

        var initialModeRes = CompanionModePolicy.ResolveInitialMode(new CompanionModeMigrationInput(
            IsExistingUser: services.IsExistingUser,
            PersistedMode: services.PersistedMode));

        if (services.StageRouter is not null)
        {
            _router = services.StageRouter;
            _ownsRouter = false;
        }
        else
        {
            _router = new StageBackendRouter(new StageBackendRouterOptions(
                InitialCompanionMode: initialModeRes.ResolvedMode,
                InitialRemoteControlEnabled: services.InitialRemoteControlEnabled));
            _ownsRouter = true;
        }

        _eventAggregator = services.EventAggregator ?? new CompanionEventAggregator();
        if (services.OtlpReceiver is not null)
        {
            _otlpReceiver = services.OtlpReceiver;
            _ownsOtlpReceiver = false;
        }
        else
        {
            _otlpReceiver = new LocalOtlpEventReceiver(_eventAggregator);
            _ownsOtlpReceiver = true;
        }

        _gitWatcher = services.GitWatcher;
        _smtcMonitor = services.SmtcMonitor ?? new SmtcMediaMonitor();

        if (services.WindowWatchGuard is not null)
        {
            _windowWatchGuard = services.WindowWatchGuard;
            _ownsWindowWatchGuard = false;
        }
        else
        {
            _windowWatchGuard = new CompanionWindowWatchGuard();
            _ownsWindowWatchGuard = true;
        }

        _voiceController = services.VoiceController ?? new VoiceSessionController();
        _voiceHardware = services.VoiceHardwareProfile ?? InferVoiceHardwareFromCalibration(_router.LocalCalibration, _router.IsSoftwareRendering);
        _voiceInventory = services.VoiceModelInventory ?? VoiceModelInventory.Empty;
        _memoryStore = services.MemoryStore ?? new MemoryTierGovernanceStore();
        _workRuleGuard = services.WorkRuleGuard ?? new WorkRuleGuard();

        // Create themed modern buttons
        _meetingToggleBtn = MakeFlatButton("一键开启会议/演示模式", true, Palette.WarningDot);
        _btnStaticFirst = MakeFlatButton("静态优先");
        _btnAutoQuality = MakeFlatButton("自动");
        _btnRedetect = MakeFlatButton("重新检测");
        _btnPauseCompanion = MakeFlatButton("暂停伴侣");
        _btnApplyBackendPref = MakeFlatButton("应用偏好", true, Palette.AccentAntigravity);
        _btnToggleOtlp = MakeFlatButton("启动回环接收器", true, Palette.AccentAntigravity);
        _btnGenerateSnippet = MakeFlatButton("生成只读片段", true, Palette.AccentGateway);
        _btnCopySnippet = MakeFlatButton("复制片段");
        _btnRefreshSmtc = MakeFlatButton("刷新媒体状态");
        _btnRevokeWatch = MakeFlatButton("撤销授权并归零缓冲", danger: true);
        _btnToggleVoice = MakeFlatButton("开启语音", true, Palette.AccentAntigravity);
        _btnMuteVoice = MakeFlatButton("静音");
        _btnStopVoice = MakeFlatButton("停止退文字");
        _btnMemExport = MakeFlatButton("脱敏导出 JSON", true, Palette.AccentGateway);
        _btnMemDelete = MakeFlatButton("不可逆墓碑删除", danger: true);
        _btnMemEndSession = MakeFlatButton("清空临时层");
        _btnPreviewWorkRuleDiff = MakeFlatButton("生成只读 Diff 预览", true, Palette.AccentAntigravity);
        _btnApplyWorkRuleDiff = MakeFlatButton("验证令牌并写入", danger: true);

        BuildUi();
        HookEvents();

        // Pre-populate read-only Hook snippet preview (does not start listener or touch any files).
        _lastHookSnippet = AgentHookNormalizers.GenerateOptInHookSnippet(SupportedAgentKind.Codex, GetEffectiveOtlpPort());
        SelectTab(0);
        RefreshAllViews();
    }

    // ==================== Inspectable State Properties ====================

    public int ActiveTabIndex => _activeTab;
    public StageBackendRouter Router => _router;
    public MemoryTierGovernanceStore MemoryStore => _memoryStore;
    public WorkRuleGuard WorkRuleGuard => _workRuleGuard;
    public VoiceSessionController VoiceController => _voiceController;
    public CompanionWindowWatchGuard WindowWatchGuard => _windowWatchGuard;
    public LocalOtlpEventReceiver OtlpReceiver => _otlpReceiver;
    public CompanionMode CurrentCompanionMode => _router.CompanionMode;
    public bool IsMeetingModeActive => _router.IsMeetingMode;
    public bool IsDarkTheme => Palette.IsDark;
    public StageSettingsViewModel CurrentStageSettingsViewModel => _router.GetSettingsViewModel();
    public IReadOnlyDictionary<CompanionCapability, CapabilityDecision> CurrentCapabilityMatrix =>
        CompanionModePolicy.BuildCapabilityMatrix(_router.CompanionMode, _consents, _router.IsMeetingMode);
    public string StageStatusSummaryText => _stageStatusBannerLbl.Text;
    public string CurrentActiveBackendLabel => _activeBackendLbl.Text;
    public string CurrentHookSnippetText => _hookSnippetBox.Text;
    public string CurrentWorkRuleDiffText => _workRuleDiffBox.Text;
    public string CurrentConfirmationTokenHint => _pendingWorkRuleProposal?.ComputeConfirmationToken() ?? string.Empty;
    public string VoiceSecurityNoticeText => _voiceSecurityBannerLbl.Text;
    public string WorkRuleNoAutoWritebackNoticeText => _workRuleNoAutoWritebackLbl.Text;
    public string LastMemoryExportJson => _lastMemoryExportJson;
    public WorkRuleDiffProposal? PendingWorkRuleProposal => _pendingWorkRuleProposal;
    public OptInHookSnippet? LastGeneratedHookSnippet => _lastHookSnippet;

    // ==================== Public / Internal Testable Control Methods ====================

    public void SelectTab(int index)
    {
        _activeTab = Math.Clamp(index, 0, _tabPages.Length - 1);
        for (int i = 0; i < _tabPages.Length; i++)
        {
            bool active = i == _activeTab;
            _tabPages[i].Visible = active;
            _tabButtons[i].IsPrimary = active;
            _tabButtons[i].AccentOverride = Palette.AccentAntigravity;
        }
        RefreshFooter();
    }

    public StageRunStateDecision SelectCompanionMode(CompanionMode mode)
    {
        var decision = _router.SetCompanionMode(mode);
        RefreshModeAndMeetingTab();
        RefreshStageTab();
        RefreshFooter();
        return decision;
    }

    public MeetingModeSnapshot ToggleMeetingMode(bool? enabled = null)
    {
        bool target = enabled ?? !_router.IsMeetingMode;
        if (target)
        {
            var snap = _router.EnterMeetingMode("用户从控制中心开启会议/演示模式");
            _windowWatchGuard.SetMeetingMode(true);
            _voiceController.SetMeetingMode(true);
            RefreshAllViews();
            return snap;
        }
        else
        {
            _lastMeetingExit = _router.ExitMeetingMode();
            _windowWatchGuard.SetMeetingMode(false);
            _voiceController.SetMeetingMode(false);
            RefreshAllViews();
            return _router.MeetingController.GetSnapshot();
        }
    }

    public StageGovernorDecision ClickStaticFirst()
    {
        var decision = _router.ApplyStaticFirst();
        RefreshStageTab();
        RefreshFooter();
        return decision;
    }

    public StageGovernorDecision ClickAutoQuality()
    {
        var decision = _router.ApplyAutoQuality();
        RefreshStageTab();
        RefreshFooter();
        return decision;
    }

    public StageGovernorDecision SetUserMaxTier(StageQualityTier? maxTier)
    {
        var decision = _router.ApplyUserMaxTier(maxTier);
        RefreshStageTab();
        RefreshFooter();
        return decision;
    }

    public StageRedetectResult ClickRedetect(
        LocalDeviceCalibration? calibration = null,
        bool? isSoftwareRendering = null)
    {
        var res = _router.TriggerRedetect(calibration, isSoftwareRendering);
        RefreshStageTab();
        RefreshFooter();
        return res;
    }

    public StageRunStateDecision ClickPauseOrResumeCompanion()
    {
        var decision = _router.IsUserPaused
            ? _router.ResumeCompanion()
            : _router.PauseCompanion("用户从控制中心暂停伴侣");
        RefreshStageTab();
        RefreshFooter();
        return decision;
    }

    public StageRouteSwitchResult SelectBackendPreference(StageBackendPreference preference)
    {
        var result = _router.SwitchBackendPreference(preference);
        RefreshStageTab();
        RefreshFooter();
        return result;
    }

    public OptInHookSnippet GenerateHookSnippetFor(SupportedAgentKind agentKind, int? portOverride = null)
    {
        int port = portOverride ?? GetEffectiveOtlpPort();
        var snippet = AgentHookNormalizers.GenerateOptInHookSnippet(agentKind, port);
        _lastHookSnippet = snippet;

        _suppressUiEvents = true;
        try
        {
            int idx = (int)agentKind;
            if (idx >= 0 && idx < _hookAgentCombo.Items.Count)
                _hookAgentCombo.SelectedIndex = idx;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        RefreshSignalsTab();
        return snippet;
    }

    public string ExportRedactedMemoryJson(bool syncableOnly = true)
    {
        _lastMemoryExportJson = _memoryStore.ExportJson(syncableOnly: syncableOnly, includeSession: !syncableOnly);
        _memPreviewBox.Text = _lastMemoryExportJson;
        RefreshMemoryView();
        return _lastMemoryExportJson;
    }

    public MemoryOperationResult<MemoryTombstone> DeleteMemoryEntry(string id, string reason = "user-deleted-via-control-center")
    {
        var res = _memoryStore.Delete(id, reason);
        _memPreviewBox.Text = res.Success
            ? $"已执行不可逆墓碑删除：{id}（状态：{res.Message}，当前墓碑数：{_memoryStore.GetTombstones(includeSession: true).Count}）"
            : $"删除失败：{res.Message}";
        RefreshMemoryView();
        return res;
    }

    public WorkRuleDiffProposal CreateWorkRuleDiffPreview(
        string targetFilePath,
        string proposedContent,
        string? reason = null)
    {
        var proposal = _workRuleGuard.CreateDiffProposal(targetFilePath, proposedContent, reason);
        _pendingWorkRuleProposal = proposal;

        _suppressUiEvents = true;
        try
        {
            _workRulePathBox.Text = proposal.TargetFilePath;
            _workRuleProposedBox.Text = proposal.ProposedContent;
            _workRuleExplicitConfirmCheck.Checked = false;
            _workRuleConfirmTokenBox.Text = string.Empty;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        RefreshWorkRuleView();
        return proposal;
    }

    public WorkRuleApplyResult ApplyPendingWorkRuleProposal(string? confirmationToken, bool userExplicitlyConfirmed)
    {
        var result = _workRuleGuard.ApplyDiffProposal(_pendingWorkRuleProposal, confirmationToken, userExplicitlyConfirmed);
        _workRuleStatusLbl.Text = result.Success
            ? $"✓ {result.Message}（SHA-256: {ShortHash(result.WrittenSha256)}）"
            : $"✗ [{result.Error}] {result.Message}";
        if (result.Success)
            _pendingWorkRuleProposal = null;
        RefreshWorkRuleView();
        return result;
    }

    public override void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        base.ApplyStyleUpdate(palette, cornerStyle, opacityPercent);

        for (int i = 0; i < _tabPages.Length; i++)
        {
            _tabPages[i].BackColor = Palette.Surface;
            _tabButtons[i].AccentOverride = Palette.AccentAntigravity;
            _tabButtons[i].IsPrimary = i == _activeTab;
        }

        foreach (var card in _cardPanels)
        {
            card.BackColor = Palette.Surface;
            card.Invalidate();
        }

        _stageBannerPanel.BackColor = Palette.GetActiveCardBackground(Palette.AccentAntigravity);
        _stageBannerPanel.Invalidate();
        _footerStatusLbl.ForeColor = Palette.TextSecondary;
        _footerStatusLbl.BackColor = Palette.Surface;
        _otlpPortUpDown.BackColor = Palette.CardBackground;
        _otlpPortUpDown.ForeColor = Palette.TextPrimary;

        foreach (var lbl in _accentBannerLabels)
        {
            lbl.BackColor = Palette.GetSoftTint(Palette.WarningDot);
            lbl.ForeColor = Palette.TextPrimary;
        }

        RefreshAllViews();
    }

    // ==================== UI Construction ====================

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        Controls.Add(CreateModernHeader(
            "Project AETHER · 伴侣与舞台控制中心",
            "四模式边界 · 00 §3.3 画质与后端路由 · 零侵入回环信号与单窗陪看 · 语音/记忆/工作规则安全",
            Palette.AccentAntigravity,
            heightDip: 60));

        int pad = S(18);
        int tabTop = S(68);
        int tabH = S(32);
        int gap = S(8);
        int tabW = (ClientSize.Width - pad * 2 - gap * 3) / 4;
        string[] tabLabels =
        [
            "1. 模式与会议总控",
            "2. 舞台画质与后端路由",
            "3. 零侵入信号与单窗陪看",
            "4. 语音 · 记忆 · 规则安全"
        ];

        int pageTop = tabTop + tabH + S(10);
        int footerH = S(26);
        int pageH = ClientSize.Height - pageTop - footerH - S(10);
        int pageW = ClientSize.Width - pad * 2;

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            var btn = MakeFlatButton(tabLabels[i]);
            btn.Bounds = new Rectangle(pad + i * (tabW + gap), tabTop, tabW, tabH);
            btn.Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi);
            btn.Click += (_, _) => SelectTab(idx);
            _tabButtons[i] = btn;
            Controls.Add(btn);

            var page = new Panel
            {
                Bounds = new Rectangle(pad, pageTop, pageW, pageH),
                BackColor = Palette.Surface,
                Tag = "themed_surface",
                Visible = false
            };
            _tabPages[i] = page;
            Controls.Add(page);
        }

        _footerStatusLbl.Bounds = new Rectangle(pad, ClientSize.Height - footerH - S(4), pageW, footerH);
        _footerStatusLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _footerStatusLbl.ForeColor = Palette.TextSecondary;
        _footerStatusLbl.BackColor = Palette.Surface;
        _footerStatusLbl.Tag = "themed_sub";
        _footerStatusLbl.UseMnemonic = false;
        Controls.Add(_footerStatusLbl);

        BuildModeAndMeetingTab(_tabPages[0]);
        BuildStageQualityAndRoutingTab(_tabPages[1]);
        BuildSignalsAndWatchTab(_tabPages[2]);
        BuildVoiceMemoryAndRulesTab(_tabPages[3]);
    }

    // ---------- Tab 0: Mode & Meeting Master Control ----------

    private void BuildModeAndMeetingTab(Panel page)
    {
        int w = page.Width;
        int y = 0;

        // Card 1: 4-Mode switcher + granular opt-in consents
        var modeCard = MakeCardPanel(0, y, w, S(138));
        page.Controls.Add(modeCard);
        int cx = S(14), cy = S(10), cw = w - S(28);
        modeCard.Controls.Add(SecLbl("运行模式切换（00 §2 · 新用户默认纯工具，关闭伴侣亦有完整工作流）", cx, cy));
        cy += S(24);

        CompanionMode[] modes =
        [
            CompanionMode.PureTool,
            CompanionMode.QuietCompanion,
            CompanionMode.InteractiveCompanion,
            CompanionMode.Creator
        ];
        int btnGap = S(8);
        int btnW = (cw - btnGap * 3) / 4;
        for (int i = 0; i < 4; i++)
        {
            var mode = modes[i];
            var btn = MakeFlatButton(CompanionModePolicy.FormatModeName(mode));
            btn.Bounds = new Rectangle(cx + i * (btnW + btnGap), cy, btnW, S(30));
            btn.Click += (_, _) => SelectCompanionMode(mode);
            _modeButtons[i] = btn;
            modeCard.Controls.Add(btn);
        }
        cy += S(36);

        _modeSummaryLbl.Bounds = new Rectangle(cx, cy, cw, S(22));
        _modeSummaryLbl.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
        _modeSummaryLbl.ForeColor = Palette.TextSecondary;
        _modeSummaryLbl.BackColor = Color.Transparent;
        _modeSummaryLbl.Tag = "themed_sub";
        _modeSummaryLbl.UseMnemonic = false;
        modeCard.Controls.Add(_modeSummaryLbl);
        cy += S(24);

        CheckBox[] consentBoxes =
        [
            ConfigureCheckBox(_chkConsentSensors, "传感器"),
            ConfigureCheckBox(_chkConsentScreen, "单窗屏幕采样"),
            ConfigureCheckBox(_chkConsentVoice, "语音输入"),
            ConfigureCheckBox(_chkConsentToolWrite, "工具写入"),
            ConfigureCheckBox(_chkConsentEgress, "资料外发"),
            ConfigureCheckBox(_chkConsentCloudGen, "云端生成"),
            ConfigureCheckBox(_chkConsentPublish, "社区发布")
        ];
        int colW = cw / consentBoxes.Length;
        for (int i = 0; i < consentBoxes.Length; i++)
        {
            consentBoxes[i].Bounds = new Rectangle(cx + i * colW, cy, colW - S(4), S(24));
            consentBoxes[i].CheckedChanged += (_, _) => OnConsentCheckChanged();
            modeCard.Controls.Add(consentBoxes[i]);
        }

        y += S(148);

        // Card 2: One-Click Meeting Mode + Independent Remote Control Switch
        var meetingCard = MakeCardPanel(0, y, w, S(128));
        page.Controls.Add(meetingCard);
        int leftW = (cw - S(16)) * 60 / 100;
        int rightX = cx + leftW + S(16);
        int rightW = cw - leftW - S(16);

        meetingCard.Controls.Add(SecLbl("一键会议 / 演示隐藏模式（瞬间进入 S3，退出绝不连播积压）", cx, S(10)));
        PlaceBtnIn(meetingCard, _meetingToggleBtn, cx, S(36), S(236), S(32), () => ToggleMeetingMode());

        _meetingStatusLbl.Bounds = new Rectangle(cx + S(246), S(38), leftW - S(246), S(30));
        _meetingStatusLbl.Font = UiPaintCache.PixelFont(11.4, true, DeviceDpi);
        _meetingStatusLbl.ForeColor = Palette.TextPrimary;
        _meetingStatusLbl.BackColor = Color.Transparent;
        _meetingStatusLbl.Tag = "themed_title";
        _meetingStatusLbl.UseMnemonic = false;
        meetingCard.Controls.Add(_meetingStatusLbl);

        _meetingExitLbl.Bounds = new Rectangle(cx, S(76), leftW, S(40));
        _meetingExitLbl.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        _meetingExitLbl.ForeColor = Palette.TextSecondary;
        _meetingExitLbl.BackColor = Color.Transparent;
        _meetingExitLbl.Tag = "themed_sub";
        _meetingExitLbl.UseMnemonic = false;
        meetingCard.Controls.Add(_meetingExitLbl);

        meetingCard.Controls.Add(SecLbl("远控独立总开关", rightX, S(10)));
        ConfigureCheckBox(_remoteControlIndependentCheck, "启用既有远程控制服务（独立开关）");
        _remoteControlIndependentCheck.Bounds = new Rectangle(rightX, S(38), rightW, S(24));
        _remoteControlIndependentCheck.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _router.MeetingController.SetRemoteControlEnabled(_remoteControlIndependentCheck.Checked);
            RefreshModeAndMeetingTab();
            RefreshStageTab();
        };
        meetingCard.Controls.Add(_remoteControlIndependentCheck);

        _remoteControlNoticeLbl.Bounds = new Rectangle(rightX, S(66), rightW, S(50));
        _remoteControlNoticeLbl.Font = UiPaintCache.PixelFont(10.4, false, DeviceDpi);
        _remoteControlNoticeLbl.ForeColor = Palette.TextSecondary;
        _remoteControlNoticeLbl.BackColor = Color.Transparent;
        _remoteControlNoticeLbl.Tag = "themed_sub";
        _remoteControlNoticeLbl.UseMnemonic = false;
        meetingCard.Controls.Add(_remoteControlNoticeLbl);

        y += S(138);

        // Card 3: Live Capability Matrix (Allowed vs Denied)
        int matrixH = Math.Max(S(240), page.Height - y);
        var matrixCard = MakeCardPanel(0, y, w, matrixH);
        page.Controls.Add(matrixCard);
        matrixCard.Controls.Add(SecLbl("实时能力矩阵（CompanionModePolicy.BuildCapabilityMatrix）", cx, S(10)));

        int halfListW = (cw - S(12)) / 2;
        int listTop = S(36);
        int listH = matrixH - listTop - S(12);

        ConfigureListView(_allowedCapabilitiesList, [("已启用能力", S(150)), ("说明", Math.Max(S(180), halfListW - S(162)))]);
        _allowedCapabilitiesList.Bounds = new Rectangle(cx, listTop, halfListW, listH);
        matrixCard.Controls.Add(_allowedCapabilitiesList);

        ConfigureListView(_deniedCapabilitiesList, [("已禁用 / 受限能力", S(132)), ("需显式授权", S(74)), ("策略原因", Math.Max(S(140), halfListW - S(218)))]);
        _deniedCapabilitiesList.Bounds = new Rectangle(cx + halfListW + S(12), listTop, halfListW, listH);
        matrixCard.Controls.Add(_deniedCapabilitiesList);
    }

    // ---------- Tab 1: Stage Quality & Backend Routing ----------

    private void BuildStageQualityAndRoutingTab(Panel page)
    {
        int w = page.Width;
        int cx = S(14), cw = w - S(28);
        int y = 0;

        // Card 1: 00 §3.3 Status Bar + 5 Mandatory Actions
        var qualityCard = MakeCardPanel(0, y, w, S(164));
        page.Controls.Add(qualityCard);
        qualityCard.Controls.Add(SecLbl("舞台画质状态与五项用户必留操作（00 §3.3）", cx, S(10)));

        _stageBannerPanel.Bounds = new Rectangle(cx, S(36), cw, S(54));
        _stageBannerPanel.BackColor = Palette.GetActiveCardBackground(Palette.AccentAntigravity);
        _stageBannerPanel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _stageBannerPanel.Width - 1, _stageBannerPanel.Height - 1),
                Palette.GetActiveCardBackground(Palette.AccentAntigravity), Palette.Border, BtnR);
        };
        qualityCard.Controls.Add(_stageBannerPanel);

        _stageStatusBannerLbl.Bounds = new Rectangle(S(12), S(6), cw - S(24), S(24));
        _stageStatusBannerLbl.Font = UiPaintCache.PixelFont(12.6, true, DeviceDpi);
        _stageStatusBannerLbl.ForeColor = Palette.TextPrimary;
        _stageStatusBannerLbl.BackColor = Color.Transparent;
        _stageStatusBannerLbl.Tag = "themed_title";
        _stageStatusBannerLbl.UseMnemonic = false;
        _stageBannerPanel.Controls.Add(_stageStatusBannerLbl);

        _stageMetaLineLbl.Bounds = new Rectangle(S(12), S(30), cw - S(24), S(20));
        _stageMetaLineLbl.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        _stageMetaLineLbl.ForeColor = Palette.TextSecondary;
        _stageMetaLineLbl.BackColor = Color.Transparent;
        _stageMetaLineLbl.Tag = "themed_sub";
        _stageMetaLineLbl.UseMnemonic = false;
        _stageBannerPanel.Controls.Add(_stageMetaLineLbl);

        int actY = S(106);
        int actH = S(32);
        PlaceBtnIn(qualityCard, _btnStaticFirst, cx, actY, S(112), actH, () => ClickStaticFirst());
        PlaceBtnIn(qualityCard, _btnAutoQuality, cx + S(120), actY, S(96), actH, () => ClickAutoQuality());

        var capLbl = Lbl("画质上限：", cx + S(228), actY + S(7));
        qualityCard.Controls.Add(capLbl);

        _qualityCapCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _qualityCapCombo.Items.AddRange(["不限（自动）", "静态", "节能", "均衡", "画质", "旗舰"]);
        _qualityCapCombo.Bounds = new Rectangle(cx + S(296), actY + S(3), S(148), S(26));
        _qualityCapCombo.BackColor = Palette.CardBackground;
        _qualityCapCombo.ForeColor = Palette.TextPrimary;
        _qualityCapCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            StageQualityTier? cap = _qualityCapCombo.SelectedIndex switch
            {
                1 => StageQualityTier.Static,
                2 => StageQualityTier.PowerSaver,
                3 => StageQualityTier.Balanced,
                4 => StageQualityTier.Quality,
                5 => StageQualityTier.Ultra,
                _ => null
            };
            SetUserMaxTier(cap);
        };
        qualityCard.Controls.Add(_qualityCapCombo);

        PlaceBtnIn(qualityCard, _btnRedetect, cx + S(456), actY, S(118), actH, () => ClickRedetect());
        PlaceBtnIn(qualityCard, _btnPauseCompanion, cx + S(584), actY, S(176), actH, () => ClickPauseOrResumeCompanion());

        y += S(174);

        // Middle Row: Backend routing & circuit breakers (Left) + Local Calibration (Right)
        int midH = S(226);
        int halfW = (w - S(12)) / 2;
        var routeCard = MakeCardPanel(0, y, halfW, midH);
        page.Controls.Add(routeCard);

        int rcx = S(12), rcw = halfW - S(24);
        routeCard.Controls.Add(SecLbl("活跃后端与单会话熔断状态（00 §4.2–4.3）", rcx, S(10)));

        _activeBackendLbl.Bounds = new Rectangle(rcx, S(34), rcw, S(24));
        _activeBackendLbl.Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi);
        _activeBackendLbl.ForeColor = Palette.TextPrimary;
        _activeBackendLbl.BackColor = Color.Transparent;
        _activeBackendLbl.Tag = "themed_title";
        _activeBackendLbl.UseMnemonic = false;
        routeCard.Controls.Add(_activeBackendLbl);

        _backendPrefCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _backendPrefCombo.Items.AddRange([
            StageBackendRouter.FormatPreferenceName(StageBackendPreference.Auto),
            StageBackendRouter.FormatPreferenceName(StageBackendPreference.WebView2),
            StageBackendRouter.FormatPreferenceName(StageBackendPreference.NativeD3D11),
            StageBackendRouter.FormatPreferenceName(StageBackendPreference.Rive2D),
            StageBackendRouter.FormatPreferenceName(StageBackendPreference.PngTuber),
            StageBackendRouter.FormatPreferenceName(StageBackendPreference.Static)
        ]);
        _backendPrefCombo.Bounds = new Rectangle(rcx, S(62), rcw - S(104), S(26));
        _backendPrefCombo.BackColor = Palette.CardBackground;
        _backendPrefCombo.ForeColor = Palette.TextPrimary;
        routeCard.Controls.Add(_backendPrefCombo);
        PlaceBtnIn(routeCard, _btnApplyBackendPref, rcx + rcw - S(96), S(61), S(96), S(28), () =>
        {
            var pref = (StageBackendPreference)Math.Clamp(_backendPrefCombo.SelectedIndex, 0, (int)StageBackendPreference.Static);
            SelectBackendPreference(pref);
        });

        ConfigureListView(_circuitStatusList, [("候选路径", S(156)), ("连续失败", S(66)), ("会话状态", Math.Max(S(140), rcw - S(234)))]);
        _circuitStatusList.Bounds = new Rectangle(rcx, S(96), rcw, midH - S(108));
        routeCard.Controls.Add(_circuitStatusList);

        var calCard = MakeCardPanel(halfW + S(12), y, w - halfW - S(12), midH);
        page.Controls.Add(calCard);
        int ccw = calCard.Width - S(24);
        calCard.Controls.Add(SecLbl("本机设备校准与反作弊/Portal Hop 摘要", rcx, S(10)));

        _calibrationLocalOnlyBadgeLbl.Bounds = new Rectangle(rcx, S(34), ccw, S(24));
        _calibrationLocalOnlyBadgeLbl.Font = UiPaintCache.PixelFont(10.6, true, DeviceDpi);
        _calibrationLocalOnlyBadgeLbl.BackColor = Palette.GetSoftTint(Palette.WarningDot);
        _calibrationLocalOnlyBadgeLbl.ForeColor = Palette.TextPrimary;
        _calibrationLocalOnlyBadgeLbl.TextAlign = ContentAlignment.MiddleLeft;
        _calibrationLocalOnlyBadgeLbl.Padding = new Padding(S(8), 0, S(8), 0);
        _calibrationLocalOnlyBadgeLbl.UseMnemonic = false;
        _accentBannerLabels.Add(_calibrationLocalOnlyBadgeLbl);
        calCard.Controls.Add(_calibrationLocalOnlyBadgeLbl);

        _calibrationSummaryLbl.Bounds = new Rectangle(rcx, S(64), ccw, S(84));
        _calibrationSummaryLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _calibrationSummaryLbl.ForeColor = Palette.TextPrimary;
        _calibrationSummaryLbl.BackColor = Color.Transparent;
        _calibrationSummaryLbl.Tag = "themed_title";
        _calibrationSummaryLbl.UseMnemonic = false;
        calCard.Controls.Add(_calibrationSummaryLbl);

        _guardSpatialSummaryLbl.Bounds = new Rectangle(rcx, S(152), ccw, S(64));
        _guardSpatialSummaryLbl.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _guardSpatialSummaryLbl.ForeColor = Palette.TextSecondary;
        _guardSpatialSummaryLbl.BackColor = Color.Transparent;
        _guardSpatialSummaryLbl.Tag = "themed_sub";
        _guardSpatialSummaryLbl.UseMnemonic = false;
        calCard.Controls.Add(_guardSpatialSummaryLbl);

        y += midH + S(10);

        // Bottom Card: Fallback History
        int histH = Math.Max(S(140), page.Height - y);
        var histCard = MakeCardPanel(0, y, w, histH);
        page.Controls.Add(histCard);
        histCard.Controls.Add(SecLbl("熔断与自动回退历史（失败仅重试 1 次，连败本会话停用并自动回落，工具主控不受影响）", cx, S(10)));

        ConfigureListView(_fallbackHistoryList, [
            ("时间 (UTC)", S(128)),
            ("原路径", S(152)),
            ("自动回退至", S(152)),
            ("本会话熔断", S(84)),
            ("原因", Math.Max(S(240), cw - S(528)))
        ]);
        _fallbackHistoryList.Bounds = new Rectangle(cx, S(36), cw, histH - S(48));
        histCard.Controls.Add(_fallbackHistoryList);
    }

    // ---------- Tab 2: Zero-Intrusion Signals & Single-Window Watch ----------

    private void BuildSignalsAndWatchTab(Panel page)
    {
        int w = page.Width;
        int cx = S(14), cw = w - S(28);
        int y = 0;

        // Top Card: Local OTLP / Hook Loopback Receiver + Read-Only Opt-In Hook Snippets
        var otlpCard = MakeCardPanel(0, y, w, S(308));
        page.Controls.Add(otlpCard);
        otlpCard.Controls.Add(SecLbl("本地 OTLP / Hook 回环接收器（默认关闭 · 仅绑定 127.0.0.1 · 绝不自动修改用户代理配置）", cx, S(10)));

        _otlpStatusLbl.Bounds = new Rectangle(cx, S(36), cw - S(300), S(26));
        _otlpStatusLbl.Font = UiPaintCache.PixelFont(11.4, true, DeviceDpi);
        _otlpStatusLbl.ForeColor = Palette.TextPrimary;
        _otlpStatusLbl.BackColor = Color.Transparent;
        _otlpStatusLbl.Tag = "themed_title";
        _otlpStatusLbl.UseMnemonic = false;
        otlpCard.Controls.Add(_otlpStatusLbl);

        otlpCard.Controls.Add(Lbl("端口：", cw - S(280), S(40)));
        _otlpPortUpDown.Minimum = 1024;
        _otlpPortUpDown.Maximum = 65535;
        _otlpPortUpDown.Value = _otlpReceiver.BoundPort is >= 1024 and <= 65535
            ? _otlpReceiver.BoundPort
            : LocalOtlpEventReceiver.DefaultPort;
        _otlpPortUpDown.Bounds = new Rectangle(cw - S(236), S(36), S(78), S(26));
        _otlpPortUpDown.BackColor = Palette.CardBackground;
        _otlpPortUpDown.ForeColor = Palette.TextPrimary;
        otlpCard.Controls.Add(_otlpPortUpDown);

        PlaceBtnIn(otlpCard, _btnToggleOtlp, cw - S(150), S(35), S(162), S(28), HandleToggleOtlpReceiver);

        // Snippet generator row
        otlpCard.Controls.Add(Lbl("目标代理：", cx, S(74)));
        _hookAgentCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _hookAgentCombo.Items.AddRange(["Codex (OTLP/TOML)", "Claude Code (HTTP Hooks)", "Antigravity (OTLP/Env)"]);
        _hookAgentCombo.SelectedIndex = 0;
        _hookAgentCombo.Bounds = new Rectangle(cx + S(74), S(70), S(204), S(26));
        _hookAgentCombo.BackColor = Palette.CardBackground;
        _hookAgentCombo.ForeColor = Palette.TextPrimary;
        _hookAgentCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            GenerateHookSnippetFor((SupportedAgentKind)Math.Clamp(_hookAgentCombo.SelectedIndex, 0, 2));
        };
        otlpCard.Controls.Add(_hookAgentCombo);

        PlaceBtnIn(otlpCard, _btnGenerateSnippet, cx + S(288), S(69), S(124), S(28), () =>
            GenerateHookSnippetFor((SupportedAgentKind)Math.Clamp(_hookAgentCombo.SelectedIndex, 0, 2)));
        PlaceBtnIn(otlpCard, _btnCopySnippet, cx + S(420), S(69), S(98), S(28), HandleCopyHookSnippet);

        _hookReadOnlyBadgeLbl.Bounds = new Rectangle(cx + S(528), S(70), cw - S(528), S(26));
        _hookReadOnlyBadgeLbl.Font = UiPaintCache.PixelFont(10.5, true, DeviceDpi);
        _hookReadOnlyBadgeLbl.BackColor = Palette.GetSoftTint(Palette.WarningDot);
        _hookReadOnlyBadgeLbl.ForeColor = Palette.TextPrimary;
        _hookReadOnlyBadgeLbl.TextAlign = ContentAlignment.MiddleLeft;
        _hookReadOnlyBadgeLbl.Padding = new Padding(S(8), 0, S(8), 0);
        _hookReadOnlyBadgeLbl.UseMnemonic = false;
        _accentBannerLabels.Add(_hookReadOnlyBadgeLbl);
        otlpCard.Controls.Add(_hookReadOnlyBadgeLbl);

        _hookTargetHintLbl.Bounds = new Rectangle(cx, S(104), cw, S(22));
        _hookTargetHintLbl.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        _hookTargetHintLbl.ForeColor = Palette.TextSecondary;
        _hookTargetHintLbl.BackColor = Color.Transparent;
        _hookTargetHintLbl.Tag = "themed_sub";
        _hookTargetHintLbl.UseMnemonic = false;
        otlpCard.Controls.Add(_hookTargetHintLbl);

        _hookSnippetBox.Multiline = true;
        _hookSnippetBox.ReadOnly = true;
        _hookSnippetBox.ScrollBars = ScrollBars.Vertical;
        _hookSnippetBox.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi, mono: true);
        _hookSnippetBox.BackColor = Palette.CardBackground;
        _hookSnippetBox.ForeColor = Palette.TextSecondary;
        var snippetWrap = WrapRoundedInput(_hookSnippetBox, pad: new Padding(8, 6, 8, 6));
        snippetWrap.Bounds = new Rectangle(cx, S(130), cw, S(166));
        otlpCard.Controls.Add(snippetWrap);

        y += S(318);

        // Bottom Split: Git & SMTC (Left) + Single-Window Watch Guard (Right)
        int botH = Math.Max(S(240), page.Height - y);
        int halfW = (w - S(12)) / 2;
        int lcx = S(12), lcw = halfW - S(24);

        var passiveCard = MakeCardPanel(0, y, halfW, botH);
        page.Controls.Add(passiveCard);
        passiveCard.Controls.Add(SecLbl("零侵入被动信号（.git 仓库活动 + SMTC 媒体状态）", lcx, S(10)));

        _smtcPrivacyBadgeLbl.Bounds = new Rectangle(lcx, S(36), lcw, S(26));
        _smtcPrivacyBadgeLbl.Font = UiPaintCache.PixelFont(10.6, true, DeviceDpi);
        _smtcPrivacyBadgeLbl.BackColor = Palette.GetSoftTint(Palette.WarningDot);
        _smtcPrivacyBadgeLbl.ForeColor = Palette.TextPrimary;
        _smtcPrivacyBadgeLbl.TextAlign = ContentAlignment.MiddleLeft;
        _smtcPrivacyBadgeLbl.Padding = new Padding(S(8), 0, S(8), 0);
        _smtcPrivacyBadgeLbl.Text = "隐私承诺：0 录音 · 0 截屏 · 0 Git 子进程 · 仅只读本地元数据";
        _smtcPrivacyBadgeLbl.UseMnemonic = false;
        _accentBannerLabels.Add(_smtcPrivacyBadgeLbl);
        passiveCard.Controls.Add(_smtcPrivacyBadgeLbl);

        _gitWatcherStatusLbl.Bounds = new Rectangle(lcx, S(70), lcw, S(78));
        _gitWatcherStatusLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _gitWatcherStatusLbl.ForeColor = Palette.TextPrimary;
        _gitWatcherStatusLbl.BackColor = Color.Transparent;
        _gitWatcherStatusLbl.Tag = "themed_title";
        _gitWatcherStatusLbl.UseMnemonic = false;
        passiveCard.Controls.Add(_gitWatcherStatusLbl);

        _smtcStatusLbl.Bounds = new Rectangle(lcx, S(152), lcw, S(68));
        _smtcStatusLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _smtcStatusLbl.ForeColor = Palette.TextSecondary;
        _smtcStatusLbl.BackColor = Color.Transparent;
        _smtcStatusLbl.Tag = "themed_sub";
        _smtcStatusLbl.UseMnemonic = false;
        passiveCard.Controls.Add(_smtcStatusLbl);

        PlaceBtnIn(passiveCard, _btnRefreshSmtc, lcx, botH - S(40), S(140), S(28), () =>
        {
            _ = _smtcMonitor.TryGetCurrentSnapshot();
            RefreshSignalsTab();
        });

        var watchCard = MakeCardPanel(halfW + S(12), y, w - halfW - S(12), botH);
        page.Controls.Add(watchCard);
        int wcw = watchCard.Width - S(24);
        watchCard.Controls.Add(SecLbl("单窗陪看守卫（CompanionWindowWatchGuard · 默认关闭）", lcx, S(10)));

        _watchStateLbl.Bounds = new Rectangle(lcx, S(36), wcw, S(24));
        _watchStateLbl.Font = UiPaintCache.PixelFont(11.4, true, DeviceDpi);
        _watchStateLbl.ForeColor = Palette.TextPrimary;
        _watchStateLbl.BackColor = Color.Transparent;
        _watchStateLbl.Tag = "themed_title";
        _watchStateLbl.UseMnemonic = false;
        watchCard.Controls.Add(_watchStateLbl);

        _watchBoundLbl.Bounds = new Rectangle(lcx, S(64), wcw, S(42));
        _watchBoundLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _watchBoundLbl.ForeColor = Palette.TextSecondary;
        _watchBoundLbl.BackColor = Color.Transparent;
        _watchBoundLbl.Tag = "themed_sub";
        _watchBoundLbl.UseMnemonic = false;
        watchCard.Controls.Add(_watchBoundLbl);

        _watchLightLbl.Bounds = new Rectangle(lcx, S(110), wcw, S(42));
        _watchLightLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _watchLightLbl.ForeColor = Palette.TextSecondary;
        _watchLightLbl.BackColor = Color.Transparent;
        _watchLightLbl.Tag = "themed_sub";
        _watchLightLbl.UseMnemonic = false;
        watchCard.Controls.Add(_watchLightLbl);

        _watchSensitiveRulesLbl.Bounds = new Rectangle(lcx, S(154), wcw, S(64));
        _watchSensitiveRulesLbl.Font = UiPaintCache.PixelFont(10.4, false, DeviceDpi);
        _watchSensitiveRulesLbl.ForeColor = Palette.TextSecondary;
        _watchSensitiveRulesLbl.BackColor = Color.Transparent;
        _watchSensitiveRulesLbl.Tag = "themed_sub";
        _watchSensitiveRulesLbl.UseMnemonic = false;
        watchCard.Controls.Add(_watchSensitiveRulesLbl);

        PlaceBtnIn(watchCard, _btnRevokeWatch, lcx, botH - S(40), S(188), S(28), () =>
        {
            _windowWatchGuard.RevokeAuthorization();
            RefreshSignalsTab();
        });
    }

    // ---------- Tab 3: Voice, Three-Tier Memory & Work-Rule Safety ----------

    private void BuildVoiceMemoryAndRulesTab(Panel page)
    {
        int w = page.Width;
        int cx = S(14), cw = w - S(28);
        int y = 0;

        // Top Card: Voice Session Controller (default OFF, PTT preferred, dual-machine tiered selection)
        var voiceCard = MakeCardPanel(0, y, w, S(154));
        page.Controls.Add(voiceCard);
        voiceCard.Controls.Add(SecLbl("语音会话控制（VoiceSessionController · 默认关闭 · PTT 按键说话首选）", cx, S(10)));

        _voiceSecurityBannerLbl.Bounds = new Rectangle(cx, S(34), cw, S(24));
        _voiceSecurityBannerLbl.Font = UiPaintCache.PixelFont(10.6, true, DeviceDpi);
        _voiceSecurityBannerLbl.BackColor = Palette.GetSoftTint(Palette.WarningDot);
        _voiceSecurityBannerLbl.ForeColor = Palette.TextPrimary;
        _voiceSecurityBannerLbl.TextAlign = ContentAlignment.MiddleLeft;
        _voiceSecurityBannerLbl.Padding = new Padding(S(8), 0, S(8), 0);
        _voiceSecurityBannerLbl.Text = "安全红线：默认关闭零录音 · 说话本身不能授权高危操作（工具写入/命令执行/规则改写必须回受信界面显式确认）";
        _voiceSecurityBannerLbl.UseMnemonic = false;
        _accentBannerLabels.Add(_voiceSecurityBannerLbl);
        voiceCard.Controls.Add(_voiceSecurityBannerLbl);

        int vRowY = S(66);
        _voiceStatusLbl.Bounds = new Rectangle(cx, vRowY + S(4), S(254), S(24));
        _voiceStatusLbl.Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi);
        _voiceStatusLbl.ForeColor = Palette.TextPrimary;
        _voiceStatusLbl.BackColor = Color.Transparent;
        _voiceStatusLbl.Tag = "themed_title";
        _voiceStatusLbl.UseMnemonic = false;
        voiceCard.Controls.Add(_voiceStatusLbl);

        _voiceModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _voiceModeCombo.Items.AddRange(["按住说话 PTT（首选）", "免提 Hands-Free"]);
        _voiceModeCombo.Bounds = new Rectangle(cx + S(260), vRowY, S(162), S(26));
        _voiceModeCombo.BackColor = Palette.CardBackground;
        _voiceModeCombo.ForeColor = Palette.TextPrimary;
        _voiceModeCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _voiceController.SetMode(_voiceModeCombo.SelectedIndex == 1 ? VoiceInputMode.HandsFree : VoiceInputMode.PushToTalk);
            RefreshVoiceView();
        };
        voiceCard.Controls.Add(_voiceModeCombo);

        _voiceOutputCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _voiceOutputCombo.Items.AddRange(["耳机输出", "外放扬声器"]);
        _voiceOutputCombo.Bounds = new Rectangle(cx + S(428), vRowY, S(104), S(26));
        _voiceOutputCombo.BackColor = Palette.CardBackground;
        _voiceOutputCombo.ForeColor = Palette.TextPrimary;
        _voiceOutputCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            var cur = _voiceController.GetSnapshot().CurrentQuadrant;
            var outKind = _voiceOutputCombo.SelectedIndex == 1 ? VoiceAudioOutputKind.Speakers : VoiceAudioOutputKind.Headphones;
            _voiceController.SetAcousticContext(outKind, cur.Environment);
            RefreshVoiceView();
        };
        voiceCard.Controls.Add(_voiceOutputCombo);

        PlaceBtnIn(voiceCard, _btnToggleVoice, cx + S(540), vRowY - S(1), S(108), S(28), HandleToggleVoice);
        PlaceBtnIn(voiceCard, _btnMuteVoice, cx + S(656), vRowY - S(1), S(84), S(28), HandleToggleVoiceMute);
        PlaceBtnIn(voiceCard, _btnStopVoice, cx + S(748), vRowY - S(1), S(116), S(28), () =>
        {
            _voiceController.Stop("用户主动停止语音");
            RefreshVoiceView();
        });

        _voiceTierSelectionLbl.Bounds = new Rectangle(cx, S(102), cw, S(42));
        _voiceTierSelectionLbl.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _voiceTierSelectionLbl.ForeColor = Palette.TextSecondary;
        _voiceTierSelectionLbl.BackColor = Color.Transparent;
        _voiceTierSelectionLbl.Tag = "themed_sub";
        _voiceTierSelectionLbl.UseMnemonic = false;
        voiceCard.Controls.Add(_voiceTierSelectionLbl);

        y += S(164);

        // Bottom Split: Three-Tier Memory Governance (Left) + WorkRuleGuard Diff Preview (Right)
        int botH = Math.Max(S(360), page.Height - y);
        int halfW = (w - S(12)) / 2;
        int lcx = S(12), lcw = halfW - S(24);

        var memCard = MakeCardPanel(0, y, halfW, botH);
        page.Controls.Add(memCard);
        memCard.Controls.Add(SecLbl("三层记忆治理（会话临时 / 工作区事件 / 长期偏好）", lcx, S(10)));

        ConfigureCheckBox(_chkMemGlobal, "全局开关");
        ConfigureCheckBox(_chkMemSession, "临时层");
        ConfigureCheckBox(_chkMemWorkspace, "工作区层");
        ConfigureCheckBox(_chkMemLongTerm, "长期偏好");
        int chkW = lcw / 4;
        _chkMemGlobal.Bounds = new Rectangle(lcx, S(34), chkW, S(22));
        _chkMemSession.Bounds = new Rectangle(lcx + chkW, S(34), chkW, S(22));
        _chkMemWorkspace.Bounds = new Rectangle(lcx + chkW * 2, S(34), chkW, S(22));
        _chkMemLongTerm.Bounds = new Rectangle(lcx + chkW * 3, S(34), chkW, S(22));
        _chkMemGlobal.CheckedChanged += (_, _) => { if (!_suppressUiEvents) { _memoryStore.SetGlobalEnabled(_chkMemGlobal.Checked); RefreshMemoryView(); } };
        _chkMemSession.CheckedChanged += (_, _) => { if (!_suppressUiEvents) { _memoryStore.SetTierEnabled(MemoryTier.SessionEphemeral, _chkMemSession.Checked); RefreshMemoryView(); } };
        _chkMemWorkspace.CheckedChanged += (_, _) => { if (!_suppressUiEvents) { _memoryStore.SetTierEnabled(MemoryTier.WorkspaceEvent, _chkMemWorkspace.Checked); RefreshMemoryView(); } };
        _chkMemLongTerm.CheckedChanged += (_, _) => { if (!_suppressUiEvents) { _memoryStore.SetTierEnabled(MemoryTier.LongTermPreference, _chkMemLongTerm.Checked); RefreshMemoryView(); } };
        memCard.Controls.AddRange([_chkMemGlobal, _chkMemSession, _chkMemWorkspace, _chkMemLongTerm]);

        _memTierFilterCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _memTierFilterCombo.Items.AddRange(["全部三层", "会话临时 (SessionEphemeral)", "工作区事件 (WorkspaceEvent)", "长期偏好 (LongTermPreference)"]);
        _memTierFilterCombo.SelectedIndex = 0;
        _memTierFilterCombo.Bounds = new Rectangle(lcx, S(60), S(204), S(26));
        _memTierFilterCombo.BackColor = Palette.CardBackground;
        _memTierFilterCombo.ForeColor = Palette.TextPrimary;
        _memTierFilterCombo.SelectedIndexChanged += (_, _) => RefreshMemoryView();
        memCard.Controls.Add(_memTierFilterCombo);

        _memStatsLbl.Bounds = new Rectangle(lcx + S(212), S(64), lcw - S(212), S(22));
        _memStatsLbl.Font = UiPaintCache.PixelFont(10.4, false, DeviceDpi);
        _memStatsLbl.ForeColor = Palette.TextSecondary;
        _memStatsLbl.BackColor = Color.Transparent;
        _memStatsLbl.Tag = "themed_sub";
        _memStatsLbl.UseMnemonic = false;
        memCard.Controls.Add(_memStatsLbl);

        int memListH = Math.Max(S(140), botH - S(226));
        ConfigureListView(_memListView, [
            ("分层", S(74)),
            ("ID", S(84)),
            ("标题", S(116)),
            ("内容摘要", Math.Max(S(130), lcw - S(286)))
        ]);
        _memListView.Bounds = new Rectangle(lcx, S(92), lcw, memListH);
        memCard.Controls.Add(_memListView);

        int memBtnY = S(98) + memListH;
        PlaceBtnIn(memCard, _btnMemExport, lcx, memBtnY, S(136), S(28), () => ExportRedactedMemoryJson(syncableOnly: true));
        PlaceBtnIn(memCard, _btnMemDelete, lcx + S(144), memBtnY, S(148), S(28), HandleDeleteSelectedMemory);
        PlaceBtnIn(memCard, _btnMemEndSession, lcx + S(300), memBtnY, S(114), S(28), () =>
        {
            int cleared = _memoryStore.EndSession();
            _memPreviewBox.Text = $"已清空会话临时层：移除 {cleared} 条内存临时条目（从未落盘）。";
            RefreshMemoryView();
        });

        _memPreviewBox.Multiline = true;
        _memPreviewBox.ReadOnly = true;
        _memPreviewBox.ScrollBars = ScrollBars.Vertical;
        _memPreviewBox.Font = UiPaintCache.PixelFont(10.2, false, DeviceDpi, mono: true);
        _memPreviewBox.BackColor = Palette.CardBackground;
        _memPreviewBox.ForeColor = Palette.TextSecondary;
        var memPreviewWrap = WrapRoundedInput(_memPreviewBox, pad: new Padding(6, 4, 6, 4));
        memPreviewWrap.Bounds = new Rectangle(lcx, memBtnY + S(34), lcw, Math.Max(S(64), botH - (memBtnY + S(44))));
        memCard.Controls.Add(memPreviewWrap);

        // Right Card: WorkRuleGuard Diff Preview & Explicit Token Confirmation
        var ruleCard = MakeCardPanel(halfW + S(12), y, w - halfW - S(12), botH);
        page.Controls.Add(ruleCard);
        int rcw = ruleCard.Width - S(24);
        ruleCard.Controls.Add(SecLbl("工作规则安全（WorkRuleGuard · AGENTS.md / GEMINI.md）", lcx, S(10)));

        _workRuleNoAutoWritebackLbl.Bounds = new Rectangle(lcx, S(34), rcw, S(24));
        _workRuleNoAutoWritebackLbl.Font = UiPaintCache.PixelFont(10.3, true, DeviceDpi);
        _workRuleNoAutoWritebackLbl.BackColor = Palette.GetSoftTint(Palette.WarningDot);
        _workRuleNoAutoWritebackLbl.ForeColor = Palette.TextPrimary;
        _workRuleNoAutoWritebackLbl.TextAlign = ContentAlignment.MiddleLeft;
        _workRuleNoAutoWritebackLbl.Padding = new Padding(S(8), 0, S(8), 0);
        _workRuleNoAutoWritebackLbl.Text = "禁止自动双向写回（AllowAutomaticBidirectionalWriteback=false）· 外来卡只读不可执行";
        _workRuleNoAutoWritebackLbl.UseMnemonic = false;
        _accentBannerLabels.Add(_workRuleNoAutoWritebackLbl);
        ruleCard.Controls.Add(_workRuleNoAutoWritebackLbl);

        _workRuleTargetCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _workRuleTargetCombo.Items.AddRange(["AGENTS.md", "GEMINI.md", "CLAUDE.md"]);
        _workRuleTargetCombo.SelectedIndex = 0;
        _workRuleTargetCombo.Bounds = new Rectangle(lcx, S(64), S(112), S(26));
        _workRuleTargetCombo.BackColor = Palette.CardBackground;
        _workRuleTargetCombo.ForeColor = Palette.TextPrimary;
        _workRuleTargetCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            if (string.IsNullOrWhiteSpace(_workRulePathBox.Text) || WorkRuleGuard.ProtectedWorkRuleFileNames.Contains(_workRulePathBox.Text.Trim()))
                _workRulePathBox.Text = _workRuleTargetCombo.SelectedItem?.ToString() ?? "AGENTS.md";
        };
        ruleCard.Controls.Add(_workRuleTargetCombo);

        _workRulePathBox.Text = "AGENTS.md";
        _workRulePathBox.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi, mono: true);
        var pathWrap = WrapRoundedInput(_workRulePathBox, pad: new Padding(6, 4, 6, 4));
        pathWrap.Bounds = new Rectangle(lcx + S(118), S(64), rcw - S(118), S(26));
        ruleCard.Controls.Add(pathWrap);

        _workRuleProposedBox.Multiline = true;
        _workRuleProposedBox.ScrollBars = ScrollBars.Vertical;
        _workRuleProposedBox.Font = UiPaintCache.PixelFont(10.4, false, DeviceDpi, mono: true);
        _workRuleProposedBox.Text = "# 拟议工作规则变更\n- 保留简体中文回复约定\n";
        var proposedWrap = WrapRoundedInput(_workRuleProposedBox, pad: new Padding(6, 4, 6, 4));
        proposedWrap.Bounds = new Rectangle(lcx, S(96), rcw, S(62));
        ruleCard.Controls.Add(proposedWrap);

        PlaceBtnIn(ruleCard, _btnPreviewWorkRuleDiff, lcx, S(164), S(168), S(28), () =>
        {
            string target = string.IsNullOrWhiteSpace(_workRulePathBox.Text)
                ? (_workRuleTargetCombo.SelectedItem?.ToString() ?? "AGENTS.md")
                : _workRulePathBox.Text.Trim();
            CreateWorkRuleDiffPreview(target, _workRuleProposedBox.Text, "用户从控制中心生成只读 Diff 预览");
        });

        PlaceBtnIn(ruleCard, _btnApplyWorkRuleDiff, lcx + S(176), S(164), S(150), S(28), () =>
            ApplyPendingWorkRuleProposal(_workRuleConfirmTokenBox.Text, _workRuleExplicitConfirmCheck.Checked));

        _workRuleDiffBox.Multiline = true;
        _workRuleDiffBox.ReadOnly = true;
        _workRuleDiffBox.ScrollBars = ScrollBars.Vertical;
        _workRuleDiffBox.Font = UiPaintCache.PixelFont(10.2, false, DeviceDpi, mono: true);
        _workRuleDiffBox.BackColor = Palette.CardBackground;
        _workRuleDiffBox.ForeColor = Palette.TextSecondary;
        int diffH = Math.Max(S(96), botH - S(296));
        var diffWrap = WrapRoundedInput(_workRuleDiffBox, pad: new Padding(6, 4, 6, 4));
        diffWrap.Bounds = new Rectangle(lcx, S(198), rcw, diffH);
        ruleCard.Controls.Add(diffWrap);

        int tokY = S(204) + diffH;
        ConfigureCheckBox(_workRuleExplicitConfirmCheck, "我已审阅上述只读 Unified Diff，显式确认写入");
        _workRuleExplicitConfirmCheck.Bounds = new Rectangle(lcx, tokY, rcw, S(22));
        ruleCard.Controls.Add(_workRuleExplicitConfirmCheck);

        _workRuleTokenDisplayLbl.Bounds = new Rectangle(lcx, tokY + S(24), rcw, S(20));
        _workRuleTokenDisplayLbl.Font = UiPaintCache.PixelFont(9.8, false, DeviceDpi, mono: true);
        _workRuleTokenDisplayLbl.ForeColor = Palette.TextSecondary;
        _workRuleTokenDisplayLbl.BackColor = Color.Transparent;
        _workRuleTokenDisplayLbl.Tag = "themed_sub";
        _workRuleTokenDisplayLbl.UseMnemonic = false;
        ruleCard.Controls.Add(_workRuleTokenDisplayLbl);

        _workRuleConfirmTokenBox.PlaceholderText = "粘贴基于最新 Diff 生成的确认令牌 (confirm-v1:...)";
        _workRuleConfirmTokenBox.Font = UiPaintCache.PixelFont(10.0, false, DeviceDpi, mono: true);
        var tokWrap = WrapRoundedInput(_workRuleConfirmTokenBox, pad: new Padding(6, 3, 6, 3));
        tokWrap.Bounds = new Rectangle(lcx, tokY + S(44), rcw, S(24));
        ruleCard.Controls.Add(tokWrap);

        _workRuleStatusLbl.Bounds = new Rectangle(lcx, tokY + S(70), rcw, S(20));
        _workRuleStatusLbl.Font = UiPaintCache.PixelFont(10.2, false, DeviceDpi);
        _workRuleStatusLbl.ForeColor = Palette.TextSecondary;
        _workRuleStatusLbl.BackColor = Color.Transparent;
        _workRuleStatusLbl.Tag = "themed_sub";
        _workRuleStatusLbl.UseMnemonic = false;
        ruleCard.Controls.Add(_workRuleStatusLbl);
    }

    // ==================== Event Hooks & Refresh Logic ====================

    private void HookEvents()
    {
        _router.StatusChanged += OnRouterStatusChanged;
        _router.MeetingController.StateChanged += OnMeetingStateChanged;
        _voiceController.StateChanged += OnVoiceStateChanged;
    }

    private void OnRouterStatusChanged(StageRouterStatusSnapshot _) => DispatchUiRefresh(RefreshAllViews);
    private void OnMeetingStateChanged(MeetingModeSnapshot _) => DispatchUiRefresh(RefreshAllViews);
    private void OnVoiceStateChanged(VoiceSessionSnapshot _) => DispatchUiRefresh(RefreshVoiceView);

    private void DispatchUiRefresh(Action action)
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(action); } catch { }
            return;
        }
        action();
    }

    public void RefreshAllViews()
    {
        if (IsDisposed) return;
        RefreshModeAndMeetingTab();
        RefreshStageTab();
        RefreshSignalsTab();
        RefreshVoiceView();
        RefreshMemoryView();
        RefreshWorkRuleView();
        RefreshFooter();
    }

    private void RefreshModeAndMeetingTab()
    {
        var mode = _router.CompanionMode;
        var meeting = _router.MeetingController.GetSnapshot();
        var matrix = CompanionModePolicy.BuildCapabilityMatrix(mode, _consents, meeting.IsActive);

        _suppressUiEvents = true;
        try
        {
            for (int i = 0; i < _modeButtons.Length; i++)
            {
                bool active = i == (int)mode;
                _modeButtons[i].IsPrimary = active;
                _modeButtons[i].AccentOverride = Palette.AccentAntigravity;
            }

            _modeSummaryLbl.Text = mode switch
            {
                CompanionMode.PureTool => "当前：纯工具（新用户默认）— 保留原有切号/配额/摘要工作流，不启动 3D 舞台、推理、感知与语音。",
                CompanionMode.QuietCompanion => "当前：安静伴侣 — 保留小窗状态、表情与少量本地动作；禁用自动语音、全屏演出与屏幕采样。",
                CompanionMode.InteractiveCompanion => "当前：互动伴侣 — 开放动作/换装/工作联动；传感器、屏幕采样、语音、工具写入与外发均需逐项显式同意。",
                CompanionMode.Creator => "当前：创作模式 — 开放本地工坊导入/编辑/离线导出；云端生成与社区发布默认关闭，需单独开启。",
                _ => string.Empty
            };

            _meetingToggleBtn.Text = meeting.IsActive ? "退出会议/演示模式（不连播积压）" : "一键开启会议/演示模式";
            _meetingToggleBtn.IsDanger = meeting.IsActive;
            _meetingToggleBtn.IsPrimary = true;
            _meetingToggleBtn.AccentOverride = meeting.IsActive ? null : Palette.WarningDot;

            _meetingStatusLbl.Text = meeting.IsActive
                ? $"会议隐藏已开启 · 已抑制 {meeting.SuppressedEventCount} 条事件（丢弃 {meeting.DiscardedEventCount} 条）"
                : "常规运行 · 会议隐藏未开启";

            if (_lastMeetingExit is { WasActive: true } exit)
            {
                _meetingExitLbl.Text = $"上次会议退出：共抑制 {exit.SuppressedEventCount} 条，连播积压 {exit.ReplayedBacklogCount} 条（保证 0 连播），仍待处理审批 {exit.PendingApprovalCount} 条。";
            }
            else
            {
                _meetingExitLbl.Text = "开启后瞬间隐藏角色、工坊浮层与敏感气泡并停止伴侣采集和语音；退出时绝不连播积压事件。";
            }

            _remoteControlIndependentCheck.Checked = meeting.RemoteControlEnabled;
            _remoteControlNoticeLbl.Text = $"远控状态：{(meeting.RemoteControlEnabled ? "运行中" : "已关闭")} · 独立总开关={(meeting.RemoteControlControlledSeparately ? "是" : "否")}\n切换会议模式绝不会擅自变更既有远控开关状态。";

            PopulateListView(_allowedCapabilitiesList, matrix.Values
                .Where(d => d.IsAllowed)
                .Select(d => new[] { FormatCapabilityName(d.Capability), "当前策略允许运行" }));

            PopulateListView(_deniedCapabilitiesList, matrix.Values
                .Where(d => !d.IsAllowed)
                .Select(d => new[]
                {
                    FormatCapabilityName(d.Capability),
                    d.RequiresExplicitConsent ? "需单独授权" : "模式禁用",
                    d.DenyReason ?? "未开放"
                }));
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RefreshStageTab()
    {
        var snap = _router.GetStatusSnapshot();
        var vm = snap.SettingsViewModel;

        _suppressUiEvents = true;
        try
        {
            _stageStatusBannerLbl.Text = vm.FullSummary;
            _stageMetaLineLbl.Text =
                $"运行态：{FormatRunState(vm.RunState)} ｜ 显存归属：{vm.VramBudgetLabel} ｜ 上限：{vm.GetAction(StageSettingsActionKind.QualityCap).Detail} ｜ 软件渲染：{(vm.IsSoftwareRendering ? "是（锁定静态）" : "否")}";

            var actStatic = vm.GetAction(StageSettingsActionKind.StaticFirst);
            _btnStaticFirst.Text = actStatic.Label;
            _btnStaticFirst.Enabled = actStatic.IsEnabled;
            _btnStaticFirst.IsPrimary = actStatic.IsActive;

            var actAuto = vm.GetAction(StageSettingsActionKind.Auto);
            _btnAutoQuality.Text = actAuto.Label;
            _btnAutoQuality.Enabled = actAuto.IsEnabled;
            _btnAutoQuality.IsPrimary = actAuto.IsActive;

            var actCap = vm.GetAction(StageSettingsActionKind.QualityCap);
            _qualityCapCombo.Enabled = actCap.IsEnabled;
            _qualityCapCombo.SelectedIndex = vm.UserMaxTier switch
            {
                StageQualityTier.Static => 1,
                StageQualityTier.PowerSaver => 2,
                StageQualityTier.Balanced => 3,
                StageQualityTier.Quality => 4,
                StageQualityTier.Ultra => 5,
                _ => 0
            };

            var actRedetect = vm.GetAction(StageSettingsActionKind.Redetect);
            _btnRedetect.Text = actRedetect.Label;
            _btnRedetect.Enabled = actRedetect.IsEnabled;
            _btnRedetect.IsPrimary = actRedetect.IsActive;

            var actPause = vm.GetAction(StageSettingsActionKind.PauseCompanion);
            _btnPauseCompanion.Text = actPause.IsActive ? (vm.IsMeetingMode ? "暂停伴侣（会议中）" : "恢复伴侣（已暂停）") : actPause.Label;
            _btnPauseCompanion.Enabled = actPause.IsEnabled;
            _btnPauseCompanion.IsPrimary = actPause.IsActive;

            _activeBackendLbl.Text = $"活跃后端：{snap.ActiveRouteDisplayName} ｜ 就绪：{(snap.IsBackendReady ? "是" : "否（休眠/未启动）")}";
            _backendPrefCombo.SelectedIndex = Math.Clamp((int)snap.Preference, 0, _backendPrefCombo.Items.Count - 1);

            PopulateListView(_circuitStatusList, snap.CircuitStates.Values
                .OrderBy(c => (int)c.Route)
                .Select(c => new[]
                {
                    StageBackendRouter.FormatRouteName(c.Route),
                    c.ConsecutiveFailures.ToString(),
                    c.IsDisabledForSession
                        ? $"本会话已熔断停用（{c.LastFailureReason ?? "连续失败"}）"
                        : "正常可用"
                }));

            var cal = snap.Calibration;
            string gpuName = string.IsNullOrWhiteSpace(cal.AdapterDescription) ? "未检测（保守起测）" : cal.AdapterDescription;
            _calibrationLocalOnlyBadgeLbl.Text = $"本机校准：{Path.GetFileName(snap.CalibrationPath)} · 仅存本机，绝不进入云同步";
            _calibrationSummaryLbl.Text =
                $"显卡：{gpuName}\n" +
                $"刷新率：{cal.DisplayRefreshHz} Hz ｜ 起测档：{StageQualityGovernor.FormatTierName(cal.InitialTier)} → 当前：{StageQualityGovernor.FormatTierName(cal.CurrentTier)}\n" +
                $"目标帧率：日常 {cal.TargetIdleFps:F2} / 互动 {cal.TargetInteractFps:F2} / 全屏 {cal.TargetSkillFps:F2} FPS";

            string acText = snap.IsAntiCheatActive ? $"已触发 S3（{snap.AntiCheatReason}）" : "未命中反作弊进程";
            string spatialText = snap.LastSpatialPlan is { } sp
                ? $"当前屏：{sp.ActiveMonitorId ?? "无"} ({sp.ActiveDpi} DPI) · PortalHop={sp.PortalHop.Kind}"
                : "Portal Hop 防抖 ≥1.0s（就绪）";
            _guardSpatialSummaryLbl.Text = $"反作弊守卫：{acText}\n空间与异构 DPI：{spatialText}（已提交 {Router.PortalHopCommitCount} 次）";

            if (snap.FallbackHistory.Count == 0)
            {
                PopulateListView(_fallbackHistoryList,
                [
                    ["--", "无回退记录", snap.ActiveRouteDisplayName, "否", "异常仅重试 1 次，连败本会话停用并自动回落保底"]
                ]);
            }
            else
            {
                PopulateListView(_fallbackHistoryList, snap.FallbackHistory
                    .Reverse()
                    .Select(h => new[]
                    {
                        h.TimestampUtc.ToString("HH:mm:ss"),
                        StageBackendRouter.FormatRouteName(h.FromRoute),
                        StageBackendRouter.FormatRouteName(h.ToRoute),
                        h.CircuitTripped ? "是（已停用）" : "否",
                        h.Reason
                    }));
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RefreshSignalsTab()
    {
        bool running = _otlpReceiver.IsRunning;
        int port = GetEffectiveOtlpPort();
        _otlpStatusLbl.Text = running
            ? $"运行中：http://127.0.0.1:{_otlpReceiver.BoundPort}/（已收 {_otlpReceiver.ReceivedEventCount} · 入队 {_otlpReceiver.IngestedEventCount}）"
            : $"默认关闭（未监听）· 回环地址预览：http://127.0.0.1:{port}/";
        _btnToggleOtlp.Text = running ? "停止回环接收器" : "启动回环接收器";
        _btnToggleOtlp.IsDanger = running;
        _otlpPortUpDown.Enabled = !running;

        var snippet = _lastHookSnippet ?? AgentHookNormalizers.GenerateOptInHookSnippet(SupportedAgentKind.Codex, port);
        _hookTargetHintLbl.Text = $"手动配置提示：{snippet.TargetConfigHint}（格式：{snippet.Format}）";
        _hookReadOnlyBadgeLbl.Text = snippet.ModifiesUserFiles
            ? "警告：可能写入文件"
            : "严格只读片段（ModifiesUserFiles=false）· 绝不改写代理配置";
        _hookSnippetBox.Text = snippet.Snippet + Environment.NewLine + Environment.NewLine + "# 使用说明：" + Environment.NewLine + snippet.Instructions;

        _gitWatcherStatusLbl.Text = _gitWatcher is null
            ? "Git 仓库监听（GitRepoActivityWatcher）：未挂载（默认按需启用）\n监测对象：.git/HEAD、COMMIT_EDITMSG、index（原子重命名防抖，0 子进程）"
            : $"Git 仓库监听：{(_gitWatcher.IsWatching ? "只读监听中" : "已停止")} · 仓库别名：{_gitWatcher.RepoAlias}\n监测对象：.git/HEAD、COMMIT_EDITMSG、index（0 子进程 · 0 写入）";

        var media = _smtcMonitor.LastSnapshot;
        _smtcStatusLbl.Text = media is { } m
            ? $"SMTC 媒体状态：{m.PlaybackStatus} · {m.Title} {(string.IsNullOrWhiteSpace(m.Artist) ? string.Empty : $"- {m.Artist}")}\n来源：{m.SourceAppId}（只读 WinRT COM，0 录音 · 0 截屏）"
            : $"SMTC 媒体状态：{(_smtcMonitor.IsEnabled ? "就绪（暂无活跃媒体或未刷新）" : "已停用")}\n通过原生 WinRT COM 只读系统播放元数据，绝不录音或截屏。";

        var bound = _windowWatchGuard.BoundWindow;
        var light = _windowWatchGuard.GetCurrentAmbientLight();
        _watchStateLbl.Text = $"单窗陪看状态：{FormatWatchState(_windowWatchGuard.State)}（默认关闭）";
        _watchBoundLbl.Text = bound is { } b
            ? $"当前白名单单窗：{b.NormalizedProcessName}（PID {b.ProcessId}）· 归零缓冲次数：{_windowWatchGuard.BufferZeroCount}"
            : $"当前白名单单窗：未绑定（需用户显式授权单个窗口，绝不回退全屏）· 归零次数：{_windowWatchGuard.BufferZeroCount}";
        _watchLightLbl.Text = light.IsFallback
            ? $"环境光输出：固定安全光 RGB({light.R},{light.G},{light.B}) · {light.FallbackReason}"
            : $"环境光输出：粗粒度色温 {light.EstimatedKelvin}K · RGB({light.R},{light.G},{light.B})（0 像素留存）";
        _watchSensitiveRulesLbl.Text =
            $"敏感窗口硬屏蔽：密码管理器 / 支付网银 / 无痕隐私 / UAC 凭据（最近命中：{_windowWatchGuard.LastSensitiveCategory}）\nWGC 单窗捕获强制保留系统隐私黄框；切窗、最小化或会议模式立即暂停并归零临时缓冲。";
        _btnRevokeWatch.Enabled = _windowWatchGuard.IsAuthorized;
    }

    private void RefreshVoiceView()
    {
        var snap = _voiceController.GetSnapshot();
        var selection = VoiceBackendSelector.Select(_voiceHardware, _voiceInventory);

        _suppressUiEvents = true;
        try
        {
            _voiceStatusLbl.Text = $"状态：{FormatVoiceState(snap.State)} · 录音={(snap.IsRecording ? "开" : "关")}";
            _voiceModeCombo.SelectedIndex = snap.Mode == VoiceInputMode.HandsFree ? 1 : 0;
            _voiceOutputCombo.SelectedIndex = snap.CurrentQuadrant.Output == VoiceAudioOutputKind.Speakers ? 1 : 0;
            _btnToggleVoice.Text = snap.IsEnabled ? "关闭语音" : "开启语音";
            _btnToggleVoice.IsDanger = snap.IsEnabled;
            _btnMuteVoice.Text = snap.IsMuted ? "取消静音" : "静音";
            _btnMuteVoice.IsPrimary = snap.IsMuted;

            _voiceTierSelectionLbl.Text =
                $"双机分层选型：{FormatVoiceTier(selection.Tier)}（推荐输入：{selection.RecommendedInputMode} · 静默切收费云：{(selection.UsedPaidCloud ? "是" : "否")}）\n" +
                $"说明：{selection.Reason}";
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RefreshMemoryView()
    {
        var policy = _memoryStore.GetPolicy();
        var sessionItems = _memoryStore.List(MemoryTier.SessionEphemeral);
        var workspaceItems = _memoryStore.List(MemoryTier.WorkspaceEvent);
        var longTermItems = _memoryStore.List(MemoryTier.LongTermPreference);
        var tombstones = _memoryStore.GetTombstones(includeSession: true);

        _suppressUiEvents = true;
        try
        {
            _chkMemGlobal.Checked = policy.GlobalEnabled;
            _chkMemSession.Checked = policy.SessionEphemeralEnabled;
            _chkMemWorkspace.Checked = policy.WorkspaceEventEnabled;
            _chkMemLongTerm.Checked = policy.LongTermPreferenceEnabled;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        _memStatsLbl.Text = $"临时:{sessionItems.Count} · 工作区:{workspaceItems.Count} · 偏好:{longTermItems.Count} · 墓碑:{tombstones.Count}";

        MemoryTier? filter = _memTierFilterCombo.SelectedIndex switch
        {
            1 => MemoryTier.SessionEphemeral,
            2 => MemoryTier.WorkspaceEvent,
            3 => MemoryTier.LongTermPreference,
            _ => null
        };

        var items = _memoryStore.List(filter);
        PopulateListView(_memListView, items.Select(e => new[]
        {
            FormatMemoryTier(e.Tier),
            e.Id,
            e.Title,
            Truncate(e.Content, 42)
        }), tagSelector: items.Select(e => (object)e.Id).ToArray());
    }

    private void RefreshWorkRuleView()
    {
        if (_pendingWorkRuleProposal is { } p)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# 只读 Unified Diff 预览 — 目标：{p.TargetFileName}（存在：{p.FileExistedAtPreview}）");
            sb.AppendLine($"# Base SHA-256: {ShortHash(p.BaseContentSha256)} | Diff SHA-256: {ShortHash(p.DiffSha256)} | 注入扫描: {(p.InjectionScan.IsBlocked ? "已拦截(" + string.Join(",", p.InjectionScan.MatchedRules) + ")" : "通过")}");
            sb.AppendLine(string.IsNullOrWhiteSpace(p.UnifiedDiff) ? "(无差异)" : p.UnifiedDiff);
            _workRuleDiffBox.Text = sb.ToString();
            _workRuleTokenDisplayLbl.Text = $"确认令牌（基于文件+基线+Diff 哈希）：{p.ComputeConfirmationToken()}";
            _btnApplyWorkRuleDiff.Enabled = p.HasChanges && !p.InjectionScan.IsBlocked;
        }
        else
        {
            _workRuleDiffBox.Text = "尚未生成 Diff 预览。点击「生成只读 Diff 预览」审阅差异；FTC Switcher 严格禁止自动双向写回 AGENTS.md / GEMINI.md。";
            _workRuleTokenDisplayLbl.Text = "确认令牌：请先生成只读 Unified Diff 预览";
            _btnApplyWorkRuleDiff.Enabled = false;
        }
    }

    private void RefreshFooter()
    {
        var snap = _router.GetStatusSnapshot();
        _footerStatusLbl.Text =
            $"模式：{CompanionModePolicy.FormatModeName(snap.CompanionMode)} ｜ 会议：{(snap.IsMeetingMode ? "已开启" : "关")} ｜ 后端：{snap.ActiveRouteDisplayName} ｜ 档位：{snap.SettingsViewModel.PrimarySummary} ｜ 主题：{(Palette.IsDark ? "深色" : "浅色")}";
    }

    // ==================== Event Handlers ====================

    private void OnConsentCheckChanged()
    {
        if (_suppressUiEvents) return;
        _consents = new CompanionExplicitConsents(
            SensorsConsented: _chkConsentSensors.Checked,
            ScreenSamplingConsented: _chkConsentScreen.Checked,
            VoiceInputConsented: _chkConsentVoice.Checked,
            ToolWriteConsented: _chkConsentToolWrite.Checked,
            DataEgressConsented: _chkConsentEgress.Checked,
            CloudGenerationEnabled: _chkConsentCloudGen.Checked,
            CommunityPublishEnabled: _chkConsentPublish.Checked);
        RefreshModeAndMeetingTab();
    }

    private void HandleToggleOtlpReceiver()
    {
        if (_otlpReceiver.IsRunning)
        {
            _otlpReceiver.Stop();
        }
        else
        {
            int port = (int)_otlpPortUpDown.Value;
            _ = _otlpReceiver.Start(port, out _);
        }

        _lastHookSnippet = AgentHookNormalizers.GenerateOptInHookSnippet(
            (SupportedAgentKind)Math.Clamp(_hookAgentCombo.SelectedIndex, 0, 2),
            GetEffectiveOtlpPort());
        RefreshSignalsTab();
    }

    private void HandleCopyHookSnippet()
    {
        if (string.IsNullOrWhiteSpace(_hookSnippetBox.Text)) return;
        try { Clipboard.SetText(_hookSnippetBox.Text); } catch { }
    }

    private void HandleToggleVoice()
    {
        var snap = _voiceController.GetSnapshot();
        if (snap.IsEnabled)
        {
            _voiceController.Disable();
        }
        else
        {
            _voiceController.Enable(new VoiceEnvironmentSnapshot(
                HasMicrophone: true,
                IsDeviceEnabled: true,
                IsNetworkAvailable: true,
                IsModelAvailable: !VoiceBackendSelector.Select(_voiceHardware, _voiceInventory).UseTextFallback,
                IsMeetingMode: _router.IsMeetingMode));
        }
        RefreshVoiceView();
    }

    private void HandleToggleVoiceMute()
    {
        var snap = _voiceController.GetSnapshot();
        _voiceController.SetMuted(!snap.IsMuted);
        RefreshVoiceView();
    }

    private void HandleDeleteSelectedMemory()
    {
        if (_memListView.SelectedItems.Count == 0) return;
        if (_memListView.SelectedItems[0].Tag is string id && !string.IsNullOrWhiteSpace(id))
            DeleteMemoryEntry(id);
    }

    private int GetEffectiveOtlpPort() =>
        _otlpReceiver.IsRunning && _otlpReceiver.BoundPort > 0
            ? _otlpReceiver.BoundPort
            : (int)_otlpPortUpDown.Value;

    // ==================== Reusable GDI-Safe Helpers ====================

    private Panel MakeCardPanel(int x, int y, int w, int h)
    {
        var p = new Panel
        {
            Bounds = new Rectangle(x, y, w, h),
            BackColor = Palette.Surface,
            Tag = "themed_surface"
        };
        p.Paint += (_, e) =>
        {
            e.Graphics.Clear(Palette.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, p.Width - 1, p.Height - 1), Palette.CardBackground, Palette.Border, CardR);
        };
        _cardPanels.Add(p);
        return p;
    }

    private Label SecLbl(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi),
        ForeColor = Palette.TextPrimary,
        BackColor = Color.Transparent,
        Tag = "themed_title",
        UseMnemonic = false
    };

    private Label Lbl(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi),
        ForeColor = Palette.TextSecondary,
        BackColor = Color.Transparent,
        Tag = "themed_sub",
        UseMnemonic = false
    };

    private CheckBox ConfigureCheckBox(CheckBox chk, string text)
    {
        chk.Text = text;
        chk.AutoSize = false;
        chk.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        chk.ForeColor = Palette.TextSecondary;
        chk.BackColor = Color.Transparent;
        chk.UseMnemonic = false;
        return chk;
    }

    private void ConfigureListView(ListView lv, (string Title, int Width)[] columns)
    {
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.HideSelection = false;
        lv.GridLines = false;
        lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        lv.BorderStyle = BorderStyle.FixedSingle;
        lv.BackColor = Palette.CardBackground;
        lv.ForeColor = Palette.TextPrimary;
        lv.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        lv.Columns.Clear();
        foreach (var (title, width) in columns)
            lv.Columns.Add(title, Math.Max(40, width));
    }

    private static void PopulateListView(ListView lv, IEnumerable<string[]> rows, object[]? tagSelector = null)
    {
        lv.BeginUpdate();
        try
        {
            lv.Items.Clear();
            int idx = 0;
            foreach (var row in rows)
            {
                var item = new ListViewItem(row);
                if (tagSelector is not null && idx < tagSelector.Length)
                    item.Tag = tagSelector[idx];
                lv.Items.Add(item);
                idx++;
            }
        }
        finally
        {
            lv.EndUpdate();
        }
    }

    private static void PlaceBtnIn(Control parent, Button btn, int x, int y, int w, int h, Action onClick)
    {
        btn.Bounds = new Rectangle(x, y, w, h);
        btn.Click += (_, _) => onClick();
        parent.Controls.Add(btn);
    }

    private static VoiceHardwareProfile InferVoiceHardwareFromCalibration(LocalDeviceCalibration cal, bool isSoftware)
    {
        ulong estimatedVram = isSoftware
            ? 0UL
            : cal.InitialTier >= StageQualityTier.Quality
                ? 16UL * 1024UL * 1024UL * 1024UL
                : cal.InitialTier == StageQualityTier.Balanced
                    ? 8UL * 1024UL * 1024UL * 1024UL
                    : 4UL * 1024UL * 1024UL * 1024UL;
        return new VoiceHardwareProfile(
            GpuDescription: string.IsNullOrWhiteSpace(cal.AdapterDescription) ? "Local GPU" : cal.AdapterDescription,
            DedicatedVramBytes: estimatedVram,
            IsSoftwareAdapter: isSoftware,
            IsNetworkAvailable: true);
    }

    private static string FormatCapabilityName(CompanionCapability cap) => cap switch
    {
        CompanionCapability.CoreWorkflow => "原有工作流",
        CompanionCapability.TextSummary => "文字摘要",
        CompanionCapability.Stage3D => "3D/伴侣舞台",
        CompanionCapability.GpuBenchmark => "显卡校准测速",
        CompanionCapability.CompanionInference => "伴侣主动推理",
        CompanionCapability.Perception => "桌面感知",
        CompanionCapability.Voice => "语音输入/对话",
        CompanionCapability.AutoVoice => "自动语音播报",
        CompanionCapability.StatusAndExpressions => "状态与表情",
        CompanionCapability.BasicLocalMotion => "基础本地动作",
        CompanionCapability.FullscreenPerformance => "全屏演出",
        CompanionCapability.ScreenSampling => "单窗屏幕采样",
        CompanionCapability.UserTriggeredAction => "用户触发动作",
        CompanionCapability.OutfitCustomization => "外观换装",
        CompanionCapability.WorkIntegration => "编程任务联动",
        CompanionCapability.SensorInput => "传感器输入",
        CompanionCapability.ToolWrite => "外部工具写入",
        CompanionCapability.DataEgress => "资料外发",
        CompanionCapability.ForgeImportEditExport => "工坊导入/编辑/导出",
        CompanionCapability.CloudGeneration => "云端生成",
        CompanionCapability.CommunityPublish => "社区发布",
        _ => cap.ToString()
    };

    private static string FormatRunState(StageRunState state) => state switch
    {
        StageRunState.S0Active => "S0 活跃",
        StageRunState.S1Idle => "S1 低频陪伴",
        StageRunState.S2Frozen => "S2 静帧",
        StageRunState.S3Hibernated => "S3 休眠",
        _ => state.ToString()
    };

    private static string FormatWatchState(WindowWatchState state) => state switch
    {
        WindowWatchState.Disabled => "已关闭",
        WindowWatchState.Active => "单窗采集中",
        WindowWatchState.PausedForegroundChanged => "已暂停（前台切换）",
        WindowWatchState.PausedSensitiveWindow => "已硬屏蔽（敏感窗口）",
        WindowWatchState.PausedMeetingMode => "已暂停（会议模式）",
        WindowWatchState.PausedWindowMinimized => "已暂停（目标最小化）",
        WindowWatchState.PausedCaptureUnavailable => "已暂停（采集不可用）",
        WindowWatchState.StoppedTargetLost => "已停止（目标丢失）",
        _ => state.ToString()
    };

    private static string FormatVoiceState(VoiceSessionState state) => state switch
    {
        VoiceSessionState.Disabled => "已关闭（默认）",
        VoiceSessionState.Idle => "待机就绪",
        VoiceSessionState.Listening => "聆听中",
        VoiceSessionState.Thinking => "理解生成中",
        VoiceSessionState.Speaking => "播音中",
        VoiceSessionState.TextFallback => "文字与字幕兜底",
        VoiceSessionState.Muted => "已静音（文字兜底）",
        _ => state.ToString()
    };

    private static string FormatVoiceTier(VoicePipelineTier tier) => tier switch
    {
        VoicePipelineTier.FullDuplexLocal => "家用高显存 · 本地全双工（MiniCPM-o / PersonaPlex + Audio2Face-3D）",
        VoicePipelineTier.SerialStreaming => "公司低显存 · 串行流式 TTS（Edge / Fish / CosyVoice / 离线 Kokoro）",
        VoicePipelineTier.TextOnly => "文字入口兜底（缺可用模型，绝不静默切收费云）",
        _ => tier.ToString()
    };

    private static string FormatMemoryTier(MemoryTier tier) => tier switch
    {
        MemoryTier.SessionEphemeral => "会话临时",
        MemoryTier.WorkspaceEvent => "工作区事件",
        MemoryTier.LongTermPreference => "长期偏好",
        _ => tier.ToString()
    };

    private static string Truncate(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return singleLine.Length <= maxLen ? singleLine : singleLine[..(maxLen - 1)] + "…";
    }

    private static string ShortHash(string? hash) =>
        string.IsNullOrWhiteSpace(hash) ? "--" : (hash.Length <= 12 ? hash : hash[..12]);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _router.StatusChanged -= OnRouterStatusChanged;
            _router.MeetingController.StateChanged -= OnMeetingStateChanged;
            _voiceController.StateChanged -= OnVoiceStateChanged;

            if (_ownsWindowWatchGuard)
                try { _windowWatchGuard.Dispose(); } catch { }
            if (_ownsOtlpReceiver)
                try { _otlpReceiver.Dispose(); } catch { }
            if (_ownsRouter)
                try { _router.Dispose(); } catch { }

            _cardPanels.Clear();
            _accentBannerLabels.Clear();
        }
        base.Dispose(disposing);
    }
}
