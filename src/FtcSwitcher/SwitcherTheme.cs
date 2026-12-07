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
        IsDark: true,
        Surface: Color.FromArgb(20, 23, 31),
        SurfaceHover: Color.FromArgb(30, 35, 48),
        CardBackground: Color.FromArgb(28, 32, 43),
        CardHover: Color.FromArgb(37, 42, 56),
        CardActiveBackground: Color.FromArgb(24, 41, 61),
        Border: Color.FromArgb(46, 53, 70),
        TextPrimary: Color.FromArgb(241, 245, 249),
        TextSecondary: Color.FromArgb(148, 163, 184),
        AccentGateway: Color.FromArgb(59, 130, 246),
        AccentAccount: Color.FromArgb(16, 185, 129),
        AccentAntigravity: Color.FromArgb(14, 165, 233),
        HealthyDot: Color.FromArgb(34, 197, 94),
        WarningDot: Color.FromArgb(245, 158, 11));

    public static SwitcherPalette Light { get; } = new(
        IsDark: false,
        Surface: Color.FromArgb(248, 250, 252),
        SurfaceHover: Color.FromArgb(241, 245, 249),
        CardBackground: Color.FromArgb(255, 255, 255),
        CardHover: Color.FromArgb(244, 247, 251),
        CardActiveBackground: Color.FromArgb(238, 246, 255),
        Border: Color.FromArgb(221, 228, 238),
        TextPrimary: Color.FromArgb(15, 23, 42),
        TextSecondary: Color.FromArgb(100, 116, 139),
        AccentGateway: Color.FromArgb(37, 99, 235),
        AccentAccount: Color.FromArgb(5, 150, 105),
        AccentAntigravity: Color.FromArgb(2, 132, 199),
        HealthyDot: Color.FromArgb(16, 185, 129),
        WarningDot: Color.FromArgb(217, 119, 6));

    public Color GetTrackBackground() =>
        IsDark ? Color.FromArgb(25, 29, 40) : Color.FromArgb(238, 242, 247);

    public Color GetActiveCardBackground(Color accent) =>
        BlendColor(CardBackground, accent, IsDark ? 0.16 : 0.08);

    public Color GetSoftTint(Color accent) =>
        BlendColor(CardBackground, accent, IsDark ? 0.22 : 0.12);

    public static Color BlendColor(Color baseColor, Color tintColor, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        var r = (int)Math.Round(baseColor.R + ((tintColor.R - baseColor.R) * t));
        var g = (int)Math.Round(baseColor.G + ((tintColor.G - baseColor.G) * t));
        var b = (int)Math.Round(baseColor.B + ((tintColor.B - baseColor.B) * t));
        return Color.FromArgb(Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
    }

    public static SwitcherPalette Current()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            if (key?.GetValue("AppsUseLightTheme") is int light && light == 1)
            {
                return Light;
            }
        }
        catch
        {
        }

        return Dark;
    }
}

internal static class UiTypography
{
    public static string PrimaryFamilyName { get; } = ResolvePrimaryUiFont();
    public static string MonoFamilyName { get; } = ResolveMonoFont();

    private static string ResolvePrimaryUiFont()
    {
        try
        {
            using var installed = new InstalledFontCollection();
            var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" })
            {
                if (names.Contains(candidate))
                {
                    return candidate;
                }
            }
        }
        catch
        {
        }

        return "Microsoft YaHei UI";
    }

    private static string ResolveMonoFont()
    {
        try
        {
            using var installed = new InstalledFontCollection();
            var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in new[] { "Cascadia Mono", "Consolas", "Microsoft YaHei UI" })
            {
                if (names.Contains(candidate))
                {
                    return candidate;
                }
            }
        }
        catch
        {
        }

        return "Consolas";
    }

    public static Font CreatePixelFont(double pxAt96Dpi, bool bold, double dpi)
    {
        var scaledPx = (float)Math.Max(12.0, Math.Round(pxAt96Dpi * Math.Max(96.0, dpi) / 96.0, MidpointRounding.AwayFromZero));
        return new Font(PrimaryFamilyName, scaledPx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }

    public static Font CreatePointFont(float pt, bool bold = false) =>
        new(PrimaryFamilyName, pt, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);

    public static void DrawCrispText(
        Graphics g,
        string text,
        Font font,
        Rectangle bounds,
        Color foreColor,
        Color backColor,
        TextFormatFlags flags)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        TextRenderer.DrawText(
            g,
            text,
            font,
            bounds,
            foreColor,
            backColor,
            flags | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
    }
}

internal static class DwmWindowStyling
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;

    private const int DwmwcpRound = 2;
    private const int DwmwcpRoundSmall = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    public static bool IsWindows11OrGreater => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public static bool TryApplyWindows11RoundedStyle(IntPtr hwnd, Color borderColor, bool isDark, bool smallCorner = false)
    {
        if (hwnd == IntPtr.Zero || !IsWindows11OrGreater)
        {
            return false;
        }

        try
        {
            var darkVal = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkVal, sizeof(int));

            var corner = smallCorner ? DwmwcpRoundSmall : DwmwcpRound;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            var colorRef = borderColor.R | (borderColor.G << 8) | (borderColor.B << 16);
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref colorRef, sizeof(int));

            return hr == 0;
        }
        catch
        {
            return false;
        }
    }
}

internal static class GraphicsPaths
{
    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return path;
        }

        var r = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        if (r == 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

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
            if (_cachedAppWindowIcon is not null)
            {
                return _cachedAppWindowIcon;
            }

            try
            {
                using var stream = typeof(TrayIconFactory).Assembly.GetManifestResourceStream(EmbeddedIconResourceName);
                if (stream is not null)
                {
                    _cachedAppWindowIcon = new Icon(stream);
                    return _cachedAppWindowIcon;
                }
            }
            catch
            {
            }

            _cachedAppWindowIcon = BuildIcon(SwitcherAppTarget.Antigravity, CodexModeKind.ChatGptAccount, healthy: true);
            return _cachedAppWindowIcon;
        }
    }

    public static Icon GetCachedModeIcon(CodexModeKind mode, bool healthy) =>
        GetCachedAppIcon(SwitcherAppTarget.Codex, mode, healthy);

    public static Icon GetCachedAppIcon(SwitcherAppTarget app, CodexModeKind mode, bool healthy) =>
        CachedIcons.GetOrAdd((app, mode, healthy), static key => BuildIcon(key.App, key.Mode, key.Healthy));

    public static void DisposeCachedIcons()
    {
        foreach (var icon in CachedIcons.Values)
        {
            try { icon.Dispose(); } catch { }
        }

        CachedIcons.Clear();
        lock (AppIconGate)
        {
            try { _cachedAppWindowIcon?.Dispose(); } catch { }
            _cachedAppWindowIcon = null;
        }
    }

    private static Icon BuildIcon(SwitcherAppTarget app, CodexModeKind mode, bool healthy)
    {
        // Render 4x supersampled (128 -> 32) dual-orbital swap arrows + AI spark matching FtcSwitcher.ico
        const int hi = 128;
        using var hiBmp = new Bitmap(hi, hi, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(hiBmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            Color topStart, topEnd, botStart, botEnd, rimStart, rimEnd;
            if (app == SwitcherAppTarget.Antigravity)
            {
                // Antigravity active: electric sky-cyan / cobalt primary + subtle teal partner
                topStart = Color.FromArgb(255, 56, 206, 255);
                topEnd = Color.FromArgb(255, 37, 99, 235);
                botStart = Color.FromArgb(255, 52, 211, 153);
                botEnd = Color.FromArgb(255, 14, 165, 233);
                rimStart = Color.FromArgb(185, 56, 189, 248);
                rimEnd = Color.FromArgb(160, 52, 211, 153);
            }
            else if (mode == CodexModeKind.CustomGateway)
            {
                // Codex Gateway active: cobalt / indigo dual arrows
                topStart = Color.FromArgb(255, 96, 165, 250);
                topEnd = Color.FromArgb(255, 59, 130, 246);
                botStart = Color.FromArgb(255, 129, 140, 248);
                botEnd = Color.FromArgb(255, 37, 99, 235);
                rimStart = Color.FromArgb(185, 96, 165, 250);
                rimEnd = Color.FromArgb(165, 129, 140, 248);
            }
            else
            {
                // Codex ChatGPT Account active: mint-emerald / teal primary
                topStart = Color.FromArgb(255, 74, 232, 168);
                topEnd = Color.FromArgb(255, 16, 185, 129);
                botStart = Color.FromArgb(255, 45, 212, 191);
                botEnd = Color.FromArgb(255, 13, 148, 136);
                rimStart = Color.FromArgb(185, 52, 211, 153);
                rimEnd = Color.FromArgb(160, 45, 212, 191);
            }

            var sqRect = new Rectangle(4, 4, hi - 8, hi - 8);
            using var sqPath = GraphicsPaths.RoundedRect(sqRect, 28);
            using (var bgBrush = new LinearGradientBrush(
                new Point(sqRect.Left, sqRect.Top),
                new Point(sqRect.Right, sqRect.Bottom),
                Color.FromArgb(255, 9, 16, 32),
                Color.FromArgb(255, 16, 28, 52)))
            {
                g.FillPath(bgBrush, sqPath);
            }

            const float cx = hi * 0.5f;
            const float cy = hi * 0.5f;
            const float orbitR = 35.5f;
            const float strokeW = 14.5f;

            DrawTrayOrbitalArrow(g, cx, cy, orbitR, strokeW, 196f, 132f, topStart, topEnd);
            DrawTrayOrbitalArrow(g, cx, cy, orbitR, strokeW, 16f, 132f, botStart, botEnd);

            // Central crisp 4-point AI spark
            const float sparkR = 19f;
            const float innerR = 5.6f;
            using (var star = new GraphicsPath())
            {
                star.AddBezier(new PointF(cx, cy - sparkR), new PointF(cx, cy - innerR), new PointF(cx + innerR, cy), new PointF(cx + sparkR, cy));
                star.AddBezier(new PointF(cx + sparkR, cy), new PointF(cx + innerR, cy), new PointF(cx, cy + innerR), new PointF(cx, cy + sparkR));
                star.AddBezier(new PointF(cx, cy + sparkR), new PointF(cx, cy + innerR), new PointF(cx - innerR, cy), new PointF(cx - sparkR, cy));
                star.AddBezier(new PointF(cx - sparkR, cy), new PointF(cx - innerR, cy), new PointF(cx, cy - innerR), new PointF(cx, cy - sparkR));
                star.CloseFigure();
                using var starBrush = new SolidBrush(Color.White);
                g.FillPath(starBrush, star);
            }

            using (var rimBrush = new LinearGradientBrush(
                new Point(sqRect.Left, sqRect.Top),
                new Point(sqRect.Right, sqRect.Bottom),
                rimStart,
                rimEnd))
            using (var rimPen = new Pen(rimBrush, 3.2f))
            {
                g.DrawPath(rimPen, sqPath);
            }

            if (!healthy)
            {
                using var warnBg = new SolidBrush(Color.FromArgb(255, 15, 23, 42));
                using var warnDot = new SolidBrush(Color.FromArgb(255, 245, 158, 11));
                g.FillEllipse(warnBg, 80, 80, 44, 44);
                g.FillEllipse(warnDot, 88, 88, 28, 28);
            }
        }

        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var fg = Graphics.FromImage(bmp))
        {
            fg.SmoothingMode = SmoothingMode.HighQuality;
            fg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            fg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            fg.Clear(Color.Transparent);
            fg.DrawImage(hiBmp, new Rectangle(0, 0, 32, 32), new Rectangle(0, 0, hi, hi), GraphicsUnit.Pixel);
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static void DrawTrayOrbitalArrow(
        Graphics g,
        float cx,
        float cy,
        float radius,
        float strokeW,
        float startDeg,
        float sweepDeg,
        Color cStart,
        Color cEnd)
    {
        var arcRect = new RectangleF(cx - radius, cy - radius, radius * 2, radius * 2);
        var startRad = startDeg * MathF.PI / 180f;
        var endRad = (startDeg + sweepDeg) * MathF.PI / 180f;
        var pStart = new PointF(cx + radius * MathF.Cos(startRad), cy + radius * MathF.Sin(startRad));
        var pEnd = new PointF(cx + radius * MathF.Cos(endRad), cy + radius * MathF.Sin(endRad));

        float dx = pEnd.X - pStart.X;
        float dy = pEnd.Y - pStart.Y;
        float dLen = MathF.Sqrt(dx * dx + dy * dy);
        float ux = dx / MathF.Max(1f, dLen);
        float uy = dy / MathF.Max(1f, dLen);

        using var grad = new LinearGradientBrush(
            new PointF(pStart.X - ux * strokeW * 1.4f, pStart.Y - uy * strokeW * 1.4f),
            new PointF(pEnd.X + ux * strokeW * 1.4f, pEnd.Y + uy * strokeW * 1.4f),
            cStart,
            cEnd)
        {
            WrapMode = WrapMode.TileFlipXY
        };

        using (var pen = new Pen(grad, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Flat })
        {
            g.DrawArc(pen, arcRect, startDeg, sweepDeg - 10f);
        }

        float tx = -MathF.Sin(endRad);
        float ty = MathF.Cos(endRad);
        float nx = MathF.Cos(endRad);
        float ny = MathF.Sin(endRad);

        float headLen = strokeW * 1.62f;
        float wingSpan = strokeW * 1.06f;
        var tip = new PointF(pEnd.X + tx * (headLen * 0.42f), pEnd.Y + ty * (headLen * 0.42f));
        var outerWing = new PointF(pEnd.X - tx * (headLen * 0.60f) + nx * wingSpan, pEnd.Y - ty * (headLen * 0.60f) + ny * wingSpan);
        var innerWing = new PointF(pEnd.X - tx * (headLen * 0.60f) - nx * wingSpan, pEnd.Y - ty * (headLen * 0.60f) - ny * wingSpan);
        var notch = new PointF(pEnd.X - tx * (headLen * 0.34f), pEnd.Y - ty * (headLen * 0.34f));

        using var headPath = new GraphicsPath();
        headPath.AddPolygon([tip, outerWing, notch, innerWing]);
        using var joinPen = new Pen(grad, 2.2f) { LineJoin = LineJoin.Round };
        g.FillPath(grad, headPath);
        g.DrawPath(joinPen, headPath);
    }
}
