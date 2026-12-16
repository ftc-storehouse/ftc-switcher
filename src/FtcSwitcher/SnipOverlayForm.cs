using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace FtcSwitcher;

internal enum SnipActionKind { Cancel = 0, TranslateAndPin = 1, PinOnly = 2, CopyImage = 3 }

internal sealed record SnipCompletedArgs(SnipActionKind Action, Bitmap? CroppedBitmap, Point ScreenTopLeft);

/// <summary>
/// Full virtual-desktop freeze-frame snipping overlay (multi-monitor, PerMonitorV2 DPI aware).
/// Supports drag selection, 8-handle resizing, box moving, double-click/Enter quick translate-pin,
/// and instant zero-leak full-screen bitmap disposal on close.
/// </summary>
internal sealed class SnipOverlayForm : Form
{
    private enum DragMode { None, Creating, Moving, ResizeTL, ResizeT, ResizeTR, ResizeR, ResizeBR, ResizeB, ResizeBL, ResizeL }

    private const int HandleHitPx = 7;

    private readonly SwitcherPalette _palette;
    private readonly Rectangle _virtualBounds;
    private Bitmap? _screenSnapshot;

    private Rectangle _selection;
    private DragMode _dragMode = DragMode.None;
    private Point _dragStart;
    private Rectangle _dragOriginSelection;
    private bool _hasSelection;

    private Rectangle _toolbarRect;
    private Rectangle _btnTranslatePin;
    private Rectangle _btnPinOnly;
    private Rectangle _btnCopy;
    private Rectangle _btnCancel;
    private int _hoveredBtn = -1;
    private SnipCompletedArgs _result = new(SnipActionKind.Cancel, null, Point.Empty);

    public SnipOverlayForm(SwitcherPalette palette)
    {
        _palette = palette;
        _virtualBounds = SystemInformation.VirtualScreen;
        _screenSnapshot = CaptureVirtualScreen(_virtualBounds);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = _virtualBounds;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Cross;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public event EventHandler<SnipCompletedArgs>? SnipFinished;

    private static Bitmap CaptureVirtualScreen(Rectangle bounds)
    {
        var bmp = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            CompleteAndClose(SnipActionKind.Cancel);
        }
        else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && _hasSelection && _selection.Width >= 8 && _selection.Height >= 8)
        {
            CompleteAndClose(SnipActionKind.TranslateAndPin);
        }
        else if (e.Control && e.KeyCode == Keys.C && _hasSelection && _selection.Width >= 8 && _selection.Height >= 8)
        {
            CompleteAndClose(SnipActionKind.CopyImage);
        }
        else if (e.KeyCode == Keys.T && _hasSelection && _selection.Width >= 8 && _selection.Height >= 8)
        {
            CompleteAndClose(SnipActionKind.TranslateAndPin);
        }
        else if (e.KeyCode == Keys.P && _hasSelection && _selection.Width >= 8 && _selection.Height >= 8)
        {
            CompleteAndClose(SnipActionKind.PinOnly);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            if (_hasSelection)
            {
                _hasSelection = false;
                _selection = Rectangle.Empty;
                _dragMode = DragMode.None;
                Cursor = Cursors.Cross;
                Invalidate();
            }
            else
            {
                CompleteAndClose(SnipActionKind.Cancel);
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        // Check floating action bar buttons first
        if (_hasSelection && _toolbarRect.Contains(e.Location))
        {
            if (_btnTranslatePin.Contains(e.Location)) { CompleteAndClose(SnipActionKind.TranslateAndPin); return; }
            if (_btnPinOnly.Contains(e.Location)) { CompleteAndClose(SnipActionKind.PinOnly); return; }
            if (_btnCopy.Contains(e.Location)) { CompleteAndClose(SnipActionKind.CopyImage); return; }
            if (_btnCancel.Contains(e.Location)) { CompleteAndClose(SnipActionKind.Cancel); return; }
            return;
        }

        if (_hasSelection)
        {
            var hit = HitTestSelection(e.Location);
            if (hit != DragMode.None)
            {
                _dragMode = hit;
                _dragStart = e.Location;
                _dragOriginSelection = _selection;
                Capture = true;
                return;
            }
        }

        _dragMode = DragMode.Creating;
        _dragStart = e.Location;
        _selection = new Rectangle(e.X, e.Y, 0, 0);
        _hasSelection = false;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragMode == DragMode.None)
        {
            if (_hasSelection)
            {
                var nextHover = GetHoveredButtonIndex(e.Location);
                if (nextHover != _hoveredBtn) { _hoveredBtn = nextHover; Invalidate(_toolbarRect); }
                if (_toolbarRect.Contains(e.Location)) { Cursor = Cursors.Hand; return; }
                Cursor = CursorForMode(HitTestSelection(e.Location));
            }
            else
            {
                Cursor = Cursors.Cross;
            }
            return;
        }

        int dx = e.X - _dragStart.X;
        int dy = e.Y - _dragStart.Y;

        if (_dragMode == DragMode.Creating)
        {
            int x1 = Math.Clamp(Math.Min(_dragStart.X, e.X), 0, Width);
            int y1 = Math.Clamp(Math.Min(_dragStart.Y, e.Y), 0, Height);
            int x2 = Math.Clamp(Math.Max(_dragStart.X, e.X), 0, Width);
            int y2 = Math.Clamp(Math.Max(_dragStart.Y, e.Y), 0, Height);
            _selection = new Rectangle(x1, y1, x2 - x1, y2 - y1);
            _hasSelection = _selection.Width >= 6 && _selection.Height >= 6;
        }
        else if (_dragMode == DragMode.Moving)
        {
            int nx = Math.Clamp(_dragOriginSelection.X + dx, 0, Math.Max(0, Width - _dragOriginSelection.Width));
            int ny = Math.Clamp(_dragOriginSelection.Y + dy, 0, Math.Max(0, Height - _dragOriginSelection.Height));
            _selection = new Rectangle(nx, ny, _dragOriginSelection.Width, _dragOriginSelection.Height);
        }
        else
        {
            int l = _dragOriginSelection.Left, t = _dragOriginSelection.Top;
            int r = _dragOriginSelection.Right, b = _dragOriginSelection.Bottom;
            if (_dragMode is DragMode.ResizeTL or DragMode.ResizeL or DragMode.ResizeBL) l = Math.Clamp(l + dx, 0, r - 12);
            if (_dragMode is DragMode.ResizeTR or DragMode.ResizeR or DragMode.ResizeBR) r = Math.Clamp(r + dx, l + 12, Width);
            if (_dragMode is DragMode.ResizeTL or DragMode.ResizeT or DragMode.ResizeTR) t = Math.Clamp(t + dy, 0, b - 12);
            if (_dragMode is DragMode.ResizeBL or DragMode.ResizeB or DragMode.ResizeBR) b = Math.Clamp(b + dy, t + 12, Height);
            _selection = new Rectangle(l, t, r - l, b - t);
        }

        UpdateToolbarBounds();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _dragMode == DragMode.None) return;
        Capture = false;
        _dragMode = DragMode.None;
        _hasSelection = _selection.Width >= 8 && _selection.Height >= 8;
        UpdateToolbarBounds();
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && _hasSelection && _selection.Contains(e.Location) && !_toolbarRect.Contains(e.Location))
            CompleteAndClose(SnipActionKind.TranslateAndPin);
    }

    private DragMode HitTestSelection(Point p)
    {
        if (!_hasSelection) return DragMode.None;
        var r = _selection;
        bool nearL = Math.Abs(p.X - r.Left) <= HandleHitPx;
        bool nearR = Math.Abs(p.X - r.Right) <= HandleHitPx;
        bool nearT = Math.Abs(p.Y - r.Top) <= HandleHitPx;
        bool nearB = Math.Abs(p.Y - r.Bottom) <= HandleHitPx;
        bool inX = p.X >= r.Left - HandleHitPx && p.X <= r.Right + HandleHitPx;
        bool inY = p.Y >= r.Top - HandleHitPx && p.Y <= r.Bottom + HandleHitPx;

        if (nearL && nearT) return DragMode.ResizeTL;
        if (nearR && nearT) return DragMode.ResizeTR;
        if (nearL && nearB) return DragMode.ResizeBL;
        if (nearR && nearB) return DragMode.ResizeBR;
        if (nearT && inX) return DragMode.ResizeT;
        if (nearB && inX) return DragMode.ResizeB;
        if (nearL && inY) return DragMode.ResizeL;
        if (nearR && inY) return DragMode.ResizeR;
        if (r.Contains(p)) return DragMode.Moving;
        return DragMode.None;
    }

    private static Cursor CursorForMode(DragMode m) => m switch
    {
        DragMode.ResizeTL or DragMode.ResizeBR => Cursors.SizeNWSE,
        DragMode.ResizeTR or DragMode.ResizeBL => Cursors.SizeNESW,
        DragMode.ResizeT or DragMode.ResizeB => Cursors.SizeNS,
        DragMode.ResizeL or DragMode.ResizeR => Cursors.SizeWE,
        DragMode.Moving => Cursors.SizeAll,
        _ => Cursors.Cross
    };

    private int GetHoveredButtonIndex(Point pt)
    {
        if (_btnTranslatePin.Contains(pt)) return 0;
        if (_btnPinOnly.Contains(pt)) return 1;
        if (_btnCopy.Contains(pt)) return 2;
        if (_btnCancel.Contains(pt)) return 3;
        return -1;
    }

    private void UpdateToolbarBounds()
    {
        if (!_hasSelection) { _toolbarRect = Rectangle.Empty; return; }
        int barW = 312, barH = 38, gap = 8;
        int x = Math.Clamp(_selection.Right - barW, 8, Math.Max(8, Width - barW - 8));
        int y = _selection.Bottom + gap + barH <= Height - 8
            ? _selection.Bottom + gap
            : (_selection.Top - gap - barH >= 8 ? _selection.Top - gap - barH : Math.Max(8, _selection.Bottom - barH - gap));

        _toolbarRect = new Rectangle(x, y, barW, barH);
        int pad = 5, bh = barH - pad * 2;
        _btnTranslatePin = new Rectangle(x + pad, y + pad, 102, bh);
        _btnPinOnly = new Rectangle(_btnTranslatePin.Right + 5, y + pad, 86, bh);
        _btnCopy = new Rectangle(_btnPinOnly.Right + 5, y + pad, 64, bh);
        _btnCancel = new Rectangle(_btnCopy.Right + 5, y + pad, barW - (_btnCopy.Right - x) - pad - 5, bh);
    }

    private void CompleteAndClose(SnipActionKind action)
    {
        Bitmap? cropped = null;
        var screenPt = Point.Empty;
        if (action != SnipActionKind.Cancel && _screenSnapshot is not null && _selection.Width >= 4 && _selection.Height >= 4)
        {
            var safe = Rectangle.Intersect(_selection, new Rectangle(0, 0, _screenSnapshot.Width, _screenSnapshot.Height));
            if (safe.Width >= 4 && safe.Height >= 4)
            {
                cropped = _screenSnapshot.Clone(safe, PixelFormat.Format32bppPArgb);
                screenPt = new Point(_virtualBounds.Left + safe.Left, _virtualBounds.Top + safe.Top);
            }
        }

        _result = new(cropped is not null ? action : SnipActionKind.Cancel, cropped, screenPt);
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _screenSnapshot?.Dispose();
        _screenSnapshot = null;
        SnipFinished?.Invoke(this, _result);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_screenSnapshot is not null)
            g.DrawImageUnscaled(_screenSnapshot, 0, 0);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var dimBrush = UiPaintCache.Brush(Color.FromArgb(118, 12, 16, 26));
        if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0)
        {
            g.FillRectangle(dimBrush, ClientRectangle);

            // Top-center floating hint pill on primary monitor
            var pri = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, Width, Height);
            var hintX = (pri.Left - _virtualBounds.Left) + (pri.Width - 436) / 2;
            var hintY = (pri.Top - _virtualBounds.Top) + 22;
            var hintRect = new Rectangle(hintX, hintY, 436, 34);
            UiPaintCache.DrawRounded(g, hintRect, Color.FromArgb(228, 18, 24, 38), Color.FromArgb(110, _palette.AccentAntigravity), 17, 1.2f);
            UiTypography.DrawAntiAliasedText(g, "框选区域：双击 / Enter 翻译并贴图 · 可自由拖动摆放 · Esc / 右键取消",
                UiPaintCache.PixelFont(12.2, true, DeviceDpi), hintRect, Color.White);
            return;
        }

        // Draw 4 dark regions around crisp un-dimmed selection cutout
        var r = _selection;
        g.FillRectangle(dimBrush, 0, 0, Width, r.Top);
        g.FillRectangle(dimBrush, 0, r.Bottom, Width, Height - r.Bottom);
        g.FillRectangle(dimBrush, 0, r.Top, r.Left, r.Height);
        g.FillRectangle(dimBrush, r.Right, r.Top, Width - r.Right, r.Height);

        // Glowing accent border + 8 resize handles
        var accent = _palette.AccentAntigravity;
        g.DrawRectangle(UiPaintCache.Pen(accent, 2f), r.X, r.Y, Math.Max(1, r.Width - 1), Math.Max(1, r.Height - 1));
        Point[] handles =
        [
            new(r.Left, r.Top), new(r.Left + r.Width / 2, r.Top), new(r.Right, r.Top),
            new(r.Right, r.Top + r.Height / 2), new(r.Right, r.Bottom),
            new(r.Left + r.Width / 2, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.Top + r.Height / 2)
        ];
        foreach (var h in handles)
        {
            g.FillEllipse(UiPaintCache.Brush(Color.White), h.X - 4, h.Y - 4, 8, 8);
            g.DrawEllipse(UiPaintCache.Pen(accent, 1.6f), h.X - 4, h.Y - 4, 8, 8);
        }

        // Live dimension badge
        var dimText = $"{r.Width} × {r.Height}";
        var dimRect = new Rectangle(r.Left, Math.Max(6, r.Top - 28), 86, 22);
        UiPaintCache.DrawRounded(g, dimRect, Color.FromArgb(224, 18, 24, 38), Color.Transparent, 6);
        UiTypography.DrawAntiAliasedText(g, dimText, UiPaintCache.PixelFont(11.2, true, DeviceDpi), dimRect, Color.White);

        // Floating Action Toolbar (hidden while actively dragging)
        if (_dragMode == DragMode.None && !_toolbarRect.IsEmpty)
        {
            UiPaintCache.DrawRounded(g, _toolbarRect, Color.FromArgb(242, 22, 28, 42), Color.FromArgb(95, 255, 255, 255), 10, 1f);
            DrawBarButton(g, _btnTranslatePin, "译 翻译贴图", primary: true, hovered: _hoveredBtn == 0);
            DrawBarButton(g, _btnPinOnly, "📌 贴图桌面", primary: false, hovered: _hoveredBtn == 1);
            DrawBarButton(g, _btnCopy, "复制", primary: false, hovered: _hoveredBtn == 2);
            DrawBarButton(g, _btnCancel, "×", primary: false, hovered: _hoveredBtn == 3, danger: true);
        }
    }

    private void DrawBarButton(Graphics g, Rectangle rect, string text, bool primary, bool hovered, bool danger = false)
    {
        var accent = _palette.AccentAntigravity;
        var fill = primary
            ? (hovered ? SwitcherPalette.BlendColor(accent, Color.White, 0.14) : accent)
            : (danger && hovered ? Color.FromArgb(220, 220, 38, 38) : (hovered ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(24, 255, 255, 255)));
        UiPaintCache.DrawRounded(g, rect, fill, Color.Transparent, 7);
        UiTypography.DrawAntiAliasedText(g, text, UiPaintCache.PixelFont(11.5, primary || hovered, DeviceDpi), rect, Color.White);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _screenSnapshot?.Dispose();
            _screenSnapshot = null;
        }
        base.Dispose(disposing);
    }
}
