using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

/// <summary>
/// Ultra-lightweight, 100% zero-NuGet Windows ambient rhythm pulse service:
/// 1) Native WASAPI Endpoint Meter (IMMDeviceEnumerator -> IAudioMeterInformation::GetPeakValue):
///    Reads live system music peak &amp; beat transients with ZERO audio buffer copies and 0% CPU when silent!
///    Makes the 3D angel wings, sword array &amp; celestial halo pulse in sync with whatever music you play!
/// 2) 100% Privacy-Safe Typing Cadence Pulse (GetLastInputInfo only — NEVER reads any keystroke or keycode!):
///    Detects active coding cadence so your character's aura charges smoothly as you code!
/// </summary>
internal sealed class AudioSpectrumPulseService : IDisposable
{
    private const int CLSCTX_ALL = 23;
    private const int eRender = 0;
    private const int eConsole = 0;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        int GetPeakValue(out float pfPeak);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioMeterInformation? _meter;
    private float _avgPeak;
    private float _smoothBeat;
    private float _typingEnergy;
    private uint _lastInputTick;
    private bool _musicEnabled;
    private bool _typingEnabled;
    private bool _disposed;

    public bool MusicPulseEnabled
    {
        get => _musicEnabled;
        set
        {
            _musicEnabled = value;
            if (!value) ReleaseAudioCom();
        }
    }

    public bool TypingAuraEnabled
    {
        get => _typingEnabled;
        set => _typingEnabled = value;
    }

    public (float MusicBeat01, float TypingEnergy01) Sample(float dtSec)
    {
        if (_disposed) return (0f, 0f);
        float dt = Math.Clamp(dtSec, 0.01f, 0.25f);

        // 1. Live System Audio Beat Energy via zero-copy WASAPI peak meter
        if (_musicEnabled)
        {
            float peak = ReadSystemAudioPeak();
            if (peak > 0.008f)
            {
                _avgPeak = _avgPeak * 0.88f + peak * 0.12f;
                float transient = MathF.Max(0f, peak - _avgPeak * 0.82f) * 3.2f;
                float target = Math.Clamp(peak * 0.65f + transient, 0f, 1f);
                _smoothBeat = target > _smoothBeat
                    ? _smoothBeat + (target - _smoothBeat) * Math.Min(1f, dt * 24f)
                    : _smoothBeat * MathF.Exp(-6.5f * dt);
            }
            else
            {
                _smoothBeat *= MathF.Exp(-8f * dt);
                if (_smoothBeat < 0.005f) _smoothBeat = 0f;
            }
        }
        else
        {
            _smoothBeat = 0f;
        }

        // 2. 100% Privacy-Safe Input Cadence Energy (GetLastInputInfo tick delta only — ZERO keylogging!)
        if (_typingEnabled)
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (GetLastInputInfo(ref info))
            {
                if (_lastInputTick != 0 && info.dwTime != _lastInputTick)
                {
                    uint deltaMs = unchecked(info.dwTime - _lastInputTick);
                    if (deltaMs < 380)
                        _typingEnergy = Math.Min(1f, _typingEnergy + 0.14f);
                    else if (deltaMs < 900)
                        _typingEnergy = Math.Min(1f, _typingEnergy + 0.06f);
                }
                _lastInputTick = info.dwTime;
            }
            _typingEnergy = MathF.Max(0f, _typingEnergy - dt * 0.42f);
        }
        else
        {
            _typingEnergy = 0f;
        }

        return (_smoothBeat, _typingEnergy);
    }

    private float ReadSystemAudioPeak()
    {
        try
        {
            if (_meter is null)
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (_enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out _device) != 0 || _device is null)
                    return 0f;
                Guid iid = IID_IAudioMeterInformation;
                if (_device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj is not IAudioMeterInformation m)
                    return 0f;
                _meter = m;
            }
            return _meter.GetPeakValue(out float peak) == 0 ? Math.Clamp(peak, 0f, 1f) : 0f;
        }
        catch
        {
            ReleaseAudioCom();
            return 0f;
        }
    }

    private void ReleaseAudioCom()
    {
        if (_meter is not null) { try { Marshal.ReleaseComObject(_meter); } catch { } _meter = null; }
        if (_device is not null) { try { Marshal.ReleaseComObject(_device); } catch { } _device = null; }
        if (_enumerator is not null) { try { Marshal.ReleaseComObject(_enumerator); } catch { } _enumerator = null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseAudioCom();
    }
}
