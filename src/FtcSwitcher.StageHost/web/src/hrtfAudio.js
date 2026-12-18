/**
 * T-14 Zero-dependency Desktop HRTF Spatial Audio Synthesizer.
 * Uses native Web Audio `PannerNode` (`panningModel = 'HRTF'`) with safe degradation
 * when `AudioContext` is unavailable, screen-normalized X/Y localization, mute toggle,
 * and 100% immediate silence + full voice teardown on `cancel()`.
 */

export const HRTF_DEFAULT_DEPTH_Z = -1.6;

export const DAWN_AUDIO_CUES = Object.freeze({
  feather_sweep: { id: 'feather_sweep', label: '挥羽', durationSec: 0.48 },
  eye_glint: { id: 'eye_glint', label: '瞳孔映晨', durationSec: 0.42 },
  draw_blade: { id: 'draw_blade', label: '白羽拔刀', durationSec: 0.62 },
  dawn_impact: { id: 'dawn_impact', label: '2.92s 破晓命中', durationSec: 1.15 },
  dawn_wings: { id: 'dawn_wings', label: '展翼晨光', durationSec: 0.95 },
  palm_settle: { id: 'palm_settle', label: '羽毛落掌', durationSec: 0.65 },
  combo_slash_1: { id: 'combo_slash_1', label: 'Q1 掠羽', durationSec: 0.34 },
  combo_slash_2: { id: 'combo_slash_2', label: 'Q2 回岚', durationSec: 0.38 },
  combo_slash_3: { id: 'combo_slash_3', label: 'Q3 坠星', durationSec: 0.56 },
});

function clamp01(v) {
  return Math.max(0, Math.min(1, Number.isFinite(v) ? v : 0.5));
}

/**
 * Maps character screen normalized X/Y coordinates ([0..1] left->right, top->bottom)
 * to right-handed Web Audio HRTF world coordinates relative to a listener at (0, 0, 0)
 * facing (0, 0, -1).
 */
export function mapNormalizedScreenToWorld(normX = 0.5, normY = 0.5, depthZ = HRTF_DEFAULT_DEPTH_Z) {
  const nx = clamp01(Number(normX));
  const ny = clamp01(Number(normY));
  const x = (nx - 0.5) * 3.2;
  const y = (0.5 - ny) * 1.8;
  const z = Number.isFinite(depthZ) ? Number(depthZ) : HRTF_DEFAULT_DEPTH_Z;
  return {
    x: Math.round(x * 10000) / 10000,
    y: Math.round(y * 10000) / 10000,
    z: Math.round(z * 10000) / 10000,
  };
}

function setParamImmediate(param, value, now) {
  if (!param) return;
  try {
    if (typeof param.cancelScheduledValues === 'function') {
      param.cancelScheduledValues(now);
    }
    if (typeof param.setValueAtTime === 'function') {
      param.setValueAtTime(value, now);
    } else if ('value' in param) {
      param.value = value;
    }
  } catch {
    // Ignore audio-param exceptions during shutdown/degraded mock contexts.
  }
}

function resolveCanonicalCue(cueId) {
  const raw = String(cueId || '').trim().toLowerCase();
  if (!raw) return null;
  if (raw === 'feather' || raw === 'feather_sweep' || raw === 'builtin:dawn_ambience') return 'feather_sweep';
  if (raw === 'eye_glint' || raw === 'eye') return 'eye_glint';
  if (raw === 'draw_blade' || raw === 'draw' || raw === 'blade_draw') return 'draw_blade';
  if (raw === 'dawn_impact' || raw === 'impact' || raw === 'builtin:katanaslash' || raw === 'katanaslash') return 'dawn_impact';
  if (raw === 'dawn_wings' || raw === 'wings') return 'dawn_wings';
  if (raw === 'palm_settle' || raw === 'settle' || raw === 'palm') return 'palm_settle';
  if (raw === 'combo_slash_1' || raw === 'dawn_1') return 'combo_slash_1';
  if (raw === 'combo_slash_2' || raw === 'dawn_2') return 'combo_slash_2';
  if (raw === 'combo_slash_3' || raw === 'dawn_3') return 'combo_slash_3';
  return DAWN_AUDIO_CUES[raw] ? raw : 'dawn_impact';
}

export class HrtfSpatialAudioSynth {
  constructor(options = {}) {
    this._audioContextFactory = typeof options.audioContextFactory === 'function'
      ? options.audioContextFactory
      : null;
    this.muted = Boolean(options.muted);
    this.masterVolume = Math.max(0, Math.min(1, Number(options.masterVolume ?? 0.72) || 0.72));
    this.depthZ = Number.isFinite(options.depthZ) ? Number(options.depthZ) : HRTF_DEFAULT_DEPTH_Z;

    this.ctx = null;
    this.masterGain = null;
    this.stageBusGain = null;
    this.panner = null;
    this._noiseBuffer = null;

    this.degraded = false;
    this.degradedReason = null;
    this.backend = 'uninitialized';
    this.disposed = false;
    this.cancelled = false;
    this.cancelCount = 0;

    this.screenPosition = { normX: 0.5, normY: 0.5 };
    this.worldPosition = mapNormalizedScreenToWorld(0.5, 0.5, this.depthZ);
    this._activeVoices = new Set();
    this._playedCues = [];

    if (options.eagerInit) {
      this.ensureInitialized();
    }
  }

  ensureInitialized() {
    if (this.disposed) return false;
    if (this.ctx) return true;
    if (this.degraded) return false;

    try {
      let ctx = null;
      if (this._audioContextFactory) {
        ctx = this._audioContextFactory();
      } else {
        const Ctor = (typeof globalThis !== 'undefined')
          ? (globalThis.AudioContext || globalThis.webkitAudioContext)
          : undefined;
        if (typeof Ctor === 'function') {
          ctx = new Ctor();
        }
      }

      if (!ctx || typeof ctx.createPanner !== 'function' || typeof ctx.createGain !== 'function') {
        this.degraded = true;
        this.degradedReason = 'AudioContext_unavailable';
        this.backend = 'noop-fallback';
        return false;
      }

      this.ctx = ctx;
      this.backend = 'webaudio-hrtf';

      this._configureListener(ctx);

      this.masterGain = ctx.createGain();
      const now = ctx.currentTime || 0;
      setParamImmediate(this.masterGain.gain, this.muted ? 0 : this.masterVolume, now);
      this.masterGain.connect(ctx.destination);

      this.panner = ctx.createPanner();
      this.panner.panningModel = 'HRTF';
      this.panner.distanceModel = 'inverse';
      this.panner.refDistance = 1;
      this.panner.maxDistance = 10;
      this.panner.rolloffFactor = 1;
      this.panner.connect(this.masterGain);
      this._applyPannerPosition(this.worldPosition);

      this.stageBusGain = ctx.createGain();
      setParamImmediate(this.stageBusGain.gain, 1.0, now);
      this.stageBusGain.connect(this.panner);

      this._noiseBuffer = this._createDeterministicNoiseBuffer(ctx);
      return true;
    } catch (err) {
      this.degraded = true;
      this.degradedReason = String(err && err.message ? err.message : err);
      this.backend = 'noop-fallback';
      this.ctx = null;
      return false;
    }
  }

  _configureListener(ctx) {
    const listener = ctx.listener;
    if (!listener) return;
    const now = ctx.currentTime || 0;
    try {
      if (listener.positionX) {
        setParamImmediate(listener.positionX, 0, now);
        setParamImmediate(listener.positionY, 0, now);
        setParamImmediate(listener.positionZ, 0, now);
      } else if (typeof listener.setPosition === 'function') {
        listener.setPosition(0, 0, 0);
      }
      if (listener.forwardX) {
        setParamImmediate(listener.forwardX, 0, now);
        setParamImmediate(listener.forwardY, 0, now);
        setParamImmediate(listener.forwardZ, -1, now);
        setParamImmediate(listener.upX, 0, now);
        setParamImmediate(listener.upY, 1, now);
        setParamImmediate(listener.upZ, 0, now);
      } else if (typeof listener.setOrientation === 'function') {
        listener.setOrientation(0, 0, -1, 0, 1, 0);
      }
    } catch {
      // Safe fallback on partial AudioListener implementations.
    }
  }

  _applyPannerPosition(pos) {
    if (!this.panner || !this.ctx) return;
    const now = this.ctx.currentTime || 0;
    try {
      if (this.panner.positionX) {
        setParamImmediate(this.panner.positionX, pos.x, now);
        setParamImmediate(this.panner.positionY, pos.y, now);
        setParamImmediate(this.panner.positionZ, pos.z, now);
      } else if (typeof this.panner.setPosition === 'function') {
        this.panner.setPosition(pos.x, pos.y, pos.z);
      }
    } catch {
      // Ignore panner write errors on closed/mock contexts.
    }
  }

  _createDeterministicNoiseBuffer(ctx) {
    if (typeof ctx.createBuffer !== 'function') return null;
    try {
      const rate = Math.max(8000, Number(ctx.sampleRate) || 48000);
      const length = Math.min(rate, 48000);
      const buffer = ctx.createBuffer(1, length, rate);
      const data = typeof buffer.getChannelData === 'function' ? buffer.getChannelData(0) : null;
      if (data) {
        // Deterministic LCG matching PerformanceAudio.cs noise character (zero Math.random).
        let state = 41823 >>> 0;
        for (let i = 0; i < length; i++) {
          state = (Math.imul(1664525, state) + 1013904223) >>> 0;
          data[i] = (state / 2147483648) - 1;
        }
      }
      return buffer;
    } catch {
      return null;
    }
  }

  /**
   * Updates HRTF spatial localization from character normalized screen position [0..1] x [0..1].
   */
  setNormalizedScreenPosition(normX, normY, depthZ = this.depthZ) {
    const nx = clamp01(Number(normX));
    const ny = clamp01(Number(normY));
    this.screenPosition = { normX: nx, normY: ny };
    this.worldPosition = mapNormalizedScreenToWorld(nx, ny, depthZ);
    this._applyPannerPosition(this.worldPosition);
    return this.worldPosition;
  }

  setMuted(muted) {
    this.muted = Boolean(muted);
    if (this.masterGain && this.ctx) {
      const now = this.ctx.currentTime || 0;
      setParamImmediate(this.masterGain.gain, this.muted ? 0 : this.masterVolume, now);
    }
    if (this.muted) {
      this._stopAllActiveVoices();
    }
  }

  setMasterVolume(volume) {
    this.masterVolume = Math.max(0, Math.min(1, Number(volume) || 0));
    if (this.masterGain && this.ctx && !this.muted) {
      const now = this.ctx.currentTime || 0;
      setParamImmediate(this.masterGain.gain, this.masterVolume, now);
    }
  }

  /**
   * 100% immediate mute and full voice teardown on cancellation.
   * Zeroes bus amplitude at the current audio quantum, stops every oscillator/buffer source,
   * clears timers, disconnects nodes, and swaps in a clean bus for future plays.
   */
  cancel() {
    this.cancelled = true;
    this.cancelCount += 1;

    if (this.ctx) {
      const now = this.ctx.currentTime || 0;
      if (this.stageBusGain) {
        setParamImmediate(this.stageBusGain.gain, 0, now);
        try { this.stageBusGain.disconnect(); } catch { }
      }
      if (this.masterGain) {
        setParamImmediate(this.masterGain.gain, 0, now);
      }
    }

    this._stopAllActiveVoices();

    // Prepare clean bus for subsequent playback instances (keeping muted state respected).
    if (this.ctx && !this.disposed && this.panner && this.masterGain) {
      const now = this.ctx.currentTime || 0;
      try {
        this.stageBusGain = this.ctx.createGain();
        setParamImmediate(this.stageBusGain.gain, 1.0, now);
        this.stageBusGain.connect(this.panner);
        setParamImmediate(this.masterGain.gain, this.muted ? 0 : this.masterVolume, now);
      } catch {
        // Ignore if context is already closing.
      }
    }
  }

  _stopAllActiveVoices() {
    for (const voice of this._activeVoices) {
      if (voice.timerId !== null && typeof clearTimeout === 'function') {
        clearTimeout(voice.timerId);
        voice.timerId = null;
      }
      for (const src of voice.sources) {
        try {
          if (typeof src.stop === 'function') src.stop(0);
        } catch { }
        try {
          if (typeof src.disconnect === 'function') src.disconnect();
        } catch { }
      }
      for (const node of voice.nodes) {
        try {
          if (typeof node.disconnect === 'function') node.disconnect();
        } catch { }
      }
    }
    this._activeVoices.clear();
  }

  _registerVoice(sources, nodes, durationSec) {
    const voice = { sources, nodes, timerId: null };
    this._activeVoices.add(voice);
    const cleanup = () => {
      if (!this._activeVoices.has(voice)) return;
      this._activeVoices.delete(voice);
      if (voice.timerId !== null && typeof clearTimeout === 'function') {
        clearTimeout(voice.timerId);
        voice.timerId = null;
      }
      for (const n of voice.nodes) {
        try { if (typeof n.disconnect === 'function') n.disconnect(); } catch { }
      }
    };
    if (typeof setTimeout === 'function') {
      voice.timerId = setTimeout(cleanup, Math.ceil((durationSec + 0.08) * 1000));
      if (voice.timerId && typeof voice.timerId.unref === 'function') {
        voice.timerId.unref();
      }
    }
    for (const src of sources) {
      if (src && 'onended' in src) {
        src.onended = cleanup;
      }
    }
    return voice;
  }

  _spawnTone(type, freqStart, freqEnd, startTime, durationSec, peakGain, sources, nodes) {
    const ctx = this.ctx;
    if (!ctx || typeof ctx.createOscillator !== 'function' || !this.stageBusGain) return;
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = type;
    setParamImmediate(osc.frequency, freqStart, startTime);
    if (freqEnd !== freqStart && typeof osc.frequency?.exponentialRampToValueAtTime === 'function') {
      osc.frequency.exponentialRampToValueAtTime(Math.max(20, freqEnd), startTime + Math.max(0.01, durationSec));
    }

    setParamImmediate(gain.gain, 0.0001, startTime);
    if (typeof gain.gain?.linearRampToValueAtTime === 'function') {
      gain.gain.linearRampToValueAtTime(Math.max(0.0002, peakGain), startTime + Math.min(0.018, durationSec * 0.15));
    }
    if (typeof gain.gain?.exponentialRampToValueAtTime === 'function') {
      gain.gain.exponentialRampToValueAtTime(0.0001, startTime + Math.max(0.02, durationSec));
    }

    osc.connect(gain);
    gain.connect(this.stageBusGain);
    osc.start(startTime);
    osc.stop(startTime + durationSec + 0.02);
    sources.push(osc);
    nodes.push(osc, gain);
  }

  _spawnFilteredNoise(filterType, freqStart, freqEnd, q, startTime, durationSec, peakGain, sources, nodes) {
    const ctx = this.ctx;
    if (!ctx || !this._noiseBuffer || typeof ctx.createBufferSource !== 'function' || !this.stageBusGain) return;
    const src = ctx.createBufferSource();
    src.buffer = this._noiseBuffer;
    src.loop = true;

    const filter = typeof ctx.createBiquadFilter === 'function' ? ctx.createBiquadFilter() : null;
    const gain = ctx.createGain();

    if (filter) {
      filter.type = filterType;
      setParamImmediate(filter.frequency, freqStart, startTime);
      if (freqEnd !== freqStart && typeof filter.frequency?.exponentialRampToValueAtTime === 'function') {
        filter.frequency.exponentialRampToValueAtTime(Math.max(40, freqEnd), startTime + Math.max(0.01, durationSec));
      }
      setParamImmediate(filter.Q, q, startTime);
    }

    setParamImmediate(gain.gain, 0.0001, startTime);
    if (typeof gain.gain?.linearRampToValueAtTime === 'function') {
      gain.gain.linearRampToValueAtTime(Math.max(0.0002, peakGain), startTime + Math.min(0.025, durationSec * 0.2));
    }
    if (typeof gain.gain?.exponentialRampToValueAtTime === 'function') {
      gain.gain.exponentialRampToValueAtTime(0.0001, startTime + Math.max(0.02, durationSec));
    }

    if (filter) {
      src.connect(filter);
      filter.connect(gain);
      nodes.push(filter);
    } else {
      src.connect(gain);
    }
    gain.connect(this.stageBusGain);
    src.start(startTime);
    src.stop(startTime + durationSec + 0.02);
    sources.push(src);
    nodes.push(src, gain);
  }

  playCue(cueId, opts = {}) {
    if (this.disposed) return false;
    const canonical = resolveCanonicalCue(cueId);
    if (!canonical) return false;

    if (opts.normX !== undefined || opts.normY !== undefined) {
      this.setNormalizedScreenPosition(
        opts.normX !== undefined ? opts.normX : this.screenPosition.normX,
        opts.normY !== undefined ? opts.normY : this.screenPosition.normY,
        opts.depthZ !== undefined ? opts.depthZ : this.depthZ
      );
    }

    this.cancelled = false;
    this._playedCues.push({
      cue: canonical,
      muted: this.muted,
      degraded: this.degraded,
      worldPosition: { ...this.worldPosition },
    });
    if (this._playedCues.length > 64) {
      this._playedCues.shift();
    }

    if (this.muted) return false;
    if (!this.ensureInitialized() || !this.ctx || !this.stageBusGain) {
      return false;
    }

    if (this.ctx.state === 'suspended' && typeof this.ctx.resume === 'function') {
      try {
        const res = this.ctx.resume();
        if (res && typeof res.catch === 'function') res.catch(() => {});
      } catch { }
    }

    const now = this.ctx.currentTime || 0;
    const vol = Math.max(0.05, Math.min(1.2, Number(opts.volume ?? 1.0) || 1.0));
    const sources = [];
    const nodes = [];
    let dur = DAWN_AUDIO_CUES[canonical]?.durationSec ?? 0.5;

    switch (canonical) {
      case 'feather_sweep':
        this._spawnFilteredNoise('bandpass', 620, 1850, 2.2, now, 0.42, 0.24 * vol, sources, nodes);
        this._spawnTone('sine', 1318.5, 1760.0, now + 0.04, 0.36, 0.09 * vol, sources, nodes);
        break;

      case 'eye_glint':
        this._spawnTone('sine', 1760.0, 1760.0, now, 0.38, 0.12 * vol, sources, nodes);
        this._spawnTone('triangle', 2637.0, 2637.0, now + 0.015, 0.32, 0.055 * vol, sources, nodes);
        break;

      case 'draw_blade':
        this._spawnFilteredNoise('bandpass', 900, 3400, 3.8, now, 0.52, 0.32 * vol, sources, nodes);
        this._spawnTone('triangle', 520, 1380, now, 0.48, 0.14 * vol, sources, nodes);
        this._spawnTone('sine', 1840, 2790, now + 0.06, 0.44, 0.08 * vol, sources, nodes);
        break;

      case 'dawn_impact':
        // Sub-bass impact drop + metallic blade transient + open fifth dawn resonance
        this._spawnTone('sine', 118, 42, now, 0.44, 0.52 * vol, sources, nodes);
        this._spawnFilteredNoise('highpass', 1800, 5200, 1.4, now, 0.16, 0.46 * vol, sources, nodes);
        this._spawnTone('sawtooth', 880, 1328, now, 0.32, 0.16 * vol, sources, nodes);
        this._spawnTone('sine', 293.66, 293.66, now + 0.14, 0.95, 0.14 * vol, sources, nodes);
        this._spawnTone('sine', 440.0, 440.0, now + 0.14, 0.95, 0.11 * vol, sources, nodes);
        this._spawnTone('sine', 739.99, 739.99, now + 0.16, 0.90, 0.08 * vol, sources, nodes);
        dur = 1.15;
        break;

      case 'dawn_wings':
        this._spawnFilteredNoise('lowpass', 1400, 480, 1.0, now, 0.78, 0.28 * vol, sources, nodes);
        this._spawnTone('sine', 440.0, 587.33, now, 0.85, 0.11 * vol, sources, nodes);
        break;

      case 'palm_settle':
        this._spawnFilteredNoise('lowpass', 960, 340, 1.2, now, 0.52, 0.16 * vol, sources, nodes);
        this._spawnTone('sine', 1318.5, 880.0, now + 0.05, 0.55, 0.09 * vol, sources, nodes);
        break;

      case 'combo_slash_1':
      case 'combo_slash_2':
      case 'combo_slash_3': {
        const idx = canonical === 'combo_slash_1' ? 0 : canonical === 'combo_slash_2' ? 1 : 2;
        const pitchScale = 1 + 0.18 * idx;
        this._spawnFilteredNoise('bandpass', 1200 * pitchScale, 3600 * pitchScale, 2.4, now, 0.22 + idx * 0.06, 0.34 * vol, sources, nodes);
        this._spawnTone('triangle', 660 * pitchScale, 1280 * pitchScale, now, 0.24 + idx * 0.07, 0.18 * vol, sources, nodes);
        if (idx === 2) {
          this._spawnTone('sine', 104, 44, now, 0.42, 0.44 * vol, sources, nodes);
        }
        break;
      }
    }

    if (sources.length > 0) {
      this._registerVoice(sources, nodes, dur);
    }
    return sources.length > 0;
  }

  triggerFeatherSweep(opts) { return this.playCue('feather_sweep', opts); }
  triggerDrawBlade(opts) { return this.playCue('draw_blade', opts); }
  triggerImpact(opts) { return this.playCue('dawn_impact', opts); }
  triggerPalmSettle(opts) { return this.playCue('palm_settle', opts); }
  triggerComboSlash(stepIndex, opts) {
    const idx = Math.max(0, Math.min(2, Math.floor(Number(stepIndex) || 0)));
    return this.playCue(`combo_slash_${idx + 1}`, opts);
  }

  getActiveVoiceCount() {
    return this._activeVoices.size;
  }

  getTelemetry() {
    return {
      backend: this.backend,
      panningModel: this.panner ? this.panner.panningModel : 'HRTF',
      degraded: this.degraded,
      degradedReason: this.degradedReason,
      muted: this.muted,
      cancelled: this.cancelled,
      cancelCount: this.cancelCount,
      activeVoices: this._activeVoices.size,
      screenPosition: { ...this.screenPosition },
      worldPosition: { ...this.worldPosition },
      playedCueCount: this._playedCues.length,
    };
  }

  dispose() {
    if (this.disposed) return;
    this.disposed = true;
    this.cancel();
    try { this.stageBusGain?.disconnect(); } catch { }
    try { this.panner?.disconnect(); } catch { }
    try { this.masterGain?.disconnect(); } catch { }
    if (this.ctx && typeof this.ctx.close === 'function') {
      try {
        const p = this.ctx.close();
        if (p && typeof p.catch === 'function') p.catch(() => {});
      } catch { }
    }
    this.stageBusGain = null;
    this.panner = null;
    this.masterGain = null;
    this.ctx = null;
    this._noiseBuffer = null;
  }
}
