using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

/// <summary>
/// Lightweight, zero-idle-CPU 60fps UI motion &amp; spring engine shared across all FTC Switcher windows and controls.
/// Runs a single WinForms timer only while at least one animation subscriber is active, stopping immediately once settled.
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
        var factor = 1f - MathF.Exp(-speed * MathF.Max(0.001f, dt));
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
/// Thread-local high-refresh UI animation clock (~100-120fps while animating) that dynamically requests
/// 1ms Win32 timer resolution only during active transitions and releases it immediately (0% idle CPU/power) once settled.
/// </summary>
internal static class UiMotionClock
{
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

    private static int _highResPeriodCount;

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

    [ThreadStatic] private static System.Windows.Forms.Timer? _timer;
    [ThreadStatic] private static List<Channel>? _channels;
    [ThreadStatic] private static long _lastTicks;
    [ThreadStatic] private static bool _threadHoldingPeriod;

    public static bool IsActive => _channels is { Count: > 0 };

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
        if (_timer is null)
        {
            _timer = new System.Windows.Forms.Timer { Interval = 8 };
            _timer.Tick += OnTick;
        }
        if (!_timer.Enabled)
        {
            AcquireHighResTimer();
            _lastTicks = Stopwatch.GetTimestamp();
            _timer.Start();
        }
    }

    private static void StopIfEmpty()
    {
        if (_timer is { Enabled: true } && (_channels is null || _channels.Count == 0))
        {
            _timer.Stop();
            ReleaseHighResTimer();
        }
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

    private static void OnTick(object? sender, EventArgs e)
    {
        if (_channels is null || _channels.Count == 0)
        {
            StopIfEmpty();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = (float)((now - _lastTicks) / (double)Stopwatch.Frequency);
        _lastTicks = now;
        dt = Math.Clamp(dt, 0.002f, 0.033f);

        // Snapshot count so channels added during step start smoothly next tick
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
