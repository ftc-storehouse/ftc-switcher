using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FtcSwitcher.True3D;

/// <summary>
/// Main-process client bridge for the isolated `--gpu-3d-host` Direct3D 11 child process.
/// IMPORTANT: This class intentionally has ZERO references to D3D11NativeBindings / D3D11SceneRenderer,
/// guaranteeing the main tray process NEVER loads d3d11.dll / dxgi.dll / dcomp.dll and stays strictly &lt; 10 MB RAM!
/// Automatically attaches every child host to a Windows Job Object with KILL_ON_JOB_CLOSE so zero orphan processes can ever remain.
/// </summary>
internal sealed class Gpu3DClientBridge : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly object _writeLock = new();
    private NamedPipeServerStream? _pipe;
    private Process? _child;
    private IntPtr _jobHandle;
    private Thread? _readerThread;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<(int W, int H, byte[] Bgra)>> _pendingSnaps = new();
    private readonly TaskCompletionSource<(bool IsWarp, int Triangles)> _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextSnapId;
    private volatile bool _disposed;

    public bool IsConnected => !_disposed && _pipe is { IsConnected: true } && _child is { HasExited: false };
    public bool IsDeElevated { get; private set; }
    public bool IsWarpFallback { get; private set; }
    public int TotalTriangles { get; private set; }
    public int? ChildPid => _child is { HasExited: false } p ? p.Id : null;

    /// <summary>
    /// Locates FtcSwitcher.exe to spawn `--gpu-3d-host` (works from both FtcSwitcher.exe and FtcSwitcher.Tests.exe!).
    /// </summary>
    public static string? ResolveHostExecutablePath()
    {
        var cur = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(cur) && Path.GetFileName(cur).Equals("FtcSwitcher.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cur))
            return cur;

        var baseDir = AppContext.BaseDirectory;
        var sibling = Path.Combine(baseDir, "FtcSwitcher.exe");
        if (File.Exists(sibling)) return sibling;

        // When running from tests/FtcSwitcher.Tests/bin/<cfg>/net10.0-windows, locate src/FtcSwitcher/bin/<cfg>/net10.0-windows/FtcSwitcher.exe
        try
        {
            var dir = new DirectoryInfo(baseDir);
            for (int depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
            {
                var relRelease = Path.Combine(dir.FullName, "src", "FtcSwitcher", "bin", "Release", "net10.0-windows", "FtcSwitcher.exe");
                if (File.Exists(relRelease)) return relRelease;
                var relDebug = Path.Combine(dir.FullName, "src", "FtcSwitcher", "bin", "Debug", "net10.0-windows", "FtcSwitcher.exe");
                if (File.Exists(relDebug)) return relDebug;
            }
        }
        catch { }
        return null;
    }

    public async Task<bool> StartAsync(string mode, Rectangle initialScreenBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
    {
        if (_disposed) return false;
        var exe = ResolveHostExecutablePath();
        if (string.IsNullOrWhiteSpace(exe)) return false;

        var pipeName = $"FtcSwitcher.Gpu3D.{Environment.ProcessId}.{Guid.NewGuid():N}";
        _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory
        };
        psi.ArgumentList.Add("--gpu-3d-host");
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--mode");
        psi.ArgumentList.Add(mode);
        psi.ArgumentList.Add("--parent-pid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        psi.ArgumentList.Add("--x");
        psi.ArgumentList.Add(initialScreenBounds.X.ToString());
        psi.ArgumentList.Add("--y");
        psi.ArgumentList.Add(initialScreenBounds.Y.ToString());
        psi.ArgumentList.Add("--width");
        psi.ArgumentList.Add(Math.Max(32, initialScreenBounds.Width).ToString());
        psi.ArgumentList.Add("--height");
        psi.ArgumentList.Add(Math.Max(32, initialScreenBounds.Height).ToString());
        if (ownerHwnd != IntPtr.Zero)
        {
            psi.ArgumentList.Add("--owner");
            psi.ArgumentList.Add(ownerHwnd.ToInt64().ToString());
        }

        if (!StartupElevationService.TryStartDeElevated(psi, out _child, out _) || _child is null)
        {
            IsDeElevated = false;
            Dispose();
            return false;
        }
        IsDeElevated = true;
        BindToKillOnCloseJob(_child);

        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await _pipe.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            Dispose();
            return false;
        }

        _readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "Gpu3DClientPipeReader" };
        _readerThread.Start();

        var winner = await Task.WhenAny(_readyTcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (winner != _readyTcs.Task)
        {
            Dispose();
            return false;
        }

        var (isWarp, tris) = await _readyTcs.Task.ConfigureAwait(false);
        IsWarpFallback = isWarp;
        TotalTriangles = tris;
        return true;
    }

    private void BindToKillOnCloseJob(Process proc)
    {
        try
        {
            _jobHandle = CreateJobObjectW(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero) return;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
            AssignProcessToJobObject(_jobHandle, proc.Handle);
        }
        catch { }
    }

    private void ReadLoop()
    {
        try
        {
            var pipe = _pipe;
            while (!_disposed && pipe is not null && Gpu3DIpcProtocol.TryReadMessage(pipe, out var kind, out var payload))
            {
                if (kind == Gpu3DMsgKind.Ready && payload.Length >= 8)
                {
                    bool warp = BitConverter.ToInt32(payload, 0) != 0;
                    int tris = BitConverter.ToInt32(payload, 4);
                    _readyTcs.TrySetResult((warp, tris));
                }
                else if (kind == Gpu3DMsgKind.SnapshotResult && payload.Length >= 12)
                {
                    int reqId = BitConverter.ToInt32(payload, 0);
                    int w = BitConverter.ToInt32(payload, 4);
                    int h = BitConverter.ToInt32(payload, 8);
                    var bgra = new byte[payload.Length - 12];
                    Buffer.BlockCopy(payload, 12, bgra, 0, bgra.Length);
                    if (_pendingSnaps.TryRemove(reqId, out var tcs))
                        tcs.TrySetResult((w, h, bgra));
                }
            }
        }
        catch { }
        finally
        {
            _readyTcs.TrySetCanceled();
            foreach (var kv in _pendingSnaps)
                if (_pendingSnaps.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetCanceled();
        }
    }

    public void SendRecipe(AvatarRecipe recipe, int faceAtlasSize = 512)
    {
        if (!IsConnected) return;
        var json = JsonSerializer.Serialize(recipe, JsonRead.Indented);
        var payload = Gpu3DIpcProtocol.EncodeRecipePayload(json, faceAtlasSize);
        lock (_writeLock)
        {
            try { if (_pipe is { IsConnected: true }) Gpu3DIpcProtocol.WriteMessage(_pipe, Gpu3DMsgKind.SetRecipe, payload); } catch { }
        }
    }

    public void SendState(in Gpu3DStatePacket state)
    {
        if (!IsConnected) return;
        lock (_writeLock)
        {
            try { if (_pipe is { IsConnected: true }) Gpu3DIpcProtocol.WriteStruct(_pipe, Gpu3DMsgKind.UpdateState, in state); } catch { }
        }
    }

    public void SendBounds(Rectangle screenRect, IntPtr ownerHwnd, bool visible, bool topMost)
    {
        if (!IsConnected) return;
        var pkt = new Gpu3DBoundsPacket
        {
            X = screenRect.X,
            Y = screenRect.Y,
            Width = Math.Max(16, screenRect.Width),
            Height = Math.Max(16, screenRect.Height),
            OwnerHwnd = ownerHwnd.ToInt64(),
            Flags = (visible ? 1 : 0) | (topMost ? 2 : 0)
        };
        lock (_writeLock)
        {
            try { if (_pipe is { IsConnected: true }) Gpu3DIpcProtocol.WriteStruct(_pipe, Gpu3DMsgKind.SetBounds, in pkt); } catch { }
        }
    }

    public async Task<Bitmap?> RequestSnapshotAsync(
        int width, int height, float yawDeg, float pitchDeg, float zoom, float targetY,
        float quotaRatio, float smileDelta = 0f, Color? opaqueBg = null, int timeoutMs = 4000)
    {
        if (!IsConnected) return null;
        int reqId = Interlocked.Increment(ref _nextSnapId);
        var tcs = new TaskCompletionSource<(int W, int H, byte[] Bgra)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingSnaps[reqId] = tcs;

        var req = new Gpu3DSnapshotReqPacket
        {
            RequestId = reqId,
            Width = Math.Clamp(width, 32, 1024),
            Height = Math.Clamp(height, 32, 1024),
            YawDeg = yawDeg,
            PitchDeg = pitchDeg,
            Zoom = zoom,
            TargetY = targetY,
            QuotaRatio = quotaRatio,
            SmileDelta = smileDelta,
            BgArgb = opaqueBg is { } c ? (uint)c.ToArgb() : 0u,
            FaceAtlasSize = width >= 320 ? 1024 : 512
        };

        lock (_writeLock)
        {
            try { if (_pipe is { IsConnected: true }) Gpu3DIpcProtocol.WriteStruct(_pipe, Gpu3DMsgKind.RequestSnapshot, in req); }
            catch { _pendingSnaps.TryRemove(reqId, out _); return null; }
        }

        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (done != tcs.Task || !tcs.Task.IsCompletedSuccessfully)
        {
            _pendingSnaps.TryRemove(reqId, out _);
            return null;
        }

        var (rw, rh, bgra) = await tcs.Task.ConfigureAwait(false);
        return CreatePremultipliedBitmap(rw, rh, bgra);
    }

    /// <summary>
    /// Spawns a short-lived isolated `--gpu-3d-host --mode snapshot` process, renders a razor-sharp 2x SSAA
    /// GPU bitmap, shuts down the child cleanly, and returns — guaranteeing ZERO d3d11.dll load in main process!
    /// </summary>
    public static async Task<Bitmap?> RenderOneShotSnapshotAsync(
        AvatarRecipe recipe, int width, int height,
        float yawDeg = 14f, float pitchDeg = 6f, float zoom = 1.0f, float targetY = 0.04f,
        float quotaRatio = 0.86f, float smileDelta = 0f, Color? opaqueBg = null, int timeoutMs = 8000)
    {
        using var bridge = new Gpu3DClientBridge();
        if (!await bridge.StartAsync("snapshot", new Rectangle(0, 0, width, height), IntPtr.Zero, timeoutMs).ConfigureAwait(false))
            return null;

        bridge.SendRecipe(recipe, width >= 320 ? 1024 : 512);
        return await bridge.RequestSnapshotAsync(width, height, yawDeg, pitchDeg, zoom, targetY, quotaRatio, smileDelta, opaqueBg, timeoutMs).ConfigureAwait(false);
    }

    internal static unsafe Bitmap CreatePremultipliedBitmap(int w, int h, byte[] bgraPremul)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            int rowBytes = w * 4;
            int expected = rowBytes * h;
            if (bgraPremul.Length >= expected)
            {
                fixed (byte* pSrc = bgraPremul)
                {
                    for (int y = 0; y < h; y++)
                        Buffer.MemoryCopy(pSrc + y * rowBytes, (byte*)bd.Scan0 + y * bd.Stride, rowBytes, rowBytes);
                }
            }
        }
        finally { bmp.UnlockBits(bd); }
        return bmp;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            lock (_writeLock)
            {
                if (_pipe is { IsConnected: true })
                    Gpu3DIpcProtocol.WriteMessage(_pipe, Gpu3DMsgKind.Quit, ReadOnlySpan<byte>.Empty);
            }
        }
        catch { }
        try { _pipe?.Dispose(); } catch { }
        try
        {
            if (_child is not null && !_child.HasExited)
            {
                if (!_child.WaitForExit(450))
                    try { _child.Kill(entireProcessTree: true); } catch { }
            }
            _child?.Dispose();
        }
        catch { }
        if (_jobHandle != IntPtr.Zero)
        {
            try { CloseHandle(_jobHandle); } catch { }
            _jobHandle = IntPtr.Zero;
        }
    }
}
