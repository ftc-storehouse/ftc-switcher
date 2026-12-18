using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FtcSwitcher;

internal sealed record ThemePresetOption(string Id, string DisplayName, string Tagline, SwitcherPalette Palette);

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

    public static SwitcherPalette CloudCream { get; } = new(
        false, Color.FromArgb(247, 249, 253), Color.FromArgb(239, 244, 252), Color.FromArgb(255, 255, 255),
        Color.FromArgb(243, 247, 254), Color.FromArgb(235, 244, 255), Color.FromArgb(223, 231, 243),
        Color.FromArgb(22, 31, 51), Color.FromArgb(107, 120, 146), Color.FromArgb(79, 124, 255),
        Color.FromArgb(16, 178, 132), Color.FromArgb(38, 154, 243), Color.FromArgb(22, 190, 138), Color.FromArgb(245, 158, 11));

    public static SwitcherPalette SakuraMochi { get; } = new(
        false, Color.FromArgb(254, 246, 249), Color.FromArgb(252, 236, 243), Color.FromArgb(255, 255, 255),
        Color.FromArgb(253, 242, 247), Color.FromArgb(254, 234, 243), Color.FromArgb(244, 217, 229),
        Color.FromArgb(58, 28, 44), Color.FromArgb(148, 104, 124), Color.FromArgb(168, 85, 247),
        Color.FromArgb(244, 114, 182), Color.FromArgb(236, 72, 153), Color.FromArgb(16, 185, 129), Color.FromArgb(245, 158, 11));

    public static SwitcherPalette TaroMist { get; } = new(
        false, Color.FromArgb(247, 245, 254), Color.FromArgb(239, 235, 252), Color.FromArgb(255, 255, 255),
        Color.FromArgb(244, 240, 254), Color.FromArgb(237, 232, 255), Color.FromArgb(225, 217, 246),
        Color.FromArgb(35, 28, 62), Color.FromArgb(116, 107, 148), Color.FromArgb(124, 58, 237),
        Color.FromArgb(99, 102, 241), Color.FromArgb(139, 92, 246), Color.FromArgb(16, 185, 129), Color.FromArgb(245, 158, 11));

    public static SwitcherPalette MatchaLatte { get; } = new(
        false, Color.FromArgb(246, 249, 245), Color.FromArgb(236, 243, 235), Color.FromArgb(255, 255, 255),
        Color.FromArgb(242, 248, 241), Color.FromArgb(232, 246, 237), Color.FromArgb(215, 230, 217),
        Color.FromArgb(24, 44, 34), Color.FromArgb(96, 124, 108), Color.FromArgb(13, 148, 136),
        Color.FromArgb(16, 163, 109), Color.FromArgb(22, 163, 74), Color.FromArgb(22, 163, 74), Color.FromArgb(217, 119, 6));

    public static SwitcherPalette MidnightBerry { get; } = new(
        true, Color.FromArgb(19, 22, 37), Color.FromArgb(29, 34, 56), Color.FromArgb(26, 31, 52),
        Color.FromArgb(35, 42, 69), Color.FromArgb(34, 38, 72), Color.FromArgb(52, 60, 94),
        Color.FromArgb(243, 244, 255), Color.FromArgb(156, 163, 196), Color.FromArgb(129, 140, 248),
        Color.FromArgb(52, 211, 153), Color.FromArgb(167, 139, 250), Color.FromArgb(52, 211, 153), Color.FromArgb(251, 191, 36));

    public static SwitcherPalette ObsidianAurora { get; } = new(
        true, Color.FromArgb(17, 20, 26), Color.FromArgb(27, 32, 42), Color.FromArgb(24, 29, 38),
        Color.FromArgb(33, 40, 53), Color.FromArgb(20, 44, 58), Color.FromArgb(46, 54, 70),
        Color.FromArgb(241, 245, 249), Color.FromArgb(148, 163, 184), Color.FromArgb(56, 189, 248),
        Color.FromArgb(16, 185, 129), Color.FromArgb(14, 165, 233), Color.FromArgb(34, 197, 94), Color.FromArgb(245, 158, 11));

    public static IReadOnlyList<ThemePresetOption> Presets { get; } =
    [
        new("cloud_cream", "奶霜晴空", "清透奶油白 · 天空蓝", CloudCream),
        new("sakura_mochi", "樱花布丁", "温柔粉白 · 少女甜感", SakuraMochi),
        new("taro_mist", "香芋星雾", "淡紫云雾 · 高级氛围", TaroMist),
        new("matcha_latte", "抹茶拿铁", "燕麦奶绿 · 护眼治愈", MatchaLatte),
        new("midnight_berry", "星夜蓝莓", "微醺深靛 · 霓虹紫光", MidnightBerry),
        new("obsidian_aurora", "曜石极光", "深邃暗黑 · 冰蓝极光", ObsidianAurora),
        new("auto", "跟随系统", "自动匹配 Windows 浅/深", Light)
    ];

    public Color GetTrackBackground() => IsDark ? BlendColor(Surface, Border, 0.28) : BlendColor(Surface, Border, 0.34);
    public Color GetActiveCardBackground(Color accent) => BlendColor(CardBackground, accent, IsDark ? 0.16 : 0.08);
    public Color GetSoftTint(Color accent) => BlendColor(CardBackground, accent, IsDark ? 0.22 : 0.13);

    public static Color BlendColor(Color baseColor, Color tintColor, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromArgb(
            Math.Clamp((int)Math.Round(baseColor.R + (tintColor.R - baseColor.R) * t), 0, 255),
            Math.Clamp((int)Math.Round(baseColor.G + (tintColor.G - baseColor.G) * t), 0, 255),
            Math.Clamp((int)Math.Round(baseColor.B + (tintColor.B - baseColor.B) * t), 0, 255));
    }

    public static bool TryParseHexColor(string? raw, out Color color)
    {
        color = Color.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().TrimStart('#');
        if (s.Length != 6) return false;
        if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var rgb)) return false;
        color = Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        return true;
    }

    public static string ToHexColor(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public SwitcherPalette WithCustomAccent(Color accent)
    {
        var alt = BlendColor(accent, IsDark ? Color.White : Color.FromArgb(16, 185, 129), 0.22);
        return this with
        {
            AccentAntigravity = accent,
            AccentGateway = accent,
            AccentAccount = alt,
            CardActiveBackground = BlendColor(CardBackground, accent, IsDark ? 0.18 : 0.10)
        };
    }

    public static SwitcherPalette FromSettings(SwitcherSettings? settings)
    {
        var preset = (settings?.UiThemePreset ?? "cloud_cream").Trim().ToLowerInvariant();
        var pal = preset switch
        {
            "auto" => Current(),
            "sakura_mochi" => SakuraMochi,
            "taro_mist" => TaroMist,
            "matcha_latte" => MatchaLatte,
            "midnight_berry" => MidnightBerry,
            "obsidian_aurora" => ObsidianAurora,
            "cloud_cream" => CloudCream,
            _ => Current()
        };
        if (TryParseHexColor(settings?.UiCustomAccentHex, out var custom))
            pal = pal.WithCustomAccent(custom);
        return pal;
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

internal static class UiStyleMetrics
{
    public static int CardRadius(UiCornerStyle style) => style switch
    {
        UiCornerStyle.CuteRound => 16,
        UiCornerStyle.Crisp => 8,
        _ => 12
    };

    public static int ButtonRadius(UiCornerStyle style) => style switch
    {
        UiCornerStyle.CuteRound => 11,
        UiCornerStyle.Crisp => 6,
        _ => 8
    };
}

internal static class UiRings
{
    public static Color QuotaToneColor(double? pct, Color normalAccent, SwitcherPalette palette)
    {
        if (!pct.HasValue) return palette.TextSecondary;
        if (pct.Value <= 10.0) return Color.FromArgb(239, 68, 68);
        if (pct.Value < 30.0) return palette.WarningDot;
        return normalAccent;
    }

    public static void DrawQuotaRing(
        Graphics g,
        RectangleF bounds,
        double? percent,
        Color ringColor,
        Color trackColor,
        Color bgColor,
        string centerText,
        string topTitle,
        string? bottomSub,
        SwitcherPalette palette,
        double dpi,
        float strokeWidth)
    {
        if (bounds.Width <= 10 || bounds.Height <= 10) return;
        var pad = strokeWidth * 0.65f;
        var arcRect = new RectangleF(bounds.X + pad, bounds.Y + pad, bounds.Width - pad * 2, bounds.Height - pad * 2);

        // Soft ambient ring track
        g.DrawEllipse(UiPaintCache.Pen(trackColor, strokeWidth), arcRect);

        // Active rounded progress arc (starts at 12 o'clock = -90 deg)
        if (percent.HasValue)
        {
            var clamped = Math.Clamp(percent.Value, 0.0, 100.0);
            if (clamped > 0.2)
            {
                var sweep = (float)(360.0 * clamped / 100.0);
                // Soft outer halo for luxury glow
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(palette.IsDark ? 48 : 34, ringColor), strokeWidth + 3.2f, roundCap: true), arcRect, -90f, sweep);
                g.DrawArc(UiPaintCache.Pen(ringColor, strokeWidth, roundCap: true), arcRect, -90f, sweep);
            }
        }

        // Soft subtle inner tinted disc for premium depth
        var innerInset = strokeWidth * 0.85f;
        var discRect = RectangleF.Inflate(arcRect, -innerInset, -innerInset);
        g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(bgColor, ringColor, palette.IsDark ? 0.08 : 0.04)), discRect);
        var discColor = SwitcherPalette.BlendColor(bgColor, ringColor, palette.IsDark ? 0.08 : 0.04);

        var safePad = (int)Math.Ceiling(strokeWidth + 4f);
        var safeInner = Rectangle.Inflate(Rectangle.Round(arcRect), -safePad, -safePad);
        var centerFont = UiPaintCache.PixelFont(bounds.Width >= 70 ? 15.5 : 14.0, true, dpi);
        UiTypography.DrawCrispText(g, centerText, centerFont, safeInner,
            palette.TextPrimary, discColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        if (!string.IsNullOrWhiteSpace(topTitle))
        {
            var titleY = (int)bounds.Bottom + 3;
            var titleH = (int)Math.Round(15 * dpi / 96.0);
            var titleRect = new Rectangle((int)bounds.X - 10, titleY, (int)bounds.Width + 20, titleH);
            UiTypography.DrawCrispText(g, topTitle, UiPaintCache.PixelFont(10.8, true, dpi), titleRect, palette.TextPrimary, bgColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            if (!string.IsNullOrWhiteSpace(bottomSub))
            {
                var subRect = new Rectangle((int)bounds.X - 10, titleY + titleH - 1, (int)bounds.Width + 20, (int)Math.Round(13 * dpi / 96.0));
                UiTypography.DrawCrispText(g, bottomSub, UiPaintCache.PixelFont(9.5, false, dpi), subRect, palette.TextSecondary, bgColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }
}

internal static class UiTypography
{
    public static string PrimaryFamilyName { get; } = ResolveFont(["Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI"], "Microsoft YaHei UI");
    public static string NumericFamilyName { get; } = ResolveFont(["Segoe UI", "Microsoft YaHei UI", "Arial"], "Segoe UI");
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

        var effFlags = flags | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        if (backColor != Color.Transparent && backColor.A == 255)
        {
            TextRenderer.DrawText(g, text, font, bounds, foreColor, backColor, effFlags);
            return;
        }

        // Native Win32 GDI ClearType with TRANSPARENT bkmode blends sharply against opaque painted surfaces,
        // gradients, and rounded pills without GDI+ grayscale blur.
        TextRenderer.DrawText(g, text, font, bounds, foreColor, effFlags);
    }

    /// <summary>
    /// Crisp native ClearType text rendering over gradients and painted surfaces (opaque WinForms controls).
    /// </summary>
    public static void DrawAntiAliasedText(Graphics g, string text, Font font, Rectangle bounds, Color foreColor,
        StringAlignment align = StringAlignment.Center, StringAlignment lineAlign = StringAlignment.Center, bool ellipsis = true)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0) return;
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        flags |= align switch
        {
            StringAlignment.Center => TextFormatFlags.HorizontalCenter,
            StringAlignment.Far => TextFormatFlags.Right,
            _ => TextFormatFlags.Left
        };
        flags |= lineAlign switch
        {
            StringAlignment.Center => TextFormatFlags.VerticalCenter,
            StringAlignment.Far => TextFormatFlags.Bottom,
            _ => TextFormatFlags.Top
        };
        if (ellipsis) flags |= TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, text, font, bounds, foreColor, flags);
    }

    /// <summary>
    /// High-contrast grid-fitted text specifically for alpha-channel Format32bppPArgb surfaces
    /// (UpdateLayeredWindow desktop orb &amp; transparent PNG exports) where GDI TextRenderer cannot preserve alpha.
    /// </summary>
    public static void DrawLayeredAlphaText(Graphics g, string text, Font font, RectangleF bounds, Color foreColor, bool addContrastShadow = false)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0f || bounds.Height <= 0f) return;
        var prevHint = g.TextRenderingHint;
        var prevContrast = g.TextContrast;
        var prevComp = g.CompositingQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.TextContrast = 0; // Maximum stroke sharpness (gamma 1.0 instead of washed-out default 4)
        g.CompositingQuality = CompositingQuality.HighQuality;
        var snapped = new RectangleF(MathF.Round(bounds.X), MathF.Round(bounds.Y), MathF.Round(bounds.Width), MathF.Round(bounds.Height));
        using var sf = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            HotkeyPrefix = HotkeyPrefix.None
        };
        if (addContrastShadow)
        {
            var shRect = new RectangleF(snapped.X, snapped.Y + 1f, snapped.Width, snapped.Height);
            g.DrawString(text, font, UiPaintCache.Brush(Color.FromArgb(135, 8, 12, 24)), shRect, sf);
        }
        g.DrawString(text, font, UiPaintCache.Brush(foreColor), snapped, sf);
        g.TextRenderingHint = prevHint;
        g.TextContrast = prevContrast;
        g.CompositingQuality = prevComp;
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
    private static readonly ConcurrentDictionary<(int Px10, bool Bold, int Dpi, int FamilyKind), Font> Fonts = new();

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
        return Fonts.GetOrAdd((px10, bold, effDpi, mono ? 1 : 0), static k =>
        {
            var scaledPx = (float)Math.Max(12.0, Math.Round((k.Px10 / 10.0) * k.Dpi / 96.0, MidpointRounding.AwayFromZero));
            return new Font(k.FamilyKind == 1 ? UiTypography.MonoFamilyName : UiTypography.PrimaryFamilyName, scaledPx, k.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        });
    }

    /// <summary>
    /// Unclamped pixel font (min 9px) for compact badges, mini 1:1 orb chips, and micro captions
    /// that must scale down cleanly without overflowing small bounds.
    /// </summary>
    public static Font ExactPixelFont(double pxAt96Dpi, bool bold, double dpi, bool mono = false)
    {
        var effDpi = Math.Max(96, (int)Math.Round(dpi));
        var scaledPx = (float)Math.Max(9.0, Math.Round(pxAt96Dpi * effDpi / 96.0, MidpointRounding.AwayFromZero));
        // Negative key space separates exact micro fonts from clamped body fonts cleanly
        var keyPx10 = -(int)Math.Round(scaledPx * 10.0);
        return Fonts.GetOrAdd((keyPx10, bold, effDpi, mono ? 1 : 0), static k =>
            new Font(k.FamilyKind == 1 ? UiTypography.MonoFamilyName : UiTypography.PrimaryFamilyName, (-k.Px10) / 10f, k.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel));
    }

    /// <summary>
    /// Ultra-sharp bold Segoe UI font for numeric quota chips (e.g. "86%") on desktop orbs and badges.
    /// </summary>
    public static Font NumericBadgeFont(double pxAt96Dpi, double dpi)
    {
        var effDpi = Math.Max(96, (int)Math.Round(dpi));
        var scaledPx = (float)Math.Max(9.5, Math.Round(pxAt96Dpi * effDpi / 96.0, MidpointRounding.AwayFromZero));
        var keyPx10 = -(int)Math.Round(scaledPx * 10.0);
        return Fonts.GetOrAdd((keyPx10, true, effDpi, 2), static k =>
            new Font(UiTypography.NumericFamilyName, (-k.Px10) / 10f, FontStyle.Bold, GraphicsUnit.Pixel));
    }

    public static void DrawRounded(Graphics g, Rectangle rect, Color fill, Color border, int radius, float borderWidth = 1f, DashStyle dash = DashStyle.Solid)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var path = GraphicsPaths.RoundedRect(rect, radius);
        if (fill.A > 0) g.FillPath(Brush(fill), path);
        if (border.A > 0) g.DrawPath(Pen(border, borderWidth, dash), path);
    }

    /// <summary>
    /// Trims unbounded transient alpha-interpolated Brushes/Pens created during animations when the UI is idle.
    /// Keeps cached Fonts intact so subsequent paints stay zero-allocation &amp; 200+ FPS.
    /// Must only be invoked on the UI thread while no paint/animation is running.
    /// </summary>
    public static void TrimTransientResources(int maxBrushes = 96, int maxPens = 96)
    {
        if (Brushes.Count > maxBrushes)
        {
            foreach (var b in Brushes.Values) try { b.Dispose(); } catch { }
            Brushes.Clear();
        }
        if (Pens.Count > maxPens)
        {
            foreach (var p in Pens.Values) try { p.Dispose(); } catch { }
            Pens.Clear();
        }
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

    public static void Refresh(Graphics g, Rectangle r, Color c) => RefreshRotated(g, r, c, 0f);

    public static void RefreshRotated(Graphics g, Rectangle r, Color c, float angleDeg)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        const float rad = 4.8f;
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        if (MathF.Abs(angleDeg) > 0.1f)
        {
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angleDeg);
            g.DrawArc(p, -rad, -rad, rad * 2, rad * 2, 35, 290);
            g.DrawLines(p, [new PointF(rad - 2.3f, -rad + 0.5f), new PointF(rad + 0.8f, -rad + 2.6f), new PointF(rad + 1.1f, -rad - 1.0f)]);
            g.Restore(st);
            return;
        }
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

    public static void Orb(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawEllipse(p, cx - 5.2f, cy - 4.6f, 10.4f, 10.4f);
        // Cute mini cat ears on the orb icon
        g.DrawLines(p, [new PointF(cx - 4.4f, cy - 2.6f), new PointF(cx - 3.6f, cy - 6.0f), new PointF(cx - 1.2f, cy - 4.4f)]);
        g.DrawLines(p, [new PointF(cx + 4.4f, cy - 2.6f), new PointF(cx + 3.6f, cy - 6.0f), new PointF(cx + 1.2f, cy - 4.4f)]);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 2.5f, cy - 0.8f, 1.8f, 1.8f);
        g.FillEllipse(UiPaintCache.Brush(c), cx + 0.7f, cy - 0.8f, 1.8f, 1.8f);
    }

    public static void Pill(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var box = new Rectangle((int)(cx - 6.5f), (int)(cy - 3.5f), 13, 7);
        UiPaintCache.DrawRounded(g, box, Color.Transparent, c, 3, 1.45f);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 4.2f, cy - 1.2f, 2.6f, 2.6f);
    }

    public static void PaletteBrush(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.4f, roundCap: true);
        g.DrawArc(p, cx - 5.4f, cy - 5.4f, 10.8f, 10.8f, 40f, 290f);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 2.9f, cy - 2.8f, 2.0f, 2.0f);
        g.FillEllipse(UiPaintCache.Brush(c), cx + 0.8f, cy - 3.1f, 2.0f, 2.0f);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 3.3f, cy + 0.8f, 2.0f, 2.0f);
    }

    public static void MobilePhone(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        UiPaintCache.DrawRounded(g, new Rectangle((int)(cx - 3.8f), (int)(cy - 5.8f), 8, 12), Color.Transparent, c, 2, 1.35f);
        g.DrawLine(UiPaintCache.Pen(c, 1.3f, roundCap: true), cx - 1.2f, cy + 3.8f, cx + 1.4f, cy + 3.8f);
    }

    public static void Users(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawEllipse(p, cx - 2.6f, cy - 5.2f, 5.2f, 5.2f);
        g.DrawArc(p, cx - 5.8f, cy + 0.6f, 11.6f, 7.6f, 195f, 150f);
    }

    public static void Bolt(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        g.FillPolygon(UiPaintCache.Brush(c), [
            new PointF(cx + 0.8f, cy - 6.0f),
            new PointF(cx - 4.4f, cy + 0.8f),
            new PointF(cx - 0.4f, cy + 0.8f),
            new PointF(cx - 1.4f, cy + 6.0f),
            new PointF(cx + 4.6f, cy - 1.0f),
            new PointF(cx + 0.4f, cy - 1.0f)
        ]);
    }

    public static void Globe(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.35f);
        g.DrawEllipse(p, cx - 5.4f, cy - 5.4f, 10.8f, 10.8f);
        g.DrawEllipse(p, cx - 2.6f, cy - 5.4f, 5.2f, 10.8f);
        g.DrawLine(p, cx - 5.2f, cy, cx + 5.2f, cy);
    }

    public static void KeyIcon(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawEllipse(p, cx - 5.6f, cy - 2.8f, 5.6f, 5.6f);
        g.DrawLine(p, cx, cy, cx + 5.6f, cy);
        g.DrawLine(p, cx + 3.4f, cy, cx + 3.4f, cy + 2.5f);
        g.DrawLine(p, cx + 5.4f, cy, cx + 5.4f, cy + 2.0f);
    }

    public static void Layers(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.4f, roundCap: true);
        g.DrawPolygon(p, [new PointF(cx, cy - 5.5f), new PointF(cx + 5.8f, cy - 2.2f), new PointF(cx, cy + 1.1f), new PointF(cx - 5.8f, cy - 2.2f)]);
        g.DrawLines(p, [new PointF(cx - 5.4f, cy + 1.2f), new PointF(cx, cy + 4.4f), new PointF(cx + 5.4f, cy + 1.2f)]);
    }

    public static void CloseX(Graphics g, Rectangle r, Color c, float stroke = 1.55f)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var d = Math.Clamp(Math.Min(r.Width, r.Height) * 0.28f, 3.6f, 5.4f);
        var p = UiPaintCache.Pen(c, stroke, roundCap: true);
        g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
        g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
    }

    public static void ChevronRight(Graphics g, Point center, Color c, float size = 3.4f)
    {
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawLines(p, [new PointF(center.X - size * 0.45f, center.Y - size), new PointF(center.X + size * 0.55f, center.Y), new PointF(center.X - size * 0.45f, center.Y + size)]);
    }

    public static void Download(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawLine(p, cx, cy - 5.0f, cx, cy + 2.2f);
        g.DrawLines(p, [new PointF(cx - 3.2f, cy - 0.6f), new PointF(cx, cy + 2.6f), new PointF(cx + 3.2f, cy - 0.6f)]);
        g.DrawLines(p, [new PointF(cx - 5.0f, cy + 2.6f), new PointF(cx - 5.0f, cy + 5.0f), new PointF(cx + 5.0f, cy + 5.0f), new PointF(cx + 5.0f, cy + 2.6f)]);
    }

    public static void BarChart(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.8f, roundCap: true);
        g.DrawLine(p, cx - 4.2f, cy + 4.4f, cx - 4.2f, cy + 0.4f);
        g.DrawLine(p, cx, cy + 4.4f, cx, cy - 4.6f);
        g.DrawLine(p, cx + 4.2f, cy + 4.4f, cx + 4.2f, cy - 1.8f);
    }

    public static void Wrench(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        var p = UiPaintCache.Pen(c, 1.45f, roundCap: true);
        g.DrawArc(p, cx - 5.0f, cy - 5.0f, 5.4f, 5.4f, 40f, 260f);
        g.DrawLine(p, cx - 0.2f, cy - 0.2f, cx + 4.8f, cy + 4.8f);
    }

    public static void DotRing(Graphics g, Rectangle r, Color c)
    {
        var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
        g.DrawEllipse(UiPaintCache.Pen(c, 1.4f), cx - 4.6f, cy - 4.6f, 9.2f, 9.2f);
        g.FillEllipse(UiPaintCache.Brush(c), cx - 1.8f, cy - 1.8f, 3.6f, 3.6f);
    }
}

/// <summary>
/// Flicker-free double-buffered custom-painted Panel for animated cards, tabs, and swatches.
/// Suppresses WM_ERASEBKGND so 60fps animations never flash background frames.
/// </summary>
internal sealed class UiCanvasPanel : Panel
{
    public UiCanvasPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        UpdateStyles();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Intentionally empty: OnPaint paints the entire surface cleanly into the back buffer.
    }
}

/// <summary>
/// Anti-aliased rounded button inheriting from Button for 100% compatibility while matching SwitcherFlyoutForm's crisp quality.
/// </summary>
internal sealed class ModernRoundedButton : Button
{
    private bool _hovered;
    private bool _pressed;
    private float _hoverT;
    private float _pressT;
    private float _rippleT = 1f;
    private Point _rippleOrigin;
    private SwitcherPalette _palette;
    private UiCornerStyle _cornerStyle;
    private bool _isPrimary;
    private bool _isDanger;
    private Color? _accentOverride;
    private int? _customRadiusDip;

    public ModernRoundedButton(SwitcherPalette palette, UiCornerStyle cornerStyle, bool primary = false, Color? accentOverride = null, bool danger = false)
    {
        _palette = palette;
        _cornerStyle = cornerStyle;
        _isPrimary = primary;
        _accentOverride = accentOverride;
        _isDanger = danger;

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
        SyncColors();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsPrimary { get => _isPrimary; set { if (_isPrimary != value) { _isPrimary = value; SyncColors(); Invalidate(); } } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsDanger { get => _isDanger; set { if (_isDanger != value) { _isDanger = value; SyncColors(); Invalidate(); } } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color? AccentOverride { get => _accentOverride; set { _accentOverride = value; SyncColors(); Invalidate(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int? CustomRadiusDip { get => _customRadiusDip; set { _customRadiusDip = value; Invalidate(); } }

    public void ApplyStyle(SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        _palette = palette;
        _cornerStyle = cornerStyle;
        SyncColors();
        Invalidate();
    }

    private Color EffectiveAccent => _isDanger
        ? Color.FromArgb(239, 68, 68)
        : (_accentOverride ?? _palette.AccentAntigravity);

    private void SyncColors()
    {
        var acc = EffectiveAccent;
        BackColor = _isPrimary ? acc : _palette.CardBackground;
        ForeColor = _isPrimary ? Color.White : (_isDanger ? Color.FromArgb(239, 68, 68) : _palette.TextPrimary);
    }

    private void RequestMotion()
    {
        if (IsDisposed || !IsHandleCreated) return;
        UiMotionClock.Request(this, StepMotion);
    }

    private bool StepMotion(float dt)
    {
        if (IsDisposed || !IsHandleCreated) return false;
        var alive = false;
        alive |= UiMotion.Damp(ref _hoverT, _hovered ? 1f : 0f, 16f, dt);
        alive |= UiMotion.Damp(ref _pressT, _pressed ? 1f : 0f, 24f, dt);
        if (_rippleT < 1f)
        {
            _rippleT = MathF.Min(1f, _rippleT + dt * 3.1f);
            if (_rippleT < 1f) alive = true;
        }
        Invalidate();
        return alive;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; RequestMotion(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; RequestMotion(); }
    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        base.OnMouseDown(mevent);
        if (mevent.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            _rippleOrigin = mevent.Location;
            _rippleT = 0f;
            RequestMotion();
        }
    }
    protected override void OnMouseUp(MouseEventArgs mevent) { base.OnMouseUp(mevent); if (_pressed) { _pressed = false; RequestMotion(); } }
    protected override void Dispose(bool disposing) { if (disposing) UiMotionClock.Cancel(this); base.Dispose(disposing); }

    protected override void OnPaintBackground(PaintEventArgs pevent) { }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        var parentBg = Parent?.BackColor ?? _palette.Surface;
        g.Clear(parentBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        var rad = (int)Math.Round((_customRadiusDip ?? UiStyleMetrics.ButtonRadius(_cornerStyle)) * dpi / 96.0, MidpointRounding.AwayFromZero);
        var sinkY = _pressT > 0.35f && Enabled ? 1 : 0;
        var rect = new Rectangle(0, sinkY, Math.Max(1, Width - 1), Math.Max(1, Height - 1 - sinkY));
        var accent = EffectiveAccent;

        Color fill, border, fg;
        if (!Enabled)
        {
            fill = SwitcherPalette.BlendColor(_palette.Surface, _palette.CardBackground, 0.55);
            border = Color.FromArgb(_palette.IsDark ? 65 : 90, _palette.Border);
            fg = Color.FromArgb(140, _palette.TextSecondary);
        }
        else if (_isPrimary)
        {
            var hoverFill = SwitcherPalette.BlendColor(accent, Color.White, _palette.IsDark ? 0.14 : 0.10);
            var pressFill = SwitcherPalette.BlendColor(accent, Color.Black, 0.14);
            fill = UiMotion.LerpColor(UiMotion.LerpColor(accent, hoverFill, _hoverT), pressFill, _pressT);
            border = Color.FromArgb(215, SwitcherPalette.BlendColor(accent, Color.Black, 0.08));
            fg = Color.White;
        }
        else
        {
            var hoverFill = _isDanger ? _palette.GetSoftTint(Color.FromArgb(239, 68, 68)) : _palette.CardHover;
            var pressFill = _palette.GetSoftTint(accent);
            fill = UiMotion.LerpColor(UiMotion.LerpColor(_palette.CardBackground, hoverFill, _hoverT), pressFill, _pressT);
            var focusOrHover = MathF.Max(_hoverT, Focused ? 0.85f : 0f);
            var activeBorder = SwitcherPalette.BlendColor(_palette.Border, accent, _isDanger ? 0.65 : 0.55);
            border = UiMotion.LerpColor(_palette.Border, activeBorder, focusOrHover);
            fg = _isDanger
                ? Color.FromArgb(239, 68, 68)
                : (_accentOverride.HasValue ? UiMotion.LerpColor(_palette.TextPrimary, accent, _hoverT) : _palette.TextPrimary);
        }

        UiPaintCache.DrawRounded(g, rect, fill, border, rad);
        if (Enabled && (Height >= 18 && _isPrimary || _rippleT < 1f))
        {
            using var clip = GraphicsPaths.RoundedRect(rect, rad);
            g.SetClip(clip);
            if (_isPrimary && Height >= 18)
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb((int)(46 + _hoverT * 24), Color.White), 1f), rect.Left + rad / 2, rect.Top + 1, rect.Right - rad / 2, rect.Top + 1);
            if (_rippleT < 1f)
            {
                var ease = UiMotion.EaseOutCubic(_rippleT);
                var maxR = MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) * 0.72f;
                var rr = MathF.Max(4f, maxR * ease);
                var ripAlpha = (int)MathF.Round((1f - ease) * (_isPrimary ? 62f : 44f));
                if (ripAlpha > 2)
                {
                    var ripCol = _isPrimary ? Color.FromArgb(ripAlpha, Color.White) : Color.FromArgb(ripAlpha, accent);
                    g.FillEllipse(UiPaintCache.Brush(ripCol), _rippleOrigin.X - rr, _rippleOrigin.Y - rr, rr * 2f, rr * 2f);
                }
            }
            g.ResetClip();
        }

        var textRect = Rectangle.Inflate(rect, -Math.Max(4, Padding.Left / 2), -1);
        var textColor = fg.A < 255 ? SwitcherPalette.BlendColor(fill, fg, fg.A / 255.0) : fg;
        UiTypography.DrawCrispText(g, Text, Font, textRect, textColor, fill,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// Unified crisp vector close button ("✕") with smooth hover tint and gentle 90° rotation micro-animation.
/// </summary>
internal sealed class ModernCloseButton : Button
{
    private bool _hovered;
    private float _hoverT;
    private SwitcherPalette _palette;
    private UiCornerStyle _cornerStyle;

    public ModernCloseButton(SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        _palette = palette;
        _cornerStyle = cornerStyle;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        TabStop = false;
        Text = "";
        AccessibleName = "关闭";
    }

    public void ApplyStyle(SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        _palette = palette;
        _cornerStyle = cornerStyle;
        Invalidate();
    }

    private void RequestMotion()
    {
        if (IsDisposed || !IsHandleCreated) return;
        UiMotionClock.Request(this, dt =>
        {
            if (IsDisposed || !IsHandleCreated) return false;
            var keep = UiMotion.Damp(ref _hoverT, _hovered ? 1f : 0f, 16f, dt);
            Invalidate();
            return keep;
        });
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; RequestMotion(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; RequestMotion(); }
    protected override void Dispose(bool disposing) { if (disposing) UiMotionClock.Cancel(this); base.Dispose(disposing); }

    protected override void OnPaintBackground(PaintEventArgs pevent) { }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        var parentBg = Parent?.BackColor ?? _palette.Surface;
        g.Clear(parentBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        var rad = (int)Math.Round(UiStyleMetrics.ButtonRadius(_cornerStyle) * dpi / 96.0, MidpointRounding.AwayFromZero);
        var r = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
        var danger = Color.FromArgb(239, 68, 68);
        if (_hoverT > 0.01f)
        {
            var bgBase = _palette.GetSoftTint(danger);
            var bg = Color.FromArgb((int)MathF.Round(255f * _hoverT), bgBase);
            var bd = Color.FromArgb((int)MathF.Round(95f * _hoverT), danger);
            UiPaintCache.DrawRounded(g, r, bg, bd, rad);
        }

        var iconColor = UiMotion.LerpColor(_palette.TextSecondary, danger, _hoverT);
        var angle = UiMotion.EaseOutCubic(_hoverT) * 90f;
        if (angle > 0.1f)
        {
            var (cx, cy) = (r.Left + r.Width / 2f, r.Top + r.Height / 2f);
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angle);
            UiIcons.CloseX(g, new Rectangle(-(r.Width / 2), -(r.Height / 2), r.Width, r.Height), iconColor, 1.55f);
            g.Restore(st);
        }
        else
        {
            UiIcons.CloseX(g, r, iconColor, 1.55f);
        }
    }
}

/// <summary>
/// Modern rounded, theme-synced ContextMenuStrip renderer replacing classic Windows 7/98 grey-margin menus.
/// Renders DWM rounded corners, soft hover pills, cute accent checkmark pills, crisp ClearType text, and vector icons.
/// </summary>
internal sealed class ModernContextMenuRenderer : ToolStripProfessionalRenderer
{
    private SwitcherPalette _palette;
    private UiCornerStyle _cornerStyle;

    public ModernContextMenuRenderer(SwitcherPalette palette, UiCornerStyle cornerStyle)
        : base(new FlatMenuColorTable(palette))
    {
        _palette = palette;
        _cornerStyle = cornerStyle;
        RoundedEdges = false;
    }

    public void UpdateStyle(SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        _palette = palette;
        _cornerStyle = cornerStyle;
    }

    private static int S(ToolStrip? ts, double dip)
    {
        var dpi = ts is not null && ts.DeviceDpi > 0 ? ts.DeviceDpi : 96;
        return (int)Math.Round(dip * dpi / 96.0, MidpointRounding.AwayFromZero);
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.FillRectangle(UiPaintCache.Brush(_palette.CardBackground), e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var r = new Rectangle(0, 0, Math.Max(1, e.ToolStrip.Width - 1), Math.Max(1, e.ToolStrip.Height - 1));
        g.DrawRectangle(UiPaintCache.Pen(_palette.Border, 1f), r);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // Intentionally empty: eliminates the classic Win32 grey left strip!
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var g = e.Graphics;
        var pad = S(e.ToolStrip, 10);
        var y = e.Item.Height / 2;
        g.DrawLine(UiPaintCache.Pen(Color.FromArgb(_palette.IsDark ? 72 : 55, _palette.Border), 1f), pad, y, Math.Max(pad, e.Item.Width - pad), y);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var item = e.Item;
        var isChecked = item is ToolStripMenuItem mi && mi.Checked;
        var accent = _palette.AccentAntigravity;
        var hPad = S(e.ToolStrip, 5);
        var vPad = S(e.ToolStrip, 1.5);
        var pill = new Rectangle(hPad, vPad, Math.Max(1, item.Width - hPad * 2), Math.Max(1, item.Height - vPad * 2));
        var rad = S(e.ToolStrip, UiStyleMetrics.ButtonRadius(_cornerStyle));

        if (!item.Enabled)
        {
            return;
        }

        if (item.Selected || item.Pressed)
        {
            var hoverBg = _palette.GetSoftTint(accent);
            var hoverBd = Color.FromArgb(_palette.IsDark ? 110 : 85, accent);
            UiPaintCache.DrawRounded(g, pill, hoverBg, hoverBd, rad);
        }
        else if (isChecked)
        {
            var chkBg = SwitcherPalette.BlendColor(_palette.CardBackground, accent, _palette.IsDark ? 0.14 : 0.07);
            UiPaintCache.DrawRounded(g, pill, chkBg, Color.Transparent, rad);
        }
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        // Drawn cleanly inside OnRenderItemText so alignment with vector icons is pixel-perfect.
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var cx = e.Item is not null
            ? e.Item.Width - S(e.Item.Owner, 14)
            : e.ArrowRectangle.Left + e.ArrowRectangle.Width / 2;
        var cy = e.Item is not null
            ? e.Item.Height / 2
            : e.ArrowRectangle.Top + e.ArrowRectangle.Height / 2;
        var c = e.Item is { Enabled: true, Selected: true } ? _palette.AccentAntigravity : _palette.TextSecondary;
        UiIcons.ChevronRight(g, new Point(cx, cy), c, 3.2f);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var item = e.Item;
        var mi = item as ToolStripMenuItem;
        var isChecked = mi?.Checked == true;
        var accent = _palette.AccentAntigravity;
        var dpi = e.ToolStrip?.DeviceDpi is > 0 ? e.ToolStrip.DeviceDpi : 96;

        var rowBg = !item.Enabled
            ? _palette.CardBackground
            : (item.Selected || item.Pressed)
                ? _palette.GetSoftTint(accent)
                : isChecked
                    ? SwitcherPalette.BlendColor(_palette.CardBackground, accent, _palette.IsDark ? 0.14 : 0.07)
                    : _palette.CardBackground;

        var (iconKind, cleanText) = ParseMenuIconPrefix(e.Text ?? string.Empty);
        var slotX = S(e.ToolStrip, 12);
        var slotSz = S(e.ToolStrip, 16);
        var slotRect = new Rectangle(slotX, (item.Height - slotSz) / 2, slotSz, slotSz);

        var iconColor = !item.Enabled
            ? _palette.TextSecondary
            : iconKind == MenuIconKind.Trash
                ? Color.FromArgb(239, 68, 68)
                : (item.Selected || isChecked ? accent : _palette.TextSecondary);

        if (isChecked)
        {
            // Cute rounded accent check pill
            g.FillEllipse(UiPaintCache.Brush(accent), slotRect);
            UiIcons.Check(g, slotRect, Color.White);
        }
        else if (iconKind != MenuIconKind.None)
        {
            DrawMenuVectorIcon(g, iconKind, slotRect, iconColor);
        }

        var textLeft = S(e.ToolStrip, 34);
        var rightReserve = mi?.HasDropDownItems == true ? S(e.ToolStrip, 24) : S(e.ToolStrip, 12);
        var textRect = new Rectangle(textLeft, 0, Math.Max(20, item.Width - textLeft - rightReserve), item.Height);

        var textColor = !item.Enabled
            ? _palette.TextSecondary
            : iconKind == MenuIconKind.Trash && item.Selected
                ? Color.FromArgb(239, 68, 68)
                : (item.Selected ? (_palette.IsDark ? Color.White : _palette.TextPrimary) : _palette.TextPrimary);

        var font = UiPaintCache.PixelFont(!item.Enabled ? 11.4 : 12.2, isChecked || !item.Enabled, dpi);
        UiTypography.DrawCrispText(g, cleanText, font, textRect, textColor, rowBg,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    internal static string ExtractCleanMenuText(string raw) => ParseMenuIconPrefix(raw).Text;

    private enum MenuIconKind { None, Users, Refresh, Layers, Key, Globe, Download, Bolt, Plus, Palette, Orb, Pill, Mobile, Chart, Wrench, Trash }

    private static (MenuIconKind Icon, string Text) ParseMenuIconPrefix(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return (MenuIconKind.None, raw);
        var s = raw.TrimStart();
        static (bool Ok, string Tail) Strip(string src, string prefix) =>
            src.StartsWith(prefix, StringComparison.Ordinal) ? (true, src[prefix.Length..].TrimStart()) : (false, src);

        (string Prefix, MenuIconKind Kind)[] map =
        [
            ("🗂️", MenuIconKind.Users), ("🗂", MenuIconKind.Users),
            ("🔄", MenuIconKind.Refresh), ("↻", MenuIconKind.Refresh),
            ("🚀", MenuIconKind.Layers),
            ("🔑", MenuIconKind.Key),
            ("🌐", MenuIconKind.Globe),
            ("📥", MenuIconKind.Download), ("📂", MenuIconKind.Download), ("📁", MenuIconKind.Download),
            ("⚡", MenuIconKind.Bolt),
            ("➕", MenuIconKind.Plus), ("+", MenuIconKind.Plus),
            ("🎨", MenuIconKind.Palette), ("✦", MenuIconKind.Palette),
            ("🔮", MenuIconKind.Orb),
            ("💊", MenuIconKind.Pill),
            ("📱", MenuIconKind.Mobile),
            ("📊", MenuIconKind.Chart),
            ("🔧", MenuIconKind.Wrench),
            ("🗑", MenuIconKind.Trash)
        ];

        foreach (var (prefix, kind) in map)
        {
            var (ok, rest) = Strip(s, prefix);
            if (ok) return (kind, rest);
        }
        if (s.StartsWith("移除", StringComparison.Ordinal) || s.StartsWith("删除", StringComparison.Ordinal) || s.StartsWith("从本地移除", StringComparison.Ordinal))
            return (MenuIconKind.Trash, s);
        return (MenuIconKind.None, raw);
    }

    private static void DrawMenuVectorIcon(Graphics g, MenuIconKind kind, Rectangle r, Color c)
    {
        switch (kind)
        {
            case MenuIconKind.Users: UiIcons.Users(g, r, c); break;
            case MenuIconKind.Refresh: UiIcons.Refresh(g, r, c); break;
            case MenuIconKind.Layers: UiIcons.Layers(g, r, c); break;
            case MenuIconKind.Key: UiIcons.KeyIcon(g, r, c); break;
            case MenuIconKind.Globe: UiIcons.Globe(g, r, c); break;
            case MenuIconKind.Download: UiIcons.Download(g, r, c); break;
            case MenuIconKind.Bolt: UiIcons.Bolt(g, r, c); break;
            case MenuIconKind.Plus: UiIcons.Plus(g, r, c); break;
            case MenuIconKind.Palette: UiIcons.PaletteBrush(g, r, c); break;
            case MenuIconKind.Orb: UiIcons.Orb(g, r, c); break;
            case MenuIconKind.Pill: UiIcons.Pill(g, r, c); break;
            case MenuIconKind.Mobile: UiIcons.MobilePhone(g, r, c); break;
            case MenuIconKind.Chart: UiIcons.BarChart(g, r, c); break;
            case MenuIconKind.Wrench: UiIcons.Wrench(g, r, c); break;
            case MenuIconKind.Trash: UiIcons.Trash(g, r, c); break;
        }
    }

    private sealed class FlatMenuColorTable(SwitcherPalette palette) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => palette.CardBackground;
        public override Color MenuBorder => palette.Border;
        public override Color ImageMarginGradientBegin => palette.CardBackground;
        public override Color ImageMarginGradientMiddle => palette.CardBackground;
        public override Color ImageMarginGradientEnd => palette.CardBackground;
    }
}

internal static class ModernMenuStyling
{
    private static readonly HashSet<ToolStripDropDown> WiredDrops = [];

    public static void Apply(ContextMenuStrip menu, SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        ApplyDropDown(menu, palette, cornerStyle);
    }

    public static void RefreshDropDown(ToolStripDropDown drop)
    {
        ApplyDropDown(drop, ModernFormBase.GlobalPalette, ModernFormBase.GlobalCornerStyle);
    }

    private static void ApplyDropDown(ToolStripDropDown drop, SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        var dpi = drop.DeviceDpi > 0 ? drop.DeviceDpi : 96;
        var s = (double dip) => (int)Math.Round(dip * dpi / 96.0, MidpointRounding.AwayFromZero);

        drop.SuspendLayout();
        try
        {
            drop.BackColor = palette.CardBackground;
            drop.ForeColor = palette.TextPrimary;
            drop.Padding = new Padding(0, s(6), 0, s(6));
            drop.DropShadowEnabled = true;
            drop.Font = UiPaintCache.PixelFont(12.2, false, dpi);

            if (drop is ToolStripDropDownMenu ddm)
            {
                ddm.ShowImageMargin = false;
                ddm.ShowCheckMargin = false;
            }

            if (drop.Renderer is ModernContextMenuRenderer mr)
                mr.UpdateStyle(palette, cornerStyle);
            else
                drop.Renderer = new ModernContextMenuRenderer(palette, cornerStyle);

            // Measure exact rendered widths using clean text (without Padding.Horizontal on ToolStripMenuItem,
            // which in WinForms causes item.Bounds.Right to exceed menu.Width by 60-90px and pushes submenus far away!).
            var textLeft = s(34);
            var itemH = s(30);
            var sepH = s(9);
            var maxItemW = s(168);

            foreach (ToolStripItem item in drop.Items)
            {
                if (item is ToolStripMenuItem mi)
                {
                    var font = UiPaintCache.PixelFont(!mi.Enabled ? 11.4 : 12.2, mi.Checked || !mi.Enabled, dpi);
                    var cleanText = ModernContextMenuRenderer.ExtractCleanMenuText(mi.Text ?? string.Empty);
                    var textW = TextRenderer.MeasureText(cleanText, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                    var rightReserve = mi.HasDropDownItems ? s(30) : s(16);
                    maxItemW = Math.Max(maxItemW, textLeft + textW + rightReserve);
                }
            }

            var targetW = Math.Clamp(maxItemW, s(168), s(460));
            drop.MinimumSize = Size.Empty;
            drop.MaximumSize = Size.Empty;

            foreach (ToolStripItem item in drop.Items)
            {
                if (item is ToolStripMenuItem mi)
                {
                    mi.Font = UiPaintCache.PixelFont(!mi.Enabled ? 11.4 : 12.2, mi.Checked || !mi.Enabled, dpi);
                    mi.Padding = Padding.Empty;
                    mi.Margin = new Padding(0, s(1), 0, s(1));
                    mi.AutoSize = false;
                    mi.Size = new Size(targetW, itemH);
                    mi.ForeColor = palette.TextPrimary;
                    if (mi.HasDropDownItems && mi.DropDown is { } sub)
                        ApplyDropDown(sub, palette, cornerStyle);
                }
                else if (item is ToolStripSeparator sep)
                {
                    sep.AutoSize = false;
                    sep.Size = new Size(targetW, sepH);
                    sep.Margin = new Padding(0, s(3), 0, s(3));
                }
            }

            // Lock menu width strictly to targetW so subItem.Bounds.Right == drop.Width (0px submenu gap!).
            drop.MinimumSize = new Size(targetW, 0);
            drop.MaximumSize = new Size(targetW, 0);
            drop.Width = targetW;
        }
        finally
        {
            drop.ResumeLayout(true);
        }

        if (WiredDrops.Add(drop))
        {
            drop.HandleCreated += (_, _) => DwmWindowStyling.TryApplyWindows11RoundedStyle(drop.Handle, ModernFormBase.GlobalPalette.Border, ModernFormBase.GlobalPalette.IsDark);
            drop.Opening += (_, _) =>
            {
                ApplyDropDown(drop, ModernFormBase.GlobalPalette, ModernFormBase.GlobalCornerStyle);
                if (drop.IsHandleCreated)
                    DwmWindowStyling.TryApplyWindows11RoundedStyle(drop.Handle, ModernFormBase.GlobalPalette.Border, ModernFormBase.GlobalPalette.IsDark);
            };
            drop.Disposed += (_, _) => WiredDrops.Remove(drop);
        }

        if (drop.IsHandleCreated)
            DwmWindowStyling.TryApplyWindows11RoundedStyle(drop.Handle, palette.Border, palette.IsDark);
        drop.Invalidate(true);
    }
}

/// <summary>
/// Unified Win11 borderless rounded Form base shared by dialogs and workbenches.
/// Includes universal native Win32 window dragging across headers and non-interactive surfaces.
/// </summary>
internal abstract class ModernFormBase : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static readonly object OpenFormsGate = new();
    private static readonly List<WeakReference<ModernFormBase>> OpenForms = [];

    public static SwitcherPalette GlobalPalette { get; private set; } = SwitcherPalette.CloudCream;
    public static UiCornerStyle GlobalCornerStyle { get; private set; } = UiCornerStyle.CuteRound;
    public static int GlobalOpacityPercent { get; private set; } = 100;

    public static void SetGlobalStyle(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        GlobalPalette = palette;
        GlobalCornerStyle = cornerStyle;
        GlobalOpacityPercent = Math.Clamp(opacityPercent, 75, 100);

        List<ModernFormBase> targets = [];
        lock (OpenFormsGate)
        {
            for (var i = OpenForms.Count - 1; i >= 0; i--)
            {
                if (OpenForms[i].TryGetTarget(out var f) && !f.IsDisposed) targets.Add(f);
                else OpenForms.RemoveAt(i);
            }
        }

        foreach (var f in targets)
        {
            try
            {
                if (f.IsDisposed) continue;
                if (f.InvokeRequired) f.BeginInvoke(() => { if (!f.IsDisposed) f.ApplyStyleUpdate(GlobalPalette, GlobalCornerStyle, GlobalOpacityPercent); });
                else f.ApplyStyleUpdate(GlobalPalette, GlobalCornerStyle, GlobalOpacityPercent);
            }
            catch { }
        }
    }

    private readonly HashSet<Control> _dragWiredControls = [];

    protected SwitcherPalette Palette;
    protected UiCornerStyle CornerStyle;
    protected bool DwmRoundedApplied;
    protected int DragHeaderHeight = 52;
    protected int FallbackCornerRadius = 14;
    protected bool AllowEscapeClose = true;
    protected bool FollowGlobalOpacity = true;
    protected bool AnimateEntrance = true;
    private readonly object _fadeAnimKey = new();

    protected int CardR => ScalePx(UiStyleMetrics.CardRadius(CornerStyle));
    protected int BtnR => ScalePx(UiStyleMetrics.ButtonRadius(CornerStyle));

    protected ModernFormBase(SwitcherPalette palette)
    {
        Palette = palette;
        CornerStyle = GlobalCornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        Icon = TrayIconFactory.GetAppWindowIcon();
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        if (FollowGlobalOpacity && GlobalOpacityPercent < 100) Opacity = GlobalOpacityPercent / 100.0;

        lock (OpenFormsGate) OpenForms.Add(new WeakReference<ModernFormBase>(this));
    }

    public virtual void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        Palette = palette;
        CornerStyle = cornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(cornerStyle);
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        if (FollowGlobalOpacity)
        {
            var targetOp = Math.Clamp(opacityPercent, 75, 100) / 100.0;
            if (Math.Abs(Opacity - targetOp) > 0.005) Opacity = targetOp;
        }
        SyncThemedChildrenRecursive(this, palette, cornerStyle);
        if (IsHandleCreated)
        {
            DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
            if (!DwmRoundedApplied && Width > 0 && Height > 0)
            {
                using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), ScalePx(FallbackCornerRadius));
                Region?.Dispose();
                Region = new Region(path);
            }
        }
        Invalidate(true);
    }

    private static void SyncThemedChildrenRecursive(Control root, SwitcherPalette palette, UiCornerStyle cornerStyle)
    {
        foreach (Control c in root.Controls)
        {
            switch (c)
            {
                case ModernRoundedButton mrb:
                    mrb.ApplyStyle(palette, cornerStyle);
                    break;
                case ModernCloseButton mcb:
                    mcb.ApplyStyle(palette, cornerStyle);
                    break;
                case TextBox tb:
                    tb.BackColor = palette.CardBackground;
                    tb.ForeColor = tb.ReadOnly ? palette.TextSecondary : palette.TextPrimary;
                    break;
                case ComboBox cb:
                    cb.BackColor = palette.CardBackground;
                    cb.ForeColor = palette.TextPrimary;
                    break;
                case ListBox lb:
                    lb.BackColor = palette.CardBackground;
                    lb.ForeColor = palette.TextPrimary;
                    break;
                case ListView lv:
                    lv.BackColor = palette.CardBackground;
                    lv.ForeColor = palette.TextPrimary;
                    break;
                case CheckBox chk:
                    chk.ForeColor = palette.TextSecondary;
                    break;
                case Panel p when string.Equals(p.Tag as string, "themed_surface", StringComparison.Ordinal):
                    p.BackColor = palette.Surface;
                    break;
                case Panel p when string.Equals(p.Tag as string, "themed_card", StringComparison.Ordinal):
                    p.BackColor = palette.CardBackground;
                    break;
                case Label lbl when string.Equals(lbl.Tag as string, "themed_title", StringComparison.Ordinal):
                    lbl.ForeColor = palette.TextPrimary;
                    break;
                case Label lbl when string.Equals(lbl.Tag as string, "themed_sub", StringComparison.Ordinal):
                    lbl.ForeColor = palette.TextSecondary;
                    break;
            }
            if (c.HasChildren) SyncThemedChildrenRecursive(c, palette, cornerStyle);
        }
    }

    protected Panel CreateModernHeader(string title, string? subtitle = null, Color? accentOverride = null, int heightDip = 56, bool showDivider = true)
    {
        var hasSub = !string.IsNullOrWhiteSpace(subtitle);
        var h = ScalePx(heightDip);
        var header = new Panel
        {
            Bounds = new Rectangle(0, 0, ClientSize.Width, h),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Palette.Surface,
            Tag = "themed_surface"
        };
        header.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var acc = accentOverride ?? Palette.AccentAntigravity;
            var barH = ScalePx(hasSub ? 30 : 20);
            var barY = (header.Height - barH) / 2;
            UiPaintCache.DrawRounded(g, new Rectangle(ScalePx(18), barY, ScalePx(4), barH), acc, Color.Transparent, ScalePx(2));
            if (showDivider)
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(Palette.IsDark ? 65 : 48, Palette.Border)), ScalePx(16), header.Height - 1, header.Width - ScalePx(16), header.Height - 1);
        };

        var titleX = ScalePx(30);
        header.Controls.Add(new Label
        {
            Text = title,
            Font = UiPaintCache.PixelFont(hasSub ? 15.0 : 14.5, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            BackColor = Color.Transparent,
            AutoSize = true,
            UseMnemonic = false,
            Tag = "themed_title",
            Location = new Point(titleX, ScalePx(hasSub ? 10 : Math.Max(10, (heightDip - 22) / 2)))
        });

        if (hasSub)
        {
            header.Controls.Add(new Label
            {
                Text = subtitle!,
                Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi),
                ForeColor = Palette.TextSecondary,
                BackColor = Color.Transparent,
                AutoSize = true,
                UseMnemonic = false,
                Tag = "themed_sub",
                Location = new Point(titleX, ScalePx(33))
            });
        }

        var closeBtn = MakeCloseButton();
        closeBtn.Size = new Size(ScalePx(30), ScalePx(30));
        closeBtn.Location = new Point(header.Width - ScalePx(44), (h - closeBtn.Height) / 2);
        closeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        closeBtn.Click += (_, _) => Close();
        header.Controls.Add(closeBtn);
        return header;
    }

    protected ModernCloseButton MakeCloseButton() => new(Palette, CornerStyle);

    protected int ScalePx(double dip) => (int)Math.Round(dip * (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0, MidpointRounding.AwayFromZero);

    protected void BeginWindowDrag()
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Maximized) return;
        ReleaseCapture();
        SendMessage(Handle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
    }

    protected virtual bool ShouldEnableAutoDragForControl(Control c)
    {
        if (DragHeaderHeight <= 0) return false;
        if (c.Cursor == Cursors.Hand) return false;
        if (string.Equals(c.Tag as string, "nodrag", StringComparison.OrdinalIgnoreCase)) return false;
        var t = c.GetType();
        return t == typeof(Panel) || t == typeof(Label) || t == typeof(FlowLayoutPanel)
            || t == typeof(TableLayoutPanel) || t == typeof(PictureBox);
    }

    protected void WireUniversalWindowDrag(Control root)
    {
        if (DragHeaderHeight <= 0) return;
        foreach (Control child in root.Controls)
        {
            if (_dragWiredControls.Add(child))
            {
                if (ShouldEnableAutoDragForControl(child))
                    child.MouseDown += OnChildDragSurfaceMouseDown;
                child.ControlAdded += (_, args) => { if (args.Control is not null) WireUniversalWindowDrag(child); };
            }
            if (child.HasChildren) WireUniversalWindowDrag(child);
        }
    }

    private void OnChildDragSurfaceMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || DragHeaderHeight <= 0 || sender is not Control c) return;
        if (!ShouldEnableAutoDragForControl(c)) return;
        var formPt = PointToClient(c.PointToScreen(e.Location));
        if (formPt.Y <= ScalePx(DragHeaderHeight) && formPt.X >= ClientSize.Width - ScalePx(44)) return;
        BeginWindowDrag();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && DragHeaderHeight > 0 && !(e.Y <= ScalePx(DragHeaderHeight) && e.X >= ClientSize.Width - ScalePx(44)))
            BeginWindowDrag();
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (DragHeaderHeight > 0) WireUniversalWindowDrag(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (DragHeaderHeight > 0) WireUniversalWindowDrag(this);
        if (AnimateEntrance && Location.X > -1000 && Location.Y > -1000)
            StartEntranceFade();
    }

    protected void StartEntranceFade()
    {
        if (IsDisposed || !IsHandleCreated) return;
        var targetOp = FollowGlobalOpacity ? Math.Clamp(GlobalOpacityPercent, 75, 100) / 100.0 : 1.0;
        var t = 0f;
        Opacity = Math.Min(targetOp, 0.08);
        UiMotionClock.Request(_fadeAnimKey, dt =>
        {
            if (IsDisposed || !Visible) return false;
            t = MathF.Min(1f, t + dt / 0.16f);
            Opacity = Math.Min(targetOp, targetOp * UiMotion.EaseOutCubic(t));
            return t < 1f;
        });
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= CsDropShadow; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
        if (DwmRoundedApplied && Region is not null) { Region.Dispose(); Region = null; }
        if (DragHeaderHeight > 0) WireUniversalWindowDrag(this);
        StartupElevationService.EnableElevatedFileDrop(Handle);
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

    private sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    protected Panel WrapRoundedInput(TextBox box, int? radius = null, Padding? pad = null)
    {
        var p = pad ?? new Padding(10, 6, 10, 6);
        var (pL, pT, pR, pB) = (ScalePx(p.Left), ScalePx(p.Top), ScalePx(p.Right), ScalePx(p.Bottom));
        var wrap = new DoubleBufferedPanel { BackColor = Palette.Surface, Padding = new Padding(pL, pT, pR, pB) };
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Palette.CardBackground;
        box.ForeColor = box.ReadOnly ? Palette.TextSecondary : Palette.TextPrimary;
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
        var focusT = box.Focused ? 1f : 0f;
        var animKey = new object();
        void AnimateFocus()
        {
            if (wrap.IsDisposed || !wrap.IsHandleCreated) { focusT = box.Focused ? 1f : 0f; wrap.Invalidate(); return; }
            UiMotionClock.Request(animKey, dt =>
            {
                if (wrap.IsDisposed || !wrap.IsHandleCreated) return false;
                var keep = UiMotion.Damp(ref focusT, box.Focused ? 1f : 0f, 16f, dt);
                wrap.Invalidate();
                return keep;
            });
        }
        wrap.Disposed += (_, _) => UiMotionClock.Cancel(animKey);
        wrap.Paint += (_, e) =>
        {
            var outer = wrap.Parent?.BackColor ?? Palette.Surface;
            if (outer == Color.Transparent) outer = Palette.Surface;
            e.Graphics.Clear(outer);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var rDip = radius ?? UiStyleMetrics.ButtonRadius(CornerStyle);
            var border = UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, focusT);
            var fill = outer == Palette.CardBackground && !Palette.IsDark
                ? SwitcherPalette.BlendColor(Palette.CardBackground, Palette.Surface, 0.55)
                : Palette.CardBackground;
            if (box.BackColor != fill) box.BackColor = fill;
            if (focusT > 0.05f)
            {
                var glowAlpha = (int)MathF.Round(focusT * (Palette.IsDark ? 42f : 28f));
                UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, wrap.Width - 1, wrap.Height - 1),
                    Color.Transparent, Color.FromArgb(glowAlpha, Palette.AccentAntigravity), ScalePx(rDip), 2.8f);
            }
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, wrap.Width - 1, wrap.Height - 1),
                fill, border, ScalePx(rDip), 1f + focusT * 0.45f);
        };
        box.GotFocus += (_, _) => AnimateFocus();
        box.LostFocus += (_, _) => AnimateFocus();
        wrap.Controls.Add(box);
        return wrap;
    }

    protected Panel WrapRoundedContainer(Control inner, int? radiusDip = null, Padding? pad = null, Color? fillOverride = null)
    {
        var p = pad ?? new Padding(6, 6, 6, 6);
        var wrap = new DoubleBufferedPanel
        {
            BackColor = Palette.Surface,
            Padding = new Padding(ScalePx(p.Left), ScalePx(p.Top), ScalePx(p.Right), ScalePx(p.Bottom))
        };
        inner.Dock = DockStyle.Fill;
        wrap.Paint += (_, e) =>
        {
            var outer = wrap.Parent?.BackColor ?? Palette.Surface;
            if (outer == Color.Transparent) outer = Palette.Surface;
            e.Graphics.Clear(outer);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var fill = fillOverride ?? Palette.CardBackground;
            var rDip = radiusDip ?? UiStyleMetrics.CardRadius(CornerStyle);
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, wrap.Width - 1, wrap.Height - 1), fill, Palette.Border, ScalePx(rDip));
        };
        wrap.Controls.Add(inner);
        return wrap;
    }

    protected ModernRoundedButton MakeFlatButton(string text, bool primary = false, Color? accentOverride = null, bool danger = false)
    {
        return new ModernRoundedButton(Palette, CornerStyle, primary, accentOverride, danger)
        {
            Text = text
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { UiMotionClock.Cancel(_fadeAnimKey); Region?.Dispose(); Region = null; }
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
    public const string AppUserModelId = "FtcSwitcher.Desktop";
    private const string EmbeddedIconResourceName = "FtcSwitcher.Assets.FtcSwitcher.ico";
    private const string EmbeddedPngResourceName = "FtcSwitcher.Assets.FtcSwitcher.png";
    private static readonly ConcurrentDictionary<bool, Icon> CachedTrayIcons = new();
    private static readonly object AppIconGate = new();
    private static Icon? _cachedAppWindowIcon;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>
    /// Binds a clean AppUserModelID and fresh bright porcelain icon PNG for Windows 11 Taskbar &amp; Toast Notifications,
    /// and repairs any stale legacy NotifyIconGeneratedAumid_* entries cached from older v1/v2 versions.
    /// </summary>
    public static void EnsureWindowsNotificationIdentity(string? appDataRoot = null)
    {
        try { _ = SetCurrentProcessExplicitAppUserModelID(AppUserModelId); } catch { }

        try
        {
            var iconPngPath = EnsureNotificationIconPng(appDataRoot);
            if (string.IsNullOrWhiteSpace(iconPngPath)) return;

            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}"))
            {
                key?.SetValue("DisplayName", "FTC Switcher", RegistryValueKind.String);
                key?.SetValue("IconUri", iconPngPath, RegistryValueKind.String);
                key?.SetValue("IconBackgroundColor", "0", RegistryValueKind.String);
            }

            // Refresh any legacy Windows-generated NotifyIconGeneratedAumid_* cache still pointing to old green-C icon
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\Classes\AppUserModelId", writable: true);
            if (root is null) return;
            foreach (var subName in root.GetSubKeyNames())
            {
                if (!subName.StartsWith("NotifyIconGeneratedAumid_", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var sub = root.OpenSubKey(subName, writable: true);
                    var display = sub?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(display)
                        || (!display.Equals("FtcSwitcher", StringComparison.OrdinalIgnoreCase)
                            && !display.Equals("FTC Switcher", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var oldUri = sub?.GetValue("IconUri") as string;
                    sub?.SetValue("DisplayName", "FTC Switcher", RegistryValueKind.String);
                    sub?.SetValue("IconUri", iconPngPath, RegistryValueKind.String);
                    if (!string.IsNullOrWhiteSpace(oldUri)
                        && !string.Equals(oldUri, iconPngPath, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(oldUri)
                        && oldUri.Contains("NotifyIconGeneratedAumid_", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Copy(iconPngPath, oldUri, overwrite: true); } catch { }
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    internal static string? EnsureNotificationIconPng(string? appDataRoot = null)
    {
        try
        {
            var dir = SwitcherSettings.GetAppDataRoot(appDataRoot);
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "app-icon-v32.png");
            if (File.Exists(target) && new FileInfo(target).Length > 1024) return target;

            using var src = LoadEmbeddedBrandPng();
            if (src is null) return null;
            using var bmp = new Bitmap(128, 128, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);
                g.DrawImage(src, new Rectangle(0, 0, 128, 128));
            }
            var tmp = target + ".tmp";
            bmp.Save(tmp, System.Drawing.Imaging.ImageFormat.Png);
            File.Move(tmp, target, overwrite: true);
            return target;
        }
        catch { return null; }
    }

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
            return _cachedAppWindowIcon = BuildBrandIcon(healthy: true, targetSize: 48);
        }
    }

    public static Icon GetCachedModeIcon(CodexModeKind mode, bool healthy) => GetCachedAppIcon(SwitcherAppTarget.Codex, mode, healthy);
    public static Icon GetCachedAppIcon(SwitcherAppTarget app, CodexModeKind mode, bool healthy) =>
        CachedTrayIcons.GetOrAdd(healthy, static h => BuildBrandIcon(healthy: h, targetSize: 32));

    public static void DisposeCachedIcons()
    {
        foreach (var icon in CachedTrayIcons.Values) try { icon.Dispose(); } catch { }
        CachedTrayIcons.Clear();
        lock (AppIconGate) { try { _cachedAppWindowIcon?.Dispose(); } catch { } _cachedAppWindowIcon = null; }
        UiPaintCache.DisposeAll();
    }

    private static Bitmap? LoadEmbeddedBrandPng()
    {
        try
        {
            using var stream = typeof(TrayIconFactory).Assembly.GetManifestResourceStream(EmbeddedPngResourceName);
            return stream is null ? null : new Bitmap(stream);
        }
        catch { return null; }
    }

    private static Icon BuildBrandIcon(bool healthy, int targetSize)
    {
        using var bmp = new Bitmap(targetSize, targetSize, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);

            using var brand = LoadEmbeddedBrandPng();
            if (brand is not null)
            {
                g.DrawImage(brand, new Rectangle(0, 0, targetSize, targetSize));
            }
            else
            {
                // Bright porcelain fallback matching the B1 brand squircle (never falls back to legacy dark navy!)
                DrawPorcelainFallback(g, targetSize);
            }

            if (!healthy)
            {
                var dotD = MathF.Max(8f, targetSize * 0.34f);
                var pad = MathF.Max(1f, targetSize * 0.04f);
                var x = targetSize - dotD - pad;
                var y = targetSize - dotD - pad;
                g.FillEllipse(UiPaintCache.Brush(Color.White), x - 1.2f, y - 1.2f, dotD + 2.4f, dotD + 2.4f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 158, 11)), x, y, dotD, dotD);
            }
        }

        var hIcon = bmp.GetHicon();
        try { using var temp = Icon.FromHandle(hIcon); return (Icon)temp.Clone(); }
        finally { DestroyIcon(hIcon); }
    }

    private static void DrawPorcelainFallback(Graphics g, int sz)
    {
        var pad = Math.Max(1, sz / 16);
        var sqRect = new Rectangle(pad, pad, sz - pad * 2, sz - pad * 2);
        using var sqPath = GraphicsPaths.RoundedRect(sqRect, Math.Max(4, sz / 4));
        using (var bg = new LinearGradientBrush(new Point(0, 0), new Point(sz, sz), Color.FromArgb(255, 254, 252), Color.FromArgb(236, 250, 248)))
            g.FillPath(bg, sqPath);
        using (var rim = new Pen(Color.FromArgb(215, 224, 236), MathF.Max(1f, sz / 28f)))
            g.DrawPath(rim, sqPath);

        float cx = sz * 0.5f, cy = sz * 0.5f, r = sz * 0.29f, sw = MathF.Max(2.2f, sz * 0.11f);
        using (var p1 = new Pen(Color.FromArgb(245, 158, 11), sw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(p1, cx - r, cy - r, r * 2, r * 2, 148, 128);
        using (var p2 = new Pen(Color.FromArgb(14, 165, 233), sw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(p2, cx - r, cy - r, r * 2, r * 2, -32, 128);

        float sr = sz * 0.15f;
        using var star = new GraphicsPath();
        star.AddPolygon([
            new PointF(cx + sr, cy - sr),
            new PointF(cx + sr * 0.35f, cy + sr * 0.35f),
            new PointF(cx - sr, cy + sr),
            new PointF(cx - sr * 0.35f, cy - sr * 0.35f)
        ]);
        g.FillPath(UiPaintCache.Brush(Color.FromArgb(15, 23, 42)), star);
    }
}
