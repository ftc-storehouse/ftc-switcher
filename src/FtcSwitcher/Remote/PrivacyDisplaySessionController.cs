using System.Drawing;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Remote;

internal enum VirtualDisplayDriverStatus
{
    NotInstalled = 0,
    Available = 1,
    ReadOnlyUnsupported = 2,
    Error = 3
}

internal enum VirtualDisplayDriverKind
{
    None = 0,
    SudoVDA = 1,
    MttVDD = 2,
    IddSampleDriver = 3,
    OrayIddDriver = 4,
    OtherIdd = 5
}

internal sealed record DetectedVirtualDisplayDriver(
    VirtualDisplayDriverKind Kind,
    string DisplayName,
    string AdapterDescription,
    int AdapterIndex,
    long AdapterLuid,
    int Priority);

internal sealed record VirtualDisplayDriverProbeResult(
    VirtualDisplayDriverStatus Status,
    VirtualDisplayDriverKind Kind,
    string DriverName,
    string? AdapterDescription,
    IReadOnlyList<DetectedVirtualDisplayDriver> DetectedDrivers,
    string Message,
    bool RequiresManualInstall,
    string? InstallGuidance);

internal readonly record struct CapturedWindowState(
    long Hwnd,
    string? WindowTitle,
    string DisplayId,
    int Dpi,
    Rectangle NormalBounds,
    Rectangle Bounds,
    WindowRestoreState State);

internal interface IVirtualDisplayDriver
{
    VirtualDisplayDriverProbeResult Probe();
    IReadOnlyList<PhysicalDisplayInfo> GetPhysicalDisplays();
    bool TryCreateVirtualDisplay(
        string sessionId,
        VirtualDisplayProfile profile,
        VirtualDisplayLayout layout,
        out string virtualDisplayId,
        out string error);
    bool TryDestroyVirtualDisplay(string virtualDisplayId, out string error);
    bool TrySetPhysicalDisplaysOutputEnabled(
        IReadOnlyList<string> displayIds,
        bool enabled,
        out string error);
}

internal interface IVirtualDisplayWindowHost
{
    bool TryCaptureWindow(long hwnd, out CapturedWindowState state, out string error);
    bool TryMoveWindowToVirtualDisplay(long hwnd, Rectangle targetRect, int targetDpi, bool maximize, out string error);
    bool TryRestoreWindow(WindowRestorePlan plan, out string error);
}

internal enum PrivacyDisplaySessionState
{
    Inactive = 0,
    Starting = 1,
    Active = 2,
    Restoring = 3,
    Disposed = 4
}

internal enum PrivacyDisplayRejectReason
{
    None = 0,
    CovertPrivacyScreenForbidden = 1,
    UnauthorizedScope = 2,
    InvalidAuthToken = 3,
    InvalidProfile = 4,
    DriverNotInstalled = 5,
    DriverUnavailable = 6,
    SessionAlreadyActive = 7,
    VirtualDisplayCreateFailed = 8,
    PhysicalOutputBlankFailed = 9,
    WindowMigrationFailed = 10,
    Disposed = 11
}

internal enum PrivacySessionEndReason
{
    None = 0,
    ClientDisconnected = 1,
    HeartbeatTimeout = 2,
    UserOneClickDisconnect = 3,
    EmergencyRestoreHotkey = 4,
    ControllerDisposed = 5,
    MigrationFailed = 6,
    StartupFailed = 7,
    CrashRecovery = 8
}

internal sealed record PrivacyDisplayStartRequest
{
    public required string SessionId { get; init; }
    public required PhoneDisplaySpec PhoneSpec { get; init; }
    public string ClientLabel { get; init; } = "mobile-client";
    public bool BlankPhysicalDisplays { get; init; }
    public VirtualDisplayPlacementSide PlacementSide { get; init; } = VirtualDisplayPlacementSide.Right;
    public VirtualDisplayEdgeAlignment EdgeAlignment { get; init; } = VirtualDisplayEdgeAlignment.Start;
    public int MaxSafeRefreshHz { get; init; } = VirtualDisplayPlanner.DefaultMaxSafeRefreshHz;
    public int BannerReserveTopPx { get; init; }
    public IReadOnlyList<long>? WindowHandlesToMigrate { get; init; }
    public TimeSpan HeartbeatTimeout { get; init; } = PrivacyDisplaySessionController.DefaultHeartbeatTimeout;

    // Authorization: only RemoteControl scope is permitted (08 §6 Redline 4).
    public RemoteAuthScope CallerScope { get; init; } = RemoteAuthScope.RemoteControl;
    public RemoteScopedToken? AuthToken { get; init; }
    public ReadOnlyMemory<byte> ExpectedSubjectPublicKey { get; init; }
    public RemoteCapabilityFlags RequiredCapability { get; init; } = RemoteCapabilityFlags.RemoteScreenStream;

    // 08 §6 Redline 2: ANY covert/stealth flag set to true MUST unconditionally reject startup
    // with PrivacyDisplayRejectReason.CovertPrivacyScreenForbidden.
    public bool SuppressVisibleBanner { get; init; }
    public bool HideSystemNotice { get; init; }
    public bool DisableEmergencyRestore { get; init; }
    public bool DisableOneClickDisconnect { get; init; }
    public bool AllowBannerDismiss { get; init; }
}

internal sealed record PrivacyScreenBannerState(
    bool IsVisible,
    bool CanDismiss,
    bool SystemNoticeRequired,
    string SessionId,
    string ClientLabel,
    string ConnectionStatus,
    bool PhysicalDisplaysBlanked,
    int MigratedWindowCount,
    string? VirtualDisplayId,
    string DriverName,
    string EmergencyRestoreHotkeyHint,
    string DisconnectCommandId,
    string EmergencyRestoreCommandId,
    Action? OneClickDisconnect,
    Action? EmergencyRestorePhysicalDisplays,
    string StatusMessage,
    DateTimeOffset UpdatedAtUtc);

internal sealed record PrivacyDisplayStartResult(
    bool Success,
    PrivacyDisplayRejectReason RejectReason,
    string Message,
    string? SessionId = null,
    string? VirtualDisplayId = null,
    VirtualDisplayProfile? Profile = null,
    VirtualDisplayLayout? Layout = null,
    VirtualDisplayDriverProbeResult? DriverProbe = null,
    PrivacyScreenBannerState? Banner = null,
    RemoteTokenRejectReason? AuthRejectReason = null,
    PrivacySessionEndReport? RollbackReport = null);

internal readonly record struct PrivacyWindowMigrateResult(
    bool Success,
    PrivacyDisplayRejectReason RejectReason,
    string Message,
    RemoteTokenRejectReason? AuthRejectReason = null);

internal sealed record PrivacySessionEndReport(
    PrivacySessionEndReason Reason,
    string? SessionId,
    string? VirtualDisplayId,
    bool PhysicalDisplaysWereBlanked,
    bool PhysicalDisplaysRestored,
    int TotalWindowsInLedger,
    int RestoredWindowCount,
    int FailedWindowCount,
    bool VirtualDisplayDestroyed,
    IReadOnlyList<WindowRestorePlan> RestorePlans,
    IReadOnlyList<string> Errors,
    string Message)
{
    public bool IsFullyClean =>
        PhysicalDisplaysRestored
        && FailedWindowCount == 0
        && VirtualDisplayDestroyed
        && Errors.Count == 0;
}

/// <summary>
/// Strictly read-only Indirect Display Driver (IDD) detector.
/// Never elevates, never installs kernel drivers, never modifies registry state, and never spawns processes.
/// Accepts injected <see cref="DxgiAdapterInfo"/> snapshots for deterministic offline testing.
/// </summary>
internal static class VirtualDisplayDriverProbe
{
    public const string ManualInstallGuidance =
        "未检测到受支持的 IDD 虚拟显示驱动，已安全降级（未关闭实体屏）。如需使用 1:1 虚拟竖屏，请由用户手动安装 Virtual-Display-Driver (MttVDD) 或 SudoVDA 后重试；本程序不会自动提权或安装内核驱动。";

    private sealed record DriverSignature(
        VirtualDisplayDriverKind Kind,
        string DisplayName,
        int Priority,
        string[] Tokens);

    private static readonly DriverSignature[] KnownSignatures =
    [
        new(VirtualDisplayDriverKind.SudoVDA, "SudoVDA", 100,
            ["sudovda", "sudomaker virtual display", "apollo virtual display"]),
        new(VirtualDisplayDriverKind.MttVDD, "Virtual-Display-Driver (MttVDD)", 90,
            ["mttvdd", "virtual-display-driver", "mikethetech", "virtual display driver"]),
        new(VirtualDisplayDriverKind.IddSampleDriver, "IddSampleDriver", 70,
            ["iddsampledriver", "idd sample driver", "iddhdr"]),
        new(VirtualDisplayDriverKind.OrayIddDriver, "OrayIddDriver", 50,
            ["orayidddriver", "oray virtual display"]),
        new(VirtualDisplayDriverKind.OtherIdd, "Parsec Virtual Display", 40,
            ["parsec virtual display"]),
        new(VirtualDisplayDriverKind.OtherIdd, "GameViewer Virtual Display", 30,
            ["gameviewer virtual display"]),
        new(VirtualDisplayDriverKind.OtherIdd, "Amyuni IDD", 20,
            ["amyuni idd"]),
        new(VirtualDisplayDriverKind.OtherIdd, "RustDesk IDD", 20,
            ["rustdesk idd"])
    ];

    public static VirtualDisplayDriverProbeResult Probe(IReadOnlyList<DxgiAdapterInfo>? adapters)
    {
        if (adapters is null || adapters.Count == 0)
        {
            return new VirtualDisplayDriverProbeResult(
                Status: VirtualDisplayDriverStatus.NotInstalled,
                Kind: VirtualDisplayDriverKind.None,
                DriverName: string.Empty,
                AdapterDescription: null,
                DetectedDrivers: Array.Empty<DetectedVirtualDisplayDriver>(),
                Message: "未枚举到任何显示适配器，当前本机未检测到受支持的 IDD 虚拟显示驱动。",
                RequiresManualInstall: true,
                InstallGuidance: ManualInstallGuidance);
        }

        var detected = new List<DetectedVirtualDisplayDriver>();
        for (int i = 0; i < adapters.Count; i++)
        {
            var adapter = adapters[i];
            if (adapter.IsSoftware)
                continue;
            if (string.IsNullOrWhiteSpace(adapter.Description))
                continue;

            var match = MatchSignature(adapter.Description);
            if (match is null)
                continue;

            detected.Add(new DetectedVirtualDisplayDriver(
                Kind: match.Kind,
                DisplayName: match.DisplayName,
                AdapterDescription: adapter.Description.Trim(),
                AdapterIndex: adapter.AdapterIndex,
                AdapterLuid: adapter.Luid,
                Priority: match.Priority));
        }

        if (detected.Count == 0)
        {
            return new VirtualDisplayDriverProbeResult(
                Status: VirtualDisplayDriverStatus.NotInstalled,
                Kind: VirtualDisplayDriverKind.None,
                DriverName: string.Empty,
                AdapterDescription: null,
                DetectedDrivers: Array.Empty<DetectedVirtualDisplayDriver>(),
                Message: "本机未安装受支持的 IDD 虚拟显示驱动（已安全跳过，不会关闭实体显示器或自动安装驱动）。",
                RequiresManualInstall: true,
                InstallGuidance: ManualInstallGuidance);
        }

        detected.Sort(static (a, b) =>
        {
            int p = b.Priority.CompareTo(a.Priority);
            if (p != 0) return p;
            return a.AdapterIndex.CompareTo(b.AdapterIndex);
        });

        var best = detected[0];
        return new VirtualDisplayDriverProbeResult(
            Status: VirtualDisplayDriverStatus.Available,
            Kind: best.Kind,
            DriverName: best.DisplayName,
            AdapterDescription: best.AdapterDescription,
            DetectedDrivers: detected,
            Message: $"已只读探测到受支持的 IDD 虚拟显示驱动：{best.DisplayName}（{best.AdapterDescription}，共 {detected.Count} 个候选）。",
            RequiresManualInstall: false,
            InstallGuidance: null);
    }

    /// <summary>
    /// Probes adapters from a supplied enumerator (or DXGI when <paramref name="allowDxgiEnumeration"/> is
    /// explicitly enabled inside an isolated GPU/stream worker process). Never loads <c>dxgi.dll</c> by default.
    /// </summary>
    public static VirtualDisplayDriverProbeResult ProbeReadOnly(
        Func<IReadOnlyList<DxgiAdapterInfo>>? adapterEnumerator = null,
        bool allowDxgiEnumeration = false)
    {
        try
        {
            IReadOnlyList<DxgiAdapterInfo> adapters;
            if (adapterEnumerator is not null)
                adapters = adapterEnumerator();
            else if (allowDxgiEnumeration)
                adapters = DxgiAdapterSelector.EnumerateAdapters();
            else
                adapters = Array.Empty<DxgiAdapterInfo>();

            return Probe(adapters);
        }
        catch (Exception ex)
        {
            return new VirtualDisplayDriverProbeResult(
                Status: VirtualDisplayDriverStatus.Error,
                Kind: VirtualDisplayDriverKind.None,
                DriverName: string.Empty,
                AdapterDescription: null,
                DetectedDrivers: Array.Empty<DetectedVirtualDisplayDriver>(),
                Message: $"只读探测 IDD 虚拟显示驱动失败：{ex.Message}",
                RequiresManualInstall: false,
                InstallGuidance: ManualInstallGuidance);
        }
    }

    private static DriverSignature? MatchSignature(string description)
    {
        string normalized = description.Trim();
        if (normalized.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        for (int i = 0; i < KnownSignatures.Length; i++)
        {
            var sig = KnownSignatures[i];
            for (int t = 0; t < sig.Tokens.Length; t++)
            {
                if (normalized.Contains(sig.Tokens[t], StringComparison.OrdinalIgnoreCase))
                    return sig;
            }
        }

        return null;
    }
}

/// <summary>
/// Safe default read-only <see cref="IVirtualDisplayDriver"/> implementation for environments without
/// an active IDD control backend. Never creates virtual outputs, blanks physical screens, elevates,
/// or installs drivers.
/// </summary>
internal sealed class ReadOnlyProbeVirtualDisplayDriver : IVirtualDisplayDriver
{
    private readonly Func<IReadOnlyList<DxgiAdapterInfo>>? _adapterEnumerator;
    private readonly Func<IReadOnlyList<PhysicalDisplayInfo>>? _physicalDisplayEnumerator;
    private readonly bool _allowDxgiEnumeration;

    public ReadOnlyProbeVirtualDisplayDriver(
        Func<IReadOnlyList<DxgiAdapterInfo>>? adapterEnumerator = null,
        Func<IReadOnlyList<PhysicalDisplayInfo>>? physicalDisplayEnumerator = null,
        bool allowDxgiEnumeration = false)
    {
        _adapterEnumerator = adapterEnumerator;
        _physicalDisplayEnumerator = physicalDisplayEnumerator;
        _allowDxgiEnumeration = allowDxgiEnumeration;
    }

    public VirtualDisplayDriverProbeResult Probe()
    {
        var raw = VirtualDisplayDriverProbe.ProbeReadOnly(_adapterEnumerator, _allowDxgiEnumeration);
        if (raw.Status != VirtualDisplayDriverStatus.Available)
            return raw;

        return raw with
        {
            Status = VirtualDisplayDriverStatus.ReadOnlyUnsupported,
            Message = $"已只读识别到 {raw.DriverName}（{raw.AdapterDescription}），但当前仅启用只读探测后端，未创建虚拟副屏或关闭实体屏。"
        };
    }

    public IReadOnlyList<PhysicalDisplayInfo> GetPhysicalDisplays()
    {
        if (_physicalDisplayEnumerator is not null)
            return _physicalDisplayEnumerator();

        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            var list = new List<PhysicalDisplayInfo>(screens.Length);
            for (int i = 0; i < screens.Length; i++)
            {
                var s = screens[i];
                list.Add(new PhysicalDisplayInfo(
                    DisplayId: s.DeviceName,
                    DeviceName: s.DeviceName,
                    Bounds: s.Bounds,
                    WorkArea: s.WorkingArea,
                    Dpi: VirtualDisplayPlanner.StandardDpi,
                    IsPrimary: s.Primary,
                    IsAttached: true));
            }
            return list;
        }
        catch
        {
            return Array.Empty<PhysicalDisplayInfo>();
        }
    }

    public bool TryCreateVirtualDisplay(
        string sessionId,
        VirtualDisplayProfile profile,
        VirtualDisplayLayout layout,
        out string virtualDisplayId,
        out string error)
    {
        virtualDisplayId = string.Empty;
        error = "当前为只读 IDD 探测后端，不支持创建虚拟副屏或安装驱动。";
        return false;
    }

    public bool TryDestroyVirtualDisplay(string virtualDisplayId, out string error)
    {
        if (string.IsNullOrWhiteSpace(virtualDisplayId))
        {
            error = string.Empty;
            return true;
        }

        error = $"只读 IDD 探测后端无法销毁外部虚拟副屏 {virtualDisplayId}。";
        return false;
    }

    public bool TrySetPhysicalDisplaysOutputEnabled(IReadOnlyList<string> displayIds, bool enabled, out string error)
    {
        if (enabled)
        {
            error = string.Empty;
            return true;
        }

        error = "只读 IDD 探测后端严禁关闭实体显示器输出。";
        return false;
    }
}

/// <summary>
/// Manages the lifecycle of an SR-3 virtual portrait/landscape display and optional privacy screen session.
/// Enforces:
/// - 08 §6 Redline 2: strictly forbids covert/stealth privacy screen flags and always publishes a
///   non-dismissible <see cref="PrivacyScreenBannerState"/> with one-click disconnect and emergency restore.
/// - 08 §6 Redline 4: restricts virtual/privacy display control strictly to <see cref="RemoteAuthScope.RemoteControl"/>.
/// - Graceful degradation when no supported IDD driver is installed (never blanks physical monitors).
/// - All-path exception-safe teardown (disconnect, heartbeat timeout, one-click disconnect, emergency restore
///   hotkey, migration failure, and <see cref="Dispose"/>): always restores physical output, returns all windows
///   via <see cref="WindowMigrationLedger"/>, and destroys the virtual display.
/// </summary>
internal sealed class PrivacyDisplaySessionController : IDisposable
{
    public const string DisconnectCommandId = "remote.virtual_display.disconnect";
    public const string EmergencyRestoreCommandId = "remote.virtual_display.emergency_restore";
    public const string DefaultEmergencyRestoreHotkeyHint = "Ctrl+Alt+Shift+R";
    public static readonly TimeSpan DefaultHeartbeatTimeout = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly IVirtualDisplayDriver _driver;
    private readonly IVirtualDisplayWindowHost? _windowHost;
    private readonly WindowMigrationLedger _ledger;
    private readonly RemoteAuthScopeRegistry? _authRegistry;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _emergencyHotkeyHint;
    private readonly List<string> _blankedDisplayIds = new();

    private PrivacyDisplaySessionState _state = PrivacyDisplaySessionState.Inactive;
    private bool _disposed;
    private bool _startupCancelled;
    private bool _physicalDisplaysBlanked;
    private string? _activeSessionId;
    private string? _activeVirtualDisplayId;
    private string _activeDriverName = string.Empty;
    private string _activeClientLabel = string.Empty;
    private VirtualDisplayProfile? _activeProfile;
    private VirtualDisplayLayout? _activeLayout;
    private TimeSpan _heartbeatTimeout = DefaultHeartbeatTimeout;
    private DateTimeOffset? _lastHeartbeatUtc;
    private PrivacyScreenBannerState _currentBanner;

    public PrivacyDisplaySessionController(
        IVirtualDisplayDriver driver,
        IVirtualDisplayWindowHost? windowHost = null,
        WindowMigrationLedger? ledger = null,
        RemoteAuthScopeRegistry? authRegistry = null,
        Func<DateTimeOffset>? clock = null,
        string? emergencyRestoreHotkeyHint = null)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _windowHost = windowHost;
        _ledger = ledger ?? new WindowMigrationLedger();
        _authRegistry = authRegistry;
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        _emergencyHotkeyHint = string.IsNullOrWhiteSpace(emergencyRestoreHotkeyHint)
            ? DefaultEmergencyRestoreHotkeyHint
            : emergencyRestoreHotkeyHint.Trim();
        _currentBanner = BuildHiddenBanner(_clock(), "未连接虚拟副屏");
    }

    public event Action<PrivacyScreenBannerState>? BannerStateChanged;
    public event Action<PrivacySessionEndReport>? SessionEnded;

    public PrivacyDisplaySessionState State
    {
        get { lock (_gate) return _state; }
    }

    public bool IsActive
    {
        get { lock (_gate) return _state == PrivacyDisplaySessionState.Active; }
    }

    public string? ActiveSessionId
    {
        get { lock (_gate) return _activeSessionId; }
    }

    public string? ActiveVirtualDisplayId
    {
        get { lock (_gate) return _activeVirtualDisplayId; }
    }

    public VirtualDisplayProfile? ActiveProfile
    {
        get { lock (_gate) return _activeProfile; }
    }

    public VirtualDisplayLayout? ActiveLayout
    {
        get { lock (_gate) return _activeLayout; }
    }

    public bool PhysicalDisplaysBlanked
    {
        get { lock (_gate) return _physicalDisplaysBlanked; }
    }

    public DateTimeOffset? LastHeartbeatUtc
    {
        get { lock (_gate) return _lastHeartbeatUtc; }
    }

    public PrivacyScreenBannerState CurrentBannerState
    {
        get { lock (_gate) return _currentBanner; }
    }

    public WindowMigrationLedger Ledger => _ledger;

    /// <summary>
    /// Redline 2: the visible privacy-screen banner can NEVER be dismissed while active or blanked.
    /// </summary>
    public bool TryDismissBanner() => false;

    public PrivacyDisplayStartResult StartSession(PrivacyDisplayStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            if (_disposed)
                return new PrivacyDisplayStartResult(false, PrivacyDisplayRejectReason.Disposed, "隐私屏会话控制器已释放。");
        }

        // 1. 08 §6 Redline 2: unconditionally reject ANY covert/stealth flag before touching driver or displays.
        if (TryDetectCovertFlags(request, out var covertFlags))
        {
            return new PrivacyDisplayStartResult(
                Success: false,
                RejectReason: PrivacyDisplayRejectReason.CovertPrivacyScreenForbidden,
                Message: $"安全红线 2 拦截：严禁隐蔽隐私屏！请求包含被禁止的隐蔽参数：{string.Join("、", covertFlags)}。");
        }

        // 2. 08 §6 Redline 4: strictly require RemoteControl scope (+ Ed25519 verification when registry is wired).
        var now = _clock();
        var authCheck = ValidateAuthorization(
            request.CallerScope,
            request.AuthToken,
            request.RequiredCapability,
            request.ExpectedSubjectPublicKey.Span,
            now);
        if (!authCheck.Allowed)
        {
            return new PrivacyDisplayStartResult(
                Success: false,
                RejectReason: authCheck.RejectReason,
                Message: authCheck.Message,
                AuthRejectReason: authCheck.TokenRejectReason);
        }

        // 3. Validate session parameters and plan 1:1 even-aligned profile.
        if (string.IsNullOrWhiteSpace(request.SessionId))
        {
            return new PrivacyDisplayStartResult(
                false,
                PrivacyDisplayRejectReason.InvalidProfile,
                "会话 ID 不能为空。");
        }

        if (request.HeartbeatTimeout <= TimeSpan.Zero)
        {
            return new PrivacyDisplayStartResult(
                false,
                PrivacyDisplayRejectReason.InvalidProfile,
                "心跳超时时间必须大于 0。");
        }

        var plan = VirtualDisplayPlanner.PlanProfile(request.PhoneSpec, request.MaxSafeRefreshHz);
        if (!plan.Success || plan.Profile is null)
        {
            return new PrivacyDisplayStartResult(
                false,
                PrivacyDisplayRejectReason.InvalidProfile,
                plan.Message);
        }

        string sessionId = request.SessionId.Trim();
        string clientLabel = string.IsNullOrWhiteSpace(request.ClientLabel) ? "mobile-client" : request.ClientLabel.Trim();
        var profile = plan.Profile.Value;

        // 4. Reserve lifecycle slot.
        lock (_gate)
        {
            if (_disposed)
                return new PrivacyDisplayStartResult(false, PrivacyDisplayRejectReason.Disposed, "隐私屏会话控制器已释放。");
            if (_state != PrivacyDisplaySessionState.Inactive)
                return new PrivacyDisplayStartResult(false, PrivacyDisplayRejectReason.SessionAlreadyActive, $"已有活跃的虚拟副屏会话（{_activeSessionId}），请先断开后再启动。");
            _state = PrivacyDisplaySessionState.Starting;
            _startupCancelled = false;
        }

        bool createdVirtualDisplay = false;
        try
        {
            // 5. Read-only IDD driver probe (graceful degradation when missing — never blank physical displays).
            VirtualDisplayDriverProbeResult probe;
            try
            {
                probe = _driver.Probe();
            }
            catch (Exception ex)
            {
                ResetStartingToInactive();
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.DriverUnavailable,
                    $"IDD 虚拟显示驱动探测异常，已安全降级：{ex.Message}");
            }

            if (probe.Status == VirtualDisplayDriverStatus.NotInstalled)
            {
                ResetStartingToInactive();
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.DriverNotInstalled,
                    probe.Message,
                    Profile: profile,
                    DriverProbe: probe);
            }

            if (probe.Status != VirtualDisplayDriverStatus.Available)
            {
                ResetStartingToInactive();
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.DriverUnavailable,
                    probe.Message,
                    Profile: profile,
                    DriverProbe: probe);
            }

            // 6. Compute non-overlapping multi-monitor topology layout.
            IReadOnlyList<PhysicalDisplayInfo> physicalDisplays;
            try
            {
                physicalDisplays = _driver.GetPhysicalDisplays() ?? Array.Empty<PhysicalDisplayInfo>();
            }
            catch (Exception ex)
            {
                ResetStartingToInactive();
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.DriverUnavailable,
                    $"枚举实体显示器拓扑失败：{ex.Message}",
                    Profile: profile,
                    DriverProbe: probe);
            }

            var attachedPhysical = VirtualDisplayPlanner.CollectAttachedDisplays(physicalDisplays);
            var layout = VirtualDisplayPlanner.PlanTopologyLayout(
                attachedPhysical,
                profile,
                request.PlacementSide,
                request.EdgeAlignment,
                reservedTopInsetPx: request.BannerReserveTopPx);

            // 7. Create virtual display.
            string virtualDisplayId;
            string createError;
            bool created;
            try
            {
                created = _driver.TryCreateVirtualDisplay(sessionId, profile, layout, out virtualDisplayId, out createError);
            }
            catch (Exception ex)
            {
                ResetStartingToInactive();
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.VirtualDisplayCreateFailed,
                    $"创建虚拟副屏异常：{ex.Message}",
                    Profile: profile,
                    Layout: layout,
                    DriverProbe: probe);
            }

            if (!created || string.IsNullOrWhiteSpace(virtualDisplayId))
            {
                ResetStartingToInactive();
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.VirtualDisplayCreateFailed,
                    string.IsNullOrWhiteSpace(createError) ? "创建虚拟副屏失败。" : createError,
                    Profile: profile,
                    Layout: layout,
                    DriverProbe: probe);
            }

            createdVirtualDisplay = true;
            string driverName = string.IsNullOrWhiteSpace(probe.DriverName) ? probe.Kind.ToString() : probe.DriverName;

            lock (_gate)
            {
                _activeSessionId = sessionId;
                _activeVirtualDisplayId = virtualDisplayId;
                _activeDriverName = driverName;
                _activeClientLabel = clientLabel;
                _activeProfile = profile;
                _activeLayout = layout;
                _heartbeatTimeout = request.HeartbeatTimeout;
                _lastHeartbeatUtc = _clock();
            }

            _ledger.SetSessionContext(sessionId, virtualDisplayId, persist: true);

            // 8. Redline 2: publish visible, non-dismissible banner BEFORE blanking physical outputs.
            PublishActiveBanner("Connecting", $"正在建立虚拟副屏 {profile.Width}x{profile.Height}@{profile.RefreshHz}Hz，按 {_emergencyHotkeyHint} 可随时紧急恢复实体屏。");

            if (IsStartupAborted())
            {
                var abortReport = EndSessionInternal(PrivacySessionEndReason.EmergencyRestoreHotkey, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.VirtualDisplayCreateFailed,
                    "启动过程已被中断或触发紧急恢复，已自动清理。",
                    SessionId: sessionId,
                    Profile: profile,
                    Layout: layout,
                    DriverProbe: probe,
                    RollbackReport: abortReport);
            }

            // 9. Optionally blank physical display outputs (with guaranteed rollback on any subsequent failure).
            if (request.BlankPhysicalDisplays && attachedPhysical.Count > 0)
            {
                var ids = new List<string>(attachedPhysical.Count);
                for (int i = 0; i < attachedPhysical.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(attachedPhysical[i].DisplayId))
                        ids.Add(attachedPhysical[i].DisplayId);
                }

                if (ids.Count > 0)
                {
                    bool blanked;
                    string blankError;
                    try
                    {
                        blanked = _driver.TrySetPhysicalDisplaysOutputEnabled(ids, enabled: false, out blankError);
                    }
                    catch (Exception ex)
                    {
                        var rb = EndSessionInternal(PrivacySessionEndReason.StartupFailed, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);
                        return new PrivacyDisplayStartResult(
                            false,
                            PrivacyDisplayRejectReason.PhysicalOutputBlankFailed,
                            $"关闭实体显示器输出异常，已回滚：{ex.Message}",
                            SessionId: sessionId,
                            Profile: profile,
                            Layout: layout,
                            DriverProbe: probe,
                            RollbackReport: rb);
                    }

                    if (!blanked)
                    {
                        var rb = EndSessionInternal(PrivacySessionEndReason.StartupFailed, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);
                        return new PrivacyDisplayStartResult(
                            false,
                            PrivacyDisplayRejectReason.PhysicalOutputBlankFailed,
                            string.IsNullOrWhiteSpace(blankError) ? "关闭实体显示器输出失败，已回滚。" : blankError,
                            SessionId: sessionId,
                            Profile: profile,
                            Layout: layout,
                            DriverProbe: probe,
                            RollbackReport: rb);
                    }

                    lock (_gate)
                    {
                        _physicalDisplaysBlanked = true;
                        _blankedDisplayIds.Clear();
                        _blankedDisplayIds.AddRange(ids);
                    }

                    PublishActiveBanner("Connecting", $"隐私屏已关闭 {ids.Count} 台实体显示器输出；可随时一键断开或按 {_emergencyHotkeyHint} 紧急恢复。");
                }
            }

            // 10. Migrate requested windows into the virtual display (write-ahead ledger; rollback everything on failure).
            if (request.WindowHandlesToMigrate is { Count: > 0 } handles)
            {
                if (_windowHost is null)
                {
                    var rb = EndSessionInternal(PrivacySessionEndReason.MigrationFailed, forceRestorePhysical: false, markDisposed: false, recoverFromLedgerOnly: false);
                    return new PrivacyDisplayStartResult(
                        false,
                        PrivacyDisplayRejectReason.WindowMigrationFailed,
                        "请求迁入窗口但未配置窗口迁移宿主，已恢复实体屏并销毁虚拟副屏。",
                        SessionId: sessionId,
                        Profile: profile,
                        Layout: layout,
                        DriverProbe: probe,
                        RollbackReport: rb);
                }

                for (int i = 0; i < handles.Count; i++)
                {
                    if (IsStartupAborted())
                    {
                        var abortReport = EndSessionInternal(PrivacySessionEndReason.EmergencyRestoreHotkey, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);
                        return new PrivacyDisplayStartResult(
                            false,
                            PrivacyDisplayRejectReason.WindowMigrationFailed,
                            "窗口迁入期间会话被中止，已恢复实体屏并归还已迁入窗口。",
                            SessionId: sessionId,
                            Profile: profile,
                            Layout: layout,
                            DriverProbe: probe,
                            RollbackReport: abortReport);
                    }

                    long hwnd = handles[i];
                    if (!TryMigrateSingleWindow(hwnd, sessionId, profile, layout, out var migError))
                    {
                        var rb = EndSessionInternal(PrivacySessionEndReason.MigrationFailed, forceRestorePhysical: false, markDisposed: false, recoverFromLedgerOnly: false);
                        return new PrivacyDisplayStartResult(
                            false,
                            PrivacyDisplayRejectReason.WindowMigrationFailed,
                            $"迁入窗口 0x{hwnd:X} 失败，已回滚恢复实体屏并归还全部窗口：{migError}",
                            SessionId: sessionId,
                            Profile: profile,
                            Layout: layout,
                            DriverProbe: probe,
                            RollbackReport: rb);
                    }
                }
            }

            // 11. Mark Active and publish final visible non-dismissible banner.
            PrivacyScreenBannerState activeBanner;
            lock (_gate)
            {
                if (_disposed || _startupCancelled || _state != PrivacyDisplaySessionState.Starting)
                {
                    // Handled below outside lock.
                    activeBanner = _currentBanner;
                }
                else
                {
                    _state = PrivacyDisplaySessionState.Active;
                    _lastHeartbeatUtc = _clock();
                    activeBanner = BuildActiveBannerLocked("Connected", BuildConnectedSummaryLocked());
                    _currentBanner = activeBanner;
                }
            }

            if (State != PrivacyDisplaySessionState.Active)
            {
                var abortReport = EndSessionInternal(PrivacySessionEndReason.EmergencyRestoreHotkey, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.VirtualDisplayCreateFailed,
                    "会话在激活前被取消，已完成恢复。",
                    SessionId: sessionId,
                    Profile: profile,
                    Layout: layout,
                    DriverProbe: probe,
                    RollbackReport: abortReport);
            }

            RaiseBannerChanged(activeBanner);

            return new PrivacyDisplayStartResult(
                Success: true,
                RejectReason: PrivacyDisplayRejectReason.None,
                Message: $"虚拟副屏会话 {sessionId} 已启动（{profile.Width}x{profile.Height}@{profile.RefreshHz}Hz，已迁入 {_ledger.Count} 个窗口）。",
                SessionId: sessionId,
                VirtualDisplayId: virtualDisplayId,
                Profile: profile,
                Layout: layout,
                DriverProbe: probe,
                Banner: activeBanner);
        }
        catch (Exception ex)
        {
            if (createdVirtualDisplay)
            {
                var rb = EndSessionInternal(PrivacySessionEndReason.StartupFailed, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);
                return new PrivacyDisplayStartResult(
                    false,
                    PrivacyDisplayRejectReason.VirtualDisplayCreateFailed,
                    $"启动虚拟副屏会话发生未预期异常，已完成安全回滚：{ex.Message}",
                    SessionId: sessionId,
                    RollbackReport: rb);
            }

            ResetStartingToInactive();
            return new PrivacyDisplayStartResult(
                false,
                PrivacyDisplayRejectReason.VirtualDisplayCreateFailed,
                $"启动虚拟副屏会话异常：{ex.Message}",
                SessionId: sessionId);
        }
    }

    public PrivacyWindowMigrateResult MigrateWindow(
        long hwnd,
        RemoteAuthScope callerScope = RemoteAuthScope.RemoteControl,
        RemoteScopedToken? authToken = null,
        ReadOnlySpan<byte> expectedSubjectPublicKey = default,
        RemoteCapabilityFlags requiredCapability = RemoteCapabilityFlags.RemoteScreenStream)
    {
        var auth = ValidateAuthorization(callerScope, authToken, requiredCapability, expectedSubjectPublicKey, _clock());
        if (!auth.Allowed)
            return new PrivacyWindowMigrateResult(false, auth.RejectReason, auth.Message, auth.TokenRejectReason);

        string? sessionId;
        VirtualDisplayProfile? profile;
        VirtualDisplayLayout? layout;
        lock (_gate)
        {
            if (_disposed)
                return new PrivacyWindowMigrateResult(false, PrivacyDisplayRejectReason.Disposed, "控制器已释放。");
            if (_state != PrivacyDisplaySessionState.Active || _activeProfile is null || _activeLayout is null || string.IsNullOrWhiteSpace(_activeSessionId))
                return new PrivacyWindowMigrateResult(false, PrivacyDisplayRejectReason.WindowMigrationFailed, "当前无活跃的虚拟副屏会话，无法迁入窗口。");
            sessionId = _activeSessionId;
            profile = _activeProfile;
            layout = _activeLayout;
        }

        if (_windowHost is null)
            return new PrivacyWindowMigrateResult(false, PrivacyDisplayRejectReason.WindowMigrationFailed, "未配置窗口迁移宿主。");

        if (!TryMigrateSingleWindow(hwnd, sessionId, profile.Value, layout.Value, out var error))
            return new PrivacyWindowMigrateResult(false, PrivacyDisplayRejectReason.WindowMigrationFailed, error);

        PublishActiveBanner("Connected", BuildConnectedSummary());
        return new PrivacyWindowMigrateResult(true, PrivacyDisplayRejectReason.None, $"窗口 0x{hwnd:X} 已迁入虚拟副屏。");
    }

    public bool RecordHeartbeat(DateTimeOffset? nowUtc = null)
    {
        lock (_gate)
        {
            if (_disposed || _state != PrivacyDisplaySessionState.Active)
                return false;
            _lastHeartbeatUtc = nowUtc ?? _clock();
            return true;
        }
    }

    public PrivacySessionEndReport? CheckHeartbeat(DateTimeOffset? nowUtc = null)
    {
        bool timedOut;
        lock (_gate)
        {
            if (_disposed || _state != PrivacyDisplaySessionState.Active || _lastHeartbeatUtc is null)
                return null;
            var now = nowUtc ?? _clock();
            timedOut = now - _lastHeartbeatUtc.Value >= _heartbeatTimeout;
        }

        return timedOut
            ? EndSessionInternal(PrivacySessionEndReason.HeartbeatTimeout, forceRestorePhysical: false, markDisposed: false, recoverFromLedgerOnly: false)
            : null;
    }

    public PrivacySessionEndReport Disconnect(PrivacySessionEndReason reason = PrivacySessionEndReason.ClientDisconnected)
        => EndSessionInternal(reason, forceRestorePhysical: false, markDisposed: false, recoverFromLedgerOnly: false);

    /// <summary>
    /// Unconditional local emergency restore (08 §6 Redline 2). Never blocked by remote auth scopes.
    /// Always attempts to re-enable physical display outputs, return all migrated windows, and destroy
    /// the virtual display.
    /// </summary>
    public PrivacySessionEndReport TriggerEmergencyRestore()
        => EndSessionInternal(PrivacySessionEndReason.EmergencyRestoreHotkey, forceRestorePhysical: true, markDisposed: false, recoverFromLedgerOnly: false);

    /// <summary>
    /// Recovers leftover windows and virtual display recorded in the persisted <see cref="WindowMigrationLedger"/>
    /// after an abnormal restart/crash.
    /// </summary>
    public PrivacySessionEndReport RecoverPendingFromLedger()
    {
        _ledger.Reload();
        bool hasPending = _ledger.HasPendingSessionContext;
        return EndSessionInternal(
            PrivacySessionEndReason.CrashRecovery,
            forceRestorePhysical: hasPending,
            markDisposed: false,
            recoverFromLedgerOnly: true);
    }

    public void Dispose()
    {
        EndSessionInternal(PrivacySessionEndReason.ControllerDisposed, forceRestorePhysical: false, markDisposed: true, recoverFromLedgerOnly: false);
    }

    private static bool TryDetectCovertFlags(PrivacyDisplayStartRequest request, out List<string> flags)
    {
        flags = new List<string>();
        if (request.SuppressVisibleBanner) flags.Add(nameof(request.SuppressVisibleBanner));
        if (request.HideSystemNotice) flags.Add(nameof(request.HideSystemNotice));
        if (request.DisableEmergencyRestore) flags.Add(nameof(request.DisableEmergencyRestore));
        if (request.DisableOneClickDisconnect) flags.Add(nameof(request.DisableOneClickDisconnect));
        if (request.AllowBannerDismiss) flags.Add(nameof(request.AllowBannerDismiss));
        return flags.Count > 0;
    }

    private (bool Allowed, PrivacyDisplayRejectReason RejectReason, RemoteTokenRejectReason? TokenRejectReason, string Message)
        ValidateAuthorization(
            RemoteAuthScope callerScope,
            RemoteScopedToken? token,
            RemoteCapabilityFlags requiredCapability,
            ReadOnlySpan<byte> expectedSubjectPublicKey,
            DateTimeOffset nowUtc)
    {
        if (callerScope != RemoteAuthScope.RemoteControl)
        {
            return (false, PrivacyDisplayRejectReason.UnauthorizedScope, RemoteTokenRejectReason.ScopeMismatch,
                $"作用域越权拦截：虚拟副屏与隐私屏仅允许 RemoteControl 作用域，已拒绝 {callerScope}。");
        }

        if (_authRegistry is not null)
        {
            if (token is null)
            {
                return (false, PrivacyDisplayRejectReason.InvalidAuthToken, RemoteTokenRejectReason.MalformedToken,
                    "缺少已签发的 RemoteControl 作用域令牌，拒绝操控虚拟副屏与隐私屏。");
            }

            var verify = _authRegistry.VerifyToken(
                token,
                RemoteAuthScope.RemoteControl,
                requiredCapability,
                expectedSubjectPublicKey,
                nowUtc);
            if (!verify.IsValid)
            {
                var reason = verify.RejectReason == RemoteTokenRejectReason.ScopeMismatch
                    ? PrivacyDisplayRejectReason.UnauthorizedScope
                    : PrivacyDisplayRejectReason.InvalidAuthToken;
                return (false, reason, verify.RejectReason, verify.Message);
            }

            return (true, PrivacyDisplayRejectReason.None, null, string.Empty);
        }

        if (token is not null)
        {
            if (!RemoteAuthScopeRegistry.TryParseScopeWireName(token.Scope, out var tokenScope)
                || tokenScope != RemoteAuthScope.RemoteControl)
            {
                return (false, PrivacyDisplayRejectReason.UnauthorizedScope, RemoteTokenRejectReason.ScopeMismatch,
                    $"令牌作用域越权拦截：虚拟副屏与隐私屏仅允许 remote_control，已拒绝 {token.Scope}。");
            }
        }

        return (true, PrivacyDisplayRejectReason.None, null, string.Empty);
    }

    private bool TryMigrateSingleWindow(
        long hwnd,
        string sessionId,
        VirtualDisplayProfile profile,
        VirtualDisplayLayout layout,
        out string error)
    {
        if (hwnd == 0)
        {
            error = "窗口句柄 (Hwnd) 不能为 0。";
            return false;
        }

        if (_windowHost is null)
        {
            error = "未配置窗口迁移宿主。";
            return false;
        }

        CapturedWindowState snapshot;
        bool captured;
        string captureErr;
        try
        {
            captured = _windowHost.TryCaptureWindow(hwnd, out snapshot, out captureErr);
        }
        catch (Exception ex)
        {
            error = $"采集窗口 0x{hwnd:X} 状态异常：{ex.Message}";
            return false;
        }

        if (!captured)
        {
            error = string.IsNullOrWhiteSpace(captureErr) ? $"采集窗口 0x{hwnd:X} 状态失败。" : captureErr;
            return false;
        }

        var entry = new WindowMigrationEntry(
            Hwnd: hwnd,
            WindowTitle: snapshot.WindowTitle,
            OriginalDisplayId: snapshot.DisplayId ?? string.Empty,
            OriginalDpi: snapshot.Dpi > 0 ? snapshot.Dpi : VirtualDisplayPlanner.StandardDpi,
            OriginalNormalBounds: snapshot.NormalBounds,
            OriginalBounds: snapshot.Bounds,
            RestoreState: snapshot.State,
            MigratedAtUtc: _clock(),
            SessionId: sessionId);

        // Write-ahead persistence before moving so a crash mid-move can still restore the window.
        bool newlyRecorded = _ledger.RecordMigration(entry, persist: true);
        var targetRect = VirtualDisplayPlanner.ComputeTargetWindowRect(layout);

        bool moved;
        string moveErr;
        try
        {
            moved = _windowHost.TryMoveWindowToVirtualDisplay(hwnd, targetRect, profile.Dpi, maximize: true, out moveErr);
        }
        catch (Exception ex)
        {
            if (newlyRecorded)
                TryRemoveLedgerEntryBestEffort(hwnd);
            error = $"移动窗口 0x{hwnd:X} 至虚拟副屏异常：{ex.Message}";
            return false;
        }

        if (!moved)
        {
            if (newlyRecorded)
                TryRemoveLedgerEntryBestEffort(hwnd);
            error = string.IsNullOrWhiteSpace(moveErr) ? $"移动窗口 0x{hwnd:X} 至虚拟副屏失败。" : moveErr;
            return false;
        }

        error = string.Empty;
        return true;
    }

    private void TryRemoveLedgerEntryBestEffort(long hwnd)
    {
        try { _ledger.Remove(hwnd, persist: true); } catch { }
    }

    private PrivacySessionEndReport EndSessionInternal(
        PrivacySessionEndReason reason,
        bool forceRestorePhysical,
        bool markDisposed,
        bool recoverFromLedgerOnly)
    {
        string? sessionId;
        string? virtualDisplayId;
        bool wasBlanked;
        List<string> blankedIds;
        bool hadPendingLedger = _ledger.HasPendingEntries;
        string? ledgerVdispId = _ledger.ActiveVirtualDisplayId;

        lock (_gate)
        {
            if (_state == PrivacyDisplaySessionState.Restoring)
            {
                if (markDisposed) _disposed = true;
                return new PrivacySessionEndReport(
                    reason, _activeSessionId, _activeVirtualDisplayId, _physicalDisplaysBlanked,
                    PhysicalDisplaysRestored: !_physicalDisplaysBlanked,
                    TotalWindowsInLedger: _ledger.Count,
                    RestoredWindowCount: 0,
                    FailedWindowCount: 0,
                    VirtualDisplayDestroyed: string.IsNullOrWhiteSpace(_activeVirtualDisplayId),
                    RestorePlans: Array.Empty<WindowRestorePlan>(),
                    Errors: Array.Empty<string>(),
                    Message: "正在执行恢复流程，已忽略重复触发。");
            }

            bool hasActiveWork = _state == PrivacyDisplaySessionState.Active
                || _state == PrivacyDisplaySessionState.Starting
                || _physicalDisplaysBlanked
                || !string.IsNullOrWhiteSpace(_activeVirtualDisplayId)
                || (recoverFromLedgerOnly && (hadPendingLedger || !string.IsNullOrWhiteSpace(ledgerVdispId)))
                || hadPendingLedger;

            if (!hasActiveWork && !forceRestorePhysical)
            {
                if (markDisposed)
                {
                    _disposed = true;
                    _state = PrivacyDisplaySessionState.Disposed;
                }
                return new PrivacySessionEndReport(
                    reason, null, null,
                    PhysicalDisplaysWereBlanked: false,
                    PhysicalDisplaysRestored: true,
                    TotalWindowsInLedger: 0,
                    RestoredWindowCount: 0,
                    FailedWindowCount: 0,
                    VirtualDisplayDestroyed: true,
                    RestorePlans: Array.Empty<WindowRestorePlan>(),
                    Errors: Array.Empty<string>(),
                    Message: "无活跃虚拟副屏会话，无需恢复。");
            }

            if (_state == PrivacyDisplaySessionState.Starting)
                _startupCancelled = true;

            sessionId = _activeSessionId ?? _ledger.ActiveSessionId;
            virtualDisplayId = _activeVirtualDisplayId ?? ledgerVdispId;
            wasBlanked = _physicalDisplaysBlanked;
            blankedIds = new List<string>(_blankedDisplayIds);

            _state = PrivacyDisplaySessionState.Restoring;
            if (markDisposed)
                _disposed = true;
        }

        var errors = new List<string>();
        IReadOnlyList<PhysicalDisplayInfo> currentPhysical = Array.Empty<PhysicalDisplayInfo>();
        try
        {
            currentPhysical = _driver.GetPhysicalDisplays() ?? Array.Empty<PhysicalDisplayInfo>();
        }
        catch (Exception ex)
        {
            errors.Add($"枚举当前实体显示器失败：{ex.Message}");
        }

        // Step 1 (highest priority): restore physical display output immediately.
        bool physicalRestored = true;
        if (wasBlanked || forceRestorePhysical)
        {
            var idSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var idsToEnable = new List<string>();
            for (int i = 0; i < blankedIds.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(blankedIds[i]) && idSet.Add(blankedIds[i]))
                    idsToEnable.Add(blankedIds[i]);
            }
            for (int i = 0; i < currentPhysical.Count; i++)
            {
                var d = currentPhysical[i];
                if (d.IsAttached && !string.IsNullOrWhiteSpace(d.DisplayId) && idSet.Add(d.DisplayId))
                    idsToEnable.Add(d.DisplayId);
            }

            if (wasBlanked || idsToEnable.Count > 0)
            {
                try
                {
                    if (!_driver.TrySetPhysicalDisplaysOutputEnabled(idsToEnable, enabled: true, out var restoreErr))
                    {
                        physicalRestored = false;
                        errors.Add(string.IsNullOrWhiteSpace(restoreErr) ? "恢复实体显示器输出失败。" : $"恢复实体显示器输出失败：{restoreErr}");
                    }
                }
                catch (Exception ex)
                {
                    physicalRestored = false;
                    errors.Add($"恢复实体显示器输出异常：{ex.Message}");
                }
            }
        }

        // Step 2: return every window recorded in the ledger to its original physical display (or primary fallback).
        IReadOnlyList<WindowRestorePlan> plans = Array.Empty<WindowRestorePlan>();
        try
        {
            plans = _ledger.BuildRestorePlans(currentPhysical);
        }
        catch (Exception ex)
        {
            errors.Add($"构建窗口归还计划失败：{ex.Message}");
        }

        int restoredCount = 0;
        int failedCount = 0;
        for (int i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            if (_windowHost is null)
            {
                failedCount++;
                errors.Add($"窗口 0x{plan.Hwnd:X} 无法归还：未配置窗口迁移宿主。");
                continue;
            }

            try
            {
                if (_windowHost.TryRestoreWindow(plan, out var err))
                {
                    restoredCount++;
                    try { _ledger.Remove(plan.Hwnd, persist: true); }
                    catch (Exception lex) { errors.Add($"更新账本移除窗口 0x{plan.Hwnd:X} 失败：{lex.Message}"); }
                }
                else
                {
                    failedCount++;
                    errors.Add($"归还窗口 0x{plan.Hwnd:X} 失败：{(string.IsNullOrWhiteSpace(err) ? "未知错误" : err)}");
                }
            }
            catch (Exception ex)
            {
                failedCount++;
                errors.Add($"归还窗口 0x{plan.Hwnd:X} 异常：{ex.Message}");
            }
        }

        // Step 3: destroy the virtual display.
        bool vdispDestroyed = true;
        if (!string.IsNullOrWhiteSpace(virtualDisplayId))
        {
            try
            {
                if (!_driver.TryDestroyVirtualDisplay(virtualDisplayId, out var destroyErr))
                {
                    vdispDestroyed = false;
                    errors.Add($"销毁虚拟副屏 {virtualDisplayId} 失败：{(string.IsNullOrWhiteSpace(destroyErr) ? "未知错误" : destroyErr)}");
                }
            }
            catch (Exception ex)
            {
                vdispDestroyed = false;
                errors.Add($"销毁虚拟副屏 {virtualDisplayId} 异常：{ex.Message}");
            }
        }

        // Step 4: clear ledger session context once destroyed & empty.
        try
        {
            if (vdispDestroyed && failedCount == 0 && !_ledger.HasPendingEntries)
                _ledger.SetSessionContext(null, null, persist: true);
            else if (vdispDestroyed)
                _ledger.SetSessionContext(sessionId, null, persist: true);
        }
        catch (Exception ex)
        {
            errors.Add($"清理账本会话上下文失败：{ex.Message}");
        }

        PrivacyScreenBannerState nextBanner;
        var now = _clock();
        lock (_gate)
        {
            _activeSessionId = null;
            _activeVirtualDisplayId = vdispDestroyed ? null : virtualDisplayId;
            _activeProfile = null;
            _activeLayout = null;
            _activeDriverName = string.Empty;
            _activeClientLabel = string.Empty;
            _physicalDisplaysBlanked = wasBlanked && !physicalRestored;
            if (physicalRestored)
                _blankedDisplayIds.Clear();
            _lastHeartbeatUtc = null;
            _state = _disposed ? PrivacyDisplaySessionState.Disposed : PrivacyDisplaySessionState.Inactive;

            if (_physicalDisplaysBlanked && !_disposed)
            {
                nextBanner = new PrivacyScreenBannerState(
                    IsVisible: true,
                    CanDismiss: false,
                    SystemNoticeRequired: true,
                    SessionId: sessionId ?? string.Empty,
                    ClientLabel: string.Empty,
                    ConnectionStatus: "RestorePending",
                    PhysicalDisplaysBlanked: true,
                    MigratedWindowCount: _ledger.Count,
                    VirtualDisplayId: _activeVirtualDisplayId,
                    DriverName: string.Empty,
                    EmergencyRestoreHotkeyHint: _emergencyHotkeyHint,
                    DisconnectCommandId: DisconnectCommandId,
                    EmergencyRestoreCommandId: EmergencyRestoreCommandId,
                    OneClickDisconnect: () => _ = TriggerEmergencyRestore(),
                    EmergencyRestorePhysicalDisplays: () => _ = TriggerEmergencyRestore(),
                    StatusMessage: $"警告：实体显示器输出尚未完全恢复，请立即点击紧急恢复或按 {_emergencyHotkeyHint}！",
                    UpdatedAtUtc: now);
            }
            else
            {
                nextBanner = BuildHiddenBanner(now, $"会话已结束（{reason}）");
            }

            _currentBanner = nextBanner;
        }

        var report = new PrivacySessionEndReport(
            Reason: reason,
            SessionId: sessionId,
            VirtualDisplayId: virtualDisplayId,
            PhysicalDisplaysWereBlanked: wasBlanked,
            PhysicalDisplaysRestored: physicalRestored,
            TotalWindowsInLedger: plans.Count,
            RestoredWindowCount: restoredCount,
            FailedWindowCount: failedCount,
            VirtualDisplayDestroyed: vdispDestroyed,
            RestorePlans: plans,
            Errors: errors,
            Message: errors.Count == 0
                ? $"虚拟副屏会话已安全结束（{reason}）：实体屏已恢复，归还 {restoredCount}/{plans.Count} 个窗口，虚拟副屏已销毁。"
                : $"虚拟副屏会话结束（{reason}），但存在 {errors.Count} 项恢复异常（已归还 {restoredCount}/{plans.Count} 个窗口，实体屏恢复={physicalRestored}，虚拟屏销毁={vdispDestroyed}）。");

        RaiseBannerChanged(nextBanner);
        RaiseSessionEnded(report);
        return report;
    }

    private void ResetStartingToInactive()
    {
        lock (_gate)
        {
            if (_state == PrivacyDisplaySessionState.Starting)
                _state = _disposed ? PrivacyDisplaySessionState.Disposed : PrivacyDisplaySessionState.Inactive;
        }
    }

    private bool IsStartupAborted()
    {
        lock (_gate)
            return _disposed || _startupCancelled || _state != PrivacyDisplaySessionState.Starting;
    }

    private void PublishActiveBanner(string connectionStatus, string message)
    {
        PrivacyScreenBannerState banner;
        lock (_gate)
        {
            if (_disposed || (_state != PrivacyDisplaySessionState.Starting && _state != PrivacyDisplaySessionState.Active))
                return;
            banner = BuildActiveBannerLocked(connectionStatus, message);
            _currentBanner = banner;
        }

        RaiseBannerChanged(banner);
    }

    private string BuildConnectedSummary()
    {
        lock (_gate)
            return BuildConnectedSummaryLocked();
    }

    private string BuildConnectedSummaryLocked()
    {
        string blankText = _physicalDisplaysBlanked ? "实体屏输出已关闭（隐私保护中）" : "实体屏输出保持开启";
        return $"远程控制已连接（{_activeClientLabel}）· {blankText} · 已迁入 {_ledger.Count} 个窗口 · 按 {_emergencyHotkeyHint} 紧急恢复。";
    }

    private PrivacyScreenBannerState BuildActiveBannerLocked(string connectionStatus, string statusMessage) =>
        new(
            IsVisible: true,
            CanDismiss: false,
            SystemNoticeRequired: true,
            SessionId: _activeSessionId ?? string.Empty,
            ClientLabel: _activeClientLabel,
            ConnectionStatus: connectionStatus,
            PhysicalDisplaysBlanked: _physicalDisplaysBlanked,
            MigratedWindowCount: _ledger.Count,
            VirtualDisplayId: _activeVirtualDisplayId,
            DriverName: _activeDriverName,
            EmergencyRestoreHotkeyHint: _emergencyHotkeyHint,
            DisconnectCommandId: DisconnectCommandId,
            EmergencyRestoreCommandId: EmergencyRestoreCommandId,
            OneClickDisconnect: () => _ = Disconnect(PrivacySessionEndReason.UserOneClickDisconnect),
            EmergencyRestorePhysicalDisplays: () => _ = TriggerEmergencyRestore(),
            StatusMessage: statusMessage,
            UpdatedAtUtc: _clock());

    private PrivacyScreenBannerState BuildHiddenBanner(DateTimeOffset nowUtc, string statusMessage) =>
        new(
            IsVisible: false,
            CanDismiss: false,
            SystemNoticeRequired: false,
            SessionId: string.Empty,
            ClientLabel: string.Empty,
            ConnectionStatus: "Disconnected",
            PhysicalDisplaysBlanked: false,
            MigratedWindowCount: 0,
            VirtualDisplayId: null,
            DriverName: string.Empty,
            EmergencyRestoreHotkeyHint: _emergencyHotkeyHint,
            DisconnectCommandId: DisconnectCommandId,
            EmergencyRestoreCommandId: EmergencyRestoreCommandId,
            OneClickDisconnect: null,
            EmergencyRestorePhysicalDisplays: null,
            StatusMessage: statusMessage,
            UpdatedAtUtc: nowUtc);

    private void RaiseBannerChanged(PrivacyScreenBannerState banner)
    {
        var handler = BannerStateChanged;
        if (handler is null) return;
        try { handler(banner); } catch { }
    }

    private void RaiseSessionEnded(PrivacySessionEndReport report)
    {
        var handler = SessionEnded;
        if (handler is null) return;
        try { handler(report); } catch { }
    }
}
