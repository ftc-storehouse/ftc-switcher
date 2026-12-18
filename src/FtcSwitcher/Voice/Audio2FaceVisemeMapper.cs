using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Voice;

internal enum VoiceExpressionOutputMode
{
    SubtitleOnly = 0,
    MouthOpenness = 1,
    VrmFiveVowels = 2,
    Arkit52Full = 3
}

/// <summary>
/// Clamped [0, 1] scalar weights parsed from Audio2Emotion output. Contains zero audio waveforms or secrets.
/// </summary>
internal sealed record Audio2EmotionWeights(IReadOnlyDictionary<string, float> Scores)
{
    public static readonly IReadOnlyList<string> CanonicalChannels =
    [
        "amazement", "anger", "cheekiness", "disgust", "fear",
        "grief", "joy", "outofbreath", "pain", "sadness"
    ];

    public static Audio2EmotionWeights Empty { get; } =
        new(new Dictionary<string, float>(0, StringComparer.OrdinalIgnoreCase));

    public float Get(string name) =>
        !string.IsNullOrWhiteSpace(name) && Scores.TryGetValue(name, out var v) ? v : 0f;
}

/// <summary>
/// Parsed and clamped ARKit 52-channel frame produced from Audio2Face-3D (v3.0) + Audio2Emotion (T-05).
/// Strictly carries numeric weights and integer microsecond timestamps — never raw audio waveforms or credentials.
/// </summary>
internal sealed class Audio2FaceFrame
{
    private readonly float[] _weights;

    public long TimestampUs { get; }
    public IReadOnlyList<float> Arkit52Weights => _weights;
    public Audio2EmotionWeights? Emotion { get; }

    internal Audio2FaceFrame(long timestampUs, float[] clampedWeights52, Audio2EmotionWeights? emotion = null)
    {
        if (clampedWeights52.Length != Arkit52Catalog.ChannelCount)
            throw new ArgumentException($"Expected exactly {Arkit52Catalog.ChannelCount} ARKit weights.", nameof(clampedWeights52));

        TimestampUs = Math.Max(0L, timestampUs);
        _weights = clampedWeights52;
        Emotion = emotion;
    }

    public ReadOnlySpan<float> AsSpan() => _weights;

    public float GetChannel(int index) =>
        (uint)index < (uint)_weights.Length ? _weights[index] : 0f;

    public float GetChannel(string channelName) =>
        Audio2FaceVisemeMapper.TryGetCanonicalIndex(channelName, out int idx) ? _weights[idx] : 0f;
}

/// <summary>
/// Model facial/lip-sync capability summary derived from <see cref="CharacterCapabilityInspector"/>
/// or an explicit tier + missing-channel list.
/// </summary>
internal sealed record VoiceVisemeCapabilityProfile(
    CharacterCapabilityTier HighestTier,
    bool HasLipSync,
    bool SupportsFullArkit52,
    IReadOnlySet<string> SupportedChannels,
    IReadOnlySet<string> MissingChannels,
    IReadOnlySet<string> SupportedVowels,
    bool HasMouthOpenChannel)
{
    public static readonly IReadOnlyList<string> StandardVrmVowels = ["aa", "ih", "ou", "ee", "oh"];

    public static VoiceVisemeCapabilityProfile FullArkit52 { get; } = CreateFullArkit52();
    public static VoiceVisemeCapabilityProfile VrmStandardFiveVowels { get; } =
        FromTierAndMissingChannels(CharacterCapabilityTier.Expression);
    public static VoiceVisemeCapabilityProfile MouthOpenOnly { get; } =
        new(
            CharacterCapabilityTier.Expression,
            HasLipSync: true,
            SupportsFullArkit52: false,
            SupportedChannels: new HashSet<string>(["mouthOpen"], StringComparer.OrdinalIgnoreCase),
            MissingChannels: new HashSet<string>(StandardVrmVowels, StringComparer.OrdinalIgnoreCase),
            SupportedVowels: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            HasMouthOpenChannel: true);
    public static VoiceVisemeCapabilityProfile NoLipSync { get; } =
        new(
            CharacterCapabilityTier.Humanoid,
            HasLipSync: false,
            SupportsFullArkit52: false,
            SupportedChannels: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            MissingChannels: new HashSet<string>(["lip_sync", "aa", "ih", "ou", "ee", "oh", "jawOpen", "mouthOpen"], StringComparer.OrdinalIgnoreCase),
            SupportedVowels: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            HasMouthOpenChannel: false);

    public static VoiceVisemeCapabilityProfile FromCapabilityReport(CharacterCapabilityReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var vowels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasMouthOpen = false;

        foreach (var ch in report.Expression.MissingChannels)
            missing.Add(ch);

        foreach (var ch in report.FineFaceCapture.UnsupportedChannels)
            missing.Add(ch);

        if (report.Expression.HasLipSync)
        {
            foreach (var group in report.Expression.VrmExpressionGroups)
            {
                if (group.BindCount <= 0) continue;
                if (TryNormalizeVowel(group.PresetName, out var v) || TryNormalizeVowel(group.Name, out v))
                {
                    vowels.Add(v);
                    supported.Add(v);
                }
            }

            foreach (var cal in report.FineFaceCapture.Calibrations)
            {
                if (cal.SupportStatus == FaceCaptureSupportStatus.ExactTarget)
                {
                    supported.Add(cal.ChannelName);
                    if (cal.ChannelName.Equals("jawOpen", StringComparison.OrdinalIgnoreCase))
                        hasMouthOpen = true;
                }

                if (cal.SupportStatus != FaceCaptureSupportStatus.Unsupported)
                {
                    foreach (var binding in cal.Bindings)
                    {
                        if (TryNormalizeVowel(binding.TargetName, out var bv))
                        {
                            vowels.Add(bv);
                            supported.Add(bv);
                        }
                        string bn = binding.TargetName.ToLowerInvariant();
                        if (bn.Contains("jawopen", StringComparison.Ordinal) || bn.Contains("mouthopen", StringComparison.Ordinal))
                            hasMouthOpen = true;
                    }
                }
            }

            if (vowels.Contains("aa"))
                hasMouthOpen = true;
        }
        else
        {
            foreach (var v in StandardVrmVowels)
                missing.Add(v);
            missing.Add("lip_sync");
        }

        bool fullArkit = report.HighestPassedTier >= CharacterCapabilityTier.FineFaceCapture
            && report.FineFaceCapture.Passed
            && report.Expression.HasLipSync;

        return new VoiceVisemeCapabilityProfile(
            report.HighestPassedTier,
            report.Expression.HasLipSync,
            fullArkit,
            supported,
            missing,
            vowels,
            hasMouthOpen);
    }

    public static VoiceVisemeCapabilityProfile FromTierAndMissingChannels(
        CharacterCapabilityTier tier,
        IEnumerable<string>? missingChannels = null,
        bool? hasLipSync = null,
        IEnumerable<string>? supportedChannels = null)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (missingChannels is not null)
        {
            foreach (var m in missingChannels)
            {
                if (!string.IsNullOrWhiteSpace(m))
                    missing.Add(m.Trim());
            }
        }

        bool lipSyncExplicitlyMissing = missing.Contains("lip_sync") || missing.Contains("lipsync");
        bool effectiveLipSync = hasLipSync ?? (tier >= CharacterCapabilityTier.Expression && !lipSyncExplicitlyMissing);

        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (supportedChannels is not null)
        {
            foreach (var s in supportedChannels)
            {
                if (!string.IsNullOrWhiteSpace(s) && !missing.Contains(s.Trim()))
                    supported.Add(s.Trim());
            }
        }
        else if (effectiveLipSync)
        {
            if (tier >= CharacterCapabilityTier.FineFaceCapture)
            {
                foreach (var spec in Arkit52Catalog.CanonicalChannels)
                {
                    if (!missing.Contains(spec.Name))
                        supported.Add(spec.Name);
                }
            }

            foreach (var v in StandardVrmVowels)
            {
                if (!missing.Contains(v))
                    supported.Add(v);
            }
        }

        var vowels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (effectiveLipSync)
        {
            foreach (var s in supported)
            {
                if (TryNormalizeVowel(s, out var v) && !missing.Contains(v))
                    vowels.Add(v);
            }
        }

        bool hasMouthOpen = effectiveLipSync && (
            supported.Contains("mouthOpen") ||
            supported.Contains("jawOpen") ||
            vowels.Contains("aa"));

        if (missing.Contains("mouthOpen") && missing.Contains("jawOpen") && !vowels.Contains("aa"))
            hasMouthOpen = false;

        bool fullArkit = effectiveLipSync
            && tier >= CharacterCapabilityTier.FineFaceCapture
            && CountSupportedArkit(supported) >= 40;

        if (!effectiveLipSync)
        {
            vowels.Clear();
            hasMouthOpen = false;
            fullArkit = false;
        }

        return new VoiceVisemeCapabilityProfile(
            tier,
            effectiveLipSync,
            fullArkit,
            supported,
            missing,
            vowels,
            hasMouthOpen);
    }

    internal static bool TryNormalizeVowel(string? raw, out string vowel)
    {
        vowel = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string t = raw.Trim().ToLowerInvariant();
        if (t is "a" or "aa" or "ah" || t.EndsWith("mth_a", StringComparison.Ordinal) || t.EndsWith("_aa", StringComparison.Ordinal))
        {
            vowel = "aa";
            return true;
        }
        if (t is "i" or "ih" or "iy" || t.EndsWith("mth_i", StringComparison.Ordinal) || t.EndsWith("_ih", StringComparison.Ordinal))
        {
            vowel = "ih";
            return true;
        }
        if (t is "u" or "ou" or "uw" || t.EndsWith("mth_u", StringComparison.Ordinal) || t.EndsWith("_ou", StringComparison.Ordinal))
        {
            vowel = "ou";
            return true;
        }
        if (t is "e" or "ee" or "eh" or "ey" || t.EndsWith("mth_e", StringComparison.Ordinal) || t.EndsWith("_ee", StringComparison.Ordinal))
        {
            vowel = "ee";
            return true;
        }
        if (t is "o" or "oh" or "ow" or "ao" || t.EndsWith("mth_o", StringComparison.Ordinal) || t.EndsWith("_oh", StringComparison.Ordinal))
        {
            vowel = "oh";
            return true;
        }
        return false;
    }

    private static int CountSupportedArkit(HashSet<string> supported)
    {
        int count = 0;
        foreach (var spec in Arkit52Catalog.CanonicalChannels)
        {
            if (supported.Contains(spec.Name))
                count++;
        }
        return count;
    }

    private static VoiceVisemeCapabilityProfile CreateFullArkit52()
    {
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in Arkit52Catalog.CanonicalChannels)
            supported.Add(spec.Name);
        foreach (var v in StandardVrmVowels)
            supported.Add(v);
        return new VoiceVisemeCapabilityProfile(
            CharacterCapabilityTier.FineFaceCapture,
            HasLipSync: true,
            SupportsFullArkit52: true,
            SupportedChannels: supported,
            MissingChannels: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            SupportedVowels: new HashSet<string>(StandardVrmVowels, StringComparer.OrdinalIgnoreCase),
            HasMouthOpenChannel: true);
    }
}

/// <summary>
/// Outbound Stage payload (00 §4.1): strictly phoneme/viseme/blendshape weights and timestamps.
/// NEVER carries raw audio waveforms, PCM bytes, or credentials.
/// </summary>
internal sealed record StageVisemePacket(
    int ProtocolVersion,
    string UtteranceId,
    long TimestampUs,
    VoiceExpressionOutputMode OutputMode,
    IReadOnlyDictionary<string, float> ChannelWeights,
    string? DominantPhoneme,
    float MouthOpenness,
    bool NeedsSubtitleOnly,
    IReadOnlyDictionary<string, float>? EmotionWeights = null)
{
    public const int CurrentProtocolVersion = 1;

    private static readonly JsonSerializerOptions StageJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly HashSet<string> ForbiddenNormalizedKeys = new(StringComparer.Ordinal)
    {
        "pcm", "pcmbytes", "audio", "audiobytes", "audiobase64", "audiodata",
        "waveform", "samples", "wav", "rawaudio", "mp3", "ogg", "opus",
        "token", "accesstoken", "refreshtoken", "idtoken", "apikey",
        "password", "passwd", "secret", "authorization", "cookie",
        "credential", "credentials", "privatekey"
    };

    public SpeechLipSyncInput ToSpeechLipSyncInput(float overallWeight01 = 1f) =>
        new(ChannelWeights, Math.Clamp(overallWeight01, 0f, 1f));

    public string ToSafeStageJson()
    {
        var dto = new SafeStageWireDto(
            ProtocolVersion,
            UtteranceId,
            TimestampUs,
            OutputMode.ToString(),
            ChannelWeights,
            DominantPhoneme,
            Math.Clamp(MouthOpenness, 0f, 1f),
            NeedsSubtitleOnly,
            EmotionWeights is { Count: > 0 } ? EmotionWeights : null);
        return JsonSerializer.Serialize(dto, StageJsonOpts);
    }

    public static bool ValidateSafeStagePayloadJson(string json, out string? violation)
    {
        violation = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            violation = "empty_payload";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return WalkElement(doc.RootElement, out violation);
        }
        catch (Exception ex)
        {
            violation = $"invalid_json:{ex.Message}";
            return false;
        }
    }

    private static bool WalkElement(JsonElement el, out string? violation)
    {
        violation = null;
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                string norm = Audio2FaceVisemeMapper.NormalizeKey(prop.Name);
                if (ForbiddenNormalizedKeys.Contains(norm))
                {
                    violation = $"forbidden_field:{prop.Name}";
                    return false;
                }
                if (!WalkElement(prop.Value, out violation))
                    return false;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (!WalkElement(item, out violation))
                    return false;
            }
        }
        return true;
    }

    private sealed record SafeStageWireDto(
        int ProtocolVersion,
        string UtteranceId,
        long TimestampUs,
        string OutputMode,
        IReadOnlyDictionary<string, float> ChannelWeights,
        string? DominantPhoneme,
        float MouthOpenness,
        bool NeedsSubtitleOnly,
        IReadOnlyDictionary<string, float>? EmotionWeights);
}

internal sealed record VisemeSmoothingOptions(
    float AttackAlpha = 0.65f,
    float ReleaseAlpha = 0.35f)
{
    public static VisemeSmoothingOptions Default { get; } = new();
    public static VisemeSmoothingOptions None { get; } = new(1.0f, 1.0f);

    public float EffectiveAttack => Math.Clamp(float.IsFinite(AttackAlpha) ? AttackAlpha : 0.65f, 0.01f, 1.0f);
    public float EffectiveRelease => Math.Clamp(float.IsFinite(ReleaseAlpha) ? ReleaseAlpha : 0.35f, 0.01f, 1.0f);
}

/// <summary>
/// Implements Project AETHER T-05: parses Audio2Face-3D (v3.0) + Audio2Emotion ARKit 52 frames,
/// clamps weights to [0, 1], sorts timestamps (deduplicating to latest frame per timestamp),
/// applies attack/release exponential smoothing, and degrades gracefully to VRM five vowels,
/// single mouth openness, or subtitle-only based on <see cref="CharacterCapabilityInspector"/> capabilities.
/// Strictly drops any raw audio waveform or credential fields present in upstream payloads.
/// </summary>
internal sealed class Audio2FaceVisemeMapper
{
    private static readonly Dictionary<string, int> IndexByNormalizedName;
    private static readonly HashSet<string> CanonicalEmotionSet;

    private static readonly int IdxJawOpen;
    private static readonly int IdxMouthClose;
    private static readonly int IdxMouthFunnel;
    private static readonly int IdxMouthPucker;
    private static readonly int IdxMouthSmileL;
    private static readonly int IdxMouthSmileR;
    private static readonly int IdxMouthStretchL;
    private static readonly int IdxMouthStretchR;
    private static readonly int IdxMouthPressL;
    private static readonly int IdxMouthPressR;
    private static readonly int IdxMouthLowerDownL;
    private static readonly int IdxMouthLowerDownR;
    private static readonly int IdxMouthUpperUpL;
    private static readonly int IdxMouthUpperUpR;

    static Audio2FaceVisemeMapper()
    {
        IndexByNormalizedName = new Dictionary<string, int>(Arkit52Catalog.ChannelCount, StringComparer.Ordinal);
        for (int i = 0; i < Arkit52Catalog.CanonicalChannels.Count; i++)
        {
            string norm = NormalizeKey(Arkit52Catalog.CanonicalChannels[i].Name);
            IndexByNormalizedName[norm] = i;
        }

        CanonicalEmotionSet = new HashSet<string>(Audio2EmotionWeights.CanonicalChannels, StringComparer.OrdinalIgnoreCase);

        IdxJawOpen = RequireIndex("jawOpen");
        IdxMouthClose = RequireIndex("mouthClose");
        IdxMouthFunnel = RequireIndex("mouthFunnel");
        IdxMouthPucker = RequireIndex("mouthPucker");
        IdxMouthSmileL = RequireIndex("mouthSmileLeft");
        IdxMouthSmileR = RequireIndex("mouthSmileRight");
        IdxMouthStretchL = RequireIndex("mouthStretchLeft");
        IdxMouthStretchR = RequireIndex("mouthStretchRight");
        IdxMouthPressL = RequireIndex("mouthPressLeft");
        IdxMouthPressR = RequireIndex("mouthPressRight");
        IdxMouthLowerDownL = RequireIndex("mouthLowerDownLeft");
        IdxMouthLowerDownR = RequireIndex("mouthLowerDownRight");
        IdxMouthUpperUpL = RequireIndex("mouthUpperUpLeft");
        IdxMouthUpperUpR = RequireIndex("mouthUpperUpRight");
    }

    private readonly VisemeSmoothingOptions _smoothing;
    private float[]? _prevArkit;
    private Dictionary<string, float>? _prevEmotion;
    private float[]? _prevVowels;
    private float _prevMouthOpen;
    private bool _hasPrevEnvelope;

    public Audio2FaceVisemeMapper(VisemeSmoothingOptions? smoothing = null)
    {
        _smoothing = smoothing ?? VisemeSmoothingOptions.Default;
    }

    public void ResetSmoothing()
    {
        _prevArkit = null;
        _prevEmotion = null;
        _prevVowels = null;
        _prevMouthOpen = 0f;
        _hasPrevEnvelope = false;
    }

    public static bool TryGetCanonicalIndex(string? name, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(name)) return false;
        return IndexByNormalizedName.TryGetValue(NormalizeKey(name), out index);
    }

    internal static string NormalizeKey(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static float ClampWeight01(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;

    public static Audio2FaceFrame FromArray(
        long timestampUs,
        ReadOnlySpan<float> weights,
        IReadOnlyDictionary<string, float>? emotions = null)
    {
        var arr = new float[Arkit52Catalog.ChannelCount];
        int len = Math.Min(arr.Length, weights.Length);
        for (int i = 0; i < len; i++)
            arr[i] = ClampWeight01(weights[i]);
        return new Audio2FaceFrame(timestampUs, arr, SanitizeEmotions(emotions));
    }

    public static Audio2FaceFrame FromDictionary(
        long timestampUs,
        IReadOnlyDictionary<string, float>? weights,
        IReadOnlyDictionary<string, float>? emotions = null)
    {
        var arr = new float[Arkit52Catalog.ChannelCount];
        if (weights is not null)
        {
            foreach (var kv in weights)
            {
                if (TryGetCanonicalIndex(kv.Key, out int idx))
                    arr[idx] = ClampWeight01(kv.Value);
            }
        }
        return new Audio2FaceFrame(timestampUs, arr, SanitizeEmotions(emotions));
    }

    /// <summary>
    /// Parses Audio2Face-3D (v3.0) JSON payloads (object with <c>frames</c>, top-level frame array,
    /// or single frame object; both dictionary <c>blendShapes</c> and array <c>weights</c>/<c>bsWeights</c>,
    /// optional <c>blendshapeNames</c>, and optional <c>emotions</c>/<c>audio2Emotion</c>).
    /// Unknown fields (including any accidental raw audio or credentials) are strictly ignored.
    /// </summary>
    public static bool TryParseFramesJson(string json, out IReadOnlyList<Audio2FaceFrame> frames, out string error)
    {
        frames = Array.Empty<Audio2FaceFrame>();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Audio2Face JSON 为空。";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string[]? headerNames = null;
            var parsed = new List<Audio2FaceFrame>();

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && TryParseSingleFrame(item, null, out var f))
                        parsed.Add(f);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                headerNames = ReadOptionalStringArray(root, "blendshapeNames", "blendShapeNames", "bsNames", "names");

                if (TryGetPropertyIgnoreCase(root, out var framesEl, "frames", "sk_frames", "animationFrames")
                    && framesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in framesEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object && TryParseSingleFrame(item, headerNames, out var f))
                            parsed.Add(f);
                    }
                }
                else if (TryParseSingleFrame(root, headerNames, out var single))
                {
                    parsed.Add(single);
                }
                else
                {
                    error = "Audio2Face JSON 缺少 frames 数组或有效的单帧权重字段。";
                    return false;
                }
            }
            else
            {
                error = "Audio2Face JSON 根节点必须是对象或数组。";
                return false;
            }

            frames = SortFrames(parsed);
            return true;
        }
        catch (Exception ex)
        {
            error = $"解析 Audio2Face JSON 失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Sorts frames ascending by integer microsecond timestamp and deduplicates identical timestamps,
    /// keeping the latest frame (per 00 §4.3 high-frequency state coalescing rule).
    /// </summary>
    public static IReadOnlyList<Audio2FaceFrame> SortFrames(IEnumerable<Audio2FaceFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);

        var indexed = new List<(Audio2FaceFrame Frame, int Order)>();
        int order = 0;
        foreach (var f in frames)
        {
            if (f is not null)
                indexed.Add((f, order++));
        }

        if (indexed.Count <= 1)
            return indexed.Count == 1 ? [indexed[0].Frame] : Array.Empty<Audio2FaceFrame>();

        indexed.Sort((a, b) =>
        {
            int cmp = a.Frame.TimestampUs.CompareTo(b.Frame.TimestampUs);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var result = new List<Audio2FaceFrame>(indexed.Count);
        for (int i = 0; i < indexed.Count; i++)
        {
            var cur = indexed[i].Frame;
            if (result.Count > 0 && result[^1].TimestampUs == cur.TimestampUs)
                result[^1] = cur;
            else
                result.Add(cur);
        }

        return result;
    }

    public Audio2FaceFrame SmoothFrame(Audio2FaceFrame raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        float attack = _smoothing.EffectiveAttack;
        float release = _smoothing.EffectiveRelease;
        var outWeights = new float[Arkit52Catalog.ChannelCount];

        if (_prevArkit is null)
        {
            for (int i = 0; i < outWeights.Length; i++)
                outWeights[i] = ClampWeight01(raw.GetChannel(i));
            _prevArkit = (float[])outWeights.Clone();
        }
        else
        {
            for (int i = 0; i < outWeights.Length; i++)
            {
                float target = ClampWeight01(raw.GetChannel(i));
                float prev = _prevArkit[i];
                float alpha = target >= prev ? attack : release;
                float next = ClampWeight01(prev + alpha * (target - prev));
                outWeights[i] = next;
                _prevArkit[i] = next;
            }
        }

        Audio2EmotionWeights? outEmotion = null;
        if (raw.Emotion is { Scores.Count: > 0 } emo)
        {
            var nextEmo = new Dictionary<string, float>(emo.Scores.Count, StringComparer.OrdinalIgnoreCase);
            if (_prevEmotion is null)
            {
                _prevEmotion = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in emo.Scores)
                {
                    float v = ClampWeight01(kv.Value);
                    nextEmo[kv.Key] = v;
                    _prevEmotion[kv.Key] = v;
                }
            }
            else
            {
                foreach (var kv in emo.Scores)
                {
                    float target = ClampWeight01(kv.Value);
                    float prev = _prevEmotion.TryGetValue(kv.Key, out var p) ? p : 0f;
                    float alpha = target >= prev ? attack : release;
                    float next = ClampWeight01(prev + alpha * (target - prev));
                    nextEmo[kv.Key] = next;
                    _prevEmotion[kv.Key] = next;
                }
            }
            outEmotion = new Audio2EmotionWeights(nextEmo);
        }

        return new Audio2FaceFrame(raw.TimestampUs, outWeights, outEmotion);
    }

    public IReadOnlyList<StageVisemePacket> MapSequence(
        string utteranceId,
        IEnumerable<Audio2FaceFrame> frames,
        VoiceVisemeCapabilityProfile capability,
        bool resetSmoothingBeforeSequence = true)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(capability);

        if (resetSmoothingBeforeSequence)
            ResetSmoothing();

        var sorted = SortFrames(frames);
        var packets = new List<StageVisemePacket>(sorted.Count);
        foreach (var frame in sorted)
            packets.Add(MapFrame(utteranceId, frame, capability, applySmoothing: true));
        return packets;
    }

    public StageVisemePacket MapFrame(
        string utteranceId,
        Audio2FaceFrame frame,
        VoiceVisemeCapabilityProfile capability,
        bool applySmoothing = true)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(capability);

        string safeId = string.IsNullOrWhiteSpace(utteranceId) ? "utterance" : utteranceId.Trim();
        var effective = applySmoothing ? SmoothFrame(frame) : frame;
        var w = effective.AsSpan();

        var (aa, ih, ou, ee, oh, effectiveOpen) = ProjectArkitToVrmVowels(w);
        float maxVowel = MathF.Max(aa, MathF.Max(ih, MathF.Max(ou, MathF.Max(ee, oh))));
        float mouthOpenness = ClampWeight01(MathF.Max(effectiveOpen, maxVowel * 0.85f));
        IReadOnlyDictionary<string, float>? emotionScores = effective.Emotion is { Scores.Count: > 0 } e ? e.Scores : null;

        if (!capability.HasLipSync || (capability.SupportedVowels.Count == 0 && !capability.HasMouthOpenChannel && !capability.SupportsFullArkit52))
        {
            return new StageVisemePacket(
                StageVisemePacket.CurrentProtocolVersion,
                safeId,
                effective.TimestampUs,
                VoiceExpressionOutputMode.SubtitleOnly,
                new Dictionary<string, float>(0, StringComparer.OrdinalIgnoreCase),
                DominantPhoneme: null,
                MouthOpenness: 0f,
                NeedsSubtitleOnly: true,
                EmotionWeights: emotionScores);
        }

        if (capability.SupportsFullArkit52 && capability.HighestTier >= CharacterCapabilityTier.FineFaceCapture)
        {
            var outMap = new Dictionary<string, float>(Arkit52Catalog.ChannelCount, StringComparer.OrdinalIgnoreCase);
            bool anyMouthSupported = false;
            for (int i = 0; i < Arkit52Catalog.CanonicalChannels.Count; i++)
            {
                var spec = Arkit52Catalog.CanonicalChannels[i];
                if (capability.MissingChannels.Contains(spec.Name))
                    continue;
                if (capability.SupportedChannels.Count > 0 && !capability.SupportedChannels.Contains(spec.Name))
                    continue;

                outMap[spec.Name] = ClampWeight01(w[i]);
                if (spec.Region is FaceCaptureRegion.Jaw or FaceCaptureRegion.Mouth)
                    anyMouthSupported = true;
            }

            if (anyMouthSupported)
            {
                string? dominant = FindDominantVowel(aa, ih, ou, ee, oh, allowed: null);
                return new StageVisemePacket(
                    StageVisemePacket.CurrentProtocolVersion,
                    safeId,
                    effective.TimestampUs,
                    VoiceExpressionOutputMode.Arkit52Full,
                    outMap,
                    dominant,
                    mouthOpenness,
                    NeedsSubtitleOnly: false,
                    EmotionWeights: emotionScores);
            }
        }

        if (capability.SupportedVowels.Count >= 2)
        {
            var vowelMap = new Dictionary<string, float>(capability.SupportedVowels.Count, StringComparer.OrdinalIgnoreCase);
            AddVowelIfSupported(vowelMap, capability, "aa", aa);
            AddVowelIfSupported(vowelMap, capability, "ih", ih);
            AddVowelIfSupported(vowelMap, capability, "ou", ou);
            AddVowelIfSupported(vowelMap, capability, "ee", ee);
            AddVowelIfSupported(vowelMap, capability, "oh", oh);

            string? dominant = FindDominantVowel(aa, ih, ou, ee, oh, capability.SupportedVowels);
            return new StageVisemePacket(
                StageVisemePacket.CurrentProtocolVersion,
                safeId,
                effective.TimestampUs,
                VoiceExpressionOutputMode.VrmFiveVowels,
                vowelMap,
                dominant,
                mouthOpenness,
                NeedsSubtitleOnly: false,
                EmotionWeights: emotionScores);
        }

        if (capability.SupportedVowels.Count == 1 || capability.HasMouthOpenChannel)
        {
            string channel = capability.SupportedVowels.Count == 1
                ? capability.SupportedVowels.First()
                : (capability.SupportedChannels.Contains("jawOpen") && !capability.MissingChannels.Contains("jawOpen")
                    ? "jawOpen"
                    : "mouthOpen");

            var singleMap = new Dictionary<string, float>(1, StringComparer.OrdinalIgnoreCase)
            {
                [channel] = mouthOpenness
            };
            string? dominant = mouthOpenness >= 0.05f ? (capability.SupportedVowels.Count == 1 ? channel : "aa") : null;
            return new StageVisemePacket(
                StageVisemePacket.CurrentProtocolVersion,
                safeId,
                effective.TimestampUs,
                VoiceExpressionOutputMode.MouthOpenness,
                singleMap,
                dominant,
                mouthOpenness,
                NeedsSubtitleOnly: false,
                EmotionWeights: emotionScores);
        }

        return new StageVisemePacket(
            StageVisemePacket.CurrentProtocolVersion,
            safeId,
            effective.TimestampUs,
            VoiceExpressionOutputMode.SubtitleOnly,
            new Dictionary<string, float>(0, StringComparer.OrdinalIgnoreCase),
            DominantPhoneme: null,
            MouthOpenness: 0f,
            NeedsSubtitleOnly: true,
            EmotionWeights: emotionScores);
    }

    /// <summary>
    /// Lightweight degradation mapper driven by a pre-extracted scalar RMS envelope [0, 1] and/or phoneme token
    /// (for GT 730 / serial TTS fallback). Takes NO raw PCM waveform.
    /// </summary>
    public StageVisemePacket MapEnvelopeOrPhoneme(
        string utteranceId,
        long timestampUs,
        float rmsEnvelope01,
        string? phonemeHint,
        VoiceVisemeCapabilityProfile capability,
        bool applySmoothing = true)
    {
        ArgumentNullException.ThrowIfNull(capability);

        string safeId = string.IsNullOrWhiteSpace(utteranceId) ? "utterance" : utteranceId.Trim();
        long safeTs = Math.Max(0L, timestampUs);
        float env = ClampWeight01(rmsEnvelope01);
        float[] rawVowels = new float[5];
        float rawOpen = 0f;

        if (!string.IsNullOrWhiteSpace(phonemeHint) && VoiceVisemeCapabilityProfile.TryNormalizeVowel(phonemeHint, out var v))
        {
            float strength = env > 0.02f ? env : 0.75f;
            int idx = v switch
            {
                "aa" => 0,
                "ih" => 1,
                "ou" => 2,
                "ee" => 3,
                _ => 4
            };
            rawVowels[idx] = strength;
            rawOpen = strength;
        }
        else if (env > 0.02f)
        {
            rawVowels[0] = env;
            rawOpen = env;
        }

        if (applySmoothing)
        {
            float attack = _smoothing.EffectiveAttack;
            float release = _smoothing.EffectiveRelease;
            if (!_hasPrevEnvelope || _prevVowels is null)
            {
                _prevVowels = (float[])rawVowels.Clone();
                _prevMouthOpen = rawOpen;
                _hasPrevEnvelope = true;
            }
            else
            {
                for (int i = 0; i < 5; i++)
                {
                    float a = rawVowels[i] >= _prevVowels[i] ? attack : release;
                    rawVowels[i] = ClampWeight01(_prevVowels[i] + a * (rawVowels[i] - _prevVowels[i]));
                    _prevVowels[i] = rawVowels[i];
                }
                float ao = rawOpen >= _prevMouthOpen ? attack : release;
                rawOpen = ClampWeight01(_prevMouthOpen + ao * (rawOpen - _prevMouthOpen));
                _prevMouthOpen = rawOpen;
            }
        }

        if (!capability.HasLipSync || (capability.SupportedVowels.Count == 0 && !capability.HasMouthOpenChannel))
        {
            return new StageVisemePacket(
                StageVisemePacket.CurrentProtocolVersion,
                safeId,
                safeTs,
                VoiceExpressionOutputMode.SubtitleOnly,
                new Dictionary<string, float>(0, StringComparer.OrdinalIgnoreCase),
                null,
                0f,
                NeedsSubtitleOnly: true);
        }

        if (capability.SupportedVowels.Count >= 2)
        {
            var map = new Dictionary<string, float>(capability.SupportedVowels.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 5; i++)
            {
                string vn = VoiceVisemeCapabilityProfile.StandardVrmVowels[i];
                AddVowelIfSupported(map, capability, vn, rawVowels[i]);
            }
            string? dominant = FindDominantVowel(rawVowels[0], rawVowels[1], rawVowels[2], rawVowels[3], rawVowels[4], capability.SupportedVowels);
            return new StageVisemePacket(
                StageVisemePacket.CurrentProtocolVersion,
                safeId,
                safeTs,
                VoiceExpressionOutputMode.VrmFiveVowels,
                map,
                dominant,
                rawOpen,
                NeedsSubtitleOnly: false);
        }

        string singleCh = capability.SupportedVowels.Count == 1
            ? capability.SupportedVowels.First()
            : (capability.SupportedChannels.Contains("jawOpen") && !capability.MissingChannels.Contains("jawOpen")
                ? "jawOpen"
                : "mouthOpen");
        return new StageVisemePacket(
            StageVisemePacket.CurrentProtocolVersion,
            safeId,
            safeTs,
            VoiceExpressionOutputMode.MouthOpenness,
            new Dictionary<string, float>(1, StringComparer.OrdinalIgnoreCase) { [singleCh] = rawOpen },
            rawOpen >= 0.05f ? (capability.SupportedVowels.Count == 1 ? singleCh : "aa") : null,
            rawOpen,
            NeedsSubtitleOnly: false);
    }

    internal static (float Aa, float Ih, float Ou, float Ee, float Oh, float EffectiveOpen) ProjectArkitToVrmVowels(ReadOnlySpan<float> w)
    {
        float jawOpen = w[IdxJawOpen];
        float mouthClose = w[IdxMouthClose];
        float funnel = w[IdxMouthFunnel];
        float pucker = w[IdxMouthPucker];
        float smile = 0.5f * (w[IdxMouthSmileL] + w[IdxMouthSmileR]);
        float stretch = 0.5f * (w[IdxMouthStretchL] + w[IdxMouthStretchR]);
        float press = 0.5f * (w[IdxMouthPressL] + w[IdxMouthPressR]);
        float lipPart = 0.25f * (w[IdxMouthLowerDownL] + w[IdxMouthLowerDownR] + w[IdxMouthUpperUpL] + w[IdxMouthUpperUpR]);

        float effectiveOpen = ClampWeight01(jawOpen - 0.55f * mouthClose - 0.30f * press);

        float aa = ClampWeight01(effectiveOpen * 0.85f + lipPart * 0.30f - pucker * 0.45f - funnel * 0.30f - stretch * 0.25f);
        float ih = ClampWeight01(stretch * 0.85f + smile * 0.25f * (effectiveOpen + lipPart) - pucker * 0.50f - funnel * 0.40f);
        float ou = ClampWeight01(pucker * 0.90f + funnel * 0.20f - stretch * 0.45f - effectiveOpen * 0.15f);
        float ee = ClampWeight01(lipPart * 0.60f + effectiveOpen * 0.35f + stretch * 0.35f - pucker * 0.45f - funnel * 0.35f);
        float oh = ClampWeight01(funnel * 0.80f + effectiveOpen * 0.35f - stretch * 0.40f - pucker * 0.35f);

        return (aa, ih, ou, ee, oh, effectiveOpen);
    }

    private static void AddVowelIfSupported(
        Dictionary<string, float> target,
        VoiceVisemeCapabilityProfile cap,
        string vowel,
        float value)
    {
        if (cap.SupportedVowels.Contains(vowel) && !cap.MissingChannels.Contains(vowel))
            target[vowel] = ClampWeight01(value);
    }

    private static string? FindDominantVowel(
        float aa, float ih, float ou, float ee, float oh,
        IReadOnlySet<string>? allowed)
    {
        const float threshold = 0.05f;
        string? best = null;
        float bestVal = threshold;

        void Consider(string name, float val)
        {
            if (allowed is not null && !allowed.Contains(name)) return;
            if (val > bestVal)
            {
                bestVal = val;
                best = name;
            }
        }

        Consider("aa", aa);
        Consider("ih", ih);
        Consider("ou", ou);
        Consider("ee", ee);
        Consider("oh", oh);
        return best;
    }

    private static bool TryParseSingleFrame(JsonElement obj, string[]? headerNames, out Audio2FaceFrame frame)
    {
        frame = null!;
        var arr = new float[Arkit52Catalog.ChannelCount];
        bool hasWeights = false;

        string[]? localNames = ReadOptionalStringArray(obj, "blendshapeNames", "blendShapeNames", "bsNames", "names") ?? headerNames;

        if (TryGetPropertyIgnoreCase(obj, out var bsEl, "blendShapes", "blendshapes", "bsWeights", "weights"))
        {
            if (bsEl.ValueKind == JsonValueKind.Object)
            {
                hasWeights = true;
                foreach (var prop in bsEl.EnumerateObject())
                {
                    if (TryGetCanonicalIndex(prop.Name, out int idx) && TryReadFloat(prop.Value, out float fv))
                        arr[idx] = ClampWeight01(fv);
                }
            }
            else if (bsEl.ValueKind == JsonValueKind.Array)
            {
                hasWeights = true;
                int i = 0;
                foreach (var item in bsEl.EnumerateArray())
                {
                    if (TryReadFloat(item, out float fv))
                    {
                        float clamped = ClampWeight01(fv);
                        if (localNames is not null && i < localNames.Length)
                        {
                            if (TryGetCanonicalIndex(localNames[i], out int mappedIdx))
                                arr[mappedIdx] = clamped;
                        }
                        else if (i < Arkit52Catalog.ChannelCount)
                        {
                            arr[i] = clamped;
                        }
                    }
                    i++;
                }
            }
        }

        if (!hasWeights)
            return false;

        long tsUs = ReadTimestampUs(obj);
        Audio2EmotionWeights? emotion = ReadEmotions(obj);
        frame = new Audio2FaceFrame(tsUs, arr, emotion);
        return true;
    }

    private static long ReadTimestampUs(JsonElement obj)
    {
        if (TryGetPropertyIgnoreCase(obj, out var usEl, "timestampUs", "timeUs") && TryReadDouble(usEl, out double us))
            return Math.Max(0L, (long)Math.Round(us));
        if (TryGetPropertyIgnoreCase(obj, out var msEl, "timestampMs", "timeMs") && TryReadDouble(msEl, out double ms))
            return Math.Max(0L, (long)Math.Round(ms * 1_000.0));
        if (TryGetPropertyIgnoreCase(obj, out var secEl, "timeCode", "timecode", "timestampSec", "timeSec", "timestamp", "time") && TryReadDouble(secEl, out double sec))
            return Math.Max(0L, (long)Math.Round(sec * 1_000_000.0));
        return 0L;
    }

    private static Audio2EmotionWeights? ReadEmotions(JsonElement obj)
    {
        if (!TryGetPropertyIgnoreCase(obj, out var emoEl, "emotions", "audio2Emotion", "emotionWeights") || emoEl.ValueKind != JsonValueKind.Object)
            return null;

        var dict = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in emoEl.EnumerateObject())
        {
            string norm = NormalizeKey(prop.Name);
            if (CanonicalEmotionSet.Contains(norm) && TryReadFloat(prop.Value, out float fv))
                dict[norm] = ClampWeight01(fv);
        }
        return dict.Count > 0 ? new Audio2EmotionWeights(dict) : null;
    }

    private static Audio2EmotionWeights? SanitizeEmotions(IReadOnlyDictionary<string, float>? emotions)
    {
        if (emotions is null || emotions.Count == 0) return null;
        var dict = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in emotions)
        {
            string norm = NormalizeKey(kv.Key);
            if (CanonicalEmotionSet.Contains(norm))
                dict[norm] = ClampWeight01(kv.Value);
        }
        return dict.Count > 0 ? new Audio2EmotionWeights(dict) : null;
    }

    private static string[]? ReadOptionalStringArray(JsonElement obj, params string[] names)
    {
        if (!TryGetPropertyIgnoreCase(obj, out var arrEl, names) || arrEl.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<string>(arrEl.GetArrayLength());
        foreach (var item in arrEl.EnumerateArray())
            list.Add(item.ValueKind == JsonValueKind.String ? (item.GetString() ?? string.Empty) : string.Empty);
        return list.Count > 0 ? list.ToArray() : null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, out JsonElement value, params string[] candidates)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                if (string.Equals(prop.Name, candidates[i], StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static bool TryReadFloat(JsonElement el, out float value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d))
        {
            value = (float)d;
            return true;
        }
        if (el.ValueKind == JsonValueKind.String && float.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            value = parsed;
            return true;
        }
        value = 0f;
        return false;
    }

    private static bool TryReadDouble(JsonElement el, out double value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d) && double.IsFinite(d))
        {
            value = d;
            return true;
        }
        if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }
        value = 0.0;
        return false;
    }

    private static int RequireIndex(string canonicalName)
    {
        if (!TryGetCanonicalIndex(canonicalName, out int idx))
            throw new InvalidOperationException($"Missing canonical ARKit channel '{canonicalName}'.");
        return idx;
    }
}
