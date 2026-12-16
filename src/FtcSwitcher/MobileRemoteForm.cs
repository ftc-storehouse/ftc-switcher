using System.Diagnostics;

namespace FtcSwitcher;

/// <summary>
/// Desktop control center for Mobile Remote Control (Orca-style):
/// live QR pairing, Cloudflare Tunnel (Quick &amp; Named), 4-CLI readiness status, Feishu/Bark/ntfy push config, and paired devices.
/// </summary>
internal sealed class MobileRemoteForm : ModernFormBase
{
    private readonly SwitcherSettings _settings;
    private readonly MobileRemoteServer _server;
    private readonly string? _appDataOverride;

    private readonly PictureBox _qrBox = new();
    private readonly Label _qrHintLabel = new();
    private readonly Label _pinLabel = new();
    private readonly Label _cliSummaryLabel = new();
    private readonly Label _notifyChannelLabel = new();
    private readonly TextBox _urlBox = new();
    private readonly TextBox _tunnelTokenBox = new();
    private readonly TextBox _publicUrlBox = new();
    private readonly TextBox _webhookUrlBox = new();
    private readonly TextBox _webhookSecretBox = new();
    private readonly TextBox _logBox = new();
    private readonly ListBox _devicesList = new();
    private readonly CheckBox _allowLanCheck = new();
    private readonly CheckBox _autoStartCheck = new();
    private readonly CheckBox _notifyAgentCheck = new();
    private readonly CheckBox _notifyQuotaCheck = new();

    private readonly Button _serverToggleBtn, _tunnelToggleBtn, _installCfBtn, _rotatePairBtn, _copyLinkBtn, _openBrowserBtn;
    private readonly Button _saveConfigBtn, _testNotifyBtn, _revokeOneBtn, _revokeAllBtn;

    private List<PairedMobileDevice> _devices = [];
    private Bitmap? _qrBitmap;

    public MobileRemoteForm(SwitcherSettings settings, SwitcherPalette palette, MobileRemoteServer server, string? appDataOverride = null) : base(palette)
    {
        _settings = settings;
        _server = server;
        _appDataOverride = appDataOverride;
        ShowInTaskbar = true;
        DragHeaderHeight = 58;
        Font = UiTypography.CreatePointFont(9.5f);
        Text = "FTC Switcher · 手机远程控制中心 (Orca 模式)";
        ClientSize = new Size(S(840), S(680));

        _serverToggleBtn = MakeFlatButton("▶ 启动手机服务", true, Palette.AccentGateway);
        _tunnelToggleBtn = MakeFlatButton("☁ 开启 Cloudflare 隧道", true, Palette.AccentAntigravity);
        _installCfBtn = MakeFlatButton("⬇ 安装 cloudflared");
        _rotatePairBtn = MakeFlatButton("🔄 换配对码");
        _copyLinkBtn = MakeFlatButton("📋 复制链接");
        _openBrowserBtn = MakeFlatButton("🌐 打开");
        _saveConfigBtn = MakeFlatButton("💾 保存配置", true, Palette.AccentGateway);
        _testNotifyBtn = MakeFlatButton("🔔 测试推送");
        _revokeOneBtn = MakeFlatButton("踢下线");
        _revokeAllBtn = MakeFlatButton("全部注销");

        BuildUi();

        _server.LogEmitted += OnServerLog;
        _server.PublicTunnelReady += OnTunnelReady;
        _server.DevicesChanged += OnDevicesChanged;
        _server.StatusChanged += OnStatusChanged;

        LoadSettingsToInputs();
        RefreshAllUi();
    }

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        var header = new Panel { Bounds = new Rectangle(0, 0, ClientSize.Width, S(62)), BackColor = Palette.Surface };
        header.Paint += (_, e) =>
        {
            e.Graphics.DrawLine(UiPaintCache.Pen(Palette.Border), 0, header.Height - 1, header.Width, header.Height - 1);
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(S(20), S(14), S(4), S(34)), Palette.AccentGateway, Color.Transparent, S(2));
        };
        header.Controls.Add(new Label { Text = "手机远程控制中心（类 Orca 模式）", Font = UiTypography.CreatePointFont(13f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(S(32), S(11)) });
        header.Controls.Add(new Label { Text = "手机扫码控制切号/额度/多开 · 托管 Codex / Gemini / Claude Code / DeepSeek Harness · Cloudflare Tunnel 外网直连", Font = UiTypography.CreatePointFont(8.7f), ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(S(32), S(36)) });
        var closeBtn = new Button { Text = "✕", FlatStyle = FlatStyle.Flat, ForeColor = Palette.TextSecondary, Size = new Size(S(34), S(34)), Location = new Point(ClientSize.Width - S(46), S(14)), Cursor = Cursors.Hand };
        closeBtn.FlatAppearance.BorderSize = 0; closeBtn.FlatAppearance.MouseOverBackColor = Palette.SurfaceHover;
        closeBtn.Click += (_, _) => Close();
        header.Controls.Add(closeBtn);
        Controls.Add(header);

        int pad = S(20), top = S(74);
        int leftW = S(276);
        int rightX = pad + leftW + S(18);
        int rightW = ClientSize.Width - rightX - pad;

        // ===== Left Column: QR Pairing + Tunnel Controls =====
        var qrPanel = new Panel { Bounds = new Rectangle(pad, top, leftW, S(268)), BackColor = Color.White };
        qrPanel.Paint += (_, e) => e.Graphics.DrawRectangle(UiPaintCache.Pen(Palette.Border), 0, 0, qrPanel.Width - 1, qrPanel.Height - 1);
        _qrBox.Bounds = new Rectangle(S(14), S(14), leftW - S(28), S(240));
        _qrBox.SizeMode = PictureBoxSizeMode.Zoom;
        _qrBox.BackColor = Color.White;
        _qrHintLabel.Bounds = new Rectangle(S(16), S(90), leftW - S(32), S(86));
        _qrHintLabel.TextAlign = ContentAlignment.MiddleCenter;
        _qrHintLabel.ForeColor = Color.FromArgb(71, 85, 105);
        _qrHintLabel.BackColor = Color.White;
        _qrHintLabel.Text = "点击下方「启动手机服务」\n生成扫码配对二维码";
        qrPanel.Controls.Add(_qrBox);
        qrPanel.Controls.Add(_qrHintLabel);
        _qrHintLabel.BringToFront();
        Controls.Add(qrPanel);

        int ly = top + S(278);
        _pinLabel.Bounds = new Rectangle(pad, ly, leftW, S(24));
        _pinLabel.Font = UiTypography.CreatePointFont(10.5f, true);
        _pinLabel.ForeColor = Palette.AccentGateway;
        _pinLabel.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(_pinLabel);
        ly += S(28);

        PlaceBtn(_rotatePairBtn, pad, ly, (leftW - S(8)) / 2, S(30), () => { _server.RotatePairingCode(); AppendLog("已刷新一次性配对码与二维码。"); RefreshAllUi(); });
        PlaceBtn(_copyLinkBtn, pad + (leftW - S(8)) / 2 + S(8), ly, leftW - (leftW - S(8)) / 2 - S(8), S(30), CopyPairingUrl);
        ly += S(38);

        PlaceBtn(_serverToggleBtn, pad, ly, leftW, S(36), ToggleServer);
        ly += S(44);
        PlaceBtn(_tunnelToggleBtn, pad, ly, leftW, S(36), ToggleTunnel);
        ly += S(44);
        PlaceBtn(_installCfBtn, pad, ly, leftW, S(30), InstallCloudflaredAsync);
        ly += S(38);

        _allowLanCheck.Text = "允许局域网 / Tailscale 访问 (0.0.0.0)";
        _allowLanCheck.ForeColor = Palette.TextSecondary; _allowLanCheck.AutoSize = true; _allowLanCheck.Location = new Point(pad, ly);
        _allowLanCheck.CheckedChanged += (_, _) => { _settings.MobileRemoteAllowLan = _allowLanCheck.Checked; _settings.TrySave(_appDataOverride); };
        Controls.Add(_allowLanCheck);
        ly += S(26);

        _autoStartCheck.Text = "启动软件时自动开启手机控制与隧道";
        _autoStartCheck.ForeColor = Palette.TextSecondary; _autoStartCheck.AutoSize = true; _autoStartCheck.Location = new Point(pad, ly);
        _autoStartCheck.CheckedChanged += (_, _) => { _settings.MobileRemoteAutoStart = _autoStartCheck.Checked; _settings.TrySave(_appDataOverride); };
        Controls.Add(_autoStartCheck);

        // ===== Right Column: URL, CLIs, Notifications, Paired Devices, Logs =====
        int ry = top;
        Controls.Add(SecLbl("1. 手机访问地址（Cloudflare HTTPS / 局域网）", rightX, ry)); ry += S(22);
        _urlBox.ReadOnly = true; _urlBox.Font = new Font(UiTypography.MonoFamilyName, 8.6f);
        var urlWrap = WrapRoundedInput(_urlBox, 7, new Padding(8, 6, 8, 5));
        urlWrap.SetBounds(rightX, ry, rightW - S(74), S(30)); Controls.Add(urlWrap);
        PlaceBtn(_openBrowserBtn, rightX + rightW - S(66), ry, S(66), S(30), () =>
        {
            var u = _server.GetPairingUrl();
            if (!string.IsNullOrWhiteSpace(u)) try { Process.Start(new ProcessStartInfo { FileName = u, UseShellExecute = true }); } catch { }
        });
        ry += S(38);

        Controls.Add(Lbl("固定隧道(可选)：", rightX, ry + S(6)));
        _tunnelTokenBox.UseSystemPasswordChar = true; _tunnelTokenBox.PlaceholderText = "Cloudflare Named Tunnel Token（留空用免账号临时隧道）";
        var tokWrap = WrapRoundedInput(_tunnelTokenBox, 7, new Padding(8, 5, 8, 5));
        tokWrap.SetBounds(rightX + S(104), ry, rightW - S(278), S(28)); Controls.Add(tokWrap);
        _publicUrlBox.PlaceholderText = "https://固定域名";
        var pubWrap = WrapRoundedInput(_publicUrlBox, 7, new Padding(8, 5, 8, 5));
        pubWrap.SetBounds(rightX + rightW - S(166), ry, S(166), S(28)); Controls.Add(pubWrap);
        ry += S(38);

        Controls.Add(SecLbl("2. 二期托管 CLI 引擎状态（支持 Git Worktree 隔离与实时 Diff）", rightX, ry)); ry += S(21);
        _cliSummaryLabel.Bounds = new Rectangle(rightX, ry, rightW, S(24));
        _cliSummaryLabel.Font = UiTypography.CreatePointFont(8.8f);
        _cliSummaryLabel.ForeColor = Palette.TextSecondary;
        Controls.Add(_cliSummaryLabel);
        ry += S(30);

        Controls.Add(SecLbl("3. 手机推送通知（推荐飞书机器人 Webhook · 自动兼容 Bark / ntfy / 钉钉）", rightX, ry)); ry += S(22);
        Controls.Add(Lbl("Webhook：", rightX, ry + S(6)));
        _webhookUrlBox.PlaceholderText = "https://open.feishu.cn/open-apis/bot/v2/hook/... （或 Bark / ntfy 地址）";
        _webhookUrlBox.TextChanged += (_, _) => UpdateNotifyChannelHint();
        var whWrap = WrapRoundedInput(_webhookUrlBox, 7, new Padding(8, 5, 8, 5));
        whWrap.SetBounds(rightX + S(74), ry, rightW - S(74), S(30)); Controls.Add(whWrap);
        ry += S(36);

        Controls.Add(Lbl("签名密钥：", rightX, ry + S(6)));
        _webhookSecretBox.UseSystemPasswordChar = true; _webhookSecretBox.PlaceholderText = "可选：飞书签名校验密钥 / 钉钉加签 / ntfy Token";
        var secWrap = WrapRoundedInput(_webhookSecretBox, 7, new Padding(8, 5, 8, 5));
        secWrap.SetBounds(rightX + S(74), ry, rightW - S(268), S(28)); Controls.Add(secWrap);
        PlaceBtn(_saveConfigBtn, rightX + rightW - S(186), ry - S(1), S(90), S(30), SaveAllSettings);
        PlaceBtn(_testNotifyBtn, rightX + rightW - S(90), ry - S(1), S(90), S(30), () => _ = TestNotifyAsync());
        ry += S(34);

        _notifyChannelLabel.Bounds = new Rectangle(rightX, ry, rightW, S(18));
        _notifyChannelLabel.Font = UiTypography.CreatePointFont(8.2f);
        _notifyChannelLabel.ForeColor = Palette.TextSecondary;
        Controls.Add(_notifyChannelLabel);
        ry += S(20);

        _notifyAgentCheck.Text = "Agent 任务完成/异常推送"; _notifyAgentCheck.ForeColor = Palette.TextSecondary; _notifyAgentCheck.AutoSize = true; _notifyAgentCheck.Location = new Point(rightX, ry);
        _notifyQuotaCheck.Text = "账号额度归零推送"; _notifyQuotaCheck.ForeColor = Palette.TextSecondary; _notifyQuotaCheck.AutoSize = true; _notifyQuotaCheck.Location = new Point(rightX + S(190), ry);
        Controls.AddRange([_notifyAgentCheck, _notifyQuotaCheck]);
        ry += S(28);

        Controls.Add(SecLbl("4. 已配对手机设备", rightX, ry));
        PlaceBtn(_revokeOneBtn, rightX + rightW - S(146), ry - S(4), S(68), S(24), RevokeSelectedDevice);
        PlaceBtn(_revokeAllBtn, rightX + rightW - S(72), ry - S(4), S(72), S(24), () => { var n = _server.RevokeAllDevices(); AppendLog(n > 0 ? $"已注销全部 {n} 台设备。" : "当前无已配对设备。"); });
        ry += S(24);

        _devicesList.BackColor = Palette.CardBackground; _devicesList.ForeColor = Palette.TextPrimary; _devicesList.BorderStyle = BorderStyle.FixedSingle;
        _devicesList.Font = UiTypography.CreatePointFont(8.8f);
        _devicesList.SetBounds(rightX, ry, rightW, S(86));
        Controls.Add(_devicesList);
        ry += S(94);

        Controls.Add(SecLbl("运行日志", rightX, ry)); ry += S(20);
        _logBox.Multiline = true; _logBox.ReadOnly = true; _logBox.ScrollBars = ScrollBars.Vertical; _logBox.Font = new Font(UiTypography.MonoFamilyName, 8.4f);
        var logWrap = WrapRoundedInput(_logBox, 8, new Padding(8, 6, 8, 6));
        logWrap.SetBounds(rightX, ry, rightW, ClientSize.Height - ry - S(16));
        Controls.Add(logWrap);
    }

    private void PlaceBtn(Button btn, int x, int y, int w, int h, Action onClick)
    {
        btn.Font = UiTypography.CreatePointFont(8.8f, btn == _serverToggleBtn || btn == _tunnelToggleBtn);
        btn.SetBounds(x, y, w, h);
        btn.Click += (_, _) => onClick();
        Controls.Add(btn);
    }

    private Label Lbl(string t, int x, int y) => new() { Text = t, ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(x, y) };
    private Label SecLbl(string t, int x, int y) => new() { Text = t, Font = UiTypography.CreatePointFont(9.1f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(x, y) };

    private void LoadSettingsToInputs()
    {
        _allowLanCheck.Checked = _settings.MobileRemoteAllowLan;
        _autoStartCheck.Checked = _settings.MobileRemoteAutoStart;
        _tunnelTokenBox.Text = _settings.MobileRemoteTunnelToken ?? "";
        _publicUrlBox.Text = _settings.MobileRemotePublicBaseUrl ?? "";
        _webhookUrlBox.Text = _settings.MobileNotifyWebhookUrl ?? "";
        _webhookSecretBox.Text = _settings.MobileNotifyWebhookSecret ?? "";
        _notifyAgentCheck.Checked = _settings.MobileNotifyOnAgentFinish;
        _notifyQuotaCheck.Checked = _settings.MobileNotifyOnQuotaZero;
        UpdateNotifyChannelHint();
    }

    private void SaveAllSettings()
    {
        _settings.MobileRemoteAllowLan = _allowLanCheck.Checked;
        _settings.MobileRemoteAutoStart = _autoStartCheck.Checked;
        _settings.MobileRemoteTunnelToken = _tunnelTokenBox.Text.Trim();
        _settings.MobileRemotePublicBaseUrl = _publicUrlBox.Text.Trim();
        _settings.MobileNotifyWebhookUrl = _webhookUrlBox.Text.Trim();
        _settings.MobileNotifyWebhookSecret = _webhookSecretBox.Text.Trim();
        _settings.MobileNotifyOnAgentFinish = _notifyAgentCheck.Checked;
        _settings.MobileNotifyOnQuotaZero = _notifyQuotaCheck.Checked;
        _settings.TrySave(_appDataOverride);
        UpdateNotifyChannelHint();
        AppendLog("✓ 已保存手机控制与通知推送配置。");
    }

    private void UpdateNotifyChannelHint()
    {
        var url = _webhookUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
            _notifyChannelLabel.Text = "推荐飞书：任意飞书群 → 设置 → 群机器人 → 添加自定义机器人 → 复制 Webhook 粘贴即可。";
        else
            _notifyChannelLabel.Text = $"✓ 已自动识别渠道：{MobileNotificationService.FormatChannelLabel(MobileNotificationService.DetectChannel(url))}";
    }

    private void ToggleServer()
    {
        SaveAllSettings();
        if (_server.IsRunning)
        {
            _server.Stop();
        }
        else
        {
            var (ok, msg) = _server.Start(allowLan: _allowLanCheck.Checked);
            AppendLog(msg);
            if (ok && GeminiRelayService.ResolveCloudflaredExecutable() is not null && !_server.IsTunnelRunning)
            {
                var (_, tMsg) = _server.StartCloudflareTunnel();
                AppendLog(tMsg);
            }
        }
        RefreshAllUi();
    }

    private void ToggleTunnel()
    {
        SaveAllSettings();
        if (_server.IsTunnelRunning)
        {
            _server.StopTunnel();
            AppendLog("已关闭 Cloudflare 隧道。");
        }
        else
        {
            var (_, msg) = _server.StartCloudflareTunnel();
            AppendLog(msg);
        }
        RefreshAllUi();
    }

    private async void InstallCloudflaredAsync()
    {
        _installCfBtn.Enabled = false;
        _installCfBtn.Text = "正在安装 cloudflared…";
        AppendLog("正在通过 winget 安装 Cloudflare.cloudflared，请稍候…");
        try
        {
            var (ok, outMsg) = await Task.Run(() =>
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = "install --id Cloudflare.cloudflared -e --accept-source-agreements --accept-package-agreements",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p is null) return (false, "未检测到 winget。");
                var so = p.StandardOutput.ReadToEnd();
                var se = p.StandardError.ReadToEnd();
                p.WaitForExit(180000);
                return (p.ExitCode == 0, string.IsNullOrWhiteSpace(se) ? so : se);
            });
            AppendLog(ok ? "✓ cloudflared 安装完成！请点击「开启 Cloudflare 隧道」。" : $"安装提示：{outMsg.Trim()}");
        }
        catch (Exception ex) { AppendLog($"安装 cloudflared 失败：{ex.Message}"); }
        finally
        {
            if (!IsDisposed)
            {
                _installCfBtn.Enabled = true;
                _installCfBtn.Text = "⬇ 安装 cloudflared";
                RefreshAllUi();
            }
        }
    }

    private void CopyPairingUrl()
    {
        var u = _server.GetPairingUrl();
        if (string.IsNullOrWhiteSpace(u)) { AppendLog("请先启动手机服务。"); return; }
        try { Clipboard.SetText(u); AppendLog($"✓ 已复制一次性配对链接：{u}"); }
        catch (Exception ex) { AppendLog($"复制失败：{ex.Message}"); }
    }

    private async Task TestNotifyAsync()
    {
        SaveAllSettings();
        _testNotifyBtn.Enabled = false;
        try
        {
            var res = await _server.SendNotificationAsync(
                "📱 FTC Switcher 手机推送测试成功",
                "已打通桌面端到手机的通知闭环！后续 Agent 任务完成或账号额度归零时将自动推送到这里。",
                MobileNotifyLevel.Success);
            AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
        }
        finally { if (!IsDisposed) _testNotifyBtn.Enabled = true; }
    }

    private void RevokeSelectedDevice()
    {
        var idx = _devicesList.SelectedIndex;
        if (idx < 0 || idx >= _devices.Count) { AppendLog("请先在列表中选择一台设备。"); return; }
        _server.RevokeDevice(_devices[idx].DeviceId);
        RefreshAllUi();
    }

    private void RefreshAllUi()
    {
        if (IsDisposed) return;

        var running = _server.IsRunning;
        var tunnelRunning = _server.IsTunnelRunning;
        var hasCf = !string.IsNullOrWhiteSpace(GeminiRelayService.ResolveCloudflaredExecutable());

        _serverToggleBtn.Text = running ? $"⏹ 停止手机服务 (:{_server.Port})" : "▶ 启动手机服务";
        _tunnelToggleBtn.Text = tunnelRunning ? "⏹ 关闭 Cloudflare 隧道" : "☁ 开启 Cloudflare 隧道";
        _installCfBtn.Visible = !hasCf;

        var clis = MobileAgentSessionManager.DetectInstalledAgents();
        _cliSummaryLabel.Text = string.Join("  ", clis.Select(c => $"{(c.Installed ? "●" : "○")} {c.ShortLabel}"));

        _urlBox.Text = running ? _server.GetBestBaseUrl() : "服务未启动";
        _pinLabel.Text = running ? $"6 位配对 PIN：{_server.PairingPin}" : "启动服务后生成配对码";

        var pairUrl = running ? _server.GetPairingUrl() : string.Empty;
        if (!string.IsNullOrWhiteSpace(pairUrl))
        {
            try
            {
                var nextBmp = QrCodeMatrix.Encode(pairUrl).RenderBitmap(S(240));
                _qrBox.Image = nextBmp;
                _qrBitmap?.Dispose();
                _qrBitmap = nextBmp;
                _qrHintLabel.Visible = false;
            }
            catch (Exception ex)
            {
                _qrHintLabel.Text = $"二维码生成失败：\n{ex.Message}";
                _qrHintLabel.Visible = true;
            }
        }
        else
        {
            _qrBox.Image = null;
            _qrHintLabel.Visible = true;
        }

        _devices = _server.ListPairedDevices().ToList();
        _devicesList.BeginUpdate();
        _devicesList.Items.Clear();
        if (_devices.Count == 0)
            _devicesList.Items.Add("（暂无已配对手机，用手机扫描左侧二维码即可连接）");
        else
            foreach (var d in _devices)
                _devicesList.Items.Add($"{d.Label} [{d.DeviceId}] · 最近活跃 {d.LastSeenUtc.ToLocalTime():MM-dd HH:mm} · IP {d.LastIp}");
        _devicesList.EndUpdate();
    }

    private void OnServerLog(object? s, string msg) => InvokeSafe(() => AppendLog(msg));
    private void OnTunnelReady(object? s, string url) => InvokeSafe(() => { AppendLog($"✓ 外网隧道已就绪，二维码已自动更新为：{url}"); RefreshAllUi(); });
    private void OnDevicesChanged(object? s, EventArgs e) => InvokeSafe(RefreshAllUi);
    private void OnStatusChanged(object? s, EventArgs e) => InvokeSafe(RefreshAllUi);

    private void AppendLog(string line)
    {
        if (IsDisposed) return;
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
    }

    private void InvokeSafe(Action a)
    {
        if (IsDisposed) return;
        if (InvokeRequired) try { BeginInvoke(a); } catch { }
        else a();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _server.LogEmitted -= OnServerLog;
        _server.PublicTunnelReady -= OnTunnelReady;
        _server.DevicesChanged -= OnDevicesChanged;
        _server.StatusChanged -= OnStatusChanged;
        _qrBox.Image = null;
        _qrBitmap?.Dispose();
        _qrBitmap = null;
        base.OnFormClosed(e);
    }
}
