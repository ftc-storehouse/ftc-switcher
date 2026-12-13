using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal enum FlyoutSectionTab { Codex = 0, Antigravity = 1, MultiInstance = 2 }

internal sealed record ModeSwitchRequestEventArgs(CodexModeKind TargetMode, string? ProviderId);

internal sealed class SwitcherFlyoutForm : ModernFormBase
{
    private enum HoverZone
    {
        None, AccountManager, Refresh, TabCodex, TabAntigravity, TabMultiInstance,
        Card1, Card1Action, Card2, Card2Action, UsageRangePill, UsageStrip, CheckRow1, CheckRow2, FooterLeft, FooterRight
    }

    private FlyoutSectionTab _activeTab = FlyoutSectionTab.Codex;
    private SwitcherStatusReport? _codexStatus;
    private AntigravityStatusReport? _agStatus;
    private TokenUsageRangePreset _usageRange = TokenUsageRangePreset.Days30;
    private TokenUsageSummaryReport? _codexUsage, _agUsage;
    private IReadOnlyList<MultiInstanceRuntimeView> _instances = [];
    private string? _selectedGatewayId, _bannerFeedback;
    private bool _isBusy, _suppressAutoClose;
    private bool _codexAutoRestartChecked = true, _codexAutoFailoverChecked = true, _agAutoRestartChecked = true, _agAutoFailoverChecked = true;

    // Preserved private fields (inspected by automated layout & hit-test suite)
    private Rectangle _accountManagerRect, _refreshRect, _tabBarRect, _tabCodexRect, _tabAgRect, _tabMultiRect;
    private Rectangle _statusBoxRect, _card1Rect, _card1ActionRect, _card2Rect, _card2ActionRect;
    private Rectangle _usageStripRect, _usageDetailLinkRect, _check1Rect, _check2Rect, _footerLeftRect, _footerRightRect;
    private readonly (TokenUsageRangePreset Value, string Label, Rectangle Rect)[] _usageRangePills = new (TokenUsageRangePreset, string, Rectangle)[5];

    private HoverZone _hoverZone = HoverZone.None;
    private int _hoveredUsageRangeIndex = -1;

    public SwitcherFlyoutForm() : base(SwitcherPalette.Current())
    {
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DragHeaderHeight = 0;
        FallbackCornerRadius = 10;
        AllowEscapeClose = false;
        Size = new Size(436, 408);
    }

    public FlyoutSectionTab ActiveTab => _activeTab;

    public event EventHandler<AccountManagerPlatform>? AccountManagerRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler<FlyoutSectionTab>? ActiveTabChanged;
    public event EventHandler<(TokenUsageSourceFilter Source, TokenUsageRangePreset Range)>? TokenUsageRequested;
    public event EventHandler<TokenUsageRangePreset>? TokenUsageRangeChanged;

    public event EventHandler<ModeSwitchRequestEventArgs>? SwitchRequested;
    public event EventHandler<Rectangle>? AccountSwitchMenuRequested;
    public event EventHandler? BrowserLoginRequested;
    public event EventHandler? RestartDesktopRequested;
    public event EventHandler<bool>? AutoRestartChanged;
    public event EventHandler<bool>? AutoFailoverChanged;

    public event EventHandler<Rectangle>? AntigravityAccountMenuRequested;
    public event EventHandler? AntigravityAddAccountRequested;
    public event EventHandler? AntigravityAuthorizeRequested;
    public event EventHandler<string>? SavedAntigravitySwitchRequested;
    public event EventHandler? AntigravityRestartRequested;
    public event EventHandler<bool>? AntigravityAutoRestartChanged;
    public event EventHandler<bool>? AntigravityAutoFailoverChanged;
    public event EventHandler? GeminiRelayRequested;

    public event EventHandler? QuickMultiOpenAntigravityRequested;
    public event EventHandler<Rectangle>? MultiOpenAntigravityMenuRequested;
    public event EventHandler? QuickMultiOpenCodexRequested;
    public event EventHandler<Rectangle>? MultiOpenCodexMenuRequested;
    public event EventHandler? OpenMultiInstanceManagerRequested;
    public event EventHandler? AddCustomMultiInstanceRequested;

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SuppressAutoClose { get => _suppressAutoClose; set => _suppressAutoClose = value; }

    private int Dpi => DeviceDpi > 0 ? DeviceDpi : 96;
    private Font F(double px, bool bold = false) => UiPaintCache.PixelFont(px, bold, Dpi);

    public void SelectTab(FlyoutSectionTab tab, bool notify = false)
    {
        if (_activeTab == tab) return;
        _activeTab = tab;
        _bannerFeedback = null;
        _hoverZone = HoverZone.None;
        _hoveredUsageRangeIndex = -1;
        ApplyDpiLayout();
        Invalidate();
        if (notify) ActiveTabChanged?.Invoke(this, tab);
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
        if (antigravityStatus is not null) _agStatus = antigravityStatus;
        if (instances is not null) _instances = instances;
        _usageRange = settings.TokenUsageRange;
        _codexUsage = codexUsage ?? (_codexUsage?.Range == _usageRange ? _codexUsage : null);
        _agUsage = agUsage ?? (_agUsage?.Range == _usageRange ? _agUsage : null);
        Palette = palette;
        _isBusy = isBusy;
        _codexAutoRestartChecked = settings.AutoRestartDesktop;
        _codexAutoFailoverChecked = settings.AutoFailoverOnQuotaZero;
        _agAutoRestartChecked = settings.AutoRestartAntigravity;
        _agAutoFailoverChecked = settings.AutoFailoverAntigravityOnQuotaZero;
        if (feedbackMessage is not null) _bannerFeedback = feedbackMessage;

        if (codexStatus is not null)
        {
            if (codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(codexStatus.Config.ActiveProviderId))
                _selectedGatewayId = codexStatus.Config.ActiveProviderId;
            else if (string.IsNullOrWhiteSpace(_selectedGatewayId) || !codexStatus.Config.CustomProviders.Any(p => p.Id.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase)))
                _selectedGatewayId = SwitchCoordinator.SelectDefaultGatewayId(codexStatus.Config, settings);
        }

        BackColor = palette.Surface;
        if (IsHandleCreated) DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
        ApplyDpiLayout();
        Invalidate();
    }

    public void ShowAnchored(Rectangle anchor)
    {
        _bannerFeedback = null;
        _hoverZone = HoverZone.None;
        _hoveredUsageRangeIndex = -1;
        ApplyDpiLayout();
        var screen = Screen.FromRectangle(anchor).WorkingArea;
        var x = anchor.Right - Width < screen.Left + 8 ? anchor.Left : anchor.Right - Width;
        x = Math.Clamp(x, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - Width - 8));
        var gap = ScalePx(6);
        var y = anchor.Bottom + gap + Height > screen.Bottom - 8 ? anchor.Top - Height - gap : anchor.Bottom + gap;
        y = Math.Clamp(y, screen.Top + 8, Math.Max(screen.Top + 8, screen.Bottom - Height - 8));
        Location = new Point(x, y);
        if (!Visible) Show();
        Activate();
        Focus();
    }

    public void ShowNearCursor()
    {
        var c = Cursor.Position;
        ShowAnchored(new Rectangle(c.X - 12, c.Y - 12, 24, 24));
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_suppressAutoClose && Visible) Hide();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); ApplyDpiLayout(); Invalidate(); }

    private void ApplyDpiLayout()
    {
        int w = ScalePx(436), pad = ScalePx(18), gap = ScalePx(11), y = pad;
        _refreshRect = new Rectangle(w - pad - ScalePx(76), y + ScalePx(1), ScalePx(76), ScalePx(28));
        _accountManagerRect = new Rectangle(_refreshRect.Left - ScalePx(82), y + ScalePx(1), ScalePx(76), ScalePx(28));
        y += ScalePx(40);

        _tabBarRect = new Rectangle(pad, y, w - 2 * pad, ScalePx(36));
        int inner = ScalePx(4), tabW = (_tabBarRect.Width - 2 * inner) / 3, tabH = _tabBarRect.Height - 2 * inner;
        _tabCodexRect = new Rectangle(_tabBarRect.Left + inner, _tabBarRect.Top + inner, tabW, tabH);
        _tabAgRect = new Rectangle(_tabCodexRect.Right, _tabBarRect.Top + inner, tabW, tabH);
        _tabMultiRect = new Rectangle(_tabAgRect.Right, _tabBarRect.Top + inner, _tabBarRect.Right - inner - _tabAgRect.Right, tabH);
        y += ScalePx(46);

        _statusBoxRect = new Rectangle(pad, y, w - 2 * pad, ScalePx(58));
        y += ScalePx(58) + gap;

        int cardH = ScalePx(78);
        _card1Rect = new Rectangle(pad, y, w - 2 * pad, cardH);
        _card1ActionRect = new Rectangle(_card1Rect.Right - ScalePx(98), _card1Rect.Top + ScalePx(11), ScalePx(86), ScalePx(26));
        y += cardH + gap;

        _card2Rect = new Rectangle(pad, y, w - 2 * pad, cardH);
        var showC2Act = _activeTab == FlyoutSectionTab.MultiInstance || (_activeTab == FlyoutSectionTab.Codex && (_codexStatus?.Config.CustomProviders.Count ?? 0) > 1);
        _card2ActionRect = showC2Act ? new Rectangle(_card2Rect.Right - ScalePx(98), _card2Rect.Top + ScalePx(11), ScalePx(86), ScalePx(26)) : Rectangle.Empty;
        y += cardH + gap;

        if (_activeTab == FlyoutSectionTab.MultiInstance)
        {
            _usageStripRect = _usageDetailLinkRect = _check1Rect = _check2Rect = Rectangle.Empty;
            Array.Clear(_usageRangePills);
            y += ScalePx(2);
        }
        else
        {
            var stripH = ScalePx(58);
            _usageStripRect = new Rectangle(pad, y, w - 2 * pad, stripH);
            LayoutUsageStripRangePills();
            y += stripH + ScalePx(9);
            int chH = ScalePx(28);
            _check1Rect = new Rectangle(pad, y, w - 2 * pad, chH); y += chH + ScalePx(4);
            _check2Rect = new Rectangle(pad, y, w - 2 * pad, chH); y += chH + ScalePx(10);
        }

        int btnGap = ScalePx(10), halfW = (w - 2 * pad - btnGap) / 2, btnH = ScalePx(36);
        _footerLeftRect = new Rectangle(pad, y, halfW, btnH);
        _footerRightRect = new Rectangle(pad + halfW + btnGap, y, w - 2 * pad - halfW - btnGap, btnH);
        y += btnH + pad;

        if (Width != w || Height != y) Size = new Size(w, y);
    }

    private void LayoutUsageStripRangePills()
    {
        var defs = new (TokenUsageRangePreset V, string L, int W)[]
        {
            (TokenUsageRangePreset.Today, "今天", 38), (TokenUsageRangePreset.Days7, "7天", 34),
            (TokenUsageRangePreset.Days30, "30天", 40), (TokenUsageRangePreset.Month, "本月", 38),
            (TokenUsageRangePreset.All, "全部", 38)
        };
        int px = _usageStripRect.Left + ScalePx(13), py = _usageStripRect.Top + ScalePx(6), ph = ScalePx(21), gap = ScalePx(4);
        for (var i = 0; i < defs.Length; i++)
        {
            var pw = ScalePx(defs[i].W);
            _usageRangePills[i] = (defs[i].V, defs[i].L, new Rectangle(px, py, pw, ph));
            px += pw + gap;
        }
        var dw = ScalePx(72);
        _usageDetailLinkRect = new Rectangle(_usageStripRect.Right - dw - ScalePx(10), py, dw, ph);
    }

    private Rectangle ZoneBounds(HoverZone z) => z switch
    {
        HoverZone.AccountManager => _accountManagerRect,
        HoverZone.Refresh => _refreshRect,
        HoverZone.TabCodex or HoverZone.TabAntigravity or HoverZone.TabMultiInstance => _tabBarRect,
        HoverZone.Card1 or HoverZone.Card1Action => _card1Rect,
        HoverZone.Card2 or HoverZone.Card2Action => _card2Rect,
        HoverZone.UsageRangePill or HoverZone.UsageStrip => _usageStripRect,
        HoverZone.CheckRow1 => _check1Rect,
        HoverZone.CheckRow2 => _check2Rect,
        HoverZone.FooterLeft => _footerLeftRect,
        HoverZone.FooterRight => _footerRightRect,
        _ => Rectangle.Empty
    };

    private void InvalidateZone(HoverZone z)
    {
        var r = ZoneBounds(z);
        if (!r.IsEmpty) Invalidate(Rectangle.Inflate(r, 4, 4));
    }

    private HoverZone HitTestZone(Point pt)
    {
        if (_tabCodexRect.Contains(pt)) return HoverZone.TabCodex;
        if (_tabAgRect.Contains(pt)) return HoverZone.TabAntigravity;
        if (_tabMultiRect.Contains(pt)) return HoverZone.TabMultiInstance;
        if (_isBusy) return HoverZone.None;
        if (_accountManagerRect.Contains(pt)) return HoverZone.AccountManager;
        if (_refreshRect.Contains(pt)) return HoverZone.Refresh;
        if (_card1ActionRect.Contains(pt)) return HoverZone.Card1Action;
        if (_card1Rect.Contains(pt)) return HoverZone.Card1;
        if (!_card2ActionRect.IsEmpty && _card2ActionRect.Contains(pt)) return HoverZone.Card2Action;
        if (_card2Rect.Contains(pt)) return _activeTab == FlyoutSectionTab.Codex && GetSelectedGateway() is null ? HoverZone.None : HoverZone.Card2;
        if (!_usageStripRect.IsEmpty && _usageStripRect.Contains(pt)) return HitTestUsageRangePill(pt) >= 0 ? HoverZone.UsageRangePill : HoverZone.UsageStrip;
        if (!_check1Rect.IsEmpty && _check1Rect.Contains(pt)) return HoverZone.CheckRow1;
        if (!_check2Rect.IsEmpty && _check2Rect.Contains(pt)) return HoverZone.CheckRow2;
        if (_footerLeftRect.Contains(pt)) return HoverZone.FooterLeft;
        if (_footerRightRect.Contains(pt)) return HoverZone.FooterRight;
        return HoverZone.None;
    }

    private int HitTestUsageRangePill(Point pt)
    {
        if (_usageStripRect.IsEmpty) return -1;
        for (var i = 0; i < _usageRangePills.Length; i++)
            if (!_usageRangePills[i].Rect.IsEmpty && _usageRangePills[i].Rect.Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var next = HitTestZone(e.Location);
        var nextIdx = next == HoverZone.UsageRangePill ? HitTestUsageRangePill(e.Location) : -1;
        if (next == _hoverZone && nextIdx == _hoveredUsageRangeIndex) return;
        var prev = _hoverZone;
        _hoverZone = next;
        _hoveredUsageRangeIndex = nextIdx;
        Cursor = next != HoverZone.None ? Cursors.Hand : Cursors.Default;
        InvalidateZone(prev);
        InvalidateZone(next);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverZone == HoverZone.None && _hoveredUsageRangeIndex == -1) return;
        var prev = _hoverZone;
        _hoverZone = HoverZone.None;
        _hoveredUsageRangeIndex = -1;
        Cursor = Cursors.Default;
        InvalidateZone(prev);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var z = HitTestZone(e.Location);
        if (z == HoverZone.TabCodex) { SelectTab(FlyoutSectionTab.Codex, true); return; }
        if (z == HoverZone.TabAntigravity) { SelectTab(FlyoutSectionTab.Antigravity, true); return; }
        if (z == HoverZone.TabMultiInstance) { SelectTab(FlyoutSectionTab.MultiInstance, true); return; }
        if (_isBusy) return;

        if (z == HoverZone.UsageRangePill)
        {
            var idx = HitTestUsageRangePill(e.Location);
            if (idx >= 0 && _usageRangePills[idx].Value != _usageRange)
            {
                _usageRange = _usageRangePills[idx].Value;
                Invalidate(_usageStripRect);
                TokenUsageRangeChanged?.Invoke(this, _usageRange);
            }
            return;
        }
        if (z == HoverZone.AccountManager) { AccountManagerRequested?.Invoke(this, _activeTab == FlyoutSectionTab.Codex ? AccountManagerPlatform.Codex : AccountManagerPlatform.Antigravity); return; }
        if (z == HoverZone.Refresh) { RefreshRequested?.Invoke(this, EventArgs.Empty); return; }

        if (_activeTab == FlyoutSectionTab.Codex) HandleCodexClick(z);
        else if (_activeTab == FlyoutSectionTab.Antigravity) HandleAgClick(z);
        else HandleMultiClick(z);
    }

    private void HandleCodexClick(HoverZone z)
    {
        switch (z)
        {
            case HoverZone.Card1Action: AccountSwitchMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect)); break;
            case HoverZone.Card1: SwitchRequested?.Invoke(this, new(CodexModeKind.ChatGptAccount, null)); break;
            case HoverZone.Card2Action:
                if (_codexStatus is { Config.CustomProviders.Count: > 1 } st)
                {
                    var idx = st.Config.CustomProviders.Select((p, i) => (p, i)).FirstOrDefault(x => x.p.Id.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase)).i;
                    _selectedGatewayId = st.Config.CustomProviders[(idx + 1) % st.Config.CustomProviders.Count].Id;
                    Invalidate(_card2Rect);
                }
                break;
            case HoverZone.Card2: SwitchRequested?.Invoke(this, new(CodexModeKind.CustomGateway, _selectedGatewayId)); break;
            case HoverZone.UsageStrip: TokenUsageRequested?.Invoke(this, (TokenUsageSourceFilter.Codex, _usageRange)); break;
            case HoverZone.CheckRow1: _codexAutoRestartChecked = !_codexAutoRestartChecked; AutoRestartChanged?.Invoke(this, _codexAutoRestartChecked); Invalidate(_check1Rect); break;
            case HoverZone.CheckRow2: _codexAutoFailoverChecked = !_codexAutoFailoverChecked; AutoFailoverChanged?.Invoke(this, _codexAutoFailoverChecked); Invalidate(_check2Rect); break;
            case HoverZone.FooterLeft: BrowserLoginRequested?.Invoke(this, EventArgs.Empty); break;
            case HoverZone.FooterRight: RestartDesktopRequested?.Invoke(this, EventArgs.Empty); break;
        }
    }

    private void HandleAgClick(HoverZone z)
    {
        switch (z)
        {
            case HoverZone.Card1Action: AntigravityAccountMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect)); break;
            case HoverZone.Card1:
                if (_agStatus is { CanSwitchToSavedAccount: true, ActiveAccount: { } saved }) SavedAntigravitySwitchRequested?.Invoke(this, saved.AccountKey);
                else if (_agStatus is not { HasUsableLocalCredential: true } and not { HasSavedRefreshToken: true }) AntigravityAuthorizeRequested?.Invoke(this, EventArgs.Empty);
                else AntigravityAccountMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect));
                break;
            case HoverZone.Card2: GeminiRelayRequested?.Invoke(this, EventArgs.Empty); break;
            case HoverZone.UsageStrip: TokenUsageRequested?.Invoke(this, (TokenUsageSourceFilter.Antigravity, _usageRange)); break;
            case HoverZone.CheckRow1: _agAutoRestartChecked = !_agAutoRestartChecked; AntigravityAutoRestartChanged?.Invoke(this, _agAutoRestartChecked); Invalidate(_check1Rect); break;
            case HoverZone.CheckRow2: _agAutoFailoverChecked = !_agAutoFailoverChecked; AntigravityAutoFailoverChanged?.Invoke(this, _agAutoFailoverChecked); Invalidate(_check2Rect); break;
            case HoverZone.FooterLeft: AntigravityAddAccountRequested?.Invoke(this, EventArgs.Empty); break;
            case HoverZone.FooterRight: AntigravityRestartRequested?.Invoke(this, EventArgs.Empty); break;
        }
    }

    private void HandleMultiClick(HoverZone z)
    {
        switch (z)
        {
            case HoverZone.Card1Action: MultiOpenAntigravityMenuRequested?.Invoke(this, RectangleToScreen(_card1ActionRect)); break;
            case HoverZone.Card1: QuickMultiOpenAntigravityRequested?.Invoke(this, EventArgs.Empty); break;
            case HoverZone.Card2Action: MultiOpenCodexMenuRequested?.Invoke(this, RectangleToScreen(_card2ActionRect)); break;
            case HoverZone.Card2: QuickMultiOpenCodexRequested?.Invoke(this, EventArgs.Empty); break;
            case HoverZone.FooterLeft: OpenMultiInstanceManagerRequested?.Invoke(this, EventArgs.Empty); break;
            case HoverZone.FooterRight: AddCustomMultiInstanceRequested?.Invoke(this, EventArgs.Empty); break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.FillRectangle(UiPaintCache.Brush(Palette.Surface), clip);
        if (!DwmRoundedApplied)
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), Color.Transparent, Palette.Border, ScalePx(10), Math.Max(1f, Dpi / 96f));

        var pad = ScalePx(18);
        var headerAccent = _activeTab switch { FlyoutSectionTab.Codex => Palette.AccentAccount, FlyoutSectionTab.Antigravity => Palette.AccentAntigravity, _ => Palette.AccentGateway };
        if (clip.Top < _tabBarRect.Top)
        {
            var title = _activeTab switch { FlyoutSectionTab.Codex => "FTC Switcher · Codex", FlyoutSectionTab.Antigravity => "FTC Switcher · 反重力", _ => "FTC Switcher · 应用多开" };
            UiPaintCache.DrawRounded(g, new Rectangle(pad, pad + ScalePx(6), ScalePx(4), ScalePx(18)), headerAccent, Color.Transparent, ScalePx(2));
            UiTypography.DrawCrispText(g, title, F(15.5, true), new Rectangle(pad + ScalePx(10), pad, _accountManagerRect.Left - pad - ScalePx(16), ScalePx(30)),
                Palette.TextPrimary, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            DrawPillButton(g, _accountManagerRect, "账号管理", F(12, true), _hoverZone == HoverZone.AccountManager, accentOutline: true);
            DrawPillButton(g, _refreshRect, _isBusy ? "处理中…" : "刷新状态", F(12), _hoverZone == HoverZone.Refresh, accentOutline: false);
        }

        if (clip.IntersectsWith(_tabBarRect)) DrawSegmentedTabBar(g);

        if (_activeTab == FlyoutSectionTab.Codex) PaintCodexSection(g, clip);
        else if (_activeTab == FlyoutSectionTab.Antigravity) PaintAntigravitySection(g, clip);
        else PaintMultiInstanceSection(g, clip);
    }

    private void DrawSegmentedTabBar(Graphics g)
    {
        var track = Palette.GetTrackBackground();
        UiPaintCache.DrawRounded(g, _tabBarRect, track, Palette.Border, ScalePx(10), Math.Max(1f, Dpi / 96f));
        var running = _instances.Count(i => i.IsRunning);
        DrawTabPill(g, _tabCodexRect, "Codex", _activeTab == FlyoutSectionTab.Codex, _hoverZone == HoverZone.TabCodex, Palette.AccentAccount, _codexStatus?.IsCurrentModeHealthy ?? true, track);
        DrawTabPill(g, _tabAgRect, "反重力", _activeTab == FlyoutSectionTab.Antigravity, _hoverZone == HoverZone.TabAntigravity, Palette.AccentAntigravity, _agStatus?.IsHealthy ?? false, track);
        DrawTabPill(g, _tabMultiRect, running > 0 ? $"应用多开 ({running})" : "应用多开", _activeTab == FlyoutSectionTab.MultiInstance, _hoverZone == HoverZone.TabMultiInstance, Palette.AccentGateway, running > 0, track);
    }

    private void DrawTabPill(Graphics g, Rectangle rect, string label, bool active, bool hovered, Color accent, bool healthy, Color trackBg)
    {
        var bg = active ? accent : (hovered ? Palette.CardHover : trackBg);
        if (active || hovered) UiPaintCache.DrawRounded(g, rect, bg, Color.Transparent, ScalePx(7));
        var font = F(12, active);
        var dotSz = ScalePx(6);
        var textSz = TextRenderer.MeasureText(label, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        var sx = rect.Left + Math.Max(ScalePx(6), (rect.Width - (dotSz + ScalePx(6) + textSz.Width)) / 2);
        g.FillEllipse(UiPaintCache.Brush(active ? Color.White : (healthy ? accent : Palette.WarningDot)), sx, rect.Top + (rect.Height - dotSz) / 2, dotSz, dotSz);
        var tb = new Rectangle(sx + dotSz + ScalePx(6), rect.Top, Math.Max(10, rect.Right - (sx + dotSz + ScalePx(6)) - ScalePx(2)), rect.Height);
        UiTypography.DrawCrispText(g, label, font, tb, active ? Color.White : Palette.TextSecondary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintStatusBox(Graphics g, string line1, string line2, bool healthy)
    {
        UiPaintCache.DrawRounded(g, _statusBoxRect, Palette.CardBackground, Palette.Border, ScalePx(10), Math.Max(1f, Dpi / 96f));
        var dot = healthy ? Palette.HealthyDot : Palette.WarningDot;
        UiPaintCache.DrawRounded(g, new Rectangle(_statusBoxRect.Left + ScalePx(5), _statusBoxRect.Top + ScalePx(10), ScalePx(3), _statusBoxRect.Height - ScalePx(20)), dot, Color.Transparent, ScalePx(2));
        int dSz = ScalePx(8), dx = _statusBoxRect.Left + ScalePx(17), dy = _statusBoxRect.Top + ScalePx(14), halo = ScalePx(3);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(44, dot)), dx - halo, dy - halo, dSz + halo * 2, dSz + halo * 2);
        g.FillEllipse(UiPaintCache.Brush(dot), dx, dy, dSz, dSz);
        UiTypography.DrawCrispText(g, line1, F(13.5, true), new Rectangle(_statusBoxRect.Left + ScalePx(33), _statusBoxRect.Top + ScalePx(7), _statusBoxRect.Width - ScalePx(44), ScalePx(23)),
            Palette.TextPrimary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, line2, F(12), new Rectangle(_statusBoxRect.Left + ScalePx(17), _statusBoxRect.Top + ScalePx(32), _statusBoxRect.Width - ScalePx(28), ScalePx(20)),
            _bannerFeedback is not null ? Palette.AccentGateway : Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintCodexSection(Graphics g, Rectangle clip)
    {
        if (clip.IntersectsWith(_statusBoxRect))
            PaintStatusBox(g, BuildCodexPrimaryStatusLine(), _bannerFeedback ?? BuildCodexSecondaryDiagnosticLine(), _codexStatus?.IsCurrentModeHealthy ?? false);

        if (clip.IntersectsWith(_card1Rect))
        {
            var accActive = _codexStatus?.Config.ActiveMode == CodexModeKind.ChatGptAccount;
            var pct = (_codexStatus?.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus?.Account.SelectedAccountKey))?.EffectiveFiveHourRemainingPercent;
            DrawModeCard(g, _card1Rect, "ChatGPT 登录账号", BuildCodexAccountCardSubtitle(), accActive ? "当前使用" : "点击切换",
                accActive, _hoverZone == HoverZone.Card1, Palette.AccentAccount, _card1ActionRect.Width + ScalePx(8), pct);
            DrawPillButton(g, _card1ActionRect, "切换账号 ▾", F(12), _hoverZone == HoverZone.Card1Action, false);
        }

        if (clip.IntersectsWith(_card2Rect))
        {
            var gw = GetSelectedGateway();
            var gwActive = _codexStatus?.Config.ActiveMode == CodexModeKind.CustomGateway && (_selectedGatewayId is null || string.Equals(_codexStatus.Config.ActiveProviderId, _selectedGatewayId, StringComparison.OrdinalIgnoreCase));
            DrawModeCard(g, _card2Rect,
                gw is not null ? $"自定义网关 · {gw.DisplayName} ({gw.ProviderId})" : "自定义 API 网关 (未配置)",
                gw is not null ? $"{gw.BaseUrl ?? "默认地址"} · {gw.StatusText}" : "请在 ~/.codex/config.toml 中配置 [model_providers.<id>]",
                gwActive ? "当前使用" : (gw is not null ? "点击切换" : "不可用"),
                gwActive, _hoverZone == HoverZone.Card2, Palette.AccentGateway, _card2ActionRect.IsEmpty ? 0 : _card2ActionRect.Width + ScalePx(8));
            if (!_card2ActionRect.IsEmpty) DrawPillButton(g, _card2ActionRect, "换网关 ↻", F(12), _hoverZone == HoverZone.Card2Action, false);
        }

        if (clip.IntersectsWith(_usageStripRect)) PaintUsageSummaryStrip(g, _codexUsage, Palette.AccentAccount);
        if (clip.IntersectsWith(_check1Rect)) DrawCheckboxRow(g, _check1Rect, "切换后自动重启运行中的 Codex 桌面端", _codexAutoRestartChecked);
        if (clip.IntersectsWith(_check2Rect)) DrawCheckboxRow(g, _check2Rect, "5小时额度为 0 时自动切换可用账号或网关", _codexAutoFailoverChecked);

        var hiLogin = _codexStatus is { Account.HasVaultBackup: false, Account.IsLoggedIn: false } or { Account.IsExpired: true } or { Account.HasRefreshToken: false };
        if (clip.IntersectsWith(_footerLeftRect)) DrawPillButton(g, _footerLeftRect, "浏览器登录账号", F(12.5), _hoverZone == HoverZone.FooterLeft, hiLogin);
        if (clip.IntersectsWith(_footerRightRect)) DrawPillButton(g, _footerRightRect, _codexStatus?.IsDesktopRunning == true ? "重启 Codex 桌面端" : "启动 Codex 桌面端", F(12.5), _hoverZone == HoverZone.FooterRight, false);
    }

    private void PaintAntigravitySection(Graphics g, Rectangle clip)
    {
        var active = _agStatus?.ActiveAccount;
        var hint = _agStatus switch
        {
            { CanSwitchToSavedAccount: true } => "已保存授权凭据，点击账号卡片切换到本机客户端",
            { HasSavedRefreshToken: true } => "访问令牌待刷新，若来自 Cockpit Tools，请刷新后重新导入",
            _ => "点击待授权打开 Google OAuth 授权，完成后自动写入凭据"
        };

        if (clip.IntersectsWith(_statusBoxRect))
        {
            var l1 = active is null ? "反重力尚未导入账号" : $"所选账号：{active.Email}" + (string.IsNullOrWhiteSpace(active.SubscriptionTier) ? "" : $" · {active.SubscriptionTier}");
            var l2 = active is not null && _agStatus?.HasUsableLocalCredential != true ? hint
                : _agStatus?.IsDesktopRunning == true ? $"{_agStatus.ClientLabel} 运行中 · 共 {_agStatus.SavedAccounts.Count} 个已存账号"
                : $"{_agStatus?.ClientLabel ?? "反重力客户端"} 未启动 · 共 {_agStatus?.SavedAccounts.Count ?? 0} 个已存账号";
            PaintStatusBox(g, l1, _bannerFeedback ?? l2, _agStatus?.IsHealthy ?? false);
        }

        if (clip.IntersectsWith(_card1Rect))
        {
            var sub = active is null ? "点击下方「添加 / 导入账号」支持 Google OAuth 或 Token / JSON 批量导入"
                : _agStatus?.HasUsableLocalCredential != true ? hint
                : _agStatus.ActiveQuota is { } q ? $"{active.Email} · {q.FormatDetailedSummary()}" : $"{active.Email} · 已登录并同步本机凭据";
            DrawModeCard(g, _card1Rect, "Antigravity 登录账号", sub, _agStatus?.HasUsableLocalCredential == true ? "当前使用" : _agStatus?.SavedCredentialLabel ?? "待授权",
                _agStatus?.HasUsableLocalCredential == true, _hoverZone == HoverZone.Card1, Palette.AccentAntigravity, _card1ActionRect.Width + ScalePx(8),
                _agStatus?.ActiveQuota?.EffectiveFiveHourRemainingPercent);
            DrawPillButton(g, _card1ActionRect, "切换账号 ▾", F(12), _hoverZone == HoverZone.Card1Action, false);
        }

        if (clip.IntersectsWith(_card2Rect))
            DrawModeCard(g, _card2Rect, "Gemini 接力", "准备当前会话和项目变更，交给 Gemini 继续", "打开接力", false, _hoverZone == HoverZone.Card2, Palette.AccentGateway);

        if (clip.IntersectsWith(_usageStripRect)) PaintUsageSummaryStrip(g, _agUsage, Palette.AccentAntigravity);
        if (clip.IntersectsWith(_check1Rect)) DrawCheckboxRow(g, _check1Rect, "切换后自动重启运行中的反重力客户端（推荐）", _agAutoRestartChecked);
        if (clip.IntersectsWith(_check2Rect)) DrawCheckboxRow(g, _check2Rect, "额度 0% 自动切备用号，无号可切时唤起 Gemini 接力", _agAutoFailoverChecked);
        if (clip.IntersectsWith(_footerLeftRect)) DrawPillButton(g, _footerLeftRect, "添加 / 导入账号", F(12.5), _hoverZone == HoverZone.FooterLeft, active is null);
        if (clip.IntersectsWith(_footerRightRect)) DrawPillButton(g, _footerRightRect, _agStatus?.IsDesktopRunning == true ? "重启反重力客户端" : "启动反重力客户端", F(12.5), _hoverZone == HoverZone.FooterRight, false);
    }

    private void PaintMultiInstanceSection(Graphics g, Rectangle clip)
    {
        int running = _instances.Count(i => i.IsRunning), agRun = _instances.Count(i => i.IsRunning && i.Profile.AppKind == MultiInstanceAppKind.Antigravity), cxRun = _instances.Count(i => i.IsRunning && i.Profile.AppKind == MultiInstanceAppKind.Codex);
        if (clip.IntersectsWith(_statusBoxRect))
            PaintStatusBox(g, $"应用多开 · 运行中 {running} 个 / 已配置 {_instances.Count} 个独立实例", _bannerFeedback ?? "每个实例独立 user-data-dir 与隔离凭据，多账号并排运行互不串号", running > 0 || _instances.Count > 0);
        if (clip.IntersectsWith(_card1Rect))
        {
            DrawModeCard(g, _card1Rect, "多开反重力 (Antigravity)", agRun > 0 ? $"当前已多开 {agRun} 个独立窗口 · 独立 user-data 与 GEMINI_HOME" : "为不同 Google 账号创建独立反重力窗口，同时使用互不冲突",
                "立即多开", agRun > 0, _hoverZone == HoverZone.Card1, Palette.AccentAntigravity, _card1ActionRect.Width + ScalePx(8));
            DrawPillButton(g, _card1ActionRect, "选账号 ▾", F(12), _hoverZone == HoverZone.Card1Action, false);
        }
        if (clip.IntersectsWith(_card2Rect))
        {
            DrawModeCard(g, _card2Rect, "多开 Codex 桌面端", cxRun > 0 ? $"当前已多开 {cxRun} 个独立窗口 · 独立 CODEX_HOME 隔离" : "支持账号模式与 API 网关模式独立窗口同时并行运行",
                "立即多开", cxRun > 0, _hoverZone == HoverZone.Card2, Palette.AccentAccount, _card2ActionRect.Width + ScalePx(8));
            DrawPillButton(g, _card2ActionRect, "选账号 ▾", F(12), _hoverZone == HoverZone.Card2Action, false);
        }
        if (clip.IntersectsWith(_footerLeftRect)) DrawPillButton(g, _footerLeftRect, "管理全部多开实例…", F(12.5), _hoverZone == HoverZone.FooterLeft, false);
        if (clip.IntersectsWith(_footerRightRect)) DrawPillButton(g, _footerRightRect, "添加自定义应用 (.exe)", F(12.5), _hoverZone == HoverZone.FooterRight, false);
    }

    private void DrawModeCard(Graphics g, Rectangle rect, string title, string subtitle, string badge, bool active, bool hovered, Color accent, int reserveRight = 0, double? quotaPct = null)
    {
        var bg = active ? Palette.GetActiveCardBackground(accent) : hovered ? Palette.CardHover : Palette.CardBackground;
        var stroke = active ? accent : hovered ? SwitcherPalette.BlendColor(Palette.Border, accent, 0.55) : Palette.Border;
        UiPaintCache.DrawRounded(g, rect, bg, stroke, ScalePx(10), (active ? 1.5f : 1f) * Math.Max(1f, Dpi / 96f));

        var bRect = new Rectangle(rect.Right - ScalePx(12) - ScalePx(68) - reserveRight, rect.Top + ScalePx(11), ScalePx(68), ScalePx(26));
        var bBg = active ? accent : Palette.Surface;
        UiPaintCache.DrawRounded(g, bRect, bBg, active ? Color.Transparent : Palette.Border, ScalePx(7));
        UiTypography.DrawCrispText(g, badge, F(12, active), bRect, active ? Color.White : Palette.TextSecondary, bBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        UiTypography.DrawCrispText(g, title, F(13.5, true), new Rectangle(rect.Left + ScalePx(14), rect.Top + ScalePx(11), Math.Max(40, bRect.Left - rect.Left - ScalePx(20)), ScalePx(26)),
            Palette.TextPrimary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, subtitle, F(12), new Rectangle(rect.Left + ScalePx(14), rect.Top + ScalePx(42), rect.Width - ScalePx(28), ScalePx(22)),
            Palette.TextSecondary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (quotaPct.HasValue)
        {
            var pct = Math.Clamp(quotaPct.Value, 0, 100);
            var barH = Math.Max(3, ScalePx(3));
            var bar = new Rectangle(rect.Left + ScalePx(14), rect.Bottom - ScalePx(8), rect.Width - ScalePx(28), barH);
            UiPaintCache.DrawRounded(g, bar, Palette.IsDark ? Color.FromArgb(45, 52, 68) : Color.FromArgb(226, 232, 240), Color.Transparent, barH / 2);
            var fillW = (int)Math.Round(bar.Width * pct / 100.0);
            if (fillW > 0)
            {
                var c = pct <= 10 ? Color.FromArgb(239, 68, 68) : pct < 30 ? Palette.WarningDot : accent;
                UiPaintCache.DrawRounded(g, new Rectangle(bar.Left, bar.Top, Math.Max(barH, fillW), barH), c, Color.Transparent, barH / 2);
            }
        }
    }

    private void PaintUsageSummaryStrip(Graphics g, TokenUsageSummaryReport? report, Color accent)
    {
        if (_usageStripRect.IsEmpty) return;
        var cardHover = _hoverZone == HoverZone.UsageStrip;
        var bg = cardHover ? Palette.CardHover : Palette.CardBackground;
        UiPaintCache.DrawRounded(g, _usageStripRect, bg, cardHover || _hoverZone == HoverZone.UsageRangePill ? SwitcherPalette.BlendColor(Palette.Border, accent, 0.55) : Palette.Border, ScalePx(9));
        UiPaintCache.DrawRounded(g, new Rectangle(_usageStripRect.Left + ScalePx(5), _usageStripRect.Top + ScalePx(8), ScalePx(3), _usageStripRect.Height - ScalePx(16)), accent, Color.Transparent, ScalePx(2));

        for (var i = 0; i < _usageRangePills.Length; i++)
        {
            var p = _usageRangePills[i];
            if (p.Rect.IsEmpty) continue;
            var active = p.Value == _usageRange;
            var hover = _hoverZone == HoverZone.UsageRangePill && _hoveredUsageRangeIndex == i;
            var pBg = active ? accent : hover ? SwitcherPalette.BlendColor(bg, accent, 0.16) : Palette.GetTrackBackground();
            UiPaintCache.DrawRounded(g, p.Rect, pBg, active ? Color.Transparent : (hover ? SwitcherPalette.BlendColor(Palette.Border, accent, 0.5) : Color.FromArgb(90, Palette.Border)), ScalePx(6));
            UiTypography.DrawCrispText(g, p.Label, F(10.5, active), p.Rect, active ? Color.White : hover ? Palette.TextPrimary : Palette.TextSecondary, pBg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        UiTypography.DrawCrispText(g, "趋势详情 ▸", F(12, true), _usageDetailLinkRect, accent, bg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var matched = report?.Range == _usageRange ? report : null;
        int by = _usageStripRect.Top + ScalePx(31), bh = Math.Max(ScalePx(20), _usageStripRect.Bottom - by - ScalePx(5)), sparkW = 0;
        if (matched is { Series.Count: > 0 } && matched.Totals.TotalTokens > 0)
        {
            sparkW = ScalePx(76);
            var sr = new Rectangle(_usageStripRect.Right - sparkW - ScalePx(10), by + ScalePx(2), sparkW, Math.Max(ScalePx(12), bh - ScalePx(5)));
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(Palette.IsDark ? 55 : 42, Palette.Border)), sr.Left, sr.Bottom, sr.Right, sr.Bottom);
            var maxTok = matched.Series.Max(s => s.Tokens.TotalTokens);
            if (maxTok > 0)
            {
                var step = (float)sr.Width / matched.Series.Count;
                var bw = Math.Max(1.4f, Math.Min(ScalePx(7), step - 0.8f));
                var br = UiPaintCache.Brush(Color.FromArgb(Palette.IsDark ? 185 : 155, accent));
                for (var i = 0; i < matched.Series.Count; i++)
                {
                    var v = matched.Series[i].Tokens.TotalTokens;
                    if (v == 0) continue;
                    var barH = Math.Max(2f, (float)((double)v / maxTok * (sr.Height - 1)));
                    g.FillRectangle(br, sr.Left + i * step + Math.Max(0f, (step - bw) / 2f), sr.Bottom - barH, bw, barH);
                }
            }
        }

        var rl = TokenUsageService.FormatRangeLabel(_usageRange);
        var text = matched is null ? $"{rl} Token：正在统计…"
            : matched.Totals.TotalTokens == 0 ? $"{rl} Token：0 · 暂无记录"
            : matched.Totals.CacheHitRatePercent is { } hit ? $"{rl} Token：{TokenUsageService.FormatCompactTokens(matched.Totals.TotalTokens, 1)} · 命中 {hit:F0}% · {matched.TotalTurns}轮"
            : $"{rl} Token：{TokenUsageService.FormatCompactTokens(matched.Totals.TotalTokens, 1)} · {matched.TotalTurns} 轮";
        var rightLim = _usageStripRect.Right - ScalePx(10) - (sparkW > 0 ? sparkW + ScalePx(10) : 0);
        UiTypography.DrawCrispText(g, text, F(12), new Rectangle(_usageStripRect.Left + ScalePx(13), by, Math.Max(60, rightLim - (_usageStripRect.Left + ScalePx(13))), bh),
            Palette.TextPrimary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawCheckboxRow(Graphics g, Rectangle rect, string text, bool isChecked)
    {
        var sz = ScalePx(17);
        var box = new Rectangle(rect.Left + ScalePx(2), rect.Top + (rect.Height - sz) / 2, sz, sz);
        UiPaintCache.DrawRounded(g, box, isChecked ? Palette.AccentGateway : Palette.CardBackground, isChecked ? Color.Transparent : Palette.Border, ScalePx(5), Math.Max(1f, Dpi / 96f));
        if (isChecked) UiIcons.Check(g, box, Color.White);
        UiTypography.DrawCrispText(g, text, F(12.5), new Rectangle(box.Right + ScalePx(9), rect.Top, rect.Width - sz - ScalePx(13), rect.Height),
            Palette.TextPrimary, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawPillButton(Graphics g, Rectangle rect, string text, Font font, bool hovered, bool accentOutline)
    {
        var bg = accentOutline ? (hovered ? SwitcherPalette.BlendColor(Palette.CardHover, Palette.AccentAntigravity, 0.16) : Palette.GetSoftTint(Palette.AccentAntigravity))
            : (hovered ? Palette.CardHover : Palette.CardBackground);
        var border = accentOutline ? Palette.AccentAntigravity : (hovered ? SwitcherPalette.BlendColor(Palette.Border, Palette.TextSecondary, 0.35) : Palette.Border);
        UiPaintCache.DrawRounded(g, rect, bg, border, ScalePx(8), Math.Max(1f, Dpi / 96f));
        UiTypography.DrawCrispText(g, text, accentOutline ? F(12, true) : font, rect, accentOutline ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private GatewayHealthSummary? GetSelectedGateway() => _codexStatus is null || _codexStatus.Gateways.Count == 0 ? null
        : _codexStatus.Gateways.FirstOrDefault(x => x.ProviderId.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase)) ?? _codexStatus.Gateways[0];

    private string BuildCodexPrimaryStatusLine()
    {
        if (_codexStatus is null) return "正在检测当前 Codex 配置…";
        var mode = _codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway ? $"自定义网关 ({_codexStatus.Config.ActiveProviderId})" : "ChatGPT 官方账号";
        return $"当前：{mode}" + (string.IsNullOrWhiteSpace(_codexStatus.Config.ActiveModel) ? "" : $" · {_codexStatus.Config.ActiveModel}");
    }

    private string BuildCodexSecondaryDiagnosticLine()
    {
        if (_codexStatus is null) return "请稍候…";
        var dt = _codexStatus.IsDesktopRunning ? "桌面端运行中" : "桌面端未启动";
        return _codexStatus.Config.ActiveMode == CodexModeKind.CustomGateway
            ? (_codexStatus.ActiveGatewayHealth is { } gw ? $"{dt} · {gw.StatusText}" : $"{dt} · 未找到网关定义")
            : $"{dt} · 已彻底隔离网关配置";
    }

    private string BuildCodexAccountCardSubtitle()
    {
        if (_codexStatus is null) return "正在读取登录状态…";
        var q = _codexStatus.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus.Account.SelectedAccountKey);
        if (q is null) return _codexStatus.Account.StatusText;
        return $"{(!string.IsNullOrWhiteSpace(_codexStatus.Account.Email) ? _codexStatus.Account.Email : "已登录")} · {q.FormatDetailedSummary()}";
    }
}
