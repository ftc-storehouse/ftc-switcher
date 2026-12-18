using System.Numerics;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.True3D;

internal enum CharacterCapabilityTier
{
    None = 0,
    Appearance = 1,
    Humanoid = 2,
    Expression = 3,
    FineFaceCapture = 4
}

internal enum CharacterMissingSeverity
{
    Optional = 0,
    Degraded = 1,
    Blocking = 2
}

internal enum FaceCaptureSupportStatus
{
    Unsupported = 0,
    DegradedFallback = 1,
    ExactTarget = 2
}

internal enum FaceCaptureRegion
{
    LeftEye = 0,
    RightEye = 1,
    Jaw = 2,
    Mouth = 3,
    Brow = 4,
    Cheek = 5,
    Nose = 6,
    Tongue = 7
}

internal enum CharacterSlotCategory
{
    Weapon = 0,
    Wings = 1,
    Headwear = 2,
    Prop = 3
}

internal enum SlotMirrorRule
{
    None = 0,
    MirrorX = 1,
    SwapLeftRightBone = 2
}

internal sealed record CharacterMissingItem(
    CharacterCapabilityTier Tier,
    string Category,
    string ItemKey,
    CharacterMissingSeverity Severity,
    string Description,
    string FallbackAction);

internal sealed record CharacterAttachmentSlot(
    string SlotId,
    CharacterSlotCategory Category,
    HumanoidBoneId ParentBone,
    int ParentNodeIndex,
    string ParentNodeName,
    bool IsBound,
    Vector3 LocalPosition,
    Quaternion LocalRotation,
    Vector3 LocalScale,
    SlotMirrorRule MirrorRule,
    string? MirroredSlotId,
    string? MissingReason);

internal sealed record FaceCaptureTargetBinding(
    string TargetName,
    int MeshIndex,
    int TargetIndex,
    float WeightScale,
    float DirectionSign = 1f,
    float AsymmetrySide = 0f);

internal sealed record FaceCaptureChannelCalibration(
    string ChannelName,
    FaceCaptureRegion Region,
    FaceCaptureSupportStatus SupportStatus,
    IReadOnlyList<FaceCaptureTargetBinding> Bindings,
    float MinRange,
    float MaxRange,
    string MutexGroup,
    string FallbackNote);

internal sealed record AppearanceCapabilityReport(
    bool Passed,
    int MeshCount,
    int PrimitiveCount,
    int TriangleCount,
    int MaterialCount,
    int TextureCount,
    bool IsVrm0,
    bool IsVrm1,
    bool CanUseAsStaticProp,
    string FallbackGuidance);

internal sealed record HumanoidCapabilityReport(
    bool Passed,
    bool HasExplicitVrmHumanoid,
    bool UsedNameHeuristic,
    int TotalMappedHumanoidBones,
    IReadOnlyList<HumanoidBoneId> MappedRequiredBones,
    IReadOnlyList<HumanoidBoneId> MissingRequiredBones,
    bool HasEyeBones,
    bool HasFingerBones,
    bool HasValidSkinning,
    float EstimatedHeightMeters,
    float EstimatedHipHeightMeters,
    VrmBoneWeightAudit? BoneWeightAudit,
    IReadOnlyList<string> RequiredCalibrationChecks,
    string FallbackGuidance);

internal sealed record ExpressionCapabilityReport(
    bool Passed,
    bool HasNeutralBaseline,
    bool HasBlink,
    bool HasEmotion,
    bool HasLipSync,
    int VrmExpressionGroupCount,
    int MaxMorphTargetsPerPrimitive,
    int UniqueMorphTargetCount,
    IReadOnlyList<VrmExpressionGroupInfo> VrmExpressionGroups,
    IReadOnlyList<string> MappedChannels,
    IReadOnlyList<string> MissingChannels,
    string FallbackGuidance);

internal sealed record FineFaceCaptureCapabilityReport(
    bool Passed,
    int TotalInputChannelCount,
    int ExactSupportedCount,
    int DegradedFallbackCount,
    int UnsupportedCount,
    IReadOnlyList<FaceCaptureChannelCalibration> Calibrations,
    IReadOnlyList<FaceCaptureChannelCalibration> DegradedFallbackMap,
    IReadOnlyList<string> UnsupportedChannels,
    string FallbackGuidance);

internal sealed record CharacterCapabilityReport(
    string DisplayName,
    string SourceLabel,
    bool ReadOnlyVerified,
    CharacterCapabilityTier HighestPassedTier,
    AppearanceCapabilityReport Appearance,
    HumanoidCapabilityReport Humanoid,
    ExpressionCapabilityReport Expression,
    FineFaceCaptureCapabilityReport FineFaceCapture,
    IReadOnlyList<CharacterAttachmentSlot> AttachmentSlots,
    IReadOnlyList<CharacterMissingItem> MissingItems);

internal readonly record struct ArkitChannelSpec(
    string Name,
    FaceCaptureRegion Region,
    string MutexGroup,
    bool IsCoreFineCapture);

internal static class Arkit52Catalog
{
    public const int ChannelCount = 52;

    public static readonly IReadOnlyList<ArkitChannelSpec> CanonicalChannels =
    [
        // Left Eye (7)
        new("eyeBlinkLeft", FaceCaptureRegion.LeftEye, "eye_left_blink_wide", true),
        new("eyeLookDownLeft", FaceCaptureRegion.LeftEye, "eye_left_vert", false),
        new("eyeLookInLeft", FaceCaptureRegion.LeftEye, "eye_left_horiz", false),
        new("eyeLookOutLeft", FaceCaptureRegion.LeftEye, "eye_left_horiz", false),
        new("eyeLookUpLeft", FaceCaptureRegion.LeftEye, "eye_left_vert", false),
        new("eyeSquintLeft", FaceCaptureRegion.LeftEye, "eye_left_blink_wide", false),
        new("eyeWideLeft", FaceCaptureRegion.LeftEye, "eye_left_blink_wide", false),

        // Right Eye (7)
        new("eyeBlinkRight", FaceCaptureRegion.RightEye, "eye_right_blink_wide", true),
        new("eyeLookDownRight", FaceCaptureRegion.RightEye, "eye_right_vert", false),
        new("eyeLookInRight", FaceCaptureRegion.RightEye, "eye_right_horiz", false),
        new("eyeLookOutRight", FaceCaptureRegion.RightEye, "eye_right_horiz", false),
        new("eyeLookUpRight", FaceCaptureRegion.RightEye, "eye_right_vert", false),
        new("eyeSquintRight", FaceCaptureRegion.RightEye, "eye_right_blink_wide", false),
        new("eyeWideRight", FaceCaptureRegion.RightEye, "eye_right_blink_wide", false),

        // Jaw (4)
        new("jawForward", FaceCaptureRegion.Jaw, "jaw_depth", false),
        new("jawLeft", FaceCaptureRegion.Jaw, "jaw_lateral", false),
        new("jawRight", FaceCaptureRegion.Jaw, "jaw_lateral", false),
        new("jawOpen", FaceCaptureRegion.Jaw, "mouth_open_close", true),

        // Mouth (23)
        new("mouthClose", FaceCaptureRegion.Mouth, "mouth_open_close", false),
        new("mouthFunnel", FaceCaptureRegion.Mouth, "mouth_shape", false),
        new("mouthPucker", FaceCaptureRegion.Mouth, "mouth_shape", false),
        new("mouthLeft", FaceCaptureRegion.Mouth, "mouth_lateral", false),
        new("mouthRight", FaceCaptureRegion.Mouth, "mouth_lateral", false),
        new("mouthSmileLeft", FaceCaptureRegion.Mouth, "mouth_smile_frown_l", true),
        new("mouthSmileRight", FaceCaptureRegion.Mouth, "mouth_smile_frown_r", true),
        new("mouthFrownLeft", FaceCaptureRegion.Mouth, "mouth_smile_frown_l", true),
        new("mouthFrownRight", FaceCaptureRegion.Mouth, "mouth_smile_frown_r", true),
        new("mouthDimpleLeft", FaceCaptureRegion.Mouth, "mouth_corner_l", false),
        new("mouthDimpleRight", FaceCaptureRegion.Mouth, "mouth_corner_r", false),
        new("mouthStretchLeft", FaceCaptureRegion.Mouth, "mouth_corner_l", false),
        new("mouthStretchRight", FaceCaptureRegion.Mouth, "mouth_corner_r", false),
        new("mouthRollLower", FaceCaptureRegion.Mouth, "mouth_roll_lower", false),
        new("mouthRollUpper", FaceCaptureRegion.Mouth, "mouth_roll_upper", false),
        new("mouthShrugLower", FaceCaptureRegion.Mouth, "mouth_shrug_lower", false),
        new("mouthShrugUpper", FaceCaptureRegion.Mouth, "mouth_shrug_upper", false),
        new("mouthPressLeft", FaceCaptureRegion.Mouth, "mouth_press_l", false),
        new("mouthPressRight", FaceCaptureRegion.Mouth, "mouth_press_r", false),
        new("mouthLowerDownLeft", FaceCaptureRegion.Mouth, "mouth_lower_l", false),
        new("mouthLowerDownRight", FaceCaptureRegion.Mouth, "mouth_lower_r", false),
        new("mouthUpperUpLeft", FaceCaptureRegion.Mouth, "mouth_upper_l", false),
        new("mouthUpperUpRight", FaceCaptureRegion.Mouth, "mouth_upper_r", false),

        // Brows (5)
        new("browDownLeft", FaceCaptureRegion.Brow, "brow_left", true),
        new("browDownRight", FaceCaptureRegion.Brow, "brow_right", true),
        new("browInnerUp", FaceCaptureRegion.Brow, "brow_inner", true),
        new("browOuterUpLeft", FaceCaptureRegion.Brow, "brow_left", false),
        new("browOuterUpRight", FaceCaptureRegion.Brow, "brow_right", false),

        // Cheeks (3)
        new("cheekPuff", FaceCaptureRegion.Cheek, "cheek_volume", false),
        new("cheekSquintLeft", FaceCaptureRegion.Cheek, "cheek_left", false),
        new("cheekSquintRight", FaceCaptureRegion.Cheek, "cheek_right", false),

        // Nose (2)
        new("noseSneerLeft", FaceCaptureRegion.Nose, "nose_left", false),
        new("noseSneerRight", FaceCaptureRegion.Nose, "nose_right", false),

        // Tongue (1)
        new("tongueOut", FaceCaptureRegion.Tongue, "tongue", false)
    ];
}

/// <summary>
/// Strictly read-only 4-tier character capability inspector (per 02-角色与演出制作规范 §2).
/// Parses .vrm / .glb directly (zero texture decode, zero file modification) or inspects an already-loaded
/// <see cref="LoadedExternalModel"/> to produce:
/// - Tier 1 Appearance (geometry + materials; static prop/accessory mode)
/// - Tier 2 Humanoid (hips/spine/head/limbs mapping + effective weighted skinning + 128-bone audit)
/// - Tier 3 Expression (separate VRM expression group count vs per-primitive morph target count + degradation rules)
/// - Tier 4 Fine Face Capture (full 52-channel ARKit calibration table, degraded fallback map &amp; unsupported items)
/// - Weapon / Wings / Headwear / Prop attachment slots with parent bone, local transform &amp; mirror rules.
/// </summary>
internal static class CharacterCapabilityInspector
{
    public static readonly HumanoidBoneId[] RequiredHumanoidBones =
    [
        HumanoidBoneId.Hips,
        HumanoidBoneId.Spine,
        HumanoidBoneId.Head,
        HumanoidBoneId.LeftUpperArm,
        HumanoidBoneId.LeftLowerArm,
        HumanoidBoneId.LeftHand,
        HumanoidBoneId.RightUpperArm,
        HumanoidBoneId.RightLowerArm,
        HumanoidBoneId.RightHand,
        HumanoidBoneId.LeftUpperLeg,
        HumanoidBoneId.LeftLowerLeg,
        HumanoidBoneId.LeftFoot,
        HumanoidBoneId.RightUpperLeg,
        HumanoidBoneId.RightLowerLeg,
        HumanoidBoneId.RightFoot
    ];

    private static readonly string[] CanonicalCalibrationChecks = ["stand_pose", "walk_cycle", "weapon_grip"];

    private readonly record struct MorphTargetEntry(string Name, int MeshIndex, int TargetIndex);

    public static bool TryInspectFile(string filePath, out CharacterCapabilityReport? report, out string error)
    {
        report = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "待体检的 3D 模型文件不存在。";
            return false;
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 20 || fs.Length > int.MaxValue)
            {
                error = "文件过小或过大，无法作为 .vrm/.glb 体检。";
                return false;
            }
            var bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
            string displayName = Path.GetFileNameWithoutExtension(filePath);
            string sourceLabel = Path.GetFileName(filePath);
            return TryInspectBytes(bytes, displayName, sourceLabel, out report, out error);
        }
        catch (Exception ex)
        {
            error = $"只读体检模型失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryInspectBytes(
        ReadOnlySpan<byte> glbBytes,
        string displayName,
        string sourceLabel,
        out CharacterCapabilityReport? report,
        out string error)
    {
        report = null;
        if (!GlbVrmModelLoader.TryExtractGlbChunks(glbBytes, out var jsonSpan, out var binSpan, out error))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(jsonSpan).TrimEnd('\0'));
            var root = doc.RootElement;
            report = InspectGlbRoot(root, binSpan, displayName, sourceLabel);
            return true;
        }
        catch (Exception ex)
        {
            error = $"解析模型元数据失败：{ex.Message}";
            return false;
        }
    }

    public static CharacterCapabilityReport InspectLoadedModel(LoadedExternalModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        int meshCount = model.SubMeshes.Select(s => s.MeshIndex).Distinct().Count();
        int primCount = model.SubMeshes.Count;
        int matCount = Math.Max(
            model.SubMeshes.Select(s => s.MaterialIndex).Where(i => i >= 0).Distinct().Count(),
            primCount > 0 ? 1 : 0);

        var appearance = new AppearanceCapabilityReport(
            Passed: primCount > 0 && model.TotalTriangles > 0 && matCount > 0,
            MeshCount: meshCount,
            PrimitiveCount: primCount,
            TriangleCount: model.TotalTriangles,
            MaterialCount: matCount,
            TextureCount: model.Textures.Count,
            IsVrm0: model.IsVrm0,
            IsVrm1: model.IsVrm1,
            CanUseAsStaticProp: primCount > 0 && model.TotalTriangles > 0,
            FallbackGuidance: primCount > 0 ? "静态预览，可手动挂接为配件" : "缺少可渲染几何体，无法预览");

        var sk = model.Skeleton;
        var humanoidNodes = new int[(int)HumanoidBoneId.Count];
        Array.Fill(humanoidNodes, -1);
        string[] nodeNames = sk?.NodeNames ?? Array.Empty<string>();
        if (sk is not null)
        {
            for (int i = 0; i < Math.Min(humanoidNodes.Length, sk.HumanoidNodes.Length); i++)
                humanoidNodes[i] = sk.HumanoidNodes[i];
        }

        float invScale = sk is { NormScale: > 1e-4f } ? 1f / sk.NormScale : 1f;
        float heightMeters = MathF.Max(0f, (model.BoundsMax.Y - model.BoundsMin.Y) * invScale);
        float hipHeightMeters = 0f;
        if (sk is not null)
        {
            int hipsNode = sk.GetBoneNode(HumanoidBoneId.Hips);
            if (hipsNode >= 0 && hipsNode < sk.RestWorldStage.Length)
            {
                float soleY = sk.SoleY ?? model.BoundsMin.Y;
                hipHeightMeters = MathF.Max(0f, (sk.RestWorldStage[hipsNode].Translation.Y - soleY) * invScale);
            }
        }

        var morphTargets = new List<MorphTargetEntry>();
        var seenMt = new HashSet<(int Mesh, int Target)>();
        int maxPrimTargets = model.MaxMorphTargetsPerPrimitive;
        foreach (var sm in model.SubMeshes)
        {
            if (sm.MorphTargets.Count > maxPrimTargets)
                maxPrimTargets = sm.MorphTargets.Count;
            for (int t = 0; t < sm.MorphTargets.Count; t++)
            {
                if (seenMt.Add((sm.MeshIndex, t)))
                    morphTargets.Add(new MorphTargetEntry(sm.MorphTargets[t].Name, sm.MeshIndex, t));
            }
        }

        bool hasExplicitVrmHumanoid = (model.IsVrm0 || model.IsVrm1) && model.HasHumanoidSkeleton;
        return BuildReport(
            displayName: string.IsNullOrWhiteSpace(model.DisplayName) ? "LoadedModel" : model.DisplayName,
            sourceLabel: string.IsNullOrWhiteSpace(model.FilePath) ? model.DisplayName : Path.GetFileName(model.FilePath),
            appearance: appearance,
            humanoidNodes: humanoidNodes,
            nodeNames: nodeNames,
            hasExplicitVrmHumanoid: hasExplicitVrmHumanoid,
            usedNameHeuristic: !hasExplicitVrmHumanoid && humanoidNodes.Any(n => n >= 0),
            estimatedHeightMeters: heightMeters,
            estimatedHipHeightMeters: hipHeightMeters,
            boneWeightAudit: model.BoneWeightAudit,
            expressionGroups: model.ExpressionGroups,
            maxPrimTargets: maxPrimTargets,
            morphTargets: morphTargets);
    }

    private static CharacterCapabilityReport InspectGlbRoot(
        JsonElement root,
        ReadOnlySpan<byte> binSpan,
        string displayName,
        string sourceLabel)
    {
        bool isVrm0 = false;
        bool isVrm1 = false;
        string resolvedTitle = displayName;
        if (root.TryGetProperty("extensions", out var exts))
        {
            if (exts.TryGetProperty("VRM", out var vrm0))
            {
                isVrm0 = true;
                if (vrm0.TryGetProperty("meta", out var meta)
                    && meta.TryGetProperty("title", out var tEl)
                    && !string.IsNullOrWhiteSpace(tEl.GetString()))
                {
                    resolvedTitle = tEl.GetString()!;
                }
            }
            else if (exts.TryGetProperty("VRMC_vrm", out var vrm1))
            {
                isVrm1 = true;
                if (vrm1.TryGetProperty("meta", out var meta)
                    && meta.TryGetProperty("name", out var tEl)
                    && !string.IsNullOrWhiteSpace(tEl.GetString()))
                {
                    resolvedTitle = tEl.GetString()!;
                }
            }
        }

        // 1. Appearance stats + morph targets + raw Y bounds
        var meshesEl = root.TryGetProperty("meshes", out var mProp) && mProp.ValueKind == JsonValueKind.Array ? mProp : default;
        var accessorsEl = root.TryGetProperty("accessors", out var aProp) && aProp.ValueKind == JsonValueKind.Array ? aProp : default;
        int meshCount = meshesEl.ValueKind == JsonValueKind.Array ? meshesEl.GetArrayLength() : 0;
        int primCount = 0;
        int triangleCount = 0;
        int maxPrimTargets = 0;
        var morphTargets = new List<MorphTargetEntry>();
        var seenMt = new HashSet<(int Mesh, int Target)>();
        float minY = float.MaxValue;
        float maxY = float.MinValue;

        for (int mi = 0; mi < meshCount; mi++)
        {
            var meshEl = meshesEl[mi];
            var meshTargetNames = ReadTargetNames(meshEl);
            if (!meshEl.TryGetProperty("primitives", out var prims) || prims.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var prim in prims.EnumerateArray())
            {
                if (!prim.TryGetProperty("attributes", out var attrs) || !attrs.TryGetProperty("POSITION", out var posAccEl))
                    continue;
                primCount++;

                int posAccIdx = posAccEl.GetInt32();
                int vertCount = 0;
                if (accessorsEl.ValueKind == JsonValueKind.Array && (uint)posAccIdx < (uint)accessorsEl.GetArrayLength())
                {
                    var posAcc = accessorsEl[posAccIdx];
                    vertCount = posAcc.TryGetProperty("count", out var vc) ? vc.GetInt32() : 0;
                    if (posAcc.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Array && mn.GetArrayLength() >= 2)
                        minY = MathF.Min(minY, mn[1].GetSingle());
                    if (posAcc.TryGetProperty("max", out var mx) && mx.ValueKind == JsonValueKind.Array && mx.GetArrayLength() >= 2)
                        maxY = MathF.Max(maxY, mx[1].GetSingle());
                }

                if (prim.TryGetProperty("indices", out var idxAccEl)
                    && accessorsEl.ValueKind == JsonValueKind.Array
                    && (uint)idxAccEl.GetInt32() < (uint)accessorsEl.GetArrayLength())
                {
                    int idxCount = accessorsEl[idxAccEl.GetInt32()].GetProperty("count").GetInt32();
                    triangleCount += idxCount / 3;
                }
                else
                {
                    triangleCount += vertCount / 3;
                }

                if (prim.TryGetProperty("targets", out var targetsEl) && targetsEl.ValueKind == JsonValueKind.Array)
                {
                    int tCount = targetsEl.GetArrayLength();
                    if (tCount > maxPrimTargets) maxPrimTargets = tCount;
                    var primTargetNames = ReadTargetNames(prim);
                    var tNames = primTargetNames.Length > 0 ? primTargetNames : meshTargetNames;
                    for (int t = 0; t < tCount; t++)
                    {
                        if (seenMt.Add((mi, t)))
                        {
                            string tName = t < tNames.Length && !string.IsNullOrWhiteSpace(tNames[t])
                                ? tNames[t]
                                : $"Target_{t}";
                            morphTargets.Add(new MorphTargetEntry(tName, mi, t));
                        }
                    }
                }
            }
        }

        int matCount = root.TryGetProperty("materials", out var matsEl) && matsEl.ValueKind == JsonValueKind.Array
            ? matsEl.GetArrayLength()
            : (primCount > 0 ? 1 : 0);
        int texCount = root.TryGetProperty("textures", out var texEl) && texEl.ValueKind == JsonValueKind.Array
            ? texEl.GetArrayLength()
            : 0;

        var appearance = new AppearanceCapabilityReport(
            Passed: primCount > 0 && triangleCount > 0 && matCount > 0,
            MeshCount: meshCount,
            PrimitiveCount: primCount,
            TriangleCount: triangleCount,
            MaterialCount: matCount,
            TextureCount: texCount,
            IsVrm0: isVrm0,
            IsVrm1: isVrm1,
            CanUseAsStaticProp: primCount > 0 && triangleCount > 0,
            FallbackGuidance: primCount > 0 ? "静态预览，可手动挂接为配件" : "缺少可渲染几何体，无法预览");

        // 2. Bone weight audit & Humanoid mapping (with fallback node-name heuristic for plain rigged GLBs)
        var boneAudit = GlbVrmModelLoader.AuditBoneWeightsFromRoot(root, binSpan, out var humanoidNodes, out _);

        int nodeCount = root.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array
            ? nodesEl.GetArrayLength()
            : 0;
        var nodeNames = new string[nodeCount];
        var parentIdx = new int[nodeCount];
        Array.Fill(parentIdx, -1);
        var localT = new Vector3[nodeCount];
        var localR = new Quaternion[nodeCount];
        var localS = new Vector3[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            localR[i] = Quaternion.Identity;
            localS[i] = Vector3.One;
            var n = nodesEl[i];
            nodeNames[i] = n.TryGetProperty("name", out var nmEl) ? (nmEl.GetString() ?? $"Node_{i}") : $"Node_{i}";
            if (n.TryGetProperty("translation", out var tEl) && tEl.ValueKind == JsonValueKind.Array && tEl.GetArrayLength() >= 3)
                localT[i] = new Vector3(tEl[0].GetSingle(), tEl[1].GetSingle(), tEl[2].GetSingle());
            if (n.TryGetProperty("rotation", out var rEl) && rEl.ValueKind == JsonValueKind.Array && rEl.GetArrayLength() >= 4)
                localR[i] = Quaternion.Normalize(new Quaternion(rEl[0].GetSingle(), rEl[1].GetSingle(), rEl[2].GetSingle(), rEl[3].GetSingle()));
            if (n.TryGetProperty("scale", out var sEl) && sEl.ValueKind == JsonValueKind.Array && sEl.GetArrayLength() >= 3)
                localS[i] = new Vector3(sEl[0].GetSingle(), sEl[1].GetSingle(), sEl[2].GetSingle());
            if (n.TryGetProperty("children", out var chEl) && chEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in chEl.EnumerateArray())
                {
                    int ci = c.GetInt32();
                    if ((uint)ci < (uint)nodeCount) parentIdx[ci] = i;
                }
            }
        }

        bool hasExplicitVrmHumanoid = humanoidNodes.Any(n => n >= 0);
        bool usedNameHeuristic = false;
        if (!hasExplicitVrmHumanoid && nodeCount > 0)
        {
            for (int i = 0; i < nodeCount; i++)
            {
                if (VrmaVmdMotionLoader.TryMapGenericBoneName(nodeNames[i], out var hId) && humanoidNodes[(int)hId] < 0)
                {
                    humanoidNodes[(int)hId] = i;
                    usedNameHeuristic = true;
                }
            }
        }

        // Compute world Y of humanoid joints for height & hip height estimate
        float estHeight = (minY < maxY && float.IsFinite(minY) && float.IsFinite(maxY)) ? (maxY - minY) : 0f;
        float estHipHeight = 0f;
        if (nodeCount > 0 && humanoidNodes[(int)HumanoidBoneId.Hips] >= 0)
        {
            var worldPos = new Vector3[nodeCount];
            var computed = new bool[nodeCount];
            Vector3 GetWorldPos(int idx)
            {
                if (computed[idx]) return worldPos[idx];
                Matrix4x4 loc = Matrix4x4.CreateScale(localS[idx]) * Matrix4x4.CreateFromQuaternion(localR[idx]) * Matrix4x4.CreateTranslation(localT[idx]);
                Matrix4x4 wm = loc;
                int p = parentIdx[idx];
                if (p >= 0)
                {
                    // Accumulate simple parent chain transform
                    var chain = new Stack<int>();
                    int cur = idx;
                    int guard = 0;
                    while (cur >= 0 && guard++ < 64)
                    {
                        chain.Push(cur);
                        cur = parentIdx[cur];
                    }
                    Matrix4x4 acc = Matrix4x4.Identity;
                    while (chain.Count > 0)
                    {
                        int c = chain.Pop();
                        var cl = Matrix4x4.CreateScale(localS[c]) * Matrix4x4.CreateFromQuaternion(localR[c]) * Matrix4x4.CreateTranslation(localT[c]);
                        acc = cl * acc;
                    }
                    wm = acc;
                }
                worldPos[idx] = wm.Translation;
                computed[idx] = true;
                return worldPos[idx];
            }

            var hipsP = GetWorldPos(humanoidNodes[(int)HumanoidBoneId.Hips]);
            float soleRef = float.IsFinite(minY) && minY < maxY ? minY : 0f;
            int lFoot = humanoidNodes[(int)HumanoidBoneId.LeftFoot];
            int rFoot = humanoidNodes[(int)HumanoidBoneId.RightFoot];
            if (lFoot >= 0 && rFoot >= 0)
            {
                float footY = MathF.Min(GetWorldPos(lFoot).Y, GetWorldPos(rFoot).Y);
                if (!float.IsFinite(minY) || minY >= maxY) soleRef = footY;
                else soleRef = MathF.Min(soleRef, footY);
            }
            estHipHeight = MathF.Max(0f, hipsP.Y - soleRef);
            if (estHeight <= 1e-4f && humanoidNodes[(int)HumanoidBoneId.Head] >= 0)
                estHeight = MathF.Max(0f, GetWorldPos(humanoidNodes[(int)HumanoidBoneId.Head]).Y - soleRef + 0.14f);
        }

        var expressionGroups = GlbVrmModelLoader.ExtractExpressionGroups(root, meshesEl);

        return BuildReport(
            displayName: resolvedTitle,
            sourceLabel: sourceLabel,
            appearance: appearance,
            humanoidNodes: humanoidNodes,
            nodeNames: nodeNames,
            hasExplicitVrmHumanoid: hasExplicitVrmHumanoid,
            usedNameHeuristic: usedNameHeuristic,
            estimatedHeightMeters: estHeight,
            estimatedHipHeightMeters: estHipHeight,
            boneWeightAudit: boneAudit,
            expressionGroups: expressionGroups,
            maxPrimTargets: maxPrimTargets,
            morphTargets: morphTargets);
    }

    private static CharacterCapabilityReport BuildReport(
        string displayName,
        string sourceLabel,
        AppearanceCapabilityReport appearance,
        int[] humanoidNodes,
        string[] nodeNames,
        bool hasExplicitVrmHumanoid,
        bool usedNameHeuristic,
        float estimatedHeightMeters,
        float estimatedHipHeightMeters,
        VrmBoneWeightAudit? boneWeightAudit,
        IReadOnlyList<VrmExpressionGroupInfo> expressionGroups,
        int maxPrimTargets,
        List<MorphTargetEntry> morphTargets)
    {
        var missingItems = new List<CharacterMissingItem>();

        if (!appearance.Passed)
        {
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Appearance,
                "geometry",
                "mesh_or_material",
                CharacterMissingSeverity.Blocking,
                "模型缺少有效可渲染三角网格或材质。",
                "无法加载预览，请检查导出的 .vrm/.glb 文件。"));
        }

        // 2. Humanoid evaluation
        var mappedReq = new List<HumanoidBoneId>();
        var missingReq = new List<HumanoidBoneId>();
        foreach (var b in RequiredHumanoidBones)
        {
            if (humanoidNodes[(int)b] >= 0) mappedReq.Add(b);
            else missingReq.Add(b);
        }

        int totalMapped = 0;
        for (int i = 0; i < humanoidNodes.Length; i++)
            if (humanoidNodes[i] >= 0) totalMapped++;

        bool hasEyeBones = humanoidNodes[(int)HumanoidBoneId.LeftEye] >= 0 && humanoidNodes[(int)HumanoidBoneId.RightEye] >= 0;
        bool hasFingerBones = false;
        for (int b = (int)HumanoidBoneId.LeftThumbProximal; b <= (int)HumanoidBoneId.RightLittleDistal; b++)
        {
            if (humanoidNodes[b] >= 0) { hasFingerBones = true; break; }
        }

        bool hasValidSkinning = boneWeightAudit is { SkinCount: > 0, UniqueWeightedJointCount: > 0 };
        bool humanoidPassed = appearance.Passed && missingReq.Count == 0 && hasValidSkinning;

        if (missingReq.Count > 0)
        {
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Humanoid,
                "skeleton",
                "required_humanoid_bones",
                CharacterMissingSeverity.Blocking,
                $"缺少核心人形骨骼映射：{string.Join(", ", missingReq)}。",
                "保留造型模式（静态预览或手动挂接为配件）。"));
        }
        if (!hasValidSkinning)
        {
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Humanoid,
                "skinning",
                "weighted_skinning",
                CharacterMissingSeverity.Blocking,
                "模型缺少有效蒙皮（skins 或正顶点权重 JOINTS_0/WEIGHTS_0）。",
                "保留造型模式，不可驱动人形骨架动作。"));
        }
        if (boneWeightAudit is { HasWeightedOverflow: true })
        {
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Humanoid,
                "skinning",
                "gpu_bone_palette_overflow",
                CharacterMissingSeverity.Degraded,
                $"受权重关节数（{boneWeightAudit.UniqueWeightedJointCount}）超出 A 组 128 槽上限，溢出 {boneWeightAudit.OverflowedWeightedJointCount} 个关节。",
                "A 组将溢出关节折叠至最近已分配祖先，或切换至支持 >128 骨的渲染舞台。"));
        }
        if (humanoidPassed && !hasEyeBones)
        {
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Humanoid,
                "skeleton",
                "eye_bones",
                CharacterMissingSeverity.Optional,
                "未映射左右眼球骨骼（LeftEye/RightEye）。",
                "视线注意力仅由头颈骨骼与材质/贴图兜底。"));
        }

        string humanoidGuidance = humanoidPassed
            ? "先做站姿、步行、握刀校验，通过后开放完整人形演出。"
            : "未通过人形校验，保留造型模式（静态预览，可手动挂接为配件）。";

        var humanoid = new HumanoidCapabilityReport(
            Passed: humanoidPassed,
            HasExplicitVrmHumanoid: hasExplicitVrmHumanoid,
            UsedNameHeuristic: usedNameHeuristic,
            TotalMappedHumanoidBones: totalMapped,
            MappedRequiredBones: mappedReq,
            MissingRequiredBones: missingReq,
            HasEyeBones: hasEyeBones,
            HasFingerBones: hasFingerBones,
            HasValidSkinning: hasValidSkinning,
            EstimatedHeightMeters: estimatedHeightMeters,
            EstimatedHipHeightMeters: estimatedHipHeightMeters,
            BoneWeightAudit: boneWeightAudit,
            RequiredCalibrationChecks: CanonicalCalibrationChecks,
            FallbackGuidance: humanoidGuidance);

        // 3. Expression evaluation (separate VRM group count vs per-primitive morph target count!)
        var expression = EvaluateExpressions(appearance.Passed, expressionGroups, maxPrimTargets, morphTargets, missingItems);

        // 4. Fine Face Capture (52-channel ARKit calibration & degraded fallback map)
        var fineFace = EvaluateArkit52(expression.Passed, expressionGroups, morphTargets, missingItems);

        // 5. Attachment slots (Weapon, Wings, Headwear, Prop)
        var slots = BuildAttachmentSlots(humanoidNodes, nodeNames, missingItems);

        // Compute highest contiguous passed tier
        var highest = CharacterCapabilityTier.None;
        if (appearance.Passed)
        {
            highest = CharacterCapabilityTier.Appearance;
            if (humanoid.Passed)
            {
                highest = CharacterCapabilityTier.Humanoid;
                if (expression.Passed)
                {
                    highest = CharacterCapabilityTier.Expression;
                    if (fineFace.Passed)
                        highest = CharacterCapabilityTier.FineFaceCapture;
                }
            }
        }

        return new CharacterCapabilityReport(
            DisplayName: displayName,
            SourceLabel: sourceLabel,
            ReadOnlyVerified: true,
            HighestPassedTier: highest,
            Appearance: appearance,
            Humanoid: humanoid,
            Expression: expression,
            FineFaceCapture: fineFace,
            AttachmentSlots: slots,
            MissingItems: missingItems);
    }

    private static ExpressionCapabilityReport EvaluateExpressions(
        bool hasGeometry,
        IReadOnlyList<VrmExpressionGroupInfo> expressionGroups,
        int maxPrimTargets,
        List<MorphTargetEntry> morphTargets,
        List<CharacterMissingItem> missingItems)
    {
        var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool hasNeutralGroup = expressionGroups.Any(g =>
            g.PresetName.Equals("neutral", StringComparison.OrdinalIgnoreCase)
            || g.Name.Equals("neutral", StringComparison.OrdinalIgnoreCase));
        bool hasNeutralBaseline = hasGeometry && (hasNeutralGroup || morphTargets.Count > 0);

        foreach (var g in expressionGroups)
        {
            string p = g.PresetName.ToLowerInvariant();
            string n = g.Name.ToLowerInvariant();
            if (g.BindCount <= 0) continue;

            if (p is "blink" or "blink_l" or "blink_r" or "blinkleft" or "blinkright" || n.Contains("blink"))
                mapped.Add("blink");
            if (p is "joy" or "happy" or "fun" or "relaxed" or "angry" or "sorrow" or "sad" or "surprised"
                || n.Contains("joy") || n.Contains("fun") || n.Contains("angry") || n.Contains("sorrow") || n.Contains("surpris"))
                mapped.Add("emotion");
            if (p is "a" or "i" or "u" or "e" or "o" or "aa" or "ih" or "ou" or "ee" or "oh")
                mapped.Add("lip_sync");
        }

        foreach (var mt in morphTargets)
        {
            string n = mt.Name.ToLowerInvariant();
            if (n.Contains("eye_close") || n.Contains("eyeblink") || n == "blink" || n == "blink_l" || n == "blink_r")
                mapped.Add("blink");
            if (n.Contains("_joy") || n.Contains("_fun") || n.Contains("_angry") || n.Contains("_sorrow") || n.Contains("_surpris")
                || n.Contains("mouthsmile") || n.Contains("mouthfrown") || n.Contains("browdown") || n.Contains("browinnerup"))
                mapped.Add("emotion");
            if (n.EndsWith("mth_a") || n.EndsWith("mth_i") || n.EndsWith("mth_u") || n.EndsWith("mth_e") || n.EndsWith("mth_o")
                || n is "a" or "i" or "u" or "e" or "o" or "aa" or "oh"
                || n.Contains("jawopen") || n.Contains("mouthfunnel") || n.Contains("mouthpucker"))
                mapped.Add("lip_sync");
        }

        bool hasBlink = mapped.Contains("blink");
        bool hasEmotion = mapped.Contains("emotion");
        bool hasLipSync = mapped.Contains("lip_sync");

        var missing = new List<string>();
        if (!hasBlink) missing.Add("blink");
        if (!hasEmotion) missing.Add("emotion");
        if (!hasLipSync) missing.Add("lip_sync");

        bool hasAnyRealMorphOrBind = maxPrimTargets > 0 || expressionGroups.Any(g => g.BindCount > 0);
        bool passed = hasGeometry && hasNeutralBaseline && hasAnyRealMorphOrBind && (hasBlink || hasEmotion || hasLipSync);

        string guidance;
        if (!passed)
        {
            guidance = "未检测到可用表情或形变目标，保留中性基准；缺口型时用字幕和轻微点头替代。";
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Expression,
                "expression",
                "no_usable_expressions",
                CharacterMissingSeverity.Degraded,
                "模型缺少可用的眨眼、情绪或口型形变目标（VRM 表情组与单图元形变目标均不足）。",
                "仅保留中性脸；对话与反馈改用字幕与轻微点头。"));
        }
        else if (!hasLipSync)
        {
            guidance = "只驱动已映射的通道；缺口型时用字幕和轻微点头。";
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Expression,
                "expression",
                "missing_lip_sync",
                CharacterMissingSeverity.Degraded,
                "缺少口型（元音/jawOpen）映射通道。",
                "只驱动已映射的眨眼与情绪通道，缺口型时用字幕和轻微点头。"));
        }
        else if (missing.Count > 0)
        {
            guidance = $"只驱动已映射的通道（缺失：{string.Join(", ", missing)}）。";
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Expression,
                "expression",
                "partial_expression_channels",
                CharacterMissingSeverity.Degraded,
                $"表情通道部分缺失：{string.Join(", ", missing)}。",
                "只驱动已映射的通道，未映射通道自动静音。"));
        }
        else
        {
            guidance = "表情通道完整（中性基准、眨眼、情绪、口型均已映射），只驱动已映射的通道。";
        }

        return new ExpressionCapabilityReport(
            Passed: passed,
            HasNeutralBaseline: hasNeutralBaseline,
            HasBlink: hasBlink,
            HasEmotion: hasEmotion,
            HasLipSync: hasLipSync,
            VrmExpressionGroupCount: expressionGroups.Count,
            MaxMorphTargetsPerPrimitive: maxPrimTargets,
            UniqueMorphTargetCount: morphTargets.Count,
            VrmExpressionGroups: expressionGroups,
            MappedChannels: mapped.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            MissingChannels: missing,
            FallbackGuidance: guidance);
    }

    private static FineFaceCaptureCapabilityReport EvaluateArkit52(
        bool hasExpressions,
        IReadOnlyList<VrmExpressionGroupInfo> expressionGroups,
        List<MorphTargetEntry> morphTargets,
        List<CharacterMissingItem> missingItems)
    {
        var calibrations = new List<FaceCaptureChannelCalibration>(Arkit52Catalog.ChannelCount);
        var degraded = new List<FaceCaptureChannelCalibration>();
        var unsupported = new List<string>();
        int exactCount = 0;
        int coreExactMissing = 0;

        MorphTargetEntry? FindExact(string arkitName)
        {
            string norm = NormalizeToken(arkitName);
            foreach (var mt in morphTargets)
            {
                string mtNorm = NormalizeToken(mt.Name);
                if (mtNorm == norm || mtNorm.EndsWith(norm, StringComparison.Ordinal))
                    return mt;
            }
            return null;
        }

        MorphTargetEntry? FindTargetContaining(params string[] patterns)
        {
            foreach (var pat in patterns)
            {
                foreach (var mt in morphTargets)
                {
                    if (mt.Name.Contains(pat, StringComparison.OrdinalIgnoreCase))
                        return mt;
                }
            }
            return null;
        }

        MorphTargetEntry? FindTargetEnding(params string[] suffixes)
        {
            foreach (var suf in suffixes)
            {
                foreach (var mt in morphTargets)
                {
                    if (mt.Name.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                        return mt;
                }
            }
            return null;
        }

        foreach (var spec in Arkit52Catalog.CanonicalChannels)
        {
            if (FindExact(spec.Name) is { } exact)
            {
                exactCount++;
                calibrations.Add(new FaceCaptureChannelCalibration(
                    ChannelName: spec.Name,
                    Region: spec.Region,
                    SupportStatus: FaceCaptureSupportStatus.ExactTarget,
                    Bindings: [new FaceCaptureTargetBinding(exact.Name, exact.MeshIndex, exact.TargetIndex, 1.0f, 1f, 0f)],
                    MinRange: 0f,
                    MaxRange: 1f,
                    MutexGroup: spec.MutexGroup,
                    FallbackNote: string.Empty));
                continue;
            }

            if (spec.IsCoreFineCapture)
                coreExactMissing++;

            // Attempt degraded mapping to approximate VRM / VRoid expression targets
            var fbBindings = new List<FaceCaptureTargetBinding>();
            string fbNote = string.Empty;

            if (hasExpressions)
            {
                void AddIfFound(MorphTargetEntry? found, float scale, float asymSide, string note)
                {
                    if (found is { } m)
                    {
                        fbBindings.Add(new FaceCaptureTargetBinding(m.Name, m.MeshIndex, m.TargetIndex, scale, 1f, asymSide));
                        if (string.IsNullOrEmpty(fbNote)) fbNote = note;
                    }
                }

                switch (spec.Name)
                {
                    case "eyeBlinkLeft":
                        AddIfFound(FindTargetContaining("eye_close_l", "blink_l"), 1.0f, 0f, "降级映射到 VRM/VRoid 左眼闭眼目标");
                        if (fbBindings.Count == 0)
                            AddIfFound(FindTargetEnding("eye_close", "blink"), 1.0f, -1f, "降级映射到对称眨眼目标（左侧遮罩）");
                        break;
                    case "eyeBlinkRight":
                        AddIfFound(FindTargetContaining("eye_close_r", "blink_r"), 1.0f, 0f, "降级映射到 VRM/VRoid 右眼闭眼目标");
                        if (fbBindings.Count == 0)
                            AddIfFound(FindTargetEnding("eye_close", "blink"), 1.0f, +1f, "降级映射到对称眨眼目标（右侧遮罩）");
                        break;
                    case "eyeSquintLeft":
                        AddIfFound(FindTargetContaining("eye_joy_l"), 0.85f, 0f, "降级映射到左眼笑眼眯眼目标");
                        break;
                    case "eyeSquintRight":
                        AddIfFound(FindTargetContaining("eye_joy_r"), 0.85f, 0f, "降级映射到右眼笑眼眯眼目标");
                        break;
                    case "eyeWideLeft":
                        AddIfFound(FindTargetContaining("eye_surprised"), 0.85f, -1f, "降级映射到惊讶睁眼目标（左侧遮罩）");
                        break;
                    case "eyeWideRight":
                        AddIfFound(FindTargetContaining("eye_surprised"), 0.85f, +1f, "降级映射到惊讶睁眼目标（右侧遮罩）");
                        break;
                    case "jawOpen":
                        AddIfFound(FindTargetEnding("mth_a", "_a"), 1.0f, 0f, "降级映射到元音 A 张口目标");
                        break;
                    case "mouthFunnel":
                        AddIfFound(FindTargetEnding("mth_o", "_o"), 0.90f, 0f, "降级映射到元音 O 拢嘴目标");
                        break;
                    case "mouthPucker":
                        AddIfFound(FindTargetEnding("mth_u", "_u"), 0.90f, 0f, "降级映射到元音 U 嘟嘴目标");
                        break;
                    case "mouthSmileLeft":
                        AddIfFound(FindTargetContaining("mth_up", "mth_fun", "mth_joy"), 0.90f, -1f, "降级映射到笑容嘴角目标（左侧遮罩）");
                        break;
                    case "mouthSmileRight":
                        AddIfFound(FindTargetContaining("mth_up", "mth_fun", "mth_joy"), 0.90f, +1f, "降级映射到笑容嘴角目标（右侧遮罩）");
                        break;
                    case "mouthFrownLeft":
                        AddIfFound(FindTargetContaining("mth_down", "mth_sorrow", "mth_angry"), 0.85f, -1f, "降级映射到撇嘴目标（左侧遮罩）");
                        break;
                    case "mouthFrownRight":
                        AddIfFound(FindTargetContaining("mth_down", "mth_sorrow", "mth_angry"), 0.85f, +1f, "降级映射到撇嘴目标（右侧遮罩）");
                        break;
                    case "mouthStretchLeft":
                        AddIfFound(FindTargetEnding("mth_i", "_i"), 0.70f, -1f, "降级映射到元音 I 拉伸嘴角目标（左侧遮罩）");
                        break;
                    case "mouthStretchRight":
                        AddIfFound(FindTargetEnding("mth_i", "_i"), 0.70f, +1f, "降级映射到元音 I 拉伸嘴角目标（右侧遮罩）");
                        break;
                    case "mouthLowerDownLeft":
                        AddIfFound(FindTargetEnding("mth_e", "_e"), 0.65f, -1f, "降级映射到元音 E 下唇目标（左侧遮罩）");
                        break;
                    case "mouthLowerDownRight":
                        AddIfFound(FindTargetEnding("mth_e", "_e"), 0.65f, +1f, "降级映射到元音 E 下唇目标（右侧遮罩）");
                        break;
                    case "browDownLeft":
                        AddIfFound(FindTargetContaining("brw_angry"), 0.90f, -1f, "降级映射到愤怒压眉目标（左侧遮罩）");
                        break;
                    case "browDownRight":
                        AddIfFound(FindTargetContaining("brw_angry"), 0.90f, +1f, "降级映射到愤怒压眉目标（右侧遮罩）");
                        break;
                    case "browInnerUp":
                        AddIfFound(FindTargetContaining("brw_sorrow"), 0.90f, 0f, "降级映射到忧伤内挑眉目标");
                        break;
                    case "browOuterUpLeft":
                        AddIfFound(FindTargetContaining("brw_surprised", "brw_joy"), 0.85f, -1f, "降级映射到惊讶外挑眉目标（左侧遮罩）");
                        break;
                    case "browOuterUpRight":
                        AddIfFound(FindTargetContaining("brw_surprised", "brw_joy"), 0.85f, +1f, "降级映射到惊讶外挑眉目标（右侧遮罩）");
                        break;
                    case "cheekSquintLeft":
                        AddIfFound(FindTargetContaining("eye_joy_l"), 0.60f, 0f, "降级映射到左侧笑眼提颊近似目标");
                        break;
                    case "cheekSquintRight":
                        AddIfFound(FindTargetContaining("eye_joy_r"), 0.60f, 0f, "降级映射到右侧笑眼提颊近似目标");
                        break;
                    default:
                        break;
                }
            }

            if (fbBindings.Count > 0)
            {
                var entry = new FaceCaptureChannelCalibration(
                    ChannelName: spec.Name,
                    Region: spec.Region,
                    SupportStatus: FaceCaptureSupportStatus.DegradedFallback,
                    Bindings: fbBindings,
                    MinRange: 0f,
                    MaxRange: 1f,
                    MutexGroup: spec.MutexGroup,
                    FallbackNote: fbNote);
                calibrations.Add(entry);
                degraded.Add(entry);
            }
            else
            {
                var entry = new FaceCaptureChannelCalibration(
                    ChannelName: spec.Name,
                    Region: spec.Region,
                    SupportStatus: FaceCaptureSupportStatus.Unsupported,
                    Bindings: Array.Empty<FaceCaptureTargetBinding>(),
                    MinRange: 0f,
                    MaxRange: 1f,
                    MutexGroup: spec.MutexGroup,
                    FallbackNote: "未支持（缺失对应精细面捕形变目标）");
                calibrations.Add(entry);
                unsupported.Add(spec.Name);
            }
        }

        // Passing Tier 4 requires true ARKit 52 calibration coverage (>= 40 exact channels & all 10 core eye/jaw/mouth/brow exact)
        bool passed = hasExpressions && exactCount >= 40 && coreExactMissing == 0;
        string guidance;
        if (passed)
        {
            guidance = $"已通过 52 通道精细面捕标定（精确 {exactCount}/52，降级 {degraded.Count}，未支持 {unsupported.Count}）。";
        }
        else if (degraded.Count > 0)
        {
            guidance = $"仅支持常规表情与部分 ARKit 降级映射（精确 {exactCount}/52，降级 {degraded.Count}，未支持 {unsupported.Count}）；缺失项已报告为未支持。";
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.FineFaceCapture,
                "fine_face_capture",
                "arkit_52_incomplete",
                CharacterMissingSeverity.Optional,
                $"52 通道 ARKit 精细面捕未完整标定（精确 {exactCount}，降级 {degraded.Count}，未支持 {unsupported.Count}）。",
                "使用降级映射表驱动相近 VRM 表情，其余缺失通道静默并报告为未支持。"));
        }
        else
        {
            guidance = "未支持 52 通道精细面捕，全部输入通道标记为未支持。";
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.FineFaceCapture,
                "fine_face_capture",
                "arkit_52_unsupported",
                CharacterMissingSeverity.Optional,
                "模型不包含任何 ARKit 52 精细面捕目标或可降级表情映射。",
                "禁用精细面捕通道。"));
        }

        return new FineFaceCaptureCapabilityReport(
            Passed: passed,
            TotalInputChannelCount: Arkit52Catalog.ChannelCount,
            ExactSupportedCount: exactCount,
            DegradedFallbackCount: degraded.Count,
            UnsupportedCount: unsupported.Count,
            Calibrations: calibrations,
            DegradedFallbackMap: degraded,
            UnsupportedChannels: unsupported,
            FallbackGuidance: guidance);
    }

    private static IReadOnlyList<CharacterAttachmentSlot> BuildAttachmentSlots(
        int[] humanoidNodes,
        string[] nodeNames,
        List<CharacterMissingItem> missingItems)
    {
        string NodeNameOf(int idx) => (uint)idx < (uint)nodeNames.Length ? nodeNames[idx] : string.Empty;

        CharacterAttachmentSlot BindSlot(
            string slotId,
            CharacterSlotCategory category,
            HumanoidBoneId[] candidateBones,
            Vector3 localPos,
            Quaternion localRot,
            Vector3 localScale,
            SlotMirrorRule mirrorRule,
            string? mirroredSlotId)
        {
            foreach (var bone in candidateBones)
            {
                int nIdx = humanoidNodes[(int)bone];
                if (nIdx >= 0)
                {
                    return new CharacterAttachmentSlot(
                        SlotId: slotId,
                        Category: category,
                        ParentBone: bone,
                        ParentNodeIndex: nIdx,
                        ParentNodeName: NodeNameOf(nIdx),
                        IsBound: true,
                        LocalPosition: localPos,
                        LocalRotation: localRot,
                        LocalScale: localScale,
                        MirrorRule: mirrorRule,
                        MirroredSlotId: mirroredSlotId,
                        MissingReason: null);
                }
            }

            var primary = candidateBones[0];
            string reason = $"缺少父骨骼映射（期望 {string.Join("/", candidateBones)}），无法自动绑定 {slotId} 插槽。";
            missingItems.Add(new CharacterMissingItem(
                CharacterCapabilityTier.Humanoid,
                "attachment_slot",
                slotId,
                CharacterMissingSeverity.Degraded,
                reason,
                "需在模型体检工作区手动指定挂接父骨或禁用对应配饰/武器插槽。"));

            return new CharacterAttachmentSlot(
                SlotId: slotId,
                Category: category,
                ParentBone: primary,
                ParentNodeIndex: -1,
                ParentNodeName: string.Empty,
                IsBound: false,
                LocalPosition: localPos,
                LocalRotation: localRot,
                LocalScale: localScale,
                MirrorRule: mirrorRule,
                MirroredSlotId: mirroredSlotId,
                MissingReason: reason);
        }

        return
        [
            BindSlot(
                slotId: "weapon.primary",
                category: CharacterSlotCategory.Weapon,
                candidateBones: [HumanoidBoneId.RightHand],
                localPos: new Vector3(-0.083f, 0.015f, 0.025f),
                localRot: Quaternion.Identity,
                localScale: Vector3.One,
                mirrorRule: SlotMirrorRule.SwapLeftRightBone,
                mirroredSlotId: "weapon.secondary"),
            BindSlot(
                slotId: "weapon.secondary",
                category: CharacterSlotCategory.Weapon,
                candidateBones: [HumanoidBoneId.LeftHand],
                localPos: new Vector3(0.083f, 0.015f, 0.025f),
                localRot: Quaternion.Identity,
                localScale: Vector3.One,
                mirrorRule: SlotMirrorRule.SwapLeftRightBone,
                mirroredSlotId: "weapon.primary"),
            BindSlot(
                slotId: "back.wings",
                category: CharacterSlotCategory.Wings,
                candidateBones: [HumanoidBoneId.UpperChest, HumanoidBoneId.Chest, HumanoidBoneId.Spine],
                localPos: new Vector3(0f, 0.06f, -0.14f),
                localRot: Quaternion.Identity,
                localScale: Vector3.One,
                mirrorRule: SlotMirrorRule.MirrorX,
                mirroredSlotId: null),
            BindSlot(
                slotId: "head.accessory",
                category: CharacterSlotCategory.Headwear,
                candidateBones: [HumanoidBoneId.Head],
                localPos: new Vector3(0f, 0.16f, 0.01f),
                localRot: Quaternion.Identity,
                localScale: Vector3.One,
                mirrorRule: SlotMirrorRule.MirrorX,
                mirroredSlotId: null),
            BindSlot(
                slotId: "prop.sign",
                category: CharacterSlotCategory.Prop,
                candidateBones: [HumanoidBoneId.RightHand, HumanoidBoneId.LeftHand],
                localPos: new Vector3(0f, 0.08f, 0.04f),
                localRot: Quaternion.Identity,
                localScale: Vector3.One,
                mirrorRule: SlotMirrorRule.SwapLeftRightBone,
                mirroredSlotId: null)
        ];
    }

    private static string[] ReadTargetNames(JsonElement el)
    {
        if (el.TryGetProperty("extras", out var ex) && ex.TryGetProperty("targetNames", out var tn) && tn.ValueKind == JsonValueKind.Array)
            return tn.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToArray();
        return Array.Empty<string>();
    }

    private static string NormalizeToken(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
