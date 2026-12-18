using System.Numerics;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

/// <summary>
/// Builds a high-precision closed 360-degree anime bust mesh (head, sculpted 3D nose bridge/tip,
/// 3D lip contours &amp; smile-linked cheek lift, sculpted ears, neck, collarbones &amp; shoulders)
/// driven directly by all 56 parameters in True3DAvatarConfig.
/// </summary>
internal static class True3DAnimeMeshBuilder
{
    public static readonly Vector3 HeadCenter = new(0f, 0.25f, 0.01f);

    public static void BuildAnimeBust(True3DMeshAccumulator acc, AvatarRecipe recipe, float smileDelta = 0f)
    {
        var cfg = recipe.True3D ?? new True3DAvatarConfig();
        var skinCol = True3DMeshAccumulator.HexToLinear(recipe.SkinHex, new Vector3(0.99f, 0.88f, 0.78f));

        BuildSculptedHead(acc, cfg, skinCol, smileDelta);
        BuildSculptedEars(acc, cfg, skinCol, recipe);
        BuildNeckAndShoulders(acc, cfg, skinCol);
    }

    private static void BuildSculptedHead(True3DMeshAccumulator acc, True3DAvatarConfig cfg, Vector3 skinCol, float smileDelta)
    {
        // High-density sculpted head: 52 lat x 64 lon = 6,656 smooth triangles (effortless for D3D11 GPU!)
        const int latSegs = 52;
        const int lonSegs = 64;
        int vStart = acc.Vertices.Count;
        int iStart = acc.Indices.Count;

        // Base archetype multipliers (tuned to authentic Genshin / VRoid anime proportions!)
        var (baseW, baseH, baseJaw, baseChin, baseCheek) = cfg.FaceBase switch
        {
            True3DFaceBase.SoftOval => (1.03f, 0.98f, 0.02f, -0.02f, 0.16f),
            True3DFaceBase.YouthCute => (1.08f, 0.93f, -0.08f, -0.10f, 0.30f),
            True3DFaceBase.ShonenSharp => (0.99f, 1.01f, 0.12f, 0.06f, -0.04f),
            True3DFaceBase.CatShortChin => (1.05f, 0.94f, 0.10f, -0.08f, 0.22f),
            True3DFaceBase.CoolSlender => (0.96f, 1.03f, 0.10f, 0.07f, -0.06f),
            True3DFaceBase.DollPlush => (1.06f, 0.95f, 0.04f, -0.06f, 0.26f),
            True3DFaceBase.GuofengJade => (0.98f, 1.02f, 0.10f, 0.04f, 0.05f),
            _ => (1.01f, 0.98f, 0.08f, 0.01f, 0.12f) // MelonSeed
        };

        float fw = baseW * (1f + cfg.FaceWidth * 0.0038f);
        float fl = baseH * (1f + cfg.FaceLength * 0.0034f);
        float jawTaper = baseJaw + cfg.JawTaper * 0.0032f;
        float chinLen = baseChin + cfg.ChinLength * 0.0024f;
        float chinSharp = 0.16f + cfg.ChinSharpness * 0.0035f;
        float cheekFull = baseCheek + cfg.CheekFullness * 0.0048f;
        float foreH = cfg.ForeheadHeight * 0.0020f;
        float templeFull = cfg.TempleFullness * 0.0032f;

        float effSmile = Math.Clamp(cfg.SmileArc + smileDelta, -100f, 100f) / 100f;
        float smilePos = MathF.Max(0f, effSmile);
        float asym = cfg.SmileAsymmetry / 100f;
        float openNorm = cfg.MouthOpenness / 100f;

        float noseH = 0.036f + cfg.NoseBridgeHeight * 0.00055f;
        float noseW = 0.082f + cfg.NoseWidth * 0.0008f;
        float noseTipUp = cfg.NoseTipUpturn * 0.00045f;
        float noseTipSz = 1f + cfg.NoseTipSize * 0.008f;
        float noseVOff = cfg.NoseHeight * 0.0008f;

        float lipProt = 0.015f + cfg.LipProtrusion * 0.00045f;
        float upLip = cfg.UpperLipThick / 100f;
        float lowLip = cfg.LowerLipThick / 100f;
        float mouthVOff = cfg.MouthHeight * 0.0008f;

        var meta = new Vector4(True3DMatType.SkinFace, True3DBoneGroup.Rigid, 0f, 0.2f);

        for (int iy = 0; iy <= latSegs; iy++)
        {
            float v = iy / (float)latSegs; // 0 = top of head, 1 = under-chin pole
            float phi = v * MathF.PI;
            float sp = MathF.Sin(phi);
            float cp = MathF.Cos(phi);

            for (int ix = 0; ix <= lonSegs; ix++)
            {
                float u = ix / (float)lonSegs;
                float theta = (u - 0.5f) * MathF.PI * 2f; // 0 = dead front (+Z), +-PI = back (-Z)
                float st = MathF.Sin(theta);
                float ct = MathF.Cos(theta);
                float absTheta = MathF.Abs(theta);
                float frontWeight = SmoothStep(1.45f, 0.35f, absTheta); // 1 on front face, 0 on back

                // Base anime cranium radii (graceful Genshin/scale-figure proportions, fuller & softer than stretched oval!)
                float rx = 0.354f * fw;
                float ry = 0.392f * fl;
                float rz = 0.368f;

                // 1. Cranium fullness on upper-back & temples
                float upperW = SmoothStep(0.54f, 0.15f, v);
                rx *= 1f + upperW * (0.048f + templeFull);
                rz *= 1f + upperW * (absTheta > 1.1f ? 0.085f : 0.022f);

                // Forehead height adjustment
                float yShift = upperW * foreH;

                // 2. Sculpted Soft Anime Heart/Oval Jawline (smooth taper without spiky cone-chin!)
                float lowerW = SmoothStep(0.54f, 0.94f, v);
                float jawPinch = MathF.Pow(lowerW, 1.55f) * (0.16f + jawTaper * 0.36f);
                rx *= Math.Clamp(1f - jawPinch * (0.62f + 0.38f * frontWeight), 0.50f, 1.15f);

                // Gentle anime face-plane flattening across eyes so eyes sit naturally on a subtle curve
                float eyePlaneMask = ExpGauss(v - 0.52f, 0.16f) * SmoothStep(1.15f, 0.25f, absTheta);
                rz -= eyePlaneMask * 0.022f;

                // Subtle back-of-head occiput curve into nape
                float napeMask = SmoothStep(0.62f, 0.92f, v) * SmoothStep(1.1f, 2.2f, absTheta);
                rz -= napeMask * 0.075f;

                float px = sp * st * rx;
                float py = cp * ry + yShift;
                float pz = sp * ct * rz;

                // 3. Compact Graceful Anime Chin (rounded heart-tip, never a long V-spike!)
                float chinMask = ExpGauss(v - 0.875f, 0.072f) * ExpGauss(absTheta, 0.46f);
                py -= chinMask * (0.015f + chinLen * 0.28f);
                pz += chinMask * (0.024f + chinSharp * 0.020f);
                px *= 1f - chinMask * (0.09f + chinSharp * 0.14f);

                // 4. Sculpted Cheekbones / Apple Cheeks (plus automatic Smile-Arc lift!)
                float appleLift = cfg.SmileLinkCheekAndEye ? smilePos * 0.016f : 0f;
                float cheekMask = (ExpGauss(theta - 0.54f, 0.28f) + ExpGauss(theta + 0.54f, 0.28f)) * ExpGauss(v - (0.65f - smilePos * 0.022f), 0.12f);
                pz += cheekMask * (0.020f + cheekFull * 0.038f + appleLift);
                px += MathF.Sign(theta) * cheekMask * (0.014f + cheekFull * 0.028f + appleLift * 0.45f);

                // 5. Delicate Eye-Socket Recess & Brow Ridge Prominence
                float eyeSoc = (ExpGauss(theta - 0.38f, 0.17f) + ExpGauss(theta + 0.38f, 0.17f)) * ExpGauss(v - 0.505f, 0.068f);
                pz -= eyeSoc * 0.016f;
                float browRidge = (ExpGauss(theta - 0.36f, 0.22f) + ExpGauss(theta + 0.36f, 0.22f)) * ExpGauss(v - 0.42f, 0.045f);
                pz += browRidge * 0.012f;

                // 6. REAL 3D Sculpted Anime Nose Bridge & Upturned Tip!
                float nv = v - noseVOff;
                float bridgeMask = ExpGauss(theta, noseW * 0.72f) * SmoothStep(0.45f, 0.54f, nv) * SmoothStep(0.66f, 0.59f, nv);
                float tipMask = ExpGauss(theta, noseW * noseTipSz) * ExpGauss(nv - (0.608f - noseTipUp), 0.032f);
                float nostrilUnder = ExpGauss(theta, noseW * 1.15f) * ExpGauss(nv - 0.642f, 0.018f);
                pz += bridgeMask * noseH * 0.78f + tipMask * noseH * 1.38f - nostrilUnder * 0.008f;
                py += tipMask * (0.006f + noseTipUp * 0.5f);

                // 7. REAL 3D Sculpted Philtrum, Lips & Continuous Smile Corners!
                float mv = v - mouthVOff;
                float philtrumDip = ExpGauss(theta, 0.045f) * ExpGauss(mv - 0.668f, 0.020f);
                float cornerCurve = theta * theta * (effSmile * 0.032f) + theta * (asym * 0.022f);
                float upLipMask = ExpGauss(theta, 0.16f) * ExpGauss(mv - (0.692f - cornerCurve), 0.017f * upLip);
                float lowLipMask = ExpGauss(theta, 0.15f) * ExpGauss(mv - (0.724f - cornerCurve * 0.7f + openNorm * 0.025f), 0.021f * lowLip);
                float mouthCavity = ExpGauss(theta, 0.14f) * ExpGauss(mv - 0.708f, 0.018f + openNorm * 0.022f) * openNorm;
                float chinDip = ExpGauss(theta, 0.18f) * ExpGauss(mv - 0.768f, 0.026f);

                pz += upLipMask * lipProt * upLip + lowLipMask * (lipProt * 1.15f) * lowLip - philtrumDip * 0.006f - mouthCavity * 0.028f - chinDip * 0.011f;

                // Subtle AO darkening under chin/nape
                float ao = 1f - SmoothStep(0.84f, 0.99f, v) * 0.18f;

                // Clean front-face UV mapping for True3DFaceAtlasComposer (out-of-range -1 on back of head!)
                Vector2 faceUv = new(-1f, -1f);
                if (absTheta < 1.34f && v > 0.14f && v < 0.94f)
                {
                    float uFace = 0.5f + (theta / (0.42f * MathF.PI)) * 0.5f;
                    float vFace = (v - 0.16f) / 0.78f;
                    if (uFace >= 0.01f && uFace <= 0.99f && vFace >= 0.01f && vFace <= 0.99f)
                        faceUv = new Vector2(uFace, vFace);
                }

                acc.AddVertex(HeadCenter + new Vector3(px, py, pz), Vector3.UnitZ, faceUv, new Vector4(skinCol, ao), meta);
            }
        }

        int stride = lonSegs + 1;
        for (int iy = 0; iy < latSegs; iy++)
        {
            for (int ix = 0; ix < lonSegs; ix++)
            {
                int a = vStart + iy * stride + ix;
                acc.AddQuad(a, a + stride, a + stride + 1, a + 1);
            }
        }

        acc.RecomputeSmoothNormals(vStart, acc.Vertices.Count - vStart, iStart, acc.Indices.Count - iStart);

        // Genshin SDF Normal Smoothing Trick: gently blend front cheek normals toward a clean face ellipsoid
        // so turning 360° yields spotless anime face shading with zero harsh triangle creases!
        var span = CollectionsMarshal.AsSpan(acc.Vertices);
        for (int i = vStart; i < acc.Vertices.Count; i++)
        {
            var rel = span[i].Pos - HeadCenter;
            if (rel.Z > 0.06f && MathF.Abs(rel.X) < 0.30f && rel.Y > -0.34f && rel.Y < 0.22f)
            {
                var ideal = Vector3.Normalize(new Vector3(rel.X * 1.1f, rel.Y * 0.82f, MathF.Max(0.12f, rel.Z)));
                span[i].Normal = Vector3.Normalize(Vector3.Lerp(span[i].Normal, ideal, 0.34f));
            }
        }
    }

    private static void BuildSculptedEars(True3DMeshAccumulator acc, True3DAvatarConfig cfg, Vector3 skinCol, AvatarRecipe recipe)
    {
        float earSc = cfg.EarScale / 100f;
        float earAng = cfg.EarAngle * (MathF.PI / 180f);
        var innerPink = Vector3.Lerp(skinCol, new Vector3(0.95f, 0.56f, 0.62f), 0.42f);
        var hairCol = True3DMeshAccumulator.HexToLinear(recipe.HairHex, new Vector3(0.24f, 0.30f, 0.45f));

        if (cfg.EarKind is True3DEarKind.CatEars or True3DEarKind.FoxEars or True3DEarKind.LopBunny)
        {
            // Keep subtle human side ears + build sculpted 3D animal ears atop the cranium!
            BuildSideHumanEars(acc, skinCol, 0.85f, 0f, false);
            for (int side = -1; side <= 1; side += 2)
            {
                if (cfg.EarKind == True3DEarKind.LopBunny)
                {
                    Vector3[] spine =
                    [
                        HeadCenter + new Vector3(side * 0.22f, 0.36f, 0.02f),
                        HeadCenter + new Vector3(side * 0.35f, 0.28f, 0.04f),
                        HeadCenter + new Vector3(side * 0.42f, 0.08f, 0.05f),
                        HeadCenter + new Vector3(side * 0.38f, -0.14f, 0.06f)
                    ];
                    float[] hw = [0.055f * earSc, 0.078f * earSc, 0.082f * earSc, 0.025f * earSc];
                    float[] th = [0.028f * earSc, 0.032f * earSc, 0.028f * earSc, 0.012f * earSc];
                    acc.AddSculptedRibbon(spine, hw, th, Vector3.UnitZ, hairCol, innerPink, 0.55f, True3DMatType.Hair, True3DBoneGroup.HairPhysics, 0.55f);
                }
                else
                {
                    float hMul = cfg.EarKind == True3DEarKind.FoxEars ? 1.32f : 1.0f;
                    var tipCol = cfg.EarKind == True3DEarKind.FoxEars ? new Vector3(0.96f, 0.94f, 0.92f) : hairCol;
                    Vector3 baseP = HeadCenter + new Vector3(side * 0.19f, 0.33f, 0.02f);
                    Vector3 midP = HeadCenter + new Vector3(side * (0.27f + MathF.Sin(earAng) * 0.08f), 0.48f * hMul, 0.04f);
                    Vector3 tipP = HeadCenter + new Vector3(side * (0.31f + MathF.Sin(earAng) * 0.12f), 0.60f * hMul, 0.02f);
                    Vector3[] spine = [baseP, midP, tipP];
                    float[] hw = [0.085f * earSc, 0.062f * earSc, 0.008f * earSc];
                    float[] th = [0.048f * earSc, 0.032f * earSc, 0.006f * earSc];
                    acc.AddSculptedRibbon(spine, hw, th, Vector3.UnitZ, hairCol, tipCol, 0.55f, True3DMatType.Hair, True3DBoneGroup.Rigid, 0f);
                    // Inner pink ear shell
                    Vector3[] inSpine = [baseP + new Vector3(0, 0.01f, 0.025f), midP + new Vector3(-side * 0.005f, -0.01f, 0.022f), tipP + new Vector3(-side * 0.01f, -0.04f, 0.014f)];
                    float[] ihw = [0.052f * earSc, 0.034f * earSc, 0.005f * earSc];
                    float[] ith = [0.015f * earSc, 0.012f * earSc, 0.004f * earSc];
                    acc.AddSculptedRibbon(inSpine, ihw, ith, Vector3.UnitZ, innerPink, innerPink, 0.5f, True3DMatType.SkinFace, True3DBoneGroup.Rigid, 0f);
                }
            }
            return;
        }

        if (cfg.EarKind == True3DEarKind.MechaEars)
        {
            var trimCol = True3DMeshAccumulator.HexToLinear(recipe.OutfitTrimHex, new Vector3(0.22f, 0.74f, 0.97f));
            for (int side = -1; side <= 1; side += 2)
            {
                var pos = HeadCenter + new Vector3(side * 0.34f, -0.02f, -0.01f);
                acc.AddEllipsoid(pos, new Vector3(0.055f, 0.095f, 0.085f) * earSc, Quaternion.Identity, new Vector3(0.14f, 0.17f, 0.24f), True3DMatType.MetalTrim);
                acc.AddTorusArc(pos + new Vector3(side * 0.035f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f),
                    0.068f * earSc, 0.012f * earSc, 0f, 360f, 18, 8, trimCol, trimCol, True3DMatType.ArtifactEnergy, 0f, 0f, 0.2f);
            }
            return;
        }

        bool isElf = cfg.EarKind is True3DEarKind.ElfLong or True3DEarKind.PointedPixie;
        BuildSideHumanEars(acc, skinCol, earSc * (cfg.EarKind == True3DEarKind.ElfLong ? 1.18f : 1.0f), earAng, isElf);
    }

    private static void BuildSideHumanEars(True3DMeshAccumulator acc, Vector3 skinCol, float earSc, float earAng, bool pointedElf)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            if (pointedElf)
            {
                Vector3 p0 = HeadCenter + new Vector3(side * 0.30f, -0.02f, -0.02f);
                Vector3 p1 = HeadCenter + new Vector3(side * (0.43f * earSc), 0.03f + MathF.Sin(earAng) * 0.05f, -0.07f);
                Vector3 p2 = HeadCenter + new Vector3(side * (0.56f * earSc), 0.08f + MathF.Sin(earAng) * 0.09f, -0.14f);
                Vector3[] spine = [p0, p1, p2];
                float[] hw = [0.056f * earSc, 0.040f * earSc, 0.006f * earSc];
                float[] th = [0.024f * earSc, 0.018f * earSc, 0.004f * earSc];
                acc.AddSculptedRibbon(spine, hw, th, Vector3.UnitZ, skinCol, skinCol, 0.5f, True3DMatType.SkinFace, True3DBoneGroup.Rigid, 0f);
            }
            else
            {
                var rot = Quaternion.CreateFromYawPitchRoll(side * (0.38f + earAng * 0.5f), 0f, side * -0.16f);
                var pos = HeadCenter + new Vector3(side * 0.33f, -0.03f, -0.02f);
                acc.AddEllipsoid(pos, new Vector3(0.036f, 0.082f, 0.054f) * earSc, rot, skinCol, True3DMatType.SkinFace, ao: 0.90f, latSegs: 10, lonSegs: 12);
            }
        }
    }

    private static void BuildNeckAndShoulders(True3DMeshAccumulator acc, True3DAvatarConfig cfg, Vector3 skinCol)
    {
        // Sculpted anime neck + clavicle + deltoid upper bust (closed bottom for clean 360° silhouette!)
        const int rings = 24;
        const int segs = 40;
        int vStart = acc.Vertices.Count;
        int iStart = acc.Indices.Count;

        var meta = new Vector4(True3DMatType.SkinFace, True3DBoneGroup.Rigid, 0f, 0.25f);
        var uvNone = new Vector2(-1f, -1f);

        for (int iy = 0; iy <= rings; iy++)
        {
            float t = iy / (float)rings; // 0 = inside jaw/skull base, 1 = bottom of bust
            float y = -0.02f - t * 0.72f;
            float rx, rz, zOff;
            if (t < 0.34f)
            {
                // Slender anime neck slightly angled forward
                float nt = t / 0.34f;
                rx = 0.096f + nt * 0.018f;
                rz = 0.096f + nt * 0.016f;
                zOff = -0.022f + nt * 0.018f;
            }
            else if (t < 0.58f)
            {
                // Graceful trapezius -> shoulder slope (recessed slightly inside Outfit3D to prevent any shoulder poke-through!)
                float st = (t - 0.34f) / 0.24f;
                float ease = st * st * (3f - 2f * st);
                rx = 0.114f + ease * 0.275f;
                rz = 0.112f + ease * 0.072f;
                zOff = -0.004f;
            }
            else
            {
                // Upper chest & softly tapering figure bust base (comfortably inside garment shell)
                float bt = (t - 0.58f) / 0.42f;
                float cap = SmoothStep(0.86f, 1.0f, t);
                rx = (0.389f - bt * 0.040f) * (1f - cap * 0.88f);
                rz = (0.184f - bt * 0.018f) * (1f - cap * 0.88f);
                zOff = -0.004f - bt * 0.01f;
            }

            // Subtle under-chin neck AO shadow!
            float ao = t < 0.22f ? (0.76f + (t / 0.22f) * 0.22f) : 0.98f;

            for (int ix = 0; ix <= segs; ix++)
            {
                float u = ix / (float)segs;
                float theta = (u - 0.5f) * MathF.PI * 2f;
                float st = MathF.Sin(theta), ct = MathF.Cos(theta);

                float px = st * rx;
                float pz = ct * rz + zOff;
                float py = y;

                // Delicate clavicle contour on upper front chest
                if (t is > 0.38f and < 0.54f && ct > 0.45f)
                {
                    float clav = ExpGauss(t - 0.45f, 0.03f) * SmoothStep(0.15f, 0.65f, MathF.Abs(st));
                    pz += clav * 0.014f;
                }

                acc.AddVertex(new Vector3(px, py, pz), Vector3.UnitZ, uvNone, new Vector4(skinCol, ao), meta);
            }
        }

        int stride = segs + 1;
        for (int iy = 0; iy < rings; iy++)
        {
            for (int ix = 0; ix < segs; ix++)
            {
                int a = vStart + iy * stride + ix;
                acc.AddQuad(a, a + stride, a + stride + 1, a + 1);
            }
        }

        acc.RecomputeSmoothNormals(vStart, acc.Vertices.Count - vStart, iStart, acc.Indices.Count - iStart);
    }

    private static float ExpGauss(float x, float sigma) => MathF.Exp(-0.5f * (x * x) / (sigma * sigma));

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
