/**
 * Project AETHER T-21: WebGPU (`navigator.gpu`) vs WebGL2 capability probe and
 * tiered shading / compute boundary resolver.
 *
 * Hard invariant from `06-执行补丁与合并决议.md` (§3.3 T-21):
 * - WebGL2 does NOT support automatic Compute Shader fallback.
 * - `ComputeNode` GPU particles are ONLY permitted when a genuine hardware WebGPU
 *   adapter (never `isFallbackAdapter` or software renderer) with sufficient compute
 *   storage limits is confirmed available.
 * - When only WebGL2 is available or a software/fallback adapter is encountered,
 *   `useWebGpuCompute` is forced to `false` and the stage cleanly uses standard `WebGLRenderer`.
 */

export const SOFTWARE_RENDERER_RE = /swiftshader|llvmpipe|microsoft basic render|software|warp|lavapipe|subzero/i;

export const RENDERER_BACKEND = Object.freeze({
  WEBGPU_HARDWARE: 'webgpu-hardware',
  WEBGL2: 'webgl2',
  WEBGL1_LEGACY: 'webgl1',
  NONE: 'none',
});

export const SHADER_TIER = Object.freeze({
  TSL_WEBGPU_COMPUTE: 'tsl-webgpu-compute',
  WEBGL2_STANDARD: 'webgl2-standard',
  SOFTWARE_SAFE: 'software-safe',
});

export const DEFAULT_COMPUTE_LIMITS = Object.freeze({
  minStorageBuffersPerShaderStage: 4,
  minComputeInvocationsPerWorkgroup: 64,
  minComputeWorkgroupsPerDimension: 64,
});

export function isSoftwareRendererInfo(...fields) {
  for (const field of fields) {
    if (typeof field === 'string' && field.trim() && SOFTWARE_RENDERER_RE.test(field)) {
      return true;
    }
  }
  return false;
}

async function readAdapterInfoSafe(adapter) {
  if (!adapter || typeof adapter !== 'object') {
    return { vendor: '', architecture: '', device: '', description: '', isFallbackAdapter: false };
  }
  let info = null;
  try {
    if (adapter.info && typeof adapter.info === 'object') {
      info = adapter.info;
    } else if (typeof adapter.requestAdapterInfo === 'function') {
      info = await adapter.requestAdapterInfo();
    }
  } catch {
    info = null;
  }
  return {
    vendor: String(info?.vendor ?? ''),
    architecture: String(info?.architecture ?? ''),
    device: String(info?.device ?? ''),
    description: String(info?.description ?? ''),
    isFallbackAdapter: Boolean(adapter.isFallbackAdapter || info?.isFallbackAdapter),
  };
}

function checkComputeLimits(adapter, thresholds = DEFAULT_COMPUTE_LIMITS) {
  const limits = adapter?.limits;
  if (!limits || typeof limits !== 'object') {
    // WebGPU core spec guarantees >=8 storage buffers, >=256 invocations, >=65535 workgroups.
    return { ok: true, reason: null };
  }

  const storageBuffers = limits.maxStorageBuffersPerShaderStage;
  if (storageBuffers !== undefined && Number(storageBuffers) < thresholds.minStorageBuffersPerShaderStage) {
    return { ok: false, reason: 'webgpu_insufficient_storage_buffers' };
  }

  const workgroupInvocations = limits.maxComputeInvocationsPerWorkgroup;
  if (workgroupInvocations !== undefined && Number(workgroupInvocations) < thresholds.minComputeInvocationsPerWorkgroup) {
    return { ok: false, reason: 'webgpu_insufficient_compute_invocations' };
  }

  const workgroupsPerDim = limits.maxComputeWorkgroupsPerDimension;
  if (workgroupsPerDim !== undefined && Number(workgroupsPerDim) < thresholds.minComputeWorkgroupsPerDimension) {
    return { ok: false, reason: 'webgpu_insufficient_compute_workgroups' };
  }

  return { ok: true, reason: null };
}

/**
 * Probes `navigator.gpu` for a genuine hardware WebGPU adapter while filtering out
 * `isFallbackAdapter` and software renderers (SwiftShader / WARP / llvmpipe).
 */
export async function probeWebGpuAdapter(nav = globalThis.navigator, options = {}) {
  const result = {
    apiPresent: false,
    adapterFound: false,
    hardwareAdapter: false,
    isFallbackAdapter: false,
    isSoftwareAdapter: false,
    computeLimitsOk: false,
    computeParticlesSupported: false,
    vendor: '',
    architecture: '',
    device: '',
    description: '',
    error: null,
  };

  const gpu = nav?.gpu;
  if (!gpu || typeof gpu.requestAdapter !== 'function') {
    return result;
  }
  result.apiPresent = true;

  try {
    const adapter = await gpu.requestAdapter({
      powerPreference: options.powerPreference ?? 'high-performance',
      forceFallbackAdapter: false,
    });
    if (!adapter) {
      return result;
    }
    result.adapterFound = true;

    const info = await readAdapterInfoSafe(adapter);
    result.vendor = info.vendor;
    result.architecture = info.architecture;
    result.device = info.device;
    result.description = info.description;
    result.isFallbackAdapter = info.isFallbackAdapter;
    result.isSoftwareAdapter = isSoftwareRendererInfo(
      info.description,
      info.device,
      info.vendor,
      info.architecture
    );

    result.hardwareAdapter = !result.isFallbackAdapter && !result.isSoftwareAdapter;
    const limitCheck = checkComputeLimits(adapter, options.computeLimits ?? DEFAULT_COMPUTE_LIMITS);
    result.computeLimitsOk = limitCheck.ok;
    if (!limitCheck.ok) {
      result.error = limitCheck.reason;
    }
    result.computeParticlesSupported = result.hardwareAdapter && result.computeLimitsOk;
    return result;
  } catch (err) {
    result.error = String(err && err.message ? err.message : err);
    return result;
  }
}

function detectIsWebGL2Context(gl, rendererCapabilities = null) {
  if (!gl) return false;
  if (rendererCapabilities && typeof rendererCapabilities.isWebGL2 === 'boolean') {
    return rendererCapabilities.isWebGL2;
  }
  if (typeof gl.isWebGL2 === 'boolean') {
    return gl.isWebGL2;
  }
  if (typeof globalThis.WebGL2RenderingContext !== 'undefined' && gl instanceof globalThis.WebGL2RenderingContext) {
    return true;
  }
  return typeof gl.fenceSync === 'function'
    && typeof gl.getBufferSubData === 'function'
    && (gl.PIXEL_PACK_BUFFER !== undefined);
}

/**
 * Probes WebGL2/WebGL1 context capabilities (renderer strings, SwiftShader detection,
 * half-float render target support, and double-PBO async hit-mask support).
 */
export function probeWebGlCapabilities({ gl = null, canvas = null, renderer = null } = {}) {
  const rendererCaps = renderer?.capabilities ?? null;
  let ctx = gl;
  if (!ctx && renderer && typeof renderer.getContext === 'function') {
    try { ctx = renderer.getContext(); } catch { ctx = null; }
  }
  if (!ctx && canvas && typeof canvas.getContext === 'function') {
    try {
      ctx = canvas.getContext('webgl2', { alpha: true, antialias: false, premultipliedAlpha: true })
        || canvas.getContext('webgl', { alpha: true, antialias: false, premultipliedAlpha: true });
    } catch {
      ctx = null;
    }
  }

  if (!ctx) {
    return {
      available: false,
      isWebGL2: false,
      renderer: '',
      vendor: '',
      isSoftware: false,
      isSwiftShader: false,
      supportsHalfFloatRt: false,
      supportsAsyncHitMaskPbo: false,
      maxTextureSize: 0,
    };
  }

  const isWebGL2 = detectIsWebGL2Context(ctx, rendererCaps);
  let debugInfo = null;
  try {
    debugInfo = typeof ctx.getExtension === 'function' ? ctx.getExtension('WEBGL_debug_renderer_info') : null;
  } catch {
    debugInfo = null;
  }

  const safeParam = (key) => {
    if (key === undefined || typeof ctx.getParameter !== 'function') return '';
    try {
      const val = ctx.getParameter(key);
      return val === null || val === undefined ? '' : String(val);
    } catch {
      return '';
    }
  };

  const unmaskedRenderer = debugInfo && debugInfo.UNMASKED_RENDERER_WEBGL !== undefined
    ? safeParam(debugInfo.UNMASKED_RENDERER_WEBGL)
    : safeParam(ctx.RENDERER);
  const unmaskedVendor = debugInfo && debugInfo.UNMASKED_VENDOR_WEBGL !== undefined
    ? safeParam(debugInfo.UNMASKED_VENDOR_WEBGL)
    : safeParam(ctx.VENDOR);

  const isSoftware = isSoftwareRendererInfo(unmaskedRenderer, unmaskedVendor);
  const hasExt = (name) => {
    if (typeof ctx.getExtension !== 'function') return false;
    try { return Boolean(ctx.getExtension(name)); } catch { return false; }
  };

  let maxTextureSize = 0;
  if (typeof ctx.getParameter === 'function' && ctx.MAX_TEXTURE_SIZE !== undefined) {
    try { maxTextureSize = Number(ctx.getParameter(ctx.MAX_TEXTURE_SIZE)) || 0; } catch { maxTextureSize = 0; }
  }

  return {
    available: true,
    isWebGL2,
    renderer: unmaskedRenderer,
    vendor: unmaskedVendor,
    isSoftware,
    isSwiftShader: isSoftware,
    supportsHalfFloatRt: Boolean(isWebGL2 && (hasExt('EXT_color_buffer_half_float') || hasExt('EXT_color_buffer_float'))),
    supportsAsyncHitMaskPbo: Boolean(isWebGL2 && typeof ctx.fenceSync === 'function' && typeof ctx.getBufferSubData === 'function'),
    maxTextureSize,
  };
}

/**
 * Pure deterministic policy resolver enforcing `06 T-21` tiered shading boundaries:
 * - Hardware WebGPU with compute limits -> `useWebGpuCompute = true`, `TSL_WEBGPU_COMPUTE`.
 * - Fallback/software WebGPU adapter -> rejected, `useWebGpuCompute = false`, falls back to `WebGLRenderer`.
 * - WebGL2-only -> strictly `useWebGpuCompute = false` (no WebGL2 Compute Shader auto-fallback), `WebGLRenderer`.
 */
export function resolveRendererPolicy(webgpu, webgl, options = {}) {
  const allowWebGpuCompute = options.allowWebGpuCompute !== false;
  const preferWebGpu = options.preferWebGpu !== false;
  const forceWebGlRenderer = Boolean(options.forceWebGlRenderer);

  const hardwareWebGpu = Boolean(
    webgpu?.apiPresent
    && webgpu?.adapterFound
    && webgpu?.hardwareAdapter
    && !webgpu?.isFallbackAdapter
    && !webgpu?.isSoftwareAdapter
  );

  const computeParticlesSupported = Boolean(hardwareWebGpu && webgpu?.computeLimitsOk);
  const useWebGpuCompute = Boolean(computeParticlesSupported && allowWebGpuCompute && !forceWebGlRenderer);

  let backend = RENDERER_BACKEND.NONE;
  let recommendedRenderer = 'None';
  let shaderTier = SHADER_TIER.SOFTWARE_SAFE;
  let particlePath = 'disabled';
  let fallbackReason = null;

  if (useWebGpuCompute && preferWebGpu) {
    backend = RENDERER_BACKEND.WEBGPU_HARDWARE;
    recommendedRenderer = 'WebGPURenderer';
    shaderTier = SHADER_TIER.TSL_WEBGPU_COMPUTE;
    particlePath = 'webgpu-compute-node';
    fallbackReason = null;
  } else if (webgl?.available && webgl.isWebGL2 && !webgl.isSoftware) {
    backend = RENDERER_BACKEND.WEBGL2;
    recommendedRenderer = 'WebGLRenderer';
    shaderTier = SHADER_TIER.WEBGL2_STANDARD;
    particlePath = 'webgl2-instanced-points';

    if (forceWebGlRenderer) {
      fallbackReason = 'forced_webgl_renderer';
    } else if (webgpu?.isFallbackAdapter) {
      fallbackReason = 'webgpu_fallback_adapter_rejected';
    } else if (webgpu?.isSoftwareAdapter) {
      fallbackReason = 'webgpu_software_adapter_rejected';
    } else if (hardwareWebGpu && !webgpu?.computeLimitsOk) {
      fallbackReason = webgpu?.error || 'webgpu_compute_limits_insufficient';
    } else if (hardwareWebGpu && !allowWebGpuCompute) {
      fallbackReason = 'webgpu_compute_disabled_by_policy';
    } else {
      fallbackReason = 'webgpu_unavailable_webgl2_no_compute_fallback';
    }
  } else if (webgl?.available) {
    backend = webgl.isWebGL2 ? RENDERER_BACKEND.WEBGL2 : RENDERER_BACKEND.WEBGL1_LEGACY;
    recommendedRenderer = 'WebGLRenderer';
    shaderTier = SHADER_TIER.SOFTWARE_SAFE;
    particlePath = 'static-or-cpu-minimal';
    fallbackReason = webgl.isSoftware
      ? 'swiftshader_software_renderer'
      : 'webgl1_legacy_no_compute_fallback';
  } else {
    backend = RENDERER_BACKEND.NONE;
    recommendedRenderer = 'None';
    shaderTier = SHADER_TIER.SOFTWARE_SAFE;
    particlePath = 'disabled';
    fallbackReason = webgpu?.isFallbackAdapter
      ? 'webgpu_fallback_adapter_rejected'
      : 'no_gpu_backend_available';
  }

  return {
    schemaVersion: 1,
    backend,
    recommendedRenderer,
    activeRenderer: options.activeRenderer ?? recommendedRenderer,
    shaderTier,
    particlePath,
    webgpu: {
      apiPresent: Boolean(webgpu?.apiPresent),
      adapterFound: Boolean(webgpu?.adapterFound),
      hardwareAdapter: hardwareWebGpu,
      isFallbackAdapter: Boolean(webgpu?.isFallbackAdapter),
      isSoftwareAdapter: Boolean(webgpu?.isSoftwareAdapter),
      computeLimitsOk: Boolean(webgpu?.computeLimitsOk),
      computeParticlesSupported,
      vendor: String(webgpu?.vendor ?? ''),
      architecture: String(webgpu?.architecture ?? ''),
      device: String(webgpu?.device ?? ''),
      description: String(webgpu?.description ?? ''),
      error: webgpu?.error ?? null,
    },
    webgl: {
      available: Boolean(webgl?.available),
      isWebGL2: Boolean(webgl?.isWebGL2),
      renderer: String(webgl?.renderer ?? ''),
      vendor: String(webgl?.vendor ?? ''),
      isSoftware: Boolean(webgl?.isSoftware),
      isSwiftShader: Boolean(webgl?.isSwiftShader),
      supportsHalfFloatRt: Boolean(webgl?.supportsHalfFloatRt),
      supportsAsyncHitMaskPbo: Boolean(webgl?.supportsAsyncHitMaskPbo),
      maxTextureSize: Number(webgl?.maxTextureSize ?? 0),
    },
    features: {
      computeParticlesSupported,
      useWebGpuCompute,
      // T-21 invariant: WebGL2 never automatically falls back to Compute Shaders.
      webgl2AutoComputeFallback: false,
      tslMaterialsReady: hardwareWebGpu,
      relit25dSupported: Boolean(webgl?.available || hardwareWebGpu),
      singleSampleDepthVfx: Boolean(webgl?.isWebGL2 && !webgl?.isSoftware),
    },
    fallbackReason,
  };
}

/**
 * Synchronous baseline capability snapshot before the async WebGPU adapter probe completes.
 * Guarantees `useWebGpuCompute = false` until hardware WebGPU is positively verified.
 */
export function createBaselineCapabilities({ gl = null, canvas = null, renderer = null, options = {} } = {}) {
  const webgl = probeWebGlCapabilities({ gl, canvas, renderer });
  return resolveRendererPolicy(
    {
      apiPresent: false,
      adapterFound: false,
      hardwareAdapter: false,
      isFallbackAdapter: false,
      isSoftwareAdapter: false,
      computeLimitsOk: false,
      computeParticlesSupported: false,
    },
    webgl,
    options
  );
}

/**
 * Full async WebGPU + WebGL2 capability probe with injectable `navigator` / WebGL context
 * for deterministic Node unit testing and live StageHost initialization.
 */
export async function detectRendererCapabilities(env = {}) {
  const nav = env.navigator !== undefined ? env.navigator : globalThis.navigator;
  const options = env.options ?? {};
  const webgl = probeWebGlCapabilities({
    gl: env.gl ?? null,
    canvas: env.canvas ?? null,
    renderer: env.renderer ?? null,
  });
  const webgpu = await probeWebGpuAdapter(nav, options);
  return resolveRendererPolicy(webgpu, webgl, options);
}

/**
 * Compact JSON-safe capability summary for frontend init logs and StageHost telemetry.
 */
export function createTelemetrySummary(caps) {
  if (!caps || typeof caps !== 'object') {
    return {
      backend: RENDERER_BACKEND.NONE,
      recommendedRenderer: 'None',
      activeRenderer: 'None',
      shaderTier: SHADER_TIER.SOFTWARE_SAFE,
      particlePath: 'disabled',
      computeParticlesSupported: false,
      useWebGpuCompute: false,
      webgl2AutoComputeFallback: false,
      fallbackReason: 'uninitialized',
    };
  }
  return {
    backend: caps.backend,
    recommendedRenderer: caps.recommendedRenderer,
    activeRenderer: caps.activeRenderer,
    shaderTier: caps.shaderTier,
    particlePath: caps.particlePath,
    computeParticlesSupported: Boolean(caps.features?.computeParticlesSupported),
    useWebGpuCompute: Boolean(caps.features?.useWebGpuCompute),
    webgl2AutoComputeFallback: false,
    webgpuHardwareAdapter: Boolean(caps.webgpu?.hardwareAdapter),
    webgpuFallbackAdapter: Boolean(caps.webgpu?.isFallbackAdapter),
    webgl2Available: Boolean(caps.webgl?.isWebGL2),
    isSwiftShader: Boolean(caps.webgl?.isSwiftShader),
    fallbackReason: caps.fallbackReason ?? null,
  };
}
