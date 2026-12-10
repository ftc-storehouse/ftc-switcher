using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record AntigravitySessionSummary(
    string ConversationId,
    string TranscriptPath,
    string Title,
    string? InferredWorkspace,
    string? LastModel,
    DateTime LastUpdatedUtc,
    IReadOnlyList<string> RecentUserRequests,
    IReadOnlyList<string> RecentAssistantReplies);

internal sealed record GeminiRelayPacket(
    string WorkspacePath,
    string HandoffFilePath,
    string MarkdownContent,
    string ClipboardPrompt,
    string? SourceConversationId,
    int EstimatedTokens,
    int RedactedSecretCount);

internal sealed record GeminiRelayActionResult(
    bool Success,
    string Message,
    string? OutputText = null,
    GeminiRelayPacket? Packet = null,
    int? SpawnedPid = null);

/// <summary>
/// Antigravity -> Gemini quota handoff &amp; relay engine.
/// Inspired by open-source community relay protocols (dual-desktop-relay, gemini-web-local-mcp,
/// ai-relay-studio, Agent-Handoff-for-Antigravity): extracts live Antigravity conversation
/// transcripts + workspace git state, redacts secrets, writes HANDOFF.md, and hands off execution
/// to Gemini CLI (free/personal OAuth quota), Gemini Web (with optional local MCP bridge), or Gemini API.
/// </summary>
internal static class GeminiRelayService
{
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(90)
    };

    private static readonly Regex[] SecretPatterns =
    [
        new(@"AIza[0-9A-Za-z\-_]{30,}", RegexOptions.Compiled),
        new(@"sk-[A-Za-z0-9\-_]{16,}", RegexOptions.Compiled),
        new(@"gh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.Compiled),
        new(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.Compiled),
        new(@"GOCSPX-[A-Za-z0-9\-_]{16,}", RegexOptions.Compiled),
        new(@"1//[0-9A-Za-z\-_]{24,}", RegexOptions.Compiled),
        new(@"ya29\.[0-9A-Za-z\-_\.]{24,}", RegexOptions.Compiled),
        new(@"-----BEGIN [A-Z ]+ PRIVATE KEY-----[\s\S]*?-----END [A-Z ]+ PRIVATE KEY-----", RegexOptions.Compiled)
    ];

    private static readonly Regex WindowsPathRegex = new(
        @"(?<path>[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n\s]+\\){1,8}[^\\/:*?""<>|\r\n\s]+)",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex FileUriRegex = new(
        @"file:///(?<path>[A-Za-z]:/[^\s\)\]\""'<>#]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(250));

    public static string ResolveAntigravityBrainRoot(string? brainRootOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(brainRootOverride))
        {
            return brainRootOverride;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".gemini", "antigravity", "brain");
    }

    public static IReadOnlyList<AntigravitySessionSummary> DiscoverRecentAntigravitySessions(
        int maxCount = 12,
        string? brainRootOverride = null)
    {
        var root = ResolveAntigravityBrainRoot(brainRootOverride);
        if (!Directory.Exists(root))
        {
            return [];
        }

        var candidates = new List<(string ConvId, string Path, DateTime UpdatedUtc)>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var convId = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(convId)
                    || convId.Equals("tempmediaStorage", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var transcript = Path.Combine(dir, ".system_generated", "logs", "transcript.jsonl");
                if (!File.Exists(transcript))
                {
                    continue;
                }

                var info = new FileInfo(transcript);
                if (info.Length == 0)
                {
                    continue;
                }

                candidates.Add((convId, transcript, info.LastWriteTimeUtc));
            }
        }
        catch
        {
            return [];
        }

        var results = new List<AntigravitySessionSummary>();
        foreach (var item in candidates.OrderByDescending(c => c.UpdatedUtc).Take(Math.Max(1, maxCount)))
        {
            var summary = ParseTranscriptSummary(item.ConvId, item.Path, item.UpdatedUtc);
            if (summary is not null)
            {
                results.Add(summary);
            }
        }

        return results;
    }

    public static AntigravitySessionSummary? ParseTranscriptSummary(
        string conversationId,
        string transcriptPath,
        DateTime? updatedUtcOverride = null)
    {
        if (!File.Exists(transcriptPath))
        {
            return null;
        }

        var userRequests = new List<string>();
        var assistantReplies = new List<string>();
        var pathCandidates = new List<string>();
        string? lastModel = null;

        try
        {
            using var fs = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var type = ReadString(root, "type");
                    var source = ReadString(root, "source");
                    var content = ReadString(root, "content");
                    var model = ReadString(root, "model");
                    if (!string.IsNullOrWhiteSpace(model))
                    {
                        lastModel = model;
                    }

                    if (!string.IsNullOrWhiteSpace(content) && pathCandidates.Count < 60)
                    {
                        CollectWorkspacePathHints(content, pathCandidates);
                    }

                    if (string.Equals(type, "USER_INPUT", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(source, "USER_EXPLICIT", StringComparison.OrdinalIgnoreCase))
                    {
                        var cleaned = ExtractUserRequestText(content);
                        if (!string.IsNullOrWhiteSpace(cleaned))
                        {
                            userRequests.Add(cleaned);
                        }
                    }
                    else if (string.Equals(type, "PLANNER_RESPONSE", StringComparison.OrdinalIgnoreCase))
                    {
                        var responseText = ReadString(root, "response") ?? ReadString(root, "content");
                        if (!string.IsNullOrWhiteSpace(responseText))
                        {
                            var trimmed = CleanSummaryBlock(responseText, 700);
                            if (!string.IsNullOrWhiteSpace(trimmed))
                            {
                                assistantReplies.Add(trimmed);
                            }
                        }
                    }
                }
                catch
                {
                    // Skip malformed partial JSONL line if Antigravity is currently flushing.
                }
            }
        }
        catch
        {
            return null;
        }

        var title = userRequests.Count > 0
            ? TruncateSingleLine(userRequests[0], 56)
            : $"会话 {conversationId[..Math.Min(8, conversationId.Length)]}";

        var inferredWorkspace = PickMostLikelyWorkspace(pathCandidates);
        var updatedUtc = updatedUtcOverride ?? File.GetLastWriteTimeUtc(transcriptPath);

        return new AntigravitySessionSummary(
            conversationId,
            transcriptPath,
            title,
            inferredWorkspace,
            lastModel,
            updatedUtc,
            userRequests.TakeLast(5).ToList(),
            assistantReplies.TakeLast(3).ToList());
    }

    public static (string RedactedText, int RedactedCount) RedactSecrets(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return (string.Empty, 0);
        }

        var total = 0;
        var current = input;
        foreach (var rx in SecretPatterns)
        {
            current = rx.Replace(current, _ =>
            {
                total++;
                return "[REDACTED_SECRET]";
            });
        }

        return (current, total);
    }

    public static GeminiRelayPacket BuildAndWriteHandoffPacket(
        string workspacePath,
        AntigravitySessionSummary? session,
        string? nextTaskInstruction,
        bool writeFile = true)
    {
        var normalizedWorkspace = string.IsNullOrWhiteSpace(workspacePath)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(workspacePath.Trim());
        var handoffPath = Path.Combine(normalizedWorkspace, "HANDOFF.md");

        var (gitBranch, gitStatus, gitDiffStat) = InspectGitWorkspace(normalizedWorkspace);

        var sb = new StringBuilder();
        sb.AppendLine("# Antigravity -> Gemini 额度接力快照 (HANDOFF)");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- 工作目录：`{normalizedWorkspace}`");
        if (session is not null)
        {
            sb.AppendLine($"- 来源反重力会话：`{session.ConversationId}`" +
                          (string.IsNullOrWhiteSpace(session.LastModel) ? string.Empty : $"（原模型：`{session.LastModel}`）"));
        }

        if (!string.IsNullOrWhiteSpace(gitBranch))
        {
            sb.AppendLine($"- Git 分支：`{gitBranch}`");
        }

        sb.AppendLine();
        sb.AppendLine("## 1. 当前任务目标（来自反重力最近对话）");
        if (session is not null && session.RecentUserRequests.Count > 0)
        {
            for (var i = 0; i < session.RecentUserRequests.Count; i++)
            {
                sb.AppendLine($"{i + 1}. {TruncateSingleLine(session.RecentUserRequests[i], 280)}");
            }
        }
        else
        {
            sb.AppendLine("- （未检测到反重力历史会话记录，请直接查看下方工作区状态与下一步指令）");
        }

        if (session is not null && session.RecentAssistantReplies.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## 2. 反重力交接前已完成进度");
            sb.AppendLine(session.RecentAssistantReplies[^1]);
        }

        sb.AppendLine();
        sb.AppendLine("## 3. 本地工作区当前改动");
        if (!string.IsNullOrWhiteSpace(gitStatus))
        {
            sb.AppendLine("```text");
            sb.AppendLine(gitStatus);
            sb.AppendLine("```");
        }
        else
        {
            sb.AppendLine("- （工作区无未提交 Git 变更，或当前目录非 Git 仓库）");
        }

        if (!string.IsNullOrWhiteSpace(gitDiffStat))
        {
            sb.AppendLine("```text");
            sb.AppendLine(gitDiffStat);
            sb.AppendLine("```");
        }

        sb.AppendLine();
        sb.AppendLine("## 4. 交给 Gemini 接力执行的下一步指令");
        if (!string.IsNullOrWhiteSpace(nextTaskInstruction))
        {
            sb.AppendLine(nextTaskInstruction.Trim());
        }
        else
        {
            sb.AppendLine("请基于上述任务目标与当前工作区状态，直接继续完成尚未完成的编码、调试与验证步骤。完成后请更新本文件底部的「交回回执」，方便反重力额度恢复后无缝接回。");
        }

        sb.AppendLine();
        sb.AppendLine("## 5. 交回反重力回执（Gemini 完成后填写）");
        sb.AppendLine("- 本次修改文件：");
        sb.AppendLine("- 已跑测试与结果：");
        sb.AppendLine("- 剩余待办（如有）：");

        var (redactedMd, redactCount) = RedactSecrets(sb.ToString());

        if (writeFile)
        {
            Directory.CreateDirectory(normalizedWorkspace);
            File.WriteAllText(handoffPath, redactedMd, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        var clipboardPrompt =
            "我原本在 Google Antigravity 中执行开发任务，现在反重力额度暂时耗尽，请由你（Gemini）接力继续完成任务。\r\n" +
            "下面是自动导出的当前项目上下文快照（已同步写入本地 HANDOFF.md，敏感密钥已自动脱敏）：\r\n\r\n" +
            redactedMd + "\r\n" +
            "请先确认上下文与当前代码状态，然后直接继续执行「第 4 节」的任务。";

        var estimatedTokens = Math.Max(1, redactedMd.Length / 3);
        return new GeminiRelayPacket(
            normalizedWorkspace,
            handoffPath,
            redactedMd,
            clipboardPrompt,
            session?.ConversationId,
            estimatedTokens,
            redactCount);
    }

    public static string BuildTakebackSummaryForAntigravity(string workspacePath)
    {
        var normalized = string.IsNullOrWhiteSpace(workspacePath)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(workspacePath.Trim());
        var handoffPath = Path.Combine(normalized, "HANDOFF.md");
        var (branch, status, diffStat) = InspectGitWorkspace(normalized);

        var sb = new StringBuilder();
        sb.AppendLine("反重力额度已恢复，现从 Gemini 接力端交回任务上下文，请接着继续执行：");
        sb.AppendLine($"- 工作目录：`{normalized}`");
        if (!string.IsNullOrWhiteSpace(branch))
        {
            sb.AppendLine($"- Git 分支：`{branch}`");
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            sb.AppendLine();
            sb.AppendLine("### 当前 Git 文件变更");
            sb.AppendLine("```text");
            sb.AppendLine(status);
            sb.AppendLine("```");
        }

        if (!string.IsNullOrWhiteSpace(diffStat))
        {
            sb.AppendLine("```text");
            sb.AppendLine(diffStat);
            sb.AppendLine("```");
        }

        if (File.Exists(handoffPath))
        {
            try
            {
                var handoff = File.ReadAllText(handoffPath, Encoding.UTF8);
                if (handoff.Length > 3500)
                {
                    handoff = handoff[..3500] + "\r\n...(已截断，完整内容见 HANDOFF.md)";
                }

                sb.AppendLine();
                sb.AppendLine("### HANDOFF.md 接力记录");
                sb.AppendLine(handoff);
            }
            catch
            {
            }
        }

        var (redacted, _) = RedactSecrets(sb.ToString());
        return redacted;
    }

    public static string? ResolveGeminiCliExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var names = new[] { "gemini.cmd", "gemini.exe", "gemini.bat", "gemini.ps1" };
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed) || !Directory.Exists(trimmed))
            {
                continue;
            }

            foreach (var name in names)
            {
                var candidate = Path.Combine(trimmed, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        var appDataNpm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        foreach (var name in names)
        {
            var candidate = Path.Combine(appDataNpm, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string? ResolveCloudflaredExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed)) continue;
            var candidate = Path.Combine(trimmed, "cloudflared.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static GeminiRelayActionResult LaunchGeminiCliInteractiveRelay(
        string workspacePath,
        AntigravitySessionSummary? session,
        string? nextTaskInstruction,
        string approvalMode = "auto_edit",
        string? model = null)
    {
        var geminiExe = ResolveGeminiCliExecutable();
        if (string.IsNullOrWhiteSpace(geminiExe))
        {
            return new GeminiRelayActionResult(
                false,
                "未检测到本机 Gemini CLI（gemini）。请先安装：npm install -g @google/gemini-cli，或改用「Gemini 网页版接力」/「Gemini API 接力」。");
        }

        GeminiRelayPacket? packet = null;
        try
        {
            packet = BuildAndWriteHandoffPacket(workspacePath, session, nextTaskInstruction, writeFile: true);
            var modeArg = approvalMode is "default" or "auto_edit" or "yolo" or "plan" ? approvalMode : "auto_edit";
            var initialPrompt = "请先阅读当前目录下的 HANDOFF.md（反重力额度耗尽后的任务交接快照），确认当前进度与未完成项后，直接继续执行其中的下一步任务。完成后更新 HANDOFF.md 底部的交回回执。";
            var wtExe = ResolveExecutableInPath("wt.exe");
            var psi = BuildInteractiveGeminiCliStartInfo(
                packet.WorkspacePath,
                geminiExe,
                modeArg,
                model,
                initialPrompt,
                wtExe);

            Process? proc = null;
            try
            {
                proc = Process.Start(psi);
            }
            catch when (!string.IsNullOrWhiteSpace(wtExe))
            {
                var fallbackPsi = BuildInteractiveGeminiCliStartInfo(
                    packet.WorkspacePath,
                    geminiExe,
                    modeArg,
                    model,
                    initialPrompt,
                    wtExecutablePath: null);
                proc = Process.Start(fallbackPsi);
            }

            return new GeminiRelayActionResult(
                true,
                $"已生成 HANDOFF.md 并启动 Gemini CLI 交互接力（审批模式：{modeArg}）。",
                Packet: packet,
                SpawnedPid: proc?.Id);
        }
        catch (Exception ex)
        {
            return new GeminiRelayActionResult(false, $"启动 Gemini CLI 失败：{ex.Message}", Packet: packet);
        }
    }

    internal static ProcessStartInfo BuildInteractiveGeminiCliStartInfo(
        string workspacePath,
        string geminiExecutablePath,
        string approvalMode,
        string? model,
        string initialPrompt,
        string? wtExecutablePath)
    {
        var encodedCommand = BuildGeminiCliEncodedPowerShellCommand(
            workspacePath,
            geminiExecutablePath,
            approvalMode,
            model,
            promptFlag: "-i",
            promptText: initialPrompt);

        if (!string.IsNullOrWhiteSpace(wtExecutablePath))
        {
            return new ProcessStartInfo
            {
                FileName = wtExecutablePath,
                Arguments = $"-d \"{workspacePath}\" -- powershell.exe -NoExit -EncodedCommand {encodedCommand}",
                UseShellExecute = true
            };
        }

        return new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoExit -EncodedCommand {encodedCommand}",
            WorkingDirectory = workspacePath,
            UseShellExecute = true
        };
    }

    internal static string BuildGeminiCliEncodedPowerShellCommand(
        string workspacePath,
        string geminiExecutablePath,
        string approvalMode,
        string? model,
        string promptFlag,
        string promptText)
    {
        var modeArg = approvalMode is "default" or "auto_edit" or "yolo" or "plan" ? approvalMode : "auto_edit";
        var escapedDir = workspacePath.Replace("'", "''");
        var escapedExe = geminiExecutablePath.Replace("'", "''");
        var escapedPrompt = promptText.Replace("'", "''");
        var modelArg = string.IsNullOrWhiteSpace(model)
            ? string.Empty
            : $" -m '{model.Trim().Replace("'", "''")}'";

        var script =
            "[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)\r\n" +
            "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\r\n" +
            $"Set-Location -LiteralPath '{escapedDir}'\r\n" +
            $"& '{escapedExe}' --approval-mode {modeArg}{modelArg} {promptFlag} '{escapedPrompt}'";
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }

    public static async Task<GeminiRelayActionResult> RunGeminiCliHeadlessRelayAsync(
        string workspacePath,
        AntigravitySessionSummary? session,
        string? nextTaskInstruction,
        string approvalMode = "auto_edit",
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        var geminiExe = ResolveGeminiCliExecutable();
        if (string.IsNullOrWhiteSpace(geminiExe))
        {
            return new GeminiRelayActionResult(false, "未检测到本机 Gemini CLI（gemini）。");
        }

        GeminiRelayPacket? packet = null;
        try
        {
            packet = BuildAndWriteHandoffPacket(workspacePath, session, nextTaskInstruction, writeFile: true);
            var prompt = "请先阅读当前目录下的 HANDOFF.md（反重力额度耗尽后的任务交接快照），然后直接继续完成第 4 节的下一步任务，并更新 HANDOFF.md 底部的交回回执，最后简明汇报完成结果。";
            var encodedCommand = BuildGeminiCliEncodedPowerShellCommand(
                packet.WorkspacePath,
                geminiExe,
                approvalMode,
                model,
                promptFlag: "-p",
                promptText: prompt);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encodedCommand}",
                WorkingDirectory = packet.WorkspacePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new GeminiRelayActionResult(false, "无法启动 Gemini CLI 后台进程。", Packet: packet);
            }

            var stdOutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            var stdErrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stdout = (await stdOutTask.ConfigureAwait(false)).Trim();
            var stderr = (await stdErrTask.ConfigureAwait(false)).Trim();

            var combined = string.IsNullOrWhiteSpace(stderr)
                ? stdout
                : $"{stdout}\r\n\r\n[stderr]\r\n{stderr}";
            var ok = proc.ExitCode == 0;
            return new GeminiRelayActionResult(
                ok,
                ok ? "Gemini CLI 后台接力执行完成。" : $"Gemini CLI 退出码 {proc.ExitCode}。",
                OutputText: combined,
                Packet: packet);
        }
        catch (OperationCanceledException)
        {
            return new GeminiRelayActionResult(false, "Gemini CLI 后台接力已取消。", Packet: packet);
        }
        catch (Exception ex)
        {
            return new GeminiRelayActionResult(false, $"Gemini CLI 后台执行失败：{ex.Message}", Packet: packet);
        }
    }

    public static async Task<GeminiRelayActionResult> ExecuteGeminiApiRelayAsync(
        string workspacePath,
        AntigravitySessionSummary? session,
        string? nextTaskInstruction,
        string? apiKeyOverride = null,
        string model = "gemini-2.5-pro",
        CancellationToken cancellationToken = default)
    {
        var apiKey = !string.IsNullOrWhiteSpace(apiKeyOverride)
            ? apiKeyOverride.Trim()
            : Environment.GetEnvironmentVariable("GEMINI_API_KEY")
              ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new GeminiRelayActionResult(
                false,
                "未检测到 GEMINI_API_KEY。请在下方输入 Google AI Studio API Key 或设置系统环境变量 GEMINI_API_KEY。");
        }

        GeminiRelayPacket? packet = null;
        try
        {
            packet = BuildAndWriteHandoffPacket(workspacePath, session, nextTaskInstruction, writeFile: true);
            var safeModel = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-pro" : model.Trim();
            var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(safeModel)}:generateContent?key={Uri.EscapeDataString(apiKey)}";

            var reqBody = JsonSerializer.Serialize(new
            {
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = packet.ClipboardPrompt } }
                    }
                }
            });

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(reqBody, Encoding.UTF8, "application/json")
            };
            using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                return new GeminiRelayActionResult(
                    false,
                    $"Gemini API 请求失败 (HTTP {(int)resp.StatusCode})。",
                    OutputText: body.Length > 1000 ? body[..1000] : body,
                    Packet: packet);
            }

            var answer = ExtractGeminiApiResponseText(body);
            if (string.IsNullOrWhiteSpace(answer))
            {
                return new GeminiRelayActionResult(false, "Gemini API 未返回文本内容。", OutputText: body, Packet: packet);
            }

            // Append AI Studio relay receipt to HANDOFF.md so Antigravity can resume cleanly later.
            try
            {
                var receipt = $"\r\n\r\n---\r\n### Gemini API ({safeModel}) 接力输出 ({DateTime.Now:HH:mm:ss})\r\n\r\n{answer}\r\n";
                File.AppendAllText(packet.HandoffFilePath, receipt, new UTF8Encoding(false));
            }
            catch
            {
            }

            return new GeminiRelayActionResult(
                true,
                $"Gemini API ({safeModel}) 接力完成，结果已追加写入 HANDOFF.md。",
                OutputText: answer,
                Packet: packet);
        }
        catch (Exception ex)
        {
            return new GeminiRelayActionResult(false, $"Gemini API 接力异常：{ex.Message}", Packet: packet);
        }
    }

    internal static string? ExtractGeminiApiResponseText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var sb = new StringBuilder();
            foreach (var cand in cands.EnumerateArray())
            {
                if (!cand.TryGetProperty("content", out var content)
                    || !content.TryGetProperty("parts", out var parts)
                    || parts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    {
                        var t = textEl.GetString();
                        if (!string.IsNullOrWhiteSpace(t))
                        {
                            if (sb.Length > 0) sb.AppendLine();
                            sb.Append(t);
                        }
                    }
                }
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static (string? Branch, string? Status, string? DiffStat) InspectGitWorkspace(string workspacePath)
    {
        if (!Directory.Exists(workspacePath))
        {
            return (null, null, null);
        }

        var branch = RunShortGit(workspacePath, "rev-parse --abbrev-ref HEAD");
        if (string.IsNullOrWhiteSpace(branch))
        {
            return (null, null, null);
        }

        var status = RunShortGit(workspacePath, "status --short");
        var diffStat = RunShortGit(workspacePath, "diff --stat");
        return (
            branch.Trim(),
            LimitLines(status, 30),
            LimitLines(diffStat, 25));
    }

    private static string? RunShortGit(string workDir, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = args,
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return null;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var stdOutTask = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stdErrTask = p.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                p.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            var output = stdOutTask.GetAwaiter().GetResult();
            _ = stdErrTask.IsCompleted ? stdErrTask.Result : string.Empty;
            return p.ExitCode == 0 ? output.TrimEnd() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? LimitLines(string? text, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None);
        if (lines.Length <= maxLines) return text;
        return string.Join(Environment.NewLine, lines.Take(maxLines)) + $"{Environment.NewLine}... (+{lines.Length - maxLines} 行)";
    }

    private static string? ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static string ExtractUserRequestText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var startTag = "<USER_REQUEST>";
        var endTag = "</USER_REQUEST>";
        var start = raw.IndexOf(startTag, StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            start += startTag.Length;
            var end = raw.IndexOf(endTag, start, StringComparison.OrdinalIgnoreCase);
            var inner = end > start ? raw[start..end] : raw[start..];
            return inner.Trim();
        }

        return raw.Trim();
    }

    private static string CleanSummaryBlock(string text, int maxChars)
    {
        var trimmed = text.Trim();
        if (trimmed.Length <= maxChars) return trimmed;
        return trimmed[..maxChars].TrimEnd() + "…";
    }

    private static string TruncateSingleLine(string text, int maxChars)
    {
        var single = Regex.Replace(text.Trim(), @"\s+", " ");
        if (single.Length <= maxChars) return single;
        return single[..maxChars].TrimEnd() + "…";
    }

    private static void CollectWorkspacePathHints(string content, List<string> bucket)
    {
        if (bucket.Count >= 60)
        {
            return;
        }

        // Bound per-line regex scan length so multi-megabyte tool dumps cannot stall discovery.
        var scanSlice = content.Length > 65536 ? content[..65536] : content;
        try
        {
            foreach (Match m in FileUriRegex.Matches(scanSlice))
            {
                var raw = Uri.UnescapeDataString(m.Groups["path"].Value).Replace('/', '\\');
                if (!IsInternalGeminiPath(raw))
                {
                    bucket.Add(raw);
                    if (bucket.Count >= 60) return;
                }
            }

            foreach (Match m in WindowsPathRegex.Matches(scanSlice))
            {
                var raw = m.Groups["path"].Value.TrimEnd('\\', '.', ',', ';', ')', ']', '"', '\'');
                if (!IsInternalGeminiPath(raw))
                {
                    bucket.Add(raw);
                    if (bucket.Count >= 60) return;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
    }

    private static bool IsInternalGeminiPath(string path) =>
        path.Contains(@"\.gemini\", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase);

    private static string? PickMostLikelyWorkspace(List<string> candidates)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in candidates)
        {
            try
            {
                var dir = Directory.Exists(raw) ? raw : Path.GetDirectoryName(raw);
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                {
                    continue;
                }

                // Walk up to nearest .git root if inside a repository.
                var cur = dir;
                for (var depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(cur); depth++)
                {
                    if (Directory.Exists(Path.Combine(cur, ".git")))
                    {
                        dir = cur;
                        break;
                    }

                    cur = Path.GetDirectoryName(cur);
                }

                counts[dir] = counts.TryGetValue(dir, out var c) ? c + 1 : 1;
            }
            catch
            {
            }
        }

        // Prefer non-Temp directories whenever available; fall back to Temp if all candidates are under Temp.
        var nonTemp = counts
            .Where(kv => !kv.Key.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(kv => kv.Value)
            .Select(kv => kv.Key)
            .FirstOrDefault();

        return nonTemp ?? counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
    }

    private static string? ResolveExecutableInPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed)) continue;
            var full = Path.Combine(trimmed, exeName);
            if (File.Exists(full)) return full;
        }

        return null;
    }
}
