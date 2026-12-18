using System.Diagnostics;
using System.Text;
using FtcSwitcher.Agents;

namespace FtcSwitcher.Tests;

internal static class AgentAcpAdapterTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 18, 13, 30, 0, DateTimeKind.Utc);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static int RunCli()
    {
        var cases = new (string Name, Action Test)[]
        {
            ("ACP JSON-RPC：全事件类型（审批/更新/工具调用/提示终态/取消/未知）与协议校验", TestAcpAllEventTypesAndJsonRpcValidation),
            ("ACP JSON-RPC：通知去重（规范化哈希/请求 ID）、单调序号与过期序号拦截", TestAcpDeduplicationAndMonotonicSequence),
            ("ACP 严格只读：绝不代发 allow/approve 响应与外部进程降权启动计划校验", TestAcpStrictReadOnlyNeverAutoApprovesAndLaunchPlan),
            ("ACP NDJSON 流式读取：正常完成、异常 EOF、超时与 I/O 故障（断连不误报成功）", TestAcpNdjsonStreamDisconnectTimeoutAndNoFalseSuccess),
            ("三类 Agent 归一化：Codex / Claude / Antigravity 原生 Hook、CLI 与 OTLP/traceparent", TestHookNormalizersCodexClaudeAntigravityAndOtlp),
            ("并发任务隔离：并行任务 B 完成与单工具结束绝不覆盖任务 A 的 AwaitingApproval", TestConcurrentSessionsNeverOverwriteAwaitingApproval),
            ("隐私与脱敏：工作区仅留末级目录、密钥/路径/命令行/日志脱敏与只读 Opt-In 配置片段", TestPrivacyRedactionPathsSecretsAndOptInSnippets),
            ("原会话定位器：PID → 进程+工作区 → 工具名匹配、歧义/缺失回退与安全提示", TestAgentSessionLocatorMatchingAndFallbacks),
            ("静态安全扫描：src/FtcSwitcher/Agents 无直接进程启动、无提权、无写配置与无硬编码路径", TestStaticSecurityScanNoProcessStartNoConfigWrite)
        };

        int passed = 0;
        int failed = 0;
        foreach (var (name, test) in cases)
        {
            try
            {
                test();
                passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        Console.WriteLine($"AGENT_ACP_SUMMARY: passed={passed}, failed={failed}");
        if (failed == 0)
        {
            Console.WriteLine("AGENT_ACP_TESTS_PASS");
            return 0;
        }
        return 1;
    }

    private static void TestAcpAllEventTypesAndJsonRpcValidation()
    {
        var now = BaseUtc;
        var agg = new CompanionEventAggregator();
        using var adapter = new AcpProtocolAdapter(
            agg,
            new AcpAdapterOptions(DefaultTool: "codex", DefaultWorkspaceAlias: "demo-repo", MaxLineBytes: 4096),
            () => now);

        // 1. session/request_permission -> AwaitingApproval
        var permLine = """
        {"jsonrpc":"2.0","id":"perm-1","method":"session/request_permission","params":{"sessionId":"s-1","turnId":"t-1","traceparent":"00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01","toolCall":{"toolCallId":"tc-1","title":"Run shell","kind":"execute","name":"bash","rawInput":{"command":"echo secret"}},"options":[{"optionId":"allow-once","kind":"allow_once"}]}}
        """;
        var rPerm = adapter.ProcessLine(permLine);
        Assert(rPerm.Outcome == AcpIngestOutcome.Ingested && rPerm.Event.HasValue, $"审批请求应入队：{rPerm}");
        var evPerm = rPerm.Event!.Value;
        Assert(rPerm.IsPermissionRequest && rPerm.RequiresManualApproval && rPerm.RequestId == "perm-1", "应标记需要人工审批");
        Assert(evPerm.Status == CompanionTaskStatus.AwaitingApproval, $"审批请求应为 AwaitingApproval，实际 {evPerm.Status}");
        Assert(evPerm.Confidence == CompanionEventConfidence.Explicit, "审批请求置信度应为 Explicit");
        Assert(evPerm.SourceProtocol == AcpProtocolAdapter.ProtocolName, $"协议应为 {AcpProtocolAdapter.ProtocolName}");
        Assert(evPerm.Tool == "codex" && evPerm.ToolName == "bash", $"工具名应提取为 bash，实际 {evPerm.Tool}/{evPerm.ToolName}");
        Assert(evPerm.TraceId == "4bf92f3577b34da6a3ce929d0e0e4736" && evPerm.SpanId == "00f067aa0ba902b7", "应解析 traceparent");
        Assert(evPerm.ExpiresAtUtc.HasValue && evPerm.ExpiresAtUtc > now, "应设置 ExpiresAtUtc");
        Assert(evPerm.Summary is not null && !evPerm.Summary.Contains("echo secret", StringComparison.Ordinal), $"摘要不得包含 rawInput：{evPerm.Summary}");

        // 2. session/update agent_message_chunk -> Running
        var chunkLine = """
        {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s-1","turnId":"t-1","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"working"}}}}
        """;
        var rChunk = adapter.ProcessLine(chunkLine);
        Assert(rChunk.Event is { Status: CompanionTaskStatus.Running, Seq: 2 }, $"chunk 应为 Running seq=2：{rChunk}");

        // 3. session/update tool_call (in_progress) & tool_call_update (completed) -> BOTH Running (NEVER Succeeded!)
        var tcStart = """
        {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s-1","turnId":"t-1","update":{"sessionUpdate":"tool_call","toolCallId":"tc-2","name":"read_file","status":"in_progress"}}}
        """;
        var tcDone = """
        {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s-1","turnId":"t-1","update":{"sessionUpdate":"tool_call_update","toolCallId":"tc-2","name":"read_file","status":"completed"}}}
        """;
        Assert(adapter.ProcessLine(tcStart).Event is { Status: CompanionTaskStatus.Running, ToolName: "read_file" }, "tool_call 开始应为 Running");
        Assert(adapter.ProcessLine(tcDone).Event is { Status: CompanionTaskStatus.Running, ToolName: "read_file" }, "单个 tool_call_update 完成绝不得映射为 Succeeded");

        // 4. Standalone tool_call & tool_call_update (failed / cancelled)
        var standaloneTc = """
        {"jsonrpc":"2.0","method":"tool_call","params":{"sessionId":"s-1","turnId":"t-1","toolCallId":"tc-3","name":"edit_file","status":"pending"}}
        """;
        var standaloneFail = """
        {"jsonrpc":"2.0","method":"tool_call_update","params":{"sessionId":"s-1","turnId":"t-1","toolCallId":"tc-3","name":"edit_file","status":"failed"}}
        """;
        var standaloneCancel = """
        {"jsonrpc":"2.0","method":"tool_call_update","params":{"sessionId":"s-1","turnId":"t-1","toolCallId":"tc-4","name":"bash","status":"cancelled"}}
        """;
        Assert(adapter.ProcessLine(standaloneTc).Event is { Status: CompanionTaskStatus.Running }, "独立 tool_call 应为 Running");
        Assert(adapter.ProcessLine(standaloneFail).Event is { Status: CompanionTaskStatus.Failed }, "tool_call_update failed 应为 Failed");
        Assert(adapter.ProcessLine(standaloneCancel).Event is { Status: CompanionTaskStatus.Unknown }, "tool_call_update cancelled 应为 Unknown");

        // 5. session/prompt request + JSON-RPC responses (end_turn / cancelled / max_tokens / refusal / empty / error)
        var promptReq = """
        {"jsonrpc":"2.0","id":101,"method":"session/prompt","params":{"sessionId":"s-2","turnId":"t-p1","cwd":"C:\\Users\\alice\\work\\alpha-app","prompt":[{"type":"text","text":"hi"}]}}
        """;
        var rPromptReq = adapter.ProcessLine(promptReq);
        Assert(rPromptReq.Event is { Status: CompanionTaskStatus.Running, SessionId: "s-2", TurnId: "t-p1", WorkspaceAlias: "alpha-app" }, $"prompt 请求应为 Running：{rPromptReq}");

        var promptOk = """{"jsonrpc":"2.0","id":101,"result":{"stopReason":"end_turn"}}""";
        var rPromptOk = adapter.ProcessLine(promptOk);
        Assert(rPromptOk.Event is { Status: CompanionTaskStatus.Succeeded, Confidence: CompanionEventConfidence.Explicit, SessionId: "s-2", TurnId: "t-p1", WorkspaceAlias: "alpha-app" },
            $"prompt end_turn 应关联 s-2 并映射为 Succeeded：{rPromptOk}");

        adapter.TrackPromptRequest("102", "s-2", "t-p2", "alpha-app");
        var promptCancel = """{"jsonrpc":"2.0","id":"102","result":{"stopReason":"cancelled"}}""";
        Assert(adapter.ProcessLine(promptCancel).Event is { Status: CompanionTaskStatus.Unknown } evC
            && evC.Summary!.Contains(AcpProtocolAdapter.UnconfirmedStatusText, StringComparison.Ordinal),
            "prompt cancelled 应为 Unknown（状态待确认）");

        adapter.TrackPromptRequest("103", "s-2", "t-p3", "alpha-app");
        var promptMax = """{"jsonrpc":"2.0","id":"103","result":{"stopReason":"max_tokens"}}""";
        Assert(adapter.ProcessLine(promptMax).Event is { Status: CompanionTaskStatus.Unknown }, "max_tokens 不得误报 Succeeded");

        adapter.TrackPromptRequest("104", "s-2", "t-p4", "alpha-app");
        var promptRefusal = """{"jsonrpc":"2.0","id":"104","result":{"stopReason":"refusal"}}""";
        Assert(adapter.ProcessLine(promptRefusal).Event is { Status: CompanionTaskStatus.Unknown }, "refusal 不得误报 Succeeded");

        adapter.TrackPromptRequest("105", "s-2", "t-p5", "alpha-app");
        var promptEmpty = """{"jsonrpc":"2.0","id":"105","result":{}}""";
        Assert(adapter.ProcessLine(promptEmpty).Event is { Status: CompanionTaskStatus.Unknown }, "空 result 不得误报 Succeeded");

        adapter.TrackPromptRequest("106", "s-2", "t-p6", "alpha-app");
        var promptErr = """{"jsonrpc":"2.0","id":"106","error":{"code":-32001,"message":"internal failure"}}""";
        Assert(adapter.ProcessLine(promptErr).Event is { Status: CompanionTaskStatus.Failed }, "JSON-RPC error 应为 Failed");

        adapter.TrackPromptRequest("107", "s-2", "t-p7", "alpha-app");
        var promptErrCancel = """{"jsonrpc":"2.0","id":"107","error":{"code":-32800,"message":"Request cancelled"}}""";
        Assert(adapter.ProcessLine(promptErrCancel).Event is { Status: CompanionTaskStatus.Unknown }, "JSON-RPC -32800 取消应为 Unknown");

        // 6. session/prompt notification forms & session/cancel & unknown method
        var promptNotifDone = """{"jsonrpc":"2.0","method":"session/prompt","params":{"sessionId":"s-3","turnId":"t-1","status":"completed"}}""";
        Assert(adapter.ProcessLine(promptNotifDone).Event is { Status: CompanionTaskStatus.Succeeded }, "prompt 通知 completed 应为 Succeeded");

        var cancelNotif = """{"jsonrpc":"2.0","method":"session/cancel","params":{"sessionId":"s-3","turnId":"t-2"}}""";
        Assert(adapter.ProcessLine(cancelNotif).Event is { Status: CompanionTaskStatus.Unknown }, "session/cancel 应为 Unknown");

        var unknownMethod = """{"jsonrpc":"2.0","method":"vendor/mystery_event","params":{"sessionId":"s-3","turnId":"t-2"}}""";
        Assert(adapter.ProcessLine(unknownMethod).Event is { Status: CompanionTaskStatus.Unknown }, "未知 method 应为 Unknown");

        var unknownUpdate = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s-3","turnId":"t-2","update":{"sessionUpdate":"future_unknown"}}}""";
        Assert(adapter.ProcessLine(unknownUpdate).Event is { Status: CompanionTaskStatus.Unknown }, "未知 sessionUpdate 应为 Unknown");

        // 7. Invalid JSON / wrong protocol / empty / line too long
        Assert(adapter.ProcessLine("   ").Outcome == AcpIngestOutcome.Ignored, "空行应忽略");
        Assert(adapter.ProcessLine("{bad json").Outcome == AcpIngestOutcome.MalformedJson, "损坏 JSON 应返回 MalformedJson");
        Assert(adapter.ProcessLine("[]").Outcome == AcpIngestOutcome.InvalidProtocol, "数组根节点应拒绝");
        Assert(adapter.ProcessLine("""{"jsonrpc":"1.0","method":"session/cancel"}""").Outcome == AcpIngestOutcome.InvalidProtocol, "非 2.0 版本应拒绝");
        Assert(adapter.ProcessLine("""{"method":"session/cancel"}""").Outcome == AcpIngestOutcome.InvalidProtocol, "缺少 jsonrpc 应拒绝");
        Assert(adapter.ProcessLine("""{"jsonrpc":"2.0","id":1}""").Outcome == AcpIngestOutcome.InvalidProtocol, "无 method/result/error 应拒绝");
        var huge = "{\"jsonrpc\":\"2.0\",\"method\":\"session/cancel\",\"pad\":\"" + new string('x', 5000) + "\"}";
        Assert(adapter.ProcessLine(huge).Outcome == AcpIngestOutcome.LineTooLong, "超长行应返回 LineTooLong");
    }

    private static void TestAcpDeduplicationAndMonotonicSequence()
    {
        var now = BaseUtc;
        var agg = new CompanionEventAggregator();
        using var adapter = new AcpProtocolAdapter(agg, new AcpAdapterOptions(DefaultTool: "claude"), () => now);

        // Identical notification with different key order / whitespace -> deduplicated
        var n1 = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","turnId":"t1","update":{"sessionUpdate":"plan","step":1}}}""";
        var n1Dup = """{ "params": { "update": { "step": 1, "sessionUpdate": "plan" }, "turnId": "t1", "sessionId": "s1" }, "method": "session/update", "jsonrpc": "2.0" }""";
        Assert(adapter.ProcessLine(n1).Event is { Seq: 1 }, "首条通知 seq 应为 1");
        Assert(adapter.ProcessLine(n1Dup).Outcome == AcpIngestOutcome.Duplicate, "等价重复通知应去重");

        // Duplicate permission request with same id -> deduplicated
        var p1 = """{"jsonrpc":"2.0","id":"req-9","method":"session/request_permission","params":{"sessionId":"s1","turnId":"t1","toolCall":{"name":"bash"}}}""";
        var p1Dup = """{"jsonrpc":"2.0","id":"req-9","method":"session/request_permission","params":{"sessionId":"s1","turnId":"t1","toolCall":{"name":"bash","extra":true}}}""";
        Assert(adapter.ProcessLine(p1).Event is { Seq: 2 }, "第 2 条事件 seq 应单调递增为 2");
        Assert(adapter.ProcessLine(p1Dup).Outcome == AcpIngestOutcome.Duplicate, "同 id 重复审批请求应去重");

        // Explicit sequence: stale & duplicate rejected, higher accepted
        var s5 = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","turnId":"t1","seq":5,"update":{"sessionUpdate":"plan","step":5}}}""";
        var s5Dup = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","turnId":"t1","seq":5,"update":{"sessionUpdate":"plan","step":6}}}""";
        var s3 = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","turnId":"t1","seq":3,"update":{"sessionUpdate":"plan","step":3}}}""";
        var sImplicitNext = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","turnId":"t1","update":{"sessionUpdate":"plan","step":7}}}""";
        Assert(adapter.ProcessLine(s5).Event is { Seq: 5 }, "显式 seq=5 应接受");
        Assert(adapter.ProcessLine(s5Dup).Outcome == AcpIngestOutcome.StaleSequence, "重复显式 seq=5 应拒收");
        Assert(adapter.ProcessLine(s3).Outcome == AcpIngestOutcome.StaleSequence, "倒退显式 seq=3 应拒收");
        Assert(adapter.ProcessLine(sImplicitNext).Event is { Seq: 6 }, "后续隐式 seq 应递增至 6");

        // Independent turn starts at 1
        var otherTurn = """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","turnId":"t2","update":{"sessionUpdate":"plan","step":1}}}""";
        Assert(adapter.ProcessLine(otherTurn).Event is { Seq: 1 }, "新 turnId 应独立从 1 开始计数");

        // Replaying completion response only emits completion once
        adapter.TrackPromptRequest("fin-1", "s1", "t2");
        var fin = """{"jsonrpc":"2.0","id":"fin-1","result":{"stopReason":"end_turn"}}""";
        Assert(adapter.ProcessLine(fin).Event is { Status: CompanionTaskStatus.Succeeded }, "首次 end_turn 应成功");
        Assert(adapter.ProcessLine(fin).Outcome == AcpIngestOutcome.Duplicate, "重复 end_turn 应去重");
        var snap1 = agg.Snapshot(now.AddSeconds(1));
        var snap2 = agg.Snapshot(now.AddSeconds(2));
        Assert(snap1.HasExplicitNewCompletion && !snap2.HasExplicitNewCompletion, "显式完成信号应仅触发一次");
        Assert(adapter.DuplicatesSkippedCount >= 5, $"应累计去重计数，实际 {adapter.DuplicatesSkippedCount}");
    }

    private static void TestAcpStrictReadOnlyNeverAutoApprovesAndLaunchPlan()
    {
        using var adapter = new AcpProtocolAdapter();
        Assert(adapter.IsReadOnly, "ACP 适配器必须为只读");
        Assert(adapter.OutboundResponseCount == 0, "初始出站响应数必须为 0");

        var perm = """{"jsonrpc":"2.0","id":"p-42","method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"name":"bash"}}}""";
        var res = adapter.ProcessLine(perm);
        Assert(res.IsPermissionRequest && res.RequiresManualApproval, "应记录人工审批要求");
        Assert(adapter.PermissionRequestsObservedCount == 1, "应统计观察到的审批请求数");
        Assert(adapter.OutboundResponseCount == 0, "观察审批请求后绝不得产生出站响应");

        Assert(!adapter.TrySendPermissionResponse("p-42", "allow", out var r1) && r1.Contains("只读", StringComparison.Ordinal), "allow 必须被拒绝");
        Assert(!adapter.TrySendPermissionResponse("p-42", "approve", out var r2) && r2.Contains("只读", StringComparison.Ordinal), "approve 必须被拒绝");
        Assert(!adapter.TrySendPermissionResponse("p-42", "allow_always", out _), "allow_always 必须被拒绝");
        Assert(!adapter.TrySendJsonRpcResponse("p-42", """{"outcome":"selected"}""", out _), "任意 JSON-RPC 写响应必须被拒绝");
        Assert(adapter.BlockedApprovalAttemptCount == 4, $"应拦截全部 4 次写响应尝试，实际 {adapter.BlockedApprovalAttemptCount}");
        Assert(adapter.OutboundResponseCount == 0, "拦截后出站响应数仍必须为 0");

        // Launch plan hardening (stdio mode)
        var fakeExe = Path.Combine(Path.GetTempPath(), "nonexistent-acp-proxy-" + Guid.NewGuid().ToString("N") + ".exe");
        var psiStdio = AcpProtocolAdapter.BuildReadOnlyProcessStartInfo(
            new AcpProcessLaunchOptions(fakeExe, Arguments: ["--stdio", "--read-only"], UseNamedPipe: false, RedirectStandardOutput: true));
        Assert(!psiStdio.UseShellExecute && psiStdio.CreateNoWindow && psiStdio.WindowStyle == ProcessWindowStyle.Hidden, "必须禁用 ShellExecute 并隐藏窗口");
        Assert(!psiStdio.RedirectStandardInput, "严格只读模式不得重定向 stdin");
        Assert(psiStdio.RedirectStandardOutput && !psiStdio.RedirectStandardError, "stdio 模式应仅只读 stdout");
        Assert(string.IsNullOrEmpty(psiStdio.Verb), "不得设置提权 Verb");
        Assert(psiStdio.ArgumentList.Count == 2 && psiStdio.ArgumentList[0] == "--stdio", "参数应通过 ArgumentList 传递");

        // Launch plan hardening (pipe mode)
        var psiPipe = AcpProtocolAdapter.BuildReadOnlyProcessStartInfo(
            new AcpProcessLaunchOptions(fakeExe, UseNamedPipe: true, PipeArgumentFlag: "--acp-pipe"),
            pipeName: "FtcSwitcher.AcpReadOnly.Test");
        Assert(!psiPipe.RedirectStandardOutput && !psiPipe.RedirectStandardInput, "管道模式不重定向 stdio");
        Assert(psiPipe.ArgumentList.Count == 2 && psiPipe.ArgumentList[0] == "--acp-pipe" && psiPipe.ArgumentList[1] == "FtcSwitcher.AcpReadOnly.Test",
            "管道模式应追加命名管道参数");

        // Missing executable fails cleanly without throwing
        var startMissing = adapter.TryStartReadOnlyProcess(new AcpProcessLaunchOptions(fakeExe));
        Assert(!startMissing.Started && startMissing.ProcessId is null, "不存在的可执行文件应安全失败");
    }

    private static void TestAcpNdjsonStreamDisconnectTimeoutAndNoFalseSuccess()
    {
        var now = BaseUtc;

        // 1. Unexpected EOF mid-task -> Unknown ("状态待确认"), NEVER Succeeded
        {
            var agg = new CompanionEventAggregator();
            using var adapter = new AcpProtocolAdapter(agg, new AcpAdapterOptions(DefaultTool: "codex"), () => now);
            var ndjson = string.Join('\n',
                """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s-eof","turnId":"t-1","update":{"sessionUpdate":"agent_message_chunk","seq":1}}}""",
                """{"jsonrpc":"2.0","method":"tool_call","params":{"sessionId":"s-eof","turnId":"t-1","toolCallId":"tc-1","name":"bash","status":"in_progress"}}""");
            using var ms = new MemoryStream(Utf8NoBom.GetBytes(ndjson));
            var summary = adapter.ReadNdjsonStreamAsync(ms, reportDisconnectOnEof: true).GetAwaiter().GetResult();
            Assert(summary.EndedWithEof && !summary.TimedOut && !summary.Faulted, $"应正常识别 EOF：{summary}");
            Assert(summary.FinalState == AcpConnectionState.Disconnected && adapter.IsDisconnected, "EOF 后应标记断连");
            Assert(adapter.ConnectionStatusLabel == AcpProtocolAdapter.UnconfirmedStatusText, "断连状态文案应为状态待确认");
            Assert(summary.DisconnectEventsEmitted == 1, $"应为未终结会话生成 1 条断连事件，实际 {summary.DisconnectEventsEmitted}");

            var snap = agg.Snapshot(now.AddSeconds(5));
            Assert(snap.EffectiveStatus == CompanionTaskStatus.Unknown, $"断连不得误报 Succeeded，实际 {snap.EffectiveStatus}");
            Assert(!snap.HasExplicitNewCompletion, "断连绝不得触发完成信号");
            Assert(snap.PrimarySummary is not null && snap.PrimarySummary.Contains(AcpProtocolAdapter.UnconfirmedStatusText, StringComparison.Ordinal),
                $"断连摘要应包含状态待确认：{snap.PrimarySummary}");
        }

        // 2. Clean terminal completion followed by EOF -> Succeeded preserved
        {
            var agg = new CompanionEventAggregator();
            using var adapter = new AcpProtocolAdapter(agg, new AcpAdapterOptions(DefaultTool: "codex"), () => now);
            var ndjson = string.Join('\n',
                """{"jsonrpc":"2.0","id":7,"method":"session/prompt","params":{"sessionId":"s-ok","turnId":"t-1"}}""",
                """{"jsonrpc":"2.0","id":7,"result":{"stopReason":"end_turn"}}""");
            using var ms = new MemoryStream(Utf8NoBom.GetBytes(ndjson));
            var summary = adapter.ReadNdjsonStreamAsync(ms, reportDisconnectOnEof: true).GetAwaiter().GetResult();
            Assert(summary.EndedWithEof && summary.DisconnectEventsEmitted == 0, "已终结会话 EOF 不应误发断连覆盖");
            var snap = agg.Snapshot(now.AddSeconds(1));
            Assert(snap.EffectiveStatus == CompanionTaskStatus.Succeeded && snap.HasExplicitNewCompletion, "明确 end_turn 应保留 Succeeded");
        }

        // 3. Read timeout -> TimedOut + Unknown ("状态待确认")
        {
            var agg = new CompanionEventAggregator();
            using var adapter = new AcpProtocolAdapter(agg, new AcpAdapterOptions(DefaultTool: "claude"), () => now);
            using var blocking = new BlockingStream();
            var summary = adapter.ReadNdjsonStreamAsync(blocking, readTimeout: TimeSpan.FromMilliseconds(80)).GetAwaiter().GetResult();
            Assert(summary.TimedOut && summary.FinalState == AcpConnectionState.TimedOut, $"超时应返回 TimedOut：{summary}");
            Assert(summary.DisconnectEventsEmitted == 1, "超时应发射 1 条待确认事件");
            var snap = agg.Snapshot(now.AddSeconds(1));
            Assert(snap.EffectiveStatus == CompanionTaskStatus.Unknown && !snap.HasExplicitNewCompletion, "超时绝不得误报成功");
            Assert(snap.PrimarySummary!.Contains(AcpProtocolAdapter.UnconfirmedStatusText, StringComparison.Ordinal), "超时摘要应含状态待确认");
        }

        // 4. I/O fault -> Faulted + Unknown ("状态待确认")
        {
            var agg = new CompanionEventAggregator();
            using var adapter = new AcpProtocolAdapter(agg, new AcpAdapterOptions(DefaultTool: "antigravity"), () => now);
            using var faulting = new FaultingStream();
            var summary = adapter.ReadNdjsonStreamAsync(faulting).GetAwaiter().GetResult();
            Assert(summary.Faulted && summary.FinalState == AcpConnectionState.Faulted, $"I/O 故障应返回 Faulted：{summary}");
            var snap = agg.Snapshot(now.AddSeconds(1));
            Assert(snap.EffectiveStatus == CompanionTaskStatus.Unknown && !snap.HasExplicitNewCompletion, "I/O 故障绝不得误报成功");
        }

        // 5. Explicit ReportDisconnect / ReportTimeout
        {
            using var adapter = new AcpProtocolAdapter(utcNow: () => now);
            adapter.MarkConnected();
            Assert(!adapter.IsDisconnected, "MarkConnected 后应为已连接");
            var d = adapter.ReportDisconnect("s-manual", "pipe reset");
            Assert(d.Status == CompanionTaskStatus.Unknown && d.Summary!.Contains(AcpProtocolAdapter.UnconfirmedStatusText, StringComparison.Ordinal), "手动断连应为 Unknown");
            var t = adapter.ReportTimeout("s-manual");
            Assert(t.Status == CompanionTaskStatus.Unknown && t.Seq > d.Seq, "超时序号应严格递增且为 Unknown");
        }
    }

    private static void TestHookNormalizersCodexClaudeAntigravityAndOtlp()
    {
        var now = BaseUtc;

        // --- Codex ---
        var codexItemDone = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """
        {"type":"item.completed","thread_id":"th-1","turn_id":"tu-1","pid":4321,"cwd":"C:\\Users\\alice\\repo\\codex-ws","item":{"type":"command_execution","name":"bash","status":"completed","exit_code":0,"command":"rm -rf /tmp/x"}}
        """, now);
        Assert(codexItemDone.Count == 1 && codexItemDone[0].Event.Tool == "codex", "Codex 归一化 tool 应为 codex");
        Assert(codexItemDone[0].Event.Status == CompanionTaskStatus.Running && codexItemDone[0].IsSingleToolCompletion, "Codex 单 item.completed 绝不得算 Succeeded");
        Assert(codexItemDone[0].SourcePid == 4321 && codexItemDone[0].Event.WorkspaceAlias == "codex-ws", "应提取 PID 与末级工作区");
        Assert(codexItemDone[0].Event.SourceProtocol == "codex/cli-jsonl" && codexItemDone[0].Event.ExpiresAtUtc.HasValue, "应填充协议与过期时间");

        var codexItemFail = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """
        {"type":"item.completed","thread_id":"th-1","item":{"type":"command_execution","status":"failed","exit_code":2}}
        """, now);
        Assert(codexItemFail[0].Event.Status == CompanionTaskStatus.Failed, "Codex item 非零退出码应为 Failed");

        var codexApproval = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """
        {"timestamp":"2026-12-18T13:30:05Z","cwd":"C:\\Users\\alice\\outer-ws","type":"event_msg","payload":{"type":"exec_approval_request","thread_id":"th-1","turn_id":"tu-1","tool_name":"shell"}}
        """, now);
        Assert(codexApproval[0].Event.Status == CompanionTaskStatus.AwaitingApproval && codexApproval[0].Event.WorkspaceAlias == "outer-ws", "Codex 嵌套 payload 审批请求应继承外层 cwd");

        var codexTurnDone = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """
        {"type":"turn-ended","thread-id":"th-1","turn-id":"tu-1","last-assistant-message":"secret body"}
        """, now);
        Assert(codexTurnDone[0].Event.Status == CompanionTaskStatus.Succeeded && !codexTurnDone[0].Event.Summary!.Contains("secret body", StringComparison.Ordinal), "Codex turn-ended 应为 Succeeded 且不泄露正文");

        var codexTurnCancel = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """
        {"type":"turn.completed","thread_id":"th-1","reason":"cancelled"}
        """, now);
        Assert(codexTurnCancel[0].Event.Status == CompanionTaskStatus.Unknown, "Codex cancelled 不得误报 Succeeded");

        var codexDisconnect = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """
        {"type":"stream_error","thread_id":"th-1"}
        """, now);
        Assert(codexDisconnect[0].Event.Status == CompanionTaskStatus.Unknown && codexDisconnect[0].IsDisconnectOrTimeout, "Codex stream_error 应标记断连 Unknown");

        var codexIdle = AgentHookNormalizers.Normalize(SupportedAgentKind.Codex, """{"type":"idle","thread_id":"th-1"}""", now);
        Assert(codexIdle[0].Event.Status == CompanionTaskStatus.Idle, "Codex idle 应为 Idle");

        // --- Claude ---
        var claudePostTool = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"PostToolUse","session_id":"cl-1","tool_use_id":"u-1","tool_name":"Bash","status":"completed","cwd":"/home/bob/src/claude-ws","tool_input":{"command":"cat /etc/shadow"}}
        """, now);
        Assert(claudePostTool[0].Event.Status == CompanionTaskStatus.Running && claudePostTool[0].IsSingleToolCompletion,
            $"Claude PostToolUse 即使带 status=completed 也绝不得算 Succeeded，实际 {claudePostTool[0].Event.Status}");
        Assert(claudePostTool[0].Event.WorkspaceAlias == "claude-ws" && claudePostTool[0].Event.SourceProtocol == "claude/hook-json", "Claude 字段应正确归一化");

        var claudePerm = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"PermissionRequest","session_id":"cl-1","tool_name":"Edit"}
        """, now);
        Assert(claudePerm[0].Event.Status == CompanionTaskStatus.AwaitingApproval, "Claude PermissionRequest 应为 AwaitingApproval");

        var claudeNotifPerm = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"Notification","notification_type":"permission_prompt","session_id":"cl-1"}
        """, now);
        Assert(claudeNotifPerm[0].Event.Status == CompanionTaskStatus.AwaitingApproval, "Claude permission_prompt 应为 AwaitingApproval");

        var claudeNotifIdle = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"Notification","notification_type":"idle_prompt","session_id":"cl-1"}
        """, now);
        Assert(claudeNotifIdle[0].Event.Status == CompanionTaskStatus.Idle, "Claude idle_prompt 应为 Idle");

        var claudeSubStop = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"SubagentStop","session_id":"cl-1"}
        """, now);
        Assert(claudeSubStop[0].Event.Status == CompanionTaskStatus.Running, "Claude SubagentStop 不得误报主任务 Succeeded");

        var claudeFail = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"PostToolUseFailure","session_id":"cl-1","tool_name":"Bash"}
        """, now);
        Assert(claudeFail[0].Event.Status == CompanionTaskStatus.Failed, "Claude PostToolUseFailure 应为 Failed");

        var claudeStopOk = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"Stop","session_id":"cl-1"}
        """, now);
        var claudeStopInt = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """
        {"hook_event_name":"Stop","session_id":"cl-1","reason":"interrupted"}
        """, now);
        Assert(claudeStopOk[0].Event.Status == CompanionTaskStatus.Succeeded, "Claude Stop 正常应为 Succeeded");
        Assert(claudeStopInt[0].Event.Status == CompanionTaskStatus.Unknown, "Claude Stop interrupted 应为 Unknown");

        var claudeCliOk = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """{"type":"result","subtype":"success","session_id":"cl-1"}""", now);
        var claudeCliErr = AgentHookNormalizers.Normalize(SupportedAgentKind.Claude, """{"type":"result","subtype":"error_max_turns","session_id":"cl-1"}""", now);
        Assert(claudeCliOk[0].Event.Status == CompanionTaskStatus.Succeeded && claudeCliOk[0].Event.SourceProtocol == "claude/cli-jsonl", "Claude CLI result success 应为 Succeeded");
        Assert(claudeCliErr[0].Event.Status == CompanionTaskStatus.Failed, "Claude CLI error_max_turns 应为 Failed");

        // --- Antigravity ---
        var agyToolDone = AgentHookNormalizers.Normalize(SupportedAgentKind.Antigravity, """
        {"type":"TOOL_RESULT","conversationId":"ag-1","stepId":"st-1","toolName":"run_command","status":"completed","cwd":"C:\\Users\\carol\\proj\\agy-ws","content":"huge output"}
        """, now);
        Assert(agyToolDone[0].Event.Status == CompanionTaskStatus.Running && agyToolDone[0].IsSingleToolCompletion, "Antigravity TOOL_RESULT 不得误报 Succeeded");
        Assert(agyToolDone[0].Event.WorkspaceAlias == "agy-ws" && agyToolDone[0].Event.SourceProtocol == "antigravity/cli-jsonl", "Antigravity 字段应正确");

        var agyWait = AgentHookNormalizers.Normalize(SupportedAgentKind.Antigravity, """
        {"conversationId":"ag-1","runStatus":"CASCADE_RUN_STATUS_WAITING_FOR_USER","toolName":"run_command"}
        """, now);
        var agyIdle = AgentHookNormalizers.Normalize(SupportedAgentKind.Antigravity, """
        {"conversationId":"ag-1","runStatus":"CASCADE_RUN_STATUS_IDLE"}
        """, now);
        var agyDone = AgentHookNormalizers.Normalize(SupportedAgentKind.Antigravity, """
        {"conversationId":"ag-1","runStatus":"CASCADE_RUN_STATUS_COMPLETED"}
        """, now);
        var agyCancel = AgentHookNormalizers.Normalize(SupportedAgentKind.Antigravity, """
        {"conversationId":"ag-1","runStatus":"CASCADE_RUN_STATUS_CANCELLED"}
        """, now);
        Assert(agyWait[0].Event.Status == CompanionTaskStatus.AwaitingApproval, "Antigravity WAITING_FOR_USER 应为 AwaitingApproval");
        Assert(agyIdle[0].Event.Status == CompanionTaskStatus.Idle, "Antigravity IDLE 应为 Idle");
        Assert(agyDone[0].Event.Status == CompanionTaskStatus.Succeeded, "Antigravity COMPLETED 应为 Succeeded");
        Assert(agyCancel[0].Event.Status == CompanionTaskStatus.Unknown, "Antigravity CANCELLED 应为 Unknown");

        // --- OTLP reuse + strict single-tool protection ---
        const string otlpJson = """
        {
          "resourceSpans": [{
            "resource": {
              "attributes": [
                { "key": "service.name", "value": { "stringValue": "codex-cli" } },
                { "key": "process.pid", "value": { "intValue": "9876" } },
                { "key": "workspace.path", "value": { "stringValue": "C:\\Users\\alice\\repos\\otlp-demo" } }
              ]
            },
            "scopeSpans": [{
              "spans": [
                {
                  "traceId": "11111111111111111111111111111111",
                  "spanId": "aaaaaaaaaaaaaaaa",
                  "name": "tool.read_file",
                  "status": { "code": 1 },
                  "attributes": [
                    { "key": "session.id", "value": { "stringValue": "otlp-s1" } },
                    { "key": "gen_ai.tool.name", "value": { "stringValue": "read_file" } },
                    { "key": "companion.status", "value": { "stringValue": "completed" } }
                  ]
                },
                {
                  "traceId": "11111111111111111111111111111111",
                  "spanId": "bbbbbbbbbbbbbbbb",
                  "name": "agent.turn",
                  "status": { "code": 1 },
                  "attributes": [
                    { "key": "session.id", "value": { "stringValue": "otlp-s1" } },
                    { "key": "turn.id", "value": { "stringValue": "otlp-t1" } }
                  ]
                }
              ]
            }]
          }]
        }
        """;
        var otlpEvents = AgentHookNormalizers.NormalizeAuto(otlpJson, now);
        Assert(otlpEvents.Count == 2, $"OTLP 应解析出 2 条事件，实际 {otlpEvents.Count}");
        Assert(otlpEvents[0].Event.Tool == "codex" && otlpEvents[0].Event.SourceProtocol == "otlp/http-json", "OTLP 应自动识别 codex");
        Assert(otlpEvents[0].Event.Status == CompanionTaskStatus.Running && otlpEvents[0].IsSingleToolCompletion, "OTLP 单工具 span 即使 companion.status=completed 也不得算 Succeeded");
        Assert(otlpEvents[0].Event.TraceId == "11111111111111111111111111111111" && otlpEvents[0].Event.SpanId == "aaaaaaaaaaaaaaaa", "应保留 TraceId/SpanId");
        Assert(otlpEvents[0].Event.WorkspaceAlias == "otlp-demo" && otlpEvents[0].SourcePid == 9876, "应提取 OTLP 末级工作区与 process.pid");
        Assert(otlpEvents[0].Event.ExpiresAtUtc.HasValue, "OTLP 事件应填充 ExpiresAtUtc");
        Assert(otlpEvents[1].Event.Status == CompanionTaskStatus.Succeeded, "OTLP agent.turn OK 应为 Succeeded");
    }

    private static void TestConcurrentSessionsNeverOverwriteAwaitingApproval()
    {
        var now = BaseUtc;
        var agg = new CompanionEventAggregator();

        // Task A (Codex) awaiting approval
        var a = AgentHookNormalizers.IngestIntoAggregator(agg, SupportedAgentKind.Codex, """
        {"type":"exec_approval_request","thread_id":"sess-a","turn_id":"t1","seq":1,"cwd":"C:\\Users\\alice\\ws-a","tool_name":"bash"}
        """, now);
        Assert(a.Ingested == 1, "任务 A 应入队");

        // Task B (Claude) runs and succeeds
        AgentHookNormalizers.IngestIntoAggregator(agg, SupportedAgentKind.Claude, """
        {"hook_event_name":"PreToolUse","session_id":"sess-b","turn_id":"t1","seq":1,"cwd":"/home/bob/ws-b","tool_name":"Read"}
        """, now.AddSeconds(1));
        AgentHookNormalizers.IngestIntoAggregator(agg, SupportedAgentKind.Claude, """
        {"hook_event_name":"Stop","session_id":"sess-b","turn_id":"t1","seq":2,"cwd":"/home/bob/ws-b"}
        """, now.AddSeconds(2));

        // Task C (Antigravity) completes a single tool
        AgentHookNormalizers.IngestIntoAggregator(agg, SupportedAgentKind.Antigravity, """
        {"type":"TOOL_RESULT","conversationId":"sess-c","turnId":"t1","seq":1,"status":"completed","toolName":"grep_search"}
        """, now.AddSeconds(3));

        var snap = agg.Snapshot(now.AddSeconds(4));
        Assert(snap.EffectiveStatus == CompanionTaskStatus.AwaitingApproval, $"B 完成绝不得覆盖 A 的 AwaitingApproval，实际 {snap.EffectiveStatus}");
        Assert(snap.PrimaryTool == "codex" && snap.PrimarySessionId == "sess-a" && snap.PrimaryWorkspaceAlias == "ws-a", $"主焦点应保持 A：{snap}");
        Assert(snap.PendingApprovalCount == 1, $"待审批计数应为 1，实际 {snap.PendingApprovalCount}");

        // After A expires/resolves, C is still Running (never Succeeded)
        agg.ExpireSession("codex", "sess-a");
        var snapAfter = agg.Snapshot(now.AddSeconds(5));
        Assert(snapAfter.EffectiveStatus == CompanionTaskStatus.Running && snapAfter.PrimarySessionId == "sess-c", $"A 释放后应显示仍在运行的 C：{snapAfter}");
    }

    private static void TestPrivacyRedactionPathsSecretsAndOptInSnippets()
    {
        // Workspace alias: leaf only, never usernames or roots
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, @"C:\Users\alice\Desktop\my-project") == "my-project", "Windows 路径应仅留末级目录");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, @"\\?\C:\Users\alice\my-project\") == "my-project", "扩展长度路径应仅留末级目录");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, @"\\fileserver\share\my-project") == "my-project", "UNC 路径应仅留末级目录");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, "/home/bob/work/my-project/") == "my-project", "Linux 路径应仅留末级目录");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, "/Users/carol/code/my-project") == "my-project", "macOS 路径应仅留末级目录");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, "~/repos/my-project") == "my-project", "波浪号路径应仅留末级目录");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(@"C:\Users\alice\secret\my-project", null) == "my-project", "显式别名含路径时也必须裁为末级");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, @"C:\Users\alice") == "default", "家目录根路径不得泄露用户名");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, "/home/bob") == "default", "Linux 家目录不得泄露用户名");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, @"C:\") == "default", "盘符根不得作为别名");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, "/") == "default", "根目录不得作为别名");
        Assert(AgentPrivacySanitizer.ResolveWorkspaceAlias(null, "~") == "default", "~ 不得作为别名");

        // Secret / path / command-line / multiline log redaction (construct synthetic tokens dynamically)
        var fakeAnt = string.Concat("sk-", "ant-", "canary1234567890abcd");
        var fakeProj = string.Concat("sk-", "proj-", "canary1234567890abcd");
        var fakeGh = string.Concat("gh", "p_", "canary1234567890abcd");
        var fakeAws = string.Concat("AK", "IA", "IOSFODNN7EXAMPLE");
        var fakeJwt = string.Concat("eyJ", "hbGciOiJIUzI1NiJ9.", "eyJzdWIiOiIxMjM0NTY3ODkwIn0.", "dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U");

        var nasty = $"Run bash -lc \"curl -H 'Authorization: Bearer {fakeProj}' --token {fakeGh} https://alice:topsecret@example.com\" && cat C:\\Users\\alice\\keys.txt /home/bob/.env {fakeAnt} {fakeAws} {fakeJwt}\nSECOND_LINE_LOG_BODY_SHOULD_DROP";
        var cleaned = AgentPrivacySanitizer.SanitizeSummary(nasty, 120);
        Assert(!string.IsNullOrWhiteSpace(cleaned) && cleaned!.Length <= 120, $"摘要应截断在 120 字符内，实际 {cleaned?.Length}");
        foreach (var forbidden in new[] { fakeAnt, fakeProj, fakeGh, fakeAws, fakeJwt, "alice", "bob", "topsecret", "keys.txt", ".env", "SECOND_LINE_LOG_BODY", "curl -H" })
        {
            Assert(!cleaned!.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"摘要泄露了敏感内容「{forbidden}」：{cleaned}");
        }

        // Long text truncation
        var longText = "状态提示：" + new string('a', 300);
        var truncated = AgentPrivacySanitizer.SanitizeSummary(longText, 120);
        Assert(truncated is not null && truncated.Length <= 120 && truncated.EndsWith("...", StringComparison.Ordinal), "超长摘要应截断并附省略号");

        // ToolName sanitization strips command args and paths
        Assert(AgentPrivacySanitizer.SanitizeToolName(@"C:\Tools\bash.exe -lc ""echo hi""") == "bash", "ToolName 应剥离路径与参数");

        // Read-only opt-in hook snippets
        var tempDir = Path.Combine(Path.GetTempPath(), "ftc-acp-snippet-check-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            foreach (var kind in new[] { SupportedAgentKind.Codex, SupportedAgentKind.Claude, SupportedAgentKind.Antigravity })
            {
                var snippet = AgentHookNormalizers.GenerateOptInHookSnippet(kind, loopbackPort: 44123);
                Assert(!snippet.ModifiesUserFiles, $"{kind} 片段必须声明 ModifiesUserFiles=false");
                Assert(snippet.Snippet.Contains("127.0.0.1:44123", StringComparison.Ordinal), $"{kind} 片段必须使用指定回环端口");
                Assert(!snippet.Snippet.Contains("0.0.0.0", StringComparison.Ordinal), $"{kind} 片段不得绑定 0.0.0.0");
                Assert(!snippet.Snippet.Contains(@"C:\Users\", StringComparison.OrdinalIgnoreCase), $"{kind} 片段不得包含本机绝对路径");
                Assert(!string.IsNullOrWhiteSpace(snippet.Instructions) && !string.IsNullOrWhiteSpace(snippet.TargetConfigHint), $"{kind} 片段应含手动说明");
            }
            var fallbackPort = AgentHookNormalizers.GenerateOptInHookSnippet(SupportedAgentKind.Codex, loopbackPort: 80);
            Assert(fallbackPort.Snippet.Contains($"127.0.0.1:{LocalOtlpEventReceiver.DefaultPort}", StringComparison.Ordinal), "非法/特权端口应回退默认端口");
            Assert(Directory.GetFileSystemEntries(tempDir).Length == 0, "生成片段不得写入任何文件");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void TestAgentSessionLocatorMatchingAndFallbacks()
    {
        var secretToken = string.Concat("sk-", "proj-", "winsecret1234567890");
        var windows = new DesktopWindowSnapshot[]
        {
            new(0x1001, 100, "Codex.exe", "alpha-repo - Codex", IsVisible: true),
            new(0x1002, 200, "codex", "beta-repo - Codex", IsVisible: true),
            new(0x1003, 300, "pwsh.exe", "alpha-repo - PowerShell", IsVisible: true),
            new(0x1004, 400, "Antigravity.exe", "Antigravity", IsVisible: true, IsMinimized: true),
            new(0x1005, 500, "WindowsTerminal.exe", $"happy-client - {secretToken} - C:\\Users\\alice\\hidden", IsVisible: true),
            new(0x1006, 600, "claude.exe", "hidden-window - gamma-repo", IsVisible: false)
        };

        var locator = new AgentSessionLocator(new StaticDesktopWindowSnapshotProvider(windows));

        // 1. Stage 1: PID wins uniquely
        var byPid = locator.Locate("codex", "beta-repo", "sess-1", sourcePid: 100);
        Assert(byPid.Outcome == SessionLocateOutcome.Matched && byPid.WindowHandle == 0x1001 && byPid.MatchStage == SessionLocateMatchStage.Pid && byPid.Confidence >= 0.95,
            $"PID 应优先唯一命中 0x1001：{byPid}");

        // 2. Stage 1: PID ambiguity -> ManualFallback (unless workspace disambiguates)
        var dupPidWindows = new DesktopWindowSnapshot[]
        {
            new(0x2001, 777, "codex", $"Window A {secretToken}"),
            new(0x2002, 777, "codex", "Window B")
        };
        var ambPid = AgentSessionLocator.Locate(new SessionLocateQuery("codex", "unknown-ws", "sess-x", 777), dupPidWindows);
        Assert(ambPid.Outcome == SessionLocateOutcome.ManualFallback && ambPid.WindowHandle == 0 && ambPid.FallbackReason == SessionLocateFallbackReason.AmbiguousPidWindows && ambPid.CandidateCount == 2,
            $"同 PID 多窗无法区分应回退：{ambPid}");
        Assert(!ambPid.SafeHint.Contains(secretToken, StringComparison.Ordinal) && !ambPid.SafeHint.Contains("Window A", StringComparison.Ordinal),
            $"安全提示不得泄露原始窗口标题或密钥：{ambPid.SafeHint}");

        var disambPidWindows = new DesktopWindowSnapshot[]
        {
            new(0x2001, 777, "codex", "first-ws - Codex"),
            new(0x2002, 777, "codex", "second-ws - Codex")
        };
        var disambPid = AgentSessionLocator.Locate(new SessionLocateQuery("codex", "second-ws", null, 777), disambPidWindows);
        Assert(disambPid.Outcome == SessionLocateOutcome.Matched && disambPid.WindowHandle == 0x2002 && disambPid.MatchStage == SessionLocateMatchStage.Pid,
            $"同 PID 可按工作区唯一消歧：{disambPid}");

        // 3. Stage 2: Process + Workspace (missing PID falls through; dedicated process beats generic pwsh)
        var byProcWs = locator.Locate("codex", "alpha-repo", "sess-1", sourcePid: 99999);
        Assert(byProcWs.Outcome == SessionLocateOutcome.Matched && byProcWs.WindowHandle == 0x1001 && byProcWs.MatchStage == SessionLocateMatchStage.ProcessAndWorkspace,
            $"专用进程 codex 应优先于 pwsh 命中 alpha-repo：{byProcWs}");

        // 4. Stage 2: Ambiguous workspace (2 dedicated windows both matching)
        var ambWsWindows = new DesktopWindowSnapshot[]
        {
            new(0x3001, 801, "codex", "shared-repo - Codex (1)"),
            new(0x3002, 802, "codex", "shared-repo - Codex (2)")
        };
        var ambWs = AgentSessionLocator.Locate(new SessionLocateQuery("codex", "shared-repo"), ambWsWindows);
        Assert(ambWs.Outcome == SessionLocateOutcome.ManualFallback && ambWs.WindowHandle == 0 && ambWs.FallbackReason == SessionLocateFallbackReason.AmbiguousWorkspaceWindows,
            $"多窗口同工作区歧义必须回退：{ambWs}");

        // 5. Stage 2: Word boundary prevents "app" matching "happy-client" or "my-app"
        var boundaryWindows = new DesktopWindowSnapshot[]
        {
            new(0x4001, 901, "WindowsTerminal", "happy-client"),
            new(0x4002, 902, "WindowsTerminal", "my-app")
        };
        var noBoundaryMatch = AgentSessionLocator.Locate(new SessionLocateQuery("claude", "app"), boundaryWindows);
        Assert(noBoundaryMatch.Outcome == SessionLocateOutcome.ManualFallback && noBoundaryMatch.FallbackReason == SessionLocateFallbackReason.NoMatchingWindow,
            $"词边界应阻止 app 误匹配 happy-client / my-app：{noBoundaryMatch}");

        // 6. Stage 3: Unique tool name match (minimized visible window kept!)
        var byTool = locator.Locate("antigravity", "some-other-ws", null);
        Assert(byTool.Outcome == SessionLocateOutcome.Matched && byTool.WindowHandle == 0x1004 && byTool.MatchStage == SessionLocateMatchStage.ToolName,
            $"唯一 Antigravity 窗口应通过工具名命中：{byTool}");

        // 7. Stage 3: Ambiguous tool name (2 Codex windows, workspace not present)
        var ambTool = locator.Locate("codex", "unmatched-repo", null);
        Assert(ambTool.Outcome == SessionLocateOutcome.ManualFallback && ambTool.WindowHandle == 0 && ambTool.FallbackReason == SessionLocateFallbackReason.AmbiguousToolWindows && ambTool.CandidateCount == 2,
            $"多 Codex 窗口且无工作区命中应回退：{ambTool}");

        // 8. Invisible window ignored -> Claude not matched
        var invisible = locator.Locate("claude", "gamma-repo", null);
        Assert(invisible.Outcome == SessionLocateOutcome.ManualFallback && invisible.FallbackReason == SessionLocateFallbackReason.NoMatchingWindow,
            $"不可见窗口应被忽略：{invisible}");

        // 9. Empty window list & invalid query & SafeHint redaction
        var empty = AgentSessionLocator.Locate(new SessionLocateQuery("claude", $@"C:\Users\alice\repo-{secretToken}"), Array.Empty<DesktopWindowSnapshot>());
        Assert(empty.Outcome == SessionLocateOutcome.ManualFallback && empty.FallbackReason == SessionLocateFallbackReason.NoCandidateWindows, "空窗口列表应回退");
        Assert(!empty.SafeHint.Contains("alice", StringComparison.OrdinalIgnoreCase) && !empty.SafeHint.Contains(secretToken, StringComparison.Ordinal),
            $"安全提示不得泄露路径或密钥：{empty.SafeHint}");

        var invalid = locator.Locate("", null, null, null);
        Assert(invalid.Outcome == SessionLocateOutcome.ManualFallback && invalid.FallbackReason == SessionLocateFallbackReason.InvalidQuery, "空查询应返回 InvalidQuery");

        // 10. Confidence ordering & CompanionTaskEvent overload
        Assert(byPid.Confidence > byProcWs.Confidence && byProcWs.Confidence > byTool.Confidence && byTool.Confidence > 0.0,
            $"置信度应满足 PID({byPid.Confidence}) > ProcWs({byProcWs.Confidence}) > Tool({byTool.Confidence}) > 0");

        var ev = new CompanionTaskEvent("codex", "beta-repo", "s-9", "t-1", 1, CompanionTaskStatus.AwaitingApproval, CompanionEventConfidence.Explicit, BaseUtc);
        var fromEv = locator.Locate(in ev);
        Assert(fromEv.Outcome == SessionLocateOutcome.Matched && fromEv.WindowHandle == 0x1002, $"事件重载应命中 beta-repo：{fromEv}");
    }

    private static void TestStaticSecurityScanNoProcessStartNoConfigWrite()
    {
        string acpPath = P0FoundationTests.LocateRepoFile("src", "FtcSwitcher", "Agents", "AcpProtocolAdapter.cs");
        string agentsDir = Path.GetDirectoryName(acpPath)!;
        var files = Directory.GetFiles(agentsDir, "*.cs", SearchOption.AllDirectories);
        Assert(files.Length == 3, $"Agents 目录应仅包含 3 个源文件，实际 {files.Length}");

        string acpSrc = File.ReadAllText(acpPath);
        Assert(acpSrc.Contains("StartupElevationService.TryStartDeElevated(", StringComparison.Ordinal),
            "AcpProtocolAdapter 必须通过 StartupElevationService.TryStartDeElevated 启动子进程");
        Assert(acpSrc.Contains("HiddenChildProcessJob", StringComparison.Ordinal),
            "AcpProtocolAdapter 必须绑定 HiddenChildProcessJob");

        string[] bannedTokens =
        [
            string.Concat("Process.", "Start("),
            "TryLaunchAsDesktopUser",
            "TryRelaunchElevated",
            string.Concat("Verb", " = \"runas\""),
            "VirtualAllocEx",
            "WriteProcessMemory",
            "ReadProcessMemory",
            "PROCESS_VM_WRITE",
            string.Concat("File.", "WriteAllText"),
            string.Concat("File.", "WriteAllBytes"),
            string.Concat("File.", "WriteAllLines"),
            string.Concat("File.", "AppendAllText"),
            string.Concat("File.", "AppendAllLines"),
            string.Concat("File.", "Create("),
            string.Concat("File.", "OpenWrite"),
            string.Concat("File.", "Move("),
            string.Concat("File.", "Delete("),
            string.Concat("File.", "Copy("),
            string.Concat("File.", "Replace("),
            "StreamWriter",
            "FileMode.Create",
            "FileMode.OpenOrCreate",
            "FileMode.Append",
            "FileAccess.Write",
            "AtomicIo.Write",
            "Registry.SetValue",
            "OpenSubKey(",
            "CreateSubKey(",
            string.Concat("Users\\", "ftc"),
            string.Concat("Users\\\\", "ftc"),
            string.Concat("sk-", "ant-"),
            string.Concat("gh", "p_"),
            string.Concat("AK", "IA")
        ];

        foreach (var file in files)
        {
            string src = File.ReadAllText(file);
            string name = Path.GetFileName(file);
            foreach (var token in bannedTokens)
            {
                Assert(!src.Contains(token, StringComparison.OrdinalIgnoreCase),
                    $"安全扫描失败：{name} 包含禁用符号「{token}」");
            }
        }
    }

    private sealed class BlockingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FaultingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("simulated disconnect");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("simulated disconnect"));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
