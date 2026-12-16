using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace FtcSwitcher;

/// <summary>
/// Always-on-top desktop pinned screenshot window with Snipaste-style free dragging, wheel zooming,
/// Ctrl+wheel opacity control, immersive in-place OCR translation overlay, and expandable bilingual text drawer.
/// </summary>
internal sealed class PinnedScreenshotForm : Form
{
    private const int BorderPad = 2;

    private readonly Func<SwitcherPalette> _paletteProvider;
    private readonly Func<UiCornerStyle> _cornerProvider;
    private readonly Action _onCloseAllRequested;
    private readonly CancellationTokenSource _cts = new();

    private Bitmap? _bitmap;
    private readonly int _baseWidth;
    private readonly int _baseHeight;
    private float _zoom = 1f;
    private double _opacityLevel = 1.0;

    private bool _hovered;
    private bool _dragging;
    private Point _dragStartScreen;
    private Point _dragStartFormLoc;

    private bool _isTranslating;
    private bool _showTranslationOverlay;
    private bool _showBilingualDrawer;
    private string? _targetLangOverride;
    private ScreenshotTranslationResult? _translation;
    private string? _toastMessage;
    private long _toastExpireTick;

    private Rectangle _barRect;
    private Rectangle _btnToggleTrans;
    private Rectangle _btnDrawer;
    private Rectangle _btnSwapLang;
    private Rectangle _btnCopy;
    private Rectangle _btnClose;
    private int _hoveredTool = -1;

    private Panel? _drawerPanel;
    private TextBox? _drawerTextBox;
    private ContextMenuStrip? _ctxMenu;

    public PinnedScreenshotForm(
        Bitmap croppedBitmap,
        Point initialScreenLocation,
        bool autoTranslate,
        Func<SwitcherPalette> paletteProvider,
        Func<UiCornerStyle> cornerProvider,
        Action onCloseAllRequested)
    {
        _bitmap = croppedBitmap;
        _baseWidth = Math.Max(40, croppedBitmap.Width);
        _baseHeight = Math.Max(28, croppedBitmap.Height);
        _paletteProvider = paletteProvider;
        _cornerProvider = cornerProvider;
        _onCloseAllRequested = onCloseAllRequested;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        ApplyScaledBounds(initialScreenLocation.X - BorderPad, initialScreenLocation.Y - BorderPad);
        BuildContextMenu();

        if (autoTranslate)
            _ = RunTranslateAsync(null);
    }

    internal ScreenshotTranslationResult? CurrentTranslation => _translation;
    internal bool ShowingTranslationOverlay => _showTranslationOverlay;

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW (keep Alt+Tab clean)
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    private int DrawerHeightPx => _showBilingualDrawer ? 132 : 0;
    private int ImageViewWidth => Math.Max(60, (int)Math.Round(_baseWidth * _zoom));
    private int ImageViewHeight => Math.Max(34, (int)Math.Round(_baseHeight * _zoom));

    private void ApplyScaledBounds(int? newX = null, int? newY = null)
    {
        int x = newX ?? Left;
        int y = newY ?? Top;
        int w = ImageViewWidth + BorderPad * 2;
        int h = ImageViewHeight + BorderPad * 2 + DrawerHeightPx;
        SetBounds(x, y, w, h);
        LayoutHoverBar();
        LayoutDrawer();
        Invalidate();
    }

    private void LayoutHoverBar()
    {
        int imgW = ImageViewWidth;
        bool compact = imgW < 235;
        int bw = compact ? Math.Min(imgW - 8, 170) : 244;
        if (bw < 96) bw = Math.Max(56, imgW - 4);
        int bh = 28;
        int bx = Math.Max(BorderPad + 3, BorderPad + imgW - bw - 5);
        int by = BorderPad + 5;
        _barRect = new Rectangle(bx, by, bw, bh);

        int pad = 3, innerH = bh - pad * 2;
        int closeW = 24;
        int copyW = compact ? 34 : 46;
        int swapW = compact ? 30 : 44;
        int drawW = compact ? 30 : 44;
        int transW = Math.Max(30, bw - pad * 2 - closeW - copyW - swapW - drawW - 12);

        int cx = bx + pad;
        _btnToggleTrans = new Rectangle(cx, by + pad, transW, innerH); cx = _btnToggleTrans.Right + 3;
        _btnDrawer = new Rectangle(cx, by + pad, drawW, innerH); cx = _btnDrawer.Right + 3;
        _btnSwapLang = new Rectangle(cx, by + pad, swapW, innerH); cx = _btnSwapLang.Right + 3;
        _btnCopy = new Rectangle(cx, by + pad, copyW, innerH); cx = _btnCopy.Right + 3;
        _btnClose = new Rectangle(cx, by + pad, Math.Max(20, bx + bw - pad - cx), innerH);
    }

    private void LayoutDrawer()
    {
        if (!_showBilingualDrawer)
        {
            if (_drawerPanel is not null) _drawerPanel.Visible = false;
            return;
        }

        var pal = _paletteProvider();
        if (_drawerPanel is null)
        {
            _drawerPanel = new Panel { Padding = new Padding(8, 6, 8, 6) };
            _drawerTextBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Font = UiPaintCache.PixelFont(12, false, DeviceDpi)
            };
            _drawerPanel.Controls.Add(_drawerTextBox);
            Controls.Add(_drawerPanel);
        }

        _drawerPanel.BackColor = pal.CardBackground;
        _drawerTextBox!.BackColor = pal.CardBackground;
        _drawerTextBox.ForeColor = pal.TextPrimary;
        _drawerPanel.Bounds = new Rectangle(BorderPad, BorderPad + ImageViewHeight, ImageViewWidth, DrawerHeightPx);
        _drawerPanel.Visible = true;
        UpdateDrawerText();
    }

    private void UpdateDrawerText()
    {
        if (_drawerTextBox is null) return;
        if (_isTranslating)
        {
            _drawerTextBox.Text = "正在识别文字并翻译…";
            return;
        }
        if (_translation is null)
        {
            _drawerTextBox.Text = "点击右上角「译」或双击贴图即可识别并翻译文字。";
            return;
        }
        if (!_translation.Success)
        {
            _drawerTextBox.Text = string.IsNullOrWhiteSpace(_translation.FullOriginalText)
                ? (_translation.ErrorMessage ?? "未识别到文字。")
                : $"【原文】\r\n{_translation.FullOriginalText}\r\n\r\n【提示】{_translation.ErrorMessage}";
            return;
        }
        _drawerTextBox.Text = $"【译文 · {_translation.ProviderName}】\r\n{_translation.FullTranslatedText}\r\n\r\n【原文】\r\n{_translation.FullOriginalText}";
    }

    private void BuildContextMenu()
    {
        _ctxMenu = new ContextMenuStrip();
        _ctxMenu.Items.Add(MakeMenu("切换 原图 / 译图（双击 / T）", ToggleOrStartTranslation));
        _ctxMenu.Items.Add(MakeMenu("展开 / 收起 双语对照文本", ToggleDrawer));
        _ctxMenu.Items.Add(MakeMenu("切换方向 重新翻译（中 ⇄ 英）", SwapAndRetranslate));
        _ctxMenu.Items.Add(new ToolStripSeparator());
        _ctxMenu.Items.Add(MakeMenu("复制译文", () => CopyText(_translation?.FullTranslatedText, "已复制译文")));
        _ctxMenu.Items.Add(MakeMenu("复制原文", () => CopyText(_translation?.FullOriginalText, "已复制原文")));
        _ctxMenu.Items.Add(MakeMenu("复制截图图片", CopyRenderedImage));
        _ctxMenu.Items.Add(new ToolStripSeparator());
        _ctxMenu.Items.Add(MakeMenu("重置 100% 大小与透明度", () => { _zoom = 1f; _opacityLevel = 1.0; Opacity = 1.0; ApplyScaledBounds(); }));
        _ctxMenu.Items.Add(MakeMenu("关闭当前贴图（Esc / 中键）", Close));
        _ctxMenu.Items.Add(MakeMenu("关闭全部桌面贴图", _onCloseAllRequested));
    }

    private static ToolStripMenuItem MakeMenu(string text, Action onClick)
    {
        var mi = new ToolStripMenuItem(text);
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private void ShowToast(string msg)
    {
        _toastMessage = msg;
        _toastExpireTick = Environment.TickCount64 + 1400;
        Invalidate();
        var t = new System.Windows.Forms.Timer { Interval = 1450 };
        t.Tick += (_, _) =>
        {
            t.Stop();
            t.Dispose();
            if (!IsDisposed && Environment.TickCount64 >= _toastExpireTick) { _toastMessage = null; Invalidate(); }
        };
        t.Start();
    }

    public async Task RunTranslateAsync(string? targetLangOverride)
    {
        if (IsDisposed || _bitmap is null || _isTranslating) return;
        _isTranslating = true;
        _targetLangOverride = targetLangOverride;
        UpdateDrawerText();
        Invalidate();

        try
        {
            var res = await ScreenshotOcrTranslateService.RecognizeAndTranslateAsync(_bitmap, targetLangOverride, _cts.Token);
            if (IsDisposed) return;
            _translation = res;
            _isTranslating = false;
            if (res.Success)
            {
                _showTranslationOverlay = true;
                ShowToast($"✓ 已翻译 ({res.Lines.Count} 行 · {res.ProviderName})");
            }
            else
            {
                _showTranslationOverlay = false;
                ShowToast(res.ErrorMessage ?? "未识别到可翻译文字");
            }
            UpdateDrawerText();
            Invalidate();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _isTranslating = false;
                ShowToast($"翻译异常：{ex.Message}");
                Invalidate();
            }
        }
    }

    private void ToggleOrStartTranslation()
    {
        if (_isTranslating) return;
        if (_translation is { Success: true })
        {
            _showTranslationOverlay = !_showTranslationOverlay;
            ShowToast(_showTranslationOverlay ? "已显示译图" : "已切回原图");
            Invalidate();
        }
        else
        {
            _ = RunTranslateAsync(_targetLangOverride);
        }
    }

    private void ToggleDrawer()
    {
        _showBilingualDrawer = !_showBilingualDrawer;
        if (_showBilingualDrawer && _translation is null && !_isTranslating)
            _ = RunTranslateAsync(_targetLangOverride);
        ApplyScaledBounds();
    }

    private void SwapAndRetranslate()
    {
        var nextTarget = string.Equals(_translation?.TargetLang ?? _targetLangOverride, "en", StringComparison.OrdinalIgnoreCase)
            ? "zh-CN"
            : "en";
        _ = RunTranslateAsync(nextTarget);
    }

    private void CopyText(string? text, string okMsg)
    {
        if (string.IsNullOrWhiteSpace(text)) { ShowToast("暂无可复制文本"); return; }
        try { Clipboard.SetText(text); ShowToast($"✓ {okMsg}"); } catch { }
    }

    private void CopyRenderedImage()
    {
        if (_bitmap is null) return;
        try
        {
            using var snap = new Bitmap(ImageViewWidth, ImageViewHeight);
            using (var g = Graphics.FromImage(snap))
            {
                PaintImageAndOverlay(g, new Rectangle(0, 0, snap.Width, snap.Height));
            }
            Clipboard.SetImage(snap);
            ShowToast("✓ 已复制贴图");
        }
        catch { }
    }

    // ==================== Mouse & Keyboard Interaction ====================

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Close();
        else if (e.KeyCode == Keys.T) ToggleOrStartTranslation();
        else if (e.Control && e.KeyCode == Keys.C)
        {
            if (_translation is { Success: true } && !string.IsNullOrWhiteSpace(_translation.FullTranslatedText))
                CopyText(_translation.FullTranslatedText, "已复制译文");
            else
                CopyRenderedImage();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!_hovered) { _hovered = true; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered && !ClientRectangle.Contains(PointToClient(Cursor.Position)))
        {
            _hovered = false;
            _hoveredTool = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Middle) { Close(); return; }
        if (e.Button == MouseButtons.Right)
        {
            if (_ctxMenu is not null)
            {
                ModernMenuStyling.Apply(_ctxMenu, _paletteProvider(), _cornerProvider());
                _ctxMenu.Show(PointToScreen(e.Location));
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (_hovered && _barRect.Contains(e.Location))
        {
            if (_btnToggleTrans.Contains(e.Location)) { ToggleOrStartTranslation(); return; }
            if (_btnDrawer.Contains(e.Location)) { ToggleDrawer(); return; }
            if (_btnSwapLang.Contains(e.Location)) { SwapAndRetranslate(); return; }
            if (_btnCopy.Contains(e.Location))
            {
                if (_translation is { Success: true } && !string.IsNullOrWhiteSpace(_translation.FullTranslatedText))
                    CopyText(_translation.FullTranslatedText, "已复制译文");
                else
                    CopyRenderedImage();
                return;
            }
            if (_btnClose.Contains(e.Location)) { Close(); return; }
            return;
        }

        // Drag anywhere on the pinned screenshot to place freely across any desktop/monitor
        _dragging = true;
        _dragStartScreen = PointToScreen(e.Location);
        _dragStartFormLoc = Location;
        Capture = true;
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            var cur = PointToScreen(e.Location);
            Location = new Point(_dragStartFormLoc.X + (cur.X - _dragStartScreen.X), _dragStartFormLoc.Y + (cur.Y - _dragStartScreen.Y));
            return;
        }

        if (!_hovered) { _hovered = true; Invalidate(); }
        int nextTool = HitTestHoverBar(e.Location);
        if (nextTool != _hoveredTool) { _hoveredTool = nextTool; Invalidate(_barRect); }
        Cursor = _barRect.Contains(e.Location) ? Cursors.Hand : Cursors.SizeAll;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragging)
        {
            _dragging = false;
            Capture = false;
            Cursor = _barRect.Contains(e.Location) ? Cursors.Hand : Cursors.SizeAll;
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && !_barRect.Contains(e.Location))
            ToggleOrStartTranslation();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Control) != 0)
        {
            _opacityLevel = Math.Clamp(_opacityLevel + (e.Delta > 0 ? 0.08 : -0.08), 0.25, 1.0);
            Opacity = _opacityLevel;
            ShowToast($"透明度 {(int)Math.Round(_opacityLevel * 100)}%");
            return;
        }

        var oldW = ImageViewWidth;
        var oldH = ImageViewHeight;
        _zoom = Math.Clamp(_zoom + (e.Delta > 0 ? 0.1f : -0.1f), 0.35f, 3.0f);
        var newW = ImageViewWidth;
        var newH = ImageViewHeight;
        // Keep zoom centered gently around the window center
        ApplyScaledBounds(Left - (newW - oldW) / 2, Top - (newH - oldH) / 2);
        ShowToast($"{(int)Math.Round(_zoom * 100)}%");
    }

    private int HitTestHoverBar(Point p)
    {
        if (_btnToggleTrans.Contains(p)) return 0;
        if (_btnDrawer.Contains(p)) return 1;
        if (_btnSwapLang.Contains(p)) return 2;
        if (_btnCopy.Contains(p)) return 3;
        if (_btnClose.Contains(p)) return 4;
        return -1;
    }

    // ==================== Crisp High-DPI Painting ====================

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var pal = _paletteProvider();
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Crisp 2px themed frame so pinned images never vanish on matching backgrounds
        var frameColor = _hovered || _dragging ? pal.AccentAntigravity : pal.Border;
        g.Clear(frameColor);

        var imgRect = new Rectangle(BorderPad, BorderPad, ImageViewWidth, ImageViewHeight);
        PaintImageAndOverlay(g, imgRect);

        // Translating status pill
        if (_isTranslating)
        {
            var pill = new Rectangle(BorderPad + 8, BorderPad + 8, 128, 26);
            UiPaintCache.DrawRounded(g, pill, Color.FromArgb(228, 18, 24, 38), Color.FromArgb(140, pal.AccentAntigravity), 13, 1.2f);
            UiTypography.DrawAntiAliasedText(g, "✦ 识别翻译中…", UiPaintCache.PixelFont(11, true, DeviceDpi), pill, Color.White);
        }

        // Hover floating mini action toolbar
        if (_hovered && !_dragging)
        {
            bool compact = ImageViewWidth < 235;
            UiPaintCache.DrawRounded(g, _barRect, Color.FromArgb(228, 18, 24, 38), Color.FromArgb(85, 255, 255, 255), 8, 1f);
            var tLabel = _translation is { Success: true } ? (_showTranslationOverlay ? "原图" : "译图") : "译";
            PaintToolBtn(g, _btnToggleTrans, tLabel, active: _showTranslationOverlay, hovered: _hoveredTool == 0, pal.AccentAntigravity);
            PaintToolBtn(g, _btnDrawer, compact ? "文" : "对照", active: _showBilingualDrawer, hovered: _hoveredTool == 1, pal.AccentAntigravity);
            PaintToolBtn(g, _btnSwapLang, compact ? "⇄" : "中⇄英", active: false, hovered: _hoveredTool == 2, pal.AccentAntigravity);
            PaintToolBtn(g, _btnCopy, compact ? "⎘" : "复制", active: false, hovered: _hoveredTool == 3, pal.AccentAntigravity);
            PaintToolBtn(g, _btnClose, "×", active: false, hovered: _hoveredTool == 4, Color.FromArgb(220, 38, 38), isDanger: true);
        }

        // Brief feedback toast pill at bottom-center of image
        if (!string.IsNullOrEmpty(_toastMessage) && Environment.TickCount64 < _toastExpireTick)
        {
            var tw = Math.Min(ImageViewWidth - 16, Math.Max(92, _toastMessage.Length * 11 + 24));
            var tr = new Rectangle(BorderPad + (ImageViewWidth - tw) / 2, BorderPad + ImageViewHeight - 30, tw, 24);
            UiPaintCache.DrawRounded(g, tr, Color.FromArgb(224, 18, 24, 38), Color.Transparent, 12);
            UiTypography.DrawAntiAliasedText(g, _toastMessage, UiPaintCache.PixelFont(10.8, true, DeviceDpi), tr, Color.White);
        }
    }

    private void PaintImageAndOverlay(Graphics g, Rectangle imgRect)
    {
        if (_bitmap is null) return;
        g.InterpolationMode = MathF.Abs(_zoom - 1f) < 0.01f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        g.DrawImage(_bitmap, imgRect);

        if (!_showTranslationOverlay || _translation is not { Success: true, Lines.Count: > 0 }) return;

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float sx = imgRect.Width / (float)_bitmap.Width;
        float sy = imgRect.Height / (float)_bitmap.Height;

        using var sf = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };

        foreach (var line in _translation.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.TranslatedText)) continue;
            var rx = imgRect.Left + line.Bounds.X * sx;
            var ry = imgRect.Top + line.Bounds.Y * sy;
            var rw = MathF.Max(24f, line.Bounds.Width * sx);
            var rh = MathF.Max(15f, line.Bounds.Height * sy);

            // Auto-fit font cleanly inside detected line height & expand box slightly if translation is wider
            var fontPx = Math.Clamp(rh * 0.78f, 11f, 36f);
            using var font = new Font(UiTypography.PrimaryFamilyName, fontPx, FontStyle.Regular, GraphicsUnit.Pixel);
            var measured = g.MeasureString(line.TranslatedText, font, new SizeF(imgRect.Width, rh * 1.4f), sf);

            var boxW = MathF.Min(imgRect.Right - rx - 2f, MathF.Max(rw + 6f, measured.Width + 8f));
            if (boxW < measured.Width + 6f && measured.Width > 1f)
            {
                // Shrink font gently to fit long translation cleanly inside available width
                var shrink = Math.Clamp(boxW / (measured.Width + 6f), 0.58f, 1f);
                var fitPx = Math.Clamp(fontPx * shrink, 9.5f, 34f);
                using var fitFont = new Font(UiTypography.PrimaryFamilyName, fitPx, FontStyle.Regular, GraphicsUnit.Pixel);
                DrawTranslatedLineBox(g, rx, ry, boxW, rh, line, fitFont, sf);
            }
            else
            {
                DrawTranslatedLineBox(g, rx, ry, boxW, rh, line, font, sf);
            }
        }
    }

    private static void DrawTranslatedLineBox(Graphics g, float x, float y, float w, float h, TranslatedLineBlock line, Font font, StringFormat sf)
    {
        var box = new Rectangle((int)MathF.Floor(x - 2f), (int)MathF.Floor(y - 1.5f), Math.Max(16, (int)MathF.Ceiling(w + 4f)), Math.Max(14, (int)MathF.Ceiling(h + 3f)));
        UiPaintCache.DrawRounded(g, box, line.SampledBg, Color.FromArgb(40, line.SampledFg), Math.Min(5, box.Height / 3), 0.7f);
        g.DrawString(line.TranslatedText, font, UiPaintCache.Brush(line.SampledFg), new RectangleF(box.X + 3f, box.Y, box.Width - 4f, box.Height), sf);
    }

    private void PaintToolBtn(Graphics g, Rectangle rect, string text, bool active, bool hovered, Color accent, bool isDanger = false)
    {
        var bg = active
            ? accent
            : (isDanger && hovered ? Color.FromArgb(225, 220, 38, 38) : (hovered ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(18, 255, 255, 255)));
        UiPaintCache.DrawRounded(g, rect, bg, Color.Transparent, 6);
        UiTypography.DrawAntiAliasedText(g, text, UiPaintCache.PixelFont(10.6, active || hovered, DeviceDpi), rect, Color.White);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            _bitmap?.Dispose();
            _bitmap = null;
            _ctxMenu?.Dispose();
            _ctxMenu = null;
        }
        base.Dispose(disposing);
    }
}
