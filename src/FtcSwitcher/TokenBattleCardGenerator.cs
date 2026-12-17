using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;

namespace FtcSwitcher;

internal sealed record TokenBattleCardOptions(
    bool DarkTheme = true,
    AvatarRecipe? Avatar = null,
    string? AppDataRoot = null,
    double? QuotaPercent = 88.0,
    string? CustomTitlePrefix = null);

/// <summary>
/// Synthesizes a high-DPI shareable AI Coding Battle Report PNG card (960x580) combining the user's
/// 3D Apex Divine Halo companion avatar, burned tokens, cache hit savings, top model distribution,
/// and a GitHub-style activity heatmap. Zero external dependencies, immediate bitmap disposal discipline.
/// </summary>
internal static class TokenBattleCardGenerator
{
    public const int CardWidth = 960;
    public const int CardHeight = 580;

    private static readonly Color[] ModelColorsDark =
    [
        Color.FromArgb(56, 189, 248),  // Sky Cyan
        Color.FromArgb(52, 211, 153),  // Emerald
        Color.FromArgb(167, 139, 250), // Violet
        Color.FromArgb(251, 191, 36),  // Amber
        Color.FromArgb(244, 114, 182), // Rose
        Color.FromArgb(148, 163, 184)  // Slate
    ];

    private static readonly Color[] ModelColorsLight =
    [
        Color.FromArgb(2, 132, 199),   // Deep Sky
        Color.FromArgb(5, 150, 105),   // Emerald
        Color.FromArgb(124, 58, 237),  // Violet
        Color.FromArgb(217, 119, 6),   // Amber
        Color.FromArgb(219, 39, 119),  // Rose
        Color.FromArgb(100, 116, 139)  // Slate
    ];

    public static Bitmap RenderBattleCardBitmap(TokenUsageSummaryReport report, TokenBattleCardOptions? options = null)
    {
        options ??= new TokenBattleCardOptions();
        var dark = options.DarkTheme;
        var recipe = ResolveCardAvatar(options.Avatar, options.AppDataRoot);
        var ringAccent = ResolveRingAccent(recipe, dark);

        var bmp = new Bitmap(CardWidth, CardHeight, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // Palette tokens
        var bgTop = dark ? Color.FromArgb(11, 16, 28) : Color.FromArgb(247, 250, 255);
        var bgBot = dark ? Color.FromArgb(17, 24, 42) : Color.FromArgb(238, 244, 252);
        var cardBg = dark ? Color.FromArgb(22, 31, 51) : Color.White;
        var cardBorder = dark ? Color.FromArgb(42, 57, 88) : Color.FromArgb(218, 228, 242);
        var textPrimary = dark ? Color.FromArgb(244, 247, 255) : Color.FromArgb(15, 23, 42);
        var textSecondary = dark ? Color.FromArgb(152, 168, 198) : Color.FromArgb(71, 85, 105);
        var textMuted = dark ? Color.FromArgb(108, 126, 158) : Color.FromArgb(116, 132, 156);
        var trackBg = dark ? Color.FromArgb(32, 44, 70) : Color.FromArgb(232, 238, 247);
        var emerald = dark ? Color.FromArgb(52, 211, 153) : Color.FromArgb(5, 150, 105);
        var amber = dark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6);
        var violet = dark ? Color.FromArgb(167, 139, 250) : Color.FromArgb(124, 58, 237);

        // 1. Canvas gradient backdrop + subtle atmospheric radial aura behind 3D avatar
        using (var bgBrush = new LinearGradientBrush(new Rectangle(0, 0, CardWidth, CardHeight), bgTop, bgBot, 135f))
            g.FillRectangle(bgBrush, 0, 0, CardWidth, CardHeight);

        DrawAmbientGlow(g, 92f, 92f, 165f, ringAccent, dark ? 52 : 26);
        DrawAmbientGlow(g, CardWidth - 130f, 70f, 190f, emerald, dark ? 30 : 16);

        // Subtle outer luxury hairline frame
        using (var framePen = new Pen(Color.FromArgb(dark ? 52 : 85, cardBorder), 1.5f))
            DrawRoundedRectPath(g, new RectangleF(10, 10, CardWidth - 20, CardHeight - 20), 20f, null, framePen);

        // 2. Hero Header Band (y: 26..158)
        var heroRect = new Rectangle(28, 26, CardWidth - 56, 132);
        var heroBg = dark ? Color.FromArgb(19, 27, 45) : Color.White;
        FillRoundedCard(g, heroRect, heroBg, cardBorder, 16);

        // Top subtle highlight bar inside hero
        using (var topGrad = new LinearGradientBrush(new Rectangle(heroRect.Left + 24, heroRect.Top, heroRect.Width - 48, 3), ringAccent, emerald, LinearGradientMode.Horizontal))
            g.FillRectangle(topGrad, heroRect.Left + 24, heroRect.Top + 1, heroRect.Width - 48, 2);

        // 3D Apex Divine Halo Avatar on hero left
        var orbCenterRect = new RectangleF(heroRect.Left + 22, heroRect.Top + 13, 104, 104);
        DrawAmbientGlow(g, orbCenterRect.Left + 52f, orbCenterRect.Top + 52f, 64f, ringAccent, dark ? 58 : 30);
        var cardPalette = dark ? SwitcherPalette.ObsidianAurora : SwitcherPalette.CloudCream;
        var hitRateForRing = report.Totals.CacheHitRatePercent ?? options.QuotaPercent ?? 88.0;
        AvatarRenderer.PaintAvatarOrb(
            g,
            orbCenterRect,
            recipe,
            Math.Clamp(hitRateForRing, 18.0, 100.0),
            $"{Math.Round(hitRateForRing):0}%",
            ringAccent,
            cardPalette,
            healthy: true,
            busy: false,
            hovered: true,
            dpi: 96.0,
            hoverT: 0.72f,
            showOuterRing: true,
            appDataRoot: options.AppDataRoot,
            preferPortraitThumb: false,
            tiltX: 0.22f,
            tiltY: -0.10f,
            animTimeSec: 1.4f);

        // Hero identity & pills
        var periodBadge = report.Range switch
        {
            TokenUsageRangePreset.Today => "今日战报",
            TokenUsageRangePreset.Days7 => "本周战报",
            TokenUsageRangePreset.Month => "本月战报",
            TokenUsageRangePreset.Days30 => "近 30 天战报",
            _ => "全周期战报"
        };
        var sourceBadge = report.Source switch
        {
            TokenUsageSourceFilter.Codex => "Codex",
            TokenUsageSourceFilter.Antigravity => "反重力",
            _ => "全平台汇总"
        };
        var (rankTitle, rankColor) = ComputeRankBadge(report.Totals.TotalTokens, dark);

        var titleX = heroRect.Left + 148;
        var pillX = titleX;
        pillX += DrawTagPill(g, pillX, heroRect.Top + 20, periodBadge, ringAccent, dark) + 8;
        pillX += DrawTagPill(g, pillX, heroRect.Top + 20, sourceBadge, dark ? Color.FromArgb(51, 65, 96) : Color.FromArgb(226, 234, 246), dark, neutral: true) + 8;
        DrawTagPill(g, pillX, heroRect.Top + 20, rankTitle, rankColor, dark);

        var displayTitle = !string.IsNullOrWhiteSpace(options.CustomTitlePrefix)
            ? options.CustomTitlePrefix
            : (!string.IsNullOrWhiteSpace(recipe.Name) ? $"{recipe.Name} · AI 编程战报" : "AI 编程算力战报");

        using var fHeroTitle = new Font("Microsoft YaHei UI", 21f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fSub = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fHeroNum = new Font("Segoe UI", 36f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fHeroLabel = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fKpiTitle = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fKpiVal = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fKpiSub = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fSecTitle = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fRow = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fRowBold = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fMicro = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fBrand = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);

        UiTypography.DrawCrispText(
            g, displayTitle, fHeroTitle,
            new Rectangle(titleX, heroRect.Top + 52, 430, 34),
            textPrimary, heroBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        var dateSummary = $"{report.StartDateLocal:yyyy-MM-dd} ~ {report.EndDateLocal:yyyy-MM-dd}  ·  {report.TotalSessions} 个会话  ·  {report.TotalTurns:N0} 轮交互  ·  活跃 {report.ActiveDays} 天";
        UiTypography.DrawCrispText(
            g, dateSummary, fSub,
            new Rectangle(titleX, heroRect.Top + 92, 455, 22),
            textSecondary, heroBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Hero right spotlight: Total Burned Tokens
        var rightBox = new Rectangle(heroRect.Right - 275, heroRect.Top + 16, 252, 100);
        UiTypography.DrawCrispText(
            g, "总燃烧 TOKEN", fHeroLabel,
            new Rectangle(rightBox.Left, rightBox.Top + 2, rightBox.Width, 20),
            ringAccent, heroBg,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var totalTokText = TokenUsageService.FormatCompactTokens(report.Totals.TotalTokens, 2);
        UiTypography.DrawCrispText(
            g, totalTokText, fHeroNum,
            new Rectangle(rightBox.Left, rightBox.Top + 22, rightBox.Width, 48),
            textPrimary, heroBg,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var valueNote = $"参考 API 总值 {TokenUsageService.FormatUsdShort(report.EstimatedCostUsd)}";
        UiTypography.DrawCrispText(
            g, valueNote, fSub,
            new Rectangle(rightBox.Left, rightBox.Top + 74, rightBox.Width, 20),
            textSecondary, heroBg,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // 3. Four KPI Stat Cards (y: 172..256)
        var kpiTop = 172;
        var kpiH = 84;
        var kpiGap = 14;
        var kpiW = (CardWidth - 56 - 3 * kpiGap) / 4;
        var hitRateText = report.Totals.CacheHitRatePercent is { } hr ? $"{hr:F1}%" : "—";
        var avgDayTokens = report.ActiveDays > 0
            ? TokenUsageService.FormatCompactTokens(report.Totals.TotalTokens / (ulong)report.ActiveDays, 1)
            : "0";

        var kpis = new (string Title, string Value, string Sub, Color Accent)[]
        {
            ("缓存命中率", hitRateText, $"命中缓存 {TokenUsageService.FormatCompactTokens(report.Totals.CacheReadTokens, 1)}", emerald),
            ("缓存折合节省", TokenUsageService.FormatUsdShort(report.CacheSavingsUsd), "Prompt Cache 自动省钱", amber),
            ("思考 / 输出 Token", $"{TokenUsageService.FormatCompactTokens(report.Totals.ThinkingTokens, 1)} / {TokenUsageService.FormatCompactTokens(report.Totals.OutputTokens, 1)}", $"未缓存输入 {TokenUsageService.FormatCompactTokens(report.Totals.InputTokens, 1)}", violet),
            ("活跃日均燃烧", avgDayTokens, $"单轮均值 {TokenUsageService.FormatCompactTokens(report.TotalTurns > 0 ? report.Totals.TotalTokens / (ulong)report.TotalTurns : 0, 1)}", ringAccent)
        };

        for (var i = 0; i < kpis.Length; i++)
        {
            var x = 28 + i * (kpiW + kpiGap);
            var rect = new Rectangle(x, kpiTop, i == kpis.Length - 1 ? CardWidth - 28 - x : kpiW, kpiH);
            FillRoundedCard(g, rect, cardBg, cardBorder, 12);
            using (var accBrush = new SolidBrush(kpis[i].Accent))
                g.FillRectangle(accBrush, rect.Left + 14, rect.Top + 1, Math.Max(28, rect.Width - 28), 3);

            UiTypography.DrawCrispText(g, kpis[i].Title, fKpiTitle, new Rectangle(rect.Left + 14, rect.Top + 11, rect.Width - 28, 18), textSecondary, cardBg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, kpis[i].Value, fKpiVal, new Rectangle(rect.Left + 14, rect.Top + 30, rect.Width - 28, 28), kpis[i].Accent, cardBg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, kpis[i].Sub, fKpiSub, new Rectangle(rect.Left + 14, rect.Bottom - 23, rect.Width - 28, 16), textMuted, cardBg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        // 4. Bottom Two-Column Bento (y: 270..526)
        var bentoTop = 270;
        var bentoH = 258;
        var leftCard = new Rectangle(28, bentoTop, 444, bentoH);
        var rightCard = new Rectangle(486, bentoTop, CardWidth - 28 - 486, bentoH);

        PaintModelsBento(g, leftCard, report, dark, cardBg, cardBorder, trackBg, textPrimary, textSecondary, textMuted, fSecTitle, fRow, fRowBold, fMicro);
        PaintHeatmapBento(g, rightCard, report, dark, cardBg, cardBorder, trackBg, textPrimary, textSecondary, textMuted, emerald, fSecTitle, fMicro);

        // 5. Minimal Footer Watermark (y: 536..568)
        var footerBg = dark ? Color.FromArgb(15, 22, 38) : Color.FromArgb(241, 246, 253);
        UiTypography.DrawCrispText(
            g, $"本地离线解析生成 · {DateTime.Now:yyyy-MM-dd HH:mm}  ·  零云端上传",
            fMicro, new Rectangle(30, 540, 520, 22), textMuted, footerBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        DrawCornerWatermark(g, CardWidth - 30, 551, ringAccent, emerald, textPrimary, textMuted, footerBg, fBrand, fMicro);

        return bmp;
    }

    private static void PaintModelsBento(
        Graphics g, Rectangle card, TokenUsageSummaryReport report, bool dark,
        Color cardBg, Color cardBorder, Color trackBg, Color textPrimary, Color textSecondary, Color textMuted,
        Font fSecTitle, Font fRow, Font fRowBold, Font fMicro)
    {
        FillRoundedCard(g, card, cardBg, cardBorder, 14);
        var palette = dark ? ModelColorsDark : ModelColorsLight;
        var models = report.ByModel;

        UiTypography.DrawCrispText(
            g, "最常用模型分布", fSecTitle,
            new Rectangle(card.Left + 18, card.Top + 14, 200, 24),
            textPrimary, cardBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        UiTypography.DrawCrispText(
            g, models.Count > 0 ? $"共 {models.Count} 款模型" : "暂无记录", fMicro,
            new Rectangle(card.Right - 140, card.Top + 16, 122, 20),
            textMuted, cardBg,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Stacked proportional bar
        var barRect = new Rectangle(card.Left + 18, card.Top + 46, card.Width - 36, 10);
        FillRoundedCard(g, barRect, trackBg, Color.Transparent, 5);
        if (models.Count > 0 && report.Totals.TotalTokens > 0)
        {
            using var clipPath = CreateRoundedPath(barRect, 5f);
            var st = g.Save();
            g.SetClip(clipPath);
            var curX = barRect.Left;
            for (var i = 0; i < models.Count && curX < barRect.Right; i++)
            {
                var share = (double)models[i].Tokens.TotalTokens / report.Totals.TotalTokens;
                var segW = i == models.Count - 1 ? barRect.Right - curX : Math.Max(share > 0.004 ? 4 : 0, (int)Math.Round(share * barRect.Width));
                if (segW <= 0) continue;
                using var sb = new SolidBrush(palette[i % palette.Length]);
                g.FillRectangle(sb, curX, barRect.Top, segW, barRect.Height);
                curX += segW;
            }
            g.Restore(st);
        }

        if (models.Count == 0)
        {
            UiTypography.DrawCrispText(
                g, "当前周期内尚未产生模型调用记录", fRow,
                new Rectangle(card.Left + 18, card.Top + 72, card.Width - 36, card.Height - 90),
                textMuted, cardBg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }

        var maxShow = Math.Min(5, models.Count);
        var rowY = card.Top + 70;
        var rowStep = 36;
        var maxModelTok = Math.Max(1UL, models[0].Tokens.TotalTokens);

        for (var i = 0; i < maxShow; i++)
        {
            var m = models[i];
            var col = palette[i % palette.Length];
            var y = rowY + i * rowStep;

            using (var dotB = new SolidBrush(col))
                g.FillEllipse(dotB, card.Left + 18, y + 5, 8, 8);

            var label = report.Source == TokenUsageSourceFilter.All
                ? $"{m.DisplayName} · {(m.SourceTag == "Antigravity" ? "AG" : "Codex")}"
                : m.DisplayName;

            UiTypography.DrawCrispText(
                g, label, fRow,
                new Rectangle(card.Left + 34, y, 250, 18),
                textPrimary, cardBg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            var statTxt = $"{TokenUsageService.FormatCompactTokens(m.Tokens.TotalTokens, 1)}  ({m.SharePercent:F1}%)";
            UiTypography.DrawCrispText(
                g, statTxt, fRowBold,
                new Rectangle(card.Right - 146, y, 128, 18),
                textSecondary, cardBg,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            // Mini progress bar beneath row
            var progRect = new Rectangle(card.Left + 34, y + 22, card.Width - 52, 6);
            FillRoundedCard(g, progRect, trackBg, Color.Transparent, 3);
            var fillW = Math.Max(6, (int)Math.Round(progRect.Width * ((double)m.Tokens.TotalTokens / maxModelTok)));
            using var fillBrush = new LinearGradientBrush(new Rectangle(progRect.Left, progRect.Top, fillW, progRect.Height), col, SwitcherPalette.BlendColor(col, Color.White, 0.22), LinearGradientMode.Horizontal);
            DrawRoundedRectPath(g, new RectangleF(progRect.Left, progRect.Top, fillW, progRect.Height), 3f, fillBrush, null);
        }
    }

    private static void PaintHeatmapBento(
        Graphics g, Rectangle card, TokenUsageSummaryReport report, bool dark,
        Color cardBg, Color cardBorder, Color trackBg, Color textPrimary, Color textSecondary, Color textMuted, Color emerald,
        Font fSecTitle, Font fMicro)
    {
        FillRoundedCard(g, card, cardBg, cardBorder, 14);

        var heatTitle = report.IsHourly
            ? "今日 24 小时活跃热力图"
            : report.Series.Count <= 7 ? "本周每日活跃热力图" : "GitHub 风格活跃热力图";

        UiTypography.DrawCrispText(
            g, heatTitle, fSecTitle,
            new Rectangle(card.Left + 18, card.Top + 14, 240, 24),
            textPrimary, cardBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // GitHub 5-level green ramp
        var levels = dark
            ? new[]
            {
                Color.FromArgb(30, 41, 64),
                Color.FromArgb(14, 68, 41),
                Color.FromArgb(0, 109, 50),
                Color.FromArgb(38, 166, 65),
                Color.FromArgb(57, 211, 83)
            }
            : new[]
            {
                Color.FromArgb(235, 239, 246),
                Color.FromArgb(155, 233, 168),
                Color.FromArgb(64, 196, 99),
                Color.FromArgb(48, 161, 78),
                Color.FromArgb(33, 110, 57)
            };

        var series = report.Series;
        var maxTok = series.Count > 0 ? series.Max(s => s.Tokens.TotalTokens) : 0UL;
        TokenUsageBucketPoint? peak = null;
        foreach (var pt in series)
            if (pt.Tokens.TotalTokens > 0 && (peak is null || pt.Tokens.TotalTokens > peak.Tokens.TotalTokens)) peak = pt;

        var peakSummary = peak is null
            ? "等待活跃记录"
            : $"峰值 {peak.Label} · {TokenUsageService.FormatCompactTokens(peak.Tokens.TotalTokens, 1)}";

        UiTypography.DrawCrispText(
            g, peakSummary, fMicro,
            new Rectangle(card.Right - 195, card.Top + 16, 177, 20),
            emerald, cardBg,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var gridArea = new Rectangle(card.Left + 18, card.Top + 50, card.Width - 36, card.Height - 92);

        if (report.IsHourly)
        {
            // 6 cols x 4 rows (24 hours)
            int cols = 6, rows = 4, gap = 8;
            var cellW = (gridArea.Width - (cols - 1) * gap) / cols;
            var cellH = (gridArea.Height - (rows - 1) * gap) / rows;
            for (var h = 0; h < 24; h++)
            {
                var r = h / cols;
                var c = h % cols;
                var tok = h < series.Count ? series[h].Tokens.TotalTokens : 0UL;
                var lv = BucketHeatLevel(tok, maxTok);
                var tile = new Rectangle(gridArea.Left + c * (cellW + gap), gridArea.Top + r * (cellH + gap), cellW, cellH);
                FillRoundedCard(g, tile, levels[lv], Color.FromArgb(dark ? 45 : 28, cardBorder), 7);
                var fg = lv >= 3 ? (dark ? Color.FromArgb(8, 28, 18) : Color.White) : textSecondary;
                UiTypography.DrawCrispText(g, $"{h:D2}:00", fMicro, tile, fg, levels[lv], TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
        else if (series.Count <= 7 && series.Count > 0)
        {
            // 7 large daily GitHub blocks with day label + compact count
            int cols = series.Count, gap = 8;
            var cellW = (gridArea.Width - (cols - 1) * gap) / Math.Max(1, cols);
            var cellH = gridArea.Height - 26;
            for (var i = 0; i < series.Count; i++)
            {
                var b = series[i];
                var lv = BucketHeatLevel(b.Tokens.TotalTokens, maxTok);
                var tile = new Rectangle(gridArea.Left + i * (cellW + gap), gridArea.Top + 4, cellW, cellH);
                FillRoundedCard(g, tile, levels[lv], Color.FromArgb(dark ? 50 : 30, cardBorder), 10);

                var fg = lv >= 3 ? (dark ? Color.FromArgb(8, 28, 18) : Color.White) : textPrimary;
                var valTxt = b.Tokens.TotalTokens > 0 ? TokenUsageService.FormatCompactTokens(b.Tokens.TotalTokens, 1) : "—";
                UiTypography.DrawCrispText(g, valTxt, fMicro, tile, fg, levels[lv], TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

                UiTypography.DrawCrispText(
                    g, b.Label, fMicro,
                    new Rectangle(tile.Left - 2, tile.Bottom + 5, tile.Width + 4, 18),
                    textSecondary, cardBg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
        else
        {
            // Multi-day GitHub calendar grid: 7 rows (Mon..Sun) x N week columns (last 10..12 weeks or 35 days)
            var displayDays = BuildCalendarHeatmapCells(series, report.EndDateLocal, maxWeeks: 11);
            var weekCols = Math.Max(5, (displayDays.Count + 6) / 7);
            var labelColW = 22;
            var gap = 5;
            var availW = gridArea.Width - labelColW - 4;
            var availH = gridArea.Height - 2;
            var cell = Math.Min((availW - (weekCols - 1) * gap) / weekCols, (availH - 6 * gap) / 7);
            cell = Math.Clamp(cell, 12, 24);
            var gridW = weekCols * cell + (weekCols - 1) * gap;
            var gridH = 7 * cell + 6 * gap;
            var startX = gridArea.Left + labelColW + Math.Max(0, (availW - gridW) / 2);
            var startY = gridArea.Top + Math.Max(0, (availH - gridH) / 2);

            var wdLabels = new[] { "一", "", "三", "", "五", "", "日" };
            for (var r = 0; r < 7; r++)
            {
                if (wdLabels[r].Length == 0) continue;
                UiTypography.DrawCrispText(
                    g, wdLabels[r], fMicro,
                    new Rectangle(startX - labelColW - 4, startY + r * (cell + gap), labelColW, cell),
                    textMuted, cardBg,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }

            for (var idx = 0; idx < displayDays.Count; idx++)
            {
                var col = idx / 7;
                var row = idx % 7;
                var (_, tok, inRange) = displayDays[idx];
                var lv = inRange ? BucketHeatLevel(tok, maxTok) : 0;
                var tileCol = inRange ? levels[lv] : Color.FromArgb(dark ? 110 : 120, trackBg);
                var rect = new Rectangle(startX + col * (cell + gap), startY + row * (cell + gap), cell, cell);
                FillRoundedCard(g, rect, tileCol, Color.Transparent, Math.Max(3, cell / 5));
            }
        }

        // Bottom legend: 少 [][][][][] 多
        var legY = card.Bottom - 26;
        UiTypography.DrawCrispText(
            g, $"共活跃 {report.ActiveDays} 天 · {report.TotalTurns:N0} 轮",
            fMicro, new Rectangle(card.Left + 18, legY, 220, 18), textMuted, cardBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var legRight = card.Right - 18;
        UiTypography.DrawCrispText(g, "多", fMicro, new Rectangle(legRight - 16, legY, 16, 18), textMuted, cardBg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var sqX = legRight - 22 - levels.Length * 15;
        for (var i = 0; i < levels.Length; i++)
            FillRoundedCard(g, new Rectangle(sqX + i * 15, legY + 3, 11, 11), levels[i], Color.Transparent, 3);
        UiTypography.DrawCrispText(g, "少", fMicro, new Rectangle(sqX - 22, legY, 18, 18), textMuted, cardBg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private static List<(DateOnly Date, ulong Tokens, bool InRange)> BuildCalendarHeatmapCells(
        IReadOnlyList<TokenUsageBucketPoint> series, DateOnly endDate, int maxWeeks)
    {
        var map = new Dictionary<DateOnly, ulong>();
        var minDate = endDate;
        foreach (var b in series)
        {
            if (DateOnly.TryParseExact(b.DateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                map[d] = b.Tokens.TotalTokens;
                if (d < minDate) minDate = d;
            }
        }

        // Align end to Sunday, start to Monday covering either all series days (up to maxWeeks) or minimum 5 weeks
        var endDow = ((int)endDate.DayOfWeek + 6) % 7; // Mon=0..Sun=6
        var gridEnd = endDate.AddDays(6 - endDow);
        var rawWeeks = Math.Clamp((int)Math.Ceiling((gridEnd.DayNumber - minDate.DayNumber + 1) / 7.0), 5, maxWeeks);
        var gridStart = gridEnd.AddDays(-(rawWeeks * 7 - 1));

        var cells = new List<(DateOnly, ulong, bool)>(rawWeeks * 7);
        for (var d = gridStart; d <= gridEnd; d = d.AddDays(1))
        {
            var inRange = d <= endDate && d >= minDate.AddDays(-1);
            map.TryGetValue(d, out var tok);
            cells.Add((d, tok, inRange));
        }
        return cells;
    }

    private static int BucketHeatLevel(ulong tok, ulong maxTok)
    {
        if (tok == 0 || maxTok == 0) return 0;
        var ratio = (double)tok / maxTok;
        if (ratio >= 0.72) return 4;
        if (ratio >= 0.42) return 3;
        if (ratio >= 0.18) return 2;
        return 1;
    }

    private static (string Label, Color Color) ComputeRankBadge(ulong totalTokens, bool dark)
    {
        if (totalTokens >= 500_000_000UL) return ("⚡ S+ 算力巅峰", dark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6));
        if (totalTokens >= 100_000_000UL) return ("✦ S 级架构领航", dark ? Color.FromArgb(167, 139, 250) : Color.FromArgb(124, 58, 237));
        if (totalTokens >= 20_000_000UL) return ("★ A+ 高频编码侠", dark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199));
        if (totalTokens >= 3_000_000UL) return ("❖ A 级全栈搭档", dark ? Color.FromArgb(52, 211, 153) : Color.FromArgb(5, 150, 105));
        if (totalTokens > 0UL) return ("● 稳健推进中", dark ? Color.FromArgb(96, 165, 250) : Color.FromArgb(37, 99, 235));
        return ("○ 蓄力待发", dark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(100, 116, 139));
    }

    private static int DrawTagPill(Graphics g, int x, int y, string text, Color accent, bool dark, bool neutral = false)
    {
        using var f = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        var w = TextRenderer.MeasureText(text, f).Width + 16;
        var rect = new Rectangle(x, y, Math.Max(54, w), 24);
        var fill = neutral
            ? accent
            : SwitcherPalette.BlendColor(dark ? Color.FromArgb(19, 27, 45) : Color.White, accent, dark ? 0.24 : 0.14);
        var border = neutral ? Color.Transparent : Color.FromArgb(dark ? 110 : 80, accent);
        var fg = neutral
            ? (dark ? Color.FromArgb(216, 226, 244) : Color.FromArgb(51, 65, 85))
            : (dark ? SwitcherPalette.BlendColor(accent, Color.White, 0.25) : SwitcherPalette.BlendColor(accent, Color.Black, 0.16));

        FillRoundedCard(g, rect, fill, border, 12);
        UiTypography.DrawCrispText(g, text, f, rect, fg, fill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        return rect.Width;
    }

    private static void DrawCornerWatermark(Graphics g, int rightX, int centerY, Color accentA, Color accentB, Color textPrimary, Color textMuted, Color bg, Font fBrand, Font fMicro)
    {
        const string brand = "FTC Switcher";
        var brandW = TextRenderer.MeasureText(brand, fBrand).Width + 4;
        var brandRect = new Rectangle(rightX - brandW, centerY - 10, brandW, 20);
        UiTypography.DrawCrispText(g, brand, fBrand, brandRect, textPrimary, bg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Mini iconic twin-arc compass emblem to the left of brand text
        var ex = brandRect.Left - 22;
        var ey = centerY - 8;
        using var p1 = new Pen(accentA, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var p2 = new Pen(accentB, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(p1, ex, ey, 16, 16, 130, 145);
        g.DrawArc(p2, ex, ey, 16, 16, -50, 145);
        using var dotB = new SolidBrush(textMuted);
        g.FillEllipse(dotB, ex + 6.5f, ey + 6.5f, 3f, 3f);
    }

    private static AvatarRecipe ResolveCardAvatar(AvatarRecipe? avatar, string? appDataRoot)
    {
        if (avatar is not null) return avatar.Clamp();
        try
        {
            var settings = SwitcherSettings.Load(appDataRoot);
            if (settings.CustomAvatar is not null) return settings.CustomAvatar.Clamp();
        }
        catch { }

        // Default showcase companion: 3D Naked-Eye Halo Gojo
        return AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0]);
    }

    private static Color ResolveRingAccent(AvatarRecipe recipe, bool dark)
    {
        if (!string.IsNullOrWhiteSpace(recipe.RingHex))
        {
            try { return ColorTranslator.FromHtml(recipe.RingHex); } catch { }
        }
        return dark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
    }

    private static void DrawAmbientGlow(Graphics g, float cx, float cy, float radius, Color color, int peakAlpha)
    {
        for (var i = 3; i >= 1; i--)
        {
            var r = radius * (0.42f + i * 0.20f);
            var a = Math.Clamp(peakAlpha / (i + 1), 4, 80);
            using var b = new SolidBrush(Color.FromArgb(a, color));
            g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);
        }
    }

    private static void FillRoundedCard(Graphics g, Rectangle rect, Color fill, Color border, int radius)
    {
        using var path = CreateRoundedPath(rect, radius);
        using var fb = new SolidBrush(fill);
        g.FillPath(fb, path);
        if (border.A > 0)
        {
            using var bp = new Pen(border, 1f);
            g.DrawPath(bp, path);
        }
    }

    private static void DrawRoundedRectPath(Graphics g, RectangleF rect, float radius, Brush? fill, Pen? stroke)
    {
        using var path = CreateRoundedPath(rect, radius);
        if (fill is not null) g.FillPath(fill, path);
        if (stroke is not null) g.DrawPath(stroke, path);
    }

    private static GraphicsPath CreateRoundedPath(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = MathF.Min(radius * 2f, MathF.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>
/// Interactive modal preview & export dialog for the AI Coding Battle Card (Today / Week / Month).
/// </summary>
internal sealed class TokenBattleCardDialog : ModernFormBase
{
    private readonly TokenUsageSourceFilter _source;
    private readonly string? _antigravityDataDirOverride, _codexHomeOverride, _appDataOverride;
    private readonly AvatarRecipe? _avatarOverride;
    private TokenUsageRangePreset _range;
    private TokenUsageSummaryReport? _report;
    private bool _darkCard = true;
    private bool _loading;
    private int _loadSeq;
    private Bitmap? _cardBitmap;
    private string? _hoverTag;
    private string _statusMessage = "支持一键复制图片发群/朋友圈，或保存高清 960×580 PNG 到本地";

    private Rectangle _headerRect, _closeBtnRect, _previewFrameRect, _copyBtnRect, _saveBtnRect, _darkBtnRect, _lightBtnRect;
    private readonly (TokenUsageRangePreset Preset, string Label, Rectangle Rect)[] _periodButtons = new (TokenUsageRangePreset, string, Rectangle)[3];

    public TokenBattleCardDialog(
        SwitcherPalette palette,
        TokenUsageSourceFilter source,
        TokenUsageRangePreset initialRange,
        TokenUsageSummaryReport? initialReport = null,
        string? antigravityDataDirOverride = null,
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        AvatarRecipe? avatarOverride = null)
        : base(palette)
    {
        _source = source;
        _range = NormalizeCardPeriod(initialRange);
        _antigravityDataDirOverride = antigravityDataDirOverride;
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        _avatarOverride = avatarOverride;
        _darkCard = palette.IsDark || true; // Default Obsidian Pro look (user can toggle to Porcelain Light)
        if (initialReport is not null && initialReport.Source == source && initialReport.Range == _range)
            _report = initialReport;

        Text = "FTC Switcher · AI 编程战报卡片";
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        DragHeaderHeight = 0;

        ApplyLayout();
        if (_report is not null) RebuildCardBitmap();
        Shown += (_, _) =>
        {
            if (_report is null) _ = ReloadPeriodAsync(_range);
        };
    }

    private static TokenUsageRangePreset NormalizeCardPeriod(TokenUsageRangePreset r) => r switch
    {
        TokenUsageRangePreset.Today => TokenUsageRangePreset.Today,
        TokenUsageRangePreset.Days7 => TokenUsageRangePreset.Days7,
        _ => TokenUsageRangePreset.Month
    };

    private int Dpi => DeviceDpi > 0 ? DeviceDpi : 96;
    private Font F(double px, bool bold = false) => UiPaintCache.PixelFont(px, bold, Dpi);

    private void ApplyLayout()
    {
        int w = ScalePx(860), h = ScalePx(616), pad = ScalePx(20), hdrH = ScalePx(52);
        if (ClientSize.Width != w || ClientSize.Height != h) ClientSize = new Size(w, h);
        _headerRect = new Rectangle(0, 0, w, hdrH);
        _closeBtnRect = new Rectangle(w - pad - ScalePx(32), ScalePx(11), ScalePx(32), ScalePx(30));

        // Period selector pills in toolbar row
        int toolY = hdrH + ScalePx(8), toolH = ScalePx(30), x = pad;
        var defs = new (TokenUsageRangePreset P, string L, int W)[]
        {
            (TokenUsageRangePreset.Today, "今日战报", 82),
            (TokenUsageRangePreset.Days7, "本周战报", 82),
            (TokenUsageRangePreset.Month, "本月战报", 82)
        };
        for (var i = 0; i < defs.Length; i++)
        {
            var pw = ScalePx(defs[i].W);
            _periodButtons[i] = (defs[i].P, defs[i].L, new Rectangle(x, toolY, pw, toolH));
            x += pw + ScalePx(8);
        }

        // Card theme toggle on right of toolbar row
        var thW = ScalePx(88);
        _lightBtnRect = new Rectangle(w - pad - thW, toolY, thW, toolH);
        _darkBtnRect = new Rectangle(_lightBtnRect.Left - thW - ScalePx(6), toolY, thW, toolH);

        // Preview frame keeping 960:580 aspect ratio
        int prevTop = toolY + toolH + ScalePx(12);
        int bottomAreaH = ScalePx(64);
        int availW = w - pad * 2;
        int availH = h - prevTop - bottomAreaH;
        double aspect = (double)TokenBattleCardGenerator.CardWidth / TokenBattleCardGenerator.CardHeight;
        int pwBox = availW;
        int phBox = (int)Math.Round(pwBox / aspect);
        if (phBox > availH)
        {
            phBox = availH;
            pwBox = (int)Math.Round(phBox * aspect);
        }
        _previewFrameRect = new Rectangle((w - pwBox) / 2, prevTop + (availH - phBox) / 2, pwBox, phBox);

        // Bottom actions
        int btnY = h - ScalePx(48), btnH = ScalePx(34);
        _saveBtnRect = new Rectangle(w - pad - ScalePx(152), btnY, ScalePx(152), btnH);
        _copyBtnRect = new Rectangle(_saveBtnRect.Left - ScalePx(174), btnY, ScalePx(164), btnH);
    }

    private async Task ReloadPeriodAsync(TokenUsageRangePreset range)
    {
        var seq = Interlocked.Increment(ref _loadSeq);
        _range = range;
        _loading = true;
        Invalidate();
        try
        {
            var rep = await Task.Run(() => TokenUsageService.QueryUsage(_source, range, _antigravityDataDirOverride, _codexHomeOverride, _appDataOverride));
            if (IsDisposed || seq != Volatile.Read(ref _loadSeq)) return;
            _report = rep;
            RebuildCardBitmap();
        }
        catch (Exception ex)
        {
            _statusMessage = $"生成战报失败：{ex.Message}";
        }
        finally
        {
            if (!IsDisposed && seq == Volatile.Read(ref _loadSeq))
            {
                _loading = false;
                Invalidate();
            }
        }
    }

    private void RebuildCardBitmap()
    {
        if (_report is null) return;
        var next = TokenBattleCardGenerator.RenderBattleCardBitmap(
            _report,
            new TokenBattleCardOptions(DarkTheme: _darkCard, Avatar: _avatarOverride, AppDataRoot: _appDataOverride));
        var old = _cardBitmap;
        _cardBitmap = next;
        old?.Dispose();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x0084 && (int)m.Result == 1)
        {
            var pt = PointToClient(Cursor.Position);
            if (_headerRect.Contains(pt) && !_closeBtnRect.Contains(pt)) m.Result = (IntPtr)2;
        }
    }

    private string? HitTest(Point pt)
    {
        if (_closeBtnRect.Contains(pt)) return "close";
        if (_copyBtnRect.Contains(pt)) return "copy";
        if (_saveBtnRect.Contains(pt)) return "save";
        if (_darkBtnRect.Contains(pt)) return "dark";
        if (_lightBtnRect.Contains(pt)) return "light";
        for (var i = 0; i < _periodButtons.Length; i++)
            if (_periodButtons[i].Rect.Contains(pt)) return "per:" + i;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (!string.Equals(hit, _hoverTag, StringComparison.Ordinal))
        {
            _hoverTag = hit;
            Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverTag is not null) { _hoverTag = null; Cursor = Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = HitTest(e.Location);
        if (hit == "close") { Close(); return; }
        if (hit == "dark" && !_darkCard) { _darkCard = true; RebuildCardBitmap(); Invalidate(); return; }
        if (hit == "light" && _darkCard) { _darkCard = false; RebuildCardBitmap(); Invalidate(); return; }
        if (hit == "copy") { CopyCardToClipboard(); return; }
        if (hit == "save") { SaveCardToDisk(); return; }
        if (hit is not null && hit.StartsWith("per:") && int.TryParse(hit[4..], out var idx))
        {
            var target = _periodButtons[idx].Preset;
            if (target != _range || _report is null) _ = ReloadPeriodAsync(target);
        }
    }

    private void CopyCardToClipboard()
    {
        if (_cardBitmap is null) return;
        try
        {
            Clipboard.SetImage(_cardBitmap);
            _statusMessage = "✓ 已复制高清战报 PNG 到剪贴板，直接 Ctrl+V 即可分享！";
            Invalidate();
        }
        catch (Exception ex)
        {
            _statusMessage = $"复制剪贴板失败：{ex.Message}";
            Invalidate();
        }
    }

    private void SaveCardToDisk()
    {
        if (_cardBitmap is null) return;
        var periodTag = _range switch { TokenUsageRangePreset.Today => "today", TokenUsageRangePreset.Days7 => "week", _ => "month" };
        using var sfd = new SaveFileDialog
        {
            Title = "保存 AI 编程战报卡片",
            Filter = "PNG 高清图片 (*.png)|*.png",
            FileName = $"FTC-BattleReport-{periodTag}-{DateTime.Now:yyyyMMdd}.png",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            _cardBitmap.Save(sfd.FileName, ImageFormat.Png);
            _statusMessage = $"✓ 已保存战报图到：{Path.GetFileName(sfd.FileName)}";
            Invalidate();
        }
        catch (Exception ex)
        {
            _statusMessage = $"保存失败：{ex.Message}";
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.FillRectangle(UiPaintCache.Brush(Palette.Surface), ClientRectangle);
        base.OnPaint(e);

        var pad = ScalePx(20);
        var accent = Palette.AccentAntigravity;

        UiPaintCache.DrawRounded(g, new Rectangle(pad, ScalePx(15), ScalePx(4), ScalePx(20)), accent, Color.Transparent, ScalePx(2));
        UiTypography.DrawCrispText(g, "AI 编程战报卡片生成器", F(16, true), new Rectangle(pad + ScalePx(12), ScalePx(11), ScalePx(280), ScalePx(28)), Palette.TextPrimary, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        DrawBtn(g, _closeBtnRect, "✕", false, _hoverTag == "close", accent);
        g.DrawLine(UiPaintCache.Pen(Color.FromArgb(40, Palette.Border)), pad, _headerRect.Bottom, Width - pad, _headerRect.Bottom);

        for (var i = 0; i < _periodButtons.Length; i++)
            DrawBtn(g, _periodButtons[i].Rect, _periodButtons[i].Label, _range == _periodButtons[i].Preset, _hoverTag == "per:" + i, accent);

        DrawBtn(g, _darkBtnRect, "🌙 曜石黑", _darkCard, _hoverTag == "dark", accent);
        DrawBtn(g, _lightBtnRect, "☀ 瓷白极简", !_darkCard, _hoverTag == "light", accent);

        // Card preview frame
        var frameOuter = Rectangle.Inflate(_previewFrameRect, 2, 2);
        UiPaintCache.DrawRounded(g, frameOuter, Palette.CardBackground, Palette.Border, ScalePx(10));
        if (_cardBitmap is not null && !_loading)
        {
            g.DrawImage(_cardBitmap, _previewFrameRect);
        }
        else
        {
            UiTypography.DrawCrispText(g, "正在合成高清 AI 编程战报…", F(13), _previewFrameRect, Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // Footer status & export buttons
        var statusRect = new Rectangle(pad, _copyBtnRect.Top, Math.Max(100, _copyBtnRect.Left - pad - ScalePx(12)), _copyBtnRect.Height);
        var statusColor = _statusMessage.StartsWith("✓", StringComparison.Ordinal) ? Palette.AccentAccount : Palette.TextSecondary;
        UiTypography.DrawCrispText(g, _statusMessage, F(11.5), statusRect, statusColor, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        DrawBtn(g, _copyBtnRect, "📋 一键复制战报图", true, _hoverTag == "copy", accent);
        DrawBtn(g, _saveBtnRect, "💾 保存高清 PNG", false, _hoverTag == "save", accent);
    }

    private void DrawBtn(Graphics g, Rectangle rect, string text, bool primary, bool hovered, Color accent)
    {
        var bg = primary
            ? (hovered ? SwitcherPalette.BlendColor(accent, Color.White, 0.14) : accent)
            : (hovered ? Palette.CardHover : Palette.CardBackground);
        UiPaintCache.DrawRounded(g, rect, bg, primary ? accent : Palette.Border, ScalePx(8));
        UiTypography.DrawCrispText(g, text, F(12, primary), rect, primary ? Color.White : Palette.TextPrimary, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cardBitmap?.Dispose();
            _cardBitmap = null;
            ProcessMemoryTrimmer.TrimIdleMemory();
        }
        base.Dispose(disposing);
    }
}
