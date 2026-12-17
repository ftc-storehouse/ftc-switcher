using System.Drawing.Drawing2D;

namespace FtcSwitcher;

internal sealed partial class StyleStudioForm
{
    private Panel _communityTopBar = null!;
    private ScrollStagePanel _rightCommunityScroll = null!;
    private UiCanvasPanel _communityCatStrip = null!;
    private ModernRoundedButton _communitySyncBtn = null!;
    private ModernRoundedButton _communitySubmitBtn = null!;
    private Label _communityStatusLbl = null!;
    private CommunityLookCategory _selectedCommunityCategory = CommunityLookCategory.All;
    private int _hoveredCommunityCatIdx = -1;
    private Rectangle[] _communityCatRects = [];
    private string? _appliedCommunityLookId;
    private bool _communityAutoSynced;
    private readonly List<UiCanvasPanel> _communityCards = [];

    private void BuildRightCommunityPane(int x, int y, int w, int h)
    {
        int topH = S(66);
        _communityTopBar = new Panel
        {
            Bounds = new Rectangle(x, y, w, topH),
            BackColor = Palette.Surface
        };

        int btnH = S(26), submitW = S(104), syncW = S(86);
        _communitySubmitBtn = MakeFlatButton("✦ 复制投稿码");
        _communitySubmitBtn.Bounds = new Rectangle(w - submitW, S(2), submitW, btnH);
        _communitySubmitBtn.Font = UiPaintCache.PixelFont(11.4, true, DeviceDpi);
        _communitySubmitBtn.Click += (_, _) => CopyCommunitySubmissionSnippet();

        _communitySyncBtn = MakeFlatButton("↻ 同步社区");
        _communitySyncBtn.Bounds = new Rectangle(_communitySubmitBtn.Left - syncW - S(6), S(2), syncW, btnH);
        _communitySyncBtn.Font = UiPaintCache.PixelFont(11.4, false, DeviceDpi);
        _communitySyncBtn.Click += (_, _) => _ = SyncCommunityLooksAsync(userInitiated: true);

        _communityStatusLbl = new Label
        {
            Text = $"❖ 社区精选广场 · 内置 {CommunityLooksCatalog.BuiltinEntries.Count} 套高颜值整套皮肤（一键抄作业）",
            Font = UiPaintCache.PixelFont(12.2, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            BackColor = Palette.Surface,
            UseMnemonic = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(0, S(2), Math.Max(S(160), _communitySyncBtn.Left - S(8)), btnH)
        };

        _communityCatStrip = new UiCanvasPanel
        {
            Bounds = new Rectangle(0, S(34), w, S(28)),
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface
        };
        _communityCatStrip.Paint += (_, e) => PaintCommunityCategoryStrip(e.Graphics, _communityCatStrip.ClientRectangle);
        _communityCatStrip.MouseMove += (_, e) =>
        {
            var idx = HitTestCommunityCat(e.Location);
            if (idx != _hoveredCommunityCatIdx) { _hoveredCommunityCatIdx = idx; _communityCatStrip.Invalidate(); }
        };
        _communityCatStrip.MouseLeave += (_, _) =>
        {
            if (_hoveredCommunityCatIdx != -1) { _hoveredCommunityCatIdx = -1; _communityCatStrip.Invalidate(); }
        };
        _communityCatStrip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var idx = HitTestCommunityCat(e.Location);
            if (idx >= 0 && idx < CommunityLooksCatalog.Categories.Length)
            {
                var cat = CommunityLooksCatalog.Categories[idx].Category;
                if (_selectedCommunityCategory != cat)
                {
                    _selectedCommunityCategory = cat;
                    _communityCatStrip.Invalidate();
                    RebuildCommunityGrid();
                }
            }
        };

        _communityTopBar.Controls.AddRange([_communityStatusLbl, _communitySyncBtn, _communitySubmitBtn, _communityCatStrip]);
        Controls.Add(_communityTopBar);

        _rightCommunityScroll = new ScrollStagePanel
        {
            Bounds = new Rectangle(x, y + topH + S(4), w, Math.Max(S(180), h - topH - S(4))),
            AutoScroll = true,
            BackColor = Palette.Surface
        };
        Controls.Add(_rightCommunityScroll);
    }

    private void OnEnterCommunityTab()
    {
        if (_communityCards.Count == 0) RebuildCommunityGrid();
        else RefreshCommunityPaneTheme();

        if (!_communityAutoSynced)
        {
            _communityAutoSynced = true;
            _ = SyncCommunityLooksAsync(userInitiated: false);
        }
    }

    private async Task SyncCommunityLooksAsync(bool userInitiated)
    {
        if (_communitySyncBtn is not null && userInitiated)
        {
            _communitySyncBtn.Enabled = false;
            _communityStatusLbl.Text = "正在静默拉取社区最新搭配列表…";
        }

        try
        {
            var (ok, count, msg) = await CommunityLooksCatalog.TryRefreshRemoteAsync(_appDataOverride);
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (_communitySyncBtn is not null) _communitySyncBtn.Enabled = true;
                if (userInitiated || count > 0)
                {
                    _communityStatusLbl.Text = msg;
                    if (ok && count > 0) RebuildCommunityGrid();
                }
                else
                {
                    _communityStatusLbl.Text = $"❖ 社区精选广场 · 共 {CommunityLooksCatalog.GetEntries(CommunityLookCategory.All, _appDataOverride).Count} 套整套搭配（悬停预览 · 一键抄作业）";
                }
            });
        }
        catch
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => { if (_communitySyncBtn is not null) _communitySyncBtn.Enabled = true; });
        }
    }

    private void CopyCommunitySubmissionSnippet()
    {
        try
        {
            var snippet = CommunityLooksCatalog.BuildSubmissionJsonSnippet(_recipe, _settings);
            Clipboard.SetText(snippet);
            SetCodeStatus("✓ 已复制你的社区投稿 JSON（含当前 3D 头像 + 主题 + 圆角），可直接提交 PR / Issue 分享！", isError: false);
            _communityStatusLbl.Text = "✓ 已复制你的搭配投稿码到剪贴板，欢迎分享给社区！";
        }
        catch (Exception ex)
        {
            SetCodeStatus($"复制投稿码失败：{ex.Message}", isError: true);
        }
    }

    private void RebuildCommunityGrid()
    {
        if (_rightCommunityScroll is null) return;
        _rightCommunityScroll.SuspendLayout();
        try
        {
            while (_rightCommunityScroll.Controls.Count > 0)
            {
                var c = _rightCommunityScroll.Controls[0];
                _rightCommunityScroll.Controls.RemoveAt(0);
                c.Dispose();
            }
            _communityCards.Clear();
            _rightCommunityScroll.AutoScrollPosition = Point.Empty;

            var entries = CommunityLooksCatalog.GetEntries(_selectedCommunityCategory, _appDataOverride);
            int innerW = _rightCommunityScroll.ClientSize.Width - S(20);
            if (innerW < S(420)) innerW = S(580);
            int cols = 2, gap = S(10);
            int cardW = (innerW - (cols - 1) * gap) / cols;
            int cardH = S(98);

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var col = i % cols;
                var row = i / cols;
                var card = CreateCommunityLookCard(entry, new Rectangle(col * (cardW + gap), row * (cardH + gap), cardW, cardH));
                _communityCards.Add(card);
                _rightCommunityScroll.Controls.Add(card);
            }

            // Bottom spacing
            var rows = (entries.Count + cols - 1) / cols;
            var spacer = new Panel { Bounds = new Rectangle(0, rows * (cardH + gap) + S(6), 10, S(8)), BackColor = Palette.Surface };
            _rightCommunityScroll.Controls.Add(spacer);
        }
        finally
        {
            _rightCommunityScroll.ResumeLayout(true);
        }
    }

    private UiCanvasPanel CreateCommunityLookCard(CommunityLookEntry entry, Rectangle bounds)
    {
        entry.TryResolveRecipe(out var previewRecipe);
        var previewPal = CommunityLooksCatalog.ResolvePreviewPalette(entry);
        var card = new UiCanvasPanel
        {
            Bounds = bounds,
            Cursor = Cursors.Hand,
            BackColor = Palette.Surface,
            Tag = entry.Id
        };
        bool hovered = false;

        card.Paint += (_, e) => PaintCommunityLookCard(e.Graphics, card.ClientRectangle, entry, previewRecipe, previewPal, hovered);
        card.MouseEnter += (_, _) =>
        {
            hovered = true;
            card.Invalidate();
            SetHoverPreview(previewRecipe, $"社区精选 · {entry.Title}");
        };
        card.MouseLeave += (_, _) =>
        {
            hovered = false;
            card.Invalidate();
            ClearHoverPreview();
        };
        card.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            ApplyCommunityLook(entry);
        };
        return card;
    }

    private void ApplyCommunityLook(CommunityLookEntry entry)
    {
        if (!entry.TryResolveRecipe(out var decoded)) return;
        PushUndoSnapshot();
        ClearHoverPreview();
        _appliedCommunityLookId = entry.Id;
        _recipe = decoded.Clone();
        ApplyBundledThemeFromRecipe(_recipe);
        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxAndName();
        RefreshAvatarEditorSelections();
        RefreshPortraitGallerySelections();
        RefreshPortraitAdjustControls();
        foreach (var c in _communityCards) c.Invalidate();
        SetCodeStatus($"✓ 已一键抄作业「{entry.Title}」（整套 3D 形象 + {CommunityLooksCatalog.ResolveThemeDisplayName(entry.ThemePreset)} 主题已生效）！", isError: false);
    }

    private void PaintCommunityLookCard(Graphics g, Rectangle rect, CommunityLookEntry entry, AvatarRecipe recipe, SwitcherPalette lookPal, bool hovered)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var active = string.Equals(_appliedCommunityLookId, entry.Id, StringComparison.OrdinalIgnoreCase);
        var bg = active
            ? Palette.GetSoftTint(Palette.AccentAntigravity)
            : (hovered ? Palette.CardHover : Palette.CardBackground);
        var border = active || hovered ? Palette.AccentAntigravity : Palette.Border;
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), bg, border, CardR, active ? 1.8f : 1f);

        // Left: Live 3D orb preview inside a subtle palette-matched medallion backdrop
        int stageSz = S(76);
        int stageX = S(10), stageY = (rect.Height - stageSz) / 2;
        var stageBg = lookPal.IsDark
            ? Color.FromArgb(20, 27, 42)
            : SwitcherPalette.BlendColor(lookPal.Surface, lookPal.AccentAntigravity, 0.08);
        var stageRect = new Rectangle(stageX, stageY, stageSz, stageSz);
        UiPaintCache.DrawRounded(g, stageRect, stageBg, Color.FromArgb(lookPal.IsDark ? 65 : 42, lookPal.Border), S(12));

        var orbD = S(62);
        var orbRect = new RectangleF(stageX + (stageSz - orbD) / 2f, stageY + (stageSz - orbD) / 2f + S(1), orbD, orbD);
        AvatarRenderer.PaintAvatarOrb(
            g, orbRect, recipe, 88, "", lookPal.AccentAntigravity, lookPal,
            healthy: true, busy: false, hovered: hovered, dpi: DeviceDpi,
            hoverT: hovered ? 0.65f : 0f, showOuterRing: true,
            appDataRoot: _appDataOverride, preferPortraitThumb: true,
            tiltX: hovered ? 0.24f : 0.12f, tiltY: hovered ? -0.10f : -0.05f, animTimeSec: 1.1f);

        // Right column: Title + theme palette dots + subtitle + tags + "一键抄作业" CTA pill
        int tx = stageRect.Right + S(10);
        int rightW = rect.Width - tx - S(10);

        // Theme color swatch dots on top-right (Surface + Accent)
        int dotSz = S(10);
        int dotY = S(12);
        int dot2X = rect.Right - S(10) - dotSz;
        int dot1X = dot2X - dotSz - S(4);
        g.FillEllipse(UiPaintCache.Brush(lookPal.Surface), dot1X, dotY, dotSz, dotSz);
        g.DrawEllipse(UiPaintCache.Pen(lookPal.Border, 1f), dot1X, dotY, dotSz, dotSz);
        g.FillEllipse(UiPaintCache.Brush(lookPal.AccentAntigravity), dot2X, dotY, dotSz, dotSz);
        g.DrawEllipse(UiPaintCache.Pen(Color.White, 1f), dot2X, dotY, dotSz, dotSz);

        UiTypography.DrawCrispText(
            g, entry.Title, UiPaintCache.PixelFont(12.2, true, DeviceDpi),
            new Rectangle(tx, S(9), Math.Max(S(70), dot1X - tx - S(6)), S(20)),
            Palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        UiTypography.DrawCrispText(
            g, entry.Subtitle, UiPaintCache.PixelFont(11.0, false, DeviceDpi),
            new Rectangle(tx, S(31), rightW, S(18)),
            Palette.TextSecondary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Bottom row: Author/tag + "一键抄作业" button pill
        int ctaW = S(78), ctaH = S(24);
        var ctaRect = new Rectangle(rect.Right - S(10) - ctaW, rect.Bottom - S(10) - ctaH, ctaW, ctaH);
        var ctaBg = active
            ? Palette.AccentAccount
            : (hovered ? Palette.AccentAntigravity : Palette.GetSoftTint(Palette.AccentAntigravity));
        var ctaFg = (active || hovered) ? Color.White : Palette.AccentAntigravity;
        UiPaintCache.DrawRounded(g, ctaRect, ctaBg, active ? Palette.AccentAccount : (hovered ? Palette.AccentAntigravity : Color.Transparent), S(11));
        UiTypography.DrawCrispText(
            g, active ? "✓ 已套用" : "一键抄作业", UiPaintCache.ExactPixelFont(11.2, true, DeviceDpi),
            ctaRect, ctaFg, ctaBg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var tagText = entry.IsRemote ? $"☁ {entry.Author}" : entry.Author;
        UiTypography.DrawCrispText(
            g, tagText, UiPaintCache.PixelFont(11.0, false, DeviceDpi),
            new Rectangle(tx, ctaRect.Top, Math.Max(S(50), ctaRect.Left - tx - S(6)), ctaH),
            Palette.TextSecondary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintCommunityCategoryStrip(Graphics g, Rectangle rect)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var cats = CommunityLooksCatalog.Categories;
        if (_communityCatRects.Length != cats.Length) _communityCatRects = new Rectangle[cats.Length];
        int gap = S(6);
        int x = 0;
        var f = UiPaintCache.PixelFont(11.6, false, DeviceDpi);
        var fBold = UiPaintCache.PixelFont(11.6, true, DeviceDpi);

        for (var i = 0; i < cats.Length; i++)
        {
            var active = _selectedCommunityCategory == cats[i].Category;
            var hovered = _hoveredCommunityCatIdx == i;
            var tw = TextRenderer.MeasureText(cats[i].Label, active ? fBold : f).Width + S(20);
            var pr = new Rectangle(x, S(2), Math.Max(S(64), tw), rect.Height - S(4));
            _communityCatRects[i] = pr;

            var bg = active ? Palette.AccentAntigravity : (hovered ? Palette.CardHover : Palette.CardBackground);
            var bd = active ? Palette.AccentAntigravity : Palette.Border;
            UiPaintCache.DrawRounded(g, pr, bg, bd, Math.Min(BtnR, pr.Height / 2));
            UiTypography.DrawCrispText(g, cats[i].Label, active ? fBold : f, pr,
                active ? Color.White : Palette.TextPrimary, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            x += pr.Width + gap;
        }
    }

    private int HitTestCommunityCat(Point pt)
    {
        for (var i = 0; i < _communityCatRects.Length; i++)
            if (_communityCatRects[i].Contains(pt)) return i;
        return -1;
    }

    private void RefreshCommunityPaneTheme()
    {
        if (_communityTopBar is null) return;
        _communityTopBar.BackColor = Palette.Surface;
        _rightCommunityScroll.BackColor = Palette.Surface;
        _communityStatusLbl.BackColor = Palette.Surface;
        _communityStatusLbl.ForeColor = Palette.TextPrimary;
        _communityCatStrip.BackColor = Palette.Surface;
        _communityCatStrip.Invalidate();
        StyleToggleButton(_communitySyncBtn, false);
        StyleToggleButton(_communitySubmitBtn, true);
        foreach (var c in _communityCards)
        {
            c.BackColor = Palette.Surface;
            c.Invalidate();
        }
    }
}
