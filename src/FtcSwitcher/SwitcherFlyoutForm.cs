using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal enum FlyoutSectionTab
{
    Codex = 0,
    Antigravity = 1,
    MultiInstance = 2
}

internal sealed record ModeSwitchRequestEventArgs(
    CodexModeKind TargetMode,
    string? ProviderId);

internal sealed class SwitcherFlyoutForm : Form
{
    private const int CsDropShadow = 0x00020000;

    private enum HoverZone
    {
        None = 0,
        Refresh,
        TabCodex,
        TabAntigravity,
        TabMultiInstance,
        Card1,
        Card1Action,
        Card2,
        Card2Action,
        UsageRangePill,
        UsageStrip,
        CheckRow1,
        CheckRow2,
        FooterLeft,
        FooterRight
    }

    private SwitcherPalette _palette = SwitcherPalette.Current();
    private FlyoutSectionTab _activeTab = FlyoutSectionTab.Codex;
    private SwitcherStatusReport? _codexStatus;
    private AntigravityStatusReport? _agStatus;
    private TokenUsageRangePreset _usageRange = TokenUsageRangePreset.Days30;
    private TokenUsageSummaryReport? _codexUsage;
    private TokenUsageSummaryReport? _agUsage;
    private IReadOnlyList<MultiInstanceRuntimeView> _instances = [];
    private string? _selectedGatewayId;
    private string? _bannerFeedback;
    private bool _isBusy;
    private bool _suppressAutoClose;

    private Rectangle _refreshRect;
    private Rectangle _tabBarRect;
    private Rectangle _tabCodexRect;
    private Rectangle _tabAgRect;
    private Rectangle _tabMultiRect;
    private Rectangle _statusBoxRect;
    private Rectangle _card1Rect;
    private Rectangle _card1ActionRect;
    private Rectangle _card2Rect;
    private Rectangle _card2ActionRect;
    private Rectangle _usageStripRect;
    private Rectangle _usageDetailLinkRect;
    private readonly (TokenUsageRangePreset Value, string Label, Rectangle Rect)[] _usageRangePills = new (TokenUsageRangePreset, string, Rectangle)[5];
    private Rectangle _check1Rect;
    private Rectangle _check2Rect;
    private Rectangle _footerLeftRect;
    private Rectangle _footerRightRect;

    private HoverZone _hoverZone = HoverZone.None;
    private int _hoveredUsageRangeIndex = -1;
    private bool _codexAutoRestartChecked = true;
    private bool _codexAutoFailoverChecked = true;
    private bool _agAutoRestartChecked = true;
    private bool _agAutoFailoverChecked = true;

    private int _cachedFontDpi;
    private Font? _titleFont;
    private Font? _cardTitleFont;
    private Font? _bodyFont;
    private Font? _smallFont;
    private Font? _smallBoldFont;
    private Font? _tinyFont;
    private Font? _tinyBoldFont;
    private bool _dwmRoundedApplied;

    public SwitcherFlyoutForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = _palette.Surface;
        Size = new Size(436, 408);
        Icon = TrayIconFactory.GetAppWindowIcon();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowFrameStyle();
    }

    private void ApplyWindowFrameStyle()
    {
        if (!IsHandleCreated) return;
        _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark, smallCorner: false);
        if (_dwmRoundedApplied && Region is not null)
        {
            Region.Dispose();
            Region = null;
        }
    }

    public FlyoutSectionTab ActiveTab => _activeTab;

    // Shared events
    public event EventHandler? RefreshRequested;
    public event EventHandler<FlyoutSectionTab>? ActiveTabChanged;
    public event EventHandler<(TokenUsageSourceFilter Source, TokenUsageRangePreset Range)>? TokenUsageRequested;
    public event EventHandler<TokenUsageRangePreset>? TokenUsageRangeChanged;

    // Codex events
    public event EventHandler<ModeSwitchRequestEventArgs>? SwitchRequested;
    public event EventHandler<Rectangle>? AccountSwitchMenuRequested;
    public event EventHandler? BrowserLoginRequested;
    public event EventHandler? RestartDesktopRequested;
    public event EventHandler<bool>? AutoRestartChanged;
    public event EventHandler<bool>? AutoFailoverChanged;

    // Antigravity events
    public event EventHandler<Rectangle>? AntigravityAccountMenuRequested;
    public event EventHandler? AntigravityAddAccountRequested;
    public event EventHandler? AntigravityAuthorizeRequested;
    public event EventHandler<string>? SavedAntigravitySwitchRequested;
    public event EventHandler? AntigravityRestartRequested;
    public event EventHandler<bool>? AntigravityAutoRestartChanged;
    public event EventHandler<bool>? AntigravityAutoFailoverChanged;
    public event EventHandler? GeminiRelayRequested;

    // Multi-instance events
    public event EventHandler? QuickMultiOpenAntigravityRequested;
    public event EventHandler<Rectangle>? MultiOpenAntigravityMenuRequested;
    public event EventHandler? QuickMultiOpenCodexRequested;
    public event EventHandler<Rectangle>? MultiOpenCodexMenuRequested;
    public event EventHandler? OpenMultiInstanceManagerRequested;
    public event EventHandler? AddCustomMultiInstanceRequested;

    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool SuppressAutoClose
    {
        get => _suppressAutoClose;
        set => _suppressAutoClose = value;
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

    public void SelectTab(FlyoutSectionTab tab, bool notify = false)
    {
        if (_activeTab == tab)
        {
            return;
        }

        _activeTab = tab;
        _bannerFeedback = null;
        _hoverZone = HoverZone.None;
        ApplyDpiLayout();
        Invalidate();
        if (notify)
        {
            ActiveTabChanged?.Invoke(this, tab);
        }
    }

    public void BindState(
        SwitcherStatusReport? codexStatus,
        SwitcherSettings settings,
        SwitcherPalette palette,
        bool isBusy,
        string? feedbackMessage = null,
        AntigravityStatusReport? antigravityStatus = null,
        IReadOnlyList<MultiInstanceRuntimeView>? instances = null,
        TokenUsageSummaryReport? codexUsage = null,
        TokenUsageSummaryReport? agUsage = null)
    {
        _codexStatus = codexStatus;
        if (antigravityStatus is not null)
        {
            _agStatus = antigravityStatus;
        }

        if (instances is not null)
        {
            _instances = instances;
        }

        _usageRange = settings.TokenUsageRange;
        if (codexUsage is not null)
        {
            _codexUsage = codexUsage;
        }
        else if (_codexUsage is not null && _codexUsage.Range != _usageRange)
        {
            _codexUsage = null;
        }

        if (agUsage is not null)
        {
            _agUsage = agUsage;
        }
        else if (_agUsage is not null && _agUsage.Range != _usageRange)
        {
            _agUsage = null;
        }

        _palette = palette;
        _isBusy = isBusy;
        _codexAutoRestartChecked = settings.AutoRestartDesktop;
        _codexAutoFailoverChecked = settings.AutoFailoverOnQuotaZero;
        _agAutoRestartChecked = settings.AutoRestartAntigravity;
        _agAutoFailoverChecked = settings.AutoFailoverAntigravityOnQuotaZero;

        if (feedbackMessage is not null)
        {
            _bannerFeedback = feedbackMessage;
        }

        if (codexStatus is not null)
        {
            if (codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway
                && !string.IsNullOrWhiteSpace(codexStatus.Config.ActiveProviderId))
            {
                _selectedGatewayId = codexStatus.Config.ActiveProviderId;
            }
            else if (string.IsNullOrWhiteSpace(_selectedGatewayId)
                || !codexStatus.Config.CustomProviders.Any(p => p.Id.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase)))
            {
                _selectedGatewayId = SwitchCoordinator.SelectDefaultGatewayId(codexStatus.Config, settings);
            }
        }

        BackColor = palette.Surface;
        if (IsHandleCreated)
        {
            ApplyWindowFrameStyle();
        }
        ApplyDpiLayout();
        Invalidate();
    }

    public void ShowAnchored(Rectangle anchorScreenBounds)
    {
        _bannerFeedback = null;
        _hoverZone = HoverZone.None;
        ApplyDpiLayout();

        var screen = Screen.FromRectangle(anchorScreenBounds).WorkingArea;
        var x = anchorScreenBounds.Right - Width;
        if (x < screen.Left + 8)
        {
            x = anchorScreenBounds.Left;
        }

        x = Math.Clamp(x, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - Width - 8));

        var gap = ScalePx(6);
        var y = anchorScreenBounds.Bottom + gap;
        if (y + Height > screen.Bottom - 8)
        {
            y = anchorScreenBounds.Top - Height - gap;
        }

        y = Math.Clamp(y, screen.Top + 8, Math.Max(screen.Top + 8, screen.Bottom - Height - 8));

        Location = new Point(x, y);
        if (!Visible)
        {
            Show();
        }

        Activate();
        Focus();
    }

    public void ShowNearCursor()
    {
        var cursor = Cursor.Position;
        ShowAnchored(new Rectangle(cursor.X - 12, cursor.Y - 12, 24, 24));
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_suppressAutoClose && Visible)
        {
            Hide();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Hide();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpiLayout();
        Invalidate();
    }

    private int ScalePx(double dip)
    {
        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        return (int)Math.Round(dip * dpi / 96.0, MidpointRounding.AwayFromZero);
    }

    private void EnsureFonts()
    {
        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        if (_cachedFontDpi == dpi && _titleFont is not null)
        {
            return;
        }

        DisposeCachedFonts();
        _cachedFontDpi = dpi;

        _titleFont = UiTypography.CreatePixelFont(15.5, bold: true, dpi);
        _cardTitleFont = UiTypography.CreatePixelFont(13.5, bold: true, dpi);
        _bodyFont = UiTypography.CreatePixelFont(12.5, bold: false, dpi);
        _smallFont = UiTypography.CreatePixelFont(12.0, bold: false, dpi);
        _smallBoldFont = UiTypography.CreatePixelFont(12.0, bold: true, dpi);
        _tinyFont = UiTypography.CreatePixelFont(10.5, bold: false, dpi);
        _tinyBoldFont = UiTypography.CreatePixelFont(10.5, bold: true, dpi);
    }

    private void DisposeCachedFonts()
    {
        _titleFont?.Dispose();
        _cardTitleFont?.Dispose();
        _bodyFont?.Dispose();
        _smallFont?.Dispose();
        _smallBoldFont?.Dispose();
        _tinyFont?.Dispose();
        _tinyBoldFont?.Dispose();
        _titleFont = null;
        _cardTitleFont = null;
        _bodyFont = null;
        _smallFont = null;
        _smallBoldFont = null;
        _tinyFont = null;
        _tinyBoldFont = null;
        _cachedFontDpi = 0;
    }

    private void ApplyDpiLayout()
    {
        var w = ScalePx(436);
        var pad = ScalePx(18);
        var headerH = ScalePx(30);
        var tabBarH = ScalePx(36);
        var statusH = ScalePx(58);
        var cardH = ScalePx(78);
        var checkH = ScalePx(28);
        var btnH = ScalePx(36);
        var gap = ScalePx(11);

        var y = pad;
        _refreshRect = new Rectangle(w - pad - ScalePx(76), y + ScalePx(1), ScalePx(76), ScalePx(28));
        y += headerH + ScalePx(10);

        _tabBarRect = new Rectangle(pad, y, w - (2 * pad), tabBarH);
        var innerPad = ScalePx(4);
        var tabW = (_tabBarRect.Width - (innerPad * 2)) / 3;
        var tabH = _tabBarRect.Height - (innerPad * 2);
        _tabCodexRect = new Rectangle(_tabBarRect.Left + innerPad, _tabBarRect.Top + innerPad, tabW, tabH);
        _tabAgRect = new Rectangle(_tabCodexRect.Right, _tabBarRect.Top + innerPad, tabW, tabH);
        _tabMultiRect = new Rectangle(_tabAgRect.Right, _tabBarRect.Top + innerPad, _tabBarRect.Right - innerPad - _tabAgRect.Right, tabH);
        y += tabBarH + ScalePx(10);

        _statusBoxRect = new Rectangle(pad, y, w - (2 * pad), statusH);
        y += statusH + gap;

        _card1Rect = new Rectangle(pad, y, w - (2 * pad), cardH);
        _card1ActionRect = new Rectangle(
            _card1Rect.Right - ScalePx(98),
            _card1Rect.Top + ScalePx(11),
            ScalePx(86),
            ScalePx(26));
        y += cardH + gap;

        _card2Rect = new Rectangle(pad, y, w - (2 * pad), cardH);
        var showCard2Action = _activeTab switch
        {
            FlyoutSectionTab.Codex => (_codexStatus?.Config.CustomProviders.Count ?? 0) > 1,
            FlyoutSectionTab.MultiInstance => true,
            _ => false
        };
        _card2ActionRect = showCard2Action
            ? new Rectangle(_card2Rect.Right - ScalePx(98), _card2Rect.Top + ScalePx(11), ScalePx(86), ScalePx(26))
            : Rectangle.Empty;
        y += cardH + gap;

        if (_activeTab == FlyoutSectionTab.MultiInstance)
        {
            _usageStripRect = Rectangle.Empty;
            _usageDetailLinkRect = Rectangle.Empty;
            Array.Clear(_usageRangePills);
            _check1Rect = Rectangle.Empty;
            _check2Rect = Rectangle.Empty;
            y += ScalePx(2);
        }
        else
        {
            var stripH = ScalePx(58);
            _usageStripRect = new Rectangle(pad, y, w - (2 * pad), stripH);
            LayoutUsageStripRangePills();
            y += stripH + ScalePx(9);

            _check1Rect = new Rectangle(pad, y, w - (2 * pad), checkH);
            y += checkH + ScalePx(4);

            _check2Rect = new Rectangle(pad, y, w - (2 * pad), checkH);
            y += checkH + ScalePx(10);
        }

        var btnGap = ScalePx(10);
        var halfW = (w - (2 * pad) - btnGap) / 2;
        _footerLeftRect = new Rectangle(pad, y, halfW, btnH);
        _footerRightRect = new Rectangle(pad + halfW + btnGap, y, w - (2 * pad) - halfW - btnGap, btnH);
        y += btnH + pad;

        if (Width != w || Height != y)
        {
            Size = new Size(w, y);
            if (!_dwmRoundedApplied)
            {
                using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, w, y), ScalePx(10));
                Region?.Dispose();
                Region = new Region(path);
            }
        }
    }

    private HoverZone HitTestZone(Point pt)
    {
        if (_tabCodexRect.Contains(pt)) return HoverZone.TabCodex;
        if (_tabAgRect.Contains(pt)) return HoverZone.TabAntigravity;
        if (_tabMultiRect.Contains(pt)) return HoverZone.TabMultiInstance;

        if (_isBusy)
        {
            return HoverZone.None;
        }

        if (_refreshRect.Contains(pt)) return HoverZone.Refresh;
        if (_card1ActionRect.Contains(pt)) return HoverZone.Card1Action;
        if (_card1Rect.Contains(pt)) return HoverZone.Card1;
        if (!_card2ActionRect.IsEmpty && _card2ActionRect.Contains(pt)) return HoverZone.Card2Action;
        if (_card2Rect.Contains(pt))
        {
            if (_activeTab == FlyoutSectionTab.Codex && GetSelectedGateway() is null) return HoverZone.None;
            return HoverZone.Card2;
        }

        if (!_usageStripRect.IsEmpty && _usageStripRect.Contains(pt))
        {
            return HitTestUsageRangePill(pt) >= 0 ? HoverZone.UsageRangePill : HoverZone.UsageStrip;
        }
        if (!_check1Rect.IsEmpty && _check1Rect.Contains(pt)) return HoverZone.CheckRow1;
        if (!_check2Rect.IsEmpty && _check2Rect.Contains(pt)) return HoverZone.CheckRow2;
        if (_footerLeftRect.Contains(pt)) return HoverZone.FooterLeft;
        if (_footerRightRect.Contains(pt)) return HoverZone.FooterRight;
        return HoverZone.None;
    }

    private void LayoutUsageStripRangePills()
    {
        var pillDefs = new (TokenUsageRangePreset Value, string Label, int DipW)[]
        {
            (TokenUsageRangePreset.Today, "今天", 38),
            (TokenUsageRangePreset.Days7, "7天", 34),
            (TokenUsageRangePreset.Days30, "30天", 40),
            (TokenUsageRangePreset.Month, "本月", 38),
            (TokenUsageRangePreset.All, "全部", 38)
        };
        var px = _usageStripRect.Left + ScalePx(13);
        var py = _usageStripRect.Top + ScalePx(6);
        var ph = ScalePx(21);
        var gap = ScalePx(4);
        for (var i = 0; i < pillDefs.Length; i++)
        {
            var pw = ScalePx(pillDefs[i].DipW);
            _usageRangePills[i] = (pillDefs[i].Value, pillDefs[i].Label, new Rectangle(px, py, pw, ph));
            px += pw + gap;
        }

        var detailW = ScalePx(72);
        _usageDetailLinkRect = new Rectangle(_usageStripRect.Right - detailW - ScalePx(10), py, detailW, ph);
    }

    private int HitTestUsageRangePill(Point pt)
    {
        if (_usageStripRect.IsEmpty)
        {
            return -1;
        }

        for (var i = 0; i < _usageRangePills.Length; i++)
        {
            if (!_usageRangePills[i].Rect.IsEmpty && _usageRangePills[i].Rect.Contains(pt))
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var nextZone = HitTestZone(e.Location);
        var nextRangeIdx = nextZone == HoverZone.UsageRangePill ? HitTestUsageRangePill(e.Location) : -1;
        if (nextZone == _hoverZone && nextRangeIdx == _hoveredUsageRangeIndex)
        {
            return;
        }

        _hoverZone = nextZone;
        _hoveredUsageRangeIndex = nextRangeIdx;
        Cursor = nextZone != HoverZone.None ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverZone != HoverZone.None || _hoveredUsageRangeIndex != -1)
        {
            _hoverZone = HoverZone.None;
            _hoveredUsageRangeIndex = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        var zone = HitTestZone(e.Location);
        if (zone == HoverZone.TabCodex) { SelectTab(FlyoutSectionTab.Codex, notify: true); return; }
        if (zone == HoverZone.TabAntigravity) { SelectTab(FlyoutSectionTab.Antigravity, notify: true); return; }
        if (zone == HoverZone.TabMultiInstance) { SelectTab(FlyoutSectionTab.MultiInstance, notify: true); return; }

        if (_isBusy)
        {
            return;
        }

        if (zone == HoverZone.UsageRangePill)
        {
            var idx = HitTestUsageRangePill(e.Location);
            if (idx >= 0 && idx < _usageRangePills.Length)
            {
                var nextRange = _usageRangePills[idx].Value;
                if (nextRange != _usageRange)
                {
                    _usageRange = nextRange;
                    Invalidate(_usageStripRect);
                    TokenUsageRangeChanged?.Invoke(this, nextRange);
                }
            }

            return;
        }

        if (zone == HoverZone.Refresh)
        {
            RefreshRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_activeTab == FlyoutSectionTab.Codex)
        {
            HandleCodexClick(zone);
        }
        else if (_activeTab == FlyoutSectionTab.Antigravity)
        {
            HandleAntigravityClick(zone);
        }
        else
        {
            HandleMultiInstanceClick(zone);
        }
    }

    private void HandleCodexClick(HoverZone zone)
    {
        switch (zone)
        {
            case HoverZone.Card1Action:
                AccountSwitchMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect));
                break;
            case HoverZone.Card1:
                SwitchRequested?.Invoke(this, new ModeSwitchRequestEventArgs(CodexModeKind.ChatGptAccount, null));
                break;
            case HoverZone.Card2Action:
                if (_codexStatus is not null && _codexStatus.Config.CustomProviders.Count > 1)
                {
                    var providers = _codexStatus.Config.CustomProviders;
                    var idx = providers.Select((p, index) => (p, index))
                        .FirstOrDefault(x => x.p.Id.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase)).index;
                    _selectedGatewayId = providers[(idx + 1) % providers.Count].Id;
                    Invalidate();
                }
                break;
            case HoverZone.Card2:
                SwitchRequested?.Invoke(this, new ModeSwitchRequestEventArgs(CodexModeKind.CustomGateway, _selectedGatewayId));
                break;
            case HoverZone.UsageStrip:
                TokenUsageRequested?.Invoke(this, (TokenUsageSourceFilter.Codex, _usageRange));
                break;
            case HoverZone.CheckRow1:
                _codexAutoRestartChecked = !_codexAutoRestartChecked;
                AutoRestartChanged?.Invoke(this, _codexAutoRestartChecked);
                Invalidate();
                break;
            case HoverZone.CheckRow2:
                _codexAutoFailoverChecked = !_codexAutoFailoverChecked;
                AutoFailoverChanged?.Invoke(this, _codexAutoFailoverChecked);
                Invalidate();
                break;
            case HoverZone.FooterLeft:
                BrowserLoginRequested?.Invoke(this, EventArgs.Empty);
                break;
            case HoverZone.FooterRight:
                RestartDesktopRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void HandleAntigravityClick(HoverZone zone)
    {
        switch (zone)
        {
            case HoverZone.Card1Action:
                AntigravityAccountMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect));
                break;
            case HoverZone.Card1:
                if (_agStatus is { CanSwitchToSavedAccount: true, ActiveAccount: { } saved })
                {
                    SavedAntigravitySwitchRequested?.Invoke(this, saved.AccountKey);
                }
                else if (_agStatus is not { HasUsableLocalCredential: true } and not { HasSavedRefreshToken: true })
                {
                    AntigravityAuthorizeRequested?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    AntigravityAccountMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect));
                }
                break;
            case HoverZone.Card2:
                GeminiRelayRequested?.Invoke(this, EventArgs.Empty);
                break;
            case HoverZone.UsageStrip:
                TokenUsageRequested?.Invoke(this, (TokenUsageSourceFilter.Antigravity, _usageRange));
                break;
            case HoverZone.CheckRow1:
                _agAutoRestartChecked = !_agAutoRestartChecked;
                AntigravityAutoRestartChanged?.Invoke(this, _agAutoRestartChecked);
                Invalidate();
                break;
            case HoverZone.CheckRow2:
                _agAutoFailoverChecked = !_agAutoFailoverChecked;
                AntigravityAutoFailoverChanged?.Invoke(this, _agAutoFailoverChecked);
                Invalidate();
                break;
            case HoverZone.FooterLeft:
                AntigravityAddAccountRequested?.Invoke(this, EventArgs.Empty);
                break;
            case HoverZone.FooterRight:
                AntigravityRestartRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void HandleMultiInstanceClick(HoverZone zone)
    {
        switch (zone)
        {
            case HoverZone.Card1Action:
                MultiOpenAntigravityMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect));
                break;
            case HoverZone.Card1:
                QuickMultiOpenAntigravityRequested?.Invoke(this, EventArgs.Empty);
                break;
            case HoverZone.Card2Action:
                MultiOpenCodexMenuRequested?.Invoke(this, RectangleToScreen(_card2ActionRect));
                break;
            case HoverZone.Card2:
                QuickMultiOpenCodexRequested?.Invoke(this, EventArgs.Empty);
                break;
            case HoverZone.FooterLeft:
                OpenMultiInstanceManagerRequested?.Invoke(this, EventArgs.Empty);
                break;
            case HoverZone.FooterRight:
                AddCustomMultiInstanceRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        EnsureFonts();

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var pad = ScalePx(18);
        var radius = ScalePx(10);
        using var borderPen = new Pen(_palette.Border, Math.Max(1f, DeviceDpi / 96f));

        if (_dwmRoundedApplied)
        {
            g.Clear(_palette.Surface);
        }
        else
        {
            using var bgBrush = new SolidBrush(_palette.Surface);
            using var outerPath = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), radius);
            g.FillPath(bgBrush, outerPath);

            using var borderPath = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), radius);
            g.DrawPath(borderPen, borderPath);
        }

        // Header
        var headerTitle = _activeTab switch
        {
            FlyoutSectionTab.Codex => "FTC Switcher · Codex",
            FlyoutSectionTab.Antigravity => "FTC Switcher · 反重力",
            _ => "FTC Switcher · 应用多开"
        };
        var headerAccent = _activeTab switch
        {
            FlyoutSectionTab.Codex => _palette.AccentAccount,
            FlyoutSectionTab.Antigravity => _palette.AccentAntigravity,
            _ => _palette.AccentGateway
        };
        var brandBar = new Rectangle(pad, pad + ScalePx(6), ScalePx(4), ScalePx(18));
        using (var brandPath = GraphicsPaths.RoundedRect(brandBar, ScalePx(2)))
        using (var brandBrush = new SolidBrush(headerAccent))
        {
            g.FillPath(brandBrush, brandPath);
        }

        var headerBounds = new Rectangle(pad + ScalePx(10), pad, Width - (2 * pad) - _refreshRect.Width - ScalePx(16), ScalePx(30));
        UiTypography.DrawCrispText(
            g,
            headerTitle,
            _titleFont!,
            headerBounds,
            _palette.TextPrimary,
            _palette.Surface,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        DrawPillButton(
            g,
            _refreshRect,
            _isBusy ? "处理中…" : "刷新状态",
            _smallFont!,
            hovered: _hoverZone == HoverZone.Refresh,
            accentOutline: false);

        // Segmented App Switcher Bar
        DrawSegmentedTabBar(g, borderPen);

        if (_activeTab == FlyoutSectionTab.Codex)
        {
            PaintCodexSection(g, borderPen);
        }
        else if (_activeTab == FlyoutSectionTab.Antigravity)
        {
            PaintAntigravitySection(g, borderPen);
        }
        else
        {
            PaintMultiInstanceSection(g, borderPen);
        }
    }

    private void DrawSegmentedTabBar(Graphics g, Pen borderPen)
    {
        var trackBg = _palette.GetTrackBackground();
        using (var path = GraphicsPaths.RoundedRect(_tabBarRect, ScalePx(10)))
        using (var fill = new SolidBrush(trackBg))
        {
            g.FillPath(fill, path);
            g.DrawPath(borderPen, path);
        }

        var runningCount = _instances.Count(i => i.IsRunning);
        var multiLabel = runningCount > 0 ? $"应用多开 ({runningCount})" : "应用多开";

        DrawTabPill(g, _tabCodexRect, "Codex", _activeTab == FlyoutSectionTab.Codex, _hoverZone == HoverZone.TabCodex,
            _palette.AccentAccount, _codexStatus?.IsCurrentModeHealthy ?? true, trackBg);
        DrawTabPill(g, _tabAgRect, "反重力", _activeTab == FlyoutSectionTab.Antigravity, _hoverZone == HoverZone.TabAntigravity,
            _palette.AccentAntigravity, _agStatus?.IsHealthy ?? false, trackBg);
        DrawTabPill(g, _tabMultiRect, multiLabel, _activeTab == FlyoutSectionTab.MultiInstance, _hoverZone == HoverZone.TabMultiInstance,
            _palette.AccentGateway, runningCount > 0, trackBg);
    }

    private void DrawTabPill(
        Graphics g,
        Rectangle rect,
        string label,
        bool isActive,
        bool isHovered,
        Color accent,
        bool dotHealthy,
        Color trackBg)
    {
        var pillBg = isActive ? accent : (isHovered ? _palette.CardHover : trackBg);
        if (isActive || isHovered)
        {
            using var path = GraphicsPaths.RoundedRect(rect, ScalePx(7));
            using var fill = new SolidBrush(pillBg);
            g.FillPath(fill, path);
        }

        var font = isActive ? _smallBoldFont! : _smallFont!;
        var dotSize = ScalePx(6);
        var textSz = TextRenderer.MeasureText(label, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        var totalW = dotSize + ScalePx(6) + textSz.Width;
        var startX = rect.Left + Math.Max(ScalePx(6), (rect.Width - totalW) / 2);

        using (var dotBrush = new SolidBrush(isActive ? Color.White : (dotHealthy ? accent : _palette.WarningDot)))
        {
            g.FillEllipse(dotBrush, startX, rect.Top + ((rect.Height - dotSize) / 2), dotSize, dotSize);
        }

        var textBounds = new Rectangle(startX + dotSize + ScalePx(6), rect.Top, Math.Max(10, rect.Right - (startX + dotSize + ScalePx(6)) - ScalePx(2)), rect.Height);
        UiTypography.DrawCrispText(
            g,
            label,
            font,
            textBounds,
            isActive ? Color.White : _palette.TextSecondary,
            pillBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintStatusBox(Graphics g, Pen borderPen, string line1, string line2, bool healthy)
    {
        var cardBg = _palette.CardBackground;
        using (var statusPath = GraphicsPaths.RoundedRect(_statusBoxRect, ScalePx(10)))
        using (var statusBrush = new SolidBrush(cardBg))
        {
            g.FillPath(statusBrush, statusPath);
            g.DrawPath(borderPen, statusPath);
        }

        var dotColor = healthy ? _palette.HealthyDot : _palette.WarningDot;
        var accentStrip = new Rectangle(_statusBoxRect.Left + ScalePx(5), _statusBoxRect.Top + ScalePx(10), ScalePx(3), _statusBoxRect.Height - ScalePx(20));
        using (var stripPath = GraphicsPaths.RoundedRect(accentStrip, ScalePx(2)))
        using (var stripBrush = new SolidBrush(dotColor))
        {
            g.FillPath(stripBrush, stripPath);
        }

        var dotSz = ScalePx(8);
        var dotX = _statusBoxRect.Left + ScalePx(17);
        var dotY = _statusBoxRect.Top + ScalePx(14);
        using (var haloBrush = new SolidBrush(Color.FromArgb(44, dotColor)))
        {
            var pad = ScalePx(3);
            g.FillEllipse(haloBrush, dotX - pad, dotY - pad, dotSz + (pad * 2), dotSz + (pad * 2));
        }
        using (var dotBrush = new SolidBrush(dotColor))
        {
            g.FillEllipse(dotBrush, dotX, dotY, dotSz, dotSz);
        }

        UiTypography.DrawCrispText(
            g,
            line1,
            _cardTitleFont!,
            new Rectangle(_statusBoxRect.Left + ScalePx(33), _statusBoxRect.Top + ScalePx(7), _statusBoxRect.Width - ScalePx(44), ScalePx(23)),
            _palette.TextPrimary,
            cardBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        UiTypography.DrawCrispText(
            g,
            line2,
            _smallFont!,
            new Rectangle(_statusBoxRect.Left + ScalePx(17), _statusBoxRect.Top + ScalePx(32), _statusBoxRect.Width - ScalePx(28), ScalePx(20)),
            _bannerFeedback is not null ? _palette.AccentGateway : _palette.TextSecondary,
            cardBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintCodexSection(Graphics g, Pen borderPen)
    {
        PaintStatusBox(
            g,
            borderPen,
            BuildCodexPrimaryStatusLine(),
            _bannerFeedback ?? BuildCodexSecondaryDiagnosticLine(),
            _codexStatus?.IsCurrentModeHealthy ?? false);

        // Card 1: ChatGPT Login Account
        var isAccountActive = _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount;
        var codexQuotaPct = (_codexStatus?.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus?.Account.SelectedAccountKey))?.EffectiveFiveHourRemainingPercent;
        DrawModeCard(
            g,
            _card1Rect,
            title: "ChatGPT 登录账号",
            subtitle: BuildCodexAccountCardSubtitle(),
            badge: isAccountActive ? "当前使用" : "点击切换",
            isActive: isAccountActive,
            isHovered: _hoverZone == HoverZone.Card1,
            accentColor: _palette.AccentAccount,
            _cardTitleFont!,
            _smallFont!,
            reserveRightWidth: _card1ActionRect.Width + ScalePx(8),
            quotaRemainingPercent: codexQuotaPct);

        DrawPillButton(g, _card1ActionRect, "切换账号 ▾", _smallFont!, hovered: _hoverZone == HoverZone.Card1Action, accentOutline: false);

        // Card 2: Custom Gateway
        var selectedGateway = GetSelectedGateway();
        var isGatewayActive = _codexStatus?.Config.ActiveMode == CodexModeKind.CustomGateway
            && (_selectedGatewayId is null
                || string.Equals(_codexStatus.Config.ActiveProviderId, _selectedGatewayId, StringComparison.OrdinalIgnoreCase));
        var gwTitle = selectedGateway is not null
            ? $"自定义网关 · {selectedGateway.DisplayName} ({selectedGateway.ProviderId})"
            : "自定义 API 网关 (未配置)";
        var gwSub = selectedGateway is not null
            ? $"{selectedGateway.BaseUrl ?? "默认地址"} · {selectedGateway.StatusText}"
            : "请在 ~/.codex/config.toml 中配置 [model_providers.<id>]";

        DrawModeCard(
            g,
            _card2Rect,
            title: gwTitle,
            subtitle: gwSub,
            badge: isGatewayActive ? "当前使用" : (selectedGateway is not null ? "点击切换" : "不可用"),
            isActive: isGatewayActive,
            isHovered: _hoverZone == HoverZone.Card2,
            accentColor: _palette.AccentGateway,
            _cardTitleFont!,
            _smallFont!,
            reserveRightWidth: _card2ActionRect.IsEmpty ? 0 : _card2ActionRect.Width + ScalePx(8));

        if (!_card2ActionRect.IsEmpty)
        {
            DrawPillButton(g, _card2ActionRect, "换网关 ↻", _smallFont!, hovered: _hoverZone == HoverZone.Card2Action, accentOutline: false);
        }

        PaintUsageSummaryStrip(g, borderPen, _codexUsage, _palette.AccentAccount);
        DrawCheckboxRow(g, _check1Rect, "切换后自动重启运行中的 Codex 桌面端", _codexAutoRestartChecked, _bodyFont!);
        DrawCheckboxRow(g, _check2Rect, "5小时额度为 0 时自动切换可用账号或网关", _codexAutoFailoverChecked, _bodyFont!);

        var highlightLogin = _codexStatus is { Account.HasVaultBackup: false, Account.IsLoggedIn: false }
            || _codexStatus is { Account.IsExpired: true }
            || _codexStatus is { Account.HasRefreshToken: false };
        DrawPillButton(g, _footerLeftRect, "浏览器登录账号", _bodyFont!, hovered: _hoverZone == HoverZone.FooterLeft, accentOutline: highlightLogin);

        var desktopBtnText = _codexStatus?.IsDesktopRunning == true ? "重启 Codex 桌面端" : "启动 Codex 桌面端";
        DrawPillButton(g, _footerRightRect, desktopBtnText, _bodyFont!, hovered: _hoverZone == HoverZone.FooterRight, accentOutline: false);
    }

    private void PaintAntigravitySection(Graphics g, Pen borderPen)
    {
        var active = _agStatus?.ActiveAccount;
        var primaryLine = active is null
            ? "反重力尚未导入账号"
            : $"所选账号：{active.Email}" + (string.IsNullOrWhiteSpace(active.SubscriptionTier) ? string.Empty : $" · {active.SubscriptionTier}");

        var savedCredentialHint = _agStatus switch
        {
            { CanSwitchToSavedAccount: true } => "已保存授权凭据，点击账号卡片切换到本机客户端",
            { HasSavedRefreshToken: true } => "访问令牌待刷新，若来自 Cockpit Tools，请刷新后重新导入",
            _ => "点击待授权打开 Google OAuth 授权，完成后自动写入凭据"
        };
        var clientState = active is not null && _agStatus?.HasUsableLocalCredential != true
            ? savedCredentialHint
            : _agStatus?.IsDesktopRunning == true
                ? $"{_agStatus.ClientLabel} 运行中 · 共 {_agStatus.SavedAccounts.Count} 个已存账号"
                : $"{_agStatus?.ClientLabel ?? "反重力客户端"} 未启动 · 共 {_agStatus?.SavedAccounts.Count ?? 0} 个已存账号";

        PaintStatusBox(
            g,
            borderPen,
            primaryLine,
            _bannerFeedback ?? clientState,
            _agStatus?.IsHealthy ?? false);

        // Card 1: Active Antigravity Account
        var activeSub = active is null
            ? "点击下方「添加 / 导入账号」支持 Google OAuth 或 Token / JSON 批量导入"
            : _agStatus?.HasUsableLocalCredential != true
                ? savedCredentialHint
                : _agStatus.ActiveQuota is { } q
                    ? $"{active.Email} · {q.FormatDetailedSummary()}"
                    : $"{active.Email} · 已登录并同步本机凭据";

        DrawModeCard(
            g,
            _card1Rect,
            title: "Antigravity 登录账号",
            subtitle: activeSub,
            badge: _agStatus?.HasUsableLocalCredential == true ? "当前使用" : _agStatus?.SavedCredentialLabel ?? "待授权",
            isActive: _agStatus?.HasUsableLocalCredential == true,
            isHovered: _hoverZone == HoverZone.Card1,
            accentColor: _palette.AccentAntigravity,
            _cardTitleFont!,
            _smallFont!,
            reserveRightWidth: _card1ActionRect.Width + ScalePx(8),
            quotaRemainingPercent: _agStatus?.ActiveQuota?.EffectiveFiveHourRemainingPercent);

        DrawPillButton(g, _card1ActionRect, "切换账号 ▾", _smallFont!, hovered: _hoverZone == HoverZone.Card1Action, accentOutline: false);

        DrawModeCard(
            g,
            _card2Rect,
            title: "Gemini 接力",
            subtitle: "准备当前会话和项目变更，交给 Gemini 继续",
            badge: "打开接力",
            isActive: false,
            isHovered: _hoverZone == HoverZone.Card2,
            accentColor: _palette.AccentGateway,
            _cardTitleFont!,
            _smallFont!);

        PaintUsageSummaryStrip(g, borderPen, _agUsage, _palette.AccentAntigravity);
        DrawCheckboxRow(g, _check1Rect, "切换后自动重启运行中的反重力客户端（推荐）", _agAutoRestartChecked, _bodyFont!);
        DrawCheckboxRow(g, _check2Rect, "额度 0% 自动切备用号，无号可切时唤起 Gemini 接力", _agAutoFailoverChecked, _bodyFont!);

        DrawPillButton(
            g,
            _footerLeftRect,
            "添加 / 导入账号",
            _bodyFont!,
            hovered: _hoverZone == HoverZone.FooterLeft,
            accentOutline: active is null);

        var agDesktopBtn = _agStatus?.IsDesktopRunning == true ? "重启反重力客户端" : "启动反重力客户端";
        DrawPillButton(
            g,
            _footerRightRect,
            agDesktopBtn,
            _bodyFont!,
            hovered: _hoverZone == HoverZone.FooterRight,
            accentOutline: false);
    }

    private void PaintMultiInstanceSection(Graphics g, Pen borderPen)
    {
        var runningCount = _instances.Count(i => i.IsRunning);
        var totalCount = _instances.Count;
        var agRunning = _instances.Count(i => i.IsRunning && i.Profile.AppKind == MultiInstanceAppKind.Antigravity);
        var codexRunning = _instances.Count(i => i.IsRunning && i.Profile.AppKind == MultiInstanceAppKind.Codex);

        PaintStatusBox(
            g,
            borderPen,
            $"应用多开 · 运行中 {runningCount} 个 / 已配置 {totalCount} 个独立实例",
            _bannerFeedback ?? "每个实例独立 user-data-dir 与隔离凭据，多账号并排运行互不串号",
            runningCount > 0 || totalCount > 0);

        DrawModeCard(
            g,
            _card1Rect,
            title: "多开反重力 (Antigravity)",
            subtitle: agRunning > 0
                ? $"当前已多开 {agRunning} 个独立窗口 · 独立 user-data 与 GEMINI_HOME"
                : "为不同 Google 账号创建独立反重力窗口，同时使用互不冲突",
            badge: "立即多开",
            isActive: agRunning > 0,
            isHovered: _hoverZone == HoverZone.Card1,
            accentColor: _palette.AccentAntigravity,
            _cardTitleFont!,
            _smallFont!,
            reserveRightWidth: _card1ActionRect.Width + ScalePx(8));

        DrawPillButton(g, _card1ActionRect, "选账号 ▾", _smallFont!, hovered: _hoverZone == HoverZone.Card1Action, accentOutline: false);

        DrawModeCard(
            g,
            _card2Rect,
            title: "多开 Codex 桌面端",
            subtitle: codexRunning > 0
                ? $"当前已多开 {codexRunning} 个独立窗口 · 独立 CODEX_HOME 隔离"
                : "支持账号模式与 API 网关模式独立窗口同时并行运行",
            badge: "立即多开",
            isActive: codexRunning > 0,
            isHovered: _hoverZone == HoverZone.Card2,
            accentColor: _palette.AccentAccount,
            _cardTitleFont!,
            _smallFont!,
            reserveRightWidth: _card2ActionRect.Width + ScalePx(8));

        DrawPillButton(g, _card2ActionRect, "选账号 ▾", _smallFont!, hovered: _hoverZone == HoverZone.Card2Action, accentOutline: false);

        DrawPillButton(g, _footerLeftRect, "管理全部多开实例…", _bodyFont!, hovered: _hoverZone == HoverZone.FooterLeft, accentOutline: false);
        DrawPillButton(g, _footerRightRect, "添加自定义应用 (.exe)", _bodyFont!, hovered: _hoverZone == HoverZone.FooterRight, accentOutline: false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCachedFonts();
            Region?.Dispose();
            Region = null;
        }

        base.Dispose(disposing);
    }

    private void DrawModeCard(
        Graphics g,
        Rectangle rect,
        string title,
        string subtitle,
        string badge,
        bool isActive,
        bool isHovered,
        Color accentColor,
        Font titleFont,
        Font subtitleFont,
        int reserveRightWidth = 0,
        double? quotaRemainingPercent = null)
    {
        var radius = ScalePx(10);
        var bg = isActive
            ? _palette.GetActiveCardBackground(accentColor)
            : isHovered
                ? _palette.CardHover
                : _palette.CardBackground;
        var stroke = isActive ? accentColor : (isHovered ? SwitcherPalette.BlendColor(_palette.Border, accentColor, 0.55) : _palette.Border);
        var strokeW = isActive ? Math.Max(1.5f, 1.5f * DeviceDpi / 96f) : Math.Max(1f, DeviceDpi / 96f);

        using var path = GraphicsPaths.RoundedRect(rect, radius);
        using var fill = new SolidBrush(bg);
        using var pen = new Pen(stroke, strokeW);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        var badgeW = ScalePx(68);
        var badgeH = ScalePx(26);
        var badgeRect = new Rectangle(
            rect.Right - ScalePx(12) - badgeW - reserveRightWidth,
            rect.Top + ScalePx(11),
            badgeW,
            badgeH);

        var badgeBg = isActive ? accentColor : _palette.Surface;
        using (var badgePath = GraphicsPaths.RoundedRect(badgeRect, ScalePx(7)))
        using (var badgeFill = new SolidBrush(badgeBg))
        {
            g.FillPath(badgeFill, badgePath);
            if (!isActive)
            {
                using var badgeBorder = new Pen(_palette.Border, 1f);
                g.DrawPath(badgeBorder, badgePath);
            }
        }

        UiTypography.DrawCrispText(
            g,
            badge,
            isActive ? _smallBoldFont! : subtitleFont,
            badgeRect,
            isActive ? Color.White : _palette.TextSecondary,
            badgeBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var titleBounds = new Rectangle(
            rect.Left + ScalePx(14),
            rect.Top + ScalePx(11),
            Math.Max(40, badgeRect.Left - rect.Left - ScalePx(20)),
            ScalePx(26));
        UiTypography.DrawCrispText(
            g,
            title,
            titleFont,
            titleBounds,
            _palette.TextPrimary,
            bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        var subBounds = new Rectangle(
            rect.Left + ScalePx(14),
            rect.Top + ScalePx(42),
            rect.Width - ScalePx(28),
            ScalePx(22));
        UiTypography.DrawCrispText(
            g,
            subtitle,
            subtitleFont,
            subBounds,
            _palette.TextSecondary,
            bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (quotaRemainingPercent.HasValue)
        {
            var pct = Math.Clamp(quotaRemainingPercent.Value, 0.0, 100.0);
            var barH = Math.Max(3, ScalePx(3));
            var barRect = new Rectangle(rect.Left + ScalePx(14), rect.Bottom - ScalePx(8), rect.Width - ScalePx(28), barH);
            var trackColor = _palette.IsDark ? Color.FromArgb(45, 52, 68) : Color.FromArgb(226, 232, 240);
            using (var trackPath = GraphicsPaths.RoundedRect(barRect, barH / 2))
            using (var trackBrush = new SolidBrush(trackColor))
            {
                g.FillPath(trackBrush, trackPath);
            }

            var fillW = (int)Math.Round(barRect.Width * (pct / 100.0));
            if (fillW > 0)
            {
                var barColor = pct <= 10 ? Color.FromArgb(239, 68, 68)
                    : pct < 30 ? _palette.WarningDot
                    : accentColor;
                var fillRect = new Rectangle(barRect.Left, barRect.Top, Math.Max(barH, fillW), barH);
                using var fillPath = GraphicsPaths.RoundedRect(fillRect, barH / 2);
                using var barBrush = new SolidBrush(barColor);
                g.FillPath(barBrush, fillPath);
            }
        }
    }

    private void PaintUsageSummaryStrip(Graphics g, Pen borderPen, TokenUsageSummaryReport? report, Color accent)
    {
        if (_usageStripRect.IsEmpty)
        {
            return;
        }

        var cardHovered = _hoverZone == HoverZone.UsageStrip;
        var anyHovered = cardHovered || _hoverZone == HoverZone.UsageRangePill;
        var bg = cardHovered ? _palette.CardHover : _palette.CardBackground;
        using (var path = GraphicsPaths.RoundedRect(_usageStripRect, ScalePx(9)))
        using (var fill = new SolidBrush(bg))
        using (var stroke = anyHovered ? new Pen(SwitcherPalette.BlendColor(_palette.Border, accent, 0.55), 1f) : new Pen(_palette.Border, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(stroke, path);
        }

        var leftAccent = new Rectangle(_usageStripRect.Left + ScalePx(5), _usageStripRect.Top + ScalePx(8), ScalePx(3), _usageStripRect.Height - ScalePx(16));
        using (var aPath = GraphicsPaths.RoundedRect(leftAccent, ScalePx(2)))
        using (var aBrush = new SolidBrush(accent))
        {
            g.FillPath(aBrush, aPath);
        }

        // Top row: interactive date-range pills (今天 / 7天 / 30天 / 本月 / 全部) + "趋势详情 ▸" link
        for (var i = 0; i < _usageRangePills.Length; i++)
        {
            var pill = _usageRangePills[i];
            if (pill.Rect.IsEmpty) continue;
            var active = pill.Value == _usageRange;
            var pillHover = _hoverZone == HoverZone.UsageRangePill && _hoveredUsageRangeIndex == i;
            var pillBg = active
                ? accent
                : pillHover
                    ? SwitcherPalette.BlendColor(bg, accent, 0.16)
                    : _palette.GetTrackBackground();
            var pillFg = active ? Color.White : (pillHover ? _palette.TextPrimary : _palette.TextSecondary);

            using (var pPath = GraphicsPaths.RoundedRect(pill.Rect, ScalePx(6)))
            using (var pBrush = new SolidBrush(pillBg))
            {
                g.FillPath(pBrush, pPath);
                if (!active)
                {
                    using var pPen = new Pen(pillHover ? SwitcherPalette.BlendColor(_palette.Border, accent, 0.5) : Color.FromArgb(90, _palette.Border), 1f);
                    g.DrawPath(pPen, pPath);
                }
            }

            UiTypography.DrawCrispText(
                g,
                pill.Label,
                active ? _tinyBoldFont! : _tinyFont!,
                pill.Rect,
                pillFg,
                pillBg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        UiTypography.DrawCrispText(
            g,
            "趋势详情 ▸",
            _smallBoldFont!,
            _usageDetailLinkRect,
            accent,
            bg,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Bottom row: range summary + mini sparkline (hourly for Today, daily for multi-day ranges)
        var matchedReport = report is not null && report.Range == _usageRange ? report : null;
        var bottomY = _usageStripRect.Top + ScalePx(31);
        var bottomH = Math.Max(ScalePx(20), _usageStripRect.Bottom - bottomY - ScalePx(5));

        var sparkW = 0;
        if (matchedReport is { Series.Count: > 0 } && matchedReport.Totals.TotalTokens > 0)
        {
            sparkW = ScalePx(76);
            var sparkRect = new Rectangle(_usageStripRect.Right - sparkW - ScalePx(10), bottomY + ScalePx(2), sparkW, Math.Max(ScalePx(12), bottomH - ScalePx(5)));
            using (var baseLine = new Pen(Color.FromArgb(_palette.IsDark ? 55 : 42, _palette.Border), 1f))
            {
                g.DrawLine(baseLine, sparkRect.Left, sparkRect.Bottom, sparkRect.Right, sparkRect.Bottom);
            }

            var maxTok = matchedReport.Series.Max(s => s.Tokens.TotalTokens);
            if (maxTok > 0)
            {
                var step = (float)sparkRect.Width / matchedReport.Series.Count;
                var bw = Math.Max(1.4f, Math.Min(ScalePx(7), step - 0.8f));
                using var barBrush = new SolidBrush(Color.FromArgb(_palette.IsDark ? 185 : 155, accent));
                for (var i = 0; i < matchedReport.Series.Count; i++)
                {
                    var val = matchedReport.Series[i].Tokens.TotalTokens;
                    if (val == 0) continue;
                    var bh = Math.Max(2f, (float)((double)val / maxTok * (sparkRect.Height - 1)));
                    var bx = sparkRect.Left + (i * step) + Math.Max(0f, (step - bw) / 2f);
                    g.FillRectangle(barBrush, bx, sparkRect.Bottom - bh, bw, bh);
                }
            }
        }

        var rangeLabel = TokenUsageService.FormatRangeLabel(_usageRange);
        var summaryText = matchedReport is null
            ? $"{rangeLabel} Token：正在统计…"
            : matchedReport.Totals.TotalTokens == 0
                ? $"{rangeLabel} Token：0 · 暂无记录"
                : matchedReport.Totals.CacheHitRatePercent is { } hit
                    ? $"{rangeLabel} Token：{TokenUsageService.FormatCompactTokens(matchedReport.Totals.TotalTokens, 1)} · 命中 {hit:F0}% · {matchedReport.TotalTurns}轮"
                    : $"{rangeLabel} Token：{TokenUsageService.FormatCompactTokens(matchedReport.Totals.TotalTokens, 1)} · {matchedReport.TotalTurns} 轮";

        var textRightLimit = _usageStripRect.Right - ScalePx(10) - (sparkW > 0 ? sparkW + ScalePx(10) : 0);
        var textBounds = new Rectangle(_usageStripRect.Left + ScalePx(13), bottomY, Math.Max(60, textRightLimit - (_usageStripRect.Left + ScalePx(13))), bottomH);
        UiTypography.DrawCrispText(
            g,
            summaryText,
            _smallFont!,
            textBounds,
            _palette.TextPrimary,
            bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawCheckboxRow(Graphics g, Rectangle rect, string text, bool isChecked, Font font)
    {
        var boxSz = ScalePx(17);
        var boxRect = new Rectangle(rect.Left + ScalePx(2), rect.Top + ((rect.Height - boxSz) / 2), boxSz, boxSz);
        using var boxPath = GraphicsPaths.RoundedRect(boxRect, ScalePx(5));
        using var fill = new SolidBrush(isChecked ? _palette.AccentGateway : _palette.CardBackground);
        g.FillPath(fill, boxPath);

        if (!isChecked)
        {
            using var pen = new Pen(_palette.Border, Math.Max(1f, DeviceDpi / 96f));
            g.DrawPath(pen, boxPath);
        }
        else
        {
            using var checkPen = new Pen(Color.White, Math.Max(1.8f, 1.8f * DeviceDpi / 96f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(checkPen, boxRect.Left + ScalePx(3.5), boxRect.Top + ScalePx(8.5), boxRect.Left + ScalePx(7), boxRect.Bottom - ScalePx(4.5));
            g.DrawLine(checkPen, boxRect.Left + ScalePx(7), boxRect.Bottom - ScalePx(4.5), boxRect.Right - ScalePx(3.5), boxRect.Top + ScalePx(4.5));
        }

        var labelBounds = new Rectangle(boxRect.Right + ScalePx(9), rect.Top, rect.Width - boxSz - ScalePx(13), rect.Height);
        UiTypography.DrawCrispText(
            g,
            text,
            font,
            labelBounds,
            _palette.TextPrimary,
            _palette.Surface,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawPillButton(Graphics g, Rectangle rect, string text, Font font, bool hovered, bool accentOutline)
    {
        var bg = accentOutline
            ? (hovered ? SwitcherPalette.BlendColor(_palette.CardHover, _palette.AccentAntigravity, 0.16) : _palette.GetSoftTint(_palette.AccentAntigravity))
            : (hovered ? _palette.CardHover : _palette.CardBackground);
        var borderColor = accentOutline
            ? _palette.AccentAntigravity
            : (hovered ? SwitcherPalette.BlendColor(_palette.Border, _palette.TextSecondary, 0.35) : _palette.Border);
        var foreColor = accentOutline ? _palette.AccentAntigravity : _palette.TextPrimary;

        using var path = GraphicsPaths.RoundedRect(rect, ScalePx(8));
        using var fill = new SolidBrush(bg);
        using var pen = new Pen(borderColor, Math.Max(1f, DeviceDpi / 96f));
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        UiTypography.DrawCrispText(
            g,
            text,
            accentOutline ? _smallBoldFont! : font,
            rect,
            foreColor,
            bg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private GatewayHealthSummary? GetSelectedGateway()
    {
        if (_codexStatus is null || _codexStatus.Gateways.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(_selectedGatewayId))
        {
            var match = _codexStatus.Gateways.FirstOrDefault(
                x => x.ProviderId.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return _codexStatus.Gateways[0];
    }

    private string BuildCodexPrimaryStatusLine()
    {
        if (_codexStatus is null) return "正在检测当前 Codex 配置…";
        var modeName = _codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway
            ? $"自定义网关 ({_codexStatus.Config.ActiveProviderId})"
            : "ChatGPT 官方账号";
        var modelPart = string.IsNullOrWhiteSpace(_codexStatus.Config.ActiveModel)
            ? string.Empty
            : $" · {_codexStatus.Config.ActiveModel}";
        return $"当前：{modeName}{modelPart}";
    }

    private string BuildCodexSecondaryDiagnosticLine()
    {
        if (_codexStatus is null) return "请稍候…";
        var desktopText = _codexStatus.IsDesktopRunning ? "桌面端运行中" : "桌面端未启动";
        if (_codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway)
        {
            var gw = _codexStatus.ActiveGatewayHealth;
            return gw is not null ? $"{desktopText} · {gw.StatusText}" : $"{desktopText} · 未找到网关定义";
        }

        return $"{desktopText} · 已彻底隔离网关配置";
    }

    private string BuildCodexAccountCardSubtitle()
    {
        if (_codexStatus is null) return "正在读取登录状态…";
        var quota = _codexStatus.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus.Account.SelectedAccountKey);
        if (quota is null) return _codexStatus.Account.StatusText;
        var who = !string.IsNullOrWhiteSpace(_codexStatus.Account.Email) ? _codexStatus.Account.Email : "已登录";
        return $"{who} · {quota.FormatDetailedSummary()}";
    }
}
