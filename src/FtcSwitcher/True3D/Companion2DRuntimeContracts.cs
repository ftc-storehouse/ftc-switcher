using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher.True3D;

/// <summary>
/// Lightweight 2D companion backend flavors (00 §5.1, 06 P-04 &amp; T-07).
/// Aligned with <see cref="StageBackendKind"/> (<see cref="StageBackendKind.Rive"/> and <see cref="StageBackendKind.Static"/>).
/// </summary>
internal enum Companion2DBackendKind
{
    Rive2D = 0,
    PngTuber = 1,
    Live2DExternalPlugin = 2
}

/// <summary>
/// Canonical four-state visual output for offline PNGTuber fallback rendering.
/// </summary>
internal enum PngTuberVisualState
{
    Silent = 0,
    Speaking = 1,
    Blinking = 2,
    HoldingSign = 3
}

/// <summary>
/// Per-frame logical input signal fed into any <see cref="ICompanion2DBackend"/>.
/// Contains only non-sensitive visual state flags and normalized animation scalars.
/// </summary>
internal readonly record struct Companion2DInputSignal(
    bool IsSpeaking = false,
    double SpeechLevel = 0.0,
    bool ForceBlink = false,
    bool IsHoldingSign = false,
    string? SignLabel = null,
    bool IsHidden = false,
    bool IsQuietMode = false,
    double MoodActivity = 0.5,
    double MoodAffinity = 0.5,
    double MoodCuriosity = 0.5,
    bool RhythmTapPulse = false,
    double RhythmIntensity = 0.0)
{
    public Companion2DInputSignal()
        : this(IsSpeaking: false, SpeechLevel: 0.0, ForceBlink: false, IsHoldingSign: false, SignLabel: null,
            IsHidden: false, IsQuietMode: false, MoodActivity: 0.5, MoodAffinity: 0.5, MoodCuriosity: 0.5,
            RhythmTapPulse: false, RhythmIntensity: 0.0)
    {
    }
}

/// <summary>
/// Deterministic evaluation output produced by an <see cref="ICompanion2DBackend"/>.
/// </summary>
internal readonly record struct Companion2DRenderFrame(
    Companion2DBackendKind BackendKind,
    StageBackendKind StageKind,
    bool IsVisible,
    PngTuberVisualState VisualState,
    string StateTag,
    double MouthOpen,
    double BlinkWeight,
    string? SignLabel,
    bool StateChanged,
    long ViewModelRevision,
    RiveViewModelSnapshot? RiveSnapshot = null);

/// <summary>
/// Lightweight 2D companion runtime abstraction aligned with <see cref="StageBackendKind"/>
/// and <see cref="StageCapabilities"/> (00 §5.1, 06 T-07).
/// </summary>
internal interface ICompanion2DBackend : IDisposable
{
    Companion2DBackendKind Kind { get; }
    StageBackendKind StageKind { get; }
    StageCapabilities Capabilities { get; }
    bool IsReady { get; }
    bool RequiresCommercialLicenseWall { get; }
    Companion2DRenderFrame Evaluate(in Companion2DInputSignal signal, double dtSec);
    void Reset();
}

internal enum RiveAssetValidationError
{
    None = 0,
    EmptyPayload = 1,
    HeaderTooShort = 2,
    InvalidMagic = 3,
    MalformedVersionVarint = 4,
    UnsupportedMajorVersion = 5,
    SizeLimitExceeded = 6
}

internal sealed record RiveAssetInspection(
    bool IsValid,
    RiveAssetValidationError Error,
    string Message,
    string AssetId,
    string Sha256Hex,
    int ByteLength,
    int MajorVersion,
    int MinorVersion,
    bool IsWithinRecommendedLightweightBudget);

internal sealed record RiveViewModelSnapshot(
    bool IsLoaded,
    long Revision,
    string AssetId,
    string AssetSha256,
    int AssetByteLength,
    int MajorVersion,
    int MinorVersion,
    string ArtboardName,
    string StateMachineName,
    IReadOnlyDictionary<string, bool> Booleans,
    IReadOnlyDictionary<string, double> Numbers,
    IReadOnlyList<string> PendingTriggers,
    IReadOnlyDictionary<string, long> TriggerCounts);

/// <summary>
/// Pure-logic Rive 2D runtime bridge (00 §5.1, 06 T-07):
/// validates <c>.riv</c> binary magic (<c>RIVE</c>), version varints, and byte budget,
/// maintains thread-safe ViewModel boolean/number/trigger data-binding snapshots,
/// and adapts standard companion signals without any commercial SDK license wall.
/// </summary>
internal sealed class RiveViewModelBridge : ICompanion2DBackend
{
    public const int MinRivBytes = 8;
    public const int RecommendedLightweightMaxBytes = 256 * 1024;
    public const int DefaultMaxRivBytes = 4 * 1024 * 1024;
    public const int MaxPropertyCount = 256;
    public const int MaxPropertyNameLength = 96;
    private const int MaxVarintBytes = 5;

    private static ReadOnlySpan<byte> RivMagic => "RIVE"u8;

    private readonly object _gate = new();
    private readonly int _maxRivBytes;
    private readonly Dictionary<string, bool> _booleans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _numbers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _triggerCounts = new(StringComparer.Ordinal);
    private readonly List<string> _pendingTriggers = new();

    private RiveAssetInspection? _loadedAsset;
    private string _artboardName = "Default";
    private string _stateMachineName = "CompanionStateMachine";
    private long _revision;
    private PngTuberVisualState _lastVisualState = PngTuberVisualState.Silent;
    private bool _lastHoldingSign;
    private bool _disposed;

    public RiveViewModelBridge(
        int maxRivBytes = DefaultMaxRivBytes,
        string artboardName = "Default",
        string stateMachineName = "CompanionStateMachine")
    {
        if (maxRivBytes < MinRivBytes)
            throw new ArgumentOutOfRangeException(nameof(maxRivBytes), $"maxRivBytes must be >= {MinRivBytes}.");

        _maxRivBytes = maxRivBytes;
        _artboardName = string.IsNullOrWhiteSpace(artboardName) ? "Default" : artboardName.Trim();
        _stateMachineName = string.IsNullOrWhiteSpace(stateMachineName) ? "CompanionStateMachine" : stateMachineName.Trim();
    }

    public Companion2DBackendKind Kind => Companion2DBackendKind.Rive2D;
    public StageBackendKind StageKind => StageBackendKind.Rive;
    public bool RequiresCommercialLicenseWall => false;
    public string LicenseSummary => "Rive open-source runtime (MIT) — zero commercial SDK license wall";

    public StageCapabilities Capabilities { get; } = new(
        Kind: StageBackendKind.Rive,
        Version: StageProtocolVersion.Current,
        SupportsVrm10: false,
        SupportsDepthVfx: false,
        SupportsLive2DSlot: false,
        SupportsPngTuber: false,
        SupportsRive: true,
        SupportsCompositionHosting: false,
        SupportsSteppedAnimation: false);

    public bool IsReady
    {
        get
        {
            lock (_gate)
                return !_disposed && _loadedAsset is { IsValid: true };
        }
    }

    public long Revision
    {
        get
        {
            lock (_gate)
                return _revision;
        }
    }

    /// <summary>
    /// Validates a raw <c>.riv</c> asset buffer: checks non-empty payload, exact ASCII <c>RIVE</c> magic,
    /// LEB128 major/minor header varints, and byte budget without invoking native code.
    /// </summary>
    public static RiveAssetInspection InspectRivBytes(
        ReadOnlySpan<byte> payload,
        string assetId = "unnamed.riv",
        int maxRivBytes = DefaultMaxRivBytes)
    {
        string normalizedId = string.IsNullOrWhiteSpace(assetId) ? "unnamed.riv" : assetId.Trim();
        if (maxRivBytes < MinRivBytes)
            maxRivBytes = MinRivBytes;

        if (payload.IsEmpty)
        {
            return new RiveAssetInspection(
                IsValid: false,
                Error: RiveAssetValidationError.EmptyPayload,
                Message: "Rive (.riv) 载荷为空。",
                AssetId: normalizedId,
                Sha256Hex: string.Empty,
                ByteLength: 0,
                MajorVersion: 0,
                MinorVersion: 0,
                IsWithinRecommendedLightweightBudget: false);
        }

        if (payload.Length > maxRivBytes)
        {
            return new RiveAssetInspection(
                IsValid: false,
                Error: RiveAssetValidationError.SizeLimitExceeded,
                Message: $"Rive (.riv) 体积 {payload.Length} 字节超过上限 {maxRivBytes} 字节。",
                AssetId: normalizedId,
                Sha256Hex: string.Empty,
                ByteLength: payload.Length,
                MajorVersion: 0,
                MinorVersion: 0,
                IsWithinRecommendedLightweightBudget: false);
        }

        if (payload.Length < MinRivBytes)
        {
            return new RiveAssetInspection(
                IsValid: false,
                Error: RiveAssetValidationError.HeaderTooShort,
                Message: $"Rive (.riv) 文件头过短（{payload.Length} < {MinRivBytes} 字节）。",
                AssetId: normalizedId,
                Sha256Hex: string.Empty,
                ByteLength: payload.Length,
                MajorVersion: 0,
                MinorVersion: 0,
                IsWithinRecommendedLightweightBudget: false);
        }

        if (!payload[..4].SequenceEqual(RivMagic))
        {
            return new RiveAssetInspection(
                IsValid: false,
                Error: RiveAssetValidationError.InvalidMagic,
                Message: "Rive (.riv) 魔数无效，头部前 4 字节必须为 ASCII 'RIVE'。",
                AssetId: normalizedId,
                Sha256Hex: string.Empty,
                ByteLength: payload.Length,
                MajorVersion: 0,
                MinorVersion: 0,
                IsWithinRecommendedLightweightBudget: false);
        }

        int offset = 4;
        if (!TryReadVarint(payload, ref offset, out ulong majorRaw)
            || !TryReadVarint(payload, ref offset, out ulong minorRaw))
        {
            return new RiveAssetInspection(
                IsValid: false,
                Error: RiveAssetValidationError.MalformedVersionVarint,
                Message: "Rive (.riv) 版本头 LEB128 varint 损坏或截断。",
                AssetId: normalizedId,
                Sha256Hex: string.Empty,
                ByteLength: payload.Length,
                MajorVersion: 0,
                MinorVersion: 0,
                IsWithinRecommendedLightweightBudget: false);
        }

        if (majorRaw is < 1 or > 64 || minorRaw > 1024)
        {
            return new RiveAssetInspection(
                IsValid: false,
                Error: RiveAssetValidationError.UnsupportedMajorVersion,
                Message: $"Rive (.riv) 版本号 {majorRaw}.{minorRaw} 超出受支持范围。",
                AssetId: normalizedId,
                Sha256Hex: string.Empty,
                ByteLength: payload.Length,
                MajorVersion: (int)Math.Min(majorRaw, int.MaxValue),
                MinorVersion: (int)Math.Min(minorRaw, int.MaxValue),
                IsWithinRecommendedLightweightBudget: false);
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        return new RiveAssetInspection(
            IsValid: true,
            Error: RiveAssetValidationError.None,
            Message: "OK",
            AssetId: normalizedId,
            Sha256Hex: sha256,
            ByteLength: payload.Length,
            MajorVersion: (int)majorRaw,
            MinorVersion: (int)minorRaw,
            IsWithinRecommendedLightweightBudget: payload.Length <= RecommendedLightweightMaxBytes);
    }

    public bool TryLoadRiv(ReadOnlySpan<byte> payload, string assetId, out RiveAssetInspection inspection)
    {
        inspection = InspectRivBytes(payload, assetId, _maxRivBytes);
        if (!inspection.IsValid)
            return false;

        lock (_gate)
        {
            if (_disposed)
            {
                inspection = inspection with
                {
                    IsValid = false,
                    Message = "RiveViewModelBridge 已释放。"
                };
                return false;
            }

            _loadedAsset = inspection;
            _revision++;
            return true;
        }
    }

    public bool TrySetBool(string name, bool value)
    {
        if (!TryNormalizePropertyName(name, out string key))
            return false;

        lock (_gate)
        {
            if (_disposed) return false;
            if (!_booleans.ContainsKey(key) && TotalPropertyCountLocked() >= MaxPropertyCount)
                return false;

            if (_booleans.TryGetValue(key, out bool existing) && existing == value)
                return true;

            _booleans[key] = value;
            _revision++;
            return true;
        }
    }

    public bool TrySetNumber(string name, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return false;
        if (!TryNormalizePropertyName(name, out string key))
            return false;

        lock (_gate)
        {
            if (_disposed) return false;
            if (!_numbers.ContainsKey(key) && TotalPropertyCountLocked() >= MaxPropertyCount)
                return false;

            if (_numbers.TryGetValue(key, out double existing) && Math.Abs(existing - value) <= 1e-12)
                return true;

            _numbers[key] = value;
            _revision++;
            return true;
        }
    }

    public bool TryFireTrigger(string name)
    {
        if (!TryNormalizePropertyName(name, out string key))
            return false;

        lock (_gate)
        {
            if (_disposed) return false;
            if (!_triggerCounts.ContainsKey(key) && TotalPropertyCountLocked() >= MaxPropertyCount)
                return false;

            _triggerCounts[key] = _triggerCounts.TryGetValue(key, out long count) ? count + 1 : 1;
            _pendingTriggers.Add(key);
            _revision++;
            return true;
        }
    }

    public bool TryGetBool(string name, out bool value)
    {
        value = false;
        if (!TryNormalizePropertyName(name, out string key))
            return false;

        lock (_gate)
            return _booleans.TryGetValue(key, out value);
    }

    public bool TryGetNumber(string name, out double value)
    {
        value = 0.0;
        if (!TryNormalizePropertyName(name, out string key))
            return false;

        lock (_gate)
            return _numbers.TryGetValue(key, out value);
    }

    public RiveViewModelSnapshot CaptureSnapshot(bool consumePendingTriggers = false)
    {
        lock (_gate)
        {
            return CaptureSnapshotLocked(consumePendingTriggers);
        }
    }

    public Companion2DRenderFrame Evaluate(in Companion2DInputSignal signal, double dtSec)
    {
        double mouth = signal.IsHidden
            ? 0.0
            : Math.Clamp(signal.IsSpeaking ? Math.Max(signal.SpeechLevel, 0.35) : signal.SpeechLevel, 0.0, 1.0);
        double blink = signal.IsHidden ? 0.0 : (signal.ForceBlink ? 1.0 : 0.0);

        PngTuberVisualState visualState = signal.IsHidden
            ? PngTuberVisualState.Silent
            : signal.IsHoldingSign
                ? PngTuberVisualState.HoldingSign
                : (signal.IsSpeaking || mouth >= 0.15)
                    ? PngTuberVisualState.Speaking
                    : signal.ForceBlink
                        ? PngTuberVisualState.Blinking
                        : PngTuberVisualState.Silent;

        lock (_gate)
        {
            bool changed = visualState != _lastVisualState;
            _lastVisualState = visualState;

            SetBoolLocked("isVisible", !signal.IsHidden);
            SetBoolLocked("isQuiet", signal.IsQuietMode);
            SetBoolLocked("isSpeaking", visualState == PngTuberVisualState.Speaking);
            SetBoolLocked("isBlinking", visualState == PngTuberVisualState.Blinking);
            SetBoolLocked("isHoldingSign", visualState == PngTuberVisualState.HoldingSign);

            SetNumberLocked("mouthOpen", mouth);
            SetNumberLocked("blinkWeight", blink);
            SetNumberLocked("moodActivity", Math.Clamp(signal.MoodActivity, 0.0, 1.0));
            SetNumberLocked("moodAffinity", Math.Clamp(signal.MoodAffinity, 0.0, 1.0));
            SetNumberLocked("moodCuriosity", Math.Clamp(signal.MoodCuriosity, 0.0, 1.0));
            SetNumberLocked("rhythmIntensity", signal.IsHidden ? 0.0 : Math.Clamp(signal.RhythmIntensity, 0.0, 1.0));

            if (!signal.IsHidden && signal.IsHoldingSign && !_lastHoldingSign)
                FireTriggerLocked("raiseSign");
            _lastHoldingSign = !signal.IsHidden && signal.IsHoldingSign;

            if (!signal.IsHidden && signal.RhythmTapPulse)
                FireTriggerLocked("rhythmTap");

            var snapshot = CaptureSnapshotLocked(consumePendingTriggers: true);
            return new Companion2DRenderFrame(
                BackendKind: Companion2DBackendKind.Rive2D,
                StageKind: StageBackendKind.Rive,
                IsVisible: !signal.IsHidden && _loadedAsset is { IsValid: true },
                VisualState: visualState,
                StateTag: ToStateTag(visualState),
                MouthOpen: mouth,
                BlinkWeight: blink,
                SignLabel: visualState == PngTuberVisualState.HoldingSign ? signal.SignLabel : null,
                StateChanged: changed,
                ViewModelRevision: snapshot.Revision,
                RiveSnapshot: snapshot);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _booleans.Clear();
            _numbers.Clear();
            _triggerCounts.Clear();
            _pendingTriggers.Clear();
            _lastVisualState = PngTuberVisualState.Silent;
            _lastHoldingSign = false;
            _revision++;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _loadedAsset = null;
            _booleans.Clear();
            _numbers.Clear();
            _triggerCounts.Clear();
            _pendingTriggers.Clear();
        }
    }

    private RiveViewModelSnapshot CaptureSnapshotLocked(bool consumePendingTriggers)
    {
        var boolCopy = new Dictionary<string, bool>(_booleans, StringComparer.Ordinal);
        var numCopy = new Dictionary<string, double>(_numbers, StringComparer.Ordinal);
        var trigCountCopy = new Dictionary<string, long>(_triggerCounts, StringComparer.Ordinal);
        string[] pendingCopy = _pendingTriggers.Count == 0 ? Array.Empty<string>() : _pendingTriggers.ToArray();

        if (consumePendingTriggers && _pendingTriggers.Count > 0)
            _pendingTriggers.Clear();

        var asset = _loadedAsset;
        return new RiveViewModelSnapshot(
            IsLoaded: asset is { IsValid: true },
            Revision: _revision,
            AssetId: asset?.AssetId ?? string.Empty,
            AssetSha256: asset?.Sha256Hex ?? string.Empty,
            AssetByteLength: asset?.ByteLength ?? 0,
            MajorVersion: asset?.MajorVersion ?? 0,
            MinorVersion: asset?.MinorVersion ?? 0,
            ArtboardName: _artboardName,
            StateMachineName: _stateMachineName,
            Booleans: boolCopy,
            Numbers: numCopy,
            PendingTriggers: pendingCopy,
            TriggerCounts: trigCountCopy);
    }

    private void SetBoolLocked(string key, bool value)
    {
        if (!_booleans.TryGetValue(key, out bool existing) || existing != value)
        {
            _booleans[key] = value;
            _revision++;
        }
    }

    private void SetNumberLocked(string key, double value)
    {
        if (!_numbers.TryGetValue(key, out double existing) || Math.Abs(existing - value) > 1e-12)
        {
            _numbers[key] = value;
            _revision++;
        }
    }

    private void FireTriggerLocked(string key)
    {
        _triggerCounts[key] = _triggerCounts.TryGetValue(key, out long count) ? count + 1 : 1;
        _pendingTriggers.Add(key);
        _revision++;
    }

    private int TotalPropertyCountLocked() => _booleans.Count + _numbers.Count + _triggerCounts.Count;

    private static bool TryNormalizePropertyName(string? name, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = name.Trim();
        if (normalized.Length == 0 || normalized.Length > MaxPropertyNameLength)
            return false;

        foreach (char c in normalized)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '.' or '-'))
                return false;
        }
        return true;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int offset, out ulong value)
    {
        value = 0;
        int shift = 0;
        for (int i = 0; i < MaxVarintBytes; i++)
        {
            if (offset >= data.Length)
                return false;

            byte b = data[offset++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return true;

            shift += 7;
        }
        return false;
    }

    internal static string ToStateTag(PngTuberVisualState state) => state switch
    {
        PngTuberVisualState.Silent => "silent",
        PngTuberVisualState.Speaking => "speaking",
        PngTuberVisualState.Blinking => "blinking",
        PngTuberVisualState.HoldingSign => "holding_sign",
        _ => "silent"
    };
}

internal sealed record PngTuberOptions
{
    public static PngTuberOptions Default { get; } = new();

    public double SpeakingEnterThreshold { get; init; } = 0.15;
    public double SpeakingExitThreshold { get; init; } = 0.08;
    public double SpeakingReleaseHoldSec { get; init; } = 0.12;
    public double AutoBlinkIntervalSec { get; init; } = 3.80;
    public double AutoBlinkDurationSec { get; init; } = 0.14;
}

/// <summary>
/// Pure offline four-state PNGTuber fallback backend (Silent / Speaking / Blinking / HoldingSign).
/// Requires zero GPU, zero network, and zero commercial SDKs.
/// </summary>
internal sealed class PngTuberFallbackBackend : ICompanion2DBackend
{
    private readonly object _gate = new();
    private readonly PngTuberOptions _options;

    private PngTuberVisualState _currentState = PngTuberVisualState.Silent;
    private double _blinkCycleElapsedSec;
    private double _speakingHoldRemainingSec;
    private long _frameCounter;
    private bool _disposed;

    public PngTuberFallbackBackend(PngTuberOptions? options = null)
    {
        _options = options ?? PngTuberOptions.Default;
    }

    public Companion2DBackendKind Kind => Companion2DBackendKind.PngTuber;
    public StageBackendKind StageKind => StageBackendKind.Static;
    public bool RequiresCommercialLicenseWall => false;

    public StageCapabilities Capabilities { get; } = new(
        Kind: StageBackendKind.Static,
        Version: StageProtocolVersion.Current,
        SupportsVrm10: false,
        SupportsDepthVfx: false,
        SupportsLive2DSlot: false,
        SupportsPngTuber: true,
        SupportsRive: false,
        SupportsCompositionHosting: false,
        SupportsSteppedAnimation: false);

    public bool IsReady
    {
        get
        {
            lock (_gate)
                return !_disposed;
        }
    }

    public PngTuberVisualState CurrentState
    {
        get
        {
            lock (_gate)
                return _currentState;
        }
    }

    public Companion2DRenderFrame Evaluate(in Companion2DInputSignal signal, double dtSec)
    {
        double dt = double.IsNaN(dtSec) || double.IsInfinity(dtSec) ? 0.0 : Math.Clamp(dtSec, 0.0, 10.0);

        lock (_gate)
        {
            if (_disposed)
            {
                return new Companion2DRenderFrame(
                    BackendKind: Companion2DBackendKind.PngTuber,
                    StageKind: StageBackendKind.Static,
                    IsVisible: false,
                    VisualState: PngTuberVisualState.Silent,
                    StateTag: "silent",
                    MouthOpen: 0.0,
                    BlinkWeight: 0.0,
                    SignLabel: null,
                    StateChanged: false,
                    ViewModelRevision: _frameCounter);
            }

            _frameCounter++;

            if (signal.IsHidden)
            {
                bool hiddenChanged = _currentState != PngTuberVisualState.Silent;
                _currentState = PngTuberVisualState.Silent;
                _speakingHoldRemainingSec = 0.0;
                return new Companion2DRenderFrame(
                    BackendKind: Companion2DBackendKind.PngTuber,
                    StageKind: StageBackendKind.Static,
                    IsVisible: false,
                    VisualState: PngTuberVisualState.Silent,
                    StateTag: "silent",
                    MouthOpen: 0.0,
                    BlinkWeight: 0.0,
                    SignLabel: null,
                    StateChanged: hiddenChanged,
                    ViewModelRevision: _frameCounter);
            }

            // Deterministic auto-blink cycle
            bool autoBlink = false;
            if (_options.AutoBlinkIntervalSec > 0.0 && _options.AutoBlinkDurationSec > 0.0)
            {
                double period = _options.AutoBlinkIntervalSec + _options.AutoBlinkDurationSec;
                _blinkCycleElapsedSec = (_blinkCycleElapsedSec + dt) % period;
                autoBlink = _blinkCycleElapsedSec >= _options.AutoBlinkIntervalSec;
            }

            double clampedSpeech = double.IsNaN(signal.SpeechLevel) || double.IsInfinity(signal.SpeechLevel)
                ? 0.0
                : Math.Clamp(signal.SpeechLevel, 0.0, 1.0);

            bool speakingRaw = signal.IsSpeaking || clampedSpeech >= _options.SpeakingEnterThreshold;
            if (speakingRaw)
            {
                _speakingHoldRemainingSec = _options.SpeakingReleaseHoldSec;
            }
            else if (clampedSpeech >= _options.SpeakingExitThreshold && _speakingHoldRemainingSec > 0.0)
            {
                _speakingHoldRemainingSec = Math.Max(0.0, _speakingHoldRemainingSec - dt);
            }
            else
            {
                _speakingHoldRemainingSec = Math.Max(0.0, _speakingHoldRemainingSec - dt);
            }

            bool isSpeaking = speakingRaw || _speakingHoldRemainingSec > 1e-9;
            bool isBlinking = signal.ForceBlink || autoBlink;

            // Priority: HoldingSign > Speaking > Blinking > Silent
            PngTuberVisualState nextState = signal.IsHoldingSign
                ? PngTuberVisualState.HoldingSign
                : isSpeaking
                    ? PngTuberVisualState.Speaking
                    : isBlinking
                        ? PngTuberVisualState.Blinking
                        : PngTuberVisualState.Silent;

            bool changed = nextState != _currentState;
            _currentState = nextState;

            double mouthOpen = nextState == PngTuberVisualState.Speaking
                ? Math.Max(clampedSpeech, 0.45)
                : 0.0;
            double blinkWeight = nextState == PngTuberVisualState.Blinking ? 1.0 : 0.0;

            return new Companion2DRenderFrame(
                BackendKind: Companion2DBackendKind.PngTuber,
                StageKind: StageBackendKind.Static,
                IsVisible: true,
                VisualState: nextState,
                StateTag: RiveViewModelBridge.ToStateTag(nextState),
                MouthOpen: mouthOpen,
                BlinkWeight: blinkWeight,
                SignLabel: nextState == PngTuberVisualState.HoldingSign ? signal.SignLabel : null,
                StateChanged: changed,
                ViewModelRevision: _frameCounter);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _currentState = PngTuberVisualState.Silent;
            _blinkCycleElapsedSec = 0.0;
            _speakingHoldRemainingSec = 0.0;
            _frameCounter = 0;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _currentState = PngTuberVisualState.Silent;
        }
    }
}

internal enum Live2DPluginSourceKind
{
    UserLocalExternal = 0,
    BundledWithApp = 1,
    RemoteDownload = 2
}

internal enum Live2DPluginValidationError
{
    InvalidManifestJson = 0,
    MissingRequiredField = 1,
    BundledCommercialSdkForbidden = 2,
    RemoteSourceForbidden = 3,
    UnsafeEntryPointPath = 4,
    IncompatibleSlotApiVersion = 5,
    InvalidSha256Format = 6,
    EmptyPluginBinary = 7,
    Sha256Mismatch = 8,
    ForbiddenNetworkPermission = 9,
    ForbiddenCredentialPermission = 10,
    ForbiddenVaultPermission = 11,
    PermissionOutsideMinimalSet = 12,
    InProcessExecutionForbidden = 13,
    MissingUserLicenseAcknowledgement = 14
}

internal sealed record Live2DPluginValidationIssue(
    Live2DPluginValidationError Code,
    string Field,
    string Message);

internal sealed record Live2DPluginValidationResult(
    bool IsAllowed,
    string ComputedSha256Hex,
    IReadOnlyList<Live2DPluginValidationIssue> Issues,
    Live2DPluginSlotManifest? Manifest);

/// <summary>
/// Compliant external-only plugin slot manifest for user-supplied Live2D runtimes (00 §5.1, 06 P-04 &amp; T-07).
/// Strictly forbids bundling or referencing restricted commercial Live2D SDKs inside FTC Switcher;
/// enforces local user-supplied origin, out-of-process isolation, SHA-256 verification, minimal read-only
/// permission set (no network, no credential write/read, no vault access), and protocol version compatibility.
/// </summary>
internal sealed record Live2DPluginSlotManifest(
    string PluginId,
    string DisplayName,
    string PluginVersion,
    StageProtocolVersion SlotApiVersion,
    Live2DPluginSourceKind SourceKind,
    bool UserSuppliedOutsideOfficialBundle,
    string EntryPoint,
    string BinarySha256,
    IReadOnlyList<string> RequestedPermissions,
    bool RequiresNetwork,
    bool WritesCredentials,
    bool AccessesVault,
    bool RunsInMainProcess,
    string UserLicenseAcknowledgement)
{
    public static StageProtocolVersion SupportedSlotApiVersion => StageProtocolVersion.Current;

    public const string PermRender2DCanvas = "render.2d_canvas";
    public const string PermReadPluginLocalAssets = "read.plugin_local_assets";
    public const string PermReceiveCompanionSignals = "receive.companion_pose_signals";

    public static readonly IReadOnlySet<string> MinimalAllowedPermissions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            PermRender2DCanvas,
            PermReadPluginLocalAssets,
            PermReceiveCompanionSignals
        };

    private static readonly Regex PluginIdRegex = new(
        "^[a-z0-9][a-z0-9._-]{1,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Sha256HexRegex = new(
        "^[0-9a-fA-F]{64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] NetworkPermissionTokens =
    [
        "net", "network", "http", "https", "socket", "internet", "dns", "websocket", "telemetry", "outbound"
    ];

    private static readonly string[] CredentialPermissionTokens =
    [
        "credential", "credentials", "auth", "token", "oauth", "keyring", "secret", "password", "cookie", "session"
    ];

    private static readonly string[] VaultPermissionTokens =
    [
        "vault", "memory", "memories", "codex", "antigravity", "config.toml", "state.vscdb", "clipboard", "filesystem.write", "process.inject"
    ];

    public static Live2DPluginValidationResult Validate(
        Live2DPluginSlotManifest? manifest,
        ReadOnlySpan<byte> pluginBinaryBytes,
        StageProtocolVersion? supportedApiVersion = null)
    {
        var expectedApi = supportedApiVersion ?? SupportedSlotApiVersion;
        var issues = new List<Live2DPluginValidationIssue>();

        if (manifest is null)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.MissingRequiredField,
                "manifest",
                "插件清单不能为空。"));
            return new Live2DPluginValidationResult(false, string.Empty, issues, null);
        }

        if (string.IsNullOrWhiteSpace(manifest.PluginId) || !PluginIdRegex.IsMatch(manifest.PluginId.Trim()))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.MissingRequiredField,
                nameof(PluginId),
                "PluginId 必须为 2..64 位小写字母/数字/._- 标识。"));
        }

        if (string.IsNullOrWhiteSpace(manifest.DisplayName))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.MissingRequiredField,
                nameof(DisplayName),
                "DisplayName 不能为空。"));
        }

        if (string.IsNullOrWhiteSpace(manifest.PluginVersion))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.MissingRequiredField,
                nameof(PluginVersion),
                "PluginVersion 不能为空。"));
        }

        // 1. Commercial SDK & external-only compliance boundary
        if (manifest.SourceKind == Live2DPluginSourceKind.BundledWithApp || !manifest.UserSuppliedOutsideOfficialBundle)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.BundledCommercialSdkForbidden,
                nameof(SourceKind),
                "严禁内置或随官包分发受限商业 Live2D SDK，只允许用户本地独立加载外部插件。"));
        }
        else if (manifest.SourceKind == Live2DPluginSourceKind.RemoteDownload)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.RemoteSourceForbidden,
                nameof(SourceKind),
                "Live2D 插件槽禁止远端自动下载或拉取。"));
        }

        if (string.IsNullOrWhiteSpace(manifest.UserLicenseAcknowledgement))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.MissingUserLicenseAcknowledgement,
                nameof(UserLicenseAcknowledgement),
                "必须显式包含用户本地第三方许可确认声明。"));
        }

        if (manifest.RunsInMainProcess)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.InProcessExecutionForbidden,
                nameof(RunsInMainProcess),
                "外部 Live2D 插件必须进程隔离运行，禁止注入或加载进主控进程。"));
        }

        // 2. Entry point safety (local relative executable/entry only; no URLs, UNC, or traversal)
        ValidateEntryPoint(manifest.EntryPoint, issues);

        // 3. Protocol / interface version compatibility
        if (manifest.SlotApiVersion.Major != expectedApi.Major
            || manifest.SlotApiVersion.Minor < 0
            || manifest.SlotApiVersion.Minor > expectedApi.Minor)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.IncompatibleSlotApiVersion,
                nameof(SlotApiVersion),
                $"插件接口版本 {manifest.SlotApiVersion.Major}.{manifest.SlotApiVersion.Minor} 与宿主支持版本 {expectedApi.Major}.{expectedApi.Minor} 不兼容。"));
        }

        // 4. Least-privilege permission boundary (deny network / credentials / vault / unknown)
        if (manifest.RequiresNetwork)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.ForbiddenNetworkPermission,
                nameof(RequiresNetwork),
                "Live2D 插件槽禁止任何网络权限。"));
        }

        if (manifest.WritesCredentials)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.ForbiddenCredentialPermission,
                nameof(WritesCredentials),
                "Live2D 插件槽禁止读取或写入凭据。"));
        }

        if (manifest.AccessesVault)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.ForbiddenVaultPermission,
                nameof(AccessesVault),
                "Live2D 插件槽禁止访问 vault 或用户记忆目录。"));
        }

        var perms = manifest.RequestedPermissions ?? Array.Empty<string>();
        foreach (string rawPerm in perms)
        {
            string perm = (rawPerm ?? string.Empty).Trim();
            if (perm.Length == 0)
            {
                issues.Add(new Live2DPluginValidationIssue(
                    Live2DPluginValidationError.PermissionOutsideMinimalSet,
                    nameof(RequestedPermissions),
                    "权限列表中存在空项。"));
                continue;
            }

            if (MinimalAllowedPermissions.Contains(perm))
                continue;

            if (MatchesAnyToken(perm, NetworkPermissionTokens))
            {
                issues.Add(new Live2DPluginValidationIssue(
                    Live2DPluginValidationError.ForbiddenNetworkPermission,
                    nameof(RequestedPermissions),
                    $"权限 '{perm}' 违反禁网络边界。"));
            }
            else if (MatchesAnyToken(perm, CredentialPermissionTokens))
            {
                issues.Add(new Live2DPluginValidationIssue(
                    Live2DPluginValidationError.ForbiddenCredentialPermission,
                    nameof(RequestedPermissions),
                    $"权限 '{perm}' 违反禁读写凭据边界。"));
            }
            else if (MatchesAnyToken(perm, VaultPermissionTokens))
            {
                issues.Add(new Live2DPluginValidationIssue(
                    Live2DPluginValidationError.ForbiddenVaultPermission,
                    nameof(RequestedPermissions),
                    $"权限 '{perm}' 违反禁访问 vault 边界。"));
            }
            else
            {
                issues.Add(new Live2DPluginValidationIssue(
                    Live2DPluginValidationError.PermissionOutsideMinimalSet,
                    nameof(RequestedPermissions),
                    $"权限 '{perm}' 不在最小只读权限集合内。"));
            }
        }

        // 5. SHA-256 verification against actual binary bytes
        string declaredSha = (manifest.BinarySha256 ?? string.Empty).Trim();
        bool validShaFormat = Sha256HexRegex.IsMatch(declaredSha);
        if (!validShaFormat)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.InvalidSha256Format,
                nameof(BinarySha256),
                "BinarySha256 必须为 64 位十六进制 SHA-256 摘要。"));
        }

        string computedSha = string.Empty;
        if (pluginBinaryBytes.IsEmpty)
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.EmptyPluginBinary,
                nameof(pluginBinaryBytes),
                "插件二进制载荷为空，无法完成 SHA-256 校验。"));
        }
        else
        {
            computedSha = Convert.ToHexString(SHA256.HashData(pluginBinaryBytes)).ToLowerInvariant();
            if (validShaFormat)
            {
                byte[] expectedBytes = Encoding.ASCII.GetBytes(declaredSha.ToLowerInvariant());
                byte[] actualBytes = Encoding.ASCII.GetBytes(computedSha);
                if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
                {
                    issues.Add(new Live2DPluginValidationIssue(
                        Live2DPluginValidationError.Sha256Mismatch,
                        nameof(BinarySha256),
                        $"插件 SHA-256 不匹配：期望 {declaredSha.ToLowerInvariant()}，实际 {computedSha}。"));
                }
            }
        }

        return new Live2DPluginValidationResult(
            IsAllowed: issues.Count == 0,
            ComputedSha256Hex: computedSha,
            Issues: issues,
            Manifest: manifest);
    }

    public static bool TryParseJson(string json, out Live2DPluginSlotManifest? manifest, out string error)
    {
        manifest = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "清单 JSON 为空。";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "清单根元素必须为 JSON 对象。";
                return false;
            }

            var root = doc.RootElement;
            string pluginId = GetString(root, "pluginId");
            string displayName = GetString(root, "displayName");
            string pluginVersion = GetString(root, "pluginVersion");
            string entryPoint = GetString(root, "entryPoint");
            string binarySha256 = GetString(root, "binarySha256");
            string licenseAck = GetString(root, "userLicenseAcknowledgement");

            int apiMajor = 0;
            int apiMinor = 0;
            if (root.TryGetProperty("slotApiVersion", out var verEl) && verEl.ValueKind == JsonValueKind.Object)
            {
                if (verEl.TryGetProperty("major", out var maj) && maj.TryGetInt32(out int m)) apiMajor = m;
                if (verEl.TryGetProperty("minor", out var min) && min.TryGetInt32(out int n)) apiMinor = n;
            }

            Live2DPluginSourceKind sourceKind = Live2DPluginSourceKind.BundledWithApp;
            string sourceRaw = GetString(root, "sourceKind");
            if (Enum.TryParse(sourceRaw, ignoreCase: true, out Live2DPluginSourceKind parsedSource))
                sourceKind = parsedSource;

            var perms = new List<string>();
            if (root.TryGetProperty("requestedPermissions", out var permEl) && permEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in permEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        perms.Add(item.GetString() ?? string.Empty);
                }
            }

            manifest = new Live2DPluginSlotManifest(
                PluginId: pluginId,
                DisplayName: displayName,
                PluginVersion: pluginVersion,
                SlotApiVersion: new StageProtocolVersion(apiMajor, apiMinor),
                SourceKind: sourceKind,
                UserSuppliedOutsideOfficialBundle: GetBool(root, "userSuppliedOutsideOfficialBundle"),
                EntryPoint: entryPoint,
                BinarySha256: binarySha256,
                RequestedPermissions: perms,
                RequiresNetwork: GetBool(root, "requiresNetwork"),
                WritesCredentials: GetBool(root, "writesCredentials"),
                AccessesVault: GetBool(root, "accessesVault"),
                RunsInMainProcess: GetBool(root, "runsInMainProcess"),
                UserLicenseAcknowledgement: licenseAck);
            return true;
        }
        catch (JsonException ex)
        {
            error = $"清单 JSON 解析失败：{ex.Message}";
            return false;
        }
    }

    public static Live2DPluginValidationResult ValidateJson(
        string json,
        ReadOnlySpan<byte> pluginBinaryBytes,
        StageProtocolVersion? supportedApiVersion = null)
    {
        if (!TryParseJson(json, out var manifest, out string err))
        {
            return new Live2DPluginValidationResult(
                IsAllowed: false,
                ComputedSha256Hex: string.Empty,
                Issues:
                [
                    new Live2DPluginValidationIssue(
                        Live2DPluginValidationError.InvalidManifestJson,
                        "json",
                        err)
                ],
                Manifest: null);
        }

        return Validate(manifest, pluginBinaryBytes, supportedApiVersion);
    }

    private static void ValidateEntryPoint(string? entryPoint, List<Live2DPluginValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(entryPoint))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.MissingRequiredField,
                nameof(EntryPoint),
                "EntryPoint 不能为空。"));
            return;
        }

        string trimmed = entryPoint.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.RemoteSourceForbidden,
                nameof(EntryPoint),
                "EntryPoint 禁止使用 URL 协议。"));
            return;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || Path.IsPathRooted(trimmed)
            || trimmed.Contains(':', StringComparison.Ordinal))
        {
            issues.Add(new Live2DPluginValidationIssue(
                Live2DPluginValidationError.UnsafeEntryPointPath,
                nameof(EntryPoint),
                "EntryPoint 必须为插件目录内的相对路径，禁止绝对路径或 UNC 共享路径。"));
            return;
        }

        string[] segments = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg == ".." || seg == ".")
            {
                issues.Add(new Live2DPluginValidationIssue(
                    Live2DPluginValidationError.UnsafeEntryPointPath,
                    nameof(EntryPoint),
                    "EntryPoint 禁止路径穿越片段。"));
                return;
            }
        }
    }

    private static bool MatchesAnyToken(string permission, string[] tokens)
    {
        string lower = permission.ToLowerInvariant();
        foreach (string tok in tokens)
        {
            if (lower.Contains(tok, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private static bool GetBool(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
            && el.GetBoolean();
}

/// <summary>
/// Sandboxed external Live2D plugin slot proxy implementing <see cref="ICompanion2DBackend"/>.
/// Holds ZERO native Live2D SDK bindings and stays unready until a manifest + binary pass
/// <see cref="Live2DPluginSlotManifest.Validate"/>.
/// </summary>
internal sealed class Live2DExternalPluginSlotBackend : ICompanion2DBackend
{
    private readonly object _gate = new();
    private Live2DPluginValidationResult? _verifiedSlot;
    private PngTuberVisualState _lastState = PngTuberVisualState.Silent;
    private long _revision;
    private bool _disposed;

    public Companion2DBackendKind Kind => Companion2DBackendKind.Live2DExternalPlugin;
    public StageBackendKind StageKind => StageBackendKind.Static;
    public bool RequiresCommercialLicenseWall => false;

    public StageCapabilities Capabilities { get; } = new(
        Kind: StageBackendKind.Static,
        Version: StageProtocolVersion.Current,
        SupportsVrm10: false,
        SupportsDepthVfx: false,
        SupportsLive2DSlot: true,
        SupportsPngTuber: false,
        SupportsRive: false,
        SupportsCompositionHosting: false,
        SupportsSteppedAnimation: false);

    public bool IsReady
    {
        get
        {
            lock (_gate)
                return !_disposed && _verifiedSlot is { IsAllowed: true };
        }
    }

    public Live2DPluginValidationResult? LastValidationResult
    {
        get
        {
            lock (_gate)
                return _verifiedSlot;
        }
    }

    public Live2DPluginValidationResult TryAttachExternalPlugin(
        Live2DPluginSlotManifest? manifest,
        ReadOnlySpan<byte> pluginBinaryBytes,
        StageProtocolVersion? supportedApiVersion = null)
    {
        var result = Live2DPluginSlotManifest.Validate(manifest, pluginBinaryBytes, supportedApiVersion);
        lock (_gate)
        {
            if (_disposed)
                return result with { IsAllowed = false };

            if (result.IsAllowed)
            {
                _verifiedSlot = result;
                _revision++;
            }
            else
            {
                _verifiedSlot = null;
            }
        }
        return result;
    }

    public Companion2DRenderFrame Evaluate(in Companion2DInputSignal signal, double dtSec)
    {
        lock (_gate)
        {
            bool ready = !_disposed && _verifiedSlot is { IsAllowed: true };
            if (!ready || signal.IsHidden)
            {
                bool changedHidden = _lastState != PngTuberVisualState.Silent;
                _lastState = PngTuberVisualState.Silent;
                return new Companion2DRenderFrame(
                    BackendKind: Companion2DBackendKind.Live2DExternalPlugin,
                    StageKind: StageBackendKind.Static,
                    IsVisible: false,
                    VisualState: PngTuberVisualState.Silent,
                    StateTag: "silent",
                    MouthOpen: 0.0,
                    BlinkWeight: 0.0,
                    SignLabel: null,
                    StateChanged: changedHidden,
                    ViewModelRevision: _revision);
            }

            PngTuberVisualState next = signal.IsHoldingSign
                ? PngTuberVisualState.HoldingSign
                : (signal.IsSpeaking || signal.SpeechLevel >= 0.15)
                    ? PngTuberVisualState.Speaking
                    : signal.ForceBlink
                        ? PngTuberVisualState.Blinking
                        : PngTuberVisualState.Silent;

            bool changed = next != _lastState;
            _lastState = next;
            _revision++;

            return new Companion2DRenderFrame(
                BackendKind: Companion2DBackendKind.Live2DExternalPlugin,
                StageKind: StageBackendKind.Static,
                IsVisible: true,
                VisualState: next,
                StateTag: RiveViewModelBridge.ToStateTag(next),
                MouthOpen: next == PngTuberVisualState.Speaking ? Math.Clamp(Math.Max(signal.SpeechLevel, 0.35), 0.0, 1.0) : 0.0,
                BlinkWeight: next == PngTuberVisualState.Blinking ? 1.0 : 0.0,
                SignLabel: next == PngTuberVisualState.HoldingSign ? signal.SignLabel : null,
                StateChanged: changed,
                ViewModelRevision: _revision);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _lastState = PngTuberVisualState.Silent;
            _revision++;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _verifiedSlot = null;
        }
    }
}
