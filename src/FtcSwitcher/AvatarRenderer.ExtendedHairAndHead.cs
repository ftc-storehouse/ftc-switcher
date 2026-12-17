using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal static partial class AvatarRenderer
{
    // ==================== Extended Front Hair (+54) ====================

    private static void DrawExtendedFrontHair(Graphics g, float cx, float headCy, float hr, float u, float topY, float browY,
        AvatarFrontHairStyle style, Color hair, Color hi, Color ink, float ol, float offY)
    {
        var br = UiPaintCache.Brush(hair);
        var hiBr = UiPaintCache.Brush(hi);
        var pen = UiPaintCache.Pen(Color.FromArgb(185, ink), MathF.Max(0.95f, 1.05f * u * ol), roundCap: true);
        using var p = new GraphicsPath();

        void AddSpikyCrown(float peakMul, float dropMul, int teeth)
        {
            var pts = new List<PointF> { new(cx - hr * 1.06f, headCy - hr * 0.06f + offY), new(cx - hr * 1.18f, topY + hr * 0.24f) };
            for (int i = 0; i < teeth; i++)
            {
                float t = (i + 0.5f) / teeth;
                float x = cx - hr * 0.92f + t * hr * 1.84f;
                float yPeak = topY - hr * ((i % 2 == 0 ? peakMul : peakMul * 0.55f));
                pts.Add(new PointF(x, yPeak));
                if (i < teeth - 1)
                    pts.Add(new PointF(x + hr * 0.92f / teeth, topY + hr * 0.04f));
            }
            pts.Add(new PointF(cx + hr * 1.18f, topY + hr * 0.24f));
            pts.Add(new PointF(cx + hr * 1.06f, headCy - hr * 0.06f + offY));
            for (int i = teeth; i >= 0; i--)
            {
                float x = cx - hr * 0.96f + (i / (float)teeth) * hr * 1.92f;
                float y = browY + (i % 2 == 0 ? hr * dropMul : -hr * 0.14f);
                pts.Add(new PointF(x, y));
            }
            p.AddPolygon(pts.ToArray());
        }

        void AddFramedPart(float sideDrop, float centerLift, float asymShift = 0f)
        {
            var joinY = topY + hr * 0.86f;
            p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.72f, 180f, 180f);
            p.AddBezier(new PointF(cx + hr * 1.06f, joinY), new PointF(cx + hr * 1.08f, headCy + hr * (sideDrop * 0.72f) + offY), new PointF(cx + hr * 0.96f, headCy + hr * sideDrop + offY), new PointF(cx + hr * 0.78f, headCy + hr * sideDrop + offY));
            p.AddBezier(new PointF(cx + hr * 0.78f, headCy + hr * sideDrop + offY), new PointF(cx + hr * 0.74f, headCy + hr * (sideDrop * 0.42f) + offY), new PointF(cx + hr * 0.66f, browY + hr * 0.08f), new PointF(cx + hr * 0.56f, browY + hr * 0.02f));
            p.AddBezier(new PointF(cx + hr * 0.56f, browY + hr * 0.02f), new PointF(cx + hr * 0.34f, topY + hr * (centerLift + 0.14f)), new PointF(cx + hr * (asymShift + 0.14f), topY + hr * (centerLift + 0.04f)), new PointF(cx + hr * asymShift, topY + hr * centerLift));
            p.AddBezier(new PointF(cx + hr * asymShift, topY + hr * centerLift), new PointF(cx + hr * (asymShift - 0.14f), topY + hr * (centerLift + 0.04f)), new PointF(cx - hr * 0.34f, topY + hr * (centerLift + 0.14f)), new PointF(cx - hr * 0.56f, browY + hr * 0.02f));
            p.AddBezier(new PointF(cx - hr * 0.56f, browY + hr * 0.02f), new PointF(cx - hr * 0.66f, browY + hr * 0.08f), new PointF(cx - hr * 0.74f, headCy + hr * (sideDrop * 0.42f) + offY), new PointF(cx - hr * 0.78f, headCy + hr * sideDrop + offY));
            p.AddBezier(new PointF(cx - hr * 0.78f, headCy + hr * sideDrop + offY), new PointF(cx - hr * 0.96f, headCy + hr * sideDrop + offY), new PointF(cx - hr * 1.08f, headCy + hr * (sideDrop * 0.72f) + offY), new PointF(cx - hr * 1.06f, joinY));
            p.CloseFigure();
        }

        switch (style)
        {
            case AvatarFrontHairStyle.TanjiroFlameFringe:
            case AvatarFrontHairStyle.FlameTipGradient:
                if (style == AvatarFrontHairStyle.TanjiroFlameFringe)
                {
                    // Swept-back Tanjiro spiky burgundy-black hair with authentic forehead gap exposing his left flame mark!
                    p.AddPolygon([
                        new PointF(cx - hr * 1.04f, headCy + hr * 0.02f + offY),
                        new PointF(cx - hr * 1.18f, topY + hr * 0.24f),
                        new PointF(cx - hr * 0.86f, topY - hr * 0.26f),
                        new PointF(cx - hr * 0.56f, topY - hr * 0.04f),
                        new PointF(cx - hr * 0.28f, topY - hr * 0.34f),
                        new PointF(cx, topY - hr * 0.06f),
                        new PointF(cx + hr * 0.30f, topY - hr * 0.34f),
                        new PointF(cx + hr * 0.62f, topY - hr * 0.04f),
                        new PointF(cx + hr * 0.90f, topY - hr * 0.24f),
                        new PointF(cx + hr * 1.18f, topY + hr * 0.26f),
                        new PointF(cx + hr * 1.04f, headCy + hr * 0.04f + offY),
                        new PointF(cx + hr * 0.78f, browY + hr * 0.06f),
                        new PointF(cx + hr * 0.46f, browY - hr * 0.14f),
                        new PointF(cx + hr * 0.18f, browY + hr * 0.04f),
                        new PointF(cx - hr * 0.04f, browY - hr * 0.28f),
                        // Lifted curve over Tanjiro's forehead flame scar on viewer-left!
                        new PointF(cx - hr * 0.38f, topY + hr * 0.26f),
                        new PointF(cx - hr * 0.74f, browY - hr * 0.24f),
                        new PointF(cx - hr * 0.90f, browY + hr * 0.04f)
                    ]);
                    DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                    var tipPen = UiPaintCache.Pen(Color.FromArgb(155, hi), MathF.Max(1.4f, 1.65f * u), roundCap: true);
                    for (int i = -2; i <= 2; i++)
                        g.DrawLine(tipPen, cx + i * hr * 0.34f, topY - hr * 0.06f, cx + i * hr * 0.38f, topY - hr * 0.24f);
                    return;
                }
                AddSpikyCrown(0.30f, 0.20f, 6);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                for (int i = -2; i <= 2; i++)
                    g.FillPolygon(hiBr, [new PointF(cx + i * hr * 0.34f - 2f * u, browY), new PointF(cx + i * hr * 0.34f, browY + 4.5f * u), new PointF(cx + i * hr * 0.34f + 2f * u, browY)]);
                return;

            case AvatarFrontHairStyle.GojoLooseSilver:
            case AvatarFrontHairStyle.DenjiJaggedMess:
            case AvatarFrontHairStyle.MegumiUrchinSpikes:
                AddSpikyCrown(style == AvatarFrontHairStyle.MegumiUrchinSpikes ? 0.36f : 0.16f, style == AvatarFrontHairStyle.GojoLooseSilver ? 0.28f : 0.22f, 7);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.LuffyTousledShort:
            case AvatarFrontHairStyle.NarutoSunSpikes:
            case AvatarFrontHairStyle.KakashiTiltSpikes:
                AddSpikyCrown(style == AvatarFrontHairStyle.LuffyTousledShort ? 0.14f : (style == AvatarFrontHairStyle.NarutoSunSpikes ? 0.36f : 0.38f), 0.14f, style == AvatarFrontHairStyle.NarutoSunSpikes ? 6 : 5);
                if (style == AvatarFrontHairStyle.KakashiTiltSpikes)
                {
                    var stk = g.Save();
                    g.TranslateTransform(cx, topY + hr * 0.4f);
                    g.RotateTransform(-14f);
                    g.TranslateTransform(-cx, -(topY + hr * 0.4f));
                    DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                    g.Restore(stk);
                    return;
                }
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                if (style == AvatarFrontHairStyle.NarutoSunSpikes)
                {
                    // Iconic Naruto flaring golden temple side-spikes peeking from under his Konoha headband!
                    var olPen = UiPaintCache.Pen(GetHairOutlineColor(hair), MathF.Max(0.85f, 0.95f * u * ol));
                    foreach (var s in new[] { -1f, 1f })
                    {
                        PointF[] sideSpike = [
                            new(cx + s * hr * 0.90f, headCy - hr * 0.44f + offY),
                            new(cx + s * hr * 1.24f, headCy - hr * 0.22f + offY),
                            new(cx + s * hr * 0.94f, headCy - hr * 0.08f + offY),
                            new(cx + s * hr * 1.18f, headCy + hr * 0.08f + offY),
                            new(cx + s * hr * 0.88f, headCy + hr * 0.10f + offY)
                        ];
                        g.FillPolygon(br, sideSpike);
                        g.DrawPolygon(olPen, sideSpike);
                    }
                }
                return;

            case AvatarFrontHairStyle.SasukeLongFrames:
                // Sleek tapered Uchiha cheek-framing strands (Itachi / Sasuke) with slender center part!
                p.AddArc(cx - hr * 1.04f, topY, hr * 2.08f, hr * 1.66f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.04f, topY + hr * 0.83f), new PointF(cx + hr * 1.00f, headCy + hr * 0.46f + offY), new PointF(cx + hr * 0.88f, headCy + hr * 0.88f + offY), new PointF(cx + hr * 0.72f, headCy + hr * 0.96f + offY));
                p.AddBezier(new PointF(cx + hr * 0.72f, headCy + hr * 0.96f + offY), new PointF(cx + hr * 0.74f, headCy + hr * 0.36f + offY), new PointF(cx + hr * 0.66f, browY + hr * 0.04f), new PointF(cx + hr * 0.50f, browY - hr * 0.04f));
                p.AddBezier(new PointF(cx + hr * 0.50f, browY - hr * 0.04f), new PointF(cx + hr * 0.26f, topY + hr * 0.46f), new PointF(cx + hr * 0.08f, topY + hr * 0.34f), new PointF(cx, topY + hr * 0.28f));
                p.AddBezier(new PointF(cx, topY + hr * 0.28f), new PointF(cx - hr * 0.08f, topY + hr * 0.34f), new PointF(cx - hr * 0.26f, topY + hr * 0.46f), new PointF(cx - hr * 0.50f, browY - hr * 0.04f));
                p.AddBezier(new PointF(cx - hr * 0.50f, browY - hr * 0.04f), new PointF(cx - hr * 0.66f, browY + hr * 0.04f), new PointF(cx - hr * 0.74f, headCy + hr * 0.36f + offY), new PointF(cx - hr * 0.72f, headCy + hr * 0.96f + offY));
                p.AddBezier(new PointF(cx - hr * 0.72f, headCy + hr * 0.96f + offY), new PointF(cx - hr * 0.88f, headCy + hr * 0.88f + offY), new PointF(cx - hr * 1.00f, headCy + hr * 0.46f + offY), new PointF(cx - hr * 1.04f, topY + hr * 0.83f));
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.SesshomaruSilverFrame:
            case AvatarFrontHairStyle.FrierenSymmPart:
            case AvatarFrontHairStyle.ZeroTwoPartedLong:
            case AvatarFrontHairStyle.ErenLoosePart:
                AddFramedPart(style is AvatarFrontHairStyle.FrierenSymmPart or AvatarFrontHairStyle.ZeroTwoPartedLong ? 0.72f : 0.56f, style == AvatarFrontHairStyle.ZeroTwoPartedLong ? 0.28f : 0.36f);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.LeviSideUndercut:
                // Iconic Levi sharp asymmetric parted undercut exposing clean shaven sides/ears!
                p.AddArc(cx - hr * 1.02f, topY - hr * 0.02f, hr * 2.04f, hr * 1.54f, 182f, 176f);
                p.AddLines([
                    new PointF(cx + hr * 1.02f, topY + hr * 0.76f),
                    new PointF(cx + hr * 0.96f, browY + hr * 0.14f),
                    new PointF(cx + hr * 0.70f, browY + hr * 0.18f),
                    new PointF(cx + hr * 0.42f, browY + hr * 0.04f),
                    new PointF(cx + hr * 0.16f, browY + hr * 0.14f),
                    new PointF(cx - hr * 0.14f, topY + hr * 0.34f),
                    new PointF(cx - hr * 0.36f, browY + hr * 0.12f),
                    new PointF(cx - hr * 0.64f, browY + hr * 0.04f),
                    new PointF(cx - hr * 0.92f, browY + hr * 0.16f),
                    new PointF(cx - hr * 1.02f, topY + hr * 0.76f)
                ]);
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.ZhongliCalmSweep:
            case AvatarFrontHairStyle.RaidenRoyalSweep:
            case AvatarFrontHairStyle.YorGentleSweep:
            case AvatarFrontHairStyle.KaitoKidWindSweep:
                AddFramedPart(style == AvatarFrontHairStyle.RaidenRoyalSweep ? 0.64f : 0.32f, 0.32f, 0.22f);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.AnyaSoftMBangs:
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.68f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.06f, topY + hr * 0.84f), new PointF(cx + hr * 1.06f, headCy + hr * 0.28f + offY), new PointF(cx + hr * 0.90f, headCy + hr * 0.36f + offY), new PointF(cx + hr * 0.72f, browY + hr * 0.08f));
                p.AddBezier(new PointF(cx + hr * 0.72f, browY + hr * 0.08f), new PointF(cx + hr * 0.52f, browY + hr * 0.02f), new PointF(cx + hr * 0.36f, browY - hr * 0.14f), new PointF(cx + hr * 0.24f, browY - hr * 0.04f));
                p.AddBezier(new PointF(cx + hr * 0.24f, browY - hr * 0.04f), new PointF(cx + hr * 0.14f, browY + hr * 0.08f), new PointF(cx + hr * 0.04f, browY + hr * 0.16f), new PointF(cx, browY + hr * 0.16f));
                p.AddBezier(new PointF(cx, browY + hr * 0.16f), new PointF(cx - hr * 0.04f, browY + hr * 0.16f), new PointF(cx - hr * 0.14f, browY + hr * 0.08f), new PointF(cx - hr * 0.24f, browY - hr * 0.04f));
                p.AddBezier(new PointF(cx - hr * 0.24f, browY - hr * 0.04f), new PointF(cx - hr * 0.36f, browY - hr * 0.14f), new PointF(cx - hr * 0.52f, browY + hr * 0.02f), new PointF(cx - hr * 0.72f, browY + hr * 0.08f));
                p.AddBezier(new PointF(cx - hr * 0.72f, browY + hr * 0.08f), new PointF(cx - hr * 0.90f, headCy + hr * 0.36f + offY), new PointF(cx - hr * 1.06f, headCy + hr * 0.28f + offY), new PointF(cx - hr * 1.06f, topY + hr * 0.84f));
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.MikuLongSideBlunt:
            case AvatarFrontHairStyle.HuTaoBluntFrames:
            case AvatarFrontHairStyle.ScaraHimeBowl:
            case AvatarFrontHairStyle.SleekBluntBobBangs:
                var sideLen = style == AvatarFrontHairStyle.MikuLongSideBlunt ? 0.96f : (style == AvatarFrontHairStyle.HuTaoBluntFrames ? 0.78f : 0.48f);
                var tipW = style == AvatarFrontHairStyle.MikuLongSideBlunt ? 0.88f : 0.78f;
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.68f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.06f, topY + hr * 0.84f), new PointF(cx + hr * 1.08f, headCy + hr * (sideLen * 0.65f) + offY), new PointF(cx + hr * 0.98f, headCy + hr * sideLen + offY), new PointF(cx + hr * tipW, headCy + hr * sideLen + offY));
                p.AddBezier(new PointF(cx + hr * tipW, headCy + hr * sideLen + offY), new PointF(cx + hr * 0.78f, headCy + hr * (sideLen * 0.45f) + offY), new PointF(cx + hr * 0.74f, browY + hr * 0.10f), new PointF(cx + hr * 0.68f, browY + hr * 0.06f));
                p.AddLine(cx + hr * 0.68f, browY + hr * 0.06f, cx + hr * 0.24f, browY + hr * 0.06f);
                p.AddLine(cx + hr * 0.24f, browY + hr * 0.06f, cx + hr * 0.14f, browY - hr * 0.08f);
                p.AddLine(cx + hr * 0.14f, browY - hr * 0.08f, cx + hr * 0.05f, browY + hr * 0.06f);
                p.AddLine(cx + hr * 0.05f, browY + hr * 0.06f, cx - hr * 0.28f, browY + hr * 0.06f);
                p.AddLine(cx - hr * 0.28f, browY + hr * 0.06f, cx - hr * 0.36f, browY - hr * 0.07f);
                p.AddLine(cx - hr * 0.36f, browY - hr * 0.07f, cx - hr * 0.45f, browY + hr * 0.06f);
                p.AddLine(cx - hr * 0.45f, browY + hr * 0.06f, cx - hr * 0.68f, browY + hr * 0.06f);
                p.AddBezier(new PointF(cx - hr * 0.68f, browY + hr * 0.06f), new PointF(cx - hr * 0.74f, browY + hr * 0.10f), new PointF(cx - hr * 0.78f, headCy + hr * (sideLen * 0.45f) + offY), new PointF(cx - hr * tipW, headCy + hr * sideLen + offY));
                p.AddBezier(new PointF(cx - hr * tipW, headCy + hr * sideLen + offY), new PointF(cx - hr * 0.98f, headCy + hr * sideLen + offY), new PointF(cx - hr * 1.08f, headCy + hr * (sideLen * 0.65f) + offY), new PointF(cx - hr * 1.06f, topY + hr * 0.84f));
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.RemAsymEyeCover:
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.70f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.06f, headCy + hr * 0.32f + offY), new PointF(cx + hr * 0.62f, browY + hr * 0.68f), new PointF(cx - hr * 0.05f, browY + hr * 0.14f), new PointF(cx - hr * 1.06f, browY + hr * 0.04f));
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.GetoSingleForeStrand:
            case AvatarFrontHairStyle.SlickOneDropStrand:
                p.AddArc(cx - hr * 1.02f, topY - hr * 0.06f, hr * 2.04f, hr * 1.48f, 185f, 170f);
                p.AddBezier(new PointF(cx + hr * 1.00f, headCy - hr * 0.28f + offY), new PointF(cx + hr * 0.40f, topY + hr * 0.34f), new PointF(cx - hr * 0.40f, topY + hr * 0.34f), new PointF(cx - hr * 1.00f, headCy - hr * 0.28f + offY));
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                g.DrawBezier(UiPaintCache.Pen(hair, MathF.Max(2.6f, 3.0f * u), roundCap: true), new PointF(cx + 1f * u, topY + hr * 0.26f), new PointF(cx - 2.5f * u, browY), new PointF(cx + 1.5f * u, browY + hr * 0.28f), new PointF(cx - 1.5f * u, browY + hr * 0.48f));
                return;

            case AvatarFrontHairStyle.WuxianDragonWhiskers:
            case AvatarFrontHairStyle.LanWangjiNeatPart:
            case AvatarFrontHairStyle.XianxiaTwinTendrils:
                AddFramedPart(0.50f, 0.32f);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                var tendrilPen = UiPaintCache.Pen(hair, MathF.Max(1.8f, 2.2f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawBezier(tendrilPen, new PointF(cx + s * hr * 0.46f, topY + hr * 0.34f), new PointF(cx + s * hr * 0.66f, browY + hr * 0.26f), new PointF(cx + s * hr * 0.44f, headCy + hr * 0.56f + offY), new PointF(cx + s * hr * 0.62f, headCy + hr * 0.88f + offY));
                return;

            case AvatarFrontHairStyle.BuzzCrewCut:
                p.AddArc(cx - hr * 0.96f, topY + hr * 0.04f, hr * 1.92f, hr * 1.38f, 185f, 170f);
                p.AddArc(cx - hr * 0.96f, topY + hr * 0.24f, hr * 1.92f, hr * 0.82f, 355f, -170f);
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.SplitTwoToneBangs:
                p.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.72f, 180f, 90f);
                p.AddLine(cx, topY, cx, browY + hr * 0.14f);
                p.AddLine(cx, browY + hr * 0.14f, cx - hr * 1.06f, headCy + hr * 0.12f + offY);
                p.CloseFigure();
                g.FillPath(br, p); g.DrawPath(pen, p);
                using (var p2 = new GraphicsPath())
                {
                    p2.AddArc(cx - hr * 1.06f, topY, hr * 2.12f, hr * 1.72f, 270f, 90f);
                    p2.AddLine(cx + hr * 1.06f, headCy + hr * 0.12f + offY, cx, browY + hr * 0.14f);
                    p2.AddLine(cx, browY + hr * 0.14f, cx, topY);
                    p2.CloseFigure();
                    g.FillPath(hiBr, p2); g.DrawPath(pen, p2);
                }
                return;

            case AvatarFrontHairStyle.CyberFiberGlow:
            case AvatarFrontHairStyle.PeekabooEarHighlight:
                AddFramedPart(0.58f, 0.36f);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                var glowP = UiPaintCache.Pen(hi, MathF.Max(2.0f, 2.4f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawLine(glowP, cx + s * hr * 0.84f, browY, cx + s * hr * 0.88f, headCy + hr * 0.62f + offY);
                return;

            case AvatarFrontHairStyle.HeartAhogeBangs:
            case AvatarFrontHairStyle.QuestionAhoge:
            case AvatarFrontHairStyle.TwinAntennaAhoge:
            case AvatarFrontHairStyle.GanyuWispyAhoge:
            case AvatarFrontHairStyle.ConanBackSpikesFront:
                AddSpikyCrown(0.08f, 0.14f, 5);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                var ap = UiPaintCache.Pen(hair, MathF.Max(2.0f, 2.2f * u), roundCap: true);
                if (style == AvatarFrontHairStyle.HeartAhogeBangs)
                    DrawTinyHeart(g, cx, topY - 4.2f * u, 3.8f * u, hair);
                else if (style == AvatarFrontHairStyle.QuestionAhoge)
                    g.DrawArc(ap, cx - 2.4f * u, topY - 6.8f * u, 5.2f * u, 5.2f * u, 160f, 230f);
                else if (style == AvatarFrontHairStyle.TwinAntennaAhoge)
                {
                    g.DrawArc(ap, cx - 7f * u, topY - 5.5f * u, 7f * u, 8f * u, 185f, 115f);
                    g.DrawArc(ap, cx, topY - 5.5f * u, 7f * u, 8f * u, 240f, 115f);
                }
                else if (style == AvatarFrontHairStyle.ConanBackSpikesFront)
                {
                    g.FillPolygon(br, [new PointF(cx + hr * 0.50f, topY + 2f * u), new PointF(cx + hr * 1.15f, topY - 4.5f * u), new PointF(cx + hr * 0.72f, topY + 5f * u)]);
                    g.FillPolygon(br, [new PointF(cx + hr * 0.62f, topY + 4f * u), new PointF(cx + hr * 1.24f, topY + 0.5f * u), new PointF(cx + hr * 0.80f, topY + 7f * u)]);
                }
                else
                    g.DrawArc(ap, cx - 1.5f * u, topY - 6.2f * u, 6.2f * u, 7.6f * u, 175f, 130f);
                return;

            case AvatarFrontHairStyle.VintageWoolCurls:
            case AvatarFrontHairStyle.DreadlockFringe:
            case AvatarFrontHairStyle.BraidedCrownFringe:
                for (int i = -3; i <= 3; i++)
                {
                    var cx2 = cx + i * hr * 0.28f;
                    var cy2 = topY + MathF.Abs(i) * hr * 0.10f;
                    g.FillEllipse(br, cx2 - hr * 0.24f, cy2, hr * 0.48f, style == AvatarFrontHairStyle.DreadlockFringe ? hr * 0.76f : hr * 0.48f);
                    g.DrawEllipse(pen, cx2 - hr * 0.24f, cy2, hr * 0.48f, style == AvatarFrontHairStyle.DreadlockFringe ? hr * 0.76f : hr * 0.48f);
                }
                return;

            case AvatarFrontHairStyle.ClippedStarBangs:
                AddFramedPart(0.36f, 0.34f, 0.16f);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                DrawFourStar(g, cx + hr * 0.54f, browY - hr * 0.16f, 3.0f * u, Color.FromArgb(250, 204, 21));
                DrawFourStar(g, cx + hr * 0.72f, browY - hr * 0.04f, 2.2f * u, Color.FromArgb(244, 114, 182));
                return;

            case AvatarFrontHairStyle.ChoppyMicroBangs:
                p.AddArc(cx - hr * 1.04f, topY, hr * 2.08f, hr * 1.48f, 180f, 180f);
                p.AddLine(cx + hr * 1.04f, browY - hr * 0.14f, cx - hr * 1.04f, browY - hr * 0.14f);
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.MangaBarcodeBangs:
            case AvatarFrontHairStyle.BabyHairWisps:
                p.AddArc(cx - hr * 1.05f, topY, hr * 2.10f, hr * 1.50f, 180f, 180f);
                p.AddLine(cx + hr * 1.05f, browY - hr * 0.22f, cx - hr * 1.05f, browY - hr * 0.22f);
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                var wp = UiPaintCache.Pen(hair, MathF.Max(1.6f, 1.9f * u), roundCap: true);
                for (int i = -3; i <= 3; i++)
                    g.DrawLine(wp, cx + i * hr * 0.24f, browY - hr * 0.24f, cx + i * hr * 0.22f, browY + (i % 2 == 0 ? hr * 0.16f : hr * 0.06f));
                return;

            case AvatarFrontHairStyle.HongKongRetroWave:
            case AvatarFrontHairStyle.NobleRolledSide:
            case AvatarFrontHairStyle.NahidaElfCurl:
                p.AddArc(cx - hr * 1.08f, topY - hr * 0.04f, hr * 2.16f, hr * 1.74f, 180f, 180f);
                p.AddBezier(new PointF(cx + hr * 1.08f, headCy + hr * 0.42f + offY), new PointF(cx + hr * 0.54f, browY + hr * 0.34f), new PointF(cx - hr * 0.18f, topY + hr * 0.44f), new PointF(cx - hr * 1.08f, headCy + hr * 0.22f + offY));
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            case AvatarFrontHairStyle.MochiMushroom:
                p.AddArc(cx - hr * 1.10f, topY - hr * 0.06f, hr * 2.20f, hr * 1.80f, 180f, 180f);
                p.AddArc(cx - hr * 1.10f, browY - hr * 0.20f, hr * 2.20f, hr * 0.55f, 0f, 180f);
                p.CloseFigure();
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                return;

            default:
                // MakimaSoftCurtain, KoreanFrenchEight, ElfFeatherWisps, HighLayerWolf, CommaShonenPart
                AddFramedPart(style == AvatarFrontHairStyle.HighLayerWolf ? 0.62f : 0.44f, style == AvatarFrontHairStyle.CommaShonenPart ? 0.42f : 0.34f);
                DrawHairCrownFill(g, cx, topY, browY, hr, hair, hi, ink, u, ol, p);
                break;
        }
    }

    // ==================== Extended Back Hair (+44) ====================

    private static void DrawExtendedOuterBackHair(Graphics g, float cx, float cy, float r, float u, AvatarBackHairStyle bh, Color hair, Color hi, Color ink, float ol, float offY)
    {
        var br = UiPaintCache.Brush(hair);
        var hiBr = UiPaintCache.Brush(hi);
        var pen = UiPaintCache.Pen(Color.FromArgb(165, ink), MathF.Max(0.9f, 1.0f * u * ol));

        switch (bh)
        {
            case AvatarBackHairStyle.MikuUltraTwinTails:
            case AvatarBackHairStyle.FrierenHighTwinTails:
                var twPen = UiPaintCache.Pen(GetHairOutlineColor(hair), MathF.Max(0.9f, 1.0f * u * ol));
                foreach (var s in new[] { -1f, 1f })
                {
                    using var p = new GraphicsPath();
                    var spread = bh == AvatarBackHairStyle.MikuUltraTwinTails ? 1.42f : 1.28f;
                    var tailLen = bh == AvatarBackHairStyle.MikuUltraTwinTails ? 1.18f : 0.96f;
                    p.AddBezier(new PointF(cx + s * r * 0.66f, cy - r * 0.56f + offY), new PointF(cx + s * r * spread, cy - r * 0.28f + offY), new PointF(cx + s * r * spread, cy + r * 0.72f + offY), new PointF(cx + s * r * 0.96f, cy + r * tailLen + offY));
                    p.AddBezier(new PointF(cx + s * r * 0.96f, cy + r * tailLen + offY), new PointF(cx + s * r * 0.94f, cy + r * 0.34f + offY), new PointF(cx + s * r * 0.72f, cy + r * 0.04f + offY), new PointF(cx + s * r * 0.58f, cy - r * 0.26f + offY));
                    p.CloseFigure();
                    using (var tg = new LinearGradientBrush(new PointF(cx, cy - r * 0.6f + offY), new PointF(cx, cy + r * tailLen + offY), hair, SwitcherPalette.BlendColor(hair, Color.Black, 0.16)))
                        g.FillPath(tg, p);
                    g.DrawPath(twPen, p);
                    g.DrawArc(UiPaintCache.Pen(Color.FromArgb(115, hi), MathF.Max(1.2f, 1.4f * u), roundCap: true), cx + s * r * (s > 0 ? 0.78f : 1.18f), cy - r * 0.30f + offY, r * 0.36f, r * 0.52f, s > 0 ? -40f : 140f, 80f);
                }
                break;

            case AvatarBackHairStyle.LowTwinTailsSoft:
            case AvatarBackHairStyle.TwinSchoolBraids:
            case AvatarBackHairStyle.MitsuriTripleBraids:
            case AvatarBackHairStyle.BoxerTwinBraids:
                foreach (var s in new[] { -1f, 1f })
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var px = cx + s * r * (0.88f + i * 0.05f);
                        var py = cy + r * (0.18f + i * 0.20f) + offY;
                        var sz = r * (0.28f - i * 0.03f);
                        g.FillEllipse(i == 3 && bh == AvatarBackHairStyle.MitsuriTripleBraids ? hiBr : br, px - sz, py - sz, sz * 2f, sz * 2f);
                        g.DrawEllipse(pen, px - sz, py - sz, sz * 2f, sz * 2f);
                    }
                }
                break;

            case AvatarBackHairStyle.TwinDrillCurls:
                foreach (var s in new[] { -1f, 1f })
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var dw = r * (0.44f - i * 0.07f);
                        var px = cx + s * r * 0.96f - dw / 2f;
                        var py = cy - r * 0.16f + i * r * 0.24f + offY;
                        g.FillEllipse(br, px, py, dw, r * 0.26f);
                        g.DrawEllipse(pen, px, py, dw, r * 0.26f);
                    }
                }
                break;

            case AvatarBackHairStyle.SideSingleBraid:
            case AvatarBackHairStyle.SideSassyPonytail:
                for (int i = 0; i < 4; i++)
                {
                    var px = cx + r * (0.86f + i * 0.08f);
                    var py = cy - r * 0.22f + i * r * 0.24f + offY;
                    var sz = r * (0.28f - i * 0.03f);
                    g.FillEllipse(br, px - sz, py - sz, sz * 2f, sz * 2f);
                    g.DrawEllipse(pen, px - sz, py - sz, sz * 2f, sz * 2f);
                }
                break;

            case AvatarBackHairStyle.GuofengHighTopknot:
            case AvatarBackHairStyle.HighFlowerBun:
            case AvatarBackHairStyle.ErenHalfUpBun:
            case AvatarBackHairStyle.TangHighChignonPin:
                var bunR = r * 0.34f;
                g.FillEllipse(br, cx - bunR, cy - r * 1.18f + offY, bunR * 2f, bunR * 1.8f);
                g.DrawEllipse(pen, cx - bunR, cy - r * 1.18f + offY, bunR * 2f, bunR * 1.8f);
                if (bh is AvatarBackHairStyle.GuofengHighTopknot or AvatarBackHairStyle.TangHighChignonPin)
                {
                    g.DrawLine(UiPaintCache.Pen(hi, MathF.Max(1.6f, 1.8f * u), roundCap: true), cx - r * 0.56f, cy - r * 1.02f + offY, cx + r * 0.56f, cy - r * 1.02f + offY);
                    g.FillEllipse(hiBr, cx + r * 0.48f, cy - r * 1.10f + offY, 3.6f * u, 3.6f * u);
                }
                break;

            case AvatarBackHairStyle.GuofengDoubleLoopBun:
            case AvatarBackHairStyle.NezhaBunsRibbon:
            case AvatarBackHairStyle.CatEarHairBuns:
                foreach (var s in new[] { -1f, 1f })
                {
                    var br2 = r * 0.30f;
                    var bx = cx + s * r * 0.72f;
                    var by = cy - r * 0.78f + offY;
                    g.FillEllipse(br, bx - br2, by - br2, br2 * 2f, br2 * 2f);
                    g.DrawEllipse(pen, bx - br2, by - br2, br2 * 2f, br2 * 2f);
                    if (bh == AvatarBackHairStyle.NezhaBunsRibbon)
                        g.DrawLine(UiPaintCache.Pen(Color.FromArgb(220, 38, 38), MathF.Max(1.8f, 2f * u), roundCap: true), bx, by + br2 * 0.4f, bx + s * 7.5f * u, by + 6.5f * u);
                }
                break;

            case AvatarBackHairStyle.LowDoubleBuns:
                foreach (var s in new[] { -1f, 1f })
                {
                    var br2 = r * 0.28f;
                    g.FillEllipse(br, cx + s * r * 0.88f - br2, cy + r * 0.32f - br2 + offY, br2 * 2f, br2 * 2f);
                    g.DrawEllipse(pen, cx + s * r * 0.88f - br2, cy + r * 0.32f - br2 + offY, br2 * 2f, br2 * 2f);
                }
                break;

            case AvatarBackHairStyle.KakashiWildSpikes:
            case AvatarBackHairStyle.SaiyanSpikyBack:
            case AvatarBackHairStyle.SasukeDucktailSpikes:
                for (int i = -3; i <= 3; i++)
                {
                    var ang = (-90f + i * 26f) * MathF.PI / 180f;
                    var tip = r * (bh == AvatarBackHairStyle.SaiyanSpikyBack ? 1.38f : 1.24f);
                    var baseA = ang - 0.16f;
                    var baseB = ang + 0.16f;
                    g.FillPolygon(br, [
                        new PointF(cx + MathF.Cos(baseA) * r * 0.86f, cy + MathF.Sin(baseA) * r * 0.86f + offY),
                        new PointF(cx + MathF.Cos(ang) * tip, cy + MathF.Sin(ang) * tip + offY),
                        new PointF(cx + MathF.Cos(baseB) * r * 0.86f, cy + MathF.Sin(baseB) * r * 0.86f + offY)
                    ]);
                }
                break;

            case AvatarBackHairStyle.MechaEnergyPonytail:
            case AvatarBackHairStyle.NebulaFloatLong:
            case AvatarBackHairStyle.FlameFlowHair:
            case AvatarBackHairStyle.SilkWaterWave:
            case AvatarBackHairStyle.IceCrystalPrisms:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillPolygon(hiBr, [
                        new PointF(cx + s * r * 0.84f, cy - r * 0.30f + offY),
                        new PointF(cx + s * r * 1.28f, cy + r * 0.16f + offY),
                        new PointF(cx + s * r * 1.06f, cy + r * 0.72f + offY),
                        new PointF(cx + s * r * 0.76f, cy + r * 0.42f + offY)
                    ]);
                }
                break;

            case AvatarBackHairStyle.XianxiaHalfFlowRibbon:
                foreach (var s in new[] { -1f, 1f })
                    g.DrawBezier(UiPaintCache.Pen(hi, MathF.Max(2.0f, 2.2f * u), roundCap: true), new PointF(cx + s * r * 0.68f, cy - r * 0.40f + offY), new PointF(cx + s * r * 1.18f, cy - r * 0.05f + offY), new PointF(cx + s * r * 1.10f, cy + r * 0.45f + offY), new PointF(cx + s * r * 1.24f, cy + r * 0.78f + offY));
                break;
        }
    }

    private static void DrawExtendedInnerBackHair(Graphics g, float cx, float headCy, float hr, float u, AvatarBackHairStyle bh, Color hair, float offY)
    {
        var br = UiPaintCache.Brush(SwitcherPalette.BlendColor(hair, Color.Black, 0.12));
        switch (bh)
        {
            case AvatarBackHairStyle.LeviTaperedNape:
            case AvatarBackHairStyle.PixieFlipShort:
                g.FillEllipse(br, cx - hr * 1.06f, headCy - hr * 1.04f + offY, hr * 2.12f, hr * 1.72f);
                break;
            case AvatarBackHairStyle.WoolCurlMedium:
            case AvatarBackHairStyle.TeddyFluffCurls:
            case AvatarBackHairStyle.RetroHkBigWaves:
            case AvatarBackHairStyle.FrenchLazyWaves:
                g.FillEllipse(br, cx - hr * 1.28f, headCy - hr * 1.08f + offY, hr * 2.56f, hr * 2.12f);
                g.FillEllipse(br, cx - hr * 1.36f, headCy + hr * 0.12f + offY, hr * 2.72f, hr * 1.78f);
                break;
            case AvatarBackHairStyle.JellyfishTwoTier:
            case AvatarBackHairStyle.ClavicleFlipOut:
            case AvatarBackHairStyle.FirstLoveInwardBob:
                g.FillEllipse(br, cx - hr * 1.22f, headCy - hr * 1.08f + offY, hr * 2.44f, hr * 2.15f);
                g.FillRectangle(br, cx - hr * 1.12f, headCy + hr * 0.35f + offY, hr * 2.24f, hr * 1.65f);
                break;
            default:
                g.FillRectangle(br, cx - hr * 1.20f, headCy - hr * 0.30f + offY, hr * 2.40f, hr * 2.30f);
                g.FillEllipse(br, cx - hr * 1.20f, headCy - hr * 1.12f + offY, hr * 2.40f, hr * 1.98f);
                break;
        }
    }

    // ==================== Extended Headgear (+64: Rear, Inline, Foreground) ====================

    private static void DrawExtendedRearHeadgear(Graphics g, float cx, float cy, float r, float u, AvatarHeadgearStyle hg, Color main, Color trim, Color ring, float hoverT, float offY)
    {
        var lift = hoverT * 1.3f * u;
        var topY = cy - r * 0.72f + offY - lift;
        switch (hg)
        {
            case AvatarHeadgearStyle.LopBunnyEars:
                foreach (var s in new[] { -1f, 1f })
                    DrawLongEar(g, cx + s * r * 0.94f, cy - r * 0.12f + offY, s * 165f, r * 0.32f, r * 0.84f, main, trim, ring);
                break;
            case AvatarHeadgearStyle.CorgiPuppyEars:
                DrawTriEar(g, cx - r * 0.64f, topY + r * 0.24f, -1, r * 0.48f, main, trim, ring);
                DrawTriEar(g, cx + r * 0.64f, topY + r * 0.24f, +1, r * 0.48f, main, trim, ring);
                break;
            case AvatarHeadgearStyle.WolfFluffyEars:
                DrawTriEar(g, cx - r * 0.60f, topY + r * 0.16f, -1, r * 0.58f, main, trim, ring);
                DrawTriEar(g, cx + r * 0.60f, topY + r * 0.16f, +1, r * 0.58f, main, trim, ring);
                break;
            case AvatarHeadgearStyle.ForestDeerAntlers:
                var ap = UiPaintCache.Pen(main, MathF.Max(2.0f, 2.4f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                {
                    var bx = cx + s * r * 0.42f;
                    g.DrawLine(ap, bx, topY + 2f * u, bx + s * 8f * u, topY - 12f * u);
                    g.DrawLine(ap, bx + s * 4f * u, topY - 5f * u, bx + s * 2f * u, topY - 11f * u);
                    g.DrawLine(ap, bx + s * 6f * u, topY - 8f * u, bx + s * 10f * u, topY - 8f * u);
                    DrawFlower(g, bx + s * 4.5f * u, topY - 5f * u, 2.6f * u, 5, trim, Color.White);
                }
                break;
            case AvatarHeadgearStyle.CurledRamHorns:
                var rp = UiPaintCache.Pen(main, MathF.Max(3.0f, 3.6f * u), roundCap: true);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawArc(rp, cx + s * r * 0.88f - 6.5f * u, cy - r * 0.52f + offY, 13f * u, 13f * u, s < 0 ? 70f : -160f, 260f);
                break;
            case AvatarHeadgearStyle.UnicornCrystalHorn:
                g.FillPolygon(UiPaintCache.Brush(trim), [new PointF(cx - 4.2f * u, topY + 1f * u), new PointF(cx, topY - 15f * u), new PointF(cx + 4.2f * u, topY + 1f * u)]);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.0f, 1.1f * u)), cx - 2.4f * u, topY - 4f * u, cx + 2.0f * u, topY - 6f * u);
                break;
            case AvatarHeadgearStyle.AnyaGoldCones:
            case AvatarHeadgearStyle.ZeroTwoRedHornsBand:
            case AvatarHeadgearStyle.MikuSquareClips:
            case AvatarHeadgearStyle.NezhaGoldRings:
                // Drawn in DrawExtendedForegroundHeadgear so they cleanly overlap the outer quota ring and stay visible!
                break;
            case AvatarHeadgearStyle.CyberCatHeadset:
                DrawTriEar(g, cx - r * 0.62f, topY + r * 0.16f, -1, r * 0.44f, main, trim, trim);
                DrawTriEar(g, cx + r * 0.62f, topY + r * 0.16f, +1, r * 0.44f, main, trim, trim);
                break;
            case AvatarHeadgearStyle.GundamVFin:
                var vp = UiPaintCache.Pen(trim, MathF.Max(2.2f, 2.5f * u), roundCap: true);
                g.DrawLines(vp, [new PointF(cx - r * 0.85f, topY - 8f * u), new PointF(cx, topY + 2f * u), new PointF(cx + r * 0.85f, topY - 8f * u)]);
                g.FillPolygon(UiPaintCache.Brush(main), [new PointF(cx - 3f * u, topY + 3f * u), new PointF(cx, topY - 3f * u), new PointF(cx + 3f * u, topY + 3f * u)]);
                break;
            case AvatarHeadgearStyle.AstronautBubbleHelm:
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(180, Color.White), MathF.Max(2.4f, 2.8f * u)), cx - r * 1.12f, cy - r * 1.12f, r * 2.24f, r * 2.24f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(130, 186, 230, 253), MathF.Max(2.0f, 2.2f * u), roundCap: true), cx - r * 0.98f, cy - r * 0.98f, r * 1.96f, r * 1.96f, 210f, 65f);
                break;
        }
    }

    private static void DrawExtendedInlineHeadgear(Graphics g, float cx, float headCy, float hr, float u, AvatarHeadgearStyle hg, Color main, Color trim, Color ink, float ol, float offY)
    {
        var fy = headCy - hr * 0.62f + offY;
        switch (hg)
        {
            case AvatarHeadgearStyle.KonohaHeadband:
            case AvatarHeadgearStyle.AkatsukiSlashBand:
                g.FillRectangle(UiPaintCache.Brush(main), cx - hr * 1.06f, fy - 2.6f * u, hr * 2.12f, 5.4f * u);
                var plateF = new RectangleF(cx - 7.8f * u, fy - 2.3f * u, 15.6f * u, 4.8f * u);
                using (var pp = GraphicsPaths.RoundedRect(Rectangle.Round(plateF), 2))
                using (var pg = new LinearGradientBrush(new PointF(plateF.Left, plateF.Top), new PointF(plateF.Right, plateF.Bottom),
                    SwitcherPalette.BlendColor(trim, Color.White, 0.35), SwitcherPalette.BlendColor(trim, Color.Black, 0.18)))
                {
                    g.FillPath(pg, pp);
                    g.DrawPath(UiPaintCache.Pen(ink, MathF.Max(0.85f, 0.95f * u)), pp);
                }
                // 3 tiny metallic rivets on each side of the forehead protector
                foreach (var s in new[] { -1f, 1f })
                    for (int rv = -1; rv <= 1; rv++)
                        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(145, ink)), cx + s * 6.0f * u - 0.45f * u, fy + rv * 1.25f * u - 0.45f * u, 0.9f * u, 0.9f * u);
                // Crisp Konoha spiral leaf emblem
                var leafP = UiPaintCache.Pen(ink, MathF.Max(0.95f, 1.05f * u), roundCap: true);
                g.DrawArc(leafP, cx - 1.9f * u, fy - 1.3f * u, 3.8f * u, 2.7f * u, 0f, 300f);
                g.DrawLine(leafP, cx + 1.5f * u, fy + 0.4f * u, cx + 3.0f * u, fy + 1.1f * u);
                g.DrawLine(leafP, cx - 1.5f * u, fy - 0.5f * u, cx - 3.1f * u, fy - 0.2f * u);
                if (hg == AvatarHeadgearStyle.AkatsukiSlashBand)
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(20, 22, 30), MathF.Max(1.35f, 1.5f * u)), cx - 6.6f * u, fy - 0.2f * u, cx + 6.6f * u, fy + 0.2f * u);
                break;

            case AvatarHeadgearStyle.LanCloudHeadband:
                g.FillRectangle(UiPaintCache.Brush(Color.White), cx - hr * 1.06f, fy - 1.8f * u, hr * 2.12f, 3.8f * u);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(56, 189, 248), MathF.Max(1.0f, 1.1f * u)), cx - 3.2f * u, fy - 1.2f * u, 3.2f * u, 2.4f * u, 180f, 240f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(56, 189, 248), MathF.Max(1.0f, 1.1f * u)), cx, fy - 1.2f * u, 3.2f * u, 2.4f * u, 140f, 240f);
                break;

            case AvatarHeadgearStyle.SportSweatband:
                g.FillRectangle(UiPaintCache.Brush(main), cx - hr * 1.06f, fy - 2.2f * u, hr * 2.12f, 4.6f * u);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.1f, 1.2f * u)), cx - hr * 1.04f, fy, cx + hr * 1.04f, fy);
                break;

            case AvatarHeadgearStyle.SailorMoonTiara:
                g.DrawLines(UiPaintCache.Pen(Color.FromArgb(250, 204, 21), MathF.Max(1.6f, 1.8f * u), roundCap: true), [new PointF(cx - hr * 0.72f, fy - 0.5f * u), new PointF(cx, fy + 2.2f * u), new PointF(cx + hr * 0.72f, fy - 0.5f * u)]);
                DrawGemDiamond(g, cx, fy + 0.8f * u, 1.8f * u, 2.4f * u, Color.FromArgb(239, 68, 68), Color.Gold);
                break;

            case AvatarHeadgearStyle.PearlHeadband:
                g.DrawArc(UiPaintCache.Pen(Color.White, MathF.Max(2.2f, 2.6f * u), roundCap: true), cx - hr * 1.04f, headCy - hr * 1.04f + offY, hr * 2.08f, hr * 1.72f, 195f, 150f);
                for (int i = -3; i <= 3; i++)
                    g.FillEllipse(UiPaintCache.Brush(Color.White), cx + i * 4.4f * u - 1.5f * u, headCy - hr * 0.96f + MathF.Abs(i) * 1.2f * u + offY, 3.0f * u, 3.0f * u);
                break;

            case AvatarHeadgearStyle.CyberCatHeadset:
                g.DrawArc(UiPaintCache.Pen(main, MathF.Max(2.4f, 2.8f * u), roundCap: true), cx - hr * 1.06f, headCy - hr * 1.06f + offY, hr * 2.12f, hr * 1.78f, 192f, 156f);
                foreach (var s in new[] { -1f, 1f })
                {
                    var cup = Rectangle.Round(new RectangleF(cx + s * hr * 0.96f - 2.6f * u, headCy - 3.2f * u + offY, 5.2f * u, 9.2f * u));
                    UiPaintCache.DrawRounded(g, cup, main, trim, 2, MathF.Max(1.3f, 1.5f * u));
                }
                break;
        }
    }

    private static void DrawExtendedForegroundHeadgear(Graphics g, float cx, float headCy, float hr, float r, float u, AvatarHeadgearStyle hg, Color main, Color trim, Color ink, float ol, float hoverT, float offY)
    {
        var lift = hoverT * 1.2f * u;
        var hy = headCy - hr * 0.86f + offY - lift;
        var stroke = UiPaintCache.Pen(Color.FromArgb(185, ink), MathF.Max(0.95f, 1.05f * u * ol));

        switch (hg)
        {
            case AvatarHeadgearStyle.AnyaGoldCones:
                // Iconic Anya Forger black-and-gold twin cone hair ornaments nestled snugly on top of her bob!
                foreach (var s in new[] { -1f, 1f })
                {
                    var bx = cx + s * hr * 0.62f;
                    var by = headCy - hr * 0.80f + offY - lift;
                    PointF[] cone = [
                        new(bx - s * 3.5f * u, by + 2.0f * u),
                        new(bx + s * 4.2f * u, by - 7.6f * u),
                        new(bx + s * 3.8f * u, by + 1.6f * u)
                    ];
                    g.FillPolygon(UiPaintCache.Brush(main), cone);
                    g.DrawPolygon(stroke, cone);
                    g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.7f, 1.95f * u), roundCap: true), bx - s * 3.2f * u, by + 1.3f * u, bx + s * 3.5f * u, by + 1.0f * u);
                    g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(0.95f, 1.05f * u), roundCap: true), bx - s * 1.2f * u, by - 1.8f * u, bx + s * 3.8f * u, by - 2.0f * u);
                }
                break;

            case AvatarHeadgearStyle.ZeroTwoRedHornsBand:
                // Iconic Zero Two slim white headband + twin curved crimson horns anchored cleanly onto headband!
                var zbY = headCy - hr * 0.90f + offY - lift;
                g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(2.0f, 2.3f * u), roundCap: true), cx - hr * 0.96f, zbY, hr * 1.92f, hr * 1.38f, 200f, 140f);
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(115, ink), MathF.Max(0.6f, 0.68f * u)), cx - hr * 0.96f, zbY, hr * 1.92f, hr * 1.38f, 200f, 140f);
                foreach (var s in new[] { -1f, 1f })
                {
                    var hx = cx + s * hr * 0.42f;
                    var hby = headCy - hr * 0.80f + offY - lift;
                    using var hp = new GraphicsPath();
                    hp.AddBezier(new PointF(hx - s * 1.8f * u, hby + 1.2f * u), new PointF(hx - s * 1.0f * u, hby - 3.8f * u), new PointF(hx + s * 0.8f * u, hby - 7.8f * u), new PointF(hx + s * 2.1f * u, hby - 10.2f * u));
                    hp.AddBezier(new PointF(hx + s * 2.1f * u, hby - 10.2f * u), new PointF(hx + s * 2.8f * u, hby - 5.8f * u), new PointF(hx + s * 2.2f * u, hby - 1.8f * u), new PointF(hx + s * 1.6f * u, hby + 1.0f * u));
                    hp.CloseFigure();
                    using (var hg2 = new LinearGradientBrush(new PointF(hx, hby - 10.5f * u), new PointF(hx, hby + 1.5f * u), SwitcherPalette.BlendColor(main, Color.White, 0.22), main))
                        g.FillPath(hg2, hp);
                    g.DrawPath(UiPaintCache.Pen(Color.FromArgb(140, 80, 10, 14), MathF.Max(0.8f, 0.9f * u)), hp);
                }
                break;

            case AvatarHeadgearStyle.MikuSquareClips:
                // Iconic Hatsune Miku tilted black square hair ties with neon magenta trim!
                foreach (var s in new[] { -1f, 1f })
                {
                    var stm = g.Save();
                    g.TranslateTransform(cx + s * hr * 0.92f, headCy - hr * 0.68f + offY - lift);
                    g.RotateTransform(s * 22f);
                    var sq = new RectangleF(-3.4f * u, -4.0f * u, 6.8f * u, 8.0f * u);
                    g.FillRectangle(UiPaintCache.Brush(main), sq);
                    g.DrawRectangle(UiPaintCache.Pen(trim, MathF.Max(1.35f, 1.55f * u)), sq.X, sq.Y, sq.Width, sq.Height);
                    g.Restore(stm);
                }
                break;

            case AvatarHeadgearStyle.NezhaGoldRings:
                // Iconic Nezha twin gold bun rings + fluttering red ribbons aligned squarely around outer hair buns!
                foreach (var s in new[] { -1f, 1f })
                {
                    var bx = cx + s * r * 0.68f;
                    var by = headCy - hr * 1.18f + offY - lift;
                    g.DrawEllipse(UiPaintCache.Pen(trim, MathF.Max(1.8f, 2.0f * u)), bx - 5.2f * u, by - 3.0f * u, 10.4f * u, 6.0f * u);
                    g.DrawBezier(UiPaintCache.Pen(main, MathF.Max(1.8f, 2.0f * u), roundCap: true),
                        new PointF(bx + s * 4.2f * u, by + 1.2f * u),
                        new PointF(bx + s * 9.5f * u, by + 5.2f * u),
                        new PointF(bx + s * 11.2f * u, by + 11.5f * u),
                        new PointF(bx + s * 13.0f * u, by + 16.5f * u));
                }
                break;

            case AvatarHeadgearStyle.ChopperPinkHat:
                g.FillEllipse(UiPaintCache.Brush(main), cx - r * 1.12f, hy + 1.5f * u, r * 2.24f, 7.6f * u);
                var topRect = Rectangle.Round(new RectangleF(cx - r * 0.66f, hy - 11.5f * u, r * 1.32f, 14f * u));
                UiPaintCache.DrawRounded(g, topRect, main, ink, 4);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(2.2f, 2.4f * u)), cx - 4.2f * u, hy - 7.5f * u, cx + 4.2f * u, hy - 1.5f * u);
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(2.2f, 2.4f * u)), cx + 4.2f * u, hy - 7.5f * u, cx - 4.2f * u, hy - 1.5f * u);
                break;

            case AvatarHeadgearStyle.LawSpottedHat:
            case AvatarHeadgearStyle.KnitBeanieHat:
                g.FillPie(UiPaintCache.Brush(main), cx - r * 0.88f, hy - 9.5f * u, r * 1.76f, 20f * u, 180f, 180f);
                g.DrawArc(stroke, cx - r * 0.88f, hy - 9.5f * u, r * 1.76f, 20f * u, 180f, 180f);
                g.FillRectangle(UiPaintCache.Brush(hg == AvatarHeadgearStyle.LawSpottedHat ? Color.White : trim), cx - r * 0.90f, hy - 0.5f * u, r * 1.80f, 4.4f * u);
                if (hg == AvatarHeadgearStyle.LawSpottedHat)
                    for (int i = -2; i <= 2; i++) g.FillEllipse(UiPaintCache.Brush(ink), cx + i * 5.2f * u - 1.4f * u, hy - 4.5f * u + (i % 2) * 2.2f * u, 2.8f * u, 2.2f * u);
                break;

            case AvatarHeadgearStyle.AceOrangeCowboy:
            case AvatarHeadgearStyle.WesternCowboyHat:
                g.FillEllipse(UiPaintCache.Brush(main), cx - r * 1.24f, hy + 1.5f * u, r * 2.48f, 8.2f * u);
                g.DrawEllipse(stroke, cx - r * 1.24f, hy + 1.5f * u, r * 2.48f, 8.2f * u);
                g.FillPie(UiPaintCache.Brush(main), cx - r * 0.68f, hy - 9.2f * u, r * 1.36f, 15f * u, 180f, 180f);
                g.FillRectangle(UiPaintCache.Brush(trim), cx - r * 0.66f, hy - 0.5f * u, r * 1.32f, 3.0f * u);
                if (hg == AvatarHeadgearStyle.AceOrangeCowboy)
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.White), cx - 6f * u, hy - 4.8f * u, 4.2f * u, 4.2f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.White), cx + 1.8f * u, hy - 4.8f * u, 4.2f * u, 4.2f * u);
                }
                break;

            case AvatarHeadgearStyle.ElfFlowerCrown:
            case AvatarHeadgearStyle.RoseWreathCrown:
                // Delicate botanical vine + dainty blue/gold elf blossoms (Frieren!)
                var vineY = hy - 0.6f * u;
                g.DrawArc(UiPaintCache.Pen(Color.FromArgb(52, 168, 108), MathF.Max(1.2f, 1.35f * u), roundCap: true), cx - hr * 0.96f, vineY, hr * 1.92f, hr * 0.68f, 195f, 150f);
                for (int i = -2; i <= 2; i++)
                {
                    var fx = cx + i * 4.8f * u;
                    var fy = vineY + 0.8f * u + MathF.Abs(i) * 1.3f * u;
                    DrawFlower(g, fx, fy, 2.5f * u, 5, i % 2 == 0 ? main : trim, Color.White);
                }
                break;

            case AvatarHeadgearStyle.ShinobuButterflyPin:
            case AvatarHeadgearStyle.ButterflyPinCluster:
                DrawButterfly(g, cx + r * 0.56f, hy + 0.5f * u, 6.2f * u, main, trim, ink);
                if (hg == AvatarHeadgearStyle.ButterflyPinCluster)
                    DrawButterfly(g, cx - r * 0.50f, hy + 2.2f * u, 4.2f * u, trim, main, ink);
                break;

            case AvatarHeadgearStyle.KanaoSideBow:
            case AvatarHeadgearStyle.WuxianRedRibbon:
                DrawMiniRibbonBow(g, cx + r * 0.54f, hy + 0.5f * u, 7.6f * u, main, trim);
                if (hg == AvatarHeadgearStyle.WuxianRedRibbon)
                    g.DrawLine(UiPaintCache.Pen(main, MathF.Max(2.2f, 2.5f * u), roundCap: true), cx + r * 0.54f, hy + 1f * u, cx + r * 1.08f, hy + 14f * u);
                break;

            case AvatarHeadgearStyle.RaidenFanHairpin:
            case AvatarHeadgearStyle.GuofengGoldBuyao:
            case AvatarHeadgearStyle.SunWheelHairpin:
                var px = cx + r * 0.54f;
                g.FillPie(UiPaintCache.Brush(main), px - 7f * u, hy - 6f * u, 14f * u, 14f * u, 200f, 110f);
                DrawFlower(g, px - 1f * u, hy + 1f * u, 3.4f * u, 5, trim, Color.White);
                if (hg == AvatarHeadgearStyle.GuofengGoldBuyao)
                    g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.2f, 1.4f * u)), px + 3f * u, hy + 2f * u, px + 5f * u, hy + 12f * u);
                break;

            case AvatarHeadgearStyle.HuTaoPlumHat:
            case AvatarHeadgearStyle.KaitoWhiteTopHat:
            case AvatarHeadgearStyle.FeatherTopHat:
            case AvatarHeadgearStyle.ChefTallHat:
                g.FillEllipse(UiPaintCache.Brush(main), cx - r * 1.04f, hy + 1.0f * u, r * 2.08f, 6.4f * u);
                g.DrawEllipse(stroke, cx - r * 1.04f, hy + 1.0f * u, r * 2.08f, 6.4f * u);
                if (hg == AvatarHeadgearStyle.KaitoWhiteTopHat)
                {
                    // Sleek slightly flared Kaito Kid white silk top hat + royal blue ribbon!
                    var hatH = 14.5f * u;
                    using var th = new GraphicsPath();
                    th.AddPolygon([
                        new PointF(cx - r * 0.56f, hy + 2.2f * u),
                        new PointF(cx - r * 0.64f, hy - hatH + 2.2f * u),
                        new PointF(cx + r * 0.64f, hy - hatH + 2.2f * u),
                        new PointF(cx + r * 0.56f, hy + 2.2f * u)
                    ]);
                    using (var tg = new LinearGradientBrush(new PointF(cx - r * 0.64f, hy), new PointF(cx + r * 0.64f, hy),
                        SwitcherPalette.BlendColor(main, Color.FromArgb(203, 213, 225), 0.35), main))
                        g.FillPath(tg, th);
                    g.DrawPath(stroke, th);
                    g.FillPolygon(UiPaintCache.Brush(trim), [
                        new PointF(cx - r * 0.56f, hy + 2.0f * u),
                        new PointF(cx - r * 0.58f, hy - 1.4f * u),
                        new PointF(cx + r * 0.58f, hy - 1.4f * u),
                        new PointF(cx + r * 0.56f, hy + 2.0f * u)
                    ]);
                    break;
                }
                var hatH2 = 11f * u;
                var hBox = Rectangle.Round(new RectangleF(cx - r * 0.62f, hy - hatH2 + 2f * u, r * 1.24f, hatH2));
                UiPaintCache.DrawRounded(g, hBox, main, ink, 3);
                g.FillRectangle(UiPaintCache.Brush(trim), hBox.Left + 1, hBox.Bottom - (int)(3.4f * u), hBox.Width - 2, (int)(3.2f * u));
                if (hg == AvatarHeadgearStyle.HuTaoPlumHat) DrawFlower(g, cx + 4.5f * u, hy - 3.5f * u, 3.2f * u, 5, Color.FromArgb(239, 68, 68), Color.Gold);
                if (hg == AvatarHeadgearStyle.FeatherTopHat) g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(2f, 2.2f * u), roundCap: true), cx + 4f * u, hy - 14f * u, 9f * u, 11f * u, 180f, 110f);
                break;

            case AvatarHeadgearStyle.GuofengJadeCrown:
                var gc = Rectangle.Round(new RectangleF(cx - 5.6f * u, hy - 7.8f * u, 11.2f * u, 8.8f * u));
                UiPaintCache.DrawRounded(g, gc, main, trim, 3, MathF.Max(1.2f, 1.4f * u));
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.6f, 1.8f * u), roundCap: true), cx - 11f * u, hy - 3.5f * u, cx + 11f * u, hy - 3.5f * u);
                DrawGemDiamond(g, cx, hy - 3.5f * u, 2.0f * u, 2.6f * u, trim, Color.White);
                break;

            case AvatarHeadgearStyle.PirateCaptainTricorne:
                using (var tp = new GraphicsPath())
                {
                    tp.AddPolygon([new PointF(cx - r * 1.18f, hy + 3f * u), new PointF(cx - r * 0.56f, hy - 10f * u), new PointF(cx, hy - 13f * u), new PointF(cx + r * 0.56f, hy - 10f * u), new PointF(cx + r * 1.18f, hy + 3f * u)]);
                    g.FillPath(UiPaintCache.Brush(main), tp);
                    g.DrawPath(UiPaintCache.Pen(trim, MathF.Max(1.2f, 1.4f * u)), tp);
                }
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx - 2.6f * u, hy - 6.2f * u, 5.2f * u, 4.8f * u);
                break;

            case AvatarHeadgearStyle.KitsuneSideMask:
            case AvatarHeadgearStyle.HollowSideMask:
                var mx = cx + hr * 0.72f;
                var my2 = hy + 1.2f * u;
                PointF[] maskPts = [new(mx - 6f * u, my2 - 6f * u), new(mx - 2.6f * u, my2 - 2.8f * u), new(mx + 2.6f * u, my2 - 2.8f * u), new(mx + 6f * u, my2 - 6f * u), new(mx + 6.6f * u, my2 + 1.8f * u), new(mx, my2 + 6.8f * u), new(mx - 6.6f * u, my2 + 1.8f * u)];
                g.FillPolygon(UiPaintCache.Brush(Color.White), maskPts);
                g.DrawPolygon(stroke, maskPts);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.3f, 1.5f * u), roundCap: true), mx - 3.6f * u, my2 + 0.2f * u, mx - 1.0f * u, my2 + 1.2f * u);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.3f, 1.5f * u), roundCap: true), mx + 3.6f * u, my2 + 0.2f * u, mx + 1.0f * u, my2 + 1.2f * u);
                g.FillEllipse(UiPaintCache.Brush(trim), mx - 0.8f * u, my2 - 1.2f * u, 1.6f * u, 1.6f * u);
                break;

            case AvatarHeadgearStyle.ChainsawHelmTop:
                g.FillRectangle(UiPaintCache.Brush(main), cx - 4.5f * u, hy - 14f * u, 9.0f * u, 16f * u);
                g.DrawRectangle(UiPaintCache.Pen(trim, MathF.Max(1.2f, 1.4f * u)), cx - 4.5f * u, hy - 14f * u, 9.0f * u, 16f * u);
                for (int i = 0; i < 4; i++)
                    g.FillPolygon(UiPaintCache.Brush(Color.White), [new PointF(cx - 4.5f * u, hy - (12 - i * 3.2f) * u), new PointF(cx - 7.5f * u, hy - (10.5f - i * 3.2f) * u), new PointF(cx - 4.5f * u, hy - (9.5f - i * 3.2f) * u)]);
                break;

            case AvatarHeadgearStyle.LolitaLaceKc:
            case AvatarHeadgearStyle.MaidFrillHeadpiece:
                g.DrawArc(UiPaintCache.Pen(Color.White, MathF.Max(4.2f, 4.6f * u), DashStyle.Dot), cx - r * 0.88f, hy - 4f * u, r * 1.76f, 14f * u, 195f, 150f);
                g.DrawArc(UiPaintCache.Pen(main, MathF.Max(2.2f, 2.4f * u)), cx - r * 0.84f, hy - 3f * u, r * 1.68f, 13f * u, 195f, 150f);
                DrawMiniRibbonBow(g, cx - r * 0.62f, hy + 1f * u, 4.8f * u, trim, Color.White);
                DrawMiniRibbonBow(g, cx + r * 0.62f, hy + 1f * u, 4.8f * u, trim, Color.White);
                break;

            case AvatarHeadgearStyle.SailorNavyCap:
            case AvatarHeadgearStyle.BaseballCapFront:
            case AvatarHeadgearStyle.BaseballCapBack:
            case AvatarHeadgearStyle.BucketHat:
            case AvatarHeadgearStyle.RetroNewsboyCap:
                g.FillPie(UiPaintCache.Brush(main), cx - r * 0.90f, hy - 8.5f * u, r * 1.80f, 18f * u, 180f, 180f);
                g.DrawArc(stroke, cx - r * 0.90f, hy - 8.5f * u, r * 1.80f, 18f * u, 180f, 180f);
                var brimX = hg == AvatarHeadgearStyle.BaseballCapBack ? cx - r * 0.25f : cx - r * 1.05f;
                var brimW = hg == AvatarHeadgearStyle.BucketHat ? r * 2.16f : r * 1.55f;
                g.FillEllipse(UiPaintCache.Brush(hg == AvatarHeadgearStyle.SailorNavyCap ? trim : main), brimX, hy + 0.5f * u, brimW, 5.4f * u);
                g.DrawEllipse(stroke, brimX, hy + 0.5f * u, brimW, 5.4f * u);
                break;

            case AvatarHeadgearStyle.GraduationMortarboard:
                g.FillPolygon(UiPaintCache.Brush(main), [new PointF(cx, hy - 10f * u), new PointF(cx + r * 1.08f, hy - 3f * u), new PointF(cx, hy + 3.5f * u), new PointF(cx - r * 1.08f, hy - 3f * u)]);
                g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.6f, 1.8f * u), roundCap: true), cx + r * 0.95f, hy - 2f * u, cx + r * 0.98f, hy + 9f * u);
                break;

            case AvatarHeadgearStyle.BaroqueGemCrown:
            case AvatarHeadgearStyle.DarkThornCrown:
                var cw2 = r * 0.92f;
                g.FillPolygon(UiPaintCache.Brush(hg == AvatarHeadgearStyle.DarkThornCrown ? main : trim), [
                    new PointF(cx - cw2 * 0.5f, hy + 2f * u), new PointF(cx - cw2 * 0.56f, hy - 11f * u), new PointF(cx - cw2 * 0.24f, hy - 4f * u),
                    new PointF(cx, hy - 14f * u), new PointF(cx + cw2 * 0.24f, hy - 4f * u), new PointF(cx + cw2 * 0.56f, hy - 11f * u), new PointF(cx + cw2 * 0.5f, hy + 2f * u)
                ]);
                DrawGemDiamond(g, cx, hy - 5f * u, 2.2f * u, 3.0f * u, hg == AvatarHeadgearStyle.DarkThornCrown ? trim : main, Color.White);
                break;

            case AvatarHeadgearStyle.StarHairClips:
            case AvatarHeadgearStyle.ColorfulBarrettes:
            case AvatarHeadgearStyle.CloudHairClip:
                var clx = cx + r * 0.52f;
                if (hg == AvatarHeadgearStyle.StarHairClips)
                {
                    DrawFourStar(g, clx, hy + 2f * u, 4.6f * u, main);
                    DrawFourStar(g, clx - 6f * u, hy + 4f * u, 3.2f * u, trim);
                }
                else if (hg == AvatarHeadgearStyle.CloudHairClip)
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.White), clx - 5.5f * u, hy, 11f * u, 6f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.White), clx - 3f * u, hy - 2.5f * u, 6f * u, 5f * u);
                }
                else
                {
                    g.DrawLine(UiPaintCache.Pen(main, MathF.Max(2.2f, 2.4f * u), roundCap: true), clx - 5f * u, hy + 1f * u, clx + 4f * u, hy + 3.5f * u);
                    g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(2.2f, 2.4f * u), roundCap: true), clx - 4f * u, hy + 4.5f * u, clx + 5f * u, hy + 7f * u);
                }
                break;

            case AvatarHeadgearStyle.MiniCatOnHead:
            case AvatarHeadgearStyle.MiniBearOnHead:
            case AvatarHeadgearStyle.MiniDuckOnHead:
            case AvatarHeadgearStyle.MiniGhostOnHead:
            case AvatarHeadgearStyle.MiniOctopusOnHead:
                var petCol = hg switch
                {
                    AvatarHeadgearStyle.MiniDuckOnHead => Color.FromArgb(250, 204, 21),
                    AvatarHeadgearStyle.MiniGhostOnHead => Color.White,
                    AvatarHeadgearStyle.MiniOctopusOnHead => Color.FromArgb(244, 114, 182),
                    _ => main
                };
                g.FillEllipse(UiPaintCache.Brush(petCol), cx - 7.5f * u, hy - 9.5f * u, 15f * u, 11.5f * u);
                g.DrawEllipse(stroke, cx - 7.5f * u, hy - 9.5f * u, 15f * u, 11.5f * u);
                if (hg == AvatarHeadgearStyle.MiniCatOnHead)
                {
                    g.FillPolygon(UiPaintCache.Brush(petCol), [new PointF(cx - 6f * u, hy - 7.5f * u), new PointF(cx - 4.5f * u, hy - 12.5f * u), new PointF(cx - 2f * u, hy - 8.5f * u)]);
                    g.FillPolygon(UiPaintCache.Brush(petCol), [new PointF(cx + 6f * u, hy - 7.5f * u), new PointF(cx + 4.5f * u, hy - 12.5f * u), new PointF(cx + 2f * u, hy - 8.5f * u)]);
                }
                else if (hg == AvatarHeadgearStyle.MiniBearOnHead)
                {
                    g.FillEllipse(UiPaintCache.Brush(petCol), cx - 7.5f * u, hy - 11.5f * u, 4.4f * u, 4.4f * u);
                    g.FillEllipse(UiPaintCache.Brush(petCol), cx + 3.1f * u, hy - 11.5f * u, 4.4f * u, 4.4f * u);
                }
                g.FillEllipse(UiPaintCache.Brush(ink), cx - 3.2f * u, hy - 4.8f * u, 1.8f * u, 1.8f * u);
                g.FillEllipse(UiPaintCache.Brush(ink), cx + 1.4f * u, hy - 4.8f * u, 1.8f * u, 1.8f * u);
                if (hg == AvatarHeadgearStyle.MiniDuckOnHead)
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(249, 115, 22)), cx - 2.0f * u, hy - 3.0f * u, 4.0f * u, 2.2f * u);
                break;

            case AvatarHeadgearStyle.SproutLeafTop:
                var gp = UiPaintCache.Pen(Color.FromArgb(22, 163, 74), MathF.Max(1.6f, 1.8f * u), roundCap: true);
                g.DrawLine(gp, cx, hy + 1f * u, cx, hy - 9f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(34, 197, 94)), cx - 7.5f * u, hy - 12f * u, 7.5f * u, 4.2f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(34, 197, 94)), cx, hy - 12f * u, 7.5f * u, 4.2f * u);
                break;

            case AvatarHeadgearStyle.FriedEggToastTop:
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx - 8.5f * u, hy - 5.5f * u, 17f * u, 9f * u);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(203, 213, 225), 1f), cx - 8.5f * u, hy - 5.5f * u, 17f * u, 9f * u);
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(250, 204, 21)), cx - 3.6f * u, hy - 4.2f * u, 7.2f * u, 5.8f * u);
                break;

            case AvatarHeadgearStyle.BambooConicalHat:
                using (var bp = new GraphicsPath())
                {
                    bp.AddPolygon([new PointF(cx - r * 1.32f, hy + 4.5f * u), new PointF(cx, hy - 12f * u), new PointF(cx + r * 1.32f, hy + 4.5f * u)]);
                    g.FillPath(UiPaintCache.Brush(main), bp);
                    g.DrawPath(stroke, bp);
                    g.DrawLine(UiPaintCache.Pen(trim, MathF.Max(1.1f, 1.2f * u)), cx - r * 0.72f, hy - 1.5f * u, cx + r * 0.72f, hy - 1.5f * u);
                }
                break;

            case AvatarHeadgearStyle.SantaRedHat:
                g.FillPolygon(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), [new PointF(cx - r * 0.85f, hy + 2f * u), new PointF(cx + r * 0.25f, hy - 14f * u), new PointF(cx + r * 0.88f, hy + 2f * u)]);
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(cx - r * 0.92f, hy - 1.5f * u, r * 1.84f, 5.2f * u)), Color.White, Color.LightGray, 3);
                g.FillEllipse(UiPaintCache.Brush(Color.White), cx + r * 0.20f - 3f * u, hy - 16f * u, 6.4f * u, 6.4f * u);
                break;
        }
    }

    // ==================== Extended Eyewear (+30) ====================

    private static void DrawExtendedEyewear(Graphics g, float cx, float eyeY, float eyeDx, float hr, float u, AvatarEyewearStyle style, Color col, Color trim, float ol, Pen pen)
    {
        switch (style)
        {
            case AvatarEyewearStyle.GojoRoundDarkShades:
                g.DrawLine(pen, cx - eyeDx + 4.4f * u, eyeY, cx + eyeDx - 4.4f * u, eyeY);
                foreach (var s in new[] { -1f, 1f })
                {
                    var r = new RectangleF(cx + s * eyeDx - 4.8f * u, eyeY - 4.8f * u, 9.6f * u, 9.6f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(238, 15, 20, 30)), r);
                    g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(148, 163, 184), MathF.Max(1.0f, 1.1f * u)), r);
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(90, Color.White), MathF.Max(1.0f, 1.1f * u)), r.X + 2.2f * u, r.Y + 2.2f * u, r.X + 4.2f * u, r.Y + 4.2f * u);
                }
                break;

            case AvatarEyewearStyle.WhiteBandageWrap:
            case AvatarEyewearStyle.LaceGothicBlindfold:
            case AvatarEyewearStyle.PearlChainBlindfold:
            case AvatarEyewearStyle.GuofengSilkVeil:
                var fill = style switch
                {
                    AvatarEyewearStyle.WhiteBandageWrap => Color.FromArgb(245, 248, 252),
                    AvatarEyewearStyle.GuofengSilkVeil => Color.FromArgb(155, 248, 252, 255),
                    AvatarEyewearStyle.PearlChainBlindfold => Color.FromArgb(145, col),
                    _ => Color.FromArgb(220, col)
                };
                var bf = new RectangleF(cx - hr * 1.05f, eyeY - 5.0f * u, hr * 2.10f, 9.8f * u);
                g.FillRectangle(UiPaintCache.Brush(fill), bf);
                if (style == AvatarEyewearStyle.WhiteBandageWrap)
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(180, 148, 163, 184), MathF.Max(0.9f, 1f * u)), bf.Left, bf.Top + 3.2f * u, bf.Right, bf.Bottom - 2.2f * u);
                else if (style == AvatarEyewearStyle.LaceGothicBlindfold)
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(180, trim), MathF.Max(1.4f, 1.6f * u), DashStyle.Dot), bf.Left, bf.Bottom, bf.Right, bf.Bottom);
                else if (style == AvatarEyewearStyle.PearlChainBlindfold)
                    for (int i = -4; i <= 4; i++) g.FillEllipse(UiPaintCache.Brush(Color.White), cx + i * 3.8f * u - 1.2f * u, bf.Bottom - 1.2f * u, 2.4f * u, 2.4f * u);
                break;

            case AvatarEyewearStyle.ButterflyEyeMask:
            case AvatarEyewearStyle.BatWingGlasses:
                foreach (var s in new[] { -1f, 1f })
                {
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(205, col)), cx + s * eyeDx - 5.8f * u, eyeY - 4.4f * u, 11.6f * u, 8.2f * u);
                    g.DrawEllipse(UiPaintCache.Pen(trim, MathF.Max(1.1f, 1.2f * u)), cx + s * eyeDx - 5.8f * u, eyeY - 4.4f * u, 11.6f * u, 8.2f * u);
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(190, Color.White)), cx + s * eyeDx - 2.6f * u, eyeY - 1.6f * u, 5.2f * u, 3.2f * u);
                }
                break;

            case AvatarEyewearStyle.StarFrameGlasses:
            case AvatarEyewearStyle.HeartFrameGlasses:
            case AvatarEyewearStyle.HeartTintShades:
                g.DrawLine(pen, cx - eyeDx + 4f * u, eyeY, cx + eyeDx - 4f * u, eyeY);
                foreach (var s in new[] { -1f, 1f })
                {
                    var lx = cx + s * eyeDx;
                    if (style == AvatarEyewearStyle.StarFrameGlasses)
                        DrawFourStar(g, lx, eyeY, 5.6f * u, Color.FromArgb(150, col));
                    else
                        DrawTinyHeart(g, lx, eyeY + 0.5f * u, 5.2f * u, style == AvatarEyewearStyle.HeartTintShades ? Color.FromArgb(190, col) : Color.FromArgb(75, col));
                    g.DrawEllipse(pen, lx - 4.8f * u, eyeY - 4.4f * u, 9.6f * u, 8.8f * u);
                }
                break;

            case AvatarEyewearStyle.CatEarGlasses:
            case AvatarEyewearStyle.OctagonGoldGlasses:
            case AvatarEyewearStyle.RimlessGoldGlasses:
            case AvatarEyewearStyle.NerdThickFrame:
            case AvatarEyewearStyle.ChainGoldGlasses:
                var gp = UiPaintCache.Pen(col, style == AvatarEyewearStyle.NerdThickFrame ? MathF.Max(2.2f, 2.5f * u) : MathF.Max(1.1f, 1.2f * u));
                g.DrawLine(gp, cx - eyeDx + 4.4f * u, eyeY, cx + eyeDx - 4.4f * u, eyeY);
                foreach (var s in new[] { -1f, 1f })
                {
                    var lx = cx + s * eyeDx;
                    var r = new RectangleF(lx - 4.8f * u, eyeY - 4.0f * u, 9.6f * u, 8.0f * u);
                    if (style != AvatarEyewearStyle.RimlessGoldGlasses)
                        UiPaintCache.DrawRounded(g, Rectangle.Round(r), Color.FromArgb(26, Color.White), col, style == AvatarEyewearStyle.OctagonGoldGlasses ? 3 : 2, gp.Width);
                    else
                        g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(42, 224, 242, 254)), r);
                    if (style == AvatarEyewearStyle.CatEarGlasses)
                        g.DrawLines(gp, [new PointF(lx + s * 2.2f * u, r.Top), new PointF(lx + s * 4.8f * u, r.Top - 2.6f * u), new PointF(lx + s * 5.0f * u, r.Top + 1.2f * u)]);
                    if (style == AvatarEyewearStyle.ChainGoldGlasses)
                        g.DrawArc(UiPaintCache.Pen(trim, MathF.Max(0.9f, 1f * u), DashStyle.Dot), lx + s * 3.8f * u - 2f * u, eyeY, 4.5f * u, 11f * u, s < 0 ? 90f : 0f, 120f);
                }
                break;

            case AvatarEyewearStyle.UnderRimGlasses:
                g.DrawLine(pen, cx - eyeDx + 4.6f * u, eyeY + 0.5f * u, cx + eyeDx - 4.6f * u, eyeY + 0.5f * u);
                foreach (var s in new[] { -1f, 1f })
                    g.DrawArc(pen, cx + s * eyeDx - 4.8f * u, eyeY - 3.6f * u, 9.6f * u, 7.6f * u, 5f, 170f);
                break;

            case AvatarEyewearStyle.ConanGlareWhite:
                g.DrawLine(pen, cx - eyeDx + 4.6f * u, eyeY, cx + eyeDx - 4.6f * u, eyeY);
                foreach (var s in new[] { -1f, 1f })
                {
                    var lr = Rectangle.Round(new RectangleF(cx + s * eyeDx - 5.0f * u, eyeY - 4.0f * u, 10.0f * u, 8.0f * u));
                    UiPaintCache.DrawRounded(g, lr, Color.FromArgb(245, 255, 255, 255), col, 3, MathF.Max(1.3f, 1.5f * u));
                    DrawFourStar(g, lr.Left + 3f * u, lr.Top + 2.5f * u, 3.0f * u, Color.FromArgb(56, 189, 248));
                }
                break;

            case AvatarEyewearStyle.PowerScouterVisor:
            case AvatarEyewearStyle.CyberBionicEyeRing:
                var sr = Rectangle.Round(new RectangleF(cx + eyeDx - 5.4f * u, eyeY - 4.0f * u, 11.4f * u, 7.8f * u));
                UiPaintCache.DrawRounded(g, sr, Color.FromArgb(145, col), trim, 3, MathF.Max(1.3f, 1.5f * u));
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(0.9f, 1f * u)), sr.Left + 2f * u, eyeY, sr.Right - 2f * u, eyeY);
                break;

            case AvatarEyewearStyle.SteampunkBrassGoggles:
            case AvatarEyewearStyle.SkiMirrorGoggles:
            case AvatarEyewearStyle.HoloDataHud:
            case AvatarEyewearStyle.Y2kGradientShades:
            case AvatarEyewearStyle.AviatorPilotShades:
            case AvatarEyewearStyle.FlipUpShades:
            case AvatarEyewearStyle.FlameShapedShades:
                var fillA = style is AvatarEyewearStyle.HoloDataHud ? 115 : 210;
                g.DrawLine(pen, cx - hr * 0.96f, eyeY - 1.2f * u, cx + hr * 0.96f, eyeY - 1.2f * u);
                foreach (var s in new[] { -1f, 1f })
                {
                    var lr = Rectangle.Round(new RectangleF(cx + s * eyeDx - 5.4f * u, eyeY - 3.8f * u, 10.8f * u, 7.4f * u));
                    UiPaintCache.DrawRounded(g, lr, Color.FromArgb(fillA, col), trim, style == AvatarEyewearStyle.SteampunkBrassGoggles ? 5 : 3, MathF.Max(1.3f, 1.5f * u));
                    g.DrawLine(UiPaintCache.Pen(Color.FromArgb(145, Color.White), MathF.Max(1.1f, 1.2f * u)), lr.Left + 2f * u, lr.Top + 1.5f * u, lr.Right - 2f * u, lr.Top + 1.5f * u);
                }
                break;

            case AvatarEyewearStyle.Pixel8BitShades:
                g.FillRectangle(UiPaintCache.Brush(Color.Black), cx - hr * 0.92f, eyeY - 3.0f * u, hr * 1.84f, 2.2f * u);
                foreach (var s in new[] { -1f, 1f })
                {
                    var px = cx + s * eyeDx - 4.6f * u;
                    g.FillRectangle(UiPaintCache.Brush(Color.Black), px, eyeY - 3.0f * u, 9.2f * u, 5.6f * u);
                    g.FillRectangle(UiPaintCache.Brush(Color.White), px + 1.6f * u, eyeY - 1.6f * u, 2.0f * u, 1.6f * u);
                    g.FillRectangle(UiPaintCache.Brush(Color.White), px + 4.4f * u, eyeY - 0.2f * u, 2.0f * u, 1.6f * u);
                }
                break;

            case AvatarEyewearStyle.Retro3DRedBlue:
                g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.4f, 1.6f * u)), cx - hr * 0.94f, eyeY - 0.8f * u, cx + hr * 0.94f, eyeY - 0.8f * u);
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(cx - eyeDx - 5.0f * u, eyeY - 3.6f * u, 10f * u, 7.0f * u)), Color.FromArgb(175, 239, 68, 68), Color.White, 2, 1.4f);
                UiPaintCache.DrawRounded(g, Rectangle.Round(new RectangleF(cx + eyeDx - 5.0f * u, eyeY - 3.6f * u, 10f * u, 7.0f * u)), Color.FromArgb(175, 14, 165, 233), Color.White, 2, 1.4f);
                break;

            case AvatarEyewearStyle.WhiteBandageLeftPatch:
            case AvatarEyewearStyle.ChuuniRedPatch:
                var pc = style == AvatarEyewearStyle.WhiteBandageLeftPatch ? Color.FromArgb(245, 248, 252) : Color.FromArgb(153, 27, 27);
                g.DrawLine(UiPaintCache.Pen(pc, MathF.Max(1.3f, 1.5f * u)), cx - hr * 1.02f, eyeY - 4.0f * u, cx + hr * 1.02f, eyeY + 2.2f * u);
                g.FillEllipse(UiPaintCache.Brush(pc), cx + eyeDx - 4.6f * u, eyeY - 3.8f * u, 9.2f * u, 7.6f * u);
                if (style == AvatarEyewearStyle.ChuuniRedPatch)
                    DrawFourStar(g, cx + eyeDx, eyeY, 2.4f * u, Color.Gold);
                break;
        }
    }

    // ==================== Extended Ear Accessories (+32) ====================

    private static void DrawExtendedEarAccessory(Graphics g, float rightEarX, float leftEarX, float lobeY, float hr, float u, AvatarEarAccessoryStyle ea, Color col, Color ink, float ol)
    {
        var p = UiPaintCache.Pen(col, MathF.Max(1.1f, 1.25f * u * ol), roundCap: true);
        foreach (var ex in new[] { rightEarX, leftEarX })
        {
            switch (ea)
            {
                case AvatarEarAccessoryStyle.SunHanafudaDeluxe:
                    var c = new RectangleF(ex - 2.2f * u, lobeY + 0.4f * u, 4.4f * u, 8.2f * u);
                    g.FillRectangle(UiPaintCache.Brush(Color.White), c);
                    g.DrawRectangle(UiPaintCache.Pen(ink, MathF.Max(0.75f, 0.85f * u)), c.X, c.Y, c.Width, c.Height);
                    // Rising red sun + subtle rays + dark green/slate mountain base
                    g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(220, 38, 38)), ex - 1.35f * u, lobeY + 1.3f * u, 2.7f * u, 2.7f * u);
                    var rayP = UiPaintCache.Pen(Color.FromArgb(190, 220, 38, 38), MathF.Max(0.45f, 0.5f * u));
                    g.DrawLine(rayP, ex - 1.8f * u, lobeY + 4.8f * u, ex - 0.5f * u, lobeY + 3.8f * u);
                    g.DrawLine(rayP, ex + 1.8f * u, lobeY + 4.8f * u, ex + 0.5f * u, lobeY + 3.8f * u);
                    g.DrawLine(rayP, ex, lobeY + 5.2f * u, ex, lobeY + 4.0f * u);
                    g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(30, 41, 59)), ex - 1.9f * u, lobeY + 6.4f * u, 3.8f * u, 1.9f * u);
                    break;
                case AvatarEarAccessoryStyle.StarMoonEarCuff:
                case AvatarEarAccessoryStyle.ChainEarCuff:
                case AvatarEarAccessoryStyle.DoubleSilverCuff:
                    g.DrawArc(p, ex - 2.2f * u, lobeY - 3.6f * u, 4.4f * u, 3.0f * u, 0f, 360f);
                    g.DrawArc(p, ex - 2.2f * u, lobeY - 1.2f * u, 4.4f * u, 3.0f * u, 0f, 360f);
                    if (ea == AvatarEarAccessoryStyle.ChainEarCuff) g.DrawLine(p, ex, lobeY + 1.5f * u, ex, lobeY + 6.5f * u);
                    break;
                case AvatarEarAccessoryStyle.RibbonTasselDrops:
                case AvatarEarAccessoryStyle.ChineseKnotTassel:
                    DrawMiniRibbonBow(g, ex, lobeY + 1.8f * u, 2.4f * u, col, Color.Gold);
                    g.DrawLine(p, ex, lobeY + 2.8f * u, ex, lobeY + 7.2f * u);
                    break;
                case AvatarEarAccessoryStyle.JadePingAnDisc:
                    g.DrawEllipse(UiPaintCache.Pen(col, MathF.Max(1.6f, 1.8f * u)), ex - 2.2f * u, lobeY + 1.2f * u, 4.4f * u, 4.4f * u);
                    break;
                case AvatarEarAccessoryStyle.BambooJadeDrops:
                    g.FillRectangle(UiPaintCache.Brush(col), ex - 1.1f * u, lobeY + 1.0f * u, 2.2f * u, 6.2f * u);
                    break;
                case AvatarEarAccessoryStyle.SakuraBlossomDrops:
                case AvatarEarAccessoryStyle.RoseDrops:
                    DrawFlower(g, ex, lobeY + 2.8f * u, 2.6f * u, 5, col, Color.White);
                    break;
                case AvatarEarAccessoryStyle.AsymMoonStarDrops:
                    if (ex == rightEarX) DrawCrescent(g, ex, lobeY + 3.2f * u, 2.4f * u, col, Color.White);
                    else DrawFourStar(g, ex, lobeY + 3.2f * u, 2.8f * u, col);
                    break;
                case AvatarEarAccessoryStyle.CrystalTeardrop:
                    DrawGemDiamond(g, ex, lobeY + 3.4f * u, 2.0f * u, 3.2f * u, col, Color.White);
                    break;
                case AvatarEarAccessoryStyle.HeartChainDrops:
                case AvatarEarAccessoryStyle.StrawberryDrops:
                    g.DrawLine(p, ex, lobeY, ex, lobeY + 2.6f * u);
                    DrawTinyHeart(g, ex, lobeY + 4.4f * u, 2.4f * u, col);
                    break;
                case AvatarEarAccessoryStyle.GummyBearDrops:
                case AvatarEarAccessoryStyle.MiniGhostDrops:
                    g.FillEllipse(UiPaintCache.Brush(col), ex - 2.0f * u, lobeY + 1.8f * u, 4.0f * u, 4.8f * u);
                    break;
                case AvatarEarAccessoryStyle.PokerSuitDrops:
                    DrawGemDiamond(g, ex, lobeY + 3.4f * u, 2.1f * u, 2.8f * u, ex == rightEarX ? Color.Crimson : ink, Color.White);
                    break;
                case AvatarEarAccessoryStyle.KeyLockDrops:
                    g.DrawEllipse(p, ex - 1.4f * u, lobeY + 0.6f * u, 2.8f * u, 2.8f * u);
                    g.DrawLine(p, ex, lobeY + 3.4f * u, ex, lobeY + 7.2f * u);
                    break;
                case AvatarEarAccessoryStyle.FeatherLongDrops:
                case AvatarEarAccessoryStyle.BatAngelAsymWings:
                    g.FillEllipse(UiPaintCache.Brush(col), ex - 1.5f * u, lobeY + 1.2f * u, 3.0f * u, 6.8f * u);
                    break;
                case AvatarEarAccessoryStyle.ShrineBellDrops:
                case AvatarEarAccessoryStyle.RedLanternDrops:
                    g.FillEllipse(UiPaintCache.Brush(col), ex - 2.2f * u, lobeY + 1.4f * u, 4.4f * u, 4.4f * u);
                    g.DrawLine(UiPaintCache.Pen(Color.Gold, 1f), ex - 2.0f * u, lobeY + 3.6f * u, ex + 2.0f * u, lobeY + 3.6f * u);
                    break;
                case AvatarEarAccessoryStyle.FoldingFanDrops:
                    g.FillPie(UiPaintCache.Brush(col), ex - 3.6f * u, lobeY + 0.8f * u, 7.2f * u, 7.2f * u, 30f, 120f);
                    break;
                case AvatarEarAccessoryStyle.SeashellPearlDrops:
                    g.FillPie(UiPaintCache.Brush(col), ex - 2.8f * u, lobeY + 1.2f * u, 5.6f * u, 5.6f * u, 180f, 180f);
                    g.FillEllipse(UiPaintCache.Brush(Color.White), ex - 1.2f * u, lobeY + 3.6f * u, 2.4f * u, 2.4f * u);
                    break;
                case AvatarEarAccessoryStyle.SnowflakeDrops:
                    DrawSnowflake(g, ex, lobeY + 3.6f * u, 2.6f * u, col);
                    break;
                case AvatarEarAccessoryStyle.FlameDrops:
                case AvatarEarAccessoryStyle.LightningMetalDrops:
                case AvatarEarAccessoryStyle.MiniSwordDrops:
                    g.DrawLines(p, [new PointF(ex, lobeY + 0.5f * u), new PointF(ex - 1.6f * u, lobeY + 3.6f * u), new PointF(ex + 1.4f * u, lobeY + 4.2f * u), new PointF(ex - 0.8f * u, lobeY + 7.4f * u)]);
                    break;
                case AvatarEarAccessoryStyle.SteampunkGearDrops:
                case AvatarEarAccessoryStyle.CyberGlowStuds:
                    g.FillEllipse(UiPaintCache.Brush(col), ex - 2.0f * u, lobeY + 0.6f * u, 4.0f * u, 4.0f * u);
                    g.DrawEllipse(UiPaintCache.Pen(Color.White, 0.9f), ex - 1.0f * u, lobeY + 1.6f * u, 2.0f * u, 2.0f * u);
                    break;
                case AvatarEarAccessoryStyle.WirelessEarbuds:
                    g.FillEllipse(UiPaintCache.Brush(Color.White), ex - 1.6f * u, lobeY - 2.0f * u, 3.2f * u, 2.8f * u);
                    g.DrawLine(UiPaintCache.Pen(Color.White, MathF.Max(1.4f, 1.6f * u), roundCap: true), ex, lobeY - 0.6f * u, ex, lobeY + 4.2f * u);
                    break;
                case AvatarEarAccessoryStyle.TacticalCommsMic:
                    if (ex == leftEarX)
                    {
                        g.FillRectangle(UiPaintCache.Brush(ink), ex - 1.8f * u, lobeY - 2.6f * u, 3.6f * u, 5.2f * u);
                        g.DrawLine(UiPaintCache.Pen(col, MathF.Max(1.2f, 1.3f * u), roundCap: true), ex, lobeY + 1.6f * u, ex - 6.5f * u, lobeY + 5.2f * u);
                    }
                    break;
            }
        }
    }
}
