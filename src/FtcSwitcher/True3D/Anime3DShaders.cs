namespace FtcSwitcher.True3D;

/// <summary>
/// Next-Gen HLSL 5.0 shader library for FTC Switcher True 3D VRM Anime Companion &amp; Quota Artifacts:
/// - 128-Bone GPU Linear Blend Skinning (BoneCB b3) synced with VRM BlendShapes &amp; SpringBone physics
/// - Cached 512^2 PCF Soft Shadow Map + Window-Edge Soft Contact Shadow
/// - Mihoyo/Genshin-style SDF/Wrapped Anime Cel Shading + Warm Peach SSS Rim
/// - Serrated Anisotropic Kajiya-Kay Angel-Ring Hair Specular
/// - Dual-Layer Parallax Depth Crystal Eye Shader + Awakening Glow (Gojo Six Eyes / Sharingan)
/// - Live Desktop Ambient GI Color Synchronization (character blends naturally into real desktop lighting!)
/// - Super Mode Awakening Aura + Zero-VRAM Dash Afterimage / Shadow Clone Ghost Shader
/// - HDR Emissive Quota Artifacts + 3D Summoned Weapons + 3D Blade Ribbon Trails + WASAPI Music Pulse
/// - 64x64 GPU Alpha Silhouette Downsample Pass for &lt;0.001ms Pixel-Exact Click-Through
/// - Multi-Pass Gaussian HDR Bloom + Strict Zero-Fog Premultiplied-Alpha DirectComposition Composite
/// </summary>
internal static class Anime3DShaders
{
    public const string MainHlsl = """
        cbuffer FrameCB : register(b0)
        {
            float4x4 gWorld;
            float4x4 gViewProj;
            float4x4 gLightViewProj;
            float4   gCameraPos;          // xyz = cam pos, w = timeSec
            float4   gLightDir;           // xyz = key light dir (to light), w = renderStyle (0..5)
            float4   gRimColor;           // rgb = artifact rim color, w = quotaRatio (0..1)
            float4   gSkinShadowTint;     // rgb = warm/cool shadow tint, w = hairAngelStrength (0..1)
            float4   gParams;             // x = bloomStrength, y = outlineWidth, z = isThinking, w = metallicBoost
            float4   gArtifactColors[2];  // [0]=primary rgb + energyPulse, [1]=secondary rgb + hairPhysicsSwayX
            float4   gPhysicsParams;      // x = swayX, y = swayZ, z = wingFlap, w = hoverBounce
        };

        cbuffer MatCB : register(b2)
        {
            float4 gMatParams;   // x = alphaCutoff (-1=opaque, >0=mask cutoff, -2=blend), y = regionTag (0=Skin,1=Hair,2=Eye,3=Decal,4=Outfit,5=Other), z = tintStrength, w = hasTexture
            float4 gMatTint;     // rgb = optional user tint color, a = baseAlpha
            float4 gShadeTint;   // rgb = MToon shade color, a = outlineScale
        };

        cbuffer BoneCB : register(b3)
        {
            float4x4 gBones[128];
        };

        cbuffer EnvFXCB : register(b4)
        {
            float4 gDesktopGiColor; // rgb = live sampled desktop ambient linear color, a = GI strength (0..1)
            float4 gSuperAuraColor; // rgb = skill super-mode aura linear color, a = aura intensity (0..1.5)
            float4 gGhostParams;    // rgb = afterimage/clone tint linear color, a = ghost alpha (0 = normal entity)
            float4 gFlags;          // x = bottomFadeSpan (0=full-body crisp shoes, 0.08=bust soft), y = contactShadowAlpha, z = musicBeatPulse, w = skinningEnabled
            float4 gDawn; // wing spread, battle dress, contact, pixel height
        };

        Texture2D    gFaceTex   : register(t0);
        Texture2D    gShadowMap : register(t1);
        SamplerState gLinearSmp : register(s0);
        SamplerComparisonState gShadowSmp : register(s1);

        struct VSIn
        {
            float3 Pos         : POSITION;
            float3 Normal      : NORMAL;
            float2 UV          : TEXCOORD0;
            float4 Color       : COLOR0;
            float4 Meta        : TEXCOORD1;
            uint4  BoneIdx     : BLENDINDICES0;
            float4 BoneWeights : BLENDWEIGHT0;
        };

        struct PSIn
        {
            float4 PosH     : SV_POSITION;
            float3 WorldPos : TEXCOORD0;
            float3 NormalW  : TEXCOORD1;
            float2 UV       : TEXCOORD2;
            float4 Color    : COLOR0;
            float4 Meta     : TEXCOORD3;
            float4 ShadowH  : TEXCOORD4;
            float3 BindPos  : TEXCOORD5;
        };

        void ApplySkinning(VSIn v, out float3 outPos, out float3 outNrm)
        {
            float wSum = v.BoneWeights.x + v.BoneWeights.y + v.BoneWeights.z + v.BoneWeights.w;
            if (gFlags.w > 0.5 && wSum > 0.001)
            {
                float4 w = v.BoneWeights / wSum;
                uint i0 = min(v.BoneIdx.x, 127u);
                uint i1 = min(v.BoneIdx.y, 127u);
                uint i2 = min(v.BoneIdx.z, 127u);
                uint i3 = min(v.BoneIdx.w, 127u);

                float4 p4 = float4(v.Pos, 1.0);
                float3 p = mul(p4, gBones[i0]).xyz * w.x
                         + mul(p4, gBones[i1]).xyz * w.y
                         + mul(p4, gBones[i2]).xyz * w.z
                         + mul(p4, gBones[i3]).xyz * w.w;

                float3 n = mul(v.Normal, (float3x3)gBones[i0]) * w.x
                         + mul(v.Normal, (float3x3)gBones[i1]) * w.y
                         + mul(v.Normal, (float3x3)gBones[i2]) * w.z
                         + mul(v.Normal, (float3x3)gBones[i3]) * w.w;

                outPos = p;
                float nl = length(n);
                outNrm = (nl > 1e-5) ? (n / nl) : v.Normal;
            }
            else
            {
                outPos = v.Pos;
                outNrm = v.Normal;
            }
        }

        float3 ApplyDynamicPose(float3 p, float4 meta, float4 alternate, float2 uv)
        {
            int grp = (int)(meta.y + 0.5);
            float w = meta.z;
            float t = gCameraPos.w;

            if (meta.x == 9.0)
            {
                float tier = meta.z;
                float u = saturate((gDawn.x-.055*tier)/(1.0-.055*tier));
                float spread = smoothstep(0.,1.,u) + .04*sin(u*3.14159)*uv.y;
                p = lerp(p,alternate.xyz,saturate(spread));
                float radius = max(0.0,abs(p.x)-.14);
                float pulse = sin(t*2.4-tier*.59 - radius*1.8 + grp*.17);
                p.y += radius*(pulse*.027 + gPhysicsParams.z*.056);
                p.z -= radius*radius*.07*(pulse+gPhysicsParams.z);
                return p + float3(0,gPhysicsParams.w,0);
            }
            if (grp == 1) // Procedural flowing hair spring lag
            {
                float bend = w * w;
                float idleBreath = sin(t * 2.1 + p.x * 4.5) * 0.012 * bend;
                p.x += (gPhysicsParams.x * 0.22 + idleBreath) * bend;
                p.z += (gPhysicsParams.y * 0.18 + cos(t * 1.7 + p.y * 3.0) * 0.008) * bend;
                p.y += abs(gPhysicsParams.x) * 0.03 * bend;
            }
            else if (grp == 2 || grp == 3) // Articulated 3D Wings Left (2) / Right (3) + Music Beat Flap!
            {
                float signX = (grp == 2) ? -1.0 : 1.0;
                float beatBoost = 1.0 + gFlags.z * 0.65;
                float flapAngle = gPhysicsParams.z * (0.14 + 0.12 * gParams.z) * beatBoost * signX;
                float dist = max(0.0, abs(p.x) - 0.10);
                float c = cos(flapAngle * dist);
                float s = sin(flapAngle * dist);
                float rx = p.x * c - p.z * s;
                float rz = p.x * s + p.z * c;
                p.x = rx;
                p.z = rz;
                p.y += sin(t * 2.4 + dist * 2.5) * 0.014 * dist;
            }
            else if (grp == 4) // Floating swords / orbiting halos / celestial rings gentle levitation
            {
                float phase = w * 6.28318;
                p.y += sin(t * (2.2 + gParams.z * 2.0) + phase) * (0.018 + gFlags.z * 0.014);
            }
            else if (grp == 5) // Ahoge spring bounce
            {
                float bend = w * w;
                p.x += (gPhysicsParams.x * 0.35 + sin(t * 3.4) * 0.018) * bend;
                p.z += gPhysicsParams.y * 0.25 * bend;
            }
            p.y += gPhysicsParams.w;
            return p;
        }

        // ==================== Shadow Pass ====================
        float4 ShadowVS(VSIn v) : SV_POSITION
        {
            float3 sp, sn;
            ApplySkinning(v, sp, sn);
            float3 posL = ApplyDynamicPose(sp, v.Meta, v.Color, v.UV);
            float4 wp = mul(float4(posL, 1.0), gWorld);
            return mul(wp, gLightViewProj);
        }

        // ==================== Main Character, Weapon & Artifact Pass ====================
        PSIn MainVS(VSIn v)
        {
            PSIn o;
            float3 sp, sn;
            ApplySkinning(v, sp, sn);
            float3 posL = ApplyDynamicPose(sp, v.Meta, v.Color, v.UV);
            float4 wp = mul(float4(posL, 1.0), gWorld);
            o.WorldPos = wp.xyz;
            o.BindPos = v.Pos;
            o.PosH = mul(wp, gViewProj);
            o.NormalW = normalize(mul(sn, (float3x3)gWorld));
            o.UV = v.UV;
            o.Color = v.Color;
            o.Meta = v.Meta;
            o.ShadowH = mul(wp, gLightViewProj);
            return o;
        }

        float SamplePcfShadow(float4 shadowH)
        {
            float3 proj = shadowH.xyz / max(shadowH.w, 1e-5);
            float2 uv = proj.xy * float2(0.5, -0.5) + 0.5;
            if (uv.x <= 0.01 || uv.x >= 0.99 || uv.y <= 0.01 || uv.y >= 0.99 || proj.z > 1.0)
                return 1.0;

            float texel = 1.0 / 512.0;
            float depth = proj.z - 0.0028;
            float sum = 0.0;
            [unroll]
            for (int dy = -1; dy <= 1; dy++)
            {
                [unroll]
                for (int dx = -1; dx <= 1; dx++)
                {
                    sum += gShadowMap.SampleCmpLevelZero(gShadowSmp, uv + float2(dx, dy) * texel, depth);
                }
            }
            return lerp(0.58, 1.0, sum / 9.0);
        }

        float4 MainPS(PSIn i) : SV_TARGET
        {
            int matType = (int)(i.Meta.x + 0.5);
            int style = (int)(gLightDir.w + 0.5);
            float3 N = normalize(i.NormalW);
            float3 V = normalize(gCameraPos.xyz - i.WorldPos);
            float3 L = normalize(gLightDir.xyz);
            float3 H = normalize(L + V);
            float ao = saturate(i.Color.a);
            float shadow = SamplePcfShadow(i.ShadowH);

            if (matType == 9)
            {
                float x=i.UV.x, u=i.UV.y;
                float barbs = .5+.5*sin(105*u - 7*abs(x));
                float lum = saturate(.43 + .35*u + .13*x + .055*i.Meta.w + .022*barbs);
                float3 col = lerp(float3(.08,.18,.38),float3(1.06,1.01,.88),lum*lum);
                float border = smoothstep(.91,.997,abs(x));
                col *= 1 - border*.52;
                float spine = (1.-smoothstep(.009,.06,abs(x))) * (1.-smoothstep(.45,.94,u));
                float energy = smoothstep(i.Color.a-.025,i.Color.a+.025,gRimColor.w);
                float3 vein = lerp(float3(.74,.43,.135),float3(1.30,.93,.38),energy);
                col = lerp(col,vein,spine*.72);
                col += float3(.06,.63,.8)*energy*(.46*spine+.29*smoothstep(.65,1.,u)+.044);
                col += float3(.23,.14,.04)*gDawn.y*(.21+.79*border);
                return float4(col,1);
            }

            // -------- Material 8: Soft Window-Edge / Ground Contact Shadow Disc --------
            if (matType == 8)
            {
                float2 d = i.UV - float2(0.5, 0.5);
                float radial = saturate(1.0 - dot(d, d) * 4.0);
                float a = radial * radial * gFlags.y;
                if (a < 0.004) discard;
                return float4(0.04, 0.05, 0.10, a);
            }

            // -------- Zero-VRAM Afterimage / Shadow Clone Ghost Mode --------
            if (gGhostParams.a > 0.01)
            {
                float fresG = pow(1.0 - saturate(abs(dot(N, V))), 2.1);
                float scan = 0.78 + 0.22 * sin(i.WorldPos.y * 42.0 - gCameraPos.w * 12.0);
                float3 ghostCol = lerp(gGhostParams.rgb * 0.55, gGhostParams.rgb * 2.1 + float3(0.45, 0.45, 0.55), fresG) * scan;
                float ghostA = saturate((0.26 + fresG * 0.74) * gGhostParams.a);
                return float4(ghostCol, ghostA);
            }

            // -------- Material 4: HDR Emissive Quota Artifact, Weapons & 3D Blade Ribbon Trail --------
            if (matType == 4)
            {
                float quota = saturate(gRimColor.w);
                float orderVal = saturate(i.UV.y);
                float activeEdge = smoothstep(quota + 0.025, quota - 0.035, orderVal);
                float wave = 0.5 + 0.5 * sin(orderVal * 16.0 - gCameraPos.w * (3.6 + gParams.z * 4.2 + gFlags.z * 5.0));
                float fresnel = pow(1.0 - saturate(abs(dot(N, V))), 2.2);

                float3 colA = gArtifactColors[0].rgb;
                float3 colB = gArtifactColors[1].rgb;
                float3 gradCol = lerp(colA, colB, saturate(i.UV.x * 0.7 + orderVal * 0.5));
                float3 baseEnergy = lerp(gradCol * i.Color.rgb * 1.15, float3(1.0, 1.0, 1.0), fresnel * 0.45 + wave * 0.16);

                float3 unlitCol = gradCol * 0.24 + float3(0.08, 0.10, 0.16);
                float musicBoost = gFlags.z * 0.48 + gSuperAuraColor.a * 0.35;
                float pulse = 1.0 + gArtifactColors[0].w * 0.55 + gParams.z * (0.18 + 0.18 * wave) + musicBoost;
                float hdrBoost = lerp(0.32, (1.78 + fresnel * 0.95) * pulse, activeEdge);
                float3 finalCol = lerp(unlitCol, baseEnergy, activeEdge) * hdrBoost;

                float frontier = exp(-pow((orderVal - quota) * 26.0, 2.0)) * step(0.02, quota) * step(quota, 0.99);
                finalCol += float3(1.5, 1.5, 1.65) * frontier;

                float alpha = lerp(0.34 + fresnel * 0.28, saturate(0.84 + fresnel * 0.16), activeEdge) * saturate(i.Color.a);
                if (i.Meta.w > 0.5) alpha = lerp(0.45, 0.96, activeEdge) * saturate(i.Color.a);
                return float4(finalCol, alpha);
            }

            // -------- Base Albedo Resolution --------
            float3 albedo = i.Color.rgb;
            float faceGloss = 0.0;
            float faceEmissive = 0.0;

            if (matType == 0 && i.UV.x >= 0.0 && i.UV.x <= 1.0 && i.UV.y >= 0.0 && i.UV.y <= 1.0)
            {
                float4 tex = gFaceTex.Sample(gLinearSmp, i.UV);
                float3 texLin = pow(max(tex.rgb, 0.0), 2.2);
                albedo = lerp(albedo, texLin, tex.a);
                float lum = dot(tex.rgb, float3(0.299, 0.587, 0.114));
                faceGloss = tex.a * smoothstep(0.68, 0.95, lum) * 0.55;
                faceEmissive = tex.a * smoothstep(0.86, 0.99, lum) * 0.22;
            }
            else if (matType == 7) // Next-Gen VRM / glTF 2.0 PBR + Mihoyo Cel + Parallax Eye + Desktop GI Path!
            {
                int reg = (int)(gMatParams.y + 0.5);
                float2 sampleUv = i.UV;

                // Dual-layer Parallax Crystal Eye depth offset (subtle iris concavity when orbiting/zooming!)
                if (reg == 2 && gMatParams.w > 0.5)
                {
                    float3 tangentX = normalize(cross(float3(0.0, 1.0, 0.0), N) + float3(1e-4, 0.0, 0.0));
                    float3 tangentY = cross(N, tangentX);
                    float2 parallax = float2(dot(V, tangentX), dot(V, tangentY)) * 0.002;
                    sampleUv = saturate(i.UV - parallax);
                }

                float4 tex = (gMatParams.w > 0.5) ? gFaceTex.Sample(gLinearSmp, sampleUv) : float4(1.0, 1.0, 1.0, 1.0);
                float alpha = tex.a * gMatTint.a;
                if (gMatParams.x > 0.0 && alpha < gMatParams.x) discard;
                if (gMatParams.x < -1.5 && alpha < 0.025) discard;

                float3 texLin = pow(max(tex.rgb, 0.0), 2.2) * i.Color.rgb;
                if (gMatParams.z > 0.01)
                {
                    float luma = max(0.05, dot(texLin, float3(0.299, 0.587, 0.114)));
                    float3 tinted = gMatTint.rgb * (luma * 1.45);
                    texLin = lerp(texLin, tinted, saturate(gMatParams.z));
                }
                if(reg==4 && gDawn.y>0) {
                    float navy = 1.-smoothstep(.045,.28,texLin.r);
                    float3 steel = texLin*float3(.29,.71,1.24)+float3(.003,.013,.026);
                    float3 satin = texLin*float3(1.0,.88,.68);
                    float stripe = 1-smoothstep(.003,.014,abs(i.BindPos.y+1.044+.23*abs(i.BindPos.x)));
                    texLin=lerp(texLin,lerp(lerp(satin,steel,navy),float3(.88,.51,.17),stripe*navy),gDawn.y);
                }
                albedo = texLin;

                float NdotL2 = dot(N, L);
                float halfL2 = NdotL2 * 0.5 + 0.5;
                float fres2 = pow(1.0 - saturate(abs(dot(N, V))), 3.0);

                if (style == 5)
                {
                    float scan = 0.72 + 0.28 * sin(i.WorldPos.y * 58.0 - gCameraPos.w * 5.0);
                    float3 holo = lerp(albedo * 0.35, gRimColor.rgb * 1.45, saturate(fres2 * 1.15 + 0.25)) * scan;
                    return float4(holo, saturate((0.66 + fres2 * 0.34) * alpha));
                }

                // Eyes & Facial Lineart: crystal clarity + gem catchlight + Super-Mode Awakening Glow!
                if (reg == 2 || reg == 3)
                {
                    float eyeLit = lerp(0.88, 1.06, halfL2);
                    float3 eyeCol = albedo * eyeLit + albedo * (reg == 2 ? 0.10 : 0.04);
                    if (reg == 2)
                    {
                        float gemSpark = pow(saturate(dot(N, H)), 70.0) * 0.066;
                        eyeCol += float3(1.0, 0.99, 1.0) * gemSpark;
                        if (gSuperAuraColor.a > 0.25)
                        {
                            // Awakening Six-Eyes / Sharingan luminous iris flare during Ultimate Skill!
                            eyeCol += gSuperAuraColor.rgb * (gSuperAuraColor.a * 0.20);
                        }
                    }
                    float outA = (gMatParams.x < -1.5) ? alpha : 1.0;
                    return float4(eyeCol, outA);
                }

                float lf2;
                float sss2 = 0.0;
                if (reg == 0) // Skin / Face: ultra-clean Genshin SDF wrapped shading + warm peach SSS rim!
                {
                    float wr = saturate(NdotL2 * 0.55 + 0.58) * lerp(0.90, 1.0, shadow);
                    lf2 = .22+.78*smoothstep(.43,.49,wr);
                    sss2 = exp(-pow((wr - 0.44) * 8.5, 2.0)) * 0.26 + fres2 * 0.16;
                }
                else if (reg == 1) // Hair: crisp cel ramp + Serrated Kajiya-Kay Angel Ring!
                {
                    float wr = saturate(NdotL2 * 0.58 + 0.50) * lerp(0.82, 1.0, shadow);
                    lf2=.72*smoothstep(.38,.43,wr)+.28*smoothstep(.65,.69,wr);
                }
                else // Outfit / Accessories
                {
                    float wr = saturate(NdotL2 * 0.60 + 0.48) * lerp(0.76, 1.0, shadow);
                    lf2=.69*smoothstep(.33,.39,wr)+.31*smoothstep(.67,.72,wr);
                }

                if (style == 1) lf2 = lerp(halfL2 * lerp(0.82, 1.0, shadow), lf2, 0.42);
                else if (style == 2) lf2 = lerp(saturate(halfL2 * 1.08), lf2, 0.35);
                else if (style == 4) lf2 = smoothstep(0.38, 0.45, halfL2 * shadow);

                float3 mtoonShade = lerp(gShadeTint.rgb, gSkinShadowTint.rgb, reg == 0 ? 0.55 : 0.15);
                float3 shCol = albedo * clamp(mtoonShade, float3(0.42, 0.42, 0.48), float3(0.95, 0.92, 0.95));
                float3 litCol = albedo * float3(1.03, 1.01, 0.99);
                if (style == 0) {
                    shCol = albedo*(reg == 0 ? float3(.86,.52,.50) : float3(.40,.46,.65));
                    if (reg == 0) litCol *= float3(.97,.93,.94);
                }
                float3 outRgb = lerp(shCol, litCol, lf2);

                if (reg == 0)
                    outRgb += float3(0.24, 0.08, 0.05) * sss2 * albedo;

                if (reg == 1)
                {
                    float h = dot(N,H) + .042*sin(56*i.UV.x + 5*i.WorldPos.y);
                    float ring = smoothstep(.76,.78,h)*(1-smoothstep(.835,.85,h));
                    float broken = smoothstep(.05,.48,sin(i.UV.x*45 + i.WorldPos.x*8));
                    outRgb += float3(.042,.058,.082) * ring * (.33+.67*broken)*gSkinShadowTint.w;
                }

                float NdotH2 = saturate(dot(N, H));
                float spAmp2 = (style == 2) ? 0.24 : (reg == 4 || reg == 5 ? .004 + gParams.w*.032 : .005);
                outRgb += float3(1.0, 0.99, 0.98) * pow(NdotH2, style == 2 ? 32.0 : 22.0) * spAmp2 * shadow;

                // Subtle Quota Artifact Rim Backlight wrapping the 3D character!
                float rimStr2 = (style == 3) ? 1.05 : (reg == 0 ? 0.027 : 0.065);
                outRgb += gRimColor.rgb * fres2 * rimStr2 * saturate(N.y * 0.45 + 0.65) * (0.55 + 0.45 * gRimColor.w);

                // Live Desktop Ambient GI Color Synchronization (real screen bounce & rim so she lives in your desktop!)
                if (gDesktopGiColor.a > 0.01)
                {
                    float giStr = gDesktopGiColor.a;
                    float giBounce = (0.30 + 0.70 * fres2) * (reg == 0 ? 0.14 : 0.24) * giStr;
                    outRgb += gDesktopGiColor.rgb * lerp(albedo, float3(1.0, 1.0, 1.0), 0.35) * giBounce;
                }

                // Super-Mode Skill Awakening Aura (rising anime ki flame rim + HDR hair/shoulder surge!)
                if (gSuperAuraColor.a > 0.01)
                {
                    float kiWave = 0.65 + 0.35 * sin(i.WorldPos.y * 22.0 - gCameraPos.w * 18.0 + i.WorldPos.x * 11.0);
                    float kiRim = pow(1.0 - saturate(abs(dot(N, V))), 2.0) * kiWave * gSuperAuraColor.a;
                    float hairBoost = (reg == 1) ? 1.45 : 0.85;
                    outRgb += gSuperAuraColor.rgb * kiRim * hairBoost * .39;
                }

                // Warm subtle hemisphere + gentle camera-facing fill so 180° back view stays rich, clean & luminous
                float3 hemi2 = lerp(float3(0.08, 0.09, 0.12), float3(0.12, 0.13, 0.16), N.y * 0.5 + 0.5);
                float camFill = saturate(dot(N, V)) * 0.05;
                outRgb += albedo * (hemi2 * 0.40 + camFill);

                if (style == 4)
                {
                    float inkEdge = smoothstep(0.28, 0.12, saturate(abs(dot(N, V))));
                    outRgb = lerp(outRgb, float3(0.10, 0.11, 0.15), inkEdge * 0.72);
                }

                float finalA = (gMatParams.x < -1.5) ? alpha : 1.0;
                return float4(outRgb, finalA);
            }

            float NdotL = dot(N, L);
            float halfLambert = NdotL * 0.5 + 0.5;
            float fresnel = pow(1.0 - saturate(dot(N, V)), 3.0);

            // -------- Style 5: Hologram Mesh Mode --------
            if (style == 5)
            {
                float scan = 0.72 + 0.28 * sin(i.WorldPos.y * 58.0 - gCameraPos.w * 5.0);
                float3 holo = lerp(albedo * 0.35, gRimColor.rgb * 1.45, saturate(fresnel * 1.15 + 0.25)) * scan;
                return float4(holo, saturate(0.66 + fresnel * 0.34));
            }

            // -------- Procedural Fallback / Weapons / Metal Anime Cel Shading --------
            float litFactor;
            float sssBand = 0.0;
            if (matType == 0)
            {
                float wrapped = saturate(NdotL * 0.62 + 0.52) * lerp(0.84, 1.0, shadow);
                litFactor = smoothstep(0.36, 0.54, wrapped);
                sssBand = exp(-pow((wrapped - 0.44) * 9.0, 2.0)) * 0.28;
            }
            else if (matType == 1)
            {
                float wrapped = saturate(NdotL * 0.58 + 0.46) * lerp(0.76, 1.0, shadow);
                litFactor = smoothstep(0.34, 0.52, wrapped);
            }
            else
            {
                float wrapped = saturate(NdotL * 0.60 + 0.44) * shadow;
                litFactor = smoothstep(0.32, 0.56, wrapped);
            }

            if (style == 1) litFactor = lerp(halfLambert * shadow, litFactor, 0.42);
            else if (style == 2) litFactor = lerp(saturate(halfLambert * 1.08), litFactor, 0.35);
            else if (style == 4) litFactor = smoothstep(0.38, 0.44, halfLambert * shadow);

            float3 coolShadow = albedo * lerp(float3(0.62, 0.64, 0.76), gSkinShadowTint.rgb, matType == 0 ? 0.75 : 0.35);
            float3 warmLight = albedo * float3(1.03, 1.01, 0.99);
            float3 shaded = lerp(coolShadow, warmLight, litFactor) * lerp(0.78, 1.0, ao);

            if (matType == 0)
                shaded += float3(0.24, 0.08, 0.05) * sssBand * albedo;

            if (matType == 1)
            {
                float3 T = normalize(cross(N, float3(1.0, 0.0, 0.0)));
                float TdotH = dot(T, H);
                float sinTH = sqrt(max(0.0, 1.0 - TdotH * TdotH));
                float angelBand = pow(sinTH, 26.0) * smoothstep(0.15, 0.85, sin(i.UV.y * 3.14159));
                float secondaryBand = pow(sinTH, 9.0) * 0.22;
                float hairHiStr = gSkinShadowTint.w * (style == 2 ? 1.25 : 1.0);
                shaded += lerp(albedo, float3(1.0, 1.0, 1.0), 0.72) * (angelBand * 0.55 + secondaryBand) * hairHiStr * shadow;
            }

            float specPower = (matType == 3 || matType == 5) ? 48.0 : (style == 2 ? 36.0 : 20.0);
            float specAmp = (matType == 3 || matType == 5) ? (0.68 + gParams.w * 0.45)
                          : (matType == 0 ? (0.05 + faceGloss * 0.45)
                          : (matType == 2 ? (style == 2 ? 0.24 : 0.05) : (style == 2 ? 0.38 : 0.12)));
            float NdotH = saturate(dot(N, H));
            float spec = pow(NdotH, specPower) * specAmp * shadow;
            float3 specCol = (matType == 3 || matType == 5) ? lerp(albedo, float3(1.0, 0.98, 0.94), 0.55) : float3(1.0, 0.99, 0.98);
            shaded += specCol * spec;

            if (matType == 6)
            {
                float3 glassCol = lerp(albedo * 0.65, float3(1.0, 1.0, 1.0), fresnel * 0.65) + specCol * spec * 1.4;
                return float4(glassCol, saturate(0.28 + fresnel * 0.48));
            }

            float rimStrength = (style == 3) ? 1.15 : (matType == 0 ? 0.34 : 0.56);
            float upperBias = saturate(N.y * 0.45 + 0.65);
            shaded += gRimColor.rgb * fresnel * rimStrength * upperBias * (0.65 + 0.35 * gRimColor.w);

            if (gDesktopGiColor.a > 0.01)
                shaded += gDesktopGiColor.rgb * albedo * (0.14 + 0.30 * fresnel) * gDesktopGiColor.a;

            if (gSuperAuraColor.a > 0.01)
                shaded += gSuperAuraColor.rgb * fresnel * gSuperAuraColor.a * 1.4;

            float3 hemi = lerp(float3(0.08, 0.09, 0.13), float3(0.12, 0.14, 0.18), N.y * 0.5 + 0.5);
            shaded += albedo * hemi * 0.45 + albedo * faceEmissive;

            if (style == 4)
            {
                float inkEdge = smoothstep(0.28, 0.12, saturate(dot(N, V)));
                shaded = lerp(shaded, float3(0.10, 0.11, 0.15), inkEdge * 0.72);
            }

            return float4(shaded, 1.0);
        }

        // ==================== Inverted-Hull Tinted Anime Ink Outline ====================
        struct OutPSIn
        {
            float4 PosH  : SV_POSITION;
            float3 Color : COLOR0;
        };

        OutPSIn OutlineVS(VSIn v)
        {
            OutPSIn o;
            float3 sp, sn;
            ApplySkinning(v, sp, sn);
            float3 posL = ApplyDynamicPose(sp, v.Meta, v.Color, v.UV);
            int matType = (int)(v.Meta.x + 0.5);
            float width = (matType == 4 || matType == 6 || matType == 8 || matType == 9) ? 0.0
                        : (matType == 7 ? (gParams.y * gShadeTint.a)
                        : gParams.y * (matType == 0 ? 0.68 : (matType == 1 ? 0.52 : 0.88)));
            float4 wp = mul(float4(posL, 1.0), gWorld);
            float3 nw = normalize(mul(sn, (float3x3)gWorld));
            float z = abs(mul(wp,gViewProj).w);
            width *= clamp(z*245.0/max(gDawn.w,1),.62,3.0);
            wp.xyz += nw * width;
            o.PosH = mul(wp, gViewProj);
            o.Color = matType == 7 ? (gMatParams.y == 0 ? float3(.13,.045,.055) : float3(.015,.012,.036))
                    : (matType==9 ? float3(.16,.22,.34) : v.Color.rgb * float3(0.21, 0.18, 0.26));
            return o;
        }

        float4 OutlinePS(OutPSIn i) : SV_TARGET
        {
            return float4(i.Color, 1.0);
        }

        // ==================== Fullscreen Triangle + HDR Bloom + Alpha Silhouette + Premultiplied Composite ====================
        struct FullVSOut
        {
            float4 PosH : SV_POSITION;
            float2 UV   : TEXCOORD0;
        };

        FullVSOut FullscreenVS(uint vid : SV_VertexID)
        {
            FullVSOut o;
            float2 uv = float2((vid << 1) & 2, vid & 2);
            o.UV = uv;
            o.PosH = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }

        Texture2D gSceneTex : register(t0);
        Texture2D gBloomTex : register(t1);

        cbuffer PostCB : register(b1)
        {
            float4 gTexelDir;     // xy = blur direction * texelSize, z = bloomStrength, w = bloomThreshold
            float4 gBgTint;       // rgb = optional studio backdrop color, a = backdropAlpha (0 for transparent desktop!)
        };

        float4 BloomExtractPS(FullVSOut i) : SV_TARGET
        {
            float4 c = gSceneTex.Sample(gLinearSmp, i.UV);
            float bright = max(c.r, max(c.g, c.b));
            float thresh = gTexelDir.w;
            float knee = max(0.0, bright - thresh) / max(bright, 1e-4);
            return float4(c.rgb * knee * c.a, c.a * knee);
        }

        float4 BloomBlurPS(FullVSOut i) : SV_TARGET
        {
            static const float weights[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };
            float4 sum = gSceneTex.Sample(gLinearSmp, i.UV) * weights[0];
            float2 stepUv = gTexelDir.xy;
            [unroll]
            for (int k = 1; k < 5; k++)
            {
                sum += gSceneTex.Sample(gLinearSmp, i.UV + stepUv * k) * weights[k];
                sum += gSceneTex.Sample(gLinearSmp, i.UV - stepUv * k) * weights[k];
            }
            return sum;
        }

        // Ultra-fast 64x64 Alpha Silhouette Mask downsample (only 4 KB CPU readback for <0.001ms click-through!)
        float4 AlphaMask64PS(FullVSOut i) : SV_TARGET
        {
            float2 t = gTexelDir.xy;
            float a0 = gSceneTex.Sample(gLinearSmp, i.UV).a;
            float a1 = gSceneTex.Sample(gLinearSmp, i.UV + float2(t.x, 0.0)).a;
            float a2 = gSceneTex.Sample(gLinearSmp, i.UV - float2(t.x, 0.0)).a;
            float a3 = gSceneTex.Sample(gLinearSmp, i.UV + float2(0.0, t.y)).a;
            float a4 = gSceneTex.Sample(gLinearSmp, i.UV - float2(0.0, t.y)).a;
            float m = max(a0, max(max(a1, a2), max(a3, a4)));
            return float4(m, m, m, m);
        }

        float3 ToneMapAnimeFilmic(float3 x)
        {
            float3 a = x * (x * 2.51 + 0.03);
            float3 b = x * (x * 2.43 + 0.59) + 0.14;
            return saturate(a / b);
        }

        float4 FinalCompositePS(FullVSOut i) : SV_TARGET
        {
            float4 scene = gSceneTex.Sample(gLinearSmp, i.UV);
            float4 bloom = gBloomTex.Sample(gLinearSmp, i.UV) * gTexelDir.z;

            float a = saturate(scene.a);
            float3 straightLin = (a > 0.001) ? (scene.rgb / a) : float3(0.0, 0.0, 0.0);
            float3 charLdr = pow(max(ToneMapAnimeFilmic((straightLin + bloom.rgb * 0.42) * 0.96), 0.0), 1.0 / 2.2);

            if (gBgTint.a > 0.01)
            {
                float3 bloomLdr = pow(max(ToneMapAnimeFilmic(bloom.rgb * 0.90), 0.0), 1.0 / 2.2);
                float3 comp = lerp(gBgTint.rgb, charLdr, a) + bloomLdr * (1.0 - a * 0.65);
                return float4(saturate(comp), 1.0);
            }

            // Desktop DirectComposition / Layered Window (strict valid Premultiplied Alpha, ZERO square fog!)
            float bloomPeak = max(bloom.r, max(bloom.g, bloom.b));
            float glowMask = smoothstep(0.32, 1.35, bloomPeak);
            float2 edgeDist = min(i.UV, 1.0 - i.UV);
            float glowEdgeFade = smoothstep(0.0, 0.14, min(edgeDist.x, edgeDist.y));
            float bloomAlpha = glowMask * glowEdgeFade * 0.28 * (1.0 - a);

            // Softly feather bottom ONLY in bust mode (gFlags.x > 0); full-body shoes stay 100% razor crisp!
            float bottomFade = (gFlags.x > 0.001) ? smoothstep(0.0, gFlags.x, 1.0 - i.UV.y) : 1.0;
            float charAlpha = a * bottomFade;
            float outAlpha = saturate(charAlpha + bloomAlpha);
            if (outAlpha < 0.004)
                return float4(0.0, 0.0, 0.0, 0.0);

            float3 bloomHue = (bloomPeak > 1e-4) ? (bloom.rgb / bloomPeak) : float3(1.0, 1.0, 1.0);
            float3 luminousGlow = lerp(pow(max(bloomHue, 0.0), 1.0 / 2.2), float3(1.0, 1.0, 1.0), 0.55);
            // A cool reflected rim keeps fine dark hair & the uniform legible on light desktops.
            charLdr = max(charLdr,float3(.07,.135,.255)*(1-smoothstep(.28,.56,charAlpha)));
            float3 premulRgb = charLdr * charAlpha + luminousGlow * bloomAlpha;
            return float4(min(premulRgb, outAlpha.xxx), outAlpha);
        }
        """;
}
