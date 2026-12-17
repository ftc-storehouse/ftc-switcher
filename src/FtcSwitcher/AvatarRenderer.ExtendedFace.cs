using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal static partial class AvatarRenderer
{
    // ==================== Extended Face Shapes (+16) ====================

    private static void BuildExtendedFacePath(GraphicsPath p, float cx, float headCy, float hr, float u, AvatarFaceShape shape)
    {
        switch (shape)
        {
            case AvatarFaceShape.MelonSeed:
                AddAnimeJaw(p, cx, headCy, hr * 0.88f, hr * 1.00f, 0.88f, 0.42f, 0.24f);
                break;
            case AvatarFaceShape.BabyChubby:
                AddAnimeJaw(p, cx, headCy, hr * 0.96f, hr * 0.94f, 1.05f, 0.56f, 0.44f);
                break;
            case AvatarFaceShape.CoolAngular:
                // Smooth slender angular anime jawline (Itachi, Levi, Sukuna — replaces rigid 7-edge polygon!)
                AddAnimeJaw(p, cx, headCy, hr * 0.88f, hr * 1.02f, 0.84f, 0.44f, 0.19f);
                break;
            case AvatarFaceShape.CatCheek:
                AddAnimeJaw(p, cx, headCy, hr * 0.95f, hr * 0.95f, 1.00f, 0.46f, 0.28f);
                break;
            case AvatarFaceShape.MatureElegant:
                AddAnimeJaw(p, cx, headCy, hr * 0.86f, hr * 1.03f, 0.85f, 0.42f, 0.21f);
                break;
            case AvatarFaceShape.AlmondSoft:
                AddAnimeJaw(p, cx, headCy, hr * 0.91f, hr * 0.98f, 0.93f, 0.44f, 0.30f);
                break;
            case AvatarFaceShape.MechaVisage:
                p.AddPolygon([
                    new PointF(cx - hr * 0.94f, headCy - hr * 0.32f), new PointF(cx - hr * 0.72f, headCy - hr * 0.94f),
                    new PointF(cx + hr * 0.72f, headCy - hr * 0.94f), new PointF(cx + hr * 0.94f, headCy - hr * 0.32f),
                    new PointF(cx + hr * 0.78f, headCy + hr * 0.56f), new PointF(cx + hr * 0.28f, headCy + hr * 0.98f),
                    new PointF(cx - hr * 0.28f, headCy + hr * 0.98f), new PointF(cx - hr * 0.78f, headCy + hr * 0.56f)
                ]);
                break;
            case AvatarFaceShape.DollPlush:
                AddAnimeJaw(p, cx, headCy, hr * 0.95f, hr * 0.94f, 0.99f, 0.48f, 0.35f);
                break;
            case AvatarFaceShape.FoxTapered:
                AddAnimeJaw(p, cx, headCy, hr * 0.90f, hr * 0.99f, 0.87f, 0.42f, 0.20f);
                break;
            case AvatarFaceShape.PuppyRound:
                AddAnimeJaw(p, cx, headCy, hr * 0.98f, hr * 0.94f, 1.02f, 0.52f, 0.44f);
                break;
            case AvatarFaceShape.GothicPointed:
                AddAnimeJaw(p, cx, headCy, hr * 0.85f, hr * 1.04f, 0.82f, 0.44f, 0.16f);
                break;
            case AvatarFaceShape.JadeGuofeng:
                AddAnimeJaw(p, cx, headCy, hr * 0.89f, hr * 1.01f, 0.87f, 0.44f, 0.22f);
                break;
            case AvatarFaceShape.HoloHex:
                p.AddPolygon([
                    new PointF(cx, headCy - hr * 1.00f), new PointF(cx + hr * 0.92f, headCy - hr * 0.50f),
                    new PointF(cx + hr * 0.92f, headCy + hr * 0.48f), new PointF(cx, headCy + hr * 1.00f),
                    new PointF(cx - hr * 0.92f, headCy + hr * 0.48f), new PointF(cx - hr * 0.92f, headCy - hr * 0.50f)
                ]);
                break;
            case AvatarFaceShape.RetroFilmSoft:
                AddAnimeJaw(p, cx, headCy, hr * 0.92f, hr * 0.97f, 0.94f, 0.46f, 0.32f);
                break;
            case AvatarFaceShape.FluffyDango:
                p.AddEllipse(cx - hr * 1.08f, headCy - hr * 0.90f, hr * 2.16f, hr * 1.86f);
                break;
            case AvatarFaceShape.StarDropFace:
            default:
                AddAnimeJaw(p, cx, headCy, hr * 0.92f, hr * 0.96f, 0.93f, 0.45f, 0.27f);
                break;
        }
    }

    private static void DrawExtendedFaceOverlay(Graphics g, float cx, float headCy, float hr, float u, AvatarFaceShape shape, Color skin, Color ink, float ol)
    {
        if (shape is AvatarFaceShape.MechaVisage or AvatarFaceShape.HoloHex)
        {
            var p = UiPaintCache.Pen(Color.FromArgb(85, 56, 189, 248), MathF.Max(0.8f, 0.9f * u));
            g.DrawLine(p, cx - hr * 0.62f, headCy + hr * 0.62f, cx - hr * 0.26f, headCy + hr * 0.82f);
            g.DrawLine(p, cx + hr * 0.62f, headCy + hr * 0.62f, cx + hr * 0.26f, headCy + hr * 0.82f);
        }
        else if (shape == AvatarFaceShape.DollPlush)
        {
            // Subtle porcelain cheek sheen
            var sheen = UiPaintCache.Brush(Color.FromArgb(65, Color.White));
            g.FillEllipse(sheen, cx - hr * 0.56f, headCy - hr * 0.42f, hr * 0.26f, hr * 0.16f);
        }
        else if (shape == AvatarFaceShape.RetroFilmSoft)
        {
            var nose = UiPaintCache.Brush(Color.FromArgb(55, ink));
            g.FillEllipse(nose, cx - 0.9f * u, headCy + hr * 0.16f, 1.8f * u, 1.2f * u);
        }
    }

    // ==================== Extended Eye States (+10) ====================

    private static void DrawExtendedBothEyes(Graphics g, float cx, float eyeY, float eyeDx, float hr, float u,
        AvatarEyeStyle style, AvatarEyeState state, Color iris, Color ink, float eyeScale, float ol, float blinkT)
    {
        var p = UiPaintCache.Pen(ink, MathF.Max(1.45f, 1.7f * u * ol), roundCap: true);
        switch (state)
        {
            case AvatarEyeState.LeftSquint:
                DrawSingleEye(g, cx - eyeDx, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                DrawSingleEye(g, cx + eyeDx, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, false, false, MathF.Max(blinkT, 0.48f));
                break;
            case AvatarEyeState.RightSquint:
                DrawSingleEye(g, cx - eyeDx, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, false, false, MathF.Max(blinkT, 0.48f));
                DrawSingleEye(g, cx + eyeDx, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                break;
            case AvatarEyeState.BothHappyClosed:
                var w = 6.2f * u * eyeScale;
                g.DrawArc(p, cx - eyeDx - w / 2f, eyeY - 2.4f * u, w, 5.2f * u, 195f, 150f);
                g.DrawArc(p, cx + eyeDx - w / 2f, eyeY - 2.4f * u, w, 5.2f * u, 195f, 150f);
                break;
            case AvatarEyeState.TsundereGlanceUp:
                DrawSingleEye(g, cx - eyeDx, eyeY - 1.2f * u, -1, hr, u, style, iris, ink, eyeScale * 0.94f, ol, false, false, blinkT);
                DrawSingleEye(g, cx + eyeDx, eyeY - 1.2f * u, +1, hr, u, style, iris, ink, eyeScale * 0.94f, ol, false, false, blinkT);
                g.DrawLine(p, cx - eyeDx - 3.6f * u, eyeY - 2.5f * u, cx - eyeDx + 3.6f * u, eyeY - 1.8f * u);
                g.DrawLine(p, cx + eyeDx - 3.6f * u, eyeY - 1.8f * u, cx + eyeDx + 3.6f * u, eyeY - 2.5f * u);
                break;
            case AvatarEyeState.ShyLookLeft:
                DrawSingleEye(g, cx - eyeDx - 1.4f * u, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                DrawSingleEye(g, cx + eyeDx - 1.4f * u, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                break;
            case AvatarEyeState.ShyLookRight:
                DrawSingleEye(g, cx - eyeDx + 1.4f * u, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                DrawSingleEye(g, cx + eyeDx + 1.4f * u, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                break;
            case AvatarEyeState.LeftStarWink:
                DrawSingleEye(g, cx - eyeDx, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                DrawFourStar(g, cx + eyeDx, eyeY, 3.6f * u * eyeScale, iris);
                break;
            case AvatarEyeState.RightStarWink:
                DrawFourStar(g, cx - eyeDx, eyeY, 3.6f * u * eyeScale, iris);
                DrawSingleEye(g, cx + eyeDx, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, false, false, blinkT);
                break;
            case AvatarEyeState.DrowsyHalfOpen:
                DrawSingleEye(g, cx - eyeDx, eyeY, -1, hr, u, style, iris, ink, eyeScale, ol, false, false, MathF.Max(blinkT, 0.42f));
                DrawSingleEye(g, cx + eyeDx, eyeY, +1, hr, u, style, iris, ink, eyeScale, ol, false, false, MathF.Max(blinkT, 0.42f));
                break;
            case AvatarEyeState.WideShocked:
                DrawSingleEye(g, cx - eyeDx, eyeY, -1, hr, u, style, iris, ink, eyeScale * 1.18f, ol, false, false, 0f);
                DrawSingleEye(g, cx + eyeDx, eyeY, +1, hr, u, style, iris, ink, eyeScale * 1.18f, ol, false, false, 0f);
                break;
        }
    }

    // ==================== Extended Eye Styles (+56) ====================

    private static void DrawExtendedSingleEye(Graphics g, float ex, float ey, int side, float ew, float eh, float openFactor,
        float hr, float u, AvatarEyeStyle style, Color iris, Color ink, float scale, float ol)
    {
        var h = MathF.Max(2f, eh * 0.96f * openFactor);
        var r = MathF.Min(ew * 0.48f, h * 0.49f);
        var topPen = UiPaintCache.Pen(ink, MathF.Max(1.6f, 1.85f * u * ol), roundCap: true);
        var thinInk = UiPaintCache.Pen(ink, MathF.Max(0.85f, 0.95f * u * ol), roundCap: true);

        void FillBaseSclera(Color bg, float wMul = 1.06f, float hMul = 1.0f) =>
            g.FillEllipse(UiPaintCache.Brush(bg), ex - ew * 0.5f * wMul, ey - h * 0.5f * hMul, ew * wMul, h * hMul);

        void DrawStandardLash(float slant = 0f) =>
            g.DrawArc(topPen, ex - ew * 0.56f, ey - h * 0.52f + slant, ew * 1.12f, h * 0.88f, 192f, 156f);

        switch (style)
        {
            case AvatarEyeStyle.MangekyoPinwheel:
                FillBaseSclera(Color.White, 1.08f, 0.72f);
                var mr = r * 0.86f;
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 26, 26)), ex - mr, ey - mr * 0.92f, mr * 2f, mr * 1.84f);
                g.DrawEllipse(thinInk, ex - mr, ey - mr * 0.92f, mr * 2f, mr * 1.84f);
                for (int i = 0; i < 3; i++)
                {
                    var a0 = (i * 120f - 90f) * MathF.PI / 180f;
                    var a1 = a0 + 0.55f;
                    g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(18, 18, 24)), [
                        new PointF(ex, ey),
                        new PointF(ex + MathF.Cos(a0) * mr * 0.92f, ey + MathF.Sin(a0) * mr * 0.86f),
                        new PointF(ex + MathF.Cos(a1) * mr * 0.62f, ey + MathF.Sin(a1) * mr * 0.58f)
                    ]);
                }
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 26, 26)), ex - mr * 0.24f, ey - mr * 0.24f, mr * 0.48f, mr * 0.48f);
                g.DrawLine(topPen, ex - side * ew * 0.54f, ey - h * 0.26f, ex + side * ew * 0.58f, ey - h * 0.40f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(145, ink), MathF.Max(0.75f, 0.8f * u)), ex - ew * 0.44f, ey - h * 0.20f, ew * 0.88f, h * 0.66f, 15f, 150f);
                break;

            case AvatarEyeStyle.MangekyoHexStar:
                FillBaseSclera(Color.White);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(210, 28, 36)), ex - r, ey - r, r * 2f, r * 2f);
                for (int i = 0; i < 6; i++)
                {
                    var a = i * 60f * MathF.PI / 180f;
                    g.DrawLine(thinInk, ex + MathF.Cos(a) * r * 0.92f, ey + MathF.Sin(a) * r * 0.92f,
                        ex + MathF.Cos(a + MathF.PI * 2f / 3f) * r * 0.92f, ey + MathF.Sin(a + MathF.PI * 2f / 3f) * r * 0.92f);
                }
                g.FillEllipse(UiPaintCache.Brush(ink), ex - r * 0.24f, ey - r * 0.24f, r * 0.48f, r * 0.48f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.RinneganRipple:
                FillBaseSclera(Color.FromArgb(206, 190, 232));
                g.DrawEllipse(thinInk, ex - r * 1.02f, ey - r * 1.02f, r * 2.04f, r * 2.04f);
                g.DrawEllipse(thinInk, ex - r * 0.68f, ey - r * 0.68f, r * 1.36f, r * 1.36f);
                g.DrawEllipse(thinInk, ex - r * 0.36f, ey - r * 0.36f, r * 0.72f, r * 0.72f);
                g.FillEllipse(UiPaintCache.Brush(ink), ex - r * 0.16f, ey - r * 0.16f, r * 0.32f, r * 0.32f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.ByakuganVeins:
                FillBaseSclera(Color.FromArgb(244, 240, 252));
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(180, 165, 200), MathF.Max(0.9f, 1f * u)), ex - r * 0.75f, ey - r * 0.75f, r * 1.50f, r * 1.50f);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(150, 140, 185), MathF.Max(0.8f, 0.85f * u)), ex - r * 0.32f, ey - r * 0.32f, r * 0.64f, r * 0.64f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.SixEyesNebula:
                FillBaseSclera(Color.White, 1.12f, 1.05f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(56, 189, 248)), ex - r, ey - r, r * 2f, r * 2f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(186, 230, 253)), ex - r * 0.72f, ey - r * 0.72f, r * 1.44f, r * 1.44f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(14, 165, 233)), ex - r * 0.42f, ey - r * 0.42f, r * 0.84f, r * 0.84f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.45f, ey - r * 0.50f, r * 0.55f, r * 0.55f);
                DrawFourStar(g, ex + r * 0.25f, ey + r * 0.22f, r * 0.45f, Color.White);
                // White Gojo eyelashes accent
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(235, 245, 255), MathF.Max(1.8f, 2.0f * u * ol), roundCap: true), ex - ew * 0.58f, ey - h * 0.54f, ew * 1.16f, h * 0.90f, 195f, 150f);
                break;

            case AvatarEyeStyle.HollowBlackGold:
                FillBaseSclera(Color.FromArgb(18, 20, 28));
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(250, 204, 21)), ex - r * 0.68f, ey - r * 0.68f, r * 1.36f, r * 1.36f);
                g.FillEllipse(UiPaintCache.Brush(ink), ex - r * 0.26f, ey - r * 0.26f, r * 0.52f, r * 0.52f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.TitanResolve:
                FillBaseSclera(Color.White, 1.08f, 0.76f);
                var tr = r * 0.78f;
                g.FillEllipse(UiPaintCache.Brush(iris), ex - tr, ey - tr, tr * 2f, tr * 2f);
                g.DrawEllipse(UiPaintCache.Pen(SwitcherPalette.BlendColor(iris, Color.White, 0.55), MathF.Max(0.8f, 0.9f * u)), ex - tr * 0.7f, ey - tr * 0.7f, tr * 1.4f, tr * 1.4f);
                g.FillEllipse(UiPaintCache.Brush(ink), ex - tr * 0.26f, ey - tr * 0.26f, tr * 0.52f, tr * 0.52f);
                g.DrawLine(topPen, ex - ew * 0.56f, ey - h * 0.36f, ex + ew * 0.56f, ey - h * 0.36f);
                break;

            case AvatarEyeStyle.UpperMoonKanji:
                FillBaseSclera(Color.FromArgb(254, 243, 199));
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r * 0.92f, ey - r * 0.92f, r * 1.84f, r * 1.84f);
                g.DrawLine(thinInk, ex - r * 0.45f, ey - r * 0.25f, ex + r * 0.45f, ey - r * 0.25f);
                g.DrawLine(thinInk, ex - r * 0.50f, ey + r * 0.25f, ex + r * 0.50f, ey + r * 0.25f);
                g.DrawLine(thinInk, ex, ey - r * 0.50f, ex, ey + r * 0.50f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.MakimaSpiralGold:
                FillBaseSclera(Color.White);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 190, 38)), ex - r, ey - r, r * 2f, r * 2f);
                var redRing = UiPaintCache.Pen(Color.FromArgb(185, 28, 28), MathF.Max(0.85f, 0.95f * u));
                g.DrawEllipse(redRing, ex - r * 0.85f, ey - r * 0.85f, r * 1.70f, r * 1.70f);
                g.DrawEllipse(redRing, ex - r * 0.52f, ey - r * 0.52f, r * 1.04f, r * 1.04f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(185, 28, 28)), ex - r * 0.20f, ey - r * 0.20f, r * 0.40f, r * 0.40f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.IdolTwinStar:
                FillBaseSclera(Color.White, 1.12f, 1.10f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(iris, Color.Black, 0.35)), ex - r * 0.72f, ey - r * 0.72f, r * 1.44f, r * 1.44f);
                DrawFourStar(g, ex, ey, r * 0.76f, Color.White);
                DrawFourStar(g, ex, ey, r * 0.42f, Color.FromArgb(253, 224, 71));
                DrawStandardLash();
                break;

            case AvatarEyeStyle.ElfEmeraldCalm:
                FillBaseSclera(Color.White, 1.06f, 0.72f);
                DrawAnimeIris(g, ex, ey + h * 0.02f, r * 0.84f, r * 0.72f, iris, ink, u);
                g.DrawLine(topPen, ex - side * ew * 0.54f, ey - h * 0.30f, ex + side * ew * 0.58f, ey - h * 0.36f);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(95, ink), MathF.Max(0.65f, 0.7f * u), roundCap: true), ex - ew * 0.36f, ey - h * 0.50f, ex + ew * 0.36f, ey - h * 0.50f);
                break;

            case AvatarEyeStyle.GeassSigil:
                FillBaseSclera(Color.White);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                var gp = UiPaintCache.Pen(Color.FromArgb(244, 63, 94), MathF.Max(1.1f, 1.2f * u), roundCap: true);
                g.DrawLines(gp, [new PointF(ex - r * 0.65f, ey - r * 0.25f), new PointF(ex, ey + r * 0.25f), new PointF(ex + r * 0.65f, ey - r * 0.25f)]);
                g.DrawLine(gp, ex, ey - r * 0.55f, ex, ey + r * 0.45f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.SukunaDoubleSlit:
                FillBaseSclera(Color.White, 1.10f, 0.62f);
                DrawAnimeIris(g, ex, ey, r * 0.66f, r * 0.58f, Color.FromArgb(220, 38, 38), ink, u, drawSmallSpark: false);
                g.DrawLine(topPen, ex - side * ew * 0.54f, ey - h * 0.22f, ex + side * ew * 0.60f, ey - h * 0.40f);
                // Iconic second smaller Sukuna eye tucked tightly beneath main eye
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - ew * 0.26f, ey + h * 0.30f, ew * 0.52f, h * 0.24f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), ex - 1.0f * u, ey + h * 0.34f, 2.0f * u, 1.5f * u);
                g.DrawArc(thinInk, ex - ew * 0.30f, ey + h * 0.26f, ew * 0.60f, h * 0.28f, 188f, 164f);
                break;

            case AvatarEyeStyle.AizenColdGaze:
            case AvatarEyeStyle.MinimalLineCool:
                FillBaseSclera(Color.White, 1.04f, 0.52f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r * 0.55f, ey - r * 0.45f, r * 1.10f, r * 0.90f);
                g.DrawLine(topPen, ex - ew * 0.54f, ey - h * 0.26f, ex + ew * 0.54f, ey - h * 0.26f);
                break;

            case AvatarEyeStyle.HakiFlashEye:
                FillBaseSclera(Color.White, 1.08f, 0.78f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(239, 68, 68)), ex - r * 0.85f, ey - r * 0.85f, r * 1.70f, r * 1.70f);
                DrawFourStar(g, ex, ey, r * 1.35f, Color.FromArgb(220, 239, 68, 68));
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.24f, ey - r * 0.24f, r * 0.48f, r * 0.48f);
                break;

            case AvatarEyeStyle.ChainsawJagged:
                FillBaseSclera(Color.White, 1.08f, 0.84f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r * 0.85f, ey - r * 0.85f, r * 1.70f, r * 1.70f);
                g.DrawEllipse(UiPaintCache.Pen(ink, MathF.Max(1.0f, 1.1f * u), DashStyle.Dot), ex - r * 0.55f, ey - r * 0.55f, r * 1.10f, r * 1.10f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.22f, ey - r * 0.22f, r * 0.44f, r * 0.44f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.VisionDiamond:
            case AvatarEyeStyle.FacetedDiamond:
                FillBaseSclera(Color.White, 1.08f, 1.02f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                DrawGemDiamond(g, ex, ey, r * 0.52f, r * 0.72f, SwitcherPalette.BlendColor(iris, Color.White, 0.65), Color.White);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.StellaronGold:
                FillBaseSclera(Color.White, 1.08f, 0.96f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 158, 11)), ex - r, ey - r, r * 2f, r * 2f);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(254, 240, 138), MathF.Max(1f, 1.1f * u)), ex - r * 0.74f, ey - r * 0.74f, r * 1.48f, r * 1.48f);
                DrawFourStar(g, ex, ey, r * 0.62f, Color.White);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.VocaloidTeal:
            case AvatarEyeStyle.MaidAquaSoft:
            case AvatarEyeStyle.GenkiDoubleSpark:
                FillBaseSclera(Color.White, 1.12f, 1.12f);
                DrawAnimeIris(g, ex, ey, r * 0.96f, r * 0.98f, iris, ink, u);
                DrawStandardLash();
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(95, ink), MathF.Max(0.65f, 0.7f * u)), ex - ew * 0.40f, ey - h * 0.66f, ew * 0.80f, h * 0.48f, 205f, 130f);
                break;

            case AvatarEyeStyle.ZeroTwoAllure:
            case AvatarEyeStyle.FoxUpturned:
                FillBaseSclera(Color.White, 1.12f, 0.84f);
                DrawAnimeIris(g, ex, ey, r * 0.80f, r * 0.78f, iris, ink, u);
                // Fixed mirrored upturned lash + iconic Zero Two crimson winged eyeliner!
                g.DrawLine(topPen, ex - side * ew * 0.52f, ey - h * 0.22f, ex + side * ew * 0.66f, ey - h * 0.52f);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(228, 34, 48), MathF.Max(1.35f, 1.55f * u), roundCap: true), ex + side * ew * 0.24f, ey - h * 0.34f, ex + side * ew * 0.78f, ey - h * 0.58f);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(195, 228, 34, 48), MathF.Max(0.95f, 1.05f * u), roundCap: true), ex + side * ew * 0.30f, ey + h * 0.28f, ex + side * ew * 0.66f, ey + h * 0.08f);
                break;

            case AvatarEyeStyle.AnyaSparkleShock:
                FillBaseSclera(Color.White, 1.14f, 1.12f);
                DrawAnimeIris(g, ex, ey, r * 0.94f, r * 0.94f, iris, ink, u, drawSmallSpark: false);
                DrawFourStar(g, ex - r * 0.34f, ey - r * 0.30f, r * 0.52f, Color.White);
                DrawFourStar(g, ex + r * 0.32f, ey + r * 0.26f, r * 0.34f, Color.FromArgb(254, 240, 138));
                DrawStandardLash();
                break;

            case AvatarEyeStyle.AssassinCrimson:
            case AvatarEyeStyle.KaguyaScarlet:
            case AvatarEyeStyle.KurapikaFlame:
                FillBaseSclera(Color.White, 1.10f, 0.86f);
                var crim = style == AvatarEyeStyle.KurapikaFlame ? Color.FromArgb(239, 68, 68) : iris;
                DrawAnimeIris(g, ex, ey, r * 0.86f, r * 0.86f, crim, ink, u);
                g.DrawLine(topPen, ex - side * ew * 0.54f, ey - h * 0.30f, ex + side * ew * 0.62f, ey - h * 0.48f);
                break;

            case AvatarEyeStyle.DollGlassGem:
            case AvatarEyeStyle.GlassMarble:
                FillBaseSclera(Color.White, 1.10f, 1.10f);
                DrawAnimeIris(g, ex, ey, r * 0.96f, r * 0.96f, iris, ink, u);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(145, Color.White), MathF.Max(0.75f, 0.85f * u)), ex - r * 0.68f, ey - r * 0.68f, r * 1.36f, r * 1.36f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.SesshomaruGold:
            case AvatarEyeStyle.InuyashaAmber:
            case AvatarEyeStyle.KilluaLightningCat:
            case AvatarEyeStyle.AmberCatSlit:
                FillBaseSclera(Color.White, 1.08f, 0.84f);
                DrawAnimeIris(g, ex, ey, r * 0.88f, r * 0.84f, iris, ink, u, slitPupil: true);
                g.DrawLine(topPen, ex - side * ew * 0.54f, ey - h * 0.32f, ex + side * ew * 0.62f, ey - h * 0.48f);
                break;

            case AvatarEyeStyle.HisokaPlayful:
                FillBaseSclera(Color.White, 1.06f, 0.62f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), ex - r * 0.72f, ey - r * 0.56f, r * 1.44f, r * 1.12f);
                g.FillEllipse(UiPaintCache.Brush(ink), ex - r * 0.20f, ey - r * 0.20f, r * 0.40f, r * 0.40f);
                g.DrawArc(topPen, ex - ew * 0.56f, ey - h * 0.32f, ew * 1.12f, h * 0.55f, 185f, 170f);
                break;

            case AvatarEyeStyle.PhoenixGuofeng:
                FillBaseSclera(Color.White, 1.14f, 0.66f);
                DrawAnimeIris(g, ex, ey, r * 0.74f, r * 0.62f, iris, ink, u);
                g.DrawLine(topPen, ex - side * ew * 0.50f, ey - h * 0.14f, ex + side * ew * 0.68f, ey - h * 0.48f);
                g.DrawArc(thinInk, ex - ew * 0.46f, ey - h * 0.20f, ew * 0.92f, h * 0.64f, 10f, 160f);
                break;

            case AvatarEyeStyle.PeachBlossomEye:
            case AvatarEyeStyle.PuppyDroopy:
                FillBaseSclera(Color.White, 1.08f, 0.98f);
                DrawAnimeIris(g, ex, ey, r * 0.88f, r * 0.90f, iris, ink, u);
                g.DrawArc(topPen, ex - ew * 0.54f, ey - h * 0.46f, ew * 1.08f, h * 0.88f, side < 0 ? 180f : 200f, 155f);
                break;

            case AvatarEyeStyle.GalaxyGradient:
            case AvatarEyeStyle.VaporwavePrism:
                FillBaseSclera(Color.White, 1.12f, 1.08f);
                var c1 = style == AvatarEyeStyle.VaporwavePrism ? Color.FromArgb(236, 72, 153) : Color.FromArgb(49, 46, 129);
                var c2 = style == AvatarEyeStyle.VaporwavePrism ? Color.FromArgb(34, 211, 238) : iris;
                using (var gg = new LinearGradientBrush(new PointF(ex - r, ey - r), new PointF(ex + r, ey + r), c1, c2))
                    g.FillEllipse(gg, ex - r, ey - r, r * 2f, r * 2f);
                DrawFourStar(g, ex - r * 0.28f, ey - r * 0.24f, r * 0.48f, Color.White);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex + r * 0.25f, ey + r * 0.22f, r * 0.28f, r * 0.28f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.ButterflyIris:
                FillBaseSclera(Color.White, 1.10f, 1.04f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                DrawButterfly(g, ex, ey, r * 0.65f, SwitcherPalette.BlendColor(iris, Color.White, 0.7), Color.White, ink);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.SnowflakeCrystal:
                FillBaseSclera(Color.White, 1.08f, 1.02f);
                g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(iris, Color.LightSkyBlue, 0.45)), ex - r, ey - r, r * 2f, r * 2f);
                DrawSnowflake(g, ex, ey, r * 0.72f, Color.White);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.SakuraPetalIris:
                FillBaseSclera(Color.White, 1.10f, 1.06f);
                DrawAnimeIris(g, ex, ey, r * 0.96f, r * 0.96f, iris, ink, u, drawSmallSpark: false);
                DrawFlower(g, ex, ey + r * 0.04f, r * 0.56f, 5, Color.FromArgb(235, 255, 228, 240), Color.White);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.CrescentMoonIris:
                FillBaseSclera(Color.White, 1.08f, 1.02f);
                g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(iris, Color.MidnightBlue, 0.55)), ex - r, ey - r, r * 2f, r * 2f);
                DrawCrescent(g, ex, ey, r * 0.64f, Color.FromArgb(254, 240, 138), SwitcherPalette.BlendColor(iris, Color.MidnightBlue, 0.55));
                DrawStandardLash();
                break;

            case AvatarEyeStyle.SolarHaloIris:
                FillBaseSclera(Color.White, 1.08f, 1.02f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(254, 240, 138), MathF.Max(1.2f, 1.4f * u)), ex - r * 0.58f, ey - r * 0.58f, r * 1.16f, r * 1.16f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.25f, ey - r * 0.25f, r * 0.50f, r * 0.50f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.PixelBlock8Bit:
                var ps = r * 1.6f;
                g.FillRectangle(UiPaintCache.Brush(ink), ex - ps / 2f, ey - ps / 2f, ps, ps);
                g.FillRectangle(UiPaintCache.Brush(iris), ex - ps * 0.36f, ey - ps * 0.36f, ps * 0.72f, ps * 0.72f);
                g.FillRectangle(UiPaintCache.Brush(Color.White), ex - ps * 0.32f, ey - ps * 0.32f, ps * 0.32f, ps * 0.32f);
                break;

            case AvatarEyeStyle.DeadFishBored:
                // Iconic Levi bored narrow steel-grey eye + subtle under-eye shadow
                FillBaseSclera(Color.White, 1.08f, 0.56f);
                DrawAnimeIris(g, ex, ey + h * 0.02f, r * 0.54f, r * 0.44f, iris, ink, u, drawSmallSpark: false);
                g.DrawLine(topPen, ex - ew * 0.58f, ey - h * 0.26f, ex + ew * 0.58f, ey - h * 0.26f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(72, 100, 116, 139), MathF.Max(0.75f, 0.85f * u), roundCap: true), ex - ew * 0.42f, ey + h * 0.16f, ew * 0.84f, h * 0.44f, 15f, 150f);
                break;

            case AvatarEyeStyle.TearyWatery:
                FillBaseSclera(Color.White, 1.10f, 1.06f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(200, 186, 230, 253)), ex - r * 0.75f, ey + r * 0.28f, r * 1.50f, r * 0.65f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.50f, ey - r * 0.52f, r * 0.55f, r * 0.55f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 125, 211, 252)), ex + side * r * 0.65f, ey + r * 0.42f, r * 0.52f, r * 0.68f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.RetroHalftone:
                FillBaseSclera(Color.White);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(140, Color.White)), ex + dx * r * 0.42f - 0.5f * u, ey + dy * r * 0.42f - 0.5f * u, 1.0f * u, 1.0f * u);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.CyberReticle:
                FillBaseSclera(Color.FromArgb(15, 23, 42));
                var cp = UiPaintCache.Pen(iris, MathF.Max(1.0f, 1.1f * u));
                g.DrawEllipse(cp, ex - r * 0.88f, ey - r * 0.88f, r * 1.76f, r * 1.76f);
                g.DrawLine(cp, ex - r * 1.05f, ey, ex + r * 1.05f, ey);
                g.DrawLine(cp, ex, ey - r * 1.05f, ex, ey + r * 1.05f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.22f, ey - r * 0.22f, r * 0.44f, r * 0.44f);
                break;

            case AvatarEyeStyle.HollowDarkVoid:
                FillBaseSclera(Color.White, 1.06f, 0.96f);
                g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(iris, Color.Black, 0.72)), ex - r, ey - r, r * 2f, r * 2f);
                g.FillEllipse(UiPaintCache.Brush(Color.Black), ex - r * 0.55f, ey - r * 0.55f, r * 1.10f, r * 1.10f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.HolyGoldStigma:
                FillBaseSclera(Color.White);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(245, 190, 38)), ex - r, ey - r, r * 2f, r * 2f);
                var hp = UiPaintCache.Pen(Color.White, MathF.Max(1.2f, 1.4f * u), roundCap: true);
                g.DrawLine(hp, ex, ey - r * 0.72f, ex, ey + r * 0.72f);
                g.DrawLine(hp, ex - r * 0.56f, ey - r * 0.14f, ex + r * 0.56f, ey - r * 0.14f);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.DualHeartSweet:
                FillBaseSclera(Color.White, 1.12f, 1.08f);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                DrawTinyHeart(g, ex - r * 0.22f, ey - r * 0.10f, r * 0.46f, Color.FromArgb(255, 210, 232));
                DrawTinyHeart(g, ex + r * 0.28f, ey + r * 0.24f, r * 0.30f, Color.White);
                DrawStandardLash();
                break;

            case AvatarEyeStyle.HeterochromiaBlueGold:
            case AvatarEyeStyle.HeterochromiaRedBlue:
                FillBaseSclera(Color.White, 1.10f, 1.06f);
                var hCol = style == AvatarEyeStyle.HeterochromiaBlueGold
                    ? (side < 0 ? Color.FromArgb(37, 99, 235) : Color.FromArgb(234, 179, 8))
                    : (side < 0 ? Color.FromArgb(220, 38, 38) : Color.FromArgb(14, 165, 233));
                g.FillEllipse(UiPaintCache.Brush(hCol), ex - r, ey - r, r * 2f, r * 2f);
                g.FillEllipse(UiPaintCache.Brush(SwitcherPalette.BlendColor(hCol, Color.Black, 0.45)), ex - r * 0.36f, ey - r * 0.36f, r * 0.72f, r * 0.72f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.46f, ey - r * 0.48f, r * 0.46f, r * 0.46f);
                DrawStandardLash();
                break;

            default:
                FillBaseSclera(Color.White);
                g.FillEllipse(UiPaintCache.Brush(iris), ex - r, ey - r, r * 2f, r * 2f);
                g.FillEllipse(UiPaintCache.Brush(Color.White), ex - r * 0.4f, ey - r * 0.4f, r * 0.4f, r * 0.4f);
                DrawStandardLash();
                break;
        }
    }

    // ==================== Extended Brows (+26) ====================

    private static void DrawExtendedBrow(Graphics g, float side, float bw, float w, float u, AvatarBrowStyle style, Color col, Pen pen)
    {
        switch (style)
        {
            case AvatarBrowStyle.SlitLeftCool:
                if (side > 0) { g.DrawLine(pen, -bw * 0.50f, 0.2f * u, -bw * 0.05f, -0.2f * u); g.DrawLine(pen, bw * 0.16f, -0.4f * u, bw * 0.52f, -0.8f * u); }
                else g.DrawLine(pen, -bw * 0.50f, 0.2f * u, bw * 0.50f, -0.5f * u);
                break;
            case AvatarBrowStyle.SlitRightCool:
                if (side < 0) { g.DrawLine(pen, -bw * 0.50f, -0.6f * u, -bw * 0.14f, -0.3f * u); g.DrawLine(pen, bw * 0.08f, -0.1f * u, bw * 0.50f, 0.2f * u); }
                else g.DrawLine(pen, -bw * 0.50f, -0.5f * u, bw * 0.50f, 0.2f * u);
                break;
            case AvatarBrowStyle.SlitBothCool:
                g.DrawLine(pen, -bw * 0.52f, 0.1f * u, -bw * 0.08f, -0.2f * u);
                g.DrawLine(pen, bw * 0.14f, -0.4f * u, bw * 0.52f, -0.7f * u);
                break;
            case AvatarBrowStyle.WillowGuofeng:
                g.DrawArc(UiPaintCache.Pen(col, MathF.Max(0.9f, w * 0.62f), roundCap: true), -bw * 0.56f, -1.6f * u, bw * 1.12f, 3.8f * u, 192f, 156f);
                break;
            case AvatarBrowStyle.DistantMountain:
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(190, col), MathF.Max(0.9f, w * 0.72f), roundCap: true), -bw * 0.54f, -0.9f * u, bw * 1.08f, 2.4f * u, 198f, 144f);
                break;
            case AvatarBrowStyle.FlyingSwordHero:
                g.DrawLines(UiPaintCache.Pen(col, w * 1.25f, roundCap: true), [new PointF(-side * bw * 0.54f, 1.4f * u), new PointF(side * bw * 0.20f, -0.8f * u), new PointF(side * bw * 0.64f, -2.4f * u)]);
                break;
            case AvatarBrowStyle.PirateBold:
                g.DrawLine(UiPaintCache.Pen(col, w * 1.75f, roundCap: true), -side * bw * 0.52f, 1.0f * u, side * bw * 0.56f, -1.2f * u);
                break;
            case AvatarBrowStyle.GentleThick:
                g.DrawArc(UiPaintCache.Pen(col, w * 1.45f, roundCap: true), -bw * 0.52f, -1.2f * u, bw * 1.04f, 3.4f * u, 195f, 150f);
                break;
            case AvatarBrowStyle.UltraThickChibi:
                g.DrawLine(UiPaintCache.Pen(col, w * 2.35f, roundCap: true), -bw * 0.48f, -0.2f * u, bw * 0.48f, -0.2f * u);
                break;
            case AvatarBrowStyle.NobleOvalDot:
                g.FillEllipse(UiPaintCache.Brush(col), -2.2f * u, -1.4f * u, 4.4f * u, 2.8f * u);
                break;
            case AvatarBrowStyle.SlimIceStraight:
                g.DrawLine(UiPaintCache.Pen(col, MathF.Max(0.85f, w * 0.58f), roundCap: true), -bw * 0.54f, 0.2f * u, bw * 0.54f, -0.3f * u);
                break;
            case AvatarBrowStyle.WorriedSorrow:
                g.DrawArc(pen, -bw * 0.50f, -1.8f * u, bw * 1.00f, 3.6f * u, side < 0 ? 15f : 25f, 130f);
                break;
            case AvatarBrowStyle.DemonHooked:
                g.DrawLines(pen, [new PointF(-side * bw * 0.50f, 1.6f * u), new PointF(side * bw * 0.38f, -1.4f * u), new PointF(side * bw * 0.56f, 0.2f * u)]);
                break;
            case AvatarBrowStyle.FoxSeductive:
                g.DrawBezier(UiPaintCache.Pen(col, w * 0.82f, roundCap: true), new PointF(-side * bw * 0.52f, 0.8f * u), new PointF(0f, -1.8f * u), new PointF(side * bw * 0.35f, -1.8f * u), new PointF(side * bw * 0.60f, -0.6f * u));
                break;
            case AvatarBrowStyle.CyberNeonBar:
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(95, col), w * 2.1f, roundCap: true), -bw * 0.52f, 0f, bw * 0.52f, 0f);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(0.8f, w * 0.55f), roundCap: true), -bw * 0.45f, 0f, bw * 0.45f, 0f);
                break;
            case AvatarBrowStyle.ForkedBolt:
                g.DrawLine(pen, -side * bw * 0.52f, 0.8f * u, side * bw * 0.32f, -0.8f * u);
                g.DrawLine(pen, side * bw * 0.16f, -0.5f * u, side * bw * 0.56f, -1.8f * u);
                g.DrawLine(pen, side * bw * 0.16f, -0.5f * u, side * bw * 0.52f, 0.4f * u);
                break;
            case AvatarBrowStyle.FlameBrow:
                g.DrawLines(UiPaintCache.Pen(col, w * 1.15f, roundCap: true), [new PointF(-side * bw * 0.52f, 1.2f * u), new PointF(0f, -1.0f * u), new PointF(side * bw * 0.25f, -0.2f * u), new PointF(side * bw * 0.62f, -2.0f * u)]);
                break;
            case AvatarBrowStyle.StarryDotted:
                g.DrawLine(UiPaintCache.Pen(col, w * 0.72f, roundCap: true), -bw * 0.48f, 0.2f * u, bw * 0.20f, -0.5f * u);
                DrawFourStar(g, side * bw * 0.42f, -0.8f * u, 1.6f * u, col);
                break;
            case AvatarBrowStyle.ButterflyWingBrow:
                g.DrawArc(pen, -bw * 0.52f, -1.4f * u, bw * 0.62f, 2.8f * u, 185f, 165f);
                g.DrawArc(pen, -bw * 0.08f, -1.8f * u, bw * 0.64f, 3.0f * u, 185f, 165f);
                break;
            case AvatarBrowStyle.HeartCurveBrow:
                g.DrawArc(pen, -bw * 0.52f, -1.5f * u, bw * 1.04f, 3.8f * u, 195f, 150f);
                DrawTinyHeart(g, side * bw * 0.54f, -0.8f * u, 1.4f * u, col);
                break;
            case AvatarBrowStyle.CrescentSlim:
                g.DrawArc(UiPaintCache.Pen(col, MathF.Max(0.95f, w * 0.68f), roundCap: true), -bw * 0.48f, -1.2f * u, bw * 0.96f, 3.0f * u, 200f, 140f);
                break;
            case AvatarBrowStyle.WavyPlayful:
                g.DrawBezier(pen, new PointF(-bw * 0.50f, 0.6f * u), new PointF(-bw * 0.16f, -1.6f * u), new PointF(bw * 0.18f, 1.6f * u), new PointF(bw * 0.52f, -0.6f * u));
                break;
            case AvatarBrowStyle.DoubleMechaBrow:
                var mp = UiPaintCache.Pen(col, MathF.Max(0.85f, w * 0.55f), roundCap: true);
                g.DrawLine(mp, -bw * 0.52f, -0.6f * u, bw * 0.52f, -0.6f * u);
                g.DrawLine(mp, -bw * 0.36f, 0.7f * u, bw * 0.36f, 0.7f * u);
                break;
            case AvatarBrowStyle.ScarCutBrow:
                g.DrawLine(pen, -bw * 0.50f, 0.3f * u, bw * 0.50f, -0.4f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(185, 45, 45), MathF.Max(0.9f, 1f * u), roundCap: true), 0.2f * u, -2.2f * u, -0.6f * u, 2.2f * u);
                break;
            case AvatarBrowStyle.MinimalHairline:
                g.DrawLine(UiPaintCache.Pen(col, MathF.Max(0.75f, 0.85f * u), roundCap: true), -bw * 0.46f, 0f, bw * 0.46f, 0f);
                break;
            case AvatarBrowStyle.NobleArch:
                g.DrawLines(UiPaintCache.Pen(col, w * 0.75f, roundCap: true), [new PointF(-side * bw * 0.50f, 0.8f * u), new PointF(side * bw * 0.18f, -1.8f * u), new PointF(side * bw * 0.56f, 0.4f * u)]);
                break;
        }
    }

    // ==================== Extended Mouths (+46) ====================

    private static void DrawExtendedMouth(Graphics g, float cx, float my, float hr, float u, float w, AvatarMouthStyle style, Color ink, Color skin, float scale, float ol, Pen p)
    {
        switch (style)
        {
            case AvatarMouthStyle.BiteWheatStraw:
                g.DrawLine(p, cx - w * 0.38f, my, cx + w * 0.38f, my);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(217, 165, 58), MathF.Max(1.3f, 1.4f * u), roundCap: true), cx + 1f * u, my, cx + 11f * u * scale, my + 2.8f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(234, 179, 8)), cx + 9.2f * u * scale, my + 1.2f * u * scale, 4.4f * u * scale, 2.2f * u * scale);
                break;

            case AvatarMouthStyle.BiteRose:
                g.DrawLine(p, cx - w * 0.34f, my, cx + w * 0.34f, my);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(22, 163, 74), MathF.Max(1.3f, 1.4f * u), roundCap: true), cx - 6f * u * scale, my + 1.4f * u, cx + 8f * u * scale, my - 1.2f * u);
                DrawFlower(g, cx + 8.5f * u * scale, my - 1.6f * u, 3.4f * u * scale, 5, Color.FromArgb(220, 38, 38), Color.FromArgb(153, 27, 27));
                break;

            case AvatarMouthStyle.BitePocky:
                g.DrawArc(p, cx - w * 0.28f, my - 1.2f * u, w * 0.56f, 2.8f * u, 15f, 150f);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(214, 165, 102), MathF.Max(1.6f, 1.8f * u), roundCap: true), cx + 0.5f * u, my + 0.4f * u, cx + 4.5f * u * scale, my + 2.2f * u * scale);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(92, 48, 34), MathF.Max(2.0f, 2.2f * u), roundCap: true), cx + 4.2f * u * scale, my + 2.0f * u * scale, cx + 10.5f * u * scale, my + 4.6f * u * scale);
                break;

            case AvatarMouthStyle.BiteKunai:
                g.DrawLine(p, cx - w * 0.38f, my, cx + w * 0.38f, my);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(71, 85, 105), MathF.Max(1.1f, 1.2f * u)), cx - 10.5f * u * scale, my - 1.6f * u, 3.2f * u * scale, 3.2f * u * scale);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(51, 65, 85)), cx - 7.4f * u * scale, my - 0.9f * u, 8.2f * u * scale, 1.8f * u);
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(203, 213, 225)), [new PointF(cx + 0.8f * u, my - 2.4f * u * scale), new PointF(cx + 11f * u * scale, my), new PointF(cx + 0.8f * u, my + 2.4f * u * scale)]);
                break;

            case AvatarMouthStyle.BiteGreenLeaf:
                g.DrawArc(p, cx - w * 0.32f, my - 1.2f * u, w * 0.64f, 3.0f * u, 15f, 150f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(34, 197, 94)), cx + 2.2f * u * scale, my - 1.4f * u, 7.2f * u * scale, 3.8f * u * scale);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(21, 128, 61), MathF.Max(0.8f, 0.9f * u)), cx + 1.5f * u, my + 0.5f * u, cx + 8.8f * u * scale, my + 0.5f * u);
                break;

            case AvatarMouthStyle.BiteTalisman:
                var tal = new RectangleF(cx - 2.6f * u * scale, my - 1.2f * u, 5.2f * u * scale, 10.5f * u * scale);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(254, 240, 138)), tal);
                g.DrawRectangle(UiPaintCache.Pen(Color.FromArgb(180, 83, 9), MathF.Max(0.8f, 0.9f * u)), tal.X, tal.Y, tal.Width, tal.Height);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.0f, 1.1f * u)), cx, tal.Top + 1.5f * u, cx, tal.Bottom - 1.5f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(0.9f, 1f * u)), cx - 1.4f * u, tal.Top + 4f * u, cx + 1.4f * u, tal.Top + 4f * u);
                break;

            case AvatarMouthStyle.MilkTeaStraw:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(225, 92, 110)), cx - 1.4f * u, my - 1.2f * u, 2.8f * u, 2.8f * u);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(244, 114, 182), MathF.Max(2.2f, 2.4f * u), roundCap: true), cx, my + 0.4f * u, cx + 5.5f * u * scale, my + 9.2f * u * scale);
                break;

            case AvatarMouthStyle.BiteBaguetteBun:
                var toast = Rectangle.Round(new RectangleF(cx - 4.8f * u * scale, my - 1.6f * u, 9.6f * u * scale, 7.6f * u * scale));
                UiPaintCache.DrawRounded(g, toast, Color.FromArgb(254, 243, 199), Color.FromArgb(180, 114, 48), Math.Max(2, (int)(2f * u)), MathF.Max(1.4f, 1.6f * u));
                break;

            case AvatarMouthStyle.DetectivePipe:
                g.DrawLine(p, cx - w * 0.34f, my, cx + w * 0.30f, my);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(92, 52, 28), MathF.Max(1.5f, 1.7f * u), roundCap: true), cx + 1.8f * u, my + 0.2f * u, cx + 8.5f * u * scale, my + 3.2f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(120, 62, 30)), cx + 7.0f * u * scale, my + 0.8f * u * scale, 4.2f * u * scale, 4.6f * u * scale);
                break;

            case AvatarMouthStyle.SportWhistle:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(148, 163, 184)), cx + 2.5f * u * scale, my - 1.8f * u, 5.4f * u * scale, 4.4f * u * scale);
                g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(100, 116, 139)), cx - 1.5f * u, my - 1.0f * u, 4.6f * u * scale, 2.2f * u * scale);
                break;

            case AvatarMouthStyle.BiteQuill:
                g.DrawLine(p, cx - w * 0.30f, my, cx + w * 0.30f, my);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.2f, 1.3f * u)), cx, my + 0.4f * u, cx + 9.5f * u * scale, my - 2.6f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(224, 242, 254)), cx + 4.5f * u * scale, my - 4.0f * u * scale, 6.2f * u * scale, 3.0f * u * scale);
                break;

            case AvatarMouthStyle.BitePokerCard:
                var stc = g.Save();
                g.TranslateTransform(cx + 3.5f * u * scale, my + 2.0f * u * scale);
                g.RotateTransform(-14f);
                var card = new RectangleF(-4.2f * u * scale, -2.8f * u * scale, 8.4f * u * scale, 6.0f * u * scale);
                g.FillRectangle(UiPaintCache.Brush(Color.White), card);
                g.DrawRectangle(UiPaintCache.Pen(ink, MathF.Max(0.85f, 0.95f * u)), card.X, card.Y, card.Width, card.Height);
                DrawGemDiamond(g, 0f, 0f, 1.4f * u * scale, 1.8f * u * scale, Color.FromArgb(220, 38, 38), Color.FromArgb(220, 38, 38));
                g.Restore(stc);
                break;

            case AvatarMouthStyle.SukunaSmirk:
                using (var sp2 = new GraphicsPath())
                {
                    sp2.AddArc(cx - w * 0.72f, my - 3.6f * u * scale, w * 1.44f, 6.4f * u * scale, 8f, 156f);
                    sp2.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(Color.FromArgb(245, Color.White)), sp2);
                    g.DrawPath(UiPaintCache.Pen(ink, MathF.Max(1.3f, 1.45f * u * ol), roundCap: true), sp2);
                }
                g.DrawLine(p, cx + w * 0.62f, my - 1.2f * u, cx + w * 0.86f, my - 2.9f * u);
                break;

            case AvatarMouthStyle.AnyaHehSmirk:
                g.DrawBezier(UiPaintCache.Pen(ink, MathF.Max(1.3f, 1.5f * u * ol), roundCap: true),
                    new PointF(cx - w * 0.50f, my + 0.8f * u),
                    new PointF(cx - w * 0.10f, my + 0.1f * u),
                    new PointF(cx + w * 0.24f, my + 1.0f * u),
                    new PointF(cx + w * 0.56f, my - 1.8f * u));
                break;

            case AvatarMouthStyle.SharkSharpTeeth:
                using (var sp = new GraphicsPath())
                {
                    sp.AddArc(cx - w * 0.66f, my - 2.4f * u * scale, w * 1.32f, 6.2f * u * scale, 0f, 180f);
                    sp.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(Color.White), sp);
                    g.DrawPath(p, sp);
                    for (int i = -2; i <= 2; i++)
                        g.DrawLine(UiPaintCache.Pen(ink, MathF.Max(0.8f, 0.85f * u)), cx + i * w * 0.22f, my + 0.6f * u, cx + (i + 0.5f) * w * 0.22f, my + 2.8f * u * scale);
                }
                break;

            case AvatarMouthStyle.JokerWideGrin:
                var jp = UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.6f, 1.9f * u * ol), roundCap: true);
                g.DrawArc(jp, cx - w * 0.82f, my - 4.0f * u * scale, w * 1.64f, 7.6f * u * scale, 10f, 160f);
                break;

            case AvatarMouthStyle.VampireTwinFangs:
                g.DrawArc(p, cx - w * 0.50f, my - 2.4f * u * scale, w, 4.6f * u * scale, 15f, 150f);
                foreach (var s in new[] { -1f, 1f })
                    g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx + s * w * 0.22f, my + 1.0f * u * scale), new PointF(cx + s * w * 0.38f, my + 0.9f * u * scale), new PointF(cx + s * w * 0.30f, my + 3.4f * u * scale)]);
                break;

            case AvatarMouthStyle.SleepyYawn:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(215, 72, 92)), cx - 2.6f * u * scale, my - 2.4f * u * scale, 5.2f * u * scale, 6.2f * u * scale);
                g.DrawEllipse(p, cx - 2.6f * u * scale, my - 2.4f * u * scale, 5.2f * u * scale, 6.2f * u * scale);
                break;

            case AvatarMouthStyle.PinkBubblegum:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(225, 244, 114, 182)), cx - 1.2f * u, my - 1.6f * u, 7.6f * u * scale, 7.2f * u * scale);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(219, 39, 119), MathF.Max(0.9f, 1f * u)), cx - 1.2f * u, my - 1.6f * u, 7.6f * u * scale, 7.2f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(170, Color.White)), cx + 0.6f * u, my - 0.2f * u, 2.4f * u * scale, 1.8f * u * scale);
                break;

            case AvatarMouthStyle.BlackCoolMask:
            case AvatarMouthStyle.WhiteMedMask:
            case AvatarMouthStyle.OniFangMask:
            case AvatarMouthStyle.ZipperGothMask:
            case AvatarMouthStyle.CatPrintMask:
            case AvatarMouthStyle.TacticalHalfMask:
            case AvatarMouthStyle.FoxHalfMask:
            case AvatarMouthStyle.NinjaClothMask:
                DrawMouthMask(g, cx, my, hr, u, style, ink, ol);
                break;

            case AvatarMouthStyle.StarrySmile:
                g.DrawArc(p, cx - w * 0.50f, my - 2.4f * u * scale, w, 5.0f * u * scale, 12f, 156f);
                DrawFourStar(g, cx + w * 0.66f, my - 0.8f * u, 2.2f * u * scale, Color.FromArgb(250, 204, 21));
                break;

            case AvatarMouthStyle.GenkiWCat:
                var mw = 4.2f * u * scale;
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(235, 92, 112)), cx - 2.8f * u * scale, my + 0.6f * u, 5.6f * u * scale, 4.0f * u * scale);
                g.DrawArc(p, cx - mw, my - 1.4f * u * scale, mw, 3.8f * u * scale, 15f, 155f);
                g.DrawArc(p, cx, my - 1.4f * u * scale, mw, 3.8f * u * scale, 10f, 155f);
                break;

            case AvatarMouthStyle.ShyWavyMouth:
            case AvatarMouthStyle.TrembleWobbly:
                g.DrawBezier(p, new PointF(cx - w * 0.44f, my + 0.8f * u), new PointF(cx - w * 0.16f, my - 1.6f * u), new PointF(cx + w * 0.16f, my + 2.2f * u), new PointF(cx + w * 0.44f, my - 0.4f * u));
                break;

            case AvatarMouthStyle.GlossyPlumpLips:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(225, 58, 88)), cx - 4.0f * u * scale, my - 1.2f * u, 8.0f * u * scale, 4.2f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(165, Color.White)), cx - 1.8f * u * scale, my + 0.4f * u, 2.8f * u * scale, 1.1f * u * scale);
                break;

            case AvatarMouthStyle.LipPiercingCool:
                g.DrawLine(p, cx - w * 0.38f, my + 0.2f * u, cx + w * 0.38f, my);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(226, 232, 240), MathF.Max(1.1f, 1.2f * u)), cx + w * 0.24f, my + 0.2f * u, 2.2f * u, 2.4f * u);
                break;

            case AvatarMouthStyle.RainbowVomitCute:
                Color[] rb = [Color.FromArgb(239, 68, 68), Color.FromArgb(250, 204, 21), Color.FromArgb(34, 197, 94), Color.FromArgb(56, 189, 248), Color.FromArgb(168, 85, 247)];
                for (int i = 0; i < rb.Length; i++)
                    g.FillRectangle(UiPaintCache.Brush(rb[i]), cx - 3.0f * u * scale + i * 1.2f * u * scale, my + 0.8f * u, 1.3f * u * scale, 8.5f * u * scale);
                g.DrawArc(p, cx - 3.2f * u * scale, my - 1.6f * u, 6.4f * u * scale, 4.2f * u, 185f, 170f);
                break;

            case AvatarMouthStyle.BiteStrawberry:
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(239, 68, 68)), [new PointF(cx - 2.6f * u * scale, my), new PointF(cx + 3.4f * u * scale, my + 0.6f * u), new PointF(cx + 1.0f * u * scale, my + 6.0f * u * scale)]);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(34, 197, 94)), cx - 1.6f * u * scale, my - 1.2f * u, 4.4f * u * scale, 2.0f * u * scale);
                break;

            case AvatarMouthStyle.BiteDonut:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(244, 114, 182), MathF.Max(2.6f, 3.0f * u * scale)), cx - 2.5f * u * scale, my - 1.0f * u, 6.8f * u * scale, 6.8f * u * scale);
                break;

            case AvatarMouthStyle.TanghuluStick:
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(180, 128, 70), MathF.Max(1.2f, 1.3f * u)), cx - 1f * u, my + 0.5f * u, cx + 11f * u * scale, my + 3.5f * u * scale);
                for (int i = 0; i < 3; i++)
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), cx + (2.5f + i * 2.6f) * u * scale, my + (0.2f + i * 0.8f) * u * scale, 2.8f * u * scale, 2.8f * u * scale);
                break;

            case AvatarMouthStyle.BiteLotusStem:
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(22, 163, 74), MathF.Max(1.2f, 1.3f * u)), cx - 3f * u, my + 0.8f * u, cx + 8f * u * scale, my - 1.4f * u);
                DrawFlower(g, cx + 8.5f * u * scale, my - 1.8f * u, 3.0f * u * scale, 6, Color.FromArgb(249, 168, 212), Color.FromArgb(254, 240, 138));
                break;

            case AvatarMouthStyle.BitePencil:
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(250, 204, 21), MathF.Max(2.0f, 2.2f * u)), cx - 4f * u * scale, my + 1.0f * u, cx + 8f * u * scale, my - 1.0f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(244, 114, 182)), cx + 7.2f * u * scale, my - 2.2f * u, 2.2f * u * scale, 2.2f * u * scale);
                break;

            case AvatarMouthStyle.BoastfulLaugh:
                using (var bp = new GraphicsPath())
                {
                    bp.AddArc(cx - w * 0.72f, my - 3.0f * u * scale, w * 1.44f, 8.2f * u * scale, 0f, 180f);
                    bp.CloseFigure();
                    g.FillPath(UiPaintCache.Brush(Color.FromArgb(205, 58, 78)), bp);
                    g.FillRectangle(UiPaintCache.Brush(Color.White), cx - w * 0.60f, my + 0.6f * u, w * 1.20f, 1.9f * u * scale);
                    g.DrawPath(p, bp);
                }
                break;

            case AvatarMouthStyle.MysteriousMona:
                g.DrawArc(UiPaintCache.Pen(ink, MathF.Max(1.0f, 1.15f * u * ol), roundCap: true), cx - w * 0.36f, my - 1.4f * u, w * 0.72f, 3.0f * u, 20f, 140f);
                break;

            case AvatarMouthStyle.DuckBillPout:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(251, 146, 60)), cx - 4.2f * u * scale, my - 1.4f * u, 8.4f * u * scale, 4.6f * u * scale);
                g.DrawLine(p, cx - 3.6f * u * scale, my + 0.9f * u, cx + 3.6f * u * scale, my + 0.9f * u);
                break;

            case AvatarMouthStyle.BunnyThreePetal:
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(244, 114, 182)), [new PointF(cx - 1.4f * u, my - 1.4f * u), new PointF(cx + 1.4f * u, my - 1.4f * u), new PointF(cx, my + 0.2f * u)]);
                g.DrawLine(p, cx, my + 0.2f * u, cx, my + 2.2f * u);
                g.DrawArc(p, cx - 3.6f * u * scale, my + 0.4f * u, 3.6f * u * scale, 2.8f * u, 10f, 155f);
                g.DrawArc(p, cx, my + 0.4f * u, 3.6f * u * scale, 2.8f * u, 15f, 155f);
                break;

            case AvatarMouthStyle.PuppyPant:
                g.DrawArc(p, cx - w * 0.48f, my - 2.2f * u, w * 0.96f, 4.6f * u, 12f, 156f);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(251, 113, 133)), cx - 2.4f * u * scale, my + 1.2f * u, 4.8f * u * scale, 4.8f * u * scale);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(190, 24, 93), MathF.Max(0.75f, 0.85f * u)), cx, my + 1.6f * u, cx, my + 4.8f * u * scale);
                break;

            case AvatarMouthStyle.MechaWaveBar:
                var mp = UiPaintCache.Pen(Color.FromArgb(34, 211, 238), MathF.Max(1.3f, 1.5f * u), roundCap: true);
                g.DrawLines(mp, [new PointF(cx - 5f * u * scale, my), new PointF(cx - 2.5f * u * scale, my - 2f * u), new PointF(cx, my + 2f * u), new PointF(cx + 2.5f * u * scale, my - 2f * u), new PointF(cx + 5f * u * scale, my)]);
                break;

            case AvatarMouthStyle.PixelSmile8Bit:
                var px = 1.6f * u * scale;
                g.FillRectangle(UiPaintCache.Brush(ink), cx - 3 * px, my - px, px, px);
                g.FillRectangle(UiPaintCache.Brush(ink), cx + 2 * px, my - px, px, px);
                g.FillRectangle(UiPaintCache.Brush(ink), cx - 2 * px, my, 4 * px, px);
                break;
        }
    }

    private static void DrawMouthMask(Graphics g, float cx, float my, float hr, float u, AvatarMouthStyle style, Color ink, float ol)
    {
        var fill = style switch
        {
            AvatarMouthStyle.WhiteMedMask or AvatarMouthStyle.CatPrintMask or AvatarMouthStyle.FoxHalfMask => Color.FromArgb(248, 250, 252),
            AvatarMouthStyle.NinjaClothMask => Color.FromArgb(30, 41, 59),
            AvatarMouthStyle.TacticalHalfMask => Color.FromArgb(24, 30, 44),
            _ => Color.FromArgb(28, 32, 42)
        };
        var strap = UiPaintCache.Pen(Color.FromArgb(190, fill == Color.FromArgb(248, 250, 252) ? Color.LightGray : ink), MathF.Max(1.0f, 1.1f * u));
        g.DrawLine(strap, cx - hr * 0.94f, my - 3.6f * u, cx + hr * 0.94f, my - 3.6f * u);

        using var mp = new GraphicsPath();
        mp.AddPolygon([
            new PointF(cx - hr * 0.72f, my - 4.4f * u), new PointF(cx, my - 5.6f * u), new PointF(cx + hr * 0.72f, my - 4.4f * u),
            new PointF(cx + hr * 0.56f, my + 5.6f * u), new PointF(cx, my + 7.4f * u), new PointF(cx - hr * 0.56f, my + 5.6f * u)
        ]);
        g.FillPath(UiPaintCache.Brush(fill), mp);
        g.DrawPath(UiPaintCache.Pen(ink, MathF.Max(0.95f, 1.05f * u * ol)), mp);

        if (style == AvatarMouthStyle.OniFangMask)
        {
            g.DrawArc(UiPaintCache.Pen(Color.White, MathF.Max(1.3f, 1.4f * u)), cx - 5.5f * u, my - 1.8f * u, 11f * u, 5.2f * u, 10f, 160f);
            g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 4f * u, my + 1.8f * u), new PointF(cx - 2.6f * u, my - 1.2f * u), new PointF(cx - 1.6f * u, my + 2.2f * u)]);
            g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx + 4f * u, my + 1.8f * u), new PointF(cx + 2.6f * u, my - 1.2f * u), new PointF(cx + 1.6f * u, my + 2.2f * u)]);
        }
        else if (style == AvatarMouthStyle.ZipperGothMask)
        {
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(203, 213, 225), MathF.Max(1.2f, 1.4f * u), DashStyle.Dash), cx - 6.5f * u, my + 0.6f * u, cx + 6.5f * u, my + 0.6f * u);
        }
        else if (style == AvatarMouthStyle.CatPrintMask)
        {
            var cp = UiPaintCache.Pen(Color.FromArgb(236, 72, 153), MathF.Max(1.1f, 1.2f * u), roundCap: true);
            g.DrawArc(cp, cx - 3.6f * u, my - 0.8f * u, 3.6f * u, 3.0f * u, 15f, 150f);
            g.DrawArc(cp, cx, my - 0.8f * u, 3.6f * u, 3.0f * u, 15f, 150f);
        }
        else if (style == AvatarMouthStyle.TacticalHalfMask)
        {
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(34, 211, 238), MathF.Max(1.2f, 1.4f * u)), cx - 5.5f * u, my + 1.0f * u, cx + 5.5f * u, my + 1.0f * u);
        }
        else if (style == AvatarMouthStyle.FoxHalfMask)
        {
            var rp = UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.1f, 1.2f * u), roundCap: true);
            g.DrawLine(rp, cx - 6f * u, my - 1.5f * u, cx - 2.5f * u, my + 1.0f * u);
            g.DrawLine(rp, cx + 6f * u, my - 1.5f * u, cx + 2.5f * u, my + 1.0f * u);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), cx - 1.3f * u, my - 0.8f * u, 2.6f * u, 2.0f * u);
        }
    }

    // ==================== Extended Blush (+24) ====================

    private static void DrawExtendedBlush(Graphics g, float cx, float headCy, float hr, float u, float bx, float by, AvatarBlushStyle style, Color col, int a, float hoverT)
    {
        var c = Color.FromArgb(a, col);
        switch (style)
        {
            case AvatarBlushStyle.SunburnBridge:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a * 3 / 4, col)), cx - hr * 0.72f, by - 2.4f * u, hr * 1.44f, 4.4f * u);
                break;
            case AvatarBlushStyle.HangoverUnderEye:
                foreach (var s in new[] { -1f, 1f })
                    g.FillEllipse(UiPaintCache.Brush(c), cx + s * bx * 0.82f - 4.2f * u, by - 3.6f * u, 8.4f * u, 4.0f * u);
                break;
            case AvatarBlushStyle.GuofengBlossom:
                foreach (var s in new[] { -1f, 1f }) DrawFlower(g, cx + s * bx, by, 2.8f * u, 5, c, Color.FromArgb(a, Color.White));
                break;
            case AvatarBlushStyle.ButterflyCheek:
                DrawButterfly(g, cx + bx, by, 2.8f * u, c, Color.FromArgb(a, Color.White), Color.FromArgb(a, col));
                break;
            case AvatarBlushStyle.StarryFreckles:
                foreach (var s in new[] { -1f, 1f })
                {
                    DrawFourStar(g, cx + s * bx, by - 0.5f * u, 2.0f * u, c);
                    DrawFourStar(g, cx + s * (bx - 2.4f * u), by + 1.6f * u, 1.3f * u, Color.FromArgb(a, Color.Gold));
                }
                break;
            case AvatarBlushStyle.PearlTearDrops:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(225, Color.White)), cx + s * (bx * 0.78f) - 1.2f * u, by - 2.2f * u, 2.4f * u, 2.4f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(200, Color.White)), cx + s * (bx * 0.84f) - 0.9f * u, by + 0.8f * u, 1.8f * u, 1.8f * u);
                }
                break;
            case AvatarBlushStyle.CyberNeonStripe:
                var np = UiPaintCache.Pen(c, MathF.Max(1.6f, 1.8f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                {
                    g.DrawLine(np, cx + s * (bx - 2.5f * u), by - 0.6f * u, cx + s * (bx + 2.8f * u), by - 0.6f * u);
                    g.DrawLine(np, cx + s * (bx - 1.4f * u), by + 1.6f * u, cx + s * (bx + 2.8f * u), by + 1.6f * u);
                }
                break;
            case AvatarBlushStyle.CatPawPrint:
                foreach (var s in new[] { -1f, 1f })
                {
                    var px = cx + s * bx;
                    g.FillEllipse(UiPaintCache.Brush(c), px - 1.6f * u, by - 0.4f * u, 3.2f * u, 2.4f * u);
                    for (int i = -1; i <= 1; i++) g.FillEllipse(UiPaintCache.Brush(c), px + i * 1.4f * u - 0.6f * u, by - 2.0f * u, 1.2f * u, 1.2f * u);
                }
                break;
            case AvatarBlushStyle.SakuraPetalCheek:
                foreach (var s in new[] { -1f, 1f })
                    g.FillEllipse(UiPaintCache.Brush(c), cx + s * bx - 3.0f * u, by - 1.4f * u, 6.0f * u, 2.8f * u);
                break;
            case AvatarBlushStyle.SugarFrosting:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(c), cx + s * bx - 3.8f * u, by - 2.2f * u, 7.6f * u, 4.4f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(190, Color.White)), cx + s * bx - 1.2f * u, by - 1.0f * u, 1.6f * u, 1.6f * u);
                }
                break;
            case AvatarBlushStyle.PuppyRedNose:
                g.FillEllipse(UiPaintCache.Brush(c), cx - 2.6f * u, by - 2.6f * u, 5.2f * u, 3.4f * u);
                break;
            case AvatarBlushStyle.WinterFrostbite:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(c), cx + s * bx - 4.0f * u, by - 2.4f * u, 8.0f * u, 4.8f * u);
                    DrawSnowflake(g, cx + s * bx, by, 1.8f * u, Color.FromArgb(200, Color.White));
                }
                break;
            case AvatarBlushStyle.GoldLeafDust:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(a, 245, 190, 38)), cx + s * bx - 2.0f * u, by - 1.2f * u, 2.0f * u, 1.4f * u);
                    g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(a, 254, 240, 138)), cx + s * bx + 0.8f * u, by + 0.6f * u, 1.6f * u, 1.2f * u);
                }
                break;
            case AvatarBlushStyle.GothicBlackTears:
                foreach (var s in new[] { -1f, 1f })
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(Math.Min(230, a + 40), 28, 22, 36), MathF.Max(1.4f, 1.6f * u), roundCap: true), cx + s * (bx * 0.72f), by - 3.6f * u, cx + s * (bx * 0.72f), by + 3.6f * u);
                break;
            case AvatarBlushStyle.BoltGlowCheek:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a, 239, 68, 68)), cx + s * bx - 3.0f * u, by - 2.8f * u, 6.0f * u, 5.6f * u);
                    DrawFourStar(g, cx + s * bx, by, 2.0f * u, Color.FromArgb(220, 254, 240, 138));
                }
                break;
            case AvatarBlushStyle.RainbowSwipe:
                Color[] rc = [Color.FromArgb(a, 244, 114, 182), Color.FromArgb(a, 250, 204, 21), Color.FromArgb(a, 56, 189, 248)];
                foreach (var s in new[] { -1f, 1f })
                    for (int i = 0; i < 3; i++)
                        g.FillRectangle(UiPaintCache.Brush(rc[i]), cx + s * bx - 3.2f * u, by - 1.6f * u + i * 1.2f * u, 6.4f * u, 1.2f * u);
                break;
            case AvatarBlushStyle.PeachDewGlow:
            case AvatarBlushStyle.GuofengPeachRouge:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(c), cx + s * bx - 4.4f * u, by - 2.6f * u, 8.8f * u, 5.2f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(135, Color.White)), cx + s * bx - 1.8f * u, by - 1.4f * u, 2.2f * u, 1.2f * u);
                }
                break;
            case AvatarBlushStyle.DoubleAnimeSlash:
                var sp2 = UiPaintCache.Pen(c, MathF.Max(1.2f, 1.35f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a / 2, col)), cx + s * bx - 4.4f * u, by - 2.4f * u, 8.8f * u, 4.8f * u);
                    for (int i = -1; i <= 1; i++) g.DrawLine(sp2, cx + s * bx + i * 2.0f * u - 1f * u, by + 2.0f * u, cx + s * bx + i * 2.0f * u + 1f * u, by - 2.0f * u);
                }
                break;
            case AvatarBlushStyle.BearRoundDot:
                foreach (var s in new[] { -1f, 1f })
                    g.FillEllipse(UiPaintCache.Brush(c), cx + s * bx - 3.0f * u, by - 3.0f * u, 6.0f * u, 6.0f * u);
                break;
            case AvatarBlushStyle.StageGlitter:
                foreach (var s in new[] { -1f, 1f })
                {
                    DrawFourStar(g, cx + s * (bx - 1.2f * u), by - 1.6f * u, 2.2f * u, Color.White);
                    DrawFourStar(g, cx + s * (bx + 1.8f * u), by + 1.0f * u, 1.8f * u, c);
                }
                break;
            case AvatarBlushStyle.EyeUnderlineRed:
                var rp = UiPaintCache.Pen(c, MathF.Max(1.3f, 1.5f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawLine(rp, cx + s * (bx * 0.65f), by - 2.8f * u, cx + s * (bx * 1.15f), by - 4.2f * u);
                break;
            case AvatarBlushStyle.PixelBlush:
                foreach (var s in new[] { -1f, 1f })
                    g.FillRectangle(UiPaintCache.Brush(c), cx + s * bx - 3.2f * u, by - 1.6f * u, 6.4f * u, 3.2f * u);
                break;
            case AvatarBlushStyle.InkWashTint:
                foreach (var s in new[] { -1f, 1f })
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(a / 2, col)), cx + s * bx - 4.8f * u, by - 2.2f * u, 9.6f * u, 4.4f * u);
                break;
        }
    }

    // ==================== Extended Face Marks (+46) ====================

    private static void DrawExtendedFaceMark(Graphics g, float cx, float headCy, float eyeY, float eyeDx, float hr, float u,
        AvatarMarkStyle mark, Color col, float scale, float ox, float oy, float ol, Pen pen, Pen thinPen)
    {
        var fx = cx + ox;
        var fy = headCy - hr * 0.54f + oy;
        var cheekX = cx + eyeDx * 1.05f + ox;
        var cheekY = eyeY + 4.8f * u + oy;

        switch (mark)
        {
            case AvatarMarkStyle.TanjiroFlameMark:
                // Iconic layered Demon Slayer crimson flame scar clearly visible on upper-left forehead!
                var tx = cx - hr * 0.40f + ox;
                var ty = headCy - hr * 0.44f + oy;
                PointF[] outerFlame = [
                    new(tx - 3.0f * u * scale, ty + 2.2f * u * scale),
                    new(tx - 2.4f * u * scale, ty - 1.4f * u * scale),
                    new(tx - 1.0f * u * scale, ty - 3.2f * u * scale),
                    new(tx + 0.1f * u * scale, ty - 1.0f * u * scale),
                    new(tx + 1.4f * u * scale, ty - 3.4f * u * scale),
                    new(tx + 2.8f * u * scale, ty - 0.8f * u * scale),
                    new(tx + 3.2f * u * scale, ty + 1.8f * u * scale),
                    new(tx + 1.2f * u * scale, ty + 2.8f * u * scale),
                    new(tx - 1.2f * u * scale, ty + 1.6f * u * scale)
                ];
                g.FillPolygon(UiPaintCache.Brush(col), outerFlame);
                g.FillPolygon(UiPaintCache.Brush(SwitcherPalette.BlendColor(col, Color.FromArgb(244, 63, 94), 0.35)), [
                    new PointF(tx - 1.6f * u * scale, ty + 1.2f * u * scale),
                    new PointF(tx - 0.4f * u * scale, ty - 1.8f * u * scale),
                    new PointF(tx + 0.9f * u * scale, ty - 1.6f * u * scale),
                    new PointF(tx + 1.6f * u * scale, ty + 1.4f * u * scale)
                ]);
                break;

            case AvatarMarkStyle.NarutoSageWhiskers:
                foreach (var s in new[] { -1f, 1f })
                {
                    var wx = cx + s * eyeDx * 1.02f + ox;
                    for (int i = -1; i <= 1; i++)
                        g.DrawLine(pen, wx - s * 2.8f * u * scale, eyeY + (4.2f + i * 2.1f) * u + oy, wx + s * 3.4f * u * scale, eyeY + (4.5f + i * 2.3f) * u + oy);
                }
                break;

            case AvatarMarkStyle.GaaraLoveKanji:
                var gx = cx - eyeDx * 0.62f + ox;
                var gy = headCy - hr * 0.56f + oy;
                var gp = UiPaintCache.Pen(col, MathF.Max(1.0f, 1.15f * u), roundCap: true);
                g.DrawLine(gp, gx - 2.2f * u * scale, gy - 1.8f * u * scale, gx + 2.2f * u * scale, gy - 1.8f * u * scale);
                g.DrawRectangle(gp, gx - 1.8f * u * scale, gy - 0.6f * u, 3.6f * u * scale, 2.2f * u * scale);
                g.DrawLine(gp, gx - 1.6f * u * scale, gy + 2.6f * u * scale, gx + 1.8f * u * scale, gy + 1.2f * u);
                break;

            case AvatarMarkStyle.SasukeCurseTomoe:
                for (int i = 0; i < 3; i++)
                {
                    var a = i * 120f * MathF.PI / 180f;
                    g.FillEllipse(UiPaintCache.Brush(col), cheekX + MathF.Cos(a) * 2.2f * u * scale - 1.1f * u, cheekY + MathF.Sin(a) * 2.2f * u * scale - 1.1f * u, 2.2f * u * scale, 2.2f * u * scale);
                }
                break;

            case AvatarMarkStyle.PainNosePiercings:
                for (int i = -1; i <= 1; i++)
                    g.FillEllipse(UiPaintCache.Brush(col), cx + i * 2.2f * u - 0.8f * u + ox, eyeY + 2.8f * u + oy, 1.6f * u * scale, 1.6f * u * scale);
                break;

            case AvatarMarkStyle.KakashiEyeScar:
                g.DrawLine(pen, cx + eyeDx + ox, eyeY - 6.8f * u * scale + oy, cx + eyeDx + ox, eyeY + 6.4f * u * scale + oy);
                break;

            case AvatarMarkStyle.LuffyDoubleCheekScar:
                g.DrawLine(pen, cheekX - 3.6f * u * scale, cheekY - 2.0f * u, cheekX + 3.6f * u * scale, cheekY + 2.0f * u);
                g.DrawLine(pen, cheekX - 3.2f * u * scale, cheekY + 1.8f * u, cheekX + 3.2f * u * scale, cheekY - 1.8f * u);
                break;

            case AvatarMarkStyle.AceFreckleCluster:
                foreach (var s in new[] { -1f, 1f })
                {
                    var ax = cx + s * eyeDx * 0.92f + ox;
                    for (int i = 0; i < 5; i++)
                        g.FillEllipse(UiPaintCache.Brush(col), ax + (i % 3 - 1) * 1.9f * u, eyeY + (3.8f + (i / 3) * 1.8f) * u + oy, 1.2f * u * scale, 1.2f * u * scale);
                }
                break;

            case AvatarMarkStyle.LawSideburnShadow:
                foreach (var s in new[] { -1f, 1f })
                    g.FillPolygon(UiPaintCache.Brush(col), [new PointF(cx + s * hr * 0.84f, eyeY + 1f * u), new PointF(cx + s * hr * 0.94f, eyeY + 7.5f * u), new PointF(cx + s * hr * 0.72f, eyeY + 6.5f * u)]);
                break;

            case AvatarMarkStyle.SukunaFaceLines:
                // Full iconic Sukuna facial curse markings (forehead twin bands + nose bridge + cheek double curves + chin bar)
                var skp = UiPaintCache.Pen(col, MathF.Max(1.3f, 1.45f * u), roundCap: true);
                var skThin = UiPaintCache.Pen(col, MathF.Max(0.95f, 1.05f * u), roundCap: true);
                // Forehead twin curved bands & center emblem
                g.DrawArc(skp, cx - hr * 0.50f + ox, headCy - hr * 0.64f + oy, hr * 1.00f, hr * 0.22f, 195f, 150f);
                g.DrawArc(skThin, cx - hr * 0.34f + ox, headCy - hr * 0.52f + oy, hr * 0.68f, hr * 0.16f, 195f, 150f);
                g.DrawLine(skp, cx + ox, headCy - hr * 0.66f + oy, cx + ox, headCy - hr * 0.46f + oy);
                // Nose bridge & chin
                g.DrawLine(skp, cx - 2.6f * u + ox, eyeY + 1.8f * u + oy, cx + 2.6f * u + ox, eyeY + 1.8f * u + oy);
                g.DrawLine(skThin, cx - 1.8f * u + ox, headCy + hr * 0.74f + oy, cx + 1.8f * u + ox, headCy + hr * 0.74f + oy);
                // Double sharp cheek curves
                foreach (var s in new[] { -1f, 1f })
                {
                    g.DrawLine(skp, cx + s * hr * 0.85f, eyeY + 2.0f * u + oy, cx + s * hr * 0.56f, eyeY + 3.0f * u + oy);
                    g.DrawLine(skp, cx + s * hr * 0.82f, eyeY + 4.4f * u + oy, cx + s * hr * 0.52f, eyeY + 5.1f * u + oy);
                }
                break;

            case AvatarMarkStyle.SixEyesAuraGlow:
                foreach (var s in new[] { -1f, 1f })
                    g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(145, 56, 189, 248), MathF.Max(1.2f, 1.4f * u)), cx + s * eyeDx - 5.4f * u, eyeY - 4.4f * u, 10.8f * u, 8.8f * u);
                break;

            case AvatarMarkStyle.SesshomaruMoonStripes:
                DrawCrescent(g, fx, fy, 3.0f * u * scale, Color.FromArgb(147, 51, 234), Color.FromArgb(255, 244, 234));
                var rrp = UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.3f, 1.5f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                {
                    g.DrawLine(rrp, cx + s * (eyeDx * 0.75f), eyeY + 3.8f * u, cx + s * (eyeDx * 1.32f), eyeY + 3.0f * u);
                    g.DrawLine(rrp, cx + s * (eyeDx * 0.80f), eyeY + 5.8f * u, cx + s * (eyeDx * 1.28f), eyeY + 5.2f * u);
                }
                break;

            case AvatarMarkStyle.InuyashaDemonMarks:
                var pp = UiPaintCache.Pen(Color.FromArgb(168, 85, 247), MathF.Max(1.4f, 1.6f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawLines(pp, [new PointF(cx + s * eyeDx * 1.28f, eyeY + 2.6f * u), new PointF(cx + s * eyeDx * 0.92f, eyeY + 4.4f * u), new PointF(cx + s * eyeDx * 1.18f, eyeY + 6.4f * u)]);
                break;

            case AvatarMarkStyle.ItachiTearLines:
                var tearP = UiPaintCache.Pen(col, MathF.Max(0.95f, 1.05f * u * ol), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawBezier(tearP,
                        new PointF(cx + s * (eyeDx * 0.52f) + ox, eyeY + 2.2f * u + oy),
                        new PointF(cx + s * (eyeDx * 0.62f) + ox, eyeY + 4.6f * u * scale + oy),
                        new PointF(cx + s * (eyeDx * 0.72f) + ox, eyeY + 6.4f * u * scale + oy),
                        new PointF(cx + s * (eyeDx * 0.68f) + ox, eyeY + 8.0f * u * scale + oy));
                break;

            case AvatarMarkStyle.FlameHashiraMark:
            case AvatarMarkStyle.FlameTotemCheek:
                var flx = mark == AvatarMarkStyle.FlameHashiraMark ? fx : cheekX;
                var fly = mark == AvatarMarkStyle.FlameHashiraMark ? fy : cheekY;
                g.FillPolygon(UiPaintCache.Brush(col), [new PointF(flx, fly - 3.6f * u * scale), new PointF(flx + 2.4f * u * scale, fly + 2.2f * u), new PointF(flx, fly + 0.8f * u), new PointF(flx - 2.4f * u * scale, fly + 2.2f * u)]);
                break;

            case AvatarMarkStyle.MistCloudMark:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(180, col)), fx - 4.2f * u * scale, fy - 1.4f * u, 5.2f * u * scale, 2.8f * u * scale);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(180, col)), fx - 1.0f * u, fy - 2.2f * u, 5.2f * u * scale, 3.0f * u * scale);
                break;

            case AvatarMarkStyle.WaterWaveMark:
            case AvatarMarkStyle.OceanWaveCheek:
                g.DrawArc(pen, cheekX - 3.5f * u * scale, cheekY - 1.6f * u, 4.0f * u * scale, 3.2f * u * scale, 180f, 180f);
                g.DrawArc(pen, cheekX, cheekY - 1.6f * u, 4.0f * u * scale, 3.2f * u * scale, 0f, 180f);
                break;

            case AvatarMarkStyle.NezhaLotusMark:
            case AvatarMarkStyle.LotusHuadian:
                var nfy = headCy - hr * 0.42f + oy;
                g.FillPolygon(UiPaintCache.Brush(col), [new PointF(fx, nfy - 3.8f * u * scale), new PointF(fx + 1.5f * u * scale, nfy + 2.0f * u), new PointF(fx - 1.5f * u * scale, nfy + 2.0f * u)]);
                g.FillPolygon(UiPaintCache.Brush(col), [new PointF(fx - 3.4f * u * scale, nfy - 1.2f * u), new PointF(fx - 0.5f * u, nfy + 1.9f * u), new PointF(fx - 2.2f * u * scale, nfy + 2.4f * u)]);
                g.FillPolygon(UiPaintCache.Brush(col), [new PointF(fx + 3.4f * u * scale, nfy - 1.2f * u), new PointF(fx + 0.5f * u, nfy + 1.9f * u), new PointF(fx + 2.2f * u * scale, nfy + 2.4f * u)]);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(251, 146, 60)), fx - 0.8f * u * scale, nfy + 0.2f * u, 1.6f * u * scale, 1.6f * u * scale);
                break;

            case AvatarMarkStyle.AobingDragonScale:
                DrawGemDiamond(g, fx, fy, 2.4f * u * scale, 3.2f * u * scale, Color.FromArgb(56, 189, 248), col);
                break;

            case AvatarMarkStyle.CinnabarDot:
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), fx - 1.6f * u * scale, fy - 1.6f * u * scale, 3.2f * u * scale, 3.2f * u * scale);
                break;

            case AvatarMarkStyle.PlumHuadian:
                DrawFlower(g, fx, headCy - hr * 0.42f + oy, 3.0f * u * scale, 5, col, Color.FromArgb(254, 240, 138));
                break;

            case AvatarMarkStyle.GoldSwordSigil:
                var sfy = headCy - hr * 0.44f + oy;
                var swp = UiPaintCache.Pen(col, MathF.Max(1.2f, 1.35f * u), roundCap: true);
                g.DrawLine(swp, fx, sfy - 3.4f * u * scale, fx, sfy + 2.8f * u * scale);
                g.DrawLine(swp, fx - 2.0f * u * scale, sfy - 1.0f * u, fx + 2.0f * u * scale, sfy - 1.0f * u);
                break;

            case AvatarMarkStyle.ButterflyTempleMark:
                DrawButterfly(g, cx + eyeDx * 1.18f + ox, eyeY - 1.5f * u + oy, 2.8f * u * scale, col, SwitcherPalette.BlendColor(col, Color.White, 0.5), col);
                break;

            case AvatarMarkStyle.HollowBoneMaskMark:
                g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - hr * 0.92f, eyeY - 4f * u), new PointF(cx - hr * 0.45f, eyeY - 2f * u), new PointF(cx - hr * 0.58f, eyeY + 5f * u), new PointF(cx - hr * 0.88f, eyeY + 4f * u)]);
                g.DrawLine(UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.2f, 1.3f * u)), cx - hr * 0.80f, eyeY - 2f * u, cx - hr * 0.65f, eyeY + 3.5f * u);
                break;

            case AvatarMarkStyle.TitanEyeShiftLines:
                foreach (var s in new[] { -1f, 1f })
                {
                    var tx2 = cx + s * eyeDx + ox;
                    g.DrawLine(thinPen, tx2 - 1.6f * u, eyeY + 3.2f * u, tx2 - 2.0f * u, eyeY + 6.4f * u * scale);
                    g.DrawLine(thinPen, tx2 + 1.6f * u, eyeY + 3.2f * u, tx2 + 2.0f * u, eyeY + 6.4f * u * scale);
                }
                break;

            case AvatarMarkStyle.EdgerunnerChromeLines:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.DrawLines(thinPen, [new PointF(cx + s * eyeDx * 1.25f, eyeY + 2.5f * u), new PointF(cx + s * eyeDx * 0.82f, eyeY + 4.8f * u), new PointF(cx + s * eyeDx * 0.68f, eyeY + 9.2f * u)]);
                }
                break;

            case AvatarMarkStyle.MechaBarcode:
                for (int i = 0; i < 5; i++)
                    g.DrawLine(UiPaintCache.Pen(col, i % 2 == 0 ? 1.4f : 0.8f), cheekX - 2.8f * u + i * 1.3f * u * scale, cheekY - 1.6f * u, cheekX - 2.8f * u + i * 1.3f * u * scale, cheekY + 1.8f * u);
                break;

            case AvatarMarkStyle.NeonDataStream:
                g.DrawLine(pen, cheekX - 3.2f * u * scale, cheekY - 1.2f * u, cheekX + 2.6f * u * scale, cheekY - 1.2f * u);
                g.DrawLine(thinPen, cheekX - 1.8f * u * scale, cheekY + 1.0f * u, cheekX + 3.2f * u * scale, cheekY + 1.0f * u);
                break;

            case AvatarMarkStyle.NoseBridgeBandage:
                var nb = Rectangle.Round(new RectangleF(cx - 4.4f * u * scale + ox, eyeY + 1.2f * u + oy, 8.8f * u * scale, 3.2f * u * scale));
                UiPaintCache.DrawRounded(g, nb, Color.FromArgb(255, 244, 232), col, 2);
                break;

            case AvatarMarkStyle.CrossCheekBandage:
                var st2 = g.Save();
                g.TranslateTransform(cheekX, cheekY);
                g.RotateTransform(25f);
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(-4f * u * scale, -1.4f * u * scale, 8f * u * scale, 2.8f * u * scale)), Color.FromArgb(255, 244, 232), col, 1);
                g.RotateTransform(-50f);
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(-4f * u * scale, -1.4f * u * scale, 8f * u * scale, 2.8f * u * scale)), Color.FromArgb(255, 244, 232), col, 1);
                g.Restore(st2);
                break;

            case AvatarMarkStyle.LipBeautyMole:
                g.FillEllipse(UiPaintCache.Brush(col), cx + 4.2f * u + ox, headCy + hr * 0.48f + oy, 1.7f * u * scale, 1.7f * u * scale);
                break;

            case AvatarMarkStyle.CrimsonEyelinerWing:
                var ep = UiPaintCache.Pen(col, MathF.Max(1.4f, 1.6f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawLine(ep, cx + s * (eyeDx + 2.2f * u), eyeY - 0.8f * u, cx + s * (eyeDx + 5.2f * u * scale), eyeY - 3.0f * u * scale);
                break;

            case AvatarMarkStyle.AstroMoonStarMark:
                DrawCrescent(g, fx - 1.2f * u, fy, 2.4f * u * scale, col, Color.FromArgb(255, 240, 228));
                DrawFourStar(g, fx + 2.6f * u * scale, fy - 0.6f * u, 1.8f * u * scale, col);
                break;

            case AvatarMarkStyle.ThornRoseMark:
                g.DrawArc(thinPen, cheekX - 3.4f * u, cheekY - 2.4f * u, 6.8f * u, 4.8f * u, 20f, 150f);
                DrawFlower(g, cheekX + 1.8f * u, cheekY, 2.2f * u * scale, 5, col, Color.DarkRed);
                break;

            case AvatarMarkStyle.JesterDiamondEye:
                DrawFourStar(g, cx - eyeDx + ox, eyeY + 5.0f * u + oy, 2.5f * u * scale, Color.FromArgb(236, 72, 153));
                DrawGemDiamond(g, cx + eyeDx + ox, eyeY + 5.0f * u + oy, 1.8f * u * scale, 2.4f * u * scale, Color.FromArgb(56, 189, 248), Color.FromArgb(56, 189, 248));
                break;

            case AvatarMarkStyle.GothCrossUnderEye:
                g.DrawLine(pen, cheekX, cheekY - 2.6f * u * scale, cheekX, cheekY + 3.4f * u * scale);
                g.DrawLine(pen, cheekX - 2.0f * u * scale, cheekY - 0.6f * u, cheekX + 2.0f * u * scale, cheekY - 0.6f * u);
                break;

            case AvatarMarkStyle.SnowflakeForehead:
                DrawSnowflake(g, fx, fy, 3.0f * u * scale, col);
                break;

            case AvatarMarkStyle.SteampunkGearMark:
                g.DrawEllipse(pen, cheekX - 2.4f * u * scale, cheekY - 2.4f * u * scale, 4.8f * u * scale, 4.8f * u * scale);
                g.DrawEllipse(thinPen, cheekX - 1.0f * u * scale, cheekY - 1.0f * u * scale, 2.0f * u * scale, 2.0f * u * scale);
                break;

            case AvatarMarkStyle.MusicNoteSticker:
                g.FillEllipse(UiPaintCache.Brush(col), cheekX - 1.4f * u, cheekY + 0.6f * u, 2.6f * u * scale, 2.0f * u * scale);
                g.DrawLine(pen, cheekX + 0.9f * u, cheekY + 1.2f * u, cheekX + 0.9f * u, cheekY - 3.2f * u * scale);
                break;

            case AvatarMarkStyle.RainbowSticker:
                Color[] rs = [Color.FromArgb(239, 68, 68), Color.FromArgb(250, 204, 21), Color.FromArgb(56, 189, 248)];
                for (int i = 0; i < 3; i++)
                    g.DrawArc(UiPaintCache.Pen(rs[i], MathF.Max(1.0f, 1.1f * u)), cheekX - (3.2f - i * 0.9f) * u, cheekY - (2.2f - i * 0.7f) * u, (6.4f - i * 1.8f) * u, (4.4f - i * 1.4f) * u, 180f, 180f);
                break;

            case AvatarMarkStyle.SailorMoonCrescent:
                DrawCrescent(g, fx, fy, 3.0f * u * scale, Color.FromArgb(250, 204, 21), Color.FromArgb(255, 244, 234));
                break;

            case AvatarMarkStyle.TaijiYinYangForehead:
                var tr = 3.0f * u * scale;
                g.FillEllipse(UiPaintCache.Brush(Color.White), fx - tr, fy - tr, tr * 2f, tr * 2f);
                g.FillPie(UiPaintCache.Brush(col), fx - tr, fy - tr, tr * 2f, tr * 2f, -90f, 180f);
                g.DrawEllipse(thinPen, fx - tr, fy - tr, tr * 2f, tr * 2f);
                break;

            case AvatarMarkStyle.DarkCrackCorruption:
                g.DrawLines(thinPen, [new PointF(cheekX - 3.0f * u * scale, cheekY - 3.5f * u), new PointF(cheekX - 0.5f * u, cheekY - 0.5f * u), new PointF(cheekX + 2.4f * u * scale, cheekY + 3.2f * u)]);
                g.DrawLine(thinPen, cheekX - 0.5f * u, cheekY - 0.5f * u, cheekX + 2.8f * u * scale, cheekY - 2.0f * u);
                break;
        }
    }
}
