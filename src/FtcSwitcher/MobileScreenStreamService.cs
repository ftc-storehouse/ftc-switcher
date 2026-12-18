using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher;

internal sealed record StreamableWindowInfo(
    long Hwnd,
    string Title,
    string ProcessName,
    int Width,
    int Height,
    bool IsAiIde);

internal sealed record ScreenStreamOptions(
    string Mode = "desktop", // "desktop" | "window"
    long TargetHwnd = 0,
    int TargetFps = 60,
    int MaxWidth = 1280,
    int BitrateKbps = 2500);

internal sealed record ScreenStreamStats(
    bool IsStreaming,
    string Mode,
    long TargetHwnd,
    string CaptureBackend,
    string EncoderBackend,
    byte Codec, // 1 = H.264 Annex-B, 2 = JPEG fallback, 3 = HEVC Annex-B, 4 = AV1 OBU
    int Width,
    int Height,
    double ActualFps,
    int BitrateKbps,
    long FramesSent);

/// <summary>
/// On-demand hardware screen streaming engine with STRICT 0-idle-resource guarantee:
/// - 0 VRAM, 0 RAM, 0% CPU when phone is not watching; all D3D11/DXGI/MediaFoundation COM handles
///   and wake locks are released IMMEDIATELY on Stop() followed by working-set trimming.
/// - Supports Full Desktop (DXGI Desktop Duplication) AND Single-Window Privacy Mode (PrintWindow
///   PW_RENDERFULLCONTENT so other desktop windows/passwords are NEVER leaked).
/// - Hardware H.264 encoding via Windows Media Foundation MFT (NVENC / Intel QSV / AMD AMF, auto-fallback
///   to Microsoft low-latency H.264 MFT, then JPEG fallback) + Win32 SendInput mouse/keyboard/Unicode injection.
/// </summary>
internal sealed unsafe class MobileScreenStreamService : IDisposable
{
    public const int PacketHeaderSize = 24;
    public const byte CodecH264 = 1;
    public const byte CodecJpeg = 2;
    public const byte CodecHevc = 3;
    public const byte CodecAv1 = 4;
    public const byte FlagKeyFrame = 0x01;
    public const byte FlagPrivacyWindow = 0x02;

    private static readonly byte[] PacketMagic = "FTV1"u8.ToArray();
    private static readonly Guid GuidVideoFormatAv1 = new("31305641-0000-0010-8000-00aa00389b71");
    private static readonly Guid GuidVideoFormatHevc = new("43564548-0000-0010-8000-00aa00389b71");
    private static readonly Guid GuidVideoFormatH264 = new("34363248-0000-0010-8000-00aa00389b71");

    internal readonly record struct CodecProbeSpec(
        byte CodecId,
        Guid OutputSubtype,
        string CodecLabel,
        bool HardwareOnly,
        uint EnumFlags,
        uint? Mpeg2Profile);

    internal static readonly IReadOnlyList<CodecProbeSpec> DefaultCodecProbeOrder =
    [
        new(CodecAv1, GuidVideoFormatAv1, "AV1", HardwareOnly: true, 0x04u | 0x40u, null),
        new(CodecHevc, GuidVideoFormatHevc, "HEVC", HardwareOnly: true, 0x04u | 0x40u, null),
        new(CodecH264, GuidVideoFormatH264, "H.264", HardwareOnly: true, 0x04u | 0x40u, 66u),
        new(CodecH264, GuidVideoFormatH264, "H.264", HardwareOnly: false, 0x01u | 0x02u | 0x40u, 66u)
    ];

    private readonly object _gate = new();
    private readonly AutoResetEvent _wakeEvent = new(false);
    private readonly Func<ScreenStreamOptions, IDesktopFrameCapturer>? _capturerFactory;
    private readonly Func<int, int, int, int, int, (IMfVideoEncoder Encoder, int NextCandidateIndex)>? _encoderStepFactory;
    private CancellationTokenSource? _streamCts;
    private Task? _workerTask;
    private volatile bool _isStreaming;
    private volatile bool _forceKeyFrameRequested;
    private ScreenStreamOptions _currentOptions = new();
    private string _captureBackend = "idle";
    private string _encoderBackend = "idle";
    private byte _activeCodec = CodecH264;
    private int _activeWidth;
    private int _activeHeight;
    private double _actualFps;
    private long _framesSent;
    private bool _disposed;

    public MobileScreenStreamService() : this(null, null) { }

    internal MobileScreenStreamService(
        Func<ScreenStreamOptions, IDesktopFrameCapturer>? capturerFactory,
        Func<int, int, int, int, int, (IMfVideoEncoder Encoder, int NextCandidateIndex)>? encoderStepFactory)
    {
        _capturerFactory = capturerFactory;
        _encoderStepFactory = encoderStepFactory;
    }

    public bool IsStreaming => _isStreaming;
    public ScreenStreamStats GetStats() => new(
        _isStreaming, _currentOptions.Mode, _currentOptions.TargetHwnd,
        _captureBackend, _encoderBackend, _activeCodec,
        _activeWidth, _activeHeight, Math.Round(_actualFps, 1),
        _currentOptions.BitrateKbps, Volatile.Read(ref _framesSent));

    public event Action<byte[]>? FrameEncoded;
    public event Action<ScreenStreamStats>? StatsUpdated;
    public event Action<string>? LogEmitted;

    public void RequestKeyFrame()
    {
        _forceKeyFrameRequested = true;
        if (!_disposed)
        {
            try { _wakeEvent.Set(); } catch (ObjectDisposedException) { }
        }
    }

    public (bool Success, string Message) Start(ScreenStreamOptions options)
    {
        if (_disposed) return (false, "实景串流服务已释放。");
        Stop();

        var sanitized = new ScreenStreamOptions(
            Mode: options.Mode.Equals("window", StringComparison.OrdinalIgnoreCase) && options.TargetHwnd != 0 ? "window" : "desktop",
            TargetHwnd: options.TargetHwnd,
            TargetFps: Math.Clamp(options.TargetFps, 10, 60),
            MaxWidth: Math.Clamp(options.MaxWidth, 480, 1920) & ~1,
            BitrateKbps: Math.Clamp(options.BitrateKbps, 400, 12000));

        if (sanitized.Mode == "window" && !IsWindow((IntPtr)sanitized.TargetHwnd))
            return (false, "目标隐私窗口已关闭或无效。");

        lock (_gate)
        {
            _currentOptions = sanitized;
            _framesSent = 0;
            _actualFps = 0;
            _forceKeyFrameRequested = true;
            _isStreaming = true;
            _streamCts = new CancellationTokenSource();
            var ct = _streamCts.Token;
            _workerTask = Task.Factory.StartNew(() => RunStreamLoop(sanitized, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        LogEmitted?.Invoke($"[Stream] 启动按需硬件串流 ({sanitized.Mode}, {sanitized.TargetFps}fps, {sanitized.MaxWidth}w, {sanitized.BitrateKbps}kbps)");
        return (true, "实景串流已启动。");
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? worker;
        lock (_gate)
        {
            if (!_isStreaming && _workerTask is null) return;
            _isStreaming = false;
            cts = _streamCts;
            worker = _workerTask;
            _streamCts = null;
            _workerTask = null;
        }
        try { cts?.Cancel(); } catch { }
        try { _wakeEvent.Set(); } catch (ObjectDisposedException) { }
        try { worker?.Wait(1800); } catch { }
        cts?.Dispose();

        // Restore sleep policy & immediately release memory back to < 10 MB idle budget
        try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
        _captureBackend = "idle";
        _encoderBackend = "idle";
        _activeWidth = 0;
        _activeHeight = 0;
        _actualFps = 0;
        StatsUpdated?.Invoke(GetStats());
        try { GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true); GC.WaitForPendingFinalizers(); } catch { }
        ProcessMemoryTrimmer.TrimIdleMemory(force: true);
        LogEmitted?.Invoke("[Stream] 已停止实景串流并释放全部显存/内存。");
    }

    // ==================== Window Enumeration (Privacy Mode) ====================

    public static IReadOnlyList<StreamableWindowInfo> EnumerateStreamableWindows()
    {
        var list = new List<StreamableWindowInfo>();
        var selfPid = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (IsIconic(hwnd)) return true;
            int cloaked = 0;
            DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, ref cloaked, sizeof(int));
            if (cloaked != 0) return true;

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (!GetWindowRect(hwnd, out var rc)) return true;
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            if (w < 160 || h < 100) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == selfPid) return true;
            string procName = "";
            try { using var p = Process.GetProcessById((int)pid); procName = p.ProcessName; } catch { }
            if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)
                || procName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
                return true;

            var lower = (procName + " " + title).ToLowerInvariant();
            bool isAiIde = lower.Contains("antigravity") || lower.Contains("codex") || lower.Contains("chatgpt")
                || lower.Contains("code") || lower.Contains("cursor") || lower.Contains("windowsterminal")
                || lower.Contains("pwsh") || lower.Contains("claude") || lower.Contains("trae");

            list.Add(new StreamableWindowInfo(hwnd.ToInt64(), title, procName, w, h, isAiIde));
            return true;
        }, IntPtr.Zero);

        return list.OrderByDescending(w => w.IsAiIde).ThenBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase).Take(32).ToList();
    }

    // ==================== Main Capture -> Encode -> Packetize Loop ====================

    private void RunStreamLoop(ScreenStreamOptions opts, CancellationToken ct)
    {
        // Prevent display/system sleep while user is actively viewing
        try { SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED); } catch { }

        IDesktopFrameCapturer? capturer = null;
        IMfVideoEncoder? encoder = null;
        byte[]? bgraScaled = null;
        byte[]? nv12Buf = null;

        try
        {
            capturer = _capturerFactory is not null ? _capturerFactory(opts) : CreateCapturer(opts);
            _captureBackend = capturer.BackendName;

            // Grab first frame dimensions to initialize encoder cleanly
            if (!capturer.TryGetSourceSize(out int srcW, out int srcH) || srcW < 16 || srcH < 16)
            {
                srcW = Math.Max(640, GetSystemMetrics(SM_CXSCREEN));
                srcH = Math.Max(360, GetSystemMetrics(SM_CYSCREEN));
            }
            var (encW, encH) = ComputeEvenScaledSize(srcW, srcH, opts.MaxWidth);
            _activeWidth = encW;
            _activeHeight = encH;

            int nextCandidateIdx;
            (encoder, nextCandidateIdx) = CreateEncoderFromCandidate(0, encW, encH, opts.TargetFps, opts.BitrateKbps);
            _encoderBackend = encoder.BackendName;
            _activeCodec = encoder.CodecId;
            LogEmitted?.Invoke($"[Stream] 采集={_captureBackend}, 编码={_encoderBackend} (codec={_activeCodec}, {encW}x{encH})");
            StatsUpdated?.Invoke(GetStats());

            bgraScaled = new byte[encW * encH * 4];
            nv12Buf = encoder.NeedsNv12 ? new byte[encW * encH * 3 / 2] : null;

            var sw = Stopwatch.StartNew();
            var detector = new FrameChangeDetector();
            long frameIntervalTicks = Stopwatch.Frequency / opts.TargetFps;
            long nextFrameTick = sw.ElapsedTicks;
            long statWindowStart = sw.ElapsedMilliseconds;
            int statFrames = 0;
            uint seq = 0;
            int consecutiveEmptyEncodes = 0;
            int pendingKeyFrameRetries = 0;
            int wgcInitialMisses = 0;
            bool hasValidFrame = false;
            bool privacyMode = opts.Mode == "window";

            while (!ct.IsCancellationRequested && _isStreaming)
            {
                if (privacyMode && _capturerFactory is null && !IsWindow((IntPtr)opts.TargetHwnd))
                {
                    LogEmitted?.Invoke("[Stream] 隐私目标窗口已关闭，自动结束串流。");
                    break;
                }

                bool captured = capturer.CaptureBgraFrame(bgraScaled, encW, encH, out bool changed);
                if (!captured)
                {
                    if (!hasValidFrame && privacyMode && capturer is WgcWindowCapturer && ++wgcInitialMisses >= 4)
                    {
                        LogEmitted?.Invoke("[Stream] WGC 首次抓帧超时，立即回退 SingleWindowPrivacyCapturer。");
                        try { capturer.Dispose(); } catch { }
                        capturer = new SingleWindowPrivacyCapturer((IntPtr)opts.TargetHwnd);
                        _captureBackend = capturer.BackendName;
                        StatsUpdated?.Invoke(GetStats());
                    }
                    else
                    {
                        WaitSleepInterruptible(12, ct);
                    }
                    PublishStatsIfWindowElapsed(sw, ref statWindowStart, ref statFrames);
                    continue;
                }

                if (changed) hasValidFrame = true;
                if (!hasValidFrame)
                {
                    PublishStatsIfWindowElapsed(sw, ref statWindowStart, ref statFrames);
                    WaitSleepInterruptible(12, ct);
                    continue;
                }

                bool manualKey = _forceKeyFrameRequested;
                if (manualKey)
                {
                    _forceKeyFrameRequested = false;
                    detector.RequestKeyFrame();
                }

                bool shouldEmit = detector.ShouldEmitFrame(bgraScaled, changed, out bool detectorForced);
                // While async hardware MFT has not emitted frame #1 yet, keep feeding the initial frame.
                if (!shouldEmit && (seq == 0 || pendingKeyFrameRetries > 0))
                    shouldEmit = true;

                // True 0 FPS idle: skip encoding & sending when pixels are unchanged and no keyframe was requested.
                if (!shouldEmit)
                {
                    PublishStatsIfWindowElapsed(sw, ref statWindowStart, ref statFrames);
                    WaitNextFrame(sw, ref nextFrameTick, frameIntervalTicks, idle: true, ct);
                    continue;
                }

                bool forceIdr = manualKey || detectorForced || pendingKeyFrameRetries > 0 || seq == 0 || (seq % (uint)(opts.TargetFps * 2) == 0);
                long tsUs = sw.ElapsedTicks * 1_000_000L / Stopwatch.Frequency;
                byte[]? encoded;
                bool isKeyFrame;

                if (encoder.NeedsNv12 && nv12Buf is not null)
                {
                    ConvertBgraToNv12(bgraScaled, nv12Buf, encW, encH);
                    encoded = encoder.EncodeFrame(nv12Buf, tsUs, forceIdr, out isKeyFrame);
                }
                else
                {
                    encoded = encoder.EncodeFrame(bgraScaled, tsUs, forceIdr, out isKeyFrame);
                }

                if (encoded is { Length: > 0 })
                {
                    consecutiveEmptyEncodes = 0;
                    pendingKeyFrameRetries = 0;
                    byte flags = (byte)((isKeyFrame ? FlagKeyFrame : 0) | (privacyMode ? FlagPrivacyWindow : 0));
                    var packet = PackVideoFrame(flags, encoder.CodecId, (ushort)opts.TargetFps, (ushort)encW, (ushort)encH, ++seq, tsUs, encoded);
                    Interlocked.Increment(ref _framesSent);
                    FrameEncoded?.Invoke(packet);
                    statFrames++;
                }
                else if (seq > 0 && (manualKey || detectorForced || pendingKeyFrameRetries > 0))
                {
                    pendingKeyFrameRetries = pendingKeyFrameRetries < 3 ? pendingKeyFrameRetries + 1 : 0;
                }
                else if (seq == 0 && encoder.CodecId != CodecJpeg && ++consecutiveEmptyEncodes >= 12)
                {
                    // Auto-fallback down the codec ladder (AV1 -> HEVC -> H.264 HW -> H.264 SW -> JPEG)
                    LogEmitted?.Invoke($"[Stream] 编码器 {encoder.BackendName} 连续 {consecutiveEmptyEncodes} 帧未出流，自动切换备选编码器。");
                    try { encoder.Dispose(); } catch { }
                    consecutiveEmptyEncodes = 0;
                    (encoder, nextCandidateIdx) = CreateEncoderFromCandidate(nextCandidateIdx, encW, encH, opts.TargetFps, opts.BitrateKbps);
                    _encoderBackend = encoder.BackendName;
                    _activeCodec = encoder.CodecId;
                    nv12Buf = encoder.NeedsNv12 ? (nv12Buf ?? new byte[encW * encH * 3 / 2]) : null;
                    LogEmitted?.Invoke($"[Stream] 已切换编码器={_encoderBackend} (codec={_activeCodec})");
                    StatsUpdated?.Invoke(GetStats());
                }

                PublishStatsIfWindowElapsed(sw, ref statWindowStart, ref statFrames);
                WaitNextFrame(sw, ref nextFrameTick, frameIntervalTicks, idle: false, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEmitted?.Invoke($"[Stream] 串流异常：{ex.Message}");
        }
        finally
        {
            try { encoder?.Dispose(); } catch { }
            try { capturer?.Dispose(); } catch { }
            bgraScaled = null;
            nv12Buf = null;
            _isStreaming = false;
            try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
        }
    }

    private void PublishStatsIfWindowElapsed(Stopwatch sw, ref long statWindowStart, ref int statFrames)
    {
        long nowMs = sw.ElapsedMilliseconds;
        if (nowMs - statWindowStart >= 1000)
        {
            _actualFps = statFrames * 1000.0 / Math.Max(1, nowMs - statWindowStart);
            statWindowStart = nowMs;
            statFrames = 0;
            StatsUpdated?.Invoke(GetStats());
        }
    }

    private void WaitSleepInterruptible(int ms, CancellationToken ct)
    {
        if (ms <= 0 || ct.IsCancellationRequested || _forceKeyFrameRequested) return;
        try { _wakeEvent.WaitOne(ms); } catch (ObjectDisposedException) { }
    }

    private void WaitNextFrame(Stopwatch sw, ref long nextFrameTick, long intervalTicks, bool idle, CancellationToken ct)
    {
        nextFrameTick += intervalTicks;
        long remainingTicks = nextFrameTick - sw.ElapsedTicks;
        if (remainingTicks <= 0)
        {
            nextFrameTick = sw.ElapsedTicks;
            return;
        }
        int sleepMs = (int)(remainingTicks * 1000 / Stopwatch.Frequency);
        if (idle)
        {
            if (sleepMs > 0 && !_forceKeyFrameRequested && !ct.IsCancellationRequested)
                WaitSleepInterruptible(sleepMs, ct);
            if (_forceKeyFrameRequested)
                nextFrameTick = sw.ElapsedTicks;
            return;
        }
        if (sleepMs > 1 && !_forceKeyFrameRequested && !ct.IsCancellationRequested)
            WaitSleepInterruptible(sleepMs - 1, ct);
        while (sw.ElapsedTicks < nextFrameTick && !_forceKeyFrameRequested && !ct.IsCancellationRequested)
            Thread.SpinWait(40);
    }

    public static byte[] PackVideoFrame(byte flags, byte codec, ushort fps, ushort width, ushort height, uint seq, long tsUs, ReadOnlySpan<byte> payload)
    {
        var pkt = new byte[PacketHeaderSize + payload.Length];
        PacketMagic.CopyTo(pkt, 0);
        pkt[4] = flags;
        pkt[5] = codec;
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(6, 2), fps);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(8, 2), width);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(10, 2), height);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(12, 4), seq);
        BinaryPrimitives.WriteInt64LittleEndian(pkt.AsSpan(16, 8), tsUs);
        payload.CopyTo(pkt.AsSpan(PacketHeaderSize));
        return pkt;
    }

    public static (int Width, int Height) ComputeEvenScaledSize(int srcW, int srcH, int maxWidth)
    {
        double scale = srcW > maxWidth ? (double)maxWidth / srcW : 1.0;
        int w = Math.Max(320, ((int)Math.Round(srcW * scale)) & ~1);
        int h = Math.Max(180, ((int)Math.Round(srcH * scale)) & ~1);
        return (w, h);
    }

    /// <summary>
    /// Fast unsafe BT.601 BGRA -> NV12 converter (zero managed heap allocations).
    /// </summary>
    internal static void ConvertBgraToNv12(byte[] bgra, byte[] nv12, int width, int height)
    {
        int yPlaneSize = width * height;
        fixed (byte* src = bgra)
        fixed (byte* dst = nv12)
        {
            byte* yPtr = dst;
            byte* uvPtr = dst + yPlaneSize;
            int stride = width * 4;
            for (int y = 0; y < height; y++)
            {
                byte* row = src + y * stride;
                byte* yRow = yPtr + y * width;
                bool doUv = (y & 1) == 0;
                byte* uvRow = doUv ? uvPtr + (y >> 1) * width : null;

                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    int b = row[off];
                    int g = row[off + 1];
                    int r = row[off + 2];
                    int yVal = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                    yRow[x] = (byte)(yVal < 0 ? 0 : yVal > 255 ? 255 : yVal);

                    if (doUv && (x & 1) == 0)
                    {
                        int uVal = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                        int vVal = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                        uvRow[x] = (byte)(uVal < 0 ? 0 : uVal > 255 ? 255 : uVal);
                        uvRow[x + 1] = (byte)(vVal < 0 ? 0 : vVal > 255 ? 255 : vVal);
                    }
                }
            }
        }
    }

    private IDesktopFrameCapturer CreateCapturer(ScreenStreamOptions opts)
    {
        if (opts.Mode == "window" && opts.TargetHwnd != 0)
            return CreateWindowCapturer((IntPtr)opts.TargetHwnd, onWgcFallback: reason => LogEmitted?.Invoke($"[Stream] WGC 单窗初始化回退：{reason}"));
        try
        {
            return new DxgiDesktopDuplicationCapturer();
        }
        catch
        {
            return new GdiDesktopFallbackCapturer();
        }
    }

    internal static IDesktopFrameCapturer CreateWindowCapturer(
        IntPtr hwnd,
        Func<IntPtr, IDesktopFrameCapturer?>? tryCreateWgc = null,
        Func<IntPtr, IDesktopFrameCapturer>? createFallback = null,
        Action<string>? onWgcFallback = null)
    {
        try
        {
            IDesktopFrameCapturer? wgc;
            string reason = string.Empty;
            if (tryCreateWgc is not null)
                wgc = tryCreateWgc(hwnd);
            else
                wgc = WgcWindowCapturer.TryCreate(hwnd, out reason);
            if (wgc is not null) return wgc;
            if (!string.IsNullOrWhiteSpace(reason))
                onWgcFallback?.Invoke(reason);
        }
        catch (Exception ex)
        {
            onWgcFallback?.Invoke(ex.Message);
        }

        return createFallback is not null ? createFallback(hwnd) : new SingleWindowPrivacyCapturer(hwnd);
    }

    private (IMfVideoEncoder Encoder, int NextCandidateIndex) CreateEncoderFromCandidate(
        int startIndex, int width, int height, int fps, int bitrateKbps)
    {
        if (_encoderStepFactory is not null)
            return _encoderStepFactory(startIndex, width, height, fps, bitrateKbps);

        return SelectEncoderWithFallback(
            DefaultCodecProbeOrder,
            startIndex,
            spec =>
            {
                try { return MfH264HardwareEncoder.TryCreateForSpec(spec, width, height, fps, bitrateKbps); }
                catch { return null; }
            },
            () => new JpegFallbackEncoder(width, height, quality: 72));
    }

    internal static (IMfVideoEncoder Encoder, int NextCandidateIndex) SelectEncoderWithFallback(
        IReadOnlyList<CodecProbeSpec> candidates,
        int startIndex,
        Func<CodecProbeSpec, IMfVideoEncoder?> tryCreate,
        Func<IMfVideoEncoder> createJpegFallback)
    {
        int start = Math.Max(0, startIndex);
        for (int i = start; i < candidates.Count; i++)
        {
            try
            {
                var enc = tryCreate(candidates[i]);
                if (enc is not null)
                    return (enc, i + 1);
            }
            catch { }
        }
        return (createJpegFallback(), candidates.Count);
    }

    internal static IMfVideoEncoder? TryCreateMediaFoundationEncoder(int width, int height, int fps, int bitrateKbps)
    {
        for (int i = 0; i < DefaultCodecProbeOrder.Count; i++)
        {
            try
            {
                var enc = MfH264HardwareEncoder.TryCreateForSpec(DefaultCodecProbeOrder[i], width, height, fps, bitrateKbps);
                if (enc is not null) return enc;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Exact BGRA frame change detector for 0 FPS idle skipping (with immediate keyframe wakeup).
    /// </summary>
    internal sealed class FrameChangeDetector
    {
        private byte[]? _previous;
        private bool _hasBaseline;
        private bool _keyFramePending;

        public void Reset()
        {
            _hasBaseline = false;
            _keyFramePending = false;
            _previous = null;
        }

        public void RequestKeyFrame() => _keyFramePending = true;

        public bool ShouldEmitFrame(ReadOnlySpan<byte> frameBgra, bool capturerReportedDirty, out bool isForcedKeyFrame)
        {
            isForcedKeyFrame = _keyFramePending;
            if (!_hasBaseline || _previous is null || _previous.Length != frameBgra.Length)
            {
                _previous = frameBgra.ToArray();
                _hasBaseline = true;
                _keyFramePending = false;
                isForcedKeyFrame = true;
                return true;
            }

            if (_keyFramePending)
            {
                _keyFramePending = false;
                if (capturerReportedDirty)
                    frameBgra.CopyTo(_previous);
                return true;
            }

            if (!capturerReportedDirty)
                return false;

            if (frameBgra.SequenceEqual(_previous))
                return false;

            frameBgra.CopyTo(_previous);
            return true;
        }
    }

    // ==================== Win32 Input Injection (Mouse / Keyboard / Unicode) ====================

    public bool InjectMouse(string action, double normX, double normY, string button = "left", int wheelDelta = 0)
    {
        var (absX, absY, ok) = MapNormalizedPointToVirtualDesktop(normX, normY);
        if (!ok) return false;

        if (_currentOptions.Mode == "window" && _currentOptions.TargetHwnd != 0 && action is "down" or "click" or "dblclick")
        {
            try { SetForegroundWindow((IntPtr)_currentOptions.TargetHwnd); } catch { }
        }

        var inputs = new List<INPUT>(4);
        const uint moveFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;

        if (action == "move")
        {
            inputs.Add(MakeMouseInput(absX, absY, 0, moveFlags));
        }
        else if (action == "wheel")
        {
            inputs.Add(MakeMouseInput(absX, absY, 0, moveFlags));
            inputs.Add(MakeMouseInput(0, 0, (uint)wheelDelta, MOUSEEVENTF_WHEEL));
        }
        else
        {
            var (downF, upF) = button.ToLowerInvariant() switch
            {
                "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
                "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
                _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
            };
            inputs.Add(MakeMouseInput(absX, absY, 0, moveFlags));
            if (action is "down" or "click" or "dblclick") inputs.Add(MakeMouseInput(absX, absY, 0, downF));
            if (action is "up" or "click" or "dblclick") inputs.Add(MakeMouseInput(absX, absY, 0, upF));
            if (action == "dblclick")
            {
                inputs.Add(MakeMouseInput(absX, absY, 0, downF));
                inputs.Add(MakeMouseInput(absX, absY, 0, upF));
            }
        }

        var arr = inputs.ToArray();
        return SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>()) > 0;
    }

    public bool InjectKey(ushort vk, bool ctrl = false, bool alt = false, bool shift = false, bool win = false)
    {
        if (_currentOptions.Mode == "window" && _currentOptions.TargetHwnd != 0)
            try { SetForegroundWindow((IntPtr)_currentOptions.TargetHwnd); } catch { }

        var inputs = new List<INPUT>(10);
        if (ctrl) inputs.Add(MakeKeyInput(0x11, false));
        if (alt) inputs.Add(MakeKeyInput(0x12, false));
        if (shift) inputs.Add(MakeKeyInput(0x10, false));
        if (win) inputs.Add(MakeKeyInput(0x5B, false));
        inputs.Add(MakeKeyInput(vk, false));
        inputs.Add(MakeKeyInput(vk, true));
        if (win) inputs.Add(MakeKeyInput(0x5B, true));
        if (shift) inputs.Add(MakeKeyInput(0x10, true));
        if (alt) inputs.Add(MakeKeyInput(0x12, true));
        if (ctrl) inputs.Add(MakeKeyInput(0x11, true));

        var arr = inputs.ToArray();
        return SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>()) > 0;
    }

    public bool InjectUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (_currentOptions.Mode == "window" && _currentOptions.TargetHwnd != 0)
            try { SetForegroundWindow((IntPtr)_currentOptions.TargetHwnd); } catch { }

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                inputs.Add(MakeKeyInput(0x0D, false));
                inputs.Add(MakeKeyInput(0x0D, true));
                continue;
            }
            inputs.Add(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE } } });
            inputs.Add(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } });
        }
        if (inputs.Count == 0) return false;
        var arr = inputs.ToArray();
        return SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>()) > 0;
    }

    private (int AbsX, int AbsY, bool Ok) MapNormalizedPointToVirtualDesktop(double nx, double ny)
    {
        nx = Math.Clamp(nx, 0.0, 1.0);
        ny = Math.Clamp(ny, 0.0, 1.0);
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        double px, py;
        if (_currentOptions.Mode == "window" && _currentOptions.TargetHwnd != 0 && GetWindowRect((IntPtr)_currentOptions.TargetHwnd, out var rc))
        {
            px = rc.Left + nx * Math.Max(1, rc.Right - rc.Left - 1);
            py = rc.Top + ny * Math.Max(1, rc.Bottom - rc.Top - 1);
        }
        else
        {
            int pw = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
            int ph = Math.Max(1, GetSystemMetrics(SM_CYSCREEN));
            px = nx * (pw - 1);
            py = ny * (ph - 1);
        }

        int absX = (int)Math.Round(((px - vx) * 65535.0) / Math.Max(1, vw - 1));
        int absY = (int)Math.Round(((py - vy) * 65535.0) / Math.Max(1, vh - 1));
        return (Math.Clamp(absX, 0, 65535), Math.Clamp(absY, 0, 65535), true);
    }

    private static INPUT MakeMouseInput(int dx, int dy, uint mouseData, uint flags) =>
        new() { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = mouseData, dwFlags = flags } } };

    private static INPUT MakeKeyInput(ushort vk, bool keyUp) =>
        new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = keyUp ? KEYEVENTF_KEYUP : 0u } } };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _wakeEvent.Dispose(); } catch { }
    }

    // ==================== Capturers: DXGI Desktop Duplication / WGC & Single-Window Privacy / GDI Fallback ====================

    internal interface IDesktopFrameCapturer : IDisposable
    {
        string BackendName { get; }
        bool TryGetSourceSize(out int width, out int height);
        bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed);
    }

    /// <summary>
    /// True zero-NuGet Windows DXGI Desktop Duplication (D3D11 + IDXGIOutput1::DuplicateOutput).
    /// </summary>
    private sealed class DxgiDesktopDuplicationCapturer : IDesktopFrameCapturer
    {
        private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
        private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        private IntPtr _device;
        private IntPtr _context;
        private IntPtr _dupl;
        private IntPtr _stagingTex;
        private readonly int _srcW;
        private readonly int _srcH;
        private bool _hasFirstFrame;
        private bool _disposed;

        public string BackendName => "DXGI Desktop Duplication (GPU)";

        public DxgiDesktopDuplicationCapturer(Rectangle? targetBounds = null)
        {
            var bounds = targetBounds
                ?? Screen.PrimaryScreen?.Bounds
                ?? new Rectangle(0, 0, Math.Max(1, GetSystemMetrics(0)), Math.Max(1, GetSystemMetrics(1)));

            IntPtr adapter = IntPtr.Zero, output1 = IntPtr.Zero;
            try
            {
                if (!True3D.DxgiAdapterSelector.TryOpenCaptureOutput(bounds, out adapter, out output1, out _)
                    || adapter == IntPtr.Zero
                    || output1 == IntPtr.Zero)
                {
                    throw new COMException("No matching DXGI capture output for target screen bounds");
                }

                uint[] levels = [0xb100, 0xb000, 0xa100, 0xa000];
                int hr;
                fixed (uint* pLevels = levels)
                {
                    // D3D11 spec: DriverType MUST be D3D_DRIVER_TYPE_UNKNOWN (0) when passing non-null pAdapter.
                    hr = D3D11CreateDevice(adapter, 0 /*UNKNOWN*/, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/,
                        pLevels, (uint)levels.Length, 7 /*SDK_VERSION*/, out _device, out _, out _context);
                }
                if (hr < 0 || _device == IntPtr.Zero) throw new COMException("D3D11CreateDevice on capture adapter failed", hr);

                // IDXGIOutput1::DuplicateOutput (vtable index 22)
                IntPtr duplTmp = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(void***)output1)[22])(output1, _device, &duplTmp);
                _dupl = duplTmp;
                if (hr < 0 || _dupl == IntPtr.Zero) throw new COMException("DuplicateOutput", hr);

                // IDXGIOutputDuplication::GetDesc (vtable index 7)
                DXGI_OUTDUPL_DESC desc;
                ((delegate* unmanaged[Stdcall]<IntPtr, DXGI_OUTDUPL_DESC*, void>)(*(void***)_dupl)[7])(_dupl, &desc);
                _srcW = (int)desc.ModeDesc.Width;
                _srcH = (int)desc.ModeDesc.Height;
                if (_srcW <= 0 || _srcH <= 0) throw new InvalidOperationException("Invalid DXGI output size");

                var texDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)_srcW,
                    Height = (uint)_srcH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
                    SampleDescCount = 1,
                    SampleDescQuality = 0,
                    Usage = 3, // D3D11_USAGE_STAGING
                    BindFlags = 0,
                    CPUAccessFlags = 0x20000, // D3D11_CPU_ACCESS_READ
                    MiscFlags = 0
                };
                // ID3D11Device::CreateTexture2D (vtable index 5)
                IntPtr texTmp = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)(*(void***)_device)[5])(_device, &texDesc, IntPtr.Zero, &texTmp);
                _stagingTex = texTmp;
                if (hr < 0 || _stagingTex == IntPtr.Zero) throw new COMException("CreateTexture2D staging", hr);
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                ComRelease(output1);
                ComRelease(adapter);
            }
        }

        public bool TryGetSourceSize(out int width, out int height) { width = _srcW; height = _srcH; return true; }

        public bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed)
        {
            changed = false;
            if (_disposed || _dupl == IntPtr.Zero) return false;

            DXGI_OUTDUPL_FRAME_INFO frameInfo;
            IntPtr desktopRes = IntPtr.Zero;
            // IDXGIOutputDuplication::AcquireNextFrame (vtable index 8)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, IntPtr*, int>)(*(void***)_dupl)[8])(_dupl, _hasFirstFrame ? 16u : 40u, &frameInfo, &desktopRes);
            if (hr == unchecked((int)0x887A0027)) // DXGI_ERROR_WAIT_TIMEOUT -> desktop unchanged
            {
                if (!_hasFirstFrame)
                {
                    // Static desktop at stream start: capture one initial GDI snapshot so frame #0 is immediately visible
                    using var gdiInit = new GdiDesktopFallbackCapturer();
                    if (gdiInit.CaptureBgraFrame(dstBgra, dstW, dstH, out _))
                    {
                        _hasFirstFrame = true;
                        changed = true;
                    }
                }
                return true;
            }
            if (hr < 0) return false;

            IntPtr frameTex = IntPtr.Zero;
            try
            {
                // Skip GPU->CPU readback when DXGI woke without a desktop image present (e.g. cursor-only event)
                if (_hasFirstFrame && frameInfo.LastPresentTime == 0 && frameInfo.AccumulatedFrames == 0 && frameInfo.TotalMetadataBufferSize == 0)
                    return true;
                _hasFirstFrame = true;
                changed = true;
                if (ComQueryInterface(desktopRes, IID_ID3D11Texture2D, out frameTex) < 0) return false;
                // ID3D11DeviceContext::CopyResource (vtable index 47)
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)(*(void***)_context)[47])(_context, _stagingTex, frameTex);

                D3D11_MAPPED_SUBRESOURCE mapped;
                // ID3D11DeviceContext::Map (vtable index 14)
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)(*(void***)_context)[14])(_context, _stagingTex, 0, 1 /*READ*/, 0, &mapped) < 0)
                    return false;
                try
                {
                    ScaleBgraNearestOrBox((byte*)mapped.pData, (int)mapped.RowPitch, _srcW, _srcH, dstBgra, dstW, dstH);
                }
                finally
                {
                    // ID3D11DeviceContext::Unmap (vtable index 15)
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)(*(void***)_context)[15])(_context, _stagingTex, 0);
                }
                return true;
            }
            finally
            {
                ComRelease(frameTex);
                ComRelease(desktopRes);
                // IDXGIOutputDuplication::ReleaseFrame (vtable index 14)
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)_dupl)[14])(_dupl);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ComRelease(_stagingTex); _stagingTex = IntPtr.Zero;
            ComRelease(_dupl); _dupl = IntPtr.Zero;
            ComRelease(_context); _context = IntPtr.Zero;
            ComRelease(_device); _device = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Single-window privacy capturer via DWM PrintWindow(PW_RENDERFULLCONTENT).
    /// Strictly isolates target window pixels so unrelated desktop windows/chats/passwords are never leaked.
    /// </summary>
    internal sealed class SingleWindowPrivacyCapturer : IDesktopFrameCapturer
    {
        private readonly IntPtr _hwnd;
        private IntPtr _memDc;
        private IntPtr _dib;
        private IntPtr _oldBmp;
        private IntPtr _bits;
        private int _bufW, _bufH;
        private bool _disposed;

        public SingleWindowPrivacyCapturer(IntPtr hwnd) => _hwnd = hwnd;
        public string BackendName => "Privacy Single-Window (DWM PrintWindow)";

        public bool TryGetSourceSize(out int width, out int height)
        {
            if (GetWindowRect(_hwnd, out var rc))
            {
                width = Math.Max(160, rc.Right - rc.Left);
                height = Math.Max(100, rc.Bottom - rc.Top);
                return true;
            }
            width = 1280; height = 720;
            return false;
        }

        public bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed)
        {
            changed = true;
            if (_disposed || !IsWindow(_hwnd) || !GetWindowRect(_hwnd, out var rc)) return false;
            int w = Math.Max(16, rc.Right - rc.Left);
            int h = Math.Max(16, rc.Bottom - rc.Top);
            EnsureDib(w, h);
            if (_memDc == IntPtr.Zero || _bits == IntPtr.Zero) return false;

            // Clear to dark privacy background before rendering window
            new Span<byte>((void*)_bits, w * h * 4).Clear();
            PrintWindow(_hwnd, _memDc, PW_RENDERFULLCONTENT);
            ScaleBgraNearestOrBox((byte*)_bits, w * 4, w, h, dstBgra, dstW, dstH);
            return true;
        }

        private void EnsureDib(int w, int h)
        {
            if (_bufW == w && _bufH == h && _dib != IntPtr.Zero) return;
            ReleaseGdi();
            var screenDc = GetDC(IntPtr.Zero);
            _memDc = CreateCompatibleDC(screenDc);
            ReleaseDC(IntPtr.Zero, screenDc);

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down BGRA
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            _dib = CreateDIBSection(_memDc, ref bmi, 0, out _bits, IntPtr.Zero, 0);
            _oldBmp = SelectObject(_memDc, _dib);
            _bufW = w;
            _bufH = h;
        }

        private void ReleaseGdi()
        {
            if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
            if (_dib != IntPtr.Zero) { DeleteObject(_dib); _dib = IntPtr.Zero; }
            if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            _oldBmp = IntPtr.Zero;
            _bits = IntPtr.Zero;
            _bufW = _bufH = 0;
        }

        public void Dispose() { _disposed = true; ReleaseGdi(); }
    }

    private sealed class GdiDesktopFallbackCapturer : IDesktopFrameCapturer
    {
        private IntPtr _memDc, _dib, _oldBmp, _bits;
        private int _srcW, _srcH;

        public string BackendName => "GDI Desktop Fallback";
        public GdiDesktopFallbackCapturer()
        {
            _srcW = Math.Max(640, GetSystemMetrics(SM_CXSCREEN));
            _srcH = Math.Max(360, GetSystemMetrics(SM_CYSCREEN));
            var sdc = GetDC(IntPtr.Zero);
            _memDc = CreateCompatibleDC(sdc);
            var bmi = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = _srcW, biHeight = -_srcH, biPlanes = 1, biBitCount = 32 };
            _dib = CreateDIBSection(_memDc, ref bmi, 0, out _bits, IntPtr.Zero, 0);
            _oldBmp = SelectObject(_memDc, _dib);
            ReleaseDC(IntPtr.Zero, sdc);
        }

        public bool TryGetSourceSize(out int width, out int height) { width = _srcW; height = _srcH; return true; }

        public bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed)
        {
            changed = true;
            if (_bits == IntPtr.Zero) return false;
            var sdc = GetDC(IntPtr.Zero);
            BitBlt(_memDc, 0, 0, _srcW, _srcH, sdc, 0, 0, 0x00CC0020 /*SRCCOPY*/);
            ReleaseDC(IntPtr.Zero, sdc);
            ScaleBgraNearestOrBox((byte*)_bits, _srcW * 4, _srcW, _srcH, dstBgra, dstW, dstH);
            return true;
        }

        public void Dispose()
        {
            if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
            if (_dib != IntPtr.Zero) DeleteObject(_dib);
            if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
            _dib = _memDc = _oldBmp = _bits = IntPtr.Zero;
        }
    }

    internal static void ScaleBgraNearestOrBox(byte* src, int srcPitch, int srcW, int srcH, byte[] dstBgra, int dstW, int dstH)
    {
        fixed (byte* dst = dstBgra)
        {
            if (srcW == dstW && srcH == dstH)
            {
                int rowBytes = dstW * 4;
                for (int y = 0; y < dstH; y++)
                    Buffer.MemoryCopy(src + y * srcPitch, dst + y * rowBytes, rowBytes, rowBytes);
                return;
            }
            for (int y = 0; y < dstH; y++)
            {
                int sy = (int)((long)y * srcH / dstH);
                uint* sRow = (uint*)(src + sy * srcPitch);
                uint* dRow = (uint*)(dst + y * dstW * 4);
                for (int x = 0; x < dstW; x++)
                    dRow[x] = sRow[(int)((long)x * srcW / dstW)];
            }
        }
    }

    // ==================== Hardware H.264 Encoder (Windows Media Foundation MFT: NVENC/QSV/AMF + MS Fallback) ====================

    internal interface IMfVideoEncoder : IDisposable
    {
        string BackendName { get; }
        byte CodecId { get; }
        bool NeedsNv12 { get; }
        byte[]? EncodeFrame(byte[] inputFrame, long timestampUs, bool forceKeyFrame, out bool isKeyFrame);
    }

    internal sealed class MfH264HardwareEncoder : IMfVideoEncoder
    {
        private static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
        private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71");
        private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
        private static readonly Guid MF_TRANSFORM_ASYNC = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
        private static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
        private static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
        private static readonly Guid MFSampleExtension_CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
        private static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
        private static readonly Guid IID_IMFMediaEventGenerator = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
        private static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
        private static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
        private static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
        private static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");

        private const uint MFT_ENUM_FLAG_SYNCMFT = 0x01;
        private const uint MFT_ENUM_FLAG_ASYNCMFT = 0x02;
        private const uint MFT_ENUM_FLAG_HARDWARE = 0x04;
        private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x40;
        private const uint MFT_MESSAGE_COMMAND_FLUSH = 0x00000000;
        private const uint MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
        private const uint MFT_MESSAGE_NOTIFY_END_OF_STREAM = 0x10000002;
        private const uint MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;
        private const uint MF_EVENT_FLAG_NO_WAIT = 0x00000001;
        private const uint METransformNeedInput = 601;
        private const uint METransformHaveOutput = 602;

        private IntPtr _mft;
        private IntPtr _eventGen;
        private IntPtr _codecApi;
        private bool _isAsync;
        private int _pendingNeedInput;
        private bool _mfStarted;
        private readonly int _width, _height, _fps;
        private readonly long _frameDurationHns;
        private bool _disposed;

        public string BackendName { get; }
        public byte CodecId { get; }
        public bool NeedsNv12 => true;

        private MfH264HardwareEncoder(IntPtr mft, IntPtr eventGen, IntPtr codecApi, bool isAsync, byte codecId, string name, int w, int h, int fps)
        {
            _mft = mft; _eventGen = eventGen; _codecApi = codecApi; _isAsync = isAsync;
            CodecId = codecId; BackendName = name; _width = w; _height = h; _fps = fps;
            _frameDurationHns = 10_000_000L / Math.Max(1, fps);
            _mfStarted = true;
        }

        public static MfH264HardwareEncoder? TryCreate(int width, int height, int fps, int bitrateKbps, bool softwareOnly = false)
        {
            CodecProbeSpec[] specs = softwareOnly
                ? [new(CodecH264, MFVideoFormat_H264, "H.264", HardwareOnly: false, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER, 66u)]
                : [
                    new(CodecH264, MFVideoFormat_H264, "H.264", HardwareOnly: true, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER, 66u),
                    new(CodecH264, MFVideoFormat_H264, "H.264", HardwareOnly: false, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER, 66u)
                ];
            foreach (var spec in specs)
            {
                var enc = TryCreateForSpec(spec, width, height, fps, bitrateKbps);
                if (enc is not null) return enc;
            }
            return null;
        }

        public static MfH264HardwareEncoder? TryCreateForSpec(CodecProbeSpec spec, int width, int height, int fps, int bitrateKbps)
        {
            if (MFStartup(0x00020070, 1 /*MFSTARTUP_LITE*/) < 0) return null;
            bool started = true;

            try
            {
                var inputInfo = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = MFVideoFormat_NV12 };
                var outputInfo = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = spec.OutputSubtype };
                IntPtr* activates = null;
                uint count = 0;
                if (MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, spec.EnumFlags, &inputInfo, &outputInfo, &activates, &count) < 0 || count == 0 || activates == null)
                    return null;

                try
                {
                    for (uint i = 0; i < count; i++)
                    {
                        var act = activates[i];
                        var name = FormatBackendName(ReadFriendlyName(act), spec);
                        // IMFActivate::ActivateObject (vtable index 33)
                        IntPtr mftObj = IntPtr.Zero;
                        var iid = IID_IMFTransform;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)act)[33])(act, &iid, &mftObj) < 0 || mftObj == IntPtr.Zero)
                            continue;

                        var enc = TryConfigureMft(mftObj, spec, name, width, height, fps, bitrateKbps);
                        if (enc is not null)
                        {
                            started = false; // ownership transferred
                            return enc;
                        }
                        ComRelease(mftObj);
                    }
                }
                finally
                {
                    for (uint i = 0; i < count; i++) ComRelease(activates[i]);
                    CoTaskMemFree((IntPtr)activates);
                }
                return null;
            }
            finally
            {
                if (started) MFShutdown();
            }
        }

        internal static string FormatBackendName(string? friendlyName, CodecProbeSpec spec)
        {
            if (string.IsNullOrWhiteSpace(friendlyName))
                return spec.HardwareOnly ? $"Media Foundation HW {spec.CodecLabel}" : $"Media Foundation {spec.CodecLabel}";
            var trimmed = friendlyName.Trim();
            bool hasTag = trimmed.Contains(spec.CodecLabel, StringComparison.OrdinalIgnoreCase)
                || (spec.CodecId == CodecH264 && trimmed.Contains("H264", StringComparison.OrdinalIgnoreCase))
                || (spec.CodecId == CodecHevc && trimmed.Contains("H.265", StringComparison.OrdinalIgnoreCase));
            return hasTag ? trimmed : $"{trimmed} ({spec.CodecLabel})";
        }

        private static MfH264HardwareEncoder? TryConfigureMft(IntPtr mft, CodecProbeSpec spec, string name, int w, int h, int fps, int bitrateKbps)
        {
            IntPtr attrs = IntPtr.Zero, outType = IntPtr.Zero, inType = IntPtr.Zero, eventGen = IntPtr.Zero, codecApi = IntPtr.Zero;
            try
            {
                // IMFTransform::GetAttributes (vtable index 8)
                bool isAsync = false;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)mft)[8])(mft, &attrs) >= 0 && attrs != IntPtr.Zero)
                {
                    uint asyncVal = 0;
                    var asyncGuid = MF_TRANSFORM_ASYNC;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)(*(void***)attrs)[7])(attrs, &asyncGuid, &asyncVal) >= 0 && asyncVal != 0)
                    {
                        isAsync = true;
                        var unlockGuid = MF_TRANSFORM_ASYNC_UNLOCK;
                        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)(*(void***)attrs)[21])(attrs, &unlockGuid, 1);
                    }
                }

                if (isAsync && ComQueryInterface(mft, IID_IMFMediaEventGenerator, out eventGen) < 0)
                    return null;

                // Optional low-latency ICodecAPI config
                if (ComQueryInterface(mft, IID_ICodecAPI, out codecApi) >= 0 && codecApi != IntPtr.Zero)
                {
                    SetCodecApiBool(codecApi, CODECAPI_AVLowLatencyMode, true);
                    SetCodecApiUInt32(codecApi, CODECAPI_AVEncMPVGOPSize, (uint)Math.Max(15, fps * 2));
                }

                // Configure Output Media Type (AV1 / HEVC / H.264)
                if (MFCreateMediaType(out outType) < 0) return null;
                SetAttrGuid(outType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                SetAttrGuid(outType, MF_MT_SUBTYPE, spec.OutputSubtype);
                SetAttrUInt32(outType, MF_MT_AVG_BITRATE, (uint)(bitrateKbps * 1000));
                SetAttrUInt32(outType, MF_MT_INTERLACE_MODE, 2 /*Progressive*/);
                SetAttrUInt64(outType, MF_MT_FRAME_SIZE, ((ulong)(uint)w << 32) | (uint)h);
                SetAttrUInt64(outType, MF_MT_FRAME_RATE, ((ulong)(uint)fps << 32) | 1u);
                SetAttrUInt64(outType, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1UL);
                if (spec.Mpeg2Profile is { } profile)
                    SetAttrUInt32(outType, MF_MT_MPEG2_PROFILE, profile);

                // IMFTransform::SetOutputType (vtable index 16)
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)(*(void***)mft)[16])(mft, 0, outType, 0) < 0)
                {
                    if (spec.CodecId == CodecHevc && spec.Mpeg2Profile is null)
                    {
                        SetAttrUInt32(outType, MF_MT_MPEG2_PROFILE, 1u /*eAVEncH265VProfile_Main_420_8*/);
                        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)(*(void***)mft)[16])(mft, 0, outType, 0) < 0)
                            return null;
                    }
                    else
                    {
                        return null;
                    }
                }

                // Configure Input Media Type (NV12)
                if (MFCreateMediaType(out inType) < 0) return null;
                SetAttrGuid(inType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                SetAttrGuid(inType, MF_MT_SUBTYPE, MFVideoFormat_NV12);
                SetAttrUInt32(inType, MF_MT_INTERLACE_MODE, 2);
                SetAttrUInt64(inType, MF_MT_FRAME_SIZE, ((ulong)(uint)w << 32) | (uint)h);
                SetAttrUInt64(inType, MF_MT_FRAME_RATE, ((ulong)(uint)fps << 32) | 1u);
                SetAttrUInt64(inType, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1UL);

                // IMFTransform::SetInputType (vtable index 15)
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)(*(void***)mft)[15])(mft, 0, inType, 0) < 0)
                    return null;

                // IMFTransform::ProcessMessage (vtable index 23)
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)(*(void***)mft)[23])(mft, MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)(*(void***)mft)[23])(mft, MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);

                var created = new MfH264HardwareEncoder(mft, eventGen, codecApi, isAsync, spec.CodecId, name, w, h, fps);
                eventGen = IntPtr.Zero;
                codecApi = IntPtr.Zero;
                return created;
            }
            catch
            {
                return null;
            }
            finally
            {
                ComRelease(codecApi);
                ComRelease(eventGen);
                ComRelease(inType);
                ComRelease(outType);
                ComRelease(attrs);
            }
        }

        public byte[]? EncodeFrame(byte[] nv12Frame, long timestampUs, bool forceKeyFrame, out bool isKeyFrame)
        {
            isKeyFrame = false;
            if (_disposed || _mft == IntPtr.Zero) return null;

            if (forceKeyFrame && _codecApi != IntPtr.Zero)
                SetCodecApiUInt32(_codecApi, CODECAPI_AVEncVideoForceKeyFrame, 1);

            if (_isAsync)
                return EncodeAsyncMft(nv12Frame, timestampUs, out isKeyFrame);

            return EncodeSyncMft(nv12Frame, timestampUs, out isKeyFrame);
        }

        private byte[]? EncodeSyncMft(byte[] nv12Frame, long timestampUs, out bool isKeyFrame)
        {
            isKeyFrame = false;
            IntPtr inSample = CreateInputSample(nv12Frame, timestampUs);
            if (inSample == IntPtr.Zero) return null;
            try
            {
                // IMFTransform::ProcessInput (vtable index 24)
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)(*(void***)_mft)[24])(_mft, 0, inSample, 0);
                if (hr < 0 && hr != unchecked((int)0xC00D36B5) /*MF_E_NOTACCEPTING*/) return null;
                return DrainOneOutputSample(out isKeyFrame);
            }
            finally { ComRelease(inSample); }
        }

        private byte[]? EncodeAsyncMft(byte[] nv12Frame, long timestampUs, out bool isKeyFrame)
        {
            isKeyFrame = false;
            byte[]? output = null;
            bool inputFed = false;

            // Non-blocking event pump (never calls blocking GetEvent(0), preserves every METransformNeedInput token)
            void PollPendingEvents(ref byte[]? outBuf, ref bool key)
            {
                for (int k = 0; k < 16; k++)
                {
                    IntPtr ev = IntPtr.Zero;
                    // IMFMediaEventGenerator::GetEvent(MF_EVENT_FLAG_NO_WAIT) (vtable index 3)
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)_eventGen)[3])(_eventGen, MF_EVENT_FLAG_NO_WAIT, &ev);
                    if (hr < 0 || ev == IntPtr.Zero) break;
                    try
                    {
                        uint evType = 0;
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(void***)ev)[33])(ev, &evType);
                        if (evType == METransformNeedInput)
                            _pendingNeedInput++;
                        else if (evType == METransformHaveOutput)
                        {
                            var drained = DrainOneOutputSample(out bool kf);
                            if (drained is { Length: > 0 })
                            {
                                outBuf = drained;
                                key |= kf;
                            }
                        }
                    }
                    finally { ComRelease(ev); }
                }
            }

            PollPendingEvents(ref output, ref isKeyFrame);

            // Wait briefly for an input slot if queue is currently empty
            for (int wait = 0; _pendingNeedInput == 0 && output is null && wait < 20; wait++)
            {
                Thread.Sleep(1);
                PollPendingEvents(ref output, ref isKeyFrame);
            }

            if (_pendingNeedInput > 0)
            {
                IntPtr inSample = CreateInputSample(nv12Frame, timestampUs);
                if (inSample != IntPtr.Zero)
                {
                    try
                    {
                        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)(*(void***)_mft)[24])(_mft, 0, inSample, 0);
                        if (hr >= 0)
                        {
                            _pendingNeedInput--;
                            inputFed = true;
                        }
                    }
                    finally { ComRelease(inSample); }
                }
            }

            if (output is null && inputFed)
            {
                for (int wait = 0; output is null && wait < 12; wait++)
                {
                    PollPendingEvents(ref output, ref isKeyFrame);
                    if (output is not null) break;
                    Thread.Sleep(1);
                }
            }

            return output;
        }

        private IntPtr CreateInputSample(byte[] nv12Frame, long timestampUs)
        {
            if (MFCreateSample(out var sample) < 0) return IntPtr.Zero;
            if (MFCreateMemoryBuffer((uint)nv12Frame.Length, out var buf) < 0) { ComRelease(sample); return IntPtr.Zero; }
            try
            {
                byte* ptr = null;
                uint maxLen = 0, curLen = 0;
                // IMFMediaBuffer::Lock (vtable index 3)
                if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)(*(void***)buf)[3])(buf, &ptr, &maxLen, &curLen) < 0)
                    return IntPtr.Zero;
                fixed (byte* src = nv12Frame)
                    Buffer.MemoryCopy(src, ptr, maxLen, nv12Frame.Length);
                // Unlock (4) + SetCurrentLength (6)
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)buf)[4])(buf);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)(*(void***)buf)[6])(buf, (uint)nv12Frame.Length);

                // IMFSample::AddBuffer (vtable index 42) + SetSampleTime (36) + SetSampleDuration (38)
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)sample)[42])(sample, buf);
                ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(void***)sample)[36])(sample, timestampUs * 10L);
                ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(void***)sample)[38])(sample, _frameDurationHns);
                return sample;
            }
            finally { ComRelease(buf); }
        }

        private byte[]? DrainOneOutputSample(out bool isKeyFrame)
        {
            isKeyFrame = false;
            MFT_OUTPUT_STREAM_INFO info;
            // IMFTransform::GetOutputStreamInfo (vtable index 7)
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, MFT_OUTPUT_STREAM_INFO*, int>)(*(void***)_mft)[7])(_mft, 0, &info);
            bool mftProvidesSamples = (info.dwFlags & (0x100 | 0x200)) != 0;

            IntPtr preAllocSample = IntPtr.Zero;
            if (!mftProvidesSamples)
            {
                uint bufSize = Math.Max(info.cbSize, (uint)(_width * _height));
                if (MFCreateSample(out preAllocSample) < 0) return null;
                if (MFCreateMemoryBuffer(bufSize, out var ob) >= 0)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)preAllocSample)[42])(preAllocSample, ob);
                    ComRelease(ob);
                }
            }

            var outData = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = 0, pSample = preAllocSample, dwStatus = 0, pEvents = IntPtr.Zero };
            uint status = 0;
            // IMFTransform::ProcessOutput (vtable index 25)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, MFT_OUTPUT_DATA_BUFFER*, uint*, int>)(*(void***)_mft)[25])(_mft, 0, 1, &outData, &status);
            ComRelease(outData.pEvents);
            if (hr == unchecked((int)0xC00D6D61)) // MF_E_TRANSFORM_STREAM_CHANGE
            {
                IntPtr newOutType = IntPtr.Zero;
                // IMFTransform::GetOutputAvailableType (vtable index 14) + SetOutputType (16)
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)(*(void***)_mft)[14])(_mft, 0, 0, &newOutType) >= 0 && newOutType != IntPtr.Zero)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)(*(void***)_mft)[16])(_mft, 0, newOutType, 0);
                    ComRelease(newOutType);
                    outData = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = 0, pSample = preAllocSample, dwStatus = 0, pEvents = IntPtr.Zero };
                    status = 0;
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, MFT_OUTPUT_DATA_BUFFER*, uint*, int>)(*(void***)_mft)[25])(_mft, 0, 1, &outData, &status);
                    ComRelease(outData.pEvents);
                }
            }
            if (hr < 0 || outData.pSample == IntPtr.Zero)
            {
                ComRelease(preAllocSample);
                return null;
            }

            IntPtr sample = outData.pSample;
            IntPtr contiguous = IntPtr.Zero;
            try
            {
                uint cleanPt = 0;
                var cpGuid = MFSampleExtension_CleanPoint;
                if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)(*(void***)sample)[7])(sample, &cpGuid, &cleanPt) >= 0 && cleanPt != 0)
                    isKeyFrame = true;

                // IMFSample::ConvertToContiguousBuffer (vtable index 41)
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(void***)sample)[41])(sample, &contiguous) < 0 || contiguous == IntPtr.Zero)
                    return null;
                byte* ptr = null;
                uint maxLen = 0, curLen = 0;
                if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)(*(void***)contiguous)[3])(contiguous, &ptr, &maxLen, &curLen) < 0 || curLen == 0)
                    return null;
                try
                {
                    var result = new byte[curLen];
                    Marshal.Copy((IntPtr)ptr, result, 0, (int)curLen);
                    if (!isKeyFrame) isKeyFrame = IsEncodedKeyFrame(CodecId, result);
                    return result;
                }
                finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)contiguous)[4])(contiguous); }
            }
            finally
            {
                ComRelease(contiguous);
                ComRelease(sample);
            }
        }

        private static bool IsEncodedKeyFrame(byte codecId, ReadOnlySpan<byte> data) => codecId switch
        {
            CodecH264 => ContainsH264IdrOrSps(data),
            CodecHevc => ContainsHevcKeyOrParamSet(data),
            CodecAv1 => ContainsAv1SequenceHeader(data),
            CodecJpeg => true,
            _ => false
        };

        private static bool ContainsH264IdrOrSps(ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length - 4; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0)
                {
                    int nalIdx = data[i + 2] == 1 ? i + 3 : (data[i + 2] == 0 && data[i + 3] == 1 ? i + 4 : -1);
                    if (nalIdx >= 0 && nalIdx < data.Length)
                    {
                        int nalType = data[nalIdx] & 0x1F;
                        if (nalType is 5 or 7) return true;
                    }
                }
            }
            return false;
        }

        private static bool ContainsHevcKeyOrParamSet(ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length - 4; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0)
                {
                    int nalIdx = data[i + 2] == 1 ? i + 3 : (data[i + 2] == 0 && data[i + 3] == 1 ? i + 4 : -1);
                    if (nalIdx >= 0 && nalIdx < data.Length)
                    {
                        int nalType = (data[nalIdx] >> 1) & 0x3F;
                        if (nalType is 19 or 20 or 21 or 32 or 33) return true;
                    }
                }
            }
            return false;
        }

        private static bool ContainsAv1SequenceHeader(ReadOnlySpan<byte> data)
        {
            int pos = 0;
            while (pos < data.Length)
            {
                byte hdr = data[pos++];
                if ((hdr & 0x80) != 0) break; // obu_forbidden_bit must be 0
                int obuType = (hdr >> 3) & 0x0F;
                if (obuType == 1 /*OBU_SEQUENCE_HEADER*/) return true;
                bool hasExt = (hdr & 0x04) != 0;
                bool hasSize = (hdr & 0x02) != 0;
                if (hasExt)
                {
                    if (pos >= data.Length) break;
                    pos++;
                }
                if (!hasSize) break;
                ulong size = 0;
                int shift = 0;
                bool valid = false;
                while (pos < data.Length && shift <= 56)
                {
                    byte b = data[pos++];
                    size |= (ulong)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0) { valid = true; break; }
                    shift += 7;
                }
                if (!valid || size > (ulong)(data.Length - pos)) break;
                pos += (int)size;
            }
            return false;
        }

        private static string? ReadFriendlyName(IntPtr attrs)
        {
            var g = MFT_FRIENDLY_NAME_Attribute;
            uint len = 0;
            // IMFAttributes::GetStringLength (vtable index 11) + GetString (vtable index 12)
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)(*(void***)attrs)[11])(attrs, &g, &len) < 0 || len == 0 || len > 256)
                return null;
            var chars = new char[len + 1];
            fixed (char* p = chars)
            {
                uint written = 0;
                if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char*, uint, uint*, int>)(*(void***)attrs)[12])(attrs, &g, p, len + 1, &written) >= 0)
                    return new string(p).Trim();
            }
            return null;
        }

        private static void SetAttrGuid(IntPtr attrs, Guid key, Guid val)
            => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)(*(void***)attrs)[24])(attrs, &key, &val);
        private static void SetAttrUInt32(IntPtr attrs, Guid key, uint val)
            => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)(*(void***)attrs)[21])(attrs, &key, val);
        private static void SetAttrUInt64(IntPtr attrs, Guid key, ulong val)
            => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)(*(void***)attrs)[22])(attrs, &key, val);

        private static void SetCodecApiBool(IntPtr codecApi, Guid api, bool val)
        {
            var v = new PROPVARIANT { vt = 11 /*VT_BOOL*/, valShort = (short)(val ? -1 : 0) };
            // ICodecAPI::SetValue (vtable index 9)
            ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT*, int>)(*(void***)codecApi)[9])(codecApi, &api, &v);
        }

        private static void SetCodecApiUInt32(IntPtr codecApi, Guid api, uint val)
        {
            var v = new PROPVARIANT { vt = 19 /*VT_UI4*/, valUInt = val };
            ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT*, int>)(*(void***)codecApi)[9])(codecApi, &api, &v);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_mft != IntPtr.Zero)
            {
                try
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)(*(void***)_mft)[23])(_mft, MFT_MESSAGE_NOTIFY_END_OF_STREAM, IntPtr.Zero);
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)(*(void***)_mft)[23])(_mft, MFT_MESSAGE_COMMAND_FLUSH, IntPtr.Zero);
                }
                catch { }
            }
            ComRelease(_codecApi); _codecApi = IntPtr.Zero;
            ComRelease(_eventGen); _eventGen = IntPtr.Zero;
            ComRelease(_mft); _mft = IntPtr.Zero;
            if (_mfStarted) { _mfStarted = false; try { MFShutdown(); } catch { } }
        }
    }

    private sealed class JpegFallbackEncoder : IMfVideoEncoder
    {
        private readonly int _w, _h;
        private readonly ImageCodecInfo _jpegCodec;
        private readonly EncoderParameters _encParams;
        private readonly MemoryStream _ms = new(128 * 1024);

        public string BackendName => "JPEG Low-Latency Fallback";
        public byte CodecId => CodecJpeg;
        public bool NeedsNv12 => false;

        public JpegFallbackEncoder(int w, int h, long quality)
        {
            _w = w; _h = h;
            _jpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
            _encParams = new EncoderParameters(1);
            _encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        }

        public byte[]? EncodeFrame(byte[] bgra, long timestampUs, bool forceKeyFrame, out bool isKeyFrame)
        {
            isKeyFrame = true;
            _ms.SetLength(0);
            fixed (byte* p = bgra)
            {
                using var bmp = new Bitmap(_w, _h, _w * 4, PixelFormat.Format32bppRgb, (IntPtr)p);
                bmp.Save(_ms, _jpegCodec, _encParams);
            }
            return _ms.ToArray();
        }

        public void Dispose() { _encParams.Dispose(); _ms.Dispose(); }
    }

    // ==================== COM & Win32 Interop Structs & Imports ====================

    internal static int ComQueryInterface(IntPtr unk, Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (unk == IntPtr.Zero) return -1;
        IntPtr tmp = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)unk)[0])(unk, &iid, &tmp);
        result = tmp;
        return hr;
    }

    internal static void ComRelease(IntPtr unk)
    {
        if (unk != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)unk)[2])(unk);
    }

    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const int DWMWA_CLOAKED = 14;
    private const int SM_CXSCREEN = 0, SM_CYSCREEN = 1, SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004,
        MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010, MOUSEEVENTF_MIDDLEDOWN = 0x0020,
        MOUSEEVENTF_MIDDLEUP = 0x0040, MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct DXGI_MODE_DESC { public uint Width, Height, RefreshNum, RefreshDen, Format, ScanlineOrdering, Scaling; }
    [StructLayout(LayoutKind.Sequential)] private struct DXGI_OUTDUPL_DESC { public DXGI_MODE_DESC ModeDesc; public uint Rotation; public int DesktopImageInSystemMemory; }
    [StructLayout(LayoutKind.Sequential)] private struct DXGI_OUTDUPL_POINTER_POS { public int X, Y; public int Visible; }
    [StructLayout(LayoutKind.Sequential)] private struct DXGI_OUTDUPL_FRAME_INFO { public long LastPresentTime, LastMouseUpdateTime; public uint AccumulatedFrames; public int RectsCoalesced, ProtectedContentMaskedOut; public DXGI_OUTDUPL_POINTER_POS PointerPosition; public uint TotalMetadataBufferSize, PointerShapeBufferSize; }
    [StructLayout(LayoutKind.Sequential)] private struct D3D11_TEXTURE2D_DESC { public uint Width, Height, MipLevels, ArraySize, Format, SampleDescCount, SampleDescQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct D3D11_MAPPED_SUBRESOURCE { public IntPtr pData; public uint RowPitch, DepthPitch; }
    [StructLayout(LayoutKind.Sequential)] private struct MFT_REGISTER_TYPE_INFO { public Guid guidMajorType, guidSubtype; }
    [StructLayout(LayoutKind.Sequential)] private struct MFT_OUTPUT_STREAM_INFO { public uint dwFlags, cbSize, cbAlignment; }
    [StructLayout(LayoutKind.Sequential)] private struct MFT_OUTPUT_DATA_BUFFER { public uint dwStreamID; public IntPtr pSample; public uint dwStatus; public IntPtr pEvents; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public short valShort; [FieldOffset(8)] public uint valUInt; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion u; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint esFlags);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr ptr);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr pAdapter, uint DriverType, IntPtr Software, uint Flags, uint* pFeatureLevels, uint FeatureLevels, uint SDKVersion, out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);
    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint dwFlags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFTEnumEx(Guid guidCategory, uint Flags, MFT_REGISTER_TYPE_INFO* pInputType, MFT_REGISTER_TYPE_INFO* pOutputType, IntPtr** pppMFTActivate, uint* pnumMFTActivate);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr ppMFType);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr ppIMFSample);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IntPtr ppBuffer);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);
}
