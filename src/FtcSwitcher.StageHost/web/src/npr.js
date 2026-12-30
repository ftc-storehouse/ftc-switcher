import * as THREE from 'three';

const FACE_NAME_RE = /face|skin_face|headskin|face_skin|stage_fallback_head/i;
const SKIP_OUTLINE_RE = /eyehighlight|eye_highlight|eyeline|eyelash|eye_white|eye_iris|brow|blush|mouth|teeth|tongue|skirt|cloth|ribbon|tie|hair|effect|vfx|shadow|outline|wing|katana/i;

/**
 * Computes averaged smooth normals across coincident seam vertices (T-02)
 * and stores them in `aSmoothNormal` so inverted-hull outlines never crack at hard UV/normal splits.
 */
export function ensureSmoothNormals(geometry) {
  if (!geometry || geometry.getAttribute('aSmoothNormal')) return;
  const pos = geometry.getAttribute('position');
  if (!pos) return;
  if (!geometry.getAttribute('normal')) {
    geometry.computeVertexNormals();
  }
  const norm = geometry.getAttribute('normal');
  const count = pos.count;
  const accum = new Map();

  for (let i = 0; i < count; i++) {
    const key = `${Math.round(pos.getX(i) * 10000)}_${Math.round(pos.getY(i) * 10000)}_${Math.round(pos.getZ(i) * 10000)}`;
    let entry = accum.get(key);
    if (!entry) {
      entry = [0, 0, 0];
      accum.set(key, entry);
    }
    entry[0] += norm.getX(i);
    entry[1] += norm.getY(i);
    entry[2] += norm.getZ(i);
  }

  const smooth = new Float32Array(count * 3);
  for (let i = 0; i < count; i++) {
    const key = `${Math.round(pos.getX(i) * 10000)}_${Math.round(pos.getY(i) * 10000)}_${Math.round(pos.getZ(i) * 10000)}`;
    const entry = accum.get(key);
    const len = Math.hypot(entry[0], entry[1], entry[2]) || 1.0;
    smooth[i * 3] = entry[0] / len;
    smooth[i * 3 + 1] = entry[1] / len;
    smooth[i * 3 + 2] = entry[2] / len;
  }

  geometry.setAttribute('aSmoothNormal', new THREE.BufferAttribute(smooth, 3));
}

/**
 * Generates a procedural 128x128 symmetric anime face SDF shadow placeholder texture (T-02).
 * Value encodes the normalized horizontal light-angle threshold at which a face pixel enters shadow.
 */
export function createPlaceholderFaceSdfTexture(size = 128) {
  const data = new Uint8Array(size * size * 4);
  for (let y = 0; y < size; y++) {
    const v = y / (size - 1);
    // Slight brow/cheek/nose-bridge contour curve so light sweeps smoothly across the face
    const noseRidge = Math.exp(-Math.pow((v - 0.48) * 4.5, 2.0)) * 0.14;
    const cheekCurve = Math.exp(-Math.pow((v - 0.34) * 3.8, 2.0)) * 0.08;
    const browDip = Math.exp(-Math.pow((v - 0.68) * 6.0, 2.0)) * 0.06;
    for (let x = 0; x < size; x++) {
      const u = x / (size - 1);
      const baseSweep = u;
      const sdf = Math.max(0, Math.min(1, baseSweep + noseRidge - cheekCurve - browDip));
      const byte = Math.round(sdf * 255);
      const idx = (y * size + x) * 4;
      data[idx] = byte;
      data[idx + 1] = byte;
      data[idx + 2] = byte;
      data[idx + 3] = 255;
    }
  }
  const tex = new THREE.DataTexture(data, size, size, THREE.RGBAFormat);
  tex.minFilter = THREE.LinearFilter;
  tex.magFilter = THREE.LinearFilter;
  tex.wrapS = THREE.ClampToEdgeWrapping;
  tex.wrapT = THREE.ClampToEdgeWrapping;
  tex.needsUpdate = true;
  return tex;
}

function createOutlineMaterial(sharedUniforms) {
  const mat = new THREE.MeshBasicMaterial({
    color: sharedUniforms.uOutlineColor.value,
    side: THREE.BackSide,
    depthWrite: true,
    depthTest: true,
    transparent: false,
    polygonOffset: true,
    polygonOffsetFactor: 2.5,
    polygonOffsetUnits: 2.5,
  });
  mat.userData.isStageOutline = true;
  mat.onBeforeCompile = (shader) => {
    shader.uniforms.uOutlineWidth = sharedUniforms.uOutlineWidth;
    shader.uniforms.uOutlineColor = sharedUniforms.uOutlineColor;
    shader.vertexShader = shader.vertexShader
      .replace(
        '#include <common>',
        `#include <common>
        attribute vec3 aSmoothNormal;
        uniform float uOutlineWidth;`
      )
      .replace(
        '#include <begin_vertex>',
        `#include <begin_vertex>
        vec3 stageOutNorm = length(aSmoothNormal) > 0.001 ? normalize(aSmoothNormal) : normalize(normal);
        transformed += stageOutNorm * uOutlineWidth;`
      );
    shader.fragmentShader = shader.fragmentShader
      .replace(
        '#include <common>',
        `#include <common>
        uniform vec3 uOutlineColor;`
      )
      .replace(
        'vec4 diffuseColor = vec4( diffuse, opacity );',
        'vec4 diffuseColor = vec4( uOutlineColor, 1.0 );'
      );
  };
  mat.customProgramCacheKey = () => 'ftc-stage-npr-outline-v1';
  return mat;
}

function patchFaceMaterialWithSdf(material, sharedUniforms) {
  if (!material || material.userData.stageSdfPatched) return;
  material.userData.stageSdfPatched = true;
  const prevCompile = material.onBeforeCompile;
  material.onBeforeCompile = (shader, renderer) => {
    if (typeof prevCompile === 'function') prevCompile(shader, renderer);
    shader.uniforms.uFaceSdfMap = sharedUniforms.uFaceSdfMap;
    shader.uniforms.uSdfEnabled = sharedUniforms.uSdfEnabled;
    shader.uniforms.uUseCustomSdf = sharedUniforms.uUseCustomSdf;
    shader.uniforms.uSdfSoftness = sharedUniforms.uSdfSoftness;
    shader.uniforms.uSdfShadowTint = sharedUniforms.uSdfShadowTint;
    shader.uniforms.uFaceForward = sharedUniforms.uFaceForward;
    shader.uniforms.uFaceRight = sharedUniforms.uFaceRight;
    shader.uniforms.uKeyLightDir = sharedUniforms.uKeyLightDir;

    shader.vertexShader =
      `varying vec2 vStageSdfUv;\n` +
      shader.vertexShader.replace(
        '#include <begin_vertex>',
        `#include <begin_vertex>
        vStageSdfUv = uv;`
      );

    const sdfDecl = `
      uniform sampler2D uFaceSdfMap;
      uniform float uSdfEnabled;
      uniform float uUseCustomSdf;
      uniform float uSdfSoftness;
      uniform vec3 uSdfShadowTint;
      uniform vec3 uFaceForward;
      uniform vec3 uFaceRight;
      uniform vec3 uKeyLightDir;
      varying vec2 vStageSdfUv;

      vec3 applyStageFaceSdf(vec3 baseCol) {
        if (uSdfEnabled < 0.5) return baseCol;
        vec2 lightXZ = normalize(uKeyLightDir.xz + vec2(1e-5));
        vec2 fwdXZ = normalize(uFaceForward.xz + vec2(1e-5));
        if (uUseCustomSdf < 0.5) {
          // Without a UV-calibrated custom SDF map, preserve MToon's native anime shading
          // with a gentle warm anime skin shadow lift instead of washing out the face.
          float frontLit = smoothstep(-0.35, 0.60, dot(fwdXZ, lightXZ));
          vec3 softShadow = mix(baseCol * mix(vec3(1.0), uSdfShadowTint, 0.16), baseCol, frontLit);
          return clamp(softShadow, vec3(0.0), vec3(1.0));
        }
        vec2 rightXZ = normalize(uFaceRight.xz + vec2(1e-5));
        float flip = dot(rightXZ, lightXZ) < 0.0 ? 1.0 : 0.0;
        vec2 sdfUv = vec2(mix(vStageSdfUv.x, 1.0 - vStageSdfUv.x, flip), vStageSdfUv.y);
        float sdfVal = texture2D(uFaceSdfMap, sdfUv).r;
        float threshold = 1.0 - (dot(fwdXZ, lightXZ) * 0.5 + 0.5);
        float lit = smoothstep(threshold - uSdfSoftness, threshold + uSdfSoftness, sdfVal);
        return mix(baseCol * uSdfShadowTint, baseCol, lit);
      }
    `;

    shader.fragmentShader = sdfDecl + shader.fragmentShader;
    if (shader.fragmentShader.includes('gl_FragColor = vec4( col, diffuseColor.a );')) {
      shader.fragmentShader = shader.fragmentShader.replaceAll(
        'gl_FragColor = vec4( col, diffuseColor.a );',
        'gl_FragColor = vec4( applyStageFaceSdf(col), diffuseColor.a );'
      );
    } else if (shader.fragmentShader.includes('#include <dithering_fragment>')) {
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <dithering_fragment>',
        'gl_FragColor.rgb = applyStageFaceSdf(gl_FragColor.rgb);\n#include <dithering_fragment>'
      );
    }
  };
  material.customProgramCacheKey = () => `${material.type}-ftc-stage-sdf-v1`;
  material.needsUpdate = true;
}

/**
 * Manages T-02 basic NPR toggles (smooth-normal inverted-hull outline + SDF face shadow)
 * without breaking original MToon / PBR materials when toggled off.
 */
export class NprController {
  constructor() {
    this.placeholderSdf = createPlaceholderFaceSdfTexture(128);
    this.customSdf = null;
    this.loadedSdfUrl = null;
    this.textureLoader = new THREE.TextureLoader();
    this.outlineMeshes = [];
    this.uniforms = {
      uOutlineWidth: { value: 0.0016 },
      uOutlineColor: { value: new THREE.Color('#2a1d36') },
      uFaceSdfMap: { value: this.placeholderSdf },
      uSdfEnabled: { value: 0.0 },
      uUseCustomSdf: { value: 0.0 },
      uSdfSoftness: { value: 0.06 },
      uSdfShadowTint: { value: new THREE.Color('#e6c8d8') },
      uFaceForward: { value: new THREE.Vector3(0, 0, 1) },
      uFaceRight: { value: new THREE.Vector3(1, 0, 0) },
      uKeyLightDir: { value: new THREE.Vector3(0.5, 0.7, 0.6).normalize() },
    };
    this.outlineMaterial = createOutlineMaterial(this.uniforms);
    this._tmpQuat = new THREE.Quaternion();
    this._tmpFwd = new THREE.Vector3();
    this.nprEnabled = false;
    this.outlineEnabled = true;
    this.sdfEnabled = true;
  }

  attach(root) {
    this.detach();
    if (!root) return;
    const toAttach = [];
    root.traverse((obj) => {
      if (!obj.isMesh || obj.userData.isStageOutline) return;
      const mats = Array.isArray(obj.material) ? obj.material : [obj.material];
      const name = obj.name || '';
      const isFaceMesh = FACE_NAME_RE.test(name);
      for (const m of mats) {
        if (!m) continue;
        if (isFaceMesh || FACE_NAME_RE.test(m.name || '')) {
          patchFaceMaterialWithSdf(m, this.uniforms);
        }
      }

      if (SKIP_OUTLINE_RE.test(name)) return;
      // Skip thin DoubleSide cloth/skirt/hair-cards, alphaTest cutouts, transparent parts,
      // and MToon meshes that already carry native VRM outline shading (prevents skirt yellow-stripe & hair white-dot z-fighting!).
      const skipMat = mats.some((m) =>
        !m
        || (m.transparent && m.opacity < 0.98)
        || (m.alphaTest && m.alphaTest > 0.01)
        || m.side === THREE.DoubleSide
        || SKIP_OUTLINE_RE.test(m.name || '')
        || Boolean(m.isMToonMaterial && m.outlineWidthMode && m.outlineWidthMode !== 'none')
      );
      if (skipMat) return;
      toAttach.push(obj);
    });

    for (const mesh of toAttach) {
      ensureSmoothNormals(mesh.geometry);
      let outline;
      if (mesh.isSkinnedMesh && mesh.skeleton) {
        outline = new THREE.SkinnedMesh(mesh.geometry, this.outlineMaterial);
        outline.bind(mesh.skeleton, mesh.bindMatrix);
        outline.morphTargetInfluences = mesh.morphTargetInfluences;
        outline.morphTargetDictionary = mesh.morphTargetDictionary;
      } else {
        outline = new THREE.Mesh(mesh.geometry, this.outlineMaterial);
      }
      outline.name = `${mesh.name}_stage_outline`;
      outline.userData.isStageOutline = true;
      outline.visible = this.nprEnabled && this.outlineEnabled;
      outline.frustumCulled = mesh.frustumCulled;
      outline.renderOrder = -1;
      mesh.add(outline);
      this.outlineMeshes.push(outline);
    }
  }

  applyOptions(opts) {
    if (!opts) return;
    this.nprEnabled = Boolean(opts.nprEnabled);
    this.outlineEnabled = opts.outlineEnabled !== false;
    this.sdfEnabled = opts.sdfFaceShadowEnabled !== false;

    const width = typeof opts.outlineWidth === 'number' ? Math.max(0.0002, Math.min(0.03, opts.outlineWidth)) : 0.0016;
    this.uniforms.uOutlineWidth.value = width;
    if (typeof opts.outlineColorHex === 'string' && /^#[0-9a-fA-F]{6}$/.test(opts.outlineColorHex)) {
      this.uniforms.uOutlineColor.value.set(opts.outlineColorHex);
    }

    this.uniforms.uSdfEnabled.value = this.nprEnabled && this.sdfEnabled ? 1.0 : 0.0;
    const softness = typeof opts.sdfSoftness === 'number' ? Math.max(0.005, Math.min(0.35, opts.sdfSoftness)) : 0.06;
    this.uniforms.uSdfSoftness.value = softness;
    if (typeof opts.sdfShadowTintHex === 'string' && /^#[0-9a-fA-F]{6}$/.test(opts.sdfShadowTintHex)) {
      this.uniforms.uSdfShadowTint.value.set(opts.sdfShadowTintHex);
    }

    const showOutline = this.nprEnabled && this.outlineEnabled;
    for (const m of this.outlineMeshes) {
      m.visible = showOutline;
    }

    const relPath = typeof opts.sdfFaceMapRelativePath === 'string' ? opts.sdfFaceMapRelativePath.trim() : '';
    if (relPath && !relPath.includes('..') && !relPath.includes(':')) {
      const safeRel = relPath.replace(/^\/+/, '');
      const url = `https://stage.local/creator/${safeRel}`;
      if (url !== this.loadedSdfUrl) {
        this.loadedSdfUrl = url;
        this.textureLoader.load(
          url,
          (tex) => {
            if (this.customSdf) this.customSdf.dispose();
            this.customSdf = tex;
            tex.minFilter = THREE.LinearFilter;
            tex.magFilter = THREE.LinearFilter;
            this.uniforms.uFaceSdfMap.value = tex;
            this.uniforms.uUseCustomSdf.value = 1.0;
          },
          undefined,
          () => {
            this.uniforms.uFaceSdfMap.value = this.placeholderSdf;
            this.uniforms.uUseCustomSdf.value = 0.0;
          }
        );
      }
    } else if (this.loadedSdfUrl !== null) {
      this.loadedSdfUrl = null;
      this.uniforms.uFaceSdfMap.value = this.placeholderSdf;
      this.uniforms.uUseCustomSdf.value = 0.0;
    }
  }

  updateBasis(faceNode, keyLightPos, isVrm = false) {
    if (faceNode) {
      faceNode.getWorldQuaternion(this._tmpQuat);
      // VRM character faces -Z locally before scene PI rotation; fallback avatar faces +Z.
      this._tmpFwd.set(0, 0, (isVrm || faceNode.userData.isVrm) ? -1 : 1);
      this.uniforms.uFaceForward.value.copy(this._tmpFwd).applyQuaternion(this._tmpQuat).normalize();
      this.uniforms.uFaceRight.value.set(1, 0, 0).applyQuaternion(this._tmpQuat).normalize();
    }
    if (keyLightPos) {
      this.uniforms.uKeyLightDir.value.copy(keyLightPos).normalize();
    }
  }

  detach() {
    for (const m of this.outlineMeshes) {
      if (m.parent) m.parent.remove(m);
    }
    this.outlineMeshes.length = 0;
  }

  dispose() {
    this.detach();
    this.outlineMaterial.dispose();
    this.placeholderSdf.dispose();
    if (this.customSdf) {
      this.customSdf.dispose();
      this.customSdf = null;
    }
  }
}
