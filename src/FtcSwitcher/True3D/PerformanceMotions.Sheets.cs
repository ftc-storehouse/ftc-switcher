namespace FtcSwitcher.True3D;

internal static partial class PerformanceMotions
{
    private static readonly Arm Guard = new(.30f, -.53f, .51f, 45, 24, 6, 3, .73f);
    private static readonly Arm Fan = new(.86f, -.36f, .12f, 35, -22, 10, 0, .12f, 0, .84f);
    private static readonly Arm High = new(.57f, .55f, .48f, 62, 28, 6, -4, .96f);
    private static readonly Arm DrawBack = new(.72f, .16f, -.52f, 52, 33, 8, 0, .94f);
    private static readonly Arm Cross = new(-.50f, -.23f, .74f, 32, -44, 8, 4, .95f);
    private static readonly Arm Point = new(.02f, .07f, .93f, 14, -15, 0, 6, .80f, 1);
    private static readonly Arm Palm = new(.16f, -.32f, .68f, 28, -62, -12, 12, .06f, 0, .65f);
    private static readonly Arm Heart = new(-.19f, -.14f, .54f, 60, 18, -4, 4, .42f);
    private static readonly Leg Skip = new(46, 85, 12, 9);
    private static void Daily(Dictionary<string, HumanoidMotionClip> m)
    {
        Add(m, "idle_breath", "静息 · 微风", [Home(0),
            new(1.82f,new(.009f,0,0,2,-3,-1,1,3,-2,2),RestR with {Front=.17f},RestL),
            new(3.41f,new(-.008f,-.014f,0,-1,1,2,-1,-3,2,-1),RestR,RestL with {Front=.18f}),Home(4.68f)],
            [new(0), new(1.9f, 6, LookX: .16f), new(3.58f, 2, LookY: .12f), new(4.68f)], loop: true);
        Arm hello = new(.50f, .48f, .46f, 73, 17, 0, -18, .06f, 0, .74f);
        Arm wave = hello with { Out = .25f, Up = .55f, Bend = 28 };
        Add(m, "wave_hello", "回眸 · 挥手", [Home(0),new(.27f,new(Turn:14,Tilt:7),Guard,RestL),
            new(.56f,new(.06f,0,0,-7,4,4,7,6,-6,8),hello,RestL),
            new(.80f,new(Lean:6,Tilt:7),wave,RestL),new(1.04f,new(Lean:4,Tilt:9),hello,RestL),
            new(1.24f,new(Lean:6,Tilt:9),wave,RestL),new(1.6f,new(Nod:6),Guard,RestL),Home(1.96f)],
            [new(0), new(.36f, 30), new(.78f, 50, 0, 0, .23f), new(1.31f, 54, .84f), new(1.56f, 24), new(1.96f)], upper: true);
        Add(m, "happy_jump", "跃起 · 欢呼", [Home(0),new(.26f,new(0,-.24f,Pitch:18,Nod:-8),Guard,Guard),
            new(.54f,new(.02f,.34f,0,12,-8,-9,-6,0,-5,6),High,High,Skip,new(6,25,18),Curve.Out),
            new(.72f,new(0,.39f,Lean:5),High,Fan,Skip,new(15,34,17)),
            new(.99f,new(0,-.15f,Pitch:12),Fan,Fan,Ease:Curve.In),Home(1.45f)],
            [new(0), new(.22f, 2, 1), new(.46f, 53, 0, 0, .36f), new(.85f, 61, .9f, 0, .25f), new(1.45f)],
            [new(0), new(.24f), Air(.36f), Air(.88f), new(1.03f)], .54f, framing: 1);
        var chin = new Arm(-.17f, .05f, .43f, 49, 62, -20, 12, .84f, 1);
        Add(m, "thinking_chin", "托腮 · 思索", [new(0,new(.05f,-.02f,Twist:9,Turn:-13,Nod:9),chin,Cross),
            new(1.58f,new(.05f,-.04f,Twist:10,Turn:-21,Nod:2,Tilt:9),chin with {Up=.10f},Cross),
            new(3.2f,new(.05f,-.02f,Twist:9,Turn:-13,Nod:9),chin,Cross)],
            [new(0, -6, LookX: .25f), new(1.5f, -4, 0, -8, 0, -.38f, -.32f), new(3.2f, -6, LookX: .25f)], loop: true, upper: true);
        Add(m, "stretch_yawn", "晨起 · 伸展", [Home(0),new(.56f,new(Nod:12),Heart,Heart),
            new(1.36f,new(Pitch:-8,Lean:7,Nod:-16),High,High),new(2.09f,new(Lean:-6,Nod:-6),High,Fan),
            new(2.48f,new(Nod:5),Fan,RestL),Home(3.08f)],
            [new(0), new(.65f, 2, .8f), new(1.43f, 11, 1, -15, .51f), new(2.14f, 15, .6f), new(3.08f)], framing: .70f);
        Add(m, "sleepy_nod", "困意 · 点头", [Home(0),new(1.67f,new(Pitch:5,Nod:12,Tilt:-8),RestR,RestL),
            new(2.05f,new(Pitch:12,Nod:24,Tilt:-12),RestR,RestL,Ease:Curve.In),
            new(2.39f,new(Pitch:-3,Nod:-9),RestR,RestL,Ease:Curve.Out),Home(3.76f)],
            [new(0), new(1.66f, 0, .9f), new(2.15f, 0, 1), new(2.39f, -9, 0, -12, .12f), new(3.76f)], loop: true);
        Leg near = new(86, 63, 12), far = new(87, 107, -8);
        Add(m, "sit_edge", "窗沿 · 晃腿", [new(0,new(Pitch:5,Lean:-3),RestR,RestL,near,far),
            new(.93f,new(Pitch:6,Lean:4,Tilt:5),RestR,RestL,far,near),
            new(1.86f,new(Pitch:5,Lean:-3),RestR,RestL,near,far)],
            [new(0, 9), new(.98f, 14), new(1.86f, 9)], [Air(0)], loop: true, framing: .77f);
        Add(m, "peek_side", "探头 · 偷看", [new(0,new(Lean:7,Turn:-7),Guard,Heart),
            new(.69f,new(-.12f,0,0,9,-12,6,19,12,4,9),Palm,Heart),new(1.66f,new(-.12f,Lean:18,Turn:19,Tilt:8),Palm,Heart),
            new(2.52f,new(Lean:7,Turn:-7),Guard,Heart)], [new(0), new(.83f, 8, 0, 0, .13f, -.56f), new(2.52f)], loop: true);
        Add(m, "dance_groove", "踏拍 · 摇摆", [new(0,new(-.14f,-.03f,0,-14,20,4,8),Guard,Fan),
            new(.33f,new(0,-.13f,Pitch:9),Heart,Heart),new(.66f,new(.14f,-.03f,0,14,-20,4,-8),Fan,Guard),
            new(.99f,new(0,-.11f,Nod:8),Guard,Guard),new(1.32f,new(-.14f,-.03f,0,-14,20,4,8),Guard,Fan)],
            [new(0, 17), new(.66f, 32, 0, 0, .14f), new(1.32f, 17)], hit: .66f, loop: true, framing: .92f);
        Add(m, "spin_hero", "转身 · 定势", [Home(0),new(.26f,new(0,-.18f,Hip:-38,Twist:-22),Cross,Fan),
            new(.56f,new(0,.12f,Hip:70,Twist:19),Fan,Fan,Skip,default,Curve.Flow),
            new(.76f,new(0,.17f,Hip:181,Twist:23),Guard,Fan,Skip,default,Curve.Flow),
            new(.98f,new(0,.03f,Hip:302,Twist:24,Turn:30),DrawBack,Heart,default,Skip,Curve.Flow),
            new(1.14f,new(.08f,-.18f,Hip:381,Twist:12,Turn:-34),Fan,Guard),Home(1.76f)],
            [new(0), new(.32f, -14), new(1.14f, 8), new(1.76f)], [new(0), Air(.34f), Air(1.04f), new(1.2f)], 1.14f, framing: 1);
    }

    private static void Combat(Dictionary<string, HumanoidMotionClip> m)
    {
        void Strike(string id, string title, Arm draw, Arm strike, Arm support, Arm finish, float turn, float hit, float duration,
            float lift = 0, float lean = 0, bool magic = false)
        {
            float direction = Math.Sign(turn);
            var wind = new Body(-direction * .12f, -.14f, -.04f, -turn * .67f, -turn * .41f, 7, -lean, turn * .65f, 5);
            var hitPose = new Body(.10f * direction, lift - .085f, .15f, turn * .65f, turn * .49f, 13, lean, -turn * .76f, -10);
            Add(m, id, title, [Home(0),new(hit*.43f,new(0,-.05f,Twist:-turn*.45f),Guard,Heart),
                new(hit*.75f,wind,draw,magic?Palm:Fan),new(hit*.87f,wind with {Y=-.18f},draw,support),
                new(hit,hitPose,strike,support,lift>0?Skip:default,default,Curve.Strike),
                new(hit+(duration-hit)*.25f,hitPose with {Pitch=18,Y=-.16f},finish,magic?Palm:Fan,Ease:Curve.Out),
                new(duration*.88f,new(Nod:6,Hip:turn*.4f),Guard,RestL),Home(duration)],
                [new(0), new(hit * .56f, -18, 0, 14), new(hit, -31, 0, 25, .22f), new(duration * .81f, -8, 0, 8), new(duration)],
                lift > 0 ? [new(0), new(.8f * hit), Air(.93f * hit), Air(hit + .04f), new(hit + .19f)] : [new(0),
                    new(hit*.78f,new(.16f,0,.12f),new(-.16f,0,-.1f)),new(duration*.8f,new(.16f,0,.12f),new(-.16f,0,-.1f)),new(duration)],
                hit, framing: 1, combat: true);
        }
        Strike("combo_slash_1", "流刃 · 横斩", DrawBack, Cross, Guard, Cross with { Up = -.48f }, 35, .32f, .72f, lean: -8);
        Strike("combo_slash_2", "流刃 · 上挑", Cross, High, Fan, DrawBack, -42, .41f, .85f, lean: 13);
        Strike("combo_slash_3", "流刃 · 重劈", High, Point, Heart, Guard, 27, .60f, 1.12f, .26f);
        Strike("skill_iaijutsu", "藏锋 · 拔刀", Cross, DrawBack, Heart, Fan, -49, .68f, 1.38f, lean: 10);
        Strike("skill_domain", "结印 · 开界", Heart, Point with { Point = 2 }, Heart, Palm, 12, .86f, 1.68f, magic: true);
        Strike("skill_hollow_purple", "凝核 · 弹指", Guard, Point, Fan, Palm, 22, .84f, 1.64f, lean: -6, magic: true);
        Strike("skill_beam_charge", "双掌 · 贯流", Heart, Palm with { Front = .92f, Out = -.19f }, Palm with { Front = .90f, Out = -.10f }, Guard, 16, .74f, 1.62f, magic: true);
        Strike("skill_heavy_punch", "踏步 · 破阵", DrawBack, Point with { Point = 0, Curl = 1 }, Heart, Cross, 37, .47f, 1.05f, lean: -10);
        Strike("skill_staff_cast", "星咏 · 引光", High, Guard, Fan, RestR, -25, .95f, 1.92f, lean: 8, magic: true);
        Strike("skill_coin_flick", "蓄势 · 弹射", Palm, Point with { Bend = -16 }, DrawBack, Guard, 24, .52f, 1.21f, lean: 9, magic: true);
    }

    private static void Dawn(Dictionary<string, HumanoidMotionClip> m)
    {
        var ready = new Body(-.05f, -.12f, .06f, -23, -18, 10, 7, 28, -6);
        var cut = new Body(.15f, -.12f, .14f, 27, 18, 12, -11, -28, -9);
        var high = new Body(-.09f, .09f, 0, -32, -22, -8, 7, 29, 4);
        var edge = Cross with { Up = -.44f, Front = .66f };
        var wing = Fan with { Up = .08f };
        var rest = new MotionPlant(0);
        MotionPlant Stance(float t) => new(t, new(.20f, 0, .15f), new(-.19f, 0, -.17f));
        MotionFace fierce(float t) => new(t, -29, 0, 24, .13f);
        Add(m, "dawn_1", "掠羽", [Home(0),new(.15f,ready,DrawBack,Heart),
            new(.23f,ready with {Pitch=15},DrawBack,Guard),new(.30f,cut,Cross,Fan,Ease:Curve.Strike),
            new(.40f,cut with {Lean=-15},edge,wing,Ease:Curve.Out),new(.65f,cut with {Pitch=5},edge,Guard)],
            [new(0), fierce(.28f), new(.65f, -14)], [rest, Stance(.18f)], .30f, framing: 1, combat: true);
        Add(m, "dawn_2", "回岚", [new(0,cut with {Pitch=5},edge,Guard),new(.23f,cut with {Y=-.25f},edge,Fan),
            new(.37f,high,High,wing,Skip,default,Curve.Strike),new(.56f,high with {Y=.02f},DrawBack,Fan),
            new(.78f,ready,Guard,Fan)], [new(0, -14), fierce(.37f), new(.78f, -12)], [Stance(0), Stance(.23f), Air(.34f), Air(.48f), Stance(.67f)], .37f, framing: 1, combat: true);
        Add(m, "dawn_3", "坠星", [new(0,ready,Guard,Fan),new(.19f,ready with {Y=-.27f},High,Heart),
            new(.41f,high with {Y=.42f},High,wing,Skip,new(12,34,15),Curve.Out),new(.55f,high with {Y=.35f},High,Fan,Skip),
            new(.65f,cut with {Y=-.32f,Pitch=27},edge,DrawBack,Ease:Curve.Strike),
            new(.79f,cut with {Y=-.34f,Pitch=29},Guard,Fan),Home(1.12f)],
            [new(0, -12), fierce(.62f), new(.82f, -9), new(1.12f)], [Stance(0), Stance(.19f), Air(.31f), Air(.58f), Stance(.66f), Stance(.88f), new(1.12f)], .65f, framing: 1, combat: true);
        Add(m, "dawn_ultimate", "一羽破晓", [Home(0),new(.46f,new(Turn:-13,Nod:-9,Tilt:-5),Palm,RestL),
            new(1.12f,new(Lean:6,Turn:14,Nod:7),Heart,Heart),new(1.40f,new(0,-.08f,Hip:16,Twist:12,Nod:19),Heart,Cross),
            new(1.91f,new(.05f,.06f,Hip:-13,Twist:6,Pitch:-12,Nod:-12),Fan,wing,new(15,32,10),new(0,16,16),Curve.Out),
            new(2.24f,ready,Guard,Fan),new(2.56f,ready with {Y=-.24f,Pitch=22},Cross,Heart),
            new(2.76f,cut with {Y=-.22f,Hip=19},edge with {Up=-.58f},Heart,Ease:Curve.In),
            new(2.92f,high with {Y=.07f,Lean=14},High,DrawBack,new(34,57,19),default,Curve.Strike),
            new(3.22f,high with {Y=.24f,Lean=7},DrawBack,Fan,Skip,new(8,22,16),Curve.Out),
            new(3.9f,new(.06f,.1f,Hip:-18,Twist:7,Pitch:-6,Turn:14),Fan,wing,new(13,37,10),new(0,12,10)),
            new(4.29f,new(Turn:-18,Nod:9),Palm with {Up=-.10f},RestL),new(4.71f,new(Turn:-13,Nod:6,Tilt:5),Palm with {Up=-.07f},Heart),Home(5.2f)],
            [new(0),new(.45f,0,0,-6,.10f),new(1.12f,-17),new(1.42f,-20,.92f),new(1.9f,-24,0,14),
             new(2.60f,-31,0,26),fierce(2.92f),new(3.59f,-15),new(4.29f,4),new(4.87f,25),new(5.2f)],
            [rest, new(1.38f), Air(1.73f), Air(2), Stance(2.22f), Stance(2.76f), Air(2.91f), Air(3.97f), new(4.28f)],
            2.92f, framing: 1, combat: true);
    }
}
