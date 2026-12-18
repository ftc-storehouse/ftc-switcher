using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher.True3D;

/// <summary>
/// The 9 canonical tracks of a versioned stage work (see 02-角色与演出制作规范 §4).
/// Master clock drives camera, lighting, audio, and one-shot events; the Time track scales only
/// explicitly targeted clips without halting the master clock.
/// </summary>
internal enum NineTrackKind
{
    Motion = 0,
    Expression = 1,
    Weapon = 2,
    Vfx = 3,
    Camera = 4,
    Lighting = 5,
    Time = 6,
    DesktopInteraction = 7,
    Audio = 8
}

internal enum ExpressionBlendMode
{
    Override = 0,
    Additive = 1
}

internal enum VfxOcclusionMode
{
    DepthTested = 0,
    OverlayFront = 1,
    BackdropBehind = 2,
    SplitFrontBack = 3
}

internal enum AudioBusKind
{
    Ambience = 0,
    Voice = 1,
    Impact = 2,
    Music = 3
}

internal sealed record MotionTrackClip(
    string Id,
    long StartUs,
    long EndUs,
    string ClipRef,
    string BoneMask = "full_body",
    long BlendInUs = 100_000,
    long BlendOutUs = 120_000,
    string? ContactMarker = null,
    bool Loop = false,
    int LayerPriority = 0);

internal sealed record ExpressionTrackSegment(
    string Id,
    long StartUs,
    long EndUs,
    string Channel,
    float Value,
    ExpressionBlendMode BlendMode = ExpressionBlendMode.Override);

internal sealed record WeaponTrackSegment(
    string Id,
    long StartUs,
    long EndUs,
    string Slot,
    SummonWeaponKind WeaponKind,
    bool Visible = true,
    string? MorphVariant = null,
    bool EmitBladeTrail = false);

internal sealed record VfxTrackCue(
    string Id,
    long StartUs,
    long EndUs,
    string AssetRef,
    string Anchor,
    string? MarkerRef = null,
    string? FallbackAssetRef = null,
    VfxOcclusionMode OcclusionMode = VfxOcclusionMode.DepthTested,
    int MaxParticles = 1200);

internal sealed record CameraTrackSegment(
    string Id,
    long StartUs,
    long EndUs,
    string Framing,
    float YawDeg,
    float PitchDeg,
    float Zoom,
    float TargetY = 0f,
    float OffsetX = 0f,
    float RollDeg = 0f,
    float ShakeIntensity = 0f,
    bool DisableShakeWhenReducedMotion = true,
    bool IsCut = true);

internal sealed record LightingTrackSegment(
    string Id,
    long StartUs,
    long EndUs,
    string KeyLightHex,
    string RimLightHex,
    float Exposure = 1f,
    float BackdropBrightness = 1f,
    bool StageOnly = true,
    bool IsFlash = false,
    bool DisableFlashWhenReducedMotion = true);

/// <summary>
/// Local time-scaling segment using exact integer parts-per-million (<see cref="RatePpm"/>):
/// 1_000_000 = 1.0x normal speed, 500_000 = 0.5x slow motion, 0 = hit-stop freeze.
/// </summary>
internal sealed record TimeTrackSegment(
    string Id,
    long StartUs,
    long EndUs,
    string TargetId,
    long RatePpm,
    bool IsHitStop = false);

/// <summary>
/// Read-only synthetic desktop interaction segment. Never touches real files, windows, or icons.
/// </summary>
internal sealed record DesktopInteractionSegment(
    string Id,
    long StartUs,
    long EndUs,
    FileDestructionMode Mode,
    string SyntheticPlaneId,
    string Anchor = "desktop.plane",
    long? RestoreAtUs = null,
    bool SyntheticOnly = true);

internal sealed record AudioTrackCue(
    string Id,
    long StartUs,
    long EndUs,
    string CueRef,
    AudioBusKind Bus,
    string? MarkerRef = null,
    float Volume01 = 1f,
    long FadeInUs = 0,
    long FadeOutUs = 0,
    bool StopOnCancel = true);

internal sealed record TimelineOneShotEvent(
    string EventId,
    long TimeUs,
    NineTrackKind Track,
    string EventType,
    string TargetRef,
    string? Anchor = null,
    string? MarkerName = null,
    bool IsAudio = false,
    bool Cancelable = true);

internal sealed record NineTrackSample(
    long MasterUs,
    IReadOnlyList<MotionTrackClip> ActiveMotions,
    IReadOnlyList<ExpressionTrackSegment> ActiveExpressions,
    IReadOnlyList<WeaponTrackSegment> ActiveWeapons,
    IReadOnlyList<VfxTrackCue> ActiveVfx,
    CameraTrackSegment? ActiveCamera,
    float EffectiveCameraShake,
    LightingTrackSegment? ActiveLighting,
    bool EffectiveLightingFlash,
    IReadOnlyList<TimeTrackSegment> ActiveTimeSegments,
    IReadOnlyList<DesktopInteractionSegment> ActiveDesktopInteractions,
    IReadOnlyList<AudioTrackCue> ActiveAudio,
    bool AudioMuted);

internal sealed record NineTrackWork(
    string Schema,
    string WorkId,
    string Title,
    string CharacterId,
    long DurationUs,
    Dictionary<string, long> MarkersUs,
    IReadOnlyList<MotionTrackClip> Motion,
    IReadOnlyList<ExpressionTrackSegment> Expression,
    IReadOnlyList<WeaponTrackSegment> Weapon,
    IReadOnlyList<VfxTrackCue> Vfx,
    IReadOnlyList<CameraTrackSegment> Camera,
    IReadOnlyList<LightingTrackSegment> Lighting,
    IReadOnlyList<TimeTrackSegment> Time,
    IReadOnlyList<DesktopInteractionSegment> DesktopInteraction,
    IReadOnlyList<AudioTrackCue> Audio,
    string? LegacySourceCode = null,
    bool IsReadOnlyUpgrade = false,
    int? ManualEquipOrder = null)
{
    public const string CurrentSchema = "ftcskill/v2";
    public const long MicrosPerSecond = 1_000_000L;
    public const long RateOneX = 1_000_000L;

    /// <summary>
    /// Per P-03 / 02 §4, the first Forge editor exposes only Motion, VFX, and Camera as editable;
    /// the remaining six tracks are populated via explicit templates.
    /// </summary>
    public static readonly IReadOnlySet<NineTrackKind> ForgeFirstEditionEditableTracks =
        new HashSet<NineTrackKind> { NineTrackKind.Motion, NineTrackKind.Vfx, NineTrackKind.Camera };

    public StageWorkManifest ToStageWorkManifest()
    {
        var defaultMotion = Motion.Count > 0 ? Motion[0].ClipRef : "idle_base";
        var primaryAudio = Audio.FirstOrDefault(a => a.Bus == AudioBusKind.Impact)?.CueRef
            ?? (Audio.Count > 0 ? Audio[0].CueRef : null);
        return new StageWorkManifest(
            Schema: Schema,
            CharacterId: CharacterId,
            DefaultMotionId: defaultMotion,
            DurationUs: DurationUs,
            MarkersUs: new Dictionary<string, long>(MarkersUs, StringComparer.Ordinal),
            AudioCueId: primaryAudio);
    }

    /// <summary>
    /// Compiles all deterministic one-shot events across the 9 tracks and named markers,
    /// sorted by <c>(TimeUs, Track, EventId)</c>.
    /// </summary>
    public IReadOnlyList<TimelineOneShotEvent> CompileOneShotEvents()
    {
        var events = new List<TimelineOneShotEvent>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(TimelineOneShotEvent ev)
        {
            if (seen.Add(ev.EventId))
                events.Add(ev);
        }

        foreach (var kv in MarkersUs.OrderBy(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
        {
            Add(new($"marker:{kv.Key}", kv.Value, NineTrackKind.Time, "marker", kv.Key, MarkerName: kv.Key));
        }

        foreach (var m in Motion)
        {
            Add(new($"motion:start:{m.Id}", m.StartUs, NineTrackKind.Motion, "motion_start", m.ClipRef, MarkerName: m.ContactMarker));
        }

        foreach (var w in Weapon)
        {
            Add(new($"weapon:seg:{w.Id}", w.StartUs, NineTrackKind.Weapon, w.Visible ? "weapon_show" : "weapon_hide",
                w.WeaponKind.ToString(), Anchor: w.Slot));
        }

        foreach (var v in Vfx)
        {
            Add(new($"vfx:cue:{v.Id}", v.StartUs, NineTrackKind.Vfx, "vfx_spawn", v.AssetRef,
                Anchor: v.Anchor, MarkerName: v.MarkerRef));
        }

        foreach (var c in Camera)
        {
            if (c.IsCut)
                Add(new($"camera:cut:{c.Id}", c.StartUs, NineTrackKind.Camera, "camera_cut", c.Framing));
        }

        foreach (var l in Lighting)
        {
            if (l.IsFlash)
                Add(new($"lighting:flash:{l.Id}", l.StartUs, NineTrackKind.Lighting, "lighting_flash", l.KeyLightHex));
        }

        foreach (var d in DesktopInteraction)
        {
            if (d.Mode != FileDestructionMode.None)
            {
                Add(new($"desktop:fx:{d.Id}", d.StartUs, NineTrackKind.DesktopInteraction, "desktop_fx",
                    d.Mode.ToString(), Anchor: d.Anchor));
                if (d.RestoreAtUs is long restoreUs && restoreUs >= d.StartUs && restoreUs < DurationUs)
                {
                    Add(new($"desktop:restore:{d.Id}", restoreUs, NineTrackKind.DesktopInteraction, "desktop_restore",
                        d.SyntheticPlaneId, Anchor: d.Anchor));
                }
            }
        }

        foreach (var a in Audio)
        {
            Add(new($"audio:cue:{a.Id}", a.StartUs, NineTrackKind.Audio, "audio_play", a.CueRef,
                MarkerName: a.MarkerRef, IsAudio: true, Cancelable: a.StopOnCancel));
        }

        events.Sort(static (x, y) =>
        {
            int c = x.TimeUs.CompareTo(y.TimeUs);
            if (c != 0) return c;
            c = x.Track.CompareTo(y.Track);
            if (c != 0) return c;
            return StringComparer.Ordinal.Compare(x.EventId, y.EventId);
        });

        return events;
    }

    /// <summary>
    /// Integrates local clip time for <paramref name="targetId"/> up to <paramref name="masterUs"/>
    /// using exact 128-bit integer arithmetic so hit-stops and slow-motion never drift or stall
    /// untargeted tracks (audio, camera, lighting, events).
    /// </summary>
    public long EvaluateLocalTrackTimeUs(string targetId, long masterUs)
    {
        long clamped = Math.Clamp(masterUs, 0L, DurationUs);
        if (clamped == 0L || Time.Count == 0 || string.IsNullOrWhiteSpace(targetId))
            return clamped;

        var matching = new List<TimeTrackSegment>();
        for (int i = 0; i < Time.Count; i++)
        {
            var seg = Time[i];
            if ((string.Equals(seg.TargetId, targetId, StringComparison.Ordinal) || seg.TargetId == "*")
                && seg.EndUs > 0 && seg.StartUs < clamped && seg.EndUs > seg.StartUs)
            {
                matching.Add(seg);
            }
        }

        if (matching.Count == 0)
            return clamped;

        var boundaries = new SortedSet<long> { 0L, clamped };
        foreach (var seg in matching)
        {
            boundaries.Add(Math.Clamp(seg.StartUs, 0L, clamped));
            boundaries.Add(Math.Clamp(seg.EndUs, 0L, clamped));
        }

        Int128 scaledPpmUs = 0;
        long? prev = null;
        foreach (var point in boundaries)
        {
            if (prev is long a && point > a)
            {
                Int128 ratePpm = RateOneX;
                for (int i = 0; i < matching.Count; i++)
                {
                    var seg = matching[i];
                    if (seg.StartUs <= a && seg.EndUs >= point)
                    {
                        long segRate = Math.Max(0L, seg.RatePpm);
                        ratePpm = (ratePpm * segRate) / RateOneX;
                        if (ratePpm == 0) break;
                    }
                }
                scaledPpmUs += (Int128)(point - a) * ratePpm;
            }
            prev = point;
        }

        return (long)(scaledPpmUs / RateOneX);
    }

    public NineTrackSample Sample(long masterUs, bool reducedMotion = false, bool reducedFlash = false, bool audioMuted = false)
    {
        long t = Math.Clamp(masterUs, 0L, DurationUs);
        bool InRange(long startUs, long endUs) =>
            t >= startUs && (t < endUs || (t == DurationUs && endUs == DurationUs && startUs < endUs));

        var motions = Motion.Where(m => InRange(m.StartUs, m.EndUs)).ToArray();
        var exprs = Expression.Where(e => InRange(e.StartUs, e.EndUs)).ToArray();
        var weapons = Weapon.Where(w => InRange(w.StartUs, w.EndUs)).ToArray();
        var vfx = Vfx.Where(v => InRange(v.StartUs, v.EndUs)).ToArray();
        var camera = Camera.LastOrDefault(c => InRange(c.StartUs, c.EndUs));
        var lighting = Lighting.LastOrDefault(l => InRange(l.StartUs, l.EndUs));
        var timeSegs = Time.Where(ts => InRange(ts.StartUs, ts.EndUs)).ToArray();
        var desktop = DesktopInteraction.Where(d => InRange(d.StartUs, d.EndUs)).ToArray();
        var audio = audioMuted ? Array.Empty<AudioTrackCue>() : Audio.Where(a => InRange(a.StartUs, a.EndUs)).ToArray();

        float shake = camera is null ? 0f : (reducedMotion && camera.DisableShakeWhenReducedMotion ? 0f : camera.ShakeIntensity);
        bool flash = lighting is { IsFlash: true } && !(reducedFlash && lighting.DisableFlashWhenReducedMotion);

        return new NineTrackSample(
            t, motions, exprs, weapons, vfx, camera, shake, lighting, flash, timeSegs, desktop, audio, audioMuted);
    }
}

/// <summary>
/// Stateful integer-microsecond playback instance for a <see cref="NineTrackWork"/>.
/// Guarantees half-open <c>[startUs, endUs)</c> one-shot event dispatch, strictly once per
/// <see cref="PlayInstanceId"/>, silent non-dispatching <see cref="Seek"/>, and complete freeze
/// when <see cref="Paused"/> or <see cref="IsCancelled"/>.
/// </summary>
internal sealed class NineTrackClockPlayer
{
    private readonly IReadOnlyList<TimelineOneShotEvent> _events;
    private readonly HashSet<string> _firedEventIds = new(StringComparer.Ordinal);

    public NineTrackWork Work { get; }
    public string PlayInstanceId { get; private set; }
    public long PositionUs { get; private set; }
    public bool Paused { get; private set; }
    public bool IsCancelled { get; private set; }
    public bool IsScrubbingMuted { get; private set; }
    public bool RequiresPhysicsReset { get; private set; }
    public bool StopAllAudioRequested { get; private set; }
    public bool IsCompleted => PositionUs >= Work.DurationUs;
    public int FiredEventCount => _firedEventIds.Count;
    public IReadOnlyList<TimelineOneShotEvent> CompiledEvents => _events;

    public NineTrackClockPlayer(NineTrackWork work, string? playInstanceId = null)
    {
        Work = work ?? throw new ArgumentNullException(nameof(work));
        PlayInstanceId = string.IsNullOrWhiteSpace(playInstanceId) ? Guid.NewGuid().ToString("N") : playInstanceId.Trim();
        _events = work.CompileOneShotEvents();
    }

    public bool HasFired(string eventId) => _firedEventIds.Contains(eventId);

    public void Pause() => Paused = true;

    public void Resume()
    {
        if (!IsCancelled)
            Paused = false;
    }

    public void Cancel()
    {
        IsCancelled = true;
        Paused = true;
        StopAllAudioRequested = true;
    }

    public void Restart(string? newPlayInstanceId = null)
    {
        PlayInstanceId = string.IsNullOrWhiteSpace(newPlayInstanceId) ? Guid.NewGuid().ToString("N") : newPlayInstanceId.Trim();
        PositionUs = 0;
        Paused = false;
        IsCancelled = false;
        IsScrubbingMuted = false;
        RequiresPhysicsReset = true;
        StopAllAudioRequested = false;
        _firedEventIds.Clear();
    }

    /// <summary>
    /// Repositions the master clock silently without dispatching crossed events and without
    /// clearing previously fired event IDs for this playback instance.
    /// </summary>
    public void Seek(long targetUs, bool resetPhysics = true)
    {
        PositionUs = Math.Clamp(targetUs, 0L, Work.DurationUs);
        IsScrubbingMuted = true;
        if (resetPhysics)
            RequiresPhysicsReset = true;
    }

    /// <summary>
    /// Advances the master clock by <paramref name="deltaUs"/> and returns all unfired one-shot
    /// events in the half-open interval <c>[prevUs, nextUs)</c>.
    /// </summary>
    public IReadOnlyList<TimelineOneShotEvent> Advance(long deltaUs)
    {
        if (Paused || IsCancelled || deltaUs <= 0 || PositionUs >= Work.DurationUs)
            return Array.Empty<TimelineOneShotEvent>();

        IsScrubbingMuted = false;
        RequiresPhysicsReset = false;

        long startUs = PositionUs;
        long remaining = Work.DurationUs - startUs;
        long endUs = deltaUs > remaining ? Work.DurationUs : startUs + deltaUs;
        PositionUs = endUs;

        List<TimelineOneShotEvent>? fired = null;
        for (int i = 0; i < _events.Count; i++)
        {
            var ev = _events[i];
            if (ev.TimeUs < startUs) continue;
            if (ev.TimeUs >= endUs) break;
            if (_firedEventIds.Add(ev.EventId))
            {
                fired ??= new List<TimelineOneShotEvent>(4);
                fired.Add(ev);
            }
        }

        return fired is null ? Array.Empty<TimelineOneShotEvent>() : fired;
    }

    public long GetLocalTrackTimeUs(string targetId) => Work.EvaluateLocalTrackTimeUs(targetId, PositionUs);

    public NineTrackSample Sample(bool reducedMotion = false, bool reducedFlash = false) =>
        Work.Sample(PositionUs, reducedMotion, reducedFlash, audioMuted: IsScrubbingMuted || IsCancelled || StopAllAudioRequested);
}

internal sealed record FtcsUpgradeResult(
    NineTrackWork Work,
    StageWorkManifest Manifest,
    SkillVfxDescriptor DecodedLegacyDescriptor,
    string OriginalFtcs1Code,
    int? ManualEquipOrder,
    bool IsReadOnlyUpgrade,
    bool UseLegacyPlayerByDefault);

internal sealed record DeterministicExportReport(
    int Fps,
    int AudioSampleRateHz,
    long DurationUs,
    int FrameCount,
    int? ImpactFloorFrame,
    int? ImpactCeilFrame,
    int? ImpactDispatchedFrame,
    long? ImpactAudioSampleOffset,
    int TotalUniqueFiredEvents,
    int DuplicateEventCount,
    string FrameDigestSha256);

/// <summary>
/// Read-only lossless upgrade mapper from legacy <c>FTCS1:</c> skill codes to <c>FTCS2</c>
/// <see cref="NineTrackWork"/> and <see cref="StageWorkManifest"/>, plus canonical 《一羽破晓》
/// work builder and deterministic 60fps / 48kHz verification.
/// </summary>
internal static class FtcsUpgradeMapper
{
    public const string Ftcs1Prefix = "FTCS1:";
    public const string Ftcs2Prefix = "FTCS2:";

    public const long DawnDurationUs = 5_200_000L;
    public const long DawnImpactUs = 2_920_000L;
    public const long DawnHitStopEndUs = 3_060_000L;
    public const string DawnMotionTrackId = "dawn_motion";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static bool TryUpgradeFromFtcs1(
        string? ftcs1Code,
        out FtcsUpgradeResult? result,
        out string error,
        string? characterId = null,
        int? manualEquipOrder = null)
    {
        result = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(ftcs1Code))
        {
            error = "FTCS1 技能码为空。";
            return false;
        }

        string trimmed = ftcs1Code.Trim();
        if (!trimmed.StartsWith(Ftcs1Prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "技能码缺少 FTCS1: 前缀。";
            return false;
        }

        if (!AnimeSkillCatalog.TryDecodeSkillCode(trimmed, out var decoded, out error) || decoded is null)
            return false;

        var work = UpgradeDescriptor(decoded, trimmed, characterId, manualEquipOrder);
        result = new FtcsUpgradeResult(
            Work: work,
            Manifest: work.ToStageWorkManifest(),
            DecodedLegacyDescriptor: decoded,
            OriginalFtcs1Code: trimmed,
            ManualEquipOrder: manualEquipOrder,
            IsReadOnlyUpgrade: true,
            UseLegacyPlayerByDefault: true);
        return true;
    }

    public static NineTrackWork UpgradeDescriptor(
        SkillVfxDescriptor skill,
        string? originalFtcs1Code = null,
        string? characterId = null,
        int? manualEquipOrder = null)
    {
        ArgumentNullException.ThrowIfNull(skill);

        string preservedCode = !string.IsNullOrWhiteSpace(originalFtcs1Code)
            ? originalFtcs1Code.Trim()
            : AnimeSkillCatalog.EncodeSkillCode(skill);

        string resolvedCharId = !string.IsNullOrWhiteSpace(characterId)
            ? characterId.Trim()
            : InferCharacterId(skill.SkillId);

        long durationUs = Math.Max(1L, (long)Math.Round((double)skill.DurationSec * NineTrackWork.MicrosPerSecond, MidpointRounding.AwayFromZero));
        long impactUs = (long)Math.Round((double)durationUs * (double)skill.ImpactNormTime, MidpointRounding.AwayFromZero);
        impactUs = Math.Clamp(impactUs, 0L, Math.Max(0L, durationUs - 1L));

        string workId = string.IsNullOrWhiteSpace(skill.SkillId) ? $"legacy_{resolvedCharId}" : skill.SkillId.Trim();
        string clipRef = string.IsNullOrWhiteSpace(skill.MotionClipId) ? "idle_base" : $"builtin:{skill.MotionClipId.Trim()}";
        string motionId = $"{workId}_motion";

        var markers = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["impact"] = impactUs
        };

        bool hasBlade = skill.Weapon is SummonWeaponKind.Katana or SummonWeaponKind.TwinKatanas
            or SummonWeaponKind.GreatSword or SummonWeaponKind.FireSpear or SummonWeaponKind.WoodenSword;
        string vfxAnchor = hasBlade ? "blade.tip" : (skill.Weapon == SummonWeaponKind.None ? "hand.right" : "weapon.primary");

        var weapons = skill.Weapon == SummonWeaponKind.None
            ? Array.Empty<WeaponTrackSegment>()
            : [new WeaponTrackSegment($"{workId}_weapon", 0, durationUs, "hand.right", skill.Weapon, true, EmitBladeTrail: hasBlade)];

        long vfxEnd = Math.Min(durationUs, Math.Max(impactUs + 240_000L, impactUs + 1L));
        var vfx = new[]
        {
            new VfxTrackCue(
                Id: $"{workId}_vfx_impact",
                StartUs: impactUs,
                EndUs: vfxEnd,
                AssetRef: $"builtin:{skill.PrimarySprite}",
                Anchor: vfxAnchor,
                MarkerRef: "impact",
                FallbackAssetRef: $"builtin:{skill.SecondarySprite}",
                OcclusionMode: VfxOcclusionMode.SplitFrontBack,
                MaxParticles: Math.Clamp(skill.ParticleCount, 1, 3000))
        };

        var timeSegs = new List<TimeTrackSegment>();
        if (skill.EnableBulletTime && durationUs > impactUs + 1_000L)
        {
            long hitStopCap = (long)Math.Round((durationUs - impactUs) * 0.18, MidpointRounding.AwayFromZero);
            long hitStopLen = Math.Min(skill.SkillId == "dawn_r" ? 140_000L : 65_000L, hitStopCap);
            if (hitStopLen > 0)
            {
                timeSegs.Add(new TimeTrackSegment(
                    $"{workId}_hitstop",
                    impactUs,
                    Math.Min(durationUs, impactUs + hitStopLen),
                    motionId,
                    RatePpm: 0,
                    IsHitStop: true));
            }
        }

        var lighting = new List<LightingTrackSegment>
        {
            new($"{workId}_light_base", 0, durationUs, skill.PrimaryHex, skill.SecondaryHex, StageOnly: true, IsFlash: false)
        };
        if (skill.EnableImpactFrame && durationUs > impactUs + 1_000L)
        {
            lighting.Add(new LightingTrackSegment(
                $"{workId}_light_flash",
                impactUs,
                Math.Min(durationUs, impactUs + 115_000L),
                skill.PrimaryHex,
                skill.SecondaryHex,
                Exposure: 1.35f,
                BackdropBrightness: 0.45f,
                StageOnly: true,
                IsFlash: true,
                DisableFlashWhenReducedMotion: true));
        }

        var desktop = skill.FileMode == FileDestructionMode.None
            ? Array.Empty<DesktopInteractionSegment>()
            : [new DesktopInteractionSegment(
                $"{workId}_desktop",
                impactUs,
                durationUs,
                skill.FileMode,
                "synthetic:desktop_plane",
                Anchor: "desktop.plane",
                RestoreAtUs: Math.Max(impactUs, durationUs - 300_000L),
                SyntheticOnly: true)];

        var audio = skill.Sfx == VfxSfxPreset.None
            ? Array.Empty<AudioTrackCue>()
            : [new AudioTrackCue(
                $"{workId}_sfx_impact",
                impactUs,
                durationUs,
                $"builtin:{skill.Sfx}",
                AudioBusKind.Impact,
                MarkerRef: "impact",
                StopOnCancel: true)];

        return new NineTrackWork(
            Schema: NineTrackWork.CurrentSchema,
            WorkId: workId,
            Title: skill.SkillTitle,
            CharacterId: resolvedCharId,
            DurationUs: durationUs,
            MarkersUs: markers,
            Motion: [new MotionTrackClip(motionId, 0, durationUs, clipRef, ContactMarker: "impact")],
            Expression: Array.Empty<ExpressionTrackSegment>(),
            Weapon: weapons,
            Vfx: vfx,
            Camera: [new CameraTrackSegment($"{workId}_cam", 0, durationUs, skill.IsUltimate ? "ultimate_default" : "widget_default",
                0f, 0f, 1f, ShakeIntensity: skill.EnableImpactFrame ? 0.35f : 0.1f, DisableShakeWhenReducedMotion: true, IsCut: false)],
            Lighting: lighting,
            Time: timeSegs,
            DesktopInteraction: desktop,
            Audio: audio,
            LegacySourceCode: preservedCode,
            IsReadOnlyUpgrade: true,
            ManualEquipOrder: manualEquipOrder);
    }

    public static string EncodeFtcs2(NineTrackWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var json = JsonSerializer.Serialize(work, JsonOpts);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return Ftcs2Prefix + b64;
    }

    public static bool TryDecodeFtcs2(string? raw, out NineTrackWork? work, out string error)
    {
        work = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "FTCS2 技能码为空。";
            return false;
        }

        string s = raw.Trim();
        if (!s.StartsWith(Ftcs2Prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "技能码缺少 FTCS2: 前缀。";
            return false;
        }

        try
        {
            string payload = s[Ftcs2Prefix.Length..].Replace('-', '+').Replace('_', '/');
            int mod = payload.Length % 4;
            if (mod != 0) payload += new string('=', 4 - mod);
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            var parsed = JsonSerializer.Deserialize<NineTrackWork>(json, JsonOpts);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Title) || parsed.DurationUs <= 0)
            {
                error = "FTCS2 清单缺少有效标题或时长。";
                return false;
            }
            work = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = $"无法解析 FTCS2 技能码：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Lists tracks/features that would be lost if a v2 <see cref="NineTrackWork"/> were downgraded to <c>FTCS1:</c>.
    /// </summary>
    public static IReadOnlyList<string> AnalyzeDowngradeToFtcs1(NineTrackWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var losses = new List<string>();
        if (work.Motion.Count > 1) losses.Add("motion:多段动作拼接与遮罩将丢失");
        if (work.Expression.Count > 0) losses.Add("expression:表情轨道（眼神/眉眼/口型/叠加模式）将丢失");
        if (work.Weapon.Count > 1 || work.Weapon.Any(w => !string.IsNullOrWhiteSpace(w.MorphVariant)))
            losses.Add("weapon:武器显隐分段与变形轨迹将丢失");
        if (work.Vfx.Count > 1) losses.Add("vfx:多段特效与独立挂点/低配替代将丢失");
        if (work.Camera.Count > 1) losses.Add("camera:自定义分镜与镜头切换将丢失");
        if (work.Lighting.Count > 2) losses.Add("lighting:分段光照与轮廓光曲线将丢失");
        if (work.Time.Count > 1 || work.Time.Any(t => !t.IsHitStop))
            losses.Add("time:自定义慢动作与局部速率曲线将丢失");
        if (work.DesktopInteraction.Count > 1) losses.Add("desktopInteraction:多段桌面合成交互将丢失");
        if (work.Audio.Count > 1 || work.Audio.Any(a => a.Bus != AudioBusKind.Impact))
            losses.Add("audio:多声部混音（环境/台词/音乐）与包络将丢失");
        if (work.MarkersUs.Keys.Any(k => !string.Equals(k, "impact", StringComparison.Ordinal)))
            losses.Add("markers:除 impact 外的自定义命中标记将丢失");
        return losses;
    }

    /// <summary>
    /// Builds the canonical 9-track 《一羽破晓》 work (5_200_000 us total, impact at 2_920_000 us)
    /// aligned with the 8 storyboard intervals in 02-角色与演出制作规范 §5.
    /// </summary>
    public static NineTrackWork CreateDawnUltimateWork() => new(
        Schema: NineTrackWork.CurrentSchema,
        WorkId: "dawn_r",
        Title: "一羽破晓",
        CharacterId: "dawn",
        DurationUs: DawnDurationUs,
        MarkersUs: new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["impact"] = DawnImpactUs
        },
        Motion:
        [
            new MotionTrackClip(DawnMotionTrackId, 0, DawnDurationUs, "builtin:dawn_ultimate", ContactMarker: "impact")
        ],
        Expression:
        [
            new ExpressionTrackSegment("dawn_blink_1", 390_000, 570_000, "blink", 1f, ExpressionBlendMode.Override),
            new ExpressionTrackSegment("dawn_eye_art", 520_000, 1_150_000, "eye_dawn_reflection", 1f, ExpressionBlendMode.Override),
            new ExpressionTrackSegment("dawn_blink_2", 4_546_000, 4_734_000, "blink", 1f, ExpressionBlendMode.Override)
        ],
        Weapon:
        [
            new WeaponTrackSegment("dawn_katana", 1_620_000, 4_190_000, "hand.right", SummonWeaponKind.Katana,
                Visible: true, MorphVariant: "feather_to_blade", EmitBladeTrail: true)
        ],
        Vfx:
        [
            new VfxTrackCue("dawn_feather_intro", 0, 520_000, "builtin:feather_single", "hand.right",
                FallbackAssetRef: "builtin:feather_atlas", OcclusionMode: VfxOcclusionMode.OverlayFront, MaxParticles: 64),
            new VfxTrackCue("dawn_wind_arc", 1_150_000, 2_100_000, "builtin:wind_arc", "hips",
                FallbackAssetRef: "builtin:wind_arc_atlas", OcclusionMode: VfxOcclusionMode.SplitFrontBack, MaxParticles: 240),
            new VfxTrackCue("dawn_impact_arc", DawnImpactUs, 3_200_000, "builtin:dawn_slash_arc", "blade.tip",
                MarkerRef: "impact", FallbackAssetRef: "builtin:dawn_slash_atlas", OcclusionMode: VfxOcclusionMode.DepthTested, MaxParticles: 1200)
        ],
        Camera:
        [
            new CameraTrackSegment("shot_0_feather", 0, 520_000, "half_body_feather", 13f, 4f, 1.24f, -0.045f, 0.09f, 0f, IsCut: true),
            new CameraTrackSegment("shot_1_eye", 520_000, 1_150_000, "eye_closeup", -8f, 1f, 3.02f, 0.225f, -0.06f, -3f, IsCut: true),
            new CameraTrackSegment("shot_2_clasp", 1_150_000, 2_100_000, "wind_orbit", 39f, -7f, 1.03f, -0.24f, 0.13f, 3f, IsCut: true),
            new CameraTrackSegment("shot_3_stance", 2_100_000, 2_640_000, "side_locked", -53f, -6f, 0.44f, -0.93f, -0.11f, 3f, IsCut: true),
            new CameraTrackSegment("shot_4_swing", 2_640_000, DawnImpactUs, "blade_follow", -31f, -6f, 0.71f, -0.64f, -0.17f, -9f, IsCut: true),
            new CameraTrackSegment("shot_5_impact", DawnImpactUs, DawnHitStopEndUs, "impact_silhouette", 16f, -6f, 0.38f, -0.62f, 0.03f, -1f, ShakeIntensity: 0.45f, IsCut: false),
            new CameraTrackSegment("shot_6_wings", DawnHitStopEndUs, 4_200_000, "dawn_wings_wide", 19f, -4f, 0.39f, -0.67f, -0.12f, 2f, IsCut: true),
            new CameraTrackSegment("shot_7_settle", 4_200_000, DawnDurationUs, "palm_settle", -18f, 3f, 1.02f, -0.21f, 0.14f, 0f, IsCut: true)
        ],
        Lighting:
        [
            new LightingTrackSegment("dawn_light_cool", 0, 2_100_000, "#63D9E7", "#E9C782", 1.0f, 0.9f, StageOnly: true),
            new LightingTrackSegment("dawn_light_dim", 2_100_000, DawnImpactUs, "#4CA8C0", "#FFD9B0", 0.85f, 0.65f, StageOnly: true),
            new LightingTrackSegment("dawn_light_impact", DawnImpactUs, DawnHitStopEndUs, "#FFFFFF", "#FFD9B0", 1.45f, 0.25f, StageOnly: true, IsFlash: true, DisableFlashWhenReducedMotion: true),
            new LightingTrackSegment("dawn_light_gold", DawnHitStopEndUs, DawnDurationUs, "#FFE6C4", "#FFD9B0", 1.15f, 1.0f, StageOnly: true)
        ],
        Time:
        [
            new TimeTrackSegment("dawn_hitstop", DawnImpactUs, DawnHitStopEndUs, DawnMotionTrackId, RatePpm: 0, IsHitStop: true)
        ],
        DesktopInteraction:
        [
            new DesktopInteractionSegment("dawn_split", DawnImpactUs, DawnDurationUs, FileDestructionMode.None,
                "synthetic:dawn_sky_plane", Anchor: "desktop.plane", RestoreAtUs: 4_200_000, SyntheticOnly: true)
        ],
        Audio:
        [
            new AudioTrackCue("dawn_bgm_rise", 0, DawnDurationUs, "builtin:dawn_ambience", AudioBusKind.Ambience, Volume01: 0.7f, StopOnCancel: true),
            new AudioTrackCue("dawn_hit_sfx", DawnImpactUs, 3_600_000, "builtin:KatanaSlash", AudioBusKind.Impact, MarkerRef: "impact", Volume01: 1.0f, StopOnCancel: true)
        ],
        IsReadOnlyUpgrade: false);

    public static int ComputeFrameCount(long durationUs, int fps)
    {
        if (durationUs <= 0 || fps <= 0) return 0;
        return (int)(((Int128)durationUs * fps) / NineTrackWork.MicrosPerSecond);
    }

    public static long ComputeFrameTimeUs(int frameIndex, int fps)
    {
        if (frameIndex <= 0 || fps <= 0) return 0;
        return (long)(((Int128)frameIndex * NineTrackWork.MicrosPerSecond) / fps);
    }

    public static long ComputeAudioSampleOffset(long timeUs, int sampleRateHz)
    {
        if (timeUs <= 0 || sampleRateHz <= 0) return 0;
        return (long)(((Int128)timeUs * sampleRateHz) / NineTrackWork.MicrosPerSecond);
    }

    public static (int FloorFrame, int CeilFrame) FindBracketingFrames(long timeUs, int fps)
    {
        if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        Int128 num = (Int128)Math.Max(0L, timeUs) * fps;
        int floor = (int)(num / NineTrackWork.MicrosPerSecond);
        long rem = (long)(num % NineTrackWork.MicrosPerSecond);
        return rem == 0 ? (floor, floor) : (floor, floor + 1);
    }

    public static DeterministicExportReport VerifyOfflineExport(
        NineTrackWork work,
        int fps = 60,
        int audioSampleRateHz = 48_000,
        string impactMarkerName = "impact")
    {
        ArgumentNullException.ThrowIfNull(work);
        int frameCount = ComputeFrameCount(work.DurationUs, fps);
        var player = new NineTrackClockPlayer(work, playInstanceId: $"deterministic:{work.WorkId}:{fps}");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int duplicates = 0;
        int? impactDispatchedFrame = null;
        string impactEventId = $"marker:{impactMarkerName}";
        string primaryMotionId = work.Motion.Count > 0 ? work.Motion[0].Id : string.Empty;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var line = new StringBuilder(192);

        for (int frame = 0; frame < frameCount; frame++)
        {
            long frameStartUs = ComputeFrameTimeUs(frame, fps);
            long frameEndUs = Math.Min(work.DurationUs, ComputeFrameTimeUs(frame + 1, fps));
            var sample = player.Sample();
            long localMotionUs = string.IsNullOrEmpty(primaryMotionId) ? frameStartUs : player.GetLocalTrackTimeUs(primaryMotionId);
            var fired = player.Advance(frameEndUs - frameStartUs);

            line.Clear();
            line.Append(frame).Append('|').Append(frameStartUs).Append('|').Append(localMotionUs)
                .Append('|').Append(sample.ActiveCamera?.Id ?? "-")
                .Append('|').Append(sample.ActiveMotions.Count > 0 ? sample.ActiveMotions[0].ClipRef : "-")
                .Append('|').Append(sample.ActiveWeapons.Count > 0 ? sample.ActiveWeapons[0].WeaponKind.ToString() : "None");

            for (int e = 0; e < fired.Count; e++)
            {
                var ev = fired[e];
                if (!seen.Add(ev.EventId)) duplicates++;
                if (string.Equals(ev.EventId, impactEventId, StringComparison.Ordinal))
                    impactDispatchedFrame ??= frame;
                line.Append(';').Append(ev.EventId).Append('@').Append(ev.TimeUs);
            }
            line.Append('\n');
            hasher.AppendData(Encoding.UTF8.GetBytes(line.ToString()));
        }

        int? impactFloor = null, impactCeil = null;
        long? impactAudioSample = null;
        if (work.MarkersUs.TryGetValue(impactMarkerName, out long impactUs))
        {
            (impactFloor, impactCeil) = FindBracketingFrames(impactUs, fps);
            impactAudioSample = ComputeAudioSampleOffset(impactUs, audioSampleRateHz);
        }

        return new DeterministicExportReport(
            Fps: fps,
            AudioSampleRateHz: audioSampleRateHz,
            DurationUs: work.DurationUs,
            FrameCount: frameCount,
            ImpactFloorFrame: impactFloor,
            ImpactCeilFrame: impactCeil,
            ImpactDispatchedFrame: impactDispatchedFrame,
            ImpactAudioSampleOffset: impactAudioSample,
            TotalUniqueFiredEvents: seen.Count,
            DuplicateEventCount: duplicates,
            FrameDigestSha256: Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant());
    }

    private static string InferCharacterId(string? skillId)
    {
        if (string.IsNullOrWhiteSpace(skillId)) return "custom";
        string s = skillId.Trim();
        if (s.EndsWith("_q", StringComparison.OrdinalIgnoreCase) || s.EndsWith("_r", StringComparison.OrdinalIgnoreCase))
            return s.Length > 2 ? s[..^2] : s;
        return s;
    }
}
