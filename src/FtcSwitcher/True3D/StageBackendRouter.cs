using System.Drawing;
using FtcSwitcher.Companion;

namespace FtcSwitcher.True3D;

/// <summary>
/// User- or policy-selected backend routing preference for Project AETHER stage orchestration.
/// </summary>
internal enum StageBackendPreference
{
    Auto = 0,
    WebView2 = 1,
    NativeD3D11 = 2,
    Rive2D = 3,
    PngTuber = 4,
    Static = 5
}

/// <summary>
/// Concrete stage runtime candidate in the unified fallback hierarchy (00 §4.2):
/// <c>WebView2 (Group C) -&gt; NativeD3D11 (Group A) -&gt; Rive2D / PngTuber (Light 2D) -&gt; Static</c>.
/// </summary>
internal enum StageBackendRoute
{
    WebView2 = 0,
    NativeD3D11 = 1,
    Rive2D = 2,
    PngTuber = 3,
    Static = 4
}

internal sealed record BackendCircuitState(
    StageBackendRoute Route,
    int ConsecutiveFailures,
    int TotalFailures,
    bool IsDisabledForSession,
    string? LastFailureReason,
    DateTime? LastFailureUtc);

internal sealed record StageFallbackRecord(
    DateTime TimestampUtc,
    StageBackendRoute FromRoute,
    StageBackendRoute ToRoute,
    string Reason,
    bool CircuitTripped);

internal sealed record StageRouteSwitchResult(
    bool Succeeded,
    StageBackendPreference RequestedPreference,
    StageBackendRoute ActiveRoute,
    StageBackendKind ActiveBackendKind,
    StageRunState RunState,
    bool FellBack,
    string Message);

internal sealed record StageRedetectResult(
    bool Succeeded,
    LocalDeviceCalibration Calibration,
    StageQualityTier PreviousTier,
    StageQualityTier CurrentTier,
    bool IsSoftwareRendering,
    bool CalibrationSavedLocally,
    string CalibrationPath,
    string Message);

internal sealed record StageRouterStatusSnapshot(
    StageSettingsViewModel SettingsViewModel,
    StageBackendPreference Preference,
    StageBackendRoute ActiveRoute,
    StageBackendKind ActiveBackendKind,
    string ActiveRouteDisplayName,
    bool IsBackendReady,
    StageRunState RunState,
    StageQualityTier CurrentTier,
    StageQualityTier? UserMaxTier,
    bool IsSoftwareRendering,
    CompanionMode CompanionMode,
    bool IsUserPaused,
    bool IsMeetingMode,
    bool IsAntiCheatActive,
    string? AntiCheatReason,
    bool IsSessionLocked,
    bool IsDeviceLost,
    bool IsTopMostHidden,
    bool IsVramBudgetUnknown,
    string CalibrationPath,
    bool IsCalibrationLocalOnly,
    LocalDeviceCalibration Calibration,
    IReadOnlyDictionary<StageBackendRoute, BackendCircuitState> CircuitStates,
    IReadOnlyList<StageFallbackRecord> FallbackHistory,
    DesktopSpatialPlan? LastSpatialPlan,
    ProactiveDecisionResult? LastProactiveDecision,
    MeetingModeSnapshot MeetingSnapshot);

internal sealed record StageBackendRouterOptions(
    LocalDeviceCalibration? InitialCalibration = null,
    string? CalibrationFilePath = null,
    bool PersistLocalCalibration = false,
    bool IsSoftwareRendering = false,
    CompanionMode InitialCompanionMode = CompanionMode.PureTool,
    StageBackendPreference InitialPreference = StageBackendPreference.Auto,
    int MaxRetriesPerCandidate = 1,
    bool InitialRemoteControlEnabled = false,
    WebView2StageHostOptions? WebView2Options = null,
    byte[]? InitialRiveAssetBytes = null,
    string InitialRiveAssetId = "companion.riv",
    Func<StageBackendRoute, IStageBackend?>? BackendFactory = null,
    Func<LocalDeviceCalibration>? RedetectCalibrationProvider = null,
    Func<DateTime>? UtcNow = null,
    StageQualityGovernorOptions? GovernorOptions = null,
    DesktopSpatialPlannerOptions? SpatialOptions = null,
    ProactiveBehaviorOptions? ProactiveOptions = null,
    MeetingModeController? MeetingController = null,
    DesktopSpatialPlanner? SpatialPlanner = null,
    CompanionProactiveBehaviorEngine? ProactiveEngine = null,
    Action? OnHideAllTopMostWindows = null,
    Action<string>? OnStopCaptureRequested = null)
{
    public static StageBackendRouterOptions Default { get; } = new();
}

/// <summary>
/// Always-available zero-GPU static fallback stage backend (00 §3.2, §4.2).
/// </summary>
internal sealed class StaticStageBackend : IStageBackend
{
    private readonly object _gate = new();
    private readonly List<StageRunState> _runStateHistory = new();
    private StageRunState _runState = StageRunState.S0Active;
    private Rectangle _lastBounds = new(0, 0, 224, 224);
    private IntPtr _lastOwnerHwnd;
    private bool _isReady;
    private bool _isVisible;
    private bool _isTopMost;
    private int _hideImmediateCount;
    private Gpu3DStatePacket _lastState;
    private bool _disposed;

    public StageCapabilities Capabilities { get; } = new(
        Kind: StageBackendKind.Static,
        Version: StageProtocolVersion.Current,
        SupportsVrm10: false,
        SupportsDepthVfx: false,
        SupportsLive2DSlot: false,
        SupportsPngTuber: false,
        SupportsRive: false,
        SupportsCompositionHosting: false,
        SupportsSteppedAnimation: false);

    public bool IsReady { get { lock (_gate) return !_disposed && _isReady; } }
    public StageRunState RunState { get { lock (_gate) return _runState; } }
    public Rectangle LastBounds { get { lock (_gate) return _lastBounds; } }
    public bool IsVisible { get { lock (_gate) return _isVisible; } }
    public bool IsTopMost { get { lock (_gate) return _isTopMost; } }
    public int HideImmediateCount { get { lock (_gate) return _hideImmediateCount; } }
    public Gpu3DStatePacket LastState { get { lock (_gate) return _lastState; } }
    public IReadOnlyList<StageRunState> RunStateHistory { get { lock (_gate) return _runStateHistory.ToArray(); } }

    public Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(false);
            _lastBounds = initialBounds;
            _lastOwnerHwnd = ownerHwnd;
            _isReady = true;
            _isVisible = true;
            _isTopMost = true;
            _runState = StageRunState.S0Active;
            _runStateHistory.Add(StageRunState.S0Active);
            return Task.FromResult(true);
        }
    }

    public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _lastBounds = bounds;
            _lastOwnerHwnd = ownerHwnd;
            _isVisible = visible && _runState != StageRunState.S3Hibernated;
            _isTopMost = topMost && _isVisible;
        }
    }

    public void PushState(in Gpu3DStatePacket state)
    {
        lock (_gate)
        {
            if (_disposed || _runState == StageRunState.S3Hibernated) return;
            _lastState = state;
        }
    }

    public void RequestHideImmediate()
    {
        lock (_gate)
        {
            _isVisible = false;
            _isTopMost = false;
            _hideImmediateCount++;
        }
    }

    public void SetRunState(StageRunState state)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _runState = state;
            _runStateHistory.Add(state);
            if (state == StageRunState.S3Hibernated)
            {
                _isReady = false;
                _isVisible = false;
                _isTopMost = false;
            }
            else if (state == StageRunState.S2Frozen)
            {
                _isVisible = false;
                _isTopMost = false;
            }
            else if (state is StageRunState.S0Active or StageRunState.S1Idle)
            {
                _isReady = true;
                _isVisible = true;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _isReady = false;
            _isVisible = false;
            _isTopMost = false;
        }
    }
}

/// <summary>
/// Adapts any lightweight <see cref="ICompanion2DBackend"/> (<see cref="RiveViewModelBridge"/> or
/// <see cref="PngTuberFallbackBackend"/>) into the unified <see cref="IStageBackend"/> lifecycle.
/// </summary>
internal sealed class Companion2DStageBackendAdapter : IStageBackend
{
    private readonly object _gate = new();
    private readonly ICompanion2DBackend _inner;
    private readonly bool _ownsInner;
    private readonly byte[]? _riveAssetBytes;
    private readonly string _riveAssetId;

    private StageRunState _runState = StageRunState.S0Active;
    private Rectangle _lastBounds = new(0, 0, 224, 224);
    private bool _started;
    private bool _isVisible;
    private bool _isTopMost;
    private Companion2DRenderFrame? _lastFrame;
    private bool _disposed;

    public Companion2DStageBackendAdapter(
        ICompanion2DBackend inner,
        bool ownsInner = true,
        byte[]? riveAssetBytes = null,
        string riveAssetId = "companion.riv")
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _ownsInner = ownsInner;
        _riveAssetBytes = riveAssetBytes;
        _riveAssetId = string.IsNullOrWhiteSpace(riveAssetId) ? "companion.riv" : riveAssetId;
    }

    public StageCapabilities Capabilities => _inner.Capabilities;
    public Companion2DBackendKind Companion2DKind => _inner.Kind;
    public Companion2DRenderFrame? LastFrame { get { lock (_gate) return _lastFrame; } }
    public StageRunState RunState { get { lock (_gate) return _runState; } }
    public bool IsVisible { get { lock (_gate) return _isVisible; } }
    public bool IsTopMost { get { lock (_gate) return _isTopMost; } }

    public bool IsReady
    {
        get
        {
            lock (_gate)
                return !_disposed && _started && _runState != StageRunState.S3Hibernated && _inner.IsReady;
        }
    }

    public Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(false);
            _lastBounds = initialBounds;

            if (_inner is RiveViewModelBridge rive && !rive.IsReady)
            {
                if (_riveAssetBytes is null || _riveAssetBytes.Length == 0)
                    return Task.FromResult(false);
                if (!rive.TryLoadRiv(_riveAssetBytes, _riveAssetId, out _))
                    return Task.FromResult(false);
            }

            if (!_inner.IsReady)
                return Task.FromResult(false);

            _started = true;
            _runState = StageRunState.S0Active;
            _isVisible = true;
            _isTopMost = true;
            _lastFrame = _inner.Evaluate(new Companion2DInputSignal(IsHidden: false), 0.016);
            return Task.FromResult(true);
        }
    }

    public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _lastBounds = bounds;
            _isVisible = visible && _runState != StageRunState.S3Hibernated;
            _isTopMost = topMost && _isVisible;
            if (!_isVisible)
                _lastFrame = _inner.Evaluate(new Companion2DInputSignal(IsHidden: true), 0.0);
        }
    }

    public void PushState(in Gpu3DStatePacket state)
    {
        lock (_gate)
        {
            if (_disposed || !_started || _runState is StageRunState.S2Frozen or StageRunState.S3Hibernated)
                return;

            var signal = new Companion2DInputSignal(
                IsSpeaking: state.EnergyPulse >= 0.25f,
                SpeechLevel: Math.Clamp(state.EnergyPulse, 0f, 1f),
                ForceBlink: state.BlinkT >= 0.5f,
                IsHoldingSign: (state.Flags & 0x8u) != 0,
                IsHidden: !_isVisible);
            _lastFrame = _inner.Evaluate(in signal, 0.016);
        }
    }

    public void RequestHideImmediate()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _isVisible = false;
            _isTopMost = false;
            _lastFrame = _inner.Evaluate(new Companion2DInputSignal(IsHidden: true), 0.0);
        }
    }

    public void SetRunState(StageRunState state)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _runState = state;
            if (state == StageRunState.S3Hibernated)
            {
                _started = false;
                _isVisible = false;
                _isTopMost = false;
                _lastFrame = _inner.Evaluate(new Companion2DInputSignal(IsHidden: true), 0.0);
                _inner.Reset();
            }
            else if (state == StageRunState.S2Frozen)
            {
                _isVisible = false;
                _isTopMost = false;
                _lastFrame = _inner.Evaluate(new Companion2DInputSignal(IsHidden: true), 0.0);
            }
            else if (state is StageRunState.S0Active or StageRunState.S1Idle)
            {
                if (_inner.IsReady)
                {
                    _started = true;
                    _isVisible = true;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _started = false;
            _isVisible = false;
            _isTopMost = false;
        }
        if (_ownsInner)
        {
            try { _inner.Dispose(); } catch { }
        }
    }
}

/// <summary>
/// Unified Project AETHER stage backend router (00 §3.2–3.3, §4.2–4.3, §5.2).
/// Orchestrates the multi-candidate fallback hierarchy
/// (<c>WebView2 -&gt; NativeD3D11 -&gt; Rive2D / PngTuber -&gt; Static</c>),
/// enforces single-retry + per-session circuit-breaker disablement,
/// wires <see cref="StageQualityGovernor"/>, <see cref="AntiCheatVisibilityGuard"/>,
/// <see cref="LocalDeviceCalibration"/> (strictly local-only, never cloud-synced),
/// <see cref="DesktopSpatialPlanner"/> (heterogeneous-DPI Portal Hop &gt;= 1.0s),
/// <see cref="CompanionProactiveBehaviorEngine"/>, and <see cref="MeetingModeController"/>.
/// Never loads GPU DLLs (<c>d3d11.dll</c>/<c>dxgi.dll</c>) inside the main process.
/// </summary>
internal sealed class StageBackendRouter : IDisposable
{
    private sealed class MutableCircuitState
    {
        public int ConsecutiveFailures;
        public int TotalFailures;
        public bool IsDisabledForSession;
        public string? LastFailureReason;
        public DateTime? LastFailureUtc;

        public BackendCircuitState ToSnapshot(StageBackendRoute route) =>
            new(route, ConsecutiveFailures, TotalFailures, IsDisabledForSession, LastFailureReason, LastFailureUtc);
    }

    private const int MaxFallbackHistoryEntries = 64;

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly StageBackendRouterOptions _options;
    private readonly Func<StageBackendRoute, IStageBackend?> _backendFactory;
    private readonly MeetingModeController _meetingController;
    private readonly bool _ownsMeetingController;
    private readonly DesktopSpatialPlanner _spatialPlanner;
    private readonly CompanionProactiveBehaviorEngine _proactiveEngine;
    private readonly Dictionary<StageBackendRoute, MutableCircuitState> _circuits;
    private readonly List<StageFallbackRecord> _fallbackHistory = new();
    private readonly Action? _onHideAllTopMostWindows;
    private readonly Action<string>? _onStopCaptureRequested;
    private readonly string _calibrationPath;
    private readonly bool _persistLocalCalibration;
    private readonly int _maxRetriesPerCandidate;

    private StageQualityGovernor _governor;
    private LocalDeviceCalibration _calibration;
    private bool _isSoftwareRendering;
    private CompanionMode _companionMode;
    private StageBackendPreference _preference;
    private StageBackendRoute _activeRoute = StageBackendRoute.Static;
    private IStageBackend? _activeBackend;
    private Rectangle _lastBounds = new(120, 120, 320, 420);
    private IntPtr _lastOwnerHwnd;
    private bool _hasActivationRequest;

    private bool _isUserPaused;
    private bool _isAntiCheatActive;
    private string? _antiCheatReason;
    private bool _isSessionLocked;
    private bool _isDeviceLost;
    private bool _isSpecifiedGameRunning;
    private bool _isRedetecting;
    private bool _isVramBudgetUnknown;
    private bool _isTopMostHidden = true;

    private DesktopSpatialPlan? _lastSpatialPlan;
    private ProactiveDecisionResult? _lastProactiveDecision;
    private int _immediateS3Count;
    private int _topMostHideCount;
    private int _portalHopCommitCount;
    private int _portalHopOutputLostCount;
    private bool _disposed;

    public StageBackendRouter(StageBackendRouterOptions? options = null)
    {
        _options = options ?? StageBackendRouterOptions.Default;
        _utcNow = _options.UtcNow ?? (() => DateTime.UtcNow);
        _maxRetriesPerCandidate = Math.Clamp(_options.MaxRetriesPerCandidate, 0, 3);
        _persistLocalCalibration = _options.PersistLocalCalibration;
        _onHideAllTopMostWindows = _options.OnHideAllTopMostWindows;
        _onStopCaptureRequested = _options.OnStopCaptureRequested;
        _backendFactory = _options.BackendFactory ?? CreateDefaultBackend;

        _calibrationPath = ResolveLocalOnlyCalibrationPath(_options.CalibrationFilePath);
        _isSoftwareRendering = _options.IsSoftwareRendering;
        _calibration = ResolveInitialCalibration(_options, _calibrationPath, _isSoftwareRendering);

        _governor = StageQualityGovernor.FromCalibration(
            _calibration,
            isSoftwareRendering: _isSoftwareRendering,
            utcNow: _utcNow,
            options: _options.GovernorOptions);

        _companionMode = _options.InitialCompanionMode;
        _preference = _isSoftwareRendering || _calibration.UserMaxTier == StageQualityTier.Static
            ? StageBackendPreference.Static
            : _options.InitialPreference;

        if (_options.MeetingController is not null)
        {
            _meetingController = _options.MeetingController;
            _ownsMeetingController = false;
        }
        else
        {
            _meetingController = new MeetingModeController(_utcNow, _options.InitialRemoteControlEnabled);
            _ownsMeetingController = true;
        }

        _spatialPlanner = _options.SpatialPlanner ?? new DesktopSpatialPlanner(_utcNow, _options.SpatialOptions);
        _proactiveEngine = _options.ProactiveEngine ?? new CompanionProactiveBehaviorEngine(_utcNow, _options.ProactiveOptions);

        _circuits = new Dictionary<StageBackendRoute, MutableCircuitState>
        {
            [StageBackendRoute.WebView2] = new(),
            [StageBackendRoute.NativeD3D11] = new(),
            [StageBackendRoute.Rive2D] = new(),
            [StageBackendRoute.PngTuber] = new(),
            [StageBackendRoute.Static] = new()
        };

        _meetingController.StateChanged += OnMeetingModeChanged;

        if (_companionMode == CompanionMode.PureTool || _meetingController.IsActive)
        {
            _governor.EvaluateRunState(BuildRunStateInputLocked());
            _isTopMostHidden = true;
        }
    }

    public event Action<StageRouterStatusSnapshot>? StatusChanged;

    public StageQualityGovernor Governor { get { lock (_gate) return _governor; } }
    public MeetingModeController MeetingController => _meetingController;
    public DesktopSpatialPlanner SpatialPlanner => _spatialPlanner;
    public CompanionProactiveBehaviorEngine ProactiveEngine => _proactiveEngine;
    public string CalibrationPath => _calibrationPath;
    public bool IsCalibrationLocalOnly => true;
    public StageBackendPreference PreferredBackend { get { lock (_gate) return _preference; } }
    public StageBackendRoute ActiveRoute { get { lock (_gate) return _activeRoute; } }
    public StageBackendKind ActiveBackendKind { get { lock (_gate) return ToStageBackendKind(_activeRoute); } }
    public IStageBackend? ActiveBackend { get { lock (_gate) return _activeBackend; } }
    public CompanionMode CompanionMode { get { lock (_gate) return _companionMode; } }
    public StageRunState RunState { get { lock (_gate) return _governor.RunState; } }
    public StageQualityTier CurrentTier { get { lock (_gate) return _governor.CurrentTier; } }
    public StageQualityTier? UserMaxTier { get { lock (_gate) return _governor.UserMaxTier; } }
    public bool IsSoftwareRendering { get { lock (_gate) return _isSoftwareRendering; } }
    public bool IsUserPaused { get { lock (_gate) return _isUserPaused; } }
    public bool IsAntiCheatActive { get { lock (_gate) return _isAntiCheatActive; } }
    public bool IsMeetingMode => _meetingController.IsActive;
    public bool IsTopMostHidden { get { lock (_gate) return _isTopMostHidden; } }
    public int ImmediateS3TransitionCount { get { lock (_gate) return _immediateS3Count; } }
    public int TopMostHideInvocationCount { get { lock (_gate) return _topMostHideCount; } }
    public int PortalHopCommitCount { get { lock (_gate) return _portalHopCommitCount; } }
    public int PortalHopOutputLostCount { get { lock (_gate) return _portalHopOutputLostCount; } }
    public LocalDeviceCalibration LocalCalibration { get { lock (_gate) return _calibration; } }

    public static StageBackendKind ToStageBackendKind(StageBackendRoute route) => route switch
    {
        StageBackendRoute.WebView2 => StageBackendKind.WebView2,
        StageBackendRoute.NativeD3D11 => StageBackendKind.LegacyD3D11,
        StageBackendRoute.Rive2D => StageBackendKind.Rive,
        StageBackendRoute.PngTuber => StageBackendKind.Static,
        StageBackendRoute.Static => StageBackendKind.Static,
        _ => StageBackendKind.Static
    };

    public static string FormatRouteName(StageBackendRoute route) => route switch
    {
        StageBackendRoute.WebView2 => "WebView2（C 组）",
        StageBackendRoute.NativeD3D11 => "DX11 原生（A 组保底）",
        StageBackendRoute.Rive2D => "Rive 2D（轻量 2D）",
        StageBackendRoute.PngTuber => "PNGTuber（轻量 2D）",
        StageBackendRoute.Static => "静态兜底",
        _ => route.ToString()
    };

    public static string FormatPreferenceName(StageBackendPreference pref) => pref switch
    {
        StageBackendPreference.Auto => "自动（WebView2 → DX11 → 轻量2D → 静态）",
        StageBackendPreference.WebView2 => "优先 WebView2（C 组）",
        StageBackendPreference.NativeD3D11 => "优先 DX11 原生（A 组）",
        StageBackendPreference.Rive2D => "优先 Rive 2D",
        StageBackendPreference.PngTuber => "优先 PNGTuber",
        StageBackendPreference.Static => "静态优先",
        _ => pref.ToString()
    };

    public bool IsRouteDisabledForSession(StageBackendRoute route)
    {
        lock (_gate)
            return _circuits.TryGetValue(route, out var c) && c.IsDisabledForSession;
    }

    public BackendCircuitState GetCircuitState(StageBackendRoute route)
    {
        lock (_gate)
            return _circuits[route].ToSnapshot(route);
    }

    public IReadOnlyList<StageFallbackRecord> GetFallbackHistory()
    {
        lock (_gate)
            return _fallbackHistory.ToArray();
    }

    public IReadOnlyList<StageBackendRoute> GetCandidateChain()
    {
        lock (_gate)
            return BuildCandidateOrderLocked(_preference);
    }

    /// <summary>
    /// Updates the four-mode companion policy (<see cref="CompanionMode"/>).
    /// Entering <see cref="CompanionMode.PureTool"/> immediately hibernates and disposes any running stage.
    /// </summary>
    public StageRunStateDecision SetCompanionMode(CompanionMode mode)
    {
        IStageBackend? toDispose = null;
        StageRunStateDecision decision;
        bool hideTopMost = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageRunStateDecision(_governor.RunState, StageRunState.S3Hibernated, false, true, true, "路由器已释放");
            }

            _companionMode = mode;
            if (mode == CompanionMode.PureTool)
            {
                toDispose = _activeBackend;
                _activeBackend = null;
                _activeRoute = StageBackendRoute.Static;
                _isTopMostHidden = true;
                _immediateS3Count++;
                _topMostHideCount++;
                hideTopMost = true;
                decision = _governor.EvaluateRunState(new StageRunStateInput(IsUserPaused: true));
            }
            else
            {
                decision = _governor.EvaluateRunState(BuildRunStateInputLocked(hasRecentInteraction: !_isUserPaused && !IsHardBlockedLocked()));
                if (decision.CurrentState == StageRunState.S3Hibernated || decision.ShouldHideTopMost)
                {
                    _isTopMostHidden = true;
                    hideTopMost = true;
                }
            }
        }

        if (toDispose is not null)
        {
            SafeHideAndHibernateBackend(toDispose);
            SafeDisposeBackend(toDispose);
        }

        if (hideTopMost)
        {
            InvokeHideAllTopMostWindows("切换至纯工具模式");
            SyncProactiveConstraints();
        }

        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Starts or ensures the best eligible stage backend is active following the candidate chain
    /// and single-retry per-session circuit-breaker rules (00 §4.3).
    /// </summary>
    public async Task<StageRouteSwitchResult> StartOrEnsureActiveBackendAsync(
        Rectangle initialBounds,
        IntPtr ownerHwnd = default,
        int timeoutMs = 6000)
    {
        StageBackendPreference requestedPref;
        IReadOnlyList<StageBackendRoute> chain;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageRouteSwitchResult(
                    Succeeded: false,
                    RequestedPreference: _preference,
                    ActiveRoute: StageBackendRoute.Static,
                    ActiveBackendKind: StageBackendKind.Static,
                    RunState: StageRunState.S3Hibernated,
                    FellBack: false,
                    Message: "StageBackendRouter 已释放。");
            }

            _lastBounds = initialBounds.Width > 0 && initialBounds.Height > 0 ? initialBounds : _lastBounds;
            if (ownerHwnd != IntPtr.Zero)
                _lastOwnerHwnd = ownerHwnd;
            _hasActivationRequest = true;
            requestedPref = _preference;

            if (_companionMode == CompanionMode.PureTool)
            {
                _isTopMostHidden = true;
                return new StageRouteSwitchResult(
                    Succeeded: true,
                    RequestedPreference: requestedPref,
                    ActiveRoute: StageBackendRoute.Static,
                    ActiveBackendKind: StageBackendKind.Static,
                    RunState: StageRunState.S3Hibernated,
                    FellBack: false,
                    Message: "纯工具模式不启动 3D/伴侣舞台。");
            }

            if (IsHardBlockedLocked())
            {
                var curState = _governor.RunState;
                return new StageRouteSwitchResult(
                    Succeeded: false,
                    RequestedPreference: requestedPref,
                    ActiveRoute: _activeRoute,
                    ActiveBackendKind: ToStageBackendKind(_activeRoute),
                    RunState: curState,
                    FellBack: false,
                    Message: "当前处于会议/反作弊/暂停/锁屏保护状态，舞台保持 S3 休眠。");
            }

            chain = BuildCandidateOrderLocked(requestedPref);
        }

        return await ActivateFromChainAsync(chain, requestedPref, _lastBounds, _lastOwnerHwnd, timeoutMs)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Switches the preferred backend route. When a stage is already active and the target backend
    /// starts synchronously (such as offline stubs, lightweight 2D, or Static), activation completes immediately;
    /// use <see cref="SwitchBackendPreferenceAsync"/> to await asynchronous out-of-process hosts.
    /// </summary>
    public StageRouteSwitchResult SwitchBackendPreference(StageBackendPreference preference)
    {
        bool shouldActivate;
        StageBackendPreference effectivePref;
        StageBackendRoute currentRoute;
        StageRunState currentState;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageRouteSwitchResult(false, preference, StageBackendRoute.Static, StageBackendKind.Static, StageRunState.S3Hibernated, false, "路由器已释放");
            }

            effectivePref = _isSoftwareRendering ? StageBackendPreference.Static : preference;
            _preference = effectivePref;

            if (effectivePref == StageBackendPreference.Static)
                _governor.SetUserMaxTier(StageQualityTier.Static);

            shouldActivate = _hasActivationRequest
                && _companionMode != CompanionMode.PureTool
                && !IsHardBlockedLocked();
            currentRoute = _activeRoute;
            currentState = _governor.RunState;
        }

        if (!shouldActivate)
        {
            NotifyStatusChanged();
            string msg = _isSoftwareRendering && preference != StageBackendPreference.Static
                ? "检测到软件渲染，已锁定静态兜底路径。"
                : $"已更新后端偏好：{FormatPreferenceName(effectivePref)}";
            return new StageRouteSwitchResult(
                Succeeded: true,
                RequestedPreference: preference,
                ActiveRoute: currentRoute,
                ActiveBackendKind: ToStageBackendKind(currentRoute),
                RunState: currentState,
                FellBack: effectivePref != preference,
                Message: msg);
        }

        var task = SwitchBackendPreferenceAsync(preference);
        if (task.IsCompleted)
            return task.GetAwaiter().GetResult();

        // Non-blocking fallback for async out-of-process hosts invoked from UI click handlers.
        NotifyStatusChanged();
        return new StageRouteSwitchResult(
            Succeeded: true,
            RequestedPreference: preference,
            ActiveRoute: ActiveRoute,
            ActiveBackendKind: ActiveBackendKind,
            RunState: RunState,
            FellBack: false,
            Message: $"正在异步切换后端至 {FormatPreferenceName(effectivePref)}...");
    }

    public async Task<StageRouteSwitchResult> SwitchBackendPreferenceAsync(
        StageBackendPreference preference,
        Rectangle? bounds = null,
        IntPtr ownerHwnd = default,
        int timeoutMs = 6000)
    {
        StageBackendPreference effectivePref;
        IReadOnlyList<StageBackendRoute> chain;
        Rectangle targetBounds;
        IntPtr targetOwner;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageRouteSwitchResult(false, preference, StageBackendRoute.Static, StageBackendKind.Static, StageRunState.S3Hibernated, false, "路由器已释放");
            }

            effectivePref = _isSoftwareRendering ? StageBackendPreference.Static : preference;
            _preference = effectivePref;

            if (effectivePref == StageBackendPreference.Static)
                _governor.SetUserMaxTier(StageQualityTier.Static);

            if (bounds is { Width: > 0, Height: > 0 } b)
                _lastBounds = b;
            if (ownerHwnd != IntPtr.Zero)
                _lastOwnerHwnd = ownerHwnd;

            targetBounds = _lastBounds;
            targetOwner = _lastOwnerHwnd;

            if (_companionMode == CompanionMode.PureTool || IsHardBlockedLocked())
            {
                var st = _governor.RunState;
                var rt = _activeRoute;
                return new StageRouteSwitchResult(
                    Succeeded: _companionMode == CompanionMode.PureTool,
                    RequestedPreference: preference,
                    ActiveRoute: rt,
                    ActiveBackendKind: ToStageBackendKind(rt),
                    RunState: st,
                    FellBack: effectivePref != preference,
                    Message: _companionMode == CompanionMode.PureTool
                        ? "纯工具模式下仅保存偏好，不启动舞台。"
                        : "当前处于保护休眠状态，已记录偏好，解除后生效。");
            }

            _hasActivationRequest = true;
            chain = BuildCandidateOrderLocked(effectivePref);
        }

        var result = await ActivateFromChainAsync(chain, preference, targetBounds, targetOwner, timeoutMs)
            .ConfigureAwait(false);
        if (effectivePref != preference && !result.FellBack)
        {
            result = result with
            {
                FellBack = true,
                Message = $"检测到软件渲染，请求 {FormatPreferenceName(preference)} 已强制回退至静态兜底路径。"
            };
        }
        return result;
    }

    /// <summary>
    /// Reports a runtime failure/crash from the currently active backend.
    /// Per 00 §4.3: retries the active route at most once; on consecutive failure disables
    /// the route for the rest of this session and automatically falls back to the next verified path.
    /// Core tool orchestration is never interrupted.
    /// </summary>
    public async Task<StageRouteSwitchResult> ReportRuntimeFailureAsync(
        string errorCategory,
        string? detail = null,
        int timeoutMs = 6000)
    {
        StageBackendRoute failedRoute;
        bool shouldRetrySameRoute;
        IStageBackend? crashedBackend;
        Rectangle bounds;
        IntPtr ownerHwnd;
        string fullReason = string.IsNullOrWhiteSpace(detail)
            ? (string.IsNullOrWhiteSpace(errorCategory) ? "runtime_error" : errorCategory.Trim())
            : $"{errorCategory}: {detail.Trim()}";

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageRouteSwitchResult(false, _preference, StageBackendRoute.Static, StageBackendKind.Static, StageRunState.S3Hibernated, true, "路由器已释放");
            }

            failedRoute = _activeRoute;
            crashedBackend = _activeBackend;
            _activeBackend = null;
            bounds = _lastBounds;
            ownerHwnd = _lastOwnerHwnd;

            var circuit = _circuits[failedRoute];
            circuit.ConsecutiveFailures++;
            circuit.TotalFailures++;
            circuit.LastFailureReason = fullReason;
            circuit.LastFailureUtc = _utcNow();

            int disableThreshold = 1 + _maxRetriesPerCandidate;
            if (failedRoute != StageBackendRoute.Static && circuit.ConsecutiveFailures >= disableThreshold)
            {
                circuit.IsDisabledForSession = true;
                shouldRetrySameRoute = false;
            }
            else
            {
                shouldRetrySameRoute = failedRoute != StageBackendRoute.Static && !IsHardBlockedLocked() && _companionMode != CompanionMode.PureTool;
            }
        }

        if (crashedBackend is not null)
        {
            SafeHideAndHibernateBackend(crashedBackend);
            SafeDisposeBackend(crashedBackend);
        }

        if (shouldRetrySameRoute)
        {
            var (ok, backend, attemptErr) = await TryStartSingleAttemptAsync(failedRoute, bounds, ownerHwnd, timeoutMs)
                .ConfigureAwait(false);
            if (ok && backend is not null)
            {
                lock (_gate)
                {
                    if (_disposed || IsHardBlockedLocked() || _companionMode == CompanionMode.PureTool)
                    {
                        SafeHideAndHibernateBackend(backend);
                        SafeDisposeBackend(backend);
                        return new StageRouteSwitchResult(false, _preference, _activeRoute, ToStageBackendKind(_activeRoute), _governor.RunState, false, "重试期间进入保护状态，舞台已休眠。");
                    }

                    // Keep ConsecutiveFailures = 1 until ReportBackendHealthy() confirms stable rendering
                    // so an immediate second crash trips the circuit breaker without retrying forever.
                    _activeBackend = backend;
                    _activeRoute = failedRoute;
                    _isTopMostHidden = false;
                }

                NotifyStatusChanged();
                return new StageRouteSwitchResult(
                    Succeeded: true,
                    RequestedPreference: _preference,
                    ActiveRoute: failedRoute,
                    ActiveBackendKind: ToStageBackendKind(failedRoute),
                    RunState: RunState,
                    FellBack: false,
                    Message: $"{FormatRouteName(failedRoute)} 运行异常后单次重试恢复成功。");
            }

            // Retry failed -> consecutive failure threshold reached -> disable for session!
            lock (_gate)
            {
                var circuit = _circuits[failedRoute];
                circuit.ConsecutiveFailures++;
                circuit.TotalFailures++;
                circuit.LastFailureReason = attemptErr ?? fullReason;
                circuit.LastFailureUtc = _utcNow();
                if (failedRoute != StageBackendRoute.Static && circuit.ConsecutiveFailures >= 1 + _maxRetriesPerCandidate)
                    circuit.IsDisabledForSession = true;
            }
        }

        // Fall back automatically to the next eligible backend in the chain.
        IReadOnlyList<StageBackendRoute> fallbackChain;
        StageBackendPreference pref;
        lock (_gate)
        {
            pref = _preference;
            fallbackChain = BuildCandidateOrderLocked(pref);
        }

        var result = await ActivateFromChainAsync(fallbackChain, pref, bounds, ownerHwnd, timeoutMs, originFailedRoute: failedRoute, originFailureReason: fullReason)
            .ConfigureAwait(false);
        return result with { FellBack = result.ActiveRoute != failedRoute || result.FellBack };
    }

    /// <summary>
    /// Marks the active backend healthy after presenting stable frames, resetting its consecutive failure streak.
    /// </summary>
    public void ReportBackendHealthy()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var circuit = _circuits[_activeRoute];
            if (!circuit.IsDisabledForSession)
                circuit.ConsecutiveFailures = 0;
        }
    }

    /// <summary>
    /// Applies a manual user quality cap (or <c>null</c> to return to automatic tier management).
    /// Setting <see cref="StageQualityTier.Static"/> activates Static-first mode; clearing the cap restores auto mode.
    /// </summary>
    public StageGovernorDecision ApplyUserMaxTier(StageQualityTier? maxTier)
    {
        StageGovernorDecision decision;
        bool switchToStatic = false;
        bool restoreFromStatic = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageGovernorDecision(StageGovernorAction.None, _governor.CurrentTier, _governor.CurrentTier, false, false, true, "路由器已释放");
            }

            var effectiveCap = _isSoftwareRendering ? StageQualityTier.Static : maxTier;
            var prevTier = _governor.CurrentTier;
            decision = _governor.SetUserMaxTier(effectiveCap);

            if (effectiveCap == StageQualityTier.Static)
            {
                _preference = StageBackendPreference.Static;
                switchToStatic = _hasActivationRequest && _activeRoute != StageBackendRoute.Static;
            }
            else if (effectiveCap is null || effectiveCap > StageQualityTier.Static)
            {
                if (_preference == StageBackendPreference.Static && !_isSoftwareRendering)
                    _preference = StageBackendPreference.Auto;

                if (!_isSoftwareRendering && prevTier == StageQualityTier.Static && _calibration.InitialTier > StageQualityTier.Static)
                {
                    var restoreTarget = effectiveCap.HasValue && _calibration.InitialTier > effectiveCap.Value
                        ? effectiveCap.Value
                        : _calibration.InitialTier;
                    _governor.ResetForDeviceChange(restoreTarget, "用户撤回静态限制，恢复本机校准档位");
                    decision = decision with { CurrentTier = _governor.CurrentTier };
                    restoreFromStatic = _hasActivationRequest && _companionMode != CompanionMode.PureTool && !IsHardBlockedLocked();
                }
            }

            _calibration = _governor.ToUpdatedCalibration(_calibration) with
            {
                Backend = ToStageBackendKind(_activeRoute)
            };
            SaveLocalCalibrationLocked();
        }

        if (switchToStatic)
        {
            _ = SwitchBackendPreference(StageBackendPreference.Static);
        }
        else if (restoreFromStatic)
        {
            _ = SwitchBackendPreference(StageBackendPreference.Auto);
        }
        else
        {
            NotifyStatusChanged();
        }

        return decision;
    }

    /// <summary>
    /// Activates the "静态优先" action from 00 §3.3.
    /// </summary>
    public StageGovernorDecision ApplyStaticFirst() => ApplyUserMaxTier(StageQualityTier.Static);

    /// <summary>
    /// Activates the "自动" action from 00 §3.3 (clears manual quality cap and restores automatic route selection).
    /// </summary>
    public StageGovernorDecision ApplyAutoQuality() => ApplyUserMaxTier(null);

    /// <summary>
    /// Triggers local hardware/output re-detection and updates local-only calibration without cloud sync.
    /// </summary>
    public StageRedetectResult TriggerRedetect(
        LocalDeviceCalibration? redetectedCalibration = null,
        bool? isSoftwareRendering = null)
    {
        StageQualityTier prevTier;
        StageQualityTier newTier;
        LocalDeviceCalibration updatedCalibration;
        bool swFlag;
        bool saved;

        lock (_gate)
        {
            if (_disposed)
            {
                return new StageRedetectResult(false, _calibration, _governor.CurrentTier, _governor.CurrentTier, _isSoftwareRendering, false, _calibrationPath, "路由器已释放");
            }

            _isRedetecting = true;
            prevTier = _governor.CurrentTier;
        }

        NotifyStatusChanged();

        try
        {
            LocalDeviceCalibration fresh;
            if (redetectedCalibration is not null)
            {
                fresh = redetectedCalibration;
            }
            else if (_options.RedetectCalibrationProvider is not null)
            {
                fresh = _options.RedetectCalibrationProvider();
            }
            else
            {
                // Preserve existing local hardware metadata safely without touching GPU DLLs in main process.
                var baseline = LocalCalibration;
                fresh = string.IsNullOrWhiteSpace(baseline.AdapterDescription)
                    ? LocalDeviceCalibration.RecommendInitialTier(string.Empty, 0, 0, baseline.DisplayRefreshHz)
                    : baseline with { CurrentTier = baseline.InitialTier, LastDowngradeReason = null, UpdatedUtc = _utcNow() };
            }

            lock (_gate)
            {
                bool nextSoftware = isSoftwareRendering ?? _isSoftwareRendering;
                var preservedUserMax = _governor.UserMaxTier;
                if (nextSoftware != _isSoftwareRendering)
                {
                    _isSoftwareRendering = nextSoftware;
                    _governor = StageQualityGovernor.FromCalibration(
                        fresh with { UserMaxTier = preservedUserMax },
                        isSoftwareRendering: nextSoftware,
                        utcNow: _utcNow,
                        options: _options.GovernorOptions);
                }
                else
                {
                    _governor.ResetForDeviceChange(fresh.InitialTier, "用户触发重新检测，已刷新本机校准档位");
                }

                if (_isSoftwareRendering)
                    _preference = StageBackendPreference.Static;

                _calibration = _governor.ToUpdatedCalibration(fresh) with
                {
                    Backend = ToStageBackendKind(_activeRoute)
                };
                newTier = _governor.CurrentTier;
                swFlag = _isSoftwareRendering;
                saved = SaveLocalCalibrationLocked();
                updatedCalibration = _calibration;
            }
        }
        finally
        {
            lock (_gate)
                _isRedetecting = false;
        }

        NotifyStatusChanged();
        return new StageRedetectResult(
            Succeeded: true,
            Calibration: updatedCalibration,
            PreviousTier: prevTier,
            CurrentTier: newTier,
            IsSoftwareRendering: swFlag,
            CalibrationSavedLocally: saved,
            CalibrationPath: _calibrationPath,
            Message: $"重新检测完成：{StageQualityGovernor.FormatTierName(prevTier)} → {StageQualityGovernor.FormatTierName(newTier)}（仅存本机校准）。");
    }

    /// <summary>
    /// Immediately pauses the companion stage, forcing <see cref="StageRunState.S3Hibernated"/> and hiding all TOPMOST windows.
    /// </summary>
    public StageRunStateDecision PauseCompanion(string? reason = null)
    {
        StageRunStateDecision decision;
        lock (_gate)
        {
            _isUserPaused = true;
            decision = _governor.EvaluateRunState(BuildRunStateInputLocked());
        }

        ForceImmediateS3(string.IsNullOrWhiteSpace(reason) ? "用户暂停伴侣" : reason.Trim());
        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Resumes the companion stage if no higher-priority safety guard (meeting, anti-cheat, lock, device-lost, pure tool) is active.
    /// </summary>
    public StageRunStateDecision ResumeCompanion()
    {
        StageRunStateDecision decision;
        IStageBackend? backendToWake = null;
        bool stillBlocked;

        lock (_gate)
        {
            _isUserPaused = false;
            stillBlocked = _companionMode == CompanionMode.PureTool || IsHardBlockedLocked();
            if (!stillBlocked)
            {
                _governor.RecordInteraction();
                decision = _governor.EvaluateRunState(BuildRunStateInputLocked(hasRecentInteraction: true));
                backendToWake = _activeBackend;
                _isTopMostHidden = false;
            }
            else
            {
                decision = _governor.EvaluateRunState(BuildRunStateInputLocked());
            }
        }

        if (!stillBlocked && backendToWake is not null)
        {
            try
            {
                backendToWake.SetRunState(StageRunState.S0Active);
                backendToWake.ApplyBounds(_lastBounds, _lastOwnerHwnd, visible: true, topMost: true);
            }
            catch { }
        }

        SyncProactiveConstraints();
        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Enters meeting/presentation mode, immediately forcing S3 hibernation and hiding all TOPMOST windows
    /// while leaving the independent remote control master switch untouched (00 §2).
    /// </summary>
    public MeetingModeSnapshot EnterMeetingMode(string? reason = null)
    {
        bool alreadyActive = _meetingController.IsActive;
        var snap = _meetingController.Enter(reason, _utcNow());
        if (alreadyActive)
        {
            // Guarantee idempotent S3 enforcement even when re-entering an already active meeting state.
            ForceImmediateS3(string.IsNullOrWhiteSpace(reason) ? "会议/演示模式开启" : reason.Trim());
            NotifyStatusChanged();
        }
        return snap;
    }

    /// <summary>
    /// Exits meeting/presentation mode without replaying backlogged events (<see cref="MeetingExitSummary.ReplayedBacklogCount"/> == 0).
    /// </summary>
    public MeetingExitSummary ExitMeetingMode()
    {
        var exit = _meetingController.Exit(_utcNow());
        EvaluateRunState(BuildRunStateInput(hasRecentInteraction: !_isUserPaused && !IsHardBlocked()));
        NotifyStatusChanged();
        return exit;
    }

    /// <summary>
    /// Evaluates anti-cheat processes using <see cref="AntiCheatVisibilityGuard"/>.
    /// On detection, immediately forces active <see cref="IStageBackend"/> to <see cref="StageRunState.S3Hibernated"/>
    /// (releasing/terminating process tree) and hides all TOPMOST windows.
    /// </summary>
    public AntiCheatGuardDecision EvaluateAntiCheat(
        IEnumerable<string>? runningProcessNames,
        IEnumerable<string>? extraProcessNames = null)
    {
        var decision = runningProcessNames is not null
            ? AntiCheatVisibilityGuard.Evaluate(runningProcessNames, extraProcessNames)
            : AntiCheatVisibilityGuard.EvaluateRunningProcesses(extraProcessNames);

        bool wasActive;
        lock (_gate)
        {
            wasActive = _isAntiCheatActive;
            _isAntiCheatActive = decision.IsDetected;
            _antiCheatReason = decision.Reason;
            _governor.EvaluateRunState(BuildRunStateInputLocked());
        }

        if (decision.IsDetected)
        {
            ForceImmediateS3(decision.Reason ?? "检测到反作弊进程，强制 S3 休眠");
        }
        else if (wasActive)
        {
            SyncProactiveConstraints();
        }

        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Updates Windows session lock state; locking immediately forces <see cref="StageRunState.S3Hibernated"/> and hides TOPMOST windows.
    /// </summary>
    public StageRunStateDecision SetSessionLocked(bool isLocked)
    {
        StageRunStateDecision decision;
        lock (_gate)
        {
            _isSessionLocked = isLocked;
            decision = _governor.EvaluateRunState(BuildRunStateInputLocked());
        }

        if (isLocked)
            ForceImmediateS3("系统锁屏，立即进入 S3 休眠");
        else
            SyncProactiveConstraints();

        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Updates graphics device lost state; device loss immediately forces S3 hibernation and hides TOPMOST windows.
    /// </summary>
    public StageRunStateDecision SetDeviceLost(bool isDeviceLost)
    {
        StageRunStateDecision decision;
        lock (_gate)
        {
            _isDeviceLost = isDeviceLost;
            decision = _governor.EvaluateRunState(BuildRunStateInputLocked());
        }

        if (isDeviceLost)
            ForceImmediateS3("图形设备失效，立即进入 S3 休眠");

        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Updates specified game running state; when active immediately forces S3 hibernation and hides TOPMOST windows (00 §3.2).
    /// </summary>
    public StageRunStateDecision SetSpecifiedGameRunning(bool isRunning)
    {
        StageRunStateDecision decision;
        lock (_gate)
        {
            _isSpecifiedGameRunning = isRunning;
            decision = _governor.EvaluateRunState(BuildRunStateInputLocked());
        }

        if (isRunning)
            ForceImmediateS3("检测到指定游戏运行，立即进入 S3 休眠");
        else
            SyncProactiveConstraints();

        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Evaluates run-state transitions through <see cref="StageQualityGovernor"/> and enforces immediate
    /// S3 hibernation + TOPMOST hiding whenever required.
    /// </summary>
    public StageRunStateDecision EvaluateRunState(in StageRunStateInput input)
    {
        StageRunStateDecision decision;
        IStageBackend? activeBackend;
        Rectangle bounds;
        IntPtr ownerHwnd;

        lock (_gate)
        {
            var merged = input with
            {
                IsUserPaused = input.IsUserPaused || _isUserPaused || _companionMode == CompanionMode.PureTool,
                IsMeetingMode = input.IsMeetingMode || _meetingController.IsActive,
                IsSessionLocked = input.IsSessionLocked || _isSessionLocked,
                IsDeviceLost = input.IsDeviceLost || _isDeviceLost,
                IsAntiCheatActive = input.IsAntiCheatActive || _isAntiCheatActive,
                IsSpecifiedGameRunning = input.IsSpecifiedGameRunning || _isSpecifiedGameRunning
            };
            decision = _governor.EvaluateRunState(in merged);
            activeBackend = _activeBackend;
            bounds = _lastBounds;
            ownerHwnd = _lastOwnerHwnd;
        }

        if (decision.CurrentState == StageRunState.S3Hibernated || decision.ShouldHideTopMost)
        {
            ForceImmediateS3(decision.Reason ?? "运行状态切换至 S3 休眠");
        }
        else if (activeBackend is not null)
        {
            try
            {
                activeBackend.SetRunState(decision.CurrentState);
                if (decision.CurrentState == StageRunState.S2Frozen)
                    activeBackend.RequestHideImmediate();
                else if (decision.CurrentState is StageRunState.S0Active or StageRunState.S1Idle && activeBackend.IsReady)
                {
                    lock (_gate) _isTopMostHidden = false;
                    activeBackend.ApplyBounds(bounds, ownerHwnd, visible: true, topMost: true);
                }
            }
            catch { }
        }

        NotifyStatusChanged();
        return decision;
    }

    /// <summary>
    /// Feeds a telemetry window into <see cref="StageQualityGovernor"/> and applies tier adjustments.
    /// </summary>
    public StageGovernorDecision EvaluateTelemetrySample(in StageGovernorSample sample)
    {
        StageGovernorDecision decision;
        bool demotedToStatic;

        lock (_gate)
        {
            _isVramBudgetUnknown = !sample.IsVramAttributed || sample.VramBudgetBytes == 0;
            decision = _governor.EvaluateSample(in sample);
            _calibration = _governor.ToUpdatedCalibration(_calibration) with
            {
                Backend = ToStageBackendKind(_activeRoute)
            };
            if (sample.IsValid && decision.Action is StageGovernorAction.None or StageGovernorAction.TrialUpgrade)
            {
                var c = _circuits[_activeRoute];
                if (!c.IsDisabledForSession)
                    c.ConsecutiveFailures = 0;
            }
            demotedToStatic = decision.CurrentTier == StageQualityTier.Static
                && _activeRoute != StageBackendRoute.Static
                && _hasActivationRequest;
            SaveLocalCalibrationLocked();
        }

        if (demotedToStatic)
        {
            _ = SwitchBackendPreference(StageBackendPreference.Static);
        }
        else
        {
            NotifyStatusChanged();
        }

        return decision;
    }

    /// <summary>
    /// Runs heterogeneous-DPI spatial planning and Portal Hop (&gt;= 1.0s stability debounce)
    /// via <see cref="DesktopSpatialPlanner"/> and synchronizes viewport bounds to the active backend.
    /// </summary>
    public DesktopSpatialPlan UpdateSpatialLayout(
        in DesktopSpatialSnapshot snapshot,
        IntPtr ownerHwnd = default,
        bool topMost = true)
    {
        var plan = _spatialPlanner.Update(in snapshot);

        IStageBackend? backend;
        bool suppressVisual;
        IntPtr effectiveOwner;

        lock (_gate)
        {
            _lastSpatialPlan = plan;
            if (ownerHwnd != IntPtr.Zero)
                _lastOwnerHwnd = ownerHwnd;
            effectiveOwner = _lastOwnerHwnd;

            if (plan.PortalHop.Kind == PortalHopKind.CommitHop)
            {
                _portalHopCommitCount++;
                _governor.InvalidateBucket(StageWorkloadBucket.Daily);
                _governor.InvalidateBucket(StageWorkloadBucket.Interactive);
                _governor.InvalidateBucket(StageWorkloadBucket.Fullscreen);
            }
            else if (plan.PortalHop.Kind == PortalHopKind.OutputLostFallback)
            {
                _portalHopOutputLostCount++;
                _governor.ResetForDeviceChange(reason: plan.PortalHop.Reason ?? "显示输出丢失，切换安全显示器");
            }

            if (!plan.ShouldRetract && plan.ViewportBounds.Width > 0 && plan.ViewportBounds.Height > 0)
                _lastBounds = plan.ViewportBounds;

            backend = _activeBackend;
            suppressVisual = _companionMode == CompanionMode.PureTool
                || IsHardBlockedLocked()
                || _governor.RunState is StageRunState.S2Frozen or StageRunState.S3Hibernated;
        }

        if (backend is not null)
        {
            try
            {
                if (plan.PortalHop.Kind == PortalHopKind.AllOutputsUnavailable || plan.ShouldRetract || suppressVisual)
                {
                    backend.RequestHideImmediate();
                    lock (_gate) _isTopMostHidden = true;
                }
                else
                {
                    if (plan.PortalHop.DisableOldOutputImmediately)
                    {
                        backend.RequestHideImmediate();
                    }

                    var targetBounds = plan.PortalHop.Kind is PortalHopKind.CommitHop or PortalHopKind.OutputLostFallback
                        && plan.PortalHop.DestinationViewportBounds.Width > 0
                        ? plan.PortalHop.DestinationViewportBounds
                        : plan.ViewportBounds;

                    if (backend.IsReady && targetBounds.Width > 0 && targetBounds.Height > 0)
                    {
                        backend.ApplyBounds(targetBounds, effectiveOwner, visible: true, topMost: topMost);
                        lock (_gate) _isTopMostHidden = false;
                    }
                }
            }
            catch
            {
                // Keep spatial tick resilient; never crash main UI loop.
            }
        }

        NotifyStatusChanged();
        return plan;
    }

    /// <summary>
    /// Evaluates proactive companion behavior while automatically enforcing Stage-1 router constraints
    /// (PureTool, MeetingMode, UserPaused, AntiCheat, QuietMode).
    /// </summary>
    public ProactiveDecisionResult EvaluateProactiveBehavior(in ProactiveDecisionInput input)
    {
        ProactiveDecisionInput merged;
        lock (_gate)
        {
            merged = input with
            {
                IsCompanionDisabled = input.IsCompanionDisabled || _companionMode == CompanionMode.PureTool,
                IsMeetingMode = input.IsMeetingMode || _meetingController.IsActive,
                IsUserPaused = input.IsUserPaused || _isUserPaused,
                IsAntiCheatActive = input.IsAntiCheatActive || _isAntiCheatActive,
                IsQuietMode = input.IsQuietMode || _companionMode == CompanionMode.QuietCompanion,
                ObservedUtc = input.ObservedUtc ?? _utcNow()
            };
        }

        var result = _proactiveEngine.Evaluate(in merged);
        lock (_gate)
            _lastProactiveDecision = result;

        if (result.ShouldHideVisual)
        {
            IStageBackend? active;
            lock (_gate) active = _activeBackend;
            if (active is not null)
            {
                try { active.RequestHideImmediate(); } catch { }
            }
        }

        return result;
    }

    /// <summary>
    /// Forwards a high-frequency pose/expression packet to the active backend safely.
    /// Returns <see langword="false"/> if suppressed, hibernated, or if the backend threw.
    /// </summary>
    public bool TryPushState(in Gpu3DStatePacket packet, out string? error)
    {
        error = null;
        IStageBackend? backend;
        lock (_gate)
        {
            if (_disposed
                || _companionMode == CompanionMode.PureTool
                || IsHardBlockedLocked()
                || _governor.RunState is StageRunState.S2Frozen or StageRunState.S3Hibernated)
            {
                return false;
            }
            backend = _activeBackend;
        }

        if (backend is not { IsReady: true })
            return false;

        try
        {
            backend.PushState(in packet);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Builds the 00 §3.3 <see cref="StageSettingsViewModel"/> with exact summary text and 5 mandatory user actions.
    /// </summary>
    public StageSettingsViewModel GetSettingsViewModel()
    {
        lock (_gate)
        {
            return CompanionModePolicy.BuildStageSettingsViewModel(
                governor: _governor,
                companionMode: _companionMode,
                isCompanionPaused: _isUserPaused,
                isMeetingMode: _meetingController.IsActive,
                isRedetecting: _isRedetecting,
                isVramBudgetUnknown: _isVramBudgetUnknown,
                isRemoteControlEnabled: _meetingController.RemoteControlEnabled);
        }
    }

    public StageRouterStatusSnapshot GetStatusSnapshot()
    {
        lock (_gate)
        {
            var vm = CompanionModePolicy.BuildStageSettingsViewModel(
                governor: _governor,
                companionMode: _companionMode,
                isCompanionPaused: _isUserPaused,
                isMeetingMode: _meetingController.IsActive,
                isRedetecting: _isRedetecting,
                isVramBudgetUnknown: _isVramBudgetUnknown,
                isRemoteControlEnabled: _meetingController.RemoteControlEnabled);

            var circuitSnapshots = new Dictionary<StageBackendRoute, BackendCircuitState>(_circuits.Count);
            foreach (var kv in _circuits)
                circuitSnapshots[kv.Key] = kv.Value.ToSnapshot(kv.Key);

            return new StageRouterStatusSnapshot(
                SettingsViewModel: vm,
                Preference: _preference,
                ActiveRoute: _activeRoute,
                ActiveBackendKind: ToStageBackendKind(_activeRoute),
                ActiveRouteDisplayName: FormatRouteName(_activeRoute),
                IsBackendReady: _activeBackend is { IsReady: true },
                RunState: _governor.RunState,
                CurrentTier: _governor.CurrentTier,
                UserMaxTier: _governor.UserMaxTier,
                IsSoftwareRendering: _isSoftwareRendering,
                CompanionMode: _companionMode,
                IsUserPaused: _isUserPaused,
                IsMeetingMode: _meetingController.IsActive,
                IsAntiCheatActive: _isAntiCheatActive,
                AntiCheatReason: _antiCheatReason,
                IsSessionLocked: _isSessionLocked,
                IsDeviceLost: _isDeviceLost,
                IsTopMostHidden: _isTopMostHidden,
                IsVramBudgetUnknown: _isVramBudgetUnknown,
                CalibrationPath: _calibrationPath,
                IsCalibrationLocalOnly: true,
                Calibration: _calibration,
                CircuitStates: circuitSnapshots,
                FallbackHistory: _fallbackHistory.ToArray(),
                LastSpatialPlan: _lastSpatialPlan,
                LastProactiveDecision: _lastProactiveDecision,
                MeetingSnapshot: _meetingController.GetSnapshot());
        }
    }

    public void Dispose()
    {
        IStageBackend? active;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            active = _activeBackend;
            _activeBackend = null;
        }

        _meetingController.StateChanged -= OnMeetingModeChanged;
        if (active is not null)
        {
            SafeHideAndHibernateBackend(active);
            SafeDisposeBackend(active);
        }

        _ = _ownsMeetingController;
    }

    // ==================== Private Orchestration Helpers ====================

    private async Task<StageRouteSwitchResult> ActivateFromChainAsync(
        IReadOnlyList<StageBackendRoute> chain,
        StageBackendPreference requestedPref,
        Rectangle initialBounds,
        IntPtr ownerHwnd,
        int timeoutMs,
        StageBackendRoute? originFailedRoute = null,
        string? originFailureReason = null)
    {
        StageBackendRoute? firstFailedRoute = originFailedRoute;
        string? firstFailureReason = originFailureReason;
        bool trippedAnyCircuit = originFailedRoute.HasValue;

        foreach (var route in chain)
        {
            bool skipDisabled;
            int maxAttempts;
            lock (_gate)
            {
                if (_disposed)
                    return new StageRouteSwitchResult(false, requestedPref, StageBackendRoute.Static, StageBackendKind.Static, StageRunState.S3Hibernated, true, "路由器已释放");

                var circuit = _circuits[route];
                skipDisabled = route != StageBackendRoute.Static && circuit.IsDisabledForSession;
                maxAttempts = route == StageBackendRoute.Static ? 1 : (1 + _maxRetriesPerCandidate);
            }

            if (skipDisabled)
                continue;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var (ok, candidate, err) = await TryStartSingleAttemptAsync(route, initialBounds, ownerHwnd, timeoutMs)
                    .ConfigureAwait(false);

                if (ok && candidate is not null)
                {
                    IStageBackend? previousBackend = null;
                    bool abortToS3;

                    lock (_gate)
                    {
                        abortToS3 = _disposed || _companionMode == CompanionMode.PureTool || IsHardBlockedLocked();
                        if (!abortToS3)
                        {
                            previousBackend = _activeBackend;
                            _activeBackend = candidate;
                            _activeRoute = route;
                            _circuits[route].ConsecutiveFailures = 0;
                            _isTopMostHidden = false;
                            _governor.RecordInteraction();
                            _governor.EvaluateRunState(BuildRunStateInputLocked(hasRecentInteraction: true));

                            if (firstFailedRoute.HasValue && firstFailedRoute.Value != route)
                            {
                                RecordFallbackLocked(
                                    fromRoute: firstFailedRoute.Value,
                                    toRoute: route,
                                    reason: firstFailureReason ?? "候选后端连续失败触发自动回退",
                                    circuitTripped: trippedAnyCircuit);
                            }

                            _calibration = _calibration with
                            {
                                Backend = ToStageBackendKind(route),
                                CurrentTier = _governor.CurrentTier,
                                UpdatedUtc = _utcNow()
                            };
                            SaveLocalCalibrationLocked();
                        }
                    }

                    if (abortToS3)
                    {
                        SafeHideAndHibernateBackend(candidate);
                        SafeDisposeBackend(candidate);
                        return new StageRouteSwitchResult(
                            Succeeded: false,
                            RequestedPreference: requestedPref,
                            ActiveRoute: _activeRoute,
                            ActiveBackendKind: ToStageBackendKind(_activeRoute),
                            RunState: StageRunState.S3Hibernated,
                            FellBack: firstFailedRoute.HasValue,
                            Message: "启动完成前进入保护状态，已立即切换至 S3 休眠。");
                    }

                    if (previousBackend is not null && !ReferenceEquals(previousBackend, candidate))
                    {
                        SafeHideAndHibernateBackend(previousBackend);
                        SafeDisposeBackend(previousBackend);
                    }

                    bool prefMismatch = requestedPref switch
                    {
                        StageBackendPreference.WebView2 => route != StageBackendRoute.WebView2,
                        StageBackendPreference.NativeD3D11 => route != StageBackendRoute.NativeD3D11,
                        StageBackendPreference.Rive2D => route != StageBackendRoute.Rive2D,
                        StageBackendPreference.PngTuber => route != StageBackendRoute.PngTuber,
                        StageBackendPreference.Static => route != StageBackendRoute.Static,
                        _ => false
                    };
                    bool fellBack = (firstFailedRoute.HasValue && firstFailedRoute.Value != route) || prefMismatch;
                    NotifyStatusChanged();
                    return new StageRouteSwitchResult(
                        Succeeded: true,
                        RequestedPreference: requestedPref,
                        ActiveRoute: route,
                        ActiveBackendKind: ToStageBackendKind(route),
                        RunState: RunState,
                        FellBack: fellBack,
                        Message: firstFailedRoute.HasValue && firstFailedRoute.Value != route
                            ? $"{FormatRouteName(firstFailedRoute.Value)} 连续失败已本会话停用，自动回落至 {FormatRouteName(route)}。"
                            : (prefMismatch
                                ? $"首选路径 {FormatPreferenceName(requestedPref)} 不可用或已本会话停用，已自动回落至 {FormatRouteName(route)}。"
                                : $"舞台已就绪：{FormatRouteName(route)}。"));
                }

                // Startup attempt failed -> update circuit breaker state.
                bool trippedNow = false;
                lock (_gate)
                {
                    var circuit = _circuits[route];
                    circuit.ConsecutiveFailures++;
                    circuit.TotalFailures++;
                    circuit.LastFailureReason = err ?? "启动失败";
                    circuit.LastFailureUtc = _utcNow();

                    if (route != StageBackendRoute.Static && circuit.ConsecutiveFailures >= 1 + _maxRetriesPerCandidate)
                    {
                        circuit.IsDisabledForSession = true;
                        trippedNow = true;
                    }
                }

                firstFailedRoute ??= route;
                firstFailureReason ??= err ?? $"{FormatRouteName(route)} 启动失败";
                trippedAnyCircuit |= trippedNow;

                if (trippedNow)
                    break;
            }
        }

        // Guaranteed static safety net so the host application never fails catastrophically.
        var emergencyStatic = new StaticStageBackend();
        await emergencyStatic.StartAsync(initialBounds, ownerHwnd, timeoutMs).ConfigureAwait(false);
        IStageBackend? old = null;
        lock (_gate)
        {
            old = _activeBackend;
            _activeBackend = emergencyStatic;
            _activeRoute = StageBackendRoute.Static;
            _isTopMostHidden = false;
            if (firstFailedRoute.HasValue && firstFailedRoute.Value != StageBackendRoute.Static)
            {
                RecordFallbackLocked(
                    firstFailedRoute.Value,
                    StageBackendRoute.Static,
                    firstFailureReason ?? "全部候选后端不可用，回落静态兜底",
                    trippedAnyCircuit);
            }
        }
        if (old is not null)
        {
            SafeHideAndHibernateBackend(old);
            SafeDisposeBackend(old);
        }

        NotifyStatusChanged();
        return new StageRouteSwitchResult(
            Succeeded: true,
            RequestedPreference: requestedPref,
            ActiveRoute: StageBackendRoute.Static,
            ActiveBackendKind: StageBackendKind.Static,
            RunState: RunState,
            FellBack: true,
            Message: "所有高阶候选后端不可用，已自动回落至静态兜底路径，工具主控不受影响。");
    }

    private async Task<(bool Ok, IStageBackend? Backend, string? Error)> TryStartSingleAttemptAsync(
        StageBackendRoute route,
        Rectangle initialBounds,
        IntPtr ownerHwnd,
        int timeoutMs)
    {
        IStageBackend? backend = null;
        try
        {
            backend = _backendFactory(route);
            if (backend is null)
                return (false, null, $"{FormatRouteName(route)} 工厂返回空实例");

            bool started = await backend.StartAsync(initialBounds, ownerHwnd, timeoutMs).ConfigureAwait(false);
            if (!started || !backend.IsReady)
            {
                SafeDisposeBackend(backend);
                return (false, null, $"{FormatRouteName(route)} StartAsync 返回未就绪");
            }

            return (true, backend, null);
        }
        catch (Exception ex)
        {
            SafeDisposeBackend(backend);
            return (false, null, $"{FormatRouteName(route)} 启动异常：{ex.Message}");
        }
    }

    private IStageBackend CreateDefaultBackend(StageBackendRoute route) => route switch
    {
        StageBackendRoute.WebView2 => new WebView2StageBackend(_options.WebView2Options),
        StageBackendRoute.NativeD3D11 => new LegacyD3D11StageBackend(),
        StageBackendRoute.Rive2D => new Companion2DStageBackendAdapter(
            new RiveViewModelBridge(),
            ownsInner: true,
            riveAssetBytes: _options.InitialRiveAssetBytes,
            riveAssetId: _options.InitialRiveAssetId),
        StageBackendRoute.PngTuber => new Companion2DStageBackendAdapter(new PngTuberFallbackBackend(), ownsInner: true),
        StageBackendRoute.Static => new StaticStageBackend(),
        _ => new StaticStageBackend()
    };

    private void OnMeetingModeChanged(MeetingModeSnapshot snapshot)
    {
        if (snapshot.IsActive)
        {
            lock (_gate)
            {
                if (_disposed) return;
                _governor.EvaluateRunState(BuildRunStateInputLocked());
            }
            ForceImmediateS3(snapshot.Reason ?? "会议/演示模式开启");
            NotifyStatusChanged();
        }
        else
        {
            lock (_gate)
            {
                if (_disposed) return;
                _governor.EvaluateRunState(BuildRunStateInputLocked());
            }
            SyncProactiveConstraints();
            NotifyStatusChanged();
        }
    }

    private void ForceImmediateS3(string reason)
    {
        IStageBackend? active;
        lock (_gate)
        {
            if (_disposed) return;
            _isTopMostHidden = true;
            _immediateS3Count++;
            _topMostHideCount++;
            active = _activeBackend;
        }

        if (active is not null)
            SafeHideAndHibernateBackend(active);

        InvokeHideAllTopMostWindows(reason);
        SyncProactiveConstraints();
    }

    private void InvokeHideAllTopMostWindows(string reason)
    {
        try { _onHideAllTopMostWindows?.Invoke(); } catch { }
        try { _onStopCaptureRequested?.Invoke(reason); } catch { }
    }

    private void SyncProactiveConstraints()
    {
        ProactiveDecisionInput input;
        lock (_gate)
        {
            if (_disposed) return;
            input = new ProactiveDecisionInput(
                IsCompanionDisabled: _companionMode == CompanionMode.PureTool,
                IsMeetingMode: _meetingController.IsActive,
                IsUserPaused: _isUserPaused,
                IsAntiCheatActive: _isAntiCheatActive,
                IsQuietMode: _companionMode == CompanionMode.QuietCompanion,
                ObservedUtc: _utcNow());
        }

        var res = _proactiveEngine.Evaluate(in input);
        lock (_gate)
            _lastProactiveDecision = res;
    }

    private IReadOnlyList<StageBackendRoute> BuildCandidateOrderLocked(StageBackendPreference preference)
    {
        if (_isSoftwareRendering
            || _governor.CurrentTier == StageQualityTier.Static
            || _governor.UserMaxTier == StageQualityTier.Static
            || preference == StageBackendPreference.Static)
        {
            return [StageBackendRoute.Static];
        }

        StageBackendRoute[] ordered = preference switch
        {
            StageBackendPreference.Auto or StageBackendPreference.WebView2 =>
                [StageBackendRoute.WebView2, StageBackendRoute.NativeD3D11, StageBackendRoute.Rive2D, StageBackendRoute.PngTuber, StageBackendRoute.Static],
            StageBackendPreference.NativeD3D11 =>
                [StageBackendRoute.NativeD3D11, StageBackendRoute.Rive2D, StageBackendRoute.PngTuber, StageBackendRoute.Static],
            StageBackendPreference.Rive2D =>
                [StageBackendRoute.Rive2D, StageBackendRoute.PngTuber, StageBackendRoute.Static],
            StageBackendPreference.PngTuber =>
                [StageBackendRoute.PngTuber, StageBackendRoute.Static],
            _ => [StageBackendRoute.Static]
        };

        var result = new List<StageBackendRoute>(ordered.Length);
        foreach (var r in ordered)
        {
            if (r == StageBackendRoute.Static || !_circuits[r].IsDisabledForSession)
                result.Add(r);
        }
        if (result.Count == 0 || result[^1] != StageBackendRoute.Static)
            result.Add(StageBackendRoute.Static);
        return result;
    }

    private bool IsHardBlocked()
    {
        lock (_gate)
            return IsHardBlockedLocked();
    }

    private bool IsHardBlockedLocked() =>
        _isUserPaused
        || _meetingController.IsActive
        || _isAntiCheatActive
        || _isSessionLocked
        || _isDeviceLost
        || _isSpecifiedGameRunning;

    private StageRunStateInput BuildRunStateInput(bool hasRecentInteraction = false)
    {
        lock (_gate)
            return BuildRunStateInputLocked(hasRecentInteraction);
    }

    private StageRunStateInput BuildRunStateInputLocked(bool hasRecentInteraction = false) => new(
        HasRecentInteractionOrSkill: hasRecentInteraction,
        IsUserPaused: _isUserPaused || _companionMode == CompanionMode.PureTool,
        IsMeetingMode: _meetingController.IsActive,
        IsSessionLocked: _isSessionLocked,
        IsDeviceLost: _isDeviceLost,
        IsAntiCheatActive: _isAntiCheatActive,
        IsSpecifiedGameRunning: _isSpecifiedGameRunning);

    private void RecordFallbackLocked(StageBackendRoute fromRoute, StageBackendRoute toRoute, string reason, bool circuitTripped)
    {
        _fallbackHistory.Add(new StageFallbackRecord(
            TimestampUtc: _utcNow(),
            FromRoute: fromRoute,
            ToRoute: toRoute,
            Reason: reason,
            CircuitTripped: circuitTripped));
        while (_fallbackHistory.Count > MaxFallbackHistoryEntries)
            _fallbackHistory.RemoveAt(0);
    }

    private bool SaveLocalCalibrationLocked()
    {
        if (!_persistLocalCalibration)
            return false;

        try
        {
            LocalDeviceCalibration.SaveToFile(_calibration, _calibrationPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void NotifyStatusChanged()
    {
        var handler = StatusChanged;
        if (handler is null) return;
        try
        {
            handler(GetStatusSnapshot());
        }
        catch { }
    }

    private static void SafeHideAndHibernateBackend(IStageBackend backend)
    {
        try { backend.RequestHideImmediate(); } catch { }
        try { backend.SetRunState(StageRunState.S3Hibernated); } catch { }
    }

    private static void SafeDisposeBackend(IStageBackend? backend)
    {
        if (backend is null) return;
        try { backend.Dispose(); } catch { }
    }

    private static string ResolveLocalOnlyCalibrationPath(string? overridePath)
    {
        if (string.IsNullOrWhiteSpace(overridePath))
            return LocalDeviceCalibration.ResolveDefaultPath();

        string full = Path.GetFullPath(overridePath.Trim());
        if (Directory.Exists(full) || !full.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(full, LocalDeviceCalibration.DefaultFileName);

        return full;
    }

    private static LocalDeviceCalibration ResolveInitialCalibration(
        StageBackendRouterOptions options,
        string calibrationPath,
        bool isSoftwareRendering)
    {
        LocalDeviceCalibration? loaded = options.InitialCalibration;
        if (loaded is null && !string.IsNullOrWhiteSpace(options.CalibrationFilePath))
            loaded = LocalDeviceCalibration.LoadFromFile(calibrationPath);

        // Conservative fallback when no local calibration exists (00 §3.2).
        loaded ??= LocalDeviceCalibration.RecommendInitialTier(string.Empty, 0, 0, 60);

        if (isSoftwareRendering)
        {
            return loaded with
            {
                Backend = StageBackendKind.Static,
                InitialTier = StageQualityTier.Static,
                CurrentTier = StageQualityTier.Static,
                UserMaxTier = StageQualityTier.Static
            };
        }

        return loaded;
    }
}
