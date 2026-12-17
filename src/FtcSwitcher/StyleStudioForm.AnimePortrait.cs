using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal sealed partial class StyleStudioForm
{
    private static readonly (AvatarRingStyle Style, string Label)[] PortraitQuickRings =
    [
        (AvatarRingStyle.Standard, "标准环"),
        (AvatarRingStyle.NeonGlow, "霓虹光"),
        (AvatarRingStyle.FlameBlazeRing, "烈焰环"),
        (AvatarRingStyle.SakuraWreathRing, "樱花环"),
        (AvatarRingStyle.LightningJaggedRing, "雷电环"),
        (AvatarRingStyle.RunicArcaneRing, "符文环"),
        (AvatarRingStyle.InkBrushStrokeRing, "水墨环"),
        (AvatarRingStyle.MinimalHairlineRing, "极简细")
    ];

    private static readonly string[] PortraitRingSwatches =
    [
        "#38BDF8", "#EF4444", "#10B981", "#F472B6", "#8B5CF6", "#F97316", "#EAB308", "#14B8A6"
    ];

    private Panel _portraitTopBar = null!;
    private TextBox _portraitSearchInput = null!;
    private Panel _portraitSearchWrap = null!;
    private Label _portraitSearchClearBtn = null!;
    private ModernRoundedButton _portraitOnlineSearchBtn = null!;
    private ModernRoundedButton _portraitImportLocalBtn = null!;
    private UiCanvasPanel _portraitCatStrip = null!;
    private ScrollStagePanel _rightPortraitScroll = null!;
    private UiCanvasPanel _portraitAdjustBar = null!;
    private UiCanvasPanel _portrait3DStyleStrip = null!;
    private UiFineSlider _portrait3DDepthSlider = null!;
    private UiFineSlider _portraitZoomSlider = null!;
    private UiFineSlider _portraitOffXSlider = null!;
    private UiFineSlider _portraitOffYSlider = null!;
    private ModernRoundedButton _portraitResetCropBtn = null!;
    private CheckBox _portraitShowChipCheck = null!;
    private UiCanvasPanel _portraitRingStrip = null!;

    private AnimePortraitCategory _selectedPortraitCategory = AnimePortraitCategory.All;
    private string _portraitSearchQuery = string.Empty;
    private int _hoveredPortraitCatIdx = -1;
    private int _hoveredPortrait3DStyleIdx = -1;
    private Rectangle[] _portraitCatRects = [];
    private Rectangle[] _portrait3DStyleRects = [];
    private Rectangle[] _portraitRingPillRects = [];
    private Rectangle[] _portraitRingDotRects = [];
    private int _hoveredPortraitRingIdx = -1;

    private bool _showingOnlineResults;
    private bool _onlineSearching;
    private string _onlineSearchStatus = string.Empty;
    private List<OnlineAnimeCharacter> _onlineSearchResults = [];
    private CancellationTokenSource? _onlineSearchCts;
    private readonly List<Control> _portraitCards = [];
    private Label? _portraitGalleryHeaderLabel;

    private void BuildRightPortraitPane(int x, int y, int w, int h)
    {
        int topH = S(64);
        int adjustH = S(156);
        int gap = S(6);

        _portraitTopBar = new Panel
        {
            Bounds = new Rectangle(x, y, w, topH),
            BackColor = Palette.Surface,
            Visible = false
        };

        int importBtnW = S(88), onlineBtnW = S(90), btnGap = S(6);
        int searchW = w - importBtnW - onlineBtnW - btnGap * 2;

        _portraitSearchInput = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi),
            PlaceholderText = "搜角色/作品（五条悟 / 炭治郎 / 芙莉莲 / 哪吒），回车全网搜裸眼 3D 真图…"
        };
        _portraitSearchInput.TextChanged += (_, _) =>
        {
            var q = (_portraitSearchInput.Text ?? string.Empty).Trim();
            if (_portraitSearchClearBtn is not null) _portraitSearchClearBtn.Visible = !string.IsNullOrEmpty(_portraitSearchInput.Text);
            if (string.Equals(q, _portraitSearchQuery, StringComparison.OrdinalIgnoreCase)) return;
            _portraitSearchQuery = q;
            if (!_showingOnlineResults) RebuildPortraitGallery();
        };
        _portraitSearchInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _ = TriggerOnlinePortraitSearchAsync();
            }
        };

        _portraitSearchWrap = WrapRoundedInput(_portraitSearchInput, radius: 7, pad: new Padding(8, 4, 24, 4));
        _portraitSearchWrap.Bounds = new Rectangle(0, 0, searchW, S(28));
        _portraitSearchClearBtn = new Label
        {
            Text = "×",
            Visible = false,
            Cursor = Cursors.Hand,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = UiPaintCache.PixelFont(12.2, true, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            BackColor = Palette.CardBackground,
            Bounds = new Rectangle(searchW - S(24), S(4), S(20), S(20))
        };
        _portraitSearchClearBtn.Click += (_, _) =>
        {
            _portraitSearchInput.Text = string.Empty;
            _showingOnlineResults = false;
            RebuildPortraitGallery();
            _portraitSearchInput.Focus();
        };
        _portraitSearchWrap.Controls.Add(_portraitSearchClearBtn);
        _portraitSearchClearBtn.BringToFront();

        _portraitOnlineSearchBtn = MakeFlatButton("◎ 全网搜图", primary: true);
        _portraitOnlineSearchBtn.Bounds = new Rectangle(searchW + btnGap, 0, onlineBtnW, S(28));
        _portraitOnlineSearchBtn.Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi);
        _portraitOnlineSearchBtn.Click += (_, _) => _ = TriggerOnlinePortraitSearchAsync();

        _portraitImportLocalBtn = MakeFlatButton("+ 导入本地");
        _portraitImportLocalBtn.Bounds = new Rectangle(_portraitOnlineSearchBtn.Right + btnGap, 0, importBtnW, S(28));
        _portraitImportLocalBtn.Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi);
        _portraitImportLocalBtn.Click += (_, _) => ImportLocalPortraitFromDialog();

        _portraitCatStrip = new UiCanvasPanel
        {
            Bounds = new Rectangle(0, S(34), w, S(28)),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };
        _portraitCatRects = new Rectangle[AnimePortraitLibrary.Categories.Length + 1];
        _portraitCatStrip.Paint += (_, e) => PaintPortraitCategoryStrip(e.Graphics, _portraitCatStrip.ClientRectangle);
        _portraitCatStrip.MouseMove += (_, e) =>
        {
            int hit = -1;
            int total = AnimePortraitLibrary.Categories.Length + (_onlineSearchResults.Count > 0 || _showingOnlineResults ? 1 : 0);
            for (int i = 0; i < total; i++)
                if (_portraitCatRects[i].Contains(e.Location)) { hit = i; break; }
            if (hit != _hoveredPortraitCatIdx) { _hoveredPortraitCatIdx = hit; _portraitCatStrip.Invalidate(); }
        };
        _portraitCatStrip.MouseLeave += (_, _) =>
        {
            if (_hoveredPortraitCatIdx != -1) { _hoveredPortraitCatIdx = -1; _portraitCatStrip.Invalidate(); }
        };
        _portraitCatStrip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            int count = AnimePortraitLibrary.Categories.Length;
            int total = count + (_onlineSearchResults.Count > 0 || _showingOnlineResults ? 1 : 0);
            for (int i = 0; i < total; i++)
            {
                if (!_portraitCatRects[i].Contains(e.Location)) continue;
                if (i == count)
                    _showingOnlineResults = true;
                else
                {
                    _showingOnlineResults = false;
                    _selectedPortraitCategory = AnimePortraitLibrary.Categories[i].Category;
                }
                _portraitCatStrip.Invalidate();
                RebuildPortraitGallery();
                break;
            }
        };

        _portraitTopBar.Controls.AddRange([_portraitSearchWrap, _portraitOnlineSearchBtn, _portraitImportLocalBtn, _portraitCatStrip]);
        Controls.Add(_portraitTopBar);

        int scrollH = Math.Max(S(180), h - topH - adjustH - gap * 2);
        _rightPortraitScroll = new ScrollStagePanel
        {
            Bounds = new Rectangle(x, y + topH + gap, w, scrollH),
            AutoScroll = true,
            BackColor = Palette.Surface,
            Visible = false
        };
        Controls.Add(_rightPortraitScroll);

        // Fixed bottom 3D studio controls bar (3D style selector + 4 compact sliders + ring styles/swatches)
        _portraitAdjustBar = new UiCanvasPanel
        {
            Bounds = new Rectangle(x, _rightPortraitScroll.Bottom + gap, w, adjustH),
            BackColor = Palette.Surface,
            Visible = false
        };
        _portraitAdjustBar.Paint += (_, e) => PaintPortraitAdjustBarBg(e.Graphics, _portraitAdjustBar.ClientRectangle);

        int ap = S(8), aw = w - ap * 2;

        // Row 1-2 (y = 24..74): Flagship Hero row (裸眼 3D · 功德神环) + 4 preserved classic 3D modes
        _portrait3DStyleStrip = new UiCanvasPanel
        {
            Bounds = new Rectangle(ap, S(24), aw, S(50)),
            Cursor = Cursors.Hand,
            BackColor = Palette.CardBackground
        };
        _portrait3DStyleRects = new Rectangle[AnimePortrait3DEngine.Styles.Length];
        _portrait3DStyleStrip.Paint += (_, e) => PaintPortrait3DStyleStrip(e.Graphics, _portrait3DStyleStrip.ClientRectangle);
        _portrait3DStyleStrip.MouseMove += (_, e) =>
        {
            int hit = -1;
            for (int i = 0; i < _portrait3DStyleRects.Length; i++)
                if (_portrait3DStyleRects[i].Contains(e.Location)) { hit = i; break; }
            if (hit != _hoveredPortrait3DStyleIdx)
            {
                _hoveredPortrait3DStyleIdx = hit;
                _portrait3DStyleStrip.Invalidate();
                if (hit >= 0)
                {
                    var stInfo = AnimePortrait3DEngine.Styles[hit];
                    var preview = _recipe.IsAnimePortrait
                        ? _recipe.Clone()
                        : AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0], _recipe);
                    preview.Portrait3DStyle = stInfo.Style;
                    SetHoverPreview(preview, stInfo.Label);
                }
                else
                {
                    ClearHoverPreview();
                }
            }
        };
        _portrait3DStyleStrip.MouseLeave += (_, _) =>
        {
            if (_hoveredPortrait3DStyleIdx != -1) { _hoveredPortrait3DStyleIdx = -1; _portrait3DStyleStrip.Invalidate(); }
            ClearHoverPreview();
        };
        _portrait3DStyleStrip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _portrait3DStyleRects.Length; i++)
            {
                if (!_portrait3DStyleRects[i].Contains(e.Location)) continue;
                var picked = AnimePortrait3DEngine.Styles[i];
                ClearHoverPreview();
                PushUndoSnapshot();
                if (!_recipe.IsAnimePortrait)
                    _recipe = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0], _recipe);
                _recipe.Portrait3DStyle = picked.Style;
                if ((_recipe.Portrait3DDepth ?? 88) < 20) _recipe.Portrait3DDepth = 88;
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxAndName();
                _portrait3DStyleStrip.Invalidate();
                RefreshPortraitGallerySelections();
                RefreshPortraitAdjustControls();
                SetCodeStatus($"★ 已切换为「{picked.Label}」：{picked.ShortDesc}", isError: false);
                return;
            }
        };

        // Row 3 (y = 78): 4 compact crisp ClearType sliders (3D立体度 / 画面缩放 / 左右偏移 / 上下偏移)
        int slGap = S(5), slW = (aw - slGap * 3) / 4;
        _portrait3DDepthSlider = new UiFineSlider("3D立体度", 0, 100, 90, "%",
            () => _recipe.Portrait3DDepth ?? 90,
            (v, fin) => MutatePortraitFraming(r => r.Portrait3DDepth = v, fin),
            () => Palette, () => CornerStyle, DeviceDpi)
        { Bounds = new Rectangle(ap, S(78), slW, S(32)) };

        _portraitZoomSlider = new UiFineSlider("缩放", 80, 180, 100, "%",
            () => _recipe.PortraitZoom ?? 100,
            (v, fin) => MutatePortraitFraming(r => r.PortraitZoom = v, fin),
            () => Palette, () => CornerStyle, DeviceDpi)
        { Bounds = new Rectangle(ap + slW + slGap, S(78), slW, S(32)) };

        _portraitOffXSlider = new UiFineSlider("左右", -45, 45, 0, "%",
            () => _recipe.PortraitOffsetX ?? 0,
            (v, fin) => MutatePortraitFraming(r => r.PortraitOffsetX = v, fin),
            () => Palette, () => CornerStyle, DeviceDpi)
        { Bounds = new Rectangle(ap + (slW + slGap) * 2, S(78), slW, S(32)) };

        _portraitOffYSlider = new UiFineSlider("上下", -45, 45, 0, "%",
            () => _recipe.PortraitOffsetY ?? 0,
            (v, fin) => MutatePortraitFraming(r => r.PortraitOffsetY = v, fin),
            () => Palette, () => CornerStyle, DeviceDpi)
        { Bounds = new Rectangle(ap + (slW + slGap) * 3, S(78), aw - (slW + slGap) * 3, S(32)) };

        _portraitShowChipCheck = new CheckBox
        {
            Text = "底部%",
            Checked = _recipe.ShowQuotaChip,
            AutoSize = true,
            Font = UiPaintCache.PixelFont(11.5, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            BackColor = Palette.CardBackground,
            Location = new Point(w - S(138), S(2))
        };
        _portraitShowChipCheck.CheckedChanged += (_, _) =>
        {
            if (_syncingInputs) return;
            PushUndoSnapshot();
            _recipe.ShowQuotaChip = _portraitShowChipCheck.Checked;
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxOnly();
        };

        _portraitResetCropBtn = MakeFlatButton("重置3D");
        _portraitResetCropBtn.Bounds = new Rectangle(w - S(68), S(2), S(60), S(20));
        _portraitResetCropBtn.Font = UiPaintCache.PixelFont(11.2, false, DeviceDpi);
        _portraitResetCropBtn.Click += (_, _) => ResetPortraitFraming();

        // Row 4 (y = 113): Quick Ring styles + Halo/Ring color swatches
        _portraitRingStrip = new UiCanvasPanel
        {
            Bounds = new Rectangle(ap, S(113), aw, S(40)),
            Cursor = Cursors.Hand,
            BackColor = Palette.CardBackground
        };
        _portraitRingPillRects = new Rectangle[PortraitQuickRings.Length];
        _portraitRingDotRects = new Rectangle[PortraitRingSwatches.Length];
        _portraitRingStrip.Paint += (_, e) => PaintPortraitRingStrip(e.Graphics, _portraitRingStrip.ClientRectangle);
        _portraitRingStrip.MouseMove += (_, e) =>
        {
            int hit = -1;
            for (int i = 0; i < _portraitRingPillRects.Length; i++)
                if (_portraitRingPillRects[i].Contains(e.Location)) { hit = i; break; }
            if (hit != _hoveredPortraitRingIdx)
            {
                _hoveredPortraitRingIdx = hit;
                _portraitRingStrip.Invalidate();
                if (hit >= 0)
                {
                    var preview = _recipe.Clone();
                    preview.RingStyle = PortraitQuickRings[hit].Style;
                    SetHoverPreview(preview, PortraitQuickRings[hit].Label);
                }
                else
                {
                    ClearHoverPreview();
                }
            }
        };
        _portraitRingStrip.MouseLeave += (_, _) =>
        {
            if (_hoveredPortraitRingIdx != -1) { _hoveredPortraitRingIdx = -1; _portraitRingStrip.Invalidate(); }
            ClearHoverPreview();
        };
        _portraitRingStrip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _portraitRingPillRects.Length; i++)
            {
                if (_portraitRingPillRects[i].Contains(e.Location))
                {
                    ClearHoverPreview();
                    PushUndoSnapshot();
                    _recipe.RingStyle = PortraitQuickRings[i].Style;
                    ApplyRecipeMutation(commitImmediately: true);
                    SyncCodeBoxOnly();
                    _portraitRingStrip.Invalidate();
                    return;
                }
            }
            for (int i = 0; i < _portraitRingDotRects.Length; i++)
            {
                if (_portraitRingDotRects[i].Contains(e.Location))
                {
                    ClearHoverPreview();
                    PushUndoSnapshot();
                    _recipe.RingHex = PortraitRingSwatches[i];
                    ApplyRecipeMutation(commitImmediately: true);
                    SyncCodeBoxOnly();
                    _portraitRingStrip.Invalidate();
                    return;
                }
            }
        };

        _portraitAdjustBar.Controls.AddRange([
            _portrait3DStyleStrip, _portrait3DDepthSlider, _portraitZoomSlider, _portraitOffXSlider, _portraitOffYSlider,
            _portraitShowChipCheck, _portraitResetCropBtn, _portraitRingStrip
        ]);
        Controls.Add(_portraitAdjustBar);

        RebuildPortraitGallery();
    }

    private void MutatePortraitFraming(Action<AvatarRecipe> mutator, bool final)
    {
        if (!_sliderUndoCaptured)
        {
            PushUndoSnapshot();
            _sliderUndoCaptured = true;
        }
        if (!_recipe.IsAnimePortrait)
        {
            _recipe = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0], _recipe);
        }
        mutator(_recipe);
        ApplyRecipeMutation(commitImmediately: final);
        if (final)
        {
            _sliderUndoCaptured = false;
            SyncCodeBoxAndName();
            RefreshPortraitGallerySelections();
        }
    }

    private void ResetPortraitFraming()
    {
        if (!_recipe.IsAnimePortrait) return;
        PushUndoSnapshot();
        _recipe.PortraitZoom = 100;
        _recipe.PortraitOffsetX = 0;
        _recipe.PortraitOffsetY = 0;
        _recipe.Portrait3DDepth = 90;
        _recipe.Portrait3DStyle = AvatarPortrait3DStyle.NakedEyeHalo3D;
        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxOnly();
        RefreshPortraitGallerySelections();
        RefreshPortraitAdjustControls();
        SetCodeStatus("已重置 3D 立体度与构图参数（裸眼 3D 功德神环 · 90%）", isError: false);
    }

    private void PaintPortrait3DStyleStrip(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.CardBackground);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var styles = AnimePortrait3DEngine.Styles;
        var current = _recipe.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D;

        // Row 1 (full-width hero flagship): ❖ 裸眼 3D · 背后功德神环（主推）
        int row1H = S(24);
        int rowGap = S(4);
        int row2Y = row1H + rowGap;
        int row2H = Math.Max(S(20), rect.Height - row2Y - 1);

        if (styles.Length > 0)
        {
            var heroR = new Rectangle(0, 0, rect.Width - 1, row1H);
            _portrait3DStyleRects[0] = heroR;
            bool sel = styles[0].Style == current;
            bool hov = _hoveredPortrait3DStyleIdx == 0;
            var bg = sel ? Palette.AccentAntigravity : (hov ? Palette.GetSoftTint(Palette.AccentAntigravity) : Palette.Surface);
            var bd = sel ? Palette.AccentAntigravity : UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, hov ? 0.85f : 0.48f);
            UiPaintCache.DrawRounded(g, heroR, bg, bd, S(8), sel ? 1.4f : 1.15f);
            var heroLabel = "❖ 裸眼 3D · 背后功德神环（主推 · 2.5D 景深视差 + 双层悬浮光环额度）";
            UiTypography.DrawCrispText(g, heroLabel, UiPaintCache.PixelFont(12.0, true, DeviceDpi), heroR,
                sel ? Color.White : Palette.AccentAntigravity, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        // Row 2: 4 preserved classic 3D orb styles side-by-side
        int classicCount = Math.Max(0, styles.Length - 1);
        if (classicCount > 0)
        {
            int gap = S(5);
            int cellW = (rect.Width - gap * (classicCount - 1)) / classicCount;
            for (int c = 0; c < classicCount; c++)
            {
                int i = c + 1;
                var r = new Rectangle(c * (cellW + gap), row2Y, c == classicCount - 1 ? rect.Width - 1 - c * (cellW + gap) : cellW, row2H);
                _portrait3DStyleRects[i] = r;
                bool sel = styles[i].Style == current;
                bool hov = i == _hoveredPortrait3DStyleIdx;
                var bg = sel ? Palette.AccentAntigravity : (hov ? Palette.CardHover : Palette.Surface);
                var bd = sel ? Palette.AccentAntigravity : (hov ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.55f) : Palette.Border);
                UiPaintCache.DrawRounded(g, r, bg, bd, S(7));
                UiTypography.DrawCrispText(g, styles[i].Label, UiPaintCache.ExactPixelFont(11.5, sel || hov, DeviceDpi), r,
                    sel ? Color.White : Palette.TextPrimary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
    }

    private void PaintPortraitCategoryStrip(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var cats = AnimePortraitLibrary.Categories;
        bool hasOnlineTab = _onlineSearchResults.Count > 0 || _showingOnlineResults;
        int total = cats.Length + (hasOnlineTab ? 1 : 0);
        int gap = S(5);
        int cellW = (rect.Width - gap * (total - 1)) / total;

        for (int i = 0; i < total; i++)
        {
            var r = new Rectangle(i * (cellW + gap), 0, i == total - 1 ? rect.Width - 1 - i * (cellW + gap) : cellW, rect.Height - 1);
            _portraitCatRects[i] = r;
            bool sel = i == cats.Length ? _showingOnlineResults : (!_showingOnlineResults && cats[i].Category == _selectedPortraitCategory);
            bool hov = i == _hoveredPortraitCatIdx;
            var label = i == cats.Length ? $"全网结果({_onlineSearchResults.Count})" : cats[i].Label;
            var bg = sel ? Palette.AccentAntigravity : (hov ? Palette.CardHover : Palette.CardBackground);
            var bd = sel ? Palette.AccentAntigravity : (hov ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.5f) : Palette.Border);
            UiPaintCache.DrawRounded(g, r, bg, bd, Math.Min(S(12), r.Height / 2));
            UiTypography.DrawCrispText(g, label, UiPaintCache.PixelFont(11.8, sel || hov, DeviceDpi), r,
                sel ? Color.White : Palette.TextPrimary, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private void PaintPortraitAdjustBarBg(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), Palette.CardBackground, Palette.Border, CardR);
        UiTypography.DrawCrispText(g, "★ 裸眼 3D / 4D 模式与景深微调（悬停实时预览 · 鼠标 3D 视差）", UiPaintCache.PixelFont(11.8, true, DeviceDpi),
            new Rectangle(S(10), S(3), rect.Width - S(156), S(18)), Palette.TextPrimary, Palette.CardBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintPortraitRingStrip(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.CardBackground);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        int count = PortraitQuickRings.Length;
        int gap = S(4);
        int pillH = S(20);
        int pillW = (rect.Width - gap * (count - 1)) / count;
        for (int i = 0; i < count; i++)
        {
            var pr = new Rectangle(i * (pillW + gap), 0, i == count - 1 ? rect.Width - 1 - i * (pillW + gap) : pillW, pillH);
            _portraitRingPillRects[i] = pr;
            bool sel = _recipe.RingStyle == PortraitQuickRings[i].Style;
            bool hov = i == _hoveredPortraitRingIdx;
            var bg = sel ? Palette.AccentAntigravity : (hov ? Palette.CardHover : Palette.Surface);
            var bd = sel ? Palette.AccentAntigravity : Palette.Border;
            UiPaintCache.DrawRounded(g, pr, bg, bd, S(7));
            UiTypography.DrawCrispText(g, PortraitQuickRings[i].Label, UiPaintCache.ExactPixelFont(11.2, sel || hov, DeviceDpi), pr,
                sel ? Color.White : Palette.TextPrimary, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        int dotY = S(23);
        UiTypography.DrawCrispText(g, "光环配色", UiPaintCache.ExactPixelFont(11.5, false, DeviceDpi),
            new Rectangle(0, dotY, S(56), S(17)), Palette.TextSecondary, Palette.CardBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        int dotD = S(14), dotGap = S(8), startX = S(60);
        for (int i = 0; i < PortraitRingSwatches.Length; i++)
        {
            var dr = new Rectangle(startX + i * (dotD + dotGap), dotY + S(1), dotD, dotD);
            _portraitRingDotRects[i] = dr;
            var col = SwitcherPalette.TryParseHexColor(PortraitRingSwatches[i], out var c) ? c : Palette.AccentAntigravity;
            bool sel = string.Equals(_recipe.RingHex, PortraitRingSwatches[i], StringComparison.OrdinalIgnoreCase);
            g.FillEllipse(UiPaintCache.Brush(col), dr);
            if (sel)
                g.DrawEllipse(UiPaintCache.Pen(Palette.TextPrimary, 1.8f), Rectangle.Inflate(dr, 1, 1));
            else
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(65, Palette.Border), 1f), dr);
        }

        var hintX = startX + PortraitRingSwatches.Length * (dotD + dotGap) + S(8);
        if (rect.Width - hintX > S(90))
        {
            UiTypography.DrawCrispText(g, "全 56 款官方原画 + 背后神环 3D 化", UiPaintCache.ExactPixelFont(11.2, false, DeviceDpi),
                new Rectangle(hintX, dotY, rect.Width - hintX, S(17)), Palette.TextSecondary, Palette.CardBackground,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private void RebuildPortraitGallery()
    {
        if (_rightPortraitScroll is null) return;
        _rightPortraitScroll.SuspendLayout();
        ClearHoverPreview();
        _portraitCards.Clear();
        _portraitGalleryHeaderLabel = null;
        while (_rightPortraitScroll.Controls.Count > 0)
        {
            var c = _rightPortraitScroll.Controls[0];
            _rightPortraitScroll.Controls.RemoveAt(0);
            c.Dispose();
        }
        _rightPortraitScroll.AutoScrollPosition = Point.Empty;

        int scrollReserve = S(18);
        int w = Math.Max(S(260), _rightPortraitScroll.Width - scrollReserve);
        int y = S(2);

        if (_showingOnlineResults)
            y = BuildOnlinePortraitResultsView(w, y);
        else
            y = BuildBuiltinPortraitGalleryView(w, y);

        _rightPortraitScroll.Controls.Add(new Panel { Bounds = new Rectangle(0, y, 1, S(10)), BackColor = Color.Transparent });
        _rightPortraitScroll.ResumeLayout(true);
    }

    private int BuildBuiltinPortraitGalleryView(int w, int y)
    {
        var entries = AnimePortraitLibrary.FilterBuiltins(_selectedPortraitCategory, _portraitSearchQuery);
        var active3DLabel = AnimePortrait3DEngine.Styles.FirstOrDefault(s => s.Style == (_recipe.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D)).Label ?? "❖ 裸眼 3D · 功德神环";
        var headerText = entries.Count == AnimePortraitLibrary.BuiltinEntries.Count
            ? $"3D 动漫真人官方图鉴（{entries.Count} 位 · 当前：{active3DLabel} · 悬停实时 3D 互动）"
            : $"匹配 {entries.Count} / {AnimePortraitLibrary.BuiltinEntries.Count} 位 3D 动漫真人（点右侧「全网搜图」可查任意角色）";

        var hdr = new Label
        {
            Text = headerText,
            Font = UiPaintCache.PixelFont(12.0, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(0, y)
        };
        _portraitGalleryHeaderLabel = hdr;
        _rightPortraitScroll.Controls.Add(hdr);
        y += S(23);

        if (entries.Count == 0)
        {
            var emptyLbl = new Label
            {
                Text = $"内置图鉴暂无「{_portraitSearchQuery}」，点击上方「◎ 全网搜图」即可实时获取官方原画并自动生成裸眼 3D 神环！",
                Font = UiPaintCache.PixelFont(11.8, false, DeviceDpi),
                ForeColor = Palette.TextSecondary,
                Bounds = new Rectangle(0, y, w, S(36))
            };
            _rightPortraitScroll.Controls.Add(emptyLbl);
            return y + S(44);
        }

        int cols = 4, gap = S(8);
        int cw = (w - gap * (cols - 1)) / cols;
        int ch = S(132);

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            int row = i / cols, col = i % cols;
            var hovered = false;
            float cardTiltX = 0f, cardTiltY = 0f;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(col * (cw + gap), y + row * (ch + gap), cw, ch),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };

            AvatarRecipe BuildLiveCardRecipe()
            {
                var r = AnimePortraitLibrary.CreateRecipeFromBuiltin(entry);
                r.Portrait3DStyle = _recipe.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D;
                r.Portrait3DDepth = _recipe.Portrait3DDepth ?? 90;
                return r;
            }

            card.MouseEnter += (_, _) =>
            {
                hovered = true;
                card.Invalidate();
                SetHoverPreview(BuildLiveCardRecipe(), $"{entry.Name} · {entry.Series}");
            };
            card.MouseMove += (_, e) =>
            {
                cardTiltX = Math.Clamp((e.X - card.Width / 2f) / MathF.Max(1f, card.Width * 0.45f), -1f, 1f);
                cardTiltY = Math.Clamp((e.Y - S(48)) / MathF.Max(1f, S(46)), -1f, 1f);
                _stageTargetTiltX = cardTiltX * 0.85f;
                _stageTargetTiltY = cardTiltY * 0.85f;
                RequestStudioMotion();
                card.Invalidate();
            };
            card.MouseLeave += (_, _) =>
            {
                hovered = false;
                cardTiltX = 0f;
                cardTiltY = 0f;
                _stageTargetTiltX = 0f;
                _stageTargetTiltY = 0f;
                RequestStudioMotion();
                card.Invalidate();
                ClearHoverPreview();
            };
            card.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Palette.Surface);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var sel = _settings.OrbMascot == OrbMascotKind.CustomAvatar
                    && string.Equals(_recipe.PortraitId, AnimePortraitLibrary.BuiltinPrefix + entry.Id, StringComparison.OrdinalIgnoreCase);
                var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (hovered ? Palette.CardHover : Palette.CardBackground);
                var bd = sel ? Palette.AccentAntigravity : (hovered ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.55f) : Palette.Border);
                UiPaintCache.DrawRounded(g, new Rectangle(0, 0, card.Width - 1, card.Height - 1), bg, bd, CardR, sel ? 1.8f : 1f);

                var cardRecipe = BuildLiveCardRecipe();
                var orbD = S(68);
                var orbRect = new RectangleF((card.Width - orbD) / 2f, S(16), orbD, orbD);
                AvatarRenderer.PaintAvatarOrb(g, orbRect, cardRecipe, 86, "", Palette.AccentAntigravity, Palette,
                    healthy: true, busy: false, hovered: sel || hovered, dpi: DeviceDpi, hoverT: hovered ? 0.85f : 0f,
                    showOuterRing: true, appDataRoot: _appDataOverride, preferPortraitThumb: true,
                    tiltX: cardTiltX, tiltY: cardTiltY);

                UiTypography.DrawCrispText(g, entry.Name, UiPaintCache.PixelFont(12.0, sel || hovered, DeviceDpi),
                    new Rectangle(S(4), card.Height - S(38), card.Width - S(8), S(18)),
                    sel ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                UiTypography.DrawCrispText(g, entry.Series, UiPaintCache.ExactPixelFont(11.2, false, DeviceDpi),
                    new Rectangle(S(4), card.Height - S(20), card.Width - S(8), S(16)),
                    Palette.TextSecondary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            };
            card.Click += (_, _) =>
            {
                ClearHoverPreview();
                PushUndoSnapshot();
                _recipe = AnimePortraitLibrary.CreateRecipeFromBuiltin(entry, _recipe);
                ApplyBundledThemeFromRecipe(_recipe);
                ApplyRecipeMutation(commitImmediately: true);
                SyncCodeBoxAndName();
                RefreshPortraitGallerySelections();
                RefreshPortraitAdjustControls();
                SetCodeStatus($"✓ 已切换 3D 动漫真人「{entry.Name}」（{entry.Series}）", isError: false);
            };
            _portraitCards.Add(card);
            _rightPortraitScroll.Controls.Add(card);
        }

        int rows = (entries.Count + cols - 1) / cols;
        return y + rows * (ch + gap) + S(8);
    }

    private int BuildOnlinePortraitResultsView(int w, int y)
    {
        var status = _onlineSearching
            ? $"正在全网搜索「{_portraitSearchQuery}」官方动漫原画（Bangumi + AniList）…"
            : (string.IsNullOrWhiteSpace(_onlineSearchStatus)
                ? $"全网搜索结果（共 {_onlineSearchResults.Count} 位 · 点击立即自动生成 3D 立体球）"
                : _onlineSearchStatus);

        var backBtn = MakeFlatButton("← 返回内置 56 款");
        backBtn.Bounds = new Rectangle(w - S(114), y - S(2), S(114), S(24));
        backBtn.Font = UiPaintCache.PixelFont(9.8, true, DeviceDpi);
        backBtn.Click += (_, _) =>
        {
            _showingOnlineResults = false;
            _portraitCatStrip.Invalidate();
            RebuildPortraitGallery();
        };
        _rightPortraitScroll.Controls.Add(backBtn);

        var hdr = new Label
        {
            Text = status,
            Font = UiPaintCache.PixelFont(10.8, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            AutoEllipsis = true,
            Bounds = new Rectangle(0, y, w - S(122), S(22))
        };
        _rightPortraitScroll.Controls.Add(hdr);
        y += S(28);

        if (_onlineSearching || _onlineSearchResults.Count == 0)
        {
            var hint = new Label
            {
                Text = _onlineSearching
                    ? "正在从 Bangumi 与 AniList 动漫角色库并发检索高清原画，点击后自动生成 3D 立体球…"
                    : "未搜到匹配角色，试试输入更完整的角色中文名或英文名（如 绫波丽 / 鲁路修 / 坂田银时 / 喜多川海梦）。",
                Font = UiPaintCache.PixelFont(10.4, false, DeviceDpi),
                ForeColor = Palette.TextSecondary,
                Bounds = new Rectangle(0, y, w, S(36))
            };
            _rightPortraitScroll.Controls.Add(hint);
            return y + S(44);
        }

        int cols = 4, gap = S(8);
        int cw = (w - gap * (cols - 1)) / cols;
        int ch = S(126);

        for (int i = 0; i < _onlineSearchResults.Count; i++)
        {
            var item = _onlineSearchResults[i];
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
                var sel = _settings.OrbMascot == OrbMascotKind.CustomAvatar
                    && string.Equals(_recipe.PortraitUrl, item.ImageUrl, StringComparison.OrdinalIgnoreCase);
                var bg = sel ? Palette.GetSoftTint(Palette.AccentAntigravity) : (hovered ? Palette.CardHover : Palette.CardBackground);
                var bd = sel ? Palette.AccentAntigravity : (hovered ? UiMotion.LerpColor(Palette.Border, Palette.AccentAntigravity, 0.55f) : Palette.Border);
                UiPaintCache.DrawRounded(g, new Rectangle(0, 0, card.Width - 1, card.Height - 1), bg, bd, CardR, sel ? 1.8f : 1f);

                var orbD = S(72);
                var orbRect = new RectangleF((card.Width - orbD) / 2f, S(10), orbD, orbD);
                using (var cp = new GraphicsPath())
                {
                    cp.AddEllipse(orbRect);
                    var st = g.Save();
                    g.SetClip(cp);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    var drawn = AnimePortraitLibrary.DrawOnlinePreviewThumbLocked(
                        item.Key, item.ImageUrl,
                        bmp => g.DrawImage(bmp, orbRect),
                        () => { if (!IsDisposed && !card.IsDisposed && card.IsHandleCreated) BeginInvoke(() => { if (!card.IsDisposed) card.Invalidate(); }); });
                    if (!drawn)
                    {
                        var phBg = Palette.GetSoftTint(Palette.AccentAntigravity);
                        g.FillEllipse(UiPaintCache.Brush(phBg), orbRect);
                        UiTypography.DrawCrispText(g, "加载中", UiPaintCache.ExactPixelFont(11.2, false, DeviceDpi),
                            Rectangle.Round(orbRect), Palette.TextSecondary, phBg,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    }
                    else
                    {
                        // Mini 3D crystal dome specular cue on online preview cards
                        var domeR = new RectangleF(orbRect.X + orbRect.Width * 0.16f, orbRect.Y + orbRect.Height * 0.05f, orbRect.Width * 0.68f, orbRect.Height * 0.34f);
                        using var dg = new LinearGradientBrush(domeR, Color.FromArgb(115, Color.White), Color.FromArgb(0, Color.White), 90f);
                        g.FillEllipse(dg, domeR);
                    }
                    g.Restore(st);
                }
                g.DrawEllipse(UiPaintCache.Pen(sel ? Palette.AccentAntigravity : Palette.Border, sel ? 2.0f : 1.2f), orbRect);

                UiTypography.DrawCrispText(g, item.Name, UiPaintCache.PixelFont(12.0, sel || hovered, DeviceDpi),
                    new Rectangle(S(4), card.Height - S(38), card.Width - S(8), S(18)),
                    sel ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                UiTypography.DrawCrispText(g, $"{item.SourceTag} · {item.Series}", UiPaintCache.ExactPixelFont(11.0, false, DeviceDpi),
                    new Rectangle(S(4), card.Height - S(20), card.Width - S(8), S(16)),
                    Palette.TextSecondary, bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            };
            card.Click += async (_, _) => await ApplyOnlinePortraitSelectionAsync(item);
            _portraitCards.Add(card);
            _rightPortraitScroll.Controls.Add(card);
        }

        int rows = (_onlineSearchResults.Count + cols - 1) / cols;
        return y + rows * (ch + gap) + S(8);
    }

    private async Task TriggerOnlinePortraitSearchAsync()
    {
        var q = (_portraitSearchInput?.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q))
        {
            SetCodeStatus("请先输入想搜索的动漫角色名（如 绫波丽 / 鲁路修 / 喜多川海梦）", isError: true);
            _portraitSearchInput?.Focus();
            return;
        }

        _portraitSearchQuery = q;
        _onlineSearchCts?.Cancel();
        _onlineSearchCts?.Dispose();
        _onlineSearchCts = new CancellationTokenSource();
        var ct = _onlineSearchCts.Token;

        _showingOnlineResults = true;
        _onlineSearching = true;
        _onlineSearchResults = [];
        _onlineSearchStatus = string.Empty;
        _portraitCatStrip.Invalidate();
        RebuildPortraitGallery();
        SetCodeStatus($"正在全网检索「{q}」官方动漫角色原画…", isError: false);

        try
        {
            var found = await AnimePortraitLibrary.SearchOnlineCharactersAsync(q, ct);
            if (ct.IsCancellationRequested || IsDisposed) return;
            _onlineSearchResults = found;
            _onlineSearching = false;
            _onlineSearchStatus = found.Count > 0
                ? $"全网搜到 {found.Count} 位「{q}」官方原画（Bangumi + AniList）· 点击自动 3D 化"
                : $"未在全网搜到「{q}」相关角色";
            _portraitCatStrip.Invalidate();
            RebuildPortraitGallery();
            SetCodeStatus(found.Count > 0 ? $"✓ 已从全网找到 {found.Count} 个官方动漫角色，点击自动生成 3D 立体球！" : $"未搜到「{q}」，换个角色名试试", isError: found.Count == 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _onlineSearching = false;
            _onlineSearchStatus = $"全网搜索失败：{ex.Message}";
            RebuildPortraitGallery();
            SetCodeStatus($"全网搜索失败：{ex.Message}", isError: true);
        }
    }

    private async Task ApplyOnlinePortraitSelectionAsync(OnlineAnimeCharacter item)
    {
        SetCodeStatus($"正在下载并生成 3D 立体模型「{item.Name}」…", isError: false);
        try
        {
            var portraitId = await AnimePortraitLibrary.DownloadAndCacheWebPortraitAsync(item.ImageUrl, _appDataOverride);
            if (IsDisposed) return;
            PushUndoSnapshot();
            _recipe = AnimePortraitLibrary.CreateRecipeFromOnline(item, portraitId, _recipe);
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxAndName();
            RefreshPortraitGallerySelections();
            RefreshPortraitAdjustControls();
            SetCodeStatus($"✓ 已将「{item.Name}」转为 3D 立体动漫真人并应用到悬浮球！", isError: false);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            SetCodeStatus($"下载角色原画失败：{ex.Message}", isError: true);
        }
    }

    private void ImportLocalPortraitFromDialog()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择本地动漫角色图片（自动生成 3D 立体悬浮球头像）",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|所有文件 (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var portraitId = AnimePortraitLibrary.ImportLocalImage(ofd.FileName, _appDataOverride);
            PushUndoSnapshot();
            _recipe.Name = Path.GetFileNameWithoutExtension(ofd.FileName);
            _recipe.PortraitId = portraitId;
            _recipe.PortraitUrl = null;
            _recipe.PortraitSeries = "本地导入";
            _recipe.PortraitZoom = 100;
            _recipe.PortraitOffsetX = 0;
            _recipe.PortraitOffsetY = 0;
            _recipe.Portrait3DStyle ??= AvatarPortrait3DStyle.NakedEyeHalo3D;
            _recipe.Portrait3DDepth ??= 90;
            _recipe.ShowQuotaChip = true;
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxAndName();
            RefreshPortraitGallerySelections();
            RefreshPortraitAdjustControls();
            SetCodeStatus($"✓ 已将本地图片「{_recipe.Name}」升级为 3D 立体动漫球！", isError: false);
        }
        catch (Exception ex)
        {
            SetCodeStatus($"导入图片失败：{ex.Message}", isError: true);
        }
    }

    private void RefreshPortraitGallerySelections()
    {
        if (_portraitGalleryHeaderLabel is not null && !_portraitGalleryHeaderLabel.IsDisposed && !_showingOnlineResults)
        {
            var entries = AnimePortraitLibrary.FilterBuiltins(_selectedPortraitCategory, _portraitSearchQuery);
            var active3DLabel = AnimePortrait3DEngine.Styles.FirstOrDefault(s => s.Style == (_recipe.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D)).Label ?? "❖ 裸眼 3D · 功德神环";
            _portraitGalleryHeaderLabel.Text = entries.Count == AnimePortraitLibrary.BuiltinEntries.Count
                ? $"3D 动漫真人官方图鉴（{entries.Count} 位 · 当前：{active3DLabel} · 悬停实时 3D 互动）"
                : $"匹配 {entries.Count} / {AnimePortraitLibrary.BuiltinEntries.Count} 位 3D 动漫真人 · 当前：{active3DLabel}";
            _portraitGalleryHeaderLabel.ForeColor = Palette.TextPrimary;
        }
        foreach (var card in _portraitCards)
        {
            if (!card.IsDisposed)
            {
                card.BackColor = Palette.Surface;
                card.Invalidate();
            }
        }
    }

    private void RefreshPortraitAdjustControls()
    {
        if (_portraitAdjustBar is null) return;
        _portrait3DStyleStrip?.Invalidate();
        _portrait3DDepthSlider?.Invalidate();
        _portraitZoomSlider?.Invalidate();
        _portraitOffXSlider?.Invalidate();
        _portraitOffYSlider?.Invalidate();
        _portraitRingStrip?.Invalidate();
        _portraitAdjustBar.Invalidate();
        if (_portraitShowChipCheck is not null)
        {
            _syncingInputs = true;
            try { _portraitShowChipCheck.Checked = _recipe.ShowQuotaChip; }
            finally { _syncingInputs = false; }
        }
    }

    private void RefreshPortraitPaneTheme()
    {
        if (_portraitTopBar is null) return;
        _portraitTopBar.BackColor = Palette.Surface;
        if (_portraitSearchWrap is not null) { _portraitSearchWrap.BackColor = Palette.Surface; _portraitSearchWrap.Invalidate(); }
        if (_portraitSearchInput is not null) { _portraitSearchInput.BackColor = Palette.CardBackground; _portraitSearchInput.ForeColor = Palette.TextPrimary; }
        if (_portraitSearchClearBtn is not null) { _portraitSearchClearBtn.BackColor = Palette.CardBackground; _portraitSearchClearBtn.ForeColor = Palette.TextSecondary; }
        StyleToggleButton(_portraitOnlineSearchBtn, true);
        StyleToggleButton(_portraitImportLocalBtn, false);
        StyleToggleButton(_portraitResetCropBtn, false);
        if (_portraitCatStrip is not null) { _portraitCatStrip.BackColor = Palette.Surface; _portraitCatStrip.Invalidate(); }
        if (_rightPortraitScroll is not null) _rightPortraitScroll.BackColor = Palette.Surface;
        if (_portraitAdjustBar is not null) { _portraitAdjustBar.BackColor = Palette.Surface; _portraitAdjustBar.Invalidate(); }
        if (_portrait3DStyleStrip is not null) { _portrait3DStyleStrip.BackColor = Palette.CardBackground; _portrait3DStyleStrip.Invalidate(); }
        if (_portraitRingStrip is not null) { _portraitRingStrip.BackColor = Palette.CardBackground; _portraitRingStrip.Invalidate(); }
        if (_portraitShowChipCheck is not null) { _portraitShowChipCheck.BackColor = Palette.CardBackground; _portraitShowChipCheck.ForeColor = Palette.TextSecondary; }
        RefreshPortraitAdjustControls();
        RefreshPortraitGallerySelections();
    }

    internal static IReadOnlyList<AnimePortraitEntry> FilterAnimePortraits(AnimePortraitCategory category, string? query) =>
        AnimePortraitLibrary.FilterBuiltins(category, query);
}
