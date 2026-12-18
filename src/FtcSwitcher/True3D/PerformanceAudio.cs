using System.Runtime.InteropServices;
using static System.MathF;

namespace FtcSwitcher.True3D;

// A complete 48 kHz stereo cue. Audition and export use identical PCM.
internal sealed class PerformanceAudio : IDisposable
{
    public byte[] Wave { get; }
    private static readonly object Gate = new();
    private static PerformanceAudio? _active;
    private GCHandle _pin;
    private bool _disposed;
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(IntPtr memory, IntPtr instance, uint flags);

    public PerformanceAudio(SkillVfxDescriptor skill, float durationSec, float impactSec, float volume = .55f, float[]? hits = null)
    {
        int count = (int)Round(48000 * durationSec);
        Wave = new byte[44 + 4 * count];
        Header(Wave, 48000);
        if (volume <= 0) return;
        var pcm = MemoryMarshal.Cast<byte, short>(Wave.AsSpan(44));
        hits ??= skill.SkillId == "dawn_combo" ? [.30f, 1.02f, 2.08f] : [impactSec];
        uint state = 41823;
        float air = 0, wind = 0, grit = 0;
        float key = 440 + 37 * (int)skill.Sfx;
        for (int i = 0; i < count; i++)
        {
            float t = i / 48000f;
            state = unchecked(1664525 * state + 1013904223);
            float n = state / 2147483648f - 1;
            air += .20f * (n - air);
            wind += .020f * (air - wind);
            grit += .64f * (n - grit);
            float pan = .18f * Sin(5 * t);
            float a = .18f * wind + .014f * Sin(Tau * 220 * t) + .008f * Sin(Tau * 329.63f * t);
            if (skill.SkillId == "dawn_r")
            {
                // Eye catchlight, wing sweep, then an open fifth after the held contact.
                float g = t - .83f;
                if (g >= 0) a += .09f * Sin(Tau * 1760 * g) * Exp(-5 * g);
                a += .29f * air * Max(0, 1 - Abs(t - 1.73f) * 2.6f);
                if (t > 3.09f)
                {
                    float u = t - 3.09f;
                    a += Min(1, u * 7) * Exp(-1.28f * u) * (.15f * Sin(Tau * 293.66f * u) + .10f * Sin(Tau * 440 * u) + .064f * Sin(Tau * 739.99f * u) + .11f * air);
                }
            }
            for (int j = 0; j < hits.Length; j++)
            {
                float u = t - hits[j];
                float sweep = Max(0, 1 - Abs(u + .098f) * 6);
                a += sweep * sweep * (.47f * air + .49f * wind + .034f * Sin(Tau * (key * .48f + 310 * u) * u));
                pan += (j % 2 == 0 ? 1 : -1) * .47f * Sin(12 * u) * Max(0, 1 - Abs(u) * 4);
                if (u < 0) continue;
                float f = key * (1 + .18f * j);
                a += .53f * Sin(Tau * (48 * u + 1.6f * (1 - Exp(-68 * u)))) * Exp(-13 * u)
                    + .58f * grit * Exp(-64 * u) + .17f * Sin(Tau * f * 2 * u) * Exp(-10 * u)
                    + .054f * Sin(Tau * f * 3.018f * u) * Exp(-5 * u) + .32f * wind * Exp(-3 * u);
            }
            float env = Min(1, Min(i / 520f, (count - 1 - i) / 2100f));
            float v = env * volume * 30200;
            pcm[2 * i] = (short)(v * Tanh(a * (1 - pan)));
            pcm[2 * i + 1] = (short)(v * Tanh(a * (1 + pan)));
        }
    }

    private static void Header(byte[] data, int rate)
    {
        using var w = new BinaryWriter(new MemoryStream(data));
        w.Write("RIFF"u8); w.Write(data.Length - 8); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(data.Length - 44);
    }
    public void Play(float startSec = 0, float rate = 1)
    {
        lock (Gate)
        {
            int skip = Math.Max(0, (int)Round(startSec * 48000)) * 4;
            if (_disposed || skip >= Wave.Length - 44) return;
            _active?.Stop();
            var data = new byte[Wave.Length - skip];
            Header(data, (int)(48000 * Math.Clamp(rate, .1f, 2)));
            Wave.AsSpan(44 + skip).CopyTo(data.AsSpan(44));
            _pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            _active = this;
            if (!PlaySound(_pin.AddrOfPinnedObject(), 0, 7)) Stop();
        }
    }
    public void Stop()
    {
        lock (Gate)
        {
            if (_active != this) return;
            PlaySound(0, 0, 0);
            _active = null;
            _pin.Free();
        }
    }
    public void Dispose() { lock (Gate) { _disposed = true; Stop(); } }
}
