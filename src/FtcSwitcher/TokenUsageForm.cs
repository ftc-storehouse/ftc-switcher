using System.Drawing.Drawing2D;
using System.Globalization;

namespace FtcSwitcher;

/// <summary>
/// Cockpit-inspired high-DPI 30-day Token Usage Dashboard for Antigravity and Codex.
/// Features source/range filter pills, 6 KPI summary cards, an interactive smooth
/// 30-day trend chart with metric toggles and hover tooltip, plus a model share bar
/// and breakdown table.
/// </summary>
internal sealed class TokenUsageForm : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WmNcHitTest = 0x0084;
    private const int HtCaption = 2;

    private enum TrendMetric
    {
        Total = 0,
        Input = 1,
        Thinking = 2,
        Output = 3,
        Cache = 4,
        Turns = 5,
        Cost = 6
    }

    private readonly string? _codexHomeOverride;
    private readonly string? _antigravityDataDirOverride;
    private readonly string? _appDataOverride;
    private SwitcherPalette _palette;

    private TokenUsageSourceFilter _source;
    private TokenUsageRangePreset _range;
    private TrendMetric _metric = TrendMetric.Total;
    private TokenUsageSummaryReport? _report;
    private bool _isLoading;
    private bool _dwmRoundedApplied;
    private int _loadSeq;

    private int? _hoveredBucketIndex;
    private int _modelScrollOffset;
    private Rectangle _headerDragRect;
    private Rectangle _refreshBtnRect;
    private Rectangle _closeBtnRect;
    private readonly (TokenUsageSourceFilter Value, string Label, Rectangle Rect)[] _sourcePills = new (TokenUsageSourceFilter, string, Rectangle)[3];
    private readonly (TokenUsageRangePreset Value, string Label, Rectangle Rect)[] _rangePills = new (TokenUsageRangePreset, string, Rectangle)[5];
    private readonly (TrendMetric Value, string Label, Rectangle Rect)[] _metricPills = new (TrendMetric, string, Rectangle)[7];
    private Rectangle _kpiAreaRect;
    private Rectangle _chartCardRect;
    private Rectangle _chartPlotRect;
    private Rectangle _modelsCardRect;
    private Rectangle _shareBarRect;
    private Rectangle _modelsListRect;

    private string? _hoverHitTag;
    private int _cachedFontDpi;
    private Font? _titleFont;
    private Font? _sectionFont;
    private Font? _kpiValueFont;
    private Font? _bodyFont;
    private Font? _smallFont;
    private Font? _smallBoldFont;
    private Font? _tinyFont;

    private static readonly Color[] ModelSharePalette =
    [
        Color.FromArgb(37, 99, 235),   // Cobalt
        Color.FromArgb(13, 148, 136),  // Teal
        Color.FromArgb(139, 92, 246),  // Violet
        Color.FromArgb(245, 158, 11),  // Amber
        Color.FromArgb(236, 72, 153),  // Rose
        Color.FromArgb(100, 116, 139)  // Slate
    ];

    public TokenUsageForm(
        SwitcherPalette palette,
        TokenUsageSourceFilter initialSource = TokenUsageSourceFilter.Antigravity,
        TokenUsageRangePreset initialRange = TokenUsageRangePreset.Days30,
        string? antigravityDataDirOverride = null,
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        TokenUsageSummaryReport? preloadedReport = null)
    {
        _palette = palette;
        _source = initialSource;
        _range = initialRange;
        _antigravityDataDirOverride = antigravityDataDirOverride;
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        _report = preloadedReport;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = _palette.Surface;
        ForeColor = _palette.TextPrimary;
        Text = "FTC Switcher · Token 使用量统计";
        Icon = TrayIconFactory.GetAppWindowIcon();

        ApplyDpiSizeAndLayout();
        Shown += (_, _) =>
        {
            if (_report is null || _report.Source != _source || _report.Range != _range)
            {
                _ = LoadUsageAsync(forceRescan: false);
            }
        };
    }

    public void UpdatePalette(SwitcherPalette palette)
    {
        _palette = palette;
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        if (IsHandleCreated)
        {
            _dwmRoundedApplied = DwmWindowStyling.TryApplyWindows11RoundedStyle(Handle, _palette.Border, _palette.IsDark);
        }

        Invalidate();
    }

    public void FocusFilter(TokenUsageSourceFilter source, TokenUsageRangePreset? range = null)
    {
        var changed = _source != source || (range.HasValue && _range != range.Value);
        _source = source;
        if (range.HasValue)
        {
            _range = range.Value;
        }

        _hoveredBucketIndex = null;
        _modelScrollOffset = 0;
        if (changed || _report is null)
        {
            _ = LoadUsageAsync(forceRescan: false);
        }
        else
        {
            Invalidate();
        }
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

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpiSizeAndLayout();
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }

        if (keyData == Keys.F5)
        {
            _ = LoadUsageAsync(forceRescan: true);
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
            if (_headerDragRect.Contains(pt) && !_refreshBtnRect.Contains(pt) && !_closeBtnRect.Contains(pt))
            {
                m.Result = (IntPtr)HtCaption;
            }
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_report is null || !_modelsListRect.Contains(e.Location))
        {
            return;
        }

        var maxRowsVisible = Math.Max(1, _modelsListRect.Height / Math.Max(1, ScalePx(28)));
        var maxOffset = Math.Max(0, _report.ByModel.Count - maxRowsVisible);
        if (maxOffset <= 0)
        {
            return;
        }

        var delta = e.Delta < 0 ? 1 : -1;
        var next = Math.Clamp(_modelScrollOffset + delta, 0, maxOffset);
        if (next != _modelScrollOffset)
        {
            _modelScrollOffset = next;
            Invalidate(_modelsCardRect);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = e.Location;
        var hit = HitTestInteractive(pt);
        var changed = !string.Equals(hit, _hoverHitTag, StringComparison.Ordinal);
        _hoverHitTag = hit;

        int? nextBucket = null;
        if (_report is { Series.Count: > 0 } && _chartPlotRect.Contains(pt))
        {
            var count = _report.Series.Count;
            if (count == 1)
            {
                nextBucket = 0;
            }
            else
            {
                var fraction = (double)(pt.X - _chartPlotRect.Left) / Math.Max(1, _chartPlotRect.Width);
                nextBucket = Math.Clamp((int)Math.Round(fraction * (count - 1)), 0, count - 1);
            }
        }

        if (nextBucket != _hoveredBucketIndex)
        {
            _hoveredBucketIndex = nextBucket;
            changed = true;
        }

        Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
        if (changed)
        {
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverHitTag is not null || _hoveredBucketIndex is not null)
        {
            _hoverHitTag = null;
            _hoveredBucketIndex = null;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        var pt = e.Location;
        if (_closeBtnRect.Contains(pt))
        {
            Close();
            return;
        }

        if (_refreshBtnRect.Contains(pt) && !_isLoading)
        {
            _ = LoadUsageAsync(forceRescan: true);
            return;
        }

        for (var i = 0; i < _sourcePills.Length; i++)
        {
            if (_sourcePills[i].Rect.Contains(pt))
            {
                if (_source != _sourcePills[i].Value)
                {
                    _source = _sourcePills[i].Value;
                    _hoveredBucketIndex = null;
                    _modelScrollOffset = 0;
                    _ = LoadUsageAsync(forceRescan: false);
                }

                return;
            }
        }

        for (var i = 0; i < _rangePills.Length; i++)
        {
            if (_rangePills[i].Rect.Contains(pt))
            {
                if (_range != _rangePills[i].Value)
                {
                    _range = _rangePills[i].Value;
                    _hoveredBucketIndex = null;
                    _modelScrollOffset = 0;
                    _ = LoadUsageAsync(forceRescan: false);
                }

                return;
            }
        }

        for (var i = 0; i < _metricPills.Length; i++)
        {
            if (_metricPills[i].Rect.Contains(pt))
            {
                if (_metric != _metricPills[i].Value)
                {
                    _metric = _metricPills[i].Value;
                    _hoveredBucketIndex = null;
                    Invalidate(_chartCardRect);
                }

                return;
            }
        }
    }

    private string? HitTestInteractive(Point pt)
    {
        if (_closeBtnRect.Contains(pt)) return "close";
        if (_refreshBtnRect.Contains(pt) && !_isLoading) return "refresh";
        for (var i = 0; i < _sourcePills.Length; i++)
        {
            if (_sourcePills[i].Rect.Contains(pt)) return "src:" + i;
        }

        for (var i = 0; i < _rangePills.Length; i++)
        {
            if (_rangePills[i].Rect.Contains(pt)) return "rng:" + i;
        }

        for (var i = 0; i < _metricPills.Length; i++)
        {
            if (_metricPills[i].Rect.Contains(pt)) return "met:" + i;
        }

        return null;
    }

    private async Task LoadUsageAsync(bool forceRescan)
    {
        var seq = Interlocked.Increment(ref _loadSeq);
        var src = _source;
        var rng = _range;
        _isLoading = true;
        Invalidate();

        try
        {
            var result = await Task.Run(() => TokenUsageService.QueryUsage(
                src,
                rng,
                _antigravityDataDirOverride,
                _codexHomeOverride,
                _appDataOverride,
                forceRescan: forceRescan));

            if (IsDisposed || seq != Volatile.Read(ref _loadSeq))
            {
                return;
            }

            _report = result;
            _hoveredBucketIndex = null;
            _modelScrollOffset = 0;
        }
        catch
        {
        }
        finally
        {
            if (!IsDisposed && seq == Volatile.Read(ref _loadSeq))
            {
                _isLoading = false;
                Invalidate();
            }
        }
    }

    private int ScalePx(double dip)
    {
        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        return (int)Math.Round(dip * dpi / 96.0, MidpointRounding.AwayFromZero);
    }

    private void EnsureFonts()
    {
        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        if (_cachedFontDpi == dpi && _titleFont is not null)
        {
            return;
        }

        DisposeCachedFonts();
        _cachedFontDpi = dpi;
        _titleFont = UiTypography.CreatePixelFont(16.5, bold: true, dpi);
        _sectionFont = UiTypography.CreatePixelFont(13.5, bold: true, dpi);
        _kpiValueFont = UiTypography.CreatePixelFont(17.0, bold: true, dpi);
        _bodyFont = UiTypography.CreatePixelFont(12.5, bold: false, dpi);
        _smallFont = UiTypography.CreatePixelFont(11.5, bold: false, dpi);
        _smallBoldFont = UiTypography.CreatePixelFont(11.5, bold: true, dpi);
        _tinyFont = UiTypography.CreatePixelFont(10.5, bold: false, dpi);
    }

    private void DisposeCachedFonts()
    {
        _titleFont?.Dispose();
        _sectionFont?.Dispose();
        _kpiValueFont?.Dispose();
        _bodyFont?.Dispose();
        _smallFont?.Dispose();
        _smallBoldFont?.Dispose();
        _tinyFont?.Dispose();
        _titleFont = null;
        _sectionFont = null;
        _kpiValueFont = null;
        _bodyFont = null;
        _smallFont = null;
        _smallBoldFont = null;
        _tinyFont = null;
        _cachedFontDpi = 0;
    }

    private void ApplyDpiSizeAndLayout()
    {
        var w = ScalePx(900);
        var h = ScalePx(676);
        if (ClientSize.Width != w || ClientSize.Height != h)
        {
            ClientSize = new Size(w, h);
        }

        var pad = ScalePx(20);
        var headerH = ScalePx(48);
        _headerDragRect = new Rectangle(0, 0, w, headerH);
        _closeBtnRect = new Rectangle(w - pad - ScalePx(32), ScalePx(10), ScalePx(32), ScalePx(30));
        _refreshBtnRect = new Rectangle(_closeBtnRect.Left - ScalePx(82), ScalePx(10), ScalePx(74), ScalePx(30));

        // Filter row
        var filterY = headerH + ScalePx(8);
        var pillH = ScalePx(28);
        var srcDefs = new (TokenUsageSourceFilter Val, string Label, int DipW)[]
        {
            (TokenUsageSourceFilter.Antigravity, "反重力", 74),
            (TokenUsageSourceFilter.Codex, "Codex", 70),
            (TokenUsageSourceFilter.All, "全部汇总", 82)
        };
        var sx = pad;
        for (var i = 0; i < srcDefs.Length; i++)
        {
            var pw = ScalePx(srcDefs[i].DipW);
            _sourcePills[i] = (srcDefs[i].Val, srcDefs[i].Label, new Rectangle(sx, filterY, pw, pillH));
            sx += pw + ScalePx(6);
        }

        var rngDefs = new (TokenUsageRangePreset Val, string Label, int DipW)[]
        {
            (TokenUsageRangePreset.Today, "今天", 56),
            (TokenUsageRangePreset.Days7, "近 7 天", 68),
            (TokenUsageRangePreset.Days30, "近 30 天", 76),
            (TokenUsageRangePreset.Month, "本月", 56),
            (TokenUsageRangePreset.All, "全部", 56)
        };
        var totalRngW = rngDefs.Sum(d => ScalePx(d.DipW)) + ((rngDefs.Length - 1) * ScalePx(6));
        var rx = w - pad - totalRngW;
        for (var i = 0; i < rngDefs.Length; i++)
        {
            var pw = ScalePx(rngDefs[i].DipW);
            _rangePills[i] = (rngDefs[i].Val, rngDefs[i].Label, new Rectangle(rx, filterY, pw, pillH));
            rx += pw + ScalePx(6);
        }

        // KPI cards strip
        var kpiY = filterY + pillH + ScalePx(12);
        var kpiH = ScalePx(76);
        _kpiAreaRect = new Rectangle(pad, kpiY, w - (2 * pad), kpiH);

        // Trend chart card
        var chartY = kpiY + kpiH + ScalePx(12);
        var chartH = ScalePx(264);
        _chartCardRect = new Rectangle(pad, chartY, w - (2 * pad), chartH);

        var metDefs = new (TrendMetric Val, string Label, int DipW)[]
        {
            (TrendMetric.Total, "总计", 48),
            (TrendMetric.Input, "输入", 48),
            (TrendMetric.Thinking, "思考", 48),
            (TrendMetric.Output, "输出", 48),
            (TrendMetric.Cache, "缓存", 48),
            (TrendMetric.Turns, "轮次", 48),
            (TrendMetric.Cost, "费用", 48)
        };
        var metTotalW = metDefs.Sum(d => ScalePx(d.DipW)) + ((metDefs.Length - 1) * ScalePx(5));
        var mx = _chartCardRect.Right - ScalePx(14) - metTotalW;
        var my = _chartCardRect.Top + ScalePx(12);
        for (var i = 0; i < metDefs.Length; i++)
        {
            var mw = ScalePx(metDefs[i].DipW);
            _metricPills[i] = (metDefs[i].Val, metDefs[i].Label, new Rectangle(mx, my, mw, ScalePx(24)));
            mx += mw + ScalePx(5);
        }

        _chartPlotRect = new Rectangle(
            _chartCardRect.Left + ScalePx(58),
            _chartCardRect.Top + ScalePx(52),
            _chartCardRect.Width - ScalePx(76),
            _chartCardRect.Height - ScalePx(92));

        // Models breakdown card
        var modelsY = chartY + chartH + ScalePx(12);
        var modelsH = h - modelsY - pad;
        _modelsCardRect = new Rectangle(pad, modelsY, w - (2 * pad), modelsH);
        _shareBarRect = new Rectangle(_modelsCardRect.Left + ScalePx(14), _modelsCardRect.Top + ScalePx(38), _modelsCardRect.Width - ScalePx(28), ScalePx(10));
        _modelsListRect = new Rectangle(_modelsCardRect.Left + ScalePx(14), _modelsCardRect.Top + ScalePx(76), _modelsCardRect.Width - ScalePx(28), Math.Max(ScalePx(40), _modelsCardRect.Height - ScalePx(86)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        EnsureFonts();

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(_palette.Surface);

        if (!_dwmRoundedApplied)
        {
            using var outerPen = new Pen(_palette.Border, 1.2f);
            using var outerPath = GraphicsPaths.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), ScalePx(12));
            g.DrawPath(outerPen, outerPath);
        }

        var pad = ScalePx(20);
        var accent = _source switch
        {
            TokenUsageSourceFilter.Codex => _palette.AccentAccount,
            TokenUsageSourceFilter.All => _palette.AccentGateway,
            _ => _palette.AccentAntigravity
        };

        // Header
        var brandBar = new Rectangle(pad, ScalePx(14), ScalePx(4), ScalePx(20));
        using (var barBrush = new SolidBrush(accent))
        using (var barPath = GraphicsPaths.RoundedRect(brandBar, ScalePx(2)))
        {
            g.FillPath(barBrush, barPath);
        }

        UiTypography.DrawCrispText(
            g,
            "Token 使用量统计",
            _titleFont!,
            new Rectangle(pad + ScalePx(12), ScalePx(10), ScalePx(210), ScalePx(28)),
            _palette.TextPrimary,
            _palette.Surface,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var subMeta = _isLoading
            ? "正在扫描本地会话日志…"
            : _report is null
                ? "准备中…"
                : $"{_report.StartDateLocal:yyyy-MM-dd} ~ {_report.EndDateLocal:yyyy-MM-dd} · 扫描 {_report.FilesScanned} 个会话 ({_report.ScanDurationMs}ms)";
        UiTypography.DrawCrispText(
            g,
            subMeta,
            _smallFont!,
            new Rectangle(pad + ScalePx(176), ScalePx(12), _refreshBtnRect.Left - (pad + ScalePx(188)), ScalePx(26)),
            _palette.TextSecondary,
            _palette.Surface,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        DrawPill(g, _refreshBtnRect, _isLoading ? "扫描中…" : "↻ 刷新", active: false, hovered: _hoverHitTag == "refresh", accent);
        DrawPill(g, _closeBtnRect, "✕", active: false, hovered: _hoverHitTag == "close", accent);

        using (var sepPen = new Pen(Color.FromArgb(40, _palette.Border), 1f))
        {
            g.DrawLine(sepPen, pad, _headerDragRect.Bottom, Width - pad, _headerDragRect.Bottom);
        }

        // Source & Range pills
        for (var i = 0; i < _sourcePills.Length; i++)
        {
            DrawPill(g, _sourcePills[i].Rect, _sourcePills[i].Label, _source == _sourcePills[i].Value, _hoverHitTag == "src:" + i, accent);
        }

        for (var i = 0; i < _rangePills.Length; i++)
        {
            DrawPill(g, _rangePills[i].Rect, _rangePills[i].Label, _range == _rangePills[i].Value, _hoverHitTag == "rng:" + i, accent);
        }

        PaintKpiCards(g, accent);
        PaintTrendChartCard(g, accent);
        PaintModelBreakdownCard(g);
    }

    private void PaintKpiCards(Graphics g, Color accent)
    {
        var gap = ScalePx(10);
        var cardW = (_kpiAreaRect.Width - (5 * gap)) / 6;
        var report = _report;
        var totals = report?.Totals ?? default;
        var hitStr = totals.CacheHitRatePercent is { } pct ? $"命中 {pct:F1}%" : "命中 —";

        var cards = new (string Title, string Value, string Sub, Color? Highlight)[]
        {
            (
                "总 Token",
                report is null ? "—" : TokenUsageService.FormatCompactTokens(totals.TotalTokens, 2),
                report is null ? "扫描中" : $"{report.TotalSessions} 会话 · {report.TotalTurns:N0} 轮",
                accent
            ),
            (
                "输入 (未缓存)",
                report is null ? "—" : TokenUsageService.FormatCompactTokens(totals.InputTokens, 1),
                report is null ? "—" : $"活跃 {report.ActiveDays} 天",
                null
            ),
            (
                "思考 Thinking",
                report is null ? "—" : TokenUsageService.FormatCompactTokens(totals.ThinkingTokens, 1),
                totals.TotalTokens > 0 ? $"占比 {(double)totals.ThinkingTokens * 100.0 / totals.TotalTokens:F1}%" : "—",
                Color.FromArgb(139, 92, 246)
            ),
            (
                "输出 Output",
                report is null ? "—" : TokenUsageService.FormatCompactTokens(totals.OutputTokens, 1),
                report is not null && report.ActiveDays > 0
                    ? $"日均 {TokenUsageService.FormatCompactTokens(totals.TotalTokens / (ulong)report.ActiveDays, 1)}"
                    : "日均 —",
                null
            ),
            (
                "缓存 Cache",
                report is null ? "—" : TokenUsageService.FormatCompactTokens(totals.CacheTokens, 1),
                hitStr,
                Color.FromArgb(13, 148, 136)
            ),
            (
                "参考 API 费用",
                report is null ? "—" : TokenUsageService.FormatUsdShort(report.EstimatedCostUsd),
                report is null ? "—" : $"缓存省 {TokenUsageService.FormatUsdShort(report.CacheSavingsUsd)}",
                Color.FromArgb(217, 119, 6)
            )
        };

        using var borderPen = new Pen(_palette.Border, 1f);
        for (var i = 0; i < cards.Length; i++)
        {
            var x = _kpiAreaRect.Left + (i * (cardW + gap));
            var w = i == cards.Length - 1 ? _kpiAreaRect.Right - x : cardW;
            var rect = new Rectangle(x, _kpiAreaRect.Top, w, _kpiAreaRect.Height);

            using (var path = GraphicsPaths.RoundedRect(rect, ScalePx(9)))
            using (var bg = new SolidBrush(_palette.CardBackground))
            {
                g.FillPath(bg, path);
                g.DrawPath(borderPen, path);
            }

            if (cards[i].Highlight is { } barColor)
            {
                var topBar = new Rectangle(rect.Left + ScalePx(10), rect.Top + 1, Math.Max(ScalePx(18), rect.Width - ScalePx(20)), ScalePx(2.5));
                using var b = new SolidBrush(barColor);
                g.FillRectangle(b, topBar);
            }

            UiTypography.DrawCrispText(
                g,
                cards[i].Title,
                _tinyFont!,
                new Rectangle(rect.Left + ScalePx(10), rect.Top + ScalePx(8), rect.Width - ScalePx(16), ScalePx(16)),
                _palette.TextSecondary,
                _palette.CardBackground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            UiTypography.DrawCrispText(
                g,
                cards[i].Value,
                _kpiValueFont!,
                new Rectangle(rect.Left + ScalePx(10), rect.Top + ScalePx(25), rect.Width - ScalePx(16), ScalePx(26)),
                cards[i].Highlight ?? _palette.TextPrimary,
                _palette.CardBackground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            UiTypography.DrawCrispText(
                g,
                cards[i].Sub,
                _tinyFont!,
                new Rectangle(rect.Left + ScalePx(10), rect.Bottom - ScalePx(20), rect.Width - ScalePx(16), ScalePx(16)),
                _palette.TextSecondary,
                _palette.CardBackground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private void PaintTrendChartCard(Graphics g, Color accent)
    {
        using (var path = GraphicsPaths.RoundedRect(_chartCardRect, ScalePx(10)))
        using (var bg = new SolidBrush(_palette.CardBackground))
        using (var border = new Pen(_palette.Border, 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        var chartTitle = _report?.IsHourly == true
            ? $"今日每小时 Token 趋势（{GetMetricLabel(_metric)}）"
            : $"{TokenUsageService.FormatRangeLabel(_range)} Token 趋势（{GetMetricLabel(_metric)}）";

        UiTypography.DrawCrispText(
            g,
            chartTitle,
            _sectionFont!,
            new Rectangle(_chartCardRect.Left + ScalePx(14), _chartCardRect.Top + ScalePx(11), _metricPills[0].Rect.Left - _chartCardRect.Left - ScalePx(20), ScalePx(26)),
            _palette.TextPrimary,
            _palette.CardBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        for (var i = 0; i < _metricPills.Length; i++)
        {
            DrawPill(g, _metricPills[i].Rect, _metricPills[i].Label, _metric == _metricPills[i].Value, _hoverHitTag == "met:" + i, accent, compact: true);
        }

        var series = _report?.Series;
        if (series is null || series.Count == 0)
        {
            UiTypography.DrawCrispText(
                g,
                _isLoading ? "正在统计本地会话数据…" : "当前时间范围内暂无 Token 使用记录",
                _bodyFont!,
                _chartPlotRect,
                _palette.TextSecondary,
                _palette.CardBackground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }

        var values = new double[series.Count];
        var maxVal = 0.0;
        for (var i = 0; i < series.Count; i++)
        {
            values[i] = ExtractMetricValue(series[i], _metric);
            if (values[i] > maxVal) maxVal = values[i];
        }

        var yMax = maxVal > 0 ? maxVal * 1.15 : 1.0;

        // Horizontal grid lines + Y-axis labels
        using var gridPen = new Pen(Color.FromArgb(_palette.IsDark ? 45 : 32, _palette.Border), 1f) { DashStyle = DashStyle.Dot };
        using var basePen = new Pen(_palette.Border, 1f);
        for (var step = 0; step <= 3; step++)
        {
            var ratio = step / 3.0;
            var y = _chartPlotRect.Bottom - (int)Math.Round(ratio * _chartPlotRect.Height);
            g.DrawLine(step == 0 ? basePen : gridPen, _chartPlotRect.Left, y, _chartPlotRect.Right, y);
            var tickVal = yMax * ratio;
            var tickLabel = step == 0 ? "0" : FormatMetricValue(tickVal, _metric);
            UiTypography.DrawCrispText(
                g,
                tickLabel,
                _tinyFont!,
                new Rectangle(_chartCardRect.Left + ScalePx(6), y - ScalePx(8), ScalePx(48), ScalePx(16)),
                _palette.TextSecondary,
                _palette.CardBackground,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // Compute coordinates
        var pts = new PointF[series.Count];
        var barW = Math.Max(ScalePx(3), Math.Min(ScalePx(14), (_chartPlotRect.Width / Math.Max(1, series.Count)) - ScalePx(3)));
        for (var i = 0; i < series.Count; i++)
        {
            var x = series.Count == 1
                ? _chartPlotRect.Left + (_chartPlotRect.Width / 2f)
                : _chartPlotRect.Left + (float)i / (series.Count - 1) * _chartPlotRect.Width;
            var norm = Math.Clamp(values[i] / yMax, 0.0, 1.0);
            var y = _chartPlotRect.Bottom - (float)(norm * _chartPlotRect.Height);
            pts[i] = new PointF(x, y);
        }

        // Subtle vertical bars behind curve
        using (var barBrush = new SolidBrush(Color.FromArgb(_palette.IsDark ? 42 : 34, accent)))
        using (var activeBarBrush = new SolidBrush(Color.FromArgb(_palette.IsDark ? 120 : 95, accent)))
        {
            for (var i = 0; i < series.Count; i++)
            {
                if (values[i] <= 0) continue;
                var h = Math.Max(ScalePx(2), _chartPlotRect.Bottom - pts[i].Y);
                var r = new RectangleF(pts[i].X - (barW / 2f), pts[i].Y, barW, h);
                g.FillRectangle(_hoveredBucketIndex == i ? activeBarBrush : barBrush, r);
            }
        }

        // Smooth area + line curve (Cockpit monotone style)
        if (pts.Length >= 2 && maxVal > 0)
        {
            using var linePath = BuildSmoothChartPath(pts);
            using var areaPath = (GraphicsPath)linePath.Clone();
            areaPath.AddLine(pts[^1].X, _chartPlotRect.Bottom, pts[0].X, _chartPlotRect.Bottom);
            areaPath.CloseFigure();

            using var areaBrush = new LinearGradientBrush(
                new Rectangle(_chartPlotRect.Left, _chartPlotRect.Top, Math.Max(1, _chartPlotRect.Width), Math.Max(1, _chartPlotRect.Height)),
                Color.FromArgb(_palette.IsDark ? 64 : 46, accent),
                Color.FromArgb(4, accent),
                LinearGradientMode.Vertical);
            g.FillPath(areaBrush, areaPath);

            using var linePen = new Pen(accent, Math.Max(1.8f, 2f * DeviceDpi / 96f)) { LineJoin = LineJoin.Round };
            g.DrawPath(linePen, linePath);
        }

        // Data points & peak annotation
        var peakIdx = -1;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] > 0 && (peakIdx < 0 || values[i] > values[peakIdx]))
            {
                peakIdx = i;
            }
        }

        using (var dotBrush = new SolidBrush(accent))
        using (var dotRing = new Pen(_palette.CardBackground, 1.5f))
        {
            for (var i = 0; i < pts.Length; i++)
            {
                if (values[i] <= 0 && _hoveredBucketIndex != i) continue;
                var r = (_hoveredBucketIndex == i || i == peakIdx) ? ScalePx(4.2) : ScalePx(2.8);
                g.FillEllipse(dotBrush, pts[i].X - r, pts[i].Y - r, r * 2, r * 2);
                g.DrawEllipse(dotRing, pts[i].X - r, pts[i].Y - r, r * 2, r * 2);
            }
        }

        if (peakIdx >= 0 && values[peakIdx] > 0 && _hoveredBucketIndex is null)
        {
            var peakText = FormatMetricValue(values[peakIdx], _metric);
            var pillW = Math.Max(ScalePx(46), TextRenderer.MeasureText(peakText, _tinyFont!).Width + ScalePx(12));
            var pillH = ScalePx(18);
            var px = Math.Clamp((int)pts[peakIdx].X - (pillW / 2), _chartPlotRect.Left, _chartPlotRect.Right - pillW);
            var py = Math.Max(_chartPlotRect.Top - ScalePx(4), (int)pts[peakIdx].Y - pillH - ScalePx(6));
            var pillRect = new Rectangle(px, py, pillW, pillH);
            using var pillPath = GraphicsPaths.RoundedRect(pillRect, ScalePx(6));
            using var pillBg = new SolidBrush(accent);
            g.FillPath(pillBg, pillPath);
            UiTypography.DrawCrispText(
                g,
                peakText,
                _tinyFont!,
                pillRect,
                Color.White,
                accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // X-axis labels (7 evenly spaced ticks + last)
        var xStep = Math.Max(1, (int)Math.Ceiling(series.Count / 7.0));
        for (var i = 0; i < series.Count; i++)
        {
            if (i % xStep != 0 && i != series.Count - 1) continue;
            var lx = Math.Clamp((int)pts[i].X - ScalePx(24), _chartCardRect.Left + ScalePx(8), _chartCardRect.Right - ScalePx(54));
            UiTypography.DrawCrispText(
                g,
                series[i].Label,
                _tinyFont!,
                new Rectangle(lx, _chartPlotRect.Bottom + ScalePx(6), ScalePx(48), ScalePx(16)),
                _palette.TextSecondary,
                _palette.CardBackground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // Hover crosshair + Cockpit-style floating tooltip
        if (_hoveredBucketIndex is { } hIdx && hIdx >= 0 && hIdx < series.Count)
        {
            var pt = pts[hIdx];
            using var crossPen = new Pen(Color.FromArgb(140, accent), 1f) { DashStyle = DashStyle.Dash };
            g.DrawLine(crossPen, pt.X, _chartPlotRect.Top, pt.X, _chartPlotRect.Bottom);
            PaintChartTooltip(g, series[hIdx], pt);
        }
    }

    private void PaintChartTooltip(Graphics g, TokenUsageBucketPoint bucket, PointF anchor)
    {
        var tipW = ScalePx(212);
        var tipH = ScalePx(134);
        var tx = (int)anchor.X + ScalePx(14);
        if (tx + tipW > _chartCardRect.Right - ScalePx(8))
        {
            tx = (int)anchor.X - tipW - ScalePx(14);
        }

        tx = Math.Clamp(tx, _chartCardRect.Left + ScalePx(8), _chartCardRect.Right - tipW - ScalePx(8));
        var ty = Math.Clamp(_chartPlotRect.Top + ScalePx(4), _chartCardRect.Top + ScalePx(42), _chartPlotRect.Bottom - tipH);
        var rect = new Rectangle(tx, ty, tipW, tipH);

        var tipBg = _palette.IsDark ? Color.FromArgb(245, 22, 27, 38) : Color.FromArgb(248, 255, 255, 255);
        using (var path = GraphicsPaths.RoundedRect(rect, ScalePx(8)))
        using (var bg = new SolidBrush(tipBg))
        using (var pen = new Pen(_palette.Border, 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(pen, path);
        }

        var title = _report?.IsHourly == true ? $"{bucket.DateKey} {bucket.Label}" : bucket.DateKey;
        var y = rect.Top + ScalePx(8);
        var rowH = ScalePx(17);
        var innerW = rect.Width - ScalePx(18);
        var bgSolid = _palette.IsDark ? Color.FromArgb(22, 27, 38) : Color.White;

        UiTypography.DrawCrispText(
            g,
            title,
            _smallBoldFont!,
            new Rectangle(rect.Left + ScalePx(9), y, innerW, rowH),
            _palette.TextPrimary,
            bgSolid,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        y += rowH + ScalePx(3);

        var rows = new (string K, string V)[]
        {
            ("总 Token", TokenUsageService.FormatCompactTokens(bucket.Tokens.TotalTokens, 2)),
            ("输入 / 缓存", $"{TokenUsageService.FormatCompactTokens(bucket.Tokens.InputTokens, 1)} / {TokenUsageService.FormatCompactTokens(bucket.Tokens.CacheTokens, 1)}"),
            ("思考 / 输出", $"{TokenUsageService.FormatCompactTokens(bucket.Tokens.ThinkingTokens, 1)} / {TokenUsageService.FormatCompactTokens(bucket.Tokens.OutputTokens, 1)}"),
            ("缓存命中率", bucket.Tokens.CacheHitRatePercent is { } p ? $"{p:F1}%" : "—"),
            ("轮次 / 会话", $"{bucket.TurnCount:N0} 轮 · {bucket.SessionCount} 会话"),
            ("参考费用", TokenUsageService.FormatUsdShort(bucket.EstimatedCostUsd))
        };

        foreach (var (k, v) in rows)
        {
            UiTypography.DrawCrispText(
                g, k, _tinyFont!,
                new Rectangle(rect.Left + ScalePx(9), y, innerW / 2, rowH),
                _palette.TextSecondary, bgSolid,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(
                g, v, _tinyFont!,
                new Rectangle(rect.Left + ScalePx(9) + (innerW / 2) - ScalePx(12), y, (innerW / 2) + ScalePx(12), rowH),
                _palette.TextPrimary, bgSolid,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            y += rowH;
        }
    }

    private void PaintModelBreakdownCard(Graphics g)
    {
        using (var path = GraphicsPaths.RoundedRect(_modelsCardRect, ScalePx(10)))
        using (var bg = new SolidBrush(_palette.CardBackground))
        using (var border = new Pen(_palette.Border, 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        var models = _report?.ByModel;
        var title = models is { Count: > 0 } ? $"按模型拆解（共 {models.Count} 个模型）" : "按模型拆解";
        UiTypography.DrawCrispText(
            g,
            title,
            _sectionFont!,
            new Rectangle(_modelsCardRect.Left + ScalePx(14), _modelsCardRect.Top + ScalePx(10), ScalePx(280), ScalePx(24)),
            _palette.TextPrimary,
            _palette.CardBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Stacked share bar
        using (var trackPath = GraphicsPaths.RoundedRect(_shareBarRect, _shareBarRect.Height / 2))
        using (var trackBrush = new SolidBrush(_palette.GetTrackBackground()))
        {
            g.FillPath(trackBrush, trackPath);
        }

        if (models is { Count: > 0 } && (_report?.Totals.TotalTokens ?? 0) > 0)
        {
            var curX = _shareBarRect.Left;
            for (var i = 0; i < models.Count && curX < _shareBarRect.Right; i++)
            {
                var share = (double)models[i].Tokens.TotalTokens / _report!.Totals.TotalTokens;
                var segW = i == models.Count - 1
                    ? _shareBarRect.Right - curX
                    : Math.Max(share > 0.005 ? ScalePx(3) : 0, (int)Math.Round(share * _shareBarRect.Width));
                if (segW <= 0) continue;
                var segRect = new Rectangle(curX, _shareBarRect.Top, Math.Min(segW, _shareBarRect.Right - curX), _shareBarRect.Height);
                using var segBrush = new SolidBrush(ModelSharePalette[i % ModelSharePalette.Length]);
                g.FillRectangle(segBrush, segRect);
                curX += segW;
            }
        }

        // Table headers
        var colX = BuildModelColumnLayout(_modelsListRect);
        var hdrY = _modelsCardRect.Top + ScalePx(54);
        var hdrH = ScalePx(18);
        var headers = new[] { "模型", "占比", "总计", "输入", "思考", "输出", "缓存", "轮次", "参考费用" };
        for (var c = 0; c < headers.Length; c++)
        {
            var align = c == 0 ? TextFormatFlags.Left : TextFormatFlags.Right;
            UiTypography.DrawCrispText(
                g,
                headers[c],
                _tinyFont!,
                new Rectangle(colX[c].X, hdrY, colX[c].W, hdrH),
                _palette.TextSecondary,
                _palette.CardBackground,
                align | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        using (var sep = new Pen(Color.FromArgb(40, _palette.Border), 1f))
        {
            g.DrawLine(sep, _modelsListRect.Left, _modelsListRect.Top - ScalePx(2), _modelsListRect.Right, _modelsListRect.Top - ScalePx(2));
        }

        if (models is null || models.Count == 0)
        {
            UiTypography.DrawCrispText(
                g,
                _isLoading ? "正在统计模型消耗…" : "暂无模型记录",
                _smallFont!,
                _modelsListRect,
                _palette.TextSecondary,
                _palette.CardBackground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }

        var rowH = ScalePx(26);
        var maxVisible = Math.Max(1, _modelsListRect.Height / rowH);
        var startIdx = Math.Clamp(_modelScrollOffset, 0, Math.Max(0, models.Count - 1));
        var endIdx = Math.Min(models.Count, startIdx + maxVisible);

        for (var i = startIdx; i < endIdx; i++)
        {
            var row = models[i];
            var ry = _modelsListRect.Top + ((i - startIdx) * rowH);
            var dotColor = ModelSharePalette[i % ModelSharePalette.Length];

            // Color dot + model name
            var dotSz = ScalePx(7);
            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, colX[0].X, ry + ((rowH - dotSz) / 2), dotSz, dotSz);
            }

            var nameText = _source == TokenUsageSourceFilter.All
                ? $"{row.DisplayName} [{(row.SourceTag == "Antigravity" ? "AG" : "Codex")}]"
                : row.DisplayName;
            UiTypography.DrawCrispText(
                g,
                nameText,
                _smallBoldFont!,
                new Rectangle(colX[0].X + dotSz + ScalePx(6), ry, colX[0].W - dotSz - ScalePx(8), rowH),
                _palette.TextPrimary,
                _palette.CardBackground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            var cells = new[]
            {
                $"{row.SharePercent:F1}%",
                TokenUsageService.FormatCompactTokens(row.Tokens.TotalTokens, 2),
                TokenUsageService.FormatCompactTokens(row.Tokens.InputTokens, 1),
                TokenUsageService.FormatCompactTokens(row.Tokens.ThinkingTokens, 1),
                TokenUsageService.FormatCompactTokens(row.Tokens.OutputTokens, 1),
                TokenUsageService.FormatCompactTokens(row.Tokens.CacheTokens, 1),
                row.TurnCount.ToString("N0", CultureInfo.InvariantCulture),
                TokenUsageService.FormatUsdShort(row.EstimatedCostUsd)
            };

            for (var c = 0; c < cells.Length; c++)
            {
                UiTypography.DrawCrispText(
                    g,
                    cells[c],
                    c == 1 ? _smallBoldFont! : _smallFont!,
                    new Rectangle(colX[c + 1].X, ry, colX[c + 1].W, rowH),
                    c == 1 ? _palette.TextPrimary : _palette.TextSecondary,
                    _palette.CardBackground,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
    }

    private (int X, int W)[] BuildModelColumnLayout(Rectangle area)
    {
        var weights = new[] { 2.6, 0.72, 0.95, 0.85, 0.85, 0.85, 0.90, 0.72, 0.90 };
        var total = weights.Sum();
        var cols = new (int X, int W)[weights.Length];
        var x = area.Left;
        for (var i = 0; i < weights.Length; i++)
        {
            var w = i == weights.Length - 1
                ? area.Right - x
                : (int)Math.Round(area.Width * (weights[i] / total));
            cols[i] = (x, w);
            x += w;
        }

        return cols;
    }

    private void DrawPill(Graphics g, Rectangle rect, string text, bool active, bool hovered, Color accent, bool compact = false)
    {
        var bg = active ? accent : (hovered ? _palette.CardHover : _palette.CardBackground);
        var fg = active ? Color.White : _palette.TextPrimary;
        var border = active ? accent : _palette.Border;

        using var path = GraphicsPaths.RoundedRect(rect, ScalePx(compact ? 6 : 8));
        using var fill = new SolidBrush(bg);
        using var pen = new Pen(border, 1f);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        UiTypography.DrawCrispText(
            g,
            text,
            compact ? (active ? _smallBoldFont! : _tinyFont!) : (active ? _smallBoldFont! : _smallFont!),
            rect,
            fg,
            bg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private static GraphicsPath BuildSmoothChartPath(PointF[] pts)
    {
        var path = new GraphicsPath();
        if (pts.Length < 2)
        {
            return path;
        }

        path.StartFigure();
        for (var i = 0; i < pts.Length - 1; i++)
        {
            var p0 = i > 0 ? pts[i - 1] : pts[i];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < pts.Length ? pts[i + 2] : p2;

            var c1x = p1.X + ((p2.X - p0.X) / 6f);
            var c1y = Math.Clamp(p1.Y + ((p2.Y - p0.Y) / 6f), Math.Min(p1.Y, p2.Y), Math.Max(p1.Y, p2.Y));
            var c2x = p2.X - ((p3.X - p1.X) / 6f);
            var c2y = Math.Clamp(p2.Y - ((p3.Y - p1.Y) / 6f), Math.Min(p1.Y, p2.Y), Math.Max(p1.Y, p2.Y));
            path.AddBezier(p1, new PointF(c1x, c1y), new PointF(c2x, c2y), p2);
        }

        return path;
    }

    private static double ExtractMetricValue(TokenUsageBucketPoint b, TrendMetric m) => m switch
    {
        TrendMetric.Input => b.Tokens.InputTokens,
        TrendMetric.Thinking => b.Tokens.ThinkingTokens,
        TrendMetric.Output => b.Tokens.OutputTokens,
        TrendMetric.Cache => b.Tokens.CacheTokens,
        TrendMetric.Turns => b.TurnCount,
        TrendMetric.Cost => b.EstimatedCostUsd,
        _ => b.Tokens.TotalTokens
    };

    private static string FormatMetricValue(double value, TrendMetric m) => m switch
    {
        TrendMetric.Cost => TokenUsageService.FormatUsdShort(value),
        TrendMetric.Turns => Math.Round(value).ToString("N0", CultureInfo.InvariantCulture),
        _ => TokenUsageService.FormatCompactTokens((ulong)Math.Max(0, Math.Round(value)), 1)
    };

    private static string GetMetricLabel(TrendMetric m) => m switch
    {
        TrendMetric.Input => "输入",
        TrendMetric.Thinking => "思考",
        TrendMetric.Output => "输出",
        TrendMetric.Cache => "缓存",
        TrendMetric.Turns => "轮次",
        TrendMetric.Cost => "费用",
        _ => "总计"
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCachedFonts();
            Region?.Dispose();
        }

        base.Dispose(disposing);
    }
}
