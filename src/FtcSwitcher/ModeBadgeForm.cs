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
    private AvatarRecipe? _customAvatar;
    private string? _customAvatarCode;
    private double? _quotaPercent;
    private byte _opacityAlpha = 250;
    private bool _isHealthy = true, _isBusySwitching, _isHovered, _isToggleHovered, _mouseDown, _isDragging, _dwmRoundedApplied, _layeredActive;
    private uint _currentDpi = 96;
    private Point _dragStartCursorScreen, _dragStartFormLocation;
    private Rectangle _styleToggleRect;

    // Smooth micro-animation state (zero idle CPU via UiMotionClock)
    private float _hoverT, _toggleHoverT, _scale = 1f, _scaleVel, _blinkT, _blinkPhase, _busyAngle, _orbAnimTimeSec;
    private float _orbTiltX, _orbTiltY, _orbTargetTiltX, _orbTargetTiltY;
    private float _bounceY, _bounceVel, _haloFlashT, _thinkingFrameAccum;
    private Color _haloFlashColor = Color.FromArgb(16, 185, 129);
    private CompanionLiveState _companionState = CompanionLiveState.Idle;
    private double? _displayQuotaPct;
    private bool _isBlinking, _rightMouseDown, _radialWheelTriggered;
    private Point _rightDownScreen;
    private readonly System.Windows.Forms.Timer _blinkScheduleTimer = new() { Interval = 4300 };
    private readonly System.Windows.Forms.Timer _radialHoldTimer = new() { Interval = 165 };
    private Bitmap? _orbBackBuffer;

    public ModeBadgeForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = _palette.Surface;
        _blinkScheduleTimer.Tick += (_, _) => TriggerMascotBlink();
        _radialHoldTimer.Tick += (_, _) =>
        {
            _radialHoldTimer.Stop();
            if (_rightMouseDown && !_radialWheelTriggered && _visualMode == BadgeVisualMode.CuteOrb)
            {
                _radialWheelTriggered = true;
                var center = new Point(Left + Width / 2, Top + Height / 2);
                RadialWheelRequested?.Invoke(this, center);
            }
        };
        UpdateMeasuredSize(96);
    }

    public event EventHandler? BadgeClicked;
    public event EventHandler<Point>? BadgeRightClicked;
    public event EventHandler<Point>? RadialWheelRequested;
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
        SyncBlinkTimer();
        if (Visible && _visualMode == BadgeVisualMode.CuteOrb && IsHandleCreated)
            RenderLayeredOrb();
    }

    private void SyncBlinkTimer()
    {
        var shouldBlink = Visible
            && _visualMode == BadgeVisualMode.CuteOrb
            && _mascot != OrbMascotKind.MinimalRing
            && (_mascot != OrbMascotKind.CustomAvatar || (_customAvatar?.EnableBlink != false && _customAvatar?.IsAnimePortrait != true))
            && !IsDisposed;
        if (shouldBlink && !_blinkScheduleTimer.Enabled) _blinkScheduleTimer.Start();
        else if (!shouldBlink && _blinkScheduleTimer.Enabled) _blinkScheduleTimer.Stop();
    }

    private void TriggerMascotBlink()
    {
        if (IsDisposed || !Visible || _visualMode != BadgeVisualMode.CuteOrb || _isDragging) return;
        _isBlinking = true;
        _blinkPhase = 0f;
        _blinkScheduleTimer.Interval = Random.Shared.Next(3600, 5800);
        RequestMotion();
    }

    private void RequestMotion()
    {
        if (IsDisposed || !IsHandleCreated) return;
        UiMotionClock.Request(this, StepMotion);
    }

    public void SetCompanionLiveState(CompanionLiveState state)
    {
        if (_companionState == state) return;
        _companionState = state;
        if (state == CompanionLiveState.AiThinking && Visible && _visualMode == BadgeVisualMode.CuteOrb)
            RequestMotion();
        else if (Visible && IsHandleCreated)
            RepaintCurrentMode();
    }

    public void TriggerCompanionBounce(Color? flashColor = null)
    {
        if (IsDisposed || !Visible) return;
        _bounceVel = -78f;
        _scaleVel += 1.4f;
        if (flashColor.HasValue)
        {
            _haloFlashColor = flashColor.Value;
            _haloFlashT = 1f;
        }
        RequestMotion();
    }

    private bool StepMotion(float dt)
    {
        if (IsDisposed || !IsHandleCreated) return false;
        var alive = false;
        var needRepaint = false;
        if (UiMotion.Damp(ref _hoverT, _isHovered ? 1f : 0f, 15f, dt)) { alive = true; needRepaint = true; }
        if (UiMotion.Damp(ref _toggleHoverT, _isToggleHovered ? 1f : 0f, 18f, dt)) { alive = true; needRepaint = true; }
        if (UiMotion.Damp(ref _orbTiltX, _orbTargetTiltX, 14f, dt)) { alive = true; needRepaint = true; }
        if (UiMotion.Damp(ref _orbTiltY, _orbTargetTiltY, 14f, dt)) { alive = true; needRepaint = true; }
        if (UiMotion.Spring(ref _bounceY, ref _bounceVel, 0f, 320f, 16f, dt, 0.08f)) { alive = true; needRepaint = true; }
        if (_haloFlashT > 0.005f)
        {
            _haloFlashT = MathF.Max(0f, _haloFlashT - dt * 0.92f);
            alive = true;
            needRepaint = true;
        }

        if (_visualMode == BadgeVisualMode.CuteOrb && (_isHovered || _isBusySwitching || _companionState == CompanionLiveState.AiThinking))
        {
            _orbAnimTimeSec += dt;
            if (_orbAnimTimeSec > 3600f) _orbAnimTimeSec -= 3600f;
            if (_isHovered || _isBusySwitching)
            {
                needRepaint = true;
            }
            else
            {
                // Gentle ~24Hz breathing halo cadence while AI is thinking (ultra-low background CPU!)
                _thinkingFrameAccum += dt;
                if (_thinkingFrameAccum >= 0.042f)
                {
                    _thinkingFrameAccum = 0f;
                    needRepaint = true;
                }
            }
            alive = true;
        }

        var targetScale = _mouseDown && !_isDragging ? 0.92f : (_isHovered ? 1.06f : 1f);
        if (UiMotion.Spring(ref _scale, ref _scaleVel, targetScale, 340f, 18f, dt, 0.0015f)) { alive = true; needRepaint = true; }

        if (_quotaPercent.HasValue && _displayQuotaPct.HasValue)
        {
            var cur = (float)_displayQuotaPct.Value;
            if (UiMotion.Damp(ref cur, (float)_quotaPercent.Value, 9f, dt, 0.08f))
            {
                _displayQuotaPct = cur;
                alive = true;
                needRepaint = true;
            }
            else
            {
                _displayQuotaPct = _quotaPercent.Value;
            }
        }

        if (_isBlinking)
        {
            _blinkPhase += dt / 0.17f;
            if (_blinkPhase >= 1f)
            {
                _isBlinking = false;
                _blinkPhase = 0f;
                _blinkT = 0f;
            }
            else
            {
                _blinkT = MathF.Sin(_blinkPhase * MathF.PI);
                alive = true;
            }
            needRepaint = true;
        }

        if (_isBusySwitching)
        {
            _busyAngle = (_busyAngle + 300f * dt) % 360f;
            alive = true;
            needRepaint = true;
        }

        if (needRepaint) RepaintCurrentMode();
        return alive;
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

    private bool IsNakedEye4DOrbActive() =>
        _visualMode == BadgeVisualMode.CuteOrb
        && _mascot == OrbMascotKind.CustomAvatar
        && _customAvatar?.IsAnimePortrait == true
        && AnimePortrait3DEngine.IsNakedEye4DStyle(_customAvatar.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D);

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
        int opacityPercent = 98,
        AvatarRecipe? customAvatar = null)
    {
        var effDpi = dpi == 0 ? 96u : dpi;
        var effText = isBusySwitching ? "切换中…" : badgeText;
        var nextAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(opacityPercent, 75, 100) * 2.55), 185, 255);
        var nextAvatarCode = mascot == OrbMascotKind.CustomAvatar && customAvatar is not null ? AvatarCodeCodec.Encode(customAvatar) : null;
        var prev4D = IsNakedEye4DOrbActive();
        var next4D = visualMode == BadgeVisualMode.CuteOrb && mascot == OrbMascotKind.CustomAvatar && customAvatar?.IsAnimePortrait == true
            && AnimePortrait3DEngine.IsNakedEye4DStyle(customAvatar.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D);
        var modeChanged = _visualMode != visualMode;
        var layoutChanged = modeChanged || prev4D != next4D || !string.Equals(_badgeText, effText, StringComparison.Ordinal) || _currentDpi != effDpi;
        if (!layoutChanged && _appTarget == appTarget && _mode == mode && _isHealthy == isHealthy && _isBusySwitching == isBusySwitching
            && _palette == palette && _mascot == mascot && _quotaPercent == quotaPercent && _opacityAlpha == nextAlpha
            && string.Equals(_customAvatarCode, nextAvatarCode, StringComparison.Ordinal))
            return;

        var prevQuota = _quotaPercent;
        _appTarget = appTarget;
        _mode = mode;
        _badgeText = effText;
        _isHealthy = isHealthy;
        _isBusySwitching = isBusySwitching;
        _palette = palette;
        _visualMode = visualMode;
        _mascot = mascot;
        _customAvatar = customAvatar?.Clone();
        _customAvatarCode = nextAvatarCode;
        AnimePortraitLibrary.SetActiveBackgroundPortrait(mascot == OrbMascotKind.CustomAvatar && _customAvatar?.IsAnimePortrait == true ? _customAvatar.PortraitId : null);
        _quotaPercent = quotaPercent;
        _opacityAlpha = nextAlpha;
        BackColor = palette.Surface;
        if (!quotaPercent.HasValue || !_displayQuotaPct.HasValue || !Visible || !IsHandleCreated)
            _displayQuotaPct = quotaPercent;

        if (layoutChanged) UpdateMeasuredSize(effDpi);
        SyncBlinkTimer();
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
                _scale = 0.86f;
                _scaleVel = 0f;
                RequestMotion();
            }
            else if (visualMode == BadgeVisualMode.PillBar)
            {
                SyncWindowChromeForMode();
            }

            if (_isBusySwitching || (prevQuota.HasValue && quotaPercent.HasValue && Math.Abs(prevQuota.Value - quotaPercent.Value) > 0.2))
                RequestMotion();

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
            if (IsNakedEye4DOrbActive())
            {
                w = S(90);
                h = S(94);
            }
            else
            {
                w = S(76);
                h = S(80);
            }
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
        if (!_isHovered) { _isHovered = true; Cursor = Cursors.Hand; RequestMotion(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _orbTargetTiltX = 0f;
        _orbTargetTiltY = 0f;
        if (_isHovered || _isToggleHovered || MathF.Abs(_orbTiltX) > 0.01f || MathF.Abs(_orbTiltY) > 0.01f)
        {
            _isHovered = false;
            _isToggleHovered = false;
            RequestMotion();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right && _visualMode == BadgeVisualMode.CuteOrb)
        {
            _rightMouseDown = true;
            _radialWheelTriggered = false;
            _rightDownScreen = PointToScreen(e.Location);
            _radialHoldTimer.Stop();
            _radialHoldTimer.Start();
            return;
        }
        if (e.Button == MouseButtons.Middle && _visualMode == BadgeVisualMode.CuteOrb)
        {
            RadialWheelRequested?.Invoke(this, new Point(Left + Width / 2, Top + Height / 2));
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _mouseDown = true; _isDragging = false;
        _dragStartCursorScreen = PointToScreen(e.Location);
        _dragStartFormLocation = Location;
        Capture = true;
        RequestMotion();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_rightMouseDown && !_radialWheelTriggered && _visualMode == BadgeVisualMode.CuteOrb)
        {
            var cur = PointToScreen(e.Location);
            if (Math.Abs(cur.X - _rightDownScreen.X) >= 8 || Math.Abs(cur.Y - _rightDownScreen.Y) >= 8)
            {
                _radialHoldTimer.Stop();
                _radialWheelTriggered = true;
                RadialWheelRequested?.Invoke(this, new Point(Left + Width / 2, Top + Height / 2));
                return;
            }
        }
        if (!_mouseDown)
        {
            var needMotion = false;
            var tog = _styleToggleRect.Contains(e.Location);
            if (tog != _isToggleHovered) { _isToggleHovered = tog; needMotion = true; }
            if (_visualMode == BadgeVisualMode.CuteOrb && _mascot == OrbMascotKind.CustomAvatar && _customAvatar?.IsAnimePortrait == true)
            {
                var ntx = Math.Clamp((e.X - Width / 2f) / MathF.Max(1f, Width * 0.42f), -1f, 1f);
                var nty = Math.Clamp((e.Y - Height / 2f) / MathF.Max(1f, Height * 0.42f), -1f, 1f);
                if (MathF.Abs(ntx - _orbTargetTiltX) > 0.02f || MathF.Abs(nty - _orbTargetTiltY) > 0.02f)
                {
                    _orbTargetTiltX = ntx;
                    _orbTargetTiltY = nty;
                    needMotion = true;
                }
            }
            if (needMotion) RequestMotion();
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
        if (e.Button == MouseButtons.Right)
        {
            _radialHoldTimer.Stop();
            var triggeredWheel = _radialWheelTriggered;
            _rightMouseDown = false;
            _radialWheelTriggered = false;
            if (!triggeredWheel) BadgeRightClicked?.Invoke(this, screenPt);
            return;
        }
        if (e.Button != MouseButtons.Left || !_mouseDown) return;

        var wasDragging = _isDragging;
        _mouseDown = false; _isDragging = false; Capture = false; Cursor = Cursors.Hand;
        RequestMotion();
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
        if (_orbBackBuffer is null || _orbBackBuffer.Width != Width || _orbBackBuffer.Height != Height)
        {
            _orbBackBuffer?.Dispose();
            _orbBackBuffer = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        }
        using (var g = Graphics.FromImage(_orbBackBuffer))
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
            hBmp = _orbBackBuffer.GetHbitmap(Color.FromArgb(0));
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

        var bg = UiMotion.LerpColor(_palette.Surface, _palette.SurfaceHover, _hoverT);
        var accent = ResolveAccent();

        if (_dwmRoundedApplied)
        {
            g.Clear(bg);
            if (_hoverT > 0.02f) UiPaintCache.DrawRounded(g, new Rectangle(1, 1, Width - 3, Height - 3), Color.Transparent, Color.FromArgb((int)MathF.Round(255 * _hoverT), accent), S(7), Math.Max(1.4f, 1.4f * _currentDpi / 96f));
        }
        else
        {
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), bg, UiMotion.LerpColor(_palette.Border, accent, _hoverT), S(10), Math.Max(1f, _currentDpi / 96f));
        }

        // Mini glowing status orb/ring on the left
        var dotSz = S(9);
        var dotX = S(11);
        var dotY = (Height - dotSz) / 2;
        var dotColor = _isBusySwitching || !_isHealthy ? _palette.WarningDot : UiRings.QuotaToneColor(_quotaPercent, accent, _palette);
        var halo = S(3);
        var haloAlpha = _isBusySwitching ? (int)(36 + 54 * (0.5f + 0.5f * MathF.Sin(_busyAngle * MathF.PI / 180f))) : (int)(44 + 28 * _hoverT);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(haloAlpha, dotColor)), dotX - halo, dotY - halo, dotSz + halo * 2, dotSz + halo * 2);
        g.FillEllipse(UiPaintCache.Brush(dotColor), dotX, dotY, dotSz, dotSz);

        var textLeft = dotX + dotSz + S(8);
        var textBounds = new Rectangle(textLeft, 0, Math.Max(10, _styleToggleRect.Left - textLeft - S(4)), Height);
        UiTypography.DrawCrispText(g, _badgeText, UiPaintCache.PixelFont(12.2, true, _currentDpi), textBounds, _palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Cute 1-click "switch to Floating Orb" icon button right on the bar
        if (_toggleHoverT > 0.02f)
        {
            var togTint = _palette.GetSoftTint(accent);
            UiPaintCache.DrawRounded(g, _styleToggleRect, Color.FromArgb((int)MathF.Round(255 * _toggleHoverT), togTint), Color.FromArgb((int)MathF.Round(95 * _toggleHoverT), accent), S(6));
        }
        UiIcons.Orb(g, _styleToggleRect, UiMotion.LerpColor(_palette.TextSecondary, accent, _toggleHoverT));

        UiIcons.ChevronDown(g, new Point(Width - S(12), Height / 2), UiMotion.LerpColor(_palette.TextSecondary, accent, _hoverT * 0.6f), Math.Max(2.5f, 3f * _currentDpi / 96f));
    }

    internal void PaintOrbCanvas(Graphics g, int w, int h)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        var accent = _haloFlashT > 0.02f ? UiMotion.LerpColor(ResolveAccent(), _haloFlashColor, _haloFlashT) : ResolveAccent();
        var isCustom = _mascot == OrbMascotKind.CustomAvatar && _customAvatar is not null;
        var isNakedEye4D = IsNakedEye4DOrbActive();
        var baseOrbSize = isNakedEye4D ? Math.Min(w - S(28), h - S(32)) : (isCustom ? Math.Min(w - S(22), h - S(26)) : Math.Min(w - S(20), h - S(24)));
        var orbSize = baseOrbSize * Math.Clamp(_scale, 0.85f, 1.12f);
        var hoverLift = _hoverT * S(1.6) - Math.Clamp(_bounceY, -7f, 4f) * (_currentDpi / 96f);
        var topOffset = isNakedEye4D ? S(18) : S(14);
        var orbRect = new RectangleF((w - orbSize) / 2f, topOffset + (baseOrbSize - orbSize) / 2f - hoverLift, orbSize, orbSize);
        var shownPct = _displayQuotaPct ?? _quotaPercent;
        var liveAnimTime = _companionState == CompanionLiveState.AiThinking ? MathF.Max(0.05f, _orbAnimTimeSec) : _orbAnimTimeSec;

        if (isCustom)
            AvatarRenderer.PaintAvatarOrb(g, orbRect, _customAvatar!, shownPct, ResolveShortOrbChipText(), accent, _palette, _isHealthy, _isBusySwitching, _isHovered || _hoverT > 0.35f, _currentDpi, _blinkT, _busyAngle, _hoverT,
                onPortraitAsyncLoaded: () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(RenderLayeredOrb); },
                tiltX: _orbTiltX, tiltY: _orbTiltY, animTimeSec: liveAnimTime);
        else
            PaintOrbMascot(g, orbRect, _mascot, shownPct, ResolveShortOrbChipText(), accent, _palette, _isHealthy, _isBusySwitching, _isHovered || _hoverT > 0.35f, _currentDpi, _blinkT, _busyAngle, _hoverT);

        // Smoothly fade in tiny pill-switch mini badge on top-right of the orb while hovered
        if (_hoverT > 0.04f)
        {
            var r = _styleToggleRect;
            var alpha = (int)MathF.Round(240f * _hoverT);
            var fill = UiMotion.LerpColor(_palette.CardBackground, accent, _toggleHoverT);
            var border = UiMotion.LerpColor(_palette.Border, Color.White, _toggleHoverT);
            var iconC = UiMotion.LerpColor(_palette.TextSecondary, Color.White, _toggleHoverT);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(alpha, fill)), r);
            g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(alpha, border), 1.1f), r);
            UiIcons.Pill(g, r, Color.FromArgb(alpha, iconC));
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
        double dpi,
        float blinkT = 0f,
        float busyAngleDeg = 0f,
        float hoverT = 0f)
    {
        var scale = (float)(dpi / 96.0);
        var cx = orbRect.X + orbRect.Width / 2f;
        var cy = orbRect.Y + orbRect.Height / 2f;
        var rad = orbRect.Width / 2f;
        var effHover = MathF.Max(hoverT, hovered ? 1f : 0f);
        var ringColor = busy || !healthy ? palette.WarningDot : UiRings.QuotaToneColor(quotaPct, accent, palette);
        var shellLight = palette.IsDark ? SwitcherPalette.BlendColor(palette.CardBackground, accent, 0.20) : Color.White;
        var shellDeep = palette.IsDark ? palette.Surface : SwitcherPalette.BlendColor(palette.Surface, accent, 0.14);
        var earOuter = palette.IsDark ? SwitcherPalette.BlendColor(palette.CardBackground, accent, 0.34) : SwitcherPalette.BlendColor(Color.White, accent, 0.18);
        var earInner = Color.FromArgb(245, 255, 168, 198);

        // 1. Soft ambient circular drop shadow (subtle & smooth, blends naturally into any background)
        var shadowRect = new RectangleF(orbRect.X + 1.2f * scale, orbRect.Y + (3.2f + effHover * 1.4f) * scale, orbRect.Width, orbRect.Height);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(palette.IsDark ? 64 : (int)(26 + effHover * 12), 15, 23, 42)), shadowRect);

        // 2. Cute mascot ears behind the orb shell (subtle playful perk-up on hover!)
        var earLift = effHover * 1.4f * scale;
        if (mascot == OrbMascotKind.MochiCat)
        {
            DrawCatEar(g, cx - rad * 0.62f, cy - rad * 0.52f - earLift, -1, rad * 0.42f, earOuter, earInner, ringColor);
            DrawCatEar(g, cx + rad * 0.62f, cy - rad * 0.52f - earLift, +1, rad * 0.42f, earOuter, earInner, ringColor);
        }
        else if (mascot == OrbMascotKind.StarBunny)
        {
            var wiggle = effHover * 4.5f;
            DrawBunnyEar(g, cx - rad * 0.42f, cy - rad * 1.02f - earLift, -15f - wiggle, rad * 0.28f, rad * 0.72f, earOuter, earInner, ringColor);
            DrawBunnyEar(g, cx + rad * 0.42f, cy - rad * 1.02f - earLift, +15f + wiggle, rad * 0.28f, rad * 0.72f, earOuter, earInner, ringColor);
        }
        else if (mascot == OrbMascotKind.HoneyBear)
        {
            var er = rad * 0.30f;
            DrawBearEar(g, cx - rad * 0.66f, cy - rad * 0.68f - earLift, er, earOuter, earInner, ringColor);
            DrawBearEar(g, cx + rad * 0.66f, cy - rad * 0.68f - earLift, er, earOuter, earInner, ringColor);
        }

        // 3. Soft pastel glass orb body
        using (var bodyGrad = new LinearGradientBrush(new PointF(orbRect.X, orbRect.Y), new PointF(orbRect.Right, orbRect.Bottom), shellLight, shellDeep))
            g.FillEllipse(bodyGrad, orbRect);

        // Subtle glass specular highlight at top
        var glossRect = new RectangleF(orbRect.X + rad * 0.34f, orbRect.Y + rad * 0.16f, rad * 1.32f, rad * 0.58f);
        using (var gloss = new LinearGradientBrush(glossRect, Color.FromArgb(palette.IsDark ? 52 : 165, Color.White), Color.FromArgb(0, Color.White), 90f))
            g.FillEllipse(gloss, glossRect);

        // 4. Outer Circular Quota Progress Ring (+ orbital shimmer when switching/busy!)
        var strokeW = Math.Max(3.2f, 3.8f * scale);
        var ringRect = RectangleF.Inflate(orbRect, -strokeW * 0.45f, -strokeW * 0.45f);
        var trackC = palette.IsDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(46, ringColor);
        g.DrawEllipse(UiPaintCache.Pen(trackC, strokeW), ringRect);
        if (busy)
        {
            g.DrawArc(UiPaintCache.Pen(Color.FromArgb(72, ringColor), strokeW + 2.8f, roundCap: true), ringRect, busyAngleDeg - 90f, 110f);
            g.DrawArc(UiPaintCache.Pen(ringColor, strokeW, roundCap: true), ringRect, busyAngleDeg - 90f, 110f);
        }
        else
        {
            var pct = quotaPct.HasValue ? Math.Clamp(quotaPct.Value, 0.0, 100.0) : (healthy ? 100.0 : 22.0);
            if (pct > 0.5)
            {
                var sweep = (float)(360.0 * pct / 100.0);
                if (effHover > 0.05f) g.DrawArc(UiPaintCache.Pen(Color.FromArgb((int)(78 * effHover), ringColor), strokeW + 3.2f, roundCap: true), ringRect, -90f, sweep);
                g.DrawArc(UiPaintCache.Pen(ringColor, strokeW, roundCap: true), ringRect, -90f, sweep);
            }
        }

        // 5. Inner cute face or minimal ring percentage
        if (mascot == OrbMascotKind.MinimalRing)
        {
            var numFont = UiPaintCache.NumericBadgeFont(Math.Clamp(orbRect.Width * 0.23 * 96.0 / Math.Max(96.0, dpi), 10.0, 16.0), dpi);
            UiTypography.DrawLayeredAlphaText(g, shortChipText, numFont, new RectangleF(orbRect.X, orbRect.Y - 1f, orbRect.Width, orbRect.Height), palette.TextPrimary, addContrastShadow: false);
            return;
        }

        var faceInk = palette.IsDark ? Color.FromArgb(245, 248, 255) : Color.FromArgb(46, 52, 74);
        var eyeY = cy - rad * 0.14f;
        var eyeDx = rad * 0.30f;
        var isLow = !healthy || (quotaPct.HasValue && quotaPct.Value <= 15.0);

        // Rosy blush cheeks (glow warmer on hover!)
        var blushA = Math.Clamp((int)MathF.Round((palette.IsDark ? 120f : 145f) + effHover * 55f), 0, 235);
        var blushC = Color.FromArgb(blushA, 255, 132, 172);
        var blushW = rad * (0.28f + effHover * 0.04f);
        var blushH = rad * 0.16f;
        g.FillEllipse(UiPaintCache.Brush(blushC), cx - eyeDx - blushW * 0.72f, eyeY + rad * 0.15f, blushW, blushH);
        g.FillEllipse(UiPaintCache.Brush(blushC), cx + eyeDx - blushW * 0.28f, eyeY + rad * 0.15f, blushW, blushH);

        // Expressive kawaii eyes (with natural periodic blinking!)
        if (blinkT > 0.55f)
        {
            // Mid-blink closed kawaii lashes — —
            var p = UiPaintCache.Pen(faceInk, Math.Max(1.6f, 1.8f * scale), roundCap: true);
            g.DrawLine(p, cx - eyeDx - 3.2f * scale, eyeY + 0.5f * scale, cx - eyeDx + 3.2f * scale, eyeY + 0.5f * scale);
            g.DrawLine(p, cx + eyeDx - 3.2f * scale, eyeY + 0.5f * scale, cx + eyeDx + 3.2f * scale, eyeY + 0.5f * scale);
        }
        else if (isLow)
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
            var eh = (5.4f * (1f - blinkT * 0.7f)) * scale;
            g.DrawArc(p, cx - eyeDx - ew / 2f, eyeY - eh / 2f, ew, MathF.Max(1.2f, eh), 195f, 150f);
            g.DrawArc(p, cx + eyeDx - ew / 2f, eyeY - eh / 2f, ew, MathF.Max(1.2f, eh), 195f, 150f);
        }
        else
        {
            // Bright sparkly round eyes (squish vertically as blink starts)
            var er = 2.6f * scale;
            var eh = MathF.Max(1.2f, er * 2f * (1f - blinkT * 0.82f));
            g.FillEllipse(UiPaintCache.Brush(faceInk), cx - eyeDx - er, eyeY - eh / 2f, er * 2, eh);
            g.FillEllipse(UiPaintCache.Brush(faceInk), cx + eyeDx - er, eyeY - eh / 2f, er * 2, eh);
            if (blinkT < 0.25f)
            {
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx - eyeDx - er * 0.45f, eyeY - er * 0.65f, er * 0.8f, er * 0.8f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx + eyeDx - er * 0.45f, eyeY - er * 0.65f, er * 0.8f, er * 0.8f);
            }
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
        var chipH = Math.Clamp(orbRect.Width * 0.27f, 12.5f * scale, 22f * scale);
        var chipRect = new Rectangle((int)Math.Round(cx - chipW / 2f), (int)Math.Round(orbRect.Bottom - chipH * 0.62f), (int)Math.Round(chipW), (int)Math.Round(chipH));
        UiPaintCache.DrawRounded(g, chipRect, ringColor, Color.FromArgb(220, Color.White), (int)(chipH / 2f), Math.Max(1f, 1.2f * scale));
        var chipFontDip = Math.Clamp(orbRect.Width * 0.195 * 96.0 / Math.Max(96.0, dpi), 9.5, 13.5);
        UiTypography.DrawLayeredAlphaText(g, shortChipText, UiPaintCache.NumericBadgeFont(chipFontDip, dpi), chipRect, Color.White, addContrastShadow: true);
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
        if (disposing) { UiMotionClock.Cancel(this); _blinkScheduleTimer.Stop(); _blinkScheduleTimer.Dispose(); _radialHoldTimer.Stop(); _radialHoldTimer.Dispose(); _orbBackBuffer?.Dispose(); _orbBackBuffer = null; Region?.Dispose(); Region = null; }
        base.Dispose(disposing);
    }
}
