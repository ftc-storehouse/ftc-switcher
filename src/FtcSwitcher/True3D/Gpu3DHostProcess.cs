using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FtcSwitcher.True3D;

/// <summary>
/// Isolated hardware Direct3D 11 + DirectComposition child process entry point (`FtcSwitcher.exe --gpu-3d-host`).
/// Runs completely outside the main tray process so the main process NEVER loads d3d11.dll / dxgi.dll / dcomp.dll
/// and keeps idle Working Set strictly under 10 MB!
/// Supports:
/// - `snapshot`: headless offscreen one-shot 2x SSAA renderer (exits immediately after sending BGRA bytes!)
/// - `studio`:   hardware DirectComposition viewport owned by StyleStudioForm (240-300Hz when sculpting/orbiting, 0% CPU when still)
/// - `orb`:      hardware DirectComposition topmost transparent click-through overlay over ModeBadgeForm during 360° spin!
/// </summary>
internal static class Gpu3DHostProcess
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint SWP_NOZORDER = 0x0004;
    private const int GWLP_HWNDPARENT = -8;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long pDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    private sealed class DirectCompHostWindow : NativeWindow, IDisposable
    {
        public DirectCompHostWindow(int x, int y, int w, int h, IntPtr ownerHwnd, bool topMost)
        {
            var cp = new CreateParams
            {
                Caption = "FtcSwitcherGpu3DHost",
                X = x,
                Y = y,
                Width = Math.Max(16, w),
                Height = Math.Max(16, h),
                Style = WS_POPUP | WS_VISIBLE,
                ExStyle = WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | (topMost ? WS_EX_TOPMOST : 0)
            };
            CreateHandle(cp);
            try
            {
                int ncDisabled = 1, noRound = 1, noBorder = unchecked((int)0xFFFFFFFE);
                _ = DwmSetWindowAttribute(Handle, 2, ref ncDisabled, sizeof(int));
                _ = DwmSetWindowAttribute(Handle, 33, ref noRound, sizeof(int));
                _ = DwmSetWindowAttribute(Handle, 34, ref noBorder, sizeof(int));
            }
            catch { }
            if (!topMost && ownerHwnd != IntPtr.Zero)
                SetWindowLongPtr64(Handle, GWLP_HWNDPARENT, ownerHwnd);
        }

        public void UpdateBounds(int x, int y, int w, int h, IntPtr ownerHwnd, bool visible, bool topMost)
        {
            if (Handle == IntPtr.Zero) return;
            if (!topMost && ownerHwnd != IntPtr.Zero)
                SetWindowLongPtr64(Handle, GWLP_HWNDPARENT, ownerHwnd);
            uint flags = SWP_NOACTIVATE | (visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW);
            if (!topMost) flags |= SWP_NOZORDER;
            SetWindowPos(Handle, topMost ? HWND_TOPMOST : HWND_NOTOPMOST, x, y, Math.Max(16, w), Math.Max(16, h), flags);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x0084;
            const int WM_MOUSEACTIVATE = 0x0021;
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = new IntPtr(-1); // HTTRANSPARENT: 100% click-through to WinForms parent!
                return;
            }
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(3); // MA_NOACTIVATE
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    public static int Run(string[] args)
    {
        string pipeName = string.Empty;
        string mode = "snapshot";
        int parentPid = 0;
        int initW = 240, initH = 240, initX = -32000, initY = -32000;
        long ownerHwndVal = 0;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            if (a == "--pipe") pipeName = Next() ?? string.Empty;
            else if (a == "--mode") mode = (Next() ?? "snapshot").ToLowerInvariant();
            else if (a == "--parent-pid" && int.TryParse(Next(), out var pid)) parentPid = pid;
            else if (a == "--width" && int.TryParse(Next(), out var w)) initW = Math.Clamp(w, 32, 2048);
            else if (a == "--height" && int.TryParse(Next(), out var h)) initH = Math.Clamp(h, 32, 2048);
            else if (a == "--x" && int.TryParse(Next(), out var x)) initX = x;
            else if (a == "--y" && int.TryParse(Next(), out var y)) initY = y;
            else if (a == "--owner" && long.TryParse(Next(), out var ow)) ownerHwndVal = ow;
        }

        if (string.IsNullOrWhiteSpace(pipeName)) return 2;

        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect(5000);
        }
        catch
        {
            return 3;
        }

        if (mode == "snapshot")
            return RunSnapshotMode(pipe, initW, initH);

        return RunInteractiveMode(pipe, mode, parentPid, initX, initY, initW, initH, new IntPtr(ownerHwndVal));
    }

    private static int RunSnapshotMode(NamedPipeClientStream pipe, int initW, int initH)
    {
        using var renderer = new D3D11SceneRenderer(initW, initH, IntPtr.Zero);
        var defaultRecipe = True3DCatalog.BuildPresets()[0];
        bool sceneInitialized = false;
        Gpu3DIpcProtocol.WriteMessage(pipe, Gpu3DMsgKind.Ready, Gpu3DIpcProtocol.EncodeReadyPayload(renderer.IsWarpFallback, renderer.TotalTriangles));

        while (Gpu3DIpcProtocol.TryReadMessage(pipe, out var kind, out var payload))
        {
            if (kind == Gpu3DMsgKind.Quit) break;
            if (kind == Gpu3DMsgKind.SetRecipe)
            {
                var (json, atlas) = Gpu3DIpcProtocol.DecodeRecipePayload(payload);
                var rec = JsonSerializer.Deserialize<AvatarRecipe>(json, JsonRead.Indented) ?? defaultRecipe;
                renderer.UpdateScene(rec, atlas);
                sceneInitialized = true;
            }
            else if (kind == Gpu3DMsgKind.RequestSnapshot && payload.Length >= Marshal.SizeOf<Gpu3DSnapshotReqPacket>())
            {
                if (!sceneInitialized)
                {
                    renderer.UpdateScene(defaultRecipe, 512);
                    sceneInitialized = true;
                }
                var req = MemoryMarshal.Read<Gpu3DSnapshotReqPacket>(payload);
                int w = Math.Clamp(req.Width, 32, 1024);
                int h = Math.Clamp(req.Height, 32, 1024);
                if (renderer.Width != w || renderer.Height != h)
                    renderer.Resize(w, h);
                Color? bg = req.BgArgb != 0 ? Color.FromArgb((int)req.BgArgb) : null;
                var cam = new True3DCameraState(req.YawDeg, req.PitchDeg, req.Zoom <= 0.1f ? 1f : req.Zoom, req.TargetY, 0.4f, 0f, 0f, 0f, 0f, req.QuotaRatio, false, 0f, 0f, 0f, 0f, req.SmileDelta);
                renderer.RenderFrame(cam, bg, presentToSwapChain: false);
                var bgra = renderer.ReadOffscreenBgraPremultiplied();
                Gpu3DIpcProtocol.WriteMessage(pipe, Gpu3DMsgKind.SnapshotResult, Gpu3DIpcProtocol.EncodeSnapshotResult(req.RequestId, w, h, bgra));
            }
        }
        return 0;
    }

    private static int RunInteractiveMode(NamedPipeClientStream pipe, string mode, int parentPid, int initX, int initY, int initW, int initH, IntPtr ownerHwnd)
    {
        bool isOrb = mode == "orb";
        using var hostWin = new DirectCompHostWindow(initX, initY, initW, initH, ownerHwnd, topMost: isOrb);
        using var renderer = new D3D11SceneRenderer(initW, initH, hostWin.Handle);

        var currentRecipe = True3DCatalog.BuildPresets()[0];
        renderer.UpdateScene(currentRecipe, isOrb ? 512 : 1024);

        var pipeWriteLock = new object();
        void SendReply(Gpu3DMsgKind k, byte[] p)
        {
            lock (pipeWriteLock)
            {
                try { Gpu3DIpcProtocol.WriteMessage(pipe, k, p); } catch { }
            }
        }

        SendReply(Gpu3DMsgKind.Ready, Gpu3DIpcProtocol.EncodeReadyPayload(renderer.IsWarpFallback, renderer.TotalTriangles));

        // Thread-safe command queues from pipe reader -> render/UI thread
        var pendingRecipes = new ConcurrentQueue<(string Json, int Atlas)>();
        var pendingBounds = new ConcurrentQueue<Gpu3DBoundsPacket>();
        var pendingSnaps = new ConcurrentQueue<Gpu3DSnapshotReqPacket>();
        var stateLock = new object();
        var latestState = new Gpu3DStatePacket { Zoom = 1f, TargetY = 0.04f, QuotaRatio = 0.86f, Flags = 4 }; // Visible
        long stateDirty = 1;
        int quitRequested = 0;

        // Dedicated background pipe reader thread so render loop & Win32 message pump NEVER block!
        var wakeEvent = new AutoResetEvent(false);
        var readerThread = new Thread(() =>
        {
            try
            {
                while (Volatile.Read(ref quitRequested) == 0 && Gpu3DIpcProtocol.TryReadMessage(pipe, out var kind, out var payload))
                {
                    switch (kind)
                    {
                        case Gpu3DMsgKind.SetRecipe:
                            pendingRecipes.Enqueue(Gpu3DIpcProtocol.DecodeRecipePayload(payload));
                            Interlocked.Exchange(ref stateDirty, 1);
                            wakeEvent.Set();
                            break;
                        case Gpu3DMsgKind.UpdateState when payload.Length >= Marshal.SizeOf<Gpu3DStatePacket>():
                            var st = MemoryMarshal.Read<Gpu3DStatePacket>(payload);
                            lock (stateLock) latestState = st;
                            Interlocked.Exchange(ref stateDirty, 1);
                            wakeEvent.Set();
                            break;
                        case Gpu3DMsgKind.SetBounds when payload.Length >= Marshal.SizeOf<Gpu3DBoundsPacket>():
                            pendingBounds.Enqueue(MemoryMarshal.Read<Gpu3DBoundsPacket>(payload));
                            Interlocked.Exchange(ref stateDirty, 1);
                            wakeEvent.Set();
                            break;
                        case Gpu3DMsgKind.RequestSnapshot when payload.Length >= Marshal.SizeOf<Gpu3DSnapshotReqPacket>():
                            pendingSnaps.Enqueue(MemoryMarshal.Read<Gpu3DSnapshotReqPacket>(payload));
                            wakeEvent.Set();
                            break;
                        case Gpu3DMsgKind.Quit:
                            Volatile.Write(ref quitRequested, 1);
                            wakeEvent.Set();
                            return;
                    }
                }
            }
            catch { }
            finally
            {
                Volatile.Write(ref quitRequested, 1);
                wakeEvent.Set();
            }
        })
        { IsBackground = true, Name = "Gpu3DHostPipeReader" };
        readerThread.Start();

        // High-resolution Waitable Timer (CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2) for genuine 240-300Hz smoothness!
        IntPtr hiResTimer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x00000002, 0x1F0003);
        var sw = Stopwatch.StartNew();
        long lastParentCheckMs = 0;
        float lastAppliedSmileDelta = 0f;
        float lastAppliedBlinkT = 0f;

        try
        {
            while (Volatile.Read(ref quitRequested) == 0)
            {
                Application.DoEvents();

                // Watchdog: exit cleanly if parent process disappeared
                long nowMs = sw.ElapsedMilliseconds;
                if (parentPid > 0 && nowMs - lastParentCheckMs >= 600)
                {
                    lastParentCheckMs = nowMs;
                    if (!IsProcessAlive(parentPid)) break;
                }

                // 1. Apply latest recipe (coalesce rapid slider edits!)
                (string Json, int Atlas)? latestRec = null;
                while (pendingRecipes.TryDequeue(out var r)) latestRec = r;
                if (latestRec is { } lr)
                {
                    var parsed = JsonSerializer.Deserialize<AvatarRecipe>(lr.Json, JsonRead.Indented);
                    if (parsed is not null)
                    {
                        currentRecipe = parsed;
                        renderer.UpdateScene(currentRecipe, lr.Atlas, lastAppliedBlinkT, 0f, 0f, lastAppliedSmileDelta);
                        Interlocked.Exchange(ref stateDirty, 1);
                    }
                }

                // 2. Apply latest bounds / visibility / owner
                Gpu3DBoundsPacket? latestB = null;
                while (pendingBounds.TryDequeue(out var b)) latestB = b;
                if (latestB is { } lb)
                {
                    bool vis = (lb.Flags & 1) != 0;
                    bool top = (lb.Flags & 2) != 0;
                    int nw = Math.Clamp(lb.Width, 16, 2048);
                    int nh = Math.Clamp(lb.Height, 16, 2048);
                    hostWin.UpdateBounds(lb.X, lb.Y, nw, nh, new IntPtr(lb.OwnerHwnd), vis, top);
                    if (nw != renderer.Width || nh != renderer.Height)
                        renderer.Resize(nw, nh);
                    Interlocked.Exchange(ref stateDirty, 1);
                }

                // 3. Process any snapshot capture requests (e.g., orb settling back to static 2x SSAA bitmap!)
                while (pendingSnaps.TryDequeue(out var sreq))
                {
                    int origW = renderer.Width, origH = renderer.Height;
                    int rw = Math.Clamp(sreq.Width, 32, 1024);
                    int rh = Math.Clamp(sreq.Height, 32, 1024);
                    if (rw != origW || rh != origH) renderer.Resize(rw, rh);
                    Color? sbg = sreq.BgArgb != 0 ? Color.FromArgb((int)sreq.BgArgb) : null;
                    var scam = new True3DCameraState(sreq.YawDeg, sreq.PitchDeg, sreq.Zoom <= 0.1f ? 1f : sreq.Zoom, sreq.TargetY,
                        (float)sw.Elapsed.TotalSeconds, 0f, 0f, 0f, 0f, sreq.QuotaRatio, false, 0f, 0f, 0f, 0f, sreq.SmileDelta);
                    renderer.RenderFrame(scam, sbg, presentToSwapChain: false);
                    var bgra = renderer.ReadOffscreenBgraPremultiplied();
                    if (rw != origW || rh != origH) renderer.Resize(origW, origH);
                    SendReply(Gpu3DMsgKind.SnapshotResult, Gpu3DIpcProtocol.EncodeSnapshotResult(sreq.RequestId, rw, rh, bgra));
                    Interlocked.Exchange(ref stateDirty, 1);
                }

                // 4. Snapshot latest camera & companion animation state
                Gpu3DStatePacket st;
                lock (stateLock) st = latestState;

                bool visible = (st.Flags & 4) != 0;
                bool isThinking = (st.Flags & 1) != 0;
                bool autoSpin = (st.Flags & 2) != 0;
                bool activeMotion = (st.Flags & 8) != 0 || autoSpin || isThinking;
                bool dirty = Interlocked.Exchange(ref stateDirty, 0) != 0;

                if (visible && (dirty || activeMotion))
                {
                    float tSec = (float)sw.Elapsed.TotalSeconds;
                    // Rebuild face atlas / BlendShapes only when blink or companion expression delta meaningfully changes
                    if (MathF.Abs(st.SmileDelta - lastAppliedSmileDelta) > 1.2f || MathF.Abs(st.BlinkT - lastAppliedBlinkT) > 0.08f)
                    {
                        lastAppliedSmileDelta = st.SmileDelta;
                        lastAppliedBlinkT = st.BlinkT;
                        if (renderer.ActiveExternalModel is not null)
                            renderer.UpdateExternalExpressionsOnly(st.BlinkT, st.SmileDelta);
                        else
                            renderer.UpdateScene(currentRecipe, isOrb ? 512 : 1024, st.BlinkT, st.GazeX, st.GazeY, st.SmileDelta);
                    }

                    Color? bg = st.BgArgb != 0 ? Color.FromArgb((int)st.BgArgb) : null;
                    float wingFlap = st.WingFlap + MathF.Sin(tSec * (isThinking ? 5.2f : 2.2f)) * (isThinking ? 1.0f : 0.42f);
                    float hover = st.HoverBounce + MathF.Sin(tSec * 2.0f) * 0.014f;
                    var cam = new True3DCameraState(
                        st.YawDeg, st.PitchDeg, st.Zoom <= 0.1f ? 1f : st.Zoom, st.TargetY,
                        tSec, st.SwayX, st.SwayZ, wingFlap, hover,
                        st.QuotaRatio, isThinking, st.EnergyPulse, st.BlinkT, st.GazeX, st.GazeY, st.SmileDelta);
                    renderer.WaitForFrameLatencySlot(16);
                    renderer.RenderFrame(cam, bg, presentToSwapChain: true, presentSyncInterval: 1);
                }

                // 5. Adaptive pacing: VSync-locked during motion (zero busy spin), wake instantly on idle!
                if (!visible)
                {
                    wakeEvent.WaitOne(80);
                }
                else if (!(activeMotion || dirty))
                {
                    // Completely still: sleep on event (near-zero CPU, wakes instantly on mouse move / slider!)
                    wakeEvent.WaitOne(33);
                }
            }
        }
        finally
        {
            if (hiResTimer != IntPtr.Zero) CloseHandle(hiResTimer);
            wakeEvent.Dispose();
        }

        return 0;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }
}
