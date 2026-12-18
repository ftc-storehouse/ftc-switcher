using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Companion;

internal enum SensitiveWindowCategory
{
    None = 0,
    PasswordManager = 1,
    PaymentOrBanking = 2,
    PrivacyBrowsing = 3,
    ElevationOrCredential = 4,
    CustomSensitive = 5
}

internal readonly record struct SensitiveWindowMatch(
    bool IsSensitive,
    SensitiveWindowCategory Category,
    string? MatchedRule)
{
    public static SensitiveWindowMatch Safe => new(false, SensitiveWindowCategory.None, null);
}

internal enum WindowWatchState
{
    Disabled = 0,
    Active = 1,
    PausedForegroundChanged = 2,
    PausedSensitiveWindow = 3,
    PausedMeetingMode = 4,
    PausedWindowMinimized = 5,
    PausedCaptureUnavailable = 6,
    StoppedTargetLost = 7
}

internal enum WindowWatchBlockReason
{
    None = 0,
    Disabled = 1,
    Disposed = 2,
    MissingUserConsent = 3,
    InvalidWindow = 4,
    WindowDestroyed = 5,
    WindowMinimized = 6,
    ProcessNotWhitelisted = 7,
    ProcessNameMismatch = 8,
    SensitiveWindow = 9,
    ForegroundChanged = 10,
    MeetingModeActive = 11,
    CaptureBackendRejected = 12,
    CaptureFailed = 13,
    SampleTimeout = 14
}

internal readonly record struct WatchWindowInfo(
    IntPtr Hwnd,
    string ProcessName,
    string WindowTitle,
    bool IsAlive = true,
    bool IsMinimized = false,
    bool IsProtectedOrElevated = false,
    int ProcessId = 0);

/// <summary>
/// Non-sensitive identity of the single explicitly whitelisted window.
/// Raw window titles are intentionally omitted to avoid retaining transient sensitive text.
/// </summary>
internal readonly record struct BoundWatchWindow(
    IntPtr Hwnd,
    string NormalizedProcessName,
    int ProcessId,
    DateTime BoundUtc);

/// <summary>
/// Coarse-grained ambient light tint derived solely from an authorized single-window frame.
/// Never retains raw pixels, screenshots, thumbnails, window titles, or OCR text.
/// </summary>
internal readonly record struct AmbientLightEstimate(
    byte R,
    byte G,
    byte B,
    float Luminance01,
    float WarmCoolBias,
    int EstimatedKelvin,
    bool IsFallback,
    string? FallbackReason,
    DateTime ObservedUtc)
{
    public static AmbientLightEstimate SafeFallback { get; } = new(
        R: 232,
        G: 236,
        B: 244,
        Luminance01: 0.92f,
        WarmCoolBias: -0.05f,
        EstimatedKelvin: 6500,
        IsFallback: true,
        FallbackReason: "未授权或已暂停，使用固定安全光",
        ObservedUtc: DateTime.UnixEpoch);

    public static AmbientLightEstimate CreateFallback(string reason, DateTime observedUtc) =>
        SafeFallback with { FallbackReason = reason, ObservedUtc = observedUtc };
}

internal readonly record struct WindowWatchBindResult(
    bool Succeeded,
    WindowWatchState State,
    WindowWatchBlockReason BlockReason,
    SensitiveWindowCategory SensitiveCategory,
    BoundWatchWindow? BoundWindow,
    string? Message);

internal readonly record struct WindowWatchSampleResult(
    WindowWatchState State,
    WindowWatchBlockReason BlockReason,
    SensitiveWindowCategory SensitiveCategory,
    bool SampledFreshFrame,
    AmbientLightEstimate AmbientLight,
    string? Message);

internal interface IWindowWatchProbe
{
    IntPtr GetForegroundWindow();
    bool TryInspectWindow(IntPtr hwnd, out WatchWindowInfo info);
}

internal delegate MobileScreenStreamService.IDesktopFrameCapturer? WatchCapturerFactory(
    IntPtr hwnd,
    out string failureReason);

/// <summary>
/// Default Win32 probe using <c>user32.dll</c> only (never loads GPU DLLs).
/// Fails closed if process inspection is denied (e.g. elevated/UAC/system dialogs).
/// </summary>
internal sealed class Win32WindowWatchProbe : IWindowWatchProbe
{
    public static Win32WindowWatchProbe Instance { get; } = new();

    public IntPtr GetForegroundWindow() => NativeGetForegroundWindow();

    public bool TryInspectWindow(IntPtr hwnd, out WatchWindowInfo info)
    {
        if (hwnd == IntPtr.Zero || !NativeIsWindow(hwnd))
        {
            info = new WatchWindowInfo(hwnd, string.Empty, string.Empty, IsAlive: false);
            return false;
        }

        bool minimized = NativeIsIconic(hwnd);
        string title = ReadWindowTitle(hwnd);
        int pid = 0;
        string procName = string.Empty;
        bool protectedOrElevated = false;

        try
        {
            _ = NativeGetWindowThreadProcessId(hwnd, out uint rawPid);
            if (rawPid == 0)
            {
                protectedOrElevated = true;
            }
            else
            {
                pid = unchecked((int)rawPid);
                using var proc = Process.GetProcessById(pid);
                procName = proc.ProcessName ?? string.Empty;
            }
        }
        catch (ArgumentException)
        {
            info = new WatchWindowInfo(hwnd, string.Empty, string.Empty, IsAlive: false);
            return false;
        }
        catch
        {
            // Access denied on elevated/protected process: treat as protected so guard blocks capture.
            protectedOrElevated = true;
        }

        info = new WatchWindowInfo(hwnd, procName, title, IsAlive: true, IsMinimized: minimized, IsProtectedOrElevated: protectedOrElevated, ProcessId: pid);
        return true;
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        int len = NativeGetWindowTextLength(hwnd);
        if (len <= 0)
            return string.Empty;

        int cap = Math.Min(len + 1, 512);
        var sb = new StringBuilder(cap);
        int copied = NativeGetWindowText(hwnd, sb, cap);
        return copied > 0 ? sb.ToString(0, copied) : string.Empty;
    }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr NativeGetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "IsWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeIsWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "IsIconic")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeIsIconic(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint NativeGetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", CharSet = CharSet.Unicode)]
    private static extern int NativeGetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int NativeGetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
}

/// <summary>
/// Hard-block classifier for password managers, payment/banking flows, privacy/incognito browsing,
/// and UAC/credential/lock-screen windows (<c>06 P-09</c>).
/// </summary>
internal static class SensitiveWindowClassifier
{
    private static readonly string[] PasswordProcessTokens =
    [
        "1password", "bitwarden", "keepass", "keepassxc", "lastpass", "dashlane", "enpass",
        "nordpass", "roboform", "protonpass", "vaultwarden", "keeper", "authy", "yubico", "keychain"
    ];

    private static readonly string[] PasswordTitleTokens =
    [
        "1password", "bitwarden", "keepass", "keepassxc", "lastpass", "dashlane", "enpass",
        "proton pass", "password manager", "password vault", "密码管理器", "密码库", "密码保管"
    ];

    private static readonly string[] PaymentProcessTokens =
    [
        "alipay", "wechatpay", "unionpay", "paypal", "stripe"
    ];

    private static readonly string[] PaymentTitleTokens =
    [
        "alipay", "支付宝", "wechat pay", "wechatpay", "微信支付", "unionpay", "云闪付",
        "stripe", "paypal", "apple pay", "google pay",
        "网银", "网上银行", "手机银行", "个人银行", "企业银行", "online banking", "internet banking",
        "收银台", "支付", "付款", "checkout", "payment", "billing"
    ];

    private static readonly string[] PrivacyProcessTokens =
    [
        "tor", "torbrowser"
    ];

    private static readonly string[] PrivacyTitleTokens =
    [
        "inprivate", "incognito", "无痕", "隐私", "private browsing", "private window", "tor browser"
    ];

    private static readonly string[] ElevationProcessTokens =
    [
        "consent", "credentialuibroker", "credui", "lockapp", "logonui", "winlogon", "runas"
    ];

    private static readonly string[] ElevationTitleTokens =
    [
        "user account control", "用户帐户控制", "用户账户控制",
        "windows security", "windows 安全中心",
        "credential manager", "凭据管理器", "windows 凭据",
        "enter your credentials", "输入凭据"
    ];

    public static SensitiveWindowMatch Classify(
        string? processName,
        string? windowTitle,
        IReadOnlyCollection<string>? extraTokens = null)
    {
        string proc = AntiCheatVisibilityGuard.NormalizeProcessName(processName);
        string title = string.IsNullOrWhiteSpace(windowTitle) ? string.Empty : windowTitle.Trim();

        if (TryMatch(proc, ElevationProcessTokens, out var hit) || TryMatch(title, ElevationTitleTokens, out hit))
            return new SensitiveWindowMatch(true, SensitiveWindowCategory.ElevationOrCredential, hit);

        if (TryMatch(proc, PasswordProcessTokens, out hit) || TryMatch(title, PasswordTitleTokens, out hit))
            return new SensitiveWindowMatch(true, SensitiveWindowCategory.PasswordManager, hit);

        if (TryMatch(proc, PaymentProcessTokens, out hit) || TryMatch(title, PaymentTitleTokens, out hit))
            return new SensitiveWindowMatch(true, SensitiveWindowCategory.PaymentOrBanking, hit);

        if (TryMatch(proc, PrivacyProcessTokens, out hit) || TryMatch(title, PrivacyTitleTokens, out hit))
            return new SensitiveWindowMatch(true, SensitiveWindowCategory.PrivacyBrowsing, hit);

        if (extraTokens is not null && extraTokens.Count > 0)
        {
            foreach (string token in extraTokens)
            {
                if (string.IsNullOrWhiteSpace(token)) continue;
                string t = token.Trim();
                if ((proc.Length > 0 && proc.Contains(t, StringComparison.OrdinalIgnoreCase))
                    || (title.Length > 0 && title.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    return new SensitiveWindowMatch(true, SensitiveWindowCategory.CustomSensitive, t);
                }
            }
        }

        return SensitiveWindowMatch.Safe;
    }

    private static bool TryMatch(string text, string[] tokens, out string matched)
    {
        if (text.Length > 0)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (text.Contains(tokens[i], StringComparison.OrdinalIgnoreCase))
                {
                    matched = tokens[i];
                    return true;
                }
            }
        }
        matched = string.Empty;
        return false;
    }
}

/// <summary>
/// Stateless coarse-grained ambient light tint estimator from BGRA pixels (<c>00 §5.2</c>).
/// Outputs only mean RGB, luminance, warm/cool bias, and approximate Kelvin temperature.
/// </summary>
internal static class AmbientLightEstimator
{
    public static AmbientLightEstimate EstimateFromBgra(
        ReadOnlySpan<byte> bgra,
        int width,
        int height,
        DateTime? observedUtc = null)
    {
        DateTime ts = observedUtc ?? DateTime.UtcNow;
        if (width <= 0 || height <= 0)
            return AmbientLightEstimate.CreateFallback("无效的采样尺寸，回退固定安全光", ts);

        long expectedBytes = (long)width * height * 4L;
        if (expectedBytes <= 0 || bgra.Length < expectedBytes)
            return AmbientLightEstimate.CreateFallback("BGRA 帧缓冲不足，回退固定安全光", ts);

        int pixelCount = width * height;
        ulong sumB = 0;
        ulong sumG = 0;
        ulong sumR = 0;

        for (int i = 0, offset = 0; i < pixelCount; i++, offset += 4)
        {
            sumB += bgra[offset];
            sumG += bgra[offset + 1];
            sumR += bgra[offset + 2];
        }

        double avgR = (double)sumR / pixelCount;
        double avgG = (double)sumG / pixelCount;
        double avgB = (double)sumB / pixelCount;

        byte r = (byte)Math.Clamp((int)Math.Round(avgR, MidpointRounding.AwayFromZero), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(avgG, MidpointRounding.AwayFromZero), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(avgB, MidpointRounding.AwayFromZero), 0, 255);

        float luminance = Math.Clamp((float)((0.2126 * avgR + 0.7152 * avgG + 0.0722 * avgB) / 255.0), 0f, 1f);
        float warmCool = Math.Clamp((float)((avgR - avgB) / 255.0), -1f, 1f);
        int kelvin = Math.Clamp((int)Math.Round(6500.0 - warmCool * 3000.0, MidpointRounding.AwayFromZero), 3000, 10000);

        return new AmbientLightEstimate(
            R: r,
            G: g,
            B: b,
            Luminance01: luminance,
            WarmCoolBias: warmCool,
            EstimatedKelvin: kelvin,
            IsFallback: false,
            FallbackReason: null,
            ObservedUtc: ts);
    }
}

/// <summary>
/// Single-window companion watch guard (<c>06 P-09</c>, <c>00 §3.1/§5.2</c>).
/// Default OFF. Captures ONLY a single explicitly user-bound whitelisted window via
/// <see cref="WgcWindowCapturer"/> (preserving the OS yellow capture border), auto-pauses
/// whenever foreground switches away or a sensitive window is detected, stops immediately if
/// the target window is destroyed, zeroes transient BGRA buffers immediately after every sample
/// (and on revoke, source switch, meeting mode, or dispose), and falls back to fixed safe light
/// whenever unauthorized, paused, or timed out.
/// </summary>
internal sealed class CompanionWindowWatchGuard : IDisposable
{
    public const int DefaultSampleWidth = 16;
    public const int DefaultSampleHeight = 16;
    public static readonly TimeSpan DefaultSampleTimeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly IWindowWatchProbe _probe;
    private readonly WatchCapturerFactory _capturerFactory;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _sampleTimeout;
    private readonly int _sampleWidth;
    private readonly int _sampleHeight;
    private readonly HashSet<string>? _allowedProcessNames;
    private readonly HashSet<string> _extraSensitiveTokens;
    private readonly byte[] _transientScratchBgra;

    private MobileScreenStreamService.IDesktopFrameCapturer? _capturer;
    private BoundWatchWindow? _boundWindow;
    private WindowWatchState _state = WindowWatchState.Disabled;
    private WindowWatchBlockReason _lastBlockReason = WindowWatchBlockReason.Disabled;
    private SensitiveWindowCategory _lastSensitiveCategory = SensitiveWindowCategory.None;
    private AmbientLightEstimate? _cachedLight;
    private DateTime? _lastFreshSampleUtc;
    private bool _isMeetingMode;
    private bool _disposed;
    private long _bufferZeroCount;
    private long _captureInvocationCount;

    public CompanionWindowWatchGuard(
        IWindowWatchProbe? probe = null,
        WatchCapturerFactory? capturerFactory = null,
        Func<DateTime>? utcNow = null,
        TimeSpan? sampleTimeout = null,
        int sampleWidth = DefaultSampleWidth,
        int sampleHeight = DefaultSampleHeight,
        IEnumerable<string>? allowedProcessNames = null,
        IEnumerable<string>? extraSensitiveTokens = null)
    {
        if (sampleWidth <= 0 || sampleWidth > 128)
            throw new ArgumentOutOfRangeException(nameof(sampleWidth), "采样宽度必须在 1..128 之间。");
        if (sampleHeight <= 0 || sampleHeight > 128)
            throw new ArgumentOutOfRangeException(nameof(sampleHeight), "采样高度必须在 1..128 之间。");

        _probe = probe ?? Win32WindowWatchProbe.Instance;
        _capturerFactory = capturerFactory ?? DefaultCreateWgcCapturer;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _sampleTimeout = sampleTimeout.HasValue && sampleTimeout.Value > TimeSpan.Zero
            ? sampleTimeout.Value
            : DefaultSampleTimeout;
        _sampleWidth = sampleWidth;
        _sampleHeight = sampleHeight;
        _transientScratchBgra = new byte[_sampleWidth * _sampleHeight * 4];

        if (allowedProcessNames is not null)
        {
            _allowedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in allowedProcessNames)
            {
                string norm = AntiCheatVisibilityGuard.NormalizeProcessName(raw);
                if (norm.Length > 0)
                    _allowedProcessNames.Add(norm);
            }
        }

        _extraSensitiveTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (extraSensitiveTokens is not null)
        {
            foreach (string raw in extraSensitiveTokens)
            {
                if (!string.IsNullOrWhiteSpace(raw))
                    _extraSensitiveTokens.Add(raw.Trim());
            }
        }
    }

    public bool IsEnabled
    {
        get { lock (_gate) return !_disposed && _boundWindow.HasValue && _state != WindowWatchState.Disabled; }
    }

    public bool IsAuthorized
    {
        get { lock (_gate) return !_disposed && _boundWindow.HasValue; }
    }

    public bool IsCapturing
    {
        get { lock (_gate) return !_disposed && _state == WindowWatchState.Active && _capturer is not null; }
    }

    public bool HasCachedAmbientLight
    {
        get { lock (_gate) return _cachedLight.HasValue; }
    }

    public bool IsMeetingMode
    {
        get { lock (_gate) return _isMeetingMode; }
    }

    public WindowWatchState State
    {
        get { lock (_gate) return _state; }
    }

    public WindowWatchBlockReason LastBlockReason
    {
        get { lock (_gate) return _lastBlockReason; }
    }

    public SensitiveWindowCategory LastSensitiveCategory
    {
        get { lock (_gate) return _lastSensitiveCategory; }
    }

    public BoundWatchWindow? BoundWindow
    {
        get { lock (_gate) return _boundWindow; }
    }

    public long BufferZeroCount
    {
        get { lock (_gate) return _bufferZeroCount; }
    }

    public long CaptureInvocationCount
    {
        get { lock (_gate) return _captureInvocationCount; }
    }

    internal bool IsTransientScratchZeroed()
    {
        lock (_gate)
        {
            for (int i = 0; i < _transientScratchBgra.Length; i++)
            {
                if (_transientScratchBgra[i] != 0)
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Explicitly binds a single whitelisted window after validating user consent, meeting mode,
    /// liveness, process name, optional process allowlist, and hard-blocked sensitive window rules.
    /// Switching away from an already bound source always stops capture and zeroes cache first.
    /// </summary>
    public WindowWatchBindResult BindWindow(
        IntPtr hwnd,
        string? expectedProcessName = null,
        bool explicitUserConsent = true)
    {
        MobileScreenStreamService.IDesktopFrameCapturer? toDispose = null;
        try
        {
            lock (_gate)
            {
                if (_disposed)
                    return RejectBind(WindowWatchBlockReason.Disposed, SensitiveWindowCategory.None, "守卫已释放。");

                if (!explicitUserConsent)
                    return RejectBind(WindowWatchBlockReason.MissingUserConsent, SensitiveWindowCategory.None, "单窗陪看默认关闭，必须经用户显式授权。");

                if (_isMeetingMode)
                    return RejectBind(WindowWatchBlockReason.MeetingModeActive, SensitiveWindowCategory.None, "会议/演示模式开启期间禁止绑定单窗陪看。");

                if (hwnd == IntPtr.Zero)
                    return RejectBind(WindowWatchBlockReason.InvalidWindow, SensitiveWindowCategory.None, "目标窗口句柄无效。");

                if (!_probe.TryInspectWindow(hwnd, out var info) || !info.IsAlive)
                    return RejectBind(WindowWatchBlockReason.WindowDestroyed, SensitiveWindowCategory.None, "目标窗口不存在或已关闭。");

                if (info.IsProtectedOrElevated)
                {
                    PauseAndClearCacheLocked(WindowWatchState.PausedSensitiveWindow, WindowWatchBlockReason.SensitiveWindow,
                        SensitiveWindowCategory.ElevationOrCredential, ref toDispose);
                    return RejectBind(WindowWatchBlockReason.SensitiveWindow, SensitiveWindowCategory.ElevationOrCredential,
                        "拒绝绑定受保护或高权限/凭据窗口。");
                }

                var sensitive = SensitiveWindowClassifier.Classify(info.ProcessName, info.WindowTitle, _extraSensitiveTokens);
                if (sensitive.IsSensitive)
                {
                    PauseAndClearCacheLocked(WindowWatchState.PausedSensitiveWindow, WindowWatchBlockReason.SensitiveWindow,
                        sensitive.Category, ref toDispose);
                    return RejectBind(WindowWatchBlockReason.SensitiveWindow, sensitive.Category,
                        $"拒绝绑定敏感窗口（类别：{sensitive.Category}）。");
                }

                string normActual = AntiCheatVisibilityGuard.NormalizeProcessName(info.ProcessName);
                if (normActual.Length == 0)
                    return RejectBind(WindowWatchBlockReason.ProcessNameMismatch, SensitiveWindowCategory.None, "无法核验目标窗口进程名，已拒绝绑定。");

                if (!string.IsNullOrWhiteSpace(expectedProcessName))
                {
                    string normExpected = AntiCheatVisibilityGuard.NormalizeProcessName(expectedProcessName);
                    if (!string.Equals(normActual, normExpected, StringComparison.OrdinalIgnoreCase))
                    {
                        return RejectBind(WindowWatchBlockReason.ProcessNameMismatch, SensitiveWindowCategory.None,
                            $"目标窗口进程名校验失败（期望 {normExpected}，实际 {normActual}）。");
                    }
                }

                if (_allowedProcessNames is not null && !_allowedProcessNames.Contains(normActual))
                {
                    return RejectBind(WindowWatchBlockReason.ProcessNotWhitelisted, SensitiveWindowCategory.None,
                        $"进程 {normActual} 不在单窗陪看白名单内。");
                }

                // Source switch: always stop existing capturer and zero buffers/cache first.
                StopCapturerAndZeroCacheLocked(ref toDispose);

                DateTime now = _utcNow();
                _boundWindow = new BoundWatchWindow(hwnd, normActual, info.ProcessId, now);
                _lastSensitiveCategory = SensitiveWindowCategory.None;

                if (info.IsMinimized)
                {
                    _state = WindowWatchState.PausedWindowMinimized;
                    _lastBlockReason = WindowWatchBlockReason.WindowMinimized;
                    return new WindowWatchBindResult(true, _state, _lastBlockReason, SensitiveWindowCategory.None, _boundWindow,
                        "已绑定白名单窗口，但窗口当前最小化，已暂停采样。");
                }

                IntPtr fg = _probe.GetForegroundWindow();
                if (fg != hwnd)
                {
                    _state = WindowWatchState.PausedForegroundChanged;
                    _lastBlockReason = WindowWatchBlockReason.ForegroundChanged;
                    return new WindowWatchBindResult(true, _state, _lastBlockReason, SensitiveWindowCategory.None, _boundWindow,
                        "已绑定白名单窗口，待切换回该窗口后自动开始采样。");
                }

                var (started, blockReason, startMsg) = TryEnsureCapturerLocked(hwnd);
                if (!started)
                {
                    _state = WindowWatchState.PausedCaptureUnavailable;
                    _lastBlockReason = blockReason;
                    return new WindowWatchBindResult(true, _state, blockReason, SensitiveWindowCategory.None, _boundWindow, startMsg);
                }

                _state = WindowWatchState.Active;
                _lastBlockReason = WindowWatchBlockReason.None;
                return new WindowWatchBindResult(true, _state, WindowWatchBlockReason.None, SensitiveWindowCategory.None, _boundWindow,
                    "已绑定单窗白名单并启用 WGC 采集（保留系统隐私边框）。");
            }
        }
        finally
        {
            SafeDispose(toDispose);
        }
    }

    public void SetMeetingMode(bool active)
    {
        MobileScreenStreamService.IDesktopFrameCapturer? toDispose = null;
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                _isMeetingMode = active;
                if (active)
                {
                    StopCapturerAndZeroCacheLocked(ref toDispose);
                    if (_boundWindow.HasValue)
                    {
                        _state = WindowWatchState.PausedMeetingMode;
                        _lastBlockReason = WindowWatchBlockReason.MeetingModeActive;
                    }
                    else
                    {
                        _state = WindowWatchState.Disabled;
                        _lastBlockReason = WindowWatchBlockReason.Disabled;
                    }
                }
                else if (_boundWindow.HasValue && _state == WindowWatchState.PausedMeetingMode)
                {
                    _state = WindowWatchState.PausedForegroundChanged;
                    _lastBlockReason = WindowWatchBlockReason.ForegroundChanged;
                }
            }
        }
        finally
        {
            SafeDispose(toDispose);
        }
    }

    public void RevokeAuthorization()
    {
        MobileScreenStreamService.IDesktopFrameCapturer? toDispose = null;
        try
        {
            lock (_gate)
            {
                StopCapturerAndZeroCacheLocked(ref toDispose);
                _boundWindow = null;
                _state = WindowWatchState.Disabled;
                _lastBlockReason = WindowWatchBlockReason.Disabled;
                _lastSensitiveCategory = SensitiveWindowCategory.None;
            }
        }
        finally
        {
            SafeDispose(toDispose);
        }
    }

    /// <summary>
    /// Returns the most recent coarse ambient light if active and unexpired; otherwise fixed safe light.
    /// </summary>
    public AmbientLightEstimate GetCurrentAmbientLight(DateTime? nowUtc = null)
    {
        DateTime now = nowUtc ?? _utcNow();
        lock (_gate)
        {
            if (_disposed || !_boundWindow.HasValue || _isMeetingMode || _state != WindowWatchState.Active)
                return AmbientLightEstimate.CreateFallback("未授权或已暂停，使用固定安全光", now);

            if (!_cachedLight.HasValue || !_lastFreshSampleUtc.HasValue || now - _lastFreshSampleUtc.Value > _sampleTimeout)
            {
                _cachedLight = null;
                _lastFreshSampleUtc = null;
                return AmbientLightEstimate.CreateFallback("环境光采样超时，回退固定安全光", now);
            }

            return _cachedLight.Value;
        }
    }

    /// <summary>
    /// Checks all privacy/focus/liveness invariants and, if permitted, captures one downscaled frame
    /// from the bound WGC window, extracts coarse ambient light, and immediately zeroes the scratch buffer.
    /// Never falls back to capturing another window, monitor, or full desktop.
    /// </summary>
    public WindowWatchSampleResult SampleAmbientLight(DateTime? nowUtc = null)
    {
        DateTime now = nowUtc ?? _utcNow();
        MobileScreenStreamService.IDesktopFrameCapturer? toDispose = null;

        try
        {
            lock (_gate)
            {
                if (_disposed)
                    return FallbackResult(WindowWatchState.Disabled, WindowWatchBlockReason.Disposed, SensitiveWindowCategory.None,
                        "守卫已释放，使用固定安全光。", now);

                if (_isMeetingMode)
                {
                    StopCapturerAndZeroCacheLocked(ref toDispose);
                    var st = _boundWindow.HasValue ? WindowWatchState.PausedMeetingMode : WindowWatchState.Disabled;
                    _state = st;
                    _lastBlockReason = WindowWatchBlockReason.MeetingModeActive;
                    return FallbackResult(st, WindowWatchBlockReason.MeetingModeActive, SensitiveWindowCategory.None,
                        "会议/演示模式已暂停单窗陪看，使用固定安全光。", now);
                }

                if (_boundWindow is not BoundWatchWindow bound)
                {
                    _state = WindowWatchState.Disabled;
                    _lastBlockReason = WindowWatchBlockReason.Disabled;
                    return FallbackResult(WindowWatchState.Disabled, WindowWatchBlockReason.Disabled, SensitiveWindowCategory.None,
                        "单窗陪看未开启，使用固定安全光。", now);
                }

                // 1. Target liveness & identity verification (prevents HWND reuse hijacking)
                if (!_probe.TryInspectWindow(bound.Hwnd, out var info) || !info.IsAlive)
                {
                    StopCapturerAndZeroCacheLocked(ref toDispose);
                    _boundWindow = null;
                    _state = WindowWatchState.StoppedTargetLost;
                    _lastBlockReason = WindowWatchBlockReason.WindowDestroyed;
                    _lastSensitiveCategory = SensitiveWindowCategory.None;
                    return FallbackResult(WindowWatchState.StoppedTargetLost, WindowWatchBlockReason.WindowDestroyed,
                        SensitiveWindowCategory.None, "目标窗口已销毁或失联，已停止采集并回退固定安全光。", now);
                }

                string normActual = AntiCheatVisibilityGuard.NormalizeProcessName(info.ProcessName);
                bool pidMismatch = bound.ProcessId != 0 && info.ProcessId != 0 && bound.ProcessId != info.ProcessId;
                if (info.IsProtectedOrElevated
                    || normActual.Length == 0
                    || !string.Equals(normActual, bound.NormalizedProcessName, StringComparison.OrdinalIgnoreCase)
                    || pidMismatch)
                {
                    StopCapturerAndZeroCacheLocked(ref toDispose);
                    _boundWindow = null;
                    _state = WindowWatchState.StoppedTargetLost;
                    _lastBlockReason = WindowWatchBlockReason.ProcessNameMismatch;
                    _lastSensitiveCategory = info.IsProtectedOrElevated
                        ? SensitiveWindowCategory.ElevationOrCredential
                        : SensitiveWindowCategory.None;
                    return FallbackResult(WindowWatchState.StoppedTargetLost, WindowWatchBlockReason.ProcessNameMismatch,
                        _lastSensitiveCategory, "目标窗口进程身份变化或受保护，已停止采集并回退固定安全光。", now);
                }

                // 2. Dynamic sensitive-window re-check (e.g. browser tab navigated to payment/incognito)
                var sensitive = SensitiveWindowClassifier.Classify(info.ProcessName, info.WindowTitle, _extraSensitiveTokens);
                if (sensitive.IsSensitive)
                {
                    PauseAndClearCacheLocked(WindowWatchState.PausedSensitiveWindow, WindowWatchBlockReason.SensitiveWindow,
                        sensitive.Category, ref toDispose);
                    return FallbackResult(WindowWatchState.PausedSensitiveWindow, WindowWatchBlockReason.SensitiveWindow,
                        sensitive.Category, $"检测到敏感窗口内容（{sensitive.Category}），已暂停采集并回退固定安全光。", now);
                }

                // 3. Minimized check
                if (info.IsMinimized)
                {
                    PauseAndClearCacheLocked(WindowWatchState.PausedWindowMinimized, WindowWatchBlockReason.WindowMinimized,
                        SensitiveWindowCategory.None, ref toDispose);
                    return FallbackResult(WindowWatchState.PausedWindowMinimized, WindowWatchBlockReason.WindowMinimized,
                        SensitiveWindowCategory.None, "目标窗口已最小化，已暂停采集并回退固定安全光。", now);
                }

                // 4. Foreground auto-pause (never switch to another window/monitor)
                IntPtr fg = _probe.GetForegroundWindow();
                if (fg != bound.Hwnd)
                {
                    PauseAndClearCacheLocked(WindowWatchState.PausedForegroundChanged, WindowWatchBlockReason.ForegroundChanged,
                        SensitiveWindowCategory.None, ref toDispose);
                    return FallbackResult(WindowWatchState.PausedForegroundChanged, WindowWatchBlockReason.ForegroundChanged,
                        SensitiveWindowCategory.None, "已切换至其他窗口，单窗陪看自动暂停并回退固定安全光。", now);
                }

                // 5. Ensure WGC single-window capturer is open
                var (ready, blockReason, startMsg) = TryEnsureCapturerLocked(bound.Hwnd);
                if (!ready || _capturer is null)
                {
                    PauseAndClearCacheLocked(WindowWatchState.PausedCaptureUnavailable, blockReason,
                        SensitiveWindowCategory.None, ref toDispose);
                    return FallbackResult(WindowWatchState.PausedCaptureUnavailable, blockReason,
                        SensitiveWindowCategory.None, startMsg ?? "WGC 不可用，回退固定安全光。", now);
                }

                // 6. Capture into transient scratch buffer and ALWAYS zero memory in finally
                bool ok;
                bool changed;
                AmbientLightEstimate? freshEstimate = null;
                try
                {
                    _captureInvocationCount++;
                    ok = _capturer.CaptureBgraFrame(_transientScratchBgra, _sampleWidth, _sampleHeight, out changed);
                    if (ok && changed)
                    {
                        freshEstimate = AmbientLightEstimator.EstimateFromBgra(_transientScratchBgra, _sampleWidth, _sampleHeight, now);
                    }
                }
                catch
                {
                    ok = false;
                    changed = false;
                }
                finally
                {
                    ZeroTransientScratchLocked();
                }

                if (!ok)
                {
                    StopCapturerAndZeroCacheLocked(ref toDispose);
                    _state = WindowWatchState.PausedCaptureUnavailable;
                    _lastBlockReason = WindowWatchBlockReason.CaptureFailed;
                    return FallbackResult(WindowWatchState.PausedCaptureUnavailable, WindowWatchBlockReason.CaptureFailed,
                        SensitiveWindowCategory.None, "单窗采样失败，已停采并回退固定安全光。", now);
                }

                _state = WindowWatchState.Active;
                _lastBlockReason = WindowWatchBlockReason.None;
                _lastSensitiveCategory = SensitiveWindowCategory.None;

                if (changed && freshEstimate.HasValue && !freshEstimate.Value.IsFallback)
                {
                    _cachedLight = freshEstimate.Value;
                    _lastFreshSampleUtc = now;
                    return new WindowWatchSampleResult(WindowWatchState.Active, WindowWatchBlockReason.None,
                        SensitiveWindowCategory.None, SampledFreshFrame: true, freshEstimate.Value, null);
                }

                // Static frame (changed == false): reuse cached tint only while within SampleTimeout
                if (_cachedLight.HasValue && _lastFreshSampleUtc.HasValue && now - _lastFreshSampleUtc.Value <= _sampleTimeout)
                {
                    return new WindowWatchSampleResult(WindowWatchState.Active, WindowWatchBlockReason.None,
                        SensitiveWindowCategory.None, SampledFreshFrame: false, _cachedLight.Value, null);
                }

                _cachedLight = null;
                _lastFreshSampleUtc = null;
                return FallbackResult(WindowWatchState.Active, WindowWatchBlockReason.SampleTimeout,
                    SensitiveWindowCategory.None, "采样超时未获新帧，回退固定安全光。", now);
            }
        }
        finally
        {
            SafeDispose(toDispose);
        }
    }

    public void Dispose()
    {
        MobileScreenStreamService.IDesktopFrameCapturer? toDispose = null;
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                StopCapturerAndZeroCacheLocked(ref toDispose);
                _boundWindow = null;
                _state = WindowWatchState.Disabled;
                _lastBlockReason = WindowWatchBlockReason.Disposed;
                _lastSensitiveCategory = SensitiveWindowCategory.None;
            }
        }
        finally
        {
            SafeDispose(toDispose);
        }
    }

    private (bool Ready, WindowWatchBlockReason Reason, string? Message) TryEnsureCapturerLocked(IntPtr hwnd)
    {
        if (_capturer is not null)
            return (true, WindowWatchBlockReason.None, null);

        MobileScreenStreamService.IDesktopFrameCapturer? created;
        string failureReason;
        try
        {
            created = _capturerFactory(hwnd, out failureReason);
        }
        catch (Exception ex)
        {
            return (false, WindowWatchBlockReason.CaptureFailed, $"创建 WGC 采集器异常：{ex.Message}");
        }

        if (created is null)
            return (false, WindowWatchBlockReason.CaptureFailed, string.IsNullOrWhiteSpace(failureReason) ? "无法创建 WGC 单窗采集器。" : failureReason);

        // Defense in depth: never accept a full-desktop / multi-monitor duplication backend.
        string backend = created.BackendName ?? string.Empty;
        if (backend.Contains("Desktop Duplication", StringComparison.OrdinalIgnoreCase)
            || backend.Contains("Full Screen", StringComparison.OrdinalIgnoreCase)
            || backend.Contains("Monitor", StringComparison.OrdinalIgnoreCase))
        {
            SafeDispose(created);
            return (false, WindowWatchBlockReason.CaptureBackendRejected, $"拒绝非单窗采集后端：{backend}");
        }

        _capturer = created;
        return (true, WindowWatchBlockReason.None, null);
    }

    private void PauseAndClearCacheLocked(
        WindowWatchState state,
        WindowWatchBlockReason reason,
        SensitiveWindowCategory category,
        ref MobileScreenStreamService.IDesktopFrameCapturer? toDispose)
    {
        StopCapturerAndZeroCacheLocked(ref toDispose);
        if (_boundWindow.HasValue)
            _state = state;
        _lastBlockReason = reason;
        _lastSensitiveCategory = category;
    }

    private void StopCapturerAndZeroCacheLocked(ref MobileScreenStreamService.IDesktopFrameCapturer? toDispose)
    {
        if (_capturer is not null)
        {
            if (toDispose is not null)
                SafeDispose(toDispose);
            toDispose = _capturer;
            _capturer = null;
        }
        _cachedLight = null;
        _lastFreshSampleUtc = null;
        ZeroTransientScratchLocked();
    }

    private void ZeroTransientScratchLocked()
    {
        CryptographicOperations.ZeroMemory(_transientScratchBgra);
        _bufferZeroCount++;
    }

    private WindowWatchBindResult RejectBind(WindowWatchBlockReason reason, SensitiveWindowCategory category, string message)
    {
        _lastBlockReason = reason;
        _lastSensitiveCategory = category;
        return new WindowWatchBindResult(false, _state, reason, category, _boundWindow, message);
    }

    private static WindowWatchSampleResult FallbackResult(
        WindowWatchState state,
        WindowWatchBlockReason reason,
        SensitiveWindowCategory category,
        string message,
        DateTime nowUtc) =>
        new(state, reason, category, SampledFreshFrame: false, AmbientLightEstimate.CreateFallback(message, nowUtc), message);

    private static MobileScreenStreamService.IDesktopFrameCapturer? DefaultCreateWgcCapturer(IntPtr hwnd, out string failureReason) =>
        WgcWindowCapturer.TryCreate(hwnd, out failureReason);

    private static void SafeDispose(IDisposable? disposable)
    {
        if (disposable is null) return;
        try { disposable.Dispose(); } catch { }
    }
}
