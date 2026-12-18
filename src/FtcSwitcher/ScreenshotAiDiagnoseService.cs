using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal enum ScreenshotContentKind
{
    ErrorOrStackTrace = 0,
    TerminalOrLog = 1,
    TechnicalDoc = 2,
    GeneralText = 3
}

internal sealed record ScreenshotAiDiagnoseResult(
    bool UsedLiveAi,
    string ProviderLabel,
    ScreenshotContentKind Kind,
    string KindLabel,
    string DiagnosisMarkdown,
    string ReadyPromptForAi,
    string? ExtractedCommand);

/// <summary>
/// Instant AI diagnosis engine for OCR screenshots ("截图即诊 · ⚡ AI 速解"):
/// classifies error stacks / logs / docs, builds a redacted precision troubleshooting prompt,
/// invokes Gemini API / local AI CLI if available, and always provides instant structured hints + 1-click prompt copy.
/// </summary>
internal static class ScreenshotAiDiagnoseService
{
    private static readonly Lazy<HttpClient> SharedHttp = new(() => new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(8),
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(35) });

    private static readonly Regex ErrorPattern = new(
        @"(Exception|Error:|ERR!|FATAL|Traceback|NullReference|InvalidOperation|CS\d{4}|TS\d{4}|HTTP\s+[45]\d\d|exit code\s+[1-9]|Cannot find|Permission denied|EACCES|ENOENT|ECONNREFUSED|stack trace|Unhandled|failed with|崩溃|报错|异常)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    private static readonly Regex TerminalPattern = new(
        @"(^\s*[$>#]\s|npm\s|pnpm\s|dotnet\s|git\s|docker\s|python\s|pip\s|cargo\s|kubectl\s|\[INFO\]|\[WARN\]|\[ERROR\]|PS\s+[A-Z]:\\)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    public static event Action<Point>? ErrorDiagnosedForBugSlash;

    internal static void NotifyErrorDiagnosed(Point screenCenter)
    {
        try { ErrorDiagnosedForBugSlash?.Invoke(screenCenter); } catch { }
    }

    public static (ScreenshotContentKind Kind, string Label) ClassifyText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (ScreenshotContentKind.GeneralText, "屏幕文本速览");
        if (ErrorPattern.IsMatch(text)) return (ScreenshotContentKind.ErrorOrStackTrace, "报错堆栈速诊");
        if (TerminalPattern.IsMatch(text)) return (ScreenshotContentKind.TerminalOrLog, "终端日志排查");
        int asciiLetters = text.Count(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'));
        if (asciiLetters >= 24 && asciiLetters / (double)Math.Max(1, text.Length) >= 0.45)
            return (ScreenshotContentKind.TechnicalDoc, "英文技术文档精解");
        return (ScreenshotContentKind.GeneralText, "屏幕内容速解");
    }

    public static string BuildPrecisionPrompt(string rawOcrText, string? translatedText = null)
    {
        var (cleanRaw, redacted) = ContextBeamService.RedactAllSecrets(rawOcrText.Trim());
        var (kind, label) = ClassifyText(cleanRaw);
        var sb = new StringBuilder();
        sb.AppendLine($"请帮我快速诊断以下屏幕截图 OCR 识别出的内容（类型：{label}）：");
        sb.AppendLine();
        sb.AppendLine("```text");
        sb.AppendLine(cleanRaw.Length <= 3500 ? cleanRaw : cleanRaw[..3500] + "\n...(已截断)");
        sb.AppendLine("```");
        if (!string.IsNullOrWhiteSpace(translatedText) && !string.Equals(translatedText.Trim(), cleanRaw, StringComparison.Ordinal))
        {
            sb.AppendLine();
            sb.AppendLine("参考译文：");
            sb.AppendLine(translatedText.Trim().Length <= 1200 ? translatedText.Trim() : translatedText.Trim()[..1200] + "…");
        }
        sb.AppendLine();
        if (kind is ScreenshotContentKind.ErrorOrStackTrace or ScreenshotContentKind.TerminalOrLog)
        {
            sb.AppendLine("请用极简中文直接输出：");
            sb.AppendLine("1. **一句话人话原因**（真正根因是什么）；");
            sb.AppendLine("2. **直接可执行的修复命令或修改步骤**（给出完整命令或代码片段）；");
            sb.AppendLine("3. **避坑提醒**（如有）。");
        }
        else
        {
            sb.AppendLine("请用通俗简洁的中文总结核心含义、关键参数/要点，以及我下一步最该做什么。");
        }
        if (redacted > 0) sb.AppendLine($"（注：FTC Switcher 已自动脱敏 {redacted} 处疑似密钥/Token）");
        return sb.ToString().Trim();
    }

    public static async Task<ScreenshotAiDiagnoseResult> DiagnoseAsync(
        string rawOcrText,
        string? translatedText,
        CancellationToken ct = default)
    {
        var (kind, kindLabel) = ClassifyText(rawOcrText);
        var prompt = BuildPrecisionPrompt(rawOcrText, translatedText);

        // 1. Fast path: Gemini API key if present in environment (2-4s latency)
        var geminiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");
        if (!string.IsNullOrWhiteSpace(geminiKey))
        {
            var apiAns = await TryQueryGeminiFlashAsync(geminiKey.Trim(), prompt, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(apiAns))
                return new(true, "Gemini 2.5 Flash", kind, kindLabel, apiAns, prompt, ExtractFirstCodeLine(apiAns));
        }

        // 2. Local CLI path: try installed gemini CLI or claude CLI in non-interactive mode (capped at 22s)
        var cliAns = await TryQueryLocalCliAsync(prompt, ct).ConfigureAwait(false);
        if (cliAns is not null)
            return new(true, cliAns.Value.Provider, kind, kindLabel, cliAns.Value.Text, prompt, ExtractFirstCodeLine(cliAns.Value.Text));

        // 3. Instant local smart diagnostic fallback (always succeeds immediately, 0ms latency)
        var (localSummary, localCmd) = BuildLocalSmartDiagnosis(rawOcrText, kind);
        return new(false, "本地规则速诊 + 就绪 Prompt", kind, kindLabel, localSummary, prompt, localCmd);
    }

    private static async Task<string?> TryQueryGeminiFlashAsync(string apiKey, string prompt, CancellationToken ct)
    {
        try
        {
            var body = JsonSerializer.Serialize(new
            {
                contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
                generationConfig = new { temperature = 0.2, maxOutputTokens = 700 }
            });
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key={Uri.EscapeDataString(apiKey)}")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            using var resp = await SharedHttp.Value.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0) return null;
            if (!cands[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)) return null;
            var sb = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                var t = JsonRead.Str(part, "text");
                if (!string.IsNullOrWhiteSpace(t)) sb.AppendLine(t.Trim());
            }
            var ans = sb.ToString().Trim();
            return string.IsNullOrWhiteSpace(ans) ? null : ans;
        }
        catch { return null; }
    }

    private static async Task<(string Provider, string Text)?> TryQueryLocalCliAsync(string prompt, CancellationToken ct)
    {
        try
        {
            var geminiExe = GeminiRelayService.ResolveGeminiCliExecutable();
            if (!string.IsNullOrWhiteSpace(geminiExe))
            {
                var outText = await RunHeadlessCliPromptAsync(geminiExe, "-p", prompt, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(outText)) return ("本机 Gemini CLI", outText);
            }
            var claudeExe = ContextBeamService.ResolveCliExecutable(["claude.exe", "claude.cmd"]);
            if (!string.IsNullOrWhiteSpace(claudeExe))
            {
                var outText = await RunHeadlessCliPromptAsync(claudeExe, "-p", prompt, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(outText)) return ("本机 Claude Code CLI", outText);
            }
        }
        catch { }
        return null;
    }

    private static async Task<string?> RunHeadlessCliPromptAsync(string exe, string flag, string prompt, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(22));
        var safePrompt = prompt.Replace("'", "''");
        var script = $"[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\r\n& '{exe.Replace("'", "''")}' {flag} '{safePrompt}'";
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -EncodedCommand {enc}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return null;
        try
        {
            var outTask = proc.StandardOutput.ReadToEndAsync(linked.Token);
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            if (proc.ExitCode != 0) return null;
            var s = (await outTask.ConfigureAwait(false)).Trim();
            return s.Length >= 8 ? s : null;
        }
        catch
        {
            try { proc.Kill(true); } catch { }
            return null;
        }
    }

    internal static (string Summary, string? SuggestedCmd) BuildLocalSmartDiagnosis(string text, ScreenshotContentKind kind)
    {
        var sb = new StringBuilder();
        string? cmd = null;
        var low = text.ToLowerInvariant();

        if (low.Contains("stathread") || low.Contains("ole") || low.Contains("dragdrop"))
        {
            sb.AppendLine("【根因判断】WinForms / OLE 拖放或剪贴板调用运行在 MTA 线程而非 STA 单线程单元。");
            sb.AppendLine("【修复建议】确保程序入口 `Main()` 标记 `[STAThread]`，或通过 `Control.Invoke` 切回 UI 线程执行。");
        }
        else if (low.Contains("enoent") || low.Contains("cannot find module") || low.Contains("filenotfound"))
        {
            sb.AppendLine("【根因判断】缺少依赖模块或文件路径不存在（ENOENT / FileNotFound）。");
            sb.AppendLine("【修复建议】核对工作目录与路径拼写，若是 Node 项目先重新安装依赖：");
            cmd = "npm install";
            sb.AppendLine($"  {cmd}");
        }
        else if (low.Contains("eaddrinuse") || low.Contains("address already in use") || low.Contains("端口"))
        {
            sb.AppendLine("【根因判断】目标本地端口已被其他进程占用。");
            sb.AppendLine("【修复建议】查看并释放占用端口的进程，或更换启动端口：");
            cmd = "netstat -ano | findstr LISTENING";
            sb.AppendLine($"  {cmd}");
        }
        else if (low.Contains("401") || low.Contains("403") || low.Contains("unauthorized") || low.Contains("forbidden"))
        {
            sb.AppendLine("【根因判断】鉴权令牌过期、权限不足或未授权当前资源（HTTP 401/403）。");
            sb.AppendLine("【修复建议】检查 API Key / OAuth Token 是否过期，或在对应平台授权页面开启访问权限。");
        }
        else if (low.Contains("429") || low.Contains("rate limit") || low.Contains("quota"))
        {
            sb.AppendLine("【根因判断】触发上游速率限制或配额耗尽（HTTP 429 / Quota）。");
            sb.AppendLine("【修复建议】通过 FTC Switcher 一键切换高额度备用账号，或降低并发请求频率。");
        }
        else if (low.Contains("nullreference") || low.Contains("cannot read properties of undefined") || low.Contains("nonetype"))
        {
            sb.AppendLine("【根因判断】访问了空引用 / 未初始化对象（Null / undefined / None）。");
            sb.AppendLine("【修复建议】定位堆栈第一行你自己的源码文件行号，补充判空保护或检查异步返回顺序。");
        }
        else if (low.Contains("cs0") || low.Contains("ts2") || low.Contains("syntaxerror"))
        {
            sb.AppendLine("【根因判断】编译期类型/访问级别/语法错误。");
            sb.AppendLine("【修复建议】优先修复第一条报错（后续报错常为级联引发），核对命名空间、类型签名与括号匹配。");
        }
        else if (kind == ScreenshotContentKind.TechnicalDoc)
        {
            sb.AppendLine("【文档已提取】已自动整理高密度技术文档精解 Prompt。");
            sb.AppendLine("【下一步】点击下方「✦ 复制精准 Prompt 发给 AI」，直接粘贴到 Codex / Antigravity / Gemini 即可获取深度精解与代码示例。");
        }
        else
        {
            sb.AppendLine("【OCR 内容已就绪】未检测到本机 GEMINI_API_KEY 或免交互 CLI，已为你组装好脱敏精准诊断 Prompt。");
            sb.AppendLine("【下一步】点下方「✦ 复制精准 Prompt 发给 AI」直接发给当前 Codex / Antigravity 对话即可秒解！");
        }

        sb.AppendLine();
        sb.AppendLine("💡 提示：配置环境变量 GEMINI_API_KEY 或安装 gemini / claude CLI 后，点「⚡ 速解」可直接在此弹窗秒出实时 AI 诊断与修复命令。");
        return (sb.ToString().Trim(), cmd);
    }

    private static string? ExtractFirstCodeLine(string md)
    {
        var m = Regex.Match(md, @"```(?:bash|sh|powershell|pwsh|cmd|shell)?\s*\r?\n([^\r\n`]{3,180})", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }
}

/// <summary>
/// Lightweight instant AI diagnosis popup triggered directly from PinnedScreenshotForm's "⚡ 速解" button.
/// </summary>
internal sealed class ScreenshotAiDiagnoseDialog : ModernFormBase
{
    private readonly string _rawOcrText;
    private readonly string? _translatedText;
    private readonly CancellationTokenSource _cts = new();

    private readonly Label _badgeLabel = new();
    private readonly TextBox _resultBox = new();
    private readonly ModernRoundedButton _copyResultBtn, _copyPromptBtn, _retryBtn;
    private ScreenshotAiDiagnoseResult? _lastResult;
    private readonly ScreenshotAiDiagnoseResult? _preloadedResult;

    public ScreenshotAiDiagnoseDialog(SwitcherPalette palette, UiCornerStyle cornerStyle, string rawOcrText, string? translatedText, ScreenshotAiDiagnoseResult? preloadedResult = null)
        : base(palette)
    {
        CornerStyle = cornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(cornerStyle);
        _rawOcrText = rawOcrText;
        _translatedText = translatedText;
        _preloadedResult = preloadedResult;

        Text = "FTC Switcher · 截图即诊 (⚡ AI 速解)";
        ShowInTaskbar = false;
        TopMost = true;
        DragHeaderHeight = 52;
        ClientSize = new Size(ScalePx(560), ScalePx(410));

        Controls.Add(CreateModernHeader("⚡ 截图即诊 · AI 速解", "自动识别报错堆栈 / 终端日志 / 英文文档，给出人话原因与可执行修复步骤", Palette.AccentAntigravity, heightDip: 52));

        int pad = ScalePx(16), w = ClientSize.Width - pad * 2, y = ScalePx(60);
        var (_, kindLabel) = ScreenshotAiDiagnoseService.ClassifyText(rawOcrText);
        _badgeLabel.Text = $"类型：{kindLabel} · 正在调用 AI 速诊…";
        _badgeLabel.Font = UiPaintCache.PixelFont(12.0, true, DeviceDpi);
        _badgeLabel.ForeColor = Palette.AccentAntigravity;
        _badgeLabel.AutoSize = true;
        _badgeLabel.Location = new Point(pad, y);
        Controls.Add(_badgeLabel);
        y += ScalePx(24);

        _resultBox.Multiline = true;
        _resultBox.ReadOnly = true;
        _resultBox.TabStop = false;
        _resultBox.ScrollBars = ScrollBars.Vertical;
        _resultBox.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        _resultBox.Text = "⚡ 正在分析 OCR 文本并生成人话根因与修复命令，请稍候…";
        var boxWrap = WrapRoundedInput(_resultBox, 8, new Padding(10, 8, 10, 8));
        boxWrap.SetBounds(pad, y, w, ClientSize.Height - y - ScalePx(56));
        Controls.Add(boxWrap);

        int btnY = ClientSize.Height - ScalePx(44), btnH = ScalePx(30), gap = ScalePx(8);
        _copyPromptBtn = MakeFlatButton("✦ 复制精准 Prompt 发给 AI", primary: true, accentOverride: Palette.AccentAntigravity);
        _copyPromptBtn.SetBounds(pad, btnY, ScalePx(194), btnH);
        _copyPromptBtn.Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi);
        _copyPromptBtn.Click += (_, _) =>
        {
            var prompt = _lastResult?.ReadyPromptForAi ?? ScreenshotAiDiagnoseService.BuildPrecisionPrompt(_rawOcrText, _translatedText);
            try { Clipboard.SetText(prompt); _badgeLabel.Text = "✓ 已复制精准排错 Prompt，直接 Ctrl+V 发给 Codex / 反重力！"; } catch { }
        };

        _copyResultBtn = MakeFlatButton("📋 复制诊断结果");
        _copyResultBtn.SetBounds(_copyPromptBtn.Right + gap, btnY, ScalePx(126), btnH);
        _copyResultBtn.Font = UiPaintCache.PixelFont(11.8, false, DeviceDpi);
        _copyResultBtn.Click += (_, _) =>
        {
            var txt = _lastResult?.ExtractedCommand ?? _resultBox.Text;
            if (!string.IsNullOrWhiteSpace(txt))
            {
                try { Clipboard.SetText(txt); _badgeLabel.Text = _lastResult?.ExtractedCommand is not null ? "✓ 已复制推荐修复命令！" : "✓ 已复制诊断结果！"; } catch { }
            }
        };

        _retryBtn = MakeFlatButton("↻ 重试");
        _retryBtn.SetBounds(_copyResultBtn.Right + gap, btnY, ScalePx(76), btnH);
        _retryBtn.Font = UiPaintCache.PixelFont(11.8, false, DeviceDpi);
        _retryBtn.Click += (_, _) => _ = RunDiagnoseAsync();

        var closeBtn = MakeFlatButton("关闭");
        closeBtn.SetBounds(ClientSize.Width - pad - ScalePx(72), btnY, ScalePx(72), btnH);
        closeBtn.Font = UiPaintCache.PixelFont(11.8, false, DeviceDpi);
        closeBtn.Click += (_, _) => Close();

        Controls.AddRange([_copyPromptBtn, _copyResultBtn, _retryBtn, closeBtn]);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = null;
        _resultBox.SelectionStart = 0;
        _resultBox.SelectionLength = 0;
        if (_preloadedResult is not null)
        {
            ApplyResult(_preloadedResult);
            return;
        }
        _ = RunDiagnoseAsync();
    }

    private void ApplyResult(ScreenshotAiDiagnoseResult res)
    {
        _lastResult = res;
        _badgeLabel.Text = $"✓ {res.KindLabel} · 引擎：{res.ProviderLabel}";
        _resultBox.Text = res.DiagnosisMarkdown.Replace("\r\n", "\n").Replace("\n", "\r\n");
        _resultBox.SelectionStart = 0;
        _resultBox.SelectionLength = 0;
        if (!string.IsNullOrWhiteSpace(res.ExtractedCommand))
            _copyResultBtn.Text = "📋 复制修复命令";
        if (_preloadedResult is null && res.Kind == ScreenshotContentKind.ErrorOrStackTrace)
            ScreenshotAiDiagnoseService.NotifyErrorDiagnosed(new Point(Left + Width / 2, Top + Height / 2));
    }

    private async Task RunDiagnoseAsync()
    {
        if (IsDisposed) return;
        _retryBtn.Enabled = false;
        try
        {
            var res = await Task.Run(() => ScreenshotAiDiagnoseService.DiagnoseAsync(_rawOcrText, _translatedText, _cts.Token), _cts.Token);
            if (IsDisposed) return;
            ApplyResult(res);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed) _resultBox.Text = $"诊断失败：{ex.Message}\r\n\r\n可直接点「✦ 复制精准 Prompt 发给 AI」继续排查。";
        }
        finally
        {
            if (!IsDisposed) _retryBtn.Enabled = true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
