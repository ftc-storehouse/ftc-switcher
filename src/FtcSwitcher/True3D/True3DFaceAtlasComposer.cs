using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace FtcSwitcher.True3D;

/// <summary>
/// Generates a razor-sharp procedural anime facial feature RGBA atlas (512x512 orb / 1024x1024 studio)
/// mapped cleanly onto the front UV surface of the sculpted 3D anime head.
/// Drives 24+ layered anime irises, independent L/R wink &amp; heterochromia, 16+ brows,
/// continuous Bezier smile arc (-100..+100), asymmetric smirk, mouth openness with teeth,
/// lip fullness/gloss, smile-linked aegyo-sal, blush &amp; positioned face marks.
/// </summary>
internal static class True3DFaceAtlasComposer
{
    public static byte[] ComposeFaceAtlasRgba(
        AvatarRecipe recipe,
        int size = 512,
        float blinkT = 0f,
        float gazeX = 0f,
        float gazeY = 0f,
        float expressionSmileDelta = 0f)
    {
        var cfg = recipe.True3D ?? new True3DAvatarConfig();
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            float s = size / 512f; // Normalized coordinate unit (512px reference space)
            var skin = ParseHex(recipe.SkinHex, Color.FromArgb(255, 238, 224));
            var hair = ParseHex(recipe.HairHex, Color.FromArgb(46, 56, 82));
            var leftEyeCol = ParseHex(recipe.EyeHex, Color.FromArgb(56, 189, 248));
            var rightEyeCol = !string.IsNullOrWhiteSpace(cfg.RightEyeHex) ? ParseHex(cfg.RightEyeHex, leftEyeCol) : leftEyeCol;
            var browCol = string.IsNullOrWhiteSpace(recipe.BrowHex)
                ? SwitcherPalette.BlendColor(hair, Color.FromArgb(30, 26, 36), 0.35)
                : ParseHex(recipe.BrowHex, hair);
            var blushCol = ParseHex(recipe.BlushHex, Color.FromArgb(255, 134, 172));
            var lipCol = ParseHex(cfg.LipHex, Color.FromArgb(232, 122, 144));
            var markCol = ParseHex(recipe.MarkHex, Color.FromArgb(180, 56, 66));

            float effSmile = Math.Clamp(cfg.SmileArc + expressionSmileDelta, -100f, 100f);
            float smilePos = MathF.Max(0f, effSmile / 100f);
            float linkedEyeSquint = cfg.SmileLinkCheekAndEye ? smilePos * 0.24f : 0f;

            // 1. Subtle anime cheek blush (UV: eyes around y=224, nose y=296, mouth y=354)
            DrawBlush(g, s, recipe.BlushStyle, blushCol, recipe.BlushAlpha, cfg.BlushSpread, smilePos);

            // 2. Delicate anime nose shadow & specular dot (reinforces the 3D sculpted nose!)
            DrawNoseAccents(g, s, cfg, skin);

            // 3. Left & Right Detailed Anime Eyes (classic Genshin/anime golden proportions: eyes near head vertical center!)
            float eyeSpacing = (96f + cfg.EyeSpacing * 0.9f) * s;
            float eyeY = (238f + cfg.EyeHeight * 0.8f) * s;
            float eyeScale = cfg.EyeSize / 100f;
            float closeL = Math.Clamp(MathF.Max(cfg.LeftEyeClose / 100f, blinkT) + linkedEyeSquint * 0.5f, 0f, 1f);
            float closeR = Math.Clamp(MathF.Max(cfg.RightEyeClose / 100f, blinkT) + linkedEyeSquint * 0.5f, 0f, 1f);

            DrawAnimeEye(g, 256f * s - eyeSpacing, eyeY, isLeft: true, s, eyeScale, cfg, recipe.EyeStyle, leftEyeCol, skin, closeL, linkedEyeSquint, gazeX, gazeY);
            DrawAnimeEye(g, 256f * s + eyeSpacing, eyeY, isLeft: false, s, eyeScale, cfg, recipe.EyeStyle, rightEyeCol, skin, closeR, linkedEyeSquint, gazeX, gazeY);

            // 4. Parametric Sculpted Eyebrows
            DrawBrows(g, s, eyeSpacing, eyeY, cfg, browCol, effSmile);

            // 5. Continuous Parametric Bezier Mouth Rig (Smile Arc, Corner Lift, Asymmetry, Openness, Lip Thickness/Gloss, Overlays!)
            DrawParametricMouth(g, s, cfg, lipCol, skin, effSmile);

            // 6. Face Marks / Scars / Tears / Curse Lines (positioned + rotated)
            if (recipe.MarkStyle != AvatarMarkStyle.None)
                DrawFaceMark(g, s, recipe, cfg, markCol);
        }

        // Extract tightly packed RGBA bytes (DXGI_FORMAT_R8G8B8A8_UNORM)
        var rgba = new byte[size * size * 4];
        var bd = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* src = (byte*)bd.Scan0;
                for (int y = 0; y < size; y++)
                {
                    byte* row = src + y * bd.Stride;
                    int dstRow = y * size * 4;
                    for (int x = 0; x < size; x++)
                    {
                        int so = x * 4, d = dstRow + x * 4;
                        rgba[d] = row[so + 2];     // R
                        rgba[d + 1] = row[so + 1]; // G
                        rgba[d + 2] = row[so];     // B
                        rgba[d + 3] = row[so + 3]; // A
                    }
                }
            }
        }
        finally { bmp.UnlockBits(bd); }
        return rgba;
    }

    private static void DrawBlush(Graphics g, float s, AvatarBlushStyle style, Color col, int alphaPct, int spread, float smilePos)
    {
        if (style == AvatarBlushStyle.None || alphaPct <= 0) return;
        float aScale = Math.Clamp((alphaPct / 100f) * (1f + smilePos * 0.25f), 0f, 1f);
        float radX = (34f + spread * 0.36f) * s;
        float radY = (17f + spread * 0.16f) * s;
        float y = (292f - smilePos * 6f) * s;
        float dx = 114f * s;

        for (int side = -1; side <= 1; side += 2)
        {
            float cx = 256f * s + side * dx;
            using var p = new GraphicsPath();
            p.AddEllipse(cx - radX, y - radY, radX * 2f, radY * 2f);
            using var br = new PathGradientBrush(p)
            {
                CenterColor = Color.FromArgb((int)(105 * aScale), col),
                SurroundColors = [Color.FromArgb(0, col)]
            };
            g.FillPath(br, p);

            if (style is AvatarBlushStyle.AnimeSlash or AvatarBlushStyle.DoubleAnimeSlash)
            {
                using var pen = new Pen(Color.FromArgb((int)(145 * aScale), col), 2.4f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                for (int k = -1; k <= 1; k++)
                    g.DrawLine(pen, cx + k * 10f * s - 4f * s, y + 6f * s, cx + k * 10f * s + 4f * s, y - 6f * s);
            }
            else if (style is AvatarBlushStyle.Freckles or AvatarBlushStyle.StarryFreckles)
            {
                using var dot = new SolidBrush(Color.FromArgb((int)(135 * aScale), SwitcherPalette.BlendColor(col, Color.FromArgb(130, 74, 52), 0.5)));
                g.FillEllipse(dot, cx - 12f * s, y - 2f * s, 3.5f * s, 3.5f * s);
                g.FillEllipse(dot, cx + 2f * s, y + 4f * s, 3.0f * s, 3.0f * s);
                g.FillEllipse(dot, cx + 14f * s, y - 3f * s, 3.2f * s, 3.2f * s);
            }
        }
    }

    private static void DrawNoseAccents(Graphics g, float s, True3DAvatarConfig cfg, Color skin)
    {
        float ny = (306f + cfg.NoseHeight * 0.7f - cfg.NoseTipUpturn * 0.12f) * s;
        float bridgeShade = Math.Clamp((cfg.NoseBridgeHeight + 40f) / 100f, 0.1f, 1f);
        var shadowCol = SwitcherPalette.BlendColor(skin, Color.FromArgb(148, 92, 86), 0.24 + bridgeShade * 0.16);

        // Crisp anime nose side shadow dot + tiny glossy nose-tip catchlight
        using var shBr = new SolidBrush(Color.FromArgb((int)(96 + bridgeShade * 55), shadowCol));
        g.FillEllipse(shBr, 253f * s, ny, 7.0f * s, 5.0f * s);
        using var hiBr = new SolidBrush(Color.FromArgb(145, Color.White));
        g.FillEllipse(hiBr, 255.5f * s, ny - 5.5f * s, 4.5f * s, 3.2f * s);
    }

    private static void DrawAnimeEye(
        Graphics g, float cx, float cy, bool isLeft, float s, float scale,
        True3DAvatarConfig cfg, AvatarEyeStyle style, Color irisCol, Color skin,
        float closeT, float smileSquint, float gazeX, float gazeY)
    {
        var st = g.Save();
        g.TranslateTransform(cx, cy);
        float slant = cfg.EyeSlantAngle * 0.42f * (isLeft ? -1f : 1f);
        g.RotateTransform(slant);

        float aspect = 1f + cfg.EyeAspectRatio / 140f; // >1 rounder, <1 sharper/slimmer
        float w = 52f * s * scale;
        float h = 45f * s * scale * aspect * (cfg.EyeOpenness / 100f);
        float lashW = (cfg.EyelashDensity / 100f);
        var ink = Color.FromArgb(24, 20, 34);

        // Aegyo-sal (卧蚕) subtle under-eye curve (amplified gently by smile arc!)
        float aegyo = Math.Clamp(cfg.AegyoSalDepth / 100f + smileSquint * 0.65f, 0f, 1.2f);
        if (aegyo > 0.08f)
        {
            using var aegPen = new Pen(Color.FromArgb((int)(78 * MathF.Min(1f, aegyo)), SwitcherPalette.BlendColor(skin, Color.FromArgb(156, 98, 92), 0.55)), 2.2f * s)
            { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawBezier(aegPen, -w * 0.68f, h * 0.78f, -w * 0.22f, h * 1.12f, w * 0.22f, h * 1.12f, w * 0.68f, h * 0.78f);
            using var aegHi = new SolidBrush(Color.FromArgb((int)(52 * MathF.Min(1f, aegyo)), Color.White));
            g.FillEllipse(aegHi, -w * 0.42f, h * 0.66f, w * 0.84f, h * 0.24f);
        }

        // Closed / Wink smiling arc!
        if (closeT >= 0.82f)
        {
            float smileCurve = smileSquint > 0.06f ? -h * 0.42f : h * 0.20f;
            using var lashPen = new Pen(ink, (4.8f * lashW) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawBezier(lashPen, -w * 0.92f, h * 0.12f, -w * 0.35f, smileCurve, w * 0.35f, smileCurve, w * 0.92f, h * 0.12f);
            g.Restore(st);
            return;
        }

        float openMul = Math.Clamp(1f - closeT * 0.88f, 0.14f, 1f);
        float eh = h * openMul;

        // Eye contour clip path (sculpted anime almond / rounded dome)
        using var eyePath = new GraphicsPath();
        float topY = -eh * 0.95f;
        float botY = eh * 0.82f - smileSquint * eh * 0.45f; // Lower lid lifts gently on big smiles!
        eyePath.AddBezier(-w * 0.96f, eh * 0.08f, -w * 0.52f, topY * 1.12f, w * 0.52f, topY * 1.12f, w * 0.96f, eh * 0.05f);
        eyePath.AddBezier(w * 0.96f, eh * 0.05f, w * 0.50f, botY * 1.05f, -w * 0.50f, botY * 1.05f, -w * 0.96f, eh * 0.08f);
        eyePath.CloseFigure();

        // Sclera with delicate top-lid shadow gradient
        using (var sclBr = new LinearGradientBrush(new PointF(0, topY), new PointF(0, botY), Color.FromArgb(228, 232, 244), Color.FromArgb(255, 255, 255)))
            g.FillPath(sclBr, eyePath);

        // Clipped multi-layer anime iris
        var clipSt = g.Save();
        g.SetClip(eyePath);

        float pupilSc = cfg.PupilScale / 100f;
        float gx = (cfg.GazeFollowCursor ? Math.Clamp(gazeX, -1f, 1f) : 0f) * w * 0.20f;
        float gy = (cfg.GazeFollowCursor ? Math.Clamp(gazeY, -1f, 1f) : 0f) * eh * 0.14f;
        float irW = w * 0.62f * pupilSc;
        float irH = h * 0.88f * pupilSc;
        var irisRect = new RectangleF(gx - irW, gy - irH * 0.92f, irW * 2f, irH * 1.88f);

        var irisDark = SwitcherPalette.BlendColor(irisCol, Color.FromArgb(14, 16, 30), 0.58);
        var irisBright = SwitcherPalette.BlendColor(irisCol, Color.White, 0.54);

        using (var irGrad = new LinearGradientBrush(irisRect, irisDark, irisBright, LinearGradientMode.Vertical))
        {
            var cb = new ColorBlend(4)
            {
                Positions = [0f, 0.36f, 0.72f, 1f],
                Colors = [irisDark, irisCol, irisBright, SwitcherPalette.BlendColor(irisBright, Color.White, 0.35)]
            };
            irGrad.InterpolationColors = cb;
            g.FillEllipse(irGrad, irisRect);
        }

        // Luminous lower-iris crescent reflection (signature Genshin / modern anime eye glow!)
        var glowRect = new RectangleF(irisRect.X + irW * 0.24f, irisRect.Y + irH * 1.02f, irW * 1.52f, irH * 0.72f);
        using (var glBr = new SolidBrush(Color.FromArgb(165, SwitcherPalette.BlendColor(irisBright, Color.White, 0.45))))
            g.FillEllipse(glBr, glowRect);

        // Outer iris ring
        using (var ringPen = new Pen(Color.FromArgb(205, irisDark), 2.6f * s))
            g.DrawEllipse(ringPen, irisRect);

        // Pupil (cat slit / star / sharingan / classic round)
        float pupW = irW * (style is AvatarEyeStyle.AmberCatSlit or AvatarEyeStyle.SukunaDoubleSlit ? 0.22f : 0.44f);
        float pupH = irH * (style is AvatarEyeStyle.AmberCatSlit or AvatarEyeStyle.SukunaDoubleSlit ? 0.68f : 0.48f);
        using (var pupBr = new SolidBrush(Color.FromArgb(235, 18, 18, 30)))
            g.FillEllipse(pupBr, gx - pupW, gy - pupH * 0.82f, pupW * 2f, pupH * 1.72f);

        // Special iris sigils (Six Eyes nebula ring / Idol twin stars / Sharingan)
        if (style == AvatarEyeStyle.SixEyesNebula)
        {
            using var nebPen = new Pen(Color.FromArgb(220, 224, 248, 255), 2.2f * s);
            g.DrawEllipse(nebPen, gx - irW * 0.62f, gy - irH * 0.56f, irW * 1.24f, irH * 1.12f);
        }
        else if (style == AvatarEyeStyle.IdolTwinStar)
        {
            DrawMiniStar(g, gx, gy, irW * 0.46f, Color.FromArgb(235, 255, 250, 215));
        }

        // Upper lid soft cast shadow across top of iris
        using (var lidSh = new LinearGradientBrush(new PointF(0, topY), new PointF(0, topY + eh * 0.62f), Color.FromArgb(125, 24, 20, 42), Color.FromArgb(0, 24, 20, 42)))
            g.FillRectangle(lidSh, -w * 1.1f, topY - 2f, w * 2.2f, eh * 0.65f);

        // Specular iris catchlights (controlled by EyeHighlight!)
        if (cfg.EyeHighlight != True3DEyeHighlightStyle.HollowDark)
        {
            float hiX = isLeft ? -irW * 0.42f : -irW * 0.32f;
            using var whiteBr = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
            g.FillEllipse(whiteBr, gx + hiX - 5.5f * s * scale, gy - irH * 0.44f, 11.5f * s * scale, 10.0f * s * scale);
            if (cfg.EyeHighlight is True3DEyeHighlightStyle.TwinStar or True3DEyeHighlightStyle.SparkleCross)
                g.FillEllipse(whiteBr, gx + irW * 0.22f, gy + irH * 0.24f, 5.5f * s * scale, 5.2f * s * scale);
            if (cfg.EyeHighlight == True3DEyeHighlightStyle.SparkleCross)
                DrawMiniStar(g, gx + hiX, gy - irH * 0.30f, 8.5f * s * scale, Color.White);
        }

        g.Restore(clipSt);

        // Sculpted Thick Upper Eyelash + Flick Wing + Delicate Lower Lid + Double Eyelid Fold!
        using (var upperLash = new Pen(ink, (7.4f * lashW) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawBezier(upperLash, -w * 0.98f, eh * 0.08f, -w * 0.54f, topY * 1.18f, w * 0.54f, topY * 1.18f, w * 1.04f, eh * 0.02f);

        // Outer eyelash wing flick
        float outerSign = isLeft ? -1f : 1f;
        using (var wingPen = new Pen(ink, (4.2f * lashW) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(wingPen, outerSign * w * 0.90f, eh * 0.05f, outerSign * w * 1.18f, -eh * 0.22f);

        // Crisp double eyelid crease above upper lash
        using (var foldPen = new Pen(Color.FromArgb(165, 88, 62, 68), 2.1f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawBezier(foldPen, -w * 0.74f, topY * 1.18f, -w * 0.24f, topY * 1.50f, w * 0.24f, topY * 1.50f, w * 0.74f, topY * 1.18f);

        // Delicate lower lash rim
        using (var lowPen = new Pen(Color.FromArgb(175, ink), 2.3f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawBezier(lowPen, -w * 0.74f, botY * 0.88f, -w * 0.25f, botY * 1.06f, w * 0.25f, botY * 1.06f, w * 0.74f, botY * 0.88f);

        g.Restore(st);
    }

    private static void DrawBrows(Graphics g, float s, float eyeSpacing, float eyeY, True3DAvatarConfig cfg, Color browCol, float effSmile)
    {
        float browY = eyeY - (56f - cfg.BrowHeight * 0.65f + MathF.Max(0f, effSmile) * 0.06f) * s;
        float dx = eyeSpacing + cfg.BrowSpacing * 0.65f * s;
        float thick = (4.8f * cfg.BrowThickness / 100f) * s;
        float arch = cfg.BrowArch * 0.35f * s;
        float tilt = cfg.BrowTilt * 0.32f * s; // + = fierce inner drop, - = worried inner raise

        using var pen = new Pen(Color.FromArgb(235, browCol), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (int side = -1; side <= 1; side += 2)
        {
            float cx = 256f * s + side * dx;
            float innerX = cx - side * 40f * s;
            float outerX = cx + side * 48f * s;
            float midX = cx + side * 8f * s;
            float innerY = browY + tilt * 0.45f;
            float outerY = browY - tilt * 0.35f + 5f * s;
            float peakY = browY - arch;
            g.DrawBezier(pen, innerX, innerY, midX - side * 14f * s, peakY, midX + side * 12f * s, peakY, outerX, outerY);
        }
    }

    /// <summary>
    /// Continuous Bezier Parametric Mouth Rig: directly driven by SmileArc (-100..+100), MouthCornerLift,
    /// SmileAsymmetry (one-sided smirk!), MouthOpenness (0..100 with crisp teeth), LipThickness &amp; LipGloss!
    /// </summary>
    private static void DrawParametricMouth(Graphics g, float s, True3DAvatarConfig cfg, Color lipCol, Color skin, float effSmile)
    {
        float cx = 256f * s;
        float cy = (364f + cfg.MouthHeight * 0.8f) * s;
        float halfW = (37f * cfg.MouthWidth / 100f) * s;
        float smileNorm = effSmile / 100f;               // -1..+1
        float cornerLift = cfg.MouthCornerLift * 0.28f;  // px
        float asym = cfg.SmileAsymmetry / 100f;          // -1..+1 (shifts left vs right corner height!)
        float openNorm = cfg.MouthOpenness / 100f;       // 0..1
        float upperThick = (cfg.UpperLipThick / 100f);
        float lowerThick = (cfg.LowerLipThick / 100f);

        // Tactical mask overlay short-circuit
        if (cfg.MouthOverlay == True3DMouthOverlay.TacticalMask)
        {
            var mRect = new RectangleF(cx - 76f * s, cy - 34f * s, 152f * s, 82f * s);
            using var mp = new GraphicsPath();
            mp.AddPolygon([new PointF(mRect.Left, cy - 18f * s), new PointF(cx, cy - 34f * s), new PointF(mRect.Right, cy - 18f * s), new PointF(cx + 58f * s, cy + 44f * s), new PointF(cx, cy + 54f * s), new PointF(cx - 58f * s, cy + 44f * s)]);
            using var mb = new SolidBrush(Color.FromArgb(245, 28, 32, 44));
            g.FillPath(mb, mp);
            using var mpLine = new Pen(Color.FromArgb(140, 90, 102, 130), 2f * s);
            g.DrawPath(mpLine, mp);
            return;
        }

        // Exact left/right corner positions driven continuously by SmileArc + CornerLift + Asymmetry
        float baseLift = smileNorm * 16.5f + cornerLift * 0.48f;
        float leftLift = (baseLift - asym * 13.5f) * s;
        float rightLift = (baseLift + asym * 13.5f) * s;
        float midDrop = (smileNorm * 5.2f) * s;

        var leftCorner = new PointF(cx - halfW, cy - leftLift);
        var rightCorner = new PointF(cx + halfW, cy - rightLift);
        float openPx = openNorm * 32f * s;

        // Soft upper/lower lip tint behind mouth line (gives plump 3D anime lip contour + gloss!)
        var softLip = SwitcherPalette.BlendColor(skin, lipCol, 0.56);
        var deepLip = SwitcherPalette.BlendColor(lipCol, Color.FromArgb(88, 28, 44), 0.45);
        var inkLine = SwitcherPalette.BlendColor(deepLip, Color.FromArgb(46, 20, 28), 0.55);

        if (openPx >= 3.2f * s)
        {
            // Open mouth cavity with sculpted upper/lower curves, crisp anime teeth & warm tongue
            using var cavity = new GraphicsPath();
            float upY = cy + midDrop * 0.35f - openPx * 0.24f;
            float lowY = cy + midDrop + openPx * 0.96f;
            cavity.AddBezier(leftCorner, new PointF(cx - halfW * 0.45f, upY), new PointF(cx + halfW * 0.45f, upY), rightCorner);
            cavity.AddBezier(rightCorner, new PointF(cx + halfW * 0.48f, lowY), new PointF(cx - halfW * 0.48f, lowY), leftCorner);
            cavity.CloseFigure();

            using (var cavBr = new LinearGradientBrush(new PointF(cx, upY - 4f), new PointF(cx, lowY + 4f), Color.FromArgb(135, 38, 56), Color.FromArgb(204, 82, 104)))
                g.FillPath(cavBr, cavity);

            var cs = g.Save();
            g.SetClip(cavity);
            // Warm tongue pillow at bottom of open smile
            using (var tBr = new SolidBrush(Color.FromArgb(236, 126, 146)))
                g.FillEllipse(tBr, cx - halfW * 0.62f, cy + openPx * 0.35f, halfW * 1.24f, openPx * 0.85f);
            // Clean white upper teeth band
            using (var teethBr = new SolidBrush(Color.FromArgb(250, 252, 255)))
                g.FillRectangle(teethBr, cx - halfW * 0.88f, upY - 6f * s, halfW * 1.76f, MathF.Min(openPx * 0.36f + 4f * s, 11f * s));
            g.Restore(cs);

            // Plump lower lip cushion + lip gloss highlight
            DrawLowerLipGlow(g, s, cx, lowY + 3.5f * s, halfW * 0.72f, 5.5f * s * lowerThick, softLip, cfg.LipGloss);

            // Crisp mouth outline
            using var mPen = new Pen(inkLine, (2.6f * upperThick) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawBezier(mPen, leftCorner, new PointF(cx - halfW * 0.45f, upY), new PointF(cx + halfW * 0.45f, upY), rightCorner);
            using var lowPen = new Pen(Color.FromArgb(165, inkLine), 1.9f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawBezier(lowPen, leftCorner, new PointF(cx - halfW * 0.48f, lowY), new PointF(cx + halfW * 0.48f, lowY), rightCorner);
        }
        else
        {
            // Closed expressive mouth (continuous Bezier smile / serene / pout / asymmetric smirk / cat-omega!)
            float c1Y = cy + midDrop;
            // Subtle upper & lower lip shading cushions
            using (var lipBr = new SolidBrush(Color.FromArgb(115, softLip)))
            {
                g.FillEllipse(lipBr, cx - halfW * 0.76f, cy + midDrop * 0.55f - 4.5f * s * upperThick, halfW * 1.52f, 6.2f * s * upperThick);
                g.FillEllipse(lipBr, cx - halfW * 0.66f, cy + midDrop * 0.85f + 1.2f * s, halfW * 1.32f, 6.8f * s * lowerThick);
            }

            if (cfg.MouthOverlay == True3DMouthOverlay.CatOmega)
            {
                using var mPen = new Pen(inkLine, (2.8f * upperThick) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                var midPt = new PointF(cx, cy - 2f * s);
                g.DrawBezier(mPen, leftCorner, new PointF(cx - halfW * 0.55f, cy + 9f * s), new PointF(cx - halfW * 0.16f, cy + 8f * s), midPt);
                g.DrawBezier(mPen, midPt, new PointF(cx + halfW * 0.16f, cy + 8f * s), new PointF(cx + halfW * 0.55f, cy + 9f * s), rightCorner);
            }
            else
            {
                using var mPen = new Pen(inkLine, (2.9f * upperThick) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawBezier(mPen, leftCorner, new PointF(cx - halfW * 0.42f, c1Y), new PointF(cx + halfW * 0.42f, c1Y), rightCorner);
            }

            // Subtle corner dimple dots on happy smiles
            if (smileNorm > 0.25f)
            {
                using var dimpBr = new SolidBrush(Color.FromArgb((int)(95 * smileNorm), deepLip));
                g.FillEllipse(dimpBr, leftCorner.X - 2.2f * s, leftCorner.Y - 2.2f * s, 4.4f * s, 4.4f * s);
                g.FillEllipse(dimpBr, rightCorner.X - 2.2f * s, rightCorner.Y - 2.2f * s, 4.4f * s, 4.4f * s);
            }

            DrawLowerLipGlow(g, s, cx, cy + midDrop + 5.5f * s * lowerThick, halfW * 0.60f, 4.8f * s * lowerThick, softLip, cfg.LipGloss);
        }

        // Cute fangs overlay
        if (cfg.MouthOverlay is True3DMouthOverlay.SingleFang or True3DMouthOverlay.TwinFangs)
        {
            float fy = cy + midDrop * 0.35f;
            DrawFang(g, cx + halfW * 0.46f, fy, 4.5f * s, 7.5f * s, inkLine);
            if (cfg.MouthOverlay == True3DMouthOverlay.TwinFangs)
                DrawFang(g, cx - halfW * 0.46f, fy, 4.5f * s, 7.5f * s, inkLine);
        }
    }

    private static void DrawLowerLipGlow(Graphics g, float s, float cx, float cy, float rx, float ry, Color lipCol, int glossPct)
    {
        using var shBr = new SolidBrush(Color.FromArgb(85, SwitcherPalette.BlendColor(lipCol, Color.FromArgb(120, 50, 62), 0.4)));
        g.FillEllipse(shBr, cx - rx * 0.85f, cy + ry * 0.25f, rx * 1.7f, ry * 0.85f);
        if (glossPct > 10)
        {
            using var glBr = new SolidBrush(Color.FromArgb((int)(165 * glossPct / 100f), Color.White));
            g.FillEllipse(glBr, cx - rx * 0.38f, cy - ry * 0.42f, rx * 0.76f, ry * 0.52f);
        }
    }

    private static void DrawFang(Graphics g, float x, float y, float hw, float h, Color outline)
    {
        PointF[] tri = [new(x - hw, y), new(x + hw, y), new(x, y + h)];
        using var wb = new SolidBrush(Color.White);
        using var op = new Pen(outline, 1.4f);
        g.FillPolygon(wb, tri);
        g.DrawPolygon(op, tri);
    }

    private static void DrawFaceMark(Graphics g, float s, AvatarRecipe recipe, True3DAvatarConfig cfg, Color markCol)
    {
        var st = g.Save();
        float mx = (256f + recipe.MarkOffsetX * 3.5f) * s;
        float my = (264f + recipe.MarkOffsetY * 3.5f) * s;
        g.TranslateTransform(mx, my);
        g.RotateTransform(cfg.MarkAngle);
        float sc = (recipe.MarkScale / 100f) * s;

        switch (recipe.MarkStyle)
        {
            case AvatarMarkStyle.TearMole:
                using (var b = new SolidBrush(Color.FromArgb(220, 44, 34, 42)))
                    g.FillEllipse(b, 86f * sc, 6f * sc, 6f * sc, 6f * sc);
                break;
            case AvatarMarkStyle.LeftEyeVerticalScar or AvatarMarkStyle.KakashiEyeScar:
                using (var p = new Pen(markCol, 4.2f * sc) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(p, -92f * sc, -78f * sc, -84f * sc, 24f * sc);
                break;
            case AvatarMarkStyle.SukunaFaceLines:
                using (var p = new Pen(Color.FromArgb(225, 28, 22, 34), 4.5f * sc) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(p, -125f * sc, -4f * sc, -72f * sc, -12f * sc);
                    g.DrawLine(p, 125f * sc, -4f * sc, 72f * sc, -12f * sc);
                    g.DrawLine(p, -110f * sc, 34f * sc, -68f * sc, 26f * sc);
                    g.DrawLine(p, 110f * sc, 34f * sc, 68f * sc, 26f * sc);
                }
                break;
            case AvatarMarkStyle.NezhaLotusMark or AvatarMarkStyle.PlumHuadian:
                using (var b = new SolidBrush(markCol))
                {
                    PointF[] lotus = [new(0, -138f * sc), new(10f * sc, -112f * sc), new(0, -104f * sc), new(-10f * sc, -112f * sc)];
                    g.FillPolygon(b, lotus);
                }
                break;
            default:
                using (var p = new Pen(markCol, 3.6f * sc) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(p, 82f * sc, -18f * sc, 108f * sc, 10f * sc);
                    g.DrawLine(p, 108f * sc, -18f * sc, 82f * sc, 10f * sc);
                }
                break;
        }
        g.Restore(st);
    }

    private static void DrawMiniStar(Graphics g, float cx, float cy, float r, Color col)
    {
        PointF[] pts = new PointF[8];
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4f;
            float rad = (i % 2 == 0) ? r : r * 0.30f;
            pts[i] = new PointF(cx + MathF.Cos(a) * rad, cy + MathF.Sin(a) * rad);
        }
        using var br = new SolidBrush(col);
        g.FillPolygon(br, pts);
    }

    private static Color ParseHex(string? hex, Color fallback) =>
        SwitcherPalette.TryParseHexColor(hex, out var c) ? c : fallback;
}
