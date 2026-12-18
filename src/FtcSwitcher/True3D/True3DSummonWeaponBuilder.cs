using System.Numerics;

namespace FtcSwitcher.True3D;

/// <summary>
/// Procedural 3D hand-mounted anime weapon meshes (Katana, Twin Katanas, GreatSword, FireSpear,
/// ArcaneStaff, EnergyOrb, RailgunCoin, WoodenSword) + smooth 3D Catmull-Rom Blade Ribbon Trail
/// + soft ground/window-edge Contact Shadow disc!
/// All geometry uses the unified True3DVertex format (BoneWeights = 0 -> transformed by gWorld).
/// </summary>
internal static class True3DSummonWeaponBuilder
{
    public static void BuildWeaponMesh(True3DMeshAccumulator acc, SummonWeaponKind kind, Vector3 energyColorLinear)
    {
        acc.Clear();
        if (kind == SummonWeaponKind.None) return;

        var metalDark = new Vector3(0.14f, 0.16f, 0.22f);
        var metalSilver = new Vector3(0.84f, 0.88f, 0.94f);
        var goldTrim = new Vector3(0.95f, 0.78f, 0.28f);
        var edgeBright = Vector3.Lerp(energyColorLinear, Vector3.One, 0.42f);

        switch (kind)
        {
            case SummonWeaponKind.Katana:
            case SummonWeaponKind.TwinKatanas:
                BuildKatana(acc, Vector3.Zero, Quaternion.Identity, metalDark, metalSilver, goldTrim, energyColorLinear, edgeBright, scale: 1.0f);
                break;

            case SummonWeaponKind.GreatSword:
                BuildGreatSword(acc, metalDark, metalSilver, goldTrim, energyColorLinear, edgeBright);
                break;

            case SummonWeaponKind.FireSpear:
                BuildFireSpear(acc, metalDark, goldTrim, energyColorLinear, edgeBright);
                break;

            case SummonWeaponKind.ArcaneStaff:
                BuildArcaneStaff(acc, new Vector3(0.68f, 0.16f, 0.22f), goldTrim, energyColorLinear, edgeBright);
                break;

            case SummonWeaponKind.EnergyOrb:
                // Swirling Rasengan / Hollow Purple layered core + outer plasma shell
                acc.AddEllipsoid(new Vector3(0f, 0.12f, 0.08f), new Vector3(0.11f, 0.11f, 0.11f), Quaternion.Identity, Vector3.One,
                    True3DMatType.ArtifactEnergy, True3DBoneGroup.Rigid, 0.05f, 1f, 12, 18);
                acc.AddEllipsoid(new Vector3(0f, 0.12f, 0.08f), new Vector3(0.19f, 0.19f, 0.19f), Quaternion.Identity, energyColorLinear,
                    True3DMatType.ArtifactEnergy, True3DBoneGroup.Rigid, 0.25f, 0f, 12, 18);
                acc.AddTorusArc(new Vector3(0f, 0.12f, 0.08f), Quaternion.CreateFromYawPitchRoll(0.5f, 0.9f, 0.3f), 0.25f, 0.014f, 0f, 360f, 24, 6,
                    energyColorLinear, edgeBright, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0.1f, 0.6f, 0f);
                acc.AddTorusArc(new Vector3(0f, 0.12f, 0.08f), Quaternion.CreateFromYawPitchRoll(-0.7f, 1.3f, -0.5f), 0.22f, 0.012f, 0f, 360f, 24, 6,
                    edgeBright, energyColorLinear, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0.2f, 0.7f, 0f);
                break;

            case SummonWeaponKind.RailgunCoin:
                acc.AddTorusArc(new Vector3(0f, 0.12f, 0.06f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * 0.5f), 0.048f, 0.012f, 0f, 360f, 18, 6,
                    goldTrim, Vector3.One, True3DMatType.ArtifactEnergy, True3DBoneGroup.Rigid, 0.05f, 0.45f, 1f);
                acc.AddEllipsoid(new Vector3(0f, 0.12f, 0.06f), new Vector3(0.05f, 0.008f, 0.05f), Quaternion.Identity, goldTrim,
                    True3DMatType.MetalTrim, True3DBoneGroup.Rigid);
                acc.AddTorusArc(new Vector3(0f, 0.12f, 0.06f), Quaternion.Identity, 0.13f, 0.009f, 0f, 360f, 20, 6,
                    energyColorLinear, edgeBright, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0.1f, 0.5f, 0f);
                break;

            case SummonWeaponKind.WoodenSword:
                BuildKatana(acc, Vector3.Zero, Quaternion.Identity, new Vector3(0.42f, 0.25f, 0.12f), new Vector3(0.68f, 0.45f, 0.22f),
                    new Vector3(0.55f, 0.34f, 0.16f), energyColorLinear, edgeBright, scale: 1.05f, energyEdge: false);
                break;
        }
    }

    private static void BuildKatana(
        True3DMeshAccumulator acc, Vector3 origin, Quaternion rot,
        Vector3 hiltCol, Vector3 bladeCol, Vector3 guardCol, Vector3 auraCol, Vector3 edgeCol,
        float scale = 1f, bool energyEdge = true)
    {
        Vector3 P(float x, float y, float z) => origin + Vector3.Transform(new Vector3(x, y, z) * scale, rot);
        // Hilt
        acc.AddSculptedRibbon([P(0, -0.22f, 0), P(0, 0.02f, 0)], [0.018f * scale, 0.020f * scale], [0.014f * scale, 0.015f * scale],
            Vector3.UnitZ, hiltCol, hiltCol, 0f, True3DMatType.Outfit, True3DBoneGroup.Rigid, profileSegs: 6);
        // Tsuba guard
        acc.AddEllipsoid(P(0, 0.03f, 0), new Vector3(0.052f, 0.011f, 0.042f) * scale, rot, guardCol, True3DMatType.MetalTrim, True3DBoneGroup.Rigid, latSegs: 8, lonSegs: 14);
        // Gently curved anime katana blade spine
        Vector3[] spine =
        [
            P(0, 0.04f, 0),
            P(0, 0.28f, 0.008f),
            P(0, 0.54f, 0.024f),
            P(0, 0.78f, 0.048f),
            P(0, 0.92f, 0.068f)
        ];
        float[] hw = [0.022f * scale, 0.021f * scale, 0.019f * scale, 0.015f * scale, 0.002f * scale];
        float[] th = [0.006f * scale, 0.0055f * scale, 0.005f * scale, 0.004f * scale, 0.001f * scale];
        acc.AddSculptedRibbon(spine, hw, th, Vector3.UnitX, bladeCol, edgeCol, 0.5f, True3DMatType.MetalTrim, True3DBoneGroup.Rigid, profileSegs: 6);

        if (energyEdge)
        {
            Vector3[] eSpine =
            [
                P(0, 0.06f, 0.022f),
                P(0, 0.30f, 0.032f),
                P(0, 0.56f, 0.046f),
                P(0, 0.80f, 0.066f),
                P(0, 0.94f, 0.076f)
            ];
            float[] ehw = [0.011f * scale, 0.013f * scale, 0.012f * scale, 0.010f * scale, 0.002f * scale];
            float[] eth = [0.004f * scale, 0.004f * scale, 0.004f * scale, 0.003f * scale, 0.001f * scale];
            acc.AddSculptedRibbon(eSpine, ehw, eth, Vector3.UnitX, auraCol, edgeCol, 0.2f, True3DMatType.ArtifactEnergy, True3DBoneGroup.Rigid, uvOrderStart: 0.05f, uvOrderEnd: 0.65f, solidFlag: 1f, profileSegs: 4);
        }
    }

    private static void BuildGreatSword(True3DMeshAccumulator acc, Vector3 dark, Vector3 silver, Vector3 gold, Vector3 aura, Vector3 edge)
    {
        acc.AddSculptedRibbon([new(0, -0.28f, 0), new(0, 0.04f, 0)], [0.024f, 0.026f], [0.020f, 0.022f], Vector3.UnitZ, dark, dark, 0f, True3DMatType.MetalTrim, 0f, profileSegs: 6);
        acc.AddEllipsoid(new(0, 0.06f, 0), new(0.14f, 0.028f, 0.036f), Quaternion.Identity, gold, True3DMatType.MetalTrim, 0f, latSegs: 8, lonSegs: 12);
        Vector3[] sp = [new(0, 0.08f, 0), new(0, 0.45f, 0), new(0, 0.84f, 0), new(0, 1.06f, 0)];
        acc.AddSculptedRibbon(sp, [0.072f, 0.082f, 0.066f, 0.003f], [0.016f, 0.014f, 0.011f, 0.002f], Vector3.UnitZ, dark, silver, 0.35f, True3DMatType.MetalTrim, 0f, profileSegs: 6);
        acc.AddSculptedRibbon([new(0, 0.14f, 0), new(0, 0.55f, 0), new(0, 0.96f, 0)], [0.022f, 0.026f, 0.006f], [0.022f, 0.020f, 0.006f], Vector3.UnitZ, aura, edge, 0.2f, True3DMatType.ArtifactEnergy, 0f, uvOrderStart: 0.05f, uvOrderEnd: 0.60f, solidFlag: 1f, profileSegs: 6);
    }

    private static void BuildFireSpear(True3DMeshAccumulator acc, Vector3 shaft, Vector3 gold, Vector3 aura, Vector3 edge)
    {
        acc.AddSculptedRibbon([new(0, -0.58f, 0), new(0, 0.62f, 0)], [0.016f, 0.016f], [0.016f, 0.016f], Vector3.UnitZ, shaft, gold, 0.78f, True3DMatType.MetalTrim, 0f, profileSegs: 6);
        acc.AddEllipsoid(new(0, 0.62f, 0), new(0.052f, 0.042f, 0.052f), Quaternion.Identity, aura, True3DMatType.ArtifactEnergy, 0f, 0.15f, 1f, 8, 12);
        acc.AddSculptedRibbon([new(0, 0.65f, 0), new(0, 0.85f, 0), new(0, 1.08f, 0)], [0.048f, 0.036f, 0.002f], [0.014f, 0.010f, 0.002f], Vector3.UnitZ, aura, edge, 0.2f, True3DMatType.ArtifactEnergy, 0f, uvOrderStart: 0.05f, uvOrderEnd: 0.55f, solidFlag: 1f, profileSegs: 6);
    }

    private static void BuildArcaneStaff(True3DMeshAccumulator acc, Vector3 woodRed, Vector3 gold, Vector3 aura, Vector3 edge)
    {
        acc.AddSculptedRibbon([new(0, -0.52f, 0), new(0, 0.62f, 0)], [0.018f, 0.022f], [0.018f, 0.022f], Vector3.UnitZ, woodRed, gold, 0.82f, True3DMatType.MetalTrim, 0f, profileSegs: 8);
        acc.AddTorusArc(new(0, 0.76f, 0), Quaternion.Identity, 0.135f, 0.016f, -55f, 290f, 24, 6, gold, gold, True3DMatType.MetalTrim, 0f);
        acc.AddEllipsoid(new(0, 0.76f, 0), new(0.072f, 0.072f, 0.072f), Quaternion.Identity, aura, True3DMatType.ArtifactEnergy, 0f, 0.12f, 1f, 12, 16);
        acc.AddTorusArc(new(0, 0.76f, 0), Quaternion.CreateFromYawPitchRoll(0.4f, 0.7f, 0f), 0.19f, 0.010f, 0f, 360f, 24, 6, aura, edge, True3DMatType.ArtifactEnergy, True3DBoneGroup.ArtifactFloat, 0.1f, 0.55f, 0f);
    }

    /// <summary>
    /// Builds a smooth 3D anime slash ribbon trail connecting a ring buffer of (basePos, tipPos) blade world positions!
    /// </summary>
    public static void BuildBladeRibbonTrail(
        True3DMeshAccumulator acc,
        ReadOnlySpan<(Vector3 BasePos, Vector3 TipPos)> samples,
        Vector3 colorCore,
        Vector3 colorOuter)
    {
        acc.Clear();
        int n = samples.Length;
        if (n < 2) return;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)(n - 1); // 0 = newest leading edge, 1 = fading tail
            float fade = (1f - t) * (1f - t);
            var b = samples[i].BasePos;
            var tip = samples[i].TipPos;
            b = Vector3.Lerp(b,tip,.78f+.20f*t);
            var span = tip - b;
            var tangent = i == 0 ? (samples[0].TipPos - samples[1].TipPos) : (samples[i - 1].TipPos - samples[i].TipPos);
            var nrm = Vector3.Cross(span, tangent);
            nrm = nrm.LengthSquared() > 1e-6f ? Vector3.Normalize(nrm) : Vector3.UnitZ;

            var colBase = Vector3.Lerp(colorOuter, colorCore, fade * 0.5f);
            var colTip = Vector3.Lerp(colorCore, Vector3.One, fade * 0.65f);

            // Meta.x = 4 (ArtifactEnergy HDR Bloom), UV.x = blade radial (0..1), UV.y = trail age (0..1 -> dissolves toward tail!)
            acc.AddVertex(b, nrm, new Vector2(0f, t * 0.85f), new Vector4(colBase, .16f*fade), new Vector4(True3DMatType.ArtifactEnergy, True3DBoneGroup.Rigid, t, 0f));
            acc.AddVertex(tip, nrm, new Vector2(1f, t * 0.85f), new Vector4(colTip, .75f*fade), new Vector4(True3DMatType.ArtifactEnergy, True3DBoneGroup.Rigid, t, 1f));
        }

        for (int i = 0; i < n - 1; i++)
        {
            int a = i * 2;
            acc.AddQuad(a, a + 1, a + 3, a + 2);
        }
    }

    /// <summary>
    /// Builds a soft circular ground / window-edge contact shadow disc (matType = 8).
    /// </summary>
    public static void BuildContactShadowDisc(True3DMeshAccumulator acc, float radius = 0.42f, int segs = 24)
    {
        acc.Clear();
        var centerCol = new Vector4(0.05f, 0.06f, 0.12f, 1f);
        var edgeCol = new Vector4(0.05f, 0.06f, 0.12f, 0f);
        var meta = new Vector4(8f, 0f, 0f, 0f); // matType = 8 -> Soft Contact Shadow Disc
        int c = acc.AddVertex(Vector3.Zero, Vector3.UnitY, new Vector2(0.5f, 0.5f), centerCol, meta);
        for (int i = 0; i <= segs; i++)
        {
            float a = i / (float)segs * MathF.PI * 2f;
            float x = MathF.Cos(a) * radius;
            float z = MathF.Sin(a) * radius * 0.68f;
            acc.AddVertex(new Vector3(x, 0f, z), Vector3.UnitY, new Vector2(0.5f + MathF.Cos(a) * 0.5f, 0.5f + MathF.Sin(a) * 0.5f), edgeCol, meta);
        }
        for (int i = 0; i < segs; i++)
            acc.AddTriangle(c, c + 1 + i, c + 2 + i);
    }
}
