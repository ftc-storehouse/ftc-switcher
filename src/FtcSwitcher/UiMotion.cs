using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

/// <summary>
/// Lightweight, zero-idle-CPU adaptive high-refresh UI motion &amp; spring engine shared across all FTC Switcher windows.
/// Detects the active monitor's refresh rate (60Hz / 120Hz / 144Hz / 240Hz / 300Hz / 360Hz) and uses a native
/// Windows 10/11 high-resolution waitable timer (CREATE_WAITABLE_TIMER_HIGH_RESOLUTION) to break the 10ms WM_TIMER cap
/// during active animations/interactions, immediately disarming to 0 FPS / ~0% CPU once settled.
/// </summary>
internal static class UiMotion
{
    public static float Clamp01(float v) => v <= 0f ? 0f : (v >= 1f ? 1f : v);

    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

    public static float EaseOutCubic(float t)
    {
        t = Clamp01(t);
        var inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    public static float EaseOutQuart(float t)
    {
        t = Clamp01(t);
        var inv = 1f - t;
        var inv2 = inv * inv;
        return 1f - inv2 * inv2;
    }

    public static float EaseOutBack(float t, float overshoot = 1.35f)
    {
        t = Clamp01(t);
        var c3 = overshoot + 1f;
        var u = t - 1f;
        return 1f + c3 * u * u * u + overshoot * u * u;
    }

    public static float EaseInOutSine(float t)
    {
        t = Clamp01(t);
        return -(MathF.Cos(MathF.PI * t) - 1f) * 0.5f;
    }

    /// <summary>
    /// Frame-rate independent exponential smoothing. Returns true while still moving.
    /// </summary>
    public static bool Damp(ref float current, float target, float speed, float dt, float epsilon = 0.002f)
    {
        if (MathF.Abs(target - current) <= epsilon)
        {
            current = target;
            return false;
        }
        var factor = 1f - MathF.Exp(-speed * MathF.Max(0.0005f, dt));
        current += (target - current) * factor;
        if (MathF.Abs(target - current) <= epsilon)
        {
            current = target;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Critically/under-damped spring integrator. Returns true while still in motion.
    /// </summary>
    public static bool Spring(ref float value, ref float velocity, float target, float stiffness, float damping, float dt, float epsilon = 0.002f)
    {
        var force = (target - value) * stiffness;
        velocity = (velocity + force * dt) * MathF.Exp(-damping * dt);
        value += velocity * dt;
        if (MathF.Abs(target - value) <= epsilon && MathF.Abs(velocity) <= epsilon * 4f)
        {
            value = target;
            velocity = 0f;
            return false;
        }
        return true;
    }

    public static Color LerpColor(Color a, Color b, float t)
    {
        t = Clamp01(t);
        return Color.FromArgb(
            Math.Clamp((int)MathF.Round(a.A + (b.A - a.A) * t), 0, 255),
            Math.Clamp((int)MathF.Round(a.R + (b.R - a.R) * t), 0, 255),
            Math.Clamp((int)MathF.Round(a.G + (b.G - a.G) * t), 0, 255),
            Math.Clamp((int)MathF.Round(a.B + (b.B - a.B) * t), 0, 255));
    }
}

/// <summary>
/// Thread-local adaptive high-refresh UI animation clock (supports up to 360Hz while animating, 0 FPS / ~0% CPU when idle).
/// Uses Windows 10/11 CREATE_WAITABLE_TIMER_HIGH_RESOLUTION on a dormant background pacer that wakes only while active
/// channels exist and coalesces UI-thread posts so input messages are never starved.
/// </summary>
internal static class UiMotionClock
{
    private const int EnumCurrentSettings = -1;
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;
    private const uint InfiniteWait = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevModeW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DevModeW lpDevMode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long lpDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, [MarshalAs(UnmanagedType.Bool)] bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private sealed class Channel(object owner, Func<float, bool> step)
    {
        public object Owner { get; } = owner;
        public Func<float, bool> Step { get; set; } = step;
        public bool Active { get; set; } = true;
    }

    /// <summary>
    /// High-resolution dormant pacer that sleeps with 0% CPU when disarmed and wakes at exact display-matched
    /// sub-millisecond cadence (up to 360Hz) when armed, coalescing frames onto the owning UI SynchronizationContext.
    /// </summary>
    private sealed class HighResFramePacer
    {
        private readonly SynchronizationContext _uiCtx;
        private readonly SendOrPostCallback _uiCallback;
        private readonly ManualResetEventSlim _wakeGate = new(false);
        private readonly IntPtr _hTimer;
        private readonly Thread _thread;
        private volatile bool _armed;
        private volatile bool _disposed;
        private int _framePending;
        private long _intervalTicks;

        public HighResFramePacer(SynchronizationContext uiCtx, Action onUiTick)
        {
            _uiCtx = uiCtx;
            _uiCallback = _ =>
            {
                Interlocked.Exchange(ref _framePending, 0);
                onUiTick();
            };
            _hTimer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
            if (_hTimer == IntPtr.Zero)
                _hTimer = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TimerAllAccess);

            UpdateTargetHz(DetectMaxDisplayRefreshHz());
            _thread = new Thread(RunLoop)
            {
                Name = "FtcSwitcher.UiPacer",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }

        public bool IsAvailable => _hTimer != IntPtr.Zero && !_disposed;

        public void UpdateTargetHz(int hz)
        {
            var clamped = Math.Clamp(hz, 60, 360);
            _intervalTicks = Math.Max(1, (long)Math.Round(Stopwatch.Frequency / (double)clamped));
        }

        public void Arm()
        {
            if (_disposed || _armed) return;
            _armed = true;
            _wakeGate.Set();
        }

        public void Disarm()
        {
            if (!_armed) return;
            _armed = false;
            _wakeGate.Reset();
        }

        public void StopAndDispose()
        {
            _disposed = true;
            _armed = false;
            _wakeGate.Set();
        }

        private void RunLoop()
        {
            while (!_disposed)
            {
                _wakeGate.Wait();
                if (_disposed) break;

                long nextTick = Stopwatch.GetTimestamp() + _intervalTicks;
                while (_armed && !_disposed)
                {
                    long now = Stopwatch.GetTimestamp();
                    long remTicks = nextTick - now;
                    if (remTicks > 0)
                    {
                        // Convert remaining ticks to negative 100-nanosecond relative interval for WaitableTimer
                        long rel100Ns = -(long)Math.Max(1000, remTicks * 10_000_000.0 / Stopwatch.Frequency);
                        if (_hTimer != IntPtr.Zero && SetWaitableTimer(_hTimer, ref rel100Ns, 0, IntPtr.Zero, IntPtr.Zero, false))
                            WaitForSingleObject(_hTimer, InfiniteWait);
                        else
                            Thread.Sleep(1);
                    }

                    if (!_armed || _disposed) break;

                    // Coalesce: never flood the UI message pump if a previous paint is still in flight
                    if (Interlocked.CompareExchange(ref _framePending, 1, 0) == 0)
                    {
                        try { _uiCtx.Post(_uiCallback, null); }
                        catch
                        {
                            Interlocked.Exchange(ref _framePending, 0);
                            _armed = false;
                            _wakeGate.Reset();
                            break;
                        }
                    }

                    long after = Stopwatch.GetTimestamp();
                    nextTick += _intervalTicks;
                    if (nextTick < after - _intervalTicks) nextTick = after + _intervalTicks;
                }
            }

            if (_hTimer != IntPtr.Zero)
            {
                try { CloseHandle(_hTimer); } catch { }
            }
        }
    }

    private static int _highResPeriodCount;
    private static int _cachedRefreshHz;
    private static long _lastRefreshProbeTick;

    public static int DetectedDisplayRefreshHz => DetectMaxDisplayRefreshHz();
    public static double TargetFrameIntervalMs => 1000.0 / Math.Clamp(DetectedDisplayRefreshHz, 60, 360);

    static UiMotionClock()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Interlocked.Exchange(ref _highResPeriodCount, 0) > 0)
            {
                try { _ = timeEndPeriod(1); } catch { }
            }
        };
    }

    [ThreadStatic] private static System.Windows.Forms.Timer? _fallbackTimer;
    [ThreadStatic] private static HighResFramePacer? _pacer;
    [ThreadStatic] private static List<Channel>? _channels;
    [ThreadStatic] private static long _lastTicks;
    [ThreadStatic] private static bool _threadHoldingPeriod;
    [ThreadStatic] private static bool _running;

    public static bool IsActive => _channels is { Count: > 0 };

    public static int DetectMaxDisplayRefreshHz()
    {
        var now = Environment.TickCount64;
        if (_cachedRefreshHz >= 60 && now - _lastRefreshProbeTick < 30_000)
            return _cachedRefreshHz;

        int maxHz = 60;
        try
        {
            foreach (var scr in Screen.AllScreens)
            {
                var dm = new DevModeW { dmSize = (ushort)Marshal.SizeOf<DevModeW>() };
                if (EnumDisplaySettingsW(scr.DeviceName, EnumCurrentSettings, ref dm) && dm.dmDisplayFrequency is >= 60 and <= 540)
                    maxHz = Math.Max(maxHz, (int)dm.dmDisplayFrequency);
            }
            if (maxHz == 60)
            {
                var dm = new DevModeW { dmSize = (ushort)Marshal.SizeOf<DevModeW>() };
                if (EnumDisplaySettingsW(null, EnumCurrentSettings, ref dm) && dm.dmDisplayFrequency is >= 60 and <= 540)
                    maxHz = Math.Max(maxHz, (int)dm.dmDisplayFrequency);
            }
        }
        catch { }

        _cachedRefreshHz = Math.Clamp(maxHz, 60, 360);
        _lastRefreshProbeTick = now;
        return _cachedRefreshHz;
    }

    public static void Request(object owner, Func<float, bool> step)
    {
        _channels ??= [];
        for (var i = 0; i < _channels.Count; i++)
        {
            if (ReferenceEquals(_channels[i].Owner, owner))
            {
                _channels[i].Step = step;
                _channels[i].Active = true;
                EnsureRunning();
                return;
            }
        }
        _channels.Add(new Channel(owner, step));
        EnsureRunning();
    }

    public static void Cancel(object owner)
    {
        if (_channels is null) return;
        for (var i = _channels.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_channels[i].Owner, owner))
            {
                _channels[i].Active = false;
                _channels.RemoveAt(i);
            }
        }
        StopIfEmpty();
    }

    private static void EnsureRunning()
    {
        if (_running) return;
        _running = true;
        AcquireHighResTimer();
        _lastTicks = Stopwatch.GetTimestamp();

        var targetHz = DetectMaxDisplayRefreshHz();
        var syncCtx = SynchronizationContext.Current;
        if (syncCtx is WindowsFormsSynchronizationContext)
        {
            if (_pacer is null)
            {
                _pacer = new HighResFramePacer(syncCtx, StepChannels);
                var p = _pacer;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => p.StopAndDispose();
            }
            if (_pacer.IsAvailable)
            {
                _pacer.UpdateTargetHz(targetHz);
                _pacer.Arm();
                return;
            }
        }

        if (_fallbackTimer is null)
        {
            _fallbackTimer = new System.Windows.Forms.Timer { Interval = Math.Max(4, (int)Math.Floor(1000.0 / Math.Clamp(targetHz, 60, 240))) };
            _fallbackTimer.Tick += (_, _) => StepChannels();
        }
        _fallbackTimer.Start();
    }

    private static void StopIfEmpty()
    {
        if (!_running || (_channels is not null && _channels.Count > 0)) return;
        _running = false;
        _pacer?.Disarm();
        if (_fallbackTimer is { Enabled: true }) _fallbackTimer.Stop();
        ReleaseHighResTimer();
    }

    private static void AcquireHighResTimer()
    {
        if (_threadHoldingPeriod) return;
        _threadHoldingPeriod = true;
        if (Interlocked.Increment(ref _highResPeriodCount) == 1)
        {
            try { _ = timeBeginPeriod(1); } catch { }
        }
    }

    private static void ReleaseHighResTimer()
    {
        if (!_threadHoldingPeriod) return;
        _threadHoldingPeriod = false;
        if (Interlocked.Decrement(ref _highResPeriodCount) <= 0)
        {
            Interlocked.Exchange(ref _highResPeriodCount, 0);
            try { _ = timeEndPeriod(1); } catch { }
        }
    }

    private static void StepChannels()
    {
        if (_channels is null || _channels.Count == 0)
        {
            StopIfEmpty();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = (float)((now - _lastTicks) / (double)Stopwatch.Frequency);
        _lastTicks = now;
        dt = Math.Clamp(dt, 0.0005f, 0.033f);

        for (var i = _channels.Count - 1; i >= 0; i--)
        {
            if (i >= _channels.Count) continue;
            var ch = _channels[i];
            if (!ch.Active)
            {
                _channels.RemoveAt(i);
                continue;
            }
            bool keep;
            try { keep = ch.Step(dt); }
            catch { keep = false; }
            if (!keep)
            {
                ch.Active = false;
                var idx = _channels.IndexOf(ch);
                if (idx >= 0) _channels.RemoveAt(idx);
            }
        }

        StopIfEmpty();
    }
}
