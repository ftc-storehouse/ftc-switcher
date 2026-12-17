using System.Drawing.Drawing2D;
using System.Globalization;

namespace FtcSwitcher;

internal sealed class TokenUsageForm : ModernFormBase
{
    private enum TrendMetric { Total, Input, Thinking, Output, Cache, Turns, Cost }

    private static readonly Color[] ModelSharePalette =
    [
        Color.FromArgb(37, 99, 235), Color.FromArgb(13, 148, 136), Color.FromArgb(139, 92, 246),
        Color.FromArgb(245, 158, 11), Color.FromArgb(236, 72, 153), Color.FromArgb(100, 116, 139)
    ];

    private readonly string? _codexHomeOverride, _antigravityDataDirOverride, _appDataOverride;
    private TokenUsageSourceFilter _source;
    private TokenUsageRangePreset _range;
    private TrendMetric _metric = TrendMetric.Total;
    private TokenUsageSummaryReport? _report;
    private bool _isLoading;
    private int _loadSeq, _modelScrollOffset;
    private int? _hoveredBucketIndex;
    private string? _hoverHitTag;
    private float _chartAnimT = 1f;
    private readonly object _chartAnimKey = new();

    private Rectangle _headerDragRect, _battleCardBtnRect, _refreshBtnRect, _closeBtnRect, _kpiAreaRect, _chartCardRect, _chartPlotRect, _modelsCardRect, _shareBarRect, _modelsListRect;
    private readonly (TokenUsageSourceFilter Value, string Label, Rectangle Rect)[] _sourcePills = new (TokenUsageSourceFilter, string, Rectangle)[3];
    private readonly (TokenUsageRangePreset Value, string Label, Rectangle Rect)[] _rangePills = new (TokenUsageRangePreset, string, Rectangle)[5];
    private readonly (TrendMetric Value, string Label, Rectangle Rect)[] _metricPills = new (TrendMetric, string, Rectangle)[7];

    public TokenUsageForm(
        SwitcherPalette palette,
        TokenUsageSourceFilter initialSource = TokenUsageSourceFilter.Antigravity,
        TokenUsageRangePreset initialRange = TokenUsageRangePreset.Days30,
        string? antigravityDataDirOverride = null,
        string? codexHomeOverride = null,
        string? appDataOverride = null,
        TokenUsageSummaryReport? preloadedReport = null) : base(palette)
    {
        _source = initialSource;
        _range = initialRange;
        _antigravityDataDirOverride = antigravityDataDirOverride;
        _codexHomeOverride = codexHomeOverride;
        _appDataOverride = appDataOverride;
        _report = preloadedReport;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
        DragHeaderHeight = 0;
        Text = "FTC Switcher · Token 使用量统计";

        ApplyDpiSizeAndLayout();
        Shown += (_, _) =>
        {
            if (_report is null || _report.Source != _source || _report.Range != _range) _ = LoadUsageAsync(false);
            else TriggerChartReveal();
        };
    }

    private void TriggerChartReveal()
    {
        if (IsDisposed || !Visible || Location.X < -1000) { _chartAnimT = 1f; Invalidate(_chartCardRect); return; }
        _chartAnimT = 0f;
        UiMotionClock.Request(_chartAnimKey, dt =>
        {
            if (IsDisposed || !Visible) return false;
            _chartAnimT = MathF.Min(1f, _chartAnimT + dt / 0.30f);
            Invalidate(_chartCardRect);
            return _chartAnimT < 1f;
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) UiMotionClock.Cancel(_chartAnimKey);
        base.Dispose(disposing);
    }

    private int Dpi => DeviceDpi > 0 ? DeviceDpi : 96;
    private Font F(double px, bool bold = false) => UiPaintCache.PixelFont(px, bold, Dpi);

    public void UpdatePalette(SwitcherPalette palette) => ApplyStyleUpdate(palette, GlobalCornerStyle, GlobalOpacityPercent);

    public override void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        base.ApplyStyleUpdate(palette, cornerStyle, opacityPercent);
        Invalidate();
    }

    public void FocusFilter(TokenUsageSourceFilter source, TokenUsageRangePreset? range = null)
    {
        var changed = _source != source || (range.HasValue && _range != range.Value);
        _source = source;
        if (range.HasValue) _range = range.Value;
        _hoveredBucketIndex = null; _modelScrollOffset = 0;
        if (changed || _report is null) _ = LoadUsageAsync(false);
        else Invalidate();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); ApplyDpiSizeAndLayout(); Invalidate(); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F5) { _ = LoadUsageAsync(true); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x0084 && (int)m.Result == 1)
        {
            var pt = PointToClient(Cursor.Position);
            if (_headerDragRect.Contains(pt) && !_battleCardBtnRect.Contains(pt) && !_refreshBtnRect.Contains(pt) && !_closeBtnRect.Contains(pt)) m.Result = (IntPtr)2;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_report is null || !_modelsListRect.Contains(e.Location)) return;
        var maxOff = Math.Max(0, _report.ByModel.Count - Math.Max(1, _modelsListRect.Height / Math.Max(1, ScalePx(28))));
        if (maxOff <= 0) return;
        var next = Math.Clamp(_modelScrollOffset + (e.Delta < 0 ? 1 : -1), 0, maxOff);
        if (next != _modelScrollOffset) { _modelScrollOffset = next; Invalidate(_modelsCardRect); }
    }

    private Rectangle HitRect(string? tag)
    {
        if (tag is null) return Rectangle.Empty;
        if (tag == "close") return _closeBtnRect;
        if (tag == "refresh") return _refreshBtnRect;
        if (tag == "battlecard") return _battleCardBtnRect;
        if (tag.StartsWith("src:") && int.TryParse(tag[4..], out var si)) return _sourcePills[si].Rect;
        if (tag.StartsWith("rng:") && int.TryParse(tag[4..], out var ri)) return _rangePills[ri].Rect;
        if (tag.StartsWith("met:") && int.TryParse(tag[4..], out var mi)) return _metricPills[mi].Rect;
        return Rectangle.Empty;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = e.Location;
        var hit = HitTestInteractive(pt);
        var hitChanged = !string.Equals(hit, _hoverHitTag, StringComparison.Ordinal);
        var prevHit = _hoverHitTag;
        _hoverHitTag = hit;

        int? nextBucket = null;
        if (_report is { Series.Count: > 0 } && _chartPlotRect.Contains(pt))
            nextBucket = _report.Series.Count == 1 ? 0 : Math.Clamp((int)Math.Round((double)(pt.X - _chartPlotRect.Left) / Math.Max(1, _chartPlotRect.Width) * (_report.Series.Count - 1)), 0, _report.Series.Count - 1);

        Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
        if (hitChanged)
        {
            var r1 = HitRect(prevHit); if (!r1.IsEmpty) Invalidate(Rectangle.Inflate(r1, 3, 3));
            var r2 = HitRect(hit); if (!r2.IsEmpty) Invalidate(Rectangle.Inflate(r2, 3, 3));
        }
        if (nextBucket != _hoveredBucketIndex) { _hoveredBucketIndex = nextBucket; Invalidate(_chartCardRect); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverHitTag is not null) { var r = HitRect(_hoverHitTag); _hoverHitTag = null; if (!r.IsEmpty) Invalidate(Rectangle.Inflate(r, 3, 3)); }
        if (_hoveredBucketIndex is not null) { _hoveredBucketIndex = null; Invalidate(_chartCardRect); }
        Cursor = Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var pt = e.Location;
        if (_closeBtnRect.Contains(pt)) { Close(); return; }
        if (_refreshBtnRect.Contains(pt) && !_isLoading) { _ = LoadUsageAsync(true); return; }
        if (_battleCardBtnRect.Contains(pt)) { OpenBattleCardDialog(); return; }
        foreach (var p in _sourcePills) if (p.Rect.Contains(pt)) { if (_source != p.Value) { _source = p.Value; _hoveredBucketIndex = null; _modelScrollOffset = 0; _ = LoadUsageAsync(false); } return; }
        foreach (var p in _rangePills) if (p.Rect.Contains(pt)) { if (_range != p.Value) { _range = p.Value; _hoveredBucketIndex = null; _modelScrollOffset = 0; _ = LoadUsageAsync(false); } return; }
        foreach (var p in _metricPills) if (p.Rect.Contains(pt)) { if (_metric != p.Value) { _metric = p.Value; _hoveredBucketIndex = null; TriggerChartReveal(); } return; }
    }

    private string? HitTestInteractive(Point pt)
    {
        if (_closeBtnRect.Contains(pt)) return "close";
        if (_refreshBtnRect.Contains(pt) && !_isLoading) return "refresh";
        if (_battleCardBtnRect.Contains(pt)) return "battlecard";
        for (var i = 0; i < _sourcePills.Length; i++) if (_sourcePills[i].Rect.Contains(pt)) return "src:" + i;
        for (var i = 0; i < _rangePills.Length; i++) if (_rangePills[i].Rect.Contains(pt)) return "rng:" + i;
        for (var i = 0; i < _metricPills.Length; i++) if (_metricPills[i].Rect.Contains(pt)) return "met:" + i;
        return null;
    }

    private async Task LoadUsageAsync(bool forceRescan)
    {
        var seq = Interlocked.Increment(ref _loadSeq);
        var (src, rng) = (_source, _range);
        _isLoading = true; Invalidate();
        try
        {
            var res = await Task.Run(() => TokenUsageService.QueryUsage(src, rng, _antigravityDataDirOverride, _codexHomeOverride, _appDataOverride, forceRescan: forceRescan));
            if (IsDisposed || seq != Volatile.Read(ref _loadSeq)) return;
            _report = res; _hoveredBucketIndex = null; _modelScrollOffset = 0;
        }
        catch { }
        finally { if (!IsDisposed && seq == Volatile.Read(ref _loadSeq)) { _isLoading = false; TriggerChartReveal(); Invalidate(); } }
    }

    private void OpenBattleCardDialog()
    {
        using var dlg = new TokenBattleCardDialog(
            Palette,
            _source,
            _range,
            initialReport: _report,
            antigravityDataDirOverride: _antigravityDataDirOverride,
            codexHomeOverride: _codexHomeOverride,
            appDataOverride: _appDataOverride);
        dlg.StartPosition = FormStartPosition.CenterParent;
        dlg.ShowDialog(this);
    }

    private void ApplyDpiSizeAndLayout()
    {
        int w = ScalePx(900), h = ScalePx(676), pad = ScalePx(20), hdrH = ScalePx(48);
        if (ClientSize.Width != w || ClientSize.Height != h) ClientSize = new Size(w, h);
        _headerDragRect = new Rectangle(0, 0, w, hdrH);
        _closeBtnRect = new Rectangle(w - pad - ScalePx(32), ScalePx(10), ScalePx(32), ScalePx(30));
        _refreshBtnRect = new Rectangle(_closeBtnRect.Left - ScalePx(82), ScalePx(10), ScalePx(74), ScalePx(30));
        _battleCardBtnRect = new Rectangle(_refreshBtnRect.Left - ScalePx(130), ScalePx(10), ScalePx(122), ScalePx(30));

        int fy = hdrH + ScalePx(8), ph = ScalePx(28), sx = pad;
        var srcDefs = new (TokenUsageSourceFilter V, string L, int W)[] { (TokenUsageSourceFilter.Antigravity, "反重力", 74), (TokenUsageSourceFilter.Codex, "Codex", 70), (TokenUsageSourceFilter.All, "全部汇总", 82) };
        for (var i = 0; i < srcDefs.Length; i++) { var pw = ScalePx(srcDefs[i].W); _sourcePills[i] = (srcDefs[i].V, srcDefs[i].L, new Rectangle(sx, fy, pw, ph)); sx += pw + ScalePx(6); }

        var rngDefs = new (TokenUsageRangePreset V, string L, int W)[] { (TokenUsageRangePreset.Today, "今天", 56), (TokenUsageRangePreset.Days7, "近 7 天", 68), (TokenUsageRangePreset.Days30, "近 30 天", 76), (TokenUsageRangePreset.Month, "本月", 56), (TokenUsageRangePreset.All, "全部", 56) };
        var rx = w - pad - rngDefs.Sum(d => ScalePx(d.W)) - (rngDefs.Length - 1) * ScalePx(6);
        for (var i = 0; i < rngDefs.Length; i++) { var pw = ScalePx(rngDefs[i].W); _rangePills[i] = (rngDefs[i].V, rngDefs[i].L, new Rectangle(rx, fy, pw, ph)); rx += pw + ScalePx(6); }

        int kpiY = fy + ph + ScalePx(12), kpiH = ScalePx(76);
        _kpiAreaRect = new Rectangle(pad, kpiY, w - 2 * pad, kpiH);

        int chartY = kpiY + kpiH + ScalePx(12), chartH = ScalePx(264);
        _chartCardRect = new Rectangle(pad, chartY, w - 2 * pad, chartH);
        var metDefs = new (TrendMetric V, string L)[] { (TrendMetric.Total, "总计"), (TrendMetric.Input, "输入"), (TrendMetric.Thinking, "思考"), (TrendMetric.Output, "输出"), (TrendMetric.Cache, "缓存"), (TrendMetric.Turns, "轮次"), (TrendMetric.Cost, "费用") };
        int mw = ScalePx(48), mg = ScalePx(5), mx = _chartCardRect.Right - ScalePx(14) - metDefs.Length * mw - (metDefs.Length - 1) * mg;
        for (var i = 0; i < metDefs.Length; i++) { _metricPills[i] = (metDefs[i].V, metDefs[i].L, new Rectangle(mx, _chartCardRect.Top + ScalePx(12), mw, ScalePx(24))); mx += mw + mg; }
        _chartPlotRect = new Rectangle(_chartCardRect.Left + ScalePx(58), _chartCardRect.Top + ScalePx(52), _chartCardRect.Width - ScalePx(76), _chartCardRect.Height - ScalePx(92));

        int modY = chartY + chartH + ScalePx(12);
        _modelsCardRect = new Rectangle(pad, modY, w - 2 * pad, h - modY - pad);
        _shareBarRect = new Rectangle(_modelsCardRect.Left + ScalePx(14), _modelsCardRect.Top + ScalePx(38), _modelsCardRect.Width - ScalePx(28), ScalePx(10));
        _modelsListRect = new Rectangle(_modelsCardRect.Left + ScalePx(14), _modelsCardRect.Top + ScalePx(76), _modelsCardRect.Width - ScalePx(28), Math.Max(ScalePx(40), _modelsCardRect.Height - ScalePx(86)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.FillRectangle(UiPaintCache.Brush(Palette.Surface), clip);
        base.OnPaint(e);

        var pad = ScalePx(20);
        var accent = _source switch { TokenUsageSourceFilter.Codex => Palette.AccentAccount, TokenUsageSourceFilter.All => Palette.AccentGateway, _ => Palette.AccentAntigravity };

        if (clip.Top < _kpiAreaRect.Top)
        {
            UiPaintCache.DrawRounded(g, new Rectangle(pad, ScalePx(14), ScalePx(4), ScalePx(20)), accent, Color.Transparent, ScalePx(2));
            UiTypography.DrawCrispText(g, "Token 使用量统计", F(16.5, true), new Rectangle(pad + ScalePx(12), ScalePx(10), ScalePx(210), ScalePx(28)), Palette.TextPrimary, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            var meta = _isLoading ? "正在扫描本地会话日志…" : _report is null ? "准备中…" : $"{_report.StartDateLocal:yyyy-MM-dd} ~ {_report.EndDateLocal:yyyy-MM-dd} · 扫描 {_report.FilesScanned} 个会话 ({_report.ScanDurationMs}ms)";
            UiTypography.DrawCrispText(g, meta, F(11.5), new Rectangle(pad + ScalePx(176), ScalePx(12), _battleCardBtnRect.Left - (pad + ScalePx(188)), ScalePx(26)), Palette.TextSecondary, Palette.Surface, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            DrawPill(g, _battleCardBtnRect, "✦ 生成战报卡片", true, _hoverHitTag == "battlecard", accent);
            DrawPill(g, _refreshBtnRect, _isLoading ? "扫描中…" : "↻ 刷新", false, _hoverHitTag == "refresh", accent);
            DrawPill(g, _closeBtnRect, "✕", false, _hoverHitTag == "close", accent);
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(40, Palette.Border)), pad, _headerDragRect.Bottom, Width - pad, _headerDragRect.Bottom);
            for (var i = 0; i < _sourcePills.Length; i++) DrawPill(g, _sourcePills[i].Rect, _sourcePills[i].Label, _source == _sourcePills[i].Value, _hoverHitTag == "src:" + i, accent);
            for (var i = 0; i < _rangePills.Length; i++) DrawPill(g, _rangePills[i].Rect, _rangePills[i].Label, _range == _rangePills[i].Value, _hoverHitTag == "rng:" + i, accent);
        }

        if (clip.IntersectsWith(_kpiAreaRect)) PaintKpiCards(g, accent);
        if (clip.IntersectsWith(_chartCardRect)) PaintTrendChartCard(g, accent);
        if (clip.IntersectsWith(_modelsCardRect)) PaintModelBreakdownCard(g);
    }

    private void PaintKpiCards(Graphics g, Color accent)
    {
        var gap = ScalePx(10);
        var cardW = (_kpiAreaRect.Width - 5 * gap) / 6;
        var r = _report;
        var t = r?.Totals ?? default;
        var cards = new (string T, string V, string S, Color? Hi)[]
        {
            ("总 Token", r is null ? "—" : TokenUsageService.FormatCompactTokens(t.TotalTokens, 2), r is null ? "扫描中" : $"{r.TotalSessions} 会话 · {r.TotalTurns:N0} 轮", accent),
            ("输入 (未缓存)", r is null ? "—" : TokenUsageService.FormatCompactTokens(t.InputTokens, 1), r is null ? "—" : $"活跃 {r.ActiveDays} 天", null),
            ("思考 Thinking", r is null ? "—" : TokenUsageService.FormatCompactTokens(t.ThinkingTokens, 1), t.TotalTokens > 0 ? $"占比 {(double)t.ThinkingTokens * 100.0 / t.TotalTokens:F1}%" : "—", Color.FromArgb(139, 92, 246)),
            ("输出 Output", r is null ? "—" : TokenUsageService.FormatCompactTokens(t.OutputTokens, 1), r is { ActiveDays: > 0 } ? $"日均 {TokenUsageService.FormatCompactTokens(t.TotalTokens / (ulong)r.ActiveDays, 1)}" : "日均 —", null),
            ("缓存 Cache", r is null ? "—" : TokenUsageService.FormatCompactTokens(t.CacheTokens, 1), t.CacheHitRatePercent is { } p ? $"命中 {p:F1}%" : "命中 —", Color.FromArgb(13, 148, 136)),
            ("参考 API 费用", r is null ? "—" : TokenUsageService.FormatUsdShort(r.EstimatedCostUsd), r is null ? "—" : $"缓存省 {TokenUsageService.FormatUsdShort(r.CacheSavingsUsd)}", Color.FromArgb(217, 119, 6))
        };

        for (var i = 0; i < cards.Length; i++)
        {
            var x = _kpiAreaRect.Left + i * (cardW + gap);
            var rect = new Rectangle(x, _kpiAreaRect.Top, i == cards.Length - 1 ? _kpiAreaRect.Right - x : cardW, _kpiAreaRect.Height);
            UiPaintCache.DrawRounded(g, rect, Palette.CardBackground, Palette.Border, ScalePx(9));
            if (cards[i].Hi is { } hi) g.FillRectangle(UiPaintCache.Brush(hi), rect.Left + ScalePx(10), rect.Top + 1, Math.Max(ScalePx(18), rect.Width - ScalePx(20)), ScalePx(2.5));
            UiTypography.DrawCrispText(g, cards[i].T, F(10.5), new Rectangle(rect.Left + ScalePx(10), rect.Top + ScalePx(8), rect.Width - ScalePx(16), ScalePx(16)), Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, cards[i].V, F(17, true), new Rectangle(rect.Left + ScalePx(10), rect.Top + ScalePx(25), rect.Width - ScalePx(16), ScalePx(26)), cards[i].Hi ?? Palette.TextPrimary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, cards[i].S, F(10.5), new Rectangle(rect.Left + ScalePx(10), rect.Bottom - ScalePx(20), rect.Width - ScalePx(16), ScalePx(16)), Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private void PaintTrendChartCard(Graphics g, Color accent)
    {
        UiPaintCache.DrawRounded(g, _chartCardRect, Palette.CardBackground, Palette.Border, ScalePx(10));
        var title = (_report?.IsHourly == true ? "今日每小时" : TokenUsageService.FormatRangeLabel(_range)) + $" Token 趋势（{GetMetricLabel(_metric)}）";
        UiTypography.DrawCrispText(g, title, F(13.5, true), new Rectangle(_chartCardRect.Left + ScalePx(14), _chartCardRect.Top + ScalePx(11), _metricPills[0].Rect.Left - _chartCardRect.Left - ScalePx(20), ScalePx(26)), Palette.TextPrimary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        for (var i = 0; i < _metricPills.Length; i++) DrawPill(g, _metricPills[i].Rect, _metricPills[i].Label, _metric == _metricPills[i].Value, _hoverHitTag == "met:" + i, accent, compact: true);

        var series = _report?.Series;
        if (series is null || series.Count == 0)
        {
            UiTypography.DrawCrispText(g, _isLoading ? "正在统计本地会话数据…" : "当前时间范围内暂无 Token 使用记录", F(12.5), _chartPlotRect, Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }

        var values = new double[series.Count];
        var maxVal = 0.0;
        var peakIdx = -1;
        for (var i = 0; i < series.Count; i++)
        {
            values[i] = ExtractMetricValue(series[i], _metric);
            if (values[i] > maxVal) { maxVal = values[i]; peakIdx = i; }
        }
        var yMax = maxVal > 0 ? maxVal * 1.15 : 1.0;

        var gridPen = UiPaintCache.Pen(Color.FromArgb(Palette.IsDark ? 45 : 32, Palette.Border), 1f, DashStyle.Dot);
        var basePen = UiPaintCache.Pen(Palette.Border);
        for (var s = 0; s <= 3; s++)
        {
            var ratio = s / 3.0;
            var y = _chartPlotRect.Bottom - (int)Math.Round(ratio * _chartPlotRect.Height);
            g.DrawLine(s == 0 ? basePen : gridPen, _chartPlotRect.Left, y, _chartPlotRect.Right, y);
            UiTypography.DrawCrispText(g, s == 0 ? "0" : FormatMetricValue(yMax * ratio, _metric), F(10.5),
                new Rectangle(_chartCardRect.Left + ScalePx(6), y - ScalePx(8), ScalePx(48), ScalePx(16)), Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        var pts = new PointF[series.Count];
        var barW = Math.Max(ScalePx(3), Math.Min(ScalePx(14), _chartPlotRect.Width / Math.Max(1, series.Count) - ScalePx(3)));
        var barBrush = UiPaintCache.Brush(Color.FromArgb(Palette.IsDark ? 42 : 34, accent));
        var actBarBrush = UiPaintCache.Brush(Color.FromArgb(Palette.IsDark ? 120 : 95, accent));
        var ease = UiMotion.EaseOutCubic(_chartAnimT);
        for (var i = 0; i < series.Count; i++)
        {
            var x = series.Count == 1 ? _chartPlotRect.Left + _chartPlotRect.Width / 2f : _chartPlotRect.Left + (float)i / (series.Count - 1) * _chartPlotRect.Width;
            var y = _chartPlotRect.Bottom - (float)(Math.Clamp(values[i] / yMax, 0, 1) * _chartPlotRect.Height * ease);
            pts[i] = new PointF(x, y);
            if (values[i] > 0) g.FillRectangle(_hoveredBucketIndex == i ? actBarBrush : barBrush, x - barW / 2f, y, barW, Math.Max(ScalePx(2), _chartPlotRect.Bottom - y));
        }

        if (pts.Length >= 2 && maxVal > 0)
        {
            using var linePath = BuildSmoothChartPath(pts);
            using var areaPath = (GraphicsPath)linePath.Clone();
            areaPath.AddLine(pts[^1].X, _chartPlotRect.Bottom, pts[0].X, _chartPlotRect.Bottom);
            areaPath.CloseFigure();
            using var areaBrush = new LinearGradientBrush(new Rectangle(_chartPlotRect.Left, _chartPlotRect.Top, Math.Max(1, _chartPlotRect.Width), Math.Max(1, _chartPlotRect.Height)), Color.FromArgb(Palette.IsDark ? 64 : 46, accent), Color.FromArgb(4, accent), LinearGradientMode.Vertical);
            g.FillPath(areaBrush, areaPath);
            g.DrawPath(UiPaintCache.Pen(accent, Math.Max(1.8f, 2f * Dpi / 96f), roundCap: true), linePath);
        }

        var dotBrush = UiPaintCache.Brush(accent);
        var dotRing = UiPaintCache.Pen(Palette.CardBackground, 1.5f);
        for (var i = 0; i < pts.Length; i++)
        {
            if (values[i] <= 0 && _hoveredBucketIndex != i) continue;
            var r = (_hoveredBucketIndex == i || i == peakIdx) ? ScalePx(4.2) : ScalePx(2.8);
            g.FillEllipse(dotBrush, pts[i].X - r, pts[i].Y - r, r * 2, r * 2);
            g.DrawEllipse(dotRing, pts[i].X - r, pts[i].Y - r, r * 2, r * 2);
        }

        if (peakIdx >= 0 && values[peakIdx] > 0 && _hoveredBucketIndex is null)
        {
            var txt = FormatMetricValue(values[peakIdx], _metric);
            var pw = Math.Max(ScalePx(46), TextRenderer.MeasureText(txt, F(10.5)).Width + ScalePx(12));
            var pr = new Rectangle(Math.Clamp((int)pts[peakIdx].X - pw / 2, _chartPlotRect.Left, _chartPlotRect.Right - pw), Math.Max(_chartPlotRect.Top - ScalePx(4), (int)pts[peakIdx].Y - ScalePx(24)), pw, ScalePx(18));
            UiPaintCache.DrawRounded(g, pr, accent, Color.Transparent, ScalePx(6));
            UiTypography.DrawCrispText(g, txt, F(10.5), pr, Color.White, accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        var xStep = Math.Max(1, (int)Math.Ceiling(series.Count / 7.0));
        for (var i = 0; i < series.Count; i++)
        {
            if (i % xStep != 0 && i != series.Count - 1) continue;
            var lx = Math.Clamp((int)pts[i].X - ScalePx(24), _chartCardRect.Left + ScalePx(8), _chartCardRect.Right - ScalePx(54));
            UiTypography.DrawCrispText(g, series[i].Label, F(10.5), new Rectangle(lx, _chartPlotRect.Bottom + ScalePx(6), ScalePx(48), ScalePx(16)), Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        if (_hoveredBucketIndex is { } hi && hi >= 0 && hi < series.Count)
        {
            g.DrawLine(UiPaintCache.Pen(Color.FromArgb(140, accent), 1f, DashStyle.Dash), pts[hi].X, _chartPlotRect.Top, pts[hi].X, _chartPlotRect.Bottom);
            PaintChartTooltip(g, series[hi], pts[hi]);
        }
    }

    private void PaintChartTooltip(Graphics g, TokenUsageBucketPoint b, PointF anchor)
    {
        int tw = ScalePx(212), th = ScalePx(134);
        var tx = (int)anchor.X + ScalePx(14) + tw > _chartCardRect.Right - ScalePx(8) ? (int)anchor.X - tw - ScalePx(14) : (int)anchor.X + ScalePx(14);
        var rect = new Rectangle(Math.Clamp(tx, _chartCardRect.Left + ScalePx(8), _chartCardRect.Right - tw - ScalePx(8)), Math.Clamp(_chartPlotRect.Top + ScalePx(4), _chartCardRect.Top + ScalePx(42), _chartPlotRect.Bottom - th), tw, th);
        var bgSolid = Palette.IsDark ? Color.FromArgb(22, 27, 38) : Color.White;
        UiPaintCache.DrawRounded(g, rect, Palette.IsDark ? Color.FromArgb(245, 22, 27, 38) : Color.FromArgb(248, 255, 255, 255), Palette.Border, ScalePx(8));

        int y = rect.Top + ScalePx(8), rowH = ScalePx(17), innerW = rect.Width - ScalePx(18);
        UiTypography.DrawCrispText(g, _report?.IsHourly == true ? $"{b.DateKey} {b.Label}" : b.DateKey, F(11.5, true), new Rectangle(rect.Left + ScalePx(9), y, innerW, rowH), Palette.TextPrimary, bgSolid, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        y += rowH + ScalePx(3);

        var rows = new (string K, string V)[]
        {
            ("总 Token", TokenUsageService.FormatCompactTokens(b.Tokens.TotalTokens, 2)),
            ("输入 / 缓存", $"{TokenUsageService.FormatCompactTokens(b.Tokens.InputTokens, 1)} / {TokenUsageService.FormatCompactTokens(b.Tokens.CacheTokens, 1)}"),
            ("思考 / 输出", $"{TokenUsageService.FormatCompactTokens(b.Tokens.ThinkingTokens, 1)} / {TokenUsageService.FormatCompactTokens(b.Tokens.OutputTokens, 1)}"),
            ("缓存命中率", b.Tokens.CacheHitRatePercent is { } p ? $"{p:F1}%" : "—"),
            ("轮次 / 会话", $"{b.TurnCount:N0} 轮 · {b.SessionCount} 会话"),
            ("参考费用", TokenUsageService.FormatUsdShort(b.EstimatedCostUsd))
        };
        foreach (var (k, v) in rows)
        {
            UiTypography.DrawCrispText(g, k, F(10.5), new Rectangle(rect.Left + ScalePx(9), y, innerW / 2, rowH), Palette.TextSecondary, bgSolid, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, v, F(10.5), new Rectangle(rect.Left + ScalePx(9) + innerW / 2 - ScalePx(12), y, innerW / 2 + ScalePx(12), rowH), Palette.TextPrimary, bgSolid, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            y += rowH;
        }
    }

    private void PaintModelBreakdownCard(Graphics g)
    {
        UiPaintCache.DrawRounded(g, _modelsCardRect, Palette.CardBackground, Palette.Border, ScalePx(10));
        var models = _report?.ByModel;
        UiTypography.DrawCrispText(g, models is { Count: > 0 } ? $"按模型拆解（共 {models.Count} 个模型）" : "按模型拆解", F(13.5, true), new Rectangle(_modelsCardRect.Left + ScalePx(14), _modelsCardRect.Top + ScalePx(10), ScalePx(280), ScalePx(24)), Palette.TextPrimary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        UiPaintCache.DrawRounded(g, _shareBarRect, Palette.GetTrackBackground(), Color.Transparent, _shareBarRect.Height / 2);
        if (models is { Count: > 0 } && (_report?.Totals.TotalTokens ?? 0) > 0)
        {
            var curX = _shareBarRect.Left;
            for (var i = 0; i < models.Count && curX < _shareBarRect.Right; i++)
            {
                var share = (double)models[i].Tokens.TotalTokens / _report!.Totals.TotalTokens;
                var segW = i == models.Count - 1 ? _shareBarRect.Right - curX : Math.Max(share > 0.005 ? ScalePx(3) : 0, (int)Math.Round(share * _shareBarRect.Width));
                if (segW <= 0) continue;
                g.FillRectangle(UiPaintCache.Brush(ModelSharePalette[i % ModelSharePalette.Length]), curX, _shareBarRect.Top, Math.Min(segW, _shareBarRect.Right - curX), _shareBarRect.Height);
                curX += segW;
            }
        }

        var weights = new[] { 2.6, 0.72, 0.95, 0.85, 0.85, 0.85, 0.90, 0.72, 0.90 };
        var totW = weights.Sum();
        var colX = new (int X, int W)[weights.Length];
        for (int i = 0, x = _modelsListRect.Left; i < weights.Length; i++) { var w = i == weights.Length - 1 ? _modelsListRect.Right - x : (int)Math.Round(_modelsListRect.Width * (weights[i] / totW)); colX[i] = (x, w); x += w; }

        var headers = new[] { "模型", "占比", "总计", "输入", "思考", "输出", "缓存", "轮次", "参考费用" };
        for (var c = 0; c < headers.Length; c++)
            UiTypography.DrawCrispText(g, headers[c], F(10.5), new Rectangle(colX[c].X, _modelsCardRect.Top + ScalePx(54), colX[c].W, ScalePx(18)), Palette.TextSecondary, Palette.CardBackground, (c == 0 ? TextFormatFlags.Left : TextFormatFlags.Right) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        g.DrawLine(UiPaintCache.Pen(Color.FromArgb(40, Palette.Border)), _modelsListRect.Left, _modelsListRect.Top - ScalePx(2), _modelsListRect.Right, _modelsListRect.Top - ScalePx(2));

        if (models is null || models.Count == 0)
        {
            UiTypography.DrawCrispText(g, _isLoading ? "正在统计模型消耗…" : "暂无模型记录", F(11.5), _modelsListRect, Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }

        int rowH = ScalePx(26), dotSz = ScalePx(7), start = Math.Clamp(_modelScrollOffset, 0, Math.Max(0, models.Count - 1)), end = Math.Min(models.Count, start + Math.Max(1, _modelsListRect.Height / rowH));
        for (var i = start; i < end; i++)
        {
            var row = models[i];
            var ry = _modelsListRect.Top + (i - start) * rowH;
            g.FillEllipse(UiPaintCache.Brush(ModelSharePalette[i % ModelSharePalette.Length]), colX[0].X, ry + (rowH - dotSz) / 2, dotSz, dotSz);
            var name = _source == TokenUsageSourceFilter.All ? $"{row.DisplayName} [{(row.SourceTag == "Antigravity" ? "AG" : "Codex")}]" : row.DisplayName;
            UiTypography.DrawCrispText(g, name, F(11.5, true), new Rectangle(colX[0].X + dotSz + ScalePx(6), ry, colX[0].W - dotSz - ScalePx(8), rowH), Palette.TextPrimary, Palette.CardBackground, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            var cells = new[] { $"{row.SharePercent:F1}%", TokenUsageService.FormatCompactTokens(row.Tokens.TotalTokens, 2), TokenUsageService.FormatCompactTokens(row.Tokens.InputTokens, 1), TokenUsageService.FormatCompactTokens(row.Tokens.ThinkingTokens, 1), TokenUsageService.FormatCompactTokens(row.Tokens.OutputTokens, 1), TokenUsageService.FormatCompactTokens(row.Tokens.CacheTokens, 1), row.TurnCount.ToString("N0", CultureInfo.InvariantCulture), TokenUsageService.FormatUsdShort(row.EstimatedCostUsd) };
            for (var c = 0; c < cells.Length; c++)
                UiTypography.DrawCrispText(g, cells[c], F(11.5, c == 1), new Rectangle(colX[c + 1].X, ry, colX[c + 1].W, rowH), c == 1 ? Palette.TextPrimary : Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void DrawPill(Graphics g, Rectangle rect, string text, bool active, bool hovered, Color accent, bool compact = false)
    {
        var bg = active ? accent : hovered ? Palette.CardHover : Palette.CardBackground;
        UiPaintCache.DrawRounded(g, rect, bg, active ? accent : Palette.Border, ScalePx(compact ? 6 : 8));
        UiTypography.DrawCrispText(g, text, compact ? (active ? F(11.5, true) : F(10.5)) : F(11.5, active), rect, active ? Color.White : Palette.TextPrimary, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private static GraphicsPath BuildSmoothChartPath(PointF[] pts)
    {
        var path = new GraphicsPath();
        if (pts.Length < 2) return path;
        path.StartFigure();
        for (var i = 0; i < pts.Length - 1; i++)
        {
            var (p0, p1, p2, p3) = (i > 0 ? pts[i - 1] : pts[i], pts[i], pts[i + 1], i + 2 < pts.Length ? pts[i + 2] : pts[i + 1]);
            path.AddBezier(p1,
                new PointF(p1.X + (p2.X - p0.X) / 6f, Math.Clamp(p1.Y + (p2.Y - p0.Y) / 6f, Math.Min(p1.Y, p2.Y), Math.Max(p1.Y, p2.Y))),
                new PointF(p2.X - (p3.X - p1.X) / 6f, Math.Clamp(p2.Y - (p3.Y - p1.Y) / 6f, Math.Min(p1.Y, p2.Y), Math.Max(p1.Y, p2.Y))),
                p2);
        }
        return path;
    }

    private static double ExtractMetricValue(TokenUsageBucketPoint b, TrendMetric m) => m switch
    {
        TrendMetric.Input => b.Tokens.InputTokens, TrendMetric.Thinking => b.Tokens.ThinkingTokens,
        TrendMetric.Output => b.Tokens.OutputTokens, TrendMetric.Cache => b.Tokens.CacheTokens,
        TrendMetric.Turns => b.TurnCount, TrendMetric.Cost => b.EstimatedCostUsd, _ => b.Tokens.TotalTokens
    };

    private static string FormatMetricValue(double v, TrendMetric m) => m switch
    {
        TrendMetric.Cost => TokenUsageService.FormatUsdShort(v),
        TrendMetric.Turns => Math.Round(v).ToString("N0", CultureInfo.InvariantCulture),
        _ => TokenUsageService.FormatCompactTokens((ulong)Math.Max(0, Math.Round(v)), 1)
    };

    private static string GetMetricLabel(TrendMetric m) => m switch
    {
        TrendMetric.Input => "输入", TrendMetric.Thinking => "思考", TrendMetric.Output => "输出",
        TrendMetric.Cache => "缓存", TrendMetric.Turns => "轮次", TrendMetric.Cost => "费用", _ => "总计"
    };
}
