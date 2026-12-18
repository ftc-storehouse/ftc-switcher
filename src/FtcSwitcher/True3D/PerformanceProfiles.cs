namespace FtcSwitcher.True3D;

internal readonly record struct PerformanceProfile(
    string ClipId, SummonWeaponKind Weapon, float DurationSec, float ImpactSec, int Variant);

internal readonly record struct Shot(float Yaw, float Pitch, float Zoom, float TargetY, float OffsetX, float Roll);

internal static class PerformanceProfiles
{
    private const string Sweep = "combo_slash_1", Lift = "combo_slash_2", Drop = "combo_slash_3";
    private const string Draw = "skill_iaijutsu", Seal = "skill_domain", Point = "skill_hollow_purple";
    private const string Charge = "skill_beam_charge", Drive = "skill_heavy_punch", Raise = "skill_staff_cast";
    private const string Flick = "skill_coin_flick", Turn = "spin_hero", Leap = "happy_jump";
    private const string Wave = "wave_hello", Dance = "dance_groove";

    // 本表独立于 AllPacks 的顺序。接触是绝对秒数，不是动作原始关键帧的百分比。
    // R 另标注机位修正(度)、横向留白(屏宽)、切点松紧。Q 不占用电影摄影机。
    private readonly record struct Cue(string Id, string Clip, float Duration, float Impact,
        int Bearing = 0, float Space = 0, float Timing = 0);

    private static readonly Cue[] Cues =
    [
        new("gojo_q",          Drive,  .81f, .32f),
        new("gojo_r",          Point, 5.32f, 3.08f,  -8,  .042f,  .22f), // 静止指尖，偏心收束
        new("sukuna_q",        Draw,   .74f, .26f),
        new("sukuna_r",        Sweep, 4.36f, 2.18f,  14, -.046f, -.28f), // 右起横扫
        new("yuji_q",          Lift,   .73f, .35f),
        new("yuji_r",          Drive, 4.28f, 2.23f, -13,  .050f,  .18f), // 贴地直入
        new("geto_q",          Seal,   .96f, .46f),
        new("geto_r",          Charge,5.68f, 3.51f,  12, -.052f, -.26f),
        new("tanjiro_q",       Lift,   .78f, .37f),
        new("tanjiro_r",       Drop,  4.91f, 2.83f,   9, -.024f,  .16f),
        new("nezuko_q",        Drive,  .84f, .34f),
        new("nezuko_r",        Turn,  4.66f, 2.42f, -12,  .028f, -.21f),
        new("zenitsu_q",       Sweep,  .61f, .23f),
        new("zenitsu_r",       Draw,  4.12f, 2.47f,  16, -.056f, -.31f),
        new("rengoku_q",       Lift,   .90f, .44f),
        new("rengoku_r",       Drop,  5.16f, 2.94f, -11,  .052f,  .19f),
        new("luffy_q",         Sweep,  .76f, .29f),
        new("luffy_r",         Lift,  4.63f, 2.12f,   8, -.030f,  .29f),
        new("zoro_q",          Turn,   .95f, .47f),
        new("zoro_r",          Sweep, 4.58f, 2.55f, -14,  .047f, -.18f),
        new("nami_q",          Sweep,  .88f, .36f),
        new("nami_r",          Raise, 5.09f, 3.14f,   5, -.036f, -.20f),
        new("chopper_q",       Wave,   .92f, .40f),
        new("chopper_r",       Turn,  4.47f, 2.11f, -15,  .050f,  .26f),
        new("naruto_q",        Point,  .79f, .30f),
        new("naruto_r",        Drive, 4.83f, 2.65f,  13, -.045f, -.12f),
        new("itachi_q",        Point,  .91f, .33f),
        new("itachi_r",        Flick, 5.42f, 3.31f,   9, -.045f,  .25f),
        new("kakashi_q",       Sweep,  .67f, .27f),
        new("kakashi_r",       Seal,  4.84f, 2.61f, -15,  .018f, -.12f),
        new("sasuke_q",        Lift,   .75f, .36f),
        new("sasuke_r",        Draw,  4.39f, 2.57f,  12, -.037f, -.25f),
        new("frieren_q",       Lift,  1.02f, .49f),
        new("frieren_r",       Raise, 5.94f, 3.58f,   8, -.035f, -.29f), // 法杖升高后再切远景
        new("fern_q",          Drive,  .70f, .28f),
        new("fern_r",          Raise, 4.75f, 2.26f,  -6,  .042f,  .28f),
        new("anya_q",          Leap,   .89f, .39f),
        new("anya_r",          Point, 4.42f, 2.03f, -10,  .017f,  .32f),
        new("yor_q",           Lift,   .69f, .32f),
        new("yor_r",           Turn,  4.37f, 2.29f, -16,  .036f,  .20f),
        new("levi_q",          Drop,   .85f, .43f),
        new("levi_r",          Lift,  4.16f, 1.96f,   7,  .012f, -.16f),
        new("eren_q",          Charge,1.09f, .48f),
        new("eren_r",          Drop,  5.49f, 3.20f,   2, -.020f, -.32f),
        new("mikasa_q",        Sweep,  .65f, .26f),
        new("mikasa_r",        Turn,  4.26f, 2.16f,   4, -.055f,  .31f),
        new("nezha_q",         Lift,   .82f, .39f),
        new("nezha_r",         Drop,  4.72f, 2.56f, -15,  .043f,  .17f),
        new("nezha2_q",        Turn,  1.04f, .51f),
        new("nezha2_r",        Lift,  5.18f, 3.02f,   9,  .016f, -.17f),
        new("aobing_q",        Sweep,  .97f, .42f),
        new("aobing_r",        Lift,  5.31f, 3.11f, -12,  .041f, -.16f),
        new("wuxian_q",        Turn,  1.12f, .55f),
        new("wuxian_r",        Raise, 5.64f, 3.22f,  15, -.017f, -.26f),
        new("wangji_q",        Draw,   .93f, .34f),
        new("wangji_r",        Lift,  5.26f, 2.98f, -10,  .023f,  .15f),
        new("wu567_q",         Lift,   .64f, .30f),
        new("wu567_r",         Drop,  4.49f, 2.58f,  -6, -.022f, -.30f),
        new("fengbaobao_q",    Sweep,  .86f, .35f),
        new("fengbaobao_r",    Drop,  4.48f, 2.71f,  16, -.027f,  .29f),
        new("wangye_q",        Flick,  .87f, .36f),
        new("wangye_r",        Charge,5.77f, 3.32f,   3, -.010f, -.24f),
        new("tushanhonghong_q",Drive,  .71f, .29f),
        new("tushanhonghong_r",Sweep, 4.93f, 2.37f, -11,  .033f, -.29f),
        new("conan_q",         Point,  .68f, .24f),
        new("conan_r",         Drive, 4.08f, 2.14f,   5,  .016f,  .08f),
        new("kaitokid_q",      Turn,   .98f, .48f),
        new("kaitokid_r",      Flick, 4.96f, 2.76f,  13, -.050f,  .23f),
        new("haibara_q",       Seal,  1.11f, .57f),
        new("haibara_r",       Point, 5.36f, 2.89f,   9, -.048f,  .27f),
        new("denji_q",         Turn,   .83f, .41f),
        new("denji_r",         Sweep, 4.52f, 2.25f,  11, -.029f,  .22f),
        new("makima_q",        Flick,  .72f, .28f),
        new("makima_r",        Seal,  5.85f, 3.64f,   2, -.014f,  .32f),
        new("ichigo_q",        Draw,  1.05f, .40f),
        new("ichigo_r",        Lift,  5.24f, 2.82f, -10, -.012f,  .09f),
        new("goku_q",          Drive,  .94f, .38f),
        new("goku_r",          Charge,5.54f, 3.29f,  15, -.054f, -.31f),
        new("misaka_q",        Draw,   .66f, .24f),
        new("misaka_r",        Flick, 4.19f, 2.27f, -14,  .056f,  .24f),
        new("lelouch_q",       Point,  .77f, .29f),
        new("lelouch_r",       Seal,  5.58f, 3.16f,  16, -.044f, -.11f),
        new("killua_q",        Drive,  .60f, .22f),
        new("killua_r",        Turn,  4.04f, 1.86f,  11, -.051f,  .31f),
        new("sesshomaru_q",    Lift,   .91f, .45f),
        new("sesshomaru_r",    Draw,  5.11f, 2.69f,  15, -.028f,  .15f),
        new("inuyasha_q",      Drop,   1.08f, .54f),
        new("inuyasha_r",      Sweep, 4.85f, 2.50f,  15, -.048f, -.30f),
        new("gintoki_q",       Lift,   .80f, .39f),
        new("gintoki_r",       Drop,  4.64f, 2.74f,  -6, -.021f, -.25f),
        new("miku_q",          Wave,   .99f, .45f),
        new("miku_r",          Dance, 5.60f, 2.80f,  -4,  .043f,  .28f), // 踩正拍，尾段留白
        new("aihoshino_q",     Dance, 1.15f, .56f),
        new("aihoshino_r",     Leap,  4.80f, 2.40f,  12, -.026f,  .30f),
        new("bocchi_q",        Flick,  .88f, .37f),
        new("bocchi_r",        Drive, 4.32f, 2.05f,  -9,  .034f, -.28f),
        new("zerotwo_q",       Sweep,  .79f, .33f),
        new("zerotwo_r",       Drop,  4.88f, 2.78f,   6, -.019f, -.17f),
        new("rem_q",           Lift,   .95f, .46f),
        new("rem_r",           Drop,  5.06f, 2.93f, -16,  .016f,  .32f),
        new("emilia_q",        Sweep, 1.10f, .45f),
        new("emilia_r",        Raise, 5.82f, 3.39f,   3, -.016f, -.32f),
        new("asuna_q",         Drive,  .62f, .25f),
        new("asuna_r",         Draw,  4.24f, 2.39f,  -9,  .048f,  .17f),
        new("chisato_q",       Flick,  .70f, .29f),
        new("chisato_r",       Point, 4.21f, 1.97f,   4, -.048f, -.16f),
        new("mai_q",           Turn,  1.13f, .53f),
        new("mai_r",           Wave,  5.39f, 3.07f, -13,  .042f, -.24f),
        new("asuka_q",         Drop,   .96f, .48f),
        new("asuka_r",         Lift,  4.69f, 2.66f, -14,  .052f, -.24f),
        new("rei_q",           Raise, 1.16f, .51f),
        new("rei_r",           Drive, 5.28f, 2.96f,   2, -.015f,  .12f),
    ];

    // 0 is reserved for passthrough, including externally timed dawn choreography.
    private static readonly Dictionary<string, int> ById = Enumerable.Range(1, Cues.Length)
        .ToDictionary(i => Cues[i - 1].Id, StringComparer.OrdinalIgnoreCase);

    public static PerformanceProfile Resolve(SkillVfxDescriptor skill, bool custom = false)
    {
        if (custom || skill.SkillId is null || !ById.TryGetValue(skill.SkillId, out int variant))
            return new(skill.MotionClipId, skill.Weapon, skill.DurationSec, skill.DurationSec * skill.ImpactNormTime, 0);

        ref readonly var cue = ref Cues[variant - 1];
        return new(cue.Clip, skill.Weapon, cue.Duration, cue.Impact, variant);
    }

    public static Shot Camera(VfxMacroArchetype archetype, PerformanceProfile profile, float seconds)
    {
        var take = profile.Variant > 0 && profile.Variant <= Cues.Length ? Cues[profile.Variant - 1] : default;
        return ScoreCamera.Sample(archetype, profile, seconds, take.Bearing, take.Space, take.Timing);
    }
}
