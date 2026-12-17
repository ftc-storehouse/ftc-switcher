using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace FtcSwitcher.Tests;

internal static class CloudSyncAndStartupTests
{
    public static void RunCryptoAndDpapiTest()
    {
        // 1. DPAPI local string protection round-trip
        var secret = "1//0g_test_refresh_token_中文_!@#";
        var encLocal = CloudSyncCrypto.ProtectLocalString(secret);
        Assert(!string.IsNullOrWhiteSpace(encLocal) && encLocal != secret, "DPAPI 密文不应等于明文");
        AssertEq(secret, CloudSyncCrypto.UnprotectLocalString(encLocal));

        // 2. PBKDF2 + AES-256-GCM envelope encryption + verifier
        var salt = CloudSyncCrypto.GenerateSalt();
        var key = CloudSyncCrypto.DeriveKey("MySuperStrongPass#2026", salt, iterations: 10_000);
        var plain = Encoding.UTF8.GetBytes("{\"mcpServers\":{\"secret\":{\"apiKey\":\"sk-123456\"}}}");
        var env = CloudSyncCrypto.EncryptEnvelope(plain, key, "mcp/antigravity.mcp.json", salt);

        Assert(CloudSyncCrypto.TryDecryptEnvelope(env, key, "mcp/antigravity.mcp.json", out var decrypted, out var err), $"正确密钥应解密成功: {err}");
        Assert(plain.SequenceEqual(decrypted), "解密结果应与原文完全一致");

        // Wrong AAD must fail (prevents ciphertext swapping across files)
        Assert(!CloudSyncCrypto.TryDecryptEnvelope(env, key, "mcp/codex.mcp.toml", out _, out _), "AAD 不匹配必须拒绝解密");

        // Wrong key must fail
        var wrongKey = CloudSyncCrypto.DeriveKey("WrongPass!", salt, iterations: 10_000);
        Assert(!CloudSyncCrypto.TryDecryptEnvelope(env, wrongKey, "mcp/antigravity.mcp.json", out _, out _), "错误密钥必须拒绝解密");

        // Passphrase verifier round-trip
        var verifierKey = CloudSyncCrypto.DeriveKey("CheckPass999", salt);
        var verifier = CloudSyncCrypto.CreatePassphraseVerifier(verifierKey, salt);
        Assert(CloudSyncCrypto.VerifyPassphrase(verifier, "CheckPass999", out var derivedOut, out _), "正确主密码校验应通过");
        Assert(verifierKey.SequenceEqual(derivedOut), "校验后派生的密钥应一致");
        Assert(!CloudSyncCrypto.VerifyPassphrase(verifier, "BadPass999", out _, out _), "错误主密码校验必须失败");
    }

    public static void RunFilterDeterministicZipAndPathNormalizationTest()
    {
        using var dir = new TempDir();
        var skillDir = Path.Combine(dir.Root, "demo-skill");
        Directory.CreateDirectory(Path.Combine(skillDir, "scripts"));
        Directory.CreateDirectory(Path.Combine(skillDir, "node_modules", "heavy-pkg"));
        Directory.CreateDirectory(Path.Combine(skillDir, ".venv", "Lib"));
        Directory.CreateDirectory(Path.Combine(skillDir, ".git"));

        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "# Demo Skill\nUse me!", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(skillDir, "scripts", "run.py"), "print('ok')", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(skillDir, "node_modules", "heavy-pkg", "index.js"), "console.log('bloat')", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(skillDir, ".venv", "Lib", "site.py"), "x=1", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(skillDir, ".git", "HEAD"), "ref: refs/heads/main", new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(skillDir, "native.exe"), new byte[128]);
        File.WriteAllBytes(Path.Combine(skillDir, "huge_model.txt"), new byte[2 * 1024 * 1024]); // 2 MB > 1 MB limit

        var skipped = new List<CloudSyncSkippedFile>();
        var ok1 = CloudSyncFilter.TryPackSkillDirectory(skillDir, "codex", "demo-skill", 1 * 1024 * 1024, null, out var zip1, out var sha1, out _, out var count1, skipped);
        Assert(ok1, "应成功打包有效技能文件");
        AssertEq(2, count1); // Only SKILL.md + scripts/run.py
        AssertEq(1, skipped.Count); // huge_model.txt reported as oversized
        Assert(skipped[0].RelPath.Contains("huge_model.txt", StringComparison.Ordinal), "应记录被跳过的超大文件");

        // Touch timestamp -> deterministic content hash MUST remain identical!
        File.SetLastWriteTimeUtc(Path.Combine(skillDir, "SKILL.md"), DateTime.UtcNow.AddDays(-5));
        var ok2 = CloudSyncFilter.TryPackSkillDirectory(skillDir, "codex", "demo-skill", 1 * 1024 * 1024, null, out _, out var sha2, out _, out _, []);
        Assert(ok2, "二次打包应成功");
        AssertEq(sha1, sha2);

        // Extract onto target dir that already has node_modules -> must preserve local node_modules!
        var dstSkillDir = Path.Combine(dir.Root, "restored-skill");
        Directory.CreateDirectory(Path.Combine(dstSkillDir, "node_modules", "local-dep"));
        File.WriteAllText(Path.Combine(dstSkillDir, "node_modules", "local-dep", "keep.js"), "keep", new UTF8Encoding(false));
        var extracted = CloudSyncFilter.ExtractSkillZipSafely(zip1, dstSkillDir);
        AssertEq(2, extracted);
        Assert(File.Exists(Path.Combine(dstSkillDir, "SKILL.md")), "SKILL.md 应解压成功");
        Assert(File.Exists(Path.Combine(dstSkillDir, "node_modules", "local-dep", "keep.js")), "解压技能不应误删本地 node_modules");

        // Zip-Slip path traversal must throw InvalidDataException
        using var badMs = new MemoryStream();
        using (var za = new ZipArchive(badMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            var ze = za.CreateEntry("../escape.txt");
            using var s = ze.Open();
            s.Write(Encoding.UTF8.GetBytes("evil"));
        }
        bool threwZipSlip = false;
        try { CloudSyncFilter.ExtractSkillZipSafely(badMs.ToArray(), dstSkillDir); }
        catch (InvalidDataException) { threwZipSlip = true; }
        Assert(threwZipSlip, "Zip-Slip 越权路径必须被拦截");

        // Cross-machine USERPROFILE normalization across JSON / TOML literal / TOML double-quote / forward slash
        var homeA = @"C:\Users\Alice";
        var homeB = @"C:\Users\Bob";
        var sampleJson = "{\"cmd\":\"C:\\\\Users\\\\Alice\\\\bin\\\\tool.exe\",\"p2\":\"C:/Users/Alice/app.js\"}";
        var normJson = CloudSyncFilter.NormalizeUserHomeForUpload(sampleJson, homeA);
        Assert(normJson.Contains("${FTC_USER_HOME}", StringComparison.Ordinal) && !normJson.Contains("Alice", StringComparison.Ordinal), "JSON 应归一化用户目录");
        var expJson = CloudSyncFilter.ExpandUserHomeOnDownload(normJson, jsonEscapeBackslashes: true, homeB);
        using var parsedJson = JsonDocument.Parse(expJson); // Must stay valid JSON!
        Assert(expJson.Contains("C:\\\\Users\\\\Bob\\\\bin\\\\tool.exe", StringComparison.Ordinal), "JSON 反斜杠应正确转义");
        Assert(expJson.Contains("C:/Users/Bob/app.js", StringComparison.Ordinal), "JSON 正斜杠应正确还原");

        var sampleToml = "a = 'C:\\Users\\Alice\\lit.js'\nb = \"C:\\\\Users\\\\Alice\\\\esc.js\"\n";
        var normToml = CloudSyncFilter.NormalizeUserHomeForUpload(sampleToml, homeA);
        var expToml = CloudSyncFilter.ExpandUserHomeOnDownload(normToml, jsonEscapeBackslashes: false, homeB);
        Assert(expToml.Contains("'C:\\Users\\Bob\\lit.js'", StringComparison.Ordinal), "TOML 单引号字面量路径应保持单反斜杠");
        Assert(expToml.Contains("\"C:\\\\Users\\\\Bob\\\\esc.js\"", StringComparison.Ordinal), "TOML 双引号路径应保持双反斜杠转义");
    }

    public static void RunMultiAgentSurgicalMergeTest()
    {
        // 1. Codex config.toml surgical MCP extract & merge (preserves model_provider & gateways 100%)
        var codexA = """
            model = "gpt-5.4"
            model_provider = "company-gw"

            [model_providers.company-gw]
            base_url = "http://127.0.0.1:4000/v1"

            [mcp_servers."playwright"]
            command = 'C:\Users\Alice\node.exe'

            [mcp_servers."playwright".env]
            NODE_ENV = "production"

            [desktop]
            localeOverride = "zh-CN"
            """;
        var codexB = """
            model = "o3"
            model_provider = "local-gw"

            [model_providers.local-gw]
            base_url = "http://127.0.0.1:9999/v1"

            [mcp_servers.old_one]
            command = "old"

            [desktop]
            localeOverride = "en-US"
            """;
        var extractedCodex = AgentSyncAdapters.ExtractCodexMcpToml(codexA);
        Assert(extractedCodex.Contains("[mcp_servers.\"playwright\"]", StringComparison.Ordinal), "应提取 mcp_servers 段");
        Assert(!extractedCodex.Contains("model_providers", StringComparison.Ordinal), "绝不能提取 model_providers 网关段");

        var mergedCodex = AgentSyncAdapters.MergeCodexMcpToml(codexB, extractedCodex);
        Assert(mergedCodex.Contains("model_provider = \"local-gw\"", StringComparison.Ordinal), "目标机的 model_provider 必须保持不变");
        Assert(mergedCodex.Contains("[model_providers.local-gw]", StringComparison.Ordinal), "目标机网关定义必须保持不变");
        Assert(mergedCodex.Contains("localeOverride = \"en-US\"", StringComparison.Ordinal), "目标机 desktop 段必须保持不变");
        Assert(mergedCodex.Contains("[mcp_servers.\"playwright\"]", StringComparison.Ordinal), "同步的 MCP 必须写入");
        Assert(!mergedCodex.Contains("[mcp_servers.old_one]", StringComparison.Ordinal), "旧 MCP 段应被替换为云端版本");

        // 2. Claude ~/.claude.json surgical mcpServers merge (preserves projects/oauthAccount)
        var claudeJsonTarget = "{\"oauthAccount\":{\"email\":\"me@example.com\"},\"projects\":{\"D:/work\":{}},\"mcpServers\":{\"localOnly\":{\"command\":\"a\"}}}";
        var claudeMcpIncoming = "{\"mcpServers\":{\"context7\":{\"command\":\"npx\",\"args\":[\"-y\",\"context7\"]}}}";
        var mergedClaude = AgentSyncAdapters.MergeJsonMcpServers(claudeJsonTarget, claudeMcpIncoming);
        using (var jd = JsonDocument.Parse(mergedClaude))
        {
            Assert(jd.RootElement.TryGetProperty("oauthAccount", out _), "必须保留 oauthAccount");
            Assert(jd.RootElement.TryGetProperty("projects", out _), "必须保留 projects");
            var servers = jd.RootElement.GetProperty("mcpServers");
            Assert(servers.TryGetProperty("localOnly", out _), "必须保留本地独有 MCP");
            Assert(servers.TryGetProperty("context7", out _), "必须合入云端新增 MCP");
        }

        // 3. DeepSeek Harness ~/.dsh/cordis.patch.yml surgical dsh-mcp-client merge (preserves orca-managed-dsh-hooks)
        var dshTarget = """
            - insert:
                - id: old-mcp
                  name: "@deepseek-ai/dsh-mcp-client"
                  config:
                    serverName: old
            # >>> orca-managed-dsh-hooks (managed by Orca; do not edit) >>>
            - insert:
                - id: orca-agent-hooks
                  name: '@deepseek-ai/dsh-hooks-claude-code'
                  config:
                    configPath: 'C:\Users\ftc\.orca\agent-hooks\dsh-hooks.json'
            # <<< orca-managed-dsh-hooks <<<
            """;
        var dshIncoming = """
            - insert:
                - id: rea-mcp
                  name: "@deepseek-ai/dsh-mcp-client"
                  config:
                    serverName: rea
                    transport: stdio
            """;
        var extractedDsh = AgentSyncAdapters.ExtractDshMcpYaml(dshTarget);
        Assert(extractedDsh.Contains("dsh-mcp-client", StringComparison.Ordinal) && !extractedDsh.Contains("orca-agent-hooks", StringComparison.Ordinal), "DSH 抽取不得混入 Orca hooks");
        var mergedDsh = AgentSyncAdapters.MergeDshMcpYaml(dshTarget, dshIncoming);
        Assert(mergedDsh.Contains("serverName: rea", StringComparison.Ordinal), "DSH 合并后应包含同步的新 MCP");
        Assert(mergedDsh.Contains("orca-agent-hooks", StringComparison.Ordinal), "DSH 合并后必须 100% 保留 orca-managed-dsh-hooks");
        Assert(!mergedDsh.Contains("serverName: old", StringComparison.Ordinal), "DSH 旧 MCP 块应被替换");
    }

    public static void RunPersonalMemoryMergeAndInjectionTest()
    {
        using var dir = new TempDir();
        var home = Path.Combine(dir.Root, "home");
        var appData = Path.Combine(dir.Root, "appdata");
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "config"));
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        Directory.CreateDirectory(Path.Combine(home, ".claude"));
        Directory.CreateDirectory(Path.Combine(home, ".dsh"));

        // Pre-populate custom user rules that MUST NOT be lost!
        var geminiMd = Path.Combine(home, ".gemini", "config", "GEMINI.md");
        var codexMd = Path.Combine(home, ".codex", "AGENTS.md");
        var claudeMd = Path.Combine(home, ".claude", "CLAUDE.md");
        var dshMd = Path.Combine(home, ".dsh", "USER.md");
        File.WriteAllText(geminiMd, "# My Custom Gemini Rules\nNever delete this line.", new UTF8Encoding(false));
        File.WriteAllText(codexMd, "# My Custom Codex Rules", new UTF8Encoding(false));
        File.WriteAllText(claudeMd, "# My Custom Claude Rules", new UTF8Encoding(false));

        var t0 = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var docLocal = new PersonalMemoryDocument();
        docLocal.Entries.Add(new PersonalMemoryEntry { Id = "id-1", Category = PersonalMemoryCategory.Identity, Title = "我是谁", Content = "自动化专业大四学生（旧）", Pinned = true, Enabled = true, CreatedUtc = t0, UpdatedUtc = t0 });
        docLocal.Entries.Add(new PersonalMemoryEntry { Id = "id-local-only", Category = PersonalMemoryCategory.Projects, Title = "主力项目", Content = "ftc-switcher", Enabled = true, CreatedUtc = t0, UpdatedUtc = t0 });

        var docRemote = new PersonalMemoryDocument();
        docRemote.Entries.Add(new PersonalMemoryEntry { Id = "id-1", Category = PersonalMemoryCategory.Identity, Title = "我是谁", Content = "自动化专业大四学生，偏爱简体中文回复（新版）", Pinned = true, Enabled = true, CreatedUtc = t0, UpdatedUtc = t0.AddHours(2) });
        docRemote.Entries.Add(new PersonalMemoryEntry { Id = "id-remote-only", Category = PersonalMemoryCategory.Preferences, Title = "代码风格", Content = "零第三方依赖、注重低内存", Enabled = true, CreatedUtc = t0, UpdatedUtc = t0.AddHours(1) });
        docRemote.Entries.Add(new PersonalMemoryEntry { Id = "id-deleted", Category = PersonalMemoryCategory.Facts, Title = "已删除项", Content = "x", Deleted = true, CreatedUtc = t0, UpdatedUtc = t0.AddHours(1) });

        var merge = PersonalMemoryService.MergeDocuments(docLocal, docRemote);
        Assert(merge.LocalChanged, "合并远端变更后应标记本地已变");
        AssertEq(4, merge.MergedDocument.Entries.Count); // id-1, id-local-only, id-remote-only, id-deleted (tombstone)
        var mergedId1 = merge.MergedDocument.Entries.First(e => e.Id == "id-1");
        Assert(mergedId1.Content.Contains("新版", StringComparison.Ordinal), "同 ID 条目应按最新 UpdatedUtc 胜出");
        Assert(merge.MergedDocument.Entries.Any(e => e.Id == "id-local-only"), "本机独有条目必须保留");
        Assert(merge.MergedDocument.Entries.Any(e => e.Id == "id-remote-only"), "远端新增条目必须保留");

        // Inject into all enabled Agents (including a custom agent)
        var cfg = new CloudSyncConfig();
        var customMemFile = Path.Combine(home, ".mycustom", "RULES.md");
        cfg.CustomAgents.Add(new CustomAgentDefinition { Id = "mycustom", DisplayName = "MyCustomAgent", MemoryFilePath = customMemFile });

        var targets = PersonalMemoryService.InjectIntoAllEnabledAgents(merge.MergedDocument, cfg, null, home);
        Assert(targets.Count >= 5, $"应注入至少 5 个 Agent 目标，实际 {targets.Count}");

        var gText = File.ReadAllText(geminiMd);
        Assert(gText.Contains("Never delete this line.", StringComparison.Ordinal), "GEMINI.md 原有用户规则不得被覆盖");
        Assert(gText.Contains("ftc-switcher", StringComparison.Ordinal), "GEMINI.md 应包含注入的个人记忆");
        Assert(!gText.Contains("已删除项", StringComparison.Ordinal), "已删除的墓碑条目不得出现在注入内容中");
        Assert(File.Exists(dshMd) && File.ReadAllText(dshMd).Contains("零第三方依赖", StringComparison.Ordinal), "DeepSeek Harness USER.md 应自动注入");
        Assert(File.Exists(customMemFile) && File.ReadAllText(customMemFile).Contains("ftc-switcher", StringComparison.Ordinal), "自定义 Agent 规则文件应自动注入");

        // Repeat injection -> strictly idempotent (only 1 START marker)
        _ = PersonalMemoryService.InjectIntoAllEnabledAgents(merge.MergedDocument, cfg, null, home);
        var gText2 = File.ReadAllText(geminiMd);
        AssertEq(1, CountOccurrences(gText2, PersonalMemoryService.BlockStartMarker));
        AssertEq(gText, gText2);
    }

    public static void RunCloudSyncEngineE2eConflictAndRollbackTest()
    {
        using var dir = new TempDir();
        var homeA = Path.Combine(dir.Root, "pcA-home");
        var appA = Path.Combine(dir.Root, "pcA-appdata");
        var homeB = Path.Combine(dir.Root, "pcB-home");
        var appB = Path.Combine(dir.Root, "pcB-appdata");

        // Prepare Machine A: Antigravity + Codex + DeepSeek Harness + Skills + Personal Memory
        Directory.CreateDirectory(Path.Combine(homeA, ".gemini", "config", "skills", "my-skill"));
        File.WriteAllText(Path.Combine(homeA, ".gemini", "config", "skills", "my-skill", "SKILL.md"), "# My Skill A", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(homeA, ".gemini", "config", "mcp_config.json"),
            $"{{\"mcpServers\":{{\"srvA\":{{\"command\":\"{homeA.Replace("\\", "\\\\")}\\\\bin\\\\srv.exe\",\"env\":{{\"API_KEY\":\"secret-999\"}}}}}}}}",
            new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(homeA, ".codex"));
        File.WriteAllText(Path.Combine(homeA, ".codex", "config.toml"),
            "model = \"gpt-5\"\r\nmodel_provider = \"gwA\"\r\n\r\n[mcp_servers.demo]\r\ncommand = 'C:\\Tools\\demo.exe'\r\n",
            new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(homeA, ".dsh"));
        File.WriteAllText(Path.Combine(homeA, ".dsh", "cordis.patch.yml"),
            "- insert:\n    - id: rea-mcp\n      name: \"@deepseek-ai/dsh-mcp-client\"\n      config:\n        serverName: rea\n",
            new UTF8Encoding(false));

        // Add Personal Memory on Machine A
        var memA = PersonalMemoryService.Load(appA);
        PersonalMemoryService.UpsertEntry(memA, null, PersonalMemoryCategory.Identity, "称呼", "叫我 FTC", ["核心"], pinned: true);
        PersonalMemoryService.Save(memA, appA);

        var cloud = new InMemoryCloudStorage();

        // Enable E2E Passphrase on Machine A & Sync up
        var enRes = CloudSyncEngine.EnablePassphraseAsync("StrongKey#2026", default, appA, cloud).GetAwaiter().GetResult();
        Assert(enRes.Ok, enRes.Message);

        var syncA1 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test", null, default, appA, homeA, cloud).GetAwaiter().GetResult();
        Assert(syncA1.Success, syncA1.Message);
        Assert(syncA1.UploadedCount >= 4, $"PC A 首次同步应上传记忆+MCP+Skill，实际 {syncA1.UploadedCount}");
        // Verify MCP file stored on cloud is ciphertext (does NOT contain plaintext secret-999!)
        var rawCloudMcp = Encoding.UTF8.GetString(cloud.Files["mcp/antigravity.mcp.json"]);
        Assert(!rawCloudMcp.Contains("secret-999", StringComparison.Ordinal), "启用主密码后云端 MCP 必须为密文，绝不可含明文 API Key");
        Assert(rawCloudMcp.Contains("AES-256-GCM", StringComparison.Ordinal), "云端 MCP 应包含 AES-256-GCM 封装头");

        // Second sync on PC A with zero changes -> 0 uploads, 0 downloads!
        var syncA2 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test", null, default, appA, homeA, cloud).GetAwaiter().GetResult();
        Assert(syncA2.Success, syncA2.Message);
        AssertEq(0, syncA2.UploadedCount);
        AssertEq(0, syncA2.DownloadedCount);

        // Prepare Brand-New Machine B (different user home, installed Antigravity + Codex + DSH)
        Directory.CreateDirectory(Path.Combine(homeB, ".gemini", "config"));
        Directory.CreateDirectory(Path.Combine(homeB, ".codex"));
        File.WriteAllText(Path.Combine(homeB, ".codex", "config.toml"), "model_provider = \"gwB\"\r\n", new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(homeB, ".dsh"));
        File.WriteAllText(Path.Combine(homeB, ".dsh", "cordis.patch.yml"), "# >>> orca-managed-dsh-hooks >>>\n- insert:\n    - id: orca\n# <<< orca-managed-dsh-hooks <<<\n", new UTF8Encoding(false));

        // Machine B tries syncing BEFORE unlocking passphrase -> must cleanly signal NeedsPassphraseUnlock
        var syncBLocked = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test", null, default, appB, homeB, cloud).GetAwaiter().GetResult();
        Assert(!syncBLocked.Success && syncBLocked.NeedsPassphraseUnlock, "未解锁主密码的新电脑必须提示 NeedsPassphraseUnlock");

        // Wrong passphrase rejected, right passphrase succeeds
        var wrongUnlock = CloudSyncEngine.UnlockPassphraseAsync("WrongKey!", default, appB, cloud).GetAwaiter().GetResult();
        Assert(!wrongUnlock.Ok, "错误主密码必须被拒绝");
        var okUnlock = CloudSyncEngine.UnlockPassphraseAsync("StrongKey#2026", default, appB, cloud).GetAwaiter().GetResult();
        Assert(okUnlock.Ok, okUnlock.Message);

        // Machine B syncs -> pulls decrypted MCP with homeB expanded, extracts skill, injects personal memory!
        var syncB1 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test", null, default, appB, homeB, cloud).GetAwaiter().GetResult();
        Assert(syncB1.Success, syncB1.Message);
        var bMcp = File.ReadAllText(Path.Combine(homeB, ".gemini", "config", "mcp_config.json"));
        Assert(bMcp.Contains("secret-999", StringComparison.Ordinal), "PC B 解密后应还原完整 MCP 密钥");
        Assert(bMcp.Contains(homeB.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase), "PC B MCP 路径应自动适配为 pcB-home");
        Assert(File.Exists(Path.Combine(homeB, ".gemini", "config", "skills", "my-skill", "SKILL.md")), "PC B 应拉取并解压 Skill");
        Assert(File.ReadAllText(Path.Combine(homeB, ".codex", "config.toml")).Contains("model_provider = \"gwB\"", StringComparison.Ordinal), "PC B 原有 Codex 网关配置不可丢失");
        Assert(File.ReadAllText(Path.Combine(homeB, ".dsh", "cordis.patch.yml")).Contains("orca", StringComparison.Ordinal), "PC B DSH 原有 Orca hooks 不可丢失");
        Assert(File.ReadAllText(Path.Combine(homeB, ".gemini", "config", "GEMINI.md")).Contains("叫我 FTC", StringComparison.Ordinal), "PC B 应自动注入个人记忆");

        // Conflict + Automatic Snapshot + Rollback test:
        // Modify MCP on BOTH Machine B (older mtime) and Machine A (newer mtime)
        var bMcpPath = Path.Combine(homeB, ".gemini", "config", "mcp_config.json");
        var bLocalBeforeConflict = "{\"mcpServers\":{\"srvBLocal\":{\"command\":\"local-b\"}}}";
        File.WriteAllText(bMcpPath, bLocalBeforeConflict, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(bMcpPath, DateTime.UtcNow.AddMinutes(-5));

        var aMcpPath = Path.Combine(homeA, ".gemini", "config", "mcp_config.json");
        File.WriteAllText(aMcpPath, "{\"mcpServers\":{\"srvANewer\":{\"command\":\"newer-a\"}}}", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(aMcpPath, DateTime.UtcNow.AddMinutes(2));

        var syncA3 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test", null, default, appA, homeA, cloud).GetAwaiter().GetResult();
        Assert(syncA3.Success && syncA3.UploadedCount >= 1, "PC A 新改动应上传");

        var syncBConflict = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "test", null, default, appB, homeB, cloud).GetAwaiter().GetResult();
        Assert(syncBConflict.Success, syncBConflict.Message);
        Assert(syncBConflict.ConflictCount >= 1, "双端修改同一文件应识别为冲突并按最新时间戳合并");
        Assert(!string.IsNullOrWhiteSpace(syncBConflict.SnapshotId), "覆盖本地冲突文件前必须生成可回滚快照");
        Assert(File.ReadAllText(bMcpPath).Contains("srvANewer", StringComparison.Ordinal), "最新时间戳版本应合入本地");

        // Rollback snapshot -> restores exact pre-conflict file!
        var (restOk, restCount, restMsg) = CloudSyncEngine.RestoreSnapshot(syncBConflict.SnapshotId!, appB);
        Assert(restOk && restCount >= 1, $"快照回滚应成功：{restMsg}");
        AssertEq(bLocalBeforeConflict, File.ReadAllText(bMcpPath));
    }

    public static void RunNotionBidirectionalSyncMockTest()
    {
        // Verify Notion ID extraction from both full URL and raw UUID
        AssertEq("12345678-1234-1234-1234-1234567890ab",
            NotionMemorySyncProvider.NormalizeNotionId("https://www.notion.so/My-Memory-123456781234123412341234567890ab?pvs=4"));

        int createdPages = 0;
        var handler = new FakeHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path.StartsWith("/v1/databases/", StringComparison.Ordinal))
                return JsonResp("{\"id\":\"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\"}");

            if (req.Method == HttpMethod.Post && path.EndsWith("/query", StringComparison.Ordinal))
            {
                // Return one mobile-edited Notion row
                var queryJson = """
                {
                  "results": [
                    {
                      "id": "11111111-2222-3333-4444-555555555555",
                      "archived": false,
                      "created_time": "2026-12-16T01:00:00.000Z",
                      "last_edited_time": "2026-12-16T12:00:00.000Z",
                      "properties": {
                        "Title": { "title": [ { "plain_text": "手机新增偏好" } ] },
                        "Category": { "select": { "name": "沟通与开发偏好" } },
                        "Content": { "rich_text": [ { "plain_text": "优先使用简洁中文回复并附带代码验证命令" } ] },
                        "Tags": { "multi_select": [ { "name": "手机编辑" } ] },
                        "Enabled": { "checkbox": true },
                        "Pinned": { "checkbox": true },
                        "EntryId": { "rich_text": [ { "plain_text": "mem-from-mobile" } ] },
                        "UpdatedUtc": { "rich_text": [ { "plain_text": "2026-12-16T12:00:00.0000000Z" } ] }
                      }
                    }
                  ],
                  "has_more": false
                }
                """;
                return JsonResp(queryJson);
            }

            if (req.Method == HttpMethod.Post && path == "/v1/pages")
            {
                createdPages++;
                return JsonResp("{\"id\":\"99999999-8888-7777-6666-555555555555\"}");
            }

            return JsonResp("{}");
        });

        using var http = new HttpClient(handler);
        var provider = new NotionMemorySyncProvider(http);
        var localDoc = new PersonalMemoryDocument();
        PersonalMemoryService.UpsertEntry(localDoc, "mem-from-pc", PersonalMemoryCategory.Projects, "PC 本地记忆", "STM32 毕业设计");

        var nCfg = new NotionSyncConfig
        {
            Enabled = true,
            ProtectedToken = CloudSyncCrypto.ProtectLocalString("ntn_fake_test_token"),
            DatabaseId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
        };

        var res = provider.SyncBidirectionalAsync(localDoc, nCfg).GetAwaiter().GetResult();
        Assert(res.Success, res.Message);
        AssertEq(1, res.PulledCount);
        AssertEq(1, res.PushedCount);
        AssertEq(1, createdPages);
        Assert(localDoc.Entries.Any(e => e.Id == "mem-from-mobile" && e.Title == "手机新增偏好"), "Notion 手机端新增条目必须双向拉回本地");
        Assert(localDoc.Entries.Any(e => e.Id == "mem-from-pc" && !string.IsNullOrWhiteSpace(e.NotionPageId)), "本地新增条目应推送至 Notion 并回填 NotionPageId");
    }

    public static void RunGoogleDriveProviderHttpProtocolTest()
    {
        var store = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int seq = 0;

        var handler = new FakeHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            // Folder/file search
            if (req.Method == HttpMethod.Get && url.Contains("/drive/v3/files?q=", StringComparison.Ordinal))
                return JsonResp("{\"files\":[]}");

            // Create folder
            if (req.Method == HttpMethod.Post && url.Contains("/drive/v3/files?fields=id", StringComparison.Ordinal))
            {
                var id = $"fld_{++seq}";
                return JsonResp($"{{\"id\":\"{id}\"}}");
            }

            // Multipart upload (POST) or update (PATCH)
            if ((req.Method == HttpMethod.Post || req.Method == HttpMethod.Patch) && url.Contains("/upload/drive/v3/files", StringComparison.Ordinal))
            {
                var raw = req.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                var text = Encoding.UTF8.GetString(raw);
                // Extract the second multipart body after the second \r\n\r\n
                var ctHeader = req.Content.Headers.ContentType?.ToString() ?? "";
                Assert(ctHeader.Contains("multipart/related", StringComparison.Ordinal), "上传必须使用 multipart/related");
                var marker = "\r\n\r\n";
                var firstSep = text.IndexOf(marker, StringComparison.Ordinal);
                var secondSep = text.IndexOf(marker, firstSep + 4, StringComparison.Ordinal);
                var endBoundary = text.LastIndexOf("\r\n--", StringComparison.Ordinal);
                var payloadStr = text[(secondSep + 4)..endBoundary];
                var id = req.Method == HttpMethod.Patch ? url.Split("/files/")[1].Split('?')[0] : $"file_{++seq}";
                store[id] = Encoding.UTF8.GetBytes(payloadStr);
                return JsonResp($"{{\"id\":\"{id}\",\"size\":\"{payloadStr.Length}\",\"modifiedTime\":\"2026-12-16T12:00:00Z\"}}");
            }

            // Download alt=media
            if (req.Method == HttpMethod.Get && url.Contains("alt=media", StringComparison.Ordinal))
            {
                var id = url.Split("/files/")[1].Split('?')[0];
                if (!store.TryGetValue(id, out var data)) return new HttpResponseMessage(HttpStatusCode.NotFound);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            }

            // Soft-delete trash PATCH
            if (req.Method == HttpMethod.Patch && url.Contains("/drive/v3/files/", StringComparison.Ordinal))
            {
                var id = url.Split("/files/")[1].Split('?')[0];
                store.Remove(id);
                return JsonResp($"{{\"id\":\"{id}\",\"trashed\":true}}");
            }

            return JsonResp("{}");
        });

        using var dir = new TempDir();
        using var http = new HttpClient(handler);
        var drive = new GoogleDriveSyncProvider(dir.Root, http, _ => Task.FromResult<(string?, string?)>(("fake-access-token", null)));

        var rootId = drive.EnsureRootAsync().GetAwaiter().GetResult();
        Assert(!string.IsNullOrWhiteSpace(rootId), "应自动创建根目录 FTC-Switcher-Sync");

        var up1 = drive.UploadByRelPathAsync("memory/about-me.md", Encoding.UTF8.GetBytes("# Hello Drive"), "text/markdown").GetAwaiter().GetResult();
        Assert(!string.IsNullOrWhiteSpace(up1.FileId), "上传应返回有效 Drive FileId");

        var dl1 = drive.DownloadByRelPathAsync("memory/about-me.md", up1.FileId).GetAwaiter().GetResult();
        Assert(dl1 is not null && Encoding.UTF8.GetString(dl1) == "# Hello Drive", "下载内容应与上传完全一致");

        // Update existing file via PATCH
        var up2 = drive.UploadByRelPathAsync("memory/about-me.md", Encoding.UTF8.GetBytes("# Updated Drive"), "text/markdown", up1.FileId).GetAwaiter().GetResult();
        AssertEq(up1.FileId, up2.FileId);
        var dl2 = drive.DownloadByRelPathAsync("memory/about-me.md", up2.FileId).GetAwaiter().GetResult();
        AssertEq("# Updated Drive", Encoding.UTF8.GetString(dl2!));

        // Trash delete
        Assert(drive.DeleteByRelPathAsync("memory/about-me.md", up2.FileId).GetAwaiter().GetResult(), "软删除应返回 true");
        Assert(drive.DownloadByRelPathAsync("memory/about-me.md", up2.FileId).GetAwaiter().GetResult() is null, "删除后下载应返回 null");
    }

    public static void RunElevatedStartupFlashFixAndCliTest()
    {
        // 1. Validate elevated Task Scheduler XML (ONLOGON 0s, HighestAvailable, Priority=1, battery-safe, unlimited timeout)
        var xml = StartupElevationService.BuildElevatedTaskXml(@"C:\Users\ftc\AppData\Local\Programs\FtcSwitcher\FtcSwitcher.exe", "S-1-5-21-1000", "--background --startup-boost", priority: 0);
        var xdoc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        AssertEq("PT0S", xdoc.Descendants(ns + "Delay").First().Value);
        AssertEq("HighestAvailable", xdoc.Descendants(ns + "RunLevel").First().Value);
        AssertEq("InteractiveToken", xdoc.Descendants(ns + "LogonType").First().Value);
        AssertEq("1", xdoc.Descendants(ns + "Priority").First().Value); // Clamped from 0 (Realtime forbidden) to 1 (High)!
        AssertEq("false", xdoc.Descendants(ns + "DisallowStartIfOnBatteries").First().Value);
        AssertEq("false", xdoc.Descendants(ns + "StopIfGoingOnBatteries").First().Value);
        AssertEq("PT0S", xdoc.Descendants(ns + "ExecutionTimeLimit").First().Value);
        Assert(xdoc.Descendants(ns + "Arguments").First().Value.Contains("--startup-boost", StringComparison.Ordinal), "计划任务参数应含 --startup-boost");

        // 2. Startup CPU priority boost & automatic safe restore to Normal
        var restoredEvent = new ManualResetEventSlim(false);
        var boosted = StartupElevationService.ApplyStartupPriorityBoost(TimeSpan.FromMilliseconds(120), () => restoredEvent.Set());
        Assert(boosted, "启动期应能提升进程优先级为 High");
        Assert(restoredEvent.Wait(TimeSpan.FromSeconds(3)), "启动期结束后应自动恢复为 Normal 优先级");
        Assert(!StartupElevationService.IsStartupBoostActive, "恢复后标志位应为 false");

        // 3. Cross-integrity Wake NamedPipe (DACL + Medium-IL SACL) test
        var testPipe = "FtcSwitcher.TestWake." + Guid.NewGuid().ToString("N")[..8];
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var listenTask = StartupElevationService.ListenSingleWakeByteAsync(testPipe, cts.Token);
            Thread.Sleep(60);
            var sent = StartupElevationService.TrySendWakeByte(testPipe, 3, 1500);
            Assert(sent, "跨权限 NamedPipe 唤醒字节应发送成功");
            AssertEq(3, listenTask.GetAwaiter().GetResult());
        }

        // 4. agy.exe flash-window root-cause fix: AGY_CLI_DISABLE_AUTO_UPDATE=true (strictly 4-byte "true") + WindowStyle.Hidden + Win32 Job Object
        using var dir = new TempDir();
        var psi = AntigravityNativeCliAuthService.BuildIsolatedStartInfo(@"C:\Fake\agy.exe", "usage --json", dir.Root, redirectStdin: false);
        AssertEq("true", psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"]);
        AssertEq("true", psi.Environment["AGY_DISABLE_AUTO_UPDATE"]);
        AssertEq("1", psi.Environment["NO_UPDATE_NOTIFIER"]);
        Assert(psi.CreateNoWindow, "agy.exe 必须设置 CreateNoWindow=true");
        Assert(psi.WindowStyle == ProcessWindowStyle.Hidden, "agy.exe 必须设置 WindowStyle=Hidden");

        using (var job = new HiddenChildProcessJob())
            Assert(job.IsValid, "Win32 HiddenChildProcessJob 句柄应成功创建并启用 KILL_ON_JOB_CLOSE");

        // 5. CLI commands (--startup-status, --cloud-status, --memory-add, --memory-list) & CloudSyncForm instantiation
        using var cliDir = new TempDir();
        using var sw1 = new StringWriter();
        var rc1 = Program.ExecuteCliAsync(CliOptions.Parse(["--startup-status", "--appdata", cliDir.Root]), sw1).GetAwaiter().GetResult();
        AssertEq(0, rc1);
        Assert(sw1.ToString().Contains("FtcSwitcher_AutoStart_Elevated", StringComparison.Ordinal), "--startup-status 应输出任务名");

        using var sw2 = new StringWriter();
        var rc2 = Program.ExecuteCliAsync(CliOptions.Parse(["--memory-add", "--category", "偏好", "--title", "语言", "--content", "简体中文", "--appdata", cliDir.Root]), sw2).GetAwaiter().GetResult();
        AssertEq(0, rc2);
        Assert(sw2.ToString().Contains("\"success\": true", StringComparison.Ordinal), "--memory-add 应返回 success=true");

        using var sw3 = new StringWriter();
        var rc3 = Program.ExecuteCliAsync(CliOptions.Parse(["--cloud-status", "--appdata", cliDir.Root]), sw3).GetAwaiter().GetResult();
        AssertEq(0, rc3);
        Assert(sw3.ToString().Contains("\"memoryActiveCount\": 1", StringComparison.Ordinal), "--cloud-status 应反映已存 1 条个人记忆");

        // Instantiate CloudSyncForm cleanly without throwing
        using var form = new CloudSyncForm(new SwitcherSettings(), SwitcherPalette.CloudCream, cliDir.Root);
        Assert(form.Width > 700 && form.Height > 500, "CloudSyncForm 尺寸应有效初始化");
    }

    public static void RunAvatar570PartsAndStyleStudioRenderTest()
    {
        Assert(AvatarCatalog.TotalPartCount >= 734, $"捏脸部件总数应 >= 734，实际 {AvatarCatalog.TotalPartCount}");
        Assert(AvatarPresets.All.Count >= 24, $"预设形象应 >= 24 套，实际 {AvatarPresets.All.Count}");

        // 1. Round-trip every preset through FTC1 share code
        foreach (var preset in AvatarPresets.All)
        {
            var code = AvatarCodeCodec.Encode(preset);
            Assert(AvatarCodeCodec.TryDecode(code, out var decoded, out var decErr) && decoded is not null, $"预设 {preset.Name} 样式码解码失败：{decErr}");
            AssertEq(preset.FrontHair, decoded!.FrontHair);
            AssertEq(preset.Headgear, decoded.Headgear);
            AssertEq(preset.BackProp, decoded.BackProp);
            AssertEq(preset.Outfit, decoded.Outfit);
        }

        // 2. Render EVERY single enum value across ALL 15 layers onto a real 76x80 bitmap without exceptions!
        using var bmp = new System.Drawing.Bitmap(76, 80);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        var baseLook = AvatarPresets.CreateGojoSorcerer();
        int renderedParts = 0;

        void RenderCheck(AvatarRecipe look)
        {
            g.Clear(System.Drawing.Color.Transparent);
            AvatarRenderer.PaintAvatarOrb(g, new System.Drawing.RectangleF(8f, 6f, 60f, 60f), look, 86, "86%", SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream, healthy: true, busy: false, hovered: false, dpi: 96);
            renderedParts++;
        }

        foreach (var v in Enum.GetValues<AvatarFaceShape>()) { var l = baseLook.Clone(); l.FaceShape = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarEyeStyle>()) { var l = baseLook.Clone(); l.EyeStyle = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarEyeState>()) { var l = baseLook.Clone(); l.EyeState = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarBrowStyle>()) { var l = baseLook.Clone(); l.BrowStyle = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarMouthStyle>()) { var l = baseLook.Clone(); l.MouthStyle = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarBlushStyle>()) { var l = baseLook.Clone(); l.BlushStyle = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarMarkStyle>()) { var l = baseLook.Clone(); l.MarkStyle = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarFrontHairStyle>()) { var l = baseLook.Clone(); l.FrontHair = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarBackHairStyle>()) { var l = baseLook.Clone(); l.BackHair = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarHeadgearStyle>()) { var l = baseLook.Clone(); l.Headgear = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarEyewearStyle>()) { var l = baseLook.Clone(); l.Eyewear = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarEarAccessoryStyle>()) { var l = baseLook.Clone(); l.EarAccessory = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarOutfitStyle>()) { var l = baseLook.Clone(); l.Outfit = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarBackPropStyle>()) { var l = baseLook.Clone(); l.BackProp = v; RenderCheck(l); }
        foreach (var v in Enum.GetValues<AvatarRingStyle>()) { var l = baseLook.Clone(); l.RingStyle = v; RenderCheck(l); }

        AssertEq(AvatarCatalog.TotalPartCount, renderedParts);

        // 2b. Verify pure-avatar mode (showOuterRing: false) renders cleanly without throwing
        AvatarRenderer.PaintAvatarOrb(g, new System.Drawing.RectangleF(8f, 6f, 60f, 60f), AvatarPresets.CreateFrierenElf(), 86, "", SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream, healthy: true, busy: false, hovered: false, dpi: 96, showOuterRing: false);

        // 3. Verify preset style-tag filtering & bilingual alias search
        var animePresets = StyleStudioForm.FilterPresets(AvatarStyleTag.Anime, "");
        Assert(animePresets.Count >= 12 && animePresets.Count < AvatarPresets.All.Count, $"热门动漫风格筛选结果异常：{animePresets.Count}");
        var guofengPresets = StyleStudioForm.FilterPresets(AvatarStyleTag.Guofeng, "");
        Assert(guofengPresets.Count >= 2, $"国风仙侠风格筛选结果异常：{guofengPresets.Count}");
        Assert(StyleStudioForm.FilterPresets(AvatarStyleTag.All, "gojo").Any(p => p.Name.Contains("白发眼罩")), "英文别名 gojo 应匹配五条悟预设");
        Assert(StyleStudioForm.FilterPresets(AvatarStyleTag.All, "芙莉莲").Any(p => p.Outfit == AvatarOutfitStyle.FrierenMageCape), "别名芙莉莲应匹配精灵魔法师预设");
        Assert(StyleStudioForm.FilterPresets(AvatarStyleTag.All, "02").Any(p => p.Outfit == AvatarOutfitStyle.ZeroTwoRedUniform), "别名 02 应匹配红角樱粉少女预设");

        // 4. Verify 56 embedded official anime portraits ("动漫真人"), FTC1 round-trip, filtering & local import
        Assert(AnimePortraitLibrary.BuiltinEntries.Count >= 56, $"内置动漫真人应 >= 56 位，实际 {AnimePortraitLibrary.BuiltinEntries.Count}");
        using var studioDir = new TempDir();
        foreach (var entry in AnimePortraitLibrary.BuiltinEntries)
        {
            Assert(AnimePortraitLibrary.HasEmbeddedPortrait(entry.Id), $"内置动漫真人资源缺失：{entry.Id}");
            var pLook = AnimePortraitLibrary.CreateRecipeFromBuiltin(entry);
            pLook.PortraitZoom = 120;
            pLook.PortraitOffsetX = -6;
            pLook.PortraitOffsetY = 5;
            pLook.Portrait3DStyle = (AvatarPortrait3DStyle)(Math.Abs(entry.Id.GetHashCode()) % 4);
            pLook.Portrait3DDepth = 90;
            var pCode = AvatarCodeCodec.Encode(pLook);
            Assert(AvatarCodeCodec.TryDecode(pCode, out var pDec, out var pErr) && pDec is not null, $"动漫真人 {entry.Name} 样子码解码失败：{pErr}");
            AssertEq(pLook.PortraitId, pDec!.PortraitId);
            AssertEq(120, pDec.PortraitZoom ?? 0);
            AssertEq(-6, pDec.PortraitOffsetX ?? 0);
            AssertEq(5, pDec.PortraitOffsetY ?? 0);
            AssertEq(pLook.Portrait3DStyle, pDec.Portrait3DStyle);
            AssertEq(90, pDec.Portrait3DDepth ?? 0);

            g.Clear(System.Drawing.Color.Transparent);
            AvatarRenderer.PaintAvatarOrb(g, new System.Drawing.RectangleF(8f, 6f, 60f, 60f), pLook, 86, "86%", SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream,
                healthy: true, busy: false, hovered: true, dpi: 96, appDataRoot: studioDir.Root, preferPortraitThumb: true, tiltX: 0.45f, tiltY: -0.35f);
        }

        // Verify all 4 3D portrait styles render cleanly at full studio size (136px) with interactive tilt
        using (var big3d = new System.Drawing.Bitmap(180, 180))
        using (var bg = System.Drawing.Graphics.FromImage(big3d))
        {
            var gojo3d = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0]);
            foreach (var st in Enum.GetValues<AvatarPortrait3DStyle>())
            {
                gojo3d.Portrait3DStyle = st;
                gojo3d.Portrait3DDepth = 92;
                bg.Clear(System.Drawing.Color.Transparent);
                AvatarRenderer.PaintAvatarOrb(bg, new System.Drawing.RectangleF(22f, 22f, 136f, 136f), gojo3d, 86, "86%",
                    SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream, true, false, true, 96,
                    showOuterRing: true, appDataRoot: studioDir.Root, preferPortraitThumb: false, tiltX: -0.55f, tiltY: 0.30f);
            }
        }

        // Verify local image import crops & renders cleanly
        var sampleLocalImg = Path.Combine(studioDir.Root, "sample_anime.png");
        using (var srcBmp = new System.Drawing.Bitmap(120, 180))
        using (var sg = System.Drawing.Graphics.FromImage(srcBmp))
        {
            sg.Clear(System.Drawing.Color.CornflowerBlue);
            srcBmp.Save(sampleLocalImg, System.Drawing.Imaging.ImageFormat.Png);
        }
        var localId = AnimePortraitLibrary.ImportLocalImage(sampleLocalImg, studioDir.Root);
        Assert(localId.StartsWith(AnimePortraitLibrary.LocalPrefix, StringComparison.Ordinal), "本地导入 PortraitId 前缀异常");
        var localRecipe = new AvatarRecipe { Name = "本地角色", PortraitId = localId, PortraitZoom = 110 };
        AvatarRenderer.PaintAvatarOrb(g, new System.Drawing.RectangleF(8f, 6f, 60f, 60f), localRecipe, 86, "86%", SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream,
            healthy: true, busy: false, hovered: false, dpi: 96, showOuterRing: false, appDataRoot: studioDir.Root);

        // Verify anime portrait category & keyword filtering
        Assert(StyleStudioForm.FilterAnimePortraits(AnimePortraitCategory.Guoman, "").Count >= 6, "国漫顶流分类应 >= 6 位");
        Assert(StyleStudioForm.FilterAnimePortraits(AnimePortraitCategory.All, "五条悟").Any(e => e.Id == "gojo"), "搜索五条悟应命中 gojo");
        Assert(StyleStudioForm.FilterAnimePortraits(AnimePortraitCategory.All, "frieren").Any(e => e.Id == "frieren"), "英文搜索 frieren 应命中芙莉莲");
        Assert(StyleStudioForm.FilterAnimePortraits(AnimePortraitCategory.All, "哪吒").Count >= 2, "搜索哪吒应命中魔童降世与魔童闹海");

        // 5. Instantiate StyleStudioForm and verify size, 4-tab switching (卡通捏脸 / 3D 动漫真人 / 社区精选 / 软件主题), and undo stack
        using var form = new StyleStudioForm(new SwitcherSettings(), SwitcherPalette.CloudCream, () => { }, studioDir.Root);
        Assert(form.Width >= 900 && form.Height >= 650, $"StyleStudioForm 尺寸应有效，实际 {form.Width}x{form.Height}");
        form.SelectAvatarSubTab(1);
        form.SelectMainTab(1); // 3D 动漫真人
        form.SelectMainTab(2); // 社区精选
        form.SelectMainTab(3); // 软件主题
        form.SelectMainTab(0); // 卡通捏脸
        Assert(!form.TryUndo(), "初始状态撤销栈应为空");
        Assert(!form.TryRedo(), "初始状态重做栈应为空");
        // 6. Verify unified bright porcelain app & tray icons (no legacy dark-navy fallback!) and notification PNG export
        var winIcon = TrayIconFactory.GetAppWindowIcon();
        using (var winBmp = winIcon.ToBitmap())
        {
            var topMid = winBmp.GetPixel(winBmp.Width / 2, Math.Max(2, winBmp.Height / 6));
            Assert(topMid.R > 200 && topMid.G > 200 && topMid.B > 200, $"窗口图标应为全新瓷白图标，实际 RGB=({topMid.R},{topMid.G},{topMid.B})");
        }
        var trayIcon = TrayIconFactory.GetCachedAppIcon(SwitcherAppTarget.Codex, CodexModeKind.ChatGptAccount, healthy: true);
        using (var trayBmp = trayIcon.ToBitmap())
        {
            var topMid = trayBmp.GetPixel(trayBmp.Width / 2, Math.Max(2, trayBmp.Height / 6));
            Assert(topMid.R > 200 && topMid.G > 200 && topMid.B > 200, $"托盘图标应为全新瓷白图标，实际 RGB=({topMid.R},{topMid.G},{topMid.B})");
        }
        var notifPng = TrayIconFactory.EnsureNotificationIconPng(studioDir.Root);
        Assert(!string.IsNullOrWhiteSpace(notifPng) && File.Exists(notifPng), "应生成 Windows 通知栏专用瓷白图标 PNG");

        AnimePortraitLibrary.ClearAllCaches();
    }

    public static void RunSavedAccountsCloudSyncAndFastDedupTest()
    {
        using var devAHome = new TempDir();
        using var devAApp = new TempDir();
        using var devBHome = new TempDir();
        using var devBApp = new TempDir();
        var cloud = new InMemoryCloudStorage();

        // Seed Device A with 2 Codex accounts + metadata + 2 Antigravity accounts (with volatile PersistedQuota!)
        static string MakeCodexAuth(string email, string plan, string accId)
        {
            static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var pay = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["email"] = email,
                ["exp"] = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds(),
                ["https://api.openai.com/auth"] = new Dictionary<string, string> { ["chatgpt_plan_type"] = plan, ["chatgpt_account_id"] = accId }
            });
            var jwt = $"{B64Url("{\"alg\":\"none\"}")}.{B64Url(pay)}.sig";
            return JsonSerializer.Serialize(new
            {
                auth_mode = "chatgpt",
                OPENAI_API_KEY = (string?)null,
                tokens = new { id_token = jwt, access_token = jwt, refresh_token = "rt-" + accId, account_id = accId },
                last_refresh = "2026-12-15T00:00:00Z"
            });
        }

        var cxHomeA = Path.Combine(devAHome.Root, ".codex");
        Directory.CreateDirectory(cxHomeA);
        var settingsA = new SwitcherSettings();
        Assert(CodexAuthVault.TryImportAuthJsonContent(MakeCodexAuth("alice@example.com", "pro", "cx-alice"), cxHomeA, devAApp.Root, settingsA, true, out _, out var cxAliceKey), "导入 Codex 账号 A");
        Assert(CodexAuthVault.TryImportAuthJsonContent(MakeCodexAuth("bob@example.com", "plus", "cx-bob"), cxHomeA, devAApp.Root, settingsA, true, out _, out var cxBobKey), "导入 Codex 账号 B");
        CodexAuthVault.UpdateAccountMetadata(cxAliceKey!, "主力开发号", ["主力", "Pro"], devAApp.Root);

        var ag1 = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "ag-ultra@gmail.com",
            DisplayName = "AG Ultra",
            RefreshToken = "1//0eCloudSyncUltraToken11111111111",
            AccessToken = "ya29.ultra-v1",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            ProjectId = "proj-ultra-1",
            SubscriptionTier = "ULTRA",
            Notes = "主力反重力",
            Tags = ["主力", "Ultra"],
            PersistedQuota = new AntigravityQuotaSnapshot(92, null, 88, null, 92, null, "ULTRA", "proj-ultra-1", false, null, DateTime.UtcNow)
        }, devAApp.Root);

        var ag2 = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "ag-pro@gmail.com",
            RefreshToken = "1//0eCloudSyncProToken2222222222222",
            AccessToken = "ya29.pro-v1",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "PRO",
            Tags = ["备用"]
        }, devAApp.Root);

        // Also seed an oversized skill with uncompressible files exceeding the 10 MB compressed ZIP cap (each file < 5 MB)
        var bigSkillDir = Path.Combine(devAHome.Root, ".agents", "skills", "giant-skill");
        Directory.CreateDirectory(bigSkillDir);
        File.WriteAllText(Path.Combine(bigSkillDir, "SKILL.md"), "# Giant Skill\n");
        var rng = new Random(42);
        for (int idx = 1; idx <= 3; idx++)
        {
            var chunk = new byte[4_200_000];
            rng.NextBytes(chunk);
            File.WriteAllBytes(Path.Combine(bigSkillDir, $"blob_{idx}.txt"), chunk);
        }

        // Enable E2E encryption on Device A (encrypts synced account tokens & MCP secrets!)
        var enA = CloudSyncEngine.EnablePassphraseAsync("SyncPass#2026", CancellationToken.None, devAApp.Root, cloud).GetAwaiter().GetResult();
        Assert(enA.Ok, enA.Message);

        var cfgA = CloudSyncConfig.Load(devAApp.Root);
        Assert(!cfgA.SyncAntigravityAccounts, "默认应关闭反重力令牌跨设备同步以防多 IP 复用风险");
        cfgA.MaxSingleFileMb = 5;
        cfgA.SyncAccounts = true;
        cfgA.SyncAntigravityAccounts = true; // explicit opt-in for E2E account sync test
        cfgA.TrySave(devAApp.Root);

        var r1 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "manual", null, CancellationToken.None, devAApp.Root, devAHome.Root, cloud).GetAwaiter().GetResult();
        Assert(r1.Success, r1.Message);
        Assert(cloud.Files.ContainsKey($"accounts/codex/{cxAliceKey}.json"), "Codex 账号 A 应上传到云端");
        Assert(cloud.Files.ContainsKey($"accounts/codex/{cxBobKey}.json"), "Codex 账号 B 应上传到云端");
        Assert(cloud.Files.ContainsKey("accounts/codex/_meta.json"), "Codex 元数据应上传到云端");
        Assert(cloud.Files.ContainsKey($"accounts/antigravity/{ag1.AccountKey}.json"), "反重力账号 1 应上传到云端");
        Assert(cloud.Files.ContainsKey($"accounts/antigravity/{ag2.AccountKey}.json"), "反重力账号 2 应上传到云端");
        var ag1RemoteText = Encoding.UTF8.GetString(cloud.Files[$"accounts/antigravity/{ag1.AccountKey}.json"]);
        Assert(ag1RemoteText.Contains("AES-256-GCM", StringComparison.Ordinal) && !ag1RemoteText.Contains(ag1.RefreshToken, StringComparison.Ordinal), "启用主密码后云端账号令牌必须经 AES-256-GCM 加密且不得泄露明文");
        Assert(!cloud.Files.ContainsKey("skills/agents/giant-skill.zip"), "超过压缩体积上限的超大技能应被安全跳过");
        Assert(r1.SkippedLargeFiles.Any(s => s.SkillName == "giant-skill"), "跳过的超大技能应记录到诊断清单");

        // Mutating volatile PersistedQuota on Device A MUST NOT trigger re-upload on next sync!
        ag1.PersistedQuota = new AntigravityQuotaSnapshot(55, null, 70, null, 55, null, "ULTRA", "proj-ultra-1", false, null, DateTime.UtcNow.AddMinutes(5));
        ag1.LastUsedAtUtc = DateTime.UtcNow.AddMinutes(5);
        AntigravityVault.SaveAccount(ag1, devAApp.Root);

        var r1Again = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "manual", null, CancellationToken.None, devAApp.Root, devAHome.Root, cloud).GetAwaiter().GetResult();
        Assert(r1Again.Success, r1Again.Message);
        AssertEq(0, r1Again.UploadedCount);

        // Device B signs into main Google account -> unlocks passphrase -> opts into Antigravity account restore -> auto-pulls ALL Codex & Antigravity accounts!
        var cfgB = CloudSyncConfig.Load(devBApp.Root);
        cfgB.SyncAntigravityAccounts = true;
        cfgB.TrySave(devBApp.Root);
        var unlockB = CloudSyncEngine.UnlockPassphraseAsync("SyncPass#2026", CancellationToken.None, devBApp.Root, cloud).GetAwaiter().GetResult();
        Assert(unlockB.Ok, unlockB.Message);

        var r2 = CloudSyncEngine.SyncAsync(CloudSyncDirection.Auto, "manual", null, CancellationToken.None, devBApp.Root, devBHome.Root, cloud).GetAwaiter().GetResult();
        Assert(r2.Success, r2.Message);

        var restoredCodex = CodexAuthVault.ListSavedAccounts(null, devBApp.Root);
        AssertEq(2, restoredCodex.Count);
        Assert(restoredCodex.Any(a => a.Email == "alice@example.com"), "新设备应自动同步回 Codex 账号 alice");
        Assert(restoredCodex.Any(a => a.Email == "bob@example.com"), "新设备应自动同步回 Codex 账号 bob");
        var restoredMeta = CodexAuthVault.GetAccountMetadata(cxAliceKey!, devBApp.Root);
        AssertEq("主力开发号", restoredMeta.Notes);
        Assert(restoredMeta.Tags.Contains("Pro", StringComparer.OrdinalIgnoreCase), "新设备应自动同步回 Codex 账号标签");

        var restoredAg = AntigravityVault.LoadAllRecords(devBApp.Root, includePendingOAuth: false);
        AssertEq(2, restoredAg.Count);
        var restoredUltra = restoredAg.FirstOrDefault(a => a.Email == "ag-ultra@gmail.com");
        Assert(restoredUltra is not null && restoredUltra.RefreshToken == ag1.RefreshToken, "新设备应自动同步回反重力 refresh_token");
        AssertEq("主力反重力", restoredUltra!.Notes);
        Assert(restoredUltra.Tags.Contains("Ultra", StringComparer.OrdinalIgnoreCase), "新设备应自动同步回反重力标签");
        Assert(!string.IsNullOrWhiteSpace(SwitcherSettings.Load(devBApp.Root).SelectedAntigravityAccountKey), "新设备同步首个反重力账号后应自动设为选中态");

        // Verify GoogleDriveSyncProvider MD5 fast-skip when Drive already holds matching content
        var payload = Encoding.UTF8.GetBytes("{\"identical\":true}");
        var payloadMd5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(payload)).ToLowerInvariant();
        int uploadHttpCalls = 0;
        var md5Handler = new FakeHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (req.Method == HttpMethod.Get && url.Contains("md5Checksum", StringComparison.Ordinal))
                return JsonResp($"{{\"files\":[{{\"id\":\"existing-id-1\",\"name\":\"same.json\",\"mimeType\":\"application/json\",\"size\":\"{payload.Length}\",\"md5Checksum\":\"{payloadMd5}\",\"modifiedTime\":\"2026-12-16T12:00:00Z\"}}]}}");
            if (req.Method == HttpMethod.Get && url.Contains("/drive/v3/files", StringComparison.Ordinal))
                return JsonResp("{\"files\":[{\"id\":\"root-fld\",\"name\":\"FTC-Switcher-Sync\",\"mimeType\":\"application/vnd.google-apps.folder\"}]}");
            if (url.Contains("/upload/drive/v3/files", StringComparison.Ordinal))
            {
                uploadHttpCalls++;
                return JsonResp("{\"id\":\"new-id\"}");
            }
            return JsonResp("{}");
        });
        using var md5Dir = new TempDir();
        using var md5Http = new HttpClient(md5Handler);
        var md5Drive = new GoogleDriveSyncProvider(md5Dir.Root, md5Http, _ => Task.FromResult<(string?, string?)>(("tok", null)));
        md5Drive.EnsureRootAsync().GetAwaiter().GetResult();
        md5Drive.PreloadFoldersAsync(["accounts"]).GetAwaiter().GetResult();
        var fastRes = md5Drive.UploadByRelPathAsync("accounts/same.json", payload, "application/json").GetAwaiter().GetResult();
        Assert(fastRes.SkippedIdenticalRemote, "MD5 一致时应秒级复用云端文件而非重复上传");
        AssertEq("existing-id-1", fastRes.FileId);
        AssertEq(0, uploadHttpCalls);
    }

    public static void RunWeeklyQuotaFailoverExcludingClaudeTest()
    {
        var future = DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds();
        var futureWeek = DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds();

        // 1. Antigravity: Claude weekly = 0% + Claude 5h = 0%, Gemini 5h = 80% + Gemini weekly = 60% -> MUST NOT FAILOVER!
        var claudeZeroBuckets = new List<AntigravityQuotaBucket>
        {
            new("gemini:5h", "5h", 80, future, "Gemini"),
            new("gemini:weekly", "weekly", 60, futureWeek, "Gemini"),
            new("3p:5h", "5h", 0, future, "Claude"),
            new("3p:weekly", "weekly", 0, futureWeek, "Claude")
        };
        var (fh1, fhR1, wk1, wkR1) = AntigravityQuotaService.SummarizeBuckets(claudeZeroBuckets);
        AssertEq(80.0, fh1);
        AssertEq(60.0, wk1);

        // Also confirm fetchAvailableModels ignores 0% Claude model when Gemini models still have quota
        var futureIso = DateTimeOffset.UtcNow.AddDays(2).ToString("O");
        var mixedModelsJson = "{\"models\":{\"gemini-3-pro\":{\"quotaInfo\":{\"remainingFraction\":0.8,\"resetTime\":\"" + futureIso + "\"}},\"claude-sonnet-4-5\":{\"quotaInfo\":{\"resetTime\":\"" + futureIso + "\"}}}}";
        Assert(AntigravityQuotaService.TryParseAvailableModelsResponse(mixedModelsJson, out var mPct, out _), "应解析混合模型配额");
        AssertEq(80.0, mPct);

        var snapClaudeZero = new AntigravityQuotaSnapshot(fh1, fhR1, wk1, wkR1, 0, future, "PRO", "p1", false, null, DateTime.UtcNow, claudeZeroBuckets);
        Assert(!snapClaudeZero.IsQuotaExhausted, "仅 Claude 周额度为 0 时绝不可触发误切换");
        AssertEq(60.0, snapClaudeZero.EffectiveNonClaudeWeeklyRemainingPercent);

        // Even if ONLY Claude weekly bucket exists with 0% (no Gemini weekly bucket), MUST NOT trigger!
        var onlyClaudeWkSnap = new AntigravityQuotaSnapshot(80, future, 0, futureWeek, null, null, "PRO", "p1", false, null, DateTime.UtcNow, [
            new("gemini:5h", "5h", 80, future, "Gemini"),
            new("claude:weekly", "weekly", 0, futureWeek, "Claude")
        ]);
        Assert(!onlyClaudeWkSnap.IsQuotaExhausted, "仅有 Claude 周桶为 0% 时也不得触发自动切换");

        // 2. Antigravity: Gemini weekly = 0% (even while Gemini 5h = 80% & Claude weekly = 100%) -> MUST FAILOVER!
        //    Standby A has Gemini weekly = 0% -> MUST be skipped;
        //    Standby B has Gemini 5h = 90%, Gemini weekly = 70%, Claude weekly = 0% -> MUST be selected!
        using var agEnv = new TempDir();
        using var agApp = new TempDir();
        var agSettings = new SwitcherSettings();

        var agActive = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "active-gem-wk0@gmail.com",
            RefreshToken = "1//0eWkTestActive1111111111111111",
            AccessToken = "ya29.act",
            ExpiryTimestampSeconds = future,
            SubscriptionTier = "PRO"
        }, agApp.Root);
        var agStandbyWk0 = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "standby-gem-wk0@gmail.com",
            RefreshToken = "1//0eWkTestStandbyA2222222222222",
            AccessToken = "ya29.sa",
            ExpiryTimestampSeconds = future,
            SubscriptionTier = "ULTRA"
        }, agApp.Root);
        var agStandbyGood = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "standby-good-claude0@gmail.com",
            RefreshToken = "1//0eWkTestStandbyB3333333333333",
            AccessToken = "ya29.sb",
            ExpiryTimestampSeconds = future,
            SubscriptionTier = "PRO"
        }, agApp.Root);
        agSettings.SelectedAntigravityAccountKey = agActive.AccountKey;
        agSettings.TrySave(agApp.Root);

        // First verify active with Claude weekly = 0% does NOT trigger failover
        var noTrigger = AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
            agSettings, false, false, agEnv.Root, agApp.Root, false,
            preObservedQuota: snapClaudeZero,
            quotaProber: (_, _) => Task.FromResult<AntigravityQuotaSnapshot?>(snapClaudeZero)).GetAwaiter().GetResult();
        Assert(!noTrigger.Triggered && !noTrigger.Switched, "Claude 周额度为 0 时协调器不得触发切换");

        // Now active has Gemini weekly = 0% -> MUST switch to agStandbyGood (skipping agStandbyWk0 despite ULTRA!)
        var gemWkZeroActive = new AntigravityQuotaSnapshot(80, future, 0, futureWeek, 80, future, "PRO", null, false, null, DateTime.UtcNow, [
            new("gemini:5h", "5h", 80, future, "Gemini"),
            new("gemini:weekly", "weekly", 0, futureWeek, "Gemini"),
            new("claude:weekly", "weekly", 100, futureWeek, "Claude")
        ]);
        Assert(gemWkZeroActive.IsQuotaExhausted, "Gemini 周额度为 0% 时必须判定为耗尽");

        var agFailover = AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
            agSettings, false, false, agEnv.Root, agApp.Root, false,
            quotaProber: (rec, _) =>
            {
                AntigravityQuotaSnapshot q = rec.Email switch
                {
                    "active-gem-wk0@gmail.com" => gemWkZeroActive,
                    "standby-gem-wk0@gmail.com" => new(100, future, 0, futureWeek, 100, future, "ULTRA", null, false, null, DateTime.UtcNow, [
                        new("gemini:5h", "5h", 100, future, "Gemini"),
                        new("gemini:weekly", "weekly", 0, futureWeek, "Gemini"),
                        new("claude:weekly", "weekly", 100, futureWeek, "Claude")
                    ]),
                    _ => new(90, future, 70, futureWeek, 90, future, "PRO", null, false, null, DateTime.UtcNow, [
                        new("gemini:5h", "5h", 90, future, "Gemini"),
                        new("gemini:weekly", "weekly", 70, futureWeek, "Gemini"),
                        new("claude:weekly", "weekly", 0, futureWeek, "Claude")
                    ])
                };
                return Task.FromResult<AntigravityQuotaSnapshot?>(q);
            }).GetAwaiter().GetResult();

        Assert(agFailover.Triggered && agFailover.Switched, agFailover.Message);
        AssertEq("standby-good-claude0@gmail.com", agFailover.TargetEmail);

        // 3. Codex: 5h = 90%, weekly = 0% -> MUST failover, skip standby with weekly=0%, and pick higher weekly tie-breaker!
        using var cxHome = new TempDir();
        using var cxApp = new TempDir();
        var cxSettings = new SwitcherSettings();

        static string MakeCx(string email, string id)
        {
            static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var pay = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["email"] = email,
                ["exp"] = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds(),
                ["https://api.openai.com/auth"] = new Dictionary<string, string> { ["chatgpt_plan_type"] = "pro", ["chatgpt_account_id"] = id }
            });
            var jwt = $"{B64Url("{\"alg\":\"none\"}")}.{B64Url(pay)}.sig";
            return JsonSerializer.Serialize(new { auth_mode = "chatgpt", OPENAI_API_KEY = (string?)null, tokens = new { id_token = jwt, access_token = jwt, refresh_token = "rt-" + id, account_id = id } });
        }

        CodexAuthVault.TryImportAuthJsonContent(MakeCx("cx-active@example.com", "cx1"), cxHome.Root, cxApp.Root, cxSettings, true, out _, out var kActive);
        CodexAuthVault.TryImportAuthJsonContent(MakeCx("cx-wk0@example.com", "cx2"), cxHome.Root, cxApp.Root, cxSettings, false, out _, out var kWk0);
        CodexAuthVault.TryImportAuthJsonContent(MakeCx("cx-low-wk@example.com", "cx3"), cxHome.Root, cxApp.Root, cxSettings, false, out _, out var kLowWk);
        CodexAuthVault.TryImportAuthJsonContent(MakeCx("cx-high-wk@example.com", "cx4"), cxHome.Root, cxApp.Root, cxSettings, false, out _, out var kHighWk);
        CodexAuthVault.TrySelectSavedAccount(kActive!, cxHome.Root, cxSettings, cxApp.Root, out _);

        var cxFailover = SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
            cxSettings, false, cxHome.Root, cxApp.Root, false,
            preObservedQuota: new AccountQuotaSnapshot(10, future, 100, futureWeek, true, null, DateTime.UtcNow, true),
            vaultAccountProber: (k, _) =>
            {
                if (k == kWk0) return Task.FromResult<AccountQuotaSnapshot?>(new(0, future, 100, futureWeek, true, null, DateTime.UtcNow, true));
                if (k == kLowWk) return Task.FromResult<AccountQuotaSnapshot?>(new(0, future, 80, futureWeek, true, null, DateTime.UtcNow, true));
                return Task.FromResult<AccountQuotaSnapshot?>(new(0, future, 15, futureWeek, true, null, DateTime.UtcNow, true));
            }).GetAwaiter().GetResult();

        Assert(cxFailover.Triggered && cxFailover.Switched, cxFailover.Message);
        Assert(cxFailover.TargetIdentifier?.Contains("cx-high-wk@example.com", StringComparison.OrdinalIgnoreCase) == true, $"应按周额度择优切到 cx-high-wk，实际：{cxFailover.TargetIdentifier}");
    }

    public static void RunOrcaMobileUpgradeEndpointsTest()
    {
        using var appDir = new TempDir();
        using var repoDir = new TempDir();
        using var codexDir = new TempDir();
        using var agDir = new TempDir();

        // Initialize a real temp Git repo so we can verify Orca Diff + Commit endpoints end-to-end
        static void RunGit(string wd, string args)
        {
            using var p = Process.Start(new ProcessStartInfo { FileName = "git.exe", Arguments = args, WorkingDirectory = wd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(10000);
        }
        RunGit(repoDir.Root, "init");
        RunGit(repoDir.Root, "config user.email test@example.com");
        RunGit(repoDir.Root, "config user.name Tester");
        File.WriteAllText(Path.Combine(repoDir.Root, "app.txt"), "line1\nline2\n");
        RunGit(repoDir.Root, "add -A");
        RunGit(repoDir.Root, "commit -m \"init\"");
        File.WriteAllText(Path.Combine(repoDir.Root, "app.txt"), "line1\nline2-updated\nline3\n");

        var settings = new SwitcherSettings();
        using var mgr = new MobileAgentSessionManager(appDir.Root, codexDir.Root);
        using var srv = new MobileRemoteServer(settings, mgr, codexDir.Root, agDir.Root, appDir.Root);
        var started = srv.Start(preferredPort: 0, allowLan: false);
        Assert(started.Success, started.Message);

        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(srv.LocalUrl) };

        // 1. Emergency fallback HTML contains minimal controls + Android flagship deep link + Cloud Sync
        var html = http.GetStringAsync("/").GetAwaiter().GetResult();
        Assert(html.Contains("FTC Switcher", StringComparison.Ordinal), "应急页应包含 FTC Switcher 标题");
        Assert(html.Contains("ftcremote://", StringComparison.Ordinal), "应急页应引导拉起 Android 旗舰客户端");
        Assert(html.Contains("/api/ag/switch-next", StringComparison.Ordinal), "应急页应保留一键应急切号");
        Assert(html.Contains("/api/cloud/sync", StringComparison.Ordinal), "应急页应保留一键谷歌云同步");
        Assert(html.Length < 12_000, $"极简应急 HTML 应足够轻量化 (<12KB)，实际 {html.Length} chars");

        // 2. Pair & check /api/state exposes cloudSync + protocol version 3.4.0
        var pairResp = http.PostAsync("/api/pair", new StringContent(JsonSerializer.Serialize(new { code = srv.PairingPin, deviceName = "TestPhone" }), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        var pairDoc = JsonDocument.Parse(pairResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        var tok = pairDoc.RootElement.GetProperty("token").GetString()!;
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tok);

        var stateJson = http.GetStringAsync("/api/state").GetAwaiter().GetResult();
        using (var stDoc = JsonDocument.Parse(stateJson))
        {
            AssertEq("3.4.0", stDoc.RootElement.GetProperty("remoteInfo").GetProperty("version").GetString());
            Assert(stDoc.RootElement.TryGetProperty("cloudSync", out _), "/api/state 应包含 cloudSync 状态段");
        }

        // 3. Create session in PlanReadOnly -> /commit must be blocked -> /config switches to AutoEdit -> /commit succeeds!
        var (okSess, msgSess, sess) = mgr.CreateSession(MobileAgentProvider.FastApi, repoDir.Root, "OrcaTest", false, MobileAgentPermissionMode.PlanReadOnly, "gpt-test", true);
        Assert(okSess && sess is not null, msgSess);

        var blockedCommit = http.PostAsync($"/api/agents/sessions/{sess!.SessionId}/commit", new StringContent("{\"message\":\"should block\"}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.BadRequest, blockedCommit.StatusCode);

        var cfgResp = http.PostAsync($"/api/agents/sessions/{sess.SessionId}/config", new StringContent("{\"permissionMode\":\"autoedit\",\"model\":\"gpt-6.2-sol\",\"turboMode\":false}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.OK, cfgResp.StatusCode);

        var okCommit = http.PostAsync($"/api/agents/sessions/{sess.SessionId}/commit", new StringContent("{\"message\":\"feat: mobile commit\"}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(HttpStatusCode.OK, okCommit.StatusCode);
    }

    // ==================== Test Doubles & Helpers ====================

    private sealed class InMemoryCloudStorage : ICloudStorageProvider
    {
        public string ProviderName => "InMemoryMockDrive";
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<string> EnsureRootAsync(CancellationToken ct = default) => Task.FromResult("mock-root-id");

        public Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            var key = relPath.Replace('\\', '/').Trim('/');
            return Task.FromResult(Files.TryGetValue(key, out var b) ? b.ToArray() : null);
        }

        public Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default)
        {
            var key = relPath.Replace('\\', '/').Trim('/');
            Files[key] = bytes.ToArray();
            return Task.FromResult(new RemoteFileRef(existingFileId ?? $"id:{key}", key, bytes.Length, DateTime.UtcNow));
        }

        public Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            var key = relPath.Replace('\\', '/').Trim('/');
            return Task.FromResult(Files.Remove(key));
        }
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private static HttpResponseMessage JsonResp(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static int CountOccurrences(string text, string pattern)
    {
        int count = 0, idx = 0;
        while ((idx = text.IndexOf(pattern, idx, StringComparison.Ordinal)) >= 0) { count++; idx += pattern.Length; }
        return count;
    }

    private static void Assert(bool cond, string msg) { if (!cond) throw new InvalidOperationException(msg); }
    private static void AssertEq<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"期望 {expected}，实际 {actual}"); }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ftc-cloud-test-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }
}
