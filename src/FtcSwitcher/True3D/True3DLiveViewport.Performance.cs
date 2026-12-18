using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

internal sealed partial class True3DLiveViewport
{
    // Owned exclusively by the render thread. UI only reads the three volatile fields.
    private PerformanceRenderer? _take;
    private PerformanceDirector? _director;
    private PerformanceAudio? _audio;
    private volatile bool _playing, _paused;
    private volatile float _progress;
    private float _rate = 1;
    private long _clock;
    private bool _dirty;
    public bool PerformancePlaying => _playing;
    public bool PerformancePaused => _paused;
    public float PerformanceProgress => _progress;
    private string? _baseSelection;
    private float _framing;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private void SelectBase(D3D11SceneRenderer renderer)
    {
        var cfg = renderer.CurrentRecipe.True3D;
        string key = cfg?.CustomMotionPath ?? cfg?.DefaultActionId ?? "idle_breath";
        if (_baseSelection == key) return;
        _baseSelection = key;
        var clip = VrmaVmdMotionLoader.GetBuiltinOrDefault(cfg?.DefaultActionId);
        if (cfg?.CustomMotionPath is { } path && Path.IsPathFullyQualified(path) &&
            !path.StartsWith(@"\\") && File.Exists(path) &&
            VrmaVmdMotionLoader.TryLoadMotionFile(path, out var imported, out _) && imported != null) clip = imported;
        renderer.Animator.SetBaseClip(clip);
    }

    public void PlayPerformance(SkillVfxDescriptor skill, bool fullCombo = false, bool playSound = true, bool reduceFlash = false, int quality = 0)
    {
        QueueAnimationCommand(a =>
        {
            if (_liveRendererRef is not { } r) return;
            try
            {
                if (!fullCombo && !skill.IsUltimate && _director is { Done: false, Paused: false } playing &&
                    _take?.Timeline.Skill == skill)
                {
                    var old = playing.Length;
                    playing.BufferNext();
                    if (old != playing.Length && playSound) Score();
                    return;
                }
                EndTake();
                a.CancelSkillAndActions();
                _take = new(r, skill, fullCombo, reduceFlash, quality);
                _director = new(_take.Timeline, fullCombo) { Speed = _rate };
                _playing = true;
                _progress = 0;
                _dirty = true;
                _clock = 0;
                if (playSound) Score();
            }
            catch (Exception ex) { Trace.WriteLine(ex.Message); EndTake(); }
        });
    }
    private void Score()
    {
        if (_take == null || _director == null) return;
        var score = _take.Timeline;
        var hits = new List<float>();
        for (int i = 0; i < score.Steps && score.EndOf(i) < _director.Length; i++)
            hits.Add(score.EndOf(i) + score.BeatProfile(i).ImpactSec);
        _audio?.Dispose();
        _audio = new(score.Skill, _director.Length, score.ImpactSec, hits: hits.ToArray());
        if (_clock != 0) _audio.Play(_director.Position, _rate);
    }
    public void PausePerformance(bool paused) => QueueAnimationCommand(a =>
    {
        if (_director == null) return;
        _paused = _director.Paused = paused;
        Resync();
    });
    public void SeekPerformance(float normalized) => QueueAnimationCommand(a =>
    {
        _director?.Seek(normalized); _take?.Reset(); Resync();
    });
    public void SetPerformanceSpeed(float rate) => QueueAnimationCommand(a =>
    {
        _rate = Math.Clamp(rate, .25f, 2);
        if (_director != null) { _director.Speed = _rate; Resync(); }
    });
    public void StopPerformance() => QueueAnimationCommand(a => EndTake());
    private void Resync() { _audio?.Stop(); _dirty = true; _clock = 0; }
    private void EndTake()
    {
        _audio?.Dispose(); _audio = null;
        _take?.Dispose(); _take = null;
        _liveRendererRef?.ReleasePerformanceCache();
        _director = null; _playing = _paused = false;
        _clock = 0;
    }
    private bool RenderPerformance()
    {
        if (_director is not { } d || _take == null) return false;
        if (GetAsyncKeyState(27) < 0 || (d.Done && !_dirty && !d.Paused)) { EndTake(); return false; }
        if (d.Paused && !_dirty) { _wakeEvent.WaitOne(30); return true; }
        long now = Stopwatch.GetTimestamp();
        if (_clock != 0) d.Advance((float)Stopwatch.GetElapsedTime(_clock, now).TotalSeconds);
        _take.Present(d.Frame, _isOrbMode);
        if (_clock == 0)
        {
            now = Stopwatch.GetTimestamp();
            if (!d.Paused) _audio?.Play(d.Position, d.Speed);
        }
        _clock = now; _dirty = false;
        _progress = d.Position / d.Length;
        return true;
    }
    private True3DCameraState SmartCamera(D3D11SceneRenderer renderer, True3DCameraState cam, float dt)
    {
        if (_isOrbMode && renderer.CurrentRecipe.True3D is { SmartFraming: true, CameraFraming: 1 or 2 })
            return cam with { Zoom = 1 };
        if (renderer.CurrentRecipe.True3D is not { SmartFraming: true, CameraFraming: 0 } ||
            renderer.ActiveExternalModel is not { } model) return cam;
        float amount = renderer.Animator.ActionFraming01;
        _framing += (amount - _framing) * (1 - MathF.Exp(-18 * dt));
        float manual = _isOrbMode ? 1 : cam.Zoom;
        float aspect = (float)renderer.Width / renderer.Height;
        float bust = AnimeSkillCatalog.IsDawnLook(renderer.CurrentRecipe) ? Math.Min(1.31f, 1.22f * aspect) : renderer.ZeroClipOrbZoom;
        float full = Math.Min(.51f, model.FullBodyZoom);
        float y = float.Lerp(model.HeadCenter.Y - .29f, model.FullBodyTarget.Y, _framing);
        return cam with
        {
            AbsoluteCamera = true,
            Zoom = float.Lerp(bust * manual, full, _framing),
            TargetY = y + (cam.TargetY - .06f),
            NoFade = _framing > .55f
        };
    }
}
