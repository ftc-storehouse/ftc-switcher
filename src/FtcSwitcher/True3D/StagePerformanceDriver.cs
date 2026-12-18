using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FtcSwitcher.Companion;

namespace FtcSwitcher.True3D;

/// <summary>
/// Read-only audited character binding produced by <see cref="StagePerformanceDriver.LoadAndAuditCharacter"/>.
/// Records capability tier, 128-slot weighted bone palette audit, SpringBone chains, degradation policies,
/// and cross-proportion retargeting scale without ever mutating the source <c>.vrm</c> file on disk.
/// </summary>
internal sealed record StageCharacterBinding(
    string CharacterId,
    string DisplayName,
    string SourceLabel,
    bool ReadOnlyVerified,
    bool IsVrm0,
    bool IsVrm1,
    CharacterCapabilityTier RecommendedTier,
    CharacterCapabilityReport CapabilityReport,
    VrmBoneWeightAudit? BoneWeightAudit,
    int WeightedBoneOverflowCount,
    bool HasHumanoidSkeleton,
    bool HasExpressionCapability,
    bool HasFineFaceCapture,
    bool HasSpringBones,
    int SpringBoneChainCount,
    IReadOnlyList<string> DegradationStrategies,
    SkeletonRestProfile ReferenceSourceProfile,
    SkeletonRestProfile TargetSkeletonProfile,
    OrientationCheckResult OrientationCheck,
    float RetargetHipHeightScale,
    bool BaselineFootDriftPassed,
    float BaselineFootDriftMeters,
    IReadOnlySet<string> SupportedExpressionChannels,
    IReadOnlyList<SecondaryChainConfig> SecondaryChains);

/// <summary>
/// Per-frame live input fed into <see cref="StagePerformanceDriver.StepFrame"/>.
/// </summary>
internal sealed record StageDriverInput(
    BasicMotionState? RequestedMotionState = null,
    string? MotionRequestReason = null,
    float GazeX = 0f,
    float GazeY = 0f,
    float HeadYawRad = 0f,
    float HeadPitchRad = 0f,
    float HeadRollRad = 0f,
    bool EnableAttention = false,
    float QuotaRatio = 1f,
    float EnergyPulse = 0f,
    float SmileDelta = 0f,
    float BlinkOverride01 = 0f,
    bool IsAiThinking = false,
    bool AutoSpin = false,
    bool ReducedMotion = false,
    bool ReducedFlash = false,
    bool AudioMuted = false,
    uint BgArgb = 0,
    SpeechLipSyncInput? SpeechLipSync = null,
    bool IsMeetingModeOverride = false,
    bool IsAntiCheatActiveOverride = false,
    StageRunState? RunStateOverride = null)
{
    public static StageDriverInput Default { get; } = new();
}

/// <summary>
/// Five-layer blended humanoid pose snapshot for a single 60fps stage frame.
/// </summary>
internal sealed record StagePoseSnapshot(
    Vector3 RootPositionMeters,
    Vector3 HipsDeltaFromRestMeters,
    Quaternion[] FinalLocalRotations,
    float MaxJointAngleDeltaRad,
    float HipHeightScale,
    bool PrimaryBonesImmutableAfterLayer3,
    bool HeadNeckMergedInLayer2,
    IReadOnlyDictionary<string, float> FinalExpressionWeights,
    Vector2 EyeGazeNormalized,
    PoseTransform? WeaponWorldTransform,
    Vector3? WeaponBladeTipWorldMeters,
    int SecondaryChainCount,
    bool SecondaryPhysicsWasReset);

/// <summary>
/// End-to-end single-clock frame result produced by <see cref="StagePerformanceDriver.StepFrame"/>.
/// </summary>
internal sealed record StageFrameDispatchResult(
    int FrameIndex,
    long ClockTimeUs,
    long DeltaUs,
    long? WorkPositionUs,
    long? LocalMotionTimeUs,
    bool IsPerformanceActive,
    bool IsPerformanceCompleted,
    string? ActiveWorkId,
    string? PlayInstanceId,
    BasicMotionState FsmState,
    PostureKind FsmPosture,
    StageRunState EffectiveRunState,
    bool IsSuppressed,
    string? SuppressionReason,
    bool BackendPushed,
    Gpu3DStatePacket StatePacket,
    StagePoseSnapshot PoseSnapshot,
    FiveLayerEvaluationResult? FiveLayerResult,
    NineTrackSample? TimelineSample,
    IReadOnlyList<TimelineOneShotEvent> FiredEvents,
    IReadOnlyList<string> ActiveVfxCueIds,
    IReadOnlyList<string> ActiveAudioCueIds,
    SummonWeaponKind ActiveWeapon,
    float ActiveBladeTrail01,
    float CameraShakeIntensity,
    bool EffectiveLightingFlash,
    bool HasResidualEffectsOrAudio);

internal sealed record StagePlaybackStartResult(
    bool Succeeded,
    string WorkId,
    string? PlayInstanceId,
    long DurationUs,
    NineTrackWork? Work,
    StageControlCommand? ControlCommand,
    string? BlockReason);

internal sealed record StageHotLoadResult(
    bool Succeeded,
    string? WorkId,
    string? Title,
    string? PackageSha256,
    NineTrackWork? LoadedWork,
    SkillPackageValidationResult? ValidationResult,
    StagePlaybackStartResult? PlaybackStart,
    string Message);

internal sealed record StageCancelResult(
    bool HadActivePerformance,
    string? CancelledWorkId,
    string? CancelledPlayInstanceId,
    string Reason,
    double LatencyMs,
    float InstantMaxJointAngleDeltaRad,
    BasicMotionState ResultingFsmState,
    StageControlCommand CancelCommand,
    bool ResidualAudioCleared,
    bool ResidualTrailCleared,
    bool ResidualCameraOffsetCleared,
    bool HasResidualEffectsOrAudio);

internal sealed record StageCancelLatencyStats(
    int SampleCount,
    double MinMs,
    double MeanMs,
    double P95Ms,
    double MaxMs);

internal sealed record StageDispatchedEventRecord(
    int FrameIndex,
    long FrameStartUs,
    long FrameEndUs,
    long EventTimeUs,
    NineTrackKind Track,
    string EventId,
    string EventType,
    string TargetRef,
    string? Anchor,
    string? MarkerName,
    bool IsAudio);

internal sealed record StagePlaybackDigest(
    string WorkId,
    string Schema,
    long DurationUs,
    int TotalFramesStepped,
    int TotalUniqueEventsFired,
    int DuplicateEventCount,
    IReadOnlyDictionary<string, long> FiredMarkersUs,
    IReadOnlyList<StageDispatchedEventRecord> EventTimeline,
    string DigestSha256);

internal sealed record StagePerformanceDriverOptions(
    bool OwnsRouter = false,
    bool OwnsDirectBackend = false,
    float CancelBlendHalfLifeSec = 0.08f,
    float ClipTransitionHalfLifeSec = 0.065f,
    int MaxActiveSecondaryChains = 16,
    Action<StageControlCommand>? OnControlCommandDispatched = null)
{
    public static StagePerformanceDriverOptions Default { get; } = new();
}

/// <summary>
/// End-to-end 60fps desktop stage and VRM performance driver (Wave 5 W5-4).
/// Bridges <see cref="GlbVrmModelLoader"/>, <see cref="CharacterCapabilityInspector"/>,
/// <see cref="MotionFsmInertializer"/>, <see cref="MotionRetargetingService"/>,
/// <see cref="FiveLayerPoseBlender"/>, <see cref="NineTrackClockPlayer"/>,
/// <see cref="SkillPackageValidator"/>, and <see cref="StageBackendRouter"/>/<see cref="IStageBackend"/>
/// under a single deterministic integer-microsecond clock.
/// </summary>
internal sealed class StagePerformanceDriver : IDisposable
{
    public const long DefaultFrameDeltaUs = 16_667L;
    public const int DefaultFps = 60;

    public const string DawnQComboWorkId = "dawn_q";
    public const long DawnQComboDurationUs = 2_550_000L;
    public const long DawnQComboStep1EndUs = 650_000L;
    public const long DawnQComboStep2EndUs = 1_430_000L;
    public const long DawnQComboImpact1Us = 300_000L;
    public const long DawnQComboImpact2Us = 1_020_000L;
    public const long DawnQComboImpact3Us = 2_080_000L;
    public const long DawnQComboHitStopEndUs = 2_145_000L;

    private const float VelSampleEpsSec = 0.002f;
    private const float MaxInitialAngularVelRadPerSec = 10.0f;

    private static readonly JsonSerializerOptions PackageManifestJsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly object _gate = new();
    private readonly StagePerformanceDriverOptions _options;
    private readonly StageBackendRouter? _router;
    private readonly IStageBackend? _directBackend;
    private readonly MotionFsmInertializer _fsm = new();
    private readonly MotionPoseInertializer _stagePoseInertializer = new();
    private readonly FullSkeletonInertializer _skeletonInertializer = new();
    private readonly FiveLayerPoseBlender _poseBlender = new();
    private readonly SkeletonRestProfile _canonicalSourceProfile =
        SkeletonRestProfile.CreateCanonicalHumanoid("CanonicalStageRig");

    private readonly List<StageControlCommand> _controlHistory = [];
    private readonly List<double> _cancelLatenciesMs = [];
    private readonly List<StageDispatchedEventRecord> _digestEvents = [];
    private readonly Dictionary<string, long> _digestMarkersUs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _digestSeenEventIds = new(StringComparer.Ordinal);
    private readonly StringBuilder _digestBuilder = new(2048);

    private StageCharacterBinding? _activeCharacter;
    private NineTrackWork? _activeWork;
    private NineTrackClockPlayer? _timelinePlayer;
    private string? _lastActiveMotionSegmentId;
    private int _unlockedComboSteps;
    private long _comboUnlockedEndUs;

    private long _masterClockUs;
    private int _frameCount;
    private int _performanceFrameCount;
    private int _fpsStepCounter;
    private long _controlSeq;
    private int _backendPushCount;
    private int _digestDuplicateCount;
    private string _digestWorkId = string.Empty;
    private string _digestSchema = NineTrackWork.CurrentSchema;
    private long _digestDurationUs;

    private MotionPose _lastInertializedPose;
    private MotionPoseVelocity _lastInertializedVelocity;
    private Quaternion[] _lastFinalLocalRotations;
    private Vector3[] _lastFinalJointAngularVel = new Vector3[SkeletonRestProfile.BoneCount];
    private Vector3 _lastFinalHipsDelta;
    private Vector3 _lastFinalHipsVel;
    private bool _hasPreviousFrame;
    private bool _pendingSkeletonInertialize;
    private float _pendingSkeletonHalfLifeSec;

    private IReadOnlyList<string> _activeVfxCueIds = Array.Empty<string>();
    private IReadOnlyList<string> _activeAudioCueIds = Array.Empty<string>();
    private SummonWeaponKind _activeWeapon = SummonWeaponKind.None;
    private float _activeBladeTrail01;
    private float _activeCameraShake;
    private bool _effectiveLightingFlash;
    private Gpu3DStatePacket _lastStatePacket;

    private bool _suppressedByGuard;
    private string? _lastSuppressionReason;
    private bool _disposed;

    public StagePerformanceDriver(
        StageBackendRouter? router = null,
        IStageBackend? directBackend = null,
        StagePerformanceDriverOptions? options = null)
    {
        _options = options ?? StagePerformanceDriverOptions.Default;
        _router = router;
        _directBackend = router is null ? directBackend : null;

        _lastInertializedPose = _fsm.CurrentPose.Clone();
        _lastInertializedVelocity = _fsm.CurrentVelocity.Clone();
        _lastFinalLocalRotations = (Quaternion[])_canonicalSourceProfile.RestLocalRotation.Clone();

        if (_router is not null)
        {
            _router.StatusChanged += HandleRouterStatusChanged;
            var snap = _router.GetStatusSnapshot();
            if (IsSuppressedByRouterSnapshot(snap, out var reason))
            {
                _suppressedByGuard = true;
                _lastSuppressionReason = reason;
            }
        }
    }

    public bool IsDisposed { get { lock (_gate) return _disposed; } }
    public StageCharacterBinding? ActiveCharacter { get { lock (_gate) return _activeCharacter; } }
    public NineTrackWork? ActiveWork { get { lock (_gate) return _activeWork; } }
    public string? PlayInstanceId { get { lock (_gate) return _timelinePlayer?.PlayInstanceId; } }
    public bool IsPerformanceActive { get { lock (_gate) return !_disposed && _timelinePlayer is { IsCancelled: false, IsCompleted: false }; } }
    public bool IsPerformanceCompleted { get { lock (_gate) return _timelinePlayer is { IsCompleted: true }; } }
    public long MasterClockUs { get { lock (_gate) return _masterClockUs; } }
    public int FrameCount { get { lock (_gate) return _frameCount; } }
    public BasicMotionState CurrentFsmState { get { lock (_gate) return _fsm.CurrentState; } }
    public PostureKind CurrentFsmPosture { get { lock (_gate) return _fsm.Posture; } }
    public bool IsSuppressed { get { lock (_gate) return _suppressedByGuard; } }
    public string? LastSuppressionReason { get { lock (_gate) return _lastSuppressionReason; } }
    public int BackendPushCount { get { lock (_gate) return _backendPushCount; } }
    public SummonWeaponKind ActiveWeapon { get { lock (_gate) return _activeWeapon; } }
    public float ActiveBladeTrail01 { get { lock (_gate) return _activeBladeTrail01; } }
    public IReadOnlyList<string> ActiveVfxCueIds { get { lock (_gate) return _activeVfxCueIds; } }
    public IReadOnlyList<string> ActiveAudioCueIds { get { lock (_gate) return _activeAudioCueIds; } }
    public bool HasResidualEffectsOrAudio
    {
        get
        {
            lock (_gate)
            {
                return _activeVfxCueIds.Count > 0
                    || _activeAudioCueIds.Count > 0
                    || _activeBladeTrail01 > 1e-5f
                    || _activeCameraShake > 1e-5f
                    || _effectiveLightingFlash;
            }
        }
    }

    public IReadOnlyList<StageControlCommand> ControlCommandHistory { get { lock (_gate) return _controlHistory.ToArray(); } }
    public IReadOnlyList<double> CancelLatencyHistoryMs { get { lock (_gate) return _cancelLatenciesMs.ToArray(); } }

    /// <summary>
    /// Builds the canonical 9-track Q 3-hit combo work (2.55s total: 0.65 + 0.78 + 1.12s;
    /// impacts at 0.30s / 1.02s / 2.08s; hit-stop [2.08s, 2.145s) on strike 3).
    /// </summary>
    public static NineTrackWork CreateDawnQComboWork() => new(
        Schema: NineTrackWork.CurrentSchema,
        WorkId: DawnQComboWorkId,
        Title: "掠羽·回岚·坠星",
        CharacterId: "dawn",
        DurationUs: DawnQComboDurationUs,
        MarkersUs: new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["impact_1"] = DawnQComboImpact1Us,
            ["impact_2"] = DawnQComboImpact2Us,
            ["impact_3"] = DawnQComboImpact3Us
        },
        Motion:
        [
            new MotionTrackClip("dawn_1", 0L, DawnQComboStep1EndUs, "builtin:dawn_1", ContactMarker: "impact_1"),
            new MotionTrackClip("dawn_2", DawnQComboStep1EndUs, DawnQComboStep2EndUs, "builtin:dawn_2", ContactMarker: "impact_2"),
            new MotionTrackClip("dawn_3", DawnQComboStep2EndUs, DawnQComboDurationUs, "builtin:dawn_3", ContactMarker: "impact_3")
        ],
        Expression:
        [
            new ExpressionTrackSegment("combo_focus_1", 220_000L, 480_000L, "angry", 0.55f, ExpressionBlendMode.Override),
            new ExpressionTrackSegment("combo_focus_2", 900_000L, 1_220_000L, "angry", 0.65f, ExpressionBlendMode.Override),
            new ExpressionTrackSegment("combo_focus_3", 1_900_000L, 2_250_000L, "angry", 0.80f, ExpressionBlendMode.Override)
        ],
        Weapon:
        [
            new WeaponTrackSegment("combo_katana", 0L, DawnQComboDurationUs, "hand.right", SummonWeaponKind.Katana,
                Visible: true, MorphVariant: "dawn_combo_blade", EmitBladeTrail: true)
        ],
        Vfx:
        [
            new VfxTrackCue("combo_vfx_1", DawnQComboImpact1Us, 520_000L, "builtin:dawn_slash_arc", "blade.tip",
                MarkerRef: "impact_1", FallbackAssetRef: "builtin:dawn_slash_atlas", OcclusionMode: VfxOcclusionMode.SplitFrontBack, MaxParticles: 360),
            new VfxTrackCue("combo_vfx_2", DawnQComboImpact2Us, 1_280_000L, "builtin:dawn_slash_arc", "blade.tip",
                MarkerRef: "impact_2", FallbackAssetRef: "builtin:dawn_slash_atlas", OcclusionMode: VfxOcclusionMode.SplitFrontBack, MaxParticles: 480),
            new VfxTrackCue("combo_vfx_3", DawnQComboImpact3Us, 2_380_000L, "builtin:dawn_slash_arc", "blade.tip",
                MarkerRef: "impact_3", FallbackAssetRef: "builtin:dawn_slash_atlas", OcclusionMode: VfxOcclusionMode.DepthTested, MaxParticles: 900)
        ],
        Camera:
        [
            new CameraTrackSegment("combo_cam_1", 0L, DawnQComboStep1EndUs, "combo_strike_1", -14f, 2f, 0.92f, -0.18f, 0.04f, -1f, ShakeIntensity: 0.18f, IsCut: false),
            new CameraTrackSegment("combo_cam_2", DawnQComboStep1EndUs, DawnQComboStep2EndUs, "combo_strike_2", 16f, -1f, 0.88f, -0.22f, -0.05f, 1.5f, ShakeIntensity: 0.22f, IsCut: false),
            new CameraTrackSegment("combo_cam_3", DawnQComboStep2EndUs, DawnQComboDurationUs, "combo_strike_3", -8f, -4f, 0.82f, -0.28f, 0.02f, -2f, ShakeIntensity: 0.36f, IsCut: false)
        ],
        Lighting:
        [
            new LightingTrackSegment("combo_light_base", 0L, DawnQComboImpact3Us, "#63D9E7", "#E9C782", Exposure: 1.0f, BackdropBrightness: 0.92f, StageOnly: true, IsFlash: false),
            new LightingTrackSegment("combo_light_impact3", DawnQComboImpact3Us, DawnQComboHitStopEndUs, "#FFFFFF", "#FFD9B0", Exposure: 1.30f, BackdropBrightness: 0.45f, StageOnly: true, IsFlash: true, DisableFlashWhenReducedMotion: true),
            new LightingTrackSegment("combo_light_settle", DawnQComboHitStopEndUs, DawnQComboDurationUs, "#FFE6C4", "#FFD9B0", Exposure: 1.05f, BackdropBrightness: 1.0f, StageOnly: true, IsFlash: false)
        ],
        Time:
        [
            new TimeTrackSegment("combo_hitstop_3", DawnQComboImpact3Us, DawnQComboHitStopEndUs, "dawn_3", RatePpm: 0L, IsHitStop: true)
        ],
        DesktopInteraction: Array.Empty<DesktopInteractionSegment>(),
        Audio:
        [
            new AudioTrackCue("combo_slash_1", DawnQComboImpact1Us, DawnQComboStep1EndUs, "builtin:KatanaSlash", AudioBusKind.Impact, MarkerRef: "impact_1", Volume01: 0.85f, StopOnCancel: true),
            new AudioTrackCue("combo_slash_2", DawnQComboImpact2Us, DawnQComboStep2EndUs, "builtin:KatanaSlash", AudioBusKind.Impact, MarkerRef: "impact_2", Volume01: 0.92f, StopOnCancel: true),
            new AudioTrackCue("combo_slash_3", DawnQComboImpact3Us, DawnQComboDurationUs, "builtin:KatanaSlash", AudioBusKind.Impact, MarkerRef: "impact_3", Volume01: 1.0f, StopOnCancel: true)
        ],
        IsReadOnlyUpgrade: false);

    /// <summary>
    /// Strictly read-only VRM/GLB startup loader and 4-tier capability auditor.
    /// Never modifies the on-disk VRM original; binds skeleton profile, SpringBone chains,
    /// retargeting hip-height ratio, and degradation rules to this driver.
    /// </summary>
    public StageCharacterBinding LoadAndAuditCharacter(string vrmPath)
    {
        if (!TryLoadAndAuditCharacter(vrmPath, out var binding, out var error) || binding is null)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "加载并审计 VRM 角色失败。" : error);
        return binding;
    }

    public bool TryLoadAndAuditCharacter(string vrmPath, out StageCharacterBinding? binding, out string error)
    {
        binding = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(vrmPath) || !File.Exists(vrmPath))
        {
            error = "待加载的 VRM/GLB 文件不存在。";
            return false;
        }

        if (!GlbVrmModelLoader.TryAuditBoneWeights(vrmPath, out var fileBoneAudit, out var auditErr) || fileBoneAudit is null)
        {
            error = $"VRM 骨骼权重只读审计失败：{auditErr}";
            return false;
        }

        if (!CharacterCapabilityInspector.TryInspectFile(vrmPath, out var fileReport, out var inspectErr) || fileReport is null)
        {
            error = $"VRM 能力只读体检失败：{inspectErr}";
            return false;
        }

        if (!GlbVrmModelLoader.TryLoadGlbOrVrm(vrmPath, out var loaded, out var loadErr) || loaded is null)
        {
            error = $"VRM 模型只读加载失败：{loadErr}";
            return false;
        }

        var loadedReport = CharacterCapabilityInspector.InspectLoadedModel(loaded);
        var effectiveAudit = loaded.BoneWeightAudit ?? fileBoneAudit;

        // Cross-check read-only audit against loaded skeleton audit.
        if (effectiveAudit.OverflowedWeightedJointCount != fileBoneAudit.OverflowedWeightedJointCount)
        {
            error = $"VRM 实权骨溢出审计不一致：只读={fileBoneAudit.OverflowedWeightedJointCount}，加载后={effectiveAudit.OverflowedWeightedJointCount}。";
            return false;
        }

        string displayName = !string.IsNullOrWhiteSpace(fileReport.DisplayName) ? fileReport.DisplayName : loadedReport.DisplayName;
        string sourceLabel = Path.GetFileName(vrmPath);
        string charId = SanitizeIdentifier(Path.GetFileNameWithoutExtension(vrmPath));

        bool hasHumanoid = fileReport.Humanoid.Passed && loaded.Skeleton is not null;
        SkeletonRestProfile targetProfile = hasHumanoid
            ? SkeletonRestProfile.FromVrmSkeleton(loaded.Skeleton!, displayName)
            : SkeletonRestProfile.CreateCanonicalHumanoid(displayName);

        var orientation = MotionRetargetingService.CheckRestOrientation(targetProfile);
        float hipScale = Math.Clamp(
            targetProfile.EffectiveHipHeightMeters / MathF.Max(0.05f, _canonicalSourceProfile.EffectiveHipHeightMeters),
            0.25f,
            4.0f);

        // Quick deterministic 3-frame standing retarget calibration verifying foot-lock drift <= 2 cm.
        var (driftPassed, driftMeters) = RunBaselineRetargetCheck(_canonicalSourceProfile, targetProfile);

        var secondaryChains = ExtractSecondaryChains(loaded.Skeleton, _options.MaxActiveSecondaryChains);
        int rawSpringChainCount = loaded.Skeleton?.SpringChains.Length ?? 0;

        var supportedChannels = BuildSupportedExpressionChannelSet(fileReport, loaded);
        var degradation = BuildDegradationStrategies(fileReport, effectiveAudit, rawSpringChainCount);

        binding = new StageCharacterBinding(
            CharacterId: charId,
            DisplayName: displayName,
            SourceLabel: sourceLabel,
            ReadOnlyVerified: fileReport.ReadOnlyVerified && loadedReport.ReadOnlyVerified,
            IsVrm0: fileReport.Appearance.IsVrm0,
            IsVrm1: fileReport.Appearance.IsVrm1,
            RecommendedTier: fileReport.HighestPassedTier,
            CapabilityReport: fileReport,
            BoneWeightAudit: effectiveAudit,
            WeightedBoneOverflowCount: effectiveAudit.OverflowedWeightedJointCount,
            HasHumanoidSkeleton: hasHumanoid,
            HasExpressionCapability: fileReport.Expression.Passed,
            HasFineFaceCapture: fileReport.FineFaceCapture.Passed,
            HasSpringBones: rawSpringChainCount > 0,
            SpringBoneChainCount: rawSpringChainCount,
            DegradationStrategies: degradation,
            ReferenceSourceProfile: _canonicalSourceProfile,
            TargetSkeletonProfile: targetProfile,
            OrientationCheck: orientation,
            RetargetHipHeightScale: hipScale,
            BaselineFootDriftPassed: driftPassed,
            BaselineFootDriftMeters: driftMeters,
            SupportedExpressionChannels: supportedChannels,
            SecondaryChains: secondaryChains);

        lock (_gate)
        {
            if (_disposed)
            {
                error = "StagePerformanceDriver 已释放。";
                return false;
            }

            _activeCharacter = binding;
            _poseBlender.ResetSecondaryPhysics();
            _skeletonInertializer.Reset();
            _lastFinalLocalRotations = (Quaternion[])targetProfile.RestLocalRotation.Clone();
            Array.Clear(_lastFinalJointAngularVel);
            _lastFinalHipsDelta = Vector3.Zero;
            _lastFinalHipsVel = Vector3.Zero;
            _hasPreviousFrame = false;
        }

        return true;
    }

    public StagePlaybackStartResult PlayBuiltInDawnSkill(string? playInstanceId = null) =>
        PlayWorkInternal(FtcsUpgradeMapper.CreateDawnUltimateWork(), playInstanceId, unlockedComboSteps: 0);

    public StagePlaybackStartResult PlayBuiltInQCombo(int unlockedSteps = 3, string? playInstanceId = null)
    {
        int clamped = Math.Clamp(unlockedSteps, 1, 3);
        return PlayWorkInternal(CreateDawnQComboWork(), playInstanceId, unlockedComboSteps: clamped);
    }

    public bool QueueNextQComboStep()
    {
        lock (_gate)
        {
            if (_disposed || _suppressedByGuard || _timelinePlayer is null || _activeWork is null)
                return false;
            if (!string.Equals(_activeWork.WorkId, DawnQComboWorkId, StringComparison.Ordinal))
                return false;
            if (_timelinePlayer.IsCancelled || _timelinePlayer.IsCompleted || _unlockedComboSteps >= 3)
                return false;

            _unlockedComboSteps++;
            _comboUnlockedEndUs = ResolveComboEndUs(_unlockedComboSteps);
            return true;
        }
    }

    public StagePlaybackStartResult PlayWork(NineTrackWork work, string? playInstanceId = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        return PlayWorkInternal(work, playInstanceId, unlockedComboSteps: 0);
    }

    /// <summary>
    /// Validates a <c>.ftcskill</c> package strictly in-memory via <see cref="SkillPackageValidator"/>
    /// (blocking Zip-Slip, size/zip-bomb overflow, disallowed scripts, secret/path leaks, checksum tampering,
    /// and unsafe flags), deserializes its <see cref="NineTrackWork"/> directly without touching disk,
    /// and hot-loads it onto the desktop stage timeline.
    /// </summary>
    public StageHotLoadResult HotLoadForgeSkillPackage(
        byte[] packageBytes,
        string? expectedSkillId = null,
        SkillPackageValidationOptions? validationOptions = null,
        string? expectedPackageSha256 = null,
        bool autoStart = true,
        string? playInstanceId = null)
    {
        if (packageBytes is null || packageBytes.Length == 0)
        {
            return new StageHotLoadResult(
                Succeeded: false,
                WorkId: null,
                Title: null,
                PackageSha256: null,
                LoadedWork: null,
                ValidationResult: null,
                PlaybackStart: null,
                Message: "技能包字节流为空，拒绝热载。");
        }

        var validation = SkillPackageValidator.ValidateBytes(
            packageBytes,
            validationOptions ?? SkillPackageValidationOptions.Default,
            expectedPackageSha256);

        if (!validation.IsValid)
        {
            string summary = string.Join("; ", validation.Issues.Take(4).Select(i => $"[{i.Code}] {i.Message}"));
            return new StageHotLoadResult(
                Succeeded: false,
                WorkId: null,
                Title: null,
                PackageSha256: validation.PackageSha256,
                LoadedWork: null,
                ValidationResult: validation,
                PlaybackStart: null,
                Message: $"技能包安全校验未通过，已拦截热载：{summary}");
        }

        if (!TryExtractValidatedNineTrackWork(packageBytes, out var work, out var extractError) || work is null)
        {
            return new StageHotLoadResult(
                Succeeded: false,
                WorkId: null,
                Title: null,
                PackageSha256: validation.PackageSha256,
                LoadedWork: null,
                ValidationResult: validation,
                PlaybackStart: null,
                Message: $"解析已验包 manifest.json 失败：{extractError}");
        }

        if (!string.IsNullOrWhiteSpace(expectedSkillId)
            && !string.Equals(work.WorkId, expectedSkillId.Trim(), StringComparison.Ordinal))
        {
            return new StageHotLoadResult(
                Succeeded: false,
                WorkId: work.WorkId,
                Title: work.Title,
                PackageSha256: validation.PackageSha256,
                LoadedWork: null,
                ValidationResult: validation,
                PlaybackStart: null,
                Message: $"技能包 WorkId 不匹配：期望 {expectedSkillId.Trim()}，实际 {work.WorkId}。");
        }

        StagePlaybackStartResult? startRes = null;
        if (autoStart)
        {
            startRes = PlayWorkInternal(work, playInstanceId, unlockedComboSteps: 0);
            if (!startRes.Succeeded)
            {
                return new StageHotLoadResult(
                    Succeeded: false,
                    WorkId: work.WorkId,
                    Title: work.Title,
                    PackageSha256: validation.PackageSha256,
                    LoadedWork: work,
                    ValidationResult: validation,
                    PlaybackStart: startRes,
                    Message: $"技能包已验包，但当前舞台处于受限状态未能启动播放：{startRes.BlockReason}");
            }
        }

        return new StageHotLoadResult(
            Succeeded: true,
            WorkId: work.WorkId,
            Title: work.Title,
            PackageSha256: validation.PackageSha256,
            LoadedWork: work,
            ValidationResult: validation,
            PlaybackStart: startRes,
            Message: $"技能包 {work.WorkId} ({work.Title}) 验包通过并完成热载。");
    }

    /// <summary>
    /// Advances the unified integer-microsecond stage clock by one exact rational frame step at <paramref name="fps"/>.
    /// </summary>
    public StageFrameDispatchResult StepFrameAtFps(int fps = DefaultFps, StageDriverInput? input = null)
    {
        if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        long deltaUs;
        lock (_gate)
        {
            int idx = _fpsStepCounter++;
            long t0 = FtcsUpgradeMapper.ComputeFrameTimeUs(idx, fps);
            long t1 = FtcsUpgradeMapper.ComputeFrameTimeUs(idx + 1, fps);
            deltaUs = Math.Max(1L, t1 - t0);
        }
        return StepFrame(deltaUs, input);
    }

    /// <summary>
    /// Advances the single-clock 60fps pipeline (FSM + Retargeting + 5-Layer Pose Blender + NineTrackTimeline)
    /// by <paramref name="deltaUs"/> integer microseconds and pushes the resulting <see cref="Gpu3DStatePacket"/>
    /// to the bound <see cref="StageBackendRouter"/> or <see cref="IStageBackend"/>.
    /// Strictly emits zero frames and zero residual VFX/audio when in S3 / meeting mode / anti-cheat.
    /// </summary>
    public StageFrameDispatchResult StepFrame(long deltaUs = DefaultFrameDeltaUs, StageDriverInput? input = null)
    {
        var effectiveInput = input ?? StageDriverInput.Default;
        long safeDeltaUs = Math.Max(0L, deltaUs);

        StageControlCommand? guardCancelCmd = null;
        StageFrameDispatchResult result;

        lock (_gate)
        {
            if (_disposed)
            {
                return BuildSuppressedResultLocked(safeDeltaUs, StageRunState.S3Hibernated, "disposed");
            }

            if (CheckSuppressionLocked(effectiveInput, out var effectiveRunState, out var suppressReason))
            {
                _suppressedByGuard = true;
                _lastSuppressionReason = suppressReason;

                if (_timelinePlayer is not null || _activeWork is not null || HasResidualEffectsOrAudioLocked())
                {
                    _ = CancelActivePerformanceLocked(suppressReason ?? "guard_suppressed", pushToBackend: false, out var c);
                    guardCancelCmd = c;
                }

                result = BuildSuppressedResultLocked(safeDeltaUs, effectiveRunState, suppressReason);
            }
            else
            {
                _suppressedByGuard = false;
                _lastSuppressionReason = null;
                result = StepActiveFrameLocked(safeDeltaUs, effectiveInput, effectiveRunState, out bool shouldPushPacket, out var packetToPush);

                if (shouldPushPacket)
                {
                    bool pushed = PushStateToBackendLocked(in packetToPush);
                    if (pushed)
                    {
                        _backendPushCount++;
                        result = result with { BackendPushed = true };
                    }
                }
            }
        }

        if (guardCancelCmd is StageControlCommand cmd)
            NotifyControlCommand(cmd);

        return result;
    }

    /// <summary>
    /// Immediately cancels any active performance, smoothly inertializing back to idle (exact dt=0 angular
    /// distance &lt; 1e-4 rad), clearing residual audio/blade-trail/VFX/camera offsets, issuing a cancel
    /// <see cref="StageControlCommand"/>, and recording cancel latency.
    /// </summary>
    public StageCancelResult CancelActivePerformance(string reason = "user_cancel")
    {
        StageCancelResult res;
        StageControlCommand? dispatchedCmd = null;
        string normalizedReason = string.IsNullOrWhiteSpace(reason) ? "user_cancel" : reason.Trim();

        lock (_gate)
        {
            if (_disposed)
            {
                var noopCmd = new StageControlCommand(
                    RequestId: $"cancel:{Interlocked.Increment(ref _controlSeq)}",
                    PlayInstanceId: string.Empty,
                    WorkVersion: string.Empty,
                    MotionId: "idle_base",
                    StartTimeUs: _masterClockUs,
                    Cancel: true);
                return new StageCancelResult(
                    HadActivePerformance: false,
                    CancelledWorkId: null,
                    CancelledPlayInstanceId: null,
                    Reason: normalizedReason,
                    LatencyMs: 0.0,
                    InstantMaxJointAngleDeltaRad: 0f,
                    ResultingFsmState: _fsm.CurrentState,
                    CancelCommand: noopCmd,
                    ResidualAudioCleared: true,
                    ResidualTrailCleared: true,
                    ResidualCameraOffsetCleared: true,
                    HasResidualEffectsOrAudio: false);
            }

            bool suppressed = CheckSuppressionLocked(StageDriverInput.Default, out _, out _);
            res = CancelActivePerformanceLocked(normalizedReason, pushToBackend: !suppressed, out var c);
            dispatchedCmd = c;
        }

        if (dispatchedCmd is StageControlCommand cmd)
            NotifyControlCommand(cmd);

        return res;
    }

    public StageCancelLatencyStats GetCancelLatencyStats()
    {
        lock (_gate)
        {
            if (_cancelLatenciesMs.Count == 0)
                return new StageCancelLatencyStats(0, 0.0, 0.0, 0.0, 0.0);

            var sorted = _cancelLatenciesMs.OrderBy(v => v).ToArray();
            double sum = 0.0;
            for (int i = 0; i < sorted.Length; i++) sum += sorted[i];
            int p95Idx = Math.Clamp((int)Math.Ceiling(sorted.Length * 0.95) - 1, 0, sorted.Length - 1);
            return new StageCancelLatencyStats(
                SampleCount: sorted.Length,
                MinMs: sorted[0],
                MeanMs: sum / sorted.Length,
                P95Ms: sorted[p95Idx],
                MaxMs: sorted[^1]);
        }
    }

    /// <summary>
    /// Computes a deterministic SHA-256 playback digest over the most recent (or active) performance's
    /// integer-microsecond timeline, dispatched one-shot events, and key marker timestamps (0 us drift).
    /// </summary>
    public StagePlaybackDigest ComputePlaybackDigest()
    {
        lock (_gate)
        {
            var sb = new StringBuilder(_digestBuilder.Length + 256);
            sb.Append("work=").Append(_digestWorkId)
              .Append("|schema=").Append(_digestSchema)
              .Append("|dur=").Append(_digestDurationUs)
              .Append("|frames=").Append(_performanceFrameCount)
              .Append('\n');

            foreach (var kv in _digestMarkersUs.OrderBy(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
            {
                sb.Append("marker:").Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            }

            sb.Append(_digestBuilder);

            string sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
            return new StagePlaybackDigest(
                WorkId: _digestWorkId,
                Schema: _digestSchema,
                DurationUs: _digestDurationUs,
                TotalFramesStepped: _performanceFrameCount,
                TotalUniqueEventsFired: _digestSeenEventIds.Count,
                DuplicateEventCount: _digestDuplicateCount,
                FiredMarkersUs: new Dictionary<string, long>(_digestMarkersUs, StringComparer.Ordinal),
                EventTimeline: _digestEvents.ToArray(),
                DigestSha256: sha);
        }
    }

    /// <summary>
    /// Numerically exact double-precision shortest-arc quaternion angular distance (<c>2 * atan2(||v||, |w|)</c>),
    /// avoiding single-precision <c>acos(dot)</c> cancellation near 0 rad.
    /// </summary>
    public static float ComputeAccurateAngularDistanceRad(Quaternion a, Quaternion b)
    {
        a = CriticallyDampedSpring.NormalizeSafe(a);
        b = CriticallyDampedSpring.NormalizeSafe(b);

        double aw = a.W, ax = a.X, ay = a.Y, az = a.Z;
        double bw = b.W, bx = -b.X, by = -b.Y, bz = -b.Z;

        double dw = aw * bw - ax * bx - ay * by - az * bz;
        double dx = aw * bx + ax * bw + ay * bz - az * by;
        double dy = aw * by - ax * bz + ay * bw + az * bx;
        double dz = aw * bz + ax * by - ay * bx + az * bw;

        double vLen = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        return (float)(2.0 * Math.Atan2(vLen, Math.Abs(dw)));
    }

    public static float ComputeMaxJointAngleDeltaRad(ReadOnlySpan<Quaternion> a, ReadOnlySpan<Quaternion> b)
    {
        int count = Math.Min(a.Length, b.Length);
        float max = 0f;
        for (int i = 0; i < count; i++)
        {
            float d = ComputeAccurateAngularDistanceRad(a[i], b[i]);
            if (d > max) max = d;
        }
        return max;
    }

    public void Dispose()
    {
        StageBackendRouter? routerToUnsubscribe;
        StageBackendRouter? routerToDispose = null;
        IStageBackend? backendToDispose = null;

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            _timelinePlayer?.Cancel();
            _timelinePlayer = null;
            _activeWork = null;
            _unlockedComboSteps = 0;
            _comboUnlockedEndUs = 0;
            ClearResidualChannelsLocked();
            _poseBlender.ResetSecondaryPhysics();
            _skeletonInertializer.Reset();

            routerToUnsubscribe = _router;
            if (_options.OwnsRouter)
                routerToDispose = _router;
            if (_options.OwnsDirectBackend)
                backendToDispose = _directBackend;
        }

        if (routerToUnsubscribe is not null)
            routerToUnsubscribe.StatusChanged -= HandleRouterStatusChanged;

        try { backendToDispose?.Dispose(); } catch { }
        try { routerToDispose?.Dispose(); } catch { }
    }

    // ==================== Core Frame Pipeline ====================

    private StagePlaybackStartResult PlayWorkInternal(NineTrackWork work, string? playInstanceId, int unlockedComboSteps)
    {
        StageControlCommand? cmdToNotify = null;
        StagePlaybackStartResult startResult;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StagePlaybackStartResult(false, work.WorkId, null, work.DurationUs, null, null, "StagePerformanceDriver 已释放。");
            }

            if (CheckSuppressionLocked(StageDriverInput.Default, out _, out var suppressReason))
            {
                _suppressedByGuard = true;
                _lastSuppressionReason = suppressReason;
                return new StagePlaybackStartResult(false, work.WorkId, null, work.DurationUs, null, null, suppressReason ?? "舞台处于 S3 休眠或保护状态。");
            }

            string resolvedInstanceId = string.IsNullOrWhiteSpace(playInstanceId)
                ? $"play:{work.WorkId}:{Interlocked.Increment(ref _controlSeq)}"
                : playInstanceId.Trim();

            _activeWork = work;
            _timelinePlayer = new NineTrackClockPlayer(work, resolvedInstanceId);
            _lastActiveMotionSegmentId = null;
            _unlockedComboSteps = unlockedComboSteps;
            _comboUnlockedEndUs = unlockedComboSteps > 0 ? ResolveComboEndUs(unlockedComboSteps) : work.DurationUs;
            _fpsStepCounter = 0;

            ResetDigestLocked(work);

            // Arm smooth transition into the newly started performance if we already emitted frames.
            if (_hasPreviousFrame)
            {
                _pendingSkeletonInertialize = true;
                _pendingSkeletonHalfLifeSec = _options.ClipTransitionHalfLifeSec;
            }

            string primaryMotionId = work.Motion.Count > 0 ? work.Motion[0].ClipRef : "idle_base";
            var cmd = new StageControlCommand(
                RequestId: $"play:{Interlocked.Increment(ref _controlSeq)}",
                PlayInstanceId: resolvedInstanceId,
                WorkVersion: $"{work.Schema}:{work.WorkId}",
                MotionId: primaryMotionId,
                StartTimeUs: _masterClockUs,
                Cancel: false);
            _controlHistory.Add(cmd);
            cmdToNotify = cmd;

            startResult = new StagePlaybackStartResult(
                Succeeded: true,
                WorkId: work.WorkId,
                PlayInstanceId: resolvedInstanceId,
                DurationUs: work.DurationUs,
                Work: work,
                ControlCommand: cmd,
                BlockReason: null);
        }

        if (cmdToNotify is StageControlCommand c)
            NotifyControlCommand(c);

        return startResult;
    }

    private StageFrameDispatchResult StepActiveFrameLocked(
        long deltaUs,
        StageDriverInput input,
        StageRunState effectiveRunState,
        out bool shouldPushPacket,
        out Gpu3DStatePacket packetToPush)
    {
        int frameIdx = _frameCount++;
        _masterClockUs += deltaUs;
        float dtSec = deltaUs / 1_000_000f;

        bool wasPerfActive = _timelinePlayer is { IsCancelled: false, IsCompleted: false };
        if (!wasPerfActive && input.RequestedMotionState is BasicMotionState reqState)
        {
            _fsm.Request(reqState, input.MotionRequestReason ?? "driver_input");
        }

        _fsm.Update(dtSec);

        NineTrackSample? timelineSample = null;
        IReadOnlyList<TimelineOneShotEvent> firedEvents = Array.Empty<TimelineOneShotEvent>();
        long? workPosUs = null;
        long? localMotionUs = null;
        bool isPerfActive = false;
        bool isPerfCompleted = false;
        string? activeWorkId = _activeWork?.WorkId;
        string? activePlayInstId = _timelinePlayer?.PlayInstanceId;
        MotionTrackClip? primaryMotionClip = null;
        long perfFrameStartUs = 0;
        long perfFrameEndUs = 0;

        if (_timelinePlayer is not null && _activeWork is not null && !_timelinePlayer.IsCancelled && !_timelinePlayer.IsCompleted)
        {
            perfFrameStartUs = _timelinePlayer.PositionUs;
            long maxAllowedAdvance = deltaUs;
            if (_unlockedComboSteps > 0)
            {
                long remainingUnlocked = Math.Max(0L, _comboUnlockedEndUs - perfFrameStartUs);
                maxAllowedAdvance = Math.Min(deltaUs, remainingUnlocked);
            }

            firedEvents = maxAllowedAdvance > 0 ? _timelinePlayer.Advance(maxAllowedAdvance) : Array.Empty<TimelineOneShotEvent>();
            perfFrameEndUs = _timelinePlayer.PositionUs;
            workPosUs = perfFrameEndUs;

            timelineSample = _timelinePlayer.Sample(reducedMotion: input.ReducedMotion, reducedFlash: input.ReducedFlash);
            if (input.AudioMuted && timelineSample.ActiveAudio.Count > 0)
            {
                timelineSample = timelineSample with { ActiveAudio = Array.Empty<AudioTrackCue>(), AudioMuted = true };
            }

            primaryMotionClip = timelineSample.ActiveMotions.Count > 0
                ? timelineSample.ActiveMotions[0]
                : (_activeWork.Motion.Count > 0 ? _activeWork.Motion[0] : null);

            localMotionUs = primaryMotionClip is not null
                ? _timelinePlayer.GetLocalTrackTimeUs(primaryMotionClip.Id)
                : perfFrameEndUs;

            bool comboReachedLimit = _unlockedComboSteps > 0 && perfFrameEndUs >= _comboUnlockedEndUs;
            isPerfCompleted = _timelinePlayer.IsCompleted || comboReachedLimit;
            isPerfActive = !isPerfCompleted;

            RecordDigestFrameLocked(perfFrameStartUs, perfFrameEndUs, localMotionUs.Value, timelineSample, firedEvents);
        }

        // Sample source pose (either active performance clip or FSM idle/action pose).
        MotionPose targetMotionPose;
        MotionPoseVelocity targetMotionVel;
        string activeClipId;
        bool isDrawingBlade;

        if (primaryMotionClip is not null && _activeWork is not null && localMotionUs.HasValue)
        {
            activeClipId = primaryMotionClip.ClipRef;
            bool segmentChanged = !string.Equals(_lastActiveMotionSegmentId, primaryMotionClip.Id, StringComparison.Ordinal);
            _lastActiveMotionSegmentId = primaryMotionClip.Id;

            long clipStartLocalUs = _activeWork.EvaluateLocalTrackTimeUs(primaryMotionClip.Id, primaryMotionClip.StartUs);
            float clipLocalSec = MathF.Max(0f, (localMotionUs.Value - clipStartLocalUs) / 1_000_000f);

            (targetMotionPose, targetMotionVel) = SampleClipPoseWithVelocity(primaryMotionClip.ClipRef, clipLocalSec);

            if (segmentChanged && _hasPreviousFrame)
            {
                _stagePoseInertializer.TransitionFrom(
                    _lastInertializedPose,
                    _lastInertializedVelocity,
                    targetMotionPose,
                    targetMotionVel,
                    _options.ClipTransitionHalfLifeSec);
                _pendingSkeletonInertialize = true;
                _pendingSkeletonHalfLifeSec = _options.ClipTransitionHalfLifeSec;
            }

            isDrawingBlade = (timelineSample?.ActiveWeapons.Count > 0)
                || primaryMotionClip.ClipRef.Contains("dawn", StringComparison.OrdinalIgnoreCase)
                || primaryMotionClip.ClipRef.Contains("draw_blade", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            if (_lastActiveMotionSegmentId is not null)
            {
                _lastActiveMotionSegmentId = null;
                if (_hasPreviousFrame)
                {
                    _stagePoseInertializer.TransitionFrom(
                        _lastInertializedPose,
                        _lastInertializedVelocity,
                        _fsm.CurrentPose,
                        _fsm.CurrentVelocity,
                        _options.CancelBlendHalfLifeSec);
                    _pendingSkeletonInertialize = true;
                    _pendingSkeletonHalfLifeSec = _options.CancelBlendHalfLifeSec;
                }
            }

            activeClipId = BasicMotionCatalog.Get(_fsm.CurrentState).MotionId;
            targetMotionPose = _fsm.CurrentPose;
            targetMotionVel = _fsm.CurrentVelocity;
            isDrawingBlade = _fsm.CurrentState == BasicMotionState.DrawBlade;
        }

        _stagePoseInertializer.DecayAndApply(targetMotionPose, targetMotionVel, dtSec, out var inertializedPose, out var inertializedVel);
        _lastInertializedPose = inertializedPose;
        _lastInertializedVelocity = inertializedVel;

        // Resolve active weapon / VFX / audio / trail / camera / lighting state.
        SummonWeaponKind activeWeapon = SummonWeaponKind.None;
        bool emitBladeTrail = false;
        if (timelineSample is not null && timelineSample.ActiveWeapons.Count > 0)
        {
            var seg = timelineSample.ActiveWeapons[^1];
            if (seg.Visible)
            {
                activeWeapon = seg.WeaponKind;
                emitBladeTrail = seg.EmitBladeTrail;
            }
        }
        else if (_fsm.CurrentState == BasicMotionState.DrawBlade && inertializedPose.WeaponDrawn01 > 0.25f)
        {
            activeWeapon = SummonWeaponKind.Katana;
            emitBladeTrail = true;
        }

        var vfxIds = timelineSample is not null && !isPerfCompleted
            ? timelineSample.ActiveVfx.Select(v => v.Id).ToArray()
            : Array.Empty<string>();
        var audioIds = timelineSample is not null && !isPerfCompleted && !timelineSample.AudioMuted
            ? timelineSample.ActiveAudio.Select(a => a.Id).ToArray()
            : Array.Empty<string>();
        float camShake = timelineSample is not null && !isPerfCompleted ? timelineSample.EffectiveCameraShake : 0f;
        bool lightFlash = timelineSample is not null && !isPerfCompleted && timelineSample.EffectiveLightingFlash;
        float trail01 = (!isPerfCompleted && emitBladeTrail && activeWeapon != SummonWeaponKind.None)
            ? (vfxIds.Length > 0 ? 1.0f : 0.45f)
            : 0f;

        // Evaluate Retargeting + 5-Layer Pose Blender.
        var (fiveLayer, finalRots, finalHipsDelta, maxJointDelta) = EvaluateRetargetedFiveLayerPoseLocked(
            inertializedPose,
            activeClipId,
            isDrawingBlade,
            activeWeapon,
            timelineSample,
            input,
            dtSec,
            isTeleportOrSeek: _timelinePlayer?.RequiresPhysicsReset ?? false);

        // If performance finished on this exact frame, clear active live channels so no tail leaks into idle.
        if (isPerfCompleted)
        {
            _activeVfxCueIds = Array.Empty<string>();
            _activeAudioCueIds = Array.Empty<string>();
            _activeWeapon = SummonWeaponKind.None;
            _activeBladeTrail01 = 0f;
            _activeCameraShake = 0f;
            _effectiveLightingFlash = false;
            _unlockedComboSteps = 0;
            _comboUnlockedEndUs = 0;
        }
        else
        {
            _activeVfxCueIds = vfxIds;
            _activeAudioCueIds = audioIds;
            _activeWeapon = activeWeapon;
            _activeBladeTrail01 = trail01;
            _activeCameraShake = camShake;
            _effectiveLightingFlash = lightFlash;
        }

        var packet = BuildStatePacket(
            timelineSample,
            fiveLayer,
            inertializedPose,
            input,
            isPerfActive || _fsm.CurrentState != BasicMotionState.Idle,
            camShake,
            lightFlash,
            _masterClockUs);
        _lastStatePacket = packet;

        shouldPushPacket = true;
        packetToPush = packet;

        bool primaryImmutable = fiveLayer.PrimaryBonesImmutableAfterLayer3
            || (fiveLayer.MaxPrimaryBoneDriftAfterLayer4Meters == 0f
                && VerifyPrimaryBonesUnchanged(_activeCharacter?.TargetSkeletonProfile ?? _canonicalSourceProfile, fiveLayer));

        var poseSnap = new StagePoseSnapshot(
            RootPositionMeters: fiveLayer.RootPositionMeters,
            HipsDeltaFromRestMeters: finalHipsDelta,
            FinalLocalRotations: finalRots,
            MaxJointAngleDeltaRad: maxJointDelta,
            HipHeightScale: _activeCharacter?.RetargetHipHeightScale ?? 1.0f,
            PrimaryBonesImmutableAfterLayer3: primaryImmutable,
            HeadNeckMergedInLayer2: fiveLayer.HeadNeckMergedInLayer2,
            FinalExpressionWeights: fiveLayer.Face.FinalChannelWeights,
            EyeGazeNormalized: fiveLayer.Face.EyeGazeNormalized,
            WeaponWorldTransform: fiveLayer.WeaponWorldTransform,
            WeaponBladeTipWorldMeters: fiveLayer.WeaponBladeTipWorldMeters,
            SecondaryChainCount: fiveLayer.SecondaryPhysics.Chains.Count,
            SecondaryPhysicsWasReset: fiveLayer.SecondaryPhysics.WasReset);

        return new StageFrameDispatchResult(
            FrameIndex: frameIdx,
            ClockTimeUs: _masterClockUs,
            DeltaUs: deltaUs,
            WorkPositionUs: workPosUs,
            LocalMotionTimeUs: localMotionUs,
            IsPerformanceActive: isPerfActive,
            IsPerformanceCompleted: isPerfCompleted,
            ActiveWorkId: activeWorkId,
            PlayInstanceId: activePlayInstId,
            FsmState: _fsm.CurrentState,
            FsmPosture: _fsm.Posture,
            EffectiveRunState: effectiveRunState,
            IsSuppressed: false,
            SuppressionReason: null,
            BackendPushed: false,
            StatePacket: packet,
            PoseSnapshot: poseSnap,
            FiveLayerResult: fiveLayer,
            TimelineSample: timelineSample,
            FiredEvents: firedEvents,
            ActiveVfxCueIds: _activeVfxCueIds,
            ActiveAudioCueIds: _activeAudioCueIds,
            ActiveWeapon: _activeWeapon,
            ActiveBladeTrail01: _activeBladeTrail01,
            CameraShakeIntensity: _activeCameraShake,
            EffectiveLightingFlash: _effectiveLightingFlash,
            HasResidualEffectsOrAudio: HasResidualEffectsOrAudioLocked());
    }

    private StageCancelResult CancelActivePerformanceLocked(
        string reason,
        bool pushToBackend,
        out StageControlCommand cancelCommand)
    {
        long startTicks = Stopwatch.GetTimestamp();

        var preCancelRots = CloneRotations(_lastFinalLocalRotations);
        var preCancelAngVel = (Vector3[])_lastFinalJointAngularVel.Clone();
        var preCancelHipsDelta = _lastFinalHipsDelta;
        var preCancelHipsVel = _lastFinalHipsVel;

        string? prevWorkId = _activeWork?.WorkId;
        string? prevPlayInstId = _timelinePlayer?.PlayInstanceId;
        bool hadActive = _timelinePlayer is { IsCancelled: false, IsCompleted: false } || _activeWork is not null;

        _timelinePlayer?.Cancel();
        _timelinePlayer = null;
        _activeWork = null;
        _lastActiveMotionSegmentId = null;
        _unlockedComboSteps = 0;
        _comboUnlockedEndUs = 0;
        ClearResidualChannelsLocked();

        _fsm.Cancel(reason, _options.CancelBlendHalfLifeSec);

        // 1. Inertialize 15-bone motion pose at dt = 0 (exact continuity).
        _stagePoseInertializer.TransitionFrom(
            _lastInertializedPose,
            _lastInertializedVelocity,
            _fsm.CurrentPose,
            _fsm.CurrentVelocity,
            _options.CancelBlendHalfLifeSec);
        _stagePoseInertializer.DecayAndApply(
            _fsm.CurrentPose,
            _fsm.CurrentVelocity,
            0f,
            out var poseAtCancel,
            out var velAtCancel);
        _lastInertializedPose = poseAtCancel;
        _lastInertializedVelocity = velAtCancel;

        // 2. Evaluate fresh post-cancel idle 54-bone target (weapon/VFX/camera cleared) & absorb discontinuity at dt = 0.
        string idleMotionId = BasicMotionCatalog.Get(_fsm.CurrentState).MotionId;
        var rawIdleFiveLayer = EvaluateRawFiveLayerPoseLocked(
            poseAtCancel,
            idleMotionId,
            isDrawingBlade: false,
            activeWeapon: SummonWeaponKind.None,
            timelineSample: null,
            input: StageDriverInput.Default,
            dtSec: 0f,
            isTeleportOrSeek: false);

        var zeroVel = new Vector3[SkeletonRestProfile.BoneCount];
        _skeletonInertializer.TransitionFrom(
            preCancelRots,
            preCancelAngVel,
            preCancelHipsDelta,
            preCancelHipsVel,
            rawIdleFiveLayer.FinalLocalRotations,
            zeroVel,
            rawIdleFiveLayer.HipsDeltaFromRestMeters,
            Vector3.Zero,
            _options.CancelBlendHalfLifeSec);

        _skeletonInertializer.DecayAndApply(
            rawIdleFiveLayer.FinalLocalRotations,
            zeroVel,
            rawIdleFiveLayer.HipsDeltaFromRestMeters,
            Vector3.Zero,
            0f,
            out var postCancelRots,
            out var postCancelAngVel,
            out var postCancelHipsDelta,
            out var postCancelHipsVel);

        float instantDelta = ComputeMaxJointAngleDeltaRad(preCancelRots, postCancelRots);
        _lastFinalLocalRotations = postCancelRots;
        _lastFinalJointAngularVel = postCancelAngVel;
        _lastFinalHipsDelta = postCancelHipsDelta;
        _lastFinalHipsVel = postCancelHipsVel;
        _pendingSkeletonInertialize = false;

        cancelCommand = new StageControlCommand(
            RequestId: $"cancel:{Interlocked.Increment(ref _controlSeq)}",
            PlayInstanceId: prevPlayInstId ?? string.Empty,
            WorkVersion: prevWorkId ?? string.Empty,
            MotionId: idleMotionId,
            StartTimeUs: _masterClockUs,
            Cancel: true);
        _controlHistory.Add(cancelCommand);

        var neutralPacket = new Gpu3DStatePacket
        {
            YawDeg = 0f,
            PitchDeg = 0f,
            Zoom = 1f,
            TargetY = 0f,
            SwayX = 0f,
            SwayZ = 0f,
            WingFlap = 0f,
            HoverBounce = poseAtCancel.RootPosition.Y,
            QuotaRatio = 1f,
            EnergyPulse = 0f,
            BlinkT = 0f,
            GazeX = 0f,
            GazeY = 0f,
            SmileDelta = 0f,
            BgArgb = 0,
            Flags = pushToBackend ? 4u : 0u // Visible only when active; ActiveMotion = 0
        };
        _lastStatePacket = neutralPacket;

        if (pushToBackend)
        {
            if (PushStateToBackendLocked(in neutralPacket))
                _backendPushCount++;
        }

        double latencyMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
        _cancelLatenciesMs.Add(latencyMs);

        return new StageCancelResult(
            HadActivePerformance: hadActive,
            CancelledWorkId: prevWorkId,
            CancelledPlayInstanceId: prevPlayInstId,
            Reason: reason,
            LatencyMs: latencyMs,
            InstantMaxJointAngleDeltaRad: instantDelta,
            ResultingFsmState: _fsm.CurrentState,
            CancelCommand: cancelCommand,
            ResidualAudioCleared: _activeAudioCueIds.Count == 0,
            ResidualTrailCleared: _activeBladeTrail01 == 0f && _activeVfxCueIds.Count == 0 && _activeWeapon == SummonWeaponKind.None,
            ResidualCameraOffsetCleared: _activeCameraShake == 0f && _lastStatePacket.YawDeg == 0f && _lastStatePacket.PitchDeg == 0f && !_effectiveLightingFlash,
            HasResidualEffectsOrAudio: HasResidualEffectsOrAudioLocked());
    }

    private (FiveLayerEvaluationResult FiveLayer, Quaternion[] FinalRots, Vector3 FinalHipsDelta, float MaxJointDelta)
        EvaluateRetargetedFiveLayerPoseLocked(
            MotionPose motionPose,
            string activeClipId,
            bool isDrawingBlade,
            SummonWeaponKind activeWeapon,
            NineTrackSample? timelineSample,
            StageDriverInput input,
            float dtSec,
            bool isTeleportOrSeek)
    {
        var raw = EvaluateRawFiveLayerPoseLocked(
            motionPose,
            activeClipId,
            isDrawingBlade,
            activeWeapon,
            timelineSample,
            input,
            dtSec,
            isTeleportOrSeek);

        var targetVel = new Vector3[SkeletonRestProfile.BoneCount];
        var targetHipsVel = Vector3.Zero;

        if (_pendingSkeletonInertialize && _hasPreviousFrame)
        {
            _skeletonInertializer.TransitionFrom(
                _lastFinalLocalRotations,
                _lastFinalJointAngularVel,
                _lastFinalHipsDelta,
                _lastFinalHipsVel,
                raw.FinalLocalRotations,
                targetVel,
                raw.HipsDeltaFromRestMeters,
                targetHipsVel,
                _pendingSkeletonHalfLifeSec > 1e-4f ? _pendingSkeletonHalfLifeSec : _options.ClipTransitionHalfLifeSec);
            _pendingSkeletonInertialize = false;
        }

        _skeletonInertializer.DecayAndApply(
            raw.FinalLocalRotations,
            targetVel,
            raw.HipsDeltaFromRestMeters,
            targetHipsVel,
            dtSec,
            out var finalRots,
            out var finalAngVel,
            out var finalHipsDelta,
            out var finalHipsVel);

        float maxDelta = _hasPreviousFrame
            ? ComputeMaxJointAngleDeltaRad(_lastFinalLocalRotations, finalRots)
            : 0f;

        if (_hasPreviousFrame && dtSec > 1e-5f)
        {
            float invDt = 1f / dtSec;
            for (int i = 0; i < SkeletonRestProfile.BoneCount; i++)
            {
                var dq = CriticallyDampedSpring.NormalizeSafe(
                    CriticallyDampedSpring.NormalizeSafe(finalRots[i]) *
                    Quaternion.Conjugate(CriticallyDampedSpring.NormalizeSafe(_lastFinalLocalRotations[i])));
                var w = CriticallyDampedSpring.ToRotationVector(dq) * invDt;
                float len = w.Length();
                if (len > MaxInitialAngularVelRadPerSec)
                    w *= MaxInitialAngularVelRadPerSec / len;
                finalAngVel[i] = w;
            }
            finalHipsVel = (finalHipsDelta - _lastFinalHipsDelta) * invDt;
        }

        _lastFinalLocalRotations = finalRots;
        _lastFinalJointAngularVel = finalAngVel;
        _lastFinalHipsDelta = finalHipsDelta;
        _lastFinalHipsVel = finalHipsVel;
        _hasPreviousFrame = true;

        return (raw, finalRots, finalHipsDelta, maxDelta);
    }

    private FiveLayerEvaluationResult EvaluateRawFiveLayerPoseLocked(
        MotionPose motionPose,
        string activeClipId,
        bool isDrawingBlade,
        SummonWeaponKind activeWeapon,
        NineTrackSample? timelineSample,
        StageDriverInput input,
        float dtSec,
        bool isTeleportOrSeek)
    {
        var targetProfile = _activeCharacter?.TargetSkeletonProfile ?? _canonicalSourceProfile;
        float hipScale = _activeCharacter?.RetargetHipHeightScale ?? 1.0f;

        // Retarget 15 primary motion bones from canonical source profile to target VRM skeleton rest axes.
        var dstLocalRots = (Quaternion[])targetProfile.RestLocalRotation.Clone();
        for (int i = 0; i < MotionPose.BoneCount; i++)
        {
            var bone = MotionPose.TrackedBones[i];
            int bi = (int)bone;
            if (!targetProfile.HasBone[bi]) continue;

            var normalizedDelta = MotionRetargetingService.ExtractNormalizedRestDelta(
                motionPose.Joints[i],
                _canonicalSourceProfile.RestParentGlobalRotation[bi],
                _canonicalSourceProfile.RestGlobalRotation[bi]);
            dstLocalRots[bi] = MotionRetargetingService.ApplyNormalizedRestDelta(
                normalizedDelta,
                targetProfile.RestParentGlobalRotation[bi],
                targetProfile.RestGlobalRotation[bi]);
        }

        var scaledHipsDelta = motionPose.RootPosition * hipScale;
        var baseMotion = new BaseMotionInput(
            ActiveClipId: activeClipId,
            LocalRotations: dstLocalRots,
            HipsDeltaFromRestMeters: new Vector3(0f, scaledHipsDelta.Y, 0f),
            RootProposals:
            [
                new RootMotionSourceProposal(
                    SourceId: activeClipId,
                    Priority: 10,
                    Weight01: 1f,
                    RootDisplacementMeters: new Vector3(scaledHipsDelta.X, 0f, scaledHipsDelta.Z),
                    IsPrimary: true)
            ]);

        float breathPhase = MathF.Sin((_masterClockUs / 1_000_000f) * MathF.PI * 2f / 2.4f);
        var emotionDeltas = new Dictionary<HumanoidBoneId, Quaternion>
        {
            [HumanoidBoneId.Chest] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, breathPhase * 0.025f),
            [HumanoidBoneId.RightShoulder] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, breathPhase * 0.015f)
        };
        var emotionInput = new EmotionPostureInput(
            AdditiveDeltaRotations: emotionDeltas,
            Mask: HumanoidBoneMask.UpperBody,
            BlendWeight01: 1f,
            IsDrawingBlade: isDrawingBlade,
            DrawBladeChestShoulderScale: 0.15f);

        var attentionInput = new AttentionInput(
            HeadYawRad: input.HeadYawRad,
            HeadPitchRad: input.HeadPitchRad,
            HeadRollRad: input.HeadRollRad,
            NeckShare01: 0.35f,
            Weight01: input.EnableAttention ? 1f : 0f,
            EyeGazeNormalized: new Vector2(Math.Clamp(input.GazeX, -1f, 1f), Math.Clamp(input.GazeY, -1f, 1f)),
            IsEnabled: input.EnableAttention || MathF.Abs(input.GazeX) > 1e-4f || MathF.Abs(input.GazeY) > 1e-4f);

        LimbContactTarget? leftFoot = null;
        LimbContactTarget? rightFoot = null;
        if (motionPose.FootContactL01 > 0.01f && targetProfile.HasBone[(int)HumanoidBoneId.LeftFoot])
        {
            var restL = targetProfile.RestGlobalPosition[(int)HumanoidBoneId.LeftFoot];
            leftFoot = new LimbContactTarget(
                HumanoidBoneId.LeftFoot,
                new Vector3(restL.X, 0f, restL.Z),
                Math.Clamp(motionPose.FootContactL01, 0f, 1f));
        }
        if (motionPose.FootContactR01 > 0.01f && targetProfile.HasBone[(int)HumanoidBoneId.RightFoot])
        {
            var restR = targetProfile.RestGlobalPosition[(int)HumanoidBoneId.RightFoot];
            rightFoot = new LimbContactTarget(
                HumanoidBoneId.RightFoot,
                new Vector3(restR.X, 0f, restR.Z),
                Math.Clamp(motionPose.FootContactR01, 0f, 1f));
        }

        SeatContactConstraint? seat = motionPose.SeatContact01 > 0.01f
            ? new SeatContactConstraint(
                new Vector3(0f, MathF.Max(0.15f, targetProfile.EffectiveHipHeightMeters - 0.34f * hipScale), -0.06f * hipScale),
                Math.Clamp(motionPose.SeatContact01, 0f, 1f))
            : null;

        WeaponGripConstraint? weaponGrip = activeWeapon != SummonWeaponKind.None
            ? new WeaponGripConstraint(
                Mode: WeaponGripMode.SingleHandRight,
                PrimaryHandLocalGripOffset: new Vector3(-0.06f, 0f, 0.02f),
                PrimaryHandLocalGripRotation: Quaternion.Identity,
                BladeTipLocalOffset: True3DSkeletonAnimator.WeaponTip(activeWeapon))
            : null;

        var contacts = new ContactConstraintsInput(
            LeftFoot: leftFoot,
            RightFoot: rightFoot,
            SeatEdge: seat,
            WeaponGrip: weaponGrip);

        SecondaryPhysicsInput? secondaryInput = _activeCharacter is { SecondaryChains.Count: > 0 }
            ? new SecondaryPhysicsInput(
                DeltaTimeSec: dtSec,
                Chains: _activeCharacter.SecondaryChains,
                IsTeleportOrSeek: isTeleportOrSeek,
                PreRollSteps: isTeleportOrSeek ? 4 : 0)
            : null;

        var faceInput = BuildFaceExpressionInput(timelineSample, input, _activeCharacter?.SupportedExpressionChannels);

        return _poseBlender.Evaluate(
            targetProfile,
            baseMotion,
            emotionInput,
            contacts,
            secondaryInput,
            faceInput,
            attentionInput);
    }

    // ==================== Helpers ====================

    private static (MotionPose Pose, MotionPoseVelocity Velocity) SampleClipPoseWithVelocity(string clipRef, float clipSec)
    {
        var p0 = SampleClipPose(clipRef, clipSec);
        var p1 = SampleClipPose(clipRef, clipSec + VelSampleEpsSec);
        float invDt = 1f / VelSampleEpsSec;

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
            var w = CriticallyDampedSpring.ToRotationVector(dq) * invDt;
            float len = w.Length();
            if (len > MaxInitialAngularVelRadPerSec)
                w *= MaxInitialAngularVelRadPerSec / len;
            vel.JointAngularVelocities[i] = w;
        }

        return (p0, vel);
    }

    private static MotionPose SampleClipPose(string clipRef, float clipSec)
    {
        string key = clipRef.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)
            ? clipRef["builtin:".Length..].Trim()
            : clipRef.Trim();

        if (VrmaVmdMotionLoader.BuiltinClips.TryGetValue(key, out var clip))
        {
            var pose = new MotionPose();
            var hipsTrack = clip.Tracks[(int)HumanoidBoneId.Hips];
            if (hipsTrack is not null)
            {
                var (_, hipsPos) = hipsTrack.Sample(clipSec, clip.Loop, clip.DurationSec);
                pose.RootPosition = hipsPos;
            }

            for (int i = 0; i < MotionPose.BoneCount; i++)
            {
                var bone = MotionPose.TrackedBones[i];
                var tr = clip.Tracks[(int)bone];
                pose.Joints[i] = tr is not null
                    ? CriticallyDampedSpring.NormalizeSafe(tr.Sample(clipSec, clip.Loop, clip.DurationSec).Rot)
                    : Quaternion.Identity;
            }

            float plantLock = 1f;
            if (clip.Plants.Length > 0)
            {
                MotionPlant cur = clip.Plants[0];
                for (int i = 0; i < clip.Plants.Length; i++)
                {
                    var p = clip.Plants[i];
                    if (clipSec < p.T && i > 0)
                    {
                        cur = MotionPlant.Blend(cur, p, PerformanceTimeline.Ease(cur.T, p.T, clipSec));
                        break;
                    }
                    cur = p;
                }
                plantLock = Math.Clamp(cur.Lock, 0f, 1f);
            }

            pose.FootContactL01 = plantLock;
            pose.FootContactR01 = plantLock;
            pose.WeaponDrawn01 = clip.IsCombatAction ? 1f : 0f;
            return pose;
        }

        if (BasicMotionCatalog.TryGetById(key, out var basicDef) && basicDef is not null)
            return MotionFsmInertializer.EvaluateProceduralReferencePose(basicDef.State, HoldSignPhase.None, clipSec);

        return MotionFsmInertializer.EvaluateProceduralReferencePose(BasicMotionState.Idle, HoldSignPhase.None, clipSec);
    }

    private static FaceExpressionInput BuildFaceExpressionInput(
        NineTrackSample? sample,
        StageDriverInput input,
        IReadOnlySet<string>? supportedChannels)
    {
        var framing = ShotFramingKind.Medium;
        if (sample?.ActiveCamera is { Framing: string f })
        {
            if (f.Contains("closeup", StringComparison.OrdinalIgnoreCase) || f.Contains("eye", StringComparison.OrdinalIgnoreCase))
                framing = ShotFramingKind.CloseUp;
            else if (f.Contains("wide", StringComparison.OrdinalIgnoreCase))
                framing = ShotFramingKind.Wide;
        }

        List<DirectorExpressionChannel>? directors = null;
        if (sample is { ActiveExpressions.Count: > 0 })
        {
            directors = new List<DirectorExpressionChannel>(sample.ActiveExpressions.Count);
            foreach (var ex in sample.ActiveExpressions)
            {
                var cat = CategorizeExpressionChannel(ex.Channel);
                directors.Add(new DirectorExpressionChannel(ex.Channel, cat, Math.Clamp(ex.Value, 0f, 1f), ex.BlendMode));
            }
        }

        var ambient = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (input.BlinkOverride01 > 1e-4f)
            ambient["blink"] = Math.Clamp(input.BlinkOverride01, 0f, 1f);
        if (input.SmileDelta > 1e-4f)
            ambient["joy"] = Math.Clamp(input.SmileDelta / 100f, 0f, 1f);

        return new FaceExpressionInput(
            Framing: framing,
            DirectorChannels: directors,
            AmbientChannels: ambient.Count > 0 ? ambient : null,
            SpeechLipSync: input.SpeechLipSync,
            SupportedChannels: supportedChannels);
    }

    private static ExpressionChannelCategory CategorizeExpressionChannel(string channel)
    {
        if (channel.Contains("blink", StringComparison.OrdinalIgnoreCase)) return ExpressionChannelCategory.Blink;
        if (channel.Contains("eye", StringComparison.OrdinalIgnoreCase)) return ExpressionChannelCategory.Eye;
        if (channel.Contains("brow", StringComparison.OrdinalIgnoreCase) || channel.Contains("brw", StringComparison.OrdinalIgnoreCase))
            return ExpressionChannelCategory.Brow;
        if (channel.Contains("mouth", StringComparison.OrdinalIgnoreCase) || channel.Contains("mth", StringComparison.OrdinalIgnoreCase)
            || channel.Equals("a", StringComparison.OrdinalIgnoreCase) || channel.Equals("o", StringComparison.OrdinalIgnoreCase))
            return ExpressionChannelCategory.Mouth;
        return ExpressionChannelCategory.Other;
    }

    private static Gpu3DStatePacket BuildStatePacket(
        NineTrackSample? sample,
        FiveLayerEvaluationResult fiveLayer,
        MotionPose pose,
        StageDriverInput input,
        bool hasActiveMotion,
        float camShake,
        bool lightFlash,
        long clockUs)
    {
        float yaw = sample?.ActiveCamera?.YawDeg ?? 0f;
        float pitch = sample?.ActiveCamera?.PitchDeg ?? 0f;
        float zoom = sample?.ActiveCamera?.Zoom ?? 1f;
        float targetY = sample?.ActiveCamera?.TargetY ?? 0f;

        if (camShake > 1e-4f)
        {
            float tSec = clockUs / 1_000_000f;
            yaw += MathF.Sin(tSec * 73f) * camShake * 2.5f;
            pitch += MathF.Cos(tSec * 89f) * camShake * 1.8f;
        }

        float blink = input.BlinkOverride01;
        if (fiveLayer.Face.FinalChannelWeights.TryGetValue("blink", out var dirBlink))
            blink = MathF.Max(blink, dirBlink);

        float smile = input.SmileDelta;
        if (fiveLayer.Face.FinalChannelWeights.TryGetValue("joy", out var joyW) && joyW > 0f)
            smile = MathF.Max(smile, joyW * 100f);

        float energy = input.EnergyPulse;
        if (lightFlash) energy = MathF.Max(energy, 1.0f);
        else if (sample is { ActiveVfx.Count: > 0 }) energy = MathF.Max(energy, 0.65f);

        float wingFlap = sample?.ActiveCamera?.Id == "shot_6_wings" ? 1.0f : (hasActiveMotion ? 0.35f : 0.08f);

        uint flags = 4u; // bit2 = Visible
        if (input.IsAiThinking) flags |= 1u;
        if (input.AutoSpin) flags |= 2u;
        if (hasActiveMotion) flags |= 8u;

        return new Gpu3DStatePacket
        {
            YawDeg = yaw,
            PitchDeg = pitch,
            Zoom = zoom,
            TargetY = targetY,
            SwayX = pose.RootPosition.X,
            SwayZ = pose.RootPosition.Z,
            WingFlap = wingFlap,
            HoverBounce = pose.RootPosition.Y,
            QuotaRatio = Math.Clamp(input.QuotaRatio, 0f, 1f),
            EnergyPulse = Math.Clamp(energy, 0f, 1.5f),
            BlinkT = Math.Clamp(blink, 0f, 1f),
            GazeX = fiveLayer.Face.EyeGazeNormalized.X,
            GazeY = fiveLayer.Face.EyeGazeNormalized.Y,
            SmileDelta = smile,
            BgArgb = input.BgArgb,
            Flags = flags
        };
    }

    private bool PushStateToBackendLocked(in Gpu3DStatePacket packet)
    {
        if (_router is not null)
        {
            return _router.TryPushState(in packet, out _);
        }

        if (_directBackend is { IsReady: true })
        {
            try
            {
                _directBackend.PushState(in packet);
                return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private bool CheckSuppressionLocked(StageDriverInput input, out StageRunState runState, out string? reason)
    {
        runState = StageRunState.S0Active;
        reason = null;

        if (_router is not null)
        {
            var snap = _router.GetStatusSnapshot();
            runState = snap.RunState;
            if (IsSuppressedByRouterSnapshot(snap, out reason))
                return true;
        }
        else if (_directBackend is StaticStageBackend sb && sb.RunState == StageRunState.S3Hibernated)
        {
            runState = StageRunState.S3Hibernated;
            reason = "backend_s3_hibernated";
            return true;
        }
        else if (_directBackend is LegacyD3D11StageBackend lb && lb.RunState == StageRunState.S3Hibernated)
        {
            runState = StageRunState.S3Hibernated;
            reason = "backend_s3_hibernated";
            return true;
        }
        else if (_directBackend is Companion2DStageBackendAdapter c2d && c2d.RunState == StageRunState.S3Hibernated)
        {
            runState = StageRunState.S3Hibernated;
            reason = "backend_s3_hibernated";
            return true;
        }

        if (input.IsMeetingModeOverride)
        {
            runState = StageRunState.S3Hibernated;
            reason = "meeting_mode";
            return true;
        }
        if (input.IsAntiCheatActiveOverride)
        {
            runState = StageRunState.S3Hibernated;
            reason = "anti_cheat_active";
            return true;
        }
        if (input.RunStateOverride == StageRunState.S3Hibernated)
        {
            runState = StageRunState.S3Hibernated;
            reason = "s3_hibernated";
            return true;
        }

        return false;
    }

    private static bool IsSuppressedByRouterSnapshot(StageRouterStatusSnapshot snap, out string? reason)
    {
        if (snap.IsAntiCheatActive)
        {
            reason = string.IsNullOrWhiteSpace(snap.AntiCheatReason) ? "anti_cheat_active" : snap.AntiCheatReason;
            return true;
        }
        if (snap.IsMeetingMode)
        {
            reason = "meeting_mode";
            return true;
        }
        if (snap.RunState == StageRunState.S3Hibernated)
        {
            reason = "s3_hibernated";
            return true;
        }
        if (snap.CompanionMode == CompanionMode.PureTool)
        {
            reason = "pure_tool_mode";
            return true;
        }
        if (snap.IsUserPaused)
        {
            reason = "user_paused";
            return true;
        }
        if (snap.IsSessionLocked)
        {
            reason = "session_locked";
            return true;
        }
        if (snap.IsDeviceLost)
        {
            reason = "device_lost";
            return true;
        }

        reason = null;
        return false;
    }

    private void HandleRouterStatusChanged(StageRouterStatusSnapshot snapshot)
    {
        StageControlCommand? cancelCmd = null;
        lock (_gate)
        {
            if (_disposed) return;

            if (IsSuppressedByRouterSnapshot(snapshot, out var reason))
            {
                _suppressedByGuard = true;
                _lastSuppressionReason = reason;
                if (_timelinePlayer is not null || _activeWork is not null || HasResidualEffectsOrAudioLocked())
                {
                    _ = CancelActivePerformanceLocked(reason ?? "router_s3_guard", pushToBackend: false, out var c);
                    cancelCmd = c;
                }
            }
            else
            {
                _suppressedByGuard = false;
                _lastSuppressionReason = null;
            }
        }

        if (cancelCmd is StageControlCommand cmd)
            NotifyControlCommand(cmd);
    }

    private StageFrameDispatchResult BuildSuppressedResultLocked(long deltaUs, StageRunState runState, string? reason)
    {
        ClearResidualChannelsLocked();
        var zeroPacket = new Gpu3DStatePacket { Zoom = 1f, Flags = 0u };
        var poseSnap = new StagePoseSnapshot(
            RootPositionMeters: Vector3.Zero,
            HipsDeltaFromRestMeters: _lastFinalHipsDelta,
            FinalLocalRotations: CloneRotations(_lastFinalLocalRotations),
            MaxJointAngleDeltaRad: 0f,
            HipHeightScale: _activeCharacter?.RetargetHipHeightScale ?? 1.0f,
            PrimaryBonesImmutableAfterLayer3: true,
            HeadNeckMergedInLayer2: false,
            FinalExpressionWeights: new Dictionary<string, float>(),
            EyeGazeNormalized: Vector2.Zero,
            WeaponWorldTransform: null,
            WeaponBladeTipWorldMeters: null,
            SecondaryChainCount: 0,
            SecondaryPhysicsWasReset: false);

        return new StageFrameDispatchResult(
            FrameIndex: _frameCount,
            ClockTimeUs: _masterClockUs,
            DeltaUs: deltaUs,
            WorkPositionUs: null,
            LocalMotionTimeUs: null,
            IsPerformanceActive: false,
            IsPerformanceCompleted: false,
            ActiveWorkId: null,
            PlayInstanceId: null,
            FsmState: _fsm.CurrentState,
            FsmPosture: _fsm.Posture,
            EffectiveRunState: runState,
            IsSuppressed: true,
            SuppressionReason: reason,
            BackendPushed: false,
            StatePacket: zeroPacket,
            PoseSnapshot: poseSnap,
            FiveLayerResult: null,
            TimelineSample: null,
            FiredEvents: Array.Empty<TimelineOneShotEvent>(),
            ActiveVfxCueIds: Array.Empty<string>(),
            ActiveAudioCueIds: Array.Empty<string>(),
            ActiveWeapon: SummonWeaponKind.None,
            ActiveBladeTrail01: 0f,
            CameraShakeIntensity: 0f,
            EffectiveLightingFlash: false,
            HasResidualEffectsOrAudio: false);
    }

    private void ClearResidualChannelsLocked()
    {
        _activeVfxCueIds = Array.Empty<string>();
        _activeAudioCueIds = Array.Empty<string>();
        _activeWeapon = SummonWeaponKind.None;
        _activeBladeTrail01 = 0f;
        _activeCameraShake = 0f;
        _effectiveLightingFlash = false;
    }

    private bool HasResidualEffectsOrAudioLocked() =>
        _activeVfxCueIds.Count > 0
        || _activeAudioCueIds.Count > 0
        || _activeBladeTrail01 > 1e-5f
        || _activeCameraShake > 1e-5f
        || _effectiveLightingFlash;

    private void ResetDigestLocked(NineTrackWork work)
    {
        _performanceFrameCount = 0;
        _digestDuplicateCount = 0;
        _digestWorkId = work.WorkId;
        _digestSchema = work.Schema;
        _digestDurationUs = work.DurationUs;
        _digestEvents.Clear();
        _digestMarkersUs.Clear();
        _digestSeenEventIds.Clear();
        _digestBuilder.Clear();
    }

    private void RecordDigestFrameLocked(
        long frameStartUs,
        long frameEndUs,
        long localMotionUs,
        NineTrackSample sample,
        IReadOnlyList<TimelineOneShotEvent> firedEvents)
    {
        int perfFrameIdx = _performanceFrameCount++;

        _digestBuilder
            .Append(perfFrameIdx).Append('|')
            .Append(frameStartUs).Append('|')
            .Append(frameEndUs).Append('|')
            .Append(localMotionUs).Append('|')
            .Append(sample.ActiveCamera?.Id ?? "-").Append('|')
            .Append(sample.ActiveMotions.Count > 0 ? sample.ActiveMotions[0].ClipRef : "-").Append('|')
            .Append(sample.ActiveWeapons.Count > 0 ? sample.ActiveWeapons[^1].WeaponKind.ToString() : "None").Append('|')
            .Append((int)Math.Round(sample.EffectiveCameraShake * 1000f)).Append('|')
            .Append(sample.EffectiveLightingFlash ? '1' : '0');

        for (int i = 0; i < firedEvents.Count; i++)
        {
            var ev = firedEvents[i];
            if (!_digestSeenEventIds.Add(ev.EventId))
                _digestDuplicateCount++;

            if (ev.EventType == "marker" && !string.IsNullOrEmpty(ev.MarkerName))
                _digestMarkersUs[ev.MarkerName] = ev.TimeUs;

            _digestEvents.Add(new StageDispatchedEventRecord(
                FrameIndex: perfFrameIdx,
                FrameStartUs: frameStartUs,
                FrameEndUs: frameEndUs,
                EventTimeUs: ev.TimeUs,
                Track: ev.Track,
                EventId: ev.EventId,
                EventType: ev.EventType,
                TargetRef: ev.TargetRef,
                Anchor: ev.Anchor,
                MarkerName: ev.MarkerName,
                IsAudio: ev.IsAudio));

            _digestBuilder
                .Append(';').Append(ev.EventId)
                .Append('@').Append(ev.TimeUs)
                .Append('#').Append((int)ev.Track)
                .Append('#').Append(ev.EventType)
                .Append('#').Append(ev.TargetRef);
        }

        _digestBuilder.Append('\n');
    }

    private void NotifyControlCommand(StageControlCommand cmd)
    {
        try { _options.OnControlCommandDispatched?.Invoke(cmd); } catch { }
    }

    private static long ResolveComboEndUs(int unlockedSteps) => unlockedSteps switch
    {
        <= 1 => DawnQComboStep1EndUs,
        2 => DawnQComboStep2EndUs,
        _ => DawnQComboDurationUs
    };

    private static bool VerifyPrimaryBonesUnchanged(SkeletonRestProfile profile, FiveLayerEvaluationResult eval)
    {
        var recheck = profile.EvaluateForwardKinematics(
            eval.FinalLocalRotations,
            eval.HipsDeltaFromRestMeters,
            eval.RootPositionMeters);
        for (int b = 0; b < SkeletonRestProfile.BoneCount; b++)
        {
            if (!profile.HasBone[b]) continue;
            if (Vector3.Distance(eval.FinalPrimaryWorldTransforms[b].Position, recheck[b].Position) > 1e-6f)
                return false;
            if (ComputeAccurateAngularDistanceRad(eval.FinalPrimaryWorldTransforms[b].Rotation, recheck[b].Rotation) > 1e-6f)
                return false;
        }
        return true;
    }

    private static Quaternion[] CloneRotations(Quaternion[] src)
    {
        var copy = new Quaternion[src.Length];
        Array.Copy(src, copy, src.Length);
        return copy;
    }

    private static string SanitizeIdentifier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "character";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '_')
                sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString().Trim('_') : "character";
    }

    private static (bool Passed, float MaxDriftMeters) RunBaselineRetargetCheck(
        SkeletonRestProfile sourceProfile,
        SkeletonRestProfile targetProfile)
    {
        var frames = new MotionPoseFrame[3];
        for (int i = 0; i < 3; i++)
            frames[i] = sourceProfile.CreateRestFrame(i * DefaultFrameDeltaUs);

        var res = MotionRetargetingService.RetargetSequence(
            sourceProfile,
            targetProfile,
            frames,
            new MotionSourceMetadata("procedural", MotionProvenanceKind.Procedural),
            new RetargetOptions
            {
                RootMode = MotionRootMode.InPlace,
                AutoDetectFootContacts = true,
                EnforceFootLockDuringStance = true,
                MaxDriftThresholdMeters = MotionRetargetingService.DefaultMaxFootDriftMeters
            });

        return (res.DriftReport.Passed, res.DriftReport.MaxDriftMeters);
    }

    private static IReadOnlyList<SecondaryChainConfig> ExtractSecondaryChains(VrmSkeletonData? skeleton, int maxChains)
    {
        if (skeleton is null || skeleton.SpringChains.Length == 0 || maxChains <= 0)
            return Array.Empty<SecondaryChainConfig>();

        // Reverse map glTF node index -> HumanoidBoneId for parent lookup.
        var nodeToHumanoid = new Dictionary<int, HumanoidBoneId>();
        for (int b = 0; b < Math.Min((int)HumanoidBoneId.Count, skeleton.HumanoidNodes.Length); b++)
        {
            int ni = skeleton.HumanoidNodes[b];
            if (ni >= 0) nodeToHumanoid[ni] = (HumanoidBoneId)b;
        }

        var result = new List<SecondaryChainConfig>(Math.Min(maxChains, skeleton.SpringChains.Length));
        for (int c = 0; c < skeleton.SpringChains.Length && result.Count < maxChains; c++)
        {
            var chain = skeleton.SpringChains[c];
            if (chain.NodeIndices.Length == 0) continue;

            var attachBone = chain.IsSkirt ? HumanoidBoneId.Hips : HumanoidBoneId.Head;
            int walk = chain.NodeIndices[0];
            int guard = 0;
            while (walk >= 0 && walk < skeleton.ParentIndices.Length && guard++ < 64)
            {
                if (nodeToHumanoid.TryGetValue(walk, out var found))
                {
                    attachBone = found;
                    break;
                }
                walk = skeleton.ParentIndices[walk];
            }

            Vector3 gravDir = chain.GravityDir.LengthSquared() > 1e-6f
                ? Vector3.Normalize(chain.GravityDir)
                : -Vector3.UnitY;

            string suffix = string.IsNullOrWhiteSpace(chain.Comment)
                ? attachBone.ToString().ToLowerInvariant()
                : SanitizeIdentifier(chain.Comment);
            result.Add(new SecondaryChainConfig(
                ChainId: $"spring_{c}_{suffix}",
                AttachBone: attachBone,
                AttachLocalOffset: new Vector3(0f, -0.02f, chain.IsSkirt ? 0.06f : -0.04f),
                RestDirectionLocal: gravDir,
                SegmentLengthMeters: chain.IsSkirt ? 0.28f : 0.20f,
                Stiffness: 12f + Math.Clamp(chain.Stiffness, 0f, 4f) * 20f,
                Damping: 6f + Math.Clamp(chain.DragForce, 0f, 1f) * 12f,
                Gravity: gravDir * (9.81f * Math.Clamp(0.25f + chain.GravityPower, 0.2f, 2f))));
        }

        return result;
    }

    private static IReadOnlySet<string> BuildSupportedExpressionChannelSet(
        CharacterCapabilityReport report,
        LoadedExternalModel loaded)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ch in report.Expression.MappedChannels)
            if (!string.IsNullOrWhiteSpace(ch)) set.Add(ch);
        foreach (var g in report.Expression.VrmExpressionGroups)
        {
            if (!string.IsNullOrWhiteSpace(g.Name)) set.Add(g.Name);
            if (!string.IsNullOrWhiteSpace(g.PresetName)) set.Add(g.PresetName);
        }
        foreach (var key in loaded.SemanticMorphs.Keys)
            if (!string.IsNullOrWhiteSpace(key)) set.Add(key);
        return set;
    }

    private static IReadOnlyList<string> BuildDegradationStrategies(
        CharacterCapabilityReport report,
        VrmBoneWeightAudit? audit,
        int springChainCount)
    {
        var list = new List<string>();
        if (!report.Humanoid.Passed)
            list.Add("static_prop_fallback: 未通过人形骨骼校验，降级为静态造型模式。");
        if (audit is { HasWeightedOverflow: true })
            list.Add($"gpu_bone_palette_fold: 实权骨溢出 {audit.OverflowedWeightedJointCount} 个，折叠至最近祖先或切换 >128 骨后端。");
        if (!report.Expression.Passed)
            list.Add("expression_subtitle_nod_fallback: 缺少可用表情，降级为字幕与点头/摇头表达。");
        else if (!report.Expression.HasLipSync)
            list.Add("lipsync_subtitle_fallback: 缺少口型通道，语音口型降级为字幕显示。");
        if (!report.FineFaceCapture.Passed)
            list.Add($"arkit52_degraded_map: 52 通道精细面捕降级映射（exact={report.FineFaceCapture.ExactSupportedCount}, fallback={report.FineFaceCapture.DegradedFallbackCount}, unsupported={report.FineFaceCapture.UnsupportedCount}）。");
        if (springChainCount == 0)
            list.Add("secondary_physics_static: 未检测到 VRM SpringBone 链，次级物理保持静态。");
        if (report.Humanoid.Passed && !report.Humanoid.HasEyeBones)
            list.Add("eye_gaze_head_fallback: 未映射眼球骨骼，视线注意力由头颈骨骼兜底。");
        return list;
    }

    private static bool TryExtractValidatedNineTrackWork(byte[] packageBytes, out NineTrackWork? work, out string error)
    {
        work = null;
        error = string.Empty;

        try
        {
            using var ms = new MemoryStream(packageBytes, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
            var entry = zip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/'), SkillPackageValidator.ManifestFileName, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                error = "归档缺少 manifest.json。";
                return false;
            }

            string json;
            using (var sr = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                json = sr.ReadToEnd();

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string schema = TryReadString(root, "schema") ?? NineTrackWork.CurrentSchema;
            string workId = TryReadString(root, "workId") ?? TryReadString(root, "skillId") ?? "forge_work";
            string title = TryReadString(root, "title") ?? workId;
            string characterId = TryReadString(root, "characterId") ?? "dawn";
            if (!TryReadInt64(root, "durationUs", out long durationUs) || durationUs <= 0)
            {
                error = "manifest.json 缺少有效的 durationUs。";
                return false;
            }

            var markers = new Dictionary<string, long>(StringComparer.Ordinal);
            if (TryGetPropCI(root, "markersUs", out var markersEl) || TryGetPropCI(root, "markers", out markersEl))
            {
                if (markersEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in markersEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt64(out long mUs))
                            markers[prop.Name] = mUs;
                    }
                }
            }

            var tracksEl = TryGetPropCI(root, "tracks", out var nestedTracks) && nestedTracks.ValueKind == JsonValueKind.Object
                ? nestedTracks
                : root;

            var motion = DeserializeTrackList<MotionTrackClip>(tracksEl, "motion");
            var expression = DeserializeTrackList<ExpressionTrackSegment>(tracksEl, "expression");
            var weapon = DeserializeTrackList<WeaponTrackSegment>(tracksEl, "weapon");
            var vfx = DeserializeTrackList<VfxTrackCue>(tracksEl, "vfx");
            var camera = DeserializeTrackList<CameraTrackSegment>(tracksEl, "camera");
            var lighting = DeserializeTrackList<LightingTrackSegment>(tracksEl, "lighting");
            var time = DeserializeTrackList<TimeTrackSegment>(tracksEl, "time");
            var desktop = DeserializeTrackList<DesktopInteractionSegment>(tracksEl, "desktopInteraction");
            var audio = DeserializeTrackList<AudioTrackCue>(tracksEl, "audio");

            work = new NineTrackWork(
                Schema: schema,
                WorkId: workId,
                Title: title,
                CharacterId: characterId,
                DurationUs: durationUs,
                MarkersUs: markers,
                Motion: motion,
                Expression: expression,
                Weapon: weapon,
                Vfx: vfx,
                Camera: camera,
                Lighting: lighting,
                Time: time,
                DesktopInteraction: desktop,
                Audio: audio,
                IsReadOnlyUpgrade: false);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static IReadOnlyList<T> DeserializeTrackList<T>(JsonElement container, string propName)
    {
        if (!TryGetPropCI(container, propName, out var el) || el.ValueKind != JsonValueKind.Array)
            return Array.Empty<T>();
        return el.Deserialize<T[]>(PackageManifestJsonOpts) ?? Array.Empty<T>();
    }

    private static bool TryGetPropCI(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in obj.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? TryReadString(JsonElement obj, string name) =>
        TryGetPropCI(obj, name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool TryReadInt64(JsonElement obj, string name, out long value)
    {
        if (TryGetPropCI(obj, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value))
            return true;
        value = 0;
        return false;
    }

    /// <summary>
    /// Full 54-bone double-precision critically damped spring-damper inertializer guaranteeing exact
    /// C0/C1 continuity (<c>&lt; 1e-6 rad</c> at <c>dt = 0</c>) across arbitrary cancel/clip transitions.
    /// </summary>
    private sealed class FullSkeletonInertializer
    {
        private const double ExactHalfLifeOmegaFactor = 1.6783469900166605;

        private readonly double[] _offRx = new double[SkeletonRestProfile.BoneCount];
        private readonly double[] _offRy = new double[SkeletonRestProfile.BoneCount];
        private readonly double[] _offRz = new double[SkeletonRestProfile.BoneCount];
        private readonly double[] _offVx = new double[SkeletonRestProfile.BoneCount];
        private readonly double[] _offVy = new double[SkeletonRestProfile.BoneCount];
        private readonly double[] _offVz = new double[SkeletonRestProfile.BoneCount];
        private Vector3 _offHips;
        private Vector3 _offHipsVel;
        private double _halfLifeSec = 0.08;
        private bool _hasActiveOffset;

        public void Reset()
        {
            Array.Clear(_offRx);
            Array.Clear(_offRy);
            Array.Clear(_offRz);
            Array.Clear(_offVx);
            Array.Clear(_offVy);
            Array.Clear(_offVz);
            _offHips = Vector3.Zero;
            _offHipsVel = Vector3.Zero;
            _hasActiveOffset = false;
        }

        public void TransitionFrom(
            Quaternion[] currentOutput,
            Vector3[] currentAngVel,
            Vector3 currentHipsDelta,
            Vector3 currentHipsVel,
            Quaternion[] newTarget,
            Vector3[] newTargetAngVel,
            Vector3 newTargetHipsDelta,
            Vector3 newTargetHipsVel,
            float halfLifeSec)
        {
            _halfLifeSec = Math.Max(1e-4, halfLifeSec);
            _offHips = currentHipsDelta - newTargetHipsDelta;
            _offHipsVel = currentHipsVel - newTargetHipsVel;

            bool any = _offHips.LengthSquared() > 1e-12f || _offHipsVel.LengthSquared() > 1e-12f;

            for (int i = 0; i < SkeletonRestProfile.BoneCount; i++)
            {
                var cur = CriticallyDampedSpring.NormalizeSafe(currentOutput[i]);
                var tgt = CriticallyDampedSpring.NormalizeSafe(newTarget[i]);

                // Double-precision relative quaternion: rel = cur * conj(tgt)
                double cw = cur.W, cx = cur.X, cy = cur.Y, cz = cur.Z;
                double tw = tgt.W, tx = -tgt.X, ty = -tgt.Y, tz = -tgt.Z;

                double rw = cw * tw - cx * tx - cy * ty - cz * tz;
                double rx = cw * tx + cx * tw + cy * tz - cz * ty;
                double ry = cw * ty - cx * tz + cy * tw + cz * tx;
                double rz = cw * tz + cx * ty - cy * tx + cz * tw;

                double norm = Math.Sqrt(rw * rw + rx * rx + ry * ry + rz * rz);
                if (norm > 1e-12)
                {
                    rw /= norm; rx /= norm; ry /= norm; rz /= norm;
                }
                else
                {
                    rw = 1.0; rx = ry = rz = 0.0;
                }

                if (rw < 0.0)
                {
                    rw = -rw; rx = -rx; ry = -ry; rz = -rz;
                }

                double vLen = Math.Sqrt(rx * rx + ry * ry + rz * rz);
                double scale = vLen < 1e-10 ? 2.0 : (2.0 * Math.Atan2(vLen, rw) / vLen);

                _offRx[i] = rx * scale;
                _offRy[i] = ry * scale;
                _offRz[i] = rz * scale;

                var dv = currentAngVel[i] - newTargetAngVel[i];
                float dvLen = dv.Length();
                if (dvLen > MaxInitialAngularVelRadPerSec)
                    dv *= MaxInitialAngularVelRadPerSec / dvLen;

                _offVx[i] = dv.X;
                _offVy[i] = dv.Y;
                _offVz[i] = dv.Z;

                if (!any && (vLen > 1e-10 || dvLen > 1e-6f))
                    any = true;
            }

            _hasActiveOffset = any;
        }

        public void DecayAndApply(
            Quaternion[] target,
            Vector3[] targetAngVel,
            Vector3 targetHipsDelta,
            Vector3 targetHipsVel,
            float dtSec,
            out Quaternion[] output,
            out Vector3[] outputAngVel,
            out Vector3 outputHipsDelta,
            out Vector3 outputHipsVel)
        {
            output = new Quaternion[SkeletonRestProfile.BoneCount];
            outputAngVel = new Vector3[SkeletonRestProfile.BoneCount];

            if (!_hasActiveOffset)
            {
                Array.Copy(target, output, SkeletonRestProfile.BoneCount);
                Array.Copy(targetAngVel, outputAngVel, SkeletonRestProfile.BoneCount);
                outputHipsDelta = targetHipsDelta;
                outputHipsVel = targetHipsVel;
                return;
            }

            if (dtSec > 0f)
            {
                CriticallyDampedSpring.Decay(ref _offHips, ref _offHipsVel, (float)_halfLifeSec, dtSec);

                double w = ExactHalfLifeOmegaFactor / _halfLifeSec;
                double dt = dtSec;
                double e = Math.Exp(-w * dt);
                double wdt = w * dt;

                double maxMagSq = _offHips.LengthSquared() + _offHipsVel.LengthSquared();
                for (int i = 0; i < SkeletonRestProfile.BoneCount; i++)
                {
                    DecayScalar(ref _offRx[i], ref _offVx[i], w, dt, e, wdt);
                    DecayScalar(ref _offRy[i], ref _offVy[i], w, dt, e, wdt);
                    DecayScalar(ref _offRz[i], ref _offVz[i], w, dt, e, wdt);

                    double m2 = _offRx[i] * _offRx[i] + _offRy[i] * _offRy[i] + _offRz[i] * _offRz[i]
                              + _offVx[i] * _offVx[i] + _offVy[i] * _offVy[i] + _offVz[i] * _offVz[i];
                    if (m2 > maxMagSq) maxMagSq = m2;
                }

                if (maxMagSq < 1e-14)
                {
                    Reset();
                    Array.Copy(target, output, SkeletonRestProfile.BoneCount);
                    Array.Copy(targetAngVel, outputAngVel, SkeletonRestProfile.BoneCount);
                    outputHipsDelta = targetHipsDelta;
                    outputHipsVel = targetHipsVel;
                    return;
                }
            }

            outputHipsDelta = targetHipsDelta + _offHips;
            outputHipsVel = targetHipsVel + _offHipsVel;

            for (int i = 0; i < SkeletonRestProfile.BoneCount; i++)
            {
                double ox = _offRx[i], oy = _offRy[i], oz = _offRz[i];
                double angle = Math.Sqrt(ox * ox + oy * oy + oz * oz);
                double qw, qx, qy, qz;
                if (angle < 1e-10)
                {
                    qw = 1.0; qx = 0.5 * ox; qy = 0.5 * oy; qz = 0.5 * oz;
                }
                else
                {
                    double half = 0.5 * angle;
                    double s = Math.Sin(half) / angle;
                    qw = Math.Cos(half); qx = ox * s; qy = oy * s; qz = oz * s;
                }

                var tgt = CriticallyDampedSpring.NormalizeSafe(target[i]);
                double tw = tgt.W, tx = tgt.X, ty = tgt.Y, tz = tgt.Z;

                double ow = qw * tw - qx * tx - qy * ty - qz * tz;
                double outX = qw * tx + qx * tw + qy * tz - qz * ty;
                double outY = qw * ty - qx * tz + qy * tw + qz * tx;
                double outZ = qw * tz + qx * ty - qy * tx + qz * tw;

                double n = Math.Sqrt(ow * ow + outX * outX + outY * outY + outZ * outZ);
                if (n > 1e-12)
                    output[i] = new Quaternion((float)(outX / n), (float)(outY / n), (float)(outZ / n), (float)(ow / n));
                else
                    output[i] = Quaternion.Identity;

                outputAngVel[i] = targetAngVel[i] + new Vector3((float)_offVx[i], (float)_offVy[i], (float)_offVz[i]);
            }
        }

        private static void DecayScalar(ref double x, ref double v, double w, double dt, double e, double wdt)
        {
            double j1 = v + x * w;
            x = e * (x + j1 * dt);
            v = e * (v - j1 * wdt);
        }
    }
}
