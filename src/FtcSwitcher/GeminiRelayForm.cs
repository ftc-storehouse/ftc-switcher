using System.Diagnostics;

namespace FtcSwitcher;

/// <summary>
/// Antigravity -> Gemini quota relay workbench ("反重力 → Gemini 额度接力台").
/// Supports Gemini CLI, Gemini Web + local MCP bridge (+ optional Cloudflare Tunnel), and Gemini API relay + Takeback.
/// </summary>
internal sealed class GeminiRelayForm : ModernFormBase
{
    private readonly SwitcherSettings _settings;
    private readonly GeminiWebMcpServer _mcpServer;
    private readonly string? _appDataOverride;
    private readonly System.Windows.Forms.Timer _previewDebounceTimer = new() { Interval = 220 };
    private bool _isBusy, _suppressPreviewEvents;
    private int _previewSeq;
    private CancellationTokenSource? _opCts, _loadCts;
    private IReadOnlyList<AntigravitySessionSummary> _sessions = [];

    private readonly ComboBox _sessionCombo = new(), _approvalCombo = new();
    private readonly TextBox _workspaceBox = new(), _nextTaskBox = new(), _handoffPreviewBox = new(), _modelBox = new(), _mcpUrlBox = new(), _apiKeyBox = new(), _logBox = new();
    private readonly Button _refreshSessionsBtn, _browseWorkspaceBtn, _cliInteractiveBtn, _cliHeadlessBtn, _webRelayBtn, _mcpToggleBtn, _tunnelToggleBtn, _copyMcpUrlBtn, _apiRelayBtn, _takebackBtn;
    private readonly Label _tokenStatsLabel = new();
    private readonly CheckBox _autoRelayCheck = new();

    public GeminiRelayForm(SwitcherSettings settings, SwitcherPalette palette, GeminiWebMcpServer mcpServer, string? appDataOverride = null, bool autoTriggeredByQuotaZero = false) : base(palette)
    {
        _settings = settings; _mcpServer = mcpServer; _appDataOverride = appDataOverride;
        ShowInTaskbar = true; DragHeaderHeight = 58;
        Font = UiTypography.CreatePointFont(9.5f);
        Text = "FTC Switcher · 反重力 → Gemini 额度接力台";
        ClientSize = new Size(S(780), S(660));

        _refreshSessionsBtn = MakeFlatButton("刷新会话");
        _browseWorkspaceBtn = MakeFlatButton("浏览…");
        _cliInteractiveBtn = MakeFlatButton("⚡ 启动 Gemini CLI 终端接力", true, Palette.AccentAntigravity);
        _cliHeadlessBtn = MakeFlatButton("▶ 后台执行");
        _webRelayBtn = MakeFlatButton("🌐 复制接力包并打开 Gemini");
        _mcpToggleBtn = MakeFlatButton("🔌 启动本地 MCP 桥");
        _tunnelToggleBtn = MakeFlatButton("☁ 公网 HTTPS 隧道");
        _copyMcpUrlBtn = MakeFlatButton("复制");
        _apiRelayBtn = MakeFlatButton("🤖 Gemini API 接力");
        _takebackBtn = MakeFlatButton("↩ 交回反重力（复制收工回执）");

        BuildUi();
        _mcpServer.LogEmitted += OnMcpLog;
        _mcpServer.PublicTunnelReady += OnTunnelReady;
        _previewDebounceTimer.Tick += (_, _) => { _previewDebounceTimer.Stop(); _ = RefreshPreviewPacketAsync(); };

        _suppressPreviewEvents = true;
        try
        {
            _sessionCombo.Items.Add("正在扫描反重力历史会话…"); _sessionCombo.SelectedIndex = 0;
            _workspaceBox.Text = !string.IsNullOrWhiteSpace(_settings.LastGeminiRelayWorkspace) ? _settings.LastGeminiRelayWorkspace : Environment.CurrentDirectory;
            _handoffPreviewBox.Text = "正在后台加载反重力会话与工作区变更预览…";
            _tokenStatsLabel.Text = "正在扫描…";
        }
        finally { _suppressPreviewEvents = false; }

        SyncMcpUi();
        if (autoTriggeredByQuotaZero) AppendLog("⚡ 检测到反重力可用账号额度已耗尽，已自动提取当前会话上下文准备由 Gemini 额度接力！");
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); _ = InitializeOnShownAsync(); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        keyData == Keys.Escape && _isBusy ? true : base.ProcessCmdKey(ref msg, keyData);

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        var header = new Panel { Bounds = new Rectangle(0, 0, ClientSize.Width, S(62)), BackColor = Palette.Surface };
        header.Paint += (_, e) =>
        {
            e.Graphics.DrawLine(UiPaintCache.Pen(Palette.Border), 0, header.Height - 1, header.Width, header.Height - 1);
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(S(20), S(14), S(4), S(34)), Palette.AccentAntigravity, Color.Transparent, S(2));
        };
        header.Controls.Add(new Label { Text = "反重力 → Gemini 额度接力台", Font = UiTypography.CreatePointFont(13f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(S(32), S(11)) });
        header.Controls.Add(new Label { Text = "反重力额度见底时，自动提取当前对话上下文并脱敏，无缝交由 Gemini CLI / 网页版 MCP / AI Studio API 继续执行", Font = UiTypography.CreatePointFont(8.8f), ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(S(32), S(36)) });
        var closeBtn = new Button { Text = "✕", FlatStyle = FlatStyle.Flat, ForeColor = Palette.TextSecondary, Size = new Size(S(34), S(34)), Location = new Point(ClientSize.Width - S(46), S(14)), Cursor = Cursors.Hand };
        closeBtn.FlatAppearance.BorderSize = 0; closeBtn.FlatAppearance.MouseOverBackColor = Palette.SurfaceHover;
        closeBtn.Click += (_, _) => Close();
        header.Controls.Add(closeBtn);
        Controls.Add(header);

        int y = S(74), left = S(20), fullW = ClientSize.Width - S(40);
        Controls.Add(Lbl("反重力会话：", left, y + S(5)));
        _sessionCombo.DropDownStyle = ComboBoxStyle.DropDownList; _sessionCombo.BackColor = Palette.CardBackground; _sessionCombo.ForeColor = Palette.TextPrimary;
        _sessionCombo.SetBounds(left + S(92), y, fullW - S(184), S(28)); _sessionCombo.SelectedIndexChanged += (_, _) => OnSelectedSessionChanged();
        Controls.Add(_sessionCombo);
        PlaceBtn(_refreshSessionsBtn, left + fullW - S(84), y - S(1), S(84), S(28), () => _ = ReloadSessionsAndPreviewAsync());
        y += S(38);

        Controls.Add(Lbl("项目目录：", left, y + S(6)));
        _workspaceBox.TextChanged += (_, _) => SchedulePreviewRefresh();
        var wsWrap = WrapRoundedInput(_workspaceBox, 7, new Padding(8, 5, 8, 5)); wsWrap.SetBounds(left + S(92), y, fullW - S(184), S(30)); Controls.Add(wsWrap);
        PlaceBtn(_browseWorkspaceBtn, left + fullW - S(84), y, S(84), S(30), BrowseWorkspace);
        y += S(38);

        Controls.Add(Lbl("下一步指令：", left, y + S(6)));
        _nextTaskBox.PlaceholderText = "可选：补充告诉 Gemini 接下来重点完成什么（留空则自动按反重力对话进度继续执行）";
        _nextTaskBox.TextChanged += (_, _) => SchedulePreviewRefresh();
        var ntWrap = WrapRoundedInput(_nextTaskBox, 7, new Padding(8, 5, 8, 5)); ntWrap.SetBounds(left + S(92), y, fullW - S(92), S(30)); Controls.Add(ntWrap);
        y += S(38);

        Controls.Add(Lbl("将写入 HANDOFF.md 并传给 Gemini 的接力上下文（自动脱敏密钥）：", left, y));
        _tokenStatsLabel.Font = UiTypography.CreatePointFont(8.5f); _tokenStatsLabel.ForeColor = Palette.TextSecondary; _tokenStatsLabel.AutoSize = true;
        _tokenStatsLabel.Location = new Point(left + fullW - S(220), y); Controls.Add(_tokenStatsLabel);
        y += S(22);

        _handoffPreviewBox.Multiline = true; _handoffPreviewBox.ScrollBars = ScrollBars.Vertical; _handoffPreviewBox.ReadOnly = true; _handoffPreviewBox.Font = new Font(UiTypography.MonoFamilyName, 8.8f);
        var preWrap = WrapRoundedInput(_handoffPreviewBox, 8, new Padding(8, 6, 8, 6)); preWrap.SetBounds(left, y, fullW, S(126)); Controls.Add(preWrap);
        y += S(136);

        Controls.Add(SecLbl("通道 1 · Gemini CLI 本地接力（直接改代码 & 跑命令，使用 Gemini CLI 独立免费/个人额度）", left, y)); y += S(22);
        Controls.Add(Lbl("审批模式：", left, y + S(6)));
        _approvalCombo.DropDownStyle = ComboBoxStyle.DropDownList; _approvalCombo.BackColor = Palette.CardBackground; _approvalCombo.ForeColor = Palette.TextPrimary;
        _approvalCombo.Items.AddRange(["auto_edit", "default", "yolo", "plan"]);
        _approvalCombo.SelectedItem = _settings.GeminiRelayApprovalMode is "default" or "auto_edit" or "yolo" or "plan" ? _settings.GeminiRelayApprovalMode : "auto_edit";
        _approvalCombo.SetBounds(left + S(74), y + S(2), S(108), S(28)); Controls.Add(_approvalCombo);

        Controls.Add(Lbl("模型(可选)：", left + S(194), y + S(6)));
        _modelBox.PlaceholderText = "默认自动"; _modelBox.Text = _settings.GeminiRelayModel ?? "";
        var modWrap = WrapRoundedInput(_modelBox, 7, new Padding(8, 5, 8, 5)); modWrap.SetBounds(left + S(278), y + S(1), S(134), S(30)); Controls.Add(modWrap);
        PlaceBtn(_cliInteractiveBtn, left + S(422), y, S(186), S(32), HandleLaunchGeminiCliInteractive);
        PlaceBtn(_cliHeadlessBtn, left + S(616), y, fullW - S(616), S(32), () => _ = HandleRunGeminiCliHeadlessAsync());
        y += S(42);

        Controls.Add(SecLbl("通道 2 · Gemini 网页版接力 + 本地 MCP 桥（让 Gemini 网页端直接读写当前项目目录）", left, y)); y += S(22);
        PlaceBtn(_webRelayBtn, left, y, S(200), S(32), HandleGeminiWebRelay);
        PlaceBtn(_mcpToggleBtn, left + S(208), y, S(152), S(32), HandleToggleMcpServer);
        PlaceBtn(_tunnelToggleBtn, left + S(368), y, S(148), S(32), HandleToggleCloudflareTunnel);
        _mcpUrlBox.ReadOnly = true; _mcpUrlBox.Font = new Font(UiTypography.MonoFamilyName, 8.5f);
        var urlWrap = WrapRoundedInput(_mcpUrlBox, 7, new Padding(8, 6, 8, 5)); urlWrap.SetBounds(left + S(524), y + S(1), fullW - S(588), S(30)); Controls.Add(urlWrap);
        PlaceBtn(_copyMcpUrlBtn, left + fullW - S(56), y, S(56), S(32), () => { if (!string.IsNullOrWhiteSpace(_mcpUrlBox.Text)) AppendLog(TryCopy(_mcpUrlBox.Text, out var err) ? $"已复制 MCP 地址：{_mcpUrlBox.Text}" : $"✗ 复制剪贴板失败：{err}"); });
        y += S(42);

        Controls.Add(SecLbl("通道 3 · Gemini API 直连 (AI Studio) 与 交回反重力", left, y)); y += S(22);
        Controls.Add(Lbl("API Key：", left, y + S(6)));
        _apiKeyBox.UseSystemPasswordChar = true;
        _apiKeyBox.PlaceholderText = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GEMINI_API_KEY")) ? "可选：粘贴 AI Studio GEMINI_API_KEY" : "已检测到系统环境变量 GEMINI_API_KEY";
        var keyWrap = WrapRoundedInput(_apiKeyBox, 7, new Padding(8, 5, 8, 5)); keyWrap.SetBounds(left + S(74), y + S(1), S(232), S(30)); Controls.Add(keyWrap);
        PlaceBtn(_apiRelayBtn, left + S(314), y, S(146), S(32), () => _ = HandleGeminiApiRelayAsync());
        PlaceBtn(_takebackBtn, left + S(468), y, fullW - S(468), S(32), HandleTakebackToAntigravity);
        y += S(40);

        _autoRelayCheck.Text = "当反重力所有账号额度均耗尽（0%）时，自动弹出 Gemini 接力台";
        _autoRelayCheck.Checked = _settings.AutoOpenGeminiRelayOnQuotaZero; _autoRelayCheck.AutoSize = true; _autoRelayCheck.ForeColor = Palette.TextSecondary;
        _autoRelayCheck.Location = new Point(left, y);
        _autoRelayCheck.CheckedChanged += (_, _) => { _settings.AutoOpenGeminiRelayOnQuotaZero = _autoRelayCheck.Checked; _settings.TrySave(_appDataOverride); };
        Controls.Add(_autoRelayCheck); y += S(26);

        _logBox.Multiline = true; _logBox.ReadOnly = true; _logBox.ScrollBars = ScrollBars.Vertical; _logBox.Font = new Font(UiTypography.MonoFamilyName, 8.6f);
        var logWrap = WrapRoundedInput(_logBox, 8, new Padding(8, 6, 8, 6)); logWrap.SetBounds(left, y, fullW, ClientSize.Height - y - S(14)); Controls.Add(logWrap);
    }

    private void PlaceBtn(Button btn, int x, int y, int w, int h, Action onClick)
    {
        btn.Font = UiTypography.CreatePointFont(9f, btn == _cliInteractiveBtn);
        btn.SetBounds(x, y, w, h); btn.Click += (_, _) => onClick(); Controls.Add(btn);
    }

    private Label Lbl(string t, int x, int y) => new() { Text = t, ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(x, y) };
    private Label SecLbl(string t, int x, int y) => new() { Text = t, Font = UiTypography.CreatePointFont(9.2f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(x, y) };

    private async Task InitializeOnShownAsync()
    {
        try
        {
            var cliTask = Task.Run(GeminiRelayService.ResolveGeminiCliExecutable);
            var reloadTask = ReloadSessionsAndPreviewAsync();
            var cli = await cliTask;
            if (!IsDisposed) AppendLog(cli is not null ? $"✓ 已检测到本机 Gemini CLI：{cli}" : "提示：未检测到本机 gemini CLI（可运行 npm install -g @google/gemini-cli 安装，或使用通道 2/3）。");
            await reloadTask;
        }
        catch (Exception ex) { if (!IsDisposed) AppendLog($"✗ 初始化接力台失败：{ex.Message}"); }
    }

    private async Task ReloadSessionsAndPreviewAsync()
    {
        if (IsDisposed) return;
        _refreshSessionsBtn.Enabled = false;
        try
        {
            _loadCts?.Cancel(); _loadCts?.Dispose(); _loadCts = new CancellationTokenSource();
            var tok = _loadCts.Token;
            var discovered = await Task.Run(() => GeminiRelayService.DiscoverRecentAntigravitySessions(12), tok);
            if (IsDisposed || tok.IsCancellationRequested) return;

            _sessions = discovered;
            _suppressPreviewEvents = true;
            try
            {
                _sessionCombo.Items.Clear();
                if (_sessions.Count == 0) _sessionCombo.Items.Add("（未找到反重力历史会话，将直接基于当前项目目录打包）");
                else foreach (var s in _sessions) _sessionCombo.Items.Add($"[{s.LastUpdatedUtc.ToLocalTime():MM-dd HH:mm}] {s.Title}");
                _sessionCombo.SelectedIndex = 0;

                var inferred = _sessions.FirstOrDefault()?.InferredWorkspace;
                if (!string.IsNullOrWhiteSpace(inferred) && Directory.Exists(inferred)) _workspaceBox.Text = inferred;
                else if (string.IsNullOrWhiteSpace(_workspaceBox.Text)) _workspaceBox.Text = _settings.LastGeminiRelayWorkspace ?? Environment.CurrentDirectory;
            }
            finally { _suppressPreviewEvents = false; }
            await RefreshPreviewPacketAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!IsDisposed) AppendLog($"✗ 扫描反重力会话失败：{ex.Message}"); }
        finally { if (!IsDisposed) _refreshSessionsBtn.Enabled = true; }
    }

    private void OnSelectedSessionChanged()
    {
        if (_suppressPreviewEvents) return;
        if (GetSelectedSession()?.InferredWorkspace is { } ws && Directory.Exists(ws))
        {
            _suppressPreviewEvents = true;
            try { _workspaceBox.Text = ws; } finally { _suppressPreviewEvents = false; }
        }
        _ = RefreshPreviewPacketAsync();
    }

    private void SchedulePreviewRefresh() { if (!_suppressPreviewEvents && !IsDisposed) { _previewDebounceTimer.Stop(); _previewDebounceTimer.Start(); } }
    private AntigravitySessionSummary? GetSelectedSession() => _sessions.Count > 0 && _sessionCombo.SelectedIndex >= 0 && _sessionCombo.SelectedIndex < _sessions.Count ? _sessions[_sessionCombo.SelectedIndex] : null;

    private async Task RefreshPreviewPacketAsync()
    {
        if (IsDisposed) return;
        var seq = Interlocked.Increment(ref _previewSeq);
        var (ws, session, nextTask) = (string.IsNullOrWhiteSpace(_workspaceBox.Text) ? Environment.CurrentDirectory : _workspaceBox.Text.Trim(), GetSelectedSession(), _nextTaskBox.Text);
        try
        {
            var pkt = await Task.Run(() => GeminiRelayService.BuildAndWriteHandoffPacket(ws, session, nextTask, writeFile: false));
            if (IsDisposed || seq != Volatile.Read(ref _previewSeq)) return;
            _handoffPreviewBox.Text = pkt.MarkdownContent;
            _tokenStatsLabel.Text = $"预估 ~{pkt.EstimatedTokens} tokens · 已脱敏 {pkt.RedactedSecretCount} 处敏感串";
        }
        catch (Exception ex)
        {
            if (!IsDisposed && seq == Volatile.Read(ref _previewSeq)) { _tokenStatsLabel.Text = "预览生成失败"; _handoffPreviewBox.Text = $"无法生成工作区预览：{ex.Message}"; }
        }
    }

    private void PersistRelayPrefs()
    {
        if (!string.IsNullOrWhiteSpace(_workspaceBox.Text)) _settings.LastGeminiRelayWorkspace = _workspaceBox.Text.Trim();
        _settings.GeminiRelayApprovalMode = _approvalCombo.SelectedItem?.ToString() ?? "auto_edit";
        _settings.GeminiRelayModel = _modelBox.Text.Trim();
        _settings.TrySave(_appDataOverride);
    }

    private void BrowseWorkspace()
    {
        using var dlg = new FolderBrowserDialog { Description = "选择要交给 Gemini 接力的项目工作目录", UseDescriptionForTitle = true, SelectedPath = Directory.Exists(_workspaceBox.Text) ? _workspaceBox.Text : Environment.CurrentDirectory };
        if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath)) { _workspaceBox.Text = dlg.SelectedPath; PersistRelayPrefs(); }
    }

    private void HandleLaunchGeminiCliInteractive()
    {
        PersistRelayPrefs();
        var res = GeminiRelayService.LaunchGeminiCliInteractiveRelay(_workspaceBox.Text.Trim(), GetSelectedSession(), _nextTaskBox.Text, _approvalCombo.SelectedItem?.ToString() ?? "auto_edit", _modelBox.Text.Trim());
        AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
    }

    private async Task HandleRunGeminiCliHeadlessAsync()
    {
        PersistRelayPrefs(); SetBusy(true); _opCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        AppendLog("▶ 正在后台启动 Gemini CLI 执行接力任务，请稍候…");
        try
        {
            var res = await Task.Run(() => GeminiRelayService.RunGeminiCliHeadlessRelayAsync(_workspaceBox.Text.Trim(), GetSelectedSession(), _nextTaskBox.Text, _approvalCombo.SelectedItem?.ToString() ?? "auto_edit", _modelBox.Text.Trim(), _opCts.Token));
            if (IsDisposed) return;
            AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
            if (!string.IsNullOrWhiteSpace(res.OutputText)) AppendLog(res.OutputText);
        }
        catch (Exception ex) { if (!IsDisposed) AppendLog($"✗ 后台接力异常：{ex.Message}"); }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private void HandleGeminiWebRelay()
    {
        PersistRelayPrefs();
        try
        {
            var pkt = GeminiRelayService.BuildAndWriteHandoffPacket(_workspaceBox.Text.Trim(), GetSelectedSession(), _nextTaskBox.Text, writeFile: true);
            AppendLog(TryCopy(pkt.ClipboardPrompt, out var err) ? $"✓ 已写入 {pkt.HandoffFilePath} 并复制脱敏接力上下文到剪贴板（~{pkt.EstimatedTokens} tokens）。" : $"✓ 已写入 {pkt.HandoffFilePath}（剪贴板暂不可用：{err}）。");
            Process.Start(new ProcessStartInfo { FileName = "https://gemini.google.com/app", UseShellExecute = true });
            AppendLog("✓ 已打开 Gemini 网页版，直接按 Ctrl+V 粘贴即可让 Gemini 网页端接力！");
        }
        catch (Exception ex) { AppendLog($"✗ 准备网页接力失败：{ex.Message}"); }
    }

    private void HandleToggleMcpServer()
    {
        PersistRelayPrefs();
        if (_mcpServer.IsRunning) { _mcpServer.Stop(); SyncMcpUi(); return; }
        var ws = _workspaceBox.Text.Trim();
        if (!Directory.Exists(ws)) { AppendLog("✗ 请先选择一个存在的项目工作目录后再启动本地 MCP 桥。"); return; }
        _mcpServer.SetMountedWorkspaces([ws]);
        var (ok, msg) = _mcpServer.Start(_settings.GeminiMcpPort);
        AppendLog((ok ? "✓ " : "✗ ") + msg); SyncMcpUi();
    }

    private void HandleToggleCloudflareTunnel()
    {
        PersistRelayPrefs();
        if (_mcpServer.IsTunnelRunning) { _mcpServer.StopTunnel(); AppendLog("已停止 Cloudflare 隧道。"); SyncMcpUi(); return; }
        var ws = _workspaceBox.Text.Trim();
        if (Directory.Exists(ws)) _mcpServer.SetMountedWorkspaces([ws]);
        var (ok, msg) = _mcpServer.StartCloudflareTunnel();
        AppendLog((ok ? "✓ " : "✗ ") + msg); SyncMcpUi();
    }

    private async Task HandleGeminiApiRelayAsync()
    {
        PersistRelayPrefs(); SetBusy(true); _opCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var model = string.IsNullOrWhiteSpace(_modelBox.Text) ? "gemini-2.5-pro" : _modelBox.Text.Trim();
        AppendLog($"▶ 正在调用 Gemini API ({model}) 接力推演…");
        try
        {
            var res = await Task.Run(() => GeminiRelayService.ExecuteGeminiApiRelayAsync(_workspaceBox.Text.Trim(), GetSelectedSession(), _nextTaskBox.Text, _apiKeyBox.Text, model, _opCts.Token));
            if (IsDisposed) return;
            AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
            if (!string.IsNullOrWhiteSpace(res.OutputText)) AppendLog(res.OutputText);
        }
        catch (Exception ex) { if (!IsDisposed) AppendLog($"✗ Gemini API 接力异常：{ex.Message}"); }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private void HandleTakebackToAntigravity()
    {
        try
        {
            var summary = GeminiRelayService.BuildTakebackSummaryForAntigravity(_workspaceBox.Text.Trim());
            AppendLog(TryCopy(summary, out var err) ? "✓ 已生成「交回反重力」收工回执并复制到剪贴板！等反重力额度恢复后，直接 Ctrl+V 粘贴即可无缝接回。" : $"✗ 已生成回执但复制剪贴板失败：{err}");
        }
        catch (Exception ex) { AppendLog($"✗ 生成「交回反重力」回执失败：{ex.Message}"); }
    }

    private static bool TryCopy(string text, out string? error)
    {
        error = null;
        try { Clipboard.SetDataObject(text, true, 5, 40); return true; }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private void SyncMcpUi()
    {
        if (IsDisposed) return;
        _mcpToggleBtn.Text = _mcpServer.IsRunning ? "⏹ 停止本地 MCP 桥" : "🔌 启动本地 MCP 桥";
        _tunnelToggleBtn.Text = _mcpServer.IsTunnelRunning ? "⏹ 停止公网隧道" : "☁ 公网 HTTPS 隧道";
        _mcpUrlBox.Text = !string.IsNullOrWhiteSpace(_mcpServer.PublicTunnelUrl) ? $"{_mcpServer.PublicTunnelUrl}/mcp" : _mcpServer.LocalEndpointUrl;
    }

    private void OnMcpLog(object? sender, string msg) { if (!IsDisposed && IsHandleCreated) try { BeginInvoke(() => AppendLog(msg)); } catch { } }
    private void OnTunnelReady(object? sender, string url) { if (!IsDisposed && IsHandleCreated) try { BeginInvoke(() => { SyncMcpUi(); AppendLog($"✓ 可在 Gemini 网页版「自定义应用 / MCP」中填入：{url}"); }); } catch { } }
    private void SetBusy(bool busy) { _isBusy = busy; _cliInteractiveBtn.Enabled = _cliHeadlessBtn.Enabled = _apiRelayBtn.Enabled = !busy; }
    private void AppendLog(string msg) => _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previewDebounceTimer.Stop(); _previewDebounceTimer.Dispose();
            _mcpServer.LogEmitted -= OnMcpLog; _mcpServer.PublicTunnelReady -= OnTunnelReady;
            try { _loadCts?.Cancel(); } catch { } _loadCts?.Dispose();
            try { _opCts?.Cancel(); } catch { } _opCts?.Dispose();
        }
        base.Dispose(disposing);
    }
}
