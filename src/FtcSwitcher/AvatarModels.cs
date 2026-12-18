using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal enum AvatarStyleTag
{
    All = 0,
    Anime = 1,
    Guofeng = 2,
    Cute = 3,
    DarkFantasy = 4,
    CyberTrend = 5,
    Daily = 6
}

internal readonly record struct AvatarPartMeta<T>(T Value, string Label, AvatarStyleTag Tag, string Keywords)
    where T : struct, Enum;

internal enum AvatarFaceShape
{
    RoundChibi = 0, SoftOval = 1, SharpAnime = 2, PlumpMochi = 3,
    // +16 new face shapes (total 20)
    MelonSeed = 4, BabyChubby = 5, CoolAngular = 6, CatCheek = 7,
    MatureElegant = 8, AlmondSoft = 9, MechaVisage = 10, DollPlush = 11,
    FoxTapered = 12, PuppyRound = 13, GothicPointed = 14, JadeGuofeng = 15,
    HoloHex = 16, RetroFilmSoft = 17, FluffyDango = 18, StarDropFace = 19
}

internal enum AvatarEyeStyle
{
    SparkleRound = 0, SharpSwordsman = 1, HappyCrescent = 2, CoolHalfLid = 3,
    StarryBig = 4, TsundereCat = 5, CuteDot = 6, GentleCurve = 7,
    HeartPupil = 8, SleepyDroop = 9, SwirlDizzy = 10, SharinganRing = 11,
    FierceWhite = 12, CrossStar = 13,
    // +56 new eye styles (total 70)
    MangekyoPinwheel = 14, MangekyoHexStar = 15, RinneganRipple = 16, ByakuganVeins = 17,
    SixEyesNebula = 18, HollowBlackGold = 19, TitanResolve = 20, UpperMoonKanji = 21,
    MakimaSpiralGold = 22, IdolTwinStar = 23, ElfEmeraldCalm = 24, GeassSigil = 25,
    SukunaDoubleSlit = 26, AizenColdGaze = 27, HakiFlashEye = 28, ChainsawJagged = 29,
    VisionDiamond = 30, StellaronGold = 31, VocaloidTeal = 32, MaidAquaSoft = 33,
    ZeroTwoAllure = 34, AnyaSparkleShock = 35, AssassinCrimson = 36, DollGlassGem = 37,
    KaguyaScarlet = 38, KurapikaFlame = 39, SesshomaruGold = 40, InuyashaAmber = 41,
    KilluaLightningCat = 42, HisokaPlayful = 43,
    PhoenixGuofeng = 44, PeachBlossomEye = 45, PuppyDroopy = 46, FoxUpturned = 47,
    FacetedDiamond = 48, GalaxyGradient = 49, ButterflyIris = 50, SnowflakeCrystal = 51,
    SakuraPetalIris = 52, CrescentMoonIris = 53, SolarHaloIris = 54, PixelBlock8Bit = 55,
    GlassMarble = 56, AmberCatSlit = 57, MinimalLineCool = 58, DeadFishBored = 59,
    TearyWatery = 60, GenkiDoubleSpark = 61, RetroHalftone = 62, CyberReticle = 63,
    VaporwavePrism = 64, HollowDarkVoid = 65, HolyGoldStigma = 66, DualHeartSweet = 67,
    HeterochromiaBlueGold = 68, HeterochromiaRedBlue = 69
}

internal enum AvatarEyeState
{
    BothOpen = 0, LeftClosed = 1, RightClosed = 2, LeftWink = 3, RightWink = 4, BothClosed = 5,
    // +10 new eye states (total 16)
    LeftSquint = 6, RightSquint = 7, BothHappyClosed = 8, TsundereGlanceUp = 9,
    ShyLookLeft = 10, ShyLookRight = 11, LeftStarWink = 12, RightStarWink = 13,
    DrowsyHalfOpen = 14, WideShocked = 15
}

internal enum AvatarBrowStyle
{
    SharpSword = 0, ThickHero = 1, GentleArc = 2, SoftDroop = 3, CockyRaise = 4,
    FlatCool = 5, AngryFurrow = 6, CuteDot = 7, Lightning = 8, None = 9,
    // +26 new brow styles (total 36)
    SlitLeftCool = 10, SlitRightCool = 11, SlitBothCool = 12, WillowGuofeng = 13,
    DistantMountain = 14, FlyingSwordHero = 15, PirateBold = 16, GentleThick = 17,
    UltraThickChibi = 18, NobleOvalDot = 19, SlimIceStraight = 20, WorriedSorrow = 21,
    DemonHooked = 22, FoxSeductive = 23, CyberNeonBar = 24, ForkedBolt = 25,
    FlameBrow = 26, StarryDotted = 27, ButterflyWingBrow = 28, HeartCurveBrow = 29,
    CrescentSlim = 30, WavyPlayful = 31, DoubleMechaBrow = 32, ScarCutBrow = 33,
    MinimalHairline = 34, NobleArch = 35
}

internal enum AvatarMouthStyle
{
    ConfidentGrin = 0, BiteSwordHilt = 1, CatOmega = 2, HappyOpen = 3, SweetSmile = 4,
    CoolFlat = 5, CuteFang = 6, Pouty = 7, TongueOut = 8, BiteBamboo = 9,
    Lollipop = 10, SurprisedO = 11, BearSnout = 12, SeriousFrown = 13,
    // +46 new mouth styles (total 60)
    BiteWheatStraw = 14, BiteRose = 15, BitePocky = 16, BiteKunai = 17,
    BiteGreenLeaf = 18, BiteTalisman = 19, MilkTeaStraw = 20, BiteBaguetteBun = 21,
    DetectivePipe = 22, SportWhistle = 23, BiteQuill = 24, BitePokerCard = 25,
    SukunaSmirk = 26, AnyaHehSmirk = 27, SharkSharpTeeth = 28, JokerWideGrin = 29,
    VampireTwinFangs = 30, SleepyYawn = 31, PinkBubblegum = 32, BlackCoolMask = 33,
    WhiteMedMask = 34, OniFangMask = 35, ZipperGothMask = 36, CatPrintMask = 37,
    TacticalHalfMask = 38, FoxHalfMask = 39, NinjaClothMask = 40, StarrySmile = 41,
    GenkiWCat = 42, ShyWavyMouth = 43, GlossyPlumpLips = 44, LipPiercingCool = 45,
    RainbowVomitCute = 46, BiteStrawberry = 47, BiteDonut = 48, TanghuluStick = 49,
    BiteLotusStem = 50, BitePencil = 51, TrembleWobbly = 52, BoastfulLaugh = 53,
    MysteriousMona = 54, DuckBillPout = 55, BunnyThreePetal = 56, PuppyPant = 57,
    MechaWaveBar = 58, PixelSmile8Bit = 59
}

internal enum AvatarBlushStyle
{
    None = 0, SoftOval = 1, AnimeSlash = 2, RosyFlush = 3, CuteHearts = 4, Freckles = 5,
    // +24 new blush styles (total 30)
    SunburnBridge = 6, HangoverUnderEye = 7, GuofengBlossom = 8, ButterflyCheek = 9,
    StarryFreckles = 10, PearlTearDrops = 11, CyberNeonStripe = 12, CatPawPrint = 13,
    SakuraPetalCheek = 14, SugarFrosting = 15, PuppyRedNose = 16, WinterFrostbite = 17,
    GoldLeafDust = 18, GothicBlackTears = 19, BoltGlowCheek = 20, RainbowSwipe = 21,
    PeachDewGlow = 22, GuofengPeachRouge = 23, DoubleAnimeSlash = 24, BearRoundDot = 25,
    StageGlitter = 26, EyeUnderlineRed = 27, PixelBlush = 28, InkWashTint = 29
}

internal enum AvatarMarkStyle
{
    None = 0, LeftEyeVerticalScar = 1, RightEyeVerticalScar = 2, UnderEyeStitch = 3,
    CrossScar = 4, CheekBandage = 5, Whiskers = 6, ForeheadSeal = 7, TearMole = 8,
    StarSticker = 9, HeartSticker = 10, LightningMark = 11, BattleScratch = 12, CyberCircuit = 13,
    // +46 new mark styles (total 60)
    TanjiroFlameMark = 14, NarutoSageWhiskers = 15, GaaraLoveKanji = 16, SasukeCurseTomoe = 17,
    PainNosePiercings = 18, KakashiEyeScar = 19, LuffyDoubleCheekScar = 20, AceFreckleCluster = 21,
    LawSideburnShadow = 22, SukunaFaceLines = 23, SixEyesAuraGlow = 24, SesshomaruMoonStripes = 25,
    InuyashaDemonMarks = 26, ItachiTearLines = 27, FlameHashiraMark = 28, MistCloudMark = 29,
    WaterWaveMark = 30, NezhaLotusMark = 31, AobingDragonScale = 32, CinnabarDot = 33,
    PlumHuadian = 34, LotusHuadian = 35, GoldSwordSigil = 36, ButterflyTempleMark = 37,
    HollowBoneMaskMark = 38, TitanEyeShiftLines = 39, EdgerunnerChromeLines = 40, MechaBarcode = 41,
    NeonDataStream = 42, NoseBridgeBandage = 43, CrossCheekBandage = 44, LipBeautyMole = 45,
    CrimsonEyelinerWing = 46, AstroMoonStarMark = 47, ThornRoseMark = 48, JesterDiamondEye = 49,
    GothCrossUnderEye = 50, FlameTotemCheek = 51, SnowflakeForehead = 52, OceanWaveCheek = 53,
    SteampunkGearMark = 54, MusicNoteSticker = 55, RainbowSticker = 56, SailorMoonCrescent = 57,
    TaijiYinYangForehead = 58, DarkCrackCorruption = 59
}

internal enum AvatarFrontHairStyle
{
    None = 0, SpikyShort = 1, MessyShonen = 2, CenterPart = 3, SideSweep = 4,
    BluntBangs = 5, AhogeShort = 6, SuperSpiky = 7, EyeCoverLong = 8, FluffyCurly = 9,
    WolfMullet = 10, HimeCut = 11, SlickBack = 12, CurtainAir = 13, TwinTufts = 14, LightningStreak = 15,
    // +54 new front hair styles (total 70)
    TanjiroFlameFringe = 16, GojoLooseSilver = 17, LuffyTousledShort = 18, NarutoSunSpikes = 19,
    SasukeLongFrames = 20, KakashiTiltSpikes = 21, LeviSideUndercut = 22, ErenLoosePart = 23,
    FrierenSymmPart = 24, AnyaSoftMBangs = 25, MikuLongSideBlunt = 26, RemAsymEyeCover = 27,
    ZeroTwoPartedLong = 28, YorGentleSweep = 29, DenjiJaggedMess = 30, MakimaSoftCurtain = 31,
    GetoSingleForeStrand = 32, MegumiUrchinSpikes = 33, SesshomaruSilverFrame = 34, WuxianDragonWhiskers = 35,
    LanWangjiNeatPart = 36, GanyuWispyAhoge = 37, RaidenRoyalSweep = 38, HuTaoBluntFrames = 39,
    NahidaElfCurl = 40, ZhongliCalmSweep = 41, ScaraHimeBowl = 42, ConanBackSpikesFront = 43,
    KaitoKidWindSweep = 44, BuzzCrewCut = 45, KoreanFrenchEight = 46, MangaBarcodeBangs = 47,
    BabyHairWisps = 48, ChoppyMicroBangs = 49, HongKongRetroWave = 50, VintageWoolCurls = 51,
    HeartAhogeBangs = 52, QuestionAhoge = 53, TwinAntennaAhoge = 54, PeekabooEarHighlight = 55,
    SplitTwoToneBangs = 56, CyberFiberGlow = 57, DreadlockFringe = 58, BraidedCrownFringe = 59,
    ElfFeatherWisps = 60, NobleRolledSide = 61, SlickOneDropStrand = 62, MochiMushroom = 63,
    HighLayerWolf = 64, CommaShonenPart = 65, SleekBluntBobBangs = 66, XianxiaTwinTendrils = 67,
    ClippedStarBangs = 68, FlameTipGradient = 69
}

internal enum AvatarBackHairStyle
{
    None = 0, ShortCrop = 1, FluffyShort = 2, HighPonytail = 3, TwinTails = 4,
    LongStraight = 5, LongWavy = 6, DoubleBuns = 7, LongWolf = 8, LowPonytail = 9,
    BobCut = 10, PuffyAfro = 11,
    // +44 new back hair styles (total 56)
    MikuUltraTwinTails = 12, LowTwinTailsSoft = 13, TwinDrillCurls = 14, SideSingleBraid = 15,
    TwinSchoolBraids = 16, GuofengHighTopknot = 17, XianxiaHalfFlowRibbon = 18, GuofengDoubleLoopBun = 19,
    TangHighChignonPin = 20, NezhaBunsRibbon = 21, ShinobuLowChignon = 22, MitsuriTripleBraids = 23,
    ZeroTwoFlowStraight = 24, FrierenHighTwinTails = 25, YorFluffyBunTails = 26, LeviTaperedNape = 27,
    ErenHalfUpBun = 28, KakashiWildSpikes = 29, SaiyanSpikyBack = 30, SasukeDucktailSpikes = 31,
    SesshomaruCloudLong = 32, CatEarHairBuns = 33, WoolCurlMedium = 34, JellyfishTwoTier = 35,
    ClavicleFlipOut = 36, RetroHkBigWaves = 37, HimeLongStraight = 38, SideSassyPonytail = 39,
    HighFlowerBun = 40, LowDoubleBuns = 41, PixieFlipShort = 42, TeddyFluffCurls = 43,
    MechaEnergyPonytail = 44, NebulaFloatLong = 45, FlameFlowHair = 46, SilkWaterWave = 47,
    IceCrystalPrisms = 48, DarkFeatherLayers = 49, BoxerTwinBraids = 50, StreetMulletTail = 51,
    InnerHighlightLong = 52, FirstLoveInwardBob = 53, FrenchLazyWaves = 54, GuofengStraightFlow = 55
}

internal enum AvatarHeadgearStyle
{
    None = 0, ForeheadBandana = 1, StrawHat = 2, CatEars = 3, BunnyEars = 4,
    BearEars = 5, FoxEars = 6, DemonHorns = 7, DragonHorns = 8, AngelHalo = 9,
    MiniCrown = 10, RibbonBow = 11, Beret = 12, HeadGoggles = 13, Headphones = 14, WizardHat = 15,
    // +64 new headgear styles (total 80)
    KonohaHeadband = 16, AkatsukiSlashBand = 17, ChopperPinkHat = 18, LawSpottedHat = 19,
    AceOrangeCowboy = 20, AnyaGoldCones = 21, ElfFlowerCrown = 22, MikuSquareClips = 23,
    ShinobuButterflyPin = 24, KanaoSideBow = 25, ZeroTwoRedHornsBand = 26, RaidenFanHairpin = 27,
    HuTaoPlumHat = 28, GuofengJadeCrown = 29, WuxianRedRibbon = 30, LanCloudHeadband = 31,
    NezhaGoldRings = 32, SailorMoonTiara = 33, KaitoWhiteTopHat = 34, SunWheelHairpin = 35,
    PirateCaptainTricorne = 36, KitsuneSideMask = 37, ChainsawHelmTop = 38, GundamVFin = 39,
    CyberCatHeadset = 40, HollowSideMask = 41,
    LopBunnyEars = 42, CorgiPuppyEars = 43, WolfFluffyEars = 44, ForestDeerAntlers = 45,
    CurledRamHorns = 46, UnicornCrystalHorn = 47, RoseWreathCrown = 48, LolitaLaceKc = 49,
    MaidFrillHeadpiece = 50, SailorNavyCap = 51, BaseballCapFront = 52, BaseballCapBack = 53,
    KnitBeanieHat = 54, BucketHat = 55, RetroNewsboyCap = 56, WesternCowboyHat = 57,
    ChefTallHat = 58, GraduationMortarboard = 59, BaroqueGemCrown = 60, DarkThornCrown = 61,
    FeatherTopHat = 62, ButterflyPinCluster = 63, StarHairClips = 64, ColorfulBarrettes = 65,
    SportSweatband = 66, PearlHeadband = 67, CloudHairClip = 68, MiniCatOnHead = 69,
    MiniBearOnHead = 70, MiniDuckOnHead = 71, MiniGhostOnHead = 72, MiniOctopusOnHead = 73,
    SproutLeafTop = 74, FriedEggToastTop = 75, GuofengGoldBuyao = 76, BambooConicalHat = 77,
    AstronautBubbleHelm = 78, SantaRedHat = 79
}

internal enum AvatarEyewearStyle
{
    None = 0, FullBlindfold = 1, LeftEyePatch = 2, RightEyePatch = 3, CoolShades = 4,
    RoundGlasses = 5, SquareGlasses = 6, HalfRimGlasses = 7, Monocle = 8, CyberVisor = 9,
    // +30 new eyewear styles (total 40)
    GojoRoundDarkShades = 10, WhiteBandageWrap = 11, LaceGothicBlindfold = 12, ButterflyEyeMask = 13,
    StarFrameGlasses = 14, HeartFrameGlasses = 15, CatEarGlasses = 16, OctagonGoldGlasses = 17,
    RimlessGoldGlasses = 18, NerdThickFrame = 19, UnderRimGlasses = 20, ChainGoldGlasses = 21,
    ConanGlareWhite = 22, PowerScouterVisor = 23, SteampunkBrassGoggles = 24, SkiMirrorGoggles = 25,
    HoloDataHud = 26, Y2kGradientShades = 27, AviatorPilotShades = 28, Pixel8BitShades = 29,
    Retro3DRedBlue = 30, FlipUpShades = 31, HeartTintShades = 32, FlameShapedShades = 33,
    BatWingGlasses = 34, CyberBionicEyeRing = 35, WhiteBandageLeftPatch = 36, ChuuniRedPatch = 37,
    PearlChainBlindfold = 38, GuofengSilkVeil = 39
}

internal enum AvatarEarAccessoryStyle
{
    None = 0, ZoroThreeGold = 1, DualGoldHoops = 2, SilverStuds = 3, StarDrops = 4,
    HanafudaCards = 5, PearlDrops = 6, CrossDrop = 7,
    // +32 new ear accessory styles (total 40)
    SunHanafudaDeluxe = 8, StarMoonEarCuff = 9, ChainEarCuff = 10, DoubleSilverCuff = 11,
    RibbonTasselDrops = 12, ChineseKnotTassel = 13, JadePingAnDisc = 14, BambooJadeDrops = 15,
    SakuraBlossomDrops = 16, AsymMoonStarDrops = 17, CrystalTeardrop = 18, HeartChainDrops = 19,
    GummyBearDrops = 20, StrawberryDrops = 21, PokerSuitDrops = 22, KeyLockDrops = 23,
    FeatherLongDrops = 24, ShrineBellDrops = 25, RedLanternDrops = 26, FoldingFanDrops = 27,
    SeashellPearlDrops = 28, SnowflakeDrops = 29, FlameDrops = 30, LightningMetalDrops = 31,
    MiniSwordDrops = 32, RoseDrops = 33, MiniGhostDrops = 34, SteampunkGearDrops = 35,
    CyberGlowStuds = 36, WirelessEarbuds = 37, TacticalCommsMic = 38, BatAngelAsymWings = 39
}

internal enum AvatarOutfitStyle
{
    None = 0, SamuraiKimono = 1, SailorCollar = 2, HighCollarCoat = 3, Hoodie = 4,
    ShirtAndTie = 5, CozyScarf = 6, PirateVest = 7, MechaCollar = 8, RoyalCape = 9,
    // +46 new outfit styles (total 56)
    DemonSlayerCheckHaori = 10, DemonSlayerFlameHaori = 11, DemonSlayerButterflyHaori = 12, DemonSlayerSplitHaori = 13,
    JujutsuGoldButton = 14, AkatsukiRedCloud = 15, MarineJusticeCoat = 16, SurveyCorpsCloak = 17,
    KonohaJoninVest = 18, ShinigamiWhiteCollar = 19, JkBlazerPlaidBow = 20, DkGakuranCollar = 21,
    WizardSchoolRobe = 22, GothicLolitaLace = 23, MaidFrillApron = 24, ShrineMikoRedWhite = 25,
    XianxiaWideSleeveJade = 26, MingHanfuStandCollar = 27, TangRuqunSilkRibbon = 28, NeoChineseQipao = 29,
    RepublicStudentTunic = 30, CyberTechZipper = 31, SpacesuitRingCollar = 32, ScientistLabCoat = 33,
    BikerLeatherJacket = 34, VarsityBaseballJacket = 35, PreppyVNeckVest = 36, OffShoulderSweater = 37,
    FrenchSquarePuff = 38, ChanelTweedJacket = 39, CeoSuitSilkCravat = 40, GalaPearlNecklace = 41,
    VintageDenimJacket = 42, OutdoorShellZipper = 43, SportJerseyVNeck = 44, HoodieSilverChain = 45,
    PlushKigurumiCollar = 46, FurTrimWinterCoat = 47, KnightSilverPauldron = 48, VampireHighCape = 49,
    StarryMageCloak = 50, PirateRuffleShirt = 51, DenimOverallStraps = 52, DetectivePlaidCape = 53,
    RacerStandSuit = 54, SummerYukataFirework = 55,
    // +5 dedicated iconic anime outfits (total 61) — appended at end for full FTC1 backwards compatibility
    NezukoKimonoHaori = 56, NarutoShippudenJacket = 57, FrierenMageCape = 58, ZeroTwoRedUniform = 59, NezhaLotusArmor = 60
}

internal enum AvatarBackPropStyle
{
    None = 0, ThreeKatanaHilts = 1, SingleKatana = 2, CrossedSwords = 3, HakiLightning = 4,
    FlameAura = 5, SakuraPetals = 6, StarSparkles = 7, AngelWings = 8, DemonWings = 9,
    MagicCircle = 10, CyberRing = 11, MusicNotes = 12, FluffyClouds = 13,
    // +56 new back prop styles (total 70)
    ZangetsuGiantBlade = 14, ThunderBreathingRing = 15, WaterBreathingWaves = 16, FlameDragonAura = 17,
    FlowerBreathingSwirl = 18, SusanooRibWings = 19, NineTailsChakra = 20, TruthSeekerOrbs = 21,
    HollowPurpleOrbs = 22, SukunaCrimsonSlashes = 23, GearFiveWhiteClouds = 24, OdmTwinBlades = 25,
    MagicalGirlWand = 26, FrierenCrescentStaff = 27, FlyingSwordArray = 28, TaijiBaguaHalo = 29,
    DunhuangSilkRibbons = 30, GreenLotusHalo = 31, NezhaSilkFireWheels = 32, VocaloidEqBars = 33,
    AnyaFloatingPeanuts = 34, ElectricSparksArc = 35, MechaFinFunnels = 36, DualLightsabers = 37,
    ReaperGiantScythe = 38, RadiantLightBow = 39, FloatingGrimoire = 40, ZodiacAstroRing = 41,
    PhoenixFireWings = 42, MechaSteelWings = 43, IceCrystalWings = 44, ButterflyFairyWings = 45,
    WhiteNineFoxTails = 46, FluffyCatTail = 47, CuteBunnyTailBow = 48, DemonHeartTail = 49,
    WinterSnowflakes = 50, AutumnMapleLeaves = 51, SummerFireflies = 52, RainbowBubbles = 53,
    FloatingHeartBubbles = 54, PastelRainbowArch = 55, CrescentNightSky = 56, SolarSunburstHalo = 57,
    Pixel8BitParticles = 58, BlackHoleVortex = 59, PastelRibbons = 60, PaperPlanesClouds = 61,
    FloatingGhostBuddy = 62, FloatingCatBuddy = 63, FloatingShibaBuddy = 64, FloatingPuffBuddy = 65,
    NeonBoltFrame = 66, RetroFilmStrip = 67, RoseThornWreath = 68, BambooInkMist = 69
}

internal enum AvatarRingStyle
{
    Standard = 0, DoubleTech = 1, NeonGlow = 2, CuteDashed = 3, RoyalBadge = 4,
    // +20 new ring styles (total 25)
    SakuraWreathRing = 5, LightningJaggedRing = 6, FlameBlazeRing = 7, IcePrismRing = 8,
    DualOrbitPlanets = 9, BaguaGuofengRing = 10, PorcelainCloudRing = 11, CyberPixelDashRing = 12,
    RadarScanRing = 13, SweetBowRing = 14, GothicThornRing = 15, CandyStripeRing = 16,
    RunicArcaneRing = 17, HeartbeatPulseRing = 18, GoldLaurelRing = 19, PearlBeadsRing = 20,
    NeonDualGradient = 21, InkBrushStrokeRing = 22, MinimalHairlineRing = 23, DiamondFacetRing = 24
}

internal enum AvatarPortrait3DStyle
{
    CrystalSphere3D = 0,
    FigurePopOut3D = 1,
    Hologram3D = 2,
    StudioRelief3D = 3,
    // Flagship Naked-Eye 3D / 4D Depth Parallax + Apex-style Floating Halo behind character (appended for 100% FTC1 compatibility)
    NakedEyeHalo3D = 4
}

/// <summary>
/// Full customizable character recipe supporting game-style fine-tuning and compact FTC1 look-code sharing.
/// </summary>
internal sealed class AvatarRecipe
{
    [JsonPropertyName("n")] public string Name { get; set; } = "自定义形象";

    // Part selections
    [JsonPropertyName("fs")] public AvatarFaceShape FaceShape { get; set; } = AvatarFaceShape.RoundChibi;
    [JsonPropertyName("ey")] public AvatarEyeStyle EyeStyle { get; set; } = AvatarEyeStyle.SharpSwordsman;
    [JsonPropertyName("es")] public AvatarEyeState EyeState { get; set; } = AvatarEyeState.BothOpen;
    [JsonPropertyName("br")] public AvatarBrowStyle BrowStyle { get; set; } = AvatarBrowStyle.SharpSword;
    [JsonPropertyName("mo")] public AvatarMouthStyle MouthStyle { get; set; } = AvatarMouthStyle.SweetSmile;
    [JsonPropertyName("bl")] public AvatarBlushStyle BlushStyle { get; set; } = AvatarBlushStyle.SoftOval;
    [JsonPropertyName("mk")] public AvatarMarkStyle MarkStyle { get; set; } = AvatarMarkStyle.None;
    [JsonPropertyName("fh")] public AvatarFrontHairStyle FrontHair { get; set; } = AvatarFrontHairStyle.MessyShonen;
    [JsonPropertyName("bh")] public AvatarBackHairStyle BackHair { get; set; } = AvatarBackHairStyle.ShortCrop;
    [JsonPropertyName("hg")] public AvatarHeadgearStyle Headgear { get; set; } = AvatarHeadgearStyle.None;
    [JsonPropertyName("ew")] public AvatarEyewearStyle Eyewear { get; set; } = AvatarEyewearStyle.None;
    [JsonPropertyName("ea")] public AvatarEarAccessoryStyle EarAccessory { get; set; } = AvatarEarAccessoryStyle.None;
    [JsonPropertyName("of")] public AvatarOutfitStyle Outfit { get; set; } = AvatarOutfitStyle.None;
    [JsonPropertyName("bp")] public AvatarBackPropStyle BackProp { get; set; } = AvatarBackPropStyle.None;
    [JsonPropertyName("rg")] public AvatarRingStyle RingStyle { get; set; } = AvatarRingStyle.Standard;

    // Palette colors (hex)
    [JsonPropertyName("sk")] public string SkinHex { get; set; } = "#FFEAD8";
    [JsonPropertyName("hc")] public string HairHex { get; set; } = "#3B4A6B";
    [JsonPropertyName("hh")] public string HairHighlightHex { get; set; } = "#7FA4E8";
    [JsonPropertyName("ec")] public string EyeHex { get; set; } = "#2B3A55";
    [JsonPropertyName("bc")] public string BrowHex { get; set; } = "";
    [JsonPropertyName("blc")] public string BlushHex { get; set; } = "#FF86AC";
    [JsonPropertyName("mc")] public string MarkHex { get; set; } = "#A84A4A";
    [JsonPropertyName("hgc")] public string HeadgearHex { get; set; } = "#1E242E";
    [JsonPropertyName("hgt")] public string HeadgearTrimHex { get; set; } = "#EAB308";
    [JsonPropertyName("ewc")] public string EyewearHex { get; set; } = "#1E293B";
    [JsonPropertyName("eac")] public string EarAccHex { get; set; } = "#F5B82E";
    [JsonPropertyName("ofc")] public string OutfitHex { get; set; } = "#1D5E46";
    [JsonPropertyName("oft")] public string OutfitTrimHex { get; set; } = "#DC2626";
    [JsonPropertyName("bpc")] public string BackPropHex { get; set; } = "#10B981";
    [JsonPropertyName("bgc")] public string OrbBgHex { get; set; } = "";
    [JsonPropertyName("rgc")] public string RingHex { get; set; } = "";

    // Fine-tuning sliders
    [JsonPropertyName("hs")] public int HeadScale { get; set; } = 100;
    [JsonPropertyName("eys")] public int EyeScale { get; set; } = 100;
    [JsonPropertyName("eyx")] public int EyeSpacing { get; set; } = 0;
    [JsonPropertyName("eyy")] public int EyeOffsetY { get; set; } = 0;
    [JsonPropertyName("bry")] public int BrowOffsetY { get; set; } = 0;
    [JsonPropertyName("bra")] public int BrowAngle { get; set; } = 0;
    [JsonPropertyName("brt")] public int BrowThickness { get; set; } = 100;
    [JsonPropertyName("mos")] public int MouthScale { get; set; } = 100;
    [JsonPropertyName("moy")] public int MouthOffsetY { get; set; } = 0;
    [JsonPropertyName("mks")] public int MarkScale { get; set; } = 100;
    [JsonPropertyName("mkx")] public int MarkOffsetX { get; set; } = 0;
    [JsonPropertyName("mky")] public int MarkOffsetY { get; set; } = 0;
    [JsonPropertyName("bla")] public int BlushAlpha { get; set; } = 55;
    [JsonPropertyName("hy")] public int HairOffsetY { get; set; } = 0;
    [JsonPropertyName("hgy")] public int HeadgearOffsetY { get; set; } = 0;
    [JsonPropertyName("ol")] public int OutlineScale { get; set; } = 100;
    [JsonPropertyName("bk")] public bool EnableBlink { get; set; } = true;
    [JsonPropertyName("ch")] public bool ShowQuotaChip { get; set; } = true;

    [JsonPropertyName("tp")] public string? BundledThemePreset { get; set; }
    [JsonPropertyName("ta")] public string? BundledCustomAccentHex { get; set; }
    [JsonPropertyName("tc")] public UiCornerStyle? BundledCornerStyle { get; set; }

    // Official Anime Portrait ("动漫真人") mode fields — all nullable for 100% FTC1 backwards compatibility
    [JsonPropertyName("pt")] public string? PortraitId { get; set; }
    [JsonPropertyName("pu")] public string? PortraitUrl { get; set; }
    [JsonPropertyName("ps")] public string? PortraitSeries { get; set; }
    [JsonPropertyName("pz")] public int? PortraitZoom { get; set; }
    [JsonPropertyName("px")] public int? PortraitOffsetX { get; set; }
    [JsonPropertyName("py")] public int? PortraitOffsetY { get; set; }
    [JsonPropertyName("p3")] public AvatarPortrait3DStyle? Portrait3DStyle { get; set; }
    [JsonPropertyName("pd")] public int? Portrait3DDepth { get; set; }

    // True 3D Sculpted Figure ("真 3D 建模") mode — nullable for 100% FTC1 backwards compatibility
    [JsonPropertyName("t3")] public True3DAvatarConfig? True3D { get; set; }

    [JsonIgnore] public bool IsTrue3D => True3D is { Enabled: true };
    [JsonIgnore] public bool IsAnimePortrait => !IsTrue3D && !string.IsNullOrWhiteSpace(PortraitId);

    public void ClearPortraitMode()
    {
        PortraitId = null;
        PortraitUrl = null;
        PortraitSeries = null;
        PortraitZoom = null;
        PortraitOffsetX = null;
        PortraitOffsetY = null;
        Portrait3DStyle = null;
        Portrait3DDepth = null;
    }

    public AvatarRecipe Clone()
    {
        var json = JsonSerializer.Serialize(this);
        return (JsonSerializer.Deserialize<AvatarRecipe>(json) ?? new AvatarRecipe()).Clamp();
    }

    public AvatarRecipe Clamp()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "自定义形象" : Name.Trim()[..Math.Min(Name.Trim().Length, 24)];
        FaceShape = ClampEnum(FaceShape);
        EyeStyle = ClampEnum(EyeStyle);
        EyeState = ClampEnum(EyeState);
        BrowStyle = ClampEnum(BrowStyle);
        MouthStyle = ClampEnum(MouthStyle);
        BlushStyle = ClampEnum(BlushStyle);
        MarkStyle = ClampEnum(MarkStyle);
        FrontHair = ClampEnum(FrontHair);
        BackHair = ClampEnum(BackHair);
        Headgear = ClampEnum(Headgear);
        Eyewear = ClampEnum(Eyewear);
        EarAccessory = ClampEnum(EarAccessory);
        Outfit = ClampEnum(Outfit);
        BackProp = ClampEnum(BackProp);
        RingStyle = ClampEnum(RingStyle);

        SkinHex = NormHex(SkinHex, "#FFEAD8");
        HairHex = NormHex(HairHex, "#3B4A6B");
        HairHighlightHex = NormHex(HairHighlightHex, "#7FA4E8");
        EyeHex = NormHex(EyeHex, "#2B3A55");
        BrowHex = string.IsNullOrWhiteSpace(BrowHex) ? "" : NormHex(BrowHex, HairHex);
        BlushHex = NormHex(BlushHex, "#FF86AC");
        MarkHex = NormHex(MarkHex, "#A84A4A");
        HeadgearHex = NormHex(HeadgearHex, "#1E242E");
        HeadgearTrimHex = NormHex(HeadgearTrimHex, "#EAB308");
        EyewearHex = NormHex(EyewearHex, "#1E293B");
        EarAccHex = NormHex(EarAccHex, "#F5B82E");
        OutfitHex = NormHex(OutfitHex, "#1D5E46");
        OutfitTrimHex = NormHex(OutfitTrimHex, "#DC2626");
        BackPropHex = NormHex(BackPropHex, "#10B981");
        OrbBgHex = string.IsNullOrWhiteSpace(OrbBgHex) ? "" : NormHex(OrbBgHex, "");
        RingHex = string.IsNullOrWhiteSpace(RingHex) ? "" : NormHex(RingHex, "");

        HeadScale = Math.Clamp(HeadScale, 80, 115);
        EyeScale = Math.Clamp(EyeScale, 70, 140);
        EyeSpacing = Math.Clamp(EyeSpacing, -12, 12);
        EyeOffsetY = Math.Clamp(EyeOffsetY, -12, 12);
        BrowOffsetY = Math.Clamp(BrowOffsetY, -12, 12);
        BrowAngle = Math.Clamp(BrowAngle, -25, 25);
        BrowThickness = Math.Clamp(BrowThickness, 70, 160);
        MouthScale = Math.Clamp(MouthScale, 70, 140);
        MouthOffsetY = Math.Clamp(MouthOffsetY, -12, 12);
        MarkScale = Math.Clamp(MarkScale, 60, 150);
        MarkOffsetX = Math.Clamp(MarkOffsetX, -15, 15);
        MarkOffsetY = Math.Clamp(MarkOffsetY, -15, 15);
        BlushAlpha = Math.Clamp(BlushAlpha, 0, 100);
        HairOffsetY = Math.Clamp(HairOffsetY, -10, 10);
        HeadgearOffsetY = Math.Clamp(HeadgearOffsetY, -12, 12);
        OutlineScale = Math.Clamp(OutlineScale, 70, 150);

        PortraitId = string.IsNullOrWhiteSpace(PortraitId) ? null : PortraitId.Trim()[..Math.Min(PortraitId.Trim().Length, 64)];
        if (string.IsNullOrWhiteSpace(PortraitUrl))
        {
            PortraitUrl = null;
        }
        else
        {
            var trimmedUrl = PortraitUrl.Trim();
            PortraitUrl = Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? trimmedUrl[..Math.Min(trimmedUrl.Length, 512)]
                : null;
        }
        PortraitSeries = string.IsNullOrWhiteSpace(PortraitSeries) ? null : PortraitSeries.Trim()[..Math.Min(PortraitSeries.Trim().Length, 24)];
        PortraitZoom = PortraitZoom.HasValue ? Math.Clamp(PortraitZoom.Value, 80, 180) : null;
        PortraitOffsetX = PortraitOffsetX.HasValue ? Math.Clamp(PortraitOffsetX.Value, -45, 45) : null;
        PortraitOffsetY = PortraitOffsetY.HasValue ? Math.Clamp(PortraitOffsetY.Value, -45, 45) : null;
        Portrait3DStyle = Portrait3DStyle.HasValue && Enum.IsDefined(Portrait3DStyle.Value) ? Portrait3DStyle.Value : null;
        Portrait3DDepth = Portrait3DDepth.HasValue ? Math.Clamp(Portrait3DDepth.Value, 0, 100) : null;
        True3D?.Clamp();
        return this;
    }

    private static T ClampEnum<T>(T value) where T : struct, Enum =>
        Enum.IsDefined(value) ? value : default;

    private static string NormHex(string? raw, string fallback) =>
        SwitcherPalette.TryParseHexColor(raw, out var c) ? SwitcherPalette.ToHexColor(c) : fallback;
}

internal static class AvatarCodeCodec
{
    public const string Prefix = "FTC1:";

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [ThreadStatic]
    private static System.Buffers.ArrayBufferWriter<byte>? _fpBuf;

    /// <summary>
    /// Fast, near-zero-allocation content fingerprint for change detection on hot UI timers
    /// (avoids Clone + 256 KB DeflateStream allocations on every 750ms TrackHostWindow tick!).
    /// </summary>
    public static ulong ComputeFastFingerprint(AvatarRecipe recipe)
    {
        var buf = _fpBuf ??= new System.Buffers.ArrayBufferWriter<byte>(2048);
        buf.Clear();
        using (var writer = new Utf8JsonWriter(buf))
            JsonSerializer.Serialize(writer, recipe, CompactJson);
        ReadOnlySpan<byte> span = buf.WrittenSpan;
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < span.Length; i++)
        {
            h ^= span[i];
            h *= 1099511628211UL;
        }
        return h ^ ((ulong)span.Length << 32);
    }

    public static string Encode(AvatarRecipe recipe)
    {
        var clean = recipe.Clone();
        var rawBytes = JsonSerializer.SerializeToUtf8Bytes(clean, CompactJson);
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(rawBytes, 0, rawBytes.Length);
        var comp = ms.ToArray();

        var crc = ComputeCrc16(comp);
        var payload = new byte[comp.Length + 2];
        Buffer.BlockCopy(comp, 0, payload, 0, comp.Length);
        payload[^2] = (byte)(crc >> 8);
        payload[^1] = (byte)(crc & 0xFF);

        var b64 = Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return Prefix + b64;
    }

    public static bool TryDecode(string? input, out AvatarRecipe? recipe, out string error)
    {
        recipe = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "请输入或粘贴 FTC1: 开头的样子码。";
            return false;
        }

        var trimmed = input.Trim().Trim('"', '\'', '`', ' ');
        var idx = trimmed.IndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            error = "样子码格式不正确，需以 FTC1: 开头。";
            return false;
        }

        var token = trimmed[(idx + Prefix.Length)..];
        var sb = new StringBuilder(token.Length);
        foreach (var ch in token)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_') sb.Append(ch);
            else if (char.IsWhiteSpace(ch)) continue;
            else break;
        }

        var b64 = sb.ToString().Replace('-', '+').Replace('_', '/');
        var mod = b64.Length % 4;
        if (mod == 2) b64 += "==";
        else if (mod == 3) b64 += "=";
        else if (mod == 1) { error = "样子码不完整，请重新复制。"; return false; }

        byte[] payload;
        try { payload = Convert.FromBase64String(b64); }
        catch { error = "样子码字符损坏，无法解码。"; return false; }

        if (payload.Length < 4)
        {
            error = "样子码数据过短，已损坏。";
            return false;
        }

        var compLen = payload.Length - 2;
        var expectedCrc = (ushort)((payload[^2] << 8) | payload[^1]);
        var actualCrc = ComputeCrc16(payload.AsSpan(0, compLen));
        if (expectedCrc != actualCrc)
        {
            error = "样子码校验失败，可能复制漏字或被篡改。";
            return false;
        }

        try
        {
            using var inMs = new MemoryStream(payload, 0, compLen);
            using var ds = new DeflateStream(inMs, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            var buf = new byte[4096];
            int total = 0, read;
            while ((read = ds.Read(buf, 0, buf.Length)) > 0)
            {
                total += read;
                if (total > 64 * 1024) { error = "样子码数据超限。"; return false; }
                outMs.Write(buf, 0, read);
            }

            var decoded = JsonSerializer.Deserialize<AvatarRecipe>(outMs.ToArray(), CompactJson);
            if (decoded is null) { error = "样子码内容为空。"; return false; }
            recipe = decoded.Clamp();
            return true;
        }
        catch
        {
            error = "样子码解压或解析失败，请确认版本兼容。";
            return false;
        }
    }

    private static ushort ComputeCrc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }
}

internal static class AvatarPresets
{
    public static IReadOnlyList<AvatarRecipe> All { get; } =
    [
        CreateZoroSwordsman(),
        CreateMochiCat(),
        CreateSakuraBunny(),
        CreateGojoSorcerer(),
        CreateStrawHatCaptain(),
        CreateBambooGirl(),
        CreateCyberGeek(),
        CreateHoneyBear(),
        CreateTanjiroSun(),
        CreateNarutoNineTails(),
        CreateUchihaSharingan(),
        CreateFrierenElf(),
        CreateAnyaTelepath(),
        CreateMikuDiva(),
        CreateZeroTwoDarling(),
        CreateLeviCaptain(),
        CreateNezhaLotus(),
        CreateXianxiaImmortal(),
        CreateShrineMiko(),
        CreateGothicLolita(),
        CreateKaitoPhantom(),
        CreateSukunaCurseKing(),
        CreateCreamLopBunny(),
        CreateRetroY2kGirl()
    ];

    public static AvatarRecipe CreateZoroSwordsman() => new()
    {
        Name = "三刀流剑士(索隆)",
        FaceShape = AvatarFaceShape.SharpAnime, SkinHex = "#F7DCC4",
        FrontHair = AvatarFrontHairStyle.SpikyShort, BackHair = AvatarBackHairStyle.ShortCrop,
        HairHex = "#2E8B57", HairHighlightHex = "#62C98A",
        EyeStyle = AvatarEyeStyle.SharpSwordsman, EyeState = AvatarEyeState.LeftClosed, EyeHex = "#1F2937",
        BrowStyle = AvatarBrowStyle.SharpSword, BrowHex = "#1E5E3A", BrowAngle = 10, BrowThickness = 120,
        MouthStyle = AvatarMouthStyle.ConfidentGrin, BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.LeftEyeVerticalScar, MarkHex = "#993B3B",
        Headgear = AvatarHeadgearStyle.ForeheadBandana, HeadgearHex = "#1B2028", HeadgearTrimHex = "#374151", HeadgearOffsetY = 2,
        Eyewear = AvatarEyewearStyle.None, EarAccessory = AvatarEarAccessoryStyle.ZoroThreeGold, EarAccHex = "#F5B82E",
        Outfit = AvatarOutfitStyle.SamuraiKimono, OutfitHex = "#184E3B", OutfitTrimHex = "#B91C1C",
        BackProp = AvatarBackPropStyle.ThreeKatanaHilts, BackPropHex = "#10B981",
        RingStyle = AvatarRingStyle.NeonGlow, RingHex = "#16A34A", OrbBgHex = "#E8F7EE",
        BundledThemePreset = "matcha_latte", BundledCustomAccentHex = "#16A34A", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateMochiCat() => new()
    {
        Name = "奶油麻薯猫",
        FaceShape = AvatarFaceShape.PlumpMochi, SkinHex = "#FFFFFF",
        FrontHair = AvatarFrontHairStyle.None, BackHair = AvatarBackHairStyle.None,
        HairHex = "#A5D8FF", HairHighlightHex = "#E0F2FE",
        EyeStyle = AvatarEyeStyle.HappyCrescent, EyeState = AvatarEyeState.BothOpen, EyeHex = "#2E344A",
        BrowStyle = AvatarBrowStyle.None, MouthStyle = AvatarMouthStyle.CatOmega,
        BlushStyle = AvatarBlushStyle.SoftOval, BlushHex = "#FF88AE", BlushAlpha = 70,
        Headgear = AvatarHeadgearStyle.CatEars, HeadgearHex = "#DCEEFF", HeadgearTrimHex = "#FFA8C6",
        BackProp = AvatarBackPropStyle.StarSparkles, BackPropHex = "#38BDF8",
        RingStyle = AvatarRingStyle.Standard,
        BundledThemePreset = "cloud_cream", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateSakuraBunny() => new()
    {
        Name = "樱花软糖兔",
        FaceShape = AvatarFaceShape.RoundChibi, SkinHex = "#FFF4F7",
        FrontHair = AvatarFrontHairStyle.BluntBangs, BackHair = AvatarBackHairStyle.TwinTails,
        HairHex = "#F48FB1", HairHighlightHex = "#FCE4EC",
        EyeStyle = AvatarEyeStyle.StarryBig, EyeHex = "#D81B60",
        BrowStyle = AvatarBrowStyle.GentleArc, MouthStyle = AvatarMouthStyle.SweetSmile,
        BlushStyle = AvatarBlushStyle.CuteHearts, BlushHex = "#FF7AA8", BlushAlpha = 75,
        Headgear = AvatarHeadgearStyle.BunnyEars, HeadgearHex = "#FFD6E5", HeadgearTrimHex = "#F472B6",
        Outfit = AvatarOutfitStyle.SailorCollar, OutfitHex = "#EC4899", OutfitTrimHex = "#FFFFFF",
        BackProp = AvatarBackPropStyle.SakuraPetals, BackPropHex = "#F472B6",
        RingStyle = AvatarRingStyle.CuteDashed,
        BundledThemePreset = "sakura_mochi", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateGojoSorcerer() => new()
    {
        Name = "白发眼罩术师",
        FaceShape = AvatarFaceShape.SharpAnime, SkinHex = "#FFF0E4",
        FrontHair = AvatarFrontHairStyle.SuperSpiky, BackHair = AvatarBackHairStyle.FluffyShort,
        HairHex = "#E9EEF8", HairHighlightHex = "#FFFFFF",
        EyeStyle = AvatarEyeStyle.SixEyesNebula, EyeHex = "#38BDF8",
        BrowStyle = AvatarBrowStyle.FlatCool, MouthStyle = AvatarMouthStyle.ConfidentGrin, MouthScale = 112,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        Eyewear = AvatarEyewearStyle.FullBlindfold, EyewearHex = "#141824",
        Outfit = AvatarOutfitStyle.JujutsuGoldButton, OutfitHex = "#1A1E2E", OutfitTrimHex = "#818CF8",
        BackProp = AvatarBackPropStyle.HollowPurpleOrbs, BackPropHex = "#8B5CF6",
        RingStyle = AvatarRingStyle.DoubleTech, RingHex = "#8B5CF6", OrbBgHex = "#EEF2FF",
        BundledThemePreset = "taro_mist", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateStrawHatCaptain() => new()
    {
        Name = "草帽冒险家",
        FaceShape = AvatarFaceShape.RoundChibi, SkinHex = "#F9DEC5",
        FrontHair = AvatarFrontHairStyle.LuffyTousledShort, BackHair = AvatarBackHairStyle.ShortCrop,
        HairHex = "#1E222B", HairHighlightHex = "#475569",
        EyeStyle = AvatarEyeStyle.SparkleRound, EyeHex = "#1E293B", EyeScale = 108,
        BrowStyle = AvatarBrowStyle.ThickHero, MouthStyle = AvatarMouthStyle.HappyOpen, MouthScale = 112,
        BlushStyle = AvatarBlushStyle.AnimeSlash, BlushAlpha = 35,
        MarkStyle = AvatarMarkStyle.UnderEyeStitch, MarkHex = "#5A3328",
        Headgear = AvatarHeadgearStyle.StrawHat, HeadgearHex = "#F3C653", HeadgearTrimHex = "#DC2626",
        Outfit = AvatarOutfitStyle.PirateVest, OutfitHex = "#DC2626", OutfitTrimHex = "#FACC15",
        BackProp = AvatarBackPropStyle.GearFiveWhiteClouds, BackPropHex = "#F97316",
        RingStyle = AvatarRingStyle.Standard, RingHex = "#EF4444",
        BundledThemePreset = "cloud_cream", BundledCustomAccentHex = "#EF4444", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateBambooGirl() => new()
    {
        Name = "竹筒鬼杀少女",
        FaceShape = AvatarFaceShape.SoftOval, SkinHex = "#FFF1E6",
        FrontHair = AvatarFrontHairStyle.CurtainAir, BackHair = AvatarBackHairStyle.LongWavy,
        HairHex = "#1F1A24", HairHighlightHex = "#EA7B3C",
        EyeStyle = AvatarEyeStyle.SparkleRound, EyeHex = "#F472B6", EyeScale = 108,
        BrowStyle = AvatarBrowStyle.SoftDroop, MouthStyle = AvatarMouthStyle.BiteBamboo,
        BlushStyle = AvatarBlushStyle.SoftOval, BlushHex = "#FF9BB8", BlushAlpha = 60,
        Headgear = AvatarHeadgearStyle.RibbonBow, HeadgearHex = "#F472B6", HeadgearTrimHex = "#FDF2F8",
        Outfit = AvatarOutfitStyle.NezukoKimonoHaori, OutfitHex = "#F48FB1", OutfitTrimHex = "#1F181D",
        BackProp = AvatarBackPropStyle.SakuraPetals, BackPropHex = "#FB7185",
        RingStyle = AvatarRingStyle.SakuraWreathRing,
        BundledThemePreset = "sakura_mochi", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateCyberGeek() => new()
    {
        Name = "赛博霓虹极客",
        FaceShape = AvatarFaceShape.SharpAnime, SkinHex = "#FDEEE3",
        FrontHair = AvatarFrontHairStyle.CyberFiberGlow, BackHair = AvatarBackHairStyle.LongWolf,
        HairHex = "#0EA5E9", HairHighlightHex = "#67E8F9",
        EyeStyle = AvatarEyeStyle.CyberReticle, EyeHex = "#22D3EE",
        BrowStyle = AvatarBrowStyle.CyberNeonBar, MouthStyle = AvatarMouthStyle.CuteFang,
        BlushStyle = AvatarBlushStyle.CyberNeonStripe, BlushHex = "#38BDF8", BlushAlpha = 55,
        MarkStyle = AvatarMarkStyle.EdgerunnerChromeLines, MarkHex = "#38BDF8",
        Headgear = AvatarHeadgearStyle.CyberCatHeadset, HeadgearHex = "#1E293B", HeadgearTrimHex = "#22D3EE",
        Eyewear = AvatarEyewearStyle.HoloDataHud, EyewearHex = "#06B6D4",
        Outfit = AvatarOutfitStyle.CyberTechZipper, OutfitHex = "#1E293B", OutfitTrimHex = "#38BDF8",
        BackProp = AvatarBackPropStyle.CyberRing, BackPropHex = "#38BDF8",
        RingStyle = AvatarRingStyle.RadarScanRing, RingHex = "#06B6D4", OrbBgHex = "#0F172A",
        BundledThemePreset = "obsidian_aurora", BundledCornerStyle = UiCornerStyle.Crisp
    };

    public static AvatarRecipe CreateHoneyBear() => new()
    {
        Name = "焦糖蜂蜜熊",
        FaceShape = AvatarFaceShape.PlumpMochi, SkinHex = "#FFF3E0",
        FrontHair = AvatarFrontHairStyle.FluffyCurly, BackHair = AvatarBackHairStyle.FluffyShort,
        HairHex = "#C68642", HairHighlightHex = "#F3C78A",
        EyeStyle = AvatarEyeStyle.CuteDot, EyeHex = "#3E2723",
        BrowStyle = AvatarBrowStyle.CuteDot, MouthStyle = AvatarMouthStyle.BearSnout,
        BlushStyle = AvatarBlushStyle.BearRoundDot, BlushHex = "#FF9E80", BlushAlpha = 70,
        MarkStyle = AvatarMarkStyle.StarSticker, MarkHex = "#F59E0B",
        Headgear = AvatarHeadgearStyle.BearEars, HeadgearHex = "#D79B5B", HeadgearTrimHex = "#FFE0B2",
        Outfit = AvatarOutfitStyle.CozyScarf, OutfitHex = "#EA580C", OutfitTrimHex = "#FDE68A",
        BackProp = AvatarBackPropStyle.FluffyClouds, BackPropHex = "#F59E0B",
        RingStyle = AvatarRingStyle.CuteDashed,
        BundledThemePreset = "cloud_cream", BundledCustomAccentHex = "#F97316", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateTanjiroSun() => new()
    {
        Name = "日轮炭火剑士",
        FaceShape = AvatarFaceShape.SharpAnime, SkinHex = "#FFEAD8",
        FrontHair = AvatarFrontHairStyle.TanjiroFlameFringe, BackHair = AvatarBackHairStyle.FluffyShort,
        HairHex = "#3E1B22", HairHighlightHex = "#A6323F",
        EyeStyle = AvatarEyeStyle.SparkleRound, EyeHex = "#8E2438",
        BrowStyle = AvatarBrowStyle.GentleThick, MouthStyle = AvatarMouthStyle.SweetSmile,
        BlushStyle = AvatarBlushStyle.SoftOval, BlushAlpha = 35,
        MarkStyle = AvatarMarkStyle.TanjiroFlameMark, MarkHex = "#9F1D2C",
        EarAccessory = AvatarEarAccessoryStyle.SunHanafudaDeluxe, EarAccHex = "#EF4444",
        Outfit = AvatarOutfitStyle.DemonSlayerCheckHaori, OutfitHex = "#10B981", OutfitTrimHex = "#111827",
        BackProp = AvatarBackPropStyle.WaterBreathingWaves, BackPropHex = "#38BDF8",
        RingStyle = AvatarRingStyle.FlameBlazeRing, RingHex = "#10B981", OrbBgHex = "#ECFDF5",
        BundledThemePreset = "matcha_latte", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateNarutoNineTails() => new()
    {
        Name = "金发九尾忍者",
        FaceShape = AvatarFaceShape.RoundChibi, SkinHex = "#FDE4CC",
        FrontHair = AvatarFrontHairStyle.NarutoSunSpikes, BackHair = AvatarBackHairStyle.ShortCrop,
        HairHex = "#FACC15", HairHighlightHex = "#FEF08A",
        EyeStyle = AvatarEyeStyle.SparkleRound, EyeHex = "#2563EB",
        BrowStyle = AvatarBrowStyle.ThickHero, MouthStyle = AvatarMouthStyle.ConfidentGrin,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.NarutoSageWhiskers, MarkHex = "#5A3B28",
        Headgear = AvatarHeadgearStyle.KonohaHeadband, HeadgearHex = "#1E293B", HeadgearTrimHex = "#CBD5E1",
        Outfit = AvatarOutfitStyle.NarutoShippudenJacket, OutfitHex = "#F97316", OutfitTrimHex = "#1E222B",
        BackProp = AvatarBackPropStyle.NineTailsChakra, BackPropHex = "#F97316",
        RingStyle = AvatarRingStyle.LightningJaggedRing, RingHex = "#F97316", OrbBgHex = "#FFF7ED",
        BundledThemePreset = "cloud_cream", BundledCustomAccentHex = "#F97316", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateUchihaSharingan() => new()
    {
        Name = "红瞳晓袍忍者",
        FaceShape = AvatarFaceShape.CoolAngular, SkinHex = "#F9EAE1",
        FrontHair = AvatarFrontHairStyle.SasukeLongFrames, BackHair = AvatarBackHairStyle.LowPonytail,
        HairHex = "#181C26", HairHighlightHex = "#475569",
        EyeStyle = AvatarEyeStyle.MangekyoPinwheel, EyeHex = "#DC2626",
        BrowStyle = AvatarBrowStyle.FlatCool, MouthStyle = AvatarMouthStyle.CoolFlat,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.ItachiTearLines, MarkHex = "#334155",
        Headgear = AvatarHeadgearStyle.AkatsukiSlashBand, HeadgearHex = "#1E293B", HeadgearTrimHex = "#94A3B8",
        Outfit = AvatarOutfitStyle.AkatsukiRedCloud, OutfitHex = "#111827", OutfitTrimHex = "#DC2626",
        BackProp = AvatarBackPropStyle.SusanooRibWings, BackPropHex = "#9333EA",
        RingStyle = AvatarRingStyle.GothicThornRing, RingHex = "#DC2626", OrbBgHex = "#18181B",
        BundledThemePreset = "midnight_berry", BundledCustomAccentHex = "#EF4444", BundledCornerStyle = UiCornerStyle.Crisp
    };

    public static AvatarRecipe CreateFrierenElf() => new()
    {
        Name = "银发精灵魔法师",
        FaceShape = AvatarFaceShape.SoftOval, SkinHex = "#FFF7F2",
        FrontHair = AvatarFrontHairStyle.FrierenSymmPart, BackHair = AvatarBackHairStyle.FrierenHighTwinTails,
        HairHex = "#E5EAF2", HairHighlightHex = "#FFFFFF",
        EyeStyle = AvatarEyeStyle.ElfEmeraldCalm, EyeHex = "#10B981",
        BrowStyle = AvatarBrowStyle.MinimalHairline, MouthStyle = AvatarMouthStyle.CoolFlat,
        BlushStyle = AvatarBlushStyle.SoftOval, BlushHex = "#FDA4AF", BlushAlpha = 35,
        Headgear = AvatarHeadgearStyle.ElfFlowerCrown, HeadgearHex = "#93C5FD", HeadgearTrimHex = "#FDE047",
        EarAccessory = AvatarEarAccessoryStyle.CrystalTeardrop, EarAccHex = "#EF4444",
        Outfit = AvatarOutfitStyle.FrierenMageCape, OutfitHex = "#F8FAFC", OutfitTrimHex = "#EAB308",
        BackProp = AvatarBackPropStyle.FrierenCrescentStaff, BackPropHex = "#60A5FA",
        RingStyle = AvatarRingStyle.RunicArcaneRing, RingHex = "#38BDF8", OrbBgHex = "#F0F9FF",
        BundledThemePreset = "cloud_cream", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateAnyaTelepath() => new()
    {
        Name = "读心粉发萌娃",
        FaceShape = AvatarFaceShape.BabyChubby, SkinHex = "#FFF3EC",
        FrontHair = AvatarFrontHairStyle.AnyaSoftMBangs, BackHair = AvatarBackHairStyle.BobCut,
        HairHex = "#F9A8B8", HairHighlightHex = "#FCE7F3",
        EyeStyle = AvatarEyeStyle.AnyaSparkleShock, EyeHex = "#10B981", EyeScale = 108,
        BrowStyle = AvatarBrowStyle.CuteDot, MouthStyle = AvatarMouthStyle.AnyaHehSmirk,
        BlushStyle = AvatarBlushStyle.AnimeSlash, BlushHex = "#FB7185", BlushAlpha = 60,
        Headgear = AvatarHeadgearStyle.AnyaGoldCones, HeadgearHex = "#1E293B", HeadgearTrimHex = "#FACC15",
        Outfit = AvatarOutfitStyle.JkBlazerPlaidBow, OutfitHex = "#181B24", OutfitTrimHex = "#DC2626",
        BackProp = AvatarBackPropStyle.AnyaFloatingPeanuts, BackPropHex = "#F59E0B",
        RingStyle = AvatarRingStyle.SweetBowRing, RingHex = "#F472B6", OrbBgHex = "#FFF1F2",
        BundledThemePreset = "sakura_mochi", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateMikuDiva() => new()
    {
        Name = "苍翠双马尾歌姬",
        FaceShape = AvatarFaceShape.SoftOval, SkinHex = "#FFF6F2",
        FrontHair = AvatarFrontHairStyle.MikuLongSideBlunt, BackHair = AvatarBackHairStyle.MikuUltraTwinTails,
        HairHex = "#2DD4BF", HairHighlightHex = "#99F6E4",
        EyeStyle = AvatarEyeStyle.VocaloidTeal, EyeHex = "#0D9488",
        BrowStyle = AvatarBrowStyle.GentleArc, MouthStyle = AvatarMouthStyle.HappyOpen,
        BlushStyle = AvatarBlushStyle.SoftOval, BlushHex = "#FDA4AF", BlushAlpha = 50,
        Headgear = AvatarHeadgearStyle.MikuSquareClips, HeadgearHex = "#1E293B", HeadgearTrimHex = "#EC4899",
        Outfit = AvatarOutfitStyle.ShirtAndTie, OutfitHex = "#CBD5E1", OutfitTrimHex = "#14B8A6",
        BackProp = AvatarBackPropStyle.VocaloidEqBars, BackPropHex = "#2DD4BF",
        RingStyle = AvatarRingStyle.NeonDualGradient, RingHex = "#14B8A6", OrbBgHex = "#F0FDFA",
        BundledThemePreset = "cloud_cream", BundledCustomAccentHex = "#14B8A6", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateZeroTwoDarling() => new()
    {
        Name = "红角樱粉少女",
        FaceShape = AvatarFaceShape.MelonSeed, SkinHex = "#FFF2EE",
        FrontHair = AvatarFrontHairStyle.ZeroTwoPartedLong, BackHair = AvatarBackHairStyle.ZeroTwoFlowStraight,
        HairHex = "#F9A8D4", HairHighlightHex = "#FCE7F3",
        EyeStyle = AvatarEyeStyle.ZeroTwoAllure, EyeHex = "#14B8A6",
        BrowStyle = AvatarBrowStyle.CockyRaise, MouthStyle = AvatarMouthStyle.Lollipop,
        BlushStyle = AvatarBlushStyle.EyeUnderlineRed, BlushHex = "#EF4444", BlushAlpha = 65,
        Headgear = AvatarHeadgearStyle.ZeroTwoRedHornsBand, HeadgearHex = "#DC2626", HeadgearTrimHex = "#FFFFFF",
        Outfit = AvatarOutfitStyle.ZeroTwoRedUniform, OutfitHex = "#DC2626", OutfitTrimHex = "#FFFFFF",
        BackProp = AvatarBackPropStyle.SakuraPetals, BackPropHex = "#F472B6",
        RingStyle = AvatarRingStyle.SakuraWreathRing, RingHex = "#EC4899", OrbBgHex = "#FDF2F8",
        BundledThemePreset = "sakura_mochi", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateLeviCaptain() => new()
    {
        Name = "自由之翼兵长",
        FaceShape = AvatarFaceShape.CoolAngular, SkinHex = "#F7ECE4",
        FrontHair = AvatarFrontHairStyle.LeviSideUndercut, BackHair = AvatarBackHairStyle.LeviTaperedNape,
        HairHex = "#1E222B", HairHighlightHex = "#475569",
        EyeStyle = AvatarEyeStyle.DeadFishBored, EyeHex = "#475569",
        BrowStyle = AvatarBrowStyle.SlimIceStraight, MouthStyle = AvatarMouthStyle.CoolFlat,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        Outfit = AvatarOutfitStyle.SurveyCorpsCloak, OutfitHex = "#166534", OutfitTrimHex = "#F8FAFC",
        BackProp = AvatarBackPropStyle.OdmTwinBlades, BackPropHex = "#94A3B8",
        RingStyle = AvatarRingStyle.MinimalHairlineRing, RingHex = "#15803D", OrbBgHex = "#F1F5F9",
        BundledThemePreset = "matcha_latte", BundledCornerStyle = UiCornerStyle.Crisp
    };

    public static AvatarRecipe CreateNezhaLotus() => new()
    {
        Name = "红莲魔童战神",
        FaceShape = AvatarFaceShape.CatCheek, SkinHex = "#FFEBD6",
        FrontHair = AvatarFrontHairStyle.MessyShonen, BackHair = AvatarBackHairStyle.NezhaBunsRibbon,
        HairHex = "#1F1F24", HairHighlightHex = "#4B5563",
        EyeStyle = AvatarEyeStyle.FierceWhite, EyeHex = "#EF4444",
        BrowStyle = AvatarBrowStyle.FlameBrow, MouthStyle = AvatarMouthStyle.CuteFang,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.NezhaLotusMark, MarkHex = "#DC2626",
        Headgear = AvatarHeadgearStyle.NezhaGoldRings, HeadgearHex = "#DC2626", HeadgearTrimHex = "#FACC15",
        Outfit = AvatarOutfitStyle.NezhaLotusArmor, OutfitHex = "#DC2626", OutfitTrimHex = "#FACC15",
        BackProp = AvatarBackPropStyle.NezhaSilkFireWheels, BackPropHex = "#EF4444",
        RingStyle = AvatarRingStyle.FlameBlazeRing, RingHex = "#EF4444", OrbBgHex = "#FEF2F2",
        BundledThemePreset = "cloud_cream", BundledCustomAccentHex = "#EF4444", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateXianxiaImmortal() => new()
    {
        Name = "青衫御剑仙尊",
        FaceShape = AvatarFaceShape.JadeGuofeng, SkinHex = "#FFF4EC",
        FrontHair = AvatarFrontHairStyle.WuxianDragonWhiskers, BackHair = AvatarBackHairStyle.GuofengHighTopknot,
        HairHex = "#1C212B", HairHighlightHex = "#64748B",
        EyeStyle = AvatarEyeStyle.PhoenixGuofeng, EyeHex = "#0EA5E9",
        BrowStyle = AvatarBrowStyle.FlyingSwordHero, MouthStyle = AvatarMouthStyle.MysteriousMona,
        BlushStyle = AvatarBlushStyle.InkWashTint, BlushHex = "#FB7185", BlushAlpha = 25,
        MarkStyle = AvatarMarkStyle.GoldSwordSigil, MarkHex = "#EAB308",
        Headgear = AvatarHeadgearStyle.GuofengJadeCrown, HeadgearHex = "#F8FAFC", HeadgearTrimHex = "#38BDF8",
        EarAccessory = AvatarEarAccessoryStyle.JadePingAnDisc, EarAccHex = "#10B981",
        Outfit = AvatarOutfitStyle.XianxiaWideSleeveJade, OutfitHex = "#0F766E", OutfitTrimHex = "#F8FAFC",
        BackProp = AvatarBackPropStyle.FlyingSwordArray, BackPropHex = "#38BDF8",
        RingStyle = AvatarRingStyle.BaguaGuofengRing, RingHex = "#0D9488", OrbBgHex = "#F0FDFA",
        BundledThemePreset = "matcha_latte", BundledCustomAccentHex = "#0D9488", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateShrineMiko() => new()
    {
        Name = "樱华和风巫女",
        FaceShape = AvatarFaceShape.SoftOval, SkinHex = "#FFF5F5",
        FrontHair = AvatarFrontHairStyle.HimeCut, BackHair = AvatarBackHairStyle.HimeLongStraight,
        HairHex = "#241E2C", HairHighlightHex = "#6B5B7B",
        EyeStyle = AvatarEyeStyle.SakuraPetalIris, EyeHex = "#E11D48",
        BrowStyle = AvatarBrowStyle.WillowGuofeng, MouthStyle = AvatarMouthStyle.SweetSmile,
        BlushStyle = AvatarBlushStyle.GuofengPeachRouge, BlushHex = "#FB7185", BlushAlpha = 55,
        MarkStyle = AvatarMarkStyle.PlumHuadian, MarkHex = "#E11D48",
        Headgear = AvatarHeadgearStyle.KitsuneSideMask, HeadgearHex = "#FFFFFF", HeadgearTrimHex = "#DC2626",
        EarAccessory = AvatarEarAccessoryStyle.ShrineBellDrops, EarAccHex = "#F59E0B",
        Outfit = AvatarOutfitStyle.ShrineMikoRedWhite, OutfitHex = "#FFFFFF", OutfitTrimHex = "#DC2626",
        BackProp = AvatarBackPropStyle.FlowerBreathingSwirl, BackPropHex = "#F43F5E",
        RingStyle = AvatarRingStyle.SakuraWreathRing, RingHex = "#E11D48", OrbBgHex = "#FFF1F2",
        BundledThemePreset = "sakura_mochi", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateGothicLolita() => new()
    {
        Name = "暗夜哥特人偶",
        FaceShape = AvatarFaceShape.DollPlush, SkinHex = "#FFF7FA",
        FrontHair = AvatarFrontHairStyle.BluntBangs, BackHair = AvatarBackHairStyle.TwinDrillCurls,
        HairHex = "#231B2E", HairHighlightHex = "#7C3AED",
        EyeStyle = AvatarEyeStyle.DollGlassGem, EyeHex = "#BE123C",
        BrowStyle = AvatarBrowStyle.NobleArch, MouthStyle = AvatarMouthStyle.VampireTwinFangs,
        BlushStyle = AvatarBlushStyle.GothicBlackTears, BlushHex = "#BE123C", BlushAlpha = 45,
        Headgear = AvatarHeadgearStyle.LolitaLaceKc, HeadgearHex = "#1E1B2E", HeadgearTrimHex = "#F43F5E",
        Eyewear = AvatarEyewearStyle.LaceGothicBlindfold, EyewearHex = "#18181B",
        Outfit = AvatarOutfitStyle.GothicLolitaLace, OutfitHex = "#18181B", OutfitTrimHex = "#BE123C",
        BackProp = AvatarBackPropStyle.RoseThornWreath, BackPropHex = "#E11D48",
        RingStyle = AvatarRingStyle.GothicThornRing, RingHex = "#9333EA", OrbBgHex = "#1E1B2E",
        BundledThemePreset = "midnight_berry", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateKaitoPhantom() => new()
    {
        Name = "白礼帽月光怪盗",
        FaceShape = AvatarFaceShape.SharpAnime, SkinHex = "#FFF2E6",
        FrontHair = AvatarFrontHairStyle.KaitoKidWindSweep, BackHair = AvatarBackHairStyle.FluffyShort,
        HairHex = "#2D2520", HairHighlightHex = "#6B5647",
        EyeStyle = AvatarEyeStyle.SharpSwordsman, EyeHex = "#2563EB",
        BrowStyle = AvatarBrowStyle.CockyRaise, MouthStyle = AvatarMouthStyle.BitePokerCard,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        Headgear = AvatarHeadgearStyle.KaitoWhiteTopHat, HeadgearHex = "#FFFFFF", HeadgearTrimHex = "#2563EB",
        Eyewear = AvatarEyewearStyle.Monocle, EyewearHex = "#E2E8F0",
        Outfit = AvatarOutfitStyle.CeoSuitSilkCravat, OutfitHex = "#F8FAFC", OutfitTrimHex = "#DC2626",
        BackProp = AvatarBackPropStyle.CrescentNightSky, BackPropHex = "#60A5FA",
        RingStyle = AvatarRingStyle.DiamondFacetRing, RingHex = "#3B82F6", OrbBgHex = "#EFF6FF",
        BundledThemePreset = "cloud_cream", BundledCornerStyle = UiCornerStyle.Crisp
    };

    public static AvatarRecipe CreateSukunaCurseKing() => new()
    {
        Name = "暗红诅咒之王",
        FaceShape = AvatarFaceShape.CoolAngular, SkinHex = "#F8DFD0",
        FrontHair = AvatarFrontHairStyle.SlickBack, BackHair = AvatarBackHairStyle.ShortCrop,
        HairHex = "#F48FB1", HairHighlightHex = "#FBCFE8",
        EyeStyle = AvatarEyeStyle.SukunaDoubleSlit, EyeHex = "#DC2626",
        BrowStyle = AvatarBrowStyle.AngryFurrow, MouthStyle = AvatarMouthStyle.SukunaSmirk,
        BlushStyle = AvatarBlushStyle.None, BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.SukunaFaceLines, MarkHex = "#1E1B24",
        Outfit = AvatarOutfitStyle.SamuraiKimono, OutfitHex = "#F5F2EB", OutfitTrimHex = "#1C1917",
        BackProp = AvatarBackPropStyle.SukunaCrimsonSlashes, BackPropHex = "#DC2626",
        RingStyle = AvatarRingStyle.InkBrushStrokeRing, RingHex = "#DC2626", OrbBgHex = "#1F1215",
        BundledThemePreset = "obsidian_aurora", BundledCustomAccentHex = "#DC2626", BundledCornerStyle = UiCornerStyle.Crisp
    };

    public static AvatarRecipe CreateCreamLopBunny() => new()
    {
        Name = "奶油垂耳软糖兔",
        FaceShape = AvatarFaceShape.FluffyDango, SkinHex = "#FFF8F2",
        FrontHair = AvatarFrontHairStyle.KoreanFrenchEight, BackHair = AvatarBackHairStyle.FrenchLazyWaves,
        HairHex = "#E6C7A8", HairHighlightHex = "#FFF5E8",
        EyeStyle = AvatarEyeStyle.PeachBlossomEye, EyeHex = "#9A6B52",
        BrowStyle = AvatarBrowStyle.SoftDroop, MouthStyle = AvatarMouthStyle.PinkBubblegum,
        BlushStyle = AvatarBlushStyle.PeachDewGlow, BlushHex = "#FDA4AF", BlushAlpha = 68,
        Headgear = AvatarHeadgearStyle.LopBunnyEars, HeadgearHex = "#FFF4E6", HeadgearTrimHex = "#FBCFE8",
        EarAccessory = AvatarEarAccessoryStyle.PearlDrops, EarAccHex = "#FDE68A",
        Outfit = AvatarOutfitStyle.OffShoulderSweater, OutfitHex = "#FDE68A", OutfitTrimHex = "#FFFFFF",
        BackProp = AvatarBackPropStyle.CuteBunnyTailBow, BackPropHex = "#F9A8D4",
        RingStyle = AvatarRingStyle.PearlBeadsRing, RingHex = "#F59E0B", OrbBgHex = "#FFFBEB",
        BundledThemePreset = "cloud_cream", BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateRetroY2kGirl() => new()
    {
        Name = "千禧辣妹 Y2K",
        FaceShape = AvatarFaceShape.AlmondSoft, SkinHex = "#FCE8DC",
        FrontHair = AvatarFrontHairStyle.HongKongRetroWave, BackHair = AvatarBackHairStyle.RetroHkBigWaves,
        HairHex = "#291E29", HairHighlightHex = "#EC4899",
        EyeStyle = AvatarEyeStyle.VaporwavePrism, EyeHex = "#A855F7",
        BrowStyle = AvatarBrowStyle.SlitLeftCool, MouthStyle = AvatarMouthStyle.LipPiercingCool,
        BlushStyle = AvatarBlushStyle.StageGlitter, BlushHex = "#EC4899", BlushAlpha = 55,
        Headgear = AvatarHeadgearStyle.StarHairClips, HeadgearHex = "#F472B6", HeadgearTrimHex = "#38BDF8",
        Eyewear = AvatarEyewearStyle.Y2kGradientShades, EyewearHex = "#EC4899",
        EarAccessory = AvatarEarAccessoryStyle.ChainEarCuff, EarAccHex = "#E2E8F0",
        Outfit = AvatarOutfitStyle.BikerLeatherJacket, OutfitHex = "#1E1B2E", OutfitTrimHex = "#EC4899",
        BackProp = AvatarBackPropStyle.NeonBoltFrame, BackPropHex = "#EC4899",
        RingStyle = AvatarRingStyle.NeonDualGradient, RingHex = "#EC4899", OrbBgHex = "#2E1065",
        BundledThemePreset = "midnight_berry", BundledCustomAccentHex = "#EC4899", BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateRandom()
    {
        var r = Random.Shared;
        string[] skins = ["#FFF4EA", "#FFEAD8", "#F7DCC4", "#ECC7A6", "#FFFFFF", "#FFF5F8"];
        string[] hairs = ["#2E8B57", "#1E293B", "#F472B6", "#8B5CF6", "#0EA5E9", "#F59E0B", "#E11D48", "#E2E8F0", "#C68642", "#0D9488", "#2DD4BF", "#FACC15"];
        string[] accents = ["#10B981", "#3B82F6", "#EC4899", "#8B5CF6", "#F97316", "#06B6D4", "#EF4444", "#EAB308", "#14B8A6"];
        var hair = hairs[r.Next(hairs.Length)];
        var acc = accents[r.Next(accents.Length)];
        return new AvatarRecipe
        {
            Name = "灵感随机角色",
            FaceShape = (AvatarFaceShape)r.Next(Enum.GetValues<AvatarFaceShape>().Length),
            SkinHex = skins[r.Next(skins.Length)],
            FrontHair = (AvatarFrontHairStyle)r.Next(1, Enum.GetValues<AvatarFrontHairStyle>().Length),
            BackHair = (AvatarBackHairStyle)r.Next(Enum.GetValues<AvatarBackHairStyle>().Length),
            HairHex = hair,
            HairHighlightHex = SwitcherPalette.ToHexColor(SwitcherPalette.BlendColor(ParseOr(hair, Color.SteelBlue), Color.White, 0.35)),
            EyeStyle = (AvatarEyeStyle)r.Next(Enum.GetValues<AvatarEyeStyle>().Length),
            EyeState = r.Next(5) == 0 ? (AvatarEyeState)r.Next(1, Enum.GetValues<AvatarEyeState>().Length) : AvatarEyeState.BothOpen,
            EyeHex = acc,
            BrowStyle = (AvatarBrowStyle)r.Next(Enum.GetValues<AvatarBrowStyle>().Length),
            MouthStyle = (AvatarMouthStyle)r.Next(Enum.GetValues<AvatarMouthStyle>().Length),
            BlushStyle = (AvatarBlushStyle)r.Next(Enum.GetValues<AvatarBlushStyle>().Length),
            BlushAlpha = r.Next(30, 80),
            MarkStyle = r.Next(3) == 0 ? (AvatarMarkStyle)r.Next(1, Enum.GetValues<AvatarMarkStyle>().Length) : AvatarMarkStyle.None,
            Headgear = r.Next(2) == 0 ? (AvatarHeadgearStyle)r.Next(1, Enum.GetValues<AvatarHeadgearStyle>().Length) : AvatarHeadgearStyle.None,
            HeadgearHex = acc,
            Eyewear = r.Next(4) == 0 ? (AvatarEyewearStyle)r.Next(1, Enum.GetValues<AvatarEyewearStyle>().Length) : AvatarEyewearStyle.None,
            EarAccessory = r.Next(3) == 0 ? (AvatarEarAccessoryStyle)r.Next(1, Enum.GetValues<AvatarEarAccessoryStyle>().Length) : AvatarEarAccessoryStyle.None,
            Outfit = (AvatarOutfitStyle)r.Next(Enum.GetValues<AvatarOutfitStyle>().Length),
            OutfitHex = acc,
            BackProp = r.Next(2) == 0 ? (AvatarBackPropStyle)r.Next(1, Enum.GetValues<AvatarBackPropStyle>().Length) : AvatarBackPropStyle.None,
            BackPropHex = acc,
            RingStyle = (AvatarRingStyle)r.Next(Enum.GetValues<AvatarRingStyle>().Length),
            RingHex = acc
        }.Clamp();
    }

    private static Color ParseOr(string hex, Color fallback) =>
        SwitcherPalette.TryParseHexColor(hex, out var c) ? c : fallback;
}
