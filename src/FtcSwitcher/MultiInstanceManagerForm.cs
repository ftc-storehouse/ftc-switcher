using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Full visual manager for isolated multi-open app instances (Codex, Antigravity, and custom Windows apps).
/// </summary>
internal sealed class MultiInstanceManagerForm : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WmNcHitTest = 0x0084;
    private const int HtCaption = 2;

    private readonly SwitcherSettings _settings;
    private readonly SwitcherPalette _palette;
    private readonly string? _codexHomeOverride;
    private readonly string? _appDataOverride;

    private bool _dwmRoundedApplied;

    private readonly Panel _headerPanel = new();
    private readonly Label _titleLabel = new();
    private readonly Button _closeBtn = new();
    private readonly FlowLayoutPanel _createBar = new();
    private readonly ListView _listView = new();
    private readonly Panel _footerPanel = new();
    private readonly Label _statusLabel = new();

    private readonly Button _btnLaunch = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnOpenDir = new();
    private readonly Button _btnDelete = new();

    private IReadOnlyList<MultiInstanceRuntimeView> _views = [];

    public event EventHandler? InstancesChanged;

    public MultiInstanceManagerForm(
        SwitcherSettings settings,
        SwitcherPalette palette,
        string? codexHomeOverride = null,
        string? appDataOverride = null)
    {
        _settings = settings;
        _palette = palette;
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        KeyPreview = true;
        Font = UiTypography.CreatePointFont(9.5f);
        BackColor = _palette.Surface;
        ForeColor = _palette.TextPrimary;
        ClientSize = new Size(720, 480);
        Icon = TrayIconFactory.GetAppWindowIcon();

        BuildUi();
        ReloadList();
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
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width, Height), 14);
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
            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 14);
            e.Graphics.DrawPath(pen, path);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmNcHitTest)
        {
            var pt = PointToClient(Cursor.Position);
            if (pt.Y <= 52 && pt.X < Width - 52)
            {
                m.Result = (IntPtr)HtCaption;
            }
        }
    }

    private void BuildUi()
    {
        // Header
        _headerPanel.SetBounds(0, 0, ClientSize.Width, 54);
        _headerPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _headerPanel.BackColor = _palette.Surface;

        _titleLabel.Text = "应用多开管理器（独立隔离环境）";
        _titleLabel.Font = UiTypography.CreatePointFont(13f, bold: true);
        _titleLabel.ForeColor = _palette.TextPrimary;
        _titleLabel.AutoSize = true;
        _titleLabel.Location = new Point(20, 15);

        _closeBtn.Text = "✕";
        _closeBtn.FlatStyle = FlatStyle.Flat;
        _closeBtn.FlatAppearance.BorderSize = 0;
        _closeBtn.FlatAppearance.MouseOverBackColor = _palette.SurfaceHover;
        _closeBtn.ForeColor = _palette.TextSecondary;
        _closeBtn.Size = new Size(34, 34);
        _closeBtn.Location = new Point(ClientSize.Width - 44, 10);
        _closeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _closeBtn.Cursor = Cursors.Hand;
        _closeBtn.Click += (_, _) => Close();

        _headerPanel.Controls.Add(_titleLabel);
        _headerPanel.Controls.Add(_closeBtn);
        Controls.Add(_headerPanel);

        // Quick-create bar
        _createBar.SetBounds(20, 58, ClientSize.Width - 40, 42);
        _createBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _createBar.BackColor = _palette.Surface;
        _createBar.FlowDirection = FlowDirection.LeftToRight;
        _createBar.WrapContents = false;

        var btnNewAg = MakeActionButton("➕ 新建反重力多开", accent: true);
        btnNewAg.Click += (_, _) => ShowCreateAntigravityInstanceDialog();

        var btnNewCodex = MakeActionButton("➕ 新建 Codex 多开", accent: false);
        btnNewCodex.Click += (_, _) => ShowCreateCodexInstanceDialog();

        var btnNewCustom = MakeActionButton("📂 添加自定义应用 (.exe)", accent: false);
        btnNewCustom.Click += (_, _) => ShowCreateCustomAppDialog();

        var btnRefresh = MakeActionButton("🔄 刷新状态", accent: false);
        btnRefresh.Click += (_, _) => ReloadList("已刷新实例运行状态。");

        _createBar.Controls.AddRange([btnNewAg, btnNewCodex, btnNewCustom, btnRefresh]);
        Controls.Add(_createBar);

        // Instances list
        _listView.SetBounds(20, 108, ClientSize.Width - 40, ClientSize.Height - 208);
        _listView.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _listView.View = View.Details;
        _listView.FullRowSelect = true;
        _listView.MultiSelect = false;
        _listView.HideSelection = false;
        _listView.BorderStyle = BorderStyle.FixedSingle;
        _listView.BackColor = _palette.CardBackground;
        _listView.ForeColor = _palette.TextPrimary;
        _listView.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _listView.Columns.Add("应用", 76);
        _listView.Columns.Add("实例名称", 168);
        _listView.Columns.Add("绑定账号 / 网关", 220);
        _listView.Columns.Add("运行状态", 116);
        _listView.Columns.Add("隔离目录", 90);
        _listView.SelectedIndexChanged += (_, _) => SyncSelectionButtons();
        _listView.DoubleClick += async (_, _) => await LaunchSelectedAsync();
        Controls.Add(_listView);

        // Footer action bar
        _footerPanel.SetBounds(20, ClientSize.Height - 90, ClientSize.Width - 40, 76);
        _footerPanel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _footerPanel.BackColor = _palette.Surface;

        _statusLabel.SetBounds(0, 2, _footerPanel.Width, 22);
        _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.ForeColor = _palette.TextSecondary;
        _statusLabel.Font = UiTypography.CreatePointFont(9f);
        _statusLabel.Text = "提示：每个实例均使用独立 --user-data-dir 与独立凭据目录，可同时登录不同账号并排运行。";

        ConfigureFooterButton(_btnLaunch, "▶ 启动 / 置顶", 0, accent: true);
        _btnLaunch.Click += async (_, _) => await LaunchSelectedAsync();

        ConfigureFooterButton(_btnStop, "⏹ 停止实例", 136, accent: false);
        _btnStop.Click += (_, _) => StopSelected();

        ConfigureFooterButton(_btnOpenDir, "📁 打开数据目录", 252, accent: false);
        _btnOpenDir.Click += (_, _) => OpenSelectedDir();

        ConfigureFooterButton(_btnDelete, "🗑 删除实例", _footerPanel.Width - 112, accent: false);
        _btnDelete.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnDelete.ForeColor = Color.FromArgb(239, 68, 68);
        _btnDelete.Click += (_, _) => DeleteSelected();

        _footerPanel.Controls.AddRange([_statusLabel, _btnLaunch, _btnStop, _btnOpenDir, _btnDelete]);
        Controls.Add(_footerPanel);
    }

    private Button MakeActionButton(string text, bool accent)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            Height = 32,
            Padding = new Padding(10, 0, 10, 0),
            Margin = new Padding(0, 2, 8, 2),
            FlatStyle = FlatStyle.Flat,
            BackColor = accent ? _palette.AccentGateway : _palette.CardBackground,
            ForeColor = accent ? Color.White : _palette.TextPrimary,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = accent ? _palette.AccentGateway : _palette.Border;
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    private void ConfigureFooterButton(Button btn, string text, int x, bool accent)
    {
        btn.Text = text;
        btn.SetBounds(x, 32, accent ? 126 : 108, 34);
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderColor = accent ? _palette.AccentAccount : _palette.Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.BackColor = accent ? _palette.AccentAccount : _palette.CardBackground;
        btn.ForeColor = accent ? Color.White : _palette.TextPrimary;
        btn.Cursor = Cursors.Hand;
    }

    private void ReloadList(string? statusText = null)
    {
        _views = MultiInstanceManager.ListRuntimeViews(_appDataOverride);
        _listView.BeginUpdate();
        _listView.Items.Clear();
        foreach (var view in _views)
        {
            var item = new ListViewItem(view.AppBadgeText) { Tag = view };
            item.SubItems.Add(view.Profile.Name);
            item.SubItems.Add(view.BindingSummary);
            item.SubItems.Add(view.IsRunning ? $"● 运行中 ({view.RunningPid})" : "○ 未启动");
            item.SubItems.Add(view.Profile.InstanceId);
            _listView.Items.Add(item);
        }

        _listView.EndUpdate();
        if (!string.IsNullOrWhiteSpace(statusText))
        {
            _statusLabel.Text = statusText;
        }

        SyncSelectionButtons();
    }

    private MultiInstanceRuntimeView? GetSelectedView() =>
        _listView.SelectedItems.Count > 0 ? _listView.SelectedItems[0].Tag as MultiInstanceRuntimeView : null;

    private void SyncSelectionButtons()
    {
        var sel = GetSelectedView();
        _btnLaunch.Enabled = sel is not null;
        _btnStop.Enabled = sel?.IsRunning == true;
        _btnOpenDir.Enabled = sel is not null;
        _btnDelete.Enabled = sel is not null;
        _btnLaunch.Text = sel?.IsRunning == true ? "⬆ 置顶窗口" : "▶ 启动实例";
    }

    private async Task LaunchSelectedAsync()
    {
        var sel = GetSelectedView();
        if (sel is null) return;
        _statusLabel.Text = $"正在启动「{sel.Profile.Name}」…";
        var res = await Task.Run(() => MultiInstanceManager.LaunchInstanceAsync(
            sel.Profile.InstanceId,
            _settings,
            _codexHomeOverride,
            _appDataOverride));
        ReloadList(res.Message);
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopSelected()
    {
        var sel = GetSelectedView();
        if (sel is null) return;
        var res = MultiInstanceManager.StopInstance(sel.Profile.InstanceId, _appDataOverride);
        ReloadList(res.Message);
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenSelectedDir()
    {
        var sel = GetSelectedView();
        if (sel is null) return;
        Directory.CreateDirectory(sel.Profile.UserDataDir);
        var dir = Path.GetDirectoryName(sel.Profile.UserDataDir) ?? sel.Profile.UserDataDir;
        try { Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true }); } catch { }
    }

    private void DeleteSelected()
    {
        var sel = GetSelectedView();
        if (sel is null) return;
        if (MessageBox.Show(this, $"确认删除实例「{sel.Profile.Name}」及其隔离数据目录？", "删除多开实例", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        var res = MultiInstanceManager.DeleteInstance(sel.Profile.InstanceId, deleteDataDirectory: true, _appDataOverride);
        ReloadList(res.Message);
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCreateAntigravityInstanceDialog()
    {
        var accounts = AntigravityVault.ListSavedAccounts(_settings.SelectedAntigravityAccountKey, _appDataOverride);
        var choices = new List<(string Label, string? Key, string? Email)>
        {
            ("（不绑定账号 · 纯净独立环境）", null, null)
        };
        foreach (var a in accounts)
        {
            choices.Add((a.DisplayLabel, a.AccountKey, a.Email));
        }

        var picked = ShowSimplePickerDialog("新建反重力多开实例", "选择绑定的反重力账号：", choices.Select(c => c.Label).ToArray(), $"反重力多开 #{_views.Count(v => v.Profile.AppKind == MultiInstanceAppKind.Antigravity) + 1}");
        if (picked is null) return;

        var chosen = choices[picked.Value.Index];
        MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Antigravity,
            picked.Value.InstanceName,
            boundAccountKey: chosen.Key,
            boundAccountLabel: chosen.Email,
            appDataOverride: _appDataOverride,
            reuseExistingForBinding: false);
        ReloadList($"已创建反重力多开实例「{picked.Value.InstanceName}」。");
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCreateCodexInstanceDialog()
    {
        var accounts = CodexAuthVault.ListSavedAccounts(_settings.SelectedChatGptAccountKey, _appDataOverride);
        var snap = CodexConfigService.ReadSnapshot(_codexHomeOverride, _appDataOverride);
        var choices = new List<(string Label, string? AccKey, string? AccLabel, string? GwId)>();
        foreach (var a in accounts)
        {
            choices.Add(($"ChatGPT 账号 · {a.DisplayLabel}", a.AccountKey, a.Email ?? a.DisplayLabel, null));
        }

        foreach (var gw in snap.CustomProviders)
        {
            choices.Add(($"API 网关 · {gw.DisplayName} ({gw.Id})", null, null, gw.Id));
        }

        if (choices.Count == 0)
        {
            choices.Add(("独立空白 Codex 实例", null, null, null));
        }

        var picked = ShowSimplePickerDialog("新建 Codex 多开实例", "选择绑定的 Codex 账号或 API 网关：", choices.Select(c => c.Label).ToArray(), $"Codex 多开 #{_views.Count(v => v.Profile.AppKind == MultiInstanceAppKind.Codex) + 1}");
        if (picked is null) return;

        var chosen = choices[picked.Value.Index];
        MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Codex,
            picked.Value.InstanceName,
            boundAccountKey: chosen.AccKey,
            boundAccountLabel: chosen.AccLabel,
            boundGatewayProviderId: chosen.GwId,
            appDataOverride: _appDataOverride,
            reuseExistingForBinding: false);
        ReloadList($"已创建 Codex 多开实例「{picked.Value.InstanceName}」。");
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCreateCustomAppDialog()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择需要多开的 Windows 桌面应用程序 (.exe)",
            Filter = "应用程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (ofd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(ofd.FileName))
        {
            return;
        }

        var defaultName = Path.GetFileNameWithoutExtension(ofd.FileName) + " 多开";
        var picked = ShowSimplePickerDialog("添加自定义应用多开", "应用路径：", [ofd.FileName], defaultName);
        if (picked is null) return;

        MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.CustomApp,
            picked.Value.InstanceName,
            customExePath: ofd.FileName,
            appDataOverride: _appDataOverride,
            reuseExistingForBinding: false);
        ReloadList($"已添加自定义多开实例「{picked.Value.InstanceName}」。");
        InstancesChanged?.Invoke(this, EventArgs.Empty);
    }

    private (string InstanceName, int Index)? ShowSimplePickerDialog(string title, string comboLabel, string[] items, string defaultName)
    {
        using var dlg = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new Size(420, 178),
            BackColor = _palette.Surface,
            ForeColor = _palette.TextPrimary,
            Font = UiTypography.CreatePointFont(9.5f),
            TopMost = true
        };

        var l1 = new Label { Text = "实例名称：", AutoSize = true, Location = new Point(16, 16) };
        var tb = new TextBox { Text = defaultName, BackColor = _palette.CardBackground, ForeColor = _palette.TextPrimary };
        tb.SetBounds(16, 38, 386, 26);

        var l2 = new Label { Text = comboLabel, AutoSize = true, Location = new Point(16, 74) };
        var cb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = _palette.CardBackground,
            ForeColor = _palette.TextPrimary
        };
        cb.SetBounds(16, 96, 386, 26);
        cb.Items.AddRange(items);
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;

        var ok = new Button { Text = "创建", DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = _palette.AccentGateway, ForeColor = Color.White };
        ok.SetBounds(226, 134, 84, 30);
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = _palette.CardBackground, ForeColor = _palette.TextPrimary };
        cancel.SetBounds(318, 134, 84, 30);

        dlg.Controls.AddRange([l1, tb, l2, cb, ok, cancel]);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;

        return dlg.ShowDialog(this) == DialogResult.OK
            ? (string.IsNullOrWhiteSpace(tb.Text) ? defaultName : tb.Text.Trim(), Math.Max(0, cb.SelectedIndex))
            : null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Region?.Dispose();
        }

        base.Dispose(disposing);
    }
}
