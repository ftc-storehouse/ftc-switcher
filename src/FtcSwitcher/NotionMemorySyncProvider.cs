using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record NotionMemorySyncResult(bool Success, string Message, int PulledCount, int PushedCount, string? DatabaseId);

/// <summary>
/// Optional zero-dependency Notion REST API provider (2022-06-28) for bidirectional syncing of
/// "About Me" personal memories via a structured <c>FTC Personal Memory</c> database created
/// inside a user-shared Notion parent page.
/// </summary>
internal sealed class NotionMemorySyncProvider
{
    private const string NotionApiBase = "https://api.notion.com/v1";
    private const string NotionApiVersion = "2022-06-28";
    private const string DefaultDatabaseTitle = "FTC Personal Memory";

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(12),
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(30) };

    private readonly HttpClient _http;

    public NotionMemorySyncProvider(HttpClient? httpClientOverride = null)
    {
        _http = httpClientOverride ?? SharedHttp;
    }

    /// <summary>
    /// Extracts a canonical 32-hex / hyphenated Notion Page or Database ID from either a raw ID or full Notion URL.
    /// </summary>
    public static string NormalizeNotionId(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return string.Empty;
        var s = rawInput.Trim();
        var m = Regex.Match(s, @"([0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12})");
        if (!m.Success) return s;
        var hex = m.Groups[1].Value.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (hex.Length != 32) return s;
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    public async Task<(bool Ok, string Message, string? DatabaseId)> TestAndEnsureDatabaseAsync(
        string token,
        string parentPageOrDbId,
        string? existingDatabaseId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return (false, "请填写 Notion Integration Token。", null);

        var normInput = NormalizeNotionId(parentPageOrDbId);
        var normDb = NormalizeNotionId(existingDatabaseId);

        // 1. If existing database ID works, reuse it directly
        if (!string.IsNullOrWhiteSpace(normDb))
        {
            var (okDb, _, _) = await SendNotionJsonAsync(HttpMethod.Get, $"/databases/{normDb}", token, null, ct).ConfigureAwait(false);
            if (okDb) return (true, $"已连接 Notion 记忆库（Database: {normDb[..8]}…）。", normDb);
        }

        if (string.IsNullOrWhiteSpace(normInput))
            return (false, "请填写已共享给 Integration 的 Notion 页面链接或 ID。", null);

        // 2. Check if user directly provided a Database ID
        var (isDirectDb, _, _) = await SendNotionJsonAsync(HttpMethod.Get, $"/databases/{normInput}", token, null, ct).ConfigureAwait(false);
        if (isDirectDb)
            return (true, $"已直接连接 Notion 数据库（{normInput[..8]}…）。", normInput);

        // 3. Verify parent page exists & check child blocks for an existing "FTC Personal Memory" database
        var (okPage, _, pageErr) = await SendNotionJsonAsync(HttpMethod.Get, $"/pages/{normInput}", token, null, ct).ConfigureAwait(false);
        if (!okPage)
            return (false, $"无法访问该 Notion 页面，请确认已在页面右上角 Connections 中添加本 Integration：{pageErr}", null);

        var (okChildren, childrenJson, _) = await SendNotionJsonAsync(HttpMethod.Get, $"/blocks/{normInput}/children?page_size=50", token, null, ct).ConfigureAwait(false);
        if (okChildren && childrenJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(childrenJson);
                if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                {
                    foreach (var blk in results.EnumerateArray())
                    {
                        if (JsonRead.Str(blk, "type") == "child_database"
                            && blk.TryGetProperty("child_database", out var cd)
                            && string.Equals(JsonRead.Str(cd, "title"), DefaultDatabaseTitle, StringComparison.OrdinalIgnoreCase))
                        {
                            var foundId = NormalizeNotionId(JsonRead.Str(blk, "id"));
                            if (!string.IsNullOrWhiteSpace(foundId))
                                return (true, $"已发现现有 Notion 记忆库「{DefaultDatabaseTitle}」。", foundId);
                        }
                    }
                }
            }
            catch { }
        }

        // 4. Auto-create structured FTC Personal Memory database inside parent page
        var createPayload = new JsonObject
        {
            ["parent"] = new JsonObject { ["type"] = "page_id", ["page_id"] = normInput },
            ["title"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = new JsonObject { ["content"] = DefaultDatabaseTitle }
                }
            },
            ["properties"] = new JsonObject
            {
                ["Title"] = new JsonObject { ["title"] = new JsonObject() },
                ["Category"] = new JsonObject
                {
                    ["select"] = new JsonObject
                    {
                        ["options"] = new JsonArray
                        {
                            new JsonObject { ["name"] = "身份与背景", ["color"] = "blue" },
                            new JsonObject { ["name"] = "沟通与开发偏好", ["color"] = "green" },
                            new JsonObject { ["name"] = "长期项目与环境", ["color"] = "purple" },
                            new JsonObject { ["name"] = "工作流与避坑备忘", ["color"] = "orange" },
                            new JsonObject { ["name"] = "其他个人事实", ["color"] = "gray" }
                        }
                    }
                },
                ["Content"] = new JsonObject { ["rich_text"] = new JsonObject() },
                ["Tags"] = new JsonObject { ["multi_select"] = new JsonObject() },
                ["Enabled"] = new JsonObject { ["checkbox"] = new JsonObject() },
                ["Pinned"] = new JsonObject { ["checkbox"] = new JsonObject() },
                ["EntryId"] = new JsonObject { ["rich_text"] = new JsonObject() },
                ["UpdatedUtc"] = new JsonObject { ["rich_text"] = new JsonObject() }
            }
        };

        var (okCreate, createdBody, createErr) = await SendNotionJsonAsync(HttpMethod.Post, "/databases", token, createPayload.ToJsonString(JsonRead.Compact), ct).ConfigureAwait(false);
        if (!okCreate || string.IsNullOrWhiteSpace(createdBody))
            return (false, $"在 Notion 页面创建记忆数据库失败：{createErr}", null);

        using var createdDoc = JsonDocument.Parse(createdBody);
        var dbId = NormalizeNotionId(JsonRead.Str(createdDoc.RootElement, "id"));
        return (true, $"已自动创建 Notion 记忆数据库「{DefaultDatabaseTitle}」。", dbId);
    }

    public async Task<NotionMemorySyncResult> SyncBidirectionalAsync(
        PersonalMemoryDocument localDoc,
        NotionSyncConfig notionConfig,
        CancellationToken ct = default)
    {
        var token = CloudSyncCrypto.UnprotectLocalString(notionConfig.ProtectedToken);
        if (string.IsNullOrWhiteSpace(token))
            return new(false, "Notion Token 未配置或无法解密。", 0, 0, notionConfig.DatabaseId);

        var (okDb, dbMsg, dbId) = await TestAndEnsureDatabaseAsync(token, notionConfig.ParentPageId, notionConfig.DatabaseId, ct).ConfigureAwait(false);
        if (!okDb || string.IsNullOrWhiteSpace(dbId))
            return new(false, dbMsg, 0, 0, notionConfig.DatabaseId);

        notionConfig.DatabaseId = dbId;

        // 1. Pull all active rows from Notion Database
        var (okPull, remoteEntries, pullErr) = await QueryDatabaseEntriesAsync(token, dbId, ct).ConfigureAwait(false);
        if (!okPull)
            return new(false, $"读取 Notion 记忆库失败：{pullErr}", 0, 0, dbId);

        // 2. Entry-level merge Notion -> Local
        var remoteDoc = new PersonalMemoryDocument
        {
            UpdatedUtc = remoteEntries.Count > 0 ? remoteEntries.Max(e => e.UpdatedUtc) : DateTime.MinValue,
            Entries = remoteEntries
        };
        var merge = PersonalMemoryService.MergeDocuments(localDoc, remoteDoc);
        localDoc.Entries = merge.MergedDocument.Entries;
        localDoc.UpdatedUtc = merge.MergedDocument.UpdatedUtc;
        int pulled = merge.AddedFromRemote + merge.UpdatedFromRemote;

        // 3. Push local additions / newer updates / tombstones -> Notion
        var remoteById = remoteEntries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        int pushed = 0;

        foreach (var entry in localDoc.Entries)
        {
            ct.ThrowIfCancellationRequested();
            remoteById.TryGetValue(entry.Id, out var remoteMatch);

            if (entry.Deleted)
            {
                var pageId = entry.NotionPageId ?? remoteMatch?.NotionPageId;
                if (!string.IsNullOrWhiteSpace(pageId) && remoteMatch is not null)
                {
                    var archiveJson = new JsonObject { ["archived"] = true }.ToJsonString(JsonRead.Compact);
                    var (okArch, _, _) = await SendNotionJsonAsync(HttpMethod.Patch, $"/pages/{pageId}", token, archiveJson, ct).ConfigureAwait(false);
                    if (okArch) pushed++;
                }
                continue;
            }

            bool needsPush = remoteMatch is null || entry.UpdatedUtc > remoteMatch.UpdatedUtc.AddSeconds(2);
            if (!needsPush) continue;

            var props = BuildNotionProperties(entry);
            if (remoteMatch is null && string.IsNullOrWhiteSpace(entry.NotionPageId))
            {
                var body = new JsonObject
                {
                    ["parent"] = new JsonObject { ["database_id"] = dbId },
                    ["properties"] = props
                }.ToJsonString(JsonRead.Compact);
                var (okCreate, createResp, _) = await SendNotionJsonAsync(HttpMethod.Post, "/pages", token, body, ct).ConfigureAwait(false);
                if (okCreate && !string.IsNullOrWhiteSpace(createResp))
                {
                    try
                    {
                        using var pd = JsonDocument.Parse(createResp);
                        entry.NotionPageId = NormalizeNotionId(JsonRead.Str(pd.RootElement, "id"));
                    }
                    catch { }
                    pushed++;
                }
            }
            else
            {
                var targetPageId = !string.IsNullOrWhiteSpace(entry.NotionPageId) ? entry.NotionPageId : remoteMatch!.NotionPageId;
                if (string.IsNullOrWhiteSpace(targetPageId)) continue;
                var body = new JsonObject
                {
                    ["archived"] = false,
                    ["properties"] = props
                }.ToJsonString(JsonRead.Compact);
                var (okPatch, _, _) = await SendNotionJsonAsync(HttpMethod.Patch, $"/pages/{targetPageId}", token, body, ct).ConfigureAwait(false);
                if (okPatch)
                {
                    entry.NotionPageId = targetPageId;
                    pushed++;
                }
            }
        }

        notionConfig.LastSyncUtc = DateTime.UtcNow;
        return new(true, $"Notion 记忆同步完成（拉取 {pulled} / 推送 {pushed}）。", pulled, pushed, dbId);
    }

    private async Task<(bool Ok, List<PersonalMemoryEntry> Entries, string Error)> QueryDatabaseEntriesAsync(string token, string databaseId, CancellationToken ct)
    {
        var list = new List<PersonalMemoryEntry>();
        string? cursor = null;

        do
        {
            var payload = new JsonObject { ["page_size"] = 100 };
            if (!string.IsNullOrWhiteSpace(cursor)) payload["start_cursor"] = cursor;

            var (ok, body, err) = await SendNotionJsonAsync(HttpMethod.Post, $"/databases/{databaseId}/query", token, payload.ToJsonString(JsonRead.Compact), ct).ConfigureAwait(false);
            if (!ok || string.IsNullOrWhiteSpace(body))
                return (false, list, err);

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var page in results.EnumerateArray())
                {
                    var parsed = ParseNotionPageToEntry(page);
                    if (parsed is not null) list.Add(parsed);
                }
            }

            var hasMore = JsonRead.Bool(doc.RootElement, "has_more") == true;
            cursor = hasMore ? JsonRead.Str(doc.RootElement, "next_cursor") : null;
        }
        while (!string.IsNullOrWhiteSpace(cursor));

        return (true, list, string.Empty);
    }

    internal static PersonalMemoryEntry? ParseNotionPageToEntry(JsonElement page)
    {
        if (page.ValueKind != JsonValueKind.Object) return null;
        if (JsonRead.Bool(page, "archived") == true) return null;

        var pageId = NormalizeNotionId(JsonRead.Str(page, "id"));
        if (!page.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return null;

        var title = ReadNotionTitle(props, "Title", "标题", "Name");
        var content = ReadNotionRichText(props, "Content", "内容");
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(content))
            return null;

        var entryId = ReadNotionRichText(props, "EntryId");
        if (string.IsNullOrWhiteSpace(entryId))
            entryId = string.IsNullOrWhiteSpace(pageId) ? Guid.NewGuid().ToString("N") : $"notion-{pageId.Replace("-", "")[..12]}";

        var categoryRaw = ReadNotionSelect(props, "Category", "分类");
        var tags = ReadNotionMultiSelect(props, "Tags", "标签");
        var enabled = ReadNotionCheckbox(props, "Enabled", "启用") ?? true;
        var pinned = ReadNotionCheckbox(props, "Pinned", "置顶") ?? false;

        var lastEdited = ParseIsoUtc(JsonRead.Str(page, "last_edited_time")) ?? DateTime.UtcNow;
        var created = ParseIsoUtc(JsonRead.Str(page, "created_time")) ?? lastEdited;
        var storedUpdated = ParseIsoUtc(ReadNotionRichText(props, "UpdatedUtc"));
        // Use the newer of Notion's actual last_edited_time and stored UpdatedUtc so mobile edits always win!
        var effectiveUpdated = storedUpdated.HasValue && storedUpdated.Value > lastEdited ? storedUpdated.Value : lastEdited;

        return new PersonalMemoryEntry
        {
            Id = entryId.Trim(),
            Category = PersonalMemoryService.ParseCategory(categoryRaw),
            Title = title.Trim(),
            Content = content.Trim(),
            Tags = tags,
            Enabled = enabled,
            Pinned = pinned,
            CreatedUtc = created,
            UpdatedUtc = effectiveUpdated,
            Deleted = false,
            NotionPageId = pageId,
            Source = "notion"
        };
    }

    private static JsonObject BuildNotionProperties(PersonalMemoryEntry entry)
    {
        // Notion rich_text blocks are capped at 2000 chars per segment; chunk safely
        var contentChunks = new JsonArray();
        var text = entry.Content ?? string.Empty;
        if (text.Length == 0)
        {
            contentChunks.Add(new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = "" } });
        }
        else
        {
            for (int i = 0; i < text.Length; i += 1900)
            {
                var part = text.Substring(i, Math.Min(1900, text.Length - i));
                contentChunks.Add(new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = part } });
            }
        }

        var tagArr = new JsonArray();
        foreach (var t in (entry.Tags ?? []).Take(12))
        {
            var clean = t.Replace(",", " ", StringComparison.Ordinal).Trim();
            if (!string.IsNullOrWhiteSpace(clean))
                tagArr.Add(new JsonObject { ["name"] = clean });
        }

        return new JsonObject
        {
            ["Title"] = new JsonObject
            {
                ["title"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = string.IsNullOrWhiteSpace(entry.Title) ? "未命名记忆" : entry.Title } }
                }
            },
            ["Category"] = new JsonObject
            {
                ["select"] = new JsonObject { ["name"] = PersonalMemoryService.GetCategoryDisplayName(entry.Category) }
            },
            ["Content"] = new JsonObject { ["rich_text"] = contentChunks },
            ["Tags"] = new JsonObject { ["multi_select"] = tagArr },
            ["Enabled"] = new JsonObject { ["checkbox"] = entry.Enabled },
            ["Pinned"] = new JsonObject { ["checkbox"] = entry.Pinned },
            ["EntryId"] = new JsonObject
            {
                ["rich_text"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = entry.Id } }
                }
            },
            ["UpdatedUtc"] = new JsonObject
            {
                ["rich_text"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = entry.UpdatedUtc.ToUniversalTime().ToString("O") } }
                }
            }
        };
    }

    private async Task<(bool Ok, string? Body, string Error)> SendNotionJsonAsync(
        HttpMethod method,
        string path,
        string token,
        string? jsonBody,
        CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var req = new HttpRequestMessage(method, NotionApiBase + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            req.Headers.Add("Notion-Version", NotionApiVersion);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (jsonBody is not null)
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

            try
            {
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                    return (true, body, string.Empty);

                if (resp.StatusCode == HttpStatusCode.TooManyRequests && attempt < 2)
                {
                    var retrySeconds = 1;
                    if (resp.Headers.RetryAfter?.Delta is { } d) retrySeconds = Math.Clamp((int)Math.Ceiling(d.TotalSeconds), 1, 5);
                    await Task.Delay(TimeSpan.FromSeconds(retrySeconds), ct).ConfigureAwait(false);
                    continue;
                }

                string msg = $"HTTP {(int)resp.StatusCode}";
                try
                {
                    using var errDoc = JsonDocument.Parse(body);
                    var m = JsonRead.Str(errDoc.RootElement, "message");
                    if (!string.IsNullOrWhiteSpace(m)) msg = $"{msg}: {m}";
                }
                catch { }
                return (false, body, msg);
            }
            catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested)
            {
                await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
                if (attempt == 1) return (false, null, ex.Message);
            }
            catch (Exception ex)
            {
                return (false, null, ex.Message);
            }
        }
        return (false, null, "Notion 请求重试后仍失败。");
    }

    private static string ReadNotionTitle(JsonElement props, params string[] names)
    {
        foreach (var n in names)
        {
            if (props.TryGetProperty(n, out var p) && p.TryGetProperty("title", out var arr) && arr.ValueKind == JsonValueKind.Array)
                return JoinPlainText(arr);
        }
        foreach (var kv in props.EnumerateObject())
        {
            if (kv.Value.TryGetProperty("title", out var arr) && arr.ValueKind == JsonValueKind.Array)
                return JoinPlainText(arr);
        }
        return string.Empty;
    }

    private static string ReadNotionRichText(JsonElement props, params string[] names)
    {
        foreach (var n in names)
        {
            if (props.TryGetProperty(n, out var p) && p.TryGetProperty("rich_text", out var arr) && arr.ValueKind == JsonValueKind.Array)
                return JoinPlainText(arr);
        }
        return string.Empty;
    }

    private static string? ReadNotionSelect(JsonElement props, params string[] names)
    {
        foreach (var n in names)
        {
            if (props.TryGetProperty(n, out var p) && p.TryGetProperty("select", out var sel) && sel.ValueKind == JsonValueKind.Object)
                return JsonRead.Str(sel, "name");
        }
        return null;
    }

    private static List<string> ReadNotionMultiSelect(JsonElement props, params string[] names)
    {
        var list = new List<string>();
        foreach (var n in names)
        {
            if (props.TryGetProperty(n, out var p) && p.TryGetProperty("multi_select", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var name = JsonRead.Str(item, "name");
                    if (!string.IsNullOrWhiteSpace(name)) list.Add(name.Trim());
                }
                return list;
            }
        }
        return list;
    }

    private static bool? ReadNotionCheckbox(JsonElement props, params string[] names)
    {
        foreach (var n in names)
        {
            if (props.TryGetProperty(n, out var p))
                return JsonRead.Bool(p, "checkbox");
        }
        return null;
    }

    private static string JoinPlainText(JsonElement arr)
    {
        var sb = new StringBuilder();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.TryGetProperty("plain_text", out var pt) && pt.ValueKind == JsonValueKind.String)
                sb.Append(pt.GetString());
            else if (el.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.Object && tx.TryGetProperty("content", out var ct) && ct.ValueKind == JsonValueKind.String)
                sb.Append(ct.GetString());
        }
        return sb.ToString();
    }

    private static DateTime? ParseIsoUtc(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return DateTime.TryParse(raw.Trim(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var dt)
            ? dt.ToUniversalTime()
            : null;
    }
}
