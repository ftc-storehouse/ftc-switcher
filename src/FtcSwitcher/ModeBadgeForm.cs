using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal sealed class ModeBadgeForm : Form
{
    private const int WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000, CsDropShadow = 0x00020000, WmMouseActivate = 0x0021, MaNoActivate = 3;

    private SwitcherPalette _palette = SwitcherPalette.Current();
    private string _badgeText = "API · custom";
    private SwitcherAppTarget _appTarget = SwitcherAppTarget.Codex;
    private CodexModeKind _mode = CodexModeKind.CustomGateway;
    private bool _isHealthy = true, _isBusySwitching, _isHovered, _mouseDown, _isDragging, _dwmRoundedApplied;
    private uint _currentDpi = 96;
    private Point _dragStartCursorScreen, _dragStartFormLocation;

    public ModeBadgeForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = _palette.Surface;
        UpdateMeasuredSize(96);
    }

    public event EventHandler? BadgeClicked;
    public event EventHandler<Point>? BadgeRightClicked;
    public event EventHandler<Point>? BadgeDragCompleted;

    public bool IsDragging => _isDragging;
    public SwitcherAppTarget CurrentAppTarget => _appTarget;
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= WsExToolWindow | WsExNoActivate; cp.ClassStyle |= CsDropShadow; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyFrame(); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (!_dwmRoundedApplied) RebuildRegion(); }

    private void ApplyFrame()
    {
        if (!IsHandleCreated) return;
        _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark, smallCorner: false);
        if (_dwmRoundedApplied && Region is not null) { Region.Dispose(); Region = null; }
        else if (!_dwmRoundedApplied) RebuildRegion();
    }

    private int S(double dip) => (int)Math.Round(dip * _currentDpi / 96d, MidpointRounding.AwayFromZero);

    public void UpdateState(CodexModeKind mode, string badgeText, bool isHealthy, bool isBusySwitching, SwitcherPalette palette, uint dpi, SwitcherAppTarget appTarget = SwitcherAppTarget.Codex)
    {
        var effDpi = dpi == 0 ? 96u : dpi;
        var effText = isBusySwitching ? "正在切换…" : badgeText;
        var layoutChanged = !string.Equals(_badgeText, effText, StringComparison.Ordinal) || _currentDpi != effDpi;
        if (!layoutChanged && _appTarget == appTarget && _mode == mode && _isHealthy == isHealthy && _isBusySwitching == isBusySwitching && _palette == palette)
            return;

        _appTarget = appTarget; _mode = mode; _badgeText = effText; _isHealthy = isHealthy; _isBusySwitching = isBusySwitching; _palette = palette;
        BackColor = palette.Surface;
        if (IsHandleCreated) ApplyFrame();
        if (layoutChanged) UpdateMeasuredSize(effDpi);
        Invalidate();
    }

    public void UpdateMeasuredSize(uint dpi)
    {
        _currentDpi = dpi == 0 ? 96u : dpi;
        var font = UiPaintCache.PixelFont(12.5, true, _currentDpi);
        var textW = TextRenderer.MeasureText(_badgeText, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        var w = Math.Clamp(S(12) + S(10) + S(7) + textW + S(20) + S(10), S(124), S(268));
        var h = S(30);
        if (Size.Width != w || Size.Height != h)
        {
            Size = new Size(w, h);
            if (!_dwmRoundedApplied) RebuildRegion();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        base.WndProc(ref m);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!_isHovered) { _isHovered = true; Cursor = Cursors.Hand; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_isHovered) { _isHovered = false; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _mouseDown = true; _isDragging = false;
        _dragStartCursorScreen = PointToScreen(e.Location);
        _dragStartFormLocation = Location;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_mouseDown) return;
        var pt = PointToScreen(e.Location);
        var (dx, dy) = (pt.X - _dragStartCursorScreen.X, pt.Y - _dragStartCursorScreen.Y);
        if (!_isDragging && (Math.Abs(dx) >= 5 || Math.Abs(dy) >= 5)) { _isDragging = true; Cursor = Cursors.SizeAll; }
        if (_isDragging) CodexDesktopController.MoveTopMostNoActivate(Handle, _dragStartFormLocation.X + dx, _dragStartFormLocation.Y + dy);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var screenPt = PointToScreen(e.Location);
        if (e.Button == MouseButtons.Right) { BadgeRightClicked?.Invoke(this, screenPt); return; }
        if (e.Button != MouseButtons.Left || !_mouseDown) return;

        var wasDragging = _isDragging;
        _mouseDown = false; _isDragging = false; Capture = false; Cursor = Cursors.Hand;
        if (wasDragging) BadgeDragCompleted?.Invoke(this, Location);
        else if (ClientRectangle.Contains(e.Location)) BadgeClicked?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bg = _isHovered ? _palette.SurfaceHover : _palette.Surface;
        var accent = _appTarget == SwitcherAppTarget.Antigravity ? _palette.AccentAntigravity
            : (_mode == CodexModeKind.CustomGateway ? _palette.AccentGateway : _palette.AccentAccount);

        if (_dwmRoundedApplied)
        {
            g.Clear(bg);
            if (_isHovered) UiPaintCache.DrawRounded(g, new Rectangle(1, 1, Width - 3, Height - 3), Color.Transparent, accent, S(7), Math.Max(1.5f, 1.5f * _currentDpi / 96f));
        }
        else
        {
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), bg, _isHovered ? accent : _palette.Border, S(8), Math.Max(1f, _currentDpi / 96f));
        }

        var dotSz = S(8);
        var dotX = S(12);
        var dotY = (Height - dotSz) / 2;
        var dotColor = _isBusySwitching || !_isHealthy ? _palette.WarningDot
            : _appTarget == SwitcherAppTarget.Antigravity ? _palette.AccentAntigravity
            : (_mode == CodexModeKind.CustomGateway ? _palette.AccentGateway : _palette.HealthyDot);
        var halo = S(3);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(44, dotColor)), dotX - halo, dotY - halo, dotSz + halo * 2, dotSz + halo * 2);
        g.FillEllipse(UiPaintCache.Brush(dotColor), dotX, dotY, dotSz, dotSz);

        var textLeft = dotX + dotSz + S(8);
        var textBounds = new Rectangle(textLeft, 0, Math.Max(10, Width - textLeft - S(22)), Height);
        UiTypography.DrawCrispText(g, _badgeText, UiPaintCache.PixelFont(12.5, true, _currentDpi), textBounds, _palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        UiIcons.ChevronDown(g, new Point(Width - S(13), Height / 2), _palette.TextSecondary, Math.Max(2.5f, 3f * _currentDpi / 96f));
    }

    private void RebuildRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), S(9));
        Region?.Dispose();
        Region = new Region(path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Region?.Dispose(); Region = null; }
        base.Dispose(disposing);
    }
}
