import * as THREE from 'three';

const EPSILON = 1e-4;

/**
 * T-14 Smear Frames Vertex Shader uniform declarations (~30-line GLSL vertex deformer).
 * Compatible with T-02 12fps stepped skeletal animation and P-08 #3 single-sample Z-Buffer.
 */
export const SMEAR_UNIFORM_DECL_GLSL = /* glsl */ `
uniform float uSmearEnabled;
uniform float uSmearStrength;
uniform vec3 uSmearVelocity;
uniform vec3 uSmearPivot;
uniform float uSmearMaxStretch;
uniform float uSmearSteppedHold;
`;

/**
 * Builds the ~30-line T-14 velocity-vector smear vertex deformer block replacing
 * Three.js `#include <project_vertex>` cleanly after skinning & morph targets.
 */
export function buildSmearProjectVertexGlsl(normalExpr = 'objectNormal') {
  return /* glsl */ `
vec4 mvPosition = vec4( transformed, 1.0 );
#ifdef USE_BATCHING
  mvPosition = batchingMatrix * mvPosition;
#endif
#ifdef USE_INSTANCING
  mvPosition = instanceMatrix * mvPosition;
#endif
vec4 stageSmearWorld = modelMatrix * mvPosition;
if (uSmearEnabled > 0.5 && uSmearStrength > 0.0001) {
  float smearSpeed = length(uSmearVelocity);
  if (smearSpeed > 0.0001) {
    vec3 smearDir = uSmearVelocity / smearSpeed;
    vec3 smearWorldNorm = normalize(mat3(modelMatrix) * ${normalExpr});
    float trailing = smoothstep(0.05, 0.85, max(0.0, -dot(smearWorldNorm, smearDir)));
    float lever = clamp(length(stageSmearWorld.xyz - uSmearPivot) * 1.35, 0.0, 1.0);
    float stepBoost = 1.0 + 0.35 * clamp(uSmearSteppedHold, 0.0, 1.0);
    float stretch = min(uSmearMaxStretch, smearSpeed * uSmearStrength * stepBoost)
      * trailing * mix(0.35, 1.0, lever);
    stageSmearWorld.xyz -= smearDir * stretch;
  }
}
mvPosition = viewMatrix * stageSmearWorld;
gl_Position = projectionMatrix * mvPosition;
`;
}

function clamp01(v) {
  return Math.max(0, Math.min(1, v));
}

function smoothstep(edge0, edge1, x) {
  const t = clamp01((x - edge0) / (edge1 - edge0));
  return t * t * (3 - 2 * t);
}

/**
 * Pure-JS deterministic mirror of the T-14 GLSL vertex smear offset calculation
 * for offline verification and unit testing without requiring a WebGL context.
 */
export function computeSmearVertexOffset(position, normal, velocity, pivot = [0, 0, 0], options = {}) {
  const enabled = options.enabled !== undefined ? Boolean(options.enabled) : true;
  const strength = Math.max(0, Number(options.strength ?? 0.85) || 0);
  const maxStretch = Math.max(0, Number(options.maxStretch ?? 0.42) || 0);
  const steppedHold = clamp01(Number(options.steppedHold ?? 0) || 0);

  if (!enabled || strength <= EPSILON || maxStretch <= EPSILON) {
    return [0, 0, 0];
  }

  const vx = Number(velocity?.[0] ?? 0);
  const vy = Number(velocity?.[1] ?? 0);
  const vz = Number(velocity?.[2] ?? 0);
  const speed = Math.hypot(vx, vy, vz);
  if (speed <= EPSILON) {
    return [0, 0, 0];
  }

  const dx = vx / speed;
  const dy = vy / speed;
  const dz = vz / speed;

  const nx = Number(normal?.[0] ?? 0);
  const ny = Number(normal?.[1] ?? 0);
  const nz = Number(normal?.[2] ?? 1);
  const nLen = Math.hypot(nx, ny, nz) || 1;
  const ndotv = (nx / nLen) * dx + (ny / nLen) * dy + (nz / nLen) * dz;

  const trailing = smoothstep(0.05, 0.85, Math.max(0, -ndotv));
  if (trailing <= 0) {
    return [0, 0, 0];
  }

  const px = Number(position?.[0] ?? 0) - Number(pivot?.[0] ?? 0);
  const py = Number(position?.[1] ?? 0) - Number(pivot?.[1] ?? 0);
  const pz = Number(position?.[2] ?? 0) - Number(pivot?.[2] ?? 0);
  const lever = clamp01(Math.hypot(px, py, pz) * 1.35);
  const stepBoost = 1.0 + 0.35 * steppedHold;
  const stretch = Math.min(maxStretch, speed * strength * stepBoost) * trailing * (0.35 + 0.65 * lever);

  return [-dx * stretch, -dy * stretch, -dz * stretch];
}

/**
 * Computes the T-02 12fps stepped-skeleton hold accent factor in [0, 1].
 * Peaks immediately on each stepped skeleton pose update and tapers cleanly across the hold window.
 */
export function computeSteppedHoldFactor(accumulatorSec, steppedFps = 12, steppedEnabled = false) {
  if (!steppedEnabled) return 0;
  const fps = Math.max(6, Math.min(30, Number(steppedFps) || 12));
  const stepInterval = 1.0 / fps;
  const phase = clamp01((Number(accumulatorSec) || 0) / stepInterval);
  return 1.0 - phase * 0.65;
}

/**
 * Creates shared Three.js uniforms for T-14 smear deformation.
 */
export function createSmearUniforms(initial = {}) {
  return {
    uSmearEnabled: { value: initial.enabled ? 1.0 : 0.0 },
    uSmearStrength: { value: Math.max(0, Math.min(2.0, Number(initial.strength ?? 0.85) || 0.85)) },
    uSmearVelocity: { value: new THREE.Vector3(0, 0, 0) },
    uSmearPivot: { value: new THREE.Vector3(0, 1.0, 0) },
    uSmearMaxStretch: { value: Math.max(0.02, Math.min(1.2, Number(initial.maxStretch ?? 0.42) || 0.42)) },
    uSmearSteppedHold: { value: 0.0 },
  };
}

/**
 * Injects T-14 velocity-vector smear deformation into a Three.js material via `onBeforeCompile`,
 * chaining safely with existing hooks (such as T-02 SDF face shadows) and keeping single-sample
 * Z-Buffer compatibility intact.
 */
export function patchMaterialWithSmear(material, sharedUniforms) {
  if (!material || material.userData?.stageSmearPatched || material.userData?.isStageOutline) {
    return false;
  }
  material.userData = material.userData || {};
  material.userData.stageSmearPatched = true;

  const prevCompile = material.onBeforeCompile;
  material.onBeforeCompile = (shader, renderer) => {
    if (typeof prevCompile === 'function') {
      prevCompile.call(material, shader, renderer);
    }
    shader.uniforms.uSmearEnabled = sharedUniforms.uSmearEnabled;
    shader.uniforms.uSmearStrength = sharedUniforms.uSmearStrength;
    shader.uniforms.uSmearVelocity = sharedUniforms.uSmearVelocity;
    shader.uniforms.uSmearPivot = sharedUniforms.uSmearPivot;
    shader.uniforms.uSmearMaxStretch = sharedUniforms.uSmearMaxStretch;
    shader.uniforms.uSmearSteppedHold = sharedUniforms.uSmearSteppedHold;

    const hasObjectNormal = shader.vertexShader.includes('#include <beginnormal_vertex>');
    const hasNormalAttr = hasObjectNormal || shader.vertexShader.includes('#include <normal_vertex>');
    const normalExpr = hasObjectNormal
      ? 'objectNormal'
      : (hasNormalAttr ? 'normal' : 'vec3(0.0, 0.0, 1.0)');
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', `#include <common>\n${SMEAR_UNIFORM_DECL_GLSL}`)
      .replace('#include <project_vertex>', buildSmearProjectVertexGlsl(normalExpr));
  };

  const prevCacheKey = typeof material.customProgramCacheKey === 'function'
    ? material.customProgramCacheKey.bind(material)
    : null;
  material.customProgramCacheKey = () =>
    `${prevCacheKey ? prevCacheKey() : material.type}-ftc-stage-smear-v1`;
  material.needsUpdate = true;
  return true;
}

/**
 * Dedicated translucent feather-katana smear blade material sharing the single-sample Z-Buffer
 * (depthTest: true, depthWrite: false) with Luminance-to-Alpha premultiplied remap for white backdrops.
 */
export function createSmearBladeMaterial(sharedUniforms = createSmearUniforms({ enabled: true })) {
  return new THREE.ShaderMaterial({
    uniforms: {
      uSmearEnabled: sharedUniforms.uSmearEnabled,
      uSmearStrength: sharedUniforms.uSmearStrength,
      uSmearVelocity: sharedUniforms.uSmearVelocity,
      uSmearPivot: sharedUniforms.uSmearPivot,
      uSmearMaxStretch: sharedUniforms.uSmearMaxStretch,
      uSmearSteppedHold: sharedUniforms.uSmearSteppedHold,
      uCoreColor: { value: new THREE.Color('#F5F4EF') },
      uEdgeColor: { value: new THREE.Color('#63D9E7') },
      uGoldColor: { value: new THREE.Color('#E9C782') },
      uOpacity: { value: 0.92 },
      uTrailMix: { value: 0.0 },
      uLumaToAlpha: { value: 1.0 },
    },
    vertexShader: /* glsl */ `
      ${SMEAR_UNIFORM_DECL_GLSL}
      varying vec2 vUv;
      varying float vSmearRatio;

      void main() {
        vUv = uv;
        vSmearRatio = 0.0;
        vec4 worldPos = modelMatrix * vec4(position, 1.0);
        if (uSmearEnabled > 0.5 && uSmearStrength > 0.0001) {
          float speed = length(uSmearVelocity);
          if (speed > 0.0001) {
            vec3 dir = uSmearVelocity / speed;
            vec3 worldNorm = normalize(mat3(modelMatrix) * normal);
            float trailing = smoothstep(0.05, 0.85, max(0.0, -dot(worldNorm, dir)));
            float lever = clamp(length(worldPos.xyz - uSmearPivot) * 1.35, 0.0, 1.0);
            float stepBoost = 1.0 + 0.35 * clamp(uSmearSteppedHold, 0.0, 1.0);
            float stretch = min(uSmearMaxStretch, speed * uSmearStrength * stepBoost)
              * trailing * mix(0.35, 1.0, lever);
            worldPos.xyz -= dir * stretch;
            vSmearRatio = clamp(stretch / max(0.001, uSmearMaxStretch), 0.0, 1.0);
          }
        }
        gl_Position = projectionMatrix * viewMatrix * worldPos;
      }
    `,
    fragmentShader: /* glsl */ `
      uniform vec3 uCoreColor;
      uniform vec3 uEdgeColor;
      uniform vec3 uGoldColor;
      uniform float uOpacity;
      uniform float uTrailMix;
      uniform float uLumaToAlpha;
      varying vec2 vUv;
      varying float vSmearRatio;

      void main() {
        float tipGrad = smoothstep(0.05, 0.95, vUv.y);
        float edgeMask = smoothstep(0.18, 0.48, abs(vUv.x - 0.5));
        vec3 baseCol = mix(uCoreColor, uGoldColor, tipGrad * 0.45);
        vec3 rimCol = mix(uEdgeColor, uGoldColor, 0.35 + 0.55 * vSmearRatio);
        vec3 col = mix(baseCol, rimCol, clamp(edgeMask + vSmearRatio * 0.65 + uTrailMix * 0.35, 0.0, 1.0));
        float alphaBase = uOpacity * (1.0 - vSmearRatio * 0.32);
        float luma = dot(col, vec3(0.2126, 0.7152, 0.0722));
        float peak = max(col.r, max(col.g, col.b));
        float outAlpha = uLumaToAlpha > 0.5
          ? clamp(max(alphaBase, max(luma, peak) * alphaBase), 0.0, 1.0)
          : clamp(alphaBase, 0.0, 1.0);
        gl_FragColor = vec4(col * outAlpha, outAlpha);
      }
    `,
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
 * Manages T-14 Smear Frames state, velocity latching for T-02 12fps stepped skeleton compatibility,
 * material patching, and clean toggling / reset.
 */
export class SmearFrameController {
  constructor(options = {}) {
    this.enabled = options.enabled !== undefined ? Boolean(options.enabled) : true;
    this.strength = Math.max(0, Math.min(2.0, Number(options.strength ?? 0.85) || 0.85));
    this.maxStretch = Math.max(0.02, Math.min(1.2, Number(options.maxStretch ?? 0.42) || 0.42));
    this.steppedAnimationEnabled = Boolean(options.steppedAnimationEnabled);
    this.steppedAnimationFps = Math.max(6, Math.min(30, Number(options.steppedAnimationFps ?? 12) || 12));

    this.uniforms = createSmearUniforms({
      enabled: this.enabled,
      strength: this.strength,
      maxStretch: this.maxStretch,
    });

    this._latchedVelocity = new THREE.Vector3(0, 0, 0);
    this._prevTip = null;
    this._patchedMaterialCount = 0;
  }

  attach(root) {
    if (!root || typeof root.traverse !== 'function') return 0;
    let count = 0;
    root.traverse((obj) => {
      if (!obj.isMesh || obj.userData?.isStageOutline) return;
      const mats = Array.isArray(obj.material) ? obj.material : [obj.material];
      for (const m of mats) {
        if (m && patchMaterialWithSmear(m, this.uniforms)) {
          count += 1;
        }
      }
    });
    this._patchedMaterialCount += count;
    return count;
  }

  setEnabled(enabled) {
    this.enabled = Boolean(enabled);
    this.uniforms.uSmearEnabled.value = this.enabled ? 1.0 : 0.0;
    if (!this.enabled) {
      this.uniforms.uSmearVelocity.value.set(0, 0, 0);
      this.uniforms.uSmearSteppedHold.value = 0.0;
      this._latchedVelocity.set(0, 0, 0);
    }
  }

  setStrength(strength) {
    this.strength = Math.max(0, Math.min(2.0, Number(strength) || 0));
    this.uniforms.uSmearStrength.value = this.strength;
  }

  setMaxStretch(maxStretch) {
    this.maxStretch = Math.max(0.02, Math.min(1.2, Number(maxStretch) || 0.42));
    this.uniforms.uSmearMaxStretch.value = this.maxStretch;
  }

  setSteppedAnimation(enabled, fps = 12) {
    this.steppedAnimationEnabled = Boolean(enabled);
    this.steppedAnimationFps = Math.max(6, Math.min(30, Number(fps) || 12));
    if (!this.steppedAnimationEnabled) {
      this.uniforms.uSmearSteppedHold.value = 0.0;
    }
  }

  /**
   * Explicitly drives velocity and pivot from deterministic timeline motion curves.
   */
  setVelocity(vx, vy, vz, pivot = null, steppedAccumulatorSec = 0) {
    if (!this.enabled) {
      this.uniforms.uSmearVelocity.value.set(0, 0, 0);
      this.uniforms.uSmearSteppedHold.value = 0.0;
      return;
    }
    this._latchedVelocity.set(Number(vx) || 0, Number(vy) || 0, Number(vz) || 0);
    this.uniforms.uSmearVelocity.value.copy(this._latchedVelocity);
    if (pivot) {
      this.uniforms.uSmearPivot.value.set(
        Number(pivot.x ?? pivot[0] ?? 0),
        Number(pivot.y ?? pivot[1] ?? 0),
        Number(pivot.z ?? pivot[2] ?? 0)
      );
    }
    this.uniforms.uSmearSteppedHold.value = computeSteppedHoldFactor(
      steppedAccumulatorSec,
      this.steppedAnimationFps,
      this.steppedAnimationEnabled
    );
  }

  /**
   * Updates velocity from sampled blade-tip world positions.
   * When 12fps stepped animation is active, velocity is updated on skeleton steps and latched
   * smoothly across held display frames so smear frames never flicker to zero between steps.
   */
  updateFromPose(tipPos, pivotPos, dtSec, steppedDidAdvance = true, steppedAccumulatorSec = 0) {
    if (!this.enabled || !tipPos) {
      this.uniforms.uSmearVelocity.value.set(0, 0, 0);
      this.uniforms.uSmearSteppedHold.value = 0.0;
      return;
    }

    const tx = Number(tipPos.x ?? tipPos[0] ?? 0);
    const ty = Number(tipPos.y ?? tipPos[1] ?? 0);
    const tz = Number(tipPos.z ?? tipPos[2] ?? 0);

    if (pivotPos) {
      this.uniforms.uSmearPivot.value.set(
        Number(pivotPos.x ?? pivotPos[0] ?? 0),
        Number(pivotPos.y ?? pivotPos[1] ?? 0),
        Number(pivotPos.z ?? pivotPos[2] ?? 0)
      );
    }

    if (!this.steppedAnimationEnabled || steppedDidAdvance) {
      const safeDt = Math.max(0.001, Number(dtSec) || (1 / 60));
      if (this._prevTip) {
        this._latchedVelocity.set(
          (tx - this._prevTip.x) / safeDt,
          (ty - this._prevTip.y) / safeDt,
          (tz - this._prevTip.z) / safeDt
        );
      } else {
        this._prevTip = new THREE.Vector3(tx, ty, tz);
        this._latchedVelocity.set(0, 0, 0);
      }
      this._prevTip.set(tx, ty, tz);
    }

    const hold = computeSteppedHoldFactor(
      steppedAccumulatorSec,
      this.steppedAnimationFps,
      this.steppedAnimationEnabled
    );
    this.uniforms.uSmearSteppedHold.value = hold;
    this.uniforms.uSmearVelocity.value.copy(this._latchedVelocity);
  }

  reset() {
    this._prevTip = null;
    this._latchedVelocity.set(0, 0, 0);
    this.uniforms.uSmearVelocity.value.set(0, 0, 0);
    this.uniforms.uSmearSteppedHold.value = 0.0;
  }

  getTelemetry() {
    const v = this.uniforms.uSmearVelocity.value;
    return {
      enabled: this.enabled,
      strength: this.strength,
      maxStretch: this.maxStretch,
      speed: Math.round(Math.hypot(v.x, v.y, v.z) * 1000) / 1000,
      steppedHold: Math.round(this.uniforms.uSmearSteppedHold.value * 1000) / 1000,
      patchedMaterials: this._patchedMaterialCount,
    };
  }

  dispose() {
    this.setEnabled(false);
    this.reset();
  }
}
