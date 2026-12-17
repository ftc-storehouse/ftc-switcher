using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher;

internal enum CommunityLookCategory
{
    All = 0,
    NakedEyeHalo = 1,
    DarkGeek = 2,
    CozyLight = 3,
    GuomanXianxia = 4,
    CuteCartoon = 5
}

internal sealed record CommunityLookEntry(
    string Id,
    string Title,
    string Subtitle,
    string Author,
    CommunityLookCategory Category,
    string[] Tags,
    string ThemePreset,
    string? CustomAccentHex,
    UiCornerStyle CornerStyle,
    string LookCode,
    bool IsRemote = false)
{
    private AvatarRecipe? _cachedRecipe;

    public bool TryResolveRecipe(out AvatarRecipe recipe)
    {
        if (_cachedRecipe is not null)
        {
            recipe = _cachedRecipe.Clone();
            return true;
        }

        if (AvatarCodeCodec.TryDecode(LookCode, out var decoded, out _) && decoded is not null)
        {
            decoded.BundledThemePreset = string.IsNullOrWhiteSpace(decoded.BundledThemePreset) ? ThemePreset : decoded.BundledThemePreset;
            decoded.BundledCustomAccentHex ??= CustomAccentHex;
            decoded.BundledCornerStyle ??= CornerStyle;
            _cachedRecipe = decoded;
            recipe = decoded.Clone();
            return true;
        }

        recipe = new AvatarRecipe();
        return false;
    }
}

/// <summary>
/// Zero-backend "社区精选 / 一键抄作业" catalog:
/// 24 curated high-aesthetic complete desktop setups (3D Apex Divine Halo companion + theme + accent + corner style)
/// encoded as backwards-compatible FTC1: Look Codes, with silent GitHub raw JSON refresh and local cache fallback.
/// </summary>
internal static class CommunityLooksCatalog
{
    public const string RemoteCatalogUrl = "https://raw.githubusercontent.com/ftc-storehouse/ftc-switcher/main/docs/community-looks.json";

    public static readonly (CommunityLookCategory Category, string Label)[] Categories =
    [
        (CommunityLookCategory.All, "全部精选"),
        (CommunityLookCategory.NakedEyeHalo, "裸眼3D神环"),
        (CommunityLookCategory.DarkGeek, "暗黑极客"),
        (CommunityLookCategory.CozyLight, "治愈浅色"),
        (CommunityLookCategory.GuomanXianxia, "国漫仙侠"),
        (CommunityLookCategory.CuteCartoon, "卡通萌宠")
    ];

    private static readonly Lazy<IReadOnlyList<CommunityLookEntry>> LazyBuiltins = new(BuildCuratedEntries);
    private static readonly object SyncGate = new();
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static List<CommunityLookEntry>? _remoteAdditions;

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FTC-Switcher/3.3 (CommunityLooks)");
        return c;
    }

    public static IReadOnlyList<CommunityLookEntry> BuiltinEntries => LazyBuiltins.Value;

    public static IReadOnlyList<CommunityLookEntry> GetEntries(CommunityLookCategory category = CommunityLookCategory.All, string? appDataOverride = null)
    {
        EnsureDiskCacheLoaded(appDataOverride);
        List<CommunityLookEntry> merged;
        lock (SyncGate)
        {
            merged = new List<CommunityLookEntry>(BuiltinEntries.Count + (_remoteAdditions?.Count ?? 0));
            if (_remoteAdditions is { Count: > 0 }) merged.AddRange(_remoteAdditions);
            var seen = new HashSet<string>(merged.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var b in BuiltinEntries)
                if (seen.Add(b.Id)) merged.Add(b);
        }

        if (category == CommunityLookCategory.All) return merged;
        return merged.Where(e =>
            e.Category == category
            || (category == CommunityLookCategory.NakedEyeHalo && e.Tags.Any(t => t.Contains("裸眼3D", StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }

    public static async Task<(bool Success, int RemoteCount, string Message)> TryRefreshRemoteAsync(string? appDataOverride = null, CancellationToken ct = default)
    {
        try
        {
            using var resp = await SharedHttp.GetAsync(RemoteCatalogUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, 0, $"社区仓库暂不可达（HTTP {(int)resp.StatusCode}），已展示内置 {BuiltinEntries.Count} 套精选");

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseRemoteCatalogJson(json);
            if (parsed.Count == 0)
                return (true, 0, $"社区配置已是最新（内置 {BuiltinEntries.Count} 套精选）");

            lock (SyncGate) _remoteAdditions = parsed;
            TryWriteDiskCache(json, appDataOverride);
            return (true, parsed.Count, $"✓ 已同步社区精选（远程 {parsed.Count} 套 + 内置 {BuiltinEntries.Count} 套）");
        }
        catch (OperationCanceledException)
        {
            return (false, 0, "已取消社区同步");
        }
        catch
        {
            return (false, 0, $"离线模式：已加载全部 {BuiltinEntries.Count} 套本地精选搭配");
        }
    }

    public static string BuildSubmissionJsonSnippet(AvatarRecipe recipe, SwitcherSettings settings)
    {
        var bundled = recipe.Clone();
        bundled.BundledThemePreset = settings.UiThemePreset;
        bundled.BundledCustomAccentHex = settings.UiCustomAccentHex;
        bundled.BundledCornerStyle = settings.CornerStyle;
        var code = AvatarCodeCodec.Encode(bundled);
        var dto = new RemoteLookDto
        {
            Id = $"user-{DateTime.UtcNow:yyyyMMddHHmmss}",
            Title = string.IsNullOrWhiteSpace(bundled.Name) ? "我的专属 3D 搭配" : $"{bundled.Name} · 自定义搭配",
            Subtitle = $"{ResolveThemeDisplayName(settings.UiThemePreset)} · {(bundled.IsAnimePortrait ? "裸眼3D神环" : "卡通捏脸")}",
            Author = "@社区创作者",
            Category = bundled.IsAnimePortrait ? "naked_eye_halo" : "cute_cartoon",
            Tags = bundled.IsAnimePortrait ? ["裸眼3D", ResolveThemeDisplayName(settings.UiThemePreset)] : ["卡通捏脸", ResolveThemeDisplayName(settings.UiThemePreset)],
            ThemePreset = settings.UiThemePreset,
            CustomAccentHex = settings.UiCustomAccentHex,
            CornerStyle = settings.CornerStyle.ToString(),
            LookCode = code
        };
        return JsonSerializer.Serialize(dto, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
    }

    public static string ExportBuiltinCatalogJson()
    {
        var doc = new RemoteCatalogDocument
        {
            Version = 1,
            Looks = BuiltinEntries.Select(e => new RemoteLookDto
            {
                Id = e.Id,
                Title = e.Title,
                Subtitle = e.Subtitle,
                Author = e.Author,
                Category = e.Category switch
                {
                    CommunityLookCategory.DarkGeek => "dark_geek",
                    CommunityLookCategory.CozyLight => "cozy_light",
                    CommunityLookCategory.GuomanXianxia => "guoman_xianxia",
                    CommunityLookCategory.CuteCartoon => "cute_cartoon",
                    _ => "naked_eye_halo"
                },
                Tags = e.Tags,
                ThemePreset = e.ThemePreset,
                CustomAccentHex = e.CustomAccentHex,
                CornerStyle = e.CornerStyle.ToString(),
                LookCode = e.LookCode
            }).ToList()
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
    }

    internal static List<CommunityLookEntry> ParseRemoteCatalogJson(string json)
    {
        var result = new List<CommunityLookEntry>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var root = JsonSerializer.Deserialize<RemoteCatalogDocument>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (root?.Looks is null) return result;
            foreach (var item in root.Looks)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.LookCode))
                    continue;
                if (!AvatarCodeCodec.TryDecode(item.LookCode, out _, out _)) continue;
                var corner = Enum.TryParse<UiCornerStyle>(item.CornerStyle, ignoreCase: true, out var cs) ? cs : UiCornerStyle.CuteRound;
                result.Add(new CommunityLookEntry(
                    item.Id.Trim(),
                    item.Title.Trim(),
                    string.IsNullOrWhiteSpace(item.Subtitle) ? "社区投稿精选" : item.Subtitle.Trim(),
                    string.IsNullOrWhiteSpace(item.Author) ? "@社区创作者" : item.Author.Trim(),
                    ParseCategory(item.Category),
                    item.Tags is { Length: > 0 } ? item.Tags.Take(3).ToArray() : ["社区精选"],
                    string.IsNullOrWhiteSpace(item.ThemePreset) ? "cloud_cream" : item.ThemePreset.Trim(),
                    string.IsNullOrWhiteSpace(item.CustomAccentHex) ? null : item.CustomAccentHex.Trim(),
                    corner,
                    item.LookCode.Trim(),
                    IsRemote: true));
            }
        }
        catch { }
        return result;
    }

    public static string ResolveThemeDisplayName(string? presetId)
    {
        var hit = SwitcherPalette.Presets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        return hit?.DisplayName ?? "奶霜晴空";
    }

    public static SwitcherPalette ResolvePreviewPalette(CommunityLookEntry entry)
    {
        var basePal = SwitcherPalette.Presets.FirstOrDefault(p => string.Equals(p.Id, entry.ThemePreset, StringComparison.OrdinalIgnoreCase))?.Palette
            ?? SwitcherPalette.CloudCream;
        if (!string.IsNullOrWhiteSpace(entry.CustomAccentHex) && SwitcherPalette.TryParseHexColor(entry.CustomAccentHex, out var c))
            return basePal.WithCustomAccent(c);
        return basePal;
    }

    private static void EnsureDiskCacheLoaded(string? appDataOverride)
    {
        lock (SyncGate)
        {
            if (_remoteAdditions is not null) return;
            _remoteAdditions = [];
            try
            {
                var path = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cache", "community-looks-cache.json");
                if (!File.Exists(path)) return;
                var json = File.ReadAllText(path);
                _remoteAdditions = ParseRemoteCatalogJson(json);
            }
            catch { }
        }
    }

    private static void TryWriteDiskCache(string json, string? appDataOverride)
    {
        try
        {
            var dir = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cache");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "community-looks-cache.json"), json);
        }
        catch { }
    }

    private static CommunityLookCategory ParseCategory(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "naked_eye_halo" or "halo" or "3d" => CommunityLookCategory.NakedEyeHalo,
        "dark_geek" or "dark" => CommunityLookCategory.DarkGeek,
        "cozy_light" or "light" => CommunityLookCategory.CozyLight,
        "guoman_xianxia" or "guoman" => CommunityLookCategory.GuomanXianxia,
        "cute_cartoon" or "cartoon" => CommunityLookCategory.CuteCartoon,
        _ => CommunityLookCategory.NakedEyeHalo
    };

    private static IReadOnlyList<CommunityLookEntry> BuildCuratedEntries()
    {
        var list = new List<CommunityLookEntry>(24);

        void AddPortrait(string id, string portraitId, string title, string subtitle, string author, CommunityLookCategory cat, string[] tags, string themePreset, string accentHex, UiCornerStyle corner, AvatarPortrait3DStyle style = AvatarPortrait3DStyle.NakedEyeHalo3D, int depth = 92)
        {
            if (!AnimePortraitLibrary.TryGetBuiltinEntry(portraitId, out var entry)) return;
            var r = AnimePortraitLibrary.CreateRecipeFromBuiltin(entry);
            r.Portrait3DStyle = style;
            r.Portrait3DDepth = depth;
            r.RingHex = accentHex;
            r.BundledThemePreset = themePreset;
            r.BundledCustomAccentHex = accentHex;
            r.BundledCornerStyle = corner;
            r.ShowQuotaChip = true;
            var code = AvatarCodeCodec.Encode(r);
            list.Add(new CommunityLookEntry(id, title, subtitle, author, cat, tags, themePreset, accentHex, corner, code));
        }

        void AddCartoon(string id, string presetName, string title, string subtitle, string author, CommunityLookCategory cat, string[] tags, string themePreset, string accentHex, UiCornerStyle corner)
        {
            var preset = AvatarPresets.All.FirstOrDefault(p => string.Equals(p.Name, presetName, StringComparison.Ordinal))
                ?? AvatarPresets.All[0];
            var r = preset.Clone();
            r.RingHex = accentHex;
            r.BundledThemePreset = themePreset;
            r.BundledCustomAccentHex = accentHex;
            r.BundledCornerStyle = corner;
            r.ShowQuotaChip = true;
            var code = AvatarCodeCodec.Encode(r);
            list.Add(new CommunityLookEntry(id, title, subtitle, author, cat, tags, themePreset, accentHex, corner, code));
        }

        // 24 curated complete setups
        AddPortrait("gojo-sky-halo", "gojo", "苍蓝六眼 · 晴空神环", "五条悟 · 奶霜晴空 · 裸眼3D", "@FTC精选", CommunityLookCategory.NakedEyeHalo, ["裸眼3D", "高对比晴空"], "cloud_cream", "#0EA5E9", UiCornerStyle.CuteRound);
        AddPortrait("sukuna-obsidian-crimson", "sukuna", "诅咒之王 · 曜石绯红", "两面宿傩 · 曜石极光 · 暗黑神环", "@暗黑工坊", CommunityLookCategory.DarkGeek, ["裸眼3D", "曜石暗黑"], "obsidian_aurora", "#EF4444", UiCornerStyle.Crisp);
        AddPortrait("frieren-taro-arcane", "frieren", "星雾魔导 · 精灵神环", "芙莉莲 · 香芋星雾 · 优雅淡紫", "@魔法使者", CommunityLookCategory.CozyLight, ["裸眼3D", "香芋治愈"], "taro_mist", "#8B5CF6", UiCornerStyle.CuteRound);
        AddPortrait("nezha2-flame-obsidian", "nezha2", "魔童闹海 · 烈焰暗金", "哪吒 · 曜石极光 · 国漫神环", "@国漫顶流", CommunityLookCategory.GuomanXianxia, ["裸眼3D", "国漫燃系"], "obsidian_aurora", "#F97316", UiCornerStyle.Refined);
        AddPortrait("aobing-ice-porcelain", "aobing", "灵珠冰龙 · 晴雪冰蓝", "敖丙 · 奶霜晴空 · 冰晶神环", "@国漫顶流", CommunityLookCategory.GuomanXianxia, ["裸眼3D", "清透冰蓝"], "cloud_cream", "#38BDF8", UiCornerStyle.CuteRound);
        AddPortrait("anya-sakura-mochi", "anya", "优雅读心 · 樱花布丁", "阿尼亚 · 樱花布丁 · 甜感粉白", "@萌系工坊", CommunityLookCategory.CozyLight, ["裸眼3D", "樱花粉甜"], "sakura_mochi", "#F472B6", UiCornerStyle.CuteRound);
        AddPortrait("miku-cyber-teal", "miku", "电子歌姬 · 赛博苍翠", "初音未来 · 曜石极光 · 霓虹青", "@极客桌搭", CommunityLookCategory.DarkGeek, ["裸眼3D", "赛博霓虹"], "obsidian_aurora", "#14B8A6", UiCornerStyle.Refined);
        AddPortrait("tanjiro-matcha-blaze", "tanjiro", "日轮呼吸 · 抹茶拿铁", "灶门炭治郎 · 护眼抹茶 · 翡翠光环", "@护眼桌搭", CommunityLookCategory.CozyLight, ["裸眼3D", "护眼抹茶"], "matcha_latte", "#10B981", UiCornerStyle.Refined);
        AddPortrait("nezuko-sakura-bamboo", "nezuko", "樱华竹筒 · 温柔和风", "灶门祢豆子 · 樱花布丁 · 粉樱环", "@和风美学", CommunityLookCategory.CozyLight, ["裸眼3D", "樱花治愈"], "sakura_mochi", "#EC4899", UiCornerStyle.CuteRound);
        AddPortrait("levi-matcha-minimal", "levi", "自由之翼 · 极简兵长", "利威尔 · 抹茶拿铁 · 利落锐角", "@极简控", CommunityLookCategory.NakedEyeHalo, ["裸眼3D", "极简护眼"], "matcha_latte", "#15803D", UiCornerStyle.Crisp);
        AddPortrait("itachi-midnight-sharingan", "itachi", "万花筒月读 · 星夜深靛", "宇智波鼬 · 星夜蓝莓 · 绯红瞳", "@晓组织", CommunityLookCategory.DarkGeek, ["裸眼3D", "深靛暗夜"], "midnight_berry", "#E11D48", UiCornerStyle.Crisp);
        AddPortrait("luffy-sun-cream", "luffy", "草帽海贼王 · 暖阳晴空", "蒙奇·D·路飞 · 奶霜晴空 · 炽红环", "@热血少年", CommunityLookCategory.NakedEyeHalo, ["裸眼3D", "活力红白"], "cloud_cream", "#EF4444", UiCornerStyle.CuteRound);
        AddPortrait("zoro-emerald-blade", "zoro", "三刀流极客 · 曜石翡翠", "罗罗诺亚·索隆 · 曜石极光 · 剑意绿", "@代码剑士", CommunityLookCategory.DarkGeek, ["裸眼3D", "翡翠暗黑"], "obsidian_aurora", "#10B981", UiCornerStyle.Crisp);
        AddPortrait("killua-lightning-aurora", "killua", "神速雷鸣 · 冰蓝极光", "奇犽 · 曜石极光 · 雷电神环", "@高刷党", CommunityLookCategory.DarkGeek, ["裸眼3D", "电光冰蓝"], "obsidian_aurora", "#38BDF8", UiCornerStyle.Crisp);
        AddPortrait("aihoshino-midnight-idol", "aihoshino", "星夜舞台 · 双星偶像", "星野爱 · 星夜蓝莓 · 霓虹洋红", "@舞台光效", CommunityLookCategory.DarkGeek, ["裸眼3D", "星夜霓虹"], "midnight_berry", "#EC4899", UiCornerStyle.CuteRound);
        AddPortrait("bocchi-sakura-guitar", "bocchi", "社恐吉他手 · 粉白摇滚", "后藤一里 · 樱花布丁 · 软萌圆角", "@摇滚少女", CommunityLookCategory.CozyLight, ["裸眼3D", "甜系圆角"], "sakura_mochi", "#F472B6", UiCornerStyle.CuteRound);
        AddPortrait("wuxian-obsidian-guofeng", "wuxian", "夷陵老祖 · 玄墨赤红", "魏无羡 · 曜石极光 · 水墨神环", "@仙侠古风", CommunityLookCategory.GuomanXianxia, ["裸眼3D", "玄墨国风"], "obsidian_aurora", "#DC2626", UiCornerStyle.Refined);
        AddPortrait("wangji-cloud-xianxia", "wangji", "含光晴雪 · 姑苏白瓷", "蓝忘机 · 奶霜晴空 · 青瓷雅蓝", "@仙侠古风", CommunityLookCategory.GuomanXianxia, ["裸眼3D", "清雅仙气"], "cloud_cream", "#0284C7", UiCornerStyle.CuteRound);
        AddPortrait("wangye-matcha-bagua", "wangye", "风后奇门 · 抹茶道长", "王也 · 抹茶拿铁 · 碧玉太极", "@国漫顶流", CommunityLookCategory.GuomanXianxia, ["裸眼3D", "武当茶绿"], "matcha_latte", "#0D9488", UiCornerStyle.Refined);
        AddPortrait("lelouch-midnight-geass", "lelouch", "Geass 魔王 · 紫金星夜", "鲁路修 · 星夜蓝莓 · 帝王紫环", "@经典神作", CommunityLookCategory.DarkGeek, ["裸眼3D", "紫金星夜"], "midnight_berry", "#9333EA", UiCornerStyle.Crisp);
        AddPortrait("kaitokid-porcelain-prism", "kaitokid", "月光怪盗 · 钻石瓷白", "怪盗基德 · 奶霜晴空 · 钴蓝棱镜", "@经典回忆", CommunityLookCategory.CozyLight, ["裸眼3D", "绅士浅蓝"], "cloud_cream", "#2563EB", UiCornerStyle.Refined);
        AddCartoon("cartoon-mochi-cat-cream", "奶油麻薯猫", "奶油麻薯猫 · 奶霜桌搭", "萌宠卡通 · 奶霜晴空 · 软萌圆角", "@萌宠控", CommunityLookCategory.CuteCartoon, ["卡通萌宠", "清爽百搭"], "cloud_cream", "#38BDF8", UiCornerStyle.CuteRound);
        AddCartoon("cartoon-sakura-bunny", "樱花软糖兔", "樱花软糖兔 · 甜感粉白", "软糖双马尾 · 樱花布丁 · 软萌风", "@甜妹桌搭", CommunityLookCategory.CuteCartoon, ["卡通萌宠", "樱花粉"], "sakura_mochi", "#EC4899", UiCornerStyle.CuteRound);
        AddCartoon("cartoon-cyber-geek-dark", "赛博霓虹极客", "赛博霓虹极客 · 曜石电光", "机能耳机 · 曜石极光 · 赛博青", "@黑客极客", CommunityLookCategory.CuteCartoon, ["卡通极客", "暗黑电光"], "obsidian_aurora", "#06B6D4", UiCornerStyle.Crisp);

        return list;
    }

    private sealed class RemoteCatalogDocument
    {
        public int Version { get; set; } = 1;
        public List<RemoteLookDto>? Looks { get; set; }
    }

    private sealed class RemoteLookDto
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string Author { get; set; } = "";
        public string Category { get; set; } = "";
        public string[]? Tags { get; set; }
        public string ThemePreset { get; set; } = "cloud_cream";
        public string? CustomAccentHex { get; set; }
        public string CornerStyle { get; set; } = "CuteRound";
        public string LookCode { get; set; } = "";
    }
}
