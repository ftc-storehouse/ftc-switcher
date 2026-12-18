using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

internal sealed class ModeBadgeForm : Form
{
    private const int WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000, WsExLayered = 0x00080000;
    private const int CsDropShadow = 0x00020000, WmMouseActivate = 0x0021, MaNoActivate = 3, WmEraseBkgnd = 0x0014, WmPaint = 0x000F, WmNcHitTest = 0x0084;
    private const int HtTransparent = -1, HtClient = 1;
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
    private ulong _customAvatarFingerprint;
    private bool _hasCustomAvatarFingerprint;
    private double? _quotaPercent;
    private byte _opacityAlpha = 250;
    private bool _isHealthy = true, _isBusySwitching, _isHovered, _isToggleHovered, _mouseDown, _isDragging, _dwmRoundedApplied, _layeredActive;
    private uint _currentDpi = 96;
    private Point _dragStartCursorScreen, _dragStartFormLocation;
    private Rectangle _styleToggleRect;
    private Rectangle _moveHandleRect;
    private bool _isMoveHandleHovered;

    // Zero-IPC In-Process True 3D Dedicated GPU Viewport (hardware VSync 100-360Hz, 0ms drag latency!)
    private True3D.True3DLiveViewport? _orbLiveViewport;
    private bool _orbGpuLiveActive;
    private bool _isSpinning3D, _orbLeftDragMovesWindow, _true3DPersistentGpuOrb = true;
    private string? _appDataRoot;
    private Point _spinLastScreenPt;
    private long _spinLastTicks;
    private float _spinYawDeg = 14f, _spinPitchDeg = 5f;
    private float _orbScaleMultiplier = 1.0f;
    private long _lastOrbGpuActivityTicks;
    private bool _orbGpuSettlePending;
    private Point _dragLastScreenPt;
    private long _dragLastTicks;

    // V4 Living Companion: Window Docking, 250ms Desktop Ambient GI + Cursor LookAt IK + Triple-Poke Counterattack!
    private readonly True3D.WindowDockTracker _dockTracker = new();
    private readonly System.Windows.Forms.Timer _companionSenseTimer = new() { Interval = 240 };
    private int _rapidPokeCount;
    private long _lastPokeTicks;
    private bool _isDockedSitting;
    private Rectangle _lastDockTargetRect;
    private True3D.OrbDockMode _lastEffectiveDockMode;
    private float _lastAppliedSeatV = float.NaN;
    private float _lastAppliedHeadV = float.NaN;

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
        _dockTracker.DockAnchorUpdated += OnDockAnchorUpdated;
        _companionSenseTimer.Tick += (_, _) => TickDesktopCompanionSensing();
        UpdateMeasuredSize(96);
    }

    public event EventHandler? BadgeClicked;
    public event EventHandler<Point>? BadgeRightClicked;
    public event EventHandler<Point>? RadialWheelRequested;
    public event EventHandler<Point>? BadgeDragCompleted;
    public event EventHandler? ToggleStyleRequested;
    public event EventHandler<Point>? TriplePokeTriggered;

    public bool IsDragging => _isDragging;
    public SwitcherAppTarget CurrentAppTarget => _appTarget;
    public BadgeVisualMode VisualMode => _visualMode;
    internal True3D.True3DLiveViewport? LiveViewport => _orbLiveViewport;
    internal True3D.OrbDockMode DockMode => _dockTracker.Mode;
    public float OrbScaleMultiplier => _orbScaleMultiplier;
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
        if (_visualMode == BadgeVisualMode.CuteOrb)
        {
            RenderLayeredOrb();
            if (Visible && IsTrue3DOrbActive() && _true3DPersistentGpuOrb)
                EnsureOrbLiveViewport();
            else
                SyncOrbGpuBounds();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        SyncBlinkTimer();
        if (Visible && _visualMode == BadgeVisualMode.CuteOrb && IsHandleCreated)
        {
            if (IsTrue3DOrbActive() && _true3DPersistentGpuOrb)
                EnsureOrbLiveViewport();
            RenderLayeredOrb();
        }
        SyncOrbGpuBounds();
    }

    private void SyncBlinkTimer()
    {
        var shouldBlink = Visible
            && _visualMode == BadgeVisualMode.CuteOrb
            && _mascot != OrbMascotKind.MinimalRing
            && (_mascot != OrbMascotKind.CustomAvatar || (_customAvatar?.EnableBlink != false && _customAvatar?.IsAnimePortrait != true && _customAvatar?.IsTrue3D != true))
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
        PushOrbGpuMetrics();
        if (state == CompanionLiveState.AiThinking && Visible && _visualMode == BadgeVisualMode.CuteOrb && !_orbGpuLiveActive)
            RequestMotion();
        else if (Visible && IsHandleCreated && !_orbGpuLiveActive)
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

        bool live3D = _visualMode == BadgeVisualMode.CuteOrb && _orbGpuLiveActive && _orbLiveViewport is not null;
        if (live3D)
        {
            // All 360° orbit smoothing, flick inertia, breathing & auto-blinking run natively inside True3DLiveViewport's
            // VSync-locked GPU thread! WinForms ONLY repaints when corner hover icons fade in/out (zero UpdateLayeredWindow spam!).
            if (!_true3DPersistentGpuOrb && !_isSpinning3D && !_orbGpuSettlePending
                && Environment.TickCount64 - _lastOrbGpuActivityTicks >= 45_000)
            {
                SettleOrbGpuToStaticCache();
            }
        }
        else if (_visualMode == BadgeVisualMode.CuteOrb && (_isHovered || _isBusySwitching || _companionState == CompanionLiveState.AiThinking))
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

        var targetScale = live3D ? 1f : (_mouseDown && !_isDragging ? 0.92f : (_isHovered ? 1.06f : 1f));
        if (UiMotion.Spring(ref _scale, ref _scaleVel, targetScale, 340f, 18f, dt, 0.0015f)) { alive = true; if (!live3D) needRepaint = true; }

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
        if (_visualMode == BadgeVisualMode.CuteOrb)
        {
            if (IsHandleCreated) RenderLayeredOrb();
            SyncOrbGpuBounds();
        }
        else if (!_dwmRoundedApplied) RebuildRegion();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (!_isDragging && _orbLiveViewport is not null)
            SyncOrbGpuBounds();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (IsTrue3DOrbActive() && e.Delta != 0)
        {
            EnsureOrbLiveViewport();
            _lastOrbGpuActivityTicks = Environment.TickCount64;
            // Zero-Clip Dynamic Bounding-Sphere Scaling:
            // Scale the borderless DirectComposition window proportionally around the character's center
            // so angel wings, sword arrays, head & shoes NEVER clip against window edges even at 3.0x zoom!
            float step = e.Delta > 0 ? 1.12f : (1f / 1.12f);
            SetOrbScaleMultiplier(_orbScaleMultiplier * step);
        }
    }

    public void SetOrbScaleMultiplier(float scale)
    {
        var wa = Screen.FromControl(this).WorkingArea;
        bool isFullBody = _customAvatar?.True3D?.CameraFraming == 1;
        int baseW = S(264);
        int baseH = S(isFullBody ? 304 : 228);
        float maxScaleByScreen = Math.Clamp((wa.Height * 0.85f) / Math.Max(1, baseH), 1.0f, 3.0f);
        float clamped = Math.Clamp(scale, 0.50f, maxScaleByScreen);
        if (MathF.Abs(clamped - _orbScaleMultiplier) < 0.004f) return;

        int cx = Left + Width / 2;
        int cy = Top + Height / 2;
        _orbScaleMultiplier = clamped;
        int newW = Math.Clamp((int)MathF.Round(baseW * _orbScaleMultiplier), S(132), Math.Max(S(264), (int)(wa.Width * 0.85f)));
        int newH = Math.Clamp((int)MathF.Round(baseH * _orbScaleMultiplier), S(114), Math.Max(S(228), (int)(wa.Height * 0.85f)));
        int newX = Math.Clamp(cx - newW / 2, wa.Left - newW / 4, wa.Right - newW * 3 / 4);
        int newY = Math.Clamp(cy - newH / 2, wa.Top - newH / 6, wa.Bottom - newH * 3 / 4);
        var nextBounds = new Rectangle(newX, newY, newW, newH);

        if (_orbLiveViewport is not null)
        {
            Bounds = nextBounds;
            _orbLiveViewport.SyncOrbWindowWithOwner(Handle, nextBounds, Visible);
        }
        else
        {
            Bounds = nextBounds;
        }
        if (_isDockedSitting && _lastDockTargetRect.Width > 0)
            ApplyCurrentDockBounds();
    }

    public void SetDockMode(True3D.OrbDockMode mode)
    {
        _isDockedSitting = mode != True3D.OrbDockMode.FreeFloat;
        _lastAppliedSeatV = float.NaN;
        _lastAppliedHeadV = float.NaN;
        if (!_isDockedSitting) _lastDockTargetRect = Rectangle.Empty;

        // Switch skeletal pose FIRST so SmartCamera immediately starts transitioning to sitting/peeking framing
        if (_orbLiveViewport is not null)
        {
            switch (mode)
            {
                case True3D.OrbDockMode.SitOnWindowTop:
                case True3D.OrbDockMode.SitOnTaskbar:
                    _orbLiveViewport.SetBaseActionById("sit_edge");
                    _orbLiveViewport.SetContactShadow(0.32f);
                    break;
                case True3D.OrbDockMode.PeekWindowSide:
                    _orbLiveViewport.SetBaseActionById("peek_side");
                    _orbLiveViewport.SetContactShadow(0.18f);
                    break;
                default:
                    _orbLiveViewport.SetBaseActionById("idle_breath");
                    _orbLiveViewport.SetContactShadow(0f);
                    break;
            }
        }
        _dockTracker.SetMode(mode);
    }

    internal static Point CalculateDockedLocation(
        Rectangle targetRect,
        Rectangle workingArea,
        Rectangle monitorBounds,
        Size orbSize,
        True3D.OrbDockMode effectiveMode,
        float seatAnchorV,
        float headTopV,
        int taskbarPadPx)
    {
        int nx, ny;
        if (effectiveMode == True3D.OrbDockMode.PeekWindowSide)
        {
            nx = Math.Clamp(targetRect.Right - (int)(orbSize.Width * 0.36f), workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - orbSize.Width));
            ny = Math.Clamp(targetRect.Top + Math.Min(120, targetRect.Height / 3), workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - orbSize.Height));
            return new Point(nx, ny);
        }

        // Sit gracefully along the right-third top edge of the active window or taskbar (never blocks caption buttons!).
        // Use the live 3D-projected SeatAnchorV (underside of thighs/hips) instead of a fixed shoe offset
        // so her thighs rest directly on targetRect.Top with calves dangling naturally over the window's top edge!
        float clampedSeatV = Math.Clamp(seatAnchorV, 0.35f, 0.85f);
        float clampedHeadV = Math.Clamp(headTopV, 0.02f, 0.40f);
        int seatPx = (int)MathF.Round(orbSize.Height * clampedSeatV);
        int headAirPadPx = (int)MathF.Round(orbSize.Height * MathF.Max(0f, clampedHeadV - 0.02f));

        nx = Math.Clamp(
            targetRect.Left + (int)(targetRect.Width * 0.62f) - orbSize.Width / 2,
            workingArea.Left,
            Math.Max(workingArea.Left, workingArea.Right - orbSize.Width));

        int desiredNy = targetRect.Top - seatPx;
        int minNy = workingArea.Top - headAirPadPx;
        int maxNy = effectiveMode == True3D.OrbDockMode.SitOnTaskbar
            ? monitorBounds.Bottom - orbSize.Height + taskbarPadPx
            : Math.Max(minNy, workingArea.Bottom - orbSize.Height + taskbarPadPx);
        ny = Math.Clamp(desiredNy, minNy, maxNy);
        return new Point(nx, ny);
    }

    private void OnDockAnchorUpdated(Rectangle targetRect, True3D.OrbDockMode effectiveMode)
    {
        if (IsDisposed || !IsHandleCreated || !Visible || _isDragging) return;
        BeginInvoke(() =>
        {
            if (IsDisposed || !Visible || _isDragging) return;
            _lastDockTargetRect = targetRect;
            _lastEffectiveDockMode = effectiveMode;
            ApplyCurrentDockBounds();
        });
    }

    private void ApplyCurrentDockBounds()
    {
        if (_lastDockTargetRect.Width <= 0 || _lastDockTargetRect.Height <= 0) return;
        var screen = Screen.FromRectangle(_lastDockTargetRect);
        float seatV = _orbLiveViewport?.SeatAnchorV ?? 0.58f;
        float headV = _orbLiveViewport?.HeadTopV ?? 0.14f;
        _lastAppliedSeatV = seatV;
        _lastAppliedHeadV = headV;

        var loc = CalculateDockedLocation(
            _lastDockTargetRect,
            screen.WorkingArea,
            screen.Bounds,
            Size,
            _lastEffectiveDockMode,
            seatV,
            headV,
            S(8));

        var nextBounds = new Rectangle(loc.X, loc.Y, Width, Height);
        if (_orbLiveViewport is not null)
            _orbLiveViewport.SyncOrbWindowWithOwner(Handle, nextBounds, Visible);
        else
            Location = loc;
    }

    private void TickDesktopCompanionSensing()
    {
        var vp = _orbLiveViewport;
        if (IsDisposed || !Visible || !_orbGpuLiveActive || vp is null)
        {
            _companionSenseTimer.Stop();
            return;
        }
        try
        {
            // 1. Live Desktop Ambient GI Color Probe (<0.04ms, zero allocation!)
            var (giCol, giStr) = True3D.WindowDockTracker.SampleDesktopAmbientGi(Bounds);
            vp.SetDesktopAmbientGi(giCol, giStr);

            // 2. Smooth global cursor LookAt IK toward user's mouse pointer!
            var cur = Cursor.Position;
            float cx = Left + Width * 0.5f;
            float cy = Top + Height * 0.36f;
            float dx = (cur.X - cx) / MathF.Max(220f, Width * 1.4f);
            float dy = (cur.Y - cy) / MathF.Max(180f, Height * 1.2f);
            float distSq = dx * dx + dy * dy;
            if (distSq > 9f)
                vp.SetCursorLookAt(0f, 0f); // cursor very far away -> relax gaze forward
            else
                vp.SetCursorLookAt(Math.Clamp(dx, -1f, 1f), Math.Clamp(dy, -1f, 1f));

            // 3. Keep seated thigh alignment locked onto active window top as SmartCamera transitions to sit_edge framing
            if (_isDockedSitting && !_isDragging && _lastDockTargetRect.Width > 0)
            {
                float curSeatV = vp.SeatAnchorV;
                float curHeadV = vp.HeadTopV;
                if (float.IsNaN(_lastAppliedSeatV)
                    || MathF.Abs(curSeatV - _lastAppliedSeatV) > 0.014f
                    || MathF.Abs(curHeadV - _lastAppliedHeadV) > 0.014f)
                {
                    ApplyCurrentDockBounds();
                }
            }
        }
        catch { }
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

    private bool IsTrue3DOrbActive() =>
        _visualMode == BadgeVisualMode.CuteOrb
        && _mascot == OrbMascotKind.CustomAvatar
        && _customAvatar?.IsTrue3D == true;

    public void ConfigureTrue3DPreferences(bool leftDragMovesWindow, bool persistentGpuOrb, string? appDataRoot)
    {
        _orbLeftDragMovesWindow = leftDragMovesWindow;
        _true3DPersistentGpuOrb = persistentGpuOrb;
        _appDataRoot = appDataRoot;
        if (!IsTrue3DOrbActive() && _orbLiveViewport is not null)
            DisposeOrbGpuOverlay();
        else if (IsTrue3DOrbActive() && _true3DPersistentGpuOrb && Visible && IsHandleCreated && _orbLiveViewport is null)
            EnsureOrbLiveViewport();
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
        int opacityPercent = 98,
        AvatarRecipe? customAvatar = null)
    {
        var effDpi = dpi == 0 ? 96u : dpi;
        var effText = isBusySwitching ? "切换中…" : badgeText;
        var nextAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(opacityPercent, 75, 100) * 2.55), 185, 255);
        bool hasNextAvatar = mascot == OrbMascotKind.CustomAvatar && customAvatar is not null;
        ulong nextAvatarFp = hasNextAvatar ? AvatarCodeCodec.ComputeFastFingerprint(customAvatar!) : 0UL;
        var prev4D = IsNakedEye4DOrbActive();
        var prevT3 = IsTrue3DOrbActive();
        var next4D = visualMode == BadgeVisualMode.CuteOrb && mascot == OrbMascotKind.CustomAvatar && customAvatar?.IsAnimePortrait == true
            && AnimePortrait3DEngine.IsNakedEye4DStyle(customAvatar.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D);
        var nextT3 = visualMode == BadgeVisualMode.CuteOrb && mascot == OrbMascotKind.CustomAvatar && customAvatar?.IsTrue3D == true;
        var modeChanged = _visualMode != visualMode;
        var layoutChanged = modeChanged || prev4D != next4D || prevT3 != nextT3 || !string.Equals(_badgeText, effText, StringComparison.Ordinal) || _currentDpi != effDpi;
        if (!layoutChanged && _appTarget == appTarget && _mode == mode && _isHealthy == isHealthy && _isBusySwitching == isBusySwitching
            && _palette == palette && _mascot == mascot && _quotaPercent == quotaPercent && _opacityAlpha == nextAlpha
            && _hasCustomAvatarFingerprint == hasNextAvatar && (!hasNextAvatar || _customAvatarFingerprint == nextAvatarFp))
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
        _hasCustomAvatarFingerprint = hasNextAvatar;
        _customAvatarFingerprint = nextAvatarFp;
        if (nextT3 && _customAvatar?.True3D is { } t3c)
        {
            if (!_isSpinning3D && !_orbGpuLiveActive)
            {
                _spinYawDeg = t3c.SavedYawDeg;
                _spinPitchDeg = t3c.SavedPitchDeg;
            }
            if (_orbLiveViewport is not null)
            {
                _orbLiveViewport.SetRecipe(_customAvatar);
                PushOrbGpuMetrics();
            }
            else if (_true3DPersistentGpuOrb && Visible && IsHandleCreated)
            {
                EnsureOrbLiveViewport();
            }
        }
        else if (!nextT3 && _orbLiveViewport is not null)
        {
            DisposeOrbGpuOverlay();
        }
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
            if (IsTrue3DOrbActive())
            {
                bool isFullBody = _customAvatar?.True3D?.CameraFraming == 1;
                int baseW = S(264);
                int baseH = S(isFullBody ? 304 : 228);
                w = Math.Max(S(132), (int)MathF.Round(baseW * _orbScaleMultiplier));
                h = Math.Max(S(114), (int)MathF.Round(baseH * _orbScaleMultiplier));
            }
            else if (IsNakedEye4DOrbActive())
            {
                w = S(90);
                h = S(94);
            }
            else
            {
                w = S(76);
                h = S(80);
            }
            _styleToggleRect = Rectangle.Empty;
            _moveHandleRect = Rectangle.Empty; // Removed ✥ button covering left wing per user request!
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
        // Pixel-Exact 64x64 GPU Alpha Silhouette Click-Through (<0.001ms!):
        // Empty transparent space around wings/hair passes 100% of clicks to underlying IDE/browser/desktop!
        if (m.Msg == WmNcHitTest && _visualMode == BadgeVisualMode.CuteOrb && _orbGpuLiveActive && !_mouseDown && _orbLiveViewport is { } vp && Width > 0 && Height > 0)
        {
            long lp = m.LParam.ToInt64();
            int sx = (short)(lp & 0xFFFF);
            int sy = (short)((lp >> 16) & 0xFFFF);
            float u = (sx - Left) / (float)Width;
            float v = (sy - Top) / (float)Height;
            if (u < 0f || u > 1f || v < 0f || v > 1f || !vp.HitTestNormalizedAlpha(u, v))
            {
                m.Result = (IntPtr)HtTransparent;
                return;
            }
            m.Result = (IntPtr)HtClient;
            return;
        }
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
        _mouseDown = true; _isDragging = false; _isSpinning3D = false;
        _dragStartCursorScreen = PointToScreen(e.Location);
        _spinLastScreenPt = _dragStartCursorScreen;
        _spinLastTicks = Stopwatch.GetTimestamp();
        _dragStartFormLocation = Location;
        Capture = true;
        if (!_orbGpuLiveActive) RequestMotion();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && IsTrue3DOrbActive())
        {
            EnsureOrbLiveViewport();
            _spinYawDeg = 0f;
            _spinPitchDeg = 5f;
            _lastOrbGpuActivityTicks = Environment.TickCount64;
            SetOrbScaleMultiplier(1.0f);
            _orbLiveViewport?.SnapOrbit(0f, 5f, null, smileBounce: 48f);
            _orbLiveViewport?.PlayOneShotActionById("wave_hello");
        }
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
            var mh = IsTrue3DOrbActive() && _moveHandleRect.Contains(e.Location);
            if (mh != _isMoveHandleHovered) { _isMoveHandleHovered = mh; needMotion = true; }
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
        bool altHeld = (Control.ModifierKeys & Keys.Alt) != 0;
        bool moveHandleGrab = IsTrue3DOrbActive() && _moveHandleRect.Contains(PointToClient(_dragStartCursorScreen));
        bool shouldSpin3D = IsTrue3DOrbActive() && !moveHandleGrab && (_orbLeftDragMovesWindow ? altHeld : !altHeld);

        if (shouldSpin3D)
        {
            if (!_isSpinning3D && (Math.Abs(dx) >= 3 || Math.Abs(dy) >= 3))
            {
                _isSpinning3D = true;
                Cursor = Cursors.SizeWE;
                _lastOrbGpuActivityTicks = Environment.TickCount64;
                _spinLastScreenPt = pt;
                _spinLastTicks = Stopwatch.GetTimestamp();
                EnsureOrbLiveViewport();
                _orbLiveViewport?.BeginOrbitDrag();
                return;
            }
            if (_isSpinning3D)
            {
                int sdx = pt.X - _spinLastScreenPt.X;
                int sdy = pt.Y - _spinLastScreenPt.Y;
                if (sdx == 0 && sdy == 0) return;
                long nowTicks = Stopwatch.GetTimestamp();
                float dtSec = Math.Clamp((float)((nowTicks - _spinLastTicks) / (double)Stopwatch.Frequency), 0.002f, 0.05f);
                _spinLastScreenPt = pt;
                _spinLastTicks = nowTicks;
                _lastOrbGpuActivityTicks = Environment.TickCount64;

                float dYaw = sdx * 1.05f;
                float dPitch = sdy * 0.55f;
                _orbLiveViewport?.AddOrbitDragDelta(dYaw, dPitch, dYaw / dtSec, dPitch / dtSec);
            }
            return;
        }

        if (!_isDragging && (Math.Abs(dx) >= 5 || Math.Abs(dy) >= 5))
        {
            _isDragging = true;
            _dragLastScreenPt = pt;
            _dragLastTicks = Stopwatch.GetTimestamp();
            Cursor = Cursors.SizeAll;
        }
        if (_isDragging)
        {
            int nx = _dragStartFormLocation.X + dx;
            int ny = _dragStartFormLocation.Y + dy;
            long nowT = Stopwatch.GetTimestamp();
            float dtD = Math.Clamp((float)((nowT - _dragLastTicks) / (double)Stopwatch.Frequency), 0.008f, 0.05f);
            float vx = Math.Clamp((pt.X - _dragLastScreenPt.X) / dtD, -1400f, 1400f);
            float vy = Math.Clamp((pt.Y - _dragLastScreenPt.Y) / dtD, -1400f, 1400f);
            _dragLastScreenPt = pt;
            _dragLastTicks = nowT;

            if (_orbLiveViewport is not null)
            {
                _orbLiveViewport.SyncOrbWindowWithOwner(Handle, new Rectangle(nx, ny, Width, Height), Visible);
                _orbLiveViewport.ApplyWindowDragImpulse(vx, vy, isDragging: true);
            }
            else
                CodexDesktopController.MoveTopMostNoActivate(Handle, nx, ny);
        }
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
        var wasSpinning = _isSpinning3D;
        _mouseDown = false; _isDragging = false; _isSpinning3D = false; Capture = false; Cursor = Cursors.Hand;
        if (!_orbGpuLiveActive) RequestMotion();
        if (wasSpinning)
        {
            _lastOrbGpuActivityTicks = Environment.TickCount64;
            _orbLiveViewport?.EndOrbitDrag((fy, fp) =>
            {
                _spinYawDeg = fy;
                _spinPitchDeg = fp;
                if (_customAvatar?.True3D is not null)
                {
                    _customAvatar.True3D.SavedYawDeg = fy;
                    _customAvatar.True3D.SavedPitchDeg = fp;
                }
            });
            return;
        }
        if (wasDragging)
        {
            _orbLiveViewport?.ApplyWindowDragImpulse(0f, 0f, isDragging: false);
            BadgeDragCompleted?.Invoke(this, Location);
            return;
        }
        if (_styleToggleRect.Contains(e.Location)) { ToggleStyleRequested?.Invoke(this, EventArgs.Empty); return; }
        if (ClientRectangle.Contains(e.Location))
        {
            // Playful poke interaction + Triple-Poke counterattack Easter egg!
            if (IsTrue3DOrbActive() && _orbLiveViewport is not null)
            {
                long nowMs = Environment.TickCount64;
                if (nowMs - _lastPokeTicks < 850) _rapidPokeCount++;
                else _rapidPokeCount = 1;
                _lastPokeTicks = nowMs;

                if (_rapidPokeCount >= 3)
                {
                    _rapidPokeCount = 0;
                    TriplePokeTriggered?.Invoke(this, new Point(Left + Width / 2, Top + Height / 2));
                    return;
                }
                else
                {
                    _orbLiveViewport.PlayOneShotActionById(e.Y < Height * 0.42 ? "wave_hello" : "happy_jump");
                }
            }
            BadgeClicked?.Invoke(this, EventArgs.Empty);
        }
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
            if (_orbGpuLiveActive && _orbBackBuffer is not null)
            {
                _orbBackBuffer.Dispose();
                _orbBackBuffer = null;
            }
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

        if (isCustom && IsTrue3DOrbActive() && _orbGpuLiveActive)
        {
            // Virtually invisible Alpha=1 backing across the window so WM_NCHITTEST + 64x64 GPU Alpha Mask
            // has pixel-exact hit coverage all the way to wing tips while passing empty air straight through!
            using var hitBr = new SolidBrush(Color.FromArgb(1, 255, 255, 255));
            g.FillRectangle(hitBr, 0, 0, w, h);
        }
        else if (isCustom)
            AvatarRenderer.PaintAvatarOrb(g, orbRect, _customAvatar!, shownPct, ResolveShortOrbChipText(), accent, _palette, _isHealthy, _isBusySwitching, _isHovered || _hoverT > 0.35f, _currentDpi, _blinkT, _busyAngle, _hoverT,
                appDataRoot: _appDataRoot,
                onPortraitAsyncLoaded: () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(RenderLayeredOrb); },
                tiltX: _orbTiltX, tiltY: _orbTiltY, animTimeSec: liveAnimTime);
        else
            PaintOrbMascot(g, orbRect, _mascot, shownPct, ResolveShortOrbChipText(), accent, _palette, _isHealthy, _isBusySwitching, _isHovered || _hoverT > 0.35f, _currentDpi, _blinkT, _busyAngle, _hoverT);
    }

    private void EnsureOrbLiveViewport()
    {
        if (IsDisposed || !IsHandleCreated || !IsTrue3DOrbActive() || _customAvatar is null) return;
        if (_orbLiveViewport is not null)
        {
            SyncOrbGpuBounds();
            if (!_companionSenseTimer.Enabled) _companionSenseTimer.Start();
            return;
        }
        try
        {
            _orbGpuSettlePending = false;
            var vp = True3D.True3DLiveViewport.CreateForDesktopOrb(Handle, Bounds, _customAvatar);
            _orbLiveViewport = vp;
            _orbGpuLiveActive = true;
            _lastOrbGpuActivityTicks = Environment.TickCount64;
            PushOrbGpuMetrics();
            if (_isDockedSitting) SetDockMode(_dockTracker.Mode);
            if (!_companionSenseTimer.Enabled) _companionSenseTimer.Start();
            RenderLayeredOrb();
        }
        catch { }
    }

    private void SyncOrbGpuBounds()
    {
        var vp = _orbLiveViewport;
        if (vp is null || IsDisposed || !IsHandleCreated) return;
        vp.SyncOrbBoundsOnly(Handle, Bounds, visible: Visible && IsTrue3DOrbActive());
    }

    private void PushOrbGpuMetrics()
    {
        var vp = _orbLiveViewport;
        if (vp is null) return;
        float qRatio = _quotaPercent.HasValue ? (float)Math.Clamp(_quotaPercent.Value / 100.0, 0.0, 1.0) : (_isHealthy ? 0.86f : 0.15f);
        float moodSmile = _companionState == CompanionLiveState.TaskCompleted ? 36f : (_companionState == CompanionLiveState.QuotaCritical ? -45f : 0f);
        vp.SetCompanionMetrics(qRatio, _companionState == CompanionLiveState.AiThinking, moodSmile, _haloFlashT);
    }

    private void SettleOrbGpuToStaticCache()
    {
        var vp = _orbLiveViewport;
        if (vp is null || _customAvatar is null) { DisposeOrbGpuOverlay(); return; }
        _orbGpuSettlePending = true;
        var (yaw, pitch, _) = vp.GetCurrentAngles();
        _spinYawDeg = yaw;
        _spinPitchDeg = pitch;
        var rec = _customAvatar.Clone();
        if (rec.True3D is not null) { rec.True3D.SavedYawDeg = yaw; rec.True3D.SavedPitchDeg = pitch; }
        float qRatio = _quotaPercent.HasValue ? (float)Math.Clamp(_quotaPercent.Value / 100.0, 0.0, 1.0) : (_isHealthy ? 0.86f : 0.15f);
        int quotaBucket = Math.Clamp((int)MathF.Round(qRatio * 20f) * 5, 0, 100);
        int px = Math.Clamp(Math.Max(Width, Height), 64, 256);
        int ssaa = Math.Clamp(px * 2, 192, 512);
        var key = True3D.True3DStaticCache.ComputeCacheKey(rec, px, yaw, pitch, quotaBucket);

        _ = Task.Run(async () =>
        {
            try
            {
                using var snap = await vp.CaptureSnapshotAsync(ssaa, ssaa, null).ConfigureAwait(false);
                if (snap is not null) True3D.True3DStaticCache.SetSnapshot(key, snap, _appDataRoot);
            }
            catch { }
            finally
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        DisposeOrbGpuOverlay();
                        RenderLayeredOrb();
                    });
                }
                else DisposeOrbGpuOverlay();
            }
        });
    }

    private void DisposeOrbGpuOverlay()
    {
        _companionSenseTimer.Stop();
        _orbGpuLiveActive = false;
        _orbGpuSettlePending = false;
        var vp = Interlocked.Exchange(ref _orbLiveViewport, null);
        try { vp?.Dispose(); } catch { }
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
        if (disposing) { _companionSenseTimer.Stop(); _companionSenseTimer.Dispose(); _dockTracker.Dispose(); DisposeOrbGpuOverlay(); UiMotionClock.Cancel(this); _blinkScheduleTimer.Stop(); _blinkScheduleTimer.Dispose(); _radialHoldTimer.Stop(); _radialHoldTimer.Dispose(); _orbBackBuffer?.Dispose(); _orbBackBuffer = null; Region?.Dispose(); Region = null; }
        base.Dispose(disposing);
    }
}
