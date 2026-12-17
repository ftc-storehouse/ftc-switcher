using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal enum AnimePortraitCategory
{
    All = 0,
    HotShonen = 1,
    CoolPopular = 2,
    SweetGirl = 3,
    Guoman = 4,
    ClassicLegend = 5
}

internal readonly record struct AnimePortraitEntry(
    string Id,
    string Name,
    string Series,
    AnimePortraitCategory Category,
    string Keywords,
    string RingHex,
    AvatarRingStyle RingStyle,
    string ThemePreset);

internal sealed record OnlineAnimeCharacter(
    string Key,
    string Name,
    string Series,
    string ImageUrl,
    string SourceTag);

/// <summary>
/// Embedded official anime portrait library ("动漫真人"), memory-bounded LRU bitmap cache,
/// local image importer, and dual-engine online anime character search (Bangumi + AniList).
/// </summary>
internal static class AnimePortraitLibrary
{
    public const string BuiltinPrefix = "builtin:";
    public const string WebPrefix = "web:";
    public const string LocalPrefix = "local:";

    private const string ResourcePrefix = "FtcSwitcher.Assets.AnimePortraits.";
    private const int MaxFullCacheEntries = 3;
    private const int MaxThumbCacheEntries = 64;
    private const int PortraitPixelSize = 256;
    private const int ThumbPixelSize = 128;

    private static volatile string? _activeBackgroundPortraitId;

    public static void SetActiveBackgroundPortrait(string? portraitId)
    {
        _activeBackgroundPortraitId = string.IsNullOrWhiteSpace(portraitId) ? null : portraitId.Trim();
    }

    public static readonly (AnimePortraitCategory Category, string Label)[] Categories =
    [
        (AnimePortraitCategory.All, "全部"),
        (AnimePortraitCategory.HotShonen, "热血少年"),
        (AnimePortraitCategory.CoolPopular, "人气高冷"),
        (AnimePortraitCategory.SweetGirl, "少女萌系"),
        (AnimePortraitCategory.Guoman, "国漫顶流"),
        (AnimePortraitCategory.ClassicLegend, "经典回忆")
    ];

    public static readonly IReadOnlyList<AnimePortraitEntry> BuiltinEntries =
    [
        // Top tier popular anime characters (56 official anime portraits)
        new("gojo", "五条悟", "咒术回战", AnimePortraitCategory.CoolPopular, "五条悟 gojo satoru 咒术回战 白发 眼罩 六眼", "#38BDF8", AvatarRingStyle.NeonGlow, "sky_porcelain"),
        new("sukuna", "两面宿傩", "咒术回战", AnimePortraitCategory.CoolPopular, "两面宿傩 sukuna 咒术回战 诅咒之王 粉发 面纹", "#DC2626", AvatarRingStyle.InkBrushStrokeRing, "obsidian_aurora"),
        new("tanjiro", "灶门炭治郎", "鬼灭之刃", AnimePortraitCategory.HotShonen, "炭治郎 tanjiro 鬼灭之刃 市松 羽织 水之呼吸 日轮", "#10B981", AvatarRingStyle.FlameBlazeRing, "matcha_latte"),
        new("nezuko", "灶门祢豆子", "鬼灭之刃", AnimePortraitCategory.SweetGirl, "祢豆子 nezuko 鬼灭之刃 竹筒 和服 少女", "#EC4899", AvatarRingStyle.SakuraWreathRing, "sakura_mochi"),
        new("luffy", "蒙奇·D·路飞", "海贼王", AnimePortraitCategory.HotShonen, "路飞 luffy 草帽 海贼王 one piece 航海王", "#EF4444", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("zoro", "罗罗诺亚·索隆", "海贼王", AnimePortraitCategory.HotShonen, "索隆 zoro 三刀流 海贼王 one piece 绿发 剑士", "#10B981", AvatarRingStyle.LightningJaggedRing, "matcha_latte"),
        new("naruto", "漩涡鸣人", "火影忍者", AnimePortraitCategory.HotShonen, "鸣人 naruto 火影忍者 九尾 木叶 护额 忍者", "#F97316", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("itachi", "宇智波鼬", "火影忍者", AnimePortraitCategory.CoolPopular, "宇智波鼬 itachi 晓组织 火影 写轮眼 万花筒", "#DC2626", AvatarRingStyle.GothicThornRing, "obsidian_aurora"),
        new("frieren", "芙莉莲", "葬送的芙莉莲", AnimePortraitCategory.SweetGirl, "芙莉莲 frieren 葬送的芙莉莲 精灵 魔法师 银发", "#8B5CF6", AvatarRingStyle.RunicArcaneRing, "lavender_mist"),
        new("anya", "阿尼亚", "间谍过家家", AnimePortraitCategory.SweetGirl, "阿尼亚 anya 间谍过家家 spy family 粉发 读心 萌娃", "#F472B6", AvatarRingStyle.SweetBowRing, "sakura_mochi"),
        new("zerotwo", "02", "国家队", AnimePortraitCategory.SweetGirl, "02 zerotwo zero two 国家队 darling 红角 粉发", "#EC4899", AvatarRingStyle.SakuraWreathRing, "sakura_mochi"),
        new("levi", "利威尔兵长", "进击的巨人", AnimePortraitCategory.CoolPopular, "利威尔 levi 兵长 进击的巨人 调查兵团 自由之翼", "#15803D", AvatarRingStyle.MinimalHairlineRing, "matcha_latte"),
        new("miku", "初音未来", "VOCALOID", AnimePortraitCategory.SweetGirl, "初音未来 miku hatsune 歌姬 双马尾 葱绿", "#14B8A6", AvatarRingStyle.CyberPixelDashRing, "sky_porcelain"),
        new("nezha", "哪吒", "哪吒之魔童降世", AnimePortraitCategory.Guoman, "哪吒 nezha 魔童降世 国漫 莲花 乾坤圈 混天绫", "#EF4444", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("nezha2", "哪吒·魔童闹海", "哪吒之魔童闹海", AnimePortraitCategory.Guoman, "哪吒 nezha2 魔童闹海 2025 国漫 火焰 战神", "#DC2626", AvatarRingStyle.FlameBlazeRing, "obsidian_aurora"),
        new("aobing", "敖丙", "哪吒之魔童降世", AnimePortraitCategory.Guoman, "敖丙 aobing 魔童 龙族 灵珠 国漫 冰蓝", "#38BDF8", AvatarRingStyle.IcePrismRing, "sky_porcelain"),
        new("conan", "江户川柯南", "名侦探柯南", AnimePortraitCategory.ClassicLegend, "柯南 conan 工藤新一 名侦探柯南 侦探 眼镜", "#2563EB", AvatarRingStyle.DoubleTech, "sky_porcelain"),
        new("kaitokid", "怪盗基德", "名侦探柯南", AnimePortraitCategory.ClassicLegend, "怪盗基德 kaito kid 黑羽快斗 礼帽 柯南 魔术快斗", "#3B82F6", AvatarRingStyle.DiamondFacetRing, "cloud_cream"),
        new("haibara", "灰原哀", "名侦探柯南", AnimePortraitCategory.ClassicLegend, "灰原哀 haibara 宫野志保 名侦探柯南 哀酱", "#6366F1", AvatarRingStyle.MinimalHairlineRing, "lavender_mist"),
        new("kakashi", "旗木卡卡西", "火影忍者", AnimePortraitCategory.CoolPopular, "卡卡西 kakashi 火影忍者 木叶 写轮眼 白发 蒙面", "#64748B", AvatarRingStyle.LightningJaggedRing, "obsidian_aurora"),
        new("sasuke", "宇智波佐助", "火影忍者", AnimePortraitCategory.CoolPopular, "佐助 sasuke 宇智波 火影忍者 写轮眼 轮回眼 雷遁", "#6366F1", AvatarRingStyle.LightningJaggedRing, "obsidian_aurora"),
        new("geto", "夏油杰", "咒术回战", AnimePortraitCategory.CoolPopular, "夏油杰 geto suguru 咒术回战 袈裟 咒灵操术", "#8B5CF6", AvatarRingStyle.InkBrushStrokeRing, "lavender_mist"),
        new("yuji", "虎杖悠仁", "咒术回战", AnimePortraitCategory.HotShonen, "虎杖悠仁 yuji itadori 咒术回战 粉发 黑闪", "#EF4444", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("zenitsu", "我妻善逸", "鬼灭之刃", AnimePortraitCategory.HotShonen, "善逸 zenitsu 鬼灭之刃 雷之呼吸 金发 霹雳一闪", "#EAB308", AvatarRingStyle.LightningJaggedRing, "cloud_cream"),
        new("rengoku", "炼狱杏寿郎", "鬼灭之刃", AnimePortraitCategory.HotShonen, "炼狱杏寿郎 rengoku 炎柱 大哥 鬼灭之刃 炎之呼吸", "#F97316", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("nami", "娜美", "海贼王", AnimePortraitCategory.SweetGirl, "娜美 nami 海贼王 one piece 航海士 橘发", "#F97316", AvatarRingStyle.GoldLaurelRing, "cloud_cream"),
        new("chopper", "托尼托尼·乔巴", "海贼王", AnimePortraitCategory.SweetGirl, "乔巴 chopper 海贼王 one piece 驯鹿 船医 萌宠", "#F472B6", AvatarRingStyle.CandyStripeRing, "sakura_mochi"),
        new("fern", "菲伦", "葬送的芙莉莲", AnimePortraitCategory.SweetGirl, "菲伦 fern 葬送的芙莉莲 紫发 魔法师", "#8B5CF6", AvatarRingStyle.RunicArcaneRing, "lavender_mist"),
        new("yor", "约尔", "间谍过家家", AnimePortraitCategory.SweetGirl, "约尔 yor 荆棘公主 间谍过家家 太太 黑发红眼", "#E11D48", AvatarRingStyle.GothicThornRing, "sakura_mochi"),
        new("eren", "艾伦·耶格尔", "进击的巨人", AnimePortraitCategory.HotShonen, "艾伦 eren 进击的巨人 调查兵团 自由", "#15803D", AvatarRingStyle.DoubleTech, "matcha_latte"),
        new("mikasa", "三笠·阿克曼", "进击的巨人", AnimePortraitCategory.CoolPopular, "三笠 mikasa 进击的巨人 红围巾 调查兵团", "#DC2626", AvatarRingStyle.MinimalHairlineRing, "obsidian_aurora"),
        new("denji", "电次", "电锯人", AnimePortraitCategory.HotShonen, "电次 denji 电锯人 chainsaw man 波奇塔 金发", "#F59E0B", AvatarRingStyle.LightningJaggedRing, "cloud_cream"),
        new("makima", "玛奇玛", "电锯人", AnimePortraitCategory.CoolPopular, "玛奇玛 makima 电锯人 支配恶魔 红发 圈圈眼", "#DC2626", AvatarRingStyle.GothicThornRing, "obsidian_aurora"),
        new("rem", "蕾姆", "Re:从零开始", AnimePortraitCategory.SweetGirl, "蕾姆 rem re0 从零开始的异世界生活 蓝发 女仆", "#38BDF8", AvatarRingStyle.PearlBeadsRing, "sky_porcelain"),
        new("emilia", "爱蜜莉雅", "Re:从零开始", AnimePortraitCategory.SweetGirl, "爱蜜莉雅 emilia emt re0 银发 半精灵 紫瞳", "#A855F7", AvatarRingStyle.IcePrismRing, "lavender_mist"),
        new("asuna", "亚丝娜", "刀剑神域", AnimePortraitCategory.SweetGirl, "亚丝娜 asuna 结城明日奈 刀剑神域 sao 闪光", "#F97316", AvatarRingStyle.GoldLaurelRing, "cloud_cream"),
        new("ichigo", "黑崎一护", "死神 BLEACH", AnimePortraitCategory.HotShonen, "黑崎一护 ichigo 死神 bleach 斩月 橘发 代理死神", "#F97316", AvatarRingStyle.InkBrushStrokeRing, "obsidian_aurora"),
        new("aihoshino", "星野爱", "我推的孩子", AnimePortraitCategory.SweetGirl, "星野爱 ai hoshino 我推的孩子 偶像 星星眼 紫发", "#EC4899", AvatarRingStyle.NeonDualGradient, "midnight_berry"),
        new("bocchi", "后藤一里", "孤独摇滚", AnimePortraitCategory.SweetGirl, "波奇酱 后藤一里 bocchi 孤独摇滚 粉发 吉他", "#F472B6", AvatarRingStyle.CandyStripeRing, "sakura_mochi"),
        new("chisato", "锦木千束", "莉可丽丝", AnimePortraitCategory.SweetGirl, "千束 chisato 莉可丽丝 lycoris recoil 红蝴蝶结", "#EF4444", AvatarRingStyle.SweetBowRing, "sakura_mochi"),
        new("mai", "樱岛麻衣", "青春猪头少年", AnimePortraitCategory.SweetGirl, "樱岛麻衣 mai sakurajima 兔女郎学姐 黑长直", "#6366F1", AvatarRingStyle.PearlBeadsRing, "lavender_mist"),
        new("misaka", "御坂美琴", "某科学的超电磁炮", AnimePortraitCategory.SweetGirl, "御坂美琴 misaka 炮姐 超电磁炮 常盘台 雷击", "#0EA5E9", AvatarRingStyle.LightningJaggedRing, "sky_porcelain"),
        new("sesshomaru", "杀生丸", "犬夜叉", AnimePortraitCategory.ClassicLegend, "杀生丸 sesshomaru 犬夜叉 银发 妖纹 月牙 贵公子", "#38BDF8", AvatarRingStyle.PorcelainCloudRing, "sky_porcelain"),
        new("inuyasha", "犬夜叉", "犬夜叉", AnimePortraitCategory.ClassicLegend, "犬夜叉 inuyasha 半妖 银发 狗耳 铁碎牙 红火鼠裘", "#DC2626", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("goku", "孙悟空", "龙珠", AnimePortraitCategory.ClassicLegend, "孙悟空 goku 卡卡罗特 龙珠 dragon ball 赛亚人", "#F97316", AvatarRingStyle.FlameBlazeRing, "cloud_cream"),
        new("gintoki", "坂田银时", "银魂", AnimePortraitCategory.ClassicLegend, "坂田银时 gintoki 银桑 银魂 天然卷 白夜叉", "#0EA5E9", AvatarRingStyle.InkBrushStrokeRing, "sky_porcelain"),
        new("lelouch", "鲁路修", "反叛的鲁路修", AnimePortraitCategory.ClassicLegend, "鲁路修 lelouch code geass 零 zero 魔王", "#9333EA", AvatarRingStyle.NeonDualGradient, "midnight_berry"),
        new("killua", "奇犽", "全职猎人", AnimePortraitCategory.HotShonen, "奇犽 killua 全职猎人 hunter 白发 雷电 揍敌客", "#38BDF8", AvatarRingStyle.LightningJaggedRing, "sky_porcelain"),
        new("asuka", "明日香", "新世纪福音战士", AnimePortraitCategory.ClassicLegend, "明日香 asuka eva 新世纪福音战士 二号机 红发", "#EF4444", AvatarRingStyle.DoubleTech, "cloud_cream"),
        new("rei", "绫波丽", "新世纪福音战士", AnimePortraitCategory.ClassicLegend, "绫波丽 rei ayanami eva 新世纪福音战士 零号机 蓝发", "#38BDF8", AvatarRingStyle.IcePrismRing, "sky_porcelain"),
        new("wuxian", "魏无羡", "魔道祖师", AnimePortraitCategory.Guoman, "魏无羡 wuxian 夷陵老祖 魔道祖师 国漫 古风 红发带", "#DC2626", AvatarRingStyle.BaguaGuofengRing, "obsidian_aurora"),
        new("wangji", "蓝忘机", "魔道祖师", AnimePortraitCategory.Guoman, "蓝忘机 wangji 含光君 魔道祖师 国漫 抹额 古风", "#38BDF8", AvatarRingStyle.PorcelainCloudRing, "sky_porcelain"),
        new("wu567", "伍六七", "刺客伍六七", AnimePortraitCategory.Guoman, "伍六七 wu567 柒 刺客伍六七 国漫 剪刀 阿七", "#6366F1", AvatarRingStyle.InkBrushStrokeRing, "cloud_cream"),
        new("fengbaobao", "冯宝宝", "一人之下", AnimePortraitCategory.Guoman, "冯宝宝 宝儿姐 fengbaobao 一人之下 国漫 机智一匹", "#14B8A6", AvatarRingStyle.MinimalHairlineRing, "matcha_latte"),
        new("wangye", "王也", "一人之下", AnimePortraitCategory.Guoman, "王也 道长 wangye 一人之下 武当 风后奇门 国漫", "#0D9488", AvatarRingStyle.BaguaGuofengRing, "matcha_latte"),
        new("tushanhonghong", "涂山红红", "狐妖小红娘", AnimePortraitCategory.Guoman, "涂山红红 狐妖小红娘 国漫 狐耳 妖皇 红线仙", "#F97316", AvatarRingStyle.GoldLaurelRing, "cloud_cream")
    ];

    private static readonly Dictionary<string, AnimePortraitEntry> EntryById =
        BuiltinEntries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);

    // Common CN -> EN/Romaji lookup map to boost AniList recall alongside native Chinese Bangumi search
    private static readonly Dictionary<string, string> CnToEnSearchHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["五条悟"] = "Satoru Gojou", ["宿傩"] = "Sukuna", ["两面宿傩"] = "Sukuna", ["夏油杰"] = "Suguru Getou",
        ["虎杖悠仁"] = "Yuuji Itadori", ["伏黑惠"] = "Megumi Fushiguro", ["炭治郎"] = "Tanjirou Kamado",
        ["祢豆子"] = "Nezuko Kamado", ["善逸"] = "Zenitsu Agatsuma", ["伊之助"] = "Inosuke Hashibira",
        ["蝴蝶忍"] = "Shinobu Kochou", ["富冈义勇"] = "Giyuu Tomioka", ["炼狱杏寿郎"] = "Kyoujurou Rengoku",
        ["路飞"] = "Monkey D. Luffy", ["索隆"] = "Roronoa Zoro", ["娜美"] = "Nami", ["山治"] = "Sanji",
        ["乔巴"] = "Chopper", ["艾斯"] = "Portgas D. Ace", ["罗"] = "Trafalgar Law", ["鸣人"] = "Naruto Uzumaki",
        ["佐助"] = "Sasuke Uchiha", ["宇智波鼬"] = "Itachi Uchiha", ["卡卡西"] = "Kakashi Hatake",
        ["雏田"] = "Hinata Hyuuga", ["小樱"] = "Sakura Haruno", ["芙莉莲"] = "Frieren", ["菲伦"] = "Fern",
        ["辛美尔"] = "Himmel", ["阿尼亚"] = "Anya Forger", ["约尔"] = "Yor Forger", ["劳埃德"] = "Loid Forger",
        ["利威尔"] = "Levi", ["兵长"] = "Levi", ["艾伦"] = "Eren Yeager", ["三笠"] = "Mikasa Ackerman",
        ["02"] = "Zero Two", ["柯南"] = "Conan Edogawa", ["怪盗基德"] = "Kaito Kuroba", ["灰原哀"] = "Ai Haibara",
        ["毛利兰"] = "Ran Mouri", ["赤井秀一"] = "Shuuichi Akai", ["安室透"] = "Tooru Amuro",
        ["电次"] = "Denji", ["玛奇玛"] = "Makima", ["帕瓦"] = "Power", ["早川秋"] = "Aki Hayakawa", ["蕾塞"] = "Reze",
        ["蕾姆"] = "Rem", ["雷姆"] = "Rem", ["爱蜜莉雅"] = "Emilia", ["亚丝娜"] = "Asuna Yuuki", ["桐人"] = "Kirito",
        ["黑崎一护"] = "Ichigo Kurosaki", ["朽木露琪亚"] = "Rukia Kuchiki", ["蓝染"] = "Sousuke Aizen",
        ["初音未来"] = "Hatsune Miku", ["初音"] = "Hatsune Miku", ["星野爱"] = "Ai Hoshino",
        ["波奇酱"] = "Hitori Gotou", ["后藤一里"] = "Hitori Gotou", ["千束"] = "Chisato Nishikigi",
        ["泷奈"] = "Takina Inoue", ["樱岛麻衣"] = "Mai Sakurajima", ["炮姐"] = "Mikoto Misaka",
        ["御坂美琴"] = "Mikoto Misaka", ["杀生丸"] = "Sesshoumaru", ["犬夜叉"] = "Inuyasha",
        ["孙悟空"] = "Son Gokuu", ["贝吉塔"] = "Vegeta", ["坂田银时"] = "Gintoki Sakata",
        ["鲁路修"] = "Lelouch Lamperouge", ["奇犽"] = "Killua Zoldyck", ["酷拉皮卡"] = "Kurapika",
        ["明日香"] = "Asuka Langley Souryuu", ["绫波丽"] = "Rei Ayanami", ["时崎狂三"] = "Kurumi Tokisaki",
        ["樱木花道"] = "Hanamichi Sakuragi", ["流川枫"] = "Kaede Rukawa", ["宫园薰"] = "Kaori Miyazono",
        ["加藤惠"] = "Megumi Katou", ["夜神月"] = "Light Yagami", ["杀老师"] = "Korosensei",
        ["齐木楠雄"] = "Kusuo Saiki", ["绿谷出久"] = "Izuku Midoriya", ["爆豪胜己"] = "Katsuki Bakugou",
        ["哪吒"] = "Nezha", ["敖丙"] = "Ao Bing", ["魏无羡"] = "Wei Wuxian", ["蓝忘机"] = "Lan Wangji",
        ["伍六七"] = "Wu Liuqi", ["哆啦A梦"] = "Doraemon", ["皮卡丘"] = "Pikachu", ["蜡笔小新"] = "Shinnosuke Nohara",
        ["小智"] = "Satoshi", ["Saber"] = "Artoria Pendragon", ["阿尔托莉雅"] = "Artoria Pendragon",
        ["远坂凛"] = "Rin Tohsaka", ["伊蕾娜"] = "Elaina", ["喜多川海梦"] = "Marin Kitagawa", ["辉夜"] = "Kaguya Shinomiya"
    };

    private static readonly object CacheLock = new();
    private static readonly LinkedList<string> FullCacheOrder = new();
    private static readonly Dictionary<string, (Bitmap Bmp, LinkedListNode<string> Node)> FullCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> ThumbCacheOrder = new();
    private static readonly Dictionary<string, (Bitmap Bmp, LinkedListNode<string> Node)> ThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> InFlightDownloads = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(14) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FTC-Switcher/3.2 (https://github.com/ftc-storehouse/ftc-switcher)");
        return client;
    }

    public static bool TryGetBuiltinEntry(string? portraitId, out AnimePortraitEntry entry)
    {
        entry = default;
        if (string.IsNullOrWhiteSpace(portraitId)) return false;
        var id = portraitId.StartsWith(BuiltinPrefix, StringComparison.OrdinalIgnoreCase)
            ? portraitId[BuiltinPrefix.Length..]
            : portraitId;
        return EntryById.TryGetValue(id, out entry);
    }

    public static IReadOnlyList<AnimePortraitEntry> FilterBuiltins(AnimePortraitCategory category, string? query)
    {
        var q = (query ?? string.Empty).Trim();
        var list = new List<AnimePortraitEntry>(BuiltinEntries.Count);
        foreach (var e in BuiltinEntries)
        {
            if (category != AnimePortraitCategory.All && e.Category != category) continue;
            if (!string.IsNullOrEmpty(q)
                && !e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Series.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(e);
        }
        return list;
    }

    public static AvatarRecipe CreateRecipeFromBuiltin(AnimePortraitEntry entry, AvatarRecipe? baseRecipe = null)
    {
        var r = baseRecipe?.Clone() ?? new AvatarRecipe();
        r.Name = entry.Name;
        r.PortraitId = BuiltinPrefix + entry.Id;
        r.PortraitUrl = null;
        r.PortraitSeries = entry.Series;
        r.PortraitZoom = 100;
        r.PortraitOffsetX = 0;
        r.PortraitOffsetY = 0;
        r.Portrait3DStyle = baseRecipe?.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D;
        r.Portrait3DDepth = baseRecipe?.Portrait3DDepth ?? 90;
        r.RingHex = entry.RingHex;
        r.RingStyle = entry.RingStyle;
        r.ShowQuotaChip = true;
        r.BundledThemePreset = entry.ThemePreset;
        return r.Clamp();
    }

    public static AvatarRecipe CreateRecipeFromOnline(OnlineAnimeCharacter ch, string cachedLocalPortraitId, AvatarRecipe? baseRecipe = null)
    {
        var r = baseRecipe?.Clone() ?? new AvatarRecipe();
        r.Name = string.IsNullOrWhiteSpace(ch.Name) ? "动漫角色" : ch.Name.Trim();
        r.PortraitId = cachedLocalPortraitId;
        r.PortraitUrl = ch.ImageUrl;
        r.PortraitSeries = string.IsNullOrWhiteSpace(ch.Series) ? ch.SourceTag : ch.Series.Trim();
        r.PortraitZoom = 100;
        r.PortraitOffsetX = 0;
        r.PortraitOffsetY = 0;
        r.Portrait3DStyle = baseRecipe?.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D;
        r.Portrait3DDepth = baseRecipe?.Portrait3DDepth ?? 90;
        r.ShowQuotaChip = true;
        return r.Clamp();
    }

    public static string GetPortraitCacheDirectory(string? appDataRoot = null)
    {
        var dir = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRoot), "avatars", "portraits");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetCachedFilePath(string portraitId, string? appDataRoot = null)
    {
        var safe = SanitizeId(portraitId);
        return Path.Combine(GetPortraitCacheDirectory(appDataRoot), safe + ".jpg");
    }

    /// <summary>
    /// Thread-safe locked bitmap draw helper (avoids GDI+ cross-thread contention and bounds memory footprint).
    /// Returns true if a bitmap was drawn, false if missing or still downloading asynchronously.
    /// </summary>
    public static bool DrawPortraitLocked(
        AvatarRecipe recipe,
        string? appDataRoot,
        bool preferThumbnail,
        Action<Bitmap> drawAction,
        Action? onAsyncLoaded = null)
    {
        if (string.IsNullOrWhiteSpace(recipe.PortraitId)) return false;
        var key = recipe.PortraitId.Trim();

        lock (CacheLock)
        {
            var bmp = ResolveBitmapUnsafe(key, recipe.PortraitUrl, appDataRoot, preferThumbnail, onAsyncLoaded);
            if (bmp is null) return false;
            drawAction(bmp);
            return true;
        }
    }

    /// <summary>
    /// Thread-safe helper to draw an arbitrary cached online preview thumbnail by key &amp; URL.
    /// </summary>
    public static bool DrawOnlinePreviewThumbLocked(
        string cacheKey,
        string imageUrl,
        Action<Bitmap> drawAction,
        Action? onAsyncLoaded = null)
    {
        if (string.IsNullOrWhiteSpace(cacheKey) || string.IsNullOrWhiteSpace(imageUrl)) return false;
        var key = "onlinepreview:" + cacheKey;
        lock (CacheLock)
        {
            if (TryTouchCacheUnsafe(ThumbCache, ThumbCacheOrder, key, out var existing))
            {
                drawAction(existing);
                return true;
            }
        }

        QueueOnlinePreviewDownload(key, imageUrl, onAsyncLoaded);
        return false;
    }

    public static void ClearStudioThumbnailCache()
    {
        lock (CacheLock)
        {
            foreach (var kv in ThumbCache.Values)
            {
                try { kv.Bmp.Dispose(); } catch { }
            }
            ThumbCache.Clear();
            ThumbCacheOrder.Clear();
        }
        AnimePortrait3DEngine.ClearThumbnailCache();
    }

    /// <summary>
    /// Releases all studio thumbnails and all non-active full portraits so background idle RAM retains
    /// at most 1 active desktop-orb portrait (&lt; 10 MB working set target).
    /// </summary>
    public static void TrimToActivePortraitOnly(string? keepPortraitId = null)
    {
        var keep = !string.IsNullOrWhiteSpace(keepPortraitId) ? keepPortraitId.Trim() : _activeBackgroundPortraitId;
        lock (CacheLock)
        {
            foreach (var kv in ThumbCache.Values) { try { kv.Bmp.Dispose(); } catch { } }
            ThumbCache.Clear();
            ThumbCacheOrder.Clear();

            var toRemove = new List<string>();
            foreach (var key in FullCache.Keys)
            {
                if (string.IsNullOrEmpty(keep) || !string.Equals(key, keep, StringComparison.OrdinalIgnoreCase))
                    toRemove.Add(key);
            }
            foreach (var key in toRemove)
            {
                if (FullCache.Remove(key, out var item))
                {
                    FullCacheOrder.Remove(item.Node);
                    try { item.Bmp.Dispose(); } catch { }
                }
            }
        }
        AnimePortrait3DEngine.TrimToActiveOnly(keep);
    }

    public static void ClearAllCaches()
    {
        lock (CacheLock)
        {
            foreach (var kv in FullCache.Values) { try { kv.Bmp.Dispose(); } catch { } }
            FullCache.Clear();
            FullCacheOrder.Clear();
            foreach (var kv in ThumbCache.Values) { try { kv.Bmp.Dispose(); } catch { } }
            ThumbCache.Clear();
            ThumbCacheOrder.Clear();
        }
        AnimePortrait3DEngine.ClearAllCaches();
    }

    public static bool HasEmbeddedPortrait(string builtinId)
    {
        var clean = builtinId.StartsWith(BuiltinPrefix, StringComparison.OrdinalIgnoreCase)
            ? builtinId[BuiltinPrefix.Length..]
            : builtinId;
        var resName = ResourcePrefix + clean + ".jpg";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
        return stream is not null;
    }

    public static string ImportLocalImage(string sourceFilePath, string? appDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("未找到指定的本地图片文件。", sourceFilePath);

        var rawBytes = File.ReadAllBytes(sourceFilePath);
        if (rawBytes.Length == 0 || rawBytes.Length > 20 * 1024 * 1024)
            throw new InvalidOperationException("图片大小需在 1B ~ 20MB 之间。");

        var hash = Convert.ToHexString(SHA256.HashData(rawBytes))[..16].ToLowerInvariant();
        var portraitId = LocalPrefix + hash;
        var targetPath = GetCachedFilePath(portraitId, appDataRoot);
        CropAndSaveNormalizedJpeg(rawBytes, targetPath, PortraitPixelSize);
        InvalidateKey(portraitId);
        return portraitId;
    }

    public static async Task<string> DownloadAndCacheWebPortraitAsync(
        string imageUrl,
        string? appDataRoot = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("无效的图片链接。");

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl)))[..16].ToLowerInvariant();
        var portraitId = WebPrefix + hash;
        var targetPath = GetCachedFilePath(portraitId, appDataRoot);

        if (!File.Exists(targetPath))
        {
            using var resp = await SharedHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var bytes = await ReadBoundedBytesAsync(resp, 10 * 1024 * 1024, ct).ConfigureAwait(false);
            CropAndSaveNormalizedJpeg(bytes, targetPath, PortraitPixelSize);
        }

        InvalidateKey(portraitId);
        return portraitId;
    }

    /// <summary>
    /// Dual-engine online anime character search: Bangumi (native Chinese &amp; TV anime art) + AniList (global anime DB).
    /// </summary>
    public static async Task<List<OnlineAnimeCharacter>> SearchOnlineCharactersAsync(string query, CancellationToken ct = default)
    {
        var q = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q)) return [];

        var bgmTask = SearchBangumiAsync(q, ct);
        var aniQuery = CnToEnSearchHints.TryGetValue(q, out var mapped) ? mapped : q;
        var aniTask = SearchAniListAsync(aniQuery, ct);

        await Task.WhenAll(bgmTask, aniTask).ConfigureAwait(false);

        var merged = new List<OnlineAnimeCharacter>(20);
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in bgmTask.Result)
        {
            if (seenUrls.Add(item.ImageUrl)) merged.Add(item);
        }
        foreach (var item in aniTask.Result)
        {
            if (seenUrls.Add(item.ImageUrl)) merged.Add(item);
        }

        return merged;
    }

    private static async Task<List<OnlineAnimeCharacter>> SearchBangumiAsync(string query, CancellationToken ct)
    {
        var results = new List<OnlineAnimeCharacter>();
        try
        {
            var payload = JsonSerializer.Serialize(new { keyword = query });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await SharedHttp.PostAsync("https://api.bgm.tv/v0/search/characters?limit=12", content, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return results;

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return results;

            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("images", out var imgs) || imgs.ValueKind != JsonValueKind.Object) continue;
                var imgUrl = imgs.TryGetProperty("large", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                if (string.IsNullOrWhiteSpace(imgUrl))
                    imgUrl = imgs.TryGetProperty("medium", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                if (string.IsNullOrWhiteSpace(imgUrl)) continue;

                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetRawText() : Guid.NewGuid().ToString("N")[..8];
                var name = item.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() ?? "" : "";
                var cnName = ExtractBangumiChineseName(item);
                var displayName = !string.IsNullOrWhiteSpace(cnName) ? cnName : name;
                if (string.IsNullOrWhiteSpace(displayName)) continue;

                results.Add(new OnlineAnimeCharacter(
                    Key: "bgm_" + id,
                    Name: displayName.Trim(),
                    Series: string.IsNullOrWhiteSpace(name) || string.Equals(name, displayName, StringComparison.OrdinalIgnoreCase) ? "Bangumi 官方图库" : name.Trim(),
                    ImageUrl: imgUrl,
                    SourceTag: "Bangumi"));
            }
        }
        catch { }
        return results;
    }

    private static string? ExtractBangumiChineseName(JsonElement item)
    {
        if (!item.TryGetProperty("infobox", out var infobox) || infobox.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in infobox.EnumerateArray())
        {
            if (entry.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String
                && string.Equals(k.GetString(), "简体中文名", StringComparison.Ordinal)
                && entry.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
            {
                var val = v.GetString();
                if (!string.IsNullOrWhiteSpace(val)) return val.Trim();
            }
        }
        return null;
    }

    private static async Task<List<OnlineAnimeCharacter>> SearchAniListAsync(string query, CancellationToken ct)
    {
        var results = new List<OnlineAnimeCharacter>();
        try
        {
            const string gql = """
                query ($search: String) {
                  Page(page: 1, perPage: 10) {
                    characters(search: $search, sort: FAVOURITES_DESC) {
                      id
                      name { full native }
                      image { large }
                      media(perPage: 1, sort: POPULARITY_DESC) {
                        nodes { title { native romaji } }
                      }
                    }
                  }
                }
                """;
            var payload = JsonSerializer.Serialize(new { query = gql, variables = new { search = query } });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await SharedHttp.PostAsync("https://graphql.anilist.co", content, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return results;

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("Page", out var page)
                || !page.TryGetProperty("characters", out var chars)
                || chars.ValueKind != JsonValueKind.Array)
                return results;

            foreach (var ch in chars.EnumerateArray())
            {
                if (!ch.TryGetProperty("image", out var imgEl) || !imgEl.TryGetProperty("large", out var lEl)) continue;
                var imgUrl = lEl.GetString();
                if (string.IsNullOrWhiteSpace(imgUrl) || imgUrl.EndsWith("/default.jpg", StringComparison.OrdinalIgnoreCase)) continue;

                var id = ch.TryGetProperty("id", out var idEl) ? idEl.GetRawText() : Guid.NewGuid().ToString("N")[..8];
                var full = ch.TryGetProperty("name", out var nEl) && nEl.TryGetProperty("full", out var fEl) ? fEl.GetString() : null;
                var native = ch.TryGetProperty("name", out var nEl2) && nEl2.TryGetProperty("native", out var natEl) ? natEl.GetString() : null;
                var displayName = !string.IsNullOrWhiteSpace(native) ? native!.Trim() : (full ?? "").Trim();
                if (string.IsNullOrWhiteSpace(displayName)) continue;

                var series = "AniList 官方图库";
                if (ch.TryGetProperty("media", out var mediaEl)
                    && mediaEl.TryGetProperty("nodes", out var nodesEl)
                    && nodesEl.ValueKind == JsonValueKind.Array
                    && nodesEl.GetArrayLength() > 0)
                {
                    var node0 = nodesEl[0];
                    if (node0.TryGetProperty("title", out var tEl))
                    {
                        var tn = tEl.TryGetProperty("native", out var tnEl) ? tnEl.GetString() : null;
                        var tr = tEl.TryGetProperty("romaji", out var trEl) ? trEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(tn)) series = tn!.Trim();
                        else if (!string.IsNullOrWhiteSpace(tr)) series = tr!.Trim();
                    }
                }

                results.Add(new OnlineAnimeCharacter(
                    Key: "ani_" + id,
                    Name: displayName,
                    Series: series,
                    ImageUrl: imgUrl!,
                    SourceTag: "AniList"));
            }
        }
        catch { }
        return results;
    }

    private static Bitmap? ResolveBitmapUnsafe(
        string portraitId,
        string? portraitUrl,
        string? appDataRoot,
        bool preferThumbnail,
        Action? onAsyncLoaded)
    {
        if (preferThumbnail && TryTouchCacheUnsafe(ThumbCache, ThumbCacheOrder, portraitId, out var thumbHit))
            return thumbHit;
        if (!preferThumbnail && TryTouchCacheUnsafe(FullCache, FullCacheOrder, portraitId, out var fullHit))
            return fullHit;

        // If full is already in memory and caller asked for thumb, downsample from full cleanly
        if (preferThumbnail && TryTouchCacheUnsafe(FullCache, FullCacheOrder, portraitId, out var fullForThumb))
        {
            var down = ResizeSquare(fullForThumb, ThumbPixelSize);
            PutCacheUnsafe(ThumbCache, ThumbCacheOrder, MaxThumbCacheEntries, portraitId, down);
            return down;
        }

        // Load from embedded resources for builtin:<id>
        if (portraitId.StartsWith(BuiltinPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var id = portraitId[BuiltinPrefix.Length..];
            var resName = ResourcePrefix + id + ".jpg";
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
            if (stream is null) return null;
            using var raw = new Bitmap(stream);
            if (preferThumbnail)
            {
                var thumb = ResizeSquare(raw, ThumbPixelSize);
                PutCacheUnsafe(ThumbCache, ThumbCacheOrder, MaxThumbCacheEntries, portraitId, thumb);
                return thumb;
            }
            var full = Clone32Argb(raw);
            PutCacheUnsafe(FullCache, FullCacheOrder, MaxFullCacheEntries, portraitId, full);
            return full;
        }

        // Load from local disk cache for local:<id> or web:<id>
        var cachedPath = GetCachedFilePath(portraitId, appDataRoot);
        if (File.Exists(cachedPath))
        {
            try
            {
                var bytes = File.ReadAllBytes(cachedPath);
                using var ms = new MemoryStream(bytes);
                using var raw = new Bitmap(ms);
                if (preferThumbnail)
                {
                    var thumb = ResizeSquare(raw, ThumbPixelSize);
                    PutCacheUnsafe(ThumbCache, ThumbCacheOrder, MaxThumbCacheEntries, portraitId, thumb);
                    return thumb;
                }
                var full = Clone32Argb(raw);
                PutCacheUnsafe(FullCache, FullCacheOrder, MaxFullCacheEntries, portraitId, full);
                return full;
            }
            catch { return null; }
        }

        // Trigger async background download for shared/remote web:<id> look-codes
        if (!string.IsNullOrWhiteSpace(portraitUrl) && portraitId.StartsWith(WebPrefix, StringComparison.OrdinalIgnoreCase))
        {
            QueueWebPortraitDownload(portraitId, portraitUrl!, appDataRoot, onAsyncLoaded);
        }

        return null;
    }

    private static void QueueWebPortraitDownload(string portraitId, string imageUrl, string? appDataRoot, Action? onAsyncLoaded)
    {
        if (!InFlightDownloads.TryAdd(portraitId, 1)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri)) return;
                using var resp = await SharedHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;
                var bytes = await ReadBoundedBytesAsync(resp, 10 * 1024 * 1024, CancellationToken.None).ConfigureAwait(false);
                var target = GetCachedFilePath(portraitId, appDataRoot);
                CropAndSaveNormalizedJpeg(bytes, target, PortraitPixelSize);
                InvalidateKey(portraitId);
                onAsyncLoaded?.Invoke();
            }
            catch { }
            finally { InFlightDownloads.TryRemove(portraitId, out _); }
        });
    }

    private static void QueueOnlinePreviewDownload(string cacheKey, string imageUrl, Action? onAsyncLoaded)
    {
        if (!InFlightDownloads.TryAdd(cacheKey, 1)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri)) return;
                using var resp = await SharedHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;
                var bytes = await ReadBoundedBytesAsync(resp, 8 * 1024 * 1024, CancellationToken.None).ConfigureAwait(false);
                using var ms = new MemoryStream(bytes);
                using var src = Image.FromStream(ms);
                var thumb = SmartCropHeadSquare(src, ThumbPixelSize);
                lock (CacheLock)
                {
                    PutCacheUnsafe(ThumbCache, ThumbCacheOrder, MaxThumbCacheEntries, cacheKey, thumb);
                }
                onAsyncLoaded?.Invoke();
            }
            catch { }
            finally { InFlightDownloads.TryRemove(cacheKey, out _); }
        });
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct)
    {
        using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes) throw new InvalidOperationException("图片体积超出限制。");
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static void CropAndSaveNormalizedJpeg(byte[] sourceBytes, string targetPath, int size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        using var ms = new MemoryStream(sourceBytes);
        using var src = Image.FromStream(ms);
        using var cropped = SmartCropHeadSquare(src, size);

        var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.MimeType == "image/jpeg");
        var tmp = targetPath + ".tmp";
        if (codec is not null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
            cropped.Save(tmp, codec, ep);
        }
        else
        {
            cropped.Save(tmp, ImageFormat.Jpeg);
        }
        File.Move(tmp, targetPath, overwrite: true);
    }

    /// <summary>
    /// Top-weighted portrait crop: frames anime character head &amp; upper bust cleanly for both tall standing art and square portraits.
    /// </summary>
    internal static Bitmap SmartCropHeadSquare(Image src, int targetSize)
    {
        var w = Math.Max(1, src.Width);
        var h = Math.Max(1, src.Height);
        var ratio = h / (double)w;
        int crop, sx, sy;

        if (ratio > 1.85)
        {
            // Tall full-body anime standing sheet (e.g. Bangumi large character sheet): focus on upper bust + face
            crop = Math.Max(32, (int)Math.Round(w * 0.76));
            sx = Math.Max(0, (w - crop) / 2);
            sy = Math.Max(0, (int)Math.Round(h * 0.035));
        }
        else if (ratio > 1.15)
        {
            // Standard vertical portrait (e.g. AniList 230x345): top-weighted crop
            crop = Math.Min(w, h);
            sx = Math.Max(0, (w - crop) / 2);
            sy = Math.Max(0, Math.Min(h - crop, (int)Math.Round((h - crop) * 0.14)));
        }
        else
        {
            // Square or landscape: centered crop
            crop = Math.Min(w, h);
            sx = Math.Max(0, (w - crop) / 2);
            sy = Math.Max(0, (h - crop) / 2);
        }

        if (sx + crop > w) sx = Math.Max(0, w - crop);
        if (sy + crop > h) sy = Math.Max(0, h - crop);

        var dst = new Bitmap(targetSize, targetSize, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(dst);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.Clear(Color.White);
        g.DrawImage(src, new Rectangle(0, 0, targetSize, targetSize), new Rectangle(sx, sy, crop, crop), GraphicsUnit.Pixel);
        return dst;
    }

    private static Bitmap ResizeSquare(Image src, int size)
    {
        var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(dst);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, new Rectangle(0, 0, size, size), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
        return dst;
    }

    private static Bitmap Clone32Argb(Image src)
    {
        var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(dst);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
        return dst;
    }

    private static bool TryTouchCacheUnsafe(
        Dictionary<string, (Bitmap Bmp, LinkedListNode<string> Node)> map,
        LinkedList<string> order,
        string key,
        out Bitmap bmp)
    {
        if (map.TryGetValue(key, out var hit))
        {
            order.Remove(hit.Node);
            order.AddFirst(hit.Node);
            bmp = hit.Bmp;
            return true;
        }
        bmp = null!;
        return false;
    }

    private static void PutCacheUnsafe(
        Dictionary<string, (Bitmap Bmp, LinkedListNode<string> Node)> map,
        LinkedList<string> order,
        int maxEntries,
        string key,
        Bitmap bmp)
    {
        if (map.TryGetValue(key, out var old))
        {
            order.Remove(old.Node);
            try { old.Bmp.Dispose(); } catch { }
            map.Remove(key);
        }

        var node = order.AddFirst(key);
        map[key] = (bmp, node);

        while (map.Count > maxEntries && order.Last is not null)
        {
            var victimKey = order.Last.Value;
            order.RemoveLast();
            if (map.Remove(victimKey, out var victim))
            {
                try { victim.Bmp.Dispose(); } catch { }
            }
        }
    }

    private static void InvalidateKey(string key)
    {
        lock (CacheLock)
        {
            if (FullCache.Remove(key, out var f)) { FullCacheOrder.Remove(f.Node); try { f.Bmp.Dispose(); } catch { } }
            if (ThumbCache.Remove(key, out var t)) { ThumbCacheOrder.Remove(t.Node); try { t.Bmp.Dispose(); } catch { } }
        }
        AnimePortrait3DEngine.InvalidateKey(key);
    }

    private static string SanitizeId(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (var ch in id)
        {
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-') sb.Append(ch);
            else sb.Append('_');
        }
        return sb.Length == 0 ? "portrait" : sb.ToString();
    }
}
