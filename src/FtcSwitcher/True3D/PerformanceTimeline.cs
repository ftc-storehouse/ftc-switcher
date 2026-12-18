using System.Numerics;

namespace FtcSwitcher.True3D;

// Everything except inertial cloth is sampled in score seconds. Seeking never accumulates an
// independent effect clock, and the audible contact is never stretched by the pose hold.
internal readonly record struct PerformanceFrame(
    HumanoidMotionClip Clip, float ClipTime, Shot Camera, float Time, float Duration,
    float HitDelta, float Impact, float Charge, float Wings, float Dress, float EyeMix,
    float GazeX, float GazeY, float Blink, float Focus, float Weight, SummonWeaponKind Weapon,
    float Trail, int Step, int Variant);

internal sealed class PerformanceTimeline
{
    private readonly record struct Beat(PerformanceProfile Profile, HumanoidMotionClip Clip, float Contact);
    private readonly Beat[] _beats;
    private readonly int _count;
    public SkillVfxDescriptor Skill { get; }
    public bool IsDawn { get; }
    public bool IsFilm { get; }
    public bool UseEyeArt { get; }
    public float DurationSec => EndOf(_count);
    public float ImpactSec => _beats[0].Profile.ImpactSec;
    public int Steps => _beats.Length;
    public string ClipId => _beats[0].Clip.Id;
    public Vector3 Primary { get; }
    public Vector3 Accent { get; }

    public PerformanceTimeline(AvatarRecipe recipe, SkillVfxDescriptor skill, bool fullCombo = false)
    {
        Skill = skill;
        bool builtin = AnimeSkillCatalog.AllPacks.Any(p => ReferenceEquals(skill, p.BasicSkill) || ReferenceEquals(skill, p.UltimateSkill));
        IsDawn = skill.SkillId is "dawn_q" or "dawn_r" && skill == (skill.IsUltimate
            ? AnimeSkillCatalog.GetByIdOrDefault("dawn").UltimateSkill : AnimeSkillCatalog.GetByIdOrDefault("dawn").BasicSkill);
        IsFilm = skill.IsUltimate && skill.SkillId != AnimeSkillCatalog.BugSlashId && !fullCombo;
        UseEyeArt = IsDawn && IsFilm && AnimeSkillCatalog.IsDawnLook(recipe) && recipe.True3D is
        { MaterialTintStrength: 0, RenderStyle: True3DRenderStyle.GenshinCel, RightEyeHex: null, LeftEyeClose: 0, RightEyeClose: 0 };
        Primary = True3DMeshAccumulator.HexToLinear(skill.PrimaryHex, new(.18f, .75f, .88f));
        Accent = True3DMeshAccumulator.HexToLinear(skill.SecondaryHex, new(.95f, .72f, .41f));
        var first = PerformanceProfiles.Resolve(skill, !builtin);
        static Beat MakeBeat(PerformanceProfile profile)
        {
            var clip = VrmaVmdMotionLoader.GetBuiltinOrDefault(profile.ClipId);
            float hit = True3DSkeletonAnimator.ContactTime(clip.Id);
            return new(profile, clip, hit > 0f ? hit : clip.DurationSec * .44f);
        }
        if (IsDawn && !IsFilm)
        {
            _beats = [MakeBeat(new("dawn_1", SummonWeaponKind.Katana,.65f,.30f,1)),
                      MakeBeat(new("dawn_2", SummonWeaponKind.Katana,.78f,.37f,2)),
                      MakeBeat(new("dawn_3", SummonWeaponKind.Katana,1.12f,.65f,3))];
        }
        else if (IsFilm || skill.SkillId == AnimeSkillCatalog.BugSlashId)
            _beats = [MakeBeat(first)];
        else
        {
            bool blade = first.Weapon is SummonWeaponKind.Katana or SummonWeaponKind.TwinKatanas or SummonWeaponKind.GreatSword
                or SummonWeaponKind.FireSpear or SummonWeaponKind.WoodenSword;
            _beats = [MakeBeat(first), MakeBeat(new(blade ? "combo_slash_2" : "skill_coin_flick", first.Weapon,.78f,.37f,first.Variant+1)),
                MakeBeat(new(blade ? "combo_slash_3" : "skill_heavy_punch", first.Weapon,1.12f,.65f,first.Variant+2))];
        }
        _count = fullCombo ? _beats.Length : 1;
    }

    public float EndOf(int count)
    {
        float result = 0f;
        for (int i = 0; i < Math.Min(count, _beats.Length); i++) result += _beats[i].Profile.DurationSec;
        return result;
    }

    public PerformanceProfile BeatProfile(int index) => _beats[index].Profile;
    public static float Ease(float a, float b, float t)
    {
        float f = Math.Clamp((t - a) / (b - a), 0, 1);
        return f * f * (3 - 2 * f);
    }

    public PerformanceFrame Sample(float seconds, int count = 0)
    {
        if (count == 0) count = _count;
        float length = EndOf(count);
        float t = Math.Clamp(seconds, 0, length);
        int step = 0;
        while (step + 1 < count && t >= EndOf(step + 1)) step++;
        float local = t - EndOf(step);
        var (p, clip, contact) = _beats[step];
        float hit = p.ImpactSec, after = local - hit, dur = p.DurationSec;
        bool hero = IsDawn && IsFilm;
        float hitStop = Skill.EnableBulletTime || step == 2 ? Math.Min(hero ? .14f : .065f, (dur - hit) * .18f) : 0;
        float phase = after <= 0 ? local / Math.Max(.001f, hit) : Math.Max(0, after - hitStop) / (dur - hit - hitStop);
        float poseT = after <= 0 ? contact * phase : contact + (clip.DurationSec - contact) * phase;
        float impact = hero ? Ease(-.012f, 0, after) * (1 - Ease(.09f, .14f, after)) : 1 - Ease(.023f, Skill.EnableImpactFrame ? .115f : .073f, MathF.Abs(after));
        float charge = Ease(0, hit, local) * (1 - Ease(.0f, .32f, after));
        float weight = Ease(0, Math.Min(.125f, hit * .4f), t) * (1 - Ease(length - Math.Min(.17f, (dur - hit) * .5f), length, t));
        float focus = weight * (1 - Ease(hit + .05f, dur - .04f, local));
        float wings = hero ? .08f + .32f * Ease(.45f, 1.32f, t) - .40f * Ease(1.38f, 2.38f, t) + Ease(2.66f, 3.38f, t) * (1 - Ease(4.02f, 5.08f, t))
            : weight * (.12f + .80f * Ease(-.26f, .2f, after) * (1 - Ease(.2f, .68f, after)));
        float dress = IsDawn ? hero ? Ease(1.17f, 1.98f, t) * (1 - Ease(4.09f, 4.88f, t)) : weight : 0;
        float eye = UseEyeArt ? Ease(.47f, .555f, t) * (1 - Ease(1.12f, 1.185f, t)) : 0;
        float blink = hero ? Math.Max(1 - Ease(0, .09f, Math.Abs(t - .48f)), 1 - Ease(0, .094f, Math.Abs(t - 4.64f))) : 0f;
        float gazeX = hero ? -.30f + .50f * Ease(.18f, 1.52f, t) - .36f * Ease(4.0f, 4.8f, t) : .19f * weight;
        float gazeY = hero ? .15f - .52f * Ease(.02f, .47f, t) + .38f * Ease(1.2f, 1.8f, t) + .25f * Ease(4, 4.68f, t) : -.04f;
        SummonWeaponKind weapon = hero && (t < 1.62f || t > 4.19f) ? SummonWeaponKind.None : p.Weapon;
        bool blade = weapon is SummonWeaponKind.Katana or SummonWeaponKind.TwinKatanas or SummonWeaponKind.GreatSword
                          or SummonWeaponKind.WoodenSword or SummonWeaponKind.FireSpear;
        float trail = blade ? Ease(-.19f, -.035f, after) * (1 - Ease(.06f, .24f, after)) : 0;
        Shot camera = hero ? DawnShot(t) : IsFilm ? PerformanceProfiles.Camera(Skill.Archetype, p, local) :
            new Shot((step == 1 ? -1 : 1) * (-16 + 32 * Ease(-.17f, .18f, after)), 5f - 10f * charge, .43f - .068f * charge, -.86f + .23f * charge, 0f, -2.5f * charge);
        return new(clip, Math.Clamp(poseT, 0, clip.DurationSec), camera, t, length, after, impact, charge, Math.Clamp(wings, 0, 1), dress, eye,
            gazeX, gazeY, blink, focus, weight, weapon, trail, step, p.Variant);
    }

    // Holds and cuts are deliberate: no universal spinning orbit during a strike.
    private static Shot DawnShot(float t)
    {
        if (t < .52f) return new(13f - 7f * Ease(0, .5f, t), 4f, 1.24f + .45f * Ease(.14f, .5f, t), -.045f, .09f, 0);
        if (t < 1.15f) return new(-8, 1, 3.02f, .225f, -.06f, -3);
        if (t < 2.10f)
        {
            float a = Ease(1.15f, 2.1f, t);
            return new(39 - 62 * a, -7 - 4 * a, 1.03f - .58f * a, -.24f - .69f * a, .13f - .19f * a, 3 - 6 * a);
        }
        if (t < 2.64f) return new(-53f + 7 * Ease(2.1f, 2.64f, t), -6f, .44f, -.93f, -.11f, 3f);
        if (t < 3.06f)
        {
            float a = Ease(2.64f, 2.92f, t);
            return new(-31 + 47 * a, -6, .71f - .33f * a, -.64f + .02f * a, -.17f + .20f * a, -9 + 8 * a);
        }
        if (t < 4.20f)
        {
            float a = Ease(3.06f, 4.2f, t);
            return new(19 - 14 * a, -4 + 5 * a, .39f - .012f * a, -.67f - .13f * a, -.12f - .05f * a, 2f * (1 - a));
        }
        float c = Ease(4.2f, 5.2f, t);
        return new(-18 + 18 * c, 3f, 1.02f + .27f * c, -.21f + .15f * c, .14f * (1 - c), 0f);
    }
}

internal sealed class PerformanceDirector(PerformanceTimeline timeline, bool fullCombo = false)
{
    private int _count = fullCombo ? timeline.Steps : 1;
    public float Position { get; private set; }
    public bool Paused { get; set; }
    public float Speed { get; set; } = 1f;
    public float Length => timeline.EndOf(_count);
    public bool Done => Position >= Length;
    public PerformanceFrame Frame => timeline.Sample(Position, _count);
    public void Seek(float progress) => Position = Math.Clamp(progress, 0, 1) * Length;
    public void Advance(float dt)
    {
        if (!Paused) Position = Math.Min(Length, Position + Math.Max(0, dt) * Speed);
    }
    public void BufferNext() => _count = Math.Min(timeline.Steps, _count + 1);
}
