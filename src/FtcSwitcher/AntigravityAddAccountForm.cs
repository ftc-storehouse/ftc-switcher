using System.Drawing.Drawing2D;
using System.Text;

namespace FtcSwitcher;

internal enum AddAccountTab
{
    OAuth = 0,
    TokenJson = 1,
    Import = 2
}

/// <summary>
/// Modern high-DPI modal dialog for adding Antigravity accounts via:
/// 1) OAuth 授权 (local loopback callback + browser login + manual code fallback)
/// 2) Token / JSON (batch refresh_token / JSON paste with collapsible 示例 & blue-teal gradient 开始导入)
/// 3) 导入 (scan local Antigravity client/keyring/state.vscdb/Antigravity Tools + file picker)
/// </summary>
internal sealed class AntigravityAddAccountForm : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WmNcHitTest = 0x0084;
    private const int HtCaption = 2;

    private static readonly Color GradientStart = Color.FromArgb(29, 99, 237);
    private static readonly Color GradientEnd = Color.FromArgb(13, 148, 136);

    private readonly SwitcherSettings _settings;
    private readonly string? _antigravityHomeOverride;
    private readonly string? _appDataOverride;
    private readonly SwitcherPalette _palette;

    private AddAccountTab _activeTab = AddAccountTab.TokenJson;
    private bool _enterpriseAccountType;
    private bool _exampleExpanded;
    private bool _isBusy;
    private bool _isWaitingOAuthCallback;
    private bool _switchImmediately = true;

    private AntigravityOAuthLoopbackSession? _oauthSession;
    private CancellationTokenSource? _oauthWaitCts;
    private CancellationTokenSource? _opCts;

    private bool _dwmRoundedApplied;

    private readonly Panel _headerPanel = new();
    private readonly Label _titleLabel = new();
    private readonly Button _closeButton = new();
    private readonly Panel _tabBarPanel = new();
    private readonly Panel _bodyPanel = new();

    // Token / JSON tab controls
    private readonly Panel _tokenTabPanel = new();
    private readonly Label _tokenDescLabel = new();
    private readonly Panel _exampleHeaderPanel = new();
    private readonly Label _exampleToggleLabel = new();
    private readonly TextBox _exampleContentBox = new();
    private readonly Panel _tokenBoxWrapper = new();
    private readonly MultilinePlaceholderTextBox _tokenTextBox = new();
    private readonly CheckBox _switchNowCheck = new();
    private readonly Label _tokenStatusLabel = new();
    private readonly GradientPillButton _startImportButton = new();

    // OAuth tab controls
    private readonly Panel _oauthTabPanel = new();
    private readonly RadioButton _personalRadio = new();
    private readonly RadioButton _enterpriseRadio = new();
    private readonly GradientPillButton _startOAuthButton = new();
    private readonly Label _oauthUrlLabel = new();
    private readonly TextBox _oauthUrlBox = new();
    private readonly Button _copyOAuthUrlButton = new();
    private readonly CheckBox _oauthSwitchNowCheck = new();
    private readonly Label _manualHintLabel = new();
    private readonly TextBox _manualCodeBox = new();
    private readonly Button _submitManualCodeButton = new();
    private readonly Label _oauthStatusLabel = new();

    // Import tab controls
    private readonly Panel _importTabPanel = new();
    private readonly Label _importDescLabel = new();
    private readonly GradientPillButton _importCockpitButton = new();
    private readonly Button _scanLocalButton = new();
    private readonly Button _pickFileButton = new();
    private readonly Label _importStatusLabel = new();

    public IReadOnlyList<AntigravityAccountRecord> ImportedAccounts { get; private set; } = [];
    public bool ShouldSwitchToFirstImported => _switchImmediately && ImportedAccounts.Count > 0;

    public AntigravityAddAccountForm(
        SwitcherSettings settings,
        SwitcherPalette palette,
        AddAccountTab initialTab = AddAccountTab.TokenJson,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        string? startOAuthClientKey = null)
    {
        _settings = settings;
        _palette = palette;
        _activeTab = initialTab;
        _antigravityHomeOverride = antigravityHomeOverride;
        _appDataOverride = appDataOverride;
        _enterpriseAccountType = AntigravityOAuthService.IsGcpEnterpriseClient(startOAuthClientKey);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        KeyPreview = true;
        Font = UiTypography.CreatePointFont(9.5f);
        BackColor = _palette.Surface;
        ForeColor = _palette.TextPrimary;
        ClientSize = new Size(640, 446);
        Icon = TrayIconFactory.GetAppWindowIcon();

        InitializeControls();
        if (_activeTab == AddAccountTab.OAuth)
        {
            EnsurePreparedOAuthSession();
        }
        ApplyActiveTabLayout();
        Shown += async (_, _) =>
        {
            if (startOAuthClientKey is not null)
            {
                await HandleStartOAuthAsync();
            }
            else
            {
                ActiveControl = _activeTab == AddAccountTab.OAuth ? _startOAuthButton : _startImportButton;
            }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark);
        if (_dwmRoundedApplied && Region is not null)
        {
            Region.Dispose();
            Region = null;
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CsDropShadow;
            return cp;
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_dwmRoundedApplied && Width > 0 && Height > 0)
        {
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), 16);
            Region?.Dispose();
            Region = new Region(path);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_dwmRoundedApplied)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(_palette.Border, 1.2f);
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 16);
            e.Graphics.DrawPath(pen, path);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && !_isBusy)
        {
            Close();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmNcHitTest)
        {
            var pt = PointToClient(Cursor.Position);
            if (pt.Y <= 52 && pt.X < Width - 52)
            {
                m.Result = (IntPtr)HtCaption;
            }
        }
    }

    internal void SelectTabForPreview(AddAccountTab tab, bool expandExample = false)
    {
        _activeTab = tab;
        _exampleExpanded = expandExample;
        if (tab == AddAccountTab.OAuth)
        {
            EnsurePreparedOAuthSession();
        }
        ApplyActiveTabLayout();
        _tabBarPanel.Invalidate();
    }

    private void InitializeControls()
    {
        // Header
        _headerPanel.SetBounds(0, 0, ClientSize.Width, 56);
        _headerPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _headerPanel.BackColor = _palette.Surface;
        _headerPanel.Paint += (_, e) =>
        {
            using var sepPen = new Pen(Color.FromArgb(42, _palette.Border), 1f);
            e.Graphics.DrawLine(sepPen, 0, _headerPanel.Height - 1, _headerPanel.Width, _headerPanel.Height - 1);
        };

        _titleLabel.Text = "添加账号";
        _titleLabel.Font = UiTypography.CreatePointFont(13.5f, bold: true);
        _titleLabel.ForeColor = _palette.TextPrimary;
        _titleLabel.AutoSize = true;
        _titleLabel.Location = new Point(22, 16);

        _closeButton.Text = "✕";
        _closeButton.FlatStyle = FlatStyle.Flat;
        _closeButton.FlatAppearance.BorderSize = 0;
        _closeButton.FlatAppearance.MouseOverBackColor = _palette.SurfaceHover;
        _closeButton.ForeColor = _palette.TextSecondary;
        _closeButton.Font = UiTypography.CreatePointFont(11f);
        _closeButton.Size = new Size(34, 34);
        _closeButton.Location = new Point(ClientSize.Width - 46, 11);
        _closeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _closeButton.Cursor = Cursors.Hand;
        _closeButton.Click += (_, _) => Close();

        _headerPanel.Controls.Add(_titleLabel);
        _headerPanel.Controls.Add(_closeButton);
        Controls.Add(_headerPanel);

        // 3-tab segmented pill bar matching the uploaded screenshot
        _tabBarPanel.SetBounds(22, 72, ClientSize.Width - 44, 44);
        _tabBarPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _tabBarPanel.BackColor = _palette.Surface;
        _tabBarPanel.Cursor = Cursors.Hand;
        _tabBarPanel.Paint += PaintSegmentedTabBar;
        _tabBarPanel.MouseUp += (_, e) =>
        {
            if (_isBusy || e.Button != MouseButtons.Left) return;
            var segW = _tabBarPanel.Width / 3;
            var idx = Math.Clamp(e.X / Math.Max(1, segW), 0, 2);
            SwitchTab((AddAccountTab)idx);
        };
        Controls.Add(_tabBarPanel);

        // Body host panel
        _bodyPanel.SetBounds(22, 128, ClientSize.Width - 44, ClientSize.Height - 144);
        _bodyPanel.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _bodyPanel.BackColor = _palette.Surface;
        Controls.Add(_bodyPanel);

        InitializeTokenJsonTab();
        InitializeOAuthTab();
        InitializeImportTab();

        _bodyPanel.Controls.Add(_tokenTabPanel);
        _bodyPanel.Controls.Add(_oauthTabPanel);
        _bodyPanel.Controls.Add(_importTabPanel);
    }

    private void PaintSegmentedTabBar(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var outer = new Rectangle(0, 0, _tabBarPanel.Width - 1, _tabBarPanel.Height - 1);
        var containerBg = _palette.IsDark ? _palette.CardBackground : Color.FromArgb(241, 245, 249);
        using (var outerPath = GraphicsPaths.RoundedRect(outer, 12))
        using (var bgBrush = new SolidBrush(containerBg))
        using (var borderPen = new Pen(_palette.Border, 1f))
        {
            g.FillPath(bgBrush, outerPath);
            g.DrawPath(borderPen, outerPath);
        }

        var tabs = new (AddAccountTab Tab, string Text)[]
        {
            (AddAccountTab.OAuth, "🌐 OAuth 授权"),
            (AddAccountTab.TokenJson, "🔑 Token / JSON"),
            (AddAccountTab.Import, "🗄 导入")
        };

        var pad = 4;
        var itemW = (_tabBarPanel.Width - (pad * 2)) / 3;
        var itemH = _tabBarPanel.Height - (pad * 2);

        for (var i = 0; i < tabs.Length; i++)
        {
            var rect = new Rectangle(pad + (i * itemW), pad, i == 2 ? (_tabBarPanel.Width - pad - (pad + (i * itemW))) : itemW, itemH);
            var isActive = tabs[i].Tab == _activeTab;
            if (isActive)
            {
                using var pillPath = GraphicsPaths.RoundedRect(rect, 9);
                using var grad = new LinearGradientBrush(rect, GradientStart, GradientEnd, LinearGradientMode.Horizontal);
                g.FillPath(grad, pillPath);
                using var activePen = new Pen(_palette.IsDark ? Color.FromArgb(147, 197, 253) : Color.FromArgb(15, 23, 42), 1.4f);
                g.DrawPath(activePen, pillPath);
            }

            using var tabFont = UiTypography.CreatePointFont(9.8f, bold: isActive);
            TextRenderer.DrawText(
                g,
                tabs[i].Text,
                tabFont,
                rect,
                isActive ? Color.White : _palette.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void InitializeTokenJsonTab()
    {
        _tokenTabPanel.Dock = DockStyle.Fill;
        _tokenTabPanel.BackColor = _palette.Surface;

        _tokenDescLabel.Text = "粘贴 refresh_token 或账号 JSON，支持批量导入。";
        _tokenDescLabel.ForeColor = _palette.TextSecondary;
        _tokenDescLabel.Font = UiTypography.CreatePointFont(9.5f);
        _tokenDescLabel.AutoSize = true;
        _tokenDescLabel.Location = new Point(0, 2);

        // Collapsible "▶ 示例" bar
        _exampleHeaderPanel.SetBounds(0, 28, _bodyPanel.Width, 34);
        _exampleHeaderPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _exampleHeaderPanel.BackColor = _palette.CardBackground;
        _exampleHeaderPanel.Cursor = Cursors.Hand;
        _exampleHeaderPanel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, _exampleHeaderPanel.Width - 1, _exampleHeaderPanel.Height - 1), 8);
            using var pen = new Pen(_palette.Border, 1f);
            e.Graphics.DrawPath(pen, path);
        };

        _exampleToggleLabel.Text = "▶ 示例";
        _exampleToggleLabel.ForeColor = _palette.TextPrimary;
        _exampleToggleLabel.Font = UiTypography.CreatePointFont(9.2f, bold: true);
        _exampleToggleLabel.AutoSize = true;
        _exampleToggleLabel.Location = new Point(12, 8);
        _exampleToggleLabel.Cursor = Cursors.Hand;

        void ToggleExample(object? s, EventArgs a)
        {
            _exampleExpanded = !_exampleExpanded;
            ApplyActiveTabLayout();
        }

        _exampleHeaderPanel.Click += ToggleExample;
        _exampleToggleLabel.Click += ToggleExample;
        _exampleHeaderPanel.Controls.Add(_exampleToggleLabel);

        _exampleContentBox.Multiline = true;
        _exampleContentBox.ReadOnly = true;
        _exampleContentBox.BorderStyle = BorderStyle.FixedSingle;
        _exampleContentBox.BackColor = _palette.CardBackground;
        _exampleContentBox.ForeColor = _palette.TextSecondary;
        _exampleContentBox.Font = new Font("Consolas", 8.8f);
        _exampleContentBox.Text =
            "格式 1 (JSON 数组): [{\"email\":\"user@gmail.com\",\"refresh_token\":\"1//0e...\"}]\r\n" +
            "格式 2 (每行 refresh_token): 1//0eXXXXXXXX...\r\n" +
            "格式 3 (Cockpit 分隔行): email----password----2fa----1//0eXXXXXXXX...";
        _exampleContentBox.Visible = false;

        // Multiline rounded TextBox wrapper
        _tokenBoxWrapper.BackColor = _palette.CardBackground;
        _tokenBoxWrapper.Padding = new Padding(12, 10, 12, 10);
        _tokenBoxWrapper.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, _tokenBoxWrapper.Width - 1, _tokenBoxWrapper.Height - 1), 10);
            using var pen = new Pen(_palette.Border, 1f);
            e.Graphics.DrawPath(pen, path);

            // Subtle textarea corner grip ("//") matching the design reference
            using var gripPen = new Pen(Color.FromArgb(148, 163, 184), 1f);
            var rx = _tokenBoxWrapper.Width - 7;
            var ry = _tokenBoxWrapper.Height - 7;
            e.Graphics.DrawLine(gripPen, rx - 5, ry + 3, rx + 3, ry - 5);
            e.Graphics.DrawLine(gripPen, rx - 1, ry + 3, rx + 3, ry - 1);
        };

        _tokenTextBox.Multiline = true;
        _tokenTextBox.ScrollBars = ScrollBars.None;
        _tokenTextBox.BorderStyle = BorderStyle.None;
        _tokenTextBox.Dock = DockStyle.Fill;
        _tokenTextBox.BackColor = _palette.CardBackground;
        _tokenTextBox.ForeColor = _palette.TextPrimary;
        _tokenTextBox.Font = new Font("Consolas", 9.2f);
        _tokenTextBox.CustomPlaceholder = "支持格式: [{\"email\":\"xxx\",\"refresh_token\":\"1//...\"}] 或直接粘贴 refresh_token";
        _tokenTextBox.CustomPlaceholderColor = Color.FromArgb(148, 163, 184);
        _tokenTextBox.TextChanged += (_, _) =>
        {
            var needScroll = _tokenTextBox.GetLineFromCharIndex(_tokenTextBox.TextLength) >= 7;
            var desired = needScroll ? ScrollBars.Vertical : ScrollBars.None;
            if (_tokenTextBox.ScrollBars != desired) _tokenTextBox.ScrollBars = desired;
            _tokenTextBox.Invalidate();
        };

        _tokenTextBox.AllowDrop = true;
        _tokenTextBox.DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                e.Effect = DragDropEffects.Copy;
            }
        };
        _tokenTextBox.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 && File.Exists(files[0]))
            {
                try { _tokenTextBox.Text = File.ReadAllText(files[0], Encoding.UTF8); } catch { }
            }
        };
        _tokenBoxWrapper.Controls.Add(_tokenTextBox);

        _switchNowCheck.Text = "导入后立即切换到新账号";
        _switchNowCheck.Checked = _switchImmediately;
        _switchNowCheck.AutoSize = true;
        _switchNowCheck.ForeColor = _palette.TextSecondary;
        _switchNowCheck.CheckedChanged += (_, _) =>
        {
            _switchImmediately = _switchNowCheck.Checked;
            if (_oauthSwitchNowCheck.Checked != _switchImmediately)
            {
                _oauthSwitchNowCheck.Checked = _switchImmediately;
            }
        };

        _tokenStatusLabel.Text = string.Empty;
        _tokenStatusLabel.ForeColor = _palette.TextSecondary;
        _tokenStatusLabel.Font = UiTypography.CreatePointFont(9f);
        _tokenStatusLabel.AutoEllipsis = true;

        _startImportButton.Text = "🔑 开始导入";
        _startImportButton.Size = new Size(132, 38);
        _startImportButton.Click += async (_, _) => await HandleBatchTokenImportAsync();

        _tokenTabPanel.Controls.Add(_tokenDescLabel);
        _tokenTabPanel.Controls.Add(_exampleHeaderPanel);
        _tokenTabPanel.Controls.Add(_exampleContentBox);
        _tokenTabPanel.Controls.Add(_tokenBoxWrapper);
        _tokenTabPanel.Controls.Add(_switchNowCheck);
        _tokenTabPanel.Controls.Add(_tokenStatusLabel);
        _tokenTabPanel.Controls.Add(_startImportButton);
    }

    private void InitializeOAuthTab()
    {
        // Anchors must be calculated against the tab's real width before it is docked.
        _oauthTabPanel.Size = _bodyPanel.ClientSize;
        _oauthTabPanel.Dock = DockStyle.Fill;
        _oauthTabPanel.BackColor = _palette.Surface;

        var desc = new Label
        {
            Text = "通过 Google OAuth 本地回调自动获取完整授权（自动刷新 Token 并读取实时额度）。",
            ForeColor = _palette.TextSecondary,
            AutoSize = true,
            Location = new Point(0, 4)
        };

        _personalRadio.Text = "个人账号 (Antigravity Standard)";
        _personalRadio.Checked = !_enterpriseAccountType;
        _personalRadio.AutoSize = true;
        _personalRadio.ForeColor = _palette.TextPrimary;
        _personalRadio.Location = new Point(2, 32);
        _personalRadio.CheckedChanged += (_, _) =>
        {
            if (_personalRadio.Checked)
            {
                _enterpriseAccountType = false;
                CancelPendingOAuthWait();
                ResetPreparedOAuthSession();
                EnsurePreparedOAuthSession();
            }
        };

        _enterpriseRadio.Text = "企业 / GCP (Vertex AI)";
        _enterpriseRadio.Checked = _enterpriseAccountType;
        _enterpriseRadio.AutoSize = true;
        _enterpriseRadio.ForeColor = _palette.TextPrimary;
        _enterpriseRadio.Location = new Point(240, 32);
        _enterpriseRadio.CheckedChanged += (_, _) =>
        {
            if (_enterpriseRadio.Checked)
            {
                _enterpriseAccountType = true;
                CancelPendingOAuthWait();
                ResetPreparedOAuthSession();
                EnsurePreparedOAuthSession();
            }
        };

        _startOAuthButton.Text = "🌐 打开浏览器开始 OAuth 授权";
        _startOAuthButton.SetBounds(0, 62, _bodyPanel.Width, 40);
        _startOAuthButton.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _startOAuthButton.Click += async (_, _) => await HandleStartOAuthAsync();

        _copyOAuthUrlButton.Text = "复制授权链接";
        StyleSecondaryButton(_copyOAuthUrlButton);
        _copyOAuthUrlButton.SetBounds(0, 110, 152, 29);
        _copyOAuthUrlButton.Click += async (_, _) => await HandleCopyAuthorizationLinkAsync();

        _oauthSwitchNowCheck.Text = "授权后立即切换到新账号";
        _oauthSwitchNowCheck.Checked = _switchImmediately;
        _oauthSwitchNowCheck.AutoSize = true;
        _oauthSwitchNowCheck.ForeColor = _palette.TextSecondary;
        _oauthSwitchNowCheck.Location = new Point(164, 115);
        _oauthSwitchNowCheck.CheckedChanged += (_, _) =>
        {
            _switchImmediately = _oauthSwitchNowCheck.Checked;
            if (_switchNowCheck.Checked != _switchImmediately)
            {
                _switchNowCheck.Checked = _switchImmediately;
            }
        };

        _oauthUrlLabel.Text = "授权链接（可复制到指定浏览器或无痕窗口打开，完成后自动回调）：";
        _oauthUrlLabel.ForeColor = _palette.TextSecondary;
        _oauthUrlLabel.Font = UiTypography.CreatePointFont(9f);
        _oauthUrlLabel.AutoSize = true;
        _oauthUrlLabel.Location = new Point(0, 148);

        _oauthUrlBox.ReadOnly = true;
        _oauthUrlBox.BorderStyle = BorderStyle.FixedSingle;
        _oauthUrlBox.BackColor = _palette.CardBackground;
        _oauthUrlBox.ForeColor = _palette.TextSecondary;
        _oauthUrlBox.Font = new Font("Consolas", 8.5f);
        _oauthUrlBox.SetBounds(0, 168, _bodyPanel.Width, 28);
        _oauthUrlBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _manualHintLabel.Text = "回调未自动跳转？粘贴浏览器地址栏完整回调 URL 或授权码 (code)：";
        _manualHintLabel.ForeColor = _palette.TextSecondary;
        _manualHintLabel.Font = UiTypography.CreatePointFont(9f);
        _manualHintLabel.AutoSize = true;
        _manualHintLabel.Location = new Point(0, 205);

        _manualCodeBox.BorderStyle = BorderStyle.FixedSingle;
        _manualCodeBox.BackColor = _palette.CardBackground;
        _manualCodeBox.ForeColor = _palette.TextPrimary;
        _manualCodeBox.Font = new Font("Consolas", 9f);
        _manualCodeBox.PlaceholderText = "http://localhost:.../oauth-callback?code=4/0A... 或直接粘贴 code";
        _manualCodeBox.SetBounds(0, 225, _bodyPanel.Width - 102, 28);
        _manualCodeBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _submitManualCodeButton.Text = "提交授权码";
        StyleSecondaryButton(_submitManualCodeButton);
        _submitManualCodeButton.SetBounds(_bodyPanel.Width - 94, 224, 94, 29);
        _submitManualCodeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _submitManualCodeButton.Click += async (_, _) => await HandleManualOAuthSubmitAsync();

        _oauthStatusLabel.SetBounds(0, 262, _bodyPanel.Width, 36);
        _oauthStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _oauthStatusLabel.ForeColor = _palette.TextSecondary;
        _oauthStatusLabel.Font = UiTypography.CreatePointFont(9f);

        _oauthTabPanel.Controls.AddRange(
        [
            desc, _personalRadio, _enterpriseRadio, _startOAuthButton,
            _copyOAuthUrlButton, _oauthSwitchNowCheck,
            _oauthUrlLabel, _oauthUrlBox,
            _manualHintLabel, _manualCodeBox, _submitManualCodeButton,
            _oauthStatusLabel
        ]);
    }

    private void InitializeImportTab()
    {
        _importTabPanel.Dock = DockStyle.Fill;
        _importTabPanel.BackColor = _palette.Surface;

        var cockpitInfo = string.IsNullOrWhiteSpace(_antigravityHomeOverride)
            ? CockpitToolsImporter.InspectLocalInstallation()
            : new CockpitToolsDiscoverySummary(null, 0, 0);

        _importDescLabel.Text =
            "支持一键从 Cockpit Tools（~/.cockpit_tools，自动解密本地账号库）导入全部账号，\r\n" +
            "或扫描本机反重力凭据库 / state.vscdb，以及手动选择 .vscdb / .json 备份文件导入。";
        _importDescLabel.ForeColor = _palette.TextSecondary;
        _importDescLabel.SetBounds(0, 4, _bodyPanel.Width, 40);
        _importDescLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _importCockpitButton.Text = cockpitInfo.AntigravityFileCount > 0
            ? $"🚀 一键从 Cockpit Tools 导入账号（检测到 {cockpitInfo.AntigravityFileCount} 个）"
            : "🚀 从 Cockpit Tools 导入账号（自动检测或选目录）";
        _importCockpitButton.SetBounds(0, 52, _bodyPanel.Width, 44);
        _importCockpitButton.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _importCockpitButton.Click += async (_, _) => await HandleImportCockpitToolsAsync();

        _scanLocalButton.Text = "📥 一键扫描并导入本机反重力客户端账号";
        StyleSecondaryButton(_scanLocalButton);
        _scanLocalButton.Font = UiTypography.CreatePointFont(9.5f, bold: true);
        _scanLocalButton.SetBounds(0, 108, _bodyPanel.Width, 40);
        _scanLocalButton.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _scanLocalButton.Click += async (_, _) => await HandleScanLocalImportAsync();

        _pickFileButton.Text = "📂 选择本地数据库或备份文件 (state.vscdb / *.json)…";
        StyleSecondaryButton(_pickFileButton);
        _pickFileButton.Font = UiTypography.CreatePointFont(9.5f, bold: true);
        _pickFileButton.SetBounds(0, 158, _bodyPanel.Width, 40);
        _pickFileButton.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _pickFileButton.Click += async (_, _) => await HandlePickFileImportAsync();

        _importStatusLabel.SetBounds(0, 210, _bodyPanel.Width, 64);
        _importStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _importStatusLabel.ForeColor = _palette.TextSecondary;
        _importStatusLabel.Font = UiTypography.CreatePointFont(9f);

        _importTabPanel.Controls.AddRange([_importDescLabel, _importCockpitButton, _scanLocalButton, _pickFileButton, _importStatusLabel]);
    }

    private void StyleSecondaryButton(Button btn)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderColor = _palette.Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = _palette.CardHover;
        btn.BackColor = _palette.CardBackground;
        btn.ForeColor = _palette.TextPrimary;
        btn.Cursor = Cursors.Hand;
    }

    private void SwitchTab(AddAccountTab tab)
    {
        if (_activeTab == tab) return;
        if (_activeTab == AddAccountTab.OAuth && tab != AddAccountTab.OAuth)
        {
            CancelPendingOAuthWait();
        }

        _activeTab = tab;
        if (tab == AddAccountTab.OAuth)
        {
            EnsurePreparedOAuthSession();
        }

        ApplyActiveTabLayout();
        _tabBarPanel.Invalidate();
    }

    private void ApplyActiveTabLayout()
    {
        _tokenTabPanel.Visible = _activeTab == AddAccountTab.TokenJson;
        _oauthTabPanel.Visible = _activeTab == AddAccountTab.OAuth;
        _importTabPanel.Visible = _activeTab == AddAccountTab.Import;

        var w = _bodyPanel.Width;
        var h = _bodyPanel.Height;

        _exampleHeaderPanel.SetBounds(0, 28, w, 34);
        _exampleToggleLabel.Text = _exampleExpanded ? "▼ 示例" : "▶ 示例";
        _exampleContentBox.Visible = _exampleExpanded;
        var y = 28 + 34 + 10;
        if (_exampleExpanded)
        {
            _exampleContentBox.SetBounds(0, 66, w, 66);
            y = 140;
        }

        var footerH = 44;
        var statusH = 22;
        var boxH = Math.Max(90, h - y - footerH - statusH - 12);
        _tokenBoxWrapper.SetBounds(0, y, w, boxH);
        _tokenStatusLabel.SetBounds(0, y + boxH + 6, w, statusH);
        _switchNowCheck.Location = new Point(2, h - 30);
        _startImportButton.Location = new Point(w - _startImportButton.Width, h - _startImportButton.Height);
    }

    private void EnsurePreparedOAuthSession()
    {
        var desiredKey = OAuthClientKey;
        if (_oauthSession is not null && _oauthSession.ClientKey == desiredKey)
        {
            return;
        }

        ResetPreparedOAuthSession();
        if (!AntigravityOAuthService.HasConfiguredClient(desiredKey, _appDataOverride))
        {
            SetStatus(_oauthStatusLabel, AntigravityOAuthService.GetMissingConfigMessage(_appDataOverride), isError: true, isSuccess: false);
            return;
        }

        try
        {
            _oauthSession = new AntigravityOAuthLoopbackSession(desiredKey, _appDataOverride);
            _oauthUrlBox.Text = _oauthSession.AuthorizationUrl;
            SetStatus(_oauthStatusLabel, "本地回调监听已就绪，点击按钮打开浏览器或复制链接授权。", isError: false, isSuccess: false);
        }
        catch (Exception ex)
        {
            SetStatus(_oauthStatusLabel, $"启动本地回调监听失败：{ex.Message}", isError: true, isSuccess: false);
        }
    }

    private string OAuthClientKey => _enterpriseAccountType
        ? AntigravityOAuthService.GcpEnterpriseClientKey
        : AntigravityOAuthService.StandardClientKey;

    private void CancelPendingOAuthWait()
    {
        var cts = _oauthWaitCts;
        _oauthWaitCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        _isWaitingOAuthCallback = false;
        _startOAuthButton.Text = "🌐 打开浏览器开始 OAuth 授权";
    }

    private void ResetPreparedOAuthSession()
    {
        _oauthSession?.Dispose();
        _oauthSession = null;
        _oauthUrlBox.Text = string.Empty;
    }

    private async Task HandleBatchTokenImportAsync()
    {
        var raw = _tokenTextBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            SetStatus(_tokenStatusLabel, "请先粘贴 refresh_token（以 1// 开头）或账号 JSON。", isError: true, isSuccess: false);
            return;
        }

        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try
        {
            var result = await Task.Run(() => AntigravitySwitchCoordinator.ImportFromTextAsync(
                raw,
                AntigravityOAuthService.StandardClientKey,
                _settings,
                _appDataOverride,
                fetchLiveTokenAndQuota: true,
                onProgress: (curr, total, msg) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() => SetStatus(_tokenStatusLabel, msg, isError: false, isSuccess: false));
                    }
                },
                cancellationToken: _opCts.Token));

            if (result.ImportedCount > 0)
            {
                ImportedAccounts = result.ImportedAccounts;
                var msg = result.FailedCount == 0
                    ? $"成功导入 {result.ImportedCount} 个反重力账号！"
                    : $"成功导入 {result.ImportedCount} 个，失败 {result.FailedCount} 个（{result.LastError}）。";
                SetStatus(_tokenStatusLabel, msg, isError: false, isSuccess: true);
                if (result.FailedCount == 0)
                {
                    await Task.Delay(750);
                    DialogResult = DialogResult.OK;
                    Close();
                }
            }
            else
            {
                SetStatus(_tokenStatusLabel, result.LastError ?? "未成功导入任何账号，请检查 Token 有效性或代理网络。", isError: true, isSuccess: false);
            }
        }
        catch (Exception ex)
        {
            SetStatus(_tokenStatusLabel, $"导入异常：{ex.Message}", isError: true, isSuccess: false);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandleCopyAuthorizationLinkAsync()
    {
        if (_isBusy)
        {
            return;
        }

        EnsurePreparedOAuthSession();
        if (_oauthSession is null)
        {
            return;
        }

        if (!CopyAuthorizationLink(_oauthSession.AuthorizationUrl, "已复制授权链接，请在浏览器打开完成授权（支持无痕窗口）…"))
        {
            return;
        }

        if (!_isWaitingOAuthCallback)
        {
            await AwaitOAuthCallbackAndCompleteAsync(_oauthSession);
        }
    }

    private bool CopyAuthorizationLink(string url, string successMessage)
    {
        try
        {
            Clipboard.SetText(url);
            SetStatus(_oauthStatusLabel, successMessage, isError: false, isSuccess: true);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SetStatus(_oauthStatusLabel, "剪贴板暂时不可用，请重试。", isError: true, isSuccess: false);
            return false;
        }
    }

    private async Task HandleStartOAuthAsync()
    {
        if (_isBusy)
        {
            return;
        }

        EnsurePreparedOAuthSession();
        if (_oauthSession is null)
        {
            return;
        }

        try
        {
            _oauthSession.OpenInDefaultBrowser();
            SetStatus(
                _oauthStatusLabel,
                _isWaitingOAuthCallback
                    ? "已重新在浏览器打开授权页，等待授权回调（也可在下方手动粘贴回调链接）…"
                    : "已在浏览器打开 Google 登录页，等待授权回调（也可复制链接或在下方手动粘贴回调）…",
                isError: false,
                isSuccess: false);
        }
        catch (Exception ex)
        {
            SetStatus(_oauthStatusLabel, $"无法自动打开浏览器（请复制上方链接手动打开）：{ex.Message}", isError: true, isSuccess: false);
        }

        if (!_isWaitingOAuthCallback)
        {
            await AwaitOAuthCallbackAndCompleteAsync(_oauthSession);
        }
    }

    private async Task AwaitOAuthCallbackAndCompleteAsync(AntigravityOAuthLoopbackSession session)
    {
        _isWaitingOAuthCallback = true;
        _startOAuthButton.Text = "🌐 重新在浏览器打开授权页";
        using var waitCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _oauthWaitCts = waitCts;

        try
        {
            var (code, cbErr) = await session.WaitForCallbackAsync(waitCts.Token);
            if (IsDisposed || !ReferenceEquals(_oauthSession, session))
            {
                return;
            }

            _isWaitingOAuthCallback = false;
            _startOAuthButton.Text = "🌐 打开浏览器开始 OAuth 授权";

            if (string.IsNullOrWhiteSpace(code))
            {
                if (!waitCts.IsCancellationRequested)
                {
                    SetStatus(_oauthStatusLabel, cbErr ?? "未收到授权回调。", isError: true, isSuccess: false);
                    ResetPreparedOAuthSession();
                    EnsurePreparedOAuthSession();
                }
                return;
            }

            SetBusy(true);
            using var exchangeCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            _opCts = exchangeCts;
            SetStatus(_oauthStatusLabel, "已收到授权回调，正在换取令牌并读取账号额度…", isError: false, isSuccess: false);

            var (acc, msg) = await Task.Run(() => AntigravitySwitchCoordinator.CompleteOAuthCodeImportAsync(
                code,
                session.RedirectUri,
                session.ClientKey,
                _settings,
                _appDataOverride,
                exchangeCts.Token));

            if (IsDisposed)
            {
                return;
            }

            if (acc is not null)
            {
                ImportedAccounts = [acc];
                SetStatus(_oauthStatusLabel, msg, isError: false, isSuccess: true);
                await Task.Delay(700);
                if (!IsDisposed)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            }
            else
            {
                SetStatus(_oauthStatusLabel, msg, isError: true, isSuccess: false);
                ResetPreparedOAuthSession();
                EnsurePreparedOAuthSession();
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                SetStatus(_oauthStatusLabel, $"OAuth 授权失败：{ex.Message}", isError: true, isSuccess: false);
                ResetPreparedOAuthSession();
                EnsurePreparedOAuthSession();
            }
        }
        finally
        {
            if (ReferenceEquals(_oauthWaitCts, waitCts))
            {
                _oauthWaitCts = null;
            }
            _isWaitingOAuthCallback = false;
            if (!IsDisposed)
            {
                _startOAuthButton.Text = "🌐 打开浏览器开始 OAuth 授权";
                SetBusy(false);
            }
        }
    }

    private async Task HandleManualOAuthSubmitAsync()
    {
        if (_isBusy)
        {
            return;
        }

        EnsurePreparedOAuthSession();
        if (_oauthSession is null)
        {
            return;
        }

        var session = _oauthSession;
        if (!session.TrySubmitManualInput(_manualCodeBox.Text, out var err))
        {
            SetStatus(_oauthStatusLabel, err, isError: true, isSuccess: false);
            return;
        }

        // If AwaitOAuthCallbackAndCompleteAsync is already awaiting this session,
        // TrySubmitManualInput has already unblocked it; otherwise drive completion now.
        if (!_isWaitingOAuthCallback)
        {
            await AwaitOAuthCallbackAndCompleteAsync(session);
        }
    }

    private async Task HandleImportCockpitToolsAsync()
    {
        string? customDir = null;
        var discovery = CockpitToolsImporter.InspectLocalInstallation();
        if (!discovery.Found || discovery.AntigravityFileCount == 0)
        {
            using var folderDialog = new FolderBrowserDialog
            {
                Description = "未在默认路径 ~/.cockpit_tools 找到反重力账号，请选择 Cockpit Tools 数据目录",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (folderDialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(folderDialog.SelectedPath))
            {
                return;
            }

            customDir = folderDialog.SelectedPath;
        }

        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try
        {
            SetStatus(_importStatusLabel, "正在读取并解密 Cockpit Tools 反重力账号库…", isError: false, isSuccess: false);
            var result = await Task.Run(() => CockpitToolsImporter.ImportAntigravityAccountsAsync(
                _settings,
                customDir,
                _appDataOverride,
                fetchLiveTokenAndQuota: true,
                onProgress: (c, t, m) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() => SetStatus(_importStatusLabel, m, isError: false, isSuccess: false));
                    }
                },
                cancellationToken: _opCts.Token));

            if (result.ImportedCount > 0)
            {
                ImportedAccounts = result.ImportedAccounts;
                var msg = result.FailedCount == 0
                    ? $"已从 Cockpit Tools 成功导入 {result.ImportedCount} 个反重力账号！"
                    : $"已从 Cockpit Tools 导入 {result.ImportedCount} 个，跳过/失败 {result.FailedCount} 个（{result.LastError}）。";
                SetStatus(_importStatusLabel, msg, isError: false, isSuccess: true);
                await Task.Delay(750);
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                SetStatus(_importStatusLabel, result.LastError ?? "未从 Cockpit Tools 导入到有效反重力账号。", isError: true, isSuccess: false);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandleScanLocalImportAsync()
    {
        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try
        {
            SetStatus(_importStatusLabel, "正在扫描本机反重力客户端凭据…", isError: false, isSuccess: false);
            var result = await Task.Run(() => AntigravitySwitchCoordinator.ImportFromLocalClientAsync(
                _settings,
                _antigravityHomeOverride,
                _appDataOverride,
                fetchLiveTokenAndQuota: true,
                onProgress: (c, t, m) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() => SetStatus(_importStatusLabel, m, isError: false, isSuccess: false));
                    }
                },
                cancellationToken: _opCts.Token));

            if (result.ImportedCount > 0)
            {
                ImportedAccounts = result.ImportedAccounts;
                SetStatus(_importStatusLabel, $"已从本机成功导入 {result.ImportedCount} 个反重力账号！", isError: false, isSuccess: true);
                await Task.Delay(750);
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                SetStatus(_importStatusLabel, result.LastError ?? "未在本机发现可用的反重力登录凭据。", isError: true, isSuccess: false);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandlePickFileImportAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择反重力数据库或账号备份文件",
            Filter = "反重力凭据文件 (*.vscdb;*.json;*.txt)|*.vscdb;*.json;*.txt|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try
        {
            SetStatus(_importStatusLabel, $"正在解析 {Path.GetFileName(dialog.FileName)}…", isError: false, isSuccess: false);
            var result = await Task.Run(() => AntigravitySwitchCoordinator.ImportFromFileAsync(
                dialog.FileName,
                _settings,
                _appDataOverride,
                fetchLiveTokenAndQuota: true,
                onProgress: (c, t, m) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() => SetStatus(_importStatusLabel, m, isError: false, isSuccess: false));
                    }
                },
                cancellationToken: _opCts.Token));

            if (result.ImportedCount > 0)
            {
                ImportedAccounts = result.ImportedAccounts;
                SetStatus(_importStatusLabel, $"成功从文件导入 {result.ImportedCount} 个反重力账号！", isError: false, isSuccess: true);
                await Task.Delay(750);
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                SetStatus(_importStatusLabel, result.LastError ?? "文件中未找到有效的反重力凭据。", isError: true, isSuccess: false);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        _startImportButton.Enabled = !busy;
        _startOAuthButton.Enabled = !busy;
        _copyOAuthUrlButton.Enabled = !busy;
        _submitManualCodeButton.Enabled = !busy;
        _manualCodeBox.ReadOnly = busy;
        _personalRadio.Enabled = !busy;
        _enterpriseRadio.Enabled = !busy;
        _importCockpitButton.Enabled = !busy;
        _scanLocalButton.Enabled = !busy;
        _pickFileButton.Enabled = !busy;
        _tokenTextBox.ReadOnly = busy;
        _startImportButton.Text = busy ? "导入中…" : "🔑 开始导入";
    }

    private void SetStatus(Label target, string text, bool isError, bool isSuccess)
    {
        target.Text = text;
        target.ForeColor = isError
            ? Color.FromArgb(239, 68, 68)
            : isSuccess
                ? _palette.HealthyDot
                : _palette.TextSecondary;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelPendingOAuthWait();
            try { _opCts?.Cancel(); } catch { }
            _opCts?.Dispose();
            _oauthSession?.Dispose();
            Region?.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class MultilinePlaceholderTextBox : TextBox
    {
        private const int WmPaint = 0x000F;
        private const int WmPrint = 0x0317;
        private const int WmPrintClient = 0x0318;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string CustomPlaceholder { get; set; } = string.Empty;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Color CustomPlaceholderColor { get; set; } = Color.FromArgb(148, 163, 184);

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if ((m.Msg == WmPaint || m.Msg == WmPrint || m.Msg == WmPrintClient)
                && string.IsNullOrEmpty(Text)
                && !string.IsNullOrEmpty(CustomPlaceholder))
            {
                if (m.Msg == WmPaint)
                {
                    using var g = Graphics.FromHwnd(Handle);
                    DrawPlaceholder(g);
                }
                else if (m.WParam != IntPtr.Zero)
                {
                    using var g = Graphics.FromHdc(m.WParam);
                    DrawPlaceholder(g);
                }
            }
        }

        private void DrawPlaceholder(Graphics g)
        {
            var rect = new Rectangle(2, 2, Math.Max(10, ClientSize.Width - 4), Math.Max(10, ClientSize.Height - 4));
            TextRenderer.DrawText(
                g,
                CustomPlaceholder,
                Font,
                rect,
                CustomPlaceholderColor,
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
        }
    }

    private sealed class GradientPillButton : Control
    {
        private bool _hovered;

        public GradientPillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = UiTypography.CreatePointFont(9.8f, bold: true);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = GraphicsPaths.RoundedRect(rect, 10);

            var c1 = !Enabled ? Color.FromArgb(120, 130, 145) : (_hovered ? Color.FromArgb(37, 112, 250) : GradientStart);
            var c2 = !Enabled ? Color.FromArgb(100, 110, 125) : (_hovered ? Color.FromArgb(20, 168, 154) : GradientEnd);
            using var grad = new LinearGradientBrush(rect, c1, c2, LinearGradientMode.Horizontal);
            g.FillPath(grad, path);

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                rect,
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }
}
