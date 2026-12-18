using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

// Only explicitly requested ultimate skills get a window. The old desktop sandbox owns its own lifecycle.
internal sealed class PerformanceStage : Form
{
    private static PerformanceStage? _active;
    private static volatile True3DLiveViewport? _covered;
    internal static bool Covers(True3DLiveViewport view) => ReferenceEquals(_covered, view);
    private readonly CancellationTokenSource _exit = new();
    private readonly System.Windows.Forms.Timer _keys = new() { Interval = 20 };
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00200000 | 0x80; // no activation, DirectComposition, tool window
            return cp;
        }
    }
    private PerformanceStage(Rectangle bounds)
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual; Bounds = bounds;
        MouseDown += (_, _) => Stop();
        _keys.Tick += (_, _) => { if (GetAsyncKeyState(27) < 0) Stop(); };
        _keys.Start();
    }
    internal static bool IsPlaying => _active != null;
    internal static void Stop()
    {
        if (_active is not { } form) return;
        _active = null;
        _covered = null;
        form._exit.Cancel();
        form.Hide();
    }
    internal static void Play(AvatarRecipe recipe, SkillVfxDescriptor skill, True3DLiveViewport? owner, Point origin,
        bool sound, bool reduceFlash, int quality)
    {
        Stop();
        owner?.StopPerformance();
        DesktopVfxStage.AbortActiveStage();
        if (!skill.IsUltimate || skill.SkillId == AnimeSkillCatalog.BugSlashId || WindowDockTracker.IsFullscreenAppBusy())
        {
            owner?.PlayPerformance(skill, false, sound, reduceFlash, quality);
            return;
        }
        _active = new(Screen.FromPoint(origin).Bounds);
        _active.RunFilm(recipe.Clone(), skill, owner, sound, reduceFlash, quality);
    }
    private async void RunFilm(AvatarRecipe recipe, SkillVfxDescriptor skill, True3DLiveViewport? owner, bool sound, bool reduce, int quality)
    {
        var window = Handle;
        var size = ClientSize;
        var token = _exit.Token;
        try
        {
            int hz;
            using (var g = CreateGraphics())
            {
                var dc = g.GetHdc();
                try { hz = GetDeviceCaps(dc, 116); } finally { g.ReleaseHdc(dc); }
            }
            await Task.Run(() =>
            {
                var dim = FilmResolution(size, quality);
                using var scene = new D3D11SceneRenderer(dim.Width, dim.Height, window, quality == 1 ? 4 : 1);
                scene.ScaleComposition(size);
                scene.UpdateScene(recipe, 1024);
                token.ThrowIfCancellationRequested();
                using var film = new PerformanceRenderer(scene, skill, false, reduce, quality);
                using var cue = sound ? new PerformanceAudio(skill, film.DurationSec, film.ImpactSec) : null;
                film.Present(film.Timeline.Sample(0), false);
                token.ThrowIfCancellationRequested();
                Invoke(() =>
                {
                    if (token.IsCancellationRequested) return;
                    Show();
                    _covered = owner;
                });
                token.ThrowIfCancellationRequested();
                cue?.Play();
                var sw = Stopwatch.StartNew();
                uint interval = (uint)Math.Clamp((int)Math.Round(hz / 60d), 1, 4);
                int frames = 0;
                while (!token.IsCancellationRequested && (owner == null || owner.IsReady))
                {
                    scene.WaitForFrameLatencySlot(32);
                    float t = (float)sw.Elapsed.TotalSeconds;
                    if (t >= film.DurationSec) break;
                    film.Present(film.Timeline.Sample(t), false, interval);
                    if (++frames == 22 && quality == 0 && hz >= 90 && t / frames > .024f)
                        interval = (uint)Math.Clamp((int)Math.Round(hz / 33d), 2, 4);
                }
            }, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Trace.WriteLine(e.Message);
            if (!token.IsCancellationRequested) owner?.PlayPerformance(skill, false, sound, reduce, quality);
        }
        finally
        {
            if (_active == this) { _covered = null; _active = null; }
            _keys.Dispose(); _exit.Dispose(); Dispose();
        }
    }
    internal static Size FilmResolution(Size screen, int quality)
    {
        float scale = Math.Min(1, (quality switch { 1 => 1920, 2 => 960, _ => 1280 }) / (float)Math.Max(screen.Width, screen.Height));
        return new((int)Math.Round(screen.Width * scale), (int)Math.Round(screen.Height * scale));
    }
}
internal sealed unsafe partial class D3D11SceneRenderer
{
    internal void ScaleComposition(Size size)
    {
        if (size.Width == Width && size.Height == Height) return;
        D3D11Native.ThrowIfFailed(D3D11Native.QueryInterface(_swapChain, D3D11Native.IID_IDXGISwapChain2, out var sc), "Scaled swap chain");
        try
        {
            var scale = System.Numerics.Matrix3x2.CreateScale((float)size.Width / Width, (float)size.Height / Height);
            // IDXGISwapChain2.SetMatrixTransform
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, System.Numerics.Matrix3x2*, int>)(*(void***)sc)[34])(sc, &scale);
            D3D11Native.ThrowIfFailed(hr, "Composition scale");
            D3D11Native.DCompCommit(_dcompDev);
        }
        finally { D3D11Native.SafeRelease(ref sc); }
    }
}
