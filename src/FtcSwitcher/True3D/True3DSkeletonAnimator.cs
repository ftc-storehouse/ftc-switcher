using System.Numerics;

namespace FtcSwitcher.True3D;

internal enum SummonWeaponKind
{
    None = 0,
    Katana = 1,       // 日轮刀 / 阎魔 / 斩月 / 魔刀千刃
    TwinKatanas = 2,  // 双刀流 / 立体机动双刃
    GreatSword = 3,   // 巨剑 / 铁碎牙 / 斩月大刀
    FireSpear = 4,    // 哪吒火尖枪 / 冰枪
    ArcaneStaff = 5,  // 芙莉莲 / 菲伦魔法杖
    EnergyOrb = 6,    // 螺旋丸 / 虚式茈 / 龟派气功光球
    RailgunCoin = 7,  // 超电磁炮硬币 / 怪盗扑克牌
    WoodenSword = 8   // 洞爷湖木刀 / 宝儿姐铁锹
}

internal readonly record struct SkillCameraMod(
    float YawOffsetDeg,
    float PitchOffsetDeg,
    float ZoomMul,
    float TargetYOffset,
    float AuraIntensity,
    Vector3 AuraColorLinear,
    float TimeScale,
    SummonWeaponKind ActiveWeapon,
    Vector3 WeaponColorLinear,
    bool IsImpactPeak,
    float BladeTrailActive);

internal sealed class GhostPoseSnapshot
{
    public readonly Matrix4x4[] TransposedBones = new Matrix4x4[VrmSkeletonData.MaxGpuBones];
    public Matrix4x4 WorldOffset = Matrix4x4.Identity;
    public Vector3 TintLinear = new(0.25f, 0.78f, 1.0f);
    public float Alpha;
}

/// <summary>
/// Real-time VRM Humanoid skeletal animation engine:
/// - Layered Upper/Lower Body Blending with smooth SLERP CrossFade
/// - Native playback of built-in clips AND user-imported .vrma / .vmd / .bvh mocap files
/// - Cursor LookAt IK (Neck + Head)
/// - Real Verlet VRM SpringBone physics (hair, twin-tails, skirts, ribbons)
/// - Multi-segment drag dangle pendulum inertia &amp; landing cushion
/// - 3-Hit Melee Combo state machine + Skill Dynamic Camera + 0.12s Bullet-Time + Zero-VRAM Ghost/Clone snapshots!
/// </summary>
internal sealed partial class True3DSkeletonAnimator
{
    private VrmSkeletonData? _skel;
    private Matrix4x4[] _worldMats = Array.Empty<Matrix4x4>();
    private Quaternion[] _localRots = Array.Empty<Quaternion>();
    private Vector3[] _localPos = Array.Empty<Vector3>();

    // GPU upload buffer (128 transposed delta matrices: InvRestWorldStage * AnimWorldStage)
    public readonly Matrix4x4[] GpuBoneMatricesTransposed = new Matrix4x4[VrmSkeletonData.MaxGpuBones];
    private readonly Matrix4x4[] _boneDeltaRaw = new Matrix4x4[VrmSkeletonData.MaxGpuBones];

    // SpringBone per-chain frame-rate-independent damped spring state
    private Vector3[][] _springCurTip = Array.Empty<Vector3[]>();
    private Vector3[][] _springTipVel = Array.Empty<Vector3[]>();
    private Vector3[][] _springPrevHead = Array.Empty<Vector3[]>();
    private float[][] _springSegLen = Array.Empty<float[]>();
    private Vector3[][] _springRestDirLocal = Array.Empty<Vector3[]>();
    private bool _springInitialized;

    // Animation layers (Base looping + PrevBase fade + Action overlay)
    private HumanoidMotionClip _baseClip = VrmaVmdMotionLoader.GetBuiltinOrDefault("idle_breath");
    private HumanoidMotionClip? _prevBaseClip;
    private float _baseTimeSec;
    private float _prevBaseTimeSec;
    private float _baseFadeT = 1f;
    private float _baseFadeDur = 0.28f;

    private HumanoidMotionClip? _overlayClip;
    private float _overlayTimeSec;
    private float _overlayBlend;
    private bool _overlayUpperOnly;
    private float _overlaySpeedMul = 1f;

    // Interactive LookAt IK & Drag Pendulum Inertia (critically damped, zero skirt spasm)
    private float _lookX, _lookY, _targetLookX, _targetLookY;
    private float _dragSwingX, _dragSwingVelX, _dragTargetX;
    private float _dragSwingZ, _dragSwingVelZ, _dragTargetZ;
    private float _dragAirborne;
    private bool _isWindowDragging;
    private float _musicBeatEnergy;
    private float _typingEnergy;

    // 3-Hit Combo + Skill Performance + Bullet-Time + Zero-VRAM Afterimages/Clones
    private int _comboStep;
    private float _comboWindowTimer;
    private bool _skillActive;
    private float _skillElapsed;
    private float _skillDuration;
    private float _skillImpactTime = 0.55f;
    private bool _skillBulletTime;
    private SummonWeaponKind _skillWeapon = SummonWeaponKind.None;
    private Vector3 _skillAuraColor = new(0.22f, 0.75f, 1.0f);
    private Vector3 _skillWeaponColor = new(0.22f, 0.75f, 1.0f);
    private int _skillGhostMode; // 0=none, 1=dash afterimage trail, 2=twin shadow clones
    private float _ghostSampleAccum;
    private readonly GhostPoseSnapshot[] _ghostRing = new GhostPoseSnapshot[6];
    private int _ghostCursor;

    // Cached world-space anchors updated every frame
    public Matrix4x4 UpperChestDelta { get; private set; } = Matrix4x4.Identity;
    public Matrix4x4 RightHandWorld { get; private set; } = Matrix4x4.CreateTranslation(0.25f, -0.05f, 0.08f);
    public Matrix4x4 LeftHandWorld { get; private set; } = Matrix4x4.CreateTranslation(-0.25f, -0.05f, 0.08f);
    public Vector3 RightWeaponTipWorld { get; private set; } = new(0.25f, 0.35f, 0.15f);
    public Vector3 FootContactWorld { get; private set; } = new(0f, -1.15f, 0f);
    public Vector3 SeatContactWorld { get; private set; } = new(0f, -0.58f, 0.08f);
    public float ActiveSmileDelta { get; private set; }
    public bool HasActiveMotion => _skel is not null && (_overlayClip is not null || _skillActive || _baseClip.Id != "idle_breath" || _dragAirborne > 0.02f || MathF.Abs(_dragSwingX) > 0.004f || MathF.Abs(_dragSwingZ) > 0.004f || MathF.Abs(_lookX) > 0.01f || MathF.Abs(_lookY) > 0.01f || _musicBeatEnergy > 0.04f);
    public bool NeedsHighRefresh => _skel is not null && (_overlayClip is not null || _skillActive || _isWindowDragging || _dragAirborne > 0.02f || MathF.Abs(_dragSwingX) > 0.008f || MathF.Abs(_dragSwingZ) > 0.008f || _musicBeatEnergy > 0.04f);
    public string CurrentBaseClipId => _baseClip.Id;
    public string? CurrentOverlayClipId => _overlayClip?.Id;
    public int ComboStep => _comboStep;
    public IReadOnlyList<GhostPoseSnapshot> GhostSnapshots => _ghostRing;

    public True3DSkeletonAnimator()
    {
        for (int i = 0; i < VrmSkeletonData.MaxGpuBones; i++)
        {
            _boneDeltaRaw[i] = Matrix4x4.Identity;
            GpuBoneMatricesTransposed[i] = Matrix4x4.Identity;
        }
        for (int i = 0; i < _ghostRing.Length; i++)
            _ghostRing[i] = new GhostPoseSnapshot();
    }

    public void BindSkeleton(VrmSkeletonData? skeleton)
    {
        if (ReferenceEquals(_skel, skeleton)) return;
        _skel = skeleton;
        _springInitialized = false;
        ClearGhosts();

        for (int i = 0; i < VrmSkeletonData.MaxGpuBones; i++)
        {
            _boneDeltaRaw[i] = Matrix4x4.Identity;
            GpuBoneMatricesTransposed[i] = Matrix4x4.Identity;
        }

        if (skeleton is null)
        {
            _worldMats = Array.Empty<Matrix4x4>();
            _localRots = Array.Empty<Quaternion>();
            _localPos = Array.Empty<Vector3>();
            return;
        }

        _worldMats = new Matrix4x4[skeleton.NodeCount];
        _localRots = new Quaternion[skeleton.NodeCount];
        _localPos = new Vector3[skeleton.NodeCount];

        int chCount = skeleton.SpringChains.Length;
        _springCurTip = new Vector3[chCount][];
        _springTipVel = new Vector3[chCount][];
        _springPrevHead = new Vector3[chCount][];
        _springSegLen = new float[chCount][];
        _springRestDirLocal = new Vector3[chCount][];
        for (int c = 0; c < chCount; c++)
        {
            int n = skeleton.SpringChains[c].NodeIndices.Length;
            _springCurTip[c] = new Vector3[n];
            _springTipVel[c] = new Vector3[n];
            _springPrevHead[c] = new Vector3[n];
            _springSegLen[c] = new float[n];
            _springRestDirLocal[c] = new Vector3[n];
        }
        for (int b=0; b<_bindAxes.Length; ++b)
        {
            var n = skeleton.GetBoneNode((HumanoidBoneId)b);
            _bindAxes[b] = n >= 0 && Matrix4x4.Decompose(skeleton.RestWorldStage[n],out _,out var r,out _)
                ? Quaternion.Normalize(r) : Quaternion.Identity;
        }
        EvaluateFrame(0.016f, 0f, 0f, false);
    }

    public void SetBaseClip(HumanoidMotionClip clip, float fadeDuration = 0.28f)
    {
        if (ReferenceEquals(_baseClip, clip) && _baseFadeT >= 0.99f) return;
        _prevBaseClip = _baseClip;
        _prevBaseTimeSec = _baseTimeSec;
        _baseClip = clip;
        _baseTimeSec = 0f;
        _baseFadeDur = Math.Clamp(fadeDuration, 0.05f, 0.8f);
        _baseFadeT = 0f;
    }

    public void PlayOneShotAction(HumanoidMotionClip clip, bool allowUpperMask = true, float speedMul = 1f)
    {
        _overlayClip = clip;
        _overlayTimeSec = 0f;
        _overlayUpperOnly = allowUpperMask && clip.UpperBodyMaskAllowed && (_baseClip.Id is "sit_edge" or "peek_side");
        _overlaySpeedMul = Math.Clamp(speedMul, 0.4f, 2.5f);
    }

    public int TriggerNextComboHit(SummonWeaponKind weapon, Vector3 auraColorLin)
    {
        _comboStep = _comboWindowTimer > 0f ? (_comboStep % 3) + 1 : 1;
        _comboWindowTimer = 1.45f;
        string clipId = _comboStep switch
        {
            1 => "combo_slash_1",
            2 => "combo_slash_2",
            _ => "combo_slash_3"
        };
        var clip = VrmaVmdMotionLoader.GetBuiltinOrDefault(clipId);
        TriggerSkillPerformance(clip, weapon, auraColorLin, auraColorLin,
            impactNormTime: _comboStep == 3 ? 0.48f : 0.40f,
            enableBulletTime: _comboStep == 3,
            ghostMode: _comboStep >= 2 ? 1 : 0);
        return _comboStep;
    }

    public void TriggerSkillPerformance(
        HumanoidMotionClip clip,
        SummonWeaponKind weapon,
        Vector3 auraColorLinear,
        Vector3 weaponColorLinear,
        float impactNormTime = 0.38f,
        bool enableBulletTime = true,
        int ghostMode = 1)
    {
        _overlayClip = clip;
        _overlayTimeSec = 0f;
        _overlayUpperOnly = false;
        _overlaySpeedMul = 1f;
        _skillActive = true;
        _skillElapsed = 0f;
        _skillDuration = MathF.Max(0.65f, clip.DurationSec);
        _skillImpactTime = _skillDuration * Math.Clamp(impactNormTime, 0.15f, 0.72f);
        _skillBulletTime = enableBulletTime;
        _skillWeapon = weapon;
        _skillAuraColor = auraColorLinear;
        _skillWeaponColor = weaponColorLinear;
        _skillGhostMode = ghostMode;
        _ghostSampleAccum = 0f;
        ClearGhosts();
    }

    public void CancelSkillAndActions()
    {
        _skillActive = false;
        _overlayClip = null;
        _skillWeapon = SummonWeaponKind.None;
        _skillGhostMode = 0;
        ClearGhosts();
    }

    public void SetLookAtTarget(float normX, float normY)
    {
        _targetLookX = Math.Clamp(normX, -1f, 1f);
        _targetLookY = Math.Clamp(normY, -1f, 1f);
    }

    public void ApplyDragImpulse(float velPxPerSecX, float velPxPerSecY, bool isDraggingWindow)
    {
        _isWindowDragging = isDraggingWindow;
        if (isDraggingWindow)
        {
            _dragAirborne = 1f;
            // Low-pass filtered gentle target lean (never accumulates unboundedly across WM_MOUSEMOVE bursts!)
            float tx = Math.Clamp(-velPxPerSecX * 0.00014f, -0.18f, 0.18f);
            float tz = Math.Clamp(velPxPerSecY * 0.00011f, -0.14f, 0.14f);
            _dragTargetX = _dragTargetX * 0.65f + tx * 0.35f;
            _dragTargetZ = _dragTargetZ * 0.65f + tz * 0.35f;
        }
        else
        {
            _dragTargetX = 0f;
            _dragTargetZ = 0f;
        }
    }

    public void SetAudioAndTypingPulse(float musicBeat01, float typingEnergy01)
    {
        _musicBeatEnergy = Math.Clamp(musicBeat01, 0f, 1f);
        _typingEnergy = Math.Clamp(typingEnergy01, 0f, 1f);
    }

    public SkillCameraMod EvaluateFrame(float rawDt, float orbitSwayX, float orbitSwayZ, bool springPhysicsEnabled = true)
    {
        float dt = Math.Clamp(rawDt, 0.001f, 0.05f);

        if (_comboWindowTimer > 0f)
        {
            _comboWindowTimer = MathF.Max(0f, _comboWindowTimer - dt);
            if (_comboWindowTimer <= 0f) _comboStep = 0;
        }

        // 1. Evaluate Skill Dynamic Camera + 0.12s Bullet-Time Slow-Mo curve!
        float timeScale = 1f;
        float camYawOff = 0f, camPitchOff = 0f, camZoomMul = 1f, camTargetYOff = 0f;
        float auraIntensity = _typingEnergy * 0.45f + _musicBeatEnergy * 0.32f;
        Vector3 auraCol = _skillAuraColor;
        bool isImpactPeak = false;
        float bladeTrail = 0f;

        if (_skillActive)
        {
            _skillElapsed += dt;
            float u = _skillElapsed / MathF.Max(0.01f, _skillDuration);
            float distToImpact = _skillElapsed - _skillImpactTime;

            // 0.12s Bullet-Time Slow-Mo window right at the strike impact frame!
            if (_skillBulletTime && distToImpact >= -0.02f && distToImpact <= 0.14f)
            {
                timeScale = 0.18f;
                isImpactPeak = distToImpact >= -0.01f && distToImpact <= 0.07f;
            }
            else if (MathF.Abs(distToImpact) <= 0.045f)
            {
                isImpactPeak = true;
            }

            // Dramatic anime camera choreography:
            // Anticipation (0..impact): smooth zoom-in close-up on hero pose/eyes
            // Strike & Follow-through (impact..end): snappy zoom-out + 14° Dutch tilt sweep + smooth recover!
            if (_skillElapsed < _skillImpactTime)
            {
                float a = Math.Clamp(_skillElapsed / MathF.Max(0.05f, _skillImpactTime), 0f, 1f);
                float ease = a * a * (3f - 2f * a);
                camZoomMul = 1f + 0.16f * ease;
                camYawOff = -10f * ease;
                camPitchOff = -4f * ease;
                camTargetYOff = 0.05f * ease;
                auraIntensity = MathF.Max(auraIntensity, 0.55f + 0.65f * ease);
            }
            else
            {
                float r = Math.Clamp((_skillElapsed - _skillImpactTime) / MathF.Max(0.15f, _skillDuration - _skillImpactTime), 0f, 1f);
                float burst = MathF.Exp(-r * 3.8f);
                camZoomMul = 1f - 0.10f * burst;
                camYawOff = 15f * burst;
                camPitchOff = 5f * burst;
                auraIntensity = MathF.Max(auraIntensity, 0.25f + 1.15f * burst);
                bool isBladed = _skillWeapon is SummonWeaponKind.Katana or SummonWeaponKind.TwinKatanas
                    or SummonWeaponKind.GreatSword or SummonWeaponKind.WoodenSword or SummonWeaponKind.FireSpear;
                bladeTrail = isBladed && r < 0.55f ? (1f - r / 0.55f) : 0f;
            }

            if (u >= 1f)
            {
                _skillActive = false;
                _skillWeapon = SummonWeaponKind.None;
                _skillGhostMode = 0;
            }
        }

        float simDt = dt * timeScale;

        // 2. Advance Base & Overlay motion clocks
        float musicSpeed = _baseClip.Id == "dance_groove" ? (1f + _musicBeatEnergy * 0.55f) : 1f;
        _baseTimeSec += simDt * musicSpeed;
        if (_baseClip.Loop && _baseClip.DurationSec > 1e-4f)
            _baseTimeSec %= _baseClip.DurationSec;

        if (_baseFadeT < 1f)
        {
            _prevBaseTimeSec += simDt;
            _baseFadeT = Math.Min(1f, _baseFadeT + dt / _baseFadeDur);
            if (_baseFadeT >= 1f) _prevBaseClip = null;
        }

        ActiveSmileDelta = _baseClip.SuggestedSmileDelta;
        if (_overlayClip is not null)
        {
            _overlayTimeSec += simDt * _overlaySpeedMul;
            float fadeIn = Math.Clamp(_overlayTimeSec / 0.12f, 0f, 1f);
            float rem = _overlayClip.DurationSec - _overlayTimeSec;
            float fadeOut = _overlayClip.Loop ? 1f : Math.Clamp(rem / 0.18f, 0f, 1f);
            _overlayBlend = MathF.Min(fadeIn, fadeOut);
            ActiveSmileDelta = _overlayClip.SuggestedSmileDelta * _overlayBlend + ActiveSmileDelta * (1f - _overlayBlend);

            if (!_overlayClip.Loop && _overlayTimeSec >= _overlayClip.DurationSec)
            {
                _overlayClip = null;
                _overlayBlend = 0f;
            }
        }
        else
        {
            _overlayBlend = 0f;
        }

        UpdateDirection();
        // 3. Smooth LookAt IK & Drag Pendulum spring
        float lk = 1f - MathF.Exp(-10f * dt);
        _lookX += (_targetLookX - _lookX) * lk;
        _lookY += (_targetLookY - _lookY) * lk;

        // Critically-damped harmonic spring for gentle drag lean (zeta ~ 1.12 -> zero bounce/oscillation)
        if (!_isWindowDragging)
        {
            _dragTargetX = 0f;
            _dragTargetZ = 0f;
        }
        else
        {
            float targetDecay = MathF.Exp(-6.5f * dt);
            _dragTargetX *= targetDecay;
            _dragTargetZ *= targetDecay;
        }
        const float springK = 42f, dampC = 14.5f;
        _dragSwingVelX += (springK * (_dragTargetX - _dragSwingX) - dampC * _dragSwingVelX) * dt;
        _dragSwingX = Math.Clamp(_dragSwingX + _dragSwingVelX * dt, -0.22f, 0.22f);
        _dragSwingVelZ += (springK * (_dragTargetZ - _dragSwingZ) - dampC * _dragSwingVelZ) * dt;
        _dragSwingZ = Math.Clamp(_dragSwingZ + _dragSwingVelZ * dt, -0.18f, 0.18f);
        _dragAirborne = _isWindowDragging ? MathF.Min(1f, _dragAirborne + dt * 8f) : MathF.Max(0f, _dragAirborne - dt * 5.5f);

        // 4. Evaluate full VRM Skeleton Hierarchy -> Delta-from-Rest-A-Pose BoneCB[128]
        if (_skel is not null)
        {
            EvaluateSkeletonMatrices(simDt, orbitSwayX, orbitSwayZ, springPhysicsEnabled);
            UpdateGhostTrailAndClones(dt, auraCol);
        }
        else
        {
            FadeOutGhosts(dt);
        }

        return new SkillCameraMod(
            camYawOff, camPitchOff, camZoomMul, camTargetYOff,
            Math.Clamp(auraIntensity, 0f, 1.5f), auraCol, timeScale,
            _skillActive ? _skillWeapon : SummonWeaponKind.None,
            _skillWeaponColor, isImpactPeak, bladeTrail);
    }

    private void EvaluateSkeletonMatrices(float dt, float orbitSwayX, float orbitSwayZ, bool springPhysicsEnabled)
    {
        var sk = _skel!;
        int nCount = sk.NodeCount;

        // Copy bind/rest transforms
        Array.Copy(sk.BindLocalT, _localPos, nCount);
        Array.Copy(sk.RestLocalR, _localRots, nCount);

        // Compute per-HumanoidBone blended delta rotation & hips translation
        for (int b = 0; b < (int)HumanoidBoneId.Count; b++)
        {
            int nodeIdx = sk.HumanoidNodes[b];
            if (nodeIdx < 0 || nodeIdx >= nCount) continue;
            var boneId = (HumanoidBoneId)b;

            var (bRot, bPos) = SampleClipBone(_baseClip, boneId, _baseTimeSec, sk);
            if (_prevBaseClip is not null && _baseFadeT < 1f)
            {
                var (pRot, pPos) = SampleClipBone(_prevBaseClip, boneId, _prevBaseTimeSec, sk);
                bRot = Quaternion.Slerp(pRot, bRot, _baseFadeT);
                bPos = Vector3.Lerp(pPos, bPos, _baseFadeT);
            }

            if (_overlayClip is not null && _overlayBlend > 0.005f)
            {
                bool affected = !_overlayUpperOnly || IsUpperBodyBone(boneId);
                if (affected && _overlayClip.Tracks[b] is not null)
                {
                    var (oRot, oPos) = SampleClipBone(_overlayClip, boneId, _overlayTimeSec, sk);
                    bRot = Quaternion.Slerp(bRot, oRot, _overlayBlend);
                    if (boneId == HumanoidBoneId.Hips)
                        bPos = Vector3.Lerp(bPos, oPos, _overlayBlend);
                }
            }

            // Apply Cursor LookAt IK on Neck (35%) & Head (65%) + Music subtle head nod!
            if (boneId == HumanoidBoneId.Neck)
            {
                float yaw = _lookX * 0.20f * (sk.IsVrm0 ? -1f : 1f);
                float pitch = _lookY * 0.12f + _musicBeatEnergy * 0.06f;
                bRot = Quaternion.Normalize(bRot * Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f));
            }
            else if (boneId == HumanoidBoneId.Head)
            {
                float yaw = _lookX * 0.36f * (sk.IsVrm0 ? -1f : 1f);
                float pitch = _lookY * 0.22f + _musicBeatEnergy * 0.09f;
                float roll = -_lookX * 0.08f;
                bRot = Quaternion.Normalize(bRot * Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll));
            }
            else if (boneId == HumanoidBoneId.Hips && (MathF.Abs(_dragSwingX) > 0.003f || MathF.Abs(_dragSwingZ) > 0.003f))
            {
                // Gentle critically-damped lean while moving the character (keeps skirt completely stable)
                bRot = Quaternion.Normalize(bRot * Quaternion.CreateFromYawPitchRoll(0f, _dragSwingZ * 0.16f, _dragSwingX * 0.22f));
            }
            else if ((boneId == HumanoidBoneId.LeftUpperLeg || boneId == HumanoidBoneId.RightUpperLeg) && _dragAirborne > 0.05f && _baseClip.Id != "sit_edge")
            {
                // Subtle follow-through sway without kicking legs backward through the skirt
                float legSwing = _dragSwingX * 0.10f;
                bRot = Quaternion.Normalize(bRot * Quaternion.CreateFromYawPitchRoll(0f, _dragSwingZ * 0.08f, legSwing));
            }
            else if ((boneId == HumanoidBoneId.LeftUpperArm || boneId == HumanoidBoneId.RightUpperArm) && _dragAirborne > 0.05f)
            {
                float sign = boneId == HumanoidBoneId.LeftUpperArm ? -1f : 1f;
                bRot = Quaternion.Normalize(bRot * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sign * 0.10f * _dragAirborne));
            }

            // Apply local rotation onto RestLocalR
            _localRots[nodeIdx] = Quaternion.Normalize(sk.RestLocalR[nodeIdx] * bRot);
            if (boneId == HumanoidBoneId.Hips && bPos.LengthSquared() > 1e-8f)
            {
                // Convert stage-meter delta into glTF node local units
                float invNorm = sk.NormScale > 1e-4f ? (1f / sk.NormScale) : 1f;
                _localPos[nodeIdx] += new Vector3(sk.IsVrm0 ? -bPos.X : bPos.X, bPos.Y, sk.IsVrm0 ? -bPos.Z : bPos.Z) * invNorm;
            }
        }

        // Compute forward kinematics in topological order (zero recursion!)
        var topo = sk.TopologicalOrder;
        for (int i = 0; i < topo.Length; i++)
        {
            int idx = topo[i];
            Matrix4x4 loc = sk.LocalMatOverride[idx]
                ?? (Matrix4x4.CreateScale(sk.BindLocalS[idx])
                  * Matrix4x4.CreateFromQuaternion(_localRots[idx])
                  * Matrix4x4.CreateTranslation(_localPos[idx]));
            int p = sk.ParentIndices[idx];
            _worldMats[idx] = p >= 0 ? loc * _worldMats[p] : loc;
        }

        PlantLeg(sk,HumanoidBoneId.LeftUpperLeg,_plant.L);
        PlantLeg(sk,HumanoidBoneId.RightUpperLeg,_plant.R);

        // Step real VRM SpringBone Verlet physics chains (hair locks, twin-tails, skirts, ribbons!)
        if (springPhysicsEnabled && sk.SpringChains.Length > 0)
            StepSpringBones(sk, dt, orbitSwayX, orbitSwayZ);

        // Compute GPU Palette Delta Matrices: M_delta[s] = InvRestWorldStage[s] * (AnimWorld[node] * StageTransform)
        var stageX = sk.StageTransform;
        for (int s = 0; s < sk.PaletteCount; s++)
        {
            int nIdx = sk.PaletteToNode[s];
            var animStage = _worldMats[nIdx] * stageX;
            var delta = sk.InvRestWorldStage[s] * animStage;
            _boneDeltaRaw[s] = delta;
            GpuBoneMatricesTransposed[s] = Matrix4x4.Transpose(delta);
        }

        // Export real-time bone anchors for 3D Artifacts, Summoned Weapons, Blade Trails & Contact Shadows!
        int chestNode = sk.GetBoneNode(HumanoidBoneId.UpperChest);
        if (chestNode < 0) chestNode = sk.GetBoneNode(HumanoidBoneId.Chest);
        if (chestNode < 0) chestNode = sk.GetBoneNode(HumanoidBoneId.Spine);
        if (chestNode >= 0 && Matrix4x4.Invert(sk.RestWorldStage[chestNode], out var invChest))
            UpperChestDelta = invChest * (_worldMats[chestNode] * stageX);
        else
            UpperChestDelta = Matrix4x4.Identity;

        int rHand = sk.GetBoneNode(HumanoidBoneId.RightHand);
        if (rHand >= 0)
        {
            RightHandWorld = _worldMats[rHand] * stageX;
            // Weapon tip extends ~0.68 stage units along hand forward/up axis for 3D Ribbon Trail!
            var tipDir = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0.12f, 0.85f, 0.45f), RightHandWorld));
            RightWeaponTipWorld = RightHandWorld.Translation + tipDir * 0.68f;
        }

        int lHand = sk.GetBoneNode(HumanoidBoneId.LeftHand);
        if (lHand >= 0)
            LeftHandWorld = _worldMats[lHand] * stageX;

        int lFoot = sk.GetBoneNode(HumanoidBoneId.LeftFoot);
        int rFoot = sk.GetBoneNode(HumanoidBoneId.RightFoot);
        if (lFoot >= 0 && rFoot >= 0)
        {
            var pfL = (_worldMats[lFoot] * stageX).Translation;
            var pfR = (_worldMats[rFoot] * stageX).Translation;
            FootContactWorld = new Vector3((pfL.X + pfR.X) * 0.5f, MathF.Min(pfL.Y, pfR.Y) - 0.04f, (pfL.Z + pfR.Z) * 0.5f);
        }

        int lThighN = sk.GetBoneNode(HumanoidBoneId.LeftUpperLeg);
        int rThighN = sk.GetBoneNode(HumanoidBoneId.RightUpperLeg);
        int hipsN = sk.GetBoneNode(HumanoidBoneId.Hips);
        if (lThighN >= 0 && rThighN >= 0)
        {
            var ptL = (_worldMats[lThighN] * stageX).Translation;
            var ptR = (_worldMats[rThighN] * stageX).Translation;
            float thighPad = 0.085f * sk.NormScale;
            float seatY = (ptL.Y + ptR.Y) * 0.5f - thighPad;
            if (hipsN >= 0)
                seatY = MathF.Min(seatY, (_worldMats[hipsN] * stageX).Translation.Y - thighPad);
            SeatContactWorld = new Vector3((ptL.X + ptR.X) * 0.5f, seatY, (ptL.Z + ptR.Z) * 0.5f + 0.06f * sk.NormScale);
        }
        else if (hipsN >= 0)
        {
            var hp = (_worldMats[hipsN] * stageX).Translation;
            SeatContactWorld = new Vector3(hp.X, hp.Y - 0.09f * sk.NormScale, hp.Z + 0.05f * sk.NormScale);
        }
    }

    private void StepSpringBones(VrmSkeletonData sk, float dt, float orbitSwayX, float orbitSwayZ)
    {
        float signVrm = sk.IsVrm0 ? -1f : 1f;
        var baseWind = new Vector3(
            signVrm * (orbitSwayX * 0.35f + _dragSwingX * 0.40f) + MathF.Sin(_baseTimeSec * 2.1f) * 0.025f,
            0f,
            signVrm * (orbitSwayZ * 0.28f + _dragSwingZ * 0.30f) + MathF.Cos(_baseTimeSec * 1.7f) * 0.02f);

        // Fixed max substep <= 1/60s keeps spring integration unconditionally stable across 15Hz..360Hz and drag hitches
        int substeps = dt > 0.018f ? (dt > 0.036f ? 3 : 2) : 1;
        float h = dt / substeps;

        for (int c = 0; c < sk.SpringChains.Length; c++)
        {
            var chain = sk.SpringChains[c];
            var nodes = chain.NodeIndices;
            if (nodes.Length < 2) continue;

            if (!_springInitialized)
            {
                for (int k = 0; k < nodes.Length - 1; k++)
                {
                    int cur = nodes[k], nxt = nodes[k + 1];
                    var p0 = _worldMats[cur].Translation;
                    var p1 = _worldMats[nxt].Translation;
                    float segLen = MathF.Max(0.01f, Vector3.Distance(p0, p1));
                    _springSegLen[c][k] = segLen;
                    _springPrevHead[c][k] = p0;
                    _springCurTip[c][k] = p1;
                    _springTipVel[c][k] = Vector3.Zero;
                    if (Matrix4x4.Invert(_worldMats[cur], out var invW))
                    {
                        var ld = Vector3.TransformNormal(p1 - p0, invW);
                        _springRestDirLocal[c][k] = ld.LengthSquared() > 1e-6f ? Vector3.Normalize(ld) : -Vector3.UnitY;
                    }
                    else
                    {
                        _springRestDirLocal[c][k] = -Vector3.UnitY;
                    }
                }
                continue;
            }

            // Skirt & Bust are critically/over-damped with high root carry so moving/dragging NEVER causes twitching or flipping!
            float carryRatio = chain.IsBust ? 0.96f : (chain.IsSkirt ? 0.93f : 0.65f);
            float windScale = chain.IsBust ? 0.02f : (chain.IsSkirt ? 0.08f : 0.45f);
            float omega = chain.IsBust
                ? 18f + MathF.Sqrt(chain.Stiffness) * 6f
                : (chain.IsSkirt ? 15f + MathF.Sqrt(chain.Stiffness) * 6f : 8.5f + MathF.Sqrt(chain.Stiffness) * 7f);
            float dampRate = chain.IsBust
                ? 2.4f * omega
                : (chain.IsSkirt
                    ? 2.25f * omega
                    : (1.25f + Math.Clamp(chain.DragForce, 0.15f, 0.95f) * 0.85f) * omega);
            float dampMul = MathF.Exp(-dampRate * h);
            float omegaSq = omega * omega;
            Vector3 extAccel = (chain.GravityDir * (chain.GravityPower * (chain.IsSkirt ? 0.55f : 1.4f)) + baseWind * windScale);

            for (int k = 0; k < nodes.Length - 1; k++)
            {
                int cur = nodes[k];
                int nxt = nodes[k + 1];
                int pIdx = sk.ParentIndices[cur];
                Matrix4x4 parentWorld = pIdx >= 0 ? _worldMats[pIdx] : Matrix4x4.Identity;

                Matrix4x4 restLocal = Matrix4x4.CreateScale(sk.BindLocalS[cur])
                    * Matrix4x4.CreateFromQuaternion(_localRots[cur])
                    * Matrix4x4.CreateTranslation(_localPos[cur]);
                Matrix4x4 curBaseWorld = restLocal * parentWorld;
                Vector3 headPos = curBaseWorld.Translation;
                float segLen = _springSegLen[c][k];

                Vector3 restDirW = Vector3.TransformNormal(_springRestDirLocal[c][k], curBaseWorld);
                if (restDirW.LengthSquared() < 1e-6f) restDirW = -Vector3.UnitY;
                else restDirW = Vector3.Normalize(restDirW);

                Vector3 restTip = headPos + restDirW * segLen;
                Vector3 curTip = _springCurTip[c][k];
                Vector3 vel = _springTipVel[c][k];

                // Carry most of the root bone's translation so pose changes / window drags don't inject shock impulses
                Vector3 headDelta = headPos - _springPrevHead[c][k];
                _springPrevHead[c][k] = headPos;
                if (headDelta.LengthSquared() > 0.25f)
                {
                    // Large discontinuity (action reset / teleport): reset calmly to rest pose
                    curTip = restTip;
                    vel = Vector3.Zero;
                }
                else
                {
                    curTip += headDelta * carryRatio;
                }

                float maxSpeed = segLen * (chain.IsSkirt ? 4.5f : (chain.IsBust ? 3.5f : 9.0f));
                float maxSpeedSq = maxSpeed * maxSpeed;
                // Constant anti-inversion cone floor: generous for collider-driven skirts so thigh colliders
                // smoothly lift the front skirt over seated thighs without ever fighting or oscillating against minDot!
                float minDot = chain.IsBust ? 0.92f
                    : (chain.IsSkirt ? -0.35f : 0.42f);

                for (int sub = 0; sub < substeps; sub++)
                {
                    Vector3 disp = restTip - curTip;
                    vel += (disp * omegaSq + extAccel * segLen * 4.0f) * h;
                    vel *= dampMul;

                    float vSq = vel.LengthSquared();
                    if (vSq > maxSpeedSq) vel *= maxSpeed / MathF.Sqrt(vSq);

                    Vector3 nextTip = curTip + vel * h;

                    // 1. Resolve VRM 0.x / 1.0 colliderGroups in stage-scaled coordinates (keeps skirt draped cleanly over thighs!)
                    if (chain.ColliderGroupIndices.Length > 0 && sk.ColliderGroups.Length > 0)
                    {
                        for (int gi = 0; gi < chain.ColliderGroupIndices.Length; gi++)
                        {
                            int gIdx = chain.ColliderGroupIndices[gi];
                            if ((uint)gIdx >= (uint)sk.ColliderGroups.Length) continue;
                            var cols = sk.ColliderGroups[gIdx].Colliders;
                            for (int ci = 0; ci < cols.Length; ci++)
                            {
                                var col = cols[ci];
                                if ((uint)col.NodeIndex >= (uint)_worldMats.Length) continue;
                                var cMat = _worldMats[col.NodeIndex];
                                Vector3 cCenter = Vector3.Transform(col.Offset, cMat);
                                if (col.IsCapsule)
                                {
                                    Vector3 cTail = Vector3.Transform(col.TailOffset, cMat);
                                    Vector3 ab = cTail - cCenter;
                                    float abLenSq = ab.LengthSquared();
                                    if (abLenSq > 1e-8f)
                                    {
                                        float tCap = Math.Clamp(Vector3.Dot(nextTip - cCenter, ab) / abLenSq, 0f, 1f);
                                        cCenter += ab * tCap;
                                    }
                                }
                                Vector3 diff = nextTip - cCenter;
                                // _worldMats is in raw glTF meters (StageTransform is applied later), so col.Radius + HitRadius are 1:1 meters!
                                float minDist = col.Radius + chain.HitRadius;
                                float dSq = diff.LengthSquared();
                                if (dSq < minDist * minDist)
                                {
                                    Vector3 pushN = dSq > 1e-8f ? diff / MathF.Sqrt(dSq) : restDirW;
                                    nextTip = cCenter + pushN * minDist;
                                    float vn = Vector3.Dot(vel, pushN);
                                    if (vn < 0f) vel -= pushN * vn;
                                    vel *= 0.65f;
                                }
                            }
                        }
                    }

                    // 2. Length projection + constant anti-inversion cone clamp
                    Vector3 dir = nextTip - headPos;
                    float dLen = dir.Length();
                    dir = dLen > 1e-5f ? dir / dLen : restDirW;

                    float dot = Vector3.Dot(dir, restDirW);
                    if (dot < minDot)
                    {
                        Vector3 perp = dir - restDirW * dot;
                        float pLen = perp.Length();
                        if (pLen > 1e-5f)
                        {
                            Vector3 perpN = perp / pLen;
                            float sinMax = MathF.Sqrt(MathF.Max(0f, 1f - minDot * minDot));
                            dir = Vector3.Normalize(restDirW * minDot + perpN * sinMax);
                            float vp = Vector3.Dot(vel, perpN);
                            if (vp > 0f) vel -= perpN * vp;
                        }
                        else
                        {
                            dir = restDirW;
                        }
                        vel *= 0.55f;
                    }

                    // Remove radial velocity along bone axis so length constraint stays silent
                    vel -= dir * Vector3.Dot(vel, dir);
                    curTip = headPos + dir * segLen;
                }

                _springCurTip[c][k] = curTip;
                _springTipVel[c][k] = vel;

                Vector3 finalDir = curTip - headPos;
                float fLen = finalDir.Length();
                finalDir = fLen > 1e-5f ? finalDir / fLen : restDirW;

                // Rotate cur node from restDirW to simulated dir
                Quaternion deltaQ = FromToRotation(restDirW, finalDir);
                Matrix4x4 rotMat = Matrix4x4.CreateFromQuaternion(deltaQ);
                var moved = curBaseWorld;
                moved.Translation = Vector3.Zero;
                moved = moved * rotMat;
                moved.Translation = headPos;
                _worldMats[cur] = moved;

                // Propagate into child node immediately so multi-segment chains flow seamlessly
                Matrix4x4 childLoc = Matrix4x4.CreateScale(sk.BindLocalS[nxt])
                    * Matrix4x4.CreateFromQuaternion(_localRots[nxt])
                    * Matrix4x4.CreateTranslation(_localPos[nxt]);
                _worldMats[nxt] = childLoc * moved;
            }
        }
        _springInitialized = true;
    }

    private void UpdateGhostTrailAndClones(float dt, Vector3 auraColor)
    {
        if (_skillActive && _skillGhostMode == 2)
        {
            // Mode 2: Twin Shadow Clones flanking the hero (Naruto / Itachi / Zoro style!)
            float fade = Math.Clamp(MathF.Sin(Math.Clamp(_skillElapsed / MathF.Max(0.1f, _skillDuration), 0f, 1f) * MathF.PI) * 1.4f, 0f, 1f);
            for (int i = 0; i < 2; i++)
            {
                var g = _ghostRing[i];
                Array.Copy(GpuBoneMatricesTransposed, g.TransposedBones, _skel!.PaletteCount);
                float side = i == 0 ? -0.62f : 0.62f;
                g.WorldOffset = Matrix4x4.CreateRotationY(side * -0.25f) * Matrix4x4.CreateTranslation(side, 0.02f, -0.22f);
                g.TintLinear = auraColor;
                g.Alpha = 0.62f * fade;
            }
            for (int i = 2; i < _ghostRing.Length; i++) _ghostRing[i].Alpha = 0f;
            return;
        }

        // Mode 1: High-speed Dash Afterimage Trail (Zenitsu / Levi / Killua!)
        FadeOutGhosts(dt);
        if (_skillActive && _skillGhostMode == 1 && _skillElapsed >= _skillImpactTime * 0.45f)
        {
            _ghostSampleAccum += dt;
            if (_ghostSampleAccum >= 0.042f)
            {
                _ghostSampleAccum = 0f;
                var slot = _ghostRing[_ghostCursor];
                _ghostCursor = (_ghostCursor + 1) % _ghostRing.Length;
                Array.Copy(GpuBoneMatricesTransposed, slot.TransposedBones, _skel!.PaletteCount);
                float jitterX = ((_ghostCursor % 2 == 0 ? 1f : -1f) * 0.14f) * (1f + (_ghostCursor % 3) * 0.35f);
                float jitterZ = -0.10f - (_ghostCursor % 3) * 0.09f;
                slot.WorldOffset = Matrix4x4.CreateTranslation(jitterX, 0f, jitterZ);
                slot.TintLinear = auraColor;
                slot.Alpha = 0.56f;
            }
        }
    }

    private void FadeOutGhosts(float dt)
    {
        for (int i = 0; i < _ghostRing.Length; i++)
        {
            if (_ghostRing[i].Alpha > 0.005f)
                _ghostRing[i].Alpha = MathF.Max(0f, _ghostRing[i].Alpha - dt * 1.9f);
            else
                _ghostRing[i].Alpha = 0f;
        }
    }

    private void ClearGhosts()
    {
        for (int i = 0; i < _ghostRing.Length; i++) _ghostRing[i].Alpha = 0f;
    }

    private (Quaternion Rot, Vector3 Pos) SampleClipBone(HumanoidMotionClip clip, HumanoidBoneId bone, float timeSec, VrmSkeletonData sk)
    {
        var track = clip.Tracks[(int)bone];
        if (track is null) return (Quaternion.Identity, Vector3.Zero);
        var (rot, pos) = track.Sample(timeSec, clip.Loop, clip.DurationSec);

        // Authored rotations use stage axes. Rebase them into the actual local bind axes once.
        if (clip.Face.Length != 0 && sk.GetBoneNode(bone) is int node && node >= 0)
        {
            var q = _bindAxes[(int)bone];
            rot = Quaternion.Normalize(Quaternion.Conjugate(q) * rot * q);
        }
        return (rot, pos);
    }

    private static bool IsUpperBodyBone(HumanoidBoneId id) => id is
        >= HumanoidBoneId.LeftEye or HumanoidBoneId.Spine or HumanoidBoneId.Chest or HumanoidBoneId.UpperChest or
        HumanoidBoneId.Neck or HumanoidBoneId.Head or
        HumanoidBoneId.LeftShoulder or HumanoidBoneId.LeftUpperArm or HumanoidBoneId.LeftLowerArm or HumanoidBoneId.LeftHand or
        HumanoidBoneId.RightShoulder or HumanoidBoneId.RightUpperArm or HumanoidBoneId.RightLowerArm or HumanoidBoneId.RightHand;

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.9999f) return Quaternion.Identity;
        if (dot < -0.9999f)
        {
            var ortho = MathF.Abs(from.X) < 0.8f ? Vector3.UnitX : Vector3.UnitZ;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, ortho)), MathF.PI);
        }
        var axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(axis.X, axis.Y, axis.Z, 1f + dot));
    }
}
