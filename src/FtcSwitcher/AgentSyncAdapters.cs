using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record AgentDescriptor(
    string Id,
    string DisplayName,
    string CategoryLabel,
    bool IsCustom,
    string? DetectRootDir,
    string? SkillsDir,
    bool SkipDotSystemSkills,
    string? McpPrimaryPath,
    string McpKind, // none | json_mcp_servers | codex_toml | claude_root_json | dsh_cordis_yml | opencode_jsonc | raw_file
    string? McpSecondaryPath,
    string? MemoryInjectPath,
    string? SecondaryMemoryInjectPath,
    string? NativeMemoriesDir,
    string? SecondaryNativeMemoriesDir,
    string? RulesDirOrFile,
    string? HooksOrManifestFile);

internal sealed record AgentRuntimeOverview(
    AgentDescriptor Descriptor,
    bool IsDetected,
    bool IsEnabled,
    int SkillCount,
    bool HasMcpConfig,
    bool HasMemoryTarget,
    int NativeMemoryFileCount,
    SyncAgentToggle Toggle);

internal sealed class LocalSyncAsset
{
    public string RelPath { get; init; } = string.Empty;
    public string Category { get; init; } = "general"; // memory | mcp | skill | native_memory | rules
    public string AgentId { get; init; } = string.Empty;
    public byte[] Bytes { get; init; } = [];
    public string Sha256 { get; init; } = string.Empty;
    public DateTime MtimeUtc { get; init; } = DateTime.UtcNow;
    public bool ShouldEncryptWhenPassphraseEnabled { get; init; }
    public List<string> LocalSourcePaths { get; init; } = [];
}

/// <summary>
/// Extensible multi-agent registry + surgical config extractors/mergers for Antigravity,
/// OpenAI Codex, Universal ~/.agents, Claude Code, DeepSeek Harness (~/.dsh / ~/.dsh-tui),
/// Cursor, Trae / Trae CN, OpenCode, WorkBuddy, and arbitrary user-defined custom agents.
/// </summary>
internal static class AgentSyncAdapters
{
    public static IReadOnlyList<AgentDescriptor> BuildDescriptors(CloudSyncConfig config, string? userHomeOverride = null)
    {
        var home = Path.GetFullPath(string.IsNullOrWhiteSpace(userHomeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHomeOverride);

        var list = new List<AgentDescriptor>
        {
            new(
                Id: "antigravity",
                DisplayName: "Antigravity (反重力)",
                CategoryLabel: "内置主力",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".gemini", "config"),
                SkillsDir: Path.Combine(home, ".gemini", "config", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".gemini", "config", "mcp_config.json"),
                McpKind: "json_mcp_servers",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".gemini", "config", "GEMINI.md"),
                SecondaryMemoryInjectPath: Path.Combine(home, ".gemini", "GEMINI.md"),
                NativeMemoriesDir: null,
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: Path.Combine(home, ".gemini", "config", "hooks.json")),

            new(
                Id: "codex",
                DisplayName: "OpenAI Codex",
                CategoryLabel: "内置主力",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".codex"),
                SkillsDir: Path.Combine(home, ".codex", "skills"),
                SkipDotSystemSkills: true,
                McpPrimaryPath: Path.Combine(home, ".codex", "config.toml"),
                McpKind: "codex_toml",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".codex", "AGENTS.md"),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: Path.Combine(home, ".codex", "memories"),
                SecondaryNativeMemoriesDir: Path.Combine(home, ".codex", "memories_v2"),
                RulesDirOrFile: Path.Combine(home, ".codex", "rules"),
                HooksOrManifestFile: null),

            new(
                Id: "agents",
                DisplayName: "通用 ~/.agents 技能库",
                CategoryLabel: "跨端共享",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".agents"),
                SkillsDir: Path.Combine(home, ".agents", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: null,
                McpKind: "none",
                McpSecondaryPath: null,
                MemoryInjectPath: null,
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: null,
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: Path.Combine(home, ".agents", ".skill-lock.json"),
                HooksOrManifestFile: null),

            new(
                Id: "claude",
                DisplayName: "Claude Code",
                CategoryLabel: "内置主力",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".claude"),
                SkillsDir: Path.Combine(home, ".claude", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".claude", "mcp.json"),
                McpKind: "json_mcp_servers",
                McpSecondaryPath: Path.Combine(home, ".claude.json"),
                MemoryInjectPath: Path.Combine(home, ".claude", "CLAUDE.md"),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: Path.Combine(home, ".claude", "projects"),
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: null),

            new(
                Id: "dsh",
                DisplayName: "DeepSeek Harness (dsh)",
                CategoryLabel: "内置主力",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".dsh"),
                SkillsDir: Path.Combine(home, ".dsh", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".dsh", "cordis.patch.yml"),
                McpKind: "dsh_cordis_yml",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".dsh", "USER.md"),
                SecondaryMemoryInjectPath: Path.Combine(home, ".dsh", "AGENTS.md"),
                NativeMemoriesDir: null,
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: Path.Combine(home, ".dsh", "profiles", "desktop", "package.json"),
                HooksOrManifestFile: Path.Combine(home, ".dsh-tui", "settings.json")),

            new(
                Id: "cursor",
                DisplayName: "Cursor",
                CategoryLabel: "扩展 Agent",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".cursor"),
                SkillsDir: Path.Combine(home, ".cursor", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".cursor", "mcp.json"),
                McpKind: "json_mcp_servers",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".cursor", "rules", "ftc-personal-memory.mdc"),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: null,
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: null),

            new(
                Id: "trae",
                DisplayName: "Trae / Trae CN",
                CategoryLabel: "扩展 Agent",
                IsCustom: false,
                DetectRootDir: Directory.Exists(Path.Combine(home, ".trae")) ? Path.Combine(home, ".trae") : Path.Combine(home, ".trae-cn"),
                SkillsDir: Path.Combine(home, ".trae", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".trae", "mcp.json"),
                McpKind: "json_mcp_servers",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".trae", "user_rules.md"),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: null,
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: null),

            new(
                Id: "opencode",
                DisplayName: "OpenCode",
                CategoryLabel: "扩展 Agent",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".config", "opencode"),
                SkillsDir: Path.Combine(home, ".config", "opencode", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".config", "opencode", "opencode.jsonc"),
                McpKind: "opencode_jsonc",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".config", "opencode", "AGENTS.md"),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: null,
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: null),

            new(
                Id: "workbuddy",
                DisplayName: "WorkBuddy",
                CategoryLabel: "扩展 Agent",
                IsCustom: false,
                DetectRootDir: Path.Combine(home, ".workbuddy"),
                SkillsDir: Path.Combine(home, ".workbuddy", "skills"),
                SkipDotSystemSkills: false,
                McpPrimaryPath: Path.Combine(home, ".workbuddy", "mcp-tool-list.json"),
                McpKind: "raw_file",
                McpSecondaryPath: null,
                MemoryInjectPath: Path.Combine(home, ".workbuddy", "memory", "ftc-about-me.md"),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: Path.Combine(home, ".workbuddy", "memory"),
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: null)
        };

        foreach (var custom in config.CustomAgents)
        {
            if (string.IsNullOrWhiteSpace(custom.Id)) continue;
            var id = SanitizeSlug(custom.Id);
            var mcpKind = (custom.McpFormat ?? "json").Trim().ToLowerInvariant() switch
            {
                "json" => "json_mcp_servers",
                "toml" => "codex_toml",
                "yaml" or "yml" => "dsh_cordis_yml",
                _ => "raw_file"
            };
            list.Add(new AgentDescriptor(
                Id: $"custom-{id}",
                DisplayName: string.IsNullOrWhiteSpace(custom.DisplayName) ? custom.Id : custom.DisplayName.Trim(),
                CategoryLabel: "自定义 Agent",
                IsCustom: true,
                DetectRootDir: FirstNonEmptyDir(custom.SkillsDir, custom.McpFilePath, custom.MemoryFilePath, custom.NativeMemoriesDir),
                SkillsDir: ExpandEnvPath(custom.SkillsDir, home),
                SkipDotSystemSkills: false,
                McpPrimaryPath: ExpandEnvPath(custom.McpFilePath, home),
                McpKind: string.IsNullOrWhiteSpace(custom.McpFilePath) ? "none" : mcpKind,
                McpSecondaryPath: null,
                MemoryInjectPath: ExpandEnvPath(custom.MemoryFilePath, home),
                SecondaryMemoryInjectPath: null,
                NativeMemoriesDir: ExpandEnvPath(custom.NativeMemoriesDir, home),
                SecondaryNativeMemoriesDir: null,
                RulesDirOrFile: null,
                HooksOrManifestFile: null));
        }

        return list;
    }

    public static bool IsAgentDetected(AgentDescriptor desc)
    {
        if (desc.IsCustom) return true;
        if (!string.IsNullOrWhiteSpace(desc.DetectRootDir) && Directory.Exists(desc.DetectRootDir)) return true;
        if (!string.IsNullOrWhiteSpace(desc.SkillsDir) && Directory.Exists(desc.SkillsDir)) return true;
        if (!string.IsNullOrWhiteSpace(desc.McpPrimaryPath) && File.Exists(desc.McpPrimaryPath)) return true;
        if (!string.IsNullOrWhiteSpace(desc.MemoryInjectPath) && File.Exists(desc.MemoryInjectPath)) return true;
        return false;
    }

    public static IReadOnlyList<AgentRuntimeOverview> InspectAgents(CloudSyncConfig config, string? userHomeOverride = null)
    {
        var results = new List<AgentRuntimeOverview>();
        foreach (var desc in BuildDescriptors(config, userHomeOverride))
        {
            var detected = IsAgentDetected(desc);
            var toggle = config.GetOrCreateAgentToggle(desc.Id);
            int skillCount = 0;
            if (!string.IsNullOrWhiteSpace(desc.SkillsDir) && Directory.Exists(desc.SkillsDir) && !CloudSyncFilter.IsReparsePoint(desc.SkillsDir))
            {
                try
                {
                    skillCount = Directory.EnumerateDirectories(desc.SkillsDir)
                        .Count(d => !(desc.SkipDotSystemSkills && Path.GetFileName(d).Equals(".system", StringComparison.OrdinalIgnoreCase))
                                    && !CloudSyncFilter.IsReparsePoint(d));
                }
                catch { }
            }

            bool hasMcp = (!string.IsNullOrWhiteSpace(desc.McpPrimaryPath) && File.Exists(desc.McpPrimaryPath))
                          || (!string.IsNullOrWhiteSpace(desc.McpSecondaryPath) && File.Exists(desc.McpSecondaryPath));
            bool hasMem = !string.IsNullOrWhiteSpace(desc.MemoryInjectPath) && (File.Exists(desc.MemoryInjectPath) || detected);
            int nativeMemCount = CountNativeMemoryFiles(desc);

            results.Add(new AgentRuntimeOverview(desc, detected, toggle.Enabled, skillCount, hasMcp, hasMem, nativeMemCount, toggle));
        }
        return results;
    }

    /// <summary>
    /// Scans all enabled agents on this machine into normalized cloud assets
    /// (Skills as deterministic ZIPs, surgical MCP fragments, native memories, rules/hooks).
    /// </summary>
    public static Dictionary<string, LocalSyncAsset> ScanLocalAssets(
        CloudSyncConfig config,
        List<CloudSyncSkippedFile> skippedLargeFiles,
        string? userHomeOverride = null,
        string? appDataOverride = null)
    {
        var home = Path.GetFullPath(string.IsNullOrWhiteSpace(userHomeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHomeOverride);
        var maxBytes = Math.Max(1, config.MaxSingleFileMb) * 1024L * 1024L;
        var extraExcluded = new HashSet<string>(config.ExtraExcludedDirNames ?? [], StringComparer.OrdinalIgnoreCase);
        var assets = new Dictionary<string, LocalSyncAsset>(StringComparer.OrdinalIgnoreCase);

        foreach (var desc in BuildDescriptors(config, home))
        {
            var toggle = config.GetOrCreateAgentToggle(desc.Id);
            if (!toggle.Enabled || !IsAgentDetected(desc)) continue;

            // 1. Skills (per-skill deterministic ZIP)
            if (config.SyncSkills && toggle.SyncSkills && !string.IsNullOrWhiteSpace(desc.SkillsDir)
                && Directory.Exists(desc.SkillsDir) && !CloudSyncFilter.IsReparsePoint(desc.SkillsDir))
            {
                ScanSkillsDirectory(desc.Id, desc.SkillsDir, desc.SkipDotSystemSkills, maxBytes, extraExcluded, assets, skippedLargeFiles);
            }

            // 2. Surgical MCP extraction
            if (config.SyncMcp && toggle.SyncMcp)
            {
                ScanAgentMcp(desc, home, assets);
            }

            // 3. Native memory files (Codex memories / Claude project memories / WorkBuddy memories)
            if (config.SyncNativeMemories && toggle.SyncNativeMemories)
            {
                ScanAgentNativeMemories(desc, maxBytes, assets);
            }

            // 4. Rules, hooks, skill locks & DSH plugin manifests
            if (config.SyncRulesAndHooks && toggle.SyncRulesAndHooks)
            {
                ScanAgentRulesAndHooks(desc, home, maxBytes, assets);
            }
        }

        // 5. Saved logged-in accounts (Codex & optional Antigravity vaults)
        if (config.SyncAccounts || config.SyncAntigravityAccounts)
        {
            ScanSavedAccounts(home, appDataOverride, config, assets);
        }

        return assets;
    }

    /// <summary>
    /// Applies a single downloaded cloud asset back into the local machine's corresponding Agent
    /// configuration using surgical merge (never clobbering unrelated local settings) and
    /// creating a snapshot backup before touching any existing file.
    /// </summary>
    public static bool TryApplyRemoteAsset(
        string relPath,
        byte[] contentBytes,
        CloudSyncConfig config,
        Action<string> snapshotBeforeOverwrite,
        out string detail,
        string? userHomeOverride = null,
        string? appDataOverride = null)
    {
        detail = string.Empty;
        var home = Path.GetFullPath(string.IsNullOrWhiteSpace(userHomeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHomeOverride);
        var norm = relPath.Replace('\\', '/').TrimStart('/');
        var descriptors = BuildDescriptors(config, home).ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

        // 0. Saved logged-in accounts: accounts/codex/* and accounts/antigravity/*
        if (norm.StartsWith("accounts/", StringComparison.OrdinalIgnoreCase))
        {
            return TryApplyRemoteAccountAsset(norm, contentBytes, config, home, appDataOverride, snapshotBeforeOverwrite, out detail);
        }

        // 1. Skills: skills/<agentId>/<skillName>.zip
        if (norm.StartsWith("skills/", StringComparison.OrdinalIgnoreCase) && norm.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var parts = norm.Split('/');
            if (parts.Length < 3) { detail = "Skill 路径格式无效"; return false; }
            var agentId = parts[1];
            var skillName = Path.GetFileNameWithoutExtension(parts[2]);
            if (!descriptors.TryGetValue(agentId, out var desc) || string.IsNullOrWhiteSpace(desc.SkillsDir))
            {
                detail = $"未找到对应 Agent 技能目录 ({agentId})";
                return false;
            }
            if (!config.GetOrCreateAgentToggle(agentId).Enabled || !config.GetOrCreateAgentToggle(agentId).SyncSkills)
            {
                detail = $"已禁用 {agentId} 技能同步";
                return false;
            }
            if (!IsAgentDetected(desc) && !agentId.Equals("agents", StringComparison.OrdinalIgnoreCase))
            {
                detail = $"本机未安装 {desc.DisplayName}，跳过写入";
                return false;
            }

            var targetSkillDir = Path.Combine(desc.SkillsDir, skillName);
            if (Directory.Exists(targetSkillDir))
            {
                foreach (var existing in SafeEnumerateSkillTextFilesForSnapshot(targetSkillDir))
                    snapshotBeforeOverwrite(existing);
            }

            var written = CloudSyncFilter.ExtractSkillZipSafely(contentBytes, targetSkillDir);
            detail = $"已解压技能 {agentId}/{skillName}（{written} 个文件）";
            return true;
        }

        // 2. MCP: mcp/<agentId>.mcp.* or mcp/claude-root.mcp.json
        if (norm.StartsWith("mcp/", StringComparison.OrdinalIgnoreCase))
        {
            return TryApplyRemoteMcpAsset(norm, contentBytes, config, descriptors, home, snapshotBeforeOverwrite, out detail);
        }

        // 3. Native memories: memory/native/<agentId>/<bucket>/<subpath>
        if (norm.StartsWith("memory/native/", StringComparison.OrdinalIgnoreCase))
        {
            return TryApplyRemoteNativeMemory(norm, contentBytes, config, descriptors, snapshotBeforeOverwrite, out detail);
        }

        // 4. Rules & hooks: rules-hooks/<agentId>/<subpath>
        if (norm.StartsWith("rules-hooks/", StringComparison.OrdinalIgnoreCase))
        {
            return TryApplyRemoteRulesAsset(norm, contentBytes, config, descriptors, home, snapshotBeforeOverwrite, out detail);
        }

        detail = $"未知云端资产路径：{norm}";
        return false;
    }

    // =========================================================================
    // Surgical Extractors & Mergers (Public/Internal for Unit Testing)
    // =========================================================================

    /// <summary>
    /// Extracts ONLY <c>[mcp_servers.*]</c> tables from a Codex <c>config.toml</c>,
    /// never touching <c>model_provider</c>, <c>[model_providers.*]</c>, <c>[desktop]</c>, etc.
    /// </summary>
    internal static string ExtractCodexMcpToml(string fullConfigToml)
    {
        if (string.IsNullOrWhiteSpace(fullConfigToml)) return string.Empty;
        var lines = NormalizeLines(fullConfigToml);
        var outLines = new List<string>();
        bool inMcpSection = false;

        foreach (var line in lines)
        {
            if (TryParseTomlTableHeader(line, out var headerName))
            {
                inMcpSection = IsCodexMcpHeader(headerName);
                if (inMcpSection)
                {
                    if (outLines.Count > 0 && !string.IsNullOrWhiteSpace(outLines[^1]))
                        outLines.Add(string.Empty);
                    outLines.Add(line);
                }
                continue;
            }

            if (inMcpSection)
                outLines.Add(line);
        }

        while (outLines.Count > 0 && string.IsNullOrWhiteSpace(outLines[^1]))
            outLines.RemoveAt(outLines.Count - 1);

        return outLines.Count == 0 ? string.Empty : string.Join("\r\n", outLines) + "\r\n";
    }

    /// <summary>
    /// Replaces ONLY <c>[mcp_servers.*]</c> tables inside an existing Codex <c>config.toml</c>,
    /// preserving 100% of root keys, <c>[model_providers.*]</c>, <c>[desktop]</c>, <c>[hooks.state]</c>, etc.
    /// </summary>
    internal static string MergeCodexMcpToml(string existingFullToml, string syncedMcpFragment)
    {
        var kept = new List<string>();
        bool skippingMcp = false;

        if (!string.IsNullOrWhiteSpace(existingFullToml))
        {
            foreach (var line in NormalizeLines(existingFullToml))
            {
                if (TryParseTomlTableHeader(line, out var headerName))
                {
                    skippingMcp = IsCodexMcpHeader(headerName);
                    if (!skippingMcp) kept.Add(line);
                    continue;
                }
                if (!skippingMcp) kept.Add(line);
            }
        }

        while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1]))
            kept.RemoveAt(kept.Count - 1);

        var cleanedFragment = ExtractCodexMcpToml(syncedMcpFragment).Trim();
        if (!string.IsNullOrEmpty(cleanedFragment))
        {
            if (kept.Count > 0) kept.Add(string.Empty);
            kept.Add(cleanedFragment);
        }

        return kept.Count == 0 ? string.Empty : string.Join("\r\n", kept) + "\r\n";
    }

    /// <summary>
    /// Extracts ONLY the top-level <c>mcpServers</c> object from a JSON file (e.g. <c>~/.claude.json</c>
    /// or <c>mcp_config.json</c>).
    /// </summary>
    internal static string ExtractJsonMcpServers(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText)) return string.Empty;
        try
        {
            var node = JsonNode.Parse(jsonText, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (node is not JsonObject obj) return string.Empty;
            if (!obj.TryGetPropertyValue("mcpServers", out var servers) || servers is not JsonObject serversObj || serversObj.Count == 0)
                return string.Empty;
            var wrapper = new JsonObject { ["mcpServers"] = serversObj.DeepClone() };
            return wrapper.ToJsonString(JsonRead.Indented) + "\r\n";
        }
        catch { return string.Empty; }
    }

    /// <summary>
    /// Surgically merges <c>mcpServers</c> from <paramref name="syncedMcpJson"/> into
    /// <paramref name="existingFullJson"/> without altering any sibling keys (such as
    /// <c>projects</c>, <c>oauthAccount</c>, or <c>skillUsage</c> in <c>~/.claude.json</c>).
    /// </summary>
    internal static string MergeJsonMcpServers(string existingFullJson, string syncedMcpJson)
    {
        JsonObject targetRoot;
        try
        {
            var parsed = string.IsNullOrWhiteSpace(existingFullJson)
                ? null
                : JsonNode.Parse(existingFullJson, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            targetRoot = parsed as JsonObject ?? new JsonObject();
        }
        catch
        {
            targetRoot = new JsonObject();
        }

        var syncedNode = JsonNode.Parse(syncedMcpJson, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        if (syncedNode is null) return targetRoot.ToJsonString(JsonRead.Indented) + "\r\n";

        var incomingServers = syncedNode.TryGetPropertyValue("mcpServers", out var s) && s is JsonObject so ? so : syncedNode;
        var existingServers = targetRoot.TryGetPropertyValue("mcpServers", out var ex) && ex is JsonObject exo ? exo : new JsonObject();

        foreach (var kv in incomingServers)
            existingServers[kv.Key] = kv.Value?.DeepClone();

        targetRoot["mcpServers"] = existingServers;
        return targetRoot.ToJsonString(JsonRead.Indented) + "\r\n";
    }

    /// <summary>
    /// Extracts ONLY top-level YAML <c>- insert:</c> blocks referencing
    /// <c>@deepseek-ai/dsh-mcp-client</c> from DeepSeek Harness <c>~/.dsh/cordis.patch.yml</c>.
    /// </summary>
    internal static string ExtractDshMcpYaml(string fullCordisPatchYaml)
    {
        if (string.IsNullOrWhiteSpace(fullCordisPatchYaml)) return string.Empty;
        var blocks = SplitTopLevelYamlBlocks(fullCordisPatchYaml);
        var mcpBlocks = blocks
            .Where(b => b.Contains("@deepseek-ai/dsh-mcp-client", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.TrimEnd())
            .ToList();
        return mcpBlocks.Count == 0 ? string.Empty : string.Join("\r\n", mcpBlocks) + "\r\n";
    }

    /// <summary>
    /// Surgically replaces ONLY <c>@deepseek-ai/dsh-mcp-client</c> blocks in
    /// <c>~/.dsh/cordis.patch.yml</c>, preserving Orca hooks and all other plugins intact.
    /// </summary>
    internal static string MergeDshMcpYaml(string existingFullYaml, string syncedMcpYaml)
    {
        var keptBlocks = SplitTopLevelYamlBlocks(existingFullYaml)
            .Where(b => !b.Contains("@deepseek-ai/dsh-mcp-client", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.TrimEnd())
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .ToList();

        var incoming = SplitTopLevelYamlBlocks(syncedMcpYaml)
            .Where(b => b.Contains("@deepseek-ai/dsh-mcp-client", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.TrimEnd())
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .ToList();

        var combined = new List<string>(incoming.Count + keptBlocks.Count);
        combined.AddRange(incoming);
        combined.AddRange(keptBlocks);
        return combined.Count == 0 ? string.Empty : string.Join("\r\n", combined) + "\r\n";
    }

    internal static string RedactSensitiveJsonKeys(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText)) return jsonText;
        try
        {
            var node = JsonNode.Parse(jsonText, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (node is null) return jsonText;
            StripSensitiveJsonProperties(node);
            return node.ToJsonString(JsonRead.Indented) + "\r\n";
        }
        catch { return jsonText; }
    }

    // =========================================================================
    // Internal Scanning & Apply Helpers
    // =========================================================================

    private static void ScanSkillsDirectory(
        string agentId,
        string skillsRoot,
        bool skipDotSystem,
        long maxFileBytes,
        IReadOnlySet<string> extraExcluded,
        Dictionary<string, LocalSyncAsset> assets,
        List<CloudSyncSkippedFile> skippedLargeFiles)
    {
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(skillsRoot); }
        catch { return; }

        foreach (var dir in dirs)
        {
            var skillName = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(skillName)) continue;
            if (skipDotSystem && skillName.Equals(".system", StringComparison.OrdinalIgnoreCase)) continue;
            if (CloudSyncFilter.ShouldExcludeDirectory(skillName, extraExcluded)) continue;
            if (CloudSyncFilter.IsReparsePoint(dir)) continue;

            if (CloudSyncFilter.TryPackSkillDirectory(
                dir, agentId, skillName, maxFileBytes, extraExcluded,
                out var zipBytes, out var contentSha, out var mtimeUtc, out _, skippedLargeFiles))
            {
                var relPath = $"skills/{agentId}/{skillName}.zip";
                assets[relPath] = new LocalSyncAsset
                {
                    RelPath = relPath,
                    Category = "skill",
                    AgentId = agentId,
                    Bytes = zipBytes,
                    Sha256 = contentSha,
                    MtimeUtc = mtimeUtc,
                    ShouldEncryptWhenPassphraseEnabled = false,
                    LocalSourcePaths = [dir]
                };
            }
        }
    }

    private static void ScanAgentMcp(AgentDescriptor desc, string home, Dictionary<string, LocalSyncAsset> assets)
    {
        if (!string.IsNullOrWhiteSpace(desc.McpPrimaryPath) && File.Exists(desc.McpPrimaryPath))
        {
            try
            {
                var raw = AtomicIo.ReadTextShared(desc.McpPrimaryPath);
                string extracted = desc.McpKind switch
                {
                    "codex_toml" => ExtractCodexMcpToml(raw),
                    "json_mcp_servers" => ExtractJsonMcpServers(raw),
                    "dsh_cordis_yml" => ExtractDshMcpYaml(raw),
                    "opencode_jsonc" => ExtractOpenCodeMcp(raw),
                    "raw_file" => raw,
                    _ => string.Empty
                };

                if (!string.IsNullOrWhiteSpace(extracted))
                {
                    var normalized = CloudSyncFilter.NormalizeUserHomeForUpload(extracted, home);
                    var bytes = AtomicIo.Utf8NoBom.GetBytes(normalized);
                    var ext = desc.McpKind switch
                    {
                        "codex_toml" => "toml",
                        "dsh_cordis_yml" => "yml",
                        "opencode_jsonc" => "json",
                        _ => "json"
                    };
                    var relPath = $"mcp/{desc.Id}.mcp.{ext}";
                    assets[relPath] = new LocalSyncAsset
                    {
                        RelPath = relPath,
                        Category = "mcp",
                        AgentId = desc.Id,
                        Bytes = bytes,
                        Sha256 = CloudSyncCrypto.ComputeSha256Hex(bytes),
                        MtimeUtc = File.GetLastWriteTimeUtc(desc.McpPrimaryPath),
                        ShouldEncryptWhenPassphraseEnabled = true,
                        LocalSourcePaths = [desc.McpPrimaryPath]
                    };
                }
            }
            catch { }
        }

        // Secondary MCP (Claude ~/.claude.json top-level mcpServers)
        if (desc.Id.Equals("claude", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(desc.McpSecondaryPath)
            && File.Exists(desc.McpSecondaryPath))
        {
            try
            {
                var raw = AtomicIo.ReadTextShared(desc.McpSecondaryPath);
                var extracted = ExtractJsonMcpServers(raw);
                if (!string.IsNullOrWhiteSpace(extracted))
                {
                    var normalized = CloudSyncFilter.NormalizeUserHomeForUpload(extracted, home);
                    var bytes = AtomicIo.Utf8NoBom.GetBytes(normalized);
                    const string relPath = "mcp/claude-root.mcp.json";
                    assets[relPath] = new LocalSyncAsset
                    {
                        RelPath = relPath,
                        Category = "mcp",
                        AgentId = desc.Id,
                        Bytes = bytes,
                        Sha256 = CloudSyncCrypto.ComputeSha256Hex(bytes),
                        MtimeUtc = File.GetLastWriteTimeUtc(desc.McpSecondaryPath),
                        ShouldEncryptWhenPassphraseEnabled = true,
                        LocalSourcePaths = [desc.McpSecondaryPath]
                    };
                }
            }
            catch { }
        }
    }

    private static void ScanAgentNativeMemories(AgentDescriptor desc, long maxBytes, Dictionary<string, LocalSyncAsset> assets)
    {
        if (desc.Id.Equals("claude", StringComparison.OrdinalIgnoreCase))
        {
            // Scan ~/.claude/projects/*/memory/*.md only
            if (string.IsNullOrWhiteSpace(desc.NativeMemoriesDir) || !Directory.Exists(desc.NativeMemoriesDir)) return;
            try
            {
                foreach (var projDir in Directory.EnumerateDirectories(desc.NativeMemoriesDir))
                {
                    var memDir = Path.Combine(projDir, "memory");
                    if (!Directory.Exists(memDir)) continue;
                    var projName = Path.GetFileName(projDir);
                    foreach (var md in Directory.EnumerateFiles(memDir, "*.md", SearchOption.AllDirectories))
                    {
                        var fi = new FileInfo(md);
                        if (!fi.Exists || fi.Length > maxBytes) continue;
                        var sub = Path.GetRelativePath(memDir, md).Replace('\\', '/');
                        var rel = $"memory/native/claude/{projName}/{sub}";
                        AddSimpleFileAsset(assets, rel, "native_memory", desc.Id, md, encrypt: false);
                    }
                }
            }
            catch { }
            return;
        }

        ScanNativeMemoryBucket(desc.Id, "primary", desc.NativeMemoriesDir, maxBytes, assets);
        ScanNativeMemoryBucket(desc.Id, "v2", desc.SecondaryNativeMemoriesDir, maxBytes, assets);
    }

    private static void ScanNativeMemoryBucket(string agentId, string bucket, string? dir, long maxBytes, Dictionary<string, LocalSyncAsset> assets)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || CloudSyncFilter.IsReparsePoint(dir)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("ftc-about-me.md", StringComparison.OrdinalIgnoreCase)) continue;
                var fi = new FileInfo(file);
                if (!fi.Exists || fi.Length > maxBytes) continue;
                var rel = $"memory/native/{agentId}/{bucket}/{name}";
                AddSimpleFileAsset(assets, rel, "native_memory", agentId, file, encrypt: false);
            }
        }
        catch { }
    }

    private static void ScanAgentRulesAndHooks(AgentDescriptor desc, string home, long maxBytes, Dictionary<string, LocalSyncAsset> assets)
    {
        if (!string.IsNullOrWhiteSpace(desc.RulesDirOrFile))
        {
            if (Directory.Exists(desc.RulesDirOrFile))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(desc.RulesDirOrFile))
                    {
                        var fi = new FileInfo(file);
                        if (!fi.Exists || fi.Length > maxBytes) continue;
                        var rel = $"rules-hooks/{desc.Id}/rules/{Path.GetFileName(file)}";
                        AddSimpleFileAsset(assets, rel, "rules", desc.Id, file, encrypt: false, normalizeHome: home);
                    }
                }
                catch { }
            }
            else if (File.Exists(desc.RulesDirOrFile))
            {
                var rel = $"rules-hooks/{desc.Id}/{Path.GetFileName(desc.RulesDirOrFile)}";
                AddSimpleFileAsset(assets, rel, "rules", desc.Id, desc.RulesDirOrFile, encrypt: false, normalizeHome: home);
            }
        }

        if (!string.IsNullOrWhiteSpace(desc.HooksOrManifestFile) && File.Exists(desc.HooksOrManifestFile))
        {
            try
            {
                var raw = AtomicIo.ReadTextShared(desc.HooksOrManifestFile);
                if (desc.Id.Equals("dsh", StringComparison.OrdinalIgnoreCase))
                    raw = RedactSensitiveJsonKeys(raw);
                raw = CloudSyncFilter.NormalizeUserHomeForUpload(raw, home);
                var bytes = AtomicIo.Utf8NoBom.GetBytes(raw);
                var rel = $"rules-hooks/{desc.Id}/hooks/{Path.GetFileName(desc.HooksOrManifestFile)}";
                assets[rel] = new LocalSyncAsset
                {
                    RelPath = rel,
                    Category = "rules",
                    AgentId = desc.Id,
                    Bytes = bytes,
                    Sha256 = CloudSyncCrypto.ComputeSha256Hex(bytes),
                    MtimeUtc = File.GetLastWriteTimeUtc(desc.HooksOrManifestFile),
                    ShouldEncryptWhenPassphraseEnabled = false,
                    LocalSourcePaths = [desc.HooksOrManifestFile]
                };
            }
            catch { }
        }
    }

    private static bool TryApplyRemoteMcpAsset(
        string normRelPath,
        byte[] contentBytes,
        CloudSyncConfig config,
        Dictionary<string, AgentDescriptor> descriptors,
        string home,
        Action<string> snapshotBeforeOverwrite,
        out string detail)
    {
        detail = string.Empty;
        var fileName = Path.GetFileName(normRelPath);
        var rawText = Encoding.UTF8.GetString(contentBytes).TrimStart('\uFEFF');

        if (fileName.Equals("claude-root.mcp.json", StringComparison.OrdinalIgnoreCase))
        {
            if (!descriptors.TryGetValue("claude", out var claudeDesc) || string.IsNullOrWhiteSpace(claudeDesc.McpSecondaryPath))
                return false;
            if (!config.GetOrCreateAgentToggle("claude").Enabled || !config.GetOrCreateAgentToggle("claude").SyncMcp || !IsAgentDetected(claudeDesc))
            {
                detail = "本机未启用或未安装 Claude Code，跳过 claude.json MCP 合并";
                return false;
            }
            var expanded = CloudSyncFilter.ExpandUserHomeOnDownload(rawText, jsonEscapeBackslashes: true, home);
            var existing = File.Exists(claudeDesc.McpSecondaryPath) ? AtomicIo.ReadTextShared(claudeDesc.McpSecondaryPath) : "{}";
            if (File.Exists(claudeDesc.McpSecondaryPath)) snapshotBeforeOverwrite(claudeDesc.McpSecondaryPath);
            var merged = MergeJsonMcpServers(existing, expanded);
            AtomicIo.WriteText(claudeDesc.McpSecondaryPath, merged);
            detail = "已无损合并 Claude Code (~/.claude.json) mcpServers";
            return true;
        }

        var dotMcp = fileName.IndexOf(".mcp.", StringComparison.OrdinalIgnoreCase);
        if (dotMcp <= 0) { detail = $"无法解析 MCP 文件名：{fileName}"; return false; }
        var agentId = fileName[..dotMcp];
        if (!descriptors.TryGetValue(agentId, out var desc) || string.IsNullOrWhiteSpace(desc.McpPrimaryPath))
        {
            detail = $"未找到 Agent ({agentId}) MCP 适配配置";
            return false;
        }
        var toggle = config.GetOrCreateAgentToggle(agentId);
        if (!toggle.Enabled || !toggle.SyncMcp || !IsAgentDetected(desc))
        {
            detail = $"本机未安装或已禁用 {desc.DisplayName} MCP 同步";
            return false;
        }

        var isJson = desc.McpKind is "json_mcp_servers" or "opencode_jsonc" or "raw_file";
        var expandedText = CloudSyncFilter.ExpandUserHomeOnDownload(rawText, jsonEscapeBackslashes: isJson, home);
        if (File.Exists(desc.McpPrimaryPath)) snapshotBeforeOverwrite(desc.McpPrimaryPath);
        var existingContent = File.Exists(desc.McpPrimaryPath) ? AtomicIo.ReadTextShared(desc.McpPrimaryPath) : string.Empty;

        string output = desc.McpKind switch
        {
            "codex_toml" => MergeCodexMcpToml(existingContent, expandedText),
            "json_mcp_servers" => MergeJsonMcpServers(existingContent, expandedText),
            "dsh_cordis_yml" => MergeDshMcpYaml(existingContent, expandedText),
            "opencode_jsonc" => MergeOpenCodeMcp(existingContent, expandedText),
            _ => expandedText
        };

        AtomicIo.WriteText(desc.McpPrimaryPath, output);
        detail = $"已同步合并 {desc.DisplayName} MCP 配置";
        return true;
    }

    private static bool TryApplyRemoteNativeMemory(
        string normRelPath,
        byte[] contentBytes,
        CloudSyncConfig config,
        Dictionary<string, AgentDescriptor> descriptors,
        Action<string> snapshotBeforeOverwrite,
        out string detail)
    {
        detail = string.Empty;
        var parts = normRelPath.Split('/');
        // memory/native/<agentId>/<bucket>/<file...>
        if (parts.Length < 5) return false;
        var agentId = parts[2];
        var bucket = parts[3];
        var subPath = string.Join(Path.DirectorySeparatorChar, parts.Skip(4));
        if (subPath.Contains("..", StringComparison.Ordinal)) return false;

        if (!descriptors.TryGetValue(agentId, out var desc)) return false;
        var toggle = config.GetOrCreateAgentToggle(agentId);
        if (!toggle.Enabled || !toggle.SyncNativeMemories || !IsAgentDetected(desc)) return false;

        string? baseDir = agentId.Equals("claude", StringComparison.OrdinalIgnoreCase)
            ? (string.IsNullOrWhiteSpace(desc.NativeMemoriesDir) ? null : Path.Combine(desc.NativeMemoriesDir, bucket, "memory"))
            : bucket.Equals("v2", StringComparison.OrdinalIgnoreCase) ? desc.SecondaryNativeMemoriesDir : desc.NativeMemoriesDir;

        if (string.IsNullOrWhiteSpace(baseDir)) return false;
        var targetPath = Path.Combine(baseDir, subPath);
        if (File.Exists(targetPath)) snapshotBeforeOverwrite(targetPath);
        AtomicIo.WriteBytes(targetPath, contentBytes);
        detail = $"已同步原生记忆 {agentId}/{bucket}/{Path.GetFileName(targetPath)}";
        return true;
    }

    private static bool TryApplyRemoteRulesAsset(
        string normRelPath,
        byte[] contentBytes,
        CloudSyncConfig config,
        Dictionary<string, AgentDescriptor> descriptors,
        string home,
        Action<string> snapshotBeforeOverwrite,
        out string detail)
    {
        detail = string.Empty;
        var parts = normRelPath.Split('/');
        // rules-hooks/<agentId>/<...>
        if (parts.Length < 3) return false;
        var agentId = parts[1];
        if (!descriptors.TryGetValue(agentId, out var desc)) return false;
        var toggle = config.GetOrCreateAgentToggle(agentId);
        if (!toggle.Enabled || !toggle.SyncRulesAndHooks || !IsAgentDetected(desc)) return false;

        string? targetPath = null;
        if (parts[2].Equals("hooks", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(desc.HooksOrManifestFile))
            targetPath = desc.HooksOrManifestFile;
        else if (parts[2].Equals("rules", StringComparison.OrdinalIgnoreCase) && parts.Length >= 4 && !string.IsNullOrWhiteSpace(desc.RulesDirOrFile))
            targetPath = Path.Combine(desc.RulesDirOrFile, parts[3]);
        else if (!string.IsNullOrWhiteSpace(desc.RulesDirOrFile) && !Directory.Exists(desc.RulesDirOrFile))
            targetPath = desc.RulesDirOrFile;

        if (string.IsNullOrWhiteSpace(targetPath)) return false;

        var rawText = Encoding.UTF8.GetString(contentBytes).TrimStart('\uFEFF');
        var isJson = targetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var expanded = CloudSyncFilter.ExpandUserHomeOnDownload(rawText, isJson, home);
        if (File.Exists(targetPath)) snapshotBeforeOverwrite(targetPath);
        AtomicIo.WriteText(targetPath, expanded);
        detail = $"已同步规则/Hook {desc.DisplayName}/{Path.GetFileName(targetPath)}";
        return true;
    }

    private static void AddSimpleFileAsset(
        Dictionary<string, LocalSyncAsset> assets,
        string relPath,
        string category,
        string agentId,
        string fullPath,
        bool encrypt,
        string? normalizeHome = null)
    {
        try
        {
            byte[] bytes;
            if (!string.IsNullOrWhiteSpace(normalizeHome))
            {
                var txt = CloudSyncFilter.NormalizeUserHomeForUpload(AtomicIo.ReadTextShared(fullPath), normalizeHome);
                bytes = AtomicIo.Utf8NoBom.GetBytes(txt);
            }
            else
            {
                bytes = AtomicIo.ReadBytesShared(fullPath);
            }

            assets[relPath] = new LocalSyncAsset
            {
                RelPath = relPath,
                Category = category,
                AgentId = agentId,
                Bytes = bytes,
                Sha256 = CloudSyncCrypto.ComputeSha256Hex(bytes),
                MtimeUtc = File.GetLastWriteTimeUtc(fullPath),
                ShouldEncryptWhenPassphraseEnabled = encrypt,
                LocalSourcePaths = [fullPath]
            };
        }
        catch { }
    }

    private static int CountNativeMemoryFiles(AgentDescriptor desc)
    {
        int total = 0;
        if (desc.Id.Equals("claude", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(desc.NativeMemoriesDir) || !Directory.Exists(desc.NativeMemoriesDir)) return 0;
            try
            {
                foreach (var projDir in Directory.EnumerateDirectories(desc.NativeMemoriesDir))
                {
                    var memDir = Path.Combine(projDir, "memory");
                    if (Directory.Exists(memDir))
                        total += Directory.EnumerateFiles(memDir, "*.md", SearchOption.AllDirectories).Count();
                }
            }
            catch { }
            return total;
        }
        foreach (var d in new[] { desc.NativeMemoriesDir, desc.SecondaryNativeMemoriesDir })
        {
            if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                try { total += Directory.EnumerateFiles(d, "*.md", SearchOption.TopDirectoryOnly).Count(); } catch { }
        }
        return total;
    }

    private static IEnumerable<string> SafeEnumerateSkillTextFilesForSnapshot(string skillDir)
    {
        var list = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(skillDir, "*", SearchOption.TopDirectoryOnly))
            {
                var fi = new FileInfo(f);
                if (fi.Exists && fi.Length <= 2 * 1024 * 1024) list.Add(f);
            }
        }
        catch { }
        return list;
    }

    private static string ExtractOpenCodeMcp(string jsoncText)
    {
        if (string.IsNullOrWhiteSpace(jsoncText)) return string.Empty;
        try
        {
            var node = JsonNode.Parse(jsoncText, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
            if (node is null || !node.TryGetPropertyValue("mcp", out var mcp) || mcp is not JsonObject mcpObj || mcpObj.Count == 0)
                return string.Empty;
            return new JsonObject { ["mcp"] = mcpObj.DeepClone() }.ToJsonString(JsonRead.Indented) + "\r\n";
        }
        catch { return string.Empty; }
    }

    private static string MergeOpenCodeMcp(string existingJsonc, string syncedMcpJson)
    {
        JsonObject target;
        try
        {
            target = (string.IsNullOrWhiteSpace(existingJsonc)
                ? null
                : JsonNode.Parse(existingJsonc, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })) as JsonObject ?? new JsonObject();
        }
        catch { target = new JsonObject(); }

        var incoming = JsonNode.Parse(syncedMcpJson, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        if (incoming is not null && incoming.TryGetPropertyValue("mcp", out var mcp) && mcp is JsonObject incomingMcp)
        {
            var existingMcp = target.TryGetPropertyValue("mcp", out var ex) && ex is JsonObject eo ? eo : new JsonObject();
            foreach (var kv in incomingMcp) existingMcp[kv.Key] = kv.Value?.DeepClone();
            target["mcp"] = existingMcp;
        }
        return target.ToJsonString(JsonRead.Indented) + "\r\n";
    }

    private static void StripSensitiveJsonProperties(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            var keysToRemove = new List<string>();
            foreach (var kv in obj)
            {
                if (Regex.IsMatch(kv.Key, @"(api[_-]?key|token|secret|password|cookie|authorization)", RegexOptions.IgnoreCase))
                    keysToRemove.Add(kv.Key);
                else if (kv.Value is not null)
                    StripSensitiveJsonProperties(kv.Value);
            }
            foreach (var k in keysToRemove) obj.Remove(k);
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
                if (item is not null) StripSensitiveJsonProperties(item);
        }
    }

    private static List<string> SplitTopLevelYamlBlocks(string yaml)
    {
        var blocks = new List<string>();
        if (string.IsNullOrWhiteSpace(yaml)) return blocks;
        var lines = NormalizeLines(yaml);
        var current = new List<string>();
        bool insideManagedComment = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("# >>>", StringComparison.Ordinal))
            {
                FlushCurrent(blocks, current);
                insideManagedComment = true;
                current.Add(line);
                continue;
            }
            if (insideManagedComment)
            {
                current.Add(line);
                if (trimmed.StartsWith("# <<<", StringComparison.Ordinal))
                {
                    insideManagedComment = false;
                    FlushCurrent(blocks, current);
                }
                continue;
            }

            if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && line.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushCurrent(blocks, current);
            }
            current.Add(line);
        }
        FlushCurrent(blocks, current);
        return blocks;

        static void FlushCurrent(List<string> dst, List<string> cur)
        {
            if (cur.Count == 0) return;
            var txt = string.Join("\r\n", cur);
            if (!string.IsNullOrWhiteSpace(txt)) dst.Add(txt);
            cur.Clear();
        }
    }

    private static string[] NormalizeLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static bool TryParseTomlTableHeader(string line, out string tableName)
    {
        tableName = string.Empty;
        var t = line.Trim();
        if (t.Length < 3 || t[0] != '[') return false;
        bool isArray = t.StartsWith("[[", StringComparison.Ordinal);
        int closeIdx = isArray ? t.IndexOf("]]", 2, StringComparison.Ordinal) : t.IndexOf(']', 1);
        if (closeIdx <= (isArray ? 2 : 1)) return false;
        // Ensure nothing except comment follows closing bracket
        var tail = t[(closeIdx + (isArray ? 2 : 1))..].Trim();
        if (tail.Length > 0 && !tail.StartsWith('#')) return false;
        tableName = t[(isArray ? 2 : 1)..closeIdx].Trim();
        return tableName.Length > 0;
    }

    private static bool IsCodexMcpHeader(string tableName) =>
        tableName.Equals("mcp_servers", StringComparison.OrdinalIgnoreCase)
        || tableName.StartsWith("mcp_servers.", StringComparison.OrdinalIgnoreCase);

    private static string? ExpandEnvPath(string? path, string home)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim();
        if (p.StartsWith("~/", StringComparison.Ordinal) || p.StartsWith("~\\", StringComparison.Ordinal))
            p = Path.Combine(home, p[2..]);
        p = Environment.ExpandEnvironmentVariables(p);
        return Path.GetFullPath(p);
    }

    private static string? FirstNonEmptyDir(params string?[] paths)
    {
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            return Path.HasExtension(p) ? Path.GetDirectoryName(p) : p;
        }
        return null;
    }

    private static string SanitizeSlug(string input)
    {
        var sb = new StringBuilder();
        foreach (var ch in input.Trim().ToLowerInvariant())
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_') sb.Append(ch);
        return sb.Length == 0 ? "agent" : sb.ToString();
    }

    // =========================================================================
    // Saved Accounts Cloud Sync (Codex & Antigravity Vaults)
    // =========================================================================

    private sealed class PortableCloudAntigravityAccount
    {
        public string AccountKey { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public string RefreshToken { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
        public string? IdToken { get; set; }
        public long ExpiryTimestampSeconds { get; set; }
        public string? ProjectId { get; set; }
        public string? SubscriptionTier { get; set; }
        public bool IsGcpTos { get; set; }
        public bool IsGcpTosProbed { get; set; }
        public string? OAuthClientKey { get; set; }
        public string? GrantedScopes { get; set; }
        public string? Notes { get; set; }
        public List<string> Tags { get; set; } = [];
        public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
    }

    private static void ScanSavedAccounts(string home, string? appDataOverride, CloudSyncConfig config, Dictionary<string, LocalSyncAsset> assets)
    {
        // 1. Codex saved accounts (+ capture active ~/.codex/auth.json if present)
        if (config.SyncAccounts)
        try
        {
            var codexHome = Path.Combine(home, ".codex");
            if (File.Exists(CodexAuthVault.GetAuthJsonPath(codexHome)))
                CodexAuthVault.InspectAndSyncBackup(codexHome, appDataOverride, allowEmbeddedSeed: false, settings: null);

            var codexDir = CodexAuthVault.GetAccountsDir(appDataOverride);
            if (Directory.Exists(codexDir))
            {
                foreach (var file in Directory.EnumerateFiles(codexDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    var key = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(key) || key.StartsWith("_", StringComparison.Ordinal)) continue;
                    if (!CodexAuthVault.TryBuildPortableAccountBytesForSync(file, out var bytes) || bytes.Length == 0) continue;

                    var relPath = $"accounts/codex/{key}.json";
                    assets[relPath] = new LocalSyncAsset
                    {
                        RelPath = relPath,
                        Category = "accounts",
                        AgentId = "codex",
                        Bytes = bytes,
                        Sha256 = CloudSyncCrypto.ComputeSha256Hex(bytes),
                        MtimeUtc = File.GetLastWriteTimeUtc(file),
                        ShouldEncryptWhenPassphraseEnabled = true,
                        LocalSourcePaths = [file]
                    };
                }
            }

            var codexMeta = CodexAuthVault.LoadAllAccountMetadata(appDataOverride);
            if (codexMeta.Count > 0)
            {
                var sorted = new SortedDictionary<string, CodexAccountMetadata>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in codexMeta)
                {
                    sorted[kv.Key] = new CodexAccountMetadata
                    {
                        Notes = string.IsNullOrWhiteSpace(kv.Value.Notes) ? null : kv.Value.Notes.Trim(),
                        Tags = (kv.Value.Tags ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList()
                    };
                }
                var metaBytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(sorted, JsonRead.Indented));
                const string metaRel = "accounts/codex/_meta.json";
                assets[metaRel] = new LocalSyncAsset
                {
                    RelPath = metaRel,
                    Category = "accounts",
                    AgentId = "codex",
                    Bytes = metaBytes,
                    Sha256 = CloudSyncCrypto.ComputeSha256Hex(metaBytes),
                    MtimeUtc = DateTime.UtcNow,
                    ShouldEncryptWhenPassphraseEnabled = true
                };
            }
        }
        catch { }

        // 2. Antigravity saved accounts (opt-in only; disabled by default to prevent cross-device OAuth token reuse)
        if (config.SyncAntigravityAccounts)
        try
        {
            var agDir = AntigravityVault.GetAccountsDir(appDataOverride);
            foreach (var rec in AntigravityVault.LoadAllRecords(appDataOverride, includePendingOAuth: false))
            {
                if (string.IsNullOrWhiteSpace(rec.RefreshToken) || string.IsNullOrWhiteSpace(rec.AccountKey)) continue;
                var portable = new PortableCloudAntigravityAccount
                {
                    AccountKey = rec.AccountKey,
                    Email = rec.Email ?? string.Empty,
                    DisplayName = rec.DisplayName,
                    RefreshToken = rec.RefreshToken,
                    AccessToken = rec.AccessToken ?? string.Empty,
                    IdToken = rec.IdToken,
                    ExpiryTimestampSeconds = rec.ExpiryTimestampSeconds,
                    ProjectId = AntigravityVault.NormalizeProjectId(rec.ProjectId),
                    SubscriptionTier = rec.SubscriptionTier,
                    IsGcpTos = rec.IsGcpTos,
                    IsGcpTosProbed = rec.IsGcpTosProbed,
                    OAuthClientKey = rec.OAuthClientKey,
                    GrantedScopes = rec.GrantedScopes,
                    Notes = string.IsNullOrWhiteSpace(rec.Notes) ? null : rec.Notes.Trim(),
                    Tags = (rec.Tags ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                    AddedAtUtc = rec.AddedAtUtc
                };
                var bytes = AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(portable, JsonRead.Indented));
                var slotPath = Path.Combine(agDir, rec.AccountKey + ".json");
                var relPath = $"accounts/antigravity/{rec.AccountKey}.json";
                assets[relPath] = new LocalSyncAsset
                {
                    RelPath = relPath,
                    Category = "accounts",
                    AgentId = "antigravity",
                    Bytes = bytes,
                    Sha256 = CloudSyncCrypto.ComputeSha256Hex(bytes),
                    MtimeUtc = File.Exists(slotPath) ? File.GetLastWriteTimeUtc(slotPath) : rec.AddedAtUtc,
                    ShouldEncryptWhenPassphraseEnabled = true,
                    LocalSourcePaths = File.Exists(slotPath) ? [slotPath] : []
                };
            }
        }
        catch { }
    }

    private static bool TryApplyRemoteAccountAsset(
        string normRelPath,
        byte[] contentBytes,
        CloudSyncConfig config,
        string home,
        string? appDataOverride,
        Action<string> snapshotBeforeOverwrite,
        out string detail)
    {
        detail = string.Empty;
        if (!config.SyncAccounts && !config.SyncAntigravityAccounts)
        {
            detail = "已禁用已登录账号云同步";
            return false;
        }

        // 1. Codex account metadata (_meta.json)
        if (normRelPath.Equals("accounts/codex/_meta.json", StringComparison.OrdinalIgnoreCase))
        {
            if (!config.SyncAccounts) { detail = "已禁用 Codex 账号云同步"; return false; }
            try
            {
                var incoming = JsonSerializer.Deserialize<Dictionary<string, CodexAccountMetadata>>(contentBytes, JsonRead.Indented);
                if (incoming is null || incoming.Count == 0)
                {
                    detail = "云端 Codex 账号元数据为空";
                    return false;
                }
                int merged = 0;
                foreach (var kv in incoming)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null) continue;
                    var local = CodexAuthVault.GetAccountMetadata(kv.Key, appDataOverride);
                    var notes = !string.IsNullOrWhiteSpace(kv.Value.Notes) ? kv.Value.Notes.Trim() : local.Notes;
                    var tags = (local.Tags ?? []).Concat(kv.Value.Tags ?? [])
                        .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (CodexAuthVault.UpdateAccountMetadata(kv.Key, notes, tags, appDataOverride)) merged++;
                }
                detail = $"已同步 Codex 账号备注/标签（{merged} 项）";
                return merged > 0;
            }
            catch (Exception ex)
            {
                detail = $"解析 Codex 元数据失败：{ex.Message}";
                return false;
            }
        }

        // 2. Codex account credential (accounts/codex/<key>.json)
        if (normRelPath.StartsWith("accounts/codex/", StringComparison.OrdinalIgnoreCase) && normRelPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            if (!config.SyncAccounts) { detail = "已禁用 Codex 账号云同步"; return false; }
            var fileName = Path.GetFileName(normRelPath);
            var existingSlot = Path.Combine(CodexAuthVault.GetAccountsDir(appDataOverride), fileName);
            if (File.Exists(existingSlot)) snapshotBeforeOverwrite(existingSlot);

            var codexHome = Path.Combine(home, ".codex");
            var settings = SwitcherSettings.Load(appDataOverride);
            var jsonText = Encoding.UTF8.GetString(contentBytes);
            if (CodexAuthVault.TryImportAuthJsonContent(jsonText, codexHome, appDataOverride, settings, selectIfNoneSelected: true, out var msg, out _))
            {
                detail = $"已同步 Codex 账号：{msg}";
                return true;
            }
            detail = $"导入云端 Codex 账号失败：{msg}";
            return false;
        }

        // 3. Antigravity account credential (accounts/antigravity/<key>.json)
        if (normRelPath.StartsWith("accounts/antigravity/", StringComparison.OrdinalIgnoreCase) && normRelPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            if (!config.SyncAntigravityAccounts)
            {
                detail = "已默认关闭反重力令牌跨设备同步（防多 IP 复用风险）";
                return false;
            }
            try
            {
                var dto = JsonSerializer.Deserialize<PortableCloudAntigravityAccount>(contentBytes, JsonRead.Indented);
                if (dto is null || string.IsNullOrWhiteSpace(dto.RefreshToken))
                {
                    detail = "云端反重力账号缺少 refresh_token";
                    return false;
                }

                var ex = (!string.IsNullOrWhiteSpace(dto.AccountKey) ? AntigravityVault.LoadAccount(dto.AccountKey, appDataOverride) : null)
                    ?? (!string.IsNullOrWhiteSpace(dto.Email) ? AntigravityVault.FindByEmail(dto.Email, appDataOverride, includePendingOAuth: true) : null)
                    ?? AntigravityVault.FindByRefreshToken(dto.RefreshToken, appDataOverride);

                if (ex is not null)
                {
                    var exPath = Path.Combine(AntigravityVault.GetAccountsDir(appDataOverride), ex.AccountKey + ".json");
                    if (File.Exists(exPath)) snapshotBeforeOverwrite(exPath);
                }

                bool keepLocalFresherAccess = ex is not null
                    && !string.IsNullOrWhiteSpace(ex.AccessToken)
                    && string.Equals(ex.RefreshToken?.Trim(), dto.RefreshToken.Trim(), StringComparison.Ordinal)
                    && ex.ExpiryTimestampSeconds > dto.ExpiryTimestampSeconds;

                var mergedTags = (ex?.Tags ?? []).Concat(dto.Tags ?? [])
                    .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();

                var mergedRec = new AntigravityAccountRecord
                {
                    AccountKey = ex?.AccountKey ?? (!string.IsNullOrWhiteSpace(dto.AccountKey) ? dto.AccountKey : AntigravityVault.ComputeAccountKey(dto.Email, dto.RefreshToken)),
                    Email = !string.IsNullOrWhiteSpace(dto.Email) ? dto.Email.Trim() : (ex?.Email ?? string.Empty),
                    DisplayName = !string.IsNullOrWhiteSpace(dto.DisplayName) ? dto.DisplayName : ex?.DisplayName,
                    RefreshToken = dto.RefreshToken.Trim(),
                    AccessToken = keepLocalFresherAccess ? ex!.AccessToken : (!string.IsNullOrWhiteSpace(dto.AccessToken) ? dto.AccessToken : (ex?.AccessToken ?? string.Empty)),
                    IdToken = !string.IsNullOrWhiteSpace(dto.IdToken) ? dto.IdToken : ex?.IdToken,
                    ExpiryTimestampSeconds = keepLocalFresherAccess ? ex!.ExpiryTimestampSeconds : Math.Max(dto.ExpiryTimestampSeconds, ex?.ExpiryTimestampSeconds ?? 0),
                    ProjectId = AntigravityVault.NormalizeProjectId(dto.ProjectId ?? ex?.ProjectId),
                    SubscriptionTier = !string.IsNullOrWhiteSpace(dto.SubscriptionTier) ? dto.SubscriptionTier : ex?.SubscriptionTier,
                    IsGcpTos = dto.IsGcpTosProbed ? dto.IsGcpTos : (ex?.IsGcpTos ?? dto.IsGcpTos),
                    IsGcpTosProbed = dto.IsGcpTosProbed || (ex?.IsGcpTosProbed ?? false),
                    OAuthClientKey = !string.IsNullOrWhiteSpace(dto.OAuthClientKey) ? dto.OAuthClientKey : ex?.OAuthClientKey,
                    GrantedScopes = !string.IsNullOrWhiteSpace(dto.GrantedScopes) ? dto.GrantedScopes : ex?.GrantedScopes,
                    IsPendingOAuth = false,
                    IsForbidden = ex?.IsForbidden ?? false,
                    ForbiddenReason = ex?.ForbiddenReason,
                    ValidationUrl = ex?.ValidationUrl,
                    Notes = !string.IsNullOrWhiteSpace(dto.Notes) ? dto.Notes.Trim() : ex?.Notes,
                    Tags = mergedTags,
                    LastQuotaError = ex?.LastQuotaError,
                    LastQuotaErrorAtUtc = ex?.LastQuotaErrorAtUtc,
                    AvailableAiCredits = ex?.AvailableAiCredits,
                    PersistedQuota = ex?.PersistedQuota,
                    AddedAtUtc = ex is not null && ex.AddedAtUtc < dto.AddedAtUtc ? ex.AddedAtUtc : dto.AddedAtUtc,
                    LastUsedAtUtc = ex?.LastUsedAtUtc
                };

                AntigravityVault.SaveAccount(mergedRec, appDataOverride);
                var settings = SwitcherSettings.Load(appDataOverride);
                if (string.IsNullOrWhiteSpace(settings.SelectedAntigravityAccountKey))
                {
                    settings.SelectedAntigravityAccountKey = mergedRec.AccountKey;
                    settings.TrySave(appDataOverride);
                }

                detail = $"已同步反重力账号：{mergedRec.DisplayLabel}";
                return true;
            }
            catch (Exception ex)
            {
                detail = $"导入云端反重力账号失败：{ex.Message}";
                return false;
            }
        }

        detail = $"未知云端账号路径：{normRelPath}";
        return false;
    }
}
