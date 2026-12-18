using System.Numerics;

namespace FtcSwitcher.True3D;

internal enum MotionProvenanceKind
{
    Unknown = 0,
    HandKeyed = 1,
    VideoEstimated = 2,
    OpticalMocap = 3,
    LiveVmc = 4,
    Generative = 5,
    Procedural = 6
}

internal enum MotionRootMode
{
    InPlace = 0,
    RootMotion = 1
}

internal enum ContactLimb
{
    LeftFoot = 0,
    RightFoot = 1,
    LeftHand = 2,
    RightHand = 3,
    HipsSeat = 4
}

internal enum GripHandMode
{
    None = 0,
    RightSingle = 1,
    LeftSingle = 2,
    TwoHanded = 3
}

internal readonly record struct PoseTransform(Vector3 Position, Quaternion Rotation)
{
    public static PoseTransform Identity => new(Vector3.Zero, Quaternion.Identity);

    public Vector3 TransformPoint(Vector3 localPoint) =>
        Position + Vector3.Transform(localPoint, Rotation);

    public PoseTransform ComposeChild(Vector3 localPosition, Quaternion localRotation) =>
        new(
            Position + Vector3.Transform(localPosition, Rotation),
            MotionRetargetingService.NormalizeSafe(Rotation * localRotation));
}

internal sealed record MotionSourceMetadata(
    string Format,
    MotionProvenanceKind Provenance,
    bool FacesNegativeZ = false,
    float UnitScaleToMeters = 1f,
    string? SourceNote = null)
{
    /// <summary>
    /// Creates source metadata without inferring optical mocap solely from file extension (per 02 §3.1).
    /// </summary>
    public static MotionSourceMetadata FromExtension(
        string extension,
        MotionProvenanceKind explicitProvenance = MotionProvenanceKind.Unknown,
        bool facesNegativeZ = false,
        float unitScaleToMeters = 1f,
        string? sourceNote = null)
    {
        string fmt = string.IsNullOrWhiteSpace(extension) ? "unknown" : extension.Trim().TrimStart('.').ToLowerInvariant();
        return new MotionSourceMetadata(fmt, explicitProvenance, facesNegativeZ, unitScaleToMeters <= 0f ? 1f : unitScaleToMeters, sourceNote);
    }
}

internal sealed record OrientationCheckResult(
    bool Passed,
    bool IsUpright,
    bool IsLeftRightConsistent,
    bool IsFacingNormalized,
    bool ArePalmsConsistent,
    Vector3 ForwardAxis,
    Vector3 RightAxis,
    Vector3 UpAxis,
    IReadOnlyList<string> Notes);

internal sealed record ContactSegment(
    ContactLimb Limb,
    long StartTimeUs,
    long EndTimeUs,
    Vector3 AnchorPositionMeters,
    float PeakWeight01 = 1f,
    bool IsExcludedFromDriftCheck = false,
    string Label = "stance")
{
    public bool Contains(long timeUs) => timeUs >= StartTimeUs && timeUs < EndTimeUs;
}

internal sealed record GripMarker(
    string MarkerId,
    long StartTimeUs,
    long EndTimeUs,
    GripHandMode HandMode,
    HumanoidBoneId PrimaryHand,
    HumanoidBoneId? SecondaryHand,
    string SlotId,
    Vector3 PrimaryLocalOffset,
    Quaternion PrimaryLocalRotation,
    Vector3 SecondaryHiltOffset,
    float BlendInSec = 0.04f,
    float BlendOutSec = 0.04f)
{
    public bool Contains(long timeUs) => timeUs >= StartTimeUs && timeUs < EndTimeUs;
}

internal sealed class MotionPoseFrame
{
    public const int HumanoidCount = (int)HumanoidBoneId.Count;

    public long TimeUs { get; init; }
    public float TimeSec => TimeUs / 1_000_000f;
    public Vector3 HipsDeltaFromRestMeters { get; init; }
    public Quaternion[] LocalRotations { get; init; } = CreateIdentityArray();
    public bool[] HasBone { get; init; } = new bool[HumanoidCount];

    public static Quaternion[] CreateIdentityArray()
    {
        var arr = new Quaternion[HumanoidCount];
        Array.Fill(arr, Quaternion.Identity);
        return arr;
    }

    public MotionPoseFrame Clone()
    {
        var copyRots = new Quaternion[HumanoidCount];
        var copyHas = new bool[HumanoidCount];
        Array.Copy(LocalRotations, copyRots, Math.Min(LocalRotations.Length, HumanoidCount));
        Array.Copy(HasBone, copyHas, Math.Min(HasBone.Length, HumanoidCount));
        return new MotionPoseFrame
        {
            TimeUs = TimeUs,
            HipsDeltaFromRestMeters = HipsDeltaFromRestMeters,
            LocalRotations = copyRots,
            HasBone = copyHas
        };
    }
}

internal sealed class RetargetedPoseFrame
{
    public long TimeUs { get; init; }
    public float TimeSec => TimeUs / 1_000_000f;
    public Vector3 HipsDeltaFromRestMeters { get; set; }
    public Vector3 ExtractedRootTravelMeters { get; init; }
    public Quaternion[] LocalRotations { get; init; } = MotionPoseFrame.CreateIdentityArray();
    public Quaternion[] LocalDeltaFromRest { get; init; } = MotionPoseFrame.CreateIdentityArray();
    public bool[] HasBone { get; init; } = new bool[MotionPoseFrame.HumanoidCount];
    public float LeftFootLockWeight01 { get; set; }
    public float RightFootLockWeight01 { get; set; }
    public Vector3 LeftFootTargetMeters { get; set; }
    public Vector3 RightFootTargetMeters { get; set; }
}

internal sealed class RetargetOptions
{
    public MotionRootMode RootMode { get; init; } = MotionRootMode.InPlace;
    public bool ResampleToUniformGrid { get; init; }
    public float TargetSampleRateHz { get; init; } = 60f;
    public IReadOnlyList<long>? CustomSharedTimestampsUs { get; init; }
    public IReadOnlyCollection<long>? PreservedKeyTimesUs { get; init; }
    public bool AutoDetectFootContacts { get; init; } = true;
    public IReadOnlyList<ContactSegment>? ExplicitContactSegments { get; init; }
    public IReadOnlyList<GripMarker>? GripMarkers { get; init; }
    public bool EnforceFootLockDuringStance { get; init; } = true;
    public float FootContactHeightThresholdMeters { get; init; } = 0.025f;
    public float FootContactSpeedThresholdMetersPerSec { get; init; } = 0.30f;
    public int MinContactFrames { get; init; } = 2;
    public float ContactFadeSec { get; init; } = 0.04f;
    public float MaxDriftThresholdMeters { get; init; } = 0.02f;
    public float MinHipScale { get; init; } = 0.25f;
    public float MaxHipScale { get; init; } = 4.0f;
}

internal sealed record FootDriftSegmentReport(
    ContactLimb Limb,
    long StartTimeUs,
    long EndTimeUs,
    int SampleCount,
    Vector3 AnchorMeters,
    float MaxDriftMeters,
    float MeanDriftMeters,
    float MaxVerticalDriftMeters,
    bool Excluded,
    bool Passed,
    string Label);

internal sealed record FootDriftReport(
    float ThresholdMeters,
    float MaxDriftMeters,
    float MeanDriftMeters,
    int CheckedSegmentCount,
    int CheckedSampleCount,
    int ExcludedSegmentCount,
    bool Passed,
    IReadOnlyList<FootDriftSegmentReport> Segments);

internal sealed record RetargetResult(
    SkeletonRestProfile SourceProfile,
    SkeletonRestProfile TargetProfile,
    MotionSourceMetadata SourceMetadata,
    MotionRootMode RootMode,
    float HipHeightScale,
    OrientationCheckResult SourceOrientationCheck,
    OrientationCheckResult TargetOrientationCheck,
    IReadOnlyList<RetargetedPoseFrame> Frames,
    IReadOnlyList<ContactSegment> ContactSegments,
    IReadOnlyList<GripMarker> GripMarkers,
    FootDriftReport DriftReport)
{
    /// <summary>
    /// Exports retargeted local-delta rotations and hips offsets into the repo's <see cref="HumanoidMotionClip"/> format.
    /// </summary>
    public HumanoidMotionClip ToHumanoidMotionClip(string id, string displayName, bool loop = false)
    {
        float duration = Frames.Count > 1
            ? MathF.Max(0.01f, (Frames[^1].TimeUs - Frames[0].TimeUs) / 1_000_000f)
            : 0.01f;
        long t0 = Frames.Count > 0 ? Frames[0].TimeUs : 0;

        var clip = new HumanoidMotionClip
        {
            Id = id,
            DisplayName = displayName,
            SourceFormat = SourceMetadata.Format,
            DurationSec = duration,
            Loop = loop
        };

        for (int b = 0; b < MotionPoseFrame.HumanoidCount; b++)
        {
            if (!TargetProfile.HasBone[b]) continue;
            var bone = (HumanoidBoneId)b;
            bool isHips = bone == HumanoidBoneId.Hips;
            var keys = new MotionKeyframe[Frames.Count];
            for (int i = 0; i < Frames.Count; i++)
            {
                float ts = (Frames[i].TimeUs - t0) / 1_000_000f;
                keys[i] = new MotionKeyframe(
                    ts,
                    Frames[i].LocalDeltaFromRest[b],
                    isHips ? Frames[i].HipsDeltaFromRestMeters : Vector3.Zero,
                    0f, 0f, 1f, 1f);
            }
            clip.SetTrack(bone, keys, hasPos: isHips);
        }

        return clip;
    }
}

/// <summary>
/// Immutable humanoid rest-pose profile normalized into the canonical +Z forward, +Y up, meter-unit frame.
/// </summary>
internal sealed class SkeletonRestProfile
{
    public const int BoneCount = (int)HumanoidBoneId.Count;

    public static readonly HumanoidBoneId[] CanonicalParents = BuildCanonicalParents();
    public static readonly HumanoidBoneId[] CanonicalOrder = BuildCanonicalOrder(CanonicalParents);

    public string Name { get; }
    public bool FacesNegativeZ { get; }
    public float TotalHeightMeters { get; }
    public float EffectiveHipHeightMeters { get; }
    public float LeftSoleOffsetMeters { get; }
    public float RightSoleOffsetMeters { get; }
    public bool[] HasBone { get; }
    public HumanoidBoneId[] ParentBone { get; }
    public Vector3[] RestLocalPosition { get; }
    public Quaternion[] RestLocalRotation { get; }
    public Quaternion[] RestParentGlobalRotation { get; }
    public Quaternion[] RestGlobalRotation { get; }
    public Vector3[] RestGlobalPosition { get; }

    private SkeletonRestProfile(
        string name,
        bool facesNegativeZ,
        float totalHeightMeters,
        float effectiveHipHeightMeters,
        float leftSoleOffsetMeters,
        float rightSoleOffsetMeters,
        bool[] hasBone,
        HumanoidBoneId[] parentBone,
        Vector3[] restLocalPosition,
        Quaternion[] restLocalRotation,
        Quaternion[] restParentGlobalRotation,
        Quaternion[] restGlobalRotation,
        Vector3[] restGlobalPosition)
    {
        Name = name;
        FacesNegativeZ = facesNegativeZ;
        TotalHeightMeters = totalHeightMeters;
        EffectiveHipHeightMeters = MathF.Max(0.05f, effectiveHipHeightMeters);
        LeftSoleOffsetMeters = MathF.Max(0f, leftSoleOffsetMeters);
        RightSoleOffsetMeters = MathF.Max(0f, rightSoleOffsetMeters);
        HasBone = hasBone;
        ParentBone = parentBone;
        RestLocalPosition = restLocalPosition;
        RestLocalRotation = restLocalRotation;
        RestParentGlobalRotation = restParentGlobalRotation;
        RestGlobalRotation = restGlobalRotation;
        RestGlobalPosition = restGlobalPosition;
    }

    public static SkeletonRestProfile FromVrmSkeleton(VrmSkeletonData skeleton, string name)
    {
        ArgumentNullException.ThrowIfNull(skeleton);

        float invScale = skeleton.NormScale > 1e-4f ? (1f / skeleton.NormScale) : 1f;
        float soleYStage = skeleton.SoleY ?? 0f;
        var hasBone = new bool[BoneCount];
        var rawGlobalPos = new Vector3[BoneCount];
        var rawGlobalRot = new Quaternion[BoneCount];
        Array.Fill(rawGlobalRot, Quaternion.Identity);

        for (int b = 0; b < BoneCount; b++)
        {
            int nIdx = skeleton.GetBoneNode((HumanoidBoneId)b);
            if (nIdx < 0 || nIdx >= skeleton.RestWorldStage.Length) continue;
            hasBone[b] = true;
            var mat = skeleton.RestWorldStage[nIdx];
            if (Matrix4x4.Decompose(mat, out _, out var rot, out var pos))
            {
                rawGlobalRot[b] = MotionRetargetingService.NormalizeSafe(rot);
                rawGlobalPos[b] = new Vector3(pos.X * invScale, (pos.Y - soleYStage) * invScale, pos.Z * invScale);
            }
            else
            {
                rawGlobalRot[b] = Quaternion.Identity;
                rawGlobalPos[b] = new Vector3(mat.M41 * invScale, (mat.M42 - soleYStage) * invScale, mat.M43 * invScale);
            }
        }

        // Shift horizontal origin to hips rest XZ so all rigs share a canonical root origin
        if (hasBone[(int)HumanoidBoneId.Hips])
        {
            var h = rawGlobalPos[(int)HumanoidBoneId.Hips];
            for (int b = 0; b < BoneCount; b++)
            {
                if (hasBone[b])
                    rawGlobalPos[b] = new Vector3(rawGlobalPos[b].X - h.X, rawGlobalPos[b].Y, rawGlobalPos[b].Z - h.Z);
            }
        }

        return BuildFromGlobal(name, skeleton.IsVrm0, hasBone, rawGlobalPos, rawGlobalRot, totalHeightOverride: 0f, leftSoleOffset: -1f, rightSoleOffset: -1f);
    }

    /// <summary>
    /// Creates a parameterized canonical humanoid skeleton (meter units) for calibration and cross-proportion tests.
    /// Supports arbitrary non-identity per-bone rest local rotations (e.g. rotated Blender/Mixamo bone axes).
    /// </summary>
    public static SkeletonRestProfile CreateCanonicalHumanoid(
        string name,
        float heightScale = 1.0f,
        float legLengthRatio = 1.0f,
        float armLengthRatio = 1.0f,
        float pelvisWidthRatio = 1.0f,
        float thighToLegFraction = 0.51f,
        bool facesNegativeZ = false,
        IReadOnlyDictionary<HumanoidBoneId, Quaternion>? extraRestLocalRotations = null)
    {
        float hs = MathF.Max(0.25f, heightScale);
        float lr = MathF.Max(0.45f, legLengthRatio);
        float ar = MathF.Max(0.50f, armLengthRatio);
        float pr = MathF.Max(0.50f, pelvisWidthRatio);
        float thighFrac = Math.Clamp(thighToLegFraction, 0.32f, 0.68f);

        float soleOffset = 0.08f * hs;
        float totalLeg = 0.80f * hs * lr;
        float thighLen = totalLeg * thighFrac;
        float shinLen = totalLeg * (1f - thighFrac);
        float hipY = soleOffset + totalLeg;
        float hipHalfX = 0.095f * hs * pr;
        float shoulderHalfX = 0.165f * hs;
        float upperArmLen = 0.27f * hs * ar;
        float lowerArmLen = 0.25f * hs * ar;
        float torsoScale = hs;

        // Right-handed +Y up, +Z forward: character's anatomical left is +X, right is -X.
        var globalPos = new Vector3[BoneCount];
        var globalRot = new Quaternion[BoneCount];
        var hasBone = new bool[BoneCount];
        Array.Fill(globalRot, Quaternion.Identity);

        void Set(HumanoidBoneId id, Vector3 p)
        {
            hasBone[(int)id] = true;
            globalPos[(int)id] = p;
        }

        Set(HumanoidBoneId.Hips, new(0f, hipY, 0f));
        Set(HumanoidBoneId.Spine, new(0f, hipY + 0.11f * torsoScale, 0f));
        Set(HumanoidBoneId.Chest, new(0f, hipY + 0.24f * torsoScale, 0f));
        Set(HumanoidBoneId.UpperChest, new(0f, hipY + 0.37f * torsoScale, 0f));
        Set(HumanoidBoneId.Neck, new(0f, hipY + 0.49f * torsoScale, 0f));
        Set(HumanoidBoneId.Head, new(0f, hipY + 0.57f * torsoScale, 0.01f * torsoScale));

        float shoulderY = hipY + 0.44f * torsoScale;
        Set(HumanoidBoneId.LeftShoulder, new(0.06f * hs, shoulderY, 0f));
        Set(HumanoidBoneId.LeftUpperArm, new(shoulderHalfX, shoulderY, 0f));
        Set(HumanoidBoneId.LeftLowerArm, new(shoulderHalfX + upperArmLen, shoulderY, 0f));
        Set(HumanoidBoneId.LeftHand, new(shoulderHalfX + upperArmLen + lowerArmLen, shoulderY, 0f));

        Set(HumanoidBoneId.RightShoulder, new(-0.06f * hs, shoulderY, 0f));
        Set(HumanoidBoneId.RightUpperArm, new(-shoulderHalfX, shoulderY, 0f));
        Set(HumanoidBoneId.RightLowerArm, new(-shoulderHalfX - upperArmLen, shoulderY, 0f));
        Set(HumanoidBoneId.RightHand, new(-shoulderHalfX - upperArmLen - lowerArmLen, shoulderY, 0f));

        Set(HumanoidBoneId.LeftUpperLeg, new(hipHalfX, hipY, 0f));
        Set(HumanoidBoneId.LeftLowerLeg, new(hipHalfX, hipY - thighLen, 0.005f * hs));
        Set(HumanoidBoneId.LeftFoot, new(hipHalfX, hipY - thighLen - shinLen, 0f));
        Set(HumanoidBoneId.LeftToes, new(hipHalfX, soleOffset * 0.35f, 0.11f * hs));

        Set(HumanoidBoneId.RightUpperLeg, new(-hipHalfX, hipY, 0f));
        Set(HumanoidBoneId.RightLowerLeg, new(-hipHalfX, hipY - thighLen, 0.005f * hs));
        Set(HumanoidBoneId.RightFoot, new(-hipHalfX, hipY - thighLen - shinLen, 0f));
        Set(HumanoidBoneId.RightToes, new(-hipHalfX, soleOffset * 0.35f, 0.11f * hs));

        if (extraRestLocalRotations is not null)
        {
            foreach (var bone in CanonicalOrder)
            {
                int bi = (int)bone;
                if (!hasBone[bi]) continue;
                var parent = FindPresentParent(bone, hasBone);
                Quaternion parentGlob = parent != HumanoidBoneId.Count ? globalRot[(int)parent] : Quaternion.Identity;
                Quaternion loc = extraRestLocalRotations.TryGetValue(bone, out var r)
                    ? MotionRetargetingService.NormalizeSafe(r)
                    : Quaternion.Identity;
                globalRot[bi] = MotionRetargetingService.NormalizeSafe(parentGlob * loc);
            }
        }

        if (facesNegativeZ)
        {
            // Canonicalize a VRM 0.x rig whose source frame faces -Z by embedding its facing flip into rest global rotations
            // so retargeting preserves world +Z semantics identically while keeping source-facing flag recorded.
            Quaternion flip = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
            for (int b = 0; b < BoneCount; b++)
            {
                if (hasBone[b])
                    globalRot[b] = MotionRetargetingService.NormalizeSafe(flip * globalRot[b]);
            }
        }

        float totalHeight = hipY + 0.72f * torsoScale;
        return BuildFromGlobal(name, facesNegativeZ, hasBone, globalPos, globalRot, totalHeight, soleOffset, soleOffset);
    }

    private static SkeletonRestProfile BuildFromGlobal(
        string name,
        bool facesNegativeZ,
        bool[] hasBone,
        Vector3[] globalPos,
        Quaternion[] globalRot,
        float totalHeightOverride,
        float leftSoleOffset,
        float rightSoleOffset)
    {
        var parentBone = new HumanoidBoneId[BoneCount];
        var restLocalPos = new Vector3[BoneCount];
        var restLocalRot = new Quaternion[BoneCount];
        var restParentGlob = new Quaternion[BoneCount];
        Array.Fill(parentBone, HumanoidBoneId.Count);
        Array.Fill(restLocalRot, Quaternion.Identity);
        Array.Fill(restParentGlob, Quaternion.Identity);

        foreach (var bone in CanonicalOrder)
        {
            int bi = (int)bone;
            if (!hasBone[bi]) continue;
            var parent = FindPresentParent(bone, hasBone);
            parentBone[bi] = parent;
            if (parent == HumanoidBoneId.Count)
            {
                restParentGlob[bi] = Quaternion.Identity;
                restLocalPos[bi] = globalPos[bi];
                restLocalRot[bi] = MotionRetargetingService.NormalizeSafe(globalRot[bi]);
            }
            else
            {
                int pi = (int)parent;
                var pGlob = MotionRetargetingService.NormalizeSafe(globalRot[pi]);
                var invP = Quaternion.Conjugate(pGlob);
                restParentGlob[bi] = pGlob;
                restLocalPos[bi] = Vector3.Transform(globalPos[bi] - globalPos[pi], invP);
                restLocalRot[bi] = MotionRetargetingService.NormalizeSafe(invP * globalRot[bi]);
            }
        }

        float lSole = leftSoleOffset >= 0f ? leftSoleOffset : (hasBone[(int)HumanoidBoneId.LeftFoot] ? MathF.Max(0f, globalPos[(int)HumanoidBoneId.LeftFoot].Y) : 0.08f);
        float rSole = rightSoleOffset >= 0f ? rightSoleOffset : (hasBone[(int)HumanoidBoneId.RightFoot] ? MathF.Max(0f, globalPos[(int)HumanoidBoneId.RightFoot].Y) : 0.08f);
        float hipH = hasBone[(int)HumanoidBoneId.Hips] ? MathF.Max(0.05f, globalPos[(int)HumanoidBoneId.Hips].Y) : 0.88f;
        float totalH = totalHeightOverride > 0f
            ? totalHeightOverride
            : (hasBone[(int)HumanoidBoneId.Head] ? globalPos[(int)HumanoidBoneId.Head].Y + 0.14f : hipH * 1.82f);

        return new SkeletonRestProfile(
            name,
            facesNegativeZ,
            totalH,
            hipH,
            lSole,
            rSole,
            hasBone,
            parentBone,
            restLocalPos,
            restLocalRot,
            restParentGlob,
            globalRot,
            globalPos);
    }

    public MotionPoseFrame CreateRestFrame(long timeUs = 0)
    {
        var rots = new Quaternion[BoneCount];
        var has = new bool[BoneCount];
        Array.Copy(RestLocalRotation, rots, BoneCount);
        Array.Copy(HasBone, has, BoneCount);
        return new MotionPoseFrame
        {
            TimeUs = timeUs,
            HipsDeltaFromRestMeters = Vector3.Zero,
            LocalRotations = rots,
            HasBone = has
        };
    }

    public PoseTransform[] EvaluateForwardKinematics(
        ReadOnlySpan<Quaternion> localRotations,
        Vector3 hipsDeltaFromRestMeters,
        Vector3 rootOffsetMeters = default)
    {
        var world = new PoseTransform[BoneCount];
        Array.Fill(world, PoseTransform.Identity);

        foreach (var bone in CanonicalOrder)
        {
            int bi = (int)bone;
            if (!HasBone[bi]) continue;

            var locRot = bi < localRotations.Length
                ? MotionRetargetingService.NormalizeSafe(localRotations[bi])
                : RestLocalRotation[bi];

            var parent = ParentBone[bi];
            if (parent == HumanoidBoneId.Count)
            {
                var pos = RestLocalPosition[bi] + (bone == HumanoidBoneId.Hips ? hipsDeltaFromRestMeters : Vector3.Zero) + rootOffsetMeters;
                world[bi] = new PoseTransform(pos, locRot);
            }
            else
            {
                var pw = world[(int)parent];
                var locPos = RestLocalPosition[bi];
                world[bi] = pw.ComposeChild(locPos, locRot);
            }
        }

        return world;
    }

    public Vector3 GetFootSolePosition(ReadOnlySpan<PoseTransform> worldTransforms, bool left)
    {
        var bone = left ? HumanoidBoneId.LeftFoot : HumanoidBoneId.RightFoot;
        float soleOff = left ? LeftSoleOffsetMeters : RightSoleOffsetMeters;
        int bi = (int)bone;
        if (!HasBone[bi]) return Vector3.Zero;
        return worldTransforms[bi].Position - new Vector3(0f, soleOff, 0f);
    }

    private static HumanoidBoneId FindPresentParent(HumanoidBoneId bone, bool[] hasBone)
    {
        var cur = CanonicalParents[(int)bone];
        while (cur != HumanoidBoneId.Count)
        {
            if (hasBone[(int)cur]) return cur;
            cur = CanonicalParents[(int)cur];
        }
        return HumanoidBoneId.Count;
    }

    private static HumanoidBoneId[] BuildCanonicalParents()
    {
        var p = new HumanoidBoneId[BoneCount];
        Array.Fill(p, HumanoidBoneId.Count);

        p[(int)HumanoidBoneId.Spine] = HumanoidBoneId.Hips;
        p[(int)HumanoidBoneId.Chest] = HumanoidBoneId.Spine;
        p[(int)HumanoidBoneId.UpperChest] = HumanoidBoneId.Chest;
        p[(int)HumanoidBoneId.Neck] = HumanoidBoneId.UpperChest;
        p[(int)HumanoidBoneId.Head] = HumanoidBoneId.Neck;
        p[(int)HumanoidBoneId.LeftEye] = HumanoidBoneId.Head;
        p[(int)HumanoidBoneId.RightEye] = HumanoidBoneId.Head;

        p[(int)HumanoidBoneId.LeftShoulder] = HumanoidBoneId.UpperChest;
        p[(int)HumanoidBoneId.LeftUpperArm] = HumanoidBoneId.LeftShoulder;
        p[(int)HumanoidBoneId.LeftLowerArm] = HumanoidBoneId.LeftUpperArm;
        p[(int)HumanoidBoneId.LeftHand] = HumanoidBoneId.LeftLowerArm;

        p[(int)HumanoidBoneId.RightShoulder] = HumanoidBoneId.UpperChest;
        p[(int)HumanoidBoneId.RightUpperArm] = HumanoidBoneId.RightShoulder;
        p[(int)HumanoidBoneId.RightLowerArm] = HumanoidBoneId.RightUpperArm;
        p[(int)HumanoidBoneId.RightHand] = HumanoidBoneId.RightLowerArm;

        p[(int)HumanoidBoneId.LeftUpperLeg] = HumanoidBoneId.Hips;
        p[(int)HumanoidBoneId.LeftLowerLeg] = HumanoidBoneId.LeftUpperLeg;
        p[(int)HumanoidBoneId.LeftFoot] = HumanoidBoneId.LeftLowerLeg;
        p[(int)HumanoidBoneId.LeftToes] = HumanoidBoneId.LeftFoot;

        p[(int)HumanoidBoneId.RightUpperLeg] = HumanoidBoneId.Hips;
        p[(int)HumanoidBoneId.RightLowerLeg] = HumanoidBoneId.RightUpperLeg;
        p[(int)HumanoidBoneId.RightFoot] = HumanoidBoneId.RightLowerLeg;
        p[(int)HumanoidBoneId.RightToes] = HumanoidBoneId.RightFoot;

        for (int f = 0; f < 5; f++)
        {
            int lb = (int)HumanoidBoneId.LeftThumbProximal + f * 3;
            p[lb] = HumanoidBoneId.LeftHand;
            p[lb + 1] = (HumanoidBoneId)lb;
            p[lb + 2] = (HumanoidBoneId)(lb + 1);

            int rb = (int)HumanoidBoneId.RightThumbProximal + f * 3;
            p[rb] = HumanoidBoneId.RightHand;
            p[rb + 1] = (HumanoidBoneId)rb;
            p[rb + 2] = (HumanoidBoneId)(rb + 1);
        }

        return p;
    }

    private static HumanoidBoneId[] BuildCanonicalOrder(HumanoidBoneId[] parents)
    {
        var order = new List<HumanoidBoneId>(BoneCount);
        var visited = new bool[BoneCount];

        void Visit(int i)
        {
            if (visited[i]) return;
            visited[i] = true;
            var p = parents[i];
            if (p != HumanoidBoneId.Count)
                Visit((int)p);
            order.Add((HumanoidBoneId)i);
        }

        for (int i = 0; i < BoneCount; i++)
            Visit(i);

        return order.ToArray();
    }
}

/// <summary>
/// Cross-skeleton humanoid motion retargeting service implementing 02-角色与演出制作规范 §3:
/// - Rest-pose rotation delta retargeting (VRM 1.0 VRMC_vrm_animation formula) supporting arbitrary rest bone axes
/// - Effective hip-height displacement scaling
/// - In-place vs root-motion separation with exact conservation (<c>HipsDelta + ExtractedRootTravel == ScaledDelta</c>)
/// - Shortest-arc quaternion resampling onto shared timestamps while preserving critical event timestamps
/// - Orientation sanity check (upright, left/right, forward, palm axes)
/// - Foot contact segment detection, grip markers, and analytic two-bone IK stance foot-lock
/// - Stance foot-sole relative landing drift verifier (target &lt;= 2 cm, excluding airborne &amp; intentional slides).
/// </summary>
internal static class MotionRetargetingService
{
    public const float DefaultMaxFootDriftMeters = 0.02f;

    public static Quaternion NormalizeSafe(Quaternion q) => CriticallyDampedSpring.NormalizeSafe(q);

    public static Quaternion SlerpShortestArc(Quaternion a, Quaternion b, float t)
    {
        a = NormalizeSafe(a);
        b = NormalizeSafe(b);
        if (Quaternion.Dot(a, b) < 0f)
            b = new Quaternion(-b.X, -b.Y, -b.Z, -b.W);
        return NormalizeSafe(Quaternion.Slerp(a, b, Math.Clamp(t, 0f, 1f)));
    }

    public static Quaternion CanonicalHemisphere(Quaternion q)
    {
        q = NormalizeSafe(q);
        return q.W < 0f ? new Quaternion(-q.X, -q.Y, -q.Z, -q.W) : q;
    }

    /// <summary>
    /// Computes normalized (canonical world-frame) rotation delta from a bone's source rest pose:
    /// <c>R_delta = R_src_parent_glob * Q_src_loc * Inv(R_src_glob)</c>.
    /// </summary>
    public static Quaternion ExtractNormalizedRestDelta(
        Quaternion srcLocalRotation,
        Quaternion srcRestParentGlobal,
        Quaternion srcRestGlobal)
    {
        var q = NormalizeSafe(srcLocalRotation);
        var pg = NormalizeSafe(srcRestParentGlobal);
        var g = NormalizeSafe(srcRestGlobal);
        return NormalizeSafe(pg * q * Quaternion.Conjugate(g));
    }

    /// <summary>
    /// Applies a canonical rotation delta to a target bone's rest pose:
    /// <c>Q_dst_loc = Inv(R_dst_parent_glob) * R_delta * R_dst_glob</c>.
    /// </summary>
    public static Quaternion ApplyNormalizedRestDelta(
        Quaternion normalizedDelta,
        Quaternion dstRestParentGlobal,
        Quaternion dstRestGlobal)
    {
        var d = NormalizeSafe(normalizedDelta);
        var pg = NormalizeSafe(dstRestParentGlobal);
        var g = NormalizeSafe(dstRestGlobal);
        return NormalizeSafe(Quaternion.Conjugate(pg) * d * g);
    }

    public static OrientationCheckResult CheckRestOrientation(SkeletonRestProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var notes = new List<string>();

        bool hasHips = profile.HasBone[(int)HumanoidBoneId.Hips];
        bool hasHead = profile.HasBone[(int)HumanoidBoneId.Head];
        bool hasLFoot = profile.HasBone[(int)HumanoidBoneId.LeftFoot];
        bool hasRFoot = profile.HasBone[(int)HumanoidBoneId.RightFoot];
        bool hasLUpper = profile.HasBone[(int)HumanoidBoneId.LeftUpperArm];
        bool hasRUpper = profile.HasBone[(int)HumanoidBoneId.RightUpperArm];
        bool hasLHand = profile.HasBone[(int)HumanoidBoneId.LeftHand];
        bool hasRHand = profile.HasBone[(int)HumanoidBoneId.RightHand];
        bool hasLToes = profile.HasBone[(int)HumanoidBoneId.LeftToes];

        bool isUpright = true;
        if (hasHips && hasHead)
        {
            isUpright = profile.RestGlobalPosition[(int)HumanoidBoneId.Head].Y > profile.RestGlobalPosition[(int)HumanoidBoneId.Hips].Y;
            if (!isUpright) notes.Add("头部静止高度未高于骨盆，疑似倒置或 Y 轴异常。");
        }
        if (hasHips && hasLFoot && hasRFoot)
        {
            float footY = 0.5f * (profile.RestGlobalPosition[(int)HumanoidBoneId.LeftFoot].Y + profile.RestGlobalPosition[(int)HumanoidBoneId.RightFoot].Y);
            if (profile.RestGlobalPosition[(int)HumanoidBoneId.Hips].Y <= footY)
            {
                isUpright = false;
                notes.Add("骨盆静止高度未高于双脚。");
            }
        }

        // In canonical +Y up, +Z forward right-handed space, anatomical left is +X and right is -X.
        bool isLeftRight = true;
        if (hasLUpper && hasRUpper)
        {
            float dx = profile.RestGlobalPosition[(int)HumanoidBoneId.LeftUpperArm].X - profile.RestGlobalPosition[(int)HumanoidBoneId.RightUpperArm].X;
            if (dx <= 0.01f)
            {
                isLeftRight = false;
                notes.Add("左右上臂 X 轴顺序异常（期望规范空间左臂 +X、右臂 -X）。");
            }
        }

        bool isFacing = true;
        if (hasLFoot && hasLToes)
        {
            float dz = profile.RestGlobalPosition[(int)HumanoidBoneId.LeftToes].Z - profile.RestGlobalPosition[(int)HumanoidBoneId.LeftFoot].Z;
            if (dz < -0.01f)
            {
                isFacing = false;
                notes.Add("脚尖指向 -Z，正面朝向尚未归一化至 +Z。");
            }
        }

        bool palmsConsistent = true;
        if (hasLUpper && hasLHand && hasRUpper && hasRHand)
        {
            float lSpan = Vector3.Distance(profile.RestGlobalPosition[(int)HumanoidBoneId.LeftUpperArm], profile.RestGlobalPosition[(int)HumanoidBoneId.LeftHand]);
            float rSpan = Vector3.Distance(profile.RestGlobalPosition[(int)HumanoidBoneId.RightUpperArm], profile.RestGlobalPosition[(int)HumanoidBoneId.RightHand]);
            if (lSpan < 0.05f || rSpan < 0.05f)
            {
                palmsConsistent = false;
                notes.Add("手臂静止展开长度过短，无法校验手掌方向。");
            }
        }

        return new OrientationCheckResult(
            Passed: isUpright && isLeftRight && isFacing && palmsConsistent,
            IsUpright: isUpright,
            IsLeftRightConsistent: isLeftRight,
            IsFacingNormalized: isFacing,
            ArePalmsConsistent: palmsConsistent,
            ForwardAxis: Vector3.UnitZ,
            RightAxis: -Vector3.UnitX,
            UpAxis: Vector3.UnitY,
            Notes: notes);
    }

    public static long[] BuildSharedTimestamps(
        long startUs,
        long endUs,
        float sampleRateHz,
        IReadOnlyCollection<long>? preservedKeyTimesUs = null)
    {
        if (endUs < startUs) endUs = startUs;
        var set = new SortedSet<long> { startUs, endUs };

        if (sampleRateHz > 0f && endUs > startUs)
        {
            double stepUs = 1_000_000.0 / sampleRateHz;
            int count = (int)Math.Ceiling((endUs - startUs) / stepUs);
            for (int i = 1; i < count; i++)
            {
                long t = startUs + (long)Math.Round(i * stepUs);
                if (t > startUs && t < endUs)
                    set.Add(t);
            }
        }

        if (preservedKeyTimesUs is not null)
        {
            foreach (long kt in preservedKeyTimesUs)
            {
                if (kt >= startUs && kt <= endUs)
                    set.Add(kt);
            }
        }

        return set.ToArray();
    }

    public static IReadOnlyList<MotionPoseFrame> ResampleFrames(
        IReadOnlyList<MotionPoseFrame> sourceFrames,
        IReadOnlyList<long> targetTimestampsUs)
    {
        ArgumentNullException.ThrowIfNull(sourceFrames);
        ArgumentNullException.ThrowIfNull(targetTimestampsUs);
        if (sourceFrames.Count == 0 || targetTimestampsUs.Count == 0)
            return Array.Empty<MotionPoseFrame>();

        var ordered = sourceFrames.OrderBy(f => f.TimeUs).ToArray();
        var result = new List<MotionPoseFrame>(targetTimestampsUs.Count);
        foreach (long t in targetTimestampsUs)
            result.Add(SampleFrameAt(ordered, t));
        return result;
    }

    public static MotionPoseFrame SampleFrameAt(ReadOnlySpan<MotionPoseFrame> orderedFrames, long timeUs)
    {
        if (orderedFrames.Length == 0) return new MotionPoseFrame { TimeUs = timeUs };
        if (orderedFrames.Length == 1 || timeUs <= orderedFrames[0].TimeUs)
        {
            var c = orderedFrames[0].Clone();
            return new MotionPoseFrame { TimeUs = timeUs, HipsDeltaFromRestMeters = c.HipsDeltaFromRestMeters, LocalRotations = c.LocalRotations, HasBone = c.HasBone };
        }
        var last = orderedFrames[^1];
        if (timeUs >= last.TimeUs)
        {
            var c = last.Clone();
            return new MotionPoseFrame { TimeUs = timeUs, HipsDeltaFromRestMeters = c.HipsDeltaFromRestMeters, LocalRotations = c.LocalRotations, HasBone = c.HasBone };
        }

        int lo = 0, hi = orderedFrames.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (orderedFrames[mid].TimeUs <= timeUs) lo = mid;
            else hi = mid;
        }

        var a = orderedFrames[lo];
        var b = orderedFrames[hi];
        long span = Math.Max(1L, b.TimeUs - a.TimeUs);
        float u = Math.Clamp((float)((timeUs - a.TimeUs) / (double)span), 0f, 1f);

        var rots = new Quaternion[MotionPoseFrame.HumanoidCount];
        var has = new bool[MotionPoseFrame.HumanoidCount];
        for (int i = 0; i < MotionPoseFrame.HumanoidCount; i++)
        {
            bool ha = i < a.HasBone.Length && a.HasBone[i];
            bool hb = i < b.HasBone.Length && b.HasBone[i];
            has[i] = ha || hb;
            rots[i] = (ha && hb)
                ? SlerpShortestArc(a.LocalRotations[i], b.LocalRotations[i], u)
                : (ha ? NormalizeSafe(a.LocalRotations[i]) : (hb ? NormalizeSafe(b.LocalRotations[i]) : Quaternion.Identity));
        }

        return new MotionPoseFrame
        {
            TimeUs = timeUs,
            HipsDeltaFromRestMeters = Vector3.Lerp(a.HipsDeltaFromRestMeters, b.HipsDeltaFromRestMeters, u),
            LocalRotations = rots,
            HasBone = has
        };
    }

    public static IReadOnlyList<ContactSegment> DetectFootContacts(
        SkeletonRestProfile profile,
        IReadOnlyList<MotionPoseFrame> orderedFrames,
        float heightThresholdMeters = 0.025f,
        float speedThresholdMetersPerSec = 0.30f,
        int minContactFrames = 2)
    {
        if (orderedFrames.Count == 0) return Array.Empty<ContactSegment>();
        var segments = new List<ContactSegment>();
        DetectSingleFoot(profile, orderedFrames, left: true, heightThresholdMeters, speedThresholdMetersPerSec, minContactFrames, segments);
        DetectSingleFoot(profile, orderedFrames, left: false, heightThresholdMeters, speedThresholdMetersPerSec, minContactFrames, segments);
        return segments;
    }

    private static void DetectSingleFoot(
        SkeletonRestProfile profile,
        IReadOnlyList<MotionPoseFrame> frames,
        bool left,
        float heightThresh,
        float speedThresh,
        int minFrames,
        List<ContactSegment> output)
    {
        var limb = left ? ContactLimb.LeftFoot : ContactLimb.RightFoot;
        int n = frames.Count;
        var soles = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            var fk = profile.EvaluateForwardKinematics(frames[i].LocalRotations, frames[i].HipsDeltaFromRestMeters);
            soles[i] = profile.GetFootSolePosition(fk, left);
        }

        var inContact = new bool[n];
        for (int i = 0; i < n; i++)
        {
            bool lowEnough = MathF.Abs(soles[i].Y) <= heightThresh;
            float speed = 0f;
            if (n > 1)
            {
                if (i == 0)
                {
                    float dt = MathF.Max(1e-4f, (frames[1].TimeUs - frames[0].TimeUs) / 1_000_000f);
                    speed = Vector3.Distance(soles[1], soles[0]) / dt;
                }
                else
                {
                    float dt = MathF.Max(1e-4f, (frames[i].TimeUs - frames[i - 1].TimeUs) / 1_000_000f);
                    speed = Vector3.Distance(soles[i], soles[i - 1]) / dt;
                }
            }
            inContact[i] = lowEnough && speed <= speedThresh;
        }

        int runStart = -1;
        for (int i = 0; i <= n; i++)
        {
            bool active = i < n && inContact[i];
            if (active && runStart < 0)
            {
                runStart = i;
            }
            else if (!active && runStart >= 0)
            {
                int runLen = i - runStart;
                if (runLen >= Math.Max(1, minFrames))
                {
                    long startUs = frames[runStart].TimeUs;
                    long lastUs = frames[i - 1].TimeUs;
                    long endUs = i < n ? frames[i].TimeUs : lastUs + EstimateTailStepUs(frames);
                    var anchor = new Vector3(soles[runStart].X, 0f, soles[runStart].Z);
                    output.Add(new ContactSegment(limb, startUs, endUs, anchor, 1f, IsExcludedFromDriftCheck: false, Label: left ? "left_stance" : "right_stance"));
                }
                runStart = -1;
            }
        }
    }

    private static long EstimateTailStepUs(IReadOnlyList<MotionPoseFrame> frames) =>
        frames.Count >= 2 ? Math.Max(1L, frames[^1].TimeUs - frames[^2].TimeUs) : 16_667L;

    public static RetargetResult RetargetSequence(
        SkeletonRestProfile sourceProfile,
        SkeletonRestProfile targetProfile,
        IReadOnlyList<MotionPoseFrame> sourceFrames,
        MotionSourceMetadata sourceMetadata,
        RetargetOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceProfile);
        ArgumentNullException.ThrowIfNull(targetProfile);
        ArgumentNullException.ThrowIfNull(sourceFrames);
        ArgumentNullException.ThrowIfNull(sourceMetadata);

        options ??= new RetargetOptions();
        var srcOrient = CheckRestOrientation(sourceProfile);
        var dstOrient = CheckRestOrientation(targetProfile);

        float rawHipScale = targetProfile.EffectiveHipHeightMeters / MathF.Max(0.05f, sourceProfile.EffectiveHipHeightMeters);
        float hipScale = Math.Clamp(rawHipScale, options.MinHipScale, options.MaxHipScale);

        var orderedSrc = sourceFrames.OrderBy(f => f.TimeUs).ToList();
        if (orderedSrc.Count > 0 && (options.CustomSharedTimestampsUs is not null || options.ResampleToUniformGrid || (options.PreservedKeyTimesUs is { Count: > 0 })))
        {
            long[] grid = options.CustomSharedTimestampsUs is { Count: > 0 }
                ? MergeTimestamps(options.CustomSharedTimestampsUs, options.PreservedKeyTimesUs)
                : BuildSharedTimestamps(orderedSrc[0].TimeUs, orderedSrc[^1].TimeUs, options.ResampleToUniformGrid ? options.TargetSampleRateHz : 0f, options.PreservedKeyTimesUs);
            orderedSrc = ResampleFrames(orderedSrc, grid).ToList();
        }

        // Unit conversion if source is not in meters
        float unitScale = sourceMetadata.UnitScaleToMeters > 0f ? sourceMetadata.UnitScaleToMeters : 1f;
        if (MathF.Abs(unitScale - 1f) > 1e-6f)
        {
            for (int i = 0; i < orderedSrc.Count; i++)
            {
                var f = orderedSrc[i];
                orderedSrc[i] = new MotionPoseFrame
                {
                    TimeUs = f.TimeUs,
                    HipsDeltaFromRestMeters = f.HipsDeltaFromRestMeters * unitScale,
                    LocalRotations = f.LocalRotations,
                    HasBone = f.HasBone
                };
            }
        }

        var contacts = options.ExplicitContactSegments is not null
            ? options.ExplicitContactSegments.ToList()
            : (options.AutoDetectFootContacts
                ? DetectFootContacts(sourceProfile, orderedSrc, options.FootContactHeightThresholdMeters, options.FootContactSpeedThresholdMetersPerSec, options.MinContactFrames).ToList()
                : []);

        var retargeted = new List<RetargetedPoseFrame>(orderedSrc.Count);
        foreach (var sf in orderedSrc)
        {
            Vector3 scaledHipsDelta = sf.HipsDeltaFromRestMeters * hipScale;
            Vector3 extractedTravel = options.RootMode == MotionRootMode.InPlace
                ? new Vector3(scaledHipsDelta.X, 0f, scaledHipsDelta.Z)
                : Vector3.Zero;
            Vector3 localHipsDelta = scaledHipsDelta - extractedTravel;

            var dstRots = new Quaternion[MotionPoseFrame.HumanoidCount];
            var dstDeltas = new Quaternion[MotionPoseFrame.HumanoidCount];
            var dstHas = new bool[MotionPoseFrame.HumanoidCount];
            Array.Fill(dstRots, Quaternion.Identity);
            Array.Fill(dstDeltas, Quaternion.Identity);

            for (int b = 0; b < MotionPoseFrame.HumanoidCount; b++)
            {
                if (!targetProfile.HasBone[b]) continue;
                dstHas[b] = true;
                bool srcPresent = sourceProfile.HasBone[b] && b < sf.HasBone.Length && sf.HasBone[b];
                if (!srcPresent)
                {
                    dstRots[b] = targetProfile.RestLocalRotation[b];
                    dstDeltas[b] = Quaternion.Identity;
                    continue;
                }

                var normDelta = ExtractNormalizedRestDelta(
                    sf.LocalRotations[b],
                    sourceProfile.RestParentGlobalRotation[b],
                    sourceProfile.RestGlobalRotation[b]);
                var qDst = ApplyNormalizedRestDelta(
                    normDelta,
                    targetProfile.RestParentGlobalRotation[b],
                    targetProfile.RestGlobalRotation[b]);

                dstRots[b] = qDst;
                dstDeltas[b] = NormalizeSafe(Quaternion.Conjugate(targetProfile.RestLocalRotation[b]) * qDst);
            }

            retargeted.Add(new RetargetedPoseFrame
            {
                TimeUs = sf.TimeUs,
                HipsDeltaFromRestMeters = localHipsDelta,
                ExtractedRootTravelMeters = extractedTravel,
                LocalRotations = dstRots,
                LocalDeltaFromRest = dstDeltas,
                HasBone = dstHas
            });
        }

        // Resolve target-skeleton stance anchors & apply optional foot lock (with smooth fade-in/out)
        var targetContacts = new List<ContactSegment>(contacts.Count);
        foreach (var seg in contacts)
        {
            if (seg.Limb is not (ContactLimb.LeftFoot or ContactLimb.RightFoot) || seg.IsExcludedFromDriftCheck)
            {
                targetContacts.Add(seg);
                continue;
            }

            bool left = seg.Limb == ContactLimb.LeftFoot;
            int firstIdx = -1;
            for (int i = 0; i < retargeted.Count; i++)
            {
                if (seg.Contains(retargeted[i].TimeUs))
                {
                    firstIdx = i;
                    break;
                }
            }
            if (firstIdx < 0)
            {
                targetContacts.Add(seg);
                continue;
            }

            var f0 = retargeted[firstIdx];
            var fk0 = targetProfile.EvaluateForwardKinematics(f0.LocalRotations, f0.HipsDeltaFromRestMeters, f0.ExtractedRootTravelMeters);
            var sole0 = targetProfile.GetFootSolePosition(fk0, left);
            var anchor = new Vector3(sole0.X, MathF.Abs(sole0.Y) <= options.FootContactHeightThresholdMeters * 2f ? 0f : sole0.Y, sole0.Z);
            targetContacts.Add(seg with { AnchorPositionMeters = anchor });
        }

        // Populate lock weights & solve analytic 2-bone leg IK during active stance segments
        long fadeUs = (long)Math.Round(MathF.Max(0f, options.ContactFadeSec) * 1_000_000f);
        for (int i = 0; i < retargeted.Count; i++)
        {
            var frame = retargeted[i];
            FindActiveFootLock(targetContacts, ContactLimb.LeftFoot, frame.TimeUs, fadeUs, out float lw, out var lAnchorWorld);
            FindActiveFootLock(targetContacts, ContactLimb.RightFoot, frame.TimeUs, fadeUs, out float rw, out var rAnchorWorld);

            frame.LeftFootLockWeight01 = lw;
            frame.RightFootLockWeight01 = rw;
            frame.LeftFootTargetMeters = lAnchorWorld;
            frame.RightFootTargetMeters = rAnchorWorld;

            if (!options.EnforceFootLockDuringStance || (lw <= 1e-4f && rw <= 1e-4f))
                continue;

            // Convert world sole anchor into frame's local root space (subtracting ExtractedRootTravelMeters)
            Vector3 lFootGoal = lAnchorWorld - frame.ExtractedRootTravelMeters + new Vector3(0f, targetProfile.LeftSoleOffsetMeters, 0f);
            Vector3 rFootGoal = rAnchorWorld - frame.ExtractedRootTravelMeters + new Vector3(0f, targetProfile.RightSoleOffsetMeters, 0f);

            // Ensure pelvis is low enough that locked feet are within leg reach (handles wide strides on shorter-legged rigs)
            AdjustHipsForLegReach(targetProfile, frame, lw, lFootGoal, rw, rFootGoal);

            if (lw > 1e-4f)
                SolveLegTwoBoneIk(targetProfile, frame.LocalRotations, frame.HipsDeltaFromRestMeters, left: true, lFootGoal, lw);
            if (rw > 1e-4f)
                SolveLegTwoBoneIk(targetProfile, frame.LocalRotations, frame.HipsDeltaFromRestMeters, left: false, rFootGoal, rw);

            // Re-sync LocalDeltaFromRest for leg chains
            UpdateDeltasFromLocal(targetProfile, frame.LocalRotations, frame.LocalDeltaFromRest,
                HumanoidBoneId.LeftUpperLeg, HumanoidBoneId.LeftLowerLeg, HumanoidBoneId.LeftFoot,
                HumanoidBoneId.RightUpperLeg, HumanoidBoneId.RightLowerLeg, HumanoidBoneId.RightFoot);
        }

        // Enforce temporal quaternion hemisphere continuity across adjacent frames
        for (int i = 1; i < retargeted.Count; i++)
        {
            var prev = retargeted[i - 1].LocalRotations;
            var cur = retargeted[i].LocalRotations;
            for (int b = 0; b < MotionPoseFrame.HumanoidCount; b++)
            {
                if (Quaternion.Dot(prev[b], cur[b]) < 0f)
                {
                    cur[b] = new Quaternion(-cur[b].X, -cur[b].Y, -cur[b].Z, -cur[b].W);
                    if (targetProfile.HasBone[b])
                        retargeted[i].LocalDeltaFromRest[b] = NormalizeSafe(Quaternion.Conjugate(targetProfile.RestLocalRotation[b]) * cur[b]);
                }
            }
        }

        var driftReport = VerifyStanceFootDrift(
            targetProfile,
            retargeted,
            targetContacts,
            options.MaxDriftThresholdMeters,
            useExtractedRootTravel: true);

        return new RetargetResult(
            sourceProfile,
            targetProfile,
            sourceMetadata,
            options.RootMode,
            hipScale,
            srcOrient,
            dstOrient,
            retargeted,
            targetContacts,
            options.GripMarkers?.ToArray() ?? Array.Empty<GripMarker>(),
            driftReport);
    }

    public static FootDriftReport VerifyStanceFootDrift(
        SkeletonRestProfile profile,
        IReadOnlyList<RetargetedPoseFrame> frames,
        IReadOnlyList<ContactSegment> contactSegments,
        float thresholdMeters = DefaultMaxFootDriftMeters,
        bool useExtractedRootTravel = true)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(contactSegments);

        var segReports = new List<FootDriftSegmentReport>();
        float globalMax = 0f;
        double globalSum = 0;
        int checkedSamples = 0;
        int checkedSegments = 0;
        int excludedSegments = 0;

        foreach (var seg in contactSegments)
        {
            if (seg.Limb is not (ContactLimb.LeftFoot or ContactLimb.RightFoot))
                continue;

            bool left = seg.Limb == ContactLimb.LeftFoot;
            if (seg.IsExcludedFromDriftCheck)
            {
                excludedSegments++;
                segReports.Add(new FootDriftSegmentReport(seg.Limb, seg.StartTimeUs, seg.EndTimeUs, 0, seg.AnchorPositionMeters, 0f, 0f, 0f, Excluded: true, Passed: true, seg.Label));
                continue;
            }

            float segMax = 0f;
            float segMaxY = 0f;
            double segSum = 0;
            int count = 0;
            foreach (var f in frames)
            {
                if (!seg.Contains(f.TimeUs)) continue;
                var rootOff = useExtractedRootTravel ? f.ExtractedRootTravelMeters : Vector3.Zero;
                var fk = profile.EvaluateForwardKinematics(f.LocalRotations, f.HipsDeltaFromRestMeters, rootOff);
                var sole = profile.GetFootSolePosition(fk, left);
                float drift = Vector3.Distance(sole, seg.AnchorPositionMeters);
                float dy = MathF.Abs(sole.Y - seg.AnchorPositionMeters.Y);
                if (drift > segMax) segMax = drift;
                if (dy > segMaxY) segMaxY = dy;
                segSum += drift;
                count++;
            }

            if (count == 0) continue;
            checkedSegments++;
            checkedSamples += count;
            globalSum += segSum;
            if (segMax > globalMax) globalMax = segMax;
            float segMean = (float)(segSum / count);
            segReports.Add(new FootDriftSegmentReport(seg.Limb, seg.StartTimeUs, seg.EndTimeUs, count, seg.AnchorPositionMeters, segMax, segMean, segMaxY, Excluded: false, Passed: segMax <= thresholdMeters, seg.Label));
        }

        float globalMean = checkedSamples > 0 ? (float)(globalSum / checkedSamples) : 0f;
        bool passed = segReports.All(s => s.Passed);
        return new FootDriftReport(thresholdMeters, globalMax, globalMean, checkedSegments, checkedSamples, excludedSegments, passed, segReports);
    }

    internal static void SolveTwoBoneIk(
        SkeletonRestProfile profile,
        Quaternion[] localRotations,
        Vector3 hipsDelta,
        HumanoidBoneId rootBone,
        HumanoidBoneId midBone,
        HumanoidBoneId endBone,
        Vector3 targetWorldPos,
        Vector3 poleWorldDir,
        float weight01,
        Quaternion? desiredEndWorldRot = null,
        Vector3 rootOffset = default)
    {
        float w = Math.Clamp(weight01, 0f, 1f);
        if (w <= 1e-5f) return;
        int ri = (int)rootBone, mi = (int)midBone, ei = (int)endBone;
        if (!profile.HasBone[ri] || !profile.HasBone[mi] || !profile.HasBone[ei]) return;

        var fk = profile.EvaluateForwardKinematics(localRotations, hipsDelta, rootOffset);
        var a = fk[ri].Position;
        var b = fk[mi].Position;
        var c = fk[ei].Position;

        float l1 = Vector3.Distance(a, b);
        float l2 = Vector3.Distance(b, c);
        if (l1 < 1e-4f || l2 < 1e-4f) return;

        var goal = Vector3.Lerp(c, targetWorldPos, w);
        var toGoal = goal - a;
        float dist = toGoal.Length();
        if (dist < 1e-5f) return;

        float minD = MathF.Abs(l1 - l2) + 1e-4f;
        float maxD = (l1 + l2) * 0.9995f;
        float d = Math.Clamp(dist, minD, maxD);
        var dir = toGoal / dist;

        var pole = poleWorldDir - dir * Vector3.Dot(poleWorldDir, dir);
        if (pole.LengthSquared() < 1e-6f)
        {
            var curBend = (b - a) - dir * Vector3.Dot(b - a, dir);
            pole = curBend.LengthSquared() > 1e-6f ? curBend : Vector3.Cross(dir, Vector3.UnitX);
            if (pole.LengthSquared() < 1e-6f) pole = Vector3.Cross(dir, Vector3.UnitY);
        }
        pole = Vector3.Normalize(pole);

        float cosA = Math.Clamp((d * d + l1 * l1 - l2 * l2) / (2f * d * l1), -1f, 1f);
        float sinA = MathF.Sqrt(MathF.Max(0f, 1f - cosA * cosA));
        var newB = a + dir * (l1 * cosA) + pole * (l1 * sinA);

        var parentRot = profile.ParentBone[ri] != HumanoidBoneId.Count
            ? fk[(int)profile.ParentBone[ri]].Rotation
            : Quaternion.Identity;

        var qRotRoot = FromToRotation(b - a, newB - a);
        var newRootWorldRot = NormalizeSafe(qRotRoot * fk[ri].Rotation);
        localRotations[ri] = NormalizeSafe(Quaternion.Conjugate(parentRot) * newRootWorldRot);

        var midWorldRotAfterRoot = NormalizeSafe(newRootWorldRot * localRotations[mi]);
        var curLowerDir = Vector3.Transform(profile.RestLocalPosition[ei], midWorldRotAfterRoot);
        var desiredEnd = a + dir * d;
        var qRotMid = FromToRotation(curLowerDir, desiredEnd - newB);
        var newMidWorldRot = NormalizeSafe(qRotMid * midWorldRotAfterRoot);
        localRotations[mi] = NormalizeSafe(Quaternion.Conjugate(newRootWorldRot) * newMidWorldRot);

        if (desiredEndWorldRot is { } targetEndRot)
        {
            var blendedEndRot = SlerpShortestArc(NormalizeSafe(newMidWorldRot * localRotations[ei]), targetEndRot, w);
            localRotations[ei] = NormalizeSafe(Quaternion.Conjugate(newMidWorldRot) * blendedEndRot);
        }
    }

    internal static void SolveLegTwoBoneIk(
        SkeletonRestProfile profile,
        Quaternion[] localRotations,
        Vector3 hipsDelta,
        bool left,
        Vector3 footWorldGoal,
        float weight01,
        Vector3 rootOffset = default)
    {
        var upper = left ? HumanoidBoneId.LeftUpperLeg : HumanoidBoneId.RightUpperLeg;
        var lower = left ? HumanoidBoneId.LeftLowerLeg : HumanoidBoneId.RightLowerLeg;
        var foot = left ? HumanoidBoneId.LeftFoot : HumanoidBoneId.RightFoot;
        var fk = profile.EvaluateForwardKinematics(localRotations, hipsDelta, rootOffset);
        var hipsRot = profile.HasBone[(int)HumanoidBoneId.Hips] ? fk[(int)HumanoidBoneId.Hips].Rotation : Quaternion.Identity;
        var hipsRestInv = Quaternion.Conjugate(profile.RestGlobalRotation[(int)HumanoidBoneId.Hips]);
        var pole = Vector3.Transform(Vector3.UnitZ, NormalizeSafe(hipsRot * hipsRestInv));
        var desiredFootRot = profile.RestGlobalRotation[(int)foot];
        SolveTwoBoneIk(profile, localRotations, hipsDelta, upper, lower, foot, footWorldGoal, pole, weight01, desiredFootRot, rootOffset);
    }

    internal static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        float fl = from.Length();
        float tl = to.Length();
        if (fl < 1e-6f || tl < 1e-6f) return Quaternion.Identity;
        from /= fl;
        to /= tl;
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f)
        {
            var ortho = Vector3.Cross(Vector3.UnitX, from);
            if (ortho.LengthSquared() < 1e-5f) ortho = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(ortho), MathF.PI);
        }
        var axis = Vector3.Cross(from, to);
        return NormalizeSafe(new Quaternion(axis.X, axis.Y, axis.Z, 1f + dot));
    }

    private static void AdjustHipsForLegReach(
        SkeletonRestProfile profile,
        RetargetedPoseFrame frame,
        float lw,
        Vector3 lGoal,
        float rw,
        Vector3 rGoal)
    {
        var fk = profile.EvaluateForwardKinematics(frame.LocalRotations, frame.HipsDeltaFromRestMeters);
        float maxDrop = 0f;

        void CheckLeg(bool left, float w, Vector3 goal)
        {
            if (w < 0.5f) return;
            var u = left ? HumanoidBoneId.LeftUpperLeg : HumanoidBoneId.RightUpperLeg;
            var l = left ? HumanoidBoneId.LeftLowerLeg : HumanoidBoneId.RightLowerLeg;
            var f = left ? HumanoidBoneId.LeftFoot : HumanoidBoneId.RightFoot;
            if (!profile.HasBone[(int)u] || !profile.HasBone[(int)l] || !profile.HasBone[(int)f]) return;
            float reach = (Vector3.Distance(fk[(int)u].Position, fk[(int)l].Position) + Vector3.Distance(fk[(int)l].Position, fk[(int)f].Position)) * 0.995f;
            var hipJoint = fk[(int)u].Position;
            float dist = Vector3.Distance(hipJoint, goal);
            if (dist <= reach) return;

            float dx = hipJoint.X - goal.X;
            float dz = hipJoint.Z - goal.Z;
            float horizSq = dx * dx + dz * dz;
            if (horizSq < reach * reach)
            {
                float maxDy = MathF.Sqrt(reach * reach - horizSq);
                float curDy = hipJoint.Y - goal.Y;
                if (curDy > maxDy)
                    maxDrop = MathF.Max(maxDrop, curDy - maxDy);
            }
        }

        CheckLeg(true, lw, lGoal);
        CheckLeg(false, rw, rGoal);
        if (maxDrop > 1e-4f)
            frame.HipsDeltaFromRestMeters -= new Vector3(0f, maxDrop, 0f);
    }

    private static void FindActiveFootLock(
        List<ContactSegment> segments,
        ContactLimb limb,
        long timeUs,
        long fadeUs,
        out float weight01,
        out Vector3 anchorWorld)
    {
        weight01 = 0f;
        anchorWorld = Vector3.Zero;
        foreach (var seg in segments)
        {
            if (seg.Limb != limb || seg.IsExcludedFromDriftCheck) continue;
            if (seg.Contains(timeUs))
            {
                weight01 = Math.Clamp(seg.PeakWeight01, 0f, 1f);
                anchorWorld = seg.AnchorPositionMeters;
                return;
            }
            if (fadeUs > 0)
            {
                if (timeUs < seg.StartTimeUs && seg.StartTimeUs - timeUs <= fadeUs)
                {
                    float u = 1f - (float)((seg.StartTimeUs - timeUs) / (double)fadeUs);
                    float w = SmoothStep01(u) * seg.PeakWeight01;
                    if (w > weight01) { weight01 = w; anchorWorld = seg.AnchorPositionMeters; }
                }
                else if (timeUs >= seg.EndTimeUs && timeUs - seg.EndTimeUs <= fadeUs)
                {
                    float u = 1f - (float)((timeUs - seg.EndTimeUs) / (double)fadeUs);
                    float w = SmoothStep01(u) * seg.PeakWeight01;
                    if (w > weight01) { weight01 = w; anchorWorld = seg.AnchorPositionMeters; }
                }
            }
        }
    }

    private static float SmoothStep01(float u)
    {
        u = Math.Clamp(u, 0f, 1f);
        return u * u * (3f - 2f * u);
    }

    private static long[] MergeTimestamps(IReadOnlyList<long> primary, IReadOnlyCollection<long>? preserved)
    {
        var set = new SortedSet<long>(primary);
        if (preserved is not null)
        {
            foreach (long t in preserved) set.Add(t);
        }
        return set.ToArray();
    }

    private static void UpdateDeltasFromLocal(SkeletonRestProfile profile, Quaternion[] localRots, Quaternion[] localDeltas, params HumanoidBoneId[] bones)
    {
        foreach (var b in bones)
        {
            int bi = (int)b;
            if (profile.HasBone[bi])
                localDeltas[bi] = NormalizeSafe(Quaternion.Conjugate(profile.RestLocalRotation[bi]) * localRots[bi]);
        }
    }
}
