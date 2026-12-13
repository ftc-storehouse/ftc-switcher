using System.Diagnostics;

namespace FtcSwitcher;

/// <summary>
/// Unified visual manager for isolated multi-open app instances (Codex, Antigravity, and custom Windows apps).
/// </summary>
internal sealed class MultiInstanceManagerForm : ModernFormBase
{
    private readonly SwitcherSettings _settings;
    private readonly string? _codexHomeOverride, _appDataOverride;
    private readonly ListView _listView = new();
    private readonly Label _statusLabel = new();
    private readonly Button _btnLaunch, _btnStop, _btnOpenDir, _btnDelete;
    private IReadOnlyList<MultiInstanceRuntimeView> _views = [];

    public event EventHandler? InstancesChanged;

    public MultiInstanceManagerForm(SwitcherSettings settings, SwitcherPalette palette, string? codexHomeOverride = null, string? appDataOverride = null) : base(palette)
    {
        _settings = settings;
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        ShowInTaskbar = false;
        TopMost = true;
        Font = UiTypography.CreatePointFont(9.5f);
        ClientSize = new Size(S(720), S(480));

        _btnLaunch = MakeFlatButton("▶ 启动 / 置顶", primary: true, Palette.AccentAccount);
        _btnStop = MakeFlatButton("⏹ 停止实例");
        _btnOpenDir = MakeFlatButton("📁 打开数据目录");
        _btnDelete = MakeFlatButton("🗑 删除实例");
        _btnDelete.ForeColor = Color.FromArgb(239, 68, 68);

        BuildUi();
        ReloadList();
    }

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        var header = new Panel { Bounds = new Rectangle(0, 0, ClientSize.Width, S(54)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Palette.Surface };
        header.Paint += (_, e) => e.Graphics.DrawLine(UiPaintCache.Pen(Palette.Border), 0, header.Height - 1, header.Width, header.Height - 1);
        header.Controls.Add(new Label { Text = "应用多开管理器（独立隔离环境）", Font = UiTypography.CreatePointFont(13f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(S(20), S(15)) });
        var closeBtn = new Button { Text = "✕", FlatStyle = FlatStyle.Flat, ForeColor = Palette.TextSecondary, Size = new Size(S(34), S(34)), Location = new Point(ClientSize.Width - S(44), S(10)), Anchor = AnchorStyles.Top | AnchorStyles.Right, Cursor = Cursors.Hand };
        closeBtn.FlatAppearance.BorderSize = 0; closeBtn.FlatAppearance.MouseOverBackColor = Palette.SurfaceHover;
        closeBtn.Click += (_, _) => Close();
        header.Controls.Add(closeBtn);
        Controls.Add(header);

        var bar = new FlowLayoutPanel { Bounds = new Rectangle(S(20), S(62), ClientSize.Width - S(40), S(40)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Palette.Surface, WrapContents = false };
        AddBarBtn(bar, "+ 新建反重力多开", true, ShowCreateAntigravityInstanceDialog);
        AddBarBtn(bar, "+ 新建 Codex 多开", false, ShowCreateCodexInstanceDialog);
        AddBarBtn(bar, "添加自定义应用 (.exe)", false, ShowCreateCustomAppDialog);
        AddBarBtn(bar, "↻ 刷新状态", false, () => ReloadList("已刷新实例运行状态。"));
        Controls.Add(bar);

        var listWrap = new Panel { Bounds = new Rectangle(S(20), S(110), ClientSize.Width - S(40), ClientSize.Height - S(210)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Padding = new Padding(1), BackColor = Palette.Border };
        _listView.Dock = DockStyle.Fill; _listView.View = View.Details; _listView.FullRowSelect = true; _listView.MultiSelect = false; _listView.HideSelection = false;
        _listView.BorderStyle = BorderStyle.None; _listView.BackColor = Palette.CardBackground; _listView.ForeColor = Palette.TextPrimary; _listView.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _listView.Columns.Add("应用", S(76)); _listView.Columns.Add("实例名称", S(168)); _listView.Columns.Add("绑定账号 / 网关", S(220)); _listView.Columns.Add("运行状态", S(116)); _listView.Columns.Add("隔离目录", S(90));
        _listView.SelectedIndexChanged += (_, _) => SyncSelectionButtons();
        _listView.DoubleClick += async (_, _) => await LaunchSelectedAsync();
        listWrap.Controls.Add(_listView);
        Controls.Add(listWrap);

        var footer = new Panel { Bounds = new Rectangle(S(20), ClientSize.Height - S(90), ClientSize.Width - S(40), S(76)), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Palette.Surface };
        _statusLabel.SetBounds(0, S(2), footer.Width, S(22)); _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.ForeColor = Palette.TextSecondary; _statusLabel.Font = UiTypography.CreatePointFont(9f);
        _statusLabel.Text = "提示：每个实例均使用独立 --user-data-dir 与独立凭据目录，可同时登录不同账号并排运行。";

        _btnLaunch.SetBounds(0, S(32), S(126), S(34)); _btnLaunch.Click += async (_, _) => await LaunchSelectedAsync();
        _btnStop.SetBounds(S(136), S(32), S(108), S(34)); _btnStop.Click += (_, _) => StopSelected();
        _btnOpenDir.SetBounds(S(252), S(32), S(120), S(34)); _btnOpenDir.Click += (_, _) => OpenSelectedDir();
        _btnDelete.SetBounds(footer.Width - S(112), S(32), S(112), S(34)); _btnDelete.Anchor = AnchorStyles.Top | AnchorStyles.Right; _btnDelete.Click += (_, _) => DeleteSelected();
        footer.Controls.AddRange([_statusLabel, _btnLaunch, _btnStop, _btnOpenDir, _btnDelete]);
        Controls.Add(footer);
    }

    private void AddBarBtn(FlowLayoutPanel bar, string text, bool primary, Action onClick)
    {
        var btn = MakeFlatButton(text, primary, Palette.AccentGateway);
        btn.AutoSize = true; btn.Height = S(32); btn.Padding = new Padding(S(10), 0, S(10), 0); btn.Margin = new Padding(0, S(2), S(8), S(2));
        btn.Click += (_, _) => onClick();
        bar.Controls.Add(btn);
    }

    private void ReloadList(string? status = null)
    {
        _views = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
        _listView.BeginUpdate(); _listView.Items.Clear();
        foreach (var v in _views)
        {
            var item = new ListViewItem(v.AppBadgeText) { Tag = v };
            item.SubItems.Add(v.Profile.Name); item.SubItems.Add(v.BindingSummary);
            item.SubItems.Add(v.IsRunning ? $"● 运行中 ({v.RunningPid})" : "○ 未启动"); item.SubItems.Add(v.Profile.InstanceId);
            _listView.Items.Add(item);
        }
        _listView.EndUpdate();
        if (!string.IsNullOrWhiteSpace(status)) _statusLabel.Text = status;
        SyncSelectionButtons();
    }

    private MultiInstanceRuntimeView? Selected => _listView.SelectedItems.Count > 0 ? _listView.SelectedItems[0].Tag as MultiInstanceRuntimeView : null;

    private void SyncSelectionButtons()
    {
        var sel = Selected;
        _btnLaunch.Enabled = _btnOpenDir.Enabled = _btnDelete.Enabled = sel is not null;
        _btnStop.Enabled = sel?.IsRunning == true;
        _btnLaunch.Text = sel?.IsRunning == true ? "⬆ 置顶窗口" : "▶ 启动实例";
    }

    private async Task LaunchSelectedAsync()
    {
        if (Selected is not { } sel) return;
        _statusLabel.Text = $"正在启动「{sel.Profile.Name}」…";
        var res = await Task.Run(() => MultiInstanceManager.LaunchInstanceAsync(sel.Profile.InstanceId, _settings, _codexHomeOverride, _appDataOverride));
        ReloadList(res.Message); InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopSelected()
    {
        if (Selected is not { } sel) return;
        ReloadList(MultiInstanceManager.StopInstance(sel.Profile.InstanceId, _appDataOverride).Message);
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenSelectedDir()
    {
        if (Selected is not { } sel) return;
        Directory.CreateDirectory(sel.Profile.UserDataDir);
        try { Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(sel.Profile.UserDataDir) ?? sel.Profile.UserDataDir, UseShellExecute = true }); } catch { }
    }

    private void DeleteSelected()
    {
        if (Selected is not { } sel) return;
        if (MessageBox.Show(this, $"确认删除实例「{sel.Profile.Name}」及其隔离数据目录？", "删除多开实例", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        ReloadList(MultiInstanceManager.DeleteInstance(sel.Profile.InstanceId, true, _appDataOverride).Message);
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCreateAntigravityInstanceDialog()
    {
        var choices = new List<(string L, string? K, string? E)> { ("（不绑定账号 · 纯净独立环境）", null, null) };
        choices.AddRange(AntigravityVault.ListSavedAccounts(_settings.SelectedAntigravityAccountKey, _appDataOverride).Select(a => (a.DisplayLabel, (string?)a.AccountKey, (string?)a.Email)));
        var picked = ShowPicker("新建反重力多开实例", "选择绑定的反重力账号：", choices.Select(c => c.L).ToArray(), $"反重力多开 #{_views.Count(v => v.Profile.AppKind == MultiInstanceAppKind.Antigravity) + 1}");
        if (picked is null) return;
        var ch = choices[picked.Value.Idx];
        MultiInstanceManager.CreateOrGetProfile(MultiInstanceAppKind.Antigravity, picked.Value.Name, boundAccountKey: ch.K, boundAccountLabel: ch.E, appDataOverride: _appDataOverride, reuseExistingForBinding: false);
        ReloadList($"已创建反重力多开实例「{picked.Value.Name}」。"); InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCreateCodexInstanceDialog()
    {
        var choices = new List<(string L, string? K, string? E, string? G)>();
        choices.AddRange(CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride).Select(a => ($"ChatGPT 账号 · {a.DisplayLabel}", (string?)a.AccountKey, (string?)(a.Email ?? a.DisplayLabel), (string?)null)));
        choices.AddRange(CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride).CustomProviders.Select(g => ($"API 网关 · {g.DisplayName} ({g.Id})", (string?)null, (string?)null, (string?)g.Id)));
        if (choices.Count == 0) choices.Add(("独立空白 Codex 实例", null, null, null));
        var picked = ShowPicker("新建 Codex 多开实例", "选择绑定的 Codex 账号或 API 网关：", choices.Select(c => c.L).ToArray(), $"Codex 多开 #{_views.Count(v => v.Profile.AppKind == MultiInstanceAppKind.Codex) + 1}");
        if (picked is null) return;
        var ch = choices[picked.Value.Idx];
        MultiInstanceManager.CreateOrGetProfile(MultiInstanceAppKind.Codex, picked.Value.Name, boundAccountKey: ch.K, boundAccountLabel: ch.E, boundGatewayProviderId: ch.G, appDataOverride: _appDataOverride, reuseExistingForBinding: false);
        ReloadList($"已创建 Codex 多开实例「{picked.Value.Name}」。"); InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCreateCustomAppDialog()
    {
        using var ofd = new OpenFileDialog { Title = "选择需要多开的 Windows 桌面应用程序 (.exe)", Filter = "应用程序 (*.exe)|*.exe|所有文件 (*.*)|*.*", CheckFileExists = true };
        if (ofd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(ofd.FileName)) return;
        var picked = ShowPicker("添加自定义应用多开", "应用路径：", [ofd.FileName], Path.GetFileNameWithoutExtension(ofd.FileName) + " 多开");
        if (picked is null) return;
        MultiInstanceManager.CreateOrGetProfile(MultiInstanceAppKind.CustomApp, picked.Value.Name, customExePath: ofd.FileName, appDataOverride: _appDataOverride, reuseExistingForBinding: false);
        ReloadList($"已添加自定义多开实例「{picked.Value.Name}」。"); InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private (string Name, int Idx)? ShowPicker(string title, string comboLabel, string[] items, string defaultName)
    {
        using var dlg = new PickerDialog(Palette, title, comboLabel, items, defaultName);
        return dlg.ShowDialog(this) == DialogResult.OK ? (dlg.SelectedName, dlg.SelectedIndex) : null;
    }

    private sealed class PickerDialog : ModernFormBase
    {
        private readonly TextBox _nameBox = new();
        private readonly ComboBox _combo = new();
        public string SelectedName => string.IsNullOrWhiteSpace(_nameBox.Text) ? _defaultName : _nameBox.Text.Trim();
        public int SelectedIndex => Math.Max(0, _combo.SelectedIndex);
        private readonly string _defaultName;

        public PickerDialog(SwitcherPalette palette, string title, string comboLabel, string[] items, string defaultName) : base(palette)
        {
            _defaultName = defaultName;
            StartPosition = FormStartPosition.CenterParent; TopMost = true; ShowInTaskbar = false;
            Font = UiTypography.CreatePointFont(9.5f); ClientSize = new Size(ScalePx(436), ScalePx(210));
            Controls.Add(new Label { Text = title, Font = UiTypography.CreatePointFont(11f, true), ForeColor = Palette.TextPrimary, AutoSize = true, Location = new Point(ScalePx(18), ScalePx(14)) });
            Controls.Add(new Label { Text = "实例名称：", ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(ScalePx(18), ScalePx(46)) });
            _nameBox.Text = defaultName;
            var nameWrap = WrapRoundedInput(_nameBox); nameWrap.SetBounds(ScalePx(18), ScalePx(68), ScalePx(400), ScalePx(32)); Controls.Add(nameWrap);
            Controls.Add(new Label { Text = comboLabel, ForeColor = Palette.TextSecondary, AutoSize = true, Location = new Point(ScalePx(18), ScalePx(108)) });
            _combo.DropDownStyle = ComboBoxStyle.DropDownList; _combo.BackColor = Palette.CardBackground; _combo.ForeColor = Palette.TextPrimary;
            _combo.SetBounds(ScalePx(18), ScalePx(130), ScalePx(400), ScalePx(28)); _combo.Items.AddRange(items); if (_combo.Items.Count > 0) _combo.SelectedIndex = 0; Controls.Add(_combo);
            var ok = MakeFlatButton("创建", true, Palette.AccentGateway); ok.DialogResult = DialogResult.OK; ok.SetBounds(ScalePx(242), ScalePx(168), ScalePx(84), ScalePx(32));
            var cancel = MakeFlatButton("取消"); cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(ScalePx(334), ScalePx(168), ScalePx(84), ScalePx(32));
            Controls.AddRange([ok, cancel]); AcceptButton = ok; CancelButton = cancel;
        }
    }
}
