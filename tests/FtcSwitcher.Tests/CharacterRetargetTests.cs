using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class CharacterRetargetTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("CHARACTER_RETARGET_AUDIT_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"CHARACTER_RETARGET_AUDIT_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        TestBuiltInVrmBoneCompactionAndCapabilityAudit();
        TestSyntheticBonePaletteOverflowAndCompaction();
        TestSyntheticCapabilityTiersAndDegradation();
        TestRestPoseDeltaRetargetingAcrossAxesAndFacing();
        TestHipHeightScalingAndInPlaceRootSeparation();
        TestShortestArcResamplingAndPreservedTimestamps();
        TestCrossProportionStanceFootDriftAndRealVrms();
        TestFiveLayerPoseBlenderConflictRules();
    }

    private static string ResolveModelsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir.FullName, "assets", "models");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Sendagaya_Shibu.vrm")))
                return candidate;
            dir = dir.Parent;
        }

        string localModels = Path.Combine(AppContext.BaseDirectory, "models");
        if (Directory.Exists(localModels) && File.Exists(Path.Combine(localModels, "Sendagaya_Shibu.vrm")))
            return localModels;

        throw new DirectoryNotFoundException("未找到内置 assets/models/*.vrm 目录。");
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static void TestBuiltInVrmBoneCompactionAndCapabilityAudit()
    {
        string modelsDir = ResolveModelsDirectory();
        var expectations = new (string File, int MaxSkinJoints, int UniqueWeighted, int RawOverLimit)[]
        {
            ("Sendagaya_Shibu.vrm", 129, 96, 0),
            ("Sendagaya_Shino.vrm", 148, 114, 12),
            ("Vita.vrm", 155, 111, 16)
        };

        foreach (var exp in expectations)
        {
            string path = Path.Combine(modelsDir, exp.File);
            Assert(File.Exists(path), $"缺少内置 VRM：{exp.File}");
            string hashBefore = ComputeSha256Hex(path);

            Assert(GlbVrmModelLoader.TryAuditBoneWeights(path, out var audit, out var err) && audit is not null,
                $"{exp.File} 骨骼权重审计失败：{err}");
            Assert(audit!.MaxGpuBones == VrmSkeletonData.MaxGpuBones, $"{exp.File} MaxGpuBones 应为 128");
            Assert(audit.SkinCount == 3, $"{exp.File} SkinCount 应为 3，实际 {audit.SkinCount}");
            Assert(audit.MaxSkinJointCount == exp.MaxSkinJoints, $"{exp.File} MaxSkinJointCount 期望 {exp.MaxSkinJoints}，实际 {audit.MaxSkinJointCount}");
            Assert(audit.UniqueWeightedJointCount == exp.UniqueWeighted, $"{exp.File} 唯一受权重关节期望 {exp.UniqueWeighted}，实际 {audit.UniqueWeightedJointCount}");
            Assert(audit.WeightedJointsAtOrAbovePaletteLimitRawCount == exp.RawOverLimit, $"{exp.File} 原始>=128受权重关节期望 {exp.RawOverLimit}，实际 {audit.WeightedJointsAtOrAbovePaletteLimitRawCount}");
            Assert(audit.OverflowedWeightedJointCount == 0, $"{exp.File} 紧缩后实权骨应 0 溢出，实际 {audit.OverflowedWeightedJointCount}: {string.Join(", ", audit.OverflowedWeightedJointNames)}");
            Assert(!audit.HasWeightedOverflow && audit.FitsWithoutWeightedLoss, $"{exp.File} 应无损装入 128 槽");
            Assert(audit.PaletteAllocatedCount <= VrmSkeletonData.MaxGpuBones, $"{exp.File} 调色板分配不得超过 128，实际 {audit.PaletteAllocatedCount}");
            Assert(audit.UnweightedSkinJointCount > 0, $"{exp.File} 应识别出被紧缩剔除的未受权重蒙皮关节");

            Assert(CharacterCapabilityInspector.TryInspectFile(path, out var report, out var iErr) && report is not null,
                $"{exp.File} 只读能力体检失败：{iErr}");
            Assert(report!.ReadOnlyVerified, $"{exp.File} ReadOnlyVerified 应为 true");
            Assert(!report.SourceLabel.Contains('\\') && !report.SourceLabel.Contains('/'),
                $"{exp.File} SourceLabel 不得包含路径分隔符：{report.SourceLabel}");
            Assert(report.Appearance.Passed && report.Appearance.IsVrm0, $"{exp.File} 应通过造型级且识别为 VRM 0.x");
            Assert(report.Humanoid.Passed && report.Humanoid.HasValidSkinning && report.Humanoid.MissingRequiredBones.Count == 0,
                $"{exp.File} 应通过人形级且全部 15 核心骨已映射");
            Assert(report.Humanoid.RequiredCalibrationChecks.Contains("stand_pose")
                && report.Humanoid.RequiredCalibrationChecks.Contains("walk_cycle")
                && report.Humanoid.RequiredCalibrationChecks.Contains("weapon_grip"),
                $"{exp.File} 应列出站姿/步行/握刀三项必检");
            Assert(report.Expression.Passed, $"{exp.File} 应通过表情级");
            Assert(report.Expression.VrmExpressionGroupCount == 15, $"{exp.File} VRM 表情组期望 15，实际 {report.Expression.VrmExpressionGroupCount}");
            Assert(report.Expression.MaxMorphTargetsPerPrimitive == 41, $"{exp.File} 单图元形变目标期望 41，实际 {report.Expression.MaxMorphTargetsPerPrimitive}");
            Assert(report.Expression.HasBlink && report.Expression.HasEmotion && report.Expression.HasLipSync,
                $"{exp.File} 应具备眨眼/情绪/口型三类通道");
            Assert(report.FineFaceCapture.TotalInputChannelCount == 52, $"{exp.File} ARKit 输入通道总数应为 52");
            Assert(report.FineFaceCapture.ExactSupportedCount + report.FineFaceCapture.DegradedFallbackCount + report.FineFaceCapture.UnsupportedCount == 52,
                $"{exp.File} 52 通道计数之和必须等于 52");
            Assert(!report.FineFaceCapture.Passed && report.FineFaceCapture.DegradedFallbackCount > 0 && report.FineFaceCapture.UnsupportedCount > 0,
                $"{exp.File} 内置 41 目标模型不应伪通过 52 通道精细面捕，且应提供降级映射与未支持列表");
            Assert(report.HighestPassedTier == CharacterCapabilityTier.Expression,
                $"{exp.File} 最高通过等级应为 Expression，实际 {report.HighestPassedTier}");
            Assert(report.AttachmentSlots.Count >= 5 && report.AttachmentSlots.All(s => s.IsBound),
                $"{exp.File} 标准武器/羽翼/头饰/道具插槽应全部绑定");

            // Full load check: ensure TryLoadGlbOrVrm matches compacted audit and every weighted vertex references a valid palette slot
            Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(path, out var loaded, out var lErr) && loaded is not null,
                $"{exp.File} 完整加载失败：{lErr}");
            Assert(loaded!.BoneWeightAudit is not null && loaded.BoneWeightAudit.OverflowedWeightedJointCount == 0,
                $"{exp.File} 完整加载 BoneWeightAudit 应为 0 溢出");
            Assert(loaded.BoneWeightAudit!.UniqueWeightedJointCount == exp.UniqueWeighted,
                $"{exp.File} 完整加载实权骨数应与只读审计一致");
            Assert(loaded.MaxMorphTargetsPerPrimitive == 41 && loaded.ExpressionGroups.Count == 15,
                $"{exp.File} 完整加载表情组/形变目标统计应为 15/41");
            Assert(loaded.Skeleton is not null && loaded.Skeleton.PaletteCount <= VrmSkeletonData.MaxGpuBones,
                $"{exp.File} 骨架 PaletteCount 应 <= 128");
            uint palCount = (uint)loaded.Skeleton!.PaletteCount;
            foreach (var sm in loaded.SubMeshes)
            {
                foreach (ref readonly var v in sm.BaseVertices.AsSpan())
                {
                    if (v.BoneWeights.X > 0f) Assert(v.BoneIdx0 < palCount, $"{exp.File} BoneIdx0 越界");
                    if (v.BoneWeights.Y > 0f) Assert(v.BoneIdx1 < palCount, $"{exp.File} BoneIdx1 越界");
                    if (v.BoneWeights.Z > 0f) Assert(v.BoneIdx2 < palCount, $"{exp.File} BoneIdx2 越界");
                    if (v.BoneWeights.W > 0f) Assert(v.BoneIdx3 < palCount, $"{exp.File} BoneIdx3 越界");
                }
            }

            var loadedReport = CharacterCapabilityInspector.InspectLoadedModel(loaded);
            Assert(loadedReport.HighestPassedTier == CharacterCapabilityTier.Expression
                && loadedReport.Expression.VrmExpressionGroupCount == 15
                && loadedReport.Expression.MaxMorphTargetsPerPrimitive == 41,
                $"{exp.File} InspectLoadedModel 统计应与 TryInspectFile 一致");

            string hashAfter = ComputeSha256Hex(path);
            Assert(hashBefore == hashAfter, $"{exp.File} 体检与加载不得修改 .vrm 原件！");

            Console.WriteLine($"  [VRM] {exp.File}: skinMax={audit.MaxSkinJointCount} weighted={audit.UniqueWeightedJointCount} unweighted={audit.UnweightedSkinJointCount} palette={audit.PaletteAllocatedCount}/128 overflow={audit.OverflowedWeightedJointCount} exprGroups={report.Expression.VrmExpressionGroupCount} morphMax={report.Expression.MaxMorphTargetsPerPrimitive} arkit={report.FineFaceCapture.ExactSupportedCount}/{report.FineFaceCapture.DegradedFallbackCount}/{report.FineFaceCapture.UnsupportedCount}");
        }
    }

    private static void TestSyntheticBonePaletteOverflowAndCompaction()
    {
        // 150 total joints, 100 weighted (indices 50..149) + 50 unweighted (indices 0..49) -> MUST compact to 100/128, 0 overflow!
        byte[] compactedGlb = BuildSyntheticGlb(totalJoints: 150, weightedStart: 50, weightedCount: 100, includeHumanoid: true, morphTargetNames: null, expressionGroupNames: null);
        Assert(GlbVrmModelLoader.TryAuditBoneWeights(compactedGlb, out var a1, out var e1) && a1 is not null, e1);
        Assert(a1!.MaxSkinJointCount == 150, $"期望 150，实际 {a1.MaxSkinJointCount}");
        Assert(a1.UniqueWeightedJointCount == 100, $"期望 100，实际 {a1.UniqueWeightedJointCount}");
        Assert(a1.OverflowedWeightedJointCount == 0 && a1.FitsWithoutWeightedLoss, $"紧缩后应 0 溢出，实际 {a1.OverflowedWeightedJointCount}");
        Assert(a1.PaletteAllocatedCount <= 128, $"调色板应 <= 128，实际 {a1.PaletteAllocatedCount}");

        // 134 weighted joints -> MUST report overflow = 6
        byte[] overflowGlb = BuildSyntheticGlb(totalJoints: 134, weightedStart: 0, weightedCount: 134, includeHumanoid: false, morphTargetNames: null, expressionGroupNames: null);
        Assert(GlbVrmModelLoader.TryAuditBoneWeights(overflowGlb, out var a2, out var e2) && a2 is not null, e2);
        Assert(a2!.UniqueWeightedJointCount == 134, $"期望 134，实际 {a2.UniqueWeightedJointCount}");
        Assert(a2.HasWeightedOverflow && a2.OverflowedWeightedJointCount == 6 && !a2.FitsWithoutWeightedLoss,
            $"期望溢出 6，实际 {a2.OverflowedWeightedJointCount}");
    }

    private static void TestSyntheticCapabilityTiersAndDegradation()
    {
        // 1. Static geometry-only GLB -> Tier 1 Appearance only
        byte[] staticGlb = BuildSyntheticGlb(totalJoints: 0, weightedStart: 0, weightedCount: 0, includeHumanoid: false, morphTargetNames: null, expressionGroupNames: null);
        Assert(CharacterCapabilityInspector.TryInspectBytes(staticGlb, "Prop", "prop.glb", out var rStatic, out var es) && rStatic is not null, es);
        Assert(rStatic!.HighestPassedTier == CharacterCapabilityTier.Appearance && rStatic.Appearance.CanUseAsStaticProp && !rStatic.Humanoid.Passed,
            $"静态 GLB 应仅通过造型级，实际 {rStatic.HighestPassedTier}");

        // 2. Humanoid WITHOUT expressions -> degrades to Tier 2 Humanoid with subtitle/nod fallback
        byte[] noExprGlb = BuildSyntheticGlb(totalJoints: 20, weightedStart: 0, weightedCount: 15, includeHumanoid: true, morphTargetNames: null, expressionGroupNames: null);
        Assert(CharacterCapabilityInspector.TryInspectBytes(noExprGlb, "NoExpr", "noexpr.vrm", out var rNoExpr, out var en) && rNoExpr is not null, en);
        Assert(rNoExpr!.HighestPassedTier == CharacterCapabilityTier.Humanoid,
            $"无表情人形应降级为 Humanoid，实际 {rNoExpr.HighestPassedTier}");
        Assert(!rNoExpr.Expression.Passed && rNoExpr.Expression.VrmExpressionGroupCount == 0 && rNoExpr.Expression.MaxMorphTargetsPerPrimitive == 0,
            "无表情模型表情级应未通过且计数为 0");
        Assert(rNoExpr.Expression.FallbackGuidance.Contains("字幕") && rNoExpr.Expression.FallbackGuidance.Contains("点头"),
            $"无表情降级提示应包含字幕与点头：{rNoExpr.Expression.FallbackGuidance}");
        Assert(rNoExpr.MissingItems.Any(m => m.ItemKey == "no_usable_expressions"), "应登记 no_usable_expressions 缺失项");

        // 3. Humanoid with blink only (missing lip-sync) -> passes Expression but flags missing_lip_sync
        byte[] blinkOnlyGlb = BuildSyntheticGlb(totalJoints: 20, weightedStart: 0, weightedCount: 15, includeHumanoid: true, morphTargetNames: ["Fcl_EYE_Close"], expressionGroupNames: ["blink"]);
        Assert(CharacterCapabilityInspector.TryInspectBytes(blinkOnlyGlb, "BlinkOnly", "blink.vrm", out var rBlink, out var eb) && rBlink is not null, eb);
        Assert(rBlink!.Expression.Passed && rBlink.Expression.HasBlink && !rBlink.Expression.HasLipSync,
            "仅眨眼模型应通过表情级且标记缺口型");
        Assert(rBlink.MissingItems.Any(m => m.ItemKey == "missing_lip_sync"), "应登记 missing_lip_sync");

        // 4. Full ARKit 52 -> passes Tier 4 FineFaceCapture
        var arkitNames = Arkit52Catalog.CanonicalChannels.Select(c => c.Name).ToArray();
        byte[] arkitGlb = BuildSyntheticGlb(totalJoints: 20, weightedStart: 0, weightedCount: 15, includeHumanoid: true, morphTargetNames: arkitNames, expressionGroupNames: ["neutral", "blink", "joy", "a"]);
        Assert(CharacterCapabilityInspector.TryInspectBytes(arkitGlb, "Arkit52", "arkit.vrm", out var rArkit, out var ea) && rArkit is not null, ea);
        Assert(rArkit!.FineFaceCapture.Passed && rArkit.FineFaceCapture.ExactSupportedCount == 52 && rArkit.HighestPassedTier == CharacterCapabilityTier.FineFaceCapture,
            $"完整 ARKit 52 应通过精细面捕级，实际 exact={rArkit.FineFaceCapture.ExactSupportedCount} tier={rArkit.HighestPassedTier}");
    }

    private static void TestRestPoseDeltaRetargetingAcrossAxesAndFacing()
    {
        var srcRolls = new Dictionary<HumanoidBoneId, Quaternion>
        {
            [HumanoidBoneId.RightUpperArm] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * 0.5f),
            [HumanoidBoneId.RightLowerArm] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.25f),
            [HumanoidBoneId.LeftUpperArm] = Quaternion.CreateFromYawPitchRoll(0.3f, -0.4f, 0.2f)
        };
        var dstRolls = new Dictionary<HumanoidBoneId, Quaternion>
        {
            [HumanoidBoneId.RightUpperArm] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 3f),
            [HumanoidBoneId.RightLowerArm] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI * 0.5f),
            [HumanoidBoneId.LeftUpperArm] = Quaternion.CreateFromYawPitchRoll(-0.7f, 0.5f, -0.6f)
        };

        var src = SkeletonRestProfile.CreateCanonicalHumanoid("Vrm0Rolled", heightScale: 1.0f, facesNegativeZ: true, extraRestLocalRotations: srcRolls);
        var dst = SkeletonRestProfile.CreateCanonicalHumanoid("Vrm1Rolled", heightScale: 1.2f, facesNegativeZ: false, extraRestLocalRotations: dstRolls);

        Assert(MotionRetargetingService.CheckRestOrientation(src).Passed, "源骨架方向校验应通过");
        Assert(MotionRetargetingService.CheckRestOrientation(dst).Passed, "目标骨架方向校验应通过");

        // Frame 0: exact rest pose -> target must match rest local rotation
        var restFrame = src.CreateRestFrame(0);

        // Frame 1: rotate right upper arm 75° forward (from -X toward +Z: +75° around +Y!)
        // and left upper arm 60° upward (from +X toward +Y: +60° around +Z!)
        var poseFrame = src.CreateRestFrame(100_000);
        var worldRaiseR = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 75f * MathF.PI / 180f);
        var worldRaiseL = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 60f * MathF.PI / 180f);
        int ru = (int)HumanoidBoneId.RightUpperArm;
        int lu = (int)HumanoidBoneId.LeftUpperArm;
        poseFrame.LocalRotations[ru] = MotionRetargetingService.NormalizeSafe(Quaternion.Conjugate(src.RestParentGlobalRotation[ru]) * worldRaiseR * src.RestGlobalRotation[ru]);
        poseFrame.LocalRotations[lu] = MotionRetargetingService.NormalizeSafe(Quaternion.Conjugate(src.RestParentGlobalRotation[lu]) * worldRaiseL * src.RestGlobalRotation[lu]);

        var meta = MotionSourceMetadata.FromExtension(".bvh");
        Assert(meta.Provenance == MotionProvenanceKind.Unknown, "不得仅凭扩展名将 .bvh 推断为光学动捕");

        var res = MotionRetargetingService.RetargetSequence(src, dst, [restFrame, poseFrame], meta, new RetargetOptions
        {
            RootMode = MotionRootMode.RootMotion,
            EnforceFootLockDuringStance = false
        });

        for (int b = 0; b < SkeletonRestProfile.BoneCount; b++)
        {
            if (!dst.HasBone[b]) continue;
            float err = CriticallyDampedSpring.AngularDistanceRad(res.Frames[0].LocalRotations[b], dst.RestLocalRotation[b]);
            Assert(err < 1e-4f, $"静止帧重定向骨骼 {(HumanoidBoneId)b} 偏差过大：{err}");
        }

        var srcFk = src.EvaluateForwardKinematics(poseFrame.LocalRotations, Vector3.Zero);
        var dstFk = dst.EvaluateForwardKinematics(res.Frames[1].LocalRotations, Vector3.Zero);
        var srcDirR = Vector3.Normalize(srcFk[(int)HumanoidBoneId.RightHand].Position - srcFk[ru].Position);
        var dstDirR = Vector3.Normalize(dstFk[(int)HumanoidBoneId.RightHand].Position - dstFk[ru].Position);
        var srcDirL = Vector3.Normalize(srcFk[(int)HumanoidBoneId.LeftHand].Position - srcFk[lu].Position);
        var dstDirL = Vector3.Normalize(dstFk[(int)HumanoidBoneId.LeftHand].Position - dstFk[lu].Position);

        float dotR = Vector3.Dot(srcDirR, dstDirR);
        float dotL = Vector3.Dot(srcDirL, dstDirL);
        Assert(dotR > 0.9999f, $"异轴/异朝向右臂世界方向应一致，dot={dotR:F6} src={srcDirR} dst={dstDirR}");
        Assert(dotL > 0.9999f, $"异轴/异朝向左臂世界方向应一致，dot={dotL:F6} src={srcDirL} dst={dstDirL}");
    }

    private static void TestHipHeightScalingAndInPlaceRootSeparation()
    {
        var src = SkeletonRestProfile.CreateCanonicalHumanoid("Std", heightScale: 1.0f);
        var tall = SkeletonRestProfile.CreateCanonicalHumanoid("Tall", heightScale: 1.5f);
        var f0 = src.CreateRestFrame(0);
        var f1 = new MotionPoseFrame
        {
            TimeUs = 500_000,
            HipsDeltaFromRestMeters = new Vector3(0.40f, -0.10f, 1.20f),
            LocalRotations = (Quaternion[])src.RestLocalRotation.Clone(),
            HasBone = (bool[])src.HasBone.Clone()
        };

        var meta = MotionSourceMetadata.FromExtension(".vrma", MotionProvenanceKind.HandKeyed);
        var rootRes = MotionRetargetingService.RetargetSequence(src, tall, [f0, f1], meta, new RetargetOptions
        {
            RootMode = MotionRootMode.RootMotion,
            EnforceFootLockDuringStance = false,
            AutoDetectFootContacts = false
        });
        var inPlaceRes = MotionRetargetingService.RetargetSequence(src, tall, [f0, f1], meta, new RetargetOptions
        {
            RootMode = MotionRootMode.InPlace,
            EnforceFootLockDuringStance = false,
            AutoDetectFootContacts = false
        });

        Assert(MathF.Abs(rootRes.HipHeightScale - 1.5f) < 1e-4f, $"髋高缩放期望 1.5，实际 {rootRes.HipHeightScale}");
        var expected = new Vector3(0.60f, -0.15f, 1.80f);
        Assert(Vector3.Distance(rootRes.Frames[1].HipsDeltaFromRestMeters, expected) < 1e-5f, "RootMotion 位移缩放不准确");
        Assert(rootRes.Frames[1].ExtractedRootTravelMeters == Vector3.Zero, "RootMotion 不应剥离水平位移");

        var ip = inPlaceRes.Frames[1];
        Assert(MathF.Abs(ip.HipsDeltaFromRestMeters.X) < 1e-6f && MathF.Abs(ip.HipsDeltaFromRestMeters.Z) < 1e-6f, "InPlace 水平 XZ 应归零");
        Assert(MathF.Abs(ip.HipsDeltaFromRestMeters.Y - (-0.15f)) < 1e-5f, "InPlace 应保留垂直 Y 起伏");
        Assert(Vector3.Distance(ip.HipsDeltaFromRestMeters + ip.ExtractedRootTravelMeters, rootRes.Frames[1].HipsDeltaFromRestMeters) < 1e-5f,
            "InPlace 局部偏移与剥离根位移之和必须严格等于 RootMotion 总位移");
    }

    private static void TestShortestArcResamplingAndPreservedTimestamps()
    {
        var q0 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 10f * MathF.PI / 180f);
        var q1Pos = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 30f * MathF.PI / 180f);
        var q1Neg = new Quaternion(-q1Pos.X, -q1Pos.Y, -q1Pos.Z, -q1Pos.W); // Antipodal double-cover of the exact same rotation!

        var mid = MotionRetargetingService.SlerpShortestArc(q0, q1Neg, 0.5f);
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 20f * MathF.PI / 180f);
        float errDeg = CriticallyDampedSpring.AngularDistanceRad(mid, expected) * 180f / MathF.PI;
        Assert(errDeg < 0.05f, $"短弧插值应得到 20° 而非绕远翻转，偏差 {errDeg:F3}°");

        var rig = SkeletonRestProfile.CreateCanonicalHumanoid("Rig");
        var a = rig.CreateRestFrame(0);
        var b = rig.CreateRestFrame(1_000_000);
        a.LocalRotations[(int)HumanoidBoneId.Head] = q0;
        b.LocalRotations[(int)HumanoidBoneId.Head] = q1Neg;

        long criticalT = 333_333;
        var res = MotionRetargetingService.RetargetSequence(rig, rig, [a, b],
            MotionSourceMetadata.FromExtension(".vrma", MotionProvenanceKind.HandKeyed),
            new RetargetOptions
            {
                ResampleToUniformGrid = true,
                TargetSampleRateHz = 60f,
                PreservedKeyTimesUs = [criticalT],
                EnforceFootLockDuringStance = false,
                AutoDetectFootContacts = false
            });

        Assert(res.Frames.Any(f => f.TimeUs == criticalT), "重采样必须保留关键事件时间戳");
        for (int i = 1; i < res.Frames.Count; i++)
        {
            Assert(res.Frames[i].TimeUs > res.Frames[i - 1].TimeUs, "重采样时间戳必须严格递增");
            float dot = Quaternion.Dot(res.Frames[i - 1].LocalRotations[(int)HumanoidBoneId.Head], res.Frames[i].LocalRotations[(int)HumanoidBoneId.Head]);
            Assert(dot >= 0f, $"相邻帧四元数应保持同半球连续，frame {i} dot={dot}");
        }
    }

    private static void TestCrossProportionStanceFootDriftAndRealVrms()
    {
        var src = SkeletonRestProfile.CreateCanonicalHumanoid("SourceStd", heightScale: 1.0f);
        // Build a 31-frame (0.5s @ 60Hz) step/crouch-and-shift motion where left foot is planted [0, 300ms),
        // right foot is planted [150ms, 450ms), and frames 24..28 perform an intentional slide on left foot.
        var frames = new List<MotionPoseFrame>();
        var leftAnchorSrc = src.GetFootSolePosition(src.EvaluateForwardKinematics(src.RestLocalRotation, Vector3.Zero), true);
        var rightAnchorSrc = src.GetFootSolePosition(src.EvaluateForwardKinematics(src.RestLocalRotation, Vector3.Zero), false);

        for (int i = 0; i <= 30; i++)
        {
            long tUs = (long)Math.Round(i * (1_000_000.0 / 60.0));
            float phase = i / 30f;
            float crouchY = -0.10f * MathF.Sin(phase * MathF.PI);
            float forwardZ = 0.14f * phase;
            float swayX = 0.03f * MathF.Sin(phase * MathF.PI * 2f);
            var hipsDelta = new Vector3(swayX, crouchY, forwardZ);
            var rots = (Quaternion[])src.RestLocalRotation.Clone();
            rots[(int)HumanoidBoneId.Hips] = Quaternion.CreateFromYawPitchRoll(0.12f * MathF.Sin(phase * MathF.PI), 0.06f * MathF.Sin(phase * MathF.PI), 0f);

            // Plant source feet during their stance intervals
            if (tUs < 300_000)
                MotionRetargetingService.SolveLegTwoBoneIk(src, rots, hipsDelta, true, leftAnchorSrc + new Vector3(0f, src.LeftSoleOffsetMeters, 0f), 1f);
            else
                // Airborne lift on left foot after 300ms
                MotionRetargetingService.SolveLegTwoBoneIk(src, rots, hipsDelta, true, leftAnchorSrc + new Vector3(0f, src.LeftSoleOffsetMeters + 0.12f, 0.10f), 1f);

            if (tUs >= 150_000 && tUs < 460_000)
                MotionRetargetingService.SolveLegTwoBoneIk(src, rots, hipsDelta, false, rightAnchorSrc + new Vector3(0f, src.RightSoleOffsetMeters, 0.04f), 1f);

            frames.Add(new MotionPoseFrame
            {
                TimeUs = tUs,
                HipsDeltaFromRestMeters = hipsDelta,
                LocalRotations = rots,
                HasBone = (bool[])src.HasBone.Clone()
            });
        }

        var explicitContacts = new List<ContactSegment>
        {
            new(ContactLimb.LeftFoot, 0, 280_000, leftAnchorSrc, 1f, IsExcludedFromDriftCheck: false, "left_stance"),
            new(ContactLimb.RightFoot, 160_000, 440_000, rightAnchorSrc, 1f, IsExcludedFromDriftCheck: false, "right_stance"),
            new(ContactLimb.LeftFoot, 400_000, 500_000, leftAnchorSrc, 1f, IsExcludedFromDriftCheck: true, "intentional_slide")
        };

        var autoDetected = MotionRetargetingService.DetectFootContacts(src, frames);
        Assert(autoDetected.Any(c => c.Limb == ContactLimb.LeftFoot) && autoDetected.Any(c => c.Limb == ContactLimb.RightFoot),
            $"自动脚底接触段检测应同时识别左右支撑段，实际 {autoDetected.Count} 段");

        var grip = new GripMarker("draw_grip", 100_000, 450_000, GripHandMode.TwoHanded, HumanoidBoneId.RightHand, HumanoidBoneId.LeftHand,
            "weapon.primary", new Vector3(-0.08f, 0.01f, 0.02f), Quaternion.Identity, new Vector3(0f, -0.18f, 0f));

        var targets = new[]
        {
            SkeletonRestProfile.CreateCanonicalHumanoid("TallLongLegs", heightScale: 1.35f, legLengthRatio: 1.15f, pelvisWidthRatio: 0.90f, thighToLegFraction: 0.46f),
            SkeletonRestProfile.CreateCanonicalHumanoid("ChibiShort", heightScale: 0.65f, legLengthRatio: 0.80f, pelvisWidthRatio: 1.25f, thighToLegFraction: 0.58f),
            SkeletonRestProfile.CreateCanonicalHumanoid("WideSkewed", heightScale: 1.05f, legLengthRatio: 0.92f, pelvisWidthRatio: 1.40f, thighToLegFraction: 0.62f)
        };

        var meta = MotionSourceMetadata.FromExtension(".vrma", MotionProvenanceKind.OpticalMocap);
        foreach (var target in targets)
        {
            foreach (var mode in new[] { MotionRootMode.RootMotion, MotionRootMode.InPlace })
            {
                var res = MotionRetargetingService.RetargetSequence(src, target, frames, meta, new RetargetOptions
                {
                    RootMode = mode,
                    ExplicitContactSegments = explicitContacts,
                    GripMarkers = [grip],
                    EnforceFootLockDuringStance = true,
                    MaxDriftThresholdMeters = 0.02f
                });

                Assert(res.DriftReport.CheckedSegmentCount == 2, $"{target.Name}/{mode} 应校验 2 段非排除支撑段");
                Assert(res.DriftReport.ExcludedSegmentCount == 1, $"{target.Name}/{mode} 应排除 1 段主动滑步");
                Assert(res.DriftReport.Passed && res.DriftReport.MaxDriftMeters <= 0.02f,
                    $"{target.Name}/{mode} 支撑段足底漂移超标：{res.DriftReport.MaxDriftMeters * 100f:F2} cm (> 2 cm)");
                Assert(res.GripMarkers.Count == 1 && res.GripMarkers[0].MarkerId == "draw_grip", "握点标记应完整保留");

                // Verify airborne left foot after lock fade (last frame, 500ms) is NOT pinned down to y=0
                var last = res.Frames[^1];
                Assert(last.LeftFootLockWeight01 == 0f, "腾空段脚锁权重应为 0");
                var lastFk = target.EvaluateForwardKinematics(last.LocalRotations, last.HipsDeltaFromRestMeters, last.ExtractedRootTravelMeters);
                float lastSoleY = target.GetFootSolePosition(lastFk, true).Y;
                Assert(lastSoleY > 0.02f, $"{target.Name}/{mode} 腾空抬脚高度不应被脚锁抹消，soleY={lastSoleY:F4}");

                var exported = res.ToHumanoidMotionClip($"test_{target.Name}", target.Name);
                Assert(exported.Tracks[(int)HumanoidBoneId.Hips] is { HasPosition: true }, "导出 HumanoidMotionClip 应含 Hips 位移轨");
            }
        }

        // Negative control: confirm verifier catches an injected 5 cm drift when foot lock is disabled
        var tall = targets[0];
        var unLocked = MotionRetargetingService.RetargetSequence(src, tall, frames, meta, new RetargetOptions
        {
            RootMode = MotionRootMode.RootMotion,
            ExplicitContactSegments = explicitContacts,
            EnforceFootLockDuringStance = false,
            MaxDriftThresholdMeters = 0.02f
        });
        unLocked.Frames[5].HipsDeltaFromRestMeters += new Vector3(0.06f, 0f, 0f);
        var badReport = MotionRetargetingService.VerifyStanceFootDrift(tall, unLocked.Frames, unLocked.ContactSegments, 0.02f);
        Assert(!badReport.Passed && badReport.MaxDriftMeters > 0.05f, "漂移校验器必须拦截 5cm 以上的人为漂移");

        // Real VRM cross-retarget smoke test (Shibu -> Shino & Vita)
        string modelsDir = ResolveModelsDirectory();
        Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(Path.Combine(modelsDir, "Sendagaya_Shibu.vrm"), out var shibu, out _) && shibu?.Skeleton is not null, "加载 Shibu 失败");
        Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(Path.Combine(modelsDir, "Sendagaya_Shino.vrm"), out var shino, out _) && shino?.Skeleton is not null, "加载 Shino 失败");
        Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(Path.Combine(modelsDir, "Vita.vrm"), out var vita, out _) && vita?.Skeleton is not null, "加载 Vita 失败");

        var pShibu = SkeletonRestProfile.FromVrmSkeleton(shibu!.Skeleton!, "Shibu");
        var pShino = SkeletonRestProfile.FromVrmSkeleton(shino!.Skeleton!, "Shino");
        var pVita = SkeletonRestProfile.FromVrmSkeleton(vita!.Skeleton!, "Vita");

        foreach (var vp in new[] { pShibu, pShino, pVita })
        {
            var oc = MotionRetargetingService.CheckRestOrientation(vp);
            Assert(oc.IsUpright && oc.IsLeftRightConsistent, $"{vp.Name} 真实 VRM 骨架方向校验异常：{string.Join("; ", oc.Notes)}");
            Assert(vp.EffectiveHipHeightMeters > 0.4f, $"{vp.Name} 有效髋高异常：{vp.EffectiveHipHeightMeters}");
            var rReal = MotionRetargetingService.RetargetSequence(src, vp, frames, meta, new RetargetOptions
            {
                RootMode = MotionRootMode.InPlace,
                ExplicitContactSegments = explicitContacts,
                EnforceFootLockDuringStance = true,
                MaxDriftThresholdMeters = 0.02f
            });
            Assert(rReal.DriftReport.Passed, $"{vp.Name} 真实 VRM 支撑段足底漂移超标：{rReal.DriftReport.MaxDriftMeters * 100f:F2} cm");
            Console.WriteLine($"  [Retarget] Std -> {vp.Name}: hipH={vp.EffectiveHipHeightMeters:F3}m scale={rReal.HipHeightScale:F3} maxDrift={rReal.DriftReport.MaxDriftMeters * 100f:F2}cm");
        }
    }

    private static void TestFiveLayerPoseBlenderConflictRules()
    {
        var rig = SkeletonRestProfile.CreateCanonicalHumanoid("BladeRig");
        var blender = new FiveLayerPoseBlender();
        var baseRots = (Quaternion[])rig.RestLocalRotation.Clone();

        // 1. Execution order + Layer 1 single root displacement source (no summing/blending)
        var proposals = new[]
        {
            new RootMotionSourceProposal("blend_out", Priority: 10, Weight01: 0.9f, new Vector3(9f, 0f, 9f), IsPrimary: false),
            new RootMotionSourceProposal("active_walk", Priority: 10, Weight01: 0.4f, new Vector3(0.5f, 0f, 1.2f), IsPrimary: true),
            new RootMotionSourceProposal("low_prio", Priority: 2, Weight01: 1.0f, new Vector3(3f, 0f, 0f), IsPrimary: true)
        };
        var baseInput = new BaseMotionInput("walk", baseRots, Vector3.Zero, proposals);

        // 2. Layer 2: UpperBody mask (leaves LeftUpperLeg untouched) + draw-blade chest/shoulder suppression + early head/neck merge
        var postureDeltas = new Dictionary<HumanoidBoneId, Quaternion>
        {
            [HumanoidBoneId.Chest] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.40f),
            [HumanoidBoneId.RightShoulder] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.40f),
            [HumanoidBoneId.LeftUpperLeg] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.80f)
        };
        var attention = new AttentionInput(HeadYawRad: 0.50f, HeadPitchRad: -0.15f, NeckShare01: 0.40f, Weight01: 1.0f, EyeGazeNormalized: new Vector2(0.4f, -0.2f), IsEnabled: true);

        var normalRes = blender.Evaluate(rig, baseInput,
            new EmotionPostureInput(postureDeltas, Mask: HumanoidBoneMask.UpperBody, IsDrawingBlade: false),
            attention: attention);
        var drawRes = blender.Evaluate(rig, baseInput,
            new EmotionPostureInput(postureDeltas, Mask: HumanoidBoneMask.UpperBody, IsDrawingBlade: true, DrawBladeChestShoulderScale: 0.15f),
            attention: attention);

        Assert(normalRes.ExecutionOrder.SequenceEqual([
            EvaluationLayerKind.BaseMotion,
            EvaluationLayerKind.EmotionAndPosture,
            EvaluationLayerKind.ContactConstraints,
            EvaluationLayerKind.SecondaryPhysics,
            EvaluationLayerKind.FaceAndAttention]), "五层求值顺序必须严格为 1→2→3→4→5");

        Assert(normalRes.SelectedRootSourceId == "active_walk", $"Layer 1 应选中 active_walk，实际 {normalRes.SelectedRootSourceId}");
        Assert(normalRes.RejectedRootSourceIds.Count == 2, "Layer 1 应拒绝其余 2 个根位移提案");
        Assert(normalRes.RootPositionMeters == new Vector3(0.5f, 0f, 1.2f), "Layer 1 不得叠加多个根位移来源");

        float legDelta = CriticallyDampedSpring.AngularDistanceRad(normalRes.FinalLocalRotations[(int)HumanoidBoneId.LeftUpperLeg], rig.RestLocalRotation[(int)HumanoidBoneId.LeftUpperLeg]);
        Assert(legDelta < 1e-6f, "Layer 2 上身遮罩不得修改下肢骨骼");

        float chestNormal = CriticallyDampedSpring.AngularDistanceRad(normalRes.FinalLocalRotations[(int)HumanoidBoneId.Chest], rig.RestLocalRotation[(int)HumanoidBoneId.Chest]);
        float chestDraw = CriticallyDampedSpring.AngularDistanceRad(drawRes.FinalLocalRotations[(int)HumanoidBoneId.Chest], rig.RestLocalRotation[(int)HumanoidBoneId.Chest]);
        float shoulderNormal = CriticallyDampedSpring.AngularDistanceRad(normalRes.FinalLocalRotations[(int)HumanoidBoneId.RightShoulder], rig.RestLocalRotation[(int)HumanoidBoneId.RightShoulder]);
        float shoulderDraw = CriticallyDampedSpring.AngularDistanceRad(drawRes.FinalLocalRotations[(int)HumanoidBoneId.RightShoulder], rig.RestLocalRotation[(int)HumanoidBoneId.RightShoulder]);
        Assert(chestDraw < chestNormal * 0.20f && shoulderDraw < shoulderNormal * 0.20f,
            $"拔刀时应压低胸肩扰动：chest {chestNormal:F3}->{chestDraw:F3}, shoulder {shoulderNormal:F3}->{shoulderDraw:F3}");

        Assert(normalRes.HeadNeckMergedInLayer2 && !normalRes.Face.HeadNeckModifiedInLayer5, "头颈旋转必须提前并入第 2 层，第 5 层不得修改");
        float headYawBeforeL3 = CriticallyDampedSpring.AngularDistanceRad(normalRes.PreConstraintWorldTransforms[(int)HumanoidBoneId.Head].Rotation, normalRes.PreConstraintWorldTransforms[(int)HumanoidBoneId.UpperChest].Rotation);
        Assert(headYawBeforeL3 > 0.35f, $"Layer 3 之前头颈旋转应已生效，实际 {headYawBeforeL3:F3} rad");

        // 3. Layer 3: Seat edge + foot lock + single-hand & two-hand weapon grip
        var readyRots = (Quaternion[])rig.RestLocalRotation.Clone();
        // Bring right arm slightly forward into comfortable two-handed reach in front of torso
        var rightReachGoal = new Vector3(-0.08f, 1.15f, 0.32f);
        var singleBase = new BaseMotionInput("ready", readyRots, Vector3.Zero, [new RootMotionSourceProposal("p", 1, 1f, Vector3.Zero, true)]);
        var gripSingle = new WeaponGripConstraint(
            WeaponGripMode.SingleHandRight,
            PrimaryHandLocalGripOffset: new Vector3(-0.06f, 0f, 0.02f),
            PrimaryHandLocalGripRotation: Quaternion.Identity,
            SecondaryHandHiltLocalOffset: new Vector3(0f, -0.14f, 0f),
            BladeTipLocalOffset: new Vector3(0f, 0.90f, 0f));
        var seatTarget = new Vector3(0f, rig.EffectiveHipHeightMeters - 0.22f, 0.05f);
        var leftFootGoal = new Vector3(0.095f, 0.0f, 0.12f);

        var singleRes = blender.Evaluate(rig, singleBase, contacts: new ContactConstraintsInput(
            LeftFoot: new LimbContactTarget(HumanoidBoneId.LeftFoot, leftFootGoal, 1.0f),
            RightFoot: new LimbContactTarget(HumanoidBoneId.RightFoot, new Vector3(-0.095f, 0f, 0f), 0.0f), // weight 0 -> untouched
            SeatEdge: new SeatContactConstraint(seatTarget, 1.0f),
            RightHand: new LimbContactTarget(HumanoidBoneId.RightHand, rightReachGoal, 1.0f),
            WeaponGrip: gripSingle));

        Assert(singleRes.RootPositionMeters == Vector3.Zero, "坐沿约束不得改写 Layer 1 根位移");
        Assert(Vector3.Distance(singleRes.FinalPrimaryWorldTransforms[(int)HumanoidBoneId.Hips].Position, seatTarget) < 1e-4f, "坐沿约束应贴合骨盆目标");
        var plantedLeftSole = rig.GetFootSolePosition(singleRes.FinalPrimaryWorldTransforms, true);
        Assert(Vector3.Distance(plantedLeftSole, leftFootGoal) < 0.005f, $"左脚贴地误差过大：{Vector3.Distance(plantedLeftSole, leftFootGoal):F4}");
        Assert(singleRes.WeaponWorldTransform is not null, "单手持刀应输出武器世界变换");
        var expectedWeapon = singleRes.FinalPrimaryWorldTransforms[(int)HumanoidBoneId.RightHand].ComposeChild(gripSingle.PrimaryHandLocalGripOffset, gripSingle.PrimaryHandLocalGripRotation);
        Assert(Vector3.Distance(singleRes.WeaponWorldTransform!.Value.Position, expectedWeapon.Position) < 1e-5f, "单手持刀必须由手带刀");
        // Single-hand left hand should NOT follow the hilt (only shifted by seat delta, same as pre-seat + seat offset)
        var seatShift = seatTarget - singleRes.PreConstraintWorldTransforms[(int)HumanoidBoneId.Hips].Position;
        var leftHandExpectedSingle = singleRes.PreConstraintWorldTransforms[(int)HumanoidBoneId.LeftHand].Position + seatShift;
        Assert(Vector3.Distance(singleRes.FinalPrimaryWorldTransforms[(int)HumanoidBoneId.LeftHand].Position, leftHandExpectedSingle) < 1e-4f,
            "单手持刀时副手不得被强行拉向刀柄");

        // Two-handed: primary right hand still drives weapon; secondary left hand follows hilt
        var gripTwo = gripSingle with { Mode = WeaponGripMode.TwoHandedRightPrimary, SecondaryHandFollowWeight01 = 1.0f };
        var twoRes = blender.Evaluate(rig, singleBase, contacts: new ContactConstraintsInput(
            SeatEdge: new SeatContactConstraint(seatTarget, 1.0f),
            RightHand: new LimbContactTarget(HumanoidBoneId.RightHand, rightReachGoal, 1.0f),
            WeaponGrip: gripTwo));
        Assert(twoRes.SecondaryHiltTargetWorldMeters is not null, "双手持刀应输出刀柄目标");
        var twoWeaponExpected = twoRes.FinalPrimaryWorldTransforms[(int)HumanoidBoneId.RightHand].ComposeChild(gripTwo.PrimaryHandLocalGripOffset, gripTwo.PrimaryHandLocalGripRotation);
        Assert(Vector3.Distance(twoRes.WeaponWorldTransform!.Value.Position, twoWeaponExpected.Position) < 1e-5f, "双手持刀主手仍带刀");
        float offHandErr = Vector3.Distance(twoRes.FinalPrimaryWorldTransforms[(int)HumanoidBoneId.LeftHand].Position, twoRes.SecondaryHiltTargetWorldMeters!.Value);
        Assert(offHandErr < 0.01f, $"双手持刀副手应跟随刀柄，误差 {offHandErr * 100f:F2} cm");

        // 4. Layer 4: follows post-constraint skeleton, reset/pre-roll on teleport/seek, cannot mutate primary bones
        var secChains = new[]
        {
            new SecondaryChainConfig("skirt_front", HumanoidBoneId.Hips, new Vector3(0f, -0.05f, 0.08f), -Vector3.UnitY, 0.30f)
        };
        blender.ResetSecondaryPhysics();
        var s0 = blender.Evaluate(rig, singleBase,
            contacts: new ContactConstraintsInput(SeatEdge: new SeatContactConstraint(seatTarget, 1.0f)),
            secondaryPhysics: new SecondaryPhysicsInput(1f / 60f, secChains));
        var expectedAnchor = s0.FinalPrimaryWorldTransforms[(int)HumanoidBoneId.Hips].TransformPoint(secChains[0].AttachLocalOffset);
        var preConstraintAnchor = s0.PreConstraintWorldTransforms[(int)HumanoidBoneId.Hips].TransformPoint(secChains[0].AttachLocalOffset);
        Assert(Vector3.Distance(s0.SecondaryPhysics.Chains[0].AnchorWorldMeters, expectedAnchor) < 1e-5f
            && Vector3.Distance(s0.SecondaryPhysics.Chains[0].AnchorWorldMeters, preConstraintAnchor) > 0.15f,
            "Layer 4 次级物理必须跟随约束后的骨架，而非约束前骨架");
        Assert(s0.PrimaryBonesImmutableAfterLayer3 && s0.MaxPrimaryBoneDriftAfterLayer4Meters == 0f && s0.MaxPrimaryBoneDriftAfterLayer4Rad == 0f,
            "Layer 4 严禁反向改写主骨");

        // Move slightly to excite non-zero velocity
        FiveLayerEvaluationResult sMoved = s0;
        for (int k = 1; k <= 5; k++)
        {
            var mvBase = new BaseMotionInput("mv", readyRots, Vector3.Zero, [new RootMotionSourceProposal("p", 1, 1f, new Vector3(0.10f * k, 0f, 0f), true)]);
            sMoved = blender.Evaluate(rig, mvBase, secondaryPhysics: new SecondaryPhysicsInput(1f / 60f, secChains));
        }
        Assert(sMoved.SecondaryPhysics.Chains[0].TipVelocityMetersPerSec.Length() > 0.01f, "移动后次级物理应具有惯性速度");

        // Explicit seek/teleport with PreRollSteps = 0 -> reset, zero velocity, tip near new anchor
        var tpBase = new BaseMotionInput("tp", readyRots, Vector3.Zero, [new RootMotionSourceProposal("p", 1, 1f, new Vector3(10f, 0f, 0f), true)]);
        var sTp = blender.Evaluate(rig, tpBase, secondaryPhysics: new SecondaryPhysicsInput(1f / 60f, secChains, IsTeleportOrSeek: true, PreRollSteps: 0));
        Assert(sTp.SecondaryPhysics.WasReset && sTp.SecondaryPhysics.ResetReason == SecondaryResetReason.ExplicitTeleportOrSeek, "显式跳转应触发次级物理重置");
        Assert(sTp.SecondaryPhysics.Chains[0].TipVelocityMetersPerSec == Vector3.Zero, "重置且无预滚时速度应清零");
        Assert(MathF.Abs(Vector3.Distance(sTp.SecondaryPhysics.Chains[0].TipWorldMeters, sTp.SecondaryPhysics.Chains[0].AnchorWorldMeters) - 0.30f) < 1e-4f, "重置后末端不得残留旧位置拖尾");

        // Implicit large displacement jump with PreRollSteps = 8 -> DisplacementJump + pre-roll
        var jumpBase = new BaseMotionInput("jmp", readyRots, Vector3.Zero, [new RootMotionSourceProposal("p", 1, 1f, new Vector3(20f, 0f, 0f), true)]);
        var sJump = blender.Evaluate(rig, jumpBase, secondaryPhysics: new SecondaryPhysicsInput(1f / 60f, secChains, IsTeleportOrSeek: false, TeleportDistanceThresholdMeters: 0.5f, PreRollSteps: 8));
        Assert(sJump.SecondaryPhysics.WasReset && sJump.SecondaryPhysics.ResetReason == SecondaryResetReason.DisplacementJump && sJump.SecondaryPhysics.PreRollStepsExecuted == 8,
            "大位移瞬移应自动重置并执行 8 步预滚");

        // 5. Layer 5: Close-up preserves director expression; speech only occupies allowed mouth weight
        var faceCloseUp = new FaceExpressionInput(
            Framing: ShotFramingKind.CloseUp,
            AmbientChannels: new Dictionary<string, float> { ["eye_joy_l"] = 0.10f, ["blink"] = 0.30f },
            DirectorChannels:
            [
                new DirectorExpressionChannel("eye_joy_l", ExpressionChannelCategory.Eye, 0.85f),
                new DirectorExpressionChannel("mth_up", ExpressionChannelCategory.Mouth, 0.70f, AllowedSpeechMouthShare01: 0.25f)
            ],
            SpeechLipSync: new SpeechLipSyncInput(new Dictionary<string, float>
            {
                ["mth_a"] = 0.90f,
                ["mth_o"] = 0.60f,
                ["mth_up"] = 0.05f,    // director-locked mouth channel -> must NOT overwrite 0.70
                ["eye_joy_l"] = 0.0f   // non-mouth channel -> must be ignored by speech
            }),
            DefaultCloseUpSpeechMouthCap01: 0.25f,
            DefaultNormalSpeechMouthCap01: 0.85f);

        var fClose = blender.Evaluate(rig, singleBase, face: faceCloseUp, attention: attention).Face;
        Assert(fClose.DirectorChannelsPreserved, "特写必须保留导演指定表情");
        Assert(MathF.Abs(fClose.FinalChannelWeights["eye_joy_l"] - 0.85f) < 1e-6f, "特写导演眼部表情不得被环境/语音覆盖");
        Assert(MathF.Abs(fClose.FinalChannelWeights["mth_up"] - 0.70f) < 1e-6f, "特写导演嘴部表情不得被语音覆盖");
        Assert(fClose.SpeechWasClamped && fClose.EffectiveAllowedSpeechMouthWeight01 <= 0.25f + 1e-5f, "特写语音嘴部权重应被限制在允许预算内");
        Assert(fClose.AppliedSpeechMouthTotalWeight <= 0.25f + 1e-4f, $"语音总嘴部权重超标：{fClose.AppliedSpeechMouthTotalWeight}");
        float ratio = fClose.FinalChannelWeights["mth_a"] / fClose.FinalChannelWeights["mth_o"];
        Assert(MathF.Abs(ratio - 1.5f) < 1e-3f, $"限幅后语音元音相对比例应保持 3:2，实际 {ratio:F4}");

        var fWide = blender.Evaluate(rig, singleBase, face: faceCloseUp with { Framing = ShotFramingKind.Wide, DirectorChannels = [] }).Face;
        Assert(fWide.EffectiveAllowedSpeechMouthWeight01 > fClose.EffectiveAllowedSpeechMouthWeight01, "远景允许语音嘴部权重应高于特写");

        var fNoMouth = blender.Evaluate(rig, singleBase, face: new FaceExpressionInput(
            SpeechLipSync: new SpeechLipSyncInput(new Dictionary<string, float> { ["mth_a"] = 0.8f }),
            SupportedChannels: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "blink" })).Face;
        Assert(fNoMouth.NeedsSubtitleFallback && !fNoMouth.FinalChannelWeights.ContainsKey("mth_a"),
            "缺口型支持时应触发字幕退路且不驱动未支持通道");

        Console.WriteLine("  [5-Layer] Order=1->2->3->4->5 Root=single DrawBlade=suppressed HeadNeck=L2 Weapon=1H/2H Secondary=post-L3+reset+immutable Face=closeup-preserved+speech-capped");
    }

    private static byte[] BuildSyntheticGlb(
        int totalJoints,
        int weightedStart,
        int weightedCount,
        bool includeHumanoid,
        string[]? morphTargetNames,
        string[]? expressionGroupNames)
    {
        using var bin = new MemoryStream();
        using var bw = new BinaryWriter(bin);

        static void Pad4(MemoryStream ms)
        {
            while ((ms.Length & 3) != 0) ms.WriteByte(0);
        }

        // Single triangle (3 vertices)
        int vertCount = Math.Max(3, weightedCount);
        int posOff = (int)bin.Position;
        for (int i = 0; i < vertCount; i++)
        {
            bw.Write((i % 3) * 0.1f);
            bw.Write(i == 0 ? 0.0f : 1.6f);
            bw.Write(0.0f);
        }
        int posLen = (int)bin.Position - posOff;
        Pad4(bin);

        int idxOff = (int)bin.Position;
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)2);
        int idxLen = (int)bin.Position - idxOff;
        Pad4(bin);

        int jointsOff = -1, jointsLen = 0, weightsOff = -1, weightsLen = 0;
        if (totalJoints > 0)
        {
            jointsOff = (int)bin.Position;
            for (int i = 0; i < vertCount; i++)
            {
                ushort j0 = weightedCount > 0 ? (ushort)(weightedStart + (i % weightedCount)) : (ushort)0;
                bw.Write(j0); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)0);
            }
            jointsLen = (int)bin.Position - jointsOff;
            Pad4(bin);

            weightsOff = (int)bin.Position;
            for (int i = 0; i < vertCount; i++)
            {
                bw.Write(weightedCount > 0 ? 1.0f : 0.0f);
                bw.Write(0.0f); bw.Write(0.0f); bw.Write(0.0f);
            }
            weightsLen = (int)bin.Position - weightsOff;
            Pad4(bin);
        }

        var bufferViews = new List<object>
        {
            new { buffer = 0, byteOffset = posOff, byteLength = posLen },
            new { buffer = 0, byteOffset = idxOff, byteLength = idxLen }
        };
        var accessors = new List<object>
        {
            new { bufferView = 0, componentType = 5126, count = vertCount, type = "VEC3", min = new[] { 0.0, 0.0, 0.0 }, max = new[] { 0.2, 1.6, 0.0 } },
            new { bufferView = 1, componentType = 5123, count = 3, type = "SCALAR" }
        };

        var attrs = new Dictionary<string, int> { ["POSITION"] = 0 };
        if (totalJoints > 0)
        {
            int jBv = bufferViews.Count;
            bufferViews.Add(new { buffer = 0, byteOffset = jointsOff, byteLength = jointsLen });
            int wBv = bufferViews.Count;
            bufferViews.Add(new { buffer = 0, byteOffset = weightsOff, byteLength = weightsLen });
            attrs["JOINTS_0"] = accessors.Count;
            accessors.Add(new { bufferView = jBv, componentType = 5123, count = vertCount, type = "VEC4" });
            attrs["WEIGHTS_0"] = accessors.Count;
            accessors.Add(new { bufferView = wBv, componentType = 5126, count = vertCount, type = "VEC4" });
        }

        var prim = new Dictionary<string, object>
        {
            ["attributes"] = attrs,
            ["indices"] = 1,
            ["material"] = 0
        };
        var mesh = new Dictionary<string, object>
        {
            ["name"] = "Body",
            ["primitives"] = new[] { prim }
        };
        if (morphTargetNames is { Length: > 0 })
        {
            var targets = new object[morphTargetNames.Length];
            for (int t = 0; t < morphTargetNames.Length; t++)
                targets[t] = new { POSITION = 0 };
            prim["targets"] = targets;
            mesh["extras"] = new { targetNames = morphTargetNames };
        }

        var nodes = new List<object>();
        if (totalJoints > 0)
            nodes.Add(new { name = "MeshNode", mesh = 0, skin = 0 });
        else
            nodes.Add(new { name = "MeshNode", mesh = 0 });

        int jointBaseNode = nodes.Count;
        var skinJoints = new int[totalJoints];
        for (int j = 0; j < totalJoints; j++)
        {
            skinJoints[j] = jointBaseNode + j;
            nodes.Add(new { name = $"Joint_{j}", translation = new[] { 0.0, j == 0 ? 0.88 : 0.0, 0.0 } });
        }

        var root = new Dictionary<string, object>
        {
            ["asset"] = new { version = "2.0" },
            ["buffers"] = new[] { new { byteLength = (int)bin.Length } },
            ["bufferViews"] = bufferViews,
            ["accessors"] = accessors,
            ["materials"] = new[] { new { name = "Mat0" } },
            ["meshes"] = new[] { mesh },
            ["nodes"] = nodes
        };
        if (totalJoints > 0)
            root["skins"] = new[] { new { joints = skinJoints } };

        if (includeHumanoid || expressionGroupNames is { Length: > 0 })
        {
            var vrm = new Dictionary<string, object> { ["meta"] = new { title = "SyntheticVrm" } };
            if (includeHumanoid && totalJoints >= 15)
            {
                string[] reqNames =
                [
                    "hips", "spine", "head",
                    "leftUpperArm", "leftLowerArm", "leftHand",
                    "rightUpperArm", "rightLowerArm", "rightHand",
                    "leftUpperLeg", "leftLowerLeg", "leftFoot",
                    "rightUpperLeg", "rightLowerLeg", "rightFoot"
                ];
                var hb = new object[reqNames.Length];
                for (int i = 0; i < reqNames.Length; i++)
                    hb[i] = new { bone = reqNames[i], node = jointBaseNode + i };
                vrm["humanoid"] = new { humanBones = hb };
            }
            if (expressionGroupNames is { Length: > 0 })
            {
                var groups = new List<object>();
                for (int i = 0; i < expressionGroupNames.Length; i++)
                {
                    string gName = expressionGroupNames[i];
                    var binds = (morphTargetNames is { Length: > 0 } && !gName.Equals("neutral", StringComparison.OrdinalIgnoreCase))
                        ? new object[] { new { mesh = 0, index = i % morphTargetNames.Length, weight = 100 } }
                        : Array.Empty<object>();
                    groups.Add(new { name = gName, presetName = gName, binds });
                }
                vrm["blendShapeMaster"] = new { blendShapeGroups = groups };
            }
            root["extensions"] = new { VRM = vrm };
        }

        byte[] jsonRaw = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(root));
        int jsonPad = (4 - (jsonRaw.Length & 3)) & 3;
        byte[] binBytes = bin.ToArray();
        int totalLen = 12 + 8 + jsonRaw.Length + jsonPad + 8 + binBytes.Length;

        using var outMs = new MemoryStream(totalLen);
        using var ow = new BinaryWriter(outMs);
        ow.Write(0x46546C67u); // glTF
        ow.Write(2u);
        ow.Write((uint)totalLen);
        ow.Write((uint)(jsonRaw.Length + jsonPad));
        ow.Write(0x4E4F534Au); // JSON
        ow.Write(jsonRaw);
        for (int i = 0; i < jsonPad; i++) ow.Write((byte)' ');
        ow.Write((uint)binBytes.Length);
        ow.Write(0x004E4942u); // BIN
        ow.Write(binBytes);
        return outMs.ToArray();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
