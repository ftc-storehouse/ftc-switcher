using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher.True3D;

/// <summary>
/// Optional launch configuration for <see cref="WebView2StageBackend"/>.
/// </summary>
internal sealed record WebView2StageHostOptions(
    string? HostExecutablePath = null,
    string? UserDataFolder = null,
    string? CreatorAssetsDirectory = null,
    string? ModelsDirectory = null,
    string? WebDistDirectory = null,
    bool ForceHwndFallback = false,
    bool EnableDevTools = false,
    StageRenderOptions? InitialRenderOptions = null,
    StageProtocolVersion? ProtocolVersionOverride = null);

/// <summary>
/// Main-process <see cref="IStageBackend"/> for the isolated <c>FtcSwitcher.StageHost.exe</c> WebView2 child host.
/// Strictly keeps ZERO references to <c>Microsoft.Web.WebView2</c>, <c>d3d11.dll</c>, <c>dxgi.dll</c>, or <c>dcomp.dll</c>.
/// Launches the child via <see cref="StartupElevationService.TryStartDeElevated"/> and binds it to a
/// <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> Job Object. On <see cref="StageRunState.S3Hibernated"/> or disposal,
/// terminates both the host process and the entire <c>msedgewebview2.exe</c> browser process tree.
/// </summary>
internal sealed class WebView2StageBackend : IStageBackend
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint PIPE_TYPE_BYTE = 0x00000000;
    private const uint PIPE_READMODE_BYTE = 0x00000000;
    private const uint PIPE_WAIT = 0x00000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob, int infoType, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName, uint dwOpenMode, uint dwPipeMode, uint nMaxInstances,
        uint nOutBufferSize, uint nInBufferSize, uint nDefaultTimeOut, ref SECURITY_ATTRIBUTES lpSecurityAttributes);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor, uint stringSdRevision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private readonly WebView2StageHostOptions _options;
    private readonly object _sync = new();
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<StageControlAckMessage>> _pendingControls = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<TaskCompletionSource<StageTelemetryMessage>> _pendingTelemetry = new();

    private NamedPipeServerStream? _pipe;
    private Process? _child;
    private IntPtr _jobHandle;
    private Thread? _readerThread;
    private TaskCompletionSource<StageHandshakeAckMessage>? _handshakeTcs;
    private TaskCompletionSource<StageReadyMessage>? _readyTcs;

    private StageCapabilities _capabilities = DefaultCapabilities(supportsComposition: false);
    private StageRunState _runState = StageRunState.S0Active;
    private Rectangle _lastBounds = new(120, 120, 420, 520);
    private IntPtr _lastOwnerHwnd;
    private bool _lastVisible = true;
    private bool _lastTopMost = true;
    private StageRenderOptions _renderOptions;
    private StageTelemetryReport? _lastTelemetryReport;
    private StageTelemetryMessage? _lastTelemetryRaw;
    private StageHitMask? _latestHitMask;
    private StageHandshakeAckMessage? _lastHandshakeAck;
    private StageReadyMessage? _lastReady;
    private uint _browserPid;
    private bool _isReady;
    private bool _isDeElevated;
    private bool _jobBound;
    private string _displayPath = "uninitialized";
    private string? _compositionFallbackReason;
    private string? _lastError;
    private int _lastTerminationRemaining;
    private volatile bool _disposed;

    public WebView2StageBackend() : this(new WebView2StageHostOptions()) { }

    public WebView2StageBackend(WebView2StageHostOptions? options)
    {
        _options = options ?? new WebView2StageHostOptions();
        _renderOptions = _options.InitialRenderOptions ?? StageRenderOptions.Default;
    }

    public StageCapabilities Capabilities { get { lock (_sync) return _capabilities; } }
    public bool IsReady { get { lock (_sync) return !_disposed && _isReady && _pipe is { IsConnected: true } && _child is { HasExited: false }; } }
    public StageRunState RunState { get { lock (_sync) return _runState; } }
    public bool IsDeElevated { get { lock (_sync) return _isDeElevated; } }
    public bool IsJobBound { get { lock (_sync) return _jobBound; } }
    public int? ChildPid { get { lock (_sync) return _child is { HasExited: false } p ? p.Id : null; } }
    public uint BrowserPid { get { lock (_sync) return _browserPid; } }
    public string DisplayPath { get { lock (_sync) return _displayPath; } }
    public string? CompositionFallbackReason { get { lock (_sync) return _compositionFallbackReason; } }
    public string? LastError { get { lock (_sync) return _lastError; } }
    public int LastTerminationRemainingProcesses { get { lock (_sync) return _lastTerminationRemaining; } }
    public StageHandshakeAckMessage? LastHandshakeAck { get { lock (_sync) return _lastHandshakeAck; } }
    public StageReadyMessage? LastReady { get { lock (_sync) return _lastReady; } }
    public StageTelemetryReport? LastTelemetryReport { get { lock (_sync) return _lastTelemetryReport; } }
    public StageTelemetryMessage? LastTelemetryRaw { get { lock (_sync) return _lastTelemetryRaw; } }
    public StageHitMask? LatestHitMask { get { lock (_sync) return _latestHitMask; } }

    public static string? ResolveHostExecutablePath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return Path.GetFullPath(overridePath);

        string baseDir = AppContext.BaseDirectory;
        string sibling = Path.Combine(baseDir, "FtcSwitcher.StageHost.exe");
        if (File.Exists(sibling)) return sibling;

        string?[] roots = [baseDir, Environment.CurrentDirectory];
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            try
            {
                var dir = new DirectoryInfo(root);
                for (int depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
                {
                    string rel = Path.Combine(dir.FullName, "src", "FtcSwitcher.StageHost", "bin", "Release", "net10.0-windows", "FtcSwitcher.StageHost.exe");
                    if (File.Exists(rel)) return rel;
                    string dbg = Path.Combine(dir.FullName, "src", "FtcSwitcher.StageHost", "bin", "Debug", "net10.0-windows", "FtcSwitcher.StageHost.exe");
                    if (File.Exists(dbg)) return dbg;
                }
            }
            catch { }
        }
        return null;
    }

    public async Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
    {
        timeoutMs = Math.Clamp(timeoutMs, 1000, 60_000);
        if (_disposed) return false;

        string? exe = ResolveHostExecutablePath(_options.HostExecutablePath);
        if (string.IsNullOrWhiteSpace(exe))
        {
            SetError("未找到 FtcSwitcher.StageHost.exe，请先构建 src/FtcSwitcher.StageHost/StageHost.csproj。");
            return false;
        }

        // Tear down any previous instance cleanly before launching a new one.
        TerminateHost(sendQuit: true);

        string pipeName = $"FtcSwitcher.StageHost.{Environment.ProcessId}.{Guid.NewGuid():N}";
        var pipe = CreateStagePipeServer(pipeName);
        var handshakeTcs = new TaskCompletionSource<StageHandshakeAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyTcs = new TaskCompletionSource<StageReadyMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var initialBucket = StageBucketLayout.SelectBucket(initialBounds.Width, initialBounds.Height);
        var resolvedRect = StageBucketLayout.ResolveWindowRect(initialBounds.X, initialBounds.Y, initialBounds.Width, initialBounds.Height, null);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--parent-pid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        psi.ArgumentList.Add("--x");
        psi.ArgumentList.Add(resolvedRect.X.ToString());
        psi.ArgumentList.Add("--y");
        psi.ArgumentList.Add(resolvedRect.Y.ToString());
        psi.ArgumentList.Add("--width");
        psi.ArgumentList.Add(resolvedRect.Width.ToString());
        psi.ArgumentList.Add("--height");
        psi.ArgumentList.Add(resolvedRect.Height.ToString());
        psi.ArgumentList.Add("--bucket");
        psi.ArgumentList.Add(((int)initialBucket).ToString());
        if (ownerHwnd != IntPtr.Zero)
        {
            psi.ArgumentList.Add("--owner");
            psi.ArgumentList.Add(ownerHwnd.ToInt64().ToString());
        }
        if (!string.IsNullOrWhiteSpace(_options.UserDataFolder))
        {
            psi.ArgumentList.Add("--user-data-dir");
            psi.ArgumentList.Add(_options.UserDataFolder);
        }
        if (!string.IsNullOrWhiteSpace(_options.CreatorAssetsDirectory))
        {
            psi.ArgumentList.Add("--creator-assets");
            psi.ArgumentList.Add(_options.CreatorAssetsDirectory);
        }
        if (!string.IsNullOrWhiteSpace(_options.ModelsDirectory))
        {
            psi.ArgumentList.Add("--models-dir");
            psi.ArgumentList.Add(_options.ModelsDirectory);
        }
        if (!string.IsNullOrWhiteSpace(_options.WebDistDirectory))
        {
            psi.ArgumentList.Add("--web-dist");
            psi.ArgumentList.Add(_options.WebDistDirectory);
        }
        if (_options.ForceHwndFallback)
            psi.ArgumentList.Add("--force-hwnd");
        if (_options.EnableDevTools)
            psi.ArgumentList.Add("--devtools");

        // Security hard gate (P-05): always launch de-elevated, never inherit Administrator token.
        if (!StartupElevationService.TryStartDeElevated(psi, out var child, out var launchReason) || child is null)
        {
            pipe.Dispose();
            SetError($"降权启动 StageHost 失败：{launchReason}");
            return false;
        }

        IntPtr jobHandle = BindToKillOnCloseJob(child, out bool jobBound);

        lock (_sync)
        {
            if (_disposed)
            {
                pipe.Dispose();
                ForceKillProcessAndJob(child, jobHandle, 0);
                return false;
            }
            _pipe = pipe;
            _child = child;
            _jobHandle = jobHandle;
            _jobBound = jobBound;
            _isDeElevated = true;
            _isReady = false;
            _browserPid = 0;
            _lastBounds = initialBounds;
            _lastOwnerHwnd = ownerHwnd;
            _runState = StageRunState.S0Active;
            _handshakeTcs = handshakeTcs;
            _readyTcs = readyTcs;
            _lastError = null;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var connectCts = new CancellationTokenSource(timeoutMs);
            await pipe.WaitForConnectionAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SetError($"等待 StageHost 管道连接超时或失败：{ex.Message}");
            TerminateHost(sendQuit: false);
            return false;
        }

        var reader = new Thread(() => ReadLoop(pipe, handshakeTcs, readyTcs))
        {
            IsBackground = true,
            Name = "WebView2StagePipeReader"
        };
        lock (_sync) _readerThread = reader;
        reader.Start();

        var version = _options.ProtocolVersionOverride ?? StageProtocolVersion.Current;
        var handshake = new StageHandshakeMessage(
            Major: version.Major,
            Minor: version.Minor,
            ParentPid: Environment.ProcessId,
            InitialBucket: initialBucket,
            ForceHwndFallback: _options.ForceHwndFallback,
            RenderOptions: _renderOptions);

        if (!TrySendJson(StageWireKind.Handshake, handshake))
        {
            SetError("发送 StageHost 握手消息失败。");
            TerminateHost(sendQuit: false);
            return false;
        }

        int remainingHandshake = Math.Max(1500, timeoutMs - (int)sw.ElapsedMilliseconds);
        var hsWinner = await Task.WhenAny(handshakeTcs.Task, Task.Delay(remainingHandshake)).ConfigureAwait(false);
        if (hsWinner != handshakeTcs.Task || !handshakeTcs.Task.IsCompletedSuccessfully)
        {
            SetError("等待 StageHost 握手回执超时。");
            TerminateHost(sendQuit: true);
            return false;
        }

        var ack = await handshakeTcs.Task.ConfigureAwait(false);
        lock (_sync)
        {
            _lastHandshakeAck = ack;
            if (ack.BrowserPid != 0) _browserPid = ack.BrowserPid;
            _displayPath = ack.DisplayPath;
            _compositionFallbackReason = ack.CompositionFallbackReason;
        }

        var remoteVer = new StageProtocolVersion(ack.Major, ack.Minor);
        if (!ack.Accepted || !version.IsCompatibleWith(remoteVer))
        {
            SetError($"StageHost 握手被拒绝或主版本不兼容：local={version.Major}.{version.Minor}, remote={ack.Major}.{ack.Minor}, reason={ack.RejectReason}");
            TerminateHost(sendQuit: true);
            return false;
        }

        int remainingReady = Math.Max(2000, timeoutMs - (int)sw.ElapsedMilliseconds);
        var readyWinner = await Task.WhenAny(readyTcs.Task, Task.Delay(remainingReady)).ConfigureAwait(false);
        if (readyWinner != readyTcs.Task || !readyTcs.Task.IsCompletedSuccessfully)
        {
            SetError("等待 StageHost 首帧 ready 回执超时。");
            TerminateHost(sendQuit: true);
            return false;
        }

        var ready = await readyTcs.Task.ConfigureAwait(false);
        lock (_sync)
        {
            _lastReady = ready;
            if (ready.BrowserPid != 0) _browserPid = ready.BrowserPid;
            _displayPath = ready.DisplayPath;
            _compositionFallbackReason = ready.CompositionFallbackReason;
            _capabilities = new StageCapabilities(
                Kind: StageBackendKind.WebView2,
                Version: StageProtocolVersion.Current,
                SupportsVrm10: ack.SupportsVrm10,
                SupportsDepthVfx: ack.SupportsDepthVfx,
                SupportsLive2DSlot: ack.SupportsLive2DSlot,
                SupportsPngTuber: ack.SupportsPngTuber,
                SupportsRive: ack.SupportsRive,
                SupportsCompositionHosting: ready.SupportsCompositionHosting,
                SupportsSteppedAnimation: ack.SupportsSteppedAnimation);
            _isReady = ready.FirstFramePresented;
        }

        return _isReady;
    }

    public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost)
    {
        lock (_sync)
        {
            _lastBounds = bounds;
            _lastOwnerHwnd = ownerHwnd;
            _lastVisible = visible;
            _lastTopMost = topMost;
        }

        var msg = new StageBoundsMessage(
            bounds.X, bounds.Y,
            Math.Max(16, bounds.Width),
            Math.Max(16, bounds.Height),
            ownerHwnd.ToInt64(),
            visible,
            topMost);
        TrySendJson(StageWireKind.Bounds, msg);
    }

    public void PushState(in Gpu3DStatePacket state)
    {
        NamedPipeServerStream? pipe;
        lock (_sync)
        {
            if (_disposed || !_isReady || _runState is StageRunState.S2Frozen or StageRunState.S3Hibernated)
                return;
            pipe = _pipe;
        }
        if (pipe is not { IsConnected: true }) return;

        var wire = new StageStateWire
        {
            YawDeg = state.YawDeg,
            PitchDeg = state.PitchDeg,
            Zoom = state.Zoom,
            TargetY = state.TargetY,
            SwayX = state.SwayX,
            SwayZ = state.SwayZ,
            WingFlap = state.WingFlap,
            HoverBounce = state.HoverBounce,
            QuotaRatio = state.QuotaRatio,
            EnergyPulse = state.EnergyPulse,
            BlinkT = state.BlinkT,
            GazeX = state.GazeX,
            GazeY = state.GazeY,
            SmileDelta = state.SmileDelta,
            BgArgb = state.BgArgb,
            Flags = state.Flags
        };

        // Coalesce stale high-frequency frames when another write holds the pipe lock (00 §4.3).
        if (!Monitor.TryEnter(_writeLock)) return;
        try
        {
            if (pipe.IsConnected)
                StageHostWire.WriteStruct(pipe, StageWireKind.UpdateState, in wire);
        }
        catch { }
        finally
        {
            Monitor.Exit(_writeLock);
        }
    }

    public void RequestHideImmediate()
    {
        lock (_sync) _lastVisible = false;
        TrySendEmpty(StageWireKind.HideImmediate);
    }

    public void SetRunState(StageRunState state)
    {
        bool shouldTerminate = false;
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
                shouldTerminate = true;
            }
            else if (state == StageRunState.S0Active && prev == StageRunState.S3Hibernated && _child is null)
            {
                shouldRestart = true;
                bounds = _lastBounds;
                owner = _lastOwnerHwnd;
            }
        }

        if (shouldTerminate)
        {
            TrySendJson(StageWireKind.RunState, new StageRunStateMessage((int)StageRunState.S3Hibernated));
            TerminateHost(sendQuit: true);
            return;
        }

        if (shouldRestart)
        {
            _ = StartAsync(bounds, owner);
            return;
        }

        TrySendJson(StageWireKind.RunState, new StageRunStateMessage((int)state));
    }

    public bool SetRenderOptions(StageRenderOptions options)
    {
        if (options is null) return false;
        lock (_sync) _renderOptions = options;
        return TrySendJson(StageWireKind.RenderOptions, options);
    }

    public async Task<StageControlAckMessage?> SendControlAsync(StageControlCommand command, int timeoutMs = 2000)
    {
        if (!IsReady) return null;
        string reqId = string.IsNullOrWhiteSpace(command.RequestId) ? Guid.NewGuid().ToString("N") : command.RequestId;
        var tcs = new TaskCompletionSource<StageControlAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingControls[reqId] = tcs;

        var wire = new StageControlMessage(
            reqId,
            command.PlayInstanceId ?? string.Empty,
            command.WorkVersion ?? string.Empty,
            command.MotionId ?? string.Empty,
            command.StartTimeUs,
            command.Cancel);

        if (!TrySendJson(StageWireKind.Control, wire))
        {
            _pendingControls.TryRemove(reqId, out _);
            return null;
        }

        var winner = await Task.WhenAny(tcs.Task, Task.Delay(Math.Clamp(timeoutMs, 200, 15_000))).ConfigureAwait(false);
        if (winner != tcs.Task || !tcs.Task.IsCompletedSuccessfully)
        {
            _pendingControls.TryRemove(reqId, out _);
            return null;
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<StageTelemetryMessage?> RequestTelemetryAsync(int timeoutMs = 2000)
    {
        if (!IsReady) return null;
        var tcs = new TaskCompletionSource<StageTelemetryMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingTelemetry.Enqueue(tcs);
        if (!TrySendEmpty(StageWireKind.RequestTelemetry))
        {
            tcs.TrySetCanceled();
            return null;
        }
        var winner = await Task.WhenAny(tcs.Task, Task.Delay(Math.Clamp(timeoutMs, 200, 10_000))).ConfigureAwait(false);
        return winner == tcs.Task && tcs.Task.IsCompletedSuccessfully
            ? await tcs.Task.ConfigureAwait(false)
            : null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TerminateHost(sendQuit: true);
    }

    private void TerminateHost(bool sendQuit)
    {
        NamedPipeServerStream? pipe;
        Process? child;
        IntPtr job;
        uint browserPid;

        lock (_sync)
        {
            pipe = _pipe;
            child = _child;
            job = _jobHandle;
            browserPid = _browserPid;
            _pipe = null;
            _child = null;
            _jobHandle = IntPtr.Zero;
            _browserPid = 0;
            _isReady = false;
            _jobBound = false;
            _handshakeTcs?.TrySetCanceled();
            _readyTcs?.TrySetCanceled();
            _handshakeTcs = null;
            _readyTcs = null;
        }

        if (sendQuit && pipe is not null)
        {
            try
            {
                lock (_writeLock)
                {
                    if (pipe.IsConnected)
                        StageHostWire.WriteEmpty(pipe, StageWireKind.Quit);
                }
            }
            catch { }
        }

        try { pipe?.Dispose(); } catch { }

        int remaining = ForceKillProcessAndJob(child, job, browserPid);
        lock (_sync) _lastTerminationRemaining = remaining;

        foreach (var kv in _pendingControls)
        {
            if (_pendingControls.TryRemove(kv.Key, out var tcs))
                tcs.TrySetCanceled();
        }
        while (_pendingTelemetry.TryDequeue(out var tcs))
            tcs.TrySetCanceled();
    }

    private static int ForceKillProcessAndJob(Process? child, IntPtr jobHandle, uint browserPid)
    {
        int childPid = 0;
        if (child is not null)
        {
            try { childPid = child.Id; } catch { }
        }

        // Snapshot live process tree BEFORE tearing down so orphaned msedgewebview2.exe children
        // are tracked even if their parent exits before they finish closing.
        var roots = new List<uint>(2);
        if (browserPid != 0) roots.Add(browserPid);
        if (childPid > 0) roots.Add((uint)childPid);
        var trackedPids = roots.Count > 0 ? new HashSet<int>(FindProcessTreePids(roots)) : new HashSet<int>();

        if (child is not null)
        {
            try
            {
                if (!child.HasExited && !child.WaitForExit(450))
                {
                    try { child.Kill(entireProcessTree: true); } catch { }
                    try { child.WaitForExit(1000); } catch { }
                }
            }
            catch { }
            finally
            {
                try { child.Dispose(); } catch { }
            }
        }

        // Closing the KILL_ON_JOB_CLOSE handle terminates every process remaining in the Job Object.
        if (jobHandle != IntPtr.Zero)
        {
            try { CloseHandle(jobHandle); } catch { }
        }

        if (roots.Count == 0 && trackedPids.Count == 0) return 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2500)
        {
            var alive = FindRemainingStagePids(roots, trackedPids);
            if (alive.Count == 0) return 0;
            if (sw.ElapsedMilliseconds >= 300)
            {
                foreach (int pid in alive)
                {
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        if (!p.HasExited)
                            p.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
            Thread.Sleep(80);
        }

        return FindRemainingStagePids(roots, trackedPids).Count;
    }

    private static NamedPipeServerStream CreateStagePipeServer(string pipeName)
    {
        if (!StartupElevationService.IsCurrentProcessElevated())
        {
            return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        // Allow Medium-IL de-elevated StageHost child to connect even if main process was manually run elevated.
        IntPtr sdPtr = IntPtr.Zero;
        try
        {
            string sid = StartupElevationService.GetCurrentUserSid();
            string sddl = !string.IsNullOrWhiteSpace(sid) && sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                ? $"D:(A;;GA;;;BA)(A;;GRGW;;;{sid})S:(ML;;NW;;;ME)"
                : "D:(A;;GA;;;BA)(A;;GRGW;;;AU)S:(ML;;NW;;;ME)";
            if (ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sdPtr, out _))
            {
                var sa = new SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = sdPtr,
                    bInheritHandle = false
                };
                IntPtr hPipe = CreateNamedPipeW(
                    $@"\\.\pipe\{pipeName}",
                    PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
                    PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
                    1,
                    65536,
                    65536,
                    0,
                    ref sa);
                if (hPipe != IntPtr.Zero && hPipe != new IntPtr(-1))
                {
                    var safeHandle = new SafePipeHandle(hPipe, ownsHandle: true);
                    return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, safeHandle);
                }
            }
        }
        catch { }
        finally
        {
            if (sdPtr != IntPtr.Zero) LocalFree(sdPtr);
        }

        return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    private void ReadLoop(
        NamedPipeServerStream pipe,
        TaskCompletionSource<StageHandshakeAckMessage> handshakeTcs,
        TaskCompletionSource<StageReadyMessage> readyTcs)
    {
        try
        {
            while (!_disposed && StageHostWire.TryReadFrame(pipe, out var kind, out var payload))
            {
                switch (kind)
                {
                    case StageWireKind.HandshakeAck:
                        var ack = StageHostWire.ReadJson<StageHandshakeAckMessage>(payload);
                        if (ack is not null)
                        {
                            if (ack.BrowserPid != 0) lock (_sync) _browserPid = ack.BrowserPid;
                            handshakeTcs.TrySetResult(ack);
                        }
                        break;

                    case StageWireKind.Ready:
                        var ready = StageHostWire.ReadJson<StageReadyMessage>(payload);
                        if (ready is not null)
                        {
                            if (ready.BrowserPid != 0) lock (_sync) _browserPid = ready.BrowserPid;
                            readyTcs.TrySetResult(ready);
                        }
                        break;

                    case StageWireKind.ControlAck:
                        var cack = StageHostWire.ReadJson<StageControlAckMessage>(payload);
                        if (cack is not null && _pendingControls.TryRemove(cack.RequestId, out var ctcs))
                            ctcs.TrySetResult(cack);
                        break;

                    case StageWireKind.Telemetry:
                        var tel = StageHostWire.ReadJson<StageTelemetryMessage>(payload);
                        if (tel is not null)
                        {
                            var report = new StageTelemetryReport(
                                IsReady: tel.IsReady,
                                FirstFramePresented: tel.FirstFramePresented,
                                ActiveBackend: StageBackendKind.WebView2,
                                ActiveTier: (StageQualityTier)Math.Clamp(tel.ActiveTier, 0, (int)StageQualityTier.Ultra),
                                RunState: (StageRunState)Math.Clamp(tel.RunState, 0, (int)StageRunState.S3Hibernated),
                                CpuFrameMsP95: tel.CpuFrameMsP95,
                                GpuFrameMsP95: tel.GpuFrameMsP95,
                                PrivateWorkingSetMb: tel.PrivateWorkingSetMb,
                                DowngradeReason: tel.DowngradeReason,
                                ErrorCategory: tel.ErrorCategory,
                                ObservedUtc: tel.ObservedUtc == default ? DateTime.UtcNow : tel.ObservedUtc);
                            lock (_sync)
                            {
                                _lastTelemetryRaw = tel;
                                _lastTelemetryReport = report;
                            }
                            while (_pendingTelemetry.TryDequeue(out var wtcs))
                                wtcs.TrySetResult(tel);
                        }
                        break;

                    case StageWireKind.HitMask:
                        var hm = StageHostWire.ReadJson<StageHitMaskMessage>(payload);
                        var parsed = hm is not null ? StageHitMask.FromMessage(hm, DateTime.UtcNow) : null;
                        if (parsed is not null)
                        {
                            lock (_sync)
                            {
                                if (_latestHitMask is null || parsed.Sequence >= _latestHitMask.Sequence)
                                    _latestHitMask = parsed;
                            }
                        }
                        break;
                }
            }
        }
        catch { }
        finally
        {
            handshakeTcs.TrySetCanceled();
            readyTcs.TrySetCanceled();
            lock (_sync)
            {
                if (ReferenceEquals(_pipe, pipe))
                    _isReady = false;
            }
        }
    }

    private bool TrySendJson<T>(StageWireKind kind, T payload)
    {
        NamedPipeServerStream? pipe;
        lock (_sync) pipe = _pipe;
        if (pipe is not { IsConnected: true }) return false;
        lock (_writeLock)
        {
            try
            {
                if (!pipe.IsConnected) return false;
                StageHostWire.WriteJson(pipe, kind, payload);
                return true;
            }
            catch { return false; }
        }
    }

    private bool TrySendEmpty(StageWireKind kind)
    {
        NamedPipeServerStream? pipe;
        lock (_sync) pipe = _pipe;
        if (pipe is not { IsConnected: true }) return false;
        lock (_writeLock)
        {
            try
            {
                if (!pipe.IsConnected) return false;
                StageHostWire.WriteEmpty(pipe, kind);
                return true;
            }
            catch { return false; }
        }
    }

    private static IntPtr BindToKillOnCloseJob(Process proc, out bool assigned)
    {
        assigned = false;
        try
        {
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            assigned = AssignProcessToJobObject(job, proc.Handle);
            if (!assigned)
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            return job;
        }
        catch
        {
            assigned = false;
            return IntPtr.Zero;
        }
    }

    private static List<int> FindRemainingStagePids(IReadOnlyCollection<uint> rootPids, HashSet<int> trackedPids)
    {
        var result = new List<int>();
        if (rootPids.Count == 0 && trackedPids.Count == 0) return result;

        var parentMap = new Dictionary<int, int>();
        var exeMap = new Dictionary<int, string>();
        var alive = new HashSet<int>();

        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return result;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    alive.Add(pid);
                    parentMap[pid] = (int)entry.th32ParentProcessID;
                    exeMap[pid] = entry.szExeFile ?? string.Empty;
                }
                while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        var rootSet = new HashSet<int>();
        foreach (uint r in rootPids)
            if (r > 0) rootSet.Add((int)r);

        var queue = new Queue<int>();
        var visited = new HashSet<int>();

        foreach (int ir in rootSet)
        {
            if (alive.Contains(ir) && visited.Add(ir))
                queue.Enqueue(ir);
        }

        // Also seed with still-alive processes from our pre-kill snapshot or whose parent is a root PID,
        // filtering to StageHost / msedgewebview2.exe so recycled unrelated PIDs are never touched.
        foreach (int pid in alive)
        {
            if (visited.Contains(pid)) continue;
            string exe = exeMap.GetValueOrDefault(pid, string.Empty);
            bool isStageProc = exe.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)
                || exe.Equals("FtcSwitcher.StageHost.exe", StringComparison.OrdinalIgnoreCase);
            if (!isStageProc) continue;

            if (trackedPids.Contains(pid) || (parentMap.TryGetValue(pid, out int ppid) && rootSet.Contains(ppid)))
            {
                if (visited.Add(pid))
                    queue.Enqueue(pid);
            }
        }

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            result.Add(cur);
            foreach (var kv in parentMap)
            {
                if (kv.Value == cur && visited.Add(kv.Key))
                    queue.Enqueue(kv.Key);
            }
        }
        return result;
    }

    internal static List<int> FindProcessTreePids(IReadOnlyCollection<uint> rootPids)
    {
        var result = new List<int>();
        if (rootPids.Count == 0) return result;

        var parentMap = new Dictionary<int, int>();
        var alive = new HashSet<int>();

        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return result;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    alive.Add(pid);
                    parentMap[pid] = (int)entry.th32ParentProcessID;
                }
                while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        var queue = new Queue<int>();
        var visited = new HashSet<int>();
        foreach (uint r in rootPids)
        {
            int ir = (int)r;
            if (ir > 0 && alive.Contains(ir) && visited.Add(ir))
                queue.Enqueue(ir);
        }

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            result.Add(cur);
            foreach (var kv in parentMap)
            {
                if (kv.Value == cur && visited.Add(kv.Key))
                    queue.Enqueue(kv.Key);
            }
        }
        return result;
    }

    private void SetError(string message)
    {
        lock (_sync) _lastError = message;
    }

    private static StageCapabilities DefaultCapabilities(bool supportsComposition) => new(
        Kind: StageBackendKind.WebView2,
        Version: StageProtocolVersion.Current,
        SupportsVrm10: true,
        SupportsDepthVfx: true,
        SupportsLive2DSlot: false,
        SupportsPngTuber: false,
        SupportsRive: false,
        SupportsCompositionHosting: supportsComposition,
        SupportsSteppedAnimation: true);
}
