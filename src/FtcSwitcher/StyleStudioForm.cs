using System.Drawing.Drawing2D;

namespace FtcSwitcher;

/// <summary>
/// Interactive Appearance & Style Studio dialog: theme presets, custom accent color picker,
/// Cute Floating Orb vs Pill Bar toggle, 4 vector mascot previews, corner radius, and opacity.
/// Fully draggable via ModernFormBase.
/// </summary>
internal sealed class StyleStudioForm : ModernFormBase
{
    private static readonly (string Name, Color Color)[] SwatchColors =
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

    private static readonly (OrbMascotKind Kind, string Label)[] MascotChoices =
    [
        (OrbMascotKind.MochiCat, "麻薯猫"),
        (OrbMascotKind.StarBunny, "软糖兔"),
        (OrbMascotKind.HoneyBear, "焦糖熊"),
        (OrbMascotKind.MinimalRing, "极简环")
    ];

    private readonly SwitcherSettings _settings;
    private readonly string? _appDataOverride;
    private readonly Action _onStyleChanged;

    private readonly List<(string PresetId, Panel Card)> _presetCards = [];
    private readonly List<(OrbMascotKind Kind, Panel Card)> _mascotCards = [];
    private readonly List<(UiCornerStyle Style, Button Btn)> _cornerButtons = [];
    private readonly List<(Color Color, Panel Dot)> _swatchDots = [];

    private Panel _headerPanel = null!;
    private Label _titleLabel = null!;
    private Label _subtitleLabel = null!;
    private Button _closeBtn = null!;
    private Button _orbModeBtn = null!;
    private Button _pillModeBtn = null!;
    private Button _customColorBtn = null!;
    private Button _resetAccentBtn = null!;
    private TrackBar _opacitySlider = null!;
    private Label _opacityLabel = null!;
    private readonly List<Label> _sectionLabels = [];

    public StyleStudioForm(SwitcherSettings settings, SwitcherPalette palette, Action onStyleChanged, string? appDataOverride = null)
        : base(palette)
    {
        _settings = settings;
        _onStyleChanged = onStyleChanged;
        _appDataOverride = appDataOverride;

        Text = "FTC Switcher · 外观样式工坊";
        ShowInTaskbar = true;
        DragHeaderHeight = 56;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(settings.CornerStyle);
        Size = new Size(ScalePx(468), ScalePx(588));

        BuildUi();
        RefreshSelectionVisuals();
    }

    private int S(double dip) => ScalePx(dip);

    private void BuildUi()
    {
        int pad = S(18), w = ClientSize.Width, innerW = w - pad * 2;

        // Draggable Header
        _headerPanel = new Panel { Bounds = new Rectangle(0, 0, w, S(56)), BackColor = Palette.Surface };
        _titleLabel = new Label
        {
            Text = "✦ 外观与悬浮球样式工坊",
            Font = UiTypography.CreatePointFont(11.5f, true),
            ForeColor = Palette.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(pad, S(10))
        };
        _subtitleLabel = new Label
        {
            Text = "实时预览 · 支持自定义配色、可爱悬浮球形象、圆角与透明度",
            Font = UiTypography.CreatePointFont(8.4f),
            ForeColor = Palette.TextSecondary,
            AutoSize = true,
            Location = new Point(pad, S(33))
        };
        _closeBtn = new Button
        {
            Text = "✕",
            FlatStyle = FlatStyle.Flat,
            ForeColor = Palette.TextSecondary,
            BackColor = Palette.Surface,
            Size = new Size(S(32), S(32)),
            Location = new Point(w - S(44), S(11)),
            Cursor = Cursors.Hand
        };
        _closeBtn.FlatAppearance.BorderSize = 0;
        _closeBtn.Click += (_, _) => Close();
        _headerPanel.Controls.AddRange([_titleLabel, _subtitleLabel, _closeBtn]);
        Controls.Add(_headerPanel);

        int y = S(62);

        // Section 1: Theme Presets
        y = AddSectionTitle("1. 精选主题配色（点击即时换肤）", pad, y);
        int cols = 2, gap = S(8), cardW = (innerW - gap) / cols, cardH = S(42);
        for (var i = 0; i < SwitcherPalette.Presets.Count; i++)
        {
            var preset = SwitcherPalette.Presets[i];
            int row = i / cols, col = i % cols;
            var card = new Panel
            {
                Bounds = new Rectangle(pad + col * (cardW + gap), y + row * (cardH + S(6)), cardW, cardH),
                Cursor = Cursors.Hand,
                BackColor = Palette.CardBackground
            };
            card.Paint += (_, e) => PaintPresetCard(e.Graphics, card.ClientRectangle, preset);
            card.Click += (_, _) =>
            {
                _settings.UiThemePreset = preset.Id;
                _settings.UiCustomAccentHex = null;
                CommitStyleChange();
            };
            _presetCards.Add((preset.Id, card));
            Controls.Add(card);
        }
        int presetRows = (SwitcherPalette.Presets.Count + cols - 1) / cols;
        y += presetRows * (cardH + S(6)) + S(6);

        // Section 2: Custom Accent Color
        y = AddSectionTitle("2. 自定义主题强调色", pad, y);
        int sx = pad, dotSz = S(24), dotGap = S(7);
        foreach (var (name, color) in SwatchColors)
        {
            var dot = new Panel { Bounds = new Rectangle(sx, y + S(2), dotSz, dotSz), Cursor = Cursors.Hand, BackColor = Palette.Surface };
            dot.Paint += (_, e) => PaintColorSwatch(e.Graphics, dot.ClientRectangle, color);
            dot.Click += (_, _) =>
            {
                _settings.UiCustomAccentHex = SwitcherPalette.ToHexColor(color);
                CommitStyleChange();
            };
            _swatchDots.Add((color, dot));
            Controls.Add(dot);
            sx += dotSz + dotGap;
        }
        _customColorBtn = MakeFlatButton("取色…");
        _customColorBtn.Bounds = new Rectangle(sx + S(2), y, S(64), S(28));
        _customColorBtn.Font = UiTypography.CreatePointFont(8.6f, true);
        _customColorBtn.Click += (_, _) => PickCustomColor();
        _resetAccentBtn = MakeFlatButton("默认");
        _resetAccentBtn.Bounds = new Rectangle(_customColorBtn.Right + S(6), y, S(54), S(28));
        _resetAccentBtn.Font = UiTypography.CreatePointFont(8.6f);
        _resetAccentBtn.Click += (_, _) => { _settings.UiCustomAccentHex = null; CommitStyleChange(); };
        Controls.AddRange([_customColorBtn, _resetAccentBtn]);
        y += S(38);

        // Section 3: Floating Mode + Cute Mascot Picker
        y = AddSectionTitle("3. 悬浮窗形态与可爱悬浮球形象", pad, y);
        int halfW = (innerW - S(8)) / 2;
        _orbModeBtn = MakeFlatButton("◉ 可爱悬浮球（带进度环）");
        _orbModeBtn.Bounds = new Rectangle(pad, y, halfW, S(32));
        _orbModeBtn.Font = UiTypography.CreatePointFont(9f, true);
        _orbModeBtn.Click += (_, _) => { _settings.BadgeStyle = BadgeVisualMode.CuteOrb; CommitStyleChange(); };

        _pillModeBtn = MakeFlatButton("▭ 精致胶囊横条");
        _pillModeBtn.Bounds = new Rectangle(pad + halfW + S(8), y, innerW - halfW - S(8), S(32));
        _pillModeBtn.Font = UiTypography.CreatePointFont(9f, true);
        _pillModeBtn.Click += (_, _) => { _settings.BadgeStyle = BadgeVisualMode.PillBar; CommitStyleChange(); };
        Controls.AddRange([_orbModeBtn, _pillModeBtn]);
        y += S(38);

        int mGap = S(8), mW = (innerW - mGap * 3) / 4, mH = S(92);
        for (var i = 0; i < MascotChoices.Length; i++)
        {
            var (kind, label) = MascotChoices[i];
            var card = new Panel
            {
                Bounds = new Rectangle(pad + i * (mW + mGap), y, mW, mH),
                Cursor = Cursors.Hand,
                BackColor = Palette.CardBackground
            };
            card.Paint += (_, e) => PaintMascotCard(e.Graphics, card.ClientRectangle, kind, label);
            card.Click += (_, _) =>
            {
                _settings.OrbMascot = kind;
                _settings.BadgeStyle = BadgeVisualMode.CuteOrb;
                CommitStyleChange();
            };
            _mascotCards.Add((kind, card));
            Controls.Add(card);
        }
        y += mH + S(12);

        // Section 4: Corner Style & Opacity
        y = AddSectionTitle("4. 圆角风格与面板透明度", pad, y);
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
            btn.Bounds = new Rectangle(pad + i * (cW + cGap), y, cW, S(30));
            btn.Font = UiTypography.CreatePointFont(8.8f, true);
            btn.Click += (_, _) => { _settings.CornerStyle = st; CommitStyleChange(); };
            _cornerButtons.Add((st, btn));
            Controls.Add(btn);
        }
        y += S(38);

        _opacityLabel = new Label
        {
            Text = $"主面板 / 悬浮球不透明度：{_settings.UiWindowOpacityPercent}%",
            Font = UiTypography.CreatePointFont(8.8f),
            ForeColor = Palette.TextSecondary,
            AutoSize = true,
            Location = new Point(pad, y + S(4))
        };
        _opacitySlider = new TrackBar
        {
            Minimum = 75,
            Maximum = 100,
            TickFrequency = 5,
            SmallChange = 1,
            LargeChange = 5,
            Value = Math.Clamp(_settings.UiWindowOpacityPercent, 75, 100),
            Bounds = new Rectangle(pad + S(200), y - S(2), innerW - S(200), S(32)),
            BackColor = Palette.Surface
        };
        _opacitySlider.Scroll += (_, _) =>
        {
            _settings.UiWindowOpacityPercent = _opacitySlider.Value;
            _opacityLabel.Text = $"主面板 / 悬浮球不透明度：{_settings.UiWindowOpacityPercent}%";
            CommitStyleChange();
        };
        Controls.AddRange([_opacityLabel, _opacitySlider]);
        y += S(38);

        Size = new Size(w, y + S(12));
    }

    private int AddSectionTitle(string text, int x, int y)
    {
        var lbl = new Label
        {
            Text = text,
            Font = UiTypography.CreatePointFont(9f, true),
            ForeColor = Palette.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(x, y)
        };
        _sectionLabels.Add(lbl);
        Controls.Add(lbl);
        return y + S(22);
    }

    private void PickCustomColor()
    {
        using var dlg = new ColorDialog
        {
            FullOpen = true,
            Color = SwitcherPalette.TryParseHexColor(_settings.UiCustomAccentHex, out var cur) ? cur : Palette.AccentAntigravity
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _settings.UiCustomAccentHex = SwitcherPalette.ToHexColor(dlg.Color);
            CommitStyleChange();
        }
    }

    private void CommitStyleChange()
    {
        _settings.TrySave(_appDataOverride);
        Palette = SwitcherPalette.FromSettings(_settings);
        FallbackCornerRadius = UiStyleMetrics.CardRadius(_settings.CornerStyle);
        RefreshSelectionVisuals();
        _onStyleChanged();
    }

    private void RefreshSelectionVisuals()
    {
        BackColor = Palette.Surface;
        ForeColor = Palette.TextPrimary;
        _headerPanel.BackColor = Palette.Surface;
        _titleLabel.ForeColor = Palette.TextPrimary;
        _subtitleLabel.ForeColor = Palette.TextSecondary;
        _closeBtn.BackColor = Palette.Surface;
        _closeBtn.ForeColor = Palette.TextSecondary;
        _opacityLabel.ForeColor = Palette.TextSecondary;
        _opacitySlider.BackColor = Palette.Surface;
        foreach (var l in _sectionLabels) l.ForeColor = Palette.TextPrimary;

        StyleToggleButton(_orbModeBtn, _settings.BadgeStyle == BadgeVisualMode.CuteOrb);
        StyleToggleButton(_pillModeBtn, _settings.BadgeStyle == BadgeVisualMode.PillBar);
        StyleToggleButton(_customColorBtn, !string.IsNullOrWhiteSpace(_settings.UiCustomAccentHex));
        StyleToggleButton(_resetAccentBtn, false);
        foreach (var (st, btn) in _cornerButtons) StyleToggleButton(btn, _settings.CornerStyle == st);

        foreach (var (_, card) in _presetCards) { card.BackColor = Palette.Surface; card.Invalidate(); }
        foreach (var (_, card) in _mascotCards) { card.BackColor = Palette.Surface; card.Invalidate(); }
        foreach (var (_, dot) in _swatchDots) { dot.BackColor = Palette.Surface; dot.Invalidate(); }

        if (IsHandleCreated) DwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, Palette.Border, Palette.IsDark);
        Invalidate(true);
    }

    private void StyleToggleButton(Button btn, bool active)
    {
        var accent = Palette.AccentAntigravity;
        btn.BackColor = active ? accent : Palette.CardBackground;
        btn.ForeColor = active ? Color.White : Palette.TextPrimary;
        btn.FlatAppearance.BorderColor = active ? accent : Palette.Border;
        btn.FlatAppearance.MouseOverBackColor = active ? SwitcherPalette.BlendColor(accent, Color.White, 0.10) : Palette.CardHover;
    }

    private void PaintPresetCard(Graphics g, Rectangle rect, ThemePresetOption preset)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var selected = string.Equals(_settings.UiThemePreset, preset.Id, StringComparison.OrdinalIgnoreCase);
        var p = preset.Id == "auto" ? SwitcherPalette.Current() : preset.Palette;
        var bg = selected ? Palette.GetSoftTint(Palette.AccentAntigravity) : Palette.CardBackground;
        var border = selected ? Palette.AccentAntigravity : Palette.Border;
        var r = new Rectangle(0, 0, rect.Width - 1, rect.Height - 1);
        UiPaintCache.DrawRounded(g, r, bg, border, S(10), selected ? 1.7f : 1f);

        // Mini 3-dot palette preview on the left
        int sw = S(16), sy = (rect.Height - sw) / 2;
        g.FillEllipse(UiPaintCache.Brush(p.Surface), S(9), sy, sw, sw);
        g.DrawEllipse(UiPaintCache.Pen(p.Border, 1f), S(9), sy, sw, sw);
        g.FillEllipse(UiPaintCache.Brush(p.AccentAntigravity), S(20), sy, sw, sw);
        g.DrawEllipse(UiPaintCache.Pen(Color.White, 1f), S(20), sy, sw, sw);

        var tx = S(42);
        UiTypography.DrawCrispText(g, preset.DisplayName, UiPaintCache.PixelFont(12, true, DeviceDpi),
            new Rectangle(tx, S(4), rect.Width - tx - S(6), S(18)), Palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, preset.Tagline, UiPaintCache.PixelFont(10, false, DeviceDpi),
            new Rectangle(tx, S(22), rect.Width - tx - S(6), S(15)), Palette.TextSecondary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintColorSwatch(Graphics g, Rectangle rect, Color c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var selected = SwitcherPalette.TryParseHexColor(_settings.UiCustomAccentHex, out var cur) && cur.ToArgb() == c.ToArgb();
        var inner = Rectangle.Inflate(rect, -S(2), -S(2));
        g.FillEllipse(UiPaintCache.Brush(c), inner);
        if (selected)
        {
            g.DrawEllipse(UiPaintCache.Pen(Palette.TextPrimary, 1.8f), new Rectangle(1, 1, rect.Width - 3, rect.Height - 3));
            UiIcons.Check(g, inner, Color.White);
        }
    }

    private void PaintMascotCard(Graphics g, Rectangle rect, OrbMascotKind kind, string label)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var selected = _settings.OrbMascot == kind && _settings.BadgeStyle == BadgeVisualMode.CuteOrb;
        var bg = selected ? Palette.GetSoftTint(Palette.AccentAntigravity) : Palette.CardBackground;
        var border = selected ? Palette.AccentAntigravity : Palette.Border;
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), bg, border, S(12), selected ? 1.8f : 1f);

        var orbD = S(48);
        var orbRect = new RectangleF((rect.Width - orbD) / 2f, S(16), orbD, orbD);
        ModeBadgeForm.PaintOrbMascot(g, orbRect, kind, 86, "86%", Palette.AccentAntigravity, Palette, healthy: true, busy: false, hovered: selected, DeviceDpi > 0 ? DeviceDpi : 96);

        UiTypography.DrawCrispText(g, label, UiPaintCache.PixelFont(11, selected, DeviceDpi),
            new Rectangle(S(4), rect.Height - S(20), rect.Width - S(8), S(16)), selected ? Palette.AccentAntigravity : Palette.TextPrimary, bg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}
