using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal static partial class AvatarRenderer
{
    // ==================== Extended Outfits (+46) ====================

    private static void DrawExtendedOutfit(Graphics g, float cx, float headCy, float hr, float r, float u, float shY,
        AvatarOutfitStyle outfit, Color main, Color trim, Color skin, Color ink, float ol)
    {
        var stroke = UiPaintCache.Pen(Color.FromArgb(185, ink), MathF.Max(0.95f, 1.05f * u * ol));
        var thinStroke = UiPaintCache.Pen(Color.FromArgb(145, ink), MathF.Max(0.7f, 0.78f * u * ol));
        var trimPen = UiPaintCache.Pen(trim, MathF.Max(1.6f, 1.8f * u), roundCap: true);
        var foldPen = UiPaintCache.Pen(Color.FromArgb(48, Color.Black), MathF.Max(0.85f, 0.9f * u), roundCap: true);

        switch (outfit)
        {
            case AvatarOutfitStyle.DemonSlayerCheckHaori:
                // Tanjiro green & black ichimatsu checkered haori cleanly clipped inside torso + dark Corps uniform!
                var cell = 3.7f * u;
                for (int row = 0; row < 5; row++)
                    for (int col = -5; col <= 5; col++)
                        if (((row + col) & 1) == 0)
                            g.FillRectangle(UiPaintCache.Brush(trim), cx + col * cell - cell * 0.5f, shY + row * cell - 0.5f * u, cell, cell);
                // Center black Demon Slayer Corps uniform & buttons
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(24, 28, 36)), cx - 4.8f * u, shY - 1.0f * u, 9.6f * u, 18f * u);
                g.DrawLine(thinStroke, cx - 4.8f * u, shY - 1f * u, cx - 4.8f * u, shY + 18f * u);
                g.DrawLine(thinStroke, cx + 4.8f * u, shY - 1f * u, cx + 4.8f * u, shY + 18f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(65, Color.White), MathF.Max(0.75f, 0.8f * u)), cx, shY + 1.5f * u, cx, shY + 16f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx - 1.0f * u, shY + 4.2f * u, 2.0f * u, 2.0f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx - 1.0f * u, shY + 9.2f * u, 2.0f * u, 2.0f * u);
                break;

            case AvatarOutfitStyle.DemonSlayerFlameHaori:
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(248, 250, 252)), cx - r, shY, r * 2f, 18f * u);
                for (int i = -3; i <= 3; i++)
                    g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx + i * 5.2f * u - 2.6f * u, shY + 14.5f * u), new PointF(cx + i * 5.2f * u, shY + 5.0f * u), new PointF(cx + i * 5.2f * u + 2.6f * u, shY + 14.5f * u)]);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(24, 28, 36)), cx - 4.5f * u, shY - 1.0f * u, 9.0f * u, 18f * u);
                break;

            case AvatarOutfitStyle.DemonSlayerButterflyHaori:
                g.FillRectangle(UiPaintCache.Brush(Color.White), cx - r, shY, r * 2f, 18f * u);
                g.DrawArc(trimPen, cx - 14f * u, shY + 3f * u, 10f * u, 8f * u, 0f, 180f);
                g.DrawArc(trimPen, cx + 4f * u, shY + 3f * u, 10f * u, 8f * u, 0f, 180f);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(24, 28, 36)), cx - 4.5f * u, shY - 1.0f * u, 9.0f * u, 18f * u);
                break;

            case AvatarOutfitStyle.DemonSlayerSplitHaori:
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(153, 27, 27)), cx - r, shY, r, 18f * u);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(21, 128, 61)), cx, shY, r, 18f * u);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(24, 28, 36)), cx - 4.5f * u, shY - 1.0f * u, 9.0f * u, 18f * u);
                break;

            case AvatarOutfitStyle.JujutsuGoldButton:
            case AvatarOutfitStyle.DkGakuranCollar:
                // Sleek Jujutsu High dark-navy coat with subtle center seam, swirling gold button & shoulder folds
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(90, 148, 163, 184), MathF.Max(0.8f, 0.9f * u)), cx + 1.2f * u, shY + 2.2f * u, cx + 1.2f * u, shY + 17f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx - 0.3f * u, shY + 5.8f * u, 2.7f * u, 2.7f * u);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(133, 77, 14), MathF.Max(0.6f, 0.7f * u)), cx + 0.1f * u, shY + 6.2f * u, 1.9f * u, 1.9f * u, 0f, 260f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx - 0.3f * u, shY + 10.8f * u, 2.7f * u, 2.7f * u);
                g.DrawLine(foldPen, cx - 12.2f * u, shY + 3.2f * u, cx - 14.5f * u, shY + 13.5f * u);
                g.DrawLine(foldPen, cx + 12.2f * u, shY + 3.2f * u, cx + 14.5f * u, shY + 13.5f * u);
                break;

            case AvatarOutfitStyle.AkatsukiRedCloud:
                // Authentic Akatsuki black cloak + center silver zipper + white-outlined multi-lobe crimson clouds!
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(203, 213, 225), MathF.Max(1.05f, 1.15f * u)), cx, shY + 2.0f * u, cx, shY + 18f * u);
                DrawAkatsukiCloud(g, cx - 8.6f * u, shY + 8.6f * u, 3.2f * u, trim);
                DrawAkatsukiCloud(g, cx + 8.6f * u, shY + 7.2f * u, 3.2f * u, trim);
                break;

            case AvatarOutfitStyle.MarineJusticeCoat:
                g.FillRectangle(UiPaintCache.Brush(Color.White), cx - r, shY - 0.8f * u, r * 2f, 18f * u);
                foreach (var s in new[] { -1f, 1f })
                    g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx + s * 10.5f * u - 3.5f * u, shY + 0.4f * u, 7f * u, 3.6f * u);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - 5f * u, shY), new PointF(cx, shY + 9.5f * u), new PointF(cx + 5f * u, shY)]);
                break;

            case AvatarOutfitStyle.SurveyCorpsCloak:
                // Iconic Levi: dark-green Survey Corps hooded cloak draped over brown cropped jacket + crisp white layered cravat!
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(124, 86, 56)), [new PointF(cx - 6.8f * u, shY - 0.5f * u), new PointF(cx + 6.8f * u, shY - 0.5f * u), new PointF(cx + 5.8f * u, shY + 16f * u), new PointF(cx - 5.8f * u, shY + 16f * u)]);
                // Cloak shoulder drapes parting cleanly at center
                g.FillPolygon(UiPaintCache.Brush(main), [new PointF(cx - r, shY - 0.5f * u), new PointF(cx - 5.6f * u, shY - 0.5f * u), new PointF(cx - 4.4f * u, shY + 16f * u), new PointF(cx - r, shY + 16f * u)]);
                g.FillPolygon(UiPaintCache.Brush(main), [new PointF(cx + r, shY - 0.5f * u), new PointF(cx + 5.6f * u, shY - 0.5f * u), new PointF(cx + 4.4f * u, shY + 16f * u), new PointF(cx + r, shY + 16f * u)]);
                g.DrawLine(thinStroke, cx - 5.6f * u, shY, cx - 4.4f * u, shY + 16f * u);
                g.DrawLine(thinStroke, cx + 5.6f * u, shY, cx + 4.4f * u, shY + 16f * u);
                // Inner brown jacket lapels + white cravat ruffles
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(248, 250, 252)), [new PointF(cx - 3.6f * u, shY + 0.2f * u), new PointF(cx + 3.6f * u, shY + 0.2f * u), new PointF(cx + 2.6f * u, shY + 10.6f * u), new PointF(cx, shY + 12.2f * u), new PointF(cx - 2.6f * u, shY + 10.6f * u)]);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(148, 163, 184), MathF.Max(0.75f, 0.85f * u)), cx - 2.2f * u, shY + 5.2f * u, cx + 2.2f * u, shY + 5.2f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(148, 163, 184), MathF.Max(0.75f, 0.85f * u)), cx - 1.8f * u, shY + 8.4f * u, cx + 1.8f * u, shY + 8.4f * u);
                g.DrawPolygon(thinStroke, [new PointF(cx - 3.6f * u, shY + 0.2f * u), new PointF(cx + 3.6f * u, shY + 0.2f * u), new PointF(cx + 2.6f * u, shY + 10.6f * u), new PointF(cx, shY + 12.2f * u), new PointF(cx - 2.6f * u, shY + 10.6f * u)]);
                break;

            case AvatarOutfitStyle.KonohaJoninVest:
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(34, 85, 62)), cx - 11f * u, shY - 1.5f * u, 22f * u, 16f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(20, 50, 36), MathF.Max(1.2f, 1.3f * u)), cx, shY - 1.5f * u, cx, shY + 15f * u);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(22, 62, 44)), cx - 9.2f * u, shY + 5.5f * u, 6.2f * u, 4.8f * u);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(22, 62, 44)), cx + 3.0f * u, shY + 5.5f * u, 6.2f * u, 4.8f * u);
                break;

            case AvatarOutfitStyle.ShinigamiWhiteCollar:
            case AvatarOutfitStyle.ShrineMikoRedWhite:
            case AvatarOutfitStyle.SummerYukataFirework:
                var innerCol = outfit == AvatarOutfitStyle.ShrineMikoRedWhite ? Color.FromArgb(220, 38, 38) : Color.White;
                var lap = UiPaintCache.Pen(innerCol, MathF.Max(2.6f, 2.9f * u), roundCap: true);
                g.DrawLine(lap, cx + 7.2f * u, shY - 0.8f * u, cx - 1.4f * u, shY + 9.0f * u);
                g.DrawLine(lap, cx - 7.2f * u, shY - 0.8f * u, cx + 3.0f * u, shY + 11.4f * u);
                if (outfit == AvatarOutfitStyle.ShrineMikoRedWhite)
                {
                    g.FillRectangle(UiPaintCache.Brush(trim), cx - r, shY + 11.2f * u, r * 2f, 6f * u);
                    DrawMiniRibbonBow(g, cx, shY + 12.2f * u, 3.6f * u, Color.White, trim);
                }
                else if (outfit == AvatarOutfitStyle.SummerYukataFirework)
                    DrawFlower(g, cx + 8f * u, shY + 7.5f * u, 3.0f * u, 5, trim, Color.Gold);
                break;

            case AvatarOutfitStyle.JkBlazerPlaidBow:
                // Iconic Anya Eden Academy black blazer + bright gold lapel/shoulder trim + white shirt + large crimson ribbon bow!
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 5.4f * u, shY - 0.5f * u), new PointF(cx, shY + 7.8f * u), new PointF(cx + 5.4f * u, shY - 0.5f * u)]);
                var edenGold = UiPaintCache.Pen(Color.FromArgb(234, 179, 8), MathF.Max(1.3f, 1.55f * u), roundCap: true);
                var edenThin = UiPaintCache.Pen(Color.FromArgb(250, 204, 21), MathF.Max(0.85f, 0.95f * u), roundCap: true);
                // Gold blazer V-lapel & vertical gold front trim stripes
                g.DrawLines(edenGold, [new PointF(cx - 6.6f * u, shY - 0.4f * u), new PointF(cx, shY + 9.2f * u), new PointF(cx + 6.6f * u, shY - 0.4f * u)]);
                g.DrawLine(edenThin, cx - 11.5f * u, shY + 1.8f * u, cx - 13.8f * u, shY + 14.5f * u);
                g.DrawLine(edenThin, cx + 11.5f * u, shY + 1.8f * u, cx + 13.8f * u, shY + 14.5f * u);
                // Iconic crimson red bow with trailing tails
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - 1.2f * u, shY + 5.8f * u), new PointF(cx - 4.2f * u, shY + 11.6f * u), new PointF(cx - 1.6f * u, shY + 11.6f * u)]);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx + 1.2f * u, shY + 5.8f * u), new PointF(cx + 4.2f * u, shY + 11.6f * u), new PointF(cx + 1.6f * u, shY + 11.6f * u)]);
                DrawMiniRibbonBow(g, cx, shY + 5.6f * u, 5.2f * u, trim, SwitcherPalette.BlendColor(trim, Color.White, 0.25));
                break;

            case AvatarOutfitStyle.CeoSuitSilkCravat:
                // Iconic Kaito Kid pure white wide-lapel tuxedo + deep royal-blue dress shirt + crisp crimson red tie!
                var isWhiteTux = (main.R * 0.3 + main.G * 0.59 + main.B * 0.11) > 215;
                var shirtCol = isWhiteTux ? Color.FromArgb(29, 78, 216) : Color.White;
                g.FillPolygon(UiPaintCache.Brush(shirtCol), [new PointF(cx - 6.6f * u, shY - 0.6f * u), new PointF(cx, shY + 10.2f * u), new PointF(cx + 6.6f * u, shY - 0.6f * u)]);
                // Crimson necktie
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - 1.5f * u, shY + 1.2f * u), new PointF(cx + 1.5f * u, shY + 1.2f * u), new PointF(cx + 2.4f * u, shY + 10.6f * u), new PointF(cx, shY + 13.6f * u), new PointF(cx - 2.4f * u, shY + 10.6f * u)]);
                // Wide sharp tuxedo lapels
                var lapCol = SwitcherPalette.BlendColor(main, Color.FromArgb(226, 232, 240), isWhiteTux ? 0.25 : 0.12);
                foreach (var s in new[] { -1f, 1f })
                {
                    PointF[] lapel = [new(cx + s * 5.6f * u, shY - 0.6f * u), new(cx + s * 10.8f * u, shY + 3.4f * u), new(cx + s * 7.8f * u, shY + 5.8f * u), new(cx + s * 9.6f * u, shY + 7.2f * u), new(cx, shY + 11.4f * u)];
                    g.FillPolygon(UiPaintCache.Brush(lapCol), lapel);
                    g.DrawPolygon(thinStroke, lapel);
                }
                if (isWhiteTux)
                    g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(29, 78, 216)), [new PointF(cx + 8.5f * u, shY + 10.2f * u), new PointF(cx + 11.6f * u, shY + 10.2f * u), new PointF(cx + 10.6f * u, shY + 8.4f * u)]);
                break;

            case AvatarOutfitStyle.WizardSchoolRobe:
            case AvatarOutfitStyle.PreppyVNeckVest:
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 7.2f * u, shY), new PointF(cx, shY + 9.2f * u), new PointF(cx + 7.2f * u, shY)]);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx, shY + 1.5f * u), new PointF(cx - 2.6f * u, shY + 9.5f * u), new PointF(cx, shY + 12.5f * u), new PointF(cx + 2.6f * u, shY + 9.5f * u)]);
                if (outfit == AvatarOutfitStyle.WizardSchoolRobe)
                    g.DrawLine(UiPaintCache.Pen(Color.Gold, MathF.Max(1.1f, 1.2f * u)), cx - 1.8f * u, shY + 5.5f * u, cx + 1.8f * u, shY + 4.5f * u);
                break;

            case AvatarOutfitStyle.GothicLolitaLace:
            case AvatarOutfitStyle.MaidFrillApron:
            case AvatarOutfitStyle.PirateRuffleShirt:
                // Layered scalloped lace collar + crimson ribbon & gem brooch
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(248, 244, 250)), [new PointF(cx - 9.8f * u, shY - 0.5f * u), new PointF(cx, shY + 9.6f * u), new PointF(cx + 9.8f * u, shY - 0.5f * u)]);
                g.DrawArc(UiPaintCache.Pen(Color.White, MathF.Max(3.4f, 3.8f * u), DashStyle.Dot), cx - 10.8f * u, shY - 1.4f * u, 21.6f * u, 11.2f * u, 10f, 160f);
                DrawMiniRibbonBow(g, cx, shY + 6.4f * u, 5.0f * u, trim, Color.White);
                DrawGemDiamond(g, cx, shY + 6.4f * u, 1.4f * u, 1.8f * u, Color.Crimson, Color.Gold);
                break;

            case AvatarOutfitStyle.XianxiaWideSleeveJade:
            case AvatarOutfitStyle.MingHanfuStandCollar:
            case AvatarOutfitStyle.TangRuqunSilkRibbon:
            case AvatarOutfitStyle.NeoChineseQipao:
            case AvatarOutfitStyle.RepublicStudentTunic:
                // Layered immortal hanfu crossed collars + white inner trim + emerald jade pendant
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 4.6f * u, shY - 0.5f * u), new PointF(cx, shY + 6.6f * u), new PointF(cx + 4.6f * u, shY - 0.5f * u)]);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(2.2f, 2.4f * u), roundCap: true), cx + 7.2f * u, shY - 0.5f * u, cx - 1.4f * u, shY + 9.2f * u);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(2.4f, 2.7f * u), roundCap: true), cx - 7.2f * u, shY - 0.5f * u, cx + 3.2f * u, shY + 11.6f * u);
                if (outfit == AvatarOutfitStyle.XianxiaWideSleeveJade)
                {
                    g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(248, 250, 252)), cx - r, shY + 11.6f * u, r * 2f, 2.8f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(52, 211, 153)), cx - 2.3f * u, shY + 10.6f * u, 4.6f * u, 4.6f * u);
                    g.DrawEllipse(UiPaintCache.Pen(Color.Gold, MathF.Max(0.8f, 0.9f * u)), cx - 2.3f * u, shY + 10.6f * u, 4.6f * u, 4.6f * u);
                }
                else if (outfit is AvatarOutfitStyle.MingHanfuStandCollar or AvatarOutfitStyle.NeoChineseQipao)
                {
                    g.DrawLine(UiPaintCache.Pen(Color.Gold, MathF.Max(1.4f, 1.6f * u), roundCap: true), cx - 2.5f * u, shY + 2.5f * u, cx + 2.5f * u, shY + 2.5f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.Gold), cx - 1.2f * u, shY + 1.3f * u, 2.4f * u, 2.4f * u);
                }
                break;

            case AvatarOutfitStyle.CyberTechZipper:
            case AvatarOutfitStyle.SpacesuitRingCollar:
            case AvatarOutfitStyle.RacerStandSuit:
            case AvatarOutfitStyle.OutdoorShellZipper:
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.5f, 1.7f * u)), cx, shY + 2.5f * u, cx, shY + 16f * u);
                g.DrawLines(UiPaintCache.Pen(Color.FromArgb(190, trim), MathF.Max(1.05f, 1.15f * u), roundCap: true), [new PointF(cx - 12.5f * u, shY + 4.8f * u), new PointF(cx - 7.0f * u, shY + 8.5f * u), new PointF(cx - 7.0f * u, shY + 15f * u)]);
                g.DrawLines(UiPaintCache.Pen(Color.FromArgb(190, trim), MathF.Max(1.05f, 1.15f * u), roundCap: true), [new PointF(cx + 12.5f * u, shY + 4.8f * u), new PointF(cx + 7.0f * u, shY + 8.5f * u), new PointF(cx + 7.0f * u, shY + 15f * u)]);
                break;

            case AvatarOutfitStyle.ScientistLabCoat:
                g.FillRectangle(UiPaintCache.Brush(Color.White), cx - r, shY, r * 2f, 18f * u);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - 5.5f * u, shY), new PointF(cx, shY + 10.5f * u), new PointF(cx + 5.5f * u, shY)]);
                break;

            case AvatarOutfitStyle.BikerLeatherJacket:
            case AvatarOutfitStyle.VintageDenimJacket:
            case AvatarOutfitStyle.VarsityBaseballJacket:
                // Inner graphic tee + crisp biker wide lapels + metallic zipper accents
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(245, 240, 248)), [new PointF(cx - 5.2f * u, shY - 0.5f * u), new PointF(cx + 5.2f * u, shY - 0.5f * u), new PointF(cx + 4.2f * u, shY + 15f * u), new PointF(cx - 4.2f * u, shY + 15f * u)]);
                g.FillPolygon(UiPaintCache.Brush(SwitcherPalette.BlendColor(main, Color.Black, 0.25)), [new PointF(cx - 10.5f * u, shY), new PointF(cx - 4.5f * u, shY + 10.5f * u), new PointF(cx - 1.5f * u, shY + 4.8f * u)]);
                g.FillPolygon(UiPaintCache.Brush(SwitcherPalette.BlendColor(main, Color.Black, 0.25)), [new PointF(cx + 10.5f * u, shY), new PointF(cx + 4.5f * u, shY + 10.5f * u), new PointF(cx + 1.5f * u, shY + 4.8f * u)]);
                g.DrawLine(trimPen, cx - 10.2f * u, shY + 1.4f * u, cx - 4.8f * u, shY + 10.2f * u);
                g.DrawLine(trimPen, cx + 10.2f * u, shY + 1.4f * u, cx + 4.8f * u, shY + 10.2f * u);
                break;

            case AvatarOutfitStyle.OffShoulderSweater:
            case AvatarOutfitStyle.FrenchSquarePuff:
            case AvatarOutfitStyle.GalaPearlNecklace:
                g.FillEllipse(UiPaintCache.Brush(skin), cx - 10.2f * u, shY - 2.6f * u, 20.4f * u, 8.8f * u);
                g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(1.6f, 1.8f * u), roundCap: true), cx - 10.4f * u, shY - 1.6f * u, 20.8f * u, 8.0f * u, 12f, 156f);
                if (outfit == AvatarOutfitStyle.GalaPearlNecklace)
                    for (int i = -3; i <= 3; i++) g.FillEllipse(UiPaintCache.Brush(Color.White), cx + i * 2.6f * u - 1.1f * u, shY + 2.8f * u - MathF.Abs(i) * 0.45f * u, 2.2f * u, 2.2f * u);
                break;

            case AvatarOutfitStyle.ChanelTweedJacket:
                g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(2.2f, 2.5f * u), DashStyle.Dot), cx - 8.5f * u, shY - 1.5f * u, 17f * u, 9.5f * u, 10f, 160f);
                g.FillEllipse(UiPaintCache.Brush(Color.Gold), cx - 1.3f * u, shY + 7.0f * u, 2.6f * u, 2.6f * u);
                break;

            case AvatarOutfitStyle.SportJerseyVNeck:
                g.DrawLines(UiPaintCache.Pen(trim, MathF.Max(2.0f, 2.2f * u)), [new PointF(cx - 7.5f * u, shY), new PointF(cx, shY + 7.5f * u), new PointF(cx + 7.5f * u, shY)]);
                break;

            case AvatarOutfitStyle.HoodieSilverChain:
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(226, 232, 240), MathF.Max(1.8f, 2.0f * u), DashStyle.Dot), cx - 7.5f * u, shY + 1.0f * u, 15f * u, 9.5f * u, 15f, 150f);
                break;

            case AvatarOutfitStyle.PlushKigurumiCollar:
            case AvatarOutfitStyle.FurTrimWinterCoat:
                for (int i = -3; i <= 3; i++)
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(250, 248, 244)), cx + i * 3.8f * u - 3.2f * u, shY - 2.0f * u + MathF.Abs(i) * 0.5f * u, 6.4f * u, 6.0f * u);
                break;

            case AvatarOutfitStyle.KnightSilverPauldron:
                foreach (var s in new[] { -1f, 1f })
                {
                    var pr = new RectangleF(cx + s * 11f * u - 5.5f * u, shY - 1.0f * u, 11f * u, 8.5f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(203, 213, 225)), pr);
                    g.DrawEllipse(UiPaintCache.Pen(trim, MathF.Max(1.2f, 1.3f * u)), pr);
                }
                break;

            case AvatarOutfitStyle.VampireHighCape:
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(153, 27, 27)), [new PointF(cx - 14f * u, shY - 4.5f * u), new PointF(cx - 6f * u, shY + 5f * u), new PointF(cx - 12f * u, shY + 9f * u)]);
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(153, 27, 27)), [new PointF(cx + 14f * u, shY - 4.5f * u), new PointF(cx + 6f * u, shY + 5f * u), new PointF(cx + 12f * u, shY + 9f * u)]);
                DrawGemDiamond(g, cx, shY + 4.5f * u, 2.2f * u, 2.8f * u, Color.Crimson, Color.Gold);
                break;

            case AvatarOutfitStyle.StarryMageCloak:
                g.DrawArc(trimPen, cx - 12f * u, shY - 1f * u, 24f * u, 10f * u, 10f, 160f);
                DrawFourStar(g, cx, shY + 5.5f * u, 3.0f * u, Color.Gold);
                break;

            case AvatarOutfitStyle.DenimOverallStraps:
                g.FillRectangle(UiPaintCache.Brush(Color.White), cx - r, shY, r * 2f, 16f * u);
                g.FillRectangle(UiPaintCache.Brush(main), cx - 9f * u, shY, 4.2f * u, 16f * u);
                g.FillRectangle(UiPaintCache.Brush(main), cx + 4.8f * u, shY, 4.2f * u, 16f * u);
                g.FillEllipse(UiPaintCache.Brush(trim), cx - 7.8f * u, shY + 5f * u, 2.0f * u, 2.0f * u);
                g.FillEllipse(UiPaintCache.Brush(trim), cx + 5.8f * u, shY + 5f * u, 2.0f * u, 2.0f * u);
                break;

            case AvatarOutfitStyle.DetectivePlaidCape:
                g.DrawLine(trimPen, cx - 12f * u, shY + 4f * u, cx + 12f * u, shY + 4f * u);
                g.DrawLine(trimPen, cx - 6f * u, shY, cx - 6f * u, shY + 14f * u);
                g.DrawLine(trimPen, cx + 6f * u, shY, cx + 6f * u, shY + 14f * u);
                DrawMiniRibbonBow(g, cx, shY + 2.6f * u, 3.8f * u, trim, main);
                break;

            // ==================== 5 Dedicated Iconic Anime Outfits ====================

            case AvatarOutfitStyle.NezukoKimonoHaori:
                // Pink asanoha (hemp-leaf) kimono + white inner collar + red-white checkered obi + green obijime + dark brown open haori!
                var patPen = UiPaintCache.Pen(Color.FromArgb(105, Color.White), MathF.Max(0.6f, 0.7f * u));
                for (int i = -2; i <= 2; i++)
                {
                    var px = cx + i * 4.4f * u;
                    var py = shY + 4.8f * u;
                    g.DrawLine(patPen, px - 2.0f * u, py, px + 2.0f * u, py);
                    g.DrawLine(patPen, px - 1.2f * u, py - 2.0f * u, px + 1.2f * u, py + 2.0f * u);
                    g.DrawLine(patPen, px + 1.2f * u, py - 2.0f * u, px - 1.2f * u, py + 2.0f * u);
                }
                // Crossed white/pink kimono collar
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(2.2f, 2.5f * u), roundCap: true), cx + 5.8f * u, shY - 0.6f * u, cx - 1.2f * u, shY + 6.8f * u);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(2.2f, 2.5f * u), roundCap: true), cx - 5.8f * u, shY - 0.6f * u, cx + 2.2f * u, shY + 8.0f * u);
                // Red & white checkered obi + emerald green obijime cord
                var obiY = shY + 8.6f * u;
                var obiCell = 2.6f * u;
                g.FillRectangle(UiPaintCache.Brush(Color.White), cx - 10f * u, obiY, 20f * u, obiCell * 2.4f);
                for (int r2 = 0; r2 < 3; r2++)
                    for (int c2 = -4; c2 <= 3; c2++)
                        if (((r2 + c2) & 1) == 0)
                            g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(208, 36, 46)), cx + c2 * obiCell, obiY + r2 * obiCell, obiCell, obiCell);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(22, 163, 74)), cx - 10f * u, obiY + 2.3f * u, 20f * u, 1.35f * u);
                // Open dark brown-black outer haori flaps on left & right shoulders
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - r, shY - 1f * u), new PointF(cx - 7.0f * u, shY - 1f * u), new PointF(cx - 8.2f * u, shY + 18f * u), new PointF(cx - r, shY + 18f * u)]);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx + r, shY - 1f * u), new PointF(cx + 7.0f * u, shY - 1f * u), new PointF(cx + 8.2f * u, shY + 18f * u), new PointF(cx + r, shY + 18f * u)]);
                g.DrawLine(thinStroke, cx - 7.0f * u, shY - 0.5f * u, cx - 8.2f * u, shY + 18f * u);
                g.DrawLine(thinStroke, cx + 7.0f * u, shY - 0.5f * u, cx + 8.2f * u, shY + 18f * u);
                break;

            case AvatarOutfitStyle.NarutoShippudenJacket:
                // Iconic Shippuden black shoulders + vivid orange chest + crisp silver zipper + white shoulder seam!
                g.FillRectangle(UiPaintCache.Brush(trim), cx - r, shY - 1.0f * u, r * 2f, 6.2f * u);
                // Black outer sleeves curving down
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - r, shY + 4.5f * u), new PointF(cx - 10.6f * u, shY + 4.8f * u), new PointF(cx - 13.0f * u, shY + 18f * u), new PointF(cx - r, shY + 18f * u)]);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx + r, shY + 4.5f * u), new PointF(cx + 10.6f * u, shY + 4.8f * u), new PointF(cx + 13.0f * u, shY + 18f * u), new PointF(cx + r, shY + 18f * u)]);
                // Orange chest piping & silver zipper
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(248, 250, 252), MathF.Max(1.3f, 1.5f * u)), cx, shY + 1.0f * u, cx, shY + 18f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(254, 215, 170), MathF.Max(0.8f, 0.9f * u)), cx - 10.6f * u, shY + 5.2f * u, cx + 10.6f * u, shY + 5.2f * u);
                break;

            case AvatarOutfitStyle.FrierenMageCape:
                // Iconic Frieren striped turtleneck inner + crisp white symmetric short capelet + gold trim + crimson gem gold clasp!
                // Striped inner turtleneck peek at center neck/V-notch
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 4.2f * u, shY - 0.8f * u), new PointF(cx + 4.2f * u, shY - 0.8f * u), new PointF(cx + 2.6f * u, shY + 16f * u), new PointF(cx - 2.6f * u, shY + 16f * u)]);
                var stripePen = UiPaintCache.Pen(Color.FromArgb(42, 46, 58), MathF.Max(1.05f, 1.2f * u));
                for (int s = 0; s < 5; s++)
                    g.DrawLine(stripePen, cx - 4.2f * u, shY + (1.2f + s * 2.4f) * u, cx + 4.2f * u, shY + (1.2f + s * 2.4f) * u);
                // Symmetric white capelet flaps with rich gold embroidery borders
                PointF[] leftFlap = [new(cx - r, shY - 0.5f * u), new(cx - 4.2f * u, shY - 0.5f * u), new(cx - 1.2f * u, shY + 4.2f * u), new(cx - 3.6f * u, shY + 13.8f * u), new(cx - r, shY + 13.8f * u)];
                PointF[] rightFlap = [new(cx + r, shY - 0.5f * u), new(cx + 4.2f * u, shY - 0.5f * u), new(cx + 1.2f * u, shY + 4.2f * u), new(cx + 3.6f * u, shY + 13.8f * u), new(cx + r, shY + 13.8f * u)];
                g.FillPolygon(UiPaintCache.Brush(main), leftFlap);
                g.FillPolygon(UiPaintCache.Brush(main), rightFlap);
                var goldTrim = UiPaintCache.Pen(trim, MathF.Max(1.45f, 1.65f * u), roundCap: true);
                g.DrawLines(goldTrim, [new PointF(cx - 4.2f * u, shY - 0.2f * u), new PointF(cx - 1.4f * u, shY + 4.2f * u), new PointF(cx - 3.6f * u, shY + 13.2f * u), new PointF(cx - r * 0.92f, shY + 13.2f * u)]);
                g.DrawLines(goldTrim, [new PointF(cx + 4.2f * u, shY - 0.2f * u), new PointF(cx + 1.4f * u, shY + 4.2f * u), new PointF(cx + 3.6f * u, shY + 13.2f * u), new PointF(cx + r * 0.92f, shY + 13.2f * u)]);
                // Gold clasp + crimson gem brooch
                g.FillEllipse(UiPaintCache.Brush(trim), cx - 2.3f * u, shY + 2.4f * u, 4.6f * u, 3.6f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), cx - 1.2f * u, shY + 3.1f * u, 2.4f * u, 2.2f * u);
                break;

            case AvatarOutfitStyle.ZeroTwoRedUniform:
                // Iconic Zero Two crimson military jacket + white shoulder trim/epaulettes + double-breasted gold buttons + crisp black tie!
                // White front lapel/placket V-trim & shoulder epaulettes
                var zWhite = UiPaintCache.Pen(trim, MathF.Max(1.5f, 1.7f * u), roundCap: true);
                g.FillRectangle(UiPaintCache.Brush(trim), cx - 14.5f * u, shY + 0.2f * u, 5.2f * u, 2.2f * u);
                g.FillRectangle(UiPaintCache.Brush(trim), cx + 9.3f * u, shY + 0.2f * u, 5.2f * u, 2.2f * u);
                g.DrawLines(zWhite, [new PointF(cx - 6.6f * u, shY + 0.4f * u), new PointF(cx - 5.2f * u, shY + 14.5f * u)]);
                g.DrawLines(zWhite, [new PointF(cx + 6.6f * u, shY + 0.4f * u), new PointF(cx + 5.2f * u, shY + 14.5f * u)]);
                // Crisp black necktie
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(22, 24, 32)), [new PointF(cx - 1.5f * u, shY + 1.0f * u), new PointF(cx + 1.5f * u, shY + 1.0f * u), new PointF(cx + 2.2f * u, shY + 10.0f * u), new PointF(cx, shY + 12.6f * u), new PointF(cx - 2.2f * u, shY + 10.0f * u)]);
                // Double-breasted gold buttons
                for (int bi = 0; bi < 2; bi++)
                {
                    var by = shY + (5.0f + bi * 4.4f) * u;
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(250, 204, 21)), cx - 5.2f * u, by, 2.1f * u, 2.1f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(250, 204, 21)), cx + 3.1f * u, by, 2.1f * u, 2.1f * u);
                }
                break;

            case AvatarOutfitStyle.NezhaLotusArmor:
                // Iconic Nezha crimson lotus vest with bare shoulder arms + ornate gold trim + stylized lotus petal chest!
                // Bare shoulders on far sides for sleeveless lotus vest silhouette
                g.FillEllipse(UiPaintCache.Brush(skin), cx - 18.5f * u, shY + 1.8f * u, 7.6f * u, 13f * u);
                g.FillEllipse(UiPaintCache.Brush(skin), cx + 10.9f * u, shY + 1.8f * u, 7.6f * u, 13f * u);
                var nzGold = UiPaintCache.Pen(trim, MathF.Max(1.45f, 1.65f * u), roundCap: true);
                g.DrawArc(nzGold, cx - 14.5f * u, shY + 0.8f * u, 6.2f * u, 14f * u, -68f, 145f);
                g.DrawArc(nzGold, cx + 8.3f * u, shY + 0.8f * u, 6.2f * u, 14f * u, 103f, 145f);
                // Gold stylized lotus petals across chest
                g.DrawArc(nzGold, cx - 6.8f * u, shY + 3.6f * u, 13.6f * u, 7.2f * u, 10f, 160f);
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx, shY + 4.8f * u), new PointF(cx + 2.2f * u, shY + 9.2f * u), new PointF(cx, shY + 11.4f * u), new PointF(cx - 2.2f * u, shY + 9.2f * u)]);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(250, 204, 21)), cx - 10.5f * u, shY + 11.8f * u, 21f * u, 2.2f * u);
                break;
        }
    }

    private static void DrawExtendedOutfitCollarOverlay(Graphics g, float cx, float headCy, float hr, float r, float u, float shY,
        AvatarOutfitStyle outfit, Color main, Color trim, Color skin, Color ink, float ol)
    {
        var stroke = UiPaintCache.Pen(Color.FromArgb(190, ink), MathF.Max(0.9f, 1.0f * u * ol));
        switch (outfit)
        {
            case AvatarOutfitStyle.DemonSlayerCheckHaori:
            case AvatarOutfitStyle.DemonSlayerFlameHaori:
            case AvatarOutfitStyle.DemonSlayerButterflyHaori:
            case AvatarOutfitStyle.DemonSlayerSplitHaori:
                var dc = new RectangleF(cx - 5.2f * u, shY - 2.4f * u, 10.4f * u, 4.0f * u);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(24, 28, 36)), dc);
                g.DrawRectangle(stroke, dc.X, dc.Y, dc.Width, dc.Height);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.0f, 1.15f * u)), dc.Left + 0.8f * u, dc.Top + 0.8f * u, dc.Right - 0.8f * u, dc.Top + 0.8f * u);
                break;

            case AvatarOutfitStyle.JujutsuGoldButton:
            case AvatarOutfitStyle.DkGakuranCollar:
                var jc = new RectangleF(cx - 6.8f * u, shY - 3.0f * u, 13.6f * u, 5.4f * u);
                g.FillRectangle(UiPaintCache.Brush(SwitcherPalette.BlendColor(main, Color.Black, 0.16)), jc);
                g.DrawRectangle(stroke, jc.X, jc.Y, jc.Width, jc.Height);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx - 0.3f * u, shY - 1.4f * u, 2.6f * u, 2.6f * u);
                break;

            case AvatarOutfitStyle.AkatsukiRedCloud:
                // Iconic Akatsuki tall flared black collar with vivid crimson inner lining!
                PointF[] akOuter = [new(cx - 9.8f * u, shY - 4.0f * u), new(cx + 9.8f * u, shY - 4.0f * u), new(cx + 8.4f * u, shY + 3.8f * u), new(cx - 8.4f * u, shY + 3.8f * u)];
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(18, 20, 26)), akOuter);
                // Red inner lining peeking at top rim
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.8f, 2.0f * u)), cx - 9.4f * u, shY - 3.6f * u, cx + 9.4f * u, shY - 3.6f * u);
                g.DrawPolygon(stroke, akOuter);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(203, 213, 225), MathF.Max(1.0f, 1.1f * u)), cx, shY - 3.4f * u, cx, shY + 3.8f * u);
                break;

            case AvatarOutfitStyle.SurveyCorpsCloak:
                // Cloak shoulder hood rim + silver clasp at collar
                g.DrawArc(UiPaintCache.Pen(SwitcherPalette.BlendColor(main, Color.Black, 0.18), MathF.Max(2.2f, 2.6f * u), roundCap: true), cx - 10.5f * u, shY - 2.6f * u, 21.0f * u, 6.2f * u, 12f, 156f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(226, 232, 240)), cx - 1.5f * u, shY + 0.6f * u, 3.0f * u, 3.0f * u);
                g.DrawEllipse(stroke, cx - 1.5f * u, shY + 0.6f * u, 3.0f * u, 3.0f * u);
                break;

            case AvatarOutfitStyle.NarutoShippudenJacket:
                // Tall flared Naruto black stand collar with white lining & orange top rim
                PointF[] nc = [new(cx - 8.2f * u, shY - 3.4f * u), new(cx + 8.2f * u, shY - 3.4f * u), new(cx + 7.2f * u, shY + 2.4f * u), new(cx - 7.2f * u, shY + 2.4f * u)];
                g.FillPolygon(UiPaintCache.Brush(trim), nc);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.3f, 1.45f * u)), cx - 7.6f * u, shY - 2.8f * u, cx + 7.6f * u, shY - 2.8f * u);
                g.DrawPolygon(stroke, nc);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(248, 250, 252), MathF.Max(1.2f, 1.35f * u)), cx, shY - 2.8f * u, cx, shY + 2.4f * u);
                break;

            case AvatarOutfitStyle.ZeroTwoRedUniform:
                // Crisp white stand collar above red military jacket
                var zc = new RectangleF(cx - 6.2f * u, shY - 2.4f * u, 12.4f * u, 4.0f * u);
                g.FillRectangle(UiPaintCache.Brush(trim), zc);
                g.DrawRectangle(stroke, zc.X, zc.Y, zc.Width, zc.Height);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(22, 24, 32)), cx - 1.3f * u, shY - 0.2f * u, 2.6f * u, 2.2f * u);
                break;

            case AvatarOutfitStyle.NezhaLotusArmor:
                // Iconic metallic golden Universe Ring (乾坤圈) resting around Nezha's neck!
                var ringRect = new RectangleF(cx - 7.4f * u, shY - 2.4f * u, 14.8f * u, 6.2f * u);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(161, 98, 7), MathF.Max(3.0f, 3.4f * u), roundCap: true), ringRect, 4f, 172f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(250, 204, 21), MathF.Max(2.0f, 2.3f * u), roundCap: true), ringRect, 6f, 168f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(254, 249, 195), MathF.Max(0.8f, 0.9f * u), roundCap: true), ringRect, 22f, 52f);
                break;

            case AvatarOutfitStyle.CyberTechZipper:
            case AvatarOutfitStyle.SpacesuitRingCollar:
            case AvatarOutfitStyle.RacerStandSuit:
            case AvatarOutfitStyle.OutdoorShellZipper:
                g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(2.2f, 2.5f * u), roundCap: true), cx - 8.8f * u, shY - 3.2f * u, 17.6f * u, 8.2f * u, 8f, 164f);
                break;
        }
    }

    private static void DrawAkatsukiCloud(Graphics g, float cx, float cy, float sz, Color red)
    {
        using var cp = new GraphicsPath();
        cp.AddEllipse(cx - sz * 1.15f, cy - sz * 0.42f, sz * 1.15f, sz * 0.92f);
        cp.AddEllipse(cx - sz * 0.55f, cy - sz * 0.78f, sz * 1.18f, sz * 1.12f);
        cp.AddEllipse(cx + sz * 0.12f, cy - sz * 0.46f, sz * 1.05f, sz * 0.94f);
        // Clean outer white outline + vivid crimson core
        g.DrawPath(UiPaintCache.Pen(Color.White, MathF.Max(1.3f, sz * 0.42f)), cp);
        g.FillPath(UiPaintCache.Brush(red), cp);
    }

    // ==================== Extended Back Props (+56) ====================

    private static void DrawExtendedBackProp(Graphics g, float cx, float cy, float r, float u, AvatarBackPropStyle prop, Color col, float hoverT)
    {
        var p = UiPaintCache.Pen(Color.FromArgb(205, col), MathF.Max(1.4f, 1.6f * u), roundCap: true);
        var br = UiPaintCache.Brush(col);
        var hi = SwitcherPalette.BlendColor(col, Color.White, 0.55);

        switch (prop)
        {
            case AvatarBackPropStyle.ZangetsuGiantBlade:
                var stz = g.Save();
                g.TranslateTransform(cx + r * 0.65f, cy - r * 0.52f);
                g.RotateTransform(38f + hoverT * 3f);
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(24, 28, 36)), [new PointF(-3.5f * u, -16f * u), new PointF(4.2f * u, -10f * u), new PointF(3.5f * u, 2f * u), new PointF(-3.5f * u, 2f * u)]);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.2f, 1.3f * u)), 3.6f * u, -10f * u, 3.0f * u, 2f * u);
                g.Restore(stz);
                break;

            case AvatarBackPropStyle.ThunderBreathingRing:
            case AvatarBackPropStyle.ElectricSparksArc:
                var tp = UiPaintCache.Pen(Color.FromArgb(250, 204, 21), MathF.Max(1.6f, 1.8f * u), roundCap: true);
                var gp = UiPaintCache.Pen(Color.FromArgb(85, col), MathF.Max(3.6f, 4.0f * u), roundCap: true);
                for (int i = 0; i < 4; i++)
                {
                    var a = (i * 90f + 35f) * MathF.PI / 180f;
                    var sx = cx + MathF.Cos(a) * r * 0.92f;
                    var sy = cy + MathF.Sin(a) * r * 0.92f;
                    PointF[] bolt = [new(sx, sy), new(sx + MathF.Cos(a + 0.3f) * 6f * u, sy + MathF.Sin(a + 0.3f) * 6f * u), new(sx + MathF.Cos(a - 0.1f) * 10f * u, sy + MathF.Sin(a - 0.1f) * 10f * u)];
                    g.DrawLines(gp, bolt); g.DrawLines(tp, bolt);
                }
                break;

            case AvatarBackPropStyle.WaterBreathingWaves:
                var wp = UiPaintCache.Pen(Color.FromArgb(215, 56, 189, 248), MathF.Max(2.6f, 3.0f * u), roundCap: true);
                g.DrawArc(wp, cx - r * 1.18f, cy - r * 1.18f, r * 2.36f, r * 2.36f, 130f, 130f);
                g.DrawArc(UiPaintCache.Pen(Color.White, MathF.Max(1.4f, 1.6f * u), DashStyle.Dot), cx - r * 1.22f, cy - r * 1.22f, r * 2.44f, r * 2.44f, 140f, 110f);
                g.DrawArc(wp, cx - r * 1.16f, cy - r * 1.16f, r * 2.32f, r * 2.32f, -45f, 110f);
                break;

            case AvatarBackPropStyle.FlameDragonAura:
            case AvatarBackPropStyle.PhoenixFireWings:
                for (int i = 0; i < 8; i++)
                {
                    var a = (i * 45f - 180f) * MathF.PI / 180f;
                    var bx = cx + MathF.Cos(a) * r * 0.92f;
                    var by = cy + MathF.Sin(a) * r * 0.92f;
                    var tx = cx + MathF.Cos(a) * r * (1.28f + hoverT * 0.08f);
                    var ty = cy + MathF.Sin(a) * r * (1.28f + hoverT * 0.08f);
                    g.FillPolygon(UiPaintCache.Brush(i % 2 == 0 ? Color.FromArgb(190, 239, 68, 68) : Color.FromArgb(215, 250, 204, 21)), [new PointF(bx - 3.5f * u, by), new PointF(tx, ty), new PointF(bx + 3.5f * u, by)]);
                }
                break;

            case AvatarBackPropStyle.FlowerBreathingSwirl:
            case AvatarBackPropStyle.RoseThornWreath:
                for (int i = 0; i < 6; i++)
                {
                    var a = (i * 60f - 30f) * MathF.PI / 180f;
                    DrawFlower(g, cx + MathF.Cos(a) * r * 1.08f, cy + MathF.Sin(a) * r * 1.08f, 4.2f * u, 5, col, Color.White);
                }
                break;

            case AvatarBackPropStyle.SusanooRibWings:
                var sp = UiPaintCache.Pen(Color.FromArgb(210, col), MathF.Max(2.2f, 2.6f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    for (int i = 0; i < 3; i++)
                        g.DrawArc(sp, cx + (s < 0 ? -r * 1.32f : r * 0.45f), cy - r * (0.70f - i * 0.38f), r * 0.88f, r * 0.62f, s < 0 ? 110f : -50f, 120f);
                break;

            case AvatarBackPropStyle.NineTailsChakra:
            case AvatarBackPropStyle.WhiteNineFoxTails:
                var tailCol = prop == AvatarBackPropStyle.WhiteNineFoxTails ? Color.White : Color.FromArgb(220, 249, 115, 22);
                var tipCol = prop == AvatarBackPropStyle.WhiteNineFoxTails ? col : Color.FromArgb(254, 240, 138);
                for (int i = -2; i <= 2; i++)
                {
                    var a = (-90f + i * 44f) * MathF.PI / 180f;
                    var px = cx + MathF.Cos(a) * r * 1.12f;
                    var py = cy + MathF.Sin(a) * r * 1.12f;
                    g.FillEllipse(UiPaintCache.Brush(tailCol), px - 5.2f * u, py - 5.2f * u, 10.4f * u, 10.4f * u);
                    g.FillEllipse(UiPaintCache.Brush(tipCol), px - 2.6f * u, py - 2.6f * u, 5.2f * u, 5.2f * u);
                }
                break;

            case AvatarBackPropStyle.TruthSeekerOrbs:
                for (int i = 0; i < 6; i++)
                {
                    var a = (-165f + i * 30f) * MathF.PI / 180f;
                    var ox = cx + MathF.Cos(a) * r * 1.16f;
                    var oy = cy + MathF.Sin(a) * r * 1.16f;
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(20, 22, 30)), ox - 3.2f * u, oy - 3.2f * u, 6.4f * u, 6.4f * u);
                    g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(145, col), 1f), ox - 3.2f * u, oy - 3.2f * u, 6.4f * u, 6.4f * u);
                }
                break;

            case AvatarBackPropStyle.HollowPurpleOrbs:
                // Gojo Blue (Ao) left + Red (Aka) right + Purple resonance!
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(95, 56, 189, 248)), cx - r * 1.18f - 5f * u, cy - r * 0.40f - 5f * u, 10f * u, 10f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(56, 189, 248)), cx - r * 1.18f - 2.8f * u, cy - r * 0.40f - 2.8f * u, 5.6f * u, 5.6f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(95, 239, 68, 68)), cx + r * 1.18f - 5f * u, cy - r * 0.40f - 5f * u, 10f * u, 10f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(239, 68, 68)), cx + r * 1.18f - 2.8f * u, cy - r * 0.40f - 2.8f * u, 5.6f * u, 5.6f * u);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(120, 168, 85, 247), MathF.Max(1.2f, 1.4f * u)), cx - r * 1.16f, cy - r * 1.16f, r * 2.32f, r * 2.32f);
                break;

            case AvatarBackPropStyle.SukunaCrimsonSlashes:
                var slp = UiPaintCache.Pen(Color.FromArgb(220, 220, 38, 38), MathF.Max(1.8f, 2.0f * u), roundCap: true);
                g.DrawLine(slp, cx - r * 1.24f, cy - r * 0.80f, cx + r * 1.18f, cy + r * 0.65f);
                g.DrawLine(slp, cx + r * 1.24f, cy - r * 0.72f, cx - r * 1.18f, cy + r * 0.75f);
                g.DrawLine(slp, cx - r * 1.22f, cy + r * 0.12f, cx + r * 1.22f, cy - r * 0.16f);
                break;

            case AvatarBackPropStyle.GearFiveWhiteClouds:
                var gBr = UiPaintCache.Brush(Color.FromArgb(235, Color.White));
                var gPen = UiPaintCache.Pen(Color.FromArgb(145, 148, 163, 184), 1f);
                for (int i = 0; i < 6; i++)
                {
                    var a = (-165f + i * 32f) * MathF.PI / 180f;
                    var cx2 = cx + MathF.Cos(a) * r * 1.08f;
                    var cy2 = cy + MathF.Sin(a) * r * 1.04f;
                    g.FillEllipse(gBr, cx2 - 5.2f * u, cy2 - 4.2f * u, 10.4f * u, 8.4f * u);
                    g.DrawEllipse(gPen, cx2 - 5.2f * u, cy2 - 4.2f * u, 10.4f * u, 8.4f * u);
                }
                break;

            case AvatarBackPropStyle.OdmTwinBlades:
            case AvatarBackPropStyle.DualLightsabers:
                var cLeft = prop == AvatarBackPropStyle.DualLightsabers ? Color.FromArgb(56, 189, 248) : Color.FromArgb(203, 213, 225);
                var cRight = prop == AvatarBackPropStyle.DualLightsabers ? Color.FromArgb(239, 68, 68) : Color.FromArgb(203, 213, 225);
                g.DrawLine(UiPaintCache.Pen(cLeft, MathF.Max(2.6f, 3.0f * u), roundCap: true), cx - r * 1.16f, cy - r * 0.96f, cx + r * 0.85f, cy + r * 0.85f);
                g.DrawLine(UiPaintCache.Pen(cRight, MathF.Max(2.6f, 3.0f * u), roundCap: true), cx + r * 1.16f, cy - r * 0.96f, cx - r * 0.85f, cy + r * 0.85f);
                break;

            case AvatarBackPropStyle.MagicalGirlWand:
            case AvatarBackPropStyle.FrierenCrescentStaff:
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(217, 165, 58), MathF.Max(2.0f, 2.2f * u), roundCap: true), cx + r * 0.95f, cy - r * 0.88f, cx - r * 0.72f, cy + r * 0.96f);
                if (prop == AvatarBackPropStyle.FrierenCrescentStaff)
                {
                    g.DrawArc(UiPaintCache.Pen(Color.FromArgb(234, 179, 8), MathF.Max(2.2f, 2.5f * u), roundCap: true), cx + r * 0.72f, cy - r * 1.12f, 11f * u, 11f * u, -40f, 250f);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), cx + r * 0.84f, cy - r * 0.96f, 4.8f * u, 4.8f * u);
                }
                else
                {
                    DrawFourStar(g, cx + r * 0.96f, cy - r * 0.90f, 6.2f * u, Color.FromArgb(244, 114, 182));
                }
                break;

            case AvatarBackPropStyle.FlyingSwordArray:
                for (int i = -2; i <= 2; i++)
                {
                    var a = (-90f + i * 32f) * MathF.PI / 180f;
                    var x1 = cx + MathF.Cos(a) * r * 0.92f;
                    var y1 = cy + MathF.Sin(a) * r * 0.92f;
                    var x2 = cx + MathF.Cos(a) * r * 1.32f;
                    var y2 = cy + MathF.Sin(a) * r * 1.32f;
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(200, col), MathF.Max(2.0f, 2.2f * u), roundCap: true), x1, y1, x2, y2);
                }
                break;

            case AvatarBackPropStyle.TaijiBaguaHalo:
            case AvatarBackPropStyle.ZodiacAstroRing:
            case AvatarBackPropStyle.SolarSunburstHalo:
                g.DrawEllipse(p, cx - r * 1.18f, cy - r * 1.18f, r * 2.36f, r * 2.36f);
                for (int i = 0; i < 8; i++)
                {
                    var a = i * 45f * MathF.PI / 180f;
                    g.DrawLine(p, cx + MathF.Cos(a) * r * 1.06f, cy + MathF.Sin(a) * r * 1.06f, cx + MathF.Cos(a) * r * 1.28f, cy + MathF.Sin(a) * r * 1.28f);
                }
                break;

            case AvatarBackPropStyle.DunhuangSilkRibbons:
            case AvatarBackPropStyle.NezhaSilkFireWheels:
            case AvatarBackPropStyle.PastelRibbons:
                var rp = UiPaintCache.Pen(Color.FromArgb(215, col), MathF.Max(2.6f, 3.0f * u), roundCap: true);
                g.DrawBezier(rp, new PointF(cx - r * 1.24f, cy + r * 0.55f), new PointF(cx - r * 1.28f, cy - r * 0.95f), new PointF(cx + r * 1.28f, cy - r * 0.95f), new PointF(cx + r * 1.24f, cy + r * 0.55f));
                if (prop == AvatarBackPropStyle.NezhaSilkFireWheels)
                {
                    foreach (var s in new[] { -1f, 1f })
                        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(234, 179, 8), MathF.Max(2.0f, 2.2f * u)), cx + s * r * 0.92f - 4.5f * u, cy + r * 0.56f - 4.5f * u, 9f * u, 9f * u);
                }
                break;

            case AvatarBackPropStyle.GreenLotusHalo:
                for (int i = 0; i < 8; i++)
                {
                    var a = (i * 45f - 90f) * MathF.PI / 180f;
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(165, col)), cx + MathF.Cos(a) * r * 1.05f - 4.5f * u, cy + MathF.Sin(a) * r * 1.05f - 4.5f * u, 9f * u, 9f * u);
                }
                break;

            case AvatarBackPropStyle.VocaloidEqBars:
                for (int i = -3; i <= 3; i++)
                {
                    var bh = (4f + MathF.Abs(((i * 3 + 7) % 5)) * 2.2f + hoverT * 2f) * u;
                    var sideX = i < 0 ? cx - r * 1.15f + i * 2.2f * u : cx + r * 1.05f + i * 2.2f * u;
                    g.FillRectangle(br, sideX, cy - bh / 2f, 2.2f * u, bh);
                }
                break;

            case AvatarBackPropStyle.AnyaFloatingPeanuts:
                foreach (var (dx, dy) in new[] { (-1.08f, -0.45f), (1.08f, -0.35f), (0.98f, 0.45f) })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 200, 128)), cx + dx * r - 3.6f * u, cy + dy * r - 2.2f * u, 5.2f * u, 4.4f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 200, 128)), cx + dx * r - 0.6f * u, cy + dy * r - 2.2f * u, 5.2f * u, 4.4f * u);
                }
                break;

            case AvatarBackPropStyle.MechaFinFunnels:
            case AvatarBackPropStyle.MechaSteelWings:
                foreach (var s in new[] { -1f, 1f })
                    for (int i = 0; i < 3; i++)
                        g.FillPolygon(UiPaintCache.Brush(i == 1 ? col : Color.FromArgb(203, 213, 225)), [
                            new PointF(cx + s * r * 0.90f, cy - r * (0.48f - i * 0.30f)),
                            new PointF(cx + s * r * 1.32f, cy - r * (0.72f - i * 0.32f)),
                            new PointF(cx + s * r * 1.28f, cy - r * (0.48f - i * 0.32f)),
                            new PointF(cx + s * r * 0.92f, cy - r * (0.28f - i * 0.30f))
                        ]);
                break;

            case AvatarBackPropStyle.ReaperGiantScythe:
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(51, 65, 85), MathF.Max(2.2f, 2.4f * u), roundCap: true), cx - r * 0.85f, cy + r * 0.95f, cx + r * 0.85f, cy - r * 0.95f);
                g.DrawArc(UiPaintCache.Pen(col, MathF.Max(3.6f, 4.2f * u), roundCap: true), cx + r * 0.15f, cy - r * 1.18f, r * 1.05f, r * 0.82f, 200f, 120f);
                break;

            case AvatarBackPropStyle.RadiantLightBow:
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(225, col), MathF.Max(2.2f, 2.6f * u), roundCap: true), cx - r * 1.24f, cy - r * 1.05f, r * 0.95f, r * 2.10f, 95f, 170f);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.0f, 1.1f * u)), cx - r * 0.78f, cy - r * 1.00f, cx - r * 0.78f, cy + r * 1.00f);
                break;

            case AvatarBackPropStyle.FloatingGrimoire:
                var bk = Rectangle.Round(new RectangleF(cx + r * 0.84f, cy - r * 0.56f, 10f * u, 13f * u));
                UiPaintCache.DrawRounded(g, bk, col, Color.Gold, 2, 1.4f);
                DrawFourStar(g, bk.Left + bk.Width / 2f, bk.Top + bk.Height / 2f, 3.0f * u, Color.Gold);
                break;

            case AvatarBackPropStyle.IceCrystalWings:
            case AvatarBackPropStyle.ButterflyFairyWings:
                DrawWingPair(g, cx, cy, r, u, Color.FromArgb(185, col), hi, demon: false, hoverT);
                break;

            case AvatarBackPropStyle.FluffyCatTail:
            case AvatarBackPropStyle.DemonHeartTail:
                g.DrawBezier(UiPaintCache.Pen(col, MathF.Max(3.0f, 3.4f * u), roundCap: true), new PointF(cx + r * 0.65f, cy + r * 0.70f), new PointF(cx + r * 1.28f, cy + r * 0.55f), new PointF(cx + r * 1.26f, cy - r * 0.10f), new PointF(cx + r * 1.04f, cy - r * 0.35f));
                if (prop == AvatarBackPropStyle.DemonHeartTail) DrawTinyHeart(g, cx + r * 1.04f, cy - r * 0.38f, 3.8f * u, col);
                break;

            case AvatarBackPropStyle.CuteBunnyTailBow:
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx + r * 0.78f, cy + r * 0.38f, 9.5f * u, 9.5f * u);
                DrawMiniRibbonBow(g, cx + r * 0.92f, cy + r * 0.36f, 4.4f * u, col, Color.White);
                break;

            case AvatarBackPropStyle.WinterSnowflakes:
                foreach (var (dx, dy) in new[] { (-1.06f, -0.52f), (1.06f, -0.54f), (-0.98f, 0.44f), (0.98f, 0.42f) })
                    DrawSnowflake(g, cx + dx * r, cy + dy * r, 4.0f * u, col);
                break;

            case AvatarBackPropStyle.AutumnMapleLeaves:
                foreach (var (dx, dy) in new[] { (-1.04f, -0.50f), (1.06f, -0.42f), (-0.95f, 0.44f), (0.98f, 0.46f) })
                    DrawFourStar(g, cx + dx * r, cy + dy * r, 4.5f * u, Color.FromArgb(220, 234, 88, 12));
                break;

            case AvatarBackPropStyle.SummerFireflies:
                foreach (var (dx, dy) in new[] { (-1.08f, -0.50f), (1.08f, -0.45f), (-0.96f, 0.36f), (1.02f, 0.42f), (0.0f, -1.16f) })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(85, 250, 204, 21)), cx + dx * r - 4f * u, cy + dy * r - 4f * u, 8f * u, 8f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(254, 240, 138)), cx + dx * r - 1.6f * u, cy + dy * r - 1.6f * u, 3.2f * u, 3.2f * u);
                }
                break;

            case AvatarBackPropStyle.RainbowBubbles:
            case AvatarBackPropStyle.FloatingHeartBubbles:
                foreach (var (dx, dy, sz) in new[] { (-1.06f, -0.46f, 4.6f), (1.06f, -0.52f, 5.2f), (0.98f, 0.40f, 3.8f), (-0.98f, 0.44f, 3.6f) })
                {
                    if (prop == AvatarBackPropStyle.FloatingHeartBubbles) DrawTinyHeart(g, cx + dx * r, cy + dy * r, sz * u, Color.FromArgb(205, col));
                    else
                    {
                        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(90, col)), cx + dx * r - sz * u, cy + dy * r - sz * u, sz * 2f * u, sz * 2f * u);
                        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(190, hi), 1f), cx + dx * r - sz * u, cy + dy * r - sz * u, sz * 2f * u, sz * 2f * u);
                    }
                }
                break;

            case AvatarBackPropStyle.PastelRainbowArch:
                Color[] arc = [Color.FromArgb(244, 114, 182), Color.FromArgb(250, 204, 21), Color.FromArgb(56, 189, 248)];
                for (int i = 0; i < 3; i++)
                    g.DrawArc(UiPaintCache.Pen(arc[i], MathF.Max(2.2f, 2.6f * u), roundCap: true), cx - r * (1.24f - i * 0.08f), cy - r * (1.24f - i * 0.08f), r * 2f * (1.24f - i * 0.08f), r * 2f * (1.24f - i * 0.08f), 195f, 150f);
                break;

            case AvatarBackPropStyle.CrescentNightSky:
                DrawCrescent(g, cx - r * 0.96f, cy - r * 0.64f, 6.2f * u, Color.FromArgb(254, 240, 138), Color.FromArgb(30, 41, 59));
                DrawFourStar(g, cx + r * 0.98f, cy - r * 0.60f, 4.4f * u, Color.FromArgb(254, 240, 138));
                DrawFourStar(g, cx + r * 0.96f, cy + r * 0.42f, 3.0f * u, Color.White);
                break;

            case AvatarBackPropStyle.Pixel8BitParticles:
                foreach (var (dx, dy) in new[] { (-1.08f, -0.54f), (1.06f, -0.48f), (-1.02f, 0.40f), (1.02f, 0.46f) })
                    g.FillRectangle(br, cx + dx * r - 2.2f * u, cy + dy * r - 2.2f * u, 4.4f * u, 4.4f * u);
                break;

            case AvatarBackPropStyle.BlackHoleVortex:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(190, 168, 85, 247), MathF.Max(2.2f, 2.5f * u)), cx - r * 1.24f, cy - r * 0.42f, r * 2.48f, r * 0.84f);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, 56, 189, 248), MathF.Max(1.4f, 1.6f * u)), cx - r * 1.18f, cy - r * 1.18f, r * 2.36f, r * 2.36f);
                break;

            case AvatarBackPropStyle.PaperPlanesClouds:
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx + r * 0.82f, cy - r * 0.56f), new PointF(cx + r * 1.26f, cy - r * 0.86f), new PointF(cx + r * 1.06f, cy - r * 0.36f)]);
                g.DrawPolygon(UiPaintCache.Pen(col, 1f), [new PointF(cx + r * 0.82f, cy - r * 0.56f), new PointF(cx + r * 1.26f, cy - r * 0.86f), new PointF(cx + r * 1.06f, cy - r * 0.36f)]);
                break;

            case AvatarBackPropStyle.FloatingGhostBuddy:
            case AvatarBackPropStyle.FloatingCatBuddy:
            case AvatarBackPropStyle.FloatingShibaBuddy:
            case AvatarBackPropStyle.FloatingPuffBuddy:
                var petX = cx + r * 0.96f;
                var petY = cy - r * 0.56f - hoverT * 1.5f * u;
                var bCol = prop switch
                {
                    AvatarBackPropStyle.FloatingGhostBuddy => Color.White,
                    AvatarBackPropStyle.FloatingShibaBuddy => Color.FromArgb(245, 184, 92),
                    AvatarBackPropStyle.FloatingPuffBuddy => Color.FromArgb(251, 182, 206),
                    _ => col
                };
                g.FillEllipse(UiPaintCache.Brush(bCol), petX - 5.5f * u, petY - 5.5f * u, 11f * u, 10.5f * u);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, 38, 42, 56), 1f), petX - 5.5f * u, petY - 5.5f * u, 11f * u, 10.5f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(38, 42, 56)), petX - 2.4f * u, petY - 1.2f * u, 1.6f * u, 1.6f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(38, 42, 56)), petX + 0.8f * u, petY - 1.2f * u, 1.6f * u, 1.6f * u);
                break;

            case AvatarBackPropStyle.NeonBoltFrame:
                var nf = UiPaintCache.Pen(Color.FromArgb(215, col), MathF.Max(1.8f, 2.0f * u));
                g.DrawRectangle(nf, cx - r * 1.14f, cy - r * 1.14f, r * 2.28f, r * 2.28f);
                DrawFourStar(g, cx + r * 1.14f, cy - r * 1.14f, 4.5f * u, hi);
                break;

            case AvatarBackPropStyle.RetroFilmStrip:
                g.DrawRectangle(UiPaintCache.Pen(Color.FromArgb(190, 30, 41, 59), MathF.Max(2.2f, 2.4f * u)), cx - r * 1.18f, cy - r * 0.96f, r * 2.36f, r * 1.92f);
                break;

            case AvatarBackPropStyle.BambooInkMist:
                var bp = UiPaintCache.Pen(Color.FromArgb(190, 22, 163, 74), MathF.Max(2.0f, 2.2f * u), roundCap: true);
                g.DrawLine(bp, cx - r * 1.12f, cy + r * 0.85f, cx - r * 0.98f, cy - r * 0.92f);
                g.DrawLine(bp, cx + r * 1.08f, cy + r * 0.85f, cx + r * 1.02f, cy - r * 0.88f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(190, 34, 197, 94)), cx - r * 1.18f, cy - r * 0.65f, 6.2f * u, 2.6f * u);
                break;
        }
    }

    // ==================== Extended Outer Ring Styles (+20) ====================

    private static void DrawExtendedRingDecor(Graphics g, RectangleF orbRect, RectangleF ringRect, float r, float u, float strokeW,
        AvatarRingStyle style, Color ringColor, SwitcherPalette palette, float hoverT)
    {
        var cx = orbRect.X + r;
        var cy = orbRect.Y + r;
        var hi = SwitcherPalette.BlendColor(ringColor, Color.White, 0.55);

        switch (style)
        {
            case AvatarRingStyle.SakuraWreathRing:
                for (int i = 0; i < 6; i++)
                {
                    var a = (i * 60f - 90f) * MathF.PI / 180f;
                    DrawFlower(g, cx + MathF.Cos(a) * (r - 1.2f * u), cy + MathF.Sin(a) * (r - 1.2f * u), 2.8f * u, 5, Color.FromArgb(249, 168, 212), Color.White);
                }
                break;
            case AvatarRingStyle.LightningJaggedRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(120, Color.Yellow), strokeW * 1.4f, DashStyle.DashDot), ringRect);
                DrawFourStar(g, cx, orbRect.Y + 1.5f * u, 3.6f * u, Color.Yellow);
                break;
            case AvatarRingStyle.FlameBlazeRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(95, 249, 115, 22), strokeW + 3.2f), ringRect);
                break;
            case AvatarRingStyle.IcePrismRing:
                for (int i = 0; i < 4; i++)
                {
                    var a = (i * 90f - 90f) * MathF.PI / 180f;
                    DrawSnowflake(g, cx + MathF.Cos(a) * (r - 1.2f * u), cy + MathF.Sin(a) * (r - 1.2f * u), 2.8f * u, Color.White);
                }
                break;
            case AvatarRingStyle.DualOrbitPlanets:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(120, hi), MathF.Max(0.9f, 1f * u)), RectangleF.Inflate(ringRect, -strokeW * 0.9f, -strokeW * 0.9f));
                g.FillEllipse(UiPaintCache.Brush(hi), cx + r * 0.82f, cy - r * 0.55f, 4.4f * u, 4.4f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx - r * 0.96f, cy + r * 0.35f, 3.2f * u, 3.2f * u);
                break;
            case AvatarRingStyle.BaguaGuofengRing:
            case AvatarRingStyle.PorcelainCloudRing:
            case AvatarRingStyle.RunicArcaneRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(145, ringColor), MathF.Max(1.0f, 1.1f * u), DashStyle.Dash), RectangleF.Inflate(ringRect, -strokeW * 0.85f, -strokeW * 0.85f));
                break;
            case AvatarRingStyle.CyberPixelDashRing:
            case AvatarRingStyle.RadarScanRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(170, hi), MathF.Max(1.2f, 1.3f * u), DashStyle.Dot), ringRect);
                break;
            case AvatarRingStyle.SweetBowRing:
                DrawMiniRibbonBow(g, cx, orbRect.Y + 1.4f * u, 4.8f * u, ringColor, Color.White);
                break;
            case AvatarRingStyle.GothicThornRing:
                for (int i = 0; i < 8; i++)
                {
                    var a = i * 45f * MathF.PI / 180f;
                    g.DrawLine(UiPaintCache.Pen(ringColor, MathF.Max(1.3f, 1.5f * u)), cx + MathF.Cos(a) * (r - 1f * u), cy + MathF.Sin(a) * (r - 1f * u), cx + MathF.Cos(a) * (r + 2.6f * u), cy + MathF.Sin(a) * (r + 2.6f * u));
                }
                break;
            case AvatarRingStyle.CandyStripeRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.White, strokeW * 0.55f, DashStyle.Dash), ringRect);
                break;
            case AvatarRingStyle.HeartbeatPulseRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(90, ringColor), strokeW * 1.9f), ringRect);
                break;
            case AvatarRingStyle.GoldLaurelRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(234, 179, 8), MathF.Max(1.3f, 1.5f * u), DashStyle.Dot), RectangleF.Inflate(ringRect, 1.5f * u, 1.5f * u));
                break;
            case AvatarRingStyle.PearlBeadsRing:
                for (int i = 0; i < 16; i++)
                {
                    var a = i * 22.5f * MathF.PI / 180f;
                    g.FillEllipse(UiPaintCache.Brush(Color.White), cx + MathF.Cos(a) * (r - 1.4f * u) - 1.4f * u, cy + MathF.Sin(a) * (r - 1.4f * u) - 1.4f * u, 2.8f * u, 2.8f * u);
                }
                break;
            case AvatarRingStyle.NeonDualGradient:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, hi), MathF.Max(1.4f, 1.6f * u)), RectangleF.Inflate(ringRect, -strokeW * 0.9f, -strokeW * 0.9f));
                break;
            case AvatarRingStyle.InkBrushStrokeRing:
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(190, 24, 24, 28), strokeW * 1.25f, roundCap: true), ringRect, -120f, 210f);
                break;
            case AvatarRingStyle.MinimalHairlineRing:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(180, Color.White), MathF.Max(0.8f, 0.9f * u)), RectangleF.Inflate(ringRect, -strokeW * 0.6f, -strokeW * 0.6f));
                break;
            case AvatarRingStyle.DiamondFacetRing:
                for (int i = 0; i < 4; i++)
                {
                    var a = (i * 90f - 90f) * MathF.PI / 180f;
                    DrawGemDiamond(g, cx + MathF.Cos(a) * (r - 1.4f * u), cy + MathF.Sin(a) * (r - 1.4f * u), 2.2f * u, 2.2f * u, Color.White, ringColor);
                }
                break;
        }
    }
}
