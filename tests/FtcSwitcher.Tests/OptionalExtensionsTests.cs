using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FtcSwitcher.Extensions;
using FtcSwitcher.Memory;

namespace FtcSwitcher.Tests;

internal static class OptionalExtensionsTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("P6_EXTENSIONS_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"P6_EXTENSIONS_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        // T-19: Bi-Temporal Knowledge Graph Memory
        RunCase("T-19 治理边界：拒绝 SessionEphemeral、凭据、绝对路径、vault/ 与命令行写入", TestT19GovernanceGuards);
        RunCase("T-19 双时态冲突失效与点时态回溯查询 QueryAsOf", TestT19ConflictInvalidationAndPointInTimeQuery);
        RunCase("T-19 纯 C# BM25 + 余弦混合检索不返过期或已失效事实", TestT19HybridSearchExcludesStaleFacts);
        RunCase("T-19 睡眠巩固衰减/归档/冗余合并/规模控制与不可复活墓碑单文件持久化往返", TestT19SleepConsolidationAndSingleFilePersistence);

        // T-20: Local 0.6B-1.7B GBNF Constrained Decoding + Zero-Delay Rule Fallback
        RunCase("T-20 GBNF 语法模板生成与严格白名单校验（拦截非法 JSON/额外字段/未知技能情绪/注入/凭据）", TestT20GbnfGrammarAndStrictWhitelistValidation);
        RunCase("T-20 默认关闭与非 127.0.0.1 回环拒绝（零网络零费用零切号额度触碰）", TestT20DefaultDisabledAndNonLoopbackRejection);
        RunCase("T-20 动态空闲回环端口 Mock llama.cpp：正常约束解码与超时/取消/断联/HTTP错/非法输出瞬间回退规则引擎", TestT20LoopbackMockLlamaNormalAndFallbacks);

        // T-23: Four Ecosystem Levers
        RunCase("T-23 独立开关默认全关 + WorkerW <-> TOPMOST 切换、探查失败回退与会议/反作弊即时隐藏", TestT23DesktopLayerModeController);
        RunCase("T-23 Spout2 零拷贝共享契约：默认关闭与会议/反作弊/敏感气泡/账号界面隐私拦截", TestT23Spout2SharePrivacyPolicy);
        RunCase("T-23 VTube Studio 127.0.0.1:8001 只读参数桥接：协议帧往返、回环 WS 实测、非回环与外部配置修改拦截", TestT23VTubeStudioBridgeProtocolAndLoopback);
        RunCase("T-23 WASM 插件 Fuel 计量沙箱：魔数/体积/Fuel/内存/vault 路径与危险导入拦截", TestT23WasmPluginSandboxPolicyAndFuelMeter);
    }

    private static void RunCase(string name, Action body)
    {
        body();
        Console.WriteLine($"  [PASS] {name}");
    }

    // =========================================================================
    // T-19 Tests
    // =========================================================================

    private static void TestT19GovernanceGuards()
    {
        var now = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
        var graph = new BiTemporalMemoryGraph(clock: () => now);

        var sessionRes = graph.AddFact("user", "prefers_editor", "Antigravity", MemoryTier.SessionEphemeral);
        Assert(!sessionRes.Success && sessionRes.Error == BiTemporalGraphError.SessionTierForbidden,
            $"SessionEphemeral 必须被拒绝，实际 {sessionRes.Error}");

        var credRes = graph.AddFact("user", "note", "Bearer demo_fake_secret_token_987654321", MemoryTier.LongTermPreference);
        Assert(!credRes.Success && credRes.Error == BiTemporalGraphError.BlockedCredential,
            $"凭据内容必须被拒绝，实际 {credRes.Error}");

        var winPathRes = graph.AddFact("user", "workspace", @"D:\DemoProjects\SampleApp", MemoryTier.WorkspaceEvent);
        Assert(!winPathRes.Success && winPathRes.Error == BiTemporalGraphError.BlockedAbsolutePath,
            $"Windows 绝对路径必须被拒绝，实际 {winPathRes.Error}");

        var unixPathRes = graph.AddFact("user", "workspace", "/home/demo/private_repo", MemoryTier.WorkspaceEvent);
        Assert(!unixPathRes.Success && unixPathRes.Error == BiTemporalGraphError.BlockedAbsolutePath,
            $"Unix 绝对路径必须被拒绝，实际 {unixPathRes.Error}");

        var vaultRes = graph.AddFact("user", "reads", "vault/codex-accounts.json", MemoryTier.WorkspaceEvent);
        Assert(!vaultRes.Success && vaultRes.Error == BiTemporalGraphError.BlockedAbsolutePath,
            $"vault/ 路径必须被拒绝，实际 {vaultRes.Error}");

        var artifactRes = graph.AddFact("user", "uses_file", "stage-calibration.json", MemoryTier.WorkspaceEvent);
        Assert(!artifactRes.Success && artifactRes.Error == BiTemporalGraphError.BlockedExcludedArtifact,
            $"被排除的本机校准文件必须被拒绝，实际 {artifactRes.Error}");

        var cmdRes = graph.AddFact("user", "ran_step", "dotnet build -c Release && dotnet test", MemoryTier.WorkspaceEvent);
        Assert(!cmdRes.Success && cmdRes.Error == BiTemporalGraphError.BlockedCommandLine,
            $"完整命令行必须被拒绝，实际 {cmdRes.Error}");

        AssertEq(0, graph.EdgeCount);
    }

    private static void TestT19ConflictInvalidationAndPointInTimeQuery()
    {
        var t1 = new DateTimeOffset(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);
        var current = t1;
        var graph = new BiTemporalMemoryGraph(clock: () => current);

        var r1 = graph.AddFact(
            subject: "user",
            predicate: "primary_editor",
            obj: "VSCode",
            sourceTier: MemoryTier.LongTermPreference,
            validFromUtc: t1,
            confidence: 0.90,
            salience: 0.85,
            summaryText: "用户当前主力编辑器是 VSCode",
            edgeId: "ed-vscode");
        Assert(r1.Success && r1.Value is not null, $"写入事实 A 应成功：{r1.Message}");

        // Move time forward to t2 and insert conflicting primary editor B.
        current = t2;
        var r2 = graph.AddFact(
            subject: "user",
            predicate: "primary_editor",
            obj: "Antigravity",
            sourceTier: MemoryTier.LongTermPreference,
            validFromUtc: t2,
            confidence: 0.95,
            salience: 0.92,
            summaryText: "用户当前主力编辑器切换为 Antigravity",
            edgeId: "ed-antigravity");
        Assert(r2.Success && r2.Value is not null, $"写入冲突事实 B 应成功：{r2.Message}");
        Assert(r2.InvalidatedEdgeIds is { Count: 1 } && r2.InvalidatedEdgeIds[0] == "ed-vscode",
            "冲突事实插入必须自动将旧事实 ed-vscode 标记为失效");

        var oldEdge = graph.GetEdge("ed-vscode");
        Assert(oldEdge is not null && oldEdge.InvalidAtUtc == t2 && oldEdge.SupersededByEdgeId == "ed-antigravity",
            $"旧事实必须保留可溯源信息（InvalidAtUtc=t2, SupersededByEdgeId=ed-antigravity），实际 {oldEdge}");

        // Bi-temporal QueryAsOf #1: on Jan 15 as known on Jan 15 -> VSCode
        var jan15 = t1.AddDays(5);
        var asOfJan15 = graph.QueryAsOf("user", validAtUtc: jan15, asOfRecordedUtc: jan15, predicate: "primary_editor");
        AssertEq(1, asOfJan15.Count);
        AssertEq("VSCode", asOfJan15[0].Object);

        // Bi-temporal QueryAsOf #2: on Feb 15 as known on Feb 15 -> Antigravity only
        var feb15 = t2.AddDays(5);
        var asOfFeb15 = graph.QueryAsOf("user", validAtUtc: feb15, asOfRecordedUtc: feb15, predicate: "primary_editor");
        AssertEq(1, asOfFeb15.Count);
        AssertEq("Antigravity", asOfFeb15[0].Object);

        // Bi-temporal QueryAsOf #3: retrospective transaction-time check (what did we believe on Jan 15 about Feb 15?)
        var retroBelief = graph.QueryAsOf("user", validAtUtc: feb15, asOfRecordedUtc: jan15, predicate: "primary_editor");
        AssertEq(1, retroBelief.Count);
        AssertEq("VSCode", retroBelief[0].Object);

        // Time-windowed fact with explicit ValidToUtc
        var sprintEnd = t2.AddDays(3);
        var rSprint = graph.AddFact(
            subject: "user",
            predicate: "temporary_focus",
            obj: "P6Extensions",
            sourceTier: MemoryTier.WorkspaceEvent,
            validFromUtc: t2,
            validToUtc: sprintEnd,
            edgeId: "ed-sprint");
        Assert(rSprint.Success, rSprint.Message);
        AssertEq(1, graph.QueryAsOf("user", validAtUtc: t2.AddDays(1), asOfRecordedUtc: feb15, predicate: "temporary_focus").Count);
        AssertEq(0, graph.QueryAsOf("user", validAtUtc: feb15, asOfRecordedUtc: feb15, predicate: "temporary_focus").Count);

        // Full history retains both superseded and active edges for traceability
        var history = graph.GetEntityHistory("user", predicate: "primary_editor");
        AssertEq(2, history.Count);
    }

    private static void TestT19HybridSearchExcludesStaleFacts()
    {
        var t1 = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 3, 10, 10, 0, 0, TimeSpan.Zero);
        var now = t1;
        var graph = new BiTemporalMemoryGraph(clock: () => now);

        // Old superseded editor fact (will be invalidated at t2)
        Assert(graph.AddFact(
            "user", "primary_editor", "OldEditor", MemoryTier.LongTermPreference,
            validFromUtc: t1,
            summaryText: "用户主力编辑器偏好 OldEditor 编写代码",
            edgeId: "ed-old",
            embedding: [0.98f, 0.15f, 0.0f]).Success, "添加旧事实失败");

        // Expired temporary campaign fact (ValidToUtc = t1 + 2d)
        Assert(graph.AddFact(
            "user", "sprint_goal", "ExpiredEditorBenchmark", MemoryTier.WorkspaceEvent,
            validFromUtc: t1,
            validToUtc: t1.AddDays(2),
            summaryText: "过期的主力编辑器性能对比任务",
            edgeId: "ed-expired",
            embedding: [0.99f, 0.10f, 0.0f]).Success, "添加过期事实失败");

        // Advance clock to t2 and supersede OldEditor -> Antigravity
        now = t2;
        Assert(graph.AddFact(
            "user", "primary_editor", "Antigravity", MemoryTier.LongTermPreference,
            validFromUtc: t2,
            summaryText: "用户当前主力编辑器是 Antigravity 编程助手",
            edgeId: "ed-new",
            embedding: [0.95f, 0.25f, 0.0f]).Success, "添加新事实失败");

        // Active unrelated fact
        Assert(graph.AddFact(
            "user", "theme_preference", "NordDark", MemoryTier.LongTermPreference,
            validFromUtc: t2,
            summaryText: "界面配色偏好深色极简主题",
            edgeId: "ed-theme",
            embedding: [0.0f, 0.0f, 1.0f]).Success, "添加主题事实失败");

        // Hybrid search as of t2+1d must NOT return invalidated ed-old or expired ed-expired!
        var hits = graph.SearchHybrid(
            queryText: "主力编辑器 Antigravity",
            queryEmbedding: [0.96f, 0.22f, 0.0f],
            asOfUtc: t2.AddDays(1),
            topK: 5);

        Assert(hits.Count >= 1, "混合检索应命中当前有效事实");
        AssertEq("ed-new", hits[0].Edge.EdgeId);
        Assert(hits[0].Bm25Score > 0.0 && hits[0].CosineScore > 0.9,
            $"命中项应同时具备 BM25 ({hits[0].Bm25Score:F3}) 与余弦分 ({hits[0].CosineScore:F3})");
        Assert(!hits.Any(h => h.Edge.EdgeId is "ed-old" or "ed-expired"),
            "默认混合检索严禁被已失效或已过期事实污染");

        // Pure vector search should rank ed-theme #1 for theme vector
        var vecOnly = graph.SearchHybrid(
            queryText: null,
            queryEmbedding: [0.0f, 0.0f, 1.0f],
            asOfUtc: t2.AddDays(1),
            topK: 3);
        Assert(vecOnly.Count == 1 && vecOnly[0].Edge.EdgeId == "ed-theme" && vecOnly[0].CosineScore > 0.99,
            "纯向量检索应精准命中 ed-theme");
    }

    private static void TestT19SleepConsolidationAndSingleFilePersistence()
    {
        using var dir = new TempDir();
        var filePath = Path.Combine(dir.Path, "bitemporal-graph.json");

        var t0 = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
        var now = t0;
        var graph = new BiTemporalMemoryGraph(filePath, clock: () => now);

        // 1) Low-weight untouched fact that should decay and archive after 120 days
        Assert(graph.AddFact(
            "user", "minor_note", "TransientTip", MemoryTier.WorkspaceEvent,
            confidence: 0.25, salience: 0.30, edgeId: "ed-decay").Success, "写入待衰减边失败");

        // 2) Active high-salience fact that we touch recently so it survives consolidation
        Assert(graph.AddFact(
            "user", "reply_language", "SimplifiedChinese", MemoryTier.LongTermPreference,
            confidence: 0.95, salience: 0.90, edgeId: "ed-keep").Success, "写入高权重边失败");

        // 3) Conflicting pair so old edge becomes invalidated and archived during sleep
        Assert(graph.AddFact("user", "build_tool", "MSBuild", MemoryTier.WorkspaceEvent, edgeId: "ed-build-old").Success, "写入旧构建工具失败");
        now = t0.AddDays(1);
        Assert(graph.AddFact("user", "build_tool", "DotnetCli", MemoryTier.WorkspaceEvent, edgeId: "ed-build-new").Success, "写入新构建工具失败");

        // 4) Redundant duplicate active observations (same Subject, Predicate, Object) for sleep merge
        Assert(graph.AddFact("user", "uses_lang", "CSharp", MemoryTier.LongTermPreference, confidence: 0.80, salience: 0.70, tags: ["dotnet"], edgeId: "ed-dup-1", exclusivePredicate: false).Success, "写入重复边 1 失败");
        Assert(graph.AddFact("user", "uses_lang", "CSharp", MemoryTier.LongTermPreference, confidence: 0.85, salience: 0.75, tags: ["backend"], edgeId: "ed-dup-2", exclusivePredicate: false).Success, "写入重复边 2 失败");

        // 5) Irreversible revocation tombstone
        Assert(graph.AddFact("user", "temp_pref", "ToBeRevoked", MemoryTier.LongTermPreference, edgeId: "ed-revoked").Success, "写入待撤销边失败");
        var revRes = graph.RevokeEdge("ed-revoked", "user-requested-forget");
        Assert(revRes.Success, revRes.Message);
        Assert(graph.GetEdge("ed-revoked") is null, "撤销后边应被立即移除");

        // Advance 120 days; touch ed-keep & ed-build-new & ed-dup-2 so they stay fresh
        now = t0.AddDays(120);
        Assert(graph.TouchEdge("ed-keep", now), "TouchEdge 应成功");
        Assert(graph.TouchEdge("ed-build-new", now), "TouchEdge 应成功");
        Assert(graph.TouchEdge("ed-dup-2", now), "TouchEdge 应成功");

        var report = graph.RunSleepConsolidation(now, new SleepConsolidationOptions(
            DecayGracePeriod: TimeSpan.FromDays(7),
            DecayHalfLifeDays: 20.0,
            SalienceDecayFloor: 0.05,
            ArchiveSalienceThreshold: 0.15,
            ArchiveConfidenceThreshold: 0.35,
            MaxActiveEdges: 10,
            MaxTotalEdges: 4));

        Assert(report.DecayedEdgeCount >= 1, $"应发生未触达事实衰减，实际 {report.DecayedEdgeCount}");
        Assert(report.ArchivedInvalidatedCount >= 1, $"应归档已失效旧边，实际 {report.ArchivedInvalidatedCount}");
        Assert(report.ArchivedLowSalienceCount >= 1, $"低权重衰减边应被归档，实际 {report.ArchivedLowSalienceCount}");
        Assert(report.MergedRedundantEdgeCount == 1, $"冗余重复边应合并 1 条，实际 {report.MergedRedundantEdgeCount}");
        Assert(report.PreservedTombstoneCount == 1, $"不可复活撤销标记必须完整保留，实际 {report.PreservedTombstoneCount}");
        Assert(graph.EdgeCount <= 4, $"睡眠巩固后图谱规模应受 MaxTotalEdges=4 控制，实际 {graph.EdgeCount}");

        var mergedDup = graph.GetEdge("ed-dup-2");
        Assert(mergedDup is not null && mergedDup.Confidence > 0.85 && mergedDup.Tags is { Count: 2 },
            $"合并后的规范边应保留增强置信度与合并标签，实际 {mergedDup}");

        // Verify single-file local persistence (exactly 1 file in storage directory, zero servers)
        var diskFiles = Directory.GetFiles(dir.Path);
        AssertEq(1, diskFiles.Length);
        AssertEq(filePath, diskFiles[0]);

        // Reload in a brand-new instance and verify round-trip + irreversible tombstone protection
        var reloaded = new BiTemporalMemoryGraph(filePath, clock: () => now);
        AssertEq(graph.EdgeCount, reloaded.EdgeCount);
        AssertEq(1, reloaded.TombstoneCount);
        Assert(reloaded.GetEdge("ed-keep")?.Object == "SimplifiedChinese", "重载后应保留高权重有效事实");
        Assert(reloaded.GetEdge("ed-revoked") is null, "重载后已撤销事实不可复活");

        var resurrectAttempt = reloaded.AddFact("user", "temp_pref", "Revived", MemoryTier.LongTermPreference, edgeId: "ed-revoked");
        Assert(!resurrectAttempt.Success && resurrectAttempt.Error == BiTemporalGraphError.BlockedTombstoned,
            $"重新插入已撤销 EdgeId 必须被不可复活墓碑拦截，实际 {resurrectAttempt.Error}");
    }

    // =========================================================================
    // T-20 Tests
    // =========================================================================

    private static void TestT20GbnfGrammarAndStrictWhitelistValidation()
    {
        string[] allowedSkills = ["dawn_slash", "alert_ping", "idle_nod"];
        string[] allowedEmotions = ["happy", "alert", "calm"];

        // 1) GBNF grammar generation
        var gbnf = ConstrainedJsonDecoderContract.GenerateReactionGbnf(allowedSkills, allowedEmotions, maxShortLineChars: 36);
        Assert(gbnf.Contains("root ::=", StringComparison.Ordinal), "GBNF 应包含 root 产生式");
        Assert(gbnf.Contains("skill-id ::=", StringComparison.Ordinal) && gbnf.Contains("dawn_slash", StringComparison.Ordinal),
            "GBNF 应约束 skill-id 白名单");
        Assert(gbnf.Contains("emotion ::=", StringComparison.Ordinal) && gbnf.Contains("alert", StringComparison.Ordinal),
            "GBNF 应约束 emotion 白名单");
        Assert(gbnf.Contains("safe-char{1,36}", StringComparison.Ordinal), "GBNF 应约束 short-line 长度上限");

        // Unsafe enum token in generator must throw
        bool threwOnUnsafeEnum = false;
        try { _ = ConstrainedJsonDecoderContract.GenerateReactionGbnf(["bad\"; rm -rf /"], allowedEmotions); }
        catch (ArgumentException) { threwOnUnsafeEnum = true; }
        Assert(threwOnUnsafeEnum, "非法技能标识应禁止生成 GBNF 语法");

        // 2) Valid JSON passes strict validation
        var validJson = """{"skillId":"dawn_slash","emotion":"happy","shortLine":"测试全通过，稳稳收工！"}""";
        var okRes = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(validJson, allowedSkills, allowedEmotions, 36);
        Assert(okRes.IsValid && okRes.Payload is not null, $"合法约束 JSON 应校验通过：{okRes.Message}");
        AssertEq("dawn_slash", okRes.Payload!.SkillId);
        AssertEq("happy", okRes.Payload.Emotion);

        // 3) Reject non-JSON / prose
        var nonJson = ConstrainedJsonDecoderContract.ValidateConstrainedOutput("好的，输出如下：{\"skillId\":\"idle_nod\"}", allowedSkills, allowedEmotions);
        Assert(!nonJson.IsValid && nonJson.Error == ConstrainedValidationError.InvalidJson, $"非纯 JSON 应拒绝，实际 {nonJson.Error}");

        // 4) Reject extra dangerous fields
        var extraField = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"calm","shortLine":"你好","toolCall":"delete_all"}""",
            allowedSkills, allowedEmotions);
        Assert(!extraField.IsValid && extraField.Error == ConstrainedValidationError.ExtraFieldForbidden,
            $"额外危险字段必须拒绝，实际 {extraField.Error}");

        // 5) Reject unknown skillId
        var badSkill = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"secret_admin_skill","emotion":"calm","shortLine":"你好"}""",
            allowedSkills, allowedEmotions);
        Assert(!badSkill.IsValid && badSkill.Error == ConstrainedValidationError.UnknownSkillId,
            $"未知技能 ID 必须拒绝，实际 {badSkill.Error}");

        // 6) Reject unknown emotion
        var badEmotion = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"berserk","shortLine":"你好"}""",
            allowedSkills, allowedEmotions);
        Assert(!badEmotion.IsValid && badEmotion.Error == ConstrainedValidationError.UnknownEmotion,
            $"未知情绪枚举必须拒绝，实际 {badEmotion.Error}");

        // 7) Reject over-length shortLine
        var tooLong = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"calm","shortLine":"这是一段故意超出三十六个字符长度限制的超级长吐槽文本用来触发安全长度截断拒绝规则"}""",
            allowedSkills, allowedEmotions, maxShortLineChars: 24);
        Assert(!tooLong.IsValid && tooLong.Error == ConstrainedValidationError.ShortLineEmptyOrTooLong,
            $"超长文本必须拒绝，实际 {tooLong.Error}");

        // 8) Reject script / XSS / command injection / credentials / paths
        var xss = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"calm","shortLine":"<script>alert(1)</script>"}""",
            allowedSkills, allowedEmotions);
        Assert(!xss.IsValid && xss.Error == ConstrainedValidationError.UnsafeContentDetected,
            $"脚本注入必须拒绝，实际 {xss.Error}");

        var shellInj = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"calm","shortLine":"ok && powershell -c whoami"}""",
            allowedSkills, allowedEmotions);
        Assert(!shellInj.IsValid && shellInj.Error == ConstrainedValidationError.UnsafeContentDetected,
            $"命令注入必须拒绝，实际 {shellInj.Error}");

        var credLeak = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"calm","shortLine":"Bearer fake_token_abc12345678"}""",
            allowedSkills, allowedEmotions);
        Assert(!credLeak.IsValid && credLeak.Error == ConstrainedValidationError.CredentialOrSecretDetected,
            $"凭据泄露文本必须拒绝，实际 {credLeak.Error}");

        var vaultPath = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            """{"skillId":"idle_nod","emotion":"calm","shortLine":"读取 vault/auth.json"}""",
            allowedSkills, allowedEmotions);
        Assert(!vaultPath.IsValid && vaultPath.Error is ConstrainedValidationError.CredentialOrSecretDetected or ConstrainedValidationError.UnsafeContentDetected,
            $"vault 路径引用必须拒绝，实际 {vaultPath.Error}");
    }

    private static void TestT20DefaultDisabledAndNonLoopbackRejection()
    {
        Assert(!LocalLlamaSidecarOptions.Default.Enabled, "T-20 端侧模型默认必须关闭");
        Assert(ConstrainedJsonDecoderContract.ZeroCostLocalOnly
            && ConstrainedJsonDecoderContract.NeverTouchesCodingQuotaPool
            && ConstrainedJsonDecoderContract.OfflineCapable,
            "T-20 契约常量必须保证 0 费用、不触碰编程切号额度、断网可用");

        string[] skills = ["dawn_slash", "alert_ping", "idle_nod"];
        string[] emotions = ["happy", "alert", "calm"];
        var ctx = new ReactionTriggerContext(CompanionReactionEventKind.ApprovalPending, "alpha", IsOffline: true);

        // Default disabled -> instant rule tree fallback
        using (var defaultClient = new LocalLlamaConstrainedClient())
        {
            var r = defaultClient.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!r.UsedLocalModel && r.FallbackReason == RuleFallbackReason.FeatureDisabledByDefault,
                $"默认关闭应直接回退规则行为树，实际 {r.FallbackReason}");
            Assert(!r.TouchedCloudOrCodingQuota, "绝不可触碰云端或切号额度");
            AssertEq("alert_ping", r.Payload.SkillId);
            AssertEq("alert", r.Payload.Emotion);
        }

        // Reject any remote/cloud/LAN/HTTPS endpoint without making any network call
        string[] forbiddenEndpoints =
        [
            "https://api.openai.com/v1/chat/completions",
            "http://192.168.1.25:8081/completion",
            "http://0.0.0.0:8081/completion",
            "http://example.com:8081/completion",
            "https://127.0.0.1:8081/completion",
            "http://user:pass@127.0.0.1:8081/completion"
        ];
        foreach (var badUrl in forbiddenEndpoints)
        {
            Assert(!ConstrainedJsonDecoderContract.TryValidateLoopbackEndpoint(badUrl, out _, out _),
                $"应拒绝非 127.0.0.1 http 回环地址：{badUrl}");

            using var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(Enabled: true, EndpointUrl: badUrl));
            var r = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!r.UsedLocalModel && r.FallbackReason == RuleFallbackReason.NonLoopbackEndpointRejected,
                $"非法端点 {badUrl} 应零延迟回退，实际 {r.FallbackReason}");
            Assert(!r.TouchedCloudOrCodingQuota, "回退不得触碰云端额度");
        }
    }

    private static void TestT20LoopbackMockLlamaNormalAndFallbacks()
    {
        string[] skills = ["dawn_slash", "alert_ping", "encourage_pat", "idle_nod"];
        string[] emotions = ["happy", "alert", "concerned", "calm"];
        var ctx = new ReactionTriggerContext(CompanionReactionEventKind.BuildRecovered, "aether");

        string? capturedRequestBody = null;
        Func<string, (int StatusCode, string StatusText, string Body, int DelayMs, string? Location)> responder = _ =>
            (200, "OK", """{"content":"{\"skillId\":\"dawn_slash\",\"emotion\":\"happy\",\"shortLine\":\"连红转绿，漂亮！\"}"}""", 0, null);

        using var server = new LoopbackHttpMockServer(reqBody =>
        {
            capturedRequestBody = reqBody;
            return responder(reqBody);
        });

        // 1) Normal GBNF constrained decoding over dynamic free loopback port
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{server.Port}/completion",
            TimeoutMs: 2000)))
        {
            var res = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.None,
                $"Mock llama.cpp 正常响应应通过校验：{res.DiagnosticMessage}");
            Assert(!res.TouchedCloudOrCodingQuota, "端侧推理不得触碰云端或切号额度");
            AssertEq("dawn_slash", res.Payload.SkillId);
            AssertEq("happy", res.Payload.Emotion);
            AssertEq("连红转绿，漂亮！", res.Payload.ShortLine);
            Assert(capturedRequestBody is not null
                && capturedRequestBody.Contains("\"grammar\"", StringComparison.Ordinal)
                && capturedRequestBody.Contains("dawn_slash", StringComparison.Ordinal),
                "发往 llama.cpp 的请求必须携带 GBNF grammar 字段");
        }

        // 2) Timeout -> immediate deterministic fallback
        responder = _ => (200, "OK", """{"content":"{\"skillId\":\"idle_nod\",\"emotion\":\"calm\",\"shortLine\":\"太慢了\"}"}""", 800, null);
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{server.Port}/completion",
            TimeoutMs: 150)))
        {
            var res = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.RequestTimeout,
                $"超时应瞬间回退规则引擎，实际 {res.FallbackReason}");
            AssertEq("dawn_slash", res.Payload.SkillId);
        }

        // 3) Explicit caller cancellation -> CallerCancelled fallback
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{server.Port}/completion",
            TimeoutMs: 3000)))
        {
            using var cts = new CancellationTokenSource(80);
            var res = client.DecideAsync(ctx, skills, emotions, cts.Token).GetAwaiter().GetResult();
            Assert(!res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.CallerCancelled,
                $"显式取消应记录 CallerCancelled 并回退规则引擎，实际 {res.FallbackReason}");
        }

        // 4) HTTP 500 error -> HttpErrorStatus fallback
        responder = _ => (500, "Internal Server Error", "oom", 0, null);
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{server.Port}/completion",
            TimeoutMs: 1500)))
        {
            var res = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.HttpErrorStatus,
                $"HTTP 500 应回退规则引擎，实际 {res.FallbackReason}");
        }

        // 5) HTTP 302 redirect to external URL -> RedirectBlocked (never follows redirects!)
        responder = _ => (302, "Found", string.Empty, 0, "https://api.openai.com/v1/chat/completions");
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{server.Port}/completion",
            TimeoutMs: 1500)))
        {
            var res = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.RedirectBlocked,
                $"HTTP 302 重定向必须被拦截而非跟跳，实际 {res.FallbackReason}");
        }

        // 6) Malicious / invalid JSON output from model -> GrammarValidationFailed fallback
        responder = _ => (200, "OK", """{"content":"{\"skillId\":\"unknown_hack\",\"emotion\":\"happy\",\"shortLine\":\"<script>x</script>\"}"}""", 0, null);
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{server.Port}/completion",
            TimeoutMs: 1500)))
        {
            var res = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!res.UsedLocalModel
                && res.FallbackReason == RuleFallbackReason.GrammarValidationFailed
                && res.ValidationError == ConstrainedValidationError.UnknownSkillId,
                $"非法模型输出必须拦截并回退规则引擎，实际 {res.FallbackReason}/{res.ValidationError}");
            Assert(skills.Contains(res.Payload.SkillId) && emotions.Contains(res.Payload.Emotion),
                "回退后的规则输出必须始终满足白名单");
        }

        // 7) Server shut down (port disconnected) -> EndpointUnavailable fallback
        // (Windows loopback TCP SYN retries take ~2s before emitting WSAECONNREFUSED, so allow >3s timeout.)
        int closedPort = server.Port;
        server.Dispose();
        using (var client = new LocalLlamaConstrainedClient(new LocalLlamaSidecarOptions(
            Enabled: true,
            EndpointUrl: $"http://127.0.0.1:{closedPort}/completion",
            TimeoutMs: 5000)))
        {
            var res = client.DecideAsync(ctx, skills, emotions).GetAwaiter().GetResult();
            Assert(!res.UsedLocalModel && res.FallbackReason == RuleFallbackReason.EndpointUnavailable,
                $"服务未部署或断联应回退 EndpointUnavailable，实际 {res.FallbackReason}");
        }
    }

    // =========================================================================
    // T-23 Tests
    // =========================================================================

    private static void TestT23DesktopLayerModeController()
    {
        var probe = new FakeDesktopLayerProbe();
        var hub = new EcosystemLeversController(desktopLayerProbe: probe);

        // Verify all 4 ecosystem levers default to false and can be toggled independently
        var def = hub.Config;
        Assert(!def.WorkerWWallpaperEnabled && !def.Spout2ShareEnabled && !def.VTubeStudioBridgeEnabled && !def.WasmPluginSandboxEnabled,
            "T-23 四小杠杆默认必须全部关闭");
        Assert(EcosystemLeversConfig.VaultAccessForbidden, "T-23 必须声明永不接触 vault/");

        var stageHwnd = new IntPtr(0x1234);

        // 1) Wallpaper lever disabled by default -> requesting WorkerW stays safely in TOPMOST
        var sDisabled = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.WorkerWWallpaper);
        Assert(sDisabled.EffectiveMode == DesktopLayerMode.TopMostOverlay
            && sDisabled.IsTopMost
            && sDisabled.Reason == DesktopLayerTransitionReason.WallpaperLeverDisabled,
            $"壁纸层开关未开启时应保持 TOPMOST，实际 {sDisabled}");

        // 2) Enable WorkerW lever independently (other 3 remain false)
        hub.SetWorkerWWallpaperEnabled(true);
        Assert(hub.Config.WorkerWWallpaperEnabled && !hub.Config.Spout2ShareEnabled && !hub.Config.VTubeStudioBridgeEnabled && !hub.Config.WasmPluginSandboxEnabled,
            "单开关切换不得影响其余杠杆");

        // 3) WorkerW probe succeeds -> switches to WorkerW wallpaper layer
        var sWorkerW = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.WorkerWWallpaper);
        Assert(sWorkerW.EffectiveMode == DesktopLayerMode.WorkerWWallpaper
            && sWorkerW.IsVisible && !sWorkerW.IsTopMost
            && sWorkerW.AttachedWorkerWHwnd == probe.FakeWorkerWHwnd,
            $"应成功挂载至 WorkerW 壁纸层，实际 {sWorkerW}");

        // 4) Switch back to TOPMOST cleanly
        var sTopMost = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.TopMostOverlay);
        Assert(sTopMost.EffectiveMode == DesktopLayerMode.TopMostOverlay
            && sTopMost.IsVisible && sTopMost.IsTopMost
            && sTopMost.AttachedWorkerWHwnd == IntPtr.Zero,
            $"应切回 TOPMOST 形态，实际 {sTopMost}");

        // 5) WorkerW probe failure -> safe fallback to TOPMOST
        probe.FindSucceeds = false;
        var sProbeFail = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.WorkerWWallpaper);
        Assert(sProbeFail.EffectiveMode == DesktopLayerMode.TopMostOverlay
            && sProbeFail.IsTopMost
            && sProbeFail.Reason == DesktopLayerTransitionReason.WorkerWProbeFailedFallbackTopMost,
            $"WorkerW 探查失败应安全回退 TOPMOST，实际 {sProbeFail}");
        probe.FindSucceeds = true;

        // 6) Meeting mode -> immediately hides stage even from WorkerW mode
        _ = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.WorkerWWallpaper);
        var sMeeting = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.WorkerWWallpaper, isMeetingMode: true);
        Assert(sMeeting.EffectiveMode == DesktopLayerMode.Hidden
            && !sMeeting.IsVisible && !sMeeting.IsTopMost
            && sMeeting.Reason == DesktopLayerTransitionReason.HiddenForMeetingMode
            && probe.HideCalls >= 1,
            $"会议模式必须立即隐藏舞台，实际 {sMeeting}");

        // 7) Anti-cheat process detected (Vanguard vgc.exe) -> immediately hides stage
        var sAntiCheat = hub.DesktopLayer.ApplyMode(stageHwnd, DesktopLayerMode.TopMostOverlay, runningProcessNames: ["explorer", "vgc.exe"]);
        Assert(sAntiCheat.EffectiveMode == DesktopLayerMode.Hidden
            && !sAntiCheat.IsVisible && !sAntiCheat.IsTopMost
            && sAntiCheat.Reason == DesktopLayerTransitionReason.HiddenForAntiCheat,
            $"命中反作弊必须立即隐藏舞台，实际 {sAntiCheat}");
    }

    private static void TestT23Spout2SharePrivacyPolicy()
    {
        var cleanCtx = new Spout2ShareContext(FrameWidth: 1920, FrameHeight: 1080);

        // Default off
        var d0 = Spout2SharePolicy.Evaluate(Spout2ShareOptions.Default, cleanCtx);
        Assert(!d0.IsAllowed && d0.BlockReason == Spout2ShareBlockReason.DisabledByDefault, "Spout2 默认必须关闭");

        var enabled = new Spout2ShareOptions(Enabled: true, SenderName: "FtcSwitcher.Stage4K");

        // Clean stage frame allowed with forced bubble & account UI stripping
        var dOk = Spout2SharePolicy.Evaluate(enabled, cleanCtx);
        Assert(dOk.IsAllowed && dOk.ShouldPublishStageTextureOnly && dOk.MustStripBubblesAndAccountUi && dOk.EffectiveSenderName == "FtcSwitcher.Stage4K",
            $"显式启用且纯净舞台画面应允许声明共享：{dOk.Message}");

        // Meeting mode blocked
        var dMeet = Spout2SharePolicy.Evaluate(enabled, cleanCtx with { IsMeetingMode = true });
        Assert(!dMeet.IsAllowed && dMeet.BlockReason == Spout2ShareBlockReason.MeetingModeActive, "会议模式必须阻断 Spout2");

        // Anti-cheat blocked (via process list)
        var dAc = Spout2SharePolicy.Evaluate(enabled, cleanCtx with { RunningProcessNames = ["BEService_x64.exe"] });
        Assert(!dAc.IsAllowed && dAc.BlockReason == Spout2ShareBlockReason.AntiCheatActive, "命中反作弊必须阻断 Spout2");

        // Sensitive bubble blocked
        var dBubble = Spout2SharePolicy.Evaluate(enabled, cleanCtx with { HasSensitiveBubbleVisible = true });
        Assert(!dBubble.IsAllowed && dBubble.BlockReason == Spout2ShareBlockReason.SensitiveBubbleForbidden, "敏感气泡存在时必须阻断 Spout2");

        // Account / vault UI blocked (both via option and runtime context)
        var dAcct1 = Spout2SharePolicy.Evaluate(enabled with { IncludeAccountUi = true }, cleanCtx);
        var dAcct2 = Spout2SharePolicy.Evaluate(enabled, cleanCtx with { HasAccountOrVaultUiVisible = true });
        Assert(!dAcct1.IsAllowed && dAcct1.BlockReason == Spout2ShareBlockReason.AccountOrVaultUiForbidden, "选项请求携带账号界面必须拒绝");
        Assert(!dAcct2.IsAllowed && dAcct2.BlockReason == Spout2ShareBlockReason.AccountOrVaultUiForbidden, "账号/vault 界面可见时必须阻断");

        // Privacy / password window blocked
        var dPriv = Spout2SharePolicy.Evaluate(enabled, cleanCtx with { HasPrivacyOrPasswordWindowVisible = true });
        Assert(!dPriv.IsAllowed && dPriv.BlockReason == Spout2ShareBlockReason.PrivacyOverlayForbidden, "隐私/密码窗口可见时必须阻断");

        // Sensitive sender name blocked
        var dSender = Spout2SharePolicy.Evaluate(enabled with { SenderName = "vault_tokens_feed" }, cleanCtx);
        Assert(!dSender.IsAllowed && dSender.BlockReason == Spout2ShareBlockReason.InvalidSenderName, "敏感 SenderName 必须拒绝");
    }

    private static void TestT23VTubeStudioBridgeProtocolAndLoopback()
    {
        // 1) Strict 127.0.0.1:8001 endpoint checks
        Assert(VTubeStudioApiBridge.TryValidateLoopbackEndpoint("ws://127.0.0.1:8001", out _, out _, out _, requireDefaultPort8001: true),
            "标准 127.0.0.1:8001 应通过校验");

        string[] badWsUrls =
        [
            "ws://192.168.1.50:8001",
            "ws://0.0.0.0:8001",
            "ws://vts.example.com:8001",
            "wss://127.0.0.1:8001",
            "http://127.0.0.1:8001",
            "ws://127.0.0.1:8002"
        ];
        foreach (var bad in badWsUrls)
        {
            Assert(!VTubeStudioApiBridge.TryValidateLoopbackEndpoint(bad, out _, out _, out _, requireDefaultPort8001: true),
                $"应拒绝非回环或非 8001 WS 端点：{bad}");
        }

        // 2) Protocol frame building & parsing round-trip
        var authTokenReq = VTubeStudioApiBridge.BuildAuthenticationTokenRequest("req-auth-1", "FTC Companion Bridge", "FTC");
        var checkAuthReq = VTubeStudioApiBridge.ValidateOutboundMessage(authTokenReq);
        Assert(checkAuthReq.Success && checkAuthReq.Envelope?.MessageType == "AuthenticationTokenRequest",
            $"AuthenticationTokenRequest 校验应通过：{checkAuthReq.Message}");

        var paramReadReq = VTubeStudioApiBridge.BuildParameterValueRequest("req-param-1", "FaceAngleX");
        var checkParamReq = VTubeStudioApiBridge.ValidateOutboundMessage(paramReadReq);
        Assert(checkParamReq.Success && checkParamReq.Envelope?.MessageType == "ParameterValueRequest",
            $"ParameterValueRequest 校验应通过：{checkParamReq.Message}");

        var injectReq = VTubeStudioApiBridge.BuildInjectParameterDataRequest(
            "req-inj-1",
            [new VtsTrackingParameterValue("FaceAngleX", 12.5, 0.9), new VtsTrackingParameterValue("MouthOpen", 0.42)]);
        var checkInjectReq = VTubeStudioApiBridge.ValidateOutboundMessage(injectReq);
        Assert(checkInjectReq.Success
            && checkInjectReq.Envelope?.MessageType == "InjectParameterDataRequest"
            && checkInjectReq.Envelope.InjectedParameters.Count == 2
            && Math.Abs(checkInjectReq.Envelope.InjectedParameters[0].Value - 12.5) < 1e-6,
            $"InjectParameterDataRequest 往返解析应通过：{checkInjectReq.Message}");

        // 3) Forbidden external config-mutation requests MUST be rejected
        string[] forbiddenTypes = ["ModelLoadRequest", "MoveModelRequest", "HotkeyTriggerRequest", "ParameterCreationRequest", "ColorTintRequest"];
        foreach (var forbiddenType in forbiddenTypes)
        {
            var badFrame = $$$"""{"apiName":"VTubeStudioPublicAPI","apiVersion":"1.0","requestID":"r1","messageType":"{{{forbiddenType}}}","data":{}}""";
            var res = VTubeStudioApiBridge.ValidateOutboundMessage(badFrame);
            Assert(!res.Success && res.Error == VtsBridgeError.ForbiddenExternalConfigMutation,
                $"外部配置修改消息 {forbiddenType} 必须拒绝，实际 {res.Error}");
        }

        // 4) Disabled by default
        var disabledBridge = new VTubeStudioApiBridge();
        var disabledRes = disabledBridge.SendAndReceiveAsync(authTokenReq).GetAwaiter().GetResult();
        Assert(!disabledRes.Success && disabledRes.Error == VtsBridgeError.DisabledByDefault, "默认关闭时禁止联网");

        // 5) Live loopback WebSocket protocol round-trip on dynamic ephemeral 127.0.0.1 port
        using var wsMock = new LoopbackWebSocketMockServer(inbound =>
        {
            var parsed = VTubeStudioApiBridge.ParseMessage(inbound);
            if (!parsed.Success || parsed.Envelope is null)
                return """{"apiName":"VTubeStudioPublicAPI","apiVersion":"1.0","requestID":"err","messageType":"APIError","data":{"errorID":1,"message":"bad"}}""";

            return parsed.Envelope.MessageType switch
            {
                "AuthenticationTokenRequest" =>
                    $$$"""{"apiName":"VTubeStudioPublicAPI","apiVersion":"1.0","requestID":"{{{parsed.Envelope.RequestId}}}","messageType":"AuthenticationTokenResponse","data":{"authenticationToken":"vts-loopback-demo-tok"}}""",
                "ParameterValueRequest" =>
                    $$$"""{"apiName":"VTubeStudioPublicAPI","apiVersion":"1.0","requestID":"{{{parsed.Envelope.RequestId}}}","messageType":"ParameterValueResponse","data":{"name":"FaceAngleX","value":18.25,"min":-30.0,"max":30.0,"defaultValue":0.0}}""",
                _ =>
                    $$$"""{"apiName":"VTubeStudioPublicAPI","apiVersion":"1.0","requestID":"{{{parsed.Envelope.RequestId}}}","messageType":"InjectParameterDataResponse","data":{}}"""
            };
        });

        var liveBridge = new VTubeStudioApiBridge(new VTubeStudioBridgeOptions(
            Enabled: true,
            EndpointUrl: $"ws://127.0.0.1:{wsMock.Port}",
            RequireDefaultPort8001: false,
            TimeoutMs: 3000));

        var tokResp = liveBridge.SendAndReceiveAsync(authTokenReq).GetAwaiter().GetResult();
        Assert(tokResp.Success && tokResp.Envelope?.AuthenticationToken == "vts-loopback-demo-tok",
            $"回环 WS 认证令牌往返失败：{tokResp.Message}");

        var paramResp = liveBridge.SendAndReceiveAsync(paramReadReq).GetAwaiter().GetResult();
        Assert(paramResp.Success
            && paramResp.Envelope?.SingleParameter is { Name: "FaceAngleX" } sp
            && Math.Abs(sp.Value - 18.25) < 1e-6,
            $"回环 WS 参数值读取往返失败：{paramResp.Message}");

        var injResp = liveBridge.SendAndReceiveAsync(injectReq).GetAwaiter().GetResult();
        Assert(injResp.Success && injResp.Envelope?.MessageType == "InjectParameterDataResponse",
            $"回环 WS 参数值注入往返失败：{injResp.Message}");
    }

    private static void TestT23WasmPluginSandboxPolicyAndFuelMeter()
    {
        var validWasm = BuildSyntheticWasmModule(
            imports: [("ftc_stage_ro", "get_time_us"), ("ftc_math", "sin_f32")],
            memoryMinPages: 2,
            memoryMaxPages: 4);

        var cleanManifest = new WasmPluginManifest(
            PluginId: "beat-bob-plugin",
            DisplayName: "Beat Bob Reaction",
            RequestedFuel: 250_000L,
            DeclaredImports: ["ftc_stage_ro.get_time_us", "ftc_math.sin_f32"]);

        // 1) Disabled by default
        var disabledPolicy = new WasmPluginSandboxPolicy();
        var rDisabled = disabledPolicy.ValidateModule(validWasm, cleanManifest);
        Assert(!rDisabled.IsAllowed && rDisabled.Error == WasmSandboxError.SandboxDisabledByDefault, "WASM 沙箱默认必须关闭");

        var policy = new WasmPluginSandboxPolicy(new WasmSandboxPolicyOptions(
            Enabled: true,
            MaxModuleBytes: 64 * 1024,
            MaxFuelBudget: 500_000L,
            MaxMemoryPages: 16));

        // 2) Valid WASM module passes binary magic, size, Fuel, memory & whitelist checks
        var rOk = policy.ValidateModule(validWasm, cleanManifest);
        Assert(rOk.IsAllowed && rOk.Error == WasmSandboxError.None && rOk.ParsedBinaryImports.Count == 2 && rOk.DeclaredMemoryPages == 4,
            $"合法 WASM 插件应通过校验：{rOk.Message}");

        // Fuel meter traps deterministically on exhaustion
        var meter = policy.CreateFuelMeter(rOk.ApprovedFuelBudget);
        Assert(meter.TryConsume(200_000L) && meter.Remaining == 50_000L && !meter.IsExhausted, "合法 Fuel 扣减应成功");
        Assert(!meter.TryConsume(50_001L) && meter.IsExhausted, "超额 Fuel 扣减必须触发耗尽中断");
        Assert(!meter.TryConsume(1L), "耗尽后禁止继续消耗");

        // 3) Invalid WASM magic (\0asm) rejected
        byte[] fakeExe = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04];
        var rBadMagic = policy.ValidateModule(fakeExe, cleanManifest);
        Assert(!rBadMagic.IsAllowed && rBadMagic.Error == WasmSandboxError.InvalidWasmMagicOrVersion,
            $"非 \\0asm 魔数必须拒绝，实际 {rBadMagic.Error}");

        // 4) Module size limit exceeded
        var oversized = new byte[64 * 1024 + 16];
        Array.Copy(validWasm, oversized, validWasm.Length);
        var rOversize = policy.ValidateModule(oversized, cleanManifest);
        Assert(!rOversize.IsAllowed && rOversize.Error == WasmSandboxError.ModuleTooLarge,
            $"超大模块必须拒绝，实际 {rOversize.Error}");

        // 5) Fuel budget exceeded
        var rFuel = policy.ValidateModule(validWasm, cleanManifest with { RequestedFuel = 500_001L });
        Assert(!rFuel.IsAllowed && rFuel.Error == WasmSandboxError.FuelBudgetInvalidOrExceeded,
            $"Fuel 预算超限必须拒绝，实际 {rFuel.Error}");

        // 6) Memory pages limit exceeded
        var bigMemWasm = BuildSyntheticWasmModule([("ftc_math", "sin_f32")], memoryMinPages: 4, memoryMaxPages: 32);
        var rMem = policy.ValidateModule(bigMemWasm, cleanManifest with { DeclaredImports = ["ftc_math.sin_f32"] });
        Assert(!rMem.IsAllowed && rMem.Error == WasmSandboxError.MemoryLimitExceeded,
            $"线性内存页超限必须拒绝，实际 {rMem.Error}");

        // 7) vault/ path & credential references blocked in BOTH manifest and binary Data section
        var rVaultManifest = policy.ValidateModule(validWasm, cleanManifest with { RequestedPaths = ["vault/accounts.json"] });
        Assert(!rVaultManifest.IsAllowed && rVaultManifest.Error == WasmSandboxError.ForbiddenVaultOrCredentialAccess,
            $"清单请求 vault/ 路径必须拦截，实际 {rVaultManifest.Error}");

        var rVaultCap = policy.ValidateModule(validWasm, cleanManifest with { RequestsVaultOrAccountAccess = true });
        Assert(!rVaultCap.IsAllowed && rVaultCap.Error == WasmSandboxError.ForbiddenVaultOrCredentialAccess,
            $"请求 vault/账号权限必须拦截，实际 {rVaultCap.Error}");

        var vaultDataWasm = BuildSyntheticWasmModule(
            imports: [("ftc_math", "sin_f32")],
            memoryMinPages: 1,
            memoryMaxPages: 2,
            customSectionPayload: Encoding.UTF8.GetBytes("read vault/codex-auth.json now"));
        var rVaultBinary = policy.ValidateModule(vaultDataWasm, cleanManifest with { DeclaredImports = ["ftc_math.sin_f32"] });
        Assert(!rVaultBinary.IsAllowed && rVaultBinary.Error == WasmSandboxError.ForbiddenVaultOrCredentialAccess,
            $"WASM 二进制段内嵌 vault/ 路径字面量必须拦截，实际 {rVaultBinary.Error}");

        // 8) Dangerous imports parsed straight out of WASM binary Import section MUST be blocked
        var fsWriteWasm = BuildSyntheticWasmModule([("wasi_snapshot_preview1", "fd_write")], 1, 2);
        var rFs = policy.ValidateModule(fsWriteWasm, cleanManifest with { DeclaredImports = null });
        Assert(!rFs.IsAllowed && rFs.Error == WasmSandboxError.ForbiddenFilesystemWriteImport,
            $"文件系统写入/WASI 导入必须拦截，实际 {rFs.Error}");

        var procWasm = BuildSyntheticWasmModule([("host", "process_spawn")], 1, 2);
        var rProc = policy.ValidateModule(procWasm, cleanManifest with { DeclaredImports = null });
        Assert(!rProc.IsAllowed && rProc.Error == WasmSandboxError.ForbiddenProcessImport,
            $"进程启动导入必须拦截，实际 {rProc.Error}");

        var netWasm = BuildSyntheticWasmModule([("net", "http_fetch")], 1, 2);
        var rNet = policy.ValidateModule(netWasm, cleanManifest with { DeclaredImports = null });
        Assert(!rNet.IsAllowed && rNet.Error == WasmSandboxError.ForbiddenNetworkImport,
            $"外部网络导入必须拦截，实际 {rNet.Error}");

        var vaultImportWasm = BuildSyntheticWasmModule([("ftc_internal", "read_vault_token")], 1, 2);
        var rVaultImp = policy.ValidateModule(vaultImportWasm, cleanManifest with { DeclaredImports = null });
        Assert(!rVaultImp.IsAllowed && rVaultImp.Error == WasmSandboxError.ForbiddenVaultOrCredentialAccess,
            $"vault/凭据导入必须拦截，实际 {rVaultImp.Error}");

        var unlistedWasm = BuildSyntheticWasmModule([("thirdparty", "mystery_callback")], 1, 2);
        var rUnlisted = policy.ValidateModule(unlistedWasm, cleanManifest with { DeclaredImports = null });
        Assert(!rUnlisted.IsAllowed && rUnlisted.Error == WasmSandboxError.UnlistedImportFunction,
            $"未在白名单中的导入函数必须拦截，实际 {rUnlisted.Error}");
    }

    // =========================================================================
    // Test Helpers (Synthetic WASM Builder, Fake Probe, Loopback Mock Servers)
    // =========================================================================

    private static byte[] BuildSyntheticWasmModule(
        IReadOnlyList<(string Module, string Field)> imports,
        uint memoryMinPages,
        uint? memoryMaxPages,
        byte[]? customSectionPayload = null)
    {
        using var ms = new MemoryStream();
        // \0asm + version 1
        ms.Write([0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00]);

        // Section 2: Import section
        if (imports.Count > 0)
        {
            using var sec = new MemoryStream();
            WriteVarUInt32(sec, (uint)imports.Count);
            foreach (var (mod, field) in imports)
            {
                WriteUtf8Name(sec, mod);
                WriteUtf8Name(sec, field);
                sec.WriteByte(0x00); // func import
                WriteVarUInt32(sec, 0); // typeidx 0
            }
            WriteSection(ms, 2, sec.ToArray());
        }

        // Section 5: Memory section
        {
            using var sec = new MemoryStream();
            WriteVarUInt32(sec, 1); // 1 memory
            if (memoryMaxPages.HasValue)
            {
                sec.WriteByte(0x01); // has max
                WriteVarUInt32(sec, memoryMinPages);
                WriteVarUInt32(sec, memoryMaxPages.Value);
            }
            else
            {
                sec.WriteByte(0x00);
                WriteVarUInt32(sec, memoryMinPages);
            }
            WriteSection(ms, 5, sec.ToArray());
        }

        // Optional Section 0: Custom section
        if (customSectionPayload is { Length: > 0 })
        {
            using var sec = new MemoryStream();
            WriteUtf8Name(sec, "meta");
            sec.Write(customSectionPayload);
            WriteSection(ms, 0, sec.ToArray());
        }

        return ms.ToArray();
    }

    private static void WriteSection(Stream target, byte sectionId, byte[] payload)
    {
        target.WriteByte(sectionId);
        WriteVarUInt32(target, (uint)payload.Length);
        target.Write(payload);
    }

    private static void WriteUtf8Name(Stream target, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        WriteVarUInt32(target, (uint)bytes.Length);
        target.Write(bytes);
    }

    private static void WriteVarUInt32(Stream target, uint value)
    {
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            target.WriteByte(b);
        } while (value != 0);
    }

    private sealed class FakeDesktopLayerProbe : IDesktopLayerProbe
    {
        public IntPtr FakeWorkerWHwnd { get; set; } = new(0x55AA);
        public bool FindSucceeds { get; set; } = true;
        public bool AttachSucceeds { get; set; } = true;
        public int HideCalls { get; private set; }

        public bool TryFindWorkerW(out IntPtr workerWHwnd, out string detail)
        {
            if (FindSucceeds)
            {
                workerWHwnd = FakeWorkerWHwnd;
                detail = "ok";
                return true;
            }
            workerWHwnd = IntPtr.Zero;
            detail = "simulated-workerw-missing";
            return false;
        }

        public bool TryAttachToWorkerW(IntPtr stageHwnd, IntPtr workerWHwnd, out string detail)
        {
            detail = AttachSucceeds ? "ok" : "simulated-attach-failed";
            return AttachSucceeds;
        }

        public bool TryDetachAndSetTopMost(IntPtr stageHwnd, out string detail)
        {
            detail = "ok";
            return true;
        }

        public bool TryHideStage(IntPtr stageHwnd, out string detail)
        {
            HideCalls++;
            detail = "ok";
            return true;
        }
    }

    /// <summary>
    /// Minimal dynamic-port 127.0.0.1 HTTP/1.1 mock server for llama.cpp tests (zero URLACL / admin requirement).
    /// </summary>
    private sealed class LoopbackHttpMockServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, (int StatusCode, string StatusText, string Body, int DelayMs, string? Location)> _handler;
        private readonly Task _loopTask;

        public int Port { get; }

        public LoopbackHttpMockServer(Func<string, (int StatusCode, string StatusText, string Body, int DelayMs, string? Location)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loopTask = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch { break; }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var headerBytes = new MemoryStream();
                    var one = new byte[1];
                    int contentLength = 0;

                    while (true)
                    {
                        int n = await stream.ReadAsync(one, _cts.Token).ConfigureAwait(false);
                        if (n <= 0) return;
                        headerBytes.WriteByte(one[0]);
                        var buf = headerBytes.GetBuffer();
                        int len = (int)headerBytes.Length;
                        if (len >= 4 && buf[len - 4] == '\r' && buf[len - 3] == '\n' && buf[len - 2] == '\r' && buf[len - 1] == '\n')
                            break;
                    }

                    var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                    foreach (var line in headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(line["Content-Length:".Length..].Trim(), out var cl))
                        {
                            contentLength = cl;
                        }
                    }

                    string body = string.Empty;
                    if (contentLength > 0)
                    {
                        var bodyBuf = new byte[contentLength];
                        int read = 0;
                        while (read < contentLength)
                        {
                            int n = await stream.ReadAsync(bodyBuf.AsMemory(read, contentLength - read), _cts.Token).ConfigureAwait(false);
                            if (n <= 0) break;
                            read += n;
                        }
                        body = Encoding.UTF8.GetString(bodyBuf, 0, read);
                    }

                    var (statusCode, statusText, respBody, delayMs, location) = _handler(body);
                    if (delayMs > 0)
                        await Task.Delay(delayMs, _cts.Token).ConfigureAwait(false);

                    var respBodyBytes = Encoding.UTF8.GetBytes(respBody);
                    var sb = new StringBuilder();
                    sb.Append($"HTTP/1.1 {statusCode} {statusText}\r\n");
                    sb.Append("Content-Type: application/json; charset=utf-8\r\n");
                    if (!string.IsNullOrEmpty(location))
                        sb.Append($"Location: {location}\r\n");
                    sb.Append($"Content-Length: {respBodyBytes.Length}\r\n");
                    sb.Append("Connection: close\r\n\r\n");

                    var head = Encoding.ASCII.GetBytes(sb.ToString());
                    await stream.WriteAsync(head, _cts.Token).ConfigureAwait(false);
                    if (respBodyBytes.Length > 0)
                        await stream.WriteAsync(respBodyBytes, _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _loopTask.Wait(500); } catch { }
            _cts.Dispose();
        }
    }

    /// <summary>
    /// Minimal RFC 6455 loopback WebSocket mock server on a dynamic ephemeral 127.0.0.1 port
    /// for offline <see cref="VTubeStudioApiBridge"/> protocol round-trip verification.
    /// </summary>
    private sealed class LoopbackWebSocketMockServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, string> _handler;
        private readonly Task _loopTask;

        public int Port { get; }

        public LoopbackWebSocketMockServer(Func<string, string> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loopTask = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch { break; }

                _ = Task.Run(() => HandleWsClientAsync(client));
            }
        }

        private async Task HandleWsClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var headerMs = new MemoryStream();
                    var one = new byte[1];
                    while (true)
                    {
                        int n = await stream.ReadAsync(one, _cts.Token).ConfigureAwait(false);
                        if (n <= 0) return;
                        headerMs.WriteByte(one[0]);
                        var buf = headerMs.GetBuffer();
                        int len = (int)headerMs.Length;
                        if (len >= 4 && buf[len - 4] == '\r' && buf[len - 3] == '\n' && buf[len - 2] == '\r' && buf[len - 1] == '\n')
                            break;
                    }

                    string? wsKey = null;
                    foreach (var line in Encoding.ASCII.GetString(headerMs.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                            wsKey = line["Sec-WebSocket-Key:".Length..].Trim();
                    }
                    if (string.IsNullOrEmpty(wsKey)) return;

                    var acceptHash = SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                    var acceptKey = Convert.ToBase64String(acceptHash);
                    var handshake = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n");
                    await stream.WriteAsync(handshake, _cts.Token).ConfigureAwait(false);

                    // Read single masked client text frame
                    var head2 = new byte[2];
                    await ReadExactAsync(stream, head2, _cts.Token).ConfigureAwait(false);
                    bool masked = (head2[1] & 0x80) != 0;
                    long payloadLen = head2[1] & 0x7F;
                    if (payloadLen == 126)
                    {
                        var ext = new byte[2];
                        await ReadExactAsync(stream, ext, _cts.Token).ConfigureAwait(false);
                        payloadLen = (ext[0] << 8) | ext[1];
                    }
                    else if (payloadLen == 127)
                    {
                        var ext = new byte[8];
                        await ReadExactAsync(stream, ext, _cts.Token).ConfigureAwait(false);
                        payloadLen = 0;
                        for (int i = 0; i < 8; i++) payloadLen = (payloadLen << 8) | ext[i];
                    }

                    byte[] mask = new byte[4];
                    if (masked)
                        await ReadExactAsync(stream, mask, _cts.Token).ConfigureAwait(false);

                    var payload = new byte[payloadLen];
                    await ReadExactAsync(stream, payload, _cts.Token).ConfigureAwait(false);
                    if (masked)
                    {
                        for (int i = 0; i < payload.Length; i++)
                            payload[i] ^= mask[i % 4];
                    }

                    var inboundText = Encoding.UTF8.GetString(payload);
                    var replyText = _handler(inboundText);
                    var replyBytes = Encoding.UTF8.GetBytes(replyText);

                    // Send unmasked server text frame
                    using var frame = new MemoryStream();
                    frame.WriteByte(0x81); // FIN + Text
                    if (replyBytes.Length < 126)
                    {
                        frame.WriteByte((byte)replyBytes.Length);
                    }
                    else
                    {
                        frame.WriteByte(126);
                        frame.WriteByte((byte)((replyBytes.Length >> 8) & 0xFF));
                        frame.WriteByte((byte)(replyBytes.Length & 0xFF));
                    }
                    frame.Write(replyBytes);
                    await stream.WriteAsync(frame.ToArray(), _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
                catch { }
            }
        }

        private static async Task ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
        {
            int read = 0;
            while (read < buf.Length)
            {
                int n = await s.ReadAsync(buf.AsMemory(read, buf.Length - read), ct).ConfigureAwait(false);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _loopTask.Wait(500); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; }

        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ftc-p6-ext-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"断言失败：{message}");
    }

    private static void AssertEq<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"断言相等失败：期望 {expected}，实际 {actual}");
    }
}
