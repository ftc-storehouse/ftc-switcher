import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { VRMLoaderPlugin, VRMUtils } from '@pixiv/three-vrm';

// Apply minimal layout styles via JS so CSP stays strictly free of unsafe-inline.
document.documentElement.style.margin = '0';
document.documentElement.style.padding = '0';
document.documentElement.style.width = '100%';
document.documentElement.style.height = '100%';
document.documentElement.style.overflow = 'hidden';
document.documentElement.style.background = 'transparent';

document.body.style.margin = '0';
document.body.style.padding = '0';
document.body.style.width = '100%';
document.body.style.height = '100%';
document.body.style.overflow = 'hidden';
document.body.style.background = 'transparent';

const canvas = document.getElementById('stage');
canvas.style.display = 'block';
canvas.style.width = '100%';
canvas.style.height = '100%';
canvas.style.background = 'transparent';

// Single-sample Z-Buffer (antialias: false) + premultipliedAlpha: true per P-08 #3
const renderer = new THREE.WebGLRenderer({
  canvas,
  alpha: true,
  antialias: false,
  premultipliedAlpha: true,
  powerPreference: 'high-performance',
  preserveDrawingBuffer: false,
});
renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
renderer.setSize(window.innerWidth, window.innerHeight, false);
renderer.setClearColor(0x000000, 0);
renderer.outputColorSpace = THREE.SRGBColorSpace;

const gl = renderer.getContext();
const debugInfo = gl.getExtension('WEBGL_debug_renderer_info');
const unmaskedRenderer = debugInfo
  ? String(gl.getParameter(debugInfo.UNMASKED_RENDERER_WEBGL))
  : String(gl.getParameter(gl.RENDERER));
const unmaskedVendor = debugInfo
  ? String(gl.getParameter(debugInfo.UNMASKED_VENDOR_WEBGL))
  : String(gl.getParameter(gl.VENDOR));
const isSwiftShader = /swiftshader|llvmpipe|microsoft basic render|software/i.test(unmaskedRenderer);

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(
  28,
  Math.max(1, window.innerWidth) / Math.max(1, window.innerHeight),
  0.1,
  50.0
);
camera.position.set(0, 0.96, 3.65);
camera.lookAt(0, 0.86, 0);

const hemiLight = new THREE.HemisphereLight(0xf2f7ff, 0x3b4860, 1.15);
scene.add(hemiLight);

const keyLight = new THREE.DirectionalLight(0xfff8ee, 1.85);
keyLight.position.set(1.6, 2.5, 2.2);
scene.add(keyLight);

const rimLight = new THREE.DirectionalLight(0x74d8ff, 0.95);
rimLight.position.set(-1.8, 1.7, -1.6);
scene.add(rimLight);

// Depth-occlusion test VFX ring (orbits in front of and behind the VRM torso sharing single-sample Z-Buffer).
// Includes dark subtle core + cyan energy halo with premultiplied alpha visibility on both white and black backdrops.
const vfxGroup = new THREE.Group();
vfxGroup.position.set(0, 1.02, 0);
scene.add(vfxGroup);

const ringGeo = new THREE.TorusGeometry(0.56, 0.022, 16, 72);
const ringDarkMat = new THREE.MeshBasicMaterial({
  color: 0x0b344c,
  transparent: true,
  opacity: 0.78,
  depthTest: true,
  depthWrite: true,
});
const ringCore = new THREE.Mesh(ringGeo, ringDarkMat);
ringCore.rotation.x = Math.PI * 0.42;
ringCore.rotation.y = 0.25;
vfxGroup.add(ringCore);

const glowGeo = new THREE.TorusGeometry(0.56, 0.044, 16, 72);
const glowMat = new THREE.MeshBasicMaterial({
  color: 0x4de8ff,
  transparent: true,
  opacity: 0.55,
  depthTest: true,
  depthWrite: false,
});
const ringGlow = new THREE.Mesh(glowGeo, glowMat);
ringGlow.rotation.copy(ringCore.rotation);
vfxGroup.add(ringGlow);

// Orbiting energy orbs clearly crossing front (z > 0) and back (z < 0) of character
const orbGeo = new THREE.SphereGeometry(0.055, 16, 16);
const orbMats = [
  new THREE.MeshStandardMaterial({ color: 0x00d9ff, emissive: 0x007ca8, emissiveIntensity: 0.85, roughness: 0.2 }),
  new THREE.MeshStandardMaterial({ color: 0xffc857, emissive: 0xb86d00, emissiveIntensity: 0.75, roughness: 0.25 }),
];
const orbs = [];
for (let i = 0; i < 6; i++) {
  const m = new THREE.Mesh(orbGeo, orbMats[i % 2]);
  vfxGroup.add(m);
  orbs.push(m);
}

// Background switching: 1=white, 2=black, 3=transparent
function setBackgroundMode(mode) {
  if (mode === 'white') {
    document.body.style.background = '#ffffff';
    renderer.setClearColor(0xffffff, 1);
  } else if (mode === 'black') {
    document.body.style.background = '#000000';
    renderer.setClearColor(0x000000, 1);
  } else {
    document.body.style.background = 'transparent';
    renderer.setClearColor(0x000000, 0);
  }
}
window.__setBg = setBackgroundMode;

const params = new URLSearchParams(window.location.search);
const initialBg = params.get('bg') || 'transparent';
setBackgroundMode(initialBg);

window.addEventListener('keydown', (e) => {
  if (e.key === '1') setBackgroundMode('white');
  else if (e.key === '2') setBackgroundMode('black');
  else if (e.key === '3') setBackgroundMode('transparent');
});

window.addEventListener('resize', () => {
  const w = Math.max(1, window.innerWidth);
  const h = Math.max(1, window.innerHeight);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  renderer.setSize(w, h, false);
});

// Optional EffekseerForWebGL integration (loaded from https://probe.local/effekseer/ if staged)
let efkContext = null;
let efkEffect = null;
let efkHandle = null;
let effekseerLoaded = false;

async function tryInitEffekseer() {
  try {
    const probeResp = await fetch('https://probe.local/effekseer/effekseer.min.js', { method: 'HEAD' });
    if (!probeResp.ok) return;
    await new Promise((resolve, reject) => {
      const s = document.createElement('script');
      s.src = 'https://probe.local/effekseer/effekseer.min.js';
      s.onload = resolve;
      s.onerror = reject;
      document.head.appendChild(s);
    });
    if (!window.effekseer) return;
    await new Promise((resolve, reject) => {
      window.effekseer.initRuntime(
        'https://probe.local/effekseer/effekseer.wasm',
        () => resolve(),
        () => reject(new Error('effekseer wasm init failed'))
      );
    });
    efkContext = window.effekseer.createContext();
    efkContext.init(gl, { instanceMaxCount: 200, squareMaxCount: 2000 });
    efkContext.setRestorationOfStatesFlag(false);
    await new Promise((resolve) => {
      efkEffect = efkContext.loadEffect(
        'https://probe.local/effekseer/Resources/Simple_Ring_Shape1.efk',
        0.16,
        () => {
          effekseerLoaded = true;
          efkHandle = efkContext.play(efkEffect, 0, 1.0, 0);
          resolve();
        },
        () => resolve()
      );
    });
  } catch {
    effekseerLoaded = false;
  }
}

let currentVrm = null;
let vrmLoaded = false;
let vrmError = '';
let readyPosted = false;

async function loadVrmModel() {
  const loader = new GLTFLoader();
  loader.register((parser) => new VRMLoaderPlugin(parser));
  try {
    const gltf = await loader.loadAsync('https://probe.local/model.vrm');
    const vrm = gltf.userData.vrm;
    if (vrm) {
      // VRM 0.x faces -Z in Three.js so baseYaw = Math.PI turns the face toward our +Z camera.
      vrm.scene.rotation.y = Math.PI;
      // Relax T-pose arms downward naturally.
      const lArm = vrm.humanoid?.getNormalizedBoneNode('leftUpperArm');
      const rArm = vrm.humanoid?.getNormalizedBoneNode('rightUpperArm');
      if (lArm) lArm.rotation.z = 1.15;
      if (rArm) rArm.rotation.z = -1.15;
      currentVrm = vrm;
      scene.add(vrm.scene);
      vrmLoaded = true;
    } else {
      vrmError = 'gltf.userData.vrm was null';
    }
  } catch (err) {
    vrmError = String(err && err.message ? err.message : err);
    console.error('Failed to load VRM:', err);
  }
}

function postHost(payload) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(payload);
  }
}

const clock = new THREE.Clock();
let frameCount = 0;
let totalElapsed = 0;
let lastStatsPost = 0;

function animate() {
  requestAnimationFrame(animate);
  const dt = Math.min(clock.getDelta(), 0.05);
  totalElapsed += dt;

  if (currentVrm) {
    currentVrm.update(dt);
    // Gentle breathing / turn while staying facing camera
    currentVrm.scene.rotation.y = Math.PI + Math.sin(totalElapsed * 0.9) * 0.22;
  }

  vfxGroup.rotation.y = totalElapsed * 1.45;
  for (let i = 0; i < orbs.length; i++) {
    const a = totalElapsed * 2.1 + (i * Math.PI * 2) / orbs.length;
    orbs[i].position.set(
      Math.cos(a) * 0.56,
      Math.sin(a * 2.0) * 0.22,
      Math.sin(a) * 0.56
    );
  }

  if (efkContext && effekseerLoaded) {
    if (!efkHandle || !efkHandle.exists) {
      efkHandle = efkContext.play(efkEffect, 0, 1.0, 0);
    }
    if (efkHandle && efkHandle.exists) {
      const a = totalElapsed * 1.6;
      efkHandle.setLocation(Math.cos(a) * 0.42, 1.02 + Math.sin(a * 2) * 0.12, Math.sin(a) * 0.42);
      efkHandle.setRotation(0.35, a, 0);
    }
    efkContext.update(dt * 60.0);
  }

  renderer.render(scene, camera);

  if (efkContext && effekseerLoaded) {
    efkContext.setProjectionMatrix(camera.projectionMatrix.elements);
    efkContext.setCameraMatrix(camera.matrixWorldInverse.elements);
    efkContext.draw();
    renderer.resetState();
  }

  frameCount++;
  if (!readyPosted) {
    readyPosted = true;
    postHost({
      type: 'ready',
      renderer: unmaskedRenderer,
      vendor: unmaskedVendor,
      isSwiftShader,
      vrmLoaded,
      vrmError,
      effekseerLoaded,
    });
  }

  if (totalElapsed - lastStatsPost >= 0.5) {
    lastStatsPost = totalElapsed;
    postHost({
      type: 'stats',
      frames: frameCount,
      avgFps: totalElapsed > 0 ? frameCount / totalElapsed : 0,
      vrmLoaded,
      effekseerLoaded,
    });
  }
}

Promise.all([loadVrmModel(), tryInitEffekseer()]).finally(() => {
  clock.start();
  animate();
});
