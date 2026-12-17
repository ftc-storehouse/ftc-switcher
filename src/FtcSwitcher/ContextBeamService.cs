using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal enum ContextBeamTarget
{
    UniversalClipboard = 0,
    Codex = 1,
    Antigravity = 2,
    GeminiCli = 3,
    ClaudeCode = 4
}

internal sealed record UniversalSessionSummary(
    string SourceTool,
    string SessionId,
    string TranscriptPath,
    string Title,
    string? InferredWorkspace,
    string? LastModel,
    DateTime LastUpdatedUtc,
    IReadOnlyList<string> RecentUserRequests,
    IReadOnlyList<string> RecentAssistantConclusions);

internal sealed record ContextBeamPacket(
    string WorkspacePath,
    string HandoffFilePath,
    string TargetLabel,
    string MarkdownContent,
    string ClipboardPrompt,
    string? SourceSessionId,
    int EstimatedTokens,
    int RedactedSecretCount);

/// <summary>
/// Universal Cross-AI Context Beam ("全平台 Context Beam 跨 AI 一键交接棒"):
/// discovers recent Codex + Antigravity sessions, extracts high-signal conclusions + git diff + pending TODOs,
/// scrubs all secrets/tokens/passwords, builds a high-density handoff prompt, and launches
/// Codex / Antigravity / Gemini CLI / Claude Code seamlessly.
/// </summary>
internal static class ContextBeamService
{
    private static readonly Regex[] ExtraSecretPatterns =
    [
        new(@"sk-ant-[A-Za-z0-9\-_]{16,}", RegexOptions.None, TimeSpan.FromMilliseconds(200)),
        new(@"AKIA[0-9A-Z]{16}", RegexOptions.None, TimeSpan.FromMilliseconds(200)),
        new(@"Bearer\s+[A-Za-z0-9\-_\.=]{20,}", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)),
        new(@"eyJ[A-Za-z0-9\-_]{12,}\.[A-Za-z0-9\-_]{12,}\.[A-Za-z0-9\-_]{12,}", RegexOptions.None, TimeSpan.FromMilliseconds(200)),
        new(@"(?i)(password|passwd|api[_-]?key|access[_-]?token|refresh[_-]?token|client[_-]?secret|secret[_-]?key)\s*[:=]\s*[""']?([^\s""'`,;]{8,})[""']?", RegexOptions.None, TimeSpan.FromMilliseconds(200))
    ];

    public static (string RedactedText, int RedactedCount) RedactAllSecrets(string input)
    {
        if (string.IsNullOrEmpty(input)) return (string.Empty, 0);
        var (cur, total) = GeminiRelayService.RedactSecrets(input);
        foreach (var rx in ExtraSecretPatterns)
        {
            cur = rx.Replace(cur, m =>
            {
                total++;
                return m.Groups.Count >= 3 ? $"{m.Groups[1].Value}=[REDACTED_SECRET]" : "[REDACTED_SECRET]";
            });
        }
        return (cur, total);
    }

    public static IReadOnlyList<UniversalSessionSummary> DiscoverRecentAllSessions(
        int maxCount = 14,
        string? codexHomeOverride = null,
        string? antigravityBrainRootOverride = null)
    {
        var list = new List<UniversalSessionSummary>();

        // 1. Antigravity recent sessions
        foreach (var ag in GeminiRelayService.DiscoverRecentAntigravitySessions(Math.Max(6, maxCount), antigravityBrainRootOverride))
        {
            list.Add(new UniversalSessionSummary(
                "Antigravity", ag.ConversationId, ag.TranscriptPath, ag.Title,
                ag.InferredWorkspace, ag.LastModel, ag.LastUpdatedUtc,
                ag.RecentUserRequests, ag.RecentAssistantReplies));
        }

        // 2. Codex recent rollout sessions
        foreach (var cx in DiscoverRecentCodexSessions(Math.Max(6, maxCount), codexHomeOverride))
            list.Add(cx);

        return list.OrderByDescending(s => s.LastUpdatedUtc).Take(Math.Max(1, maxCount)).ToList();
    }

    private static IReadOnlyList<UniversalSessionSummary> DiscoverRecentCodexSessions(int maxCount, string? codexHomeOverride)
    {
        var root = Path.Combine(CodexConfigService.ResolveCodexHome(codexHomeOverride), "sessions");
        if (!Directory.Exists(root)) return [];

        var files = new List<(string Path, DateTime Utc)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length > 0) files.Add((f, fi.LastWriteTimeUtc));
                }
                catch { }
            }
        }
        catch { return []; }

        var results = new List<UniversalSessionSummary>();
        foreach (var (path, utc) in files.OrderByDescending(x => x.Utc).Take(Math.Max(1, maxCount)))
        {
            var parsed = ParseCodexRolloutSummary(path, utc);
            if (parsed is not null) results.Add(parsed);
        }
        return results;
    }

    private static UniversalSessionSummary? ParseCodexRolloutSummary(string path, DateTime updatedUtc)
    {
        List<string> reqs = [], replies = [];
        string? cwd = null, model = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string? line;
            int lineCount = 0;
            while ((line = sr.ReadLine()) is not null && ++lineCount <= 4000)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    var type = JsonRead.Str(r, "type");
                    if (string.Equals(type, "session_meta", StringComparison.OrdinalIgnoreCase) && r.TryGetProperty("payload", out var meta))
                    {
                        cwd ??= JsonRead.Str(meta, "cwd");
                    }
                    else if (string.Equals(type, "turn_context", StringComparison.OrdinalIgnoreCase) && r.TryGetProperty("payload", out var tc))
                    {
                        cwd ??= JsonRead.Str(tc, "cwd");
                        var m = JsonRead.Str(tc, "model");
                        if (!string.IsNullOrWhiteSpace(m)) model = m;
                    }
                    else if (string.Equals(type, "response_item", StringComparison.OrdinalIgnoreCase) && r.TryGetProperty("payload", out var p))
                    {
                        var role = JsonRead.Str(p, "role");
                        var text = ExtractCodexMessageText(p);
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!text.StartsWith("# AGENTS.md", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("<environment_context>", StringComparison.OrdinalIgnoreCase))
                                reqs.Add(TruncOneLine(text, 260));
                        }
                        else if (string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
                        {
                            replies.Add(text.Length <= 650 ? text : text[..650].TrimEnd() + "…");
                        }
                    }
                }
                catch { }
            }
        }
        catch { return null; }

        var id = Path.GetFileNameWithoutExtension(path);
        var title = reqs.Count > 0 ? TruncOneLine(reqs[0], 54) : $"Codex 会话 {id[..Math.Min(10, id.Length)]}";
        return new UniversalSessionSummary(
            "Codex", id, path, title,
            !string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd) ? cwd : null,
            model, updatedUtc,
            reqs.TakeLast(5).ToList(),
            replies.TakeLast(3).ToList());
    }

    private static string ExtractCodexMessageText(JsonElement payload)
    {
        if (!payload.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return string.Empty;
        var sb = new StringBuilder();
        foreach (var item in content.EnumerateArray())
        {
            var t = JsonRead.Str(item, "text");
            if (!string.IsNullOrWhiteSpace(t))
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(t.Trim());
            }
        }
        return sb.ToString().Trim();
    }

    public static ContextBeamPacket BuildContextBeamPacket(
        string workspacePath,
        UniversalSessionSummary? session,
        string? nextTaskInstruction,
        ContextBeamTarget target,
        bool writeHandoffFile = true)
    {
        var ws = string.IsNullOrWhiteSpace(workspacePath) ? Environment.CurrentDirectory : Path.GetFullPath(workspacePath.Trim());
        var handoffPath = Path.Combine(ws, "HANDOFF.md");
        var (branch, status, diffStat, diffExcerpt) = InspectGitWithDiffExcerpt(ws);
        var targetLabel = GetTargetDisplayName(target);
        var srcLabel = session?.SourceTool ?? "当前本地工作区";

        var sb = new StringBuilder();
        sb.AppendLine($"# Context Beam 跨 AI 工具标准交接快照 ({srcLabel} -> {targetLabel})").AppendLine()
          .AppendLine($"- 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}")
          .AppendLine($"- 工作目录：`{ws}`");
        if (session is not null)
            sb.AppendLine($"- 来源端：{session.SourceTool}（会话 `{session.SessionId}`{(string.IsNullOrWhiteSpace(session.LastModel) ? "" : $" · 模型 `{session.LastModel}`")}）");
        if (!string.IsNullOrWhiteSpace(branch))
            sb.AppendLine($"- Git 分支：`{branch}`");

        sb.AppendLine().AppendLine("## 1. 核心目标与最近需求");
        if (session is { RecentUserRequests.Count: > 0 })
        {
            for (int i = 0; i < session.RecentUserRequests.Count; i++)
                sb.AppendLine($"{i + 1}. {TruncOneLine(session.RecentUserRequests[i], 280)}");
        }
        else
        {
            sb.AppendLine("- （未绑定历史会话，请基于下方 Git 改动与待办直接接手开发）");
        }

        if (session is { RecentAssistantConclusions.Count: > 0 })
        {
            sb.AppendLine().AppendLine("## 2. 上一端核心结论与已完成进度");
            sb.AppendLine(session.RecentAssistantConclusions[^1]);
        }

        sb.AppendLine().AppendLine("## 3. 工作区未提交变更与关键 Diff 摘要");
        if (!string.IsNullOrWhiteSpace(status))
            sb.AppendLine("```text").AppendLine(status).AppendLine("```");
        else
            sb.AppendLine("- （当前无未提交 Git 改动或非 Git 仓库）");

        if (!string.IsNullOrWhiteSpace(diffStat))
            sb.AppendLine("```text").AppendLine(diffStat).AppendLine("```");

        if (!string.IsNullOrWhiteSpace(diffExcerpt))
            sb.AppendLine("```diff").AppendLine(diffExcerpt).AppendLine("```");

        sb.AppendLine().AppendLine("## 4. 待办步骤与下一步执行指令");
        sb.AppendLine(!string.IsNullOrWhiteSpace(nextTaskInstruction)
            ? nextTaskInstruction.Trim()
            : "请快速确认上述上下文与当前工作区 diff，直接继续完成尚未结束的编码、调试与测试验证，完成后更新本文件底部的「交回回执」。");

        sb.AppendLine().AppendLine("## 5. 完成后交回回执")
          .AppendLine("- 修改的文件：")
          .AppendLine("- 验证命令与结果：")
          .AppendLine("- 遗留风险 / 下一步：");

        var (redacted, count) = RedactAllSecrets(sb.ToString());
        if (writeHandoffFile) AtomicIo.WriteText(handoffPath, redacted);

        var clip = $"[FTC Context Beam · 从 {srcLabel} 交接至 {targetLabel}]\r\n" +
                   $"所有密钥/Token/密码已自动脱敏（共脱敏 {count} 处），完整快照已同步写入 `{handoffPath}`。\r\n\r\n" +
                   redacted +
                   "\r\n请先确认当前代码与进度，直接接着执行「第 4 节」待办步骤，无需重复已完成的工作。";

        return new ContextBeamPacket(ws, handoffPath, targetLabel, redacted, clip, session?.SessionId, Math.Max(1, redacted.Length / 3), count);
    }

    public static GeminiRelayActionResult LaunchTargetWithContextBeam(
        ContextBeamTarget target,
        string workspacePath,
        UniversalSessionSummary? session,
        string? nextTaskInstruction,
        string geminiApprovalMode = "auto_edit",
        string? geminiModel = null)
    {
        var pkt = BuildContextBeamPacket(workspacePath, session, nextTaskInstruction, target, writeHandoffFile: true);
        const string handoffPrompt = "请先阅读当前目录下的 HANDOFF.md（Context Beam 跨 AI 交接快照），确认当前进度与改动后，直接继续完成第 4 节的待办步骤。";

        try
        {
            switch (target)
            {
                case ContextBeamTarget.UniversalClipboard:
                    return new GeminiRelayActionResult(true, $"已生成 HANDOFF.md 并准备通用交接 Prompt（~{pkt.EstimatedTokens} tokens，已脱敏 {pkt.RedactedSecretCount} 处）。", pkt.ClipboardPrompt);

                case ContextBeamTarget.GeminiCli:
                {
                    var agSession = session is null ? null : new AntigravitySessionSummary(session.SessionId, session.TranscriptPath, session.Title, session.InferredWorkspace, session.LastModel, session.LastUpdatedUtc, session.RecentUserRequests, session.RecentAssistantConclusions);
                    return GeminiRelayService.LaunchGeminiCliInteractiveRelay(pkt.WorkspacePath, agSession, nextTaskInstruction, geminiApprovalMode, geminiModel);
                }

                case ContextBeamTarget.Codex:
                {
                    var codexExe = ResolveCliExecutable(["codex.cmd", "codex.exe", "codex.bat", "codex.ps1"]);
                    if (!string.IsNullOrWhiteSpace(codexExe))
                    {
                        var pid = LaunchTerminalCli(pkt.WorkspacePath, codexExe, handoffPrompt);
                        return new GeminiRelayActionResult(true, $"已写入 HANDOFF.md 并拉起 Codex CLI 终端续写（PID {pid}），交接 Prompt 已同步准备好。", pkt.ClipboardPrompt, SpawnedPid: pid);
                    }
                    var desktop = CodexDesktopController.RestartOrLaunchCodexDesktopAsync(launchWhenNotRunning: true).GetAwaiter().GetResult();
                    return new GeminiRelayActionResult(desktop.Launched, desktop.Launched ? "已写入 HANDOFF.md 并拉起 Codex 桌面端，直接 Ctrl+V 粘贴交接 Prompt 即可续写！" : $"未找到本机 codex CLI 或桌面端（HANDOFF.md 与交接 Prompt 已生成）。", pkt.ClipboardPrompt);
                }

                case ContextBeamTarget.ClaudeCode:
                {
                    var claudeExe = ResolveCliExecutable(["claude.exe", "claude.cmd", "claude.bat", "claude.ps1"]);
                    if (string.IsNullOrWhiteSpace(claudeExe))
                        return new GeminiRelayActionResult(false, "未检测到本机 Claude Code CLI（claude），但已生成 HANDOFF.md 与脱敏交接 Prompt，可手动粘贴使用。", pkt.ClipboardPrompt);
                    var pid = LaunchTerminalCli(pkt.WorkspacePath, claudeExe, handoffPrompt);
                    return new GeminiRelayActionResult(true, $"已写入 HANDOFF.md 并拉起 Claude Code 终端无缝续写（PID {pid}）。", pkt.ClipboardPrompt, SpawnedPid: pid);
                }

                case ContextBeamTarget.Antigravity:
                {
                    var ag = AntigravityDesktopController.RestartOrLaunchManualAsync(launchWhenNotRunning: true).GetAwaiter().GetResult();
                    return new GeminiRelayActionResult(true, $"已写入 HANDOFF.md 并准备反重力接力包（{ag.Message}），直接 Ctrl+V 粘贴即可无缝接续！", pkt.ClipboardPrompt);
                }

                default:
                    return new GeminiRelayActionResult(true, "已生成 HANDOFF.md。", pkt.ClipboardPrompt);
            }
        }
        catch (Exception ex)
        {
            return new GeminiRelayActionResult(false, $"拉起 {pkt.TargetLabel} 失败：{ex.Message}（HANDOFF.md 已保存）", pkt.ClipboardPrompt);
        }
    }

    public static string? ResolveCliExecutable(string[] names)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"'))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));

        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) continue;
            foreach (var n in names)
            {
                var p = Path.Combine(d, n);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    private static int? LaunchTerminalCli(string workspacePath, string cliExe, string prompt)
    {
        var script = $"[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)\r\n" +
                     $"[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\r\n" +
                     $"Set-Location -LiteralPath '{workspacePath.Replace("'", "''")}'\r\n" +
                     $"& '{cliExe.Replace("'", "''")}' '{prompt.Replace("'", "''")}'";
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var wt = ResolveCliExecutable(["wt.exe"]);
        ProcessStartInfo psi = !string.IsNullOrWhiteSpace(wt)
            ? new() { FileName = wt, Arguments = $"-d \"{workspacePath}\" -- powershell.exe -NoExit -EncodedCommand {enc}", UseShellExecute = true }
            : new() { FileName = "powershell.exe", Arguments = $"-NoExit -EncodedCommand {enc}", WorkingDirectory = workspacePath, UseShellExecute = true };
        var proc = Process.Start(psi);
        return proc?.Id;
    }

    public static string GetTargetDisplayName(ContextBeamTarget target) => target switch
    {
        ContextBeamTarget.Codex => "Codex",
        ContextBeamTarget.Antigravity => "Antigravity",
        ContextBeamTarget.GeminiCli => "Gemini CLI",
        ContextBeamTarget.ClaudeCode => "Claude Code",
        _ => "通用 AI 剪贴板"
    };

    private static (string Branch, string Status, string DiffStat, string DiffExcerpt) InspectGitWithDiffExcerpt(string ws)
    {
        if (!Directory.Exists(ws)) return ("", "", "", "");
        static string RunGit(string dir, string args, int maxLen)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = args,
                    WorkingDirectory = dir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p is null) return "";
                var t = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(2500)) { try { p.Kill(); } catch { } return ""; }
                var s = t.GetAwaiter().GetResult().Trim();
                return s.Length <= maxLen ? s : s[..maxLen] + "\r\n...(已按高密度限制截断，完整变更请直接查看工作区)";
            }
            catch { return ""; }
        }

        var branch = RunGit(ws, "rev-parse --abbrev-ref HEAD", 120);
        if (string.IsNullOrWhiteSpace(branch)) return ("", "", "", "");
        var status = RunGit(ws, "status --short", 1500);
        var diffStat = RunGit(ws, "diff --stat", 1200);
        var diffExcerpt = RunGit(ws, "diff --unified=1 --no-color", 2200);
        return (branch, status, diffStat, diffExcerpt);
    }

    private static string TruncOneLine(string s, int max)
    {
        var one = Regex.Replace(s ?? "", @"\s+", " ").Trim();
        return one.Length <= max ? one : one[..Math.Max(1, max - 1)] + "…";
    }
}
