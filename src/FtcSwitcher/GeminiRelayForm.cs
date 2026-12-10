using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Dedicated Antigravity -> Gemini quota relay workbench ("反重力 → Gemini 额度接力台").
/// Supports 3 channels when Antigravity quota runs out:
/// 1) Gemini CLI interactive / headless takeover (uses Gemini CLI's independent free/OAuth quota)
/// 2) Gemini Web handoff + built-in zero-dependency local HTTP MCP server (+ optional Cloudflare Tunnel)
/// 3) Gemini API direct relay (AI Studio GEMINI_API_KEY) + Takeback receipt for Antigravity resume.
/// </summary>
internal sealed class GeminiRelayForm : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WmNcHitTest = 0x0084;
    private const int HtCaption = 2;

    private readonly SwitcherSettings _settings;
    private readonly SwitcherPalette _palette;
    private readonly GeminiWebMcpServer _mcpServer;
    private readonly string? _appDataOverride;
    private bool _dwmRoundedApplied;
    private bool _isBusy;
    private bool _suppressPreviewEvents;
    private int _previewSeq;
    private CancellationTokenSource? _opCts;
    private CancellationTokenSource? _loadCts;
    private readonly System.Windows.Forms.Timer _previewDebounceTimer = new() { Interval = 220 };
    private IReadOnlyList<AntigravitySessionSummary> _sessions = [];

    private readonly Panel _headerPanel = new();
    private readonly Label _titleLabel = new();
    private readonly Label _subtitleLabel = new();
    private readonly Button _closeBtn = new();

    private readonly ComboBox _sessionCombo = new();
    private readonly Button _refreshSessionsBtn = new();
    private readonly TextBox _workspaceBox = new();
    private readonly Button _browseWorkspaceBtn = new();
    private readonly TextBox _nextTaskBox = new();
    private readonly TextBox _handoffPreviewBox = new();
    private readonly Label _tokenStatsLabel = new();

    // Channel 1: Gemini CLI
    private readonly ComboBox _approvalCombo = new();
    private readonly TextBox _modelBox = new();
    private readonly Button _cliInteractiveBtn = new();
    private readonly Button _cliHeadlessBtn = new();

    // Channel 2: Gemini Web + MCP Bridge
    private readonly Button _webRelayBtn = new();
    private readonly Button _mcpToggleBtn = new();
    private readonly Button _tunnelToggleBtn = new();
    private readonly TextBox _mcpUrlBox = new();
    private readonly Button _copyMcpUrlBtn = new();

    // Channel 3: Gemini API & Takeback
    private readonly TextBox _apiKeyBox = new();
    private readonly Button _apiRelayBtn = new();
    private readonly Button _takebackBtn = new();
    private readonly CheckBox _autoRelayCheck = new();

    private readonly TextBox _logBox = new();

    public GeminiRelayForm(
        SwitcherSettings settings,
        SwitcherPalette palette,
        GeminiWebMcpServer mcpServer,
        string? appDataOverride = null,
        bool autoTriggeredByQuotaZero = false)
    {
        _settings = settings;
        _palette = palette;
        _mcpServer = mcpServer;
        _appDataOverride = appDataOverride;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        KeyPreview = true;
        Font = UiTypography.CreatePointFont(9.5f);
        BackColor = _palette.Surface;
        ForeColor = _palette.TextPrimary;
        Text = "FTC Switcher · 反重力 → Gemini 额度接力台";
        ClientSize = new Size(780, 650);
        Icon = TrayIconFactory.GetAppWindowIcon();

        BuildUi();
        _mcpServer.LogEmitted += OnMcpLog;
        _mcpServer.PublicTunnelReady += OnTunnelReady;
        _previewDebounceTimer.Tick += (_, _) =>
        {
            _previewDebounceTimer.Stop();
            _ = RefreshPreviewPacketAsync();
        };

        _suppressPreviewEvents = true;
        try
        {
            _sessionCombo.Items.Clear();
            _sessionCombo.Items.Add("正在扫描反重力历史会话…");
            _sessionCombo.SelectedIndex = 0;
            _workspaceBox.Text = !string.IsNullOrWhiteSpace(_settings.LastGeminiRelayWorkspace)
                ? _settings.LastGeminiRelayWorkspace
                : Environment.CurrentDirectory;
            _handoffPreviewBox.Text = "正在后台加载反重力会话与工作区变更预览…";
            _tokenStatsLabel.Text = "正在扫描…";
        }
        finally
        {
            _suppressPreviewEvents = false;
        }

        SyncMcpUi();

        if (autoTriggeredByQuotaZero)
        {
            AppendLog("⚡ 检测到反重力可用账号额度已耗尽，已自动提取当前会话上下文准备由 Gemini 额度接力！");
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = InitializeOnShownAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark);
        if (_dwmRoundedApplied && Region is not null)
        {
            Region.Dispose();
            Region = null;
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CsDropShadow;
            return cp;
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_dwmRoundedApplied && Width > 0 && Height > 0)
        {
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), 12);
            Region?.Dispose();
            Region = new Region(path);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_dwmRoundedApplied)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(_palette.Border, 1.2f);
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 12);
            e.Graphics.DrawPath(pen, path);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && !_isBusy)
        {
            Close();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmNcHitTest && (int)m.Result == 1)
        {
            var pt = PointToClient(Cursor.Position);
            if (pt.Y <= 58 && pt.X < Width - 52)
            {
                m.Result = (IntPtr)HtCaption;
            }
        }
    }

    private void BuildUi()
    {
        // Header
        _headerPanel.SetBounds(0, 0, ClientSize.Width, 62);
        _headerPanel.BackColor = _palette.Surface;
        _headerPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(_palette.Border, 1f);
            e.Graphics.DrawLine(pen, 0, _headerPanel.Height - 1, _headerPanel.Width, _headerPanel.Height - 1);
            using var barBrush = new SolidBrush(_palette.AccentAntigravity);
            using var barPath = GraphicsPaths.RoundedRect(new Rectangle(20, 14, 4, 34), 2);
            e.Graphics.FillPath(barBrush, barPath);
        };

        _titleLabel.Text = "反重力 → Gemini 额度接力台";
        _titleLabel.Font = UiTypography.CreatePointFont(13f, bold: true);
        _titleLabel.ForeColor = _palette.TextPrimary;
        _titleLabel.AutoSize = true;
        _titleLabel.Location = new Point(32, 11);

        _subtitleLabel.Text = "反重力额度见底时，自动提取当前对话上下文并脱敏，无缝交由 Gemini CLI / 网页版 MCP / AI Studio API 继续执行";
        _subtitleLabel.Font = UiTypography.CreatePointFont(8.8f);
        _subtitleLabel.ForeColor = _palette.TextSecondary;
        _subtitleLabel.AutoSize = true;
        _subtitleLabel.Location = new Point(32, 36);

        _closeBtn.Text = "✕";
        _closeBtn.FlatStyle = FlatStyle.Flat;
        _closeBtn.FlatAppearance.BorderSize = 0;
        _closeBtn.ForeColor = _palette.TextSecondary;
        _closeBtn.Size = new Size(34, 34);
        _closeBtn.Location = new Point(ClientSize.Width - 46, 14);
        _closeBtn.Cursor = Cursors.Hand;
        _closeBtn.Click += (_, _) => Close();

        _headerPanel.Controls.AddRange([_titleLabel, _subtitleLabel, _closeBtn]);
        Controls.Add(_headerPanel);

        var y = 74;
        var left = 20;
        var fullW = ClientSize.Width - 40;

        // Row 1: Antigravity Session selector
        Controls.Add(MakeLabel("反重力会话：", left, y + 4));
        _sessionCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _sessionCombo.BackColor = _palette.CardBackground;
        _sessionCombo.ForeColor = _palette.TextPrimary;
        _sessionCombo.SetBounds(left + 92, y, fullW - 184, 28);
        _sessionCombo.SelectedIndexChanged += (_, _) => OnSelectedSessionChanged();
        Controls.Add(_sessionCombo);

        StyleBtn(_refreshSessionsBtn, "刷新会话", left + fullW - 84, y - 1, 84, 28, accent: false);
        _refreshSessionsBtn.Click += (_, _) => _ = ReloadSessionsAndPreviewAsync();
        Controls.Add(_refreshSessionsBtn);
        y += 36;

        // Row 2: Project workspace
        Controls.Add(MakeLabel("项目目录：", left, y + 4));
        _workspaceBox.BackColor = _palette.CardBackground;
        _workspaceBox.ForeColor = _palette.TextPrimary;
        _workspaceBox.BorderStyle = BorderStyle.FixedSingle;
        _workspaceBox.SetBounds(left + 92, y, fullW - 184, 26);
        _workspaceBox.TextChanged += (_, _) => SchedulePreviewRefresh();
        Controls.Add(_workspaceBox);

        StyleBtn(_browseWorkspaceBtn, "浏览…", left + fullW - 84, y - 1, 84, 28, accent: false);
        _browseWorkspaceBtn.Click += (_, _) => BrowseWorkspace();
        Controls.Add(_browseWorkspaceBtn);
        y += 36;

        // Row 3: Next task override
        Controls.Add(MakeLabel("下一步指令：", left, y + 4));
        _nextTaskBox.BackColor = _palette.CardBackground;
        _nextTaskBox.ForeColor = _palette.TextPrimary;
        _nextTaskBox.BorderStyle = BorderStyle.FixedSingle;
        _nextTaskBox.PlaceholderText = "可选：补充告诉 Gemini 接下来重点完成什么（留空则自动按反重力对话进度继续执行）";
        _nextTaskBox.SetBounds(left + 92, y, fullW - 92, 26);
        _nextTaskBox.TextChanged += (_, _) => SchedulePreviewRefresh();
        Controls.Add(_nextTaskBox);
        y += 36;

        // Row 4: Handoff preview
        var previewHeader = MakeLabel("将写入 HANDOFF.md 并传给 Gemini 的接力上下文（自动脱敏密钥）：", left, y);
        Controls.Add(previewHeader);
        _tokenStatsLabel.Font = UiTypography.CreatePointFont(8.5f);
        _tokenStatsLabel.ForeColor = _palette.TextSecondary;
        _tokenStatsLabel.AutoSize = true;
        _tokenStatsLabel.Location = new Point(left + fullW - 220, y);
        Controls.Add(_tokenStatsLabel);
        y += 22;

        _handoffPreviewBox.Multiline = true;
        _handoffPreviewBox.ScrollBars = ScrollBars.Vertical;
        _handoffPreviewBox.ReadOnly = true;
        _handoffPreviewBox.BackColor = _palette.CardBackground;
        _handoffPreviewBox.ForeColor = _palette.TextPrimary;
        _handoffPreviewBox.BorderStyle = BorderStyle.FixedSingle;
        _handoffPreviewBox.Font = new Font(UiTypography.MonoFamilyName, 8.8f);
        _handoffPreviewBox.SetBounds(left, y, fullW, 130);
        Controls.Add(_handoffPreviewBox);
        y += 140;

        // Channel 1 Box: Gemini CLI
        var cliTitle = MakeSectionLabel("通道 1 · Gemini CLI 本地接力（直接改代码 & 跑命令，使用 Gemini CLI 独立免费/个人额度）", left, y);
        Controls.Add(cliTitle);
        y += 22;

        Controls.Add(MakeLabel("审批模式：", left, y + 5));
        _approvalCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _approvalCombo.BackColor = _palette.CardBackground;
        _approvalCombo.ForeColor = _palette.TextPrimary;
        _approvalCombo.Items.AddRange(["auto_edit", "default", "yolo", "plan"]);
        _approvalCombo.SelectedItem = _settings.GeminiRelayApprovalMode is "default" or "auto_edit" or "yolo" or "plan"
            ? _settings.GeminiRelayApprovalMode
            : "auto_edit";
        _approvalCombo.SetBounds(left + 74, y + 1, 108, 28);
        Controls.Add(_approvalCombo);

        Controls.Add(MakeLabel("模型(可选)：", left + 194, y + 5));
        _modelBox.BackColor = _palette.CardBackground;
        _modelBox.ForeColor = _palette.TextPrimary;
        _modelBox.BorderStyle = BorderStyle.FixedSingle;
        _modelBox.PlaceholderText = "默认自动";
        _modelBox.Text = _settings.GeminiRelayModel ?? string.Empty;
        _modelBox.SetBounds(left + 278, y + 2, 132, 26);
        Controls.Add(_modelBox);

        StyleBtn(_cliInteractiveBtn, "⚡ 启动 Gemini CLI 终端接力", left + 422, y, 186, 32, accent: true);
        _cliInteractiveBtn.Click += (_, _) => HandleLaunchGeminiCliInteractive();
        Controls.Add(_cliInteractiveBtn);

        StyleBtn(_cliHeadlessBtn, "▶ 后台执行", left + 616, y, fullW - 616, 32, accent: false);
        _cliHeadlessBtn.Click += async (_, _) => await HandleRunGeminiCliHeadlessAsync();
        Controls.Add(_cliHeadlessBtn);
        y += 42;

        // Channel 2 Box: Gemini Web + Local MCP Server
        var webTitle = MakeSectionLabel("通道 2 · Gemini 网页版接力 + 本地 MCP 桥（让 Gemini 网页端直接读写当前项目目录）", left, y);
        Controls.Add(webTitle);
        y += 22;

        StyleBtn(_webRelayBtn, "🌐 复制接力包并打开 Gemini", left, y, 200, 32, accent: false);
        _webRelayBtn.Click += (_, _) => HandleGeminiWebRelay();
        Controls.Add(_webRelayBtn);

        StyleBtn(_mcpToggleBtn, "🔌 启动本地 MCP 桥", left + 208, y, 152, 32, accent: false);
        _mcpToggleBtn.Click += (_, _) => HandleToggleMcpServer();
        Controls.Add(_mcpToggleBtn);

        StyleBtn(_tunnelToggleBtn, "☁ 公网 HTTPS 隧道", left + 368, y, 148, 32, accent: false);
        _tunnelToggleBtn.Click += (_, _) => HandleToggleCloudflareTunnel();
        Controls.Add(_tunnelToggleBtn);

        _mcpUrlBox.ReadOnly = true;
        _mcpUrlBox.BackColor = _palette.CardBackground;
        _mcpUrlBox.ForeColor = _palette.TextSecondary;
        _mcpUrlBox.BorderStyle = BorderStyle.FixedSingle;
        _mcpUrlBox.Font = new Font(UiTypography.MonoFamilyName, 8.5f);
        _mcpUrlBox.SetBounds(left + 524, y + 3, fullW - 588, 26);
        Controls.Add(_mcpUrlBox);

        StyleBtn(_copyMcpUrlBtn, "复制", left + fullW - 56, y, 56, 32, accent: false);
        _copyMcpUrlBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_mcpUrlBox.Text))
            {
                if (TryCopyTextToClipboard(_mcpUrlBox.Text, out var clipErr))
                {
                    AppendLog($"已复制 MCP 地址：{_mcpUrlBox.Text}");
                }
                else
                {
                    AppendLog($"✗ 复制剪贴板失败：{clipErr}");
                }
            }
        };
        Controls.Add(_copyMcpUrlBtn);
        y += 42;

        // Channel 3 Box: Gemini API + Takeback
        var apiTitle = MakeSectionLabel("通道 3 · Gemini API 直连 (AI Studio) 与 交回反重力", left, y);
        Controls.Add(apiTitle);
        y += 22;

        Controls.Add(MakeLabel("API Key：", left, y + 5));
        _apiKeyBox.BackColor = _palette.CardBackground;
        _apiKeyBox.ForeColor = _palette.TextPrimary;
        _apiKeyBox.BorderStyle = BorderStyle.FixedSingle;
        _apiKeyBox.UseSystemPasswordChar = true;
        _apiKeyBox.PlaceholderText = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GEMINI_API_KEY"))
            ? "可选：粘贴 AI Studio GEMINI_API_KEY"
            : "已检测到系统环境变量 GEMINI_API_KEY";
        _apiKeyBox.SetBounds(left + 74, y + 2, 232, 26);
        Controls.Add(_apiKeyBox);

        StyleBtn(_apiRelayBtn, "🤖 Gemini API 接力", left + 314, y, 146, 32, accent: false);
        _apiRelayBtn.Click += async (_, _) => await HandleGeminiApiRelayAsync();
        Controls.Add(_apiRelayBtn);

        StyleBtn(_takebackBtn, "↩ 交回反重力（复制收工回执）", left + 468, y, fullW - 468, 32, accent: false);
        _takebackBtn.Click += (_, _) => HandleTakebackToAntigravity();
        Controls.Add(_takebackBtn);
        y += 40;

        _autoRelayCheck.Text = "当反重力所有账号额度均耗尽（0%）时，自动弹出 Gemini 接力台";
        _autoRelayCheck.Checked = _settings.AutoOpenGeminiRelayOnQuotaZero;
        _autoRelayCheck.AutoSize = true;
        _autoRelayCheck.ForeColor = _palette.TextSecondary;
        _autoRelayCheck.Location = new Point(left, y);
        _autoRelayCheck.CheckedChanged += (_, _) =>
        {
            _settings.AutoOpenGeminiRelayOnQuotaZero = _autoRelayCheck.Checked;
            _settings.TrySave(_appDataOverride);
        };
        Controls.Add(_autoRelayCheck);
        y += 26;

        // Output log box
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = _palette.CardBackground;
        _logBox.ForeColor = _palette.TextPrimary;
        _logBox.BorderStyle = BorderStyle.FixedSingle;
        _logBox.Font = new Font(UiTypography.MonoFamilyName, 8.6f);
        _logBox.SetBounds(left, y, fullW, ClientSize.Height - y - 16);
        Controls.Add(_logBox);
    }

    private async Task InitializeOnShownAsync()
    {
        try
        {
            var cliTask = Task.Run(GeminiRelayService.ResolveGeminiCliExecutable);
            var reloadTask = ReloadSessionsAndPreviewAsync();
            var geminiCli = await cliTask;
            if (!IsDisposed)
            {
                AppendLog(geminiCli is not null
                    ? $"✓ 已检测到本机 Gemini CLI：{geminiCli}"
                    : "提示：未检测到本机 gemini CLI（可运行 npm install -g @google/gemini-cli 安装，或使用通道 2/3）。");
            }

            await reloadTask;
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                AppendLog($"✗ 初始化接力台失败：{ex.Message}");
            }
        }
    }

    private async Task ReloadSessionsAndPreviewAsync()
    {
        if (IsDisposed) return;
        _refreshSessionsBtn.Enabled = false;
        try
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var token = _loadCts.Token;

            var discovered = await Task.Run(
                () => GeminiRelayService.DiscoverRecentAntigravitySessions(maxCount: 12),
                token);
            if (IsDisposed || token.IsCancellationRequested) return;

            _sessions = discovered;
            _suppressPreviewEvents = true;
            try
            {
                _sessionCombo.Items.Clear();
                if (_sessions.Count == 0)
                {
                    _sessionCombo.Items.Add("（未找到反重力历史会话，将直接基于当前项目目录打包）");
                    _sessionCombo.SelectedIndex = 0;
                }
                else
                {
                    foreach (var s in _sessions)
                    {
                        var time = s.LastUpdatedUtc.ToLocalTime().ToString("MM-dd HH:mm");
                        _sessionCombo.Items.Add($"[{time}] {s.Title}");
                    }

                    _sessionCombo.SelectedIndex = 0;
                }

                var inferred = _sessions.FirstOrDefault()?.InferredWorkspace;
                if (!string.IsNullOrWhiteSpace(inferred) && Directory.Exists(inferred))
                {
                    _workspaceBox.Text = inferred;
                }
                else if (string.IsNullOrWhiteSpace(_workspaceBox.Text))
                {
                    _workspaceBox.Text = _settings.LastGeminiRelayWorkspace ?? Environment.CurrentDirectory;
                }
            }
            finally
            {
                _suppressPreviewEvents = false;
            }

            await RefreshPreviewPacketAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                AppendLog($"✗ 扫描反重力会话失败：{ex.Message}");
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                _refreshSessionsBtn.Enabled = true;
            }
        }
    }

    private void OnSelectedSessionChanged()
    {
        if (_suppressPreviewEvents) return;

        var selected = GetSelectedSession();
        if (selected?.InferredWorkspace is { } ws && Directory.Exists(ws))
        {
            _suppressPreviewEvents = true;
            try
            {
                _workspaceBox.Text = ws;
            }
            finally
            {
                _suppressPreviewEvents = false;
            }
        }

        _ = RefreshPreviewPacketAsync();
    }

    private void SchedulePreviewRefresh()
    {
        if (_suppressPreviewEvents || IsDisposed) return;
        _previewDebounceTimer.Stop();
        _previewDebounceTimer.Start();
    }

    private AntigravitySessionSummary? GetSelectedSession() =>
        _sessions.Count > 0 && _sessionCombo.SelectedIndex >= 0 && _sessionCombo.SelectedIndex < _sessions.Count
            ? _sessions[_sessionCombo.SelectedIndex]
            : null;

    private async Task RefreshPreviewPacketAsync()
    {
        if (IsDisposed) return;
        var seq = Interlocked.Increment(ref _previewSeq);
        var ws = string.IsNullOrWhiteSpace(_workspaceBox.Text) ? Environment.CurrentDirectory : _workspaceBox.Text.Trim();
        var session = GetSelectedSession();
        var nextTask = _nextTaskBox.Text;
        try
        {
            var packet = await Task.Run(() => GeminiRelayService.BuildAndWriteHandoffPacket(
                ws,
                session,
                nextTask,
                writeFile: false));
            if (IsDisposed || seq != Volatile.Read(ref _previewSeq)) return;

            _handoffPreviewBox.Text = packet.MarkdownContent;
            _tokenStatsLabel.Text = $"预估 ~{packet.EstimatedTokens} tokens · 已脱敏 {packet.RedactedSecretCount} 处敏感串";
        }
        catch (Exception ex)
        {
            if (!IsDisposed && seq == Volatile.Read(ref _previewSeq))
            {
                _tokenStatsLabel.Text = "预览生成失败";
                _handoffPreviewBox.Text = $"无法生成工作区预览：{ex.Message}";
            }
        }
    }

    private void PersistRelayPrefs()
    {
        if (!string.IsNullOrWhiteSpace(_workspaceBox.Text))
        {
            _settings.LastGeminiRelayWorkspace = _workspaceBox.Text.Trim();
        }

        _settings.GeminiRelayApprovalMode = _approvalCombo.SelectedItem?.ToString() ?? "auto_edit";
        _settings.GeminiRelayModel = _modelBox.Text.Trim();
        _settings.TrySave(_appDataOverride);
    }

    private void BrowseWorkspace()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "选择要交给 Gemini 接力的项目工作目录",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_workspaceBox.Text) ? _workspaceBox.Text : Environment.CurrentDirectory
        };
        if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            _workspaceBox.Text = dlg.SelectedPath;
            PersistRelayPrefs();
        }
    }

    private void HandleLaunchGeminiCliInteractive()
    {
        PersistRelayPrefs();
        var ws = _workspaceBox.Text.Trim();
        var res = GeminiRelayService.LaunchGeminiCliInteractiveRelay(
            ws,
            GetSelectedSession(),
            _nextTaskBox.Text,
            _approvalCombo.SelectedItem?.ToString() ?? "auto_edit",
            _modelBox.Text.Trim());
        AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
    }

    private async Task HandleRunGeminiCliHeadlessAsync()
    {
        PersistRelayPrefs();
        SetBusy(true);
        _opCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        AppendLog("▶ 正在后台启动 Gemini CLI 执行接力任务，请稍候…");
        try
        {
            var res = await Task.Run(() => GeminiRelayService.RunGeminiCliHeadlessRelayAsync(
                _workspaceBox.Text.Trim(),
                GetSelectedSession(),
                _nextTaskBox.Text,
                _approvalCombo.SelectedItem?.ToString() ?? "auto_edit",
                _modelBox.Text.Trim(),
                _opCts.Token));
            if (IsDisposed) return;
            AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
            if (!string.IsNullOrWhiteSpace(res.OutputText))
            {
                AppendLog(res.OutputText);
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed) AppendLog($"✗ 后台接力异常：{ex.Message}");
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
        }
    }

    private void HandleGeminiWebRelay()
    {
        PersistRelayPrefs();
        GeminiRelayPacket packet;
        try
        {
            packet = GeminiRelayService.BuildAndWriteHandoffPacket(
                _workspaceBox.Text.Trim(),
                GetSelectedSession(),
                _nextTaskBox.Text,
                writeFile: true);
        }
        catch (Exception ex)
        {
            AppendLog($"✗ 生成 HANDOFF.md 失败：{ex.Message}");
            return;
        }

        if (TryCopyTextToClipboard(packet.ClipboardPrompt, out var clipErr))
        {
            AppendLog($"✓ 已写入 {packet.HandoffFilePath} 并复制脱敏接力上下文到剪贴板（~{packet.EstimatedTokens} tokens）。");
        }
        else
        {
            AppendLog($"✓ 已写入 {packet.HandoffFilePath}（剪贴板暂不可用：{clipErr}）。");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://gemini.google.com/app",
                UseShellExecute = true
            });
            AppendLog("✓ 已打开 Gemini 网页版，直接按 Ctrl+V 粘贴即可让 Gemini 网页端接力！");
        }
        catch (Exception ex)
        {
            AppendLog($"已准备接力上下文，但打开浏览器失败：{ex.Message}");
        }
    }

    private void HandleToggleMcpServer()
    {
        PersistRelayPrefs();
        if (_mcpServer.IsRunning)
        {
            _mcpServer.Stop();
            SyncMcpUi();
            return;
        }

        var ws = _workspaceBox.Text.Trim();
        if (!Directory.Exists(ws))
        {
            AppendLog("✗ 请先选择一个存在的项目工作目录后再启动本地 MCP 桥。");
            return;
        }

        _mcpServer.SetMountedWorkspaces([ws]);
        var (ok, msg) = _mcpServer.Start(_settings.GeminiMcpPort);
        AppendLog((ok ? "✓ " : "✗ ") + msg);
        SyncMcpUi();
    }

    private void HandleToggleCloudflareTunnel()
    {
        PersistRelayPrefs();
        if (_mcpServer.IsTunnelRunning)
        {
            _mcpServer.StopTunnel();
            AppendLog("已停止 Cloudflare 隧道。");
            SyncMcpUi();
            return;
        }

        var ws = _workspaceBox.Text.Trim();
        if (Directory.Exists(ws))
        {
            _mcpServer.SetMountedWorkspaces([ws]);
        }

        var (ok, msg) = _mcpServer.StartCloudflareTunnel();
        AppendLog((ok ? "✓ " : "✗ ") + msg);
        SyncMcpUi();
    }

    private async Task HandleGeminiApiRelayAsync()
    {
        PersistRelayPrefs();
        SetBusy(true);
        _opCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var model = string.IsNullOrWhiteSpace(_modelBox.Text) ? "gemini-2.5-pro" : _modelBox.Text.Trim();
        AppendLog($"▶ 正在调用 Gemini API ({model}) 接力推演…");
        try
        {
            var res = await Task.Run(() => GeminiRelayService.ExecuteGeminiApiRelayAsync(
                _workspaceBox.Text.Trim(),
                GetSelectedSession(),
                _nextTaskBox.Text,
                _apiKeyBox.Text,
                model,
                _opCts.Token));
            if (IsDisposed) return;
            AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
            if (!string.IsNullOrWhiteSpace(res.OutputText))
            {
                AppendLog(res.OutputText);
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed) AppendLog($"✗ Gemini API 接力异常：{ex.Message}");
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
        }
    }

    private void HandleTakebackToAntigravity()
    {
        try
        {
            var summary = GeminiRelayService.BuildTakebackSummaryForAntigravity(_workspaceBox.Text.Trim());
            if (TryCopyTextToClipboard(summary, out var clipErr))
            {
                AppendLog("✓ 已生成「交回反重力」收工回执并复制到剪贴板！等反重力额度恢复后，直接 Ctrl+V 粘贴即可无缝接回。");
            }
            else
            {
                AppendLog($"✗ 已生成回执但复制剪贴板失败：{clipErr}");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"✗ 生成「交回反重力」回执失败：{ex.Message}");
        }
    }

    private static bool TryCopyTextToClipboard(string text, out string? error)
    {
        error = null;
        try
        {
            Clipboard.SetDataObject(text, true, retryTimes: 5, retryDelay: 40);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void SyncMcpUi()
    {
        if (IsDisposed) return;
        _mcpToggleBtn.Text = _mcpServer.IsRunning ? "⏹ 停止本地 MCP 桥" : "🔌 启动本地 MCP 桥";
        _tunnelToggleBtn.Text = _mcpServer.IsTunnelRunning ? "⏹ 停止公网隧道" : "☁ 公网 HTTPS 隧道";
        _mcpUrlBox.Text = !string.IsNullOrWhiteSpace(_mcpServer.PublicTunnelUrl)
            ? $"{_mcpServer.PublicTunnelUrl}/mcp"
            : _mcpServer.LocalEndpointUrl;
    }

    private void OnMcpLog(object? sender, string msg)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => AppendLog(msg)); } catch { }
    }

    private void OnTunnelReady(object? sender, string url)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                SyncMcpUi();
                AppendLog($"✓ 可在 Gemini 网页版「自定义应用 / MCP」中填入：{url}");
            });
        }
        catch
        {
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        _cliInteractiveBtn.Enabled = !busy;
        _cliHeadlessBtn.Enabled = !busy;
        _apiRelayBtn.Enabled = !busy;
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        _logBox.AppendText(line);
    }

    private Label MakeLabel(string text, int x, int y) => new()
    {
        Text = text,
        ForeColor = _palette.TextSecondary,
        AutoSize = true,
        Location = new Point(x, y)
    };

    private Label MakeSectionLabel(string text, int x, int y) => new()
    {
        Text = text,
        Font = UiTypography.CreatePointFont(9.2f, bold: true),
        ForeColor = _palette.TextPrimary,
        AutoSize = true,
        Location = new Point(x, y)
    };

    private void StyleBtn(Button btn, string text, int x, int y, int w, int h, bool accent)
    {
        btn.Text = text;
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = accent ? _palette.AccentAntigravity : _palette.Border;
        btn.BackColor = accent ? _palette.AccentAntigravity : _palette.CardBackground;
        btn.ForeColor = accent ? Color.White : _palette.TextPrimary;
        btn.Font = UiTypography.CreatePointFont(9f, bold: accent);
        btn.SetBounds(x, y, w, h);
        btn.Cursor = Cursors.Hand;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previewDebounceTimer.Stop();
            _previewDebounceTimer.Dispose();
            _mcpServer.LogEmitted -= OnMcpLog;
            _mcpServer.PublicTunnelReady -= OnTunnelReady;
            try { _loadCts?.Cancel(); } catch { }
            _loadCts?.Dispose();
            try { _opCts?.Cancel(); } catch { }
            _opCts?.Dispose();
            Region?.Dispose();
        }

        base.Dispose(disposing);
    }
}
