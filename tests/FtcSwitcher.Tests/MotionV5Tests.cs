using System.Diagnostics;
using System.Numerics;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class MotionV5Tests
{
    private static void Check(bool v, string m)
    {
        if (!v) throw new InvalidOperationException(m);
    }
    public static void Run()
    {
        var looks = True3DCatalog.BuildPresets()[0];
        using var scene = new D3D11SceneRenderer(384, 216);
        scene.UpdateScene(looks);
        var a = scene.Animator;
        var pack = AnimeSkillCatalog.ResolveForRecipe(looks);
        var clips = VrmaVmdMotionLoader.BuiltinClips.Values;
        Check(clips.Count() >= 24, "动作库不完整");
        foreach (var c in clips)
        {
            Check(c.Face.Length > 0 && c.Plants.Length > 0, c.Id + " 缺少表情或脚部轨道");
            float length = -1;
            for (int i = 0; i <= 30; i++)
            {
                a.SamplePerformance(c, c.DurationSec * i / 30, 1f / 30, 1, 0, 0, SummonWeaponKind.Katana, i == 0);
                var grip = a.GripWorld(false, SummonWeaponKind.Katana);
                var hand = a.RightHandWorld.Translation;
                float arm = Vector3.Distance(hand, a.GetBoneWorld(HumanoidBoneId.RightLowerArm).Translation);
                if (length < 0) length = arm;
                Check(arm > .05f && Math.Abs(arm - length) < .002f, c.Id + " 小臂伸缩");
                Check(Math.Abs(grip.GetDeterminant() - 1) < .003f && Vector3.Distance(grip.Translation, hand) < .12f, c.Id + " 握位错误");
                Check(Vector3.Distance(a.RightWeaponTipWorld, grip.Translation) is > .93f and < .96f, c.Id + " 刀尖错误");
                Check(float.IsFinite(a.HeadWorld.LengthSquared() + a.FootContactWorld.LengthSquared()), c.Id + " 骨骼失效");
            }
        }
        a.SetBaseClip(VrmaVmdMotionLoader.GetBuiltinOrDefault("sit_edge"));
        using var film = new PerformanceRenderer(scene, pack.UltimateSkill);
        using var hit = film.RenderBitmap(2.92f);
        using var eye = film.RenderBitmap(.83f);
        Check(eye.GetPixel(184, 92) != hit.GetPixel(184, 92), "切镜失败");
        film.HideEffects = true;
        using var mask = film.RenderBitmap(2.92f);
        int black = 0;
        for (int y = 0; y < 216; y += 3)
            for (int x = 0; x < 384; x += 3)
            {
                var c = mask.GetPixel(x, y);
                Check(c.R == c.G && c.G == c.B, "剪影混入颜色");
                if (c.R < 100) black++;
            }
        Check(black > 50 && black < 6000, "剪影不可见");
        Check(a.CurrentBaseClipId == "sit_edge", "演出替换了原有动作");
    }

    public static void Live()
    {
        static void Until(Func<bool> condition, string failure)
        {
            var sw = Stopwatch.StartNew();
            while (!condition())
            {
                Application.DoEvents();
                Thread.Sleep(10);
                Check(sw.Elapsed.TotalSeconds < 12, failure);
            }
        }
        using var host = new Form { ClientSize = new(480, 270), ShowInTaskbar = false };
        var recipe = True3DCatalog.BuildPresets()[0];
        var skill = AnimeSkillCatalog.ResolveForRecipe(recipe).UltimateSkill;
        using (var view = True3DLiveViewport.CreateForChildControl(host, recipe))
        {
            Until(() => view.IsReady, "视口初始化失败");
            view.PlayPerformance(skill, playSound: false);
            Until(() => view.PerformanceProgress > .01f, "视口未播放");
            view.PausePerformance(true);
            view.SeekPerformance(.53f);
            Until(() => view.PerformancePaused && Math.Abs(view.PerformanceProgress - .53f) < .001f, "跳转失败");
            view.SetPerformanceSpeed(.5f);
            view.PausePerformance(false);
            Until(() => view.PerformanceProgress > .55f, "恢复失败");
            view.StopPerformance();
            Until(() => !view.PerformancePlaying, "停止失败");
            view.PlayPerformance(AnimeSkillCatalog.ResolveForRecipe(recipe).BasicSkill, true, false);
            Until(() => view.PerformancePlaying, "连招未播放");
            view.SetVisibilityAndSize(false, 480, 270);
            Until(() => !view.PerformancePlaying, "隐藏后未停止");
            Console.WriteLine("DComp preview, seek, pause, speed, replay, hide OK");
        }
        using var window = new Form { ClientSize = new(1920, 1080), ShowInTaskbar = false };
        using var scene = new D3D11SceneRenderer(1280, 720, window.Handle, 1);
        scene.ScaleComposition(window.ClientSize);
        scene.UpdateScene(recipe);
        using var film = new PerformanceRenderer(scene, skill);
        film.Present(film.Timeline.Sample(0), false);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 120; i++)
        {
            scene.WaitForFrameLatencySlot(32);
            film.Present(film.Timeline.Sample(i * film.DurationSec / 120), false, 1);
        }
        Console.WriteLine($"Hidden 1280x720 to 1920x1080, WARP={scene.IsWarpFallback}, 120 presents in {sw.Elapsed.TotalSeconds:F2}s");
    }
}
