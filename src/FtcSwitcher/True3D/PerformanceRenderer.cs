using System.Numerics;
using B = FtcSwitcher.True3D.HumanoidBoneId;

namespace FtcSwitcher.True3D;

internal sealed unsafe partial class D3D11SceneRenderer
{
    private PerformanceComposite? _inkCache;
    internal PerformanceComposite? ActiveInk;
    internal PerformanceComposite GetInk() => _inkCache ??= new(_device);
    internal void ReleasePerformanceCache()
    {
        ActiveInk = null;
        if (_inkCache is not null)
        {
            _inkCache.Dispose();
            _inkCache = null;
            D3D11Native.TrimDxgiDevice(_device);
        }
    }
    internal void ResetTrail() => _bladeTrailIdxCount = (uint)(_bladeTrailCount = 0);
    private IntPtr _trimVb, _trimIb;
    private uint _trimCount;
    private void DrawDress(ref FrameCB cb, float weight)
    {
        if (_trimVb == 0)
        {
            var mesh = new True3DMeshAccumulator();
            var dark = new Vector3(.027f, .064f, .14f);
            var gold = new Vector3(.98f, .61f, .23f);
            var white = new Vector3(.93f, .94f, 1);
            mesh.AddEllipsoid(default, new(.099f, .15f, .102f), Quaternion.Identity, dark, 2);
            foreach (float y in new[] { -.075f, .075f })
                mesh.AddTorusArc(new(0, y, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), .094f, .012f, 0, 360, 24, 6, gold, white, 3);
            for (int j = 0; j < 3; j++)
            {
                float z = (j - 1) * .068f;
                mesh.AddSculptedRibbon([new(.068f, .09f, z), new(.126f, -.06f, z), new(.15f, -.22f + .048f * Math.Abs(j - 1), z)],
                    [.018f, .051f, .002f], [.021f, .038f, .003f], Vector3.UnitX, gold, white, .3f, 3, 0);
            }
            mesh.AddEllipsoid(new(.149f, 0, 0), new(.022f, .071f, .029f), Quaternion.Identity, new(.02f, .66f, .83f), 3);
            UploadMeshBuffers(mesh, ref _trimVb, ref _trimIb, out _trimCount);
        }
        D3D11Native.OMSetBlendState(_ctx, _blendOpaque);
        D3D11Native.OMSetDepthStencilState(_ctx, _dsDefault);
        D3D11Native.RSSetState(_ctx, _rsCullNone);
        D3D11Native.VSSetShader(_ctx, _mainVs);
        D3D11Native.PSSetShader(_ctx, _mainPs);
        D3D11Native.IASetVertexBuffer(_ctx, _trimVb, (uint)sizeof(True3DVertex));
        D3D11Native.IASetIndexBuffer(_ctx, _trimIb);
        var orig = cb.World;
        for (int i = 0; i < 4; i++)
        {
            bool left = i % 2 == 0;
            B bone = (left ? B.LeftUpperArm : B.RightUpperArm) + (i / 2);
            var origin = Animator.GetBoneWorld(bone).Translation;
            var v = Animator.GetBoneWorld(bone + 1).Translation - origin;
            if (v.LengthSquared() < .001f) continue;
            var y = Vector3.Normalize(v);
            var dir = Vector3.TransformNormal(left ? Vector3.UnitX : -Vector3.UnitX, Animator.UpperChestDelta);
            if (Math.Abs(Vector3.Dot(dir, y)) > .93f) dir = Math.Abs(y.Z) < .8f ? Vector3.UnitZ : Vector3.UnitY;
            var z = Vector3.Normalize(Vector3.Cross(dir, y));
            var x = Vector3.Cross(y, z);
            var p = origin + v * (i < 2 ? .21f : .73f);
            var basis = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, p.X, p.Y, p.Z, 1);
            cb.World = Matrix4x4.Transpose(Matrix4x4.CreateScale(weight * (i < 2 ? 1.23f : .82f)) * basis);
            fixed (FrameCB* ptr = &cb) D3D11Native.UpdateSubresource(_ctx, _frameCb, (IntPtr)ptr);
            D3D11Native.DrawIndexed(_ctx, _trimCount);
        }
        cb.World = orig;
        fixed (FrameCB* ptr = &cb) D3D11Native.UpdateSubresource(_ctx, _frameCb, (IntPtr)ptr);
    }
}

internal sealed class PerformanceRenderer : IDisposable
{
    private readonly D3D11SceneRenderer _scene;
    private readonly bool _owns, _reduce;
    private readonly PerformanceComposite _ink;
    public PerformanceTimeline Timeline { get; }
    public float DurationSec => Timeline.DurationSec;
    public float ImpactSec => Timeline.ImpactSec;
    public string ClipId => Timeline.ClipId;
    public bool HideEffects { get; set; }
    private float _last = -1;
    public PerformanceRenderer(AvatarRecipe recipe, SkillVfxDescriptor skill, int width, int height,
        bool fullCombo = false, bool reduceFlash = false, int quality = 0)
        : this(Create(recipe, width, height), skill, fullCombo, reduceFlash, quality, true) { }
    private static D3D11SceneRenderer Create(AvatarRecipe recipe, int width, int height)
    {
        var s = new D3D11SceneRenderer(width, height);
        try { s.UpdateScene(recipe, 1024); return s; } catch { s.Dispose(); throw; }
    }
    internal PerformanceRenderer(D3D11SceneRenderer scene, SkillVfxDescriptor skill, bool fullCombo = false,
        bool reduceFlash = false, int quality = 0, bool own = false)
    {
        _scene = scene; _owns = own; _reduce = reduceFlash;
        try
        {
            Timeline = new(scene.CurrentRecipe, skill, fullCombo);
            _ink = scene.GetInk();
        }
        catch { if (own) scene.Dispose(); throw; }
    }
    public void Reset() => _last = -1;
    private True3DCameraState Prepare(PerformanceFrame f, bool clear)
    {
        float dt = f.Time - _last;
        bool jump = _last < 0 || dt <= 0 || dt > .13f;
        if (jump) _scene.ResetTrail();
        _last = f.Time;
        var a = _scene.Animator;
        a.SamplePerformance(f.Clip, f.ClipTime, jump ? .016f : dt, f.Weight, f.GazeX, f.GazeY, f.Weapon, jump);
        var face = a.Expression;
        _scene.UpdateExternalExpressionsOnly(Math.Max(f.Blink, face.Blink), face.Smile, face.Brow, face.Mouth);
        var shot = f.Camera;
        float aspect = (float)_scene.Width / _scene.Height;
        float zoom = shot.Zoom, y = shot.TargetY;
        if (!Timeline.IsDawn && Timeline.IsFilm)
        {
            float wide = 1 - PerformanceTimeline.Ease(.62f, .78f, zoom);
            y = float.Lerp(y, -.83f, wide);
            zoom = float.Lerp(zoom, .416f, wide);
            if (zoom > 1.30f)
            {
                // Keep the eyes framed as the actor leans into the pose.
                float follow = PerformanceTimeline.Ease(1.3f, 2f, zoom);
                y = float.Lerp(y, a.HeadWorld.Y + .115f, follow);
                shot = shot with { OffsetX = shot.OffsetX - follow * a.HeadWorld.X * zoom / (1.98f * aspect) };
            }
        }
        if (aspect < 1.35f) zoom *= Math.Clamp(aspect / 1.35f, .65f, 1);
        if (clear)
        {
            zoom = float.Lerp(1.29f, zoom, f.Weight);
            y = float.Lerp(-.065f, y, f.Weight);
        }
        _ink.Configure(Timeline, f, clear, HideEffects, _reduce);
        _scene.ActiveInk = _ink;
        return new(shot.Yaw, shot.Pitch, zoom, y, f.Time, WingFlap: .46f * MathF.Sin(f.Time * 6), QuotaRatio: 1,
            SuperAuraColorLinear: Timeline.Primary, ActiveWeapon: f.Weapon, WeaponColorLinear: Timeline.Primary,
            BladeTrailActive: HideEffects ? 0 : f.Trail, WingSpread: f.Wings, BattleDress: f.Dress, Impact: f.Impact,
            AbsoluteCamera: true, OffsetX: shot.OffsetX, Roll: shot.Roll, NoFade: true, FeatherBlade: Timeline.IsDawn);
    }
    public Bitmap RenderBitmap(float timeSec)
    {
        try { return _scene.RenderToBitmap(Prepare(Timeline.Sample(timeSec), false)); }
        finally { _scene.ActiveInk = null; }
    }
    internal void Present(PerformanceFrame f, bool clear, uint interval = 1)
    {
        try { _scene.RenderFrame(Prepare(f, clear), presentToSwapChain: true, presentSyncInterval: interval); }
        finally { _scene.ActiveInk = null; }
    }
    public void Dispose()
    {
        _scene.ResetTrail();
        if (_owns) _scene.Dispose();
    }
}
