using System.Numerics;

namespace FtcSwitcher.True3D;

/// <summary>
/// First 8 canonical base motions (per 02-角色与演出制作规范 §1 and P-03).
/// </summary>
internal enum BasicMotionState
{
    Idle = 0,
    SitDown = 1,
    StandUp = 2,
    WalkStop = 3,
    TurnAround = 4,
    HoldSign = 5,
    WaveHand = 6,
    DrawBlade = 7
}

internal enum PostureKind
{
    Standing = 0,
    Sitting = 1
}

internal enum HoldSignPhase
{
    None = 0,
    Raising = 1,
    Holding = 2,
    Lowering = 3
}

internal sealed record BasicMotionDefinition(
    BasicMotionState State,
    string MotionId,
    string DisplayName,
    float DurationSec,
    bool Loop,
    bool RequiresStanding,
    bool EndsSeated,
    float DefaultBlendHalfLifeSec,
    string FallbackBuiltinClipId);

internal static class BasicMotionCatalog
{
    public static readonly IReadOnlyList<BasicMotionDefinition> All =
    [
        new(BasicMotionState.Idle,       "idle_base",   "待机", 2.40f, Loop: true,  RequiresStanding: true,  EndsSeated: false, DefaultBlendHalfLifeSec: 0.10f, FallbackBuiltinClipId: "idle_breath"),
        new(BasicMotionState.SitDown,    "sit_down",    "坐下", 0.85f, Loop: false, RequiresStanding: true,  EndsSeated: true,  DefaultBlendHalfLifeSec: 0.12f, FallbackBuiltinClipId: "sit_edge"),
        new(BasicMotionState.StandUp,    "stand_up",    "起身", 0.80f, Loop: false, RequiresStanding: false, EndsSeated: false, DefaultBlendHalfLifeSec: 0.12f, FallbackBuiltinClipId: "idle_breath"),
        new(BasicMotionState.WalkStop,   "walk_stop",   "走停", 1.20f, Loop: false, RequiresStanding: true,  EndsSeated: false, DefaultBlendHalfLifeSec: 0.09f, FallbackBuiltinClipId: "idle_breath"),
        new(BasicMotionState.TurnAround, "turn_around", "转身", 0.75f, Loop: false, RequiresStanding: true,  EndsSeated: false, DefaultBlendHalfLifeSec: 0.08f, FallbackBuiltinClipId: "spin_hero"),
        new(BasicMotionState.HoldSign,   "hold_sign",   "举牌", 0.50f, Loop: true,  RequiresStanding: true,  EndsSeated: false, DefaultBlendHalfLifeSec: 0.09f, FallbackBuiltinClipId: "wave_hello"),
        new(BasicMotionState.WaveHand,   "wave_hand",   "挥手", 1.10f, Loop: false, RequiresStanding: false, EndsSeated: false, DefaultBlendHalfLifeSec: 0.08f, FallbackBuiltinClipId: "wave_hello"),
        new(BasicMotionState.DrawBlade,  "draw_blade",  "拔刀", 1.40f, Loop: false, RequiresStanding: true,  EndsSeated: false, DefaultBlendHalfLifeSec: 0.07f, FallbackBuiltinClipId: "dawn_ultimate")
    ];

    private static readonly Dictionary<BasicMotionState, BasicMotionDefinition> ByState =
        All.ToDictionary(d => d.State);

    private static readonly Dictionary<string, BasicMotionDefinition> ById =
        All.ToDictionary(d => d.MotionId, StringComparer.OrdinalIgnoreCase);

    public static BasicMotionDefinition Get(BasicMotionState state) => ByState[state];

    public static bool TryGetById(string? motionId, out BasicMotionDefinition? def)
    {
        if (!string.IsNullOrWhiteSpace(motionId) && ById.TryGetValue(motionId.Trim(), out def))
            return true;
        def = null;
        return false;
    }
}

/// <summary>
/// Unconditionally stable analytical critically damped spring damper (<c>x'' + 2ωx' + ω²(x-g) = 0</c>).
/// Uses the exact root <c>ωh ≈ 1.67834699</c> of <c>e^(-u)(1+u) = 0.5</c> so displacement from rest
/// reaches precisely 50% at <c>t = halfLife</c> with zero overshoot.
/// </summary>
internal static class CriticallyDampedSpring
{
    private const double ExactHalfLifeOmegaFactor = 1.6783469900166605;
    private const float MinHalfLife = 1e-6f;

    public static float HalfLifeToOmega(float halfLifeSec) =>
        halfLifeSec <= MinHalfLife ? float.PositiveInfinity : (float)(ExactHalfLifeOmegaFactor / halfLifeSec);

    public static void Step(ref float x, ref float v, float goal, float halfLifeSec, float dtSec)
    {
        if (dtSec <= 0f) return;
        if (halfLifeSec <= MinHalfLife)
        {
            x = goal;
            v = 0f;
            return;
        }

        double w = ExactHalfLifeOmegaFactor / halfLifeSec;
        double dt = dtSec;
        double j0 = x - goal;
        double j1 = v + j0 * w;
        double e = Math.Exp(-w * dt);
        x = (float)(e * (j0 + j1 * dt) + goal);
        v = (float)(e * (v - j1 * w * dt));
    }

    public static void Decay(ref float x, ref float v, float halfLifeSec, float dtSec) =>
        Step(ref x, ref v, 0f, halfLifeSec, dtSec);

    public static void Step(ref Vector3 x, ref Vector3 v, Vector3 goal, float halfLifeSec, float dtSec)
    {
        if (dtSec <= 0f) return;
        if (halfLifeSec <= MinHalfLife)
        {
            x = goal;
            v = Vector3.Zero;
            return;
        }

        double w = ExactHalfLifeOmegaFactor / halfLifeSec;
        double dt = dtSec;
        float e = (float)Math.Exp(-w * dt);
        float wf = (float)w;
        float wdt = (float)(w * dt);
        var j0 = x - goal;
        var j1 = v + j0 * wf;
        x = e * (j0 + j1 * dtSec) + goal;
        v = e * (v - j1 * wdt);
    }

    public static void Decay(ref Vector3 x, ref Vector3 v, float halfLifeSec, float dtSec) =>
        Step(ref x, ref v, Vector3.Zero, halfLifeSec, dtSec);

    public static void StepAngle(ref float angleRad, ref float velRadPerSec, float goalRad, float halfLifeSec, float dtSec)
    {
        float diff = WrapAnglePi(angleRad - goalRad);
        float target = angleRad - diff;
        Step(ref angleRad, ref velRadPerSec, target, halfLifeSec, dtSec);
        angleRad = WrapAnglePi(angleRad);
    }

    public static void Step(ref Quaternion q, ref Vector3 angularVelRad, Quaternion goal, float halfLifeSec, float dtSec)
    {
        if (dtSec <= 0f) return;
        goal = NormalizeSafe(goal);
        if (halfLifeSec <= MinHalfLife)
        {
            q = goal;
            angularVelRad = Vector3.Zero;
            return;
        }

        var rel = NormalizeSafe(NormalizeSafe(q) * Quaternion.Conjugate(goal));
        var offsetVec = ToRotationVector(rel);
        Decay(ref offsetVec, ref angularVelRad, halfLifeSec, dtSec);
        q = NormalizeSafe(FromRotationVector(offsetVec) * goal);
    }

    public static float WrapAnglePi(float angleRad)
    {
        float a = (angleRad + MathF.PI) % (2f * MathF.PI);
        if (a < 0f) a += 2f * MathF.PI;
        return a - MathF.PI;
    }

    public static Quaternion NormalizeSafe(Quaternion q)
    {
        float lenSq = q.LengthSquared();
        if (lenSq < 1e-12f || !float.IsFinite(lenSq)) return Quaternion.Identity;
        return q * (1f / MathF.Sqrt(lenSq));
    }

    public static Vector3 ToRotationVector(Quaternion q)
    {
        q = NormalizeSafe(q);
        if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        var v = new Vector3(q.X, q.Y, q.Z);
        float len = v.Length();
        if (len < 1e-6f) return 2f * v;
        float angle = 2f * MathF.Atan2(len, q.W);
        return v * (angle / len);
    }

    public static Quaternion FromRotationVector(Vector3 rv)
    {
        float angle = rv.Length();
        if (angle < 1e-6f)
            return NormalizeSafe(new Quaternion(0.5f * rv.X, 0.5f * rv.Y, 0.5f * rv.Z, 1f));
        float half = 0.5f * angle;
        float s = MathF.Sin(half) / angle;
        return NormalizeSafe(new Quaternion(rv.X * s, rv.Y * s, rv.Z * s, MathF.Cos(half)));
    }

    public static float AngularDistanceRad(Quaternion a, Quaternion b)
    {
        float dot = MathF.Abs(Quaternion.Dot(NormalizeSafe(a), NormalizeSafe(b)));
        dot = Math.Clamp(dot, 0f, 1f);
        return 2f * MathF.Acos(dot);
    }
}

/// <summary>
/// Compact pure-logic humanoid pose sampled across the 15 primary articulation bones plus
/// root, prop, and contact constraint channels.
/// </summary>
internal sealed class MotionPose
{
    public static readonly HumanoidBoneId[] TrackedBones =
    [
        HumanoidBoneId.Hips,
        HumanoidBoneId.Spine,
        HumanoidBoneId.Chest,
        HumanoidBoneId.Neck,
        HumanoidBoneId.Head,
        HumanoidBoneId.LeftUpperArm,
        HumanoidBoneId.LeftLowerArm,
        HumanoidBoneId.LeftHand,
        HumanoidBoneId.RightUpperArm,
        HumanoidBoneId.RightLowerArm,
        HumanoidBoneId.RightHand,
        HumanoidBoneId.LeftUpperLeg,
        HumanoidBoneId.LeftLowerLeg,
        HumanoidBoneId.RightUpperLeg,
        HumanoidBoneId.RightLowerLeg
    ];

    public const int BoneCount = 15;

    public Vector3 RootPosition { get; set; }
    public float RootYawRad { get; set; }
    public Quaternion[] Joints { get; } = CreateIdentityJoints();
    public float SignRaise01 { get; set; }
    public float WeaponDrawn01 { get; set; }
    public float FootContactL01 { get; set; } = 1f;
    public float FootContactR01 { get; set; } = 1f;
    public float SeatContact01 { get; set; }

    private static Quaternion[] CreateIdentityJoints()
    {
        var arr = new Quaternion[BoneCount];
        Array.Fill(arr, Quaternion.Identity);
        return arr;
    }

    public MotionPose Clone()
    {
        var copy = new MotionPose
        {
            RootPosition = RootPosition,
            RootYawRad = RootYawRad,
            SignRaise01 = SignRaise01,
            WeaponDrawn01 = WeaponDrawn01,
            FootContactL01 = FootContactL01,
            FootContactR01 = FootContactR01,
            SeatContact01 = SeatContact01
        };
        Array.Copy(Joints, copy.Joints, BoneCount);
        return copy;
    }

    public void SetJointEulerDeg(int index, float pitchDeg, float yawDeg, float rollDeg)
    {
        const float rad = MathF.PI / 180f;
        Joints[index] = Quaternion.CreateFromYawPitchRoll(yawDeg * rad, pitchDeg * rad, rollDeg * rad);
    }

    public static float MaxJointAngleDeltaRad(MotionPose a, MotionPose b)
    {
        float max = 0f;
        for (int i = 0; i < BoneCount; i++)
        {
            float d = CriticallyDampedSpring.AngularDistanceRad(a.Joints[i], b.Joints[i]);
            if (d > max) max = d;
        }
        return max;
    }
}

internal sealed class MotionPoseVelocity
{
    public Vector3 RootVelocity { get; set; }
    public float RootYawVelocity { get; set; }
    public Vector3[] JointAngularVelocities { get; } = new Vector3[MotionPose.BoneCount];
    public float SignVelocity { get; set; }
    public float WeaponVelocity { get; set; }

    public MotionPoseVelocity Clone()
    {
        var copy = new MotionPoseVelocity
        {
            RootVelocity = RootVelocity,
            RootYawVelocity = RootYawVelocity,
            SignVelocity = SignVelocity,
            WeaponVelocity = WeaponVelocity
        };
        Array.Copy(JointAngularVelocities, copy.JointAngularVelocities, MotionPose.BoneCount);
        return copy;
    }
}

/// <summary>
/// Spring-damper inertializer: absorbs pose &amp; velocity discontinuities as decaying offsets at each
/// transition instant, guaranteeing exact C0/C1 continuity (zero pop) even across rapid interruptions
/// without simultaneously evaluating two animation graphs.
/// </summary>
internal sealed class MotionPoseInertializer
{
    private Vector3 _offRootPos;
    private Vector3 _offRootVel;
    private float _offRootYaw;
    private float _offRootYawVel;
    private readonly Vector3[] _offJointRotVec = new Vector3[MotionPose.BoneCount];
    private readonly Vector3[] _offJointAngVel = new Vector3[MotionPose.BoneCount];
    private float _offSign;
    private float _offSignVel;
    private float _offWeapon;
    private float _offWeaponVel;
    private float _halfLifeSec = 0.10f;

    public float CurrentHalfLifeSec => _halfLifeSec;

    public float MaxOffsetMagnitude()
    {
        float max = MathF.Max(_offRootPos.Length(), MathF.Abs(_offRootYaw));
        max = MathF.Max(max, MathF.Abs(_offSign));
        max = MathF.Max(max, MathF.Abs(_offWeapon));
        for (int i = 0; i < MotionPose.BoneCount; i++)
            max = MathF.Max(max, _offJointRotVec[i].Length());
        return max;
    }

    public void Reset()
    {
        _offRootPos = Vector3.Zero;
        _offRootVel = Vector3.Zero;
        _offRootYaw = 0f;
        _offRootYawVel = 0f;
        Array.Clear(_offJointRotVec);
        Array.Clear(_offJointAngVel);
        _offSign = 0f;
        _offSignVel = 0f;
        _offWeapon = 0f;
        _offWeaponVel = 0f;
    }

    public void TransitionFrom(
        MotionPose currentOutput,
        MotionPoseVelocity currentVelocity,
        MotionPose newTarget,
        MotionPoseVelocity newTargetVelocity,
        float halfLifeSec)
    {
        _halfLifeSec = MathF.Max(1e-4f, halfLifeSec);
        _offRootPos = currentOutput.RootPosition - newTarget.RootPosition;
        _offRootVel = currentVelocity.RootVelocity - newTargetVelocity.RootVelocity;
        _offRootYaw = CriticallyDampedSpring.WrapAnglePi(currentOutput.RootYawRad - newTarget.RootYawRad);
        _offRootYawVel = currentVelocity.RootYawVelocity - newTargetVelocity.RootYawVelocity;
        _offSign = currentOutput.SignRaise01 - newTarget.SignRaise01;
        _offSignVel = currentVelocity.SignVelocity - newTargetVelocity.SignVelocity;
        _offWeapon = currentOutput.WeaponDrawn01 - newTarget.WeaponDrawn01;
        _offWeaponVel = currentVelocity.WeaponVelocity - newTargetVelocity.WeaponVelocity;

        for (int i = 0; i < MotionPose.BoneCount; i++)
        {
            var rel = CriticallyDampedSpring.NormalizeSafe(
                CriticallyDampedSpring.NormalizeSafe(currentOutput.Joints[i]) *
                Quaternion.Conjugate(CriticallyDampedSpring.NormalizeSafe(newTarget.Joints[i])));
            _offJointRotVec[i] = CriticallyDampedSpring.ToRotationVector(rel);
            _offJointAngVel[i] = currentVelocity.JointAngularVelocities[i] - newTargetVelocity.JointAngularVelocities[i];
        }
    }

    public void DecayAndApply(
        MotionPose target,
        MotionPoseVelocity targetVelocity,
        float dtSec,
        out MotionPose output,
        out MotionPoseVelocity outputVelocity)
    {
        if (dtSec > 0f)
        {
            CriticallyDampedSpring.Decay(ref _offRootPos, ref _offRootVel, _halfLifeSec, dtSec);
            CriticallyDampedSpring.Decay(ref _offRootYaw, ref _offRootYawVel, _halfLifeSec, dtSec);
            CriticallyDampedSpring.Decay(ref _offSign, ref _offSignVel, _halfLifeSec, dtSec);
            CriticallyDampedSpring.Decay(ref _offWeapon, ref _offWeaponVel, _halfLifeSec, dtSec);
            for (int i = 0; i < MotionPose.BoneCount; i++)
                CriticallyDampedSpring.Decay(ref _offJointRotVec[i], ref _offJointAngVel[i], _halfLifeSec, dtSec);
        }

        output = new MotionPose
        {
            RootPosition = target.RootPosition + _offRootPos,
            RootYawRad = CriticallyDampedSpring.WrapAnglePi(target.RootYawRad + _offRootYaw),
            SignRaise01 = target.SignRaise01 + _offSign,
            WeaponDrawn01 = target.WeaponDrawn01 + _offWeapon,
            FootContactL01 = target.FootContactL01,
            FootContactR01 = target.FootContactR01,
            SeatContact01 = target.SeatContact01
        };
        outputVelocity = new MotionPoseVelocity
        {
            RootVelocity = targetVelocity.RootVelocity + _offRootVel,
            RootYawVelocity = targetVelocity.RootYawVelocity + _offRootYawVel,
            SignVelocity = targetVelocity.SignVelocity + _offSignVel,
            WeaponVelocity = targetVelocity.WeaponVelocity + _offWeaponVel
        };

        for (int i = 0; i < MotionPose.BoneCount; i++)
        {
            output.Joints[i] = CriticallyDampedSpring.NormalizeSafe(
                CriticallyDampedSpring.FromRotationVector(_offJointRotVec[i]) *
                CriticallyDampedSpring.NormalizeSafe(target.Joints[i]));
            outputVelocity.JointAngularVelocities[i] = targetVelocity.JointAngularVelocities[i] + _offJointAngVel[i];
        }
    }
}

internal sealed record MotionTransitionRecord(
    BasicMotionState FromState,
    BasicMotionState ToState,
    string PhaseTag,
    string Reason,
    float AtTimeSec,
    float HalfLifeSec);

/// <summary>
/// Finite State Machine + Spring-Damper Inertializer for the first 8 base motions.
/// Enforces posture safety (automatically bridging <c>SitDown -&gt; StandUp -&gt; X</c> and
/// <c>HoldSign(Holding) -&gt; HoldSign(Lowering) -&gt; X</c>) so the canonical sequence
/// “坐下 → 起身 → 举牌 → 落手 → 坐回” runs smoothly with zero pose pop.
/// </summary>
internal sealed class MotionFsmInertializer
{
    public const float HoldSignRaiseSec = 0.50f;
    public const float HoldSignLowerSec = 0.48f;
    private const float VelSampleEps = 0.002f;

    private readonly MotionPoseInertializer _inertializer = new();
    private readonly List<MotionTransitionRecord> _transitionLog = new();
    private readonly Func<BasicMotionState, HoldSignPhase, float, MotionPose> _sampler;

    private BasicMotionState? _pendingState;
    private string? _pendingReason;
    private MotionPose _currentPose;
    private MotionPoseVelocity _currentVelocity;

    public BasicMotionState CurrentState { get; private set; }
    public PostureKind Posture { get; private set; }
    public HoldSignPhase SignPhase { get; private set; }
    public BasicMotionState? PendingState => _pendingState;
    public float TotalTimeSec { get; private set; }
    public float StateTimeSec { get; private set; }
    public bool IsSeated => Posture == PostureKind.Sitting;
    public float ResidualOffsetMagnitude => _inertializer.MaxOffsetMagnitude();
    public MotionPose CurrentPose => _currentPose;
    public MotionPoseVelocity CurrentVelocity => _currentVelocity;
    public IReadOnlyList<MotionTransitionRecord> TransitionLog => _transitionLog;

    public MotionFsmInertializer(
        BasicMotionState initialState = BasicMotionState.Idle,
        Func<BasicMotionState, HoldSignPhase, float, MotionPose>? poseSampler = null)
    {
        _sampler = poseSampler ?? EvaluateProceduralReferencePose;
        CurrentState = initialState;
        if (initialState == BasicMotionState.SitDown)
        {
            Posture = PostureKind.Sitting;
            StateTimeSec = BasicMotionCatalog.Get(BasicMotionState.SitDown).DurationSec;
        }
        else
        {
            Posture = PostureKind.Standing;
            StateTimeSec = 0f;
        }
        SignPhase = initialState == BasicMotionState.HoldSign ? HoldSignPhase.Raising : HoldSignPhase.None;
        (_currentPose, _currentVelocity) = SampleWithVelocity(CurrentState, SignPhase, StateTimeSec);
    }

    public static bool IsDirectTransitionAllowed(BasicMotionState from, PostureKind posture, BasicMotionState to)
    {
        if (to == BasicMotionState.StandUp)
            return posture == PostureKind.Sitting || from == BasicMotionState.SitDown;

        if (posture == PostureKind.Sitting && BasicMotionCatalog.Get(to).RequiresStanding && to != BasicMotionState.SitDown)
            return false;

        return true;
    }

    public bool Request(BasicMotionState target, string reason = "request", float? blendHalfLifeOverrideSec = null)
    {
        if (target == CurrentState && target != BasicMotionState.HoldSign && _pendingState is null)
            return false;

        // If already raising/holding sign and asked to hold sign again, stay holding.
        if (CurrentState == BasicMotionState.HoldSign && target == BasicMotionState.HoldSign)
        {
            if (SignPhase == HoldSignPhase.Lowering)
            {
                _pendingState = null;
                _pendingReason = null;
                SwitchTo(BasicMotionState.HoldSign, HoldSignPhase.Raising, "re_raise_sign", blendHalfLifeOverrideSec);
                return true;
            }
            return false;
        }

        // If currently holding/raising the sign and asked to do something else, lower the sign first.
        if (CurrentState == BasicMotionState.HoldSign && SignPhase is HoldSignPhase.Raising or HoldSignPhase.Holding)
        {
            _pendingState = target;
            _pendingReason = reason;
            SwitchTo(BasicMotionState.HoldSign, HoldSignPhase.Lowering, "lower_before_transition", blendHalfLifeOverrideSec);
            return true;
        }

        // If lowering the sign, update the pending destination.
        if (CurrentState == BasicMotionState.HoldSign && SignPhase == HoldSignPhase.Lowering)
        {
            _pendingState = target;
            _pendingReason = reason;
            return true;
        }

        // If seated (or sitting down) and target requires standing, bridge through StandUp automatically.
        var targetDef = BasicMotionCatalog.Get(target);
        if ((Posture == PostureKind.Sitting || CurrentState == BasicMotionState.SitDown)
            && targetDef.RequiresStanding && target != BasicMotionState.SitDown)
        {
            _pendingState = target == BasicMotionState.Idle ? null : target;
            _pendingReason = target == BasicMotionState.Idle ? null : reason;
            if (CurrentState != BasicMotionState.StandUp)
                SwitchTo(BasicMotionState.StandUp, HoldSignPhase.None, $"bridge_stand_for_{targetDef.MotionId}", blendHalfLifeOverrideSec);
            return true;
        }

        // If already standing up and a new standing target arrives, queue it seamlessly.
        if (CurrentState == BasicMotionState.StandUp && targetDef.RequiresStanding)
        {
            _pendingState = target;
            _pendingReason = reason;
            return true;
        }

        // Ignore redundant StandUp while already standing.
        if (target == BasicMotionState.StandUp && Posture == PostureKind.Standing && CurrentState != BasicMotionState.SitDown)
            return false;

        _pendingState = null;
        _pendingReason = null;
        var nextPhase = target == BasicMotionState.HoldSign ? HoldSignPhase.Raising : HoldSignPhase.None;
        SwitchTo(target, nextPhase, reason, blendHalfLifeOverrideSec);
        return true;
    }

    public bool LowerSign(BasicMotionState? returnTo = null, string reason = "lower_sign")
    {
        if (CurrentState != BasicMotionState.HoldSign)
            return false;

        _pendingState = returnTo ?? BasicMotionState.Idle;
        _pendingReason = reason;
        if (SignPhase is HoldSignPhase.Raising or HoldSignPhase.Holding)
        {
            SwitchTo(BasicMotionState.HoldSign, HoldSignPhase.Lowering, reason, null);
        }
        return true;
    }

    /// <summary>
    /// Immediately cancels active choreography and queued actions (per 02 §3: cancel is always
    /// available), smoothly inertializing back to Idle (if standing) or seated SitDown (if seated).
    /// </summary>
    public void Cancel(string reason = "cancel", float blendHalfLifeSec = 0.08f)
    {
        _pendingState = null;
        _pendingReason = null;
        if (Posture == PostureKind.Sitting)
        {
            SwitchTo(BasicMotionState.SitDown, HoldSignPhase.None, reason, blendHalfLifeSec,
                startTimeSec: BasicMotionCatalog.Get(BasicMotionState.SitDown).DurationSec);
        }
        else
        {
            SwitchTo(BasicMotionState.Idle, HoldSignPhase.None, reason, blendHalfLifeSec);
        }
    }

    /// <summary>
    /// Resets inertial offsets (e.g. after teleport or timeline checkpoint seek).
    /// </summary>
    public void ResetInertialization()
    {
        _inertializer.Reset();
        (_currentPose, _currentVelocity) = SampleWithVelocity(CurrentState, SignPhase, StateTimeSec);
    }

    public MotionPose Update(float dtSec)
    {
        if (dtSec <= 0f) return _currentPose;

        TotalTimeSec += dtSec;
        StateTimeSec += dtSec;

        AdvanceStateMachineIfReady();

        var (targetPose, targetVel) = SampleWithVelocity(CurrentState, SignPhase, StateTimeSec);
        _inertializer.DecayAndApply(targetPose, targetVel, dtSec, out _currentPose, out _currentVelocity);
        return _currentPose;
    }

    private void AdvanceStateMachineIfReady()
    {
        var def = BasicMotionCatalog.Get(CurrentState);

        if (CurrentState == BasicMotionState.SitDown)
        {
            if (StateTimeSec >= def.DurationSec)
            {
                StateTimeSec = def.DurationSec;
                Posture = PostureKind.Sitting;
                if (_pendingState is BasicMotionState next && next != BasicMotionState.SitDown)
                {
                    var nextReason = _pendingReason ?? "queued";
                    Request(next, nextReason);
                }
            }
            return;
        }

        if (CurrentState == BasicMotionState.StandUp)
        {
            if (StateTimeSec >= def.DurationSec)
            {
                Posture = PostureKind.Standing;
                var next = _pendingState ?? BasicMotionState.Idle;
                var nextReason = _pendingReason ?? "stand_complete";
                _pendingState = null;
                _pendingReason = null;
                var nextPhase = next == BasicMotionState.HoldSign ? HoldSignPhase.Raising : HoldSignPhase.None;
                SwitchTo(next, nextPhase, nextReason, null);
            }
            return;
        }

        if (CurrentState == BasicMotionState.HoldSign)
        {
            if (SignPhase == HoldSignPhase.Raising && StateTimeSec >= HoldSignRaiseSec)
            {
                SwitchTo(BasicMotionState.HoldSign, HoldSignPhase.Holding, "sign_raised", 0.05f);
            }
            else if (SignPhase == HoldSignPhase.Lowering && StateTimeSec >= HoldSignLowerSec)
            {
                var next = _pendingState ?? BasicMotionState.Idle;
                var nextReason = _pendingReason ?? "sign_lowered";
                _pendingState = null;
                _pendingReason = null;
                var nextPhase = next == BasicMotionState.HoldSign ? HoldSignPhase.Raising : HoldSignPhase.None;
                SwitchTo(next, nextPhase, nextReason, null);
            }
            return;
        }

        if (!def.Loop && StateTimeSec >= def.DurationSec)
        {
            var next = _pendingState ?? (Posture == PostureKind.Sitting ? BasicMotionState.SitDown : BasicMotionState.Idle);
            var nextReason = _pendingReason ?? "clip_complete";
            _pendingState = null;
            _pendingReason = null;
            var nextPhase = next == BasicMotionState.HoldSign ? HoldSignPhase.Raising : HoldSignPhase.None;
            float startAt = next == BasicMotionState.SitDown && Posture == PostureKind.Sitting
                ? BasicMotionCatalog.Get(BasicMotionState.SitDown).DurationSec
                : 0f;
            SwitchTo(next, nextPhase, nextReason, null, startAt);
        }
    }

    private void SwitchTo(
        BasicMotionState nextState,
        HoldSignPhase nextPhase,
        string reason,
        float? blendHalfLifeOverrideSec,
        float startTimeSec = 0f)
    {
        float halfLife = blendHalfLifeOverrideSec ?? BasicMotionCatalog.Get(nextState).DefaultBlendHalfLifeSec;
        var (newTarget, newTargetVel) = SampleWithVelocity(nextState, nextPhase, startTimeSec);
        _inertializer.TransitionFrom(_currentPose, _currentVelocity, newTarget, newTargetVel, halfLife);

        var prevState = CurrentState;
        CurrentState = nextState;
        SignPhase = nextPhase;
        StateTimeSec = startTimeSec;
        if (nextState == BasicMotionState.SitDown && startTimeSec >= BasicMotionCatalog.Get(nextState).DurationSec)
            Posture = PostureKind.Sitting;
        else if (nextState == BasicMotionState.Idle || nextState == BasicMotionState.HoldSign)
            Posture = PostureKind.Standing;

        string tag = nextState == BasicMotionState.HoldSign ? $"{nextState}:{nextPhase}" : nextState.ToString();
        _transitionLog.Add(new MotionTransitionRecord(prevState, nextState, tag, reason, TotalTimeSec, halfLife));

        // Re-apply at dt = 0 so CurrentPose stays identical to the pre-transition output (zero pop).
        _inertializer.DecayAndApply(newTarget, newTargetVel, 0f, out _currentPose, out _currentVelocity);
    }

    private (MotionPose Pose, MotionPoseVelocity Velocity) SampleWithVelocity(BasicMotionState state, HoldSignPhase phase, float t)
    {
        var p0 = _sampler(state, phase, t);
        var p1 = _sampler(state, phase, t + VelSampleEps);
        float invDt = 1f / VelSampleEps;

        var vel = new MotionPoseVelocity
        {
            RootVelocity = (p1.RootPosition - p0.RootPosition) * invDt,
            RootYawVelocity = CriticallyDampedSpring.WrapAnglePi(p1.RootYawRad - p0.RootYawRad) * invDt,
            SignVelocity = (p1.SignRaise01 - p0.SignRaise01) * invDt,
            WeaponVelocity = (p1.WeaponDrawn01 - p0.WeaponDrawn01) * invDt
        };
        for (int i = 0; i < MotionPose.BoneCount; i++)
        {
            var dq = CriticallyDampedSpring.NormalizeSafe(
                CriticallyDampedSpring.NormalizeSafe(p1.Joints[i]) *
                Quaternion.Conjugate(CriticallyDampedSpring.NormalizeSafe(p0.Joints[i])));
            vel.JointAngularVelocities[i] = CriticallyDampedSpring.ToRotationVector(dq) * invDt;
        }
        return (p0, vel);
    }

    private static float SmoothStep(float u)
    {
        float c = Math.Clamp(u, 0f, 1f);
        return c * c * (3f - 2f * c);
    }

    /// <summary>
    /// Smooth deterministic procedural reference poses for the 8 core motions (used before
    /// external CC0/authored <c>.vrma</c> clips are bound, and for pure-logic continuity verification).
    /// Bone indices follow <see cref="MotionPose.TrackedBones"/>.
    /// </summary>
    public static MotionPose EvaluateProceduralReferencePose(BasicMotionState state, HoldSignPhase signPhase, float t)
    {
        var pose = new MotionPose();
        float breath = MathF.Sin(t * MathF.PI * 2f / 2.4f);

        // Subtle Layer-2 breathing (suppressed during DrawBlade per 02 §3).
        float breathScale = state == BasicMotionState.DrawBlade ? 0.15f : 1.0f;
        pose.SetJointEulerDeg(1, breath * 1.5f * breathScale, 0f, 0f); // Spine
        pose.SetJointEulerDeg(2, breath * 2.0f * breathScale, 0f, 0f); // Chest
        pose.SetJointEulerDeg(4, -breath * 1.2f * breathScale, 0f, 0f); // Head

        switch (state)
        {
            case BasicMotionState.Idle:
                pose.RootPosition = new Vector3(0f, breath * 0.006f, 0f);
                pose.SetJointEulerDeg(5, 4f, 0f, -68f);  // LeftUpperArm
                pose.SetJointEulerDeg(8, 4f, 0f, 68f);   // RightUpperArm
                break;

            case BasicMotionState.SitDown:
            {
                float u = SmoothStep(t / BasicMotionCatalog.Get(BasicMotionState.SitDown).DurationSec);
                pose.RootPosition = new Vector3(0f, -0.34f * u + breath * 0.004f, -0.06f * u);
                pose.SetJointEulerDeg(1, 6f * u, 0f, 0f);
                pose.SetJointEulerDeg(11, -88f * u, 0f, 0f); // LeftUpperLeg
                pose.SetJointEulerDeg(12, 86f * u, 0f, 0f);  // LeftLowerLeg
                pose.SetJointEulerDeg(13, -88f * u, 0f, 0f); // RightUpperLeg
                pose.SetJointEulerDeg(14, 86f * u, 0f, 0f);  // RightLowerLeg
                pose.SetJointEulerDeg(5, 4f + 14f * u, 0f, -68f + 8f * u);
                pose.SetJointEulerDeg(8, 4f + 14f * u, 0f, 68f - 8f * u);
                pose.SeatContact01 = u;
                pose.FootContactL01 = 1f - 0.7f * u;
                pose.FootContactR01 = 1f - 0.7f * u;
                break;
            }

            case BasicMotionState.StandUp:
            {
                float u = 1f - SmoothStep(t / BasicMotionCatalog.Get(BasicMotionState.StandUp).DurationSec);
                float lean = MathF.Sin(SmoothStep(t / BasicMotionCatalog.Get(BasicMotionState.StandUp).DurationSec) * MathF.PI) * 14f;
                pose.RootPosition = new Vector3(0f, -0.34f * u, -0.06f * u);
                pose.SetJointEulerDeg(1, 6f * u + lean, 0f, 0f);
                pose.SetJointEulerDeg(11, -88f * u, 0f, 0f);
                pose.SetJointEulerDeg(12, 86f * u, 0f, 0f);
                pose.SetJointEulerDeg(13, -88f * u, 0f, 0f);
                pose.SetJointEulerDeg(14, 86f * u, 0f, 0f);
                pose.SetJointEulerDeg(5, 4f + 14f * u, 0f, -68f + 8f * u);
                pose.SetJointEulerDeg(8, 4f + 14f * u, 0f, 68f - 8f * u);
                pose.SeatContact01 = u;
                pose.FootContactL01 = 1f - 0.5f * u;
                pose.FootContactR01 = 1f - 0.5f * u;
                break;
            }

            case BasicMotionState.WalkStop:
            {
                float dur = BasicMotionCatalog.Get(BasicMotionState.WalkStop).DurationSec;
                float u = Math.Clamp(t / dur, 0f, 1f);
                float env = 1f - SmoothStep((u - 0.65f) / 0.35f);
                float stride = MathF.Sin(u * MathF.PI * 4f) * env;
                pose.RootPosition = new Vector3(0f, MathF.Abs(stride) * 0.025f, 0.35f * SmoothStep(u));
                pose.SetJointEulerDeg(11, 24f * stride, 0f, 0f);
                pose.SetJointEulerDeg(13, -24f * stride, 0f, 0f);
                pose.SetJointEulerDeg(5, -18f * stride, 0f, -66f);
                pose.SetJointEulerDeg(8, 18f * stride, 0f, 66f);
                pose.FootContactL01 = stride <= 0f ? 1f : 0f;
                pose.FootContactR01 = stride >= 0f ? 1f : 0f;
                break;
            }

            case BasicMotionState.TurnAround:
            {
                float u = SmoothStep(t / BasicMotionCatalog.Get(BasicMotionState.TurnAround).DurationSec);
                pose.RootYawRad = CriticallyDampedSpring.WrapAnglePi(u * MathF.PI);
                pose.SetJointEulerDeg(1, 0f, MathF.Sin(u * MathF.PI) * 18f, 0f);
                pose.SetJointEulerDeg(5, 0f, 0f, -62f);
                pose.SetJointEulerDeg(8, 0f, 0f, 62f);
                break;
            }

            case BasicMotionState.HoldSign:
            {
                float raise = signPhase switch
                {
                    HoldSignPhase.Raising => SmoothStep(t / HoldSignRaiseSec),
                    HoldSignPhase.Holding => 1f,
                    HoldSignPhase.Lowering => 1f - SmoothStep(t / HoldSignLowerSec),
                    _ => 0f
                };
                pose.SignRaise01 = raise;
                pose.RootPosition = new Vector3(0f, 0.01f * raise + breath * 0.004f, 0f);
                pose.SetJointEulerDeg(4, -5f * raise, 0f, 2f * raise);
                pose.SetJointEulerDeg(5, 4f - 16f * raise, 15f * raise, -68f + 106f * raise);
                pose.SetJointEulerDeg(6, -15f * raise, 0f, 22f * raise);
                pose.SetJointEulerDeg(8, 4f - 16f * raise, -15f * raise, 68f - 106f * raise);
                pose.SetJointEulerDeg(9, -15f * raise, 0f, -22f * raise);
                break;
            }

            case BasicMotionState.WaveHand:
            {
                float dur = BasicMotionCatalog.Get(BasicMotionState.WaveHand).DurationSec;
                float u = Math.Clamp(t / dur, 0f, 1f);
                float lift = SmoothStep(u / 0.25f) * (1f - SmoothStep((u - 0.75f) / 0.25f));
                float wag = MathF.Sin(u * MathF.PI * 8f) * lift;
                pose.SetJointEulerDeg(5, 4f, 0f, -68f);
                pose.SetJointEulerDeg(8, -18f * lift, 0f, 68f - 120f * lift + wag * 14f);
                pose.SetJointEulerDeg(9, -35f * lift, 0f, -28f * lift - wag * 22f);
                break;
            }

            case BasicMotionState.DrawBlade:
            {
                float dur = BasicMotionCatalog.Get(BasicMotionState.DrawBlade).DurationSec;
                float u = Math.Clamp(t / dur, 0f, 1f);
                float draw = SmoothStep((u - 0.15f) / 0.45f);
                pose.WeaponDrawn01 = draw;
                pose.RootPosition = new Vector3(0f, -0.06f * MathF.Sin(u * MathF.PI), 0.04f * draw);
                pose.SetJointEulerDeg(1, 10f * draw, -28f * (1f - draw) + 18f * draw, 0f);
                pose.SetJointEulerDeg(8, -42f * draw, -32f * (1f - draw) + 45f * draw, 68f - 95f * draw);
                pose.SetJointEulerDeg(9, -24f * draw, 0f, -18f * draw);
                pose.SetJointEulerDeg(5, 16f * draw, 22f * draw, -56f);
                break;
            }
        }

        return pose;
    }
}
