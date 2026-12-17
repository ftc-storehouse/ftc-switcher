using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal enum FlyoutSectionTab { Codex = 0, Antigravity = 1, MultiInstance = 2 }

internal sealed record ModeSwitchRequestEventArgs(CodexModeKind TargetMode, string? ProviderId);

internal sealed class SwitcherFlyoutForm : ModernFormBase
{
    private enum HoverZone
    {
        None, CloudSync, StyleStudio, MobileRemote, AccountManager, Refresh,
        TabCodex, TabAntigravity, TabMultiInstance,
        Card1, Card1Action, Card2, Card2Action,
        UsageRangePill, UsageStrip, CheckRow1, CheckRow2, FooterLeft, FooterRight
    }

    private readonly ToolTip _toolTip = new() { InitialDelay = 280, ReshowDelay = 120, AutoPopDelay = 4000 };

    private FlyoutSectionTab _activeTab = FlyoutSectionTab.Codex;
    private SwitcherStatusReport? _codexStatus;
    private AntigravityStatusReport? _agStatus;
    private TokenUsageRangePreset _usageRange = TokenUsageRangePreset.Days30;
    private TokenUsageSummaryReport? _codexUsage, _agUsage;
    private IReadOnlyList<MultiInstanceRuntimeView> _instances = [];
    private string? _selectedGatewayId, _bannerFeedback, _lastTooltip;
    private bool _isBusy, _suppressAutoClose, _mobileRemoteRunning, _cloudSignedIn;
    private bool _codexAutoRestartChecked = true, _codexAutoFailoverChecked = true, _agAutoRestartChecked = true, _agAutoFailoverChecked = true;

    // Fluid motion state (zero idle CPU when hidden/settled via UiMotionClock)
    private HoverZone _pressedZone = HoverZone.None;
    private float _tabSliderPos = 1f, _tabSliderVel;
    private float _ringRevealT = 1f, _sparkRevealT = 1f;
    private float _refreshSpinDeg, _mobilePulseRad;
    private float _entranceT = 1f;
    private int _entranceTargetY;
    private double _targetOpacity = 0.98;

    // Preserved private fields (also inspected by automated layout & hit-test suite)
    private Rectangle _cloudSyncRect, _styleStudioRect, _mobileRemoteRect, _accountManagerRect, _refreshRect;
    private Rectangle _tabBarRect, _tabCodexRect, _tabAgRect, _tabMultiRect;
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
        DragHeaderHeight = 0; // Custom header drag handled cleanly in OnMouseDown
        AnimateEntrance = false; // Custom anchored slide-up + fade handled in ShowAnchored
        FallbackCornerRadius = 16;
        AllowEscapeClose = false;
        Size = new Size(336, 366);
    }

    private void RequestFlyoutMotion()
    {
        if (IsDisposed || !IsHandleCreated || !Visible) return;
        UiMotionClock.Request(this, StepFlyoutMotion);
    }

    private bool StepFlyoutMotion(float dt)
    {
        if (IsDisposed || !IsHandleCreated || !Visible) return false;
        var alive = false;

        if (_entranceT < 1f)
        {
            _entranceT = MathF.Min(1f, _entranceT + dt / 0.17f);
            var ease = UiMotion.EaseOutCubic(_entranceT);
            Opacity = Math.Min(_targetOpacity, Math.Max(0.08, _targetOpacity * ease));
            var yOff = (int)MathF.Round((1f - ease) * ScalePx(7));
            var nextY = _entranceTargetY + yOff;
            if (Top != nextY) Top = nextY;
            if (_entranceT < 1f) alive = true;
            else { Opacity = _targetOpacity; if (Top != _entranceTargetY) Top = _entranceTargetY; }
        }

        if (UiMotion.Spring(ref _tabSliderPos, ref _tabSliderVel, (int)_activeTab, 430f, 26f, dt, 0.002f))
        {
            alive = true;
            Invalidate(_tabBarRect);
        }

        if (_ringRevealT < 1f)
        {
            _ringRevealT = MathF.Min(1f, _ringRevealT + dt / 0.30f);
            alive = true;
            Invalidate(_card1Rect);
        }

        if (_sparkRevealT < 1f)
        {
            _sparkRevealT = MathF.Min(1f, _sparkRevealT + dt / 0.28f);
            alive = true;
            if (!_usageStripRect.IsEmpty) Invalidate(_usageStripRect);
        }

        if (_isBusy)
        {
            _refreshSpinDeg = (_refreshSpinDeg + 360f * dt) % 360f;
            alive = true;
            Invalidate(_refreshRect);
        }

        if (_mobileRemoteRunning)
        {
            _mobilePulseRad = (_mobilePulseRad + 3.2f * dt) % (MathF.PI * 2f);
            alive = true;
            Invalidate(_mobileRemoteRect);
        }

        return alive;
    }

    public FlyoutSectionTab ActiveTab => _activeTab;

    public event EventHandler? StyleStudioRequested;
    public event EventHandler? MobileRemoteRequested;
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
    public event EventHandler? CloudSyncRequested;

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
        _pressedZone = HoverZone.None;
        _hoveredUsageRangeIndex = -1;
        ApplyDpiLayout();
        if (Visible && IsHandleCreated)
        {
            _ringRevealT = 0f;
            _sparkRevealT = 0f;
            RequestFlyoutMotion();
        }
        else
        {
            _tabSliderPos = (int)tab;
            _tabSliderVel = 0f;
            _ringRevealT = 1f;
            _sparkRevealT = 1f;
        }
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
        TokenUsageSummaryReport? agUsage = null,
        bool mobileRemoteRunning = false,
        bool cloudSignedIn = false)
    {
        _codexStatus = codexStatus;
        if (antigravityStatus is not null) _agStatus = antigravityStatus;
        if (instances is not null) _instances = instances;
        _mobileRemoteRunning = mobileRemoteRunning;
        _cloudSignedIn = cloudSignedIn;
        _usageRange = settings.TokenUsageRange;
        _codexUsage = codexUsage ?? (_codexUsage?.Range == _usageRange ? _codexUsage : null);
        _agUsage = agUsage ?? (_agUsage?.Range == _usageRange ? _agUsage : null);
        Palette = palette;
        _isBusy = isBusy;
        CornerStyle = settings.CornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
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
        _targetOpacity = Math.Clamp(settings.UiWindowOpacityPercent, 75, 100) / 100.0;
        if (_entranceT >= 1f && Math.Abs(Opacity - _targetOpacity) > 0.005) Opacity = _targetOpacity;
        if (IsHandleCreated) DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
        ApplyDpiLayout();
        if (Visible && (_isBusy || _mobileRemoteRunning)) RequestFlyoutMotion();
        Invalidate();
    }

    public void ShowAnchored(Rectangle anchor)
    {
        _bannerFeedback = null;
        _hoverZone = HoverZone.None;
        _pressedZone = HoverZone.None;
        _hoveredUsageRangeIndex = -1;
        ApplyDpiLayout();
        var screen = Screen.FromRectangle(anchor).WorkingArea;
        var x = anchor.Right - Width < screen.Left + 8 ? anchor.Left : anchor.Right - Width;
        x = Math.Clamp(x, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - Width - 8));
        var gap = ScalePx(6);
        var y = anchor.Bottom + gap + Height > screen.Bottom - 8 ? anchor.Top - Height - gap : anchor.Bottom + gap;
        y = Math.Clamp(y, screen.Top + 8, Math.Max(screen.Top + 8, screen.Bottom - Height - 8));
        _entranceTargetY = y;
        _entranceT = 0f;
        _ringRevealT = 0f;
        _sparkRevealT = 0f;
        _tabSliderPos = (int)_activeTab;
        _tabSliderVel = 0f;
        Opacity = 0.08;
        Location = new Point(x, y + ScalePx(7));
        if (!Visible) Show();
        Activate();
        Focus();
        RequestFlyoutMotion();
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
        int w = ScalePx(336), pad = ScalePx(13), gap = ScalePx(8), y = ScalePx(11);
        int innerW = w - 2 * pad;

        // Top compact header with 4 crisp circular/rounded icon buttons
        int hdrBtnSz = ScalePx(26), hdrGap = ScalePx(5);
        _refreshRect = new Rectangle(w - pad - hdrBtnSz, y, hdrBtnSz, hdrBtnSz);
        _mobileRemoteRect = new Rectangle(_refreshRect.Left - hdrGap - hdrBtnSz, y, hdrBtnSz, hdrBtnSz);
        _styleStudioRect = new Rectangle(_mobileRemoteRect.Left - hdrGap - hdrBtnSz, y, hdrBtnSz, hdrBtnSz);
        _cloudSyncRect = new Rectangle(_styleStudioRect.Left - hdrGap - hdrBtnSz, y, hdrBtnSz, hdrBtnSz);
        y += hdrBtnSz + ScalePx(8);

        // Sleek compact segmented tab bar
        _tabBarRect = new Rectangle(pad, y, innerW, ScalePx(28));
        int tIn = ScalePx(3), tabW = (_tabBarRect.Width - 2 * tIn) / 3, tabH = _tabBarRect.Height - 2 * tIn;
        _tabCodexRect = new Rectangle(_tabBarRect.Left + tIn, _tabBarRect.Top + tIn, tabW, tabH);
        _tabAgRect = new Rectangle(_tabCodexRect.Right, _tabBarRect.Top + tIn, tabW, tabH);
        _tabMultiRect = new Rectangle(_tabAgRect.Right, _tabBarRect.Top + tIn, _tabBarRect.Right - tIn - _tabAgRect.Right, tabH);
        y += _tabBarRect.Height + gap;

        // Hero Circular Quota Ring Card (same comfortable height across all 3 tabs so ring labels never collide)
        int heroH = ScalePx(148);
        _card1Rect = new Rectangle(pad, y, innerW, heroH);
        _statusBoxRect = new Rectangle(pad, y, innerW, ScalePx(30));
        _card1ActionRect = new Rectangle(_card1Rect.Right - ScalePx(68), _card1Rect.Top + ScalePx(7), ScalePx(60), ScalePx(22));
        y += heroH + gap;

        // 4-Column Compact Quick Action Button Dock ("其他功能都做成按钮")
        int tileGap = ScalePx(6);
        int tileW = (innerW - tileGap * 3) / 4;
        int tileH = ScalePx(48);
        _accountManagerRect = new Rectangle(pad, y, tileW, tileH);
        _card2Rect = new Rectangle(_accountManagerRect.Right + tileGap, y, tileW, tileH);
        _footerLeftRect = new Rectangle(_card2Rect.Right + tileGap, y, tileW, tileH);
        _footerRightRect = new Rectangle(_footerLeftRect.Right + tileGap, y, w - pad - (_footerLeftRect.Right + tileGap), tileH);

        var showCycleCorner = (_activeTab == FlyoutSectionTab.Codex && (_codexStatus?.Config.CustomProviders.Count ?? 0) > 1)
            || _activeTab == FlyoutSectionTab.MultiInstance;
        _card2ActionRect = showCycleCorner
            ? new Rectangle(_card2Rect.Right - ScalePx(19), _card2Rect.Top + ScalePx(2), ScalePx(17), ScalePx(17))
            : Rectangle.Empty;
        y += tileH + gap;

        if (_activeTab == FlyoutSectionTab.MultiInstance)
        {
            _usageStripRect = _usageDetailLinkRect = _check1Rect = _check2Rect = Rectangle.Empty;
            Array.Clear(_usageRangePills);
        }
        else
        {
            // Compact Token Usage Pill Strip
            int stripH = ScalePx(48);
            _usageStripRect = new Rectangle(pad, y, innerW, stripH);
            LayoutUsageStripRangePills();
            y += stripH + ScalePx(7);

            // Compact side-by-side Toggle Chips
            int chGap = ScalePx(6), chH = ScalePx(25), halfCh = (innerW - chGap) / 2;
            _check1Rect = new Rectangle(pad, y, halfCh, chH);
            _check2Rect = new Rectangle(pad + halfCh + chGap, y, innerW - halfCh - chGap, chH);
            y += chH + ScalePx(11);
        }

        if (_activeTab == FlyoutSectionTab.MultiInstance) y += ScalePx(4);
        if (Width != w || Height != y) Size = new Size(w, y);
    }

    private void LayoutUsageStripRangePills()
    {
        var defs = new (TokenUsageRangePreset V, string L, int W)[]
        {
            (TokenUsageRangePreset.Today, "今天", 34), (TokenUsageRangePreset.Days7, "7天", 30),
            (TokenUsageRangePreset.Days30, "30天", 35), (TokenUsageRangePreset.Month, "本月", 34),
            (TokenUsageRangePreset.All, "全部", 34)
        };
        int px = _usageStripRect.Left + ScalePx(10), py = _usageStripRect.Top + ScalePx(5), ph = ScalePx(18), gap = ScalePx(3);
        for (var i = 0; i < defs.Length; i++)
        {
            var pw = ScalePx(defs[i].W);
            _usageRangePills[i] = (defs[i].V, defs[i].L, new Rectangle(px, py, pw, ph));
            px += pw + gap;
        }
        var dw = ScalePx(52);
        _usageDetailLinkRect = new Rectangle(_usageStripRect.Right - dw - ScalePx(8), py, dw, ph);
    }

    private Rectangle ZoneBounds(HoverZone z) => z switch
    {
        HoverZone.CloudSync => _cloudSyncRect,
        HoverZone.StyleStudio => _styleStudioRect,
        HoverZone.MobileRemote => _mobileRemoteRect,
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
        if (_cloudSyncRect.Contains(pt)) return HoverZone.CloudSync;
        if (_styleStudioRect.Contains(pt)) return HoverZone.StyleStudio;
        if (_mobileRemoteRect.Contains(pt)) return HoverZone.MobileRemote;
        if (_refreshRect.Contains(pt)) return HoverZone.Refresh;
        if (_card1ActionRect.Contains(pt)) return HoverZone.Card1Action;
        if (_card1Rect.Contains(pt)) return HoverZone.Card1;
        if (_accountManagerRect.Contains(pt)) return HoverZone.AccountManager;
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

    private string? TooltipForZone(HoverZone z) => z switch
    {
        HoverZone.CloudSync => _cloudSignedIn ? "云同步与「关于我的记忆」（已登录 Google 云端）" : "云同步与「关于我的记忆」（点击登录 Google 云同步）",
        HoverZone.StyleStudio => "外观样式工坊（主题配色 / 萌宠悬浮球 / 圆角透明度）",
        HoverZone.MobileRemote => _mobileRemoteRunning ? "手机远程控制（服务运行中）" : "打开手机远程控制",
        HoverZone.Refresh => "刷新全部账号与实时额度",
        HoverZone.Card2Action => _activeTab == FlyoutSectionTab.Codex ? "轮换下一个自定义网关" : "选择多开账号",
        HoverZone.CheckRow1 => "切换账号后自动重启运行中的桌面客户端",
        HoverZone.CheckRow2 => _activeTab == FlyoutSectionTab.Codex ? "5h 额度或周额度归零时自动切备用号或网关" : "5h 额度或 Gemini 周额度归零时自动切备用号（忽略 Claude 周额度，避免误切换）",
        _ => null
    };

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        // Allow smooth dragging of the compact flyout itself from its header title area or empty margins!
        var z = HitTestZone(e.Location);
        if (z == HoverZone.None && e.Y < _tabBarRect.Top)
        {
            BeginWindowDrag();
            return;
        }
        if (z != _pressedZone)
        {
            var prev = _pressedZone;
            _pressedZone = z;
            InvalidateZone(prev);
            InvalidateZone(z);
        }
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
        Cursor = next != HoverZone.None ? Cursors.Hand : (e.Y < _tabBarRect.Top ? Cursors.SizeAll : Cursors.Default);
        var tip = TooltipForZone(next);
        if (!string.Equals(tip, _lastTooltip, StringComparison.Ordinal))
        {
            _lastTooltip = tip;
            _toolTip.SetToolTip(this, tip ?? string.Empty);
        }
        InvalidateZone(prev);
        InvalidateZone(next);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverZone == HoverZone.None && _pressedZone == HoverZone.None && _hoveredUsageRangeIndex == -1) return;
        var prev = _hoverZone;
        var prevP = _pressedZone;
        _hoverZone = HoverZone.None;
        _pressedZone = HoverZone.None;
        _hoveredUsageRangeIndex = -1;
        Cursor = Cursors.Default;
        InvalidateZone(prev);
        InvalidateZone(prevP);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_pressedZone != HoverZone.None)
        {
            var prevP = _pressedZone;
            _pressedZone = HoverZone.None;
            InvalidateZone(prevP);
        }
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
                _sparkRevealT = 0f;
                RequestFlyoutMotion();
                Invalidate(_usageStripRect);
                TokenUsageRangeChanged?.Invoke(this, _usageRange);
            }
            return;
        }
        if (z == HoverZone.CloudSync) { CloudSyncRequested?.Invoke(this, EventArgs.Empty); return; }
        if (z == HoverZone.StyleStudio) { StyleStudioRequested?.Invoke(this, EventArgs.Empty); return; }
        if (z == HoverZone.MobileRemote) { MobileRemoteRequested?.Invoke(this, EventArgs.Empty); return; }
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
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), Color.Transparent, Palette.Border, CardR, Math.Max(1f, Dpi / 96f));

        var pad = ScalePx(13);
        var accent = _activeTab switch { FlyoutSectionTab.Codex => Palette.AccentAccount, FlyoutSectionTab.Antigravity => Palette.AccentAntigravity, _ => Palette.AccentGateway };

        // Top compact draggable header
        if (clip.Top < _tabBarRect.Top)
        {
            var title = _activeTab switch { FlyoutSectionTab.Codex => "FTC · Codex", FlyoutSectionTab.Antigravity => "FTC · 反重力", _ => "FTC · 多开" };
            var dotSz = ScalePx(8);
            var dy = ScalePx(11) + (ScalePx(26) - dotSz) / 2;
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(46, accent)), pad - ScalePx(2), dy - ScalePx(2), dotSz + ScalePx(4), dotSz + ScalePx(4));
            g.FillEllipse(UiPaintCache.Brush(accent), pad, dy, dotSz, dotSz);

            UiTypography.DrawCrispText(g, title, F(13.5, true), new Rectangle(pad + dotSz + ScalePx(7), ScalePx(11), Math.Max(30, _cloudSyncRect.Left - pad - dotSz - ScalePx(11)), ScalePx(26)),
                Palette.TextPrimary, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            DrawHeaderIconBtn(g, _cloudSyncRect, _hoverZone == HoverZone.CloudSync, _cloudSignedIn, Palette.AccentAntigravity, DrawCloudIcon, showLiveDot: _cloudSignedIn, pressed: _pressedZone == HoverZone.CloudSync);
            DrawHeaderIconBtn(g, _styleStudioRect, _hoverZone == HoverZone.StyleStudio, false, accent, UiIcons.PaletteBrush, pressed: _pressedZone == HoverZone.StyleStudio);
            DrawHeaderIconBtn(g, _mobileRemoteRect, _hoverZone == HoverZone.MobileRemote, _mobileRemoteRunning, Palette.HealthyDot, UiIcons.MobilePhone, showLiveDot: _mobileRemoteRunning, pressed: _pressedZone == HoverZone.MobileRemote);
            DrawHeaderIconBtn(g, _refreshRect, _hoverZone == HoverZone.Refresh, _isBusy, accent,
                (gr, r, c) => UiIcons.RefreshRotated(gr, r, c, _isBusy ? _refreshSpinDeg : 0f), pressed: _pressedZone == HoverZone.Refresh);
        }

        if (clip.IntersectsWith(_tabBarRect)) DrawSegmentedTabBar(g);

        if (_activeTab == FlyoutSectionTab.Codex) PaintCodexSection(g, clip);
        else if (_activeTab == FlyoutSectionTab.Antigravity) PaintAntigravitySection(g, clip);
        else PaintMultiInstanceSection(g, clip);
    }

    private void DrawCloudIcon(Graphics g, Rectangle rect, Color color)
    {
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f + ScalePx(1);
        float s = Math.Max(1f, rect.Width / 26f);
        using var pen = new Pen(color, 1.55f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var gp = new GraphicsPath();
        gp.AddArc(cx - 6.8f * s, cy - 1.2f * s, 5.6f * s, 5.4f * s, 90, 180);
        gp.AddArc(cx - 4.4f * s, cy - 5.2f * s, 7.2f * s, 7.0f * s, 195, 145);
        gp.AddArc(cx + 1.4f * s, cy - 2.6f * s, 5.4f * s, 6.8f * s, 270, 180);
        gp.CloseFigure();
        g.DrawPath(pen, gp);
    }

    private void DrawHeaderIconBtn(Graphics g, Rectangle rect, bool hovered, bool active, Color accent, Action<Graphics, Rectangle, Color> drawIcon, bool showLiveDot = false, bool pressed = false)
    {
        var drawRect = pressed ? new Rectangle(rect.X, rect.Y + 1, rect.Width, rect.Height - 1) : rect;
        var bg = active ? Palette.GetSoftTint(accent) : (hovered ? Palette.CardHover : Palette.CardBackground);
        var border = active || hovered ? Color.FromArgb(active ? 140 : 95, accent) : Palette.Border;
        UiPaintCache.DrawRounded(g, drawRect, bg, border, ScalePx(8), Math.Max(1f, Dpi / 96f));
        var iconC = active || hovered ? accent : Palette.TextSecondary;
        drawIcon(g, drawRect, iconC);
        if (showLiveDot)
        {
            var d = ScalePx(5);
            var dx = drawRect.Right - d - ScalePx(2);
            var dy = drawRect.Top + ScalePx(2);
            var pulse = 0.5f + 0.5f * MathF.Sin(_mobilePulseRad);
            var halo = ScalePx(2);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb((int)(45 + 90 * pulse), Palette.HealthyDot)), dx - halo, dy - halo, d + halo * 2, d + halo * 2);
            g.FillEllipse(UiPaintCache.Brush(Palette.HealthyDot), dx, dy, d, d);
        }
    }

    private void DrawSegmentedTabBar(Graphics g)
    {
        var track = Palette.GetTrackBackground();
        UiPaintCache.DrawRounded(g, _tabBarRect, track, Palette.Border, ScalePx(10), Math.Max(1f, Dpi / 96f));

        // Spring-sliding active tab pill!
        var t = Math.Clamp(_tabSliderPos, 0f, 2f);
        Rectangle pillRect;
        Color pillColor;
        if (t <= 1f)
        {
            pillRect = new Rectangle(
                (int)MathF.Round(UiMotion.Lerp(_tabCodexRect.X, _tabAgRect.X, t)),
                _tabCodexRect.Y,
                (int)MathF.Round(UiMotion.Lerp(_tabCodexRect.Width, _tabAgRect.Width, t)),
                _tabCodexRect.Height);
            pillColor = UiMotion.LerpColor(Palette.AccentAccount, Palette.AccentAntigravity, t);
        }
        else
        {
            var u = t - 1f;
            pillRect = new Rectangle(
                (int)MathF.Round(UiMotion.Lerp(_tabAgRect.X, _tabMultiRect.X, u)),
                _tabAgRect.Y,
                (int)MathF.Round(UiMotion.Lerp(_tabAgRect.Width, _tabMultiRect.Width, u)),
                _tabAgRect.Height);
            pillColor = UiMotion.LerpColor(Palette.AccentAntigravity, Palette.AccentGateway, u);
        }
        UiPaintCache.DrawRounded(g, pillRect, pillColor, Color.Transparent, ScalePx(7));

        var running = _instances.Count(i => i.IsRunning);
        DrawTabPill(g, _tabCodexRect, "Codex", _activeTab == FlyoutSectionTab.Codex, _hoverZone == HoverZone.TabCodex, Palette.AccentAccount, _codexStatus?.IsCurrentModeHealthy ?? true, track, pillColor);
        DrawTabPill(g, _tabAgRect, "反重力", _activeTab == FlyoutSectionTab.Antigravity, _hoverZone == HoverZone.TabAntigravity, Palette.AccentAntigravity, _agStatus?.IsHealthy ?? false, track, pillColor);
        DrawTabPill(g, _tabMultiRect, running > 0 ? $"多开 ({running})" : "多开", _activeTab == FlyoutSectionTab.MultiInstance, _hoverZone == HoverZone.TabMultiInstance, Palette.AccentGateway, running > 0, track, pillColor);
    }

    private void DrawTabPill(Graphics g, Rectangle rect, string label, bool active, bool hovered, Color accent, bool healthy, Color trackBg, Color activePillColor)
    {
        var bg = active ? activePillColor : (hovered ? Palette.CardHover : trackBg);
        if (!active && hovered) UiPaintCache.DrawRounded(g, rect, bg, Color.Transparent, ScalePx(7));
        var font = F(11.5, active);
        var dotSz = ScalePx(5);
        var textSz = TextRenderer.MeasureText(label, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        var sx = rect.Left + Math.Max(ScalePx(5), (rect.Width - (dotSz + ScalePx(5) + textSz.Width)) / 2);
        g.FillEllipse(UiPaintCache.Brush(active ? Color.White : (healthy ? accent : Palette.WarningDot)), sx, rect.Top + (rect.Height - dotSz) / 2, dotSz, dotSz);
        var tb = new Rectangle(sx + dotSz + ScalePx(5), rect.Top, Math.Max(10, rect.Right - (sx + dotSz + ScalePx(5)) - ScalePx(2)), rect.Height);
        UiTypography.DrawCrispText(g, label, font, tb, active ? Color.White : Palette.TextSecondary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    // ==================== Hero Circular Quota Ring Card ====================

    private void PaintHeroRingCardChrome(Graphics g, Color accent, bool healthy, string title, string? pillTag, string actionText)
    {
        var hoverCard = _hoverZone == HoverZone.Card1;
        var bg = Palette.CardBackground;
        var border = hoverCard ? SwitcherPalette.BlendColor(Palette.Border, accent, 0.65) : Palette.Border;
        UiPaintCache.DrawRounded(g, _card1Rect, bg, border, CardR, Math.Max(1f, Dpi / 96f));

        // Top mini account strip inside the hero card
        var dot = healthy ? Palette.HealthyDot : Palette.WarningDot;
        int dSz = ScalePx(7), dx = _card1Rect.Left + ScalePx(11), dy = _card1Rect.Top + ScalePx(15);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(46, dot)), dx - ScalePx(2), dy - ScalePx(2), dSz + ScalePx(4), dSz + ScalePx(4));
        g.FillEllipse(UiPaintCache.Brush(dot), dx, dy, dSz, dSz);

        // Action pill button ("切换 ▾")
        var actHover = _hoverZone == HoverZone.Card1Action;
        var actBg = actHover ? Palette.GetSoftTint(accent) : Palette.GetTrackBackground();
        UiPaintCache.DrawRounded(g, _card1ActionRect, actBg, actHover ? accent : Palette.Border, ScalePx(7));
        UiTypography.DrawCrispText(g, actionText, F(11, true), _card1ActionRect, actHover ? accent : Palette.TextPrimary, actBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        int rightLim = _card1ActionRect.Left - ScalePx(6);
        if (!string.IsNullOrWhiteSpace(pillTag))
        {
            var tf = F(10, true);
            var tw = TextRenderer.MeasureText(pillTag, tf, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + ScalePx(10);
            var tagRect = new Rectangle(rightLim - tw, _card1Rect.Top + ScalePx(9), tw, ScalePx(18));
            var tagBg = Palette.GetSoftTint(accent);
            UiPaintCache.DrawRounded(g, tagRect, tagBg, Color.FromArgb(70, accent), ScalePx(6));
            UiTypography.DrawCrispText(g, pillTag, tf, tagRect, accent, tagBg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            rightLim = tagRect.Left - ScalePx(5);
        }

        var displayTitle = _bannerFeedback ?? title;
        UiTypography.DrawCrispText(g, displayTitle, F(12, true),
            new Rectangle(dx + dSz + ScalePx(7), _card1Rect.Top + ScalePx(7), Math.Max(30, rightLim - (dx + dSz + ScalePx(7))), ScalePx(22)),
            _bannerFeedback is not null ? Palette.AccentGateway : Palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Subtle hair divider
        g.DrawLine(UiPaintCache.Pen(Color.FromArgb(Palette.IsDark ? 55 : 42, Palette.Border)),
            _card1Rect.Left + ScalePx(10), _card1Rect.Top + ScalePx(34), _card1Rect.Right - ScalePx(10), _card1Rect.Top + ScalePx(34));
    }

    private void PaintRingsRow(Graphics g, IReadOnlyList<(double? Pct, string Center, string Title, string? Sub, Color Accent)> rings)
    {
        if (rings.Count == 0) return;
        var track = Palette.IsDark ? Color.FromArgb(44, 52, 70) : Color.FromArgb(228, 235, 244);
        int areaTop = _card1Rect.Top + ScalePx(40);
        int count = rings.Count;
        float dia = ScalePx(count >= 3 ? 62 : 66);
        float stroke = Math.Max(4.6f, (count >= 3 ? 5.2f : 5.6f) * Dpi / 96f);
        float slotW = (_card1Rect.Width - ScalePx(16)) / (float)count;
        float startX = _card1Rect.Left + ScalePx(8);

        var ease = UiMotion.EaseOutCubic(_ringRevealT);
        for (var i = 0; i < count; i++)
        {
            var r = rings[i];
            var rx = startX + i * slotW + (slotW - dia) / 2f;
            var ringColor = UiRings.QuotaToneColor(r.Pct, r.Accent, Palette);
            var animatedPct = r.Pct.HasValue ? r.Pct.Value * ease : (double?)null;
            UiRings.DrawQuotaRing(g, new RectangleF(rx, areaTop, dia, dia), animatedPct, ringColor, track, Palette.CardBackground, r.Center, r.Title, r.Sub, Palette, Dpi, stroke);
        }
    }

    // ==================== Sections ====================

    private void PaintAntigravitySection(Graphics g, Rectangle clip)
    {
        var active = _agStatus?.ActiveAccount;
        var hasUsable = _agStatus?.HasUsableLocalCredential == true;
        var accent = Palette.AccentAntigravity;

        if (clip.IntersectsWith(_card1Rect))
        {
            var count = _agStatus?.SavedAccounts.Count ?? 0;
            var title = active is null ? "尚未导入反重力账号" : active.Email;
            var tier = active is null ? null : (!string.IsNullOrWhiteSpace(active.SubscriptionTier) ? $"{active.SubscriptionTier}·{count}号" : $"{count}号");
            PaintHeroRingCardChrome(g, accent, _agStatus?.IsHealthy ?? false, title, tier, "切换 ▾");

            var q = _agStatus?.ActiveQuota ?? (active is not null ? AntigravityQuotaService.GetCachedQuota(active.AccountKey) ?? active.PersistedQuota : null);
            if (active is not null && hasUsable && q is not null && !q.IsForbidden)
            {
                var fh = q.EffectiveFiveHourRemainingPercent;
                var fhSub = q.FiveHourResetsAtUnix is { } fr && fr > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    ? $"{DateTimeOffset.FromUnixTimeSeconds(fr).ToLocalTime():HH:mm}重置" : "5小时";
                var gw = q.GetGeminiWeeklyBucket();
                var cw = q.GetClaudeWeeklyBucket();

                if (gw is not null && cw is not null && Math.Round(AntigravityQuotaSnapshot.GetEffectiveBucketPercent(gw)) != Math.Round(AntigravityQuotaSnapshot.GetEffectiveBucketPercent(cw)))
                {
                    var gp = AntigravityQuotaSnapshot.GetEffectiveBucketPercent(gw);
                    var cp = AntigravityQuotaSnapshot.GetEffectiveBucketPercent(cw);
                    PaintRingsRow(g,
                    [
                        (fh, FmtRingPct(fh), "5h 额度", fhSub, accent),
                        (gp, FmtRingPct(gp), "Gemini 周", "周额度", Palette.AccentAccount),
                        (cp, FmtRingPct(cp), "Claude 周", "周额度", Palette.AccentGateway)
                    ]);
                }
                else
                {
                    var wk = q.EffectiveWeeklyRemainingPercent
                        ?? (gw is not null ? AntigravityQuotaSnapshot.GetEffectiveBucketPercent(gw) : cw is not null ? AntigravityQuotaSnapshot.GetEffectiveBucketPercent(cw) : null);
                    var wkSub = q.WeeklyResetsAtUnix is { } wr && wr > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                        ? AntigravityQuotaSnapshot.FormatResetCountdown(wr) : "周重置";
                    PaintRingsRow(g,
                    [
                        (fh, FmtRingPct(fh), "5h 额度", fhSub, accent),
                        (wk, FmtRingPct(wk), "周额度", wkSub, Palette.AccentAccount)
                    ]);
                }
            }
            else
            {
                var statusLabel = active is null ? "去导入" : q?.IsForbidden == true ? "受限" : _agStatus?.SavedCredentialLabel ?? "待授权";
                var sub = active is null ? "点击添加账号" : _agStatus?.CanSwitchToSavedAccount == true ? "点此切换" : "点击授权";
                PaintRingsRow(g, [(null, statusLabel, _agStatus?.IsDesktopRunning == true ? $"{_agStatus.ClientLabel} 运行中" : "反重力未启动", sub, Palette.WarningDot)]);
            }
        }

        // 4 Compact Action Buttons
        if (clip.IntersectsWith(_accountManagerRect)) DrawActionTile(g, _accountManagerRect, "账号管理", _hoverZone == HoverZone.AccountManager, false, accent, UiIcons.Users);
        if (clip.IntersectsWith(_card2Rect)) DrawActionTile(g, _card2Rect, "Gemini接力", _hoverZone == HoverZone.Card2, false, Palette.AccentGateway, UiIcons.Bolt);
        if (clip.IntersectsWith(_footerLeftRect)) DrawActionTile(g, _footerLeftRect, "添加账号", _hoverZone == HoverZone.FooterLeft, active is null, accent, UiIcons.Plus);
        if (clip.IntersectsWith(_footerRightRect)) DrawActionTile(g, _footerRightRect, _agStatus?.IsDesktopRunning == true ? "重启反重力" : "启动反重力", _hoverZone == HoverZone.FooterRight, false, accent, UiIcons.Refresh);

        if (clip.IntersectsWith(_usageStripRect)) PaintUsageSummaryStrip(g, _agUsage, accent);
        if (clip.IntersectsWith(_check1Rect)) DrawCompactToggleChip(g, _check1Rect, "自动重启", _agAutoRestartChecked, _hoverZone == HoverZone.CheckRow1, accent);
        if (clip.IntersectsWith(_check2Rect)) DrawCompactToggleChip(g, _check2Rect, _agAutoFailoverChecked ? "0%缓存切号" : "0%仅提醒", _agAutoFailoverChecked, _hoverZone == HoverZone.CheckRow2, accent);
    }

    private void PaintCodexSection(Graphics g, Rectangle clip)
    {
        var accent = Palette.AccentAccount;
        var isGw = _codexStatus?.Config.ActiveMode == CodexModeKind.CustomGateway;

        if (clip.IntersectsWith(_card1Rect))
        {
            var title = isGw ? $"网关 · {_codexStatus?.Config.ActiveProviderId}" : (_codexStatus?.Account.Email ?? "ChatGPT 账号");
            var tag = !string.IsNullOrWhiteSpace(_codexStatus?.Config.ActiveModel) ? ShortModelTag(_codexStatus!.Config.ActiveModel!) : (isGw ? "API" : "账号");
            PaintHeroRingCardChrome(g, isGw ? Palette.AccentGateway : accent, _codexStatus?.IsCurrentModeHealthy ?? false, title, tag, "切换 ▾");

            var q = _codexStatus?.ActiveQuota ?? CodexQuotaService.GetCachedQuota(_codexStatus?.Account.SelectedAccountKey);
            var fh = q?.EffectiveFiveHourRemainingPercent;
            var wk = q?.EffectiveWeeklyRemainingPercent;
            var fhSub = q?.FiveHourResetsAtUnix is { } fr && fr > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                ? $"{DateTimeOffset.FromUnixTimeSeconds(fr).ToLocalTime():HH:mm}重置" : "5小时";

            if (isGw)
            {
                var gwOk = _codexStatus?.IsCurrentModeHealthy ?? false;
                PaintRingsRow(g,
                [
                    (gwOk ? 100.0 : 20.0, gwOk ? "就绪" : "异常", "自定义网关", _codexStatus?.Config.ActiveProviderId ?? "API", Palette.AccentGateway),
                    (fh, FmtRingPct(fh), "账号 5h", "备用额度", accent)
                ]);
            }
            else
            {
                PaintRingsRow(g,
                [
                    (fh, FmtRingPct(fh), "5h 额度", fhSub, accent),
                    (wk, FmtRingPct(wk), "周额度", "7天窗口", Palette.AccentGateway)
                ]);
            }
        }

        var gw = GetSelectedGateway();
        if (clip.IntersectsWith(_accountManagerRect)) DrawActionTile(g, _accountManagerRect, "账号管理", _hoverZone == HoverZone.AccountManager, false, accent, UiIcons.Users);
        if (clip.IntersectsWith(_card2Rect))
        {
            DrawActionTile(g, _card2Rect, isGw ? "当前网关" : (gw is not null ? "切网关" : "未配网关"), _hoverZone == HoverZone.Card2, isGw, Palette.AccentGateway, UiIcons.Globe);
            if (!_card2ActionRect.IsEmpty)
            {
                var h = _hoverZone == HoverZone.Card2Action;
                UiPaintCache.DrawRounded(g, _card2ActionRect, h ? Palette.AccentGateway : Palette.GetTrackBackground(), Palette.Border, ScalePx(5));
                UiTypography.DrawCrispText(g, "↻", F(10, true), _card2ActionRect, h ? Color.White : Palette.TextSecondary, h ? Palette.AccentGateway : Palette.GetTrackBackground(),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
        var hiLogin = _codexStatus is { Account.HasVaultBackup: false, Account.IsLoggedIn: false } or { Account.IsExpired: true } or { Account.HasRefreshToken: false };
        if (clip.IntersectsWith(_footerLeftRect)) DrawActionTile(g, _footerLeftRect, "浏览器登录", _hoverZone == HoverZone.FooterLeft, hiLogin, accent, UiIcons.KeyIcon);
        if (clip.IntersectsWith(_footerRightRect)) DrawActionTile(g, _footerRightRect, _codexStatus?.IsDesktopRunning == true ? "重启Codex" : "启动Codex", _hoverZone == HoverZone.FooterRight, false, accent, UiIcons.Refresh);

        if (clip.IntersectsWith(_usageStripRect)) PaintUsageSummaryStrip(g, _codexUsage, accent);
        if (clip.IntersectsWith(_check1Rect)) DrawCompactToggleChip(g, _check1Rect, "自动重启", _codexAutoRestartChecked, _hoverZone == HoverZone.CheckRow1, accent);
        if (clip.IntersectsWith(_check2Rect)) DrawCompactToggleChip(g, _check2Rect, _codexAutoFailoverChecked ? "0%缓存切号" : "0%仅提醒", _codexAutoFailoverChecked, _hoverZone == HoverZone.CheckRow2, accent);
    }

    private void PaintMultiInstanceSection(Graphics g, Rectangle clip)
    {
        int running = _instances.Count(i => i.IsRunning);
        int agRun = _instances.Count(i => i.IsRunning && i.Profile.AppKind == MultiInstanceAppKind.Antigravity);
        int cxRun = _instances.Count(i => i.IsRunning && i.Profile.AppKind == MultiInstanceAppKind.Codex);

        if (clip.IntersectsWith(_card1Rect))
        {
            PaintHeroRingCardChrome(g, Palette.AccentGateway, running > 0 || _instances.Count > 0, $"独立多开 · 运行 {running} / {_instances.Count}", "隔离环境", "选号 ▾");
            PaintRingsRow(g,
            [
                (agRun > 0 ? 100.0 : 0.0, $"{agRun} 开", "多开反重力", "点击启动", Palette.AccentAntigravity),
                (cxRun > 0 ? 100.0 : 0.0, $"{cxRun} 开", "多开Codex", "下方启动", Palette.AccentAccount)
            ]);
        }

        if (clip.IntersectsWith(_accountManagerRect)) DrawActionTile(g, _accountManagerRect, "账号管理", _hoverZone == HoverZone.AccountManager, false, Palette.AccentAntigravity, UiIcons.Users);
        if (clip.IntersectsWith(_card2Rect)) DrawActionTile(g, _card2Rect, "多开Codex", _hoverZone == HoverZone.Card2, cxRun > 0, Palette.AccentAccount, UiIcons.Layers);
        if (clip.IntersectsWith(_footerLeftRect)) DrawActionTile(g, _footerLeftRect, "多开管理", _hoverZone == HoverZone.FooterLeft, false, Palette.AccentGateway, UiIcons.ExternalLink);
        if (clip.IntersectsWith(_footerRightRect)) DrawActionTile(g, _footerRightRect, "自定义应用", _hoverZone == HoverZone.FooterRight, false, Palette.AccentGateway, UiIcons.Plus);
    }

    // ==================== Compact Controls ====================

    private void DrawActionTile(Graphics g, Rectangle rect, string label, bool hovered, bool highlighted, Color accent, Action<Graphics, Rectangle, Color> drawIcon)
    {
        var pressed = _pressedZone != HoverZone.None && ZoneBounds(_pressedZone) == rect;
        var yShift = pressed ? 1 : (hovered ? -1 : 0);
        var drawRect = new Rectangle(rect.X, rect.Y + yShift, rect.Width, rect.Height);
        var bg = pressed ? Palette.GetSoftTint(accent) : (highlighted ? Palette.GetSoftTint(accent) : (hovered ? Palette.CardHover : Palette.CardBackground));
        var border = highlighted || hovered || pressed ? Color.FromArgb(highlighted || pressed ? 175 : 120, accent) : Palette.Border;
        UiPaintCache.DrawRounded(g, drawRect, bg, border, BtnR, Math.Max(1f, Dpi / 96f));

        var iconRect = new Rectangle(drawRect.Left + (drawRect.Width - ScalePx(18)) / 2, drawRect.Top + ScalePx(7), ScalePx(18), ScalePx(18));
        drawIcon(g, iconRect, highlighted || hovered || pressed ? accent : Palette.TextPrimary);

        var textRect = new Rectangle(drawRect.Left + ScalePx(2), drawRect.Top + ScalePx(27), drawRect.Width - ScalePx(4), ScalePx(17));
        UiTypography.DrawCrispText(g, label, F(10.5, highlighted || hovered), textRect, highlighted || hovered || pressed ? accent : Palette.TextPrimary, bg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintUsageSummaryStrip(Graphics g, TokenUsageSummaryReport? report, Color accent)
    {
        if (_usageStripRect.IsEmpty) return;
        var cardHover = _hoverZone == HoverZone.UsageStrip;
        var bg = cardHover ? Palette.CardHover : Palette.CardBackground;
        UiPaintCache.DrawRounded(g, _usageStripRect, bg, cardHover || _hoverZone == HoverZone.UsageRangePill ? SwitcherPalette.BlendColor(Palette.Border, accent, 0.55) : Palette.Border, BtnR);

        for (var i = 0; i < _usageRangePills.Length; i++)
        {
            var p = _usageRangePills[i];
            if (p.Rect.IsEmpty) continue;
            var active = p.Value == _usageRange;
            var hover = _hoverZone == HoverZone.UsageRangePill && _hoveredUsageRangeIndex == i;
            var pBg = active ? accent : hover ? SwitcherPalette.BlendColor(bg, accent, 0.18) : Palette.GetTrackBackground();
            UiPaintCache.DrawRounded(g, p.Rect, pBg, active ? Color.Transparent : Color.FromArgb(75, Palette.Border), ScalePx(6));
            UiTypography.DrawCrispText(g, p.Label, F(9.8, active), p.Rect, active ? Color.White : hover ? Palette.TextPrimary : Palette.TextSecondary, pBg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        UiTypography.DrawCrispText(g, "趋势 ▸", F(10.8, true), _usageDetailLinkRect, accent, bg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var matched = report?.Range == _usageRange ? report : null;
        int by = _usageStripRect.Top + ScalePx(25), bh = Math.Max(ScalePx(18), _usageStripRect.Bottom - by - ScalePx(4)), sparkW = 0;
        if (matched is { Series.Count: > 0 } && matched.Totals.TotalTokens > 0)
        {
            sparkW = ScalePx(58);
            var sr = new Rectangle(_usageStripRect.Right - sparkW - ScalePx(9), by + ScalePx(2), sparkW, Math.Max(ScalePx(11), bh - ScalePx(4)));
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(Palette.IsDark ? 55 : 42, Palette.Border)), sr.Left, sr.Bottom, sr.Right, sr.Bottom);
            var maxTok = matched.Series.Max(s => s.Tokens.TotalTokens);
            if (maxTok > 0)
            {
                var step = (float)sr.Width / matched.Series.Count;
                var bw = Math.Max(1.4f, Math.Min(ScalePx(5), step - 0.8f));
                var br = UiPaintCache.Brush(Color.FromArgb(Palette.IsDark ? 190 : 165, accent));
                var sparkEase = UiMotion.EaseOutCubic(_sparkRevealT);
                for (var i = 0; i < matched.Series.Count; i++)
                {
                    var v = matched.Series[i].Tokens.TotalTokens;
                    if (v == 0) continue;
                    var barH = Math.Max(2f, (float)((double)v / maxTok * (sr.Height - 1)) * sparkEase);
                    g.FillRectangle(br, sr.Left + i * step + Math.Max(0f, (step - bw) / 2f), sr.Bottom - barH, bw, barH);
                }
            }
        }

        var rl = TokenUsageService.FormatRangeLabel(_usageRange);
        var text = matched is null ? $"{rl} Token：统计中…"
            : matched.Totals.TotalTokens == 0 ? $"{rl} Token：0"
            : matched.Totals.CacheHitRatePercent is { } hit ? $"{rl} {TokenUsageService.FormatCompactTokens(matched.Totals.TotalTokens, 1)} · 命中{hit:F0}% · {matched.TotalTurns}轮"
            : $"{rl} {TokenUsageService.FormatCompactTokens(matched.Totals.TotalTokens, 1)} · {matched.TotalTurns}轮";
        var rightLim = _usageStripRect.Right - ScalePx(9) - (sparkW > 0 ? sparkW + ScalePx(8) : 0);
        UiTypography.DrawCrispText(g, text, F(11), new Rectangle(_usageStripRect.Left + ScalePx(10), by, Math.Max(50, rightLim - (_usageStripRect.Left + ScalePx(10))), bh),
            Palette.TextPrimary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawCompactToggleChip(Graphics g, Rectangle rect, string text, bool isChecked, bool hovered, Color accent)
    {
        var bg = isChecked ? Palette.GetSoftTint(accent) : (hovered ? Palette.CardHover : Palette.CardBackground);
        var border = isChecked ? Color.FromArgb(120, accent) : Palette.Border;
        UiPaintCache.DrawRounded(g, rect, bg, border, ScalePx(8));
        var boxSz = ScalePx(13);
        var box = new Rectangle(rect.Left + ScalePx(8), rect.Top + (rect.Height - boxSz) / 2, boxSz, boxSz);
        UiPaintCache.DrawRounded(g, box, isChecked ? accent : Palette.Surface, isChecked ? Color.Transparent : Palette.Border, ScalePx(4));
        if (isChecked) UiIcons.Check(g, box, Color.White);
        UiTypography.DrawCrispText(g, text, F(11, isChecked), new Rectangle(box.Right + ScalePx(6), rect.Top, rect.Width - boxSz - ScalePx(18), rect.Height),
            isChecked ? Palette.TextPrimary : Palette.TextSecondary, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private GatewayHealthSummary? GetSelectedGateway() => _codexStatus is null || _codexStatus.Gateways.Count == 0 ? null
        : _codexStatus.Gateways.FirstOrDefault(x => x.ProviderId.Equals(_selectedGatewayId, StringComparison.OrdinalIgnoreCase)) ?? _codexStatus.Gateways[0];

    private static string FmtRingPct(double? p) => p is null ? "--" : p is > 0 and < 1 ? "<1%" : $"{p:0}%";

    private static string ShortModelTag(string model)
    {
        var m = model.Trim();
        return m.Length <= 11 ? m : m[..11];
    }

    internal static (string Text, double Percent)? BuildAntigravityWeeklyQuotaBadge(AntigravityQuotaSnapshot? q)
    {
        if (q is null || q.IsForbidden) return null;
        var gw = q.GetGeminiWeeklyBucket();
        var cw = q.GetClaudeWeeklyBucket();
        if (gw is not null && cw is not null)
        {
            var gp = AntigravityQuotaSnapshot.GetEffectiveBucketPercent(gw);
            var cp = AntigravityQuotaSnapshot.GetEffectiveBucketPercent(cw);
            var minP = Math.Min(gp, cp);
            if (Math.Round(gp) != Math.Round(cp))
                return ($"周额度 G{FmtPct(gp)} · C{FmtPct(cp)}", minP);
            return ($"周额度 {FmtPct(minP)}", minP);
        }
        if (gw is not null || cw is not null)
        {
            var p = AntigravityQuotaSnapshot.GetEffectiveBucketPercent((gw ?? cw)!);
            return ($"周额度 {FmtPct(p)}", p);
        }
        if (q.EffectiveWeeklyRemainingPercent is { } wk)
            return ($"周额度 {FmtPct(wk)}", wk);
        return null;

        static string FmtPct(double p) => p is > 0 and < 1 ? "<1%" : $"{p:0}%";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { UiMotionClock.Cancel(this); _toolTip.Dispose(); }
        base.Dispose(disposing);
    }
}
