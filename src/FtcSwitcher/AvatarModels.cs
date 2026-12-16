using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal enum AvatarFaceShape { RoundChibi = 0, SoftOval = 1, SharpAnime = 2, PlumpMochi = 3 }

internal enum AvatarEyeStyle
{
    SparkleRound = 0,
    SharpSwordsman = 1,
    HappyCrescent = 2,
    CoolHalfLid = 3,
    StarryBig = 4,
    TsundereCat = 5,
    CuteDot = 6,
    GentleCurve = 7,
    HeartPupil = 8,
    SleepyDroop = 9,
    SwirlDizzy = 10,
    SharinganRing = 11,
    FierceWhite = 12,
    CrossStar = 13
}

internal enum AvatarEyeState
{
    BothOpen = 0,
    LeftClosed = 1,   // 索隆独眼（左眼闭合）
    RightClosed = 2,  // 右眼闭合
    LeftWink = 3,
    RightWink = 4,
    BothClosed = 5
}

internal enum AvatarBrowStyle
{
    SharpSword = 0,   // 剑眉（上扬锐利）
    ThickHero = 1,    // 浓粗英气眉
    GentleArc = 2,    // 温柔弯眉
    SoftDroop = 3,    // 八字软萌眉
    CockyRaise = 4,   // 俏皮挑眉
    FlatCool = 5,     // 高冷平眉
    AngryFurrow = 6,  // 严肃皱眉
    CuteDot = 7,      // 豆豆短眉
    Lightning = 8,    // 闪电酷眉
    None = 9          // 无眉
}

internal enum AvatarMouthStyle
{
    ConfidentGrin = 0, // 自信露齿坏笑（索隆风）
    BiteSwordHilt = 1, // 三刀流咬刀柄（和道一文字）
    CatOmega = 2,      // 经典猫嘴 ω
    HappyOpen = 3,     // 灿烂大笑
    SweetSmile = 4,    // 甜甜微笑
    CoolFlat = 5,      // 高冷抿嘴
    CuteFang = 6,      // 小虎牙坏笑
    Pouty = 7,         // 傲娇嘟嘴
    TongueOut = 8,     // 吐舌调皮
    BiteBamboo = 9,    // 嘴叼竹筒
    Lollipop = 10,     // 叼棒棒糖
    SurprisedO = 11,   // 惊讶小圆嘴
    BearSnout = 12,    // 小熊萌吻
    SeriousFrown = 13  // 沉稳冷峻
}

internal enum AvatarBlushStyle
{
    None = 0,
    SoftOval = 1,
    AnimeSlash = 2,
    RosyFlush = 3,
    CuteHearts = 4,
    Freckles = 5
}

internal enum AvatarMarkStyle
{
    None = 0,
    LeftEyeVerticalScar = 1, // 索隆左眼竖疤
    RightEyeVerticalScar = 2,
    UnderEyeStitch = 3,      // 路飞眼下缝线疤
    CrossScar = 4,           // 脸颊十字疤
    CheekBandage = 5,        // 脸颊创可贴
    Whiskers = 6,            // 双颊猫须
    ForeheadSeal = 7,        // 额头菱形咒印
    TearMole = 8,            // 眼角泪痣
    StarSticker = 9,         // 星星贴纸
    HeartSticker = 10,       // 爱心贴纸
    LightningMark = 11,      // 额角闪电纹
    BattleScratch = 12,      // 战斗血痕
    CyberCircuit = 13        // 赛博电路纹
}

internal enum AvatarFrontHairStyle
{
    None = 0,
    SpikyShort = 1,     // 索隆短刺猬头
    MessyShonen = 2,    // 少年蓬松碎盖
    CenterPart = 3,     // 帅气中分
    SideSweep = 4,      // 斜分侧刘海
    BluntBangs = 5,     // 软萌齐刘海
    AhogeShort = 6,     // 呆毛短发
    SuperSpiky = 7,     // 冲天赛亚刺发
    EyeCoverLong = 8,   // 神秘遮眼长发
    FluffyCurly = 9,    // 蓬松卷毛
    WolfMullet = 10,    // 潮流狼尾碎发
    HimeCut = 11,       // 姬发公主切
    SlickBack = 12,     // 霸气大背头
    CurtainAir = 13,    // 空气八字刘海
    TwinTufts = 14,     // 双撮呆毛揪揪
    LightningStreak = 15 // 挑染锯齿刘海
}

internal enum AvatarBackHairStyle
{
    None = 0,
    ShortCrop = 1,      // 贴合短后发
    FluffyShort = 2,    // 蓬松短发廓形
    HighPonytail = 3,   // 飒爽高马尾
    TwinTails = 4,      // 萌系双马尾
    LongStraight = 5,   // 优雅长直发
    LongWavy = 6,       // 浪漫大波浪
    DoubleBuns = 7,     // 双丸子头
    LongWolf = 8,       // 潇洒长狼尾
    LowPonytail = 9,    // 温润低马尾
    BobCut = 10,        // 复古波波头
    PuffyAfro = 11      // 蓬松卷云发
}

internal enum AvatarHeadgearStyle
{
    None = 0,
    ForeheadBandana = 1, // 索隆额头头巾（含侧面飘带）
    StrawHat = 2,        // 经典草帽
    CatEars = 3,         // 麻薯猫耳
    BunnyEars = 4,       // 软糖兔耳
    BearEars = 5,        // 焦糖熊耳
    FoxEars = 6,         // 灵狐尖耳
    DemonHorns = 7,      // 恶魔小角
    DragonHorns = 8,     // 龙角
    AngelHalo = 9,       // 天使光环
    MiniCrown = 10,      // 精致小皇冠
    RibbonBow = 11,      // 蝴蝶结发卡
    Beret = 12,          // 画家贝雷帽
    HeadGoggles = 13,    // 头戴护目镜
    Headphones = 14,     // 潮流头戴耳机
    WizardHat = 15       // 魔法尖顶帽
}

internal enum AvatarEyewearStyle
{
    None = 0,
    FullBlindfold = 1,   // 五条悟式黑色眼罩
    LeftEyePatch = 2,    // 左眼海盗眼罩
    RightEyePatch = 3,   // 右眼海盗眼罩
    CoolShades = 4,      // 酷炫墨镜
    RoundGlasses = 5,    // 复古圆框眼镜
    SquareGlasses = 6,   // 斯文方框眼镜
    HalfRimGlasses = 7,  // 半框学霸镜
    Monocle = 8,         // 优雅单片镜
    CyberVisor = 9       // 赛博霓虹护目镜
}

internal enum AvatarEarAccessoryStyle
{
    None = 0,
    ZoroThreeGold = 1,   // 索隆左耳三连金耳坠
    DualGoldHoops = 2,   // 双耳小金环
    SilverStuds = 3,     // 酷炫银耳钉
    StarDrops = 4,       // 星星耳坠
    HanafudaCards = 5,   // 和风花札耳饰
    PearlDrops = 6,      // 优雅珍珠耳坠
    CrossDrop = 7        // 十字架单耳坠
}

internal enum AvatarOutfitStyle
{
    None = 0,
    SamuraiKimono = 1,   // 索隆墨绿武士和服交领 + 腰带
    SailorCollar = 2,    // 学院水手领
    HighCollarCoat = 3,  // 高冷立领风衣
    Hoodie = 4,          // 休闲连帽卫衣
    ShirtAndTie = 5,     // 衬衫领带
    CozyScarf = 6,       // 温暖围巾
    PirateVest = 7,      // 冒险家敞领马甲
    MechaCollar = 8,     // 赛博机甲护颈
    RoyalCape = 9        // 贵族披风领扣
}

internal enum AvatarBackPropStyle
{
    None = 0,
    ThreeKatanaHilts = 1, // 三刀流名刀柄（和道一文字/三代鬼彻/阎魔）
    SingleKatana = 2,     // 背负武士刀
    CrossedSwords = 3,    // 双剑交叉
    HakiLightning = 4,    // 霸王色闪电气场
    FlameAura = 5,        // 炽热火焰气场
    SakuraPetals = 6,     // 浪漫樱花飘瓣
    StarSparkles = 7,     // 闪耀星芒粒子
    AngelWings = 8,       // 天使小羽翼
    DemonWings = 9,       // 恶魔小蝠翼
    MagicCircle = 10,     // 魔法符文阵
    CyberRing = 11,       // 赛博全息光环
    MusicNotes = 12,      // 飘浮音符
    FluffyClouds = 13     // 软萌云朵环绕
}

internal enum AvatarRingStyle
{
    Standard = 0,
    DoubleTech = 1,
    NeonGlow = 2,
    CuteDashed = 3,
    RoyalBadge = 4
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
    [JsonPropertyName("bc")] public string BrowHex { get; set; } = ""; // Empty => follow HairHex
    [JsonPropertyName("blc")] public string BlushHex { get; set; } = "#FF86AC";
    [JsonPropertyName("mc")] public string MarkHex { get; set; } = "#A84A4A";
    [JsonPropertyName("hgc")] public string HeadgearHex { get; set; } = "#1E242E";
    [JsonPropertyName("hgt")] public string HeadgearTrimHex { get; set; } = "#EAB308";
    [JsonPropertyName("ewc")] public string EyewearHex { get; set; } = "#1E293B";
    [JsonPropertyName("eac")] public string EarAccHex { get; set; } = "#F5B82E";
    [JsonPropertyName("ofc")] public string OutfitHex { get; set; } = "#1D5E46";
    [JsonPropertyName("oft")] public string OutfitTrimHex { get; set; } = "#DC2626";
    [JsonPropertyName("bpc")] public string BackPropHex { get; set; } = "#10B981";
    [JsonPropertyName("bgc")] public string OrbBgHex { get; set; } = ""; // Empty => follow theme
    [JsonPropertyName("rgc")] public string RingHex { get; set; } = "";  // Empty => follow theme

    // Fine-tuning sliders (game-style micro customization)
    [JsonPropertyName("hs")] public int HeadScale { get; set; } = 100;       // 80..115 (%)
    [JsonPropertyName("eys")] public int EyeScale { get; set; } = 100;       // 70..140 (%)
    [JsonPropertyName("eyx")] public int EyeSpacing { get; set; } = 0;       // -12..+12
    [JsonPropertyName("eyy")] public int EyeOffsetY { get; set; } = 0;       // -12..+12
    [JsonPropertyName("bry")] public int BrowOffsetY { get; set; } = 0;      // -12..+12
    [JsonPropertyName("bra")] public int BrowAngle { get; set; } = 0;        // -25..+25 (deg)
    [JsonPropertyName("brt")] public int BrowThickness { get; set; } = 100;  // 70..160 (%)
    [JsonPropertyName("mos")] public int MouthScale { get; set; } = 100;     // 70..140 (%)
    [JsonPropertyName("moy")] public int MouthOffsetY { get; set; } = 0;     // -12..+12
    [JsonPropertyName("mks")] public int MarkScale { get; set; } = 100;      // 60..150 (%)
    [JsonPropertyName("mkx")] public int MarkOffsetX { get; set; } = 0;      // -15..+15
    [JsonPropertyName("mky")] public int MarkOffsetY { get; set; } = 0;      // -15..+15
    [JsonPropertyName("bla")] public int BlushAlpha { get; set; } = 55;      // 0..100 (%)
    [JsonPropertyName("hy")] public int HairOffsetY { get; set; } = 0;       // -10..+10
    [JsonPropertyName("hgy")] public int HeadgearOffsetY { get; set; } = 0;  // -12..+12
    [JsonPropertyName("ol")] public int OutlineScale { get; set; } = 100;    // 70..150 (%)
    [JsonPropertyName("bk")] public bool EnableBlink { get; set; } = true;
    [JsonPropertyName("ch")] public bool ShowQuotaChip { get; set; } = true;

    // Optional bundled UI theme metadata so look codes can share the whole vibe!
    [JsonPropertyName("tp")] public string? BundledThemePreset { get; set; }
    [JsonPropertyName("ta")] public string? BundledCustomAccentHex { get; set; }
    [JsonPropertyName("tc")] public UiCornerStyle? BundledCornerStyle { get; set; }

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
        return this;
    }

    private static T ClampEnum<T>(T value) where T : struct, Enum =>
        Enum.IsDefined(value) ? value : default;

    private static string NormHex(string? raw, string fallback) =>
        SwitcherPalette.TryParseHexColor(raw, out var c) ? SwitcherPalette.ToHexColor(c) : fallback;
}

/// <summary>
/// Encodes and decodes shareable compact Look Codes ("FTC1:...") with Deflate compression + CRC16 validation.
/// </summary>
internal static class AvatarCodeCodec
{
    public const string Prefix = "FTC1:";

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Encode(AvatarRecipe recipe)
    {
        var clean = recipe.Clone();
        var rawBytes = JsonSerializer.SerializeToUtf8Bytes(clean, CompactJson);
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(rawBytes, 0, rawBytes.Length);
        var comp = ms.ToArray();

        // Append 2-byte CRC-16 checksum for typo / truncation detection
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

        // Allow pasting from chat messages containing whitespace, quotes, or surrounding text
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

internal static class AvatarCatalog
{
    public static (T Value, string Label)[] Items<T>() where T : struct, Enum => Enum.GetValues<T>().Select(v => (v, LabelOf(v))).ToArray();

    public static string LabelOf<T>(T value) where T : struct, Enum => value switch
    {
        AvatarFaceShape.RoundChibi => "圆润 Q 版",
        AvatarFaceShape.SoftOval => "精致鹅蛋",
        AvatarFaceShape.SharpAnime => "锐利少年",
        AvatarFaceShape.PlumpMochi => "软糯麻薯",

        AvatarEyeStyle.SparkleRound => "水灵圆眼",
        AvatarEyeStyle.SharpSwordsman => "锐利剑士眼",
        AvatarEyeStyle.HappyCrescent => "弯弯笑眼",
        AvatarEyeStyle.CoolHalfLid => "高冷半眯",
        AvatarEyeStyle.StarryBig => "星光大眼",
        AvatarEyeStyle.TsundereCat => "傲娇猫眼",
        AvatarEyeStyle.CuteDot => "Q 萌豆豆眼",
        AvatarEyeStyle.GentleCurve => "温柔垂眼",
        AvatarEyeStyle.HeartPupil => "心动爱心眼",
        AvatarEyeStyle.SleepyDroop => "困困眯眼",
        AvatarEyeStyle.SwirlDizzy => "蚊香漩涡",
        AvatarEyeStyle.SharinganRing => "红瞳勾玉环",
        AvatarEyeStyle.FierceWhite => "霸气战意眼",
        AvatarEyeStyle.CrossStar => "十字星芒眼",

        AvatarEyeState.BothOpen => "双眼睁开",
        AvatarEyeState.LeftClosed => "左眼闭(独眼)",
        AvatarEyeState.RightClosed => "右眼闭(独眼)",
        AvatarEyeState.LeftWink => "左眼 Wink",
        AvatarEyeState.RightWink => "右眼 Wink",
        AvatarEyeState.BothClosed => "双眼闭合",

        AvatarBrowStyle.SharpSword => "锐利剑眉",
        AvatarBrowStyle.ThickHero => "浓粗英气",
        AvatarBrowStyle.GentleArc => "温柔弯眉",
        AvatarBrowStyle.SoftDroop => "八字软眉",
        AvatarBrowStyle.CockyRaise => "俏皮挑眉",
        AvatarBrowStyle.FlatCool => "高冷平眉",
        AvatarBrowStyle.AngryFurrow => "严肃皱眉",
        AvatarBrowStyle.CuteDot => "豆豆短眉",
        AvatarBrowStyle.Lightning => "闪电酷眉",
        AvatarBrowStyle.None => "无眉",

        AvatarMouthStyle.ConfidentGrin => "自信坏笑",
        AvatarMouthStyle.BiteSwordHilt => "嘴咬刀柄(三刀)",
        AvatarMouthStyle.CatOmega => "软萌猫嘴 ω",
        AvatarMouthStyle.HappyOpen => "灿烂大笑",
        AvatarMouthStyle.SweetSmile => "甜甜微笑",
        AvatarMouthStyle.CoolFlat => "高冷一字",
        AvatarMouthStyle.CuteFang => "小虎牙笑",
        AvatarMouthStyle.Pouty => "傲娇嘟嘴",
        AvatarMouthStyle.TongueOut => "吐舌调皮",
        AvatarMouthStyle.BiteBamboo => "嘴叼竹筒",
        AvatarMouthStyle.Lollipop => "叼棒棒糖",
        AvatarMouthStyle.SurprisedO => "惊讶小圆嘴",
        AvatarMouthStyle.BearSnout => "小熊萌吻",
        AvatarMouthStyle.SeriousFrown => "沉稳严肃",

        AvatarBlushStyle.None => "无腮红",
        AvatarBlushStyle.SoftOval => "软萌椭圆",
        AvatarBlushStyle.AnimeSlash => "动漫斜杠 ///",
        AvatarBlushStyle.RosyFlush => "微醺红晕",
        AvatarBlushStyle.CuteHearts => "爱心腮红",
        AvatarBlushStyle.Freckles => "元气小雀斑",

        AvatarMarkStyle.None => "无印记",
        AvatarMarkStyle.LeftEyeVerticalScar => "左眼竖疤(索隆)",
        AvatarMarkStyle.RightEyeVerticalScar => "右眼竖疤",
        AvatarMarkStyle.UnderEyeStitch => "眼下缝线疤",
        AvatarMarkStyle.CrossScar => "脸颊十字疤",
        AvatarMarkStyle.CheekBandage => "脸颊创可贴",
        AvatarMarkStyle.Whiskers => "双颊猫须",
        AvatarMarkStyle.ForeheadSeal => "额头咒印",
        AvatarMarkStyle.TearMole => "眼角泪痣",
        AvatarMarkStyle.StarSticker => "星星贴纸",
        AvatarMarkStyle.HeartSticker => "爱心贴纸",
        AvatarMarkStyle.LightningMark => "额角闪电纹",
        AvatarMarkStyle.BattleScratch => "战斗血痕",
        AvatarMarkStyle.CyberCircuit => "赛博电路纹",

        AvatarFrontHairStyle.None => "无前发(光球)",
        AvatarFrontHairStyle.SpikyShort => "短刺猬头(藻绿)",
        AvatarFrontHairStyle.MessyShonen => "少年碎盖",
        AvatarFrontHairStyle.CenterPart => "帅气中分",
        AvatarFrontHairStyle.SideSweep => "斜分刘海",
        AvatarFrontHairStyle.BluntBangs => "软萌齐刘海",
        AvatarFrontHairStyle.AhogeShort => "呆毛短发",
        AvatarFrontHairStyle.SuperSpiky => "冲天刺发",
        AvatarFrontHairStyle.EyeCoverLong => "遮眼神秘发",
        AvatarFrontHairStyle.FluffyCurly => "蓬松小卷",
        AvatarFrontHairStyle.WolfMullet => "狼尾碎发",
        AvatarFrontHairStyle.HimeCut => "姬发公主切",
        AvatarFrontHairStyle.SlickBack => "霸气大背头",
        AvatarFrontHairStyle.CurtainAir => "空气八字",
        AvatarFrontHairStyle.TwinTufts => "双撮小揪揪",
        AvatarFrontHairStyle.LightningStreak => "挑染锯齿发",

        AvatarBackHairStyle.None => "无后发",
        AvatarBackHairStyle.ShortCrop => "利落短后发",
        AvatarBackHairStyle.FluffyShort => "蓬松短廓形",
        AvatarBackHairStyle.HighPonytail => "飒爽高马尾",
        AvatarBackHairStyle.TwinTails => "萌系双马尾",
        AvatarBackHairStyle.LongStraight => "优雅长直发",
        AvatarBackHairStyle.LongWavy => "浪漫大波浪",
        AvatarBackHairStyle.DoubleBuns => "双丸子头",
        AvatarBackHairStyle.LongWolf => "潇洒长狼尾",
        AvatarBackHairStyle.LowPonytail => "温润低马尾",
        AvatarBackHairStyle.BobCut => "复古波波头",
        AvatarBackHairStyle.PuffyAfro => "蓬松卷云",

        AvatarHeadgearStyle.None => "无头饰",
        AvatarHeadgearStyle.ForeheadBandana => "额头头巾(带结)",
        AvatarHeadgearStyle.StrawHat => "经典草帽",
        AvatarHeadgearStyle.CatEars => "麻薯猫耳",
        AvatarHeadgearStyle.BunnyEars => "软糖兔耳",
        AvatarHeadgearStyle.BearEars => "焦糖熊耳",
        AvatarHeadgearStyle.FoxEars => "灵狐尖耳",
        AvatarHeadgearStyle.DemonHorns => "恶魔小角",
        AvatarHeadgearStyle.DragonHorns => "威风龙角",
        AvatarHeadgearStyle.AngelHalo => "天使光环",
        AvatarHeadgearStyle.MiniCrown => "精致皇冠",
        AvatarHeadgearStyle.RibbonBow => "蝴蝶结发卡",
        AvatarHeadgearStyle.Beret => "画家贝雷帽",
        AvatarHeadgearStyle.HeadGoggles => "头戴护目镜",
        AvatarHeadgearStyle.Headphones => "潮流耳机",
        AvatarHeadgearStyle.WizardHat => "魔法尖帽",

        AvatarEyewearStyle.None => "无眼饰",
        AvatarEyewearStyle.FullBlindfold => "全遮黑眼罩",
        AvatarEyewearStyle.LeftEyePatch => "左眼独眼罩",
        AvatarEyewearStyle.RightEyePatch => "右眼独眼罩",
        AvatarEyewearStyle.CoolShades => "酷炫墨镜",
        AvatarEyewearStyle.RoundGlasses => "复古圆眼镜",
        AvatarEyewearStyle.SquareGlasses => "斯文方眼镜",
        AvatarEyewearStyle.HalfRimGlasses => "半框学霸镜",
        AvatarEyewearStyle.Monocle => "优雅单片镜",
        AvatarEyewearStyle.CyberVisor => "赛博护目镜",

        AvatarEarAccessoryStyle.None => "无耳饰",
        AvatarEarAccessoryStyle.ZoroThreeGold => "左耳三连金耳坠",
        AvatarEarAccessoryStyle.DualGoldHoops => "双耳小金环",
        AvatarEarAccessoryStyle.SilverStuds => "简约银耳钉",
        AvatarEarAccessoryStyle.StarDrops => "星星耳坠",
        AvatarEarAccessoryStyle.HanafudaCards => "和风花札耳饰",
        AvatarEarAccessoryStyle.PearlDrops => "优雅珍珠耳坠",
        AvatarEarAccessoryStyle.CrossDrop => "十字架耳坠",

        AvatarOutfitStyle.None => "无服饰",
        AvatarOutfitStyle.SamuraiKimono => "武士和服交领",
        AvatarOutfitStyle.SailorCollar => "学院水手领",
        AvatarOutfitStyle.HighCollarCoat => "高冷立领风衣",
        AvatarOutfitStyle.Hoodie => "连帽卫衣",
        AvatarOutfitStyle.ShirtAndTie => "衬衫领带",
        AvatarOutfitStyle.CozyScarf => "温暖围巾",
        AvatarOutfitStyle.PirateVest => "冒险家敞马甲",
        AvatarOutfitStyle.MechaCollar => "赛博机甲护颈",
        AvatarOutfitStyle.RoyalCape => "贵族披风领扣",

        AvatarBackPropStyle.None => "无背饰",
        AvatarBackPropStyle.ThreeKatanaHilts => "三刀流名刀柄",
        AvatarBackPropStyle.SingleKatana => "背负武士刀",
        AvatarBackPropStyle.CrossedSwords => "双剑交叉",
        AvatarBackPropStyle.HakiLightning => "霸气闪电光环",
        AvatarBackPropStyle.FlameAura => "炽热火焰气场",
        AvatarBackPropStyle.SakuraPetals => "樱花飘瓣",
        AvatarBackPropStyle.StarSparkles => "闪耀星芒",
        AvatarBackPropStyle.AngelWings => "天使小羽翼",
        AvatarBackPropStyle.DemonWings => "恶魔小蝠翼",
        AvatarBackPropStyle.MagicCircle => "魔法符文阵",
        AvatarBackPropStyle.CyberRing => "赛博全息环",
        AvatarBackPropStyle.MusicNotes => "飘浮音符",
        AvatarBackPropStyle.FluffyClouds => "软萌云朵",

        AvatarRingStyle.Standard => "标准柔光环",
        AvatarRingStyle.DoubleTech => "双层科技环",
        AvatarRingStyle.NeonGlow => "霓虹炫光环",
        AvatarRingStyle.CuteDashed => "萌系虚线环",
        AvatarRingStyle.RoyalBadge => "星徽王冠环",
        _ => value.ToString()
    };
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
        CreateHoneyBear()
    ];

    public static AvatarRecipe CreateZoroSwordsman() => new()
    {
        Name = "三刀流剑士(索隆)",
        FaceShape = AvatarFaceShape.SharpAnime,
        SkinHex = "#F7DCC4",
        FrontHair = AvatarFrontHairStyle.SpikyShort,
        BackHair = AvatarBackHairStyle.ShortCrop,
        HairHex = "#2E8B57",
        HairHighlightHex = "#62C98A",
        EyeStyle = AvatarEyeStyle.SharpSwordsman,
        EyeState = AvatarEyeState.LeftClosed,
        EyeHex = "#1F2937",
        BrowStyle = AvatarBrowStyle.SharpSword,
        BrowHex = "#1E5E3A",
        BrowAngle = 10,
        BrowThickness = 120,
        MouthStyle = AvatarMouthStyle.ConfidentGrin,
        BlushStyle = AvatarBlushStyle.None,
        BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.LeftEyeVerticalScar,
        MarkHex = "#993B3B",
        Headgear = AvatarHeadgearStyle.ForeheadBandana,
        HeadgearHex = "#1B2028",
        HeadgearTrimHex = "#374151",
        Eyewear = AvatarEyewearStyle.None,
        EarAccessory = AvatarEarAccessoryStyle.ZoroThreeGold,
        EarAccHex = "#F5B82E",
        Outfit = AvatarOutfitStyle.SamuraiKimono,
        OutfitHex = "#184E3B",
        OutfitTrimHex = "#B91C1C",
        BackProp = AvatarBackPropStyle.ThreeKatanaHilts,
        BackPropHex = "#10B981",
        RingStyle = AvatarRingStyle.NeonGlow,
        RingHex = "#16A34A",
        OrbBgHex = "#E8F7EE",
        BundledThemePreset = "matcha_latte",
        BundledCustomAccentHex = "#16A34A",
        BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateMochiCat() => new()
    {
        Name = "奶油麻薯猫",
        FaceShape = AvatarFaceShape.PlumpMochi,
        SkinHex = "#FFFFFF",
        FrontHair = AvatarFrontHairStyle.None,
        BackHair = AvatarBackHairStyle.None,
        HairHex = "#A5D8FF",
        HairHighlightHex = "#E0F2FE",
        EyeStyle = AvatarEyeStyle.HappyCrescent,
        EyeState = AvatarEyeState.BothOpen,
        EyeHex = "#2E344A",
        BrowStyle = AvatarBrowStyle.None,
        MouthStyle = AvatarMouthStyle.CatOmega,
        BlushStyle = AvatarBlushStyle.SoftOval,
        BlushHex = "#FF88AE",
        BlushAlpha = 70,
        Headgear = AvatarHeadgearStyle.CatEars,
        HeadgearHex = "#DCEEFF",
        HeadgearTrimHex = "#FFA8C6",
        BackProp = AvatarBackPropStyle.StarSparkles,
        BackPropHex = "#38BDF8",
        RingStyle = AvatarRingStyle.Standard,
        BundledThemePreset = "cloud_cream",
        BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateSakuraBunny() => new()
    {
        Name = "樱花软糖兔",
        FaceShape = AvatarFaceShape.RoundChibi,
        SkinHex = "#FFF4F7",
        FrontHair = AvatarFrontHairStyle.BluntBangs,
        BackHair = AvatarBackHairStyle.TwinTails,
        HairHex = "#F48FB1",
        HairHighlightHex = "#FCE4EC",
        EyeStyle = AvatarEyeStyle.StarryBig,
        EyeHex = "#D81B60",
        BrowStyle = AvatarBrowStyle.GentleArc,
        MouthStyle = AvatarMouthStyle.SweetSmile,
        BlushStyle = AvatarBlushStyle.CuteHearts,
        BlushHex = "#FF7AA8",
        BlushAlpha = 75,
        Headgear = AvatarHeadgearStyle.BunnyEars,
        HeadgearHex = "#FFD6E5",
        HeadgearTrimHex = "#F472B6",
        Outfit = AvatarOutfitStyle.SailorCollar,
        OutfitHex = "#EC4899",
        OutfitTrimHex = "#FFFFFF",
        BackProp = AvatarBackPropStyle.SakuraPetals,
        BackPropHex = "#F472B6",
        RingStyle = AvatarRingStyle.CuteDashed,
        BundledThemePreset = "sakura_mochi",
        BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateGojoSorcerer() => new()
    {
        Name = "白发眼罩术师",
        FaceShape = AvatarFaceShape.SharpAnime,
        SkinHex = "#FFF0E4",
        FrontHair = AvatarFrontHairStyle.SuperSpiky,
        BackHair = AvatarBackHairStyle.FluffyShort,
        HairHex = "#E9EEF8",
        HairHighlightHex = "#FFFFFF",
        EyeStyle = AvatarEyeStyle.StarryBig,
        EyeHex = "#38BDF8",
        BrowStyle = AvatarBrowStyle.FlatCool,
        MouthStyle = AvatarMouthStyle.ConfidentGrin,
        BlushStyle = AvatarBlushStyle.None,
        BlushAlpha = 0,
        Eyewear = AvatarEyewearStyle.FullBlindfold,
        EyewearHex = "#141824",
        Outfit = AvatarOutfitStyle.HighCollarCoat,
        OutfitHex = "#1E2235",
        OutfitTrimHex = "#818CF8",
        BackProp = AvatarBackPropStyle.HakiLightning,
        BackPropHex = "#8B5CF6",
        RingStyle = AvatarRingStyle.DoubleTech,
        RingHex = "#8B5CF6",
        OrbBgHex = "#EEF2FF",
        BundledThemePreset = "taro_mist",
        BundledCornerStyle = UiCornerStyle.Refined
    };

    public static AvatarRecipe CreateStrawHatCaptain() => new()
    {
        Name = "草帽冒险家",
        FaceShape = AvatarFaceShape.RoundChibi,
        SkinHex = "#F9DEC5",
        FrontHair = AvatarFrontHairStyle.MessyShonen,
        BackHair = AvatarBackHairStyle.ShortCrop,
        HairHex = "#1E222B",
        HairHighlightHex = "#475569",
        EyeStyle = AvatarEyeStyle.SparkleRound,
        EyeHex = "#1E293B",
        BrowStyle = AvatarBrowStyle.ThickHero,
        MouthStyle = AvatarMouthStyle.HappyOpen,
        BlushStyle = AvatarBlushStyle.AnimeSlash,
        BlushAlpha = 35,
        MarkStyle = AvatarMarkStyle.UnderEyeStitch,
        MarkHex = "#5A3328",
        Headgear = AvatarHeadgearStyle.StrawHat,
        HeadgearHex = "#F3C653",
        HeadgearTrimHex = "#DC2626",
        Outfit = AvatarOutfitStyle.PirateVest,
        OutfitHex = "#DC2626",
        OutfitTrimHex = "#FACC15",
        BackProp = AvatarBackPropStyle.FlameAura,
        BackPropHex = "#F97316",
        RingStyle = AvatarRingStyle.Standard,
        RingHex = "#EF4444",
        BundledThemePreset = "cloud_cream",
        BundledCustomAccentHex = "#EF4444",
        BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateBambooGirl() => new()
    {
        Name = "竹筒鬼杀少女",
        FaceShape = AvatarFaceShape.SoftOval,
        SkinHex = "#FFF1E6",
        FrontHair = AvatarFrontHairStyle.CurtainAir,
        BackHair = AvatarBackHairStyle.LongWavy,
        HairHex = "#1F1A24",
        HairHighlightHex = "#EA7B3C",
        EyeStyle = AvatarEyeStyle.SparkleRound,
        EyeHex = "#F472B6",
        BrowStyle = AvatarBrowStyle.SoftDroop,
        MouthStyle = AvatarMouthStyle.BiteBamboo,
        BlushStyle = AvatarBlushStyle.SoftOval,
        BlushHex = "#FF9BB8",
        BlushAlpha = 60,
        Headgear = AvatarHeadgearStyle.RibbonBow,
        HeadgearHex = "#F472B6",
        HeadgearTrimHex = "#FDF2F8",
        Outfit = AvatarOutfitStyle.SamuraiKimono,
        OutfitHex = "#F472B6",
        OutfitTrimHex = "#B91C1C",
        BackProp = AvatarBackPropStyle.SakuraPetals,
        BackPropHex = "#FB7185",
        RingStyle = AvatarRingStyle.RoyalBadge,
        BundledThemePreset = "sakura_mochi",
        BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateCyberGeek() => new()
    {
        Name = "赛博霓虹极客",
        FaceShape = AvatarFaceShape.SharpAnime,
        SkinHex = "#FDEEE3",
        FrontHair = AvatarFrontHairStyle.LightningStreak,
        BackHair = AvatarBackHairStyle.LongWolf,
        HairHex = "#0EA5E9",
        HairHighlightHex = "#67E8F9",
        EyeStyle = AvatarEyeStyle.CrossStar,
        EyeHex = "#22D3EE",
        BrowStyle = AvatarBrowStyle.Lightning,
        MouthStyle = AvatarMouthStyle.CuteFang,
        BlushStyle = AvatarBlushStyle.None,
        BlushAlpha = 0,
        MarkStyle = AvatarMarkStyle.CyberCircuit,
        MarkHex = "#38BDF8",
        Headgear = AvatarHeadgearStyle.Headphones,
        HeadgearHex = "#1E293B",
        HeadgearTrimHex = "#22D3EE",
        Eyewear = AvatarEyewearStyle.CyberVisor,
        EyewearHex = "#06B6D4",
        Outfit = AvatarOutfitStyle.MechaCollar,
        OutfitHex = "#1E293B",
        OutfitTrimHex = "#38BDF8",
        BackProp = AvatarBackPropStyle.CyberRing,
        BackPropHex = "#38BDF8",
        RingStyle = AvatarRingStyle.DoubleTech,
        RingHex = "#06B6D4",
        OrbBgHex = "#0F172A",
        BundledThemePreset = "obsidian_aurora",
        BundledCornerStyle = UiCornerStyle.Crisp
    };

    public static AvatarRecipe CreateHoneyBear() => new()
    {
        Name = "焦糖蜂蜜熊",
        FaceShape = AvatarFaceShape.PlumpMochi,
        SkinHex = "#FFF3E0",
        FrontHair = AvatarFrontHairStyle.FluffyCurly,
        BackHair = AvatarBackHairStyle.FluffyShort,
        HairHex = "#C68642",
        HairHighlightHex = "#F3C78A",
        EyeStyle = AvatarEyeStyle.CuteDot,
        EyeHex = "#3E2723",
        BrowStyle = AvatarBrowStyle.CuteDot,
        MouthStyle = AvatarMouthStyle.BearSnout,
        BlushStyle = AvatarBlushStyle.SoftOval,
        BlushHex = "#FF9E80",
        BlushAlpha = 70,
        MarkStyle = AvatarMarkStyle.StarSticker,
        MarkHex = "#F59E0B",
        Headgear = AvatarHeadgearStyle.BearEars,
        HeadgearHex = "#D79B5B",
        HeadgearTrimHex = "#FFE0B2",
        Outfit = AvatarOutfitStyle.CozyScarf,
        OutfitHex = "#EA580C",
        OutfitTrimHex = "#FDE68A",
        BackProp = AvatarBackPropStyle.FluffyClouds,
        BackPropHex = "#F59E0B",
        RingStyle = AvatarRingStyle.CuteDashed,
        BundledThemePreset = "cloud_cream",
        BundledCustomAccentHex = "#F97316",
        BundledCornerStyle = UiCornerStyle.CuteRound
    };

    public static AvatarRecipe CreateRandom()
    {
        var r = Random.Shared;
        string[] skins = ["#FFF4EA", "#FFEAD8", "#F7DCC4", "#ECC7A6", "#FFFFFF"];
        string[] hairs = ["#2E8B57", "#1E293B", "#F472B6", "#8B5CF6", "#0EA5E9", "#F59E0B", "#E11D48", "#E2E8F0", "#C68642", "#0D9488"];
        string[] accents = ["#10B981", "#3B82F6", "#EC4899", "#8B5CF6", "#F97316", "#06B6D4", "#EF4444", "#EAB308"];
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
            EyeState = r.Next(5) == 0 ? (AvatarEyeState)r.Next(1, 5) : AvatarEyeState.BothOpen,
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
