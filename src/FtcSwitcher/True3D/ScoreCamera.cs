namespace FtcSwitcher.True3D;

// 镜头坐标：开场 -1，命中 0，收势 1。切镜前的空白是静帧，不补间穿越机位。
internal static class ScoreCamera
{
    private enum Move { Glide, Cut, Accelerate, Brake }
    private readonly record struct Key(float At, float Yaw, float Pitch, float Zoom, float Y,
        float X = 0, float Roll = 0, Move In = Move.Glide)
    {
        public Shot Pose => new(Yaw, Pitch, Zoom, Y, X, Roll);
    }

    // 断线：目光 → 负空间中的剪影，短距离横移，断开后才揭示远景。
    private static readonly Key[] Split =
    [
        new(-1,    29,   4, 1.04f,  .04f, -.10f),
        new(-.69f, 17,   1, 1.31f,  .12f, -.08f),
        new(-.62f,-12,   1, 2.32f,  .23f,  .07f, -2, Move.Cut),
        new(-.38f,-52,  -5,  .55f, -.39f, -.12f,  3, Move.Cut),
        new(-.10f,-43,  -6,  .58f, -.37f, -.12f,  2),
        new(0,    -18,  -4,  .55f, -.40f,  .08f, -3, Move.Accelerate),
        new(.14f,  11,   2,  .48f, -.42f,  .12f,  0, Move.Cut),
        new(.63f,   7,   2,  .53f, -.40f,  .10f),
        new(.73f, -21,   3, 1.05f,  .05f, -.08f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 折返：两次反打而非持续旋转，刃口掠过后让画面追上人物。
    private static readonly Key[] Flurry =
    [
        new(-1,   -18,   6,  .71f, -.22f, -.08f),
        new(-.77f, 19,   2, 1.88f,  .20f,  .09f,  4, Move.Cut),
        new(-.60f, 13,   1, 2.18f,  .22f,  .06f),
        new(-.52f,-38,   8,  .66f, -.29f, -.13f, -5, Move.Cut),
        new(-.32f,-10,   3,  .60f, -.34f,  .06f, -2, Move.Brake),
        new(-.19f, 43,  -6,  .59f, -.36f,  .12f,  5, Move.Cut),
        new(0,     26,  -4,  .53f, -.38f, -.08f,  3),
        new(.24f,   9,  -1,  .50f, -.40f, -.11f,  0, Move.Brake),
        new(.50f, -26,   1,  .84f, -.10f,  .05f, -2, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 落锤：由俯视切到贴地仰视，落点锁死后向后卸力。
    private static readonly Key[] Hammer =
    [
        new(-1,    21,  16,  .58f, -.35f, -.06f),
        new(-.67f, 14,   7,  .94f, -.04f, -.05f),
        new(-.61f, -8,   3, 2.08f,  .20f,  .02f,  0, Move.Cut),
        new(-.37f,-37, -12,  .53f, -.40f, -.10f,  3, Move.Cut),
        new(-.13f,-29, -10,  .55f, -.40f, -.08f,  2),
        new(0,    -12,  -8,  .61f, -.32f, -.02f,  0, Move.Accelerate),
        new(.16f,  -8,  -6,  .48f, -.41f, -.03f,  0, Move.Brake),
        new(.44f,  22,   7,  .57f, -.40f,  .06f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 贯流：顺着束流轴线推进，侧切留出发射方向，后坐只拉焦距。
    private static readonly Key[] Beam =
    [
        new(-1,   -24,   2,  .79f, -.16f,  .08f),
        new(-.70f, -4,   1, 1.13f,  .06f,  .01f),
        new(-.64f,  6,   1, 2.24f,  .23f, -.03f,  0, Move.Cut),
        new(-.43f, 45,  -7,  .59f, -.32f, -.13f, -2, Move.Cut),
        new(-.12f, 33,  -5,  .71f, -.23f, -.14f, -2),
        new(0,     35,  -5,  .56f, -.37f, -.14f, -2, Move.Accelerate),
        new(.28f,  35,  -5,  .48f, -.39f, -.14f, -2, Move.Brake),
        new(.60f,  -9,   0,  .80f, -.10f,  .04f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 天幕：围绕结印缓行一段弧线，正面轴对称构图定格，向上揭幕。
    private static readonly Key[] Portal =
    [
        new(-1,   -42,   7,  .67f, -.27f, -.06f),
        new(-.54f,  6,  -3, 1.05f,  .04f,  .03f),
        new(-.49f,  0,   2, 1.89f,  .19f,     0,  0, Move.Cut),
        new(-.26f,  0,   0, 2.07f,  .23f),
        new(-.18f,  0,  -7,  .63f, -.27f,     0,  0, Move.Cut),
        new(0,      0,  -9,  .51f, -.36f),
        new(.42f,   0,   5,  .47f, -.41f),
        new(.63f,  25,  -1,  .91f, -.02f, -.11f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 蚀：长焦先行，空间逐步挤窄。远景切入后延迟半拍再回拉。
    private static readonly Key[] Gravity =
    [
        new(-1,    -8,   4, 1.81f,  .18f,  .04f),
        new(-.71f, -3,   1, 2.35f,  .24f),
        new(-.58f, 36,  14,  .48f, -.43f, -.11f,  5, Move.Cut),
        new(-.27f, 12,   7,  .79f, -.14f, -.04f,  2),
        new(-.08f,  0,   0, 1.42f,  .12f,     0,  0, Move.Accelerate),
        new(0,    -25,  -5,  .49f, -.42f,  .09f, -3, Move.Cut),
        new(.38f,  -6,   4,  .54f, -.40f,  .03f),
        new(.66f,  17,   2, 1.19f,  .10f, -.06f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 霜：低处抬升，停留在视线，再让冰晶向留白的上半幅生长。
    private static readonly Key[] Frost =
    [
        new(-1,    17,  -9,  .54f, -.42f, -.07f),
        new(-.64f,  7,  -2,  .96f,  .02f, -.07f),
        new(-.55f,-19,   1, 2.12f,  .24f,  .09f,  0, Move.Cut),
        new(-.27f,-33,   8,  .61f, -.30f,  .08f,  0, Move.Cut),
        new(0,    -22,   3,  .52f, -.33f,  .08f),
        new(.45f, -18,  -5,  .49f, -.35f,  .08f),
        new(.68f,  12,   1, 1.30f,  .11f, -.05f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 焰：轻微倾斜随上扬轨迹展开，爆发之后恢复水平。
    private static readonly Key[] Flame =
    [
        new(-1,    30,   5,  .79f, -.15f, -.08f, -2),
        new(-.74f, 16,   2, 1.17f,  .09f, -.06f, -3),
        new(-.66f,-11,   0, 2.21f,  .21f,  .06f,  2, Move.Cut),
        new(-.42f,-46,  -4,  .57f, -.41f, -.08f,  6, Move.Cut),
        new(-.16f,-35,  -6,  .59f, -.36f, -.04f,  4),
        new(0,      8, -11,  .54f, -.34f,  .07f, -4),
        new(.31f,  19,  -3,  .48f, -.40f,  .11f,  0, Move.Brake),
        new(.55f, -14,   5,  .84f, -.08f, -.03f,  0, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 换位：近景视线引向画外，匹配剪辑将主体移至画面另一侧。
    private static readonly Key[] Illusion =
    [
        new(-1,    -8,   1, 1.13f,  .08f,  .10f),
        new(-.81f,-18,   1, 1.34f,  .12f,  .13f),
        new(-.70f, 21,   4, 1.99f,  .23f, -.12f,  2, Move.Cut),
        new(-.45f, 12,   1, 2.06f,  .22f, -.09f),
        new(-.32f,-32,   7,  .56f, -.39f, -.12f,  0, Move.Cut),
        new(0,     32,   7,  .56f, -.39f,  .12f,  0, Move.Cut),
        new(.34f,  14,   2,  .65f, -.28f,  .08f),
        new(.53f, -11,   3, 1.16f,  .08f, -.09f, -2, Move.Cut),
        new(1,      0,   2,  .96f,  .02f),
    ];

    // 采样：三个离散取景级别，代替抖动滤镜。余波一镜落稳。
    private static readonly Key[] Digital =
    [
        new(-1,     0,   2,  .58f, -.39f),
        new(-.76f, 16,   2, 1.07f,  .05f, -.09f,  0, Move.Cut),
        new(-.55f, -7,   1, 2.28f,  .24f,  .05f,  0, Move.Cut),
        new(-.29f,-25,  11,  .72f, -.23f,  .09f, -4, Move.Cut),
        new(-.11f,  0,   0, 1.12f,  .04f,     0,  0, Move.Cut),
        new(0,     16,  -6,  .50f, -.41f, -.08f,  0, Move.Cut),
        new(.26f, -15,   3,  .69f, -.23f,  .08f,  0, Move.Cut),
        new(.88f,   0,   2,  .96f,  .02f),
    ];

    public static Shot Sample(VfxMacroArchetype family, PerformanceProfile profile, float seconds,
        int bearing, float space, float timing)
    {
        var keys = family switch
        {
            VfxMacroArchetype.DimensionScreenSplit => Split,
            VfxMacroArchetype.MultiSlashFrenzy => Flurry,
            VfxMacroArchetype.VoronoiScreenShatter => Hammer,
            VfxMacroArchetype.MegaPiercingBeam => Beam,
            VfxMacroArchetype.DomainExpansionPortal => Portal,
            VfxMacroArchetype.BlackHoleDevour => Gravity,
            VfxMacroArchetype.FrostFreezeShatter => Frost,
            VfxMacroArchetype.AmaterasuBlackFlame => Flame,
            VfxMacroArchetype.KaitoHeistIllusion => Illusion,
            VfxMacroArchetype.GlitchPixelCollapse => Digital,
            _ => null
        };
        if (keys is null || !(profile.DurationSec > 0)) return new(0, 2, .56f, -.4f, 0, 0);

        float hit = Math.Clamp(profile.ImpactSec, 0, profile.DurationSec);
        float hold = Math.Min(.095f, (profile.DurationSec - hit) * .25f);
        float t = Math.Clamp(seconds, 0, profile.DurationSec);
        // Imported clips can hit at 50 ms: don't squeeze a whole montage into three frames.
        float u = t < hit && hit >= .75f ? (t - hit) / hit : t <= hit + hold ? 0 :
            (t - hit - hold) / (profile.DurationSec - hit - hold);
        u += timing * u * (1 - Math.Abs(u));
        Shot pose = Interpolate(keys, u);
        // Near a face, preserve eyeline. At the end, converge to the neutral stage camera.
        float bias = Math.Clamp((1 - u) * 3, 0, 1) / Math.Max(1, pose.Zoom);
        return pose with { Yaw = pose.Yaw + bearing * bias, OffsetX = Math.Clamp(pose.OffsetX + space * bias, -.2f, .2f) };
    }

    private static Shot Interpolate(Key[] keys, float t)
    {
        for (int i = 1; i < keys.Length; i++)
        {
            ref readonly var b = ref keys[i];
            if (t >= b.At) continue;
            ref readonly var a = ref keys[i - 1];
            if (b.In == Move.Cut) return a.Pose;
            float f = (t - a.At) / (b.At - a.At);
            f = b.In switch
            {
                Move.Accelerate => f * f,
                Move.Brake => 1 - (1 - f) * (1 - f),
                _ => f * f * (3 - 2 * f)
            };
            return new(float.Lerp(a.Yaw, b.Yaw, f), float.Lerp(a.Pitch, b.Pitch, f),
                float.Lerp(a.Zoom, b.Zoom, f), float.Lerp(a.Y, b.Y, f),
                float.Lerp(a.X, b.X, f), float.Lerp(a.Roll, b.Roll, f));
        }
        return keys[^1].Pose;
    }
}
