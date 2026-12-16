using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Game-style Character Creator ("捏脸工坊") + UI Theme Studio + Look Code (FTC1:...) Export/Import.
/// Dual-pane zero-flicker layout: fixed left live animated preview & Look Code card,
/// right 7-category procedural asset picker + 16 fine-tuning sliders + full software theme studio.
/// </summary>
internal sealed class StyleStudioForm : ModernFormBase
{
    private static readonly (string Name, Color Color)[] ThemeAccentSwatches =
    [
        ("天空蓝", Color.FromArgb(38, 154, 243)),
        ("樱花粉", Color.FromArgb(236, 72, 153)),
        ("香芋紫", Color.FromArgb(139, 92, 246)),
        ("薄荷绿", Color.FromArgb(16, 185, 129)),
        ("蜜桃橘", Color.FromArgb(249, 115, 22)),
        ("海盐青", Color.FromArgb(6, 182, 212)),
        ("莓果红", Color.FromArgb(244, 63, 94)),
        ("琥珀金", Color.FromArgb(234, 179, 8))
    ];

    private static readonly string[] SkinPaletteHex =
    [
        "#FFFFFF", "#FFF5EC", "#FFEAD8", "#F7DCC4", "#ECC7A6",
        "#DFB18B", "#C68B59", "#9F6B43", "#FDEBF3", "#E6F4FE"
    ];

    private static readonly string[] HairPaletteHex =
    [
        "#2E8B57", "#1F242D", "#E9EEF8", "#F48FB1", "#F59E0B",
        "#DC2626", "#0EA5E9", "#8B5CF6", "#A16207", "#0D9488"
    ];

    private static readonly string[] FeaturePaletteHex =
    [
        "#1F2937", "#16A34A", "#DC2626", "#2563EB", "#8B5CF6",
        "#F5B82E", "#EC4899", "#06B6D4", "#F97316", "#F8FAFC"
    ];

    private static readonly string[] BlushPaletteHex =
    [
        "#FF88AE", "#FB7185", "#FDA4AF", "#F97316", "#C084FC",
        "#38BDF8", "#F43F5E", "#FBBF24", "#A78BFA", "#FCA5A5"
    ];

    private static readonly string[] OrbBgPaletteHex =
    [
        "#FFFFFF", "#E8F7EE", "#EEF2FF", "#FFF1F5", "#FEF9C3",
        "#E0F2FE", "#1E293B", "#0F172A", "#27272A", "#F5F3FF"
    ];

    private static readonly (OrbMascotKind Kind, string Label)[] ClassicMascotChoices =
    [
        (OrbMascotKind.MochiCat, "麻薯猫"),
        (OrbMascotKind.StarBunny, "软糖兔"),
        (OrbMascotKind.HoneyBear, "焦糖熊"),
        (OrbMascotKind.MinimalRing, "极简环")
    ];

    private static readonly string[] AvatarSubTabLabels = ["预设", "脸与发", "眼与眉", "嘴与疤", "头与镜", "衣与器", "微调"];

    private readonly SwitcherSettings _settings;
    private readonly string? _appDataOverride;
    private readonly Action _onStyleChanged;
    private AvatarRecipe _recipe;

    private Panel _headerPanel = null!;
    private UiCanvasPanel _mainTabBar = null!;
    private UiCanvasPanel _liveStage = null!;
    private UiCanvasPanel _lookCodeCard = null!;
    private ScrollStagePanel _rightAvatarScroll = null!;
    private ScrollStagePanel _rightThemeScroll = null!;
    private Panel _subTabRow = null!;
    private Panel _filterRow = null!;
    private TextBox _partSearchInput = null!;
    private Panel _partSearchWrap = null!;
    private UiCanvasPanel _styleTagStrip = null!;
    private AvatarStyleTag _selectedStyleTag = AvatarStyleTag.All;
    private string _partSearchQuery = string.Empty;
    private int _hoveredStyleTagIdx = -1;
    private Rectangle[] _styleTagRects = [];

    private TextBox _nameInput = null!;
    private Panel _nameWrap = null!;
    private TextBox _codeInput = null!;
    private Panel _codeWrap = null!;
    private CheckBox _bundleThemeCheck = null!;
    private CheckBox _orbAlwaysVisibleCheck = null!;
    private Label _codeStatusLabel = null!;

    private ModernRoundedButton _orbModeBtn = null!;
    private ModernRoundedButton _pillModeBtn = null!;
    private ModernRoundedButton _randomBtn = null!;
    private ModernRoundedButton _resetAvatarBtn = null!;
    private ModernRoundedButton _copyCodeBtn = null!;
    private ModernRoundedButton _importCodeBtn = null!;
    private ModernRoundedButton _customColorBtn = null!;
    private ModernRoundedButton _resetAccentBtn = null!;
    private UiFineSlider _opacitySlider = null!;

    private readonly List<ModernRoundedButton> _subTabButtons = [];
    private readonly List<(string PresetId, UiCanvasPanel Card)> _themePresetCards = [];
    private readonly List<(UiCornerStyle Style, ModernRoundedButton Btn)> _cornerButtons = [];
    private readonly List<(Color Color, UiCanvasPanel Dot)> _themeSwatchDots = [];
    private readonly List<Label> _themeSectionLabels = [];
    private readonly List<Action> _activeTabRefreshers = [];
    private readonly List<Control> _activeTabCards = [];

    private int _mainTabIndex;
    private int _avatarSubTabIndex;
    private float _mainTabSlideX, _mainTabSlideVel;
    private bool _mainTabSlideReady;
    private bool _stageDarkBackdrop;
    private bool _stageHovered;
    private float _stageHoverT, _stageBlinkT, _stageBlinkPhase;
    private bool _stageBlinking;
    private Rectangle _stageBgToggleRect;
    private bool _committingStyle, _syncingInputs;
    private long _lastLiveCommitTicks;

    private readonly System.Windows.Forms.Timer _blinkTimer = new() { Interval = 3900 };

    public StyleStudioForm(SwitcherSettings settings, SwitcherPalette palette, Action onStyleChanged, string? appDataOverride = null)
        : base(palette)
    {
        _settings = settings;
        _onStyleChanged = onStyleChanged;
        _appDataOverride = appDataOverride;
        _recipe = ResolveInitialRecipe(settings);

        CornerStyle = settings.CornerStyle;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        if (settings.UiWindowOpacityPercent < 100)
            Opacity = Math.Clamp(settings.UiWindowOpacityPercent, 75, 100) / 100.0;

        Text = "FTC Switcher · 捏脸与外观样式工坊";
        ShowInTaskbar = true;
        DragHeaderHeight = 56;
        Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
        Size = new Size(ScalePx(892), ScalePx(652));

        _blinkTimer.Tick += (_, _) => TriggerStageBlink();
        BuildUi();
        SyncCodeBoxAndName();
        RebuildAvatarSubTab();
        RefreshAllVisuals();
        _blinkTimer.Start();
    }

    private static AvatarRecipe ResolveInitialRecipe(SwitcherSettings settings)
    {
        if (settings.CustomAvatar is not null) return settings.CustomAvatar.Clone();
        return settings.OrbMascot switch
        {
            OrbMascotKind.StarBunny => AvatarPresets.CreateSakuraBunny(),
            OrbMascotKind.HoneyBear => AvatarPresets.CreateHoneyBear(),
            _ => AvatarPresets.CreateZoroSwordsman()
        };
    }

    private int S(double dip) => ScalePx(dip);

    internal void SelectMainTab(int index)
    {
        index = Math.Clamp(index, 0, 1);
        if (_mainTabIndex == index && _rightAvatarScroll.Visible == (index == 0)) return;
        _mainTabIndex = index;
        _subTabRow.Visible = index == 0;
        SyncRightAvatarLayoutForSubTab();
        _rightAvatarScroll.Visible = index == 0;
        _rightThemeScroll.Visible = index == 1;
        RequestStudioMotion();
        _mainTabBar.Invalidate();
    }

    internal void SelectAvatarSubTab(int index)
    {
        index = Math.Clamp(index, 0, AvatarSubTabLabels.Length - 1);
        if (_avatarSubTabIndex == index && _rightAvatarScroll.Controls.Count > 0) return;
        _avatarSubTabIndex = index;
        UpdateSubTabStyles();
        SyncRightAvatarLayoutForSubTab();
        RebuildAvatarSubTab();
        _liveStage.Invalidate();
    }

    private void SyncRightAvatarLayoutForSubTab()
    {
        if (_filterRow is null || _rightAvatarScroll is null) return;
        bool showFilter = _mainTabIndex == 0 && _avatarSubTabIndex != 6;
        _filterRow.Visible = showFilter;
        int topY = showFilter ? _filterRow.Bottom + S(6) : _subTabRow.Bottom + S(8);
        int bottomLimit = ClientSize.Height - S(14);
        _rightAvatarScroll.Bounds = new Rectangle(_subTabRow.Left, topY, _subTabRow.Width, Math.Max(S(180), bottomLimit - topY));
    }

    private void BuildUi()
    {
        int pad = S(16), w = ClientSize.Width, innerW = w - pad * 2;

        _headerPanel = CreateModernHeader(
            "✦ 捏脸与外观样式工坊",
            $"游戏级精细捏脸 · {AvatarCatalog.TotalPartCount} 部件自由拼搭 · {AvatarPresets.All.Count} 款热门动漫与多审美预设 · 「样子码」一键分享",
            Palette.AccentAntigravity,
            heightDip: 56);
        Controls.Add(_headerPanel);

        // Top Main Segmented Tab Bar
        _mainTabBar = new UiCanvasPanel
        {
            Bounds = new Rectangle(pad, S(62), innerW, S(34)),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };
        _mainTabBar.Paint += (_, e) => PaintMainTabBar(e.Graphics, _mainTabBar.ClientRectangle);
        _mainTabBar.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            SelectMainTab(e.X < _mainTabBar.Width / 2 ? 0 : 1);
        };
        Controls.Add(_mainTabBar);

        int bodyY = S(104), bodyH = ClientSize.Height - bodyY - S(14);
        int leftW = S(268), gap = S(14);
        int rightX = pad + leftW + gap, rightW = w - rightX - pad;

        BuildLeftColumn(pad, bodyY, leftW, bodyH);
        BuildRightAvatarPane(rightX, bodyY, rightW, bodyH);
        BuildRightThemePane(rightX, bodyY, rightW, bodyH);

        _subTabRow.Visible = true;
        _rightAvatarScroll.Visible = true;
        _rightThemeScroll.Visible = false;
    }

    private void BuildLeftColumn(int x, int y, int w, int h)
    {
        // 1. Live Interactive Preview Stage
        int stageH = S(226);
        _liveStage = new UiCanvasPanel
        {
            Bounds = new Rectangle(x, y, w, stageH),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };
        _stageBgToggleRect = new Rectangle(w - S(58), S(8), S(48), S(22));
        _liveStage.Paint += (_, e) => PaintLiveStage(e.Graphics, _liveStage.ClientRectangle);
        _liveStage.MouseEnter += (_, _) => { _stageHovered = true; RequestStudioMotion(); };
        _liveStage.MouseLeave += (_, _) => { _stageHovered = false; RequestStudioMotion(); };
        _liveStage.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (_stageBgToggleRect.Contains(e.Location))
            {
                _stageDarkBackdrop = !_stageDarkBackdrop;
                _liveStage.Invalidate();
            }
            else
            {
                TriggerStageBlink();
            }
        };
        Controls.Add(_liveStage);

        // 2. Character Name + Random + Reset
        int rowY = y + stageH + S(8);
        int randW = S(52), resetW = S(52), nameW = w - randW - resetW - S(10);
        _nameInput = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi),
            PlaceholderText = "角色名称…",
            MaxLength = 24
        };
        _nameInput.TextChanged += (_, _) =>
        {
            if (_syncingInputs) return;
            _recipe.Name = _nameInput.Text.Trim();
            ApplyRecipeMutation(commitImmediately: false);
            _liveStage.Invalidate();
            SyncCodeBoxOnly();
        };
        _nameInput.Leave += (_, _) => CommitRecipeIfCustom();
        _nameWrap = WrapRoundedInput(_nameInput);
        _nameWrap.Bounds = new Rectangle(x, rowY, nameW, S(28));

        _randomBtn = MakeFlatButton("✦ 随机");
        _randomBtn.Bounds = new Rectangle(x + nameW + S(5), rowY, randW, S(28));
        _randomBtn.Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi);
        _randomBtn.Click += (_, _) =>
        {
            _recipe = AvatarPresets.CreateRandom();
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxAndName();
            RefreshAvatarEditorSelections();
            SetCodeStatus("已生成全新随机造型，可继续微调！", isError: false);
        };

        _resetAvatarBtn = MakeFlatButton("重置");
        _resetAvatarBtn.Bounds = new Rectangle(_randomBtn.Right + S(5), rowY, resetW, S(28));
        _resetAvatarBtn.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _resetAvatarBtn.Click += (_, _) =>
        {
            _recipe = AvatarPresets.CreateZoroSwordsman();
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxAndName();
            RefreshAvatarEditorSelections();
            SetCodeStatus("已重置为三刀流剑士模板", isError: false);
        };
        Controls.AddRange([_nameWrap, _randomBtn, _resetAvatarBtn]);

        // 3. Orb vs Pill Mode + Desktop Always Visible
        rowY += S(35);
        int halfW = (w - S(6)) / 2;
        _orbModeBtn = MakeFlatButton("◉ 悬浮球");
        _orbModeBtn.Bounds = new Rectangle(x, rowY, halfW, S(28));
        _orbModeBtn.Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi);
        _orbModeBtn.Click += (_, _) => { _settings.BadgeStyle = BadgeVisualMode.CuteOrb; CommitStyleChange(); };

        _pillModeBtn = MakeFlatButton("▭ 胶囊横条");
        _pillModeBtn.Bounds = new Rectangle(x + halfW + S(6), rowY, w - halfW - S(6), S(28));
        _pillModeBtn.Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi);
        _pillModeBtn.Click += (_, _) => { _settings.BadgeStyle = BadgeVisualMode.PillBar; CommitStyleChange(); };
        Controls.AddRange([_orbModeBtn, _pillModeBtn]);

        rowY += S(33);
        _orbAlwaysVisibleCheck = new CheckBox
        {
            Text = "悬浮球桌面全局常驻（任意界面显示）",
            Checked = _settings.OrbAlwaysVisible,
            AutoSize = true,
            ForeColor = Palette.TextSecondary,
            Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi),
            Location = new Point(x + S(2), rowY)
        };
        _orbAlwaysVisibleCheck.CheckedChanged += (_, _) =>
        {
            if (_syncingInputs) return;
            _settings.OrbAlwaysVisible = _orbAlwaysVisibleCheck.Checked;
            CommitStyleChange();
        };
        Controls.Add(_orbAlwaysVisibleCheck);

        // 4. Look Code (样子码) Export & Import Card
        rowY += S(24);
        int cardH = Math.Max(S(186), (y + h) - rowY);
        _lookCodeCard = new UiCanvasPanel
        {
            Bounds = new Rectangle(x, rowY, w, cardH),
            BackColor = Palette.Surface
        };
        _lookCodeCard.Paint += (_, e) => PaintLookCodeCard(e.Graphics, _lookCodeCard.ClientRectangle);

        int cp = S(10), cw = w - cp * 2;
        _codeInput = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Multiline = true,
            WordWrap = true,
            Font = new Font("Consolas", 8.2f, FontStyle.Regular),
            PlaceholderText = "FTC1:...（粘贴好友样子码后点导入）"
        };
        _codeWrap = WrapRoundedInput(_codeInput);
        _codeWrap.Bounds = new Rectangle(cp, S(28), cw, S(68));

        _bundleThemeCheck = new CheckBox
        {
            Text = "样子码附带当前软件主题配色",
            Checked = true,
            AutoSize = true,
            Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi),
            Location = new Point(cp, S(100))
        };
        _bundleThemeCheck.CheckedChanged += (_, _) =>
        {
            if (_syncingInputs) return;
            SyncRecipeBundledThemeFields();
            SyncCodeBoxOnly();
        };

        int btnW = (cw - S(6)) / 2;
        _copyCodeBtn = MakeFlatButton("◈ 复制样子码", primary: true);
        _copyCodeBtn.Bounds = new Rectangle(cp, S(124), btnW, S(30));
        _copyCodeBtn.Font = UiPaintCache.PixelFont(11, true, DeviceDpi);
        _copyCodeBtn.Click += (_, _) => CopyLookCodeToClipboard();

        _importCodeBtn = MakeFlatButton("↓ 导入样子码");
        _importCodeBtn.Bounds = new Rectangle(cp + btnW + S(6), S(124), cw - btnW - S(6), S(30));
        _importCodeBtn.Font = UiPaintCache.PixelFont(11, true, DeviceDpi);
        _importCodeBtn.Click += (_, _) => ImportLookCodeFromInputOrClipboard();

        _codeStatusLabel = new Label
        {
            Text = "修改任意部位后样子码会实时自动生成",
            Font = UiPaintCache.PixelFont(10, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            AutoEllipsis = true,
            Bounds = new Rectangle(cp, S(160), cw, S(18))
        };

        _lookCodeCard.Controls.AddRange([_codeWrap, _bundleThemeCheck, _copyCodeBtn, _importCodeBtn, _codeStatusLabel]);
        Controls.Add(_lookCodeCard);
    }

    private void BuildRightAvatarPane(int x, int y, int w, int h)
    {
        int tabH = S(30);
        _subTabRow = new Panel
        {
            Bounds = new Rectangle(x, y, w, tabH),
            BackColor = Palette.Surface
        };
        int count = AvatarSubTabLabels.Length, gap = S(6);
        int bw = (w - gap * (count - 1)) / count;
        for (var i = 0; i < count; i++)
        {
            int idx = i;
            var btn = MakeFlatButton(AvatarSubTabLabels[i]);
            btn.Bounds = new Rectangle(i * (bw + gap), 0, i == count - 1 ? w - i * (bw + gap) : bw, tabH);
            btn.Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi);
            btn.Click += (_, _) => SelectAvatarSubTab(idx);
            _subTabButtons.Add(btn);
            _subTabRow.Controls.Add(btn);
        }
        Controls.Add(_subTabRow);

        // Compact Search + Aesthetic Style Tag Filter Row (makes browsing 720+ parts effortless!)
        int filterH = S(56);
        _filterRow = new Panel
        {
            Bounds = new Rectangle(x, y + tabH + S(6), w, filterH),
            BackColor = Palette.Surface
        };
        _partSearchInput = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi),
            PlaceholderText = "🔍 搜部件/动漫风格：如 五条 / 鬼灭 / 火影 / 芙莉莲 / 汉服 / 猫 / 墨镜 / 翅膀…"
        };
        _partSearchInput.TextChanged += (_, _) =>
        {
            var q = (_partSearchInput.Text ?? string.Empty).Trim();
            if (string.Equals(q, _partSearchQuery, StringComparison.OrdinalIgnoreCase)) return;
            _partSearchQuery = q;
            RebuildAvatarSubTab();
        };
        _partSearchWrap = WrapRoundedInput(_partSearchInput, radius: 7, pad: new Padding(8, 4, 8, 4));
        _partSearchWrap.Bounds = new Rectangle(0, 0, w, S(26));
        _filterRow.Controls.Add(_partSearchWrap);

        _styleTagStrip = new UiCanvasPanel
        {
            Bounds = new Rectangle(0, S(31), w, S(24)),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };
        _styleTagRects = new Rectangle[AvatarCatalog.StyleTags.Length];
        _styleTagStrip.Paint += (_, e) => PaintStyleTagStrip(e.Graphics, _styleTagStrip.ClientRectangle);
        _styleTagStrip.MouseMove += (_, e) =>
        {
            int hit = -1;
            for (int i = 0; i < _styleTagRects.Length; i++)
                if (_styleTagRects[i].Contains(e.Location)) { hit = i; break; }
            if (hit != _hoveredStyleTagIdx) { _hoveredStyleTagIdx = hit; _styleTagStrip.Invalidate(); }
        };
        _styleTagStrip.MouseLeave += (_, _) => { if (_hoveredStyleTagIdx != -1) { _hoveredStyleTagIdx = -1; _styleTagStrip.Invalidate(); } };
        _styleTagStrip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _styleTagRects.Length; i++)
            {
                if (_styleTagRects[i].Contains(e.Location))
                {
                    var clickedTag = AvatarCatalog.StyleTags[i].Tag;
                    if (_selectedStyleTag != clickedTag)
                    {
                        _selectedStyleTag = clickedTag;
                        _styleTagStrip.Invalidate();
                        RebuildAvatarSubTab();
                    }
                    break;
                }
            }
        };
        _filterRow.Controls.Add(_styleTagStrip);
        Controls.Add(_filterRow);

        _rightAvatarScroll = new ScrollStagePanel
        {
            Bounds = new Rectangle(x, _filterRow.Bottom + S(6), w, h - tabH - filterH - S(12)),
            AutoScroll = true,
            BackColor = Palette.Surface
        };
        Controls.Add(_rightAvatarScroll);
    }

    private void PaintStyleTagStrip(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var tags = AvatarCatalog.StyleTags;
        int gap = S(5);
        int cellW = (rect.Width - gap * (tags.Length - 1)) / tags.Length;
        for (int i = 0; i < tags.Length; i++)
        {
            var r = new Rectangle(i * (cellW + gap), 0, i == tags.Length - 1 ? rect.Width - i * (cellW + gap) : cellW, rect.Height - 1);
            _styleTagRects[i] = r;
            bool sel = tags[i].Tag == _selectedStyleTag;
            bool hov = i == _hoveredStyleTagIdx;
            var bg = sel ? Palette.AccentAntigravity : (hov ? Palette.CardHover : Palette.CardBackground);
            var bd = sel ? Palette.AccentAntigravity : (hov ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.5f) : Palette.Border);
            UiPaintCache.DrawRounded(g, r, bg, bd, Math.Min(S(11), r.Height / 2));
            UiTypography.DrawCrispText(g, tags[i].Label, UiPaintCache.ExactPixelFont(10.4, sel || hov, DeviceDpi), r,
                sel ? Color.White : Palette.TextPrimary, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void BuildRightThemePane(int x, int y, int w, int h)
    {
        _rightThemeScroll = new ScrollStagePanel
        {
            Bounds = new Rectangle(x, y, w, h),
            AutoScroll = true,
            BackColor = Palette.Surface
        };

        int pad = S(2), innerW = w - S(22), cy = S(2);

        cy = AddThemeSectionTitle("1. 精选主题配色（点击即时换肤，全软件同步生效）", pad, cy);
        int cols = 2, gap = S(8), cardW = (innerW - gap) / cols, cardH = S(46);
        for (var i = 0; i < SwitcherPalette.Presets.Count; i++)
        {
            var preset = SwitcherPalette.Presets[i];
            int row = i / cols, col = i % cols;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(pad + col * (cardW + gap), cy + row * (cardH + S(7)), cardW, cardH),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            card.Paint += (_, e) => PaintThemePresetCard(e.Graphics, card.ClientRectangle, preset);
            card.Click += (_, _) =>
            {
                _settings.UiThemePreset = preset.Id;
                _settings.UiCustomAccentHex = null;
                SyncRecipeBundledThemeFields();
                SyncCodeBoxOnly();
                CommitStyleChange();
            };
            _themePresetCards.Add((preset.Id, card));
            _rightThemeScroll.Controls.Add(card);
        }
        int presetRows = (SwitcherPalette.Presets.Count + cols - 1) / cols;
        cy += presetRows * (cardH + S(7)) + S(12);

        cy = AddThemeSectionTitle("2. 自定义主题强调色", pad, cy);
        int sx = pad, dotSz = S(26), dotGap = S(8);
        foreach (var (_, color) in ThemeAccentSwatches)
        {
            var dot = new UiCanvasPanel
            {
                Bounds = new Rectangle(sx, cy + S(2), dotSz, dotSz),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            dot.Paint += (_, e) => PaintThemeAccentDot(e.Graphics, dot.ClientRectangle, color);
            dot.Click += (_, _) =>
            {
                _settings.UiCustomAccentHex = SwitcherPalette.ToHexColor(color);
                SyncRecipeBundledThemeFields();
                SyncCodeBoxOnly();
                CommitStyleChange();
            };
            _themeSwatchDots.Add((color, dot));
            _rightThemeScroll.Controls.Add(dot);
            sx += dotSz + dotGap;
        }
        _customColorBtn = MakeFlatButton("取色…");
        _customColorBtn.Bounds = new Rectangle(sx + S(4), cy, S(68), S(30));
        _customColorBtn.Font = UiPaintCache.PixelFont(11, true, DeviceDpi);
        _customColorBtn.Click += (_, _) =>
        {
            using var dlg = new ColorDialog
            {
                FullOpen = true,
                Color = SwitcherPalette.TryParseHexColor(_settings.UiCustomAccentHex, out var cur) ? cur : Palette.AccentAntigravity
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _settings.UiCustomAccentHex = SwitcherPalette.ToHexColor(dlg.Color);
                SyncRecipeBundledThemeFields();
                SyncCodeBoxOnly();
                CommitStyleChange();
            }
        };
        _resetAccentBtn = MakeFlatButton("默认");
        _resetAccentBtn.Bounds = new Rectangle(_customColorBtn.Right + S(6), cy, S(56), S(30));
        _resetAccentBtn.Font = UiPaintCache.PixelFont(11, false, DeviceDpi);
        _resetAccentBtn.Click += (_, _) =>
        {
            _settings.UiCustomAccentHex = null;
            SyncRecipeBundledThemeFields();
            SyncCodeBoxOnly();
            CommitStyleChange();
        };
        _rightThemeScroll.Controls.AddRange([_customColorBtn, _resetAccentBtn]);
        cy += S(44);

        cy = AddThemeSectionTitle("3. 窗口与卡片圆角风格", pad, cy);
        int cGap = S(8), cW = (innerW - cGap * 2) / 3;
        var cornerDefs = new (UiCornerStyle Style, string Label)[]
        {
            (UiCornerStyle.CuteRound, "● 超圆润"),
            (UiCornerStyle.Refined, "◈ 优雅标准"),
            (UiCornerStyle.Crisp, "□ 利落轻圆")
        };
        for (var i = 0; i < cornerDefs.Length; i++)
        {
            var (st, lbl) = cornerDefs[i];
            var btn = MakeFlatButton(lbl);
            btn.Bounds = new Rectangle(pad + i * (cW + cGap), cy, cW, S(32));
            btn.Font = UiPaintCache.PixelFont(11.4, true, DeviceDpi);
            btn.Click += (_, _) =>
            {
                _settings.CornerStyle = st;
                SyncRecipeBundledThemeFields();
                SyncCodeBoxOnly();
                CommitStyleChange();
            };
            _cornerButtons.Add((st, btn));
            _rightThemeScroll.Controls.Add(btn);
        }
        cy += S(46);

        cy = AddThemeSectionTitle("4. 主面板与悬浮球不透明度", pad, cy);
        _opacitySlider = new UiFineSlider(
            "界面不透明度", 75, 100, 98, "%",
            () => Math.Clamp(_settings.UiWindowOpacityPercent, 75, 100),
            (v, final) =>
            {
                _settings.UiWindowOpacityPercent = v;
                var targetOp = Math.Clamp(v, 75, 100) / 100.0;
                if (Math.Abs(Opacity - targetOp) > 0.004) Opacity = targetOp;
                if (final) CommitStyleChange();
            },
            () => Palette, () => CornerStyle, DeviceDpi)
        {
            Bounds = new Rectangle(pad, cy, innerW, S(34))
        };
        _rightThemeScroll.Controls.Add(_opacitySlider);
        cy += S(48);

        var tipLbl = new Label
        {
            Text = "提示：勾选左侧「样子码附带当前软件主题配色」后，好友导入你的样子码时，会自动一并还原你搭配好的主题配色与圆角风格。",
            Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            Bounds = new Rectangle(pad, cy, innerW, S(42))
        };
        _themeSectionLabels.Add(tipLbl);
        _rightThemeScroll.Controls.Add(tipLbl);

        Controls.Add(_rightThemeScroll);
    }

    private int AddThemeSectionTitle(string text, int x, int y)
    {
        var lbl = new Label
        {
            Text = text,
            Font = UiPaintCache.PixelFont(12, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(x, y)
        };
        _themeSectionLabels.Add(lbl);
        _rightThemeScroll.Controls.Add(lbl);
        return y + S(24);
    }

    // ==================== Dynamic 7-Tab Avatar Editor Builder ====================

    private void RebuildAvatarSubTab()
    {
        _rightAvatarScroll.SuspendLayout();
        try
        {
            while (_rightAvatarScroll.Controls.Count > 0)
            {
                var c = _rightAvatarScroll.Controls[0];
                _rightAvatarScroll.Controls.RemoveAt(0);
                c.Dispose();
            }
            _activeTabRefreshers.Clear();
            _activeTabCards.Clear();
            _rightAvatarScroll.AutoScrollPosition = Point.Empty;

            int innerW = _rightAvatarScroll.ClientSize.Width - S(20);
            if (innerW < S(360)) innerW = S(540);
            int y = S(2);

            switch (_avatarSubTabIndex)
            {
                case 0: y = BuildPresetsTab(innerW, y); break;
                case 1: y = BuildFaceAndHairTab(innerW, y); break;
                case 2: y = BuildEyesAndBrowsTab(innerW, y); break;
                case 3: y = BuildMouthAndMarksTab(innerW, y); break;
                case 4: y = BuildHeadgearAndEyewearTab(innerW, y); break;
                case 5: y = BuildOutfitAndPropsTab(innerW, y); break;
                case 6: y = BuildFineTuningTab(innerW, y); break;
            }

            // Bottom breathing space so scrolled end isn't tight
            _rightAvatarScroll.Controls.Add(new Panel { Bounds = new Rectangle(0, y, S(8), S(14)), BackColor = Palette.Surface });
        }
        finally
        {
            _rightAvatarScroll.ResumeLayout(true);
        }
    }

    private int BuildPresetsTab(int w, int y)
    {
        var allPresets = AvatarPresets.All;
        var filteredPresets = string.IsNullOrWhiteSpace(_partSearchQuery)
            ? allPresets
            : allPresets.Where(p => p.Name.Contains(_partSearchQuery, StringComparison.OrdinalIgnoreCase)).ToList();

        var headerTxt = filteredPresets.Count == allPresets.Count
            ? $"热门动漫与多审美捏脸模板（{allPresets.Count} 款 · 点击一键套用，再自由拼改）"
            : $"热门动漫与多审美捏脸模板（匹配 {filteredPresets.Count} / {allPresets.Count} 款）";
        y = AddAvatarSectionHeader(headerTxt, y);
        int cols = 4, gap = S(8), cw = (w - gap * (cols - 1)) / cols, ch = S(116);
        var presets = filteredPresets;
        for (var i = 0; i < presets.Count; i++)
        {
            var preset = presets[i];
            int row = i / cols, col = i % cols;
            var hovered = false;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(col * (cw + gap), y + row * (ch + gap), cw, ch),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            card.MouseEnter += (_, _) => { hovered = true; card.Invalidate(); };
            card.MouseLeave += (_, _) => { hovered = false; card.Invalidate(); };
            card.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Palette.Surface);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var sel = _settings.OrbMascot == OrbMascotKind.CustomAvatar && string.Equals(_recipe.Name, preset.Name, StringComparison.Ordinal);
                var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (hovered ? Palette.CardHover : Palette.CardBackground);
                var bd = sel ? Palette.AccentAntigravity : (hovered ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.55f) : Palette.Border);
                UiPaintCache.DrawRounded(g, new Rectangle(0, 0, card.Width - 1, card.Height - 1), bg, bd, CardR, sel ? 1.8f : 1f);

                var orbD = S(64);
                var orbRect = new RectangleF((card.Width - orbD) / 2f, S(14), orbD, orbD);
                AvatarRenderer.PaintAvatarOrb(g, orbRect, preset, 86, "86%", Palette.AccentAntigravity, Palette, true, false, sel || hovered, DeviceDpi, hoverT: hovered ? 0.8f : 0f);

                UiTypography.DrawCrispText(g, preset.Name, UiPaintCache.PixelFont(10.6, sel || hovered, DeviceDpi),
                    new Rectangle(S(4), card.Height - S(23), card.Width - S(8), S(18)),
                    sel ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            };
            card.Click += (_, _) =>
            {
                _recipe = preset.Clone();
                ApplyBundledThemeFromRecipe(_recipe);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxAndName();
                RefreshAvatarEditorSelections();
                SetCodeStatus($"已套用模板「{_recipe.Name}」，可前往各分类继续细调！", isError: false);
            };
            _activeTabCards.Add(card);
            _rightAvatarScroll.Controls.Add(card);
        }
        int rows = (presets.Count + cols - 1) / cols;
        y += rows * (ch + gap) + S(12);

        y = AddAvatarSectionHeader("经典内置萌宠悬浮球（极简风格）", y);
        int mh = S(88);
        for (var i = 0; i < ClassicMascotChoices.Length; i++)
        {
            var (kind, label) = ClassicMascotChoices[i];
            var hovered = false;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(i * (cw + gap), y, cw, mh),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            card.MouseEnter += (_, _) => { hovered = true; card.Invalidate(); };
            card.MouseLeave += (_, _) => { hovered = false; card.Invalidate(); };
            card.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Palette.Surface);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var sel = _settings.OrbMascot == kind && _settings.BadgeStyle == BadgeVisualMode.CuteOrb;
                var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (hovered ? Palette.CardHover : Palette.CardBackground);
                var bd = sel ? Palette.AccentAntigravity : (hovered ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.55f) : Palette.Border);
                UiPaintCache.DrawRounded(g, new Rectangle(0, 0, card.Width - 1, card.Height - 1), bg, bd, CardR, sel ? 1.8f : 1f);

                var orbD = S(46);
                var orbRect = new RectangleF((card.Width - orbD) / 2f, S(13), orbD, orbD);
                ModeBadgeForm.PaintOrbMascot(g, orbRect, kind, 86, "86%", Palette.AccentAntigravity, Palette, true, false, sel || hovered, DeviceDpi, hoverT: hovered ? 0.7f : 0f);
                UiTypography.DrawCrispText(g, label, UiPaintCache.PixelFont(10.6, sel || hovered, DeviceDpi),
                    new Rectangle(S(4), card.Height - S(20), card.Width - S(8), S(16)),
                    sel ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            };
            card.Click += (_, _) =>
            {
                _settings.OrbMascot = kind;
                _settings.BadgeStyle = BadgeVisualMode.CuteOrb;
                CommitStyleChange();
                RefreshAvatarEditorSelections();
                _liveStage.Invalidate();
            };
            _activeTabCards.Add(card);
            _rightAvatarScroll.Controls.Add(card);
        }
        return y + mh + S(6);
    }

    private int BuildFaceAndHairTab(int w, int y)
    {
        y = AddEnumChoiceGrid("脸型轮廓", w, y, 4, () => _recipe.FaceShape, v => _recipe.FaceShape = v);
        y = AddColorStrip("肤色", w, y, SkinPaletteHex, () => _recipe.SkinHex, hex => _recipe.SkinHex = hex);
        y = AddEnumChoiceGrid("前发 / 刘海", w, y, 3, () => _recipe.FrontHair, v => _recipe.FrontHair = v);
        y = AddEnumChoiceGrid("后发 / 廓形", w, y, 3, () => _recipe.BackHair, v => _recipe.BackHair = v);
        y = AddColorStrip("主发色", w, y, HairPaletteHex, () => _recipe.HairHex, hex => _recipe.HairHex = hex);
        y = AddColorStrip("发丝高光色", w, y, HairPaletteHex, () => _recipe.HairHighlightHex, hex => _recipe.HairHighlightHex = hex);
        return y;
    }

    private int BuildEyesAndBrowsTab(int w, int y)
    {
        y = AddEnumChoiceGrid("睁眼 / 独眼 / 眼神状态", w, y, 4, () => _recipe.EyeState, v => _recipe.EyeState = v);
        y = AddEnumChoiceGrid("眼型 / 瞳孔样式", w, y, 3, () => _recipe.EyeStyle, v => _recipe.EyeStyle = v);
        y = AddColorStrip("瞳孔主色", w, y, FeaturePaletteHex, () => _recipe.EyeHex, hex => _recipe.EyeHex = hex);
        y = AddEnumChoiceGrid("眉型", w, y, 4, () => _recipe.BrowStyle, v => _recipe.BrowStyle = v);
        y = AddColorStrip("眉毛颜色", w, y, HairPaletteHex, () => _recipe.BrowHex, hex => _recipe.BrowHex = hex, allowEmptyLabel: "随发色");
        return y;
    }

    private int BuildMouthAndMarksTab(int w, int y)
    {
        y = AddEnumChoiceGrid("嘴型 / 咬物 / 口罩", w, y, 3, () => _recipe.MouthStyle, v => _recipe.MouthStyle = v);
        y = AddEnumChoiceGrid("面部疤痕 / 印记 / 花钿", w, y, 3, () => _recipe.MarkStyle, v => _recipe.MarkStyle = v);
        y = AddColorStrip("疤痕 / 印记颜色", w, y, FeaturePaletteHex, () => _recipe.MarkHex, hex => _recipe.MarkHex = hex);
        y = AddEnumChoiceGrid("腮红 / 面妆样式", w, y, 3, () => _recipe.BlushStyle, v => _recipe.BlushStyle = v);
        y = AddColorStrip("腮红颜色", w, y, BlushPaletteHex, () => _recipe.BlushHex, hex => _recipe.BlushHex = hex);
        return y;
    }

    private int BuildHeadgearAndEyewearTab(int w, int y)
    {
        y = AddEnumChoiceGrid("头饰 / 帽子 / 兽耳 / 护额 / 趴趴宠", w, y, 3, () => _recipe.Headgear, v => _recipe.Headgear = v);
        y = AddColorStrip("头饰主色", w, y, FeaturePaletteHex, () => _recipe.HeadgearHex, hex => _recipe.HeadgearHex = hex);
        y = AddColorStrip("头饰点缀 / 绑带色", w, y, FeaturePaletteHex, () => _recipe.HeadgearTrimHex, hex => _recipe.HeadgearTrimHex = hex);
        y = AddEnumChoiceGrid("眼镜 / 眼罩 / 面饰", w, y, 3, () => _recipe.Eyewear, v => _recipe.Eyewear = v);
        y = AddColorStrip("眼饰颜色", w, y, FeaturePaletteHex, () => _recipe.EyewearHex, hex => _recipe.EyewearHex = hex);
        return y;
    }

    private int BuildOutfitAndPropsTab(int w, int y)
    {
        y = AddEnumChoiceGrid("耳饰 / 耳骨夹", w, y, 3, () => _recipe.EarAccessory, v => _recipe.EarAccessory = v);
        y = AddColorStrip("耳饰颜色", w, y, FeaturePaletteHex, () => _recipe.EarAccHex, hex => _recipe.EarAccHex = hex);
        y = AddEnumChoiceGrid("服饰领口 / 羽织 / 汉服 / 制服", w, y, 3, () => _recipe.Outfit, v => _recipe.Outfit = v);
        y = AddColorStrip("服饰主色", w, y, FeaturePaletteHex, () => _recipe.OutfitHex, hex => _recipe.OutfitHex = hex);
        y = AddColorStrip("服饰内搭 / 腰带色", w, y, FeaturePaletteHex, () => _recipe.OutfitTrimHex, hex => _recipe.OutfitTrimHex = hex);
        y = AddEnumChoiceGrid("背饰 / 武器 / 翅膀 / 光环 / 伙伴", w, y, 3, () => _recipe.BackProp, v => _recipe.BackProp = v);
        y = AddColorStrip("背饰 / 武器光效色", w, y, FeaturePaletteHex, () => _recipe.BackPropHex, hex => _recipe.BackPropHex = hex);
        y = AddEnumChoiceGrid("悬浮球进度环风格", w, y, 3, () => _recipe.RingStyle, v => _recipe.RingStyle = v);
        y = AddColorStrip("进度环颜色", w, y, FeaturePaletteHex, () => _recipe.RingHex, hex => _recipe.RingHex = hex, allowEmptyLabel: "随主题");
        y = AddColorStrip("球内背景底色", w, y, OrbBgPaletteHex, () => _recipe.OrbBgHex, hex => _recipe.OrbBgHex = hex, allowEmptyLabel: "随主题");
        return y;
    }

    private int BuildFineTuningTab(int w, int y)
    {
        y = AddAvatarSectionHeader("五官与比例精细微调（拖动实时预览 · 双击滑块恢复默认）", y);

        var defs = new (string Label, int Min, int Max, int Def, string Suffix, Func<int> Get, Action<int> Set)[]
        {
            ("头部大小缩放", 80, 115, 100, "%", () => _recipe.HeadScale, v => _recipe.HeadScale = v),
            ("眼睛大小缩放", 70, 140, 100, "%", () => _recipe.EyeScale, v => _recipe.EyeScale = v),
            ("双眼左右间距", -12, 12, 0, "", () => _recipe.EyeSpacing, v => _recipe.EyeSpacing = v),
            ("眼睛上下偏移", -12, 12, 0, "", () => _recipe.EyeOffsetY, v => _recipe.EyeOffsetY = v),
            ("眉毛上下偏移", -12, 12, 0, "", () => _recipe.BrowOffsetY, v => _recipe.BrowOffsetY = v),
            ("眉毛倾角", -25, 25, 0, "°", () => _recipe.BrowAngle, v => _recipe.BrowAngle = v),
            ("眉毛粗细", 70, 160, 100, "%", () => _recipe.BrowThickness, v => _recipe.BrowThickness = v),
            ("嘴巴大小缩放", 70, 140, 100, "%", () => _recipe.MouthScale, v => _recipe.MouthScale = v),
            ("嘴巴上下偏移", -12, 12, 0, "", () => _recipe.MouthOffsetY, v => _recipe.MouthOffsetY = v),
            ("疤痕/印记缩放", 60, 150, 100, "%", () => _recipe.MarkScale, v => _recipe.MarkScale = v),
            ("疤痕/印记左右", -15, 15, 0, "", () => _recipe.MarkOffsetX, v => _recipe.MarkOffsetX = v),
            ("疤痕/印记上下", -15, 15, 0, "", () => _recipe.MarkOffsetY, v => _recipe.MarkOffsetY = v),
            ("腮红透明度", 0, 100, 55, "%", () => _recipe.BlushAlpha, v => _recipe.BlushAlpha = v),
            ("头发上下微调", -10, 10, 0, "", () => _recipe.HairOffsetY, v => _recipe.HairOffsetY = v),
            ("头饰上下微调", -12, 12, 0, "", () => _recipe.HeadgearOffsetY, v => _recipe.HeadgearOffsetY = v),
            ("矢量描边粗细", 70, 150, 100, "%", () => _recipe.OutlineScale, v => _recipe.OutlineScale = v)
        };

        int cols = 2, gap = S(10), sw = (w - gap) / cols, sh = S(34);
        for (var i = 0; i < defs.Length; i++)
        {
            var d = defs[i];
            int row = i / cols, col = i % cols;
            var slider = new UiFineSlider(
                d.Label, d.Min, d.Max, d.Def, d.Suffix,
                d.Get,
                (val, final) =>
                {
                    d.Set(val);
                    ApplyRecipeMutation(commitImmediately: final);
                    SyncCodeBoxOnly();
                },
                () => Palette, () => CornerStyle, DeviceDpi)
            {
                Bounds = new Rectangle(col * (sw + gap), y + row * (sh + S(6)), sw, sh)
            };
            _activeTabCards.Add(slider);
            _rightAvatarScroll.Controls.Add(slider);
        }
        int rows = (defs.Length + cols - 1) / cols;
        y += rows * (sh + S(6)) + S(10);

        var blinkChk = new CheckBox
        {
            Text = "启用悬浮球自然眨眼动画",
            Checked = _recipe.EnableBlink,
            AutoSize = true,
            ForeColor = Palette.TextPrimary,
            Font = UiPaintCache.PixelFont(11.4, false, DeviceDpi),
            Location = new Point(S(2), y + S(3))
        };
        blinkChk.CheckedChanged += (_, _) =>
        {
            _recipe.EnableBlink = blinkChk.Checked;
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxOnly();
        };

        var chipChk = new CheckBox
        {
            Text = "底部显示额度百分比标签",
            Checked = _recipe.ShowQuotaChip,
            AutoSize = true,
            ForeColor = Palette.TextPrimary,
            Font = UiPaintCache.PixelFont(11.4, false, DeviceDpi),
            Location = new Point(S(212), y + S(3))
        };
        chipChk.CheckedChanged += (_, _) =>
        {
            _recipe.ShowQuotaChip = chipChk.Checked;
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxOnly();
        };

        var resetFineBtn = MakeFlatButton("↺ 归零全部微调");
        resetFineBtn.Bounds = new Rectangle(w - S(124), y, S(124), S(28));
        resetFineBtn.Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi);
        resetFineBtn.Click += (_, _) =>
        {
            _recipe.HeadScale = 100; _recipe.EyeScale = 100; _recipe.EyeSpacing = 0; _recipe.EyeOffsetY = 0;
            _recipe.BrowOffsetY = 0; _recipe.BrowAngle = 0; _recipe.BrowThickness = 100;
            _recipe.MouthScale = 100; _recipe.MouthOffsetY = 0;
            _recipe.MarkScale = 100; _recipe.MarkOffsetX = 0; _recipe.MarkOffsetY = 0;
            _recipe.BlushAlpha = 55; _recipe.HairOffsetY = 0; _recipe.HeadgearOffsetY = 0; _recipe.OutlineScale = 100;
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxOnly();
            RefreshAvatarEditorSelections();
        };
        _activeTabRefreshers.Add(() =>
        {
            blinkChk.ForeColor = Palette.TextPrimary;
            chipChk.ForeColor = Palette.TextPrimary;
            resetFineBtn.ApplyStyle(Palette, CornerStyle);
        });
        _rightAvatarScroll.Controls.AddRange([blinkChk, chipChk, resetFineBtn]);
        return y + S(38);
    }

    private int AddAvatarSectionHeader(string title, int y)
    {
        var lbl = new Label
        {
            Text = title,
            Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(0, y)
        };
        _activeTabRefreshers.Add(() => lbl.ForeColor = Palette.TextPrimary);
        _rightAvatarScroll.Controls.Add(lbl);
        return y + S(22);
    }

    private static Color StyleTagDotColor(AvatarStyleTag tag) => tag switch
    {
        AvatarStyleTag.Anime => Color.FromArgb(239, 68, 68),
        AvatarStyleTag.Guofeng => Color.FromArgb(16, 185, 129),
        AvatarStyleTag.Cute => Color.FromArgb(244, 114, 182),
        AvatarStyleTag.DarkFantasy => Color.FromArgb(139, 92, 246),
        AvatarStyleTag.CyberTrend => Color.FromArgb(6, 182, 212),
        _ => Color.FromArgb(148, 163, 184)
    };

    private int AddEnumChoiceGrid<T>(string title, int w, int y, int cols, Func<T> getter, Action<T> setter) where T : struct, Enum
    {
        var allItems = AvatarCatalog.MetaItems<T>();
        var items = allItems.Where(m =>
        {
            bool tagOk = _selectedStyleTag == AvatarStyleTag.All || m.Tag == _selectedStyleTag || Convert.ToInt32(m.Value) == 0;
            bool queryOk = string.IsNullOrWhiteSpace(_partSearchQuery)
                || m.Label.Contains(_partSearchQuery, StringComparison.OrdinalIgnoreCase)
                || m.Keywords.Contains(_partSearchQuery, StringComparison.OrdinalIgnoreCase);
            return tagOk && queryOk;
        }).ToArray();

        var sectionTitle = items.Length == allItems.Length
            ? $"{title}（{allItems.Length} 款）"
            : $"{title}（匹配 {items.Length} / {allItems.Length} 款）";
        y = AddAvatarSectionHeader(sectionTitle, y);

        if (items.Length == 0)
        {
            var emptyLbl = new Label
            {
                Text = "当前筛选下暂无匹配部件，可清空搜索或点击「全部风格」查看全部。",
                Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi),
                ForeColor = Palette.TextSecondary,
                Bounds = new Rectangle(0, y, w, S(24))
            };
            _activeTabRefreshers.Add(() => emptyLbl.ForeColor = Palette.TextSecondary);
            _rightAvatarScroll.Controls.Add(emptyLbl);
            return y + S(28);
        }

        // Single zero-flicker custom-painted grid canvas per category (1 HWND instead of 80 HWNDs!)
        int gapX = S(6), gapY = S(5), ch = S(30);
        int cw = (w - gapX * (cols - 1)) / cols;
        int rows = (items.Length + cols - 1) / cols;
        int totalH = rows * ch + Math.Max(0, rows - 1) * gapY;

        int hoveredIndex = -1;
        var grid = new UiCanvasPanel
        {
            Bounds = new Rectangle(0, y, w, totalH),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };

        int HitTest(Point pt)
        {
            int col = pt.X / (cw + gapX);
            int row = pt.Y / (ch + gapY);
            if (col < 0 || col >= cols || row < 0 || row >= rows) return -1;
            int rx = pt.X - col * (cw + gapX);
            int ry = pt.Y - row * (ch + gapY);
            if (rx > cw || ry > ch) return -1;
            int idx = row * cols + col;
            return idx < items.Length ? idx : -1;
        }

        grid.MouseMove += (_, e) =>
        {
            int hit = HitTest(e.Location);
            if (hit != hoveredIndex) { hoveredIndex = hit; grid.Invalidate(); }
        };
        grid.MouseLeave += (_, _) =>
        {
            if (hoveredIndex != -1) { hoveredIndex = -1; grid.Invalidate(); }
        };
        grid.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            int hit = HitTest(e.Location);
            if (hit >= 0 && hit < items.Length)
            {
                setter(items[hit].Value);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
            }
        };
        grid.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.Clear(Palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var currentVal = getter();
            var clip = e.ClipRectangle;

            int firstRow = Math.Max(0, clip.Top / (ch + gapY));
            int lastRow = Math.Min(rows - 1, (clip.Bottom + gapY) / (ch + gapY));

            for (int rIdx = firstRow; rIdx <= lastRow; rIdx++)
            {
                int cy = rIdx * (ch + gapY);
                for (int cIdx = 0; cIdx < cols; cIdx++)
                {
                    int idx = rIdx * cols + cIdx;
                    if (idx >= items.Length) break;
                    var meta = items[idx];
                    int cx = cIdx * (cw + gapX);
                    var cellRect = new Rectangle(cx, cy, cw - 1, ch - 1);
                    bool sel = EqualityComparer<T>.Default.Equals(currentVal, meta.Value);
                    bool hov = idx == hoveredIndex;

                    var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (hov ? Palette.CardHover : Palette.CardBackground);
                    var bd = sel ? Palette.AccentAntigravity : (hov ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.5f) : Palette.Border);
                    UiPaintCache.DrawRounded(g, cellRect, bg, bd, BtnR, sel ? 1.6f : 1f);

                    int dotSz = sel ? S(6) : S(4);
                    var dotCol = sel ? Palette.AccentAntigravity : Color.FromArgb(165, StyleTagDotColor(meta.Tag));
                    g.FillEllipse(UiPaintCache.Brush(dotCol), cx + S(7), cy + (ch - dotSz) / 2, dotSz, dotSz);

                    int tx = cx + S(16);
                    UiTypography.DrawCrispText(g, meta.Label, UiPaintCache.PixelFont(10.8, sel || hov, DeviceDpi),
                        new Rectangle(tx, cy, cw - S(20), ch),
                        sel ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                }
            }
        };

        _activeTabCards.Add(grid);
        _rightAvatarScroll.Controls.Add(grid);
        return y + totalH + S(10);
    }

    private int AddColorStrip(string label, int w, int y, string[] paletteHex, Func<string> getter, Action<string> setter, string? allowEmptyLabel = null)
    {
        var lbl = new Label
        {
            Text = label,
            Font = UiPaintCache.PixelFont(11, true, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(0, y, S(86), S(26))
        };
        _activeTabRefreshers.Add(() => lbl.ForeColor = Palette.TextSecondary);
        _rightAvatarScroll.Controls.Add(lbl);

        int sx = S(90), dotSz = S(22), dotGap = S(6);
        foreach (var hex in paletteHex)
        {
            var col = SwitcherPalette.TryParseHexColor(hex, out var parsed) ? parsed : Color.Gray;
            var hovered = false;
            var dot = new UiCanvasPanel
            {
                Bounds = new Rectangle(sx, y + S(2), dotSz, dotSz),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            dot.MouseEnter += (_, _) => { hovered = true; dot.Invalidate(); };
            dot.MouseLeave += (_, _) => { hovered = false; dot.Invalidate(); };
            dot.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Palette.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var curHex = getter();
                var sel = !string.IsNullOrWhiteSpace(curHex) && SwitcherPalette.TryParseHexColor(curHex, out var curC) && curC.ToArgb() == col.ToArgb();
                var inset = hovered ? 1 : 2;
                var inner = Rectangle.Inflate(dot.ClientRectangle, -inset, -inset);
                g.FillEllipse(UiPaintCache.Brush(col), inner);
                g.DrawEllipse(UiPaintCache.Pen(Palette.Border, 1f), inner);
                if (sel)
                {
                    g.DrawEllipse(UiPaintCache.Pen(Palette.AccentAntigravity, 1.8f), new Rectangle(1, 1, dot.Width - 3, dot.Height - 3));
                    var lum = col.R * 0.299 + col.G * 0.587 + col.B * 0.114;
                    UiIcons.Check(g, inner, lum > 170 ? Color.FromArgb(30, 41, 59) : Color.White);
                }
            };
            dot.Click += (_, _) =>
            {
                setter(hex);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
            };
            _activeTabCards.Add(dot);
            _rightAvatarScroll.Controls.Add(dot);
            sx += dotSz + dotGap;
        }

        var pickBtn = MakeFlatButton("取色…");
        pickBtn.Bounds = new Rectangle(sx + S(4), y, S(58), S(26));
        pickBtn.Font = UiPaintCache.PixelFont(10.5, true, DeviceDpi);
        pickBtn.Click += (_, _) =>
        {
            using var dlg = new ColorDialog
            {
                FullOpen = true,
                Color = SwitcherPalette.TryParseHexColor(getter(), out var c) ? c : Palette.AccentAntigravity
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                setter(SwitcherPalette.ToHexColor(dlg.Color));
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
            }
        };
        _activeTabRefreshers.Add(() => pickBtn.ApplyStyle(Palette, CornerStyle));
        _rightAvatarScroll.Controls.Add(pickBtn);

        if (!string.IsNullOrEmpty(allowEmptyLabel))
        {
            var autoBtn = MakeFlatButton(allowEmptyLabel);
            autoBtn.Bounds = new Rectangle(pickBtn.Right + S(5), y, Math.Max(S(52), w - pickBtn.Right - S(5)), S(26));
            autoBtn.Font = UiPaintCache.PixelFont(10.2, false, DeviceDpi);
            autoBtn.Click += (_, _) =>
            {
                setter(string.Empty);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
            };
            _activeTabRefreshers.Add(() =>
            {
                autoBtn.IsPrimary = string.IsNullOrWhiteSpace(getter());
                autoBtn.AccentOverride = Palette.AccentAntigravity;
                autoBtn.ApplyStyle(Palette, CornerStyle);
            });
            autoBtn.IsPrimary = string.IsNullOrWhiteSpace(getter());
            autoBtn.AccentOverride = Palette.AccentAntigravity;
            autoBtn.ApplyStyle(Palette, CornerStyle);
            _rightAvatarScroll.Controls.Add(autoBtn);
        }

        return y + S(34);
    }

    // ==================== Look Code Encode / Decode / Sync ====================

    private void SyncRecipeBundledThemeFields()
    {
        if (_bundleThemeCheck is not null && _bundleThemeCheck.Checked)
        {
            _recipe.BundledThemePreset = _settings.UiThemePreset;
            _recipe.BundledCustomAccentHex = _settings.UiCustomAccentHex;
            _recipe.BundledCornerStyle = _settings.CornerStyle;
        }
        else
        {
            _recipe.BundledThemePreset = null;
            _recipe.BundledCustomAccentHex = null;
            _recipe.BundledCornerStyle = null;
        }
    }

    private void ApplyBundledThemeFromRecipe(AvatarRecipe r)
    {
        if (!string.IsNullOrWhiteSpace(r.BundledThemePreset))
            _settings.UiThemePreset = r.BundledThemePreset;
        if (r.BundledThemePreset is not null)
            _settings.UiCustomAccentHex = r.BundledCustomAccentHex;
        if (r.BundledCornerStyle.HasValue)
            _settings.CornerStyle = r.BundledCornerStyle.Value;
    }

    private void SyncCodeBoxOnly()
    {
        if (_codeInput is null) return;
        _syncingInputs = true;
        try
        {
            var encoded = AvatarCodeCodec.Encode(_recipe);
            if (!string.Equals(_codeInput.Text, encoded, StringComparison.Ordinal))
                _codeInput.Text = encoded;
        }
        finally { _syncingInputs = false; }
    }

    private void SyncCodeBoxAndName()
    {
        _syncingInputs = true;
        try
        {
            if (_nameInput is not null) _nameInput.Text = _recipe.Name;
            if (_codeInput is not null) _codeInput.Text = AvatarCodeCodec.Encode(_recipe);
        }
        finally { _syncingInputs = false; }
    }

    private void CopyLookCodeToClipboard()
    {
        SyncRecipeBundledThemeFields();
        var code = AvatarCodeCodec.Encode(_recipe);
        SyncCodeBoxOnly();
        try
        {
            Clipboard.SetText(code);
            SetCodeStatus("✓ 已复制样子码，好友粘贴导入即可一模一样！", isError: false);
        }
        catch (Exception ex)
        {
            SetCodeStatus($"复制失败：{ex.Message}", isError: true);
        }
    }

    private void ImportLookCodeFromInputOrClipboard()
    {
        var currentCode = AvatarCodeCodec.Encode(_recipe);
        var candidate = _codeInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(candidate) || string.Equals(candidate, currentCode, StringComparison.Ordinal))
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var clip = Clipboard.GetText().Trim();
                    if (!string.IsNullOrWhiteSpace(clip)) candidate = clip;
                }
            }
            catch { }
        }

        if (!AvatarCodeCodec.TryDecode(candidate, out var decoded, out var err) || decoded is null)
        {
            SetCodeStatus(err, isError: true);
            return;
        }

        _recipe = decoded.Clone();
        ApplyBundledThemeFromRecipe(_recipe);
        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxAndName();
        RefreshAvatarEditorSelections();
        SetCodeStatus($"✓ 已成功导入「{_recipe.Name}」并立即应用到悬浮球！", isError: false);
    }

    private void SetCodeStatus(string text, bool isError)
    {
        if (_codeStatusLabel is null) return;
        _codeStatusLabel.Text = text;
        _codeStatusLabel.ForeColor = isError ? Color.FromArgb(220, 38, 38) : Palette.AccentAccount;
    }

    // ==================== Live State Commit & Theme Sync ====================

    private void ApplyRecipeMutation(bool commitImmediately)
    {
        _recipe.Clamp();
        SyncRecipeBundledThemeFields();
        _settings.CustomAvatar = _recipe.Clone();
        _settings.OrbMascot = OrbMascotKind.CustomAvatar;
        _settings.BadgeStyle = BadgeVisualMode.CuteOrb;
        _liveStage.Invalidate();

        var nowTicks = Environment.TickCount64;
        if (commitImmediately || nowTicks - _lastLiveCommitTicks >= 65)
        {
            _lastLiveCommitTicks = nowTicks;
            CommitStyleChange();
        }
    }

    private void CommitRecipeIfCustom()
    {
        if (_settings.OrbMascot == OrbMascotKind.CustomAvatar)
            ApplyRecipeMutation(commitImmediately: true);
    }

    private void CommitStyleChange()
    {
        _committingStyle = true;
        try
        {
            _settings.TrySave(_appDataOverride);
            Palette = SwitcherPalette.FromSettings(_settings);
            CornerStyle = _settings.CornerStyle;
            FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
            RefreshAllVisuals();
            _onStyleChanged();
        }
        finally { _committingStyle = false; }
    }

    public override void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        if (_committingStyle) return;
        base.ApplyStyleUpdate(palette, cornerStyle, opacityPercent);
        RefreshAllVisuals();
    }

    private void RefreshAvatarEditorSelections()
    {
        foreach (var act in _activeTabRefreshers) act();
        foreach (var card in _activeTabCards) { card.BackColor = Palette.Surface; card.Invalidate(); }
        _liveStage.Invalidate();
    }

    private void UpdateSubTabStyles()
    {
        for (var i = 0; i < _subTabButtons.Count; i++)
            StyleToggleButton(_subTabButtons[i], i == _avatarSubTabIndex);
    }

    private void RefreshAllVisuals()
    {
        BackColor = Palette.Surface;
        ForeColor = Palette.TextPrimary;
        var targetOp = Math.Clamp(_settings.UiWindowOpacityPercent, 75, 100) / 100.0;
        if (Math.Abs(Opacity - targetOp) > 0.005) Opacity = targetOp;

        _headerPanel.BackColor = Palette.Surface;
        foreach (Control c in _headerPanel.Controls)
        {
            if (c is Label l) l.ForeColor = string.Equals(l.Tag as string, "themed_sub", StringComparison.Ordinal) ? Palette.TextSecondary : Palette.TextPrimary;
            else if (c is ModernCloseButton mcb) mcb.ApplyStyle(Palette, CornerStyle);
        }

        _mainTabBar.BackColor = Palette.Surface;
        _mainTabBar.Invalidate();
        _liveStage.BackColor = Palette.Surface;
        _liveStage.Invalidate();
        _lookCodeCard.BackColor = Palette.Surface;
        _lookCodeCard.Invalidate();
        _subTabRow.BackColor = Palette.Surface;
        if (_filterRow is not null) _filterRow.BackColor = Palette.Surface;
        if (_partSearchWrap is not null) { _partSearchWrap.BackColor = Palette.Surface; _partSearchWrap.Invalidate(); }
        if (_partSearchInput is not null) { _partSearchInput.BackColor = Palette.CardBackground; _partSearchInput.ForeColor = Palette.TextPrimary; }
        if (_styleTagStrip is not null) { _styleTagStrip.BackColor = Palette.Surface; _styleTagStrip.Invalidate(); }
        _rightAvatarScroll.BackColor = Palette.Surface;
        _rightThemeScroll.BackColor = Palette.Surface;

        _nameWrap.BackColor = Palette.Surface;
        _nameInput.BackColor = Palette.CardBackground;
        _nameInput.ForeColor = Palette.TextPrimary;
        _codeWrap.BackColor = Palette.CardBackground;
        _codeInput.BackColor = Palette.CardBackground;
        _codeInput.ForeColor = Palette.TextPrimary;
        _bundleThemeCheck.BackColor = Palette.CardBackground;
        _bundleThemeCheck.ForeColor = Palette.TextSecondary;
        _codeStatusLabel.BackColor = Palette.CardBackground;

        _syncingInputs = true;
        try
        {
            _orbAlwaysVisibleCheck.ForeColor = Palette.TextSecondary;
            _orbAlwaysVisibleCheck.BackColor = Palette.Surface;
            if (_orbAlwaysVisibleCheck.Checked != _settings.OrbAlwaysVisible)
                _orbAlwaysVisibleCheck.Checked = _settings.OrbAlwaysVisible;
        }
        finally { _syncingInputs = false; }

        StyleToggleButton(_orbModeBtn, _settings.BadgeStyle == BadgeVisualMode.CuteOrb);
        StyleToggleButton(_pillModeBtn, _settings.BadgeStyle == BadgeVisualMode.PillBar);
        StyleToggleButton(_randomBtn, false);
        StyleToggleButton(_resetAvatarBtn, false);
        StyleToggleButton(_copyCodeBtn, true);
        StyleToggleButton(_importCodeBtn, false);
        StyleToggleButton(_customColorBtn, !string.IsNullOrWhiteSpace(_settings.UiCustomAccentHex));
        StyleToggleButton(_resetAccentBtn, false);
        UpdateSubTabStyles();

        foreach (var (st, btn) in _cornerButtons) StyleToggleButton(btn, _settings.CornerStyle == st);
        foreach (var l in _themeSectionLabels) l.ForeColor = l.Font.Bold ? Palette.TextPrimary : Palette.TextSecondary;
        foreach (var (_, card) in _themePresetCards) { card.BackColor = Palette.Surface; card.Invalidate(); }
        foreach (var (_, dot) in _themeSwatchDots) { dot.BackColor = Palette.Surface; dot.Invalidate(); }
        _opacitySlider?.Invalidate();
        RefreshAvatarEditorSelections();

        if (IsHandleCreated) DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
        Invalidate(true);
    }

    private void StyleToggleButton(ModernRoundedButton btn, bool active)
    {
        btn.IsPrimary = active;
        btn.AccentOverride = Palette.AccentAntigravity;
        btn.ApplyStyle(Palette, CornerStyle);
    }

    // ==================== Animations & Custom Painting ====================

    private void TriggerStageBlink()
    {
        if (IsDisposed || !Visible || (_settings.OrbMascot == OrbMascotKind.CustomAvatar && !_recipe.EnableBlink)) return;
        _stageBlinking = true;
        _stageBlinkPhase = 0f;
        _blinkTimer.Interval = Random.Shared.Next(3600, 5600);
        RequestStudioMotion();
    }

    private void RequestStudioMotion()
    {
        if (IsDisposed || !IsHandleCreated) return;
        UiMotionClock.Request(this, dt =>
        {
            if (IsDisposed || !IsHandleCreated) return false;
            var alive = false;

            var targetX = _mainTabIndex == 0 ? 0f : 1f;
            if (!_mainTabSlideReady) { _mainTabSlideX = targetX; _mainTabSlideReady = true; }
            if (UiMotion.Spring(ref _mainTabSlideX, ref _mainTabSlideVel, targetX, 460f, 30f, dt, 0.002f))
            {
                _mainTabBar.Invalidate();
                alive = true;
            }

            if (UiMotion.Damp(ref _stageHoverT, _stageHovered ? 1f : 0f, 14f, dt))
            {
                _liveStage.Invalidate();
                alive = true;
            }

            if (_stageBlinking)
            {
                _stageBlinkPhase += dt / 0.17f;
                if (_stageBlinkPhase >= 1f)
                {
                    _stageBlinking = false;
                    _stageBlinkPhase = 0f;
                    _stageBlinkT = 0f;
                }
                else
                {
                    _stageBlinkT = MathF.Sin(_stageBlinkPhase * MathF.PI);
                    alive = true;
                }
                _liveStage.Invalidate();
            }

            return alive;
        });
    }

    private void PaintMainTabBar(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var outer = new Rectangle(0, 0, rect.Width - 1, rect.Height - 1);
        var rad = Math.Min(BtnR + S(2), rect.Height / 2);
        UiPaintCache.DrawRounded(g, outer, Palette.CardBackground, Palette.Border, rad);

        int pad = S(3), segW = (rect.Width - pad * 2) / 2, segH = rect.Height - pad * 2;
        if (!_mainTabSlideReady) { _mainTabSlideX = _mainTabIndex; _mainTabSlideReady = true; }
        var pillX = (int)MathF.Round(pad + _mainTabSlideX * segW);
        var pillRect = new Rectangle(pillX, pad, segW, segH);
        UiPaintCache.DrawRounded(g, pillRect, Palette.AccentAntigravity, Color.Transparent, Math.Max(S(6), rad - S(2)));

        string[] labels = ["✦ 角色捏脸与悬浮球工坊", "◈ 软件主题与界面样式"];
        for (var i = 0; i < 2; i++)
        {
            var tr = new Rectangle(pad + i * segW, pad, segW, segH);
            var active = i == _mainTabIndex;
            UiTypography.DrawCrispText(g, labels[i], UiPaintCache.PixelFont(12, active, DeviceDpi), tr,
                active ? Color.White : Palette.TextSecondary, active ? Palette.AccentAntigravity : Palette.CardBackground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void PaintLiveStage(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var stageBg = _stageDarkBackdrop
            ? Color.FromArgb(20, 26, 40)
            : (Palette.IsDark ? Palette.CardBackground : Color.FromArgb(247, 250, 255));
        var stageDeep = _stageDarkBackdrop
            ? Color.FromArgb(30, 41, 59)
            : SwitcherPalette.BlendColor(stageBg, Palette.AccentAntigravity, 0.08);
        using (var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), CardR))
        {
            using var grad = new LinearGradientBrush(new Point(0, 0), new Point(0, rect.Height), stageBg, stageDeep);
            g.FillPath(grad, path);
            g.DrawPath(UiPaintCache.Pen(Palette.Border, 1f), path);

            // Subtle studio dot grid
            var oldClip = g.Save();
            g.SetClip(path);
            var dotCol = _stageDarkBackdrop ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(22, 100, 116, 139);
            var step = S(16);
            for (int gx = S(12); gx < rect.Width; gx += step)
                for (int gy = S(12); gy < rect.Height; gy += step)
                    g.FillEllipse(UiPaintCache.Brush(dotCol), gx, gy, 2f, 2f);
            g.Restore(oldClip);
        }

        // Top-left live tag
        var showCustom = _settings.OrbMascot == OrbMascotKind.CustomAvatar || (_mainTabIndex == 0 && _avatarSubTabIndex > 0);
        var modeTag = showCustom ? $"捏脸 · {(string.IsNullOrWhiteSpace(_recipe.Name) ? "未命名角色" : _recipe.Name)}" : "经典萌宠预览";
        var tagBg = _stageDarkBackdrop ? Color.FromArgb(44, 255, 255, 255) : Palette.GetSoftTint(Palette.AccentAntigravity);
        var tagFg = _stageDarkBackdrop ? Color.FromArgb(236, 244, 255) : Palette.AccentAntigravity;
        var tagRect = new Rectangle(S(9), S(8), rect.Width - S(76), S(22));
        UiPaintCache.DrawRounded(g, tagRect, tagBg, Color.Transparent, S(10));
        UiTypography.DrawCrispText(g, modeTag, UiPaintCache.ExactPixelFont(10.8, true, DeviceDpi),
            Rectangle.Inflate(tagRect, -S(8), 0), tagFg, _stageDarkBackdrop ? Color.Transparent : tagBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Top-right light/dark backdrop toggle pill
        var togBg = _stageDarkBackdrop ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(238, 255, 255, 255);
        UiPaintCache.DrawRounded(g, _stageBgToggleRect, togBg, Palette.Border, S(10));
        UiTypography.DrawCrispText(g, _stageDarkBackdrop ? "浅底" : "深底", UiPaintCache.ExactPixelFont(10.4, true, DeviceDpi),
            _stageBgToggleRect, _stageDarkBackdrop ? Color.White : Palette.TextPrimary, Color.Transparent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Main large live avatar orb
        var mainD = S(128) * (1f + _stageHoverT * 0.035f);
        var mainRect = new RectangleF((rect.Width - mainD) / 2f, S(50) - _stageHoverT * S(2.5), mainD, mainD);
        var stagePal = _stageDarkBackdrop ? SwitcherPalette.ObsidianAurora : Palette;

        if (showCustom)
            AvatarRenderer.PaintAvatarOrb(g, mainRect, _recipe, 86, "86%", Palette.AccentAntigravity, stagePal,
                healthy: true, busy: false, hovered: _stageHovered, dpi: DeviceDpi, blinkT: _stageBlinkT, hoverT: _stageHoverT);
        else
            ModeBadgeForm.PaintOrbMascot(g, mainRect, _settings.OrbMascot, 86, "86%", Palette.AccentAntigravity, stagePal,
                healthy: true, busy: false, hovered: _stageHovered, dpi: DeviceDpi, blinkT: _stageBlinkT, hoverT: _stageHoverT);

        // Bottom-left 1:1 desktop mini preview bubble (raised comfortably above bottom caption with zero overlap!)
        var miniD = S(32);
        var miniRect = new RectangleF(S(24), rect.Height - miniD - S(29), miniD, miniD);
        if (showCustom)
            AvatarRenderer.PaintAvatarOrb(g, miniRect, _recipe, 86, "86%", Palette.AccentAntigravity, stagePal, true, false, false, DeviceDpi, blinkT: _stageBlinkT);
        else
            ModeBadgeForm.PaintOrbMascot(g, miniRect, _settings.OrbMascot, 86, "86%", Palette.AccentAntigravity, stagePal, true, false, false, DeviceDpi, blinkT: _stageBlinkT);

        var captionColor = _stageDarkBackdrop
            ? Color.FromArgb(196, 212, 236)
            : SwitcherPalette.BlendColor(Palette.TextSecondary, Palette.TextPrimary, 0.25);

        // Generous unclipped bounds + crisp grid-fitted anti-aliased text on gradient backdrop
        UiTypography.DrawCrispText(g, "1:1 桌面实寸", UiPaintCache.ExactPixelFont(10.5, false, DeviceDpi),
            new Rectangle(S(8), rect.Height - S(19), S(82), S(16)),
            captionColor, Color.Transparent,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        UiTypography.DrawCrispText(g, "点击眨眼 · 实时同步桌面悬浮球", UiPaintCache.ExactPixelFont(10.5, false, DeviceDpi),
            new Rectangle(S(92), rect.Height - S(19), rect.Width - S(100), S(16)),
            captionColor, Color.Transparent,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintLookCodeCard(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), Palette.CardBackground, Palette.Border, CardR);
        UiTypography.DrawCrispText(g, "✦ 样子码（导出分享 / 粘贴导入）", UiPaintCache.PixelFont(11.2, true, DeviceDpi),
            new Rectangle(S(10), S(7), rect.Width - S(20), S(18)), Palette.TextPrimary, Palette.CardBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private void PaintThemePresetCard(Graphics g, Rectangle rect, ThemePresetOption preset)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var selected = string.Equals(_settings.UiThemePreset, preset.Id, StringComparison.OrdinalIgnoreCase);
        var p = preset.Id == "auto" ? SwitcherPalette.Current() : preset.Palette;
        var bg = selected ? Palette.GetSoftTint(Palette.AccentAntigravity) : Palette.CardBackground;
        var border = selected ? Palette.AccentAntigravity : Palette.Border;
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), bg, border, BtnR, selected ? 1.7f : 1f);

        int sw = S(16), sy = (rect.Height - sw) / 2;
        g.FillEllipse(UiPaintCache.Brush(p.Surface), S(10), sy, sw, sw);
        g.DrawEllipse(UiPaintCache.Pen(p.Border, 1f), S(10), sy, sw, sw);
        g.FillEllipse(UiPaintCache.Brush(p.AccentAntigravity), S(21), sy, sw, sw);
        g.DrawEllipse(UiPaintCache.Pen(Color.White, 1f), S(21), sy, sw, sw);

        var tx = S(44);
        UiTypography.DrawCrispText(g, preset.DisplayName, UiPaintCache.PixelFont(12, true, DeviceDpi),
            new Rectangle(tx, S(5), rect.Width - tx - S(6), S(18)), Palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, preset.Tagline, UiPaintCache.PixelFont(10.2, false, DeviceDpi),
            new Rectangle(tx, S(24), rect.Width - tx - S(6), S(16)), Palette.TextSecondary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintThemeAccentDot(Graphics g, Rectangle rect, Color c)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var selected = SwitcherPalette.TryParseHexColor(_settings.UiCustomAccentHex, out var cur) && cur.ToArgb() == c.ToArgb();
        var inner = Rectangle.Inflate(rect, -2, -2);
        g.FillEllipse(UiPaintCache.Brush(c), inner);
        if (selected)
        {
            g.DrawEllipse(UiPaintCache.Pen(Palette.TextPrimary, 1.8f), new Rectangle(1, 1, rect.Width - 3, rect.Height - 3));
            UiIcons.Check(g, inner, Color.White);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UiMotionClock.Cancel(this);
            _blinkTimer.Stop();
            _blinkTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    // ==================== Smooth Zero-Flicker Scroll Host & Fine Slider ====================

    private sealed class ScrollStagePanel : Panel
    {
        public ScrollStagePanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    private sealed class UiFineSlider : Control
    {
        private readonly string _label, _suffix;
        private readonly int _min, _max, _def;
        private readonly Func<int> _getter;
        private readonly Action<int, bool> _onChanged;
        private readonly Func<SwitcherPalette> _pal;
        private readonly Func<UiCornerStyle> _corner;
        private readonly double _dpi;
        private bool _dragging, _hovered;

        public UiFineSlider(
            string label, int min, int max, int defVal, string suffix,
            Func<int> getter, Action<int, bool> onChanged,
            Func<SwitcherPalette> pal, Func<UiCornerStyle> corner, double dpi)
        {
            _label = label; _min = min; _max = max; _def = defVal; _suffix = suffix;
            _getter = getter; _onChanged = onChanged; _pal = pal; _corner = corner; _dpi = dpi <= 0 ? 96 : dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        private int Sc(double dip) => (int)Math.Round(dip * _dpi / 96d);
        private Rectangle TrackRect => new(Sc(10), Height - Sc(12), Math.Max(Sc(40), Width - Sc(20)), Sc(5));

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (_getter() != _def) { _onChanged(_def, true); Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            Capture = true;
            ApplyX(e.X, final: false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) ApplyX(e.X, final: false);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;
            Capture = false;
            ApplyX(e.X, final: true);
        }

        private void ApplyX(int x, bool final)
        {
            var tr = TrackRect;
            var ratio = Math.Clamp((x - tr.Left) / (double)Math.Max(1, tr.Width), 0.0, 1.0);
            var val = Math.Clamp((int)Math.Round(_min + ratio * (_max - _min)), _min, _max);
            if (val != _getter() || final)
            {
                _onChanged(val, final);
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var pal = _pal();
            var val = Math.Clamp(_getter(), _min, _max);
            g.Clear(pal.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var bg = _dragging || _hovered ? pal.CardHover : pal.CardBackground;
            var bd = _dragging ? pal.AccentAntigravity : pal.Border;
            var rad = UiStyleMetrics.ButtonRadius(_corner());
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), bg, bd, rad, _dragging ? 1.4f : 1f);

            var txtVal = _min < 0 && val > 0 ? $"+{val}{_suffix}" : $"{val}{_suffix}";
            UiTypography.DrawCrispText(g, _label, UiPaintCache.ExactPixelFont(10.8, false, _dpi),
                new Rectangle(Sc(9), Sc(2), Width - Sc(66), Sc(16)), pal.TextPrimary, bg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, txtVal, UiPaintCache.ExactPixelFont(10.6, true, _dpi),
                new Rectangle(Width - Sc(58), Sc(2), Sc(49), Sc(16)), val == _def ? pal.TextSecondary : pal.AccentAntigravity, bg,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            var tr = TrackRect;
            var tRad = Math.Max(2, tr.Height / 2);
            UiPaintCache.DrawRounded(g, tr, pal.IsDark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(224, 232, 243), Color.Transparent, tRad);

            var ratio = (_max > _min) ? (val - _min) / (float)(_max - _min) : 0f;
            var fillW = Math.Max(tRad * 2, (int)MathF.Round(tr.Width * ratio));
            if (ratio > 0.005f)
                UiPaintCache.DrawRounded(g, new Rectangle(tr.Left, tr.Top, fillW, tr.Height), pal.AccentAntigravity, Color.Transparent, tRad);

            var kx = tr.Left + tr.Width * ratio;
            var ky = tr.Top + tr.Height / 2f;
            var kr = _dragging ? Sc(6.2) : (_hovered ? Sc(5.6) : Sc(5.0));
            if (_hovered || _dragging)
                g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(52, pal.AccentAntigravity)), kx - kr - 2.5f, ky - kr - 2.5f, (kr + 2.5f) * 2, (kr + 2.5f) * 2);
            g.FillEllipse(UiPaintCache.Brush(Color.White), kx - kr, ky - kr, kr * 2, kr * 2);
            g.DrawEllipse(UiPaintCache.Pen(pal.AccentAntigravity, 1.8f), kx - kr, ky - kr, kr * 2, kr * 2);
        }
    }
}
