using System.Runtime.InteropServices;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class ScoreV5Tests
{
    private static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var legacy = AnimeSkillCatalog.AllPacks.Where(p => p.CharacterId != "dawn").ToArray();
        Check(legacy.Length == 56, "Expected all 56 legacy skill pairs");
        var variants = new HashSet<int>();
        var timings = new HashSet<(float, float)>();
        var families = new HashSet<VfxMacroArchetype>();
        foreach (var pack in legacy)
        {
            foreach (var skill in new[] { pack.BasicSkill, pack.UltimateSkill })
            {
                var p = PerformanceProfiles.Resolve(skill);
                Check(p.Variant > 0 && variants.Add(p.Variant), $"Missing or duplicate score: {skill.SkillId}");
                Check(timings.Add((p.DurationSec, p.ImpactSec)), $"Repeated rhythm: {skill.SkillId}");
                Check(VrmaVmdMotionLoader.BuiltinClips.ContainsKey(p.ClipId), $"Unknown motion: {p.ClipId}");
                Check(p.Weapon == skill.Weapon, $"Changed equipment: {skill.SkillId}");
                if (skill.IsUltimate)
                {
                    Check(p.DurationSec is >= 4 and <= 6 && p.ImpactSec / p.DurationSec is > .4f and < .7f,
                        $"Ultimate timing: {skill.SkillId}");
                    CheckCamera(skill.Archetype, p);
                    if (families.Add(skill.Archetype)) CheckSound(skill, p.DurationSec, p.ImpactSec);
                }
                else
                {
                    Check(p.ClipId != skill.MotionClipId && p.DurationSec is >= .55f and <= 1.35f &&
                        p.ImpactSec is >= .15f and <= .65f && p.ImpactSec < p.DurationSec - .2f,
                        $"Basic action or local timing: {skill.SkillId}");
                }
            }
        }
        Check(variants.Count == 112 && families.Count == 10, "Missing legacy score or camera family");
        var neutral = new PerformanceProfile("skill_domain", SummonWeaponKind.None, 5, 2.5f, 0);
        Check(families.Select(a => PerformanceProfiles.Camera(a, neutral, 2.5f)).Distinct().Count() == 10,
            "Camera families need distinct impact compositions even without variant offsets");

        var original = legacy[0].UltimateSkill;
        var imported = original with
        {
            MotionClipId = "user-motion",
            Weapon = SummonWeaponKind.WoodenSword,
            DurationSec = 15,
            ImpactNormTime = .05f,
            PrimaryHex = "#107977"
        };
        Check(AnimeSkillCatalog.TryDecodeSkillCode(AnimeSkillCatalog.EncodeSkillCode(imported), out var decoded, out _)
            && decoded is not null && decoded.PrimaryHex == imported.PrimaryHex, "FTCS1 round trip");
        Check(PassThrough(decoded!, true), "Explicit FTCS1 must win even when its ID matches a preset");
        Check(PassThrough(imported with { SkillId = "user_cut" }, false) &&
            PassThrough(AnimeSkillCatalog.GravityCollapseSandboxSkill, false), "Unknown or sandbox score remapped");
        foreach (var id in new[] { "dawn_q", "dawn_2", "dawn_3", "dawn_combo", "dawn_r" })
            Check(PassThrough(original with { SkillId = id }, false), $"Timeline owns {id}");

        var dawn = original with
        {
            SkillId = "dawn_r",
            Sfx = VfxSfxPreset.KatanaSlash,
            Weapon = SummonWeaponKind.Katana,
            Archetype = VfxMacroArchetype.DimensionScreenSplit
        };
        CheckSound(dawn, 5.2f, 2.92f);
        var local = dawn with { IsUltimate = false };
        CheckSound(local with { SkillId = "dawn_combo" }, 2.55f, .30f, 1.02f, 2.08f);
        CheckSound(local with { SkillId = "dawn_q" }, .65f, .30f);
        CheckSound(local with { SkillId = "dawn_2" }, .78f, .37f);
        CheckSound(local with { SkillId = "dawn_3" }, 1.12f, .65f);
        CheckSound(original, 1f, .05f); // very little lead-in; no padding or late contact
        CheckVolumeAndLifetime(legacy[0].BasicSkill);
    }

    private static bool PassThrough(SkillVfxDescriptor s, bool custom)
    {
        var p = PerformanceProfiles.Resolve(s, custom);
        return p.ClipId == s.MotionClipId && p.Weapon == s.Weapon && p.DurationSec == s.DurationSec &&
            Math.Abs(p.ImpactSec - s.DurationSec * s.ImpactNormTime) < .00001f;
    }

    private static void CheckCamera(VfxMacroArchetype family, PerformanceProfile p)
    {
        Shot At(float t) => PerformanceProfiles.Camera(family, p, t);
        var last = At(0);
        Check(last == At(-1) && At(p.DurationSec) == At(p.DurationSec + 1), "Unbounded camera time");
        bool cut = false, detail = false, wide = false;
        int holds = 0;
        for (int i = 1; i <= 500; ++i)
        {
            var shot = At(i / 500f * p.DurationSec);
            Check(shot.Zoom is >= .45f and <= 2.5f && shot.TargetY is >= -.5f and <= .3f &&
                Math.Abs(shot.OffsetX) <= .2f && Math.Abs(shot.Roll) <= 10 &&
                Math.Abs(shot.Yaw) <= 80 && Math.Abs(shot.Pitch) <= 25, $"Framing: {family} {shot}");
            cut |= Math.Abs(shot.Zoom - last.Zoom) > .35f;
            detail |= shot.Zoom > 1.6f && shot.TargetY >= .14f;
            wide |= shot.Zoom < .62f && shot.TargetY <= -.3f;
            if (shot == last) ++holds;
            last = shot;
        }
        Check(cut && detail && wide && holds >= 45, $"Missing cut, hold or change of scale: {family}");
        Check(At(p.ImpactSec) == At(p.ImpactSec + .04f), $"Contact should hold: {family}");
    }

    private static void CheckSound(SkillVfxDescriptor skill, float duration, params float[] hits)
    {
        using var audio = new PerformanceAudio(skill, duration, hits[^1], 1f);
        var w = audio.Wave;
        Check(w.AsSpan(0, 4).SequenceEqual("RIFF"u8) && w.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8) &&
            w.AsSpan(36, 4).SequenceEqual("data"u8) && BitConverter.ToInt32(w, 4) == w.Length - 8 &&
            BitConverter.ToInt32(w, 40) == w.Length - 44 && BitConverter.ToInt16(w, 20) == 1 &&
            BitConverter.ToInt16(w, 22) == 2 && BitConverter.ToInt32(w, 24) == 48000 &&
            BitConverter.ToInt32(w, 28) == 192000 && BitConverter.ToInt16(w, 32) == 4 &&
            BitConverter.ToInt16(w, 34) == 16 && w.Length == 44 + 4 * (int)MathF.Round(48000 * duration),
            $"Invalid stereo PCM export: {skill.SkillId}");
        var samples = MemoryMarshal.Cast<byte, short>(w.AsSpan(44));
        int peak = 0, side = 0;
        for (int i = 0; i < samples.Length; i += 2)
        {
            peak = Math.Max(peak, Math.Max(Math.Abs((int)samples[i]), Math.Abs((int)samples[i + 1])));
            side = Math.Max(side, Math.Abs(samples[i] - samples[i + 1]));
        }
        Check(peak is > 4000 and < 32767 && side > 200, $"Silent, clipped or mono mix: {skill.SkillId}");
        Check(samples[0] == 0 && samples[1] == 0 && samples[^2] == 0 && samples[^1] == 0, "Edge click");
        foreach (float hit in hits)
        {
            double contact = Rms(w, hit, .016f), before = Rms(w, hit - .018f, .016f);
            Check(contact > Math.Max(1500, before * 1.7),
                $"Misplaced contact {skill.SkillId}@{hit}: {before:F0} -> {contact:F0}");
        }
        Check(Rms(w, hits[0] * .5f, .02f) > 10 && Rms(w, duration - .12f, .04f) > 10,
            $"Missing lead or tail: {skill.SkillId}");
    }

    private static double Rms(byte[] wave, float at, float duration)
    {
        int count = (int)MathF.Round(duration * 48000);
        var pcm = MemoryMarshal.Cast<byte, short>(wave.AsSpan(44 + (int)MathF.Round(at * 48000) * 4, count * 4));
        double sum = 0;
        foreach (int sample in pcm) sum += sample * sample;
        return Math.Sqrt(sum / pcm.Length);
    }

    private static void CheckVolumeAndLifetime(SkillVfxDescriptor s)
    {
        using var full = new PerformanceAudio(s, .8f, .3f, 1);
        using var half = new PerformanceAudio(s, .8f, .3f, .5f);
        using var mute = new PerformanceAudio(s, .8f, .3f, 0);
        using var replay = new PerformanceAudio(s, .8f, .3f, 1);
        Check(full.Wave.AsSpan().SequenceEqual(replay.Wave), "Offline renders should be deterministic");
        Check(Math.Abs(Rms(half.Wave, .3f, .05f) / Rms(full.Wave, .3f, .05f) - .5) < .002, "Volume gain");
        Check(!mute.Wave.AsSpan(44).ContainsAnyExcept((byte)0), "Muted export not silent");
        full.Play(.8f); // expired seek must not restart
        full.Stop();
        full.Stop();
        full.Dispose();
        full.Dispose();
        full.Play();
        full.Stop();
        Check(full.Wave.AsSpan().SequenceEqual(replay.Wave), "Stop / Dispose invalidated export");
    }
}
