import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { VRMLoaderPlugin, VRMUtils } from '@pixiv/three-vrm';
import {
  createFxaaPassMaterial,
  createBloomBrightPassMaterial,
  createBloomBlurMaterial,
  createAdditiveParticleMaterials,
  createDawnSlashArcMaterial,
} from './shaders.js';
import { AsyncHitMaskReader } from './hitMask.js';
import { NprController } from './npr.js';
import { SmearFrameController } from './smearShader.js';
import { HrtfSpatialAudioSynth } from './hrtfAudio.js';
import { DawnPerformanceDirector, parseControlCommand } from './dawnPerformance.js';
import { createBaselineCapabilities, detectRendererCapabilities, createTelemetrySummary } from './rendererCaps.js';
import { Relit25DPortraitController, parseRelit25DControlCommand } from './relit25d.js';
import { VrmStageAnimator } from './vrmAnimator.js';
import { SeraphSixWingsRig, HandKatanaAndTrail, StageGroundAndFeathers } from './stageVisuals.js';
import { StageFrameStepper } from './stageStepPipeline.js';
import { AnimeSlashVfxSystem } from './animeSlashVfx.js';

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

function createBloomTarget(w, h) {
  return new THREE.WebGLRenderTarget(Math.max(1, Math.round(w * 0.5)), Math.max(1, Math.round(h * 0.5)), {
    samples: 0,
    format: THREE.RGBAFormat,
    type: supportsHalfFloatRt ? THREE.HalfFloatType : THREE.UnsignedByteType,
    minFilter: THREE.LinearFilter,
    magFilter: THREE.LinearFilter,
    depthBuffer: false,
    stencilBuffer: false,
  });
}

let sceneTarget = createSceneTarget(
  Math.round(Math.max(1, window.innerWidth) * pixelRatio),
  Math.round(Math.max(1, window.innerHeight) * pixelRatio)
);
let bloomTargetA = createBloomTarget(sceneTarget.width, sceneTarget.height);
let bloomTargetB = createBloomTarget(sceneTarget.width, sceneTarget.height);

const fxaaScene = new THREE.Scene();
const fxaaCamera = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
const postQuadGeo = new THREE.PlaneGeometry(2, 2);
const fxaaMaterial = createFxaaPassMaterial();
fxaaMaterial.uniforms.uResolution.value.set(1 / sceneTarget.width, 1 / sceneTarget.height);
const fxaaQuad = new THREE.Mesh(postQuadGeo, fxaaMaterial);
fxaaQuad.frustumCulled = false;
fxaaScene.add(fxaaQuad);

const bloomExtractScene = new THREE.Scene();
const bloomExtractMat = createBloomBrightPassMaterial();
const bloomExtractQuad = new THREE.Mesh(postQuadGeo, bloomExtractMat);
bloomExtractQuad.frustumCulled = false;
bloomExtractScene.add(bloomExtractQuad);

const bloomBlurScene = new THREE.Scene();
const bloomBlurMat = createBloomBlurMaterial();
const bloomBlurQuad = new THREE.Mesh(postQuadGeo, bloomBlurMat);
bloomBlurQuad.frustumCulled = false;
bloomBlurScene.add(bloomBlurQuad);

const hitMaskReader = new AsyncHitMaskReader(renderer, 16, 800);
const nprController = new NprController();
const smearController = new SmearFrameController({ enabled: true, strength: 0.72 });
const hrtfAudio = new HrtfSpatialAudioSynth({ muted: false });
const vrmAnimator = new VrmStageAnimator();

const dawnDirector = new DawnPerformanceDirector({
  tier: 3,
  onCancel: () => {
    hrtfAudio.cancel();
    smearController.reset();
    handKatana.clearTrail();
    animeSlashVfx.cancel();
    vrmAnimator.cancelAction();
  },
});

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(
  28,
  Math.max(1, window.innerWidth) / Math.max(1, window.innerHeight),
  0.1,
  50.0
);
camera.position.set(0, 1.02, 3.45);
camera.lookAt(0, 0.88, 0);

// Calibrated MToon anime 3-point lighting:
// Keeps skin warm and vibrant and dark uniforms richly shaded (zero flat overexposure!)
const hemiLight = new THREE.HemisphereLight(0xeef5ff, 0x5c6b8c, 0.38);
scene.add(hemiLight);

const keyLight = new THREE.DirectionalLight(0xfff7ee, 1.08);
keyLight.position.set(1.3, 2.2, 2.6);
scene.add(keyLight);

const rimLight = new THREE.DirectionalLight(0x7fe8ff, 0.58);
rimLight.position.set(-1.5, 2.0, -2.0);
scene.add(rimLight);

// Stylized fallback silhouette rendered only while no VRM is loaded.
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

// High-craft visual rigs: 6-wing layered seraph wings, hand-mounted katana + 3D ribbon trail, curved feathers + shadow,
// and sculpted parametric anime crescent sword-aura VFX (replacing crude flat cylinders!).
const seraphWings = new SeraphSixWingsRig();
seraphWings.attachToVrm(null, fallback.group);

const handKatana = new HandKatanaAndTrail(scene);
handKatana.attachToVrm(null, fallback.group);

const groundAndFeathers = new StageGroundAndFeathers(scene);
const animeSlashVfx = new AnimeSlashVfxSystem(scene);
animeSlashVfx.setPixelRatio(pixelRatio);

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
  if (disposed) return;
  const w = Math.max(1, window.innerWidth);
  const h = Math.max(1, window.innerHeight);
  const nx = (ev.clientX / w) * 2 - 1;
  const ny = 1 - (ev.clientY / h) * 2;
  vrmAnimator.setCursorLook(nx, ny);
  if (relit25dController.enabled) {
    relit25dController.setMouseNormalized(nx, ny);
  }
});

// Legacy wind arc material retained for shader contract parity (hidden; replaced visually by AnimeSlashVfxSystem)
const legacyWindArcMat = createDawnSlashArcMaterial();
legacyWindArcMat.visible = false;

// Additive VFX particle ring sharing single-sample Z-Buffer with Luminance-to-Alpha + white-backdrop dark underlay (P-08 #3).
const vfxGroup = new THREE.Group();
vfxGroup.position.set(0, 0.98, 0);
scene.add(vfxGroup);

const PARTICLE_COUNT = 56;
const pPositions = new Float32Array(PARTICLE_COUNT * 3);
const pSizes = new Float32Array(PARTICLE_COUNT);
const pPhases = new Float32Array(PARTICLE_COUNT);
const pColors = new Float32Array(PARTICLE_COUNT * 3);
const palette = [new THREE.Color(0x55eeff), new THREE.Color(0xffd26a), new THREE.Color(0xffffff)];
for (let i = 0; i < PARTICLE_COUNT; i++) {
  const a = (i / PARTICLE_COUNT) * Math.PI * 2;
  const r = 0.62 + (i % 5) * 0.06;
  pPositions[i * 3] = Math.cos(a) * r;
  pPositions[i * 3 + 1] = -0.38 + (i / PARTICLE_COUNT) * 0.92;
  pPositions[i * 3 + 2] = Math.sin(a) * r;
  pSizes[i] = 0.09 + (i % 4) * 0.04;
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
  outlineWidth: 0.0016,
  outlineColorHex: '#2a1d36',
  sdfFaceShadowEnabled: true,
  sdfSoftness: 0.06,
  sdfShadowTintHex: '#e6c8d8',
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
  targetY: 0.88,
  swayX: 0,
  swayZ: 0,
  hoverBounce: 0,
  energyPulse: 0,
  blinkT: 0,
  smileDelta: 0,
};

// Auto-calibrated framing derived from loaded VRM bounding box
let modelCenterY = 0.86;
let modelBaseDist = 3.25;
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
let skeletonTime = 0;
let totalElapsed = 0;
let lastRenderMs = 0;
let lastMaskMs = 0;
let lastStatsMs = 0;
let disposed = false;
const frameStepper = new StageFrameStepper(performance.now());

// Smooth critically-damped camera state (eliminates violent zoom/target teleports)
const camState = {
  yawDeg: 0,
  pitchDeg: 3,
  dist: 3.25,
  targetY: 0.88,
  offsetX: 0,
  rollDeg: 0,
};

// Zero-allocation circular buffers for CPU work ms & visible frame interval ms
const SAMPLE_CAP = 60;
const cpuRing = new Float64Array(SAMPLE_CAP);
const intervalRing = new Float64Array(SAMPLE_CAP);
const sortScratch = new Float64Array(SAMPLE_CAP);
let ringCount = 0;
let ringCursor = 0;
let latestVisibleFps = 0;

function recordFrameTiming(cpuMs, intervalMs) {
  cpuRing[ringCursor] = cpuMs;
  intervalRing[ringCursor] = intervalMs;
  ringCursor = (ringCursor + 1) % SAMPLE_CAP;
  if (ringCount < SAMPLE_CAP) ringCount += 1;
}

function computeRingP95(ring) {
  if (ringCount === 0) return 0;
  for (let i = 0; i < ringCount; i++) sortScratch[i] = ring[i];
  const view = sortScratch.subarray(0, ringCount);
  view.sort();
  return view[Math.min(ringCount - 1, Math.floor(ringCount * 0.95))];
}

function computeAverageFps() {
  if (ringCount === 0) return 0;
  let sum = 0;
  for (let i = 0; i < ringCount; i++) sum += intervalRing[i];
  const avgMs = sum / ringCount;
  return avgMs > 0.1 ? Math.round((1000 / avgMs) * 10) / 10 : 0;
}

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
    bloomTargetA.dispose();
    bloomTargetB.dispose();
    sceneTarget = createSceneTarget(rtW, rtH);
    bloomTargetA = createBloomTarget(rtW, rtH);
    bloomTargetB = createBloomTarget(rtW, rtH);
    fxaaMaterial.uniforms.uResolution.value.set(1 / rtW, 1 / rtH);
  }
}

window.addEventListener('resize', () => {
  resizeTargets(window.innerWidth, window.innerHeight);
});

function calibrateCameraForModel(rootObj, vrm = null) {
  rootObj.updateMatrixWorld(true);
  const box = new THREE.Box3().setFromObject(rootObj);
  if (box.isEmpty()) return;
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());

  // Use true head bone top if available so hair/accessories & jumps never clip the top edge!
  let topY = box.max.y;
  let bottomY = Math.min(0, box.min.y);
  if (vrm?.humanoid) {
    const headNode = vrm.humanoid.getRawBoneNode('head');
    if (headNode) {
      const wp = new THREE.Vector3();
      headNode.getWorldPosition(wp);
      topY = Math.max(topY, wp.y + 0.26);
    }
  }

  const height = Math.max(1.1, Math.min(2.6, topY - bottomY));
  modelCenterY = Math.max(0.62, Math.min(1.25, bottomY + height * 0.52));
  const fovRad = THREE.MathUtils.degToRad(camera.fov);
  // Generous 1.38x framing margin so full body + wings + jumps + sword arcs never clip out of frame
  modelBaseDist = Math.max(2.85, Math.min(4.6, (height / (2 * Math.tan(fovRad * 0.5))) * 1.38));
  camState.targetY = modelCenterY;
  camState.dist = modelBaseDist;
}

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
      vrmAnimator.detachVrm();
      scene.remove(currentVrm.scene);
      try { VRMUtils.deepDispose(currentVrm.scene); } catch { /* ignore */ }
    }

    fallback.group.visible = false;
    VRMUtils.rotateVRM0(vrm);
    vrm.scene.userData.isVrm = true;
    vrm.scene.traverse((obj) => {
      if (obj.isMesh) {
        obj.frustumCulled = false; // prevents skinned meshes popping off during dynamic jumps/slashes
      }
    });

    currentVrm = vrm;
    loadedModelKey = trimmed;
    loadingModelKey = null;
    vrmLoaded = true;
    vrmError = null;
    scene.add(vrm.scene);

    // Bind full 54-bone animator, 6-wing seraph rig, hand-mounted katana & NPR controller.
    // IMPORTANT: Never attach SmearFrameController to vrm.scene body/face/limb/weapon meshes!
    // Smear deformation belongs strictly to independent slash/sword-aura VFX, never stretching the character.
    vrmAnimator.attachVrm(vrm);
    seraphWings.attachToVrm(vrm, fallback.group);
    handKatana.attachToVrm(vrm, fallback.group);
    calibrateCameraForModel(vrm.scene, vrm);

    nprController.attach(vrm.scene);
    nprController.applyOptions(renderOpts);
    syncRelit25DVisibility();
  } catch (err) {
    if (loadingModelKey === trimmed) loadingModelKey = null;
    if (gen !== loadGeneration) return;
    vrmLoaded = false;
    vrmError = String(err && err.message ? err.message : err);
  }
}

async function loadVrmaFromSafeRelativePath(relPath) {
  if (!relPath || typeof relPath !== 'string') return;
  const trimmed = relPath.trim();
  if (!trimmed || trimmed.includes('..') || trimmed.includes(':')) return;
  const clean = trimmed.replace(/^\/+/, '');
  const url = clean.startsWith('creator/')
    ? `https://stage.local/${clean}`
    : `https://stage.local/models/${clean}`;

  const loader = new GLTFLoader();
  try {
    const gltf = await loader.loadAsync(url);
    if (!disposed) vrmAnimator.applyExternalVrmaGltf(gltf);
  } catch {
    // Graceful no-op if external .vrma is unavailable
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
  animeSlashVfx.setLumaToAlpha(renderOpts.lumaToAlphaEnabled);
  legacyWindArcMat.uniforms.uLumaToAlpha.value = renderOpts.lumaToAlphaEnabled ? 1.0 : 0.0;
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

const defaultKeyColor = new THREE.Color(0xfff7ee);
const defaultRimColor = new THREE.Color(0x7fe8ff);

function stepDawnPerformance(realDeltaUs, realDtSec, elapsedSec, boneHoldSec) {
  const tierPolicy = dawnDirector.tierPolicy;
  const active = dawnDirector.active && !dawnDirector.cancelled && tierPolicy.realtimePerformanceEnabled;
  if (!active) {
    fxaaMaterial.uniforms.uFlashOverlay.value = 0.0;
    fxaaMaterial.uniforms.uSilhouetteContrast.value = 0.0;
    keyLight.color.copy(defaultKeyColor);
    keyLight.intensity = 1.08;
    rimLight.color.copy(defaultRimColor);
    rimLight.intensity = 0.58;
    // Keep subtle ambient motes when idle (low particle count)
    vfxGroup.visible = tierPolicy.maxParticles > 0 && !relit25dController.enabled;
    particleGeo.setDrawRange(0, Math.min(12, tierPolicy.maxParticles));
    lumaParticleMaterial.uniforms.uScale.value = 0.42;
    darkUnderlayMaterial.uniforms.uScale.value = 0.72;
    smearController.setVelocity(0, 0, 0, null, 0);
    return null;
  }

  vfxGroup.visible = tierPolicy.maxParticles > 0 && !relit25dController.enabled;

  // Advance director on the true unclamped master clock (realDeltaUs) so slow frames keep exact 2.92s/5.20s timing!
  const firedEvents = dawnDirector.advanceUs(realDeltaUs);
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

  const drawCount = Math.max(0, Math.min(PARTICLE_COUNT, sample.vfx.maxParticles));
  particleGeo.setDrawRange(0, drawCount);
  lumaParticleMaterial.uniforms.uScale.value = Math.max(0.2, sample.vfx.particleScale * 0.75);
  darkUnderlayMaterial.uniforms.uScale.value = 1.15 * Math.max(0.2, sample.vfx.particleScale * 0.75);

  // Blend tinted lighting gently so MToon character colors stay rich and never blow out to white!
  keyLight.color.copy(defaultKeyColor).lerp(new THREE.Color(sample.lighting.keyLightHex), 0.38);
  keyLight.intensity = 1.08 * Math.min(1.16, Math.max(0.88, sample.lighting.exposure));
  rimLight.color.set(sample.lighting.rimLightHex);
  rimLight.intensity = 0.65 + 0.55 * sample.vfx.wingSpread;

  fxaaMaterial.uniforms.uFlashOverlay.value = sample.lighting.flashIntensity * 0.28;
  fxaaMaterial.uniforms.uSilhouetteContrast.value = sample.isHitStop ? (sample.reducedFlash ? 0.16 : 0.30) : 0.0;

  smearController.setEnabled(sample.smear.enabled);
  smearController.setStrength(sample.smear.strength * 0.72);
  smearController.setVelocity(
    sample.smear.velocity[0],
    sample.smear.velocity[1],
    sample.smear.velocity[2],
    sample.smear.pivot,
    boneHoldSec
  );

  return sample;
}

let customWeaponVisible = false;

function updateAttachmentsPostSkeleton(realDtSec, elapsedSec, perfSample) {
  // Always refresh world matrices after skeleton update so rightHand katana trail samples CURRENT frame!
  if (currentVrm && currentVrm.scene) {
    currentVrm.scene.updateMatrixWorld(true);
  } else {
    fallback.group.updateMatrixWorld(true);
  }

  const visible3d = !relit25dController.enabled;
  animeSlashVfx.update(realDtSec, elapsedSec, perfSample, visible3d, modelCenterY + 0.08);

  if (!perfSample) {
    seraphWings.update(realDtSec, elapsedSec, 0.14, visible3d);
    const showWeapon = (customWeaponVisible || animeSlashVfx.customTriggerActive) && visible3d;
    handKatana.update(showWeapon, animeSlashVfx.customTriggerActive ? 0.92 : 0.0);
    groundAndFeathers.update(elapsedSec, 0.0, visible3d);
    return;
  }

  seraphWings.update(realDtSec, elapsedSec, perfSample.vfx.wingSpread, visible3d);
  const weaponVisible = Boolean(perfSample.weapon.visible) && visible3d;
  handKatana.update(weaponVisible, perfSample.weapon.bladeTrail);

  const feathersAmt = perfSample.vfx.featherVisible
    ? 0.95
    : (perfSample.vfx.wingSpread > 0.35 ? perfSample.vfx.wingSpread * 0.85 : 0);
  groundAndFeathers.update(elapsedSec, feathersAmt, visible3d);
}

function stepSkeleton(stepDt, perfSample) {
  skeletonTime += stepDt;
  boneStepCount += 1;

  if (currentVrm) {
    const yawRad = THREE.MathUtils.degToRad(liveState.yawDeg);
    const baseRotY = (currentVrm.meta && currentVrm.meta.metaVersion === '0') ? Math.PI : 0;
    currentVrm.scene.rotation.y = baseRotY + yawRad;
    vrmAnimator.update(stepDt, perfSample, liveState);
  } else {
    const yawRad = THREE.MathUtils.degToRad(liveState.yawDeg);
    const breathe = Math.sin(skeletonTime * 1.4) * 0.018;
    fallback.group.rotation.y = yawRad + Math.sin(skeletonTime * 0.9) * 0.25;
    fallback.group.position.y = liveState.hoverBounce + breathe;
    fallback.head.rotation.y = Math.sin(skeletonTime * 0.7) * 0.12;
  }
}

function updateSmoothCamera(dt, perfSample) {
  let goalYawDeg = liveState.yawDeg * 0.25;
  let goalPitchDeg = 3.0 + liveState.pitchDeg * 0.2;
  let goalDist = modelBaseDist / Math.max(0.65, Math.min(1.9, liveState.zoom || 1));
  let goalTargetY = modelCenterY;
  let goalOffsetX = (liveState.swayX || 0) * 0.12;
  let goalRollDeg = 0;

  if (perfSample) {
    // Map storyboard shots into head-safe & foot-safe cinematic framing (NEVER clip head or shoes!)
    const rawZoom = perfSample.camera.zoom || 1.0;
    const clampedZoom = Math.max(0.82, Math.min(1.32, 0.78 + rawZoom * 0.22));
    goalDist = Math.max(2.65, Math.min(4.4, modelBaseDist / clampedZoom));
    goalYawDeg = Math.max(-24, Math.min(24, (perfSample.camera.yawDeg || 0) * 0.40));
    goalPitchDeg = Math.max(-6, Math.min(8, (perfSample.camera.pitchDeg || 0) * 0.45));
    // Keep targetY anchored near character torso/chest height so jump/slash never chops off the head!
    const safeOffsetY = Math.max(-0.08, Math.min(0.22, (perfSample.camera.targetY || 0) * 0.12));
    goalTargetY = modelCenterY + 0.04 + safeOffsetY;
    goalOffsetX = Math.max(-0.14, Math.min(0.14, (perfSample.camera.offsetX || 0) * 0.55));
    goalRollDeg = Math.max(-4.5, Math.min(4.5, (perfSample.camera.rollDeg || 0) * 0.45));
  }

  const camStiff = perfSample ? 10.5 : 7.0;
  const k = 1 - Math.exp(-dt * camStiff);
  camState.yawDeg += (goalYawDeg - camState.yawDeg) * k;
  camState.pitchDeg += (goalPitchDeg - camState.pitchDeg) * k;
  camState.dist += (goalDist - camState.dist) * k;
  camState.targetY += (goalTargetY - camState.targetY) * k;
  camState.offsetX += (goalOffsetX - camState.offsetX) * k;
  camState.rollDeg += (goalRollDeg - camState.rollDeg) * k;

  const shakeAmt = perfSample ? perfSample.camera.effectiveCameraShake : 0;
  const shakeX = shakeAmt > 0 ? Math.sin(totalElapsed * 79.0) * shakeAmt * 0.045 : 0;
  const shakeY = shakeAmt > 0 ? Math.cos(totalElapsed * 97.0) * shakeAmt * 0.035 : 0;

  const yawRad = THREE.MathUtils.degToRad(camState.yawDeg);
  const pitchRad = THREE.MathUtils.degToRad(camState.pitchDeg);
  const horiz = camState.dist * Math.cos(pitchRad);
  const camX = Math.sin(yawRad) * horiz + camState.offsetX + shakeX;
  const camY = camState.targetY + Math.sin(pitchRad) * camState.dist + 0.06 + shakeY;
  const camZ = Math.cos(yawRad) * horiz;

  camera.position.set(camX, camY, camZ);
  camera.lookAt(camState.offsetX * 0.4 + shakeX * 0.5, camState.targetY + shakeY * 0.5, 0);
  camera.rotation.z = THREE.MathUtils.degToRad(camState.rollDeg);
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
  const { clock, perfSample } = frameStepper.tick({
    nowMs,
    steppedAnimationEnabled: renderOpts.steppedAnimationEnabled,
    steppedAnimationFps: renderOpts.steppedAnimationFps,
    onStepPerformance: (realDeltaUs, realDtSec, elapsedSec, boneHoldSec) => {
      totalElapsed = elapsedSec;
      return stepDawnPerformance(realDeltaUs, realDtSec, elapsedSec, boneHoldSec);
    },
    onStepSkeleton: (stepDtSec, sample) => {
      stepSkeleton(stepDtSec, sample);
    },
    onUpdateAttachmentsPostSkeleton: (realDtSec, elapsedSec, sample) => {
      updateAttachmentsPostSkeleton(realDtSec, elapsedSec, sample);
    },
  });
  const rawIntervalMs = clock.rawIntervalMs;
  const dt = clock.realDtSec;

  // Keep camera & particles smoothly animated at full native refresh rate (60-240Hz)
  updateSmoothCamera(dt, perfSample);

  vfxGroup.rotation.y = totalElapsed * 0.85;
  darkUnderlayMaterial.uniforms.uTime.value = totalElapsed;
  lumaParticleMaterial.uniforms.uTime.value = totalElapsed;

  const faceBasisNode = currentVrm
    ? (currentVrm.humanoid?.getNormalizedBoneNode('head') || currentVrm.scene)
    : fallback.head;
  nprController.updateBasis(faceBasisNode, keyLight.position, Boolean(currentVrm));

  // Pass 1: Render scene + additive HDR anime VFX into single-sample Z-Buffer RT.
  renderer.setRenderTarget(sceneTarget);
  renderer.clear(true, true, false);
  renderer.render(scene, camera);

  // Pass 1.5: Selective HDR Anime Bloom (only HDR emissive > 1.05 blooms; MToon character stays crisp!)
  const bloomActive = supportsHalfFloatRt && dawnDirector.tierPolicy.bloomEnabled && !isSwiftShader;
  if (bloomActive) {
    bloomExtractMat.uniforms.tDiffuse.value = sceneTarget.texture;
    renderer.setRenderTarget(bloomTargetA);
    renderer.clear(true, false, false);
    renderer.render(bloomExtractScene, fxaaCamera);

    // Separable Gaussian blur H -> V (2 fast half-res passes)
    bloomBlurMat.uniforms.tDiffuse.value = bloomTargetA.texture;
    bloomBlurMat.uniforms.uTexelStep.value.set(1.25 / bloomTargetA.width, 0);
    renderer.setRenderTarget(bloomTargetB);
    renderer.clear(true, false, false);
    renderer.render(bloomBlurScene, fxaaCamera);

    bloomBlurMat.uniforms.tDiffuse.value = bloomTargetB.texture;
    bloomBlurMat.uniforms.uTexelStep.value.set(0, 1.25 / bloomTargetB.height);
    renderer.setRenderTarget(bloomTargetA);
    renderer.clear(true, false, false);
    renderer.render(bloomBlurScene, fxaaCamera);

    fxaaMaterial.uniforms.tBloom.value = bloomTargetA.texture;
    fxaaMaterial.uniforms.uBloomStrength.value = 0.62;
  } else {
    fxaaMaterial.uniforms.uBloomStrength.value = 0.0;
  }

  // Pass 2: Alpha-preserving FXAA + Selective Bloom composite + sRGB premultiplied output to screen.
  fxaaMaterial.uniforms.tDiffuse.value = sceneTarget.texture;
  renderer.setRenderTarget(null);
  renderer.clear(true, false, false);
  renderer.render(fxaaScene, fxaaCamera);

  // Pass 3: Adaptive alternating-frame double-PBO + fenceSync 64x64 async hit-mask readback.
  // Slows down during active combat/skills to keep motion 100% hitch-free at high refresh rates.
  const maskIntervalMs = runState === 1 ? 500 : (perfSample ? 400 : 200);
  const shouldEnqueueMask = nowMs - lastMaskMs >= maskIntervalMs;
  if (shouldEnqueueMask) lastMaskMs = nowMs;
  const maskPayload = hitMaskReader.step(sceneTarget, shouldEnqueueMask, nowMs);
  if (maskPayload) {
    postHost(maskPayload);
  }

  renderFrameCount += 1;
  const cpuMs = performance.now() - cpuStart;
  recordFrameTiming(cpuMs, rawIntervalMs);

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
    latestVisibleFps = computeAverageFps();
    postHost({
      type: 'stats',
      renderFrames: renderFrameCount,
      boneSteps: boneStepCount,
      cpuFrameMsP95: Math.round(computeRingP95(cpuRing) * 1000) / 1000,
      gpuFrameMsP95: Math.round(computeRingP95(intervalRing) * 100) / 100,
      visibleFps: latestVisibleFps,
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
    frameStepper.resetClock(performance.now());
    rafId = requestAnimationFrame(renderFrame);
  }
}

function parseQueryExtras(motionRaw) {
  const out = {};
  if (typeof motionRaw !== 'string') return { base: '', params: out };
  const qIdx = motionRaw.indexOf('?');
  if (qIdx < 0) return { base: motionRaw.trim(), params: out };
  const base = motionRaw.slice(0, qIdx).trim();
  for (const part of motionRaw.slice(qIdx + 1).split(/[&;]/)) {
    const eq = part.indexOf('=');
    if (eq <= 0) continue;
    const k = part.slice(0, eq).trim().toLowerCase();
    const v = decodeURIComponent(part.slice(eq + 1).trim());
    if (k) out[k] = v;
  }
  return { base, params: out };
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
          seraphWings.dispose();
          handKatana.dispose();
          groundAndFeathers.dispose();
          animeSlashVfx.dispose();
          legacyWindArcMat.dispose();
          hitMaskReader.dispose();
          nprController.dispose();
          relit25dController.dispose();
          sceneTarget.dispose();
          bloomTargetA.dispose();
          bloomTargetB.dispose();
          bloomExtractMat.dispose();
          bloomBlurMat.dispose();
          fxaaMaterial.dispose();
          postQuadGeo.dispose();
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
      loadGeneration += 1;
      loadingModelKey = null;
      dawnDirector.cancel();
      vrmAnimator.cancelAction();
      handKatana.clearTrail();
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

      const rawMotion = msg.command && typeof msg.command.motionId === 'string' ? msg.command.motionId : '';
      const { base: motionBase, params: extraParams } = parseQueryExtras(rawMotion);

      // Direct non-Dawn controls: wings toggle, custom weapon, parametric anime slash VFX, emotion, lip-sync, .vrma, and all motions!
      if (extraParams.wings !== undefined) {
        seraphWings.setEnabled(extraParams.wings !== '0' && extraParams.wings !== 'false');
      }
      if (extraParams.weapon !== undefined) {
        customWeaponVisible = extraParams.weapon !== '0' && extraParams.weapon !== 'false';
      }
      if (extraParams.emotion) {
        vrmAnimator.setEmotion(extraParams.emotion, Number(extraParams.emotionhold) || 4.5);
      }
      if (extraParams.lipsync !== undefined) {
        vrmAnimator.setLipSync(Number(extraParams.lipsync), Number(extraParams.liphold) || 0.25);
      }
      if (extraParams.vrmapath) {
        void loadVrmaFromSafeRelativePath(extraParams.vrmapath);
      }

      if (motionBase === 'custom_slash' || motionBase === 'slash_style') {
        const slashParams = {
          pitchDeg: extraParams.pitch !== undefined ? Number(extraParams.pitch) : undefined,
          yawDeg: extraParams.yaw !== undefined ? Number(extraParams.yaw) : undefined,
          rollDeg: extraParams.roll !== undefined ? Number(extraParams.roll) : undefined,
          radius: extraParams.radius !== undefined ? Number(extraParams.radius) : undefined,
          arcDeg: extraParams.arc !== undefined ? Number(extraParams.arc) : undefined,
          thickness: extraParams.thickness !== undefined ? Number(extraParams.thickness) : undefined,
          travelSpeed: extraParams.speed !== undefined ? Number(extraParams.speed) : undefined,
          slashCount: extraParams.count !== undefined ? Number(extraParams.count) : undefined,
          bloomBoost: extraParams.bloom !== undefined ? Number(extraParams.bloom) : undefined,
          coreColor: extraParams.core,
          primaryColor: extraParams.primary,
          accentColor: extraParams.accent,
        };
        if (motionBase === 'custom_slash') {
          animeSlashVfx.triggerCustomSlash(slashParams, Number(extraParams.duration) || 0.72);
          if (extraParams.playclip && vrmAnimator.hasClip(extraParams.playclip)) {
            vrmAnimator.playMotion(extraParams.playclip);
          }
        } else {
          animeSlashVfx.setCustomStyle(slashParams);
        }
        break;
      }

      if (motionBase === 'stage_config' || motionBase === 'lipsync' || motionBase === 'emotion') {
        break;
      }

      if (vrmAnimator.hasClip(motionBase) && motionBase !== 'dawn_r' && motionBase !== 'dawn_q') {
        if (msg.command && msg.command.cancel) {
          vrmAnimator.cancelAction();
          dawnDirector.cancel();
        } else {
          dawnDirector.cancel();
          vrmAnimator.playMotion(motionBase);
        }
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
      if (msg.command && msg.command.cancel) {
        if (!msg.command.motionId) {
          loadGeneration += 1;
          loadingModelKey = null;
        }
        vrmAnimator.cancelAction();
        handKatana.clearTrail();
        hrtfAudio.cancel();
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
