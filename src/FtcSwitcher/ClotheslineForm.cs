using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed class ClotheslinePhotoItem : IDisposable
{
    public required string Id { get; init; }
    public required string FilePath { get; init; }
    public int OrigWidth { get; init; }
    public int OrigHeight { get; init; }
    public DateTime AddedAtLocal { get; init; }
    public float BaseTiltDeg { get; init; }
    public float SwingAngleDeg { get; set; }
    public float SwingVelocity { get; set; }
    public float HoverT { get; set; }
    public Bitmap Thumbnail { get; set; } = null!;
    public ScreenshotTranslationResult? CachedTranslation { get; set; }

    public void Dispose()
    {
        Thumbnail?.Dispose();
        Thumbnail = null!;
    }
}

/// <summary>
/// Top-edge desktop "Clothesline" (晾衣架) floating Dynamic Island photo rack.
/// - Renders via persistent zero-copy 32-bit CreateDIBSection + UpdateLayeredWindow (WS_EX_LAYERED)
///   with full per-pixel anti-aliased alpha, rounded obsidian frosted glass, soft ambient shadows,
///   click-through transparent margins, and ZERO window resizes during spring expand/collapse morphs.
/// - Rests as a whisper-sleek Dynamic Island pill at top-center (compact ~30KB idle buffer);
///   glides smoothly at 100-120fps into an artisanal braided-rope &amp; wooden-clothespin showcase.
/// - Persists full-resolution PNGs on disk (%LOCALAPPDATA%\FtcSwitcher\clothesline) while keeping only
///   tiny sharpened thumbnails in RAM.
/// </summary>
internal sealed class ClotheslineForm : Form
{
    private const int MaxPhotos = 24;
    private const string LayoutFileName = "layout.json";
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExLayered = 0x00080000;
    private const int WmEraseBkgnd = 0x0014;
    private const int WmPaint = 0x000F;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int WmClipboardUpdate = 0x031D;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint BiSize;
        public int BiWidth;
        public int BiHeight;
        public ushort BiPlanes;
        public ushort BiBitCount;
        public uint BiCompression;
        public uint BiSizeImage;
        public int BiXPelsPerMeter;
        public int BiYPelsPerMeter;
        public uint BiClrUsed;
        public uint BiClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr Hdc;
        public bool FErase;
        public int RcLeft, RcTop, RcRight, RcBottom;
        public bool FRestore, FIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? RgbReserved;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst, ref NativeSize psize,
        IntPtr hdcSrc, ref NativePoint pprSrc, int crKey, ref BlendFunction pblend, int dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PaintStruct lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPaint(IntPtr hWnd, ref PaintStruct lpPaint);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BitmapInfoHeader pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private static readonly HashSet<string> SupportedImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff"
    };

    private static StringFormat CreateTypographicFormat(StringAlignment align)
    {
        var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        sf.Alignment = align;
        sf.LineAlignment = StringAlignment.Center;
        sf.Trimming = StringTrimming.EllipsisCharacter;
        sf.HotkeyPrefix = HotkeyPrefix.None;
        return sf;
    }

    private static readonly StringFormat SfCenter = CreateTypographicFormat(StringAlignment.Center);
    private static readonly StringFormat SfLeft = CreateTypographicFormat(StringAlignment.Near);

    private Font? _microFontRegular;
    private Font? _microFontBold;
    private int _microFontDpi;

    private Font MicroFont(bool bold)
    {
        int dpi = Math.Max(96, DeviceDpi);
        if (_microFontDpi != dpi || _microFontRegular is null || _microFontBold is null)
        {
            _microFontRegular?.Dispose();
            _microFontBold?.Dispose();
            float sz = MathF.Max(10f, MathF.Round(10.5f * dpi / 96f));
            _microFontRegular = new Font(UiTypography.PrimaryFamilyName, sz, FontStyle.Regular, GraphicsUnit.Pixel);
            _microFontBold = new Font(UiTypography.PrimaryFamilyName, sz, FontStyle.Bold, GraphicsUnit.Pixel);
            _microFontDpi = dpi;
        }
        return bold ? _microFontBold : _microFontRegular;
    }

    private readonly Func<SwitcherPalette> _paletteProvider;
    private readonly Func<UiCornerStyle> _cornerProvider;
    private readonly Action<Bitmap, Point, bool, ScreenshotTranslationResult?> _onPopOutPin;
    private readonly Action _onMemoryCleanup;
    private readonly string _storeDir;
    private readonly List<ClotheslinePhotoItem> _items = [];
    private readonly List<(Rectangle CardRect, Rectangle ViewBtn, Rectangle CopyBtn, Rectangle DelBtn, ClotheslinePhotoItem Item)> _cardHits = [];
    private readonly System.Windows.Forms.Timer _hoverWatchTimer;
    private readonly object _animKey = new();
    private readonly float[] _headerHoverT = new float[6];

    // Persistent zero-copy GDI DIBSection for ultra-fast 120fps UpdateLayeredWindow
    private IntPtr _dibDc;
    private IntPtr _hDib;
    private IntPtr _hOldDib;
    private IntPtr _dibBits;
    private Bitmap? _dibBitmap;
    private int _dibW;
    private int _dibH;

    // State & smooth unified motion variables
    private bool _expanded;
    private bool _pinnedOpen;
    private bool _autoCatchClipboard;
    private bool _clipboardListenerActive;
    private bool _dragDropHighlight;
    private bool _modalDialogOpen;
    private bool _isFullCanvasMode;
    private bool _pillHovered;
    private bool _emptyAddHovered;
    private bool _headerDragHovered;

    private float _expandT;
    private float _expandVel;
    private float _pillHoverT;
    private float _dragGlowT;
    private float _emptyAddHoverT;
    private float _toastAlphaT;
    private float _displayExpandedWidth;
    private float _scrollOffsetPx;
    private float _targetScrollOffsetPx;

    private int _hoveredCardIndex = -1;
    private int _hoveredCardBtn = -1; // 0=card/view, 1=copy, 2=delete
    private int _hoveredHeaderBtn = -1; // 0=paste, 1=pick, 2=autoCatch, 3=pin, 4=clear, 5=collapse
    private long _leaveStartTick;
    private long _edgeEnterTick;
    private long _lastClipboardImageHash;
    private string? _toastText;
    private long _toastExpireTick;

    private bool _cardMouseDown;
    private int _cardMouseDownIndex = -1;
    private Point _cardMouseDownPt;

    private float _anchorCenterXRatio = 0.5f;
    private bool _barDragPending;
    private bool _barDragging;
    private bool _barDragStartedExpanded;
    private int _barDragStartCursorX;
    private int _barDragStartCenterX;
    private int _barDragLastCenterX;

    private Rectangle _btnPaste, _btnPickFile, _btnAutoCatch, _btnPinOpen, _btnClear, _btnCollapse;
    private Rectangle _emptyAddRect;
    private RectangleF _lastPanelRect;
    private int _lastScreenX;
    private int _lastScreenY;
    private ContextMenuStrip? _cardMenu;

    public ClotheslineForm(
        Func<SwitcherPalette> paletteProvider,
        Func<UiCornerStyle> cornerProvider,
        Action<Bitmap, Point, bool, ScreenshotTranslationResult?> onPopOutPin,
        Action onMemoryCleanup,
        string? appDataOverride = null,
        bool enableEdgeTimer = true)
    {
        _paletteProvider = paletteProvider;
        _cornerProvider = cornerProvider;
        _onPopOutPin = onPopOutPin;
        _onMemoryCleanup = onMemoryCleanup;
        _storeDir = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "clothesline");

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AllowDrop = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

        _hoverWatchTimer = new System.Windows.Forms.Timer { Interval = 40 };
        _hoverWatchTimer.Tick += (_, _) => PollTopEdgeAndAutoHide();
        if (enableEdgeTimer) _hoverWatchTimer.Start();

        LoadPersistedLayout();
        LoadPersistedPhotos();
        _displayExpandedWidth = TargetExpandedWidth;
        SyncInitialBoundsWithoutHandle();
    }

    public int ItemCount => _items.Count;
    public bool IsExpanded => _expanded;
    public bool IsPinnedOpen => _pinnedOpen;
    public bool AutoCatchClipboard => _autoCatchClipboard;
    internal float AnchorCenterXRatio => _anchorCenterXRatio;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExLayered;
            return cp;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    private int S(double px) => (int)Math.Round(px * Math.Max(96, DeviceDpi) / 96.0, MidpointRounding.AwayFromZero);
    private float Sf(double px) => (float)(px * Math.Max(96, DeviceDpi) / 96.0);

    private Rectangle PrimaryMonitorBounds => Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

    private int EdgeMarginX => S(12);
    private int ShadowPadX => S(24);
    private int ShadowPadBottom => S(24);
    private float BaseCollapsedWidth => _items.Count > 0 ? Sf(148) : Sf(100);
    private float BaseCollapsedHeight => _items.Count > 0 ? Sf(26) : Sf(12);
    private float BaseCollapsedTop => _items.Count > 0 ? Sf(5) : Sf(4);
    private float ExpandedTop => Sf(6);
    private float ExpandedHeight => Sf(214);

    private float TargetExpandedWidth
    {
        get
        {
            var mon = PrimaryMonitorBounds;
            float minW = Sf(628);
            float maxW = Math.Min(mon.Width - Sf(88), Sf(1100));
            float idealW = _items.Count == 0
                ? Sf(628)
                : Sf(52) + Math.Max(4, Math.Min(_items.Count, 6)) * Sf(158);
            return Math.Clamp(idealW, minW, Math.Max(minW, maxW));
        }
    }

    private int ComputeAnchoredCenterX(Rectangle mon)
    {
        int halfW = (int)MathF.Ceiling(BaseCollapsedWidth * 0.5f) + EdgeMarginX;
        int minCx = mon.Left + halfW;
        int maxCx = mon.Right - halfW;
        if (minCx >= maxCx) return mon.Left + mon.Width / 2;
        int rawCx = mon.Left + (int)MathF.Round(mon.Width * _anchorCenterXRatio);
        return Math.Clamp(rawCx, minCx, maxCx);
    }

    private int ComputeExpandedCenterX(Rectangle mon, float expandedWidth, int anchorCenterX)
    {
        int halfW = (int)MathF.Ceiling(expandedWidth * 0.5f) + EdgeMarginX;
        int minCx = mon.Left + halfW;
        int maxCx = mon.Right - halfW;
        if (minCx >= maxCx) return mon.Left + mon.Width / 2;
        return Math.Clamp(anchorCenterX, minCx, maxCx);
    }

    private (int ScreenX, int ScreenY, int CanvasW, int CanvasH) ComputeCanvasBounds(bool fullCanvas)
    {
        var mon = PrimaryMonitorBounds;
        int anchorCenterX = ComputeAnchoredCenterX(mon);
        int centerX = anchorCenterX;
        int w, h;
        if (!fullCanvas)
        {
            w = ((int)MathF.Ceiling(Sf(176) + ShadowPadX * 2)) & ~1;
            h = (int)MathF.Ceiling(Sf(36) + ShadowPadBottom);
        }
        else
        {
            float maxExpW = MathF.Max(_displayExpandedWidth, TargetExpandedWidth);
            w = ((int)MathF.Ceiling(maxExpW + ShadowPadX * 2)) & ~1;
            h = (int)MathF.Ceiling(ExpandedTop + ExpandedHeight + ShadowPadBottom);
            int expCenterX = ComputeExpandedCenterX(mon, maxExpW, anchorCenterX);
            float tW = UiMotion.EaseOutCubic(MathF.Min(1f, _expandT * 1.12f));
            centerX = (int)MathF.Round(UiMotion.Lerp(anchorCenterX, expCenterX, tW));
        }
        w = Math.Max(120, w);
        h = Math.Max(48, h);
        return (centerX - w / 2, mon.Top, w, h);
    }

    internal Rectangle GetCanvasBoundsForTest(bool fullCanvas)
    {
        var b = ComputeCanvasBounds(fullCanvas);
        return new Rectangle(b.ScreenX, b.ScreenY, b.CanvasW, b.CanvasH);
    }

    internal void SetAnchorCenterXRatio(float ratio, bool persist = false)
    {
        _anchorCenterXRatio = float.IsFinite(ratio) ? Math.Clamp(ratio, 0f, 1f) : 0.5f;
        ApplyCurrentHorizontalPosition();
        if (persist) SavePersistedLayout();
    }

    private void ApplyCurrentHorizontalPosition()
    {
        if (IsDisposed) return;
        if (!IsHandleCreated)
        {
            SyncInitialBoundsWithoutHandle();
            return;
        }
        var (sx, sy, cw, ch) = ComputeCanvasBounds(_isFullCanvasMode);
        if (_dibBitmap is not null && _dibW == cw && _dibH == ch)
        {
            _lastScreenX = sx;
            _lastScreenY = sy;
            DesktopWin32.MoveTopMostNoActivate(Handle, sx, sy);
        }
        else
        {
            PresentCurrentFrame();
        }
    }

    private void SyncInitialBoundsWithoutHandle()
    {
        var b = ComputeCanvasBounds(_isFullCanvasMode);
        if (!IsHandleCreated)
            Bounds = new Rectangle(b.ScreenX, b.ScreenY, b.CanvasW, b.CanvasH);
    }

    // ==================== Public API ====================

    public ClotheslinePhotoItem? HangBitmap(Bitmap sourceBitmap, ScreenshotTranslationResult? translation = null, bool revealBriefly = true)
    {
        if (IsDisposed || sourceBitmap is null || sourceBitmap.Width < 4 || sourceBitmap.Height < 4) return null;
        try
        {
            Directory.CreateDirectory(_storeDir);
            var id = $"clip-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..6]}";
            var path = Path.Combine(_storeDir, id + ".png");
            sourceBitmap.Save(path, ImageFormat.Png);

            var thumb = CreateCrispThumbnail(sourceBitmap, S(124), S(82));
            var tilt = ((_items.Count % 2 == 0) ? -1f : 1f) * (1.3f + (_items.Count % 3) * 0.45f);
            var item = new ClotheslinePhotoItem
            {
                Id = id,
                FilePath = path,
                OrigWidth = sourceBitmap.Width,
                OrigHeight = sourceBitmap.Height,
                AddedAtLocal = DateTime.Now,
                BaseTiltDeg = tilt,
                SwingAngleDeg = tilt > 0 ? 6.5f : -6.5f,
                SwingVelocity = 0f,
                Thumbnail = thumb,
                CachedTranslation = translation
            };

            _items.Insert(0, item);
            _targetScrollOffsetPx = 0f;

            while (_items.Count > MaxPhotos)
            {
                var tail = _items[^1];
                _items.RemoveAt(_items.Count - 1);
                DeleteItemFilesAndDispose(tail);
            }

            if (revealBriefly)
            {
                SetExpanded(true);
                _leaveStartTick = Environment.TickCount64 + 1600;
                ShowToast($"✓ 已挂到晾衣架（共 {_items.Count} 张）");
            }
            if (!Visible) Show();
            RequestAnimation();
            PresentCurrentFrame();
            return item;
        }
        catch { return null; }
    }

    public int HangImageFiles(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
            var ext = Path.GetExtension(raw);
            if (!SupportedImageExts.Contains(ext)) continue;
            try
            {
                using var img = Image.FromFile(raw);
                using var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);
                if (HangBitmap(bmp, null, revealBriefly: false) is not null) added++;
            }
            catch { }
        }
        if (added > 0)
        {
            SetExpanded(true);
            _leaveStartTick = Environment.TickCount64 + 1800;
            ShowToast($"✓ 已挂起 {added} 张照片（共 {_items.Count} 张）");
            if (!Visible) Show();
            RequestAnimation();
            PresentCurrentFrame();
        }
        return added;
    }

    public bool HangFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsImage())
            {
                using var img = Clipboard.GetImage();
                if (img is not null)
                {
                    using var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);
                    return HangBitmap(bmp) is not null;
                }
            }
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
                if (HangImageFiles(files) > 0) return true;
            }
            ShowToast("剪贴板里暂时没有图片");
        }
        catch { ShowToast("读取剪贴板图片失败"); }
        return false;
    }

    public bool RemoveItem(string id)
    {
        var idx = _items.FindIndex(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        var item = _items[idx];
        _items.RemoveAt(idx);
        DeleteItemFilesAndDispose(item);
        _hoveredCardIndex = -1;
        ClampScroll();
        RequestAnimation();
        PresentCurrentFrame();
        _onMemoryCleanup();
        return true;
    }

    public void ClearAll()
    {
        foreach (var it in _items) DeleteItemFilesAndDispose(it);
        _items.Clear();
        _scrollOffsetPx = 0f;
        _targetScrollOffsetPx = 0f;
        _hoveredCardIndex = -1;
        ShowToast("已清空晾衣架");
        RequestAnimation();
        PresentCurrentFrame();
        _onMemoryCleanup();
    }

    public void ToggleExpandedManual()
    {
        if (!Visible) Show();
        SetExpanded(!_expanded);
        if (_expanded) _leaveStartTick = Environment.TickCount64 + 2600;
    }

    public void SetExpanded(bool expand)
    {
        if (_expanded == expand && ((expand && _expandT >= 0.995f) || (!expand && _expandT <= 0.005f)))
            return;

        _expanded = expand;
        if (expand)
        {
            _isFullCanvasMode = true;
            _edgeEnterTick = 0;
        }
        else
        {
            _dragDropHighlight = false;
            _hoveredCardIndex = -1;
            _hoveredHeaderBtn = -1;
            _emptyAddHovered = false;
            _headerDragHovered = false;
        }

        if (IsHandleCreated && Visible)
        {
            RequestAnimation();
            PresentCurrentFrame();
        }
        else
        {
            _expandT = expand ? 1f : 0f;
            _expandVel = 0f;
            _displayExpandedWidth = TargetExpandedWidth;
            _isFullCanvasMode = expand;
            SyncInitialBoundsWithoutHandle();
            if (IsHandleCreated) PresentCurrentFrame();
        }
    }

    /// <summary>
    /// Called while dragging a PinnedScreenshotForm across the desktop.
    /// Automatically reveals the Clothesline when cursor nears the top edge and returns true on drop.
    /// </summary>
    public bool HandlePinDragProbe(Point screenCursor, bool isDrop)
    {
        if (IsDisposed) return false;
        var mon = PrimaryMonitorBounds;
        var dropZoneH = _expanded ? (int)MathF.Ceiling(ExpandedTop + ExpandedHeight + Sf(20)) : S(44);
        var dropZone = new Rectangle(mon.Left + S(40), mon.Top - 8, mon.Width - S(80), dropZoneH);
        bool inZone = dropZone.Contains(screenCursor);

        if (inZone && !isDrop)
        {
            if (!Visible) Show();
            if (!_dragDropHighlight)
            {
                _dragDropHighlight = true;
                RequestAnimation();
            }
            if (!_expanded) SetExpanded(true);
            _leaveStartTick = Environment.TickCount64 + 1200;
            return true;
        }

        if (isDrop)
        {
            var shouldAccept = inZone || (_dragDropHighlight && screenCursor.Y <= mon.Top + (int)MathF.Ceiling(ExpandedTop + ExpandedHeight + Sf(28)));
            _dragDropHighlight = false;
            if (!shouldAccept && !_pinnedOpen && _expanded) SetExpanded(false);
            RequestAnimation();
            return shouldAccept;
        }

        if (_dragDropHighlight)
        {
            _dragDropHighlight = false;
            RequestAnimation();
        }
        return false;
    }

    public void SetAutoCatchClipboard(bool enabled)
    {
        if (_autoCatchClipboard == enabled) return;
        _autoCatchClipboard = enabled;
        SyncClipboardListener();
        ShowToast(enabled ? "✓ 已开启自动收纳剪贴板截图" : "已关闭自动收图");
        RequestAnimation();
    }

    // ==================== Layered Window & Zero-Copy DIB Presentation ====================

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            // Disable Win11 DWM non-client frame, corner rounding, border, and rectangular shadow
            int ncDisabled = 1, noRound = 1, noBorder = unchecked((int)0xFFFFFFFE);
            _ = DwmSetWindowAttribute(Handle, 2, ref ncDisabled, sizeof(int));
            _ = DwmSetWindowAttribute(Handle, 33, ref noRound, sizeof(int));
            _ = DwmSetWindowAttribute(Handle, 34, ref noBorder, sizeof(int));
        }
        catch { }
        SyncClipboardListener();
        PresentCurrentFrame();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated)
            PresentCurrentFrame();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate;
            return;
        }
        if (m.Msg == WmEraseBkgnd)
        {
            m.Result = (IntPtr)1;
            return;
        }
        if (m.Msg == WmPaint)
        {
            BeginPaint(Handle, out var ps);
            EndPaint(Handle, ref ps);
            PresentCurrentFrame();
            return;
        }
        if (m.Msg == WmClipboardUpdate && _autoCatchClipboard && !IsDisposed)
        {
            TryAutoCatchClipboardImage();
            return;
        }
        base.WndProc(ref m);
    }

    private void EnsureDibSurface(int width, int height)
    {
        if (_dibBitmap is not null && _dibW == width && _dibH == height) return;
        ReleaseDibSurface();

        var screenDc = GetDC(IntPtr.Zero);
        try
        {
            _dibDc = CreateCompatibleDC(screenDc);
            var bmi = new BitmapInfoHeader
            {
                BiSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                BiWidth = width,
                BiHeight = -height, // Top-down 32-bit BGRA DIB matching GDI+ scanlines
                BiPlanes = 1,
                BiBitCount = 32,
                BiCompression = 0 // BI_RGB
            };
            _hDib = CreateDIBSection(_dibDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_hDib == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                DeleteDC(_dibDc);
                _dibDc = IntPtr.Zero;
                return;
            }
            _hOldDib = SelectObject(_dibDc, _hDib);
            _dibBitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, _dibBits);
            _dibW = width;
            _dibH = height;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseDibSurface()
    {
        _dibBitmap?.Dispose();
        _dibBitmap = null;
        if (_dibDc != IntPtr.Zero)
        {
            if (_hOldDib != IntPtr.Zero) SelectObject(_dibDc, _hOldDib);
            if (_hDib != IntPtr.Zero) DeleteObject(_hDib);
            DeleteDC(_dibDc);
        }
        _dibDc = IntPtr.Zero;
        _hDib = IntPtr.Zero;
        _hOldDib = IntPtr.Zero;
        _dibBits = IntPtr.Zero;
        _dibW = 0;
        _dibH = 0;
    }

    private void PresentCurrentFrame()
    {
        if (IsDisposed || !IsHandleCreated) return;
        var (sx, sy, cw, ch) = ComputeCanvasBounds(_isFullCanvasMode);
        _lastScreenX = sx;
        _lastScreenY = sy;
        EnsureDibSurface(cw, ch);
        if (_dibBitmap is null || _dibDc == IntPtr.Zero) return;

        using (var g = Graphics.FromImage(_dibBitmap))
        {
            g.Clear(Color.Transparent);
            PaintCanvas(g, cw, ch, _expandT, _pillHoverT, _hoveredCardIndex, _dragGlowT);
        }

        var screenDc = GetDC(IntPtr.Zero);
        try
        {
            var dstPt = new NativePoint { X = sx, Y = sy };
            var sz = new NativeSize { Cx = cw, Cy = ch };
            var srcPt = new NativePoint { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };
            UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref sz, _dibDc, ref srcPt, 0, ref blend, UlwAlpha);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // ==================== Unified High-FPS Spring & Damping Engine ====================

    private void RequestAnimation()
    {
        if (IsDisposed || !IsHandleCreated) return;
        UiMotionClock.Request(_animKey, StepAnimation);
    }

    private bool StepAnimation(float dt)
    {
        if (IsDisposed || !IsHandleCreated) return false;
        bool alive = false;

        // 1. Dynamic Island morph spring (snappy, critically damped, zero bounce jitter)
        float targetExpand = _expanded ? 1f : 0f;
        float stiffness = _expanded ? 430f : 500f;
        float damping = _expanded ? 32.5f : 36.5f;
        if (UiMotion.Spring(ref _expandT, ref _expandVel, targetExpand, stiffness, damping, dt, 0.002f))
            alive = true;
        _expandT = Math.Clamp(_expandT, 0f, 1f);

        // 2. Smooth expanded width adaptation when photos are added/removed
        float targetW = TargetExpandedWidth;
        if (UiMotion.Damp(ref _displayExpandedWidth, targetW, 14f, dt, 0.5f))
            alive = true;

        // 3. Collapsed pill hover glow & subtle stretch
        alive |= UiMotion.Damp(ref _pillHoverT, (!_expanded && _pillHovered) ? 1f : 0f, 18f, dt, 0.005f);

        // 4. Drag-over emerald glow pulse
        alive |= UiMotion.Damp(ref _dragGlowT, _dragDropHighlight ? 1f : 0f, 16f, dt, 0.005f);

        // 5. Empty state '+' drop button hover
        alive |= UiMotion.Damp(ref _emptyAddHoverT, _emptyAddHovered ? 1f : 0f, 18f, dt, 0.005f);

        // 6. Toast fade-in / fade-out
        bool toastVisible = !string.IsNullOrEmpty(_toastText) && Environment.TickCount64 < _toastExpireTick;
        if (toastVisible)
        {
            UiMotion.Damp(ref _toastAlphaT, 1f, 20f, dt, 0.008f);
            alive = true; // keep ticking lightly until toast expires & fades out cleanly
        }
        else if (_toastAlphaT > 0.005f)
        {
            alive |= UiMotion.Damp(ref _toastAlphaT, 0f, 14f, dt, 0.008f);
            if (_toastAlphaT <= 0.005f) _toastText = null;
        }

        // 7. Smooth horizontal wheel scroll
        ClampScroll();
        if (UiMotion.Damp(ref _scrollOffsetPx, _targetScrollOffsetPx, 18f, dt, 0.35f))
            alive = true;

        // 8. Header button hover fades
        for (int i = 0; i < _headerHoverT.Length; i++)
        {
            float tgt = _expanded && _hoveredHeaderBtn == i ? 1f : 0f;
            alive |= UiMotion.Damp(ref _headerHoverT[i], tgt, 20f, dt, 0.008f);
        }

        // 9. Photo card pendulum swing + hover lift/chip reveal
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            bool isHov = _expanded && i == _hoveredCardIndex;
            float ht = it.HoverT;
            if (UiMotion.Damp(ref ht, isHov ? 1f : 0f, 19f, dt, 0.006f))
            {
                it.HoverT = ht;
                alive = true;
            }
            else it.HoverT = ht;

            float targetAngle = isHov ? -it.BaseTiltDeg : 0f;
            float angle = it.SwingAngleDeg;
            float vel = it.SwingVelocity;
            if (UiMotion.Spring(ref angle, ref vel, targetAngle, 210f, 12.5f, dt, 0.06f))
            {
                it.SwingAngleDeg = angle;
                it.SwingVelocity = vel;
                alive = true;
            }
            else
            {
                it.SwingAngleDeg = angle;
                it.SwingVelocity = vel;
            }
        }

        // 10. Compact window back to tiny ~30KB idle pill ONLY AFTER fully settled at collapsed state!
        if (!alive && !_expanded && _expandT <= 0.001f && _pillHoverT <= 0.001f && _isFullCanvasMode)
        {
            _isFullCanvasMode = false;
            PresentCurrentFrame();
            UiPaintCache.TrimTransientResources();
            return false;
        }

        PresentCurrentFrame();
        return alive;
    }

    // ==================== Persistence & Clipboard Auto-Catch ====================

    private string LayoutFilePath => Path.Combine(_storeDir, LayoutFileName);

    private void LoadPersistedLayout()
    {
        try
        {
            if (!File.Exists(LayoutFilePath)) return;
            using var doc = JsonDocument.Parse(AtomicIo.ReadTextShared(LayoutFilePath));
            if (doc.RootElement.TryGetProperty("anchorCenterXRatio", out var prop)
                && prop.TryGetSingle(out var ratio)
                && float.IsFinite(ratio))
            {
                _anchorCenterXRatio = Math.Clamp(ratio, 0f, 1f);
            }
        }
        catch { }
    }

    private void SavePersistedLayout()
    {
        try
        {
            Directory.CreateDirectory(_storeDir);
            var json = JsonSerializer.Serialize(new { anchorCenterXRatio = MathF.Round(_anchorCenterXRatio, 5) }, JsonRead.Indented);
            AtomicIo.WriteText(LayoutFilePath, json);
        }
        catch { }
    }

    private void LoadPersistedPhotos()
    {
        if (!Directory.Exists(_storeDir)) return;
        try
        {
            var files = Directory.EnumerateFiles(_storeDir, "*.png")
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Take(MaxPhotos)
                .ToList();

            foreach (var fi in files)
            {
                try
                {
                    using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var img = Image.FromStream(fs);
                    using var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);

                    var idx = _items.Count;
                    var tilt = ((idx % 2 == 0) ? -1f : 1f) * (1.4f + (idx % 3) * 0.55f);
                    _items.Add(new ClotheslinePhotoItem
                    {
                        Id = Path.GetFileNameWithoutExtension(fi.Name),
                        FilePath = fi.FullName,
                        OrigWidth = bmp.Width,
                        OrigHeight = bmp.Height,
                        AddedAtLocal = fi.LastWriteTime,
                        BaseTiltDeg = tilt,
                        Thumbnail = CreateCrispThumbnail(bmp, S(124), S(82))
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    private void SyncClipboardListener()
    {
        if (!IsHandleCreated || Handle == IntPtr.Zero) return;
        if (_autoCatchClipboard && !_clipboardListenerActive)
            _clipboardListenerActive = AddClipboardFormatListener(Handle);
        else if (!_autoCatchClipboard && _clipboardListenerActive)
        {
            RemoveClipboardFormatListener(Handle);
            _clipboardListenerActive = false;
        }
    }

    private void TryAutoCatchClipboardImage()
    {
        try
        {
            if (!Clipboard.ContainsImage()) return;
            using var img = Clipboard.GetImage();
            if (img is null || img.Width < 16 || img.Height < 16) return;
            using var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);

            long sig = ComputeQuickImageSignature(bmp);
            if (sig == _lastClipboardImageHash) return;
            _lastClipboardImageHash = sig;
            HangBitmap(bmp, null, revealBriefly: true);
        }
        catch { }
    }

    private static long ComputeQuickImageSignature(Bitmap bmp)
    {
        unchecked
        {
            long h = (bmp.Width * 397L) ^ (bmp.Height * 7919L);
            int stepX = Math.Max(1, bmp.Width / 6);
            int stepY = Math.Max(1, bmp.Height / 6);
            for (int y = stepY / 2; y < bmp.Height; y += stepY)
                for (int x = stepX / 2; x < bmp.Width; x += stepX)
                    h = (h * 31L) ^ bmp.GetPixel(x, y).ToArgb();
            return h;
        }
    }

    private static Bitmap CreateCrispThumbnail(Bitmap src, int maxW, int maxH)
    {
        float ratio = Math.Min(maxW / (float)Math.Max(1, src.Width), maxH / (float)Math.Max(1, src.Height));
        int tw = Math.Max(20, (int)MathF.Round(src.Width * Math.Min(1f, ratio)));
        int th = Math.Max(16, (int)MathF.Round(src.Height * Math.Min(1f, ratio)));
        using var scaled = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var wrap = new ImageAttributes();
            wrap.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(src, new Rectangle(0, 0, tw, th), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
        }
        return ScreenshotImageEnhancer.CreateSharpened(scaled, amount: 0.45f, noiseThreshold: 3, maxDelta: 34);
    }

    private static void DeleteItemFilesAndDispose(ClotheslinePhotoItem item)
    {
        try { if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath)) File.Delete(item.FilePath); } catch { }
        item.Dispose();
    }

    // ==================== Top-Edge Hover Reveal & Smart Auto-Hide ====================

    private void PollTopEdgeAndAutoHide()
    {
        if (IsDisposed || !Visible || _barDragPending || _barDragging) return;
        var cur = Cursor.Position;
        var mon = PrimaryMonitorBounds;

        if (!_expanded)
        {
            // Fast early-out when cursor is nowhere near top edge (~0% CPU)
            if (cur.Y > mon.Top + S(48))
            {
                _edgeEnterTick = 0;
                if (_pillHovered)
                {
                    _pillHovered = false;
                    RequestAnimation();
                }
                return;
            }

            int anchorCenterX = ComputeAnchoredCenterX(mon);
            int pillHalfW = (int)MathF.Ceiling(BaseCollapsedWidth * 0.5f) + S(12);
            bool overPill = cur.X >= anchorCenterX - pillHalfW && cur.X <= anchorCenterX + pillHalfW
                && cur.Y >= mon.Top && cur.Y <= mon.Top + (int)MathF.Ceiling(BaseCollapsedTop + BaseCollapsedHeight + Sf(6));

            if (overPill != _pillHovered)
            {
                _pillHovered = overPill;
                RequestAnimation();
            }

            int triggerHalfW = Math.Max(pillHalfW + S(48), S(120));
            bool atTopEdge = cur.Y <= mon.Top + 3 && cur.Y >= mon.Top - 2
                && cur.X >= anchorCenterX - triggerHalfW && cur.X <= anchorCenterX + triggerHalfW;

            if (overPill || atTopEdge)
            {
                var now = Environment.TickCount64;
                if (_edgeEnterTick == 0) _edgeEnterTick = now;
                // Instant on pill hover (45ms anti-flyby), gentle 65ms dwell on bare top edge
                int dwellMs = overPill ? 45 : 65;
                if (now - _edgeEnterTick >= dwellMs)
                {
                    _edgeEnterTick = 0;
                    _leaveStartTick = 0;
                    SetExpanded(true);
                }
            }
            else
            {
                _edgeEnterTick = 0;
            }
            return;
        }

        if (_pinnedOpen || _dragDropHighlight || _modalDialogOpen || (_cardMenu?.Visible == true)) return;

        // Check against the actual visible island rect (with generous 18px hover halo)
        var screenPanel = new Rectangle(
            _lastScreenX + (int)MathF.Floor(_lastPanelRect.X) - S(18),
            _lastScreenY,
            (int)MathF.Ceiling(_lastPanelRect.Width) + S(36),
            (int)MathF.Ceiling(_lastPanelRect.Bottom) + S(18));

        if (screenPanel.Contains(cur))
        {
            _leaveStartTick = 0;
        }
        else
        {
            var now = Environment.TickCount64;
            if (_leaveStartTick == 0) _leaveStartTick = now + 360;
            else if (now >= _leaveStartTick)
            {
                _leaveStartTick = 0;
                SetExpanded(false);
            }
        }
    }

    private float MaxScrollPx => MathF.Max(0f, _items.Count * Sf(158) + Sf(38) - _displayExpandedWidth);

    private void ClampScroll()
    {
        float max = MaxScrollPx;
        _targetScrollOffsetPx = Math.Clamp(_targetScrollOffsetPx, 0f, max);
        _scrollOffsetPx = Math.Clamp(_scrollOffsetPx, 0f, max);
    }

    private void ShowToast(string text)
    {
        _toastText = text;
        _toastExpireTick = Environment.TickCount64 + 1700;
        RequestAnimation();
    }

    // ==================== Mouse, Drag-In & Drag-Out ====================

    protected override void OnDragEnter(DragEventArgs drgevent)
    {
        base.OnDragEnter(drgevent);
        if (drgevent.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            drgevent.Effect = DragDropEffects.Copy;
            _dragDropHighlight = true;
            SetExpanded(true);
            RequestAnimation();
        }
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        if (_dragDropHighlight)
        {
            _dragDropHighlight = false;
            RequestAnimation();
        }
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        base.OnDragDrop(drgevent);
        _dragDropHighlight = false;
        if (drgevent.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            HangImageFiles(files);
        RequestAnimation();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && _expanded)
        {
            _pinnedOpen = false;
            SetExpanded(false);
        }
        else if (e.Control && e.KeyCode == Keys.V)
        {
            HangFromClipboard();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_expanded || MaxScrollPx <= 0f) return;
        _targetScrollOffsetPx = Math.Clamp(_targetScrollOffsetPx - (e.Delta > 0 ? Sf(138) : -Sf(138)), 0f, MaxScrollPx);
        RequestAnimation();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_barDragPending || _barDragging) return;
        bool changed = _hoveredHeaderBtn != -1 || _hoveredCardIndex != -1 || _emptyAddHovered || _pillHovered || _headerDragHovered;
        _hoveredHeaderBtn = -1;
        _hoveredCardIndex = -1;
        _hoveredCardBtn = -1;
        _emptyAddHovered = false;
        _pillHovered = false;
        _headerDragHovered = false;
        Cursor = Cursors.Default;
        if (changed) RequestAnimation();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_barDragPending || _barDragging)
            FinishBarDrag(allowExpandOnClick: false);
    }

    private void BeginBarDrag(bool startedExpanded)
    {
        var b = ComputeCanvasBounds(_isFullCanvasMode);
        _barDragPending = true;
        _barDragging = false;
        _barDragStartedExpanded = startedExpanded;
        _barDragStartCursorX = Cursor.Position.X;
        _barDragStartCenterX = b.ScreenX + b.CanvasW / 2;
        _barDragLastCenterX = _barDragStartCenterX;
        _edgeEnterTick = 0;
        _leaveStartTick = 0;
        Capture = true;
    }

    private void UpdateBarDrag(int cursorScreenX)
    {
        var mon = PrimaryMonitorBounds;
        int rawCenterX = _barDragStartCenterX + (cursorScreenX - _barDragStartCursorX);
        int monCenterX = mon.Left + mon.Width / 2;
        if (Math.Abs(rawCenterX - monCenterX) <= S(8))
            rawCenterX = monCenterX;

        int halfW = _barDragStartedExpanded
            ? (int)MathF.Ceiling(MathF.Max(_displayExpandedWidth, TargetExpandedWidth) * 0.5f) + EdgeMarginX
            : (int)MathF.Ceiling(BaseCollapsedWidth * 0.5f) + EdgeMarginX;
        int minCx = mon.Left + halfW;
        int maxCx = mon.Right - halfW;
        int clamped = minCx >= maxCx ? monCenterX : Math.Clamp(rawCenterX, minCx, maxCx);
        if (clamped == _barDragLastCenterX) return;

        _barDragLastCenterX = clamped;
        _anchorCenterXRatio = mon.Width > 0
            ? Math.Clamp((clamped - mon.Left) / (float)mon.Width, 0f, 1f)
            : 0.5f;
        ApplyCurrentHorizontalPosition();
    }

    private void FinishBarDrag(bool allowExpandOnClick)
    {
        bool wasDragging = _barDragging;
        bool wasExpanded = _barDragStartedExpanded;
        _barDragPending = false;
        _barDragging = false;
        _barDragStartedExpanded = false;
        if (Capture) Capture = false;
        Cursor = _headerDragHovered ? Cursors.SizeWE : (_expanded ? Cursors.Default : Cursors.Hand);
        _leaveStartTick = 0;

        if (wasDragging)
        {
            SavePersistedLayout();
            if (!_expanded) _edgeEnterTick = Environment.TickCount64 + 400;
        }
        else if (allowExpandOnClick && !wasExpanded && !_expanded)
        {
            SetExpanded(true);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!_expanded)
        {
            if (e.Button == MouseButtons.Left)
                BeginBarDrag(startedExpanded: false);
            return;
        }
        if (_expandT < 0.60f)
        {
            if (e.Button == MouseButtons.Left && _lastPanelRect.Contains(e.Location))
                BeginBarDrag(startedExpanded: true);
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            for (int i = 0; i < _cardHits.Count; i++)
            {
                if (_cardHits[i].CardRect.Contains(e.Location))
                {
                    ShowCardContextMenu(_cardHits[i].Item, PointToScreen(e.Location));
                    return;
                }
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        // Header glass pills
        if (_btnPaste.Contains(e.Location)) { HangFromClipboard(); return; }
        if (_btnPickFile.Contains(e.Location)) { PickLocalImageFiles(); return; }
        if (_btnAutoCatch.Contains(e.Location)) { SetAutoCatchClipboard(!_autoCatchClipboard); return; }
        if (_btnPinOpen.Contains(e.Location))
        {
            _pinnedOpen = !_pinnedOpen;
            ShowToast(_pinnedOpen ? "已钉住晾衣架常驻" : "已恢复自动隐藏");
            RequestAnimation();
            return;
        }
        if (!_btnClear.IsEmpty && _btnClear.Contains(e.Location)) { ClearAll(); return; }
        if (_btnCollapse.Contains(e.Location)) { _pinnedOpen = false; SetExpanded(false); return; }

        // Empty state '+' quick add button
        if (_items.Count == 0 && !_emptyAddRect.IsEmpty && _emptyAddRect.Contains(e.Location))
        {
            PickLocalImageFiles();
            return;
        }

        // Card buttons or card body (click = pop out pin; drag down = drag-out FileDrop to WeChat/Explorer/Word)
        for (int i = 0; i < _cardHits.Count; i++)
        {
            var hit = _cardHits[i];
            if (hit.DelBtn.Contains(e.Location)) { RemoveItem(hit.Item.Id); return; }
            if (hit.CopyBtn.Contains(e.Location)) { CopyItemHighRes(hit.Item); return; }
            if (hit.ViewBtn.Contains(e.Location)) { PopOutItemAsPin(hit.Item, autoTranslate: false); return; }
            if (hit.CardRect.Contains(e.Location))
            {
                _cardMouseDown = true;
                _cardMouseDownIndex = i;
                _cardMouseDownPt = e.Location;
                return;
            }
        }

        // Empty panel / header area: drag horizontally along top edge
        if (_lastPanelRect.Contains(e.Location))
            BeginBarDrag(startedExpanded: true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_barDragPending)
        {
            var curX = Cursor.Position.X;
            if (!_barDragging && Math.Abs(curX - _barDragStartCursorX) >= 4)
            {
                _barDragging = true;
                Cursor = Cursors.SizeWE;
            }
            if (_barDragging) UpdateBarDrag(curX);
            return;
        }
        if (!_expanded)
        {
            if (!_pillHovered)
            {
                _pillHovered = true;
                Cursor = Cursors.Hand;
                RequestAnimation();
            }
            return;
        }

        // Initiate native FileDrop drag-out if user drags a hung photo > 10px
        if (_cardMouseDown && _cardMouseDownIndex >= 0 && _cardMouseDownIndex < _cardHits.Count)
        {
            int dx = e.X - _cardMouseDownPt.X, dy = e.Y - _cardMouseDownPt.Y;
            if (dx * dx + dy * dy >= 100)
            {
                _cardMouseDown = false;
                var dragItem = _cardHits[_cardMouseDownIndex].Item;
                _cardMouseDownIndex = -1;
                if (File.Exists(dragItem.FilePath))
                {
                    try
                    {
                        var data = new DataObject(DataFormats.FileDrop, new[] { dragItem.FilePath });
                        DoDragDrop(data, DragDropEffects.Copy);
                    }
                    catch { }
                }
                return;
            }
        }

        int nextHeader = HitTestHeaderBtn(e.Location);
        bool nextEmptyAdd = _items.Count == 0 && !_emptyAddRect.IsEmpty && _emptyAddRect.Contains(e.Location);
        int nextCard = -1, nextCardBtn = -1;
        for (int i = 0; i < _cardHits.Count; i++)
        {
            var h = _cardHits[i];
            if (!h.CardRect.Contains(e.Location)) continue;
            nextCard = i;
            nextCardBtn = h.DelBtn.Contains(e.Location) ? 2 : (h.CopyBtn.Contains(e.Location) ? 1 : 0);
            break;
        }

        bool nextHeaderDrag = nextHeader < 0 && nextCard < 0 && !nextEmptyAdd
            && _lastPanelRect.Contains(e.Location) && e.Y <= _lastPanelRect.Y + Sf(38);

        if (nextHeader != _hoveredHeaderBtn || nextCard != _hoveredCardIndex || nextCardBtn != _hoveredCardBtn || nextEmptyAdd != _emptyAddHovered || nextHeaderDrag != _headerDragHovered)
        {
            bool visualChanged = nextHeader != _hoveredHeaderBtn || nextCard != _hoveredCardIndex || nextCardBtn != _hoveredCardBtn || nextEmptyAdd != _emptyAddHovered;
            _hoveredHeaderBtn = nextHeader;
            _hoveredCardIndex = nextCard;
            _hoveredCardBtn = nextCardBtn;
            _emptyAddHovered = nextEmptyAdd;
            _headerDragHovered = nextHeaderDrag;
            Cursor = (nextHeader >= 0 || nextCard >= 0 || nextEmptyAdd)
                ? Cursors.Hand
                : (nextHeaderDrag ? Cursors.SizeWE : Cursors.Default);
            if (visualChanged) RequestAnimation();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _barDragPending)
        {
            FinishBarDrag(allowExpandOnClick: true);
            return;
        }
        if (e.Button == MouseButtons.Left && _cardMouseDown)
        {
            var idx = _cardMouseDownIndex;
            _cardMouseDown = false;
            _cardMouseDownIndex = -1;
            if (idx >= 0 && idx < _cardHits.Count && _cardHits[idx].CardRect.Contains(e.Location))
                PopOutItemAsPin(_cardHits[idx].Item, autoTranslate: false);
        }
    }

    private int HitTestHeaderBtn(Point pt)
    {
        if (_btnPaste.Contains(pt)) return 0;
        if (_btnPickFile.Contains(pt)) return 1;
        if (_btnAutoCatch.Contains(pt)) return 2;
        if (_btnPinOpen.Contains(pt)) return 3;
        if (!_btnClear.IsEmpty && _btnClear.Contains(pt)) return 4;
        if (_btnCollapse.Contains(pt)) return 5;
        return -1;
    }

    private void PickLocalImageFiles()
    {
        _modalDialogOpen = true;
        try
        {
            using var ofd = new OpenFileDialog
            {
                Title = "选择要挂到晾衣架的图片（支持多选）",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|所有文件 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };
            if (ofd.ShowDialog(this) == DialogResult.OK && ofd.FileNames.Length > 0)
                HangImageFiles(ofd.FileNames);
        }
        finally { _modalDialogOpen = false; }
    }

    internal Bitmap? LoadFullBitmap(ClotheslinePhotoItem item)
    {
        if (!File.Exists(item.FilePath)) return null;
        try
        {
            using var fs = new FileStream(item.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var img = Image.FromStream(fs);
            var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.DrawImage(img, 0, 0, img.Width, img.Height);
            return bmp;
        }
        catch { return null; }
    }

    private void PopOutItemAsPin(ClotheslinePhotoItem item, bool autoTranslate)
    {
        var bmp = LoadFullBitmap(item);
        if (bmp is null) { ShowToast("图片文件已失效"); return; }
        var mon = PrimaryMonitorBounds;
        int px = Math.Clamp(Left + (Width - bmp.Width) / 2, mon.Left + 24, Math.Max(mon.Left + 24, mon.Right - Math.Min(bmp.Width, 420) - 24));
        int py = mon.Top + (int)MathF.Ceiling(ExpandedTop + ExpandedHeight) + S(14);
        _onPopOutPin(bmp, new Point(px, py), autoTranslate, item.CachedTranslation);
    }

    private void CopyItemHighRes(ClotheslinePhotoItem item)
    {
        using var bmp = LoadFullBitmap(item);
        if (bmp is null) return;
        try
        {
            using var hd = ScreenshotImageEnhancer.CreateSuperResSharpened(bmp, requestedScale: 2.0f, sharpenAmount: 0.85f);
            Clipboard.SetImage(hd);
            ShowToast($"✓ 已复制超清图片 ({hd.Width}×{hd.Height})");
        }
        catch { }
    }

    private void SaveItemAsPng(ClotheslinePhotoItem item)
    {
        if (!File.Exists(item.FilePath)) return;
        _modalDialogOpen = true;
        try
        {
            using var sfd = new SaveFileDialog
            {
                Title = "另存为高清 PNG",
                Filter = "PNG 图片 (*.png)|*.png",
                FileName = $"ftc-photo-{item.AddedAtLocal:yyyyMMdd-HHmmss}.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            using var bmp = LoadFullBitmap(item);
            if (bmp is null) return;
            using var hd = ScreenshotImageEnhancer.CreateSuperResSharpened(bmp, requestedScale: 2.0f, sharpenAmount: 0.85f);
            hd.Save(sfd.FileName, ImageFormat.Png);
            ShowToast("✓ 已保存超清 PNG");
        }
        catch { ShowToast("保存失败"); }
        finally { _modalDialogOpen = false; }
    }

    private void ShowCardContextMenu(ClotheslinePhotoItem item, Point screenPt)
    {
        _cardMenu?.Dispose();
        _cardMenu = new ContextMenuStrip();
        _cardMenu.Items.Add(MakeMenuItem("📌 弹出桌面贴图查看", () => PopOutItemAsPin(item, false)));
        _cardMenu.Items.Add(MakeMenuItem("译 弹出并识别翻译", () => PopOutItemAsPin(item, true)));
        _cardMenu.Items.Add(MakeMenuItem("📋 复制超清图片 (2× 锐化)", () => CopyItemHighRes(item)));
        _cardMenu.Items.Add(MakeMenuItem("💾 另存为超清 PNG…", () => SaveItemAsPng(item)));
        _cardMenu.Items.Add(new ToolStripSeparator());
        _cardMenu.Items.Add(MakeMenuItem("🗑 从晾衣架取下", () => RemoveItem(item.Id)));
        ModernMenuStyling.Apply(_cardMenu, _paletteProvider(), _cornerProvider());
        _cardMenu.Show(screenPt);
    }

    private static ToolStripMenuItem MakeMenuItem(string text, Action action)
    {
        var mi = new ToolStripMenuItem(text);
        mi.Click += (_, _) => action();
        return mi;
    }

    // ==================== Floating Obsidian Glass Dynamic Island Painting ====================

    protected override void OnPaint(PaintEventArgs e)
    {
        PaintCanvas(e.Graphics, Width, Height, _expandT, _pillHoverT, _hoveredCardIndex, _dragGlowT);
    }

    internal void RenderStatePreview(Graphics g, int w, int h, float expandT, float pillHoverT = 0f, int hoveredCardIndex = -1, float dragGlowT = 0f)
    {
        float savedW = _displayExpandedWidth;
        _displayExpandedWidth = MathF.Min(TargetExpandedWidth, MathF.Max(Sf(540), w - ShadowPadX * 2));
        for (int i = 0; i < _items.Count; i++)
        {
            _items[i].HoverT = i == hoveredCardIndex ? 1f : 0f;
            _items[i].SwingAngleDeg = i == hoveredCardIndex ? -_items[i].BaseTiltDeg : 0f;
        }
        PaintCanvas(g, w, h, expandT, pillHoverT, hoveredCardIndex, dragGlowT);
        _displayExpandedWidth = savedW;
    }

    private void PaintCanvas(Graphics g, int canvasW, int canvasH, float expandT, float pillHoverT, int hoveredCardIdx, float dragGlowT)
    {
        var pal = _paletteProvider();
        var accent = pal.AccentAntigravity;
        var healthy = Color.FromArgb(16, 185, 129);

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // 1. Compute smoothly morphed Dynamic Island geometry centered around canvasW / 2
        float pillW = BaseCollapsedWidth + Sf(12) * pillHoverT;
        float pillH = BaseCollapsedHeight + Sf(_items.Count > 0 ? 2 : 3) * pillHoverT;
        float pillY = BaseCollapsedTop;
        float pillR = pillH * 0.5f;

        float expW = MathF.Min(_displayExpandedWidth, canvasW - ShadowPadX * 2);
        float expH = ExpandedHeight;
        float expY = ExpandedTop;
        float expR = Sf(18);

        // Staggered width/height morph curves like Apple Dynamic Island (width widens slightly ahead of height)
        float tW = UiMotion.EaseOutCubic(MathF.Min(1f, expandT * 1.12f));
        float tH = UiMotion.EaseOutQuart(expandT);
        float curW = UiMotion.Lerp(pillW, expW, tW);
        float curH = UiMotion.Lerp(pillH, expH, tH);
        float curY = UiMotion.Lerp(pillY, expY, tH);
        float curR = MathF.Min(curH * 0.5f, UiMotion.Lerp(pillR, expR, tH));
        float curX = MathF.Round((canvasW - curW) * 0.5f);
        curY = MathF.Round(curY);
        curW = MathF.Round(curW);
        curH = MathF.Round(curH);

        var panelRect = new RectangleF(curX, curY, curW, curH);
        _lastPanelRect = panelRect;

        // 2. Soft multi-layer diffused drop shadow (per-pixel alpha! Zero sharp boxes!)
        PaintSoftShadow(g, panelRect, curR, expandT, dragGlowT, healthy);

        // 3. Smoked Obsidian Frosted Glass shell with subtle theme-accent tint
        using var shellPath = CreateRoundedPathF(panelRect, curR);
        var bgTopBase = SwitcherPalette.BlendColor(Color.FromArgb(20, 24, 38), accent, 0.065);
        var bgBotBase = SwitcherPalette.BlendColor(Color.FromArgb(12, 15, 25), accent, 0.035);
        int bgAlphaTop = (int)MathF.Round(UiMotion.Lerp(_items.Count > 0 ? 228f : 196f, 236f, expandT) + pillHoverT * 18f);
        int bgAlphaBot = (int)MathF.Round(UiMotion.Lerp(_items.Count > 0 ? 236f : 208f, 244f, expandT) + pillHoverT * 14f);
        var bgTop = Color.FromArgb(Math.Clamp(bgAlphaTop, 0, 255), bgTopBase);
        var bgBot = Color.FromArgb(Math.Clamp(bgAlphaBot, 0, 255), bgBotBase);

        using (var shellGrad = new LinearGradientBrush(
            new PointF(panelRect.X, panelRect.Y),
            new PointF(panelRect.X, panelRect.Bottom + 1f),
            bgTop, bgBot))
        {
            g.FillPath(shellGrad, shellPath);
        }

        // 4. Clip interior content cleanly inside the morphing rounded glass island
        var shellClipState = g.Save();
        g.SetClip(shellPath, CombineMode.Intersect);

        // Subtle top glass specular sheen (whisper-soft liquid glass reflection)
        float sheenH = MathF.Min(curH * 0.45f, Sf(36));
        var sheenRect = new RectangleF(panelRect.X, panelRect.Y, panelRect.Width, MathF.Max(4f, sheenH));
        using (var sheenGrad = new LinearGradientBrush(
            new PointF(sheenRect.X, sheenRect.Y),
            new PointF(sheenRect.X, sheenRect.Bottom + 1f),
            Color.FromArgb((int)MathF.Round(13 + 12 * pillHoverT), 255, 255, 255),
            Color.FromArgb(0, 255, 255, 255)))
        {
            g.FillRectangle(sheenGrad, sheenRect);
        }

        // Subtle warm ambient top-center accent aurora glow inside glass
        if (expandT > 0.08f)
        {
            var glowColor = dragGlowT > 0.05f ? UiMotion.LerpColor(accent, healthy, dragGlowT) : accent;
            float gw = curW * 0.62f;
            float gh = Sf(56);
            var glowRect = new RectangleF(panelRect.X + (curW - gw) * 0.5f, panelRect.Y - gh * 0.55f, gw, gh);
            using var glowPath = new GraphicsPath();
            glowPath.AddEllipse(glowRect);
            using var pgb = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb((int)MathF.Round((22f + 26f * dragGlowT) * expandT), glowColor),
                SurroundColors = [Color.FromArgb(0, glowColor)]
            };
            g.FillPath(pgb, glowPath);
        }

        // 5. Crossfade: Collapsed Dynamic Island Pill content (fades out cleanly during first 30% of expand)
        float pillContentAlpha = UiMotion.Clamp01(1f - expandT / 0.30f);
        if (pillContentAlpha > 0.02f)
        {
            PaintCollapsedPillContent(g, panelRect, accent, pillContentAlpha, pillHoverT);
        }

        // 6. Crossfade: Expanded Clothesline Showcase content (fades & glides in smoothly over 24% -> 92%)
        float expContentAlpha = SmoothStep(0.24f, 0.90f, expandT);
        if (expContentAlpha > 0.02f)
        {
            // Layout inside the FULL target rect so elements never squish horizontally during expansion!
            var contentRect = new RectangleF(
                MathF.Round((canvasW - expW) * 0.5f),
                panelRect.Y + (1f - expContentAlpha) * Sf(-6),
                MathF.Round(expW),
                expH);
            PaintExpandedContent(g, contentRect, accent, healthy, expContentAlpha, hoveredCardIdx, dragGlowT, expandT >= 0.65f);
        }
        else
        {
            _cardHits.Clear();
            _emptyAddRect = Rectangle.Empty;
        }

        g.Restore(shellClipState);

        // 7. Crisp luminous 1px outer glass rim (glows smoothly on hover or drag-over)
        var baseRim = Color.FromArgb((int)MathF.Round(UiMotion.Lerp(54f, 44f, expandT)), 255, 255, 255);
        var hoverRim = Color.FromArgb(170, accent);
        var dragRim = Color.FromArgb(235, healthy);
        var rimColor = dragGlowT > 0.01f
            ? UiMotion.LerpColor(baseRim, dragRim, dragGlowT)
            : UiMotion.LerpColor(baseRim, hoverRim, pillHoverT * (1f - expandT));

        using var rimPen = new Pen(rimColor, dragGlowT > 0.05f ? 1.6f : 1.05f);
        g.DrawPath(rimPen, shellPath);

        // Delicate top inner catchlight line
        if (curW > curR * 2.4f)
        {
            using var hlPen = new Pen(Color.FromArgb((int)MathF.Round(68 + 30 * pillHoverT), 255, 255, 255), 1f);
            g.DrawLine(hlPen, panelRect.X + curR, panelRect.Y + 0.8f, panelRect.Right - curR, panelRect.Y + 0.8f);
        }
    }

    private void PaintSoftShadow(Graphics g, RectangleF rect, float radius, float expandT, float dragGlowT, Color healthy)
    {
        float spreadScale = UiMotion.Lerp(0.55f, 1.0f, expandT);
        for (int layer = 3; layer >= 0; layer--)
        {
            float pad = (layer * 3.5f + 2.0f) * spreadScale * (DeviceDpi / 96f);
            float dy = (layer * 2.6f + 1.8f) * spreadScale * (DeviceDpi / 96f);
            var sr = new RectangleF(rect.X - pad, rect.Y + dy - pad * 0.25f, rect.Width + pad * 2f, rect.Height + pad * 1.6f);
            int alpha = (int)MathF.Round((layer switch { 3 => 10f, 2 => 18f, 1 => 28f, _ => 42f }) * UiMotion.Lerp(0.75f, 1f, expandT));
            using var sp = CreateRoundedPathF(sr, radius + pad * 0.65f);
            using var sb = new SolidBrush(Color.FromArgb(Math.Clamp(alpha, 0, 120), 4, 6, 14));
            g.FillPath(sb, sp);
        }

        if (dragGlowT > 0.03f)
        {
            float gp = Sf(7);
            var gr = new RectangleF(rect.X - gp, rect.Y - gp * 0.5f, rect.Width + gp * 2f, rect.Height + gp * 1.5f);
            using var gpath = CreateRoundedPathF(gr, radius + gp * 0.6f);
            using var gb = new SolidBrush(Color.FromArgb((int)MathF.Round(46 * dragGlowT), healthy));
            g.FillPath(gb, gpath);
        }
    }

    private void PaintCollapsedPillContent(Graphics g, RectangleF pill, Color accent, float alpha, float hoverT)
    {
        if (_items.Count == 0)
        {
            // Whisper-sleek minimalist glowing center handle bar
            float barW = UiMotion.Lerp(Sf(32), Sf(46), hoverT);
            float barH = Sf(3);
            var barRect = new RectangleF(pill.X + (pill.Width - barW) * 0.5f, pill.Y + (pill.Height - barH) * 0.5f, barW, barH);
            var barCol = UiMotion.LerpColor(Color.FromArgb(145, 226, 232, 240), Color.FromArgb(245, accent), hoverT);
            barCol = ScaleAlpha(barCol, alpha);
            using var bp = CreateRoundedPathF(barRect, barH * 0.5f);
            using var bb = new SolidBrush(barCol);
            g.FillPath(bb, bp);
            return;
        }

        // Dynamic Island pill with custom miniature clothesline icon + title + vibrant count badge
        float padX = Sf(11);
        float iconSz = Sf(13);
        var iconRect = new RectangleF(pill.X + padX, pill.Y + (pill.Height - iconSz) * 0.5f, iconSz, iconSz);
        PaintClotheslineEmblem(g, iconRect, ScaleAlpha(Color.FromArgb(236, 198, 134), alpha), ScaleAlpha(accent, alpha));

        string countStr = _items.Count.ToString();
        float badgeW = countStr.Length > 1 ? Sf(26) : Sf(22);
        float badgeH = Sf(18);
        var badgeRect = new RectangleF(pill.Right - padX - badgeW, pill.Y + (pill.Height - badgeH) * 0.5f, badgeW, badgeH);
        using (var bp = CreateRoundedPathF(badgeRect, badgeH * 0.5f))
        using (var bb = new SolidBrush(ScaleAlpha(accent, alpha)))
            g.FillPath(bb, bp);

        using (var cb = new SolidBrush(ScaleAlpha(Color.White, alpha)))
            g.DrawString(countStr, MicroFont(bold: true), cb, badgeRect, SfCenter);

        var textRect = new RectangleF(iconRect.Right + Sf(7), pill.Y, badgeRect.Left - iconRect.Right - Sf(10), pill.Height);
        using (var tb = new SolidBrush(ScaleAlpha(Color.FromArgb(242, 246, 255), alpha)))
            g.DrawString("晾衣架", UiPaintCache.PixelFont(12.0, true, DeviceDpi), tb, textRect, SfLeft);
    }

    private void PaintExpandedContent(
        Graphics g,
        RectangleF panel,
        Color accent,
        Color healthy,
        float alpha,
        int hoveredCardIdx,
        float dragGlowT,
        bool allowHits)
    {
        float headerH = Sf(38);
        LayoutHeaderButtons(panel, headerH);

        // Subtle translucent divider below header
        using (var divPen = new Pen(ScaleAlpha(Color.FromArgb(24, 255, 255, 255), alpha), 1f))
            g.DrawLine(divPen, panel.X + Sf(14), panel.Y + headerH, panel.Right - Sf(14), panel.Y + headerH);

        // 1. Left header: Emblem + Title + Count Pill or Toast Pill
        float emblemSz = Sf(16);
        var emblemRect = new RectangleF(panel.X + Sf(14), panel.Y + (headerH - emblemSz) * 0.5f, emblemSz, emblemSz);
        var emblemRopeCol = dragGlowT > 0.1f ? UiMotion.LerpColor(Color.FromArgb(236, 198, 134), healthy, dragGlowT) : Color.FromArgb(236, 198, 134);
        PaintClotheslineEmblem(g, emblemRect, ScaleAlpha(emblemRopeCol, alpha), ScaleAlpha(accent, alpha));

        float titleX = emblemRect.Right + Sf(8);
        float maxTitleRight = _btnPaste.Left - Sf(10);

        if (dragGlowT > 0.15f)
        {
            var dragRect = new RectangleF(titleX, panel.Y, MathF.Max(Sf(80), maxTitleRight - titleX), headerH);
            using var db = new SolidBrush(ScaleAlpha(healthy, alpha));
            g.DrawString("✦ 松手挂到晾衣架", UiPaintCache.PixelFont(12.0, true, DeviceDpi), db, dragRect, SfLeft);
        }
        else if (_toastAlphaT > 0.04f && !string.IsNullOrEmpty(_toastText))
        {
            float ta = alpha * _toastAlphaT;
            var toastFont = UiPaintCache.PixelFont(11.0, true, DeviceDpi);
            var tsz = g.MeasureString(_toastText, toastFont, (int)MathF.Max(Sf(80), maxTitleRight - titleX - Sf(18)), SfLeft);
            float pillW = MathF.Min(maxTitleRight - titleX, tsz.Width + Sf(18));
            var tRect = new RectangleF(titleX, panel.Y + (headerH - Sf(22)) * 0.5f, pillW, Sf(22));
            using (var tp = CreateRoundedPathF(tRect, Sf(11)))
            using (var tb = new SolidBrush(ScaleAlpha(Color.FromArgb(46, healthy), ta)))
            using (var tpen = new Pen(ScaleAlpha(Color.FromArgb(110, healthy), ta), 1f))
            {
                g.FillPath(tb, tp);
                g.DrawPath(tpen, tp);
            }
            using var tfb = new SolidBrush(ScaleAlpha(Color.FromArgb(220, 252, 238), ta));
            g.DrawString(_toastText, toastFont, tfb, tRect, SfCenter);
        }
        else
        {
            var titleFont = UiPaintCache.PixelFont(12.5, true, DeviceDpi);
            float labelW = Sf(44);
            var titleRect = new RectangleF(titleX, panel.Y, labelW, headerH);
            using (var tb = new SolidBrush(ScaleAlpha(Color.FromArgb(244, 247, 255), alpha)))
                g.DrawString("晾衣架", titleFont, tb, titleRect, SfLeft);

            // Subtle translucent count / hint badge right next to title
            string chipText = _items.Count > 0 ? $"{_items.Count} / {MaxPhotos}" : "随时暂存 · 拖拽分享";
            var chipFont = MicroFont(bold: _items.Count > 0);
            float chipX = titleRect.Right + Sf(6);
            float availW = maxTitleRight - chipX;
            if (availW > Sf(40))
            {
                if (_items.Count > 0)
                {
                    float cw = MathF.Min(availW, Sf(48));
                    var cRect = new RectangleF(chipX, panel.Y + (headerH - Sf(19)) * 0.5f, cw, Sf(19));
                    using (var cp = CreateRoundedPathF(cRect, Sf(9.5)))
                    using (var cb = new SolidBrush(ScaleAlpha(Color.FromArgb(42, accent), alpha)))
                        g.FillPath(cb, cp);
                    using var ctb = new SolidBrush(ScaleAlpha(SwitcherPalette.BlendColor(accent, Color.White, 0.55), alpha));
                    g.DrawString(chipText, chipFont, ctb, cRect, SfCenter);
                }
                else
                {
                    var hintRect = new RectangleF(chipX, panel.Y + Sf(0.5), availW, headerH);
                    using var hb = new SolidBrush(ScaleAlpha(Color.FromArgb(148, 163, 184), alpha));
                    g.DrawString(chipText, chipFont, hb, hintRect, SfLeft);
                }
            }
        }

        // 2. Right header: Sleek minimal glass capsule buttons
        PaintHeaderGlassPill(g, _btnPaste, HeaderBtnKind.Paste, "粘贴", active: false, _headerHoverT[0], accent, alpha);
        PaintHeaderGlassPill(g, _btnPickFile, HeaderBtnKind.Add, "添加", active: false, _headerHoverT[1], accent, alpha);
        PaintHeaderGlassPill(g, _btnAutoCatch, HeaderBtnKind.Auto, "自动", active: _autoCatchClipboard, _headerHoverT[2], healthy, alpha);
        PaintHeaderGlassPill(g, _btnPinOpen, HeaderBtnKind.Pin, _pinnedOpen ? "已钉" : "钉住", active: _pinnedOpen, _headerHoverT[3], accent, alpha);
        if (!_btnClear.IsEmpty)
            PaintHeaderGlassPill(g, _btnClear, HeaderBtnKind.Clear, "清空", active: false, _headerHoverT[4], Color.FromArgb(244, 63, 94), alpha, isDanger: true);
        PaintCollapseCircleBtn(g, _btnCollapse, _headerHoverT[5], accent, alpha);

        // 3. Artisanal double-strand braided hemp clothesline rope & brushed-brass anchor rings
        float ropeStartX = panel.X + Sf(20);
        float ropeEndX = panel.Right - Sf(20);
        float ropeTopY = panel.Y + headerH + Sf(13);
        float ropeSag = Sf(8);
        float ropeCtrlX = (ropeStartX + ropeEndX) * 0.5f;
        float ropeCtrlY = ropeTopY + ropeSag * 2f;

        PaintBraidedRope(g, ropeStartX, ropeEndX, ropeTopY, ropeCtrlX, ropeCtrlY, alpha);

        // 4. Empty Ghost Polaroid Invitation OR Hanging Polaroid Cards
        _cardHits.Clear();
        if (_items.Count == 0)
        {
            PaintEmptyClotheslineScene(g, panel, headerH, ropeStartX, ropeEndX, ropeTopY, ropeCtrlX, ropeCtrlY, accent, healthy, dragGlowT, alpha, allowHits);
            return;
        }

        _emptyAddRect = Rectangle.Empty;

        int cardW = S(136), cardH = S(114), stepX = S(158);
        float totalStripW = (_items.Count - 1) * stepX + cardW;
        float centeredMargin = MathF.Max(Sf(26), (panel.Width - totalStripW) * 0.5f);
        float startX = panel.X + centeredMargin - _scrollOffsetPx;
        var clipArea = new RectangleF(panel.X + Sf(10), panel.Y + headerH + 1f, panel.Width - Sf(20), panel.Height - headerH - Sf(8));
        var cardClipState = g.Save();
        g.SetClip(clipArea, CombineMode.Intersect);

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            float cx = startX + i * stepX + cardW * 0.5f;
            if (cx + cardW < panel.X || cx - cardW > panel.Right) continue;

            float t = Math.Clamp((cx - ropeStartX) / MathF.Max(1f, ropeEndX - ropeStartX), 0f, 1f);
            float ropeY = (1f - t) * (1f - t) * ropeTopY + 2f * (1f - t) * t * ropeCtrlY + t * t * ropeTopY;

            float hoverT = i == hoveredCardIdx ? MathF.Max(item.HoverT, 0.01f) : item.HoverT;
            float liftY = -Sf(3.8) * hoverT;
            float cardTop = ropeY + Sf(8) + liftY;
            var cardRectF = new RectangleF(cx - cardW * 0.5f, cardTop, cardW, cardH);
            var cardRect = Rectangle.Round(cardRectF);

            // Pivoting Polaroid frame around clothespin clip point
            float totalAngle = item.BaseTiltDeg + item.SwingAngleDeg;
            float scale = 1f + 0.038f * hoverT;
            var pivotState = g.Save();
            g.TranslateTransform(cx, ropeY + Sf(6));
            g.RotateTransform(totalAngle);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-cx, -(ropeY + Sf(6)));

            // Realistic ambient Polaroid drop shadow
            var shRect = new RectangleF(cardRectF.X + Sf(1.5), cardRectF.Y + Sf(4.5 + 3.0 * hoverT), cardRectF.Width, cardRectF.Height);
            using (var shPath = CreateRoundedPathF(shRect, Sf(9)))
            using (var shBrush = new SolidBrush(ScaleAlpha(Color.FromArgb((int)MathF.Round(78 + 42 * hoverT), 2, 4, 12), alpha)))
                g.FillPath(shBrush, shPath);

            // Warm ivory matte Polaroid paper card
            using (var cardPath = CreateRoundedPathF(cardRectF, Sf(9)))
            {
                using (var paperGrad = new LinearGradientBrush(
                    new PointF(cardRectF.X, cardRectF.Y),
                    new PointF(cardRectF.X, cardRectF.Bottom + 1f),
                    ScaleAlpha(Color.FromArgb(250, 251, 253), alpha),
                    ScaleAlpha(Color.FromArgb(236, 240, 247), alpha)))
                {
                    g.FillPath(paperGrad, cardPath);
                }

                // Subtle rim -> glowing accent rim on hover
                var rimC = UiMotion.LerpColor(Color.FromArgb(120, 255, 255, 255), accent, hoverT);
                using var cPen = new Pen(ScaleAlpha(rimC, alpha), hoverT > 0.1f ? 1.8f : 1.0f);
                g.DrawPath(cPen, cardPath);
            }

            // Rounded photo well inside Polaroid
            var thumbBox = new RectangleF(cardRectF.X + Sf(6), cardRectF.Y + Sf(7), cardRectF.Width - Sf(12), Sf(81));
            using (var wellPath = CreateRoundedPathF(thumbBox, Sf(5)))
            {
                using (var wb = new SolidBrush(ScaleAlpha(Color.FromArgb(15, 20, 32), alpha)))
                    g.FillPath(wb, wellPath);

                if (item.Thumbnail is not null)
                {
                    var imgClip = g.Save();
                    g.SetClip(wellPath, CombineMode.Intersect);
                    float fit = MathF.Min(thumbBox.Width / item.Thumbnail.Width, thumbBox.Height / item.Thumbnail.Height);
                    float dw = MathF.Max(8f, item.Thumbnail.Width * fit);
                    float dh = MathF.Max(8f, item.Thumbnail.Height * fit);
                    var drawR = new RectangleF(thumbBox.X + (thumbBox.Width - dw) * 0.5f, thumbBox.Y + (thumbBox.Height - dh) * 0.5f, dw, dh);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    if (alpha < 0.99f)
                    {
                        using var ia = new ImageAttributes();
                        var cm = new ColorMatrix { Matrix33 = alpha };
                        ia.SetColorMatrix(cm);
                        g.DrawImage(item.Thumbnail, Rectangle.Round(drawR), 0, 0, item.Thumbnail.Width, item.Thumbnail.Height, GraphicsUnit.Pixel, ia);
                    }
                    else
                    {
                        g.DrawImage(item.Thumbnail, drawR, new RectangleF(0, 0, item.Thumbnail.Width, item.Thumbnail.Height), GraphicsUnit.Pixel);
                    }
                    g.Restore(imgClip);
                }

                using var wellPen = new Pen(ScaleAlpha(Color.FromArgb(30, 15, 23, 42), alpha), 0.9f);
                g.DrawPath(wellPen, wellPath);
            }

            // Translated '译' badge if carrying cached OCR translation
            if (item.CachedTranslation is { Success: true })
            {
                var badgeR = new RectangleF(thumbBox.Right - Sf(21), thumbBox.Top + Sf(4), Sf(18), Sf(17));
                using (var bp = CreateRoundedPathF(badgeR, Sf(5)))
                using (var bb = new SolidBrush(ScaleAlpha(Color.FromArgb(236, accent), alpha)))
                    g.FillPath(bb, bp);
                using var bt = new SolidBrush(ScaleAlpha(Color.White, alpha));
                g.DrawString("译", MicroFont(bold: true), bt, badgeR, SfCenter);
            }

            // Bottom Polaroid metadata caption (fades smoothly out as hover chips appear)
            float capAlpha = alpha * UiMotion.Clamp01(1f - hoverT * 1.6f);
            if (capAlpha > 0.03f)
            {
                var capRect = new RectangleF(cardRectF.X + Sf(6), thumbBox.Bottom + Sf(2), cardRectF.Width - Sf(12), cardRectF.Bottom - thumbBox.Bottom - Sf(4));
                using var cb = new SolidBrush(ScaleAlpha(Color.FromArgb(92, 104, 126), capAlpha));
                g.DrawString($"{item.OrigWidth}×{item.OrigHeight} · {item.AddedAtLocal:HH:mm}",
                    MicroFont(bold: false), cb, capRect, SfCenter);
            }

            g.Restore(pivotState);

            // 3D-shaded wooden clothespin clipped over the rope & card top
            PaintWoodenClothespin(g, cx, ropeY, alpha);

            // Crisp non-rotated hover action chips smoothly fading in along the Polaroid footer
            Rectangle viewBtn = Rectangle.Empty, copyBtn = Rectangle.Empty, delBtn = Rectangle.Empty;
            if (hoverT > 0.04f)
            {
                int bh = S(20);
                int by = (int)MathF.Round(cardRectF.Bottom - bh - Sf(5) + (1f - hoverT) * Sf(3));
                int delW = S(21), copyW = S(40), viewW = cardW - S(12) - delW - copyW - S(6);
                viewBtn = new Rectangle(cardRect.X + S(6), by, Math.Max(S(38), viewW), bh);
                copyBtn = new Rectangle(viewBtn.Right + S(3), by, copyW, bh);
                delBtn = new Rectangle(copyBtn.Right + S(3), by, delW, bh);

                float ca = alpha * hoverT;
                bool isThisHover = i == hoveredCardIdx;
                PaintMiniCardChip(g, viewBtn, "贴图", primary: true, hovered: isThisHover && _hoveredCardBtn == 0, accent, ca);
                PaintMiniCardChip(g, copyBtn, "复制", primary: false, hovered: isThisHover && _hoveredCardBtn == 1, accent, ca);
                PaintMiniCardChip(g, delBtn, "×", primary: false, hovered: isThisHover && _hoveredCardBtn == 2, Color.FromArgb(239, 68, 68), ca, isDanger: true);
            }

            if (allowHits)
                _cardHits.Add((cardRect, viewBtn, copyBtn, delBtn, item));
        }

        g.Restore(cardClipState);

        // 5. Whisper-thin bottom scroll pill indicator when more cards extend off-screen
        float maxScroll = MaxScrollPx;
        if (maxScroll > 1f)
        {
            float trackW = panel.Width - Sf(76);
            float trackX = panel.X + Sf(38);
            float trackY = panel.Bottom - Sf(7);
            float frac = Math.Clamp(panel.Width / (panel.Width + maxScroll), 0.14f, 1f);
            float thumbW = MathF.Max(Sf(36), trackW * frac);
            float thumbX = trackX + (trackW - thumbW) * (_scrollOffsetPx / maxScroll);

            using (var tp = CreateRoundedPathF(new RectangleF(trackX, trackY, trackW, Sf(3)), Sf(1.5)))
            using (var tb = new SolidBrush(ScaleAlpha(Color.FromArgb(30, 255, 255, 255), alpha)))
                g.FillPath(tb, tp);
            using (var thp = CreateRoundedPathF(new RectangleF(thumbX, trackY, thumbW, Sf(3)), Sf(1.5)))
            using (var thb = new SolidBrush(ScaleAlpha(Color.FromArgb(215, accent), alpha)))
                g.FillPath(thb, thp);
        }
    }

    private void PaintBraidedRope(Graphics g, float x1, float x2, float topY, float ctrlX, float ctrlY, float alpha)
    {
        // Soft drop shadow beneath rope
        using (var shPen = new Pen(ScaleAlpha(Color.FromArgb(85, 0, 0, 0), alpha), Sf(3.4)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawBezier(shPen, x1, topY + Sf(2.5), ctrlX, ctrlY + Sf(2.5), ctrlX, ctrlY + Sf(2.5), x2, topY + Sf(2.5));

        // Base warm linen cord
        using (var ropePen = new Pen(ScaleAlpha(Color.FromArgb(196, 152, 98), alpha), Sf(2.4)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawBezier(ropePen, x1, topY, ctrlX, ctrlY, ctrlX, ctrlY, x2, topY);

        // Fine braided highlight strand
        using (var weavePen = new Pen(ScaleAlpha(Color.FromArgb(238, 206, 154), alpha), Sf(1.0)) { DashStyle = DashStyle.Dash, DashPattern = [2.4f, 2.2f] })
            g.DrawBezier(weavePen, x1, topY - Sf(0.4), ctrlX, ctrlY - Sf(0.4), ctrlX, ctrlY - Sf(0.4), x2, topY - Sf(0.4));

        // Brushed-brass mounting rings at both anchors
        foreach (var hx in new[] { x1, x2 })
        {
            var outer = new RectangleF(hx - Sf(4.5), topY - Sf(4.5), Sf(9), Sf(9));
            var inner = new RectangleF(hx - Sf(2.0), topY - Sf(2.0), Sf(4), Sf(4));
            using var ringGrad = new LinearGradientBrush(outer, ScaleAlpha(Color.FromArgb(245, 214, 146), alpha), ScaleAlpha(Color.FromArgb(158, 118, 62), alpha), 45f);
            g.FillEllipse(ringGrad, outer);
            using var holeB = new SolidBrush(ScaleAlpha(Color.FromArgb(22, 26, 40), alpha));
            g.FillEllipse(holeB, inner);
        }
    }

    private void PaintEmptyClotheslineScene(
        Graphics g,
        RectangleF panel,
        float headerH,
        float ropeStartX,
        float ropeEndX,
        float ropeTopY,
        float ropeCtrlX,
        float ropeCtrlY,
        Color accent,
        Color healthy,
        float dragGlowT,
        float alpha,
        bool allowHits)
    {
        float midX = panel.X + panel.Width * 0.5f;

        // Hang two delicate translucent ghost Polaroids symmetrically apart so caption below has airy space
        PaintGhostPolaroid(g, midX - Sf(172), -3.8f, ropeStartX, ropeEndX, ropeTopY, ropeCtrlX, ropeCtrlY, alpha * 0.72f);
        PaintGhostPolaroid(g, midX + Sf(172), 3.4f, ropeStartX, ropeEndX, ropeTopY, ropeCtrlX, ropeCtrlY, alpha * 0.72f);

        // Center clickable glowing '+' quick-add orb right below the midpoint of the rope
        float midT = 0.5f;
        float midRopeY = (1f - midT) * (1f - midT) * ropeTopY + 2f * (1f - midT) * midT * ropeCtrlY + midT * midT * ropeTopY;
        float orbSz = Sf(44) + Sf(3) * MathF.Max(_emptyAddHoverT, dragGlowT);
        var orbRectF = new RectangleF(midX - orbSz * 0.5f, midRopeY + Sf(18) - (orbSz - Sf(44)) * 0.5f, orbSz, orbSz);
        _emptyAddRect = allowHits ? Rectangle.Round(RectangleF.Inflate(orbRectF, Sf(8), Sf(8))) : Rectangle.Empty;

        var orbTone = dragGlowT > 0.05f ? UiMotion.LerpColor(accent, healthy, dragGlowT) : accent;
        float glowBoost = MathF.Max(_emptyAddHoverT, dragGlowT);

        // Soft luminous halo behind '+' orb
        var haloR = RectangleF.Inflate(orbRectF, Sf(9), Sf(9));
        using (var hp = new GraphicsPath())
        {
            hp.AddEllipse(haloR);
            using var hgb = new PathGradientBrush(hp)
            {
                CenterColor = ScaleAlpha(Color.FromArgb((int)MathF.Round(44 + 58 * glowBoost), orbTone), alpha),
                SurroundColors = [Color.FromArgb(0, orbTone)]
            };
            g.FillPath(hgb, hp);
        }

        using (var ob = new SolidBrush(ScaleAlpha(UiMotion.LerpColor(Color.FromArgb(30, 255, 255, 255), Color.FromArgb(224, orbTone), glowBoost), alpha)))
            g.FillEllipse(ob, orbRectF);
        using (var op = new Pen(ScaleAlpha(UiMotion.LerpColor(Color.FromArgb(68, 255, 255, 255), Color.FromArgb(255, 255, 255, 255), glowBoost * 0.6f), alpha), 1.2f))
            g.DrawEllipse(op, orbRectF);

        // Crisp '+' vector glyph inside orb
        float pcx = orbRectF.X + orbRectF.Width * 0.5f;
        float pcy = orbRectF.Y + orbRectF.Height * 0.5f;
        float arm = Sf(6.8);
        using (var plusPen = new Pen(ScaleAlpha(Color.White, alpha), Sf(2.0)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(plusPen, pcx - arm, pcy, pcx + arm, pcy);
            g.DrawLine(plusPen, pcx, pcy - arm, pcx, pcy + arm);
        }

        // Clean single-line whisper caption cleanly positioned below orb & ghost cards (zero overlap!)
        var capRect = new RectangleF(panel.X + Sf(24), panel.Bottom - Sf(32), panel.Width - Sf(48), Sf(22));
        string hint = dragGlowT > 0.15f
            ? "松手即可把照片挂到晾衣绳上"
            : "拖入图片 · Ctrl+V 粘贴 · 或把贴图拖到屏幕顶部挂起";
        using var capB = new SolidBrush(ScaleAlpha(dragGlowT > 0.15f ? healthy : Color.FromArgb(162, 176, 202), alpha));
        g.DrawString(hint, UiPaintCache.PixelFont(11.0, dragGlowT > 0.15f, DeviceDpi), capB, capRect, SfCenter);
    }

    private void PaintGhostPolaroid(Graphics g, float cx, float tiltDeg, float ropeStartX, float ropeEndX, float ropeTopY, float ropeCtrlX, float ropeCtrlY, float alpha)
    {
        float t = Math.Clamp((cx - ropeStartX) / MathF.Max(1f, ropeEndX - ropeStartX), 0f, 1f);
        float ropeY = (1f - t) * (1f - t) * ropeTopY + 2f * (1f - t) * t * ropeCtrlY + t * t * ropeTopY;
        float gw = Sf(88), gh = Sf(74);
        var card = new RectangleF(cx - gw * 0.5f, ropeY + Sf(8), gw, gh);

        var st = g.Save();
        g.TranslateTransform(cx, ropeY + Sf(6));
        g.RotateTransform(tiltDeg);
        g.TranslateTransform(-cx, -(ropeY + Sf(6)));

        using (var path = CreateRoundedPathF(card, Sf(8)))
        using (var fill = new SolidBrush(ScaleAlpha(Color.FromArgb(16, 255, 255, 255), alpha)))
        using (var pen = new Pen(ScaleAlpha(Color.FromArgb(48, 255, 255, 255), alpha), 1.1f) { DashStyle = DashStyle.Dash, DashPattern = [4f, 3f] })
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        // Minimalist mountain/sun photo icon inside ghost Polaroid
        var well = new RectangleF(card.X + Sf(6), card.Y + Sf(7), card.Width - Sf(12), Sf(46));
        using (var wp = CreateRoundedPathF(well, Sf(4)))
        using (var wb = new SolidBrush(ScaleAlpha(Color.FromArgb(14, 255, 255, 255), alpha)))
            g.FillPath(wb, wp);

        using (var ip = new Pen(ScaleAlpha(Color.FromArgb(58, 255, 255, 255), alpha), 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            g.DrawEllipse(ip, well.X + Sf(9), well.Y + Sf(8), Sf(6.5), Sf(6.5));
            g.DrawLines(ip, [
                new PointF(well.X + Sf(7), well.Bottom - Sf(7)),
                new PointF(well.X + Sf(22), well.Bottom - Sf(20)),
                new PointF(well.X + Sf(35), well.Bottom - Sf(12)),
                new PointF(well.X + Sf(48), well.Bottom - Sf(23)),
                new PointF(well.Right - Sf(7), well.Bottom - Sf(7))
            ]);
        }

        g.Restore(st);
        PaintWoodenClothespin(g, cx, ropeY, alpha * 0.72f);
    }

    private void PaintWoodenClothespin(Graphics g, float cx, float ropeY, float alpha)
    {
        float pinW = Sf(8.5), pinH = Sf(19);
        var pinRect = new RectangleF(cx - pinW * 0.5f, ropeY - Sf(6.5), pinW, pinH);

        // Soft cast shadow on top of card
        var shRect = new RectangleF(pinRect.X + Sf(1.4), pinRect.Y + Sf(2.2), pinRect.Width, pinRect.Height);
        using (var sp = CreateRoundedPathF(shRect, Sf(2.5)))
        using (var sb = new SolidBrush(ScaleAlpha(Color.FromArgb(72, 0, 0, 0), alpha)))
            g.FillPath(sb, sp);

        // Warm beechwood pin body gradient
        using (var pp = CreateRoundedPathF(pinRect, Sf(2.4)))
        using (var woodGrad = new LinearGradientBrush(
            new PointF(pinRect.X, pinRect.Y),
            new PointF(pinRect.Right, pinRect.Y),
            ScaleAlpha(Color.FromArgb(242, 206, 150), alpha),
            ScaleAlpha(Color.FromArgb(186, 138, 80), alpha)))
        using (var edgePen = new Pen(ScaleAlpha(Color.FromArgb(132, 92, 48), alpha), 0.85f))
        {
            g.FillPath(woodGrad, pp);
            g.DrawPath(edgePen, pp);
        }

        // Subtle center split notch near bottom of pin
        using (var splitPen = new Pen(ScaleAlpha(Color.FromArgb(95, 110, 72, 34), alpha), 0.9f))
            g.DrawLine(splitPen, cx, ropeY + Sf(4), cx, pinRect.Bottom - Sf(1.5));

        // Metallic coil spring wire across rope height
        using (var wirePen = new Pen(ScaleAlpha(Color.FromArgb(215, 224, 236), alpha), Sf(1.5)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(wirePen, pinRect.X - Sf(0.5), ropeY + Sf(0.5), pinRect.Right + Sf(0.5), ropeY + Sf(0.5));
    }

    private enum HeaderBtnKind { Paste, Add, Auto, Pin, Clear }

    private void LayoutHeaderButtons(RectangleF panel, float headerH)
    {
        int pad = S(12), bh = S(24), gap = S(6);
        int y = (int)MathF.Round(panel.Y + (headerH - bh) * 0.5f);
        int rx = (int)MathF.Round(panel.Right) - pad;

        int colW = bh; // sleek circular chevron-up button
        _btnCollapse = new Rectangle(rx - colW, y, colW, bh); rx = _btnCollapse.Left - gap;

        int clrW = _items.Count > 0 ? S(44) : 0;
        _btnClear = clrW > 0 ? new Rectangle(rx - clrW, y, clrW, bh) : Rectangle.Empty;
        if (clrW > 0) rx = _btnClear.Left - gap;

        int pinW = S(58);
        _btnPinOpen = new Rectangle(rx - pinW, y, pinW, bh); rx = _btnPinOpen.Left - gap;

        int autoW = S(58);
        _btnAutoCatch = new Rectangle(rx - autoW, y, autoW, bh); rx = _btnAutoCatch.Left - gap;

        int pickW = S(58);
        _btnPickFile = new Rectangle(rx - pickW, y, pickW, bh); rx = _btnPickFile.Left - gap;

        int pasteW = S(58);
        _btnPaste = new Rectangle(rx - pasteW, y, pasteW, bh);
    }

    private void PaintHeaderGlassPill(
        Graphics g,
        Rectangle r,
        HeaderBtnKind kind,
        string text,
        bool active,
        float hoverT,
        Color accent,
        float alpha,
        bool isDanger = false)
    {
        var rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
        float radius = rf.Height * 0.5f;

        Color bg = active
            ? UiMotion.LerpColor(Color.FromArgb(208, accent), Color.FromArgb(238, accent), hoverT)
            : (isDanger
                ? UiMotion.LerpColor(Color.FromArgb(22, 255, 255, 255), Color.FromArgb(215, 239, 68, 68), hoverT)
                : UiMotion.LerpColor(Color.FromArgb(22, 255, 255, 255), Color.FromArgb(52, 255, 255, 255), hoverT));

        Color border = active
            ? Color.FromArgb(90, 255, 255, 255)
            : (isDanger && hoverT > 0.05f
                ? Color.FromArgb((int)MathF.Round(160 * hoverT), 248, 113, 113)
                : Color.FromArgb((int)MathF.Round(30 + 36 * hoverT), 255, 255, 255));

        Color fg = active || (isDanger && hoverT > 0.35f)
            ? Color.White
            : UiMotion.LerpColor(Color.FromArgb(214, 224, 240), Color.White, hoverT);

        using (var p = CreateRoundedPathF(rf, radius))
        using (var b = new SolidBrush(ScaleAlpha(bg, alpha)))
        using (var pen = new Pen(ScaleAlpha(border, alpha), 0.9f))
        {
            g.FillPath(b, p);
            g.DrawPath(pen, p);
        }

        // Draw crisp tiny vector icon on left + label (except Clear which is compact text)
        var fgA = ScaleAlpha(fg, alpha);
        if (kind == HeaderBtnKind.Clear)
        {
            using var tb = new SolidBrush(fgA);
            g.DrawString(text, MicroFont(bold: hoverT > 0.2f), tb, rf, SfCenter);
            return;
        }

        float ix = rf.X + Sf(11.5);
        float iy = rf.Y + rf.Height * 0.5f;
        using (var ip = new Pen(fgA, Sf(1.25)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            switch (kind)
            {
                case HeaderBtnKind.Paste:
                    // Tiny clipboard icon
                    g.DrawRectangle(ip, ix - Sf(3.2), iy - Sf(3.2), Sf(6.4), Sf(7.2));
                    g.DrawLine(ip, ix - Sf(1.5), iy - Sf(4.1), ix + Sf(1.5), iy - Sf(4.1));
                    break;
                case HeaderBtnKind.Add:
                    // Crisp plus icon
                    g.DrawLine(ip, ix - Sf(3.2), iy, ix + Sf(3.2), iy);
                    g.DrawLine(ip, ix, iy - Sf(3.2), ix, iy + Sf(3.2));
                    break;
                case HeaderBtnKind.Auto:
                    // Live status dot (glowing emerald when ON, hollow ring when OFF)
                    if (active)
                    {
                        using var db = new SolidBrush(ScaleAlpha(Color.White, alpha));
                        g.FillEllipse(db, ix - Sf(2.8), iy - Sf(2.8), Sf(5.6), Sf(5.6));
                    }
                    else
                    {
                        g.DrawEllipse(ip, ix - Sf(2.8), iy - Sf(2.8), Sf(5.6), Sf(5.6));
                    }
                    break;
                case HeaderBtnKind.Pin:
                    // Minimal pushpin icon
                    g.DrawEllipse(ip, ix - Sf(2.5), iy - Sf(4.0), Sf(5.0), Sf(4.4));
                    g.DrawLine(ip, ix, iy + Sf(0.6), ix, iy + Sf(4.2));
                    break;
            }
        }

        var txtRect = new RectangleF(rf.X + Sf(18.0), rf.Y, rf.Width - Sf(23.0), rf.Height);
        using (var tb = new SolidBrush(fgA))
            g.DrawString(text, MicroFont(bold: active || hoverT > 0.25f), tb, txtRect, SfCenter);
    }

    private void PaintCollapseCircleBtn(Graphics g, Rectangle r, float hoverT, Color accent, float alpha)
    {
        var rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
        var bg = UiMotion.LerpColor(Color.FromArgb(24, 255, 255, 255), Color.FromArgb(62, 255, 255, 255), hoverT);
        var border = Color.FromArgb((int)MathF.Round(30 + 44 * hoverT), 255, 255, 255);
        using (var b = new SolidBrush(ScaleAlpha(bg, alpha)))
            g.FillEllipse(b, rf);
        using (var pen = new Pen(ScaleAlpha(border, alpha), 0.9f))
            g.DrawEllipse(pen, rf);

        // Crisp chevron-up icon (⌃)
        float cx = rf.X + rf.Width * 0.5f;
        float cy = rf.Y + rf.Height * 0.5f;
        float sz = Sf(3.6);
        var fg = ScaleAlpha(UiMotion.LerpColor(Color.FromArgb(200, 212, 232), Color.White, hoverT), alpha);
        using var cp = new Pen(fg, Sf(1.55)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(cp, [
            new PointF(cx - sz, cy + sz * 0.42f),
            new PointF(cx, cy - sz * 0.48f),
            new PointF(cx + sz, cy + sz * 0.42f)
        ]);
    }

    private void PaintClotheslineEmblem(Graphics g, RectangleF r, Color ropeColor, Color accent)
    {
        // Crisp minimalist clothesline curve + tiny Polaroid photo + wooden pin
        float yTop = r.Y + r.Height * 0.28f;
        using var rp = new Pen(ropeColor, Sf(1.5)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawBezier(rp,
            r.X + Sf(0.5), yTop,
            r.X + r.Width * 0.35f, yTop + r.Height * 0.18f,
            r.X + r.Width * 0.65f, yTop + r.Height * 0.18f,
            r.Right - Sf(0.5), yTop);

        float cx = r.X + r.Width * 0.5f;
        var card = new RectangleF(cx - Sf(4.2), yTop + Sf(2.2), Sf(8.4), Sf(7.6));
        using (var cp = CreateRoundedPathF(card, Sf(1.8)))
        using (var cb = new SolidBrush(Color.FromArgb(ropeColor.A, 244, 247, 255)))
            g.FillPath(cb, cp);

        var inner = new RectangleF(card.X + Sf(1.3), card.Y + Sf(1.3), card.Width - Sf(2.6), card.Height - Sf(3.4));
        using (var ib = new SolidBrush(accent))
            g.FillRectangle(ib, inner);

        using var pinPen = new Pen(ropeColor, Sf(1.8)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pinPen, cx, r.Y + Sf(1.2), cx, yTop + Sf(3.6));
    }

    private void PaintMiniCardChip(Graphics g, Rectangle r, string text, bool primary, bool hovered, Color accent, float alpha, bool isDanger = false)
    {
        var rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
        Color bg = primary
            ? (hovered ? SwitcherPalette.BlendColor(accent, Color.White, 0.14) : accent)
            : (isDanger && hovered
                ? Color.FromArgb(239, 68, 68)
                : (hovered ? Color.FromArgb(46, 56, 78) : Color.FromArgb(28, 34, 48)));
        Color fg = Color.White;

        using (var p = CreateRoundedPathF(rf, Sf(6)))
        using (var b = new SolidBrush(ScaleAlpha(bg, alpha)))
            g.FillPath(b, p);
        using var tb = new SolidBrush(ScaleAlpha(fg, alpha));
        g.DrawString(text, MicroFont(bold: primary || hovered), tb, rf, SfCenter);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(0.0001f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static Color ScaleAlpha(Color c, float factor) =>
        Color.FromArgb(Math.Clamp((int)MathF.Round(c.A * factor), 0, 255), c.R, c.G, c.B);

    private static GraphicsPath CreateRoundedPathF(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = MathF.Min(radius * 2f, MathF.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180f, 90f);
        path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
        path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UiMotionClock.Cancel(_animKey);
            _hoverWatchTimer.Stop();
            _hoverWatchTimer.Dispose();
            if (_clipboardListenerActive && IsHandleCreated && Handle != IntPtr.Zero)
                try { RemoveClipboardFormatListener(Handle); } catch { }
            _clipboardListenerActive = false;
            _cardMenu?.Dispose();
            _cardMenu = null;
            _microFontRegular?.Dispose();
            _microFontBold?.Dispose();
            _microFontRegular = null;
            _microFontBold = null;
            ReleaseDibSurface();
            foreach (var it in _items) it.Dispose();
            _items.Clear();
        }
        base.Dispose(disposing);
    }
}
