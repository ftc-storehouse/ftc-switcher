using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FtcSwitcher.Memory;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Extensions;

/// <summary>
/// Independent opt-in switches for Project AETHER T-23 ecosystem levers.
/// All four levers default to <see langword="false"/> and never touch <c>vault/</c>.
/// </summary>
internal sealed record EcosystemLeversConfig(
    bool WorkerWWallpaperEnabled = false,
    bool Spout2ShareEnabled = false,
    bool VTubeStudioBridgeEnabled = false,
    bool WasmPluginSandboxEnabled = false)
{
    public const bool VaultAccessForbidden = true;

    public static EcosystemLeversConfig Default { get; } = new();
}

// ============================================================================
// Lever 1: WorkerW Wallpaper Layer <-> TOPMOST Dual-Mode Controller
// ============================================================================

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum DesktopLayerMode
{
    Hidden = 0,
    TopMostOverlay = 1,
    WorkerWWallpaper = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum DesktopLayerTransitionReason
{
    Applied = 0,
    WallpaperLeverDisabled = 1,
    WorkerWProbeFailedFallbackTopMost = 2,
    WorkerWAttachFailedFallbackTopMost = 3,
    HiddenForMeetingMode = 4,
    HiddenForAntiCheat = 5,
    UserRequestedHide = 6,
    InvalidStageHandle = 7
}

internal sealed record DesktopLayerState(
    DesktopLayerMode RequestedMode,
    DesktopLayerMode EffectiveMode,
    bool IsVisible,
    bool IsTopMost,
    IntPtr AttachedWorkerWHwnd,
    DesktopLayerTransitionReason Reason,
    string DiagnosticMessage);

/// <summary>
/// Injectable desktop shell window probe enabling deterministic offline unit tests
/// for <c>WorkerW</c> wallpaper attachment, <c>TOPMOST</c> restoration, and immediate hiding.
/// </summary>
internal interface IDesktopLayerProbe
{
    bool TryFindWorkerW(out IntPtr workerWHwnd, out string detail);
    bool TryAttachToWorkerW(IntPtr stageHwnd, IntPtr workerWHwnd, out string detail);
    bool TryDetachAndSetTopMost(IntPtr stageHwnd, out string detail);
    bool TryHideStage(IntPtr stageHwnd, out string detail);
}

/// <summary>
/// Standard Win32 <c>user32.dll</c> probe for resolving the desktop <c>WorkerW</c> host window.
/// Uses read-only window enumeration and standard parenting/z-order APIs only (zero memory injection).
/// </summary>
internal sealed class Win32DesktopLayerProbe : IDesktopLayerProbe
{
    private const uint WmSpawnWorkerW = 0x052C;
    private const uint SmtoNormal = 0x0000;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwHide = 0;
    private static readonly IntPtr HwndTopMost = new(-1);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowExW(IntPtr parentHandle, IntPtr childAfter, string? className, string? windowTitle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeoutMs,
        out UIntPtr lpdwResult);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static Win32DesktopLayerProbe Instance { get; } = new();

    public bool TryFindWorkerW(out IntPtr workerWHwnd, out string detail)
    {
        workerWHwnd = IntPtr.Zero;
        try
        {
            var progman = FindWindowW("Progman", null);
            if (progman == IntPtr.Zero)
            {
                detail = "未找到 Progman 桌面宿主窗口。";
                return false;
            }

            _ = SendMessageTimeoutW(progman, WmSpawnWorkerW, new UIntPtr(0x0D), new IntPtr(0x01), SmtoNormal, 1000, out _);

            IntPtr resolved = IntPtr.Zero;
            EnumWindows((topHandle, _) =>
            {
                var shellView = FindWindowExW(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shellView != IntPtr.Zero)
                {
                    resolved = FindWindowExW(IntPtr.Zero, topHandle, "WorkerW", null);
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (resolved == IntPtr.Zero)
            {
                detail = "未探查到有效 WorkerW 壁纸层句柄。";
                return false;
            }

            workerWHwnd = resolved;
            detail = "ok";
            return true;
        }
        catch (Exception ex)
        {
            detail = $"WorkerW 探查异常：{ex.Message}";
            return false;
        }
    }

    public bool TryAttachToWorkerW(IntPtr stageHwnd, IntPtr workerWHwnd, out string detail)
    {
        if (stageHwnd == IntPtr.Zero || workerWHwnd == IntPtr.Zero)
        {
            detail = "无效窗口句柄。";
            return false;
        }

        try
        {
            var prev = SetParent(stageHwnd, workerWHwnd);
            if (prev == IntPtr.Zero && Marshal.GetLastWin32Error() != 0)
            {
                detail = $"SetParent 挂载 WorkerW 失败（Win32={Marshal.GetLastWin32Error()}）。";
                return false;
            }
            SetWindowPos(stageHwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
            detail = "ok";
            return true;
        }
        catch (Exception ex)
        {
            detail = $"挂载 WorkerW 异常：{ex.Message}";
            return false;
        }
    }

    public bool TryDetachAndSetTopMost(IntPtr stageHwnd, out string detail)
    {
        if (stageHwnd == IntPtr.Zero)
        {
            detail = "无效舞台窗口句柄。";
            return false;
        }

        try
        {
            _ = SetParent(stageHwnd, IntPtr.Zero);
            bool ok = SetWindowPos(stageHwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
            detail = ok ? "ok" : $"SetWindowPos TOPMOST 失败（Win32={Marshal.GetLastWin32Error()}）。";
            return ok;
        }
        catch (Exception ex)
        {
            detail = $"恢复 TOPMOST 异常：{ex.Message}";
            return false;
        }
    }

    public bool TryHideStage(IntPtr stageHwnd, out string detail)
    {
        if (stageHwnd == IntPtr.Zero)
        {
            detail = "无效舞台窗口句柄。";
            return false;
        }

        try
        {
            _ = ShowWindow(stageHwnd, SwHide);
            detail = "ok";
            return true;
        }
        catch (Exception ex)
        {
            detail = $"隐藏舞台窗口异常：{ex.Message}";
            return false;
        }
    }
}

/// <summary>
/// Dual-mode controller switching safely between <c>WorkerW</c> wallpaper layer and <c>TOPMOST</c> overlay.
/// Wallpaper mode defaults to off; any WorkerW probe/attach failure safely falls back to <c>TOPMOST</c>,
/// while meeting mode or anti-cheat detection immediately hides the stage.
/// </summary>
internal sealed class DesktopLayerModeController
{
    private readonly IDesktopLayerProbe _probe;
    private readonly object _gate = new();
    private bool _wallpaperLeverEnabled;
    private DesktopLayerState _currentState;

    public DesktopLayerModeController(
        IDesktopLayerProbe? probe = null,
        bool wallpaperLeverEnabled = false)
    {
        _probe = probe ?? Win32DesktopLayerProbe.Instance;
        _wallpaperLeverEnabled = wallpaperLeverEnabled;
        _currentState = new DesktopLayerState(
            RequestedMode: DesktopLayerMode.TopMostOverlay,
            EffectiveMode: DesktopLayerMode.Hidden,
            IsVisible: false,
            IsTopMost: false,
            AttachedWorkerWHwnd: IntPtr.Zero,
            Reason: DesktopLayerTransitionReason.Applied,
            DiagnosticMessage: "初始未挂载。");
    }

    public bool WallpaperLeverEnabled
    {
        get { lock (_gate) return _wallpaperLeverEnabled; }
        set { lock (_gate) _wallpaperLeverEnabled = value; }
    }

    public DesktopLayerState CurrentState
    {
        get { lock (_gate) return _currentState; }
    }

    public DesktopLayerState ApplyMode(
        IntPtr stageHwnd,
        DesktopLayerMode requestedMode,
        bool isMeetingMode = false,
        bool isAntiCheatActive = false,
        IEnumerable<string>? runningProcessNames = null)
    {
        lock (_gate)
        {
            var antiCheatDecision = AntiCheatVisibilityGuard.Evaluate(runningProcessNames);
            if (isAntiCheatActive || antiCheatDecision.IsDetected)
            {
                if (stageHwnd != IntPtr.Zero)
                    _probe.TryHideStage(stageHwnd, out _);

                var msg = antiCheatDecision.IsDetected && !string.IsNullOrWhiteSpace(antiCheatDecision.Reason)
                    ? antiCheatDecision.Reason!
                    : "反作弊隐匿已触发，立即隐藏舞台（涵盖 TOPMOST 与 WorkerW）。";

                _currentState = new DesktopLayerState(
                    RequestedMode: requestedMode,
                    EffectiveMode: DesktopLayerMode.Hidden,
                    IsVisible: false,
                    IsTopMost: false,
                    AttachedWorkerWHwnd: IntPtr.Zero,
                    Reason: DesktopLayerTransitionReason.HiddenForAntiCheat,
                    DiagnosticMessage: msg);
                return _currentState;
            }

            if (isMeetingMode)
            {
                if (stageHwnd != IntPtr.Zero)
                    _probe.TryHideStage(stageHwnd, out _);

                _currentState = new DesktopLayerState(
                    RequestedMode: requestedMode,
                    EffectiveMode: DesktopLayerMode.Hidden,
                    IsVisible: false,
                    IsTopMost: false,
                    AttachedWorkerWHwnd: IntPtr.Zero,
                    Reason: DesktopLayerTransitionReason.HiddenForMeetingMode,
                    DiagnosticMessage: "会议/演示模式已开启，立即隐藏舞台窗口。");
                return _currentState;
            }

            if (requestedMode == DesktopLayerMode.Hidden)
            {
                if (stageHwnd != IntPtr.Zero)
                    _probe.TryHideStage(stageHwnd, out _);

                _currentState = new DesktopLayerState(
                    RequestedMode: DesktopLayerMode.Hidden,
                    EffectiveMode: DesktopLayerMode.Hidden,
                    IsVisible: false,
                    IsTopMost: false,
                    AttachedWorkerWHwnd: IntPtr.Zero,
                    Reason: DesktopLayerTransitionReason.UserRequestedHide,
                    DiagnosticMessage: "用户已主动隐藏舞台。");
                return _currentState;
            }

            if (stageHwnd == IntPtr.Zero)
            {
                _currentState = new DesktopLayerState(
                    RequestedMode: requestedMode,
                    EffectiveMode: DesktopLayerMode.Hidden,
                    IsVisible: false,
                    IsTopMost: false,
                    AttachedWorkerWHwnd: IntPtr.Zero,
                    Reason: DesktopLayerTransitionReason.InvalidStageHandle,
                    DiagnosticMessage: "舞台窗口句柄为空，无法切换桌面层级。");
                return _currentState;
            }

            if (requestedMode == DesktopLayerMode.WorkerWWallpaper)
            {
                if (!_wallpaperLeverEnabled)
                {
                    _probe.TryDetachAndSetTopMost(stageHwnd, out _);
                    _currentState = new DesktopLayerState(
                        RequestedMode: requestedMode,
                        EffectiveMode: DesktopLayerMode.TopMostOverlay,
                        IsVisible: true,
                        IsTopMost: true,
                        AttachedWorkerWHwnd: IntPtr.Zero,
                        Reason: DesktopLayerTransitionReason.WallpaperLeverDisabled,
                        DiagnosticMessage: "WorkerW 壁纸层默认关闭，保持 TOPMOST 悬浮形态。");
                    return _currentState;
                }

                if (!_probe.TryFindWorkerW(out var workerW, out var findDetail) || workerW == IntPtr.Zero)
                {
                    _probe.TryDetachAndSetTopMost(stageHwnd, out _);
                    _currentState = new DesktopLayerState(
                        RequestedMode: requestedMode,
                        EffectiveMode: DesktopLayerMode.TopMostOverlay,
                        IsVisible: true,
                        IsTopMost: true,
                        AttachedWorkerWHwnd: IntPtr.Zero,
                        Reason: DesktopLayerTransitionReason.WorkerWProbeFailedFallbackTopMost,
                        DiagnosticMessage: $"WorkerW 探查失败（{findDetail}），已安全回退 TOPMOST。");
                    return _currentState;
                }

                if (!_probe.TryAttachToWorkerW(stageHwnd, workerW, out var attachDetail))
                {
                    _probe.TryDetachAndSetTopMost(stageHwnd, out _);
                    _currentState = new DesktopLayerState(
                        RequestedMode: requestedMode,
                        EffectiveMode: DesktopLayerMode.TopMostOverlay,
                        IsVisible: true,
                        IsTopMost: true,
                        AttachedWorkerWHwnd: IntPtr.Zero,
                        Reason: DesktopLayerTransitionReason.WorkerWAttachFailedFallbackTopMost,
                        DiagnosticMessage: $"WorkerW 挂载失败（{attachDetail}），已安全回退 TOPMOST。");
                    return _currentState;
                }

                _currentState = new DesktopLayerState(
                    RequestedMode: requestedMode,
                    EffectiveMode: DesktopLayerMode.WorkerWWallpaper,
                    IsVisible: true,
                    IsTopMost: false,
                    AttachedWorkerWHwnd: workerW,
                    Reason: DesktopLayerTransitionReason.Applied,
                    DiagnosticMessage: "已切换至 WorkerW 壁纸层形态。");
                return _currentState;
            }

            // Standard TOPMOST overlay mode
            _probe.TryDetachAndSetTopMost(stageHwnd, out _);
            _currentState = new DesktopLayerState(
                RequestedMode: DesktopLayerMode.TopMostOverlay,
                EffectiveMode: DesktopLayerMode.TopMostOverlay,
                IsVisible: true,
                IsTopMost: true,
                AttachedWorkerWHwnd: IntPtr.Zero,
                Reason: DesktopLayerTransitionReason.Applied,
                DiagnosticMessage: "已切换至 TOPMOST 悬浮形态。");
            return _currentState;
        }
    }
}

// ============================================================================
// Lever 2: Spout2 Zero-Copy Frame Sharing Privacy Policy
// ============================================================================

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum Spout2ShareBlockReason
{
    None = 0,
    DisabledByDefault = 1,
    MeetingModeActive = 2,
    AntiCheatActive = 3,
    AccountOrVaultUiForbidden = 4,
    SensitiveBubbleForbidden = 5,
    PrivacyOverlayForbidden = 6,
    InvalidSenderName = 7,
    ResolutionOutOfBounds = 8
}

internal sealed record Spout2ShareOptions(
    bool Enabled = false,
    string SenderName = "FtcSwitcher.Stage",
    int MaxWidth = 3840,
    int MaxHeight = 2160,
    bool AllowAlphaChannel = true,
    bool IncludeOverlayBubbles = false,
    bool IncludeAccountUi = false)
{
    public static Spout2ShareOptions Default { get; } = new();
}

internal sealed record Spout2ShareContext(
    bool IsMeetingMode = false,
    bool IsAntiCheatActive = false,
    bool HasSensitiveBubbleVisible = false,
    bool HasAccountOrVaultUiVisible = false,
    bool HasPrivacyOrPasswordWindowVisible = false,
    int FrameWidth = 1920,
    int FrameHeight = 1080,
    IEnumerable<string>? RunningProcessNames = null);

internal sealed record Spout2ShareDecision(
    bool IsAllowed,
    bool ShouldPublishStageTextureOnly,
    bool MustStripBubblesAndAccountUi,
    string? EffectiveSenderName,
    Spout2ShareBlockReason BlockReason,
    string Message);

/// <summary>
/// Privacy-first contract for zero-copy <c>Spout2</c> texture sharing (e.g. OBS transparent capture).
/// Disabled by default; blocks sharing during meeting mode, anti-cheat presence, or whenever
/// sensitive bubbles, account management UI, or vault views are present.
/// </summary>
internal static class Spout2SharePolicy
{
    private static readonly Regex SafeSenderNameRx = new(
        @"^[A-Za-z0-9._\-]{1,64}$",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly string[] ForbiddenSenderKeywords =
    [
        "vault", "auth", "token", "secret", "password", "credential", "account", "keyring"
    ];

    public static Spout2ShareDecision Evaluate(
        Spout2ShareOptions? options,
        Spout2ShareContext? context)
    {
        var opt = options ?? Spout2ShareOptions.Default;
        var ctx = context ?? new Spout2ShareContext();

        if (!opt.Enabled)
        {
            return Block(Spout2ShareBlockReason.DisabledByDefault, "Spout2 零拷贝共享默认关闭，需用户显式开启。");
        }

        if (ctx.IsMeetingMode)
        {
            return Block(Spout2ShareBlockReason.MeetingModeActive, "会议/演示模式已开启，禁止向外声明 Spout2 共享画面。");
        }

        var ac = AntiCheatVisibilityGuard.Evaluate(ctx.RunningProcessNames);
        if (ctx.IsAntiCheatActive || ac.IsDetected)
        {
            return Block(Spout2ShareBlockReason.AntiCheatActive, "检测到反作弊保护状态，已立即阻断 Spout2 共享。");
        }

        if (opt.IncludeAccountUi || ctx.HasAccountOrVaultUiVisible)
        {
            return Block(Spout2ShareBlockReason.AccountOrVaultUiForbidden, "Spout2 共享严格禁止携带账号管理界面或 vault 视图。");
        }

        if (opt.IncludeOverlayBubbles || ctx.HasSensitiveBubbleVisible)
        {
            return Block(Spout2ShareBlockReason.SensitiveBubbleForbidden, "Spout2 共享严格禁止携带敏感提示气泡或文本覆层。");
        }

        if (ctx.HasPrivacyOrPasswordWindowVisible)
        {
            return Block(Spout2ShareBlockReason.PrivacyOverlayForbidden, "检测到隐私/密码/支付窗口处于可见状态，已阻断 Spout2 共享。");
        }

        var sender = (opt.SenderName ?? string.Empty).Trim();
        if (!SafeSenderNameRx.IsMatch(sender)
            || ForbiddenSenderKeywords.Any(k => sender.Contains(k, StringComparison.OrdinalIgnoreCase)))
        {
            return Block(Spout2ShareBlockReason.InvalidSenderName, $"Spout2 SenderName 非法或包含敏感词：{sender}");
        }

        int maxW = Math.Clamp(opt.MaxWidth, 64, 7680);
        int maxH = Math.Clamp(opt.MaxHeight, 64, 4320);
        if (ctx.FrameWidth < 64 || ctx.FrameWidth > maxW || ctx.FrameHeight < 64 || ctx.FrameHeight > maxH)
        {
            return Block(
                Spout2ShareBlockReason.ResolutionOutOfBounds,
                $"帧尺寸越界（{ctx.FrameWidth}x{ctx.FrameHeight}，允许 64..{maxW} x 64..{maxH}）。");
        }

        return new Spout2ShareDecision(
            IsAllowed: true,
            ShouldPublishStageTextureOnly: true,
            MustStripBubblesAndAccountUi: true,
            EffectiveSenderName: sender,
            BlockReason: Spout2ShareBlockReason.None,
            Message: $"允许以纯舞台纹理声明 Spout2 共享（Sender={sender}，{ctx.FrameWidth}x{ctx.FrameHeight}，已强制剥离气泡与账号界面）。");
    }

    private static Spout2ShareDecision Block(Spout2ShareBlockReason reason, string message) =>
        new(
            IsAllowed: false,
            ShouldPublishStageTextureOnly: false,
            MustStripBubblesAndAccountUi: true,
            EffectiveSenderName: null,
            BlockReason: reason,
            Message: message);
}

// ============================================================================
// Lever 3: VTube Studio Local WS API (127.0.0.1:8001) Read-Only Parameter Bridge
// ============================================================================

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum VtsBridgeError
{
    None = 0,
    DisabledByDefault = 1,
    NonLoopbackEndpointRejected = 2,
    InvalidPortRejected = 3,
    InvalidJson = 4,
    UnsupportedApiName = 5,
    ForbiddenExternalConfigMutation = 6,
    UnsupportedMessageType = 7,
    InvalidParameterArgument = 8,
    VaultOrSecretReferenceForbidden = 9,
    ApiErrorResponse = 10,
    TransportFailed = 11
}

internal sealed record VtsTrackingParameterValue(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("value")] double Value,
    [property: JsonPropertyName("weight")] double? Weight = null);

internal sealed record VtsParameterSnapshot(
    string Name,
    double Value,
    double Min,
    double Max,
    double DefaultValue);

internal sealed record VtsMessageEnvelope(
    string ApiName,
    string ApiVersion,
    string MessageType,
    string RequestId,
    bool IsError,
    int? ErrorId,
    string? ErrorMessage,
    string? AuthenticationToken,
    bool? Authenticated,
    VtsParameterSnapshot? SingleParameter,
    IReadOnlyList<VtsParameterSnapshot> Parameters,
    IReadOnlyList<VtsTrackingParameterValue> InjectedParameters);

internal sealed record VtsProtocolResult(
    bool Success,
    VtsBridgeError Error,
    string Message,
    VtsMessageEnvelope? Envelope = null)
{
    public static VtsProtocolResult Ok(VtsMessageEnvelope envelope, string message = "ok") =>
        new(true, VtsBridgeError.None, message, envelope);

    public static VtsProtocolResult Fail(VtsBridgeError error, string message, VtsMessageEnvelope? envelope = null) =>
        new(false, error, message, envelope);
}

internal sealed record VTubeStudioBridgeOptions(
    bool Enabled = false,
    string EndpointUrl = VTubeStudioApiBridge.DefaultEndpointUrl,
    bool RequireDefaultPort8001 = true,
    int TimeoutMs = 3000)
{
    public static VTubeStudioBridgeOptions Default { get; } = new();
}

/// <summary>
/// Read-only / tracking-parameter bridge for the local <c>VTubeStudioPublicAPI</c> WebSocket (<c>127.0.0.1:8001</c>).
/// Strictly enforces loopback-only transport, builds and parses standard protocol frames
/// (authentication token request, authentication, parameter read, tracking parameter injection),
/// and explicitly forbids any external configuration-mutating commands.
/// </summary>
internal sealed class VTubeStudioApiBridge
{
    public const string ApiName = "VTubeStudioPublicAPI";
    public const string ApiVersion = "1.0";
    public const int DefaultPort = 8001;
    public const string DefaultEndpointUrl = "ws://127.0.0.1:8001";
    public const int MaxFrameBytes = 256 * 1024;

    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex SafeIdentifierRx = new(
        @"^[A-Za-z0-9_.\-]{1,64}$",
        RegexOptions.None, RxTimeout);

    private static readonly HashSet<string> AllowedOutboundTypes = new(StringComparer.Ordinal)
    {
        "APIStateRequest",
        "AuthenticationTokenRequest",
        "AuthenticationRequest",
        "InputParameterListRequest",
        "ParameterValueRequest",
        "LiveModelParameterListRequest",
        "InjectParameterDataRequest"
    };

    private static readonly HashSet<string> AllowedInboundTypes = new(StringComparer.Ordinal)
    {
        "APIStateResponse",
        "AuthenticationTokenResponse",
        "AuthenticationResponse",
        "InputParameterListResponse",
        "ParameterValueResponse",
        "LiveModelParameterListResponse",
        "InjectParameterDataResponse",
        "APIError",
        // Allow parsing outbound request frames too for round-trip inspection & local mock servers
        "APIStateRequest",
        "AuthenticationTokenRequest",
        "AuthenticationRequest",
        "InputParameterListRequest",
        "ParameterValueRequest",
        "LiveModelParameterListRequest",
        "InjectParameterDataRequest"
    };

    private static readonly HashSet<string> ForbiddenExternalMutationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ModelLoadRequest",
        "MoveModelRequest",
        "HotkeyTriggerRequest",
        "ColorTintRequest",
        "ExpressionActivationRequest",
        "ParameterCreationRequest",
        "ParameterDeletionRequest",
        "ItemLoadRequest",
        "ItemUnloadRequest",
        "ItemAnimationControlRequest",
        "ItemMoveRequest",
        "ArtMeshSelectionRequest",
        "PhysicsOverrideRequest",
        "PostProcessingUpdateRequest",
        "NDIStatusRequest"
    };

    private readonly VTubeStudioBridgeOptions _options;

    public VTubeStudioApiBridge(VTubeStudioBridgeOptions? options = null)
    {
        _options = options ?? VTubeStudioBridgeOptions.Default;
    }

    public VTubeStudioBridgeOptions Options => _options;

    /// <summary>
    /// Validates that the VTube Studio WebSocket endpoint is strictly <c>ws://127.0.0.1:&lt;port&gt;</c>.
    /// </summary>
    public static bool TryValidateLoopbackEndpoint(
        string? endpointUrl,
        out Uri? uri,
        out VtsBridgeError error,
        out string message,
        bool requireDefaultPort8001 = true)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(endpointUrl))
        {
            error = VtsBridgeError.NonLoopbackEndpointRejected;
            message = "VTube Studio WS 端点不能为空。";
            return false;
        }

        if (!Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out var parsed))
        {
            error = VtsBridgeError.NonLoopbackEndpointRejected;
            message = "VTube Studio WS 端点 URL 格式无效。";
            return false;
        }

        if (!string.Equals(parsed.Scheme, "ws", StringComparison.OrdinalIgnoreCase))
        {
            error = VtsBridgeError.NonLoopbackEndpointRejected;
            message = $"仅允许本地明文回环 ws:// 协议，已拒绝 {parsed.Scheme}://。";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = VtsBridgeError.VaultOrSecretReferenceForbidden;
            message = "WS 端点禁止携带 UserInfo 凭据。";
            return false;
        }

        if (!IPAddress.TryParse(parsed.Host, out var ip) || !IPAddress.Loopback.Equals(ip))
        {
            error = VtsBridgeError.NonLoopbackEndpointRejected;
            message = $"严格仅允许 127.0.0.1 回环连接，已拒绝主机：{parsed.Host}。";
            return false;
        }

        if (requireDefaultPort8001)
        {
            if (parsed.Port != DefaultPort)
            {
                error = VtsBridgeError.InvalidPortRejected;
                message = $"严格模式仅允许 VTube Studio 默认回环端口 {DefaultPort}，已拒绝端口：{parsed.Port}。";
                return false;
            }
        }
        else if (parsed.Port < 1024 || parsed.Port > 65535)
        {
            error = VtsBridgeError.InvalidPortRejected;
            message = $"本地回环端口必须在 1024..65535 之间，已拒绝：{parsed.Port}。";
            return false;
        }

        uri = parsed;
        error = VtsBridgeError.None;
        message = "ok";
        return true;
    }

    public static string BuildAuthenticationTokenRequest(
        string requestId,
        string pluginName,
        string pluginDeveloper)
    {
        ValidateSafeId(requestId, nameof(requestId));
        ValidateCleanDisplayText(pluginName, nameof(pluginName));
        ValidateCleanDisplayText(pluginDeveloper, nameof(pluginDeveloper));

        var payload = new
        {
            apiName = ApiName,
            apiVersion = ApiVersion,
            requestID = requestId.Trim(),
            messageType = "AuthenticationTokenRequest",
            data = new
            {
                pluginName = pluginName.Trim(),
                pluginDeveloper = pluginDeveloper.Trim()
            }
        };
        return JsonSerializer.Serialize(payload, JsonRead.Compact);
    }

    public static string BuildAuthenticationRequest(
        string requestId,
        string pluginName,
        string pluginDeveloper,
        string authenticationToken)
    {
        ValidateSafeId(requestId, nameof(requestId));
        ValidateCleanDisplayText(pluginName, nameof(pluginName));
        ValidateCleanDisplayText(pluginDeveloper, nameof(pluginDeveloper));
        if (string.IsNullOrWhiteSpace(authenticationToken) || authenticationToken.Length > 256)
            throw new ArgumentException("authenticationToken 无效。", nameof(authenticationToken));

        var payload = new
        {
            apiName = ApiName,
            apiVersion = ApiVersion,
            requestID = requestId.Trim(),
            messageType = "AuthenticationRequest",
            data = new
            {
                pluginName = pluginName.Trim(),
                pluginDeveloper = pluginDeveloper.Trim(),
                authenticationToken = authenticationToken.Trim()
            }
        };
        return JsonSerializer.Serialize(payload, JsonRead.Compact);
    }

    public static string BuildParameterValueRequest(string requestId, string parameterName)
    {
        ValidateSafeId(requestId, nameof(requestId));
        ValidateSafeId(parameterName, nameof(parameterName));

        var payload = new
        {
            apiName = ApiName,
            apiVersion = ApiVersion,
            requestID = requestId.Trim(),
            messageType = "ParameterValueRequest",
            data = new
            {
                name = parameterName.Trim()
            }
        };
        return JsonSerializer.Serialize(payload, JsonRead.Compact);
    }

    public static string BuildInputParameterListRequest(string requestId)
    {
        ValidateSafeId(requestId, nameof(requestId));

        var payload = new
        {
            apiName = ApiName,
            apiVersion = ApiVersion,
            requestID = requestId.Trim(),
            messageType = "InputParameterListRequest",
            data = new { }
        };
        return JsonSerializer.Serialize(payload, JsonRead.Compact);
    }

    public static string BuildInjectParameterDataRequest(
        string requestId,
        IReadOnlyList<VtsTrackingParameterValue> parameterValues,
        string mode = "set",
        bool faceFound = true)
    {
        ValidateSafeId(requestId, nameof(requestId));
        if (parameterValues is null || parameterValues.Count == 0 || parameterValues.Count > 64)
            throw new ArgumentException("parameterValues 数量必须在 1..64 之间。", nameof(parameterValues));

        var cleanMode = (mode ?? "set").Trim().ToLowerInvariant();
        if (cleanMode is not ("set" or "add"))
            throw new ArgumentException("mode 仅允许 set 或 add。", nameof(mode));

        var sanitized = new List<object>(parameterValues.Count);
        foreach (var p in parameterValues)
        {
            if (p is null)
                throw new ArgumentException("parameterValues 包含空项。", nameof(parameterValues));
            ValidateSafeId(p.Id, nameof(parameterValues));
            if (double.IsNaN(p.Value) || double.IsInfinity(p.Value) || Math.Abs(p.Value) > 1_000_000.0)
                throw new ArgumentException($"参数 {p.Id} 数值非法或越界。", nameof(parameterValues));

            if (p.Weight.HasValue)
            {
                if (double.IsNaN(p.Weight.Value) || double.IsInfinity(p.Weight.Value))
                    throw new ArgumentException($"参数 {p.Id} 权重非法。", nameof(parameterValues));
                sanitized.Add(new { id = p.Id.Trim(), value = p.Value, weight = Math.Clamp(p.Weight.Value, 0.0, 1.0) });
            }
            else
            {
                sanitized.Add(new { id = p.Id.Trim(), value = p.Value });
            }
        }

        var payload = new
        {
            apiName = ApiName,
            apiVersion = ApiVersion,
            requestID = requestId.Trim(),
            messageType = "InjectParameterDataRequest",
            data = new
            {
                faceFound,
                mode = cleanMode,
                parameterValues = sanitized
            }
        };
        return JsonSerializer.Serialize(payload, JsonRead.Compact);
    }

    /// <summary>
    /// Validates an outbound <c>VTubeStudioPublicAPI</c> frame, rejecting any external config mutation
    /// command or <c>vault/</c> leakage before anything touches the loopback socket.
    /// </summary>
    public static VtsProtocolResult ValidateOutboundMessage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "出站协议帧不能为空。");

        if (Encoding.UTF8.GetByteCount(json) > MaxFrameBytes)
            return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "出站协议帧超过体积上限。");

        if (BiTemporalMemoryGraph.ContainsAbsoluteOrVaultPath(json))
            return VtsProtocolResult.Fail(VtsBridgeError.VaultOrSecretReferenceForbidden, "出站协议帧禁止携带本机绝对路径或 vault/ 引用。");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, $"出站 JSON 语法错误：{ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "出站帧必须是 JSON 对象。");

            var apiName = JsonRead.Str(root, "apiName");
            if (!string.Equals(apiName, ApiName, StringComparison.Ordinal))
                return VtsProtocolResult.Fail(VtsBridgeError.UnsupportedApiName, $"未知 apiName：{apiName}");

            var msgType = JsonRead.Str(root, "messageType") ?? string.Empty;
            if (ForbiddenExternalMutationTypes.Contains(msgType))
            {
                return VtsProtocolResult.Fail(
                    VtsBridgeError.ForbiddenExternalConfigMutation,
                    $"只读参数桥接器严格禁止修改 VTube Studio 外部配置或触发模型变更消息：{msgType}");
            }

            if (!AllowedOutboundTypes.Contains(msgType))
            {
                return VtsProtocolResult.Fail(
                    VtsBridgeError.UnsupportedMessageType,
                    $"消息类型不在只读参数桥接器白名单内：{msgType}");
            }

            return ParseMessage(json);
        }
    }

    /// <summary>
    /// Parses a standard <c>VTubeStudioPublicAPI</c> JSON message (both request and response frames).
    /// </summary>
    public static VtsProtocolResult ParseMessage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "消息内容为空。");

        if (Encoding.UTF8.GetByteCount(json) > MaxFrameBytes)
            return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "消息体积超过上限。");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, $"非法 JSON：{ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "协议消息根必须为对象。");

            var apiName = JsonRead.Str(root, "apiName") ?? string.Empty;
            if (!string.Equals(apiName, ApiName, StringComparison.Ordinal))
                return VtsProtocolResult.Fail(VtsBridgeError.UnsupportedApiName, $"协议名必须为 {ApiName}，实际为 {apiName}。");

            var apiVersion = JsonRead.Str(root, "apiVersion") ?? ApiVersion;
            var msgType = JsonRead.Str(root, "messageType") ?? string.Empty;
            var requestId = JsonRead.Str(root, "requestID") ?? string.Empty;

            if (ForbiddenExternalMutationTypes.Contains(msgType))
            {
                return VtsProtocolResult.Fail(
                    VtsBridgeError.ForbiddenExternalConfigMutation,
                    $"检测到禁止的外部配置修改消息类型：{msgType}");
            }

            if (!AllowedInboundTypes.Contains(msgType))
                return VtsProtocolResult.Fail(VtsBridgeError.UnsupportedMessageType, $"不支持的消息类型：{msgType}");

            bool hasData = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object;

            bool isError = string.Equals(msgType, "APIError", StringComparison.Ordinal);
            int? errorId = null;
            string? errorMsg = null;
            string? authToken = null;
            bool? authenticated = null;
            VtsParameterSnapshot? singleParam = null;
            var paramList = new List<VtsParameterSnapshot>();
            var injectedList = new List<VtsTrackingParameterValue>();

            if (hasData)
            {
                if (isError)
                {
                    errorId = (int?)JsonRead.Long(data, "errorID");
                    errorMsg = JsonRead.Str(data, "message");
                }

                authToken = JsonRead.Str(data, "authenticationToken");
                authenticated = JsonRead.Bool(data, "authenticated");

                if (string.Equals(msgType, "ParameterValueResponse", StringComparison.Ordinal))
                {
                    var name = JsonRead.Str(data, "name");
                    var val = JsonRead.Double(data, "value");
                    if (!string.IsNullOrWhiteSpace(name) && val.HasValue)
                    {
                        singleParam = new VtsParameterSnapshot(
                            name,
                            val.Value,
                            JsonRead.Double(data, "min") ?? -1.0,
                            JsonRead.Double(data, "max") ?? 1.0,
                            JsonRead.Double(data, "defaultValue") ?? 0.0);
                    }
                }

                foreach (var arrName in new[] { "defaultParameters", "customParameters", "parameters" })
                {
                    if (data.TryGetProperty(arrName, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in arr.EnumerateArray())
                        {
                            var name = JsonRead.Str(item, "name");
                            var val = JsonRead.Double(item, "value");
                            if (string.IsNullOrWhiteSpace(name) || !val.HasValue) continue;
                            paramList.Add(new VtsParameterSnapshot(
                                name,
                                val.Value,
                                JsonRead.Double(item, "min") ?? -1.0,
                                JsonRead.Double(item, "max") ?? 1.0,
                                JsonRead.Double(item, "defaultValue") ?? 0.0));
                        }
                    }
                }

                if (data.TryGetProperty("parameterValues", out var injArr) && injArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in injArr.EnumerateArray())
                    {
                        var id = JsonRead.Str(item, "id");
                        var val = JsonRead.Double(item, "value");
                        if (string.IsNullOrWhiteSpace(id) || !val.HasValue) continue;
                        injectedList.Add(new VtsTrackingParameterValue(id, val.Value, JsonRead.Double(item, "weight")));
                    }
                }
            }

            var envelope = new VtsMessageEnvelope(
                ApiName: apiName,
                ApiVersion: apiVersion,
                MessageType: msgType,
                RequestId: requestId,
                IsError: isError,
                ErrorId: errorId,
                ErrorMessage: errorMsg,
                AuthenticationToken: authToken,
                Authenticated: authenticated,
                SingleParameter: singleParam,
                Parameters: paramList,
                InjectedParameters: injectedList);

            return isError
                ? VtsProtocolResult.Fail(VtsBridgeError.ApiErrorResponse, errorMsg ?? "VTube Studio APIError", envelope)
                : VtsProtocolResult.Ok(envelope);
        }
    }

    /// <summary>
    /// Executes a single loopback WebSocket request-response exchange against <c>127.0.0.1</c>
    /// when this lever is explicitly enabled. Proxy is disabled to prevent accidental traffic egress.
    /// </summary>
    public async Task<VtsProtocolResult> SendAndReceiveAsync(
        string outboundJson,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            return VtsProtocolResult.Fail(VtsBridgeError.DisabledByDefault, "VTube Studio 本地桥接器默认关闭。");

        if (!TryValidateLoopbackEndpoint(
            _options.EndpointUrl,
            out var uri,
            out var epErr,
            out var epMsg,
            _options.RequireDefaultPort8001) || uri is null)
        {
            return VtsProtocolResult.Fail(epErr, epMsg);
        }

        var outboundCheck = ValidateOutboundMessage(outboundJson);
        if (!outboundCheck.Success)
            return outboundCheck;

        int timeoutMs = Math.Clamp(_options.TimeoutMs, 200, 15_000);
        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            using var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            await ws.ConnectAsync(uri, linkedCts.Token).ConfigureAwait(false);

            var sendBytes = AtomicIo.Utf8NoBom.GetBytes(outboundJson);
            await ws.SendAsync(sendBytes, WebSocketMessageType.Text, endOfMessage: true, linkedCts.Token).ConfigureAwait(false);

            var recvBuf = new byte[8192];
            using var ms = new MemoryStream();
            while (true)
            {
                var segment = new ArraySegment<byte>(recvBuf);
                var result = await ws.ReceiveAsync(segment, linkedCts.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                if (ms.Length + result.Count > MaxFrameBytes)
                    return VtsProtocolResult.Fail(VtsBridgeError.InvalidJson, "VTube Studio 响应帧超过体积上限。");

                ms.Write(recvBuf, 0, result.Count);
                if (result.EndOfMessage)
                    break;
            }

            if (ws.State == WebSocketState.Open)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false); }
                catch { }
            }

            var responseText = Encoding.UTF8.GetString(ms.ToArray());
            return ParseMessage(responseText);
        }
        catch (Exception ex)
        {
            return VtsProtocolResult.Fail(VtsBridgeError.TransportFailed, $"VTube Studio 回环 WS 通信失败：{ex.Message}");
        }
    }

    private static void ValidateSafeId(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeIdentifierRx.IsMatch(value.Trim()))
            throw new ArgumentException($"标识 {paramName} 格式非法。", paramName);
        if (value.Contains("vault", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"标识 {paramName} 禁止引用 vault。", paramName);
    }

    private static void ValidateCleanDisplayText(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 64)
            throw new ArgumentException($"{paramName} 长度必须在 1..64 之间。", paramName);
        if (BiTemporalMemoryGraph.ContainsAbsoluteOrVaultPath(value) || MemorySanitizer.ContainsCredential(value))
            throw new ArgumentException($"{paramName} 包含禁止的路径或凭据模式。", paramName);
    }
}

// ============================================================================
// Lever 4: WASM Plugin Fuel-Metered Sandbox Policy Validator
// ============================================================================

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum WasmSandboxError
{
    None = 0,
    SandboxDisabledByDefault = 1,
    InvalidArgument = 2,
    InvalidWasmMagicOrVersion = 3,
    MalformedWasmBinary = 4,
    ModuleTooLarge = 5,
    FuelBudgetInvalidOrExceeded = 6,
    MemoryLimitExceeded = 7,
    ForbiddenVaultOrCredentialAccess = 8,
    ForbiddenFilesystemWriteImport = 9,
    ForbiddenProcessImport = 10,
    ForbiddenNetworkImport = 11,
    UnlistedImportFunction = 12,
    ForbiddenCapabilityRequested = 13,
    ForbiddenPathAccess = 14
}

internal sealed record WasmImportDescriptor(
    string ModuleName,
    string FieldName,
    byte ImportKind)
{
    public string FullName => $"{ModuleName}.{FieldName}";
}

internal sealed record WasmPluginManifest(
    string PluginId,
    string DisplayName,
    long RequestedFuel,
    IReadOnlyList<string>? DeclaredImports = null,
    IReadOnlyList<string>? RequestedPaths = null,
    bool RequestsFilesystemWrite = false,
    bool RequestsProcessSpawn = false,
    bool RequestsNetworkAccess = false,
    bool RequestsVaultOrAccountAccess = false);

internal sealed record WasmSandboxPolicyOptions(
    bool Enabled = false,
    int MaxModuleBytes = 2 * 1024 * 1024,
    long MaxFuelBudget = 1_000_000L,
    int MaxMemoryPages = 64,
    IReadOnlySet<string>? AllowedImportFunctions = null)
{
    public static readonly IReadOnlySet<string> DefaultAllowedImportFunctions = new HashSet<string>(StringComparer.Ordinal)
    {
        "ftc_stage_ro.get_time_us",
        "ftc_stage_ro.get_beat_phase",
        "ftc_stage_ro.get_emotion_code",
        "ftc_stage_ro.emit_pose_delta",
        "ftc_math.sin_f32",
        "ftc_math.cos_f32",
        "ftc_math.clamp_f32"
    };

    public static WasmSandboxPolicyOptions Default { get; } = new();

    public IReadOnlySet<string> EffectiveAllowedImports => AllowedImportFunctions ?? DefaultAllowedImportFunctions;
}

internal sealed record WasmValidationResult(
    bool IsAllowed,
    WasmSandboxError Error,
    string Message,
    int ModuleByteLength,
    long ApprovedFuelBudget,
    int DeclaredMemoryPages,
    IReadOnlyList<WasmImportDescriptor> ParsedBinaryImports)
{
    public static WasmValidationResult Allow(
        int byteLen,
        long approvedFuel,
        int memoryPages,
        IReadOnlyList<WasmImportDescriptor> imports) =>
        new(true, WasmSandboxError.None, "WASM 插件通过魔数、体积、Fuel 与白名单沙箱校验。", byteLen, approvedFuel, memoryPages, imports);

    public static WasmValidationResult Deny(
        WasmSandboxError error,
        string message,
        int byteLen = 0,
        int memoryPages = 0,
        IReadOnlyList<WasmImportDescriptor>? imports = null) =>
        new(false, error, message, byteLen, 0, memoryPages, imports ?? []);
}

/// <summary>
/// Deterministic Fuel meter enforcing hard instruction/step budgets for sandboxed WASM plugins.
/// </summary>
internal sealed class WasmFuelMeter
{
    public long Budget { get; }
    public long Consumed { get; private set; }
    public long Remaining => Math.Max(0L, Budget - Consumed);
    public bool IsExhausted { get; private set; }

    public WasmFuelMeter(long budget)
    {
        if (budget <= 0)
            throw new ArgumentOutOfRangeException(nameof(budget), "Fuel 预算必须大于 0。");
        Budget = budget;
    }

    public bool TryConsume(long fuelUnits)
    {
        if (fuelUnits < 0)
            throw new ArgumentOutOfRangeException(nameof(fuelUnits), "Fuel 消耗不能为负数。");
        if (IsExhausted || fuelUnits > Remaining)
        {
            IsExhausted = true;
            return false;
        }
        Consumed += fuelUnits;
        return true;
    }
}

/// <summary>
/// Pure C# WebAssembly binary header/section &amp; sandbox policy validator (06 §3.3 T-23).
/// Validates <c>\0asm</c> magic + v1 version, max module size, Fuel budget ceiling, linear memory pages,
/// strict import function allowlist, and blocks any access to <c>vault/</c>, credentials, accounts,
/// filesystem writes, process spawning, or external networking.
/// </summary>
internal sealed class WasmPluginSandboxPolicy
{
    public const int HardMaxModuleBytes = 16 * 1024 * 1024;
    public const long HardMaxFuelBudget = 10_000_000L;

    private static readonly byte[] WasmMagicAndVersion = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

    private static readonly Regex SafePluginIdRx = new(
        @"^[A-Za-z0-9_.\-]{1,64}$",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly string[] VaultAndAccountTokens =
    [
        "vault", "credential", "cred_", "auth.json", "embeddedauth", "embeddedoauth",
        "account", "keyring", "dpapi", "token", "secret", "password", "state.vscdb",
        ".codex", ".gemini", "id_rsa", "id_ed25519", ".env"
    ];

    private static readonly string[] ProcessImportTokens =
    [
        "proc_spawn", "process_spawn", "spawn", "exec", "shell", "cmd_", "run_command",
        "system", "popen", "fork", "create_process", "child_process"
    ];

    private static readonly string[] NetworkImportTokens =
    [
        "http", "https", "fetch", "socket", "sock_", "tcp_", "udp_", "dns_",
        "net_", "network", "ws_", "websocket", "curl", "connect"
    ];

    private static readonly string[] FilesystemWriteImportTokens =
    [
        "wasi", "fd_write", "path_open", "path_unlink", "path_create", "path_remove",
        "path_rename", "fs_write", "file_write", "write_file", "delete_file", "unlink",
        "mkdir", "rmdir", "chmod", "chown", "rename_file", "truncate"
    ];

    private readonly WasmSandboxPolicyOptions _options;

    public WasmPluginSandboxPolicy(WasmSandboxPolicyOptions? options = null)
    {
        _options = options ?? WasmSandboxPolicyOptions.Default;
    }

    public WasmSandboxPolicyOptions Options => _options;

    public WasmValidationResult ValidateModule(
        ReadOnlySpan<byte> wasmBytes,
        WasmPluginManifest? manifest,
        bool requireEnabled = true)
    {
        if (requireEnabled && !_options.Enabled)
            return WasmValidationResult.Deny(WasmSandboxError.SandboxDisabledByDefault, "WASM 插件沙箱默认关闭，需用户显式启用。", wasmBytes.Length);

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.PluginId) || !SafePluginIdRx.IsMatch(manifest.PluginId.Trim()))
            return WasmValidationResult.Deny(WasmSandboxError.InvalidArgument, "插件清单或 PluginId 非法。", wasmBytes.Length);

        if (ReferencesVaultOrCredentials(manifest.PluginId) || ReferencesVaultOrCredentials(manifest.DisplayName))
            return WasmValidationResult.Deny(WasmSandboxError.ForbiddenVaultOrCredentialAccess, "插件标识禁止引用 vault 或凭据相关名称。", wasmBytes.Length);

        if (manifest.RequestsVaultOrAccountAccess)
            return WasmValidationResult.Deny(WasmSandboxError.ForbiddenVaultOrCredentialAccess, "WASM 插件严格禁止访问 vault/、凭据或账号池。", wasmBytes.Length);

        if (manifest.RequestsFilesystemWrite)
            return WasmValidationResult.Deny(WasmSandboxError.ForbiddenCapabilityRequested, "WASM 插件严格禁止请求文件系统写入权限。", wasmBytes.Length);

        if (manifest.RequestsProcessSpawn)
            return WasmValidationResult.Deny(WasmSandboxError.ForbiddenCapabilityRequested, "WASM 插件严格禁止请求进程启动权限。", wasmBytes.Length);

        if (manifest.RequestsNetworkAccess)
            return WasmValidationResult.Deny(WasmSandboxError.ForbiddenCapabilityRequested, "WASM 插件严格禁止请求外部网络访问权限。", wasmBytes.Length);

        int maxBytes = Math.Clamp(_options.MaxModuleBytes, 64, HardMaxModuleBytes);
        if (wasmBytes.Length < WasmMagicAndVersion.Length)
            return WasmValidationResult.Deny(WasmSandboxError.InvalidWasmMagicOrVersion, "WASM 模块长度不足 8 字节头。", wasmBytes.Length);

        if (wasmBytes.Length > maxBytes)
            return WasmValidationResult.Deny(WasmSandboxError.ModuleTooLarge, $"WASM 模块体积超限（{wasmBytes.Length} > {maxBytes} 字节）。", wasmBytes.Length);

        if (!wasmBytes[..8].SequenceEqual(WasmMagicAndVersion))
            return WasmValidationResult.Deny(WasmSandboxError.InvalidWasmMagicOrVersion, "WASM 魔数（\\0asm）或版本号（1）校验失败。", wasmBytes.Length);

        long maxFuel = Math.Clamp(_options.MaxFuelBudget, 1, HardMaxFuelBudget);
        if (manifest.RequestedFuel <= 0 || manifest.RequestedFuel > maxFuel)
            return WasmValidationResult.Deny(
                WasmSandboxError.FuelBudgetInvalidOrExceeded,
                $"Fuel 预算无效或超限（请求 {manifest.RequestedFuel}，允许 1..{maxFuel}）。",
                wasmBytes.Length);

        // Inspect requested paths in manifest.
        foreach (var rawPath in manifest.RequestedPaths ?? [])
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            var path = rawPath.Trim();
            if (ReferencesVaultOrCredentials(path))
                return WasmValidationResult.Deny(WasmSandboxError.ForbiddenVaultOrCredentialAccess, $"插件请求访问禁止路径（vault/凭据）：{path}", wasmBytes.Length);
            if (path.Contains("..", StringComparison.Ordinal)
                || BiTemporalMemoryGraph.ContainsAbsoluteOrVaultPath(path)
                || path.StartsWith('/')
                || path.StartsWith('\\'))
            {
                return WasmValidationResult.Deny(WasmSandboxError.ForbiddenPathAccess, $"插件禁止请求绝对路径或目录穿越：{path}", wasmBytes.Length);
            }
        }

        // Parse real WebAssembly binary sections (Import / Memory / Data / Custom).
        if (!TryParseWasmSections(wasmBytes, out var parsedImports, out int maxDeclaredPages, out var embeddedForbiddenHit, out var parseErr))
        {
            return WasmValidationResult.Deny(WasmSandboxError.MalformedWasmBinary, $"WASM 二进制段解析失败：{parseErr}", wasmBytes.Length);
        }

        int allowedPages = Math.Clamp(_options.MaxMemoryPages, 1, 1024);
        if (maxDeclaredPages > allowedPages)
        {
            return WasmValidationResult.Deny(
                WasmSandboxError.MemoryLimitExceeded,
                $"WASM 声明线性内存页数超限（{maxDeclaredPages} > {allowedPages} 页）。",
                wasmBytes.Length,
                maxDeclaredPages,
                parsedImports);
        }

        if (embeddedForbiddenHit is not null)
        {
            return WasmValidationResult.Deny(
                WasmSandboxError.ForbiddenVaultOrCredentialAccess,
                $"WASM 数据/自定义段包含禁止的 vault 或凭据路径字面量：{embeddedForbiddenHit}",
                wasmBytes.Length,
                maxDeclaredPages,
                parsedImports);
        }

        // Check every import (from binary Import section AND manifest DeclaredImports).
        var allowSet = _options.EffectiveAllowedImports;
        var allImports = new List<(string Module, string Field)>(parsedImports.Count + (manifest.DeclaredImports?.Count ?? 0));
        foreach (var imp in parsedImports)
            allImports.Add((imp.ModuleName, imp.FieldName));

        foreach (var declared in manifest.DeclaredImports ?? [])
        {
            if (string.IsNullOrWhiteSpace(declared)) continue;
            var trimmed = declared.Trim();
            int dot = trimmed.IndexOf('.');
            if (dot <= 0 || dot >= trimmed.Length - 1)
            {
                return WasmValidationResult.Deny(
                    WasmSandboxError.UnlistedImportFunction,
                    $"声明的导入函数格式必须为 module.function：{trimmed}",
                    wasmBytes.Length,
                    maxDeclaredPages,
                    parsedImports);
            }
            allImports.Add((trimmed[..dot], trimmed[(dot + 1)..]));
        }

        foreach (var (mod, field) in allImports)
        {
            var full = $"{mod}.{field}";
            var danger = ClassifyDangerousImport(mod, field);
            if (danger != WasmSandboxError.None)
            {
                return WasmValidationResult.Deny(
                    danger,
                    $"检测到高危禁止 WASM 导入函数：{full}（分类：{danger}）。",
                    wasmBytes.Length,
                    maxDeclaredPages,
                    parsedImports);
            }

            if (!allowSet.Contains(full))
            {
                return WasmValidationResult.Deny(
                    WasmSandboxError.UnlistedImportFunction,
                    $"WASM 导入函数不在安全白名单内：{full}。",
                    wasmBytes.Length,
                    maxDeclaredPages,
                    parsedImports);
            }
        }

        return WasmValidationResult.Allow(wasmBytes.Length, manifest.RequestedFuel, maxDeclaredPages, parsedImports);
    }

    public WasmFuelMeter CreateFuelMeter(long approvedFuel)
    {
        long maxFuel = Math.Clamp(_options.MaxFuelBudget, 1, HardMaxFuelBudget);
        if (approvedFuel <= 0 || approvedFuel > maxFuel)
            throw new ArgumentOutOfRangeException(nameof(approvedFuel), $"Fuel 必须在 1..{maxFuel} 之间。");
        return new WasmFuelMeter(approvedFuel);
    }

    private static WasmSandboxError ClassifyDangerousImport(string moduleName, string fieldName)
    {
        var combined = $"{moduleName}.{fieldName}";
        if (ReferencesVaultOrCredentials(moduleName) || ReferencesVaultOrCredentials(fieldName))
            return WasmSandboxError.ForbiddenVaultOrCredentialAccess;

        foreach (var tok in ProcessImportTokens)
        {
            if (combined.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return WasmSandboxError.ForbiddenProcessImport;
        }

        foreach (var tok in NetworkImportTokens)
        {
            if (combined.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return WasmSandboxError.ForbiddenNetworkImport;
        }

        foreach (var tok in FilesystemWriteImportTokens)
        {
            if (combined.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return WasmSandboxError.ForbiddenFilesystemWriteImport;
        }

        return WasmSandboxError.None;
    }

    private static bool ReferencesVaultOrCredentials(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (MemorySanitizer.ContainsCredential(text) || MemorySanitizer.ReferencesExcludedArtifact(text))
            return true;
        foreach (var tok in VaultAndAccountTokens)
        {
            if (text.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool TryParseWasmSections(
        ReadOnlySpan<byte> bytes,
        out List<WasmImportDescriptor> imports,
        out int maxMemoryPages,
        out string? forbiddenDataHit,
        out string error)
    {
        imports = [];
        maxMemoryPages = 0;
        forbiddenDataHit = null;
        error = string.Empty;

        int pos = 8;
        while (pos < bytes.Length)
        {
            byte sectionId = bytes[pos++];
            if (sectionId > 12)
            {
                error = $"未知 WASM 段编号：{sectionId}";
                return false;
            }

            if (!TryReadVarUInt32(bytes, ref pos, out uint sectionLen))
            {
                error = "段长度 LEB128 截断或溢出。";
                return false;
            }

            if (sectionLen > (uint)(bytes.Length - pos))
            {
                error = $"段 {sectionId} 长度越界（声明 {sectionLen}，剩余 {bytes.Length - pos}）。";
                return false;
            }

            var sectionPayload = bytes.Slice(pos, (int)sectionLen);
            pos += (int)sectionLen;

            switch (sectionId)
            {
                case 2: // Import section
                    if (!ParseImportSection(sectionPayload, imports, out error))
                        return false;
                    break;
                case 5: // Memory section
                    if (!ParseMemorySection(sectionPayload, ref maxMemoryPages, out error))
                        return false;
                    break;
                case 0:  // Custom section
                case 11: // Data section
                    forbiddenDataHit ??= ScanPayloadForForbiddenLiterals(sectionPayload);
                    break;
            }
        }

        return true;
    }

    private static bool ParseImportSection(
        ReadOnlySpan<byte> payload,
        List<WasmImportDescriptor> imports,
        out string error)
    {
        error = string.Empty;
        int pos = 0;
        if (!TryReadVarUInt32(payload, ref pos, out uint count))
        {
            error = "Import 段计数解码失败。";
            return false;
        }

        if (count > 2048)
        {
            error = $"Import 段数量异常（{count}）。";
            return false;
        }

        for (uint i = 0; i < count; i++)
        {
            if (!TryReadUtf8Name(payload, ref pos, out var modName)
                || !TryReadUtf8Name(payload, ref pos, out var fieldName))
            {
                error = $"Import[{i}] 模块或函数名解码失败。";
                return false;
            }

            if (pos >= payload.Length)
            {
                error = $"Import[{i}] 缺少导入类型字节。";
                return false;
            }

            byte kind = payload[pos++];
            switch (kind)
            {
                case 0x00: // func typeidx
                    if (!TryReadVarUInt32(payload, ref pos, out _))
                    {
                        error = $"Import[{i}] func typeidx 解码失败。";
                        return false;
                    }
                    break;
                case 0x01: // table: reftype + limits
                    if (pos >= payload.Length) { error = $"Import[{i}] table reftype 截断。"; return false; }
                    pos++;
                    if (!TrySkipLimits(payload, ref pos, out _, out _))
                    {
                        error = $"Import[{i}] table limits 截断。";
                        return false;
                    }
                    break;
                case 0x02: // memory: limits
                    if (!TrySkipLimits(payload, ref pos, out _, out _))
                    {
                        error = $"Import[{i}] memory limits 截断。";
                        return false;
                    }
                    break;
                case 0x03: // global: valtype + mutability
                    if (pos + 2 > payload.Length) { error = $"Import[{i}] global descriptor 截断。"; return false; }
                    pos += 2;
                    break;
                default:
                    error = $"Import[{i}] 未知导入类型 0x{kind:X2}。";
                    return false;
            }

            imports.Add(new WasmImportDescriptor(modName, fieldName, kind));
        }

        return true;
    }

    private static bool ParseMemorySection(
        ReadOnlySpan<byte> payload,
        ref int maxMemoryPages,
        out string error)
    {
        error = string.Empty;
        int pos = 0;
        if (!TryReadVarUInt32(payload, ref pos, out uint count))
        {
            error = "Memory 段计数解码失败。";
            return false;
        }

        for (uint i = 0; i < count; i++)
        {
            if (!TrySkipLimits(payload, ref pos, out uint minPages, out uint? maxPages))
            {
                error = $"Memory[{i}] limits 解码失败。";
                return false;
            }

            int declared = (int)Math.Min(int.MaxValue, Math.Max(minPages, maxPages ?? minPages));
            if (declared > maxMemoryPages)
                maxMemoryPages = declared;
        }

        return true;
    }

    private static bool TrySkipLimits(
        ReadOnlySpan<byte> payload,
        ref int pos,
        out uint min,
        out uint? max)
    {
        min = 0;
        max = null;
        if (pos >= payload.Length) return false;
        byte flags = payload[pos++];
        if (!TryReadVarUInt32(payload, ref pos, out min)) return false;
        if ((flags & 0x01) != 0)
        {
            if (!TryReadVarUInt32(payload, ref pos, out uint maxVal)) return false;
            max = maxVal;
        }
        return true;
    }

    private static bool TryReadUtf8Name(ReadOnlySpan<byte> payload, ref int pos, out string value)
    {
        value = string.Empty;
        if (!TryReadVarUInt32(payload, ref pos, out uint len)) return false;
        if (len > (uint)(payload.Length - pos) || len > 1024) return false;
        value = Encoding.UTF8.GetString(payload.Slice(pos, (int)len));
        pos += (int)len;
        return true;
    }

    private static bool TryReadVarUInt32(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        value = 0;
        int shift = 0;
        for (int i = 0; i < 5; i++)
        {
            if (pos >= data.Length) return false;
            byte b = data[pos++];
            value |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static string? ScanPayloadForForbiddenLiterals(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty) return null;

        // Extract printable ASCII runs to detect embedded paths like "vault/", "auth.json", "C:\\..."
        var sb = new StringBuilder(Math.Min(payload.Length, 4096));
        for (int i = 0; i < payload.Length; i++)
        {
            byte b = payload[i];
            sb.Append(b is >= 0x20 and <= 0x7E ? (char)b : ' ');
        }

        var text = sb.ToString();
        if (BiTemporalMemoryGraph.ContainsAbsoluteOrVaultPath(text))
            return "vault/ 或绝对路径";
        if (MemorySanitizer.ReferencesExcludedArtifact(text))
            return "凭据或校准敏感文件名";
        return null;
    }
}

/// <summary>
/// Unified opt-in coordinator exposing all four Project AETHER T-23 ecosystem levers with independent
/// per-lever toggles (all disabled by default) and strict zero-<c>vault/</c> isolation.
/// </summary>
internal sealed class EcosystemLeversController
{
    private readonly object _gate = new();
    private EcosystemLeversConfig _config;
    private readonly DesktopLayerModeController _desktopLayer;

    public EcosystemLeversController(
        EcosystemLeversConfig? initialConfig = null,
        IDesktopLayerProbe? desktopLayerProbe = null)
    {
        _config = initialConfig ?? EcosystemLeversConfig.Default;
        _desktopLayer = new DesktopLayerModeController(desktopLayerProbe, _config.WorkerWWallpaperEnabled);
    }

    public EcosystemLeversConfig Config
    {
        get { lock (_gate) return _config; }
    }

    public DesktopLayerModeController DesktopLayer => _desktopLayer;

    public void SetWorkerWWallpaperEnabled(bool enabled)
    {
        lock (_gate)
        {
            _config = _config with { WorkerWWallpaperEnabled = enabled };
            _desktopLayer.WallpaperLeverEnabled = enabled;
        }
    }

    public void SetSpout2ShareEnabled(bool enabled)
    {
        lock (_gate) _config = _config with { Spout2ShareEnabled = enabled };
    }

    public void SetVTubeStudioBridgeEnabled(bool enabled)
    {
        lock (_gate) _config = _config with { VTubeStudioBridgeEnabled = enabled };
    }

    public void SetWasmPluginSandboxEnabled(bool enabled)
    {
        lock (_gate) _config = _config with { WasmPluginSandboxEnabled = enabled };
    }

    public Spout2ShareDecision EvaluateSpout2(Spout2ShareContext context, Spout2ShareOptions? overrides = null)
    {
        var enabled = Config.Spout2ShareEnabled;
        var opt = (overrides ?? Spout2ShareOptions.Default) with { Enabled = enabled };
        return Spout2SharePolicy.Evaluate(opt, context);
    }

    public VTubeStudioApiBridge CreateVTubeStudioBridge(
        string endpointUrl = VTubeStudioApiBridge.DefaultEndpointUrl,
        bool requireDefaultPort8001 = true,
        int timeoutMs = 3000) =>
        new(new VTubeStudioBridgeOptions(
            Enabled: Config.VTubeStudioBridgeEnabled,
            EndpointUrl: endpointUrl,
            RequireDefaultPort8001: requireDefaultPort8001,
            TimeoutMs: timeoutMs));

    public WasmPluginSandboxPolicy CreateWasmSandboxPolicy(WasmSandboxPolicyOptions? overrides = null)
    {
        var enabled = Config.WasmPluginSandboxEnabled;
        var opt = (overrides ?? WasmSandboxPolicyOptions.Default) with { Enabled = enabled };
        return new WasmPluginSandboxPolicy(opt);
    }
}
