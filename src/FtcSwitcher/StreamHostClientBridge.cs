using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher;

/// <summary>
/// Main-process client bridge for the isolated <c>--stream-host</c> screen streaming subprocess.
/// Always launches the child via <see cref="StartupElevationService.TryStartDeElevated"/> (never silently
/// inheriting an elevated Administrator token) and assigns it to <see cref="HiddenChildProcessJob"/>
/// (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>).
/// Stopping the stream terminates the child process and trims idle memory so the main process never
/// loads <c>d3d11.dll</c> / <c>dxgi.dll</c> / <c>mfplat.dll</c> and stays strictly under 10 MiB.
/// Matches <see cref="MobileScreenStreamService"/>'s public surface for 1-line drop-in integration.
/// </summary>
internal sealed class StreamHostClientBridge : IDisposable
{
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeInBufferBytes = 512 * 1024;
    private const uint PipeOutBufferBytes = 64 * 1024;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SecurityAttributes lpSecurityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private readonly object _gate = new();
    private readonly object _writeLock = new();
    private readonly object _statsLock = new();
    private readonly string? _hostExeOverride;

    private NamedPipeServerStream? _pipe;
    private Process? _child;
    private HiddenChildProcessJob? _job;
    private Thread? _readerThread;
    private TaskCompletionSource<bool>? _readyTcs;
    private TaskCompletionSource<StreamHostStartAck>? _startAckTcs;
    private ScreenStreamOptions _currentOptions = new();
    private ScreenStreamStats _lastStats = CreateIdleStats(new ScreenStreamOptions());
    private volatile bool _isStreaming;
    private volatile bool _disposed;

    public StreamHostClientBridge() : this(null) { }

    internal StreamHostClientBridge(string? hostExeOverride) => _hostExeOverride = hostExeOverride;

    public bool IsStreaming => _isStreaming;
    public bool IsConnected
    {
        get
        {
            lock (_gate)
                return !_disposed && _pipe is { IsConnected: true } && _child is { HasExited: false };
        }
    }
    public bool IsDeElevated { get; private set; }
    public bool IsJobAssigned { get; private set; }
    public int? ChildPid
    {
        get
        {
            lock (_gate)
            {
                try { return _child is { HasExited: false } p ? p.Id : null; }
                catch { return null; }
            }
        }
    }

    public ScreenStreamStats GetStats()
    {
        lock (_statsLock)
            return _lastStats;
    }

    public event Action<byte[]>? FrameEncoded;
    public event Action<ScreenStreamStats>? StatsUpdated;
    public event Action<string>? LogEmitted;

    public static string? ResolveHostExecutablePath()
    {
        var cur = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(cur)
            && Path.GetFileName(cur).Equals("FtcSwitcher.exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(cur))
        {
            return cur;
        }

        var baseDir = AppContext.BaseDirectory;
        var sibling = Path.Combine(baseDir, "FtcSwitcher.exe");
        if (File.Exists(sibling)) return sibling;

        bool preferRelease = baseDir.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            || baseDir.Contains($"{Path.AltDirectorySeparatorChar}Release{Path.AltDirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
        string[] configs = preferRelease ? ["Release", "Debug"] : ["Debug", "Release"];

        try
        {
            var dir = new DirectoryInfo(baseDir);
            for (int depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
            {
                foreach (var cfg in configs)
                {
                    var candidate = Path.Combine(dir.FullName, "src", "FtcSwitcher", "bin", cfg, "net10.0-windows", "FtcSwitcher.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch { }

        return null;
    }

    public (bool Success, string Message) Start(ScreenStreamOptions options) => Start(options, timeoutMs: 6000);

    internal (bool Success, string Message) Start(ScreenStreamOptions options, int timeoutMs)
    {
        if (_disposed) return (false, "串流子进程代理已释放。");
        Stop();

        var exe = !string.IsNullOrWhiteSpace(_hostExeOverride) ? _hostExeOverride : ResolveHostExecutablePath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return (false, "无法定位 FtcSwitcher.exe 以启动 --stream-host 子进程。");

        var pipeName = $"FtcSwitcher.StreamHost.{Environment.ProcessId}.{Guid.NewGuid():N}";
        NamedPipeServerStream pipe;
        try
        {
            pipe = CreateServerPipe(pipeName);
        }
        catch (Exception ex)
        {
            return (false, $"创建串流 IPC 命名管道失败：{ex.Message}");
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory
        };
        psi.ArgumentList.Add("--stream-host");
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--parent-pid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());

        if (!StartupElevationService.TryStartDeElevated(psi, out var child, out var launchReason) || child is null)
        {
            IsDeElevated = false;
            IsJobAssigned = false;
            try { pipe.Dispose(); } catch { }
            return (false, $"降权启动串流子进程失败：{launchReason}");
        }

        var job = new HiddenChildProcessJob();
        bool assigned = job.TryAssign(child);
        var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startAckTcs = new TaskCompletionSource<StreamHostStartAck>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            if (_disposed)
            {
                try { pipe.Dispose(); } catch { }
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
                try { child.Dispose(); } catch { }
                try { job.Dispose(); } catch { }
                return (false, "串流子进程代理已释放。");
            }
            _pipe = pipe;
            _child = child;
            _job = job;
            _readyTcs = readyTcs;
            _startAckTcs = startAckTcs;
            _currentOptions = options;
            IsDeElevated = true;
            IsJobAssigned = assigned;
        }

        var sw = Stopwatch.StartNew();
        int effectiveTimeout = Math.Clamp(timeoutMs, 1000, 30_000);

        try
        {
            using var connectCts = new CancellationTokenSource(effectiveTimeout);
            var connectTask = pipe.WaitForConnectionAsync(connectCts.Token);
            var exitTask = child.WaitForExitAsync(connectCts.Token);
            var winner = Task.WhenAny(connectTask, exitTask).GetAwaiter().GetResult();
            if (winner != connectTask || !connectTask.IsCompletedSuccessfully)
            {
                connectCts.Cancel();
                Stop();
                return (false, "等待 --stream-host 子进程连接失败或子进程提前退出。");
            }

            var reader = new Thread(() => ReadLoop(pipe, readyTcs, startAckTcs))
            {
                IsBackground = true,
                Name = "StreamHostClientPipeReader"
            };
            lock (_gate) _readerThread = reader;
            reader.Start();

            int remainMs = Math.Max(500, effectiveTimeout - (int)sw.ElapsedMilliseconds);
            if (!readyTcs.Task.Wait(remainMs) || !readyTcs.Task.Result)
            {
                Stop();
                return (false, "等待 --stream-host 子进程就绪超时。");
            }

            if (!SendJsonCommand(StreamHostMsgKind.Start, options))
            {
                Stop();
                return (false, "向 --stream-host 发送启动指令失败。");
            }

            remainMs = Math.Max(500, effectiveTimeout - (int)sw.ElapsedMilliseconds);
            if (!startAckTcs.Task.Wait(remainMs))
            {
                Stop();
                return (false, "等待 --stream-host 启动确认超时。");
            }

            var ack = startAckTcs.Task.Result;
            if (!ack.Success)
            {
                Stop();
                return (false, ack.Message);
            }

            _isStreaming = true;
            lock (_statsLock)
            {
                if (!_lastStats.IsStreaming)
                {
                    _lastStats = _lastStats with
                    {
                        IsStreaming = true,
                        Mode = options.Mode,
                        TargetHwnd = options.TargetHwnd,
                        BitrateKbps = options.BitrateKbps
                    };
                }
            }
            LogEmitted?.Invoke($"[StreamHost] 已降权启动独立串流子进程 (PID={child.Id}, JobAssigned={assigned}, mode={options.Mode})。");
            return (true, ack.Message);
        }
        catch (Exception ex)
        {
            Stop();
            return (false, $"启动串流子进程异常：{ex.Message}");
        }
    }

    public void Stop()
    {
        NamedPipeServerStream? pipe;
        Process? child;
        HiddenChildProcessJob? job;
        Thread? reader;
        TaskCompletionSource<bool>? readyTcs;
        TaskCompletionSource<StreamHostStartAck>? startAckTcs;
        ScreenStreamOptions opts;

        lock (_gate)
        {
            bool hadState = _pipe is not null || _child is not null || _job is not null || _isStreaming;
            pipe = _pipe; _pipe = null;
            child = _child; _child = null;
            job = _job; _job = null;
            reader = _readerThread; _readerThread = null;
            readyTcs = _readyTcs; _readyTcs = null;
            startAckTcs = _startAckTcs; _startAckTcs = null;
            opts = _currentOptions;
            _isStreaming = false;
            IsJobAssigned = false;
            if (!hadState) return;
        }

        readyTcs?.TrySetCanceled();
        startAckTcs?.TrySetCanceled();

        if (pipe is not null)
        {
            try
            {
                lock (_writeLock)
                {
                    if (pipe.IsConnected)
                    {
                        StreamHostIpc.WriteMessage(pipe, StreamHostMsgKind.Stop, ReadOnlySpan<byte>.Empty);
                        StreamHostIpc.WriteMessage(pipe, StreamHostMsgKind.Quit, ReadOnlySpan<byte>.Empty);
                    }
                }
            }
            catch { }
            try { pipe.Dispose(); } catch { }
        }

        if (child is not null)
        {
            try
            {
                if (!child.HasExited && !child.WaitForExit(500))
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

        // Closing the KillOnJobClose Job Object guarantees zero lingering child/grandchild processes.
        try { job?.Dispose(); } catch { }

        if (reader is not null && !ReferenceEquals(Thread.CurrentThread, reader))
        {
            try { reader.Join(300); } catch { }
        }

        var idle = CreateIdleStats(opts);
        lock (_statsLock) _lastStats = idle;
        try { StatsUpdated?.Invoke(idle); } catch { }

        ProcessMemoryTrimmer.TrimIdleMemory(force: true, minCooldownMs: 0);
    }

    public void RequestKeyFrame() => SendCommand(StreamHostMsgKind.RequestKeyFrame, ReadOnlySpan<byte>.Empty);

    public bool InjectMouse(string action, double normX, double normY, string button = "left", int wheelDelta = 0)
        => SendJsonCommand(StreamHostMsgKind.InjectMouse, new StreamHostMouseCmd(action, normX, normY, button, wheelDelta));

    public bool InjectKey(ushort vk, bool ctrl = false, bool alt = false, bool shift = false, bool win = false)
        => SendJsonCommand(StreamHostMsgKind.InjectKey, new StreamHostKeyCmd(vk, ctrl, alt, shift, win));

    public bool InjectUnicodeText(string text)
        => !string.IsNullOrEmpty(text) && SendCommand(StreamHostMsgKind.InjectText, Encoding.UTF8.GetBytes(text));

    private bool SendJsonCommand<T>(StreamHostMsgKind kind, T value)
    {
        try { return SendCommand(kind, JsonSerializer.SerializeToUtf8Bytes(value, JsonRead.Compact)); }
        catch { return false; }
    }

    private bool SendCommand(StreamHostMsgKind kind, ReadOnlySpan<byte> payload)
    {
        NamedPipeServerStream? pipe;
        lock (_gate) pipe = _pipe;
        if (pipe is null || !pipe.IsConnected) return false;
        try
        {
            lock (_writeLock)
            {
                if (!pipe.IsConnected) return false;
                StreamHostIpc.WriteMessage(pipe, kind, payload);
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    private void ReadLoop(
        NamedPipeServerStream pipe,
        TaskCompletionSource<bool> readyTcs,
        TaskCompletionSource<StreamHostStartAck> startAckTcs)
    {
        try
        {
            while (StreamHostIpc.TryReadMessage(pipe, out var kind, out var payload))
            {
                switch (kind)
                {
                    case StreamHostMsgKind.Ready:
                        readyTcs.TrySetResult(true);
                        break;

                    case StreamHostMsgKind.StartAck when payload.Length > 0:
                        var ack = JsonSerializer.Deserialize<StreamHostStartAck>(payload, JsonRead.Compact)
                            ?? new StreamHostStartAck(false, "无效的启动响应。");
                        startAckTcs.TrySetResult(ack);
                        break;

                    case StreamHostMsgKind.VideoFrame when payload.Length > 0:
                        try { FrameEncoded?.Invoke(payload); } catch { }
                        break;

                    case StreamHostMsgKind.Stats when payload.Length > 0:
                        var stats = JsonSerializer.Deserialize<ScreenStreamStats>(payload, JsonRead.Compact);
                        if (stats is not null)
                        {
                            lock (_statsLock) _lastStats = stats;
                            _isStreaming = stats.IsStreaming;
                            try { StatsUpdated?.Invoke(stats); } catch { }
                        }
                        break;

                    case StreamHostMsgKind.Log when payload.Length > 0:
                        var line = Encoding.UTF8.GetString(payload);
                        try { LogEmitted?.Invoke(line); } catch { }
                        break;
                }
            }
        }
        catch { }
        finally
        {
            readyTcs.TrySetResult(false);
            startAckTcs.TrySetResult(new StreamHostStartAck(false, "串流子进程 IPC 通道已断开。"));
            bool isCurrent;
            ScreenStreamOptions opts;
            lock (_gate)
            {
                isCurrent = ReferenceEquals(_pipe, pipe);
                opts = _currentOptions;
            }
            if (isCurrent && _isStreaming)
            {
                _isStreaming = false;
                var idle = CreateIdleStats(opts);
                lock (_statsLock) _lastStats = idle;
                try { StatsUpdated?.Invoke(idle); } catch { }
            }
        }
    }

    private static NamedPipeServerStream CreateServerPipe(string pipeName)
    {
        // When main process is elevated, explicitly grant Medium-IL DACL/SACL so the de-elevated child can connect.
        if (StartupElevationService.IsCurrentProcessElevated())
        {
            var fullName = $@"\\.\pipe\{pipeName}";
            var sid = StartupElevationService.GetCurrentUserSid();
            var sddl = $"D:(A;;GA;;;BA)(A;;GRGW;;;{sid})S:(ML;;NW;;;ME)";
            IntPtr sdPtr = IntPtr.Zero;
            try
            {
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sdPtr, out _))
                    ConvertStringSecurityDescriptorToSecurityDescriptorW("D:(A;;GRGW;;;AU)S:(ML;;NW;;;ME)", 1, out sdPtr, out _);

                if (sdPtr != IntPtr.Zero)
                {
                    var sa = new SecurityAttributes
                    {
                        nLength = Marshal.SizeOf<SecurityAttributes>(),
                        lpSecurityDescriptor = sdPtr,
                        bInheritHandle = false
                    };
                    IntPtr h = CreateNamedPipeW(
                        fullName,
                        PipeAccessDuplex | FileFlagOverlapped | FileFlagFirstPipeInstance,
                        PipeTypeByte | PipeReadModeByte | PipeWait,
                        1,
                        PipeOutBufferBytes,
                        PipeInBufferBytes,
                        0,
                        ref sa);
                    if (h != InvalidHandleValue && h != IntPtr.Zero)
                    {
                        var safeHandle = new SafePipeHandle(h, ownsHandle: true);
                        return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, safeHandle);
                    }
                }
            }
            catch { }
            finally
            {
                if (sdPtr != IntPtr.Zero)
                    try { LocalFree(sdPtr); } catch { }
            }
        }

        return new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: (int)PipeInBufferBytes,
            outBufferSize: (int)PipeOutBufferBytes);
    }

    private static ScreenStreamStats CreateIdleStats(ScreenStreamOptions opts) => new(
        IsStreaming: false,
        Mode: opts.Mode,
        TargetHwnd: opts.TargetHwnd,
        CaptureBackend: "idle",
        EncoderBackend: "idle",
        Codec: MobileScreenStreamService.CodecH264,
        Width: 0,
        Height: 0,
        ActualFps: 0,
        BitrateKbps: opts.BitrateKbps,
        FramesSent: 0);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
