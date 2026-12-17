using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Desktop control center for Mobile Remote Control (Scheme C v3.4):
/// Ed25519 lifelong QR pairing, 4-tier routing (LAN UDP / Tailscale·ZeroTier / WebRTC P2P+TURN / Fixed Named Tunnel),
/// ConPTY &amp; on-demand DXGI/MF H.264 stream status, notifications, and paired devices.
/// </summary>
internal sealed class MobileRemoteForm : ModernFormBase
{
    private readonly SwitcherSettings _settings;
    private readonly MobileRemoteServer _server;
    private readonly string? _appDataOverride;

    private readonly PictureBox _qrBox = new();
    private readonly Label _qrHintLabel = new();
    private readonly Label _pinLabel = new();
    private readonly Label _routeSummaryLabel = new();
    private readonly Label _cliSummaryLabel = new();
    private readonly Label _notifyChannelLabel = new();
    private readonly TextBox _urlBox = new();
    private readonly TextBox _signalUrlBox = new();
    private readonly TextBox _turnUrlBox = new();
    private readonly TextBox _turnUserBox = new();
    private readonly TextBox _turnPassBox = new();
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

    private readonly Button _serverToggleBtn, _tunnelToggleBtn, _installCfBtn, _rotatePairBtn, _copyLinkBtn, _openEmergencyBtn;
    private readonly Button _saveConfigBtn, _testNotifyBtn, _revokeOneBtn, _revokeAllBtn;

    private List<PairedMobileDevice> _devices = [];
    private Bitmap? _qrBitmap;

    public MobileRemoteForm(SwitcherSettings settings, SwitcherPalette palette, MobileRemoteServer server, string? appDataOverride = null) : base(palette)
    {
        _settings = settings;
        _server = server;
        _appDataOverride = appDataOverride;
        CornerStyle = settings.CornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        Opacity = Math.Clamp(settings.UiWindowOpacityPercent, 75, 100) / 100.0;
        ShowInTaskbar = true;
        DragHeaderHeight = 62;
        Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        Text = "FTC Switcher · 手机远程控制中心 (v3.4 旗舰远控)";
        ClientSize = new Size(S(880), S(748));

        _serverToggleBtn = MakeFlatButton("▶ 启动手机服务", true, Palette.AccentGateway);
        _tunnelToggleBtn = MakeFlatButton("◉ 启动固定域名 443 隧道", true, Palette.AccentAntigravity);
        _installCfBtn = MakeFlatButton("↓ 安装 cloudflared");
        _rotatePairBtn = MakeFlatButton("↻ 换配对码");
        _copyLinkBtn = MakeFlatButton("◈ 复制配对URI");
        _openEmergencyBtn = MakeFlatButton("↗ 应急页");
        _saveConfigBtn = MakeFlatButton("✓ 保存配置", true, Palette.AccentAntigravity);
        _testNotifyBtn = MakeFlatButton("✦ 测试推送");
        _revokeOneBtn = MakeFlatButton("踢下线");
        _revokeAllBtn = MakeFlatButton("全部注销", danger: true);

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
        Controls.Add(CreateModernHeader(
            "手机远程控制中心（Ed25519 持久配对 · 四级自动路由）",
            "Android 旗舰端一次扫码终身免扫 · WebSocket/ConPTY 真终端 · 按需 60fps DXGI/H.264 实景直控（闲置 0 显存 0 内存）",
            Palette.AccentAntigravity, heightDip: 62));

        int pad = S(18), top = S(72);
        int leftW = S(276);
        int rightX = pad + leftW + S(18);
        int rightW = ClientSize.Width - rightX - pad;

        // ===== Left Column: Rounded QR Card + Controls =====
        var qrPanel = new Panel { Bounds = new Rectangle(pad, top, leftW, S(268)), BackColor = Palette.Surface, Tag = "themed_surface" };
        qrPanel.Paint += (_, e) =>
        {
            e.Graphics.Clear(Palette.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, qrPanel.Width - 1, qrPanel.Height - 1), Color.White, Palette.Border, CardR);
        };
        _qrBox.Bounds = new Rectangle(S(14), S(14), leftW - S(28), S(240));
        _qrBox.SizeMode = PictureBoxSizeMode.Zoom;
        _qrBox.BackColor = Color.White;
        _qrHintLabel.Bounds = new Rectangle(S(16), S(86), leftW - S(32), S(92));
        _qrHintLabel.TextAlign = ContentAlignment.MiddleCenter;
        _qrHintLabel.ForeColor = Color.FromArgb(71, 85, 105);
        _qrHintLabel.BackColor = Color.White;
        _qrHintLabel.Text = "点击「启动手机服务」\n生成 Ed25519 终身配对二维码";
        qrPanel.Controls.Add(_qrBox);
        qrPanel.Controls.Add(_qrHintLabel);
        _qrHintLabel.BringToFront();
        Controls.Add(qrPanel);

        int ly = top + S(276);
        _pinLabel.Bounds = new Rectangle(pad, ly, leftW, S(22));
        _pinLabel.Font = UiTypography.CreatePointFont(10.0f, true);
        _pinLabel.ForeColor = Palette.AccentGateway;
        _pinLabel.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(_pinLabel);
        ly += S(26);

        PlaceBtn(_rotatePairBtn, pad, ly, (leftW - S(8)) / 2, S(30), () => { _server.RotatePairingCode(); AppendLog("已刷新一次性配对码与多路由二维码。"); RefreshAllUi(); });
        PlaceBtn(_copyLinkBtn, pad + (leftW - S(8)) / 2 + S(8), ly, leftW - (leftW - S(8)) / 2 - S(8), S(30), CopyPairingUrl);
        ly += S(38);

        PlaceBtn(_serverToggleBtn, pad, ly, leftW, S(36), ToggleServer);
        ly += S(44);
        PlaceBtn(_tunnelToggleBtn, pad, ly, leftW, S(34), ToggleTunnel);
        ly += S(40);
        PlaceBtn(_installCfBtn, pad, ly, leftW, S(28), InstallCloudflaredAsync);
        ly += S(36);

        _allowLanCheck.Text = "允许局域网 UDP 发现 & Tailscale/ZeroTier";
        _allowLanCheck.ForeColor = Palette.TextSecondary; _allowLanCheck.AutoSize = true; _allowLanCheck.Location = new Point(pad, ly);
        _allowLanCheck.CheckedChanged += (_, _) => { _settings.MobileRemoteAllowLan = _allowLanCheck.Checked; _settings.TrySave(_appDataOverride); };
        Controls.Add(_allowLanCheck);
        ly += S(24);

        _autoStartCheck.Text = "开机自动启动手机远控底座";
        _autoStartCheck.ForeColor = Palette.TextSecondary; _autoStartCheck.AutoSize = true; _autoStartCheck.Location = new Point(pad, ly);
        _autoStartCheck.CheckedChanged += (_, _) => { _settings.MobileRemoteAutoStart = _autoStartCheck.Checked; _settings.TrySave(_appDataOverride); };
        Controls.Add(_autoStartCheck);
        ly += S(30);

        _routeSummaryLabel.Bounds = new Rectangle(pad, ly, leftW, S(130));
        _routeSummaryLabel.Font = UiTypography.CreatePointFont(8.5f);
        _routeSummaryLabel.ForeColor = Palette.TextSecondary;
        Controls.Add(_routeSummaryLabel);

        // ===== Right Column: 4-Tier Routes, CLIs, Notifications, Devices, Logs =====
        int ry = top;
        Controls.Add(SecLbl("1. 四级路由主地址 & 极简应急页（已彻底废弃 trycloudflare.com 临时域名）", rightX, ry)); ry += S(22);
        _urlBox.ReadOnly = true; _urlBox.Font = new Font(UiTypography.MonoFamilyName, 8.6f);
        var urlWrap = WrapRoundedInput(_urlBox, 7, new Padding(8, 5, 8, 5));
        urlWrap.SetBounds(rightX, ry, rightW - S(80), S(28)); Controls.Add(urlWrap);
        PlaceBtn(_openEmergencyBtn, rightX + rightW - S(72), ry, S(72), S(28), () =>
        {
            var u = _server.GetEmergencyWebUrl();
            if (!string.IsNullOrWhiteSpace(u)) try { Process.Start(new ProcessStartInfo { FileName = u, UseShellExecute = true }); } catch { }
        });
        ry += S(34);

        Controls.Add(Lbl("T3 信令 WSS：", rightX, ry + S(5)));
        _signalUrlBox.PlaceholderText = "可选：wss://你的VPS:8799/?token=...（见 deploy/remote-relay 一键部署）";
        var sigWrap = WrapRoundedInput(_signalUrlBox, 7, new Padding(8, 4, 8, 4));
        sigWrap.SetBounds(rightX + S(96), ry, rightW - S(96), S(26)); Controls.Add(sigWrap);
        ry += S(32);

        Controls.Add(Lbl("T3 国内 TURN：", rightX, ry + S(5)));
        _turnUrlBox.PlaceholderText = "turn:IP:3478";
        var turnWrap = WrapRoundedInput(_turnUrlBox, 7, new Padding(6, 4, 6, 4));
        turnWrap.SetBounds(rightX + S(96), ry, S(168), S(26)); Controls.Add(turnWrap);
        _turnUserBox.PlaceholderText = "TURN账号";
        var tuWrap = WrapRoundedInput(_turnUserBox, 7, new Padding(6, 4, 6, 4));
        tuWrap.SetBounds(rightX + S(270), ry, S(110), S(26)); Controls.Add(tuWrap);
        _turnPassBox.UseSystemPasswordChar = true; _turnPassBox.PlaceholderText = "TURN密码";
        var tpWrap = WrapRoundedInput(_turnPassBox, 7, new Padding(6, 4, 6, 4));
        tpWrap.SetBounds(rightX + S(386), ry, rightW - S(386), S(26)); Controls.Add(tpWrap);
        ry += S(32);

        Controls.Add(Lbl("T4 固定隧道：", rightX, ry + S(5)));
        _tunnelTokenBox.UseSystemPasswordChar = true; _tunnelTokenBox.PlaceholderText = "Cloudflare Named Tunnel Token（443 WSS 终极保底）";
        var tokWrap = WrapRoundedInput(_tunnelTokenBox, 7, new Padding(8, 4, 8, 4));
        tokWrap.SetBounds(rightX + S(96), ry, rightW - S(278), S(26)); Controls.Add(tokWrap);
        _publicUrlBox.PlaceholderText = "https://固定域名";
        var pubWrap = WrapRoundedInput(_publicUrlBox, 7, new Padding(8, 4, 8, 4));
        pubWrap.SetBounds(rightX + rightW - S(176), ry, S(176), S(26)); Controls.Add(pubWrap);
        ry += S(34);

        Controls.Add(SecLbl("2. 托管 Agent 引擎与实时通道状态", rightX, ry)); ry += S(20);
        _cliSummaryLabel.Bounds = new Rectangle(rightX, ry, rightW, S(22));
        _cliSummaryLabel.Font = UiTypography.CreatePointFont(8.8f);
        _cliSummaryLabel.ForeColor = Palette.TextSecondary;
        Controls.Add(_cliSummaryLabel);
        ry += S(28);

        Controls.Add(SecLbl("3. 外部 Webhook 备份推送（Android 原生通知已内置锁屏一键审批）", rightX, ry)); ry += S(21);
        Controls.Add(Lbl("Webhook：", rightX, ry + S(5)));
        _webhookUrlBox.PlaceholderText = "可选：飞书机器人 / Bark / ntfy / 钉钉 Webhook";
        _webhookUrlBox.TextChanged += (_, _) => UpdateNotifyChannelHint();
        var whWrap = WrapRoundedInput(_webhookUrlBox, 7, new Padding(8, 4, 8, 4));
        whWrap.SetBounds(rightX + S(74), ry, rightW - S(74), S(26)); Controls.Add(whWrap);
        ry += S(32);

        Controls.Add(Lbl("签名密钥：", rightX, ry + S(5)));
        _webhookSecretBox.UseSystemPasswordChar = true; _webhookSecretBox.PlaceholderText = "可选：飞书签名密钥 / ntfy Token";
        var secWrap = WrapRoundedInput(_webhookSecretBox, 7, new Padding(8, 4, 8, 4));
        secWrap.SetBounds(rightX + S(74), ry, rightW - S(266), S(26)); Controls.Add(secWrap);
        PlaceBtn(_saveConfigBtn, rightX + rightW - S(186), ry - S(1), S(90), S(28), SaveAllSettings);
        PlaceBtn(_testNotifyBtn, rightX + rightW - S(90), ry - S(1), S(90), S(28), () => _ = TestNotifyAsync());
        ry += S(32);

        _notifyChannelLabel.Bounds = new Rectangle(rightX, ry, rightW, S(18));
        _notifyChannelLabel.Font = UiTypography.CreatePointFont(8.2f);
        _notifyChannelLabel.ForeColor = Palette.TextSecondary;
        Controls.Add(_notifyChannelLabel);
        ry += S(20);

        _notifyAgentCheck.Text = "Agent 完成/异常推送"; _notifyAgentCheck.ForeColor = Palette.TextSecondary; _notifyAgentCheck.AutoSize = true; _notifyAgentCheck.Location = new Point(rightX, ry);
        _notifyQuotaCheck.Text = "额度归零推送"; _notifyQuotaCheck.ForeColor = Palette.TextSecondary; _notifyQuotaCheck.AutoSize = true; _notifyQuotaCheck.Location = new Point(rightX + S(170), ry);
        Controls.AddRange([_notifyAgentCheck, _notifyQuotaCheck]);
        ry += S(26);

        Controls.Add(SecLbl("4. 已配对设备（Ed25519 公钥持久信任）", rightX, ry));
        PlaceBtn(_revokeOneBtn, rightX + rightW - S(146), ry - S(4), S(68), S(24), RevokeSelectedDevice);
        PlaceBtn(_revokeAllBtn, rightX + rightW - S(72), ry - S(4), S(72), S(24), () => { var n = _server.RevokeAllDevices(); AppendLog(n > 0 ? $"已注销全部 {n} 台设备。" : "当前无已配对设备。"); });
        ry += S(24);

        _devicesList.BackColor = Palette.CardBackground; _devicesList.ForeColor = Palette.TextPrimary; _devicesList.BorderStyle = BorderStyle.None;
        _devicesList.Font = UiPaintCache.PixelFont(11.4, false, DeviceDpi);
        var devWrap = WrapRoundedContainer(_devicesList, radiusDip: UiStyleMetrics.ButtonRadius(CornerStyle), pad: new Padding(8, 5, 8, 5));
        devWrap.SetBounds(rightX, ry, rightW, S(80));
        Controls.Add(devWrap);
        ry += S(88);

        Controls.Add(SecLbl("运行日志", rightX, ry)); ry += S(20);
        _logBox.Multiline = true; _logBox.ReadOnly = true; _logBox.ScrollBars = ScrollBars.Vertical; _logBox.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi, mono: true);
        var logWrap = WrapRoundedInput(_logBox, pad: new Padding(8, 5, 8, 5));
        logWrap.SetBounds(rightX, ry, rightW, ClientSize.Height - ry - S(14));
        Controls.Add(logWrap);
    }

    private void PlaceBtn(Button btn, int x, int y, int w, int h, Action onClick)
    {
        btn.Font = UiPaintCache.PixelFont(11.4, btn == _serverToggleBtn || btn == _tunnelToggleBtn, DeviceDpi);
        btn.SetBounds(x, y, w, h);
        btn.Click += (_, _) => onClick();
        Controls.Add(btn);
    }

    private Label Lbl(string t, int x, int y) => new() { Text = t, ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.2, false, DeviceDpi), AutoSize = true, Location = new Point(x, y), Tag = "themed_sub" };
    private Label SecLbl(string t, int x, int y) => new() { Text = t, Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(x, y), Tag = "themed_title" };

    private void LoadSettingsToInputs()
    {
        _allowLanCheck.Checked = _settings.MobileRemoteAllowLan;
        _autoStartCheck.Checked = _settings.MobileRemoteAutoStart;
        _signalUrlBox.Text = _settings.MobileRemoteSignalingUrl ?? "";
        _turnUrlBox.Text = _settings.MobileRemoteTurnUrl ?? "";
        _turnUserBox.Text = _settings.MobileRemoteTurnUsername ?? "";
        _turnPassBox.Text = _settings.MobileRemoteTurnPassword ?? "";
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
        _settings.MobileRemoteSignalingUrl = _signalUrlBox.Text.Trim();
        _settings.MobileRemoteTurnUrl = _turnUrlBox.Text.Trim();
        _settings.MobileRemoteTurnUsername = _turnUserBox.Text.Trim();
        _settings.MobileRemoteTurnPassword = _turnPassBox.Text.Trim();
        _settings.MobileRemoteTunnelToken = _tunnelTokenBox.Text.Trim();
        _settings.MobileRemotePublicBaseUrl = _publicUrlBox.Text.Trim();
        _settings.MobileNotifyWebhookUrl = _webhookUrlBox.Text.Trim();
        _settings.MobileNotifyWebhookSecret = _webhookSecretBox.Text.Trim();
        _settings.MobileNotifyOnAgentFinish = _notifyAgentCheck.Checked;
        _settings.MobileNotifyOnQuotaZero = _notifyQuotaCheck.Checked;
        _settings.TrySave(_appDataOverride);
        _server.RefreshP2pSignalingEngine();
        UpdateNotifyChannelHint();
        RefreshAllUi();
        AppendLog("✓ 已保存四级穿透路由与通知配置。");
    }

    private void UpdateNotifyChannelHint()
    {
        var url = _webhookUrlBox.Text.Trim();
        _notifyChannelLabel.Text = string.IsNullOrWhiteSpace(url)
            ? "Android 旗舰端自带前台保活与锁屏审批通知；Webhook 仅作为额外备份渠道。"
            : $"✓ 已识别备份推送渠道：{MobileNotificationService.FormatChannelLabel(MobileNotificationService.DetectChannel(url))}";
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
            if (ok && !string.IsNullOrWhiteSpace(_settings.MobileRemoteTunnelToken)
                && !string.IsNullOrWhiteSpace(_settings.MobileRemotePublicBaseUrl)
                && GeminiRelayService.ResolveCloudflaredExecutable() is not null && !_server.IsTunnelRunning)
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
            AppendLog("已关闭 Cloudflare 固定域名隧道。");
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
        AppendLog("正在通过 winget 安装 Cloudflare.cloudflared…");
        try
        {
            var (ok, outMsg) = await Task.Run(() =>
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = "install --id Cloudflare.cloudflared -e --accept-source-agreements --accept-package-agreements",
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    UseShellExecute = false, CreateNoWindow = true
                });
                if (p is null) return (false, "未检测到 winget。");
                var so = p.StandardOutput.ReadToEnd();
                var se = p.StandardError.ReadToEnd();
                p.WaitForExit(180000);
                return (p.ExitCode == 0, string.IsNullOrWhiteSpace(se) ? so : se);
            });
            AppendLog(ok ? "✓ cloudflared 安装完成！" : $"安装提示：{outMsg.Trim()}");
        }
        catch (Exception ex) { AppendLog($"安装失败：{ex.Message}"); }
        finally
        {
            if (!IsDisposed) { _installCfBtn.Enabled = true; _installCfBtn.Text = "↓ 安装 cloudflared"; RefreshAllUi(); }
        }
    }

    private void CopyPairingUrl()
    {
        var u = _server.GetPairingUrl();
        if (string.IsNullOrWhiteSpace(u)) { AppendLog("请先启动手机服务。"); return; }
        try { Clipboard.SetText(u); AppendLog("✓ 已复制多路由 Ed25519 配对 URI（用 Android 旗舰端扫码或粘贴即可终身免扫）。"); }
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
                "已打通桌面端到手机的通知闭环！",
                MobileNotifyLevel.Success);
            AppendLog((res.Success ? "✓ " : "✗ ") + res.Message);
        }
        finally { if (!IsDisposed) _testNotifyBtn.Enabled = true; }
    }

    private void RevokeSelectedDevice()
    {
        var idx = _devicesList.SelectedIndex;
        if (idx < 0 || idx >= _devices.Count) { AppendLog("请先选择一台设备。"); return; }
        _server.RevokeDevice(_devices[idx].DeviceId);
        RefreshAllUi();
    }

    private void RefreshAllUi()
    {
        if (IsDisposed) return;

        var running = _server.IsRunning;
        var tunnelRunning = _server.IsTunnelRunning;
        var hasCf = !string.IsNullOrWhiteSpace(GeminiRelayService.ResolveCloudflaredExecutable());

        _serverToggleBtn.Text = running ? $"■ 停止手机服务 (:{_server.Port})" : "▶ 启动手机服务";
        _tunnelToggleBtn.Text = tunnelRunning ? "■ 关闭固定域名隧道" : "◉ 启动固定域名 443 隧道";
        _installCfBtn.Visible = !hasCf;

        var topo = _server.GetRouteTopology();
        var clis = MobileAgentSessionManager.DetectInstalledAgents();
        _cliSummaryLabel.Text = string.Join("  ", clis.Select(c => $"{(c.Installed ? "●" : "○")} {c.ShortLabel}"))
            + $"   |   WS:{_server.ConnectedWebSocketCount}  PTY:{_server.ActivePtyCount}  实景:{(_server.IsScreenStreaming ? "串流中" : "0显存待机")}";

        _routeSummaryLabel.Text =
            $"主机指纹：{topo.HostFingerprint}\n" +
            $"T1 局域网：{(topo.LanUrl ?? "未启用")} (UDP:{topo.DiscoveryUdpPort})\n" +
            $"T2 虚拟网：{(topo.VpnEndpoints.Count > 0 ? string.Join(",", topo.VpnEndpoints.Select(v => v.Kind + ":" + v.IpAddress)) : "未检测到 Tailscale/ZeroTier")}\n" +
            $"T3 P2P/TURN：{(_server.IsSignalingConnected ? "信令在线" : (topo.SignalingUrl is not null ? "重连中" : "未配置"))}{(topo.TurnConfigured ? "+TURN" : "")}\n" +
            $"T4 固定隧道：{(topo.NamedTunnelActive ? topo.NamedTunnelUrl : "未开启")}";

        _urlBox.Text = running ? _server.GetBestBaseUrl() : "服务未启动";
        _pinLabel.Text = running ? $"6 位配对 PIN：{_server.PairingPin}" : "启动服务后生成配对码";

        var pairUri = running ? _server.GetPairingUrl() : string.Empty;
        if (!string.IsNullOrWhiteSpace(pairUri))
        {
            try
            {
                var nextBmp = QrCodeMatrix.Encode(pairUri).RenderBitmap(S(240));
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
            _devicesList.Items.Add("（暂无已配对手机，用 Android 旗舰端扫描左侧二维码一次即可终身免扫）");
        else
            foreach (var d in _devices)
            {
                var authTag = string.IsNullOrEmpty(d.KeyFingerprint) ? "应急Token" : $"Ed25519:{d.KeyFingerprint}";
                _devicesList.Items.Add($"{d.Label} [{authTag}] · {d.LastSeenUtc.ToLocalTime():MM-dd HH:mm} · {d.LastIp}");
            }
        _devicesList.EndUpdate();
    }

    private void OnServerLog(object? s, string msg) => InvokeSafe(() => AppendLog(msg));
    private void OnTunnelReady(object? s, string url) => InvokeSafe(() => { AppendLog($"✓ 固定域名 443 WSS 隧道已就绪：{url}"); RefreshAllUi(); });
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
