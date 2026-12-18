using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Game-style Character Creator ("捏脸工坊") + UI Theme Studio + Look Code (FTC1:...) Export/Import.
/// Dual-pane zero-flicker layout: fixed left live animated preview & Look Code card,
/// right 7-category procedural asset picker + 16 fine-tuning sliders + full software theme studio.
/// </summary>
internal sealed partial class StyleStudioForm : ModernFormBase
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
        "#FFFFFF", "#FFF7F2", "#FFF2E6", "#FFEAD8", "#F7DCC4", "#ECC7A6",
        "#DFB18B", "#C68B59", "#9F6B43", "#FDEBF3", "#FFF3EC", "#E6F4FE"
    ];

    private static readonly string[] HairPaletteHex =
    [
        "#181C26", "#2D2520", "#3E1B22", "#E9EEF8", "#2E8B57", "#2DD4BF",
        "#FACC15", "#F9A8D4", "#F48FB1", "#DC2626", "#0EA5E9", "#8B5CF6"
    ];

    private static readonly string[] FeaturePaletteHex =
    [
        "#1E2235", "#184E3B", "#DC2626", "#2563EB", "#8B5CF6", "#F5B82E",
        "#EC4899", "#14B8A6", "#F97316", "#10B981", "#CBD5E1", "#F8FAFC"
    ];

    private static readonly string[] BlushPaletteHex =
    [
        "#FF88AE", "#FB7185", "#FDA4AF", "#F43F5E", "#F97316", "#C084FC",
        "#38BDF8", "#FBBF24", "#A78BFA", "#FCA5A5", "#EF4444", "#F472B6"
    ];

    private static readonly string[] OrbBgPaletteHex =
    [
        "#FFFFFF", "#E8F7EE", "#EEF2FF", "#FFF1F5", "#FEF9C3", "#E0F2FE",
        "#F0FDFA", "#FFF7ED", "#1E293B", "#0F172A", "#18181B", "#2E1065"
    ];

    private static readonly Dictionary<string, (AvatarStyleTag[] Tags, string Keywords)> PresetFilterMeta = new(StringComparer.Ordinal)
    {
        ["三刀流剑士(索隆)"] = ([AvatarStyleTag.Anime], "索隆 zoro 海贼王 one piece 剑士 三刀流 绿发 刀 头巾 刀疤"),
        ["奶油麻薯猫"] = ([AvatarStyleTag.Cute, AvatarStyleTag.Daily], "猫 麻薯 萌宠 治愈 奶油 白猫 极简"),
        ["樱花软糖兔"] = ([AvatarStyleTag.Cute], "兔子 樱花 粉发 双马尾 水手服 甜萌 软糖"),
        ["白发眼罩术师"] = ([AvatarStyleTag.Anime], "五条悟 gojo 咒术回战 白发 眼罩 术师 六眼 高专"),
        ["草帽冒险家"] = ([AvatarStyleTag.Anime], "路飞 luffy 草帽 海贼王 one piece 橡胶 冒险家 红马甲"),
        ["竹筒鬼杀少女"] = ([AvatarStyleTag.Anime, AvatarStyleTag.Cute], "祢豆子 nezuko 鬼灭之刃 竹筒 麻叶纹 和服 羽织 鬼杀"),
        ["赛博霓虹极客"] = ([AvatarStyleTag.CyberTrend], "赛博 霓虹 极客 朋克 耳机 科技 蓝发 机能"),
        ["焦糖蜂蜜熊"] = ([AvatarStyleTag.Cute, AvatarStyleTag.Daily], "小熊 蜂蜜 焦糖 围巾 萌宠 治愈"),
        ["日轮炭火剑士"] = ([AvatarStyleTag.Anime], "炭治郎 tanjiro 鬼灭之刃 市松 格纹 羽织 日轮 斑纹 花札"),
        ["金发九尾忍者"] = ([AvatarStyleTag.Anime], "鸣人 naruto 火影忍者 九尾 木叶 护额 金发 夹克"),
        ["红瞳晓袍忍者"] = ([AvatarStyleTag.Anime, AvatarStyleTag.DarkFantasy], "宇智波鼬 itachi 佐助 晓组织 火影 写轮眼 万花筒 红云"),
        ["银发精灵魔法师"] = ([AvatarStyleTag.Anime, AvatarStyleTag.DarkFantasy], "芙莉莲 frieren 葬送的芙莉莲 精灵 魔法师 银发 披肩 条纹"),
        ["读心粉发萌娃"] = ([AvatarStyleTag.Anime, AvatarStyleTag.Cute], "阿尼亚 anya 间谍过家家 粉发 萌娃 读心 伊甸 花生 尖角"),
        ["苍翠双马尾歌姬"] = ([AvatarStyleTag.Anime, AvatarStyleTag.CyberTrend], "初音未来 miku hatsune 歌姬 双马尾 葱绿 虚拟歌姬 领带"),
        ["红角樱粉少女"] = ([AvatarStyleTag.Anime], "02 zerotwo zero two 国家队 红角 粉发 军装 棒棒糖"),
        ["自由之翼兵长"] = ([AvatarStyleTag.Anime], "利威尔 levi 兵长 进击的巨人 调查兵团 自由之翼 斗篷 领巾"),
        ["红莲魔童战神"] = ([AvatarStyleTag.Anime, AvatarStyleTag.Guofeng], "哪吒 nezha 魔童 乾坤圈 莲花 国漫 混天绫 战神"),
        ["青衫御剑仙尊"] = ([AvatarStyleTag.Guofeng], "仙侠 汉服 魏无羡 蓝忘机 青衫 御剑 玉佩 古风"),
        ["樱华和风巫女"] = ([AvatarStyleTag.Guofeng, AvatarStyleTag.Cute], "巫女 和风 神社 狐面 姬发 樱花 红白"),
        ["暗夜哥特人偶"] = ([AvatarStyleTag.DarkFantasy], "哥特 洛丽塔 lolita 人偶 蕾丝 吸血鬼 暗黑"),
        ["白礼帽月光怪盗"] = ([AvatarStyleTag.Anime, AvatarStyleTag.Daily], "怪盗基德 kaito kid 柯南 白礼帽 单片眼镜 扑克牌 西装"),
        ["暗红诅咒之王"] = ([AvatarStyleTag.Anime, AvatarStyleTag.DarkFantasy], "两面宿傩 sukuna 咒术回战 诅咒 粉发 面纹 和服"),
        ["奶油垂耳软糖兔"] = ([AvatarStyleTag.Cute, AvatarStyleTag.Daily], "垂耳兔 奶油 泡泡糖 露肩毛衣 甜萌 治愈"),
        ["千禧辣妹 Y2K"] = ([AvatarStyleTag.CyberTrend], "y2k 辣妹 千禧 港风 皮衣 墨镜 机车 潮流")
    };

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
    private Label _partSearchClearBtn = null!;
    private UiCanvasPanel _styleTagStrip = null!;
    private UiCanvasPanel _themeLivePreviewPanel = null!;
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

    private ModernRoundedButton _undoBtn = null!;
    private ModernRoundedButton _redoBtn = null!;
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
    private readonly List<string> _undoHistory = [];
    private readonly List<string> _redoHistory = [];
    private const int MaxUndoHistory = 40;

    private AvatarRecipe? _hoverPreviewRecipe;
    private string? _hoverPreviewLabel;
    private int _mainTabIndex;
    private int _avatarSubTabIndex;
    private float _mainTabSlideX, _mainTabSlideVel;
    private bool _mainTabSlideReady;
    private bool _stageDarkBackdrop;
    private bool _stageShowOuterRing = true;
    private bool _stageHovered;
    private float _stageHoverT, _stageBlinkT, _stageBlinkPhase;
    private float _stageTiltX, _stageTiltY, _stageTargetTiltX, _stageTargetTiltY;
    private float _stageAnimTimeSec, _stage4DFrameAccum;
    private bool _stageBlinking;
    private Rectangle _stageBgToggleRect;
    private Rectangle _stageRingToggleRect;
    private Rectangle _stageExportPngRect;
    private bool _committingStyle, _syncingInputs, _sliderUndoCaptured;
    private long _lastLiveCommitTicks;

    internal AvatarRecipe CurrentRecipeForTest => _recipe;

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
        Size = new Size(ScalePx(948), ScalePx(688));

        _blinkTimer.Tick += (_, _) => TriggerStageBlink();
        BuildUi();
        SyncCodeBoxAndName();
        RebuildAvatarSubTab();
        if (_recipe.IsTrue3D) SelectMainTab(4);
        else if (_recipe.IsAnimePortrait) SelectMainTab(1);
        RefreshAllVisuals();
        _blinkTimer.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Prevent initial blue full-text highlight on the character name TextBox
        ActiveControl = null;
        if (_nameInput is not null)
        {
            _nameInput.SelectionStart = _nameInput.TextLength;
            _nameInput.SelectionLength = 0;
        }
        if (IsStage4DActive()) RequestStudioMotion();
        if (_mainTabIndex == 4) EnsureStudioLiveViewport();
    }

    private bool IsStage4DActive()
    {
        var active = _hoverPreviewRecipe ?? _recipe;
        return active.IsAnimePortrait && AnimePortrait3DEngine.IsNakedEye4DStyle(active.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ActiveControl is not TextBox)
        {
            if (keyData == (Keys.Control | Keys.Z))
            {
                if (TryUndo()) return true;
            }
            else if (keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z))
            {
                if (TryRedo()) return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void PushUndoSnapshot()
    {
        var snap = System.Text.Json.JsonSerializer.Serialize(_recipe);
        if (_undoHistory.Count > 0 && string.Equals(_undoHistory[^1], snap, StringComparison.Ordinal)) return;
        _undoHistory.Add(snap);
        if (_undoHistory.Count > MaxUndoHistory) _undoHistory.RemoveAt(0);
        _redoHistory.Clear();
        UpdateUndoRedoButtons();
    }

    internal bool TryUndo()
    {
        if (_undoHistory.Count == 0) return false;
        ClearHoverPreview();
        _redoHistory.Add(System.Text.Json.JsonSerializer.Serialize(_recipe));
        if (_redoHistory.Count > MaxUndoHistory) _redoHistory.RemoveAt(0);
        var prev = _undoHistory[^1];
        _undoHistory.RemoveAt(_undoHistory.Count - 1);
        _recipe = (System.Text.Json.JsonSerializer.Deserialize<AvatarRecipe>(prev) ?? new AvatarRecipe()).Clamp();
        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxAndName();
        RefreshAvatarEditorSelections();
        RefreshPortraitGallerySelections();
        RefreshPortraitAdjustControls();
        if (_mainTabIndex == 4) { RefreshTrue3DPaneSelections(); NotifyTrue3DRecipeEdited(commitImmediately: false); }
        UpdateUndoRedoButtons();
        SetCodeStatus("已撤销上一步造型操作", isError: false);
        return true;
    }

    internal bool TryRedo()
    {
        if (_redoHistory.Count == 0) return false;
        ClearHoverPreview();
        _undoHistory.Add(System.Text.Json.JsonSerializer.Serialize(_recipe));
        var next = _redoHistory[^1];
        _redoHistory.RemoveAt(_redoHistory.Count - 1);
        _recipe = (System.Text.Json.JsonSerializer.Deserialize<AvatarRecipe>(next) ?? new AvatarRecipe()).Clamp();
        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxAndName();
        RefreshAvatarEditorSelections();
        RefreshPortraitGallerySelections();
        RefreshPortraitAdjustControls();
        if (_mainTabIndex == 4) { RefreshTrue3DPaneSelections(); NotifyTrue3DRecipeEdited(commitImmediately: false); }
        UpdateUndoRedoButtons();
        SetCodeStatus("已重做造型操作", isError: false);
        return true;
    }

    private void UpdateUndoRedoButtons()
    {
        if (_undoBtn is not null) _undoBtn.Enabled = _undoHistory.Count > 0;
        if (_redoBtn is not null) _redoBtn.Enabled = _redoHistory.Count > 0;
    }

    private void SetHoverPreview(AvatarRecipe? preview, string? label = null)
    {
        _hoverPreviewRecipe = preview;
        _hoverPreviewLabel = label;
        _liveStage?.Invalidate();
        if (Visible && IsStage4DActive()) RequestStudioMotion();
    }

    private void ClearHoverPreview()
    {
        if (_hoverPreviewRecipe is null) return;
        _hoverPreviewRecipe = null;
        _hoverPreviewLabel = null;
        _liveStage?.Invalidate();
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
        index = Math.Clamp(index, 0, 4);
        bool avatarVis = index == 0;
        bool portraitVis = index == 1;
        bool communityVis = index == 2;
        bool themeVis = index == 3;
        bool true3DVis = index == 4;
        if (_mainTabIndex == index
            && _rightAvatarScroll.Visible == avatarVis
            && _rightPortraitScroll.Visible == portraitVis
            && _rightCommunityScroll.Visible == communityVis
            && _rightThemeScroll.Visible == themeVis
            && _rightTrue3DScroll.Visible == true3DVis)
            return;

        bool wasTrue3D = _mainTabIndex == 4;
        ClearHoverPreview();
        _mainTabIndex = index;
        _subTabRow.Visible = avatarVis;
        SyncRightAvatarLayoutForSubTab();
        _rightAvatarScroll.Visible = avatarVis;

        _portraitTopBar.Visible = portraitVis;
        _rightPortraitScroll.Visible = portraitVis;
        _portraitAdjustBar.Visible = portraitVis;
        if (portraitVis)
        {
            RefreshPortraitGallerySelections();
            RefreshPortraitAdjustControls();
        }

        _communityTopBar.Visible = communityVis;
        _rightCommunityScroll.Visible = communityVis;
        if (communityVis)
        {
            OnEnterCommunityTab();
        }

        if (!portraitVis && !communityVis)
        {
            // Release studio portrait gallery thumbnails immediately when leaving Portrait / Community tabs
            AnimePortraitLibrary.ClearStudioThumbnailCache();
        }

        _rightThemeScroll.Visible = themeVis;

        _true3DTopBar.Visible = true3DVis;
        _true3DSubTabRow.Visible = true3DVis;
        _rightTrue3DScroll.Visible = true3DVis;
        if (true3DVis) OnEnterTrue3DTab();
        else if (wasTrue3D) OnLeaveTrue3DTab();

        if (!Visible)
        {
            _mainTabSlideX = _mainTabIndex;
            _mainTabSlideVel = 0f;
            _mainTabSlideReady = true;
        }
        else
        {
            RequestStudioMotion();
        }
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
            "✦ 捏脸与真 3D 动漫样式工坊",
            $"原生 D3D11 真 3D 模型 (.vrm/.glb) · 360° 旋转 & BlendShape 笑容精调 · 24+ 3D 羽翼/神兵背饰",
            Palette.AccentAntigravity,
            heightDip: 56);
        Controls.Add(_headerPanel);

        // Top Main Segmented Tab Bar (5 sections: 卡通捏脸 / 2.5D 真人 / 社区精选 / 软件主题 / 真 3D 模型)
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
            var idx = Math.Clamp(e.X * 5 / Math.Max(1, _mainTabBar.Width), 0, 4);
            SelectMainTab(idx);
        };
        Controls.Add(_mainTabBar);

        int bodyY = S(104), bodyH = ClientSize.Height - bodyY - S(14);
        int leftW = S(284), gap = S(14);
        int rightX = pad + leftW + gap, rightW = w - rightX - pad;

        BuildLeftColumn(pad, bodyY, leftW, bodyH);
        BuildRightAvatarPane(rightX, bodyY, rightW, bodyH);
        BuildRightPortraitPane(rightX, bodyY, rightW, bodyH);
        BuildRightCommunityPane(rightX, bodyY, rightW, bodyH);
        BuildRightThemePane(rightX, bodyY, rightW, bodyH);
        BuildRightTrue3DPane(rightX, bodyY, rightW, bodyH);

        _subTabRow.Visible = true;
        _rightAvatarScroll.Visible = true;
        _portraitTopBar.Visible = false;
        _rightPortraitScroll.Visible = false;
        _portraitAdjustBar.Visible = false;
        _communityTopBar.Visible = false;
        _rightCommunityScroll.Visible = false;
        _rightThemeScroll.Visible = false;
        _true3DTopBar.Visible = false;
        _true3DSubTabRow.Visible = false;
        _rightTrue3DScroll.Visible = false;
    }

    private void BuildLeftColumn(int x, int y, int w, int h)
    {
        // 1. Live Interactive Preview Stage (with backdrop toggle, pure-avatar ring toggle & 512px PNG export)
        int stageH = S(242);
        _liveStage = new UiCanvasPanel
        {
            Bounds = new Rectangle(x, y, w, stageH),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };
        _stageBgToggleRect = new Rectangle(w - S(50), S(8), S(42), S(22));
        _stageRingToggleRect = new Rectangle(w - S(104), S(8), S(50), S(22));
        _stageExportPngRect = new Rectangle(w - S(82), stageH - S(46), S(73), S(22));
        _liveStage.Paint += (_, e) => PaintLiveStage(e.Graphics, _liveStage.ClientRectangle);
        _liveStage.MouseEnter += (_, _) => { _stageHovered = true; RequestStudioMotion(); };
        _liveStage.MouseMove += (_, e) =>
        {
            if (HandleTrue3DStageMouseMove(e)) return;
            var cx = _liveStage.Width / 2f;
            var cy = S(50) + S(68);
            var rx = MathF.Max(S(78), 1f);
            var ry = MathF.Max(S(78), 1f);
            _stageTargetTiltX = Math.Clamp((e.X - cx) / rx, -1f, 1f);
            _stageTargetTiltY = Math.Clamp((e.Y - cy) / ry, -1f, 1f);
            RequestStudioMotion();
        };
        _liveStage.MouseLeave += (_, _) =>
        {
            _stageHovered = false;
            _stageTargetTiltX = 0f;
            _stageTargetTiltY = 0f;
            RequestStudioMotion();
        };
        _liveStage.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (HandleTrue3DStageMouseDown(e)) return;
            if (_stageBgToggleRect.Contains(e.Location))
            {
                _stageDarkBackdrop = !_stageDarkBackdrop;
                _true3DStageHost?.Invalidate();
                _liveStage.Invalidate();
            }
            else if (_stageRingToggleRect.Contains(e.Location))
            {
                _stageShowOuterRing = !_stageShowOuterRing;
                _liveStage.Invalidate();
            }
            else if (_stageExportPngRect.Contains(e.Location))
            {
                ExportAvatarPng();
            }
            else
            {
                TriggerStageBlink();
            }
        };
        _liveStage.MouseUp += (_, e) => HandleTrue3DStageMouseUp(e);
        Controls.Add(_liveStage);

        // 2. Character Name + Undo / Redo
        int rowY = y + stageH + S(8);
        int histBtnW = S(28), nameW = w - histBtnW * 2 - S(10);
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

        _undoBtn = MakeFlatButton("↶");
        _undoBtn.Bounds = new Rectangle(x + nameW + S(5), rowY, histBtnW, S(28));
        _undoBtn.Font = UiPaintCache.PixelFont(12.2, true, DeviceDpi);
        _undoBtn.Enabled = false;
        _undoBtn.Click += (_, _) => TryUndo();

        _redoBtn = MakeFlatButton("↷");
        _redoBtn.Bounds = new Rectangle(_undoBtn.Right + S(5), rowY, histBtnW, S(28));
        _redoBtn.Font = UiPaintCache.PixelFont(12.2, true, DeviceDpi);
        _redoBtn.Enabled = false;
        _redoBtn.Click += (_, _) => TryRedo();
        Controls.AddRange([_nameWrap, _undoBtn, _redoBtn]);

        // 3. Random + Reset + Orb / Pill Mode in one crisp compact row
        rowY += S(34);
        int randW = S(66), resetW = S(48), orbW = S(84), pillW = w - randW - resetW - orbW - S(15);
        _randomBtn = MakeFlatButton("✦ 随机");
        _randomBtn.Bounds = new Rectangle(x, rowY, randW, S(27));
        _randomBtn.Font = UiPaintCache.PixelFont(10.6, true, DeviceDpi);
        _randomBtn.Click += (_, _) =>
        {
            PushUndoSnapshot();
            if (_mainTabIndex == 1)
            {
                var pool = AnimePortraitLibrary.FilterBuiltins(_selectedPortraitCategory, null);
                if (pool.Count == 0) pool = AnimePortraitLibrary.BuiltinEntries;
                var pick = pool[Random.Shared.Next(pool.Count)];
                if (pool.Count > 1 && string.Equals(_recipe.PortraitId, AnimePortraitLibrary.BuiltinPrefix + pick.Id, StringComparison.OrdinalIgnoreCase))
                    pick = pool[(pool.ToList().IndexOf(pick) + 1) % pool.Count];
                _recipe = AnimePortraitLibrary.CreateRecipeFromBuiltin(pick, _recipe);
                ApplyBundledThemeFromRecipe(_recipe);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxAndName();
                RefreshPortraitGallerySelections();
                RefreshPortraitAdjustControls();
                SetCodeStatus($"★ 已随机抽取动漫真人「{pick.Name}」（{pick.Series}）！", isError: false);
            }
            else
            {
                _recipe = CreateStyledRandomRecipe(_selectedStyleTag);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxAndName();
                RefreshAvatarEditorSelections();
                var tagLabel = AvatarCatalog.StyleTags.FirstOrDefault(t => t.Tag == _selectedStyleTag).Label ?? "全部风格";
                SetCodeStatus(_selectedStyleTag == AvatarStyleTag.All ? "已生成全新随机卡通造型，可继续微调！" : $"已按「{tagLabel}」风格生成随机卡通造型！", isError: false);
            }
        };

        _resetAvatarBtn = MakeFlatButton("重置");
        _resetAvatarBtn.Bounds = new Rectangle(_randomBtn.Right + S(5), rowY, resetW, S(27));
        _resetAvatarBtn.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        _resetAvatarBtn.Click += (_, _) =>
        {
            if (_mainTabIndex == 1 && _recipe.IsAnimePortrait)
            {
                ResetPortraitFraming();
                return;
            }
            PushUndoSnapshot();
            _recipe = AvatarPresets.CreateZoroSwordsman();
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxAndName();
            RefreshAvatarEditorSelections();
            SetCodeStatus("已重置为三刀流剑士卡通模板", isError: false);
        };

        _orbModeBtn = MakeFlatButton("◉ 悬浮球");
        _orbModeBtn.Bounds = new Rectangle(_resetAvatarBtn.Right + S(5), rowY, orbW, S(27));
        _orbModeBtn.Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi);
        _orbModeBtn.Click += (_, _) => { _settings.BadgeStyle = BadgeVisualMode.CuteOrb; CommitStyleChange(); };

        _pillModeBtn = MakeFlatButton("▭ 横条");
        _pillModeBtn.Bounds = new Rectangle(_orbModeBtn.Right + S(5), rowY, pillW, S(27));
        _pillModeBtn.Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi);
        _pillModeBtn.Click += (_, _) => { _settings.BadgeStyle = BadgeVisualMode.PillBar; CommitStyleChange(); };
        Controls.AddRange([_randomBtn, _resetAvatarBtn, _orbModeBtn, _pillModeBtn]);

        rowY += S(32);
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
        int cardH = Math.Max(S(196), (y + h) - rowY);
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
        _codeWrap.Bounds = new Rectangle(cp, S(28), cw, S(74));

        _bundleThemeCheck = new CheckBox
        {
            Text = "样子码附带当前软件主题配色",
            Checked = true,
            AutoSize = true,
            Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi),
            Location = new Point(cp, S(106))
        };
        _bundleThemeCheck.CheckedChanged += (_, _) =>
        {
            if (_syncingInputs) return;
            SyncRecipeBundledThemeFields();
            SyncCodeBoxOnly();
        };

        int btnW = (cw - S(6)) / 2;
        _copyCodeBtn = MakeFlatButton("◈ 复制样子码", primary: true);
        _copyCodeBtn.Bounds = new Rectangle(cp, S(130), btnW, S(30));
        _copyCodeBtn.Font = UiPaintCache.PixelFont(11, true, DeviceDpi);
        _copyCodeBtn.Click += (_, _) => CopyLookCodeToClipboard();

        _importCodeBtn = MakeFlatButton("↓ 导入样子码");
        _importCodeBtn.Bounds = new Rectangle(cp + btnW + S(6), S(130), cw - btnW - S(6), S(30));
        _importCodeBtn.Font = UiPaintCache.PixelFont(11, true, DeviceDpi);
        _importCodeBtn.Click += (_, _) => ImportLookCodeFromInputOrClipboard();

        _codeStatusLabel = new Label
        {
            Text = "悬停任意预设或部件可实时预览 · Ctrl+Z 撤销",
            Font = UiPaintCache.PixelFont(10, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            AutoEllipsis = true,
            Bounds = new Rectangle(cp, S(168), cw, S(18))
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
            PlaceholderText = "搜角色/部件/动漫：如 路飞 / 五条悟 / 炭治郎 / 芙莉莲 / 阿尼亚 / 初音 / 02 / 哪吒…"
        };
        _partSearchInput.TextChanged += (_, _) =>
        {
            var q = (_partSearchInput.Text ?? string.Empty).Trim();
            if (_partSearchClearBtn is not null) _partSearchClearBtn.Visible = !string.IsNullOrEmpty(_partSearchInput.Text);
            if (string.Equals(q, _partSearchQuery, StringComparison.OrdinalIgnoreCase)) return;
            _partSearchQuery = q;
            RebuildAvatarSubTab();
        };
        _partSearchWrap = WrapRoundedInput(_partSearchInput, radius: 7, pad: new Padding(8, 4, 24, 4));
        _partSearchWrap.Bounds = new Rectangle(0, 0, w, S(26));
        _partSearchClearBtn = new Label
        {
            Text = "×",
            Visible = false,
            Cursor = Cursors.Hand,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = UiPaintCache.PixelFont(12.2, true, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            BackColor = Palette.CardBackground,
            Bounds = new Rectangle(w - S(24), S(3), S(20), S(20))
        };
        _partSearchClearBtn.Click += (_, _) =>
        {
            _partSearchInput.Text = string.Empty;
            _partSearchInput.Focus();
        };
        _partSearchWrap.Controls.Add(_partSearchClearBtn);
        _partSearchClearBtn.BringToFront();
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
            UiTypography.DrawCrispText(g, tags[i].Label, UiPaintCache.PixelFont(11.5, sel || hov, DeviceDpi), r,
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

        int pad = S(2), innerW = w - S(22), cy = S(0);

        cy = AddThemeSectionTitle("1. 精选主题配色（点击即时换肤，全软件同步生效）", pad, cy);
        int cols = 2, gap = S(8), cardW = (innerW - gap) / cols, cardH = S(39);
        for (var i = 0; i < SwitcherPalette.Presets.Count; i++)
        {
            var preset = SwitcherPalette.Presets[i];
            int row = i / cols, col = i % cols;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(pad + col * (cardW + gap), cy + row * (cardH + S(5)), cardW, cardH),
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
        cy += presetRows * (cardH + S(5)) + S(6);

        cy = AddThemeSectionTitle("2. 自定义主题强调色", pad, cy);
        int sx = pad, dotSz = S(24), dotGap = S(8);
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
        _customColorBtn.Bounds = new Rectangle(sx + S(4), cy, S(66), S(28));
        _customColorBtn.Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi);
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
        _resetAccentBtn.Bounds = new Rectangle(_customColorBtn.Right + S(6), cy, S(54), S(28));
        _resetAccentBtn.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _resetAccentBtn.Click += (_, _) =>
        {
            _settings.UiCustomAccentHex = null;
            SyncRecipeBundledThemeFields();
            SyncCodeBoxOnly();
            CommitStyleChange();
        };
        _rightThemeScroll.Controls.AddRange([_customColorBtn, _resetAccentBtn]);
        cy += S(35);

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
            btn.Bounds = new Rectangle(pad + i * (cW + cGap), cy, cW, S(29));
            btn.Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi);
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
        cy += S(36);

        cy = AddThemeSectionTitle("4. 主面板与悬浮球不透明度", pad, cy);
        _opacitySlider = new UiFineSlider(
            "界面不透明度", 75, 100, 98, "%",
            () => Math.Clamp(_settings.UiWindowOpacityPercent, 75, 100),
            (v, final) =>
            {
                _settings.UiWindowOpacityPercent = v;
                var targetOp = Math.Clamp(v, 75, 100) / 100.0;
                if (Math.Abs(Opacity - targetOp) > 0.004) Opacity = targetOp;
                _themeLivePreviewPanel?.Invalidate();
                if (final) CommitStyleChange();
            },
            () => Palette, () => CornerStyle, DeviceDpi)
        {
            Bounds = new Rectangle(pad, cy, innerW, S(32))
        };
        _rightThemeScroll.Controls.Add(_opacitySlider);
        cy += S(38);

        cy = AddThemeSectionTitle("5. 实时界面风格预览（主题 / 强调色 / 圆角 / 不透明度所见即所得）", pad, cy);
        _themeLivePreviewPanel = new UiCanvasPanel
        {
            Bounds = new Rectangle(pad, cy, innerW, S(136)),
            BackColor = Palette.Surface
        };
        _themeLivePreviewPanel.Paint += (_, e) => PaintThemeLivePreview(e.Graphics, _themeLivePreviewPanel.ClientRectangle);
        _rightThemeScroll.Controls.Add(_themeLivePreviewPanel);
        cy += S(142);

        var tipLbl = new Label
        {
            Text = "提示：勾选左侧「样子码附带当前软件主题配色」后，好友导入你的样子码时，会自动一并还原你搭配好的主题配色与圆角风格。",
            Font = UiPaintCache.PixelFont(10.2, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            Bounds = new Rectangle(pad, cy, innerW, S(30))
        };
        _themeSectionLabels.Add(tipLbl);
        _rightThemeScroll.Controls.Add(tipLbl);

        Controls.Add(_rightThemeScroll);
    }

    private void PaintThemeLivePreview(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var backdrop = Palette.IsDark ? Color.FromArgb(14, 18, 28) : Color.FromArgb(236, 242, 250);
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), backdrop, Palette.Border, CardR);

        // Left: miniature FTC Switcher flyout panel mockup reflecting live Palette & CornerStyle
        int cardX = S(12), cardY = S(10), cardW = S(298), cardH = rect.Height - S(20);
        var cardRect = new Rectangle(cardX, cardY, cardW, cardH);
        UiPaintCache.DrawRounded(g, cardRect, Palette.Surface, Palette.Border, CardR, 1.2f);

        // Mini header & opacity badge
        UiTypography.DrawCrispText(g, "FTC Switcher", UiPaintCache.PixelFont(11.5, true, DeviceDpi),
            new Rectangle(cardX + S(10), cardY + S(5), S(112), S(16)), Palette.TextPrimary, Palette.Surface,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var badgePill = new Rectangle(cardX + cardW - S(82), cardY + S(5), S(72), S(17));
        var badgePillBg = Palette.GetSoftTint(Palette.AccentAntigravity);
        UiPaintCache.DrawRounded(g, badgePill, badgePillBg, Color.Transparent, Math.Min(BtnR, S(8)));
        UiTypography.DrawCrispText(g, $"透明度 {_settings.UiWindowOpacityPercent}%", UiPaintCache.ExactPixelFont(11.0, true, DeviceDpi),
            badgePill, Palette.AccentAntigravity, badgePillBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Mini active account card
        var accRect = new Rectangle(cardX + S(10), cardY + S(25), cardW - S(20), S(48));
        var accBg = Palette.GetSoftTint(Palette.AccentAntigravity);
        UiPaintCache.DrawRounded(g, accRect, accBg, Palette.AccentAntigravity, BtnR, 1.3f);
        g.FillEllipse(UiPaintCache.Brush(Palette.AccentAccount), accRect.X + S(8), accRect.Y + S(10), S(7), S(7));
        UiTypography.DrawCrispText(g, "Antigravity · PRO", UiPaintCache.PixelFont(11.5, true, DeviceDpi),
            new Rectangle(accRect.X + S(19), accRect.Y + S(5), S(150), S(16)), Palette.TextPrimary, accBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var curTag = new Rectangle(accRect.Right - S(62), accRect.Y + S(5), S(54), S(17));
        UiPaintCache.DrawRounded(g, curTag, Palette.AccentAntigravity, Color.Transparent, Math.Min(BtnR, S(8)));
        UiTypography.DrawCrispText(g, "当前使用", UiPaintCache.ExactPixelFont(11.0, true, DeviceDpi),
            curTag, Color.White, Palette.AccentAntigravity,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Mini quota bar
        var barBg = new Rectangle(accRect.X + S(10), accRect.Bottom - S(13), accRect.Width - S(20), S(6));
        UiPaintCache.DrawRounded(g, barBg, Palette.IsDark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(215, 224, 238), Color.Transparent, S(3));
        UiPaintCache.DrawRounded(g, new Rectangle(barBg.X, barBg.Y, (int)(barBg.Width * 0.86), barBg.Height), Palette.AccentAntigravity, Color.Transparent, S(3));

        // Mini footer buttons
        var b1 = new Rectangle(cardX + S(10), cardRect.Bottom - S(29), (cardW - S(26)) / 2, S(22));
        var b2 = new Rectangle(b1.Right + S(6), b1.Y, cardW - S(20) - b1.Width - S(6), S(22));
        UiPaintCache.DrawRounded(g, b1, Palette.AccentAntigravity, Color.Transparent, BtnR);
        UiTypography.DrawCrispText(g, "主操作按钮", UiPaintCache.PixelFont(11.5, true, DeviceDpi), b1, Color.White, Palette.AccentAntigravity,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        UiPaintCache.DrawRounded(g, b2, Palette.CardBackground, Palette.Border, BtnR);
        UiTypography.DrawCrispText(g, "次要按钮", UiPaintCache.PixelFont(11.5, false, DeviceDpi), b2, Palette.TextPrimary, Palette.CardBackground,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Right: live floating pill bar + live custom orb mockup!
        int rx = cardRect.Right + S(16);
        int rw = rect.Right - rx - S(12);
        var pillRect = new Rectangle(rx, cardY + S(2), Math.Max(S(120), rw), S(26));
        UiPaintCache.DrawRounded(g, pillRect, Palette.CardBackground, Palette.Border, Math.Min(CardR, S(13)), 1.1f);
        g.FillEllipse(UiPaintCache.Brush(Palette.AccentAntigravity), pillRect.X + S(10), pillRect.Y + S(9), S(8), S(8));
        UiTypography.DrawCrispText(g, "反重力 · 5h 86%", UiPaintCache.PixelFont(11.5, true, DeviceDpi),
            new Rectangle(pillRect.X + S(22), pillRect.Y, pillRect.Width - S(28), pillRect.Height), Palette.TextPrimary, Palette.CardBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        var miniOrbD = S(68);
        var orbCenterX = rx + rw / 2f;
        var orbRect = new RectangleF(orbCenterX - miniOrbD / 2f, pillRect.Bottom + S(11), miniOrbD, miniOrbD);
        AvatarRenderer.PaintAvatarOrb(g, orbRect, _recipe, 86, "86%", Palette.AccentAntigravity, Palette, true, false, false, DeviceDpi, appDataRoot: _appDataOverride);
    }

    private int AddThemeSectionTitle(string text, int x, int y)
    {
        var lbl = new Label
        {
            Text = text,
            Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(x, y)
        };
        _themeSectionLabels.Add(lbl);
        _rightThemeScroll.Controls.Add(lbl);
        return y + S(21);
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

    internal static IReadOnlyList<AvatarRecipe> FilterPresets(AvatarStyleTag styleTag, string query)
    {
        var all = AvatarPresets.All;
        var q = (query ?? string.Empty).Trim();
        if (styleTag == AvatarStyleTag.All && string.IsNullOrEmpty(q)) return all;

        return all.Where(p =>
        {
            var hasMeta = PresetFilterMeta.TryGetValue(p.Name, out var meta);
            bool tagOk = styleTag == AvatarStyleTag.All
                || (hasMeta && meta.Tags.Contains(styleTag));
            bool queryOk = string.IsNullOrEmpty(q)
                || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (hasMeta && meta.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase));
            return tagOk && queryOk;
        }).ToList();
    }

    private int BuildPresetsTab(int w, int y)
    {
        ClearHoverPreview();
        var allPresets = AvatarPresets.All;
        var filteredPresets = FilterPresets(_selectedStyleTag, _partSearchQuery);

        var headerTxt = filteredPresets.Count == allPresets.Count
            ? $"热门动漫与多审美捏脸模板（{allPresets.Count} 款 · 悬停实时预览，点击一键套用）"
            : $"热门动漫与多审美捏脸模板（匹配 {filteredPresets.Count} / {allPresets.Count} 款）";
        y = AddAvatarSectionHeader(headerTxt, y);

        int cols = 4, gap = S(8), cw = (w - gap * (cols - 1)) / cols, ch = S(124);
        if (filteredPresets.Count == 0)
        {
            var emptyLbl = new Label
            {
                Text = "当前风格标签或搜索词暂无匹配角色，点击「全部风格」或清空搜索框查看全部 24 套预设。",
                Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi),
                ForeColor = Palette.TextSecondary,
                Bounds = new Rectangle(0, y, w, S(28))
            };
            _activeTabRefreshers.Add(() => emptyLbl.ForeColor = Palette.TextSecondary);
            _rightAvatarScroll.Controls.Add(emptyLbl);
            y += S(34);
        }
        else
        {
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
                card.MouseEnter += (_, _) =>
                {
                    hovered = true;
                    card.Invalidate();
                    SetHoverPreview(preset, preset.Name);
                };
                card.MouseLeave += (_, _) =>
                {
                    hovered = false;
                    card.Invalidate();
                    if (ReferenceEquals(_hoverPreviewRecipe, preset)) ClearHoverPreview();
                };
                card.Paint += (_, e) =>
                {
                    var g = e.Graphics;
                    g.Clear(Palette.Surface);
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    var sel = _settings.OrbMascot == OrbMascotKind.CustomAvatar && !_recipe.IsAnimePortrait && string.Equals(_recipe.Name, preset.Name, StringComparison.Ordinal);
                    var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (hovered ? Palette.CardHover : Palette.CardBackground);
                    var bd = sel ? Palette.AccentAntigravity : (hovered ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.55f) : Palette.Border);
                    UiPaintCache.DrawRounded(g, new Rectangle(0, 0, card.Width - 1, card.Height - 1), bg, bd, CardR, sel ? 1.8f : 1f);

                    var orbD = S(68);
                    var orbRect = new RectangleF((card.Width - orbD) / 2f, S(16), orbD, orbD);
                    AvatarRenderer.PaintAvatarOrb(g, orbRect, preset, 86, "86%", Palette.AccentAntigravity, Palette, true, false, sel || hovered, DeviceDpi, hoverT: hovered ? 0.8f : 0f);

                    UiTypography.DrawCrispText(g, preset.Name, UiPaintCache.PixelFont(10.6, sel || hovered, DeviceDpi),
                        new Rectangle(S(4), card.Height - S(23), card.Width - S(8), S(18)),
                        sel ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                };
                card.Click += (_, _) =>
                {
                    ClearHoverPreview();
                    PushUndoSnapshot();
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
        }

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
        y = AddEnumChoiceGrid("脸型轮廓", w, y, 4, r => r.FaceShape, (r, v) => r.FaceShape = v);
        y = AddColorStrip("肤色", w, y, SkinPaletteHex, r => r.SkinHex, (r, hex) => r.SkinHex = hex);
        y = AddEnumChoiceGrid("前发 / 刘海", w, y, 3, r => r.FrontHair, (r, v) => r.FrontHair = v);
        y = AddEnumChoiceGrid("后发 / 廓形", w, y, 3, r => r.BackHair, (r, v) => r.BackHair = v);
        y = AddColorStrip("主发色", w, y, HairPaletteHex, r => r.HairHex, (r, hex) => r.HairHex = hex);
        y = AddColorStrip("发丝高光色", w, y, HairPaletteHex, r => r.HairHighlightHex, (r, hex) => r.HairHighlightHex = hex,
            customActionLabel: "配高光",
            onCustomAction: () =>
            {
                PushUndoSnapshot();
                var baseHair = SwitcherPalette.TryParseHexColor(_recipe.HairHex, out var c) ? c : Color.SteelBlue;
                var lum = baseHair.R * 0.299 + baseHair.G * 0.587 + baseHair.B * 0.114;
                var hi = lum > 180 ? Color.White : SwitcherPalette.BlendColor(baseHair, Color.White, 0.44);
                _recipe.HairHighlightHex = SwitcherPalette.ToHexColor(hi);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
                SetCodeStatus("已根据当前主发色自动生成自然发丝高光", isError: false);
            });
        return y;
    }

    private int BuildEyesAndBrowsTab(int w, int y)
    {
        y = AddEnumChoiceGrid("睁眼 / 独眼 / 眼神状态", w, y, 4, r => r.EyeState, (r, v) => r.EyeState = v);
        y = AddEnumChoiceGrid("眼型 / 瞳孔样式", w, y, 3, r => r.EyeStyle, (r, v) => r.EyeStyle = v);
        y = AddColorStrip("瞳孔主色", w, y, FeaturePaletteHex, r => r.EyeHex, (r, hex) => r.EyeHex = hex);
        y = AddEnumChoiceGrid("眉型", w, y, 4, r => r.BrowStyle, (r, v) => r.BrowStyle = v);
        y = AddColorStrip("眉毛颜色", w, y, HairPaletteHex, r => r.BrowHex, (r, hex) => r.BrowHex = hex, allowEmptyLabel: "随发色");
        return y;
    }

    private int BuildMouthAndMarksTab(int w, int y)
    {
        y = AddEnumChoiceGrid("嘴型 / 咬物 / 口罩", w, y, 3, r => r.MouthStyle, (r, v) => r.MouthStyle = v);
        y = AddEnumChoiceGrid("面部疤痕 / 印记 / 花钿", w, y, 3, r => r.MarkStyle, (r, v) => r.MarkStyle = v);
        y = AddColorStrip("疤痕 / 印记颜色", w, y, FeaturePaletteHex, r => r.MarkHex, (r, hex) => r.MarkHex = hex);
        y = AddEnumChoiceGrid("腮红 / 面妆样式", w, y, 3, r => r.BlushStyle, (r, v) => r.BlushStyle = v);
        y = AddColorStrip("腮红颜色", w, y, BlushPaletteHex, r => r.BlushHex, (r, hex) => r.BlushHex = hex);
        return y;
    }

    private int BuildHeadgearAndEyewearTab(int w, int y)
    {
        y = AddEnumChoiceGrid("头饰 / 帽子 / 兽耳 / 护额 / 趴趴宠", w, y, 3, r => r.Headgear, (r, v) => r.Headgear = v);
        y = AddColorStrip("头饰主色", w, y, FeaturePaletteHex, r => r.HeadgearHex, (r, hex) => r.HeadgearHex = hex);
        y = AddColorStrip("头饰点缀 / 绑带色", w, y, FeaturePaletteHex, r => r.HeadgearTrimHex, (r, hex) => r.HeadgearTrimHex = hex);
        y = AddEnumChoiceGrid("眼镜 / 眼罩 / 面饰", w, y, 3, r => r.Eyewear, (r, v) => r.Eyewear = v);
        y = AddColorStrip("眼饰颜色", w, y, FeaturePaletteHex, r => r.EyewearHex, (r, hex) => r.EyewearHex = hex);
        return y;
    }

    private int BuildOutfitAndPropsTab(int w, int y)
    {
        y = AddEnumChoiceGrid("耳饰 / 耳骨夹", w, y, 3, r => r.EarAccessory, (r, v) => r.EarAccessory = v);
        y = AddColorStrip("耳饰颜色", w, y, FeaturePaletteHex, r => r.EarAccHex, (r, hex) => r.EarAccHex = hex);
        y = AddEnumChoiceGrid("服饰领口 / 羽织 / 汉服 / 制服", w, y, 3, r => r.Outfit, (r, v) => r.Outfit = v);
        y = AddColorStrip("服饰主色", w, y, FeaturePaletteHex, r => r.OutfitHex, (r, hex) => r.OutfitHex = hex);
        y = AddColorStrip("服饰内搭 / 腰带色", w, y, FeaturePaletteHex, r => r.OutfitTrimHex, (r, hex) => r.OutfitTrimHex = hex);
        y = AddEnumChoiceGrid("背饰 / 武器 / 翅膀 / 光环 / 伙伴", w, y, 3, r => r.BackProp, (r, v) => r.BackProp = v);
        y = AddColorStrip("背饰 / 武器光效色", w, y, FeaturePaletteHex, r => r.BackPropHex, (r, hex) => r.BackPropHex = hex);
        y = AddEnumChoiceGrid("悬浮球进度环风格", w, y, 3, r => r.RingStyle, (r, v) => r.RingStyle = v);
        y = AddColorStrip("进度环颜色", w, y, FeaturePaletteHex, r => r.RingHex, (r, hex) => r.RingHex = hex, allowEmptyLabel: "随主题");
        y = AddColorStrip("球内背景底色", w, y, OrbBgPaletteHex, r => r.OrbBgHex, (r, hex) => r.OrbBgHex = hex, allowEmptyLabel: "随主题");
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
                    if (!_sliderUndoCaptured)
                    {
                        PushUndoSnapshot();
                        _sliderUndoCaptured = true;
                    }
                    d.Set(val);
                    ApplyRecipeMutation(commitImmediately: final);
                    SyncCodeBoxOnly();
                    if (final) _sliderUndoCaptured = false;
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
            PushUndoSnapshot();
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

    private int AddEnumChoiceGrid<T>(string title, int w, int y, int cols, Func<AvatarRecipe, T> getter, Action<AvatarRecipe, T> setter) where T : struct, Enum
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
            ? $"{title}（{allItems.Length} 款 · 悬停实时预览）"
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
            if (hit != hoveredIndex)
            {
                hoveredIndex = hit;
                grid.Invalidate();
                if (hit >= 0 && hit < items.Length)
                {
                    var preview = _recipe.Clone();
                    if (typeof(T) != typeof(AvatarRingStyle)) preview.ClearPortraitMode();
                    setter(preview, items[hit].Value);
                    SetHoverPreview(preview, items[hit].Label);
                }
                else
                {
                    ClearHoverPreview();
                }
            }
        };
        grid.MouseLeave += (_, _) =>
        {
            if (hoveredIndex != -1) { hoveredIndex = -1; grid.Invalidate(); }
            ClearHoverPreview();
        };
        grid.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            int hit = HitTest(e.Location);
            if (hit >= 0 && hit < items.Length)
            {
                ClearHoverPreview();
                PushUndoSnapshot();
                if (typeof(T) != typeof(AvatarRingStyle)) _recipe.ClearPortraitMode();
                setter(_recipe, items[hit].Value);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
                RefreshPortraitGallerySelections();
            }
        };
        grid.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.Clear(Palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var currentVal = getter(_recipe);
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

    private int AddColorStrip(string label, int w, int y, string[] paletteHex, Func<AvatarRecipe, string> getter, Action<AvatarRecipe, string> setter,
        string? allowEmptyLabel = null, string? customActionLabel = null, Action? onCustomAction = null)
    {
        var lbl = new Label
        {
            Text = label,
            Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(0, y, S(84), S(26))
        };
        _activeTabRefreshers.Add(() => lbl.ForeColor = Palette.TextSecondary);
        _rightAvatarScroll.Controls.Add(lbl);

        int sx = S(86), dotSz = S(20), dotGap = S(4);
        foreach (var hex in paletteHex)
        {
            var col = SwitcherPalette.TryParseHexColor(hex, out var parsed) ? parsed : Color.Gray;
            var hovered = false;
            var dot = new UiCanvasPanel
            {
                Bounds = new Rectangle(sx, y + S(3), dotSz, dotSz),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            dot.MouseEnter += (_, _) =>
            {
                hovered = true;
                dot.Invalidate();
                var preview = _recipe.Clone();
                if (!label.Contains("光环") && !label.Contains("底色")) preview.ClearPortraitMode();
                setter(preview, hex);
                SetHoverPreview(preview, $"{label} {hex}");
            };
            dot.MouseLeave += (_, _) =>
            {
                hovered = false;
                dot.Invalidate();
                ClearHoverPreview();
            };
            dot.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Palette.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var curHex = getter(_recipe);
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
                ClearHoverPreview();
                PushUndoSnapshot();
                if (!label.Contains("光环") && !label.Contains("底色")) _recipe.ClearPortraitMode();
                setter(_recipe, hex);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
                RefreshPortraitGallerySelections();
            };
            _activeTabCards.Add(dot);
            _rightAvatarScroll.Controls.Add(dot);
            sx += dotSz + dotGap;
        }

        var pickBtn = MakeFlatButton("取色…");
        pickBtn.Bounds = new Rectangle(sx + S(4), y, S(54), S(26));
        pickBtn.Font = UiPaintCache.PixelFont(10.4, true, DeviceDpi);
        pickBtn.Click += (_, _) =>
        {
            using var dlg = new ColorDialog
            {
                FullOpen = true,
                Color = SwitcherPalette.TryParseHexColor(getter(_recipe), out var c) ? c : Palette.AccentAntigravity
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                PushUndoSnapshot();
                setter(_recipe, SwitcherPalette.ToHexColor(dlg.Color));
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
            autoBtn.Bounds = new Rectangle(pickBtn.Right + S(5), y, Math.Max(S(56), w - pickBtn.Right - S(5)), S(26));
            autoBtn.Font = UiPaintCache.PixelFont(10.2, false, DeviceDpi);
            autoBtn.Click += (_, _) =>
            {
                PushUndoSnapshot();
                setter(_recipe, string.Empty);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxOnly();
                RefreshAvatarEditorSelections();
            };
            _activeTabRefreshers.Add(() =>
            {
                autoBtn.IsPrimary = string.IsNullOrWhiteSpace(getter(_recipe));
                autoBtn.AccentOverride = Palette.AccentAntigravity;
                autoBtn.ApplyStyle(Palette, CornerStyle);
            });
            autoBtn.IsPrimary = string.IsNullOrWhiteSpace(getter(_recipe));
            autoBtn.AccentOverride = Palette.AccentAntigravity;
            autoBtn.ApplyStyle(Palette, CornerStyle);
            _rightAvatarScroll.Controls.Add(autoBtn);
        }
        else if (!string.IsNullOrEmpty(customActionLabel) && onCustomAction is not null)
        {
            var actBtn = MakeFlatButton(customActionLabel);
            actBtn.Bounds = new Rectangle(pickBtn.Right + S(5), y, Math.Max(S(56), w - pickBtn.Right - S(5)), S(26));
            actBtn.Font = UiPaintCache.PixelFont(10.2, true, DeviceDpi);
            actBtn.Click += (_, _) => onCustomAction();
            _activeTabRefreshers.Add(() => actBtn.ApplyStyle(Palette, CornerStyle));
            _rightAvatarScroll.Controls.Add(actBtn);
        }

        return y + S(33);
    }

    private static AvatarRecipe CreateStyledRandomRecipe(AvatarStyleTag tag)
    {
        if (tag == AvatarStyleTag.All) return AvatarPresets.CreateRandom();

        var r = Random.Shared;
        T Pick<T>(bool skipZero = false) where T : struct, Enum
        {
            var all = AvatarCatalog.MetaItems<T>();
            var pool = all.Where(m => m.Tag == tag && (!skipZero || Convert.ToInt32(m.Value) != 0)).ToArray();
            if (pool.Length == 0) pool = skipZero ? all.Where(m => Convert.ToInt32(m.Value) != 0).ToArray() : all;
            return pool[r.Next(pool.Length)].Value;
        }

        var recipe = AvatarPresets.CreateRandom();
        recipe.Name = $"{AvatarCatalog.StyleTags.FirstOrDefault(t => t.Tag == tag).Label ?? "灵感"}角色";
        recipe.FaceShape = Pick<AvatarFaceShape>();
        recipe.FrontHair = Pick<AvatarFrontHairStyle>(skipZero: true);
        recipe.BackHair = Pick<AvatarBackHairStyle>();
        recipe.EyeStyle = Pick<AvatarEyeStyle>();
        recipe.BrowStyle = Pick<AvatarBrowStyle>();
        recipe.MouthStyle = Pick<AvatarMouthStyle>();
        recipe.BlushStyle = Pick<AvatarBlushStyle>();
        recipe.Outfit = Pick<AvatarOutfitStyle>(skipZero: true);
        recipe.Headgear = r.Next(3) != 0 ? Pick<AvatarHeadgearStyle>() : AvatarHeadgearStyle.None;
        recipe.BackProp = r.Next(3) != 0 ? Pick<AvatarBackPropStyle>() : AvatarBackPropStyle.None;
        recipe.RingStyle = Pick<AvatarRingStyle>();
        return recipe.Clamp();
    }

    private void ExportAvatarPng()
    {
        var safeName = string.IsNullOrWhiteSpace(_recipe.Name) ? "ftc-avatar" : string.Concat(_recipe.Name.Split(Path.GetInvalidFileNameChars()));
        using var sfd = new SaveFileDialog
        {
            Title = "导出高清透明头像 PNG (512×512)",
            Filter = "PNG 图像 (*.png)|*.png",
            FileName = $"{safeName}.png",
            DefaultExt = "png"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            if (_recipe.IsTrue3D && _studioLiveViewport is { IsReady: true })
            {
                var snap = _studioLiveViewport.CaptureSnapshotAsync(512, 512, null).GetAwaiter().GetResult();
                if (snap is not null)
                {
                    using (snap) snap.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
                    SetCodeStatus($"✓ 已导出 512×512 高清真 3D 透明头像：{Path.GetFileName(sfd.FileName)}", isError: false);
                    return;
                }
            }
            using var bmp = new Bitmap(512, 512, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                var stagePal = _stageDarkBackdrop ? SwitcherPalette.ObsidianAurora : Palette;
                var orbRect = new RectangleF(84f, 96f, 344f, 344f);
                AvatarRenderer.PaintAvatarOrb(g, orbRect, _recipe, 86, _stageShowOuterRing ? "86%" : "",
                    Palette.AccentAntigravity, stagePal, healthy: true, busy: false, hovered: false, dpi: 192,
                    showOuterRing: _stageShowOuterRing, appDataRoot: _appDataOverride);
            }
            bmp.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
            SetCodeStatus($"✓ 已导出 512×512 透明头像：{Path.GetFileName(sfd.FileName)}", isError: false);
        }
        catch (Exception ex)
        {
            SetCodeStatus($"导出失败：{ex.Message}", isError: true);
        }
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

        PushUndoSnapshot();
        _recipe = decoded.Clone();
        ApplyBundledThemeFromRecipe(_recipe);
        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxAndName();
        RefreshAvatarEditorSelections();
        RefreshPortraitGallerySelections();
        RefreshPortraitAdjustControls();
        if (_recipe.IsAnimePortrait) SelectMainTab(1);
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
        if (Visible && IsStage4DActive()) RequestStudioMotion();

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
        if (_partSearchClearBtn is not null) { _partSearchClearBtn.BackColor = Palette.CardBackground; _partSearchClearBtn.ForeColor = Palette.TextSecondary; }
        if (_styleTagStrip is not null) { _styleTagStrip.BackColor = Palette.Surface; _styleTagStrip.Invalidate(); }
        if (_themeLivePreviewPanel is not null) { _themeLivePreviewPanel.BackColor = Palette.Surface; _themeLivePreviewPanel.Invalidate(); }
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

        StyleToggleButton(_undoBtn, false);
        StyleToggleButton(_redoBtn, false);
        UpdateUndoRedoButtons();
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
        RefreshPortraitPaneTheme();
        RefreshCommunityPaneTheme();
        RefreshTrue3DPaneTheme();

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
        if (IsDisposed || !Visible || (_settings.OrbMascot == OrbMascotKind.CustomAvatar && (!_recipe.EnableBlink || _recipe.IsAnimePortrait))) return;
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

            var targetX = (float)_mainTabIndex;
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

            var tiltMoved = UiMotion.Damp(ref _stageTiltX, _stageTargetTiltX, 13f, dt);
            tiltMoved |= UiMotion.Damp(ref _stageTiltY, _stageTargetTiltY, 13f, dt);
            if (tiltMoved)
            {
                _liveStage.Invalidate();
                alive = true;
            }

            // Gentle 4D autonomous ambient micro-motion in Style Studio preview while visible
            // (runs at full adaptive display refresh rate 240-360Hz while hovering; ~60Hz gentle drift when not hovered; 0% CPU when closed!)
            if (Visible && IsStage4DActive())
            {
                _stageAnimTimeSec += dt;
                if (_stageAnimTimeSec > 3600f) _stageAnimTimeSec -= 3600f;
                if (_stageHovered || tiltMoved)
                {
                    _stage4DFrameAccum = 0f;
                    _liveStage.Invalidate();
                }
                else
                {
                    _stage4DFrameAccum += dt;
                    if (_stage4DFrameAccum >= 0.016f)
                    {
                        _stage4DFrameAccum = 0f;
                        _liveStage.Invalidate();
                    }
                }
                alive = true;
            }

            if (StepTrue3DStageMotion(dt)) alive = true;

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

        int pad = S(3), tabCount = 5, segW = (rect.Width - pad * 2) / tabCount, segH = rect.Height - pad * 2;
        if (!_mainTabSlideReady) { _mainTabSlideX = _mainTabIndex; _mainTabSlideReady = true; }
        var pillX = (int)MathF.Round(pad + _mainTabSlideX * segW);
        var pillW = _mainTabIndex == tabCount - 1 ? (rect.Width - pad - pillX) : segW;
        var pillRect = new Rectangle(pillX, pad, Math.Max(segW, pillW), segH);
        UiPaintCache.DrawRounded(g, pillRect, Palette.AccentAntigravity, Color.Transparent, Math.Max(S(6), rad - S(2)));

        string[] labels = ["✦ 卡通捏脸", "★ 2.5D 真人", "❖ 社区精选", "◈ 软件主题", "❖ 真 3D 模型"];
        bool sliding = MathF.Abs(_mainTabSlideX - _mainTabIndex) > 0.03f;
        for (var i = 0; i < tabCount; i++)
        {
            var tr = new Rectangle(pad + i * segW, pad, i == tabCount - 1 ? (rect.Width - pad - (pad + i * segW)) : segW, segH);
            if (!sliding)
            {
                var active = i == _mainTabIndex;
                var bgCol = active ? Palette.AccentAntigravity : Palette.CardBackground;
                UiTypography.DrawCrispText(g, labels[i], UiPaintCache.PixelFont(12.2, active, DeviceDpi), tr,
                    active ? Color.White : Palette.TextPrimary, bgCol,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            else
            {
                // Dual-clip smooth masking so text inside the sliding pill is crisp white and outside is TextPrimary!
                var font = UiPaintCache.PixelFont(12.2, i == _mainTabIndex, DeviceDpi);
                var st = g.Save();
                using (var outside = new Region(tr))
                {
                    outside.Exclude(pillRect);
                    g.SetClip(outside, CombineMode.Replace);
                    UiTypography.DrawCrispText(g, labels[i], font, tr, Palette.TextPrimary, Palette.CardBackground,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                }
                g.SetClip(Rectangle.Intersect(tr, pillRect), CombineMode.Replace);
                UiTypography.DrawCrispText(g, labels[i], font, tr, Color.White, Palette.AccentAntigravity,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                g.Restore(st);
            }
        }
    }

    private void PaintStudioStageBackdrop(Graphics g, Rectangle fullStageRect, int offsetX = 0, int offsetY = 0)
    {
        var stageBg = _stageDarkBackdrop
            ? Color.FromArgb(20, 26, 40)
            : (Palette.IsDark ? Palette.CardBackground : Color.FromArgb(247, 250, 255));
        var stageDeep = _stageDarkBackdrop
            ? Color.FromArgb(30, 41, 59)
            : SwitcherPalette.BlendColor(stageBg, Palette.AccentAntigravity, 0.08);

        var st = g.Save();
        if (offsetX != 0 || offsetY != 0)
            g.TranslateTransform(offsetX, offsetY);

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, fullStageRect.Width - 1, fullStageRect.Height - 1), CardR))
        {
            using var grad = new LinearGradientBrush(new Point(0, 0), new Point(0, fullStageRect.Height), stageBg, stageDeep);
            g.FillPath(grad, path);
            if (offsetX == 0 && offsetY == 0)
                g.DrawPath(UiPaintCache.Pen(Palette.Border, 1f), path);

            var oldClip = g.Save();
            g.SetClip(path);
            var dotCol = _stageDarkBackdrop ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(22, 100, 116, 139);
            var step = S(16);
            for (int gx = S(12); gx < fullStageRect.Width; gx += step)
                for (int gy = S(12); gy < fullStageRect.Height; gy += step)
                    g.FillEllipse(UiPaintCache.Brush(dotCol), gx, gy, 2f, 2f);
            using (var spotPath = new GraphicsPath())
            {
                var spotD = S(204);
                spotPath.AddEllipse((fullStageRect.Width - spotD) / 2f, S(24), spotD, spotD);
                using var spotBr = new PathGradientBrush(spotPath)
                {
                    CenterColor = _stageDarkBackdrop ? Color.FromArgb(46, Palette.AccentAntigravity) : Color.FromArgb(42, Color.White),
                    SurroundColors = [Color.FromArgb(0, Color.White)]
                };
                g.FillPath(spotBr, spotPath);
            }
            g.Restore(oldClip);
        }
        g.Restore(st);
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
        PaintStudioStageBackdrop(g, rect);

        // Top-left live tag (shows highlighted amber pill while hovering a preset / part / swatch!)
        var previewing = _hoverPreviewRecipe is not null;
        var activeRecipe = _hoverPreviewRecipe ?? _recipe;
        var showCustom = previewing || _settings.OrbMascot == OrbMascotKind.CustomAvatar || (_mainTabIndex == 0 && _avatarSubTabIndex > 0) || _mainTabIndex is 1 or 2 or 4;
        var activeIsNakedEye = activeRecipe.IsAnimePortrait && AnimePortrait3DEngine.IsNakedEye4DStyle(activeRecipe.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D);
        var modeTag = previewing
            ? $"预览 · {_hoverPreviewLabel ?? activeRecipe.Name}"
            : (showCustom
                ? (activeRecipe.IsTrue3D
                    ? $"真 3D · {(string.IsNullOrWhiteSpace(activeRecipe.Name) ? "VRM 模型" : activeRecipe.Name)}"
                    : activeRecipe.IsAnimePortrait
                        ? $"{(activeIsNakedEye ? "裸眼3D神环" : "2.5D 真人")} · {(string.IsNullOrWhiteSpace(activeRecipe.Name) ? "未命名角色" : activeRecipe.Name)}"
                        : $"卡通 · {(string.IsNullOrWhiteSpace(activeRecipe.Name) ? "未命名角色" : activeRecipe.Name)}")
                : "经典萌宠预览");
        var tagBg = previewing
            ? (_stageDarkBackdrop ? Color.FromArgb(62, 54, 34) : Color.FromArgb(254, 243, 199))
            : (_stageDarkBackdrop ? SwitcherPalette.BlendColor(stageBg, Color.White, 0.16) : Palette.GetSoftTint(Palette.AccentAntigravity));
        var tagFg = previewing
            ? (_stageDarkBackdrop ? Color.FromArgb(254, 240, 138) : Color.FromArgb(180, 83, 9))
            : (_stageDarkBackdrop ? Color.FromArgb(236, 244, 255) : Palette.AccentAntigravity);
        var tagRect = new Rectangle(S(9), S(8), _stageRingToggleRect.Left - S(15), S(23));
        UiPaintCache.DrawRounded(g, tagRect, tagBg, Color.Transparent, S(10));
        UiTypography.DrawCrispText(g, modeTag, UiPaintCache.PixelFont(11.6, true, DeviceDpi),
            Rectangle.Inflate(tagRect, -S(8), 0), tagFg, tagBg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Top-right toggles: Pure-Avatar (hide ring) & Light/Dark Backdrop (opaque solid pills for razor-sharp ClearType!)
        var togBg = _stageDarkBackdrop ? SwitcherPalette.BlendColor(stageBg, Color.White, 0.20) : Color.White;
        var ringBg = !_stageShowOuterRing ? Palette.AccentAntigravity : togBg;
        var ringFg = !_stageShowOuterRing ? Color.White : (_stageDarkBackdrop ? Color.White : Palette.TextPrimary);
        UiPaintCache.DrawRounded(g, _stageRingToggleRect, ringBg, !_stageShowOuterRing ? Palette.AccentAntigravity : Palette.Border, S(10));
        UiTypography.DrawCrispText(g, _stageShowOuterRing ? "纯头像" : "显示环", UiPaintCache.ExactPixelFont(11.5, true, DeviceDpi),
            _stageRingToggleRect, ringFg, ringBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        UiPaintCache.DrawRounded(g, _stageBgToggleRect, togBg, Palette.Border, S(10));
        UiTypography.DrawCrispText(g, _stageDarkBackdrop ? "浅底" : "深底", UiPaintCache.ExactPixelFont(11.5, true, DeviceDpi),
            _stageBgToggleRect, _stageDarkBackdrop ? Color.White : Palette.TextPrimary, togBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Main large live avatar orb (ample top headroom so 12-o'clock crown diamond never kisses the top tag pill!)
        var mainD = S(128) * (1f + _stageHoverT * 0.03f);
        var mainRect = new RectangleF((rect.Width - mainD) / 2f, S(56) - _stageHoverT * S(2.0), mainD, mainD);
        var stagePal = _stageDarkBackdrop ? SwitcherPalette.ObsidianAurora : Palette;

        Action onAsyncLoaded = () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(() => _liveStage?.Invalidate()); };
        if (activeRecipe.IsTrue3D)
        {
            if (_true3DStageHost?.Visible == true && _studioLiveViewport is not null)
            {
                // Native WS_CHILD DirectComposition viewport renders directly on top of _true3DStageHost (zero ghosting!)
            }
            else if (_true3DStageSnapshot is not null && _mainTabIndex == 4)
            {
                int topPad = S(34), botPad = S(26);
                var vpRect = new RectangleF(S(8), topPad, Math.Max(64, rect.Width - S(16)), Math.Max(64, rect.Height - topPad - botPad));
                float sc = MathF.Min(vpRect.Width / _true3DStageSnapshot.Width, vpRect.Height / _true3DStageSnapshot.Height);
                float dw = _true3DStageSnapshot.Width * sc, dh = _true3DStageSnapshot.Height * sc;
                g.DrawImage(_true3DStageSnapshot, vpRect.X + (vpRect.Width - dw) / 2f, vpRect.Y + (vpRect.Height - dh) / 2f, dw, dh);
            }
            else
            {
                AvatarRenderer.PaintAvatarOrb(g, mainRect, activeRecipe, 86, _stageShowOuterRing ? "86%" : "", Palette.AccentAntigravity, stagePal,
                    healthy: true, busy: false, hovered: _stageHovered, dpi: DeviceDpi, blinkT: _stageBlinkT, hoverT: _stageHoverT, showOuterRing: _stageShowOuterRing,
                    appDataRoot: _appDataOverride, onPortraitAsyncLoaded: onAsyncLoaded, tiltX: _stageTiltX, tiltY: _stageTiltY, animTimeSec: _stageAnimTimeSec);
            }
        }
        else if (showCustom)
            AvatarRenderer.PaintAvatarOrb(g, mainRect, activeRecipe, 86, _stageShowOuterRing ? "86%" : "", Palette.AccentAntigravity, stagePal,
                healthy: true, busy: false, hovered: _stageHovered, dpi: DeviceDpi, blinkT: _stageBlinkT, hoverT: _stageHoverT, showOuterRing: _stageShowOuterRing,
                appDataRoot: _appDataOverride, onPortraitAsyncLoaded: onAsyncLoaded, tiltX: _stageTiltX, tiltY: _stageTiltY, animTimeSec: _stageAnimTimeSec);
        else
            ModeBadgeForm.PaintOrbMascot(g, mainRect, _settings.OrbMascot, 86, "86%", Palette.AccentAntigravity, stagePal,
                healthy: true, busy: false, hovered: _stageHovered, dpi: DeviceDpi, blinkT: _stageBlinkT, hoverT: _stageHoverT);

        // Bottom-left 1:1 desktop mini preview bubble (comfortable breathing room above caption)
        var miniD = S(34);
        var miniRect = new RectangleF(S(24), rect.Height - miniD - S(32), miniD, miniD);
        if (showCustom)
            AvatarRenderer.PaintAvatarOrb(g, miniRect, activeRecipe, 86, "86%", Palette.AccentAntigravity, stagePal, true, false, false, DeviceDpi, blinkT: _stageBlinkT,
                appDataRoot: _appDataOverride, preferPortraitThumb: true, onPortraitAsyncLoaded: onAsyncLoaded, tiltX: _stageTiltX, tiltY: _stageTiltY, animTimeSec: _stageAnimTimeSec);
        else
            ModeBadgeForm.PaintOrbMascot(g, miniRect, _settings.OrbMascot, 86, "86%", Palette.AccentAntigravity, stagePal, true, false, false, DeviceDpi, blinkT: _stageBlinkT);

        // Bottom-right PNG Export pill
        UiPaintCache.DrawRounded(g, _stageExportPngRect, togBg, Palette.Border, S(10));
        UiTypography.DrawCrispText(g, "↓ 导出 PNG", UiPaintCache.ExactPixelFont(11.5, true, DeviceDpi),
            _stageExportPngRect, _stageDarkBackdrop ? Color.White : Palette.TextPrimary, togBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var captionColor = _stageDarkBackdrop
            ? Color.FromArgb(206, 220, 240)
            : SwitcherPalette.BlendColor(Palette.TextSecondary, Palette.TextPrimary, 0.30);

        UiTypography.DrawCrispText(g, "1:1 桌面实寸", UiPaintCache.ExactPixelFont(11.5, false, DeviceDpi),
            new Rectangle(S(8), rect.Height - S(20), S(82), S(17)),
            captionColor, stageDeep,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var stageRightCaption = activeRecipe.IsTrue3D
            ? "左键 360° 拖动旋转 · 滚轮缩放 · 双击回正"
            : activeRecipe.IsAnimePortrait
                ? (activeIsNakedEye ? "鼠标 3D 视差 · 4D 悬浮神环同步" : "移动鼠标 3D 旋转 · 实时同步悬浮球")
                : "点击眨眼 · 实时同步桌面悬浮球";
        UiTypography.DrawCrispText(g, stageRightCaption, UiPaintCache.ExactPixelFont(11.5, false, DeviceDpi),
            new Rectangle(S(92), rect.Height - S(20), rect.Width - S(100), S(17)),
            captionColor, stageDeep,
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
        UiTypography.DrawCrispText(g, preset.DisplayName, UiPaintCache.PixelFont(11.4, true, DeviceDpi),
            new Rectangle(tx, S(3), rect.Width - tx - S(6), S(16)), Palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, preset.Tagline, UiPaintCache.PixelFont(9.8, false, DeviceDpi),
            new Rectangle(tx, S(20), rect.Width - tx - S(6), S(15)), Palette.TextSecondary, bg,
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
            DisposeStudioGpuHost();
            _onlineSearchCts?.Cancel();
            _onlineSearchCts?.Dispose();
            _onlineSearchCts = null;
            var keepPortrait = _settings.OrbMascot == OrbMascotKind.CustomAvatar && _settings.CustomAvatar?.IsAnimePortrait == true
                ? _settings.CustomAvatar.PortraitId
                : null;
            AnimePortraitLibrary.TrimToActivePortraitOnly(keepPortrait);
            UiPaintCache.TrimTransientResources();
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
            UiTypography.DrawCrispText(g, _label, UiPaintCache.PixelFont(11.8, false, _dpi),
                new Rectangle(Sc(8), Sc(1), Width - Sc(54), Sc(17)), pal.TextPrimary, bg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, txtVal, UiPaintCache.PixelFont(11.6, true, _dpi),
                new Rectangle(Width - Sc(52), Sc(1), Sc(44), Sc(17)), val == _def ? pal.TextSecondary : pal.AccentAntigravity, bg,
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
