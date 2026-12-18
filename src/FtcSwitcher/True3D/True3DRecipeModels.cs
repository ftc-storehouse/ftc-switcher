using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal enum True3DRenderStyle
{
    GenshinCel = 0,     // 二次元三渲二（默认）
    PvcFigure = 1,      // 正版 PVC 手办磨砂
    PorcelainJade = 2,  // 清透白瓷玉感
    CyberRim = 3,       // 赛博霓虹强边光
    InkWash3D = 4,      // 国风立体水墨
    HoloMesh = 5        // 科幻全息线框混合
}

internal enum True3DFaceBase
{
    MelonSeed = 0,      // 精致瓜子脸
    SoftOval = 1,       // 柔和鹅蛋脸
    YouthCute = 2,      // 软萌幼态脸
    ShonenSharp = 3,    // 少年棱角脸
    CatShortChin = 4,   // 猫系短下巴
    CoolSlender = 5,    // 高冷修长脸
    DollPlush = 6,      // 精致人偶脸
    GuofengJade = 7     // 国风玉面
}

internal enum True3DEarKind
{
    Human = 0,
    ElfLong = 1,
    PointedPixie = 2,
    CatEars = 3,
    FoxEars = 4,
    LopBunny = 5,
    MechaEars = 6
}

internal enum True3DMouthOverlay
{
    None = 0,
    SingleFang = 1,
    TwinFangs = 2,
    CatOmega = 3,
    Lollipop = 4,
    BambooScroll = 5,
    SwordHilt = 6,
    TacticalMask = 7
}

internal enum True3DEyeHighlightStyle
{
    TwinStar = 0,
    Crescent = 1,
    SparkleCross = 2,
    SoftGem = 3,
    HollowDark = 4
}

internal enum True3DHairFrontKind
{
    AiryParted = 0,
    BluntFull = 1,
    CenterPartCurtain = 2,
    SpikyShonen = 3,
    SideSweepCool = 4,
    CoverOneEye = 5,
    FrierenSymm = 6,
    AnyaSoftM = 7,
    MikuLongSide = 8,
    WuxianDragon = 9,
    FrenchEight = 10,
    WolfChoppy = 11,
    HimeCut = 12,
    SlickBack = 13,
    GojoUpSweep = 14,
    MessyFluffy = 15
}

internal enum True3DHairSideKind
{
    NaturalTaper = 0,
    CheekHugLong = 1,
    HimeBluntLocks = 2,
    DragonWhiskers = 3,
    ShortFeathered = 4,
    WavySideCurl = 5,
    BehindEarTuck = 6,
    BraidSideLocks = 7,
    RazorSharp = 8,
    FluffyVolume = 9
}

internal enum True3DHairBackKind
{
    ShortCrop = 0,
    WolfCutMullet = 1,
    BobCut = 2,
    LongStraight = 3,
    BigWaves = 4,
    HighPonytail = 5,
    LowTwinTails = 6,
    UltraTwinTails = 7,
    HighTwinBuns = 8,
    NezhaRibbons = 9,
    XianxiaTopknot = 10,
    LowChignon = 11,
    FluffyMedium = 12,
    TwinDrillCurls = 13,
    LayeredShoulder = 14,
    SpikyBack = 15
}

internal enum True3DAhogeKind
{
    None = 0,
    SingleCurl = 1,
    HeartLoop = 2,
    LightningBolt = 3,
    TwinSprigs = 4,
    SweptFeather = 5
}

internal enum True3DOutfitKind
{
    JujutsuHighCollar = 0,
    SailorUniform = 1,
    BlazerAndTie = 2,
    MageCape = 3,
    XianxiaWideSleeve = 4,
    BattlePauldrons = 5,
    ShrineMiko = 6,
    TechHoodie = 7,
    OffShoulderSweater = 8,
    SamuraiKimono = 9,
    GothicLace = 10,
    SurveyCloak = 11,
    CyberPilotSuit = 12,
    IdolStageDress = 13,
    TrenchCoat = 14,
    MinimalTurtleneck = 15
}

internal enum True3DEyewearKind
{
    None = 0,
    GoldRoundGlasses = 1,
    BlackRimGlasses = 2,
    Monocle = 3,
    DarkBlindfold = 4,
    TacticalVisor = 5,
    GradientShades = 6
}

internal enum True3DHeadgearKind
{
    None = 0,
    StarHairClips = 1,
    RoyalCrown = 2,
    DemonHorns = 3,
    ZeroTwoRedHorns = 4,
    AnyaGoldCones = 5,
    WhiteTopHat = 6,
    CyberHeadphones = 7,
    SilkBowRibbon = 8,
    GuofengJadeCrown = 9,
    StrawHat = 10
}

internal enum True3DEarAccessoryKind
{
    None = 0,
    RubyTeardrop = 1,
    HanafudaCards = 2,
    GoldRings = 3,
    PearlDrops = 4,
    SilverChain = 5,
    JadeTassel = 6
}

internal enum True3DArtifactCategory
{
    All = 0,
    Wings = 1,      // 羽翼与机械光翼
    Weapons = 2,    // 武器与飞剑阵
    Halos = 3,      // 进阶神环与法阵
    Celestial = 4,  // 宇宙天体奇观
    Spirits = 5     // 妖灵与萌宠跟班
}

internal enum True3DArtifactKind
{
    None = 0,

    // Wings (1..5)
    SeraphSixWings = 1,       // 圣光六翼天使翅
    PhoenixBlazeWings = 2,    // 炽焰凤凰火翼
    AbyssDemonWings = 3,      // 暗影恶魔骨翼
    MechaEnergyWings = 4,     // 赛博高达机械光翼
    CrystalButterflyWings = 5,// 琉璃蝴蝶精灵翼

    // Weapons & Sword Arrays (6..11)
    CelestialSwordArray = 6,  // 国风御剑飞剑阵 (10把立体仙剑)
    RuneGreatsword = 7,       // 符文能量巨剑 (刀脊充能槽)
    EnergyKatana = 8,         // 赛博太刀能量刃 (刃身充能)
    ArcaneStarStaff = 9,      // 星辉魔法杖 (水晶魔力液面)
    BloodMoonScythe = 10,     // 死神血月镰刀 (镰刃充能)
    MechaFinFunnels = 11,     // 赛博浮游炮阵 (6门立体浮游炮)

    // Upgraded 3D Halos & Magic Circles (12..17)
    ApexTwinTechHalo = 12,    // Apex 3D 倾角旋转双神环
    DunhuangRibbonHalo = 13,  // 敦煌飞天功德轮 + 立体飘带
    TaijiBaguaCompass = 14,   // 太极八卦立体星盘
    AstralMagicCircle = 15,   // 西洋六芒星魔法阵
    IceCrystalPrismHalo = 16, // 冰晶雪花棱镜神轮
    SakuraVortexHalo = 17,    // 樱花旋风花环

    // Celestial & Energy Phenomena (18..20)
    ArmillaryGyroSpheres = 18,// 三轴浑天仪星轨
    TruthSeekerOrbs = 19,     // 九颗求道玉 / 虚式茈灵珠阵
    BlackHoleAccretion = 20,  // 黑洞吸积盘时空漩涡

    // Spirits & Cute Companions (21..24)
    NineTailsFoxAura = 21,    // 九尾灵狐尾 (9尾逐根点亮)
    DualLightsabersX = 22,    // 交叉光能双刃
    CyberCatHoloPet = 23,     // 3D 绕肩赛博机械猫跟班
    SpiritGhostHoloPet = 24   // 3D 绕肩萌系小幽灵跟班
}

internal readonly record struct True3DArtifactMeta(
    True3DArtifactKind Kind,
    string Name,
    string ShortDesc,
    True3DArtifactCategory Category,
    string DefaultPrimaryHex,
    string DefaultSecondaryHex);

/// <summary>
/// Full 56-parameter True 3D character sculpting, hair/outfit, expression, camera &amp; 3D quota artifact specification.
/// Embedded inside AvatarRecipe as nullable property "t3" for 100% FTC1 look-code backwards compatibility.
/// </summary>
internal sealed class True3DAvatarConfig
{
    [JsonPropertyName("en")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("rs")] public True3DRenderStyle RenderStyle { get; set; } = True3DRenderStyle.GenshinCel;
    [JsonPropertyName("ext")] public string? ExternalModelPath { get; set; } // Optional user-imported .glb / .vrm model

    // 1. Cranial & Facial Bone Structure (10 params)
    [JsonPropertyName("fb")] public True3DFaceBase FaceBase { get; set; } = True3DFaceBase.MelonSeed;
    [JsonPropertyName("fw")] public int FaceWidth { get; set; } = 0;         // -50..+50
    [JsonPropertyName("fl")] public int FaceLength { get; set; } = 0;        // -50..+50
    [JsonPropertyName("jw")] public int JawTaper { get; set; } = 12;         // -50..+50
    [JsonPropertyName("cl")] public int ChinLength { get; set; } = 0;        // -50..+50
    [JsonPropertyName("cs")] public int ChinSharpness { get; set; } = 10;    // -50..+50
    [JsonPropertyName("ck")] public int CheekFullness { get; set; } = 8;     // -50..+50
    [JsonPropertyName("fh")] public int ForeheadHeight { get; set; } = 0;    // -50..+50
    [JsonPropertyName("tp")] public int TempleFullness { get; set; } = 0;    // -50..+50
    [JsonPropertyName("ek")] public True3DEarKind EarKind { get; set; } = True3DEarKind.Human;
    [JsonPropertyName("es")] public int EarScale { get; set; } = 100;        // 60..160
    [JsonPropertyName("ea")] public int EarAngle { get; set; } = 0;          // -45..+45

    // 2. Lips & Continuous Smile Arc Rig (9 params — core user requirement!)
    [JsonPropertyName("sm")] public int SmileArc { get; set; } = 32;         // -100 (冷酷/委屈下撇) .. 0 (平静) .. +100 (灿烂大笑)
    [JsonPropertyName("sc")] public int MouthCornerLift { get; set; } = 15;  // -50..+50
    [JsonPropertyName("sa")] public int SmileAsymmetry { get; set; } = 0;    // -100..+100 (单侧邪魅坏笑)
    [JsonPropertyName("mo")] public int MouthOpenness { get; set; } = 10;    // 0..100 (抿嘴 -> 张口露齿)
    [JsonPropertyName("mw")] public int MouthWidth { get; set; } = 100;      // 65..140
    [JsonPropertyName("ul")] public int UpperLipThick { get; set; } = 100;   // 60..160
    [JsonPropertyName("ll")] public int LowerLipThick { get; set; } = 105;   // 60..160
    [JsonPropertyName("lp")] public int LipProtrusion { get; set; } = 10;    // -40..+50
    [JsonPropertyName("lg")] public int LipGloss { get; set; } = 55;         // 0..100
    [JsonPropertyName("my")] public int MouthHeight { get; set; } = 0;       // -30..+30
    [JsonPropertyName("lc")] public string LipHex { get; set; } = "#E87A90";
    [JsonPropertyName("mv")] public True3DMouthOverlay MouthOverlay { get; set; } = True3DMouthOverlay.None;
    [JsonPropertyName("sl")] public bool SmileLinkCheekAndEye { get; set; } = true; // 笑容自动联动卧蚕与苹果肌

    // 3. Eyes & Brows (14 params + independent L/R)
    [JsonPropertyName("ez")] public int EyeSize { get; set; } = 104;         // 70..140
    [JsonPropertyName("er")] public int EyeAspectRatio { get; set; } = 0;    // -50 (细长) .. +50 (圆杏)
    [JsonPropertyName("ex")] public int EyeSpacing { get; set; } = 0;        // -30..+30
    [JsonPropertyName("ey")] public int EyeHeight { get; set; } = 0;         // -30..+30
    [JsonPropertyName("et")] public int EyeSlantAngle { get; set; } = 6;     // -45 (垂眼) .. +45 (上挑猫眼)
    [JsonPropertyName("eo")] public int EyeOpenness { get; set; } = 92;      // 30..115
    [JsonPropertyName("el")] public int EyelashDensity { get; set; } = 100;  // 50..160
    [JsonPropertyName("ag")] public int AegyoSalDepth { get; set; } = 35;    // 0..100 (卧蚕强度)
    [JsonPropertyName("ps")] public int PupilScale { get; set; } = 100;      // 65..140
    [JsonPropertyName("eh")] public True3DEyeHighlightStyle EyeHighlight { get; set; } = True3DEyeHighlightStyle.TwinStar;
    [JsonPropertyName("wl")] public int LeftEyeClose { get; set; } = 0;      // 0..100 (独立左眼 Wink)
    [JsonPropertyName("wr")] public int RightEyeClose { get; set; } = 0;     // 0..100 (独立右眼 Wink)
    [JsonPropertyName("ec2")] public string? RightEyeHex { get; set; }       // Optional heterochromia (异色瞳)
    [JsonPropertyName("gf")] public bool GazeFollowCursor { get; set; } = true;
    [JsonPropertyName("by")] public int BrowHeight { get; set; } = 0;        // -30..+30
    [JsonPropertyName("bx")] public int BrowSpacing { get; set; } = 0;       // -30..+30
    [JsonPropertyName("ba")] public int BrowTilt { get; set; } = 0;          // -45 (委屈) .. +45 (英气/微怒)
    [JsonPropertyName("bc")] public int BrowArch { get; set; } = 18;         // -30..+60
    [JsonPropertyName("bt")] public int BrowThickness { get; set; } = 100;   // 50..160

    // 4. Sculpted 3D Nose (5 params — side-profile killer feature!)
    [JsonPropertyName("nh")] public int NoseBridgeHeight { get; set; } = 22; // -40..+60
    [JsonPropertyName("nw")] public int NoseWidth { get; set; } = 0;         // -40..+40
    [JsonPropertyName("nt")] public int NoseTipUpturn { get; set; } = 12;    // -40..+50
    [JsonPropertyName("nb")] public int NoseTipSize { get; set; } = 0;       // -40..+40
    [JsonPropertyName("ny")] public int NoseHeight { get; set; } = 0;        // -30..+30

    // 5. Layered 3D Hair & Physics (8 params)
    [JsonPropertyName("hf")] public True3DHairFrontKind HairFront { get; set; } = True3DHairFrontKind.GojoUpSweep;
    [JsonPropertyName("hs")] public True3DHairSideKind HairSide { get; set; } = True3DHairSideKind.NaturalTaper;
    [JsonPropertyName("hb")] public True3DHairBackKind HairBack { get; set; } = True3DHairBackKind.ShortCrop;
    [JsonPropertyName("ah")] public True3DAhogeKind Ahoge { get; set; } = True3DAhogeKind.None;
    [JsonPropertyName("hv")] public int HairVolume { get; set; } = 108;      // 75..145
    [JsonPropertyName("hfl")] public int BangsLength { get; set; } = 100;    // 65..140
    [JsonPropertyName("hbl")] public int BackHairLength { get; set; } = 100; // 65..150
    [JsonPropertyName("hcu")] public int HairCurl { get; set; } = 18;        // 0..100
    [JsonPropertyName("htc")] public string? HairTipGradientHex { get; set; }
    [JsonPropertyName("hth")] public int HairGradientHeight { get; set; } = 42; // 0..100
    [JsonPropertyName("han")] public int HairAngelRingStrength { get; set; } = 78; // 0..100
    [JsonPropertyName("hph")] public bool HairPhysicsEnabled { get; set; } = true;

    // 6. Skin Tone Shadow Warmth & Makeup (6 params)
    [JsonPropertyName("sw")] public int SkinShadowWarmth { get; set; } = 25; // -50 (清冷紫蓝) .. +50 (暖粉蜜桃)
    [JsonPropertyName("bs")] public int BlushSpread { get; set; } = 50;      // 20..100
    [JsonPropertyName("ma")] public int MarkAngle { get; set; } = 0;         // -90..+90

    // 7. 3D Outfit & Accessories
    [JsonPropertyName("of")] public True3DOutfitKind Outfit3D { get; set; } = True3DOutfitKind.JujutsuHighCollar;
    [JsonPropertyName("ew")] public True3DEyewearKind Eyewear3D { get; set; } = True3DEyewearKind.None;
    [JsonPropertyName("hg")] public True3DHeadgearKind Headgear3D { get; set; } = True3DHeadgearKind.None;
    [JsonPropertyName("eac")] public True3DEarAccessoryKind EarAcc3D { get; set; } = True3DEarAccessoryKind.None;
    [JsonPropertyName("om")] public int OutfitMetallic { get; set; } = 24;   // 0..100

    // 8. 3D Quota Energy Artifact (Back Wings / Weapons / Halos / Orbs / Tails)
    [JsonPropertyName("ak")] public True3DArtifactKind ArtifactKind { get; set; } = True3DArtifactKind.SeraphSixWings;
    [JsonPropertyName("ac1")] public string ArtifactPrimaryHex { get; set; } = "#38BDF8";
    [JsonPropertyName("ac2")] public string ArtifactSecondaryHex { get; set; } = "#818CF8";
    [JsonPropertyName("as")] public int ArtifactScale { get; set; } = 100;   // 65..145
    [JsonPropertyName("ay")] public int ArtifactOffsetY { get; set; } = 0;   // -40..+40
    [JsonPropertyName("az")] public int ArtifactDepthZ { get; set; } = 0;    // -30..+40
    [JsonPropertyName("at")] public int ArtifactTiltDeg { get; set; } = 8;   // -35..+35
    [JsonPropertyName("blm")] public int BloomIntensity { get; set; } = 75;  // 0..120 (HDR Bloom)

    // Camera & Orbit Preferences (Preference A locked: left-drag = 360° orbit!)
    [JsonPropertyName("cyw")] public float SavedYawDeg { get; set; } = 0f;   // -180..+180
    [JsonPropertyName("cpt")] public float SavedPitchDeg { get; set; } = 4f; // -55..+55
    [JsonPropertyName("ar")] public bool AutoRecenterAfterDrag { get; set; } = false; // Default keep chosen hero angle!
    [JsonPropertyName("smart")] public bool SmartFraming { get; set; } = true;
    [JsonPropertyName("fr")] public int CameraFraming { get; set; } = 0;     // 0=精致半身像, 1=全身手办, 2=面部特写
    [JsonPropertyName("ow")] public int OutlineWeight { get; set; } = 68;    // 0..150 描边粗细
    [JsonPropertyName("ts")] public int MaterialTintStrength { get; set; } = 0; // 0=原贴图原色, 1..100=叠加自定义发色/瞳色/服饰色调
    [JsonPropertyName("skp")] public string? EquippedSkillPackId { get; set; }  // 技能包 ID (null = 自动识别)
    [JsonPropertyName("mot")] public string? CustomMotionPath { get; set; }     // 用户导入的 .vrma / .vmd / .bvh 动作路径
    [JsonPropertyName("act")] public string? DefaultActionId { get; set; }      // 默认待机/循环动作 ID (idle_breath/sit_edge/dance_groove...)

    public True3DAvatarConfig Clamp()
    {
        RenderStyle = Enum.IsDefined(RenderStyle) ? RenderStyle : True3DRenderStyle.GenshinCel;
        FaceBase = Enum.IsDefined(FaceBase) ? FaceBase : True3DFaceBase.MelonSeed;
        EarKind = Enum.IsDefined(EarKind) ? EarKind : True3DEarKind.Human;
        MouthOverlay = Enum.IsDefined(MouthOverlay) ? MouthOverlay : True3DMouthOverlay.None;
        EyeHighlight = Enum.IsDefined(EyeHighlight) ? EyeHighlight : True3DEyeHighlightStyle.TwinStar;
        HairFront = Enum.IsDefined(HairFront) ? HairFront : True3DHairFrontKind.AiryParted;
        HairSide = Enum.IsDefined(HairSide) ? HairSide : True3DHairSideKind.NaturalTaper;
        HairBack = Enum.IsDefined(HairBack) ? HairBack : True3DHairBackKind.ShortCrop;
        Ahoge = Enum.IsDefined(Ahoge) ? Ahoge : True3DAhogeKind.None;
        Outfit3D = Enum.IsDefined(Outfit3D) ? Outfit3D : True3DOutfitKind.JujutsuHighCollar;
        Eyewear3D = Enum.IsDefined(Eyewear3D) ? Eyewear3D : True3DEyewearKind.None;
        Headgear3D = Enum.IsDefined(Headgear3D) ? Headgear3D : True3DHeadgearKind.None;
        EarAcc3D = Enum.IsDefined(EarAcc3D) ? EarAcc3D : True3DEarAccessoryKind.None;
        ArtifactKind = Enum.IsDefined(ArtifactKind) ? ArtifactKind : True3DArtifactKind.SeraphSixWings;

        FaceWidth = Math.Clamp(FaceWidth, -50, 50);
        FaceLength = Math.Clamp(FaceLength, -50, 50);
        JawTaper = Math.Clamp(JawTaper, -50, 50);
        ChinLength = Math.Clamp(ChinLength, -50, 50);
        ChinSharpness = Math.Clamp(ChinSharpness, -50, 50);
        CheekFullness = Math.Clamp(CheekFullness, -50, 50);
        ForeheadHeight = Math.Clamp(ForeheadHeight, -50, 50);
        TempleFullness = Math.Clamp(TempleFullness, -50, 50);
        EarScale = Math.Clamp(EarScale, 60, 160);
        EarAngle = Math.Clamp(EarAngle, -45, 45);

        SmileArc = Math.Clamp(SmileArc, -100, 100);
        MouthCornerLift = Math.Clamp(MouthCornerLift, -50, 50);
        SmileAsymmetry = Math.Clamp(SmileAsymmetry, -100, 100);
        MouthOpenness = Math.Clamp(MouthOpenness, 0, 100);
        MouthWidth = Math.Clamp(MouthWidth, 65, 140);
        UpperLipThick = Math.Clamp(UpperLipThick, 60, 160);
        LowerLipThick = Math.Clamp(LowerLipThick, 60, 160);
        LipProtrusion = Math.Clamp(LipProtrusion, -40, 50);
        LipGloss = Math.Clamp(LipGloss, 0, 100);
        MouthHeight = Math.Clamp(MouthHeight, -30, 30);
        LipHex = NormHex(LipHex, "#E87A90");

        EyeSize = Math.Clamp(EyeSize, 70, 140);
        EyeAspectRatio = Math.Clamp(EyeAspectRatio, -50, 50);
        EyeSpacing = Math.Clamp(EyeSpacing, -30, 30);
        EyeHeight = Math.Clamp(EyeHeight, -30, 30);
        EyeSlantAngle = Math.Clamp(EyeSlantAngle, -45, 45);
        EyeOpenness = Math.Clamp(EyeOpenness, 30, 115);
        EyelashDensity = Math.Clamp(EyelashDensity, 50, 160);
        AegyoSalDepth = Math.Clamp(AegyoSalDepth, 0, 100);
        PupilScale = Math.Clamp(PupilScale, 65, 140);
        LeftEyeClose = Math.Clamp(LeftEyeClose, 0, 100);
        RightEyeClose = Math.Clamp(RightEyeClose, 0, 100);
        RightEyeHex = string.IsNullOrWhiteSpace(RightEyeHex) ? null : NormHex(RightEyeHex, "#38BDF8");
        BrowHeight = Math.Clamp(BrowHeight, -30, 30);
        BrowSpacing = Math.Clamp(BrowSpacing, -30, 30);
        BrowTilt = Math.Clamp(BrowTilt, -45, 45);
        BrowArch = Math.Clamp(BrowArch, -30, 60);
        BrowThickness = Math.Clamp(BrowThickness, 50, 160);

        NoseBridgeHeight = Math.Clamp(NoseBridgeHeight, -40, 60);
        NoseWidth = Math.Clamp(NoseWidth, -40, 40);
        NoseTipUpturn = Math.Clamp(NoseTipUpturn, -40, 50);
        NoseTipSize = Math.Clamp(NoseTipSize, -40, 40);
        NoseHeight = Math.Clamp(NoseHeight, -30, 30);

        HairVolume = Math.Clamp(HairVolume, 75, 145);
        BangsLength = Math.Clamp(BangsLength, 65, 140);
        BackHairLength = Math.Clamp(BackHairLength, 65, 150);
        HairCurl = Math.Clamp(HairCurl, 0, 100);
        HairTipGradientHex = string.IsNullOrWhiteSpace(HairTipGradientHex) ? null : NormHex(HairTipGradientHex, "#7DD3FC");
        HairGradientHeight = Math.Clamp(HairGradientHeight, 0, 100);
        HairAngelRingStrength = Math.Clamp(HairAngelRingStrength, 0, 100);

        SkinShadowWarmth = Math.Clamp(SkinShadowWarmth, -50, 50);
        BlushSpread = Math.Clamp(BlushSpread, 20, 100);
        MarkAngle = Math.Clamp(MarkAngle, -90, 90);
        OutfitMetallic = Math.Clamp(OutfitMetallic, 0, 100);

        ArtifactPrimaryHex = NormHex(ArtifactPrimaryHex, "#38BDF8");
        ArtifactSecondaryHex = NormHex(ArtifactSecondaryHex, "#818CF8");
        ArtifactScale = Math.Clamp(ArtifactScale, 65, 145);
        ArtifactOffsetY = Math.Clamp(ArtifactOffsetY, -40, 40);
        ArtifactDepthZ = Math.Clamp(ArtifactDepthZ, -30, 40);
        ArtifactTiltDeg = Math.Clamp(ArtifactTiltDeg, -35, 35);
        BloomIntensity = Math.Clamp(BloomIntensity, 0, 120);

        SavedYawDeg = float.IsFinite(SavedYawDeg) ? ((SavedYawDeg % 360f) + 540f) % 360f - 180f : 0f;
        SavedPitchDeg = float.IsFinite(SavedPitchDeg) ? Math.Clamp(SavedPitchDeg, -55f, 55f) : 4f;
        CameraFraming = Math.Clamp(CameraFraming, 0, 2);
        OutlineWeight = Math.Clamp(OutlineWeight, 0, 150);
        MaterialTintStrength = Math.Clamp(MaterialTintStrength, 0, 100);
        ExternalModelPath = string.IsNullOrWhiteSpace(ExternalModelPath) ? null : ExternalModelPath.Trim();
        EquippedSkillPackId = string.IsNullOrWhiteSpace(EquippedSkillPackId) ? null : EquippedSkillPackId.Trim();
        CustomMotionPath = string.IsNullOrWhiteSpace(CustomMotionPath) ? null : CustomMotionPath.Trim();
        DefaultActionId = string.IsNullOrWhiteSpace(DefaultActionId) ? null : DefaultActionId.Trim();
        return this;
    }

    private static string NormHex(string? raw, string fallback) =>
        SwitcherPalette.TryParseHexColor(raw, out var c) ? SwitcherPalette.ToHexColor(c) : fallback;
}

internal static class True3DCatalog
{
    public static readonly (True3DRenderStyle Style, string Label)[] RenderStyles =
    [
        (True3DRenderStyle.GenshinCel, "三渲二"),
        (True3DRenderStyle.PvcFigure, "PVC手办"),
        (True3DRenderStyle.PorcelainJade, "清透白瓷"),
        (True3DRenderStyle.CyberRim, "赛博霓虹"),
        (True3DRenderStyle.InkWash3D, "立体水墨"),
        (True3DRenderStyle.HoloMesh, "全息线框")
    ];

    public static readonly (True3DArtifactCategory Category, string Label)[] ArtifactCategories =
    [
        (True3DArtifactCategory.All, "全部载体"),
        (True3DArtifactCategory.Wings, "羽翼光翼"),
        (True3DArtifactCategory.Weapons, "武器飞剑"),
        (True3DArtifactCategory.Halos, "进阶神环"),
        (True3DArtifactCategory.Celestial, "宇宙星轨"),
        (True3DArtifactCategory.Spirits, "妖灵萌宠")
    ];

    public static readonly True3DArtifactMeta[] Artifacts =
    [
        new(True3DArtifactKind.SeraphSixWings, "圣光六翼天使翅", "6片分层光羽随额度舒展点亮", True3DArtifactCategory.Wings, "#38BDF8", "#FDE047"),
        new(True3DArtifactKind.PhoenixBlazeWings, "炽焰凤凰火翼", "立体火焰羽翼随额度升腾燃烧", True3DArtifactCategory.Wings, "#F97316", "#FACC15"),
        new(True3DArtifactKind.AbyssDemonWings, "暗影恶魔骨翼", "暗黑骨翼与脉动紫红能量膜", True3DArtifactCategory.Wings, "#A855F7", "#EF4444"),
        new(True3DArtifactKind.MechaEnergyWings, "赛博机械光翼", "高达式装甲骨架与伸缩光膜", True3DArtifactCategory.Wings, "#06B6D4", "#3B82F6"),
        new(True3DArtifactKind.CrystalButterflyWings, "琉璃蝴蝶精灵翼", "半透明幻彩蝶翼随额度璀璨", True3DArtifactCategory.Wings, "#EC4899", "#A855F7"),

        new(True3DArtifactKind.CelestialSwordArray, "国风御剑飞剑阵", "10把3D仙剑按额度逐把出鞘", True3DArtifactCategory.Weapons, "#38BDF8", "#E0F2FE"),
        new(True3DArtifactKind.RuneGreatsword, "符文能量巨剑", "背后巨剑刀脊能量槽直显额度", True3DArtifactCategory.Weapons, "#F59E0B", "#EF4444"),
        new(True3DArtifactKind.EnergyKatana, "赛博能量太刀", "斜背武士刀光刃从柄充至剑尖", True3DArtifactCategory.Weapons, "#10B981", "#34D399"),
        new(True3DArtifactKind.ArcaneStarStaff, "星辉魔法杖", "斜背法杖顶球水晶魔力液面", True3DArtifactCategory.Weapons, "#8B5CF6", "#38BDF8"),
        new(True3DArtifactKind.BloodMoonScythe, "死神血月镰刀", "暗红月刃按额度点燃血色锋芒", True3DArtifactCategory.Weapons, "#DC2626", "#F43F5E"),
        new(True3DArtifactKind.MechaFinFunnels, "赛博浮游炮阵", "6门立体浮游炮按额度点火巡航", True3DArtifactCategory.Weapons, "#0EA5E9", "#22D3EE"),
        new(True3DArtifactKind.DualLightsabersX, "交叉光能双刃", "双光剑能量柱同步映射剩余额度", True3DArtifactCategory.Weapons, "#38BDF8", "#EC4899"),

        new(True3DArtifactKind.ApexTwinTechHalo, "Apex 3D双神环", "空间倾角双层科技神环与刻度", True3DArtifactCategory.Halos, "#38BDF8", "#818CF8"),
        new(True3DArtifactKind.DunhuangRibbonHalo, "敦煌飞天功德轮", "金纹神轮配立体飘逸混天飘带", True3DArtifactCategory.Halos, "#F59E0B", "#EF4444"),
        new(True3DArtifactKind.TaijiBaguaCompass, "太极八卦星盘", "立体阴阳双鱼与八卦卦位充能", True3DArtifactCategory.Halos, "#14B8A6", "#F8FAFC"),
        new(True3DArtifactKind.AstralMagicCircle, "西洋星辰魔法阵", "双层六芒星与立体旋转符文带", True3DArtifactCategory.Halos, "#8B5CF6", "#EC4899"),
        new(True3DArtifactKind.IceCrystalPrismHalo, "冰晶雪花棱镜轮", "六棱冰晶瓣按额度凝结绽放", True3DArtifactCategory.Halos, "#38BDF8", "#BAE6FD"),
        new(True3DArtifactKind.SakuraVortexHalo, "樱花旋风花环", "立体飘旋樱瓣构成能量星环", True3DArtifactCategory.Halos, "#F472B6", "#FBCFE8"),

        new(True3DArtifactKind.ArmillaryGyroSpheres, "三轴浑天仪星轨", "3层正交3D星轨与行星进度珠", True3DArtifactCategory.Celestial, "#EAB308", "#38BDF8"),
        new(True3DArtifactKind.TruthSeekerOrbs, "九颗求道玉灵珠", "9颗立体能量珠环绕背后公转", True3DArtifactCategory.Celestial, "#A855F7", "#38BDF8"),
        new(True3DArtifactKind.BlackHoleAccretion, "黑洞吸积盘漩涡", "引力透镜吸积环映射算力充能", True3DArtifactCategory.Celestial, "#F97316", "#8B5CF6"),

        new(True3DArtifactKind.NineTailsFoxAura, "九尾灵狐尾", "9条立体弧形灵尾按额度逐尾燃火", True3DArtifactCategory.Spirits, "#F472B6", "#FDE047"),
        new(True3DArtifactKind.CyberCatHoloPet, "赛博机械猫跟班", "3D迷你机械猫绕肩飞行带电量柱", True3DArtifactCategory.Spirits, "#2DD4BF", "#38BDF8"),
        new(True3DArtifactKind.SpiritGhostHoloPet, "萌系小幽灵跟班", "漂浮透明小灵体伴飞与能量光环", True3DArtifactCategory.Spirits, "#A78BFA", "#F472B6")
    ];

    public static IReadOnlyList<AvatarRecipe> BuildPresets() =>
    [
        BuildPreset("苍穹六眼 · 圣光六翼", "#FFF4EC", "#ECF2FA", "#C7DDFC", "#38BDF8", "#161B28", "#38BDF8", "cloud_cream", new True3DAvatarConfig
        {
            RenderStyle = True3DRenderStyle.GenshinCel, ExternalModelPath = "builtin:Sendagaya_Shino.vrm",
            FaceBase = True3DFaceBase.CoolSlender, SmileArc = 32, SmileAsymmetry = 0, MouthCornerLift = 18,
            EyeSlantAngle = 10, EyeOpenness = 94, EyeHighlight = True3DEyeHighlightStyle.TwinStar,
            HairFront = True3DHairFrontKind.GojoUpSweep, HairSide = True3DHairSideKind.ShortFeathered, HairBack = True3DHairBackKind.SpikyBack,
            Outfit3D = True3DOutfitKind.JujutsuHighCollar, ArtifactKind = True3DArtifactKind.SeraphSixWings,
            ArtifactPrimaryHex = "#38BDF8", ArtifactSecondaryHex = "#BAE6FD"
        }),
        BuildPreset("银发精灵 · 星辉魔杖", "#FFF7F3", "#E6ECF5", "#FFFFFF", "#10B981", "#F8FAFC", "#EAB308", "taro_mist", new True3DAvatarConfig
        {
            ExternalModelPath = "builtin:Vita.vrm",
            FaceBase = True3DFaceBase.SoftOval, EarKind = True3DEarKind.ElfLong, EarScale = 128, EarAngle = 18,
            SmileArc = 24, MouthOpenness = 0, EyeSize = 106, EyeSlantAngle = 0, EyeHighlight = True3DEyeHighlightStyle.SoftGem,
            HairFront = True3DHairFrontKind.FrierenSymm, HairSide = True3DHairSideKind.CheekHugLong, HairBack = True3DHairBackKind.UltraTwinTails,
            Outfit3D = True3DOutfitKind.MageCape, EarAcc3D = True3DEarAccessoryKind.RubyTeardrop,
            ArtifactKind = True3DArtifactKind.ArcaneStarStaff, ArtifactPrimaryHex = "#8B5CF6", ArtifactSecondaryHex = "#38BDF8"
        }),
        BuildPreset("青衫剑尊 · 御剑飞剑阵", "#FFF5EE", "#1A202C", "#64748B", "#0EA5E9", "#0F766E", "#F8FAFC", "matcha_latte", new True3DAvatarConfig
        {
            ExternalModelPath = "builtin:Sendagaya_Shibu.vrm",
            FaceBase = True3DFaceBase.GuofengJade, SmileArc = 22, SmileAsymmetry = 18, NoseBridgeHeight = 28,
            EyeSlantAngle = 14, EyeAspectRatio = -16, EyeHighlight = True3DEyeHighlightStyle.Crescent,
            HairFront = True3DHairFrontKind.WuxianDragon, HairSide = True3DHairSideKind.DragonWhiskers, HairBack = True3DHairBackKind.XianxiaTopknot,
            Outfit3D = True3DOutfitKind.XianxiaWideSleeve, Headgear3D = True3DHeadgearKind.GuofengJadeCrown,
            ArtifactKind = True3DArtifactKind.CelestialSwordArray, ArtifactPrimaryHex = "#38BDF8", ArtifactSecondaryHex = "#2DD4BF"
        }),
        BuildPreset("红莲魔童 · 敦煌功德轮", "#FFEBD6", "#18181F", "#475569", "#EF4444", "#DC2626", "#FACC15", "obsidian_aurora", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.CatShortChin, SmileArc = 48, SmileAsymmetry = 30, MouthOpenness = 18, MouthOverlay = True3DMouthOverlay.SingleFang,
            EyeSlantAngle = 18, BrowTilt = 22, HairFront = True3DHairFrontKind.SpikyShonen, HairBack = True3DHairBackKind.NezhaRibbons,
            Outfit3D = True3DOutfitKind.BattlePauldrons, ArtifactKind = True3DArtifactKind.DunhuangRibbonHalo,
            ArtifactPrimaryHex = "#F97316", ArtifactSecondaryHex = "#FACC15"
        }),
        BuildPreset("樱粉甜心 · 琉璃蝴蝶翼", "#FFF5F7", "#F9A8D4", "#FCE7F3", "#10B981", "#1E2235", "#EC4899", "sakura_mochi", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.YouthCute, SmileArc = 76, MouthOpenness = 34, CheekFullness = 22, AegyoSalDepth = 62,
            EyeSize = 118, EyeAspectRatio = 18, EyeHighlight = True3DEyeHighlightStyle.TwinStar,
            HairFront = True3DHairFrontKind.AnyaSoftM, HairSide = True3DHairSideKind.CheekHugLong, HairBack = True3DHairBackKind.BobCut, Ahoge = True3DAhogeKind.HeartLoop,
            Outfit3D = True3DOutfitKind.SailorUniform, Headgear3D = True3DHeadgearKind.AnyaGoldCones,
            ArtifactKind = True3DArtifactKind.CrystalButterflyWings, ArtifactPrimaryHex = "#EC4899", ArtifactSecondaryHex = "#A855F7"
        }),
        BuildPreset("赛博歌姬 · 高达光翼", "#FFF6F2", "#2DD4BF", "#99F6E4", "#0D9488", "#1E293B", "#2DD4BF", "obsidian_aurora", new True3DAvatarConfig
        {
            RenderStyle = True3DRenderStyle.CyberRim, FaceBase = True3DFaceBase.MelonSeed, SmileArc = 58, MouthOpenness = 26,
            EyeSize = 112, EyeHighlight = True3DEyeHighlightStyle.TwinStar,
            HairFront = True3DHairFrontKind.MikuLongSide, HairSide = True3DHairSideKind.CheekHugLong, HairBack = True3DHairBackKind.UltraTwinTails,
            HairTipGradientHex = "#38BDF8", Outfit3D = True3DOutfitKind.CyberPilotSuit, Headgear3D = True3DHeadgearKind.CyberHeadphones,
            ArtifactKind = True3DArtifactKind.MechaEnergyWings, ArtifactPrimaryHex = "#06B6D4", ArtifactSecondaryHex = "#3B82F6"
        }),
        BuildPreset("绯红魔王 · 暗影恶魔翼", "#F7E2D4", "#F48FB1", "#FBCFE8", "#DC2626", "#1C1917", "#DC2626", "obsidian_aurora", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.ShonenSharp, SmileArc = 36, SmileAsymmetry = 56, MouthCornerLift = 26,
            EyeSlantAngle = 18, EyeAspectRatio = -20, BrowTilt = 26, EyeHighlight = True3DEyeHighlightStyle.HollowDark,
            HairFront = True3DHairFrontKind.SlickBack, HairBack = True3DHairBackKind.ShortCrop,
            Outfit3D = True3DOutfitKind.SamuraiKimono, Headgear3D = True3DHeadgearKind.DemonHorns,
            ArtifactKind = True3DArtifactKind.AbyssDemonWings, ArtifactPrimaryHex = "#DC2626", ArtifactSecondaryHex = "#9333EA"
        }),
        BuildPreset("炎柱炽焰 · 凤凰火翼", "#FFF0E4", "#FACC15", "#EF4444", "#F97316", "#F8FAFC", "#EF4444", "cloud_cream", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.ShonenSharp, SmileArc = 64, MouthOpenness = 24, BrowTilt = 16, BrowThickness = 132,
            HairFront = True3DHairFrontKind.SpikyShonen, HairBack = True3DHairBackKind.WolfCutMullet, HairTipGradientHex = "#EF4444",
            Outfit3D = True3DOutfitKind.BattlePauldrons, ArtifactKind = True3DArtifactKind.PhoenixBlazeWings,
            ArtifactPrimaryHex = "#F97316", ArtifactSecondaryHex = "#FACC15"
        }),
        BuildPreset("涂山灵狐 · 九尾灵火", "#FFF5F0", "#FDBA74", "#FEF3C7", "#10B981", "#FFFFFF", "#F97316", "cloud_cream", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.MelonSeed, EarKind = True3DEarKind.FoxEars, EarScale = 124,
            SmileArc = 42, LipGloss = 75, EyeSlantAngle = 14, EyeHighlight = True3DEyeHighlightStyle.SoftGem,
            HairFront = True3DHairFrontKind.HimeCut, HairSide = True3DHairSideKind.HimeBluntLocks, HairBack = True3DHairBackKind.LongStraight,
            Outfit3D = True3DOutfitKind.ShrineMiko, ArtifactKind = True3DArtifactKind.NineTailsFoxAura,
            ArtifactPrimaryHex = "#F97316", ArtifactSecondaryHex = "#FDE047"
        }),
        BuildPreset("疾风剑客 · 赛博能量太刀", "#FCECE0", "#166534", "#4ADE80", "#10B981", "#14532D", "#10B981", "matcha_latte", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.ShonenSharp, SmileArc = 16, SmileAsymmetry = 35, BrowTilt = 20, LeftEyeClose = 100,
            HairFront = True3DHairFrontKind.SpikyShonen, HairBack = True3DHairBackKind.ShortCrop,
            Outfit3D = True3DOutfitKind.SamuraiKimono, EarAcc3D = True3DEarAccessoryKind.GoldRings,
            ArtifactKind = True3DArtifactKind.EnergyKatana, ArtifactPrimaryHex = "#10B981", ArtifactSecondaryHex = "#34D399"
        }),
        BuildPreset("星夜魔女 · 六芒星法阵", "#FFF6FA", "#231B2E", "#A855F7", "#EC4899", "#18181B", "#A855F7", "midnight_berry", new True3DAvatarConfig
        {
            FaceBase = True3DFaceBase.DollPlush, SmileArc = 26, MouthOverlay = True3DMouthOverlay.TwinFangs, LipGloss = 80,
            EyeSize = 114, RightEyeHex = "#38BDF8", EyeHighlight = True3DEyeHighlightStyle.TwinStar,
            HairFront = True3DHairFrontKind.BluntFull, HairSide = True3DHairSideKind.WavySideCurl, HairBack = True3DHairBackKind.TwinDrillCurls,
            Outfit3D = True3DOutfitKind.GothicLace, Headgear3D = True3DHeadgearKind.RoyalCrown,
            ArtifactKind = True3DArtifactKind.AstralMagicCircle, ArtifactPrimaryHex = "#A855F7", ArtifactSecondaryHex = "#EC4899"
        }),
        BuildPreset("星穹机师 · 浮游炮阵", "#FFF4EC", "#1E293B", "#38BDF8", "#0EA5E9", "#0F172A", "#38BDF8", "obsidian_aurora", new True3DAvatarConfig
        {
            RenderStyle = True3DRenderStyle.CyberRim, FaceBase = True3DFaceBase.CoolSlender, SmileArc = 10,
            EyeSlantAngle = 8, Eyewear3D = True3DEyewearKind.TacticalVisor,
            HairFront = True3DHairFrontKind.SideSweepCool, HairBack = True3DHairBackKind.WolfCutMullet, HairTipGradientHex = "#0EA5E9",
            Outfit3D = True3DOutfitKind.TechHoodie, ArtifactKind = True3DArtifactKind.MechaFinFunnels,
            ArtifactPrimaryHex = "#0EA5E9", ArtifactSecondaryHex = "#22D3EE"
        })
    ];

    private static AvatarRecipe BuildPreset(
        string name, string skin, string hair, string hairHi, string eye, string outfit, string outfitTrim,
        string themePreset, True3DAvatarConfig cfg)
    {
        cfg.Enabled = true;
        cfg.Clamp();
        return new AvatarRecipe
        {
            Name = name,
            SkinHex = skin,
            HairHex = hair,
            HairHighlightHex = hairHi,
            EyeHex = eye,
            OutfitHex = outfit,
            OutfitTrimHex = outfitTrim,
            RingHex = cfg.ArtifactPrimaryHex,
            BundledThemePreset = themePreset,
            BundledCustomAccentHex = cfg.ArtifactPrimaryHex,
            BundledCornerStyle = UiCornerStyle.CuteRound,
            ShowQuotaChip = true,
            True3D = cfg
        }.Clamp();
    }
}
