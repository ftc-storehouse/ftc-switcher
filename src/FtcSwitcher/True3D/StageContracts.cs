using System.Drawing;

namespace FtcSwitcher.True3D;

internal enum StageBackendKind
{
    Static = 0,
    LegacyD3D11 = 1,
    NativeEffekseer = 2,
    WebView2 = 3,
    Godot4 = 4,
    Rive = 5,
    RustWgpu = 6,
    Lam3Dgs = 7
}

internal enum StageQualityTier
{
    Static = 0,
    PowerSaver = 1,
    Balanced = 2,
    Quality = 3,
    Ultra = 4
}

internal enum StageRunState
{
    S0Active = 0,
    S1Idle = 1,
    S2Frozen = 2,
    S3Hibernated = 3
}

internal readonly record struct StageProtocolVersion(int Major, int Minor)
{
    public static StageProtocolVersion Current => new(1, 0);

    public bool IsCompatibleWith(StageProtocolVersion other) => Major == other.Major;
}

internal readonly record struct StageCapabilities(
    StageBackendKind Kind,
    StageProtocolVersion Version,
    bool SupportsVrm10,
    bool SupportsDepthVfx,
    bool SupportsLive2DSlot,
    bool SupportsPngTuber,
    bool SupportsRive = false,
    bool SupportsCompositionHosting = false,
    bool SupportsSteppedAnimation = false);

internal readonly record struct StageControlCommand(
    string RequestId,
    string PlayInstanceId,
    string WorkVersion,
    string MotionId,
    long StartTimeUs,
    bool Cancel);

internal readonly record struct StageTelemetryReport(
    bool IsReady,
    bool FirstFramePresented,
    StageBackendKind ActiveBackend,
    StageQualityTier ActiveTier,
    StageRunState RunState,
    double CpuFrameMsP95,
    double GpuFrameMsP95,
    double PrivateWorkingSetMb,
    string? DowngradeReason,
    string? ErrorCategory,
    DateTime ObservedUtc);

internal interface IStageBackend : IDisposable
{
    StageCapabilities Capabilities { get; }
    bool IsReady { get; }
    Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000);
    void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost);
    void PushState(in Gpu3DStatePacket state);
    void RequestHideImmediate();
    void SetRunState(StageRunState state);
}

/// <summary>
/// Thin adapter over the isolated <see cref="Gpu3DClientBridge"/> child host (Group A fallback).
/// Never references <see cref="D3D11Native"/> directly so the main process stays strictly free of GPU DLLs.
/// </summary>
internal sealed class LegacyD3D11StageBackend : IStageBackend
{
    private readonly object _sync = new();
    private Gpu3DClientBridge? _bridge;
    private Rectangle _lastBounds = new(0, 0, 224, 224);
    private IntPtr _lastOwnerHwnd;
    private bool _lastTopMost = true;
    private StageRunState _runState = StageRunState.S0Active;
    private bool _disposed;

    public StageCapabilities Capabilities { get; } = new(
        Kind: StageBackendKind.LegacyD3D11,
        Version: StageProtocolVersion.Current,
        SupportsVrm10: false,
        SupportsDepthVfx: false,
        SupportsLive2DSlot: false,
        SupportsPngTuber: false,
        SupportsRive: false,
        SupportsCompositionHosting: false,
        SupportsSteppedAnimation: false);

    public bool IsReady
    {
        get
        {
            lock (_sync)
                return !_disposed && _bridge is { IsConnected: true };
        }
    }

    public StageRunState RunState
    {
        get
        {
            lock (_sync)
                return _runState;
        }
    }

    public async Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
    {
        Gpu3DClientBridge bridge;
        lock (_sync)
        {
            if (_disposed) return false;
            _lastBounds = initialBounds;
            _lastOwnerHwnd = ownerHwnd;
            _bridge?.Dispose();
            bridge = new Gpu3DClientBridge();
            _bridge = bridge;
        }

        bool ok = await bridge.StartAsync("live", initialBounds, ownerHwnd, timeoutMs).ConfigureAwait(false);
        if (!ok)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_bridge, bridge))
                    _bridge = null;
            }
            bridge.Dispose();
        }
        return ok;
    }

    public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost)
    {
        Gpu3DClientBridge? bridge;
        lock (_sync)
        {
            _lastBounds = bounds;
            _lastOwnerHwnd = ownerHwnd;
            _lastTopMost = topMost;
            bridge = _bridge;
        }
        bridge?.SendBounds(bounds, ownerHwnd, visible, topMost);
    }

    public void PushState(in Gpu3DStatePacket state)
    {
        Gpu3DClientBridge? bridge;
        lock (_sync)
        {
            if (_runState == StageRunState.S3Hibernated) return;
            bridge = _bridge;
        }
        bridge?.SendState(in state);
    }

    public void RequestHideImmediate()
    {
        Gpu3DClientBridge? bridge;
        Rectangle bounds;
        IntPtr owner;
        lock (_sync)
        {
            bridge = _bridge;
            bounds = _lastBounds;
            owner = _lastOwnerHwnd;
        }
        bridge?.SendBounds(bounds, owner, visible: false, topMost: false);
    }

    public void SetRunState(StageRunState state)
    {
        Gpu3DClientBridge? toDispose = null;
        bool shouldRestart = false;
        Rectangle bounds = default;
        IntPtr owner = IntPtr.Zero;

        lock (_sync)
        {
            if (_disposed) return;
            var prev = _runState;
            _runState = state;
            if (state == StageRunState.S3Hibernated)
            {
                // Release GPU child host completely on S3 hibernation
                toDispose = _bridge;
                _bridge = null;
            }
            else if (state == StageRunState.S2Frozen)
            {
                _bridge?.SendBounds(_lastBounds, _lastOwnerHwnd, visible: false, topMost: false);
            }
            else if (state == StageRunState.S0Active && prev == StageRunState.S3Hibernated && _bridge is null)
            {
                shouldRestart = true;
                bounds = _lastBounds;
                owner = _lastOwnerHwnd;
            }
            else if (state is StageRunState.S0Active or StageRunState.S1Idle && _bridge is not null)
            {
                _bridge.SendBounds(_lastBounds, _lastOwnerHwnd, visible: true, topMost: _lastTopMost);
            }
        }

        toDispose?.Dispose();

        if (shouldRestart)
            _ = StartAsync(bounds, owner);
    }

    public void Dispose()
    {
        Gpu3DClientBridge? toDispose;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = _bridge;
            _bridge = null;
        }
        toDispose?.Dispose();
    }
}
