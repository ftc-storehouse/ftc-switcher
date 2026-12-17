using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

internal enum RadialWheelAction
{
    None = -1,
    SwitchBestAccount = 0,
    OcrScreenshot = 1,
    ToggleClothesline = 2,
    ContextBeamRelay = 3,
    TokenBattleReport = 4,
    MobileRemoteControl = 5
}

internal readonly record struct RadialSectorItem(
    RadialWheelAction Action,
    string Title,
    string ShortSub,
    Color AccentColor);

/// <summary>
/// Ephemeral 6-sector game-style frosted-glass Radial Wheel menu deployed right around the 3D desktop orb
/// on right-mouse-hold / flick. Supports 0.2s blind operation (slide &amp; release to trigger, center dead-zone to cancel),
/// 300Hz spring bloom animation, and immediate disposal on close (0 bytes resident RAM).
/// </summary>
internal sealed class OrbRadialWheelForm : Form
{
    private const int WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000, WsExLayered = 0x00080000, WsExTransparent = 0x00000020;
    private const int WmMouseActivate = 0x0021, MaNoActivate = 3, WmEraseBkgnd = 0x0014;
    private const byte AcSrcOver = 0x00, AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;
    private const int VkRButton = 0x02;
    private const int VkEscape = 0x1B;

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref NativeSize psize, IntPtr hdcSrc, ref NativePoint pprSrc, int crKey, ref BlendFunction pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    public static readonly RadialSectorItem[] DefaultSectors =
    [
        new(RadialWheelAction.SwitchBestAccount, "切最优号", "一键续命", Color.FromArgb(16, 185, 129)),    // Top (12 o'clock)
        new(RadialWheelAction.OcrScreenshot, "截图翻译", "AI 速解", Color.FromArgb(56, 189, 248)),         // Top-Right (2 o'clock)
        new(RadialWheelAction.ToggleClothesline, "晾衣架", "拖图挂绳", Color.FromArgb(245, 158, 11)),       // Bottom-Right (4 o'clock)
        new(RadialWheelAction.ContextBeamRelay, "跨端接力", "交接棒", Color.FromArgb(139, 92, 246)),        // Bottom (6 o'clock)
        new(RadialWheelAction.TokenBattleReport, "Token 战报", "用量卡片", Color.FromArgb(236, 72, 153)),   // Bottom-Left (8 o'clock)
        new(RadialWheelAction.MobileRemoteControl, "手机远程", "扫码直连", Color.FromArgb(14, 165, 233))    // Top-Left (10 o'clock)
    ];

    private readonly SwitcherPalette _palette;
    private readonly Action<RadialWheelAction> _onCommitted;
    private readonly bool _holdToReleaseMode;
    private readonly float[] _sectorHoverT = new float[6];
    private float _openT = 0.06f, _openVel;
    private int _activeSector = -1;
    private float _pointerAngleDeg;
    private bool _hasPointerDir;
    private bool _committed;
    private Point _wheelCenterScreen;
    private Bitmap? _buffer;

    public OrbRadialWheelForm(SwitcherPalette palette, Point wheelCenterScreen, Action<RadialWheelAction> onCommitted, bool holdToReleaseMode = true)
    {
        _palette = palette;
        _onCommitted = onCommitted;
        _holdToReleaseMode = holdToReleaseMode;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;

        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        int dim = (int)Math.Round(288.0 * dpi / 96.0);
        Size = new Size(dim, dim);

        var scr = Screen.FromPoint(wheelCenterScreen).WorkingArea;
        int left = Math.Clamp(wheelCenterScreen.X - dim / 2, scr.Left + 4, Math.Max(scr.Left + 4, scr.Right - dim - 4));
        int top = Math.Clamp(wheelCenterScreen.Y - dim / 2, scr.Top + 4, Math.Max(scr.Top + 4, scr.Bottom - dim - 4));
        Location = new Point(left, top);
        _wheelCenterScreen = new Point(left + dim / 2, top + dim / 2);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExLayered;
            if (_holdToReleaseMode) cp.ExStyle |= WsExTransparent;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        if (m.Msg == WmEraseBkgnd) { m.Result = (IntPtr)1; return; }
        base.WndProc(ref m);
    }

    public void BeginSession()
    {
        if (IsDisposed) return;
        UpdateCursorSelection(Cursor.Position);
        Show();
        RenderFrame();
        UiMotionClock.Request(this, StepSession);
    }

    public static int HitTestSectorIndex(float dx, float dy, float deadZoneRadius)
    {
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < deadZoneRadius) return -1;
        // 0 = Top (-90°), clockwise in 60° sectors: [-120,-60), [-60,0), [0,60), [60,120), [120,180), [180,240)
        float deg = MathF.Atan2(dy, dx) * (180f / MathF.PI);
        float shifted = (deg + 120f + 360f) % 360f;
        return Math.Clamp((int)(shifted / 60f), 0, 5);
    }

    private void UpdateCursorSelection(Point screenCursor)
    {
        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        float deadR = (float)(34.0 * dpi / 96.0);
        float dx = screenCursor.X - _wheelCenterScreen.X;
        float dy = screenCursor.Y - _wheelCenterScreen.Y;
        int hit = HitTestSectorIndex(dx, dy, deadR);
        _activeSector = hit;
        _hasPointerDir = hit >= 0;
        if (_hasPointerDir)
            _pointerAngleDeg = MathF.Atan2(dy, dx) * (180f / MathF.PI);
    }

    private bool StepSession(float dt)
    {
        if (IsDisposed || !IsHandleCreated || _committed) return false;

        if ((GetAsyncKeyState(VkEscape) & 0x8000) != 0)
        {
            CommitAndDispose(RadialWheelAction.None);
            return false;
        }

        UpdateCursorSelection(Cursor.Position);

        if (_holdToReleaseMode && (GetAsyncKeyState(VkRButton) & 0x8000) == 0)
        {
            var action = _activeSector is >= 0 and < 6 ? DefaultSectors[_activeSector].Action : RadialWheelAction.None;
            CommitAndDispose(action);
            return false;
        }

        UiMotion.Spring(ref _openT, ref _openVel, 1f, 520f, 30f, dt, 0.002f);
        _openT = Math.Clamp(_openT, 0.02f, 1.06f);
        for (int i = 0; i < 6; i++)
            UiMotion.Damp(ref _sectorHoverT[i], i == _activeSector ? 1f : 0f, 22f, dt, 0.005f);

        RenderFrame();
        return true;
    }

    private void CommitAndDispose(RadialWheelAction action)
    {
        if (_committed) return;
        _committed = true;
        UiMotionClock.Cancel(this);
        try { Hide(); } catch { }
        try { Dispose(); } catch { }
        if (action != RadialWheelAction.None)
            _onCommitted(action);
    }

    /// <summary>
    /// Renders the 6-sector frosted-glass radial wheel cleanly onto any target Graphics (also callable from visual verifiers).
    /// </summary>
    internal void PaintWheelCanvas(Graphics g, int w, int h, double dpi, int? forceActiveSector = null, float? forceOpenT = null)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float scale = (float)(dpi / 96.0);
        float open = forceOpenT ?? Math.Clamp(_openT, 0.05f, 1.05f);
        int activeIdx = forceActiveSector ?? _activeSector;

        float cx = w / 2f;
        float cy = h / 2f;
        float innerR = 46f * scale * (0.72f + 0.28f * open);
        float outerR = 132f * scale * (0.55f + 0.45f * open);
        const float gapDeg = 3.2f;

        // Soft ambient outer shadow ring behind frosted sectors
        using (var shPath = new GraphicsPath(FillMode.Alternate))
        {
            shPath.AddEllipse(cx - outerR - 4f * scale, cy - outerR - 2f * scale, (outerR + 4f * scale) * 2f, (outerR + 4f * scale) * 2f);
            shPath.AddEllipse(cx - innerR + 2f * scale, cy - innerR + 2f * scale, (innerR - 2f * scale) * 2f, (innerR - 2f * scale) * 2f);
            g.FillPath(UiPaintCache.Brush(Color.FromArgb(46, 8, 12, 26)), shPath);
        }

        // Draw each of the 6 frosted-glass pie sectors
        for (int i = 0; i < 6; i++)
        {
            var item = DefaultSectors[i];
            float hovT = forceActiveSector.HasValue ? (i == activeIdx ? 1f : 0f) : _sectorHoverT[i];
            float startDeg = -120f + i * 60f + gapDeg * 0.5f;
            float sweepDeg = 60f - gapDeg;
            float midRad = (startDeg + sweepDeg * 0.5f) * (MathF.PI / 180f);

            float popOffset = hovT * 5.5f * scale;
            float scx = cx + MathF.Cos(midRad) * popOffset;
            float scy = cy + MathF.Sin(midRad) * popOffset;
            float sInner = innerR;
            float sOuter = outerR + hovT * 3.5f * scale;

            using var sectorPath = BuildAnnularSectorPath(scx, scy, sInner, sOuter, startDeg, sweepDeg);

            Color fillBg = _palette.IsDark
                ? UiMotion.LerpColor(Color.FromArgb(218, 22, 28, 44), Color.FromArgb(242, SwitcherPalette.BlendColor(Color.FromArgb(26, 36, 62), item.AccentColor, 0.36)), hovT)
                : UiMotion.LerpColor(Color.FromArgb(236, 250, 252, 255), Color.FromArgb(250, SwitcherPalette.BlendColor(Color.White, item.AccentColor, 0.16)), hovT);

            Color borderCol = hovT > 0.08f
                ? UiMotion.LerpColor(Color.FromArgb(145, _palette.Border), item.AccentColor, hovT)
                : Color.FromArgb(_palette.IsDark ? 115 : 165, _palette.Border);

            g.FillPath(UiPaintCache.Brush(fillBg), sectorPath);
            g.DrawPath(UiPaintCache.Pen(borderCol, (1.1f + hovT * 1.0f) * scale), sectorPath);

            // Crisp luminous accent outer edge arc on highlighted sector
            if (hovT > 0.08f)
            {
                float arcR = sOuter - 2.2f * scale;
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb((int)(235 * hovT), item.AccentColor), 3.0f * scale, roundCap: true),
                    scx - arcR, scy - arcR, arcR * 2f, arcR * 2f, startDeg + 4f, sweepDeg - 8f);
            }

            // Sector content center: crisp vector icon + ClearType-sharp Chinese label + tiny hint
            float midR = (sInner + sOuter) * 0.52f;
            float ix = scx + MathF.Cos(midRad) * midR;
            float iy = scy + MathF.Sin(midRad) * midR;

            int icoSz = (int)MathF.Round(17f * scale);
            var icoRect = new Rectangle((int)MathF.Round(ix - icoSz / 2f), (int)MathF.Round(iy - 17f * scale), icoSz, icoSz);
            var icoCol = hovT > 0.3f ? item.AccentColor : (_palette.IsDark ? Color.FromArgb(224, 236, 252) : Color.FromArgb(32, 44, 68));
            DrawSectorVectorIcon(g, item.Action, icoRect, icoCol);

            var titleRect = new RectangleF(ix - 36f * scale, iy + 1f * scale, 72f * scale, 16f * scale);
            var titleCol = hovT > 0.3f
                ? (_palette.IsDark ? Color.White : SwitcherPalette.BlendColor(item.AccentColor, Color.Black, 0.25))
                : _palette.TextPrimary;
            UiTypography.DrawLayeredAlphaText(g, item.Title, UiPaintCache.PixelFont(12.0, true, dpi), titleRect, titleCol, addContrastShadow: _palette.IsDark);

            var subRect = new RectangleF(ix - 34f * scale, iy + 15.5f * scale, 68f * scale, 13f * scale);
            var subCol = _palette.IsDark ? Color.FromArgb(165, 184, 212) : _palette.TextSecondary;
            UiTypography.DrawLayeredAlphaText(g, item.ShortSub, UiPaintCache.ExactPixelFont(10.0, false, dpi), subRect, subCol, addContrastShadow: false);
        }

        // Inner center ring rim + directional pointer chevron when aiming at a sector
        var centerAccent = activeIdx is >= 0 and < 6 ? DefaultSectors[activeIdx].AccentColor : _palette.AccentAntigravity;
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(150, centerAccent), 1.4f * scale), cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);

        if (activeIdx is >= 0 and < 6)
        {
            float pRad = (forceActiveSector.HasValue ? (-90f + activeIdx * 60f) : _pointerAngleDeg) * (MathF.PI / 180f);
            float tipR = innerR + 1.5f * scale;
            float baseR = innerR - 7.5f * scale;
            float spread = 0.20f;
            PointF[] arrow =
            [
                new(cx + MathF.Cos(pRad) * tipR, cy + MathF.Sin(pRad) * tipR),
                new(cx + MathF.Cos(pRad - spread) * baseR, cy + MathF.Sin(pRad - spread) * baseR),
                new(cx + MathF.Cos(pRad + spread) * baseR, cy + MathF.Sin(pRad + spread) * baseR)
            ];
            g.FillPolygon(UiPaintCache.Brush(centerAccent), arrow);
        }
        else
        {
            // Center cancel hint when hovering inside dead-zone
            var cBg = _palette.IsDark ? Color.FromArgb(180, 16, 22, 36) : Color.FromArgb(205, 255, 255, 255);
            g.FillEllipse(UiPaintCache.Brush(cBg), cx - 22f * scale, cy - 11f * scale, 44f * scale, 22f * scale);
            UiTypography.DrawLayeredAlphaText(g, "滑选松手", UiPaintCache.ExactPixelFont(10.0, true, dpi),
                new RectangleF(cx - 28f * scale, cy - 10f * scale, 56f * scale, 20f * scale),
                _palette.IsDark ? Color.FromArgb(215, 228, 248) : _palette.TextSecondary);
        }
    }

    private static GraphicsPath BuildAnnularSectorPath(float cx, float cy, float innerR, float outerR, float startDeg, float sweepDeg)
    {
        var p = new GraphicsPath();
        p.AddArc(cx - outerR, cy - outerR, outerR * 2f, outerR * 2f, startDeg, sweepDeg);
        p.AddArc(cx - innerR, cy - innerR, innerR * 2f, innerR * 2f, startDeg + sweepDeg, -sweepDeg);
        p.CloseFigure();
        return p;
    }

    private static void DrawSectorVectorIcon(Graphics g, RadialWheelAction action, Rectangle r, Color col)
    {
        switch (action)
        {
            case RadialWheelAction.SwitchBestAccount: UiIcons.Bolt(g, r, col); break;
            case RadialWheelAction.OcrScreenshot: UiIcons.Search(g, r, col); break;
            case RadialWheelAction.ToggleClothesline: UiIcons.Layers(g, r, col); break;
            case RadialWheelAction.ContextBeamRelay: UiIcons.ExternalLink(g, r, col); break;
            case RadialWheelAction.TokenBattleReport: UiIcons.BarChart(g, r, col); break;
            case RadialWheelAction.MobileRemoteControl: UiIcons.MobilePhone(g, r, col); break;
        }
    }

    private void RenderFrame()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        if (_buffer is null || _buffer.Width != Width || _buffer.Height != Height)
        {
            _buffer?.Dispose();
            _buffer = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        }

        using (var g = Graphics.FromImage(_buffer))
        {
            g.Clear(Color.Transparent);
            PaintWheelCanvas(g, Width, Height, DeviceDpi > 0 ? DeviceDpi : 96);
        }

        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBmp = IntPtr.Zero;
        var oldObj = IntPtr.Zero;
        try
        {
            hBmp = _buffer.GetHbitmap(Color.FromArgb(0));
            oldObj = SelectObject(memDc, hBmp);
            var sz = new NativeSize { Cx = Width, Cy = Height };
            var srcPt = new NativePoint { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(_openT, 0f, 1f) * 255f), 0, 255),
                AlphaFormat = AcSrcAlpha
            };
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UiMotionClock.Cancel(this);
            _buffer?.Dispose();
            _buffer = null;
        }
        base.Dispose(disposing);
    }
}
