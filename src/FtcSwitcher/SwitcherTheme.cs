using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FtcSwitcher;

internal sealed record SwitcherPalette(
    bool IsDark,
    Color Surface,
    Color SurfaceHover,
    Color CardBackground,
    Color CardHover,
    Color CardActiveBackground,
    Color Border,
    Color TextPrimary,
    Color TextSecondary,
    Color AccentGateway,
    Color AccentAccount,
    Color AccentAntigravity,
    Color HealthyDot,
    Color WarningDot)
{
    public static SwitcherPalette Dark { get; } = new(
        true, Color.FromArgb(20, 23, 31), Color.FromArgb(30, 35, 48), Color.FromArgb(28, 32, 43),
        Color.FromArgb(37, 42, 56), Color.FromArgb(24, 41, 61), Color.FromArgb(46, 53, 70),
        Color.FromArgb(241, 245, 249), Color.FromArgb(148, 163, 184), Color.FromArgb(59, 130, 246),
        Color.FromArgb(16, 185, 129), Color.FromArgb(14, 165, 233), Color.FromArgb(34, 197, 94), Color.FromArgb(245, 158, 11));

    public static SwitcherPalette Light { get; } = new(
        false, Color.FromArgb(248, 250, 252), Color.FromArgb(241, 245, 249), Color.FromArgb(255, 255, 255),
        Color.FromArgb(244, 247, 251), Color.FromArgb(238, 246, 255), Color.FromArgb(221, 228, 238),
        Color.FromArgb(15, 23, 42), Color.FromArgb(100, 116, 139), Color.FromArgb(37, 99, 235),
        Color.FromArgb(5, 150, 105), Color.FromArgb(2, 132, 199), Color.FromArgb(16, 185, 129), Color.FromArgb(217, 119, 6));

    public Color GetTrackBackground() => IsDark ? Color.FromArgb(25, 29, 40) : Color.FromArgb(238, 242, 247);
    public Color GetActiveCardBackground(Color accent) => BlendColor(CardBackground, accent, IsDark ? 0.16 : 0.08);
    public Color GetSoftTint(Color accent) => BlendColor(CardBackground, accent, IsDark ? 0.22 : 0.12);

    public static Color BlendColor(Color baseColor, Color tintColor, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromArgb(
            Math.Clamp((int)Math.Round(baseColor.R + (tintColor.R - baseColor.R) * t), 0, 255),
            Math.Clamp((int)Math.Round(baseColor.G + (tintColor.G - baseColor.G) * t), 0, 255),
            Math.Clamp((int)Math.Round(baseColor.B + (tintColor.B - baseColor.B) * t), 0, 255));
    }

    public static SwitcherPalette Current()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            if (key?.GetValue("AppsUseLightTheme") is int light && light == 1) return Light;
        }
        catch { }
        return Dark;
    }
}

internal static class UiTypography
{
    public static string PrimaryFamilyName { get; } = ResolveFont(["Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI"], "Microsoft YaHei UI");
    public static string MonoFamilyName { get; } = ResolveFont(["Cascadia Mono", "Consolas", "Microsoft YaHei UI"], "Consolas");

    private static string ResolveFont(string[] candidates, string fallback)
    {
        try
        {
            using var installed = new InstalledFontCollection();
            var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates) if (names.Contains(c)) return c;
        }
        catch { }
        return fallback;
    }

    public static Font CreatePixelFont(double pxAt96Dpi, bool bold, double dpi)
    {
        var scaledPx = (float)Math.Max(12.0, Math.Round(pxAt96Dpi * Math.Max(96.0, dpi) / 96.0, MidpointRounding.AwayFromZero));
        return new Font(PrimaryFamilyName, scaledPx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }

    public static Font CreatePointFont(float pt, bool bold = false) =>
        new(PrimaryFamilyName, pt, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);

    public static void DrawCrispText(Graphics g, string text, Font font, Rectangle bounds, Color foreColor, Color backColor, TextFormatFlags flags)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0) return;
        TextRenderer.DrawText(g, text, font, bounds, foreColor, backColor, flags | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
    }
}

/// <summary>
/// Zero-allocation GDI+ resource cache (SolidBrush, Pen, Font) + shared drawing helpers
/// dramatically reducing per-frame allocations and boosting UI paint/hover FPS.
/// </summary>
internal static class UiPaintCache
{
    private static readonly ConcurrentDictionary<int, SolidBrush> Brushes = new();
    private static readonly ConcurrentDictionary<(int Argb, int Width10, int Dash, bool RoundCap), Pen> Pens = new();
    private static readonly ConcurrentDictionary<(int Px10, bool Bold, int Dpi, bool Mono), Font> Fonts = new();

    public static SolidBrush Brush(Color color) => Brushes.GetOrAdd(color.ToArgb(), static argb => new SolidBrush(Color.FromArgb(argb)));

    public static Pen Pen(Color color, float width = 1f, DashStyle dash = DashStyle.Solid, bool roundCap = false) =>
        Pens.GetOrAdd((color.ToArgb(), Math.Max(1, (int)Math.Round(width * 10f)), (int)dash, roundCap), static k =>
        {
            var p = new Pen(Color.FromArgb(k.Argb), k.Width10 / 10f) { DashStyle = (DashStyle)k.Dash };
            if (k.RoundCap) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round; }
            return p;
        });

    public static Font PixelFont(double pxAt96Dpi, bool bold, double dpi, bool mono = false)
    {
        var effDpi = Math.Max(96, (int)Math.Round(dpi));
        var px10 = (int)Math.Round(pxAt96Dpi * 10.0);
        return Fonts.GetOrAdd((px10, bold, effDpi, mono), static k =>
        {
            var scaledPx = (float)Math.Max(12.0, Math.Round((k.Px10 / 10.0) * k.Dpi / 96.0, MidpointRounding.AwayFromZero));
            return new Font(k.Mono ? UiTypography.MonoFamilyName : UiTypography.PrimaryFamilyName, scaledPx, k.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        });
    }

    public static void DrawRounded(Graphics g, Rectangle rect, Color fill, Color border, int radius, float borderWidth = 1f, DashStyle dash = DashStyle.Solid)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var path = GraphicsPaths.RoundedRect(rect, radius);
        if (fill.A > 0) g.FillPath(Brush(fill), path);
        if (border.A > 0) g.DrawPath(Pen(border, borderWidth, dash), path);
    }

    public static void DisposeAll()
    {
        foreach (var b in Brushes.Values) try { b.Dispose(); } catch { }
        foreach (var p in Pens.Values) try { p.Dispose(); } catch { }
        foreach (var f in Fonts.Values) try { f.Dispose(); } catch { }
        Brushes.Clear(); Pens.Clear(); Fonts.Clear();
    }
}

internal static class UiIcons
{
    public static void Search(Graphics g, Rectangle r, Color c)
    {
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        var d = (int)(r.Width * 0.72f);
        g.DrawEllipse(p, r.Left, r.Top, d, d);
        g.DrawLine(p, r.Left + d - 1, r.Top + d - 1, r.Right, r.Bottom);
    }

    public static void Plus(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.8f, roundCap: true);
        g.DrawLine(p, cx - 4.5f, cy, cx + 4.5f, cy);
        g.DrawLine(p, cx, cy - 4.5f, cx, cy + 4.5f);
    }

    public static void Refresh(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        const float rad = 4.8f;
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawArc(p, cx - rad, cy - rad, rad * 2, rad * 2, 35, 290);
        g.DrawLines(p, [new PointF(cx + rad - 2.3f, cy - rad + 0.5f), new PointF(cx + rad + 0.8f, cy - rad + 2.6f), new PointF(cx + rad + 1.1f, cy - rad - 1.0f)]);
    }

    public static void Eye(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.35f);
        g.DrawArc(p, cx - 6.5f, cy - 4f, 13, 8, 180, 180);
        g.DrawArc(p, cx - 6.5f, cy - 4f, 13, 8, 0, 180);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 1.8f, cy - 1.8f, 3.6f, 3.6f);
    }

    public static void Play(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        g.FillPolygon(UiPaintCache.Brush(c), [new PointF(cx - 3.2f, cy - 4.2f), new PointF(cx + 4.4f, cy), new PointF(cx - 3.2f, cy + 4.2f)]);
    }

    public static void Info(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.35f, roundCap: true);
        g.DrawEllipse(p, cx - 5.2f, cy - 5.2f, 10.4f, 10.4f);
        g.DrawLine(p, cx, cy - 0.8f, cx, cy + 2.8f);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 0.9f, cy - 3.4f, 1.8f, 1.8f);
    }

    public static void Trash(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.35f, roundCap: true);
        g.DrawLine(p, cx - 4.8f, cy - 3.2f, cx + 4.8f, cy - 3.2f);
        g.DrawLine(p, cx - 1.8f, cy - 5.0f, cx + 1.8f, cy - 5.0f);
        g.DrawLines(p, [new PointF(cx - 3.6f, cy - 3.2f), new PointF(cx - 3.0f, cy + 5.0f), new PointF(cx + 3.0f, cy + 5.0f), new PointF(cx + 3.6f, cy - 3.2f)]);
        g.DrawLine(p, cx - 1.2f, cy - 0.8f, cx - 1.0f, cy + 2.8f);
        g.DrawLine(p, cx + 1.2f, cy - 0.8f, cx + 1.0f, cy + 2.8f);
    }

    public static void ExternalLink(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.35f, roundCap: true);
        g.DrawLines(p, [new PointF(cx + 0.5f, cy - 4.0f), new PointF(cx + 4.2f, cy - 4.0f), new PointF(cx + 4.2f, cy - 0.3f)]);
        g.DrawLine(p, cx - 0.5f, cy + 0.6f, cx + 4.0f, cy - 3.8f);
        g.DrawLines(p, [new PointF(cx - 1.0f, cy - 3.5f), new PointF(cx - 4.2f, cy - 3.5f), new PointF(cx - 4.2f, cy + 4.2f), new PointF(cx + 3.5f, cy + 4.2f), new PointF(cx + 3.5f, cy + 1.2f)]);
    }

    public static void Copy(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.3f, roundCap: true);
        g.DrawRectangle(p, cx - 4.0f, cy - 1.2f, 5.8f, 5.8f);
        g.DrawLines(p, [new PointF(cx - 1.6f, cy - 1.5f), new PointF(cx - 1.6f, cy - 4.2f), new PointF(cx + 4.2f, cy - 4.2f), new PointF(cx + 4.2f, cy + 1.6f), new PointF(cx + 2.0f, cy + 1.6f)]);
    }

    public static void ChevronDown(Graphics g, Point center, Color c, float size = 3.5f)
    {
        var p = UiPaintCache.Pen(c, 1.4f, roundCap: true);
        g.DrawLines(p, [new PointF(center.X - size, center.Y - size * 0.45f), new PointF(center.X, center.Y + size * 0.55f), new PointF(center.X + size, center.Y - size * 0.45f)]);
    }

    public static void Check(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.6f, roundCap: true);
        g.DrawLines(p, [new PointF(cx - 4.2f, cy + 0.2f), new PointF(cx - 1.2f, cy + 3.4f), new PointF(cx + 4.6f, cy - 3.2f)]);
    }
}

/// <summary>
/// Unified Win11 borderless rounded Form base shared by dialogs and workbenches.
/// </summary>
internal abstract class ModernFormBase : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WmNcHitTest = 0x0084;
    private const int HtCaption = 2;

    protected SwitcherPalette Palette;
    protected bool DwmRoundedApplied;
    protected int DragHeaderHeight = 52;
    protected int FallbackCornerRadius = 14;
    protected bool AllowEscapeClose = true;

    protected ModernFormBase(SwitcherPalette palette)
    {
        Palette = palette;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        Icon = TrayIconFactory.GetAppWindowIcon();
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected int ScalePx(double dip) => (int)Math.Round(dip * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0, MidpointRounding.AwayFromZero);

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= CsDropShadow; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
        if (DwmRoundedApplied && Region is not null) { Region.Dispose(); Region = null; }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!DwmRoundedApplied && Width > 0 && Height > 0)
        {
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), ScalePx(FallbackCornerRadius));
            Region?.Dispose();
            Region = new Region(path);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!DwmRoundedApplied)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Color.Transparent, Palette.Border, ScalePx(FallbackCornerRadius), 1.2f);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (AllowEscapeClose && keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmNcHitTest && DragHeaderHeight > 0 && (int)m.Result == 1)
        {
            var pt = PointToClient(Cursor.Position);
            if (pt.Y <= ScalePx(DragHeaderHeight) && pt.X < Width - ScalePx(52)) m.Result = (IntPtr)HtCaption;
        }
    }

    protected Panel WrapRoundedInput(TextBox box, int radius = 8, Padding? pad = null)
    {
        var p = pad ?? new Padding(10, 6, 10, 6);
        var (pL, pT, pR, pB) = (ScalePx(p.Left), ScalePx(p.Top), ScalePx(p.Right), ScalePx(p.Bottom));
        var wrap = new Panel { BackColor = Palette.CardBackground, Padding = new Padding(pL, pT, pR, pB) };
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Palette.CardBackground;
        box.ForeColor = Palette.TextPrimary;
        if (box.Multiline)
        {
            box.Dock = DockStyle.Fill;
        }
        else
        {
            void CenterSingleLine()
            {
                var h = Math.Min(Math.Max(16, box.PreferredHeight + 4), Math.Max(16, wrap.ClientSize.Height - 4));
                var y = Math.Max(2, (wrap.ClientSize.Height - h) / 2);
                box.SetBounds(pL, y, Math.Max(20, wrap.ClientSize.Width - pL - pR), h);
            }
            wrap.Resize += (_, _) => CenterSingleLine();
            wrap.Layout += (_, _) => CenterSingleLine();
            box.FontChanged += (_, _) => CenterSingleLine();
        }
        wrap.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, wrap.Width - 1, wrap.Height - 1),
                Palette.CardBackground, box.Focused ? Palette.AccentGateway : Palette.Border, ScalePx(radius));
        };
        box.GotFocus += (_, _) => wrap.Invalidate();
        box.LostFocus += (_, _) => wrap.Invalidate();
        wrap.Controls.Add(box);
        return wrap;
    }

    protected Button MakeFlatButton(string text, bool primary = false, Color? accentOverride = null)
    {
        var accent = accentOverride ?? Palette.AccentGateway;
        var btn = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? accent : Palette.CardBackground,
            ForeColor = primary ? Color.White : Palette.TextPrimary,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = primary ? accent : Palette.Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = primary ? SwitcherPalette.BlendColor(accent, Color.White, 0.12) : Palette.CardHover;
        return btn;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Region?.Dispose(); Region = null; }
        base.Dispose(disposing);
    }
}

internal static class DwmWindowStyling
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    public static bool IsWindows11OrGreater => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public static bool TryApplyWindows11RoundedStyle(IntPtr hwnd, Color borderColor, bool isDark, bool smallCorner = false)
    {
        if (hwnd == IntPtr.Zero || !IsWindows11OrGreater) return false;
        try
        {
            var darkVal = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, 20, ref darkVal, sizeof(int));
            var corner = smallCorner ? 3 : 2;
            var hr = DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            var colorRef = borderColor.R | (borderColor.G << 8) | (borderColor.B << 16);
            _ = DwmSetWindowAttribute(hwnd, 34, ref colorRef, sizeof(int));
            return hr == 0;
        }
        catch { return false; }
    }
}

internal static class GraphicsPaths
{
    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0) return path;
        var r = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        if (r == 0) { path.AddRectangle(bounds); return path; }
        var d = r * 2;
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal static class TrayIconFactory
{
    private const string EmbeddedIconResourceName = "FtcSwitcher.Assets.FtcSwitcher.ico";
    private static readonly ConcurrentDictionary<(SwitcherAppTarget App, CodexModeKind Mode, bool Healthy), Icon> CachedIcons = new();
    private static readonly object AppIconGate = new();
    private static Icon? _cachedAppWindowIcon;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon GetAppWindowIcon()
    {
        lock (AppIconGate)
        {
            if (_cachedAppWindowIcon is not null) return _cachedAppWindowIcon;
            try
            {
                using var stream = typeof(TrayIconFactory).Assembly.GetManifestResourceStream(EmbeddedIconResourceName);
                if (stream is not null) return _cachedAppWindowIcon = new Icon(stream);
            }
            catch { }
            return _cachedAppWindowIcon = BuildIcon(SwitcherAppTarget.Antigravity, CodexModeKind.ChatGptAccount, true);
        }
    }

    public static Icon GetCachedModeIcon(CodexModeKind mode, bool healthy) => GetCachedAppIcon(SwitcherAppTarget.Codex, mode, healthy);
    public static Icon GetCachedAppIcon(SwitcherAppTarget app, CodexModeKind mode, bool healthy) =>
        CachedIcons.GetOrAdd((app, mode, healthy), static k => BuildIcon(k.App, k.Mode, k.Healthy));

    public static void DisposeCachedIcons()
    {
        foreach (var icon in CachedIcons.Values) try { icon.Dispose(); } catch { }
        CachedIcons.Clear();
        lock (AppIconGate) { try { _cachedAppWindowIcon?.Dispose(); } catch { } _cachedAppWindowIcon = null; }
        UiPaintCache.DisposeAll();
    }

    private static Icon BuildIcon(SwitcherAppTarget app, CodexModeKind mode, bool healthy)
    {
        const int hi = 128;
        using var hiBmp = new Bitmap(hi, hi, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(hiBmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            var (topStart, topEnd, botStart, botEnd, rimStart, rimEnd) = app == SwitcherAppTarget.Antigravity
                ? (Color.FromArgb(56, 206, 255), Color.FromArgb(37, 99, 235), Color.FromArgb(52, 211, 153), Color.FromArgb(14, 165, 233), Color.FromArgb(185, 56, 189, 248), Color.FromArgb(160, 52, 211, 153))
                : mode == CodexModeKind.CustomGateway
                    ? (Color.FromArgb(96, 165, 250), Color.FromArgb(59, 130, 246), Color.FromArgb(129, 140, 248), Color.FromArgb(37, 99, 235), Color.FromArgb(185, 96, 165, 250), Color.FromArgb(165, 129, 140, 248))
                    : (Color.FromArgb(74, 232, 168), Color.FromArgb(16, 185, 129), Color.FromArgb(45, 212, 191), Color.FromArgb(13, 148, 136), Color.FromArgb(185, 52, 211, 153), Color.FromArgb(160, 45, 212, 191));

            var sqRect = new Rectangle(4, 4, hi - 8, hi - 8);
            using var sqPath = GraphicsPaths.RoundedRect(sqRect, 28);
            using (var bgBrush = new LinearGradientBrush(new Point(4, 4), new Point(hi - 4, hi - 4), Color.FromArgb(9, 16, 32), Color.FromArgb(16, 28, 52)))
                g.FillPath(bgBrush, sqPath);

            const float cx = hi * 0.5f, cy = hi * 0.5f;
            DrawOrbitalArrow(g, cx, cy, 35.5f, 14.5f, 196f, 132f, topStart, topEnd);
            DrawOrbitalArrow(g, cx, cy, 35.5f, 14.5f, 16f, 132f, botStart, botEnd);

            const float sR = 19f, iR = 5.6f;
            using (var star = new GraphicsPath())
            {
                star.AddBezier(new PointF(cx, cy - sR), new PointF(cx, cy - iR), new PointF(cx + iR, cy), new PointF(cx + sR, cy));
                star.AddBezier(new PointF(cx + sR, cy), new PointF(cx + iR, cy), new PointF(cx, cy + iR), new PointF(cx, cy + sR));
                star.AddBezier(new PointF(cx, cy + sR), new PointF(cx, cy + iR), new PointF(cx - iR, cy), new PointF(cx - sR, cy));
                star.AddBezier(new PointF(cx - sR, cy), new PointF(cx - iR, cy), new PointF(cx, cy - iR), new PointF(cx, cy - sR));
                star.CloseFigure();
                g.FillPath(UiPaintCache.Brush(Color.White), star);
            }

            using (var rimBrush = new LinearGradientBrush(new Point(4, 4), new Point(hi - 4, hi - 4), rimStart, rimEnd))
            using (var rimPen = new Pen(rimBrush, 3.2f))
                g.DrawPath(rimPen, sqPath);

            if (!healthy)
            {
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(15, 23, 42)), 80, 80, 44, 44);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 158, 11)), 88, 88, 28, 28);
            }
        }

        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var fg = Graphics.FromImage(bmp))
        {
            fg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            fg.DrawImage(hiBmp, new Rectangle(0, 0, 32, 32), new Rectangle(0, 0, hi, hi), GraphicsUnit.Pixel);
        }

        var hIcon = bmp.GetHicon();
        try { using var temp = Icon.FromHandle(hIcon); return (Icon)temp.Clone(); }
        finally { DestroyIcon(hIcon); }
    }

    private static void DrawOrbitalArrow(Graphics g, float cx, float cy, float radius, float strokeW, float startDeg, float sweepDeg, Color cStart, Color cEnd)
    {
        var startRad = startDeg * MathF.PI / 180f;
        var endRad = (startDeg + sweepDeg) * MathF.PI / 180f;
        var pStart = new PointF(cx + radius * MathF.Cos(startRad), cy + radius * MathF.Sin(startRad));
        var pEnd = new PointF(cx + radius * MathF.Cos(endRad), cy + radius * MathF.Sin(endRad));
        var (dx, dy) = (pEnd.X - pStart.X, pEnd.Y - pStart.Y);
        var dLen = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
        var (ux, uy) = (dx / dLen, dy / dLen);

        using var grad = new LinearGradientBrush(new PointF(pStart.X - ux * strokeW * 1.4f, pStart.Y - uy * strokeW * 1.4f), new PointF(pEnd.X + ux * strokeW * 1.4f, pEnd.Y + uy * strokeW * 1.4f), cStart, cEnd) { WrapMode = WrapMode.TileFlipXY };
        using (var pen = new Pen(grad, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Flat })
            g.DrawArc(pen, new RectangleF(cx - radius, cy - radius, radius * 2, radius * 2), startDeg, sweepDeg - 10f);

        var (tx, ty, nx, ny) = (-MathF.Sin(endRad), MathF.Cos(endRad), MathF.Cos(endRad), MathF.Sin(endRad));
        float hL = strokeW * 1.62f, wS = strokeW * 1.06f;
        using var head = new GraphicsPath();
        head.AddPolygon([
            new PointF(pEnd.X + tx * hL * 0.42f, pEnd.Y + ty * hL * 0.42f),
            new PointF(pEnd.X - tx * hL * 0.60f + nx * wS, pEnd.Y - ty * hL * 0.60f + ny * wS),
            new PointF(pEnd.X - tx * hL * 0.34f, pEnd.Y - ty * hL * 0.34f),
            new PointF(pEnd.X - tx * hL * 0.60f - nx * wS, pEnd.Y - ty * hL * 0.60f - ny * wS)
        ]);
        using var joinPen = new Pen(grad, 2.2f) { LineJoin = LineJoin.Round };
        g.FillPath(grad, head);
        g.DrawPath(joinPen, head);
    }
}
