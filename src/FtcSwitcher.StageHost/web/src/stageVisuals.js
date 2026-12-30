import * as THREE from 'three';

/**
 * High-craft visual attachments & VFX props for StageHost:
 * 1) SeraphSixWingsRig: exact port of v3.4's 3-tier x 3-layer x 2-flank sculpted curved feathers
 *    morphing smoothly between tucked & open poses in a single GPU vertex-shader draw call,
 *    parented directly to VRM upperChest/chest so wings move naturally with every twist and jump.
 * 2) HandKatanaAndTrail: sculpted curved katana (tsuka hilt, golden tsuba, metallic blade, glowing
 *    energy edge) mounted directly to VRM rightHand + 22-sample real-world 3D dynamic slash ribbon trail.
 * 3) DawnFeathersAndArcs: tapered curved luminous dawn feathers & angled crescent slash shockwaves
 *    (replacing flat boxes/cylinders) + soft grounded contact shadow disc.
 */

function createSeraphSixWingsGeometry() {
  const positions = [];
  const openPositions = [];
  const uvs = [];
  const metas = []; // x = side (-1/+1), y = tier (0..2), z = layer (0..2), w = order (0..1)
  const indices = [];

  const tiltRad = (-8 * Math.PI) / 180;
  const cosTilt = Math.cos(tiltRad);
  const sinTilt = Math.sin(tiltRad);
  const scale = 0.62;

  const rotateTilt = (x, y, z) => [
    x,
    y * cosTilt - z * sinTilt,
    y * sinTilt + z * cosTilt,
  ];

  const rows = 8;

  for (let side = -1; side <= 1; side += 2) {
    for (let tier = 0; tier < 3; tier++) {
      for (let layer = 0; layer < 3; layer++) {
        const count = 9 - tier + layer;
        for (let feather = 0; feather < count; feather++) {
          const u = feather / Math.max(1, count - 1);
          const arc = Math.sin(u * Math.PI);
          const flick = Math.sin(feather * 4.8 + tier * 3.2 + side * 0.27);
          const size = 1.0 - 0.16 * tier;
          const lFactor = layer === 0 ? 1.0 : layer === 1 ? 0.70 : 0.45;
          const baseY = 0.085 - 0.184 * tier;

          const buildShape = (open, t, w) => {
            const rootX = 0.112 + (0.18 + (open ? 0.38 : 0.057)) * u * size;
            const rootY = baseY + (0.24 - 0.098 * tier) * u + 0.042 * arc;
            const dx = open ? 0.34 + 0.72 * u : 0.175 + 0.223 * u;
            const dy = open ? -0.48 + 0.98 * u - 0.36 * tier : -0.31 + 0.53 * u - 0.16 * tier;
            const len = size * lFactor * (1 + flick * 0.052);
            const invAxis = 1.0 / (Math.hypot(dx, dy) || 1.0);
            const ax = dx * invAxis;
            const ay = dy * invAxis;
            const bend = Math.sin(t * Math.PI) * (open ? 0.115 : 0.063) * len;
            const across = w * (open ? 0.113 : 0.065) * size * (1 - 0.12 * layer);

            const lx = (rootX + len * t * dx - ay * (across - bend)) * side * scale;
            const ly = (rootY + len * t * dy + ax * (across - bend)) * scale;
            const lz = (-0.048 - 0.115 * u - 0.035 * tier - 0.12 * t * t + 0.037 * layer - 0.014 * Math.abs(w)) * scale;
            return rotateTilt(lx, ly, lz);
          };

          const startVert = positions.length / 3;
          for (let j = 0; j <= rows; j++) {
            const t = j / rows;
            const breadth = 0.012 + Math.pow(Math.max(0, Math.sin((0.13 + 0.87 * t) * Math.PI)), 0.72) * (1.14 - 0.34 * t);
            for (let k = -1; k <= 1; k++) {
              const w = k * breadth * (k < 0 ? 0.86 : 1.0);
              const tucked = buildShape(false, t, w);
              const open = buildShape(true, t, w);
              positions.push(tucked[0], tucked[1], tucked[2]);
              openPositions.push(open[0], open[1], open[2]);
              uvs.push(k, t);
              metas.push(side, tier, layer, (tier + u * 0.75 + t * 0.25) / 3.0);
            }
            if (j === 0) continue;
            const rowStart = startVert + (j - 1) * 3;
            for (let k = 0; k < 2; k++) {
              const a = rowStart + k;
              const b = a + 3;
              const c = a + 4;
              const d = a + 1;
              if (side > 0) {
                indices.push(a, b, c, a, c, d);
              } else {
                indices.push(a, d, c, a, c, b);
              }
            }
          }
        }
      }
    }
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geo.setAttribute('aOpenPos', new THREE.Float32BufferAttribute(openPositions, 3));
  geo.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
  geo.setAttribute('aMeta', new THREE.Float32BufferAttribute(metas, 4));
  geo.setIndex(indices);
  return geo;
}

export class SeraphSixWingsRig {
  constructor() {
    this.geometry = createSeraphSixWingsGeometry();
    this.material = new THREE.ShaderMaterial({
      uniforms: {
        uWingSpread: { value: 0.14 },
        uTime: { value: 0.0 },
        uOpacity: { value: 0.94 },
        uPrimaryColor: { value: new THREE.Color('#eef7ff') },
        uAccentColor: { value: new THREE.Color('#8ee6ff') },
        uCoreColor: { value: new THREE.Color('#ffffff') },
      },
      vertexShader: /* glsl */ `
        attribute vec3 aOpenPos;
        attribute vec4 aMeta;
        uniform float uWingSpread;
        uniform float uTime;
        varying vec2 vFeatherUv;
        varying vec4 vMeta;
        varying float vEdgeGlow;

        void main() {
          float spread = clamp(uWingSpread, 0.0, 1.0);
          vec3 p = mix(position, aOpenPos, spread);

          // Gentle layered organic wingbeat flutter (stronger when spread)
          float flank = aMeta.x;
          float tier = aMeta.y;
          float t = uv.y;
          float beat = sin(uTime * (2.6 + spread * 2.2) - tier * 0.65 - t * 1.4);
          float flapAmt = (0.014 + 0.045 * spread) * t * t;
          p.z += beat * flapAmt;
          p.y += cos(uTime * 2.1 + tier * 0.9) * (0.008 + 0.02 * spread) * t;
          // Slight outward flare when fully unfurled
          p.x += flank * spread * 0.025 * t;

          vFeatherUv = uv;
          vMeta = aMeta;
          vEdgeGlow = clamp(abs(uv.x) * 0.65 + t * 0.55, 0.0, 1.0);

          gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
        }
      `,
      fragmentShader: /* glsl */ `
        uniform float uWingSpread;
        uniform float uTime;
        uniform float uOpacity;
        uniform vec3 uPrimaryColor;
        uniform vec3 uAccentColor;
        uniform vec3 uCoreColor;
        varying vec2 vFeatherUv;
        varying vec4 vMeta;
        varying float vEdgeGlow;

        void main() {
          float across = abs(vFeatherUv.x); // 0 = quill, 1 = feather vane edge
          float along = vFeatherUv.y;       // 0 = root, 1 = tip

          // Crisp cel-shaded anime feather silhouette (ivory-white body, luminous quill, subtle cyan/gold edge)
          float barb = 0.92 + 0.08 * sin(along * 42.0 + vMeta.y * 4.0);
          float vaneAlpha = 1.0 - smoothstep(0.76 * barb, 0.96, across);
          float tipFade = 1.0 - smoothstep(0.88, 1.0, along);
          float rootFade = smoothstep(0.0, 0.07, along);

          // Crisp anime feather quill + soft cel shade between front/back layers
          float quill = exp(-across * across * 44.0) * (1.0 - along * 0.45);
          float layerShade = 1.0 - vMeta.z * 0.12 - vMeta.y * 0.04;
          vec3 baseCol = mix(uCoreColor, uPrimaryColor, smoothstep(0.20, 0.78, along));
          baseCol = mix(baseCol, uAccentColor, smoothstep(0.68, 1.0, along) * (0.28 + 0.42 * uWingSpread));
          baseCol *= layerShade;
          baseCol += vec3(0.95, 0.98, 1.0) * quill * 0.22;

          // Subtle anime rim contour on feather edge so white wings read crisply on light desktops
          float edgeInk = smoothstep(0.66, 0.88, across) * (1.0 - smoothstep(0.88, 0.98, across));
          baseCol = mix(baseCol, vec3(0.32, 0.46, 0.62), edgeInk * 0.28);

          float alpha = clamp(vaneAlpha * tipFade * rootFade * uOpacity * (0.86 + 0.14 * uWingSpread), 0.0, 0.98);
          if (alpha < 0.02) discard;
          gl_FragColor = vec4(baseCol * alpha, alpha);
        }
      `,
      transparent: true,
      depthTest: true,
      depthWrite: false,
      side: THREE.DoubleSide,
      premultipliedAlpha: true,
      blending: THREE.CustomBlending,
      blendEquation: THREE.AddEquation,
      blendSrc: THREE.OneFactor,
      blendDst: THREE.OneMinusSrcAlphaFactor,
    });

    this.mesh = new THREE.Mesh(this.geometry, this.material);
    this.mesh.name = 'aether_seraph_six_wings';
    this.mesh.frustumCulled = false;
    this.mesh.renderOrder = -1;

    this.anchor = new THREE.Group();
    this.anchor.name = 'aether_wings_anchor';
    this.anchor.add(this.mesh);

    this.currentSpread = 0.14;
    this.userWingsEnabled = true;
    this.isVrm0 = true;
  }

  attachToVrm(vrm, fallbackRoot) {
    if (this.anchor.parent) this.anchor.parent.remove(this.anchor);
    if (vrm && vrm.humanoid) {
      this.isVrm0 = !vrm.meta || vrm.meta.metaVersion === '0';
      const chest =
        vrm.humanoid.getRawBoneNode('upperChest') ||
        vrm.humanoid.getRawBoneNode('chest') ||
        vrm.humanoid.getRawBoneNode('spine');
      if (chest) {
        chest.add(this.anchor);
        // Back of upper chest: VRM 0 faces -Z (so back is +Z), VRM 1 faces +Z (so back is -Z)
        if (this.isVrm0) {
          this.anchor.position.set(0, 0.04, 0.08);
          this.anchor.rotation.set(0, Math.PI, 0);
        } else {
          this.anchor.position.set(0, 0.04, -0.08);
          this.anchor.rotation.set(0, 0, 0);
        }
        return;
      }
    }
    if (fallbackRoot) {
      fallbackRoot.add(this.anchor);
      this.anchor.position.set(0, 0.96, -0.14);
      this.anchor.rotation.set(0, 0, 0);
    }
  }

  setEnabled(enabled) {
    this.userWingsEnabled = Boolean(enabled);
  }

  update(dt, elapsedSec, targetSpread, visible = true) {
    const smooth = 1 - Math.exp(-Math.max(0.001, dt) * 6.5);
    const goal = this.userWingsEnabled ? Math.max(0.08, Math.min(1.0, targetSpread)) : 0.0;
    this.currentSpread += (goal - this.currentSpread) * smooth;
    this.mesh.visible = Boolean(visible && (this.userWingsEnabled || this.currentSpread > 0.01));
    this.material.uniforms.uWingSpread.value = this.currentSpread;
    this.material.uniforms.uTime.value = elapsedSec;
    this.material.uniforms.uOpacity.value = this.userWingsEnabled ? (0.76 + 0.22 * this.currentSpread) : Math.max(0, this.currentSpread * 4);
  }

  dispose() {
    if (this.anchor.parent) this.anchor.parent.remove(this.anchor);
    this.geometry.dispose();
    this.material.dispose();
  }
}

/**
 * Hand-mounted sculpted anime katana + real-world 3D dynamic blade ribbon trail.
 */
export class HandKatanaAndTrail {
  constructor(scene) {
    this.scene = scene;
    this.weaponGroup = new THREE.Group();
    this.weaponGroup.name = 'aether_hand_katana';
    this.weaponGroup.visible = false;

    // 1. Dark wrapped hilt (tsuka)
    const hiltGeo = new THREE.CylinderGeometry(0.015, 0.017, 0.25, 10);
    hiltGeo.translate(0, -0.11, 0);
    const hiltMat = new THREE.MeshStandardMaterial({ color: 0x1e2230, roughness: 0.65, metalness: 0.25 });
    this.hiltMesh = new THREE.Mesh(hiltGeo, hiltMat);
    this.weaponGroup.add(this.hiltMesh);

    // 2. Golden guard (tsuba)
    const tsubaGeo = new THREE.CylinderGeometry(0.048, 0.048, 0.012, 16);
    tsubaGeo.translate(0, 0.02, 0);
    const tsubaMat = new THREE.MeshStandardMaterial({ color: 0xf4c856, emissive: 0x3b2608, roughness: 0.3, metalness: 0.85 });
    this.tsubaMesh = new THREE.Mesh(tsubaGeo, tsubaMat);
    this.weaponGroup.add(this.tsubaMesh);

    // 3. Curved sculpted katana blade (tapered spine with gentle sori curve)
    const bladeGeo = this._buildCurvedBladeGeometry();
    const bladeMat = new THREE.MeshStandardMaterial({
      color: 0xeef6ff,
      emissive: 0x3ab8e0,
      emissiveIntensity: 0.72,
      roughness: 0.14,
      metalness: 0.90,
      side: THREE.DoubleSide,
    });
    this.bladeMesh = new THREE.Mesh(bladeGeo, bladeMat);
    this.weaponGroup.add(this.bladeMesh);

    // 4. HDR luminous anime blade edge glow (feeds Selective Bloom cleanly)
    const edgeGeo = this._buildCurvedBladeGeometry(1.12, 0.005);
    const edgeMat = new THREE.MeshBasicMaterial({
      color: new THREE.Color(1.25, 2.05, 2.35),
      transparent: true,
      opacity: 0.68,
      blending: THREE.AdditiveBlending,
      depthWrite: false,
      side: THREE.DoubleSide,
      toneMapped: false,
    });
    this.edgeMesh = new THREE.Mesh(edgeGeo, edgeMat);
    this.weaponGroup.add(this.edgeMesh);

    // Local world-space sample markers for accurate blade trail capture
    this.baseMarker = new THREE.Object3D();
    this.baseMarker.position.set(0, 0.14, 0.01);
    this.tipMarker = new THREE.Object3D();
    this.tipMarker.position.set(0, 0.94, 0.072);
    this.weaponGroup.add(this.baseMarker);
    this.weaponGroup.add(this.tipMarker);

    // 5. Real-time 3D ribbon trail (22 historical samples)
    this.maxSamples = 22;
    this.samples = [];
    this.trailPositions = new Float32Array(this.maxSamples * 2 * 3);
    this.trailUvs = new Float32Array(this.maxSamples * 2 * 2);
    const trailIndices = [];
    for (let i = 0; i < this.maxSamples - 1; i++) {
      const a = i * 2;
      trailIndices.push(a, a + 1, a + 3, a, a + 3, a + 2);
    }
    this.trailGeo = new THREE.BufferGeometry();
    this.trailGeo.setAttribute('position', new THREE.BufferAttribute(this.trailPositions, 3));
    this.trailGeo.setAttribute('uv', new THREE.BufferAttribute(this.trailUvs, 2));
    this.trailGeo.setIndex(trailIndices);
    this.trailGeo.setDrawRange(0, 0);

    this.trailMat = new THREE.ShaderMaterial({
      uniforms: {
        uIntensity: { value: 0.0 },
        uCoreColor: { value: new THREE.Color('#fff7df') },
        uEdgeColor: { value: new THREE.Color('#4be3ff') },
        uAccentColor: { value: new THREE.Color('#ffd373') },
      },
      vertexShader: /* glsl */ `
        varying vec2 vUv;
        void main() {
          vUv = uv;
          gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
        }
      `,
      fragmentShader: /* glsl */ `
        uniform float uIntensity;
        uniform vec3 uCoreColor;
        uniform vec3 uEdgeColor;
        uniform vec3 uAccentColor;
        varying vec2 vUv;
        void main() {
          float radial = vUv.x; // 0 = inner base, 1 = outer tip
          float age = vUv.y;    // 0 = newest, 1 = oldest tail
          float fade = pow(max(0.0, 1.0 - age), 1.65) * smoothstep(0.0, 0.16, radial);
          float core = smoothstep(0.62, 1.0, radial) * (1.0 - age * 0.65);
          vec3 col = mix(uEdgeColor, uAccentColor, age * 0.72);
          col = mix(col, uCoreColor * 1.85, core * 0.88);
          float alpha = clamp(fade * uIntensity * 0.94, 0.0, 0.96);
          if (alpha < 0.01) discard;
          // HDR core feeds Selective Bloom while staying premultiplied-alpha safe on white desktops
          gl_FragColor = vec4(col * alpha, alpha);
        }
      `,
      transparent: true,
      depthTest: true,
      depthWrite: false,
      side: THREE.DoubleSide,
      premultipliedAlpha: true,
      blending: THREE.CustomBlending,
      blendEquation: THREE.AddEquation,
      blendSrc: THREE.OneFactor,
      blendDst: THREE.OneMinusSrcAlphaFactor,
    });

    this.trailMesh = new THREE.Mesh(this.trailGeo, this.trailMat);
    this.trailMesh.name = 'aether_katana_ribbon_trail';
    this.trailMesh.frustumCulled = false;
    this.trailMesh.renderOrder = 4;
    this.trailMesh.visible = false;
    this.scene.add(this.trailMesh);

    this._tmpBase = new THREE.Vector3();
    this._tmpTip = new THREE.Vector3();
  }

  _buildCurvedBladeGeometry(widthMul = 1.0, zOffset = 0.0) {
    const spine = [
      [0.03, 0.000, 0.022],
      [0.26, 0.009, 0.021],
      [0.52, 0.026, 0.019],
      [0.76, 0.050, 0.014],
      [0.93, 0.072, 0.0015],
    ];
    const verts = [];
    const idx = [];
    for (let i = 0; i < spine.length; i++) {
      const [y, z, halfW] = spine[i];
      const w = halfW * widthMul;
      // Sharp diamond cross-section: back spine, left ridge, right ridge, cutting edge
      verts.push(0, y, z - w * 0.45 + zOffset);
      verts.push(-0.0045 * widthMul, y, z + zOffset);
      verts.push(0, y, z + w + zOffset);
      verts.push(0.0045 * widthMul, y, z + zOffset);
      if (i > 0) {
        const p = (i - 1) * 4;
        const c = i * 4;
        for (let k = 0; k < 4; k++) {
          const kn = (k + 1) % 4;
          idx.push(p + k, c + k, c + kn, p + k, c + kn, p + kn);
        }
      }
    }
    const geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.Float32BufferAttribute(verts, 3));
    geo.setIndex(idx);
    geo.computeVertexNormals();
    return geo;
  }

  attachToVrm(vrm, fallbackRoot) {
    if (this.weaponGroup.parent) this.weaponGroup.parent.remove(this.weaponGroup);
    if (vrm && vrm.humanoid) {
      const hand = vrm.humanoid.getRawBoneNode('rightHand');
      if (hand) {
        hand.add(this.weaponGroup);
        // Mathematically calibrate grip basis from this VRM's actual hand & finger rest bones
        // so the tsuka hilt sits inside the palm (pinky -> thumb/index) and blade extends naturally
        // outward past the index/thumb knuckle on ANY VRM 0.x or VRM 1.0 skeleton!
        vrm.scene?.updateMatrixWorld?.(true);
        const invHand = hand.matrixWorld.clone().invert();
        const toHandLocal = (boneName) => {
          const n = vrm.humanoid.getRawBoneNode(boneName);
          if (!n) return null;
          const wp = new THREE.Vector3();
          n.getWorldPosition(wp);
          return wp.applyMatrix4(invHand);
        };

        const idxP = toHandLocal('rightIndexProximal');
        const midP = toHandLocal('rightMiddleProximal');
        const litP = toHandLocal('rightLittleProximal');

        if (idxP && litP && midP && idxP.distanceTo(litP) > 1e-4 && midP.length() > 1e-4) {
          // fingerDir: wrist -> middle knuckle (points forward out of fingers)
          const fingerDir = midP.clone().normalize();
          // gripAxis (+Y of katana): pinky -> index/thumb side, tilted 14 deg forward along fingers (kendo grip)
          const acrossPalm = idxP.clone().sub(litP).normalize();
          const bladeUp = acrossPalm.clone().addScaledVector(fingerDir, 0.24).normalize();
          // edgeDir (+Z of katana cutting edge): orthogonal to bladeUp pointing along fingerDir
          const sideX = new THREE.Vector3().crossVectors(bladeUp, fingerDir).normalize();
          const bladeFwd = new THREE.Vector3().crossVectors(sideX, bladeUp).normalize();

          const basis = new THREE.Matrix4().makeBasis(sideX, bladeUp, bladeFwd);
          this.weaponGroup.quaternion.setFromRotationMatrix(basis);

          // Seat grip center inside curled palm slightly in front of knuckles toward palm side
          const palmCenter = midP.clone().multiplyScalar(0.68);
          this.weaponGroup.position.copy(palmCenter);
        } else {
          // Clean VRM 0.x / 1.0 fallback along palm grip axis
          const isVrm0 = !vrm.meta || vrm.meta.metaVersion === '0';
          this.weaponGroup.position.set(isVrm0 ? 0.05 : -0.05, -0.025, 0.015);
          this.weaponGroup.rotation.set(0, isVrm0 ? Math.PI * 0.5 : -Math.PI * 0.5, isVrm0 ? -Math.PI * 0.42 : Math.PI * 0.42);
        }
        return;
      }
    }
    if (fallbackRoot) {
      fallbackRoot.add(this.weaponGroup);
      this.weaponGroup.position.set(0.32, 0.85, 0.18);
      this.weaponGroup.rotation.set(0.25, 0.1, -0.4);
    }
  }

  clearTrail() {
    this.samples.length = 0;
    this.trailGeo.setDrawRange(0, 0);
    this.trailMesh.visible = false;
  }

  update(visible, trailIntensity) {
    this.weaponGroup.visible = Boolean(visible);
    if (!visible) {
      this.clearTrail();
      return;
    }

    const activeTrail = Math.max(0, Math.min(1, Number(trailIntensity) || 0));
    if (activeTrail > 0.02) {
      // Update ancestor chain AND marker children so tip/base reflect current-frame skeleton bones.
      this.weaponGroup.updateWorldMatrix(true, true);
      this.baseMarker.getWorldPosition(this._tmpBase);
      this.tipMarker.getWorldPosition(this._tmpTip);

      // Push newest sample to front
      this.samples.unshift({
        base: this._tmpBase.clone(),
        tip: this._tmpTip.clone(),
      });
      if (this.samples.length > this.maxSamples) {
        this.samples.pop();
      }
    } else if (this.samples.length > 0) {
      // Smoothly let tail shrink away
      this.samples.pop();
    }

    const n = this.samples.length;
    if (n < 2) {
      this.trailGeo.setDrawRange(0, 0);
      this.trailMesh.visible = false;
      return;
    }

    const pos = this.trailPositions;
    const uvs = this.trailUvs;
    for (let i = 0; i < n; i++) {
      const t = i / (n - 1);
      const s = this.samples[i];
      // Taper base inward toward tip as trail ages for sharp anime crescent silhouette
      const bx = s.base.x + (s.tip.x - s.base.x) * (0.28 + 0.52 * t);
      const by = s.base.y + (s.tip.y - s.base.y) * (0.28 + 0.52 * t);
      const bz = s.base.z + (s.tip.z - s.base.z) * (0.28 + 0.52 * t);

      const vIdx = i * 6;
      pos[vIdx] = bx; pos[vIdx + 1] = by; pos[vIdx + 2] = bz;
      pos[vIdx + 3] = s.tip.x; pos[vIdx + 4] = s.tip.y; pos[vIdx + 5] = s.tip.z;

      const uIdx = i * 4;
      uvs[uIdx] = 0; uvs[uIdx + 1] = t;
      uvs[uIdx + 2] = 1; uvs[uIdx + 3] = t;
    }

    this.trailGeo.attributes.position.needsUpdate = true;
    this.trailGeo.attributes.uv.needsUpdate = true;
    this.trailGeo.setDrawRange(0, (n - 1) * 6);
    this.trailMat.uniforms.uIntensity.value = Math.max(activeTrail, 0.35);
    this.trailMesh.visible = true;
  }

  dispose() {
    if (this.weaponGroup.parent) this.weaponGroup.parent.remove(this.weaponGroup);
    if (this.trailMesh.parent) this.trailMesh.parent.remove(this.trailMesh);
    this.hiltMesh.geometry.dispose(); this.hiltMesh.material.dispose();
    this.tsubaMesh.geometry.dispose(); this.tsubaMesh.material.dispose();
    this.bladeMesh.geometry.dispose(); this.bladeMesh.material.dispose();
    this.edgeMesh.geometry.dispose(); this.edgeMesh.material.dispose();
    this.trailGeo.dispose(); this.trailMat.dispose();
  }
}

/**
 * Soft radial ground contact shadow + swirling sculpted dawn feathers.
 */
export class StageGroundAndFeathers {
  constructor(scene) {
    this.scene = scene;

    // 1. Soft radial ground contact shadow
    this.shadowGeo = new THREE.PlaneGeometry(0.95, 0.95);
    this.shadowGeo.rotateX(-Math.PI * 0.5);
    this.shadowMat = new THREE.ShaderMaterial({
      uniforms: { uOpacity: { value: 0.34 } },
      vertexShader: /* glsl */ `
        varying vec2 vUv;
        void main() {
          vUv = uv;
          gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
        }
      `,
      fragmentShader: /* glsl */ `
        uniform float uOpacity;
        varying vec2 vUv;
        void main() {
          float d = length((vUv - 0.5) * 2.0);
          float a = exp(-d * d * 4.2) * uOpacity;
          if (a < 0.005) discard;
          gl_FragColor = vec4(0.04 * a, 0.06 * a, 0.12 * a, a);
        }
      `,
      transparent: true,
      depthWrite: false,
      premultipliedAlpha: true,
    });
    this.shadowMesh = new THREE.Mesh(this.shadowGeo, this.shadowMat);
    this.shadowMesh.position.set(0, 0.005, 0);
    this.shadowMesh.renderOrder = -2;
    this.scene.add(this.shadowMesh);

    // 2. Swirling curved luminous dawn feathers (14 sculpted tapered feathers)
    this.featherGeo = this._buildCurvedFeatherGeo();
    this.featherMat = new THREE.ShaderMaterial({
      uniforms: { uOpacity: { value: 0.0 } },
      vertexShader: /* glsl */ `
        varying vec2 vUv;
        void main() {
          vUv = uv;
          gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
        }
      `,
      fragmentShader: /* glsl */ `
        uniform float uOpacity;
        varying vec2 vUv;
        void main() {
          float across = abs(vUv.x * 2.0 - 1.0);
          float along = vUv.y;
          float shape = (1.0 - smoothstep(0.45, 1.0, across)) * smoothstep(0.0, 0.12, along) * (1.0 - smoothstep(0.82, 1.0, along));
          vec3 col = mix(vec3(0.95, 0.99, 1.0), vec3(1.0, 0.85, 0.52), smoothstep(0.35, 1.0, along));
          float a = shape * uOpacity;
          if (a < 0.01) discard;
          gl_FragColor = vec4(col * a, a);
        }
      `,
      transparent: true,
      depthWrite: false,
      side: THREE.DoubleSide,
      premultipliedAlpha: true,
    });

    this.featherGroup = new THREE.Group();
    this.featherGroup.name = 'aether_swirling_feathers';
    this.featherGroup.visible = false;
    this.feathers = [];
    for (let i = 0; i < 14; i++) {
      const m = new THREE.Mesh(this.featherGeo, this.featherMat);
      m.renderOrder = 3;
      this.featherGroup.add(m);
      this.feathers.push({
        mesh: m,
        angle: (i / 14) * Math.PI * 2,
        radius: 0.42 + (i % 4) * 0.14,
        baseY: 0.35 + (i % 5) * 0.24,
        speed: 0.75 + (i % 3) * 0.32,
        phase: i * 1.13,
      });
    }
    this.scene.add(this.featherGroup);
  }

  _buildCurvedFeatherGeo() {
    const geo = new THREE.PlaneGeometry(0.065, 0.19, 2, 6);
    const pos = geo.attributes.position;
    for (let i = 0; i < pos.count; i++) {
      const x = pos.getX(i);
      const y = pos.getY(i);
      const t = (y + 0.095) / 0.19;
      const taper = Math.sin(t * Math.PI);
      pos.setX(i, x * (0.25 + 0.85 * taper));
      pos.setZ(i, Math.sin(t * Math.PI) * 0.025);
    }
    geo.computeVertexNormals();
    return geo;
  }

  update(elapsedSec, feathersIntensity, groundVisible = true) {
    this.shadowMesh.visible = Boolean(groundVisible);
    const k = Math.max(0, Math.min(1, Number(feathersIntensity) || 0));
    this.featherGroup.visible = k > 0.02;
    this.featherMat.uniforms.uOpacity.value = k * 0.88;
    if (!this.featherGroup.visible) return;

    for (const f of this.feathers) {
      const a = f.angle + elapsedSec * f.speed;
      const r = f.radius * (0.85 + 0.25 * k);
      f.mesh.position.set(
        Math.cos(a) * r,
        f.baseY + Math.sin(elapsedSec * 1.8 + f.phase) * 0.14,
        Math.sin(a) * r
      );
      f.mesh.rotation.set(
        0.35 * Math.sin(elapsedSec * 2.4 + f.phase),
        -a + Math.PI * 0.5,
        0.45 * Math.cos(elapsedSec * 2.0 + f.phase)
      );
    }
  }

  dispose() {
    if (this.shadowMesh.parent) this.shadowMesh.parent.remove(this.shadowMesh);
    if (this.featherGroup.parent) this.featherGroup.parent.remove(this.featherGroup);
    this.shadowGeo.dispose(); this.shadowMat.dispose();
    this.featherGeo.dispose(); this.featherMat.dispose();
  }
}
