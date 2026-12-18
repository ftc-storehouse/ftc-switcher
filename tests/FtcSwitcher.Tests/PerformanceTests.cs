using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class PerformanceTests
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var looks = True3DCatalog.BuildPresets();
        var hero = looks[0].Clone();
        var dawn = AnimeSkillCatalog.ResolveForRecipe(hero);
        Check(dawn.CharacterId == "dawn", "内置六翼无显式装备时应自动播放《一羽破晓》");
        Check(dawn.UltimateSkill.DurationSec == 5.2f, "旗舰动画应为完整 5.2 秒");
        hero.True3D!.EquippedSkillPackId = "frieren";
        Check(AnimeSkillCatalog.ResolveForRecipe(hero).CharacterId == "frieren", "显式选择必须高于造型");
        hero.True3D.EquippedSkillPackId = null;
        hero.True3D.ExternalModelPath = "C:/models/Sendagaya_Shino.vrm";
        Check(AnimeSkillCatalog.ResolveForRecipe(hero).CharacterId != "dawn", "同名导入不能绑定原画");
        Check(AnimeSkillCatalog.AllPacks.Count == 57, "旧 56 套全部保留，专属包独立");
        var track = new PerformanceTimeline(looks[0], dawn.UltimateSkill);
        Check(track.IsDawn && track.UseEyeArt, "专属原画应跟随内置模型");
        Check(!new PerformanceTimeline(hero, dawn.UltimateSkill).UseEyeArt, "导入脸不得跳成内置角色");
        Check(track.Sample(.8f).EyeMix > .9f && track.Sample(2f).Dress > .8f, "特写和变装时段错位");
        Check(track.Sample(2.92f).Impact > .9f && track.Sample(3.2f).Impact == 0, "命中停顿长度错误");
        Check(track.Sample(3.6f).Wings > .9f && track.Sample(5.2f).Dress == 0, "收势未复原");
        Check(track.Sample(4f) == track.Sample(4f), "回放采样不确定");
        var three = new PerformanceTimeline(looks[0], dawn.BasicSkill, true);
        Check(three.Sample(.3f).Clip.Id == "dawn_1" && three.Sample(1.02f).Clip.Id == "dawn_2" &&
              three.Sample(2.08f).Clip.Id == "dawn_3" && Math.Abs(three.DurationSec - 2.55f) < .001f, "三段顺序或时间错误");
        var queue = new PerformanceDirector(new(looks[0], dawn.BasicSkill));
        queue.BufferNext(); queue.BufferNext(); queue.BufferNext();
        queue.Advance(.66f);
        Check(queue.Frame.Clip.Id == "dawn_2", "提前连按时第一式重复");
        queue.Paused = true; queue.Advance(99);
        Check(queue.Frame.Clip.Id == "dawn_2", "暂停期间时间轴前进");
        queue.Seek(0.90f); Check(queue.Frame.Clip.Id == "dawn_3", "拖动时间轴失效");
        queue.Paused = false; queue.Advance(5); Check(queue.Done, "三段必须可以正常退出");
        foreach (var pack in AnimeSkillCatalog.AllPacks)
            foreach (var skill in new[] { pack.BasicSkill, pack.UltimateSkill })
            {
                var perf = new PerformanceTimeline(looks[0], skill);
                Check(perf.ImpactSec > 0 && perf.ImpactSec < perf.DurationSec, skill.SkillId);
                Check(!skill.IsUltimate || perf.DurationSec is >= 4 and <= 6, "大招时长 " + skill.SkillId);
                var hit = perf.Sample(perf.ImpactSec);
                Check(hit.Clip.Id != "idle_breath" && hit.Impact > .99f, "接触点 " + skill.SkillId);
                float contact = True3DSkeletonAnimator.ContactTime(hit.Clip.Id);
                Check(contact <= 0 || MathF.Abs(hit.ClipTime - contact) < .002f, "骨骼命中点不同步 " + skill.SkillId);
            }
        var legacy = AnimeSkillCatalog.GetByIdOrDefault("rei").UltimateSkill with { DurationSec = 9.25f, ImpactNormTime = .48f };
        Check(AnimeSkillCatalog.TryDecodeSkillCode(AnimeSkillCatalog.EncodeSkillCode(legacy), out var decoded, out _), "旧技能码");
        var custom = new PerformanceTimeline(looks[0], decoded!);
        Check(custom.DurationSec == 9.25f && Math.Abs(custom.ImpactSec - 4.44f) < .001f, "自定义命中不得被原型覆盖");
    }
}
