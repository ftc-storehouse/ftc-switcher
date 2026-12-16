using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record AntigravitySessionSummary(string ConversationId, string TranscriptPath, string Title, string? InferredWorkspace, string? LastModel, DateTime LastUpdatedUtc, IReadOnlyList<string> RecentUserRequests, IReadOnlyList<string> RecentAssistantReplies);
internal sealed record GeminiRelayPacket(string WorkspacePath, string HandoffFilePath, string MarkdownContent, string ClipboardPrompt, string? SourceConversationId, int EstimatedTokens, int RedactedSecretCount);
internal sealed record GeminiRelayActionResult(bool Success, string Message, string? OutputText = null, GeminiRelayPacket? Packet = null, int? SpawnedPid = null);

internal static class GeminiRelayService
{
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), UseProxy = true, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = TimeSpan.FromSeconds(90) };

    private static readonly Regex[] SecretPatterns =
    [
        new(@"AIza[0-9A-Za-z\-_]{30,}", RegexOptions.Compiled), new(@"sk-[A-Za-z0-9\-_]{16,}", RegexOptions.Compiled),
        new(@"gh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.Compiled), new(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.Compiled),
        new(@"GOCSPX-[A-Za-z0-9\-_]{16,}", RegexOptions.Compiled), new(@"1//[0-9A-Za-z\-_]{24,}", RegexOptions.Compiled),
        new(@"ya29\.[0-9A-Za-z\-_\.]{24,}", RegexOptions.Compiled), new(@"-----BEGIN [A-Z ]+ PRIVATE KEY-----[\s\S]*?-----END [A-Z ]+ PRIVATE KEY-----", RegexOptions.Compiled)
    ];

    private static readonly Regex WinPathRx = new(@"(?<path>[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n\s]+\\){1,8}[^\\/:*?""<>|\r\n\s]+)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private static readonly Regex FileUriRx = new(@"file:///(?<path>[A-Za-z]:/[^\s\)\]\""'<>#]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));

    public static string ResolveAntigravityBrainRoot(string? brainRootOverride = null) =>
        !string.IsNullOrWhiteSpace(brainRootOverride) ? brainRootOverride : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "brain");

    public static IReadOnlyList<AntigravitySessionSummary> DiscoverRecentAntigravitySessions(int maxCount = 12, string? brainRootOverride = null)
    {
        var root = ResolveAntigravityBrainRoot(brainRootOverride);
        if (!Directory.Exists(root)) return [];
        var cands = new List<(string Id, string Path, DateTime Utc)>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var cid = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(cid) || cid.Equals("tempmediaStorage", StringComparison.OrdinalIgnoreCase)) continue;
                var tr = Path.Combine(dir, ".system_generated", "logs", "transcript.jsonl");
                if (File.Exists(tr) && new FileInfo(tr) is { Length: > 0 } fi) cands.Add((cid, tr, fi.LastWriteTimeUtc));
            }
        }
        catch { return []; }
        return cands.OrderByDescending(c => c.Utc).Take(Math.Max(1, maxCount)).Select(c => ParseTranscriptSummary(c.Id, c.Path, c.Utc)).Where(s => s is not null).Cast<AntigravitySessionSummary>().ToList();
    }

    public static AntigravitySessionSummary? ParseTranscriptSummary(string conversationId, string transcriptPath, DateTime? updatedUtcOverride = null)
    {
        if (!File.Exists(transcriptPath)) return null;
        List<string> reqs = [], replies = [], paths = []; string? lastModel = null;
        try
        {
            using var fs = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    var (type, src, content, model) = (JsonRead.Str(r, "type"), JsonRead.Str(r, "source"), JsonRead.Str(r, "content"), JsonRead.Str(r, "model"));
                    if (!string.IsNullOrWhiteSpace(model)) lastModel = model;
                    if (!string.IsNullOrWhiteSpace(content) && paths.Count < 60) CollectPaths(content, paths);
                    if (string.Equals(type, "USER_INPUT", StringComparison.OrdinalIgnoreCase) || string.Equals(src, "USER_EXPLICIT", StringComparison.OrdinalIgnoreCase))
                    {
                        var c = ExtractUserReq(content);
                        if (!string.IsNullOrWhiteSpace(c)) reqs.Add(c);
                    }
                    else if (string.Equals(type, "PLANNER_RESPONSE", StringComparison.OrdinalIgnoreCase) && (JsonRead.Str(r, "response", "content") is { Length: > 0 } rt))
                        replies.Add(rt.Trim() is var tr && tr.Length <= 700 ? tr : tr[..700].TrimEnd() + "…");
                }
                catch { }
            }
        }
        catch { return null; }

        var title = reqs.Count > 0 ? TruncOneLine(reqs[0], 56) : $"会话 {conversationId[..Math.Min(8, conversationId.Length)]}";
        return new(conversationId, transcriptPath, title, PickWorkspace(paths), lastModel, updatedUtcOverride ?? File.GetLastWriteTimeUtc(transcriptPath), reqs.TakeLast(5).ToList(), replies.TakeLast(3).ToList());
    }

    public static (string RedactedText, int RedactedCount) RedactSecrets(string input)
    {
        if (string.IsNullOrEmpty(input)) return ("", 0);
        int total = 0; var cur = input;
        foreach (var rx in SecretPatterns) cur = rx.Replace(cur, _ => { total++; return "[REDACTED_SECRET]"; });
        return (cur, total);
    }

    public static GeminiRelayPacket BuildAndWriteHandoffPacket(string workspacePath, AntigravitySessionSummary? session, string? nextTaskInstruction, bool writeFile = true)
    {
        var ws = string.IsNullOrWhiteSpace(workspacePath) ? Environment.CurrentDirectory : Path.GetFullPath(workspacePath.Trim());
        var handoffPath = Path.Combine(ws, "HANDOFF.md");
        var (branch, status, diffStat) = InspectGit(ws);
        var sb = new StringBuilder();
        sb.AppendLine("# Antigravity -> Gemini 额度接力快照 (HANDOFF)").AppendLine()
          .AppendLine($"- 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}").AppendLine($"- 工作目录：`{ws}`");
        if (session is not null) sb.AppendLine($"- 来源反重力会话：`{session.ConversationId}`{(string.IsNullOrWhiteSpace(session.LastModel) ? "" : $"（原模型：`{session.LastModel}`）")}");
        if (!string.IsNullOrWhiteSpace(branch)) sb.AppendLine($"- Git 分支：`{branch}`");
        sb.AppendLine().AppendLine("## 1. 当前任务目标（来自反重力最近对话）");
        if (session is { RecentUserRequests.Count: > 0 }) for (var i = 0; i < session.RecentUserRequests.Count; i++) sb.AppendLine($"{i + 1}. {TruncOneLine(session.RecentUserRequests[i], 280)}");
        else sb.AppendLine("- （未检测到反重力历史会话记录，请直接查看下方工作区状态与下一步指令）");
        if (session is { RecentAssistantReplies.Count: > 0 }) sb.AppendLine().AppendLine("## 2. 反重力交接前已完成进度").AppendLine(session.RecentAssistantReplies[^1]);
        sb.AppendLine().AppendLine("## 3. 本地工作区当前改动");
        if (!string.IsNullOrWhiteSpace(status)) sb.AppendLine("```text").AppendLine(status).AppendLine("```"); else sb.AppendLine("- （工作区无未提交 Git 变更，或当前目录非 Git 仓库）");
        if (!string.IsNullOrWhiteSpace(diffStat)) sb.AppendLine("```text").AppendLine(diffStat).AppendLine("```");
        sb.AppendLine().AppendLine("## 4. 交给 Gemini 接力执行的下一步指令")
          .AppendLine(!string.IsNullOrWhiteSpace(nextTaskInstruction) ? nextTaskInstruction.Trim() : "请基于上述任务目标与当前工作区状态，直接继续完成尚未完成的编码、调试与验证步骤。完成后请更新本文件底部的「交回回执」，方便反重力额度恢复后无缝接回。")
          .AppendLine().AppendLine("## 5. 交回反重力回执（Gemini 完成后填写）").AppendLine("- 本次修改文件：").AppendLine("- 已跑测试与结果：").AppendLine("- 剩余待办（如有）：");

        var (redacted, cnt) = RedactSecrets(sb.ToString());
        if (writeFile) AtomicIo.WriteText(handoffPath, redacted);
        var clip = "我原本在 Google Antigravity 中执行开发任务，现在反重力额度暂时耗尽，请由你（Gemini）接力继续完成任务。\r\n下面是自动导出的当前项目上下文快照（已同步写入本地 HANDOFF.md，敏感密钥已自动脱敏）：\r\n\r\n" + redacted + "\r\n请先确认上下文与当前代码状态，然后直接继续执行「第 4 节」的任务。";
        return new(ws, handoffPath, redacted, clip, session?.ConversationId, Math.Max(1, redacted.Length / 3), cnt);
    }

    public static string BuildTakebackSummaryForAntigravity(string workspacePath)
    {
        var ws = string.IsNullOrWhiteSpace(workspacePath) ? Environment.CurrentDirectory : Path.GetFullPath(workspacePath.Trim());
        var hp = Path.Combine(ws, "HANDOFF.md");
        var (branch, status, diffStat) = InspectGit(ws);
        var sb = new StringBuilder();
        sb.AppendLine("反重力额度已恢复，现从 Gemini 接力端交回任务上下文，请接着继续执行：").AppendLine($"- 工作目录：`{ws}`");
        if (!string.IsNullOrWhiteSpace(branch)) sb.AppendLine($"- Git 分支：`{branch}`");
        if (!string.IsNullOrWhiteSpace(status)) sb.AppendLine().AppendLine("### 当前 Git 文件变更").AppendLine("```text").AppendLine(status).AppendLine("```");
        if (!string.IsNullOrWhiteSpace(diffStat)) sb.AppendLine("```text").AppendLine(diffStat).AppendLine("```");
        if (File.Exists(hp))
        {
            try
            {
                var h = AtomicIo.ReadTextShared(hp);
                if (h.Length > 3500) h = h[..3500] + "\r\n...(已截断，完整内容见 HANDOFF.md)";
                sb.AppendLine().AppendLine("### HANDOFF.md 接力记录").AppendLine(h);
            }
            catch { }
        }
        return RedactSecrets(sb.ToString()).RedactedText;
    }

    public static string? ResolveGeminiCliExecutable()
    {
        var names = new[] { "gemini.cmd", "gemini.exe", "gemini.bat", "gemini.ps1" };
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"')).Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        foreach (var d in dirs)
            if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                foreach (var n in names) if (File.Exists(Path.Combine(d, n))) return Path.Combine(d, n);
        return null;
    }

    public static string? ResolveCloudflaredExecutable()
    {
        var fromPath = FindInPath("cloudflared.exe");
        if (!string.IsNullOrWhiteSpace(fromPath)) return fromPath;
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "cloudflared", "cloudflared.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "cloudflared", "cloudflared.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "cloudflared.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "shims", "cloudflared.exe")
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;
        return null;
    }

    public static GeminiRelayActionResult LaunchGeminiCliInteractiveRelay(string workspacePath, AntigravitySessionSummary? session, string? nextTaskInstruction, string approvalMode = "auto_edit", string? model = null)
    {
        var exe = ResolveGeminiCliExecutable();
        if (string.IsNullOrWhiteSpace(exe)) return new(false, "未检测到本机 Gemini CLI（gemini）。请先安装：npm install -g @google/gemini-cli，或改用「Gemini 网页版接力」/「Gemini API 接力」。");
        GeminiRelayPacket? pkt = null;
        try
        {
            pkt = BuildAndWriteHandoffPacket(workspacePath, session, nextTaskInstruction, true);
            var mode = approvalMode is "default" or "auto_edit" or "yolo" or "plan" ? approvalMode : "auto_edit";
            const string prompt = "请先阅读当前目录下的 HANDOFF.md（反重力额度耗尽后的任务交接快照），确认当前进度与未完成项后，直接继续执行其中的下一步任务。完成后更新 HANDOFF.md 底部的交回回执。";
            var wt = FindInPath("wt.exe");
            Process? proc;
            try { proc = Process.Start(BuildInteractiveGeminiCliStartInfo(pkt.WorkspacePath, exe, mode, model, prompt, wt)); }
            catch when (!string.IsNullOrWhiteSpace(wt)) { proc = Process.Start(BuildInteractiveGeminiCliStartInfo(pkt.WorkspacePath, exe, mode, model, prompt, null)); }
            return new(true, $"已生成 HANDOFF.md 并启动 Gemini CLI 交互接力（审批模式：{mode}）。", Packet: pkt, SpawnedPid: proc?.Id);
        }
        catch (Exception ex) { return new(false, $"启动 Gemini CLI 失败：{ex.Message}", Packet: pkt); }
    }

    internal static ProcessStartInfo BuildInteractiveGeminiCliStartInfo(string ws, string exe, string mode, string? model, string prompt, string? wt)
    {
        var enc = BuildGeminiCliEncodedPowerShellCommand(ws, exe, mode, model, "-i", prompt);
        return !string.IsNullOrWhiteSpace(wt)
            ? new() { FileName = wt, Arguments = $"-d \"{ws}\" -- powershell.exe -NoExit -EncodedCommand {enc}", UseShellExecute = true }
            : new() { FileName = "powershell.exe", Arguments = $"-NoExit -EncodedCommand {enc}", WorkingDirectory = ws, UseShellExecute = true };
    }

    internal static string BuildGeminiCliEncodedPowerShellCommand(string ws, string exe, string mode, string? model, string flag, string prompt)
    {
        var m = mode is "default" or "auto_edit" or "yolo" or "plan" ? mode : "auto_edit";
        var mArg = string.IsNullOrWhiteSpace(model) ? "" : $" -m '{model.Trim().Replace("'", "''")}'";
        var script = $"[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)\r\n[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\r\nSet-Location -LiteralPath '{ws.Replace("'", "''")}'\r\n& '{exe.Replace("'", "''")}' --approval-mode {m}{mArg} {flag} '{prompt.Replace("'", "''")}'";
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }

    public static async Task<GeminiRelayActionResult> RunGeminiCliHeadlessRelayAsync(string workspacePath, AntigravitySessionSummary? session, string? nextTaskInstruction, string approvalMode = "auto_edit", string? model = null, CancellationToken cancellationToken = default)
    {
        var exe = ResolveGeminiCliExecutable();
        if (string.IsNullOrWhiteSpace(exe)) return new(false, "未检测到本机 Gemini CLI（gemini）。");
        GeminiRelayPacket? pkt = null;
        try
        {
            pkt = BuildAndWriteHandoffPacket(workspacePath, session, nextTaskInstruction, true);
            var enc = BuildGeminiCliEncodedPowerShellCommand(pkt.WorkspacePath, exe, approvalMode, model, "-p", "请先阅读当前目录下的 HANDOFF.md（反重力额度耗尽后的任务交接快照），然后直接继续完成第 4 节的下一步任务，并更新 HANDOFF.md 底部的交回回执，最后简明汇报完成结果。");
            var psi = new ProcessStartInfo { FileName = "powershell.exe", Arguments = $"-NoProfile -NonInteractive -EncodedCommand {enc}", WorkingDirectory = pkt.WorkspacePath, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true };
            using var proc = Process.Start(psi);
            if (proc is null) return new(false, "无法启动 Gemini CLI 后台进程。", Packet: pkt);
            var (soT, seT) = (proc.StandardOutput.ReadToEndAsync(cancellationToken), proc.StandardError.ReadToEndAsync(cancellationToken));
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var (so, se) = ((await soT.ConfigureAwait(false)).Trim(), (await seT.ConfigureAwait(false)).Trim());
            var ok = proc.ExitCode == 0;
            return new(ok, ok ? "Gemini CLI 后台接力执行完成。" : $"Gemini CLI 退出码 {proc.ExitCode}。", string.IsNullOrWhiteSpace(se) ? so : $"{so}\r\n\r\n[stderr]\r\n{se}", pkt);
        }
        catch (OperationCanceledException) { return new(false, "Gemini CLI 后台接力已取消。", Packet: pkt); }
        catch (Exception ex) { return new(false, $"Gemini CLI 后台执行失败：{ex.Message}", Packet: pkt); }
    }

    public static async Task<GeminiRelayActionResult> ExecuteGeminiApiRelayAsync(string workspacePath, AntigravitySessionSummary? session, string? nextTaskInstruction, string? apiKeyOverride = null, string model = "gemini-2.5-pro", CancellationToken cancellationToken = default)
    {
        var key = !string.IsNullOrWhiteSpace(apiKeyOverride) ? apiKeyOverride.Trim() : Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");
        if (string.IsNullOrWhiteSpace(key)) return new(false, "未检测到 GEMINI_API_KEY。请在下方输入 Google AI Studio API Key 或设置系统环境变量 GEMINI_API_KEY。");
        GeminiRelayPacket? pkt = null;
        try
        {
            pkt = BuildAndWriteHandoffPacket(workspacePath, session, nextTaskInstruction, true);
            var sm = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-pro" : model.Trim();
            var bodyJson = JsonSerializer.Serialize(new { contents = new[] { new { role = "user", parts = new[] { new { text = pkt.ClipboardPrompt } } } } });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(sm)}:generateContent?key={Uri.EscapeDataString(key)}") { Content = new StringContent(bodyJson, Encoding.UTF8, "application/json") };
            using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new(false, $"Gemini API 请求失败 (HTTP {(int)resp.StatusCode})。", body.Length > 1000 ? body[..1000] : body, pkt);
            var ans = ExtractGeminiApiResponseText(body);
            if (string.IsNullOrWhiteSpace(ans)) return new(false, "Gemini API 未返回文本内容。", body, pkt);
            try { File.AppendAllText(pkt.HandoffFilePath, $"\r\n\r\n---\r\n### Gemini API ({sm}) 接力输出 ({DateTime.Now:HH:mm:ss})\r\n\r\n{ans}\r\n", AtomicIo.Utf8NoBom); } catch { }
            return new(true, $"Gemini API ({sm}) 接力完成，结果已追加写入 HANDOFF.md。", ans, pkt);
        }
        catch (Exception ex) { return new(false, $"Gemini API 接力异常：{ex.Message}", Packet: pkt); }
    }

    internal static string? ExtractGeminiApiResponseText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("candidates", out var cs) || cs.ValueKind != JsonValueKind.Array) return null;
            var sb = new StringBuilder();
            foreach (var c in cs.EnumerateArray())
                if (c.TryGetProperty("content", out var co) && co.TryGetProperty("parts", out var ps) && ps.ValueKind == JsonValueKind.Array)
                    foreach (var p in ps.EnumerateArray())
                        if (JsonRead.Str(p, "text") is { } t) { if (sb.Length > 0) sb.AppendLine(); sb.Append(t); }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch { return null; }
    }

    private static (string? B, string? S, string? D) InspectGit(string ws)
    {
        if (!Directory.Exists(ws) || RunGit(ws, "rev-parse --abbrev-ref HEAD") is not { Length: > 0 } br) return (null, null, null);
        return (br.Trim(), LimitLines(RunGit(ws, "status --short"), 30), LimitLines(RunGit(ws, "diff --stat"), 25));
    }

    private static string? RunGit(string dir, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo { FileName = "git", Arguments = args, WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true });
            if (p is null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var so = p.StandardOutput.ReadToEndAsync(cts.Token); var se = p.StandardError.ReadToEndAsync(cts.Token);
            try { p.WaitForExitAsync(cts.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
            return p.ExitCode == 0 ? so.GetAwaiter().GetResult().TrimEnd() : null;
        }
        catch { return null; }
    }

    private static string? LimitLines(string? t, int max)
    {
        if (string.IsNullOrWhiteSpace(t)) return null;
        var l = t.Split(["\r\n", "\n"], StringSplitOptions.None);
        return l.Length <= max ? t : string.Join(Environment.NewLine, l.Take(max)) + $"{Environment.NewLine}... (+{l.Length - max} 行)";
    }

    private static string ExtractUserReq(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.IndexOf("<USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
        if (s < 0) return raw.Trim();
        s += 14; var e = raw.IndexOf("</USER_REQUEST>", s, StringComparison.OrdinalIgnoreCase);
        return (e > s ? raw[s..e] : raw[s..]).Trim();
    }

    private static string TruncOneLine(string t, int max) { var s = Regex.Replace(t.Trim(), @"\s+", " "); return s.Length <= max ? s : s[..max].TrimEnd() + "…"; }

    private static void CollectPaths(string content, List<string> bucket)
    {
        if (bucket.Count >= 60) return;
        var slice = content.Length > 65536 ? content[..65536] : content;
        static bool Internal(string p) => p.Contains(@"\.gemini\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase);
        try
        {
            foreach (Match m in FileUriRx.Matches(slice)) { var r = Uri.UnescapeDataString(m.Groups["path"].Value).Replace('/', '\\'); if (!Internal(r)) { bucket.Add(r); if (bucket.Count >= 60) return; } }
            foreach (Match m in WinPathRx.Matches(slice)) { var r = m.Groups["path"].Value.TrimEnd('\\', '.', ',', ';', ')', ']', '"', '\''); if (!Internal(r)) { bucket.Add(r); if (bucket.Count >= 60) return; } }
        }
        catch (RegexMatchTimeoutException) { }
    }

    private static string? PickWorkspace(List<string> cands)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in cands)
        {
            try
            {
                var dir = Directory.Exists(raw) ? raw : Path.GetDirectoryName(raw);
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                for (var (cur, d) = (dir, 0); d < 6 && !string.IsNullOrWhiteSpace(cur); cur = Path.GetDirectoryName(cur), d++)
                    if (Directory.Exists(Path.Combine(cur, ".git"))) { dir = cur; break; }
                counts[dir] = counts.TryGetValue(dir, out var c) ? c + 1 : 1;
            }
            catch { }
        }
        return counts.Where(kv => !kv.Key.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase)).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault()
            ?? counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
    }

    private static string? FindInPath(string exe) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0).Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists);
}
