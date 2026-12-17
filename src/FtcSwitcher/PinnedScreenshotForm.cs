using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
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
    private readonly Action<Bitmap, ScreenshotTranslationResult?>? _onHangToClothesline;
    private readonly Func<Point, bool, bool>? _onDragClotheslineProbe;
    private readonly CancellationTokenSource _cts = new();

    private Bitmap? _bitmap;
    private Bitmap? _sharp1xBitmap;
    private Bitmap? _hiRes2xBitmap;
    private bool _sharpenEnabled = true;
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
    private Rectangle _btnAiDiagnose;
    private Rectangle _btnToggleTrans;
    private Rectangle _btnDrawer;
    private Rectangle _btnSwapLang;
    private Rectangle _btnHang;
    private Rectangle _btnCopy;
    private Rectangle _btnClose;
    private int _hoveredTool = -1;
    private bool _dragOverClothesline;

    private Panel? _drawerPanel;
    private TextBox? _drawerTextBox;
    private ContextMenuStrip? _ctxMenu;
    private ToolStripMenuItem? _sharpenMenuItem;

    public PinnedScreenshotForm(
        Bitmap croppedBitmap,
        Point initialScreenLocation,
        bool autoTranslate,
        Func<SwitcherPalette> paletteProvider,
        Func<UiCornerStyle> cornerProvider,
        Action onCloseAllRequested,
        Action<Bitmap, ScreenshotTranslationResult?>? onHangToClothesline = null,
        Func<Point, bool, bool>? onDragClotheslineProbe = null,
        ScreenshotTranslationResult? initialTranslation = null)
    {
        _bitmap = croppedBitmap;
        _sharp1xBitmap = ScreenshotImageEnhancer.CreateSharpened(croppedBitmap, amount: 0.78f, noiseThreshold: 3);
        _baseWidth = Math.Max(40, croppedBitmap.Width);
        _baseHeight = Math.Max(28, croppedBitmap.Height);
        _paletteProvider = paletteProvider;
        _cornerProvider = cornerProvider;
        _onCloseAllRequested = onCloseAllRequested;
        _onHangToClothesline = onHangToClothesline;
        _onDragClotheslineProbe = onDragClotheslineProbe;
        if (initialTranslation is not null)
        {
            _translation = initialTranslation;
            _showTranslationOverlay = initialTranslation.Success;
        }

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        ApplyScaledBounds(initialScreenLocation.X - BorderPad, initialScreenLocation.Y - BorderPad);
        BuildContextMenu();

        if (autoTranslate && _translation is null)
            _ = RunTranslateAsync(null);
    }

    internal ScreenshotTranslationResult? CurrentTranslation => _translation;
    internal bool ShowingTranslationOverlay => _showTranslationOverlay;
    internal bool IsSharpenEnabled => _sharpenEnabled;
    internal Rectangle ActionBarBounds => _barRect;
    internal Rectangle ImageDisplayBounds => new(BorderPad + (ContentWidthPx - ImageViewWidth) / 2, BorderPad, ImageViewWidth, ImageViewHeight);

    private int S(double px) => (int)Math.Round(px * Math.Max(96, DeviceDpi) / 96.0);

    private Bitmap? EnsureHiRes2xBitmap()
    {
        if (_bitmap is null) return null;
        return _hiRes2xBitmap ??= ScreenshotImageEnhancer.CreateSuperResSharpened(_bitmap, requestedScale: 2.0f, sharpenAmount: 0.90f, maxEdgePx: 3840);
    }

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

    private int ToolbarStripHeightPx => S(36);
    private int MinToolbarContentWidthPx => _onHangToClothesline is not null ? S(390) : S(340);
    private int DrawerHeightPx => _showBilingualDrawer ? S(132) : 0;
    private int ImageViewWidth => Math.Max(60, (int)Math.Round(_baseWidth * _zoom));
    private int ImageViewHeight => Math.Max(34, (int)Math.Round(_baseHeight * _zoom));
    private int ContentWidthPx => Math.Max(ImageViewWidth, MinToolbarContentWidthPx);

    private void ApplyScaledBounds(int? newX = null, int? newY = null)
    {
        int x = newX ?? Left;
        int y = newY ?? Top;
        int w = ContentWidthPx + BorderPad * 2;
        int h = ImageViewHeight + ToolbarStripHeightPx + DrawerHeightPx + BorderPad * 2;
        SetBounds(x, y, w, h);
        LayoutHoverBar();
        LayoutDrawer();
        Invalidate();
    }

    private void LayoutHoverBar()
    {
        // Action toolbar is docked cleanly BELOW the image so it NEVER covers a single pixel of text!
        int stripY = BorderPad + ImageViewHeight;
        int stripH = ToolbarStripHeightPx;
        int contentW = ContentWidthPx;
        _barRect = new Rectangle(BorderPad, stripY, contentW, stripH);

        int padX = S(6), padY = S(4), gap = S(4);
        int innerH = stripH - padY * 2;
        int closeW = S(26);
        int copyW = S(46);
        int hangW = _onHangToClothesline is not null ? S(48) : 0;
        int swapW = S(48);
        int drawW = S(46);
        int transW = S(48);
        int aiW = S(68);

        int totalBtnW = aiW + transW + drawW + swapW + (hangW > 0 ? hangW + gap : 0) + copyW + closeW + gap * 5;
        int startX = _barRect.Right - padX - totalBtnW;
        if (startX < _barRect.Left + padX) startX = _barRect.Left + padX;

        int cx = startX;
        int by = stripY + padY;
        _btnAiDiagnose = new Rectangle(cx, by, aiW, innerH); cx = _btnAiDiagnose.Right + gap;
        _btnToggleTrans = new Rectangle(cx, by, transW, innerH); cx = _btnToggleTrans.Right + gap;
        _btnDrawer = new Rectangle(cx, by, drawW, innerH); cx = _btnDrawer.Right + gap;
        _btnSwapLang = new Rectangle(cx, by, swapW, innerH); cx = _btnSwapLang.Right + gap;
        if (hangW > 0)
        {
            _btnHang = new Rectangle(cx, by, hangW, innerH);
            cx = _btnHang.Right + gap;
        }
        else
        {
            _btnHang = Rectangle.Empty;
        }
        _btnCopy = new Rectangle(cx, by, copyW, innerH); cx = _btnCopy.Right + gap;
        _btnClose = new Rectangle(cx, by, Math.Max(S(22), Math.Min(closeW, _barRect.Right - padX - cx)), innerH);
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
        _drawerPanel.Bounds = new Rectangle(BorderPad, BorderPad + ImageViewHeight + ToolbarStripHeightPx, ContentWidthPx, DrawerHeightPx);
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
        _ctxMenu.Items.Add(MakeMenu("⚡ AI 速解（报错排错 / 文档精解 · D）", () => _ = OpenAiQuickDiagnoseAsync()));
        _ctxMenu.Items.Add(MakeMenu("切换 原图 / 译图（双击 / T）", ToggleOrStartTranslation));
        _ctxMenu.Items.Add(MakeMenu("展开 / 收起 双语对照文本", ToggleDrawer));
        _ctxMenu.Items.Add(MakeMenu("切换方向 重新翻译（中 ⇄ 英）", SwapAndRetranslate));
        if (_onHangToClothesline is not null)
            _ctxMenu.Items.Add(MakeMenu("挂到顶部晾衣架（随时查看）", HangToClotheslineAndClose));
        _ctxMenu.Items.Add(new ToolStripSeparator());
        _ctxMenu.Items.Add(MakeMenu("复制译文", () => CopyText(_translation?.FullTranslatedText, "已复制译文")));
        _ctxMenu.Items.Add(MakeMenu("复制原文", () => CopyText(_translation?.FullOriginalText, "已复制原文")));
        _ctxMenu.Items.Add(MakeMenu("复制超清贴图 (2× 锐化)", CopyRenderedImage));
        _ctxMenu.Items.Add(new ToolStripSeparator());
        _sharpenMenuItem = new ToolStripMenuItem("图像锐化与超清增强") { Checked = _sharpenEnabled };
        _sharpenMenuItem.Click += (_, _) => ToggleSharpen();
        _ctxMenu.Items.Add(_sharpenMenuItem);
        _ctxMenu.Items.Add(MakeMenu("重置 100% 大小与透明度", () => { _zoom = 1f; _opacityLevel = 1.0; Opacity = 1.0; ApplyScaledBounds(); }));
        _ctxMenu.Items.Add(MakeMenu("关闭当前贴图（Esc / 中键）", Close));
        _ctxMenu.Items.Add(MakeMenu("关闭全部桌面贴图", _onCloseAllRequested));
    }

    private void ToggleSharpen()
    {
        _sharpenEnabled = !_sharpenEnabled;
        if (_sharpenMenuItem is not null) _sharpenMenuItem.Checked = _sharpenEnabled;
        ShowToast(_sharpenEnabled ? "✓ 已开启锐化与超清增强" : "已切回原始画面");
        Invalidate();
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

    private async Task OpenAiQuickDiagnoseAsync()
    {
        if (IsDisposed || _bitmap is null) return;
        if (_translation is null || string.IsNullOrWhiteSpace(_translation.FullOriginalText))
        {
            if (!_isTranslating) await RunTranslateAsync(_targetLangOverride);
        }
        if (IsDisposed) return;

        var rawText = _translation?.FullOriginalText;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            ShowToast("未识别到文字，无法进行 AI 速解");
            return;
        }

        var dlg = new ScreenshotAiDiagnoseDialog(_paletteProvider(), _cornerProvider(), rawText, _translation?.FullTranslatedText);
        var wa = Screen.FromRectangle(Bounds).WorkingArea;
        int dx = Right + 10 + dlg.Width <= wa.Right ? Right + 10 : Math.Max(wa.Left + 10, Left - dlg.Width - 10);
        int dy = Math.Clamp(Top, wa.Top + 10, Math.Max(wa.Top + 10, wa.Bottom - dlg.Height - 10));
        dlg.StartPosition = FormStartPosition.Manual;
        dlg.Location = new Point(dx, dy);
        dlg.Show();
    }

    private void HangToClotheslineAndClose()
    {
        if (_bitmap is null || _onHangToClothesline is null) return;
        try
        {
            var clone = _bitmap.Clone(new Rectangle(0, 0, _bitmap.Width, _bitmap.Height), PixelFormat.Format32bppArgb);
            _onHangToClothesline(clone, _translation);
            Close();
        }
        catch { }
    }

    private void CopyText(string? text, string okMsg)
    {
        if (string.IsNullOrWhiteSpace(text)) { ShowToast("暂无可复制文本"); return; }
        try { Clipboard.SetText(text); ShowToast($"✓ {okMsg}"); } catch { }
    }

    internal Bitmap? BuildHighResRenderedBitmap()
    {
        if (_bitmap is null) return null;
        float exportScale = ScreenshotImageEnhancer.ComputeAdaptiveSuperResScale(ImageViewWidth, ImageViewHeight, 2.0f, maxEdgePx: 3840);
        int outW = Math.Max(1, (int)MathF.Round(ImageViewWidth * exportScale));
        int outH = Math.Max(1, (int)MathF.Round(ImageViewHeight * exportScale));
        using var canvas = new Bitmap(outW, outH, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            PaintImageAndOverlay(g, new Rectangle(0, 0, outW, outH), useHiResBacking: _sharpenEnabled);
        }
        return _sharpenEnabled
            ? ScreenshotImageEnhancer.CreateSharpened(canvas, amount: 0.28f, noiseThreshold: 2, maxDelta: 36)
            : (Bitmap)canvas.Clone();
    }

    private void CopyRenderedImage()
    {
        if (_bitmap is null) return;
        try
        {
            using var snap = BuildHighResRenderedBitmap();
            if (snap is null) return;
            Clipboard.SetImage(snap);
            ShowToast($"✓ 已复制超清贴图 ({snap.Width}×{snap.Height})");
        }
        catch { }
    }

    // ==================== Mouse & Keyboard Interaction ====================

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Close();
        else if (e.KeyCode == Keys.T) ToggleOrStartTranslation();
        else if (e.KeyCode == Keys.D) _ = OpenAiQuickDiagnoseAsync();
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

        if (_barRect.Contains(e.Location))
        {
            if (_btnAiDiagnose.Contains(e.Location)) { _ = OpenAiQuickDiagnoseAsync(); return; }
            if (_btnToggleTrans.Contains(e.Location)) { ToggleOrStartTranslation(); return; }
            if (_btnDrawer.Contains(e.Location)) { ToggleDrawer(); return; }
            if (_btnSwapLang.Contains(e.Location)) { SwapAndRetranslate(); return; }
            if (!_btnHang.IsEmpty && _btnHang.Contains(e.Location)) { HangToClotheslineAndClose(); return; }
            if (_btnCopy.Contains(e.Location))
            {
                if (_translation is { Success: true } && !string.IsNullOrWhiteSpace(_translation.FullTranslatedText))
                    CopyText(_translation.FullTranslatedText, "已复制译文");
                else
                    CopyRenderedImage();
                return;
            }
            if (_btnClose.Contains(e.Location)) { Close(); return; }
        }

        // Drag anywhere on the pinned screenshot (or empty space on footer) to place freely across any monitor,
        // or drag to the top screen edge to hang onto the Clothesline!
        _dragging = true;
        _dragOverClothesline = false;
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
            if (_onDragClotheslineProbe is not null)
            {
                var over = _onDragClotheslineProbe(cur, false);
                if (over != _dragOverClothesline) { _dragOverClothesline = over; Invalidate(); }
            }
            return;
        }

        if (!_hovered) { _hovered = true; Invalidate(); }
        int nextTool = HitTestHoverBar(e.Location);
        if (nextTool != _hoveredTool) { _hoveredTool = nextTool; Invalidate(_barRect); }
        Cursor = nextTool >= 0 ? Cursors.Hand : Cursors.SizeAll;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragging)
        {
            _dragging = false;
            Capture = false;
            var cur = PointToScreen(e.Location);
            var shouldHang = _onDragClotheslineProbe is not null && _onDragClotheslineProbe(cur, true);
            _dragOverClothesline = false;
            if (shouldHang && _onHangToClothesline is not null)
            {
                HangToClotheslineAndClose();
                return;
            }
            Cursor = HitTestHoverBar(e.Location) >= 0 ? Cursors.Hand : Cursors.SizeAll;
            Invalidate();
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
        _zoom = Math.Clamp(_zoom + (e.Delta > 0 ? 0.1f : -0.1f), 0.35f, 4.0f);
        var newW = ImageViewWidth;
        var newH = ImageViewHeight;
        // Keep zoom centered gently around the window center
        ApplyScaledBounds(Left - (newW - oldW) / 2, Top - (newH - oldH) / 2);
        ShowToast($"{(int)Math.Round(_zoom * 100)}%");
    }

    private int HitTestHoverBar(Point p)
    {
        if (_btnAiDiagnose.Contains(p)) return 6;
        if (_btnToggleTrans.Contains(p)) return 0;
        if (_btnDrawer.Contains(p)) return 1;
        if (_btnSwapLang.Contains(p)) return 2;
        if (!_btnHang.IsEmpty && _btnHang.Contains(p)) return 5;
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

        // Crisp 2px themed frame (glows green when hovering over the top Clothesline drop zone)
        var frameColor = _dragOverClothesline ? pal.HealthyDot : (_hovered || _dragging ? pal.AccentAntigravity : pal.Border);
        g.Clear(frameColor);

        // Fill image canvas backdrop (visible only when a very narrow crop is centered above the bottom action bar)
        var topCanvas = new Rectangle(BorderPad, BorderPad, ContentWidthPx, ImageViewHeight);
        g.FillRectangle(UiPaintCache.Brush(pal.Surface), topCanvas);

        var imgRect = ImageDisplayBounds;
        PaintImageAndOverlay(g, imgRect, useHiResBacking: _sharpenEnabled && _zoom > 1.01f);

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Dedicated crisp bottom action bar BELOW the image (never obstructs image text!)
        var barBg = pal.IsDark ? Color.FromArgb(24, 29, 42) : Color.FromArgb(246, 248, 252);
        var divCol = pal.Border;
        g.FillRectangle(UiPaintCache.Brush(barBg), _barRect);
        g.DrawLine(UiPaintCache.Pen(divCol, 1f), _barRect.Left, _barRect.Top, _barRect.Right, _barRect.Top);

        // Left status hint inside bottom bar (when there is room left of buttons)
        int leftAvailW = _btnAiDiagnose.Left - _barRect.Left - S(10);
        if (leftAvailW >= S(56))
        {
            var statusText = _dragOverClothesline ? "松手挂到晾衣架"
                : _isTranslating ? "✦ 识别翻译中…"
                : (!string.IsNullOrEmpty(_toastMessage) && Environment.TickCount64 < _toastExpireTick ? _toastMessage : $"{ImageViewWidth}×{ImageViewHeight}");
            var statusColor = _dragOverClothesline ? pal.HealthyDot : (_isTranslating ? pal.AccentAntigravity : pal.TextSecondary);
            UiTypography.DrawCrispText(g, statusText, UiPaintCache.PixelFont(11.5, _isTranslating || _dragOverClothesline, DeviceDpi),
                new Rectangle(_barRect.Left + S(8), _barRect.Top, leftAvailW, _barRect.Height), statusColor, barBg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        PaintToolBtn(g, _btnAiDiagnose, "⚡ AI速解", active: true, hovered: _hoveredTool == 6, Color.FromArgb(124, 58, 237), pal);
        var tLabel = _translation is { Success: true } ? (_showTranslationOverlay ? "原图" : "译图") : "译";
        PaintToolBtn(g, _btnToggleTrans, tLabel, active: _showTranslationOverlay, hovered: _hoveredTool == 0, pal.AccentAntigravity, pal);
        PaintToolBtn(g, _btnDrawer, "对照", active: _showBilingualDrawer, hovered: _hoveredTool == 1, pal.AccentAntigravity, pal);
        PaintToolBtn(g, _btnSwapLang, "中⇄英", active: false, hovered: _hoveredTool == 2, pal.AccentAntigravity, pal);
        if (!_btnHang.IsEmpty)
            PaintToolBtn(g, _btnHang, "挂绳", active: _dragOverClothesline, hovered: _hoveredTool == 5, pal.AccentAccount, pal);
        PaintToolBtn(g, _btnCopy, "复制", active: false, hovered: _hoveredTool == 3, pal.AccentAntigravity, pal);
        PaintToolBtn(g, _btnClose, "×", active: false, hovered: _hoveredTool == 4, Color.FromArgb(220, 38, 38), pal, isDanger: true);

        // Compact floating pill ONLY when translating/toast AND the bottom bar had no left space
        if (leftAvailW < S(56) && (_isTranslating || (!string.IsNullOrEmpty(_toastMessage) && Environment.TickCount64 < _toastExpireTick)))
        {
            var msg = _isTranslating ? "✦ 识别翻译中…" : _toastMessage!;
            var toastFont = UiPaintCache.PixelFont(10.5, true, DeviceDpi);
            var measuredW = TextRenderer.MeasureText(g, msg, toastFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            var tw = Math.Min(ContentWidthPx - 12, Math.Max(S(88), measuredW + S(20)));
            var th = S(22);
            var tr = new Rectangle(BorderPad + (ContentWidthPx - tw) / 2, _barRect.Top + (_barRect.Height - th) / 2, tw, th);
            UiPaintCache.DrawRounded(g, tr, Color.FromArgb(242, 18, 24, 38), Color.FromArgb(120, pal.AccentAntigravity), th / 2, 1f);
            UiTypography.DrawCrispText(g, msg, toastFont, tr, Color.White, Color.FromArgb(18, 24, 38),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    private void PaintImageAndOverlay(Graphics g, Rectangle imgRect, bool useHiResBacking)
    {
        if (_bitmap is null) return;

        bool isExact1x = imgRect.Width == _bitmap.Width && imgRect.Height == _bitmap.Height;
        Bitmap srcBmp = !_sharpenEnabled
            ? _bitmap
            : (useHiResBacking ? (EnsureHiRes2xBitmap() ?? _sharp1xBitmap ?? _bitmap) : (_sharp1xBitmap ?? _bitmap));

        if (isExact1x && srcBmp.Width == imgRect.Width && srcBmp.Height == imgRect.Height)
        {
            // Bit-exact 1:1 physical blit with PixelOffsetMode.None prevents half-pixel GDI+ blur!
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawImage(srcBmp, imgRect, 0, 0, srcBmp.Width, srcBmp.Height, GraphicsUnit.Pixel);
        }
        else
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var wrap = new ImageAttributes();
            wrap.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(srcBmp, imgRect, 0, 0, srcBmp.Width, srcBmp.Height, GraphicsUnit.Pixel, wrap);
        }

        if (!_showTranslationOverlay || _translation is not { Success: true, Lines.Count: > 0 }) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float sx = imgRect.Width / (float)_bitmap.Width;
        float sy = imgRect.Height / (float)_bitmap.Height;
        float fontScaleFloor = MathF.Max(1.0f, sy);
        var lines = _translation.Lines;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line.TranslatedText)) continue;

            float rx = imgRect.Left + line.Bounds.X * sx;
            float ry = imgRect.Top + line.Bounds.Y * sy;
            float rw = MathF.Max(26f * sx, line.Bounds.Width * sx);
            float rh = MathF.Max(16f * sy, line.Bounds.Height * sy);

            // Find the nearest sibling block on the same horizontal band to allow clean expansion without overlapping it
            float maxRight = imgRect.Right - 3f;
            for (int j = 0; j < lines.Count; j++)
            {
                if (j == i) continue;
                var other = lines[j];
                float oy = imgRect.Top + other.Bounds.Y * sy;
                float oh = MathF.Max(14f * sy, other.Bounds.Height * sy);
                float ox = imgRect.Left + other.Bounds.X * sx;
                float overlapY = MathF.Min(ry + rh, oy + oh) - MathF.Max(ry, oy);
                if (ox > rx + 8f && overlapY > MathF.Min(rh, oh) * 0.35f)
                    maxRight = MathF.Min(maxRight, ox - 4f);
            }
            float maxAvailW = MathF.Max(rw + 6f, maxRight - rx);

            // Target readable pixel height; small Chinese glyphs (<14.5px) use Bold to stay razor sharp without faint strokes
            float targetPx = Math.Clamp(rh * 0.88f, 13.0f * fontScaleFloor, 56f * fontScaleFloor);
            bool useBold = targetPx <= 14.5f * fontScaleFloor;
            var font = UiPaintCache.PixelFont(targetPx, useBold, 96);
            var measured = TextRenderer.MeasureText(g, line.TranslatedText, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            int padX = Math.Max(6, (int)MathF.Round(5f * sx));
            float neededW = measured.Width + padX * 2;
            float boxW = MathF.Min(maxAvailW, MathF.Max(rw + 6f, neededW));

            Font finalFont = font;
            Size finalMeasured = measured;
            if (boxW < neededW - 2f && measured.Width > 1f)
            {
                float shrink = Math.Clamp((boxW - padX * 2) / measured.Width, 0.68f, 1.0f);
                float fitPx = Math.Clamp(targetPx * shrink, 11.5f * fontScaleFloor, 52f * fontScaleFloor);
                finalFont = UiPaintCache.PixelFont(fitPx, fitPx <= 14.5f * fontScaleFloor, 96);
                finalMeasured = TextRenderer.MeasureText(g, line.TranslatedText, finalFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                boxW = MathF.Min(maxAvailW, MathF.Max(rw + 6f, finalMeasured.Width + padX * 2));
            }

            DrawTranslatedLineBox(g, imgRect, rx, ry, boxW, rh, line, finalFont, finalMeasured, padX);
        }
    }

    private static void DrawTranslatedLineBox(Graphics g, Rectangle imgRect, float x, float y, float w, float h, TranslatedLineBlock line, Font font, Size measured, int padX)
    {
        // Fully opaque background (A=255) masks original glyphs cleanly AND enables native Windows ClearType subpixel rendering!
        var opaqueBg = Color.FromArgb(255, line.SampledBg.R, line.SampledBg.G, line.SampledBg.B);
        var opaqueFg = Color.FromArgb(255, line.SampledFg.R, line.SampledFg.G, line.SampledFg.B);
        var borderCol = SwitcherPalette.BlendColor(opaqueBg, opaqueFg, 0.14);

        int boxH = Math.Max((int)MathF.Ceiling(h + 4f), measured.Height + 6);
        int boxW = Math.Max(20, (int)MathF.Ceiling(w));
        int boxX = Math.Clamp((int)MathF.Floor(x - 2f), imgRect.Left + 1, Math.Max(imgRect.Left + 1, imgRect.Right - boxW - 1));
        int boxY = Math.Clamp((int)MathF.Floor(y + (h - boxH) * 0.5f), imgRect.Top + 1, Math.Max(imgRect.Top + 1, imgRect.Bottom - boxH - 1));
        var box = new Rectangle(boxX, boxY, Math.Min(boxW, imgRect.Right - boxX - 1), Math.Min(boxH, imgRect.Bottom - boxY - 1));

        UiPaintCache.DrawRounded(g, box, opaqueBg, borderCol, Math.Min(5, box.Height / 3), 0.85f);

        var textRect = new Rectangle(box.X + padX - 1, box.Y, Math.Max(4, box.Width - padX * 2 + 2), box.Height);
        UiTypography.DrawCrispText(
            g,
            line.TranslatedText,
            font,
            textRect,
            opaqueFg,
            opaqueBg,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void PaintToolBtn(Graphics g, Rectangle rect, string text, bool active, bool hovered, Color accent, SwitcherPalette pal, bool isDanger = false)
    {
        var bg = active
            ? accent
            : (isDanger && hovered ? Color.FromArgb(225, 220, 38, 38)
                : (hovered ? (pal.IsDark ? Color.FromArgb(52, 62, 84) : Color.FromArgb(226, 232, 244))
                    : (pal.IsDark ? Color.FromArgb(35, 42, 60) : Color.FromArgb(236, 240, 248))));
        var fg = active || (isDanger && hovered) ? Color.White : pal.TextPrimary;
        var border = active || (isDanger && hovered) ? Color.Transparent : pal.Border;
        UiPaintCache.DrawRounded(g, rect, bg, border, 6, 0.8f);
        UiTypography.DrawCrispText(g, text, UiPaintCache.PixelFont(11.5, active || hovered, DeviceDpi), rect, fg, bg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            _bitmap?.Dispose();
            _bitmap = null;
            _sharp1xBitmap?.Dispose();
            _sharp1xBitmap = null;
            _hiRes2xBitmap?.Dispose();
            _hiRes2xBitmap = null;
            _ctxMenu?.Dispose();
            _ctxMenu = null;
        }
        base.Dispose(disposing);
    }
}
