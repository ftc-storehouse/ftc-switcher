namespace FtcSwitcher.True3D;

/// <summary>
/// Fullscreen Theatrical Anime VFX HLSL 5.0 Shader Suite (compiled via persistent DXBC disk cache -> 0ms cold load!):
/// - VfxBackdropPS: Impact Frame B&amp;W flash, Radial Speedlines, Chromatic Shake, Screen-Space Gravitational/Heat
///   Distortion (bends real code/text on screen!), Dimension Screen Split, 3D Parallax Spatial Portal rift,
///   Domain Expansion Cosmic/Crimson Barrier, Mega贯穿 Beam &amp; 1.5s Molten Burn / Frost Crack Residue!
/// - VfxShardVS/PS: 120-piece 3D Voronoi Screen Shatter + Safe Desktop File Rigid-Body Destruction
///   (molten cleave glow, black-hole spaghettification stretch, Amaterasu black-flame dissolve, frost shatter)!
/// - VfxParticleVS/PS: Single-DrawCall GPU Instancing for 3000+ Curl-Noise stylized sprites from 1024^2 ProceduralVfxAtlas!
/// - VfxCompositePS: GT 730 100Hz half-res HDR Bloom + strict Premultiplied-Alpha DirectComposition output!
/// </summary>
internal static class DesktopVfxShaders
{
    public const string VfxHlsl = """
        cbuffer VfxFrameCB : register(b0)
        {
            float4 gTimeParams;     // x=elapsedSec, y=normT (0..1), z=aspect (W/H), w=impactFlash (0..1)
            float4 gOriginParams;   // xy=impactOriginUv (0..1), zw=mouseParallax (-1..1)
            float4 gColorPrimary;   // rgb=primary linear HDR, a=domainStrength (0..1)
            float4 gColorSecondary; // rgb=secondary linear HDR, a=portalStrength (0..1)
            float4 gSplitParams;    // xy=slashDir (normalized), z=splitSlideUv (0..0.08), w=splitGlow (0..2)
            float4 gDistortParams;  // x=lensingStrength (-1..+1), y=chromaticShake (0..0.03), z=speedLineAmt, w=beamStrength
            float4 gResidueParams;  // x=burnResidue (0..1), y=frostResidue (0..1), z=glitchAmt (0..1), w=bgHoleMode (0=transparent, 1=fullScreenOpaqueVoid)
            float4 gBeamLine;       // xy=beamStartUv, zw=beamEndUv
        };

        Texture2D    gScreenTex : register(t0);
        Texture2D    gAtlasTex  : register(t1);
        SamplerState gLinearSmp : register(s0);

        struct FullVSOut
        {
            float4 PosH : SV_POSITION;
            float2 UV   : TEXCOORD0;
        };

        FullVSOut VfxFullVS(uint vid : SV_VertexID)
        {
            FullVSOut o;
            float2 uv = float2((vid << 1) & 2, vid & 2);
            o.UV = uv;
            o.PosH = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float Noise2D(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = Hash21(i);
            float b = Hash21(i + float2(1, 0));
            float c = Hash21(i + float2(0, 1));
            float d = Hash21(i + float2(1, 1));
            return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
        }

        float DistToSegment(float2 p, float2 a, float2 b)
        {
            float2 pa = p - a, ba = b - a;
            float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5));
            return length(pa - ba * h);
        }

        // Crisp pinpoint sparkling anime starfield (zero blocky grid pixels!)
        float StarLayer(float2 p, float density, float thresh)
        {
            float2 g = p * density;
            float2 cell = floor(g);
            float2 f = frac(g) - 0.5;
            float rnd = Hash21(cell);
            if (rnd < thresh) return 0.0;
            float2 off = float2(Hash21(cell + 13.7) - 0.5, Hash21(cell + 29.3) - 0.5) * 0.52;
            float2 q = f - off;
            float core = exp(-length(q) * 20.0);
            float cross = exp(-abs(q.x) * 38.0) * exp(-abs(q.y) * 6.0)
                        + exp(-abs(q.y) * 38.0) * exp(-abs(q.x) * 6.0);
            return (core * 1.55 + cross * 0.42) * saturate((rnd - thresh) / max(0.01, 1.0 - thresh));
        }

        // ==================== Pass 1: Live-Screen Distortion, Dimension Split, 3D Parallax Portal, Domain & Beam ====================
        float4 VfxBackdropPS(FullVSOut i) : SV_TARGET
        {
            float t = gTimeParams.x;
            float aspect = gTimeParams.z;
            float impactFlash = gTimeParams.w;
            float2 origin = gOriginParams.xy;
            float2 parallax = gOriginParams.zw;
            float2 uv = i.UV;

            float2 deltaA = (uv - origin) * float2(aspect, 1.0);
            float distO = length(deltaA);
            float angO = atan2(deltaA.y, deltaA.x);

            float3 outRgb = float3(0.0, 0.0, 0.0);
            float outA = 0.0;

            // A. Full-Screen Cosmic / Crimson Domain Void behind 3D Voronoi Shatter Shards
            if (gResidueParams.w > 0.01)
            {
                float2 pUv = (uv - 0.5) * float2(aspect, 1.0) + parallax * 0.05;
                float starField = StarLayer(pUv + float2(t * 0.02, 0.0), 22.0, 0.78)
                                + StarLayer(pUv * 1.6 - float2(0.0, t * 0.015), 34.0, 0.84) * 0.85;
                float nebula = Noise2D(pUv * 3.8 + float2(t * 0.25, -t * 0.18)) * Noise2D(pUv * 7.5 - t * 0.35);
                float3 voidCol = lerp(float3(0.02, 0.025, 0.06), gColorPrimary.rgb * 0.55 + gColorSecondary.rgb * 0.35, saturate(nebula * 1.8));
                voidCol += (gColorPrimary.rgb + float3(0.75, 0.88, 1.0)) * starField;
                float ring = exp(-pow((distO - (0.28 + 0.18 * sin(t * 2.4))) * 10.0, 2.0));
                voidCol += gColorPrimary.rgb * ring * 0.85;
                outRgb = voidCol;
                outA = saturate(gResidueParams.w);
            }

            // B. Dimension Screen Split (real live desktop slides apart 48px along glowing cosmic katana rift!)
            if (gSplitParams.z > 0.0005 || gSplitParams.w > 0.01)
            {
                float2 dir = normalize(gSplitParams.xy + float2(1e-5, 0.0));
                float2 nrm = float2(-dir.y, dir.x);
                float signedDist = dot((uv - origin) * float2(aspect, 1.0), nrm);
                float halfGap = gSplitParams.z * 0.42;

                if (abs(signedDist) < halfGap)
                {
                    // Inside the torn dimension rift: swirling deep-space nebula + lightning arcs!
                    float2 rUv = uv * float2(aspect, 1.0) * 6.0 + parallax * 0.35 + float2(t * 0.8, -t * 0.6);
                    float n = Noise2D(rUv) * 0.6 + Noise2D(rUv * 2.3) * 0.4;
                    float edge = exp(-abs(abs(signedDist) - halfGap) * 140.0);
                    float3 riftCol = lerp(float3(0.03, 0.01, 0.08), gColorSecondary.rgb * 1.4, n) + (gColorPrimary.rgb + float3(1, 1, 1)) * edge * 2.2;
                    outRgb = lerp(outRgb, riftCol, 1.0);
                    outA = max(outA, 0.96);
                }
                else if (gSplitParams.z > 0.0005)
                {
                    // Real desktop texture displaced & shifted smoothly on either side of the cut!
                    float side = signedDist >= 0.0 ? 1.0 : -1.0;
                    float2 slideUv = uv - (dir * side * gSplitParams.z * 0.95 + nrm * side * halfGap * 0.35) / float2(aspect, 1.0);
                    float3 scrR = gScreenTex.Sample(gLinearSmp, saturate(slideUv + float2(gDistortParams.y, 0.0))).rgb;
                    float3 scrG = gScreenTex.Sample(gLinearSmp, saturate(slideUv)).rgb;
                    float3 scrB = gScreenTex.Sample(gLinearSmp, saturate(slideUv - float2(gDistortParams.y, 0.0))).rgb;
                    float3 shifted = float3(scrR.r, scrG.g, scrB.b);
                    float cutGlow = exp(-abs(abs(signedDist) - halfGap) * 75.0) * gSplitParams.w;
                    shifted += (gColorPrimary.rgb * 1.6 + float3(0.9, 0.95, 1.0)) * cutGlow;
                    float mask = saturate(gSplitParams.z * 26.0);
                    outRgb = lerp(outRgb, shifted, mask);
                    outA = max(outA, mask);
                }
                else
                {
                    // Pure luminous slash flash line even without full slide
                    float lineGlow = exp(-abs(signedDist) * 120.0) * gSplitParams.w;
                    float haloGlow = exp(-abs(signedDist) * 24.0) * gSplitParams.w * 0.45;
                    outRgb += (float3(1.0, 1.0, 1.0) * lineGlow + gColorPrimary.rgb * haloGlow) * 1.55;
                    outA = max(outA, saturate((lineGlow + haloGlow) * 0.85));
                }
            }

            // C. Screen-Space Gravitational Lensing / Shockwave Distortion (physically bends code & text on screen!)
            if (abs(gDistortParams.x) > 0.005 || gDistortParams.y > 0.0005)
            {
                float radius = 0.46;
                float lensMask = smoothstep(radius, 0.04, distO);
                if (lensMask > 0.005 || gDistortParams.y > 0.001)
                {
                    float swirl = gDistortParams.x * lensMask * 0.14;
                    float cs = cos(swirl * 3.2), sn = sin(swirl * 3.2);
                    float2 dNorm = deltaA / max(distO, 1e-4);
                    float2 bentDelta = float2(deltaA.x * cs - deltaA.y * sn, deltaA.x * sn + deltaA.y * cs);
                    bentDelta -= dNorm * (gDistortParams.x * lensMask * 0.075);
                    float2 sampleUv = saturate(origin + bentDelta / float2(aspect, 1.0));
                    float ca = gDistortParams.y * (0.4 + lensMask * 1.6);
                    float3 dCol;
                    dCol.r = gScreenTex.Sample(gLinearSmp, saturate(sampleUv + float2(ca, 0))).r;
                    dCol.g = gScreenTex.Sample(gLinearSmp, sampleUv).g;
                    dCol.b = gScreenTex.Sample(gLinearSmp, saturate(sampleUv - float2(ca, 0))).b;

                    // Bocchi 3D Glitch Pixelation Distortion!
                    if (gResidueParams.z > 0.01)
                    {
                        float2 qUv = floor(sampleUv * float2(48.0, 27.0)) / float2(48.0, 27.0);
                        float h = Hash21(qUv + floor(t * 24.0));
                        float2 gUv = saturate(sampleUv + float2((h - 0.5) * 0.08 * gResidueParams.z, 0.0));
                        dCol = lerp(dCol, gScreenTex.Sample(gLinearSmp, gUv).rgb * float3(1.15, 0.85, 1.2), gResidueParams.z * 0.72);
                    }

                    float blendM = max(lensMask * 0.92, saturate(gDistortParams.y * 42.0 + gResidueParams.z * 0.85));
                    outRgb = lerp(outRgb, dCol, blendM * (1.0 - outA * 0.65));
                    outA = max(outA, blendM * 0.95);
                }
            }

            // D. Depth-Aware 3D Parallax Spatial Portal Rift (Gojo Infinite Void / Kamui / Frieren Star Gate!)
            if (gColorSecondary.a > 0.01)
            {
                float pStr = gColorSecondary.a;
                float pRadius = 0.24 * pStr;
                float edgeNoise = (Noise2D(float2(angO * 4.0 + t * 2.2, distO * 10.0)) - 0.5) * 0.045;
                float rDist = distO + edgeNoise;
                if (rDist < pRadius + 0.07)
                {
                    float inside = smoothstep(pRadius + 0.015, pRadius - 0.025, rDist);
                    float rim = exp(-pow((rDist - pRadius) * 44.0, 2.0));
                    // 3D parallax multi-layer starfield & rotating vortex tunnels visible DEEP inside the desktop hole!
                    float2 layer1 = deltaA * 3.5 + parallax * 0.22;
                    float2 layer2 = deltaA * 7.5 + parallax * 0.48;
                    float vortex = sin(angO * 6.0 + distO * 28.0 - t * 6.5) * 0.5 + 0.5;
                    float stars1 = StarLayer(layer1, 7.5, 0.72) * 1.45;
                    float stars2 = StarLayer(layer2, 10.5, 0.78) * 1.65;
                    float3 depthCol = lerp(float3(0.01, 0.015, 0.05), gColorSecondary.rgb * 0.85, vortex * 0.65)
                                    + (gColorPrimary.rgb + float3(0.82, 0.92, 1.0)) * (stars1 + stars2);
                    float3 portalCol = depthCol * inside + (gColorPrimary.rgb * 2.2 + float3(1.0, 1.0, 1.0)) * rim;
                    float pa = saturate(inside * 0.96 + rim * 0.92);
                    outRgb = lerp(outRgb, portalCol, pa);
                    outA = max(outA, pa);
                }
            }

            // E. Domain Expansion Fullscreen Barrier + Vignette Pressure
            if (gColorPrimary.a > 0.01)
            {
                float dom = gColorPrimary.a;
                float edgeVig = smoothstep(0.25, 0.95, length((uv - 0.5) * float2(aspect, 1.0)));
                float waveRing = exp(-pow((distO - frac(t * 0.65) * 1.35) * 16.0, 2.0));
                float3 domCol = gColorPrimary.rgb * (edgeVig * 0.55 + waveRing * 0.95) * dom;
                outRgb += domCol;
                outA = max(outA, saturate((edgeVig * 0.52 + waveRing * 0.58) * dom));
            }

            // F. Mega Piercing Beam + 1.5s Molten Burn & Frost Crack Residue!
            if (gDistortParams.w > 0.01 || gResidueParams.x > 0.01)
            {
                float2 pA = uv * float2(aspect, 1.0);
                float2 aA = gBeamLine.xy * float2(aspect, 1.0);
                float2 bA = gBeamLine.zw * float2(aspect, 1.0);
                float dLine = DistToSegment(pA, aA, bA);
                float turb = (Noise2D(pA * 18.0 - float2(t * 8.0, 0.0)) - 0.5) * 0.018;

                if (gDistortParams.w > 0.01)
                {
                    float core = exp(-max(0.0, dLine + turb * 0.5) * 42.0) * gDistortParams.w;
                    float aura = exp(-max(0.0, dLine + turb) * 11.0) * gDistortParams.w;
                    float3 beamCol = float3(1.5, 1.5, 1.6) * core + gColorPrimary.rgb * 1.8 * aura;
                    outRgb += beamCol;
                    outA = max(outA, saturate(core * 0.98 + aura * 0.65));
                }

                if (gResidueParams.x > 0.01)
                {
                    // Cooling molten lava scar along the beam/slash trail (1.5s graceful afterglow!)
                    float scarNoise = Noise2D(pA * 26.0 + float2(1.7, 3.2));
                    float scar = exp(-max(0.0, dLine + (scarNoise - 0.5) * 0.025) * 34.0) * gResidueParams.x;
                    float3 lavaCol = lerp(float3(0.45, 0.05, 0.02), gColorPrimary.rgb * 1.9 + float3(1.0, 0.65, 0.2), saturate(scar * 1.5));
                    outRgb += lavaCol * scar;
                    outA = max(outA, saturate(scar * 0.82));
                }
            }

            // G. Extreme Frost Ice-Crust Overlay (Ao Bing / Emilia!)
            if (gResidueParams.y > 0.01)
            {
                float fAmt = gResidueParams.y;
                float vig = smoothstep(0.18, 0.88, length((uv - 0.5) * float2(aspect, 1.0)));
                float crystal = Noise2D(uv * float2(aspect, 1.0) * 24.0) * 0.5 + Noise2D(uv * 54.0) * 0.5;
                float frostMask = saturate(vig * (0.45 + crystal * 0.95) * fAmt);
                float3 frostCol = lerp(float3(0.55, 0.84, 1.0), float3(1.0, 1.0, 1.0), crystal);
                outRgb = lerp(outRgb, frostCol * 1.2, frostMask);
                outA = max(outA, frostMask * 0.78);
            }

            // H. Anime Radial Manga Speedlines + Impact Frame B&W High-Contrast Flash!
            if (gDistortParams.z > 0.01)
            {
                float spoke = pow(abs(sin(angO * 36.0 + Noise2D(float2(angO * 14.0, floor(t * 24.0))) * 4.5)), 12.0);
                float radialMask = smoothstep(0.18, 0.68, distO) * gDistortParams.z;
                float sl = spoke * radialMask;
                outRgb += lerp(gColorPrimary.rgb, float3(1.0, 1.0, 1.0), 0.75) * sl * 1.35;
                outA = max(outA, saturate(sl * 0.82));
            }

            if (impactFlash > 0.01)
            {
                // Authentic 1~2 frame Japanese anime Impact Frame (crisp inverted B&W high-contrast flash!)
                float3 scr = gScreenTex.Sample(gLinearSmp, uv).rgb;
                float luma = dot(scr, float3(0.299, 0.587, 0.114));
                float bw = step(0.46, 1.0 - luma);
                float3 impCol = lerp(float3(0.02, 0.02, 0.03), float3(1.0, 1.0, 1.0), bw);
                impCol = lerp(impCol, gColorPrimary.rgb * 1.6, 0.18);
                outRgb = lerp(outRgb, impCol, impactFlash);
                outA = max(outA, impactFlash * 0.94);
            }

            return float4(outRgb, saturate(outA));
        }

        // ==================== Pass 2: 3D Voronoi Screen Shatter & Safe Desktop File Rigid-Body Destruction ====================
        struct ShardVSIn
        {
            float3 Pos    : POSITION;     // xy = NDC (-1..+1), z = depth (0..1)
            float2 ScrUV  : TEXCOORD0;    // exact live desktop UV sampled from gScreenTex
            float4 Color  : COLOR0;       // rgb = edge glow / molten / ice / backdrop-hole color, a = alpha
            float4 FxData : TEXCOORD1;    // x = edgeFactor (1 on fracture rim), y = effectMode (0=glass, 1=holeFill, 2=blackFlame, 3=iceShatter, 4=kaitoCard), z = burnProgress (0..1), w = highlight
        };

        struct ShardPSIn
        {
            float4 PosH   : SV_POSITION;
            float2 ScrUV  : TEXCOORD0;
            float4 Color  : COLOR0;
            float4 FxData : TEXCOORD1;
        };

        ShardPSIn VfxShardVS(ShardVSIn v)
        {
            ShardPSIn o;
            o.PosH = float4(v.Pos.xy, saturate(v.Pos.z), 1.0);
            o.ScrUV = v.ScrUV;
            o.Color = v.Color;
            o.FxData = v.FxData;
            return o;
        }

        float4 VfxShardPS(ShardPSIn i) : SV_TARGET
        {
            int mode = (int)(i.FxData.y + 0.5);
            float alpha = saturate(i.Color.a);
            if (alpha < 0.005) discard;

            // Mode 1: Seamless surrounding-wallpaper hole filler right under a sliced/devoured desktop icon!
            if (mode == 1)
                return float4(i.Color.rgb, alpha);

            // Mode 4: Kaito Kid glowing calling card replacing a stolen icon
            if (mode == 4)
            {
                float2 cardUv = float2(0.75 + i.ScrUV.x * 0.25, 0.50 + i.ScrUV.y * 0.25); // Cell 11 (KaitoCard)
                float4 s = gAtlasTex.Sample(gLinearSmp, cardUv);
                return float4(s.rgb * i.Color.rgb * 1.4, s.a * alpha);
            }

            // Sample REAL live desktop / file icon pixels!
            float3 scr = gScreenTex.Sample(gLinearSmp, saturate(i.ScrUV)).rgb;
            float edge = saturate(i.FxData.x);
            float burn = saturate(i.FxData.z);
            float hi = saturate(i.FxData.w);

            if (mode == 2) // Amaterasu Black Flame / Molten Vaporization Dissolve!
            {
                float n = Noise2D(i.ScrUV * 34.0 + float2(gTimeParams.x * 2.2, -gTimeParams.x * 3.1));
                float cut = n - burn * 1.15;
                if (cut < 0.0) discard;
                float rimFire = smoothstep(0.24, 0.0, cut);
                float3 col = lerp(scr, i.Color.rgb * 2.2, rimFire);
                return float4(col, alpha);
            }

            if (mode == 3) // Extreme Ice Freeze & Crystal Shatter!
            {
                float crystal = Noise2D(i.ScrUV * 46.0);
                float3 iced = lerp(scr, float3(0.62, 0.88, 1.15) * (0.75 + crystal * 0.5), 0.55 + burn * 0.35);
                iced += float3(1.1, 1.3, 1.5) * pow(edge, 2.0) * 1.1;
                return float4(iced, alpha);
            }

            // Default Mode 0: Crisp 3D Glass Screen Shatter / Katana Cleave Slice with luminous beveled fracture rim!
            float3 col0 = scr * (1.0 + hi * 0.35);
            col0 += lerp(float3(1.0, 1.0, 1.0), i.Color.rgb, 0.55) * pow(edge, 2.2) * (0.85 + burn * 1.4);
            return float4(col0, alpha);
        }

        // ==================== Pass 3: GPU Instancing 3000+ Stylized Curl-Noise Particles ====================
        struct ParticleInst
        {
            float4 PosSizeRot : TEXCOORD0; // xy = NDC center, z = radiusNdc, w = rotRad
            float4 ColorHdr   : COLOR0;    // rgb = linear HDR tint, a = alpha
            float4 SpriteMeta : TEXCOORD1; // x = spriteCell (0..15), y = stretchX (1..5), z = stretchY, w = unused
        };

        struct PartPSIn
        {
            float4 PosH  : SV_POSITION;
            float2 UV    : TEXCOORD0;
            float4 Color : COLOR0;
        };

        PartPSIn VfxParticleVS(uint vid : SV_VertexID, ParticleInst inst)
        {
            static const float2 corners[6] = {
                float2(-1, -1), float2( 1, -1), float2( 1,  1),
                float2(-1, -1), float2( 1,  1), float2(-1,  1)
            };
            static const float2 uvs[6] = {
                float2(0, 1), float2(1, 1), float2(1, 0),
                float2(0, 1), float2(1, 0), float2(0, 0)
            };

            float2 c = corners[vid] * float2(inst.SpriteMeta.y, inst.SpriteMeta.z);
            float cs = cos(inst.PosSizeRot.w), sn = sin(inst.PosSizeRot.w);
            float2 rc = float2(c.x * cs - c.y * sn, c.x * sn + c.y * cs) * inst.PosSizeRot.z;
            rc.x /= max(gTimeParams.z, 0.5); // aspect-correct so particles are crisp circles/petals on 16:9!

            int cell = clamp((int)(inst.SpriteMeta.x + 0.5), 0, 15);
            float gx = (float)(cell & 3);
            float gy = (float)(cell >> 2);

            PartPSIn o;
            o.PosH = float4(inst.PosSizeRot.xy + rc, 0.0, 1.0);
            o.UV = (float2(gx, gy) + uvs[vid]) * 0.25;
            o.Color = inst.ColorHdr;
            return o;
        }

        float4 VfxParticlePS(PartPSIn i) : SV_TARGET
        {
            float4 tex = gAtlasTex.Sample(gLinearSmp, i.UV);
            float a = tex.a * i.Color.a;
            if (a < 0.004) discard;
            return float4(tex.rgb * i.Color.rgb, a);
        }

        // ==================== Pass 4: Half-Res HDR Bloom & Strict Premultiplied Alpha Composite ====================
        Texture2D gVfxScene : register(t0);
        Texture2D gVfxBloom : register(t1);

        cbuffer VfxPostCB : register(b1)
        {
            float4 gPostParams; // xy = texelDir, z = bloomStrength, w = bloomThreshold
        };

        float4 VfxBloomExtractPS(FullVSOut i) : SV_TARGET
        {
            float4 c = gVfxScene.Sample(gLinearSmp, i.UV);
            float peak = max(c.r, max(c.g, c.b));
            float knee = max(0.0, peak - gPostParams.w) / max(peak, 1e-4);
            return float4(c.rgb * knee * c.a, c.a * knee);
        }

        float4 VfxBloomBlurPS(FullVSOut i) : SV_TARGET
        {
            static const float w[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };
            float4 sum = gVfxScene.Sample(gLinearSmp, i.UV) * w[0];
            float2 stepUv = gPostParams.xy;
            [unroll]
            for (int k = 1; k < 5; k++)
            {
                sum += gVfxScene.Sample(gLinearSmp, i.UV + stepUv * k) * w[k];
                sum += gVfxScene.Sample(gLinearSmp, i.UV - stepUv * k) * w[k];
            }
            return sum;
        }

        float4 VfxCompositePS(FullVSOut i) : SV_TARGET
        {
            float4 sc = gVfxScene.Sample(gLinearSmp, i.UV);
            float4 bl = gVfxBloom.Sample(gLinearSmp, i.UV) * gPostParams.z;
            float a = saturate(sc.a);
            float3 straight = (a > 0.001) ? (sc.rgb / a) : float3(0, 0, 0);
            float3 tone = saturate((straight + bl.rgb * 0.45) / (1.0 + (straight + bl.rgb * 0.45) * 0.55));

            float blPeak = max(bl.r, max(bl.g, bl.b));
            float blAlpha = smoothstep(0.14, 1.15, blPeak) * 0.42 * (1.0 - a);
            float outA = saturate(a + blAlpha);
            if (outA < 0.003) return float4(0, 0, 0, 0);

            float3 blCol = (blPeak > 1e-4) ? saturate(bl.rgb / (1.0 + blPeak * 0.4)) : float3(1, 1, 1);
            float3 premul = tone * a + blCol * blAlpha;
            return float4(min(premul, outA.xxx), outA);
        }
        """;
}
