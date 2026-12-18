using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace FtcSwitcher;

/// <summary>
/// High-DPI procedural layered vector renderer for custom chibi/anime Floating Orb avatars.
/// Supports 15 customizable layers, 720+ parts across anime &amp; broad aesthetics, independent left/right
/// eye states, blinking, hover animations, and crisp anti-aliased output from 32px mini orbs up to 240px studio previews.
/// </summary>
internal static partial class AvatarRenderer
{
    public static void PaintAvatarOrb(
        Graphics g,
        RectangleF orbRect,
        AvatarRecipe recipe,
        double? quotaPct,
        string shortChipText,
        Color themeAccent,
        SwitcherPalette palette,
        bool healthy,
        bool busy,
        bool hovered,
        double dpi,
        float blinkT = 0f,
        float busyAngleDeg = 0f,
        float hoverT = 0f,
        bool showOuterRing = true,
        string? appDataRoot = null,
        bool preferPortraitThumb = false,
        Action? onPortraitAsyncLoaded = null,
        float tiltX = 0f,
        float tiltY = 0f,
        float animTimeSec = 0f)
    {
        if (orbRect.Width < 12f || orbRect.Height < 12f) return;

        if (recipe.IsTrue3D)
        {
            PaintTrue3DStaticOrb(g, orbRect, recipe, quotaPct, shortChipText, themeAccent, palette, healthy, busy, dpi, showOuterRing, appDataRoot, onPortraitAsyncLoaded);
            return;
        }

        if (recipe.IsAnimePortrait)
        {
            AnimePortrait3DEngine.Paint3DPortraitOrb(g, orbRect, recipe, quotaPct, shortChipText, themeAccent, palette,
                healthy, busy, hovered, dpi, busyAngleDeg, hoverT, showOuterRing, tiltX, tiltY,
                appDataRoot, preferPortraitThumb, onPortraitAsyncLoaded, DrawOuterQuotaRing, animTimeSec);
            return;
        }

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var cx = orbRect.X + orbRect.Width / 2f;
        var cy = orbRect.Y + orbRect.Height / 2f;
        var r = orbRect.Width / 2f;
        var u = r / 30f; // Normalized unit (1u == 1px at 60px diameter)
        var effHover = MathF.Max(hoverT, hovered ? 1f : 0f);
        var olScale = recipe.OutlineScale / 100f;
        var headScale = recipe.HeadScale / 100f;

        var skin = ParseHex(recipe.SkinHex, Color.FromArgb(255, 234, 216));
        var hair = ParseHex(recipe.HairHex, Color.FromArgb(59, 74, 107));
        var hairHi = ParseHex(recipe.HairHighlightHex, SwitcherPalette.BlendColor(hair, Color.White, 0.35));
        var eyeCol = ParseHex(recipe.EyeHex, Color.FromArgb(43, 58, 85));
        var browCol = string.IsNullOrWhiteSpace(recipe.BrowHex) ? SwitcherPalette.BlendColor(hair, Color.Black, 0.28) : ParseHex(recipe.BrowHex, hair);
        var blushCol = ParseHex(recipe.BlushHex, Color.FromArgb(255, 134, 172));
        var markCol = ParseHex(recipe.MarkHex, Color.FromArgb(168, 74, 74));
        var hgCol = ParseHex(recipe.HeadgearHex, Color.FromArgb(30, 36, 46));
        var hgTrim = ParseHex(recipe.HeadgearTrimHex, Color.FromArgb(234, 179, 8));
        var ewCol = ParseHex(recipe.EyewearHex, Color.FromArgb(30, 41, 59));
        var eaCol = ParseHex(recipe.EarAccHex, Color.FromArgb(245, 184, 46));
        var ofCol = ParseHex(recipe.OutfitHex, Color.FromArgb(29, 94, 70));
        var ofTrim = ParseHex(recipe.OutfitTrimHex, Color.FromArgb(220, 38, 38));
        var bpCol = ParseHex(recipe.BackPropHex, themeAccent);
        var ringBase = string.IsNullOrWhiteSpace(recipe.RingHex) ? themeAccent : ParseHex(recipe.RingHex, themeAccent);
        var ringColor = busy || !healthy ? palette.WarningDot : UiRings.QuotaToneColor(quotaPct, ringBase, palette);
        var ink = Color.FromArgb(38, 42, 56);

        // 1. Soft ambient drop shadow
        var shadowRect = new RectangleF(orbRect.X + 0.8f * u, orbRect.Y + (2.0f + effHover * 0.9f) * u, orbRect.Width, orbRect.Height);
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(palette.IsDark ? 68 : (int)(28 + effHover * 14), 15, 23, 42)), shadowRect);

        // Determine balanced anime bust composition (expands visible outfit height from ~2.2u to ~15u!)
        var isMascotBall = recipe.FaceShape is AvatarFaceShape.PlumpMochi or AvatarFaceShape.FluffyDango;
        var hasOutfit = recipe.Outfit != AvatarOutfitStyle.None;
        var hasBust = !isMascotBall && hasOutfit;
        var headCy = hasBust ? cy - 4.3f * u : (hasOutfit ? cy - 1.8f * u : cy + 0.6f * u);
        var hr = (hasBust ? 14.8f : (hasOutfit ? 16.6f : 18.2f)) * u * headScale;
        var outerHairLift = hasBust ? -2.8f * u : (hasOutfit ? -1.2f * u : 0f);
        var rearHgLift = hasBust ? -1.8f * u : (hasOutfit ? -0.8f * u : 0f);

        // 2. Back props / weapons / aura behind the orb
        DrawBackProp(g, cx, cy, r, u, recipe.BackProp, bpCol, effHover);

        // 3. Outer animal ears / horns / halo behind orb top
        DrawRearHeadgear(g, cx, cy, r, u, recipe.Headgear, hgCol, hgTrim, ringColor, effHover, recipe.HeadgearOffsetY * 0.35f * u + rearHgLift);

        // 4. Outer back hair silhouette peeking outside orb
        DrawOuterBackHair(g, cx, cy, r, u, recipe.BackHair, hair, hairHi, ink, olScale, recipe.HairOffsetY * 0.35f * u + outerHairLift);

        // 5. Orb glass shell background
        var bgBase = string.IsNullOrWhiteSpace(recipe.OrbBgHex)
            ? (palette.IsDark ? SwitcherPalette.BlendColor(palette.CardBackground, ringBase, 0.16) : SwitcherPalette.BlendColor(Color.White, ringBase, 0.08))
            : ParseHex(recipe.OrbBgHex, Color.White);
        var bgDeep = SwitcherPalette.BlendColor(bgBase, ringBase, palette.IsDark ? 0.18 : 0.14);
        using (var bgGrad = new LinearGradientBrush(new PointF(orbRect.X, orbRect.Y), new PointF(orbRect.Right, orbRect.Bottom), bgBase, bgDeep))
            g.FillEllipse(bgGrad, orbRect);

        // 6. Clipped inner portrait (back hair, outfit, face, features, front hair, forehead marks, eyewear, bandana)
        var innerRingInset = showOuterRing ? MathF.Max(2.2f, 2.2f * u) : MathF.Max(0.8f, 0.8f * u);
        var clipRect = RectangleF.Inflate(orbRect, -innerRingInset, -innerRingInset);
        var isElf = recipe.FaceShape is AvatarFaceShape.FoxTapered or AvatarFaceShape.StarDropFace
            || recipe.Headgear == AvatarHeadgearStyle.ElfFlowerCrown
            || recipe.BackHair == AvatarBackHairStyle.FrierenHighTwinTails;

        using (var clipPath = new GraphicsPath())
        using (var facePath = new GraphicsPath())
        {
            BuildFacePath(facePath, cx, headCy, hr, u, recipe.FaceShape);
            clipPath.AddEllipse(clipRect);
            var st = g.Save();
            g.SetClip(clipPath);

            // 6a. Inner back hair behind neck/face
            DrawInnerBackHair(g, cx, headCy, hr, u, recipe.BackHair, hair, hairHi, recipe.HairOffsetY * 0.35f * u);

            // 6b. Outfit / collar & neck (sculpted sloped shoulders with clipped garment patterns)
            DrawOutfit(g, cx, headCy, hr, r, u, recipe.Outfit, ofCol, ofTrim, skin, ink, olScale);

            // 6c. Face & ears (smooth Bezier jawlines, warm skin shading, subtle nose)
            DrawHeadAndEars(g, cx, headCy, hr, u, recipe.FaceShape, facePath, isElf, skin, ink, olScale);

            // 6d. Earrings on ears (e.g. Zoro's 3 gold drop earrings, Tanjiro's Hanafuda, Frieren's teardrops)
            DrawEarAccessories(g, cx, headCy, hr, u, recipe.EarAccessory, eaCol, ink, olScale);

            // 6e. Blush
            if (recipe.BlushStyle != AvatarBlushStyle.None && recipe.BlushAlpha > 0)
                DrawBlush(g, cx, headCy, hr, u, recipe.BlushStyle, blushCol, recipe.BlushAlpha, effHover);

            // 6f. Eyes (independent left & right states + natural blinking)
            var eyeDx = hr * 0.365f + recipe.EyeSpacing * 0.28f * u;
            var eyeY = headCy - hr * 0.01f + recipe.EyeOffsetY * 0.32f * u;
            var eyeS = recipe.EyeScale / 100f;
            var effBlink = recipe.EnableBlink ? blinkT : 0f;
            if (recipe.MarkStyle == AvatarMarkStyle.NezhaLotusMark)
                DrawNezhaSmokyEyes(g, cx, eyeY, eyeDx, u, eyeS);
            DrawBothEyes(g, cx, eyeY, eyeDx, hr, u, recipe.EyeStyle, recipe.EyeState, eyeCol, ink, eyeS, olScale, effBlink);

            // 6g. Eyebrows
            if (recipe.BrowStyle != AvatarBrowStyle.None)
                DrawEyebrows(g, cx, eyeY, eyeDx, hr, u, recipe.BrowStyle, browCol, recipe.BrowOffsetY * 0.30f * u, recipe.BrowAngle, recipe.BrowThickness / 100f * olScale);

            // 6h. Face Marks / Scars (cheeks, eyes, nose, etc. drawn underneath bangs)
            if (recipe.MarkStyle != AvatarMarkStyle.None && !IsForeheadOverlayMark(recipe.MarkStyle))
                DrawFaceMark(g, cx, headCy, eyeY, eyeDx, hr, u, recipe.MarkStyle, markCol, recipe.MarkScale / 100f, recipe.MarkOffsetX * 0.32f * u, recipe.MarkOffsetY * 0.32f * u, olScale);

            // 6i. Mouth & mouth props (grins, sword hilt, bamboo, cat mouth...)
            var mouthY = headCy + hr * 0.43f + recipe.MouthOffsetY * 0.30f * u;
            DrawMouth(g, cx, mouthY, hr, u, recipe.MouthStyle, ink, skin, recipe.MouthScale / 100f, olScale);

            // 6j. Front hair / bangs (with subtle cast shadow on forehead)
            if (recipe.FrontHair != AvatarFrontHairStyle.None)
            {
                if (!isMascotBall)
                {
                    var shSt = g.Save();
                    g.SetClip(facePath, CombineMode.Intersect);
                    var shY = headCy - hr * 0.34f + recipe.HairOffsetY * 0.35f * u;
                    var shCol = SwitcherPalette.BlendColor(skin, Color.FromArgb(115, 72, 68), 0.24);
                    using (var shBr = new LinearGradientBrush(new PointF(cx, headCy - hr), new PointF(cx, shY + hr * 0.28f), Color.FromArgb(46, shCol), Color.FromArgb(0, shCol)))
                        g.FillRectangle(shBr, cx - hr * 1.1f, headCy - hr, hr * 2.2f, hr * 0.94f);
                    g.Restore(shSt);
                }
                DrawFrontHair(g, cx, headCy, hr, u, recipe.FrontHair, hair, hairHi, ink, olScale, recipe.HairOffsetY * 0.35f * u);
            }

            // 6k. Forehead emblem marks (Tanjiro flame scar, Nezha lotus, huadian, etc.) kept visible over bangs!
            if (recipe.MarkStyle != AvatarMarkStyle.None && IsForeheadOverlayMark(recipe.MarkStyle))
                DrawFaceMark(g, cx, headCy, eyeY, eyeDx, hr, u, recipe.MarkStyle, markCol, recipe.MarkScale / 100f, recipe.MarkOffsetX * 0.32f * u, recipe.MarkOffsetY * 0.32f * u, olScale);

            // 6l. Eyewear / blindfold / patches / visor
            if (recipe.Eyewear != AvatarEyewearStyle.None)
                DrawEyewear(g, cx, eyeY, eyeDx, hr, u, recipe.Eyewear, ewCol, hgTrim, olScale);

            // 6m. Forehead bandana / inline headgear inside clip
            if (recipe.Headgear != AvatarHeadgearStyle.None)
                DrawInlineHeadgear(g, cx, headCy, hr, u, recipe.Headgear, hgCol, hgTrim, ink, olScale, recipe.HeadgearOffsetY * 0.35f * u);

            // Subtle, non-washing glass rim highlight (keeps dark hair rich instead of milky white!)
            var glossR = new RectangleF(orbRect.X + r * 0.36f, orbRect.Y + r * 0.08f, r * 1.28f, r * 0.26f);
            using (var gloss = new LinearGradientBrush(glossR, Color.FromArgb(palette.IsDark ? 16 : 26, Color.White), Color.FromArgb(0, Color.White), 90f))
                g.FillEllipse(gloss, glossR);

            g.Restore(st);
        }

        // 7. Outer Circular Quota Progress Ring (drawn BEFORE foreground hats so hats never get sliced in half!)
        if (showOuterRing)
            DrawOuterQuotaRing(g, orbRect, r, u, recipe.RingStyle, quotaPct, ringColor, palette, healthy, busy, effHover, busyAngleDeg);
        else
            g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(48, ink), MathF.Max(1.0f, 1.0f * u)), RectangleF.Inflate(orbRect, -0.5f, -0.5f));

        // 8. Foreground hats / bandana knot tails / bows / horns / Anya cones overlapping the outer ring cleanly!
        DrawForegroundHeadgear(g, cx, headCy, hr, r, u, recipe.Headgear, hgCol, hgTrim, ink, olScale, effHover, recipe.HeadgearOffsetY * 0.35f * u);

        // 9. Optional slim floating percentage chin chip (positioned lower to showcase full bust outfit)
        if (showOuterRing && recipe.ShowQuotaChip && !string.IsNullOrWhiteSpace(shortChipText))
        {
            var scale = (float)(dpi / 96.0);
            var chipW = Math.Max(orbRect.Width * 0.48f, 29f * scale);
            var chipH = Math.Clamp(orbRect.Width * 0.19f, 11.5f * scale, 22f * scale);
            var chipRect = new Rectangle((int)Math.Round(cx - chipW / 2f), (int)Math.Round(orbRect.Bottom - chipH * 0.38f), (int)Math.Round(chipW), (int)Math.Round(chipH));
            UiPaintCache.DrawRounded(g, chipRect, ringColor, Color.FromArgb(235, Color.White), (int)(chipH / 2f), Math.Max(1f, 1.15f * scale));
            var fPx = Math.Clamp(orbRect.Width * 0.145 * 96.0 / Math.Max(96.0, dpi), 9.5, 13.5);
            UiTypography.DrawLayeredAlphaText(g, shortChipText, UiPaintCache.NumericBadgeFont(fPx, dpi), chipRect, Color.White, addContrastShadow: true);
        }
    }

    private static void PaintTrue3DStaticOrb(
        Graphics g,
        RectangleF orbRect,
        AvatarRecipe recipe,
        double? quotaPct,
        string shortChipText,
        Color themeAccent,
        SwitcherPalette palette,
        bool healthy,
        bool busy,
        double dpi,
        bool showOuterRing,
        string? appDataRoot,
        Action? onAsyncLoaded)
    {
        var cfg = recipe.True3D ?? new True3DAvatarConfig();
        float qRatio = quotaPct.HasValue ? (float)Math.Clamp(quotaPct.Value / 100.0, 0.0, 1.0) : (healthy ? 0.86f : 0.15f);
        int quotaBucket = Math.Clamp((int)MathF.Round(qRatio * 20f) * 5, 0, 100);
        int px = Math.Clamp((int)MathF.Round(MathF.Max(orbRect.Width, orbRect.Height)), 48, 256);
        var cacheKey = True3D.True3DStaticCache.ComputeCacheKey(recipe, px, cfg.SavedYawDeg, cfg.SavedPitchDeg, quotaBucket);

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        var drawRect = RectangleF.Inflate(orbRect, orbRect.Width * 0.10f, orbRect.Height * 0.10f);
        bool drew = True3D.True3DStaticCache.TryDrawCached(g, drawRect, cacheKey, appDataRoot, out bool exact);
        if (!drew)
        {
            var ringC = ParseHex(cfg.ArtifactPrimaryHex, themeAccent);
            var phRect = RectangleF.Inflate(orbRect, -orbRect.Width * 0.15f, -orbRect.Height * 0.15f);
            using var br = new SolidBrush(Color.FromArgb(42, ringC));
            g.FillEllipse(br, phRect);
            g.DrawEllipse(UiPaintCache.Pen(ringC, MathF.Max(2f, orbRect.Width * 0.04f)), phRect);
        }

        if (!exact && onAsyncLoaded is not null)
            True3D.True3DStaticCache.RequestBackgroundRefresh(recipe, px, cfg.SavedYawDeg, cfg.SavedPitchDeg, qRatio, appDataRoot, onAsyncLoaded);

        if (recipe.ShowQuotaChip && showOuterRing && !string.IsNullOrWhiteSpace(shortChipText))
        {
            var ringBase = ParseHex(cfg.ArtifactPrimaryHex, themeAccent);
            var ringColor = busy || !healthy ? palette.WarningDot : UiRings.QuotaToneColor(quotaPct, ringBase, palette);
            float scale = (float)(dpi / 96.0);
            float cw = MathF.Max(26f * scale, orbRect.Width * 0.36f);
            float ch = Math.Clamp(14.5f * scale, 13f * scale, 18f * scale);
            var chipRect = new Rectangle((int)Math.Round(orbRect.X + (orbRect.Width - cw) / 2f), (int)Math.Round(orbRect.Bottom - ch * 0.72f), (int)Math.Round(cw), (int)Math.Round(ch));
            UiPaintCache.DrawRounded(g, chipRect, Color.FromArgb(205, 15, 23, 42), Color.FromArgb(215, ringColor), (int)(ch / 2f), 1.1f);
            UiTypography.DrawLayeredAlphaText(g, shortChipText, UiPaintCache.NumericBadgeFont(9.8, dpi), chipRect, Color.White, addContrastShadow: false);
        }
    }

    private static bool IsForeheadOverlayMark(AvatarMarkStyle mark) => mark is
        AvatarMarkStyle.TanjiroFlameMark or
        AvatarMarkStyle.NezhaLotusMark or
        AvatarMarkStyle.GaaraLoveKanji or
        AvatarMarkStyle.ForeheadSeal or
        AvatarMarkStyle.PlumHuadian or
        AvatarMarkStyle.LotusHuadian or
        AvatarMarkStyle.GoldSwordSigil or
        AvatarMarkStyle.CinnabarDot or
        AvatarMarkStyle.AobingDragonScale or
        AvatarMarkStyle.FlameHashiraMark or
        AvatarMarkStyle.MistCloudMark or
        AvatarMarkStyle.LightningMark;

    private static void DrawNezhaSmokyEyes(Graphics g, float cx, float eyeY, float eyeDx, float u, float eyeS)
    {
        var w = 7.4f * u * eyeS;
        var h = 6.0f * u * eyeS;
        foreach (var s in new[] { -1f, 1f })
        {
            var ex = cx + s * eyeDx;
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(72, 127, 29, 29)), ex - w * 0.58f, eyeY - h * 0.34f, w * 1.16f, h * 1.06f);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(95, 58, 18, 22)), ex - w * 0.46f, eyeY + h * 0.02f, w * 0.92f, h * 0.62f);
        }
    }

    // ==================== Back Props / Weapons / Aura ====================

    private static void DrawBackProp(Graphics g, float cx, float cy, float r, float u, AvatarBackPropStyle prop, Color col, float hoverT)
    {
        if (prop == AvatarBackPropStyle.None) return;
        switch (prop)
        {
            case AvatarBackPropStyle.ThreeKatanaHilts:
                // Iconic 3 katana hilts (Wado Ichimonji white, Sandai Kitetsu crimson, Enma violet-gold) fanning outward!
                DrawKatanaHilt(g, cx + r * 0.70f, cy - r * 0.56f, 34f + hoverT * 4f, u, Color.FromArgb(245, 248, 252), Color.FromArgb(212, 175, 55));
                DrawKatanaHilt(g, cx + r * 0.84f, cy - r * 0.24f, 56f + hoverT * 3f, u, Color.FromArgb(185, 28, 28), Color.FromArgb(234, 179, 8));
                DrawKatanaHilt(g, cx - r * 0.70f, cy - r * 0.54f, -36f - hoverT * 4f, u, Color.FromArgb(109, 40, 217), Color.FromArgb(245, 184, 46));
                break;

            case AvatarBackPropStyle.SingleKatana:
                DrawKatanaHilt(g, cx + r * 0.74f, cy - r * 0.54f, 36f + hoverT * 4f, u, col, Color.FromArgb(234, 179, 8));
                break;

            case AvatarBackPropStyle.CrossedSwords:
                DrawKatanaHilt(g, cx - r * 0.70f, cy - r * 0.54f, -38f - hoverT * 3f, u, col, Color.FromArgb(226, 232, 240));
                DrawKatanaHilt(g, cx + r * 0.70f, cy - r * 0.54f, 38f + hoverT * 3f, u, col, Color.FromArgb(226, 232, 240));
                break;

            case AvatarBackPropStyle.HakiLightning:
                var boltPen = UiPaintCache.Pen(Color.FromArgb(215, col), MathF.Max(1.4f, 1.5f * u), roundCap: true);
                var glowPen = UiPaintCache.Pen(Color.FromArgb(70, col), MathF.Max(3.2f, 3.6f * u), roundCap: true);
                PointF[][] bolts =
                [
                    [new(cx - r * 0.85f, cy - r * 0.75f), new(cx - r * 1.10f, cy - r * 0.40f), new(cx - r * 0.92f, cy - r * 0.35f), new(cx - r * 1.12f, cy - r * 0.04f)],
                    [new(cx + r * 0.82f, cy - r * 0.78f), new(cx + r * 1.12f, cy - r * 0.42f), new(cx + r * 0.94f, cy - r * 0.34f), new(cx + r * 1.14f, cy - r * 0.02f)],
                    [new(cx - r * 0.70f, cy + r * 0.60f), new(cx - r * 1.02f, cy + r * 0.76f), new(cx - r * 0.84f, cy + r * 0.86f)]
                ];
                foreach (var b in bolts) { g.DrawLines(glowPen, b); g.DrawLines(boltPen, b); }
                break;

            case AvatarBackPropStyle.FlameAura:
                var fOuter = Color.FromArgb(165, col);
                var fInner = Color.FromArgb(210, SwitcherPalette.BlendColor(col, Color.Yellow, 0.55));
                for (var i = 0; i < 6; i++)
                {
                    var ang = -155f + i * 32f;
                    var rad = ang * MathF.PI / 180f;
                    var bx = cx + MathF.Cos(rad) * r * 0.92f;
                    var by = cy + MathF.Sin(rad) * r * 0.92f;
                    var tipX = cx + MathF.Cos(rad) * r * (1.22f + (i % 2) * 0.09f + hoverT * 0.06f);
                    var tipY = cy + MathF.Sin(rad) * r * (1.22f + (i % 2) * 0.09f + hoverT * 0.06f);
                    using var fp = new GraphicsPath();
                    fp.AddPolygon([new PointF(bx - 3.2f * u, by), new PointF(tipX, tipY), new PointF(bx + 3.2f * u, by)]);
                    g.FillPath(UiPaintCache.Brush(i % 2 == 0 ? fOuter : fInner), fp);
                }
                break;

            case AvatarBackPropStyle.SakuraPetals:
                (float dx, float dy, float rot)[] petals = [(-1.02f, -0.58f, -25f), (1.04f, -0.45f, 30f), (-0.96f, 0.38f, 45f), (0.98f, 0.42f, -35f), (0.25f, -1.10f, 12f)];
                foreach (var (dx, dy, rot) in petals)
                {
                    var st = g.Save();
                    g.TranslateTransform(cx + dx * r, cy + dy * r - hoverT * 1.2f * u);
                    g.RotateTransform(rot + hoverT * 12f);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(215, col)), -3.6f * u, -2.0f * u, 7.2f * u, 4.0f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(140, Color.White)), -1.5f * u, -1.0f * u, 3.0f * u, 1.8f * u);
                    g.Restore(st);
                }
                break;

            case AvatarBackPropStyle.StarSparkles:
                DrawFourStar(g, cx - r * 0.98f, cy - r * 0.52f - hoverT * u, 4.6f * u, col);
                DrawFourStar(g, cx + r * 0.98f, cy - r * 0.62f - hoverT * u, 5.2f * u, SwitcherPalette.BlendColor(col, Color.Gold, 0.45));
                DrawFourStar(g, cx + r * 0.96f, cy + r * 0.44f, 3.4f * u, col);
                DrawFourStar(g, cx - r * 0.92f, cy + r * 0.50f, 3.2f * u, Color.White);
                break;

            case AvatarBackPropStyle.AngelWings:
                DrawWingPair(g, cx, cy, r, u, Color.White, col, demon: false, hoverT);
                break;

            case AvatarBackPropStyle.DemonWings:
                DrawWingPair(g, cx, cy, r, u, col, Color.FromArgb(30, 20, 42), demon: true, hoverT);
                break;

            case AvatarBackPropStyle.MagicCircle:
                var mp = UiPaintCache.Pen(Color.FromArgb(165, col), MathF.Max(1.1f, 1.2f * u));
                g.DrawEllipse(mp, cx - r * 1.14f, cy - r * 1.14f, r * 2.28f, r * 2.28f);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(110, col), MathF.Max(0.9f, 0.9f * u), DashStyle.Dash), cx - r * 1.07f, cy - r * 1.07f, r * 2.14f, r * 2.14f);
                for (var i = 0; i < 6; i++)
                {
                    var a1 = (i * 60f - 90f) * MathF.PI / 180f;
                    var a2 = ((i + 2) * 60f - 90f) * MathF.PI / 180f;
                    g.DrawLine(mp, cx + MathF.Cos(a1) * r * 1.12f, cy + MathF.Sin(a1) * r * 1.12f, cx + MathF.Cos(a2) * r * 1.12f, cy + MathF.Sin(a2) * r * 1.12f);
                }
                break;

            case AvatarBackPropStyle.CyberRing:
                var cp = UiPaintCache.Pen(Color.FromArgb(190, col), MathF.Max(1.6f, 1.8f * u), roundCap: true);
                g.DrawArc(cp, cx - r * 1.14f, cy - r * 1.14f, r * 2.28f, r * 2.28f, -40f, 80f);
                g.DrawArc(cp, cx - r * 1.14f, cy - r * 1.14f, r * 2.28f, r * 2.28f, 140f, 80f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(100, col), MathF.Max(1f, 1.1f * u), DashStyle.Dot), cx - r * 1.18f, cy - r * 1.18f, r * 2.36f, r * 2.36f, 0f, 360f);
                break;

            case AvatarBackPropStyle.MusicNotes:
                var np = UiPaintCache.Pen(col, MathF.Max(1.4f, 1.5f * u), roundCap: true);
                g.FillEllipse(UiPaintCache.Brush(col), cx - r * 1.08f, cy - r * 0.42f, 4.2f * u, 3.2f * u);
                g.DrawLine(np, cx - r * 0.96f, cy - r * 0.36f, cx - r * 0.96f, cy - r * 0.72f);
                g.DrawLine(np, cx - r * 0.96f, cy - r * 0.72f, cx - r * 0.80f, cy - r * 0.66f);
                g.FillEllipse(UiPaintCache.Brush(col), cx + r * 0.94f, cy - r * 0.56f, 4.2f * u, 3.2f * u);
                g.DrawLine(np, cx + r * 1.06f, cy - r * 0.50f, cx + r * 1.06f, cy - r * 0.84f);
                break;

            case AvatarBackPropStyle.FluffyClouds:
                var cBr = UiPaintCache.Brush(Color.FromArgb(210, Color.White));
                var cPen = UiPaintCache.Pen(Color.FromArgb(120, col), MathF.Max(1f, 1f * u));
                foreach (var side in new[] { -1f, 1f })
                {
                    var bx = cx + side * r * 0.92f;
                    var by = cy + r * 0.36f;
                    g.FillEllipse(cBr, bx - 5.5f * u, by - 3.5f * u, 11f * u, 7f * u);
                    g.FillEllipse(cBr, bx - 3.5f * u, by - 5.5f * u, 7f * u, 6f * u);
                    g.DrawArc(cPen, bx - 5.5f * u, by - 3.5f * u, 11f * u, 7f * u, side < 0 ? 110f : -60f, 130f);
                }
                break;

            default:
                DrawExtendedBackProp(g, cx, cy, r, u, prop, col, hoverT);
                break;
        }
    }

    private static void DrawKatanaHilt(Graphics g, float x, float y, float angleDeg, float u, Color wrapColor, Color guardColor)
    {
        var st = g.Save();
        g.TranslateTransform(x, y);
        g.RotateTransform(angleDeg);
        // Handle (tsuka)
        var handle = new RectangleF(-2.2f * u, -11.5f * u, 4.4f * u, 11.5f * u);
        g.FillRectangle(UiPaintCache.Brush(wrapColor), handle);
        g.DrawRectangle(UiPaintCache.Pen(Color.FromArgb(30, 35, 45), MathF.Max(0.9f, 0.95f * u)), handle.X, handle.Y, handle.Width, handle.Height);
        // Diamond wrap pattern
        var diamondPen = UiPaintCache.Pen(Color.FromArgb(145, 30, 35, 45), MathF.Max(0.75f, 0.8f * u));
        for (var i = 0; i < 4; i++)
        {
            var yy = -10.2f * u + i * 2.5f * u;
            g.DrawLine(diamondPen, -2.0f * u, yy, 2.0f * u, yy + 2.0f * u);
            g.DrawLine(diamondPen, 2.0f * u, yy, -2.0f * u, yy + 2.0f * u);
        }
        // Pommel cap (kashira)
        g.FillRectangle(UiPaintCache.Brush(guardColor), -2.5f * u, -12.6f * u, 5.0f * u, 1.5f * u);
        // Round hand guard (tsuba)
        g.FillEllipse(UiPaintCache.Brush(guardColor), -4.6f * u, -1.2f * u, 9.2f * u, 3.2f * u);
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(130, 50, 35, 10), MathF.Max(0.8f, 0.9f * u)), -4.6f * u, -1.2f * u, 9.2f * u, 3.2f * u);
        g.Restore(st);
    }

    private static void DrawWingPair(Graphics g, float cx, float cy, float r, float u, Color fill, Color outline, bool demon, float hoverT)
    {
        foreach (var side in new[] { -1f, 1f })
        {
            var st = g.Save();
            g.TranslateTransform(cx + side * r * 0.86f, cy + r * 0.04f);
            g.RotateTransform(side * (-10f - hoverT * 10f));
            using var p = new GraphicsPath();
            if (demon)
            {
                p.AddPolygon([
                    new PointF(0, 0),
                    new PointF(side * 12f * u, -9f * u),
                    new PointF(side * 14f * u, 1f * u),
                    new PointF(side * 9f * u, 0f),
                    new PointF(side * 10f * u, 6f * u),
                    new PointF(side * 4f * u, 4f * u)
                ]);
            }
            else
            {
                p.AddBezier(new PointF(0, -1f * u), new PointF(side * 9f * u, -12f * u), new PointF(side * 16f * u, -5f * u), new PointF(side * 12f * u, 3f * u));
                p.AddBezier(new PointF(side * 12f * u, 3f * u), new PointF(side * 10f * u, 8f * u), new PointF(side * 3f * u, 7f * u), new PointF(0, 4f * u));
                p.CloseFigure();
            }
            g.FillPath(UiPaintCache.Brush(fill), p);
            g.DrawPath(UiPaintCache.Pen(Color.FromArgb(180, outline), MathF.Max(1f, 1.1f * u), roundCap: true), p);
            g.Restore(st);
        }
    }

    private static void DrawFourStar(Graphics g, float cx, float cy, float size, Color c)
    {
        var i = size * 0.28f;
        using var p = new GraphicsPath();
        p.AddPolygon([
            new PointF(cx, cy - size), new PointF(cx + i, cy - i),
            new PointF(cx + size, cy), new PointF(cx + i, cy + i),
            new PointF(cx, cy + size), new PointF(cx - i, cy + i),
            new PointF(cx - size, cy), new PointF(cx - i, cy - i)
        ]);
        g.FillPath(UiPaintCache.Brush(c), p);
    }

    // ==================== Rear Headgear & Outer Back Hair ====================

    private static void DrawRearHeadgear(Graphics g, float cx, float cy, float r, float u, AvatarHeadgearStyle hg, Color main, Color trim, Color ring, float hoverT, float offY)
    {
        var lift = hoverT * 1.4f * u;
        var topY = cy - r * 0.72f + offY - lift;
        switch (hg)
        {
            case AvatarHeadgearStyle.CatEars:
                DrawTriEar(g, cx - r * 0.58f, topY + r * 0.20f, -1, r * 0.42f, main, trim, ring);
                DrawTriEar(g, cx + r * 0.58f, topY + r * 0.20f, +1, r * 0.42f, main, trim, ring);
                break;
            case AvatarHeadgearStyle.FoxEars:
                DrawTriEar(g, cx - r * 0.62f, topY + r * 0.24f, -1, r * 0.54f, main, trim, ring);
                DrawTriEar(g, cx + r * 0.62f, topY + r * 0.24f, +1, r * 0.54f, main, trim, ring);
                break;
            case AvatarHeadgearStyle.BunnyEars:
                DrawLongEar(g, cx - r * 0.40f, cy - r * 0.98f + offY - lift, -14f - hoverT * 5f, r * 0.28f, r * 0.72f, main, trim, ring);
                DrawLongEar(g, cx + r * 0.40f, cy - r * 0.98f + offY - lift, +14f + hoverT * 5f, r * 0.28f, r * 0.72f, main, trim, ring);
                break;
            case AvatarHeadgearStyle.BearEars:
                var er = r * 0.30f;
                foreach (var s in new[] { -1f, 1f })
                {
                    var ex = cx + s * r * 0.66f;
                    var ey = topY + r * 0.06f;
                    g.FillEllipse(UiPaintCache.Brush(main), ex - er, ey - er, er * 2, er * 2);
                    g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(145, ring), MathF.Max(1f, 1.2f * u)), ex - er, ey - er, er * 2, er * 2);
                    g.FillEllipse(UiPaintCache.Brush(trim), ex - er * 0.56f, ey - er * 0.56f, er * 1.12f, er * 1.12f);
                }
                break;
            case AvatarHeadgearStyle.DemonHorns:
                foreach (var s in new[] { -1f, 1f })
                {
                    using var p = new GraphicsPath();
                    p.AddBezier(new PointF(cx + s * r * 0.38f, topY + 2f * u), new PointF(cx + s * r * 0.68f, topY - 4f * u), new PointF(cx + s * r * 0.76f, topY - 12f * u), new PointF(cx + s * r * 0.56f, topY - 15f * u));
                    p.AddBezier(new PointF(cx + s * r * 0.56f, topY - 15f * u), new PointF(cx + s * r * 0.48f, topY - 7f * u), new PointF(cx + s * r * 0.36f, topY - 2f * u), new PointF(cx + s * r * 0.24f, topY + 2f * u));
                    p.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(main), p);
                    g.DrawPath(UiPaintCache.Pen(Color.FromArgb(180, trim), MathF.Max(0.9f, 1f * u)), p);
                }
                break;
            case AvatarHeadgearStyle.DragonHorns:
                foreach (var s in new[] { -1f, 1f })
                {
                    using var p = new GraphicsPath();
                    p.AddPolygon([
                        new PointF(cx + s * r * 0.34f, topY + 3f * u),
                        new PointF(cx + s * r * 0.80f, topY - 11f * u),
                        new PointF(cx + s * r * 0.62f, topY - 14f * u),
                        new PointF(cx + s * r * 0.56f, topY - 8f * u),
                        new PointF(cx + s * r * 0.46f, topY - 15f * u),
                        new PointF(cx + s * r * 0.24f, topY + 1f * u)
                    ]);
                    g.FillPath(UiPaintCache.Brush(main), p);
                    g.DrawPath(UiPaintCache.Pen(trim, MathF.Max(0.9f, 1f * u)), p);
                }
                break;
            case AvatarHeadgearStyle.AngelHalo:
                var haloR = new RectangleF(cx - r * 0.54f, cy - r * 1.24f + offY - lift, r * 1.08f, r * 0.26f);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(80, trim), MathF.Max(4f, 4.4f * u)), haloR);
                g.DrawEllipse(UiPaintCache.Pen(trim, MathF.Max(2f, 2.2f * u)), haloR);
                break;
            case AvatarHeadgearStyle.MiniCrown:
                using (var p = new GraphicsPath())
                {
                    var cw = r * 0.68f;
                    var by = cy - r * 0.94f + offY - lift;
                    p.AddPolygon([
                        new PointF(cx - cw * 0.48f, by + 2f * u),
                        new PointF(cx - cw * 0.54f, by - 9f * u),
                        new PointF(cx - cw * 0.22f, by - 4f * u),
                        new PointF(cx, by - 12f * u),
                        new PointF(cx + cw * 0.22f, by - 4f * u),
                        new PointF(cx + cw * 0.54f, by - 9f * u),
                        new PointF(cx + cw * 0.48f, by + 2f * u)
                    ]);
                    g.FillPath(UiPaintCache.Brush(trim), p);
                    g.DrawPath(UiPaintCache.Pen(SwitcherPalette.BlendColor(trim, Color.Black, 0.35), MathF.Max(1f, 1.1f * u)), p);
                    g.FillEllipse(UiPaintCache.Brush(main), cx - 2.2f * u, by - 4.6f * u, 4.4f * u, 4.4f * u);
                }
                break;
            default:
                DrawExtendedRearHeadgear(g, cx, cy, r, u, hg, main, trim, ring, hoverT, offY);
                break;
        }
    }

    private static void DrawTriEar(Graphics g, float bx, float by, int dir, float sz, Color outer, Color inner, Color stroke)
    {
        using var p = new GraphicsPath();
        p.AddPolygon([new PointF(bx + dir * sz * 0.26f, by - sz * 0.95f), new PointF(bx - dir * sz * 0.42f, by + sz * 0.14f), new PointF(bx + dir * sz * 0.48f, by + sz * 0.24f)]);
        g.FillPath(UiPaintCache.Brush(outer), p);
        g.DrawPath(UiPaintCache.Pen(Color.FromArgb(145, stroke), 1.3f, roundCap: true), p);
        using var inp = new GraphicsPath();
        inp.AddPolygon([new PointF(bx + dir * sz * 0.20f, by - sz * 0.58f), new PointF(bx - dir * sz * 0.18f, by + sz * 0.04f), new PointF(bx + dir * sz * 0.28f, by + sz * 0.10f)]);
        g.FillPath(UiPaintCache.Brush(inner), inp);
    }

    private static void DrawLongEar(Graphics g, float cx, float cy, float angleDeg, float w, float h, Color outer, Color inner, Color stroke)
    {
        var st = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        var r = new RectangleF(-w / 2f, -h * 0.42f, w, h);
        g.FillEllipse(UiPaintCache.Brush(outer), r);
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, stroke), 1.25f), r);
        g.FillEllipse(UiPaintCache.Brush(inner), RectangleF.Inflate(r, -w * 0.26f, -h * 0.22f));
        g.Restore(st);
    }

    private static void DrawOuterBackHair(Graphics g, float cx, float cy, float r, float u, AvatarBackHairStyle bh, Color hair, Color hi, Color ink, float ol, float offY)
    {
        var br = UiPaintCache.Brush(hair);
        var pen = UiPaintCache.Pen(Color.FromArgb(165, ink), MathF.Max(0.9f, 1.0f * u * ol));
        switch (bh)
        {
            case AvatarBackHairStyle.TwinTails:
                foreach (var s in new[] { -1f, 1f })
                {
                    using var p = new GraphicsPath();
                    p.AddBezier(new PointF(cx + s * r * 0.72f, cy - r * 0.35f + offY), new PointF(cx + s * r * 1.26f, cy - r * 0.22f + offY), new PointF(cx + s * r * 1.26f, cy + r * 0.65f + offY), new PointF(cx + s * r * 0.90f, cy + r * 0.88f + offY));
                    p.AddBezier(new PointF(cx + s * r * 0.90f, cy + r * 0.88f + offY), new PointF(cx + s * r * 0.96f, cy + r * 0.38f + offY), new PointF(cx + s * r * 0.76f, cy + r * 0.14f + offY), new PointF(cx + s * r * 0.64f, cy - r * 0.12f + offY));
                    p.CloseFigure();
                    g.FillPath(br, p); g.DrawPath(pen, p);
                }
                break;
            case AvatarBackHairStyle.HighPonytail:
                using (var p = new GraphicsPath())
                {
                    p.AddBezier(new PointF(cx + r * 0.22f, cy - r * 0.90f + offY), new PointF(cx + r * 1.22f, cy - r * 1.05f + offY), new PointF(cx + r * 1.26f, cy + r * 0.22f + offY), new PointF(cx + r * 0.94f, cy + r * 0.42f + offY));
                    p.AddBezier(new PointF(cx + r * 0.94f, cy + r * 0.42f + offY), new PointF(cx + r * 0.98f, cy - r * 0.22f + offY), new PointF(cx + r * 0.56f, cy - r * 0.62f + offY), new PointF(cx + r * 0.12f, cy - r * 0.74f + offY));
                    p.CloseFigure();
                    g.FillPath(br, p); g.DrawPath(pen, p);
                }
                break;
            case AvatarBackHairStyle.DoubleBuns:
                foreach (var s in new[] { -1f, 1f })
                {
                    var br2 = r * 0.30f;
                    var bx = cx + s * r * 0.78f;
                    var by = cy - r * 0.68f + offY;
                    g.FillEllipse(br, bx - br2, by - br2, br2 * 2, br2 * 2);
                    g.DrawEllipse(pen, bx - br2, by - br2, br2 * 2, br2 * 2);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(110, hi)), bx - br2 * 0.45f, by - br2 * 0.55f, br2 * 0.75f, br2 * 0.42f);
                }
                break;
            case AvatarBackHairStyle.PuffyAfro:
                for (var i = 0; i < 10; i++)
                {
                    var ang = (i * 36f) * MathF.PI / 180f;
                    var pr = r * 0.34f;
                    var px = cx + MathF.Cos(ang) * r * 0.86f;
                    var py = cy + MathF.Sin(ang) * r * 0.82f + offY;
                    g.FillEllipse(br, px - pr, py - pr, pr * 2, pr * 2);
                }
                break;
            default:
                DrawExtendedOuterBackHair(g, cx, cy, r, u, bh, hair, hi, ink, ol, offY);
                break;
        }
    }

    private static void DrawInnerBackHair(Graphics g, float cx, float headCy, float hr, float u, AvatarBackHairStyle bh, Color hair, Color hairHi, float offY)
    {
        if (bh == AvatarBackHairStyle.None) return;
        var baseDark = SwitcherPalette.BlendColor(hair, Color.Black, 0.12);
        var br = UiPaintCache.Brush(baseDark);
        switch (bh)
        {
            case AvatarBackHairStyle.ShortCrop:
                g.FillEllipse(br, cx - hr * 1.07f, headCy - hr * 1.06f + offY, hr * 2.14f, hr * 1.88f);
                break;
            case AvatarBackHairStyle.FluffyShort:
                g.FillEllipse(br, cx - hr * 1.16f, headCy - hr * 1.12f + offY, hr * 2.32f, hr * 2.02f);
                break;
            case AvatarBackHairStyle.BobCut:
                using (var bp = new GraphicsPath())
                {
                    bp.AddArc(cx - hr * 1.22f, headCy - hr * 1.10f + offY, hr * 2.44f, hr * 1.86f, 180f, 180f);
                    bp.AddBezier(new PointF(cx + hr * 1.22f, headCy - hr * 0.18f + offY), new PointF(cx + hr * 1.28f, headCy + hr * 0.85f + offY), new PointF(cx + hr * 0.84f, headCy + hr * 1.26f + offY), new PointF(cx, headCy + hr * 1.22f + offY));
                    bp.AddBezier(new PointF(cx, headCy + hr * 1.22f + offY), new PointF(cx - hr * 0.84f, headCy + hr * 1.26f + offY), new PointF(cx - hr * 1.28f, headCy + hr * 0.85f + offY), new PointF(cx - hr * 1.22f, headCy - hr * 0.18f + offY));
                    bp.CloseFigure();
                    g.FillPath(br, bp);
                }
                break;
            case AvatarBackHairStyle.LowPonytail:
                g.FillEllipse(br, cx - hr * 1.10f, headCy - hr * 1.08f + offY, hr * 2.20f, hr * 1.88f);
                using (var pt = new GraphicsPath())
                {
                    pt.AddBezier(new PointF(cx - hr * 0.42f, headCy + hr * 0.72f + offY), new PointF(cx - hr * 0.56f, headCy + hr * 1.50f + offY), new PointF(cx - hr * 0.25f, headCy + hr * 2.15f + offY), new PointF(cx + hr * 0.05f, headCy + hr * 2.30f + offY));
                    pt.AddBezier(new PointF(cx + hr * 0.05f, headCy + hr * 2.30f + offY), new PointF(cx + hr * 0.42f, headCy + hr * 2.05f + offY), new PointF(cx + hr * 0.58f, headCy + hr * 1.48f + offY), new PointF(cx + hr * 0.42f, headCy + hr * 0.72f + offY));
                    pt.CloseFigure();
                    g.FillPath(br, pt);
                }
                break;
            case AvatarBackHairStyle.LongStraight:
            case AvatarBackHairStyle.HighPonytail:
            case AvatarBackHairStyle.TwinTails:
            case AvatarBackHairStyle.DoubleBuns:
                g.FillRectangle(br, cx - hr * 1.16f, headCy - hr * 0.35f + offY, hr * 2.32f, hr * 2.40f);
                g.FillEllipse(br, cx - hr * 1.16f, headCy - hr * 1.12f + offY, hr * 2.32f, hr * 1.95f);
                break;
            case AvatarBackHairStyle.LongWavy:
            case AvatarBackHairStyle.LongWolf:
                using (var wp = new GraphicsPath())
                {
                    wp.AddArc(cx - hr * 1.24f, headCy - hr * 1.12f + offY, hr * 2.48f, hr * 1.90f, 180f, 180f);
                    wp.AddBezier(new PointF(cx + hr * 1.24f, headCy - hr * 0.16f + offY), new PointF(cx + hr * 1.42f, headCy + hr * 0.62f + offY), new PointF(cx + hr * 1.18f, headCy + hr * 1.32f + offY), new PointF(cx + hr * 1.38f, headCy + hr * 2.35f + offY));
                    wp.AddLine(cx + hr * 1.38f, headCy + hr * 2.35f + offY, cx - hr * 1.38f, headCy + hr * 2.35f + offY);
                    wp.AddBezier(new PointF(cx - hr * 1.38f, headCy + hr * 2.35f + offY), new PointF(cx - hr * 1.18f, headCy + hr * 1.32f + offY), new PointF(cx - hr * 1.42f, headCy + hr * 0.62f + offY), new PointF(cx - hr * 1.24f, headCy - hr * 0.16f + offY));
                    wp.CloseFigure();
                    // Warm colored tip ombre when highlight strongly contrasts with dark hair (e.g. Nezuko orange tips!)
                    var diff = Math.Abs(hairHi.R - hair.R) + Math.Abs(hairHi.G - hair.G) + Math.Abs(hairHi.B - hair.B);
                    var isDarkHair = (hair.R * 0.3 + hair.G * 0.59 + hair.B * 0.11) < 65;
                    var isWarmOrVividTip = Math.Max(hairHi.R, Math.Max(hairHi.G, hairHi.B)) - Math.Min(hairHi.R, Math.Min(hairHi.G, hairHi.B)) > 85;
                    if (bh == AvatarBackHairStyle.LongWavy && isDarkHair && isWarmOrVividTip && diff > 160)
                    {
                        using var ombre = new LinearGradientBrush(new PointF(cx, headCy - hr + offY), new PointF(cx, headCy + hr * 2.05f + offY), baseDark, hairHi);
                        ombre.InterpolationColors = new ColorBlend
                        {
                            Colors = [baseDark, baseDark, SwitcherPalette.BlendColor(baseDark, hairHi, 0.52), hairHi],
                            Positions = [0f, 0.36f, 0.64f, 1f]
                        };
                        g.FillPath(ombre, wp);
                    }
                    else
                    {
                        g.FillPath(br, wp);
                    }
                }
                break;
            default:
                DrawExtendedInnerBackHair(g, cx, headCy, hr, u, bh, hair, offY);
                break;
        }
    }

    // ==================== Outfit & Head ====================

    private static GraphicsPath BuildTorsoPath(float cx, float shY, float r, float u)
    {
        var tp = new GraphicsPath();
        var shW = r * 0.62f;
        var baseW = r * 0.90f;
        var botY = shY + r * 1.15f;
        tp.AddBezier(
            new PointF(cx - shW * 0.36f, shY - 0.6f * u),
            new PointF(cx - shW * 0.85f, shY + 0.4f * u),
            new PointF(cx - baseW * 0.96f, shY + 4.4f * u),
            new PointF(cx - baseW, botY));
        tp.AddLine(cx - baseW, botY, cx + baseW, botY);
        tp.AddBezier(
            new PointF(cx + baseW, botY),
            new PointF(cx + baseW * 0.96f, shY + 4.4f * u),
            new PointF(cx + shW * 0.85f, shY + 0.4f * u),
            new PointF(cx + shW * 0.36f, shY - 0.6f * u));
        tp.CloseFigure();
        return tp;
    }

    private static Color GetSkinOutlineColor(Color skin, Color ink)
    {
        if (skin.R > 250 && skin.G > 250 && skin.B > 250) return Color.FromArgb(180, ink);
        return Color.FromArgb(200, SwitcherPalette.BlendColor(skin, Color.FromArgb(74, 34, 30), 0.60));
    }

    private static Color GetHairOutlineColor(Color hair)
    {
        var lum = hair.R * 0.299 + hair.G * 0.587 + hair.B * 0.114;
        if (lum > 185) return Color.FromArgb(190, SwitcherPalette.BlendColor(hair, Color.FromArgb(52, 62, 86), 0.62));
        return Color.FromArgb(205, SwitcherPalette.BlendColor(hair, Color.FromArgb(18, 20, 32), 0.58));
    }

    private static void DrawOutfit(Graphics g, float cx, float headCy, float hr, float r, float u, AvatarOutfitStyle outfit, Color main, Color trim, Color skin, Color ink, float ol)
    {
        if (outfit == AvatarOutfitStyle.None) return;

        var neckW = hr * 0.36f;
        var neckY = headCy + hr * 0.76f;
        var shY = headCy + hr * 1.02f;
        var skinOl = GetSkinOutlineColor(skin, ink);
        var stroke = UiPaintCache.Pen(Color.FromArgb(190, ink), MathF.Max(0.95f, 1.05f * u * ol));
        var thinStroke = UiPaintCache.Pen(Color.FromArgb(155, ink), MathF.Max(0.7f, 0.78f * u * ol));

        // Neck with warm chin cast shadow
        var neckRect = new RectangleF(cx - neckW / 2f, neckY, neckW, hr * 0.44f);
        g.FillRectangle(UiPaintCache.Brush(skin), neckRect);
        using (var nGrad = new LinearGradientBrush(new PointF(cx, neckY), new PointF(cx, neckY + hr * 0.32f),
            SwitcherPalette.BlendColor(skin, Color.FromArgb(118, 66, 56), 0.34), Color.FromArgb(0, skin)))
            g.FillRectangle(nGrad, neckRect.X, neckRect.Y, neckRect.Width, hr * 0.32f);
        g.DrawLine(UiPaintCache.Pen(skinOl, MathF.Max(0.8f, 0.88f * u * ol)), neckRect.Left, neckY + 0.8f * u, neckRect.Left, shY + 1.0f * u);
        g.DrawLine(UiPaintCache.Pen(skinOl, MathF.Max(0.8f, 0.88f * u * ol)), neckRect.Right, neckY + 0.8f * u, neckRect.Right, shY + 1.0f * u);

        // Sculpted sloped-shoulder torso base with subtle depth shading
        using var torsoPath = BuildTorsoPath(cx, shY, r, u);
        var mainHi = SwitcherPalette.BlendColor(main, Color.White, 0.08);
        var mainLo = SwitcherPalette.BlendColor(main, Color.Black, 0.16);
        using (var tGrad = new LinearGradientBrush(new PointF(cx, shY - 1f * u), new PointF(cx, shY + 18f * u), mainHi, mainLo))
            g.FillPath(tGrad, torsoPath);

        // Subtle shoulder-sleeve seam lines for anime dimension
        var foldPen = UiPaintCache.Pen(Color.FromArgb(52, Color.Black), MathF.Max(0.85f, 0.9f * u), roundCap: true);

        var cs = g.Save();
        g.SetClip(torsoPath, CombineMode.Intersect);

        switch (outfit)
        {
            case AvatarOutfitStyle.SamuraiKimono:
                // Crossed samurai kimono (left-over-right), inner chest/undershirt, diagonal scar for dark-green Zoro, belly band & crimson sash!
                var isLightKimono = (main.R * 0.3 + main.G * 0.59 + main.B * 0.11) > 195;
                var innerChest = isLightKimono ? skin : SwitcherPalette.BlendColor(skin, Color.FromArgb(130, 82, 62), 0.08);
                g.FillPolygon(UiPaintCache.Brush(innerChest), [new PointF(cx - 4.8f * u, shY - 0.5f * u), new PointF(cx, shY + 7.2f * u), new PointF(cx + 4.8f * u, shY - 0.5f * u)]);
                if (!isLightKimono)
                {
                    // Zoro subtle chest scar hint
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(130, 145, 58, 52), MathF.Max(0.95f, 1.0f * u), roundCap: true), cx - 1.8f * u, shY + 1.8f * u, cx + 1.8f * u, shY + 4.8f * u);
                    // Greenish-grey haramaki waist band + vivid crimson sash raised into clear view!
                    g.FillRectangle(UiPaintCache.Brush(SwitcherPalette.BlendColor(main, Color.Black, 0.34)), cx - r, shY + 8.8f * u, r * 2f, 9f * u);
                    g.FillRectangle(UiPaintCache.Brush(trim), cx - r, shY + 10.6f * u, r * 2f, 2.9f * u);
                    g.DrawLine(thinStroke, cx - r, shY + 8.8f * u, cx + r, shY + 8.8f * u);
                    g.DrawLine(thinStroke, cx - r, shY + 10.6f * u, cx + r, shY + 10.6f * u);
                }
                else
                {
                    // Sukuna style: crisp black chest curse markings + bold black collar trim & dark obi
                    var cp = UiPaintCache.Pen(Color.FromArgb(24, 22, 28), MathF.Max(1.2f, 1.3f * u), roundCap: true);
                    g.DrawArc(cp, cx - 2.6f * u, shY + 1.8f * u, 5.2f * u, 3.0f * u, 15f, 150f);
                    g.FillRectangle(UiPaintCache.Brush(trim), cx - r, shY + 12.0f * u, r * 2f, 4.0f * u);
                }
                // Crossed right-under-left collar bands (authentic kimono overlap)
                var bandCol = isLightKimono ? Color.FromArgb(24, 22, 28) : SwitcherPalette.BlendColor(main, Color.White, 0.22);
                g.DrawLine(UiPaintCache.Pen(bandCol, MathF.Max(2.6f, 3.0f * u)), cx + 6.4f * u, shY - 0.8f * u, cx - 1.6f * u, shY + 8.8f * u);
                g.DrawLine(UiPaintCache.Pen(bandCol, MathF.Max(2.6f, 3.0f * u)), cx - 6.4f * u, shY - 0.8f * u, cx + 3.2f * u, shY + 11.4f * u);
                if (!isLightKimono)
                {
                    g.DrawLine(thinStroke, cx - 5.0f * u, shY - 0.8f * u, cx + 4.2f * u, shY + 10.6f * u);
                    g.DrawLine(thinStroke, cx - 7.8f * u, shY - 0.6f * u, cx + 2.0f * u, shY + 11.8f * u);
                }
                g.DrawLine(foldPen, cx - 12.5f * u, shY + 3.5f * u, cx - 15f * u, shY + 13f * u);
                g.DrawLine(foldPen, cx + 12.5f * u, shY + 3.5f * u, cx + 15f * u, shY + 13f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                return;

            case AvatarOutfitStyle.SailorCollar:
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 6.5f * u, shY - 0.5f * u), new PointF(cx, shY + 7.2f * u), new PointF(cx + 6.5f * u, shY - 0.5f * u)]);
                using (var colP = new GraphicsPath())
                {
                    colP.AddPolygon([new PointF(cx - 10.5f * u, shY - 0.4f * u), new PointF(cx, shY + 8.2f * u), new PointF(cx + 10.5f * u, shY - 0.4f * u), new PointF(cx + 15.2f * u, shY + 3.6f * u), new PointF(cx + 11.2f * u, shY + 9.2f * u), new PointF(cx, shY + 10.2f * u), new PointF(cx - 11.2f * u, shY + 9.2f * u), new PointF(cx - 15.2f * u, shY + 3.6f * u)]);
                    g.FillPath(UiPaintCache.Brush(trim), colP);
                    g.DrawPath(thinStroke, colP);
                }
                g.DrawLines(UiPaintCache.Pen(SwitcherPalette.BlendColor(main, Color.White, 0.25), MathF.Max(0.95f, 1.0f * u)), [new PointF(cx - 13.0f * u, shY + 3.8f * u), new PointF(cx - 10.0f * u, shY + 7.6f * u), new PointF(cx, shY + 8.5f * u), new PointF(cx + 10.0f * u, shY + 7.6f * u), new PointF(cx + 13.0f * u, shY + 3.8f * u)]);
                DrawMiniRibbonBow(g, cx, shY + 8.4f * u, 4.6f * u, SwitcherPalette.BlendColor(main, Color.Crimson, 0.35), Color.White);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                return;

            case AvatarOutfitStyle.HighCollarCoat:
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.4f, 1.6f * u)), cx, shY + 2f * u, cx, shY + 18f * u);
                g.DrawLine(foldPen, cx - 12f * u, shY + 3f * u, cx - 14.5f * u, shY + 13f * u);
                g.DrawLine(foldPen, cx + 12f * u, shY + 3f * u, cx + 14.5f * u, shY + 13f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                var collar = new RectangleF(cx - 8.2f * u, shY - 3.0f * u, 16.4f * u, 6.2f * u);
                g.FillRectangle(UiPaintCache.Brush(SwitcherPalette.BlendColor(main, Color.Black, 0.14)), collar);
                g.DrawRectangle(stroke, collar.X, collar.Y, collar.Width, collar.Height);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.2f, 1.3f * u)), cx, collar.Top + 0.5f * u, cx, collar.Bottom);
                return;

            case AvatarOutfitStyle.Hoodie:
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.1f, 1.25f * u), roundCap: true), cx - 3.6f * u, shY + 3.5f * u, cx - 3.8f * u, shY + 11.2f * u);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.1f, 1.25f * u), roundCap: true), cx + 3.6f * u, shY + 3.5f * u, cx + 3.8f * u, shY + 11.2f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(2.6f, 3.0f * u), roundCap: true), cx - 9.8f * u, shY - 2.6f * u, 19.6f * u, 8.6f * u, 8f, 164f);
                return;

            case AvatarOutfitStyle.ShirtAndTie:
                // Iconic Miku-grade silver-grey collared sleeveless shirt + crisp magenta/accent shoulder trim + bold necktie + tie clip!
                var isMikuPalette = main.R > 165 && main.G > 175 && main.B > 185 && trim.G > trim.R + 40;
                if (isMikuPalette)
                {
                    // Dark armhole accents on outer shoulders + magenta trim piping
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(30, 36, 48)), cx - 18.5f * u, shY + 1.5f * u, 7.5f * u, 14f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(30, 36, 48)), cx + 11.0f * u, shY + 1.5f * u, 7.5f * u, 14f * u);
                    g.DrawArc(UiPaintCache.Pen(Color.FromArgb(236, 72, 153), MathF.Max(1.1f, 1.2f * u)), cx - 14.5f * u, shY + 0.5f * u, 6.0f * u, 15f * u, -65f, 140f);
                    g.DrawArc(UiPaintCache.Pen(Color.FromArgb(236, 72, 153), MathF.Max(1.1f, 1.2f * u)), cx + 8.5f * u, shY + 0.5f * u, 6.0f * u, 15f * u, 105f, 140f);
                }
                // Shirt V-opening & folded collar flaps
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 5.2f * u, shY - 0.6f * u), new PointF(cx, shY + 6.4f * u), new PointF(cx + 5.2f * u, shY - 0.6f * u)]);
                // Necktie
                g.FillPolygon(UiPaintCache.Brush(trim), [
                    new PointF(cx - 1.6f * u, shY + 1.2f * u),
                    new PointF(cx + 1.6f * u, shY + 1.2f * u),
                    new PointF(cx + 2.8f * u, shY + 11.2f * u),
                    new PointF(cx, shY + 14.5f * u),
                    new PointF(cx - 2.8f * u, shY + 11.2f * u)
                ]);
                g.DrawPolygon(thinStroke, [
                    new PointF(cx - 1.6f * u, shY + 1.2f * u),
                    new PointF(cx + 1.6f * u, shY + 1.2f * u),
                    new PointF(cx + 2.8f * u, shY + 11.2f * u),
                    new PointF(cx, shY + 14.5f * u),
                    new PointF(cx - 2.8f * u, shY + 11.2f * u)
                ]);
                // Tie knot & clip
                g.FillPolygon(UiPaintCache.Brush(SwitcherPalette.BlendColor(trim, Color.Black, 0.16)), [new PointF(cx - 2.1f * u, shY + 0.6f * u), new PointF(cx + 2.1f * u, shY + 0.6f * u), new PointF(cx + 1.2f * u, shY + 3.0f * u), new PointF(cx - 1.2f * u, shY + 3.0f * u)]);
                if (isMikuPalette)
                    g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(30, 36, 48)), cx - 2.2f * u, shY + 6.8f * u, 4.4f * u, 1.3f * u);
                // Crisp folded collar lapels
                foreach (var s in new[] { -1f, 1f })
                {
                    PointF[] flap = [new(cx + s * 4.8f * u, shY - 0.8f * u), new(cx + s * 6.8f * u, shY + 3.2f * u), new(cx + s * 1.4f * u, shY + 2.6f * u)];
                    g.FillPolygon(UiPaintCache.Brush(Color.White), flap);
                    g.DrawPolygon(isMikuPalette ? UiPaintCache.Pen(Color.FromArgb(236, 72, 153), MathF.Max(0.85f, 0.9f * u)) : thinStroke, flap);
                }
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                return;

            case AvatarOutfitStyle.CozyScarf:
                g.FillRectangle(UiPaintCache.Brush(main), cx + 4.2f * u, shY + 3.0f * u, 5.4f * u, 13f * u);
                g.FillRectangle(UiPaintCache.Brush(trim), cx + 4.2f * u, shY + 9.2f * u, 5.4f * u, 1.8f * u);
                g.DrawRectangle(thinStroke, cx + 4.2f * u, shY + 3.0f * u, 5.4f * u, 13f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(cx - 11.8f * u, shY - 2.6f * u, 23.6f * u, 7.0f * u)), main, trim, Math.Max(2, (int)(3.2f * u)));
                g.FillRectangle(UiPaintCache.Brush(trim), cx - 11.2f * u, shY + 0.2f * u, 22.4f * u, 1.5f * u);
                return;

            case AvatarOutfitStyle.PirateVest:
                // Iconic Luffy open red cardigan coat + bare chest + X-shaped scar + 4 gold buttons + yellow waist sash!
                g.FillPolygon(UiPaintCache.Brush(skin), [
                    new PointF(cx - 4.4f * u, shY - 0.6f * u),
                    new PointF(cx + 4.4f * u, shY - 0.6f * u),
                    new PointF(cx + 5.8f * u, shY + 12.6f * u),
                    new PointF(cx - 5.8f * u, shY + 12.6f * u)
                ]);
                // Iconic X-shaped chest scar
                var scarP = UiPaintCache.Pen(Color.FromArgb(165, 168, 76, 62), MathF.Max(1.1f, 1.25f * u), roundCap: true);
                g.DrawLine(scarP, cx - 3.1f * u, shY + 3.6f * u, cx + 3.1f * u, shY + 8.6f * u);
                g.DrawLine(scarP, cx + 3.1f * u, shY + 3.6f * u, cx - 3.1f * u, shY + 8.6f * u);
                // Jacket inner edges
                g.DrawLine(thinStroke, cx - 4.4f * u, shY - 0.4f * u, cx - 5.8f * u, shY + 12.6f * u);
                g.DrawLine(thinStroke, cx + 4.4f * u, shY - 0.4f * u, cx + 5.8f * u, shY + 12.6f * u);
                // 4 gold buttons (2 per side)
                for (int i = 0; i < 2; i++)
                {
                    var by = shY + (3.2f + i * 4.4f) * u;
                    foreach (var s in new[] { -1f, 1f })
                    {
                        var bx = cx + s * (7.2f + i * 0.5f) * u;
                        g.FillEllipse(UiPaintCache.Brush(trim), bx - 1.3f * u, by - 1.3f * u, 2.6f * u, 2.6f * u);
                        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, 110, 16), 0.7f), bx - 1.3f * u, by - 1.3f * u, 2.6f * u, 2.6f * u);
                    }
                }
                // Yellow waist sash
                g.FillRectangle(UiPaintCache.Brush(trim), cx - r, shY + 11.8f * u, r * 2f, 4.4f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(160, 120, 16), MathF.Max(0.8f, 0.85f * u)), cx - r, shY + 11.8f * u, cx + r, shY + 11.8f * u);
                g.DrawLine(foldPen, cx - 12.5f * u, shY + 3.4f * u, cx - 14.5f * u, shY + 11.5f * u);
                g.DrawLine(foldPen, cx + 12.5f * u, shY + 3.4f * u, cx + 14.5f * u, shY + 11.5f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                return;

            case AvatarOutfitStyle.MechaCollar:
                var mp = UiPaintCache.Pen(trim, MathF.Max(1.6f, 1.8f * u), roundCap: true);
                g.DrawLines(mp, [new PointF(cx - 11f * u, shY + 1.5f * u), new PointF(cx - 6f * u, shY + 6.5f * u), new PointF(cx + 6f * u, shY + 6.5f * u), new PointF(cx + 11f * u, shY + 1.5f * u)]);
                g.FillEllipse(UiPaintCache.Brush(trim), cx - 2.2f * u, shY + 4.8f * u, 4.4f * u, 4.4f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                return;

            case AvatarOutfitStyle.RoyalCape:
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.8f, 2f * u)), cx - 7f * u, shY + 3.2f * u, cx + 7f * u, shY + 3.2f * u);
                g.FillEllipse(UiPaintCache.Brush(trim), cx - 8.5f * u, shY + 1.4f * u, 3.6f * u, 3.6f * u);
                g.FillEllipse(UiPaintCache.Brush(trim), cx + 4.9f * u, shY + 1.4f * u, 3.6f * u, 3.6f * u);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                return;

            default:
                DrawExtendedOutfit(g, cx, headCy, hr, r, u, shY, outfit, main, trim, skin, ink, ol);
                g.Restore(cs);
                g.DrawPath(stroke, torsoPath);
                DrawExtendedOutfitCollarOverlay(g, cx, headCy, hr, r, u, shY, outfit, main, trim, skin, ink, ol);
                return;
        }
    }

    private static void BuildFacePath(GraphicsPath facePath, float cx, float headCy, float hr, float u, AvatarFaceShape shape)
    {
        switch (shape)
        {
            case AvatarFaceShape.SoftOval:
                // Smooth anime soft oval with gentle cheek fullness and softly tapered chin (no plain egg!)
                AddAnimeJaw(facePath, cx, headCy, hr * 0.90f, hr * 0.98f, cheekBulge: 0.94f, jawY: 0.44f, chinW: 0.34f);
                break;
            case AvatarFaceShape.SharpAnime:
                // Crisp shonen jawline (Zoro, Gojo, Tanjiro, Kaito Kid)
                AddAnimeJaw(facePath, cx, headCy, hr * 0.92f, hr * 1.00f, cheekBulge: 0.89f, jawY: 0.42f, chinW: 0.24f);
                break;
            case AvatarFaceShape.PlumpMochi:
                facePath.AddEllipse(cx - hr * 1.06f, headCy - hr * 0.94f, hr * 2.12f, hr * 1.92f);
                break;
            case AvatarFaceShape.RoundChibi:
                // Lively anime chibi round face (Luffy, Naruto, SakuraBunny) with subtle rounded chin
                AddAnimeJaw(facePath, cx, headCy, hr * 0.95f, hr * 0.96f, cheekBulge: 0.98f, jawY: 0.48f, chinW: 0.42f);
                break;
            default:
                BuildExtendedFacePath(facePath, cx, headCy, hr, u, shape);
                break;
        }
    }

    private static void AddAnimeJaw(GraphicsPath p, float cx, float headCy, float rx, float ry, float cheekBulge, float jawY, float chinW)
    {
        var arcH = ry * 1.44f;
        var joinY = headCy - ry + arcH * 0.5f;
        p.AddArc(cx - rx, headCy - ry, rx * 2f, arcH, 180f, 180f);
        p.AddBezier(
            new PointF(cx + rx, joinY),
            new PointF(cx + rx * cheekBulge, headCy + ry * jawY),
            new PointF(cx + rx * chinW, headCy + ry * 0.95f),
            new PointF(cx, headCy + ry * 1.00f));
        p.AddBezier(
            new PointF(cx, headCy + ry * 1.00f),
            new PointF(cx - rx * chinW, headCy + ry * 0.95f),
            new PointF(cx - rx * cheekBulge, headCy + ry * jawY),
            new PointF(cx - rx, joinY));
        p.CloseFigure();
    }

    private static void DrawHeadAndEars(Graphics g, float cx, float headCy, float hr, float u, AvatarFaceShape shape, GraphicsPath facePath, bool pointedElf, Color skin, Color ink, float ol)
    {
        var skinOl = GetSkinOutlineColor(skin, ink);
        var stroke = UiPaintCache.Pen(skinOl, MathF.Max(0.95f, 1.12f * u * ol));
        var earCol = SwitcherPalette.BlendColor(skin, Color.FromArgb(186, 112, 88), 0.14);
        var earInnerPen = UiPaintCache.Pen(Color.FromArgb(115, skinOl), MathF.Max(0.65f, 0.72f * u * ol), roundCap: true);

        // Ears (omitted for PlumpMochi/FluffyDango mascot balls so they stay round and pure)
        if (shape is not (AvatarFaceShape.PlumpMochi or AvatarFaceShape.FluffyDango))
        {
            var er = hr * 0.21f;
            var earY = headCy + hr * 0.08f;
            foreach (var s in new[] { -1f, 1f })
            {
                var ex = cx + s * hr * 0.91f;
                if (pointedElf)
                {
                    // Iconic graceful long pointed anime elf ear (Frieren!)
                    using var ep = new GraphicsPath();
                    ep.AddBezier(
                        new PointF(ex - s * 1.2f * u, earY - er * 0.80f),
                        new PointF(ex + s * er * 1.05f, earY - er * 1.15f),
                        new PointF(ex + s * er * 2.15f, earY - er * 0.92f),
                        new PointF(ex + s * er * 2.80f, earY - er * 0.68f));
                    ep.AddBezier(
                        new PointF(ex + s * er * 2.80f, earY - er * 0.68f),
                        new PointF(ex + s * er * 1.78f, earY + er * 0.22f),
                        new PointF(ex + s * er * 0.62f, earY + er * 0.72f),
                        new PointF(ex - s * 0.8f * u, earY + er * 0.78f));
                    ep.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(earCol), ep);
                    g.DrawPath(stroke, ep);
                    g.DrawLine(earInnerPen, ex + s * er * 0.35f, earY - er * 0.18f, ex + s * er * 1.55f, earY - er * 0.38f);
                }
                else
                {
                    g.FillEllipse(UiPaintCache.Brush(earCol), ex - er * 0.68f, earY - er * 0.95f, er * 1.36f, er * 1.90f);
                    g.DrawEllipse(stroke, ex - er * 0.68f, earY - er * 0.95f, er * 1.36f, er * 1.90f);
                    g.DrawArc(earInnerPen, ex - er * 0.32f, earY - er * 0.42f, er * 0.64f, er * 0.86f, s > 0 ? -65f : 115f, 130f);
                }
            }
        }

        var skinShade = SwitcherPalette.BlendColor(skin, Color.FromArgb(196, 132, 106), 0.12);
        using (var fg = new LinearGradientBrush(new PointF(cx, headCy - hr), new PointF(cx, headCy + hr), skin, skinShade))
            g.FillPath(fg, facePath);
        g.DrawPath(stroke, facePath);

        // Subtle anime nose shadow tick on human faces (not mochi balls)
        if (shape is not (AvatarFaceShape.PlumpMochi or AvatarFaceShape.FluffyDango))
        {
            var ny = headCy + hr * 0.21f;
            var nosePen = UiPaintCache.Pen(Color.FromArgb(105, skinOl), MathF.Max(0.7f, 0.78f * u * ol), roundCap: true);
            g.DrawLine(nosePen, cx - 0.15f * u, ny - 0.75f * u, cx + 0.35f * u, ny + 0.65f * u);
        }

        DrawExtendedFaceOverlay(g, cx, headCy, hr, u, shape, skin, ink, ol);
    }

    private static void DrawEarAccessories(Graphics g, float cx, float headCy, float hr, float u, AvatarEarAccessoryStyle ea, Color col, Color ink, float ol)
    {
        if (ea == AvatarEarAccessoryStyle.None) return;
        var leftEarX = cx + hr * 0.97f;  // Character's left ear = viewer's right side!
        var rightEarX = cx - hr * 0.97f; // Character's right ear = viewer's left side
        var lobeY = headCy + hr * 0.24f;
        var darkGold = SwitcherPalette.BlendColor(col, Color.Black, 0.32);

        switch (ea)
        {
            case AvatarEarAccessoryStyle.ZoroThreeGold:
                // Iconic 3 golden teardrop pendants hanging cleanly from Zoro's left ear!
                for (var i = 0; i < 3; i++)
                {
                    var px = leftEarX - 0.9f * u + i * 1.75f * u;
                    var py = lobeY + 0.4f * u + i * 0.35f * u;
                    g.FillEllipse(UiPaintCache.Brush(col), px - 0.85f * u, py, 1.7f * u, 4.4f * u);
                    g.DrawEllipse(UiPaintCache.Pen(darkGold, MathF.Max(0.65f, 0.7f * u)), px - 0.85f * u, py, 1.7f * u, 4.4f * u);
                }
                break;

            case AvatarEarAccessoryStyle.DualGoldHoops:
                foreach (var ex in new[] { rightEarX, leftEarX })
                    g.DrawEllipse(UiPaintCache.Pen(col, MathF.Max(1.3f, 1.4f * u)), ex - 2.1f * u, lobeY, 4.2f * u, 4.2f * u);
                break;

            case AvatarEarAccessoryStyle.SilverStuds:
                foreach (var ex in new[] { rightEarX, leftEarX })
                    g.FillEllipse(UiPaintCache.Brush(col), ex - 1.5f * u, lobeY - 1.0f * u, 3.0f * u, 3.0f * u);
                break;

            case AvatarEarAccessoryStyle.StarDrops:
                foreach (var ex in new[] { rightEarX, leftEarX })
                    DrawFourStar(g, ex, lobeY + 3.0f * u, 3.0f * u, col);
                break;

            case AvatarEarAccessoryStyle.HanafudaCards:
                foreach (var ex in new[] { rightEarX, leftEarX })
                {
                    var card = new RectangleF(ex - 1.8f * u, lobeY + 0.5f * u, 3.6f * u, 6.2f * u);
                    g.FillRectangle(UiPaintCache.Brush(Color.White), card);
                    g.DrawRectangle(UiPaintCache.Pen(ink, MathF.Max(0.7f, 0.75f * u)), card.X, card.Y, card.Width, card.Height);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), ex - 1.1f * u, lobeY + 1.8f * u, 2.2f * u, 2.2f * u);
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(0.7f, 0.8f * u)), ex - 1.2f * u, lobeY + 5.2f * u, ex + 1.2f * u, lobeY + 5.2f * u);
                }
                break;

            case AvatarEarAccessoryStyle.PearlDrops:
                foreach (var ex in new[] { rightEarX, leftEarX })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(250, 248, 255)), ex - 1.8f * u, lobeY + 0.5f * u, 3.6f * u, 3.6f * u);
                    g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, col), MathF.Max(0.7f, 0.8f * u)), ex - 1.8f * u, lobeY + 0.5f * u, 3.6f * u, 3.6f * u);
                }
                break;

            case AvatarEarAccessoryStyle.CrossDrop:
                var cp = UiPaintCache.Pen(col, MathF.Max(1.3f, 1.4f * u * ol), roundCap: true);
                g.DrawLine(cp, leftEarX, lobeY, leftEarX, lobeY + 6.5f * u);
                g.DrawLine(cp, leftEarX - 2.3f * u, lobeY + 2.4f * u, leftEarX + 2.3f * u, lobeY + 2.4f * u);
                break;

            default:
                DrawExtendedEarAccessory(g, rightEarX, leftEarX, lobeY, hr, u, ea, col, ink, ol);
                break;
        }
    }

    // ==================== Blush, Eyes, Brows, Marks, Mouth ====================

    private static void DrawBlush(Graphics g, float cx, float headCy, float hr, float u, AvatarBlushStyle style, Color col, int alphaPct, float hoverT)
    {
        var a = Math.Clamp((int)MathF.Round((alphaPct / 100f) * 185f + hoverT * 40f), 10, 230);
        var c = Color.FromArgb(a, col);
        var bx = hr * 0.52f;
        var by = headCy + hr * 0.22f;

        switch (style)
        {
            case AvatarBlushStyle.SoftOval:
                var bw = hr * 0.28f;
                var bh = hr * 0.15f;
                g.FillEllipse(UiPaintCache.Brush(c), cx - bx - bw / 2f, by - bh / 2f, bw, bh);
                g.FillEllipse(UiPaintCache.Brush(c), cx + bx - bw / 2f, by - bh / 2f, bw, bh);
                break;

            case AvatarBlushStyle.AnimeSlash:
                var sp = UiPaintCache.Pen(c, MathF.Max(1.0f, 1.15f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                {
                    var sx = cx + s * bx;
                    for (var i = -1; i <= 1; i++)
                        g.DrawLine(sp, sx + i * 2.0f * u - 1.0f * u, by + 1.8f * u, sx + i * 2.0f * u + 1.0f * u, by - 1.8f * u);
                }
                break;

            case AvatarBlushStyle.RosyFlush:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a / 2, col)), cx - hr * 0.72f, by - hr * 0.12f, hr * 1.44f, hr * 0.26f);
                break;

            case AvatarBlushStyle.CuteHearts:
                foreach (var s in new[] { -1f, 1f })
                    DrawTinyHeart(g, cx + s * bx, by, 2.6f * u, c);
                break;

            case AvatarBlushStyle.Freckles:
                var fb = UiPaintCache.Brush(Color.FromArgb(Math.Min(230, a + 30), SwitcherPalette.BlendColor(col, Color.SaddleBrown, 0.55)));
                foreach (var s in new[] { -1f, 1f })
                {
                    var sx = cx + s * bx;
                    g.FillEllipse(fb, sx - 2.2f * u, by - 0.5f * u, 1.3f * u, 1.3f * u);
                    g.FillEllipse(fb, sx + 0.2f * u, by + 0.8f * u, 1.3f * u, 1.3f * u);
                    g.FillEllipse(fb, sx + 2.0f * u, by - 0.6f * u, 1.3f * u, 1.3f * u);
                }
                break;

            default:
                DrawExtendedBlush(g, cx, headCy, hr, u, bx, by, style, col, a, hoverT);
                break;
        }
    }

    private static void DrawBothEyes(Graphics g, float cx, float eyeY, float eyeDx, float hr, float u, AvatarEyeStyle style, AvatarEyeState state, Color iris, Color ink, float eyeScale, float ol, float blinkT)
    {
        // Note: viewer-left = character's RIGHT eye (-1), viewer-right = character's LEFT eye (+1)!
        if ((int)state >= 6)
        {
            DrawExtendedBothEyes(g, cx, eyeY, eyeDx, hr, u, style, state, iris, ink, eyeScale, ol, blinkT);
            return;
        }

        bool charRightClosed = state is AvatarEyeState.RightClosed or AvatarEyeState.BothClosed;
        bool charLeftClosed = state is AvatarEyeState.LeftClosed or AvatarEyeState.BothClosed;
        bool charRightWink = state == AvatarEyeState.RightWink;
        bool charLeftWink = state == AvatarEyeState.LeftWink;

        DrawSingleEye(g, cx - eyeDx, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, charRightClosed, charRightWink, blinkT);
        DrawSingleEye(g, cx + eyeDx, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, charLeftClosed, charLeftWink, blinkT);
    }

    private static void DrawSingleEye(Graphics g, float ex, float ey, int side, float hr, float u, AvatarEyeStyle style, Color iris, Color ink, float scale, float ol, bool forcedClosed, bool wink, float blinkT)
    {
        var ew = 5.8f * u * scale;
        var eh = 6.2f * u * scale;
        var p = UiPaintCache.Pen(ink, MathF.Max(1.35f, 1.65f * u * ol), roundCap: true);

        if (forcedClosed || blinkT > 0.60f)
        {
            // Clean closed line (slight serious curve for closed/scarred eye)
            g.DrawArc(p, ex - ew * 0.52f, ey - 1.2f * u, ew * 1.04f, 3.2f * u, 12f, 156f);
            return;
        }

        if (wink)
        {
            var wp = UiPaintCache.Pen(ink, MathF.Max(1.4f, 1.65f * u * ol), roundCap: true);
            g.DrawLines(wp, [new PointF(ex - side * ew * 0.45f, ey - 2.2f * u), new PointF(ex + side * ew * 0.35f, ey), new PointF(ex - side * ew * 0.45f, ey + 2.2f * u)]);
            return;
        }

        var openFactor = 1f - blinkT * 0.78f;
        switch (style)
        {
            case AvatarEyeStyle.SharpSwordsman:
                // Determined sharp anime eye (Zoro / shonen swordsman)
                var shH = MathF.Max(2f, eh * 0.68f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.54f, ey - shH / 2f, ew * 1.08f, shH);
                var irRx = ew * 0.28f;
                var irRy = MathF.Min(ew * 0.30f, shH * 0.45f);
                DrawAnimeIris(g, ex, ey, irRx, irRy, iris, ink, u, drawSmallSpark: true);
                // Sharp slanted top eyelid + crisp double-lid crease
                var topP = UiPaintCache.Pen(ink, MathF.Max(1.8f, 2.05f * u * ol), roundCap: true);
                g.DrawLine(topP, ex - side * ew * 0.54f, ey - shH * 0.32f, ex + side * ew * 0.58f, ey - shH * 0.56f);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(100, ink), MathF.Max(0.65f, 0.72f * u), roundCap: true), ex - side * ew * 0.36f, ey - shH * 0.58f, ex + side * ew * 0.38f, ey - shH * 0.74f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(165, ink), MathF.Max(0.8f, 0.9f * u * ol)), ex - ew * 0.44f, ey - shH * 0.32f, ew * 0.88f, shH * 0.84f, 15f, 150f);
                break;

            case AvatarEyeStyle.HappyCrescent:
                g.DrawArc(UiPaintCache.Pen(ink, MathF.Max(1.6f, 1.85f * u * ol), roundCap: true), ex - ew * 0.52f, ey - eh * 0.34f, ew * 1.04f, MathF.Max(1.5f, eh * 0.78f * openFactor), 192f, 156f);
                break;

            case AvatarEyeStyle.CoolHalfLid:
                var ch = MathF.Max(2f, eh * 0.56f * openFactor);
                g.FillRectangle(UiPaintCache.Brush(Color.White), ex - ew * 0.50f, ey - ch * 0.35f, ew, ch);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - ew * 0.28f, ey - ch * 0.32f, ew * 0.56f, ch * 0.90f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.14f, ey - ch * 0.16f, ew * 0.20f, ew * 0.20f);
                g.DrawLine(UiPaintCache.Pen(ink, MathF.Max(1.9f, 2.2f * u * ol), roundCap: true), ex - ew * 0.56f, ey - ch * 0.35f, ex + ew * 0.56f, ey - ch * 0.35f);
                break;

            case AvatarEyeStyle.StarryBig:
                var bh = MathF.Max(2f, eh * 1.14f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.56f, ey - bh / 2f, ew * 1.12f, bh);
                DrawAnimeIris(g, ex, ey, ew * 0.43f, bh * 0.44f, iris, ink, u, drawSmallSpark: false);
                DrawFourStar(g, ex + ew * 0.14f, ey + bh * 0.16f, ew * 0.22f, Color.White);
                g.DrawArc(UiPaintCache.Pen(ink, MathF.Max(1.85f, 2.1f * u * ol), roundCap: true), ex - ew * 0.58f, ey - bh * 0.52f, ew * 1.16f, bh * 0.88f, 194f, 152f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(95, ink), MathF.Max(0.65f, 0.7f * u)), ex - ew * 0.42f, ey - bh * 0.68f, ew * 0.84f, bh * 0.52f, 205f, 130f);
                break;

            case AvatarEyeStyle.TsundereCat:
                var th = MathF.Max(2f, eh * 0.88f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.54f, ey - th / 2f, ew * 1.08f, th);
                DrawAnimeIris(g, ex, ey, ew * 0.34f, th * 0.42f, iris, ink, u, slitPupil: true);
                g.DrawLine(UiPaintCache.Pen(ink, MathF.Max(1.8f, 2.0f * u * ol), roundCap: true), ex - side * ew * 0.52f, ey - th * 0.30f, ex + side * ew * 0.64f, ey - th * 0.56f);
                break;

            case AvatarEyeStyle.CuteDot:
                var dr = 2.4f * u * scale;
                g.FillEllipse(UiPaintCache.Brush(ink), ex - dr, ey - dr * openFactor, dr * 2f, MathF.Max(1.2f, dr * 2f * openFactor));
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - dr * 0.45f, ey - dr * 0.55f, dr * 0.7f, dr * 0.7f);
                break;

            case AvatarEyeStyle.GentleCurve:
                var gh = MathF.Max(2f, eh * 0.94f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.52f, ey - gh / 2f, ew * 1.04f, gh);
                DrawAnimeIris(g, ex, ey, ew * 0.40f, gh * 0.42f, iris, ink, u);
                g.DrawArc(UiPaintCache.Pen(ink, MathF.Max(1.55f, 1.75f * u * ol), roundCap: true), ex - ew * 0.54f, ey - gh * 0.48f, ew * 1.08f, gh * 0.85f, side < 0 ? 185f : 200f, 155f);
                break;

            case AvatarEyeStyle.HeartPupil:
                var hh = MathF.Max(2f, eh * 0.96f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - ew * 0.46f, ey - hh * 0.46f, ew * 0.92f, hh * 0.92f);
                DrawTinyHeart(g, ex, ey + 0.4f * u, ew * 0.30f, Color.FromArgb(255, 195, 220));
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.26f, ey - hh * 0.30f, ew * 0.24f, ew * 0.24f);
                break;

            case AvatarEyeStyle.SleepyDroop:
                g.DrawArc(UiPaintCache.Pen(ink, MathF.Max(1.5f, 1.7f * u * ol), roundCap: true), ex - ew * 0.50f, ey - 1.5f * u, ew, 4.2f * u, 20f, 140f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - ew * 0.22f, ey + 0.2f * u, ew * 0.44f, ew * 0.30f);
                break;

            case AvatarEyeStyle.SwirlDizzy:
                var sp = UiPaintCache.Pen(ink, MathF.Max(1.2f, 1.35f * u * ol), roundCap: true);
                g.DrawArc(sp, ex - ew * 0.48f, ey - eh * 0.48f, ew * 0.96f, eh * 0.96f, 0f, 300f);
                g.DrawArc(sp, ex - ew * 0.24f, ey - eh * 0.24f, ew * 0.48f, eh * 0.48f, 60f, 290f);
                break;

            case AvatarEyeStyle.SharinganRing:
                var sr = ew * 0.46f;
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(215, 32, 32)), ex - sr, ey - sr * openFactor, sr * 2f, MathF.Max(2f, sr * 2f * openFactor));
                g.DrawEllipse(UiPaintCache.Pen(ink, MathF.Max(1.1f, 1.2f * u)), ex - sr, ey - sr * openFactor, sr * 2f, MathF.Max(2f, sr * 2f * openFactor));
                g.DrawEllipse(UiPaintCache.Pen(ink, MathF.Max(0.8f, 0.85f * u)), ex - sr * 0.58f, ey - sr * 0.58f, sr * 1.16f, sr * 1.16f);
                g.FillEllipse(UiPaintCache.Brush(ink), ex - sr * 0.22f, ey - sr * 0.22f, sr * 0.44f, sr * 0.44f);
                break;

            case AvatarEyeStyle.FierceWhite:
                // Fierce sharp anime eye (e.g. Nezha vivid red-gold slit iris with crisp angled liner)
                var fh = MathF.Max(2f, eh * 0.72f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.54f, ey - fh / 2f, ew * 1.08f, fh);
                DrawAnimeIris(g, ex, ey, ew * 0.30f, fh * 0.44f, iris, ink, u, slitPupil: true);
                g.DrawLine(UiPaintCache.Pen(ink, MathF.Max(1.85f, 2.1f * u * ol), roundCap: true), ex - side * ew * 0.54f, ey - fh * 0.22f, ex + side * ew * 0.62f, ey - fh * 0.56f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(160, 127, 29, 29), MathF.Max(0.95f, 1.05f * u)), ex - ew * 0.48f, ey - fh * 0.26f, ew * 0.96f, fh * 0.80f, 15f, 150f);
                break;

            case AvatarEyeStyle.CrossStar:
                var cr = ew * 0.46f;
                g.FillEllipse(UiPaintCache.Brush(ink), ex - cr, ey - cr * openFactor, cr * 2f, MathF.Max(2f, cr * 2f * openFactor));
                DrawFourStar(g, ex, ey, cr * 0.88f, iris);
                break;

            case AvatarEyeStyle.SparkleRound:
                var rh = MathF.Max(2f, eh * 1.02f * openFactor);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.54f, ey - rh / 2f, ew * 1.08f, rh);
                // Detect soft pink (Nezuko) for extra luminous pink-to-pale-pink gradient!
                DrawAnimeIris(g, ex, ey, ew * 0.42f, rh * 0.44f, iris, ink, u);
                g.DrawArc(UiPaintCache.Pen(ink, MathF.Max(1.75f, 1.98f * u * ol), roundCap: true), ex - ew * 0.56f, ey - rh * 0.50f, ew * 1.12f, rh * 0.86f, 194f, 152f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(90, ink), MathF.Max(0.65f, 0.7f * u)), ex - ew * 0.40f, ey - rh * 0.66f, ew * 0.80f, rh * 0.48f, 205f, 130f);
                break;

            default:
                DrawExtendedSingleEye(g, ex, ey, side, ew, eh, openFactor, hr, u, style, iris, ink, scale, ol);
                break;
        }
    }

    private static void DrawAnimeIris(Graphics g, float ex, float ey, float rx, float ry, Color iris, Color ink, float u, bool slitPupil = false, bool drawSmallSpark = true)
    {
        if (rx < 0.8f || ry < 0.8f) return;
        var rect = new RectangleF(ex - rx, ey - ry, rx * 2f, ry * 2f);
        var topCol = SwitcherPalette.BlendColor(iris, Color.FromArgb(14, 16, 28), 0.42);
        var botCol = SwitcherPalette.BlendColor(iris, Color.White, 0.44);
        using (var grad = new LinearGradientBrush(new PointF(ex, rect.Top), new PointF(ex, rect.Bottom), topCol, botCol))
        {
            grad.InterpolationColors = new ColorBlend
            {
                Colors = [topCol, iris, botCol],
                Positions = [0f, 0.52f, 1f]
            };
            g.FillEllipse(grad, rect);
        }
        // Luminous lower crescent reflection
        var glowCol = Color.FromArgb(145, SwitcherPalette.BlendColor(iris, Color.White, 0.72));
        g.FillEllipse(UiPaintCache.Brush(glowCol), ex - rx * 0.64f, ey + ry * 0.14f, rx * 1.28f, ry * 0.64f);
        // Subtle outer iris rim
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(150, SwitcherPalette.BlendColor(iris, Color.Black, 0.55)), MathF.Max(0.55f, 0.62f * u)), rect);
        // Pupil
        var pupilCol = SwitcherPalette.BlendColor(iris, Color.Black, 0.72);
        if (slitPupil)
            g.FillEllipse(UiPaintCache.Brush(pupilCol), ex - rx * 0.18f, ey - ry * 0.60f, rx * 0.36f, ry * 1.18f);
        else
            g.FillEllipse(UiPaintCache.Brush(pupilCol), ex - rx * 0.42f, ey - ry * 0.40f, rx * 0.84f, ry * 0.80f);
        // Upper eyelid cast shadow
        using (var ip = new GraphicsPath())
        {
            ip.AddEllipse(rect);
            var st = g.Save();
            g.SetClip(ip, CombineMode.Intersect);
            g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(68, 15, 18, 36)), rect.Left, rect.Top, rect.Width, rect.Height * 0.34f);
            g.Restore(st);
        }
        // Dual asymmetric glossy catchlights
        var hiSz = MathF.Min(rx, ry) * 0.62f;
        g.FillEllipse(UiPaintCache.Brush(Color.White), ex - rx * 0.58f, ey - ry * 0.64f, hiSz * 1.10f, hiSz * 0.92f);
        if (drawSmallSpark)
        {
            var smSz = MathF.Min(rx, ry) * 0.28f;
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(235, Color.White)), ex + rx * 0.24f, ey + ry * 0.24f, smSz, smSz);
        }
    }

    private static void DrawEyebrows(Graphics g, float cx, float eyeY, float eyeDx, float hr, float u, AvatarBrowStyle style, Color col, float offY, float angleOffset, float thickScale)
    {
        var by = eyeY - hr * 0.28f + offY;
        var bw = 6.2f * u;
        var w = MathF.Max(1.2f, 1.85f * u * thickScale);

        foreach (var side in new[] { -1f, 1f })
        {
            var bx = cx + side * eyeDx;
            var st = g.Save();
            g.TranslateTransform(bx, by);
            // Positive BrowAngle tilts inner corners downward (more fierce/serious!)
            g.RotateTransform(side * (-angleOffset));
            var pen = UiPaintCache.Pen(col, w, roundCap: true);

            switch (style)
            {
                case AvatarBrowStyle.SharpSword:
                    g.DrawLines(UiPaintCache.Pen(col, w * 1.15f, roundCap: true), [new PointF(-side * bw * 0.52f, 1.2f * u), new PointF(side * bw * 0.12f, -0.5f * u), new PointF(side * bw * 0.56f, -1.6f * u)]);
                    break;
                case AvatarBrowStyle.ThickHero:
                    g.DrawLine(UiPaintCache.Pen(col, w * 1.55f, roundCap: true), -bw * 0.50f, 0f, bw * 0.50f, -side * 0.9f * u);
                    break;
                case AvatarBrowStyle.GentleArc:
                    g.DrawArc(pen, -bw * 0.52f, -1.4f * u, bw * 1.04f, 3.6f * u, 195f, 150f);
                    break;
                case AvatarBrowStyle.SoftDroop:
                    g.DrawLine(pen, -side * bw * 0.48f, -1.1f * u, side * bw * 0.48f, 1.3f * u);
                    break;
                case AvatarBrowStyle.CockyRaise:
                    if (side > 0) g.DrawArc(pen, -bw * 0.52f, -3.2f * u, bw * 1.04f, 4.2f * u, 195f, 150f);
                    else g.DrawLine(pen, -bw * 0.48f, 0.6f * u, bw * 0.48f, -0.2f * u);
                    break;
                case AvatarBrowStyle.FlatCool:
                    g.DrawLine(pen, -bw * 0.50f, 0f, bw * 0.50f, 0f);
                    break;
                case AvatarBrowStyle.AngryFurrow:
                    g.DrawLine(UiPaintCache.Pen(col, w * 1.2f, roundCap: true), -side * bw * 0.52f, 2.0f * u, side * bw * 0.52f, -1.6f * u);
                    break;
                case AvatarBrowStyle.CuteDot:
                    g.FillEllipse(UiPaintCache.Brush(col), -1.6f * u, -1.2f * u, 3.2f * u, 2.4f * u);
                    break;
                case AvatarBrowStyle.Lightning:
                    g.DrawLines(pen, [new PointF(-bw * 0.5f, 0.8f * u), new PointF(0f, -1.4f * u), new PointF(bw * 0.18f, 0.4f * u), new PointF(bw * 0.55f, -1.2f * u)]);
                    break;
                default:
                    DrawExtendedBrow(g, side, bw, w, u, style, col, pen);
                    break;
            }
            g.Restore(st);
        }
    }

    private static void DrawFaceMark(Graphics g, float cx, float headCy, float eyeY, float eyeDx, float hr, float u, AvatarMarkStyle mark, Color col, float scale, float ox, float oy, float ol)
    {
        var pen = UiPaintCache.Pen(col, MathF.Max(1.2f, 1.45f * u * ol), roundCap: true);
        var thinPen = UiPaintCache.Pen(col, MathF.Max(0.85f, 0.95f * u * ol), roundCap: true);
        switch (mark)
        {
            case AvatarMarkStyle.LeftEyeVerticalScar:
                // Zoro's iconic vertical scar slicing over his closed left eye (viewer's right side)!
                var sx = cx + eyeDx + ox;
                var sy = eyeY + oy;
                var len = 7.4f * u * scale;
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(80, col), MathF.Max(2.8f, 3.0f * u), roundCap: true), sx + 0.8f * u, sy - len, sx - 0.9f * u, sy + len * 0.92f);
                g.DrawLine(pen, sx + 0.8f * u, sy - len, sx - 0.9f * u, sy + len * 0.92f);
                break;

            case AvatarMarkStyle.RightEyeVerticalScar:
                var rx = cx - eyeDx + ox;
                var ry = eyeY + oy;
                var rlen = 7.4f * u * scale;
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(80, col), MathF.Max(2.8f, 3.0f * u), roundCap: true), rx - 0.8f * u, ry - rlen, rx + 0.9f * u, ry + rlen * 0.92f);
                g.DrawLine(pen, rx - 0.8f * u, ry - rlen, rx + 0.9f * u, ry + rlen * 0.92f);
                break;

            case AvatarMarkStyle.UnderEyeStitch:
                // Luffy-style curved stitch scar under left eye
                var lx = cx + eyeDx + ox;
                var ly = eyeY + 5.2f * u + oy;
                var w = 6.2f * u * scale;
                g.DrawArc(pen, lx - w / 2f, ly - 1.5f * u, w, 3.4f * u, 15f, 150f);
                g.DrawLine(thinPen, lx - w * 0.18f, ly - 0.5f * u, lx - w * 0.18f, ly + 2.4f * u);
                g.DrawLine(thinPen, lx + w * 0.18f, ly - 0.5f * u, lx + w * 0.18f, ly + 2.4f * u);
                break;

            case AvatarMarkStyle.CrossScar:
                var cxm = cx - eyeDx * 1.05f + ox;
                var cym = eyeY + 5.0f * u + oy;
                var cs = 3.2f * u * scale;
                g.DrawLine(pen, cxm - cs, cym - cs, cxm + cs, cym + cs);
                g.DrawLine(pen, cxm + cs, cym - cs, cxm - cs, cym + cs);
                break;

            case AvatarMarkStyle.CheekBandage:
                var st = g.Save();
                g.TranslateTransform(cx + eyeDx * 1.02f + ox, eyeY + 5.0f * u + oy);
                g.RotateTransform(-14f);
                var bw = 8.4f * u * scale;
                var bh = 3.6f * u * scale;
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(-bw / 2f, -bh / 2f, bw, bh)), Color.FromArgb(255, 244, 232), col, Math.Max(1, (int)(1.5f * u)));
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(245, 224, 200)), -bw * 0.22f, -bh * 0.36f, bw * 0.44f, bh * 0.72f);
                g.Restore(st);
                break;

            case AvatarMarkStyle.Whiskers:
                foreach (var s in new[] { -1f, 1f })
                {
                    var wx = cx + s * (eyeDx * 1.05f) + ox;
                    var wy = eyeY + 4.4f * u + oy;
                    for (var i = -1; i <= 1; i++)
                        g.DrawLine(thinPen, wx - s * 2.2f * u * scale, wy + i * 2.0f * u, wx + s * 3.0f * u * scale, wy + i * 2.4f * u);
                }
                break;

            case AvatarMarkStyle.ForeheadSeal:
                var fy = headCy - hr * 0.54f + oy;
                var fx = cx + ox;
                var d = 3.4f * u * scale;
                g.FillPolygon(UiPaintCache.Brush(col), [new PointF(fx, fy - d), new PointF(fx + d * 0.72f, fy), new PointF(fx, fy + d), new PointF(fx - d * 0.72f, fy)]);
                break;

            case AvatarMarkStyle.TearMole:
                g.FillEllipse(UiPaintCache.Brush(col), cx + eyeDx + 1.8f * u + ox, eyeY + 4.4f * u + oy, 1.9f * u * scale, 1.9f * u * scale);
                break;

            case AvatarMarkStyle.StarSticker:
                DrawFourStar(g, cx + eyeDx * 1.10f + ox, eyeY + 5.2f * u + oy, 3.2f * u * scale, col);
                break;

            case AvatarMarkStyle.HeartSticker:
                DrawTinyHeart(g, cx + eyeDx * 1.10f + ox, eyeY + 5.2f * u + oy, 3.0f * u * scale, col);
                break;

            case AvatarMarkStyle.LightningMark:
                var lmx = cx - eyeDx * 0.7f + ox;
                var lmy = headCy - hr * 0.58f + oy;
                g.DrawLines(pen, [new PointF(lmx, lmy - 3.6f * u * scale), new PointF(lmx - 1.8f * u * scale, lmy), new PointF(lmx + 1.2f * u * scale, lmy), new PointF(lmx - 0.8f * u * scale, lmy + 3.8f * u * scale)]);
                break;

            case AvatarMarkStyle.BattleScratch:
                var bx = cx - eyeDx * 0.95f + ox;
                var by = eyeY + 4.5f * u + oy;
                for (var i = 0; i < 3; i++)
                    g.DrawLine(thinPen, bx + i * 1.8f * u - 2f * u, by - 2.2f * u * scale, bx + i * 1.8f * u, by + 2.2f * u * scale);
                break;

            case AvatarMarkStyle.CyberCircuit:
                var cx1 = cx + eyeDx * 1.15f + ox;
                var cy1 = eyeY + 4.2f * u + oy;
                g.DrawLines(thinPen, [new PointF(cx1 + 3.5f * u * scale, cy1 - 1.5f * u), new PointF(cx1, cy1 - 1.5f * u), new PointF(cx1 - 2.2f * u * scale, cy1 + 1.8f * u)]);
                g.FillEllipse(UiPaintCache.Brush(col), cx1 - 3.2f * u * scale, cy1 + 1.0f * u, 2.0f * u, 2.0f * u);
                break;

            default:
                DrawExtendedFaceMark(g, cx, headCy, eyeY, eyeDx, hr, u, mark, col, scale, ox, oy, ol, pen, thinPen);
                break;
        }
    }

    private static void DrawMouth(Graphics g, float cx, float my, float hr, float u, AvatarMouthStyle style, Color ink, Color skin, float scale, float ol)
    {
        var p = UiPaintCache.Pen(ink, MathF.Max(1.25f, 1.45f * u * ol), roundCap: true);
        var w = 7.4f * u * scale;

        switch (style)
        {
            case AvatarMouthStyle.ConfidentGrin:
                // Smug anime grin (classic Zoro confidence!)
                using (var gp = new GraphicsPath())
                {
                    gp.AddArc(cx - w * 0.68f, my - 2.4f * u * scale, w * 1.36f, 6.2f * u * scale, 10f, 152f);
                    gp.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(Color.White), gp);
                    g.DrawPath(UiPaintCache.Pen(ink, MathF.Max(1.05f, 1.15f * u * ol), roundCap: true), gp);
                }
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(95, ink), MathF.Max(0.6f, 0.62f * u)), cx - w * 0.46f, my + 0.9f * u * scale, cx + w * 0.46f, my + 0.55f * u * scale);
                break;

            case AvatarMouthStyle.BiteSwordHilt:
                // Iconic Santoryu (Three-Sword Style) Wado Ichimonji white hilt held horizontally in mouth!
                var hiltW = 19f * u * scale;
                var hiltH = 3.8f * u * scale;
                var st = g.Save();
                g.TranslateTransform(cx, my);
                g.RotateTransform(-5f);
                // White hilt bar
                var hRect = new RectangleF(-hiltW * 0.52f, -hiltH / 2f, hiltW, hiltH);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(248, 250, 252)), hRect);
                g.DrawRectangle(UiPaintCache.Pen(ink, MathF.Max(0.95f, 1.05f * u)), hRect.X, hRect.Y, hRect.Width, hRect.Height);
                // Diamond wrap
                var dp = UiPaintCache.Pen(Color.FromArgb(145, ink), MathF.Max(0.7f, 0.75f * u));
                for (var i = -2; i <= 2; i++)
                    g.DrawLine(dp, i * 2.6f * u * scale - 1.2f * u, -hiltH / 2f, i * 2.6f * u * scale + 1.2f * u, hiltH / 2f);
                // Golden round tsuba on right + blade peek!
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), hiltW * 0.34f, -3.6f * u * scale, 3.0f * u * scale, 7.2f * u * scale);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, 80, 20), MathF.Max(0.8f, 0.85f * u)), hiltW * 0.34f, -3.6f * u * scale, 3.0f * u * scale, 7.2f * u * scale);
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(216, 228, 240)), [new PointF(hiltW * 0.48f, -1.6f * u * scale), new PointF(hiltW * 0.82f, -1.0f * u * scale), new PointF(hiltW * 0.48f, 1.5f * u * scale)]);
                g.Restore(st);
                break;

            case AvatarMouthStyle.CatOmega:
                var mw = 4.2f * u * scale;
                g.DrawArc(p, cx - mw, my - 1.4f * u * scale, mw, 3.8f * u * scale, 15f, 155f);
                g.DrawArc(p, cx, my - 1.4f * u * scale, mw, 3.8f * u * scale, 10f, 155f);
                break;

            case AvatarMouthStyle.HappyOpen:
                using (var hp = new GraphicsPath())
                {
                    hp.AddArc(cx - w * 0.62f, my - 2.6f * u * scale, w * 1.24f, 7.0f * u * scale, 0f, 180f);
                    hp.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(Color.FromArgb(208, 62, 82)), hp);
                    var stMouth = g.Save();
                    g.SetClip(hp, CombineMode.Intersect);
                    g.FillRectangle(UiPaintCache.Brush(Color.White), cx - w * 0.58f, my + 0.5f * u, w * 1.16f, 1.35f * u * scale);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(255, 148, 168)), cx - w * 0.34f, my + 2.2f * u * scale, w * 0.68f, 2.2f * u * scale);
                    g.Restore(stMouth);
                    g.DrawPath(p, hp);
                }
                break;

            case AvatarMouthStyle.SweetSmile:
                g.DrawArc(p, cx - w * 0.45f, my - 2.6f * u * scale, w * 0.90f, 4.6f * u * scale, 18f, 144f);
                break;

            case AvatarMouthStyle.CoolFlat:
                g.DrawLine(p, cx - w * 0.38f, my + 0.5f * u, cx + w * 0.38f, my + 0.2f * u);
                break;

            case AvatarMouthStyle.CuteFang:
                g.DrawArc(p, cx - w * 0.48f, my - 2.4f * u * scale, w * 0.96f, 4.6f * u * scale, 15f, 150f);
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx + w * 0.20f, my + 1.2f * u * scale), new PointF(cx + w * 0.36f, my + 1.0f * u * scale), new PointF(cx + w * 0.28f, my + 3.0f * u * scale)]);
                break;

            case AvatarMouthStyle.Pouty:
                g.DrawArc(p, cx - w * 0.32f, my, w * 0.64f, 3.2f * u * scale, 200f, 140f);
                break;

            case AvatarMouthStyle.TongueOut:
                g.DrawArc(p, cx - w * 0.48f, my - 2.4f * u * scale, w * 0.96f, 4.6f * u * scale, 15f, 150f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(251, 113, 133)), cx - 2.0f * u * scale, my + 1.1f * u * scale, 4.0f * u * scale, 3.4f * u * scale);
                g.DrawArc(p, cx - 2.0f * u * scale, my + 1.1f * u * scale, 4.0f * u * scale, 3.4f * u * scale, 0f, 180f);
                break;

            case AvatarMouthStyle.BiteBamboo:
                // Iconic green bamboo muzzle with red tie string!
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.3f, 1.4f * u)), cx - hr * 0.92f, my, cx + hr * 0.92f, my);
                var br = new RectangleF(cx - 7.5f * u * scale, my - 2.5f * u * scale, 15f * u * scale, 5.0f * u * scale);
                UiPaintCache.DrawRounded(g, Rectangle.Round(br), Color.FromArgb(74, 173, 82), Color.FromArgb(30, 88, 38), Math.Max(2, (int)(2f * u)));
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(140, 232, 148), MathF.Max(0.9f, 1f * u)), br.Left + 2f * u, br.Top + 1.4f * u, br.Right - 2f * u, br.Top + 1.4f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(30, 88, 38), MathF.Max(0.9f, 1f * u)), cx, br.Top, cx, br.Bottom);
                break;

            case AvatarMouthStyle.Lollipop:
                g.DrawArc(p, cx - w * 0.32f, my - 1.2f * u, w * 0.64f, 3.2f * u, 20f, 140f);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.2f, 1.3f * u), roundCap: true), cx + 1.5f * u, my + 0.8f * u, cx + 8.5f * u * scale, my + 4.2f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(244, 114, 182)), cx + 6.5f * u * scale, my + 2.0f * u * scale, 5.0f * u * scale, 5.0f * u * scale);
                break;

            case AvatarMouthStyle.SurprisedO:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(225, 92, 110)), cx - 2.1f * u * scale, my - 1.2f * u * scale, 4.2f * u * scale, 4.4f * u * scale);
                g.DrawEllipse(p, cx - 2.1f * u * scale, my - 1.2f * u * scale, 4.2f * u * scale, 4.4f * u * scale);
                break;

            case AvatarMouthStyle.BearSnout:
                g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(skin, Color.White, 0.55)), cx - 5.2f * u * scale, my - 2.6f * u * scale, 10.4f * u * scale, 6.8f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(ink), cx - 2.1f * u * scale, my - 1.6f * u * scale, 4.2f * u * scale, 2.8f * u * scale);
                g.DrawArc(p, cx - 3.2f * u * scale, my + 0.2f * u * scale, 3.2f * u * scale, 2.6f * u * scale, 10f, 160f);
                g.DrawArc(p, cx, my + 0.2f * u * scale, 3.2f * u * scale, 2.6f * u * scale, 10f, 160f);
                break;

            case AvatarMouthStyle.SeriousFrown:
                g.DrawArc(p, cx - w * 0.42f, my + 0.4f * u, w * 0.84f, 3.6f * u * scale, 200f, 140f);
                break;

            default:
                DrawExtendedMouth(g, cx, my, hr, u, w, style, ink, skin, scale, ol, p);
                break;
        }
    }

    // ==================== Front Hair / Bangs ====================

    private static void DrawFrontHair(Graphics g, float cx, float headCy, float hr, float u, AvatarFrontHairStyle style, Color hair, Color hi, Color ink, float ol, float offY)
    {
        var br = UiPaintCache.Brush(hair);
        var topY = headCy - hr * 1.08f + offY;
        var browY = headCy - hr * 0.26f + offY;

        using var p = new GraphicsPath();
        switch (style)
        {
            case AvatarFrontHairStyle.SpikyShort:
                // Iconic Zoro short spiky moss-green hair (tall crown spikes visible even with forehead bandana!)
                p.AddPolygon([
                    new PointF(cx - hr * 1.04f, headCy - hr * 0.08f + offY),
                    new PointF(cx - hr * 1.18f, headCy - hr * 0.54f + offY),
                    new PointF(cx - hr * 0.90f, topY - hr * 0.24f),
                    new PointF(cx - hr * 0.60f, topY - hr * 0.06f),
                    new PointF(cx - hr * 0.36f, topY - hr * 0.36f),
                    new PointF(cx - hr * 0.06f, topY - hr * 0.08f),
                    new PointF(cx + hr * 0.18f, topY - hr * 0.38f),
                    new PointF(cx + hr * 0.44f, topY - hr * 0.06f),
                    new PointF(cx + hr * 0.78f, topY - hr * 0.28f),
                    new PointF(cx + hr * 1.16f, headCy - hr * 0.54f + offY),
                    new PointF(cx + hr * 1.04f, headCy - hr * 0.08f + offY),
                    new PointF(cx + hr * 0.78f, browY - hr * 0.02f),
                    new PointF(cx + hr * 0.48f, browY - hr * 0.20f),
                    new PointF(cx + hr * 0.20f, browY + hr * 0.02f),
                    new PointF(cx - hr * 0.08f, browY - hr * 0.18f),
                    new PointF(cx - hr * 0.38f, browY + hr * 0.02f),
                    new PointF(cx - hr * 0.68f, browY - hr * 0.18f),
                    new PointF(cx - hr * 0.88f, browY)
                ]);
                break;

            case AvatarFrontHairStyle.SuperSpiky:
                // Iconic Gojo tall fluffy upward-swept white anime spikes (cleanly framed inside orb!)
                p.AddPolygon([
                    new PointF(cx - hr * 1.02f, headCy - hr * 0.08f + offY),
                    new PointF(cx - hr * 1.24f, topY + hr * 0.28f),
                    new PointF(cx - hr * 0.96f, topY + hr * 0.02f),
                    new PointF(cx - hr * 0.86f, topY - hr * 0.32f),
                    new PointF(cx - hr * 0.54f, topY - hr * 0.06f),
                    new PointF(cx - hr * 0.32f, topY - hr * 0.42f),
                    new PointF(cx - hr * 0.06f, topY - hr * 0.12f),
                    new PointF(cx + hr * 0.14f, topY - hr * 0.45f),
                    new PointF(cx + hr * 0.40f, topY - hr * 0.12f),
                    new PointF(cx + hr * 0.68f, topY - hr * 0.36f),
                    new PointF(cx + hr * 0.86f, topY - hr * 0.04f),
                    new PointF(cx + hr * 1.22f, topY + hr * 0.24f),
                    new PointF(cx + hr * 1.02f, headCy - hr * 0.08f + offY),
                    new PointF(cx + hr * 0.64f, browY - hr * 0.18f),
                    new PointF(cx + hr * 0.26f, browY - hr * 0.02f),
                    new PointF(cx - hr * 0.04f, browY - hr * 0.20f),
                    new PointF(cx - hr * 0.36f, browY - hr * 0.02f),
                    new PointF(cx - hr * 0.72f, browY - hr * 0.18f)
                ]);
                break;

            case AvatarFrontHairStyle.BluntBangs:
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.66f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.06f, topY + hr * 0.83f), new PointF(cx + hr * 1.06f, headCy + hr * 0.22f + offY), new PointF(cx + hr * 0.92f, headCy + hr * 0.36f + offY), new PointF(cx + hr * 0.78f, browY + hr * 0.08f));
                p.AddLine(cx + hr * 0.78f, browY + hr * 0.08f, cx + hr * 0.28f, browY + hr * 0.06f);
                p.AddLine(cx + hr * 0.28f, browY + hr * 0.06f, cx + hr * 0.18f, browY - hr * 0.06f);
                p.AddLine(cx + hr * 0.18f, browY - hr * 0.06f, cx + hr * 0.08f, browY + hr * 0.06f);
                p.AddLine(cx + hr * 0.08f, browY + hr * 0.06f, cx - hr * 0.26f, browY + hr * 0.06f);
                p.AddLine(cx - hr * 0.26f, browY + hr * 0.06f, cx - hr * 0.36f, browY - hr * 0.05f);
                p.AddLine(cx - hr * 0.36f, browY - hr * 0.05f, cx - hr * 0.44f, browY + hr * 0.06f);
                p.AddLine(cx - hr * 0.44f, browY + hr * 0.06f, cx - hr * 0.78f, browY + hr * 0.08f);
                p.AddBezier(new PointF(cx - hr * 0.78f, browY + hr * 0.08f), new PointF(cx - hr * 0.92f, headCy + hr * 0.36f + offY), new PointF(cx - hr * 1.06f, headCy + hr * 0.22f + offY), new PointF(cx - hr * 1.06f, topY + hr * 0.83f));
                p.CloseFigure();
                break;

            case AvatarFrontHairStyle.CenterPart:
            case AvatarFrontHairStyle.CurtainAir:
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.72f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.06f, topY + hr * 0.86f), new PointF(cx + hr * 1.08f, headCy + hr * 0.28f + offY), new PointF(cx + hr * 0.88f, headCy + hr * 0.48f + offY), new PointF(cx + hr * 0.72f, headCy + hr * 0.26f + offY));
                p.AddBezier(new PointF(cx + hr * 0.72f, headCy + hr * 0.26f + offY), new PointF(cx + hr * 0.56f, browY + hr * 0.04f), new PointF(cx + hr * 0.24f, topY + hr * 0.46f), new PointF(cx, topY + hr * 0.32f));
                p.AddBezier(new PointF(cx, topY + hr * 0.32f), new PointF(cx - hr * 0.24f, topY + hr * 0.46f), new PointF(cx - hr * 0.56f, browY + hr * 0.04f), new PointF(cx - hr * 0.72f, headCy + hr * 0.26f + offY));
                p.AddBezier(new PointF(cx - hr * 0.72f, headCy + hr * 0.26f + offY), new PointF(cx - hr * 0.88f, headCy + hr * 0.48f + offY), new PointF(cx - hr * 1.08f, headCy + hr * 0.28f + offY), new PointF(cx - hr * 1.06f, topY + hr * 0.86f));
                p.CloseFigure();
                break;

            case AvatarFrontHairStyle.SideSweep:
            case AvatarFrontHairStyle.EyeCoverLong:
                var dip = style == AvatarFrontHairStyle.EyeCoverLong ? hr * 0.56f : hr * 0.12f;
                p.AddArc(cx - hr * 1.05f, topY, hr * 2.10f, hr * 1.72f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.05f, headCy - hr * 0.10f + offY), new PointF(cx + hr * 0.72f, browY + dip), new PointF(cx - hr * 0.10f, browY + hr * 0.04f), new PointF(cx - hr * 1.05f, browY - hr * 0.08f));
                p.CloseFigure();
                break;

            case AvatarFrontHairStyle.HimeCut:
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.70f, 180f, 180f);
                p.AddLine(cx + hr * 1.06f, headCy + hr * 0.56f + offY, cx + hr * 0.78f, headCy + hr * 0.56f + offY);
                p.AddLine(cx + hr * 0.78f, headCy + hr * 0.56f + offY, cx + hr * 0.74f, browY + hr * 0.04f);
                p.AddLine(cx + hr * 0.74f, browY + hr * 0.04f, cx - hr * 0.74f, browY + hr * 0.04f);
                p.AddLine(cx - hr * 0.74f, browY + hr * 0.04f, cx - hr * 0.78f, headCy + hr * 0.56f + offY);
                p.AddLine(cx - hr * 0.78f, headCy + hr * 0.56f + offY, cx - hr * 1.06f, headCy + hr * 0.56f + offY);
                p.CloseFigure();
                break;

            case AvatarFrontHairStyle.SlickBack:
                // Swept-back spiky anime crown (Sukuna!) exposing full forehead for curse markings
                p.AddPolygon([
                    new PointF(cx - hr * 1.02f, headCy - hr * 0.18f + offY),
                    new PointF(cx - hr * 1.18f, topY + hr * 0.32f),
                    new PointF(cx - hr * 0.86f, topY - hr * 0.22f),
                    new PointF(cx - hr * 0.56f, topY + hr * 0.02f),
                    new PointF(cx - hr * 0.28f, topY - hr * 0.34f),
                    new PointF(cx, topY - hr * 0.08f),
                    new PointF(cx + hr * 0.28f, topY - hr * 0.34f),
                    new PointF(cx + hr * 0.56f, topY + hr * 0.02f),
                    new PointF(cx + hr * 0.86f, topY - hr * 0.22f),
                    new PointF(cx + hr * 1.18f, topY + hr * 0.32f),
                    new PointF(cx + hr * 1.02f, headCy - hr * 0.18f + offY),
                    new PointF(cx + hr * 0.78f, headCy - hr * 0.48f + offY),
                    new PointF(cx + hr * 0.36f, topY + hr * 0.36f),
                    new PointF(cx, topY + hr * 0.28f),
                    new PointF(cx - hr * 0.36f, topY + hr * 0.36f),
                    new PointF(cx - hr * 0.78f, headCy - hr * 0.48f + offY)
                ]);
                break;

            case AvatarFrontHairStyle.FluffyCurly:
                for (var i = -2; i <= 2; i++)
                    g.FillEllipse(br, cx + i * hr * 0.38f - hr * 0.28f, topY + MathF.Abs(i) * hr * 0.14f, hr * 0.56f, hr * 0.56f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(110, hi)), cx - hr * 0.38f, topY + hr * 0.16f, hr * 0.76f, hr * 0.20f);
                return;

            case AvatarFrontHairStyle.MessyShonen:
            case AvatarFrontHairStyle.AhogeShort:
            case AvatarFrontHairStyle.WolfMullet:
            case AvatarFrontHairStyle.TwinTufts:
            case AvatarFrontHairStyle.LightningStreak:
                // Single unified closed path (eliminates straight horizontal seam!) with airy parted center
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.72f, 180f, 180f);
                p.AddLines([
                    new PointF(cx + hr * 1.06f, topY + hr * 0.86f),
                    new PointF(cx + hr * 0.96f, headCy + hr * 0.06f + offY),
                    new PointF(cx + hr * 0.72f, browY + hr * 0.10f),
                    new PointF(cx + hr * 0.48f, browY - hr * 0.22f),
                    new PointF(cx + hr * 0.26f, browY + hr * 0.02f),
                    new PointF(cx, browY - hr * 0.34f),
                    new PointF(cx - hr * 0.26f, browY + hr * 0.02f),
                    new PointF(cx - hr * 0.48f, browY - hr * 0.22f),
                    new PointF(cx - hr * 0.72f, browY + hr * 0.10f),
                    new PointF(cx - hr * 0.96f, headCy + hr * 0.06f + offY),
                    new PointF(cx - hr * 1.06f, topY + hr * 0.86f)
                ]);
                p.CloseFigure();
                break;

            default:
                DrawExtendedFrontHair(g, cx, headCy, hr, u, topY, browY, style, hair, hi, ink, ol, offY);
                return;
        }

        DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);

        // Extra cute ahoge / twin tufts / lightning streak
        if (style == AvatarFrontHairStyle.AhogeShort)
            g.DrawArc(UiPaintCache.Pen(hair, MathF.Max(2.0f, 2.2f * u), roundCap: true), cx - 2f * u, topY - 5.5f * u, 7f * u, 8f * u, 175f, 125f);
        else if (style == AvatarFrontHairStyle.TwinTufts)
        {
            g.DrawArc(UiPaintCache.Pen(hair, MathF.Max(2f, 2.2f * u), roundCap: true), cx - 6f * u, topY - 4.5f * u, 6f * u, 7f * u, 190f, 110f);
            g.DrawArc(UiPaintCache.Pen(hair, MathF.Max(2f, 2.2f * u), roundCap: true), cx, topY - 4.5f * u, 6f * u, 7f * u, 240f, 110f);
        }
        else if (style == AvatarFrontHairStyle.LightningStreak)
        {
            g.DrawLines(UiPaintCache.Pen(hi, MathF.Max(2.2f, 2.5f * u), roundCap: true), [new PointF(cx - hr * 0.28f, topY + hr * 0.18f), new PointF(cx - hr * 0.04f, browY - hr * 0.02f), new PointF(cx - hr * 0.18f, browY + hr * 0.16f)]);
        }
    }

    // ==================== Eyewear & Headgear ====================

    private static void DrawEyewear(Graphics g, float cx, float eyeY, float eyeDx, float hr, float u, AvatarEyewearStyle style, Color col, Color trim, float ol)
    {
        var pen = UiPaintCache.Pen(col, MathF.Max(1.3f, 1.5f * u * ol), roundCap: true);
        switch (style)
        {
            case AvatarEyewearStyle.FullBlindfold:
                // Curved fitted black cloth blindfold (Gojo!) with subtle fabric sheen & fold lines
                using (var bfp = new GraphicsPath())
                {
                    bfp.AddBezier(
                        new PointF(cx - hr * 1.06f, eyeY - 4.4f * u),
                        new PointF(cx - hr * 0.38f, eyeY - 5.4f * u),
                        new PointF(cx + hr * 0.38f, eyeY - 5.4f * u),
                        new PointF(cx + hr * 1.06f, eyeY - 4.4f * u));
                    bfp.AddLine(cx + hr * 1.06f, eyeY - 4.4f * u, cx + hr * 1.04f, eyeY + 4.0f * u);
                    bfp.AddBezier(
                        new PointF(cx + hr * 1.04f, eyeY + 4.0f * u),
                        new PointF(cx + hr * 0.38f, eyeY + 5.0f * u),
                        new PointF(cx - hr * 0.38f, eyeY + 5.0f * u),
                        new PointF(cx - hr * 1.04f, eyeY + 4.0f * u));
                    bfp.CloseFigure();
                    using var bfg = new LinearGradientBrush(new PointF(cx, eyeY - 5.5f * u), new PointF(cx, eyeY + 5.0f * u),
                        SwitcherPalette.BlendColor(col, Color.White, 0.14), SwitcherPalette.BlendColor(col, Color.Black, 0.22));
                    g.FillPath(bfg, bfp);
                    g.DrawPath(UiPaintCache.Pen(Color.FromArgb(200, 10, 12, 20), MathF.Max(0.85f, 0.9f * u)), bfp);
                }
                g.DrawBezier(UiPaintCache.Pen(Color.FromArgb(60, Color.White), MathF.Max(0.85f, 0.95f * u), roundCap: true),
                    new PointF(cx - hr * 0.72f, eyeY - 2.6f * u), new PointF(cx - hr * 0.15f, eyeY - 3.3f * u), new PointF(cx + hr * 0.25f, eyeY - 3.2f * u), new PointF(cx + hr * 0.68f, eyeY - 2.5f * u));
                g.DrawBezier(UiPaintCache.Pen(Color.FromArgb(40, Color.White), MathF.Max(0.7f, 0.75f * u), roundCap: true),
                    new PointF(cx - hr * 0.56f, eyeY + 1.8f * u), new PointF(cx, eyeY + 2.4f * u), new PointF(cx + hr * 0.22f, eyeY + 2.2f * u), new PointF(cx + hr * 0.52f, eyeY + 1.5f * u));
                break;

            case AvatarEyewearStyle.LeftEyePatch:
            case AvatarEyewearStyle.RightEyePatch:
                var s = style == AvatarEyewearStyle.LeftEyePatch ? 1f : -1f;
                g.DrawLine(pen, cx - hr * 1.02f, eyeY - 4.0f * u * s, cx + hr * 1.02f, eyeY + 2.2f * u * s);
                g.FillEllipse(UiPaintCache.Brush(col), cx + s * eyeDx - 4.4f * u, eyeY - 3.8f * u, 8.8f * u, 7.6f * u);
                break;

            case AvatarEyewearStyle.CoolShades:
                g.DrawLine(pen, cx - hr * 0.96f, eyeY - 1.0f * u, cx + hr * 0.96f, eyeY - 1.0f * u);
                foreach (var side in new[] { -1f, 1f })
                {
                    var lr = Rectangle.Round(new RectangleF(cx + side * eyeDx - 5.2f * u, eyeY - 3.6f * u, 10.4f * u, 6.8f * u));
                    UiPaintCache.DrawRounded(g, lr, Color.FromArgb(228, col), trim, Math.Max(2, (int)(2.2f * u)));
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(120, Color.White), MathF.Max(1.1f, 1.2f * u)), lr.Left + 2f * u, lr.Top + 1.5f * u, lr.Left + 4.2f * u, lr.Bottom - 1.5f * u);
                }
                break;

            case AvatarEyewearStyle.RoundGlasses:
                g.DrawLine(pen, cx - eyeDx + 4.4f * u, eyeY, cx + eyeDx - 4.4f * u, eyeY);
                foreach (var side in new[] { -1f, 1f })
                {
                    var r = new RectangleF(cx + side * eyeDx - 4.6f * u, eyeY - 4.6f * u, 9.2f * u, 9.2f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(32, Color.White)), r);
                    g.DrawEllipse(pen, r);
                }
                break;

            case AvatarEyewearStyle.SquareGlasses:
                g.DrawLine(pen, cx - eyeDx + 4.8f * u, eyeY - 0.5f * u, cx + eyeDx - 4.8f * u, eyeY - 0.5f * u);
                foreach (var side in new[] { -1f, 1f })
                {
                    var lr = Rectangle.Round(new RectangleF(cx + side * eyeDx - 4.9f * u, eyeY - 3.8f * u, 9.8f * u, 7.6f * u));
                    UiPaintCache.DrawRounded(g, lr, Color.FromArgb(28, Color.White), col, Math.Max(1, (int)(2f * u)), MathF.Max(1.3f, 1.5f * u * ol));
                }
                break;

            case AvatarEyewearStyle.HalfRimGlasses:
                g.DrawLine(pen, cx - eyeDx + 4.6f * u, eyeY - 2.6f * u, cx + eyeDx - 4.6f * u, eyeY - 2.6f * u);
                foreach (var side in new[] { -1f, 1f })
                    g.DrawLine(UiPaintCache.Pen(col, MathF.Max(1.8f, 2.0f * u * ol), roundCap: true), cx + side * eyeDx - 4.8f * u, eyeY - 3.2f * u, cx + side * eyeDx + 4.8f * u, eyeY - 3.2f * u);
                break;

            case AvatarEyewearStyle.Monocle:
                var mr = new RectangleF(cx + eyeDx - 4.8f * u, eyeY - 4.8f * u, 9.6f * u, 9.6f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(35, Color.White)), mr);
                g.DrawEllipse(UiPaintCache.Pen(trim, MathF.Max(1.3f, 1.4f * u)), mr);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(0.8f, 0.9f * u)), mr.Right, eyeY + 2f * u, mr.Right + 2f * u, eyeY + 11f * u);
                break;

            case AvatarEyewearStyle.CyberVisor:
                var vr = Rectangle.Round(new RectangleF(cx - hr * 0.92f, eyeY - 4.0f * u, hr * 1.84f, 7.8f * u));
                UiPaintCache.DrawRounded(g, vr, Color.FromArgb(165, col), Color.FromArgb(235, SwitcherPalette.BlendColor(col, Color.White, 0.45)), Math.Max(2, (int)(3.4f * u)), MathF.Max(1.4f, 1.5f * u));
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(180, Color.White), MathF.Max(1.2f, 1.4f * u), roundCap: true), vr.Left + 4f * u, vr.Top + 2.2f * u, vr.Right - 6f * u, vr.Top + 2.2f * u);
                break;

            default:
                DrawExtendedEyewear(g, cx, eyeY, eyeDx, hr, u, style, col, trim, ol, pen);
                break;
        }
    }

    private static void DrawInlineHeadgear(Graphics g, float cx, float headCy, float hr, float u, AvatarHeadgearStyle hg, Color main, Color trim, Color ink, float ol, float offY)
    {
        switch (hg)
        {
            case AvatarHeadgearStyle.ForeheadBandana:
                // Iconic Zoro dark bandana wrapped snugly across the forehead, leaving his spiky moss-green top hair peeking above!
                var by = headCy - hr * 0.92f + offY;
                using (var bp = new GraphicsPath())
                {
                    bp.AddBezier(
                        new PointF(cx - hr * 1.06f, headCy - hr * 0.44f + offY),
                        new PointF(cx - hr * 0.36f, by + hr * 0.04f),
                        new PointF(cx + hr * 0.36f, by + hr * 0.04f),
                        new PointF(cx + hr * 1.06f, headCy - hr * 0.44f + offY));
                    bp.AddLine(cx + hr * 1.06f, headCy - hr * 0.44f + offY, cx + hr * 1.06f, headCy - hr * 0.32f + offY);
                    bp.AddBezier(
                        new PointF(cx + hr * 1.06f, headCy - hr * 0.32f + offY),
                        new PointF(cx + hr * 0.35f, headCy - hr * 0.46f + offY),
                        new PointF(cx - hr * 0.35f, headCy - hr * 0.46f + offY),
                        new PointF(cx - hr * 1.06f, headCy - hr * 0.32f + offY));
                    bp.CloseFigure();
                    using var bg = new LinearGradientBrush(new PointF(cx, by), new PointF(cx, headCy - hr * 0.30f + offY),
                        SwitcherPalette.BlendColor(main, Color.White, 0.10), SwitcherPalette.BlendColor(main, Color.Black, 0.20));
                    g.FillPath(bg, bp);
                    g.DrawPath(UiPaintCache.Pen(Color.FromArgb(200, ink), MathF.Max(0.9f, 1.0f * u * ol)), bp);
                }
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(95, trim), MathF.Max(0.95f, 1.05f * u), roundCap: true), cx - hr * 0.72f, by + hr * 0.22f, hr * 1.44f, hr * 0.30f, 195f, 150f);
                break;

            case AvatarHeadgearStyle.HeadGoggles:
                var gy = headCy - hr * 0.62f + offY;
                g.DrawLine(UiPaintCache.Pen(main, MathF.Max(2.2f, 2.5f * u)), cx - hr * 1.02f, gy, cx + hr * 1.02f, gy);
                foreach (var s in new[] { -1f, 1f })
                {
                    var gr = new RectangleF(cx + s * 4.8f * u - 3.8f * u, gy - 3.2f * u, 7.6f * u, 6.4f * u);
                    g.FillEllipse(UiPaintCache.Brush(trim), gr);
                    g.DrawEllipse(UiPaintCache.Pen(main, MathF.Max(1.4f, 1.6f * u)), gr);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(150, Color.White)), gr.X + 1.4f * u, gr.Y + 1.2f * u, 2.4f * u, 1.6f * u);
                }
                break;

            case AvatarHeadgearStyle.Headphones:
                g.DrawArc(UiPaintCache.Pen(main, MathF.Max(2.6f, 3.0f * u), roundCap: true), cx - hr * 1.06f, headCy - hr * 1.08f + offY, hr * 2.12f, hr * 1.80f, 192f, 156f);
                foreach (var s in new[] { -1f, 1f })
                {
                    var cup = Rectangle.Round(new RectangleF(cx + s * hr * 0.96f - 2.6f * u, headCy - 3.2f * u + offY, 5.2f * u, 9.2f * u));
                    UiPaintCache.DrawRounded(g, cup, main, trim, Math.Max(2, (int)(2.2f * u)), MathF.Max(1.2f, 1.4f * u));
                }
                break;

            default:
                DrawExtendedInlineHeadgear(g, cx, headCy, hr, u, hg, main, trim, ink, ol, offY);
                break;
        }
    }

    private static void DrawForegroundHeadgear(Graphics g, float cx, float headCy, float hr, float r, float u, AvatarHeadgearStyle hg, Color main, Color trim, Color ink, float ol, float hoverT, float offY)
    {
        var lift = hoverT * 1.2f * u;
        var stroke = UiPaintCache.Pen(Color.FromArgb(185, ink), MathF.Max(0.95f, 1.05f * u * ol));
        switch (hg)
        {
            case AvatarHeadgearStyle.ForeheadBandana:
                // Fluttering bandana knot & twin tails aligned with the forehead bandana band!
                var kx = cx - r * 0.82f;
                var ky = headCy - hr * 0.48f + offY;
                g.FillEllipse(UiPaintCache.Brush(main), kx - 2.6f * u, ky - 2.2f * u, 5.2f * u, 4.4f * u);
                using (var t1 = new GraphicsPath())
                {
                    t1.AddPolygon([new PointF(kx, ky), new PointF(kx - 7.5f * u, ky - (3.8f + hoverT * 2f) * u), new PointF(kx - 5.5f * u, ky + 0.5f * u)]);
                    t1.AddPolygon([new PointF(kx, ky + 1f * u), new PointF(kx - 8.2f * u, ky + (4.2f - hoverT * 1.5f) * u), new PointF(kx - 4.2f * u, ky + 4.8f * u)]);
                    g.FillPath(UiPaintCache.Brush(main), t1);
                    g.DrawPath(stroke, t1);
                }
                break;

            case AvatarHeadgearStyle.StrawHat:
                var sy = cyOfHat(headCy, hr, offY, lift);
                var brim = new RectangleF(cx - r * 1.12f, sy + 2.0f * u, r * 2.24f, 8.2f * u);
                var hatShade = SwitcherPalette.BlendColor(main, Color.FromArgb(148, 92, 20), 0.28);
                using (var bg = new LinearGradientBrush(new PointF(cx, brim.Top), new PointF(cx, brim.Bottom), main, hatShade))
                    g.FillEllipse(bg, brim);
                g.DrawEllipse(stroke, brim);
                // Dome with warm shading & subtle woven straw lines
                var dome = new RectangleF(cx - r * 0.62f, sy - 7.8f * u, r * 1.24f, 13.8f * u);
                using (var dg = new LinearGradientBrush(new PointF(cx, dome.Top), new PointF(cx, dome.Bottom), SwitcherPalette.BlendColor(main, Color.White, 0.16), hatShade))
                    g.FillPie(dg, dome.X, dome.Y, dome.Width, dome.Height, 180f, 180f);
                var weavePen = UiPaintCache.Pen(Color.FromArgb(72, 138, 82, 16), MathF.Max(0.65f, 0.7f * u));
                g.DrawArc(weavePen, cx - r * 0.44f, sy - 7.4f * u, r * 0.88f, 11.5f * u, 190f, 160f);
                g.DrawArc(weavePen, cx - r * 0.22f, sy - 7.6f * u, r * 0.44f, 11.2f * u, 195f, 150f);
                g.DrawArc(stroke, dome, 180f, 180f);
                // Iconic red ribbon band with slight curve
                using (var rp = new GraphicsPath())
                {
                    rp.AddArc(cx - r * 0.61f, sy - 1.4f * u, r * 1.22f, 4.0f * u, 180f, -180f);
                    rp.AddArc(cx - r * 0.61f, sy + 1.4f * u, r * 1.22f, 4.0f * u, 0f, 180f);
                    rp.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(trim), rp);
                }
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(140, 100, 12, 12), MathF.Max(0.75f, 0.8f * u)), cx - r * 0.61f, sy + 1.4f * u, r * 1.22f, 4.0f * u, 5f, 170f);
                break;

            case AvatarHeadgearStyle.RibbonBow:
                var rbx = cx + hr * 0.56f;
                var rby = headCy - hr * 0.78f + offY - lift;
                g.FillPolygon(UiPaintCache.Brush(main), [new PointF(rbx, rby), new PointF(rbx - 6.2f * u, rby - 3.8f * u), new PointF(rbx - 5.2f * u, rby + 3.2f * u)]);
                g.FillPolygon(UiPaintCache.Brush(main), [new PointF(rbx, rby), new PointF(rbx + 6.2f * u, rby - 3.8f * u), new PointF(rbx + 5.2f * u, rby + 3.2f * u)]);
                g.DrawPolygon(stroke, [new PointF(rbx, rby), new PointF(rbx - 6.2f * u, rby - 3.8f * u), new PointF(rbx - 5.2f * u, rby + 3.2f * u)]);
                g.DrawPolygon(stroke, [new PointF(rbx, rby), new PointF(rbx + 6.2f * u, rby - 3.8f * u), new PointF(rbx + 5.2f * u, rby + 3.2f * u)]);
                g.FillEllipse(UiPaintCache.Brush(trim), rbx - 2.0f * u, rby - 2.0f * u, 4.0f * u, 4.0f * u);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, ink), MathF.Max(0.7f, 0.75f * u)), rbx - 2.0f * u, rby - 2.0f * u, 4.0f * u, 4.0f * u);
                break;

            case AvatarHeadgearStyle.Beret:
                var by = headCy - hr * 1.14f + offY - lift;
                g.FillEllipse(UiPaintCache.Brush(main), cx - r * 0.84f, by, r * 1.68f, 11.5f * u);
                g.DrawEllipse(stroke, cx - r * 0.84f, by, r * 1.68f, 11.5f * u);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.6f, 1.8f * u), roundCap: true), cx, by, cx + 1.8f * u, by - 3.2f * u);
                break;

            case AvatarHeadgearStyle.WizardHat:
                var wy = headCy - hr * 0.86f + offY - lift;
                g.FillEllipse(UiPaintCache.Brush(main), cx - r * 1.10f, wy, r * 2.20f, 7.6f * u);
                using (var cone = new GraphicsPath())
                {
                    cone.AddPolygon([new PointF(cx - r * 0.62f, wy + 2.5f * u), new PointF(cx + r * 0.14f, wy - 16f * u), new PointF(cx + r * 0.62f, wy + 2.5f * u)]);
                    g.FillPath(UiPaintCache.Brush(main), cone);
                    g.DrawPath(stroke, cone);
                }
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(2.2f, 2.5f * u)), cx - r * 0.56f, wy + 1.2f * u, cx + r * 0.56f, wy + 1.2f * u);
                break;

            default:
                DrawExtendedForegroundHeadgear(g, cx, headCy, hr, r, u, hg, main, trim, ink, ol, hoverT, offY);
                break;
        }

        static float cyOfHat(float hCy, float hR, float oY, float l) => hCy - hR * 0.86f + oY - l;
    }

    // ==================== Outer Ring Styles ====================

    private static void DrawOuterQuotaRing(
        Graphics g, RectangleF orbRect, float r, float u, AvatarRingStyle style,
        double? quotaPct, Color ringColor, SwitcherPalette palette, bool healthy, bool busy, float hoverT, float busyAngleDeg)
    {
        var strokeW = MathF.Max(3.0f, 3.6f * u);
        var ringRect = RectangleF.Inflate(orbRect, -strokeW * 0.45f, -strokeW * 0.45f);
        var trackC = palette.IsDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(46, ringColor);

        if (style == AvatarRingStyle.CuteDashed)
            g.DrawEllipse(UiPaintCache.Pen(trackC, strokeW * 0.85f, DashStyle.Dash), ringRect);
        else
            g.DrawEllipse(UiPaintCache.Pen(trackC, strokeW), ringRect);

        var dash = style == AvatarRingStyle.CuteDashed ? DashStyle.Dash : DashStyle.Solid;
        if (busy)
        {
            g.DrawArc(UiPaintCache.Pen(Color.FromArgb(78, ringColor), strokeW + 2.8f, roundCap: true), ringRect, busyAngleDeg - 90f, 110f);
            g.DrawArc(UiPaintCache.Pen(ringColor, strokeW, dash, roundCap: true), ringRect, busyAngleDeg - 90f, 110f);
        }
        else
        {
            var pct = quotaPct.HasValue ? Math.Clamp(quotaPct.Value, 0.0, 100.0) : (healthy ? 100.0 : 22.0);
            if (pct > 0.5)
            {
                var sweep = (float)(360.0 * pct / 100.0);
                if (style == AvatarRingStyle.NeonGlow || hoverT > 0.05f)
                {
                    var glowA = style == AvatarRingStyle.NeonGlow ? (int)(92 + hoverT * 45) : (int)(74 * hoverT);
                    g.DrawArc(UiPaintCache.Pen(Color.FromArgb(glowA, ringColor), strokeW + 3.4f, roundCap: true), ringRect, -90f, sweep);
                }
                g.DrawArc(UiPaintCache.Pen(ringColor, strokeW, dash, roundCap: true), ringRect, -90f, sweep);
            }
        }

        if (style == AvatarRingStyle.DoubleTech)
        {
            var inner = RectangleF.Inflate(ringRect, -strokeW * 0.85f, -strokeW * 0.85f);
            g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(115, ringColor), MathF.Max(0.9f, 1.0f * u), DashStyle.Dot), inner);
        }
        else if (style == AvatarRingStyle.RoyalBadge)
        {
            DrawFourStar(g, orbRect.X + r, orbRect.Y + 1.2f * u, 3.2f * u, Color.White);
            DrawFourStar(g, orbRect.X + r, orbRect.Y + 1.2f * u, 2.2f * u, ringColor);
        }
        else if ((int)style >= 5)
        {
            DrawExtendedRingDecor(g, orbRect, ringRect, r, u, strokeW, style, ringColor, palette, hoverT);
        }
    }

    private static void DrawTinyHeart(Graphics g, float cx, float cy, float sz, Color c)
    {
        using var p = new GraphicsPath();
        p.AddBezier(new PointF(cx, cy + sz * 0.72f), new PointF(cx - sz * 1.15f, cy), new PointF(cx - sz * 0.65f, cy - sz * 0.95f), new PointF(cx, cy - sz * 0.22f));
        p.AddBezier(new PointF(cx, cy - sz * 0.22f), new PointF(cx + sz * 0.65f, cy - sz * 0.95f), new PointF(cx + sz * 1.15f, cy), new PointF(cx, cy + sz * 0.72f));
        p.CloseFigure();
        g.FillPath(UiPaintCache.Brush(c), p);
    }

    private static void DrawFlower(Graphics g, float cx, float cy, float radius, int petals, Color petalCol, Color centerCol)
    {
        var br = UiPaintCache.Brush(petalCol);
        var pr = radius * 0.52f;
        for (int i = 0; i < petals; i++)
        {
            var a = (i * 360f / petals - 90f) * MathF.PI / 180f;
            var px = cx + MathF.Cos(a) * radius * 0.55f;
            var py = cy + MathF.Sin(a) * radius * 0.55f;
            g.FillEllipse(br, px - pr, py - pr, pr * 2f, pr * 2f);
        }
        g.FillEllipse(UiPaintCache.Brush(centerCol), cx - radius * 0.32f, cy - radius * 0.32f, radius * 0.64f, radius * 0.64f);
    }

    private static void DrawButterfly(Graphics g, float cx, float cy, float sz, Color outer, Color inner, Color ink)
    {
        foreach (var s in new[] { -1f, 1f })
        {
            g.FillEllipse(UiPaintCache.Brush(outer), cx + (s < 0 ? -sz * 1.05f : sz * 0.05f), cy - sz * 0.72f, sz, sz * 0.80f);
            g.FillEllipse(UiPaintCache.Brush(inner), cx + (s < 0 ? -sz * 0.78f : sz * 0.08f), cy + sz * 0.02f, sz * 0.70f, sz * 0.58f);
            g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, ink), MathF.Max(0.7f, sz * 0.10f)), cx + (s < 0 ? -sz * 1.05f : sz * 0.05f), cy - sz * 0.72f, sz, sz * 0.80f);
        }
        g.FillEllipse(UiPaintCache.Brush(ink), cx - sz * 0.12f, cy - sz * 0.45f, sz * 0.24f, sz * 0.95f);
    }

    private static void DrawCrescent(Graphics g, float cx, float cy, float r, Color c, Color bgCut)
    {
        g.FillEllipse(UiPaintCache.Brush(c), cx - r, cy - r, r * 2f, r * 2f);
        g.FillEllipse(UiPaintCache.Brush(bgCut), cx - r * 0.35f, cy - r * 0.95f, r * 1.65f, r * 1.75f);
    }

    private static void DrawGemDiamond(Graphics g, float cx, float cy, float rx, float ry, Color c, Color border)
    {
        PointF[] pts = [new(cx, cy - ry), new(cx + rx, cy), new(cx, cy + ry), new(cx - rx, cy)];
        g.FillPolygon(UiPaintCache.Brush(c), pts);
        g.DrawPolygon(UiPaintCache.Pen(border, MathF.Max(0.75f, rx * 0.22f)), pts);
    }

    private static void DrawSnowflake(Graphics g, float cx, float cy, float r, Color c)
    {
        var p = UiPaintCache.Pen(c, MathF.Max(0.9f, r * 0.24f), roundCap: true);
        for (int i = 0; i < 3; i++)
        {
            var a = i * 60f * MathF.PI / 180f;
            var dx = MathF.Cos(a) * r;
            var dy = MathF.Sin(a) * r;
            g.DrawLine(p, cx - dx, cy - dy, cx + dx, cy + dy);
        }
        g.FillEllipse(UiPaintCache.Brush(Color.White), cx - r * 0.22f, cy - r * 0.22f, r * 0.44f, r * 0.44f);
    }

    private static void DrawMiniRibbonBow(Graphics g, float cx, float cy, float sz, Color main, Color center)
    {
        g.FillPolygon(UiPaintCache.Brush(main), [new PointF(cx, cy), new PointF(cx - sz, cy - sz * 0.58f), new PointF(cx - sz * 0.85f, cy + sz * 0.52f)]);
        g.FillPolygon(UiPaintCache.Brush(main), [new PointF(cx, cy), new PointF(cx + sz, cy - sz * 0.58f), new PointF(cx + sz * 0.85f, cy + sz * 0.52f)]);
        g.FillEllipse(UiPaintCache.Brush(center), cx - sz * 0.32f, cy - sz * 0.32f, sz * 0.64f, sz * 0.64f);
    }

    private static void DrawHairCrownFill(Graphics g, float cx, float topY, float browY, float hr, Color hair, Color hi, Color ink, float u, float ol, GraphicsPath p)
    {
        var bounds = p.GetBounds();
        if (bounds.Width > 0.5f && bounds.Height > 0.5f)
        {
            var topCol = SwitcherPalette.BlendColor(hair, Color.White, 0.08);
            var botCol = SwitcherPalette.BlendColor(hair, Color.Black, 0.16);
            using var grad = new LinearGradientBrush(new PointF(cx, bounds.Top - 1f), new PointF(cx, bounds.Bottom + 1f), topCol, botCol);
            g.FillPath(grad, p);
        }
        else
        {
            g.FillPath(UiPaintCache.Brush(hair), p);
        }

        // Sleek layered double anime angel-ring highlight clipped inside the hair silhouette
        var st = g.Save();
        g.SetClip(p, CombineMode.Intersect);
        var haloCol = SwitcherPalette.BlendColor(hair, Color.White, 0.48);
        if (Math.Max(hi.R, Math.Max(hi.G, hi.B)) - Math.Min(hi.R, Math.Min(hi.G, hi.B)) < 70 || (hair.R * 0.3 + hair.G * 0.59 + hair.B * 0.11) >= 65)
            haloCol = hi;
        var hiPen1 = UiPaintCache.Pen(Color.FromArgb(128, haloCol), MathF.Max(1.3f, 1.75f * u), roundCap: true);
        var hiPen2 = UiPaintCache.Pen(Color.FromArgb(85, Color.White), MathF.Max(0.75f, 0.95f * u), roundCap: true);
        g.DrawArc(hiPen1, cx - hr * 0.68f, topY + hr * 0.24f, hr * 1.36f, hr * 0.50f, 200f, 52f);
        g.DrawArc(hiPen1, cx - hr * 0.68f, topY + hr * 0.24f, hr * 1.36f, hr * 0.50f, 266f, 70f);
        g.DrawArc(hiPen2, cx - hr * 0.62f, topY + hr * 0.28f, hr * 1.24f, hr * 0.44f, 208f, 32f);
        g.DrawArc(hiPen2, cx - hr * 0.62f, topY + hr * 0.28f, hr * 1.24f, hr * 0.44f, 278f, 44f);
        g.Restore(st);

        g.DrawPath(UiPaintCache.Pen(GetHairOutlineColor(hair), MathF.Max(0.95f, 1.05f * u * ol), roundCap: true), p);
    }

    private static Color ParseHex(string? hex, Color fallback) =>
        SwitcherPalette.TryParseHexColor(hex, out var c) ? c : fallback;
}
