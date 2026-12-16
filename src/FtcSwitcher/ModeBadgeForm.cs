using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

internal sealed class ModeBadgeForm : Form
{
    private const int WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000, WsExLayered = 0x00080000;
    private const int CsDropShadow = 0x00020000, WmMouseActivate = 0x0021, MaNoActivate = 3, WmEraseBkgnd = 0x0014, WmPaint = 0x000F;
    private const byte AcSrcOver = 0x00, AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct { public IntPtr Hdc; public bool FErase; public int RcLeft, RcTop, RcRight, RcBottom; public bool FRestore, FIncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[]? RgbReserved; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref NativeSize psize, IntPtr hdcSrc, ref NativePoint pprSrc, int crKey, ref BlendFunction pblend, int dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, ref PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    private SwitcherPalette _palette = SwitcherPalette.Current();
    private string _badgeText = "API · custom";
    private SwitcherAppTarget _appTarget = SwitcherAppTarget.Codex;
    private CodexModeKind _mode = CodexModeKind.CustomGateway;
    private BadgeVisualMode _visualMode = BadgeVisualMode.PillBar;
    private OrbMascotKind _mascot = OrbMascotKind.MochiCat;
    private double? _quotaPercent;
    private byte _opacityAlpha = 250;
    private bool _isHealthy = true, _isBusySwitching, _isHovered, _isToggleHovered, _mouseDown, _isDragging, _dwmRoundedApplied, _layeredActive;
    private uint _currentDpi = 96;
    private Point _dragStartCursorScreen, _dragStartFormLocation;
    private Rectangle _styleToggleRect;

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
    public event EventHandler? ToggleStyleRequested;

    public bool IsDragging => _isDragging;
    public SwitcherAppTarget CurrentAppTarget => _appTarget;
    public BadgeVisualMode VisualMode => _visualMode;
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExNoActivate;
            if (_visualMode == BadgeVisualMode.CuteOrb) cp.ExStyle |= WsExLayered;
            else cp.ClassStyle |= CsDropShadow;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SyncWindowChromeForMode();
        if (_visualMode == BadgeVisualMode.CuteOrb) RenderLayeredOrb();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && _visualMode == BadgeVisualMode.CuteOrb && IsHandleCreated)
            RenderLayeredOrb();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (_visualMode == BadgeVisualMode.CuteOrb) { if (IsHandleCreated) RenderLayeredOrb(); }
        else if (!_dwmRoundedApplied) RebuildRegion();
    }

    private void SyncWindowChromeForMode()
    {
        if (!IsHandleCreated) return;
        if (_visualMode == BadgeVisualMode.CuteOrb)
        {
            if (Region is not null) { Region.Dispose(); Region = null; }
            _dwmRoundedApplied = false;
            try
            {
                // Completely disable Win11 DWM non-client frame, corner, border, and rectangular shadow on transparent layered orb
                int ncDisabled = 1, noRound = 1, noBorder = unchecked((int)0xFFFFFFFE);
                _ = DwmSetWindowAttribute(Handle, 2, ref ncDisabled, sizeof(int));
                _ = DwmSetWindowAttribute(Handle, 33, ref noRound, sizeof(int));
                _ = DwmSetWindowAttribute(Handle, 34, ref noBorder, sizeof(int));
            }
            catch { }
            _layeredActive = true;
        }
        else
        {
            _layeredActive = false;
            try
            {
                int ncUsePolicy = 0;
                _ = DwmSetWindowAttribute(Handle, 2, ref ncUsePolicy, sizeof(int));
            }
            catch { }
            _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark, smallCorner: false);
            if (_dwmRoundedApplied && Region is not null) { Region.Dispose(); Region = null; }
            else if (!_dwmRoundedApplied) RebuildRegion();
        }
    }

    private int S(double dip) => (int)Math.Round(dip * _currentDpi / 96d, MidpointRounding.AwayFromZero);

    public void UpdateState(
        CodexModeKind mode,
        string badgeText,
        bool isHealthy,
        bool isBusySwitching,
        SwitcherPalette palette,
        uint dpi,
        SwitcherAppTarget appTarget = SwitcherAppTarget.Codex,
        BadgeVisualMode visualMode = BadgeVisualMode.PillBar,
        OrbMascotKind mascot = OrbMascotKind.MochiCat,
        double? quotaPercent = null,
        int opacityPercent = 98)
    {
        var effDpi = dpi == 0 ? 96u : dpi;
        var effText = isBusySwitching ? "切换中…" : badgeText;
        var nextAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(opacityPercent, 75, 100) * 2.55), 185, 255);
        var modeChanged = _visualMode != visualMode;
        var layoutChanged = modeChanged || !string.Equals(_badgeText, effText, StringComparison.Ordinal) || _currentDpi != effDpi;
        if (!layoutChanged && _appTarget == appTarget && _mode == mode && _isHealthy == isHealthy && _isBusySwitching == isBusySwitching
            && _palette == palette && _mascot == mascot && _quotaPercent == quotaPercent && _opacityAlpha == nextAlpha)
            return;

        _appTarget = appTarget;
        _mode = mode;
        _badgeText = effText;
        _isHealthy = isHealthy;
        _isBusySwitching = isBusySwitching;
        _palette = palette;
        _visualMode = visualMode;
        _mascot = mascot;
        _quotaPercent = quotaPercent;
        _opacityAlpha = nextAlpha;
        BackColor = palette.Surface;

        if (layoutChanged) UpdateMeasuredSize(effDpi);
        if (IsHandleCreated)
        {
            if (modeChanged)
            {
                // Recreate native HWND so CS_DROPSHADOW & WS_EX_LAYERED are cleanly applied from handle birth
                var wasVis = Visible;
                var savedLoc = Location;
                RecreateHandle();
                Location = savedLoc;
                if (wasVis && !Visible) Show();
            }
            else if (visualMode == BadgeVisualMode.PillBar)
            {
                SyncWindowChromeForMode();
            }

            if (visualMode == BadgeVisualMode.CuteOrb) RenderLayeredOrb();
            else Invalidate();
        }
    }

    public void UpdateMeasuredSize(uint dpi)
    {
        _currentDpi = dpi == 0 ? 96u : dpi;
        int w, h;
        if (_visualMode == BadgeVisualMode.CuteOrb)
        {
            w = S(76);
            h = S(80);
            _styleToggleRect = new Rectangle(w - S(20), S(1), S(19), S(19));
        }
        else
        {
            var font = UiPaintCache.PixelFont(12.2, true, _currentDpi);
            var textW = TextRenderer.MeasureText(_badgeText, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            w = Math.Clamp(S(12) + S(10) + S(7) + textW + S(24) + S(18) + S(8), S(142), S(284));
            h = S(30);
            _styleToggleRect = new Rectangle(w - S(42), S(4), S(22), h - S(8));
        }

        if (Size.Width != w || Size.Height != h)
        {
            Size = new Size(w, h);
            if (_visualMode == BadgeVisualMode.PillBar && !_dwmRoundedApplied) RebuildRegion();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        if (_visualMode == BadgeVisualMode.CuteOrb && _layeredActive)
        {
            if (m.Msg == WmEraseBkgnd) { m.Result = (IntPtr)1; return; }
            if (m.Msg == WmPaint)
            {
                BeginPaint(Handle, out var ps);
                EndPaint(Handle, ref ps);
                RenderLayeredOrb();
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!_isHovered) { _isHovered = true; Cursor = Cursors.Hand; RepaintCurrentMode(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_isHovered || _isToggleHovered) { _isHovered = false; _isToggleHovered = false; RepaintCurrentMode(); }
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
        if (!_mouseDown)
        {
            var tog = _styleToggleRect.Contains(e.Location);
            if (tog != _isToggleHovered) { _isToggleHovered = tog; RepaintCurrentMode(); }
            return;
        }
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
        if (wasDragging) { BadgeDragCompleted?.Invoke(this, Location); return; }
        if (_styleToggleRect.Contains(e.Location)) { ToggleStyleRequested?.Invoke(this, EventArgs.Empty); return; }
        if (ClientRectangle.Contains(e.Location)) BadgeClicked?.Invoke(this, EventArgs.Empty);
    }

    private void RepaintCurrentMode()
    {
        if (_visualMode == BadgeVisualMode.CuteOrb && _layeredActive && IsHandleCreated) RenderLayeredOrb();
        else Invalidate();
    }

    private Color ResolveAccent() => _appTarget == SwitcherAppTarget.Antigravity ? _palette.AccentAntigravity
        : (_mode == CodexModeKind.CustomGateway ? _palette.AccentGateway : _palette.AccentAccount);

    private string ResolveShortOrbChipText()
    {
        if (_isBusySwitching) return "…";
        if (_quotaPercent.HasValue) return _quotaPercent.Value is > 0 and < 1 ? "<1%" : $"{_quotaPercent.Value:0}%";
        if (_appTarget == SwitcherAppTarget.Codex && _mode == CodexModeKind.CustomGateway) return "API";
        return _isHealthy ? "OK" : "!";
    }

    private void RenderLayeredOrb()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            PaintOrbCanvas(g, Width, Height);
        }

        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBmp = IntPtr.Zero;
        var oldObj = IntPtr.Zero;
        try
        {
            hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            oldObj = SelectObject(memDc, hBmp);
            var sz = new NativeSize { Cx = Width, Cy = Height };
            var srcPt = new NativePoint { X = 0, Y = 0 };
            var blend = new BlendFunction { BlendOp = AcSrcOver, BlendFlags = 0, SourceConstantAlpha = _opacityAlpha, AlphaFormat = AcSrcAlpha };
            UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref sz, memDc, ref srcPt, 0, ref blend, UlwAlpha);
        }
        finally
        {
            if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_visualMode == BadgeVisualMode.CuteOrb)
        {
            PaintOrbCanvas(e.Graphics, Width, Height);
            return;
        }

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var bg = _isHovered ? _palette.SurfaceHover : _palette.Surface;
        var accent = ResolveAccent();

        if (_dwmRoundedApplied)
        {
            g.Clear(bg);
            if (_isHovered) UiPaintCache.DrawRounded(g, new Rectangle(1, 1, Width - 3, Height - 3), Color.Transparent, accent, S(7), Math.Max(1.4f, 1.4f * _currentDpi / 96f));
        }
        else
        {
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), bg, _isHovered ? accent : _palette.Border, S(10), Math.Max(1f, _currentDpi / 96f));
        }

        // Mini glowing status orb/ring on the left
        var dotSz = S(9);
        var dotX = S(11);
        var dotY = (Height - dotSz) / 2;
        var dotColor = _isBusySwitching || !_isHealthy ? _palette.WarningDot : UiRings.QuotaToneColor(_quotaPercent, accent, _palette);
        var halo = S(3);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(44, dotColor)), dotX - halo, dotY - halo, dotSz + halo * 2, dotSz + halo * 2);
        g.FillEllipse(UiPaintCache.Brush(dotColor), dotX, dotY, dotSz, dotSz);

        var textLeft = dotX + dotSz + S(8);
        var textBounds = new Rectangle(textLeft, 0, Math.Max(10, _styleToggleRect.Left - textLeft - S(4)), Height);
        UiTypography.DrawCrispText(g, _badgeText, UiPaintCache.PixelFont(12.2, true, _currentDpi), textBounds, _palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Cute 1-click "switch to Floating Orb" icon button right on the bar
        var togBg = _isToggleHovered ? _palette.GetSoftTint(accent) : Color.Transparent;
        if (_isToggleHovered) UiPaintCache.DrawRounded(g, _styleToggleRect, togBg, Color.FromArgb(90, accent), S(6));
        UiIcons.Orb(g, _styleToggleRect, _isToggleHovered ? accent : _palette.TextSecondary);

        UiIcons.ChevronDown(g, new Point(Width - S(12), Height / 2), _palette.TextSecondary, Math.Max(2.5f, 3f * _currentDpi / 96f));
    }

    internal void PaintOrbCanvas(Graphics g, int w, int h)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        var accent = ResolveAccent();
        var orbSize = Math.Min(w - S(20), h - S(24));
        var orbRect = new RectangleF((w - orbSize) / 2f, S(14), orbSize, orbSize);

        PaintOrbMascot(g, orbRect, _mascot, _quotaPercent, ResolveShortOrbChipText(), accent, _palette, _isHealthy, _isBusySwitching, _isHovered, _currentDpi);

        // On hover, show tiny pill-switch mini badge on top-right of the orb
        if (_isHovered)
        {
            var r = _styleToggleRect;
            var fill = _isToggleHovered ? accent : _palette.CardBackground;
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(240, fill)), r);
            g.DrawEllipse(UiPaintCache.Pen(_isToggleHovered ? Color.White : _palette.Border, 1.1f), r);
            UiIcons.Pill(g, r, _isToggleHovered ? Color.White : _palette.TextSecondary);
        }
    }

    public static void PaintOrbMascot(
        Graphics g,
        RectangleF orbRect,
        OrbMascotKind mascot,
        double? quotaPct,
        string shortChipText,
        Color accent,
        SwitcherPalette palette,
        bool healthy,
        bool busy,
        bool hovered,
        double dpi)
    {
        var scale = (float)(dpi / 96.0);
        var cx = orbRect.X + orbRect.Width / 2f;
        var cy = orbRect.Y + orbRect.Height / 2f;
        var rad = orbRect.Width / 2f;
        var ringColor = busy || !healthy ? palette.WarningDot : UiRings.QuotaToneColor(quotaPct, accent, palette);
        var shellLight = palette.IsDark ? SwitcherPalette.BlendColor(palette.CardBackground, accent, 0.20) : Color.White;
        var shellDeep = palette.IsDark ? palette.Surface : SwitcherPalette.BlendColor(palette.Surface, accent, 0.14);
        var earOuter = palette.IsDark ? SwitcherPalette.BlendColor(palette.CardBackground, accent, 0.34) : SwitcherPalette.BlendColor(Color.White, accent, 0.18);
        var earInner = Color.FromArgb(245, 255, 168, 198);

        // 1. Soft ambient circular drop shadow (subtle & smooth, blends naturally into any background)
        var shadowRect = new RectangleF(orbRect.X + 1.2f * scale, orbRect.Y + 3.2f * scale, orbRect.Width, orbRect.Height);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(palette.IsDark ? 64 : 26, 15, 23, 42)), shadowRect);

        // 2. Cute mascot ears behind the orb shell
        if (mascot == OrbMascotKind.MochiCat)
        {
            DrawCatEar(g, cx - rad * 0.62f, cy - rad * 0.52f, -1, rad * 0.42f, earOuter, earInner, ringColor);
            DrawCatEar(g, cx + rad * 0.62f, cy - rad * 0.52f, +1, rad * 0.42f, earOuter, earInner, ringColor);
        }
        else if (mascot == OrbMascotKind.StarBunny)
        {
            DrawBunnyEar(g, cx - rad * 0.42f, cy - rad * 1.02f, -15f, rad * 0.28f, rad * 0.72f, earOuter, earInner, ringColor);
            DrawBunnyEar(g, cx + rad * 0.42f, cy - rad * 1.02f, +15f, rad * 0.28f, rad * 0.72f, earOuter, earInner, ringColor);
        }
        else if (mascot == OrbMascotKind.HoneyBear)
        {
            var er = rad * 0.30f;
            DrawBearEar(g, cx - rad * 0.66f, cy - rad * 0.68f, er, earOuter, earInner, ringColor);
            DrawBearEar(g, cx + rad * 0.66f, cy - rad * 0.68f, er, earOuter, earInner, ringColor);
        }

        // 3. Soft pastel glass orb body
        using (var bodyGrad = new LinearGradientBrush(new PointF(orbRect.X, orbRect.Y), new PointF(orbRect.Right, orbRect.Bottom), shellLight, shellDeep))
            g.FillEllipse(bodyGrad, orbRect);

        // Subtle glass specular highlight at top
        var glossRect = new RectangleF(orbRect.X + rad * 0.34f, orbRect.Y + rad * 0.16f, rad * 1.32f, rad * 0.58f);
        using (var gloss = new LinearGradientBrush(glossRect, Color.FromArgb(palette.IsDark ? 52 : 165, Color.White), Color.FromArgb(0, Color.White), 90f))
            g.FillEllipse(gloss, glossRect);

        // 4. Outer Circular Quota Progress Ring
        var strokeW = Math.Max(3.2f, 3.8f * scale);
        var ringRect = RectangleF.Inflate(orbRect, -strokeW * 0.45f, -strokeW * 0.45f);
        var trackC = palette.IsDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(46, ringColor);
        g.DrawEllipse(UiPaintCache.Pen(trackC, strokeW), ringRect);
        var pct = quotaPct.HasValue ? Math.Clamp(quotaPct.Value, 0.0, 100.0) : (healthy ? 100.0 : 22.0);
        if (pct > 0.5)
        {
            var sweep = (float)(360.0 * pct / 100.0);
            if (hovered) g.DrawArc(UiPaintCache.Pen(Color.FromArgb(70, ringColor), strokeW + 3f, roundCap: true), ringRect, -90f, sweep);
            g.DrawArc(UiPaintCache.Pen(ringColor, strokeW, roundCap: true), ringRect, -90f, sweep);
        }

        // 5. Inner cute face or minimal ring percentage
        if (mascot == OrbMascotKind.MinimalRing)
        {
            var numFont = UiPaintCache.PixelFont(13.5, true, dpi);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(shortChipText, numFont, UiPaintCache.Brush(palette.TextPrimary), new RectangleF(orbRect.X, orbRect.Y - 1f, orbRect.Width, orbRect.Height), sf);
            return;
        }

        var faceInk = palette.IsDark ? Color.FromArgb(245, 248, 255) : Color.FromArgb(46, 52, 74);
        var eyeY = cy - rad * 0.14f;
        var eyeDx = rad * 0.30f;
        var isLow = !healthy || (quotaPct.HasValue && quotaPct.Value <= 15.0);

        // Rosy blush cheeks
        var blushC = Color.FromArgb(palette.IsDark ? 120 : 145, 255, 138, 174);
        var blushW = rad * 0.28f;
        var blushH = rad * 0.16f;
        g.FillEllipse(UiPaintCache.Brush(blushC), cx - eyeDx - blushW * 0.72f, eyeY + rad * 0.15f, blushW, blushH);
        g.FillEllipse(UiPaintCache.Brush(blushC), cx + eyeDx - blushW * 0.28f, eyeY + rad * 0.15f, blushW, blushH);

        // Expressive kawaii eyes
        if (isLow)
        {
            // Sleepy / low-quota cute eyes (> <) + little sweatdrop
            var p = UiPaintCache.Pen(faceInk, Math.Max(1.5f, 1.7f * scale), roundCap: true);
            g.DrawLine(p, cx - eyeDx - 3f * scale, eyeY, cx - eyeDx + 2.5f * scale, eyeY + 1.4f * scale);
            g.DrawLine(p, cx + eyeDx + 3f * scale, eyeY, cx + eyeDx - 2.5f * scale, eyeY + 1.4f * scale);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 56, 189, 248)), cx + rad * 0.44f, eyeY - rad * 0.28f, 4.2f * scale, 5.8f * scale);
        }
        else if (hovered || (quotaPct.HasValue && quotaPct.Value >= 80.0))
        {
            // Happy smiling crescent eyes ◠ ◠
            var p = UiPaintCache.Pen(faceInk, Math.Max(1.7f, 1.9f * scale), roundCap: true);
            var ew = 6.2f * scale;
            var eh = 5.4f * scale;
            g.DrawArc(p, cx - eyeDx - ew / 2f, eyeY - eh / 2f, ew, eh, 195f, 150f);
            g.DrawArc(p, cx + eyeDx - ew / 2f, eyeY - eh / 2f, ew, eh, 195f, 150f);
        }
        else
        {
            // Bright sparkly round eyes
            var er = 2.6f * scale;
            g.FillEllipse(UiPaintCache.Brush(faceInk), cx - eyeDx - er, eyeY - er, er * 2, er * 2);
            g.FillEllipse(UiPaintCache.Brush(faceInk), cx + eyeDx - er, eyeY - er, er * 2, er * 2);
            g.FillEllipse(UiPaintCache.Brush(Color.White), cx - eyeDx - er * 0.45f, eyeY - er * 0.65f, er * 0.8f, er * 0.8f);
            g.FillEllipse(UiPaintCache.Brush(Color.White), cx + eyeDx - er * 0.45f, eyeY - er * 0.65f, er * 0.8f, er * 0.8f);
        }

        // Cute tiny nose & ω mouth
        if (mascot == OrbMascotKind.HoneyBear)
        {
            var snoutW = rad * 0.42f;
            var snoutH = rad * 0.28f;
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(palette.IsDark ? 60 : 185, 255, 241, 224)), cx - snoutW / 2f, eyeY + rad * 0.08f, snoutW, snoutH);
            g.FillEllipse(UiPaintCache.Brush(faceInk), cx - 2.0f * scale, eyeY + rad * 0.13f, 4.0f * scale, 2.8f * scale);
        }
        else
        {
            var mp = UiPaintCache.Pen(faceInk, Math.Max(1.3f, 1.45f * scale), roundCap: true);
            var my = eyeY + rad * 0.14f;
            g.DrawArc(mp, cx - 4.2f * scale, my - 1.2f * scale, 4.2f * scale, 3.8f * scale, 15f, 155f);
            g.DrawArc(mp, cx, my - 1.2f * scale, 4.2f * scale, 3.8f * scale, 10f, 155f);
        }

        // 6. Crisp floating percentage chin pill right at the bottom of the orb
        var chipW = Math.Max(orbRect.Width * 0.64f, 34f * scale);
        var chipH = 15.5f * scale;
        var chipRect = new Rectangle((int)Math.Round(cx - chipW / 2f), (int)Math.Round(orbRect.Bottom - chipH * 0.62f), (int)Math.Round(chipW), (int)Math.Round(chipH));
        UiPaintCache.DrawRounded(g, chipRect, ringColor, Color.FromArgb(220, Color.White), (int)(chipH / 2f), Math.Max(1f, 1.2f * scale));
        using var chipSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(shortChipText, UiPaintCache.PixelFont(9.5, true, dpi), UiPaintCache.Brush(Color.White), chipRect, chipSf);
    }

    private static void DrawCatEar(Graphics g, float baseX, float baseY, int dir, float size, Color outer, Color inner, Color stroke)
    {
        using var p = new GraphicsPath();
        var tip = new PointF(baseX + dir * size * 0.25f, baseY - size * 0.92f);
        var p1 = new PointF(baseX - dir * size * 0.42f, baseY + size * 0.12f);
        var p2 = new PointF(baseX + dir * size * 0.48f, baseY + size * 0.24f);
        p.AddPolygon([tip, p1, p2]);
        g.FillPath(UiPaintCache.Brush(outer), p);
        g.DrawPath(UiPaintCache.Pen(Color.FromArgb(145, stroke), 1.4f, roundCap: true), p);
        using var inp = new GraphicsPath();
        inp.AddPolygon([
            new PointF(baseX + dir * size * 0.20f, baseY - size * 0.56f),
            new PointF(baseX - dir * size * 0.18f, baseY + size * 0.04f),
            new PointF(baseX + dir * size * 0.28f, baseY + size * 0.10f)
        ]);
        g.FillPath(UiPaintCache.Brush(inner), inp);
    }

    private static void DrawBunnyEar(Graphics g, float cx, float cy, float angleDeg, float w, float h, Color outer, Color inner, Color stroke)
    {
        var st = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        var r = new RectangleF(-w / 2f, -h * 0.42f, w, h);
        g.FillEllipse(UiPaintCache.Brush(outer), r);
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, stroke), 1.3f), r);
        var ir = RectangleF.Inflate(r, -w * 0.25f, -h * 0.20f);
        g.FillEllipse(UiPaintCache.Brush(inner), ir);
        g.Restore(st);
    }

    private static void DrawBearEar(Graphics g, float cx, float cy, float rad, Color outer, Color inner, Color stroke)
    {
        var r = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
        g.FillEllipse(UiPaintCache.Brush(outer), r);
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, stroke), 1.3f), r);
        var ir = RectangleF.Inflate(r, -rad * 0.42f, -rad * 0.42f);
        g.FillEllipse(UiPaintCache.Brush(inner), ir);
    }

    private void RebuildRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), S(11));
        Region?.Dispose();
        Region = new Region(path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Region?.Dispose(); Region = null; }
        base.Dispose(disposing);
    }
}
