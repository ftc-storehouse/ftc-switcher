using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

/// <summary>
/// Headless global hotkey manager &amp; desktop pin coordinator for Screenshot Translate + Pin.
/// Enabled by default with zero added UI buttons or settings:
/// - Shift + Win + X : Freeze virtual desktop, snip region, translate in-place and/or pin freely on desktop
/// - · (` / VK_OEM_3): Toggle screenshot translate &amp; pin feature ON / OFF globally
/// </summary>
internal sealed class ScreenshotPinManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkX = 0x58;
    private const uint VkOem3 = 0xC0; // ` / ~ / · key (left of 1, above Tab)

    private const int HotkeyToggleId = 0x4654;
    private const int HotkeySnipId = 0x4655;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Func<SwitcherPalette> _paletteProvider;
    private readonly Func<UiCornerStyle> _cornerProvider;
    private readonly Action _onMemoryCleanupNeeded;
    private readonly string? _appDataOverride;
    private readonly HotkeyMessageWindow _hotkeyWindow;
    private readonly List<PinnedScreenshotForm> _pins = [];

    private ClotheslineForm? _clothesline;
    private SnipOverlayForm? _activeOverlay;
    private StatusToastForm? _activeToast;
    private bool _enabled = true;
    private bool _toggleHotkeyRegistered;
    private bool _snipHotkeyRegistered;
    private bool _disposed;

    public ScreenshotPinManager(
        Func<SwitcherPalette> paletteProvider,
        Func<UiCornerStyle> cornerProvider,
        Action onMemoryCleanupNeeded,
        bool registerSystemHotkeys = true,
        string? appDataOverride = null,
        bool showClotheslineHandleOnStart = false)
    {
        _paletteProvider = paletteProvider;
        _cornerProvider = cornerProvider;
        _onMemoryCleanupNeeded = onMemoryCleanupNeeded;
        _appDataOverride = appDataOverride;
        _hotkeyWindow = new HotkeyMessageWindow(OnHotkeyPressed);

        if (registerSystemHotkeys)
        {
            _toggleHotkeyRegistered = RegisterHotKey(_hotkeyWindow.Handle, HotkeyToggleId, ModNoRepeat, VkOem3);
            SyncSnipHotkeyRegistration();
        }

        if (showClotheslineHandleOnStart)
        {
            var rack = EnsureClothesline(enableEdgeTimer: true);
            rack.Show();
        }
    }

    public bool IsEnabled => _enabled;
    public bool IsSnipOverlayActive => _activeOverlay is { IsDisposed: false };
    public int ActivePinCount => _pins.Count;
    public int ClotheslineItemCount => _clothesline is { IsDisposed: false } ? _clothesline.ItemCount : 0;
    internal bool IsToggleHotkeyRegistered => _toggleHotkeyRegistered;
    internal bool IsSnipHotkeyRegistered => _snipHotkeyRegistered;

    internal ClotheslineForm EnsureClothesline(bool enableEdgeTimer = true)
    {
        if (_clothesline is { IsDisposed: false }) return _clothesline;
        _clothesline = new ClotheslineForm(
            _paletteProvider,
            _cornerProvider,
            onPopOutPin: (bmp, pt, autoTr, cachedTr) => PinBitmap(bmp, pt, autoTr, cachedTr),
            onMemoryCleanup: _onMemoryCleanupNeeded,
            appDataOverride: _appDataOverride,
            enableEdgeTimer: enableEdgeTimer);
        return _clothesline;
    }

    public void ToggleClothesline()
    {
        if (_disposed) return;
        var rack = EnsureClothesline(enableEdgeTimer: true);
        rack.ToggleExpandedManual();
    }

    public ClotheslinePhotoItem? HangBitmap(Bitmap bmp, ScreenshotTranslationResult? translation = null)
    {
        if (_disposed || bmp is null) return null;
        try
        {
            var rack = EnsureClothesline(enableEdgeTimer: string.IsNullOrWhiteSpace(_appDataOverride));
            var item = rack.HangBitmap(bmp, translation, revealBriefly: true);
            return item;
        }
        finally
        {
            bmp.Dispose();
            _onMemoryCleanupNeeded();
        }
    }

    private void SyncSnipHotkeyRegistration()
    {
        if (_disposed || _hotkeyWindow.Handle == IntPtr.Zero) return;
        if (_enabled)
        {
            if (!_snipHotkeyRegistered)
                _snipHotkeyRegistered = RegisterHotKey(_hotkeyWindow.Handle, HotkeySnipId, ModShift | ModWin | ModNoRepeat, VkX);
        }
        else
        {
            if (_snipHotkeyRegistered)
            {
                UnregisterHotKey(_hotkeyWindow.Handle, HotkeySnipId);
                _snipHotkeyRegistered = false;
            }
        }
    }

    private void OnHotkeyPressed(int id)
    {
        if (_disposed) return;
        if (id == HotkeyToggleId) ToggleFeature();
        else if (id == HotkeySnipId && _enabled) StartSnip();
    }

    public void ToggleFeature()
    {
        if (_disposed) return;
        _enabled = !_enabled;
        SyncSnipHotkeyRegistration();

        if (!_enabled)
        {
            if (_activeOverlay is { IsDisposed: false })
                try { _activeOverlay.Close(); } catch { }
            foreach (var pin in _pins.ToArray())
                if (!pin.IsDisposed && pin.Visible) pin.Hide();
            if (_clothesline is { IsDisposed: false, Visible: true })
                _clothesline.Hide();
            ShowToast("○ 截图翻译与晾衣架已关闭（按 · 键重新开启）", isActive: false);
            _onMemoryCleanupNeeded();
        }
        else
        {
            foreach (var pin in _pins.ToArray())
                if (!pin.IsDisposed && !pin.Visible) pin.Show();
            if (_clothesline is { IsDisposed: false, Visible: false })
                _clothesline.Show();
            ShowToast("✦ 截图翻译与晾衣架已开启（Shift+Win+X 截图）", isActive: true);
        }
    }

    public void StartSnip()
    {
        if (_disposed || !_enabled || _activeOverlay is { IsDisposed: false }) return;
        try
        {
            var overlay = new SnipOverlayForm(_paletteProvider());
            overlay.SnipFinished += (_, args) =>
            {
                if (ReferenceEquals(_activeOverlay, overlay)) _activeOverlay = null;
                HandleSnipCompleted(args);
            };
            _activeOverlay = overlay;
            overlay.Show();
        }
        catch (Exception ex)
        {
            _activeOverlay = null;
            ShowToast($"截图启动失败：{ex.Message}", isActive: false);
        }
    }

    internal PinnedScreenshotForm PinBitmap(Bitmap bmp, Point screenTopLeft, bool autoTranslate, ScreenshotTranslationResult? initialTranslation = null)
    {
        var pin = new PinnedScreenshotForm(
            bmp,
            screenTopLeft,
            autoTranslate,
            _paletteProvider,
            _cornerProvider,
            CloseAllPins,
            onHangToClothesline: (cloneBmp, tr) => HangBitmap(cloneBmp, tr),
            onDragClotheslineProbe: (pt, isDrop) => EnsureClothesline(enableEdgeTimer: string.IsNullOrWhiteSpace(_appDataOverride)).HandlePinDragProbe(pt, isDrop),
            initialTranslation: initialTranslation);
        pin.FormClosed += (_, _) =>
        {
            _pins.Remove(pin);
            _onMemoryCleanupNeeded();
        };
        _pins.Add(pin);
        if (_enabled) pin.Show();
        return pin;
    }

    public void CloseAllPins()
    {
        foreach (var pin in _pins.ToArray())
            if (!pin.IsDisposed) try { pin.Close(); } catch { }
        _pins.Clear();
        _onMemoryCleanupNeeded();
    }

    private void HandleSnipCompleted(SnipCompletedArgs args)
    {
        if (_disposed || args.Action == SnipActionKind.Cancel || args.CroppedBitmap is null)
        {
            args.CroppedBitmap?.Dispose();
            _onMemoryCleanupNeeded();
            return;
        }

        if (args.Action == SnipActionKind.CopyImage)
        {
            try
            {
                using var hdCopy = ScreenshotImageEnhancer.CreateSuperResSharpened(args.CroppedBitmap, requestedScale: 2.0f, sharpenAmount: 0.85f);
                Clipboard.SetImage(hdCopy);
                ShowToast($"✓ 超清锐化截图已复制 ({hdCopy.Width}×{hdCopy.Height})", isActive: true);
            }
            catch { }
            finally { args.CroppedBitmap.Dispose(); }
            _onMemoryCleanupNeeded();
            return;
        }

        if (args.Action == SnipActionKind.HangOnClothesline)
        {
            HangBitmap(args.CroppedBitmap, null);
            return;
        }

        PinBitmap(args.CroppedBitmap, args.ScreenTopLeft, autoTranslate: args.Action == SnipActionKind.TranslateAndPin);
    }

    private void ShowToast(string message, bool isActive)
    {
        if (_disposed) return;
        try
        {
            if (_activeToast is { IsDisposed: false })
            {
                _activeToast.Close();
                _activeToast.Dispose();
            }
            var pal = _paletteProvider();
            _activeToast = new StatusToastForm(message, isActive ? pal.AccentAntigravity : pal.TextSecondary);
            _activeToast.FormClosed += (_, _) => { if (_activeToast is { IsDisposed: true }) _activeToast = null; };
            _activeToast.Show();
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hotkeyWindow.Handle != IntPtr.Zero)
        {
            if (_toggleHotkeyRegistered) { UnregisterHotKey(_hotkeyWindow.Handle, HotkeyToggleId); _toggleHotkeyRegistered = false; }
            if (_snipHotkeyRegistered) { UnregisterHotKey(_hotkeyWindow.Handle, HotkeySnipId); _snipHotkeyRegistered = false; }
        }
        _hotkeyWindow.DestroyHandle();
        if (_activeOverlay is { IsDisposed: false }) try { _activeOverlay.Close(); _activeOverlay.Dispose(); } catch { }
        if (_activeToast is { IsDisposed: false }) try { _activeToast.Close(); _activeToast.Dispose(); } catch { }
        if (_clothesline is { IsDisposed: false }) try { _clothesline.Close(); _clothesline.Dispose(); } catch { }
        _clothesline = null;
        foreach (var pin in _pins.ToArray())
            if (!pin.IsDisposed) try { pin.Close(); pin.Dispose(); } catch { }
        _pins.Clear();
    }

    private sealed class HotkeyMessageWindow : NativeWindow
    {
        private readonly Action<int> _onHotkey;

        public HotkeyMessageWindow(Action<int> onHotkey)
        {
            _onHotkey = onHotkey;
            CreateHandle(new CreateParams { Caption = "FtcSwitcher.ScreenshotHotkeys" });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey)
            {
                _onHotkey(m.WParam.ToInt32());
                return;
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// Ultra-lightweight click-through non-activating status toast shown briefly when pressing `·` to toggle ON/OFF.
    /// </summary>
    private sealed class StatusToastForm : Form
    {
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int WsExTransparent = 0x00000020;

        private readonly string _text;
        private readonly Color _accent;
        private readonly System.Windows.Forms.Timer _closeTimer = new() { Interval = 1400 };

        public StatusToastForm(string text, Color accent)
        {
            _text = text;
            _accent = accent;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(20, 26, 40);
            Opacity = 0.94;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            var font = UiPaintCache.PixelFont(12.2, true, DeviceDpi);
            var sz = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int w = Math.Clamp(sz.Width + 36, 180, 440), h = 36;
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + 26, w, h);

            using var path = GraphicsPaths.RoundedRect(new Rectangle(0, 0, w, h), h / 2);
            Region = new Region(path);

            _closeTimer.Tick += (_, _) => { _closeTimer.Stop(); Close(); };
            _closeTimer.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExTransparent;
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            UiPaintCache.DrawRounded(g, new Rectangle(0, 0, Width - 1, Height - 1), Color.FromArgb(240, 20, 26, 40), Color.FromArgb(140, _accent), Height / 2, 1.3f);
            UiTypography.DrawAntiAliasedText(g, _text, UiPaintCache.PixelFont(12.2, true, DeviceDpi), ClientRectangle, Color.White);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _closeTimer.Stop(); _closeTimer.Dispose(); Region?.Dispose(); Region = null; }
            base.Dispose(disposing);
        }
    }
}
