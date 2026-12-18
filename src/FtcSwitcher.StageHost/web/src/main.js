import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { VRMLoaderPlugin } from '@pixiv/three-vrm';
import { createFxaaPassMaterial, createAdditiveParticleMaterials, createDawnSlashArcMaterial } from './shaders.js';
import { AsyncHitMaskReader } from './hitMask.js';
import { NprController } from './npr.js';
import { SmearFrameController, createSmearBladeMaterial } from './smearShader.js';
import { HrtfSpatialAudioSynth } from './hrtfAudio.js';
import { DawnPerformanceDirector, parseControlCommand } from './dawnPerformance.js';
import { createBaselineCapabilities, detectRendererCapabilities, createTelemetrySummary } from './rendererCaps.js';
import { Relit25DPortraitController, parseRelit25DControlCommand } from './relit25d.js';

const canvas = document.getElementById('stage');

// P-08 #3: Single-sample Z-Buffer (antialias: false) + premultipliedAlpha: true (no MSAA).
const renderer = new THREE.WebGLRenderer({
  canvas,
  alpha: true,
  antialias: false,
  premultipliedAlpha: true,
  powerPreference: 'high-performance',
  preserveDrawingBuffer: false,
});
const pixelRatio = Math.min(window.devicePixelRatio || 1, 2);
renderer.setPixelRatio(pixelRatio);
renderer.setSize(Math.max(1, window.innerWidth), Math.max(1, window.innerHeight), false);
renderer.setClearColor(0x000000, 0);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.autoClear = false;

const gl = renderer.getContext();
const debugInfo = gl.getExtension('WEBGL_debug_renderer_info');
const unmaskedRenderer = debugInfo
  ? String(gl.getParameter(debugInfo.UNMASKED_RENDERER_WEBGL))
  : String(gl.getParameter(gl.RENDERER));
const unmaskedVendor = debugInfo
  ? String(gl.getParameter(debugInfo.UNMASKED_VENDOR_WEBGL))
  : String(gl.getParameter(gl.VENDOR));
const isSwiftShader = /swiftshader|llvmpipe|microsoft basic render|software/i.test(unmaskedRenderer);

const supportsHalfFloatRt = Boolean(
  renderer.capabilities.isWebGL2 &&
  (gl.getExtension('EXT_color_buffer_half_float') || gl.getExtension('EXT_color_buffer_float'))
);

// T-21: Record WebGPU/WebGL2 capability tier while keeping the single-sample WebGL2 path intact.
let rendererCaps = createBaselineCapabilities({ gl, renderer, options: { activeRenderer: 'WebGLRenderer' } });
let rendererCapsSummary = createTelemetrySummary(rendererCaps);
void detectRendererCapabilities({
  navigator: window.navigator,
  gl,
  renderer,
  options: { activeRenderer: 'WebGLRenderer' },
}).then((caps) => {
  rendererCaps = caps;
  rendererCapsSummary = createTelemetrySummary(caps);
}).catch(() => {});

function createSceneTarget(w, h) {
  return new THREE.WebGLRenderTarget(Math.max(1, w), Math.max(1, h), {
    samples: 0, // Strictly single-sample Z-Buffer (P-08 #3)
    format: THREE.RGBAFormat,
    type: supportsHalfFloatRt ? THREE.HalfFloatType : THREE.UnsignedByteType,
    minFilter: THREE.LinearFilter,
    magFilter: THREE.LinearFilter,
    depthBuffer: true,
    stencilBuffer: false,
  });
}

let sceneTarget = createSceneTarget(
  Math.round(Math.max(1, window.innerWidth) * pixelRatio),
  Math.round(Math.max(1, window.innerHeight) * pixelRatio)
);

const fxaaScene = new THREE.Scene();
const fxaaCamera = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
const fxaaMaterial = createFxaaPassMaterial();
fxaaMaterial.uniforms.uResolution.value.set(1 / sceneTarget.width, 1 / sceneTarget.height);
const fxaaQuad = new THREE.Mesh(new THREE.PlaneGeometry(2, 2), fxaaMaterial);
fxaaQuad.frustumCulled = false;
fxaaScene.add(fxaaQuad);

const hitMaskReader = new AsyncHitMaskReader(renderer, 16, 500);
const nprController = new NprController();
const smearController = new SmearFrameController({ enabled: true, strength: 0.85 });
const hrtfAudio = new HrtfSpatialAudioSynth({ muted: false });
const dawnDirector = new DawnPerformanceDirector({
  tier: 2,
  onCancel: () => {
    hrtfAudio.cancel();
    smearController.reset();
  },
});

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(
  28,
  Math.max(1, window.innerWidth) / Math.max(1, window.innerHeight),
  0.1,
  50.0
);
camera.position.set(0, 0.96, 3.65);
camera.lookAt(0, 0.86, 0);

const hemiLight = new THREE.HemisphereLight(0xf4f8ff, 0x3b4860, 1.15);
scene.add(hemiLight);

const keyLight = new THREE.DirectionalLight(0xfff8ee, 1.9);
keyLight.position.set(1.6, 2.5, 2.2);
scene.add(keyLight);

const rimLight = new THREE.DirectionalLight(0x74d8ff, 0.95);
rimLight.position.set(-1.8, 1.7, -1.6);
scene.add(rimLight);

// Stylized fallback silhouette rendered until a VRM model is requested & loaded.
function buildFallbackAvatar() {
  const group = new THREE.Group();
  group.name = 'stage_fallback_avatar';

  const bodyMat = new THREE.MeshStandardMaterial({ color: 0x2a354d, roughness: 0.48, metalness: 0.12 });
  const body = new THREE.Mesh(new THREE.CapsuleGeometry(0.24, 0.56, 12, 24), bodyMat);
  body.name = 'stage_fallback_torso';
  body.position.set(0, 0.68, 0);
  group.add(body);

  const headMat = new THREE.MeshStandardMaterial({ name: 'stage_fallback_face_mat', color: 0xffe3d4, roughness: 0.55 });
  const head = new THREE.Mesh(new THREE.SphereGeometry(0.21, 24, 24), headMat);
  head.name = 'stage_fallback_head';
  head.position.set(0, 1.28, 0);
  group.add(head);

  const ribbonMat = new THREE.MeshStandardMaterial({ color: 0x33d6ff, emissive: 0x0a5a75, roughness: 0.3 });
  const ribbon = new THREE.Mesh(new THREE.OctahedronGeometry(0.08, 0), ribbonMat);
  ribbon.name = 'stage_fallback_ribbon';
  ribbon.position.set(0, 1.0, 0.23);
  ribbon.scale.set(1.4, 0.7, 0.4);
  group.add(ribbon);

  return { group, head };
}

const fallback = buildFallbackAvatar();
scene.add(fallback.group);
nprController.attach(fallback.group);
smearController.attach(fallback.group);

// T-16: Optional 2.5D normal/depth relit portrait layer (disabled by default; cleanly disposed on S3).
const relit25dController = new Relit25DPortraitController({ enabled: false });
relit25dController.attach(scene);

function syncRelit25DVisibility() {
  const use25d = relit25dController.enabled;
  if (currentVrm) {
    currentVrm.scene.visible = !use25d;
    fallback.group.visible = false;
  } else {
    fallback.group.visible = !use25d;
  }
}

window.addEventListener('pointermove', (ev) => {
  if (!relit25dController.enabled || disposed) return;
  const w = Math.max(1, window.innerWidth);
  const h = Math.max(1, window.innerHeight);
  relit25dController.setMouseNormalized((ev.clientX / w) * 2 - 1, 1 - (ev.clientY / h) * 2);
});

// 《一羽破晓》 & Q combo 3D stage props (hidden while idle; share single-sample Z-Buffer).
const dawnStageGroup = new THREE.Group();
dawnStageGroup.name = 'dawn_performance_props';
dawnStageGroup.visible = false;
scene.add(dawnStageGroup);

const featherGeo = new THREE.PlaneGeometry(0.11, 0.34, 2, 6);
const featherMat = new THREE.MeshStandardMaterial({
  color: 0xf5f4ef,
  emissive: 0x3b2c14,
  roughness: 0.35,
  side: THREE.DoubleSide,
});
const featherMesh = new THREE.Mesh(featherGeo, featherMat);
featherMesh.name = 'dawn_feather_prop';
featherMesh.visible = false;
dawnStageGroup.add(featherMesh);

const bladeGeo = new THREE.BoxGeometry(0.036, 0.96, 0.012, 2, 16, 1);
bladeGeo.translate(0, 0.48, 0);
const bladeMat = createSmearBladeMaterial(smearController.uniforms);
const bladeMesh = new THREE.Mesh(bladeGeo, bladeMat);
bladeMesh.name = 'dawn_smear_blade';
bladeMesh.renderOrder = 3;
bladeMesh.visible = false;
dawnStageGroup.add(bladeMesh);

const windArcGeo = new THREE.CylinderGeometry(0.78, 0.78, 0.22, 36, 1, true, -Math.PI * 0.45, Math.PI * 0.9);
const windArcBackMat = createDawnSlashArcMaterial();
const windArcFrontMat = createDawnSlashArcMaterial();
const windArcBackMesh = new THREE.Mesh(windArcGeo, windArcBackMat);
windArcBackMesh.position.set(0, 0.94, -0.06);
windArcBackMesh.renderOrder = -1;
windArcBackMesh.visible = false;
const windArcFrontMesh = new THREE.Mesh(windArcGeo, windArcFrontMat);
windArcFrontMesh.position.set(0, 0.94, 0.06);
windArcFrontMesh.rotation.y = Math.PI;
windArcFrontMesh.renderOrder = 4;
windArcFrontMesh.visible = false;
dawnStageGroup.add(windArcBackMesh);
dawnStageGroup.add(windArcFrontMesh);

// Additive VFX particle ring sharing single-sample Z-Buffer with Luminance-to-Alpha + white-backdrop dark underlay (P-08 #3).
const vfxGroup = new THREE.Group();
vfxGroup.position.set(0, 1.02, 0);
scene.add(vfxGroup);

const PARTICLE_COUNT = 72;
const pPositions = new Float32Array(PARTICLE_COUNT * 3);
const pSizes = new Float32Array(PARTICLE_COUNT);
const pPhases = new Float32Array(PARTICLE_COUNT);
const pColors = new Float32Array(PARTICLE_COUNT * 3);
const palette = [new THREE.Color(0x55eeff), new THREE.Color(0xffd26a), new THREE.Color(0xffffff)];
for (let i = 0; i < PARTICLE_COUNT; i++) {
  const a = (i / PARTICLE_COUNT) * Math.PI * 2;
  const r = 0.52 + (i % 5) * 0.03;
  pPositions[i * 3] = Math.cos(a) * r;
  pPositions[i * 3 + 1] = Math.sin(a * 3.0) * 0.18;
  pPositions[i * 3 + 2] = Math.sin(a) * r;
  pSizes[i] = 0.14 + (i % 4) * 0.06;
  pPhases[i] = i * 0.73;
  const c = palette[i % palette.length];
  pColors[i * 3] = c.r;
  pColors[i * 3 + 1] = c.g;
  pColors[i * 3 + 2] = c.b;
}
const particleGeo = new THREE.BufferGeometry();
particleGeo.setAttribute('position', new THREE.BufferAttribute(pPositions, 3));
particleGeo.setAttribute('aSize', new THREE.BufferAttribute(pSizes, 1));
particleGeo.setAttribute('aPhase', new THREE.BufferAttribute(pPhases, 1));
particleGeo.setAttribute('aColor', new THREE.BufferAttribute(pColors, 3));

const { darkUnderlayMaterial, lumaParticleMaterial } = createAdditiveParticleMaterials();
darkUnderlayMaterial.uniforms.uPixelRatio.value = pixelRatio;
lumaParticleMaterial.uniforms.uPixelRatio.value = pixelRatio;

const underlayPoints = new THREE.Points(particleGeo, darkUnderlayMaterial);
underlayPoints.renderOrder = 1;
const lumaPoints = new THREE.Points(particleGeo, lumaParticleMaterial);
lumaPoints.renderOrder = 2;
vfxGroup.add(underlayPoints);
vfxGroup.add(lumaPoints);

// Mutable stage state & options
const renderOpts = {
  nprEnabled: false,
  outlineEnabled: true,
  outlineWidth: 0.0028,
  outlineColorHex: '#24192b',
  sdfFaceShadowEnabled: true,
  sdfSoftness: 0.06,
  sdfShadowTintHex: '#d8b4c8',
  sdfFaceMapRelativePath: null,
  steppedAnimationEnabled: false,
  steppedAnimationFps: 12,
  fxaaEnabled: true,
  lumaToAlphaEnabled: true,
  darkUnderlayEnabled: true,
  darkUnderlayStrength: 0.55,
  modelRelativePath: null,
  transparentBackdrop: true,
  backdropHex: '#000000',
};

const liveState = {
  yawDeg: 0,
  pitchDeg: 0,
  zoom: 1,
  targetY: 0.86,
  swayX: 0,
  swayZ: 0,
  hoverBounce: 0,
  energyPulse: 0,
  blinkT: 0,
  smileDelta: 0,
};

let currentVrm = null;
let vrmLoaded = false;
let vrmError = null;
let loadedModelKey = null;
let loadingModelKey = null;
let loadGeneration = 0;
let runState = 0; // 0=S0Active, 1=S1Idle, 2=S2Frozen, 3=S3Hibernated
let rafId = 0;
let readyPosted = false;
let renderFrameCount = 0;
let boneStepCount = 0;
let boneAccumulator = 0;
let skeletonTime = 0;
let totalElapsed = 0;
let lastFrameMs = performance.now();
let lastRenderMs = 0;
let lastMaskMs = 0;
let lastStatsMs = 0;
const cpuSamples = [];
let disposed = false;

function postHost(payload) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(payload);
  }
}

function resizeTargets(cssWidth, cssHeight) {
  const w = Math.max(1, cssWidth);
  const h = Math.max(1, cssHeight);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  renderer.setSize(w, h, false);

  const rtW = Math.max(1, Math.round(w * pixelRatio));
  const rtH = Math.max(1, Math.round(h * pixelRatio));
  if (sceneTarget.width !== rtW || sceneTarget.height !== rtH) {
    sceneTarget.dispose();
    sceneTarget = createSceneTarget(rtW, rtH);
    fxaaMaterial.uniforms.uResolution.value.set(1 / rtW, 1 / rtH);
  }
}

window.addEventListener('resize', () => {
  resizeTargets(window.innerWidth, window.innerHeight);
});

async function loadVrmFromSafeRelativePath(relPath) {
  if (!relPath || typeof relPath !== 'string') return;
  const trimmed = relPath.trim();
  if (!trimmed || trimmed.includes('..') || trimmed.includes(':')) return;
  if (trimmed === loadedModelKey || trimmed === loadingModelKey) return;

  const gen = ++loadGeneration;
  loadingModelKey = trimmed;
  const clean = trimmed.replace(/^\/+/, '');
  const url = clean.startsWith('creator/')
    ? `https://stage.local/${clean}`
    : `https://stage.local/models/${clean}`;

  const loader = new GLTFLoader();
  loader.register((parser) => new VRMLoaderPlugin(parser));
  try {
    const gltf = await loader.loadAsync(url);
    if (gen !== loadGeneration || disposed) {
      if (loadingModelKey === trimmed) loadingModelKey = null;
      return;
    }
    const vrm = gltf.userData.vrm;
    if (!vrm) {
      loadingModelKey = null;
      vrmError = 'gltf.userData.vrm was null';
      return;
    }

    if (currentVrm) {
      nprController.detach();
      scene.remove(currentVrm.scene);
    }
    fallback.group.visible = false;
    vrm.scene.rotation.y = Math.PI;
    vrm.scene.userData.isVrm = true;
    const lArm = vrm.humanoid?.getNormalizedBoneNode('leftUpperArm');
    const rArm = vrm.humanoid?.getNormalizedBoneNode('rightUpperArm');
    if (lArm) lArm.rotation.z = 1.15;
    if (rArm) rArm.rotation.z = -1.15;

    currentVrm = vrm;
    loadedModelKey = trimmed;
    loadingModelKey = null;
    vrmLoaded = true;
    vrmError = null;
    scene.add(vrm.scene);
    nprController.attach(vrm.scene);
    nprController.applyOptions(renderOpts);
    smearController.attach(vrm.scene);
    syncRelit25DVisibility();
  } catch (err) {
    if (loadingModelKey === trimmed) loadingModelKey = null;
    if (gen !== loadGeneration) return;
    vrmLoaded = false;
    vrmError = String(err && err.message ? err.message : err);
  }
}

function applyRenderOptions(opts) {
  if (!opts) return;
  Object.assign(renderOpts, opts);
  renderOpts.steppedAnimationFps = Math.max(6, Math.min(30, Number(renderOpts.steppedAnimationFps) || 12));
  fxaaMaterial.uniforms.uFxaaEnabled.value = renderOpts.fxaaEnabled ? 1.0 : 0.0;
  lumaParticleMaterial.uniforms.uLumaToAlpha.value = renderOpts.lumaToAlphaEnabled ? 1.0 : 0.0;
  darkUnderlayMaterial.uniforms.uDarkUnderlayEnabled.value = renderOpts.darkUnderlayEnabled ? 1.0 : 0.0;
  darkUnderlayMaterial.uniforms.uDarkUnderlayStrength.value = Math.max(0, Math.min(1, Number(renderOpts.darkUnderlayStrength) || 0.55));
  bladeMat.uniforms.uLumaToAlpha.value = renderOpts.lumaToAlphaEnabled ? 1.0 : 0.0;
  windArcBackMat.uniforms.uLumaToAlpha.value = renderOpts.lumaToAlphaEnabled ? 1.0 : 0.0;
  windArcFrontMat.uniforms.uLumaToAlpha.value = renderOpts.lumaToAlphaEnabled ? 1.0 : 0.0;
  smearController.setSteppedAnimation(renderOpts.steppedAnimationEnabled, renderOpts.steppedAnimationFps);
  if (opts.tier !== undefined) dawnDirector.setTier(opts.tier);
  if (opts.reducedFlash !== undefined) dawnDirector.setReducedFlash(opts.reducedFlash);
  if (opts.smearEnabled !== undefined) {
    dawnDirector.setSmearOptions({ enabled: opts.smearEnabled });
    smearController.setEnabled(opts.smearEnabled);
  }
  if (opts.audioMuted !== undefined) {
    dawnDirector.setAudioMuted(opts.audioMuted);
    hrtfAudio.setMuted(opts.audioMuted);
  }
  if (renderOpts.transparentBackdrop) {
    renderer.setClearColor(0x000000, 0);
  } else {
    renderer.setClearColor(new THREE.Color(renderOpts.backdropHex || '#000000'), 1);
  }
  nprController.applyOptions(renderOpts);

  if (renderOpts.modelRelativePath) {
    loadVrmFromSafeRelativePath(renderOpts.modelRelativePath);
  }
}

function stepSkeleton(stepDt) {
  skeletonTime += stepDt;
  boneStepCount += 1;
  const yawRad = THREE.MathUtils.degToRad(liveState.yawDeg);
  const breathe = Math.sin(skeletonTime * 1.4) * 0.018;

  if (currentVrm) {
    currentVrm.scene.rotation.y = Math.PI + yawRad + Math.sin(skeletonTime * 0.9) * 0.16;
    currentVrm.scene.position.y = liveState.hoverBounce + breathe;
    const head = currentVrm.humanoid?.getNormalizedBoneNode('head');
    if (head) head.rotation.y = Math.sin(skeletonTime * 0.7) * 0.08;
    currentVrm.update(stepDt);
  } else {
    fallback.group.rotation.y = yawRad + Math.sin(skeletonTime * 0.9) * 0.25;
    fallback.group.position.y = liveState.hoverBounce + breathe;
    fallback.head.rotation.y = Math.sin(skeletonTime * 0.7) * 0.12;
  }
}

function computeP95(samples) {
  if (samples.length === 0) return 0;
  const sorted = samples.slice().sort((a, b) => a - b);
  const idx = Math.min(sorted.length - 1, Math.floor(sorted.length * 0.95));
  return sorted[idx];
}

const defaultKeyColor = new THREE.Color(0xfff8ee);
const defaultRimColor = new THREE.Color(0x74d8ff);

function updateDawnPerformance(dtSec) {
  const tierPolicy = dawnDirector.tierPolicy;
  const active = dawnDirector.active && !dawnDirector.cancelled && tierPolicy.realtimePerformanceEnabled;
  if (!active) {
    dawnStageGroup.visible = false;
    featherMesh.visible = false;
    bladeMesh.visible = false;
    windArcBackMesh.visible = false;
    windArcFrontMesh.visible = false;
    fxaaMaterial.uniforms.uFlashOverlay.value = 0.0;
    fxaaMaterial.uniforms.uSilhouetteContrast.value = 0.0;
    keyLight.color.copy(defaultKeyColor);
    keyLight.intensity = 1.9;
    rimLight.color.copy(defaultRimColor);
    rimLight.intensity = 0.95;
    vfxGroup.visible = tierPolicy.maxParticles > 0;
    particleGeo.setDrawRange(0, Math.min(PARTICLE_COUNT, tierPolicy.maxParticles));
    smearController.setVelocity(0, 0, 0, null, 0);
    return null;
  }

  vfxGroup.visible = tierPolicy.maxParticles > 0;

  const firedEvents = dawnDirector.advanceUs(Math.round(dtSec * 1_000_000));
  const sample = dawnDirector.sample();

  hrtfAudio.setNormalizedScreenPosition(sample.audio.panNormX, sample.audio.panNormY);
  if (!sample.audio.muted) {
    for (const ev of firedEvents) {
      if (ev.isAudio && ev.targetRef) {
        hrtfAudio.playCue(ev.targetRef, {
          normX: ev.normX ?? sample.audio.panNormX,
          normY: ev.normY ?? sample.audio.panNormY,
        });
      }
    }
  }

  dawnStageGroup.visible = true;
  featherMesh.visible = sample.vfx.featherVisible;
  if (sample.vfx.featherVisible) {
    featherMesh.position.set(sample.vfx.featherPos[0], sample.vfx.featherPos[1], sample.vfx.featherPos[2]);
    featherMesh.rotation.set(0.2, totalElapsed * 1.6, -0.55 + Math.sin(totalElapsed * 5.0) * 0.25);
  }

  bladeMesh.visible = sample.weapon.visible;
  if (sample.weapon.visible) {
    const p = sample.weapon.pivotWorld;
    const tip = sample.weapon.tipWorld;
    bladeMesh.position.set(p[0], p[1], p[2]);
    bladeMesh.rotation.set(0.18, 0.22, Math.atan2(tip[1] - p[1], tip[0] - p[0]) - Math.PI * 0.5);
    bladeMat.uniforms.uTrailMix.value = sample.weapon.bladeTrail;
  }

  const arcIntensity = Math.max(sample.vfx.windArcIntensity, sample.vfx.slashIntensity);
  windArcBackMesh.visible = sample.vfx.splitFrontBackArc && arcIntensity > 0.01;
  windArcFrontMesh.visible = (sample.vfx.splitFrontBackArc || sample.vfx.depthVfxEnabled) && arcIntensity > 0.01;
  windArcBackMesh.rotation.y = totalElapsed * 2.4;
  windArcFrontMesh.rotation.y = Math.PI + totalElapsed * 2.8;
  windArcBackMat.uniforms.uTime.value = totalElapsed;
  windArcFrontMat.uniforms.uTime.value = totalElapsed;
  windArcBackMat.uniforms.uIntensity.value = arcIntensity * 0.72;
  windArcFrontMat.uniforms.uIntensity.value = arcIntensity;

  const drawCount = Math.max(0, Math.min(PARTICLE_COUNT, sample.vfx.maxParticles));
  particleGeo.setDrawRange(0, drawCount);
  lumaParticleMaterial.uniforms.uScale.value = Math.max(0.1, sample.vfx.particleScale);
  darkUnderlayMaterial.uniforms.uScale.value = 1.48 * Math.max(0.1, sample.vfx.particleScale);

  keyLight.color.set(sample.lighting.keyLightHex);
  keyLight.intensity = 1.9 * sample.lighting.exposure;
  rimLight.color.set(sample.lighting.rimLightHex);
  rimLight.intensity = 0.95 * (0.85 + 0.45 * sample.vfx.wingSpread);

  fxaaMaterial.uniforms.uFlashOverlay.value = sample.lighting.flashIntensity;
  fxaaMaterial.uniforms.uSilhouetteContrast.value = sample.isHitStop ? (sample.reducedFlash ? 0.35 : 0.65) : 0.0;

  smearController.setEnabled(sample.smear.enabled);
  smearController.setStrength(sample.smear.strength);
  smearController.setVelocity(
    sample.smear.velocity[0],
    sample.smear.velocity[1],
    sample.smear.velocity[2],
    sample.smear.pivot,
    boneAccumulator
  );

  return sample;
}

function renderFrame(nowMs) {
  if (disposed || runState >= 2) {
    rafId = 0;
    return;
  }
  rafId = requestAnimationFrame(renderFrame);

  // S1Idle throttles rendering to ~30 Hz while keeping responsive wakeup.
  if (runState === 1 && nowMs - lastRenderMs < 32) {
    return;
  }
  lastRenderMs = nowMs;

  const cpuStart = performance.now();
  const dt = Math.min(0.05, Math.max(0.001, (nowMs - lastFrameMs) / 1000));
  lastFrameMs = nowMs;
  totalElapsed += dt;

  // T-02: Optional 12fps stepped skeletal animation (camera, VFX, and FXAA remain full refresh rate).
  if (renderOpts.steppedAnimationEnabled) {
    const stepInterval = 1.0 / renderOpts.steppedAnimationFps;
    boneAccumulator += dt;
    if (boneAccumulator >= stepInterval) {
      const steps = Math.floor(boneAccumulator / stepInterval);
      const stepDt = steps * stepInterval;
      boneAccumulator -= stepDt;
      stepSkeleton(stepDt);
    } else if (boneStepCount === 0) {
      stepSkeleton(0);
    }
  } else {
    boneAccumulator = 0;
    stepSkeleton(dt);
  }

  const perfSample = updateDawnPerformance(dt);

  // Camera & VFX stay smooth at full display refresh rate.
  const zoom = Math.max(0.32, Math.min(3.4, perfSample ? perfSample.camera.zoom : (liveState.zoom || 1)));
  const shakeAmt = perfSample ? perfSample.camera.effectiveCameraShake : 0;
  const shakeX = shakeAmt > 0 ? Math.sin(totalElapsed * 79.0) * shakeAmt * 0.08 : 0;
  const shakeY = shakeAmt > 0 ? Math.cos(totalElapsed * 97.0) * shakeAmt * 0.06 : 0;
  const camX = (perfSample ? perfSample.camera.offsetX : liveState.swayX * 0.15) + shakeX;
  const camTargetY = (perfSample ? (0.86 + perfSample.camera.targetY * 0.25) : (liveState.targetY || 0.86)) + shakeY;
  camera.position.set(camX, 0.96 + shakeY, 3.65 / zoom);
  camera.lookAt(0, camTargetY, 0);
  camera.rotation.z = perfSample ? THREE.MathUtils.degToRad(perfSample.camera.rollDeg) : 0;

  vfxGroup.rotation.y = totalElapsed * 1.45;
  darkUnderlayMaterial.uniforms.uTime.value = totalElapsed;
  lumaParticleMaterial.uniforms.uTime.value = totalElapsed;
  const faceBasisNode = currentVrm
    ? (currentVrm.humanoid?.getNormalizedBoneNode('head') || currentVrm.scene)
    : fallback.head;
  nprController.updateBasis(faceBasisNode, keyLight.position, Boolean(currentVrm));

  // Pass 1: Render scene + additive VFX (luma-to-alpha + dark underlay) into single-sample Z-Buffer RT.
  renderer.setRenderTarget(sceneTarget);
  renderer.clear(true, true, false);
  renderer.render(scene, camera);

  // Pass 2: Alpha-preserving FXAA + linear-to-sRGB premultiplied output to screen.
  fxaaMaterial.uniforms.tDiffuse.value = sceneTarget.texture;
  renderer.setRenderTarget(null);
  renderer.clear(true, false, false);
  renderer.render(fxaaScene, fxaaCamera);

  // Pass 3: WebGL2 double-PBO + fenceSync 64x64 async hit-mask readback (throttled ~15Hz in S0, ~5Hz in S1).
  const maskIntervalMs = runState === 1 ? 200 : 66;
  const shouldEnqueueMask = nowMs - lastMaskMs >= maskIntervalMs;
  if (shouldEnqueueMask) lastMaskMs = nowMs;
  const maskPayload = hitMaskReader.step(sceneTarget, shouldEnqueueMask);
  if (maskPayload) {
    postHost(maskPayload);
  }

  renderFrameCount += 1;
  const cpuMs = performance.now() - cpuStart;
  cpuSamples.push(cpuMs);
  if (cpuSamples.length > 60) cpuSamples.shift();

  if (!readyPosted) {
    readyPosted = true;
    postHost({
      type: 'ready',
      renderer: unmaskedRenderer,
      vendor: unmaskedVendor,
      isSwiftShader,
      vrmLoaded,
      vrmError,
      effekseerLoaded: false,
      rendererCaps: rendererCapsSummary,
    });
  }

  if (nowMs - lastStatsMs >= 250) {
    lastStatsMs = nowMs;
    postHost({
      type: 'stats',
      renderFrames: renderFrameCount,
      boneSteps: boneStepCount,
      cpuFrameMsP95: Math.round(computeP95(cpuSamples) * 1000) / 1000,
      gpuFrameMsP95: 0,
      vrmLoaded,
      vrmError,
      rendererCaps: rendererCapsSummary,
      relit25d: relit25dController.getTelemetry(),
      performance: {
        ...dawnDirector.getTelemetry(),
        smear: smearController.getTelemetry(),
        audio: hrtfAudio.getTelemetry(),
      },
    });
  }
}

function ensureLoopRunning() {
  if (!disposed && runState < 2 && rafId === 0) {
    lastFrameMs = performance.now();
    rafId = requestAnimationFrame(renderFrame);
  }
}

function handleHostMessage(msg) {
  if (!msg || typeof msg !== 'object') return;
  switch (msg.type) {
    case 'renderOptions':
      applyRenderOptions(msg.options);
      break;
    case 'runState':
      runState = Math.max(0, Math.min(3, Number(msg.runState) || 0));
      if (runState >= 2) {
        hrtfAudio.cancel();
        if (rafId !== 0) {
          cancelAnimationFrame(rafId);
          rafId = 0;
        }
        if (runState === 3) {
          disposed = true;
          dawnDirector.cancel();
          hrtfAudio.dispose();
          smearController.dispose();
          featherGeo.dispose();
          featherMat.dispose();
          bladeGeo.dispose();
          bladeMat.dispose();
          windArcGeo.dispose();
          windArcBackMat.dispose();
          windArcFrontMat.dispose();
          hitMaskReader.dispose();
          nprController.dispose();
          relit25dController.dispose();
          sceneTarget.dispose();
          fxaaMaterial.dispose();
          fxaaQuad.geometry.dispose();
          renderer.dispose();
        }
      } else {
        ensureLoopRunning();
      }
      break;
    case 'state':
      Object.assign(liveState, msg);
      break;
    case 'bucket':
      if (msg.width > 0 && msg.height > 0) {
        resizeTargets(msg.width, msg.height);
      }
      break;
    case 'hideImmediate':
      // Cancel any in-flight model load & active performance immediately (hide takes precedence).
      loadGeneration += 1;
      loadingModelKey = null;
      dawnDirector.cancel();
      hrtfAudio.cancel();
      smearController.reset();
      break;
    case 'control': {
      const relitCmd = parseRelit25DControlCommand(msg);
      if (relitCmd) {
        relit25dController.applyControlCommand(relitCmd);
        syncRelit25DVisibility();
        break;
      }
      const parsed = parseControlCommand(msg);
      if (parsed) {
        if (parsed.muted !== undefined) hrtfAudio.setMuted(parsed.muted);
        if (parsed.screenX !== undefined || parsed.screenY !== undefined) {
          hrtfAudio.setNormalizedScreenPosition(
            parsed.screenX ?? hrtfAudio.screenPosition.normX,
            parsed.screenY ?? hrtfAudio.screenPosition.normY
          );
        }
        if (parsed.smearEnabled !== undefined) smearController.setEnabled(parsed.smearEnabled);
        if (parsed.smearStrength !== undefined) smearController.setStrength(parsed.smearStrength);
        dawnDirector.applyControlCommand(parsed);
        fxaaMaterial.uniforms.uFxaaEnabled.value =
          (renderOpts.fxaaEnabled && dawnDirector.tierPolicy.fxaaEnabled) ? 1.0 : 0.0;
      }
      if (msg.command && msg.command.cancel && !msg.command.motionId) {
        loadGeneration += 1;
        loadingModelKey = null;
      }
      break;
    }
  }
}

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener('message', (event) => {
    handleHostMessage(event.data);
  });
}

postHost({ type: 'boot' });
ensureLoopRunning();
