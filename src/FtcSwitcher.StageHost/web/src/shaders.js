import * as THREE from 'three';

const FULLSCREEN_VERTEX = /* glsl */ `
  varying vec2 vUv;
  void main() {
    vUv = uv;
    gl_Position = vec4(position.xy, 0.0, 1.0);
  }
`;

/**
 * Alpha-preserving FXAA pass (P-08 #3) over a single-sample RGBA render target.
 * Includes alpha in the edge-luma metric so transparent silhouettes antialias smoothly
 * against both white and black DWM backdrops, then converts linear premultiplied RGB to
 * sRGB premultiplied RGB without introducing dark/light fringes.
 */
export function createFxaaPassMaterial() {
  return new THREE.ShaderMaterial({
    uniforms: {
      tDiffuse: { value: null },
      uResolution: { value: new THREE.Vector2(1 / 512, 1 / 608) },
      uFxaaEnabled: { value: 1.0 },
      uEncodeSrgb: { value: 1.0 },
      uFlashOverlay: { value: 0.0 },
      uSilhouetteContrast: { value: 0.0 },
    },
    vertexShader: FULLSCREEN_VERTEX,
    fragmentShader: /* glsl */ `
      uniform sampler2D tDiffuse;
      uniform vec2 uResolution;
      uniform float uFxaaEnabled;
      uniform float uEncodeSrgb;
      uniform float uFlashOverlay;
      uniform float uSilhouetteContrast;
      varying vec2 vUv;

      float fxaaLuma(vec4 rgba) {
        return dot(rgba.rgb, vec3(0.2126, 0.7152, 0.0722)) + rgba.a * 0.5;
      }

      vec3 linearChannelToSrgb(vec3 c) {
        vec3 clamped = max(c, vec3(0.0));
        vec3 lo = clamped * 12.92;
        vec3 hi = 1.055 * pow(clamped, vec3(1.0 / 2.4)) - 0.055;
        return mix(lo, hi, step(vec3(0.0031308), clamped));
      }

      vec4 toPremulOutput(vec4 premulLinear) {
        float a = clamp(premulLinear.a, 0.0, 1.0);
        if (a <= 1e-4) return vec4(0.0);
        vec3 straight = premulLinear.rgb / a;
        vec3 outRgb = uEncodeSrgb > 0.5 ? linearChannelToSrgb(straight) : straight;
        if (uSilhouetteContrast > 0.001) {
          float lum = dot(outRgb, vec3(0.2126, 0.7152, 0.0722));
          vec3 sil = mix(vec3(0.05, 0.08, 0.16), vec3(0.96, 0.98, 1.0), smoothstep(0.32, 0.82, lum));
          outRgb = mix(outRgb, sil, clamp(uSilhouetteContrast, 0.0, 0.75));
        }
        if (uFlashOverlay > 0.001) {
          outRgb = mix(outRgb, vec3(1.0, 0.97, 0.90), clamp(uFlashOverlay, 0.0, 0.78));
        }
        outRgb = clamp(outRgb, vec3(0.0), vec3(1.0));
        return vec4(outRgb * a, a);
      }

      void main() {
        vec4 cM = texture2D(tDiffuse, vUv);
        if (uFxaaEnabled < 0.5) {
          gl_FragColor = toPremulOutput(cM);
          return;
        }

        vec2 inv = uResolution;
        vec4 cNW = texture2D(tDiffuse, vUv + vec2(-1.0, -1.0) * inv);
        vec4 cNE = texture2D(tDiffuse, vUv + vec2( 1.0, -1.0) * inv);
        vec4 cSW = texture2D(tDiffuse, vUv + vec2(-1.0,  1.0) * inv);
        vec4 cSE = texture2D(tDiffuse, vUv + vec2( 1.0,  1.0) * inv);

        float lM  = fxaaLuma(cM);
        float lNW = fxaaLuma(cNW);
        float lNE = fxaaLuma(cNE);
        float lSW = fxaaLuma(cSW);
        float lSE = fxaaLuma(cSE);

        float lMin = min(lM, min(min(lNW, lNE), min(lSW, lSE)));
        float lMax = max(lM, max(max(lNW, lNE), max(lSW, lSE)));
        float lRange = lMax - lMin;

        if (lRange < max(0.0312, lMax * 0.125)) {
          gl_FragColor = toPremulOutput(cM);
          return;
        }

        vec2 dir;
        dir.x = -((lNW + lNE) - (lSW + lSE));
        dir.y =  ((lNW + lSW) - (lNE + lSE));

        float dirReduce = max((lNW + lNE + lSW + lSE) * 0.03125, 0.0078125);
        float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
        dir = clamp(dir * rcpDirMin, vec2(-8.0), vec2(8.0)) * inv;

        vec4 rgbaA = 0.5 * (
          texture2D(tDiffuse, vUv + dir * (1.0 / 3.0 - 0.5)) +
          texture2D(tDiffuse, vUv + dir * (2.0 / 3.0 - 0.5))
        );
        vec4 rgbaB = rgbaA * 0.5 + 0.25 * (
          texture2D(tDiffuse, vUv + dir * -0.5) +
          texture2D(tDiffuse, vUv + dir *  0.5)
        );

        float lB = fxaaLuma(rgbaB);
        vec4 chosen = (lB < lMin || lB > lMax) ? rgbaA : rgbaB;
        gl_FragColor = toPremulOutput(chosen);
      }
    `,
    depthTest: false,
    depthWrite: false,
    transparent: false,
    blending: THREE.NoBlending,
  });
}

/**
 * 9-tap max-alpha downsample shader for the 64x64 async hit-mask target (P-08 #4)
 * so thin hair strands / outlines are not silently dropped during downsampling.
 */
export function createMaskDownsampleMaterial() {
  return new THREE.ShaderMaterial({
    uniforms: {
      tDiffuse: { value: null },
      uTexelStep: { value: new THREE.Vector2(1 / 64, 1 / 64) },
    },
    vertexShader: FULLSCREEN_VERTEX,
    fragmentShader: /* glsl */ `
      uniform sampler2D tDiffuse;
      uniform vec2 uTexelStep;
      varying vec2 vUv;

      void main() {
        vec2 s = uTexelStep * 0.45;
        float a = texture2D(tDiffuse, vUv).a;
        a = max(a, texture2D(tDiffuse, vUv + vec2(-s.x, 0.0)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2( s.x, 0.0)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2(0.0, -s.y)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2(0.0,  s.y)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2(-s.x, -s.y)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2( s.x, -s.y)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2(-s.x,  s.y)).a);
        a = max(a, texture2D(tDiffuse, vUv + vec2( s.x,  s.y)).a);
        gl_FragColor = vec4(a, a, a, a);
      }
    `,
    depthTest: false,
    depthWrite: false,
    transparent: false,
    blending: THREE.NoBlending,
  });
}

/**
 * Dual-layer additive particle shader pair (P-08 #3):
 * - darkUnderlayMaterial: soft dark backing halo protecting visibility on #FFFFFF white windows.
 * - lumaParticleMaterial: Luminance-to-Alpha premultiplied remap (behaves like additive on black,
 *   retains saturation & opacity on pure white DWM surfaces).
 * Both share the single-sample Z-Buffer (depthTest: true, depthWrite: false).
 */
export function createAdditiveParticleMaterials() {
  const particleVertex = /* glsl */ `
    attribute float aSize;
    attribute float aPhase;
    attribute vec3 aColor;
    uniform float uTime;
    uniform float uScale;
    uniform float uPixelRatio;
    varying vec3 vColor;
    varying float vPulse;

    void main() {
      vColor = aColor;
      vPulse = 0.7 + 0.3 * sin(uTime * 3.1 + aPhase);
      vec4 mvPosition = modelViewMatrix * vec4(position, 1.0);
      gl_PointSize = clamp(aSize * uScale * vPulse * uPixelRatio * (180.0 / max(0.5, -mvPosition.z)), 2.0, 96.0);
      gl_Position = projectionMatrix * mvPosition;
    }
  `;

  const darkUnderlayMaterial = new THREE.ShaderMaterial({
    uniforms: {
      uTime: { value: 0 },
      uScale: { value: 1.48 },
      uPixelRatio: { value: 1 },
      uDarkUnderlayEnabled: { value: 1.0 },
      uDarkUnderlayStrength: { value: 0.55 },
      uUnderlayColor: { value: new THREE.Color(0x091826) },
    },
    vertexShader: particleVertex,
    fragmentShader: /* glsl */ `
      uniform float uDarkUnderlayEnabled;
      uniform float uDarkUnderlayStrength;
      uniform vec3 uUnderlayColor;
      varying float vPulse;

      void main() {
        if (uDarkUnderlayEnabled < 0.5) discard;
        vec2 p = gl_PointCoord * 2.0 - 1.0;
        float r2 = dot(p, p);
        if (r2 > 1.0) discard;
        float falloff = pow(1.0 - r2, 1.85);
        float a = clamp(falloff * uDarkUnderlayStrength * vPulse, 0.0, 0.85);
        gl_FragColor = vec4(uUnderlayColor * a, a);
      }
    `,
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

  const lumaParticleMaterial = new THREE.ShaderMaterial({
    uniforms: {
      uTime: { value: 0 },
      uScale: { value: 1.0 },
      uPixelRatio: { value: 1 },
      uLumaToAlpha: { value: 1.0 },
      uIntensity: { value: 1.15 },
    },
    vertexShader: particleVertex,
    fragmentShader: /* glsl */ `
      uniform float uLumaToAlpha;
      uniform float uIntensity;
      varying vec3 vColor;
      varying float vPulse;

      void main() {
        vec2 p = gl_PointCoord * 2.0 - 1.0;
        float r2 = dot(p, p);
        if (r2 > 1.0) discard;
        float core = pow(1.0 - r2, 2.2);
        vec3 col = vColor * core * vPulse * uIntensity;
        // Luminance-to-Alpha premultiplied remap (P-08 #3)
        float luma = dot(col, vec3(0.2126, 0.7152, 0.0722));
        float peak = max(col.r, max(col.g, col.b));
        float outAlpha = uLumaToAlpha > 0.5 ? clamp(max(luma, peak), 0.0, 1.0) : clamp(core * 0.85, 0.0, 1.0);
        gl_FragColor = vec4(min(col, vec3(outAlpha)), outAlpha);
      }
    `,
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

  return { darkUnderlayMaterial, lumaParticleMaterial };
}

/**
 * Depth-tested premultiplied wind/slash arc ribbon shader for 《一羽破晓》 & Q combo.
 * Shares the single-sample Z-Buffer (depthTest: true, depthWrite: false) and applies
 * Luminance-to-Alpha + subtle dark border underlay so arcs remain crisp on #FFFFFF windows.
 */
export function createDawnSlashArcMaterial() {
  return new THREE.ShaderMaterial({
    uniforms: {
      uTime: { value: 0 },
      uIntensity: { value: 0 },
      uPrimaryColor: { value: new THREE.Color('#63D9E7') },
      uAccentColor: { value: new THREE.Color('#E9C782') },
      uLumaToAlpha: { value: 1.0 },
      uDarkUnderlayStrength: { value: 0.45 },
    },
    vertexShader: /* glsl */ `
      varying vec2 vUv;
      void main() {
        vUv = uv;
        gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
      }
    `,
    fragmentShader: /* glsl */ `
      uniform float uTime;
      uniform float uIntensity;
      uniform vec3 uPrimaryColor;
      uniform vec3 uAccentColor;
      uniform float uLumaToAlpha;
      uniform float uDarkUnderlayStrength;
      varying vec2 vUv;

      void main() {
        if (uIntensity <= 0.005) discard;
        float arcEdge = 1.0 - abs(vUv.y * 2.0 - 1.0);
        float core = pow(clamp(arcEdge, 0.0, 1.0), 2.1);
        float taper = smoothstep(0.0, 0.16, vUv.x) * (1.0 - smoothstep(0.76, 1.0, vUv.x));
        float flow = 0.72 + 0.28 * sin(vUv.x * 16.0 - uTime * 9.0);
        float energy = core * taper * flow * uIntensity;
        if (energy <= 0.008) discard;

        vec3 col = mix(uPrimaryColor, uAccentColor, smoothstep(0.28, 0.85, core));
        vec3 darkRim = vec3(0.06, 0.11, 0.22) * (1.0 - core) * uDarkUnderlayStrength * taper * uIntensity;
        vec3 combined = col * energy + darkRim;
        float luma = dot(combined, vec3(0.2126, 0.7152, 0.0722));
        float peak = max(combined.r, max(combined.g, combined.b));
        float alpha = uLumaToAlpha > 0.5
          ? clamp(max(max(luma, peak), energy * 0.85), 0.0, 0.95)
          : clamp(energy * 0.85, 0.0, 0.95);
        gl_FragColor = vec4(min(combined, vec3(alpha)), alpha);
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
