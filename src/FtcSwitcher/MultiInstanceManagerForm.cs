using System.Diagnostics;
using System.Drawing.Drawing2D;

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
    private readonly ModernRoundedButton _btnLaunch, _btnStop, _btnOpenDir, _btnDelete;
    private IReadOnlyList<MultiInstanceRuntimeView> _views = [];

    public event EventHandler? InstancesChanged;

    public MultiInstanceManagerForm(SwitcherSettings settings, SwitcherPalette palette, string? codexHomeOverride = null, string? appDataOverride = null) : base(palette)
    {
        _settings = settings;
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        CornerStyle = settings.CornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        Opacity = Math.Clamp(settings.UiWindowOpacityPercent, 75, 100) / 100.0;
        ShowInTaskbar = false;
        TopMost = true;
        DragHeaderHeight = 56;
        Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
        ClientSize = new Size(S(728), S(492));

        _btnLaunch = MakeFlatButton("▶ 启动 / 置顶", primary: true, Palette.AccentAccount);
        _btnStop = MakeFlatButton("■ 停止实例");
        _btnOpenDir = MakeFlatButton("◈ 打开数据目录");
        _btnDelete = MakeFlatButton("✕ 删除实例", danger: true);

        BuildUi();
        ReloadList();
    }

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        Controls.Add(CreateModernHeader("应用多开管理器", "独立隔离环境 · 零拷贝共享插件 / Skills / MCP 配置", Palette.AccentGateway, heightDip: 56));

        var bar = new FlowLayoutPanel { Bounds = new Rectangle(S(20), S(66), ClientSize.Width - S(40), S(40)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Palette.Surface, WrapContents = false, Tag = "themed_surface" };
        AddBarBtn(bar, "+ 新建反重力多开", true, ShowCreateAntigravityInstanceDialog);
        AddBarBtn(bar, "+ 新建 Codex 多开", false, ShowCreateCodexInstanceDialog);
        AddBarBtn(bar, "+ 自定义应用 (.exe)", false, ShowCreateCustomAppDialog);
        AddBarBtn(bar, "↻ 刷新状态", false, () => ReloadList("已刷新实例运行状态。"));
        Controls.Add(bar);

        _listView.View = View.Details; _listView.FullRowSelect = true; _listView.MultiSelect = false; _listView.HideSelection = false;
        _listView.BorderStyle = BorderStyle.None; _listView.BackColor = Palette.CardBackground; _listView.ForeColor = Palette.TextPrimary; _listView.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _listView.OwnerDraw = true;
        _listView.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        _listView.Columns.Add("应用", S(76)); _listView.Columns.Add("实例名称", S(168)); _listView.Columns.Add("绑定账号 / 网关", S(222)); _listView.Columns.Add("运行状态", S(116)); _listView.Columns.Add("隔离目录", S(98));
        _listView.Resize += (_, _) =>
        {
            if (_listView.Columns.Count == 5)
            {
                var used = _listView.Columns[0].Width + _listView.Columns[1].Width + _listView.Columns[2].Width + _listView.Columns[3].Width;
                _listView.Columns[4].Width = Math.Max(S(88), _listView.ClientSize.Width - used);
            }
        };
        _listView.DrawColumnHeader += (_, e) =>
        {
            var g = e.Graphics;
            var bg = Palette.GetTrackBackground();
            g.FillRectangle(UiPaintCache.Brush(bg), e.Bounds);
            g.DrawLine(UiPaintCache.Pen(Palette.Border), e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var tr = new Rectangle(e.Bounds.Left + S(8), e.Bounds.Top, Math.Max(10, e.Bounds.Width - S(12)), e.Bounds.Height);
            UiTypography.DrawCrispText(g, e.Header?.Text ?? "", UiPaintCache.PixelFont(11.4, true, DeviceDpi), tr, Palette.TextSecondary, bg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };
        _listView.DrawItem += (_, e) =>
        {
            var bg = e.Item.Selected ? Palette.GetSoftTint(Palette.AccentAntigravity) : (e.ItemIndex % 2 == 1 ? Palette.Surface : Palette.CardBackground);
            e.Graphics.FillRectangle(UiPaintCache.Brush(bg), e.Bounds);
        };
        _listView.DrawSubItem += (_, e) =>
        {
            var g = e.Graphics;
            var sel = e.Item?.Selected == true;
            var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (e.ItemIndex % 2 == 1 ? Palette.Surface : Palette.CardBackground);
            g.FillRectangle(UiPaintCache.Brush(bg), e.Bounds);
            var txt = e.SubItem?.Text ?? "";
            var fg = e.ColumnIndex == 3 && txt.StartsWith("●", StringComparison.Ordinal) ? Palette.HealthyDot : (sel ? Palette.AccentAntigravity : Palette.TextPrimary);
            var tr = new Rectangle(e.Bounds.Left + S(8), e.Bounds.Top, Math.Max(8, e.Bounds.Width - S(12)), e.Bounds.Height);
            UiTypography.DrawCrispText(g, txt, UiPaintCache.PixelFont(11.8, sel || e.ColumnIndex == 0, DeviceDpi), tr, fg, bg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };
        _listView.SelectedIndexChanged += (_, _) => SyncSelectionButtons();
        _listView.DoubleClick += async (_, _) => await LaunchSelectedAsync();
        var listWrap = WrapRoundedContainer(_listView, pad: new Padding(4, 4, 4, 4));
        listWrap.Bounds = new Rectangle(S(20), S(114), ClientSize.Width - S(40), ClientSize.Height - S(214));
        listWrap.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(listWrap);

        var footer = new Panel { Bounds = new Rectangle(S(20), ClientSize.Height - S(90), ClientSize.Width - S(40), S(76)), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Palette.Surface, Tag = "themed_surface" };
        _statusLabel.SetBounds(0, S(2), footer.Width, S(22)); _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.ForeColor = Palette.TextSecondary; _statusLabel.Font = UiPaintCache.PixelFont(11.6, false, DeviceDpi); _statusLabel.Tag = "themed_sub";
        _statusLabel.Text = "提示：每个实例均使用独立 --user-data-dir 与独立凭据目录，可同时登录不同账号并排运行。";

        _btnLaunch.SetBounds(0, S(32), S(126), S(34)); _btnLaunch.Click += async (_, _) => await LaunchSelectedAsync();
        _btnStop.SetBounds(S(136), S(32), S(108), S(34)); _btnStop.Click += (_, _) => StopSelected();
        _btnOpenDir.SetBounds(S(252), S(32), S(128), S(34)); _btnOpenDir.Click += (_, _) => OpenSelectedDir();
        _btnDelete.SetBounds(footer.Width - S(112), S(32), S(112), S(34)); _btnDelete.Anchor = AnchorStyles.Top | AnchorStyles.Right; _btnDelete.Click += (_, _) => DeleteSelected();
        footer.Controls.AddRange([_statusLabel, _btnLaunch, _btnStop, _btnOpenDir, _btnDelete]);
        Controls.Add(footer);
    }

    private void AddBarBtn(FlowLayoutPanel bar, string text, bool primary, Action onClick)
    {
        var btn = MakeFlatButton(text, primary, Palette.AccentAntigravity);
        btn.Font = UiPaintCache.PixelFont(11.8, primary, DeviceDpi);
        var w = TextRenderer.MeasureText(text, btn.Font).Width + S(24);
        btn.Size = new Size(Math.Max(S(96), w), S(32));
        btn.Margin = new Padding(0, S(2), S(8), S(2));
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
            DragHeaderHeight = 50;
            Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
            ClientSize = new Size(ScalePx(446), ScalePx(246));
            Controls.Add(CreateModernHeader(title, null, Palette.AccentAntigravity, heightDip: 50));
            Controls.Add(new Label { Text = "实例名称：", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi), AutoSize = true, Location = new Point(ScalePx(18), ScalePx(64)), Tag = "themed_sub" });
            _nameBox.Text = defaultName;
            var nameWrap = WrapRoundedInput(_nameBox); nameWrap.SetBounds(ScalePx(18), ScalePx(86), ScalePx(410), ScalePx(34)); Controls.Add(nameWrap);
            Controls.Add(new Label { Text = comboLabel, ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi), AutoSize = true, Location = new Point(ScalePx(18), ScalePx(130)), Tag = "themed_sub" });
            _combo.DropDownStyle = ComboBoxStyle.DropDownList; _combo.BackColor = Palette.CardBackground; _combo.ForeColor = Palette.TextPrimary;
            _combo.SetBounds(ScalePx(18), ScalePx(152), ScalePx(410), ScalePx(30)); _combo.Items.AddRange(items); if (_combo.Items.Count > 0) _combo.SelectedIndex = 0; Controls.Add(_combo);
            var ok = MakeFlatButton("创建", true, Palette.AccentAntigravity); ok.DialogResult = DialogResult.OK; ok.SetBounds(ScalePx(252), ScalePx(198), ScalePx(84), ScalePx(34));
            var cancel = MakeFlatButton("取消"); cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(ScalePx(344), ScalePx(198), ScalePx(84), ScalePx(34));
            Controls.AddRange([ok, cancel]); AcceptButton = ok; CancelButton = cancel;
        }
    }
}
