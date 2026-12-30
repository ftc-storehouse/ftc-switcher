import * as THREE from 'three';
import { COMBO_STEPS, COMBO_WORK_ID, DAWN_WORK_ID, MICROS_PER_SECOND } from './dawnPerformance.js';

/**
 * Full 54-bone + 30-finger + face/blink/gaze/lip-sync VRM humanoid animation engine for StageHost.
 *
 * Ports v3.4's analytical PerformanceMotions kinematics (all 24 daily, combat, and Dawn clips)
 * into zero-allocation 60-240Hz smooth SLERP playback with:
 * - Automatic VRM 0.x / VRM 1.0 normalized-bone coordinate conjugation (exact R_y(pi) transform)
 * - Critically-damped SLERP crossfade / inertialization (zero bone pop between any clips)
 * - Continuous organic blinking, expressionManager blending, cursor LookAt IK, and real-time TTS lip-sync
 * - Optional external .vrma (VRMC_vrm_animation) GLTF clip playback on the same pipeline
 */

const DEG2RAD = Math.PI / 180;

export const HUMANOID_BONES = [
  'hips', 'spine', 'chest', 'upperChest', 'neck', 'head', 'leftEye', 'rightEye',
  'leftShoulder', 'leftUpperArm', 'leftLowerArm', 'leftHand',
  'rightShoulder', 'rightUpperArm', 'rightLowerArm', 'rightHand',
  'leftUpperLeg', 'leftLowerLeg', 'leftFoot', 'leftToes',
  'rightUpperLeg', 'rightLowerLeg', 'rightFoot', 'rightToes',
  'leftThumbMetacarpal', 'leftThumbProximal', 'leftThumbDistal',
  'leftIndexProximal', 'leftIndexIntermediate', 'leftIndexDistal',
  'leftMiddleProximal', 'leftMiddleIntermediate', 'leftMiddleDistal',
  'leftRingProximal', 'leftRingIntermediate', 'leftRingDistal',
  'leftLittleProximal', 'leftLittleIntermediate', 'leftLittleDistal',
  'rightThumbMetacarpal', 'rightThumbProximal', 'rightThumbDistal',
  'rightIndexProximal', 'rightIndexIntermediate', 'rightIndexDistal',
  'rightMiddleProximal', 'rightMiddleIntermediate', 'rightMiddleDistal',
  'rightRingProximal', 'rightRingIntermediate', 'rightRingDistal',
  'rightLittleProximal', 'rightLittleIntermediate', 'rightLittleDistal',
];

export const BONE_INDEX = Object.fromEntries(HUMANOID_BONES.map((name, idx) => [name, idx]));
export const BONE_COUNT = HUMANOID_BONES.length;

export const MAX_PHYSICS_SUBSTEP_SEC = 1 / 60;
export const MAX_TOTAL_PHYSICS_DT_SEC = 0.25;

/**
 * Resolves the canonical clip and local motion time (seconds) for a DawnPerformanceDirector sample.
 * Uses the unified contract (`shotId`, `comboStep`, `masterUs`, `localMotionUs`, `COMBO_STEPS`)
 * so Q 3-hit combo plays all 3 authored clips and preserves the 3rd-hit hit-stop hold.
 */
export function resolvePerformanceClipSample(perfSample, clips) {
  if (!perfSample || !perfSample.active || perfSample.cancelled) return null;

  if (perfSample.workId === DAWN_WORK_ID) {
    const clip = clips.get('dawn_ultimate');
    if (!clip) return null;
    const trackUs = Number.isFinite(perfSample.localMotionUs)
      ? perfSample.localMotionUs
      : (Number.isFinite(perfSample.masterUs) ? perfSample.masterUs : 0);
    const sampleTime = Math.max(0, Math.min(clip.durationSec, trackUs / MICROS_PER_SECOND));
    return { clipId: 'dawn_ultimate', clip, sampleTime, stiffness: 32.0 };
  }

  if (perfSample.workId === COMBO_WORK_ID) {
    let step = null;
    if (Number.isInteger(perfSample.comboStep) && perfSample.comboStep >= 0 && perfSample.comboStep < COMBO_STEPS.length) {
      step = COMBO_STEPS[perfSample.comboStep];
    } else if (typeof perfSample.shotId === 'string') {
      step = COMBO_STEPS.find((s) => s.id === perfSample.shotId) || null;
    }
    if (!step) step = COMBO_STEPS[0];

    const clip = clips.get(step.id) || clips.get('dawn_1');
    if (!clip) return null;

    // Derive local step time strictly from COMBO_STEPS + localMotionUs so 3rd-hit hit-stop freezes cleanly.
    const trackUs = Number.isFinite(perfSample.localMotionUs)
      ? perfSample.localMotionUs
      : (Number.isFinite(perfSample.masterUs) ? perfSample.masterUs : 0);
    const localStepUs = Math.max(0, Math.min(step.durationUs, trackUs - step.startUs));
    const sampleTime = Math.max(0, Math.min(clip.durationSec, localStepUs / MICROS_PER_SECOND));
    return { clipId: step.id, clip, sampleTime, stiffness: 34.0 };
  }

  return null;
}

// Curves matching PerformanceMotions.cs
const CURVE_PARAMS = {
  soft: [1 / 3, 0, 2 / 3, 1],
  in: [0.50, 0.0, 0.85, 0.50],
  out: [0.15, 0.55, 0.40, 1.0],
  flow: [0.25, 0.25, 0.75, 0.75],
  strike: [0.34, 0.36, 0.54, 0.96],
};

function solveCubicBezier(u, x1, y1, x2, y2) {
  if (u <= 0) return 0;
  if (u >= 1) return 1;
  let t = u;
  for (let i = 0; i < 4; i++) {
    const it = 1 - t;
    const x = 3 * it * it * t * x1 + 3 * it * t * t * x2 + t * t * t;
    const dx = 3 * it * it * x1 + 6 * it * t * (x2 - x1) + 3 * t * t * (1 - x2);
    if (Math.abs(dx) < 1e-5) break;
    t = Math.max(0, Math.min(1, t - (x - u) / dx));
  }
  const it = 1 - t;
  return 3 * it * it * t * y1 + 3 * it * t * t * y2 + t * t * t;
}

const _tmpEuler = new THREE.Euler(0, 0, 0, 'YXZ');
const _tmpMat4 = new THREE.Matrix4();
const _tmpAxisX = new THREE.Vector3();
const _tmpAxisY = new THREE.Vector3();
const _tmpAxisZ = new THREE.Vector3();
const _tmpVecA = new THREE.Vector3();
const _tmpVecB = new THREE.Vector3();
const _tmpQuatA = new THREE.Quaternion();
const _tmpQuatB = new THREE.Quaternion();
const _tmpQuatC = new THREE.Quaternion();

/** Matches System.Numerics.Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll) (YXZ intrinsic). */
function rotDeg(pitchDeg, yawDeg, rollDeg) {
  _tmpEuler.set(pitchDeg * DEG2RAD, yawDeg * DEG2RAD, rollDeg * DEG2RAD, 'YXZ');
  return new THREE.Quaternion().setFromEuler(_tmpEuler).normalize();
}

function makeBody(opts = {}) {
  return {
    x: opts.x ?? 0,
    y: opts.y ?? -0.012,
    z: opts.z ?? 0,
    hip: opts.hip ?? 0,
    twist: opts.twist ?? 0,
    pitch: opts.pitch ?? 0,
    lean: opts.lean ?? 0,
    turn: opts.turn ?? 0,
    nod: opts.nod ?? 0,
    tilt: opts.tilt ?? 0,
  };
}

function makeArm(out, up, front, elbow = 20, twist = 0, reach = 0, bend = 0, curl = 0.18, point = 0, spread = 0) {
  return { out, up, front, elbow, twist, reach, bend, curl, point, spread };
}

function makeLeg(lift = 0, knee = 0, toe = 0, out = 0) {
  return { lift, knee, toe, out };
}

function makeFace(t, smile = 0, blink = 0, brow = 0, mouth = 0, lookX = 0, lookY = 0) {
  return { t, smile, blink, brow, mouth, lookX, lookY };
}

const REST_R = makeArm(0.177, -0.955, 0.13, 8, -7, -3, 3, 0.21);
const REST_L = makeArm(0.155, -0.966, 0.11, 6, -5, -2, 2, 0.16);
const REST_LEG = makeLeg(0, 0, 0, 0);

const GUARD = makeArm(0.30, -0.53, 0.51, 45, 24, 6, 3, 0.73);
const FAN = makeArm(0.86, -0.36, 0.12, 35, -22, 10, 0, 0.12, 0, 0.84);
const HIGH = makeArm(0.57, 0.55, 0.48, 62, 28, 6, -4, 0.96);
const DRAW_BACK = makeArm(0.72, 0.16, -0.52, 52, 33, 8, 0, 0.94);
const CROSS = makeArm(-0.50, -0.23, 0.74, 32, -44, 8, 4, 0.95);
const POINT = makeArm(0.02, 0.07, 0.93, 14, -15, 0, 6, 0.80, 1);
const PALM = makeArm(0.16, -0.32, 0.68, 28, -62, -12, 12, 0.06, 0, 0.65);
const HEART = makeArm(-0.19, -0.14, 0.54, 60, 18, -4, 4, 0.42);
const SKIP = makeLeg(46, 85, 12, 9);

function homeBeat(t) {
  return { t, body: makeBody(), r: REST_R, l: REST_L, right: REST_LEG, left: REST_LEG, ease: 'soft' };
}

function fingerQuat(left, f, curl, point = 0, spread = 0) {
  const s = left ? 1 : -1;
  const digit = Math.floor(f / 3);
  const joint = f % 3;
  if (digit === 0) {
    if (joint === 0) return rotDeg(31 * curl, s * (30 * curl - spread * 8), -s * 21 * curl);
    if (joint === 1) return rotDeg(12 * curl, s * 24 * curl, -s * 16 * curl);
    return rotDeg(0, s * 24 * curl, -s * 6 * curl);
  }
  let c = curl;
  if (digit === 1) c *= 1 - Math.max(0, Math.min(1, point));
  if (digit === 2) c *= 1 - Math.max(0, Math.min(1, point - 1));
  const fold = Math.max(0, Math.min(1, c * (0.86 + 0.055 * digit))) * (joint === 0 ? 63 : joint === 1 ? 83 : 48);
  return rotDeg(0, joint === 0 ? s * (digit - 2.3) * 6 * spread : 0, -s * fold);
}

function solveLimbInto(tracks, poseIdx, poseTime, curve, left, a, leg) {
  const s = left ? 1 : -1;
  const shIdx = left ? BONE_INDEX.leftShoulder : BONE_INDEX.rightShoulder;
  const thIdx = left ? BONE_INDEX.leftUpperLeg : BONE_INDEX.rightUpperLeg;
  const fgStart = left ? BONE_INDEX.leftThumbMetacarpal : BONE_INDEX.rightThumbMetacarpal;

  _tmpVecA.set(s * a.out, a.up, a.front);
  const rawLen = _tmpVecA.length();
  const d = Math.max(0.315, Math.min(0.998, rawLen));
  const aim = rawLen > 1e-6 ? _tmpVecA.clone().divideScalar(rawLen) : new THREE.Vector3(s, 0, 0);

  // Shortest-arc quaternion from +Z to aim
  const cx = -aim.y;
  const cy = aim.x;
  const cz = 0;
  const cw = 1 + aim.z;
  const fromForward = _tmpQuatA.set(cx, cy, cz, cw);
  if (fromForward.lengthSq() < 1e-8) {
    fromForward.set(0, 1, 0, 0);
  } else {
    fromForward.normalize();
  }

  const pole = _tmpVecB
    .set(s * Math.sin(a.elbow * DEG2RAD), -Math.cos(a.elbow * DEG2RAD), 0)
    .applyQuaternion(fromForward);

  const h = Math.sqrt(Math.max(0, 1 - d * d));
  _tmpAxisX.copy(aim).multiplyScalar(d).addScaledVector(pole, h).multiplyScalar(s).normalize();
  _tmpAxisZ.copy(aim).multiplyScalar(h).addScaledVector(pole, -d).normalize();
  _tmpAxisY.crossVectors(_tmpAxisZ, _tmpAxisX).normalize();
  _tmpAxisZ.crossVectors(_tmpAxisX, _tmpAxisY).normalize();

  _tmpMat4.makeBasis(_tmpAxisX, _tmpAxisY, _tmpAxisZ);
  const upperArmWorld = new THREE.Quaternion().setFromRotationMatrix(_tmpMat4).normalize();

  const shrug = Math.max(0, Math.min(17, (a.up + 0.45) * 12));
  const clavicle = rotDeg(0, -s * (a.front * 9 - Math.min(0, a.out) * 7), s * shrug);
  const upperArmLocal = clavicle.clone().invert().multiply(upperArmWorld).normalize();

  const elbowAngleDeg = (2 * Math.acos(d)) / DEG2RAD;
  const lowerArm = rotDeg(0, -s * elbowAngleDeg, 0).multiply(rotDeg(s * a.twist * 0.72, 0, 0)).normalize();
  const hand = rotDeg(s * a.twist * 0.28, 0, 0).multiply(rotDeg(0, s * a.reach, -s * a.bend)).normalize();

  tracks[shIdx][poseIdx] = { t: poseTime, q: clavicle, curve };
  tracks[shIdx + 1][poseIdx] = { t: poseTime, q: upperArmLocal, curve };
  tracks[shIdx + 2][poseIdx] = { t: poseTime, q: lowerArm, curve };
  tracks[shIdx + 3][poseIdx] = { t: poseTime, q: hand, curve };

  for (let f = 0; f < 15; f++) {
    tracks[fgStart + f][poseIdx] = { t: poseTime, q: fingerQuat(left, f, a.curl, a.point, a.spread), curve };
  }

  tracks[thIdx][poseIdx] = { t: poseTime, q: rotDeg(-leg.lift, 0, s * leg.out), curve };
  tracks[thIdx + 1][poseIdx] = { t: poseTime, q: rotDeg(leg.knee, 0, 0), curve };
  tracks[thIdx + 2][poseIdx] = { t: poseTime, q: rotDeg(leg.toe, s * 3, 0), curve };
  tracks[thIdx + 3][poseIdx] = { t: poseTime, q: rotDeg(-leg.toe * 0.24, 0, 0), curve };
}

function compileClip(id, title, poses, faceKeys, opts = {}) {
  const n = poses.length;
  const durationSec = poses[n - 1].t;
  const tracks = Array.from({ length: BONE_COUNT }, () => new Array(n));
  const hipsPos = new Array(n);

  for (let i = 0; i < n; i++) {
    const p = poses[i];
    const b = p.body || makeBody();
    const curve = CURVE_PARAMS[p.ease || 'soft'] || CURVE_PARAMS.soft;

    hipsPos[i] = { t: p.t, x: b.x, y: b.y, z: b.z, curve };
    tracks[BONE_INDEX.hips][i] = { t: p.t, q: rotDeg(b.pitch * 0.19, b.hip, b.lean * 0.27), curve };
    tracks[BONE_INDEX.spine][i] = { t: p.t, q: rotDeg(b.pitch * 0.36, b.twist * 0.38, b.lean * 0.33), curve };
    tracks[BONE_INDEX.chest][i] = { t: p.t, q: rotDeg(b.pitch * 0.27, b.twist * 0.36, b.lean * 0.25), curve };
    tracks[BONE_INDEX.upperChest][i] = { t: p.t, q: rotDeg(b.pitch * 0.18, b.twist * 0.26, b.lean * 0.15), curve };
    tracks[BONE_INDEX.neck][i] = { t: p.t, q: rotDeg(b.nod * 0.37, b.turn * 0.42, b.tilt * 0.30), curve };
    tracks[BONE_INDEX.head][i] = { t: p.t, q: rotDeg(b.nod * 0.63, b.turn * 0.58, b.tilt * 0.70), curve };

    solveLimbInto(tracks, i, p.t, curve, false, p.r || REST_R, p.right || REST_LEG);
    solveLimbInto(tracks, i, p.t, curve, true, p.l || REST_L, p.left || REST_LEG);
  }

  const eyeTrack = faceKeys.map((f) => ({
    t: f.t,
    q: rotDeg(f.lookY * 7, f.lookX * 9, 0),
    curve: CURVE_PARAMS.soft,
  }));
  tracks[BONE_INDEX.leftEye] = eyeTrack;
  tracks[BONE_INDEX.rightEye] = eyeTrack;

  return {
    id,
    title,
    durationSec,
    loop: Boolean(opts.loop),
    combat: Boolean(opts.combat),
    contactSec: opts.hit ?? 0,
    tracks,
    hipsPos,
    faceKeys,
  };
}

export function buildAllBuiltinClips() {
  const clips = new Map();
  const add = (id, title, poses, faceKeys, opts) => {
    clips.set(id, compileClip(id, title, poses, faceKeys, opts));
  };

  // ==================== Daily Motions ====================
  add('idle_breath', '静息 · 微风', [
    homeBeat(0),
    { t: 1.82, body: makeBody({ x: 0.009, y: 0.004, hip: 2, twist: -3, pitch: -1, lean: 1, turn: 3, nod: -2, tilt: 2 }), r: { ...REST_R, front: 0.17 }, l: REST_L },
    { t: 3.41, body: makeBody({ x: -0.008, y: -0.014, hip: -1, twist: 1, pitch: 2, lean: -1, turn: -3, nod: 2, tilt: -1 }), r: REST_R, l: { ...REST_L, front: 0.18 } },
    homeBeat(4.68),
  ], [
    makeFace(0, 6), makeFace(1.9, 14, 0, 0, 0, 0.16, 0.02), makeFace(3.58, 10, 0, 0, 0, -0.10, 0.12), makeFace(4.68, 6),
  ], { loop: true });

  const hello = makeArm(0.50, 0.48, 0.46, 73, 17, 0, -18, 0.06, 0, 0.74);
  const wave = { ...hello, out: 0.25, up: 0.55, bend: 28 };
  add('wave_hello', '回眸 · 挥手', [
    homeBeat(0),
    { t: 0.27, body: makeBody({ turn: 14, tilt: 7 }), r: GUARD, l: REST_L },
    { t: 0.56, body: makeBody({ x: 0.06, y: 0, hip: -7, twist: 4, pitch: 4, lean: 7, turn: 6, nod: -6, tilt: 8 }), r: hello, l: REST_L },
    { t: 0.80, body: makeBody({ lean: 6, tilt: 7 }), r: wave, l: REST_L },
    { t: 1.04, body: makeBody({ lean: 4, tilt: 9 }), r: hello, l: REST_L },
    { t: 1.24, body: makeBody({ lean: 6, tilt: 9 }), r: wave, l: REST_L },
    { t: 1.60, body: makeBody({ nod: 6 }), r: GUARD, l: REST_L },
    homeBeat(1.96),
  ], [
    makeFace(0), makeFace(0.36, 30), makeFace(0.78, 52, 0, 0, 0.23), makeFace(1.31, 56, 0.84), makeFace(1.56, 24), makeFace(1.96),
  ]);

  add('happy_jump', '跃起 · 欢呼', [
    homeBeat(0),
    { t: 0.26, body: makeBody({ y: -0.24, pitch: 18, nod: -8 }), r: GUARD, l: GUARD },
    { t: 0.54, body: makeBody({ x: 0.02, y: 0.34, hip: 12, twist: -8, pitch: -9, lean: -6, nod: -5, tilt: 6 }), r: HIGH, l: HIGH, right: SKIP, left: makeLeg(6, 25, 18), ease: 'out' },
    { t: 0.72, body: makeBody({ y: 0.39, lean: 5 }), r: HIGH, l: FAN, right: SKIP, left: makeLeg(15, 34, 17) },
    { t: 0.99, body: makeBody({ y: -0.15, pitch: 12 }), r: FAN, l: FAN, ease: 'in' },
    homeBeat(1.45),
  ], [
    makeFace(0), makeFace(0.22, 2, 1), makeFace(0.46, 55, 0, 0, 0.36), makeFace(0.85, 64, 0.9, 0, 0.25), makeFace(1.45),
  ], { hit: 0.54 });

  const chin = makeArm(-0.17, 0.05, 0.43, 49, 62, -20, 12, 0.84, 1);
  add('thinking_chin', '托腮 · 思索', [
    { t: 0, body: makeBody({ x: 0.05, y: -0.02, twist: 9, turn: -13, nod: 9 }), r: chin, l: CROSS },
    { t: 1.58, body: makeBody({ x: 0.05, y: -0.04, twist: 10, turn: -21, nod: 2, tilt: 9 }), r: { ...chin, up: 0.10 }, l: CROSS },
    { t: 3.20, body: makeBody({ x: 0.05, y: -0.02, twist: 9, turn: -13, nod: 9 }), r: chin, l: CROSS },
  ], [
    makeFace(0, -6, 0, 0, 0, 0.25), makeFace(1.5, -4, 0, -8, 0, -0.38, -0.32), makeFace(3.2, -6, 0, 0, 0, 0.25),
  ], { loop: true });

  add('stretch_yawn', '晨起 · 伸展', [
    homeBeat(0),
    { t: 0.56, body: makeBody({ nod: 12 }), r: HEART, l: HEART },
    { t: 1.36, body: makeBody({ pitch: -8, lean: 7, nod: -16 }), r: HIGH, l: HIGH },
    { t: 2.09, body: makeBody({ lean: -6, nod: -6 }), r: HIGH, l: FAN },
    { t: 2.48, body: makeBody({ nod: 5 }), r: FAN, l: REST_L },
    homeBeat(3.08),
  ], [
    makeFace(0), makeFace(0.65, 2, 0.8), makeFace(1.43, 11, 1, -15, 0.51), makeFace(2.14, 15, 0.6), makeFace(3.08),
  ]);

  add('sleepy_nod', '困意 · 点头', [
    homeBeat(0),
    { t: 1.67, body: makeBody({ pitch: 5, nod: 12, tilt: -8 }), r: REST_R, l: REST_L },
    { t: 2.05, body: makeBody({ pitch: 12, nod: 24, tilt: -12 }), r: REST_R, l: REST_L, ease: 'in' },
    { t: 2.39, body: makeBody({ pitch: -3, nod: -9 }), r: REST_R, l: REST_L, ease: 'out' },
    homeBeat(3.76),
  ], [
    makeFace(0), makeFace(1.66, 0, 0.9), makeFace(2.15, 0, 1), makeFace(2.39, -9, 0, -12, 0.12), makeFace(3.76),
  ], { loop: true });

  const nearLeg = makeLeg(86, 63, 12);
  const farLeg = makeLeg(87, 107, -8);
  add('sit_edge', '窗沿 · 晃腿', [
    { t: 0, body: makeBody({ y: -0.26, pitch: 5, lean: -3 }), r: REST_R, l: REST_L, right: nearLeg, left: farLeg },
    { t: 0.93, body: makeBody({ y: -0.26, pitch: 6, lean: 4, tilt: 5 }), r: REST_R, l: REST_L, right: farLeg, left: nearLeg },
    { t: 1.86, body: makeBody({ y: -0.26, pitch: 5, lean: -3 }), r: REST_R, l: REST_L, right: nearLeg, left: farLeg },
  ], [
    makeFace(0, 12), makeFace(0.98, 22), makeFace(1.86, 12),
  ], { loop: true });

  add('peek_side', '探头 · 偷看', [
    { t: 0, body: makeBody({ lean: 7, turn: -7 }), r: GUARD, l: HEART },
    { t: 0.69, body: makeBody({ x: -0.12, y: 0, hip: 9, twist: -12, pitch: 6, lean: 19, turn: 12, nod: 4, tilt: 9 }), r: PALM, l: HEART },
    { t: 1.66, body: makeBody({ x: -0.12, lean: 18, turn: 19, tilt: 8 }), r: PALM, l: HEART },
    { t: 2.52, body: makeBody({ lean: 7, turn: -7 }), r: GUARD, l: HEART },
  ], [
    makeFace(0), makeFace(0.83, 14, 0, 0, 0.13, -0.56), makeFace(2.52),
  ], { loop: true });

  add('dance_groove', '踏拍 · 摇摆', [
    { t: 0, body: makeBody({ x: -0.14, y: -0.03, hip: -14, twist: 20, pitch: 4, lean: 8 }), r: GUARD, l: FAN },
    { t: 0.33, body: makeBody({ y: -0.13, pitch: 9 }), r: HEART, l: HEART },
    { t: 0.66, body: makeBody({ x: 0.14, y: -0.03, hip: 14, twist: -20, pitch: 4, lean: -8 }), r: FAN, l: GUARD },
    { t: 0.99, body: makeBody({ y: -0.11, nod: 8 }), r: GUARD, l: GUARD },
    { t: 1.32, body: makeBody({ x: -0.14, y: -0.03, hip: -14, twist: 20, pitch: 4, lean: 8 }), r: GUARD, l: FAN },
  ], [
    makeFace(0, 22), makeFace(0.66, 38, 0, 0, 0.14), makeFace(1.32, 22),
  ], { loop: true, hit: 0.66 });

  add('spin_hero', '转身 · 定势', [
    homeBeat(0),
    { t: 0.26, body: makeBody({ y: -0.18, hip: -38, twist: -22 }), r: CROSS, l: FAN },
    { t: 0.56, body: makeBody({ y: 0.12, hip: 70, twist: 19 }), r: FAN, l: FAN, right: SKIP, ease: 'flow' },
    { t: 0.76, body: makeBody({ y: 0.17, hip: 181, twist: 23 }), r: GUARD, l: FAN, right: SKIP, ease: 'flow' },
    { t: 0.98, body: makeBody({ y: 0.03, hip: 302, twist: 24, turn: 30 }), r: DRAW_BACK, l: HEART, left: SKIP, ease: 'flow' },
    { t: 1.14, body: makeBody({ x: 0.08, y: -0.18, hip: 381, twist: 12, turn: -34 }), r: FAN, l: GUARD },
    homeBeat(1.76),
  ], [
    makeFace(0), makeFace(0.32, -14), makeFace(1.14, 16), makeFace(1.76),
  ], { hit: 1.14 });

  // ==================== Combat Motions ====================
  const addStrike = (id, title, draw, strike, support, finish, turn, hit, duration, lift = 0, lean = 0, magic = false) => {
    const dir = Math.sign(turn) || 1;
    const wind = makeBody({ x: -dir * 0.12, y: -0.14, z: -0.04, hip: -turn * 0.67, twist: -turn * 0.41, pitch: 7, lean: -lean, turn: turn * 0.65, nod: 5 });
    const hitPose = makeBody({ x: 0.10 * dir, y: lift - 0.085, z: 0.15, hip: turn * 0.65, twist: turn * 0.49, pitch: 13, lean, turn: -turn * 0.76, nod: -10 });
    add(id, title, [
      homeBeat(0),
      { t: hit * 0.43, body: makeBody({ y: -0.05, twist: -turn * 0.45 }), r: GUARD, l: HEART },
      { t: hit * 0.75, body: wind, r: draw, l: magic ? PALM : FAN },
      { t: hit * 0.87, body: { ...wind, y: -0.18 }, r: draw, l: support },
      { t: hit, body: hitPose, r: strike, l: support, right: lift > 0 ? SKIP : REST_LEG, ease: 'strike' },
      { t: hit + (duration - hit) * 0.25, body: { ...hitPose, pitch: 18, y: -0.16 }, r: finish, l: magic ? PALM : FAN, ease: 'out' },
      { t: duration * 0.88, body: makeBody({ nod: 6, hip: turn * 0.4 }), r: GUARD, l: REST_L },
      homeBeat(duration),
    ], [
      makeFace(0), makeFace(hit * 0.56, -18, 0, 14), makeFace(hit, -31, 0, 25, 0.22), makeFace(duration * 0.81, -8, 0, 8), makeFace(duration),
    ], { hit, combat: true });
  };

  addStrike('combo_slash_1', '流刃 · 横斩', DRAW_BACK, CROSS, GUARD, { ...CROSS, up: -0.48 }, 35, 0.32, 0.72, 0, -8);
  addStrike('combo_slash_2', '流刃 · 上挑', CROSS, HIGH, FAN, DRAW_BACK, -42, 0.41, 0.85, 0, 13);
  addStrike('combo_slash_3', '流刃 · 重劈', HIGH, POINT, HEART, GUARD, 27, 0.60, 1.12, 0.26, 0);
  addStrike('skill_iaijutsu', '藏锋 · 拔刀', CROSS, DRAW_BACK, HEART, FAN, -49, 0.68, 1.38, 0, 10);

  // ==================== Dawn Q (3-Hit) & R Ultimate ====================
  const ready = makeBody({ x: -0.05, y: -0.12, z: 0.06, hip: -23, twist: -18, pitch: 10, lean: 7, turn: 28, nod: -6 });
  const cut = makeBody({ x: 0.15, y: -0.12, z: 0.14, hip: 27, twist: 18, pitch: 12, lean: -11, turn: -28, nod: -9 });
  const high = makeBody({ x: -0.09, y: 0.09, z: 0, hip: -32, twist: -22, pitch: -8, lean: 7, turn: 29, nod: 4 });
  const edge = { ...CROSS, up: -0.44, front: 0.66 };
  const wing = { ...FAN, up: 0.08 };
  const fierce = (t) => makeFace(t, -29, 0, 24, 0.13);

  add('dawn_1', '掠羽', [
    homeBeat(0),
    { t: 0.15, body: ready, r: DRAW_BACK, l: HEART },
    { t: 0.23, body: { ...ready, pitch: 15 }, r: DRAW_BACK, l: GUARD },
    { t: 0.30, body: cut, r: CROSS, l: FAN, ease: 'strike' },
    { t: 0.40, body: { ...cut, lean: -15 }, r: edge, l: wing, ease: 'out' },
    { t: 0.65, body: { ...cut, pitch: 5 }, r: edge, l: GUARD },
  ], [makeFace(0), fierce(0.28), makeFace(0.65, -14)], { hit: 0.30, combat: true });

  add('dawn_2', '回岚', [
    { t: 0, body: { ...cut, pitch: 5 }, r: edge, l: GUARD },
    { t: 0.23, body: { ...cut, y: -0.25 }, r: edge, l: FAN },
    { t: 0.37, body: high, r: HIGH, l: wing, right: SKIP, ease: 'strike' },
    { t: 0.56, body: { ...high, y: 0.02 }, r: DRAW_BACK, l: FAN },
    { t: 0.78, body: ready, r: GUARD, l: FAN },
  ], [makeFace(0, -14), fierce(0.37), makeFace(0.78, -12)], { hit: 0.37, combat: true });

  add('dawn_3', '坠星', [
    { t: 0, body: ready, r: GUARD, l: FAN },
    { t: 0.19, body: { ...ready, y: -0.27 }, r: HIGH, l: HEART },
    { t: 0.41, body: { ...high, y: 0.42 }, r: HIGH, l: wing, right: SKIP, left: makeLeg(12, 34, 15), ease: 'out' },
    { t: 0.55, body: { ...high, y: 0.35 }, r: HIGH, l: FAN, right: SKIP },
    { t: 0.65, body: { ...cut, y: -0.32, pitch: 27 }, r: edge, l: DRAW_BACK, ease: 'strike' },
    { t: 0.79, body: { ...cut, y: -0.34, pitch: 29 }, r: GUARD, l: FAN },
    homeBeat(1.12),
  ], [makeFace(0, -12), fierce(0.62), makeFace(0.82, -9), makeFace(1.12)], { hit: 0.65, combat: true });

  add('dawn_ultimate', '一羽破晓', [
    homeBeat(0),
    { t: 0.46, body: makeBody({ turn: -13, nod: -9, tilt: -5 }), r: PALM, l: REST_L },
    { t: 1.12, body: makeBody({ lean: 6, turn: 14, nod: 7 }), r: HEART, l: HEART },
    { t: 1.40, body: makeBody({ y: -0.08, hip: 16, twist: 12, nod: 19 }), r: HEART, l: CROSS },
    { t: 1.91, body: makeBody({ x: 0.05, y: 0.06, hip: -13, twist: 6, pitch: -12, nod: -12 }), r: FAN, l: wing, right: makeLeg(15, 32, 10), left: makeLeg(0, 16, 16), ease: 'out' },
    { t: 2.24, body: ready, r: GUARD, l: FAN },
    { t: 2.56, body: { ...ready, y: -0.24, pitch: 22 }, r: CROSS, l: HEART },
    { t: 2.76, body: { ...cut, y: -0.22, hip: 19 }, r: { ...edge, up: -0.58 }, l: HEART, ease: 'in' },
    { t: 2.92, body: { ...high, y: 0.07, lean: 14 }, r: HIGH, l: DRAW_BACK, right: makeLeg(34, 57, 19), ease: 'strike' },
    { t: 3.22, body: { ...high, y: 0.24, lean: 7 }, r: DRAW_BACK, l: FAN, right: SKIP, left: makeLeg(8, 22, 16), ease: 'out' },
    { t: 3.90, body: makeBody({ x: 0.06, y: 0.10, hip: -18, twist: 7, pitch: -6, turn: 14 }), r: FAN, l: wing, right: makeLeg(13, 37, 10), left: makeLeg(0, 12, 10) },
    { t: 4.29, body: makeBody({ turn: -18, nod: 9 }), r: { ...PALM, up: -0.10 }, l: REST_L },
    { t: 4.71, body: makeBody({ turn: -13, nod: 6, tilt: 5 }), r: { ...PALM, up: -0.07 }, l: HEART },
    homeBeat(5.20),
  ], [
    makeFace(0), makeFace(0.45, 0, 0, -6, 0.10), makeFace(1.12, -17), makeFace(1.42, -20, 0.92), makeFace(1.90, -24, 0, 14),
    makeFace(2.60, -31, 0, 26), fierce(2.92), makeFace(3.59, -15), makeFace(4.29, 4), makeFace(4.87, 25), makeFace(5.20),
  ], { hit: 2.92, combat: true });

  return clips;
}

function sampleTrackQuat(track, timeSec, outQuat) {
  const n = track.length;
  if (n === 0) return outQuat.identity();
  if (n === 1 || timeSec <= track[0].t) return outQuat.copy(track[0].q);
  if (timeSec >= track[n - 1].t) return outQuat.copy(track[n - 1].q);

  let lo = 0;
  let hi = n - 1;
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1;
    if (track[mid].t <= timeSec) lo = mid;
    else hi = mid;
  }
  const a = track[lo];
  const b = track[hi];
  const span = Math.max(1e-6, b.t - a.t);
  const u = (timeSec - a.t) / span;
  const c = b.curve || CURVE_PARAMS.soft;
  const k = solveCubicBezier(u, c[0], c[1], c[2], c[3]);
  return outQuat.copy(a.q).slerp(b.q, k);
}

function sampleHipsPos(keys, timeSec, outVec) {
  const n = keys.length;
  if (n === 0) return outVec.set(0, 0, 0);
  if (n === 1 || timeSec <= keys[0].t) return outVec.set(keys[0].x, keys[0].y, keys[0].z);
  if (timeSec >= keys[n - 1].t) return outVec.set(keys[n - 1].x, keys[n - 1].y, keys[n - 1].z);

  let lo = 0;
  let hi = n - 1;
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1;
    if (keys[mid].t <= timeSec) lo = mid;
    else hi = mid;
  }
  const a = keys[lo];
  const b = keys[hi];
  const span = Math.max(1e-6, b.t - a.t);
  const u = (timeSec - a.t) / span;
  const c = b.curve || CURVE_PARAMS.soft;
  const k = solveCubicBezier(u, c[0], c[1], c[2], c[3]);
  return outVec.set(
    a.x + (b.x - a.x) * k,
    a.y + (b.y - a.y) * k,
    a.z + (b.z - a.z) * k
  );
}

function sampleFace(keys, timeSec, outFace) {
  const n = keys.length;
  if (n === 0) {
    outFace.smile = 0; outFace.blink = 0; outFace.brow = 0; outFace.mouth = 0; outFace.lookX = 0; outFace.lookY = 0;
    return outFace;
  }
  if (n === 1 || timeSec <= keys[0].t) {
    Object.assign(outFace, keys[0]);
    return outFace;
  }
  if (timeSec >= keys[n - 1].t) {
    Object.assign(outFace, keys[n - 1]);
    return outFace;
  }
  let lo = 0;
  let hi = n - 1;
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1;
    if (keys[mid].t <= timeSec) lo = mid;
    else hi = mid;
  }
  const a = keys[lo];
  const b = keys[hi];
  const k = Math.max(0, Math.min(1, (timeSec - a.t) / Math.max(1e-6, b.t - a.t)));
  const s = k * k * (3 - 2 * k);
  outFace.smile = a.smile + (b.smile - a.smile) * s;
  outFace.blink = a.blink + (b.blink - a.blink) * s;
  outFace.brow = a.brow + (b.brow - a.brow) * s;
  outFace.mouth = a.mouth + (b.mouth - a.mouth) * s;
  outFace.lookX = a.lookX + (b.lookX - a.lookX) * s;
  outFace.lookY = a.lookY + (b.lookY - a.lookY) * s;
  return outFace;
}

export class VrmStageAnimator {
  constructor() {
    this.clips = buildAllBuiltinClips();
    this.vrm = null;
    this.isVrm0 = true;
    this.boneNodes = new Array(BONE_COUNT).fill(null);
    this.hipsRestPos = new THREE.Vector3(0, 0.9, 0);

    // Preallocated pose buffers (zero GC per frame)
    this.curQuats = Array.from({ length: BONE_COUNT }, () => new THREE.Quaternion());
    this.targetQuats = Array.from({ length: BONE_COUNT }, () => new THREE.Quaternion());
    this.curHips = new THREE.Vector3();
    this.targetHips = new THREE.Vector3();
    this.sampleFaceOut = { smile: 0, blink: 0, brow: 0, mouth: 0, lookX: 0, lookY: 0 };

    // Playback state
    this.baseClipId = 'idle_breath';
    this.baseTime = 0;
    this.actionClipId = null;
    this.actionTime = 0;
    this.externalClip = null; // optional .vrma animation
    this.externalTime = 0;

    // Crossfade smoothing speed (Hz)
    this.poseStiffness = 14.0;
    this.hasInitializedPose = false;

    // Organic blink, emotion, gaze, and live voice lip-sync overlays
    this.blinkTimer = 1.8;
    this.blinkPhase = -1;
    this.cursorLookX = 0;
    this.cursorLookY = 0;
    this.smoothLookX = 0;
    this.smoothLookY = 0;

    this.emotionOverride = 'neutral';
    this.emotionWeight = 0;
    this.emotionHoldSec = 0;
    this.lipSyncValue = 0;
    this.lipSyncTarget = 0;
    this.lipSyncDecayTimer = 0;
    this.lipSyncTime = 0;
  }

  attachVrm(vrm) {
    this.vrm = vrm;
    this.isVrm0 = !vrm || (vrm.meta && vrm.meta.metaVersion === '0');
    this.boneNodes.fill(null);
    this.hasInitializedPose = false;

    if (!vrm || !vrm.humanoid) return;
    for (let i = 0; i < BONE_COUNT; i++) {
      this.boneNodes[i] = vrm.humanoid.getNormalizedBoneNode(HUMANOID_BONES[i]) || null;
    }
    const hipsNode = this.boneNodes[BONE_INDEX.hips];
    if (hipsNode) {
      this.hipsRestPos.copy(hipsNode.position);
    }
    // Snap immediately into rest breathing pose on first attach so there is never a T-pose flash!
    this.update(0.016, null);
  }

  detachVrm() {
    this.vrm = null;
    this.boneNodes.fill(null);
    this.hasInitializedPose = false;
    this.lastClipId = 'idle_breath';
    this.lastSampleTimeSec = 0;
    this.lastPhysicsSubsteps = 0;
  }

  hasClip(clipId) {
    return typeof clipId === 'string' && this.clips.has(clipId);
  }

  playMotion(clipId, opts = {}) {
    if (!clipId || !this.clips.has(clipId)) return false;
    const clip = this.clips.get(clipId);
    if (clip.loop && !opts.oneShot) {
      this.baseClipId = clipId;
      this.baseTime = 0;
      this.actionClipId = null;
      this.actionTime = 0;
      this.poseStiffness = 11.0;
    } else {
      this.actionClipId = clipId;
      this.actionTime = 0;
      this.poseStiffness = clip.combat ? 26.0 : 15.0;
    }
    return true;
  }

  cancelAction() {
    this.actionClipId = null;
    this.actionTime = 0;
    this.externalClip = null;
    this.externalTime = 0;
    this.poseStiffness = 14.0;
  }

  setEmotion(emotion, holdSec = 4.5) {
    const clean = typeof emotion === 'string' ? emotion.trim().toLowerCase() : 'neutral';
    this.emotionOverride = clean || 'neutral';
    this.emotionHoldSec = Math.max(0.5, Number(holdSec) || 4.5);
  }

  setLipSync(level, holdSec = 0.25) {
    this.lipSyncTarget = Math.max(0, Math.min(1, Number(level) || 0));
    this.lipSyncDecayTimer = holdSec;
  }

  setCursorLook(normX, normY) {
    this.cursorLookX = Math.max(-1, Math.min(1, Number(normX) || 0));
    this.cursorLookY = Math.max(-1, Math.min(1, Number(normY) || 0));
  }

  /**
   * Loads an optional .vrma (VRMC_vrm_animation) clip extracted from a GLTF asset.
   * Falls back cleanly if the GLTF does not carry VRMC_vrm_animation tracks.
   */
  applyExternalVrmaGltf(gltf) {
    const ext = gltf?.parser?.json?.extensions?.VRMC_vrm_animation;
    const anim = gltf?.animations?.[0];
    if (!ext || !ext.humanoid || !ext.humanoid.humanBones || !anim) return false;

    const nodeToBone = new Map();
    for (const [boneName, info] of Object.entries(ext.humanoid.humanBones)) {
      if (info && typeof info.node === 'number' && BONE_INDEX[boneName] !== undefined) {
        const gltfNode = gltf.parser?.json?.nodes?.[info.node];
        const nodeName = gltfNode?.name || `node_${info.node}`;
        nodeToBone.set(nodeName, BONE_INDEX[boneName]);
      }
    }
    if (nodeToBone.size === 0) return false;

    const tracks = Array.from({ length: BONE_COUNT }, () => null);
    for (const track of anim.tracks) {
      const dot = track.name.lastIndexOf('.');
      if (dot <= 0) continue;
      const targetName = track.name.slice(0, dot);
      const prop = track.name.slice(dot + 1);
      const bIdx = nodeToBone.get(targetName);
      if (bIdx === undefined || prop !== 'quaternion') continue;
      const times = track.times;
      const values = track.values;
      const kf = new Array(times.length);
      for (let i = 0; i < times.length; i++) {
        kf[i] = {
          t: times[i],
          q: new THREE.Quaternion(values[i * 4], values[i * 4 + 1], values[i * 4 + 2], values[i * 4 + 3]).normalize(),
          curve: CURVE_PARAMS.flow,
        };
      }
      tracks[bIdx] = kf;
    }

    this.externalClip = { durationSec: Math.max(0.1, anim.duration || 1.0), tracks };
    this.externalTime = 0;
    return true;
  }

  /**
   * Advances skeletal pose, expressions, blink, gaze, and SpringBone physics cleanly.
   * Separates true elapsed timeline `dtSec` (unclamped, so 12fps stepped & slow frames keep exact 1.0x speed)
   * from SpringBone physics substepping (`<= 1/60s` per substep for numerical stability).
   */
  update(dtSec, perfSample, liveState = null, options = null) {
    const clipDt = Math.max(0, Number.isFinite(Number(dtSec)) ? Number(dtSec) : 0);
    const physicsDt = (options && Number.isFinite(Number(options.physicsDtSec)))
      ? Math.max(0, Number(options.physicsDtSec))
      : clipDt;
    this.lipSyncTime += clipDt;

    // 1. Choose active clip and exact sample time
    let clipId = this.baseClipId;
    let clip = this.clips.get(this.baseClipId) || this.clips.get('idle_breath');
    let sampleTime = this.baseTime;
    let stiffness = this.poseStiffness;

    const resolvedPerf = resolvePerformanceClipSample(perfSample, this.clips);
    if (resolvedPerf) {
      clipId = resolvedPerf.clipId;
      clip = resolvedPerf.clip;
      sampleTime = resolvedPerf.sampleTime;
      stiffness = resolvedPerf.stiffness;
    } else if (this.actionClipId && this.clips.has(this.actionClipId)) {
      clipId = this.actionClipId;
      clip = this.clips.get(this.actionClipId);
      this.actionTime += clipDt;
      if (this.actionTime >= clip.durationSec) {
        this.actionClipId = null;
        this.actionTime = 0;
        clipId = this.baseClipId;
        clip = this.clips.get(this.baseClipId) || this.clips.get('idle_breath');
        sampleTime = this.baseTime;
        stiffness = 12.0;
      } else {
        sampleTime = this.actionTime;
        stiffness = clip.combat ? 28.0 : 16.0;
      }
    } else {
      this.baseTime = (this.baseTime + clipDt) % Math.max(0.01, clip.durationSec);
      sampleTime = this.baseTime;
      stiffness = 11.0;
    }

    this.lastClipId = clipId;
    this.lastSampleTimeSec = sampleTime;

    // 2. Sample all 54 humanoid bone quaternions + hips offset + face keys
    for (let i = 0; i < BONE_COUNT; i++) {
      sampleTrackQuat(clip.tracks[i], sampleTime, this.targetQuats[i]);
    }
    sampleHipsPos(clip.hipsPos, sampleTime, this.targetHips);
    sampleFace(clip.faceKeys, sampleTime, this.sampleFaceOut);

    // Optional external .vrma override
    if (this.externalClip && !(perfSample && perfSample.active)) {
      this.externalTime = (this.externalTime + clipDt) % this.externalClip.durationSec;
      for (let i = 0; i < BONE_COUNT; i++) {
        const extTrack = this.externalClip.tracks[i];
        if (extTrack && extTrack.length > 0) {
          sampleTrackQuat(extTrack, this.externalTime, this.targetQuats[i]);
        }
      }
    }

    // 3. Smooth cursor LookAt IK on neck & head (exact exponential decay invariant under step size)
    const lookBlend = clipDt > 0 ? (1 - Math.exp(-clipDt * 8.0)) : 0;
    const inCombat = Boolean(perfSample && perfSample.active) || clip.combat;
    const wantLookX = inCombat ? 0 : this.cursorLookX * 0.42;
    const wantLookY = inCombat ? 0 : this.cursorLookY * 0.28;
    this.smoothLookX += (wantLookX - this.smoothLookX) * lookBlend;
    this.smoothLookY += (wantLookY - this.smoothLookY) * lookBlend;

    if (Math.abs(this.smoothLookX) > 0.002 || Math.abs(this.smoothLookY) > 0.002) {
      _tmpEuler.set(-this.smoothLookY * 0.24, this.smoothLookX * 0.26, 0, 'YXZ');
      _tmpQuatB.setFromEuler(_tmpEuler);
      this.targetQuats[BONE_INDEX.neck].multiply(_tmpQuatB).normalize();

      _tmpEuler.set(-this.smoothLookY * 0.38, this.smoothLookX * 0.42, -this.smoothLookX * 0.08, 'YXZ');
      _tmpQuatB.setFromEuler(_tmpEuler);
      this.targetQuats[BONE_INDEX.head].multiply(_tmpQuatB).normalize();
    }

    // 4. Critically-damped SLERP inertialization into current pose
    const alpha = !this.hasInitializedPose ? 1.0 : (clipDt > 0 ? (1 - Math.exp(-clipDt * stiffness)) : 0);
    this.hasInitializedPose = true;
    for (let i = 0; i < BONE_COUNT; i++) {
      if (alpha >= 0.999) {
        this.curQuats[i].copy(this.targetQuats[i]);
      } else if (alpha > 0) {
        this.curQuats[i].slerp(this.targetQuats[i], alpha);
      }
    }
    if (alpha >= 0.999) {
      this.curHips.copy(this.targetHips);
    } else if (alpha > 0) {
      this.curHips.lerp(this.targetHips, alpha);
    }

    // 5. Apply to VRM normalized rig with exact VRM 0.x / 1.0 conjugation
    if (!this.vrm) {
      this.lastPhysicsSubsteps = 0;
      return this.sampleFaceOut;
    }

    const vrm0 = this.isVrm0;
    for (let i = 0; i < BONE_COUNT; i++) {
      const node = this.boneNodes[i];
      if (!node) continue;
      const q = this.curQuats[i];
      if (vrm0) {
        // Exact conjugation by R_y(pi): (-qx, +qy, -qz, +qw)
        node.quaternion.set(-q.x, q.y, -q.z, q.w);
      } else {
        node.quaternion.copy(q);
      }
    }

    const hipsNode = this.boneNodes[BONE_INDEX.hips];
    if (hipsNode) {
      const hoverY = (liveState && Number(liveState.hoverBounce)) || 0;
      const px = vrm0 ? -this.curHips.x : this.curHips.x;
      const pz = vrm0 ? -this.curHips.z : this.curHips.z;
      hipsNode.position.set(
        this.hipsRestPos.x + px,
        this.hipsRestPos.y + this.curHips.y + hoverY,
        this.hipsRestPos.z + pz
      );
    }

    // 6. Drive VRM expressions (organic blink + authored face + emotion override + live lip-sync)
    this._updateExpressions(clipDt, perfSample, liveState);

    // 7. Substep VRM humanoid -> raw bones + SpringBone physics safely (<= 16.67ms per substep)
    let remainingPhys = Math.min(physicsDt, MAX_TOTAL_PHYSICS_DT_SEC);
    let substeps = 0;
    if (remainingPhys <= 1e-6) {
      this.vrm.update(0);
      substeps = 1;
    } else {
      while (remainingPhys > 1e-6 && substeps < 20) {
        const sub = Math.min(remainingPhys, MAX_PHYSICS_SUBSTEP_SEC);
        this.vrm.update(sub);
        remainingPhys -= sub;
        substeps += 1;
      }
    }
    this.lastPhysicsSubsteps = substeps;

    // Ensure world matrices of all raw bones (rightHand, upperChest, etc.) are fresh for post-skeleton attachments.
    if (this.vrm.scene && typeof this.vrm.scene.updateMatrixWorld === 'function') {
      this.vrm.scene.updateMatrixWorld(true);
    }
    return this.sampleFaceOut;
  }

  _updateExpressions(dt, perfSample, liveState) {
    const mgr = this.vrm?.expressionManager;
    if (!mgr) return;

    // Organic blink state machine
    let autoBlink = 0;
    if (this.blinkPhase >= 0) {
      this.blinkPhase += dt;
      const dur = 0.16;
      if (this.blinkPhase >= dur) {
        this.blinkPhase = -1;
        this.blinkTimer = 2.6 + ((Math.sin(this.lipSyncTime * 19.3) * 0.5 + 0.5) * 2.8);
      } else {
        autoBlink = Math.sin((this.blinkPhase / dur) * Math.PI);
      }
    } else {
      this.blinkTimer -= dt;
      if (this.blinkTimer <= 0) {
        this.blinkPhase = 0;
      }
    }

    // Emotion override decay
    if (this.emotionHoldSec > 0) {
      this.emotionHoldSec = Math.max(0, this.emotionHoldSec - dt);
      this.emotionWeight += (1 - this.emotionWeight) * (1 - Math.exp(-dt * 10));
    } else {
      this.emotionWeight += (0 - this.emotionWeight) * (1 - Math.exp(-dt * 5));
    }

    // Real-time lip-sync smoothing
    if (this.lipSyncDecayTimer > 0) {
      this.lipSyncDecayTimer = Math.max(0, this.lipSyncDecayTimer - dt);
    } else {
      this.lipSyncTarget = 0;
    }
    const pulseMouth = (liveState && Number(liveState.energyPulse) > 0.05) ? Number(liveState.energyPulse) * 0.65 : 0;
    const wantLip = Math.max(this.lipSyncTarget, pulseMouth);
    this.lipSyncValue += (wantLip - this.lipSyncValue) * (1 - Math.exp(-dt * 24));

    const f = this.sampleFaceOut;
    const liveBlink = (liveState && Number(liveState.blinkT)) || 0;
    const liveSmile = (liveState && Number(liveState.smileDelta)) || 0;

    const blinkVal = Math.max(0, Math.min(1, Math.max(f.blink, autoBlink, liveBlink)));
    const smileRaw = Math.max(-1, Math.min(1, f.smile / 60 + liveSmile));
    let happy = Math.max(0, smileRaw);
    let angry = Math.max(0, -smileRaw * 0.8 + (f.brow > 10 ? (f.brow - 10) / 30 : 0));
    let relaxed = f.smile > 5 && f.smile < 25 ? 0.25 : 0;
    let surprised = 0;
    let sad = 0;

    if (this.emotionWeight > 0.01) {
      const ew = this.emotionWeight;
      if (this.emotionOverride === 'happy' || this.emotionOverride === 'excited' || this.emotionOverride === 'celebrate') {
        happy = Math.max(happy, 0.85 * ew);
      } else if (this.emotionOverride === 'angry' || this.emotionOverride === 'focused' || this.emotionOverride === 'fierce') {
        angry = Math.max(angry, 0.72 * ew);
      } else if (this.emotionOverride === 'relaxed' || this.emotionOverride === 'calm' || this.emotionOverride === 'gentle') {
        relaxed = Math.max(relaxed, 0.75 * ew);
      } else if (this.emotionOverride === 'surprised' || this.emotionOverride === 'alert') {
        surprised = Math.max(surprised, 0.80 * ew);
      } else if (this.emotionOverride === 'sad' || this.emotionOverride === 'worried') {
        sad = Math.max(sad, 0.65 * ew);
      }
    }

    const mouthTotal = Math.max(0, Math.min(1, Math.max(f.mouth, this.lipSyncValue)));
    const aa = mouthTotal * (0.65 + 0.35 * Math.sin(this.lipSyncTime * 17.0));
    const oh = mouthTotal * Math.max(0, Math.cos(this.lipSyncTime * 11.3)) * 0.45;
    const ih = mouthTotal * Math.max(0, Math.sin(this.lipSyncTime * 13.7 + 1.2)) * 0.35;

    const safeSet = (name, val) => {
      try {
        mgr.setValue(name, Math.max(0, Math.min(1, val)));
      } catch {
        // Preset not defined on this VRM model
      }
    };

    safeSet('blink', blinkVal);
    safeSet('happy', happy);
    safeSet('angry', angry);
    safeSet('relaxed', relaxed);
    safeSet('surprised', surprised);
    safeSet('sad', sad);
    safeSet('aa', aa);
    safeSet('oh', oh);
    safeSet('ih', ih);
  }
}
