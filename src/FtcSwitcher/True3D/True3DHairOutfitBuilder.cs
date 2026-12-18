using System.Numerics;

namespace FtcSwitcher.True3D;

/// <summary>
/// Builds true 3D multi-strand sculpted anime hair (inner skull cap, front bangs locks, side cheek locks,
/// full 360-degree back hair / twin-tails / ponytail / buns / drills / wolf-cut, ahoge with spring weights)
/// plus 16 sculpted 3D outfits and 3D eyewear / headgear / ear accessories.
/// </summary>
internal static class True3DHairOutfitBuilder
{
    public static void BuildHairAndAccessories(True3DMeshAccumulator acc, AvatarRecipe recipe)
    {
        var cfg = recipe.True3D ?? new True3DAvatarConfig();
        var hc = True3DAnimeMeshBuilder.HeadCenter;

        var hairCol = True3DMeshAccumulator.HexToLinear(recipe.HairHex, new Vector3(0.24f, 0.30f, 0.46f));
        var tipCol = !string.IsNullOrWhiteSpace(cfg.HairTipGradientHex)
            ? True3DMeshAccumulator.HexToLinear(cfg.HairTipGradientHex, hairCol)
            : Vector3.Lerp(hairCol, True3DMeshAccumulator.HexToLinear(recipe.HairHighlightHex, hairCol * 1.18f), 0.25f);
        float gradStart = 1f - cfg.HairGradientHeight / 100f;
        float vol = cfg.HairVolume / 100f;
        float bangsLen = cfg.BangsLength / 100f;
        float backLen = cfg.BackHairLength / 100f;
        float curl = cfg.HairCurl / 100f;
        float physMul = cfg.HairPhysicsEnabled ? 1f : 0f;

        // 1. Inner sculpted hair shell (hugs upper & back cranium seamlessly so scalp never leaks from any 360° angle!)
        BuildInnerHairCap(acc, hc, vol, hairCol, tipCol, gradStart);

        // 2. Sculpted 3D Front Bangs Locks (9..13 individual tapered curved ribbons!)
        BuildFrontBangs(acc, hc, cfg.HairFront, vol, bangsLen, curl, hairCol, tipCol, gradStart);

        // 3. Sculpted 3D Side Cheek-Framing Locks (with gentle spring lag!)
        BuildSideLocks(acc, hc, cfg.HairSide, vol, bangsLen, curl, hairCol, tipCol, gradStart, physMul);

        // 4. Sculpted 3D Back Hair (16 distinct 360° silhouettes!)
        BuildBackHair(acc, hc, cfg.HairBack, vol, backLen, curl, hairCol, tipCol, gradStart, physMul);

        // 5. Ahoge (spring-bouncing top hair curl)
        if (cfg.Ahoge != True3DAhogeKind.None)
            BuildAhoge(acc, hc, cfg.Ahoge, vol, hairCol, tipCol, physMul);

        // 6. Sculpted 3D Outfit over neck/shoulders/upper bust
        BuildOutfit3D(acc, recipe, cfg);

        // 7. 3D Eyewear, Headgear & Earrings
        BuildEyewear3D(acc, hc, recipe, cfg);
        BuildHeadgear3D(acc, hc, recipe, cfg);
        BuildEarrings3D(acc, hc, recipe, cfg);
    }

    private static void BuildInnerHairCap(True3DMeshAccumulator acc, Vector3 hc, float vol, Vector3 rootCol, Vector3 tipCol, float gradStart)
    {
        const int lat = 26, lon = 42;
        int vStart = acc.Vertices.Count, iStart = acc.Indices.Count;
        var meta = new Vector4(True3DMatType.Hair, True3DBoneGroup.Rigid, 0f, 0.35f);

        for (int iy = 0; iy <= lat; iy++)
        {
            float v = iy / (float)lat;
            float phi = v * MathF.PI * 0.80f; // Crown down to lower occiput/nape
            float sp = MathF.Sin(phi), cp = MathF.Cos(phi);

            for (int ix = 0; ix <= lon; ix++)
            {
                float u = ix / (float)lon;
                float theta = (u - 0.5f) * MathF.PI * 2f;
                float st = MathF.Sin(theta), ct = MathF.Cos(theta);
                float absTheta = MathF.Abs(theta);

                // Carve hairline cleanly up over forehead so parted bangs show natural skin with zero gray shelf!
                float frontFactor = Math.Clamp((1.18f - absTheta) / 0.88f, 0f, 1f);
                float maxPhi = MathF.PI * (0.84f - frontFactor * 0.48f);
                float effPhi = MathF.Min(phi, maxPhi);
                float esp = MathF.Sin(effPhi), ecp = MathF.Cos(effPhi);

                // Tuck the hairline rim flush onto the skull near maxPhi on the front so no floating edge shows
                float rimTuck = frontFactor * Math.Clamp((phi - (maxPhi - 0.14f)) / 0.16f, 0f, 1f) * 0.022f;
                float rx = (0.374f + 0.026f * vol - rimTuck) * (1f + 0.042f * MathF.Sin(effPhi));
                float ry = 0.412f + 0.022f * vol;
                float rz = (0.392f + 0.026f * vol - rimTuck) * (absTheta > 1.15f ? 1.06f : 1.0f);

                // Subtle sculpted crown ridge wave for anisotropic Kajiya-Kay hair light!
                float wave = MathF.Sin(theta * 14f) * 0.006f * esp;
                var pos = hc + new Vector3(esp * st * (rx + wave), ecp * ry + 0.014f, esp * ct * (rz + wave));
                float grad = Math.Clamp((v - gradStart) / MathF.Max(0.1f, 1f - gradStart), 0f, 1f);
                var col = Vector3.Lerp(rootCol, tipCol, grad * 0.55f);
                acc.AddVertex(pos, Vector3.UnitY, new Vector2(u, v), new Vector4(col, 0.94f), meta);
            }
        }

        int stride = lon + 1;
        for (int iy = 0; iy < lat; iy++)
            for (int ix = 0; ix < lon; ix++)
            {
                int a = vStart + iy * stride + ix;
                acc.AddQuad(a, a + stride, a + stride + 1, a + 1);
            }
        acc.RecomputeSmoothNormals(vStart, acc.Vertices.Count - vStart, iStart, acc.Indices.Count - iStart);
    }

    private static void BuildFrontBangs(
        True3DMeshAccumulator acc, Vector3 hc, True3DHairFrontKind kind,
        float vol, float lenMul, float curl, Vector3 rootCol, Vector3 tipCol, float gradStart)
    {
        if (kind == True3DHairFrontKind.SlickBack)
        {
            // Swept-back spiky tufts rising above forehead!
            for (int i = -4; i <= 4; i++)
            {
                float t = i / 4f;
                float ang = t * 0.92f;
                Vector3 p0 = hc + new Vector3(MathF.Sin(ang) * 0.25f, 0.30f, MathF.Cos(ang) * 0.31f);
                Vector3 p1 = hc + new Vector3(MathF.Sin(ang) * 0.32f, 0.44f * vol, MathF.Cos(ang) * 0.24f);
                Vector3 p2 = hc + new Vector3(MathF.Sin(ang) * 0.36f, 0.47f * vol, -0.02f - MathF.Abs(t) * 0.08f);
                acc.AddSculptedRibbon([p0, p1, p2], [0.055f, 0.048f, 0.010f], [0.032f, 0.028f, 0.008f], Vector3.UnitY, rootCol, tipCol, gradStart, True3DMatType.Hair, True3DBoneGroup.Rigid);
            }
            return;
        }

        if (kind == True3DHairFrontKind.GojoUpSweep)
        {
            // Iconic dynamic Gojo Satoru windswept anime hair: smooth curved crown-to-brow bangs leaving eyes clear + swept side-crown spikes!
            int count = 9;
            for (int i = 0; i < count; i++)
            {
                float u = i / (float)(count - 1) * 2f - 1f;
                float ang = u * 1.08f;
                float rad = 0.382f + 0.022f * vol;
                // Varied anime lock rhythm: shorter airy center locks revealing eyes, longer framing side locks!
                float edgeBonus = MathF.Pow(MathF.Abs(u), 1.6f) * 0.11f;
                float drop = (0.145f + edgeBonus + (i % 2 == 0 ? 0.024f : -0.014f)) * lenMul;
                float sweep = (0.045f + u * 0.042f) * (1f + curl * 0.3f);

                Vector3 c0 = hc + new Vector3(MathF.Sin(ang * 0.35f) * 0.12f, 0.435f, MathF.Cos(ang * 0.35f) * 0.12f);
                Vector3 c1 = hc + new Vector3(MathF.Sin(ang * 0.82f) * (rad * 0.92f), 0.395f, MathF.Cos(ang * 0.82f) * (rad * 0.95f));
                Vector3 c2 = hc + new Vector3(MathF.Sin(ang) * (rad + 0.015f) + sweep * 0.45f, 0.25f - drop * 0.42f, MathF.Cos(ang) * (rad + 0.038f));
                Vector3 c3 = hc + new Vector3(MathF.Sin(ang) * (rad + 0.020f) + sweep, 0.24f - drop, MathF.Cos(ang) * (rad + 0.026f) + 0.012f);

                float w0 = (0.088f - MathF.Abs(u) * 0.012f) * (1f + (vol - 1f) * 0.35f);
                AddSmoothBezierHairLock(acc, c0, c1, c2, c3, 7, w0, 0.010f, 0.036f, 0.006f,
                    new Vector3(MathF.Sin(ang), 0.20f, MathF.Cos(ang)), rootCol, tipCol, gradStart, True3DBoneGroup.HairPhysics, 0.18f);

                // Stylish soft windswept crown tufts sweeping up & back (natural volume, NOT vertical pineapple!)
                if (i is 1 or 3 or 5 or 7)
                {
                    Vector3 t0 = hc + new Vector3(MathF.Sin(ang * 0.3f) * 0.10f, 0.43f, MathF.Cos(ang * 0.3f) * 0.08f);
                    Vector3 t1 = hc + new Vector3(MathF.Sin(ang) * 0.24f, 0.47f + 0.025f * vol, MathF.Cos(ang) * 0.18f);
                    Vector3 t2 = hc + new Vector3(MathF.Sin(ang) * 0.38f + sweep * 0.5f, 0.46f + 0.04f * vol, MathF.Cos(ang) * 0.26f - 0.06f);
                    Vector3 t3 = hc + new Vector3(MathF.Sin(ang) * 0.46f + sweep * 0.7f, 0.40f + 0.03f * vol, MathF.Cos(ang) * 0.22f - 0.14f);
                    AddSmoothBezierHairLock(acc, t0, t1, t2, t3, 6, 0.072f, 0.008f, 0.032f, 0.006f,
                        new Vector3(MathF.Sin(ang) * 0.4f, 0.9f, MathF.Cos(ang) * 0.3f), rootCol, tipCol, gradStart, True3DBoneGroup.HairPhysics, 0.22f);
                }
            }
            return;
        }

        // General sculpted 3D front bangs: smooth 7-ring cubic Bezier dome curve + organic 3-group anime bangs (never covering eyes!)
        int lockCount = kind is True3DHairFrontKind.BluntFull or True3DHairFrontKind.HimeCut ? 9 : 8;
        bool centerPart = kind is True3DHairFrontKind.CenterPartCurtain or True3DHairFrontKind.FrierenSymm or True3DHairFrontKind.FrenchEight or True3DHairFrontKind.WuxianDragon;
        bool sideSweep = kind is True3DHairFrontKind.SideSweepCool or True3DHairFrontKind.CoverOneEye;
        bool spiky = kind is True3DHairFrontKind.SpikyShonen or True3DHairFrontKind.WolfChoppy or True3DHairFrontKind.MessyFluffy;

        for (int i = 0; i < lockCount; i++)
        {
            float u = i / (float)(lockCount - 1) * 2f - 1f; // -1..+1
            if (centerPart && MathF.Abs(u) < 0.10f) continue;

            float ang = u * 1.10f;
            float sideDir = centerPart ? MathF.Sign(u) * 0.88f : (sideSweep ? 0.85f : MathF.Sign(u) * 0.28f);
            // Organic anime fringe silhouette: clear over the eyes in center, curving softly longer toward temples!
            float templeCurve = MathF.Pow(MathF.Abs(u), 1.7f) * 0.12f;
            float baseDrop = kind == True3DHairFrontKind.BluntFull ? 0.175f : 0.160f;
            float drop = (baseDrop + templeCurve + (spiky ? (i % 2 == 0 ? 0.035f : -0.022f) : (i % 2 == 0 ? 0.015f : -0.010f))) * lenMul;
            if (kind == True3DHairFrontKind.CoverOneEye && u > 0.08f) drop *= 1.55f;
            if (kind == True3DHairFrontKind.AnyaSoftM && MathF.Abs(u) < 0.26f) drop *= 1.15f;

            float rad = 0.382f + 0.022f * vol;
            Vector3 c0 = hc + new Vector3(MathF.Sin(ang * 0.35f) * 0.13f, 0.435f, MathF.Cos(ang * 0.35f) * 0.13f);
            Vector3 c1 = hc + new Vector3(MathF.Sin(ang * 0.84f) * (rad * 0.94f), 0.395f, MathF.Cos(ang * 0.84f) * (rad * 0.96f));
            Vector3 c2 = hc + new Vector3(MathF.Sin(ang) * rad + sideDir * (0.030f + curl * 0.028f), 0.25f - drop * 0.45f, MathF.Cos(ang) * (rad + 0.038f));
            Vector3 c3 = hc + new Vector3(MathF.Sin(ang) * (rad + 0.004f) + sideDir * (0.052f + curl * 0.045f), 0.24f - drop, MathF.Cos(ang) * (rad + 0.020f) + (spiky ? 0.020f : 0.002f));

            // Wider central locks + tapered wispy accents -> classic sculpted anime bangs (zero repetitive sawtooth!)
            float widthVar = 1f - 0.14f * (i % 2);
            float baseW = (kind == True3DHairFrontKind.BluntFull ? 0.098f : 0.090f) * widthVar * (1f + (vol - 1f) * 0.35f);
            float tipW = kind == True3DHairFrontKind.BluntFull ? 0.068f : 0.010f;
            AddSmoothBezierHairLock(acc, c0, c1, c2, c3, 7, baseW, tipW, 0.036f, 0.007f,
                new Vector3(MathF.Sin(ang), 0.15f, MathF.Cos(ang)), rootCol, tipCol, gradStart, True3DBoneGroup.HairPhysics, 0.16f);
        }
    }

    private static void BuildSideLocks(
        True3DMeshAccumulator acc, Vector3 hc, True3DHairSideKind kind,
        float vol, float lenMul, float curl, Vector3 rootCol, Vector3 tipCol, float gradStart, float physMul)
    {
        float sideLen = kind switch
        {
            True3DHairSideKind.ShortFeathered or True3DHairSideKind.RazorSharp => 0.48f,
            True3DHairSideKind.BehindEarTuck => 0.44f,
            True3DHairSideKind.CheekHugLong or True3DHairSideKind.DragonWhiskers => 0.88f,
            True3DHairSideKind.HimeBluntLocks => 0.66f,
            _ => 0.72f
        } * lenMul;

        for (int side = -1; side <= 1; side += 2)
        {
            for (int layer = 0; layer < 2; layer++)
            {
                float ang = side * (1.16f + layer * 0.24f);
                float rOut = 0.375f + 0.025f * vol + layer * 0.014f;
                float inward = (kind == True3DHairSideKind.CheekHugLong ? -0.055f : 0.02f) * side;
                float zOff = layer == 0 ? 0.065f : -0.015f;
                float curlOut = MathF.Sin(layer * 1.5f + 0.8f) * curl * 0.07f * side;

                Vector3 p0 = hc + new Vector3(MathF.Sin(ang * 0.5f) * 0.18f, 0.42f, MathF.Cos(ang * 0.5f) * 0.18f);
                Vector3 p1 = hc + new Vector3(MathF.Sin(ang) * rOut, 0.24f, MathF.Cos(ang) * rOut + zOff);
                Vector3 p2 = hc + new Vector3(MathF.Sin(ang) * (rOut + 0.008f) + inward * 0.55f, 0.14f - sideLen * 0.48f, MathF.Cos(ang) * rOut + zOff + 0.028f);
                Vector3 p3 = hc + new Vector3(MathF.Sin(ang) * (rOut - 0.015f) + inward + curlOut, 0.14f - sideLen, MathF.Cos(ang) * (rOut - 0.012f) + zOff + 0.036f);

                float w0 = (layer == 0 ? 0.068f : 0.060f) * (1f + (vol - 1f) * 0.35f);
                float wTip = kind == True3DHairSideKind.HimeBluntLocks ? 0.044f : 0.008f;
                AddSmoothBezierHairLock(acc, p0, p1, p2, p3, 7, w0, wTip, 0.034f, 0.008f,
                    new Vector3(side, 0f, 0.55f), rootCol, tipCol, gradStart, True3DBoneGroup.HairPhysics, 0.52f * physMul);
            }
        }
    }

    private static void BuildBackHair(
        True3DMeshAccumulator acc, Vector3 hc, True3DHairBackKind kind,
        float vol, float lenMul, float curl, Vector3 rootCol, Vector3 tipCol, float gradStart, float physMul)
    {
        // 1. CONTINUOUS GAP-FREE SCULPTED 3D HAIR VOLUME DRAPE (zero background stripes between strands!)
        bool isShort = kind is True3DHairBackKind.ShortCrop or True3DHairBackKind.SpikyBack or True3DHairBackKind.XianxiaTopknot or True3DHairBackKind.HighPonytail or True3DHairBackKind.HighTwinBuns or True3DHairBackKind.NezhaRibbons;
        float baseLen = kind switch
        {
            True3DHairBackKind.ShortCrop or True3DHairBackKind.SpikyBack => 0.40f,
            True3DHairBackKind.BobCut or True3DHairBackKind.FluffyMedium => 0.62f,
            True3DHairBackKind.WolfCutMullet or True3DHairBackKind.LayeredShoulder => 0.78f,
            True3DHairBackKind.HighPonytail or True3DHairBackKind.HighTwinBuns or True3DHairBackKind.NezhaRibbons or True3DHairBackKind.XianxiaTopknot => 0.42f,
            _ => 0.98f
        } * lenMul;

        BuildContinuousBackHairDrape(acc, hc, kind, vol, baseLen, curl, rootCol, tipCol, gradStart, (isShort ? 0.16f : 0.72f) * physMul);

        // 2. Sculpted Volumetric Accent Locks layered seamlessly over the continuous hair drape!
        int strandCount = isShort ? 10 : 12;
        for (int i = 0; i < strandCount; i++)
        {
            float u = i / (float)(strandCount - 1) * 2f - 1f; // -1..+1 around rear arc
            float theta = MathF.PI - u * 1.72f;
            float st = MathF.Sin(theta), ct = MathF.Cos(theta);
            float rad = 0.408f + 0.032f * vol;
            float sLen = baseLen * (0.92f + 0.14f * MathF.Cos(u * 2.1f) + (i % 2 == 0 ? 0.05f : -0.04f));
            float flare = (kind == True3DHairBackKind.SpikyBack ? 0.09f : 0.052f) + curl * 0.055f;

            Vector3 p0 = hc + new Vector3(st * 0.26f, 0.34f, ct * 0.28f);
            Vector3 p1 = hc + new Vector3(st * rad, 0.14f, ct * (rad + 0.02f));
            Vector3 p2 = hc + new Vector3(st * (rad + flare * 0.58f), 0.14f - sLen * 0.48f, ct * (rad + flare * 0.65f));
            Vector3 p3 = hc + new Vector3(st * (rad + flare), 0.14f - sLen, ct * (rad + flare * 0.9f) + (kind == True3DHairBackKind.BobCut ? 0.05f : -0.03f));

            float hw = (isShort ? 0.095f : 0.105f) * (1f + (vol - 1f) * 0.35f);
            float sway = (isShort ? 0.18f : 0.78f) * physMul;
            acc.AddSculptedRibbon([p0, p1, p2, p3], [hw, hw * 0.96f, hw * 0.78f, 0.012f], [0.038f, 0.034f, 0.026f, 0.008f],
                new Vector3(st, 0f, ct), rootCol, tipCol, gradStart, True3DMatType.Hair, True3DBoneGroup.HairPhysics, sway);
        }

        // Signature sculpted 3D extensions (Ultra Twin-Tails, High Ponytail, Twin Buns, Drill Curls, Xianxia Topknot!)
        if (kind is True3DHairBackKind.UltraTwinTails or True3DHairBackKind.LowTwinTails or True3DHairBackKind.TwinDrillCurls)
        {
            float tailY = kind == True3DHairBackKind.LowTwinTails ? 0.06f : 0.28f;
            float tailLen = (kind == True3DHairBackKind.UltraTwinTails ? 1.18f : 0.92f) * lenMul;
            bool drill = kind == True3DHairBackKind.TwinDrillCurls;

            for (int side = -1; side <= 1; side += 2)
            {
                // Hair tie ribbon knot
                var rootP = hc + new Vector3(side * 0.36f, tailY, -0.10f);
                acc.AddEllipsoid(rootP, new Vector3(0.055f, 0.055f, 0.055f), Quaternion.Identity, tipCol, True3DMatType.MetalTrim);

                for (int sub = 0; sub < (drill ? 1 : 3); sub++)
                {
                    float subOff = (sub - 1) * 0.055f;
                    var pts = new Vector3[7];
                    var hws = new float[7];
                    var ths = new float[7];
                    for (int k = 0; k < 7; k++)
                    {
                        float t = k / 6f;
                        float helix = drill ? MathF.Sin(t * MathF.PI * 5f) * 0.065f : MathF.Sin(t * MathF.PI * 1.4f + sub) * (0.05f + curl * 0.06f);
                        float archX = side * (0.36f + MathF.Sin(t * MathF.PI * 0.65f) * (0.26f + sub * 0.05f)) + helix;
                        float archY = tailY + MathF.Sin(t * MathF.PI * 0.45f) * 0.12f - t * tailLen;
                        float archZ = -0.10f - t * 0.12f + subOff + (drill ? MathF.Cos(t * MathF.PI * 5f) * 0.065f : 0f);
                        pts[k] = hc + new Vector3(archX, archY, archZ);
                        hws[k] = (drill ? 0.105f : 0.075f) * (1f - t * 0.72f) * vol;
                        ths[k] = (drill ? 0.095f : 0.052f) * (1f - t * 0.72f) * vol;
                    }
                    acc.AddSculptedRibbon(pts, hws, ths, new Vector3(side, 0.2f, -0.5f), rootCol, tipCol, gradStart, True3DMatType.Hair, True3DBoneGroup.HairPhysics, 1.15f * physMul);
                }
            }
        }
        else if (kind == True3DHairBackKind.HighPonytail)
        {
            var rootP = hc + new Vector3(0f, 0.34f, -0.34f);
            acc.AddEllipsoid(rootP, new Vector3(0.065f, 0.055f, 0.055f), Quaternion.Identity, tipCol, True3DMatType.MetalTrim);
            for (int sub = -1; sub <= 1; sub++)
            {
                var pts = new Vector3[6];
                var hws = new float[6];
                var ths = new float[6];
                for (int k = 0; k < 6; k++)
                {
                    float t = k / 5f;
                    pts[k] = hc + new Vector3(sub * (0.06f + t * 0.08f), 0.34f + MathF.Sin(t * MathF.PI * 0.5f) * 0.10f - t * 1.05f * lenMul, -0.34f - MathF.Sin(t * MathF.PI * 0.7f) * 0.24f);
                    hws[k] = 0.085f * (1f - t * 0.74f) * vol;
                    ths[k] = 0.058f * (1f - t * 0.74f) * vol;
                }
                acc.AddSculptedRibbon(pts, hws, ths, -Vector3.UnitZ, rootCol, tipCol, gradStart, True3DMatType.Hair, True3DBoneGroup.HairPhysics, 1.10f * physMul);
            }
        }
        else if (kind is True3DHairBackKind.HighTwinBuns or True3DHairBackKind.NezhaRibbons)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                var bunP = hc + new Vector3(side * 0.34f, 0.38f, -0.06f);
                acc.AddEllipsoid(bunP, new Vector3(0.125f, 0.125f, 0.115f) * vol, Quaternion.Identity, rootCol, True3DMatType.Hair);
                if (kind == True3DHairBackKind.NezhaRibbons)
                {
                    var ribCol = new Vector3(0.88f, 0.14f, 0.14f);
                    acc.AddTorusArc(bunP, Quaternion.CreateFromYawPitchRoll(side * 0.5f, 0.3f, 0f), 0.125f * vol, 0.018f, 0f, 360f, 18, 8, ribCol, ribCol, True3DMatType.Outfit);
                    Vector3[] tail = [bunP + new Vector3(side * 0.06f, -0.05f, -0.05f), bunP + new Vector3(side * 0.18f, -0.26f, -0.14f), bunP + new Vector3(side * 0.24f, -0.52f, -0.10f)];
                    acc.AddSculptedRibbon(tail, [0.032f, 0.038f, 0.016f], [0.008f, 0.008f, 0.005f], Vector3.UnitZ, ribCol, ribCol, 0.5f, True3DMatType.Outfit, True3DBoneGroup.HairPhysics, 1.25f * physMul);
                }
            }
        }
        else if (kind == True3DHairBackKind.XianxiaTopknot)
        {
            var topP = hc + new Vector3(0f, 0.47f, -0.06f);
            acc.AddEllipsoid(topP, new Vector3(0.115f, 0.125f, 0.115f) * vol, Quaternion.Identity, rootCol, True3DMatType.Hair);
            // Floating long Xianxia back locks beneath the topknot
            for (int sub = -2; sub <= 2; sub++)
            {
                Vector3[] pts =
                [
                    hc + new Vector3(sub * 0.09f, 0.18f, -0.36f),
                    hc + new Vector3(sub * 0.12f, -0.20f, -0.40f),
                    hc + new Vector3(sub * 0.15f, -0.78f * lenMul, -0.36f)
                ];
                acc.AddSculptedRibbon(pts, [0.085f, 0.075f, 0.022f], [0.036f, 0.032f, 0.010f], -Vector3.UnitZ, rootCol, tipCol, gradStart, True3DMatType.Hair, True3DBoneGroup.HairPhysics, 0.95f * physMul);
            }
        }
    }

    /// <summary>
    /// Builds a thick, double-walled, gap-free sculpted 3D anime back hair drape wrapping the rear hemisphere
    /// with longitudinal sculpted strand flutes and scalloped layered anime hair tips (zero gaps between locks!).
    /// </summary>
    private static void BuildContinuousBackHairDrape(
        True3DMeshAccumulator acc, Vector3 hc, True3DHairBackKind kind,
        float vol, float baseLen, float curl, Vector3 rootCol, Vector3 tipCol, float gradStart, float swayMul)
    {
        const int rings = 14;
        const int segs = 36;
        float arcHalf = 1.92f; // Sweeps seamlessly from behind left temple around back to right temple!
        float baseRad = 0.396f + 0.030f * vol;
        bool tuckIn = kind is True3DHairBackKind.BobCut or True3DHairBackKind.ShortCrop;

        int outerVStart = acc.Vertices.Count;
        int outerIStart = acc.Indices.Count;
        for (int iy = 0; iy <= rings; iy++)
        {
            float t = iy / (float)rings;
            float grad = Math.Clamp((t - gradStart) / MathF.Max(0.1f, 1f - gradStart), 0f, 1f);
            var col = Vector3.Lerp(rootCol, tipCol, grad);
            float ao = 0.86f + 0.14f * MathF.Sin(t * MathF.PI * 0.7f + 0.35f);
            var meta = new Vector4(True3DMatType.Hair, True3DBoneGroup.HairPhysics, t * swayMul, 0.35f);

            for (int ix = 0; ix <= segs; ix++)
            {
                float u = ix / (float)segs;
                float theta = MathF.PI - arcHalf + u * (2f * arcHalf); // Increasing theta -> outward CCW!
                float st = MathF.Sin(theta), ct = MathF.Cos(theta);

                // Sculpted scalloped anime tip contour + subtle longitudinal strand flutes
                float scallop = 0.86f + 0.14f * MathF.Cos((u - 0.5f) * MathF.PI * 2f) - 0.10f * MathF.Abs(MathF.Sin(u * MathF.PI * 8f));
                float strandLen = baseLen * scallop;
                float flute = MathF.Sin(u * MathF.PI * 16f) * 0.014f * MathF.Sin(t * MathF.PI * 0.85f);

                // Smooth crown-to-drape curve (t=0 tucked into crown, t=0.2 full volume, t=1 graceful flare/tuck)
                float topEase = MathF.Min(1f, t * 3.8f);
                topEase = topEase * topEase * (3f - 2f * topEase);
                float flare = (tuckIn ? (0.045f * MathF.Sin(t * MathF.PI) - 0.032f * t * t) : (0.055f + curl * 0.055f) * t);
                float r = (0.31f + (baseRad - 0.31f) * topEase) + flare + flute;
                float y = 0.28f - t * (strandLen + 0.10f);

                // Slightly narrow side edges so they blend softly behind ears/side locks
                float sideMask = MathF.Sin(u * MathF.PI);
                r -= (1f - sideMask) * 0.025f * t;

                var pos = hc + new Vector3(st * r, y, ct * (r + 0.015f));
                acc.AddVertex(pos, Vector3.UnitZ, new Vector2(u, t), new Vector4(col, ao), meta);
            }
        }

        int stride = segs + 1;
        for (int iy = 0; iy < rings; iy++)
            for (int ix = 0; ix < segs; ix++)
            {
                int a = outerVStart + iy * stride + ix;
                acc.AddQuad(a, a + stride, a + stride + 1, a + 1);
            }
        acc.RecomputeSmoothNormals(outerVStart, acc.Vertices.Count - outerVStart, outerIStart, acc.Indices.Count - outerIStart);

        // Inner shadowed hair wall (so hair volume looks thick & solid from under/45° angles!)
        int innerVStart = acc.Vertices.Count;
        int innerIStart = acc.Indices.Count;
        for (int iy = 0; iy <= rings; iy++)
        {
            float t = iy / (float)rings;
            float thick = 0.046f * (1f - t * 0.78f);
            float grad = Math.Clamp((t - gradStart) / MathF.Max(0.1f, 1f - gradStart), 0f, 1f);
            var col = Vector3.Lerp(rootCol, tipCol, grad) * 0.74f;
            var meta = new Vector4(True3DMatType.Hair, True3DBoneGroup.HairPhysics, t * swayMul, 0.35f);
            for (int ix = 0; ix <= segs; ix++)
            {
                var outerV = acc.Vertices[outerVStart + iy * stride + ix];
                var radial = new Vector3(outerV.Pos.X - hc.X, 0f, outerV.Pos.Z - hc.Z);
                float len = radial.Length();
                var inset = len > 1e-4f ? (radial / len) * thick : Vector3.Zero;
                acc.AddVertex(outerV.Pos - inset, -outerV.Normal, outerV.UV, new Vector4(col, 0.68f), meta);
            }
        }
        for (int iy = 0; iy < rings; iy++)
            for (int ix = 0; ix < segs; ix++)
            {
                int a = innerVStart + iy * stride + ix;
                acc.AddQuad(a, a + 1, a + stride + 1, a + stride);
            }
        acc.RecomputeSmoothNormals(innerVStart, acc.Vertices.Count - innerVStart, innerIStart, acc.Indices.Count - innerIStart);
    }

    private static void BuildAhoge(True3DMeshAccumulator acc, Vector3 hc, True3DAhogeKind kind, float vol, Vector3 rootCol, Vector3 tipCol, float physMul)
    {
        Vector3 root = hc + new Vector3(0f, 0.42f + 0.02f * vol, 0.03f);
        if (kind == True3DAhogeKind.TwinSprigs)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3[] pts = [root, root + new Vector3(side * 0.08f, 0.14f, 0.02f), root + new Vector3(side * 0.18f, 0.19f, -0.02f)];
                acc.AddSculptedRibbon(pts, [0.028f, 0.022f, 0.004f], [0.018f, 0.014f, 0.004f], Vector3.UnitZ, rootCol, tipCol, 0.5f, True3DMatType.Hair, True3DBoneGroup.AhogePhysics, 1.0f * physMul);
            }
            return;
        }

        Vector3[] curve = kind switch
        {
            True3DAhogeKind.HeartLoop => [root, root + new Vector3(0.11f, 0.16f, 0.01f), root + new Vector3(0f, 0.24f, 0.01f), root + new Vector3(-0.11f, 0.16f, 0.01f), root + new Vector3(0f, 0.04f, 0.02f)],
            True3DAhogeKind.LightningBolt => [root, root + new Vector3(0.06f, 0.11f, 0.02f), root + new Vector3(-0.04f, 0.16f, 0.02f), root + new Vector3(0.09f, 0.25f, 0.02f)],
            _ => [root, root + new Vector3(0.05f, 0.15f, 0.02f), root + new Vector3(0.14f, 0.21f, 0f), root + new Vector3(0.20f, 0.15f, -0.02f)]
        };
        var hw = new float[curve.Length];
        var th = new float[curve.Length];
        for (int i = 0; i < curve.Length; i++)
        {
            float t = i / (float)(curve.Length - 1);
            hw[i] = 0.030f * (1f - t * 0.78f);
            th[i] = 0.018f * (1f - t * 0.75f);
        }
        acc.AddSculptedRibbon(curve, hw, th, Vector3.UnitZ, rootCol, tipCol, 0.45f, True3DMatType.Hair, True3DBoneGroup.AhogePhysics, 1.0f * physMul);
    }

    private static void BuildOutfit3D(True3DMeshAccumulator acc, AvatarRecipe recipe, True3DAvatarConfig cfg)
    {
        var mainCol = True3DMeshAccumulator.HexToLinear(recipe.OutfitHex, new Vector3(0.11f, 0.15f, 0.24f));
        var trimCol = True3DMeshAccumulator.HexToLinear(recipe.OutfitTrimHex, new Vector3(0.88f, 0.68f, 0.20f));
        var whiteCol = new Vector3(0.95f, 0.96f, 0.98f);
        float matOutfit = True3DMatType.Outfit;
        float matMetal = True3DMatType.MetalTrim;

        // 1. Sculpted 3D Torso Garment Shell over shoulders/upper bust (natural anime shoulder-to-rib taper, never a cylinder!)
        int rings = 20, segs = 44;
        int vStart = acc.Vertices.Count, iStart = acc.Indices.Count;
        bool offShoulder = cfg.Outfit3D == True3DOutfitKind.OffShoulderSweater;
        float topY = offShoulder ? -0.44f : -0.25f;

        for (int iy = 0; iy <= rings; iy++)
        {
            float t = iy / (float)rings;
            float y = topY - t * (0.78f + topY);
            float ease = MathF.Min(1f, t * 2.55f);
            ease = ease * ease * (3f - 2f * ease);
            // Graceful anime shoulder peak at t~0.42 then slimming gently along ribs toward bust base!
            float waistTaper = 1f - Math.Clamp((t - 0.42f) / 0.58f, 0f, 1f) * 0.24f;
            float cap = Math.Clamp((t - 0.87f) / 0.13f, 0f, 1f);
            float rx = (offShoulder ? 0.45f : (0.140f + ease * 0.340f)) * waistTaper * (1f - cap * 0.85f);
            float rz = (offShoulder ? 0.23f : (0.136f + ease * 0.106f)) * (1f - Math.Clamp((t - 0.45f) / 0.55f, 0f, 1f) * 0.12f) * (1f - cap * 0.85f);

            for (int ix = 0; ix <= segs; ix++)
            {
                float u = ix / (float)segs;
                float theta = (u - 0.5f) * MathF.PI * 2f;
                float st = MathF.Sin(theta), ct = MathF.Cos(theta);

                // V-neck collar opening for blazers / sailor / kimono / xianxia
                float vNeckDrop = 0f;
                if (!offShoulder && cfg.Outfit3D is True3DOutfitKind.SailorUniform or True3DOutfitKind.BlazerAndTie or True3DOutfitKind.XianxiaWideSleeve or True3DOutfitKind.SamuraiKimono or True3DOutfitKind.ShrineMiko)
                {
                    if (t < 0.35f && ct > 0.3f)
                        vNeckDrop = (1f - t / 0.35f) * MathF.Max(0f, ct - 0.3f) * 0.14f;
                }

                var col = mainCol;
                if (cfg.Outfit3D == True3DOutfitKind.MageCape && t < 0.22f && MathF.Abs(st) < 0.28f && ct > 0.5f)
                    col = whiteCol;

                acc.AddVertex(new Vector3(st * rx, y - vNeckDrop, ct * rz), Vector3.UnitZ, new Vector2(u, t), new Vector4(col, 0.96f), new Vector4(matOutfit, 0f, 0f, 0.4f));
            }
        }
        int stride = segs + 1;
        for (int iy = 0; iy < rings; iy++)
            for (int ix = 0; ix < segs; ix++)
            {
                int a = vStart + iy * stride + ix;
                acc.AddQuad(a, a + stride, a + stride + 1, a + 1);
            }
        acc.RecomputeSmoothNormals(vStart, acc.Vertices.Count - vStart, iStart, acc.Indices.Count - iStart);

        // 2. Signature 3D Outfit Details (collars, clasps, pauldrons, bow ties, gold trims!)
        switch (cfg.Outfit3D)
        {
            case True3DOutfitKind.JujutsuHighCollar or True3DOutfitKind.MinimalTurtleneck or True3DOutfitKind.CyberPilotSuit:
                // Sculpted high standing anime collar + metallic button
                acc.AddTorusArc(new Vector3(0, -0.22f, -0.005f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                    0.155f, 0.042f, 0f, 360f, 28, 10, mainCol, mainCol, matOutfit);
                acc.AddEllipsoid(new Vector3(0.045f, -0.23f, 0.185f), new Vector3(0.022f, 0.022f, 0.014f), Quaternion.Identity, trimCol, matMetal);
                break;

            case True3DOutfitKind.MageCape:
                // White/gold stand collar + front gold trim lapels + royal brooch (Frieren vibe!)
                acc.AddTorusArc(new Vector3(0, -0.25f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                    0.160f, 0.036f, 0f, 360f, 28, 10, whiteCol, whiteCol, matOutfit);
                acc.AddTorusArc(new Vector3(0, -0.29f, 0.01f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                    0.185f, 0.018f, 0f, 360f, 28, 8, trimCol, trimCol, matMetal);
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3[] lapel = [new(side * 0.07f, -0.32f, 0.19f), new(side * 0.10f, -0.54f, 0.25f), new(side * 0.12f, -0.74f, 0.23f)];
                    acc.AddSculptedRibbon(lapel, [0.026f, 0.026f, 0.022f], [0.012f, 0.012f, 0.010f], Vector3.UnitZ, trimCol, trimCol, 0.5f, matMetal, 0f);
                }
                acc.AddEllipsoid(new Vector3(0f, -0.33f, 0.205f), new Vector3(0.032f, 0.032f, 0.018f), Quaternion.Identity, new Vector3(0.85f, 0.16f, 0.22f), matMetal);
                break;

            case True3DOutfitKind.SailorUniform or True3DOutfitKind.BlazerAndTie or True3DOutfitKind.IdolStageDress:
                // 3D Bow / Tie + Collar Trim
                acc.AddEllipsoid(new Vector3(0f, -0.44f, 0.24f), new Vector3(0.048f, 0.042f, 0.032f), Quaternion.Identity, trimCol, matOutfit);
                for (int side = -1; side <= 1; side += 2)
                {
                    acc.AddEllipsoid(new Vector3(side * 0.085f, -0.44f, 0.235f), new Vector3(0.075f, 0.042f, 0.024f),
                        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * -0.22f), trimCol, matOutfit);
                    Vector3[] rib = [new(side * 0.025f, -0.46f, 0.24f), new(side * 0.055f, -0.62f, 0.25f)];
                    acc.AddSculptedRibbon(rib, [0.024f, 0.032f], [0.010f, 0.008f], Vector3.UnitZ, trimCol, trimCol, 0.5f, matOutfit, 0f);
                }
                break;

            case True3DOutfitKind.BattlePauldrons:
                // Sculpted 3D Metallic Shoulder Pauldrons!
                for (int side = -1; side <= 1; side += 2)
                {
                    var pRot = Quaternion.CreateFromYawPitchRoll(0f, 0f, side * -0.42f);
                    acc.AddEllipsoid(new Vector3(side * 0.44f, -0.44f, 0.01f), new Vector3(0.165f, 0.115f, 0.21f), pRot, mainCol, matMetal);
                    acc.AddTorusArc(new Vector3(side * 0.47f, -0.49f, 0.01f), Quaternion.CreateFromYawPitchRoll(0f, MathF.PI / 2f, side * -0.42f),
                        0.155f, 0.016f, 0f, 360f, 22, 8, trimCol, trimCol, matMetal);
                }
                break;

            case True3DOutfitKind.XianxiaWideSleeve or True3DOutfitKind.SamuraiKimono or True3DOutfitKind.ShrineMiko:
                // Crossed 3D lapel collar ribbons + jade/gold pendant
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3[] collar = [new(side * 0.16f, -0.28f, 0.12f), new(side * 0.04f, -0.46f, 0.24f), new(-side * 0.09f, -0.66f, 0.24f)];
                    acc.AddSculptedRibbon(collar, [0.040f, 0.044f, 0.038f], [0.016f, 0.016f, 0.014f], Vector3.UnitZ, trimCol, trimCol, 0.5f, matOutfit, 0f);
                }
                break;

            case True3DOutfitKind.TechHoodie or True3DOutfitKind.SurveyCloak:
                // Chunky sculpted 3D hood collar wrap around neck
                acc.AddTorusArc(new Vector3(0, -0.32f, -0.02f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f + 0.22f),
                    0.235f, 0.068f, 0f, 360f, 28, 12, mainCol, trimCol, matOutfit);
                break;
        }
    }

    private static void BuildEyewear3D(True3DMeshAccumulator acc, Vector3 hc, AvatarRecipe recipe, True3DAvatarConfig cfg)
    {
        if (cfg.Eyewear3D == True3DEyewearKind.None) return;
        var frameCol = True3DMeshAccumulator.HexToLinear(recipe.EyewearHex, new Vector3(0.14f, 0.17f, 0.24f));
        if (cfg.Eyewear3D == True3DEyewearKind.GoldRoundGlasses) frameCol = new Vector3(0.92f, 0.74f, 0.24f);

        if (cfg.Eyewear3D == True3DEyewearKind.DarkBlindfold)
        {
            acc.AddTorusArc(hc + new Vector3(0, 0.035f, 0.01f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                0.355f, 0.072f, 0f, 360f, 36, 12, new Vector3(0.08f, 0.09f, 0.13f), new Vector3(0.12f, 0.13f, 0.18f), True3DMatType.Outfit);
            return;
        }

        if (cfg.Eyewear3D == True3DEyewearKind.TacticalVisor)
        {
            acc.AddTorusArc(hc + new Vector3(0, 0.035f, 0.03f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                0.365f, 0.056f, 25f, 130f, 24, 10, new Vector3(0.12f, 0.82f, 0.98f), new Vector3(0.55f, 0.42f, 0.98f), True3DMatType.TranslucentGlass);
            return;
        }

        // Round / Black-Rim / Shades / Monocle 3D frames + translucent lenses!
        int startSide = cfg.Eyewear3D == True3DEyewearKind.Monocle ? 1 : -1;
        var lensCol = cfg.Eyewear3D == True3DEyewearKind.GradientShades ? new Vector3(0.15f, 0.18f, 0.32f) : new Vector3(0.85f, 0.94f, 1.0f);
        for (int side = startSide; side <= 1; side += 2)
        {
            var c = hc + new Vector3(side * 0.125f, 0.015f, 0.355f);
            var rot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, side * -0.18f);
            acc.AddTorusArc(c, rot, 0.088f, 0.010f, 0f, 360f, 22, 8, frameCol, frameCol, True3DMatType.MetalTrim);
            acc.AddEllipsoid(c, new Vector3(0.082f, 0.078f, 0.008f), rot, lensCol, True3DMatType.TranslucentGlass, latSegs: 8, lonSegs: 14);
        }
        if (startSide == -1)
        {
            acc.AddEllipsoid(hc + new Vector3(0f, 0.02f, 0.368f), new Vector3(0.048f, 0.009f, 0.009f), Quaternion.Identity, frameCol, True3DMatType.MetalTrim);
        }
    }

    private static void BuildHeadgear3D(True3DMeshAccumulator acc, Vector3 hc, AvatarRecipe recipe, True3DAvatarConfig cfg)
    {
        if (cfg.Headgear3D == True3DHeadgearKind.None) return;
        var col1 = True3DMeshAccumulator.HexToLinear(recipe.HeadgearHex, new Vector3(0.18f, 0.22f, 0.32f));
        var col2 = True3DMeshAccumulator.HexToLinear(recipe.HeadgearTrimHex, new Vector3(0.95f, 0.78f, 0.18f));

        switch (cfg.Headgear3D)
        {
            case True3DHeadgearKind.DemonHorns or True3DHeadgearKind.ZeroTwoRedHorns:
                var hCol = cfg.Headgear3D == True3DHeadgearKind.ZeroTwoRedHorns ? new Vector3(0.86f, 0.14f, 0.22f) : col1;
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3[] horn =
                    [
                        hc + new Vector3(side * 0.17f, 0.34f, 0.12f),
                        hc + new Vector3(side * 0.24f, 0.46f, 0.15f),
                        hc + new Vector3(side * 0.22f, 0.57f, 0.10f)
                    ];
                    acc.AddSculptedRibbon(horn, [0.042f, 0.026f, 0.004f], [0.038f, 0.024f, 0.004f], Vector3.UnitZ, hCol, col2, 0.7f, True3DMatType.MetalTrim, 0f);
                }
                break;

            case True3DHeadgearKind.AnyaGoldCones:
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3[] cone =
                    [
                        hc + new Vector3(side * 0.22f, 0.33f, 0.03f),
                        hc + new Vector3(side * 0.31f, 0.44f, 0.04f),
                        hc + new Vector3(side * 0.36f, 0.51f, 0.04f)
                    ];
                    acc.AddSculptedRibbon(cone, [0.068f, 0.042f, 0.006f], [0.068f, 0.042f, 0.006f], Vector3.UnitZ, new Vector3(0.10f, 0.12f, 0.18f), new Vector3(0.12f, 0.14f, 0.20f), 0.5f, True3DMatType.Outfit, 0f);
                    acc.AddTorusArc(cone[0] + new Vector3(side * 0.02f, 0.02f, 0), Quaternion.CreateFromYawPitchRoll(0f, MathF.PI / 2f, side * -0.65f), 0.068f, 0.012f, 0f, 360f, 18, 8, col2, col2, True3DMatType.MetalTrim);
                }
                break;

            case True3DHeadgearKind.RoyalCrown or True3DHeadgearKind.GuofengJadeCrown:
                var crownP = hc + new Vector3(0f, 0.47f, 0.02f);
                var cCol = cfg.Headgear3D == True3DHeadgearKind.GuofengJadeCrown ? new Vector3(0.92f, 0.96f, 0.98f) : col2;
                acc.AddTorusArc(crownP, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f), 0.14f, 0.022f, 0f, 360f, 24, 8, cCol, cCol, True3DMatType.MetalTrim);
                for (int k = 0; k < 5; k++)
                {
                    float a = (k / 5f) * MathF.PI * 2f;
                    var spk = crownP + new Vector3(MathF.Sin(a) * 0.135f, 0.06f, MathF.Cos(a) * 0.135f);
                    acc.AddEllipsoid(spk, new Vector3(0.022f, 0.055f, 0.022f), Quaternion.Identity, cCol, True3DMatType.MetalTrim);
                }
                break;

            case True3DHeadgearKind.CyberHeadphones:
                acc.AddTorusArc(hc + new Vector3(0f, 0.05f, 0.0f), Quaternion.Identity, 0.42f, 0.024f, 10f, 160f, 24, 8, col1, col1, True3DMatType.MetalTrim);
                for (int side = -1; side <= 1; side += 2)
                {
                    var cup = hc + new Vector3(side * 0.40f, 0.01f, 0.0f);
                    acc.AddEllipsoid(cup, new Vector3(0.055f, 0.105f, 0.095f), Quaternion.Identity, col1, True3DMatType.MetalTrim);
                    acc.AddTorusArc(cup + new Vector3(side * 0.042f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f),
                        0.072f, 0.012f, 0f, 360f, 18, 8, col2, col2, True3DMatType.ArtifactEnergy, 0f, 0f, 0.1f);
                }
                break;

            case True3DHeadgearKind.WhiteTopHat or True3DHeadgearKind.StrawHat:
                var hatCol = cfg.Headgear3D == True3DHeadgearKind.StrawHat ? new Vector3(0.92f, 0.78f, 0.36f) : new Vector3(0.96f, 0.97f, 0.99f);
                var brimP = hc + new Vector3(0f, 0.39f, -0.02f);
                acc.AddEllipsoid(brimP, new Vector3(0.56f, 0.032f, 0.56f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.14f), hatCol, True3DMatType.Outfit);
                acc.AddEllipsoid(brimP + new Vector3(0f, 0.14f, -0.02f), new Vector3(0.32f, 0.18f, 0.32f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.14f), hatCol, True3DMatType.Outfit);
                acc.AddTorusArc(brimP + new Vector3(0f, 0.04f, -0.01f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f - 0.14f), 0.33f, 0.028f, 0f, 360f, 28, 8, col2, col2, True3DMatType.Outfit);
                break;

            default:
                // Star clips / bow ribbon on upper side
                var bowP = hc + new Vector3(0.24f, 0.34f, 0.16f);
                acc.AddEllipsoid(bowP, new Vector3(0.068f, 0.042f, 0.028f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.35f), col2, True3DMatType.MetalTrim);
                break;
        }
    }

    private static void BuildEarrings3D(True3DMeshAccumulator acc, Vector3 hc, AvatarRecipe recipe, True3DAvatarConfig cfg)
    {
        if (cfg.EarAcc3D == True3DEarAccessoryKind.None) return;
        var col = True3DMeshAccumulator.HexToLinear(recipe.EarAccHex, new Vector3(0.92f, 0.22f, 0.28f));
        for (int side = -1; side <= 1; side += 2)
        {
            var earBot = hc + new Vector3(side * 0.355f, -0.135f, -0.02f);
            if (cfg.EarAcc3D == True3DEarAccessoryKind.GoldRings)
                acc.AddTorusArc(earBot, Quaternion.Identity, 0.032f, 0.007f, 0f, 360f, 14, 6, col, col, True3DMatType.MetalTrim);
            else
                acc.AddEllipsoid(earBot - new Vector3(0, 0.025f, 0), new Vector3(0.022f, 0.046f, 0.022f), Quaternion.Identity, col, True3DMatType.MetalTrim);
        }
    }

    private static void AddSmoothBezierHairLock(
        True3DMeshAccumulator acc,
        Vector3 c0, Vector3 c1, Vector3 c2, Vector3 c3,
        int rings, float rootW, float tipW, float rootTh, float tipTh,
        Vector3 hintNormal, Vector3 rootCol, Vector3 tipCol, float gradStart,
        float boneGroup, float swayScale)
    {
        var pts = new Vector3[rings];
        var hws = new float[rings];
        var ths = new float[rings];
        for (int k = 0; k < rings; k++)
        {
            float t = k / (float)(rings - 1);
            float omt = 1f - t;
            pts[k] = omt * omt * omt * c0 + 3f * omt * omt * t * c1 + 3f * omt * t * t * c2 + t * t * t * c3;
            float taper = MathF.Pow(t, 1.45f);
            float midPlump = 1f + 0.10f * MathF.Sin(t * MathF.PI);
            hws[k] = (rootW * (1f - taper) + tipW * taper) * midPlump;
            ths[k] = (rootTh * (1f - taper) + tipTh * taper) * midPlump;
        }
        acc.AddSculptedRibbon(pts, hws, ths, hintNormal, rootCol, tipCol, gradStart, True3DMatType.Hair, boneGroup, swayScale);
    }
}
