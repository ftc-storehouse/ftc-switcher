using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher.True3D;

internal sealed record AnimeCharacterSkillPack(
    string CharacterId,
    string CharacterName,
    string Series,
    string Keywords,
    SkillVfxDescriptor BasicSkill,
    SkillVfxDescriptor UltimateSkill);

/// <summary>
/// Complete authentic Anime Skill Catalog covering ALL 56 built-in famous anime characters
/// (1-to-1 matched with AnimePortraitLibrary.BuiltinEntries), plus:
/// - Special "Gravity Collapse Interactive Sandbox" &amp; "One-Slash BUG Destroyer" skills
/// - Smart filename/keyword auto-binding for any user-imported .vrm model
/// - Shareable declarative JSON Skill Code codec ("FTCS1:...") for community custom skill sharing!
/// </summary>
internal static class AnimeSkillCatalog
{
    public const string GravitySandboxId = "_gravity_sandbox";
    public const string BugSlashId = "_bug_slash";

    private static readonly Lazy<IReadOnlyList<AnimeCharacterSkillPack>> PacksLazy = new(BuildPacks);
    private static readonly Lazy<Dictionary<string, AnimeCharacterSkillPack>> ByIdLazy =
        new(() => PacksLazy.Value.ToDictionary(p => p.CharacterId, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<AnimeCharacterSkillPack> AllPacks => PacksLazy.Value;

    public static bool IsDawnLook(AvatarRecipe? recipe) =>
        recipe?.True3D is { Enabled: true, ArtifactKind: True3DArtifactKind.SeraphSixWings } cfg &&
        string.Equals(cfg.ExternalModelPath, "builtin:Sendagaya_Shino.vrm", StringComparison.OrdinalIgnoreCase);

    private static List<AnimeCharacterSkillPack> BuildPacks()
    {
        var packs = BuildAll56Packs().ToList();
        var basic = new SkillVfxDescriptor("dawn_q", "黎明守望者", "掠羽", "", "dawn_1",
            VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.None, VfxSfxPreset.KatanaSlash,
            VfxAtlasSprite.InkSlash, VfxAtlasSprite.StarSpark, SummonWeaponKind.Katana, 0,
            "#63D9E7", "#E9C782", 0.65f, 0.30f / 0.65f, false, false, ParticleCount: 200, IsUltimate: false);
        packs.Insert(0, new("dawn", "黎明守望者", "天穹回响", "一羽破晓", basic, basic with
        {
            SkillId = "dawn_r", SkillTitle = "一羽破晓", MotionClipId = "dawn_ultimate",
            DurationSec = 5.2f, ImpactNormTime = 2.92f / 5.2f, IsUltimate = true,
            SecondaryHex = "#FFD9B0", EnableImpactFrame = true, EnableBulletTime = true
        }));
        return packs;
    }

    public static SkillVfxDescriptor GravityCollapseSandboxSkill { get; } = new(
        SkillId: GravitySandboxId,
        CharacterName: "桌面物理游乐场",
        SkillTitle: "反重力 · 桌面坍缩沙盒",
        CutInCallout: "左键抓取碎块甩飞 · 右键/Esc 时光倒流复原",
        MotionClipId: "skill_domain",
        Archetype: VfxMacroArchetype.GravityCollapseSandbox,
        FileMode: FileDestructionMode.GravityRigidStack,
        Sfx: VfxSfxPreset.GlassShatter,
        PrimarySprite: VfxAtlasSprite.StarSpark,
        SecondarySprite: VfxAtlasSprite.SoftGlow,
        Weapon: SummonWeaponKind.None,
        GhostMode: 0,
        PrimaryHex: "#38BDF8",
        SecondaryHex: "#A855F7",
        DurationSec: 14.0f,
        ImpactNormTime: 0.04f,
        EnableImpactFrame: false,
        EnableBulletTime: false,
        EnablePortalRift: false,
        EnableBurnResidue: false,
        ParticleCount: 420,
        IsUltimate: false);

    public static SkillVfxDescriptor BugSlashSkill { get; } = new(
        SkillId: BugSlashId,
        CharacterName: "AI 编程伴侣",
        SkillTitle: "次元居合 · 一刀斩 BUG！",
        CutInCallout: "异常堆栈已锁定 · 瞬间抹杀！",
        MotionClipId: "skill_iaijutsu",
        Archetype: VfxMacroArchetype.DimensionScreenSplit,
        FileMode: FileDestructionMode.SliceAndEvaporate,
        Sfx: VfxSfxPreset.KatanaSlash,
        PrimarySprite: VfxAtlasSprite.InkSlash,
        SecondarySprite: VfxAtlasSprite.LightningArc,
        Weapon: SummonWeaponKind.Katana,
        GhostMode: 1,
        PrimaryHex: "#10B981",
        SecondaryHex: "#38BDF8",
        DurationSec: 2.6f,
        ImpactNormTime: 0.22f,
        EnableImpactFrame: true,
        EnableBulletTime: true,
        EnablePortalRift: false,
        EnableBurnResidue: true,
        ParticleCount: 1600,
        IsUltimate: true);

    public static AnimeCharacterSkillPack GetByIdOrDefault(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && ByIdLazy.Value.TryGetValue(id.Trim(), out var pack))
            return pack;
        return ByIdLazy.Value["gojo"];
    }

    public static AnimeCharacterSkillPack ResolveForRecipe(AvatarRecipe? recipe, string? explicitSkillPackId = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitSkillPackId) && ByIdLazy.Value.TryGetValue(explicitSkillPackId.Trim(), out var exp))
            return exp;

        if (recipe is not null)
        {
            // 1. Explicit True 3D skill binding
            if (!string.IsNullOrWhiteSpace(recipe.True3D?.EquippedSkillPackId)
                && ByIdLazy.Value.TryGetValue(recipe.True3D.EquippedSkillPackId.Trim(), out var eq))
                return eq;

            if (IsDawnLook(recipe)) return ByIdLazy.Value["dawn"];

            // 2. 2.5D Anime Portrait exact character ID match (all 56 characters!)
            if (!string.IsNullOrWhiteSpace(recipe.PortraitId))
            {
                string raw = recipe.PortraitId.Trim();
                if (raw.StartsWith(AnimePortraitLibrary.BuiltinPrefix, StringComparison.OrdinalIgnoreCase))
                    raw = raw[AnimePortraitLibrary.BuiltinPrefix.Length..];
                if (ByIdLazy.Value.TryGetValue(raw, out var pExact))
                    return pExact;
            }

            // 3. Auto-match external VRM filename or recipe name against all 56 character keywords!
            string probe = $"{recipe.True3D?.ExternalModelPath ?? ""} {recipe.Name}".ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(probe))
            {
                foreach (var pack in AllPacks)
                {
                    if (pack.CharacterId == "dawn") continue;
                    if (probe.Contains(pack.CharacterId, StringComparison.OrdinalIgnoreCase)
                        || probe.Contains(pack.CharacterName, StringComparison.OrdinalIgnoreCase))
                        return pack;
                }
                if (probe.Contains("shino")) return ByIdLazy.Value["gojo"];
                if (probe.Contains("vita")) return ByIdLazy.Value["frieren"];
                if (probe.Contains("shibu")) return ByIdLazy.Value["zoro"];
            }
        }
        return ByIdLazy.Value["gojo"];
    }

    // ==================== Declarative Shareable JSON Skill Code ("FTCS1:...") ====================

    private static readonly JsonSerializerOptions SkillJsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string EncodeSkillCode(SkillVfxDescriptor skill)
    {
        var json = JsonSerializer.Serialize(skill, SkillJsonOpts);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "FTCS1:" + b64;
    }

    public static bool TryDecodeSkillCode(string? raw, out SkillVfxDescriptor? skill, out string error)
    {
        skill = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) { error = "技能码为空。"; return false; }
        string s = raw.Trim();
        try
        {
            if (s.StartsWith("FTCS1:", StringComparison.OrdinalIgnoreCase))
            {
                string payload = s[6..].Replace('-', '+').Replace('_', '/');
                int mod = payload.Length % 4;
                if (mod != 0) payload += new string('=', 4 - mod);
                s = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            }
            var parsed = JsonSerializer.Deserialize<SkillVfxDescriptor>(s, SkillJsonOpts);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.SkillTitle))
            {
                error = "技能 JSON 缺少标题字段。";
                return false;
            }
            skill = parsed with
            {
                DurationSec = Math.Clamp(parsed.DurationSec, parsed.SkillId == "dawn_q" ? 0.65f : 1f, 15f),
                ImpactNormTime = Math.Clamp(parsed.ImpactNormTime, 0.05f, 0.65f),
                ParticleCount = Math.Clamp(parsed.ParticleCount, 200, 3000)
            };
            return true;
        }
        catch (Exception ex)
        {
            error = $"无法解析技能码：{ex.Message}";
            return false;
        }
    }

    // ==================== All 56 Authentic Anime Character Skill Packs ====================

    private static IReadOnlyList<AnimeCharacterSkillPack> BuildAll56Packs()
    {
        var list = new List<AnimeCharacterSkillPack>(56);

        void Add(
            string id, string name, string series, string kw,
            string qTitle, string qCall, string qMot, VfxMacroArchetype qArch, FileDestructionMode qFile, VfxSfxPreset qSfx, VfxAtlasSprite qSp1, VfxAtlasSprite qSp2, SummonWeaponKind qWep, int qGhost,
            string rTitle, string rCall, string rMot, VfxMacroArchetype rArch, FileDestructionMode rFile, VfxSfxPreset rSfx, VfxAtlasSprite rSp1, VfxAtlasSprite rSp2, SummonWeaponKind rWep, int rGhost,
            string col1, string col2, bool portal = false, bool burn = false)
        {
            var basic = new SkillVfxDescriptor(
                $"{id}_q", name, qTitle, qCall, qMot, qArch, qFile, qSfx, qSp1, qSp2, qWep, qGhost, col1, col2,
                DurationSec: 2.15f, ImpactNormTime: 0.25f, EnableImpactFrame: false, EnableBulletTime: false, EnablePortalRift: false, EnableBurnResidue: false, ParticleCount: 1100, IsUltimate: false);
            var ult = new SkillVfxDescriptor(
                $"{id}_r", name, rTitle, rCall, rMot, rArch, rFile, rSfx, rSp1, rSp2, rWep, rGhost, col1, col2,
                DurationSec: 3.35f, ImpactNormTime: 0.24f, EnableImpactFrame: true, EnableBulletTime: true, EnablePortalRift: portal, EnableBurnResidue: burn, ParticleCount: 2200, IsUltimate: true);
            list.Add(new AnimeCharacterSkillPack(id, name, series, kw, basic, ult));
        }

        // --- 咒术回战 (4) ---
        Add("gojo", "五条悟", "咒术回战", "gojo 五条悟 无量空处 虚式茈",
            "术式反转 · 赫", "赤红斥力冲击！", "skill_hollow_purple", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SoftGlow, VfxAtlasSprite.StarSpark, SummonWeaponKind.EnergyOrb, 0,
            "领域展开 · 无量空处 + 虚式 · 茈", "天上天下，唯我独尊！", "skill_domain", VfxMacroArchetype.BlackHoleDevour, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.StarSpark, VfxAtlasSprite.SoftGlow, SummonWeaponKind.EnergyOrb, 1,
            "#A855F7", "#38BDF8", portal: true);

        Add("sukuna", "两面宿傩", "咒术回战", "sukuna 宿傩 伏魔御厨子",
            "解 · 瞬发十字斩", "区区蝼蚁！", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.BladeShard, SummonWeaponKind.Katana, 1,
            "领域展开 · 伏魔御厨子", "全员化为齑粉吧！", "skill_domain", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.TwinKatanas, 1,
            "#DC2626", "#7F1D1D", portal: true, burn: true);

        Add("yuji", "虎杖悠仁", "咒术回战", "yuji 虎杖 黑闪",
            "迳庭拳 · 二段冲击", "吃我一拳！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.None, VfxSfxPreset.GlassShatter, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SoftGlow, SummonWeaponKind.None, 0,
            "黑闪 · 空间崩裂重拳", "径庭超越 · 黑闪！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.LightningArc, VfxAtlasSprite.GlassCrack, SummonWeaponKind.None, 1,
            "#EF4444", "#18181B", burn: true);

        Add("geto", "夏油杰", "咒术回战", "geto 夏油杰 漩涡",
            "咒灵操术 · 连弹", "汇聚吧，诅咒！", "skill_hollow_purple", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.SoftGlow, SummonWeaponKind.EnergyOrb, 0,
            "极之番 · 漩涡", "四千咒灵集束吞噬！", "skill_domain", VfxMacroArchetype.BlackHoleDevour, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.StarSpark, SummonWeaponKind.EnergyOrb, 0,
            "#7C3AED", "#1E1B4B", portal: true);

        // --- 鬼灭之刃 (4) ---
        Add("tanjiro", "灶门炭治郎", "鬼灭之刃", "tanjiro 炭治郎 火之神神乐",
            "水之呼吸 · 拾之型 生生流转", "绝不放弃！", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.SoftGlow, SummonWeaponKind.Katana, 1,
            "火之神神乐 · 日晕之龙 头舞", "圆舞烈焰斩尽恶鬼！", "skill_iaijutsu", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.InkSlash, SummonWeaponKind.Katana, 1,
            "#F97316", "#EF4444", burn: true);

        Add("nezuko", "灶门祢豆子", "鬼灭之刃", "nezuko 祢豆子 爆血",
            "血鬼术 · 爆血蹴击", "唔唔！爆血！", "combo_slash_2", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.GlassShatter, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.None, 0,
            "血鬼术 · 绯红爆血花海", "燃尽一切邪祟！", "happy_jump", VfxMacroArchetype.AmaterasuBlackFlame, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.SakuraPetal, SummonWeaponKind.None, 0,
            "#EC4899", "#F43F5E", burn: true);

        Add("zenitsu", "我妻善逸", "鬼灭之刃", "zenitsu 善逸 霹雳一闪 火雷神",
            "雷之呼吸 · 霹雳一闪 六连", "集中一点，登峰造极！", "skill_iaijutsu", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.InkSlash, SummonWeaponKind.Katana, 1,
            "雷之呼吸 · 柒之型 火雷神", "极速金色雷龙贯天！", "skill_iaijutsu", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.StarSpark, SummonWeaponKind.Katana, 1,
            "#FACC15", "#38BDF8", burn: true);

        Add("rengoku", "炼狱杏寿郎", "鬼灭之刃", "rengoku 炼狱 炎柱",
            "炎之呼吸 · 壹之型 不知火", "燃烧心灵！", "combo_slash_3", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.InkSlash, SummonWeaponKind.Katana, 1,
            "炎之呼吸 · 奥义 玖之型 炼狱", "我会履行我的职责！", "skill_iaijutsu", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.StarSpark, SummonWeaponKind.Katana, 1,
            "#F97316", "#FACC15", burn: true);

        // --- 海贼王 (4) ---
        Add("luffy", "蒙奇·D·路飞", "海贼王", "luffy 路飞 五档 尼卡",
            "橡胶 · 火拳铳", "我要成为海贼王！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.None, VfxSfxPreset.GlassShatter, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.SoftGlow, SummonWeaponKind.None, 0,
            "五档 · 尼卡 · 橡胶猿神枪", "解放之鼓，轰碎苍穹！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.LightningArc, SummonWeaponKind.None, 1,
            "#F8FAFC", "#EF4444", burn: true);

        Add("zoro", "罗罗诺亚·索隆", "海贼王", "zoro 索隆 三刀流 三千世界",
            "三刀流 · 炼狱鬼斩", "九山八海，无我不断者！", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.LightningArc, SummonWeaponKind.TwinKatanas, 1,
            "阎王三刀流 · 三千世界", "霸王色缠绕 · 次元斩！", "skill_iaijutsu", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.TwinKatanas, 1,
            "#10B981", "#EF4444", portal: true, burn: true);

        Add("nami", "娜美", "海贼王", "nami 娜美 宙斯 雷霆",
            "天候棒 · 雷光枪", "天气突变预警！", "skill_staff_cast", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SoftGlow, SummonWeaponKind.ArcaneStaff, 0,
            "雷云宙斯 · 天候雷霆暴走", "感受暴风雨的愤怒吧！", "skill_staff_cast", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.ArcaneStaff, 0,
            "#F59E0B", "#38BDF8");

        Add("chopper", "托尼托尼·乔巴", "海贼王", "chopper 乔巴 樱花",
            "刻蹄 · 樱吹雪", "才没有高兴呢混蛋！", "happy_jump", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "冬岛奇迹 · 漫天樱花雪海", "治愈所有人的万能药！", "happy_jump", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.KaitoCardSteal, VfxSfxPreset.MagicChime, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.SoftGlow, SummonWeaponKind.None, 0,
            "#F472B6", "#FBCFE8");

        // --- 火影忍者 (4) ---
        Add("naruto", "漩涡鸣人", "火影忍者", "naruto 鸣人 螺旋丸 影分身",
            "螺旋丸 · 影分身突袭", "这就是我的忍道！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.None, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SoftGlow, VfxAtlasSprite.StarSpark, SummonWeaponKind.EnergyOrb, 2,
            "九喇嘛 · 仙法超大玉螺旋手里剑", "多重影分身 · 全力一击！", "skill_beam_charge", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SoftGlow, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.EnergyOrb, 2,
            "#F97316", "#38BDF8", burn: true);

        Add("itachi", "宇智波鼬", "火影忍者", "itachi 宇智波鼬 月读 天照",
            "乌鸦分身 · 幻术", "你已经落入我的幻术中了。", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.MagicChime, VfxAtlasSprite.Feather, VfxAtlasSprite.SharinganEye, SummonWeaponKind.None, 2,
            "万花筒写轮眼 · 月读 + 天照", "在漆黑不灭的烈焰中燃尽吧！", "skill_domain", VfxMacroArchetype.AmaterasuBlackFlame, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SharinganEye, VfxAtlasSprite.Feather, SummonWeaponKind.None, 2,
            "#DC2626", "#09090B", portal: true, burn: true);

        Add("kakashi", "旗木卡卡西", "火影忍者", "kakashi 卡卡西 雷切 神威",
            "雷切 · 极速贯手", "一决胜负吧！", "skill_heavy_punch", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SoftGlow, SummonWeaponKind.None, 1,
            "双神威 · 异空间漩涡雷切", "将一切吸入神威空间！", "skill_hollow_purple", VfxMacroArchetype.BlackHoleDevour, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SharinganEye, SummonWeaponKind.None, 1,
            "#38BDF8", "#6366F1", portal: true);

        Add("sasuke", "宇智波佐助", "火影忍者", "sasuke 佐助 千鸟 因陀罗",
            "千鸟锐枪", "斩断一切羁绊！", "skill_iaijutsu", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.InkSlash, SummonWeaponKind.Katana, 1,
            "完全体须佐能乎 · 因陀罗之矢", "紫雷神箭贯穿天地！", "skill_beam_charge", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SharinganEye, SummonWeaponKind.Katana, 1,
            "#6366F1", "#38BDF8", portal: true, burn: true);

        // --- 葬送的芙莉莲 (2) ---
        Add("frieren", "芙莉莲", "葬送的芙莉莲", "frieren 芙莉莲 佐尔特拉克 魔法阵",
            "一般攻击魔法 · 佐尔特拉克", "只是普通攻击魔法而已。", "skill_staff_cast", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.LaserBeam, VfxAtlasSprite.MagicCircle, VfxAtlasSprite.StarSpark, SummonWeaponKind.ArcaneStaff, 0,
            "破魔星辰巨阵 · 苍蓝光瀑", "站在你面前的是活过千年的魔法使！", "skill_staff_cast", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.LaserBeam, VfxAtlasSprite.MagicCircle, VfxAtlasSprite.StarSpark, SummonWeaponKind.ArcaneStaff, 0,
            "#38BDF8", "#FDE047", portal: true, burn: true);

        Add("fern", "菲伦", "葬送的芙莉莲", "fern 菲伦 紫光连射",
            "极速佐尔特拉克连射", "菲伦小姐很生气。", "skill_staff_cast", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.LaserBeam, VfxAtlasSprite.MagicCircle, VfxAtlasSprite.StarSpark, SummonWeaponKind.ArcaneStaff, 0,
            "超高速紫星弹幕光炮", "魔力压制 · 全屏轰击！", "skill_staff_cast", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.LaserBeam, VfxAtlasSprite.MagicCircle, VfxAtlasSprite.SoftGlow, SummonWeaponKind.ArcaneStaff, 0,
            "#8B5CF6", "#E0E7FF", burn: true);

        // --- 间谍过家家 (2) ---
        Add("anya", "阿尼亚", "间谍过家家", "anya 阿尼亚 哇酷哇酷 花生",
            "读心闪光 · 呵！", "阿尼亚什么都知道！", "wave_hello", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.StarSpark, VfxAtlasSprite.MusicNote, SummonWeaponKind.None, 0,
            "哇酷哇酷 · 超级花生冲击！", "阿尼亚喜欢花生！", "happy_jump", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.MagicChime, VfxAtlasSprite.StarSpark, VfxAtlasSprite.SakuraPetal, SummonWeaponKind.None, 0,
            "#F472B6", "#FDE047");

        Add("yor", "约尔", "间谍过家家", "yor 约尔 荆棘公主",
            "金针瞬刺", "可以请你去死吗？", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.InkSlash, SummonWeaponKind.TwinKatanas, 1,
            "荆棘公主 · 绯红玫瑰瞬灭斩", "为了家人的安宁！", "skill_iaijutsu", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.InkSlash, SummonWeaponKind.TwinKatanas, 1,
            "#E11D48", "#FDE047");

        // --- 进击的巨人 (3) ---
        Add("levi", "利威尔兵长", "进击的巨人", "levi 利威尔 兵长 立体机动",
            "立体机动 · 螺旋斩", "把这里打扫干净。", "combo_slash_1", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.BladeShard, SummonWeaponKind.TwinKatanas, 1,
            "人类最强 · 高速旋转烈风连斩", "别让我后悔做出这个选择！", "skill_iaijutsu", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.BladeShard, VfxAtlasSprite.InkSlash, SummonWeaponKind.TwinKatanas, 1,
            "#22C55E", "#E2E8F0");

        Add("eren", "艾伦·耶格尔", "进击的巨人", "eren 艾伦 始祖巨人 地鸣",
            "进击之拳", "塔塔开！不断前进！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.None, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.None, 0,
            "始祖巨人 · 黄金落雷变身碎屏", "驱逐一切！向着自由！", "skill_domain", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.GlassCrack, SummonWeaponKind.None, 0,
            "#FACC15", "#15803D", burn: true);

        Add("mikasa", "三笠·阿克曼", "进击的巨人", "mikasa 三笠 阿克曼",
            "立体机动 · 疾影双斩", "艾伦由我来守护！", "combo_slash_2", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.BladeShard, SummonWeaponKind.TwinKatanas, 1,
            "阿克曼血脉 · 猩红双刃必杀", "这个世界很残酷，却也很美丽。", "skill_iaijutsu", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.SakuraPetal, SummonWeaponKind.TwinKatanas, 1,
            "#DC2626", "#E2E8F0");

        // --- 国漫顶流 (8) ---
        Add("nezha", "哪吒", "哪吒之魔童降世", "nezha 哪吒 混天绫 火尖枪",
            "混天绫 · 烈焰鞭", "小爷是魔，那又如何！", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.BaguaCompass, SummonWeaponKind.FireSpear, 1,
            "三头六臂 · 火尖枪莲火破天", "我命由我不由天！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.BaguaCompass, SummonWeaponKind.FireSpear, 2,
            "#EF4444", "#FACC15", burn: true);

        Add("nezha2", "哪吒·魔童闹海", "哪吒之魔童闹海", "nezha2 魔童闹海 哪吒",
            "乾坤圈 · 破浪枪芒", "若前方无路，我便踏出一条路！", "combo_slash_3", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.StarSpark, SummonWeaponKind.FireSpear, 1,
            "魔童闹海 · 烈焰业莲裂苍穹", "若天地不容，我便扭转这乾坤！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.GlassCrack, SummonWeaponKind.FireSpear, 2,
            "#DC2626", "#F97316", portal: true, burn: true);

        Add("aobing", "敖丙", "哪吒之魔童降世", "aobing 敖丙 冰龙 万龙甲",
            "盘龙冰锤 · 寒霜震击", "冰封千里！", "combo_slash_3", VfxMacroArchetype.FrostFreezeShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.IceShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.SoftGlow, SummonWeaponKind.FireSpear, 0,
            "万龙甲 · 冰龙覆海碎屏", "寒冰真龙，万里冰封！", "skill_staff_cast", VfxMacroArchetype.FrostFreezeShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.IceShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.StarSpark, SummonWeaponKind.FireSpear, 0,
            "#38BDF8", "#E0F2FE");

        Add("wuxian", "魏无羡", "魔道祖师", "wuxian 魏无羡 夷陵老祖 陈情",
            "陈情鬼笛 · 符箓斩", "管他熙熙攘攘阳关道！", "skill_staff_cast", VfxMacroArchetype.AmaterasuBlackFlame, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.BaguaCompass, SummonWeaponKind.ArcaneStaff, 2,
            "夷陵老祖 · 百鬼夜行怨灵潮", "我偏要一条独木桥走到黑！", "skill_domain", VfxMacroArchetype.AmaterasuBlackFlame, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.Feather, SummonWeaponKind.ArcaneStaff, 2,
            "#DC2626", "#18181B", portal: true, burn: true);

        Add("wangji", "蓝忘机", "魔道祖师", "wangji 蓝忘机 含光君 避尘",
            "避尘 · 冰蓝剑气", "雅正肃静。", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.IceShard, SummonWeaponKind.Katana, 0,
            "含光君 · 忘机琴音破魔阵", "问灵十三载，一曲镇邪魔！", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.MagicChime, VfxAtlasSprite.MusicNote, VfxAtlasSprite.IceShard, SummonWeaponKind.Katana, 0,
            "#38BDF8", "#F8FAFC", portal: true);

        Add("wu567", "伍六七", "刺客伍六七", "wu567 伍六七 魔刀千刃 阿七",
            "以气御剪 · 疾风剪", "今天我就要带她走！", "combo_slash_1", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.BladeShard, VfxAtlasSprite.InkSlash, SummonWeaponKind.Katana, 1,
            "首席暗影刺客 · 魔刀千刃风暴", "只攻不防，天下无双！", "skill_iaijutsu", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.BladeShard, VfxAtlasSprite.LightningArc, SummonWeaponKind.Katana, 1,
            "#8B5CF6", "#38BDF8", portal: true);

        Add("fengbaobao", "冯宝宝", "一人之下", "fengbaobao 冯宝宝 宝儿姐 阿威十八式",
            "阿威十八式 · 冈本零点零一", "埋了埋了！", "combo_slash_3", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.GlassShatter, VfxAtlasSprite.StarSpark, VfxAtlasSprite.GlassCrack, SummonWeaponKind.WoodenSword, 0,
            "老农功 · 一锹拍碎屏幕玻璃", "机智一匹，直接埋进土里！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.GlassShatter, VfxAtlasSprite.GlassCrack, VfxAtlasSprite.SoftGlow, SummonWeaponKind.WoodenSword, 0,
            "#14B8A6", "#F8FAFC");

        Add("wangye", "王也", "一人之下", "wangye 王也 风后奇门 八卦",
            "乱金柝 · 局域时停", "武当王也，拜见前辈。", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.BaguaCompass, VfxAtlasSprite.SoftGlow, SummonWeaponKind.None, 0,
            "风后奇门 · 四盘立体八卦阵", "坤字土河车 · 离字赤练火！", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.BaguaCompass, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.None, 0,
            "#14B8A6", "#FACC15", portal: true, burn: true);

        Add("tushanhonghong", "涂山红红", "狐妖小红娘", "tushanhonghong 涂山红红 妖皇",
            "绝缘之爪 · 破法", "涂山，我罩的，懂？", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.SakuraPetal, SummonWeaponKind.None, 0,
            "妖皇金焰 · 苦情树破空爪", "雁过拔毛，兽走留皮！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "#F97316", "#FDE047", burn: true);

        // --- 名侦探柯南 (3) ---
        Add("conan", "江户川柯南", "名侦探柯南", "conan 柯南 足球 麻醉针",
            "手表型麻醉针", "真相永远只有一个！", "skill_coin_flick", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.None, VfxSfxPreset.LaserBeam, VfxAtlasSprite.StarSpark, VfxAtlasSprite.SoftGlow, SummonWeaponKind.RailgunCoin, 0,
            "增强踢力鞋 · 雷霆满力足球碎屏", "去吧！绝对破案一脚！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.GlassShatter, VfxAtlasSprite.LightningArc, VfxAtlasSprite.GlassCrack, SummonWeaponKind.None, 0,
            "#2563EB", "#38BDF8");

        Add("kaitokid", "怪盗基德", "名侦探柯南", "kaitokid 基德 扑克 白鸽",
            "扑克牌飞刃", "Ladies and Gentlemen!", "skill_coin_flick", VfxMacroArchetype.KaitoHeistIllusion, FileDestructionMode.KaitoCardSteal, VfxSfxPreset.MagicChime, VfxAtlasSprite.KaitoCard, VfxAtlasSprite.Feather, SummonWeaponKind.RailgunCoin, 0,
            "月下魔术师 · 白鸽偷天换日", "你的桌面文件我笑纳了！", "wave_hello", VfxMacroArchetype.KaitoHeistIllusion, FileDestructionMode.KaitoCardSteal, VfxSfxPreset.MagicChime, VfxAtlasSprite.Feather, VfxAtlasSprite.KaitoCard, SummonWeaponKind.RailgunCoin, 1,
            "#38BDF8", "#F8FAFC", portal: true);

        Add("haibara", "灰原哀", "名侦探柯南", "haibara 灰原哀 宫野志保",
            "APTX 冷静分析光波", "别太得意忘形了，大侦探。", "thinking_chin", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.IceShard, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "科学解析 · 极寒真理晶阵", "奇迹从来不是偶然。", "skill_domain", VfxMacroArchetype.FrostFreezeShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.IceShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.MagicCircle, SummonWeaponKind.None, 0,
            "#6366F1", "#BAE6FD");

        // --- 电锯人 / 死神 / 龙珠 / 超电磁炮 / 鲁路修 / 猎人 / 犬夜叉 / 银魂 (11) ---
        Add("denji", "电次", "电锯人", "denji 电次 电锯人",
            "电锯狂突刺", "来大干一场吧波奇塔！", "combo_slash_1", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.BladeShard, SummonWeaponKind.TwinKatanas, 1,
            "链锯恶魔 · 火星狂飙撕裂屏幕", "吵死了！全都锯成两半！", "combo_slash_3", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.GlassShatter, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.GlassCrack, SummonWeaponKind.TwinKatanas, 1,
            "#F59E0B", "#DC2626", burn: true);

        Add("makima", "玛奇玛", "电锯人", "makima 玛奇玛 支配 砰",
            "指枪 · 「砰」", "砰。", "skill_hollow_purple", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SharinganEye, VfxAtlasSprite.GlassCrack, SummonWeaponKind.None, 0,
            "支配恶魔 · 猩红锁链抹杀", "乖乖听话就好。", "skill_hollow_purple", VfxMacroArchetype.BlackHoleDevour, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SharinganEye, VfxAtlasSprite.InkSlash, SummonWeaponKind.None, 0,
            "#DC2626", "#F59E0B", portal: true);

        Add("ichigo", "黑崎一护", "死神 BLEACH", "ichigo 一护 斩月 月牙天冲 无月",
            "月牙天冲", "卍解 · 天锁斩月！", "combo_slash_3", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.GreatSword, 1,
            "最后的月牙天冲 · 无月", "我自己化作月牙，斩断次元！", "skill_iaijutsu", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.InkSlash, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.GreatSword, 1,
            "#DC2626", "#18181B", portal: true, burn: true);

        Add("goku", "孙悟空", "龙珠", "goku 悟空 龟派气功 赛亚人",
            "界王拳 · 气功波", "哈啊——！", "skill_beam_charge", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.None, VfxSfxPreset.LaserBeam, VfxAtlasSprite.SoftGlow, VfxAtlasSprite.LightningArc, SummonWeaponKind.EnergyOrb, 0,
            "超级赛亚人 · 终极龟派气功", "龟——派——气——功——波！", "skill_beam_charge", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.BlackFlameBurn, VfxSfxPreset.LaserBeam, VfxAtlasSprite.SoftGlow, VfxAtlasSprite.LightningArc, SummonWeaponKind.EnergyOrb, 0,
            "#38BDF8", "#FACC15", burn: true);

        Add("misaka", "御坂美琴", "某科学的超电磁炮", "misaka 美琴 炮姐 超电磁炮",
            "砂铁之剑 · 电击鞭", "滋啦滋啦电醒你！", "combo_slash_1", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.StarSpark, SummonWeaponKind.Katana, 0,
            "超电磁炮（Railgun）", "你指尖跃动的电光，是我此生不灭的信仰！", "skill_coin_flick", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.LaserBeam, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SoftGlow, SummonWeaponKind.RailgunCoin, 0,
            "#F97316", "#38BDF8", burn: true);

        Add("lelouch", "鲁路修", "反叛的鲁路修", "lelouch 鲁路修 geass",
            "Geass · 绝对凝视", "鲁路修·V·布里塔尼亚在此命令！", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.SharinganEye, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "绝对命令 · 飞鸟赤瞳覆屏", "我将毁灭世界，并创造新的世界！", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.SharinganEye, VfxAtlasSprite.MagicCircle, SummonWeaponKind.None, 0,
            "#DC2626", "#9333EA", portal: true);

        Add("killua", "奇犽", "全职猎人", "killua 奇犽 神速 落雷",
            "落雷 · 雷掌", "速度太慢了哦！", "combo_slash_1", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.SoftGlow, SummonWeaponKind.None, 1,
            "神速 · 疾风迅雷电光斩", "神经反射超越光速！", "skill_iaijutsu", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.ThunderStrike, VfxAtlasSprite.LightningArc, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 1,
            "#38BDF8", "#E0F2FE");

        Add("sesshomaru", "杀生丸", "犬夜叉", "sesshomaru 杀生丸 冥道残月破",
            "毒华爪 · 苍光鞭", "碍事。", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.SoftGlow, SummonWeaponKind.Katana, 0,
            "天生牙 · 冥道残月破", "通往冥界的满月黑洞！", "skill_iaijutsu", VfxMacroArchetype.BlackHoleDevour, FileDestructionMode.BlackHoleSpaghetti, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.InkSlash, VfxAtlasSprite.StarSpark, SummonWeaponKind.Katana, 0,
            "#38BDF8", "#312E81", portal: true);

        Add("inuyasha", "犬夜叉", "犬夜叉", "inuyasha 犬夜叉 铁碎牙 风之伤",
            "散魂铁爪", "看招！铁碎牙！", "combo_slash_2", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.FbmSmokeFlame, SummonWeaponKind.GreatSword, 0,
            "铁碎牙 · 风之伤 爆流破", "黄金妖气旋风撕裂苍穹！", "combo_slash_3", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.FbmSmokeFlame, VfxAtlasSprite.InkSlash, SummonWeaponKind.GreatSword, 1,
            "#F59E0B", "#DC2626", burn: true);

        Add("gintoki", "坂田银时", "银魂", "gintoki 银时 银桑 洞爷湖",
            "糖分补给 · 洞爷湖直击", "喂喂，甜食能量不足了啊！", "combo_slash_1", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.GlassShatter, VfxAtlasSprite.InkSlash, VfxAtlasSprite.StarSpark, SummonWeaponKind.WoodenSword, 0,
            "白夜叉 · 洞爷湖木刀碎屏斩", "只要有我想保护的东西，剑就会挥下去！", "skill_iaijutsu", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.GlassCrack, SummonWeaponKind.WoodenSword, 1,
            "#38BDF8", "#F8FAFC");

        // --- 少女萌系 / 偶像 / 经典机甲异世界 (11) ---
        Add("miku", "初音未来", "VOCALOID", "miku 初音未来 葱绿 演唱会",
            "全息音符光波", "一起来唱歌吧♪", "dance_groove", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.MusicNote, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "世界第一公主殿下 · 全息音浪", "39 Thank You! 霓虹演唱会开启！", "dance_groove", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.KaitoCardSteal, VfxSfxPreset.MagicChime, VfxAtlasSprite.MusicNote, VfxAtlasSprite.GlitchPixel, SummonWeaponKind.None, 2,
            "#14B8A6", "#38BDF8", portal: true);

        Add("aihoshino", "星野爱", "我推的孩子", "aihoshino 星野爱 星星眼 偶像",
            "绝对闪耀 · 星星眼 Wink", "谎言也是极致的爱哦★", "wave_hello", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.StarSpark, VfxAtlasSprite.MusicNote, SummonWeaponKind.None, 0,
            "B小町传说 · 终极星光应援海", "最喜欢大家了！！★", "dance_groove", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.StarSpark, VfxAtlasSprite.SakuraPetal, SummonWeaponKind.None, 0,
            "#EC4899", "#A855F7", portal: true);

        Add("bocchi", "后藤一里", "孤独摇滚", "bocchi 波奇酱 后藤一里 故障",
            "社恐微颤 · 吉他拨弦", "呜哇哇哇请不要看我……", "sleepy_nod", VfxMacroArchetype.GlitchPixelCollapse, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.GlitchPixel, VfxAtlasSprite.MusicNote, SummonWeaponKind.None, 0,
            "社恐极限 · 3D 故障花屏像素崩坏！", "不行了要融化成赛博像素了啊啊啊！", "happy_jump", VfxMacroArchetype.GlitchPixelCollapse, FileDestructionMode.GravityRigidStack, VfxSfxPreset.GlassShatter, VfxAtlasSprite.GlitchPixel, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "#F472B6", "#38BDF8");

        Add("zerotwo", "02", "国家队", "zerotwo 02 darling",
            "赤红角冲刺", "Darling，一起飞吧！", "spin_hero", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.LaserBeam, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.InkSlash, SummonWeaponKind.FireSpear, 1,
            "鹤望兰 · 机甲光翼穿云破屏", "找到了，我的 Darling！", "skill_beam_charge", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.LaserBeam, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.SoftGlow, SummonWeaponKind.FireSpear, 1,
            "#EC4899", "#EF4444", burn: true);

        Add("rem", "蕾姆", "Re:从零开始", "rem 蕾姆 流星锤",
            "水系魔法 · 休玛冰刺", "蕾姆永远站在您这边。", "combo_slash_1", VfxMacroArchetype.FrostFreezeShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.IceShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.SoftGlow, SummonWeaponKind.GreatSword, 0,
            "鬼化解放 · 链锤碎屏一击", "从零开始，全力守护！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.GlassShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.GlassCrack, SummonWeaponKind.GreatSword, 0,
            "#38BDF8", "#EC4899");

        Add("emilia", "爱蜜莉雅", "Re:从零开始", "emilia 爱蜜莉雅 冰封",
            "冰晶花绽放", "帕克，拜托了！", "skill_staff_cast", VfxMacroArchetype.FrostFreezeShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.IceShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.MagicCircle, SummonWeaponKind.ArcaneStaff, 0,
            "绝对零度 · 永恒冰结花海碎屏", "万物归于晶莹的霜雪之中。", "skill_staff_cast", VfxMacroArchetype.FrostFreezeShatter, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.IceShatter, VfxAtlasSprite.IceShard, VfxAtlasSprite.StarSpark, SummonWeaponKind.ArcaneStaff, 0,
            "#A855F7", "#BAE6FD", portal: true);

        Add("asuna", "亚丝娜", "刀剑神域", "asuna 亚丝娜 闪光 圣母圣咏",
            "细剑 · 线性突刺", "闪光之名绝非虚传！", "combo_slash_1", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.StarSpark, VfxAtlasSprite.InkSlash, SummonWeaponKind.Katana, 1,
            "闪光奥义 · 圣母圣咏 十一连击", "星芒贯穿，疾光闪耀！", "skill_iaijutsu", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.StarSpark, VfxAtlasSprite.BladeShard, SummonWeaponKind.Katana, 1,
            "#F97316", "#BAE6FD");

        Add("chisato", "锦木千束", "莉可丽丝", "chisato 千束 莉可丽丝",
            "极速闪避 · 非致命速射", "想打中我可没那么容易哦！", "spin_hero", VfxMacroArchetype.MultiSlashFrenzy, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.StarSpark, SummonWeaponKind.RailgunCoin, 1,
            "Lycoris 王牌 · 弹道预测连射碎屏", "人生就是要开心冲刺呀！", "skill_coin_flick", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.GravityRigidStack, VfxSfxPreset.GlassShatter, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.StarSpark, SummonWeaponKind.RailgunCoin, 1,
            "#EF4444", "#FDE047");

        Add("mai", "樱岛麻衣", "青春猪头少年", "mai 樱岛麻衣 兔女郎",
            "青春期思念波", "不可以盯着我看太久哦。", "wave_hello", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 0,
            "思春期症候群 · 星夜幻影消失", "现在，你的眼里只有我了吧？", "spin_hero", VfxMacroArchetype.KaitoHeistIllusion, FileDestructionMode.KaitoCardSteal, VfxSfxPreset.MagicChime, VfxAtlasSprite.SakuraPetal, VfxAtlasSprite.StarSpark, SummonWeaponKind.None, 1,
            "#6366F1", "#F472B6", portal: true);

        Add("asuka", "明日香", "新世纪福音战士", "asuka 明日香 eva 二号机",
            "高振动粒子刀突刺", "你是笨蛋吗？！", "combo_slash_1", VfxMacroArchetype.DimensionScreenSplit, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.KatanaSlash, VfxAtlasSprite.InkSlash, VfxAtlasSprite.LightningArc, SummonWeaponKind.TwinKatanas, 1,
            "二号机兽化 · AT力场展开碎裂！", "全功率同步率突破！", "skill_heavy_punch", VfxMacroArchetype.VoronoiScreenShatter, FileDestructionMode.SliceAndEvaporate, VfxSfxPreset.BlackHoleBoom, VfxAtlasSprite.MagicCircle, VfxAtlasSprite.GlassCrack, SummonWeaponKind.TwinKatanas, 1,
            "#EF4444", "#F97316", portal: true, burn: true);

        Add("rei", "绫波丽", "新世纪福音战士", "rei 绫波丽 eva 零号机",
            "绝对领域 · AT 蓝波", "因为有羁绊。", "skill_domain", VfxMacroArchetype.DomainExpansionPortal, FileDestructionMode.None, VfxSfxPreset.MagicChime, VfxAtlasSprite.MagicCircle, VfxAtlasSprite.IceShard, SummonWeaponKind.FireSpear, 0,
            "零号机 · 朗基努斯之枪破屏", "你不会死，因为我会保护你。", "skill_beam_charge", VfxMacroArchetype.MegaPiercingBeam, FileDestructionMode.IceFreezeShatter, VfxSfxPreset.LaserBeam, VfxAtlasSprite.IceShard, VfxAtlasSprite.MagicCircle, SummonWeaponKind.FireSpear, 0,
            "#38BDF8", "#EF4444", portal: true);

        return list;
    }
}
