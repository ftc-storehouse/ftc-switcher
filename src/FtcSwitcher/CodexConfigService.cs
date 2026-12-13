using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal enum CodexModeKind { ChatGptAccount = 0, CustomGateway = 1 }

internal sealed record ModelProviderDefinition(string Id, string DisplayName, string? BaseUrl, string? WireApi, string? EnvKey);

internal sealed record CodexConfigSnapshot(
    string CodexHome, string ConfigPath, bool ConfigExists, CodexModeKind ActiveMode,
    string? ActiveProviderId, string? ActiveModel, string? ReasoningEffort,
    IReadOnlyList<ModelProviderDefinition> CustomProviders)
{
    public string ActiveModeKey => ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(ActiveProviderId)
        ? ActiveProviderId : SwitcherSettings.ChatGptModeKey;

    public ModelProviderDefinition? GetActiveProvider() =>
        ActiveMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(ActiveProviderId)
            ? CustomProviders.FirstOrDefault(p => p.Id.Equals(ActiveProviderId, StringComparison.OrdinalIgnoreCase)) : null;
}

internal sealed record ConfigSwitchOutcome(bool Success, string Message, CodexConfigSnapshot Snapshot, string? BackupPath = null);

internal sealed class GatewayConfigStash
{
    public List<string> RootGatewayLines { get; set; } = [];
    public Dictionary<string, List<string>> ProviderBlocks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ProviderOrder { get; set; } = [];
}

internal static class CodexConfigService
{
    private static readonly HashSet<string> GatewayOnlyRootKeys = new(StringComparer.Ordinal) { "disable_response_storage", "model_context_window", "model_auto_compact_token_limit", "model_catalog_json" };
    private static readonly Regex KeyValueLineRegex = new(@"^(?<indent>\s*)(?<key>[A-Za-z0-9_-]+)\s*=\s*(?<rest>.+)$", RegexOptions.Compiled);
    private static readonly Regex SectionHeaderRegex = new(@"^\s*\[(?:\[(?<arrayTable>[^\[\]]+)\]|(?<table>[^\[\]]+))\]\s*(?:#.*)?$", RegexOptions.Compiled);
    private static readonly ConcurrentDictionary<string, (long Ticks, long Len, GatewayConfigStash Stash)> StashCache = new(StringComparer.OrdinalIgnoreCase);

    public static string ResolveCodexHome(string? overrideHome = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideHome)) return ExpandPath(overrideHome);
        if (Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } envHome && !string.IsNullOrWhiteSpace(envHome)) return ExpandPath(envHome);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    public static string GetGatewayStashPath(string? appDataRootOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRootOverride), "vault", "gateway-stash.json");

    public static CodexConfigSnapshot ReadSnapshot(string? codexHomeOverride = null, string? appDataRootOverride = null)
    {
        var codexHome = ResolveCodexHome(codexHomeOverride);
        var configPath = Path.Combine(codexHome, "config.toml");
        var stash = LoadGatewayStash(appDataRootOverride);
        if (!File.Exists(configPath))
            return new(codexHome, configPath, false, CodexModeKind.ChatGptAccount, null, null, null, ParseProvidersFromStash(stash));
        return ParseSnapshot(codexHome, configPath, AtomicIo.ReadTextShared(configPath), stash);
    }

    internal static CodexConfigSnapshot ParseSnapshot(string codexHome, string configPath, string rawText, GatewayConfigStash? stash = null)
    {
        var lines = SplitLines(rawText, out _);
        var firstSec = FindFirstSectionHeader(lines);
        var rootEnd = firstSec >= 0 ? firstSec : lines.Count;
        string? model = null, provider = null, effort = null;
        for (var i = 0; i < rootEnd; i++)
        {
            if (!TryParseKeyString(lines[i], out var k, out var v)) continue;
            if (k == "model") model = v;
            else if (k == "model_provider") provider = v;
            else if (k == "model_reasoning_effort") effort = v;
        }

        var providers = ParseModelProviders(lines, firstSec).ToList();
        if (stash is not null)
            foreach (var sp in ParseProvidersFromStash(stash))
                if (!providers.Any(p => p.Id.Equals(sp.Id, StringComparison.OrdinalIgnoreCase))) providers.Add(sp);

        var isCustom = !string.IsNullOrWhiteSpace(provider) && !provider.Equals("openai", StringComparison.OrdinalIgnoreCase);
        return new(codexHome, configPath, true, isCustom ? CodexModeKind.CustomGateway : CodexModeKind.ChatGptAccount, isCustom ? provider : null, model, effort, providers);
    }

    public static ConfigSwitchOutcome SwitchMode(
        CodexModeKind targetMode, string? targetProviderId, SwitcherSettings settings,
        string? codexHomeOverride = null, string? appDataRootOverride = null,
        bool validateWithCodexCli = false, bool isolateGatewayBlocksInAccountMode = true)
    {
        var codexHome = ResolveCodexHome(codexHomeOverride);
        Directory.CreateDirectory(codexHome);
        var configPath = Path.Combine(codexHome, "config.toml");
        var hadOriginal = File.Exists(configPath);
        var originalText = hadOriginal ? AtomicIo.ReadTextShared(configPath) : string.Empty;
        var stash = LoadGatewayStash(appDataRootOverride);
        var before = ParseSnapshot(codexHome, configPath, originalText, stash);

        if (targetMode == CodexModeKind.CustomGateway)
        {
            if (string.IsNullOrWhiteSpace(targetProviderId)) return new(false, "未指定要切换的自定义网关 ID。", before);
            targetProviderId = targetProviderId.Trim();
            if (before.CustomProviders.Count > 0 && !before.CustomProviders.Any(p => p.Id.Equals(targetProviderId, StringComparison.OrdinalIgnoreCase)))
                return new(false, $"config.toml 及缓存中未找到 [model_providers.{targetProviderId}] 配置段。", before);
        }

        settings.RememberModel(before.ActiveModeKey, before.ActiveModel);
        var remembered = settings.GetRememberedModel(targetMode == CodexModeKind.CustomGateway ? targetProviderId! : SwitcherSettings.ChatGptModeKey);

        string updated;
        if (isolateGatewayBlocksInAccountMode)
        {
            updated = ApplyFullModeTransition(originalText, targetMode, targetProviderId, remembered, stash, codexHome, out var stashMod);
            if (stashMod) SaveGatewayStash(stash, appDataRootOverride);
        }
        else updated = ApplyRootConfigEdits(originalText, targetMode, targetProviderId, remembered);

        string? backupPath = hadOriginal ? WriteBackupCopy(originalText, appDataRootOverride) : null;
        try { AtomicIo.WriteText(configPath, updated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"写入 config.toml 失败：{ex.Message}", before, backupPath); }

        if (validateWithCodexCli && !TryValidateStartupConfig(codexHome, out var valErr))
        {
            try { if (hadOriginal) AtomicIo.WriteText(configPath, originalText); else if (File.Exists(configPath)) File.Delete(configPath); } catch { }
            return new(false, $"Codex 配置语法校验未通过，已自动回滚：{valErr}", before, backupPath);
        }

        if (targetMode == CodexModeKind.CustomGateway && !string.IsNullOrWhiteSpace(targetProviderId)) settings.PreferredGatewayProviderId = targetProviderId;
        var after = ParseSnapshot(codexHome, configPath, updated, stash);
        settings.RememberModel(after.ActiveModeKey, after.ActiveModel);
        settings.TrySave(appDataRootOverride);
        return new(true, $"已切换到 {(targetMode == CodexModeKind.CustomGateway ? $"自定义网关 ({targetProviderId})" : "ChatGPT 登录账号")}。", after, backupPath);
    }

    internal static string ApplyFullModeTransition(string rawText, CodexModeKind targetMode, string? targetProviderId, string? targetModel, GatewayConfigStash stash, string? codexHome, out bool stashModified)
    {
        stashModified = false;
        if (targetMode == CodexModeKind.ChatGptAccount)
            return ApplyRootConfigEdits(StripAndStashGatewaySections(rawText, stash, out stashModified), CodexModeKind.ChatGptAccount, null, targetModel);

        var restored = RestoreStashedGatewaySections(rawText, stash, codexHome);
        var clone = CloneStash(stash);
        _ = StripAndStashGatewaySections(restored, clone, out stashModified);
        if (stashModified) { stash.RootGatewayLines = clone.RootGatewayLines; stash.ProviderOrder = clone.ProviderOrder; stash.ProviderBlocks = clone.ProviderBlocks; }
        return ApplyRootConfigEdits(restored, CodexModeKind.CustomGateway, targetProviderId, targetModel);
    }

    private static string StripAndStashGatewaySections(string rawText, GatewayConfigStash stash, out bool stashModified)
    {
        stashModified = false;
        var lines = SplitLines(rawText, out var nl);
        if (lines.Count == 0 || (lines.Count == 1 && lines[0].Length == 0)) return rawText;

        var firstSec = FindFirstSectionHeader(lines);
        var rootEnd = firstSec >= 0 ? firstSec : lines.Count;
        var kept = new List<string>(lines.Count);
        var harvestedRoot = new List<string>();
        for (var i = 0; i < rootEnd; i++)
        {
            if (TryMatchRootKey(lines[i], out var k, out _) && GatewayOnlyRootKeys.Contains(k)) harvestedRoot.Add(lines[i]);
            else kept.Add(lines[i]);
        }

        if (harvestedRoot.Count > 0)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var l in stash.RootGatewayLines.Concat(harvestedRoot))
                if (TryMatchRootKey(l, out var k, out _)) { if (!map.ContainsKey(k)) order.Add(k); map[k] = l; }
            stash.RootGatewayLines = order.Select(k => map[k]).ToList();
            stashModified = true;
        }

        if (firstSec >= 0)
        {
            var sections = SplitSectionBlocks(lines, firstSec);
            var seenProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sec in sections)
            {
                if (!TryExtractProviderRootId(sec.TableName, out var pid)) { kept.AddRange(sec.Lines); continue; }
                stashModified = true;
                if (!seenProviders.Add(pid)) continue;
                if (!stash.ProviderBlocks.ContainsKey(pid)) stash.ProviderOrder.Add(pid);
                var combined = new List<string>();
                foreach (var b in sections)
                {
                    if (!TryExtractProviderRootId(b.TableName, out var bid) || !bid.Equals(pid, StringComparison.OrdinalIgnoreCase)) continue;
                    var end = b.Lines.Count; while (end > 0 && string.IsNullOrWhiteSpace(b.Lines[end - 1])) end--;
                    if (combined.Count > 0) combined.Add("");
                    combined.AddRange(b.Lines.GetRange(0, end));
                }
                stash.ProviderBlocks[pid] = combined;
            }
        }

        var joined = string.Join(nl, kept);
        if (rawText.EndsWith('\n') && joined.Length > 0 && !joined.EndsWith(nl, StringComparison.Ordinal)) joined += nl;
        return joined;
    }

    private static string RestoreStashedGatewaySections(string rawText, GatewayConfigStash stash, string? codexHome)
    {
        if (stash.RootGatewayLines.Count == 0 && stash.ProviderBlocks.Count == 0) return rawText;
        var lines = SplitLines(rawText, out var nl);
        if (lines.Count == 1 && lines[0].Length == 0) lines.Clear();
        var firstSec = FindFirstSectionHeader(lines);
        var rootEnd = firstSec >= 0 ? firstSec : lines.Count;

        var presentKeys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rootEnd; i++) if (TryMatchRootKey(lines[i], out var k, out _)) presentKeys.Add(k);

        var insertPos = rootEnd;
        while (insertPos > 0 && string.IsNullOrWhiteSpace(lines[insertPos - 1])) insertPos--;
        var inserted = 0;
        foreach (var line in stash.RootGatewayLines)
        {
            if (!TryMatchRootKey(line, out var k, out _) || presentKeys.Contains(k)) continue;
            if (k == "model_catalog_json" && !string.IsNullOrWhiteSpace(codexHome) && TryParseKeyString(line, out _, out var catPath) && !string.IsNullOrWhiteSpace(catPath))
                if (!File.Exists(Path.IsPathRooted(catPath) ? catPath : Path.Combine(codexHome, catPath))) continue;
            lines.Insert(insertPos + inserted++, line);
        }
        if (inserted > 0 && firstSec >= 0) { firstSec += inserted; if (insertPos + inserted == firstSec) { lines.Insert(firstSec++, ""); } }

        var existingProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (firstSec >= 0) foreach (var s in SplitSectionBlocks(lines, firstSec)) if (TryExtractProviderRootId(s.TableName, out var pid)) existingProviders.Add(pid);
        foreach (var pid in stash.ProviderOrder.Concat(stash.ProviderBlocks.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (existingProviders.Contains(pid) || !stash.ProviderBlocks.TryGetValue(pid, out var blk) || blk.Count == 0) continue;
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
            lines.AddRange(blk);
        }

        var res = string.Join(nl, lines);
        if ((rawText.EndsWith('\n') || rawText.Length == 0) && res.Length > 0 && !res.EndsWith(nl, StringComparison.Ordinal)) res += nl;
        return res;
    }

    internal static string ApplyRootConfigEdits(string rawText, CodexModeKind targetMode, string? targetProviderId, string? targetModel)
    {
        var lines = SplitLines(rawText, out var nl);
        if (lines.Count == 1 && lines[0].Length == 0) lines.Clear();
        var firstSec = FindFirstSectionHeader(lines);
        var rootEnd = firstSec >= 0 ? firstSec : lines.Count;
        int modelIdx = -1, provIdx = -1, forcedIdx = -1;

        for (var i = 0; i < rootEnd; i++)
        {
            if (!TryMatchRootKey(lines[i], out var k, out _)) continue;
            if (k == "model" && modelIdx < 0) modelIdx = i;
            else if (k == "model_provider" && provIdx < 0) provIdx = i;
            else if (k == "forced_login_method" && forcedIdx < 0) forcedIdx = i;
        }

        if (!string.IsNullOrWhiteSpace(targetModel))
        {
            var fmt = $"model = \"{EscapeToml(targetModel)}\"";
            if (modelIdx >= 0) lines[modelIdx] = ReplaceKeepingComment(lines[modelIdx], "model", fmt);
            else { lines.Insert(0, fmt); rootEnd++; if (firstSec >= 0) firstSec++; if (provIdx >= 0) provIdx++; if (forcedIdx >= 0) forcedIdx++; modelIdx = 0; }
        }

        if (targetMode == CodexModeKind.CustomGateway)
        {
            var fmt = $"model_provider = \"{EscapeToml(targetProviderId ?? "")}\"";
            if (provIdx >= 0) lines[provIdx] = ReplaceKeepingComment(lines[provIdx], "model_provider", fmt);
            else { var ins = modelIdx >= 0 ? modelIdx + 1 : 0; lines.Insert(ins, fmt); if (firstSec >= 0 && ins == firstSec) lines.Insert(ins + 1, ""); }
        }
        else
        {
            var rm = new List<int>(2);
            if (provIdx >= 0) rm.Add(provIdx);
            if (forcedIdx >= 0 && TryParseKeyString(lines[forcedIdx], out _, out var fv) && fv.Equals("api", StringComparison.OrdinalIgnoreCase)) rm.Add(forcedIdx);
            foreach (var idx in rm.OrderByDescending(x => x)) lines.RemoveAt(idx);
        }

        if (lines.Count == 0) return string.Empty;
        var res = string.Join(nl, lines);
        if ((rawText.EndsWith('\n') || rawText.Length == 0) && !res.EndsWith(nl, StringComparison.Ordinal)) res += nl;
        return res;
    }

    private sealed record SectionBlock(string TableName, List<string> Lines);

    private static List<SectionBlock> SplitSectionBlocks(List<string> lines, int firstSec)
    {
        var blocks = new List<SectionBlock>();
        if (firstSec < 0 || firstSec >= lines.Count) return blocks;
        int depth = 0; bool mlBasic = false, mlLit = false;
        string? curTable = null; List<string> curLines = [];
        for (var i = firstSec; i < lines.Count; i++)
        {
            var l = lines[i];
            if (depth == 0 && !mlBasic && !mlLit && SectionHeaderRegex.Match(l) is { Success: true } m)
            {
                if (curTable is not null) blocks.Add(new(curTable, curLines));
                curTable = (m.Groups["table"].Success ? m.Groups["table"].Value : m.Groups["arrayTable"].Value).Trim();
                curLines = [l]; continue;
            }
            curLines.Add(l);
            AdvanceLineState(l, ref depth, ref mlBasic, ref mlLit);
        }
        if (curTable is not null) blocks.Add(new(curTable, curLines));
        return blocks;
    }

    private static bool TryExtractProviderRootId(string tablePath, out string id)
    {
        id = "";
        if (!tablePath.StartsWith("model_providers.", StringComparison.Ordinal)) return false;
        var rem = tablePath[16..].Trim();
        if (rem.Length == 0) return false;
        if (rem[0] is '"' or '\'' && rem.IndexOf(rem[0], 1) is > 1 and var q) { id = rem[1..q]; return true; }
        var dot = rem.IndexOf('.');
        id = (dot >= 0 ? rem[..dot] : rem).Trim();
        return id.Length > 0;
    }

    private static IReadOnlyList<ModelProviderDefinition> ParseProvidersFromStash(GatewayConfigStash stash)
    {
        if (stash.ProviderBlocks.Count == 0) return [];
        var lines = stash.ProviderOrder.Concat(stash.ProviderBlocks.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(stash.ProviderBlocks.ContainsKey).SelectMany(k => stash.ProviderBlocks[k]).ToList();
        return lines.Count == 0 ? [] : ParseModelProviders(lines, 0);
    }

    private static GatewayConfigStash CloneStash(GatewayConfigStash s) => new()
    {
        RootGatewayLines = [.. s.RootGatewayLines],
        ProviderOrder = [.. s.ProviderOrder],
        ProviderBlocks = s.ProviderBlocks.ToDictionary(k => k.Key, v => new List<string>(v.Value), StringComparer.OrdinalIgnoreCase)
    };

    private static GatewayConfigStash LoadGatewayStash(string? appDataOverride)
    {
        var path = GetGatewayStashPath(appDataOverride);
        try
        {
            if (!AtomicIo.TryGetStamp(path, out var ticks, out var len)) return new GatewayConfigStash();
            if (StashCache.TryGetValue(path, out var hit) && hit.Ticks == ticks && hit.Len == len) return CloneStash(hit.Stash);
            var loaded = JsonSerializer.Deserialize<GatewayConfigStash>(AtomicIo.ReadTextShared(path), JsonRead.Indented) ?? new GatewayConfigStash();
            loaded.ProviderBlocks = new Dictionary<string, List<string>>(loaded.ProviderBlocks ?? [], StringComparer.OrdinalIgnoreCase);
            loaded.RootGatewayLines ??= []; loaded.ProviderOrder ??= [];
            StashCache[path] = (ticks, len, CloneStash(loaded));
            return loaded;
        }
        catch { return new GatewayConfigStash(); }
    }

    private static void SaveGatewayStash(GatewayConfigStash stash, string? appDataOverride)
    {
        var path = GetGatewayStashPath(appDataOverride);
        try
        {
            AtomicIo.WriteText(path, JsonSerializer.Serialize(stash, JsonRead.Indented));
            if (AtomicIo.TryGetStamp(path, out var t, out var l)) StashCache[path] = (t, l, CloneStash(stash));
        }
        catch { }
    }

    private static IReadOnlyList<ModelProviderDefinition> ParseModelProviders(List<string> lines, int firstSec)
    {
        if (firstSec < 0) return [];
        var list = new List<ModelProviderDefinition>();
        int depth = 0; bool mlBasic = false, mlLit = false;
        string? pid = null, name = null, baseUrl = null, wireApi = null, envKey = null;
        void Flush() { if (!string.IsNullOrWhiteSpace(pid)) list.Add(new(pid, string.IsNullOrWhiteSpace(name) ? pid : name, baseUrl, wireApi, envKey)); pid = name = baseUrl = wireApi = envKey = null; }

        for (var i = firstSec; i < lines.Count; i++)
        {
            var l = lines[i];
            if (depth == 0 && !mlBasic && !mlLit && SectionHeaderRegex.Match(l) is { Success: true } m)
            {
                Flush();
                if (m.Groups["table"].Success)
                {
                    var tp = m.Groups["table"].Value.Trim();
                    if (tp.StartsWith("model_providers.", StringComparison.Ordinal))
                    {
                        var rem = tp[16..].Trim();
                        if (rem.Length >= 2 && ((rem[0] == '"' && rem[^1] == '"') || (rem[0] == '\'' && rem[^1] == '\''))) pid = rem[1..^1];
                        else if (rem.Length > 0 && !rem.Contains('.')) pid = rem;
                    }
                }
                continue;
            }
            if (pid is not null && depth == 0 && !mlBasic && !mlLit && TryParseKeyString(l, out var k, out var v))
            {
                if (k == "name") name = v; else if (k == "base_url") baseUrl = v; else if (k == "wire_api") wireApi = v; else if (k == "env_key") envKey = v;
            }
            AdvanceLineState(l, ref depth, ref mlBasic, ref mlLit);
        }
        Flush();
        return list;
    }

    private static int FindFirstSectionHeader(List<string> lines)
    {
        int depth = 0; bool mlBasic = false, mlLit = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (depth == 0 && !mlBasic && !mlLit && SectionHeaderRegex.IsMatch(lines[i])) return i;
            AdvanceLineState(lines[i], ref depth, ref mlBasic, ref mlLit);
        }
        return -1;
    }

    private static void AdvanceLineState(string line, ref int depth, ref bool mlBasic, ref bool mlLit)
    {
        bool inB = false, inL = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (mlBasic) { if (ch == '\\') i++; else if (i + 2 < line.Length && ch == '"' && line[i + 1] == '"' && line[i + 2] == '"') { mlBasic = false; i += 2; } continue; }
            if (mlLit) { if (i + 2 < line.Length && ch == '\'' && line[i + 1] == '\'' && line[i + 2] == '\'') { mlLit = false; i += 2; } continue; }
            if (inB) { if (ch == '\\') i++; else if (ch == '"') inB = false; continue; }
            if (inL) { if (ch == '\'') inL = false; continue; }
            if (ch == '#') break;
            if (ch == '"') { if (i + 2 < line.Length && line[i + 1] == '"' && line[i + 2] == '"') { mlBasic = true; i += 2; } else inB = true; continue; }
            if (ch == '\'') { if (i + 2 < line.Length && line[i + 1] == '\'' && line[i + 2] == '\'') { mlLit = true; i += 2; } else inL = true; continue; }
            if (ch == '[') depth++; else if (ch == ']' && depth > 0) depth--;
        }
    }

    private static bool TryMatchRootKey(string line, out string key, out string rest)
    {
        key = rest = "";
        var tr = line.TrimStart();
        if (tr.Length == 0 || tr[0] == '#') return false;
        var m = KeyValueLineRegex.Match(line);
        if (!m.Success) return false;
        key = m.Groups["key"].Value; rest = m.Groups["rest"].Value;
        return true;
    }

    private static bool TryParseKeyString(string line, out string key, out string value)
    {
        value = "";
        if (!TryMatchRootKey(line, out key, out var rest)) return false;
        var tr = rest.TrimStart();
        if (tr.StartsWith('"') && !tr.StartsWith("\"\"\"", StringComparison.Ordinal))
        {
            var sb = new StringBuilder();
            for (var i = 1; i < tr.Length; i++)
            {
                if (tr[i] == '\\' && i + 1 < tr.Length) { sb.Append(tr[++i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '"' => '"', '\\' => '\\', var x => x }); continue; }
                if (tr[i] == '"') { value = sb.ToString(); return true; }
                sb.Append(tr[i]);
            }
        }
        else if (tr.StartsWith('\'') && !tr.StartsWith("'''", StringComparison.Ordinal) && tr.IndexOf('\'', 1) is >= 1 and var end)
        { value = tr[1..end]; return true; }
        return false;
    }

    private static string ReplaceKeepingComment(string existing, string expectedKey, string replacement)
    {
        var m = KeyValueLineRegex.Match(existing);
        if (!m.Success || m.Groups["key"].Value != expectedKey) return replacement;
        var rest = m.Groups["rest"].Value;
        bool inB = false, inL = false; int cIdx = -1;
        for (var i = 0; i < rest.Length; i++)
        {
            var c = rest[i];
            if (inB) { if (c == '\\') i++; else if (c == '"') inB = false; continue; }
            if (inL) { if (c == '\'') inL = false; continue; }
            if (c == '"') inB = true; else if (c == '\'') inL = true; else if (c == '#') { cIdx = i; break; }
        }
        if (cIdx < 0) return m.Groups["indent"].Value + replacement;
        var ws = cIdx; while (ws > 0 && rest[ws - 1] is ' ' or '\t') ws--;
        return m.Groups["indent"].Value + replacement + rest[ws..];
    }

    private static string EscapeToml(string v) => v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static List<string> SplitLines(string raw, out string nl)
    {
        nl = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : raw.Contains('\n') ? "\n" : Environment.NewLine;
        var norm = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (norm.EndsWith('\n')) norm = norm[..^1];
        return norm.Length == 0 ? [] : norm.Split('\n').ToList();
    }

    private static string? WriteBackupCopy(string original, string? appDataOverride)
    {
        try { var p = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "backups", "config.toml.last.bak"); AtomicIo.WriteText(p, original); return p; }
        catch { return null; }
    }

    internal static bool TryValidateStartupConfig(string codexHome, out string error)
    {
        error = string.Empty;
        var exe = FindCodexCliExecutable();
        if (exe is null) return true;
        try
        {
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            { psi.FileName = "cmd.exe"; psi.Arguments = $"/d /s /c \"\"{exe}\" app-server --print-startup-config\""; }
            else { psi.FileName = exe; psi.ArgumentList.Add("app-server"); psi.ArgumentList.Add("--print-startup-config"); }
            psi.Environment["CODEX_HOME"] = codexHome;
            using var p = Process.Start(psi);
            if (p is null) return true;
            var errT = p.StandardError.ReadToEndAsync(); var outT = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(4500)) { try { p.Kill(true); } catch { } return true; }
            if (p.ExitCode == 0) return true;
            error = (errT.GetAwaiter().GetResult().Trim() is { Length: > 0 } e) ? e : outT.GetAwaiter().GetResult().Trim();
            return false;
        }
        catch { return true; }
    }

    public static string? FindCodexCliExecutable()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var c in new[]
        {
            Path.Combine(appData, "npm", "node_modules", "@openai", "codex", "node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe"),
            Path.Combine(appData, "npm", "node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe")
        }) if (File.Exists(c)) return c;

        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages", false);
            if (root is not null)
                foreach (var n in root.GetSubKeyNames().Where(x => x.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    using var sk = root.OpenSubKey(n, false);
                    if (sk?.GetValue("PackageRootFolder") is string folder && File.Exists(Path.Combine(folder, "app", "resources", "codex.exe")))
                        return Path.Combine(folder, "app", "resources", "codex.exe");
                }
        }
        catch { }

        try
        {
            var wa = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            if (Directory.Exists(wa) && Directory.EnumerateDirectories(wa, "OpenAI.Codex_*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).Select(d => Path.Combine(d, "app", "resources", "codex.exe")).FirstOrDefault(File.Exists) is { } b)
                return b;
        }
        catch { }

        var npmCmd = Path.Combine(appData, "npm", "codex.cmd");
        if (File.Exists(npmCmd)) return npmCmd;

        foreach (var seg in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var s = seg.Trim();
                if (File.Exists(Path.Combine(s, "codex.exe"))) return Path.Combine(s, "codex.exe");
                if (File.Exists(Path.Combine(s, "codex.cmd"))) return Path.Combine(s, "codex.cmd");
            }
            catch { }
        }
        return null;
    }

    private static string ExpandPath(string raw)
    {
        var exp = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (exp == "~" || exp.StartsWith($"~{Path.DirectorySeparatorChar}") || exp.StartsWith("~/"))
            exp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), exp.Length == 1 ? "" : exp[2..]);
        return Path.GetFullPath(exp);
    }
}
