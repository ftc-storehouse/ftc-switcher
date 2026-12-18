using System.Numerics;

namespace FtcSwitcher.True3D;

internal enum EvaluationLayerKind
{
    BaseMotion = 1,
    EmotionAndPosture = 2,
    ContactConstraints = 3,
    SecondaryPhysics = 4,
    FaceAndAttention = 5
}

internal enum WeaponGripMode
{
    None = 0,
    SingleHandRight = 1,
    SingleHandLeft = 2,
    TwoHandedRightPrimary = 3,
    TwoHandedLeftPrimary = 4
}

internal enum SecondaryResetReason
{
    None = 0,
    FirstFrame = 1,
    ExplicitTeleportOrSeek = 2,
    DisplacementJump = 3
}

internal enum ShotFramingKind
{
    Wide = 0,
    Medium = 1,
    CloseUp = 2
}

internal enum ExpressionChannelCategory
{
    Eye = 0,
    Brow = 1,
    Blink = 2,
    Mouth = 3,
    Cheek = 4,
    Other = 5
}

internal sealed class HumanoidBoneMask
{
    private readonly float[] _weights = new float[(int)HumanoidBoneId.Count];

    public static readonly HumanoidBoneId[] ChestAndShoulderBones =
    [
        HumanoidBoneId.Spine,
        HumanoidBoneId.Chest,
        HumanoidBoneId.UpperChest,
        HumanoidBoneId.LeftShoulder,
        HumanoidBoneId.RightShoulder
    ];

    public static readonly HumanoidBoneMask FullBody = CreateUniform(1f);
    public static readonly HumanoidBoneMask Empty = CreateUniform(0f);
    public static readonly HumanoidBoneMask UpperBody = CreateFromSet(
        HumanoidBoneId.Spine, HumanoidBoneId.Chest, HumanoidBoneId.UpperChest,
        HumanoidBoneId.Neck, HumanoidBoneId.Head,
        HumanoidBoneId.LeftShoulder, HumanoidBoneId.LeftUpperArm, HumanoidBoneId.LeftLowerArm, HumanoidBoneId.LeftHand,
        HumanoidBoneId.RightShoulder, HumanoidBoneId.RightUpperArm, HumanoidBoneId.RightLowerArm, HumanoidBoneId.RightHand);
    public static readonly HumanoidBoneMask LowerBody = CreateFromSet(
        HumanoidBoneId.Hips,
        HumanoidBoneId.LeftUpperLeg, HumanoidBoneId.LeftLowerLeg, HumanoidBoneId.LeftFoot, HumanoidBoneId.LeftToes,
        HumanoidBoneId.RightUpperLeg, HumanoidBoneId.RightLowerLeg, HumanoidBoneId.RightFoot, HumanoidBoneId.RightToes);
    public static readonly HumanoidBoneMask SpineAndChest = CreateFromSet(
        HumanoidBoneId.Spine, HumanoidBoneId.Chest, HumanoidBoneId.UpperChest);
    public static readonly HumanoidBoneMask HeadAndNeck = CreateFromSet(
        HumanoidBoneId.Neck, HumanoidBoneId.Head);

    private HumanoidBoneMask(float[] weights)
    {
        for (int i = 0; i < _weights.Length; i++)
            _weights[i] = Math.Clamp(weights[i], 0f, 1f);
    }

    public float this[HumanoidBoneId bone] =>
        (uint)bone < (uint)_weights.Length ? _weights[(int)bone] : 0f;

    public static bool IsChestOrShoulder(HumanoidBoneId bone) =>
        bone is HumanoidBoneId.Spine or HumanoidBoneId.Chest or HumanoidBoneId.UpperChest
            or HumanoidBoneId.LeftShoulder or HumanoidBoneId.RightShoulder;

    public static HumanoidBoneMask CreateUniform(float weight)
    {
        var arr = new float[(int)HumanoidBoneId.Count];
        Array.Fill(arr, Math.Clamp(weight, 0f, 1f));
        return new HumanoidBoneMask(arr);
    }

    public static HumanoidBoneMask CreateFromSet(params HumanoidBoneId[] bones)
    {
        var arr = new float[(int)HumanoidBoneId.Count];
        foreach (var b in bones)
        {
            if ((uint)b < (uint)arr.Length)
                arr[(int)b] = 1f;
        }
        return new HumanoidBoneMask(arr);
    }

    public static HumanoidBoneMask FromWeights(IReadOnlyDictionary<HumanoidBoneId, float> weights)
    {
        var arr = new float[(int)HumanoidBoneId.Count];
        foreach (var kv in weights)
        {
            if ((uint)kv.Key < (uint)arr.Length)
                arr[(int)kv.Key] = Math.Clamp(kv.Value, 0f, 1f);
        }
        return new HumanoidBoneMask(arr);
    }
}

internal sealed record RootMotionSourceProposal(
    string SourceId,
    int Priority,
    float Weight01,
    Vector3 RootDisplacementMeters,
    bool IsPrimary = false);

internal sealed record BaseMotionInput(
    string ActiveClipId,
    Quaternion[] LocalRotations,
    Vector3 HipsDeltaFromRestMeters,
    IReadOnlyList<RootMotionSourceProposal>? RootProposals = null);

internal sealed record AttentionInput(
    float HeadYawRad = 0f,
    float HeadPitchRad = 0f,
    float HeadRollRad = 0f,
    float NeckShare01 = 0.35f,
    float Weight01 = 1f,
    Vector2 EyeGazeNormalized = default,
    bool IsEnabled = false);

internal sealed record EmotionPostureInput(
    IReadOnlyDictionary<HumanoidBoneId, Quaternion>? AdditiveDeltaRotations = null,
    Vector3 CenterOfMassSwayMeters = default,
    HumanoidBoneMask? Mask = null,
    float BlendWeight01 = 1f,
    bool IsDrawingBlade = false,
    float DrawBladeChestShoulderScale = 0.15f);

internal sealed record LimbContactTarget(
    HumanoidBoneId EndBone,
    Vector3 TargetPositionMeters,
    float Weight01,
    Quaternion? TargetRotation = null);

internal sealed record SeatContactConstraint(
    Vector3 SeatEdgePositionMeters,
    float Weight01);

internal sealed record WeaponGripConstraint(
    WeaponGripMode Mode,
    Vector3 PrimaryHandLocalGripOffset,
    Quaternion PrimaryHandLocalGripRotation,
    Vector3 SecondaryHandHiltLocalOffset = default,
    float SecondaryHandFollowWeight01 = 1f,
    Vector3 BladeTipLocalOffset = default)
{
    public static WeaponGripConstraint None => new(WeaponGripMode.None, Vector3.Zero, Quaternion.Identity);
}

internal sealed record ContactConstraintsInput(
    LimbContactTarget? LeftFoot = null,
    LimbContactTarget? RightFoot = null,
    SeatContactConstraint? SeatEdge = null,
    LimbContactTarget? LeftHand = null,
    LimbContactTarget? RightHand = null,
    WeaponGripConstraint? WeaponGrip = null);

internal sealed record SecondaryChainConfig(
    string ChainId,
    HumanoidBoneId AttachBone,
    Vector3 AttachLocalOffset,
    Vector3 RestDirectionLocal,
    float SegmentLengthMeters = 0.25f,
    float Stiffness = 22f,
    float Damping = 10f,
    Vector3? Gravity = null);

internal sealed record SecondaryPhysicsInput(
    float DeltaTimeSec,
    IReadOnlyList<SecondaryChainConfig>? Chains = null,
    bool IsTeleportOrSeek = false,
    float TeleportDistanceThresholdMeters = 0.50f,
    int PreRollSteps = 0);

internal sealed record SecondaryChainOutput(
    string ChainId,
    HumanoidBoneId AttachBone,
    Vector3 AnchorWorldMeters,
    Vector3 TipWorldMeters,
    Vector3 TipVelocityMetersPerSec,
    bool WasReset);

internal sealed record SecondaryPhysicsResult(
    bool WasReset,
    SecondaryResetReason ResetReason,
    int PreRollStepsExecuted,
    IReadOnlyList<SecondaryChainOutput> Chains);

internal sealed record DirectorExpressionChannel(
    string Channel,
    ExpressionChannelCategory Category,
    float Weight01,
    ExpressionBlendMode Mode = ExpressionBlendMode.Override,
    float AllowedSpeechMouthShare01 = 1f);

internal sealed record SpeechLipSyncInput(
    IReadOnlyDictionary<string, float> MouthWeights,
    float OverallWeight01 = 1f);

internal sealed record FaceExpressionInput(
    ShotFramingKind Framing = ShotFramingKind.Medium,
    IReadOnlyList<DirectorExpressionChannel>? DirectorChannels = null,
    IReadOnlyDictionary<string, float>? AmbientChannels = null,
    SpeechLipSyncInput? SpeechLipSync = null,
    float DefaultCloseUpSpeechMouthCap01 = 0.25f,
    float DefaultNormalSpeechMouthCap01 = 0.85f,
    bool CloseUpLocksDirectorExpressions = true,
    IReadOnlySet<string>? SupportedChannels = null);

internal sealed record FaceEvaluationResult(
    IReadOnlyDictionary<string, float> FinalChannelWeights,
    Vector2 EyeGazeNormalized,
    float EffectiveAllowedSpeechMouthWeight01,
    float AppliedSpeechMouthTotalWeight,
    bool SpeechWasClamped,
    bool DirectorChannelsPreserved,
    bool HeadNeckModifiedInLayer5,
    bool NeedsSubtitleFallback);

internal sealed record FiveLayerEvaluationResult(
    IReadOnlyList<EvaluationLayerKind> ExecutionOrder,
    string SelectedRootSourceId,
    IReadOnlyList<string> RejectedRootSourceIds,
    Vector3 RootPositionMeters,
    Vector3 HipsDeltaFromRestMeters,
    Quaternion[] FinalLocalRotations,
    PoseTransform[] PreConstraintWorldTransforms,
    PoseTransform[] FinalPrimaryWorldTransforms,
    bool HeadNeckMergedInLayer2,
    float EffectiveChestShoulderScale,
    PoseTransform? WeaponWorldTransform,
    Vector3? WeaponBladeTipWorldMeters,
    Vector3? SecondaryHiltTargetWorldMeters,
    SecondaryPhysicsResult SecondaryPhysics,
    bool PrimaryBonesImmutableAfterLayer3,
    float MaxPrimaryBoneDriftAfterLayer4Meters,
    float MaxPrimaryBoneDriftAfterLayer4Rad,
    FaceEvaluationResult Face);

/// <summary>
/// Stateful secondary-motion solver (hair, skirt, ribbons, wings) that runs strictly in Layer 4
/// after Layer 3 contact constraints, resets or pre-rolls on teleport/seek, and receives only
/// read-only snapshots of primary bones so it can never mutate them back.
/// </summary>
internal sealed class SecondaryPhysicsSolver
{
    private const float FixedPreRollDt = 1f / 60f;

    private sealed class ChainRuntime
    {
        public Vector3 PrevAnchor;
        public Vector3 TipPos;
        public Vector3 TipVel;
        public bool Initialized;
    }

    private readonly Dictionary<string, ChainRuntime> _state = new(StringComparer.Ordinal);

    public void ResetAll() => _state.Clear();

    public SecondaryPhysicsResult Step(
        SkeletonRestProfile profile,
        ReadOnlySpan<PoseTransform> constrainedPrimaryWorld,
        SecondaryPhysicsInput input)
    {
        var configs = input.Chains;
        if (configs is null || configs.Count == 0)
            return new SecondaryPhysicsResult(false, SecondaryResetReason.None, 0, Array.Empty<SecondaryChainOutput>());

        float dt = Math.Clamp(input.DeltaTimeSec, 0f, 0.05f);
        float jumpThreshSq = input.TeleportDistanceThresholdMeters * input.TeleportDistanceThresholdMeters;
        int preRoll = Math.Max(0, input.PreRollSteps);

        bool anyReset = false;
        var reason = SecondaryResetReason.None;
        int executedPreRoll = 0;
        var outputs = new List<SecondaryChainOutput>(configs.Count);

        foreach (var cfg in configs)
        {
            int bi = (int)cfg.AttachBone;
            var boneWorld = (uint)bi < (uint)constrainedPrimaryWorld.Length && profile.HasBone[bi]
                ? constrainedPrimaryWorld[bi]
                : PoseTransform.Identity;

            var anchor = boneWorld.TransformPoint(cfg.AttachLocalOffset);
            var restDirLocal = cfg.RestDirectionLocal.LengthSquared() > 1e-6f
                ? Vector3.Normalize(cfg.RestDirectionLocal)
                : -Vector3.UnitY;
            var restDirWorld = Vector3.Normalize(Vector3.Transform(restDirLocal, boneWorld.Rotation));
            float segLen = MathF.Max(0.01f, cfg.SegmentLengthMeters);
            var restTip = anchor + restDirWorld * segLen;
            var gravity = cfg.Gravity ?? new Vector3(0f, -9.81f, 0f);

            if (!_state.TryGetValue(cfg.ChainId, out var rt))
            {
                rt = new ChainRuntime();
                _state[cfg.ChainId] = rt;
            }

            bool chainReset = false;
            var chainReason = SecondaryResetReason.None;
            if (!rt.Initialized)
            {
                chainReset = true;
                chainReason = SecondaryResetReason.FirstFrame;
            }
            else if (input.IsTeleportOrSeek)
            {
                chainReset = true;
                chainReason = SecondaryResetReason.ExplicitTeleportOrSeek;
            }
            else if (Vector3.DistanceSquared(anchor, rt.PrevAnchor) > jumpThreshSq)
            {
                chainReset = true;
                chainReason = SecondaryResetReason.DisplacementJump;
            }

            if (chainReset)
            {
                rt.PrevAnchor = anchor;
                rt.TipPos = restTip;
                rt.TipVel = Vector3.Zero;
                rt.Initialized = true;
                anyReset = true;
                if (chainReason > reason) reason = chainReason;

                if (preRoll > 0)
                {
                    for (int s = 0; s < preRoll; s++)
                        IntegrateSingleStep(rt, anchor, restTip, segLen, cfg.Stiffness, cfg.Damping, gravity, FixedPreRollDt);
                    if (preRoll > executedPreRoll) executedPreRoll = preRoll;
                }
            }
            else if (dt > 1e-6f)
            {
                IntegrateSingleStep(rt, anchor, restTip, segLen, cfg.Stiffness, cfg.Damping, gravity, dt);
                rt.PrevAnchor = anchor;
            }

            outputs.Add(new SecondaryChainOutput(cfg.ChainId, cfg.AttachBone, anchor, rt.TipPos, rt.TipVel, chainReset));
        }

        return new SecondaryPhysicsResult(anyReset, reason, executedPreRoll, outputs);
    }

    private static void IntegrateSingleStep(
        ChainRuntime rt,
        Vector3 anchor,
        Vector3 restTip,
        float segLen,
        float stiffness,
        float damping,
        Vector3 gravity,
        float dt)
    {
        float k = MathF.Max(0f, stiffness);
        float c = MathF.Max(0f, damping);
        Vector3 accel = (restTip - rt.TipPos) * k - rt.TipVel * c + gravity * 0.15f;
        rt.TipVel += accel * dt;
        var nextPos = rt.TipPos + rt.TipVel * dt;

        // Enforce inextensible chain segment length around anchor
        var offset = nextPos - anchor;
        float len = offset.Length();
        if (len > 1e-6f)
            nextPos = anchor + offset * (segLen / len);
        else
            nextPos = restTip;

        // Remove radial velocity component after projection for stability
        var radial = Vector3.Normalize(nextPos - anchor);
        rt.TipVel -= radial * Vector3.Dot(rt.TipVel, radial);
        rt.TipPos = nextPos;
    }
}

/// <summary>
/// Strict 5-layer pose evaluation pipeline implementing 02-角色与演出制作规范 §3:
/// 1. Base Motion (single root displacement source per instant)
/// 2. Emotion &amp; Posture (per-bone mask, chest/shoulder perturbation suppression while drawing blade, head/neck attention merged early)
/// 3. Contact Constraints (foot planting, seat edge, hand contacts; single-hand drives weapon, two-hand secondary follows hilt)
/// 4. Secondary Physics (follows post-constraint skeleton, reset/pre-roll on teleport or seek, forbidden from writing back to primary bones)
/// 5. Face &amp; Attention (close-up preserves director expression, speech only occupies allowed mouth weight; eye gaze only, no head/neck write).
/// </summary>
internal sealed class FiveLayerPoseBlender
{
    private static readonly HashSet<string> KnownMouthChannelTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "i", "u", "e", "o", "aa", "ih", "ou", "ee", "oh",
        "mth_a", "mth_i", "mth_u", "mth_e", "mth_o", "mth_up", "mth_down", "mth_fun", "mth_joy", "mth_sorrow", "mth_angry",
        "jawOpen", "mouthClose", "mouthFunnel", "mouthPucker", "mouthSmileLeft", "mouthSmileRight",
        "mouthFrownLeft", "mouthFrownRight", "mouthStretchLeft", "mouthStretchRight", "mouthLowerDownLeft", "mouthLowerDownRight"
    };

    private readonly SecondaryPhysicsSolver _secondarySolver = new();

    public void ResetSecondaryPhysics() => _secondarySolver.ResetAll();

    public FiveLayerEvaluationResult Evaluate(
        SkeletonRestProfile profile,
        BaseMotionInput baseMotion,
        EmotionPostureInput? emotionPosture = null,
        ContactConstraintsInput? contacts = null,
        SecondaryPhysicsInput? secondaryPhysics = null,
        FaceExpressionInput? face = null,
        AttentionInput? attention = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(baseMotion);

        var order = new List<EvaluationLayerKind>(5);

        // =========================================================================
        // Layer 1: Base Motion — strictly ONE root displacement source per instant
        // =========================================================================
        order.Add(EvaluationLayerKind.BaseMotion);

        var localRots = new Quaternion[SkeletonRestProfile.BoneCount];
        for (int b = 0; b < SkeletonRestProfile.BoneCount; b++)
        {
            if (profile.HasBone[b] && b < baseMotion.LocalRotations.Length)
                localRots[b] = MotionRetargetingService.NormalizeSafe(baseMotion.LocalRotations[b]);
            else
                localRots[b] = profile.RestLocalRotation[b];
        }

        Vector3 hipsDelta = baseMotion.HipsDeltaFromRestMeters;
        var (selectedRootId, rejectedRootIds, rootPos) = SelectSingleRootSource(baseMotion);

        // =========================================================================
        // Layer 2: Emotion & Posture — local mask, draw-blade chest/shoulder damping,
        //          and EARLY head/neck rotation merge from attention
        // =========================================================================
        order.Add(EvaluationLayerKind.EmotionAndPosture);

        float effectiveChestScale = 1f;
        if (emotionPosture is not null)
        {
            float layerW = Math.Clamp(emotionPosture.BlendWeight01, 0f, 1f);
            var mask = emotionPosture.Mask ?? HumanoidBoneMask.UpperBody;
            effectiveChestScale = emotionPosture.IsDrawingBlade
                ? Math.Clamp(emotionPosture.DrawBladeChestShoulderScale, 0f, 1f)
                : 1f;

            if (emotionPosture.AdditiveDeltaRotations is not null && layerW > 1e-5f)
            {
                foreach (var kv in emotionPosture.AdditiveDeltaRotations)
                {
                    int bi = (int)kv.Key;
                    if ((uint)bi >= (uint)SkeletonRestProfile.BoneCount || !profile.HasBone[bi])
                        continue;

                    float bw = mask[kv.Key] * layerW;
                    if (HumanoidBoneMask.IsChestOrShoulder(kv.Key))
                        bw *= effectiveChestScale;
                    if (bw <= 1e-5f) continue;

                    var scaledDelta = MotionRetargetingService.SlerpShortestArc(Quaternion.Identity, kv.Value, bw);
                    localRots[bi] = MotionRetargetingService.NormalizeSafe(localRots[bi] * scaledDelta);
                }
            }

            // Center-of-mass sway adjusts hips delta only when hips is included in mask; never mutates Layer 1 root displacement!
            float hipsMask = mask[HumanoidBoneId.Hips] * layerW * (emotionPosture.IsDrawingBlade ? effectiveChestScale : 1f);
            if (hipsMask > 1e-5f && emotionPosture.CenterOfMassSwayMeters.LengthSquared() > 1e-10f)
                hipsDelta += emotionPosture.CenterOfMassSwayMeters * hipsMask;
        }

        // Merge head/neck attention rotation into Layer 2 BEFORE Layer 3 contacts & Layer 4 secondary physics!
        bool headNeckMerged = false;
        if (attention is { IsEnabled: true } att && att.Weight01 > 1e-5f)
        {
            float aw = Math.Clamp(att.Weight01, 0f, 1f);
            float neckShare = profile.HasBone[(int)HumanoidBoneId.Neck] ? Math.Clamp(att.NeckShare01, 0f, 0.75f) : 0f;
            float headShare = 1f - neckShare;

            if (profile.HasBone[(int)HumanoidBoneId.Neck] && neckShare > 1e-5f)
            {
                var qNeck = Quaternion.CreateFromYawPitchRoll(att.HeadYawRad * neckShare, att.HeadPitchRad * neckShare, att.HeadRollRad * neckShare);
                var scaled = MotionRetargetingService.SlerpShortestArc(Quaternion.Identity, qNeck, aw);
                int ni = (int)HumanoidBoneId.Neck;
                localRots[ni] = MotionRetargetingService.NormalizeSafe(localRots[ni] * scaled);
            }
            if (profile.HasBone[(int)HumanoidBoneId.Head])
            {
                var qHead = Quaternion.CreateFromYawPitchRoll(att.HeadYawRad * headShare, att.HeadPitchRad * headShare, att.HeadRollRad * headShare);
                var scaled = MotionRetargetingService.SlerpShortestArc(Quaternion.Identity, qHead, aw);
                int hi = (int)HumanoidBoneId.Head;
                localRots[hi] = MotionRetargetingService.NormalizeSafe(localRots[hi] * scaled);
            }
            headNeckMerged = true;
        }

        var preConstraintWorld = profile.EvaluateForwardKinematics(localRots, hipsDelta, rootPos);

        // =========================================================================
        // Layer 3: Contact Constraints — feet, seat edge, hands, weapon grip
        // =========================================================================
        order.Add(EvaluationLayerKind.ContactConstraints);

        PoseTransform? weaponWorld = null;
        Vector3? bladeTipWorld = null;
        Vector3? secondaryHiltTarget = null;

        if (contacts is not null)
        {
            // Seat edge constraint (blends pelvis/hips delta without overriding Layer 1 root position)
            if (contacts.SeatEdge is { Weight01: > 1e-5f } seat && profile.HasBone[(int)HumanoidBoneId.Hips])
            {
                float sw = Math.Clamp(seat.Weight01, 0f, 1f);
                var curHipsWorld = preConstraintWorld[(int)HumanoidBoneId.Hips].Position;
                var deltaToSeat = seat.SeatEdgePositionMeters - curHipsWorld;
                hipsDelta += deltaToSeat * sw;
            }

            // Foot planting constraints (weight == 0 preserves jump/airborne pose untouched; 0..1 fades smoothly)
            if (contacts.LeftFoot is { Weight01: > 1e-5f } lf)
            {
                var goalAnkle = lf.TargetPositionMeters + new Vector3(0f, profile.LeftSoleOffsetMeters, 0f);
                MotionRetargetingService.SolveLegTwoBoneIk(profile, localRots, hipsDelta, left: true, goalAnkle, lf.Weight01, rootPos);
            }
            if (contacts.RightFoot is { Weight01: > 1e-5f } rf)
            {
                var goalAnkle = rf.TargetPositionMeters + new Vector3(0f, profile.RightSoleOffsetMeters, 0f);
                MotionRetargetingService.SolveLegTwoBoneIk(profile, localRots, hipsDelta, left: false, goalAnkle, rf.Weight01, rootPos);
            }

            // Explicit hand contacts (e.g. wall/prop touch)
            ApplyArmContactIfAny(profile, localRots, hipsDelta, rootPos, contacts.LeftHand, left: true);
            ApplyArmContactIfAny(profile, localRots, hipsDelta, rootPos, contacts.RightHand, left: false);

            // Weapon grip: single-hand -> hand drives weapon; two-hand -> primary hand drives weapon, secondary follows hilt!
            if (contacts.WeaponGrip is { Mode: not WeaponGripMode.None } wg)
            {
                bool primaryRight = wg.Mode is WeaponGripMode.SingleHandRight or WeaponGripMode.TwoHandedRightPrimary;
                bool twoHanded = wg.Mode is WeaponGripMode.TwoHandedRightPrimary or WeaponGripMode.TwoHandedLeftPrimary;
                var primaryBone = primaryRight ? HumanoidBoneId.RightHand : HumanoidBoneId.LeftHand;
                var fkBeforeWeapon = profile.EvaluateForwardKinematics(localRots, hipsDelta, rootPos);

                if (profile.HasBone[(int)primaryBone])
                {
                    var primaryWorld = fkBeforeWeapon[(int)primaryBone];
                    var wTransform = primaryWorld.ComposeChild(wg.PrimaryHandLocalGripOffset, wg.PrimaryHandLocalGripRotation);
                    weaponWorld = wTransform;
                    bladeTipWorld = wTransform.TransformPoint(wg.BladeTipLocalOffset);

                    if (twoHanded && wg.SecondaryHandFollowWeight01 > 1e-5f)
                    {
                        var hiltWorld = wTransform.TransformPoint(wg.SecondaryHandHiltLocalOffset);
                        secondaryHiltTarget = hiltWorld;
                        bool secondaryIsLeft = primaryRight;
                        var upper = secondaryIsLeft ? HumanoidBoneId.LeftUpperArm : HumanoidBoneId.RightUpperArm;
                        var lower = secondaryIsLeft ? HumanoidBoneId.LeftLowerArm : HumanoidBoneId.RightLowerArm;
                        var hand = secondaryIsLeft ? HumanoidBoneId.LeftHand : HumanoidBoneId.RightHand;
                        // Elbow pole points slightly back and outward
                        var pole = new Vector3(secondaryIsLeft ? 0.5f : -0.5f, -0.35f, -0.75f);
                        MotionRetargetingService.SolveTwoBoneIk(
                            profile, localRots, hipsDelta, upper, lower, hand,
                            hiltWorld, pole, wg.SecondaryHandFollowWeight01,
                            desiredEndWorldRot: wTransform.Rotation,
                            rootOffset: rootPos);
                    }
                }
            }
        }

        // Freeze post-Layer-3 primary skeleton transforms before Layer 4!
        var constrainedWorld = profile.EvaluateForwardKinematics(localRots, hipsDelta, rootPos);
        var frozenSnapshot = (PoseTransform[])constrainedWorld.Clone();

        // =========================================================================
        // Layer 4: Secondary Physics — follows constrained skeleton, reset/pre-roll,
        //          strictly forbidden from modifying any primary bone!
        // =========================================================================
        order.Add(EvaluationLayerKind.SecondaryPhysics);

        var secResult = secondaryPhysics is not null
            ? _secondarySolver.Step(profile, frozenSnapshot, secondaryPhysics)
            : new SecondaryPhysicsResult(false, SecondaryResetReason.None, 0, Array.Empty<SecondaryChainOutput>());

        // Verify post-Layer-4 primary bones match the frozen Layer-3 snapshot exactly
        var postLayer4World = profile.EvaluateForwardKinematics(localRots, hipsDelta, rootPos);
        float maxPosDrift = 0f;
        float maxRotDrift = 0f;
        for (int b = 0; b < SkeletonRestProfile.BoneCount; b++)
        {
            if (!profile.HasBone[b]) continue;
            float dp = Vector3.Distance(frozenSnapshot[b].Position, postLayer4World[b].Position);
            float dr = CriticallyDampedSpring.AngularDistanceRad(frozenSnapshot[b].Rotation, postLayer4World[b].Rotation);
            if (dp > maxPosDrift) maxPosDrift = dp;
            if (dr > maxRotDrift) maxRotDrift = dr;
        }
        bool primaryImmutable = maxPosDrift == 0f && maxRotDrift == 0f;

        // =========================================================================
        // Layer 5: Face & Attention — close-up preserves director expression,
        //          speech only occupies allowed mouth weight, eye gaze only (no head/neck write)
        // =========================================================================
        order.Add(EvaluationLayerKind.FaceAndAttention);

        var gaze = attention is { IsEnabled: true } a5
            ? new Vector2(Math.Clamp(a5.EyeGazeNormalized.X, -1f, 1f), Math.Clamp(a5.EyeGazeNormalized.Y, -1f, 1f))
            : Vector2.Zero;
        var faceResult = EvaluateFaceLayer(face, gaze);

        return new FiveLayerEvaluationResult(
            ExecutionOrder: order,
            SelectedRootSourceId: selectedRootId,
            RejectedRootSourceIds: rejectedRootIds,
            RootPositionMeters: rootPos,
            HipsDeltaFromRestMeters: hipsDelta,
            FinalLocalRotations: localRots,
            PreConstraintWorldTransforms: preConstraintWorld,
            FinalPrimaryWorldTransforms: frozenSnapshot,
            HeadNeckMergedInLayer2: headNeckMerged,
            EffectiveChestShoulderScale: effectiveChestScale,
            WeaponWorldTransform: weaponWorld,
            WeaponBladeTipWorldMeters: bladeTipWorld,
            SecondaryHiltTargetWorldMeters: secondaryHiltTarget,
            SecondaryPhysics: secResult,
            PrimaryBonesImmutableAfterLayer3: primaryImmutable,
            MaxPrimaryBoneDriftAfterLayer4Meters: maxPosDrift,
            MaxPrimaryBoneDriftAfterLayer4Rad: maxRotDrift,
            Face: faceResult);
    }

    private static (string SelectedId, IReadOnlyList<string> RejectedIds, Vector3 RootPos) SelectSingleRootSource(BaseMotionInput input)
    {
        var proposals = input.RootProposals;
        if (proposals is null || proposals.Count == 0)
            return (input.ActiveClipId, Array.Empty<string>(), Vector3.Zero);

        RootMotionSourceProposal? winner = null;
        foreach (var p in proposals)
        {
            if (p.Weight01 <= 0f) continue;
            if (winner is null || IsBetterRootSource(p, winner))
                winner = p;
        }

        if (winner is null)
        {
            return (input.ActiveClipId, proposals.Select(p => p.SourceId).ToArray(), Vector3.Zero);
        }

        var rejected = new List<string>(proposals.Count - 1);
        bool skippedWinner = false;
        foreach (var p in proposals)
        {
            if (!skippedWinner && ReferenceEquals(p, winner))
            {
                skippedWinner = true;
                continue;
            }
            rejected.Add(p.SourceId);
        }

        return (winner.SourceId, rejected, winner.RootDisplacementMeters);
    }

    private static bool IsBetterRootSource(RootMotionSourceProposal candidate, RootMotionSourceProposal current)
    {
        if (candidate.Priority != current.Priority) return candidate.Priority > current.Priority;
        if (candidate.IsPrimary != current.IsPrimary) return candidate.IsPrimary;
        if (MathF.Abs(candidate.Weight01 - current.Weight01) > 1e-6f) return candidate.Weight01 > current.Weight01;
        return string.CompareOrdinal(candidate.SourceId, current.SourceId) < 0;
    }

    private static void ApplyArmContactIfAny(
        SkeletonRestProfile profile,
        Quaternion[] localRots,
        Vector3 hipsDelta,
        Vector3 rootPos,
        LimbContactTarget? contact,
        bool left)
    {
        if (contact is not { Weight01: > 1e-5f }) return;
        var upper = left ? HumanoidBoneId.LeftUpperArm : HumanoidBoneId.RightUpperArm;
        var lower = left ? HumanoidBoneId.LeftLowerArm : HumanoidBoneId.RightLowerArm;
        var hand = left ? HumanoidBoneId.LeftHand : HumanoidBoneId.RightHand;
        var pole = new Vector3(left ? 0.5f : -0.5f, -0.35f, -0.75f);
        MotionRetargetingService.SolveTwoBoneIk(profile, localRots, hipsDelta, upper, lower, hand, contact.TargetPositionMeters, pole, contact.Weight01, contact.TargetRotation, rootPos);
    }

    private static FaceEvaluationResult EvaluateFaceLayer(FaceExpressionInput? input, Vector2 eyeGaze)
    {
        var weights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (input is null)
        {
            return new FaceEvaluationResult(weights, eyeGaze, 0f, 0f, false, true, HeadNeckModifiedInLayer5: false, NeedsSubtitleFallback: false);
        }

        bool IsSupported(string channel) => input.SupportedChannels is null || input.SupportedChannels.Contains(channel);
        bool isCloseUp = input.Framing == ShotFramingKind.CloseUp;
        var lockedDirectorChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Ambient channels (idle smile, auto-blink)
        if (input.AmbientChannels is not null)
        {
            foreach (var kv in input.AmbientChannels)
            {
                if (!IsSupported(kv.Key)) continue;
                weights[kv.Key] = Math.Clamp(kv.Value, 0f, 1f);
            }
        }

        // 2. Director channels (strict priority on close-up)
        float maxDirectorMouthWeight = 0f;
        float minDirectorAllowedSpeechShare = 1f;
        if (input.DirectorChannels is not null)
        {
            foreach (var dc in input.DirectorChannels)
            {
                if (!IsSupported(dc.Channel)) continue;
                float dw = Math.Clamp(dc.Weight01, 0f, 1f);
                if (isCloseUp && input.CloseUpLocksDirectorExpressions)
                {
                    weights[dc.Channel] = dw;
                    lockedDirectorChannels.Add(dc.Channel);
                }
                else if (dc.Mode == ExpressionBlendMode.Override)
                {
                    weights[dc.Channel] = dw;
                }
                else
                {
                    float cur = weights.TryGetValue(dc.Channel, out var existing) ? existing : 0f;
                    weights[dc.Channel] = Math.Clamp(cur + dw, 0f, 1f);
                }

                if (dc.Category == ExpressionChannelCategory.Mouth)
                {
                    if (dw > maxDirectorMouthWeight) maxDirectorMouthWeight = dw;
                    float share = Math.Clamp(dc.AllowedSpeechMouthShare01, 0f, 1f);
                    if (share < minDirectorAllowedSpeechShare) minDirectorAllowedSpeechShare = share;
                }
            }
        }

        // 3. Speech lip-sync — strictly confined to mouth channels & allowed mouth weight budget
        float baseCap = isCloseUp
            ? Math.Clamp(input.DefaultCloseUpSpeechMouthCap01, 0f, 1f)
            : Math.Clamp(input.DefaultNormalSpeechMouthCap01, 0f, 1f);
        float allowedBudget = MathF.Min(baseCap, minDirectorAllowedSpeechShare);
        if (isCloseUp)
            allowedBudget = MathF.Min(allowedBudget, MathF.Max(0f, 1f - maxDirectorMouthWeight));

        float appliedSpeechTotal = 0f;
        bool speechClamped = false;
        bool needsSubtitleFallback = false;

        if (input.SpeechLipSync is { OverallWeight01: > 1e-5f, MouthWeights.Count: > 0 } speech)
        {
            float overall = Math.Clamp(speech.OverallWeight01, 0f, 1f);
            var validSpeech = new List<(string Channel, float Weight)>();
            float requestedSum = 0f;
            int supportedMouthCount = 0;

            foreach (var kv in speech.MouthWeights)
            {
                if (!IsMouthChannel(kv.Key)) continue;
                float req = Math.Clamp(kv.Value * overall, 0f, 1f);
                if (req <= 1e-5f) continue;
                if (!IsSupported(kv.Key)) continue;
                supportedMouthCount++;
                if (lockedDirectorChannels.Contains(kv.Key))
                {
                    speechClamped = true;
                    continue;
                }
                validSpeech.Add((kv.Key, req));
                requestedSum += req;
            }

            if (supportedMouthCount == 0 && speech.MouthWeights.Values.Any(v => v * overall > 1e-5f))
                needsSubtitleFallback = true;

            if (requestedSum > 1e-5f)
            {
                float scale = 1f;
                if (requestedSum > allowedBudget)
                {
                    scale = allowedBudget / requestedSum;
                    speechClamped = true;
                }

                foreach (var (ch, w) in validSpeech)
                {
                    float eff = w * scale;
                    float cur = weights.TryGetValue(ch, out var existing) ? existing : 0f;
                    weights[ch] = Math.Clamp(MathF.Max(cur, eff), 0f, 1f);
                    appliedSpeechTotal += eff;
                }
            }
        }

        // Verify all close-up locked director channels remain strictly preserved
        bool directorPreserved = true;
        if (isCloseUp && input.DirectorChannels is not null && input.CloseUpLocksDirectorExpressions)
        {
            foreach (var dc in input.DirectorChannels)
            {
                if (!IsSupported(dc.Channel)) continue;
                if (!weights.TryGetValue(dc.Channel, out var actual) || MathF.Abs(actual - Math.Clamp(dc.Weight01, 0f, 1f)) > 1e-6f)
                {
                    directorPreserved = false;
                    break;
                }
            }
        }

        return new FaceEvaluationResult(
            FinalChannelWeights: weights,
            EyeGazeNormalized: eyeGaze,
            EffectiveAllowedSpeechMouthWeight01: allowedBudget,
            AppliedSpeechMouthTotalWeight: appliedSpeechTotal,
            SpeechWasClamped: speechClamped,
            DirectorChannelsPreserved: directorPreserved,
            HeadNeckModifiedInLayer5: false,
            NeedsSubtitleFallback: needsSubtitleFallback);
    }

    private static bool IsMouthChannel(string channel) =>
        KnownMouthChannelTokens.Contains(channel)
        || channel.Contains("mth", StringComparison.OrdinalIgnoreCase)
        || channel.Contains("mouth", StringComparison.OrdinalIgnoreCase)
        || channel.Contains("jaw", StringComparison.OrdinalIgnoreCase);
}
