using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Full-featured Cloud Sync &amp; Unified "About Me" Personal Memory Management Center.
/// 4 Tabs: (1) Account &amp; Cloud Sync (Google Drive + optional Notion + E2E Passphrase + Elevated Startup),
/// (2) About Me Personal Memory Editor &amp; Multi-Agent Injector,
/// (3) Agent / Skill / MCP Asset Manager (+ Custom Agent Registration),
/// (4) Sync History &amp; Local Snapshot Rollback.
/// </summary>
internal sealed class CloudSyncForm : ModernFormBase
{
    private readonly SwitcherSettings _settings;
    private readonly string? _appDataOverride;
    private readonly Action? _onSettingsOrStartupChanged;

    private CloudSyncConfig _config;
    private PersonalMemoryDocument _memoryDoc;
    private List<AgentRuntimeOverview> _agentOverviews = [];
    private List<PersonalMemoryEntry> _filteredMemories = [];
    private List<CloudSyncSnapshotMeta> _snapshots = [];
    private string? _editingMemoryId;
    private int _activeTab;
    private bool _isBusy;
    private CancellationTokenSource? _opCts;

    private readonly Panel[] _tabPages = new Panel[4];
    private readonly Button[] _tabButtons = new Button[4];

    // Tab 0: Account / Backend, Sync, Startup, E2E Passphrase (SR-0), Notion
    private readonly ComboBox _backendCombo = new();
    private readonly Button _backendConfigBtn;
    private readonly Button _backendTestBtn;
    private readonly Label _accountStatusLbl = new();
    private readonly Label _oauthHintLbl = new();
    private readonly Button _googleSignInBtn;
    private readonly Button _oauthConfigBtn;
    private readonly Button _googleSignOutBtn;
    private readonly Button _syncNowBtn;
    private readonly Button _pushOnlyBtn;
    private readonly Button _pullOnlyBtn;
    private readonly CheckBox _autoStartupSyncCheck = new();
    private readonly CheckBox _elevatedStartupCheck = new();
    private readonly CheckBox _alwaysAdminCheck = new();
    private readonly Label _privilegeStatusLbl = new();
    private readonly Button _relaunchAdminBtn;
    private readonly Label _e2eStatusLbl = new();
    private readonly TextBox _passphraseBox = new();
    private readonly TextBox _secretKeyBox = new();
    private readonly CheckBox _require2SkdCheck = new();
    private readonly CheckBox _encryptPathsCheck = new();
    private readonly Button _passphraseApplyBtn;
    private readonly Button _rotatePassphraseBtn;
    private readonly Button _migrateLegacyBtn;
    private readonly Button _passphraseDisableBtn;
    private readonly CheckBox _notionEnabledCheck = new();
    private readonly TextBox _notionTokenBox = new();
    private readonly TextBox _notionPageBox = new();
    private readonly Button _notionTestBtn;
    private readonly Button _notionSaveBtn;
    private readonly TextBox _syncLogBox = new();

    // Tab 1: About Me Memory Center
    private readonly ComboBox _memFilterCategory = new();
    private readonly TextBox _memSearchBox = new();
    private readonly ListBox _memListBox = new();
    private readonly ComboBox _memEditCategory = new();
    private readonly TextBox _memEditTitle = new();
    private readonly TextBox _memEditTags = new();
    private readonly CheckBox _memEditPinned = new();
    private readonly CheckBox _memEditEnabled = new();
    private readonly TextBox _memEditContent = new();
    private readonly Label _memStatusLbl = new();
    private readonly Button _memNewBtn, _memSaveBtn, _memDeleteBtn, _memPreviewBtn, _memInjectAllBtn;

    // Tab 2: Agents, Skills & MCP
    private readonly CheckBox _globalSkillsCheck = new();
    private readonly CheckBox _globalMcpCheck = new();
    private readonly CheckBox _globalNativeMemCheck = new();
    private readonly CheckBox _globalRulesCheck = new();
    private readonly CheckBox _globalAccountsCheck = new();
    private readonly CheckBox _globalAgAccountsCheck = new();
    private readonly NumericUpDown _maxFileMbUpDown = new();
    private readonly ListView _agentListView = new();
    private readonly TextBox _skippedFilesBox = new();
    private readonly Button _rescanAgentsBtn, _addCustomAgentBtn, _toggleAgentEnableBtn, _toggleAgentSkillsBtn, _toggleAgentMcpBtn, _toggleAgentMemBtn, _removeCustomAgentBtn;

    // Tab 3: History & Snapshots
    private readonly ListView _historyListView = new();
    private readonly ListView _snapshotListView = new();
    private readonly Button _restoreSnapBtn, _openSnapDirBtn, _refreshHistoryBtn;

    private bool _suppressUiEvents;

    public CloudSyncForm(
        SwitcherSettings settings,
        SwitcherPalette palette,
        string? appDataOverride = null,
        Action? onSettingsOrStartupChanged = null) : base(palette)
    {
        _settings = settings;
        _appDataOverride = appDataOverride;
        _onSettingsOrStartupChanged = onSettingsOrStartupChanged;
        _config = CloudSyncConfig.Load(_appDataOverride);
        _memoryDoc = PersonalMemoryService.Load(_appDataOverride);

        CornerStyle = settings.CornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        Opacity = Math.Clamp(settings.UiWindowOpacityPercent, 75, 100) / 100.0;
        ShowInTaskbar = true;
        DragHeaderHeight = 60;
        Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
        Text = "FTC Switcher · 云同步与我的记忆中心";
        ClientSize = new Size(S(920), S(730));

        _backendConfigBtn = MakeFlatButton("⚙ 配置后端", true, Palette.AccentAntigravity);
        _backendTestBtn = MakeFlatButton("✦ 测试连接");
        _googleSignInBtn = MakeFlatButton("🔑 登录 Google 账号", true, Palette.AccentAntigravity);
        _oauthConfigBtn = MakeFlatButton("⚙ 配置 OAuth 客户端");
        _googleSignOutBtn = MakeFlatButton("退出登录", danger: true);
        _syncNowBtn = MakeFlatButton("↻ 立即双向同步", true, Palette.AccentGateway);
        _pushOnlyBtn = MakeFlatButton("↑ 推送上云");
        _pullOnlyBtn = MakeFlatButton("↓ 从云端拉取");
        _relaunchAdminBtn = MakeFlatButton("🛡 以管理员身份重启");
        _passphraseApplyBtn = MakeFlatButton("🔒 启用/解锁", true, Palette.AccentAccount);
        _rotatePassphraseBtn = MakeFlatButton("↻ 改主密码");
        _migrateLegacyBtn = MakeFlatButton("⬆ 迁移旧版");
        _passphraseDisableBtn = MakeFlatButton("清除密钥");
        _notionTestBtn = MakeFlatButton("✦ 测试并初始化记忆库");
        _notionSaveBtn = MakeFlatButton("✓ 保存 Notion 配置", true, Palette.AccentAntigravity);

        _memNewBtn = MakeFlatButton("+ 新建记忆", true, Palette.AccentAntigravity);
        _memSaveBtn = MakeFlatButton("✓ 保存并注入全部 Agent", true, Palette.AccentGateway);
        _memDeleteBtn = MakeFlatButton("删除此条", danger: true);
        _memPreviewBtn = MakeFlatButton("👁 预览 Markdown");
        _memInjectAllBtn = MakeFlatButton("⚡ 立即注入全部 Agent");

        _rescanAgentsBtn = MakeFlatButton("↻ 重新扫描");
        _addCustomAgentBtn = MakeFlatButton("+ 添加自定义 Agent", true, Palette.AccentAntigravity);
        _toggleAgentEnableBtn = MakeFlatButton("切换启用");
        _toggleAgentSkillsBtn = MakeFlatButton("切换 Skill");
        _toggleAgentMcpBtn = MakeFlatButton("切换 MCP");
        _toggleAgentMemBtn = MakeFlatButton("切换记忆注入");
        _removeCustomAgentBtn = MakeFlatButton("删除自定义", danger: true);

        _restoreSnapBtn = MakeFlatButton("↺ 一键回滚选中快照", true, Palette.AccentGateway);
        _openSnapDirBtn = MakeFlatButton("📂 打开快照目录");
        _refreshHistoryBtn = MakeFlatButton("↻ 刷新记录");

        BuildUi();
        SelectTab(0);
        RefreshAllTabs();
    }

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        Controls.Add(CreateModernHeader(
            "云同步与「关于我的记忆」中心",
            "Google Drive / WebDAV / S3 (R2) 多后端增量同步 · Argon2id 2SKD + DEK 强制凭据加密 · ETag 乐观锁防覆盖",
            Palette.AccentAntigravity,
            heightDip: 60));

        int pad = S(18);
        int tabTop = S(68);
        int tabH = S(32);
        string[] labels = ["☁️ 账号与云同步", "🧠 关于我的记忆", "🧩 Agent / Skill / MCP", "🕒 历史与快照回滚"];
        int tabW = (ClientSize.Width - pad * 2 - S(24)) / 4;

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            var btn = MakeFlatButton(labels[i]);
            btn.Bounds = new Rectangle(pad + i * (tabW + S(8)), tabTop, tabW, tabH);
            btn.Click += (_, _) => SelectTab(idx);
            _tabButtons[i] = btn;
            Controls.Add(btn);

            var page = new Panel
            {
                Bounds = new Rectangle(pad, tabTop + tabH + S(10), ClientSize.Width - pad * 2, ClientSize.Height - (tabTop + tabH + S(22))),
                BackColor = Palette.Surface,
                Visible = false
            };
            _tabPages[i] = page;
            Controls.Add(page);
        }

        BuildAccountSyncTab(_tabPages[0]);
        BuildMemoryTab(_tabPages[1]);
        BuildAgentsTab(_tabPages[2]);
        BuildHistoryTab(_tabPages[3]);
    }

    private void SelectTab(int index)
    {
        _activeTab = Math.Clamp(index, 0, 3);
        for (int i = 0; i < 4; i++)
        {
            _tabPages[i].Visible = i == _activeTab;
            var active = i == _activeTab;
            _tabButtons[i].BackColor = active ? Palette.AccentAntigravity : Palette.CardBackground;
            _tabButtons[i].ForeColor = active ? Color.White : Palette.TextPrimary;
        }
        if (_activeTab == 2) RefreshAgentsList(scanSkipped: true);
        if (_activeTab == 3) RefreshHistoryAndSnapshots();
    }

    // ==================== TAB 0: Account, Sync, Elevated Startup, E2E & Notion ====================

    private void BuildAccountSyncTab(Panel page)
    {
        int w = page.Width;
        int halfW = (w - S(14)) / 2;
        int y = 0;

        // Card 1 (Left-Top): Multi-Backend Storage (Google Drive / WebDAV / S3 / R2)
        var accCard = MakeCardPanel(0, y, halfW, S(156));
        page.Controls.Add(accCard);
        int cy = S(8), cx = S(12), cw = halfW - S(24);
        accCard.Controls.Add(SecLbl("1. 云存储后端（Google Drive / WebDAV / S3 / R2）", cx, cy)); cy += S(22);

        _backendCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _backendCombo.Items.AddRange(["Google Drive (OAuth)", "WebDAV (坚果云 / AList / NAS)", "S3 兼容 / Cloudflare R2"]);
        _backendCombo.Bounds = new Rectangle(cx, cy, cw - S(186), S(26));
        _backendCombo.SelectedIndexChanged += (_, _) => HandleBackendSelectionChanged();
        accCard.Controls.Add(_backendCombo);
        PlaceBtnIn(accCard, _backendConfigBtn, cx + cw - S(180), cy, S(92), S(26), HandleConfigureSelectedBackend);
        PlaceBtnIn(accCard, _backendTestBtn, cx + cw - S(82), cy, S(82), S(26), () => _ = HandleTestBackendConnectionAsync());
        cy += S(32);

        _accountStatusLbl.Bounds = new Rectangle(cx, cy, cw, S(34));
        _accountStatusLbl.ForeColor = Palette.TextPrimary;
        accCard.Controls.Add(_accountStatusLbl); cy += S(34);

        _oauthHintLbl.Bounds = new Rectangle(cx, cy, cw, S(22));
        _oauthHintLbl.ForeColor = Palette.TextSecondary;
        _oauthHintLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        accCard.Controls.Add(_oauthHintLbl); cy += S(24);

        PlaceBtnIn(accCard, _googleSignInBtn, cx, cy, S(146), S(28), () => _ = HandleGoogleSignInAsync());
        PlaceBtnIn(accCard, _oauthConfigBtn, cx + S(152), cy, S(132), S(28), ShowOAuthClientConfigDialog);
        PlaceBtnIn(accCard, _googleSignOutBtn, cx + cw - S(82), cy, S(82), S(28), () => _ = HandleGoogleSignOutAsync());

        // Card 2 (Right-Top): Sync Actions & Elevated Zero-Delay Startup
        var syncCard = MakeCardPanel(halfW + S(14), y, w - halfW - S(14), S(156));
        page.Controls.Add(syncCard);
        int rx = S(12), ry = S(8), rw = syncCard.Width - S(24);
        syncCard.Controls.Add(SecLbl("2. 双向同步与管理员零延迟开机秒启", rx, ry)); ry += S(24);

        PlaceBtnIn(syncCard, _syncNowBtn, rx, ry, S(138), S(32), () => _ = RunSyncUiAsync(CloudSyncDirection.Auto));
        PlaceBtnIn(syncCard, _pushOnlyBtn, rx + S(146), ry, S(94), S(32), () => _ = RunSyncUiAsync(CloudSyncDirection.Push));
        PlaceBtnIn(syncCard, _pullOnlyBtn, rx + S(248), ry, S(104), S(32), () => _ = RunSyncUiAsync(CloudSyncDirection.Pull));
        ry += S(40);

        _autoStartupSyncCheck.Text = "每次启动电脑后台自动静默双向同步（延迟 5 秒）";
        _autoStartupSyncCheck.AutoSize = true; _autoStartupSyncCheck.ForeColor = Palette.TextSecondary;
        _autoStartupSyncCheck.Location = new Point(rx, ry);
        _autoStartupSyncCheck.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _config.AutoSyncOnStartup = _autoStartupSyncCheck.Checked;
            _config.TrySave(_appDataOverride);
            _settings.CloudSyncAutoOnStartup = _autoStartupSyncCheck.Checked;
            _settings.TrySave(_appDataOverride);
        };
        syncCard.Controls.Add(_autoStartupSyncCheck); ry += S(24);

        _elevatedStartupCheck.Text = "开机零延迟秒启（任务计划 ONLOGON 0s · 管理员 · Priority=1）";
        _elevatedStartupCheck.AutoSize = true; _elevatedStartupCheck.ForeColor = Palette.TextSecondary;
        _elevatedStartupCheck.Location = new Point(rx, ry);
        _elevatedStartupCheck.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            HandleElevatedStartupToggle(_elevatedStartupCheck.Checked);
        };
        syncCard.Controls.Add(_elevatedStartupCheck); ry += S(24);

        _alwaysAdminCheck.Text = "手动双击也始终以管理员运行";
        _alwaysAdminCheck.AutoSize = true; _alwaysAdminCheck.ForeColor = Palette.TextSecondary;
        _alwaysAdminCheck.Location = new Point(rx, ry);
        _alwaysAdminCheck.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _settings.AlwaysRunAsAdministrator = _alwaysAdminCheck.Checked;
            _settings.TrySave(_appDataOverride);
        };
        syncCard.Controls.Add(_alwaysAdminCheck);

        _privilegeStatusLbl.Bounds = new Rectangle(rx + S(198), ry + S(1), S(106), S(20));
        _privilegeStatusLbl.Font = UiPaintCache.PixelFont(11, true, DeviceDpi);
        syncCard.Controls.Add(_privilegeStatusLbl);
        PlaceBtnIn(syncCard, _relaunchAdminBtn, rx + rw - S(124), ry - S(4), S(124), S(24), HandleRelaunchAdmin);

        y += S(164);

        // Card 3 (Left-Middle): SR-0 Mandatory Credential E2E Encryption (Argon2id + 2SKD + DEK + Encrypted Paths)
        var e2eCard = MakeCardPanel(0, y, halfW, S(182));
        page.Controls.Add(e2eCard);
        cy = S(8);
        e2eCard.Controls.Add(SecLbl("3. 账号/OAuth/MCP 强制端到端加密（Argon2id + 2SKD + DEK）", cx, cy)); cy += S(20);
        _e2eStatusLbl.Bounds = new Rectangle(cx, cy, cw, S(30));
        _e2eStatusLbl.ForeColor = Palette.TextSecondary;
        _e2eStatusLbl.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        e2eCard.Controls.Add(_e2eStatusLbl); cy += S(32);

        _passphraseBox.UseSystemPasswordChar = true;
        _passphraseBox.PlaceholderText = $"输入主密码（至少 {CloudSyncCrypto.MinPassphraseLength} 位；账号/OAuth/MCP 禁止明文上传）";
        var ppWrap = WrapRoundedInput(_passphraseBox, 7, new Padding(8, 4, 8, 4));
        ppWrap.SetBounds(cx, cy, cw, S(26));
        e2eCard.Controls.Add(ppWrap); cy += S(30);

        _secretKeyBox.PlaceholderText = "2SKD 128-bit Secret Key（FTC2-XXXX-...；新建留空自动生成）";
        var skWrap = WrapRoundedInput(_secretKeyBox, 7, new Padding(8, 4, 8, 4));
        skWrap.SetBounds(cx, cy, cw, S(26));
        e2eCard.Controls.Add(skWrap); cy += S(30);

        _require2SkdCheck.Text = "启用 2SKD 双密钥（Secret Key）";
        _require2SkdCheck.AutoSize = true;
        _require2SkdCheck.ForeColor = Palette.TextSecondary;
        _require2SkdCheck.Location = new Point(cx, cy);
        e2eCard.Controls.Add(_require2SkdCheck);

        _encryptPathsCheck.Text = "文件名/目录密文封装";
        _encryptPathsCheck.AutoSize = true;
        _encryptPathsCheck.ForeColor = Palette.TextSecondary;
        _encryptPathsCheck.Location = new Point(cx + S(206), cy);
        e2eCard.Controls.Add(_encryptPathsCheck);
        cy += S(24);

        int btnGap = S(6);
        int b1W = S(104), b2W = S(96), b3W = S(96);
        int b4W = Math.Max(S(74), cw - b1W - b2W - b3W - btnGap * 3);
        PlaceBtnIn(e2eCard, _passphraseApplyBtn, cx, cy, b1W, S(28), () => _ = HandleEnableOrUnlockPassphraseAsync());
        PlaceBtnIn(e2eCard, _rotatePassphraseBtn, cx + b1W + btnGap, cy, b2W, S(28), () => _ = HandleRotateMasterPassphraseAsync());
        PlaceBtnIn(e2eCard, _migrateLegacyBtn, cx + b1W + b2W + btnGap * 2, cy, b3W, S(28), () => _ = HandleMigrateLegacyVaultAsync());
        PlaceBtnIn(e2eCard, _passphraseDisableBtn, cx + b1W + b2W + b3W + btnGap * 3, cy, b4W, S(28), HandleDisablePassphrase);

        // Card 4 (Right-Middle): Optional Notion Bidirectional Memory Mirror
        var notionCard = MakeCardPanel(halfW + S(14), y, w - halfW - S(14), S(182));
        page.Controls.Add(notionCard);
        ry = S(10);
        notionCard.Controls.Add(SecLbl("4. 可选：Notion 双向镜像「关于我的记忆」", rx, ry)); ry += S(24);

        _notionEnabledCheck.Text = "启用 Notion 个人记忆双向同步（手机随时改，开机自动合并注入）";
        _notionEnabledCheck.AutoSize = true; _notionEnabledCheck.ForeColor = Palette.TextSecondary;
        _notionEnabledCheck.Location = new Point(rx, ry);
        notionCard.Controls.Add(_notionEnabledCheck); ry += S(28);

        _notionTokenBox.UseSystemPasswordChar = true;
        _notionTokenBox.PlaceholderText = "Notion Internal Integration Token (ntn_... / secret_...)";
        var ntWrap = WrapRoundedInput(_notionTokenBox, 7, new Padding(8, 4, 8, 4));
        ntWrap.SetBounds(rx, ry, rw, S(26));
        notionCard.Controls.Add(ntWrap); ry += S(34);

        _notionPageBox.PlaceholderText = "Notion 父页面链接或 Database ID";
        var npWrap = WrapRoundedInput(_notionPageBox, 7, new Padding(8, 4, 8, 4));
        npWrap.SetBounds(rx, ry, rw, S(26));
        notionCard.Controls.Add(npWrap);
        ry += S(38);

        PlaceBtnIn(notionCard, _notionTestBtn, rx, ry, S(168), S(28), () => _ = HandleTestNotionAsync());
        PlaceBtnIn(notionCard, _notionSaveBtn, rx + S(176), ry, S(138), S(28), HandleSaveNotionConfig);

        y += S(190);

        // Bottom: Live Sync Progress & Log
        page.Controls.Add(SecLbl("实时同步状态与日志（强制凭据加密 · ETag 乐观锁防覆盖 · 自动过滤超大依赖与二进制）", 0, y)); y += S(20);
        _syncLogBox.Multiline = true;
        _syncLogBox.ReadOnly = true;
        _syncLogBox.ScrollBars = ScrollBars.Vertical;
        _syncLogBox.Font = new Font(UiTypography.MonoFamilyName, 8.6f);
        var logWrap = WrapRoundedInput(_syncLogBox, 8, new Padding(8, 6, 8, 6));
        logWrap.SetBounds(0, y, w, Math.Max(S(110), page.Height - y - S(4)));
        page.Controls.Add(logWrap);
    }

    // ==================== TAB 1: Unified "About Me" Personal Memory Center ====================

    private void BuildMemoryTab(Panel page)
    {
        int w = page.Width, h = page.Height;
        int topH = S(32);

        _memFilterCategory.DropDownStyle = ComboBoxStyle.DropDownList;
        _memFilterCategory.Bounds = new Rectangle(0, 2, S(142), S(28));
        _memFilterCategory.Items.Add("全部分类");
        foreach (var cat in Enum.GetValues<PersonalMemoryCategory>())
            _memFilterCategory.Items.Add(PersonalMemoryService.GetCategoryDisplayName(cat));
        _memFilterCategory.SelectedIndex = 0;
        _memFilterCategory.SelectedIndexChanged += (_, _) => RefreshMemoryList();
        page.Controls.Add(_memFilterCategory);

        _memSearchBox.PlaceholderText = "搜索标题、内容或标签…";
        var searchWrap = WrapRoundedInput(_memSearchBox, 7, new Padding(8, 5, 8, 4));
        searchWrap.SetBounds(S(150), 0, S(210), S(28));
        _memSearchBox.TextChanged += (_, _) => RefreshMemoryList();
        page.Controls.Add(searchWrap);

        PlaceBtnIn(page, _memNewBtn, S(368), 0, S(104), S(28), ClearMemoryEditorForNew);
        PlaceBtnIn(page, _memPreviewBtn, w - S(278), 0, S(126), S(28), ShowMemoryMarkdownPreview);
        PlaceBtnIn(page, _memInjectAllBtn, w - S(146), 0, S(146), S(28), HandleInjectMemoriesNow);

        int bodyY = topH + S(8);
        int bodyH = h - bodyY - S(28);
        int leftW = S(320);

        _memListBox.Bounds = new Rectangle(0, bodyY, leftW, bodyH);
        _memListBox.BackColor = Palette.CardBackground;
        _memListBox.ForeColor = Palette.TextPrimary;
        _memListBox.BorderStyle = BorderStyle.FixedSingle;
        _memListBox.IntegralHeight = false;
        _memListBox.SelectedIndexChanged += (_, _) => LoadSelectedMemoryIntoEditor();
        page.Controls.Add(_memListBox);

        var editCard = MakeCardPanel(leftW + S(14), bodyY, w - leftW - S(14), bodyH);
        page.Controls.Add(editCard);
        int ex = S(14), ey = S(12), ew = editCard.Width - S(28);

        editCard.Controls.Add(SecLbl("编辑个人记忆条目（自动同步至 Google Drive / Notion 并注入各 Agent 规则）", ex, ey)); ey += S(24);

        editCard.Controls.Add(Lbl("分类：", ex, ey + S(5)));
        _memEditCategory.DropDownStyle = ComboBoxStyle.DropDownList;
        _memEditCategory.Bounds = new Rectangle(ex + S(48), ey, S(146), S(28));
        foreach (var cat in Enum.GetValues<PersonalMemoryCategory>())
            _memEditCategory.Items.Add(PersonalMemoryService.GetCategoryDisplayName(cat));
        _memEditCategory.SelectedIndex = 1;
        editCard.Controls.Add(_memEditCategory);

        _memEditPinned.Text = "置顶优先"; _memEditPinned.AutoSize = true; _memEditPinned.ForeColor = Palette.TextSecondary;
        _memEditPinned.Location = new Point(ex + S(210), ey + S(4));
        editCard.Controls.Add(_memEditPinned);

        _memEditEnabled.Text = "启用注入"; _memEditEnabled.AutoSize = true; _memEditEnabled.Checked = true; _memEditEnabled.ForeColor = Palette.TextSecondary;
        _memEditEnabled.Location = new Point(ex + S(304), ey + S(4));
        editCard.Controls.Add(_memEditEnabled);
        ey += S(34);

        editCard.Controls.Add(Lbl("标题：", ex, ey + S(5)));
        _memEditTitle.PlaceholderText = "例如：我的技术栈与回复偏好 / 当前毕业设计项目";
        var tWrap = WrapRoundedInput(_memEditTitle, 7, new Padding(8, 5, 8, 5));
        tWrap.SetBounds(ex + S(48), ey, ew - S(48), S(28));
        editCard.Controls.Add(tWrap);
        ey += S(36);

        editCard.Controls.Add(Lbl("标签：", ex, ey + S(5)));
        _memEditTags.PlaceholderText = "逗号分隔，如：STM32, 毕设, 简体中文, C#";
        var tagWrap = WrapRoundedInput(_memEditTags, 7, new Padding(8, 5, 8, 5));
        tagWrap.SetBounds(ex + S(48), ey, ew - S(48), S(28));
        editCard.Controls.Add(tagWrap);
        ey += S(36);

        editCard.Controls.Add(Lbl("记忆内容（AI 会在所有工具中读取此内容）：", ex, ey)); ey += S(20);
        _memEditContent.Multiline = true;
        _memEditContent.ScrollBars = ScrollBars.Vertical;
        _memEditContent.AcceptsReturn = true;
        var cWrap = WrapRoundedInput(_memEditContent, 8, new Padding(8, 6, 8, 6));
        int contentH = Math.Max(S(140), bodyH - ey - S(50));
        cWrap.SetBounds(ex, ey, ew, contentH);
        editCard.Controls.Add(cWrap);
        ey += contentH + S(10);

        PlaceBtnIn(editCard, _memSaveBtn, ex, ey, S(186), S(32), HandleSaveMemoryEntry);
        PlaceBtnIn(editCard, _memDeleteBtn, ex + S(196), ey, S(94), S(32), HandleDeleteMemoryEntry);

        _memStatusLbl.Bounds = new Rectangle(0, h - S(22), w, S(20));
        _memStatusLbl.ForeColor = Palette.TextSecondary;
        page.Controls.Add(_memStatusLbl);
    }

    // ==================== TAB 2: Agents, Skills & MCP ====================

    private void BuildAgentsTab(Panel page)
    {
        int w = page.Width, h = page.Height;
        int y = 0;

        _globalSkillsCheck.Text = "Skills"; _globalSkillsCheck.AutoSize = true; _globalSkillsCheck.ForeColor = Palette.TextPrimary; _globalSkillsCheck.Location = new Point(0, y + S(5));
        _globalMcpCheck.Text = "MCP"; _globalMcpCheck.AutoSize = true; _globalMcpCheck.ForeColor = Palette.TextPrimary; _globalMcpCheck.Location = new Point(S(68), y + S(5));
        _globalNativeMemCheck.Text = "原生记忆"; _globalNativeMemCheck.AutoSize = true; _globalNativeMemCheck.ForeColor = Palette.TextPrimary; _globalNativeMemCheck.Location = new Point(S(130), y + S(5));
        _globalRulesCheck.Text = "规则/Hooks"; _globalRulesCheck.AutoSize = true; _globalRulesCheck.ForeColor = Palette.TextPrimary; _globalRulesCheck.Location = new Point(S(212), y + S(5));
        _globalAccountsCheck.Text = "Codex账号"; _globalAccountsCheck.AutoSize = true; _globalAccountsCheck.ForeColor = Palette.TextPrimary; _globalAccountsCheck.Location = new Point(S(300), y + S(5));
        _globalAgAccountsCheck.Text = "反重力令牌(慎用)"; _globalAgAccountsCheck.AutoSize = true; _globalAgAccountsCheck.ForeColor = Palette.TextSecondary; _globalAgAccountsCheck.Location = new Point(S(382), y + S(5));

        foreach (var chk in new[] { _globalSkillsCheck, _globalMcpCheck, _globalNativeMemCheck, _globalRulesCheck, _globalAccountsCheck, _globalAgAccountsCheck })
        {
            chk.CheckedChanged += (_, _) => SaveGlobalAssetToggles();
            page.Controls.Add(chk);
        }

        page.Controls.Add(Lbl("上限(MB)：", S(506), y + S(6)));
        _maxFileMbUpDown.Minimum = 1; _maxFileMbUpDown.Maximum = 50; _maxFileMbUpDown.Value = 5;
        _maxFileMbUpDown.Bounds = new Rectangle(S(572), y + S(3), S(50), S(24));
        _maxFileMbUpDown.ValueChanged += (_, _) => SaveGlobalAssetToggles();
        page.Controls.Add(_maxFileMbUpDown);

        PlaceBtnIn(page, _rescanAgentsBtn, w - S(244), y, S(94), S(28), () => RefreshAgentsList(scanSkipped: true));
        PlaceBtnIn(page, _addCustomAgentBtn, w - S(142), y, S(142), S(28), ShowAddCustomAgentDialog);
        y += S(36);

        int lvH = h - y - S(146);
        _agentListView.Bounds = new Rectangle(0, y, w, lvH);
        _agentListView.View = View.Details;
        _agentListView.FullRowSelect = true;
        _agentListView.GridLines = true;
        _agentListView.BackColor = Palette.CardBackground;
        _agentListView.ForeColor = Palette.TextPrimary;
        _agentListView.Columns.Add("Agent", S(170));
        _agentListView.Columns.Add("检测状态", S(74));
        _agentListView.Columns.Add("总开关", S(62));
        _agentListView.Columns.Add("Skills", S(74));
        _agentListView.Columns.Add("MCP", S(66));
        _agentListView.Columns.Add("记忆注入", S(74));
        _agentListView.Columns.Add("原生记忆", S(74));
        _agentListView.Columns.Add("说明 / 路径", w - S(616));
        _agentListView.DoubleClick += (_, _) => ToggleSelectedAgentFlag("enabled");
        page.Controls.Add(_agentListView);
        y += lvH + S(8);

        PlaceBtnIn(page, _toggleAgentEnableBtn, 0, y, S(92), S(28), () => ToggleSelectedAgentFlag("enabled"));
        PlaceBtnIn(page, _toggleAgentSkillsBtn, S(98), y, S(92), S(28), () => ToggleSelectedAgentFlag("skills"));
        PlaceBtnIn(page, _toggleAgentMcpBtn, S(196), y, S(92), S(28), () => ToggleSelectedAgentFlag("mcp"));
        PlaceBtnIn(page, _toggleAgentMemBtn, S(294), y, S(108), S(28), () => ToggleSelectedAgentFlag("memory"));
        PlaceBtnIn(page, _removeCustomAgentBtn, w - S(104), y, S(104), S(28), RemoveSelectedCustomAgent);
        y += S(36);

        page.Controls.Add(SecLbl("大文件与依赖过滤诊断（自动排除 node_modules / .venv / .git / 浏览器二进制与超限文件）", 0, y)); y += S(20);
        _skippedFilesBox.Multiline = true; _skippedFilesBox.ReadOnly = true; _skippedFilesBox.ScrollBars = ScrollBars.Vertical;
        _skippedFilesBox.Font = new Font(UiTypography.MonoFamilyName, 8.4f);
        var skWrap = WrapRoundedInput(_skippedFilesBox, 7, new Padding(8, 5, 8, 5));
        skWrap.SetBounds(0, y, w, Math.Max(S(68), h - y - S(4)));
        page.Controls.Add(skWrap);
    }

    // ==================== TAB 3: History & Rollback Snapshots ====================

    private void BuildHistoryTab(Panel page)
    {
        int w = page.Width, h = page.Height;
        int y = 0;

        page.Controls.Add(SecLbl("最近云同步记录（保留近 50 次）", 0, y + S(4)));
        PlaceBtnIn(page, _refreshHistoryBtn, w - S(96), y, S(96), S(26), RefreshHistoryAndSnapshots);
        y += S(32);

        int histH = (h - S(92)) / 2;
        _historyListView.Bounds = new Rectangle(0, y, w, histH);
        _historyListView.View = View.Details;
        _historyListView.FullRowSelect = true;
        _historyListView.GridLines = true;
        _historyListView.BackColor = Palette.CardBackground;
        _historyListView.ForeColor = Palette.TextPrimary;
        _historyListView.Columns.Add("时间", S(140));
        _historyListView.Columns.Add("触发", S(74));
        _historyListView.Columns.Add("状态", S(62));
        _historyListView.Columns.Add("上传/下载/合并/冲突", S(142));
        _historyListView.Columns.Add("摘要", w - S(440));
        page.Controls.Add(_historyListView);
        y += histH + S(12);

        page.Controls.Add(SecLbl("本地覆盖前自动快照（支持一键无损回滚）", 0, y + S(4)));
        PlaceBtnIn(page, _restoreSnapBtn, w - S(284), y, S(156), S(28), HandleRestoreSelectedSnapshot);
        PlaceBtnIn(page, _openSnapDirBtn, w - S(120), y, S(120), S(28), OpenSnapshotsFolder);
        y += S(34);

        _snapshotListView.Bounds = new Rectangle(0, y, w, Math.Max(S(100), h - y - S(4)));
        _snapshotListView.View = View.Details;
        _snapshotListView.FullRowSelect = true;
        _snapshotListView.GridLines = true;
        _snapshotListView.BackColor = Palette.CardBackground;
        _snapshotListView.ForeColor = Palette.TextPrimary;
        _snapshotListView.Columns.Add("快照 ID", S(176));
        _snapshotListView.Columns.Add("创建时间", S(146));
        _snapshotListView.Columns.Add("原因", S(116));
        _snapshotListView.Columns.Add("备份文件数", S(84));
        _snapshotListView.Columns.Add("包含路径预览", w - S(544));
        page.Controls.Add(_snapshotListView);
    }

    // ==================== Refresh & UI Binding ====================

    public void RefreshAllTabs()
    {
        _config = CloudSyncConfig.Load(_appDataOverride);
        _memoryDoc = PersonalMemoryService.Load(_appDataOverride);
        RefreshAccountAndSyncTab();
        RefreshMemoryList();
        RefreshAgentsList(scanSkipped: _activeTab == 2);
        RefreshHistoryAndSnapshots();
    }

    private void RefreshAccountAndSyncTab()
    {
        _suppressUiEvents = true;
        try
        {
            _backendCombo.SelectedIndex = Math.Clamp((int)_config.StorageBackend, 0, 2);
            bool isGoogle = _config.StorageBackend == CloudStorageBackendKind.GoogleDrive;
            _googleSignInBtn.Visible = isGoogle;
            _oauthConfigBtn.Visible = isGoogle;
            _googleSignOutBtn.Visible = isGoogle;

            if (isGoogle)
            {
                var acc = GoogleCloudAuthService.LoadAccount(_appDataOverride);
                var oauthCfg = GoogleCloudAuthService.LoadOAuthClientConfig(_appDataOverride);

                if (acc is not null)
                {
                    _accountStatusLbl.Text = $"✓ 已登录：{acc.Email}{(string.IsNullOrWhiteSpace(acc.DisplayName) ? "" : $" ({acc.DisplayName})")}\n云端目录：Google Drive / {GoogleDriveSyncProvider.DefaultRootFolderName}";
                    _accountStatusLbl.ForeColor = Palette.HealthyDot;
                    _googleSignInBtn.Text = "↻ 重新授权 / 换号";
                    _googleSignOutBtn.Enabled = true;
                }
                else
                {
                    _accountStatusLbl.Text = "未登录 Google 云同步账号（或上方切换 WebDAV / S3 R2 免 OAuth 同步）";
                    _accountStatusLbl.ForeColor = Palette.TextSecondary;
                    _googleSignInBtn.Text = "🔑 登录 Google 账号";
                    _googleSignOutBtn.Enabled = false;
                }

                _oauthHintLbl.Text = oauthCfg is { IsValid: true }
                    ? $"OAuth 客户端已就绪（{oauthCfg.ClientId[..Math.Min(18, oauthCfg.ClientId.Length)]}… · drive.file）"
                    : "首次使用需先点击「配置 OAuth 客户端」填入个人免费 Desktop OAuth Client ID";
            }
            else if (_config.StorageBackend == CloudStorageBackendKind.WebDav)
            {
                if (_config.WebDav.IsConfigured)
                {
                    _accountStatusLbl.Text = $"✓ WebDAV 已配置：{_config.WebDav.EndpointUrl}\n目录：/{_config.WebDav.RootFolder}（账号：{(string.IsNullOrWhiteSpace(_config.WebDav.Username) ? "匿名" : _config.WebDav.Username)}）";
                    _accountStatusLbl.ForeColor = Palette.HealthyDot;
                }
                else
                {
                    _accountStatusLbl.Text = "尚未配置 WebDAV 参数（支持坚果云 / AList / 群晖 / Nextcloud，0 OAuth）";
                    _accountStatusLbl.ForeColor = Palette.TextSecondary;
                }
                _oauthHintLbl.Text = "点击上方「⚙ 配置后端」填写地址与密码（本地 DPAPI 加密保存）并「✦ 测试连接」";
            }
            else
            {
                if (_config.S3.IsConfigured)
                {
                    _accountStatusLbl.Text = $"✓ S3 / R2 已配置：{_config.S3.EndpointUrl}\nBucket：{_config.S3.Bucket} · Prefix：{_config.S3.Prefix} · Region：{_config.S3.Region}";
                    _accountStatusLbl.ForeColor = Palette.HealthyDot;
                }
                else
                {
                    _accountStatusLbl.Text = "尚未配置 S3 / Cloudflare R2 参数（免费 10 GB、AWS SigV4、支持 If-Match 乐观锁）";
                    _accountStatusLbl.ForeColor = Palette.TextSecondary;
                }
                _oauthHintLbl.Text = "点击上方「⚙ 配置后端」填写 Endpoint / Bucket / AK / SK（本地 DPAPI 加密保存）";
            }

            _autoStartupSyncCheck.Checked = _config.AutoSyncOnStartup;
            var startupStatus = StartupElevationService.QueryStatus();
            _elevatedStartupCheck.Checked = startupStatus.Mode == StartupRegistrationMode.ElevatedTaskScheduler;
            _alwaysAdminCheck.Checked = _settings.AlwaysRunAsAdministrator;

            if (startupStatus.IsCurrentProcessElevated)
            {
                _privilegeStatusLbl.Text = "🛡 管理员最高权";
                _privilegeStatusLbl.ForeColor = Palette.HealthyDot;
                _relaunchAdminBtn.Enabled = false;
                _relaunchAdminBtn.Text = "🛡 已是管理员";
            }
            else
            {
                _privilegeStatusLbl.Text = "标准用户模式";
                _privilegeStatusLbl.ForeColor = Palette.TextSecondary;
                _relaunchAdminBtn.Enabled = true;
                _relaunchAdminBtn.Text = "🛡 管理员重启";
            }

            if (_config.EncryptMcpSecrets && CloudSyncCrypto.TryGetCachedVaultKeys(_config, out _, out _, out var vaultVer, out _))
            {
                if (vaultVer == CloudSyncCrypto.FormatVersionV2)
                {
                    var kdfDesc = _config.RequireSecretKey ? "Argon2id-2SKD" : "Argon2id";
                    var pathDesc = _config.EncryptRemotePaths ? " · 密文路径" : "";
                    _e2eStatusLbl.Text = $"🔒 SR-0 v2 已解锁（{kdfDesc} + 每对象 DEK{pathDesc} · 本机 DPAPI 缓存）";
                    _e2eStatusLbl.ForeColor = Palette.HealthyDot;
                }
                else
                {
                    _e2eStatusLbl.Text = "⚠ 旧版 PBKDF2-SHA256 只读解密模式：可拉取旧密文，上传凭据请先点击「⬆ 迁移旧版」";
                    _e2eStatusLbl.ForeColor = Palette.WarningDot;
                }
                _require2SkdCheck.Checked = _config.RequireSecretKey;
                _encryptPathsCheck.Checked = _config.EncryptRemotePaths;
            }
            else if (_config.EncryptMcpSecrets)
            {
                _e2eStatusLbl.Text = "⚠ 已开启加密但本机尚未解锁，请输入主密码（及 Secret Key）点击「🔒 启用/解锁」";
                _e2eStatusLbl.ForeColor = Palette.WarningDot;
                _require2SkdCheck.Checked = _config.RequireSecretKey;
                _encryptPathsCheck.Checked = _config.EncryptRemotePaths;
            }
            else
            {
                _e2eStatusLbl.Text = "⚠ 未启用加密：仅同步记忆与技能；账号、OAuth 令牌与 MCP 密钥禁止明文上传";
                _e2eStatusLbl.ForeColor = Palette.TextSecondary;
                _require2SkdCheck.Checked = true;
                _encryptPathsCheck.Checked = true;
            }

            _notionEnabledCheck.Checked = _config.Notion.Enabled;
            var decNotionToken = CloudSyncCrypto.UnprotectLocalString(_config.Notion.ProtectedToken);
            if (!string.IsNullOrWhiteSpace(decNotionToken)) _notionTokenBox.Text = decNotionToken;
            _notionPageBox.Text = !string.IsNullOrWhiteSpace(_config.Notion.ParentPageId) ? _config.Notion.ParentPageId : _config.Notion.DatabaseId;

            _globalSkillsCheck.Checked = _config.SyncSkills;
            _globalMcpCheck.Checked = _config.SyncMcp;
            _globalNativeMemCheck.Checked = _config.SyncNativeMemories;
            _globalRulesCheck.Checked = _config.SyncRulesAndHooks;
            _globalAccountsCheck.Checked = _config.SyncAccounts;
            _globalAgAccountsCheck.Checked = _config.SyncAntigravityAccounts;
            _maxFileMbUpDown.Value = Math.Clamp(_config.MaxSingleFileMb, 1, 50);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RefreshMemoryList()
    {
        var query = (_memSearchBox.Text ?? string.Empty).Trim();
        int catIdx = _memFilterCategory.SelectedIndex;

        _filteredMemories = _memoryDoc.Entries
            .Where(e => !e.Deleted)
            .Where(e => catIdx <= 0 || (int)e.Category == catIdx - 1)
            .Where(e => string.IsNullOrWhiteSpace(query)
                        || e.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || e.Content.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || (e.Tags ?? []).Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e => e.Pinned)
            .ThenBy(e => e.Category)
            .ThenByDescending(e => e.UpdatedUtc)
            .ToList();

        _memListBox.BeginUpdate();
        _memListBox.Items.Clear();
        int selectIdx = -1;
        for (int i = 0; i < _filteredMemories.Count; i++)
        {
            var e = _filteredMemories[i];
            var pin = e.Pinned ? "★ " : "";
            var off = e.Enabled ? "" : "[停用] ";
            var cat = PersonalMemoryService.GetCategoryDisplayName(e.Category);
            var title = string.IsNullOrWhiteSpace(e.Title) ? (e.Content.Length > 24 ? e.Content[..24] + "…" : e.Content) : e.Title;
            _memListBox.Items.Add($"{pin}{off}[{cat}] {title}");
            if (!string.IsNullOrWhiteSpace(_editingMemoryId) && e.Id.Equals(_editingMemoryId, StringComparison.OrdinalIgnoreCase))
                selectIdx = i;
        }
        _memListBox.EndUpdate();
        if (selectIdx >= 0) _memListBox.SelectedIndex = selectIdx;

        var activeTotal = _memoryDoc.Entries.Count(e => !e.Deleted && e.Enabled);
        _memStatusLbl.Text = $"共 {_memoryDoc.Entries.Count(e => !e.Deleted)} 条个人记忆（已启用 {activeTotal} 条）· 点击「保存并注入全部 Agent」即刻同步写入 GEMINI.md / AGENTS.md / CLAUDE.md / dsh 等规则文件";
    }

    private void RefreshAgentsList(bool scanSkipped = false)
    {
        _agentOverviews = AgentSyncAdapters.InspectAgents(_config).ToList();
        _agentListView.BeginUpdate();
        _agentListView.Items.Clear();
        foreach (var ov in _agentOverviews)
        {
            var d = ov.Descriptor;
            var t = ov.Toggle;
            var item = new ListViewItem(d.DisplayName) { Tag = ov };
            item.SubItems.Add(ov.IsDetected ? "✓ 已检测" : "未安装");
            item.SubItems.Add(t.Enabled ? "✓ 开启" : "已停用");
            item.SubItems.Add(string.IsNullOrWhiteSpace(d.SkillsDir) ? "—" : $"{(t.SyncSkills ? "✓" : "×")} ({ov.SkillCount})");
            item.SubItems.Add(string.IsNullOrWhiteSpace(d.McpPrimaryPath) ? "—" : (t.SyncMcp ? (ov.HasMcpConfig ? "✓ 有" : "✓ 空") : "× 关"));
            item.SubItems.Add(string.IsNullOrWhiteSpace(d.MemoryInjectPath) ? "—" : (t.InjectPersonalMemory ? "✓ 注入" : "× 关"));
            item.SubItems.Add(ov.NativeMemoryFileCount > 0 ? $"{(t.SyncNativeMemories ? "✓" : "×")} ({ov.NativeMemoryFileCount})" : "—");
            item.SubItems.Add(d.DetectRootDir ?? d.SkillsDir ?? d.McpPrimaryPath ?? d.MemoryInjectPath ?? "");
            if (!ov.IsDetected) item.ForeColor = Palette.TextSecondary;
            _agentListView.Items.Add(item);
        }
        _agentListView.EndUpdate();

        if (!scanSkipped) return;
        _skippedFilesBox.Text = "正在扫描大文件与依赖过滤清单…";
        _ = Task.Run(() =>
        {
            var skipped = new List<CloudSyncSkippedFile>();
            try { _ = AgentSyncAdapters.ScanLocalAssets(_config, skipped); } catch { }
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (skipped.Count == 0)
                    _skippedFilesBox.Text = $"✓ 当前所有启用 Agent 目录下未发现超过 {_config.MaxSingleFileMb} MB 的大文件（node_modules / .venv / .git / 二进制已静默自动跳过）。";
                else
                    _skippedFilesBox.Text = string.Join(Environment.NewLine,
                        skipped.Take(30).Select(s => $"[已跳过] {s.AgentId}/{s.SkillName}/{s.RelPath} ({CloudSyncFilter.FormatBytes(s.SizeBytes)}) — {s.Reason}"));
            });
        });
    }

    private void RefreshHistoryAndSnapshots()
    {
        var hist = CloudSyncEngine.LoadHistory(_appDataOverride);
        _historyListView.BeginUpdate();
        _historyListView.Items.Clear();
        foreach (var h in hist)
        {
            var item = new ListViewItem(h.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            item.SubItems.Add(h.Trigger);
            item.SubItems.Add(h.Success ? "✓ 成功" : "✗ 失败");
            item.SubItems.Add($"↑{h.Uploaded} / ↓{h.Downloaded} / ⇄{h.Merged} / !{h.Conflicts}");
            item.SubItems.Add(h.Summary);
            _historyListView.Items.Add(item);
        }
        _historyListView.EndUpdate();

        _snapshots = CloudSyncEngine.ListSnapshots(_appDataOverride);
        _snapshotListView.BeginUpdate();
        _snapshotListView.Items.Clear();
        foreach (var sn in _snapshots)
        {
            var item = new ListViewItem(sn.SnapshotId) { Tag = sn };
            item.SubItems.Add(sn.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            item.SubItems.Add(sn.Reason);
            item.SubItems.Add(sn.Files.Count.ToString());
            item.SubItems.Add(string.Join(", ", sn.Files.Take(4).Select(f => Path.GetFileName(f.OriginalPath))));
            _snapshotListView.Items.Add(item);
        }
        _snapshotListView.EndUpdate();
    }

    // ==================== Actions ====================

    private async Task HandleGoogleSignInAsync()
    {
        if (_isBusy) return;
        var cfg = GoogleCloudAuthService.LoadOAuthClientConfig(_appDataOverride);
        if (cfg is null || !cfg.IsValid)
        {
            ShowOAuthClientConfigDialog();
            cfg = GoogleCloudAuthService.LoadOAuthClientConfig(_appDataOverride);
            if (cfg is null || !cfg.IsValid) return;
        }

        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try
        {
            var res = await GoogleCloudAuthService.SignInInteractiveAsync(AppendLog, null, _opCts.Token, _appDataOverride);
            AppendLog(res.Success ? $"✓ {res.Message}" : $"✗ {res.Message}");
            RefreshAccountAndSyncTab();
            _onSettingsOrStartupChanged?.Invoke();

            if (res.Success)
            {
                AppendLog("正在执行首次登录后自动云端拉取合并…");
                await RunSyncUiCoreAsync(CloudSyncDirection.Auto);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandleGoogleSignOutAsync()
    {
        if (MessageBox.Show(this, "确定退出 Google 云同步账号吗？\n本地已同步的 Skill、MCP 和记忆不会被删除。", "退出云账号", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        await GoogleCloudAuthService.SignOutAsync(revokeRemote: true, _appDataOverride);
        AppendLog("已退出 Google 云同步账号。");
        RefreshAccountAndSyncTab();
        _onSettingsOrStartupChanged?.Invoke();
    }

    private async Task RunSyncUiAsync(CloudSyncDirection direction)
    {
        if (_isBusy) return;
        SetBusy(true);
        _opCts = new CancellationTokenSource();
        try { await RunSyncUiCoreAsync(direction); }
        finally { SetBusy(false); }
    }

    private async Task RunSyncUiCoreAsync(CloudSyncDirection direction)
    {
        var token = _opCts?.Token ?? CancellationToken.None;
        var res = await CloudSyncEngine.SyncAsync(
            direction,
            trigger: "manual",
            onProgress: msg => BeginInvoke(() => { if (!IsDisposed) AppendLog(msg); }),
            ct: token,
            appDataOverride: _appDataOverride);

        if (!res.Success)
        {
            AppendLog($"✗ 同步失败：{res.Message}");
            if (res.NeedsPassphraseUnlock)
                AppendLog("🔒 提示：云端已开启主密码加密，请在左侧输入主密码（如启用 2SKD 需同时填写 Secret Key）点击「🔒 启用/解锁」。");
            else if (res.ManifestConflict && !string.IsNullOrWhiteSpace(res.ConflictSnapshotPath))
                AppendLog($"⚠ HTTP 412 冲突快照已保存至：{res.ConflictSnapshotPath}（未覆盖远端 manifest.json）。");
            else if (res.Message.Contains("drive.googleapis.com", StringComparison.OrdinalIgnoreCase) && res.Message.Contains("403", StringComparison.OrdinalIgnoreCase))
            {
                var urlMatch = System.Text.RegularExpressions.Regex.Match(res.Message, @"https://console\.[^\s""']+");
                var enableUrl = urlMatch.Success ? urlMatch.Value.TrimEnd('.', ',') : "https://console.cloud.google.com/apis/library/drive.googleapis.com";
                AppendLog($"ℹ 请先在对应 Google Cloud 项目中启用 Google Drive API：{enableUrl}");
                if (MessageBox.Show(
                    this,
                    $"你的 OAuth 凭据所属的 Google Cloud 项目尚未启用 Google Drive API（免费，无需绑卡/开试用）。\n\n是否立即在浏览器打开直达页面点击「启用」？\n{enableUrl}",
                    "需要启用 Google Drive API",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo { FileName = enableUrl, UseShellExecute = true }); } catch { }
                }
            }
        }
        else if (res.NeedsPassphraseUnlock)
        {
            AppendLog("🔒 提示：云端已开启主密码加密，请在左侧输入主密码（及 Secret Key）点击「🔒 启用/解锁」后再同步。");
        }

        if (res.BlockedSensitiveCount > 0)
            AppendLog($"🔒 安全策略已拦截 {res.BlockedSensitiveCount} 项敏感凭据（账号/OAuth/MCP）明文上传，请先启用至少 {CloudSyncCrypto.MinPassphraseLength} 位主密码加密。");
        if (res.LegacyEncryptionDetected)
            AppendLog("ℹ 检测到旧版 PBKDF2-SHA256 密文（已按只读模式解密），建议点击「⬆ 迁移旧版」生成只读备份并升级至 SR-0 v2。");
        foreach (var ch in res.Changes.Take(25))
            AppendLog($"  [{ch.Action}] {ch.RelPath} — {ch.Detail}");
        if (res.SkippedLargeFiles.Count > 0)
            AppendLog($"  ℹ 已自动跳过 {res.SkippedLargeFiles.Count} 个超大文件（可在「Agent / Skill / MCP」页签查看明细）。");
        if (!string.IsNullOrWhiteSpace(res.SnapshotId))
            AppendLog($"  💾 已自动创建覆盖前本地回滚快照：{res.SnapshotId}");

        RefreshAllTabs();
        _onSettingsOrStartupChanged?.Invoke();
    }

    private void HandleBackendSelectionChanged()
    {
        if (_suppressUiEvents) return;
        _config.StorageBackend = (CloudStorageBackendKind)Math.Clamp(_backendCombo.SelectedIndex, 0, 2);
        _config.TrySave(_appDataOverride);
        AppendLog($"已切换云存储后端为：{_backendCombo.SelectedItem}。");
        RefreshAccountAndSyncTab();
    }

    private void HandleConfigureSelectedBackend()
    {
        switch (_config.StorageBackend)
        {
            case CloudStorageBackendKind.WebDav:
                ShowWebDavConfigDialog();
                break;
            case CloudStorageBackendKind.S3Compatible:
                ShowS3ConfigDialog();
                break;
            case CloudStorageBackendKind.GoogleDrive:
            default:
                ShowOAuthClientConfigDialog();
                break;
        }
    }

    private async Task HandleTestBackendConnectionAsync()
    {
        if (_isBusy) return;
        SetBusy(true);
        try
        {
            var (ok, msg) = await CloudSyncEngine.TestStorageConnectionAsync(_config, CancellationToken.None, _appDataOverride);
            AppendLog(ok ? $"✓ {msg}" : $"✗ {msg}");
            MessageBox.Show(this, msg, ok ? "连接测试成功" : "连接测试失败", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandleEnableOrUnlockPassphraseAsync()
    {
        var pw = _passphraseBox.Text;
        var sk = _secretKeyBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(pw))
        {
            MessageBox.Show(this, $"请先输入同步主密码（新建至少 {CloudSyncCrypto.MinPassphraseLength} 位）。", "主密码", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        SetBusy(true);
        try
        {
            // Try unlocking an existing remote verifier first if current backend is configured
            var (resolvedProvider, _) = CloudSyncEngine.ResolveStorageProvider(_config, _appDataOverride);
            if (resolvedProvider is not null)
            {
                var unlock = await CloudSyncEngine.UnlockPassphraseAsync(pw, string.IsNullOrWhiteSpace(sk) ? null : sk, CancellationToken.None, _appDataOverride);
                if (unlock.Ok)
                {
                    AppendLog($"✓ {unlock.Message}");
                    _passphraseBox.Clear();
                    _secretKeyBox.Clear();
                    RefreshAccountAndSyncTab();
                    return;
                }
                if (!unlock.Message.Contains("未找到主密码校验文件", StringComparison.Ordinal))
                {
                    AppendLog($"✗ {unlock.Message}");
                    MessageBox.Show(this, unlock.Message, "解锁失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            if (!CloudSyncCrypto.ValidateNewPassphrase(pw, out var pwErr))
            {
                AppendLog($"✗ {pwErr}");
                MessageBox.Show(this, pwErr, "主密码强度不足", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var en = await CloudSyncEngine.EnablePassphraseV2Async(
                pw,
                requireSecretKey: _require2SkdCheck.Checked,
                secretKey: string.IsNullOrWhiteSpace(sk) ? null : sk,
                encryptRemotePaths: _encryptPathsCheck.Checked,
                argon2Params: null,
                ct: CancellationToken.None,
                appDataOverride: _appDataOverride);
            AppendLog(en.Ok ? $"✓ {en.Message}" : $"✗ {en.Message}");
            if (en.Ok)
            {
                _passphraseBox.Clear();
                _secretKeyBox.Clear();
                if (!string.IsNullOrWhiteSpace(en.SecretKey))
                    ShowSecretKeyBackupDialog(en.SecretKey);
            }
            else
            {
                MessageBox.Show(this, en.Message, "启用加密失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            RefreshAccountAndSyncTab();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandleRotateMasterPassphraseAsync()
    {
        if (_isBusy) return;
        using var dlg = new Form
        {
            Text = "轮换主密码（仅重包 DEK，0 重传云端数据文件）",
            Size = new Size(S(480), S(280)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };

        var curPwBox = new TextBox { UseSystemPasswordChar = true, PlaceholderText = "当前主密码" };
        var curSkBox = new TextBox { PlaceholderText = "当前 Secret Key（本机已缓存可留空）" };
        var newPwBox = new TextBox { UseSystemPasswordChar = true, PlaceholderText = $"新主密码（至少 {CloudSyncCrypto.MinPassphraseLength} 位）" };

        int dy = S(16);
        void Row(string lbl, Control ctl)
        {
            dlg.Controls.Add(new Label { Text = lbl, Location = new Point(S(16), dy + S(4)), AutoSize = true, ForeColor = Palette.TextSecondary });
            ctl.Bounds = new Rectangle(S(136), dy, S(312), S(26));
            dlg.Controls.Add(ctl);
            dy += S(38);
        }
        Row("当前主密码：", curPwBox);
        Row("当前 Secret Key：", curSkBox);
        Row("新主密码：", newPwBox);

        var okBtn = MakeFlatButton("✓ 轮换主密码", true, Palette.AccentAntigravity);
        okBtn.Bounds = new Rectangle(S(244), dy + S(12), S(104), S(32));
        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(curPwBox.Text)) { MessageBox.Show(dlg, "请输入当前主密码。"); return; }
            if (!CloudSyncCrypto.ValidateNewPassphrase(newPwBox.Text, out var err)) { MessageBox.Show(dlg, err); return; }
            dlg.DialogResult = DialogResult.OK;
        };
        var cancelBtn = MakeFlatButton("取消");
        cancelBtn.Bounds = new Rectangle(S(356), dy + S(12), S(92), S(32));
        cancelBtn.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
        dlg.Controls.Add(okBtn);
        dlg.Controls.Add(cancelBtn);

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        SetBusy(true);
        try
        {
            var res = await CloudSyncEngine.RotateMasterPassphraseAsync(
                curPwBox.Text,
                newPwBox.Text,
                string.IsNullOrWhiteSpace(curSkBox.Text) ? null : curSkBox.Text.Trim(),
                ct: CancellationToken.None,
                appDataOverride: _appDataOverride);
            AppendLog(res.Ok ? $"✓ {res.Message}" : $"✗ {res.Message}");
            MessageBox.Show(this, res.Message, res.Ok ? "主密码轮换完成" : "主密码轮换失败", MessageBoxButtons.OK, res.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshAccountAndSyncTab();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task HandleMigrateLegacyVaultAsync()
    {
        if (_isBusy) return;
        using var dlg = new Form
        {
            Text = "迁移旧版 PBKDF2-SHA256 保险库至 SR-0 v2",
            Size = new Size(S(500), S(320)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };

        var hint = new Label
        {
            Bounds = new Rectangle(S(16), S(12), S(456), S(42)),
            ForeColor = Palette.TextSecondary,
            Text = "迁移前会自动校验所有旧版密文解密，并在本地生成只读备份（migration-backups），确认无损后再提交 SR-0 v2（Argon2id + DEK）。"
        };
        dlg.Controls.Add(hint);

        var oldPwBox = new TextBox { UseSystemPasswordChar = true, PlaceholderText = "旧版 PBKDF2 主密码" };
        var newPwBox = new TextBox { UseSystemPasswordChar = true, PlaceholderText = $"新版主密码（至少 {CloudSyncCrypto.MinPassphraseLength} 位）" };
        var skCheck = new CheckBox { Text = "启用 2SKD 128-bit Secret Key（自动生成）", Checked = true, AutoSize = true, ForeColor = Palette.TextPrimary };
        var pathCheck = new CheckBox { Text = "启用文件名/目录密文封装", Checked = true, AutoSize = true, ForeColor = Palette.TextPrimary };

        int dy = S(62);
        void Row(string lbl, Control ctl)
        {
            dlg.Controls.Add(new Label { Text = lbl, Location = new Point(S(16), dy + S(4)), AutoSize = true, ForeColor = Palette.TextSecondary });
            ctl.Bounds = new Rectangle(S(130), dy, S(340), S(26));
            dlg.Controls.Add(ctl);
            dy += S(38);
        }
        Row("旧版主密码：", oldPwBox);
        Row("新版主密码：", newPwBox);
        skCheck.Location = new Point(S(16), dy + S(4)); dlg.Controls.Add(skCheck); dy += S(28);
        pathCheck.Location = new Point(S(16), dy + S(4)); dlg.Controls.Add(pathCheck); dy += S(34);

        var okBtn = MakeFlatButton("⬆ 开始安全迁移", true, Palette.AccentAntigravity);
        okBtn.Bounds = new Rectangle(S(244), dy, S(122), S(32));
        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(oldPwBox.Text)) { MessageBox.Show(dlg, "请输入旧版主密码。"); return; }
            if (!CloudSyncCrypto.ValidateNewPassphrase(newPwBox.Text, out var err)) { MessageBox.Show(dlg, err); return; }
            dlg.DialogResult = DialogResult.OK;
        };
        var cancelBtn = MakeFlatButton("取消");
        cancelBtn.Bounds = new Rectangle(S(374), dy, S(96), S(32));
        cancelBtn.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
        dlg.Controls.Add(okBtn);
        dlg.Controls.Add(cancelBtn);

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        SetBusy(true);
        try
        {
            var res = await CloudSyncEngine.MigrateLegacyVaultToV2Async(
                oldPwBox.Text,
                newPwBox.Text,
                requireSecretKey: skCheck.Checked,
                secretKey: null,
                encryptRemotePaths: pathCheck.Checked,
                ct: CancellationToken.None,
                appDataOverride: _appDataOverride);
            AppendLog(res.Ok ? $"✓ {res.Message}" : $"✗ {res.Message}");
            if (res.Ok && !string.IsNullOrWhiteSpace(res.SecretKey))
                ShowSecretKeyBackupDialog(res.SecretKey);
            MessageBox.Show(this, res.Message, res.Ok ? "迁移完成" : "迁移失败", MessageBoxButtons.OK, res.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshAccountAndSyncTab();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowSecretKeyBackupDialog(string secretKey)
    {
        using var dlg = new Form
        {
            Text = "请妥善备份 2SKD 128-bit Secret Key",
            Size = new Size(S(520), S(230)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };
        dlg.Controls.Add(new Label
        {
            Bounds = new Rectangle(S(16), S(14), S(472), S(54)),
            ForeColor = Palette.TextSecondary,
            Text = "此 Secret Key 与主密码共同派生端到端加密密钥（2SKD）。新设备首次解锁云端保险库时必须同时提供主密码与此 Secret Key；请立即复制并离线备份："
        });
        var box = new TextBox
        {
            Bounds = new Rectangle(S(16), S(76), S(472), S(28)),
            ReadOnly = true,
            Font = new Font(UiTypography.MonoFamilyName, 10f, FontStyle.Bold),
            Text = secretKey
        };
        dlg.Controls.Add(box);

        var copyBtn = MakeFlatButton("📋 复制 Secret Key", true, Palette.AccentAntigravity);
        copyBtn.Bounds = new Rectangle(S(244), S(124), S(142), S(32));
        copyBtn.Click += (_, _) =>
        {
            try { Clipboard.SetText(secretKey); } catch { }
            AppendLog("已复制 2SKD Secret Key 至剪贴板，请尽快妥善离线保存。");
        };
        var closeBtn = MakeFlatButton("我已保存");
        closeBtn.Bounds = new Rectangle(S(394), S(124), S(94), S(32));
        closeBtn.Click += (_, _) => dlg.DialogResult = DialogResult.OK;
        dlg.Controls.Add(copyBtn);
        dlg.Controls.Add(closeBtn);
        dlg.ShowDialog(this);
    }

    private void ShowWebDavConfigDialog()
    {
        using var dlg = new Form
        {
            Text = "配置 WebDAV 云存储（坚果云 / AList / NAS）",
            Size = new Size(S(520), S(300)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };

        var urlBox = new TextBox { Text = _config.WebDav.EndpointUrl, PlaceholderText = "例如：https://dav.jianguoyun.com/dav/" };
        var userBox = new TextBox { Text = _config.WebDav.Username, PlaceholderText = "WebDAV 账号 / 邮箱（可选）" };
        var passBox = new TextBox { Text = CloudSyncCrypto.UnprotectLocalString(_config.WebDav.ProtectedPassword), UseSystemPasswordChar = true, PlaceholderText = "应用专用密码（本地 DPAPI 加密保存）" };
        var rootBox = new TextBox { Text = string.IsNullOrWhiteSpace(_config.WebDav.RootFolder) ? GoogleDriveSyncProvider.DefaultRootFolderName : _config.WebDav.RootFolder };

        int dy = S(16);
        void Row(string lbl, Control ctl)
        {
            dlg.Controls.Add(new Label { Text = lbl, Location = new Point(S(16), dy + S(4)), AutoSize = true, ForeColor = Palette.TextSecondary });
            ctl.Bounds = new Rectangle(S(124), dy, S(364), S(26));
            dlg.Controls.Add(ctl);
            dy += S(38);
        }
        Row("服务地址：", urlBox);
        Row("用户名：", userBox);
        Row("密码：", passBox);
        Row("同步目录：", rootBox);

        var saveBtn = MakeFlatButton("✓ 保存配置", true, Palette.AccentAntigravity);
        saveBtn.Bounds = new Rectangle(S(286), dy + S(12), S(98), S(32));
        saveBtn.Click += (_, _) =>
        {
            var ep = urlBox.Text.Trim();
            if (!Uri.TryCreate(ep, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show(dlg, "请输入有效的 http(s) WebDAV 服务地址。");
                return;
            }
            _config.StorageBackend = CloudStorageBackendKind.WebDav;
            _config.WebDav.EndpointUrl = ep;
            _config.WebDav.Username = userBox.Text.Trim();
            _config.WebDav.ProtectedPassword = CloudSyncCrypto.ProtectLocalString(passBox.Text);
            _config.WebDav.RootFolder = string.IsNullOrWhiteSpace(rootBox.Text) ? GoogleDriveSyncProvider.DefaultRootFolderName : rootBox.Text.Trim();
            _config.TrySave(_appDataOverride);
            dlg.DialogResult = DialogResult.OK;
        };
        var cancelBtn = MakeFlatButton("取消");
        cancelBtn.Bounds = new Rectangle(S(392), dy + S(12), S(96), S(32));
        cancelBtn.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
        dlg.Controls.Add(saveBtn);
        dlg.Controls.Add(cancelBtn);

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            AppendLog("✓ 已保存 WebDAV 存储后端配置。");
            RefreshAccountAndSyncTab();
        }
    }

    private void ShowS3ConfigDialog()
    {
        using var dlg = new Form
        {
            Text = "配置 S3 兼容 / Cloudflare R2 对象存储",
            Size = new Size(S(540), S(410)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };

        var epBox = new TextBox { Text = _config.S3.EndpointUrl, PlaceholderText = "例如：https://<account-id>.r2.cloudflarestorage.com" };
        var bucketBox = new TextBox { Text = _config.S3.Bucket, PlaceholderText = "Bucket 名称" };
        var regionBox = new TextBox { Text = string.IsNullOrWhiteSpace(_config.S3.Region) ? "auto" : _config.S3.Region, PlaceholderText = "Cloudflare R2 填 auto，AWS 填如 us-east-1" };
        var prefixBox = new TextBox { Text = string.IsNullOrWhiteSpace(_config.S3.Prefix) ? GoogleDriveSyncProvider.DefaultRootFolderName : _config.S3.Prefix };
        var akBox = new TextBox { Text = _config.S3.AccessKeyId, PlaceholderText = "Access Key ID" };
        var skBox = new TextBox { Text = CloudSyncCrypto.UnprotectLocalString(_config.S3.ProtectedSecretAccessKey), UseSystemPasswordChar = true, PlaceholderText = "Secret Access Key（本地 DPAPI 加密保存）" };
        var pathStyleChk = new CheckBox { Text = "使用 Path-Style URL（R2 / MinIO 推荐开启）", Checked = _config.S3.ForcePathStyle, AutoSize = true, ForeColor = Palette.TextSecondary };

        int dy = S(14);
        void Row(string lbl, Control ctl)
        {
            dlg.Controls.Add(new Label { Text = lbl, Location = new Point(S(16), dy + S(4)), AutoSize = true, ForeColor = Palette.TextSecondary });
            ctl.Bounds = new Rectangle(S(136), dy, S(372), S(26));
            dlg.Controls.Add(ctl);
            dy += S(36);
        }
        Row("Endpoint：", epBox);
        Row("Bucket：", bucketBox);
        Row("Region：", regionBox);
        Row("Prefix 目录：", prefixBox);
        Row("Access Key ID：", akBox);
        Row("Secret Access Key：", skBox);
        pathStyleChk.Location = new Point(S(136), dy + S(2));
        dlg.Controls.Add(pathStyleChk);
        dy += S(34);

        var saveBtn = MakeFlatButton("✓ 保存配置", true, Palette.AccentAntigravity);
        saveBtn.Bounds = new Rectangle(S(306), dy + S(4), S(98), S(32));
        saveBtn.Click += (_, _) =>
        {
            var ep = epBox.Text.Trim();
            if (!Uri.TryCreate(ep, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show(dlg, "请输入有效的 http(s) S3 Endpoint 地址。");
                return;
            }
            if (string.IsNullOrWhiteSpace(bucketBox.Text) || string.IsNullOrWhiteSpace(akBox.Text) || string.IsNullOrWhiteSpace(skBox.Text))
            {
                MessageBox.Show(dlg, "请完整填写 Bucket、Access Key ID 与 Secret Access Key。");
                return;
            }
            _config.StorageBackend = CloudStorageBackendKind.S3Compatible;
            _config.S3.EndpointUrl = ep;
            _config.S3.Bucket = bucketBox.Text.Trim();
            _config.S3.Region = string.IsNullOrWhiteSpace(regionBox.Text) ? "auto" : regionBox.Text.Trim();
            _config.S3.Prefix = prefixBox.Text.Trim();
            _config.S3.AccessKeyId = akBox.Text.Trim();
            _config.S3.ProtectedSecretAccessKey = CloudSyncCrypto.ProtectLocalString(skBox.Text.Trim());
            _config.S3.ForcePathStyle = pathStyleChk.Checked;
            _config.TrySave(_appDataOverride);
            dlg.DialogResult = DialogResult.OK;
        };
        var cancelBtn = MakeFlatButton("取消");
        cancelBtn.Bounds = new Rectangle(S(412), dy + S(4), S(96), S(32));
        cancelBtn.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
        dlg.Controls.Add(saveBtn);
        dlg.Controls.Add(cancelBtn);

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            AppendLog("✓ 已保存 S3 / Cloudflare R2 存储后端配置。");
            RefreshAccountAndSyncTab();
        }
    }

    private void HandleDisablePassphrase()
    {
        CloudSyncCrypto.ClearPassphraseKey(_config, disableEncryption: true);
        _config.TrySave(_appDataOverride);
        AppendLog("已清除本机端到端加密密钥（安全红线：明文模式下仅同步非敏感资产，账号/OAuth/MCP 密钥将被拦截禁止上传）。");
        RefreshAccountAndSyncTab();
    }

    private void HandleSaveNotionConfig()
    {
        _config.Notion.Enabled = _notionEnabledCheck.Checked;
        _config.Notion.ProtectedToken = CloudSyncCrypto.ProtectLocalString(_notionTokenBox.Text.Trim());
        _config.Notion.ParentPageId = NotionMemorySyncProvider.NormalizeNotionId(_notionPageBox.Text.Trim());
        _config.TrySave(_appDataOverride);
        AppendLog($"✓ 已保存 Notion 记忆镜像配置（状态：{(_config.Notion.Enabled ? "已启用" : "已关闭")}）。");
    }

    private async Task HandleTestNotionAsync()
    {
        HandleSaveNotionConfig();
        var token = _notionTokenBox.Text.Trim();
        var pageId = _notionPageBox.Text.Trim();
        SetBusy(true);
        try
        {
            var provider = new NotionMemorySyncProvider();
            var (ok, msg, dbId) = await provider.TestAndEnsureDatabaseAsync(token, pageId, _config.Notion.DatabaseId);
            if (ok && !string.IsNullOrWhiteSpace(dbId))
            {
                _config.Notion.DatabaseId = dbId;
                _config.Notion.Enabled = true;
                _config.TrySave(_appDataOverride);
                RefreshAccountAndSyncTab();
            }
            AppendLog(ok ? $"✓ {msg}" : $"✗ {msg}");
            MessageBox.Show(this, msg, ok ? "Notion 连接成功" : "Notion 连接失败", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void HandleElevatedStartupToggle(bool enabled)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) exe = Application.ExecutablePath;
        var ok = SwitcherSettings.SetRunAtStartup(enabled, exe, out var msg, preferElevatedTask: true);
        AppendLog(ok ? $"✓ {msg}" : $"✗ {msg}");
        RefreshAccountAndSyncTab();
        _onSettingsOrStartupChanged?.Invoke();
    }

    private void HandleRelaunchAdmin()
    {
        if (StartupElevationService.TryRelaunchElevated("--startup-boost", out var err))
        {
            Application.Exit();
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            AppendLog($"ℹ {err}");
        }
    }

    private void ClearMemoryEditorForNew()
    {
        _editingMemoryId = null;
        _memListBox.ClearSelected();
        _memEditCategory.SelectedIndex = 1;
        _memEditTitle.Clear();
        _memEditTags.Clear();
        _memEditContent.Clear();
        _memEditPinned.Checked = false;
        _memEditEnabled.Checked = true;
        _memEditTitle.Focus();
    }

    private void LoadSelectedMemoryIntoEditor()
    {
        if (_memListBox.SelectedIndex < 0 || _memListBox.SelectedIndex >= _filteredMemories.Count) return;
        var e = _filteredMemories[_memListBox.SelectedIndex];
        _editingMemoryId = e.Id;
        _memEditCategory.SelectedIndex = Math.Clamp((int)e.Category, 0, _memEditCategory.Items.Count - 1);
        _memEditTitle.Text = e.Title;
        _memEditTags.Text = string.Join(", ", e.Tags ?? []);
        _memEditPinned.Checked = e.Pinned;
        _memEditEnabled.Checked = e.Enabled;
        _memEditContent.Text = e.Content;
    }

    private void HandleSaveMemoryEntry()
    {
        var title = _memEditTitle.Text.Trim();
        var content = _memEditContent.Text.Trim();
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(content))
        {
            MessageBox.Show(this, "请至少填写标题或记忆内容。", "个人记忆", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var cat = (PersonalMemoryCategory)Math.Clamp(_memEditCategory.SelectedIndex, 0, 4);
        var tags = (_memEditTags.Text ?? string.Empty).Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries);
        var saved = PersonalMemoryService.UpsertEntry(_memoryDoc, _editingMemoryId, cat, title, content, tags, _memEditPinned.Checked, _memEditEnabled.Checked);
        _editingMemoryId = saved.Id;
        PersonalMemoryService.Save(_memoryDoc, _appDataOverride);
        var injected = PersonalMemoryService.InjectIntoAllEnabledAgents(_memoryDoc, _config);
        RefreshMemoryList();
        AppendLog($"✓ 已保存个人记忆「{saved.Title}」，并实时注入 {injected.Count} 个 Agent 规则文件。");
    }

    private void HandleDeleteMemoryEntry()
    {
        if (string.IsNullOrWhiteSpace(_editingMemoryId)) return;
        if (PersonalMemoryService.SoftDeleteEntry(_memoryDoc, _editingMemoryId))
        {
            PersonalMemoryService.Save(_memoryDoc, _appDataOverride);
            PersonalMemoryService.InjectIntoAllEnabledAgents(_memoryDoc, _config);
            ClearMemoryEditorForNew();
            RefreshMemoryList();
            AppendLog("已删除该记忆条目并同步更新各 Agent 规则文件（已记录墓碑以防云端复活）。");
        }
    }

    private void HandleInjectMemoriesNow()
    {
        PersonalMemoryService.Save(_memoryDoc, _appDataOverride);
        var targets = PersonalMemoryService.InjectIntoAllEnabledAgents(_memoryDoc, _config);
        var msg = targets.Count == 0
            ? "未检测到已启用记忆注入的 Agent 或当前没有启用的个人记忆条目。"
            : $"已无损注入 {targets.Count} 个目标：\n• {string.Join("\n• ", targets)}";
        AppendLog(msg.Replace("\n", " "));
        MessageBox.Show(this, msg, "个人记忆注入完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ShowMemoryMarkdownPreview()
    {
        var md = PersonalMemoryService.RenderStandaloneMarkdown(_memoryDoc);
        using var dlg = new Form
        {
            Text = "关于我的记忆 · Markdown 预览",
            Size = new Size(S(680), S(500)),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };
        var box = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            BackColor = Palette.CardBackground,
            ForeColor = Palette.TextPrimary,
            Font = new Font(UiTypography.MonoFamilyName, 9.2f),
            Text = md
        };
        dlg.Controls.Add(box);
        dlg.ShowDialog(this);
    }

    private void SaveGlobalAssetToggles()
    {
        if (_suppressUiEvents) return;
        _config.SyncSkills = _globalSkillsCheck.Checked;
        _config.SyncMcp = _globalMcpCheck.Checked;
        _config.SyncNativeMemories = _globalNativeMemCheck.Checked;
        _config.SyncRulesAndHooks = _globalRulesCheck.Checked;
        _config.SyncAccounts = _globalAccountsCheck.Checked;
        _config.SyncAntigravityAccounts = _globalAgAccountsCheck.Checked;
        _config.MaxSingleFileMb = (int)_maxFileMbUpDown.Value;
        _config.TrySave(_appDataOverride);
    }

    private void ToggleSelectedAgentFlag(string which)
    {
        if (_agentListView.SelectedItems.Count == 0) return;
        if (_agentListView.SelectedItems[0].Tag is not AgentRuntimeOverview ov) return;
        var t = _config.GetOrCreateAgentToggle(ov.Descriptor.Id);
        switch (which)
        {
            case "enabled": t.Enabled = !t.Enabled; break;
            case "skills": t.SyncSkills = !t.SyncSkills; break;
            case "mcp": t.SyncMcp = !t.SyncMcp; break;
            case "memory": t.InjectPersonalMemory = !t.InjectPersonalMemory; break;
        }
        _config.TrySave(_appDataOverride);
        RefreshAgentsList();
    }

    private void RemoveSelectedCustomAgent()
    {
        if (_agentListView.SelectedItems.Count == 0) return;
        if (_agentListView.SelectedItems[0].Tag is not AgentRuntimeOverview ov || !ov.Descriptor.IsCustom)
        {
            MessageBox.Show(this, "仅支持删除用户自定义添加的 Agent，内置 Agent 可通过「切换启用」关闭。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var rawId = ov.Descriptor.Id.StartsWith("custom-", StringComparison.OrdinalIgnoreCase) ? ov.Descriptor.Id[7..] : ov.Descriptor.Id;
        _config.CustomAgents.RemoveAll(c => c.Id.Equals(rawId, StringComparison.OrdinalIgnoreCase) || $"custom-{c.Id}".Equals(ov.Descriptor.Id, StringComparison.OrdinalIgnoreCase));
        _config.TrySave(_appDataOverride);
        RefreshAgentsList();
    }

    private void ShowAddCustomAgentDialog()
    {
        using var dlg = new Form
        {
            Text = "添加自定义 Agent 同步适配",
            Size = new Size(S(500), S(370)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };
        var nameBox = new TextBox { PlaceholderText = "例如：Windsurf / Cline / 我的自研 Agent" };
        var skillsBox = new TextBox { PlaceholderText = "例如：~/.myagent/skills（可选）" };
        var mcpBox = new TextBox { PlaceholderText = "例如：~/.myagent/mcp.json（可选）" };
        var mcpFmt = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        mcpFmt.Items.AddRange(["json", "toml", "yaml", "raw"]);
        mcpFmt.SelectedIndex = 0;
        var memBox = new TextBox { PlaceholderText = "例如：~/.myagent/AGENTS.md（可选，用于注入个人记忆）" };

        int dy = S(16);
        void AddRow(string label, Control ctl)
        {
            dlg.Controls.Add(new Label { Text = label, Location = new Point(S(16), dy + S(4)), AutoSize = true, ForeColor = Palette.TextSecondary });
            ctl.Bounds = new Rectangle(S(136), dy, S(328), S(26));
            dlg.Controls.Add(ctl);
            dy += S(38);
        }
        AddRow("Agent 名称：", nameBox);
        AddRow("Skills 目录：", skillsBox);
        AddRow("MCP 配置文件：", mcpBox);
        AddRow("MCP 格式：", mcpFmt);
        AddRow("记忆注入文件：", memBox);

        var okBtn = MakeFlatButton("✓ 添加", true, Palette.AccentAntigravity);
        okBtn.Bounds = new Rectangle(S(260), dy + S(8), S(96), S(32));
        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text)) { MessageBox.Show(dlg, "请填写 Agent 名称。"); return; }
            _config.CustomAgents.Add(new CustomAgentDefinition
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                DisplayName = nameBox.Text.Trim(),
                SkillsDir = skillsBox.Text.Trim(),
                McpFilePath = mcpBox.Text.Trim(),
                McpFormat = mcpFmt.SelectedItem?.ToString() ?? "json",
                MemoryFilePath = memBox.Text.Trim()
            });
            _config.TrySave(_appDataOverride);
            dlg.DialogResult = DialogResult.OK;
        };
        var cancelBtn = MakeFlatButton("取消");
        cancelBtn.Bounds = new Rectangle(S(368), dy + S(8), S(96), S(32));
        cancelBtn.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
        dlg.Controls.Add(okBtn);
        dlg.Controls.Add(cancelBtn);

        if (dlg.ShowDialog(this) == DialogResult.OK)
            RefreshAgentsList();
    }

    private void ShowOAuthClientConfigDialog()
    {
        var existing = GoogleCloudAuthService.LoadOAuthClientConfig(_appDataOverride);
        using var dlg = new Form
        {
            Text = "配置 Google Drive OAuth 客户端（免费一次配置）",
            Size = new Size(S(560), S(370)),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Palette.Surface,
            ForeColor = Palette.TextPrimary
        };

        var guide = new Label
        {
            Bounds = new Rectangle(S(16), S(14), S(512), S(112)),
            ForeColor = Palette.TextSecondary,
            Text = "1. 打开 console.cloud.google.com 免费新建一个项目（无需绑信用卡），在「API 和服务 → 库」启用 Google Drive API。\n" +
                   "2. 在「OAuth 同意屏幕」选择外部（External），创建后点击「发布应用（Production）」避免 7 天令牌过期。\n" +
                   "   （本工具仅申请非敏感权限 drive.file，无需提交 Google 安全审计！）\n" +
                   "3. 在「凭据 → 创建 OAuth 客户端 ID」选择「桌面应用（Desktop app）」，将生成的 Client ID 和 Client Secret 粘贴在下方："
        };
        dlg.Controls.Add(guide);

        var idBox = new TextBox { Bounds = new Rectangle(S(116), S(138), S(412), S(26)), Text = existing?.ClientId ?? "" };
        var secBox = new TextBox { Bounds = new Rectangle(S(116), S(178), S(412), S(26)), Text = existing?.ClientSecret ?? "", UseSystemPasswordChar = true };
        dlg.Controls.Add(new Label { Text = "Client ID：", Location = new Point(S(16), S(142)), AutoSize = true });
        dlg.Controls.Add(new Label { Text = "Client Secret：", Location = new Point(S(16), S(182)), AutoSize = true });
        dlg.Controls.Add(idBox);
        dlg.Controls.Add(secBox);

        var openConsoleBtn = MakeFlatButton("↗ 打开 Google Cloud 控制台");
        openConsoleBtn.Bounds = new Rectangle(S(16), S(230), S(210), S(32));
        openConsoleBtn.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("https://console.cloud.google.com/apis/credentials") { UseShellExecute = true }); } catch { } };

        var saveBtn = MakeFlatButton("✓ 保存配置", true, Palette.AccentAntigravity);
        saveBtn.Bounds = new Rectangle(S(330), S(230), S(96), S(32));
        saveBtn.Click += (_, _) =>
        {
            if (!GoogleCloudAuthService.SaveOAuthClientConfig(idBox.Text, secBox.Text, _appDataOverride))
            {
                MessageBox.Show(dlg, "请填写完整的 Client ID 和 Client Secret。");
                return;
            }
            dlg.DialogResult = DialogResult.OK;
        };
        var cancelBtn = MakeFlatButton("取消");
        cancelBtn.Bounds = new Rectangle(S(434), S(230), S(94), S(32));
        cancelBtn.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;

        dlg.Controls.Add(openConsoleBtn);
        dlg.Controls.Add(saveBtn);
        dlg.Controls.Add(cancelBtn);

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            AppendLog("✓ 已保存本地 Google Drive OAuth 客户端配置。");
            RefreshAccountAndSyncTab();
        }
    }

    private void HandleRestoreSelectedSnapshot()
    {
        if (_snapshotListView.SelectedItems.Count == 0) return;
        if (_snapshotListView.SelectedItems[0].Tag is not CloudSyncSnapshotMeta meta) return;
        if (MessageBox.Show(this, $"确定回滚快照 {meta.SnapshotId}（共 {meta.Files.Count} 个文件）覆盖当前本地对应文件吗？", "确认回滚", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        var (ok, _, msg) = CloudSyncEngine.RestoreSnapshot(meta.SnapshotId, _appDataOverride);
        AppendLog(ok ? $"✓ {msg}" : $"✗ {msg}");
        MessageBox.Show(this, msg, ok ? "回滚成功" : "回滚失败", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        RefreshAllTabs();
    }

    private void OpenSnapshotsFolder()
    {
        var root = CloudSyncPaths.GetSnapshotsRoot(_appDataOverride);
        Directory.CreateDirectory(root);
        try { Process.Start(new ProcessStartInfo { FileName = root, UseShellExecute = true }); } catch { }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        foreach (var b in new[] { _backendConfigBtn, _backendTestBtn, _googleSignInBtn, _syncNowBtn, _pushOnlyBtn, _pullOnlyBtn, _passphraseApplyBtn, _rotatePassphraseBtn, _migrateLegacyBtn, _notionTestBtn })
            b.Enabled = !busy;
        _backendCombo.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    private void AppendLog(string line)
    {
        if (IsDisposed) return;
        var entry = $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}";
        _syncLogBox.AppendText(entry);
    }

    private Panel MakeCardPanel(int x, int y, int w, int h)
    {
        var p = new Panel { Bounds = new Rectangle(x, y, w, h), BackColor = Palette.Surface, Tag = "themed_surface" };
        p.Paint += (_, e) =>
        {
            e.Graphics.Clear(Palette.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, p.Width - 1, p.Height - 1), Palette.CardBackground, Palette.Border, CardR);
        };
        return p;
    }

    private Label SecLbl(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        Font = UiPaintCache.PixelFont(12.2, true, DeviceDpi),
        ForeColor = Palette.TextPrimary,
        BackColor = Color.Transparent
    };

    private Label Lbl(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = Palette.TextSecondary,
        BackColor = Color.Transparent
    };

    private static void PlaceBtnIn(Control parent, Button btn, int x, int y, int w, int h, Action onClick)
    {
        btn.Bounds = new Rectangle(x, y, w, h);
        btn.Click += (_, _) => onClick();
        parent.Controls.Add(btn);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _opCts?.Cancel(); _opCts?.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
