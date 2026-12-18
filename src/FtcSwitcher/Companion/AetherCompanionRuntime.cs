using System.Drawing;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FtcSwitcher.Agents;
using FtcSwitcher.Extensions;
using FtcSwitcher.Memory;
using FtcSwitcher.True3D;
using FtcSwitcher.Voice;

namespace FtcSwitcher.Companion;

/// <summary>
/// Optional configuration &amp; testable dependency injection container for <see cref="AetherCompanionRuntime"/>.
/// Default construction (<c>new AetherCompanionRuntime()</c>) guarantees safe cold start in
/// <see cref="CompanionMode.PureTool"/> with zero GPU stage startup, zero OTLP listening,
/// zero screen capture, zero microphone voice, zero local LLM network calls, and all ecosystem levers OFF.
/// </summary>
internal sealed record AetherCompanionRuntimeOptions(
    CompanionMode? InitialMode = null,
    CompanionExplicitConsents InitialConsents = default,
    bool InitialRemoteControlEnabled = false,
    Func<DateTime>? UtcNow = null,
    IVoiceClock? VoiceClock = null,
    string? MemoryStorageDirectory = null,
    MemoryGovernancePolicy? InitialMemoryPolicy = null,
    string? BiTemporalGraphFilePath = null,
    string? GitRepoPath = null,
    string? GitRepoAlias = null,
    StageBackendRouterOptions? StageRouterOptions = null,
    AcpAdapterOptions? AcpOptions = null,
    IDesktopWindowSnapshotProvider? SessionWindowSnapshotProvider = null,
    IWindowWatchProbe? WindowWatchProbe = null,
    WatchCapturerFactory? WindowWatchCapturerFactory = null,
    IEnumerable<string>? WindowWatchAllowedProcesses = null,
    IEnumerable<string>? WindowWatchExtraSensitiveTokens = null,
    Func<int, CancellationToken, SmtcMediaSnapshot?>? SmtcProbeOverride = null,
    VoiceSessionOptions? VoiceOptions = null,
    VoiceHardwareProfile? VoiceHardwareProfile = null,
    VoiceModelInventory? VoiceModelInventory = null,
    LocalLlamaSidecarOptions? LocalLlmOptions = null,
    HttpMessageHandler? LocalLlmHttpHandler = null,
    IReadOnlyList<string>? AllowedSkillIds = null,
    IReadOnlyList<string>? AllowedEmotions = null,
    SkillAssetCatalog? SkillAssetCatalog = null,
    EcosystemLeversConfig? InitialEcosystemLevers = null,
    IDesktopLayerProbe? DesktopLayerProbe = null,
    IntPtr StageWindowHandle = default,
    bool AutoRecordWorkspaceEventsToMemory = false,
    Action? OnHideAllTopMostWindows = null,
    Action<string>? OnStopCaptureRequested = null,
    Action? OnStopVoicePlaybackRequested = null)
{
    public static AetherCompanionRuntimeOptions Default { get; } = new();
}

internal sealed record CompanionModeSwitchResult(
    bool Succeeded,
    CompanionMode PreviousMode,
    CompanionMode CurrentMode,
    CompanionExplicitConsents EffectiveConsents,
    StageRunStateDecision StageDecision,
    IReadOnlyDictionary<CompanionCapability, CapabilityDecision> CapabilityMatrix,
    bool RemoteControlEnabled,
    bool StoppedHighSensitivitySubsystems,
    string Summary);

internal sealed record MeetingModeTransitionResult(
    bool IsMeetingModeActive,
    MeetingModeSnapshot MeetingSnapshot,
    MeetingExitSummary? ExitSummary,
    StageRunState StageRunState,
    bool IsTopMostHidden,
    WindowWatchState WindowWatchState,
    VoiceSessionState VoiceState,
    DesktopLayerState DesktopLayerState,
    Spout2ShareDecision Spout2Decision,
    bool RemoteControlEnabled,
    string Summary);

internal sealed record AntiCheatLinkageResult(
    AntiCheatGuardDecision Decision,
    bool IsAntiCheatActive,
    StageRunState StageRunState,
    bool IsTopMostHidden,
    WindowWatchState WindowWatchState,
    VoiceSessionState VoiceState,
    DesktopLayerState DesktopLayerState,
    Spout2ShareDecision Spout2Decision,
    bool RemoteControlEnabled,
    string Summary);

internal sealed record CompanionOrchestrationResult(
    bool Succeeded,
    string SourceChannel,
    int ParsedEventCount,
    int IngestedEventCount,
    int DuplicateOrStaleCount,
    bool IsSuppressed,
    string? SuppressionReason,
    bool RequiresManualApproval,
    bool AutoApprovalBlocked,
    bool CanAutoApprove,
    CompanionTaskEvent? PrimaryEvent,
    CompanionAggregatedSnapshot AggregatedSnapshot,
    ConstrainedDecisionResult? ReactionDecision,
    bool ShouldEmitBubble,
    bool ShouldTriggerStageAnimation,
    bool ShouldTriggerVoice,
    SessionLocateResult? SessionTarget,
    string? RecordedMemoryEntryId,
    string? RecordedBiTemporalEdgeId,
    IReadOnlyList<CompanionTaskEvent> AcceptedEvents,
    string? DiagnosticMessage);

internal sealed record GovernedMemoryWriteRequest(
    MemoryTier Tier,
    string Title,
    string Content,
    string? Id = null,
    string? Subject = null,
    string? Predicate = null,
    string? Object = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyDictionary<string, string>? Metadata = null,
    string? WorkspaceAlias = null,
    bool Syncable = true,
    bool WriteToBiTemporalGraph = true,
    double Confidence = 0.85,
    double Salience = 0.80);

internal sealed record GovernedMemoryWriteResult(
    bool Succeeded,
    bool WrittenToMemoryStore,
    bool WrittenToBiTemporalGraph,
    MemoryGovernanceError StoreError,
    BiTemporalGraphError GraphError,
    MemoryEntry? MemoryEntry,
    BiTemporalEdge? BiTemporalEdge,
    string Message);

internal sealed record AetherCompanionRuntimeSnapshot(
    CompanionMode Mode,
    CompanionExplicitConsents Consents,
    StageBackendRoute ActiveStageRoute,
    StageBackendKind ActiveStageBackendKind,
    StageRunState StageRunState,
    StageQualityTier StageQualityTier,
    bool IsStageBackendReady,
    bool IsTopMostHidden,
    bool IsMeetingModeActive,
    bool IsAntiCheatActive,
    string? AntiCheatReason,
    bool RemoteControlEnabled,
    bool IsOtlpRunning,
    int OtlpBoundPort,
    bool IsGitWatcherAttached,
    bool IsGitWatcherRunning,
    bool IsSmtcEnabled,
    bool IsWindowWatchEnabled,
    bool IsWindowWatchAuthorized,
    bool IsWindowWatchCapturing,
    WindowWatchState WindowWatchState,
    bool IsVoiceEnabled,
    bool IsVoiceRecording,
    VoiceSessionState VoiceState,
    bool IsLocalLlmEnabled,
    EcosystemLeversConfig EcosystemLevers,
    DesktopLayerState DesktopLayerState,
    Spout2ShareDecision LastSpout2Decision,
    long EventsProcessedCount,
    long EventsIngestedCount,
    long EventsDuplicateCount,
    long EventsSuppressedCount,
    long BlockedAutoApprovalCount,
    int MemorySessionCount,
    int MemoryWorkspaceCount,
    int MemoryLongTermCount,
    int MemoryTotalCount,
    int BiTemporalEdgeCount,
    int BiTemporalTombstoneCount,
    CompanionAggregatedSnapshot AggregatedTaskSnapshot,
    MeetingExitSummary? LastMeetingExitSummary,
    bool IsDisposed,
    DateTime CapturedUtc);

/// <summary>
/// Single-source-of-truth runtime orchestrator unifying Project AETHER P4/P5/P6 subsystems:
/// stage backend routing, multi-source read-only agent ingestion (Codex/Claude/Antigravity Hook + ACP),
/// meeting/anti-cheat atomic silence linkage, single-window watch guard, voice state machine,
/// three-tier memory + bi-temporal graph + work-rule safety guard, GBNF constrained decoder
/// (default-OFF zero-network rule-tree fallback), and ecosystem levers.
/// </summary>
internal sealed class AetherCompanionRuntime : IDisposable
{
    public static readonly IReadOnlyList<string> DefaultAllowedSkillIds =
    [
        "alert_ping",
        "attention_wave",
        "idle_nod",
        "dawn_slash",
        "cheer_jump",
        "victory_bow",
        "encourage_pat",
        "shield_guard",
        "calm_breath",
        "relief_sigh",
        "quota_notice",
        "wave_hello"
    ];

    public static readonly IReadOnlyList<string> DefaultAllowedEmotions =
    [
        "alert",
        "focused",
        "calm",
        "happy",
        "proud",
        "excited",
        "concerned",
        "relieved",
        "warm",
        "neutral"
    ];

    private const int MaxHookDedupEntries = 1024;

    private static readonly HashSet<string> ForbiddenAcpWriteMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "session/approve_permission",
        "session/allow_permission",
        "session/grant_permission",
        "permission/approve",
        "permission/allow",
        "permission/grant",
        "agent/auto_approve",
        "tools/execute",
        "tool/execute",
        "shell/exec"
    };

    private static readonly HashSet<string> AutoApproveDirectiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "autoApprove",
        "auto_approve",
        "autoExecute",
        "auto_execute",
        "approveOnBehalf",
        "approve_on_behalf",
        "bypassApproval",
        "bypass_approval",
        "forceApprove",
        "force_approve"
    };

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly Func<DateTimeOffset> _utcNowOffset;
    private readonly StageBackendRouter _stageRouter;
    private readonly CompanionEventAggregator _eventAggregator;
    private readonly LocalOtlpEventReceiver _otlpReceiver;
    private readonly SmtcMediaMonitor _smtcMonitor;
    private readonly AcpProtocolAdapter _acpAdapter;
    private readonly AgentSessionLocator _sessionLocator;
    private readonly CompanionWindowWatchGuard _windowWatchGuard;
    private readonly SkillAssetCatalog _skillAssetCatalog;
    private readonly VoiceSessionController _voiceController;
    private readonly VoiceHardwareProfile? _voiceHardwareProfile;
    private readonly VoiceModelInventory? _voiceModelInventory;
    private readonly MemoryTierGovernanceStore _memoryStore;
    private readonly WorkRuleGuard _workRuleGuard;
    private readonly BiTemporalMemoryGraph _biTemporalGraph;
    private readonly LocalLlamaConstrainedClient _localLlmClient;
    private readonly EcosystemLeversController _ecosystemLevers;
    private readonly IReadOnlyList<string> _allowedSkillIds;
    private readonly IReadOnlyList<string> _allowedEmotions;
    private readonly bool _autoRecordWorkspaceEventsToMemory;
    private readonly Action? _externalHideAllTopMostWindows;
    private readonly Action<string>? _externalStopCaptureRequested;
    private readonly Action? _externalStopVoicePlaybackRequested;

    private readonly HashSet<string> _seenHookHashes = new(StringComparer.Ordinal);
    private readonly Queue<string> _hookHashOrder = new();
    private readonly Dictionary<string, int> _consecutiveFailuresBySession = new(StringComparer.OrdinalIgnoreCase);

    private GitRepoActivityWatcher? _gitWatcher;
    private CompanionExplicitConsents _consents;
    private IntPtr _stageWindowHandle;
    private DesktopLayerMode _preferredDesktopLayerMode = DesktopLayerMode.Hidden;
    private Spout2ShareDecision _lastSpout2Decision;
    private MeetingExitSummary? _lastMeetingExitSummary;
    private bool _isSynchronizingSilence;
    private bool _isSwitchingMode;

    private long _hookSeqCounter;
    private long _eventsProcessedCount;
    private long _eventsIngestedCount;
    private long _eventsDuplicateCount;
    private long _eventsSuppressedCount;
    private long _blockedAutoApprovalCount;
    private int _disposedFlag;

    public AetherCompanionRuntime(AetherCompanionRuntimeOptions? options = null)
    {
        var opt = options ?? AetherCompanionRuntimeOptions.Default;

        _utcNow = opt.UtcNow ?? opt.StageRouterOptions?.UtcNow ?? (() => DateTime.UtcNow);
        _utcNowOffset = () => new DateTimeOffset(DateTime.SpecifyKind(_utcNow(), DateTimeKind.Utc));

        _externalHideAllTopMostWindows = opt.OnHideAllTopMostWindows;
        _externalStopCaptureRequested = opt.OnStopCaptureRequested;
        _externalStopVoicePlaybackRequested = opt.OnStopVoicePlaybackRequested;
        _stageWindowHandle = opt.StageWindowHandle;
        _autoRecordWorkspaceEventsToMemory = opt.AutoRecordWorkspaceEventsToMemory;

        var initialMode = opt.InitialMode
            ?? opt.StageRouterOptions?.InitialCompanionMode
            ?? CompanionMode.PureTool;
        bool initialRemote = opt.InitialRemoteControlEnabled
            || (opt.StageRouterOptions?.InitialRemoteControlEnabled ?? false);
        _consents = opt.InitialConsents;

        // 1. Stage backend router (safe PureTool cold start => zero GPU backend spawned)
        var baseRouterOpts = opt.StageRouterOptions ?? StageBackendRouterOptions.Default;
        var routerOpts = baseRouterOpts with
        {
            InitialCompanionMode = initialMode,
            InitialRemoteControlEnabled = initialRemote,
            UtcNow = _utcNow,
            OnHideAllTopMostWindows = () => InvokeHideAllTopMostHooks(baseRouterOpts.OnHideAllTopMostWindows),
            OnStopCaptureRequested = reason => InvokeStopCaptureHooks(reason, baseRouterOpts.OnStopCaptureRequested)
        };
        _stageRouter = new StageBackendRouter(routerOpts);

        // 2. Zero-intrusion multi-source event pipeline (all network/file listeners default OFF)
        _eventAggregator = new CompanionEventAggregator();
        _otlpReceiver = new LocalOtlpEventReceiver(_eventAggregator, _utcNow);
        _acpAdapter = new AcpProtocolAdapter(_eventAggregator, opt.AcpOptions, _utcNow);
        _sessionLocator = new AgentSessionLocator(opt.SessionWindowSnapshotProvider);

        if (!string.IsNullOrWhiteSpace(opt.GitRepoPath))
        {
            _gitWatcher = new GitRepoActivityWatcher(opt.GitRepoPath, repoAlias: opt.GitRepoAlias, utcNow: _utcNow);
        }

        _smtcMonitor = opt.SmtcProbeOverride is not null
            ? new SmtcMediaMonitor(opt.SmtcProbeOverride, utcNow: _utcNow)
            : new SmtcMediaMonitor(utcNow: _utcNow);
        if (initialMode == CompanionMode.PureTool)
        {
            _smtcMonitor.IsEnabled = false;
        }

        // 3. Single-window watch guard & AI skill draft asset catalog (default OFF)
        _windowWatchGuard = new CompanionWindowWatchGuard(
            probe: opt.WindowWatchProbe,
            capturerFactory: opt.WindowWatchCapturerFactory,
            utcNow: _utcNow,
            allowedProcessNames: opt.WindowWatchAllowedProcesses,
            extraSensitiveTokens: opt.WindowWatchExtraSensitiveTokens);
        _skillAssetCatalog = opt.SkillAssetCatalog ?? new SkillAssetCatalog();

        // 4. Voice controller (default Disabled, PTT preferred, never auto-records)
        _voiceController = new VoiceSessionController(
            options: opt.VoiceOptions,
            clock: opt.VoiceClock,
            onStopPlaybackRequested: () =>
            {
                try { _externalStopVoicePlaybackRequested?.Invoke(); } catch { }
            });
        _voiceHardwareProfile = opt.VoiceHardwareProfile;
        _voiceModelInventory = opt.VoiceModelInventory;

        // 5. Three-tier memory, bi-temporal knowledge graph, and work-rule safety guard
        _memoryStore = new MemoryTierGovernanceStore(
            storageDirectory: opt.MemoryStorageDirectory,
            initialPolicy: opt.InitialMemoryPolicy,
            clock: _utcNowOffset);
        _workRuleGuard = new WorkRuleGuard(_utcNowOffset);
        _biTemporalGraph = new BiTemporalMemoryGraph(
            storageFilePath: opt.BiTemporalGraphFilePath,
            clock: _utcNowOffset);

        // 6. GBNF constrained decoder (default OFF => zero network, instant deterministic rule tree)
        var llmOpts = opt.LocalLlmOptions ?? LocalLlamaSidecarOptions.Default;
        _localLlmClient = new LocalLlamaConstrainedClient(llmOpts, opt.LocalLlmHttpHandler);
        _allowedSkillIds = NormalizeAllowlist(opt.AllowedSkillIds, DefaultAllowedSkillIds);
        _allowedEmotions = NormalizeAllowlist(opt.AllowedEmotions, DefaultAllowedEmotions);

        // 7. Ecosystem levers (all 4 default OFF)
        _ecosystemLevers = new EcosystemLeversController(
            initialConfig: opt.InitialEcosystemLevers ?? EcosystemLeversConfig.Default,
            desktopLayerProbe: opt.DesktopLayerProbe);
        _lastSpout2Decision = _ecosystemLevers.EvaluateSpout2(new Spout2ShareContext(
            IsMeetingMode: _stageRouter.IsMeetingMode,
            IsAntiCheatActive: _stageRouter.IsAntiCheatActive));

        // 8. Wire single-source-of-truth events so UI actions on shared instances stay synchronized
        _stageRouter.MeetingController.StateChanged += OnMeetingControllerStateChanged;
        _stageRouter.StatusChanged += OnStageRouterStatusChanged;
        _otlpReceiver.EventReceived += OnOtlpEventReceived;
    }

    // ==================== Shared Subsystem Accessors (Single Source of Truth) ====================

    public StageBackendRouter StageRouter => _stageRouter;
    public MeetingModeController MeetingController => _stageRouter.MeetingController;
    public CompanionEventAggregator EventAggregator => _eventAggregator;
    public LocalOtlpEventReceiver OtlpReceiver => _otlpReceiver;
    public GitRepoActivityWatcher? GitWatcher { get { lock (_gate) return _gitWatcher; } }
    public SmtcMediaMonitor SmtcMonitor => _smtcMonitor;
    public AcpProtocolAdapter AcpAdapter => _acpAdapter;
    public AgentSessionLocator SessionLocator => _sessionLocator;
    public CompanionWindowWatchGuard WindowWatchGuard => _windowWatchGuard;
    public SkillAssetCatalog SkillAssetCatalog => _skillAssetCatalog;
    public VoiceSessionController VoiceController => _voiceController;
    public MemoryTierGovernanceStore MemoryStore => _memoryStore;
    public WorkRuleGuard WorkRuleGuard => _workRuleGuard;
    public BiTemporalMemoryGraph BiTemporalGraph => _biTemporalGraph;
    public LocalLlamaConstrainedClient LocalLlmClient => _localLlmClient;
    public EcosystemLeversController EcosystemLevers => _ecosystemLevers;

    public CompanionMode CurrentMode => _stageRouter.CompanionMode;
    public bool IsMeetingMode => _stageRouter.IsMeetingMode;
    public bool IsAntiCheatActive => _stageRouter.IsAntiCheatActive;
    public bool IsSilenced => _stageRouter.IsMeetingMode || _stageRouter.IsAntiCheatActive;
    public bool RemoteControlEnabled => _stageRouter.MeetingController.RemoteControlEnabled;
    public bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    public CompanionExplicitConsents CurrentConsents
    {
        get { lock (_gate) return _consents; }
    }

    public IReadOnlyList<string> AllowedSkillIds => _allowedSkillIds;
    public IReadOnlyList<string> AllowedEmotions => _allowedEmotions;

    public IntPtr StageWindowHandle
    {
        get { lock (_gate) return _stageWindowHandle; }
        set { lock (_gate) _stageWindowHandle = value; }
    }

    // ==================== Mode, Consent & Independent Remote Control ====================

    public CapabilityDecision EvaluateCapability(CompanionCapability capability) =>
        CompanionModePolicy.Evaluate(CurrentMode, capability, CurrentConsents, IsMeetingMode);

    public IReadOnlyDictionary<CompanionCapability, CapabilityDecision> BuildCapabilityMatrix() =>
        CompanionModePolicy.BuildCapabilityMatrix(CurrentMode, CurrentConsents, IsMeetingMode);

    /// <summary>
    /// Updates the independent remote control master switch without altering companion or meeting mode.
    /// </summary>
    public MeetingModeSnapshot SetRemoteControlEnabled(bool enabled)
    {
        if (IsDisposed)
            return _stageRouter.MeetingController.GetSnapshot();
        return _stageRouter.MeetingController.SetRemoteControlEnabled(enabled);
    }

    /// <summary>
    /// Switches the operating mode and explicit capability consents according to <see cref="CompanionModePolicy"/>.
    /// Returning to <see cref="CompanionMode.PureTool"/> automatically stops capture and disables high-sensitivity
    /// subsystems without ever touching the independent remote control master switch.
    /// </summary>
    public CompanionModeSwitchResult SetMode(CompanionMode mode, CompanionExplicitConsents consents = default)
    {
        if (IsDisposed)
        {
            var cur = _stageRouter.CompanionMode;
            return new CompanionModeSwitchResult(
                Succeeded: false,
                PreviousMode: cur,
                CurrentMode: cur,
                EffectiveConsents: CurrentConsents,
                StageDecision: new StageRunStateDecision(_stageRouter.RunState, StageRunState.S3Hibernated, false, true, true, "运行时已释放"),
                CapabilityMatrix: CompanionModePolicy.BuildCapabilityMatrix(cur, CurrentConsents, IsMeetingMode),
                RemoteControlEnabled: RemoteControlEnabled,
                StoppedHighSensitivitySubsystems: false,
                Summary: "AetherCompanionRuntime 已释放，拒绝模式切换。");
        }

        if (!Enum.IsDefined(mode))
        {
            var cur = _stageRouter.CompanionMode;
            return new CompanionModeSwitchResult(
                Succeeded: false,
                PreviousMode: cur,
                CurrentMode: cur,
                EffectiveConsents: CurrentConsents,
                StageDecision: new StageRunStateDecision(_stageRouter.RunState, _stageRouter.RunState, false, false, false, "未知模式"),
                CapabilityMatrix: CompanionModePolicy.BuildCapabilityMatrix(cur, CurrentConsents, IsMeetingMode),
                RemoteControlEnabled: RemoteControlEnabled,
                StoppedHighSensitivitySubsystems: false,
                Summary: $"未知模式 {mode}，保持当前模式 {CompanionModePolicy.FormatModeName(cur)}。");
        }

        var previousMode = _stageRouter.CompanionMode;
        lock (_gate)
        {
            _consents = consents;
            _isSwitchingMode = true;
        }

        StageRunStateDecision stageDecision;
        bool stoppedHighSensitivity;
        try
        {
            stageDecision = _stageRouter.SetCompanionMode(mode);
            stoppedHighSensitivity = EnforceModeSubsystems(mode, consents);
        }
        finally
        {
            lock (_gate)
                _isSwitchingMode = false;
        }
        var matrix = CompanionModePolicy.BuildCapabilityMatrix(mode, consents, IsMeetingMode);

        return new CompanionModeSwitchResult(
            Succeeded: true,
            PreviousMode: previousMode,
            CurrentMode: mode,
            EffectiveConsents: consents,
            StageDecision: stageDecision,
            CapabilityMatrix: matrix,
            RemoteControlEnabled: RemoteControlEnabled,
            StoppedHighSensitivitySubsystems: stoppedHighSensitivity,
            Summary: mode == CompanionMode.PureTool
                ? "已切换至纯工具模式：舞台休眠、采集与语音/高敏子系统已停用，独立远控开关保持不变。"
                : $"已切换至{CompanionModePolicy.FormatModeName(mode)}模式（独立远控开关保持不变）。");
    }

    /// <summary>
    /// Attaches an optional read-only <see cref="GitRepoActivityWatcher"/> on demand.
    /// Does not auto-start while in <see cref="CompanionMode.PureTool"/>.
    /// </summary>
    public GitRepoActivityWatcher AttachGitRepository(string repoOrGitPath, string? repoAlias = null, bool startIfAllowed = false)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var watcher = new GitRepoActivityWatcher(repoOrGitPath, repoAlias: repoAlias, utcNow: _utcNow);
        GitRepoActivityWatcher? previous;
        lock (_gate)
        {
            previous = _gitWatcher;
            _gitWatcher = watcher;
        }
        SafeDispose(previous);

        if (startIfAllowed
            && CurrentMode != CompanionMode.PureTool
            && !IsSilenced
            && CompanionModePolicy.IsAllowed(CurrentMode, CompanionCapability.WorkIntegration, CurrentConsents, IsMeetingMode))
        {
            watcher.Start();
        }
        return watcher;
    }

    /// <summary>
    /// Requests a desktop layer transition (WorkerW wallpaper vs TOPMOST overlay vs Hidden)
    /// while respecting <see cref="CompanionMode.PureTool"/>, Meeting Mode, and Anti-Cheat silence.
    /// </summary>
    public DesktopLayerState ApplyDesktopLayerMode(DesktopLayerMode requestedMode, IntPtr? stageHwndOverride = null)
    {
        IntPtr hwnd;
        lock (_gate)
        {
            if (stageHwndOverride.HasValue && stageHwndOverride.Value != IntPtr.Zero)
                _stageWindowHandle = stageHwndOverride.Value;
            hwnd = _stageWindowHandle;
            _preferredDesktopLayerMode = requestedMode;
        }

        var effectiveRequested = CurrentMode == CompanionMode.PureTool
            ? DesktopLayerMode.Hidden
            : requestedMode;

        return _ecosystemLevers.DesktopLayer.ApplyMode(
            hwnd,
            effectiveRequested,
            isMeetingMode: IsMeetingMode,
            isAntiCheatActive: IsAntiCheatActive);
    }

    /// <summary>
    /// Evaluates whether Spout2 zero-copy texture sharing is currently permitted under runtime privacy guards.
    /// </summary>
    public Spout2ShareDecision EvaluateSpout2Sharing(
        bool hasSensitiveBubbleVisible = false,
        bool hasAccountOrVaultUiVisible = false,
        bool hasPrivacyOrPasswordWindowVisible = false,
        int frameWidth = 1920,
        int frameHeight = 1080,
        IEnumerable<string>? runningProcessNames = null,
        Spout2ShareOptions? overrides = null)
    {
        var decision = _ecosystemLevers.EvaluateSpout2(new Spout2ShareContext(
            IsMeetingMode: IsMeetingMode,
            IsAntiCheatActive: IsAntiCheatActive,
            HasSensitiveBubbleVisible: hasSensitiveBubbleVisible,
            HasAccountOrVaultUiVisible: hasAccountOrVaultUiVisible,
            HasPrivacyOrPasswordWindowVisible: hasPrivacyOrPasswordWindowVisible,
            FrameWidth: frameWidth,
            FrameHeight: frameHeight,
            RunningProcessNames: runningProcessNames), overrides);

        lock (_gate)
            _lastSpout2Decision = decision;

        return decision;
    }

    // ==================== Meeting Mode & Anti-Cheat Atomic Silence Linkage ====================

    /// <summary>
    /// Toggles one-click meeting/presentation mode with single atomic linkage across:
    /// (1) StageBackendRouter -> S3Hibernated + hide all TOPMOST windows;
    /// (2) CompanionWindowWatchGuard -> immediately pause/stop capture &amp; zero scratch buffer;
    /// (3) VoiceSessionController -> immediately silence/stop recording &amp; playback;
    /// (4) EcosystemLeversController -> hide WorkerW/TOPMOST &amp; block Spout2 output.
    /// Exiting returns a clean <see cref="MeetingExitSummary"/> with <c>ReplayedBacklogCount == 0</c>.
    /// Never modifies the independent remote control switch.
    /// </summary>
    public MeetingModeTransitionResult SetMeetingMode(bool enabled, string? reason = null)
    {
        if (IsDisposed)
        {
            var snap = _stageRouter.MeetingController.GetSnapshot();
            return new MeetingModeTransitionResult(
                IsMeetingModeActive: snap.IsActive,
                MeetingSnapshot: snap,
                ExitSummary: null,
                StageRunState: _stageRouter.RunState,
                IsTopMostHidden: _stageRouter.IsTopMostHidden,
                WindowWatchState: _windowWatchGuard.State,
                VoiceState: _voiceController.State,
                DesktopLayerState: _ecosystemLevers.DesktopLayer.CurrentState,
                Spout2Decision: GetLastSpout2Decision(),
                RemoteControlEnabled: RemoteControlEnabled,
                Summary: "运行时已释放。");
        }

        MeetingExitSummary? exitSummary = null;
        MeetingModeSnapshot meetingSnapshot;

        lock (_gate)
            _isSynchronizingSilence = true;

        try
        {
            if (enabled)
            {
                string effectiveReason = string.IsNullOrWhiteSpace(reason) ? "用户开启会议/演示模式" : reason.Trim();
                meetingSnapshot = _stageRouter.EnterMeetingMode(effectiveReason);
                ApplyAtomicSilenceSubsystems(
                    meetingActive: true,
                    antiCheatActive: _stageRouter.IsAntiCheatActive,
                    runningProcessNames: null);
            }
            else
            {
                exitSummary = _stageRouter.ExitMeetingMode();
                meetingSnapshot = _stageRouter.MeetingController.GetSnapshot();
                lock (_gate)
                    _lastMeetingExitSummary = exitSummary;

                ApplySilenceReleaseOrRemain(
                    meetingActive: false,
                    antiCheatActive: _stageRouter.IsAntiCheatActive,
                    runningProcessNames: null);
            }
        }
        finally
        {
            lock (_gate)
                _isSynchronizingSilence = false;
        }

        var layerState = _ecosystemLevers.DesktopLayer.CurrentState;
        var spout2 = GetLastSpout2Decision();

        string summary = enabled
            ? "已原子开启会议/演示模式：舞台强制 S3 并隐藏全部 TOPMOST，单窗采集与语音已停止，WorkerW/Spout2 已屏蔽（独立远控不受影响）。"
            : $"已退出会议/演示模式：期间抑制 {exitSummary?.SuppressedEventCount ?? 0} 条事件、丢弃 {exitSummary?.DiscardedEventCount ?? 0} 条、零积压连播（待确认审批 {exitSummary?.PendingApprovalCount ?? 0} 条）。";

        return new MeetingModeTransitionResult(
            IsMeetingModeActive: meetingSnapshot.IsActive,
            MeetingSnapshot: meetingSnapshot,
            ExitSummary: exitSummary,
            StageRunState: _stageRouter.RunState,
            IsTopMostHidden: _stageRouter.IsTopMostHidden,
            WindowWatchState: _windowWatchGuard.State,
            VoiceState: _voiceController.State,
            DesktopLayerState: layerState,
            Spout2Decision: spout2,
            RemoteControlEnabled: RemoteControlEnabled,
            Summary: summary);
    }

    /// <summary>
    /// Evaluates running process names against anti-cheat signatures (Vanguard/EAC/ACE/BattlEye/etc.).
    /// On match, triggers the exact same full-chain atomic silence as Meeting Mode;
    /// on clear, restores non-meeting subsystems safely without auto-reopening the microphone or leaking backlog.
    /// </summary>
    public AntiCheatLinkageResult EvaluateAntiCheatProcesses(
        IEnumerable<string> processNames,
        IEnumerable<string>? extraProcessNames = null)
    {
        ArgumentNullException.ThrowIfNull(processNames);
        var processList = processNames as IReadOnlyCollection<string> ?? processNames.ToArray();

        if (IsDisposed)
        {
            var emptyDecision = AntiCheatVisibilityGuard.Evaluate(Array.Empty<string>());
            return new AntiCheatLinkageResult(
                Decision: emptyDecision,
                IsAntiCheatActive: false,
                StageRunState: _stageRouter.RunState,
                IsTopMostHidden: _stageRouter.IsTopMostHidden,
                WindowWatchState: _windowWatchGuard.State,
                VoiceState: _voiceController.State,
                DesktopLayerState: _ecosystemLevers.DesktopLayer.CurrentState,
                Spout2Decision: GetLastSpout2Decision(),
                RemoteControlEnabled: RemoteControlEnabled,
                Summary: "运行时已释放。");
        }

        AntiCheatGuardDecision decision;
        lock (_gate)
            _isSynchronizingSilence = true;

        try
        {
            decision = _stageRouter.EvaluateAntiCheat(processList, extraProcessNames);
            if (decision.IsDetected)
            {
                ApplyAtomicSilenceSubsystems(
                    meetingActive: _stageRouter.IsMeetingMode,
                    antiCheatActive: true,
                    runningProcessNames: processList);
            }
            else
            {
                ApplySilenceReleaseOrRemain(
                    meetingActive: _stageRouter.IsMeetingMode,
                    antiCheatActive: false,
                    runningProcessNames: processList);
            }
        }
        finally
        {
            lock (_gate)
                _isSynchronizingSilence = false;
        }

        var layerState = _ecosystemLevers.DesktopLayer.CurrentState;
        var spout2 = GetLastSpout2Decision();

        string summary = decision.IsDetected
            ? decision.Reason ?? "检测到反作弊进程，已全链路静默并强制进入 S3 休眠。"
            : (_stageRouter.IsMeetingMode
                ? "未检测到反作弊进程，但会议模式仍生效，继续保持静默。"
                : "反作弊进程已退出，静默保护已解除（麦克风不自动重开，舞台按需恢复）。");

        return new AntiCheatLinkageResult(
            Decision: decision,
            IsAntiCheatActive: decision.IsDetected,
            StageRunState: _stageRouter.RunState,
            IsTopMostHidden: _stageRouter.IsTopMostHidden,
            WindowWatchState: _windowWatchGuard.State,
            VoiceState: _voiceController.State,
            DesktopLayerState: layerState,
            Spout2Decision: spout2,
            RemoteControlEnabled: RemoteControlEnabled,
            Summary: summary);
    }

    // ==================== P4/P6 Multi-Source Agent Event Orchestration ====================

    /// <summary>
    /// Strictly read-only guard: ALWAYS refuses to send approval responses on the user's behalf.
    /// </summary>
    public bool TryApproveExternalAgentRequest(string? requestId, string? decision, out string reason)
    {
        Interlocked.Increment(ref _blockedAutoApprovalCount);
        return _acpAdapter.TrySendPermissionResponse(requestId, decision, out reason);
    }

    /// <summary>
    /// Strictly read-only guard: ALWAYS refuses to execute external agent tools or commands on the user's behalf.
    /// </summary>
    public bool TryExecuteAgentToolOnBehalf(string? toolName, string? command, out string reason)
    {
        _ = toolName;
        _ = command;
        Interlocked.Increment(ref _blockedAutoApprovalCount);
        return _acpAdapter.TrySendJsonRpcResponse(null, null, out reason);
    }

    /// <summary>
    /// Ingests a Codex / Claude / Antigravity native Hook / CLI / OTLP JSON payload through
    /// <see cref="AgentHookNormalizers"/> and orchestrates deduplication, silence suppression,
    /// constrained reaction decision, optional governed memory recording, and read-only session location.
    /// </summary>
    public CompanionOrchestrationResult IngestAgentHookPayload(
        string? sourceHint,
        string rawJson,
        DateTime? observedUtc = null)
    {
        return IngestAgentHookPayloadAsync(sourceHint, rawJson, observedUtc, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    public async Task<CompanionOrchestrationResult> IngestAgentHookPayloadAsync(
        string? sourceHint,
        string rawJson,
        DateTime? observedUtc = null,
        CancellationToken cancellationToken = default)
    {
        DateTime now = observedUtc ?? _utcNow();
        string channel = string.IsNullOrWhiteSpace(sourceHint) ? "hook:auto" : $"hook:{sourceHint.Trim().ToLowerInvariant()}";

        if (IsDisposed)
            return BuildFailedOrchestration(channel, now, "运行时已释放，拒绝摄入 Hook 载荷。");

        if (string.IsNullOrWhiteSpace(rawJson))
            return BuildFailedOrchestration(channel, now, "Hook JSON 载荷为空。");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return BuildFailedOrchestration(channel, now, $"Hook JSON 解析失败：{ex.Message}");
        }

        bool autoApproveBlocked;
        bool hasExplicitSeq;
        string canonicalHash;
        IReadOnlyList<AgentNormalizedEvent> normalized;

        using (doc)
        {
            var root = doc.RootElement;
            autoApproveBlocked = ContainsUnauthorizedAutoApproveDirective(root);
            if (autoApproveBlocked)
                Interlocked.Increment(ref _blockedAutoApprovalCount);

            hasExplicitSeq = HasExplicitSequenceField(root);
            canonicalHash = $"{channel}|{ComputeCanonicalElementHash(root)}";

            // Deduplicate identical hook payloads lacking an explicit sequence before allocating a fresh sequence.
            if (!hasExplicitSeq && IsDuplicateHookPayload(canonicalHash))
            {
                Interlocked.Increment(ref _eventsProcessedCount);
                Interlocked.Increment(ref _eventsDuplicateCount);
                return new CompanionOrchestrationResult(
                    Succeeded: true,
                    SourceChannel: channel,
                    ParsedEventCount: 1,
                    IngestedEventCount: 0,
                    DuplicateOrStaleCount: 1,
                    IsSuppressed: true,
                    SuppressionReason: "重复 Hook 载荷已去重降噪。",
                    RequiresManualApproval: false,
                    AutoApprovalBlocked: autoApproveBlocked,
                    CanAutoApprove: false,
                    PrimaryEvent: null,
                    AggregatedSnapshot: _eventAggregator.Snapshot(now),
                    ReactionDecision: null,
                    ShouldEmitBubble: false,
                    ShouldTriggerStageAnimation: false,
                    ShouldTriggerVoice: false,
                    SessionTarget: null,
                    RecordedMemoryEntryId: null,
                    RecordedBiTemporalEdgeId: null,
                    AcceptedEvents: Array.Empty<CompanionTaskEvent>(),
                    DiagnosticMessage: "重复 Hook 事件已自动去重。");
            }

            if (AgentHookNormalizers.TryGetNormalizer(sourceHint, out var normalizer))
            {
                normalized = normalizer.NormalizeElement(root, now, NextHookSequence);
            }
            else
            {
                normalized = AgentHookNormalizers.NormalizeAuto(rawJson, now, NextHookSequence);
            }
        }

        if (normalized.Count == 0)
        {
            return BuildFailedOrchestration(channel, now, "Hook 载荷未解析出有效的任务事件。", autoApproveBlocked);
        }

        var accepted = new List<CompanionTaskEvent>(normalized.Count);
        int duplicates = 0;
        int? primaryPid = null;

        foreach (var item in normalized)
        {
            Interlocked.Increment(ref _eventsProcessedCount);
            var ev = item.Event;
            if (_eventAggregator.Ingest(in ev))
            {
                Interlocked.Increment(ref _eventsIngestedCount);
                accepted.Add(ev);
                if (item.SourcePid.HasValue)
                    primaryPid = item.SourcePid;
            }
            else
            {
                Interlocked.Increment(ref _eventsDuplicateCount);
                duplicates++;
            }
        }

        if (!hasExplicitSeq && accepted.Count > 0)
            RememberHookPayloadHash(canonicalHash);

        return await OrchestrateAcceptedEventsAsync(
            sourceChannel: channel,
            parsedCount: normalized.Count,
            duplicateCount: duplicates,
            acceptedEvents: accepted,
            primarySourcePid: primaryPid,
            requiresManualApprovalHint: accepted.Any(e => e.Status == CompanionTaskStatus.AwaitingApproval),
            autoApprovalBlocked: autoApproveBlocked,
            nowUtc: now,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ingests a single ACP JSON-RPC 2.0 line strictly in read-only mode via <see cref="AcpProtocolAdapter"/>.
    /// Unconditionally blocks any outbound approval/execution response and never auto-approves on behalf of the user.
    /// </summary>
    public CompanionOrchestrationResult IngestAcpNotification(
        string rawJsonRpc,
        DateTime? observedUtc = null)
    {
        return IngestAcpNotificationAsync(rawJsonRpc, observedUtc, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    public async Task<CompanionOrchestrationResult> IngestAcpNotificationAsync(
        string rawJsonRpc,
        DateTime? observedUtc = null,
        CancellationToken cancellationToken = default)
    {
        DateTime now = observedUtc ?? _utcNow();
        const string channel = AcpProtocolAdapter.ProtocolName;

        if (IsDisposed)
            return BuildFailedOrchestration(channel, now, "运行时已释放，拒绝摄入 ACP 消息。");

        if (string.IsNullOrWhiteSpace(rawJsonRpc))
            return BuildFailedOrchestration(channel, now, "ACP JSON-RPC 消息为空。");

        // Pre-screen for unauthorized auto-approve or write/execute RPC directives before protocol parsing.
        bool directiveBlocked = false;
        string? blockedMethodName = null;
        string? blockedRequestId = null;

        try
        {
            using var preDoc = JsonDocument.Parse(rawJsonRpc);
            if (preDoc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var root = preDoc.RootElement;
                if (root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String)
                {
                    var method = mEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(method) && ForbiddenAcpWriteMethods.Contains(method))
                    {
                        blockedMethodName = method;
                        directiveBlocked = true;
                    }
                }

                if (root.TryGetProperty("id", out var idEl))
                {
                    blockedRequestId = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : idEl.GetRawText();
                }

                if (!directiveBlocked && ContainsUnauthorizedAutoApproveDirective(root))
                {
                    directiveBlocked = true;
                }
            }
        }
        catch (JsonException)
        {
            // Defer malformed JSON error reporting to AcpProtocolAdapter.ProcessLine below.
        }

        if (blockedMethodName is not null)
        {
            _ = TryApproveExternalAgentRequest(blockedRequestId, blockedMethodName, out var blockReason);
            Interlocked.Increment(ref _eventsProcessedCount);
            Interlocked.Increment(ref _eventsSuppressedCount);
            return new CompanionOrchestrationResult(
                Succeeded: false,
                SourceChannel: channel,
                ParsedEventCount: 0,
                IngestedEventCount: 0,
                DuplicateOrStaleCount: 0,
                IsSuppressed: true,
                SuppressionReason: blockReason,
                RequiresManualApproval: true,
                AutoApprovalBlocked: true,
                CanAutoApprove: false,
                PrimaryEvent: null,
                AggregatedSnapshot: _eventAggregator.Snapshot(now),
                ReactionDecision: null,
                ShouldEmitBubble: false,
                ShouldTriggerStageAnimation: false,
                ShouldTriggerVoice: false,
                SessionTarget: null,
                RecordedMemoryEntryId: null,
                RecordedBiTemporalEdgeId: null,
                AcceptedEvents: Array.Empty<CompanionTaskEvent>(),
                DiagnosticMessage: $"已拦截越权 ACP 写入/审批指令 {blockedMethodName}：{blockReason}");
        }

        if (directiveBlocked)
        {
            _ = TryApproveExternalAgentRequest(blockedRequestId, "auto_approve", out _);
        }

        // AcpProtocolAdapter is bound to _eventAggregator, so ProcessLine deduplicates & ingests atomically.
        var acpRes = _acpAdapter.ProcessLine(rawJsonRpc, now);
        Interlocked.Increment(ref _eventsProcessedCount);

        switch (acpRes.Outcome)
        {
            case AcpIngestOutcome.Duplicate:
            case AcpIngestOutcome.StaleSequence:
                Interlocked.Increment(ref _eventsDuplicateCount);
                return new CompanionOrchestrationResult(
                    Succeeded: true,
                    SourceChannel: channel,
                    ParsedEventCount: 1,
                    IngestedEventCount: 0,
                    DuplicateOrStaleCount: 1,
                    IsSuppressed: true,
                    SuppressionReason: acpRes.Message ?? "重复或过期 ACP 消息已去重。",
                    RequiresManualApproval: acpRes.RequiresManualApproval,
                    AutoApprovalBlocked: directiveBlocked,
                    CanAutoApprove: false,
                    PrimaryEvent: acpRes.Event,
                    AggregatedSnapshot: _eventAggregator.Snapshot(now),
                    ReactionDecision: null,
                    ShouldEmitBubble: false,
                    ShouldTriggerStageAnimation: false,
                    ShouldTriggerVoice: false,
                    SessionTarget: null,
                    RecordedMemoryEntryId: null,
                    RecordedBiTemporalEdgeId: null,
                    AcceptedEvents: Array.Empty<CompanionTaskEvent>(),
                    DiagnosticMessage: acpRes.Message);

            case AcpIngestOutcome.Ingested:
            case AcpIngestOutcome.Parsed:
                if (acpRes.Event is not CompanionTaskEvent ev)
                    return BuildFailedOrchestration(channel, now, acpRes.Message ?? "ACP 消息未产生事件。", directiveBlocked);

                Interlocked.Increment(ref _eventsIngestedCount);
                return await OrchestrateAcceptedEventsAsync(
                    sourceChannel: channel,
                    parsedCount: 1,
                    duplicateCount: 0,
                    acceptedEvents: [ev],
                    primarySourcePid: null,
                    requiresManualApprovalHint: acpRes.RequiresManualApproval || acpRes.IsPermissionRequest || ev.Status == CompanionTaskStatus.AwaitingApproval,
                    autoApprovalBlocked: directiveBlocked,
                    nowUtc: now,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

            default:
                return BuildFailedOrchestration(channel, now, acpRes.Message ?? $"ACP 协议解析失败（{acpRes.Outcome}）。", directiveBlocked);
        }
    }

    // ==================== Constrained Reaction & AI Skill Draft Helpers ====================

    /// <summary>
    /// Evaluates a companion micro-reaction via <see cref="LocalLlamaConstrainedClient"/> (default OFF => zero-network
    /// instant fallback to <see cref="DeterministicReactionRuleTree"/>). Never touches paid cloud APIs or coding quotas.
    /// </summary>
    public Task<ConstrainedDecisionResult> EvaluateReactionAsync(
        ReactionTriggerContext context,
        CancellationToken cancellationToken = default)
    {
        var mode = CurrentMode;
        if (IsDisposed || IsSilenced || mode == CompanionMode.PureTool)
        {
            var safePayload = DeterministicReactionRuleTree.Evaluate(
                context,
                _allowedSkillIds,
                _allowedEmotions,
                _localLlmClient.Options.MaxShortLineChars);
            return Task.FromResult(new ConstrainedDecisionResult(
                Payload: safePayload,
                UsedLocalModel: false,
                FallbackReason: RuleFallbackReason.FeatureDisabledByDefault,
                ValidationError: ConstrainedValidationError.None,
                DiagnosticMessage: "当前处于纯工具/静默或已释放状态，零网络返回规则树安全兜底。",
                ElapsedMs: 0,
                TouchedCloudOrCodingQuota: false));
        }

        if (!CompanionModePolicy.IsAllowed(mode, CompanionCapability.CompanionInference, CurrentConsents, IsMeetingMode))
        {
            var quietPayload = DeterministicReactionRuleTree.Evaluate(
                context,
                _allowedSkillIds,
                _allowedEmotions,
                _localLlmClient.Options.MaxShortLineChars);
            return Task.FromResult(new ConstrainedDecisionResult(
                Payload: quietPayload,
                UsedLocalModel: false,
                FallbackReason: RuleFallbackReason.FeatureDisabledByDefault,
                ValidationError: ConstrainedValidationError.None,
                DiagnosticMessage: $"{CompanionModePolicy.FormatModeName(mode)}模式禁止伴侣推理，零网络直接使用确定性规则行为树。",
                ElapsedMs: 0,
                TouchedCloudOrCodingQuota: false));
        }

        return _localLlmClient.DecideAsync(context, _allowedSkillIds, _allowedEmotions, cancellationToken);
    }

    /// <summary>
    /// Strictly validates a candidate JSON reaction string against the runtime's skill/emotion allowlists
    /// and anti-script / anti-command / anti-credential / anti-path rules.
    /// </summary>
    public ConstrainedOutputValidationResult ValidateReactionCandidateJson(string? candidateJson) =>
        ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            candidateJson,
            _allowedSkillIds,
            _allowedEmotions,
            _localLlmClient.Options.MaxShortLineChars);

    /// <summary>
    /// Compiles an AI skill draft via <see cref="AiSkillDraftCompiler"/> gated by <see cref="CompanionModePolicy"/>.
    /// </summary>
    public SkillDraftCompileResult CompileSkillDraft(
        string draftJson,
        SkillDraftBudget? budget = null,
        NineTrackWork? baseline = null)
    {
        var decision = EvaluateCapability(CompanionCapability.ForgeImportEditExport);
        if (!decision.IsAllowed)
        {
            return new SkillDraftCompileResult(
                Success: false,
                Draft: null,
                Issues: [new DraftCompileIssue(DraftCompileErrorCode.ForbiddenPrivilegeRequest, "$", decision.DenyReason ?? "当前模式禁止编译创作草稿。")],
                MissingAssets: Array.Empty<MissingSkillAsset>());
        }

        return AiSkillDraftCompiler.Compile(draftJson, _skillAssetCatalog, budget, baseline);
    }

    // ==================== Governed Three-Tier Memory + Bi-Temporal Graph + WorkRuleGuard ====================

    /// <summary>
    /// Atomically validates and writes a governed memory record across <see cref="MemoryTierGovernanceStore"/>
    /// and (for persistent tiers when requested) <see cref="BiTemporalMemoryGraph"/>.
    /// Strictly blocks credentials, excluded artifacts, absolute/vault paths, full command lines,
    /// device identifiers, and persisting <see cref="MemoryTier.SessionEphemeral"/> into the bi-temporal graph.
    /// </summary>
    public GovernedMemoryWriteResult RecordGovernedMemory(GovernedMemoryWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (IsDisposed)
        {
            return new GovernedMemoryWriteResult(
                false, false, false,
                MemoryGovernanceError.Disabled,
                BiTemporalGraphError.InvalidArgument,
                null, null,
                "运行时已释放，拒绝写入记忆。");
        }

        // 1. Strictly prevent SessionEphemeral from being persisted into BiTemporalMemoryGraph.
        if (request.Tier == MemoryTier.SessionEphemeral && request.WriteToBiTemporalGraph)
        {
            return new GovernedMemoryWriteResult(
                Succeeded: false,
                WrittenToMemoryStore: false,
                WrittenToBiTemporalGraph: false,
                StoreError: MemoryGovernanceError.SessionTierNotSyncable,
                GraphError: BiTemporalGraphError.SessionTierForbidden,
                MemoryEntry: null,
                BiTemporalEdge: null,
                Message: "SessionEphemeral 会话临时层严禁持久化或写入双时态知识图谱。");
        }

        // 2. Unified pre-validation across all textual fields before touching either store.
        var allTexts = CollectRequestTexts(request);

        foreach (var text in allTexts)
        {
            if (MemorySanitizer.ContainsCredential(text))
            {
                return new GovernedMemoryWriteResult(
                    false, false, false,
                    MemoryGovernanceError.BlockedCredential,
                    BiTemporalGraphError.BlockedCredential,
                    null, null,
                    "检测到凭据/令牌/密钥内容，已同时拦截三层记忆库与双时态图谱写入。");
            }

            if (MemorySanitizer.ReferencesExcludedArtifact(text))
            {
                return new GovernedMemoryWriteResult(
                    false, false, false,
                    MemoryGovernanceError.BlockedExcludedArtifact,
                    BiTemporalGraphError.BlockedExcludedArtifact,
                    null, null,
                    "检测到受排除的敏感文件引用（如 auth.json/.env/stage-calibration.json），已拦截写入。");
            }

            if (BiTemporalMemoryGraph.ContainsAbsoluteOrVaultPath(text))
            {
                return new GovernedMemoryWriteResult(
                    false, false, false,
                    MemoryGovernanceError.InvalidArgument,
                    BiTemporalGraphError.BlockedAbsolutePath,
                    null, null,
                    "检测到本机绝对路径或 vault/ 路径，已拦截写入持久化记忆与双时态图谱。");
            }

            if (request.Tier != MemoryTier.SessionEphemeral && MemorySanitizer.LooksLikeFullCommandLine(text))
            {
                return new GovernedMemoryWriteResult(
                    false, false, false,
                    MemoryGovernanceError.BlockedCommandLine,
                    BiTemporalGraphError.BlockedCommandLine,
                    null, null,
                    "检测到完整命令行内容，禁止写入工作区/长期记忆与双时态图谱。");
            }

            if (request.Tier != MemoryTier.SessionEphemeral && MemorySanitizer.ContainsDeviceIdentifier(text))
            {
                return new GovernedMemoryWriteResult(
                    false, false, false,
                    MemoryGovernanceError.BlockedDeviceIdentifier,
                    BiTemporalGraphError.BlockedDeviceIdentifier,
                    null, null,
                    "检测到设备标识信息，禁止写入持久化记忆与双时态图谱。");
            }
        }

        if (request.Metadata is not null)
        {
            foreach (var kv in request.Metadata)
            {
                if (MemorySanitizer.IsCredentialMetadataKey(kv.Key))
                {
                    return new GovernedMemoryWriteResult(
                        false, false, false,
                        MemoryGovernanceError.BlockedCredential,
                        BiTemporalGraphError.BlockedCredential,
                        null, null,
                        $"元数据键 {kv.Key} 属于凭据类别，已拦截写入。");
                }
                if (request.Tier != MemoryTier.SessionEphemeral && MemorySanitizer.IsCommandMetadataKey(kv.Key))
                {
                    return new GovernedMemoryWriteResult(
                        false, false, false,
                        MemoryGovernanceError.BlockedCommandLine,
                        BiTemporalGraphError.BlockedCommandLine,
                        null, null,
                        $"元数据键 {kv.Key} 属于命令行类别，已拦截写入。");
                }
                if (request.Tier != MemoryTier.SessionEphemeral && MemorySanitizer.IsDeviceIdentifierKey(kv.Key))
                {
                    return new GovernedMemoryWriteResult(
                        false, false, false,
                        MemoryGovernanceError.BlockedDeviceIdentifier,
                        BiTemporalGraphError.BlockedDeviceIdentifier,
                        null, null,
                        $"元数据键 {kv.Key} 属于设备标识类别，已拦截写入。");
                }
            }
        }

        if (!_memoryStore.GetPolicy().IsTierEnabled(request.Tier))
        {
            return new GovernedMemoryWriteResult(
                false, false, false,
                MemoryGovernanceError.Disabled,
                BiTemporalGraphError.None,
                null, null,
                $"记忆层 {request.Tier} 或全局记忆开关未开启。");
        }

        // 3. Write into three-tier MemoryTierGovernanceStore.
        var storeRes = _memoryStore.Add(
            tier: request.Tier,
            title: request.Title,
            content: request.Content,
            id: request.Id,
            tags: request.Tags,
            metadata: request.Metadata,
            workspaceAlias: request.WorkspaceAlias,
            syncable: request.Tier != MemoryTier.SessionEphemeral && request.Syncable);

        if (!storeRes.Success || storeRes.Value is null)
        {
            return new GovernedMemoryWriteResult(
                false, false, false,
                storeRes.Error,
                BiTemporalGraphError.None,
                null, null,
                storeRes.Message);
        }

        // 4. Write persistent fact into BiTemporalMemoryGraph when enabled.
        BiTemporalEdge? edge = null;
        if (request.WriteToBiTemporalGraph && request.Tier != MemoryTier.SessionEphemeral)
        {
            string subject = string.IsNullOrWhiteSpace(request.Subject)
                ? (string.IsNullOrWhiteSpace(request.WorkspaceAlias) ? "user" : request.WorkspaceAlias.Trim())
                : request.Subject.Trim();
            string predicate = string.IsNullOrWhiteSpace(request.Predicate)
                ? (request.Tier == MemoryTier.LongTermPreference ? "prefers" : "observed")
                : request.Predicate.Trim();
            string obj = string.IsNullOrWhiteSpace(request.Object)
                ? request.Content.Trim()
                : request.Object.Trim();
            string summary = string.IsNullOrWhiteSpace(request.Title)
                ? request.Content.Trim()
                : $"{request.Title.Trim()}: {request.Content.Trim()}";

            string? candidateEdgeId = string.IsNullOrWhiteSpace(request.Id)
                ? null
                : (_biTemporalGraph.GetEdge(request.Id.Trim()) is null
                    ? request.Id.Trim()
                    : $"{request.Id.Trim()}@{_utcNowOffset().ToUnixTimeMilliseconds()}");

            var graphRes = _biTemporalGraph.AddFact(
                subject: subject,
                predicate: predicate,
                obj: obj,
                sourceTier: request.Tier,
                confidence: request.Confidence,
                salience: request.Salience,
                summaryText: summary,
                edgeId: candidateEdgeId,
                tags: request.Tags);

            if (!graphRes.Success || graphRes.Value is null)
            {
                return new GovernedMemoryWriteResult(
                    Succeeded: false,
                    WrittenToMemoryStore: true,
                    WrittenToBiTemporalGraph: false,
                    StoreError: MemoryGovernanceError.None,
                    GraphError: graphRes.Error,
                    MemoryEntry: storeRes.Value,
                    BiTemporalEdge: null,
                    Message: $"双时态图谱拦截：{graphRes.Message}");
            }

            edge = graphRes.Value;
        }

        return new GovernedMemoryWriteResult(
            Succeeded: true,
            WrittenToMemoryStore: true,
            WrittenToBiTemporalGraph: edge is not null,
            StoreError: MemoryGovernanceError.None,
            GraphError: BiTemporalGraphError.None,
            MemoryEntry: storeRes.Value,
            BiTemporalEdge: edge,
            Message: edge is not null
                ? $"已安全写入三层记忆库（{request.Tier}）与双时态图谱。"
                : $"已安全写入会话临时记忆层（{request.Tier}，仅内存不落盘）。");
    }

    public WorkRuleDiffProposal PreviewWorkRuleDiff(string targetFilePath, string proposedContent, string? reason = null) =>
        _workRuleGuard.CreateDiffProposal(targetFilePath, proposedContent, reason);

    public WorkRuleApplyResult ApplyWorkRuleDiff(
        WorkRuleDiffProposal? proposal,
        string? confirmationToken,
        bool userExplicitlyConfirmed = true) =>
        _workRuleGuard.ApplyDiffProposal(proposal, confirmationToken, userExplicitlyConfirmed);

    public WorkRuleApplyResult TryAutomaticWorkRuleWriteback(string targetFilePath, string remoteContent) =>
        _workRuleGuard.TryAutomaticBidirectionalWriteback(targetFilePath, remoteContent);

    // ==================== Control Center UI Bridge & Health Snapshot ====================

    /// <summary>
    /// Builds an <see cref="AetherControlCenterServices"/> dependency bag populated with all live shared
    /// subsystem instances owned by this runtime. Closing <see cref="AetherControlCenterForm"/> will NEVER
    /// dispose caller-supplied shared services.
    /// </summary>
    public AetherControlCenterServices BuildControlCenterServices(
        bool initialRemoteControlEnabled = false,
        bool isExistingUser = true,
        bool animateEntrance = false)
    {
        if (initialRemoteControlEnabled && !IsDisposed && !_stageRouter.MeetingController.RemoteControlEnabled)
        {
            _stageRouter.MeetingController.SetRemoteControlEnabled(true);
        }

        GitRepoActivityWatcher? gitWatcher;
        lock (_gate)
            gitWatcher = _gitWatcher;

        return new AetherControlCenterServices
        {
            StageRouter = _stageRouter,
            EventAggregator = _eventAggregator,
            OtlpReceiver = _otlpReceiver,
            GitWatcher = gitWatcher,
            SmtcMonitor = _smtcMonitor,
            WindowWatchGuard = _windowWatchGuard,
            VoiceController = _voiceController,
            VoiceHardwareProfile = _voiceHardwareProfile,
            VoiceModelInventory = _voiceModelInventory,
            MemoryStore = _memoryStore,
            WorkRuleGuard = _workRuleGuard,
            InitialRemoteControlEnabled = initialRemoteControlEnabled || _stageRouter.MeetingController.RemoteControlEnabled,
            IsExistingUser = isExistingUser,
            PersistedMode = _stageRouter.CompanionMode,
            AnimateEntrance = animateEntrance
        };
    }

    /// <summary>
    /// Returns a read-only point-in-time health snapshot covering mode, active stage route/run-state,
    /// meeting &amp; anti-cheat silence state, subsystem switches, event/suppression counters, memory counts,
    /// and disposal state. Safe to invoke even after <see cref="Dispose"/>.
    /// </summary>
    public AetherCompanionRuntimeSnapshot GetRuntimeSnapshot()
    {
        bool disposed = IsDisposed;
        DateTime now = SafeUtcNow();
        var stageSnap = _stageRouter.GetStatusSnapshot();
        var voiceSnap = _voiceController.GetSnapshot();
        var aggSnap = _eventAggregator.Snapshot(now);

        int sessionCount = _memoryStore.List(MemoryTier.SessionEphemeral).Count;
        int workspaceCount = _memoryStore.List(MemoryTier.WorkspaceEvent).Count;
        int longTermCount = _memoryStore.List(MemoryTier.LongTermPreference).Count;

        CompanionExplicitConsents consents;
        GitRepoActivityWatcher? gitWatcher;
        Spout2ShareDecision spout2;
        MeetingExitSummary? lastExit;
        lock (_gate)
        {
            consents = _consents;
            gitWatcher = _gitWatcher;
            spout2 = _lastSpout2Decision;
            lastExit = _lastMeetingExitSummary;
        }

        return new AetherCompanionRuntimeSnapshot(
            Mode: stageSnap.CompanionMode,
            Consents: consents,
            ActiveStageRoute: stageSnap.ActiveRoute,
            ActiveStageBackendKind: stageSnap.ActiveBackendKind,
            StageRunState: stageSnap.RunState,
            StageQualityTier: stageSnap.CurrentTier,
            IsStageBackendReady: !disposed && stageSnap.IsBackendReady,
            IsTopMostHidden: stageSnap.IsTopMostHidden,
            IsMeetingModeActive: stageSnap.IsMeetingMode,
            IsAntiCheatActive: stageSnap.IsAntiCheatActive,
            AntiCheatReason: stageSnap.AntiCheatReason,
            RemoteControlEnabled: stageSnap.MeetingSnapshot.RemoteControlEnabled,
            IsOtlpRunning: !disposed && _otlpReceiver.IsRunning,
            OtlpBoundPort: disposed ? 0 : _otlpReceiver.BoundPort,
            IsGitWatcherAttached: gitWatcher is not null,
            IsGitWatcherRunning: !disposed && gitWatcher is { IsWatching: true },
            IsSmtcEnabled: !disposed && _smtcMonitor.IsEnabled,
            IsWindowWatchEnabled: !disposed && _windowWatchGuard.IsEnabled,
            IsWindowWatchAuthorized: !disposed && _windowWatchGuard.IsAuthorized,
            IsWindowWatchCapturing: !disposed && _windowWatchGuard.IsCapturing,
            WindowWatchState: _windowWatchGuard.State,
            IsVoiceEnabled: !disposed && voiceSnap.IsEnabled,
            IsVoiceRecording: !disposed && voiceSnap.IsRecording,
            VoiceState: voiceSnap.State,
            IsLocalLlmEnabled: !disposed && _localLlmClient.Options.Enabled,
            EcosystemLevers: _ecosystemLevers.Config,
            DesktopLayerState: _ecosystemLevers.DesktopLayer.CurrentState,
            LastSpout2Decision: spout2,
            EventsProcessedCount: Interlocked.Read(ref _eventsProcessedCount),
            EventsIngestedCount: Interlocked.Read(ref _eventsIngestedCount),
            EventsDuplicateCount: Interlocked.Read(ref _eventsDuplicateCount),
            EventsSuppressedCount: Interlocked.Read(ref _eventsSuppressedCount),
            BlockedAutoApprovalCount: Interlocked.Read(ref _blockedAutoApprovalCount),
            MemorySessionCount: sessionCount,
            MemoryWorkspaceCount: workspaceCount,
            MemoryLongTermCount: longTermCount,
            MemoryTotalCount: sessionCount + workspaceCount + longTermCount,
            BiTemporalEdgeCount: _biTemporalGraph.EdgeCount,
            BiTemporalTombstoneCount: _biTemporalGraph.TombstoneCount,
            AggregatedTaskSnapshot: aggSnap,
            LastMeetingExitSummary: lastExit,
            IsDisposed: disposed,
            CapturedUtc: now);
    }

    // ==================== IDisposable (Thread-Safe & Idempotent) ====================

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            return;

        _stageRouter.MeetingController.StateChanged -= OnMeetingControllerStateChanged;
        _stageRouter.StatusChanged -= OnStageRouterStatusChanged;
        _otlpReceiver.EventReceived -= OnOtlpEventReceived;

        GitRepoActivityWatcher? gitWatcher;
        lock (_gate)
        {
            gitWatcher = _gitWatcher;
            _gitWatcher = null;
        }

        SafeRun(() => _smtcMonitor.IsEnabled = false);
        SafeRun(() => _voiceController.Disable());
        SafeDispose(_windowWatchGuard);
        SafeDispose(_otlpReceiver);
        SafeDispose(gitWatcher);
        SafeDispose(_acpAdapter);
        SafeDispose(_localLlmClient);
        SafeDispose(_stageRouter);
    }

    // ==================== Private Orchestration Helpers ====================

    private async Task<CompanionOrchestrationResult> OrchestrateAcceptedEventsAsync(
        string sourceChannel,
        int parsedCount,
        int duplicateCount,
        IReadOnlyList<CompanionTaskEvent> acceptedEvents,
        int? primarySourcePid,
        bool requiresManualApprovalHint,
        bool autoApprovalBlocked,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (acceptedEvents.Count == 0)
        {
            return new CompanionOrchestrationResult(
                Succeeded: true,
                SourceChannel: sourceChannel,
                ParsedEventCount: parsedCount,
                IngestedEventCount: 0,
                DuplicateOrStaleCount: duplicateCount,
                IsSuppressed: true,
                SuppressionReason: "全部事件均为重复或过期序号，已降噪忽略。",
                RequiresManualApproval: requiresManualApprovalHint,
                AutoApprovalBlocked: autoApprovalBlocked,
                CanAutoApprove: false,
                PrimaryEvent: null,
                AggregatedSnapshot: _eventAggregator.Snapshot(nowUtc),
                ReactionDecision: null,
                ShouldEmitBubble: false,
                ShouldTriggerStageAnimation: false,
                ShouldTriggerVoice: false,
                SessionTarget: null,
                RecordedMemoryEntryId: null,
                RecordedBiTemporalEdgeId: null,
                AcceptedEvents: Array.Empty<CompanionTaskEvent>(),
                DiagnosticMessage: "无新增有效事件。");
        }

        // Feed MeetingModeController for every accepted event so meeting suppression & pending approval tracking stay exact.
        bool meetingSuppressedAny = false;
        CompanionTaskEvent primaryEvent = acceptedEvents[^1];
        int bestPriority = -1;
        bool recoveredFromFailure = false;
        int failureStreakForPrimary = 0;

        for (int i = 0; i < acceptedEvents.Count; i++)
        {
            var ev = acceptedEvents[i];
            var receipt = _stageRouter.MeetingController.SubmitEvent(in ev, nowUtc);
            if (receipt.IsSuppressed)
                meetingSuppressedAny = true;

            int prio = GetStatusPriority(ev.Status);
            if (prio >= bestPriority)
            {
                bestPriority = prio;
                primaryEvent = ev;
            }

            var (streak, recovered) = UpdateFailureStreak(ev);
            if (ev.Equals(primaryEvent))
            {
                failureStreakForPrimary = streak;
                recoveredFromFailure = recovered;
            }
        }

        var aggSnapshot = _eventAggregator.Snapshot(nowUtc);
        var sessionTarget = _sessionLocator.Locate(in primaryEvent, primarySourcePid);
        bool requiresManualApproval = requiresManualApprovalHint
            || primaryEvent.Status == CompanionTaskStatus.AwaitingApproval
            || aggSnapshot.PendingApprovalCount > 0;

        // Determine silence / mode suppression
        var mode = CurrentMode;
        bool isMeeting = IsMeetingMode || meetingSuppressedAny;
        bool isAntiCheat = IsAntiCheatActive;
        bool isPaused = _stageRouter.IsUserPaused;

        bool suppressed = false;
        string? suppressionReason = null;

        if (isAntiCheat)
        {
            suppressed = true;
            suppressionReason = "反作弊全链路静默保护生效，已抑制舞台反应与提示气泡（不积压连播）。";
        }
        else if (isMeeting)
        {
            suppressed = true;
            suppressionReason = requiresManualApproval
                ? "会议/演示模式生效，已抑制即时提示并仅保留最新未过期审批摘要待退出后呈现。"
                : "会议/演示模式生效，已抑制并丢弃事件（退出后严禁连播积压动画/气泡）。";
        }
        else if (mode == CompanionMode.PureTool)
        {
            suppressed = true;
            suppressionReason = "纯工具模式仅保留只读聚合状态与会话定位，不触发伴侣推理、语音或 3D 舞台反应。";
        }
        else if (isPaused)
        {
            suppressed = true;
            suppressionReason = "伴侣已暂停，已抑制舞台反应与提示气泡。";
        }

        if (suppressed)
        {
            Interlocked.Add(ref _eventsSuppressedCount, acceptedEvents.Count);
            return new CompanionOrchestrationResult(
                Succeeded: true,
                SourceChannel: sourceChannel,
                ParsedEventCount: parsedCount,
                IngestedEventCount: acceptedEvents.Count,
                DuplicateOrStaleCount: duplicateCount,
                IsSuppressed: true,
                SuppressionReason: suppressionReason,
                RequiresManualApproval: requiresManualApproval,
                AutoApprovalBlocked: autoApprovalBlocked,
                CanAutoApprove: false,
                PrimaryEvent: primaryEvent,
                AggregatedSnapshot: aggSnapshot,
                ReactionDecision: null,
                ShouldEmitBubble: false,
                ShouldTriggerStageAnimation: false,
                ShouldTriggerVoice: false,
                SessionTarget: sessionTarget,
                RecordedMemoryEntryId: null,
                RecordedBiTemporalEdgeId: null,
                AcceptedEvents: acceptedEvents,
                DiagnosticMessage: suppressionReason);
        }

        // Non-suppressed path: compute constrained micro-reaction (default OFF => zero-network rule tree).
        var reactionKind = MapReactionEventKind(primaryEvent.Status, recoveredFromFailure);
        var reactionContext = new ReactionTriggerContext(
            EventKind: reactionKind,
            WorkspaceAlias: primaryEvent.WorkspaceAlias,
            ConsecutiveFailureCount: failureStreakForPrimary,
            IsOffline: true);

        var reaction = await EvaluateReactionAsync(reactionContext, cancellationToken).ConfigureAwait(false);

        bool canEmitBubble = CompanionModePolicy.IsAllowed(mode, CompanionCapability.StatusAndExpressions, CurrentConsents, isMeetingMode: false);
        bool canTriggerStage = CompanionModePolicy.IsAllowed(mode, CompanionCapability.BasicLocalMotion, CurrentConsents, isMeetingMode: false);
        bool canTriggerVoice = CompanionModePolicy.IsAllowed(mode, CompanionCapability.AutoVoice, CurrentConsents, isMeetingMode: false)
            && _voiceController.GetSnapshot().IsEnabled
            && !_voiceController.GetSnapshot().IsMuted;

        // Optional governed memory recording (only when explicitly enabled via options AND workspace tier policy).
        string? recordedMemId = null;
        string? recordedEdgeId = null;
        if (_autoRecordWorkspaceEventsToMemory
            && _memoryStore.GetPolicy().IsTierEnabled(MemoryTier.WorkspaceEvent)
            && primaryEvent.Status is CompanionTaskStatus.Succeeded or CompanionTaskStatus.Failed or CompanionTaskStatus.AwaitingApproval)
        {
            string safeTitle = $"{primaryEvent.Tool}:{primaryEvent.Status}";
            string safeSummary = string.IsNullOrWhiteSpace(primaryEvent.Summary)
                ? $"{primaryEvent.Tool} {primaryEvent.Status}"
                : primaryEvent.Summary!;
            var writeRes = RecordGovernedMemory(new GovernedMemoryWriteRequest(
                Tier: MemoryTier.WorkspaceEvent,
                Title: safeTitle,
                Content: safeSummary,
                Subject: primaryEvent.WorkspaceAlias,
                Predicate: "last_agent_status",
                Object: $"{primaryEvent.Tool}:{primaryEvent.Status}",
                Tags: [primaryEvent.Tool, primaryEvent.Status.ToString().ToLowerInvariant()],
                WorkspaceAlias: primaryEvent.WorkspaceAlias,
                Syncable: true,
                WriteToBiTemporalGraph: true));
            if (writeRes.Succeeded)
            {
                recordedMemId = writeRes.MemoryEntry?.Id;
                recordedEdgeId = writeRes.BiTemporalEdge?.EdgeId;
            }
        }

        return new CompanionOrchestrationResult(
            Succeeded: true,
            SourceChannel: sourceChannel,
            ParsedEventCount: parsedCount,
            IngestedEventCount: acceptedEvents.Count,
            DuplicateOrStaleCount: duplicateCount,
            IsSuppressed: false,
            SuppressionReason: null,
            RequiresManualApproval: requiresManualApproval,
            AutoApprovalBlocked: autoApprovalBlocked,
            CanAutoApprove: false,
            PrimaryEvent: primaryEvent,
            AggregatedSnapshot: aggSnapshot,
            ReactionDecision: reaction,
            ShouldEmitBubble: canEmitBubble,
            ShouldTriggerStageAnimation: canTriggerStage,
            ShouldTriggerVoice: canTriggerVoice,
            SessionTarget: sessionTarget,
            RecordedMemoryEntryId: recordedMemId,
            RecordedBiTemporalEdgeId: recordedEdgeId,
            AcceptedEvents: acceptedEvents,
            DiagnosticMessage: reaction.DiagnosticMessage);
    }

    private bool EnforceModeSubsystems(CompanionMode mode, CompanionExplicitConsents consents)
    {
        bool stoppedAny = false;
        bool meeting = IsMeetingMode;

        if (!CompanionModePolicy.IsAllowed(mode, CompanionCapability.ScreenSampling, consents, meeting))
        {
            if (_windowWatchGuard.IsAuthorized || _windowWatchGuard.IsCapturing)
                stoppedAny = true;
            _windowWatchGuard.RevokeAuthorization();
        }

        if (!CompanionModePolicy.IsAllowed(mode, CompanionCapability.Voice, consents, meeting)
            && !CompanionModePolicy.IsAllowed(mode, CompanionCapability.AutoVoice, consents, meeting))
        {
            if (_voiceController.GetSnapshot().IsEnabled)
                stoppedAny = true;
            _voiceController.Disable();
        }

        if (mode == CompanionMode.PureTool)
        {
            if (_otlpReceiver.IsRunning)
            {
                _otlpReceiver.Stop();
                stoppedAny = true;
            }

            GitRepoActivityWatcher? gitWatcher;
            IntPtr hwnd;
            lock (_gate)
            {
                gitWatcher = _gitWatcher;
                hwnd = _stageWindowHandle;
            }
            if (gitWatcher is { IsWatching: true })
            {
                gitWatcher.Stop();
                stoppedAny = true;
            }

            if (_smtcMonitor.IsEnabled)
            {
                _smtcMonitor.IsEnabled = false;
                stoppedAny = true;
            }

            _ecosystemLevers.DesktopLayer.ApplyMode(
                hwnd,
                DesktopLayerMode.Hidden,
                isMeetingMode: meeting,
                isAntiCheatActive: IsAntiCheatActive);
            UpdateSpout2Snapshot(meeting, IsAntiCheatActive, null);
        }
        else if (!IsSilenced)
        {
            _smtcMonitor.IsEnabled = true;
        }

        return stoppedAny;
    }

    private void ApplyAtomicSilenceSubsystems(
        bool meetingActive,
        bool antiCheatActive,
        IEnumerable<string>? runningProcessNames)
    {
        // 2. Single-window watch guard: stop capture immediately & zero transient scratch buffers
        _windowWatchGuard.SetMeetingMode(true);

        // 3. Voice controller: immediately halt mic/playback (never leaves mic hot)
        _voiceController.SetMeetingMode(true);

        // 4. Ecosystem levers: hide WorkerW/TOPMOST & block Spout2 zero-copy share
        IntPtr hwnd;
        lock (_gate)
            hwnd = _stageWindowHandle;

        _ecosystemLevers.DesktopLayer.ApplyMode(
            hwnd,
            DesktopLayerMode.Hidden,
            isMeetingMode: meetingActive,
            isAntiCheatActive: antiCheatActive,
            runningProcessNames: runningProcessNames);

        UpdateSpout2Snapshot(meetingActive, antiCheatActive, runningProcessNames);
    }

    private void ApplySilenceReleaseOrRemain(
        bool meetingActive,
        bool antiCheatActive,
        IEnumerable<string>? runningProcessNames)
    {
        bool stillSilenced = meetingActive || antiCheatActive;
        if (stillSilenced)
        {
            ApplyAtomicSilenceSubsystems(meetingActive, antiCheatActive, runningProcessNames);
            return;
        }

        _windowWatchGuard.SetMeetingMode(false);
        _voiceController.SetMeetingMode(false);

        IntPtr hwnd;
        DesktopLayerMode preferredLayer;
        lock (_gate)
        {
            hwnd = _stageWindowHandle;
            preferredLayer = _preferredDesktopLayerMode;
        }

        if (CurrentMode != CompanionMode.PureTool && !_stageRouter.IsUserPaused && hwnd != IntPtr.Zero && preferredLayer != DesktopLayerMode.Hidden)
        {
            _ecosystemLevers.DesktopLayer.ApplyMode(
                hwnd,
                preferredLayer,
                isMeetingMode: false,
                isAntiCheatActive: false,
                runningProcessNames: runningProcessNames);
        }

        UpdateSpout2Snapshot(false, false, runningProcessNames);
    }

    private void UpdateSpout2Snapshot(bool meetingActive, bool antiCheatActive, IEnumerable<string>? runningProcessNames)
    {
        var decision = _ecosystemLevers.EvaluateSpout2(new Spout2ShareContext(
            IsMeetingMode: meetingActive,
            IsAntiCheatActive: antiCheatActive,
            RunningProcessNames: runningProcessNames));
        lock (_gate)
            _lastSpout2Decision = decision;
    }

    private Spout2ShareDecision GetLastSpout2Decision()
    {
        lock (_gate)
            return _lastSpout2Decision;
    }

    private void OnMeetingControllerStateChanged(MeetingModeSnapshot snapshot)
    {
        if (IsDisposed) return;

        bool alreadySyncing;
        lock (_gate)
            alreadySyncing = _isSynchronizingSilence;
        if (alreadySyncing)
            return;

        // Synchronize full-chain silence even when meeting mode is toggled directly via AetherControlCenterForm.
        if (snapshot.IsActive)
        {
            ApplyAtomicSilenceSubsystems(
                meetingActive: true,
                antiCheatActive: _stageRouter.IsAntiCheatActive,
                runningProcessNames: null);
        }
        else
        {
            ApplySilenceReleaseOrRemain(
                meetingActive: false,
                antiCheatActive: _stageRouter.IsAntiCheatActive,
                runningProcessNames: null);
        }
    }

    private void OnStageRouterStatusChanged(StageRouterStatusSnapshot snapshot)
    {
        if (IsDisposed) return;

        bool alreadySwitching;
        lock (_gate)
            alreadySwitching = _isSwitchingMode;
        if (alreadySwitching)
            return;

        // If user switched back to PureTool directly via AetherControlCenterForm, stop high-sensitivity subsystems.
        if (snapshot.CompanionMode == CompanionMode.PureTool)
        {
            EnforceModeSubsystems(CompanionMode.PureTool, CurrentConsents);
        }
    }

    private void OnOtlpEventReceived(CompanionTaskEvent ev)
    {
        if (IsDisposed) return;
        Interlocked.Increment(ref _eventsProcessedCount);
        Interlocked.Increment(ref _eventsIngestedCount);
        var receipt = _stageRouter.MeetingController.SubmitEvent(in ev, SafeUtcNow());
        if (receipt.IsSuppressed || IsAntiCheatActive || CurrentMode == CompanionMode.PureTool)
            Interlocked.Increment(ref _eventsSuppressedCount);
    }

    private void InvokeHideAllTopMostHooks(Action? optionsCallback)
    {
        try { optionsCallback?.Invoke(); } catch { }
        try { _externalHideAllTopMostWindows?.Invoke(); } catch { }
    }

    private void InvokeStopCaptureHooks(string reason, Action<string>? optionsCallback)
    {
        try { optionsCallback?.Invoke(reason); } catch { }
        try { _externalStopCaptureRequested?.Invoke(reason); } catch { }
    }

    private CompanionOrchestrationResult BuildFailedOrchestration(
        string channel,
        DateTime now,
        string message,
        bool autoApprovalBlocked = false) =>
        new(
            Succeeded: false,
            SourceChannel: channel,
            ParsedEventCount: 0,
            IngestedEventCount: 0,
            DuplicateOrStaleCount: 0,
            IsSuppressed: true,
            SuppressionReason: message,
            RequiresManualApproval: false,
            AutoApprovalBlocked: autoApprovalBlocked,
            CanAutoApprove: false,
            PrimaryEvent: null,
            AggregatedSnapshot: _eventAggregator.Snapshot(now),
            ReactionDecision: null,
            ShouldEmitBubble: false,
            ShouldTriggerStageAnimation: false,
            ShouldTriggerVoice: false,
            SessionTarget: null,
            RecordedMemoryEntryId: null,
            RecordedBiTemporalEdgeId: null,
            AcceptedEvents: Array.Empty<CompanionTaskEvent>(),
            DiagnosticMessage: message);

    private long NextHookSequence() => Interlocked.Increment(ref _hookSeqCounter);

    private bool IsDuplicateHookPayload(string canonicalHash)
    {
        lock (_gate)
            return _seenHookHashes.Contains(canonicalHash);
    }

    private void RememberHookPayloadHash(string canonicalHash)
    {
        lock (_gate)
        {
            if (_seenHookHashes.Add(canonicalHash))
            {
                _hookHashOrder.Enqueue(canonicalHash);
                while (_hookHashOrder.Count > MaxHookDedupEntries)
                {
                    var oldest = _hookHashOrder.Dequeue();
                    _seenHookHashes.Remove(oldest);
                }
            }
        }
    }

    private (int ConsecutiveFailures, bool RecoveredFromFailure) UpdateFailureStreak(in CompanionTaskEvent ev)
    {
        string key = $"{ev.Tool}:{ev.SessionId}";
        lock (_gate)
        {
            if (ev.Status == CompanionTaskStatus.Failed)
            {
                int next = _consecutiveFailuresBySession.TryGetValue(key, out var cur) ? cur + 1 : 1;
                _consecutiveFailuresBySession[key] = next;
                return (next, false);
            }

            if (ev.Status == CompanionTaskStatus.Succeeded)
            {
                bool hadFailures = _consecutiveFailuresBySession.TryGetValue(key, out var prev) && prev > 0;
                _consecutiveFailuresBySession[key] = 0;
                return (0, hadFailures);
            }

            int existing = _consecutiveFailuresBySession.TryGetValue(key, out var c) ? c : 0;
            return (existing, false);
        }
    }

    private static CompanionReactionEventKind MapReactionEventKind(CompanionTaskStatus status, bool recoveredFromFailure) => status switch
    {
        CompanionTaskStatus.AwaitingApproval => CompanionReactionEventKind.ApprovalPending,
        CompanionTaskStatus.Failed => CompanionReactionEventKind.TaskFailed,
        CompanionTaskStatus.Succeeded => recoveredFromFailure
            ? CompanionReactionEventKind.BuildRecovered
            : CompanionReactionEventKind.TaskSucceeded,
        _ => CompanionReactionEventKind.IdleTick
    };

    private static int GetStatusPriority(CompanionTaskStatus status) => status switch
    {
        CompanionTaskStatus.AwaitingApproval => 5,
        CompanionTaskStatus.Failed => 4,
        CompanionTaskStatus.Running => 3,
        CompanionTaskStatus.Unknown => 2,
        CompanionTaskStatus.Succeeded => 1,
        _ => 0
    };

    private static bool HasExplicitSequenceField(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        if (root.TryGetProperty("seq", out _) || root.TryGetProperty("sequence", out _))
            return true;
        if (root.TryGetProperty("payload", out var payload)
            && payload.ValueKind == JsonValueKind.Object
            && (payload.TryGetProperty("seq", out _) || payload.TryGetProperty("sequence", out _)))
        {
            return true;
        }
        return false;
    }

    private static bool ContainsUnauthorizedAutoApproveDirective(JsonElement element, int depth = 0)
    {
        if (depth > 8) return false;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (AutoApproveDirectiveKeys.Contains(prop.Name))
                    {
                        if (prop.Value.ValueKind == JsonValueKind.True)
                            return true;
                        if (prop.Value.ValueKind == JsonValueKind.String
                            && prop.Value.GetString()?.Trim() is "true" or "1" or "yes" or "allow" or "approve")
                        {
                            return true;
                        }
                    }

                    if (string.Equals(prop.Name, "action", StringComparison.OrdinalIgnoreCase)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && prop.Value.GetString()?.Trim() is { } act
                        && (act.Equals("auto_approve", StringComparison.OrdinalIgnoreCase)
                            || act.Equals("approve_on_behalf", StringComparison.OrdinalIgnoreCase)
                            || act.Equals("execute_tool", StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }

                    if (ContainsUnauthorizedAutoApproveDirective(prop.Value, depth + 1))
                        return true;
                }
                return false;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (ContainsUnauthorizedAutoApproveDirective(item, depth + 1))
                        return true;
                }
                return false;

            default:
                return false;
        }
    }

    private static string ComputeCanonicalElementHash(JsonElement root)
    {
        var sb = new StringBuilder(256);
        AppendCanonicalJson(root, sb, 0);
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void AppendCanonicalJson(JsonElement el, StringBuilder sb, int depth)
    {
        if (depth > 16)
        {
            sb.Append("null");
            return;
        }

        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                bool firstProp = true;
                foreach (var prop in el.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!firstProp) sb.Append(',');
                    firstProp = false;
                    sb.Append(JsonSerializer.Serialize(prop.Name));
                    sb.Append(':');
                    AppendCanonicalJson(prop.Value, sb, depth + 1);
                }
                sb.Append('}');
                break;

            case JsonValueKind.Array:
                sb.Append('[');
                bool firstItem = true;
                foreach (var item in el.EnumerateArray())
                {
                    if (!firstItem) sb.Append(',');
                    firstItem = false;
                    AppendCanonicalJson(item, sb, depth + 1);
                }
                sb.Append(']');
                break;

            default:
                sb.Append(el.GetRawText());
                break;
        }
    }

    private static List<string> CollectRequestTexts(GovernedMemoryWriteRequest request)
    {
        var texts = new List<string>(8);
        void AddIfText(string? s)
        {
            if (!string.IsNullOrWhiteSpace(s))
                texts.Add(s);
        }

        AddIfText(request.Id);
        AddIfText(request.Title);
        AddIfText(request.Content);
        AddIfText(request.Subject);
        AddIfText(request.Predicate);
        AddIfText(request.Object);
        AddIfText(request.WorkspaceAlias);

        if (request.Tags is not null)
        {
            foreach (var t in request.Tags)
                AddIfText(t);
        }

        if (request.Metadata is not null)
        {
            foreach (var kv in request.Metadata)
            {
                AddIfText(kv.Key);
                AddIfText(kv.Value);
            }
        }

        return texts;
    }

    private static IReadOnlyList<string> NormalizeAllowlist(IReadOnlyList<string>? custom, IReadOnlyList<string> fallback)
    {
        if (custom is null || custom.Count == 0)
            return fallback;

        var clean = custom
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return clean.Length > 0 ? clean : fallback;
    }

    private DateTime SafeUtcNow()
    {
        try { return _utcNow(); }
        catch { return DateTime.UtcNow; }
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        if (disposable is null) return;
        try { disposable.Dispose(); } catch { }
    }

    private static void SafeRun(Action action)
    {
        try { action(); } catch { }
    }
}
