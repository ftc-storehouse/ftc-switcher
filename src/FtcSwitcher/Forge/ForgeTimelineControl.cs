using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Forge;

internal sealed record TimelineSegmentItem(
    NineTrackKind Track,
    string ItemId,
    string Label,
    string Subtitle,
    long StartUs,
    long EndUs,
    bool IsEditable);

internal sealed record TimelineSegmentMoveEventArgs(
    NineTrackKind Track,
    string ItemId,
    long OldStartUs,
    long OldEndUs,
    long NewStartUs,
    long NewEndUs);

internal sealed record TimelineLockedTrackEventArgs(
    NineTrackKind Track,
    string TrackDisplayName,
    string Message);

internal sealed record TimelinePlayheadEventArgs(
    long PositionUs,
    bool IsSilentScrub,
    int FiredEventCount);

/// <summary>
/// Lightweight custom-drawn 9-track Forge timeline control (zero NuGet, strictly managed GDI resources).
/// Visually separates the 3 editable tracks (Motion / Vfx / Camera) from the 6 read-only template locked
/// tracks (Expression / Weapon / Lighting / Time / DesktopInteraction / Audio), renders integer
/// microsecond/second ruler ticks, the 2.92s (2,920,000 us) red impact line, and the playhead cursor.
/// Supports silent Seek (no event re-dispatch), segment selection/dragging, locked-track interception,
/// and handleless offscreen rendering for deterministic automated tests.
/// </summary>
internal sealed class ForgeTimelineControl : Control
{
    public const string LockedTrackNoticePrefix = "P3 首版锁定模板轨";

    private static readonly NineTrackKind[] EditableTrackOrder =
    [
        NineTrackKind.Motion,
        NineTrackKind.Vfx,
        NineTrackKind.Camera
    ];

    private static readonly NineTrackKind[] LockedTrackOrder =
    [
        NineTrackKind.Expression,
        NineTrackKind.Weapon,
        NineTrackKind.Lighting,
        NineTrackKind.Time,
        NineTrackKind.DesktopInteraction,
        NineTrackKind.Audio
    ];

    private static readonly NineTrackKind[] DisplayTrackOrder =
    [
        NineTrackKind.Motion,
        NineTrackKind.Vfx,
        NineTrackKind.Camera,
        NineTrackKind.Expression,
        NineTrackKind.Weapon,
        NineTrackKind.Lighting,
        NineTrackKind.Time,
        NineTrackKind.DesktopInteraction,
        NineTrackKind.Audio
    ];

    private SwitcherPalette _palette;
    private NineTrackWork? _work;
    private NineTrackClockPlayer? _clockPlayer;
    private long _playheadUs;
    private TimelineSegmentItem? _selectedSegment;
    private TimelineSegmentItem? _draggingSegment;
    private int _dragStartMouseX;
    private long _dragOrigStartUs;
    private long _dragOrigEndUs;
    private long _dragPreviewStartUs;
    private long _dragPreviewEndUs;
    private bool _isScrubbing;
    private string _lastLockedTrackMessage = string.Empty;
    private int _paintCount;

    // Control-owned fonts (disposed cleanly on DPI change and Dispose).
    private int _cachedFontDpi;
    private Font? _fontHeader;
    private Font? _fontBody;
    private Font? _fontMicro;
    private Font? _fontMono;

    public event Action<TimelinePlayheadEventArgs>? PlayheadChanged;
    public event Action<TimelineSegmentItem?>? SegmentSelected;
    public event Action<TimelineSegmentMoveEventArgs>? SegmentMoved;
    public event Action<TimelineLockedTrackEventArgs>? LockedTrackClicked;

    public ForgeTimelineControl(SwitcherPalette? palette = null)
    {
        _palette = palette ?? ModernFormBase.GlobalPalette;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable,
            true);
        UpdateStyles();
        BackColor = _palette.CardBackground;
        ForeColor = _palette.TextPrimary;
        MinimumSize = new Size(420, 260);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public NineTrackWork? Work
    {
        get => _work;
        set => SetWork(value);
    }

    public NineTrackClockPlayer? ClockPlayer => _clockPlayer;
    public long PlayheadUs => _playheadUs;
    public TimelineSegmentItem? SelectedSegment => _selectedSegment;
    public string LastLockedTrackMessage => _lastLockedTrackMessage;
    public int PaintCount => _paintCount;
    public bool IsDraggingSegment => _draggingSegment is not null;
    public bool IsScrubbing => _isScrubbing;

    public static IReadOnlyList<NineTrackKind> OrderedTracks => DisplayTrackOrder;

    public void ApplyPalette(SwitcherPalette palette)
    {
        _palette = palette ?? SwitcherPalette.Dark;
        BackColor = _palette.CardBackground;
        ForeColor = _palette.TextPrimary;
        if (IsHandleCreated) Invalidate();
    }

    public void SetWork(NineTrackWork? work, bool preservePlayhead = true)
    {
        _work = work;
        _clockPlayer = work is null ? null : new NineTrackClockPlayer(work, $"forge_ui_{work.WorkId}");
        long maxUs = work?.DurationUs ?? 0L;
        _playheadUs = preservePlayhead && maxUs > 0 ? Math.Clamp(_playheadUs, 0L, maxUs) : 0L;
        if (_clockPlayer is not null && _playheadUs > 0)
            _clockPlayer.Seek(_playheadUs, resetPhysics: true);

        // Keep selection if the same segment still exists on an editable track.
        if (_selectedSegment is not null && work is not null)
        {
            var refreshed = GetSegmentsForTrack(work, _selectedSegment.Track)
                .FirstOrDefault(s => string.Equals(s.ItemId, _selectedSegment.ItemId, StringComparison.Ordinal));
            _selectedSegment = refreshed;
        }
        else
        {
            _selectedSegment = null;
        }

        _draggingSegment = null;
        _isScrubbing = false;
        if (IsHandleCreated) Invalidate();
    }

    /// <summary>
    /// Silently repositions the playhead and backing <see cref="NineTrackClockPlayer"/> without
    /// firing or re-dispatching one-shot timeline events (per 02 §4).
    /// </summary>
    public void SeekSilent(long targetUs)
    {
        long durationUs = EffectiveDurationUs();
        long clamped = durationUs > 0 ? Math.Clamp(targetUs, 0L, durationUs) : 0L;
        _playheadUs = clamped;
        _clockPlayer?.Seek(clamped, resetPhysics: true);
        int firedCount = _clockPlayer?.FiredEventCount ?? 0;
        PlayheadChanged?.Invoke(new TimelinePlayheadEventArgs(clamped, IsSilentScrub: true, FiredEventCount: firedCount));
        if (IsHandleCreated) Invalidate();
    }

    public bool TrySelectSegment(NineTrackKind track, string itemId)
    {
        if (_work is null || string.IsNullOrWhiteSpace(itemId))
            return false;

        if (!ForgeLockedTrackTemplateCatalog.IsTrackEditable(track))
        {
            RaiseLockedTrackIntercept(track);
            return false;
        }

        var found = GetSegmentsForTrack(_work, track)
            .FirstOrDefault(s => string.Equals(s.ItemId, itemId, StringComparison.Ordinal));
        if (found is null)
            return false;

        _selectedSegment = found;
        SegmentSelected?.Invoke(_selectedSegment);
        if (IsHandleCreated) Invalidate();
        return true;
    }

    /// <summary>
    /// Programmatic click helper matching exact mouse-down hit-test logic for deterministic UI testing.
    /// </summary>
    public void SimulateClickAt(Point clientPoint, Rectangle? boundsOverride = null)
    {
        var bounds = boundsOverride ?? EffectiveBounds();
        var layout = ComputeLayout(bounds, EffectiveDpi());

        if (layout.RulerTimelineRect.Contains(clientPoint))
        {
            SeekSilent(XToTimeUs(clientPoint.X, layout));
            return;
        }

        if (TryHitTestTrack(clientPoint, layout, out var track))
        {
            if (!ForgeLockedTrackTemplateCatalog.IsTrackEditable(track))
            {
                RaiseLockedTrackIntercept(track);
                return;
            }

            var seg = HitTestSegmentCore(clientPoint, layout);
            if (seg is not null)
            {
                _selectedSegment = seg;
                SegmentSelected?.Invoke(seg);
                if (IsHandleCreated) Invalidate();
                return;
            }

            if (clientPoint.X >= layout.TimelineLeft && clientPoint.X <= layout.TimelineRight)
            {
                _selectedSegment = null;
                SegmentSelected?.Invoke(null);
                SeekSilent(XToTimeUs(clientPoint.X, layout));
            }
        }
    }

    /// <summary>
    /// Programmatically moves an editable segment by <paramref name="deltaUs"/> (clamped to [0, DurationUs])
    /// and raises <see cref="SegmentMoved"/>; rejects locked tracks with the locked-track notice.
    /// </summary>
    public bool SimulateSegmentDrag(NineTrackKind track, string itemId, long deltaUs)
    {
        if (_work is null || string.IsNullOrWhiteSpace(itemId))
            return false;

        if (!ForgeLockedTrackTemplateCatalog.IsTrackEditable(track))
        {
            RaiseLockedTrackIntercept(track);
            return false;
        }

        var seg = GetSegmentsForTrack(_work, track)
            .FirstOrDefault(s => string.Equals(s.ItemId, itemId, StringComparison.Ordinal));
        if (seg is null)
            return false;

        _selectedSegment = seg;
        SegmentSelected?.Invoke(seg);

        long len = seg.EndUs - seg.StartUs;
        long maxStart = Math.Max(0L, _work.DurationUs - len);
        long newStart = Math.Clamp(seg.StartUs + deltaUs, 0L, maxStart);
        long newEnd = newStart + len;
        if (newStart == seg.StartUs && newEnd == seg.EndUs)
            return false;

        SegmentMoved?.Invoke(new TimelineSegmentMoveEventArgs(track, seg.ItemId, seg.StartUs, seg.EndUs, newStart, newEnd));
        if (IsHandleCreated) Invalidate();
        return true;
    }

    public bool TryHitTestTrack(Point clientPoint, out NineTrackKind track, Rectangle? boundsOverride = null)
    {
        var layout = ComputeLayout(boundsOverride ?? EffectiveBounds(), EffectiveDpi());
        return TryHitTestTrack(clientPoint, layout, out track);
    }

    public TimelineSegmentItem? HitTestSegment(Point clientPoint, Rectangle? boundsOverride = null)
    {
        var layout = ComputeLayout(boundsOverride ?? EffectiveBounds(), EffectiveDpi());
        return HitTestSegmentCore(clientPoint, layout);
    }

    public Rectangle GetRulerRect(Rectangle? boundsOverride = null) =>
        ComputeLayout(boundsOverride ?? EffectiveBounds(), EffectiveDpi()).RulerTimelineRect;

    public Rectangle GetTrackRowRect(NineTrackKind track, Rectangle? boundsOverride = null)
    {
        var layout = ComputeLayout(boundsOverride ?? EffectiveBounds(), EffectiveDpi());
        return layout.TrackRows.TryGetValue(track, out var rect) ? rect : Rectangle.Empty;
    }

    public Rectangle GetSegmentRect(NineTrackKind track, string itemId, Rectangle? boundsOverride = null)
    {
        if (_work is null) return Rectangle.Empty;
        var layout = ComputeLayout(boundsOverride ?? EffectiveBounds(), EffectiveDpi());
        if (!layout.TrackRows.TryGetValue(track, out var rowRect)) return Rectangle.Empty;
        var seg = GetSegmentsForTrack(_work, track)
            .FirstOrDefault(s => string.Equals(s.ItemId, itemId, StringComparison.Ordinal));
        if (seg is null) return Rectangle.Empty;
        return ComputeSegmentBounds(seg.StartUs, seg.EndUs, rowRect, layout);
    }

    /// <summary>
    /// Handleless, offscreen-safe rendering entrypoint. Strictly disposes all temporary GDI+ Pens,
    /// Brushes, GraphicsPaths, and StringFormats before returning.
    /// </summary>
    public void RenderToGraphics(Graphics g, Rectangle bounds)
    {
        ArgumentNullException.ThrowIfNull(g);
        if (bounds.Width <= 10 || bounds.Height <= 10)
            return;

        int dpi = EffectiveDpi();
        EnsureOwnedFonts(dpi);
        var layout = ComputeLayout(bounds, dpi);
        long durationUs = EffectiveDurationUs();

        var prevSmooth = g.SmoothingMode;
        var prevTextHint = g.TextRenderingHint;
        var prevPixel = g.PixelOffsetMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        try
        {
            using var bgBrush = new SolidBrush(_palette.CardBackground);
            using var surfaceBrush = new SolidBrush(_palette.Surface);
            using var lockedLaneBrush = new SolidBrush(SwitcherPalette.BlendColor(
                _palette.Surface, _palette.Border, _palette.IsDark ? 0.24 : 0.30));
            using var headerEditableBrush = new SolidBrush(SwitcherPalette.BlendColor(
                _palette.CardBackground, _palette.AccentAntigravity, _palette.IsDark ? 0.10 : 0.05));
            using var headerLockedBrush = new SolidBrush(SwitcherPalette.BlendColor(
                _palette.CardBackground, _palette.Border, _palette.IsDark ? 0.22 : 0.25));
            using var dividerBrush = new SolidBrush(SwitcherPalette.BlendColor(
                _palette.Surface, _palette.WarningDot, _palette.IsDark ? 0.16 : 0.12));
            using var borderPen = new Pen(_palette.Border, 1f);
            using var gridPen = new Pen(Color.FromArgb(_palette.IsDark ? 52 : 64, _palette.Border), 1f);
            using var subGridPen = new Pen(Color.FromArgb(_palette.IsDark ? 28 : 34, _palette.Border), 1f);
            using var textPrimaryBrush = new SolidBrush(_palette.TextPrimary);
            using var textSecondaryBrush = new SolidBrush(_palette.TextSecondary);
            using var sfLeft = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter
            };
            using var sfCenter = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter
            };
            using var sfRight = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Far,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter
            };

            // 1. Outer background & border
            g.FillRectangle(bgBrush, bounds);

            // 2. Top ruler area
            g.FillRectangle(surfaceBrush, layout.RulerFullRect);
            g.DrawLine(borderPen, layout.RulerFullRect.Left, layout.RulerFullRect.Bottom - 1,
                layout.RulerFullRect.Right, layout.RulerFullRect.Bottom - 1);
            g.DrawLine(borderPen, layout.TimelineLeft, bounds.Top, layout.TimelineLeft, layout.FooterRect.Top);

            var rulerHeaderRect = new Rectangle(bounds.Left + Scale(10, dpi), layout.RulerFullRect.Top,
                Math.Max(20, layout.HeaderWidth - Scale(14, dpi)), layout.RulerFullRect.Height);
            g.DrawString("九轨时间轴 (整数 μs)", _fontHeader!, textPrimaryBrush, rulerHeaderRect, sfLeft);

            // Draw ruler ticks & vertical gridlines
            long majorStepUs = ChooseMajorTickStepUs(durationUs);
            long subStepUs = Math.Max(50_000L, majorStepUs / 4L);
            if (durationUs > 0)
            {
                for (long t = 0; t <= durationUs; t += subStepUs)
                {
                    int x = TimeUsToX(t, layout);
                    bool isMajor = (t % majorStepUs == 0) || t == durationUs;
                    if (isMajor)
                    {
                        g.DrawLine(gridPen, x, layout.RulerFullRect.Bottom, x, layout.FooterRect.Top);
                        g.DrawLine(borderPen, x, layout.RulerFullRect.Bottom - Scale(10, dpi), x, layout.RulerFullRect.Bottom);

                        string secLabel = $"{t / 1_000_000.0:0.00}s";
                        string usLabel = $"{t:N0}us";
                        var secRect = new Rectangle(x + 2, layout.RulerFullRect.Top + 1, Scale(62, dpi), Scale(14, dpi));
                        var usRect = new Rectangle(x + 2, layout.RulerFullRect.Top + Scale(15, dpi), Scale(74, dpi), Scale(13, dpi));
                        if (secRect.Right <= layout.RulerFullRect.Right + 4)
                        {
                            g.DrawString(secLabel, _fontMono!, textPrimaryBrush, secRect, sfLeft);
                            g.DrawString(usLabel, _fontMicro!, textSecondaryBrush, usRect, sfLeft);
                        }
                    }
                    else
                    {
                        g.DrawLine(subGridPen, x, layout.RulerFullRect.Bottom, x, layout.FooterRect.Top);
                        g.DrawLine(gridPen, x, layout.RulerFullRect.Bottom - Scale(5, dpi), x, layout.RulerFullRect.Bottom);
                    }
                }
            }

            // 3. Draw 3 editable track rows
            foreach (var track in EditableTrackOrder)
            {
                DrawTrackRow(g, track, isEditable: true, layout, dpi,
                    headerEditableBrush, bgBrush, borderPen, textPrimaryBrush, textSecondaryBrush, sfLeft, sfCenter);
            }

            // 4. Divider strip between editable 3 tracks and 6 locked template tracks
            g.FillRectangle(dividerBrush, layout.DividerRect);
            g.DrawLine(borderPen, layout.DividerRect.Left, layout.DividerRect.Top, layout.DividerRect.Right, layout.DividerRect.Top);
            g.DrawLine(borderPen, layout.DividerRect.Left, layout.DividerRect.Bottom - 1, layout.DividerRect.Right, layout.DividerRect.Bottom - 1);
            using (var divTextBrush = new SolidBrush(_palette.IsDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(146, 64, 14)))
            {
                var divTextRect = new Rectangle(layout.DividerRect.Left + Scale(10, dpi), layout.DividerRect.Top,
                    Math.Max(20, layout.DividerRect.Width - Scale(20, dpi)), layout.DividerRect.Height);
                g.DrawString("锁定模板区 · 以下 6 轨由只读模板填充（P3 首版仅开放 Motion / VFX / Camera 三轨编辑）",
                    _fontMicro!, divTextBrush, divTextRect, sfLeft);
            }

            // 5. Draw 6 read-only template locked tracks
            foreach (var track in LockedTrackOrder)
            {
                DrawTrackRow(g, track, isEditable: false, layout, dpi,
                    headerLockedBrush, lockedLaneBrush, borderPen, textPrimaryBrush, textSecondaryBrush, sfLeft, sfCenter);
            }

            // 6. Draw named markers (highlighting 2.92s / 2,920,000 us impact red line)
            DrawImpactAndMarkers(g, layout, dpi, sfCenter);

            // 7. Draw playhead cursor
            DrawPlayhead(g, layout, dpi, sfCenter);

            // 8. Draw bottom footer bar
            g.FillRectangle(surfaceBrush, layout.FooterRect);
            g.DrawLine(borderPen, layout.FooterRect.Left, layout.FooterRect.Top, layout.FooterRect.Right, layout.FooterRect.Top);

            long impactUs = ResolveImpactMarkerUs();
            string leftStatus = $"主时钟 {_playheadUs / 1_000_000.0:0.000}s ({_playheadUs:N0} us) / 总时长 {durationUs / 1_000_000.0:0.000}s ({durationUs:N0} us)  |  命中红线 {impactUs / 1_000_000.0:0.00}s ({impactUs:N0} us)";
            var footLeftRect = new Rectangle(layout.FooterRect.Left + Scale(10, dpi), layout.FooterRect.Top,
                (int)(layout.FooterRect.Width * 0.62), layout.FooterRect.Height);
            g.DrawString(leftStatus, _fontMono!, textSecondaryBrush, footLeftRect, sfLeft);

            string rightStatus = !string.IsNullOrEmpty(_lastLockedTrackMessage)
                ? _lastLockedTrackMessage
                : (_selectedSegment is not null
                    ? $"已选 [{GetTrackDisplayName(_selectedSegment.Track)}] {_selectedSegment.ItemId} [{_selectedSegment.StartUs:N0}, {_selectedSegment.EndUs:N0}) us"
                    : "提示：拖动标尺静音 Seek · 拖动三轨片段调整起止时间");
            var footRightRect = new Rectangle(footLeftRect.Right + Scale(6, dpi), layout.FooterRect.Top,
                Math.Max(20, layout.FooterRect.Right - footLeftRect.Right - Scale(16, dpi)), layout.FooterRect.Height);
            Color rightCol = !string.IsNullOrEmpty(_lastLockedTrackMessage)
                ? Color.FromArgb(239, 68, 68)
                : _palette.AccentAntigravity;
            using (var rightBrush = new SolidBrush(rightCol))
                g.DrawString(rightStatus, _fontMicro!, rightBrush, footRightRect, sfRight);

            // Outer border
            g.DrawRectangle(borderPen, bounds.Left, bounds.Top, bounds.Width - 1, bounds.Height - 1);
            _paintCount++;
        }
        finally
        {
            g.SmoothingMode = prevSmooth;
            g.TextRenderingHint = prevTextHint;
            g.PixelOffsetMode = prevPixel;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        RenderToGraphics(e.Graphics, ClientRectangle);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        DisposeOwnedFonts();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();

        var layout = ComputeLayout(EffectiveBounds(), EffectiveDpi());
        if (layout.RulerTimelineRect.Contains(e.Location))
        {
            _isScrubbing = true;
            Capture = true;
            SeekSilent(XToTimeUs(e.X, layout));
            return;
        }

        if (TryHitTestTrack(e.Location, layout, out var track))
        {
            if (!ForgeLockedTrackTemplateCatalog.IsTrackEditable(track))
            {
                RaiseLockedTrackIntercept(track);
                return;
            }

            var seg = HitTestSegmentCore(e.Location, layout);
            if (seg is not null)
            {
                _lastLockedTrackMessage = string.Empty;
                _selectedSegment = seg;
                _draggingSegment = seg;
                _dragStartMouseX = e.X;
                _dragOrigStartUs = seg.StartUs;
                _dragOrigEndUs = seg.EndUs;
                _dragPreviewStartUs = seg.StartUs;
                _dragPreviewEndUs = seg.EndUs;
                Capture = true;
                SegmentSelected?.Invoke(seg);
                Invalidate();
                return;
            }

            if (e.X >= layout.TimelineLeft && e.X <= layout.TimelineRight)
            {
                _lastLockedTrackMessage = string.Empty;
                _selectedSegment = null;
                SegmentSelected?.Invoke(null);
                _isScrubbing = true;
                Capture = true;
                SeekSilent(XToTimeUs(e.X, layout));
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var layout = ComputeLayout(EffectiveBounds(), EffectiveDpi());

        if (_isScrubbing)
        {
            SeekSilent(XToTimeUs(e.X, layout));
            return;
        }

        if (_draggingSegment is not null && _work is not null)
        {
            long durationUs = EffectiveDurationUs();
            int timelineW = Math.Max(1, layout.TimelineWidth);
            long deltaUs = (long)Math.Round((double)(e.X - _dragStartMouseX) * durationUs / timelineW, MidpointRounding.AwayFromZero);
            // Snap to 10,000 us (10 ms) steps for clean integer microsecond alignment.
            deltaUs = (deltaUs / 10_000L) * 10_000L;
            long len = _dragOrigEndUs - _dragOrigStartUs;
            long maxStart = Math.Max(0L, durationUs - len);
            _dragPreviewStartUs = Math.Clamp(_dragOrigStartUs + deltaUs, 0L, maxStart);
            _dragPreviewEndUs = _dragPreviewStartUs + len;
            Invalidate();
            return;
        }

        if (layout.RulerTimelineRect.Contains(e.Location))
        {
            Cursor = Cursors.Hand;
        }
        else if (TryHitTestTrack(e.Location, layout, out var track))
        {
            if (!ForgeLockedTrackTemplateCatalog.IsTrackEditable(track))
                Cursor = Cursors.No;
            else
                Cursor = HitTestSegmentCore(e.Location, layout) is not null ? Cursors.SizeWE : Cursors.Default;
        }
        else
        {
            Cursor = Cursors.Default;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        if (_isScrubbing)
        {
            _isScrubbing = false;
            Capture = false;
            Invalidate();
            return;
        }

        if (_draggingSegment is not null)
        {
            var seg = _draggingSegment;
            long oldStart = _dragOrigStartUs;
            long oldEnd = _dragOrigEndUs;
            long newStart = _dragPreviewStartUs;
            long newEnd = _dragPreviewEndUs;
            _draggingSegment = null;
            Capture = false;

            if (newStart != oldStart || newEnd != oldEnd)
            {
                SegmentMoved?.Invoke(new TimelineSegmentMoveEventArgs(
                    seg.Track, seg.ItemId, oldStart, oldEnd, newStart, newEnd));
            }
            Invalidate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeOwnedFonts();
        }
        base.Dispose(disposing);
    }

    private void DrawTrackRow(
        Graphics g,
        NineTrackKind track,
        bool isEditable,
        TimelineLayout layout,
        int dpi,
        SolidBrush headerBrush,
        SolidBrush laneBrush,
        Pen borderPen,
        SolidBrush textPrimaryBrush,
        SolidBrush textSecondaryBrush,
        StringFormat sfLeft,
        StringFormat sfCenter)
    {
        if (!layout.TrackRows.TryGetValue(track, out var rowRect)) return;

        var headerRect = new Rectangle(layout.Bounds.Left, rowRect.Top, layout.HeaderWidth, rowRect.Height);
        var laneRect = new Rectangle(layout.TimelineLeft, rowRect.Top, layout.Bounds.Right - layout.TimelineLeft, rowRect.Height);

        g.FillRectangle(headerBrush, headerRect);
        g.FillRectangle(laneBrush, laneRect);

        // Subtle diagonal lock hatching on read-only locked track lanes
        if (!isEditable)
        {
            using var hatchPen = new Pen(Color.FromArgb(_palette.IsDark ? 18 : 22, _palette.Border), 1f);
            int step = Scale(16, dpi);
            for (int x = laneRect.Left - rowRect.Height; x < laneRect.Right; x += step)
                g.DrawLine(hatchPen, x, laneRect.Bottom, x + rowRect.Height, laneRect.Top);
        }

        // Left colored accent indicator bar on editable tracks, padlock icon on locked tracks
        Color trackAccent = GetTrackAccentColor(track, isEditable);
        if (isEditable)
        {
            using var accentBrush = new SolidBrush(trackAccent);
            g.FillRectangle(accentBrush, headerRect.Left + 2, headerRect.Top + 3, Scale(4, dpi), Math.Max(4, headerRect.Height - 6));
        }
        else
        {
            var lockRect = new Rectangle(headerRect.Left + Scale(8, dpi), headerRect.Top + (headerRect.Height - Scale(12, dpi)) / 2, Scale(10, dpi), Scale(12, dpi));
            DrawPadlockIcon(g, lockRect, _palette.TextSecondary);
        }

        // Track name & editable/locked badge
        int badgeW = Scale(40, dpi);
        int badgeH = Math.Min(headerRect.Height - 6, Scale(16, dpi));
        var badgeRect = new Rectangle(headerRect.Right - badgeW - Scale(6, dpi), headerRect.Top + (headerRect.Height - badgeH) / 2, badgeW, badgeH);
        int nameLeft = headerRect.Left + (isEditable ? Scale(12, dpi) : Scale(22, dpi));
        var nameRect = new Rectangle(nameLeft, headerRect.Top, Math.Max(16, badgeRect.Left - nameLeft - 4), headerRect.Height);

        g.DrawString(GetTrackDisplayName(track), isEditable ? _fontBody! : _fontMicro!,
            isEditable ? textPrimaryBrush : textSecondaryBrush, nameRect, sfLeft);

        Color badgeBg = isEditable
            ? Color.FromArgb(_palette.IsDark ? 55 : 36, trackAccent)
            : Color.FromArgb(_palette.IsDark ? 50 : 45, _palette.Border);
        Color badgeFg = isEditable ? trackAccent : _palette.TextSecondary;
        using (var badgePath = GraphicsPaths.RoundedRect(badgeRect, Scale(4, dpi)))
        using (var badgeFill = new SolidBrush(badgeBg))
        using (var badgeTextBrush = new SolidBrush(badgeFg))
        {
            g.FillPath(badgeFill, badgePath);
            g.DrawString(isEditable ? "可编辑" : "锁定", _fontMicro!, badgeTextBrush, badgeRect, sfCenter);
        }

        // Track segments
        if (_work is not null)
        {
            var segments = GetSegmentsForTrack(_work, track);
            foreach (var seg in segments)
            {
                bool isBeingDragged = _draggingSegment is not null
                    && _draggingSegment.Track == seg.Track
                    && string.Equals(_draggingSegment.ItemId, seg.ItemId, StringComparison.Ordinal);
                long sUs = isBeingDragged ? _dragPreviewStartUs : seg.StartUs;
                long eUs = isBeingDragged ? _dragPreviewEndUs : seg.EndUs;

                var segRect = ComputeSegmentBounds(sUs, eUs, rowRect, layout);
                if (segRect.Width < 3) segRect.Width = 3;

                bool isSelected = _selectedSegment is not null
                    && _selectedSegment.Track == seg.Track
                    && string.Equals(_selectedSegment.ItemId, seg.ItemId, StringComparison.Ordinal);

                Color segFill = isEditable
                    ? SwitcherPalette.BlendColor(_palette.CardBackground, trackAccent, isSelected ? (_palette.IsDark ? 0.50 : 0.34) : (_palette.IsDark ? 0.32 : 0.20))
                    : SwitcherPalette.BlendColor(_palette.Surface, trackAccent, _palette.IsDark ? 0.16 : 0.12);
                Color segBorder = isSelected
                    ? Color.FromArgb(255, 251, 191, 36)
                    : (isEditable ? trackAccent : Color.FromArgb(135, _palette.Border));

                using var segPath = GraphicsPaths.RoundedRect(segRect, Scale(5, dpi));
                using var segFillBrush = new SolidBrush(segFill);
                using var segBorderPen = new Pen(segBorder, isSelected ? 2f : 1f);
                g.FillPath(segFillBrush, segPath);
                g.DrawPath(segBorderPen, segPath);

                if (segRect.Width >= Scale(28, dpi))
                {
                    var textRect = Rectangle.Inflate(segRect, -4, -1);
                    string caption = string.IsNullOrEmpty(seg.Subtitle) ? seg.Label : $"{seg.Label} · {seg.Subtitle}";
                    using var segTextBrush = new SolidBrush(isEditable ? _palette.TextPrimary : _palette.TextSecondary);
                    g.DrawString(caption, _fontMicro!, segTextBrush, textRect, sfLeft);
                }
            }
        }

        // Bottom row divider
        g.DrawLine(borderPen, layout.Bounds.Left, rowRect.Bottom - 1, layout.Bounds.Right, rowRect.Bottom - 1);
    }

    private void DrawImpactAndMarkers(Graphics g, TimelineLayout layout, int dpi, StringFormat sfCenter)
    {
        long durationUs = EffectiveDurationUs();
        if (durationUs <= 0) return;

        // Always draw canonical 2.92s impact red line (or the work's "impact" marker if present).
        long impactUs = ResolveImpactMarkerUs();
        if (impactUs >= 0 && impactUs <= durationUs)
        {
            int ix = TimeUsToX(impactUs, layout);
            Color impactRed = Color.FromArgb(239, 68, 68);
            using var redPen = new Pen(impactRed, 1.8f);
            using var redGlowPen = new Pen(Color.FromArgb(55, impactRed), 5f);
            using var redBrush = new SolidBrush(impactRed);
            using var whiteBrush = new SolidBrush(Color.White);

            g.DrawLine(redGlowPen, ix, layout.RulerFullRect.Bottom, ix, layout.FooterRect.Top);
            g.DrawLine(redPen, ix, layout.RulerFullRect.Top + Scale(14, dpi), ix, layout.FooterRect.Top);

            string tag = $"命中 {impactUs / 1_000_000.0:0.00}s";
            int pillW = Scale(68, dpi);
            int pillH = Scale(15, dpi);
            int pillX = Math.Clamp(ix - pillW / 2, layout.TimelineLeft + 2, Math.Max(layout.TimelineLeft + 2, layout.TimelineRight - pillW - 2));
            var pillRect = new Rectangle(pillX, layout.RulerFullRect.Top + 1, pillW, pillH);
            using var pillPath = GraphicsPaths.RoundedRect(pillRect, Scale(4, dpi));
            g.FillPath(redBrush, pillPath);
            g.DrawString(tag, _fontMicro!, whiteBrush, pillRect, sfCenter);
        }

        // Draw any additional custom markers in amber
        if (_work?.MarkersUs is not null)
        {
            using var amberPen = new Pen(Color.FromArgb(245, 158, 11), 1.2f) { DashStyle = DashStyle.Dash };
            foreach (var kv in _work.MarkersUs)
            {
                if (string.Equals(kv.Key, "impact", StringComparison.OrdinalIgnoreCase)) continue;
                if (kv.Value < 0 || kv.Value > durationUs) continue;
                int mx = TimeUsToX(kv.Value, layout);
                g.DrawLine(amberPen, mx, layout.RulerFullRect.Bottom, mx, layout.FooterRect.Top);
            }
        }
    }

    private void DrawPlayhead(Graphics g, TimelineLayout layout, int dpi, StringFormat sfCenter)
    {
        long durationUs = EffectiveDurationUs();
        if (durationUs <= 0) return;

        int px = TimeUsToX(Math.Clamp(_playheadUs, 0L, durationUs), layout);
        Color headColor = _palette.AccentAntigravity;
        using var linePen = new Pen(headColor, 1.8f);
        using var headBrush = new SolidBrush(headColor);
        using var whiteBrush = new SolidBrush(Color.White);

        g.DrawLine(linePen, px, layout.RulerFullRect.Bottom - Scale(6, dpi), px, layout.FooterRect.Top);

        int halfW = Scale(6, dpi);
        int tipY = layout.RulerFullRect.Bottom;
        int topY = tipY - Scale(9, dpi);
        Point[] tri =
        [
            new(px - halfW, topY),
            new(px + halfW, topY),
            new(px, tipY)
        ];
        g.FillPolygon(headBrush, tri);

        if (_isScrubbing)
        {
            int badgeW = Scale(78, dpi);
            int badgeH = Scale(16, dpi);
            int bx = Math.Clamp(px - badgeW / 2, layout.TimelineLeft + 2, Math.Max(layout.TimelineLeft + 2, layout.TimelineRight - badgeW - 2));
            var badgeRect = new Rectangle(bx, layout.RulerFullRect.Bottom + 3, badgeW, badgeH);
            using var path = GraphicsPaths.RoundedRect(badgeRect, Scale(4, dpi));
            g.FillPath(headBrush, path);
            g.DrawString($"静音 {_playheadUs / 1_000_000.0:0.00}s", _fontMicro!, whiteBrush, badgeRect, sfCenter);
        }
    }

    private static void DrawPadlockIcon(Graphics g, Rectangle rect, Color color)
    {
        int bodyTop = rect.Top + rect.Height / 2;
        var bodyRect = new Rectangle(rect.Left + 1, bodyTop, Math.Max(4, rect.Width - 2), Math.Max(4, rect.Bottom - bodyTop));
        var shackleRect = new Rectangle(rect.Left + 2, rect.Top + 1, Math.Max(4, rect.Width - 4), Math.Max(4, rect.Height / 2 + 1));

        using var pen = new Pen(color, 1.3f);
        using var brush = new SolidBrush(color);
        g.DrawArc(pen, shackleRect, 180f, 180f);
        g.FillRectangle(brush, bodyRect);
    }

    private void RaiseLockedTrackIntercept(NineTrackKind track)
    {
        string display = GetTrackDisplayName(track);
        string message = $"{LockedTrackNoticePrefix}：{display}（由只读模板填充，仅 Motion / VFX / Camera 可编辑）";
        _lastLockedTrackMessage = message;
        LockedTrackClicked?.Invoke(new TimelineLockedTrackEventArgs(track, display, message));
        if (IsHandleCreated) Invalidate();
    }

    private bool TryHitTestTrack(Point pt, TimelineLayout layout, out NineTrackKind track)
    {
        foreach (var kv in layout.TrackRows)
        {
            if (kv.Value.Contains(pt))
            {
                track = kv.Key;
                return true;
            }
        }
        track = default;
        return false;
    }

    private TimelineSegmentItem? HitTestSegmentCore(Point pt, TimelineLayout layout)
    {
        if (_work is null) return null;
        if (!TryHitTestTrack(pt, layout, out var track)) return null;
        if (!layout.TrackRows.TryGetValue(track, out var rowRect)) return null;

        var segments = GetSegmentsForTrack(_work, track);
        // Hit-test reverse order so visually top-most segment wins when overlapping.
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            var seg = segments[i];
            var rect = ComputeSegmentBounds(seg.StartUs, seg.EndUs, rowRect, layout);
            if (rect.Width < 8) rect = Rectangle.Inflate(rect, 4, 0);
            if (rect.Contains(pt))
                return seg;
        }
        return null;
    }

    private Rectangle ComputeSegmentBounds(long startUs, long endUs, Rectangle rowRect, TimelineLayout layout)
    {
        int x1 = TimeUsToX(startUs, layout);
        int x2 = TimeUsToX(endUs, layout);
        if (x2 < x1 + 4) x2 = x1 + 4;
        int padY = Math.Max(2, rowRect.Height / 8);
        return new Rectangle(x1, rowRect.Top + padY, x2 - x1, Math.Max(8, rowRect.Height - padY * 2));
    }

    private int TimeUsToX(long timeUs, TimelineLayout layout)
    {
        long dur = EffectiveDurationUs();
        if (dur <= 0) return layout.TimelineLeft;
        double ratio = Math.Clamp((double)timeUs / dur, 0.0, 1.0);
        return layout.TimelineLeft + (int)Math.Round(ratio * layout.TimelineWidth, MidpointRounding.AwayFromZero);
    }

    private long XToTimeUs(int x, TimelineLayout layout)
    {
        long dur = EffectiveDurationUs();
        if (dur <= 0 || layout.TimelineWidth <= 0) return 0L;
        double ratio = Math.Clamp((double)(x - layout.TimelineLeft) / layout.TimelineWidth, 0.0, 1.0);
        return (long)Math.Round(ratio * dur, MidpointRounding.AwayFromZero);
    }

    private long EffectiveDurationUs() =>
        _work is { DurationUs: > 0 } ? _work.DurationUs : FtcsUpgradeMapper.DawnDurationUs;

    private long ResolveImpactMarkerUs()
    {
        if (_work?.MarkersUs is not null && _work.MarkersUs.TryGetValue("impact", out long impactUs))
            return impactUs;
        return FtcsUpgradeMapper.DawnImpactUs;
    }

    private Rectangle EffectiveBounds()
    {
        if (ClientRectangle.Width > 10 && ClientRectangle.Height > 10)
            return ClientRectangle;
        return new Rectangle(0, 0, Math.Max(420, Width), Math.Max(260, Height));
    }

    private int EffectiveDpi() => IsHandleCreated && DeviceDpi > 0 ? DeviceDpi : 96;

    private static int Scale(int dip, int dpi) =>
        (int)Math.Round(dip * dpi / 96.0, MidpointRounding.AwayFromZero);

    private static long ChooseMajorTickStepUs(long durationUs)
    {
        if (durationUs <= 1_500_000L) return 250_000L;
        if (durationUs <= 4_000_000L) return 500_000L;
        if (durationUs <= 12_000_000L) return 1_000_000L;
        if (durationUs <= 30_000_000L) return 2_000_000L;
        return 5_000_000L;
    }

    private void EnsureOwnedFonts(int dpi)
    {
        if (_cachedFontDpi == dpi && _fontHeader is not null)
            return;
        DisposeOwnedFonts();
        _cachedFontDpi = dpi;
        float s = dpi / 96f;
        _fontHeader = new Font(UiTypography.PrimaryFamilyName, Math.Max(10f, 11.5f * s), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontBody = new Font(UiTypography.PrimaryFamilyName, Math.Max(9.5f, 11f * s), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontMicro = new Font(UiTypography.PrimaryFamilyName, Math.Max(8.5f, 9.8f * s), FontStyle.Regular, GraphicsUnit.Pixel);
        _fontMono = new Font(UiTypography.MonoFamilyName, Math.Max(8.5f, 9.8f * s), FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private void DisposeOwnedFonts()
    {
        _fontHeader?.Dispose(); _fontHeader = null;
        _fontBody?.Dispose(); _fontBody = null;
        _fontMicro?.Dispose(); _fontMicro = null;
        _fontMono?.Dispose(); _fontMono = null;
        _cachedFontDpi = 0;
    }

    private static TimelineLayout ComputeLayout(Rectangle bounds, int dpi)
    {
        int headerW = Math.Clamp(Scale(168, dpi), 128, Math.Max(128, bounds.Width / 3));
        int rightPad = Scale(14, dpi);
        int rulerH = Scale(30, dpi);
        int dividerH = Scale(20, dpi);
        int footerH = Scale(22, dpi);

        int usableH = Math.Max(90, bounds.Height - rulerH - dividerH - footerH);
        // Give editable tracks slightly more vertical breathing room than the 6 locked tracks.
        int lockedRowH = Math.Max(16, (int)Math.Floor(usableH / 9.75));
        int editableRowH = Math.Max(20, (usableH - lockedRowH * 6) / 3);
        int remainingAfterEditable = Math.Max(60, usableH - editableRowH * 3);
        lockedRowH = Math.Max(14, remainingAfterEditable / 6);

        var trackRows = new Dictionary<NineTrackKind, Rectangle>(9);
        int y = bounds.Top + rulerH;
        for (int i = 0; i < EditableTrackOrder.Length; i++)
        {
            trackRows[EditableTrackOrder[i]] = new Rectangle(bounds.Left, y, bounds.Width, editableRowH);
            y += editableRowH;
        }

        var dividerRect = new Rectangle(bounds.Left, y, bounds.Width, dividerH);
        y += dividerH;

        for (int i = 0; i < LockedTrackOrder.Length; i++)
        {
            int h = (i == LockedTrackOrder.Length - 1)
                ? Math.Max(14, (bounds.Bottom - footerH) - y)
                : lockedRowH;
            trackRows[LockedTrackOrder[i]] = new Rectangle(bounds.Left, y, bounds.Width, h);
            y += h;
        }

        int timelineLeft = bounds.Left + headerW;
        int timelineRight = Math.Max(timelineLeft + 20, bounds.Right - rightPad);

        return new TimelineLayout(
            Bounds: bounds,
            HeaderWidth: headerW,
            TimelineLeft: timelineLeft,
            TimelineRight: timelineRight,
            TimelineWidth: Math.Max(1, timelineRight - timelineLeft),
            RulerFullRect: new Rectangle(bounds.Left, bounds.Top, bounds.Width, rulerH),
            RulerTimelineRect: new Rectangle(timelineLeft, bounds.Top, Math.Max(1, timelineRight - timelineLeft), rulerH),
            DividerRect: dividerRect,
            FooterRect: new Rectangle(bounds.Left, bounds.Bottom - footerH, bounds.Width, footerH),
            TrackRows: trackRows);
    }

    public static string GetTrackDisplayName(NineTrackKind track) => track switch
    {
        NineTrackKind.Motion => "动作 Motion",
        NineTrackKind.Vfx => "特效 VFX",
        NineTrackKind.Camera => "镜头 Camera",
        NineTrackKind.Expression => "表情 Expression",
        NineTrackKind.Weapon => "武器 Weapon",
        NineTrackKind.Lighting => "光照 Lighting",
        NineTrackKind.Time => "时间 Time",
        NineTrackKind.DesktopInteraction => "桌面 Desktop",
        NineTrackKind.Audio => "音频 Audio",
        _ => track.ToString()
    };

    private static Color GetTrackAccentColor(NineTrackKind track, bool isEditable) => track switch
    {
        NineTrackKind.Motion => Color.FromArgb(56, 189, 248),
        NineTrackKind.Vfx => Color.FromArgb(168, 85, 247),
        NineTrackKind.Camera => Color.FromArgb(16, 185, 129),
        NineTrackKind.Expression => Color.FromArgb(244, 114, 182),
        NineTrackKind.Weapon => Color.FromArgb(251, 146, 60),
        NineTrackKind.Lighting => Color.FromArgb(250, 204, 21),
        NineTrackKind.Time => Color.FromArgb(239, 68, 68),
        NineTrackKind.DesktopInteraction => Color.FromArgb(99, 102, 241),
        NineTrackKind.Audio => Color.FromArgb(45, 212, 191),
        _ => isEditable ? Color.FromArgb(56, 189, 248) : Color.Gray
    };

    private static IReadOnlyList<TimelineSegmentItem> GetSegmentsForTrack(NineTrackWork work, NineTrackKind track) => track switch
    {
        NineTrackKind.Motion => work.Motion.Select(m => new TimelineSegmentItem(
            NineTrackKind.Motion, m.Id, m.Id, m.ClipRef, m.StartUs, m.EndUs, IsEditable: true)).ToArray(),
        NineTrackKind.Vfx => work.Vfx.Select(v => new TimelineSegmentItem(
            NineTrackKind.Vfx, v.Id, v.Id, $"{v.AssetRef}@{v.Anchor}", v.StartUs, v.EndUs, IsEditable: true)).ToArray(),
        NineTrackKind.Camera => work.Camera.Select(c => new TimelineSegmentItem(
            NineTrackKind.Camera, c.Id, c.Framing, $"z={c.Zoom:0.00}", c.StartUs, c.EndUs, IsEditable: true)).ToArray(),
        NineTrackKind.Expression => work.Expression.Select(e => new TimelineSegmentItem(
            NineTrackKind.Expression, e.Id, e.Channel, e.BlendMode.ToString(), e.StartUs, e.EndUs, IsEditable: false)).ToArray(),
        NineTrackKind.Weapon => work.Weapon.Select(w => new TimelineSegmentItem(
            NineTrackKind.Weapon, w.Id, w.WeaponKind.ToString(), w.Slot, w.StartUs, w.EndUs, IsEditable: false)).ToArray(),
        NineTrackKind.Lighting => work.Lighting.Select(l => new TimelineSegmentItem(
            NineTrackKind.Lighting, l.Id, l.IsFlash ? $"{l.Id}[闪]" : l.Id, l.KeyLightHex, l.StartUs, l.EndUs, IsEditable: false)).ToArray(),
        NineTrackKind.Time => work.Time.Select(t => new TimelineSegmentItem(
            NineTrackKind.Time, t.Id, t.IsHitStop ? "顿帧 0x" : $"{t.RatePpm / 1_000_000.0:0.00}x", t.TargetId, t.StartUs, t.EndUs, IsEditable: false)).ToArray(),
        NineTrackKind.DesktopInteraction => work.DesktopInteraction.Select(d => new TimelineSegmentItem(
            NineTrackKind.DesktopInteraction, d.Id, d.SyntheticPlaneId, "synthetic", d.StartUs, d.EndUs, IsEditable: false)).ToArray(),
        NineTrackKind.Audio => work.Audio.Select(a => new TimelineSegmentItem(
            NineTrackKind.Audio, a.Id, a.CueRef, a.Bus.ToString(), a.StartUs, a.EndUs, IsEditable: false)).ToArray(),
        _ => Array.Empty<TimelineSegmentItem>()
    };

    private sealed record TimelineLayout(
        Rectangle Bounds,
        int HeaderWidth,
        int TimelineLeft,
        int TimelineRight,
        int TimelineWidth,
        Rectangle RulerFullRect,
        Rectangle RulerTimelineRect,
        Rectangle DividerRect,
        Rectangle FooterRect,
        Dictionary<NineTrackKind, Rectangle> TrackRows);
}
