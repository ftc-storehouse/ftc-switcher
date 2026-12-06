using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal sealed class ModeBadgeForm : Form
{
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int CsDropShadow = 0x00020000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private SwitcherPalette _palette = SwitcherPalette.Current();
    private string _badgeText = "API · custom";
    private SwitcherAppTarget _appTarget = SwitcherAppTarget.Codex;
    private CodexModeKind _mode = CodexModeKind.CustomGateway;
    private bool _isHealthy = true;
    private bool _isBusySwitching;
    private bool _isHovered;
    private uint _currentDpi = 96;
    private Font? _cachedFont;
    private uint _cachedFontDpi;

    private bool _mouseDown;
    private bool _isDragging;
    private Point _dragStartCursorScreen;
    private Point _dragStartFormLocation;

    private bool _dwmRoundedApplied;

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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowFrameStyle();
    }

    private void ApplyWindowFrameStyle()
    {
        if (!IsHandleCreated) return;
        _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark, smallCorner: false);
        if (_dwmRoundedApplied)
        {
            if (Region is not null)
            {
                Region.Dispose();
                Region = null;
            }
        }
        else
        {
            RebuildRoundedRegion();
        }
    }

    public event EventHandler? BadgeClicked;
    public event EventHandler<Point>? BadgeRightClicked;
    public event EventHandler<Point>? BadgeDragCompleted;

    public bool IsDragging => _isDragging;
    public SwitcherAppTarget CurrentAppTarget => _appTarget;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExNoActivate;
            cp.ClassStyle |= CsDropShadow;
            return cp;
        }
    }

    public void UpdateState(
        CodexModeKind mode,
        string badgeText,
        bool isHealthy,
        bool isBusySwitching,
        SwitcherPalette palette,
        uint dpi,
        SwitcherAppTarget appTarget = SwitcherAppTarget.Codex)
    {
        var effectiveDpi = dpi == 0 ? 96u : dpi;
        var effectiveText = isBusySwitching ? "正在切换…" : badgeText;

        var layoutChanged = !string.Equals(_badgeText, effectiveText, StringComparison.Ordinal)
            || _currentDpi != effectiveDpi;
        var visualChanged = layoutChanged
            || _appTarget != appTarget
            || _mode != mode
            || _isHealthy != isHealthy
            || _isBusySwitching != isBusySwitching
            || _palette != palette;

        if (!visualChanged)
        {
            return;
        }

        _appTarget = appTarget;
        _mode = mode;
        _badgeText = effectiveText;
        _isHealthy = isHealthy;
        _isBusySwitching = isBusySwitching;
        _palette = palette;
        BackColor = palette.Surface;
        if (IsHandleCreated)
        {
            ApplyWindowFrameStyle();
        }

        if (layoutChanged)
        {
            UpdateMeasuredSize(effectiveDpi);
        }

        Invalidate();
    }

    public void UpdateMeasuredSize(uint dpi)
    {
        _currentDpi = dpi == 0 ? 96u : dpi;
        int Scale(double dip) => (int)Math.Round(dip * _currentDpi / 96d, MidpointRounding.AwayFromZero);

        var font = GetBadgeFont(_currentDpi);
        var textWidth = TextRenderer.MeasureText(
            _badgeText,
            font,
            Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

        var width = Math.Clamp(
            Scale(12) + Scale(10) + Scale(7) + textWidth + Scale(20) + Scale(10),
            Scale(124),
            Scale(268));
        var height = Scale(30);

        if (Size.Width != width || Size.Height != height)
        {
            Size = new Size(width, height);
            if (!_dwmRoundedApplied)
            {
                RebuildRoundedRegion();
            }
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_dwmRoundedApplied)
        {
            RebuildRoundedRegion();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate;
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!_isHovered)
        {
            _isHovered = true;
            Cursor = Cursors.Hand;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_isHovered)
        {
            _isHovered = false;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _mouseDown = true;
            _isDragging = false;
            _dragStartCursorScreen = PointToScreen(e.Location);
            _dragStartFormLocation = Location;
            Capture = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_mouseDown)
        {
            return;
        }

        var cursorScreen = PointToScreen(e.Location);
        var dx = cursorScreen.X - _dragStartCursorScreen.X;
        var dy = cursorScreen.Y - _dragStartCursorScreen.Y;
        if (!_isDragging && (Math.Abs(dx) >= 5 || Math.Abs(dy) >= 5))
        {
            _isDragging = true;
            Cursor = Cursors.SizeAll;
        }

        if (_isDragging)
        {
            CodexDesktopController.MoveTopMostNoActivate(
                Handle,
                _dragStartFormLocation.X + dx,
                _dragStartFormLocation.Y + dy);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var screenPt = PointToScreen(e.Location);

        if (e.Button == MouseButtons.Right)
        {
            BadgeRightClicked?.Invoke(this, screenPt);
            return;
        }

        if (e.Button != MouseButtons.Left || !_mouseDown)
        {
            return;
        }

        var wasDragging = _isDragging;
        _mouseDown = false;
        _isDragging = false;
        Capture = false;
        Cursor = Cursors.Hand;

        if (wasDragging)
        {
            BadgeDragCompleted?.Invoke(this, Location);
        }
        else if (ClientRectangle.Contains(e.Location))
        {
            BadgeClicked?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int Scale(double dip) => (int)Math.Round(dip * _currentDpi / 96d, MidpointRounding.AwayFromZero);
        var bgColor = _isHovered ? _palette.SurfaceHover : _palette.Surface;
        var activeAccent = _appTarget == SwitcherAppTarget.Antigravity
            ? _palette.AccentAntigravity
            : (_mode == CodexModeKind.CustomGateway ? _palette.AccentGateway : _palette.AccentAccount);

        if (_dwmRoundedApplied)
        {
            g.Clear(bgColor);
            if (_isHovered)
            {
                using var hoverPen = new Pen(activeAccent, Math.Max(1.5f, 1.5f * _currentDpi / 96f));
                using var hoverPath = GraphicsPaths.RoundedRect(new Rectangle(1, 1, Width - 3, Height - 3), Scale(7));
                g.DrawPath(hoverPen, hoverPath);
            }
        }
        else
        {
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            var radius = Scale(8);
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), radius);
            using var bgBrush = new SolidBrush(bgColor);
            g.FillPath(bgBrush, path);

            var borderColor = _isHovered ? activeAccent : _palette.Border;
            using var borderPen = new Pen(borderColor, Math.Max(1f, _currentDpi / 96f));
            using var borderPath = GraphicsPaths.RoundedRect(rect, radius);
            g.DrawPath(borderPen, borderPath);
        }

        var dotSize = Scale(8);
        var dotX = Scale(12);
        var dotY = (Height - dotSize) / 2;
        var dotColor = _isBusySwitching
            ? _palette.WarningDot
            : !_isHealthy
                ? _palette.WarningDot
                : _appTarget == SwitcherAppTarget.Antigravity
                    ? _palette.AccentAntigravity
                    : (_mode == CodexModeKind.CustomGateway ? _palette.AccentGateway : _palette.HealthyDot);
        using (var haloBrush = new SolidBrush(Color.FromArgb(44, dotColor)))
        {
            var haloPad = Scale(3);
            g.FillEllipse(haloBrush, dotX - haloPad, dotY - haloPad, dotSize + (haloPad * 2), dotSize + (haloPad * 2));
        }
        using (var dotBrush = new SolidBrush(dotColor))
        {
            g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
        }

        var font = GetBadgeFont(_currentDpi);
        var textLeft = dotX + dotSize + Scale(8);
        var chevronWidth = Scale(14);
        var textBounds = new Rectangle(
            textLeft,
            0,
            Math.Max(10, Width - textLeft - chevronWidth - Scale(8)),
            Height);
        UiTypography.DrawCrispText(
            g,
            _badgeText,
            font,
            textBounds,
            _palette.TextPrimary,
            bgColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        var cx = Width - Scale(13);
        var cy = Height / 2;
        var s = Math.Max(2, Scale(3));
        using var chevronPen = new Pen(_palette.TextSecondary, Math.Max(1.4f, 1.4f * _currentDpi / 96f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(chevronPen, cx - s, cy - (s / 2), cx, cy + (s / 2));
        g.DrawLine(chevronPen, cx, cy + (s / 2), cx + s, cy - (s / 2));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cachedFont?.Dispose();
            _cachedFont = null;
            Region?.Dispose();
            Region = null;
        }

        base.Dispose(disposing);
    }

    private void RebuildRoundedRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        var radius = (int)Math.Round(9 * _currentDpi / 96d, MidpointRounding.AwayFromZero);
        using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), radius);
        Region?.Dispose();
        Region = new Region(path);
    }

    private Font GetBadgeFont(uint dpi)
    {
        if (_cachedFont is not null && _cachedFontDpi == dpi)
        {
            return _cachedFont;
        }

        _cachedFont?.Dispose();
        _cachedFont = UiTypography.CreatePixelFont(12.5, bold: true, dpi);
        _cachedFontDpi = dpi;
        return _cachedFont;
    }
}
