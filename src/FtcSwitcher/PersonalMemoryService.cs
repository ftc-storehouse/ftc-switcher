using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record MemoryMergeSummary(
    PersonalMemoryDocument MergedDocument,
    int AddedFromRemote,
    int UpdatedFromRemote,
    int ConflictsResolved,
    bool LocalChanged);

/// <summary>
/// Manages the unified "About Me" personal memory vault (<c>about-me.json</c> + rendered <c>about-me.md</c>),
/// entry-level conflict-free merging with tombstones, and non-destructive managed-block injection
/// across all detected/enabled AI Agents (<c>GEMINI.md</c>, <c>AGENTS.md</c>, <c>CLAUDE.md</c>,
/// DeepSeek Harness <c>USER.md</c>/<c>AGENTS.md</c>, Cursor, Trae, OpenCode, WorkBuddy, and custom agents).
/// </summary>
internal static class PersonalMemoryService
{
    public const string BlockStartMarker = "<!-- FTC-SWITCHER-PERSONAL-MEMORY:START -->";
    public const string BlockEndMarker = "<!-- FTC-SWITCHER-PERSONAL-MEMORY:END -->";

    public static string GetCategoryDisplayName(PersonalMemoryCategory category) => category switch
    {
        PersonalMemoryCategory.Identity => "身份与背景",
        PersonalMemoryCategory.Preferences => "沟通与开发偏好",
        PersonalMemoryCategory.Projects => "长期项目与环境",
        PersonalMemoryCategory.Workflow => "工作流与避坑备忘",
        _ => "其他个人事实"
    };

    public static PersonalMemoryCategory ParseCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return PersonalMemoryCategory.Preferences;
        var t = raw.Trim();
        if (Enum.TryParse<PersonalMemoryCategory>(t, ignoreCase: true, out var parsed))
            return parsed;
        return t switch
        {
            "身份与背景" or "身份" or "背景" or "profile" => PersonalMemoryCategory.Identity,
            "沟通与开发偏好" or "偏好" or "习惯" or "style" => PersonalMemoryCategory.Preferences,
            "长期项目与环境" or "项目" or "环境" or "project" => PersonalMemoryCategory.Projects,
            "工作流与避坑备忘" or "工作流" or "规则" or "备忘" or "workflow" => PersonalMemoryCategory.Workflow,
            _ => PersonalMemoryCategory.Facts
        };
    }

    public static PersonalMemoryDocument Load(string? appDataOverride = null)
    {
        var path = CloudSyncPaths.GetMemoryJsonPath(appDataOverride);
        try
        {
            if (!File.Exists(path)) return new PersonalMemoryDocument();
            var doc = JsonSerializer.Deserialize<PersonalMemoryDocument>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
            if (doc is null) return new PersonalMemoryDocument();
            doc.Entries ??= [];
            foreach (var e in doc.Entries)
            {
                e.Tags ??= [];
                if (string.IsNullOrWhiteSpace(e.Id)) e.Id = Guid.NewGuid().ToString("N");
            }
            return doc;
        }
        catch
        {
            return new PersonalMemoryDocument();
        }
    }

    public static void Save(PersonalMemoryDocument doc, string? appDataOverride = null)
    {
        doc.UpdatedUtc = DateTime.UtcNow;
        doc.Entries ??= [];
        AtomicIo.WriteText(CloudSyncPaths.GetMemoryJsonPath(appDataOverride), JsonSerializer.Serialize(doc, JsonRead.Indented));
        AtomicIo.WriteText(CloudSyncPaths.GetMemoryMarkdownPath(appDataOverride), RenderStandaloneMarkdown(doc));
    }

    public static PersonalMemoryEntry UpsertEntry(
        PersonalMemoryDocument doc,
        string? existingId,
        PersonalMemoryCategory category,
        string title,
        string content,
        IEnumerable<string>? tags = null,
        bool pinned = false,
        bool enabled = true,
        string source = "local")
    {
        var now = DateTime.UtcNow;
        var cleanTags = (tags ?? [])
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        PersonalMemoryEntry? entry = null;
        if (!string.IsNullOrWhiteSpace(existingId))
            entry = doc.Entries.FirstOrDefault(e => e.Id.Equals(existingId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            entry = new PersonalMemoryEntry
            {
                Id = string.IsNullOrWhiteSpace(existingId) ? Guid.NewGuid().ToString("N") : existingId.Trim(),
                CreatedUtc = now
            };
            doc.Entries.Add(entry);
        }

        entry.Category = category;
        entry.Title = (title ?? string.Empty).Trim();
        entry.Content = (content ?? string.Empty).Trim();
        entry.Tags = cleanTags;
        entry.Pinned = pinned;
        entry.Enabled = enabled;
        entry.Deleted = false;
        entry.UpdatedUtc = now;
        entry.Source = string.IsNullOrWhiteSpace(source) ? "local" : source.Trim();
        doc.UpdatedUtc = now;
        return entry;
    }

    public static bool SoftDeleteEntry(PersonalMemoryDocument doc, string id)
    {
        var entry = doc.Entries.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Deleted) return false;
        entry.Deleted = true;
        entry.UpdatedUtc = DateTime.UtcNow;
        doc.UpdatedUtc = entry.UpdatedUtc;
        return true;
    }

    /// <summary>
    /// Entry-level merge by <see cref="PersonalMemoryEntry.Id"/> using <c>UpdatedUtc</c> last-write-wins
    /// with tombstone preservation so new entries created on different computers never overwrite each other.
    /// </summary>
    public static MemoryMergeSummary MergeDocuments(PersonalMemoryDocument local, PersonalMemoryDocument remote)
    {
        var mergedMap = new Dictionary<string, PersonalMemoryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in local.Entries)
            mergedMap[e.Id] = e.Clone();

        int added = 0, updated = 0, conflicts = 0;
        bool localChanged = false;

        foreach (var r in remote.Entries)
        {
            if (string.IsNullOrWhiteSpace(r.Id)) continue;
            if (!mergedMap.TryGetValue(r.Id, out var l))
            {
                mergedMap[r.Id] = r.Clone();
                added++;
                localChanged = true;
                continue;
            }

            if (EntriesEquivalent(l, r))
            {
                // Preserve NotionPageId if remote knows it and local doesn't
                if (string.IsNullOrWhiteSpace(l.NotionPageId) && !string.IsNullOrWhiteSpace(r.NotionPageId))
                {
                    l.NotionPageId = r.NotionPageId;
                    localChanged = true;
                }
                continue;
            }

            // Both exist and differ -> pick newer UpdatedUtc
            if (r.UpdatedUtc > l.UpdatedUtc)
            {
                var winner = r.Clone();
                if (string.IsNullOrWhiteSpace(winner.NotionPageId)) winner.NotionPageId = l.NotionPageId;
                mergedMap[r.Id] = winner;
                updated++;
                if (l.UpdatedUtc > DateTime.MinValue) conflicts++;
                localChanged = true;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(l.NotionPageId) && !string.IsNullOrWhiteSpace(r.NotionPageId))
                {
                    l.NotionPageId = r.NotionPageId;
                    localChanged = true;
                }
                if (r.UpdatedUtc != l.UpdatedUtc) conflicts++;
            }
        }

        var mergedEntries = mergedMap.Values
            .OrderByDescending(e => e.Pinned)
            .ThenBy(e => e.Category)
            .ThenBy(e => e.CreatedUtc)
            .ToList();

        var latestUtc = mergedEntries.Count > 0
            ? mergedEntries.Max(e => e.UpdatedUtc)
            : (local.UpdatedUtc >= remote.UpdatedUtc ? local.UpdatedUtc : remote.UpdatedUtc);

        var mergedDoc = new PersonalMemoryDocument
        {
            Version = Math.Max(local.Version, remote.Version),
            UpdatedUtc = latestUtc,
            Entries = mergedEntries
        };

        return new MemoryMergeSummary(mergedDoc, added, updated, conflicts, localChanged);
    }

    public static string RenderManagedBlock(PersonalMemoryDocument doc)
    {
        var active = (doc.Entries ?? [])
            .Where(e => !e.Deleted && e.Enabled && (!string.IsNullOrWhiteSpace(e.Title) || !string.IsNullOrWhiteSpace(e.Content)))
            .OrderByDescending(e => e.Pinned)
            .ThenBy(e => e.Category)
            .ThenBy(e => e.CreatedUtc)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine(BlockStartMarker);
        sb.AppendLine("## 关于用户的长期记忆（由 FTC Switcher 自动云同步）");
        sb.AppendLine();

        if (active.Count == 0)
        {
            sb.AppendLine("_（尚未添加启用的个人记忆条目，可在 FTC Switcher「云同步与我的记忆」中管理）_");
        }
        else
        {
            foreach (var cat in Enum.GetValues<PersonalMemoryCategory>())
            {
                var group = active.Where(e => e.Category == cat).ToList();
                if (group.Count == 0) continue;
                sb.AppendLine($"### {GetCategoryDisplayName(cat)}");
                foreach (var item in group)
                {
                    var pinMark = item.Pinned ? "[置顶] " : "";
                    var tagSuffix = item.Tags is { Count: > 0 } ? $" `[{string.Join(", ", item.Tags)}]`" : "";
                    if (!string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Content))
                    {
                        var normalizedContent = item.Content.Replace("\r\n", "\n").Replace("\n", "\n  ");
                        sb.AppendLine($"- **{pinMark}{item.Title}**{tagSuffix}：{normalizedContent}");
                    }
                    else
                    {
                        var single = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Content;
                        sb.AppendLine($"- {pinMark}{single}{tagSuffix}");
                    }
                }
                sb.AppendLine();
            }
        }

        sb.Append(BlockEndMarker);
        return sb.ToString();
    }

    public static string RenderStandaloneMarkdown(PersonalMemoryDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# FTC Switcher · 关于我的长期记忆");
        sb.AppendLine();
        sb.AppendLine($"> 最后更新（UTC）：{doc.UpdatedUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine();
        sb.AppendLine(RenderManagedBlock(doc));
        return sb.ToString();
    }

    /// <summary>
    /// Non-destructively injects or updates ONLY the content between
    /// <see cref="BlockStartMarker"/> and <see cref="BlockEndMarker"/> inside a target Markdown file,
    /// preserving 100% of user rules outside the markers.
    /// </summary>
    public static string MergeManagedBlockIntoText(string existingContent, string renderedBlock)
    {
        var existing = (existingContent ?? string.Empty).TrimStart('\uFEFF');
        var startIdx = existing.IndexOf(BlockStartMarker, StringComparison.Ordinal);
        var endIdx = startIdx >= 0 ? existing.IndexOf(BlockEndMarker, startIdx, StringComparison.Ordinal) : -1;

        if (startIdx >= 0 && endIdx >= startIdx)
        {
            var before = existing[..startIdx];
            var after = existing[(endIdx + BlockEndMarker.Length)..];
            var result = before + renderedBlock + after;
            return result.EndsWith('\n') ? result : result + Environment.NewLine;
        }

        if (string.IsNullOrWhiteSpace(existing))
            return renderedBlock + Environment.NewLine;

        var trimmed = existing.TrimEnd('\r', '\n');
        return trimmed + Environment.NewLine + Environment.NewLine + renderedBlock + Environment.NewLine;
    }

    /// <summary>
    /// Injects the rendered personal memory block into all detected &amp; enabled Agent global instruction files.
    /// </summary>
    public static List<string> InjectIntoAllEnabledAgents(
        PersonalMemoryDocument doc,
        CloudSyncConfig config,
        Action<string>? snapshotBeforeOverwrite = null,
        string? userHomeOverride = null)
    {
        var injected = new List<string>();
        if (!config.SyncPersonalMemory) return injected;

        var activeCount = doc.Entries.Count(e => !e.Deleted && e.Enabled && (!string.IsNullOrWhiteSpace(e.Title) || !string.IsNullOrWhiteSpace(e.Content)));
        var block = RenderManagedBlock(doc);

        foreach (var desc in AgentSyncAdapters.BuildDescriptors(config, userHomeOverride))
        {
            var toggle = config.GetOrCreateAgentToggle(desc.Id);
            if (!toggle.Enabled || !toggle.InjectPersonalMemory || !AgentSyncAdapters.IsAgentDetected(desc))
                continue;

            var targets = new List<string>();
            if (!string.IsNullOrWhiteSpace(desc.MemoryInjectPath))
                targets.Add(desc.MemoryInjectPath);
            if (!string.IsNullOrWhiteSpace(desc.SecondaryMemoryInjectPath) && File.Exists(desc.SecondaryMemoryInjectPath))
                targets.Add(desc.SecondaryMemoryInjectPath);

            foreach (var targetPath in targets.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var exists = File.Exists(targetPath);
                    // Avoid creating new files if user hasn't added any personal memory yet
                    if (!exists && activeCount == 0) continue;

                    var existing = exists ? AtomicIo.ReadTextShared(targetPath) : string.Empty;
                    var updated = MergeManagedBlockIntoText(existing, block);
                    if (exists && string.Equals(existing.Replace("\r\n", "\n"), updated.Replace("\r\n", "\n"), StringComparison.Ordinal))
                    {
                        injected.Add($"{desc.DisplayName} ({Path.GetFileName(targetPath)})");
                        continue;
                    }

                    if (exists) snapshotBeforeOverwrite?.Invoke(targetPath);
                    AtomicIo.WriteText(targetPath, updated);
                    injected.Add($"{desc.DisplayName} ({Path.GetFileName(targetPath)})");
                }
                catch { }
            }
        }

        return injected;
    }

    private static bool EntriesEquivalent(PersonalMemoryEntry a, PersonalMemoryEntry b) =>
        a.Category == b.Category
        && string.Equals(a.Title, b.Title, StringComparison.Ordinal)
        && string.Equals(a.Content, b.Content, StringComparison.Ordinal)
        && a.Pinned == b.Pinned
        && a.Enabled == b.Enabled
        && a.Deleted == b.Deleted
        && (a.Tags ?? []).SequenceEqual(b.Tags ?? [], StringComparer.OrdinalIgnoreCase);
}
