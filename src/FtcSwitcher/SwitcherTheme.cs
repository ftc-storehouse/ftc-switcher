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
    private static readonly ConcurrentDictionary<(SwitcherAppTarget App, CodexModeKind Mode, bool Healthy), Icon> CachedIcons = new();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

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
    }

    private static Icon BuildIcon(SwitcherAppTarget app, CodexModeKind mode, bool healthy)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            Color fill;
            string glyph;
            if (app == SwitcherAppTarget.Antigravity)
            {
                fill = Color.FromArgb(14, 165, 233);
                glyph = "G";
            }
            else if (mode == CodexModeKind.CustomGateway)
            {
                fill = Color.FromArgb(59, 130, 246);
                glyph = "A";
            }
            else
            {
                fill = Color.FromArgb(16, 185, 129);
                glyph = "C";
            }

            using var bgPath = GraphicsPaths.RoundedRect(new Rectangle(2, 2, 28, 28), 8);
            using var bgBrush = new SolidBrush(fill);
            g.FillPath(bgBrush, bgPath);

            using var font = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            TextRenderer.DrawText(
                g,
                glyph,
                font,
                new Rectangle(2, 2, 28, 28),
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            if (!healthy)
            {
                using var warnBg = new SolidBrush(Color.FromArgb(24, 24, 28));
                using var warnDot = new SolidBrush(Color.FromArgb(245, 158, 11));
                g.FillEllipse(warnBg, 20, 20, 11, 11);
                g.FillEllipse(warnDot, 22, 22, 7, 7);
            }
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
}
