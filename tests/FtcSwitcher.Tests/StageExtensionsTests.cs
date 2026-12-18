using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FtcSwitcher.True3D;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher.Tests;

internal static class StageExtensionsTests
{
    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint PIPE_TYPE_BYTE = 0x00000000;
    private const uint PIPE_READMODE_BYTE = 0x00000000;
    private const uint PIPE_WAIT = 0x00000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName, uint dwOpenMode, uint dwPipeMode, uint nMaxInstances,
        uint nOutBufferSize, uint nInBufferSize, uint nDefaultTimeOut, ref SECURITY_ATTRIBUTES lpSecurityAttributes);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor, uint stringSdRevision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("STAGE_EXTENSIONS_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"STAGE_EXTENSIONS_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        TestStaticHardConstraintsAndBundleIntegrity();
        TestNodeRelit25DAndRendererCaps();
        TestStageHostSharedEnvDirValidationAndLiveS3Cleanup();
    }

    internal static void TestStaticHardConstraintsAndBundleIntegrity()
    {
        string mainCsproj = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "FtcSwitcher.csproj"));
        Assert(!mainCsproj.Contains("<PackageReference", StringComparison.OrdinalIgnoreCase),
            "主工程 FtcSwitcher.csproj 必须保持 0 外部 NuGet");
        string testCsproj = File.ReadAllText(LocateRepoFile("tests", "FtcSwitcher.Tests", "FtcSwitcher.Tests.csproj"));
        Assert(!testCsproj.Contains("<PackageReference", StringComparison.OrdinalIgnoreCase),
            "测试工程 FtcSwitcher.Tests.csproj 必须保持 0 外部 NuGet");

        string gitignore = File.ReadAllText(LocateRepoFile(".gitignore"));
        Assert(gitignore.Contains("src/FtcSwitcher.StageHost/web/node_modules/", StringComparison.Ordinal)
            && gitignore.Contains("src/FtcSwitcher.StageHost/web/dist/", StringComparison.Ordinal),
            ".gitignore 必须保持忽略 node_modules/ 与 dist/");

        string relitSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "relit25d.js"));
        string capsSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "rendererCaps.js"));
        string mainSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "main.js"));
        string programSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "Program.cs"));
        string formSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "StageHostForm.cs"));

        // T-16 2.5D relit portrait checks
        foreach (string token in new[]
        {
            "RELIT25D_VERTEX_SHADER",
            "RELIT25D_FRAGMENT_SHADER",
            "tNormalMap",
            "tDepthMap",
            "uHasNormalMap",
            "uHasDepthMap",
            "uParallaxStrength",
            "uWhiteBackdropProtection",
            "premultipliedAlpha: true",
            "computeParallaxUv",
            "computeRelit25dLighting",
            "Relit25DPortraitController"
        })
        {
            Assert(relitSrc.Contains(token, StringComparison.Ordinal), $"relit25d.js 缺少关键标识：{token}");
        }

        // T-21 WebGPU/WebGL2 capability probe checks
        foreach (string token in new[]
        {
            "probeWebGpuAdapter",
            "probeWebGlCapabilities",
            "resolveRendererPolicy",
            "detectRendererCapabilities",
            "isFallbackAdapter",
            "computeParticlesSupported",
            "useWebGpuCompute",
            "webgl2AutoComputeFallback: false",
            "WebGLRenderer",
            "WebGPURenderer",
            "createTelemetrySummary"
        })
        {
            Assert(capsSrc.Contains(token, StringComparison.Ordinal), $"rendererCaps.js 缺少关键标识：{token}");
        }
        Assert(!capsSrc.Contains("http://", StringComparison.OrdinalIgnoreCase)
            && !capsSrc.Contains("https://", StringComparison.OrdinalIgnoreCase),
            "rendererCaps.js 不得包含外部 URL");

        // main.js preserves P-08 #3 / T-02 invariants and wires T-16 & T-21 cleanly
        foreach (string token in new[]
        {
            "antialias: false",
            "premultipliedAlpha: true",
            "samples: 0",
            "steppedAnimationEnabled",
            "detectRendererCapabilities",
            "Relit25DPortraitController",
            "relit25dController.dispose()"
        })
        {
            Assert(mainSrc.Contains(token, StringComparison.Ordinal), $"main.js 缺少关键接线或约束：{token}");
        }

        // T-22 shared-env-dir + security sandbox preservation
        Assert(programSrc.Contains("--shared-env-dir", StringComparison.Ordinal)
            && programSrc.Contains("TryNormalizeAndValidateSharedEnvDir", StringComparison.Ordinal),
            "Program.cs 必须实现 --shared-env-dir 与安全路径校验");
        Assert(formSrc.Contains("EffectiveUserDataFolder", StringComparison.Ordinal)
            && formSrc.Contains("AllowSingleSignOnUsingOSPrimaryAccount = false", StringComparison.Ordinal)
            && formSrc.Contains("IsInPrivateModeEnabled = true", StringComparison.Ordinal)
            && formSrc.Contains("IsAllowedNavigationUri", StringComparison.Ordinal)
            && formSrc.Contains("IsAllowedResourceUri", StringComparison.Ordinal)
            && formSrc.Contains("TryResolveSafeSubPath", StringComparison.Ordinal)
            && formSrc.Contains("AreHostObjectsAllowed = false", StringComparison.Ordinal)
            && formSrc.Contains("IsPasswordAutosaveEnabled = false", StringComparison.Ordinal),
            "StageHostForm.cs 必须在启用共享环境时严格保留零凭据沙箱、CSP 与只读白名单隔离");

        foreach (string src in new[] { relitSrc, capsSrc, mainSrc, programSrc, formSrc })
        {
            Assert(!src.Contains("C:\\Users\\", StringComparison.OrdinalIgnoreCase)
                && !src.Contains("c:/users/", StringComparison.OrdinalIgnoreCase)
                && !src.Contains("/Users/", StringComparison.Ordinal),
                "新增/修改源码严禁包含本机绝对路径");
        }

        string bundle = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "dist", "main.bundle.js"));
        Assert(bundle.Contains("uWhiteBackdropProtection", StringComparison.Ordinal)
            && bundle.Contains("uHasNormalMap", StringComparison.Ordinal)
            && bundle.Contains("stage_relit25d_portrait", StringComparison.Ordinal)
            && bundle.Contains("tsl-webgpu-compute", StringComparison.Ordinal)
            && bundle.Contains("webgpu-compute-node", StringComparison.Ordinal)
            && bundle.Contains("webgl2-standard", StringComparison.Ordinal),
            "dist/main.bundle.js 必须包含 T-16 与 T-21 打包产物");
    }

    internal static void TestNodeRelit25DAndRendererCaps()
    {
        string webDir = LocateRepoDir("src", "FtcSwitcher.StageHost", "web");

        const string nodeScript = """
import assert from 'node:assert/strict';
import * as THREE from 'three';
import {
  DEFAULT_RELIT25D_OPTIONS,
  RELIT25D_VERTEX_SHADER,
  RELIT25D_FRAGMENT_SHADER,
  decodeNormalSample,
  computeParallaxUv,
  computeRelit25dLighting,
  sanitizeSafeAssetPath,
  parseRelit25DControlCommand,
  createRelit25DMaterial,
  Relit25DPortraitController,
} from './src/relit25d.js';
import {
  RENDERER_BACKEND,
  SHADER_TIER,
  detectRendererCapabilities,
  createBaselineCapabilities,
  createTelemetrySummary,
} from './src/rendererCaps.js';

// === 1. T-16 GLSL Shader source & Three.js Material integrity ===
for (const tok of ['vUv', 'gl_Position', 'projectionMatrix', 'modelViewMatrix']) {
  assert.ok(RELIT25D_VERTEX_SHADER.includes(tok), `vertex shader missing ${tok}`);
}
for (const tok of [
  'tAlbedo', 'tNormalMap', 'tDepthMap',
  'uHasAlbedo', 'uHasNormalMap', 'uHasDepthMap',
  'uMouse', 'uParallaxStrength', 'uDepthFocus',
  'uLightDir', 'uLightColor', 'uLightIntensity',
  'uAmbientColor', 'uAmbientIntensity',
  'uRimColor', 'uRimIntensity', 'uRimPower',
  'uWhiteBackdropProtection',
  'gl_FragColor = vec4(premulRgb, outAlpha)',
]) {
  assert.ok(RELIT25D_FRAGMENT_SHADER.includes(tok), `fragment shader missing ${tok}`);
}

const defaultMat = createRelit25DMaterial();
assert.equal(defaultMat.transparent, true);
assert.equal(defaultMat.premultipliedAlpha, true);
assert.equal(defaultMat.depthTest, true);
assert.equal(defaultMat.depthWrite, false);
assert.equal(defaultMat.uniforms.uHasAlbedo.value, 0);
assert.equal(defaultMat.uniforms.uHasNormalMap.value, 0);
assert.equal(defaultMat.uniforms.uHasDepthMap.value, 0);
assert.ok(defaultMat.uniforms.tAlbedo.value !== null, 'fallback albedo texture must be bound');
assert.ok(defaultMat.uniforms.tNormalMap.value !== null, 'fallback normal texture must be bound');
assert.ok(defaultMat.uniforms.tDepthMap.value !== null, 'fallback depth texture must be bound');
defaultMat.dispose();

// === 2. T-16 Mouse Parallax ===
const noDepthUv = computeParallaxUv([0.4, 0.6], [1, -1], null, { hasDepthMap: false, parallaxStrength: 0.05 });
assert.deepEqual(noDepthUv, [0.4, 0.6], 'missing depthMap must keep UV untouched');

const focusUv = computeParallaxUv([0.5, 0.5], [1, 0.5], 0.5, { hasDepthMap: true, parallaxStrength: 0.04, depthFocus: 0.5 });
assert.deepEqual(focusUv, [0.5, 0.5], 'depth == depthFocus must stay anchored');

const fgUv = computeParallaxUv([0.5, 0.5], [1, 0], 0.9, { hasDepthMap: true, parallaxStrength: 0.05, depthFocus: 0.5 });
const bgUv = computeParallaxUv([0.5, 0.5], [1, 0], 0.1, { hasDepthMap: true, parallaxStrength: 0.05, depthFocus: 0.5 });
assert.ok(fgUv[0] > 0.5 && bgUv[0] < 0.5, 'foreground and background must parallax in opposite directions');
assert.ok(Math.abs((fgUv[0] - 0.5) + (bgUv[0] - 0.5)) < 1e-6, 'symmetric depth offsets must match');

const clampedUv = computeParallaxUv([0.99, 0.01], [1, -1], 1.0, { hasDepthMap: true, parallaxStrength: 0.1, depthFocus: 0.0 });
assert.ok(clampedUv[0] <= 1.0 && clampedUv[1] >= 0.0, 'parallax UVs must clamp within [0, 1]');

// === 3. T-16 Normal Lambert/Rim Relighting, Premultiplied Alpha, White-Backdrop Protection & Flat 2D Fallback ===
assert.deepEqual(decodeNormalSample(null), [0, 0, 1]);
const flatNormal = decodeNormalSample([0.5, 0.5, 1.0]);
assert.ok(Math.abs(flatNormal[0]) < 1e-5 && Math.abs(flatNormal[1]) < 1e-5 && flatNormal[2] > 0.99);

const litFacing = computeRelit25dLighting([0.7, 0.65, 0.6, 1.0], {
  hasNormalMap: true,
  hasDepthMap: true,
  normalSample: [0.9, 0.5, 0.75], // faces +X
  depthSample: 0.8,
  mouse: [0.5, 0.0],
  lightDir: [0.85, 0.1, 0.5],
  lightColor: '#ffffff',
  lightIntensity: 1.0,
  ambientColor: '#667788',
  ambientIntensity: 0.35,
  rimIntensity: 0.0,
});
const litAway = computeRelit25dLighting([0.7, 0.65, 0.6, 1.0], {
  hasNormalMap: true,
  hasDepthMap: true,
  normalSample: [0.1, 0.5, 0.75], // faces -X
  depthSample: 0.8,
  mouse: [0.5, 0.0],
  lightDir: [0.85, 0.1, 0.5],
  lightColor: '#ffffff',
  lightIntensity: 1.0,
  ambientColor: '#667788',
  ambientIntensity: 0.35,
  rimIntensity: 0.0,
});
assert.equal(litFacing.fallbackMode, 'full-25d');
assert.ok(litFacing.lambert > litAway.lambert, 'normal facing key light must have higher lambert');
assert.ok(litFacing.rgba[0] > litAway.rgba[0], 'normal facing key light must be brighter');
assert.ok(litAway.rgba[0] > 0.05 && litAway.rgba[1] > 0.05 && litAway.rgba[2] > 0.05, 'shadow side must retain ambient fill (no black block)');

// Desktop ambient light RGB tint shifts relit color balance
const warmRelit = computeRelit25dLighting([0.6, 0.6, 0.6, 1.0], {
  hasNormalMap: true,
  normalSample: [0.5, 0.5, 1.0],
  ambientColor: '#ff9944',
  ambientIntensity: 0.7,
  lightColor: '#ffddaa',
  lightIntensity: 0.6,
  rimIntensity: 0.0,
});
const coolRelit = computeRelit25dLighting([0.6, 0.6, 0.6, 1.0], {
  hasNormalMap: true,
  normalSample: [0.5, 0.5, 1.0],
  ambientColor: '#4499ff',
  ambientIntensity: 0.7,
  lightColor: '#aaddff',
  lightIntensity: 0.6,
  rimIntensity: 0.0,
});
assert.ok(warmRelit.rgba[0] > warmRelit.rgba[2], 'warm desktop lighting must boost red over blue');
assert.ok(coolRelit.rgba[2] > coolRelit.rgba[0], 'cool desktop lighting must boost blue over red');

// Rim lighting + premultiplied alpha + white-backdrop protection on semi-transparent fringe
const fringeProtected = computeRelit25dLighting([0.92, 0.94, 0.96, 0.5], {
  hasNormalMap: true,
  normalSample: [0.96, 0.5, 0.56], // grazing normal for rim
  lightDir: [0.4, 0.3, 0.85],
  rimColor: '#88e8ff',
  rimIntensity: 0.9,
  rimPower: 2.0,
  whiteBackdropProtection: 0.85,
});
const fringeUnprotected = computeRelit25dLighting([0.92, 0.94, 0.96, 0.5], {
  hasNormalMap: true,
  normalSample: [0.96, 0.5, 0.56],
  lightDir: [0.4, 0.3, 0.85],
  rimColor: '#88e8ff',
  rimIntensity: 0.9,
  rimPower: 2.0,
  whiteBackdropProtection: 0.0,
});
assert.ok(fringeProtected.rim[2] > 0.1, 'grazing normal must generate rim light');
assert.ok(fringeProtected.rgba[3] > fringeUnprotected.rgba[3], 'white-backdrop protection must raise glowing rim alpha on semi-transparent edge');
for (const sample of [litFacing, litAway, warmRelit, coolRelit, fringeProtected, fringeUnprotected]) {
  const [r, g, b, a] = sample.rgba;
  assert.ok(a >= 0 && a <= 1, 'alpha in [0,1]');
  assert.ok(r >= 0 && r <= a + 1e-6 && g >= 0 && g <= a + 1e-6 && b >= 0 && b <= a + 1e-6, 'strict premultiplied alpha invariant rgb <= a');
}

// Fully transparent pixel stays [0,0,0,0]
const transparentSample = computeRelit25dLighting([1, 1, 1, 0], { hasNormalMap: true, normalSample: [0.5, 0.5, 1] });
assert.deepEqual(transparentSample.rgba, [0, 0, 0, 0]);

// Missing normal & depth map -> seamless flat 2D portrait fallback (exact albedo preserved, zero black blocks!)
const flatFallback = computeRelit25dLighting([0.78, 0.44, 0.31, 1.0], {
  hasNormalMap: false,
  hasDepthMap: false,
  normalSample: null,
  depthSample: null,
  mouse: [0.9, -0.7],
  ambientColor: '#000000',
  ambientIntensity: 0,
  lightIntensity: 0,
});
assert.equal(flatFallback.fallbackMode, 'flat-2d');
assert.deepEqual(flatFallback.parallaxOffset, [0, 0]);
assert.ok(Math.abs(flatFallback.rgba[0] - 0.78) < 1e-6);
assert.ok(Math.abs(flatFallback.rgba[1] - 0.44) < 1e-6);
assert.ok(Math.abs(flatFallback.rgba[2] - 0.31) < 1e-6);
assert.ok(Math.abs(flatFallback.rgba[3] - 1.0) < 1e-6);

// === 4. T-16 Controller, Safe Path Sandbox & Control Command Parsing ===
assert.equal(sanitizeSafeAssetPath('portrait.png'), 'https://stage.local/creator/portrait.png');
assert.equal(sanitizeSafeAssetPath('creator/sub/p.png'), 'https://stage.local/creator/sub/p.png');
assert.equal(sanitizeSafeAssetPath('models/a.png'), 'https://stage.local/models/a.png');
assert.equal(sanitizeSafeAssetPath('../escape.png'), null);
assert.equal(sanitizeSafeAssetPath('https://evil.example/a.png'), null);
assert.equal(sanitizeSafeAssetPath('C:/Windows/a.png'), null);
assert.equal(sanitizeSafeAssetPath('bad\0.png'), null);

const cmdOn = parseRelit25DControlCommand({
  type: 'control',
  command: {
    motionId: 'relit25d:on?albedo=hero.png&normal=hero_n.png&parallax=0.04&ambient=%23ddeeff&whiteBackdrop=0.7',
    workVersion: 'light=%23fff6e0;rimIntensity=0.5',
    cancel: false,
  },
});
assert.equal(cmdOn.enabled, true);
assert.equal(cmdOn.albedoPath, 'hero.png');
assert.equal(cmdOn.normalPath, 'hero_n.png');
assert.equal(cmdOn.parallaxStrength, 0.04);
assert.equal(cmdOn.ambientColor, '#ddeeff');
assert.equal(cmdOn.lightColor, '#fff6e0');
assert.equal(cmdOn.rimIntensity, 0.5);
assert.equal(cmdOn.whiteBackdropProtection, 0.7);
assert.equal(parseRelit25DControlCommand({ command: { motionId: 'relit25d:off' } }).enabled, false);
assert.equal(parseRelit25DControlCommand({ command: { motionId: 'dawn_r' } }), null);

const scene = new THREE.Scene();
const ctrl = new Relit25DPortraitController({ enabled: false });
ctrl.attach(scene);
assert.equal(ctrl.mesh.visible, false);
assert.equal(ctrl.getFallbackMode(), 'flat-2d');

const mockLoader = {
  async loadAsync(url) {
    if (url.endsWith('hero.png')) {
      return new THREE.DataTexture(new Uint8Array([220, 180, 160, 255]), 1, 1, THREE.RGBAFormat);
    }
    throw new Error('404 optional map missing');
  },
};
const loadRes = await ctrl.loadPortraitFromSafePaths(
  { albedoPath: 'hero.png', normalPath: 'missing_n.png', depthPath: 'missing_d.png' },
  mockLoader
);
assert.equal(loadRes.loaded, true);
assert.equal(loadRes.fallbackMode, 'flat-2d', 'missing normal/depth must gracefully degrade to flat-2d without throwing');
assert.ok(ctrl.material.uniforms.tNormalMap.value !== null);
assert.ok(ctrl.material.uniforms.tDepthMap.value !== null);

const dummyNormal = new THREE.DataTexture(new Uint8Array([128, 128, 255, 255]), 1, 1, THREE.RGBAFormat);
const dummyDepth = new THREE.DataTexture(new Uint8Array([200, 200, 200, 255]), 1, 1, THREE.RGBAFormat);
ctrl.setTextures({ normalTexture: dummyNormal });
assert.equal(ctrl.getFallbackMode(), 'relight-only');
ctrl.setTextures({ depthTexture: dummyDepth });
assert.equal(ctrl.getFallbackMode(), 'full-25d');
ctrl.setTextures({ normalTexture: null });
assert.equal(ctrl.getFallbackMode(), 'parallax-only');
ctrl.setTextures({ depthTexture: null });
assert.equal(ctrl.getFallbackMode(), 'flat-2d');
dummyNormal.dispose();
dummyDepth.dispose();
ctrl.dispose();
assert.equal(scene.children.includes(ctrl.mesh), false);

// === 5. T-21 WebGPU / WebGL2 Capability Probing & Compute Shading Boundaries ===
function createMockWebGl2({ rendererStr = 'ANGLE (NVIDIA, NVIDIA GeForce RTX 5070 Ti Direct3D11 vs_5_0 ps_5_0)', vendorStr = 'Google Inc. (NVIDIA)', halfFloat = true } = {}) {
  return {
    isWebGL2: true,
    RENDERER: 0x1f01,
    VENDOR: 0x1f00,
    MAX_TEXTURE_SIZE: 0x0d33,
    PIXEL_PACK_BUFFER: 0x88eb,
    fenceSync() { return {}; },
    getBufferSubData() {},
    getExtension(name) {
      if (name === 'WEBGL_debug_renderer_info') {
        return { UNMASKED_RENDERER_WEBGL: 0x9246, UNMASKED_VENDOR_WEBGL: 0x9245 };
      }
      if (halfFloat && (name === 'EXT_color_buffer_half_float' || name === 'EXT_color_buffer_float')) {
        return {};
      }
      return null;
    },
    getParameter(p) {
      if (p === 0x9246 || p === 0x1f01) return rendererStr;
      if (p === 0x9245 || p === 0x1f00) return vendorStr;
      if (p === 0x0d33) return 16384;
      return '';
    },
  };
}

// Case A: Hardware WebGPU (5070 Ti) -> ComputeNode particles permitted
const hwCaps = await detectRendererCapabilities({
  navigator: {
    gpu: {
      async requestAdapter() {
        return {
          isFallbackAdapter: false,
          info: { vendor: 'nvidia', architecture: 'blackwell', device: 'rtx-5070-ti', description: 'NVIDIA GeForce RTX 5070 Ti' },
          limits: {
            maxStorageBuffersPerShaderStage: 8,
            maxComputeInvocationsPerWorkgroup: 256,
            maxComputeWorkgroupsPerDimension: 65535,
          },
        };
      },
    },
  },
  gl: createMockWebGl2(),
});
assert.equal(hwCaps.backend, RENDERER_BACKEND.WEBGPU_HARDWARE);
assert.equal(hwCaps.recommendedRenderer, 'WebGPURenderer');
assert.equal(hwCaps.shaderTier, SHADER_TIER.TSL_WEBGPU_COMPUTE);
assert.equal(hwCaps.particlePath, 'webgpu-compute-node');
assert.equal(hwCaps.webgpu.hardwareAdapter, true);
assert.equal(hwCaps.webgpu.isFallbackAdapter, false);
assert.equal(hwCaps.features.computeParticlesSupported, true);
assert.equal(hwCaps.features.useWebGpuCompute, true);
assert.equal(hwCaps.features.webgl2AutoComputeFallback, false);
assert.equal(hwCaps.fallbackReason, null);

// Case B: Fallback WebGPU adapter (`isFallbackAdapter: true`) -> MUST forbid Compute and fall back to WebGLRenderer
const fallbackAdapterCaps = await detectRendererCapabilities({
  navigator: {
    gpu: {
      async requestAdapter() {
        return {
          isFallbackAdapter: true,
          info: { vendor: 'microsoft', description: 'Microsoft Basic Render Driver' },
          limits: { maxStorageBuffersPerShaderStage: 8, maxComputeInvocationsPerWorkgroup: 256, maxComputeWorkgroupsPerDimension: 65535 },
        };
      },
    },
  },
  gl: createMockWebGl2({ rendererStr: 'ANGLE (NVIDIA, NVIDIA GeForce GT 730 Direct3D11)' }),
});
assert.equal(fallbackAdapterCaps.backend, RENDERER_BACKEND.WEBGL2);
assert.equal(fallbackAdapterCaps.recommendedRenderer, 'WebGLRenderer');
assert.equal(fallbackAdapterCaps.shaderTier, SHADER_TIER.WEBGL2_STANDARD);
assert.equal(fallbackAdapterCaps.webgpu.hardwareAdapter, false);
assert.equal(fallbackAdapterCaps.webgpu.isFallbackAdapter, true);
assert.equal(fallbackAdapterCaps.features.computeParticlesSupported, false);
assert.equal(fallbackAdapterCaps.features.useWebGpuCompute, false);
assert.equal(fallbackAdapterCaps.features.webgl2AutoComputeFallback, false);
assert.equal(fallbackAdapterCaps.fallbackReason, 'webgpu_fallback_adapter_rejected');

// Case C: Software WebGPU adapter masquerading with isFallbackAdapter=false (SwiftShader description) -> MUST reject Compute!
const swNamedCaps = await detectRendererCapabilities({
  navigator: {
    gpu: {
      async requestAdapter() {
        return {
          isFallbackAdapter: false,
          info: { vendor: 'google', description: 'Google SwiftShader (Vulkan)' },
        };
      },
    },
  },
  gl: createMockWebGl2({ rendererStr: 'ANGLE (NVIDIA, NVIDIA GeForce GT 730 Direct3D11)' }),
});
assert.equal(swNamedCaps.webgpu.isSoftwareAdapter, true);
assert.equal(swNamedCaps.webgpu.hardwareAdapter, false);
assert.equal(swNamedCaps.features.computeParticlesSupported, false);
assert.equal(swNamedCaps.features.useWebGpuCompute, false);
assert.equal(swNamedCaps.recommendedRenderer, 'WebGLRenderer');
assert.equal(swNamedCaps.fallbackReason, 'webgpu_software_adapter_rejected');

// Case D: WebGL2-only (no navigator.gpu, e.g. GT 730) -> MUST force useWebGpuCompute=false & standard WebGLRenderer (06 T-21)
const webgl2OnlyCaps = await detectRendererCapabilities({
  navigator: {},
  gl: createMockWebGl2({ rendererStr: 'ANGLE (NVIDIA, NVIDIA GeForce GT 730 Direct3D11)' }),
});
assert.equal(webgl2OnlyCaps.backend, RENDERER_BACKEND.WEBGL2);
assert.equal(webgl2OnlyCaps.recommendedRenderer, 'WebGLRenderer');
assert.equal(webgl2OnlyCaps.shaderTier, SHADER_TIER.WEBGL2_STANDARD);
assert.equal(webgl2OnlyCaps.particlePath, 'webgl2-instanced-points');
assert.equal(webgl2OnlyCaps.webgpu.apiPresent, false);
assert.equal(webgl2OnlyCaps.features.computeParticlesSupported, false);
assert.equal(webgl2OnlyCaps.features.useWebGpuCompute, false);
assert.equal(webgl2OnlyCaps.features.webgl2AutoComputeFallback, false);
assert.equal(webgl2OnlyCaps.webgl.supportsAsyncHitMaskPbo, true);

// Case E: Hardware WebGPU with insufficient compute storage limits -> forbid Compute, fall back to WebGLRenderer
const lowLimitCaps = await detectRendererCapabilities({
  navigator: {
    gpu: {
      async requestAdapter() {
        return {
          isFallbackAdapter: false,
          info: { vendor: 'intel', description: 'Intel UHD Graphics' },
          limits: { maxStorageBuffersPerShaderStage: 0 },
        };
      },
    },
  },
  gl: createMockWebGl2({ rendererStr: 'ANGLE (Intel, Intel UHD Graphics Direct3D11)' }),
});
assert.equal(lowLimitCaps.features.computeParticlesSupported, false);
assert.equal(lowLimitCaps.features.useWebGpuCompute, false);
assert.equal(lowLimitCaps.recommendedRenderer, 'WebGLRenderer');

// Case F: WebGL2 SwiftShader (company fallback danger case) -> SOFTWARE_SAFE, no compute
const swiftShaderCaps = await detectRendererCapabilities({
  navigator: { gpu: { async requestAdapter() { return null; } } },
  gl: createMockWebGl2({ rendererStr: 'ANGLE (Google, Vulkan 1.3.0 (SwiftShader Device (Subzero)))' }),
});
assert.equal(swiftShaderCaps.webgl.isSwiftShader, true);
assert.equal(swiftShaderCaps.shaderTier, SHADER_TIER.SOFTWARE_SAFE);
assert.equal(swiftShaderCaps.features.useWebGpuCompute, false);
assert.equal(swiftShaderCaps.recommendedRenderer, 'WebGLRenderer');
assert.equal(swiftShaderCaps.fallbackReason, 'swiftshader_software_renderer');

// Case G: Throwing requestAdapter -> safe WebGL2 fallback
const errCaps = await detectRendererCapabilities({
  navigator: { gpu: { async requestAdapter() { throw new Error('blocked by policy'); } } },
  gl: createMockWebGl2(),
});
assert.equal(errCaps.recommendedRenderer, 'WebGLRenderer');
assert.equal(errCaps.features.useWebGpuCompute, false);

// Baseline sync snapshot & telemetry summary
const baseline = createBaselineCapabilities({ gl: createMockWebGl2(), options: { activeRenderer: 'WebGLRenderer' } });
assert.equal(baseline.features.useWebGpuCompute, false);
const summary = createTelemetrySummary(hwCaps);
assert.equal(summary.backend, RENDERER_BACKEND.WEBGPU_HARDWARE);
assert.equal(summary.computeParticlesSupported, true);
assert.equal(summary.useWebGpuCompute, true);
assert.equal(summary.webgl2AutoComputeFallback, false);

console.log(JSON.stringify({
  ok: true,
  relitFallback: flatFallback.fallbackMode,
  hwBackend: hwCaps.backend,
  fallbackBackend: fallbackAdapterCaps.backend,
  webgl2Compute: webgl2OnlyCaps.features.useWebGpuCompute,
}));
""";

        var psi = new ProcessStartInfo
        {
            FileName = "node",
            WorkingDirectory = webDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        psi.ArgumentList.Add("--input-type=module");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 node 校验进程");
        proc.StandardInput.Write(nodeScript);
        proc.StandardInput.Close();

        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert(proc.WaitForExit(15_000), "Node T-16/T-21 单测超时");
        AssertEq(0, proc.ExitCode, $"Node T-16/T-21 单测失败 (exit={proc.ExitCode})\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");

        string lastLine = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
        using var doc = JsonDocument.Parse(lastLine);
        Assert(doc.RootElement.GetProperty("ok").GetBoolean(), "Node T-16/T-21 返回 ok!=true");

        Console.WriteLine($"STAGE_EXT_NODE_OK | relit25d={doc.RootElement.GetProperty("relitFallback").GetString()} | hw={doc.RootElement.GetProperty("hwBackend").GetString()} | webgl2Compute={doc.RootElement.GetProperty("webgl2Compute").GetBoolean()}");
    }

    internal static void TestStageHostSharedEnvDirValidationAndLiveS3Cleanup()
    {
        string stageHostExe = WebView2StageBackend.ResolveHostExecutablePath()
            ?? throw new FileNotFoundException("未找到 FtcSwitcher.StageHost.exe，请先编译 Release FtcSwitcher.sln");
        string webDistDir = LocateRepoDir("src", "FtcSwitcher.StageHost", "web", "dist");

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string driveRoot = Path.GetPathRoot(windowsDir) ?? @"C:\";

        // Part A: Security validation must fail closed (exit 13) for unsafe --shared-env-dir paths.
        string tmpFile = Path.Combine(Path.GetTempPath(), "ftc-stage-ext-file-" + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        File.WriteAllText(tmpFile, "guard");
        try
        {
            var unsafeCases = new (string PathValue, string ExpectedFragment)[]
            {
                (driveRoot, "drive_root_forbidden"),
                (windowsDir, "system_directory_forbidden"),
                (Path.Combine(windowsDir, "Temp", "stage-shared"), "system_directory_forbidden"),
                (userProfile, "profile_or_appdata_root_forbidden"),
                (localAppData, "profile_or_appdata_root_forbidden"),
                (Path.Combine(localAppData, "FtcSwitcher"), "profile_or_appdata_root_forbidden"),
                (Path.Combine(userProfile, ".codex"), "credential_directory_forbidden"),
                (Path.Combine(userProfile, ".ssh"), "credential_directory_forbidden"),
                (Path.Combine(localAppData, "FtcSwitcher", "vault"), "credential_directory_forbidden"),
                (Path.Combine(localAppData, "FtcSwitcher", "vault", "accounts"), "credential_directory_forbidden"),
                (@"\\127.0.0.1\c$\ftc-shared-env", "unc_or_device_path_forbidden"),
                ("C:relative-shared", "drive_relative_path_forbidden"),
                (Path.Combine(Path.GetTempPath(), "bad*wildcard"), "invalid_characters"),
                (tmpFile, "target_is_existing_file"),
            };

            foreach (var (unsafePath, expectedReason) in unsafeCases)
            {
                var (exitCode, stderr) = RunStageHostExpectQuickReject(stageHostExe, ["--shared-env-dir", unsafePath]);
                AssertEq(13, exitCode, $"非法 --shared-env-dir ({unsafePath}) 必须以退出码 13 拒绝，stderr={stderr}");
                Assert(stderr.Contains($"INVALID_SHARED_ENV_DIR:{expectedReason}", StringComparison.Ordinal),
                    $"非法路径 ({unsafePath}) 拒绝原因不匹配，期望包含 {expectedReason}，实际：{stderr}");
            }
            Console.WriteLine($"STAGE_EXT_SHARED_ENV_POLICY_OK | rejectedCases={unsafeCases.Length}");
        }
        finally
        {
            try { File.Delete(tmpFile); } catch { }
        }

        // Part B: Valid normalized --shared-env-dir live WebView2 handshake, 2.5D control toggle & S3 0-leak teardown.
        string tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-stage-ext-" + Guid.NewGuid().ToString("N")[..8]);
        string normalizedSharedDir = Path.Combine(tmpRoot, "shared-env");
        string unnormalizedSharedArg = Path.Combine(tmpRoot, "nested", "..", "shared-env");
        string tmpCreator = Path.Combine(tmpRoot, "creator");
        string tmpFallbackUdf = Path.Combine(tmpRoot, "isolated-udf");
        Directory.CreateDirectory(tmpCreator);

        try
        {
            RunLiveStageHostSession(
                stageHostExe,
                webDistDir,
                tmpCreator,
                extraArgs: ["--shared-env-dir", unnormalizedSharedArg],
                expectedUserDataDir: normalizedSharedDir,
                sendRelit25DControl: true);

            // Part C: Empty --shared-env-dir "" falls back to independent --user-data-dir and cleans up cleanly on S3.
            RunLiveStageHostSession(
                stageHostExe,
                webDistDir,
                tmpCreator,
                extraArgs: ["--shared-env-dir", "", "--user-data-dir", tmpFallbackUdf],
                expectedUserDataDir: tmpFallbackUdf,
                sendRelit25DControl: false);
        }
        finally
        {
            TryDeleteDir(tmpRoot);
        }
    }

    private static void RunLiveStageHostSession(
        string stageHostExe,
        string webDistDir,
        string creatorDir,
        string[] extraArgs,
        string expectedUserDataDir,
        bool sendRelit25DControl)
    {
        string pipeName = $"FtcSwitcher.StageExt.{Environment.ProcessId}.{Guid.NewGuid():N}";
        using var pipe = CreateStagePipeServer(pipeName);

        var psi = new ProcessStartInfo
        {
            FileName = stageHostExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(stageHostExe) ?? AppContext.BaseDirectory
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--parent-pid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        psi.ArgumentList.Add("--x");
        psi.ArgumentList.Add("140");
        psi.ArgumentList.Add("--y");
        psi.ArgumentList.Add("110");
        psi.ArgumentList.Add("--width");
        psi.ArgumentList.Add("420");
        psi.ArgumentList.Add("--height");
        psi.ArgumentList.Add("520");
        psi.ArgumentList.Add("--web-dist");
        psi.ArgumentList.Add(webDistDir);
        psi.ArgumentList.Add("--creator-assets");
        psi.ArgumentList.Add(creatorDir);
        foreach (string arg in extraArgs)
            psi.ArgumentList.Add(arg);

        Assert(StartupElevationService.TryStartDeElevated(psi, out var child, out string launchReason) && child is not null,
            $"降权启动 StageHost 失败：{launchReason}");

        uint browserPid = 0;
        int childPid = child!.Id;
        List<int> preS3Tree = [];
        var pipeWriteLock = new object();
        var hsAckTcs = new TaskCompletionSource<StageHandshakeAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyTcs = new TaskCompletionSource<StageReadyMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controlAcks = new System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<StageControlAckMessage>>(StringComparer.Ordinal);
        var telemetryWaiters = new System.Collections.Concurrent.ConcurrentQueue<TaskCompletionSource<StageTelemetryMessage>>();

        try
        {
            using (var cts = new CancellationTokenSource(12_000))
            {
                pipe.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
            }

            // Continuously drain incoming HitMask/Telemetry/Ack frames on a background thread so the named pipe never stalls StageHost's UI thread.
            var readerThread = new Thread(() =>
            {
                try
                {
                    while (StageHostWire.TryReadFrame(pipe, out var kind, out var payload))
                    {
                        switch (kind)
                        {
                            case StageWireKind.HandshakeAck:
                                var ack = StageHostWire.ReadJson<StageHandshakeAckMessage>(payload);
                                if (ack is not null) hsAckTcs.TrySetResult(ack);
                                break;
                            case StageWireKind.Ready:
                                var rd = StageHostWire.ReadJson<StageReadyMessage>(payload);
                                if (rd is not null) readyTcs.TrySetResult(rd);
                                break;
                            case StageWireKind.ControlAck:
                                var cack = StageHostWire.ReadJson<StageControlAckMessage>(payload);
                                if (cack is not null && controlAcks.TryRemove(cack.RequestId, out var ctcs))
                                    ctcs.TrySetResult(cack);
                                break;
                            case StageWireKind.Telemetry:
                                var tm = StageHostWire.ReadJson<StageTelemetryMessage>(payload);
                                if (tm is not null)
                                {
                                    while (telemetryWaiters.TryDequeue(out var wtcs))
                                        wtcs.TrySetResult(tm);
                                }
                                break;
                        }
                    }
                }
                catch { }
                finally
                {
                    hsAckTcs.TrySetCanceled();
                    readyTcs.TrySetCanceled();
                }
            })
            {
                IsBackground = true,
                Name = "StageExtPipeReader"
            };
            readerThread.Start();

            var handshake = new StageHandshakeMessage(
                Major: StageHostWire.ProtocolMajor,
                Minor: StageHostWire.ProtocolMinor,
                ParentPid: Environment.ProcessId,
                InitialBucket: StageWindowBucket.Standard,
                ForceHwndFallback: false,
                RenderOptions: StageRenderOptions.Default);
            lock (pipeWriteLock) StageHostWire.WriteJson(pipe, StageWireKind.Handshake, handshake);

            Assert(hsAckTcs.Task.Wait(12_000) && hsAckTcs.Task.IsCompletedSuccessfully, "等待 StageHost HandshakeAck 超时");
            var hsAck = hsAckTcs.Task.Result;
            Assert(hsAck.Accepted, $"StageHost 握手失败：{hsAck}");
            if (hsAck.BrowserPid != 0) browserPid = hsAck.BrowserPid;

            Assert(readyTcs.Task.Wait(20_000) && readyTcs.Task.IsCompletedSuccessfully, "等待 StageHost Ready 超时");
            var ready = readyTcs.Task.Result;
            if (ready.BrowserPid != 0) browserPid = ready.BrowserPid;

            Assert(ready.FirstFramePresented, $"StageHost 未收到首帧 Ready：{ready}");
            Assert(browserPid > 0, "StageHost 必须上报有效 BrowserPid");
            Assert(Directory.Exists(expectedUserDataDir), $"期望用户数据目录未创建：{expectedUserDataDir}");
            Assert(Directory.Exists(Path.Combine(expectedUserDataDir, "EBWebView")),
                $"WebView2 未在目标共享/独立目录初始化 EBWebView：{expectedUserDataDir}");

            if (sendRelit25DControl)
            {
                var onTcs = new TaskCompletionSource<StageControlAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                controlAcks["ext-relit25d-on"] = onTcs;
                lock (pipeWriteLock)
                {
                    StageHostWire.WriteJson(pipe, StageWireKind.Control, new StageControlMessage(
                        RequestId: "ext-relit25d-on",
                        PlayInstanceId: "ext-25d-1",
                        WorkVersion: "light=#fff6e0;rimIntensity=0.4",
                        MotionId: "relit25d:on?parallax=0.03&ambient=%23ddeeff",
                        StartTimeUs: 0,
                        Cancel: false));
                }
                Assert(onTcs.Task.Wait(6000) && onTcs.Task.Result is { Accepted: true, Deduplicated: false, Cancelled: false },
                    $"2.5D 开启控制指令失败：{(onTcs.Task.IsCompletedSuccessfully ? onTcs.Task.Result.ToString() : "timeout")}");

                Thread.Sleep(220);

                var offTcs = new TaskCompletionSource<StageControlAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                controlAcks["ext-relit25d-off"] = offTcs;
                lock (pipeWriteLock)
                {
                    StageHostWire.WriteJson(pipe, StageWireKind.Control, new StageControlMessage(
                        RequestId: "ext-relit25d-off",
                        PlayInstanceId: "ext-25d-1",
                        WorkVersion: "1.0",
                        MotionId: "relit25d:off",
                        StartTimeUs: 0,
                        Cancel: false));
                }
                Assert(offTcs.Task.Wait(6000) && offTcs.Task.Result is { Accepted: true, Deduplicated: false },
                    $"2.5D 关闭控制指令失败：{(offTcs.Task.IsCompletedSuccessfully ? offTcs.Task.Result.ToString() : "timeout")}");

                Thread.Sleep(220);
                var telTcs = new TaskCompletionSource<StageTelemetryMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                telemetryWaiters.Enqueue(telTcs);
                lock (pipeWriteLock) StageHostWire.WriteEmpty(pipe, StageWireKind.RequestTelemetry);
                Assert(telTcs.Task.Wait(6000) && telTcs.Task.IsCompletedSuccessfully, "等待 2.5D 遥测超时");
                var tel = telTcs.Task.Result;
                Assert(tel is { IsReady: true } && tel.RenderFrameCount > 0, $"2.5D 切换后遥测异常：{tel}");
                Assert(string.IsNullOrEmpty(tel.ErrorCategory), $"共享环境与 2.5D 运行期间不得报错：{tel.ErrorCategory}");
            }

            preS3Tree = WebView2StageBackend.FindProcessTreePids([browserPid, (uint)childPid]);
            Assert(preS3Tree.Count >= 2, $"S3 退出前应存在 StageHost + msedgewebview2 进程树，实际 {preS3Tree.Count}");

            // Trigger S3 hibernation exit and wait for complete teardown.
            lock (pipeWriteLock) StageHostWire.WriteJson(pipe, StageWireKind.RunState, new StageRunStateMessage((int)StageRunState.S3Hibernated));
            Assert(child.WaitForExit(10_000), "StageHost 收到 S3 指令后未在 10s 内退出");
            AssertEq(0, child.ExitCode, $"StageHost S3 退出码应为 0，实际 {child.ExitCode}");

            var postSw = Stopwatch.StartNew();
            List<int> postS3Tree = [];
            while (postSw.ElapsedMilliseconds < 4000)
            {
                postS3Tree = WebView2StageBackend.FindProcessTreePids([browserPid, (uint)childPid]);
                if (postS3Tree.Count == 0 && CountAliveStageProcesses(preS3Tree) == 0)
                    break;
                Thread.Sleep(80);
            }

            AssertEq(0, postS3Tree.Count, $"S3 退出后仍有进程树残留：{string.Join(",", postS3Tree)}");
            AssertEq(0, CountAliveStageProcesses(preS3Tree), "S3 退出后仍有 msedgewebview2.exe / StageHost 残留");

            Console.WriteLine(
                $"STAGE_EXT_SHARED_ENV_LIVE_OK | mode={(sendRelit25DControl ? "shared" : "empty-fallback")} | " +
                $"path={ready.DisplayPath} | preS3Procs={preS3Tree.Count} | remainingAfterS3=0");
        }
        finally
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            foreach (int pid in WebView2StageBackend.FindProcessTreePids([browserPid, (uint)childPid]))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (!p.HasExited) p.Kill(entireProcessTree: true);
                }
                catch { }
            }
            child.Dispose();
        }
    }

    private static (int ExitCode, string Stderr) RunStageHostExpectQuickReject(string exePath, string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 StageHost 校验进程");
        string stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(5000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"StageHost 对非法 --shared-env-dir 未立即拒绝退出：{string.Join(' ', args)}");
        }
        return (proc.ExitCode, stderr.Trim());
    }

    private static NamedPipeServerStream CreateStagePipeServer(string pipeName)
    {
        if (!StartupElevationService.IsCurrentProcessElevated())
        {
            return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        IntPtr sdPtr = IntPtr.Zero;
        try
        {
            string sid = StartupElevationService.GetCurrentUserSid();
            string sddl = !string.IsNullOrWhiteSpace(sid) && sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                ? $"D:(A;;GA;;;BA)(A;;GRGW;;;{sid})S:(ML;;NW;;;ME)"
                : "D:(A;;GA;;;BA)(A;;GRGW;;;AU)S:(ML;;NW;;;ME)";
            if (ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sdPtr, out _))
            {
                var sa = new SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = sdPtr,
                    bInheritHandle = false
                };
                IntPtr hPipe = CreateNamedPipeW(
                    $@"\\.\pipe\{pipeName}",
                    PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
                    PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
                    1,
                    65536,
                    65536,
                    0,
                    ref sa);
                if (hPipe != IntPtr.Zero && hPipe != new IntPtr(-1))
                {
                    var safeHandle = new SafePipeHandle(hPipe, ownsHandle: true);
                    return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, safeHandle);
                }
            }
        }
        catch { }
        finally
        {
            if (sdPtr != IntPtr.Zero) LocalFree(sdPtr);
        }

        return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    private static int CountAliveStageProcesses(IEnumerable<int> pids)
    {
        int alive = 0;
        foreach (int pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) continue;
                string name = p.ProcessName;
                if (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("FtcSwitcher.StageHost", StringComparison.OrdinalIgnoreCase))
                {
                    alive++;
                }
            }
            catch { }
        }
        return alive;
    }

    private static void TryDeleteDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        for (int i = 0; i < 4; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(150);
            }
        }
    }

    private static string LocateRepoFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        string fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relativeParts).ToArray());
        if (File.Exists(fromCwd)) return fromCwd;
        throw new FileNotFoundException($"无法定位仓库文件：{Path.Combine(relativeParts)}");
    }

    private static string LocateRepoDir(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (Directory.Exists(candidate)) return candidate;
        }
        string fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relativeParts).ToArray());
        if (Directory.Exists(fromCwd)) return fromCwd;
        throw new DirectoryNotFoundException($"无法定位仓库目录：{Path.Combine(relativeParts)}");
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private static void AssertEq<T>(T expected, T actual, string msg)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{msg} (expected={expected}, actual={actual})");
    }
}
