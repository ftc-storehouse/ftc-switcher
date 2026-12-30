using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using FtcSwitcher.True3D;
using Microsoft.Web.WebView2.Core;

namespace FtcSwitcher.StageHost;

/// <summary>
/// Borderless transparent stage host implementing P-08's 7 hard constraints:
/// 1) Isolated thin host (only project referencing Microsoft.Web.WebView2)
/// 2) 00FFFFFF default background + hidden (Opacity=0) until first-frame JS 'ready'
/// 3) Single-sample Z-Buffer + FXAA + additive particle luma-to-alpha / dark underlay (in web renderer)
/// 4) WebGL2 double-PBO + fenceSync 64x64 async hit mask (fail-open when expired for non-drag input)
/// 5) 3 fixed transparent-padded window buckets (SWP_NOSIZE translate-only, no per-frame resize)
/// 6) CoreWebView2CompositionController via DirectComposition with transparent HWND fallback
/// 7) Strict single-origin CSP (https://stage.local) + read-only CreatorAssets/ &amp; models/ subpath validation
/// </summary>
internal sealed class StageHostForm : Form
{
    private const int WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTTRANSPARENT = new(-1);
    private static readonly IntPtr HTCLIENT = new(1);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_VM_READ = 0x0010;

    private readonly StageHostCliOptions _options;
    private readonly Stopwatch _startupSw = Stopwatch.StartNew();
    private readonly object _pipeWriteLock = new();
    private readonly object _stateLock = new();
    private readonly StageControlDeduplicator _dedup = new();
    private readonly System.Windows.Forms.Timer _watchdogTimer;

    private NamedPipeClientStream? _pipe;
    private Thread? _pipeReaderThread;
    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;
    private CoreWebView2CompositionController? _compositionController;
    private DirectCompositionHost? _dcomp;
    private CoreWebView2? _core;

    private StageWindowBucket _currentBucket;
    private StageRenderOptions _renderOptions = StageRenderOptions.Default;
    private StageHitMask? _latestHitMask;
    private string? _creatorAssetsDir;
    private string? _modelsDir;
    private string? _webDistDir;
    private uint _browserPid;
    private bool _supportsComposition;
    private string _displayPath = "uninitialized";
    private string? _compositionFallbackReason;
    private bool _readyReceived;
    private bool _webBooted;
    private bool _desiredVisible = true;
    private bool _topMost = true;
    private bool _isDragging;
    private bool _shuttingDown;
    private int _runState; // 0=S0Active, 1=S1Idle, 2=S2Frozen, 3=S3Hibernated
    private int _resizeCount;
    private int _translateCount;
    private long _renderFrameCount;
    private long _boneStepCount;
    private double _cpuFrameMsP95;
    private double _gpuFrameMsP95;
    private double _firstFrameMs;
    private string _renderer = string.Empty;
    private string _vendor = string.Empty;
    private bool _isSwiftShader;
    private bool _vrmLoaded;
    private string? _vrmError;
    private bool _effekseerLoaded;
    private string? _downgradeReason;
    private string? _errorCategory;
    private long _lastStateForwardTick;
    private long _lastTelemetrySentTick;

    public int ExitCode { get; private set; }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public StageHostForm(StageHostCliOptions options)
    {
        _options = options;
        _currentBucket = options.InitialBucket;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = options.InitialRect;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Black;
        // P-08 #2: strictly stay invisible until JS emits first-frame 'ready' to prevent startup white flash.
        Opacity = 0.0;

        _creatorAssetsDir = !string.IsNullOrWhiteSpace(options.CreatorAssetsDirectory)
            ? Path.GetFullPath(options.CreatorAssetsDirectory)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FtcSwitcher", "CreatorAssets");
        _modelsDir = ResolveModelsDirectory(options.ModelsDirectory);

        _watchdogTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _watchdogTimer.Tick += (_, _) => CheckParentAlive();

        Load += async (_, _) => await InitializeAsync();
        FormClosing += (_, _) => ShutdownResources();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        _ = DwmExtendFrameIntoClientArea(Handle, ref margins);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.FromArgb(0, 0, 0, 0));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST)
        {
            if (!_readyReceived || !_desiredVisible || _runState >= 2)
            {
                m.Result = HTTRANSPARENT;
                return;
            }

            if (_isDragging)
            {
                m.Result = HTCLIENT;
                return;
            }

            StageHitMask? mask;
            lock (_stateLock) mask = _latestHitMask;
            if (mask is null)
            {
                // Before first mask arrives, fail open so desktop input is never trapped.
                m.Result = HTTRANSPARENT;
                return;
            }

            int lp = unchecked((int)m.LParam.ToInt64());
            int sx = (short)(lp & 0xFFFF);
            int sy = (short)((lp >> 16) & 0xFFFF);
            var client = PointToClient(new Point(sx, sy));
            float u = Width > 0 ? client.X / (float)Width : -1f;
            float v = Height > 0 ? client.Y / (float)Height : -1f;

            bool hit = mask.HitTestNormalized(u, v, isDragging: false, DateTime.UtcNow, out _);
            m.Result = hit ? HTCLIENT : HTTRANSPARENT;
            return;
        }
        base.WndProc(ref m);
    }

    private async Task InitializeAsync()
    {
        try
        {
            if (_options.ParentPid > 0)
                _watchdogTimer.Start();

            bool forceHwnd = _options.ForceHwndFallback;

            if (!string.IsNullOrWhiteSpace(_options.PipeName))
            {
                _pipe = new NamedPipeClientStream(".", _options.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                using var cts = new CancellationTokenSource(8000);
                await _pipe.ConnectAsync(cts.Token);

                var hs = await Task.Run(() => ReadInitialHandshake(_pipe, 8000));
                if (hs is null)
                {
                    ExitCode = 10;
                    Close();
                    return;
                }

                if (!StageHostWire.IsVersionCompatible(hs.Major, hs.Minor))
                {
                    var spec = StageBucketLayout.GetSpec(_currentBucket);
                    TrySendJson(StageWireKind.HandshakeAck, new StageHandshakeAckMessage(
                        Accepted: false,
                        Major: StageHostWire.ProtocolMajor,
                        Minor: StageHostWire.ProtocolMinor,
                        RejectReason: $"incompatible_major_version:{hs.Major}",
                        HostPid: Environment.ProcessId,
                        BrowserPid: 0,
                        SupportsVrm10: false,
                        SupportsDepthVfx: false,
                        SupportsLive2DSlot: false,
                        SupportsPngTuber: false,
                        SupportsRive: false,
                        SupportsCompositionHosting: false,
                        SupportsSteppedAnimation: false,
                        DisplayPath: "rejected",
                        CompositionFallbackReason: null,
                        Bucket: spec.Bucket,
                        BucketWidth: spec.Width,
                        BucketHeight: spec.Height));
                    ExitCode = 11;
                    Close();
                    return;
                }

                forceHwnd |= hs.ForceHwndFallback;
                if (hs.RenderOptions is not null)
                    _renderOptions = hs.RenderOptions;
                if (_currentBucket != hs.InitialBucket)
                {
                    _currentBucket = hs.InitialBucket;
                    var hsSpec = StageBucketLayout.GetSpec(_currentBucket);
                    Bounds = new Rectangle(Bounds.X, Bounds.Y, hsSpec.Width, hsSpec.Height);
                }
            }

            await InitializeWebView2Async(forceHwnd);

            var activeSpec = StageBucketLayout.GetSpec(_currentBucket);
            TrySendJson(StageWireKind.HandshakeAck, new StageHandshakeAckMessage(
                Accepted: true,
                Major: StageHostWire.ProtocolMajor,
                Minor: StageHostWire.ProtocolMinor,
                RejectReason: null,
                HostPid: Environment.ProcessId,
                BrowserPid: _browserPid,
                SupportsVrm10: true,
                SupportsDepthVfx: true,
                SupportsLive2DSlot: false,
                SupportsPngTuber: false,
                SupportsRive: false,
                SupportsCompositionHosting: _supportsComposition,
                SupportsSteppedAnimation: true,
                DisplayPath: _displayPath,
                CompositionFallbackReason: _compositionFallbackReason,
                Bucket: activeSpec.Bucket,
                BucketWidth: activeSpec.Width,
                BucketHeight: activeSpec.Height));

            if (_pipe is not null)
            {
                _pipeReaderThread = new Thread(PipeReadLoop)
                {
                    IsBackground = true,
                    Name = "StageHostPipeReader"
                };
                _pipeReaderThread.Start();
            }

            _core!.Navigate($"{StageHostSecurityPolicy.VirtualOrigin}/index.html");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"StageHost init failed: {ex}");
            _errorCategory = "init_failed";
            ExitCode = 12;
            if (!IsDisposed) Close();
        }
    }

    private static StageHandshakeMessage? ReadInitialHandshake(NamedPipeClientStream pipe, int timeoutMs)
    {
        try
        {
            var task = Task.Run(() =>
            {
                if (!StageHostWire.TryReadFrame(pipe, out var kind, out var payload)) return null;
                if (kind != StageWireKind.Handshake) return null;
                return StageHostWire.ReadJson<StageHandshakeMessage>(payload);
            });
            return task.Wait(timeoutMs) ? task.Result : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task InitializeWebView2Async(bool forceHwnd)
    {
        // T-22: When a validated --shared-env-dir is supplied, share CoreWebView2Environment (GPU/Network process)
        // with Forge while keeping a dedicated InPrivate zero-credential profile + strict CSP / virtual-host sandbox.
        string effectiveUserDataFolder = _options.EffectiveUserDataFolder;
        Directory.CreateDirectory(effectiveUserDataFolder);
        var envOptions = new CoreWebView2EnvironmentOptions
        {
            // Keep unfocused WS_EX_NOACTIVATE transparent stage locked to native refresh rate (no Chromium background throttling).
            AdditionalBrowserArguments = "--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows --autoplay-policy=no-user-gesture-required",
            AllowSingleSignOnUsingOSPrimaryAccount = false
        };
        _environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: effectiveUserDataFolder,
            options: envOptions);

        CoreWebView2ControllerOptions? sharedSandboxControllerOptions = null;
        if (_options.UsingSharedEnvironment)
        {
            sharedSandboxControllerOptions = _environment.CreateCoreWebView2ControllerOptions();
            sharedSandboxControllerOptions.ProfileName = "ftc-stage-sandbox";
            sharedSandboxControllerOptions.IsInPrivateModeEnabled = true;
        }

        // P-08 #6 / T-08: Prefer CoreWebView2CompositionController (DirectComposition zero-copy visual tree);
        // cleanly fall back to transparent HWND controller if unavailable or disabled.
        if (!forceHwnd)
        {
            if (DirectCompositionHost.TryCreate(Handle, out var dcomp, out var dcompErr) && dcomp is not null)
            {
                CoreWebView2CompositionController? comp = null;
                try
                {
                    comp = sharedSandboxControllerOptions is not null
                        ? await _environment.CreateCoreWebView2CompositionControllerAsync(Handle, sharedSandboxControllerOptions)
                        : await _environment.CreateCoreWebView2CompositionControllerAsync(Handle);
                    comp.RootVisualTarget = dcomp.GetRootVisualObject();
                    dcomp.Commit();
                    _dcomp = dcomp;
                    _compositionController = comp;
                    _controller = comp;
                    _supportsComposition = true;
                    _displayPath = "composition";
                    _compositionFallbackReason = null;
                    WireCompositionMouseForwarding();
                }
                catch (Exception ex)
                {
                    _compositionFallbackReason = $"CompositionController failed: {ex.Message}";
                    try { comp?.Close(); } catch { }
                    dcomp.Dispose();
                    _dcomp = null;
                    _compositionController = null;
                    _controller = null;
                }
            }
            else
            {
                _compositionFallbackReason = dcompErr ?? "DirectComposition unavailable";
            }
        }
        else
        {
            _compositionFallbackReason = "forced_hwnd_fallback";
        }

        if (_controller is null)
        {
            _controller = sharedSandboxControllerOptions is not null
                ? await _environment.CreateCoreWebView2ControllerAsync(Handle, sharedSandboxControllerOptions)
                : await _environment.CreateCoreWebView2ControllerAsync(Handle);
            _supportsComposition = false;
            _displayPath = "hwnd";
        }

        // P-08 #2: 00FFFFFF transparent default background (prevents startup white flash).
        _controller.DefaultBackgroundColor = Color.FromArgb(0, 255, 255, 255);
        _controller.Bounds = new Rectangle(0, 0, Width, Height);
        _controller.IsVisible = true;
        _dcomp?.Commit();

        _core = _controller.CoreWebView2;
        _browserPid = _core.BrowserProcessId;

        var settings = _core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = _options.EnableDevTools;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;

        _webDistDir = LocateWebDistDir(_options.WebDistDirectory);

        // P-08 #7: Strictly block external navigation, popups, and arbitrary filesystem paths.
        // Serve all https://stage.local/* requests through WebResourceRequested + TryResolveSafeSubPath
        // (avoids SetVirtualHostNameToFolderMapping bypassing /models/ & /creator/ read-only routes).
        _core.NavigationStarting += (_, e) =>
        {
            if (!StageHostSecurityPolicy.IsAllowedNavigationUri(e.Uri))
                e.Cancel = true;
        };

        _core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
        };

        _core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        _core.WebResourceRequested += OnWebResourceRequested;
        _core.WebMessageReceived += (_, e) => HandleWebMessage(e.WebMessageAsJson);
    }

    private void WireCompositionMouseForwarding()
    {
        MouseMove += (_, e) => ForwardMouse(CoreWebView2MouseEventKind.Move, e, 0);
        MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _isDragging = true;
            ForwardMouse(ToDownKind(e.Button), e, 0);
        };
        MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _isDragging = false;
            ForwardMouse(ToUpKind(e.Button), e, 0);
        };
        MouseWheel += (_, e) => ForwardMouse(CoreWebView2MouseEventKind.Wheel, e, unchecked((uint)e.Delta));
        MouseLeave += (_, _) =>
        {
            _isDragging = false;
            try
            {
                _compositionController?.SendMouseInput(
                    CoreWebView2MouseEventKind.Leave,
                    CoreWebView2MouseEventVirtualKeys.None,
                    0,
                    Point.Empty);
            }
            catch { }
        };
    }

    private void ForwardMouse(CoreWebView2MouseEventKind kind, MouseEventArgs e, uint mouseData)
    {
        var comp = _compositionController;
        if (comp is null || _shuttingDown) return;
        var keys = CoreWebView2MouseEventVirtualKeys.None;
        if ((MouseButtons & MouseButtons.Left) != 0) keys |= CoreWebView2MouseEventVirtualKeys.LeftButton;
        if ((MouseButtons & MouseButtons.Right) != 0) keys |= CoreWebView2MouseEventVirtualKeys.RightButton;
        if ((MouseButtons & MouseButtons.Middle) != 0) keys |= CoreWebView2MouseEventVirtualKeys.MiddleButton;
        if ((ModifierKeys & Keys.Shift) != 0) keys |= CoreWebView2MouseEventVirtualKeys.Shift;
        if ((ModifierKeys & Keys.Control) != 0) keys |= CoreWebView2MouseEventVirtualKeys.Control;
        try { comp.SendMouseInput(kind, keys, mouseData, e.Location); } catch { }
    }

    private static CoreWebView2MouseEventKind ToDownKind(MouseButtons b) => b switch
    {
        MouseButtons.Right => CoreWebView2MouseEventKind.RightButtonDown,
        MouseButtons.Middle => CoreWebView2MouseEventKind.MiddleButtonDown,
        _ => CoreWebView2MouseEventKind.LeftButtonDown
    };

    private static CoreWebView2MouseEventKind ToUpKind(MouseButtons b) => b switch
    {
        MouseButtons.Right => CoreWebView2MouseEventKind.RightButtonUp,
        MouseButtons.Middle => CoreWebView2MouseEventKind.MiddleButtonUp,
        _ => CoreWebView2MouseEventKind.LeftButtonUp
    };

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_environment is null) return;
        string uri = e.Request.Uri;

        if (!StageHostSecurityPolicy.IsAllowedResourceUri(uri))
        {
            e.Response = _environment.CreateWebResourceResponse(Stream.Null, 403, "Forbidden", "Content-Type: text/plain");
            return;
        }

        const string creatorPrefix = "https://stage.local/creator/";
        const string modelsPrefix = "https://stage.local/models/";
        const string originPrefix = StageHostSecurityPolicy.VirtualOriginPrefix;

        if (uri.StartsWith(creatorPrefix, StringComparison.OrdinalIgnoreCase))
        {
            ServeReadOnlyAsset(e, _creatorAssetsDir, uri[creatorPrefix.Length..]);
        }
        else if (uri.StartsWith(modelsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            ServeReadOnlyAsset(e, _modelsDir, uri[modelsPrefix.Length..]);
        }
        else if (uri.StartsWith(originPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string rel = uri[originPrefix.Length..];
            if (string.IsNullOrEmpty(rel) || rel[0] is '?' or '#')
                rel = "index.html";
            ServeReadOnlyAsset(e, _webDistDir, rel);
        }
    }

    private void ServeReadOnlyAsset(CoreWebView2WebResourceRequestedEventArgs e, string? rootDir, string rawSuffix)
    {
        if (_environment is null) return;
        int q = rawSuffix.IndexOfAny(['?', '#']);
        string trimmed = q >= 0 ? rawSuffix[..q] : rawSuffix;
        string unescaped = Uri.UnescapeDataString(trimmed);

        if (string.IsNullOrWhiteSpace(rootDir)
            || !Directory.Exists(rootDir)
            || !StageHostSecurityPolicy.TryResolveSafeSubPath(rootDir, unescaped, out string fullPath)
            || !File.Exists(fullPath))
        {
            e.Response = _environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", "Content-Type: text/plain");
            return;
        }

        try
        {
            var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            string mime = GetMimeType(fullPath);
            e.Response = _environment.CreateWebResourceResponse(
                fs,
                200,
                "OK",
                $"Content-Type: {mime}\r\nCache-Control: no-store");
        }
        catch
        {
            e.Response = _environment.CreateWebResourceResponse(Stream.Null, 403, "Forbidden", "Content-Type: text/plain");
        }
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".vrm" or ".glb" => "model/gltf-binary",
        ".gltf" => "model/gltf+json",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".ktx2" => "image/ktx2",
        ".json" => "application/json",
        ".wasm" => "application/wasm",
        _ => "application/octet-stream"
    };

    private void HandleWebMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tp) ? tp.GetString() ?? string.Empty : string.Empty;

            switch (type)
            {
                case "boot":
                    _webBooted = true;
                    PostToWeb(new { type = "renderOptions", options = _renderOptions });
                    PostToWeb(new { type = "runState", runState = _runState });
                    break;

                case "ready":
                    if (!_readyReceived)
                    {
                        _readyReceived = true;
                        _firstFrameMs = _startupSw.Elapsed.TotalMilliseconds;
                        _renderer = root.TryGetProperty("renderer", out var r) ? r.GetString() ?? string.Empty : string.Empty;
                        _vendor = root.TryGetProperty("vendor", out var v) ? v.GetString() ?? string.Empty : string.Empty;
                        _isSwiftShader = root.TryGetProperty("isSwiftShader", out var sw) && sw.GetBoolean();
                        _vrmLoaded = root.TryGetProperty("vrmLoaded", out var vl) && vl.GetBoolean();
                        _vrmError = root.TryGetProperty("vrmError", out var ve) ? ve.GetString() : null;
                        _effekseerLoaded = root.TryGetProperty("effekseerLoaded", out var el) && el.GetBoolean();
                        if (_isSwiftShader)
                            _downgradeReason = "swiftshader_software_renderer";

                        ApplyVisibility();
                        var spec = StageBucketLayout.GetSpec(_currentBucket);
                        TrySendJson(StageWireKind.Ready, new StageReadyMessage(
                            FirstFramePresented: true,
                            Renderer: _renderer,
                            Vendor: _vendor,
                            IsSwiftShader: _isSwiftShader,
                            VrmLoaded: _vrmLoaded,
                            VrmError: _vrmError,
                            EffekseerLoaded: _effekseerLoaded,
                            SupportsCompositionHosting: _supportsComposition,
                            DisplayPath: _displayPath,
                            CompositionFallbackReason: _compositionFallbackReason,
                            BrowserPid: _browserPid,
                            Bucket: spec.Bucket,
                            BucketWidth: spec.Width,
                            BucketHeight: spec.Height,
                            FirstFrameMs: Math.Round(_firstFrameMs, 2)));
                    }
                    break;

                case "stats":
                    _renderFrameCount = root.TryGetProperty("renderFrames", out var rf) ? rf.GetInt64() : _renderFrameCount;
                    _boneStepCount = root.TryGetProperty("boneSteps", out var bs) ? bs.GetInt64() : _boneStepCount;
                    _cpuFrameMsP95 = root.TryGetProperty("cpuFrameMsP95", out var cf) ? cf.GetDouble() : _cpuFrameMsP95;
                    _gpuFrameMsP95 = root.TryGetProperty("gpuFrameMsP95", out var gf) ? gf.GetDouble() : _gpuFrameMsP95;
                    if (root.TryGetProperty("vrmLoaded", out var svl)) _vrmLoaded = svl.GetBoolean();
                    if (root.TryGetProperty("vrmError", out var sve))
                    {
                        _vrmError = sve.ValueKind == JsonValueKind.String ? sve.GetString() : null;
                        if (!string.IsNullOrEmpty(_vrmError)) _errorCategory = $"vrm:{_vrmError}";
                    }
                    long nowTick = Environment.TickCount64;
                    if (nowTick - _lastTelemetrySentTick >= 500)
                    {
                        _lastTelemetrySentTick = nowTick;
                        SendTelemetrySnapshot();
                    }
                    break;

                case "hitMask":
                    long seq = root.TryGetProperty("seq", out var sq) ? sq.GetInt64() : 0;
                    int mw = root.TryGetProperty("width", out var w) ? w.GetInt32() : StageHitMask.DefaultSize;
                    int mh = root.TryGetProperty("height", out var h) ? h.GetInt32() : StageHitMask.DefaultSize;
                    int ttl = root.TryGetProperty("ttlMs", out var t) ? t.GetInt32() : 500;
                    int thr = root.TryGetProperty("alphaThreshold", out var a) ? a.GetInt32() : 16;
                    string bits = root.TryGetProperty("bitsBase64", out var b) ? b.GetString() ?? string.Empty : string.Empty;
                    long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var msg = new StageHitMaskMessage(seq, mw, mh, ttl, thr, unixMs, bits);
                    var parsed = StageHitMask.FromMessage(msg, DateTime.UtcNow);
                    if (parsed is not null)
                    {
                        lock (_stateLock) _latestHitMask = parsed;
                        TrySendJson(StageWireKind.HitMask, msg);
                    }
                    break;
            }
        }
        catch { }
    }

    private void PipeReadLoop()
    {
        try
        {
            var pipe = _pipe;
            while (!_shuttingDown && pipe is not null && StageHostWire.TryReadFrame(pipe, out var kind, out var payload))
            {
                if (kind == StageWireKind.Quit)
                {
                    InvokeUi(() =>
                    {
                        ExitCode = 0;
                        Close();
                    });
                    return;
                }

                if (kind == StageWireKind.HideImmediate)
                {
                    InvokeUi(ApplyHideImmediate);
                    continue;
                }

                if (kind == StageWireKind.Bounds)
                {
                    var b = StageHostWire.ReadJson<StageBoundsMessage>(payload);
                    if (b is not null) InvokeUi(() => ApplyBoundsMessage(b));
                    continue;
                }

                if (kind == StageWireKind.RunState)
                {
                    var rs = StageHostWire.ReadJson<StageRunStateMessage>(payload);
                    if (rs is not null) InvokeUi(() => ApplyRunStateMessage(rs.RunState));
                    continue;
                }

                if (kind == StageWireKind.RenderOptions)
                {
                    var ro = StageHostWire.ReadJson<StageRenderOptions>(payload);
                    if (ro is not null) InvokeUi(() => ApplyRenderOptionsMessage(ro));
                    continue;
                }

                if (kind == StageWireKind.Control)
                {
                    var ctrl = StageHostWire.ReadJson<StageControlMessage>(payload);
                    if (ctrl is not null) InvokeUi(() => ApplyControlMessage(ctrl));
                    continue;
                }

                if (kind == StageWireKind.RequestTelemetry)
                {
                    InvokeUi(SendTelemetrySnapshot);
                    continue;
                }

                if (kind == StageWireKind.UpdateState && StageHostWire.TryReadStruct<StageStateWire>(payload, out var st))
                {
                    long tick = Environment.TickCount64;
                    if (tick - _lastStateForwardTick >= 8)
                    {
                        _lastStateForwardTick = tick;
                        InvokeUi(() => PostToWeb(new
                        {
                            type = "state",
                            yawDeg = st.YawDeg,
                            pitchDeg = st.PitchDeg,
                            zoom = st.Zoom,
                            targetY = st.TargetY,
                            swayX = st.SwayX,
                            swayZ = st.SwayZ,
                            wingFlap = st.WingFlap,
                            hoverBounce = st.HoverBounce,
                            quotaRatio = st.QuotaRatio,
                            energyPulse = st.EnergyPulse,
                            blinkT = st.BlinkT,
                            gazeX = st.GazeX,
                            gazeY = st.GazeY,
                            smileDelta = st.SmileDelta,
                            bgArgb = st.BgArgb,
                            flags = st.Flags
                        }));
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (!_shuttingDown)
                InvokeUi(() => Close());
        }
    }

    private void ApplyBoundsMessage(StageBoundsMessage msg)
    {
        if (_shuttingDown || IsDisposed || !IsHandleCreated) return;
        var resolved = StageBucketLayout.ResolveWindowRect(msg.X, msg.Y, msg.Width, msg.Height, _currentBucket);
        bool zChanged = _topMost != msg.TopMost;
        _topMost = msg.TopMost;
        _desiredVisible = msg.Visible;

        uint flags = SWP_NOACTIVATE | (zChanged ? 0u : SWP_NOZORDER);
        IntPtr insertAfter = _topMost ? HWND_TOPMOST : HWND_NOTOPMOST;

        if (!resolved.Resized)
        {
            // P-08 #5: Translate only (SWP_NOSIZE) when staying within the same fixed window bucket.
            _ = SetWindowPos(Handle, insertAfter, resolved.X, resolved.Y, 0, 0, flags | SWP_NOSIZE);
            _translateCount++;
        }
        else
        {
            _currentBucket = resolved.Bucket;
            _ = SetWindowPos(Handle, insertAfter, resolved.X, resolved.Y, resolved.Width, resolved.Height, flags);
            if (_controller is not null)
            {
                _controller.Bounds = new Rectangle(0, 0, resolved.Width, resolved.Height);
                _dcomp?.Commit();
            }
            _resizeCount++;
            PostToWeb(new { type = "bucket", bucket = (int)resolved.Bucket, width = resolved.Width, height = resolved.Height });
        }

        ApplyVisibility();
    }

    private void ApplyHideImmediate()
    {
        _desiredVisible = false;
        _isDragging = false;
        Opacity = 0.0;
        _dedup.MarkHiddenImmediate();
        PostToWeb(new { type = "hideImmediate" });
    }

    private void ApplyRunStateMessage(int runState)
    {
        _runState = Math.Clamp(runState, 0, 3);
        if (_runState == 3) // S3Hibernated: fully terminate WebView2 process tree and exit
        {
            PostToWeb(new { type = "runState", runState = 3 });
            ExitCode = 0;
            Close();
            return;
        }

        if (_runState == 2) // S2Frozen: hide and suspend rendering while keeping host warm
        {
            Opacity = 0.0;
            PostToWeb(new { type = "runState", runState = 2 });
            if (_controller is not null) _controller.IsVisible = false;
            return;
        }

        if (_controller is not null) _controller.IsVisible = true;
        PostToWeb(new { type = "runState", runState = _runState });
        ApplyVisibility();
    }

    private void ApplyRenderOptionsMessage(StageRenderOptions options)
    {
        _renderOptions = options;
        if (_webBooted)
            PostToWeb(new { type = "renderOptions", options });
    }

    private void ApplyControlMessage(StageControlMessage msg)
    {
        var (isDup, ack) = _dedup.Process(msg);
        TrySendJson(StageWireKind.ControlAck, ack);
        if (!isDup && ack.Accepted && _webBooted)
            PostToWeb(new { type = "control", command = msg });
    }

    private void ApplyVisibility()
    {
        if (IsDisposed || !IsHandleCreated) return;
        bool shouldShow = _readyReceived && _desiredVisible && _runState is 0 or 1;
        double targetOpacity = shouldShow ? 1.0 : 0.0;
        if (Math.Abs(Opacity - targetOpacity) > 0.01)
            Opacity = targetOpacity;
        if (shouldShow)
            _dcomp?.Commit();
    }

    private void SendTelemetrySnapshot()
    {
        var (totalMb, procCount) = SampleProcessGroupPrivateWsMb(_browserPid);
        var spec = StageBucketLayout.GetSpec(_currentBucket);
        TrySendJson(StageWireKind.Telemetry, new StageTelemetryMessage(
            IsReady: _readyReceived,
            FirstFramePresented: _readyReceived,
            RunState: _runState,
            ActiveTier: 2,
            CpuFrameMsP95: Math.Round(_cpuFrameMsP95, 3),
            GpuFrameMsP95: Math.Round(_gpuFrameMsP95, 3),
            PrivateWorkingSetMb: Math.Round(totalMb, 2),
            ProcessCount: procCount,
            RenderFrameCount: _renderFrameCount,
            BoneStepCount: _boneStepCount,
            ResizeCount: _resizeCount,
            TranslateCount: _translateCount,
            Bucket: spec.Bucket,
            BucketWidth: spec.Width,
            BucketHeight: spec.Height,
            DisplayPath: _displayPath,
            NprEnabled: _renderOptions.NprEnabled,
            SteppedAnimationEnabled: _renderOptions.SteppedAnimationEnabled,
            SteppedAnimationFps: _renderOptions.SteppedAnimationFps,
            DowngradeReason: _downgradeReason,
            ErrorCategory: _errorCategory,
            ObservedUtc: DateTime.UtcNow,
            VrmLoaded: _vrmLoaded));
    }

    private void PostToWeb(object payload)
    {
        var core = _core;
        if (core is null || _shuttingDown) return;
        try
        {
            string json = JsonSerializer.Serialize(payload, StageHostWire.JsonOptions);
            core.PostWebMessageAsJson(json);
        }
        catch { }
    }

    private void TrySendJson<T>(StageWireKind kind, T payload)
    {
        var pipe = _pipe;
        if (pipe is not { IsConnected: true }) return;
        lock (_pipeWriteLock)
        {
            try
            {
                if (pipe.IsConnected)
                    StageHostWire.WriteJson(pipe, kind, payload);
            }
            catch { }
        }
    }

    private void InvokeUi(Action action)
    {
        if (_shuttingDown || IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }
        catch { }
    }

    private void CheckParentAlive()
    {
        if (_options.ParentPid <= 0 || _shuttingDown) return;
        try
        {
            using var p = Process.GetProcessById(_options.ParentPid);
            if (p.HasExited) Close();
        }
        catch (ArgumentException)
        {
            // Parent process ID no longer exists.
            Close();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Parent is alive at higher integrity level (e.g. elevated); pipe EOF & Job Object govern exit.
        }
        catch
        {
            Close();
        }
    }

    private void ShutdownResources()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _watchdogTimer.Stop();

        try
        {
            if (_compositionController is not null)
                _compositionController.RootVisualTarget = null;
        }
        catch { }
        try { _controller?.Close(); } catch { }
        _compositionController = null;
        _controller = null;
        _core = null;
        try { _dcomp?.Dispose(); } catch { }
        _dcomp = null;
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
    }

    public void EnsureWebViewProcessTreeTerminated()
    {
        if (_browserPid == 0) return;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            var pids = FindProcessTreePids(_browserPid);
            if (pids.Count == 0) return;
            if (sw.ElapsedMilliseconds >= 400)
            {
                foreach (int pid in pids)
                {
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        if (!p.HasExited) p.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
            Thread.Sleep(80);
        }
    }

    private static string LocateWebDistDir(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir) && File.Exists(Path.Combine(overrideDir, "index.html")))
            return Path.GetFullPath(overrideDir);

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "web", "dist"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "web", "dist")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "src", "FtcSwitcher.StageHost", "web", "dist")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "web", "dist"))
        ];
        foreach (string c in candidates)
        {
            if (File.Exists(Path.Combine(c, "index.html")))
                return c;
        }
        throw new DirectoryNotFoundException("Could not locate src/FtcSwitcher.StageHost/web/dist/index.html. Run `npm run build` first.");
    }

    private static string? ResolveModelsDirectory(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir) && Directory.Exists(overrideDir))
            return Path.GetFullPath(overrideDir);

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "models"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "assets", "models")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "assets", "models"))
        ];
        foreach (string c in candidates)
        {
            if (Directory.Exists(c)) return c;
        }
        return null;
    }

    private static (double totalMb, int count) SampleProcessGroupPrivateWsMb(uint browserPid)
    {
        var pids = new HashSet<int> { Environment.ProcessId };
        if (browserPid != 0)
        {
            foreach (int p in FindProcessTreePids(browserPid))
                pids.Add(p);
        }

        long totalBytes = 0;
        int alive = 0;
        foreach (int pid in pids)
        {
            if (TryGetPrivateWorkingSetBytes(pid, out long bytes))
            {
                totalBytes += bytes;
                alive++;
            }
        }
        return (totalBytes / (1024.0 * 1024.0), alive);
    }

    private static List<int> FindProcessTreePids(uint rootPid)
    {
        var result = new List<int>();
        if (rootPid == 0) return result;

        var parentMap = new Dictionary<int, int>();
        var alive = new HashSet<int>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return result;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    alive.Add(pid);
                    parentMap[pid] = (int)entry.th32ParentProcessID;
                }
                while (Process32Next(snap, ref entry));
            }
        }
        finally { CloseHandle(snap); }

        if (!alive.Contains((int)rootPid)) return result;
        var queue = new Queue<int>();
        var visited = new HashSet<int> { (int)rootPid };
        queue.Enqueue((int)rootPid);
        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            result.Add(cur);
            foreach (var kv in parentMap)
            {
                if (kv.Value == cur && visited.Add(kv.Key))
                    queue.Enqueue(kv.Key);
            }
        }
        return result;
    }

    private static bool TryGetPrivateWorkingSetBytes(int pid, out long bytes)
    {
        bytes = 0;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, pid);
        if (hProc == IntPtr.Zero) hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try
        {
            var ex2 = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
            if (K32GetProcessMemoryInfo(hProc, out ex2, ex2.cb))
            {
                bytes = (long)(ex2.PrivateWorkingSetSize > 0 ? ex2.PrivateWorkingSetSize : ex2.WorkingSetSize);
                return true;
            }
            return false;
        }
        finally { CloseHandle(hProc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
        public UIntPtr PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }
}
