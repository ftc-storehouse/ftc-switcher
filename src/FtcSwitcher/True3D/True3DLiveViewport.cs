using System.Diagnostics;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

/// <summary>
/// Zero-IPC, in-process dedicated-GPU-thread Direct3D 11 + DirectComposition live viewport engine.
/// Powers:
/// - Locked display VSync (100~360Hz) 360° drag/orbit with 1-frame waitable swapchain latency
/// - Full VRM 128-bone GPU Skeletal Animation (.vrma / .vmd / .bvh + 20 built-in living &amp; combat actions)
/// - LookAt Cursor IK, SpringBone hair/skirt physics, Drag pendulum inertia, 3D Summoned Weapons,
///   Blade Ribbon Trails, Super-Mode Awakening Aura, Zero-VRAM Afterimages/Shadow Clones
/// - Live Desktop Ambient GI sync, WASAPI Music Beat pulse, Window-Edge Contact Shadow
/// - 64x64 GPU Alpha Silhouette Hit-Test mask (&lt;0.001ms pixel-exact click-through!)
/// - Thread-safe shared D3D11 device hook so fullscreen DesktopVfxStage launches in &lt;8ms with zero stalls!
/// </summary>
internal sealed partial class True3DLiveViewport : IDisposable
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
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr BeginDeferWindowPos(int nNumWindows);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    private sealed class InProcessOrbHostWindow : NativeWindow, IDisposable
    {
        public InProcessOrbHostWindow(Rectangle bounds, IntPtr ownerAboveHwnd)
        {
            var cp = new CreateParams
            {
                Caption = "FtcSwitcherTrue3DOrb",
                X = bounds.X,
                Y = bounds.Y,
                Width = Math.Max(32, bounds.Width),
                Height = Math.Max(32, bounds.Height),
                Style = WS_POPUP | WS_VISIBLE,
                ExStyle = WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST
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
            if (ownerAboveHwnd != IntPtr.Zero)
                SetWindowPos(Handle, ownerAboveHwnd, bounds.X, bounds.Y, Math.Max(32, bounds.Width), Math.Max(32, bounds.Height), SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x0084;
            const int WM_MOUSEACTIVATE = 0x0021;
            if (m.Msg == WM_NCHITTEST) { m.Result = new IntPtr(-1); return; }
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = new IntPtr(3); return; }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    private readonly IntPtr _targetHwnd;
    private readonly InProcessOrbHostWindow? _ownedOrbWindow;
    private readonly bool _isOrbMode;
    private readonly AutoResetEvent _wakeEvent = new(false);
    private readonly ManualResetEventSlim _firstFrameReady = new(false);
    private readonly object _stateGate = new();
    private readonly Queue<Action<True3DSkeletonAnimator>> _animCommands = new();
    private readonly Thread _renderThread;

    // Coalesced camera & interaction state
    private float _targetYaw;
    private float _targetPitch;
    private float _targetZoom = 1.0f;
    private float _curYaw;
    private float _curPitch;
    private float _curZoom = 1.0f;
    private float _yawVel;
    private float _pitchVel;
    private float _targetY = 0.06f;
    private float _quotaRatio = 0.86f;
    private float _smileBounce;
    private float _externalSmileDelta;
    private float _energyPulse;
    private bool _isDragging;
    private bool _autoSpin;
    private bool _autoRecenter;
    private bool _isAiThinking;
    private bool _visible = true;
    private Color? _opaqueBg;

    // V4 Living Companion, Ambient GI, Music/Typing Pulse & Fullscreen Auto-Yield State
    private Vector3 _desktopGiLinear;
    private float _desktopGiStrength;
    private bool _desktopGiEnabled = true;
    private float _musicBeatPulse;
    private float _typingEnergy;
    private float _contactShadowAlpha;
    private float _lookX, _lookY;
    private bool _lookAtEnabled = true;
    private bool _springPhysicsEnabled = true;
    private bool _fullscreenYieldEnabled = true;
    private float _zeroClipOrbZoom = 0.66f;
    private bool _zeroClipLockedZoom;

    // Optional single-thread shared-device tick callback for Fullscreen DesktopVfxStage (<8ms launch, zero D3D11 lock contention!)
    private Action<IntPtr, IntPtr, IntPtr, float>? _sharedVfxTickCallback;

    // Reference to live renderer for lock-free 64x64 Alpha Hit-Test read
    private volatile D3D11SceneRenderer? _liveRendererRef;

    // Pending resize / recipe / snapshot requests
    private int _reqWidth;
    private int _reqHeight;
    private AvatarRecipe? _pendingRecipe;
    private Action<float, float>? _onInertiaSettled;
    private bool _notifySettlePending;
    private TaskCompletionSource<Bitmap?>? _pendingSnapTcs;
    private (int W, int H, Color? Bg) _pendingSnapSpec;

    private volatile bool _stopRequested;
    private volatile bool _disposed;
    private volatile bool _ready;
    private volatile int _totalTriangles;
    private volatile bool _isWarp;
    private double _lastFrameMs;

    public bool IsReady => _ready && !_disposed;
    public bool IsWarpFallback => _isWarp;
    public int TotalTriangles => _totalTriangles;
    public double LastFrameMs => Volatile.Read(ref _lastFrameMs);
    public IntPtr HostHwnd => _targetHwnd;
    public float ZeroClipOrbZoom { get { lock (_stateGate) return _zeroClipOrbZoom; } }
    public float SeatAnchorV => _liveRendererRef?.SeatAnchorV ?? 0.58f;
    public float HeadTopV => _liveRendererRef?.HeadTopV ?? 0.14f;

    private True3DLiveViewport(IntPtr targetHwnd, InProcessOrbHostWindow? ownedOrbWin, int width, int height, AvatarRecipe initialRecipe, bool isOrbMode)
    {
        _targetHwnd = targetHwnd;
        _ownedOrbWindow = ownedOrbWin;
        _isOrbMode = isOrbMode;
        _zeroClipLockedZoom = isOrbMode;
        _reqWidth = Math.Clamp(width, 32, 2048);
        _reqHeight = Math.Clamp(height, 32, 2048);

        var rec = initialRecipe.Clone();
        _pendingRecipe = rec;
        float initYaw = rec.True3D?.SavedYawDeg ?? 14f;
        float initPitch = rec.True3D?.SavedPitchDeg ?? 5f;
        _targetYaw = _curYaw = initYaw;
        _targetPitch = _curPitch = initPitch;
        _targetZoom = _curZoom = isOrbMode ? 0.66f : 1.0f;
        _targetY = isOrbMode ? 0.04f : 0.06f;
        _autoRecenter = isOrbMode && rec.True3D?.AutoRecenterAfterDrag == true;
        _lookAtEnabled = rec.True3D?.GazeFollowCursor ?? true;
        _springPhysicsEnabled = rec.True3D?.HairPhysicsEnabled ?? true;

        _renderThread = new Thread(RenderLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = isOrbMode ? "True3DOrbGpuLoop" : "True3DStudioGpuLoop"
        };
        _renderThread.Start();
    }

    public static True3DLiveViewport CreateForChildControl(Control childHost, AvatarRecipe initialRecipe)
    {
        if (!childHost.IsHandleCreated) childHost.CreateControl();
        return new True3DLiveViewport(childHost.Handle, null, childHost.ClientSize.Width, childHost.ClientSize.Height, initialRecipe, isOrbMode: false);
    }

    public static True3DLiveViewport CreateForDesktopOrb(IntPtr ownerBadgeHwnd, Rectangle screenBounds, AvatarRecipe initialRecipe)
    {
        var win = new InProcessOrbHostWindow(screenBounds, ownerBadgeHwnd);
        return new True3DLiveViewport(win.Handle, win, screenBounds.Width, screenBounds.Height, initialRecipe, isOrbMode: true);
    }

    public bool WaitUntilReady(int timeoutMs = 4000) => _firstFrameReady.Wait(timeoutMs);

    public bool HitTestNormalizedAlpha(float u, float v)
    {
        var r = _liveRendererRef;
        return r is null || r.HitTestNormalizedAlpha(u, v);
    }

    public void SyncOrbWindowWithOwner(IntPtr ownerBadgeHwnd, Rectangle bounds, bool visible)
    {
        if (_disposed || _ownedOrbWindow is null || _ownedOrbWindow.Handle == IntPtr.Zero) return;
        int w = Math.Max(32, bounds.Width);
        int h = Math.Max(32, bounds.Height);
        uint visFlag = visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW;

        IntPtr hdwp = BeginDeferWindowPos(2);
        if (hdwp != IntPtr.Zero)
        {
            hdwp = DeferWindowPos(hdwp, ownerBadgeHwnd, HWND_TOPMOST, bounds.X, bounds.Y, w, h, SWP_NOACTIVATE | visFlag);
            if (hdwp != IntPtr.Zero)
                hdwp = DeferWindowPos(hdwp, _ownedOrbWindow.Handle, ownerBadgeHwnd, bounds.X, bounds.Y, w, h, SWP_NOACTIVATE | visFlag);
            if (hdwp != IntPtr.Zero)
                EndDeferWindowPos(hdwp);
        }
        else
        {
            SetWindowPos(_ownedOrbWindow.Handle, ownerBadgeHwnd, bounds.X, bounds.Y, w, h, SWP_NOACTIVATE | visFlag);
        }

        SetVisibilityAndSize(visible, w, h);
    }

    public void SyncOrbBoundsOnly(IntPtr ownerBadgeHwnd, Rectangle bounds, bool visible)
    {
        if (_disposed || _ownedOrbWindow is null || _ownedOrbWindow.Handle == IntPtr.Zero) return;
        int w = Math.Max(32, bounds.Width);
        int h = Math.Max(32, bounds.Height);
        SetWindowPos(_ownedOrbWindow.Handle, ownerBadgeHwnd, bounds.X, bounds.Y, w, h,
            SWP_NOACTIVATE | (visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW));
        SetVisibilityAndSize(visible, w, h);
    }

    public void SetVisibilityAndSize(bool visible, int width, int height)
    {
        if (_disposed) return;
        bool changed = false;
        lock (_stateGate)
        {
            if (_visible != visible) { _visible = visible; changed = true; }
            int nw = Math.Clamp(width, 32, 2048);
            int nh = Math.Clamp(height, 32, 2048);
            if (_reqWidth != nw || _reqHeight != nh) { _reqWidth = nw; _reqHeight = nh; changed = true; }
        }
        if (changed) _wakeEvent.Set();
    }

    public void SetRecipe(AvatarRecipe recipe)
    {
        if (_disposed) return;
        var clone = recipe.Clone();
        Interlocked.Exchange(ref _pendingRecipe, clone);
        lock (_stateGate)
        {
            _autoRecenter = _isOrbMode && clone.True3D?.AutoRecenterAfterDrag == true;
            _lookAtEnabled = clone.True3D?.GazeFollowCursor ?? true;
            _springPhysicsEnabled = clone.True3D?.HairPhysicsEnabled ?? true;
        }
        _wakeEvent.Set();
    }

    public void BeginOrbitDrag()
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _isDragging = true;
            _autoSpin = false;
            _yawVel = 0f;
            _pitchVel = 0f;
            _notifySettlePending = false;
        }
        _wakeEvent.Set();
    }

    public void AddOrbitDragDelta(float deltaYawDeg, float deltaPitchDeg, float velYawDegPerSec, float velPitchDegPerSec)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _targetYaw = WrapAngle180(_targetYaw + deltaYawDeg);
            _targetPitch = Math.Clamp(_targetPitch + deltaPitchDeg, -55f, 55f);
            _yawVel = _yawVel * 0.45f + Math.Clamp(velYawDegPerSec, -720f, 720f) * 0.55f;
            _pitchVel = _pitchVel * 0.45f + Math.Clamp(velPitchDegPerSec, -360f, 360f) * 0.55f;
        }
        _wakeEvent.Set();
    }

    public void EndOrbitDrag(Action<float, float>? onSettled = null)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _isDragging = false;
            _onInertiaSettled = onSettled;
            _notifySettlePending = onSettled is not null;
        }
        _wakeEvent.Set();
    }

    public void SnapOrbit(float yawDeg, float pitchDeg, float? zoom = null, float smileBounce = 0f)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _targetYaw = WrapAngle180(yawDeg);
            _targetPitch = Math.Clamp(pitchDeg, -55f, 55f);
            _yawVel = 0f;
            _pitchVel = 0f;
            if (zoom.HasValue && !_zeroClipLockedZoom) _targetZoom = Math.Clamp(zoom.Value, 0.36f, 2.2f);
            if (smileBounce > 0f) _smileBounce = MathF.Max(_smileBounce, smileBounce);
        }
        _wakeEvent.Set();
    }

    public void AddZoomDelta(float deltaZoom)
    {
        if (_disposed || _zeroClipLockedZoom) return;
        lock (_stateGate)
        {
            _targetZoom = Math.Clamp(_targetZoom + deltaZoom, 0.36f, 2.2f);
        }
        _wakeEvent.Set();
    }

    public void SetAutoSpin(bool enabled)
    {
        if (_disposed) return;
        lock (_stateGate) { _autoSpin = enabled; }
        _wakeEvent.Set();
    }

    public void SetCompanionMetrics(float quotaRatio, bool isAiThinking, float externalSmileDelta = 0f, float energyPulse = 0f)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _quotaRatio = Math.Clamp(quotaRatio, 0f, 1f);
            _isAiThinking = isAiThinking;
            _externalSmileDelta = externalSmileDelta;
            _energyPulse = energyPulse;
        }
        _wakeEvent.Set();
    }

    public void SetOpaqueBackdrop(Color? bg)
    {
        if (_disposed) return;
        lock (_stateGate) { _opaqueBg = bg; }
        _wakeEvent.Set();
    }

    // ==================== V4 Skeletal Action, Physics, GI, Audio & Shared VFX Controls ====================

    public void QueueAnimationCommand(Action<True3DSkeletonAnimator> cmd)
    {
        if (_disposed || cmd is null) return;
        lock (_stateGate)
        {
            _animCommands.Enqueue(cmd);
        }
        _wakeEvent.Set();
    }

    public void SetBaseActionById(string clipId, float fadeSec = 0.28f)
    {
        var clip = VrmaVmdMotionLoader.GetBuiltinOrDefault(clipId);
        QueueAnimationCommand(a => a.SetBaseClip(clip, fadeSec));
    }

    public void SetBaseAction(HumanoidMotionClip clip, float fadeSec = 0.28f) =>
        QueueAnimationCommand(a => a.SetBaseClip(clip, fadeSec));

    public void PlayOneShotActionById(string clipId, bool allowUpperMask = true)
    {
        var clip = VrmaVmdMotionLoader.GetBuiltinOrDefault(clipId);
        QueueAnimationCommand(a => a.PlayOneShotAction(clip, allowUpperMask));
    }

    public void PlayOneShotAction(HumanoidMotionClip clip, bool allowUpperMask = true) =>
        QueueAnimationCommand(a => a.PlayOneShotAction(clip, allowUpperMask));

    public void TriggerComboHit(SummonWeaponKind weapon, Vector3 auraColorLinear) =>
        QueueAnimationCommand(a => a.TriggerNextComboHit(weapon, auraColorLinear));

    public void TriggerSkillPerformance(
        HumanoidMotionClip clip, SummonWeaponKind weapon,
        Vector3 auraColorLinear, Vector3 weaponColorLinear,
        float impactNormTime = 0.38f, bool bulletTime = true, int ghostMode = 1) =>
        QueueAnimationCommand(a => a.TriggerSkillPerformance(clip, weapon, auraColorLinear, weaponColorLinear, impactNormTime, bulletTime, ghostMode));

    public void CancelActionsAndSkill() =>
        QueueAnimationCommand(a => {EndTake();a.CancelSkillAndActions();});

    public void RequestGpuMemoryTrim() =>
        QueueAnimationCommand(_ => _liveRendererRef?.TrimGpuMemory());

    public void SetCursorLookAt(float normX, float normY)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _lookX = Math.Clamp(normX, -1f, 1f);
            _lookY = Math.Clamp(normY, -1f, 1f);
        }
    }

    public void ApplyWindowDragImpulse(float velPxPerSecX, float velPxPerSecY, bool isDragging)
    {
        QueueAnimationCommand(a => a.ApplyDragImpulse(velPxPerSecX, velPxPerSecY, isDragging));
    }

    public void SetDesktopAmbientGi(Vector3 linearColor, float strength)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _desktopGiLinear = linearColor;
            _desktopGiStrength = Math.Clamp(strength, 0f, 1f);
        }
    }

    public void SetEnvironmentToggles(bool desktopGiEnabled, bool fullscreenYieldEnabled)
    {
        if (_disposed) return;
        lock (_stateGate)
        {
            _desktopGiEnabled = desktopGiEnabled;
            _fullscreenYieldEnabled = fullscreenYieldEnabled;
        }
    }

    public void SetMusicAndTypingPulse(float musicBeat01, float typingEnergy01)
    {
        if (_disposed) return;
        bool wake = musicBeat01 > 0.04f || typingEnergy01 > 0.04f;
        lock (_stateGate)
        {
            _musicBeatPulse = Math.Clamp(musicBeat01, 0f, 1f);
            _typingEnergy = Math.Clamp(typingEnergy01, 0f, 1f);
        }
        if (wake) _wakeEvent.Set();
    }

    public void SetContactShadow(float alpha)
    {
        if (_disposed) return;
        lock (_stateGate) { _contactShadowAlpha = Math.Clamp(alpha, 0f, 0.48f); }
        _wakeEvent.Set();
    }

    public void SetSharedVfxTickCallback(Action<IntPtr, IntPtr, IntPtr, float>? callback)
    {
        if (_disposed) return;
        lock (_stateGate) { _sharedVfxTickCallback = callback; }
        _wakeEvent.Set();
    }

    public (float YawDeg, float PitchDeg, float Zoom) GetCurrentAngles()
    {
        lock (_stateGate) return (_targetYaw, _targetPitch, _targetZoom);
    }

    public Task<Bitmap?> CaptureSnapshotAsync(int width, int height, Color? bg = null)
    {
        if (_disposed) return Task.FromResult<Bitmap?>(null);
        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateGate)
        {
            _pendingSnapTcs?.TrySetResult(null);
            _pendingSnapTcs = tcs;
            _pendingSnapSpec = (Math.Clamp(width, 64, 1024), Math.Clamp(height, 64, 1024), bg);
        }
        _wakeEvent.Set();
        return tcs.Task;
    }

    private void RenderLoop()
    {
        D3D11SceneRenderer? renderer = null;
        try
        {
            int initW, initH;
            lock (_stateGate) { initW = _reqWidth; initH = _reqHeight; }

            renderer = new D3D11SceneRenderer(initW, initH, _targetHwnd);
            _liveRendererRef = renderer;
            _isWarp = renderer.IsWarpFallback;

            var firstRec = Interlocked.Exchange(ref _pendingRecipe, null);
            if (firstRec is not null)
                renderer.UpdateScene(firstRec, _isOrbMode ? 512 : 1024);
            SelectBase(renderer);

            lock (_stateGate)
            {
                _zeroClipOrbZoom = renderer.ZeroClipOrbZoom;
                if (_zeroClipLockedZoom) _targetZoom = _curZoom = _zeroClipOrbZoom;
            }

            _totalTriangles = renderer.TotalTriangles;
            _ready = true;

            var clock = Stopwatch.StartNew();
            double lastTickSec = clock.Elapsed.TotalSeconds;
            double nextBlinkSec = 3.2;
            double nextFullscreenCheckSec = 1.0;
            bool fullscreenYieldActive = false;
            float blinkPhase = -1f;
            float lastAppliedSmile = 0f, lastBrow = 0f, lastMouth = 0f;
            float lastAppliedBlink = 0f;
            bool firstDone = false;
            int maskCounter = 0;

            while (!_stopRequested)
            {
                bool vis;
                int reqW, reqH;
                TaskCompletionSource<Bitmap?>? snapTcs;
                (int W, int H, Color? Bg) snapSpec;
                Action<IntPtr, IntPtr, IntPtr, float>? vfxTick;
                List<Action<True3DSkeletonAnimator>>? pendingCmds = null;

                lock (_stateGate)
                {
                    vis = _visible;
                    reqW = _reqWidth;
                    reqH = _reqHeight;
                    snapTcs = _pendingSnapTcs;
                    snapSpec = _pendingSnapSpec;
                    _pendingSnapTcs = null;
                    vfxTick = _sharedVfxTickCallback;
                    if (_animCommands.Count > 0)
                    {
                        pendingCmds = new List<Action<True3DSkeletonAnimator>>(_animCommands.Count);
                        while (_animCommands.Count > 0) pendingCmds.Add(_animCommands.Dequeue());
                    }
                }

                var nextRec = Interlocked.Exchange(ref _pendingRecipe, null);
                if (nextRec is not null)
                {
                    EndTake();
                    renderer.UpdateScene(nextRec, _isOrbMode ? 512 : 1024, lastAppliedBlink, 0f, 0f, lastAppliedSmile < -100 ? 0 : lastAppliedSmile);
                    SelectBase(renderer);
                    _totalTriangles = renderer.TotalTriangles;
                    lock (_stateGate)
                    {
                        _zeroClipOrbZoom = renderer.ZeroClipOrbZoom;
                        if (_zeroClipLockedZoom) _targetZoom = _zeroClipOrbZoom;
                    }
                    maskCounter = 0; // force fresh 64x64 alpha mask after model/artifact change!
                    if (_isOrbMode && firstDone)
                    {
                        GlbVrmModelLoader.ClearModelCache();
                        renderer.TrimGpuMemory();
                        ProcessMemoryTrimmer.TrimIdleMemory(force: false, minCooldownMs: 3000);
                    }
                }

                if (reqW != renderer.Width || reqH != renderer.Height)
                {
                    renderer.Resize(reqW, reqH);
                    lock (_stateGate)
                    {
                        _zeroClipOrbZoom = renderer.ZeroClipOrbZoom;
                        if (_zeroClipLockedZoom) _targetZoom = _curZoom = _zeroClipOrbZoom;
                    }
                    maskCounter = 0;
                }

                if (pendingCmds is not null)
                {
                    for (int i = 0; i < pendingCmds.Count; i++)
                        pendingCmds[i](renderer.Animator);
                }

                if (snapTcs is not null)
                {
                    try
                    {
                        int origW = renderer.Width, origH = renderer.Height;
                        if (snapSpec.W != origW || snapSpec.H != origH) renderer.Resize(snapSpec.W, snapSpec.H);
                        float sy, sp, sz, sty, sq, ssm;
                        lock (_stateGate) { sy = _curYaw; sp = _curPitch; sz = _curZoom; sty = _targetY; sq = _quotaRatio; ssm = _smileBounce + _externalSmileDelta; }
                        var scam = new True3DCameraState(sy, sp, sz, sty, (float)clock.Elapsed.TotalSeconds, 0f, 0f, 0f, 0f, sq, false, 0f, 0f, 0f, 0f, ssm);
                        var bmp = renderer.RenderToBitmap(SmartCamera(renderer,scam,0), snapSpec.Bg);
                        if (snapSpec.W != origW || snapSpec.H != origH) renderer.Resize(origW, origH);
                        snapTcs.TrySetResult(bmp);
                    }
                    catch { snapTcs.TrySetResult(null); }
                }

                if (!vis || PerformanceStage.Covers(this))
                {
                    EndTake();
                    _wakeEvent.WaitOne(120);
                    lastTickSec = clock.Elapsed.TotalSeconds;
                    continue;
                }

                // Periodically check if user is in a fullscreen D3D game or presentation -> yield GPU gracefully!
                double preNow = clock.Elapsed.TotalSeconds;
                if (_isOrbMode && preNow >= nextFullscreenCheckSec)
                {
                    nextFullscreenCheckSec = preNow + 1.5;
                    bool yieldAllowed;
                    lock (_stateGate) yieldAllowed = _fullscreenYieldEnabled;
                    fullscreenYieldActive = yieldAllowed && WindowDockTracker.IsFullscreenAppBusy();
                }
                if (fullscreenYieldActive && vfxTick is null)
                {
                    EndTake();
                    _wakeEvent.WaitOne(120);
                    lastTickSec = clock.Elapsed.TotalSeconds;
                    continue;
                }

                renderer.WaitForFrameLatencySlot(16);

                double nowSec = clock.Elapsed.TotalSeconds;
                float dt = Math.Clamp((float)(nowSec - lastTickSec), 0.001f, 0.05f);
                lastTickSec = nowSec;
                if (RenderPerformance())
                {
                    lastAppliedSmile=-999;
                    if(!firstDone) {firstDone=true;_firstFrameReady.Set();}
                    continue;
                }

                // Natural blink scheduler
                float blinkT = 0f;
                if (blinkPhase >= 0f)
                {
                    blinkPhase += dt / 0.16f;
                    if (blinkPhase >= 1f) { blinkPhase = -1f; blinkT = 0f; }
                    else blinkT = MathF.Sin(blinkPhase * MathF.PI);
                }
                else if (nowSec >= nextBlinkSec)
                {
                    blinkPhase = 0f;
                    nextBlinkSec = nowSec + 3.4 + Random.Shared.NextDouble() * 2.8;
                }

                float renderYaw, renderPitch, renderZoom, renderTargetY, quota, smileTotal, swayX, swayZ, pulse;
                float giStr, musicPulse, typingEnergy, contactShadow, lookX, lookY;
                Vector3 giCol;
                bool thinking, activeHighRefresh, lookAtOn, springOn;
                Color? bg;
                Action<float, float>? settleCb = null;
                float settleYaw = 0f, settlePitch = 0f;

                lock (_stateGate)
                {
                    bool moving = _isDragging || _autoSpin || _isAiThinking || vfxTick is not null;

                    if (_autoSpin && !_isDragging)
                    {
                        _targetYaw = WrapAngle180(_targetYaw + 38f * dt);
                        moving = true;
                    }
                    else if (!_isDragging)
                    {
                        if (MathF.Abs(_yawVel) > 0.6f || MathF.Abs(_pitchVel) > 0.4f)
                        {
                            _targetYaw = WrapAngle180(_targetYaw + _yawVel * dt);
                            _targetPitch = Math.Clamp(_targetPitch + _pitchVel * dt, -55f, 55f);
                            float damp = MathF.Exp(-5.6f * dt);
                            _yawVel *= damp;
                            _pitchVel *= damp;
                            moving = true;
                        }
                        else
                        {
                            _yawVel = 0f;
                            _pitchVel = 0f;
                            if (_autoRecenter && (MathF.Abs(_targetYaw) > 0.4f || MathF.Abs(_targetPitch - 5f) > 0.4f))
                            {
                                float recK = 1f - MathF.Exp(-5.5f * dt);
                                _targetYaw = WrapAngle180(_targetYaw + AngleDelta(_targetYaw, 0f) * recK);
                                _targetPitch += (5f - _targetPitch) * recK;
                                moving = true;
                            }
                            else if (_notifySettlePending)
                            {
                                _notifySettlePending = false;
                                settleCb = _onInertiaSettled;
                                _onInertiaSettled = null;
                                settleYaw = _targetYaw;
                                settlePitch = _targetPitch;
                            }
                        }
                    }

                    float followRate = _isDragging ? 62f : 26f;
                    float k = 1f - MathF.Exp(-followRate * dt);
                    float dYaw = AngleDelta(_curYaw, _targetYaw);
                    float dPitch = _targetPitch - _curPitch;
                    float dZoom = _targetZoom - _curZoom;

                    if (MathF.Abs(dYaw) > 0.015f) { _curYaw = WrapAngle180(_curYaw + dYaw * k); moving = true; } else _curYaw = _targetYaw;
                    if (MathF.Abs(dPitch) > 0.015f) { _curPitch += dPitch * k; moving = true; } else _curPitch = _targetPitch;
                    if (MathF.Abs(dZoom) > 0.0008f) { _curZoom += dZoom * k; moving = true; } else _curZoom = _targetZoom;

                    if (_smileBounce > 0.4f) { _smileBounce *= MathF.Exp(-4.2f * dt); moving = true; }
                    else _smileBounce = 0f;

                    renderYaw = _curYaw;
                    renderPitch = _curPitch;
                    renderZoom = _curZoom;
                    renderTargetY = _targetY;
                    quota = _quotaRatio;
                    thinking = _isAiThinking;
                    smileTotal = _smileBounce + _externalSmileDelta;
                    pulse = _energyPulse;
                    swayX = Math.Clamp((_isDragging ? dYaw * 14f : _yawVel) * 0.0035f, -1f, 1f);
                    swayZ = Math.Clamp((_isDragging ? dPitch * 14f : _pitchVel) * 0.0035f, -1f, 1f);
                    bg = _opaqueBg;
                    giCol = _desktopGiEnabled ? _desktopGiLinear : Vector3.Zero;
                    giStr = _desktopGiEnabled ? _desktopGiStrength : 0f;
                    musicPulse = _musicBeatPulse;
                    typingEnergy = _typingEnergy;
                    contactShadow = _contactShadowAlpha;
                    lookX = _lookX;
                    lookY = _lookY;
                    lookAtOn = _lookAtEnabled;
                    springOn = _springPhysicsEnabled;
                    activeHighRefresh = moving || blinkPhase >= 0f || musicPulse > 0.05f || typingEnergy > 0.05f;
                }

                if (settleCb is not null)
                {
                    try { settleCb(settleYaw, settlePitch); } catch { }
                }

                // Evaluate VRM Skeletal Animation, LookAt IK, SpringBone Hair Physics, Weapons & Bullet-Time!
                renderer.Animator.SetLookAtTarget(lookAtOn ? lookX : 0f, lookAtOn ? lookY : 0f);
                renderer.Animator.SetAudioAndTypingPulse(musicPulse, typingEnergy);
                var skillMod = renderer.Animator.EvaluateFrame(dt, swayX, swayZ, springOn);
                if (renderer.Animator.NeedsHighRefresh || skillMod.AuraIntensity > 0.02f)
                    activeHighRefresh = true;

                var expression=renderer.Animator.Expression;
                blinkT=Math.Max(blinkT,expression.Blink);
                float totalSmile = smileTotal + renderer.Animator.ActiveSmileDelta;
                if (MathF.Abs(expression.Brow-lastBrow)>.75f || MathF.Abs(expression.Mouth-lastMouth)>.015f || MathF.Abs(totalSmile - lastAppliedSmile) > 0.8f || MathF.Abs(blinkT - lastAppliedBlink) > 0.06f)
                {
                    lastBrow=expression.Brow; lastMouth=expression.Mouth;
                    lastAppliedSmile = totalSmile;
                    lastAppliedBlink = blinkT;
                    renderer.UpdateExternalExpressionsOnly(blinkT,totalSmile,expression.Brow,expression.Mouth);
                }

                // Update 64x64 Alpha Silhouette Hit-Test mask periodically on Desktop Orb (only 4 KB!)
                bool needAlphaMask = _isOrbMode && (maskCounter == 0 || (activeHighRefresh && (maskCounter % 6 == 0)));
                maskCounter = (maskCounter + 1) % 60;

                float tSec = (float)nowSec;
                float wingFlap = MathF.Sin(tSec * (thinking ? 5.2f : (2.2f + musicPulse * 3.0f))) * (thinking ? 1.0f : (0.40f + musicPulse * 0.55f));
                float hover = contactShadow > 0.02f ? 0f : MathF.Sin(tSec * 2.0f) * 0.012f;

                var cam = new True3DCameraState(
                    YawDeg: WrapAngle180(renderYaw + skillMod.YawOffsetDeg),
                    PitchDeg: Math.Clamp(renderPitch + skillMod.PitchOffsetDeg, -55f, 55f),
                    Zoom: renderZoom * skillMod.ZoomMul,
                    TargetY: renderTargetY + skillMod.TargetYOffset,
                    TimeSec: tSec,
                    SwayX: swayX,
                    SwayZ: swayZ,
                    WingFlap: wingFlap,
                    HoverBounce: hover,
                    QuotaRatio: quota,
                    IsAiThinking: thinking,
                    EnergyPulse: pulse + typingEnergy * 0.45f,
                    BlinkT: blinkT,
                    GazeX: lookX,
                    GazeY: lookY,
                    SmileDelta: totalSmile,
                    DesktopGiLinear: giCol,
                    DesktopGiStrength: giStr,
                    MusicBeatPulse: musicPulse,
                    ContactShadowAlpha: contactShadow,
                    SuperAuraIntensity: skillMod.AuraIntensity,
                    SuperAuraColorLinear: skillMod.AuraColorLinear,
                    ActiveWeapon: skillMod.ActiveWeapon,
                    WeaponColorLinear: skillMod.WeaponColorLinear,
                    BladeTrailActive: skillMod.BladeTrailActive,
                    EnableSkinning: true,
                    UpdateAlphaHitMask: needAlphaMask);

                long f0 = Stopwatch.GetTimestamp();
                cam=SmartCamera(renderer,cam,dt);
                renderer.RenderFrame(cam, bg, presentToSwapChain: true, presentSyncInterval: 1);

                // Tick shared-device Fullscreen DesktopVfxStage right on the SAME D3D11 immediate context (zero lock contention!)
                if (vfxTick is not null)
                {
                    try { vfxTick(renderer.DevicePtr, renderer.ContextPtr, renderer.DxgiDevicePtr, dt * skillMod.TimeScale); }
                    catch { }
                }

                double frameMs = (Stopwatch.GetTimestamp() - f0) * 1000.0 / Stopwatch.Frequency;
                Volatile.Write(ref _lastFrameMs, frameMs);

                if (!firstDone)
                {
                    firstDone = true;
                    _firstFrameReady.Set();
                    if (_isOrbMode)
                    {
                        GlbVrmModelLoader.ClearModelCache();
                        D3D11Native.ClearMemoryBytecodeCache();
                        renderer.TrimGpuMemory();
                        ProcessMemoryTrimmer.TrimIdleMemory(force: true, minCooldownMs: 0);
                    }
                }

                if (!activeHighRefresh)
                {
                    // Calm sitting / idle poses stay silky smooth at ~60Hz (sit/dance) or ~32Hz (idle) with minimal GPU/CPU load!
                    int idleSleepMs = renderer.Animator.CurrentBaseClipId == "idle_breath" ? 28 : 16;
                    _wakeEvent.WaitOne(idleSleepMs);
                }
            }
        }
        catch (Exception ex) { Trace.WriteLine(ex.Message); }
        finally
        {
            _ready = false;
            EndTake();
            _liveRendererRef = null;
            _firstFrameReady.Set();
            try { renderer?.Dispose(); } catch { }
            lock (_stateGate)
            {
                _pendingSnapTcs?.TrySetResult(null);
                _pendingSnapTcs = null;
            }
        }
    }

    private static float WrapAngle180(float deg) => ((deg % 360f) + 540f) % 360f - 180f;

    private static float AngleDelta(float fromDeg, float toDeg) => WrapAngle180(toDeg - fromDeg);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopRequested = true;
        _wakeEvent.Set();
        try
        {
            if (_renderThread.IsAlive && Thread.CurrentThread != _renderThread)
                _renderThread.Join(1200);
        }
        catch { }
        try { _ownedOrbWindow?.Dispose(); } catch { }
        try { _wakeEvent.Dispose(); } catch { }
        try { _firstFrameReady.Dispose(); } catch { }
    }
}
