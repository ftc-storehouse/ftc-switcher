/**
 * Project AETHER P2 《一羽破晓》 (5.20s / 8-shot storyboard / 2.92s impact / 60fps 312 frames)
 * & Q 3-Hit Combo (2.55s / impacts at 0.30, 1.02, 2.08s / input queueing & cancel clear).
 *
 * Pure deterministic integer-microsecond runtime aligned with:
 * - docs/superpowers/plans/aether/02-角色与演出制作规范.md (§1, §5)
 * - src/FtcSwitcher/True3D/NineTrackTimeline.cs
 */

export const MICROS_PER_SECOND = 1_000_000;
export const RATE_ONE_X_PPM = 1_000_000;

export const DAWN_WORK_ID = 'dawn_r';
export const DAWN_MOTION_TRACK_ID = 'dawn_motion';
export const DAWN_DURATION_US = 5_200_000;
export const DAWN_IMPACT_US = 2_920_000;
export const DAWN_HITSTOP_END_US = 3_060_000;
export const DAWN_HITSTOP_DURATION_US = DAWN_HITSTOP_END_US - DAWN_IMPACT_US; // 140_000 us
export const DAWN_EXPECTED_60FPS_FRAMES = 312;
export const DAWN_IMPACT_48KHZ_SAMPLE = 140_160;

export const COMBO_WORK_ID = 'dawn_q';
export const COMBO_DURATION_US = 2_550_000;
export const COMBO_STEP_DURATIONS_US = Object.freeze([650_000, 780_000, 1_120_000]);
export const COMBO_STEP_ENDS_US = Object.freeze([650_000, 1_430_000, 2_550_000]);
export const COMBO_IMPACT_US = Object.freeze([300_000, 1_020_000, 2_080_000]);

/**
 * 5-tier quality render policy matching 02 §1 & StageContracts.cs (`Static..Flagship/Ultra`).
 * Invariant across all playable tiers: durationUs, impact markers, shot boundaries, blade trajectory, and audio timing.
 */
export const QUALITY_TIER_POLICIES = Object.freeze([
  Object.freeze({
    id: 0,
    name: 'Static',
    realtimePerformanceEnabled: false,
    maxParticles: 0,
    particleScale: 0,
    smearAllowed: false,
    smearStrengthScale: 0,
    depthVfxEnabled: false,
    splitFrontBackArc: false,
    bloomEnabled: false,
    cameraMotionEnabled: false,
    fxaaEnabled: false,
    targetFps: 0,
  }),
  Object.freeze({
    id: 1,
    name: 'PowerSave',
    realtimePerformanceEnabled: true,
    maxParticles: 24,
    particleScale: 0.75,
    smearAllowed: true,
    smearStrengthScale: 0.75,
    depthVfxEnabled: false,
    splitFrontBackArc: true,
    bloomEnabled: false,
    cameraMotionEnabled: true,
    fxaaEnabled: true,
    targetFps: 30,
  }),
  Object.freeze({
    id: 2,
    name: 'Balanced',
    realtimePerformanceEnabled: true,
    maxParticles: 48,
    particleScale: 0.9,
    smearAllowed: true,
    smearStrengthScale: 0.9,
    depthVfxEnabled: true,
    splitFrontBackArc: true,
    bloomEnabled: false,
    cameraMotionEnabled: true,
    fxaaEnabled: true,
    targetFps: 60,
  }),
  Object.freeze({
    id: 3,
    name: 'Quality',
    realtimePerformanceEnabled: true,
    maxParticles: 72,
    particleScale: 1.0,
    smearAllowed: true,
    smearStrengthScale: 1.0,
    depthVfxEnabled: true,
    splitFrontBackArc: true,
    bloomEnabled: true,
    cameraMotionEnabled: true,
    fxaaEnabled: true,
    targetFps: 60,
  }),
  Object.freeze({
    id: 4,
    name: 'Flagship',
    realtimePerformanceEnabled: true,
    maxParticles: 128,
    particleScale: 1.15,
    smearAllowed: true,
    smearStrengthScale: 1.15,
    depthVfxEnabled: true,
    splitFrontBackArc: true,
    bloomEnabled: true,
    cameraMotionEnabled: true,
    fxaaEnabled: true,
    targetFps: 99,
  }),
]);

export function normalizeQualityTier(input, fallback = 2) {
  if (typeof input === 'number' && Number.isFinite(input)) {
    return Math.max(0, Math.min(4, Math.round(input)));
  }
  const s = String(input ?? '').trim().toLowerCase();
  if (!s) return Math.max(0, Math.min(4, fallback));
  if (s === '0' || s === 'static') return 0;
  if (s === '1' || s === 'powersave' || s === 'powersaver' || s === 'power_save' || s === 'eco') return 1;
  if (s === '2' || s === 'balanced' || s === 'normal') return 2;
  if (s === '3' || s === 'quality' || s === 'high') return 3;
  if (s === '4' || s === 'flagship' || s === 'ultra') return 4;
  return Math.max(0, Math.min(4, fallback));
}

export function getQualityTierPolicy(input) {
  return QUALITY_TIER_POLICIES[normalizeQualityTier(input)];
}

/**
 * Canonical 8 storyboard intervals for 《一羽破晓》 aligned 1:1 with 02 §5 & NineTrackTimeline.cs.
 */
export const DAWN_STORYBOARD_SHOTS = Object.freeze([
  Object.freeze({
    index: 0,
    id: 'shot_0_feather',
    startUs: 0,
    endUs: 520_000,
    framing: 'half_body_feather',
    yawStart: 13, yawEnd: 6,
    pitchStart: 4, pitchEnd: 4,
    zoomStart: 1.24, zoomEnd: 1.69,
    targetYStart: -0.045, targetYEnd: -0.045,
    offsetXStart: 0.09, offsetXEnd: 0.09,
    rollStart: 0, rollEnd: 0,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
  Object.freeze({
    index: 1,
    id: 'shot_1_eye',
    startUs: 520_000,
    endUs: 1_150_000,
    framing: 'eye_closeup',
    yawStart: -8, yawEnd: -8,
    pitchStart: 1, pitchEnd: 1,
    zoomStart: 3.02, zoomEnd: 3.02,
    targetYStart: 0.225, targetYEnd: 0.225,
    offsetXStart: -0.06, offsetXEnd: -0.06,
    rollStart: -3, rollEnd: -3,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
  Object.freeze({
    index: 2,
    id: 'shot_2_clasp',
    startUs: 1_150_000,
    endUs: 2_100_000,
    framing: 'wind_orbit',
    yawStart: 39, yawEnd: -23,
    pitchStart: -7, pitchEnd: -11,
    zoomStart: 1.03, zoomEnd: 0.45,
    targetYStart: -0.24, targetYEnd: -0.93,
    offsetXStart: 0.13, offsetXEnd: -0.06,
    rollStart: 3, rollEnd: -3,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
  Object.freeze({
    index: 3,
    id: 'shot_3_stance',
    startUs: 2_100_000,
    endUs: 2_640_000,
    framing: 'side_locked',
    yawStart: -53, yawEnd: -46,
    pitchStart: -6, pitchEnd: -6,
    zoomStart: 0.44, zoomEnd: 0.44,
    targetYStart: -0.93, targetYEnd: -0.93,
    offsetXStart: -0.11, offsetXEnd: -0.11,
    rollStart: 3, rollEnd: 3,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
  Object.freeze({
    index: 4,
    id: 'shot_4_swing',
    startUs: 2_640_000,
    endUs: DAWN_IMPACT_US,
    framing: 'blade_follow',
    yawStart: -31, yawEnd: 16,
    pitchStart: -6, pitchEnd: -6,
    zoomStart: 0.71, zoomEnd: 0.38,
    targetYStart: -0.64, targetYEnd: -0.62,
    offsetXStart: -0.17, offsetXEnd: 0.03,
    rollStart: -9, rollEnd: -1,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
  Object.freeze({
    index: 5,
    id: 'shot_5_impact',
    startUs: DAWN_IMPACT_US,
    endUs: DAWN_HITSTOP_END_US,
    framing: 'impact_silhouette',
    yawStart: 16, yawEnd: 16,
    pitchStart: -6, pitchEnd: -6,
    zoomStart: 0.38, zoomEnd: 0.38,
    targetYStart: -0.62, targetYEnd: -0.62,
    offsetXStart: 0.03, offsetXEnd: 0.03,
    rollStart: -1, rollEnd: -1,
    shakeIntensity: 0.45,
    isCut: false,
    isHitStop: true,
  }),
  Object.freeze({
    index: 6,
    id: 'shot_6_wings',
    startUs: DAWN_HITSTOP_END_US,
    endUs: 4_200_000,
    framing: 'dawn_wings_wide',
    yawStart: 19, yawEnd: 5,
    pitchStart: -4, pitchEnd: 1,
    zoomStart: 0.39, zoomEnd: 0.378,
    targetYStart: -0.67, targetYEnd: -0.80,
    offsetXStart: -0.12, offsetXEnd: -0.17,
    rollStart: 2, rollEnd: 0,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
  Object.freeze({
    index: 7,
    id: 'shot_7_settle',
    startUs: 4_200_000,
    endUs: DAWN_DURATION_US,
    framing: 'palm_settle',
    yawStart: -18, yawEnd: 0,
    pitchStart: 3, pitchEnd: 3,
    zoomStart: 1.02, zoomEnd: 1.29,
    targetYStart: -0.21, targetYEnd: -0.06,
    offsetXStart: 0.14, offsetXEnd: 0,
    rollStart: 0, rollEnd: 0,
    shakeIntensity: 0,
    isCut: true,
    isHitStop: false,
  }),
]);

export const DAWN_LIGHTING_SEGMENTS = Object.freeze([
  Object.freeze({ id: 'dawn_light_cool', startUs: 0, endUs: 2_100_000, keyLightHex: '#63D9E7', rimLightHex: '#E9C782', exposure: 1.0, backdropBrightness: 0.9, stageOnly: true, isFlash: false }),
  Object.freeze({ id: 'dawn_light_dim', startUs: 2_100_000, endUs: DAWN_IMPACT_US, keyLightHex: '#4CA8C0', rimLightHex: '#FFD9B0', exposure: 0.85, backdropBrightness: 0.65, stageOnly: true, isFlash: false }),
  Object.freeze({ id: 'dawn_light_impact', startUs: DAWN_IMPACT_US, endUs: DAWN_HITSTOP_END_US, keyLightHex: '#FFFFFF', rimLightHex: '#FFD9B0', exposure: 1.45, backdropBrightness: 0.25, stageOnly: true, isFlash: true }),
  Object.freeze({ id: 'dawn_light_gold', startUs: DAWN_HITSTOP_END_US, endUs: DAWN_DURATION_US, keyLightHex: '#FFE6C4', rimLightHex: '#FFD9B0', exposure: 1.15, backdropBrightness: 1.0, stageOnly: true, isFlash: false }),
]);

export const DAWN_TIME_SEGMENTS = Object.freeze([
  Object.freeze({ id: 'dawn_hitstop', startUs: DAWN_IMPACT_US, endUs: DAWN_HITSTOP_END_US, targetId: DAWN_MOTION_TRACK_ID, ratePpm: 0, isHitStop: true }),
]);

/**
 * Q 3-hit combo step definitions aligned with 02 §1 & PerformanceTimeline.cs.
 * Total 2.55s (0.65 + 0.78 + 1.12), impacts at 0.30, 1.02, 2.08s.
 */
export const COMBO_STEPS = Object.freeze([
  Object.freeze({
    step: 0,
    id: 'dawn_1',
    name: '掠羽',
    startUs: 0,
    endUs: 650_000,
    durationUs: 650_000,
    impactUs: 300_000,
    hitStopEndUs: 300_000,
    audioCue: 'combo_slash_1',
    swingDir: Object.freeze([1.0, 0.18, 0.24]),
    panNormX: 0.36,
    panNormY: 0.48,
    shakeIntensity: 0.18,
  }),
  Object.freeze({
    step: 1,
    id: 'dawn_2',
    name: '回岚',
    startUs: 650_000,
    endUs: 1_430_000,
    durationUs: 780_000,
    impactUs: 1_020_000,
    hitStopEndUs: 1_020_000,
    audioCue: 'combo_slash_2',
    swingDir: Object.freeze([-1.0, 0.42, 0.22]),
    panNormX: 0.64,
    panNormY: 0.44,
    shakeIntensity: 0.22,
  }),
  Object.freeze({
    step: 2,
    id: 'dawn_3',
    name: '坠星',
    startUs: 1_430_000,
    endUs: 2_550_000,
    durationUs: 1_120_000,
    impactUs: 2_080_000,
    hitStopEndUs: 2_145_000,
    audioCue: 'combo_slash_3',
    swingDir: Object.freeze([0.16, -1.0, 0.32]),
    panNormX: 0.50,
    panNormY: 0.56,
    shakeIntensity: 0.36,
  }),
]);

function clamp01(v) {
  return Math.max(0, Math.min(1, v));
}

function ease(a, b, t) {
  if (b <= a) return t >= b ? 1 : 0;
  const f = clamp01((t - a) / (b - a));
  return f * f * (3 - 2 * f);
}

function lerp(a, b, t) {
  return a + (b - a) * t;
}

export function computeFrameCount(durationUs, fps = 60) {
  if (durationUs <= 0 || fps <= 0) return 0;
  return Number((BigInt(Math.trunc(durationUs)) * BigInt(Math.trunc(fps))) / BigInt(MICROS_PER_SECOND));
}

export function computeFrameTimeUs(frameIndex, fps = 60) {
  if (frameIndex <= 0 || fps <= 0) return 0;
  return Number((BigInt(Math.trunc(frameIndex)) * BigInt(MICROS_PER_SECOND)) / BigInt(Math.trunc(fps)));
}

export function computeAudioSampleOffset(timeUs, sampleRateHz = 48_000) {
  if (timeUs <= 0 || sampleRateHz <= 0) return 0;
  return Number((BigInt(Math.trunc(timeUs)) * BigInt(Math.trunc(sampleRateHz))) / BigInt(MICROS_PER_SECOND));
}

export function findBracketingFrames(timeUs, fps = 60) {
  if (fps <= 0) throw new RangeError('fps must be positive');
  const num = BigInt(Math.max(0, Math.trunc(timeUs))) * BigInt(Math.trunc(fps));
  const denom = BigInt(MICROS_PER_SECOND);
  const floor = Number(num / denom);
  const rem = num % denom;
  return rem === 0n
    ? { floorFrame: floor, ceilFrame: floor }
    : { floorFrame: floor, ceilFrame: floor + 1 };
}

/**
 * Exact integer time-curve integration matching `NineTrackWork.EvaluateLocalTrackTimeUs`.
 * Hit-stop freezes only the explicitly targeted motion clip while master clock continues.
 */
export function evaluateLocalTrackTimeUs(timeSegments, targetId, masterUs, durationUs) {
  const clamped = Math.max(0, Math.min(Math.trunc(durationUs), Math.trunc(masterUs)));
  if (clamped === 0 || !Array.isArray(timeSegments) || timeSegments.length === 0 || !targetId) {
    return clamped;
  }

  const matching = timeSegments.filter((seg) =>
    (seg.targetId === targetId || seg.targetId === '*')
    && seg.endUs > 0
    && seg.startUs < clamped
    && seg.endUs > seg.startUs
  );
  if (matching.length === 0) return clamped;

  const boundarySet = new Set([0, clamped]);
  for (const seg of matching) {
    boundarySet.add(Math.max(0, Math.min(clamped, Math.trunc(seg.startUs))));
    boundarySet.add(Math.max(0, Math.min(clamped, Math.trunc(seg.endUs))));
  }
  const boundaries = Array.from(boundarySet).sort((a, b) => a - b);

  let scaledPpmUs = 0n;
  const oneX = BigInt(RATE_ONE_X_PPM);
  for (let i = 1; i < boundaries.length; i++) {
    const a = boundaries[i - 1];
    const b = boundaries[i];
    if (b <= a) continue;
    let ratePpm = oneX;
    for (const seg of matching) {
      if (seg.startUs <= a && seg.endUs >= b) {
        const segRate = BigInt(Math.max(0, Math.trunc(seg.ratePpm)));
        ratePpm = (ratePpm * segRate) / oneX;
        if (ratePpm === 0n) break;
      }
    }
    scaledPpmUs += BigInt(b - a) * ratePpm;
  }
  return Number(scaledPpmUs / oneX);
}

/**
 * Compiles canonical deterministic one-shot events for 《一羽破晓》 sorted by (timeUs, order, eventId).
 */
export function compileDawnUltimateEvents() {
  const events = [
    { eventId: 'audio:cue:dawn_feather_intro', timeUs: 0, track: 'audio', eventType: 'audio_play', targetRef: 'feather_sweep', normX: 0.34, normY: 0.42, isAudio: true },
    { eventId: 'audio:cue:dawn_eye_glint', timeUs: 830_000, track: 'audio', eventType: 'audio_play', targetRef: 'eye_glint', normX: 0.50, normY: 0.36, isAudio: true },
    { eventId: 'weapon:seg:dawn_katana', timeUs: 1_620_000, track: 'weapon', eventType: 'weapon_show', targetRef: 'feather_to_blade', anchor: 'hand.right', isAudio: false },
    { eventId: 'audio:cue:dawn_draw_blade', timeUs: 1_620_000, track: 'audio', eventType: 'audio_play', targetRef: 'draw_blade', normX: 0.56, normY: 0.48, isAudio: true },
    { eventId: 'marker:impact', timeUs: DAWN_IMPACT_US, track: 'time', eventType: 'marker', targetRef: 'impact', markerName: 'impact', isAudio: false },
    { eventId: 'vfx:cue:dawn_impact_arc', timeUs: DAWN_IMPACT_US, track: 'vfx', eventType: 'vfx_spawn', targetRef: 'builtin:dawn_slash_arc', anchor: 'blade.tip', markerName: 'impact', isAudio: false },
    { eventId: 'lighting:flash:dawn_light_impact', timeUs: DAWN_IMPACT_US, track: 'lighting', eventType: 'lighting_flash', targetRef: '#FFFFFF', markerName: 'impact', isAudio: false },
    { eventId: 'audio:cue:dawn_hit_sfx', timeUs: DAWN_IMPACT_US, track: 'audio', eventType: 'audio_play', targetRef: 'dawn_impact', markerName: 'impact', normX: 0.54, normY: 0.48, isAudio: true },
    { eventId: 'audio:cue:dawn_wings', timeUs: DAWN_HITSTOP_END_US, track: 'audio', eventType: 'audio_play', targetRef: 'dawn_wings', normX: 0.50, normY: 0.44, isAudio: true },
    { eventId: 'audio:cue:dawn_palm_settle', timeUs: 4_200_000, track: 'audio', eventType: 'audio_play', targetRef: 'palm_settle', normX: 0.52, normY: 0.50, isAudio: true },
  ];

  for (const shot of DAWN_STORYBOARD_SHOTS) {
    if (shot.isCut) {
      events.push({
        eventId: `camera:cut:${shot.id}`,
        timeUs: shot.startUs,
        track: 'camera',
        eventType: 'camera_cut',
        targetRef: shot.framing,
        shotIndex: shot.index,
        isAudio: false,
      });
    }
  }

  return events.sort((a, b) => (a.timeUs - b.timeUs) || a.eventId.localeCompare(b.eventId));
}

/**
 * Compiles canonical deterministic one-shot events for Q 3-hit combo.
 */
export function compileComboEvents() {
  const events = [];
  for (const step of COMBO_STEPS) {
    events.push({
      eventId: `motion:start:${step.id}`,
      timeUs: step.startUs,
      track: 'motion',
      eventType: 'motion_start',
      targetRef: step.id,
      stepIndex: step.step,
      isAudio: false,
    });
    events.push({
      eventId: `marker:impact_${step.step + 1}`,
      timeUs: step.impactUs,
      track: 'time',
      eventType: 'marker',
      targetRef: `impact_${step.step + 1}`,
      markerName: `impact_${step.step + 1}`,
      stepIndex: step.step,
      isAudio: false,
    });
    events.push({
      eventId: `audio:cue:${step.audioCue}`,
      timeUs: step.impactUs,
      track: 'audio',
      eventType: 'audio_play',
      targetRef: step.audioCue,
      markerName: `impact_${step.step + 1}`,
      stepIndex: step.step,
      normX: step.panNormX,
      normY: step.panNormY,
      isAudio: true,
    });
  }
  return events.sort((a, b) => (a.timeUs - b.timeUs) || a.eventId.localeCompare(b.eventId));
}

function parseBooleanToken(val) {
  if (typeof val === 'boolean') return val;
  const s = String(val ?? '').trim().toLowerCase();
  if (s === '1' || s === 'true' || s === 'on' || s === 'yes') return true;
  if (s === '0' || s === 'false' || s === 'off' || s === 'no') return false;
  return undefined;
}

/**
 * Parses incoming host control messages (both existing `StageControlMessage` fields
 * `requestId/playInstanceId/workVersion/motionId/startTimeUs/cancel` and optional
 * direct fields `workId/tier/reducedFlash/muted/smearEnabled/pause/seekUs`).
 */
export function parseControlCommand(raw) {
  if (!raw || typeof raw !== 'object') return null;
  if (raw._isParsedControlCommand) return raw;
  const src = (raw.command && typeof raw.command === 'object') ? { ...raw, ...raw.command } : { ...raw };

  const params = {};
  const parseParamPairs = (text) => {
    if (!text || typeof text !== 'string') return;
    for (const part of text.split(/[&;]/)) {
      const idx = part.indexOf('=');
      if (idx <= 0) continue;
      const k = part.slice(0, idx).trim();
      const v = part.slice(idx + 1).trim();
      if (k) params[k.toLowerCase()] = decodeURIComponent(v);
    }
  };

  let rawMotion = typeof src.motionId === 'string' ? src.motionId.trim() : '';
  if (rawMotion.includes('?')) {
    const qIdx = rawMotion.indexOf('?');
    parseParamPairs(rawMotion.slice(qIdx + 1));
    rawMotion = rawMotion.slice(0, qIdx).trim();
  }
  if (typeof src.workVersion === 'string' && src.workVersion.includes('=')) {
    parseParamPairs(src.workVersion);
  }

  let action = 'play';
  let workId = typeof src.workId === 'string' ? src.workId.trim() : (params.workid || '');
  let baseMotion = rawMotion;

  const lowerMotion = rawMotion.toLowerCase();
  if (lowerMotion === 'pause' || lowerMotion.endsWith(':pause')) {
    action = 'pause';
    baseMotion = rawMotion.replace(/:pause$/i, '');
  } else if (lowerMotion === 'resume' || lowerMotion.endsWith(':resume')) {
    action = 'resume';
    baseMotion = rawMotion.replace(/:resume$/i, '');
  } else if (lowerMotion === 'seek' || lowerMotion.endsWith(':seek')) {
    action = 'seek';
    baseMotion = rawMotion.replace(/:seek$/i, '');
  } else if (lowerMotion.startsWith('tier:')) {
    action = 'configure';
    params.tier = rawMotion.slice(5);
    baseMotion = '';
  } else if (lowerMotion.startsWith('smear:')) {
    action = 'configure';
    params.smear = rawMotion.slice(6);
    baseMotion = '';
  } else if (lowerMotion.startsWith('audio:')) {
    action = 'configure';
    const sub = lowerMotion.slice(6);
    if (sub === 'mute' || sub === 'off') params.muted = '1';
    if (sub === 'unmute' || sub === 'on') params.muted = '0';
    baseMotion = '';
  } else if (lowerMotion.startsWith('reducedflash:')) {
    action = 'configure';
    params.reducedflash = rawMotion.slice(13);
    baseMotion = '';
  }

  const cancel = Boolean(src.cancel);
  if (cancel) action = 'cancel';
  if (src.pause === true || src.paused === true) action = 'pause';
  if (src.resume === true) action = 'resume';
  if (src.seekUs !== undefined && Number.isFinite(Number(src.seekUs)) && action === 'play' && !baseMotion && !workId) {
    action = 'seek';
  }

  const normalizedWork = (() => {
    const token = (workId || baseMotion).toLowerCase().replace(/^builtin:/, '');
    if (token === 'dawn_r' || token === 'dawn_ultimate' || token === 'dawn') return DAWN_WORK_ID;
    if (token === 'dawn_q' || token === 'dawn_combo' || token === 'dawn_q_full' || token === 'dawn_combo_full' || token === 'dawn_1') return COMBO_WORK_ID;
    return token;
  })();

  const fullCombo = Boolean(
    src.fullCombo
    || parseBooleanToken(params.fullcombo)
    || /(_full)$/i.test(workId || baseMotion)
  );

  const tierInput = src.tier !== undefined ? src.tier : params.tier;
  const reducedFlash = src.reducedFlash !== undefined
    ? Boolean(src.reducedFlash)
    : parseBooleanToken(params.reducedflash);
  const reducedMotion = src.reducedMotion !== undefined
    ? Boolean(src.reducedMotion)
    : parseBooleanToken(params.reducedmotion);
  const muted = src.muted !== undefined
    ? Boolean(src.muted)
    : (src.audioMuted !== undefined ? Boolean(src.audioMuted) : parseBooleanToken(params.muted ?? params.audiomuted));
  const smearEnabled = src.smearEnabled !== undefined
    ? Boolean(src.smearEnabled)
    : parseBooleanToken(params.smear ?? params.smearenabled);
  const smearStrengthRaw = src.smearStrength !== undefined ? src.smearStrength : params.smearstrength;
  const smearStrength = smearStrengthRaw !== undefined && Number.isFinite(Number(smearStrengthRaw))
    ? Number(smearStrengthRaw)
    : undefined;
  const seekUsRaw = src.seekUs !== undefined ? src.seekUs : (params.seekus !== undefined ? params.seekus : src.startTimeUs);
  const seekUs = seekUsRaw !== undefined && Number.isFinite(Number(seekUsRaw))
    ? Math.max(0, Math.round(Number(seekUsRaw)))
    : 0;

  return {
    _isParsedControlCommand: true,
    action,
    requestId: typeof src.requestId === 'string' ? src.requestId : '',
    playInstanceId: typeof src.playInstanceId === 'string' ? src.playInstanceId : '',
    workId: normalizedWork,
    motionId: baseMotion,
    cancel,
    fullCombo,
    seekUs,
    tier: tierInput !== undefined ? normalizeQualityTier(tierInput) : undefined,
    reducedFlash,
    reducedMotion,
    muted,
    smearEnabled,
    smearStrength,
    screenX: src.screenX !== undefined ? Number(src.screenX) : (params.screenx !== undefined ? Number(params.screenx) : undefined),
    screenY: src.screenY !== undefined ? Number(src.screenY) : (params.screeny !== undefined ? Number(params.screeny) : undefined),
  };
}

/**
 * Deterministic controller for 《一羽破晓》 and Q 3-hit combo with 5 quality tiers,
 * `reducedFlash`, half-open integer-microsecond event dispatch, `seekUs`/`pause`/`cancel`.
 */
export class DawnPerformanceDirector {
  constructor(options = {}) {
    this.tier = normalizeQualityTier(options.tier ?? 2);
    this.reducedFlash = Boolean(options.reducedFlash);
    this.reducedMotion = Boolean(options.reducedMotion);
    this.audioMuted = Boolean(options.audioMuted ?? options.muted);
    this.smearEnabled = options.smearEnabled !== undefined ? Boolean(options.smearEnabled) : true;
    this.smearStrength = Math.max(0, Math.min(2.0, Number(options.smearStrength ?? 0.85) || 0.85));

    this.workId = null;
    this.playInstanceId = '';
    this.positionUs = 0;
    this.durationUs = 0;
    this.activeDurationUs = 0;
    this.active = false;
    this.paused = false;
    this.cancelled = false;
    this.scrubbingMuted = false;
    this.requiresPhysicsReset = false;
    this.stopAllAudioRequested = false;
    this.realtimeBlockedByStaticTier = false;

    this.unlockedComboSteps = 0;
    this.comboQueue = [];
    this._events = [];
    this._firedEventIds = new Set();
    this._instanceCounter = 0;
    this._onCancel = typeof options.onCancel === 'function' ? options.onCancel : null;
  }

  get tierPolicy() {
    return QUALITY_TIER_POLICIES[this.tier];
  }

  get isPlaying() {
    return this.active && !this.paused && !this.cancelled && !this.isCompleted && this.tierPolicy.realtimePerformanceEnabled;
  }

  get isCompleted() {
    return this.activeDurationUs > 0 && this.positionUs >= this.activeDurationUs;
  }

  get firedEventCount() {
    return this._firedEventIds.size;
  }

  hasFired(eventId) {
    return this._firedEventIds.has(eventId);
  }

  setTier(tierInput) {
    this.tier = normalizeQualityTier(tierInput, this.tier);
    if (!this.tierPolicy.realtimePerformanceEnabled && this.active) {
      // Static tier disables live realtime performance playback while keeping character/state.
      this.active = false;
      this.paused = true;
      this.realtimeBlockedByStaticTier = true;
      this.stopAllAudioRequested = true;
      if (this._onCancel) this._onCancel();
    }
    return this.tierPolicy;
  }

  setReducedFlash(enabled) {
    this.reducedFlash = Boolean(enabled);
  }

  setReducedMotion(enabled) {
    this.reducedMotion = Boolean(enabled);
  }

  setAudioMuted(muted) {
    this.audioMuted = Boolean(muted);
  }

  setSmearOptions({ enabled, strength } = {}) {
    if (enabled !== undefined) this.smearEnabled = Boolean(enabled);
    if (strength !== undefined && Number.isFinite(Number(strength))) {
      this.smearStrength = Math.max(0, Math.min(2.0, Number(strength)));
    }
  }

  /**
   * Starts 《一羽破晓》 (5.20s / 8 shots / 2.92s impact).
   * When `allowOfflineInStatic` is true, allows deterministic offline sampling even if tier is Static.
   */
  startDawnUltimate(options = {}) {
    const allowOffline = Boolean(options.allowOfflineInStatic);
    this.workId = DAWN_WORK_ID;
    this.playInstanceId = options.playInstanceId || `dawn_r_${++this._instanceCounter}`;
    this.durationUs = DAWN_DURATION_US;
    this.activeDurationUs = DAWN_DURATION_US;
    this.positionUs = Math.max(0, Math.min(DAWN_DURATION_US, Math.round(Number(options.startTimeUs) || 0)));
    this.unlockedComboSteps = 0;
    this.comboQueue = [];
    this._events = compileDawnUltimateEvents();
    this._firedEventIds.clear();
    this.cancelled = false;
    this.scrubbingMuted = false;
    this.requiresPhysicsReset = true;
    this.stopAllAudioRequested = false;

    if (!this.tierPolicy.realtimePerformanceEnabled && !allowOffline) {
      this.active = false;
      this.paused = true;
      this.realtimeBlockedByStaticTier = true;
      return false;
    }

    this.realtimeBlockedByStaticTier = false;
    this.active = true;
    this.paused = false;
    return true;
  }

  /**
   * Triggers Q 3-hit combo (掠羽 -> 回岚 -> 坠星).
   * If Q combo is already playing and not completed/cancelled, buffers/queues the next strike (up to 3).
   */
  triggerComboInput(options = {}) {
    const allowOffline = Boolean(options.allowOfflineInStatic);
    if (!this.tierPolicy.realtimePerformanceEnabled && !allowOffline) {
      this.workId = COMBO_WORK_ID;
      this.durationUs = COMBO_DURATION_US;
      this.activeDurationUs = COMBO_STEP_ENDS_US[0];
      this.active = false;
      this.paused = true;
      this.realtimeBlockedByStaticTier = true;
      return { started: false, queued: false, unlockedSteps: 0 };
    }

    if (this.workId === COMBO_WORK_ID && this.active && !this.cancelled && !this.isCompleted && !options.forceRestart) {
      if (this.unlockedComboSteps < 3) {
        const nextStep = this.unlockedComboSteps;
        this.unlockedComboSteps += 1;
        this.comboQueue.push(COMBO_STEPS[nextStep].id);
        this.activeDurationUs = COMBO_STEP_ENDS_US[this.unlockedComboSteps - 1];
        return { started: false, queued: true, unlockedSteps: this.unlockedComboSteps };
      }
      return { started: false, queued: false, unlockedSteps: this.unlockedComboSteps };
    }

    this.workId = COMBO_WORK_ID;
    this.playInstanceId = options.playInstanceId || `dawn_q_${++this._instanceCounter}`;
    this.durationUs = COMBO_DURATION_US;
    this.unlockedComboSteps = options.fullCombo ? 3 : 1;
    this.comboQueue = options.fullCombo ? ['dawn_2', 'dawn_3'] : [];
    this.activeDurationUs = COMBO_STEP_ENDS_US[this.unlockedComboSteps - 1];
    this.positionUs = Math.max(0, Math.min(this.activeDurationUs, Math.round(Number(options.startTimeUs) || 0)));
    this._events = compileComboEvents();
    this._firedEventIds.clear();
    this.cancelled = false;
    this.paused = false;
    this.active = true;
    this.scrubbingMuted = false;
    this.requiresPhysicsReset = true;
    this.stopAllAudioRequested = false;
    this.realtimeBlockedByStaticTier = false;
    return { started: true, queued: false, unlockedSteps: this.unlockedComboSteps };
  }

  pause() {
    this.paused = true;
  }

  resume() {
    if (!this.cancelled && this.active && this.tierPolicy.realtimePerformanceEnabled) {
      this.paused = false;
    }
  }

  /**
   * Deterministic silent seek: moves master clock without dispatching crossed one-shot events,
   * requests physics/smear reset, and mutes scrubbing audio.
   */
  seekUs(targetUs, resetPhysics = true) {
    const cap = this.activeDurationUs || this.durationUs || DAWN_DURATION_US;
    this.positionUs = Math.max(0, Math.min(cap, Math.round(Number(targetUs) || 0)));
    this.scrubbingMuted = true;
    if (resetPhysics) {
      this.requiresPhysicsReset = true;
    }
    return this.sample();
  }

  /**
   * Immediately cancels active performance, clears Q combo input queue, freezes playback,
   * and requests 100% audio silence.
   */
  cancel() {
    this.cancelled = true;
    this.paused = true;
    this.active = false;
    this.stopAllAudioRequested = true;
    this.unlockedComboSteps = 0;
    this.comboQueue = [];
    this.requiresPhysicsReset = true;
    if (this._onCancel) {
      this._onCancel();
    }
  }

  /**
   * Applies a parsed or raw control command and returns an execution summary.
   */
  applyControlCommand(rawCommand) {
    const cmd = parseControlCommand(rawCommand);
    if (!cmd) return { handled: false };

    if (cmd.tier !== undefined) this.setTier(cmd.tier);
    if (cmd.reducedFlash !== undefined) this.setReducedFlash(cmd.reducedFlash);
    if (cmd.reducedMotion !== undefined) this.setReducedMotion(cmd.reducedMotion);
    if (cmd.muted !== undefined) this.setAudioMuted(cmd.muted);
    if (cmd.smearEnabled !== undefined || cmd.smearStrength !== undefined) {
      this.setSmearOptions({ enabled: cmd.smearEnabled, strength: cmd.smearStrength });
    }

    if (cmd.action === 'cancel') {
      this.cancel();
      return { handled: true, action: 'cancel', workId: this.workId };
    }
    if (cmd.action === 'pause') {
      this.pause();
      return { handled: true, action: 'pause', positionUs: this.positionUs };
    }
    if (cmd.action === 'resume') {
      this.resume();
      return { handled: true, action: 'resume', positionUs: this.positionUs };
    }
    if (cmd.action === 'seek') {
      if (!this.workId && cmd.workId === DAWN_WORK_ID) {
        this.startDawnUltimate({ playInstanceId: cmd.playInstanceId, allowOfflineInStatic: true });
      } else if (!this.workId && cmd.workId === COMBO_WORK_ID) {
        this.triggerComboInput({ playInstanceId: cmd.playInstanceId, fullCombo: true, allowOfflineInStatic: true });
      }
      const s = this.seekUs(cmd.seekUs);
      return { handled: true, action: 'seek', positionUs: this.positionUs, sample: s };
    }
    if (cmd.action === 'configure') {
      return { handled: true, action: 'configure', tier: this.tierPolicy.name };
    }

    if (cmd.workId === DAWN_WORK_ID) {
      const started = this.startDawnUltimate({
        playInstanceId: cmd.playInstanceId,
        startTimeUs: cmd.seekUs,
      });
      return { handled: true, action: 'start_dawn', started, workId: DAWN_WORK_ID };
    }

    if (cmd.workId === COMBO_WORK_ID) {
      const res = this.triggerComboInput({
        playInstanceId: cmd.playInstanceId,
        startTimeUs: cmd.seekUs,
        fullCombo: cmd.fullCombo,
      });
      return { handled: true, action: 'trigger_combo', ...res, workId: COMBO_WORK_ID };
    }

    return { handled: false, action: cmd.action, workId: cmd.workId };
  }

  /**
   * Advances master clock by integer `deltaUs` and dispatches unfired one-shot events
   * in the half-open interval `[prevUs, nextUs)`, strictly once per `playInstanceId`.
   */
  advanceUs(deltaUs) {
    const stepUs = Math.trunc(Number(deltaUs) || 0);
    if (!this.active || this.paused || this.cancelled || stepUs <= 0 || this.positionUs >= this.activeDurationUs) {
      return [];
    }

    this.scrubbingMuted = false;
    this.requiresPhysicsReset = false;

    const startUs = this.positionUs;
    const remaining = this.activeDurationUs - startUs;
    const endUs = stepUs > remaining ? this.activeDurationUs : startUs + stepUs;
    this.positionUs = endUs;

    // Consume queued Q combo labels once playback crosses into their step.
    if (this.workId === COMBO_WORK_ID && this.comboQueue.length > 0) {
      while (this.comboQueue.length > 0) {
        const nextId = this.comboQueue[0];
        const stepObj = COMBO_STEPS.find((s) => s.id === nextId);
        if (stepObj && endUs >= stepObj.startUs) {
          this.comboQueue.shift();
        } else {
          break;
        }
      }
    }

    const fired = [];
    for (let i = 0; i < this._events.length; i++) {
      const ev = this._events[i];
      if (ev.timeUs < startUs) continue;
      if (ev.timeUs >= endUs) break;
      if (this.workId === COMBO_WORK_ID && ev.stepIndex !== undefined && ev.stepIndex >= this.unlockedComboSteps) {
        continue;
      }
      if (!this._firedEventIds.has(ev.eventId)) {
        this._firedEventIds.add(ev.eventId);
        fired.push(ev);
      }
    }

    if (this.positionUs >= this.activeDurationUs) {
      this.active = false;
    }

    return fired;
  }

  /**
   * Samples complete deterministic state at `overrideMasterUs` (or current `positionUs`).
   */
  sample(overrideMasterUs = undefined) {
    const policy = this.tierPolicy;
    const suppressShock = this.reducedFlash || this.reducedMotion;
    const audioMuted = this.audioMuted || this.scrubbingMuted || this.cancelled || this.stopAllAudioRequested;

    if (this.workId === COMBO_WORK_ID) {
      return this._sampleCombo(overrideMasterUs, policy, suppressShock, audioMuted);
    }
    return this._sampleDawnUltimate(overrideMasterUs, policy, suppressShock, audioMuted);
  }

  _sampleDawnUltimate(overrideMasterUs, policy, suppressShock, audioMuted) {
    const masterUs = Math.max(0, Math.min(DAWN_DURATION_US, Math.round(
      overrideMasterUs !== undefined ? Number(overrideMasterUs) : this.positionUs
    )));
    const t = masterUs / MICROS_PER_SECOND;
    const localMotionUs = evaluateLocalTrackTimeUs(DAWN_TIME_SEGMENTS, DAWN_MOTION_TRACK_ID, masterUs, DAWN_DURATION_US);

    let shot = DAWN_STORYBOARD_SHOTS[DAWN_STORYBOARD_SHOTS.length - 1];
    for (let i = 0; i < DAWN_STORYBOARD_SHOTS.length; i++) {
      const s = DAWN_STORYBOARD_SHOTS[i];
      if (masterUs >= s.startUs && (masterUs < s.endUs || (masterUs === DAWN_DURATION_US && s.endUs === DAWN_DURATION_US))) {
        shot = s;
        break;
      }
    }

    const shotSpan = Math.max(1, shot.endUs - shot.startUs);
    const shotAlpha = ease(0, 1, (masterUs - shot.startUs) / shotSpan);

    let light = DAWN_LIGHTING_SEGMENTS[0];
    for (let i = 0; i < DAWN_LIGHTING_SEGMENTS.length; i++) {
      const l = DAWN_LIGHTING_SEGMENTS[i];
      if (masterUs >= l.startUs && (masterUs < l.endUs || (masterUs === DAWN_DURATION_US && l.endUs === DAWN_DURATION_US))) {
        light = l;
      }
    }

    const afterImpactSec = (masterUs - DAWN_IMPACT_US) / MICROS_PER_SECOND;
    const impactEnvelope = ease(-0.012, 0, afterImpactSec) * (1 - ease(0.09, 0.14, afterImpactSec));
    const effectiveFlash = Boolean(light.isFlash && !this.reducedFlash);
    const flashIntensity = effectiveFlash ? clamp01(impactEnvelope) : 0;
    const effectiveCameraShake = (suppressShock || !policy.cameraMotionEnabled)
      ? 0
      : shot.shakeIntensity * clamp01(0.45 + 0.55 * impactEnvelope);

    const weaponVisible = masterUs >= 1_620_000 && masterUs < 4_190_000;
    const bladeTrail = weaponVisible
      ? ease(-0.28, -0.02, afterImpactSec) * (1 - ease(0.08, 0.28, afterImpactSec))
      : 0;

    // Deterministic high-speed blade swing velocity vector peaking during shot_4_swing & held at shot_5_impact
    const swingRamp = ease(2.64, 2.86, t) * (1 - ease(3.06, 3.26, t));
    const swingSpeed = weaponVisible ? (0.25 * ease(1.62, 2.64, t) + 2.85 * swingRamp) : 0;
    const swingAngle = lerp(-1.15, 0.85, ease(2.64, 2.92, t));
    const velX = Math.cos(swingAngle) * swingSpeed;
    const velY = Math.sin(swingAngle) * swingSpeed * 0.72;
    const velZ = 0.28 * swingSpeed;

    const smearEffectiveEnabled = Boolean(this.smearEnabled && policy.smearAllowed && weaponVisible && swingSpeed > 0.01);
    const smearEffectiveStrength = smearEffectiveEnabled ? this.smearStrength * policy.smearStrengthScale : 0;

    const blink1 = 1 - ease(0, 0.09, Math.abs(t - 0.48));
    const blink2 = 1 - ease(0, 0.094, Math.abs(t - 4.64));
    const blink = Math.max(0, Math.max(blink1, blink2));
    const eyeMix = ease(0.47, 0.555, t) * (1 - ease(1.12, 1.185, t));
    const gazeX = -0.30 + 0.50 * ease(0.18, 1.52, t) - 0.36 * ease(4.0, 4.8, t);
    const gazeY = 0.15 - 0.52 * ease(0.02, 0.47, t) + 0.38 * ease(1.2, 1.8, t) + 0.25 * ease(4.0, 4.68, t);

    const featherVisible = t < 0.57 || t > 4.18;
    const featherU = t < 0.57 ? ease(0, 0.52, t) : ease(4.2, 4.95, t);
    const featherPos = t < 0.57
      ? [lerp(-0.46, 0.16, featherU), lerp(1.52, 0.94, featherU), lerp(0.32, 0.18, featherU)]
      : [lerp(-0.34, 0.18, featherU), lerp(1.62, 0.92, featherU), lerp(0.28, 0.20, featherU)];

    const windArcIntensity = ease(1.15, 1.55, t) * (1 - ease(2.15, 2.52, t));
    const wingSpread = clamp01(
      0.08 + 0.32 * ease(0.45, 1.32, t) - 0.40 * ease(1.38, 2.38, t)
      + ease(2.66, 3.38, t) * (1 - ease(4.02, 5.08, t))
    );

    const panNormX = clamp01(0.5 + lerp(shot.offsetXStart, shot.offsetXEnd, shotAlpha) * 1.4);
    const panNormY = clamp01(0.48 - lerp(shot.targetYStart, shot.targetYEnd, shotAlpha) * 0.18);

    return {
      workId: DAWN_WORK_ID,
      playInstanceId: this.playInstanceId,
      active: this.active,
      paused: this.paused,
      cancelled: this.cancelled,
      completed: masterUs >= DAWN_DURATION_US,
      masterUs,
      localMotionUs,
      durationUs: DAWN_DURATION_US,
      activeDurationUs: DAWN_DURATION_US,
      progress: masterUs / DAWN_DURATION_US,
      shotIndex: shot.index,
      shotId: shot.id,
      framing: shot.framing,
      isHitStop: shot.isHitStop,
      comboStep: -1,
      comboStepName: null,
      comboStepLocalUs: 0,
      unlockedComboSteps: 0,
      queuedComboSteps: 0,
      camera: {
        yawDeg: policy.cameraMotionEnabled ? lerp(shot.yawStart, shot.yawEnd, shotAlpha) : 0,
        pitchDeg: policy.cameraMotionEnabled ? lerp(shot.pitchStart, shot.pitchEnd, shotAlpha) : 0,
        zoom: policy.cameraMotionEnabled ? lerp(shot.zoomStart, shot.zoomEnd, shotAlpha) : 1.0,
        targetY: policy.cameraMotionEnabled ? lerp(shot.targetYStart, shot.targetYEnd, shotAlpha) : 0,
        offsetX: policy.cameraMotionEnabled ? lerp(shot.offsetXStart, shot.offsetXEnd, shotAlpha) : 0,
        rollDeg: policy.cameraMotionEnabled ? lerp(shot.rollStart, shot.rollEnd, shotAlpha) : 0,
        rawShakeIntensity: shot.shakeIntensity,
        effectiveCameraShake,
      },
      lighting: {
        id: light.id,
        keyLightHex: light.keyLightHex,
        rimLightHex: light.rimLightHex,
        exposure: effectiveFlash ? light.exposure : Math.min(1.15, light.exposure),
        backdropBrightness: light.backdropBrightness,
        stageOnly: true,
        rawIsFlash: light.isFlash,
        effectiveFlash,
        flashIntensity,
      },
      expression: { blink, eyeMix, gazeX, gazeY },
      weapon: {
        visible: weaponVisible,
        kind: weaponVisible ? 'Katana' : 'None',
        morphVariant: 'feather_to_blade',
        emitBladeTrail: weaponVisible,
        bladeTrail,
        pivotWorld: [0.22, 0.96, 0.14],
        tipWorld: [0.22 + Math.cos(swingAngle) * 0.92, 0.96 + Math.sin(swingAngle) * 0.92, 0.24],
        velocityWorld: [velX, velY, velZ],
      },
      vfx: {
        featherVisible,
        featherPos,
        windArcIntensity,
        slashIntensity: clamp01(bladeTrail + impactEnvelope * (this.reducedFlash ? 0.35 : 0.95)),
        wingSpread,
        maxParticles: policy.maxParticles,
        particleScale: policy.particleScale,
        depthVfxEnabled: policy.depthVfxEnabled,
        splitFrontBackArc: policy.splitFrontBackArc,
        bloomEnabled: policy.bloomEnabled,
      },
      smear: {
        allowed: policy.smearAllowed,
        enabled: smearEffectiveEnabled,
        strength: smearEffectiveStrength,
        velocity: smearEffectiveEnabled ? [velX, velY, velZ] : [0, 0, 0],
        pivot: [0.22, 0.96, 0.14],
      },
      audio: {
        muted: audioMuted,
        scrubbingMuted: this.scrubbingMuted,
        stopAllAudioRequested: this.stopAllAudioRequested,
        panNormX,
        panNormY,
      },
      tier: policy,
      reducedFlash: this.reducedFlash,
    };
  }

  _sampleCombo(overrideMasterUs, policy, suppressShock, audioMuted) {
    const activeDur = this.activeDurationUs || COMBO_DURATION_US;
    const masterUs = Math.max(0, Math.min(activeDur, Math.round(
      overrideMasterUs !== undefined ? Number(overrideMasterUs) : this.positionUs
    )));

    let step = COMBO_STEPS[0];
    for (let i = 0; i < COMBO_STEPS.length; i++) {
      const s = COMBO_STEPS[i];
      if (masterUs >= s.startUs && (masterUs < s.endUs || (masterUs === activeDur && s.endUs === activeDur))) {
        step = s;
        break;
      }
    }

    const comboTimeSegs = [
      { id: 'combo_hitstop_3', startUs: COMBO_STEPS[2].impactUs, endUs: COMBO_STEPS[2].hitStopEndUs, targetId: 'dawn_combo_motion', ratePpm: 0, isHitStop: true },
    ];
    const localMotionUs = evaluateLocalTrackTimeUs(comboTimeSegs, 'dawn_combo_motion', masterUs, COMBO_DURATION_US);
    const comboStepLocalUs = Math.max(0, Math.min(step.durationUs, localMotionUs - step.startUs));

    const afterSec = (masterUs - step.impactUs) / MICROS_PER_SECOND;
    const isHitStop = step.step === 2 && masterUs >= step.impactUs && masterUs < step.hitStopEndUs;
    const slashPulse = ease(-0.14, 0, afterSec) * (1 - ease(0.04, 0.22, afterSec));
    const speed = 2.6 * slashPulse;
    const vel = [step.swingDir[0] * speed, step.swingDir[1] * speed, step.swingDir[2] * speed];
    const smearEffectiveEnabled = Boolean(this.smearEnabled && policy.smearAllowed && speed > 0.01);
    const smearEffectiveStrength = smearEffectiveEnabled ? this.smearStrength * policy.smearStrengthScale : 0;

    const rawIsFlash = Math.abs(afterSec) < 0.055 && step.step === 2;
    const effectiveFlash = Boolean(rawIsFlash && !this.reducedFlash);
    const flashIntensity = effectiveFlash ? clamp01(slashPulse * 0.75) : 0;
    const effectiveCameraShake = (suppressShock || !policy.cameraMotionEnabled)
      ? 0
      : step.shakeIntensity * slashPulse;

    const yawDir = step.step === 1 ? -1 : 1;
    const yawDeg = policy.cameraMotionEnabled ? yawDir * (-16 + 32 * ease(-0.17, 0.18, afterSec)) : 0;

    return {
      workId: COMBO_WORK_ID,
      playInstanceId: this.playInstanceId,
      active: this.active,
      paused: this.paused,
      cancelled: this.cancelled,
      completed: masterUs >= activeDur,
      masterUs,
      localMotionUs,
      durationUs: COMBO_DURATION_US,
      activeDurationUs: activeDur,
      progress: activeDur > 0 ? masterUs / activeDur : 0,
      shotIndex: step.step,
      shotId: step.id,
      framing: `combo_${step.id}`,
      isHitStop,
      comboStep: step.step,
      comboStepName: step.name,
      comboStepLocalUs,
      unlockedComboSteps: this.unlockedComboSteps,
      queuedComboSteps: this.comboQueue.length,
      camera: {
        yawDeg,
        pitchDeg: policy.cameraMotionEnabled ? 3 - 8 * slashPulse : 0,
        zoom: policy.cameraMotionEnabled ? 0.92 + 0.14 * slashPulse : 1.0,
        targetY: -0.18,
        offsetX: 0,
        rollDeg: policy.cameraMotionEnabled ? -2.5 * slashPulse * yawDir : 0,
        rawShakeIntensity: step.shakeIntensity,
        effectiveCameraShake,
      },
      lighting: {
        id: `combo_light_${step.step + 1}`,
        keyLightHex: step.step === 2 ? '#FFE6C4' : '#63D9E7',
        rimLightHex: '#E9C782',
        exposure: effectiveFlash ? 1.3 : 1.05,
        backdropBrightness: 0.92,
        stageOnly: true,
        rawIsFlash,
        effectiveFlash,
        flashIntensity,
      },
      expression: { blink: 0, eyeMix: 0, gazeX: 0.16 * slashPulse, gazeY: -0.04 },
      weapon: {
        visible: true,
        kind: 'Katana',
        morphVariant: 'feather_to_blade',
        emitBladeTrail: true,
        bladeTrail: slashPulse,
        pivotWorld: [0.18, 0.95, 0.14],
        tipWorld: [0.18 + step.swingDir[0] * 0.85, 0.95 + step.swingDir[1] * 0.85, 0.24],
        velocityWorld: vel,
      },
      vfx: {
        featherVisible: false,
        featherPos: [0, 1.0, 0.2],
        windArcIntensity: slashPulse * 0.7,
        slashIntensity: slashPulse,
        wingSpread: clamp01(0.16 + 0.68 * slashPulse),
        maxParticles: policy.maxParticles,
        particleScale: policy.particleScale,
        depthVfxEnabled: policy.depthVfxEnabled,
        splitFrontBackArc: policy.splitFrontBackArc,
        bloomEnabled: policy.bloomEnabled,
      },
      smear: {
        allowed: policy.smearAllowed,
        enabled: smearEffectiveEnabled,
        strength: smearEffectiveStrength,
        velocity: smearEffectiveEnabled ? vel : [0, 0, 0],
        pivot: [0.18, 0.95, 0.14],
      },
      audio: {
        muted: audioMuted,
        scrubbingMuted: this.scrubbingMuted,
        stopAllAudioRequested: this.stopAllAudioRequested,
        panNormX: step.panNormX,
        panNormY: step.panNormY,
      },
      tier: policy,
      reducedFlash: this.reducedFlash,
    };
  }

  getTelemetry() {
    return {
      workId: this.workId,
      playInstanceId: this.playInstanceId,
      active: this.active,
      paused: this.paused,
      cancelled: this.cancelled,
      positionUs: this.positionUs,
      durationUs: this.durationUs,
      activeDurationUs: this.activeDurationUs,
      tier: this.tierPolicy.name,
      tierId: this.tier,
      reducedFlash: this.reducedFlash,
      audioMuted: this.audioMuted,
      smearEnabled: this.smearEnabled,
      unlockedComboSteps: this.unlockedComboSteps,
      queuedComboSteps: this.comboQueue.length,
      firedEvents: this._firedEventIds.size,
      realtimeBlockedByStaticTier: this.realtimeBlockedByStaticTier,
    };
  }
}

function fnv1a64Hex(text) {
  let h = 0xcbf29ce484222325n;
  const prime = 0x100000001b3n;
  const mask = 0xffffffffffffffffn;
  for (let i = 0; i < text.length; i++) {
    h ^= BigInt(text.charCodeAt(i) & 0xff);
    h = (h * prime) & mask;
  }
  return h.toString(16).padStart(16, '0');
}

/**
 * Deterministic offline verification helper aligned with `FtcsUpgradeMapper.VerifyOfflineExport`.
 * For 《一羽破晓》 at 60fps / 48kHz: exact 312 frames, 2.92s bracketed by frames 175 & 176,
 * dispatched in frame 175, audio sample offset 140,160, 0 duplicates, reproducible frame digest.
 */
export function verifyDeterministicExport(workId = DAWN_WORK_ID, fps = 60, audioSampleRateHz = 48_000, options = {}) {
  const isCombo = workId === COMBO_WORK_ID;
  const director = new DawnPerformanceDirector({
    tier: options.tier ?? 3,
    reducedFlash: Boolean(options.reducedFlash),
    smearEnabled: options.smearEnabled !== false,
  });

  if (isCombo) {
    director.triggerComboInput({
      playInstanceId: `deterministic:${COMBO_WORK_ID}:${fps}`,
      fullCombo: true,
      allowOfflineInStatic: true,
    });
  } else {
    director.startDawnUltimate({
      playInstanceId: `deterministic:${DAWN_WORK_ID}:${fps}`,
      allowOfflineInStatic: true,
    });
  }

  const durationUs = director.durationUs;
  const frameCount = computeFrameCount(durationUs, fps);
  const seen = new Set();
  const visitedShots = new Set();
  let duplicateEventCount = 0;
  let impactDispatchedFrame = null;
  const impactEventId = isCombo ? 'marker:impact_1' : 'marker:impact';
  const impactUs = isCombo ? COMBO_IMPACT_US[0] : DAWN_IMPACT_US;
  const lines = [];

  for (let frame = 0; frame < frameCount; frame++) {
    const startUs = computeFrameTimeUs(frame, fps);
    const endUs = Math.min(durationUs, computeFrameTimeUs(frame + 1, fps));
    const sample = director.sample();
    visitedShots.add(sample.shotId);
    const fired = director.advanceUs(endUs - startUs);

    let line = `${frame}|${startUs}|${sample.localMotionUs}|${sample.shotId}|${sample.lighting.effectiveFlash ? 1 : 0}|${Math.round(sample.camera.effectiveCameraShake * 1000)}`;
    for (const ev of fired) {
      if (seen.has(ev.eventId)) duplicateEventCount += 1;
      else seen.add(ev.eventId);
      if (ev.eventId === impactEventId && impactDispatchedFrame === null) {
        impactDispatchedFrame = frame;
      }
      line += `;${ev.eventId}@${ev.timeUs}`;
    }
    lines.push(line);
  }

  const { floorFrame, ceilFrame } = findBracketingFrames(impactUs, fps);
  const impactAudioSampleOffset = computeAudioSampleOffset(impactUs, audioSampleRateHz);

  return {
    workId: director.workId,
    fps,
    audioSampleRateHz,
    durationUs,
    frameCount,
    impactFloorFrame: floorFrame,
    impactCeilFrame: ceilFrame,
    impactDispatchedFrame,
    impactAudioSampleOffset,
    totalUniqueFiredEvents: seen.size,
    duplicateEventCount,
    visitedShots: Array.from(visitedShots),
    frameDigest: fnv1a64Hex(lines.join('\n')),
  };
}
