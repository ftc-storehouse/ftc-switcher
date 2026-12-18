import * as THREE from 'three';
import { createMaskDownsampleMaterial } from './shaders.js';

const MASK_SIZE = 64;
const BYTE_LENGTH = MASK_SIZE * MASK_SIZE * 4;
const PACKED_BYTES = (MASK_SIZE * MASK_SIZE) >> 3; // 512 bytes

function encodeBase64(bytes) {
  let binary = '';
  for (let i = 0; i < bytes.length; i++) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary);
}

/**
 * WebGL2 double-PBO + fenceSync asynchronous 64x64 alpha hit-mask reader (P-08 #4).
 * Strictly avoids synchronous readPixels stalls into JS typed arrays: gl.readPixels
 * only ever writes to a bound PIXEL_PACK_BUFFER at byte offset 0, and clientWaitSync
 * polls with timeout = 0 ns.
 */
export class AsyncHitMaskReader {
  constructor(renderer, alphaThreshold = 16, ttlMs = 500) {
    this.renderer = renderer;
    this.gl = renderer.getContext();
    this.isWebGL2 = typeof WebGL2RenderingContext !== 'undefined' && this.gl instanceof WebGL2RenderingContext;
    this.alphaThreshold = alphaThreshold;
    this.ttlMs = ttlMs;
    this.seq = 0;
    this.writeIndex = 0;
    this.slots = [
      { pbo: null, sync: null, pending: false },
      { pbo: null, sync: null, pending: false },
    ];
    this.readbackRgba = new Uint8Array(BYTE_LENGTH);
    this.packedBits = new Uint8Array(PACKED_BYTES);

    this.maskTarget = new THREE.WebGLRenderTarget(MASK_SIZE, MASK_SIZE, {
      samples: 0,
      format: THREE.RGBAFormat,
      type: THREE.UnsignedByteType,
      minFilter: THREE.LinearFilter,
      magFilter: THREE.LinearFilter,
      depthBuffer: false,
      stencilBuffer: false,
    });

    this.quadScene = new THREE.Scene();
    this.quadCamera = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
    this.downsampleMat = createMaskDownsampleMaterial();
    this.quadMesh = new THREE.Mesh(new THREE.PlaneGeometry(2, 2), this.downsampleMat);
    this.quadMesh.frustumCulled = false;
    this.quadScene.add(this.quadMesh);

    if (this.isWebGL2) {
      const gl = this.gl;
      for (const slot of this.slots) {
        slot.pbo = gl.createBuffer();
        gl.bindBuffer(gl.PIXEL_PACK_BUFFER, slot.pbo);
        gl.bufferData(gl.PIXEL_PACK_BUFFER, BYTE_LENGTH, gl.STREAM_READ);
      }
      gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
    }
  }

  /**
   * Polls the oldest in-flight fenceSync (non-blocking) and optionally enqueues a new
   * async 64x64 downsample + PBO DMA copy if the current write slot is idle.
   * Returns a hit-mask payload object when a readback completes, otherwise null.
   */
  step(sourceRenderTarget, enqueueNew) {
    if (!this.isWebGL2 || !sourceRenderTarget) return null;
    const gl = this.gl;
    let completed = null;

    // 1. Poll the complementary (oldest) slot first, and also check writeIndex if it is pending,
    // so a slow GPU frame can never deadlock both PBO slots.
    const readIndex = (this.writeIndex + 1) & 1;
    for (const idx of [readIndex, this.writeIndex]) {
      const slot = this.slots[idx];
      if (!slot.pending || !slot.sync) continue;
      const status = gl.clientWaitSync(slot.sync, 0, 0);
      if (status === gl.ALREADY_SIGNALED || status === gl.CONDITION_SATISFIED) {
        gl.deleteSync(slot.sync);
        slot.sync = null;
        slot.pending = false;

        gl.bindBuffer(gl.PIXEL_PACK_BUFFER, slot.pbo);
        gl.getBufferSubData(gl.PIXEL_PACK_BUFFER, 0, this.readbackRgba);
        gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);

        completed = this._packTopDownMask();
        break;
      } else if (status === gl.WAIT_FAILED) {
        gl.deleteSync(slot.sync);
        slot.sync = null;
        slot.pending = false;
      }
    }

    // 2. Enqueue a new async readback into the current write PBO when idle.
    const writeSlot = this.slots[this.writeIndex];
    if (enqueueNew && !writeSlot.pending && writeSlot.pbo) {
      const prevTarget = this.renderer.getRenderTarget();
      this.downsampleMat.uniforms.tDiffuse.value = sourceRenderTarget.texture;
      this.renderer.setRenderTarget(this.maskTarget);
      this.renderer.render(this.quadScene, this.quadCamera);

      const props = this.renderer.properties.get(this.maskTarget);
      const fbo = props ? props.__webglFramebuffer : null;
      if (fbo) {
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, fbo);
        gl.bindBuffer(gl.PIXEL_PACK_BUFFER, writeSlot.pbo);
        gl.readPixels(0, 0, MASK_SIZE, MASK_SIZE, gl.RGBA, gl.UNSIGNED_BYTE, 0);
        gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
        writeSlot.sync = gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
        writeSlot.pending = writeSlot.sync !== null;
        gl.flush();
        this.writeIndex = readIndex;
      }

      this.renderer.setRenderTarget(prevTarget);
    }

    return completed;
  }

  _packTopDownMask() {
    this.packedBits.fill(0);
    const rgba = this.readbackRgba;
    const thr = this.alphaThreshold;
    for (let y = 0; y < MASK_SIZE; y++) {
      // Flip WebGL bottom-up origin to Windows top-down client coordinates.
      const srcY = MASK_SIZE - 1 - y;
      const srcRow = srcY * MASK_SIZE * 4;
      const dstRow = y * MASK_SIZE;
      for (let x = 0; x < MASK_SIZE; x++) {
        if (rgba[srcRow + x * 4 + 3] >= thr) {
          const bit = dstRow + x;
          this.packedBits[bit >> 3] |= 1 << (bit & 7);
        }
      }
    }
    this.seq += 1;
    return {
      type: 'hitMask',
      seq: this.seq,
      width: MASK_SIZE,
      height: MASK_SIZE,
      ttlMs: this.ttlMs,
      alphaThreshold: thr,
      bitsBase64: encodeBase64(this.packedBits),
    };
  }

  dispose() {
    if (this.isWebGL2) {
      const gl = this.gl;
      for (const slot of this.slots) {
        if (slot.sync) gl.deleteSync(slot.sync);
        if (slot.pbo) gl.deleteBuffer(slot.pbo);
        slot.sync = null;
        slot.pbo = null;
        slot.pending = false;
      }
    }
    this.quadMesh.geometry.dispose();
    this.downsampleMat.dispose();
    this.maskTarget.dispose();
  }
}
