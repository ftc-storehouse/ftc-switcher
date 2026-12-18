using System.Numerics;

namespace FtcSwitcher.True3D;

/// <summary>
/// Builds all 6 categories / 24+ true 3D quota energy artifacts positioned behind or flanking the 3D character.
/// Every emissive energy sub-mesh encodes normalized quota progression [0..1] in UV.y so the GPU HLSL shader
/// lights up exact wing tiers, floating swords, weapon spine energy cores, staff crystal mana levels,
/// fin-funnel thrusters, halo segments, orbiting orbs, and nine-tail flames directly from live AI quota %!
/// </summary>
internal static class True3DArtifactBuilder
{
    public static void BuildArtifact3D(True3DMeshAccumulator acc, True3DAvatarConfig cfg, Vector3? anchorOverride = null, float autoScale = 1.0f)
    {
        if (cfg.ArtifactKind == True3DArtifactKind.None) return;

        var c1 = True3DMeshAccumulator.HexToLinear(cfg.ArtifactPrimaryHex, new Vector3(0.22f, 0.74f, 0.97f));
        var c2 = True3DMeshAccumulator.HexToLinear(cfg.ArtifactSecondaryHex, new Vector3(0.51f, 0.55f, 0.97f));
        var frameCol = new Vector3(0.20f, 0.24f, 0.34f);
        var goldFrame = new Vector3(0.92f, 0.74f, 0.28f);

        float sc = (cfg.ArtifactScale / 100f) * autoScale;
        var baseAnchor = anchorOverride ?? new Vector3(0f, 0.05f, -0.50f);
        var anchor = baseAnchor + new Vector3(0f, cfg.ArtifactOffsetY * 0.008f, -cfg.ArtifactDepthZ * 0.008f);
        var tiltRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, cfg.ArtifactTiltDeg * (MathF.PI / 180f));

        switch (cfg.ArtifactKind)
        {
            case True3DArtifactKind.SeraphSixWings:
                BuildSeraphSixWings(acc, anchor, sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.PhoenixBlazeWings:
                BuildPhoenixWings(acc, anchor, sc, c1, c2);
                break;
            case True3DArtifactKind.AbyssDemonWings:
                BuildDemonWings(acc, anchor, sc, c1, c2, frameCol);
                break;
            case True3DArtifactKind.MechaEnergyWings:
                BuildMechaEnergyWings(acc, anchor, sc, c1, c2, frameCol);
                break;
            case True3DArtifactKind.CrystalButterflyWings:
                BuildButterflyWings(acc, anchor, sc, c1, c2, goldFrame);
                break;

            case True3DArtifactKind.CelestialSwordArray:
                BuildCelestialSwordArray(acc, anchor, tiltRot, sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.RuneGreatsword:
                BuildBackBladeWeapon(acc, anchor, sc, c1, c2, frameCol, isKatana: false);
                break;
            case True3DArtifactKind.EnergyKatana:
                BuildBackBladeWeapon(acc, anchor, sc, c1, c2, frameCol, isKatana: true);
                break;
            case True3DArtifactKind.ArcaneStarStaff:
                BuildArcaneStarStaff(acc, anchor, sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.BloodMoonScythe:
                BuildBloodMoonScythe(acc, anchor, sc, c1, c2, frameCol);
                break;
            case True3DArtifactKind.MechaFinFunnels:
                BuildMechaFinFunnels(acc, anchor, sc, c1, c2, frameCol);
                break;
            case True3DArtifactKind.DualLightsabersX:
                BuildDualLightsabers(acc, anchor, sc, c1, c2, frameCol);
                break;

            case True3DArtifactKind.ApexTwinTechHalo:
                BuildApexTwinHalo(acc, anchor + new Vector3(0, 0.20f, 0), tiltRot, sc, c1, c2, frameCol);
                break;
            case True3DArtifactKind.DunhuangRibbonHalo:
                BuildDunhuangHalo(acc, anchor + new Vector3(0, 0.20f, 0), tiltRot, sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.TaijiBaguaCompass:
                BuildTaijiBagua(acc, anchor + new Vector3(0, 0.16f, 0), tiltRot, sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.AstralMagicCircle:
                BuildAstralMagicCircle(acc, anchor + new Vector3(0, 0.16f, 0), tiltRot, sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.IceCrystalPrismHalo:
                BuildIceCrystalHalo(acc, anchor + new Vector3(0, 0.18f, 0), tiltRot, sc, c1, c2);
                break;
            case True3DArtifactKind.SakuraVortexHalo:
                BuildSakuraVortexHalo(acc, anchor + new Vector3(0, 0.18f, 0), tiltRot, sc, c1, c2);
                break;

            case True3DArtifactKind.ArmillaryGyroSpheres:
                BuildArmillarySpheres(acc, anchor + new Vector3(0, 0.16f, 0), sc, c1, c2, goldFrame);
                break;
            case True3DArtifactKind.TruthSeekerOrbs:
                BuildTruthSeekerOrbs(acc, anchor + new Vector3(0, 0.16f, 0), sc, c1, c2, frameCol);
                break;
            case True3DArtifactKind.BlackHoleAccretion:
                BuildBlackHoleAccretion(acc, anchor + new Vector3(0, 0.16f, 0), tiltRot, sc, c1, c2);
                break;

            case True3DArtifactKind.NineTailsFoxAura:
                BuildNineTails(acc, anchor + new Vector3(0, -0.34f, -0.06f), sc, c1, c2);
                break;
            case True3DArtifactKind.CyberCatHoloPet:
                BuildHoloCompanionPet(acc, anchor + new Vector3(0.62f * sc, 0.34f, 0.18f), sc, c1, c2, frameCol, isCat: true);
                break;
            case True3DArtifactKind.SpiritGhostHoloPet:
                BuildHoloCompanionPet(acc, anchor + new Vector3(0.62f * sc, 0.34f, 0.18f), sc, c1, c2, frameCol, isCat: false);
                break;
        }
    }

    // ==================== 1. WINGS FAMILY ====================

    private static void BuildSeraphSixWings(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        // 3 pairs of lush, sweeping, overlapping angelic feathered wings (bottom 0..33%, mid 33..66%, grand upper 66..100%!)
        (float yOff, float span, float lift, float ordA, float ordB, int feathers)[] tiers =
        [
            (-0.20f, 0.72f, -0.14f, 0.00f, 0.34f, 7),
            ( 0.02f, 0.96f,  0.18f, 0.33f, 0.67f, 8),
            ( 0.22f, 1.18f,  0.50f, 0.66f, 1.00f, 9)
        ];

        for (int side = -1; side <= 1; side += 2)
        {
            float bone = side < 0 ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight;
            foreach (var (yOff, span, lift, ordA, ordB, feathers) in tiers)
            {
                // Sculpted golden angelic wing arch
                Vector3 r0 = a + new Vector3(side * 0.14f * sc, yOff * sc, 0.02f * sc);
                Vector3 r1 = a + new Vector3(side * (span * 0.52f) * sc, (yOff + lift * 0.72f) * sc, -0.10f * sc);
                Vector3 r2 = a + new Vector3(side * span * sc, (yOff + lift) * sc, -0.22f * sc);
                acc.AddSculptedRibbon([r0, r1, r2], [0.032f * sc, 0.024f * sc, 0.008f * sc], [0.020f * sc, 0.015f * sc, 0.006f * sc],
                    Vector3.UnitZ, gold, gold, 0.5f, True3DMatType.ArtifactFrame, bone);

                // Broad, gracefully sweeping overlapping luminous pinions fanning into a majestic unified wing!
                for (int f = 0; f < feathers; f++)
                {
                    float u = f / (float)Math.Max(1, feathers - 1);
                    var fRoot = Vector3.Lerp(Vector3.Lerp(r0, r1, u), Vector3.Lerp(r1, r2, u), u);
                    float fLen = (0.34f + u * 0.34f) * sc;
                    float sweepOut = 0.52f + u * 0.38f;
                    float droop = -0.58f + u * 0.42f;
                    Vector3 fMid = fRoot + new Vector3(side * fLen * sweepOut * 0.55f, fLen * droop * 0.42f, -0.04f * sc);
                    Vector3 fTip = fRoot + new Vector3(side * fLen * sweepOut, fLen * droop, -0.10f * sc);
                    float fo0 = ordA + (ordB - ordA) * (u * 0.55f);
                    float fo1 = ordA + (ordB - ordA) * MathF.Min(1f, u * 0.72f + 0.28f);
                    // Smooth 6-point curved pinion feather (graceful angelic sweep, zero sharp elbows!)
                    Vector3[] pts = new Vector3[6];
                    float[] hws = new float[6];
                    float[] ths = new float[6];
                    for (int k = 0; k < 6; k++)
                    {
                        float tk = k / 5f;
                        float omt = 1f - tk;
                        pts[k] = omt * omt * fRoot + 2f * omt * tk * fMid + tk * tk * fTip;
                        float bell = MathF.Sin(tk * MathF.PI * 0.78f + 0.35f);
                        hws[k] = (0.078f * bell * (1f - tk * 0.45f) + 0.008f) * sc;
                        ths[k] = (0.017f * bell * (1f - tk * 0.55f) + 0.004f) * sc;
                    }
                    acc.AddSculptedRibbon(pts, hws, ths,
                        Vector3.UnitZ, c1, c2, 0.30f, True3DMatType.ArtifactEnergy, bone, 1f, fo0, fo1, solidFlag: 0.35f);
                }
            }
        }
    }

    private static void BuildPhoenixWings(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            float bone = side < 0 ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight;
            for (int f = 0; f < 9; f++)
            {
                float u = f / 8f;
                float ang = (-0.55f + u * 1.48f);
                float len = (0.58f + MathF.Sin(u * MathF.PI * 0.85f) * 0.58f) * sc;
                Vector3 p0 = a + new Vector3(side * 0.15f * sc, (-0.18f + u * 0.42f) * sc, 0f);
                Vector3 p1 = p0 + new Vector3(side * MathF.Cos(ang) * len * 0.48f, MathF.Sin(ang) * len * 0.48f + 0.08f * sc, -0.08f * sc);
                Vector3 p2 = p0 + new Vector3(side * MathF.Cos(ang) * len * 0.85f, MathF.Sin(ang) * len * 0.92f + 0.14f * sc, -0.16f * sc);
                Vector3 p3 = p0 + new Vector3(side * MathF.Cos(ang) * len, MathF.Sin(ang) * len + 0.24f * sc, -0.12f * sc);
                acc.AddSculptedRibbon([p0, p1, p2, p3], [0.055f * sc, 0.072f * sc, 0.042f * sc, 0.006f * sc], [0.018f * sc, 0.020f * sc, 0.012f * sc, 0.004f * sc],
                    Vector3.UnitZ, c1, c2, 0.3f, True3DMatType.ArtifactEnergy, bone, 1f, u * 0.72f, MathF.Min(1f, u * 0.72f + 0.28f), solidFlag: 0.3f);
            }
        }
    }

    private static void BuildDemonWings(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 darkBone)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            float bone = side < 0 ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight;
            // Sculpted dark armored bat-wing spine & claws
            Vector3 p0 = a + new Vector3(side * 0.16f * sc, 0.02f, 0f);
            Vector3 p1 = a + new Vector3(side * 0.56f * sc, 0.48f * sc, -0.12f * sc);
            Vector3 p2 = a + new Vector3(side * 1.06f * sc, 0.34f * sc, -0.24f * sc);
            acc.AddSculptedRibbon([p0, p1, p2], [0.036f * sc, 0.030f * sc, 0.008f * sc], [0.030f * sc, 0.024f * sc, 0.008f * sc],
                Vector3.UnitZ, darkBone, darkBone, 0.5f, True3DMatType.ArtifactFrame, bone);

            // 5 glowing membrane ribs stretching downwards — quota lights ribs 1..5!
            for (int r = 0; r < 5; r++)
            {
                float u = r / 4f;
                var top = Vector3.Lerp(p1, p2, u);
                var bot = a + new Vector3(side * (0.34f + u * 0.66f) * sc, (-0.42f + u * 0.34f) * sc, (-0.08f - u * 0.12f) * sc);
                var mid = (top + bot) * 0.5f + new Vector3(0, 0.04f * sc, 0.04f * sc);
                acc.AddSculptedRibbon([top, mid, bot], [0.085f * sc, 0.095f * sc, 0.018f * sc], [0.012f * sc, 0.010f * sc, 0.006f * sc],
                    Vector3.UnitZ, c1, c2, 0.35f, True3DMatType.ArtifactEnergy, bone, 1f, u * 0.78f, MathF.Min(1f, u * 0.78f + 0.22f), solidFlag: 0.1f);
            }
        }
    }

    private static void BuildMechaEnergyWings(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 armor)
    {
        // Gundam Freedom / Destiny style multi-binder mechanical wings with glowing energy blades!
        for (int side = -1; side <= 1; side += 2)
        {
            float bone = side < 0 ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight;
            for (int b = 0; b < 4; b++)
            {
                float u = b / 3f;
                float ang = (-0.38f + u * 1.15f);
                Vector3 root = a + new Vector3(side * 0.18f * sc, (-0.06f + u * 0.18f) * sc, -0.02f * sc);
                Vector3 armorEnd = root + new Vector3(side * MathF.Cos(ang) * 0.44f * sc, MathF.Sin(ang) * 0.44f * sc, -0.10f * sc);
                Vector3 beamEnd = root + new Vector3(side * MathF.Cos(ang) * 1.16f * sc, MathF.Sin(ang) * 1.16f * sc, -0.22f * sc);

                // Mechanical armored wing binder
                acc.AddSculptedRibbon([root, armorEnd], [0.048f * sc, 0.036f * sc], [0.028f * sc, 0.020f * sc],
                    Vector3.UnitZ, armor, armor * 1.3f, 0.5f, True3DMatType.ArtifactFrame, bone, profileSegs: 4);
                // Extending HDR energy light-wing blade (quota fills smoothly from binder to wingtip!)
                acc.AddSculptedRibbon([armorEnd, (armorEnd + beamEnd) * 0.5f, beamEnd], [0.072f * sc, 0.088f * sc, 0.008f * sc], [0.010f * sc, 0.012f * sc, 0.004f * sc],
                    Vector3.UnitZ, c1, c2, 0.25f, True3DMatType.ArtifactEnergy, bone, 1f, 0.02f, 1.0f, solidFlag: 0.2f, profileSegs: 4);
            }
        }
    }

    private static void BuildButterflyWings(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            float bone = side < 0 ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight;
            // Upper grand crystal wing lobe + lower delicate lobe
            var upCenter = a + new Vector3(side * 0.56f * sc, 0.28f * sc, -0.10f * sc);
            var upRot = Quaternion.CreateFromYawPitchRoll(side * -0.24f, 0.08f, side * 0.38f);
            acc.AddEllipsoid(upCenter, new Vector3(0.46f, 0.30f, 0.018f) * sc, upRot, c1, True3DMatType.ArtifactEnergy, bone, 0.5f, 0.1f, 12, 18, 1f, 0.25f, 1.0f);
            acc.AddTorusArc(upCenter, upRot, 0.36f * sc, 0.014f * sc, 0f, 360f, 22, 6, gold, gold, True3DMatType.ArtifactFrame, bone);

            var lowCenter = a + new Vector3(side * 0.44f * sc, -0.20f * sc, -0.08f * sc);
            var lowRot = Quaternion.CreateFromYawPitchRoll(side * -0.20f, 0.08f, side * -0.42f);
            acc.AddEllipsoid(lowCenter, new Vector3(0.32f, 0.22f, 0.016f) * sc, lowRot, c2, True3DMatType.ArtifactEnergy, bone, 0.3f, 0.1f, 10, 16, 1f, 0.0f, 0.48f);
        }
    }

    // ==================== 2. WEAPONS & FLOATING SWORD ARRAYS ====================

    private static void BuildCelestialSwordArray(True3DMeshAccumulator acc, Vector3 a, Quaternion tilt, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        // 10 sculpted 3D immortal flying swords arrayed in an overhead fan + golden formation conduit ring!
        const int count = 10;
        float radius = 0.86f * sc;
        var ringCenter = a + Vector3.Transform(new Vector3(0, 0.14f * sc, 0), tilt);
        acc.AddTorusArc(ringCenter, tilt, radius * 0.64f, 0.012f * sc, 90f - 148f, 296f, 40, 8, gold, gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);

        for (int i = 0; i < count; i++)
        {
            float u = i / (float)(count - 1); // 0..1 left-to-right arc
            float deg = -148f + u * 296f;
            float rad = deg * (MathF.PI / 180f);
            var dir = new Vector3(MathF.Sin(rad), MathF.Cos(rad), 0f);
            var hiltP = a + Vector3.Transform(dir * (radius * 0.58f) + new Vector3(0, 0.14f * sc, 0), tilt);
            var guardP = a + Vector3.Transform(dir * (radius * 0.72f) + new Vector3(0, 0.14f * sc, 0), tilt);
            var tipP = a + Vector3.Transform(dir * (radius * 1.18f) + new Vector3(0, 0.14f * sc, 0), tilt);

            // Metallic hilt + crossguard
            acc.AddSculptedRibbon([hiltP, guardP], [0.016f * sc, 0.018f * sc], [0.016f * sc, 0.018f * sc], Vector3.UnitZ, gold, gold, 0.5f, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat, 1f, u, u);
            acc.AddEllipsoid(guardP, new Vector3(0.055f, 0.020f, 0.022f) * sc, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -rad), gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat, u);
            // Glowing flying sword blade (each sword's UV.y = (i+0.5)/count -> discrete sword ignition as quota increases!)
            float swordOrder = (i + 0.5f) / count;
            acc.AddSculptedRibbon([guardP, (guardP + tipP) * 0.55f, tipP], [0.036f * sc, 0.030f * sc, 0.004f * sc], [0.010f * sc, 0.009f * sc, 0.003f * sc],
                Vector3.UnitZ, c1, c2, 0.3f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, swordOrder, swordOrder, solidFlag: 0.9f, profileSegs: 4);
        }
    }

    private static void BuildBackBladeWeapon(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 steel, bool isKatana)
    {
        // Slung diagonally across the character's back: metallic frame + full-length HDR glowing energy core meter along the blade spine (0% hilt -> 100% tip!)
        var hilt = a + new Vector3(-0.72f * sc, -0.64f * sc, 0.02f * sc);
        var guard = a + new Vector3(-0.46f * sc, -0.38f * sc, 0.00f);
        var mid = a + new Vector3(0.24f * sc, 0.32f * sc, -0.02f * sc);
        var tip = a + new Vector3(0.88f * sc, 0.96f * sc, -0.04f * sc);
        if (isKatana) mid += new Vector3(-0.04f * sc, 0.05f * sc, 0f); // Subtle katana curvature!

        // Handle + Guard
        acc.AddSculptedRibbon([hilt, guard], [0.032f * sc, 0.034f * sc], [0.026f * sc, 0.028f * sc], Vector3.UnitZ, steel, steel, 0.5f, True3DMatType.ArtifactFrame, 0f);
        acc.AddEllipsoid(guard, new Vector3(isKatana ? 0.085f : 0.16f, 0.028f, 0.048f) * sc, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.78f), steel * 1.4f, True3DMatType.ArtifactFrame);

        // Outer metallic blade body
        float bw = (isKatana ? 0.054f : 0.115f) * sc;
        acc.AddSculptedRibbon([guard, mid, tip], [bw, bw * 0.90f, 0.006f * sc], [0.016f * sc, 0.014f * sc, 0.004f * sc],
            Vector3.UnitZ, steel, steel * 1.35f, 0.5f, True3DMatType.ArtifactFrame, 0f, profileSegs: 4);

        // Embedded glowing quota energy spine running 0.0 -> 1.0 along the entire blade (visible cleanly from front & back!)
        float ew = bw * 0.64f;
        acc.AddSculptedRibbon([guard + new Vector3(0, 0, -0.004f * sc), mid + new Vector3(0, 0, -0.004f * sc), tip + new Vector3(0, 0, -0.002f * sc)],
            [ew, ew * 0.88f, 0.008f * sc], [0.026f * sc, 0.024f * sc, 0.008f * sc],
            Vector3.UnitZ, c1, c2, 0.25f, True3DMatType.ArtifactEnergy, 0f, 1f, 0.0f, 1.0f, solidFlag: 0.98f, profileSegs: 4);
    }

    private static void BuildArcaneStarStaff(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        var bot = a + new Vector3(-0.62f * sc, -0.78f * sc, 0.02f);
        var top = a + new Vector3(0.54f * sc, 0.62f * sc, -0.02f);
        acc.AddSculptedRibbon([bot, top], [0.026f * sc, 0.028f * sc], [0.026f * sc, 0.028f * sc], Vector3.UnitZ, gold, gold * 1.15f, 0.5f, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);

        // Crescent golden cradle + glowing mana crystal sphere at staff head (fills bottom->top with quota %!)
        var orbC = top + new Vector3(0.08f * sc, 0.12f * sc, 0f);
        acc.AddTorusArc(orbC, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.6f), 0.20f * sc, 0.022f * sc, -55f, 250f, 24, 8, gold, gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);
        acc.AddEllipsoid(orbC, new Vector3(0.145f, 0.145f, 0.145f) * sc, Quaternion.Identity, c1, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0.5f, 0.9f, 16, 20, 1f, 1.0f, 0.0f);
        acc.AddTorusArc(orbC, Quaternion.CreateFromYawPitchRoll(0.4f, 0.7f, 0.3f), 0.27f * sc, 0.012f * sc, 0f, 360f, 28, 6, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.6f);
    }

    private static void BuildBloodMoonScythe(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 steel)
    {
        var bot = a + new Vector3(-0.66f * sc, -0.76f * sc, 0f);
        var top = a + new Vector3(0.52f * sc, 0.68f * sc, -0.02f);
        acc.AddSculptedRibbon([bot, top], [0.026f * sc, 0.028f * sc], [0.026f * sc, 0.028f * sc], Vector3.UnitZ, steel, steel, 0.5f, True3DMatType.ArtifactFrame, 0f);

        // Sweeping glowing crescent scythe blade curving over the character's head!
        Vector3[] blade =
        [
            top,
            top + new Vector3(-0.32f * sc, 0.16f * sc, 0.02f * sc),
            top + new Vector3(-0.74f * sc, 0.06f * sc, 0.04f * sc),
            top + new Vector3(-1.08f * sc, -0.26f * sc, 0.06f * sc)
        ];
        acc.AddSculptedRibbon(blade, [0.075f * sc, 0.095f * sc, 0.068f * sc, 0.008f * sc], [0.016f * sc, 0.016f * sc, 0.012f * sc, 0.004f * sc],
            Vector3.UnitZ, c1, c2, 0.2f, True3DMatType.ArtifactEnergy, 0f, 1f, 0.0f, 1.0f, solidFlag: 0.9f, profileSegs: 4);
    }

    private static void BuildMechaFinFunnels(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 armor)
    {
        // 6 floating Gundam Nu-style 3D Fin Funnels flanking left/right shoulders — quota ignites 1..6 funnels + plasma thrusters!
        for (int i = 0; i < 6; i++)
        {
            int side = i < 3 ? -1 : 1;
            int idx = i % 3;
            float ord = (i + 0.5f) / 6f;
            var pos = a + new Vector3(side * (0.62f + idx * 0.16f) * sc, (0.42f - idx * 0.26f) * sc, (0.04f - idx * 0.08f) * sc);
            var top = pos + new Vector3(side * 0.06f * sc, 0.22f * sc, 0f);
            var bot = pos + new Vector3(side * -0.04f * sc, -0.22f * sc, 0f);
            acc.AddSculptedRibbon([top, bot], [0.052f * sc, 0.044f * sc], [0.032f * sc, 0.028f * sc], Vector3.UnitZ, armor, armor * 1.25f, 0.5f, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat, 1f, ord, ord, profileSegs: 4);
            acc.AddSculptedRibbon([top + new Vector3(0, 0, 0.024f * sc), bot + new Vector3(0, 0, 0.024f * sc)], [0.022f * sc, 0.018f * sc], [0.016f * sc, 0.014f * sc],
                Vector3.UnitZ, c1, c2, 0.3f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, ord, ord, solidFlag: 0.95f, profileSegs: 4);
        }
    }

    private static void BuildDualLightsabers(True3DMeshAccumulator acc, Vector3 a, float sc, Vector3 c1, Vector3 c2, Vector3 steel)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            var hilt = a + new Vector3(side * -0.60f * sc, -0.58f * sc, 0.02f * sc);
            var emit = a + new Vector3(side * -0.36f * sc, -0.34f * sc, 0.01f * sc);
            var tip = a + new Vector3(side * 0.72f * sc, 0.74f * sc, -0.02f * sc);
            acc.AddSculptedRibbon([hilt, emit], [0.032f * sc, 0.034f * sc], [0.032f * sc, 0.034f * sc], Vector3.UnitZ, steel, steel, 0.5f, True3DMatType.ArtifactFrame, 0f);
            var bladeCol = side < 0 ? c1 : c2;
            acc.AddSculptedRibbon([emit, tip], [0.036f * sc, 0.022f * sc], [0.036f * sc, 0.022f * sc], Vector3.UnitZ, bladeCol, bladeCol, 0.5f, True3DMatType.ArtifactEnergy, 0f, 1f, 0.0f, 1.0f, solidFlag: 0.95f);
        }
    }

    // ==================== 3. UPGRADED 3D HALOS & MAGIC CIRCLES ====================

    private static void BuildApexTwinHalo(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2, Vector3 frame)
    {
        // Inner 264° segmented HDR quota ring + outer floating precision tick ring + 3 cardinal diamond crystals!
        acc.AddTorusArc(c, tilt, 0.74f * sc, 0.034f * sc, -132f + 90f, -264f, 48, 10, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.95f);
        acc.AddTorusArc(c, tilt, 0.88f * sc, 0.012f * sc, -138f + 90f, -276f, 48, 8, frame * 1.4f, frame * 1.4f, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);

        // 24 radial outer precision ticks + 3 cardinal floating crystals
        for (int i = 0; i < 24; i++)
        {
            float u = i / 23f;
            float deg = (132f - u * 264f) + 90f;
            float rad = deg * (MathF.PI / 180f);
            bool major = i % 6 == 0;
            var p0 = c + Vector3.Transform(new Vector3(MathF.Cos(rad) * 0.88f * sc, MathF.Sin(rad) * 0.88f * sc, 0f), tilt);
            var p1 = c + Vector3.Transform(new Vector3(MathF.Cos(rad) * (major ? 1.00f : 0.94f) * sc, MathF.Sin(rad) * (major ? 1.00f : 0.94f) * sc, 0f), tilt);
            acc.AddSculptedRibbon([p0, p1], [0.012f * sc, 0.008f * sc], [0.012f * sc, 0.008f * sc], Vector3.UnitZ, c1, c2, 0.5f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, u, u, 0.9f, 4);
        }
    }

    private static void BuildDunhuangHalo(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        // Golden sacred wheel + lotus flame petals + flowing 3D silk Feitian ribbons!
        acc.AddTorusArc(c, tilt, 0.72f * sc, 0.036f * sc, 0f, 360f, 48, 10, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.95f);
        acc.AddTorusArc(c, tilt, 0.84f * sc, 0.016f * sc, 0f, 360f, 48, 8, gold, gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);

        // Flowing S-curve Dunhuang ribbons wrapping gracefully behind shoulders!
        for (int side = -1; side <= 1; side += 2)
        {
            Vector3[] rib =
            [
                c + new Vector3(side * 0.16f * sc, -0.34f * sc, 0.06f * sc),
                c + new Vector3(side * 0.76f * sc, -0.05f * sc, 0.02f * sc),
                c + new Vector3(side * 1.04f * sc, 0.36f * sc, -0.10f * sc),
                c + new Vector3(side * 0.92f * sc, -0.58f * sc, -0.04f * sc)
            ];
            acc.AddSculptedRibbon(rib, [0.055f * sc, 0.068f * sc, 0.052f * sc, 0.014f * sc], [0.010f * sc, 0.010f * sc, 0.008f * sc, 0.005f * sc],
                Vector3.UnitZ, c1, c2, 0.3f, True3DMatType.ArtifactEnergy, side < 0 ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight, 1f, 0f, 0.95f, 0.4f);
        }
    }

    private static void BuildTaijiBagua(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        // Octagonal Bagua compass ring + 8 illuminated trigram plaques!
        acc.AddTorusArc(c, tilt, 0.68f * sc, 0.026f * sc, 0f, 360f, 40, 8, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.95f);
        acc.AddTorusArc(c, tilt, 0.92f * sc, 0.018f * sc, 0f, 360f, 8, 8, gold, gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);

        for (int i = 0; i < 8; i++)
        {
            float ord = (i + 0.5f) / 8f;
            float rad = (i / 8f) * MathF.PI * 2f;
            var dir = new Vector3(MathF.Sin(rad), MathF.Cos(rad), 0f);
            var tang = new Vector3(MathF.Cos(rad), -MathF.Sin(rad), 0f);
            var pMid = c + Vector3.Transform(dir * 0.80f * sc, tilt);
            var a0 = pMid - Vector3.Transform(tang * 0.10f * sc, tilt);
            var a1 = pMid + Vector3.Transform(tang * 0.10f * sc, tilt);
            acc.AddSculptedRibbon([a0, a1], [0.026f * sc, 0.026f * sc], [0.014f * sc, 0.014f * sc], Vector3.UnitZ, c1, c2, 0.5f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, ord, ord, 0.95f, 4);
        }
    }

    private static void BuildAstralMagicCircle(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        acc.AddTorusArc(c, tilt, 0.86f * sc, 0.024f * sc, 0f, 360f, 48, 8, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.95f);
        acc.AddTorusArc(c, tilt, 0.64f * sc, 0.014f * sc, 0f, 360f, 48, 8, gold, gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);
        // Twin overlapping equilateral triangles forming a true 3D Hexagram star!
        for (int tri = 0; tri < 2; tri++)
        {
            float baseDeg = tri * 60f + 90f;
            for (int e = 0; e < 3; e++)
            {
                float a0 = (baseDeg + e * 120f) * (MathF.PI / 180f);
                float a1 = (baseDeg + (e + 1) * 120f) * (MathF.PI / 180f);
                var p0 = c + Vector3.Transform(new Vector3(MathF.Cos(a0) * 0.84f * sc, MathF.Sin(a0) * 0.84f * sc, 0f), tilt);
                var p1 = c + Vector3.Transform(new Vector3(MathF.Cos(a1) * 0.84f * sc, MathF.Sin(a1) * 0.84f * sc, 0f), tilt);
                float ord = (tri * 3 + e + 0.5f) / 6f;
                acc.AddSculptedRibbon([p0, p1], [0.016f * sc, 0.016f * sc], [0.016f * sc, 0.016f * sc], Vector3.UnitZ, c1, c2, 0.5f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, ord, ord, 0.9f, 4);
            }
        }
    }

    private static void BuildIceCrystalHalo(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2)
    {
        acc.AddTorusArc(c, tilt, 0.66f * sc, 0.018f * sc, 0f, 360f, 6, 6, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.9f);
        for (int i = 0; i < 6; i++)
        {
            float ord = (i + 0.5f) / 6f;
            float rad = (i / 6f) * MathF.PI * 2f;
            var dir = new Vector3(MathF.Sin(rad), MathF.Cos(rad), 0f);
            var p0 = c + Vector3.Transform(dir * 0.58f * sc, tilt);
            var p1 = c + Vector3.Transform(dir * 1.04f * sc, tilt);
            acc.AddSculptedRibbon([p0, (p0 + p1) * 0.5f, p1], [0.042f * sc, 0.068f * sc, 0.006f * sc], [0.022f * sc, 0.032f * sc, 0.004f * sc],
                Vector3.UnitZ, c1, c2, 0.35f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, ord, ord, 0.85f, 4);
        }
    }

    private static void BuildSakuraVortexHalo(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2)
    {
        acc.AddTorusArc(c, tilt, 0.78f * sc, 0.016f * sc, 0f, 360f, 44, 6, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.6f);
        for (int i = 0; i < 12; i++)
        {
            float u = i / 12f;
            float rad = u * MathF.PI * 2f;
            var pos = c + Vector3.Transform(new Vector3(MathF.Cos(rad) * (0.76f + (i % 2) * 0.12f) * sc, MathF.Sin(rad) * (0.76f + (i % 2) * 0.12f) * sc, ((i % 3) - 1) * 0.08f * sc), tilt);
            var rot = Quaternion.CreateFromYawPitchRoll(rad, 0.4f, rad + 0.5f);
            acc.AddEllipsoid(pos, new Vector3(0.085f, 0.052f, 0.014f) * sc, rot, i % 2 == 0 ? c1 : c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, u, 0.8f, 8, 12, 1f, u, u);
        }
    }

    // ==================== 4. CELESTIAL & ENERGY PHENOMENA ====================

    private static void BuildArmillarySpheres(True3DMeshAccumulator acc, Vector3 c, float sc, Vector3 c1, Vector3 c2, Vector3 gold)
    {
        acc.AddTorusArc(c, Quaternion.CreateFromYawPitchRoll(0.35f, 0.25f, 0.2f), 0.72f * sc, 0.022f * sc, 0f, 360f, 44, 8, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.95f);
        acc.AddTorusArc(c, Quaternion.CreateFromYawPitchRoll(-0.55f, 0.65f, 0f), 0.86f * sc, 0.018f * sc, 0f, 360f, 44, 8, gold, gold, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);
        acc.AddTorusArc(c, Quaternion.CreateFromYawPitchRoll(0.15f, -0.78f, 0.4f), 0.98f * sc, 0.014f * sc, 0f, 360f, 44, 8, c2, c1, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.8f);
    }

    private static void BuildTruthSeekerOrbs(True3DMeshAccumulator acc, Vector3 c, float sc, Vector3 c1, Vector3 c2, Vector3 dark)
    {
        const int n = 9;
        for (int i = 0; i < n; i++)
        {
            float u = i / (float)(n - 1);
            float deg = -135f + u * 270f;
            float rad = deg * (MathF.PI / 180f);
            var pos = c + new Vector3(MathF.Sin(rad) * 0.84f * sc, MathF.Cos(rad) * 0.80f * sc, MathF.Sin(u * MathF.PI) * -0.14f * sc);
            acc.AddEllipsoid(pos, new Vector3(0.088f, 0.088f, 0.088f) * sc, Quaternion.Identity, i % 2 == 0 ? c1 : c2,
                True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, u, 0.95f, 12, 16, 1f, (i + 0.5f) / n, (i + 0.5f) / n);
            acc.AddTorusArc(pos, Quaternion.CreateFromYawPitchRoll(u * 2f, 0.8f, 0f), 0.118f * sc, 0.008f * sc, 0f, 360f, 16, 6, dark * 1.5f, dark * 1.5f, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);
        }
    }

    private static void BuildBlackHoleAccretion(True3DMeshAccumulator acc, Vector3 c, Quaternion tilt, float sc, Vector3 c1, Vector3 c2)
    {
        acc.AddEllipsoid(c, new Vector3(0.42f, 0.42f, 0.42f) * sc, Quaternion.Identity, new Vector3(0.02f, 0.02f, 0.04f), True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);
        acc.AddTorusArc(c, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.15f) * tilt, 0.88f * sc, 0.068f * sc, 0f, 360f, 48, 12, c1, c2, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.7f);
        acc.AddTorusArc(c, tilt, 0.62f * sc, 0.024f * sc, 0f, 360f, 44, 8, c2, c1, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0f, 1f, 0.9f);
    }

    // ==================== 5. SPIRITS & CUTE COMPANIONS ====================

    private static void BuildNineTails(True3DMeshAccumulator acc, Vector3 baseP, float sc, Vector3 c1, Vector3 c2)
    {
        const int tails = 9;
        for (int i = 0; i < tails; i++)
        {
            float u = i / (float)(tails - 1) * 2f - 1f; // -1..+1
            float ord = (i + 0.5f) / tails;
            float ang = u * 1.48f;
            float len = (0.94f + (1f - MathF.Abs(u)) * 0.26f) * sc;
            float bone = u < 0f ? True3DBoneGroup.WingLeft : True3DBoneGroup.WingRight;
            float sCurve = (i % 2 == 0 ? 1f : -1f) * 0.14f * sc;

            Vector3 c0 = baseP + new Vector3(u * 0.12f * sc, -0.02f * sc, -0.02f * sc);
            Vector3 c1p = baseP + new Vector3(MathF.Sin(ang) * len * 0.42f + sCurve, MathF.Cos(ang) * len * 0.32f + 0.12f * sc, -0.14f * sc);
            Vector3 c2p = baseP + new Vector3(MathF.Sin(ang) * len * 0.86f - sCurve * 0.6f, MathF.Cos(ang) * len * 0.78f + 0.36f * sc, -0.22f * sc);
            Vector3 c3p = baseP + new Vector3(MathF.Sin(ang) * len * 1.04f + sCurve * 0.8f, MathF.Cos(ang) * len * 1.02f + 0.50f * sc, -0.08f * sc);

            // Smooth 10-point cubic Bezier fluffy fox tail tapering gracefully to a curved spirit-fire tip!
            const int segs = 10;
            var pts = new Vector3[segs];
            var hws = new float[segs];
            var ths = new float[segs];
            for (int k = 0; k < segs; k++)
            {
                float t = k / (float)(segs - 1);
                float omt = 1f - t;
                pts[k] = omt * omt * omt * c0 + 3f * omt * omt * t * c1p + 3f * omt * t * t * c2p + t * t * t * c3p;
                float belly = MathF.Sin(MathF.Pow(t, 0.72f) * MathF.PI); // Plump soft fox-tail silhouette!
                hws[k] = (0.022f + 0.068f * belly) * sc;
                ths[k] = (0.020f + 0.056f * belly) * sc;
            }
            hws[^1] = 0.005f * sc;
            ths[^1] = 0.005f * sc;

            acc.AddSculptedRibbon(pts, hws, ths,
                Vector3.UnitZ, c1, c2, 0.56f, True3DMatType.ArtifactEnergy, bone, 1f, ord, ord, solidFlag: 0.90f, profileSegs: 8);
        }
    }

    private static void BuildHoloCompanionPet(True3DMeshAccumulator acc, Vector3 c, float sc, Vector3 c1, Vector3 c2, Vector3 frame, bool isCat)
    {
        // Cute 3D floating cyber-cat or spirit ghost orbiting beside the character's shoulder with a glowing 3D vertical battery bar!
        acc.AddEllipsoid(c, new Vector3(0.16f, 0.14f, 0.15f) * sc, Quaternion.Identity, c1, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0.5f, 0.85f, 14, 18, 1f, 0.0f, 0.35f);
        if (isCat)
        {
            for (int s = -1; s <= 1; s += 2)
                acc.AddSculptedRibbon([c + new Vector3(s * 0.09f * sc, 0.10f * sc, 0), c + new Vector3(s * 0.13f * sc, 0.23f * sc, 0)],
                    [0.042f * sc, 0.006f * sc], [0.025f * sc, 0.005f * sc], Vector3.UnitZ, frame, c1, 0.5f, True3DMatType.ArtifactFrame, True3DBoneGroup.ArtifactFloat);
        }
        // Floating 3D vertical energy gauge crystal hovering directly above the pet!
        var barBot = c + new Vector3(0, -0.34f * sc, 0);
        var barTop = c + new Vector3(0, -0.18f * sc, 0);
        acc.AddSculptedRibbon([barBot, barTop], [0.042f * sc, 0.042f * sc], [0.042f * sc, 0.042f * sc], Vector3.UnitZ, c1, c2, 0.2f, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 1f, 0f, 1f, 0.95f);
    }
}
