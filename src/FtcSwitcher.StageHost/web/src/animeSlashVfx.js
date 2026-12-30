import * as THREE from 'three';

/**
 * High-craft parametric anime sword-aura & crescent slash VFX engine.
 *
 * Replaces crude flat cylinders with sculpted razor-tapered crescent blade-wave meshes,
 * HDR cel-shaded ink-streak energy shaders (feeding Selective Bloom), directional impact
 * sparks, and full real-time parameterization for the Fine-Grained Skill Workshop:
 * - Orientation: pitchDeg, yawDeg, rollDeg (horizontal, vertical, diagonal, X-cross, 3-sword)
 * - Scale & Shape: radius, arcDeg, thickness, slashCount (1..3)
 * - Kinematics: travelSpeed (0 = anchored melee arc, >0 = flying sword-aura projectile!)
 * - Palette & Glow: coreColor, primaryColor, accentColor, bloomBoost
 *
 * Strictly honors P-08 #3 single-sample Z-Buffer (depthTest: true, depthWrite: false),
 * Luminance-to-Alpha premultiplied blending, and dark anime ink-rim protection on #FFFFFF desktops.
 */

export const DEFAULT_SLASH_STYLE = Object.freeze({
  pitchDeg: 0,
  yawDeg: 0,
  rollDeg: -24,
  radius: 1.05,
  arcDeg: 175,
  thickness: 0.34,
  travelSpeed: 0.0,
  slashCount: 1,
  coreColor: '#ffffff',
  primaryColor: '#56e8ff',
  accentColor: '#ffd46b',
  bloomBoost: 1.75,
  flowSpeed: 10.5,
  originY: 0.96,
});

function buildTaperedCrescentGeometry(radialSegs = 48, widthSegs = 6) {
  // Unit crescent in XZ plane: angle u in [0..1] maps [-0.5..0.5] * arcRad (morphed in vertex shader!)
  // v in [0..1]: 0 = inner trailing edge, 1 = sharp outer leading blade edge
  const vertCount = (radialSegs + 1) * (widthSegs + 1);
  const positions = new Float32Array(vertCount * 3);
  const uvs = new Float32Array(vertCount * 2);
  const indices = [];

  let pIdx = 0;
  let uIdx = 0;
  for (let i = 0; i <= radialSegs; i++) {
    const u = i / radialSegs;
    for (let j = 0; j <= widthSegs; j++) {
      const v = j / widthSegs;
      // Store parametric (u, v) in position.xy so vertex shader shapes exact radius/arc/thickness dynamically
      positions[pIdx++] = u;
      positions[pIdx++] = v;
      positions[pIdx++] = 0;
      uvs[uIdx++] = u;
      uvs[uIdx++] = v;
    }
  }

  const rowStride = widthSegs + 1;
  for (let i = 0; i < radialSegs; i++) {
    for (let j = 0; j < widthSegs; j++) {
      const a = i * rowStride + j;
      const b = a + rowStride;
      const c = b + 1;
      const d = a + 1;
      indices.push(a, b, c, a, c, d);
    }
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(positions, 3));
  geo.setAttribute('uv', new THREE.BufferAttribute(uvs, 2));
  geo.setIndex(indices);
  return geo;
}

function createAnimeSlashMaterial() {
  return new THREE.ShaderMaterial({
    uniforms: {
      uTime: { value: 0 },
      uProgress: { value: 0.5 },
      uIntensity: { value: 0.0 },
      uRadius: { value: 1.05 },
      uArcRad: { value: (175 * Math.PI) / 180 },
      uThickness: { value: 0.34 },
      uFlowSpeed: { value: 10.5 },
      uBloomBoost: { value: 1.75 },
      uCoreColor: { value: new THREE.Color('#ffffff') },
      uPrimaryColor: { value: new THREE.Color('#56e8ff') },
      uAccentColor: { value: new THREE.Color('#ffd46b') },
      uLumaToAlpha: { value: 1.0 },
      uDarkUnderlayStrength: { value: 0.42 },
    },
    vertexShader: /* glsl */ `
      uniform float uTime;
      uniform float uProgress;
      uniform float uRadius;
      uniform float uArcRad;
      uniform float uThickness;
      varying vec2 vUv;
      varying float vTipMask;

      void main() {
        float u = position.x; // 0..1 along arc from tail to head
        float v = position.y; // 0 = inner trailing, 1 = sharp outer leading edge
        vUv = vec2(u, v);

        // Razor-sharp crescent taper: needle tips at u=0 and u=1, bold sweep near leading front (u ~ 0.65)
        float env = pow(sin(clamp(u, 0.0, 1.0) * 3.14159265), 0.72);
        float frontWeight = mix(0.62, 1.18, smoothstep(0.15, 0.78, u));
        float widthHere = uThickness * env * frontWeight;
        vTipMask = env;

        // Sweeping angle around Y axis, centered facing +Z toward viewer/target
        float angle = (u - 0.5) * uArcRad + (uProgress - 0.5) * 0.45;
        float rOuter = uRadius * (0.94 + 0.08 * sin(u * 3.14159265));
        float r = max(0.08, rOuter - (1.0 - v) * widthHere);

        // Subtle dynamic wave curl along the trailing edge so it reads as living 3D anime air-pressure
        float curlY = (1.0 - v) * sin(u * 9.0 - uTime * 14.0) * 0.035 * env;
        vec3 localPos = vec3(sin(angle) * r, curlY, cos(angle) * r);

        gl_Position = projectionMatrix * modelViewMatrix * vec4(localPos, 1.0);
      }
    `,
    fragmentShader: /* glsl */ `
      uniform float uTime;
      uniform float uProgress;
      uniform float uIntensity;
      uniform float uFlowSpeed;
      uniform float uBloomBoost;
      uniform vec3 uCoreColor;
      uniform vec3 uPrimaryColor;
      uniform vec3 uAccentColor;
      uniform float uLumaToAlpha;
      uniform float uDarkUnderlayStrength;
      varying vec2 vUv;
      varying float vTipMask;

      float hash21(vec2 p) {
        p = fract(p * vec2(123.34, 456.21));
        p += dot(p, p + 45.32);
        return fract(p.x * p.y);
      }

      float noise(vec2 p) {
        vec2 i = floor(p);
        vec2 f = fract(p);
        f = f * f * (3.0 - 2.0 * f);
        float a = hash21(i);
        float b = hash21(i + vec2(1.0, 0.0));
        float c = hash21(i + vec2(0.0, 1.0));
        float d = hash21(i + vec2(1.0, 1.0));
        return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
      }

      void main() {
        if (uIntensity <= 0.005) discard;
        float u = vUv.x;
        float v = vUv.y;

        // Animated cel-shaded anime ink streaks flowing radially along the blade arc
        float streak1 = noise(vec2(u * 14.0 - uTime * uFlowSpeed * 0.55, v * 5.0));
        float streak2 = noise(vec2(u * 26.0 - uTime * uFlowSpeed * 0.9, v * 9.0 + 3.1));
        float wisps = streak1 * 0.65 + streak2 * 0.35;

        // Dissolve trailing tail into sharp anime energy wisps
        float trailMask = smoothstep(0.06 + (1.0 - uIntensity) * 0.32, 0.52, v + wisps * 0.34 - 0.14);
        // Razor sharp outer leading blade edge
        float leadingEdge = smoothstep(0.76, 0.97, v) * smoothstep(1.0, 0.96, v + 0.02);
        float innerCore = smoothstep(0.55, 0.92, v);

        // Tip fade & sweep wipe-in/out
        float headFade = smoothstep(0.0, 0.12, u) * (1.0 - smoothstep(0.86, 1.0, u));
        float shape = trailMask * headFade * smoothstep(0.02, 0.25, vTipMask);
        if (shape <= 0.015) discard;

        // Cel-quantized 3-step anime color ramp (accent outer wash -> vibrant primary -> white-hot HDR edge)
        float celBand = smoothstep(0.22, 0.32, v + wisps * 0.16) * 0.5
                      + smoothstep(0.60, 0.70, v + wisps * 0.10) * 0.5;
        vec3 bodyCol = mix(uAccentColor, uPrimaryColor, clamp(celBand, 0.0, 1.0));
        vec3 col = mix(bodyCol, uCoreColor * uBloomBoost, clamp(leadingEdge * 0.95 + innerCore * 0.45, 0.0, 1.0));
        // Boost primary slightly into HDR (>1.0) so Selective Bloom creates a crisp anime aura halo
        col *= mix(1.05, uBloomBoost, clamp(leadingEdge + innerCore * 0.35, 0.0, 1.0));

        // Dark anime ink silhouette rim along the outer border for crisp contrast on white desktops
        float rimBand = smoothstep(0.02, 0.18, shape) * (1.0 - smoothstep(0.32, 0.65, shape));
        vec3 inkRim = vec3(0.04, 0.07, 0.14) * rimBand * uDarkUnderlayStrength * uIntensity;

        float baseAlpha = clamp(shape * uIntensity * 0.96, 0.0, 0.98);
        float luma = dot(min(col, vec3(1.5)), vec3(0.2126, 0.7152, 0.0722));
        float outAlpha = uLumaToAlpha > 0.5
          ? clamp(max(baseAlpha, clamp(luma * 0.55, 0.0, 0.96)), 0.0, 0.98)
          : baseAlpha;

        vec3 outRgb = col * baseAlpha + inkRim;
        gl_FragColor = vec4(outRgb, outAlpha);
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
 * Manages up to 3 layered anime crescent slashes (single / X-cross / 3-sword Santoryu)
 * + tangential impact spark streaks + optional flying sword-aura travel.
 */
export class AnimeSlashVfxSystem {
  constructor(scene) {
    this.scene = scene;
    this.root = new THREE.Group();
    this.root.name = 'aether_anime_slash_vfx';
    this.root.visible = false;
    this.scene.add(this.root);

    this.geometry = buildTaperedCrescentGeometry(48, 6);
    this.layers = [];
    for (let i = 0; i < 3; i++) {
      const mat = createAnimeSlashMaterial();
      const mesh = new THREE.Mesh(this.geometry, mat);
      mesh.name = `anime_slash_arc_${i}`;
      mesh.frustumCulled = false;
      mesh.renderOrder = 5 + i;
      mesh.visible = false;
      this.root.add(mesh);
      this.layers.push({ mesh, mat });
    }

    // Elongated anime impact spark burst (28 sparks)
    this.sparkCount = 28;
    const sparkPos = new Float32Array(this.sparkCount * 3);
    const sparkSeed = new Float32Array(this.sparkCount * 3);
    for (let i = 0; i < this.sparkCount; i++) {
      const a = (i / this.sparkCount) * Math.PI * 2;
      sparkSeed[i * 3] = Math.cos(a);
      sparkSeed[i * 3 + 1] = ((i * 37) % 100) / 100 - 0.5;
      sparkSeed[i * 3 + 2] = Math.sin(a);
    }
    this.sparkGeo = new THREE.BufferGeometry();
    this.sparkGeo.setAttribute('position', new THREE.BufferAttribute(sparkPos, 3));
    this.sparkGeo.setAttribute('aSeed', new THREE.BufferAttribute(sparkSeed, 3));
    this.sparkMat = new THREE.ShaderMaterial({
      uniforms: {
        uTime: { value: 0 },
        uIntensity: { value: 0 },
        uRadius: { value: 1.05 },
        uColor: { value: new THREE.Color('#ffe48a') },
        uCoreColor: { value: new THREE.Color('#ffffff') },
        uPixelRatio: { value: 1 },
      },
      vertexShader: /* glsl */ `
        attribute vec3 aSeed;
        uniform float uTime;
        uniform float uIntensity;
        uniform float uRadius;
        uniform float uPixelRatio;
        varying float vLife;
        void main() {
          float phase = fract(uTime * 1.9 + abs(aSeed.y) * 3.7);
          vLife = 1.0 - phase;
          float r = uRadius * (0.65 + phase * 0.95);
          vec3 p = vec3(aSeed.x * r, aSeed.y * 0.85 + phase * 0.25, aSeed.z * r);
          vec4 mv = modelViewMatrix * vec4(p, 1.0);
          gl_PointSize = clamp((5.0 + 10.0 * vLife) * uIntensity * uPixelRatio * (2.6 / max(0.6, -mv.z)), 1.5, 28.0);
          gl_Position = projectionMatrix * mv;
        }
      `,
      fragmentShader: /* glsl */ `
        uniform float uIntensity;
        uniform vec3 uColor;
        uniform vec3 uCoreColor;
        varying float vLife;
        void main() {
          vec2 p = gl_PointCoord * 2.0 - 1.0;
          // Diamond star-spark silhouette (much crisper & more anime than round blobs)
          float d = abs(p.x) * 1.35 + abs(p.y) * 0.85;
          if (d > 1.0) discard;
          float core = pow(1.0 - d, 2.2);
          float a = clamp(core * vLife * uIntensity, 0.0, 0.95);
          vec3 col = mix(uColor, uCoreColor * 1.9, core);
          gl_FragColor = vec4(col * a, a);
        }
      `,
      transparent: true,
      depthTest: true,
      depthWrite: false,
      premultipliedAlpha: true,
      blending: THREE.CustomBlending,
      blendEquation: THREE.AddEquation,
      blendSrc: THREE.OneFactor,
      blendDst: THREE.OneMinusSrcAlphaFactor,
    });
    this.sparkPoints = new THREE.Points(this.sparkGeo, this.sparkMat);
    this.sparkPoints.frustumCulled = false;
    this.sparkPoints.renderOrder = 8;
    this.root.add(this.sparkPoints);

    // User-tunable custom parameters (used by Skill Workshop & voice commands)
    this.customStyle = { ...DEFAULT_SLASH_STYLE };
    this.customTriggerActive = false;
    this.customTriggerAge = 0;
    this.customTriggerDuration = 0.65;
    this._forwardVec = new THREE.Vector3();
    this._euler = new THREE.Euler(0, 0, 0, 'YXZ');
  }

  setPixelRatio(pr) {
    this.sparkMat.uniforms.uPixelRatio.value = pr || 1;
  }

  setLumaToAlpha(enabled) {
    const val = enabled ? 1.0 : 0.0;
    for (const l of this.layers) l.mat.uniforms.uLumaToAlpha.value = val;
  }

  setCustomStyle(params = {}) {
    if (!params || typeof params !== 'object') return;
    const num = (k, lo, hi) => {
      if (params[k] !== undefined && Number.isFinite(Number(params[k]))) {
        this.customStyle[k] = Math.max(lo, Math.min(hi, Number(params[k])));
      }
    };
    num('pitchDeg', -90, 90);
    num('yawDeg', -180, 180);
    num('rollDeg', -180, 180);
    num('radius', 0.45, 2.8);
    num('arcDeg', 55, 340);
    num('thickness', 0.06, 0.85);
    num('travelSpeed', 0, 6.0);
    num('slashCount', 1, 3);
    num('bloomBoost', 0.8, 2.8);
    num('flowSpeed', 2.0, 24.0);
    num('originY', 0.35, 1.65);
    this.customStyle.slashCount = Math.round(this.customStyle.slashCount);
    if (typeof params.coreColor === 'string' && /^#[0-9a-fA-F]{6}$/.test(params.coreColor)) {
      this.customStyle.coreColor = params.coreColor;
    }
    if (typeof params.primaryColor === 'string' && /^#[0-9a-fA-F]{6}$/.test(params.primaryColor)) {
      this.customStyle.primaryColor = params.primaryColor;
    }
    if (typeof params.accentColor === 'string' && /^#[0-9a-fA-F]{6}$/.test(params.accentColor)) {
      this.customStyle.accentColor = params.accentColor;
    }
  }

  triggerCustomSlash(params = {}, durationSec = 0.68) {
    this.setCustomStyle(params);
    this.customTriggerActive = true;
    this.customTriggerAge = 0;
    this.customTriggerDuration = Math.max(0.2, Math.min(3.0, Number(durationSec) || 0.68));
  }

  cancel() {
    this.customTriggerActive = false;
    this.customTriggerAge = 0;
    this.root.visible = false;
    for (const l of this.layers) {
      l.mesh.visible = false;
      l.mat.uniforms.uIntensity.value = 0;
    }
    this.sparkMat.uniforms.uIntensity.value = 0;
  }

  update(dtSec, elapsedSec, perfSample, visible3d = true, anchorY = 0.96) {
    if (!visible3d) {
      this.root.visible = false;
      return;
    }

    let intensity = 0;
    let progress = 0.5;
    let style = this.customStyle;
    let travelDist = 0;

    if (this.customTriggerActive) {
      this.customTriggerAge += Math.max(0, dtSec);
      if (this.customTriggerAge >= this.customTriggerDuration) {
        this.customTriggerActive = false;
      } else {
        progress = this.customTriggerAge / this.customTriggerDuration;
        // Fast punch-in, sharp peak, crisp fade-out
        intensity = Math.sin(Math.pow(progress, 0.55) * Math.PI);
        travelDist = this.customStyle.travelSpeed * this.customTriggerAge;
      }
    } else if (perfSample && perfSample.active && !perfSample.cancelled) {
      const rawSlash = Math.max(perfSample.vfx.slashIntensity || 0, (perfSample.vfx.windArcIntensity || 0) * 0.72);
      if (rawSlash > 0.08) {
        intensity = Math.min(1.0, rawSlash * 1.12);
        // Derive dramatic distinct anime slash planes per combo step / ultimate
        if (perfSample.workId === 'dawn_q') {
          const step = perfSample.comboStep;
          if (step === 0) {
            style = { ...this.customStyle, pitchDeg: -8, yawDeg: 10, rollDeg: -22, radius: 1.02, arcDeg: 185, thickness: 0.30, slashCount: 1 };
          } else if (step === 1) {
            style = { ...this.customStyle, pitchDeg: 14, yawDeg: -14, rollDeg: 34, radius: 1.08, arcDeg: 195, thickness: 0.32, slashCount: 1 };
          } else {
            style = { ...this.customStyle, pitchDeg: -24, yawDeg: 0, rollDeg: 78, radius: 1.24, arcDeg: 210, thickness: 0.40, slashCount: 2, accentColor: '#ffcf6e' };
          }
          progress = Math.min(1, (perfSample.comboStepLocalUs || 0) / 650_000);
        } else {
          // 《一羽破晓》 R Ultimate: dramatic diagonal sky-cleaving crescent + golden cross flash at impact
          const isPostImpact = perfSample.masterUs >= 2_820_000;
          style = {
            ...this.customStyle,
            pitchDeg: isPostImpact ? -12 : 6,
            yawDeg: isPostImpact ? 6 : -12,
            rollDeg: isPostImpact ? -34 : 18,
            radius: isPostImpact ? 1.38 : 1.06,
            arcDeg: isPostImpact ? 235 : 190,
            thickness: isPostImpact ? 0.44 : 0.24,
            slashCount: isPostImpact ? 2 : 1,
            primaryColor: isPostImpact ? '#69f0ff' : '#52d6ff',
            accentColor: isPostImpact ? '#ffd978' : '#b8f3ff',
            bloomBoost: isPostImpact ? 2.1 : 1.55,
          };
          progress = perfSample.progress || 0.5;
        }
      }
    }

    if (intensity <= 0.02) {
      this.root.visible = false;
      return;
    }

    this.root.visible = true;
    const baseY = Number.isFinite(style.originY) ? style.originY : anchorY;
    this._euler.set(
      THREE.MathUtils.degToRad(style.pitchDeg),
      THREE.MathUtils.degToRad(style.yawDeg),
      THREE.MathUtils.degToRad(style.rollDeg),
      'YXZ'
    );
    this._forwardVec.set(0, 0, 1).applyEuler(this._euler);
    this.root.position.set(
      this._forwardVec.x * travelDist,
      baseY + this._forwardVec.y * travelDist,
      0.16 + this._forwardVec.z * travelDist
    );
    this.root.rotation.copy(this._euler);

    const count = Math.max(1, Math.min(3, style.slashCount || 1));
    const arcRad = THREE.MathUtils.degToRad(style.arcDeg || 175);
    for (let i = 0; i < 3; i++) {
      const layer = this.layers[i];
      const active = i < count;
      layer.mesh.visible = active;
      if (!active) continue;

      const u = layer.mat.uniforms;
      u.uTime.value = elapsedSec;
      u.uProgress.value = progress;
      u.uIntensity.value = intensity * (i === 0 ? 1.0 : 0.82);
      u.uRadius.value = style.radius * (i === 0 ? 1.0 : (i === 1 ? 0.90 : 1.12));
      u.uArcRad.value = arcRad;
      u.uThickness.value = style.thickness * (i === 0 ? 1.0 : 0.78);
      u.uFlowSpeed.value = style.flowSpeed || 10.5;
      u.uBloomBoost.value = style.bloomBoost || 1.75;
      u.uCoreColor.value.set(style.coreColor || '#ffffff');
      u.uPrimaryColor.value.set(style.primaryColor || '#56e8ff');
      u.uAccentColor.value.set(style.accentColor || '#ffd46b');

      // Layer offsets: 1 = clean single arc, 2 = dynamic X-cross slash, 3 = Santoryu triple-blade wave
      if (i === 0) {
        layer.mesh.rotation.set(0, 0, 0);
        layer.mesh.position.set(0, 0, 0);
      } else if (i === 1) {
        layer.mesh.rotation.set(0.14, 0.08, count === 2 ? Math.PI * 0.48 : 0.36);
        layer.mesh.position.set(0, 0.04, 0.04);
      } else {
        layer.mesh.rotation.set(-0.16, -0.08, -0.36);
        layer.mesh.position.set(0, -0.04, 0.08);
      }
    }

    this.sparkMat.uniforms.uTime.value = elapsedSec;
    this.sparkMat.uniforms.uIntensity.value = intensity;
    this.sparkMat.uniforms.uRadius.value = style.radius;
    this.sparkMat.uniforms.uColor.value.set(style.accentColor || '#ffe48a');
    this.sparkMat.uniforms.uCoreColor.value.set(style.coreColor || '#ffffff');
  }

  getTelemetry() {
    return {
      active: this.root.visible,
      customTriggerActive: this.customTriggerActive,
      style: { ...this.customStyle },
    };
  }

  dispose() {
    if (this.root.parent) this.root.parent.remove(this.root);
    this.geometry.dispose();
    for (const l of this.layers) l.mat.dispose();
    this.sparkGeo.dispose();
    this.sparkMat.dispose();
  }
}
