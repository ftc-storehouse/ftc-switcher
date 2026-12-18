import * as THREE from 'three';

const EPSILON = 1e-4;

/**
 * Default parameters for T-16 2.5D offline-baked normal/depth relit portrait shading.
 * Strictly obeys P-08 #3 premultiplied alpha and white-backdrop protection.
 */
export const DEFAULT_RELIT25D_OPTIONS = Object.freeze({
  parallaxStrength: 0.028,
  depthFocus: 0.5,
  mouseX: 0,
  mouseY: 0,
  lightDir: Object.freeze([0.35, 0.45, 0.82]),
  lightColor: Object.freeze([1.0, 0.97, 0.92]),
  lightIntensity: 0.95,
  ambientColor: Object.freeze([0.88, 0.92, 0.98]),
  ambientIntensity: 0.55,
  rimColor: Object.freeze([0.65, 0.88, 1.0]),
  rimIntensity: 0.35,
  rimPower: 2.6,
  normalStrength: 1.0,
  whiteBackdropProtection: 0.45,
  opacity: 1.0,
});

export const RELIT25D_VERTEX_SHADER = /* glsl */ `
varying vec2 vUv;

void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}
`;

export const RELIT25D_FRAGMENT_SHADER = /* glsl */ `
uniform sampler2D tAlbedo;
uniform sampler2D tNormalMap;
uniform sampler2D tDepthMap;
uniform float uHasAlbedo;
uniform float uHasNormalMap;
uniform float uHasDepthMap;
uniform vec2 uMouse;
uniform float uParallaxStrength;
uniform float uDepthFocus;
uniform vec3 uLightDir;
uniform vec3 uLightColor;
uniform float uLightIntensity;
uniform vec3 uAmbientColor;
uniform float uAmbientIntensity;
uniform vec3 uRimColor;
uniform float uRimIntensity;
uniform float uRimPower;
uniform float uNormalStrength;
uniform float uWhiteBackdropProtection;
uniform float uOpacity;

varying vec2 vUv;

void main() {
  if (uHasAlbedo < 0.5) discard;

  vec2 sampleUv = vUv;
  if (uHasDepthMap > 0.5 && uParallaxStrength > 0.0001) {
    float d0 = texture2D(tDepthMap, vUv).r;
    vec2 halfUv = clamp(vUv + uMouse * (d0 - uDepthFocus) * uParallaxStrength * 0.5, vec2(0.0), vec2(1.0));
    float d1 = texture2D(tDepthMap, halfUv).r;
    float depth = mix(d0, d1, 0.5);
    sampleUv = clamp(vUv + uMouse * (depth - uDepthFocus) * uParallaxStrength, vec2(0.0), vec2(1.0));
  }

  vec4 baseSample = texture2D(tAlbedo, sampleUv);
  float alpha = clamp(baseSample.a * uOpacity, 0.0, 1.0);
  if (alpha <= 0.0005) discard;

  vec3 litRgb = baseSample.rgb;
  vec3 rimTerm = vec3(0.0);

  if (uHasNormalMap > 0.5) {
    vec3 rawN = texture2D(tNormalMap, sampleUv).rgb;
    vec3 N = normalize(vec3(
      (rawN.r * 2.0 - 1.0) * uNormalStrength,
      (rawN.g * 2.0 - 1.0) * uNormalStrength,
      max(0.05, rawN.b * 2.0 - 1.0)
    ));
    vec3 L = normalize(uLightDir + vec3(uMouse.x * 0.25, uMouse.y * 0.25, 0.0));
    vec3 V = vec3(0.0, 0.0, 1.0);

    float ndotl = dot(N, L);
    float lambert = clamp(max(ndotl, 0.0) * 0.72 + (ndotl * 0.5 + 0.5) * 0.28, 0.0, 1.0);
    float rimBase = pow(1.0 - clamp(dot(N, V), 0.0, 1.0), max(0.5, uRimPower));
    float rimMask = clamp(0.35 + 0.65 * max(ndotl, 0.0), 0.0, 1.0);
    rimTerm = uRimColor * (rimBase * rimMask * uRimIntensity);

    vec3 lighting = uAmbientColor * uAmbientIntensity + uLightColor * (uLightIntensity * lambert);
    litRgb = baseSample.rgb * lighting + rimTerm;
  }

  // P-08 #3: Strict premultiplied alpha + white-backdrop edge & rim visibility protection.
  float rimLuma = dot(rimTerm, vec3(0.2126, 0.7152, 0.0722));
  float edgeMask = alpha * (1.0 - alpha) * 4.0;
  float protect = clamp(uWhiteBackdropProtection, 0.0, 1.0);
  float outAlpha = clamp(alpha + rimLuma * protect * 0.25 * (1.0 - alpha), 0.0, 1.0);
  float fringeProtect = 1.0 - 0.18 * protect * edgeMask;
  vec3 clampedRgb = clamp(litRgb * fringeProtect, vec3(0.0), vec3(1.0));
  vec3 premulRgb = min(clampedRgb * outAlpha, vec3(outAlpha));

  gl_FragColor = vec4(premulRgb, outAlpha);
}
`;

function clamp(value, minVal, maxVal) {
  const n = Number(value);
  if (!Number.isFinite(n)) return minVal;
  return Math.max(minVal, Math.min(maxVal, n));
}

function clamp01(value) {
  return clamp(value, 0, 1);
}

/**
 * Parses a hex string (`#RRGGBB` / `#RGB`), RGB array (`[r,g,b]` in 0..1 or 0..255),
 * or `{ r, g, b }` object into a normalized `[r, g, b]` tuple in `[0, 1]`.
 */
export function parseHexRgb(input, fallback = [1, 1, 1]) {
  if (Array.isArray(input) && input.length >= 3) {
    const scale = (Number(input[0]) > 1 || Number(input[1]) > 1 || Number(input[2]) > 1) ? (1 / 255) : 1;
    return [
      clamp01(Number(input[0]) * scale),
      clamp01(Number(input[1]) * scale),
      clamp01(Number(input[2]) * scale),
    ];
  }
  if (input && typeof input === 'object' && 'r' in input && 'g' in input && 'b' in input) {
    const scale = (Number(input.r) > 1 || Number(input.g) > 1 || Number(input.b) > 1) ? (1 / 255) : 1;
    return [
      clamp01(Number(input.r) * scale),
      clamp01(Number(input.g) * scale),
      clamp01(Number(input.b) * scale),
    ];
  }
  if (typeof input === 'string') {
    const hex = input.trim().replace(/^#/, '');
    if (/^[0-9a-fA-F]{6}$/.test(hex)) {
      return [
        parseInt(hex.slice(0, 2), 16) / 255,
        parseInt(hex.slice(2, 4), 16) / 255,
        parseInt(hex.slice(4, 6), 16) / 255,
      ];
    }
    if (/^[0-9a-fA-F]{3}$/.test(hex)) {
      return [
        parseInt(hex[0] + hex[0], 16) / 255,
        parseInt(hex[1] + hex[1], 16) / 255,
        parseInt(hex[2] + hex[2], 16) / 255,
      ];
    }
  }
  return [clamp01(fallback[0] ?? 1), clamp01(fallback[1] ?? 1), clamp01(fallback[2] ?? 1)];
}

export function normalizeVec3(vec, fallback = [0, 0, 1]) {
  const x = Number(vec?.x ?? vec?.[0]);
  const y = Number(vec?.y ?? vec?.[1]);
  const z = Number(vec?.z ?? vec?.[2]);
  if (Number.isFinite(x) && Number.isFinite(y) && Number.isFinite(z)) {
    const len = Math.hypot(x, y, z);
    if (len > EPSILON) {
      return [x / len, y / len, z / len];
    }
  }
  const fx = Number(fallback[0] ?? 0);
  const fy = Number(fallback[1] ?? 0);
  const fz = Number(fallback[2] ?? 1);
  const fLen = Math.hypot(fx, fy, fz) || 1;
  return [fx / fLen, fy / fLen, fz / fLen];
}

/**
 * Decodes a tangent-space normal map RGB sample (`[0..1]`) into a unit normal `[nx, ny, nz]`.
 * Gracefully falls back to flat `[0, 0, 1]` when the normal map sample is absent.
 */
export function decodeNormalSample(rgbSample, normalStrength = 1.0) {
  if (!rgbSample || typeof rgbSample !== 'object') {
    return [0, 0, 1];
  }
  const r = Number(rgbSample.r ?? rgbSample[0]);
  const g = Number(rgbSample.g ?? rgbSample[1]);
  const b = Number(rgbSample.b ?? rgbSample[2]);
  if (!Number.isFinite(r) || !Number.isFinite(g) || !Number.isFinite(b)) {
    return [0, 0, 1];
  }
  const strength = clamp(normalStrength, 0, 2.0);
  const nx = (clamp01(r) * 2.0 - 1.0) * strength;
  const ny = (clamp01(g) * 2.0 - 1.0) * strength;
  const nz = Math.max(0.05, clamp01(b) * 2.0 - 1.0);
  return normalizeVec3([nx, ny, nz], [0, 0, 1]);
}

/**
 * Pure-JS deterministic mirror of depth-driven 2.5D mouse parallax UV displacement.
 * Returns exact `[u, v]` unchanged when depth map is absent or parallaxStrength <= 0.
 */
export function computeParallaxUv(uv, mouse = [0, 0], depthSample = null, options = {}) {
  const u = clamp01(uv?.[0] ?? 0.5);
  const v = clamp01(uv?.[1] ?? 0.5);
  const hasDepthMap = options.hasDepthMap !== undefined
    ? Boolean(options.hasDepthMap)
    : (depthSample !== null && depthSample !== undefined);
  const parallaxStrength = clamp(options.parallaxStrength ?? DEFAULT_RELIT25D_OPTIONS.parallaxStrength, 0, 0.12);
  const depthFocus = clamp01(options.depthFocus ?? DEFAULT_RELIT25D_OPTIONS.depthFocus);

  if (!hasDepthMap || depthSample === null || depthSample === undefined || !Number.isFinite(Number(depthSample)) || parallaxStrength <= EPSILON) {
    return [u, v];
  }

  const mx = clamp(mouse?.x ?? mouse?.[0] ?? 0, -1, 1);
  const my = clamp(mouse?.y ?? mouse?.[1] ?? 0, -1, 1);
  const depth = clamp01(Number(depthSample));
  const delta = (depth - depthFocus) * parallaxStrength;

  return [
    clamp01(u + mx * delta),
    clamp01(v + my * delta),
  ];
}

/**
 * Pure-JS deterministic mirror of the T-16 GLSL fragment shader (parallax + normal Lambert/Rim
 * desktop relighting + premultiplied alpha + white-backdrop protection + flat 2D fallback).
 */
export function computeRelit25dLighting(baseRgba, options = {}) {
  const r = clamp01(baseRgba?.[0] ?? 0);
  const g = clamp01(baseRgba?.[1] ?? 0);
  const b = clamp01(baseRgba?.[2] ?? 0);
  const a = clamp01(baseRgba?.[3] ?? 1);

  const opacity = clamp01(options.opacity ?? DEFAULT_RELIT25D_OPTIONS.opacity);
  const alpha = clamp01(a * opacity);

  const hasNormalMap = options.hasNormalMap !== undefined
    ? Boolean(options.hasNormalMap && options.normalSample)
    : Boolean(options.normalSample);
  const hasDepthMap = options.hasDepthMap !== undefined
    ? Boolean(options.hasDepthMap && options.depthSample !== null && options.depthSample !== undefined)
    : (options.depthSample !== null && options.depthSample !== undefined);

  const fallbackMode = hasNormalMap && hasDepthMap
    ? 'full-25d'
    : hasNormalMap
      ? 'relight-only'
      : hasDepthMap
        ? 'parallax-only'
        : 'flat-2d';

  const uv = options.uv ?? [0.5, 0.5];
  const mouse = [
    clamp(options.mouse?.x ?? options.mouse?.[0] ?? options.mouseX ?? 0, -1, 1),
    clamp(options.mouse?.y ?? options.mouse?.[1] ?? options.mouseY ?? 0, -1, 1),
  ];
  const sampledUv = computeParallaxUv(uv, mouse, options.depthSample ?? null, {
    hasDepthMap,
    parallaxStrength: options.parallaxStrength ?? DEFAULT_RELIT25D_OPTIONS.parallaxStrength,
    depthFocus: options.depthFocus ?? DEFAULT_RELIT25D_OPTIONS.depthFocus,
  });

  if (alpha <= 0.0005) {
    return {
      rgba: [0, 0, 0, 0],
      premultiplied: true,
      fallbackMode,
      sampledUv,
      parallaxOffset: [sampledUv[0] - clamp01(uv[0]), sampledUv[1] - clamp01(uv[1])],
      lambert: 1,
      rim: [0, 0, 0],
    };
  }

  let litRgb = [r, g, b];
  let rimTerm = [0, 0, 0];
  let lambert = 1.0;

  if (hasNormalMap) {
    const N = decodeNormalSample(options.normalSample, options.normalStrength ?? DEFAULT_RELIT25D_OPTIONS.normalStrength);
    const baseL = normalizeVec3(options.lightDir ?? DEFAULT_RELIT25D_OPTIONS.lightDir, DEFAULT_RELIT25D_OPTIONS.lightDir);
    const L = normalizeVec3([baseL[0] + mouse[0] * 0.25, baseL[1] + mouse[1] * 0.25, baseL[2]], [0, 0, 1]);
    const ndotl = N[0] * L[0] + N[1] * L[1] + N[2] * L[2];
    lambert = clamp01(Math.max(ndotl, 0) * 0.72 + (ndotl * 0.5 + 0.5) * 0.28);

    const lightColor = parseHexRgb(options.lightColor, DEFAULT_RELIT25D_OPTIONS.lightColor);
    const lightIntensity = clamp(options.lightIntensity ?? DEFAULT_RELIT25D_OPTIONS.lightIntensity, 0, 2.5);
    const ambientColor = parseHexRgb(options.ambientColor, DEFAULT_RELIT25D_OPTIONS.ambientColor);
    const ambientIntensity = clamp(options.ambientIntensity ?? DEFAULT_RELIT25D_OPTIONS.ambientIntensity, 0, 2.0);
    const rimColor = parseHexRgb(options.rimColor, DEFAULT_RELIT25D_OPTIONS.rimColor);
    const rimIntensity = clamp(options.rimIntensity ?? DEFAULT_RELIT25D_OPTIONS.rimIntensity, 0, 2.0);
    const rimPower = clamp(options.rimPower ?? DEFAULT_RELIT25D_OPTIONS.rimPower, 0.5, 8.0);

    const ndotv = clamp01(N[2]);
    const rimBase = Math.pow(1.0 - ndotv, rimPower);
    const rimMask = clamp01(0.35 + 0.65 * Math.max(ndotl, 0));
    const rimFactor = rimBase * rimMask * rimIntensity;
    rimTerm = [rimColor[0] * rimFactor, rimColor[1] * rimFactor, rimColor[2] * rimFactor];

    litRgb = [
      r * (ambientColor[0] * ambientIntensity + lightColor[0] * lightIntensity * lambert) + rimTerm[0],
      g * (ambientColor[1] * ambientIntensity + lightColor[1] * lightIntensity * lambert) + rimTerm[1],
      b * (ambientColor[2] * ambientIntensity + lightColor[2] * lightIntensity * lambert) + rimTerm[2],
    ];
  }

  const protect = clamp01(options.whiteBackdropProtection ?? DEFAULT_RELIT25D_OPTIONS.whiteBackdropProtection);
  const rimLuma = rimTerm[0] * 0.2126 + rimTerm[1] * 0.7152 + rimTerm[2] * 0.0722;
  const edgeMask = alpha * (1.0 - alpha) * 4.0;
  const outAlpha = clamp01(alpha + rimLuma * protect * 0.25 * (1.0 - alpha));
  const fringeProtect = 1.0 - 0.18 * protect * edgeMask;

  const outR = Math.min(clamp01(litRgb[0] * fringeProtect) * outAlpha, outAlpha);
  const outG = Math.min(clamp01(litRgb[1] * fringeProtect) * outAlpha, outAlpha);
  const outB = Math.min(clamp01(litRgb[2] * fringeProtect) * outAlpha, outAlpha);

  return {
    rgba: [outR, outG, outB, outAlpha],
    premultiplied: true,
    fallbackMode,
    sampledUv,
    parallaxOffset: [sampledUv[0] - clamp01(uv[0]), sampledUv[1] - clamp01(uv[1])],
    lambert,
    rim: rimTerm,
  };
}

/**
 * Validates a relative asset path for the single-origin virtual host (`https://stage.local/`).
 * Rejects path traversal, drive letters, protocol schemes, and null bytes.
 */
export function sanitizeSafeAssetPath(relPath) {
  if (typeof relPath !== 'string') return null;
  const trimmed = relPath.trim();
  if (!trimmed || trimmed.includes('\0') || trimmed.includes('..') || trimmed.includes(':')) {
    return null;
  }
  const normalized = trimmed.replace(/\\/g, '/').replace(/^\/+/, '');
  if (!normalized) return null;
  const segments = normalized.split('/');
  for (const seg of segments) {
    if (!seg || seg === '.' || seg === '..') return null;
  }
  return normalized.startsWith('creator/') || normalized.startsWith('models/')
    ? `https://stage.local/${normalized}`
    : `https://stage.local/creator/${normalized}`;
}

function parseBoolToken(val) {
  if (val === undefined || val === null) return undefined;
  const s = String(val).trim().toLowerCase();
  if (s === '1' || s === 'true' || s === 'on' || s === 'yes') return true;
  if (s === '0' || s === 'false' || s === 'off' || s === 'no') return false;
  return undefined;
}

/**
 * Parses `relit25d:*` host control commands (e.g. `relit25d:on?albedo=hero.png&normal=hero_n.png&depth=hero_d.png`)
 * without disturbing existing `dawn_r` / `dawn_q` control commands.
 */
export function parseRelit25DControlCommand(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const src = (raw.command && typeof raw.command === 'object') ? { ...raw, ...raw.command } : raw;
  let motion = typeof src.motionId === 'string' ? src.motionId.trim() : '';
  if (!motion.toLowerCase().startsWith('relit25d')) return null;

  const params = {};
  const parsePairs = (text) => {
    if (!text || typeof text !== 'string') return;
    for (const part of text.split(/[&;]/)) {
      const eq = part.indexOf('=');
      if (eq <= 0) continue;
      const k = part.slice(0, eq).trim().toLowerCase();
      const v = part.slice(eq + 1).trim();
      if (k) {
        try { params[k] = decodeURIComponent(v); } catch { params[k] = v; }
      }
    }
  };

  if (motion.includes('?')) {
    const idx = motion.indexOf('?');
    parsePairs(motion.slice(idx + 1));
    motion = motion.slice(0, idx).trim();
  }
  if (typeof src.workVersion === 'string' && src.workVersion.includes('=')) {
    parsePairs(src.workVersion);
  }

  const lower = motion.toLowerCase();
  let enabled;
  if (src.cancel || lower === 'relit25d:off' || lower === 'relit25d:disable') {
    enabled = false;
  } else if (lower === 'relit25d:on' || lower === 'relit25d:enable') {
    enabled = true;
  } else {
    enabled = parseBoolToken(params.enabled);
  }

  const numOrUndef = (v) => (v !== undefined && Number.isFinite(Number(v)) ? Number(v) : undefined);

  return {
    type: 'relit25d',
    enabled,
    albedoPath: params.albedo || params.portrait || undefined,
    normalPath: params.normal || params.normalmap || undefined,
    depthPath: params.depth || params.depthmap || undefined,
    clearNormal: parseBoolToken(params.clearnormal) === true,
    clearDepth: parseBoolToken(params.cleardepth) === true,
    parallaxStrength: numOrUndef(params.parallax ?? params.parallaxstrength),
    mouseX: numOrUndef(params.mousex),
    mouseY: numOrUndef(params.mousey),
    ambientColor: params.ambient ?? params.ambientcolor,
    ambientIntensity: numOrUndef(params.ambientintensity),
    lightColor: params.light ?? params.lightcolor,
    lightIntensity: numOrUndef(params.lightintensity),
    rimColor: params.rim ?? params.rimcolor,
    rimIntensity: numOrUndef(params.rimintensity),
    normalStrength: numOrUndef(params.normalstrength),
    whiteBackdropProtection: numOrUndef(params.whitebackdrop ?? params.whitebackdropprotection),
  };
}

/**
 * 1x1 flat tangent-space normal placeholder (`(0.5, 0.5, 1.0)` -> `(0, 0, 1)`).
 */
export function createNeutralNormalTexture() {
  const tex = new THREE.DataTexture(new Uint8Array([128, 128, 255, 255]), 1, 1, THREE.RGBAFormat);
  tex.minFilter = THREE.NearestFilter;
  tex.magFilter = THREE.NearestFilter;
  tex.needsUpdate = true;
  return tex;
}

/**
 * 1x1 mid-plane depth placeholder (`0.5`).
 */
export function createNeutralDepthTexture() {
  const tex = new THREE.DataTexture(new Uint8Array([128, 128, 128, 255]), 1, 1, THREE.RGBAFormat);
  tex.minFilter = THREE.NearestFilter;
  tex.magFilter = THREE.NearestFilter;
  tex.needsUpdate = true;
  return tex;
}

/**
 * 1x1 fully transparent albedo placeholder so an unbound portrait never draws a black quad.
 */
export function createTransparentFallbackTexture() {
  const tex = new THREE.DataTexture(new Uint8Array([0, 0, 0, 0]), 1, 1, THREE.RGBAFormat);
  tex.minFilter = THREE.NearestFilter;
  tex.magFilter = THREE.NearestFilter;
  tex.needsUpdate = true;
  return tex;
}

/**
 * Creates the T-16 2.5D relit portrait Three.js ShaderMaterial with neutral fallback textures
 * and strict P-08 #3 premultiplied alpha + white-backdrop protection.
 */
export function createRelit25DMaterial(options = {}) {
  const fallbackAlbedo = options.fallbackAlbedo ?? createTransparentFallbackTexture();
  const fallbackNormal = options.fallbackNormal ?? createNeutralNormalTexture();
  const fallbackDepth = options.fallbackDepth ?? createNeutralDepthTexture();
  const lightDir = normalizeVec3(options.lightDir ?? DEFAULT_RELIT25D_OPTIONS.lightDir, DEFAULT_RELIT25D_OPTIONS.lightDir);
  const lightColor = parseHexRgb(options.lightColor, DEFAULT_RELIT25D_OPTIONS.lightColor);
  const ambientColor = parseHexRgb(options.ambientColor, DEFAULT_RELIT25D_OPTIONS.ambientColor);
  const rimColor = parseHexRgb(options.rimColor, DEFAULT_RELIT25D_OPTIONS.rimColor);

  const hasAlbedo = Boolean(options.albedoTexture);
  const hasNormal = Boolean(options.normalTexture);
  const hasDepth = Boolean(options.depthTexture);

  return new THREE.ShaderMaterial({
    uniforms: {
      tAlbedo: { value: options.albedoTexture ?? fallbackAlbedo },
      tNormalMap: { value: options.normalTexture ?? fallbackNormal },
      tDepthMap: { value: options.depthTexture ?? fallbackDepth },
      uHasAlbedo: { value: hasAlbedo ? 1.0 : 0.0 },
      uHasNormalMap: { value: hasNormal ? 1.0 : 0.0 },
      uHasDepthMap: { value: hasDepth ? 1.0 : 0.0 },
      uMouse: { value: new THREE.Vector2(clamp(options.mouseX ?? 0, -1, 1), clamp(options.mouseY ?? 0, -1, 1)) },
      uParallaxStrength: { value: clamp(options.parallaxStrength ?? DEFAULT_RELIT25D_OPTIONS.parallaxStrength, 0, 0.12) },
      uDepthFocus: { value: clamp01(options.depthFocus ?? DEFAULT_RELIT25D_OPTIONS.depthFocus) },
      uLightDir: { value: new THREE.Vector3(lightDir[0], lightDir[1], lightDir[2]) },
      uLightColor: { value: new THREE.Color(lightColor[0], lightColor[1], lightColor[2]) },
      uLightIntensity: { value: clamp(options.lightIntensity ?? DEFAULT_RELIT25D_OPTIONS.lightIntensity, 0, 2.5) },
      uAmbientColor: { value: new THREE.Color(ambientColor[0], ambientColor[1], ambientColor[2]) },
      uAmbientIntensity: { value: clamp(options.ambientIntensity ?? DEFAULT_RELIT25D_OPTIONS.ambientIntensity, 0, 2.0) },
      uRimColor: { value: new THREE.Color(rimColor[0], rimColor[1], rimColor[2]) },
      uRimIntensity: { value: clamp(options.rimIntensity ?? DEFAULT_RELIT25D_OPTIONS.rimIntensity, 0, 2.0) },
      uRimPower: { value: clamp(options.rimPower ?? DEFAULT_RELIT25D_OPTIONS.rimPower, 0.5, 8.0) },
      uNormalStrength: { value: clamp(options.normalStrength ?? DEFAULT_RELIT25D_OPTIONS.normalStrength, 0, 2.0) },
      uWhiteBackdropProtection: { value: clamp01(options.whiteBackdropProtection ?? DEFAULT_RELIT25D_OPTIONS.whiteBackdropProtection) },
      uOpacity: { value: clamp01(options.opacity ?? DEFAULT_RELIT25D_OPTIONS.opacity) },
    },
    vertexShader: RELIT25D_VERTEX_SHADER,
    fragmentShader: RELIT25D_FRAGMENT_SHADER,
    side: THREE.DoubleSide,
    depthTest: true,
    depthWrite: false,
    transparent: true,
    premultipliedAlpha: true,
    blending: THREE.CustomBlending,
    blendEquation: THREE.AddEquation,
    blendSrc: THREE.OneFactor,
    blendDst: THREE.OneMinusSrcAlphaFactor,
    blendEquationAlpha: THREE.AddEquation,
    blendSrcAlpha: THREE.OneFactor,
    blendDstAlpha: THREE.OneMinusSrcAlphaFactor,
  });
}

/**
 * Manages the optional T-16 2.5D relit portrait quad in StageHost's single-sample scene.
 * Missing normal or depth maps silently degrade to flat 2D rendering without black blocks or errors.
 */
export class Relit25DPortraitController {
  constructor(options = {}) {
    this.enabled = Boolean(options.enabled);
    this._fallbackAlbedo = createTransparentFallbackTexture();
    this._fallbackNormal = createNeutralNormalTexture();
    this._fallbackDepth = createNeutralDepthTexture();
    this._ownedTextures = { albedo: null, normal: null, depth: null };
    this._loadGen = 0;
    this._scene = null;
    this._disposed = false;

    this.material = createRelit25DMaterial({
      ...options,
      fallbackAlbedo: this._fallbackAlbedo,
      fallbackNormal: this._fallbackNormal,
      fallbackDepth: this._fallbackDepth,
    });

    const width = Math.max(0.2, Number(options.planeWidth ?? 1.18) || 1.18);
    const height = Math.max(0.2, Number(options.planeHeight ?? 1.56) || 1.56);
    this.geometry = new THREE.PlaneGeometry(width, height, 1, 1);
    this.mesh = new THREE.Mesh(this.geometry, this.material);
    this.mesh.name = 'stage_relit25d_portrait';
    this.mesh.position.set(0, Number(options.centerY ?? 0.92) || 0.92, 0.05);
    this.mesh.renderOrder = 0;
    this.mesh.visible = this.enabled;
  }

  attach(scene) {
    if (this._disposed || !scene || typeof scene.add !== 'function') return;
    if (this._scene && this._scene !== scene) {
      this.detach();
    }
    this._scene = scene;
    scene.add(this.mesh);
    this.mesh.visible = this.enabled;
  }

  detach() {
    if (this._scene && typeof this._scene.remove === 'function') {
      this._scene.remove(this.mesh);
    }
    this._scene = null;
  }

  setEnabled(enabled) {
    if (this._disposed) return;
    this.enabled = Boolean(enabled);
    this.mesh.visible = this.enabled;
  }

  setMouseNormalized(x, y) {
    if (this._disposed) return;
    this.material.uniforms.uMouse.value.set(clamp(x, -1, 1), clamp(y, -1, 1));
  }

  setParallaxStrength(strength) {
    if (this._disposed) return;
    this.material.uniforms.uParallaxStrength.value = clamp(strength, 0, 0.12);
  }

  setDesktopLighting(lighting = {}) {
    if (this._disposed || !lighting) return;
    const u = this.material.uniforms;
    if (lighting.lightDir !== undefined) {
      const dir = normalizeVec3(lighting.lightDir, DEFAULT_RELIT25D_OPTIONS.lightDir);
      u.uLightDir.value.set(dir[0], dir[1], dir[2]);
    }
    if (lighting.lightColor !== undefined) {
      const c = parseHexRgb(lighting.lightColor, DEFAULT_RELIT25D_OPTIONS.lightColor);
      u.uLightColor.value.setRGB(c[0], c[1], c[2]);
    }
    if (lighting.lightIntensity !== undefined) {
      u.uLightIntensity.value = clamp(lighting.lightIntensity, 0, 2.5);
    }
    if (lighting.ambientColor !== undefined) {
      const c = parseHexRgb(lighting.ambientColor, DEFAULT_RELIT25D_OPTIONS.ambientColor);
      u.uAmbientColor.value.setRGB(c[0], c[1], c[2]);
    }
    if (lighting.ambientIntensity !== undefined) {
      u.uAmbientIntensity.value = clamp(lighting.ambientIntensity, 0, 2.0);
    }
    if (lighting.rimColor !== undefined) {
      const c = parseHexRgb(lighting.rimColor, DEFAULT_RELIT25D_OPTIONS.rimColor);
      u.uRimColor.value.setRGB(c[0], c[1], c[2]);
    }
    if (lighting.rimIntensity !== undefined) {
      u.uRimIntensity.value = clamp(lighting.rimIntensity, 0, 2.0);
    }
    if (lighting.rimPower !== undefined) {
      u.uRimPower.value = clamp(lighting.rimPower, 0.5, 8.0);
    }
    if (lighting.normalStrength !== undefined) {
      u.uNormalStrength.value = clamp(lighting.normalStrength, 0, 2.0);
    }
    if (lighting.whiteBackdropProtection !== undefined) {
      u.uWhiteBackdropProtection.value = clamp01(lighting.whiteBackdropProtection);
    }
    if (lighting.opacity !== undefined) {
      u.uOpacity.value = clamp01(lighting.opacity);
    }
  }

  setTextures({ albedoTexture, normalTexture, depthTexture, ownTextures = false } = {}) {
    if (this._disposed) return;
    const u = this.material.uniforms;

    if (albedoTexture !== undefined) {
      this._releaseOwned('albedo');
      if (albedoTexture) {
        u.tAlbedo.value = albedoTexture;
        u.uHasAlbedo.value = 1.0;
        if (ownTextures) this._ownedTextures.albedo = albedoTexture;
      } else {
        u.tAlbedo.value = this._fallbackAlbedo;
        u.uHasAlbedo.value = 0.0;
      }
    }

    if (normalTexture !== undefined) {
      this._releaseOwned('normal');
      if (normalTexture) {
        u.tNormalMap.value = normalTexture;
        u.uHasNormalMap.value = 1.0;
        if (ownTextures) this._ownedTextures.normal = normalTexture;
      } else {
        u.tNormalMap.value = this._fallbackNormal;
        u.uHasNormalMap.value = 0.0;
      }
    }

    if (depthTexture !== undefined) {
      this._releaseOwned('depth');
      if (depthTexture) {
        u.tDepthMap.value = depthTexture;
        u.uHasDepthMap.value = 1.0;
        if (ownTextures) this._ownedTextures.depth = depthTexture;
      } else {
        u.tDepthMap.value = this._fallbackDepth;
        u.uHasDepthMap.value = 0.0;
      }
    }
  }

  /**
   * Loads portrait albedo + optional normal/depth maps strictly from `https://stage.local/`.
   * Missing or unreadable normal/depth maps cleanly degrade to flat 2D without throwing.
   */
  async loadPortraitFromSafePaths({ albedoPath, normalPath, depthPath } = {}, textureLoader = null) {
    if (this._disposed) return { loaded: false, fallbackMode: this.getFallbackMode() };
    const gen = ++this._loadGen;
    const loader = textureLoader ?? new THREE.TextureLoader();

    const loadSafe = async (relPath, isColor) => {
      const url = sanitizeSafeAssetPath(relPath);
      if (!url) return null;
      try {
        const tex = await loader.loadAsync(url);
        if (gen !== this._loadGen || this._disposed) {
          tex.dispose?.();
          return null;
        }
        tex.colorSpace = isColor ? THREE.SRGBColorSpace : THREE.NoColorSpace;
        tex.wrapS = THREE.ClampToEdgeWrapping;
        tex.wrapT = THREE.ClampToEdgeWrapping;
        tex.minFilter = THREE.LinearFilter;
        tex.magFilter = THREE.LinearFilter;
        return tex;
      } catch {
        return null;
      }
    };

    const [albedoTex, normalTex, depthTex] = await Promise.all([
      albedoPath ? loadSafe(albedoPath, true) : Promise.resolve(undefined),
      normalPath ? loadSafe(normalPath, false) : Promise.resolve(normalPath === null ? null : undefined),
      depthPath ? loadSafe(depthPath, false) : Promise.resolve(depthPath === null ? null : undefined),
    ]);

    if (gen !== this._loadGen || this._disposed) {
      albedoTex?.dispose?.();
      normalTex?.dispose?.();
      depthTex?.dispose?.();
      return { loaded: false, fallbackMode: this.getFallbackMode() };
    }

    const patch = { ownTextures: true };
    if (albedoTex !== undefined) patch.albedoTexture = albedoTex;
    if (normalTex !== undefined) patch.normalTexture = normalTex;
    if (depthTex !== undefined) patch.depthTexture = depthTex;
    this.setTextures(patch);

    return {
      loaded: this.material.uniforms.uHasAlbedo.value > 0.5,
      fallbackMode: this.getFallbackMode(),
    };
  }

  applyControlCommand(cmd) {
    if (!cmd || this._disposed) return false;
    if (cmd.enabled !== undefined) this.setEnabled(cmd.enabled);
    if (cmd.parallaxStrength !== undefined) this.setParallaxStrength(cmd.parallaxStrength);
    if (cmd.mouseX !== undefined || cmd.mouseY !== undefined) {
      const cur = this.material.uniforms.uMouse.value;
      this.setMouseNormalized(cmd.mouseX ?? cur.x, cmd.mouseY ?? cur.y);
    }
    this.setDesktopLighting({
      ambientColor: cmd.ambientColor,
      ambientIntensity: cmd.ambientIntensity,
      lightColor: cmd.lightColor,
      lightIntensity: cmd.lightIntensity,
      rimColor: cmd.rimColor,
      rimIntensity: cmd.rimIntensity,
      normalStrength: cmd.normalStrength,
      whiteBackdropProtection: cmd.whiteBackdropProtection,
    });
    if (cmd.clearNormal) this.setTextures({ normalTexture: null });
    if (cmd.clearDepth) this.setTextures({ depthTexture: null });
    if (cmd.albedoPath || cmd.normalPath || cmd.depthPath) {
      void this.loadPortraitFromSafePaths({
        albedoPath: cmd.albedoPath,
        normalPath: cmd.normalPath,
        depthPath: cmd.depthPath,
      });
    }
    return true;
  }

  getFallbackMode() {
    const hasNormal = this.material.uniforms.uHasNormalMap.value > 0.5;
    const hasDepth = this.material.uniforms.uHasDepthMap.value > 0.5;
    if (hasNormal && hasDepth) return 'full-25d';
    if (hasNormal) return 'relight-only';
    if (hasDepth) return 'parallax-only';
    return 'flat-2d';
  }

  getTelemetry() {
    const u = this.material.uniforms;
    return {
      enabled: this.enabled,
      fallbackMode: this.getFallbackMode(),
      hasAlbedo: u.uHasAlbedo.value > 0.5,
      hasNormalMap: u.uHasNormalMap.value > 0.5,
      hasDepthMap: u.uHasDepthMap.value > 0.5,
      parallaxStrength: Math.round(u.uParallaxStrength.value * 10000) / 10000,
      whiteBackdropProtection: Math.round(u.uWhiteBackdropProtection.value * 1000) / 1000,
    };
  }

  _releaseOwned(slot) {
    const tex = this._ownedTextures[slot];
    if (tex && typeof tex.dispose === 'function') {
      tex.dispose();
    }
    this._ownedTextures[slot] = null;
  }

  dispose() {
    if (this._disposed) return;
    this._disposed = true;
    this._loadGen += 1;
    this.enabled = false;
    this.mesh.visible = false;
    this.detach();
    this._releaseOwned('albedo');
    this._releaseOwned('normal');
    this._releaseOwned('depth');
    this.geometry.dispose();
    this.material.dispose();
    this._fallbackAlbedo.dispose();
    this._fallbackNormal.dispose();
    this._fallbackDepth.dispose();
  }
}
