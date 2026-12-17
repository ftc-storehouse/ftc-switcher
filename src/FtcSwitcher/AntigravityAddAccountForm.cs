using System.Drawing.Drawing2D;
using System.Text;

namespace FtcSwitcher;

internal enum AddAccountTab { OAuth = 0, TokenJson = 1, Import = 2 }

/// <summary>
/// Cockpit-inspired unified Add Account modal dialog:
/// 1) OAuth 授权: Pending OAuth card (email + inline note + login_hint auto-sync),
///    readonly authorization link + copy button, split primary OAuth button (Standard / GCP),
///    "我已授权，继续" button, and manual callback URL fallback.
/// 2) Token / JSON: Collapsible examples, drag-drop batch token/JSON paste, 1-click import.
/// 3) 导入: Cockpit Tools auto-decrypt import, local client scan, or local file picker.
/// </summary>
internal sealed class AntigravityAddAccountForm : ModernFormBase
{
    private static (Color Start, Color End) ThemeGradient(SwitcherPalette palette, bool hovered)
    {
        var start = palette.AccentAntigravity;
        var end = SwitcherPalette.BlendColor(palette.AccentAntigravity, palette.AccentAccount, 0.55);
        if (!hovered) return (start, end);
        return (
            SwitcherPalette.BlendColor(start, Color.White, palette.IsDark ? 0.14 : 0.10),
            SwitcherPalette.BlendColor(end, Color.White, palette.IsDark ? 0.14 : 0.10)
        );
    }

    private readonly SwitcherSettings _settings;
    private readonly string? _antigravityHomeOverride;
    private readonly string? _appDataOverride;

    private AddAccountTab _activeTab;
    private float _tabSliderPos, _tabSliderVel;
    private readonly object _tabAnimKey = new();
    private bool _enterpriseAccountType;
    private bool _useNativeCliOAuth;
    private bool _exampleExpanded;
    private bool _pendingNoteExpanded;
    private bool _isBusy;
    private bool _needsOAuthClientConfig;
    private readonly System.Windows.Forms.Timer _oauthTimer = new() { Interval = 180 };
    private uint _clipboardSequence;
    private long _pastedAt;
    private bool _shown;
    private bool _nativeLinkDelivered;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    private bool _switchImmediately = true;

    private AntigravityOAuthLoopbackSession? _oauthSession;
    private AntigravityNativeCliLoginSession? _nativeLoginSession;
    private CancellationTokenSource? _nativeStartCts;
    private CancellationTokenSource? _opCts;

    private readonly UiCanvasPanel _tabBarPanel = new();
    private readonly Panel _bodyPanel = new();
    private readonly ContextMenuStrip _oauthTypeMenu = new();

    // OAuth tab controls (preserves test-verified field names!)
    private readonly Panel _oauthTabPanel = new();
    private readonly Panel _pendingCardPanel = new();
    private readonly TextBox _pendingEmailBox = new();
    private readonly Panel _pendingEmailWrap;
    private readonly ModernRoundedButton _togglePendingNoteButton;
    private readonly TextBox _pendingNoteBox = new();
    private readonly Panel _pendingNoteWrap;
    private readonly ModernRoundedButton _savePendingButton;
    private readonly TextBox _oauthUrlBox = new();
    private readonly Panel _oauthUrlWrap;
    private readonly ModernRoundedButton _copyOAuthUrlButton;
    private readonly SplitOAuthButton _startOAuthButton = new();
    private readonly ModernRoundedButton _continueOAuthButton;
    private readonly TextBox _manualCodeBox = new();
    private readonly Panel _manualCodeWrap;
    private readonly ModernRoundedButton _submitManualCodeButton;
    private readonly Label _oauthStatusLabel = new();
    private readonly ModernRoundedButton _configOAuthButton;

    // Token / JSON tab controls
    private readonly Panel _tokenTabPanel = new();
    private readonly Panel _exampleHeaderPanel = new();
    private readonly Label _exampleToggleLabel = new();
    private readonly TextBox _exampleContentBox = new();
    private readonly Panel _exampleContentWrap;
    private readonly Panel _tokenBoxWrapper = new();
    private readonly MultilinePlaceholderTextBox _tokenTextBox = new();
    private readonly CheckBox _switchNowCheck = new();
    private readonly Label _tokenStatusLabel = new();
    private readonly GradientPillButton _startImportButton = new();

    // Import tab controls
    private readonly Panel _importTabPanel = new();
    private readonly Label _importIntroLabel = new();
    private readonly GradientPillButton _importCockpitButton = new();
    private readonly ModernRoundedButton _scanLocalButton;
    private readonly ModernRoundedButton _pickFileButton;
    private readonly Label _importStatusLabel = new();

    public IReadOnlyList<AntigravityAccountRecord> ImportedAccounts { get; private set; } = [];
    public bool PendingCardSaved { get; private set; }
    public bool ShouldSwitchToFirstImported => _switchImmediately && ImportedAccounts.Count > 0;

    public AntigravityAddAccountForm(
        SwitcherSettings settings,
        SwitcherPalette palette,
        AddAccountTab initialTab = AddAccountTab.OAuth,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        string? startOAuthClientKey = null,
        string? prefillEmail = null,
        string? prefillNotes = null)
        : base(palette)
    {
        _settings = settings;
        _activeTab = initialTab;
        _tabSliderPos = (int)initialTab;
        _antigravityHomeOverride = antigravityHomeOverride;
        _appDataOverride = appDataOverride;
        _enterpriseAccountType = AntigravityOAuthService.IsGcpEnterpriseClient(startOAuthClientKey);
        _useNativeCliOAuth = !_enterpriseAccountType && AntigravityNativeCliAuthService.IsAvailable(_appDataOverride);
        CornerStyle = settings.CornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        Opacity = Math.Clamp(settings.UiWindowOpacityPercent, 75, 100) / 100.0;

        ShowInTaskbar = false;
        TopMost = true;
        DragHeaderHeight = 58;
        Font = UiPaintCache.PixelFont(12.5, false, DeviceDpi);
        Text = "添加账号";
        ClientSize = new Size(S(580), S(572));
        ModernMenuStyling.Apply(_oauthTypeMenu, Palette, CornerStyle);

        _togglePendingNoteButton = MakeFlatButton("加备注");
        _savePendingButton = MakeFlatButton("保存待授权卡片");
        _copyOAuthUrlButton = MakeFlatButton("复制");
        _continueOAuthButton = MakeFlatButton("✓ 我已授权，继续");
        _submitManualCodeButton = MakeFlatButton("✓ 确认");
        _configOAuthButton = MakeFlatButton("配置 OAuth", primary: false, accentOverride: Palette.AccentAntigravity);
        _scanLocalButton = MakeFlatButton("扫描并导入本机反重力客户端凭据");
        _pickFileButton = MakeFlatButton("选择本地文件导入 (state.vscdb / *.json / Cockpit 加密文件)…");

        _pendingEmailWrap = WrapRoundedInput(_pendingEmailBox, pad: new Padding(10, 7, 10, 7));
        _pendingNoteWrap = WrapRoundedInput(_pendingNoteBox, pad: new Padding(10, 6, 10, 6));
        _oauthUrlWrap = WrapRoundedInput(_oauthUrlBox, pad: new Padding(10, 7, 10, 7));
        _manualCodeWrap = WrapRoundedInput(_manualCodeBox, pad: new Padding(10, 7, 10, 7));
        _exampleContentBox.Multiline = true;
        _exampleContentBox.ReadOnly = true;
        _exampleContentWrap = WrapRoundedInput(_exampleContentBox, pad: new Padding(10, 7, 10, 7));

        _startOAuthButton.ApplyStyle(Palette, CornerStyle);
        _startImportButton.ApplyStyle(Palette, CornerStyle);
        _importCockpitButton.ApplyStyle(Palette, CornerStyle);

        if (!string.IsNullOrWhiteSpace(prefillEmail)) _pendingEmailBox.Text = prefillEmail.Trim();
        if (!string.IsNullOrWhiteSpace(prefillNotes)) { _pendingNoteBox.Text = prefillNotes.Trim(); _pendingNoteExpanded = true; }

        InitializeControls();
        if (_activeTab == AddAccountTab.OAuth) EnsurePreparedOAuthSession();
        ApplyActiveTabLayout();

        _oauthTimer.Tick += async (_, _) => await CheckAuthorizationAsync();
        Shown += async (_, _) =>
        {
            _shown = true;
            ActiveControl = _activeTab == AddAccountTab.OAuth ? _startOAuthButton : _startImportButton;
            if (_activeTab != AddAccountTab.OAuth) return;
            if (startOAuthClientKey is not null) await HandleStartOAuthAsync();
            else EnsurePreparedOAuthSession();
        };
    }

    public override void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        base.ApplyStyleUpdate(palette, cornerStyle, opacityPercent);
        _tabBarPanel.BackColor = palette.Surface;
        _bodyPanel.BackColor = palette.Surface;
        _oauthTabPanel.BackColor = palette.Surface;
        _tokenTabPanel.BackColor = palette.Surface;
        _importTabPanel.BackColor = palette.Surface;
        _pendingCardPanel.BackColor = palette.CardBackground;
        _exampleHeaderPanel.BackColor = palette.CardBackground;
        _exampleToggleLabel.ForeColor = palette.TextPrimary;
        _tokenBoxWrapper.BackColor = palette.CardBackground;
        _tokenTextBox.BackColor = palette.CardBackground;
        _tokenTextBox.ForeColor = palette.TextPrimary;
        _startOAuthButton.ApplyStyle(palette, cornerStyle);
        _startImportButton.ApplyStyle(palette, cornerStyle);
        _importCockpitButton.ApplyStyle(palette, cornerStyle);
        _configOAuthButton.AccentOverride = palette.AccentAntigravity;
        ModernMenuStyling.Apply(_oauthTypeMenu, palette, cornerStyle);
        _tabBarPanel.Invalidate();
        _pendingCardPanel.Invalidate(true);
        _exampleHeaderPanel.Invalidate();
        _tokenBoxWrapper.Invalidate();
    }

    private int S(double dip) => ScalePx(dip);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        AllowEscapeClose = !_isBusy;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal void SelectTabForPreview(AddAccountTab tab, bool expandExample = false)
    {
        _activeTab = tab;
        _tabSliderPos = (int)tab;
        _tabSliderVel = 0f;
        _exampleExpanded = expandExample;
        if (tab == AddAccountTab.OAuth) EnsurePreparedOAuthSession();
        ApplyActiveTabLayout();
        _tabBarPanel.Invalidate();
    }

    internal void SetEnterpriseClientForTest(bool enterprise)
    {
        if (_enterpriseAccountType == enterprise && !_useNativeCliOAuth) return;
        _enterpriseAccountType = enterprise;
        _useNativeCliOAuth = false;
        ResetPreparedOAuthSession();
        EnsurePreparedOAuthSession();
    }

    private void SetUseNativeCliOAuth(bool useNative)
    {
        if (_useNativeCliOAuth == useNative && (!useNative || !_enterpriseAccountType)) return;
        _useNativeCliOAuth = useNative;
        if (useNative) _enterpriseAccountType = false;
        ResetPreparedOAuthSession();
        EnsurePreparedOAuthSession();
    }

    private void InitializeControls()
    {
        // Unified modern draggable header matching SwitcherFlyoutForm
        Controls.Add(CreateModernHeader("添加账号", "支持 Google OAuth 授权、Token / JSON 批量导入与本机扫描", Palette.AccentAntigravity, heightDip: 58));

        // 3-tab segmented bar matching main panel's pill tabs
        _tabBarPanel.SetBounds(S(22), S(68), ClientSize.Width - S(44), S(38));
        _tabBarPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _tabBarPanel.BackColor = Palette.Surface;
        _tabBarPanel.Cursor = Cursors.Hand;
        _tabBarPanel.Paint += PaintSegmentedTabBar;
        _tabBarPanel.MouseUp += (_, e) =>
        {
            if (_isBusy || e.Button != MouseButtons.Left) return;
            SwitchTab((AddAccountTab)Math.Clamp(e.X / Math.Max(1, _tabBarPanel.Width / 3), 0, 2));
        };
        Controls.Add(_tabBarPanel);

        _bodyPanel.SetBounds(S(22), S(118), ClientSize.Width - S(44), ClientSize.Height - S(132));
        _bodyPanel.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _bodyPanel.BackColor = Palette.Surface;
        Controls.Add(_bodyPanel);

        InitOAuthTab();
        InitTokenTab();
        InitImportTab();
        _bodyPanel.Controls.AddRange([_oauthTabPanel, _tokenTabPanel, _importTabPanel]);
    }

    private void PaintSegmentedTabBar(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var trackBg = Palette.GetTrackBackground();
        var outerR = Math.Min(CardR, _tabBarPanel.Height / 2);
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, _tabBarPanel.Width - 1, _tabBarPanel.Height - 1), trackBg, Palette.Border, outerR);

        var labels = new[] { "OAuth 授权", "Token / JSON", "导入" };
        var pad = S(3);
        var itemW = (_tabBarPanel.Width - pad * 2) / 3;
        var itemH = _tabBarPanel.Height - pad * 2;
        var innerR = Math.Max(S(6), Math.Min(BtnR, itemH / 2));

        // Spring-sliding themed gradient tab indicator
        var sliderX = pad + _tabSliderPos * itemW;
        var sliderW = _tabSliderPos >= 1.98f ? (_tabBarPanel.Width - pad - (pad + 2 * itemW)) : itemW;
        var activePill = new Rectangle((int)MathF.Round(sliderX), pad, Math.Max(10, sliderW), itemH);
        var (gs, ge) = ThemeGradient(Palette, hovered: false);
        using (var p = GraphicsPaths.RoundedRect(activePill, innerR))
        using (var grad = new LinearGradientBrush(activePill, gs, ge, 0f))
        {
            g.FillPath(grad, p);
            g.SetClip(p);
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(46, Color.White), 1f), activePill.Left + innerR / 2, activePill.Top + 1, activePill.Right - innerR / 2, activePill.Top + 1);
            g.ResetClip();
        }

        for (var i = 0; i < 3; i++)
        {
            var r = new Rectangle(pad + i * itemW, pad, i == 2 ? (_tabBarPanel.Width - pad - (pad + i * itemW)) : itemW, itemH);
            var active = (int)_activeTab == i;
            var font = UiPaintCache.PixelFont(12.5, active, DeviceDpi);
            if (active)
                UiTypography.DrawAntiAliasedText(g, labels[i], font, r, Color.White);
            else
                UiTypography.DrawCrispText(g, labels[i], font, r, Palette.TextSecondary, trackBg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void InitOAuthTab()
    {
        _oauthTabPanel.Size = _bodyPanel.ClientSize;
        _oauthTabPanel.Dock = DockStyle.Fill;
        _oauthTabPanel.BackColor = Palette.Surface;

        // 1. Unified rounded "待授权账号" card
        _pendingCardPanel.BackColor = Palette.CardBackground;
        _pendingCardPanel.Paint += (_, e) =>
        {
            e.Graphics.Clear(Palette.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _pendingCardPanel.Width - 1, _pendingCardPanel.Height - 1), Palette.CardBackground, Palette.Border, CardR);
        };
        _pendingCardPanel.Controls.Add(new Label { Text = "待授权账号", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi), AutoSize = true, Location = new Point(S(14), S(10)), BackColor = Color.Transparent, Tag = "themed_sub" });

        _pendingEmailBox.PlaceholderText = "输入 Google 账号邮箱（自动填充 login_hint）";
        _pendingEmailBox.TextChanged += (_, _) => UpdateOAuthUrlWithLoginHint();

        _togglePendingNoteButton.Font = UiPaintCache.PixelFont(11.5, false, DeviceDpi);
        _togglePendingNoteButton.Click += (_, _) => { _pendingNoteExpanded = !_pendingNoteExpanded; ApplyActiveTabLayout(); };

        _pendingNoteBox.PlaceholderText = "可选：账号备注（授权完成后自动保留）";

        _savePendingButton.Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
        _savePendingButton.Click += (_, _) => HandleSavePendingCard();

        _pendingCardPanel.Controls.AddRange([_pendingEmailWrap, _togglePendingNoteButton, _pendingNoteWrap, _savePendingButton]);

        // 2. "授权链接" readonly rounded input + Copy button
        var urlLabel = new Label { Name = "urlLabel", Text = "授权链接", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi), AutoSize = true, Tag = "themed_sub" };
        _oauthUrlBox.ReadOnly = true;
        _oauthUrlBox.ForeColor = Palette.TextSecondary;
        _oauthUrlBox.Font = UiPaintCache.PixelFont(11.5, false, DeviceDpi, mono: true);

        _copyOAuthUrlButton.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        _copyOAuthUrlButton.Click += async (_, _) => await HandleCopyAuthorizationLinkAsync();

        // 3. Split Primary Action Button ("开始 OAuth 授权" + "▾" client type menu)
        _startOAuthButton.Text = "开始 OAuth 授权";
        _startOAuthButton.MainClicked += async (_, _) => await HandleStartOAuthAsync();
        _startOAuthButton.DropdownClicked += (_, _) => ShowOAuthTypeMenu();

        // 4. Secondary "我已授权，继续" button
        _continueOAuthButton.Font = UiPaintCache.PixelFont(12.4, false, DeviceDpi);
        _continueOAuthButton.Click += async (_, _) => await HandleContinueAfterAuthAsync();

        // 5. "手动输入回调地址" + "✓ 确认"
        var manualLabel = new Label { Name = "manualLabel", Text = "手动输入授权码 / 回调地址", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi), AutoSize = true, Tag = "themed_sub" };
        _manualCodeBox.Font = UiPaintCache.PixelFont(11.6, false, DeviceDpi, mono: true);
        _manualCodeBox.PlaceholderText = "粘贴授权码 (4/0A...) 或完整回调地址，例如：http://localhost:.../oauth-callback?code=...";

        _manualCodeBox.TextChanged += (_, _) =>
        {
            _pastedAt = _manualCodeBox.TextLength > 0 ? Environment.TickCount64 : 0;
        };
        _manualCodeBox.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await HandleManualOAuthSubmitAsync();
        };
        _submitManualCodeButton.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        _submitManualCodeButton.Click += async (_, _) => await HandleManualOAuthSubmitAsync();

        _oauthStatusLabel.ForeColor = Palette.TextSecondary;
        _oauthStatusLabel.Font = UiPaintCache.PixelFont(11.5, false, DeviceDpi);
        _oauthStatusLabel.AutoEllipsis = true;
        _oauthStatusLabel.TextAlign = ContentAlignment.MiddleLeft;

        _configOAuthButton.Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi);
        _configOAuthButton.Padding = Padding.Empty;
        _configOAuthButton.Visible = false;
        _configOAuthButton.Click += (_, _) => OpenOAuthClientConfigDialog();

        _oauthTabPanel.Controls.AddRange([_pendingCardPanel, urlLabel, _oauthUrlWrap, _copyOAuthUrlButton, _startOAuthButton, _continueOAuthButton, manualLabel, _manualCodeWrap, _submitManualCodeButton, _oauthStatusLabel, _configOAuthButton]);
        _oauthTabPanel.Resize += (_, _) => LayoutOAuthTab();
    }

    private void InitTokenTab()
    {
        _tokenTabPanel.Dock = DockStyle.Fill;
        _tokenTabPanel.BackColor = Palette.Surface;

        _tokenTabPanel.Controls.Add(new Label { Text = "粘贴 refresh_token 或账号 JSON，支持批量导入（也支持直接拖入文件）。", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.8, false, DeviceDpi), AutoSize = true, Location = new Point(0, S(2)), Tag = "themed_sub" });

        _exampleHeaderPanel.BackColor = Palette.CardBackground;
        _exampleHeaderPanel.Cursor = Cursors.Hand;
        _exampleHeaderPanel.Paint += (_, e) =>
        {
            e.Graphics.Clear(Palette.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _exampleHeaderPanel.Width - 1, _exampleHeaderPanel.Height - 1), Palette.CardBackground, Palette.Border, BtnR);
        };
        _exampleToggleLabel.Text = "▸ 示例";
        _exampleToggleLabel.ForeColor = Palette.TextPrimary;
        _exampleToggleLabel.BackColor = Color.Transparent;
        _exampleToggleLabel.Font = UiPaintCache.PixelFont(12.0, true, DeviceDpi);
        _exampleToggleLabel.AutoSize = true;
        _exampleToggleLabel.Location = new Point(S(12), S(8));
        _exampleToggleLabel.Cursor = Cursors.Hand;
        void ToggleEx(object? _, EventArgs __) { _exampleExpanded = !_exampleExpanded; ApplyActiveTabLayout(); }
        _exampleHeaderPanel.Click += ToggleEx;
        _exampleToggleLabel.Click += ToggleEx;
        _exampleHeaderPanel.Controls.Add(_exampleToggleLabel);

        _exampleContentBox.Font = UiPaintCache.PixelFont(11.4, false, DeviceDpi, mono: true);
        _exampleContentBox.Text = "格式 1 (JSON 数组): [{\"email\":\"user@gmail.com\",\"refresh_token\":\"1//0e...\"}]\r\n格式 2 (每行 token): 1//0eXXXXXXXX...\r\n格式 3 (分隔行): email----password----2fa----1//0eXXXXXXXX...";
        _exampleContentWrap.Visible = false;

        _tokenBoxWrapper.BackColor = Palette.CardBackground;
        _tokenBoxWrapper.Padding = new Padding(S(12), S(10), S(12), S(10));
        _tokenBoxWrapper.Paint += (_, e) =>
        {
            e.Graphics.Clear(Palette.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _tokenBoxWrapper.Width - 1, _tokenBoxWrapper.Height - 1), Palette.CardBackground, _tokenTextBox.Focused ? Palette.AccentAntigravity : Palette.Border, CardR, _tokenTextBox.Focused ? 1.35f : 1f);
        };

        _tokenTextBox.Multiline = true;
        _tokenTextBox.ScrollBars = ScrollBars.None;
        _tokenTextBox.BorderStyle = BorderStyle.None;
        _tokenTextBox.Dock = DockStyle.Fill;
        _tokenTextBox.BackColor = Palette.CardBackground;
        _tokenTextBox.ForeColor = Palette.TextPrimary;
        _tokenTextBox.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi, mono: true);
        _tokenTextBox.CustomPlaceholder = "支持格式: [{\"email\":\"xxx\",\"refresh_token\":\"1//...\"}] 或直接粘贴 refresh_token";
        _tokenTextBox.GotFocus += (_, _) => _tokenBoxWrapper.Invalidate();
        _tokenTextBox.LostFocus += (_, _) => _tokenBoxWrapper.Invalidate();
        _tokenTextBox.TextChanged += (_, _) =>
        {
            var sb = _tokenTextBox.GetLineFromCharIndex(_tokenTextBox.TextLength) >= 8 ? ScrollBars.Vertical : ScrollBars.None;
            if (_tokenTextBox.ScrollBars != sb) _tokenTextBox.ScrollBars = sb;
            _tokenTextBox.Invalidate();
        };
        _tokenTextBox.AllowDrop = true;
        _tokenTextBox.DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        _tokenTextBox.DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0 && File.Exists(f[0])) try { _tokenTextBox.Text = File.ReadAllText(f[0], Encoding.UTF8); } catch { } };
        _tokenBoxWrapper.Controls.Add(_tokenTextBox);

        _switchNowCheck.Text = "导入后立即切换到新账号";
        _switchNowCheck.Checked = _switchImmediately;
        _switchNowCheck.AutoSize = true;
        _switchNowCheck.ForeColor = Palette.TextSecondary;
        _switchNowCheck.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        _switchNowCheck.CheckedChanged += (_, _) => _switchImmediately = _switchNowCheck.Checked;

        _tokenStatusLabel.ForeColor = Palette.TextSecondary;
        _tokenStatusLabel.Font = UiPaintCache.PixelFont(11.6, false, DeviceDpi);
        _tokenStatusLabel.AutoEllipsis = true;

        _startImportButton.Text = "开始导入";
        _startImportButton.Size = new Size(S(136), S(38));
        _startImportButton.Click += async (_, _) => await HandleBatchTokenImportAsync();

        _tokenTabPanel.Controls.AddRange([_exampleHeaderPanel, _exampleContentWrap, _tokenBoxWrapper, _switchNowCheck, _tokenStatusLabel, _startImportButton]);
        _tokenTabPanel.Resize += (_, _) => LayoutTokenTab();
    }

    private void InitImportTab()
    {
        _importTabPanel.Size = _bodyPanel.ClientSize;
        _importTabPanel.Dock = DockStyle.Fill;
        _importTabPanel.BackColor = Palette.Surface;

        var cockpit = string.IsNullOrWhiteSpace(_antigravityHomeOverride) ? CockpitToolsImporter.InspectLocalInstallation() : new CockpitToolsDiscoverySummary(null, 0, 0);
        _importIntroLabel.Text = "从 Cockpit Tools 加密账号库、本机反重力客户端或本地备份文件一键导入：";
        _importIntroLabel.ForeColor = Palette.TextSecondary;
        _importIntroLabel.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        _importIntroLabel.AutoEllipsis = true;
        _importIntroLabel.Tag = "themed_sub";

        _importCockpitButton.Text = cockpit.AntigravityFileCount > 0
            ? $"从 Cockpit Tools 一键导入账号（检测到 {cockpit.AntigravityFileCount} 个）"
            : "从 Cockpit Tools 导入账号（自动检测或选择目录）";
        _importCockpitButton.Click += async (_, _) => await HandleImportCockpitToolsAsync();

        _scanLocalButton.Font = UiPaintCache.PixelFont(12.4, false, DeviceDpi);
        _scanLocalButton.Click += async (_, _) => await HandleScanLocalImportAsync();

        _pickFileButton.Font = UiPaintCache.PixelFont(12.4, false, DeviceDpi);
        _pickFileButton.Click += async (_, _) => await HandlePickFileImportAsync();

        _importStatusLabel.ForeColor = Palette.TextSecondary;
        _importStatusLabel.Font = UiPaintCache.PixelFont(11.6, false, DeviceDpi);
        _importStatusLabel.AutoEllipsis = true;

        _importTabPanel.Controls.AddRange([_importIntroLabel, _importCockpitButton, _scanLocalButton, _pickFileButton, _importStatusLabel]);
        _importTabPanel.Resize += (_, _) => LayoutImportTab();
    }

    private void SwitchTab(AddAccountTab tab)
    {
        if (_activeTab == tab) return;
        if (_activeTab == AddAccountTab.OAuth) ResetPreparedOAuthSession();
        _activeTab = tab;
        if (tab == AddAccountTab.OAuth) EnsurePreparedOAuthSession();
        ApplyActiveTabLayout();
        if (Visible && IsHandleCreated)
        {
            UiMotionClock.Request(_tabAnimKey, dt =>
            {
                if (IsDisposed || !_tabBarPanel.IsHandleCreated) return false;
                var keep = UiMotion.Spring(ref _tabSliderPos, ref _tabSliderVel, (int)_activeTab, 440f, 27f, dt, 0.002f);
                _tabBarPanel.Invalidate();
                return keep;
            });
        }
        else
        {
            _tabSliderPos = (int)tab;
            _tabSliderVel = 0f;
            _tabBarPanel.Invalidate();
        }
    }

    private void ApplyActiveTabLayout()
    {
        _oauthTabPanel.Visible = _activeTab == AddAccountTab.OAuth;
        _tokenTabPanel.Visible = _activeTab == AddAccountTab.TokenJson;
        _importTabPanel.Visible = _activeTab == AddAccountTab.Import;
        LayoutOAuthTab();
        LayoutTokenTab();
        LayoutImportTab();
    }

    private void LayoutImportTab()
    {
        var w = _importTabPanel.ClientSize.Width;
        if (w <= 0) return;
        _importIntroLabel.SetBounds(0, S(4), w, S(24));
        _importCockpitButton.SetBounds(0, S(38), w, S(44));
        _scanLocalButton.SetBounds(0, S(94), w, S(42));
        _pickFileButton.SetBounds(0, S(148), w, S(42));
        _importStatusLabel.SetBounds(0, S(204), w, S(76));
    }

    private void LayoutOAuthTab()
    {
        var w = _oauthTabPanel.ClientSize.Width;
        if (w <= 0) return;

        // 1. Pending OAuth Card
        var pad = S(14);
        var cardInnerW = w - pad * 2;
        var cy = S(30);
        _pendingEmailWrap.SetBounds(pad, cy, cardInnerW, S(34)); cy += S(42);
        var noteBtnW = S(72);
        _togglePendingNoteButton.SetBounds(pad, cy, noteBtnW, S(26));
        _pendingNoteWrap.Visible = _pendingNoteExpanded;
        if (_pendingNoteExpanded) _pendingNoteWrap.SetBounds(pad + noteBtnW + S(8), cy - S(2), cardInnerW - noteBtnW - S(8), S(30));
        cy += S(34);
        _savePendingButton.SetBounds(pad, cy, cardInnerW, S(34));
        var cardH = cy + S(46);
        _pendingCardPanel.SetBounds(0, 0, w, cardH);

        var y = cardH + S(12);
        if (_oauthTabPanel.Controls["urlLabel"] is Control ul) ul.Location = new Point(0, y);
        y += S(22);
        var copyW = S(64);
        _oauthUrlWrap.SetBounds(0, y, w - copyW - S(8), S(34));
        _copyOAuthUrlButton.SetBounds(w - copyW, y, copyW, S(34));

        y += S(44);
        _startOAuthButton.SetBounds(0, y, w, S(40));

        y += S(48);
        _continueOAuthButton.SetBounds(0, y, w, S(36));

        y += S(46);
        if (_oauthTabPanel.Controls["manualLabel"] is Control ml) ml.Location = new Point(0, y);
        y += S(22);
        var confirmW = S(82);
        _manualCodeWrap.SetBounds(0, y, w - confirmW - S(8), S(34));
        _submitManualCodeButton.SetBounds(w - confirmW, y, confirmW, S(34));

        y += S(40);
        _configOAuthButton.Visible = _needsOAuthClientConfig;
        if (_needsOAuthClientConfig)
        {
            var cfgW = S(96);
            _oauthStatusLabel.SetBounds(0, y, Math.Max(40, w - cfgW - S(8)), S(28));
            _configOAuthButton.SetBounds(w - cfgW, y, cfgW, S(28));
        }
        else
        {
            _oauthStatusLabel.SetBounds(0, y, w, S(28));
        }
    }

    private void LayoutTokenTab()
    {
        var w = _tokenTabPanel.ClientSize.Width;
        var h = _tokenTabPanel.ClientSize.Height;
        if (w <= 0 || h <= 0) return;

        _exampleHeaderPanel.SetBounds(0, S(28), w, S(34));
        _exampleToggleLabel.Text = _exampleExpanded ? "▾ 示例" : "▸ 示例";
        _exampleContentWrap.Visible = _exampleExpanded;
        var y = S(72);
        if (_exampleExpanded) { _exampleContentWrap.SetBounds(0, S(68), w, S(74)); y = S(150); }
        var boxH = Math.Max(S(110), h - y - S(82));
        _tokenBoxWrapper.SetBounds(0, y, w, boxH);
        _tokenStatusLabel.SetBounds(0, y + boxH + S(8), w, S(22));
        _switchNowCheck.Location = new Point(S(2), h - S(30));
        _startImportButton.Location = new Point(w - _startImportButton.Width, h - _startImportButton.Height);
    }

    private void ShowOAuthTypeMenu()
    {
        _oauthTypeMenu.Items.Clear();
        if (AntigravityNativeCliAuthService.IsAvailable(_appDataOverride))
        {
            var nativeItem = new ToolStripMenuItem("官方 Antigravity 原生 OAuth（免配置 · 推荐）") { Checked = _useNativeCliOAuth };
            nativeItem.Click += (_, _) => SetUseNativeCliOAuth(true);
            _oauthTypeMenu.Items.Add(nativeItem);
        }
        var stdItem = new ToolStripMenuItem("个人 Google 账号 (自定义本地 OAuth)") { Checked = !_useNativeCliOAuth && !_enterpriseAccountType };
        stdItem.Click += (_, _) => SetEnterpriseClientForTest(false);
        var gcpItem = new ToolStripMenuItem("企业 / GCP (Vertex AI)") { Checked = !_useNativeCliOAuth && _enterpriseAccountType };
        gcpItem.Click += (_, _) => SetEnterpriseClientForTest(true);
        var regenItem = new ToolStripMenuItem("重新生成授权链接");
        regenItem.Click += (_, _) => { ResetPreparedOAuthSession(); EnsurePreparedOAuthSession(); };
        var cfgItem = new ToolStripMenuItem("🔧 配置 / 清除本地 Google OAuth 客户端…");
        cfgItem.Click += (_, _) => OpenOAuthClientConfigDialog();
        var swCheck = new ToolStripMenuItem("授权后立即切换到该账号") { Checked = _switchImmediately };
        swCheck.Click += (_, _) => _switchImmediately = !_switchImmediately;
        _oauthTypeMenu.Items.AddRange([stdItem, gcpItem, new ToolStripSeparator(), regenItem, cfgItem, swCheck]);
        ModernMenuStyling.Apply(_oauthTypeMenu, Palette, CornerStyle);
        _oauthTypeMenu.Show(_startOAuthButton, new Point(_startOAuthButton.Width - S(260), _startOAuthButton.Height + 4));
    }

    private string OAuthClientKey => _enterpriseAccountType ? AntigravityOAuthService.GcpEnterpriseClientKey : AntigravityOAuthService.StandardClientKey;

    private void EnsurePreparedOAuthSession()
    {
        if (_useNativeCliOAuth)
        {
            _needsOAuthClientConfig = false;
            _oauthUrlBox.PlaceholderText = "正在生成官方授权链接…";
            LayoutOAuthTab();
            if (_shown && _nativeLoginSession is null && _nativeStartCts is null)
                _ = PrepareNativeAsync();
            return;
        }

        if (_oauthSession is not null && _oauthSession.ClientKey == OAuthClientKey)
        {
            UpdateOAuthUrlWithLoginHint();
            if (_shown && !_oauthTimer.Enabled) StartListening();
            return;
        }
        ResetPreparedOAuthSession();
        if (!AntigravityOAuthService.HasConfiguredClient(OAuthClientKey, _appDataOverride))
        {
            _needsOAuthClientConfig = true;
            SetStatus(_oauthStatusLabel, "未配置本地 OAuth 客户端（点右侧配置，或到「导入」页直接导入）。", isError: true);
            LayoutOAuthTab();
            return;
        }
        try
        {
            _needsOAuthClientConfig = false;
            _oauthSession = new AntigravityOAuthLoopbackSession(OAuthClientKey, _appDataOverride, _pendingEmailBox.Text);
            _oauthUrlBox.Text = _oauthSession.AuthorizationUrl;
            SetStatus(_oauthStatusLabel, "在任意浏览器打开链接，完成登录后将自动识别。");
            if (_shown) StartListening();
            LayoutOAuthTab();
        }
        catch (Exception ex) { SetStatus(_oauthStatusLabel, $"启动本地监听失败：{ex.Message}", isError: true); }
    }

    private void OpenOAuthClientConfigDialog()
    {
        using var dlg = new OAuthClientConfigDialog(Palette, _appDataOverride);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            if (dlg.ClearedConfig && AntigravityNativeCliAuthService.IsAvailable(_appDataOverride))
                _useNativeCliOAuth = true;
            else if (!dlg.ClearedConfig)
                _useNativeCliOAuth = false;
            ResetPreparedOAuthSession();
            EnsurePreparedOAuthSession();
        }
    }

    private void UpdateOAuthUrlWithLoginHint()
    {
        if (_useNativeCliOAuth && _nativeLoginSession is not null && _nativeLoginSession.IsProcessAlive)
        {
            _oauthUrlBox.Text = _nativeLoginSession.UpdateLoginHint(_pendingEmailBox.Text);
            return;
        }
        if (_oauthSession is null) return;
        _oauthUrlBox.Text = _oauthSession.UpdateLoginHint(_pendingEmailBox.Text);
    }

    private void HandleSavePendingCard()
    {
        var email = _pendingEmailBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
        {
            SetStatus(_oauthStatusLabel, "请先输入有效的 Google 账号邮箱后再保存待授权卡片。", isError: true);
            _pendingEmailBox.Focus();
            return;
        }
        try
        {
            var rec = AntigravityVault.SavePendingOAuthCard(email, _pendingNoteBox.Text, _appDataOverride);
            PendingCardSaved = true;
            SetStatus(_oauthStatusLabel, rec.IsPendingAuthorization
                ? $"已保存待授权卡片：{rec.Email}（可在总览中随时继续授权）"
                : $"该邮箱已在账号库中（{rec.Email}），已同步更新备注。", isSuccess: true);
        }
        catch (Exception ex) { SetStatus(_oauthStatusLabel, ex.Message, isError: true); }
    }

    private void StartListening()
    {
        _clipboardSequence = GetClipboardSequenceNumber();
        _oauthTimer.Start();
    }

    private void ResetPreparedOAuthSession()
    {
        _oauthTimer.Stop();
        _nativeStartCts?.Cancel();
        _nativeStartCts = null;
        _nativeLinkDelivered = false;
        _oauthSession?.Dispose(); _oauthSession = null;
        _nativeLoginSession?.Dispose(); _nativeLoginSession = null;
        _oauthUrlBox.Clear();
        _oauthUrlBox.PlaceholderText = "";
        _manualCodeBox.Clear();
        _startOAuthButton.Text = "开始 OAuth 授权";
        SetBusy(false);
    }

    private async Task PrepareNativeAsync(string? notice = null)
    {
        using var start = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _nativeStartCts = start;
        _startOAuthButton.Enabled = _continueOAuthButton.Enabled = _copyOAuthUrlButton.Enabled = _submitManualCodeButton.Enabled = false;
        _oauthUrlBox.PlaceholderText = "正在生成官方授权链接…";
        SetStatus(_oauthStatusLabel, notice ?? "正在生成官方授权链接…", isError: notice is not null);
        var hint = _pendingEmailBox.Text;
        var (session, error) = await Task.Run(() => AntigravityNativeCliLoginSession.StartAsync(hint, start.Token));
        if (IsDisposed || !ReferenceEquals(start, _nativeStartCts)) { session?.Dispose(); return; }
        _nativeStartCts = null;
        SetBusy(false);
        if (session is null)
        {
            _oauthUrlBox.PlaceholderText = "链接生成失败，点击下方按钮重试";
            SetStatus(_oauthStatusLabel, error ?? "官方授权链接生成失败。", isError: true);
            return;
        }
        _nativeLoginSession = session;
        _oauthUrlBox.Text = session.UpdateLoginHint(_pendingEmailBox.Text);
        SetStatus(_oauthStatusLabel, notice ?? "登录后自动识别。若浏览器显示授权码，直接复制即可自动提交。", isError: notice is not null);
        StartListening();
    }

    private async Task HandleCopyAuthorizationLinkAsync()
    {
        if (_isBusy || _nativeStartCts is not null) return;
        if (_useNativeCliOAuth)
        {
            // Refresh stale pre-generated session so the user always gets a full 60s window after copying.
            if (_nativeLoginSession is not null && !_nativeLinkDelivered && _nativeLoginSession.SecondsLeft < 52)
                ResetPreparedOAuthSession();
            if (_nativeLoginSession is null) await PrepareNativeAsync();
        }
        else EnsurePreparedOAuthSession();
        if (IsDisposed || _oauthUrlBox.TextLength == 0) return;
        try
        {
            Clipboard.SetText(_oauthUrlBox.Text);
            _clipboardSequence = GetClipboardSequenceNumber();
            _nativeLinkDelivered = true;
            SetStatus(_oauthStatusLabel, "已复制，支持其他浏览器。登录后复制页面授权码即可自动提交。", isSuccess: true);
            _manualCodeBox.Focus();
        }
        catch { SetStatus(_oauthStatusLabel, "剪贴板暂时不可用。", isError: true); }
    }

    private async Task HandleStartOAuthAsync()
    {
        if (_isBusy || _nativeStartCts is not null) return;
        if (_useNativeCliOAuth)
        {
            // Refresh stale idle session before opening browser so the user always starts with the full 60s window.
            if (_nativeLoginSession is not null && !_nativeLinkDelivered && _nativeLoginSession.SecondsLeft < 52)
                ResetPreparedOAuthSession();
            if (_nativeLoginSession is null) await PrepareNativeAsync();
        }
        else EnsurePreparedOAuthSession();
        if (IsDisposed) return;
        if (_needsOAuthClientConfig) { OpenOAuthClientConfigDialog(); return; }
        try
        {
            if (_nativeLoginSession is not null) { _nativeLoginSession.OpenInDefaultBrowser(); _nativeLinkDelivered = true; }
            else if (_oauthSession is not null) _oauthSession.OpenInDefaultBrowser();
            else return;
            SetStatus(_oauthStatusLabel, "浏览器已打开。登录后点击页面复制授权码，软件将自动完成添加。");
            _manualCodeBox.Focus();
        }
        catch { SetStatus(_oauthStatusLabel, "打开浏览器失败，请复制链接手动打开。", isError: true); }
    }

    private Task HandleContinueAfterAuthAsync() => CheckAuthorizationAsync(checkNow: true);
    private Task HandleManualOAuthSubmitAsync() => CheckAuthorizationAsync(checkNow: true, manual: true);

    private async Task CheckAuthorizationAsync(bool checkNow = false, bool manual = false)
    {
        if (IsDisposed || !Visible || _isBusy || _activeTab != AddAccountTab.OAuth || _nativeStartCts is not null) return;
        var native = _nativeLoginSession;
        var local = _oauthSession;
        if (native is null && local is null) { EnsurePreparedOAuthSession(); return; }

        // Check the terminal result before consuming any code. The CLI may already
        // have saved the account and exited while the browser was in front.
        var capture = native?.PollLogin();
        if (capture is { Success: false })
        {
            bool idleExpired = !_nativeLinkDelivered && !native!.CodeSubmitted;
            ResetPreparedOAuthSession();
            if (idleExpired) await PrepareNativeAsync("上个未使用的链接已过期，已自动刷新链接。");
            else await PrepareNativeAsync(capture.Message + " 已重新生成链接，点击开始授权重试。");
            return;
        }
        if (capture?.Token is not null || local?.HasCompletedCallback == true)
        {
            await CompleteAuthorizationAsync(capture, local);
            return;
        }

        if (native is not null)
        {
            if (native.CodeSubmitted) return;
            var caption = $"开始 OAuth 授权（剩余 {native.SecondsLeft} 秒）";
            if (_startOAuthButton.Text != caption) { _startOAuthButton.Text = caption; _startOAuthButton.Invalidate(); }
        }

        string raw = _manualCodeBox.Text.Trim();
        bool pasted = _pastedAt != 0 && Environment.TickCount64 - _pastedAt >= 350;
        if (pasted) _pastedAt = 0;
        if (raw.Length == 0 && !manual)
        {
            var sequence = GetClipboardSequenceNumber();
            if (sequence != _clipboardSequence)
            {
                try
                {
                    var text = Clipboard.GetText().Trim();
                    _clipboardSequence = sequence;
                    if (IsCopiedAuthorization(text, native?.State ?? local?.State)) raw = text;
                }
                catch (System.Runtime.InteropServices.ExternalException) { /* Retry on the next tick. */ }
            }
        }
        else if (!checkNow)
        {
            if (!pasted) return;
            if (AntigravityOAuthService.ExtractCodeFromManualInput(raw, out _) is not { Length: >= 20 })
            {
                SetStatus(_oauthStatusLabel, "请检查授权码是否完整，或粘贴本次登录后的回调地址。", isError: true);
                return;
            }
        }

        if (raw.Length == 0)
        {
            if (checkNow) SetStatus(_oauthStatusLabel, manual ? "请粘贴授权码或回调地址。" : "还未收到回调，仍在自动检测。若页面有授权码，请复制。");
            return;
        }
        string error;
        bool accepted = native is not null ? native.TrySubmitAuthorizationCode(raw, out error) : local!.TrySubmitManualInput(raw, out error);
        if (!accepted) { SetStatus(_oauthStatusLabel, error, isError: true); return; }
        _manualCodeBox.Clear();
        SetStatus(_oauthStatusLabel, "已收到授权码，正在等待授权结果…");
        if (local is not null) await CompleteAuthorizationAsync(null, local);
        else
        {
            _startOAuthButton.Text = "正在验证授权码…";
            _manualCodeBox.ReadOnly = true;
            _submitManualCodeButton.Enabled = _continueOAuthButton.Enabled = _copyOAuthUrlButton.Enabled = _startOAuthButton.Enabled = false;
        }
    }

    internal static bool IsCopiedAuthorization(string text, string? state)
    {
        if (text.Length is < 20 or > 8192) return false;
        if (!text.StartsWith("4/", StringComparison.Ordinal) && !text.StartsWith("4%2F", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(state) || !text.Contains("state=", StringComparison.Ordinal))) return false;
        return AntigravityOAuthService.TryValidateManualCode(text, state, out var code, out _) && code.Length >= 20;
    }

    private async Task CompleteAuthorizationAsync(NativeCliLoginCaptureResult? capture, AntigravityOAuthLoopbackSession? local)
    {
        _oauthTimer.Stop();
        SetBusy(true);
        using var exchange = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _opCts = exchange;
        try
        {
            SetStatus(_oauthStatusLabel, "已识别授权，正在保存账号…");
            (AntigravityAccountRecord? acc, string msg) result;
            if (capture?.Token is { } token)
            {
                _nativeLoginSession?.Dispose();
                _nativeLoginSession = null;
                result = await Task.Run(() => AntigravitySwitchCoordinator.CompleteTokenImportAsync(
                    token, capture.Email, token.ClientKey, _settings, _appDataOverride, exchange.Token));
            }
            else
            {
                var (code, error) = await local!.WaitForCallbackAsync(exchange.Token);
                if (string.IsNullOrEmpty(code)) { SetStatus(_oauthStatusLabel, error ?? "授权未完成。", isError: true); return; }
                result = await Task.Run(() => AntigravitySwitchCoordinator.CompleteOAuthCodeImportAsync(
                    code, local.RedirectUri, local.ClientKey, _settings, _appDataOverride, exchange.Token));
            }
            if (IsDisposed) return;
            var (acc, msg) = result;
            if (acc is null) { SetStatus(_oauthStatusLabel, msg, isError: true); return; }
            if (!string.IsNullOrWhiteSpace(_pendingNoteBox.Text) && string.IsNullOrWhiteSpace(acc.Notes))
                AntigravityVault.UpdateAccountMetadata(acc.AccountKey, _pendingNoteBox.Text, acc.Tags, _appDataOverride);
            ImportedAccounts = [acc];
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            if (!IsDisposed) SetStatus(_oauthStatusLabel, $"OAuth 授权失败：{ex.Message}", isError: true);
        }
        finally
        {
            _opCts = null;
            if (!IsDisposed && ImportedAccounts.Count == 0)
            {
                ResetPreparedOAuthSession();
                _oauthUrlBox.PlaceholderText = "本次授权未完成，点击开始授权或复制以获取新链接";
            }
        }
    }

    private async Task HandleBatchTokenImportAsync()
    {
        var raw = _tokenTextBox.Text.Trim();
        if (string.IsNullOrEmpty(raw)) { SetStatus(_tokenStatusLabel, "请先粘贴 refresh_token（以 1// 开头）或账号 JSON。", isError: true); return; }
        await RunBatchImportAsync(_tokenStatusLabel, (prog, ct) =>
            AntigravitySwitchCoordinator.ImportFromTextAsync(raw, AntigravityOAuthService.StandardClientKey, _settings, _appDataOverride, true, prog, ct),
            "未成功导入任何账号，请检查 Token 或网络。");
    }

    private async Task HandleImportCockpitToolsAsync()
    {
        string? customDir = null;
        var disc = CockpitToolsImporter.InspectLocalInstallation();
        if (!disc.Found || disc.AntigravityFileCount == 0)
        {
            using var fbd = new FolderBrowserDialog { Description = "选择 Cockpit Tools 数据目录 (~/.cockpit_tools)", UseDescriptionForTitle = true, ShowNewFolderButton = false };
            if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(fbd.SelectedPath)) return;
            customDir = fbd.SelectedPath;
        }
        await RunBatchImportAsync(_importStatusLabel, (prog, ct) =>
            CockpitToolsImporter.ImportAntigravityAccountsAsync(_settings, customDir, _appDataOverride, true, prog, ct),
            "未从 Cockpit Tools 导入到有效反重力账号。");
    }

    private Task HandleScanLocalImportAsync() => RunBatchImportAsync(_importStatusLabel, (prog, ct) =>
        AntigravitySwitchCoordinator.ImportFromLocalClientAsync(_settings, _antigravityHomeOverride, _appDataOverride, true, prog, ct),
        "未在本机发现可用的反重力登录凭据。");

    private async Task HandlePickFileImportAsync()
    {
        using var ofd = new OpenFileDialog { Title = "选择反重力凭据或备份文件", Filter = "凭据文件 (*.vscdb;*.json;*.txt)|*.vscdb;*.json;*.txt|所有文件 (*.*)|*.*", CheckFileExists = true };
        if (ofd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(ofd.FileName)) return;
        await RunBatchImportAsync(_importStatusLabel, (prog, ct) =>
            AntigravitySwitchCoordinator.ImportFromFileAsync(ofd.FileName, _settings, _appDataOverride, true, prog, ct),
            "文件中未找到有效的反重力凭据。");
    }

    private async Task RunBatchImportAsync(Label statusLabel, Func<Action<int, int, string>, CancellationToken, Task<AntigravityBatchImportResult>> runner, string emptyError)
    {
        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try
        {
            var res = await Task.Run(() => runner((_, _, msg) => { if (!IsDisposed && IsHandleCreated) BeginInvoke(() => SetStatus(statusLabel, msg)); }, _opCts.Token));
            if (res.ImportedCount > 0)
            {
                ImportedAccounts = res.ImportedAccounts;
                var msg = res.FailedCount == 0 ? $"成功导入 {res.ImportedCount} 个反重力账号！" : $"成功导入 {res.ImportedCount} 个，跳过/失败 {res.FailedCount} 个（{res.LastError}）。";
                SetStatus(statusLabel, msg, isSuccess: true);
                if (res.FailedCount == 0) { await Task.Delay(550); if (!IsDisposed) { DialogResult = DialogResult.OK; Close(); } }
            }
            else SetStatus(statusLabel, res.LastError ?? emptyError, isError: true);
        }
        catch (Exception ex) { SetStatus(statusLabel, $"导入异常：{ex.Message}", isError: true); }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        foreach (Control c in new Control[] { _startImportButton, _startOAuthButton, _continueOAuthButton, _copyOAuthUrlButton, _submitManualCodeButton, _savePendingButton, _importCockpitButton, _scanLocalButton, _pickFileButton })
            c.Enabled = !busy;
        _manualCodeBox.ReadOnly = _tokenTextBox.ReadOnly = _pendingEmailBox.ReadOnly = busy;
        _startImportButton.Text = busy ? "导入中…" : "开始导入";
    }

    private void SetStatus(Label target, string text, bool isError = false, bool isSuccess = false)
    {
        target.Text = text;
        target.ForeColor = isError ? Color.FromArgb(239, 68, 68) : isSuccess ? Palette.HealthyDot : Palette.TextSecondary;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _oauthTimer.Dispose();
            _nativeStartCts?.Cancel();
            _nativeStartCts = null;
            try { _opCts?.Cancel(); } catch { }
            _opCts?.Dispose();
            _oauthSession?.Dispose();
            _nativeLoginSession?.Dispose();
            _oauthTypeMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class MultilinePlaceholderTextBox : TextBox
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string CustomPlaceholder { get; set; } = string.Empty;
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg is 0x000F or 0x0317 or 0x0318 && string.IsNullOrEmpty(Text) && !string.IsNullOrEmpty(CustomPlaceholder))
            {
                using var g = m.Msg == 0x000F ? Graphics.FromHwnd(Handle) : (m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : null);
                if (g is not null)
                    TextRenderer.DrawText(g, CustomPlaceholder, Font, new Rectangle(2, 2, Math.Max(10, ClientSize.Width - 4), Math.Max(10, ClientSize.Height - 4)), Color.FromArgb(148, 163, 184), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
            }
        }
    }

    private sealed class GradientPillButton : Control
    {
        private bool _hovered, _pressed;
        private float _hoverT, _pressT, _rippleT = 1f;
        private Point _rippleOrigin;
        private SwitcherPalette _palette = ModernFormBase.GlobalPalette;
        private UiCornerStyle _cornerStyle = ModernFormBase.GlobalCornerStyle;

        public GradientPillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public void ApplyStyle(SwitcherPalette palette, UiCornerStyle cornerStyle)
        {
            _palette = palette;
            _cornerStyle = cornerStyle;
            Invalidate();
        }

        private void RequestMotion()
        {
            if (IsDisposed || !IsHandleCreated) return;
            UiMotionClock.Request(this, dt =>
            {
                if (IsDisposed || !IsHandleCreated) return false;
                var alive = false;
                alive |= UiMotion.Damp(ref _hoverT, _hovered ? 1f : 0f, 16f, dt);
                alive |= UiMotion.Damp(ref _pressT, _pressed ? 1f : 0f, 24f, dt);
                if (_rippleT < 1f) { _rippleT = MathF.Min(1f, _rippleT + dt * 3f); if (_rippleT < 1f) alive = true; }
                Invalidate();
                return alive;
            });
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; RequestMotion(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; RequestMotion(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && Enabled) { _pressed = true; _rippleOrigin = e.Location; _rippleT = 0f; RequestMotion(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (_pressed) { _pressed = false; RequestMotion(); } }
        protected override void Dispose(bool disposing) { if (disposing) UiMotionClock.Cancel(this); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? _palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
            var sink = _pressT > 0.35f && Enabled ? 1 : 0;
            var r = new Rectangle(0, sink, Math.Max(1, Width - 1), Math.Max(1, Height - 1 - sink));
            var rad = (int)Math.Round(UiStyleMetrics.ButtonRadius(_cornerStyle) * dpi / 96.0, MidpointRounding.AwayFromZero);
            var (baseS, baseE) = ThemeGradient(_palette, false);
            var (hovS, hovE) = ThemeGradient(_palette, true);
            var gs = Enabled ? UiMotion.LerpColor(baseS, hovS, _hoverT) : Color.FromArgb(128, 138, 152);
            var ge = Enabled ? UiMotion.LerpColor(baseE, hovE, _hoverT) : Color.FromArgb(110, 120, 134);
            using var p = GraphicsPaths.RoundedRect(r, rad);
            using var grad = new LinearGradientBrush(r, gs, ge, 0f);
            g.FillPath(grad, p);
            if (Enabled)
            {
                g.SetClip(p);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb((int)(46 + _hoverT * 28), Color.White), 1f), r.Left + rad / 2, r.Top + 1, r.Right - rad / 2, r.Top + 1);
                if (_rippleT < 1f)
                {
                    var ease = UiMotion.EaseOutCubic(_rippleT);
                    var rr = MathF.Max(6f, MathF.Sqrt(r.Width * r.Width + r.Height * r.Height) * 0.72f * ease);
                    var a = (int)MathF.Round((1f - ease) * 68f);
                    if (a > 2) g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a, Color.White)), _rippleOrigin.X - rr, _rippleOrigin.Y - rr, rr * 2f, rr * 2f);
                }
                g.ResetClip();
            }
            var font = UiPaintCache.PixelFont(12.8, true, dpi);
            UiTypography.DrawAntiAliasedText(g, Text, font, r, Color.White);
        }
    }

    private sealed class SplitOAuthButton : Control
    {
        private int _hoverPart; // 0=none, 1=main, 2=dropdown
        private bool _pressed;
        private float _mainHoverT, _dropHoverT, _pressT, _rippleT = 1f;
        private Point _rippleOrigin;
        private SwitcherPalette _palette = ModernFormBase.GlobalPalette;
        private UiCornerStyle _cornerStyle = ModernFormBase.GlobalCornerStyle;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public SwitcherPalette Palette { get => _palette; set { _palette = value; Invalidate(); } }
        public event EventHandler? MainClicked;
        public event EventHandler? DropdownClicked;

        private int DropW => (int)Math.Round(38 * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0);

        public SplitOAuthButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public void ApplyStyle(SwitcherPalette palette, UiCornerStyle cornerStyle)
        {
            _palette = palette;
            _cornerStyle = cornerStyle;
            Invalidate();
        }

        private void RequestMotion()
        {
            if (IsDisposed || !IsHandleCreated) return;
            UiMotionClock.Request(this, dt =>
            {
                if (IsDisposed || !IsHandleCreated) return false;
                var alive = false;
                alive |= UiMotion.Damp(ref _mainHoverT, _hoverPart == 1 ? 1f : 0f, 16f, dt);
                alive |= UiMotion.Damp(ref _dropHoverT, _hoverPart == 2 ? 1f : 0f, 16f, dt);
                alive |= UiMotion.Damp(ref _pressT, _pressed ? 1f : 0f, 24f, dt);
                if (_rippleT < 1f) { _rippleT = MathF.Min(1f, _rippleT + dt * 3f); if (_rippleT < 1f) alive = true; }
                Invalidate();
                return alive;
            });
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); var p = e.X >= Width - DropW ? 2 : 1; if (p != _hoverPart) { _hoverPart = p; RequestMotion(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hoverPart != 0 || _pressed) { _hoverPart = 0; _pressed = false; RequestMotion(); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && Enabled) { _pressed = true; _rippleOrigin = e.Location; _rippleT = 0f; RequestMotion(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_pressed) { _pressed = false; RequestMotion(); }
            if (e.Button != MouseButtons.Left || !Enabled) return;
            if (e.X >= Width - DropW) DropdownClicked?.Invoke(this, EventArgs.Empty);
            else MainClicked?.Invoke(this, EventArgs.Empty);
        }
        protected override void Dispose(bool disposing) { if (disposing) UiMotionClock.Cancel(this); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? _palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
            var dropW = DropW;
            var mainW = Math.Max(40, Width - dropW);
            var sink = _pressT > 0.35f && Enabled ? 1 : 0;
            var full = new Rectangle(0, sink, Math.Max(1, Width - 1), Math.Max(1, Height - 1 - sink));
            var mainRect = new Rectangle(0, sink, mainW, Math.Max(1, Height - 1 - sink));
            var dropRect = new Rectangle(mainW, sink, Math.Max(1, Width - mainW - 1), Math.Max(1, Height - 1 - sink));
            var rad = (int)Math.Round(UiStyleMetrics.ButtonRadius(_cornerStyle) * dpi / 96.0, MidpointRounding.AwayFromZero);
            var icoSz = (int)Math.Round(13 * dpi / 96.0);
            var (baseS, baseE) = ThemeGradient(_palette, false);
            var (hovS, hovE) = ThemeGradient(_palette, true);
            var gs = Enabled ? UiMotion.LerpColor(baseS, hovS, _mainHoverT) : Color.FromArgb(128, 138, 152);
            var ge = Enabled ? UiMotion.LerpColor(baseE, hovE, _mainHoverT) : Color.FromArgb(110, 120, 134);

            using (var fullPath = GraphicsPaths.RoundedRect(full, rad))
            {
                g.SetClip(fullPath);
                using var grad = new LinearGradientBrush(mainRect, gs, ge, 0f);
                g.FillRectangle(grad, mainRect);
                if (Enabled) g.DrawLine(UiPaintCache.Pen(Color.FromArgb((int)(46 + _mainHoverT * 28), Color.White), 1f), mainRect.Left + rad / 2, mainRect.Top + 1, mainRect.Right, mainRect.Top + 1);
                var dropBg = UiMotion.LerpColor(_palette.CardBackground, _palette.CardHover, _dropHoverT);
                g.FillRectangle(UiPaintCache.Brush(dropBg), dropRect);
                if (Enabled && _rippleT < 1f)
                {
                    var ease = UiMotion.EaseOutCubic(_rippleT);
                    var rr = MathF.Max(6f, MathF.Sqrt(full.Width * full.Width + full.Height * full.Height) * 0.65f * ease);
                    var a = (int)MathF.Round((1f - ease) * 60f);
                    if (a > 2) g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a, Color.White)), _rippleOrigin.X - rr, _rippleOrigin.Y - rr, rr * 2f, rr * 2f);
                }
                g.DrawLine(UiPaintCache.Pen(_palette.Border), mainW, sink, mainW, Height);
                g.ResetClip();
                g.DrawPath(UiPaintCache.Pen(_palette.Border), fullPath);
            }

            var font = UiPaintCache.PixelFont(12.8, true, dpi);
            var textW = TextRenderer.MeasureText(Text, font).Width;
            var gap = Math.Max(4, icoSz / 2);
            var iconX = Math.Max(12, (mainW - textW - icoSz - gap) / 2);
            UiIcons.ExternalLink(g, new Rectangle(iconX, sink + (Height - sink - icoSz) / 2, icoSz, icoSz), Color.White);
            UiTypography.DrawAntiAliasedText(g, Text, font, new Rectangle(iconX + icoSz + gap, sink, Math.Max(10, mainW - iconX - icoSz - gap - 4), Height - sink), Color.White, StringAlignment.Near, StringAlignment.Center);
            UiIcons.ChevronDown(g, new Point(dropRect.Left + dropRect.Width / 2, sink + (Height - sink) / 2 + (int)MathF.Round(_dropHoverT)), UiMotion.LerpColor(_palette.TextSecondary, _palette.AccentAntigravity, _dropHoverT));
        }
    }

    private sealed class OAuthClientConfigDialog : ModernFormBase
    {
        private readonly string? _appDataOverride;
        private readonly TextBox _idBox = new(), _secBox = new();
        private readonly Label _hintLabel = new();
        public bool ClearedConfig { get; private set; }

        public OAuthClientConfigDialog(SwitcherPalette palette, string? appDataOverride) : base(palette)
        {
            _appDataOverride = appDataOverride;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            DragHeaderHeight = 56;
            Font = UiPaintCache.PixelFont(12.5, false, DeviceDpi);
            ClientSize = new Size(ScalePx(490), ScalePx(312));

            var clients = AntigravityOAuthService.GetConfiguredClients(appDataOverride);
            var existing = clients.FirstOrDefault(c => !c.IsGcpEnterprise) ?? clients.FirstOrDefault();
            if (existing is not null) { _idBox.Text = existing.ClientId; _secBox.Text = existing.ClientSecret; }

            Controls.Add(CreateModernHeader("配置本地 Google OAuth 客户端", "填写 Client ID / Secret 或导入 client_secret_*.json", Palette.AccentAntigravity, heightDip: 56));

            var pad = ScalePx(20);
            var fullW = ClientSize.Width - pad * 2;
            Controls.Add(new Label { Text = "Client ID：", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi), AutoSize = true, Location = new Point(pad, ScalePx(70)), Tag = "themed_sub" });
            _idBox.PlaceholderText = "例如：1071006060591-xxxx.apps.googleusercontent.com";
            var idWrap = WrapRoundedInput(_idBox, pad: new Padding(10, 6, 10, 6));
            idWrap.SetBounds(pad, ScalePx(92), fullW, ScalePx(34));
            Controls.Add(idWrap);

            Controls.Add(new Label { Text = "Client Secret：", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi), AutoSize = true, Location = new Point(pad, ScalePx(138)), Tag = "themed_sub" });
            _secBox.PlaceholderText = "例如：GOCSPX-...";
            var secWrap = WrapRoundedInput(_secBox, pad: new Padding(10, 6, 10, 6));
            secWrap.SetBounds(pad, ScalePx(160), fullW, ScalePx(34));
            Controls.Add(secWrap);

            _hintLabel.SetBounds(pad, ScalePx(206), fullW, ScalePx(22));
            _hintLabel.ForeColor = Palette.TextSecondary;
            _hintLabel.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
            _hintLabel.AutoEllipsis = true;
            _hintLabel.Text = $"将保存至：{AntigravityOAuthService.GetOAuthClientsConfigPath(appDataOverride)}";
            Controls.Add(_hintLabel);

            var importBtn = MakeFlatButton("导入 JSON 文件…");
            importBtn.SetBounds(pad, ScalePx(254), ScalePx(126), ScalePx(34));
            importBtn.Click += (_, _) => ImportJsonFile();

            var clearBtn = MakeFlatButton("清除配置");
            clearBtn.SetBounds(importBtn.Right + ScalePx(8), ScalePx(254), ScalePx(84), ScalePx(34));
            clearBtn.Visible = File.Exists(AntigravityOAuthService.GetOAuthClientsConfigPath(appDataOverride));
            clearBtn.Click += (_, _) => ClearAndClose();

            var cancelBtn = MakeFlatButton("取消");
            cancelBtn.SetBounds(ClientSize.Width - pad - ScalePx(76), ScalePx(254), ScalePx(76), ScalePx(34));
            cancelBtn.DialogResult = DialogResult.Cancel;

            var saveBtn = MakeFlatButton("保存并启用", true, Palette.AccentAntigravity);
            saveBtn.SetBounds(cancelBtn.Left - ScalePx(108), ScalePx(254), ScalePx(100), ScalePx(34));
            saveBtn.Click += (_, _) => SaveAndClose();

            Controls.AddRange([importBtn, clearBtn, saveBtn, cancelBtn]);
            AcceptButton = saveBtn;
            CancelButton = cancelBtn;
        }

        private void ClearAndClose()
        {
            try
            {
                AntigravityOAuthService.DeleteLocalClientsConfig(_appDataOverride);
                ClearedConfig = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex) { _hintLabel.ForeColor = Color.FromArgb(239, 68, 68); _hintLabel.Text = $"清除失败：{ex.Message}"; }
        }

        private void ImportJsonFile()
        {
            using var ofd = new OpenFileDialog { Title = "选择 Google OAuth 客户端 JSON (client_secret_*.json / oauth-clients.json)", Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*", CheckFileExists = true };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                if (AntigravityOAuthService.TryParseClientConfigJson(File.ReadAllText(ofd.FileName, Encoding.UTF8), out var sId, out var sSec, out var gId, out var gSec))
                {
                    _idBox.Text = sId ?? gId ?? string.Empty;
                    _secBox.Text = sSec ?? gSec ?? string.Empty;
                    _hintLabel.ForeColor = Palette.HealthyDot;
                    _hintLabel.Text = "已从 JSON 解析出 Client ID 与 Client Secret，点「保存并启用」生效。";
                }
                else
                {
                    _hintLabel.ForeColor = Color.FromArgb(239, 68, 68);
                    _hintLabel.Text = "未在该 JSON 中找到有效的 client_id 与 client_secret 字段。";
                }
            }
            catch (Exception ex) { _hintLabel.ForeColor = Color.FromArgb(239, 68, 68); _hintLabel.Text = $"读取失败：{ex.Message}"; }
        }

        private void SaveAndClose()
        {
            var id = _idBox.Text.Trim();
            var sec = _secBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(sec))
            {
                _hintLabel.ForeColor = Color.FromArgb(239, 68, 68);
                _hintLabel.Text = "请填写完整的 Client ID 和 Client Secret。";
                return;
            }
            try
            {
                AntigravityOAuthService.SaveLocalClientsConfig(id, sec, appDataRoot: _appDataOverride);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex) { _hintLabel.ForeColor = Color.FromArgb(239, 68, 68); _hintLabel.Text = $"保存失败：{ex.Message}"; }
        }
    }
}
