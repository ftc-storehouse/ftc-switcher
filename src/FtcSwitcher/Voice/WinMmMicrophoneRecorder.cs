using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace FtcSwitcher.Voice;

/// <summary>
/// Represents a Windows audio capture endpoint discovered via WinMM (<c>winmm.dll</c>).
/// </summary>
internal readonly record struct MicrophoneDeviceInfo(uint DeviceId, string DisplayName, bool IsSystemDefault)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Captured in-memory PCM16 WAV payload produced when a Push-To-Talk recording stops.
/// </summary>
internal sealed record MicRecordingResult(
    byte[] WavBytes,
    double DurationSec,
    float PeakLevel,
    bool HasAudio,
    bool ReachedMaxDuration = false);

/// <summary>
/// Abstraction for an active low-level microphone capture handle (real WinMM or deterministic test fake).
/// </summary>
internal interface IMicrophoneCaptureSession : IDisposable
{
    bool IsOpen { get; }
    void Close();
}

/// <summary>
/// Low-level microphone transport abstraction so tests can exercise 30s auto-close and cancel races
/// using fake devices without ever opening a real system microphone.
/// </summary>
internal interface IMicrophoneCaptureTransport
{
    IReadOnlyList<MicrophoneDeviceInfo> ListInputDevices();
    bool HasAnyMicrophone();

    /// <summary>
    /// Opens the capture session. <paramref name="onPcmChunk"/> returns <c>true</c> to continue capturing,
    /// or <c>false</c> when the max duration cap is reached and hardware must be closed immediately.
    /// </summary>
    bool TryOpen(
        uint deviceId,
        int sampleRateHz,
        short channels,
        short bitsPerSample,
        Func<ReadOnlySpan<byte>, bool> onPcmChunk,
        Action onHardwareClosedAtLimit,
        out IMicrophoneCaptureSession? session,
        out string? error);
}

/// <summary>
/// Zero-dependency Windows microphone recorder backed by <c>winmm.dll</c> (<c>CALLBACK_EVENT</c>)
/// or an injected <see cref="IMicrophoneCaptureTransport"/> for deterministic offline tests.
/// Strictly Push-To-Talk / explicit start-stop: the hardware capture handle is only opened during
/// active user recording and is genuinely closed on <see cref="StopAndBuildWav"/>, <see cref="Cancel"/>,
/// reaching <see cref="MaxRecordSeconds"/> (default 30s), or <see cref="Dispose"/>.
/// </summary>
internal sealed class WinMmMicrophoneRecorder : IDisposable
{
    public const uint WaveMapperDeviceId = unchecked((uint)-1);
    public const int DefaultSampleRateHz = 16_000;
    public const short DefaultChannels = 1;
    public const short DefaultBitsPerSample = 16;
    public const int DefaultMaxRecordSeconds = 30;

    private readonly object _gate = new();
    private readonly IMicrophoneCaptureTransport _transport;
    private readonly int _maxPcmBytes;

    private IMicrophoneCaptureSession? _session;
    private MemoryStream? _pcmStream;
    private Action<float>? _onLevel;
    private MicRecordingResult? _autoStoppedResult;
    private volatile bool _recording;
    private volatile bool _maxDurationReached;
    private float _peakLevel;
    private float _lastLevel;
    private long _startedUtcTicks;
    private bool _disposed;

    public WinMmMicrophoneRecorder(
        IMicrophoneCaptureTransport? transport = null,
        int maxRecordSeconds = DefaultMaxRecordSeconds)
    {
        _transport = transport ?? WinMmNativeCaptureTransport.Instance;
        MaxRecordSeconds = Math.Clamp(maxRecordSeconds, 1, 120);
        _maxPcmBytes = DefaultSampleRateHz * (DefaultBitsPerSample / 8) * DefaultChannels * MaxRecordSeconds;
    }

    public int MaxRecordSeconds { get; }
    public int MaxPcmBytes => _maxPcmBytes;
    public bool IsRecording => _recording;
    public bool IsHardwareHandleOpen
    {
        get
        {
            lock (_gate)
            {
                return _session is { IsOpen: true };
            }
        }
    }

    public bool MaxDurationReached => _maxDurationReached;
    public float LastLevel => _lastLevel;
    public float PeakLevel => _peakLevel;

    /// <summary>
    /// Raised after the 30-second cap has genuinely closed the underlying hardware capture handle.
    /// </summary>
    public event Action<MicRecordingResult>? MaxDurationAutoStopped;

    public double ElapsedSeconds
    {
        get
        {
            long start = Interlocked.Read(ref _startedUtcTicks);
            if (!_recording || start <= 0) return 0;
            return Math.Max(0, (DateTime.UtcNow.Ticks - start) / (double)TimeSpan.TicksPerSecond);
        }
    }

    /// <summary>
    /// Enumerates available Windows microphone devices without opening any capture stream.
    /// </summary>
    public static IReadOnlyList<MicrophoneDeviceInfo> ListInputDevices() =>
        WinMmNativeCaptureTransport.Instance.ListInputDevices();

    public IReadOnlyList<MicrophoneDeviceInfo> GetInputDevices() => _transport.ListInputDevices();

    public static bool HasAnyMicrophone() => WinMmNativeCaptureTransport.Instance.HasAnyMicrophone();

    /// <summary>
    /// Opens the selected microphone and begins capturing 16 kHz / 16-bit mono PCM into RAM.
    /// </summary>
    public bool TryStart(uint deviceId, Action<float>? onLevel, out string? error)
    {
        error = null;
        lock (_gate)
        {
            if (_disposed)
            {
                error = "录音器已释放。";
                return false;
            }
            if (_recording)
                return true;

            if (!_transport.HasAnyMicrophone())
            {
                error = "未检测到可用麦克风设备。";
                return false;
            }

            _autoStoppedResult = null;
            _maxDurationReached = false;
            _peakLevel = 0;
            _lastLevel = 0;
            _onLevel = onLevel;
            var pcmStream = new MemoryStream(DefaultSampleRateHz * 2 * 4);
            _pcmStream = pcmStream;

            if (!_transport.TryOpen(
                deviceId,
                DefaultSampleRateHz,
                DefaultChannels,
                DefaultBitsPerSample,
                HandleIncomingPcmChunk,
                HandleHardwareClosedAtLimit,
                out var session,
                out error) || session is null)
            {
                _pcmStream = null;
                _onLevel = null;
                pcmStream.Dispose();
                return false;
            }

            _session = session;
            _recording = true;
            Interlocked.Exchange(ref _startedUtcTicks, DateTime.UtcNow.Ticks);
            return true;
        }
    }

    /// <summary>
    /// Stops recording, immediately closes the microphone handle, and wraps the captured PCM into an in-memory WAV.
    /// </summary>
    public MicRecordingResult StopAndBuildWav()
    {
        lock (_gate)
        {
            if (!_recording && _session is null && _autoStoppedResult is not null)
            {
                var cached = _autoStoppedResult;
                _autoStoppedResult = null;
                return cached;
            }
        }

        byte[] pcmBytes = StopInternal(keepAudio: true, out float peak, out bool reachedLimit);
        return BuildRecordingResult(pcmBytes, peak, reachedLimit);
    }

    /// <summary>
    /// Immediately aborts capture and releases the microphone handle without returning audio (e.g. Meeting Mode S3).
    /// </summary>
    public void Cancel()
    {
        lock (_gate)
        {
            _autoStoppedResult = null;
        }
        _ = StopInternal(keepAudio: false, out _, out _);
    }

    private bool HandleIncomingPcmChunk(ReadOnlySpan<byte> chunk)
    {
        Action<float>? levelCb;
        float rms = 0f;
        bool shouldContinue;

        lock (_gate)
        {
            if (!_recording || _pcmStream is null)
                return false;

            int remaining = _maxPcmBytes - (int)_pcmStream.Length;
            if (remaining <= 0)
            {
                _maxDurationReached = true;
                return false;
            }

            int toWrite = Math.Min(chunk.Length, remaining);
            if (toWrite > 0)
            {
                _pcmStream.Write(chunk.Slice(0, toWrite));
                rms = ComputePcm16Rms(chunk.Slice(0, toWrite));
                _lastLevel = rms;
                if (rms > _peakLevel) _peakLevel = rms;
            }

            levelCb = _onLevel;
            if (_pcmStream.Length >= _maxPcmBytes)
            {
                _maxDurationReached = true;
                shouldContinue = false;
            }
            else
            {
                shouldContinue = true;
            }
        }

        if (levelCb is not null)
        {
            try { levelCb(rms); } catch { }
        }

        return shouldContinue;
    }

    /// <summary>
    /// Invoked by the capture transport right after it has genuinely closed the hardware handle on reaching
    /// <see cref="MaxPcmBytes"/> (30s). Finalizes state cleanly and raises <see cref="MaxDurationAutoStopped"/>.
    /// </summary>
    private void HandleHardwareClosedAtLimit()
    {
        MicRecordingResult? completed = null;
        IMicrophoneCaptureSession? sessionToDispose = null;
        MemoryStream? pcmToDispose = null;

        lock (_gate)
        {
            if (!_recording && _session is null)
                return;

            _recording = false;
            _maxDurationReached = true;
            _lastLevel = 0;
            Interlocked.Exchange(ref _startedUtcTicks, 0);

            sessionToDispose = _session;
            _session = null;
            pcmToDispose = _pcmStream;
            _pcmStream = null;
            _onLevel = null;

            byte[] pcmBytes = pcmToDispose is not null ? pcmToDispose.ToArray() : [];
            completed = BuildRecordingResult(pcmBytes, _peakLevel, reachedLimit: true);
            _autoStoppedResult = completed;
        }

        try { sessionToDispose?.Close(); sessionToDispose?.Dispose(); } catch { }
        try { pcmToDispose?.Dispose(); } catch { }

        if (completed is not null)
        {
            try { MaxDurationAutoStopped?.Invoke(completed); } catch { }
        }
    }

    private byte[] StopInternal(bool keepAudio, out float peak, out bool reachedLimit)
    {
        IMicrophoneCaptureSession? session;
        MemoryStream? pcm;

        lock (_gate)
        {
            peak = _peakLevel;
            reachedLimit = _maxDurationReached;
            if (!_recording && _session is null && _pcmStream is null)
                return [];

            _recording = false;
            session = _session;
            pcm = _pcmStream;

            _session = null;
            _pcmStream = null;
            _onLevel = null;
            _lastLevel = 0;
            Interlocked.Exchange(ref _startedUtcTicks, 0);
        }

        try
        {
            session?.Close();
            session?.Dispose();
        }
        catch { }

        byte[] result = [];
        try
        {
            if (keepAudio && pcm is not null)
                result = pcm.ToArray();
        }
        catch { }
        finally
        {
            try { pcm?.Dispose(); } catch { }
        }

        peak = _peakLevel;
        reachedLimit = _maxDurationReached;
        return result;
    }

    private static MicRecordingResult BuildRecordingResult(byte[] pcmBytes, float peak, bool reachedLimit)
    {
        if (pcmBytes.Length < 640) // < 20ms
            return new MicRecordingResult([], 0, peak, HasAudio: false, ReachedMaxDuration: reachedLimit);

        double durationSec = pcmBytes.Length / (double)(DefaultSampleRateHz * DefaultChannels * (DefaultBitsPerSample / 8));
        byte[] wav = BuildWavFromPcm16(pcmBytes, DefaultSampleRateHz, DefaultChannels);
        return new MicRecordingResult(wav, durationSec, peak, HasAudio: true, ReachedMaxDuration: reachedLimit);
    }

    /// <summary>
    /// Wraps raw signed 16-bit little-endian PCM into a standard 44-byte RIFF/WAVE header payload.
    /// </summary>
    public static byte[] BuildWavFromPcm16(ReadOnlySpan<byte> pcmBytes, int sampleRateHz = DefaultSampleRateHz, short channels = DefaultChannels)
    {
        short ch = Math.Clamp(channels, (short)1, (short)2);
        int sr = Math.Clamp(sampleRateHz, 8000, 48000);
        short blockAlign = (short)(ch * 2);
        int byteRate = sr * blockAlign;
        int dataSize = pcmBytes.Length;

        var wav = new byte[44 + dataSize];
        var span = wav.AsSpan();
        span[0] = (byte)'R'; span[1] = (byte)'I'; span[2] = (byte)'F'; span[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), 36 + dataSize);
        span[8] = (byte)'W'; span[9] = (byte)'A'; span[10] = (byte)'V'; span[11] = (byte)'E';
        span[12] = (byte)'f'; span[13] = (byte)'m'; span[14] = (byte)'t'; span[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(22, 2), ch);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), sr);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(32, 2), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(34, 2), 16);
        span[36] = (byte)'d'; span[37] = (byte)'a'; span[38] = (byte)'t'; span[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), dataSize);
        pcmBytes.CopyTo(span.Slice(44));
        return wav;
    }

    /// <summary>
    /// Computes normalized RMS amplitude (<c>0..1</c>) of signed 16-bit little-endian PCM bytes.
    /// </summary>
    public static float ComputePcm16Rms(ReadOnlySpan<byte> pcmBytes)
    {
        int sampleCount = pcmBytes.Length / 2;
        if (sampleCount <= 0) return 0f;
        double sumSq = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            short s = BinaryPrimitives.ReadInt16LittleEndian(pcmBytes.Slice(i * 2, 2));
            double norm = s / 32768.0;
            sumSq += norm * norm;
        }
        return (float)Math.Clamp(Math.Sqrt(sumSq / sampleCount) * 4.0, 0.0, 1.0);
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }

    // =========================================================================
    // Native WinMM Capture Transport (winmm.dll, CALLBACK_EVENT, zero NuGet)
    // =========================================================================

    private sealed class WinMmNativeCaptureTransport : IMicrophoneCaptureTransport
    {
        public static readonly WinMmNativeCaptureTransport Instance = new();

        private const ushort WaveFormatPcm = 1;
        private const uint CallbackEvent = 0x00050000;
        private const uint WhdrDone = 0x00000001;
        private const uint WhdrPrepared = 0x00000002;
        private const int BufferCount = 4;
        private const int BufferDurationMs = 100;

        public IReadOnlyList<MicrophoneDeviceInfo> ListInputDevices()
        {
            var list = new List<MicrophoneDeviceInfo>
            {
                new(WaveMapperDeviceId, "系统默认麦克风", IsSystemDefault: true)
            };

            try
            {
                uint count = waveInGetNumDevs();
                uint capsSize = (uint)Marshal.SizeOf<WAVEINCAPSW>();
                for (uint i = 0; i < count; i++)
                {
                    if (waveInGetDevCapsW((IntPtr)i, out var caps, capsSize) == 0 &&
                        !string.IsNullOrWhiteSpace(caps.szPname))
                    {
                        list.Add(new MicrophoneDeviceInfo(i, caps.szPname.Trim(), IsSystemDefault: false));
                    }
                }
            }
            catch
            {
                // Keep system default entry if WinMM query fails on headless environments.
            }

            return list;
        }

        public bool HasAnyMicrophone()
        {
            try { return waveInGetNumDevs() > 0; }
            catch { return false; }
        }

        public bool TryOpen(
            uint deviceId,
            int sampleRateHz,
            short channels,
            short bitsPerSample,
            Func<ReadOnlySpan<byte>, bool> onPcmChunk,
            Action onHardwareClosedAtLimit,
            out IMicrophoneCaptureSession? session,
            out string? error)
        {
            session = null;
            error = null;

            var wfx = new WAVEFORMATEX
            {
                wFormatTag = WaveFormatPcm,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)sampleRateHz,
                wBitsPerSample = (ushort)bitsPerSample,
                nBlockAlign = (ushort)(channels * (bitsPerSample / 8)),
                nAvgBytesPerSec = (uint)(sampleRateHz * channels * (bitsPerSample / 8)),
                cbSize = 0
            };

            var evt = new AutoResetEvent(false);
            uint rc = waveInOpen(
                out IntPtr hWaveIn,
                deviceId,
                ref wfx,
                evt.SafeWaitHandle.DangerousGetHandle(),
                IntPtr.Zero,
                CallbackEvent);

            if (rc != 0 || hWaveIn == IntPtr.Zero)
            {
                evt.Dispose();
                error = $"无法打开麦克风设备（WinMM 错误码 {rc}），请检查系统麦克风权限或切换设备。";
                return false;
            }

            int bytesPerBuf = sampleRateHz * (bitsPerSample / 8) * channels * BufferDurationMs / 1000;
            var buffers = new byte[BufferCount][];
            var pins = new GCHandle[BufferCount];
            var hdrPtrs = new IntPtr[BufferCount];
            int hdrSize = Marshal.SizeOf<WAVEHDR>();

            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    buffers[i] = new byte[bytesPerBuf];
                    pins[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                    hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                    var hdr = new WAVEHDR
                    {
                        lpData = pins[i].AddrOfPinnedObject(),
                        dwBufferLength = (uint)bytesPerBuf,
                        dwBytesRecorded = 0,
                        dwUser = (IntPtr)i,
                        dwFlags = 0,
                        dwLoops = 0,
                        lpNext = IntPtr.Zero,
                        reserved = IntPtr.Zero
                    };
                    Marshal.StructureToPtr(hdr, hdrPtrs[i], false);

                    uint prepRc = waveInPrepareHeader(hWaveIn, hdrPtrs[i], (uint)hdrSize);
                    if (prepRc != 0)
                        throw new InvalidOperationException($"waveInPrepareHeader failed ({prepRc})");

                    uint addRc = waveInAddBuffer(hWaveIn, hdrPtrs[i], (uint)hdrSize);
                    if (addRc != 0)
                        throw new InvalidOperationException($"waveInAddBuffer failed ({addRc})");
                }

                uint startRc = waveInStart(hWaveIn);
                if (startRc != 0)
                    throw new InvalidOperationException($"waveInStart failed ({startRc})");

                session = new WinMmNativeCaptureSession(hWaveIn, evt, buffers, pins, hdrPtrs, onPcmChunk, onHardwareClosedAtLimit);
                return true;
            }
            catch (Exception ex)
            {
                CleanupNativeResources(hWaveIn, hdrPtrs, pins, evt);
                error = $"启动麦克风采集失败：{ex.Message}";
                return false;
            }
        }

        private sealed class WinMmNativeCaptureSession : IMicrophoneCaptureSession
        {
            private readonly object _closeGate = new();
            private IntPtr _hWaveIn;
            private AutoResetEvent? _evt;
            private readonly byte[][] _buffers;
            private readonly GCHandle[] _pins;
            private readonly IntPtr[] _hdrPtrs;
            private readonly Func<ReadOnlySpan<byte>, bool> _onPcmChunk;
            private readonly Action _onHardwareClosedAtLimit;
            private readonly Thread _pumpThread;
            private volatile bool _stopping;
            private volatile bool _isOpen = true;
            private bool _cleanedUp;

            public WinMmNativeCaptureSession(
                IntPtr hWaveIn,
                AutoResetEvent evt,
                byte[][] buffers,
                GCHandle[] pins,
                IntPtr[] hdrPtrs,
                Func<ReadOnlySpan<byte>, bool> onPcmChunk,
                Action onHardwareClosedAtLimit)
            {
                _hWaveIn = hWaveIn;
                _evt = evt;
                _buffers = buffers;
                _pins = pins;
                _hdrPtrs = hdrPtrs;
                _onPcmChunk = onPcmChunk;
                _onHardwareClosedAtLimit = onHardwareClosedAtLimit;
                _pumpThread = new Thread(PumpLoop)
                {
                    IsBackground = true,
                    Name = "WinMmMicPump"
                };
                _pumpThread.Start();
            }

            public bool IsOpen => _isOpen;

            public void Close()
            {
                IntPtr hWaveIn;
                AutoResetEvent? evt;
                lock (_closeGate)
                {
                    _stopping = true;
                    hWaveIn = _hWaveIn;
                    evt = _evt;
                }

                try
                {
                    if (hWaveIn != IntPtr.Zero)
                    {
                        _ = waveInStop(hWaveIn);
                        _ = waveInReset(hWaveIn);
                    }
                    try { evt?.Set(); } catch { }
                    if (_pumpThread.IsAlive && _pumpThread != Thread.CurrentThread)
                        _pumpThread.Join(1200);
                }
                catch { }

                CleanupOnce();
            }

            public void Dispose() => Close();

            private void PumpLoop()
            {
                int hdrSize = Marshal.SizeOf<WAVEHDR>();
                bool reachedLimit = false;
                try
                {
                    while (true)
                    {
                        var evt = _evt;
                        if (evt is null) break;
                        try { evt.WaitOne(80); } catch { break; }

                        bool isStopping = _stopping;
                        IntPtr hWaveIn = _hWaveIn;
                        for (int i = 0; i < _hdrPtrs.Length; i++)
                        {
                            IntPtr pHdr = _hdrPtrs[i];
                            if (pHdr == IntPtr.Zero) continue;
                            var hdr = Marshal.PtrToStructure<WAVEHDR>(pHdr);
                            if ((hdr.dwFlags & WhdrDone) == 0) continue;

                            int recorded = (int)Math.Min(hdr.dwBytesRecorded, (uint)_buffers[i].Length);
                            bool keepGoing = !isStopping;
                            if (recorded > 0)
                            {
                                keepGoing = _onPcmChunk(_buffers[i].AsSpan(0, recorded)) && !isStopping;
                                if (!keepGoing && !isStopping)
                                {
                                    reachedLimit = true;
                                    _stopping = true;
                                    break;
                                }
                            }

                            if (keepGoing && hWaveIn != IntPtr.Zero)
                            {
                                hdr.dwFlags &= ~WhdrDone;
                                hdr.dwBytesRecorded = 0;
                                Marshal.StructureToPtr(hdr, pHdr, false);
                                _ = waveInAddBuffer(hWaveIn, pHdr, (uint)hdrSize);
                            }
                        }

                        if (_stopping || reachedLimit) break;
                    }
                }
                finally
                {
                    // When the 30s limit is hit, genuinely close WinMM hardware BEFORE notifying caller!
                    if (reachedLimit)
                    {
                        CleanupOnce();
                        try { _onHardwareClosedAtLimit(); } catch { }
                    }
                }
            }

            private void CleanupOnce()
            {
                IntPtr hWaveIn;
                AutoResetEvent? evt;
                lock (_closeGate)
                {
                    if (_cleanedUp) return;
                    _cleanedUp = true;
                    _isOpen = false;
                    hWaveIn = _hWaveIn;
                    _hWaveIn = IntPtr.Zero;
                    evt = _evt;
                    _evt = null;
                }
                CleanupNativeResources(hWaveIn, _hdrPtrs, _pins, evt);
            }
        }

        private static void CleanupNativeResources(IntPtr hWaveIn, IntPtr[]? hdrPtrs, GCHandle[]? pins, AutoResetEvent? evt)
        {
            int hdrSize = Marshal.SizeOf<WAVEHDR>();
            if (hWaveIn != IntPtr.Zero)
            {
                try { _ = waveInStop(hWaveIn); } catch { }
                try { _ = waveInReset(hWaveIn); } catch { }
                if (hdrPtrs is not null)
                {
                    foreach (IntPtr pHdr in hdrPtrs)
                    {
                        if (pHdr == IntPtr.Zero) continue;
                        try
                        {
                            var hdr = Marshal.PtrToStructure<WAVEHDR>(pHdr);
                            if ((hdr.dwFlags & WhdrPrepared) != 0)
                                _ = waveInUnprepareHeader(hWaveIn, pHdr, (uint)hdrSize);
                        }
                        catch { }
                    }
                }
                try { _ = waveInClose(hWaveIn); } catch { }
            }

            if (hdrPtrs is not null)
            {
                for (int i = 0; i < hdrPtrs.Length; i++)
                {
                    if (hdrPtrs[i] != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(hdrPtrs[i]);
                        hdrPtrs[i] = IntPtr.Zero;
                    }
                }
            }

            if (pins is not null)
            {
                for (int i = 0; i < pins.Length; i++)
                {
                    if (pins[i].IsAllocated)
                        pins[i].Free();
                }
            }

            try { evt?.Dispose(); } catch { }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WAVEINCAPSW
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint waveInGetDevCapsW(IntPtr uDeviceID, out WAVEINCAPSW pwic, uint cbwic);

        [DllImport("winmm.dll")]
        private static extern uint waveInOpen(
            out IntPtr phwi,
            uint uDeviceID,
            ref WAVEFORMATEX pwfx,
            IntPtr dwCallback,
            IntPtr dwInstance,
            uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInClose(IntPtr hwi);
    }
}
