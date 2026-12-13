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
    private static readonly Color GradStart = Color.FromArgb(29, 99, 237);
    private static readonly Color GradEnd = Color.FromArgb(13, 148, 136);

    private readonly SwitcherSettings _settings;
    private readonly string? _antigravityHomeOverride;
    private readonly string? _appDataOverride;

    private AddAccountTab _activeTab;
    private bool _enterpriseAccountType;
    private bool _exampleExpanded;
    private bool _pendingNoteExpanded;
    private bool _isBusy;
    private bool _needsOAuthClientConfig;
    private bool _isWaitingOAuthCallback;
    private bool _switchImmediately = true;

    private AntigravityOAuthLoopbackSession? _oauthSession;
    private CancellationTokenSource? _oauthWaitCts;
    private CancellationTokenSource? _opCts;

    private readonly Panel _tabBarPanel = new();
    private readonly Panel _bodyPanel = new();
    private readonly ContextMenuStrip _oauthTypeMenu = new();

    // OAuth tab controls (preserves test-verified field names!)
    private readonly Panel _oauthTabPanel = new();
    private readonly Panel _pendingCardPanel = new();
    private readonly TextBox _pendingEmailBox = new();
    private readonly Panel _pendingEmailWrap;
    private readonly Button _togglePendingNoteButton = new();
    private readonly TextBox _pendingNoteBox = new();
    private readonly Panel _pendingNoteWrap;
    private readonly Button _savePendingButton = new();
    private readonly TextBox _oauthUrlBox = new();
    private readonly Panel _oauthUrlWrap;
    private readonly Button _copyOAuthUrlButton = new();
    private readonly SplitOAuthButton _startOAuthButton = new();
    private readonly Button _continueOAuthButton = new();
    private readonly TextBox _manualCodeBox = new();
    private readonly Panel _manualCodeWrap;
    private readonly Button _submitManualCodeButton = new();
    private readonly Label _oauthStatusLabel = new();
    private readonly Button _configOAuthButton = new();

    // Token / JSON tab controls
    private readonly Panel _tokenTabPanel = new();
    private readonly Panel _exampleHeaderPanel = new();
    private readonly Label _exampleToggleLabel = new();
    private readonly TextBox _exampleContentBox = new();
    private readonly Panel _tokenBoxWrapper = new();
    private readonly MultilinePlaceholderTextBox _tokenTextBox = new();
    private readonly CheckBox _switchNowCheck = new();
    private readonly Label _tokenStatusLabel = new();
    private readonly GradientPillButton _startImportButton = new();

    // Import tab controls
    private readonly Panel _importTabPanel = new();
    private readonly Label _importIntroLabel = new();
    private readonly GradientPillButton _importCockpitButton = new();
    private readonly Button _scanLocalButton = new();
    private readonly Button _pickFileButton = new();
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
        _antigravityHomeOverride = antigravityHomeOverride;
        _appDataOverride = appDataOverride;
        _enterpriseAccountType = AntigravityOAuthService.IsGcpEnterpriseClient(startOAuthClientKey);

        ShowInTaskbar = false;
        TopMost = true;
        Font = UiTypography.CreatePointFont(9.5f);
        Text = "添加账号";
        ClientSize = new Size(S(580), S(564));
        _oauthTypeMenu.Font = UiTypography.CreatePointFont(9.5f);

        _pendingEmailWrap = WrapRoundedInput(_pendingEmailBox, 8, new Padding(10, 7, 10, 7));
        _pendingNoteWrap = WrapRoundedInput(_pendingNoteBox, 8, new Padding(10, 6, 10, 6));
        _oauthUrlWrap = WrapRoundedInput(_oauthUrlBox, 8, new Padding(10, 7, 10, 7));
        _manualCodeWrap = WrapRoundedInput(_manualCodeBox, 8, new Padding(10, 7, 10, 7));
        _startOAuthButton.Palette = Palette;

        if (!string.IsNullOrWhiteSpace(prefillEmail)) _pendingEmailBox.Text = prefillEmail.Trim();
        if (!string.IsNullOrWhiteSpace(prefillNotes)) { _pendingNoteBox.Text = prefillNotes.Trim(); _pendingNoteExpanded = true; }

        InitializeControls();
        if (_activeTab == AddAccountTab.OAuth) EnsurePreparedOAuthSession();
        ApplyActiveTabLayout();

        Shown += async (_, _) =>
        {
            if (startOAuthClientKey is not null) await HandleStartOAuthAsync();
            else ActiveControl = _activeTab == AddAccountTab.OAuth ? _startOAuthButton : _startImportButton;
        };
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
        _exampleExpanded = expandExample;
        if (tab == AddAccountTab.OAuth) EnsurePreparedOAuthSession();
        ApplyActiveTabLayout();
        _tabBarPanel.Invalidate();
    }

    internal void SetEnterpriseClientForTest(bool enterprise)
    {
        if (_enterpriseAccountType == enterprise) return;
        _enterpriseAccountType = enterprise;
        CancelPendingOAuthWait();
        ResetPreparedOAuthSession();
        EnsurePreparedOAuthSession();
    }

    private void InitializeControls()
    {
        // Clean header
        var header = new Panel { Bounds = new Rectangle(0, 0, ClientSize.Width, S(52)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Palette.Surface };
        header.Paint += (_, e) => e.Graphics.DrawLine(UiPaintCache.Pen(Palette.Border), 0, header.Height - 1, header.Width, header.Height - 1);
        header.Controls.Add(new Label { Text = "添加账号", Font = UiTypography.CreatePointFont(13f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(S(22), S(13)) });
        var closeBtn = new Button { Text = "✕", FlatStyle = FlatStyle.Flat, ForeColor = Palette.TextSecondary, Size = new Size(S(32), S(32)), Location = new Point(ClientSize.Width - S(44), S(10)), Anchor = AnchorStyles.Top | AnchorStyles.Right, Cursor = Cursors.Hand };
        closeBtn.FlatAppearance.BorderSize = 0;
        closeBtn.FlatAppearance.MouseOverBackColor = Palette.SurfaceHover;
        closeBtn.Click += (_, _) => Close();
        header.Controls.Add(closeBtn);
        Controls.Add(header);

        // 3-tab segmented bar matching Cockpit screenshot
        _tabBarPanel.SetBounds(S(22), S(64), ClientSize.Width - S(44), S(40));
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

        _bodyPanel.SetBounds(S(22), S(116), ClientSize.Width - S(44), ClientSize.Height - S(130));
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
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var trackBg = Palette.GetTrackBackground();
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, _tabBarPanel.Width - 1, _tabBarPanel.Height - 1), trackBg, Palette.Border, S(11));

        var labels = new[] { "OAuth 授权", "Token / JSON", "导入" };
        var pad = S(3);
        var itemW = (_tabBarPanel.Width - pad * 2) / 3;
        var itemH = _tabBarPanel.Height - pad * 2;
        for (var i = 0; i < 3; i++)
        {
            var r = new Rectangle(pad + i * itemW, pad, i == 2 ? (_tabBarPanel.Width - pad - (pad + i * itemW)) : itemW, itemH);
            var active = (int)_activeTab == i;
            if (active)
            {
                using var p = GraphicsPaths.RoundedRect(r, S(8));
                using var grad = new LinearGradientBrush(r, GradStart, GradEnd, 0f);
                g.FillPath(grad, p);
            }

            var font = UiPaintCache.PixelFont(13.0, active, DeviceDpi);
            TextRenderer.DrawText(g, labels[i], font, r, active ? Color.White : Palette.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void InitOAuthTab()
    {
        _oauthTabPanel.Size = _bodyPanel.ClientSize;
        _oauthTabPanel.Dock = DockStyle.Fill;
        _oauthTabPanel.BackColor = Palette.Surface;

        // 1. Cockpit-style "待授权账号" rounded card
        _pendingCardPanel.BackColor = Palette.CardBackground;
        _pendingCardPanel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _pendingCardPanel.Width - 1, _pendingCardPanel.Height - 1), Palette.CardBackground, Palette.Border, S(10));
        };
        _pendingCardPanel.Controls.Add(new Label { Text = "待授权账号", ForeColor = Palette.TextSecondary, Font = UiTypography.CreatePointFont(8.8f), AutoSize = true, Location = new Point(S(14), S(10)), BackColor = Palette.CardBackground });

        _pendingEmailBox.PlaceholderText = "输入 Google 账号邮箱（自动填充 login_hint）";
        _pendingEmailBox.TextChanged += (_, _) => UpdateOAuthUrlWithLoginHint();

        _togglePendingNoteButton.Text = "加备注";
        _togglePendingNoteButton.FlatStyle = FlatStyle.Flat;
        _togglePendingNoteButton.FlatAppearance.BorderColor = Palette.Border;
        _togglePendingNoteButton.BackColor = Palette.Surface;
        _togglePendingNoteButton.ForeColor = Palette.TextSecondary;
        _togglePendingNoteButton.Font = UiTypography.CreatePointFont(8.5f);
        _togglePendingNoteButton.Cursor = Cursors.Hand;
        _togglePendingNoteButton.Click += (_, _) => { _pendingNoteExpanded = !_pendingNoteExpanded; ApplyActiveTabLayout(); };

        _pendingNoteBox.PlaceholderText = "可选：账号备注（授权完成后自动保留）";

        _savePendingButton.Text = "保存待授权卡片";
        _savePendingButton.FlatStyle = FlatStyle.Flat;
        _savePendingButton.FlatAppearance.BorderColor = Palette.Border;
        _savePendingButton.FlatAppearance.MouseOverBackColor = Palette.CardHover;
        _savePendingButton.BackColor = Palette.Surface;
        _savePendingButton.ForeColor = Palette.TextPrimary;
        _savePendingButton.Cursor = Cursors.Hand;
        _savePendingButton.Click += (_, _) => HandleSavePendingCard();

        _pendingCardPanel.Controls.AddRange([_pendingEmailWrap, _togglePendingNoteButton, _pendingNoteWrap, _savePendingButton]);

        // 2. "授权链接" readonly rounded input + Copy button
        var urlLabel = new Label { Name = "urlLabel", Text = "授权链接", ForeColor = Palette.TextSecondary, Font = UiTypography.CreatePointFont(8.8f), AutoSize = true };
        _oauthUrlBox.ReadOnly = true;
        _oauthUrlBox.ForeColor = Palette.TextSecondary;
        _oauthUrlBox.Font = new Font(UiTypography.MonoFamilyName, 8.5f);

        _copyOAuthUrlButton.Text = "复制";
        _copyOAuthUrlButton.FlatStyle = FlatStyle.Flat;
        _copyOAuthUrlButton.FlatAppearance.BorderColor = Palette.Border;
        _copyOAuthUrlButton.FlatAppearance.MouseOverBackColor = Palette.CardHover;
        _copyOAuthUrlButton.BackColor = Palette.CardBackground;
        _copyOAuthUrlButton.ForeColor = Palette.TextPrimary;
        _copyOAuthUrlButton.Cursor = Cursors.Hand;
        _copyOAuthUrlButton.Click += async (_, _) => await HandleCopyAuthorizationLinkAsync();

        // 3. Split Primary Action Button ("开始 OAuth 授权" + "▾" client type menu)
        _startOAuthButton.Text = "开始 OAuth 授权";
        _startOAuthButton.MainClicked += async (_, _) => await HandleStartOAuthAsync();
        _startOAuthButton.DropdownClicked += (_, _) => ShowOAuthTypeMenu();

        // 4. Secondary "我已授权，继续" button (exact Cockpit UX)
        _continueOAuthButton.Text = "✓ 我已授权，继续";
        _continueOAuthButton.FlatStyle = FlatStyle.Flat;
        _continueOAuthButton.FlatAppearance.BorderColor = Palette.Border;
        _continueOAuthButton.FlatAppearance.MouseOverBackColor = Palette.CardHover;
        _continueOAuthButton.BackColor = Palette.CardBackground;
        _continueOAuthButton.ForeColor = Palette.TextPrimary;
        _continueOAuthButton.Cursor = Cursors.Hand;
        _continueOAuthButton.Click += async (_, _) => await HandleContinueAfterAuthAsync();

        // 5. "手动输入回调地址" + "✓ 确认"
        var manualLabel = new Label { Name = "manualLabel", Text = "手动输入回调地址", ForeColor = Palette.TextSecondary, Font = UiTypography.CreatePointFont(8.8f), AutoSize = true };
        _manualCodeBox.Font = new Font(UiTypography.MonoFamilyName, 8.8f);
        _manualCodeBox.PlaceholderText = "粘贴完整回调地址，例如：http://localhost:.../oauth-callback?code=...&state=...";

        _submitManualCodeButton.Text = "✓ 确认";
        _submitManualCodeButton.FlatStyle = FlatStyle.Flat;
        _submitManualCodeButton.FlatAppearance.BorderColor = Palette.Border;
        _submitManualCodeButton.FlatAppearance.MouseOverBackColor = Palette.CardHover;
        _submitManualCodeButton.BackColor = Palette.CardBackground;
        _submitManualCodeButton.ForeColor = Palette.TextPrimary;
        _submitManualCodeButton.Cursor = Cursors.Hand;
        _submitManualCodeButton.Click += async (_, _) => await HandleManualOAuthSubmitAsync();

        _oauthStatusLabel.ForeColor = Palette.TextSecondary;
        _oauthStatusLabel.Font = UiTypography.CreatePointFont(8.6f);
        _oauthStatusLabel.AutoEllipsis = true;
        _oauthStatusLabel.TextAlign = ContentAlignment.MiddleLeft;

        _configOAuthButton.Text = "配置 OAuth";
        _configOAuthButton.FlatStyle = FlatStyle.Flat;
        _configOAuthButton.FlatAppearance.BorderColor = Palette.AccentGateway;
        _configOAuthButton.FlatAppearance.MouseOverBackColor = Palette.GetSoftTint(Palette.AccentGateway);
        _configOAuthButton.BackColor = Palette.CardBackground;
        _configOAuthButton.ForeColor = Palette.AccentGateway;
        _configOAuthButton.Font = UiTypography.CreatePointFont(8.5f, true);
        _configOAuthButton.Padding = Padding.Empty;
        _configOAuthButton.Cursor = Cursors.Hand;
        _configOAuthButton.Visible = false;
        _configOAuthButton.Click += (_, _) => OpenOAuthClientConfigDialog();

        _oauthTabPanel.Controls.AddRange([_pendingCardPanel, urlLabel, _oauthUrlWrap, _copyOAuthUrlButton, _startOAuthButton, _continueOAuthButton, manualLabel, _manualCodeWrap, _submitManualCodeButton, _oauthStatusLabel, _configOAuthButton]);
        _oauthTabPanel.Resize += (_, _) => LayoutOAuthTab();
    }

    private void InitTokenTab()
    {
        _tokenTabPanel.Dock = DockStyle.Fill;
        _tokenTabPanel.BackColor = Palette.Surface;

        _tokenTabPanel.Controls.Add(new Label { Text = "粘贴 refresh_token 或账号 JSON，支持批量导入（也支持直接拖入文件）。", ForeColor = Palette.TextSecondary, Font = UiTypography.CreatePointFont(9f), AutoSize = true, Location = new Point(0, S(2)) });

        _exampleHeaderPanel.BackColor = Palette.CardBackground;
        _exampleHeaderPanel.Cursor = Cursors.Hand;
        _exampleHeaderPanel.Paint += (_, e) => UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _exampleHeaderPanel.Width - 1, _exampleHeaderPanel.Height - 1), Palette.CardBackground, Palette.Border, S(8));
        _exampleToggleLabel.Text = "▶ 示例";
        _exampleToggleLabel.ForeColor = Palette.TextPrimary;
        _exampleToggleLabel.Font = UiTypography.CreatePointFont(9f, true);
        _exampleToggleLabel.AutoSize = true;
        _exampleToggleLabel.Location = new Point(S(12), S(7));
        _exampleToggleLabel.Cursor = Cursors.Hand;
        void ToggleEx(object? _, EventArgs __) { _exampleExpanded = !_exampleExpanded; ApplyActiveTabLayout(); }
        _exampleHeaderPanel.Click += ToggleEx;
        _exampleToggleLabel.Click += ToggleEx;
        _exampleHeaderPanel.Controls.Add(_exampleToggleLabel);

        _exampleContentBox.Multiline = true;
        _exampleContentBox.ReadOnly = true;
        _exampleContentBox.BorderStyle = BorderStyle.FixedSingle;
        _exampleContentBox.BackColor = Palette.CardBackground;
        _exampleContentBox.ForeColor = Palette.TextSecondary;
        _exampleContentBox.Font = new Font(UiTypography.MonoFamilyName, 8.6f);
        _exampleContentBox.Text = "格式 1 (JSON 数组): [{\"email\":\"user@gmail.com\",\"refresh_token\":\"1//0e...\"}]\r\n格式 2 (每行 token): 1//0eXXXXXXXX...\r\n格式 3 (分隔行): email----password----2fa----1//0eXXXXXXXX...";
        _exampleContentBox.Visible = false;

        _tokenBoxWrapper.BackColor = Palette.CardBackground;
        _tokenBoxWrapper.Padding = new Padding(S(12), S(10), S(12), S(10));
        _tokenBoxWrapper.Paint += (_, e) => UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, _tokenBoxWrapper.Width - 1, _tokenBoxWrapper.Height - 1), Palette.CardBackground, _tokenTextBox.Focused ? Palette.AccentGateway : Palette.Border, S(10));

        _tokenTextBox.Multiline = true;
        _tokenTextBox.ScrollBars = ScrollBars.None;
        _tokenTextBox.BorderStyle = BorderStyle.None;
        _tokenTextBox.Dock = DockStyle.Fill;
        _tokenTextBox.BackColor = Palette.CardBackground;
        _tokenTextBox.ForeColor = Palette.TextPrimary;
        _tokenTextBox.Font = new Font(UiTypography.MonoFamilyName, 9.2f);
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
        _switchNowCheck.CheckedChanged += (_, _) => _switchImmediately = _switchNowCheck.Checked;

        _tokenStatusLabel.ForeColor = Palette.TextSecondary;
        _tokenStatusLabel.Font = UiTypography.CreatePointFont(8.8f);
        _tokenStatusLabel.AutoEllipsis = true;

        _startImportButton.Text = "开始导入";
        _startImportButton.Size = new Size(S(136), S(38));
        _startImportButton.Click += async (_, _) => await HandleBatchTokenImportAsync();

        _tokenTabPanel.Controls.AddRange([_exampleHeaderPanel, _exampleContentBox, _tokenBoxWrapper, _switchNowCheck, _tokenStatusLabel, _startImportButton]);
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
        _importIntroLabel.Font = UiTypography.CreatePointFont(9f);
        _importIntroLabel.AutoEllipsis = true;

        _importCockpitButton.Text = cockpit.AntigravityFileCount > 0
            ? $"从 Cockpit Tools 一键导入账号（检测到 {cockpit.AntigravityFileCount} 个）"
            : "从 Cockpit Tools 导入账号（自动检测或选择目录）";
        _importCockpitButton.Click += async (_, _) => await HandleImportCockpitToolsAsync();

        _scanLocalButton.Text = "扫描并导入本机反重力客户端凭据";
        _scanLocalButton.FlatStyle = FlatStyle.Flat;
        _scanLocalButton.FlatAppearance.BorderColor = Palette.Border;
        _scanLocalButton.FlatAppearance.MouseOverBackColor = Palette.CardHover;
        _scanLocalButton.BackColor = Palette.CardBackground;
        _scanLocalButton.ForeColor = Palette.TextPrimary;
        _scanLocalButton.TextAlign = ContentAlignment.MiddleCenter;
        _scanLocalButton.AutoEllipsis = true;
        _scanLocalButton.Cursor = Cursors.Hand;
        _scanLocalButton.Click += async (_, _) => await HandleScanLocalImportAsync();

        _pickFileButton.Text = "选择本地文件导入 (state.vscdb / *.json / Cockpit 加密文件)…";
        _pickFileButton.FlatStyle = FlatStyle.Flat;
        _pickFileButton.FlatAppearance.BorderColor = Palette.Border;
        _pickFileButton.FlatAppearance.MouseOverBackColor = Palette.CardHover;
        _pickFileButton.BackColor = Palette.CardBackground;
        _pickFileButton.ForeColor = Palette.TextPrimary;
        _pickFileButton.TextAlign = ContentAlignment.MiddleCenter;
        _pickFileButton.AutoEllipsis = true;
        _pickFileButton.Cursor = Cursors.Hand;
        _pickFileButton.Click += async (_, _) => await HandlePickFileImportAsync();

        _importStatusLabel.ForeColor = Palette.TextSecondary;
        _importStatusLabel.Font = UiTypography.CreatePointFont(8.8f);
        _importStatusLabel.AutoEllipsis = true;

        _importTabPanel.Controls.AddRange([_importIntroLabel, _importCockpitButton, _scanLocalButton, _pickFileButton, _importStatusLabel]);
        _importTabPanel.Resize += (_, _) => LayoutImportTab();
    }

    private void SwitchTab(AddAccountTab tab)
    {
        if (_activeTab == tab) return;
        if (_activeTab == AddAccountTab.OAuth) CancelPendingOAuthWait();
        _activeTab = tab;
        if (tab == AddAccountTab.OAuth) EnsurePreparedOAuthSession();
        ApplyActiveTabLayout();
        _tabBarPanel.Invalidate();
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
        _exampleToggleLabel.Text = _exampleExpanded ? "▼ 示例" : "▶ 示例";
        _exampleContentBox.Visible = _exampleExpanded;
        var y = S(72);
        if (_exampleExpanded) { _exampleContentBox.SetBounds(0, S(66), w, S(70)); y = S(146); }
        var boxH = Math.Max(S(110), h - y - S(82));
        _tokenBoxWrapper.SetBounds(0, y, w, boxH);
        _tokenStatusLabel.SetBounds(0, y + boxH + S(8), w, S(22));
        _switchNowCheck.Location = new Point(S(2), h - S(30));
        _startImportButton.Location = new Point(w - _startImportButton.Width, h - _startImportButton.Height);
    }

    private void ShowOAuthTypeMenu()
    {
        _oauthTypeMenu.Items.Clear();
        var stdItem = new ToolStripMenuItem("个人 Google 账号 (Antigravity Standard)") { Checked = !_enterpriseAccountType };
        stdItem.Click += (_, _) => SetEnterpriseClientForTest(false);
        var gcpItem = new ToolStripMenuItem("企业 / GCP (Vertex AI)") { Checked = _enterpriseAccountType };
        gcpItem.Click += (_, _) => SetEnterpriseClientForTest(true);
        var regenItem = new ToolStripMenuItem("重新生成授权链接");
        regenItem.Click += (_, _) => { CancelPendingOAuthWait(); ResetPreparedOAuthSession(); EnsurePreparedOAuthSession(); };
        var cfgItem = new ToolStripMenuItem("⚙ 配置本地 Google OAuth 客户端…");
        cfgItem.Click += (_, _) => OpenOAuthClientConfigDialog();
        var swCheck = new ToolStripMenuItem("授权后立即切换到该账号") { Checked = _switchImmediately };
        swCheck.Click += (_, _) => _switchImmediately = !_switchImmediately;
        _oauthTypeMenu.Items.AddRange([stdItem, gcpItem, new ToolStripSeparator(), regenItem, cfgItem, swCheck]);
        _oauthTypeMenu.Show(_startOAuthButton, new Point(_startOAuthButton.Width - S(220), _startOAuthButton.Height + 2));
    }

    private string OAuthClientKey => _enterpriseAccountType ? AntigravityOAuthService.GcpEnterpriseClientKey : AntigravityOAuthService.StandardClientKey;

    private void EnsurePreparedOAuthSession()
    {
        if (_oauthSession is not null && _oauthSession.ClientKey == OAuthClientKey) { _needsOAuthClientConfig = false; LayoutOAuthTab(); UpdateOAuthUrlWithLoginHint(); return; }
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
            SetStatus(_oauthStatusLabel, "授权回调监听已就绪，点击「开始 OAuth 授权」或复制链接。");
            LayoutOAuthTab();
        }
        catch (Exception ex) { SetStatus(_oauthStatusLabel, $"启动本地监听失败：{ex.Message}", isError: true); }
    }

    private void OpenOAuthClientConfigDialog()
    {
        using var dlg = new OAuthClientConfigDialog(Palette, _appDataOverride);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            CancelPendingOAuthWait();
            ResetPreparedOAuthSession();
            EnsurePreparedOAuthSession();
        }
    }

    private void UpdateOAuthUrlWithLoginHint()
    {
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

    private void CancelPendingOAuthWait()
    {
        var cts = _oauthWaitCts; _oauthWaitCts = null;
        if (cts is not null) { try { cts.Cancel(); } catch { } cts.Dispose(); }
        _isWaitingOAuthCallback = false;
        _startOAuthButton.Text = "开始 OAuth 授权";
    }

    private void ResetPreparedOAuthSession() { _oauthSession?.Dispose(); _oauthSession = null; _oauthUrlBox.Text = string.Empty; }

    private async Task HandleCopyAuthorizationLinkAsync()
    {
        if (_isBusy) return;
        EnsurePreparedOAuthSession();
        if (_oauthSession is null) return;
        try
        {
            Clipboard.SetText(_oauthSession.AuthorizationUrl);
            SetStatus(_oauthStatusLabel, "已复制授权链接，请在浏览器打开完成登录（支持无痕窗口）…", isSuccess: true);
        }
        catch { SetStatus(_oauthStatusLabel, "剪贴板暂时不可用。", isError: true); return; }
        if (!_isWaitingOAuthCallback) await AwaitOAuthCallbackAndCompleteAsync(_oauthSession);
    }

    private async Task HandleStartOAuthAsync()
    {
        if (_isBusy) return;
        EnsurePreparedOAuthSession();
        if (_oauthSession is null)
        {
            if (!AntigravityOAuthService.HasConfiguredClient(OAuthClientKey, _appDataOverride)) OpenOAuthClientConfigDialog();
            if (_oauthSession is null) return;
        }
        try
        {
            _oauthSession.OpenInDefaultBrowser();
            SetStatus(_oauthStatusLabel, "已在浏览器打开 Google 登录页，完成后会自动回调（或点击「我已授权，继续」）。");
        }
        catch (Exception ex) { SetStatus(_oauthStatusLabel, $"无法打开浏览器，请复制上方链接手动打开：{ex.Message}", isError: true); }
        if (!_isWaitingOAuthCallback) await AwaitOAuthCallbackAndCompleteAsync(_oauthSession);
    }

    private async Task HandleContinueAfterAuthAsync()
    {
        if (_isBusy) return;
        if (!string.IsNullOrWhiteSpace(_manualCodeBox.Text)) { await HandleManualOAuthSubmitAsync(); return; }
        EnsurePreparedOAuthSession();
        if (_oauthSession is null) return;
        if (_oauthSession.HasCompletedCallback && !_isWaitingOAuthCallback) { await AwaitOAuthCallbackAndCompleteAsync(_oauthSession); return; }
        if (!_isWaitingOAuthCallback) { SetStatus(_oauthStatusLabel, "正在监听授权回调，请先在浏览器完成登录或粘贴下方回调地址…"); await AwaitOAuthCallbackAndCompleteAsync(_oauthSession); return; }
        SetStatus(_oauthStatusLabel, "仍在等待浏览器回调；若地址栏已跳转失败，请直接复制到下方手动输入框并点「确认」。");
        _manualCodeBox.Focus();
    }

    private async Task AwaitOAuthCallbackAndCompleteAsync(AntigravityOAuthLoopbackSession session)
    {
        _isWaitingOAuthCallback = true;
        _startOAuthButton.Text = "重新在浏览器打开授权页";
        using var waitCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _oauthWaitCts = waitCts;
        try
        {
            var (code, cbErr) = await session.WaitForCallbackAsync(waitCts.Token);
            if (IsDisposed || !ReferenceEquals(_oauthSession, session)) return;
            _isWaitingOAuthCallback = false;
            _startOAuthButton.Text = "开始 OAuth 授权";

            if (string.IsNullOrWhiteSpace(code))
            {
                if (!waitCts.IsCancellationRequested) { SetStatus(_oauthStatusLabel, cbErr ?? "未收到授权回调。", isError: true); ResetPreparedOAuthSession(); EnsurePreparedOAuthSession(); }
                return;
            }

            SetBusy(true);
            using var exCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            _opCts = exCts;
            SetStatus(_oauthStatusLabel, "已收到授权回调，正在换取令牌并读取账号配额…");

            var (acc, msg) = await Task.Run(() => AntigravitySwitchCoordinator.CompleteOAuthCodeImportAsync(code, session.RedirectUri, session.ClientKey, _settings, _appDataOverride, exCts.Token));
            if (IsDisposed) return;

            if (acc is not null)
            {
                if (!string.IsNullOrWhiteSpace(_pendingNoteBox.Text) && string.IsNullOrWhiteSpace(acc.Notes))
                    AntigravityVault.UpdateAccountMetadata(acc.AccountKey, _pendingNoteBox.Text, acc.Tags, _appDataOverride);
                ImportedAccounts = [acc];
                SetStatus(_oauthStatusLabel, msg, isSuccess: true);
                await Task.Delay(550);
                if (!IsDisposed) { DialogResult = DialogResult.OK; Close(); }
            }
            else
            {
                SetStatus(_oauthStatusLabel, msg, isError: true);
                ResetPreparedOAuthSession();
                EnsurePreparedOAuthSession();
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed) { SetStatus(_oauthStatusLabel, $"OAuth 授权失败：{ex.Message}", isError: true); ResetPreparedOAuthSession(); EnsurePreparedOAuthSession(); }
        }
        finally
        {
            if (ReferenceEquals(_oauthWaitCts, waitCts)) _oauthWaitCts = null;
            _isWaitingOAuthCallback = false;
            if (!IsDisposed) { _startOAuthButton.Text = "开始 OAuth 授权"; SetBusy(false); }
        }
    }

    private async Task HandleManualOAuthSubmitAsync()
    {
        if (_isBusy) return;
        EnsurePreparedOAuthSession();
        if (_oauthSession is null) return;
        var session = _oauthSession;
        if (!session.TrySubmitManualInput(_manualCodeBox.Text, out var err)) { SetStatus(_oauthStatusLabel, err, isError: true); return; }
        if (!_isWaitingOAuthCallback) await AwaitOAuthCallbackAndCompleteAsync(session);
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
            CancelPendingOAuthWait();
            try { _opCts?.Cancel(); } catch { }
            _opCts?.Dispose();
            _oauthSession?.Dispose();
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
        private bool _hovered;
        public GradientPillButton() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Font = UiTypography.CreatePointFont(9.6f, true); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            var rad = (int)Math.Round(9 * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0);
            using var p = GraphicsPaths.RoundedRect(r, rad);
            using var grad = new LinearGradientBrush(r, !Enabled ? Color.FromArgb(120, 130, 145) : (_hovered ? Color.FromArgb(37, 112, 250) : GradStart), !Enabled ? Color.FromArgb(100, 110, 125) : (_hovered ? Color.FromArgb(20, 168, 154) : GradEnd), 0f);
            g.FillPath(grad, p);
            TextRenderer.DrawText(g, Text, Font, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private sealed class SplitOAuthButton : Control
    {
        private int _hoverPart; // 0=none, 1=main, 2=dropdown
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public SwitcherPalette Palette { get; set; } = SwitcherPalette.Light;
        public event EventHandler? MainClicked;
        public event EventHandler? DropdownClicked;

        private int DropW => (int)Math.Round(38 * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0);

        public SplitOAuthButton() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Font = UiTypography.CreatePointFont(9.6f, true); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); var p = e.X >= Width - DropW ? 2 : 1; if (p != _hoverPart) { _hoverPart = p; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hoverPart != 0) { _hoverPart = 0; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button != MouseButtons.Left || !Enabled) return; if (e.X >= Width - DropW) DropdownClicked?.Invoke(this, EventArgs.Empty); else MainClicked?.Invoke(this, EventArgs.Empty); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var dropW = DropW;
            var mainW = Math.Max(40, Width - dropW);
            var full = new Rectangle(0, 0, Width - 1, Height - 1);
            var mainRect = new Rectangle(0, 0, mainW, Height - 1);
            var dropRect = new Rectangle(mainW, 0, Width - mainW - 1, Height - 1);
            var rad = (int)Math.Round(9 * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0);
            var icoSz = (int)Math.Round(13 * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0);

            using (var fullPath = GraphicsPaths.RoundedRect(full, rad))
            {
                g.SetClip(fullPath);
                using var grad = new LinearGradientBrush(mainRect, !Enabled ? Color.FromArgb(120, 130, 145) : (_hoverPart == 1 ? Color.FromArgb(37, 112, 250) : GradStart), !Enabled ? Color.FromArgb(100, 110, 125) : (_hoverPart == 1 ? Color.FromArgb(20, 168, 154) : GradEnd), 0f);
                g.FillRectangle(grad, mainRect);
                var dropBg = _hoverPart == 2 ? Palette.CardHover : Palette.CardBackground;
                g.FillRectangle(UiPaintCache.Brush(dropBg), dropRect);
                g.ResetClip();
                g.DrawPath(UiPaintCache.Pen(Palette.Border), fullPath);
            }

            var textW = TextRenderer.MeasureText(Text, Font).Width;
            var gap = Math.Max(4, icoSz / 2);
            var iconX = Math.Max(12, (mainW - textW - icoSz - gap) / 2);
            UiIcons.ExternalLink(g, new Rectangle(iconX, (Height - icoSz) / 2, icoSz, icoSz), Color.White);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(iconX + icoSz + gap, 0, mainW - iconX - icoSz - gap - 4, Height), Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            UiIcons.ChevronDown(g, new Point(dropRect.Left + dropRect.Width / 2, Height / 2), Palette.TextSecondary);
        }
    }

    private sealed class OAuthClientConfigDialog : ModernFormBase
    {
        private readonly string? _appDataOverride;
        private readonly TextBox _idBox = new(), _secBox = new();
        private readonly Label _hintLabel = new();

        public OAuthClientConfigDialog(SwitcherPalette palette, string? appDataOverride) : base(palette)
        {
            _appDataOverride = appDataOverride;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            Font = UiTypography.CreatePointFont(9.5f);
            ClientSize = new Size(ScalePx(480), ScalePx(286));

            var clients = AntigravityOAuthService.GetConfiguredClients(appDataOverride);
            var existing = clients.FirstOrDefault(c => !c.IsGcpEnterprise) ?? clients.FirstOrDefault();
            if (existing is not null) { _idBox.Text = existing.ClientId; _secBox.Text = existing.ClientSecret; }

            var pad = ScalePx(20);
            var fullW = ClientSize.Width - pad * 2;
            Controls.Add(new Label { Text = "配置本地 Google OAuth 客户端", Font = UiTypography.CreatePointFont(11.5f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(pad, ScalePx(14)) });
            Controls.Add(new Label { Text = "支持填写 Client ID / Secret，或直接导入 Google Cloud 下载的 client_secret_*.json：", Font = UiTypography.CreatePointFont(8.5f), ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(pad, ScalePx(40)) });

            Controls.Add(new Label { Text = "Client ID：", ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(pad, ScalePx(68)) });
            _idBox.PlaceholderText = "例如：1071006060591-xxxx.apps.googleusercontent.com";
            var idWrap = WrapRoundedInput(_idBox, 8, new Padding(10, 6, 10, 6));
            idWrap.SetBounds(pad, ScalePx(90), fullW, ScalePx(34));
            Controls.Add(idWrap);

            Controls.Add(new Label { Text = "Client Secret：", ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(pad, ScalePx(134)) });
            _secBox.PlaceholderText = "例如：GOCSPX-...";
            var secWrap = WrapRoundedInput(_secBox, 8, new Padding(10, 6, 10, 6));
            secWrap.SetBounds(pad, ScalePx(156), fullW, ScalePx(34));
            Controls.Add(secWrap);

            _hintLabel.SetBounds(pad, ScalePx(198), fullW, ScalePx(22));
            _hintLabel.ForeColor = Palette.TextSecondary;
            _hintLabel.Font = UiTypography.CreatePointFont(8.4f);
            _hintLabel.AutoEllipsis = true;
            _hintLabel.Text = $"将保存至：{AntigravityOAuthService.GetOAuthClientsConfigPath(appDataOverride)}";
            Controls.Add(_hintLabel);

            var importBtn = MakeFlatButton("导入 JSON 文件…");
            importBtn.SetBounds(pad, ScalePx(232), ScalePx(136), ScalePx(34));
            importBtn.Click += (_, _) => ImportJsonFile();

            var cancelBtn = MakeFlatButton("取消");
            cancelBtn.SetBounds(ClientSize.Width - pad - ScalePx(80), ScalePx(232), ScalePx(80), ScalePx(34));
            cancelBtn.DialogResult = DialogResult.Cancel;

            var saveBtn = MakeFlatButton("保存并启用", true, Palette.AccentGateway);
            saveBtn.SetBounds(cancelBtn.Left - ScalePx(116), ScalePx(232), ScalePx(108), ScalePx(34));
            saveBtn.Click += (_, _) => SaveAndClose();

            Controls.AddRange([importBtn, saveBtn, cancelBtn]);
            AcceptButton = saveBtn;
            CancelButton = cancelBtn;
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
