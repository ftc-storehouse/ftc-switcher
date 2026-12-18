using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class StageDawnPerformanceTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("STAGE_DAWN_PERFORMANCE_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"STAGE_DAWN_PERFORMANCE_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        TestStaticHardConstraintsAndBundleIntegrity();
        TestNodePureLogicDeterminismSmearAndHrtfAudio();
        TestLiveWebView2DawnPerformanceComboReducedFlashCancelAndS3Cleanup();
    }

    internal static void TestStaticHardConstraintsAndBundleIntegrity()
    {
        // Main & test projects keep 0 external NuGet packages.
        string mainCsproj = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "FtcSwitcher.csproj"));
        Assert(!mainCsproj.Contains("<PackageReference", StringComparison.OrdinalIgnoreCase),
            "主工程 FtcSwitcher.csproj 必须保持 0 外部 NuGet");
        string testCsproj = File.ReadAllText(LocateRepoFile("tests", "FtcSwitcher.Tests", "FtcSwitcher.Tests.csproj"));
        Assert(!testCsproj.Contains("<PackageReference", StringComparison.OrdinalIgnoreCase),
            "测试工程 FtcSwitcher.Tests.csproj 必须保持 0 外部 NuGet");

        string smearSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "smearShader.js"));
        string hrtfSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "hrtfAudio.js"));
        string dawnSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "dawnPerformance.js"));
        string shadersSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "shaders.js"));
        string mainSrc = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "main.js"));

        // T-14 Smear Frames hard checks
        foreach (string token in new[] { "uSmearEnabled", "uSmearStrength", "uSmearVelocity", "uSmearSteppedHold", "patchMaterialWithSmear", "createSmearBladeMaterial", "SmearFrameController", "depthTest: true" })
        {
            Assert(smearSrc.Contains(token, StringComparison.Ordinal), $"smearShader.js 缺少关键标识：{token}");
        }

        // T-14 HRTF Spatial Audio hard checks
        foreach (string token in new[] { "panningModel = 'HRTF'", "createPanner", "mapNormalizedScreenToWorld", "feather_sweep", "draw_blade", "dawn_impact", "palm_settle", "noop-fallback", "setMuted", "cancel()" })
        {
            Assert(hrtfSrc.Contains(token, StringComparison.Ordinal), $"hrtfAudio.js 缺少关键标识：{token}");
        }
        Assert(!hrtfSrc.Contains("http://", StringComparison.OrdinalIgnoreCase)
            && !hrtfSrc.Contains("https://", StringComparison.OrdinalIgnoreCase),
            "hrtfAudio.js 必须零外部资源请求");

        // 《一羽破晓》 & Q Combo hard checks
        foreach (string token in new[] { "5_200_000", "2_920_000", "3_060_000", "2_550_000", "300_000", "1_020_000", "2_080_000", "Static", "PowerSave", "Balanced", "Quality", "Flagship", "reducedFlash", "seekUs", "verifyDeterministicExport" })
        {
            Assert(dawnSrc.Contains(token, StringComparison.Ordinal), $"dawnPerformance.js 缺少关键标识：{token}");
        }

        // Single-sample Z-Buffer + P-08 #3 + T-02 + P2 wiring in main.js & shaders.js
        Assert(mainSrc.Contains("antialias: false", StringComparison.Ordinal)
            && mainSrc.Contains("premultipliedAlpha: true", StringComparison.Ordinal)
            && mainSrc.Contains("samples: 0", StringComparison.Ordinal)
            && mainSrc.Contains("steppedAnimationEnabled", StringComparison.Ordinal)
            && mainSrc.Contains("SmearFrameController", StringComparison.Ordinal)
            && mainSrc.Contains("HrtfSpatialAudioSynth", StringComparison.Ordinal)
            && mainSrc.Contains("DawnPerformanceDirector", StringComparison.Ordinal),
            "main.js 必须保留单采样 Z-Buffer / 12fps 抽帧并接入 P2 演出、涂抹帧与 HRTF 音频模块");

        Assert(shadersSrc.Contains("uFxaaEnabled", StringComparison.Ordinal)
            && shadersSrc.Contains("uLumaToAlpha", StringComparison.Ordinal)
            && shadersSrc.Contains("uDarkUnderlayEnabled", StringComparison.Ordinal)
            && shadersSrc.Contains("createDawnSlashArcMaterial", StringComparison.Ordinal),
            "shaders.js 必须保留 FXAA/LumaToAlpha/DarkUnderlay 并提供破晓风弧/刀光着色器");

        // No machine-local absolute paths or secrets leaked in new JS sources
        foreach (string src in new[] { smearSrc, hrtfSrc, dawnSrc, shadersSrc, mainSrc })
        {
            Assert(!src.Contains("C:\\Users\\", StringComparison.OrdinalIgnoreCase)
                && !src.Contains("c:/users/", StringComparison.OrdinalIgnoreCase)
                && !src.Contains("/Users/", StringComparison.Ordinal),
                "前端源码严禁包含本机绝对路径");
        }

        // Verify built dist/main.bundle.js exists and bundles the new modules.
        string bundlePath = LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "dist", "main.bundle.js");
        string bundle = File.ReadAllText(bundlePath);
        Assert(bundle.Length > 10_000, "dist/main.bundle.js 打包体积异常");
        Assert(bundle.Contains("HRTF", StringComparison.Ordinal)
            && bundle.Contains("uSmearVelocity", StringComparison.Ordinal)
            && bundle.Contains("dawn_r", StringComparison.Ordinal)
            && bundle.Contains("dawn_q", StringComparison.Ordinal),
            "dist/main.bundle.js 未包含 P2 演出、涂抹帧或 HRTF 空间音频代码");
    }

    internal static void TestNodePureLogicDeterminismSmearAndHrtfAudio()
    {
        // Cross-check C# canonical NineTrackTimeline report against JS implementation!
        var csDawn = FtcsUpgradeMapper.CreateDawnUltimateWork();
        var csReport = FtcsUpgradeMapper.VerifyOfflineExport(csDawn, fps: 60, audioSampleRateHz: 48_000);
        AssertEq(312, csReport.FrameCount, "C# NineTrackTimeline 60fps 帧数应为 312");
        AssertEq(175, csReport.ImpactFloorFrame ?? -1, "C# 2.92s 下界帧应为 175");
        AssertEq(176, csReport.ImpactCeilFrame ?? -1, "C# 2.92s 上界帧应为 176");
        AssertEq(140_160L, csReport.ImpactAudioSampleOffset ?? -1L, "C# 48kHz 采样偏移应为 140,160");

        string webDir = LocateRepoDir("src", "FtcSwitcher.StageHost", "web");

        const string nodeScript = """
import assert from 'node:assert/strict';
import * as THREE from 'three';
import {
  DAWN_DURATION_US,
  DAWN_IMPACT_US,
  DAWN_HITSTOP_END_US,
  DAWN_STORYBOARD_SHOTS,
  COMBO_DURATION_US,
  COMBO_IMPACT_US,
  QUALITY_TIER_POLICIES,
  normalizeQualityTier,
  evaluateLocalTrackTimeUs,
  DAWN_TIME_SEGMENTS,
  DAWN_MOTION_TRACK_ID,
  parseControlCommand,
  DawnPerformanceDirector,
  verifyDeterministicExport,
} from './src/dawnPerformance.js';
import {
  computeSmearVertexOffset,
  computeSteppedHoldFactor,
  createSmearUniforms,
  patchMaterialWithSmear,
  createSmearBladeMaterial,
  SmearFrameController,
} from './src/smearShader.js';
import {
  mapNormalizedScreenToWorld,
  HrtfSpatialAudioSynth,
} from './src/hrtfAudio.js';

// === 1. 《一羽破晓》 5.20s / 8 shots / 2.92s impact / 60fps 312 frames ===
assert.equal(DAWN_DURATION_US, 5_200_000);
assert.equal(DAWN_IMPACT_US, 2_920_000);
assert.equal(DAWN_HITSTOP_END_US, 3_060_000);
assert.equal(DAWN_STORYBOARD_SHOTS.length, 8);
const expectedBounds = [
  [0, 520_000],
  [520_000, 1_150_000],
  [1_150_000, 2_100_000],
  [2_100_000, 2_640_000],
  [2_640_000, 2_920_000],
  [2_920_000, 3_060_000],
  [3_060_000, 4_200_000],
  [4_200_000, 5_200_000],
];
for (let i = 0; i < expectedBounds.length; i++) {
  assert.equal(DAWN_STORYBOARD_SHOTS[i].startUs, expectedBounds[i][0], `shot ${i} startUs`);
  assert.equal(DAWN_STORYBOARD_SHOTS[i].endUs, expectedBounds[i][1], `shot ${i} endUs`);
}

// Local track hit-stop freeze vs master clock continuity
assert.equal(evaluateLocalTrackTimeUs(DAWN_TIME_SEGMENTS, DAWN_MOTION_TRACK_ID, 2_920_000, DAWN_DURATION_US), 2_920_000);
assert.equal(evaluateLocalTrackTimeUs(DAWN_TIME_SEGMENTS, DAWN_MOTION_TRACK_ID, 2_990_000, DAWN_DURATION_US), 2_920_000);
assert.equal(evaluateLocalTrackTimeUs(DAWN_TIME_SEGMENTS, DAWN_MOTION_TRACK_ID, 3_060_000, DAWN_DURATION_US), 2_920_000);
assert.equal(evaluateLocalTrackTimeUs(DAWN_TIME_SEGMENTS, DAWN_MOTION_TRACK_ID, 3_200_000, DAWN_DURATION_US), 3_060_000);
assert.equal(evaluateLocalTrackTimeUs(DAWN_TIME_SEGMENTS, 'camera_track', 2_990_000, DAWN_DURATION_US), 2_990_000);

// Deterministic 60fps / 48kHz export
const exp1 = verifyDeterministicExport('dawn_r', 60, 48_000);
const exp2 = verifyDeterministicExport('dawn_r', 60, 48_000);
assert.equal(exp1.frameCount, 312);
assert.equal(exp1.impactFloorFrame, 175);
assert.equal(exp1.impactCeilFrame, 176);
assert.equal(exp1.impactDispatchedFrame, 175);
assert.equal(exp1.impactAudioSampleOffset, 140_160);
assert.equal(exp1.duplicateEventCount, 0);
assert.equal(exp1.visitedShots.length, 8);
assert.equal(exp1.frameDigest, exp2.frameDigest);

// === 2. Q 3-hit combo (2.55s, impacts 0.30 / 1.02 / 2.08s, queueing & cancel clear) ===
assert.equal(COMBO_DURATION_US, 2_550_000);
assert.deepEqual([...COMBO_IMPACT_US], [300_000, 1_020_000, 2_080_000]);

const comboDir = new DawnPerformanceDirector({ tier: 'Balanced' });
const q1 = comboDir.triggerComboInput();
assert.equal(q1.started, true);
assert.equal(q1.unlockedSteps, 1);
assert.equal(comboDir.activeDurationUs, 650_000);

const evBeforeHit1 = comboDir.advanceUs(300_000); // [0, 300_000): strictly excludes 300_000
assert.equal(evBeforeHit1.some((e) => e.eventId === 'marker:impact_1'), false);

// Rapid presses during step 1 queue strikes 2 and 3 without restarting positionUs
const q2 = comboDir.triggerComboInput();
const q3 = comboDir.triggerComboInput();
assert.equal(q2.queued, true);
assert.equal(q3.queued, true);
assert.equal(comboDir.unlockedComboSteps, 3);
assert.equal(comboDir.activeDurationUs, 2_550_000);
assert.equal(comboDir.positionUs, 300_000);

const allRemaining = comboDir.advanceUs(2_250_000);
const firedIds = new Set(allRemaining.map((e) => e.eventId));
assert.equal(firedIds.has('marker:impact_1'), true);
assert.equal(firedIds.has('marker:impact_2'), true);
assert.equal(firedIds.has('marker:impact_3'), true);
assert.equal(firedIds.has('audio:cue:combo_slash_1'), true);
assert.equal(firedIds.has('audio:cue:combo_slash_2'), true);
assert.equal(firedIds.has('audio:cue:combo_slash_3'), true);
assert.equal(comboDir.isCompleted, true);

// Cancel clears Q combo queue immediately
comboDir.triggerComboInput({ forceRestart: true });
comboDir.triggerComboInput();
comboDir.triggerComboInput();
assert.equal(comboDir.comboQueue.length, 2);
let cancelHookCalled = 0;
comboDir._onCancel = () => { cancelHookCalled += 1; };
comboDir.cancel();
assert.equal(cancelHookCalled, 1);
assert.equal(comboDir.cancelled, true);
assert.equal(comboDir.comboQueue.length, 0);
assert.equal(comboDir.unlockedComboSteps, 0);
assert.equal(comboDir.advanceUs(500_000).length, 0);

// === 3. 5-tier quality render policy ===
assert.equal(QUALITY_TIER_POLICIES.length, 5);
assert.equal(normalizeQualityTier('Static'), 0);
assert.equal(normalizeQualityTier('PowerSave'), 1);
assert.equal(normalizeQualityTier('PowerSaver'), 1);
assert.equal(normalizeQualityTier('Balanced'), 2);
assert.equal(normalizeQualityTier('Quality'), 3);
assert.equal(normalizeQualityTier('Flagship'), 4);
assert.equal(normalizeQualityTier('Ultra'), 4);

const staticDir = new DawnPerformanceDirector({ tier: 'Static' });
assert.equal(staticDir.startDawnUltimate(), false);
assert.equal(staticDir.realtimeBlockedByStaticTier, true);
assert.equal(staticDir.tierPolicy.maxParticles, 0);
assert.equal(staticDir.tierPolicy.smearAllowed, false);

const powerPolicy = QUALITY_TIER_POLICIES[1];
const balancedPolicy = QUALITY_TIER_POLICIES[2];
const qualityPolicy = QUALITY_TIER_POLICIES[3];
const flagshipPolicy = QUALITY_TIER_POLICIES[4];
assert.ok(powerPolicy.maxParticles < balancedPolicy.maxParticles);
assert.ok(balancedPolicy.maxParticles < qualityPolicy.maxParticles);
assert.ok(qualityPolicy.maxParticles < flagshipPolicy.maxParticles);
assert.equal(powerPolicy.splitFrontBackArc, true);
assert.equal(powerPolicy.depthVfxEnabled, false);
assert.equal(qualityPolicy.depthVfxEnabled, true);
assert.equal(qualityPolicy.bloomEnabled, true);

// === 4. reducedFlash cancels flash & hit-stop camera shake ===
const normalDir = new DawnPerformanceDirector({ tier: 'Quality', reducedFlash: false });
normalDir.startDawnUltimate();
const sNormal = normalDir.seekUs(DAWN_IMPACT_US);
assert.equal(sNormal.shotId, 'shot_5_impact');
assert.equal(sNormal.lighting.effectiveFlash, true);
assert.ok(sNormal.lighting.flashIntensity > 0.5);
assert.ok(sNormal.camera.effectiveCameraShake > 0.2);

const calmDir = new DawnPerformanceDirector({ tier: 'Quality', reducedFlash: true });
calmDir.startDawnUltimate();
const sCalm = calmDir.seekUs(DAWN_IMPACT_US);
assert.equal(sCalm.shotId, 'shot_5_impact');
assert.equal(sCalm.lighting.effectiveFlash, false);
assert.equal(sCalm.lighting.flashIntensity, 0);
assert.equal(sCalm.camera.effectiveCameraShake, 0);

// === 5. Deterministic seekUs / pause / resume / half-open one-shot ===
const dSeek = new DawnPerformanceDirector({ tier: 'Balanced' });
dSeek.startDawnUltimate({ playInstanceId: 'det-inst-1' });
dSeek.pause();
assert.equal(dSeek.advanceUs(1_000_000).length, 0);
assert.equal(dSeek.positionUs, 0);
dSeek.resume();
const beforeImpact = dSeek.advanceUs(DAWN_IMPACT_US);
assert.equal(beforeImpact.some((e) => e.eventId === 'marker:impact'), false);
const atImpact = dSeek.advanceUs(1);
assert.equal(atImpact.some((e) => e.eventId === 'marker:impact'), true);
assert.equal(atImpact.some((e) => e.eventId === 'audio:cue:dawn_hit_sfx'), true);
// Seek backwards: silent, does not fire, and re-advancing in same playInstanceId does not duplicate!
const seekSample = dSeek.seekUs(0);
assert.equal(seekSample.audio.scrubbingMuted, true);
assert.equal(dSeek.requiresPhysicsReset, true);
const replayEvents = dSeek.advanceUs(DAWN_IMPACT_US + 100);
assert.equal(replayEvents.some((e) => e.eventId === 'marker:impact'), false);

// === 6. Control command parsing (idempotent on already-parsed command!) ===
const parsedCmd = parseControlCommand({
  type: 'control',
  command: {
    requestId: 'r1',
    playInstanceId: 'p1',
    workVersion: 'tier=PowerSave;reducedFlash=1',
    motionId: 'dawn_r?smear=1&smearStrength=0.7&muted=1',
    startTimeUs: 520_000,
    cancel: false,
  },
});
assert.equal(parsedCmd.workId, 'dawn_r');
assert.equal(parsedCmd.tier, 1);
assert.equal(parsedCmd.reducedFlash, true);
assert.equal(parsedCmd.smearEnabled, true);
assert.equal(parsedCmd.muted, true);
assert.equal(parsedCmd.seekUs, 520_000);
const parsedPause = parseControlCommand({ command: { motionId: 'dawn_r:pause' } });
assert.equal(parsedPause.action, 'pause');
assert.equal(parseControlCommand(parsedPause).action, 'pause');

// === 7. T-14 Smear Shader vertex math, 12fps compatibility & Three.js materials ===
assert.deepEqual(computeSmearVertexOffset([1, 1, 0], [-1, 0, 0], [3, 0, 0], [0, 1, 0], { enabled: false }), [0, 0, 0]);
assert.deepEqual(computeSmearVertexOffset([1, 1, 0], [-1, 0, 0], [3, 0, 0], [0, 1, 0], { enabled: true, strength: 0 }), [0, 0, 0]);
// Leading vertex (normal aligned with velocity) stays crisp (zero smear)
assert.deepEqual(computeSmearVertexOffset([1, 1, 0], [1, 0, 0], [3, 0, 0], [0, 1, 0], { enabled: true, strength: 1 }), [0, 0, 0]);
// Trailing vertex (normal opposite velocity) stretches strictly along -velocity, clamped by maxStretch
const trailWeak = computeSmearVertexOffset([1, 1, 0], [-1, 0, 0], [2, 0, 0], [0, 1, 0], { enabled: true, strength: 0.2, maxStretch: 0.42 });
const trailStrong = computeSmearVertexOffset([1, 1, 0], [-1, 0, 0], [2, 0, 0], [0, 1, 0], { enabled: true, strength: 0.8, maxStretch: 0.42 });
assert.ok(trailWeak[0] < 0 && Math.abs(trailWeak[1]) < 1e-6 && Math.abs(trailWeak[2]) < 1e-6);
assert.ok(Math.abs(trailStrong[0]) > Math.abs(trailWeak[0]));
assert.ok(Math.abs(trailStrong[0]) <= 0.42 + 1e-6);
// 12fps stepped hold accent increases smear on stepped frames and tapers cleanly
assert.ok(computeSteppedHoldFactor(0, 12, true) > computeSteppedHoldFactor(0.06, 12, true));
assert.equal(computeSteppedHoldFactor(0.02, 12, false), 0);

const smearCtrl = new SmearFrameController({ enabled: true, strength: 0.85, steppedAnimationEnabled: true, steppedAnimationFps: 12 });
smearCtrl.updateFromPose([0, 1, 0], [0, 1, 0], 1 / 12, true, 0);
smearCtrl.updateFromPose([0.3, 1, 0], [0, 1, 0], 1 / 12, true, 0);
const latchedVx = smearCtrl.uniforms.uSmearVelocity.value.x;
assert.ok(latchedVx > 3.0, `expected latched smear velocity > 3, got ${latchedVx}`);
// Held display frame (steppedDidAdvance=false) keeps latched velocity instead of zeroing!
smearCtrl.updateFromPose([0.3, 1, 0], [0, 1, 0], 1 / 60, false, 0.03);
assert.equal(smearCtrl.uniforms.uSmearVelocity.value.x, latchedVx);
assert.ok(smearCtrl.uniforms.uSmearSteppedHold.value > 0);
// Clean toggle off zeroes velocity immediately
smearCtrl.setEnabled(false);
assert.equal(smearCtrl.uniforms.uSmearEnabled.value, 0);
assert.equal(smearCtrl.uniforms.uSmearVelocity.value.length(), 0);

const stdMat = new THREE.MeshStandardMaterial();
assert.equal(patchMaterialWithSmear(stdMat, createSmearUniforms({ enabled: true })), true);
assert.equal(patchMaterialWithSmear(stdMat, createSmearUniforms({ enabled: true })), false); // idempotent
const outlineMat = new THREE.MeshBasicMaterial();
outlineMat.userData.isStageOutline = true;
assert.equal(patchMaterialWithSmear(outlineMat, createSmearUniforms({ enabled: true })), false);
const bladeMat = createSmearBladeMaterial(smearCtrl.uniforms);
assert.equal(bladeMat.depthTest, true);
assert.equal(bladeMat.premultipliedAlpha, true);
stdMat.dispose();
outlineMat.dispose();
bladeMat.dispose();

// === 8. T-14 HRTF Spatial Audio: fallback degradation + mock AudioContext HRTF & 100% cancel silence ===
const degradedAudio = new HrtfSpatialAudioSynth({ eagerInit: true });
assert.equal(degradedAudio.degraded, true);
assert.equal(degradedAudio.backend, 'noop-fallback');
degradedAudio.setNormalizedScreenPosition(0.1, 0.2);
degradedAudio.triggerFeatherSweep();
degradedAudio.triggerDrawBlade();
degradedAudio.triggerImpact();
degradedAudio.triggerPalmSettle();
degradedAudio.setMuted(true);
degradedAudio.cancel();
degradedAudio.dispose();

const leftPos = mapNormalizedScreenToWorld(0, 0.5);
const centerPos = mapNormalizedScreenToWorld(0.5, 0.5);
const rightPos = mapNormalizedScreenToWorld(1, 0.5);
const topPos = mapNormalizedScreenToWorld(0.5, 0);
const bottomPos = mapNormalizedScreenToWorld(0.5, 1);
assert.ok(leftPos.x < -1.0 && centerPos.x === 0 && rightPos.x > 1.0);
assert.ok(topPos.y > 0.5 && centerPos.y === 0 && bottomPos.y < -0.5);

function createMockAudioContext() {
  const createdSources = [];
  const makeParam = (init = 0) => ({
    value: init,
    cancelled: 0,
    setValueAtTime(v) { this.value = v; },
    cancelScheduledValues() { this.cancelled += 1; },
    linearRampToValueAtTime(v) { this.value = v; },
    exponentialRampToValueAtTime(v) { this.value = v; },
  });
  const makeNode = () => ({
    disconnected: false,
    connect() { return this; },
    disconnect() { this.disconnected = true; },
  });
  const panner = {
    ...makeNode(),
    panningModel: 'equalpower',
    distanceModel: 'inverse',
    refDistance: 1,
    maxDistance: 10000,
    rolloffFactor: 1,
    positionX: makeParam(0),
    positionY: makeParam(0),
    positionZ: makeParam(0),
  };
  const gains = [];
  const ctx = {
    state: 'running',
    currentTime: 1.0,
    sampleRate: 48000,
    destination: makeNode(),
    closed: false,
    listener: {
      positionX: makeParam(0), positionY: makeParam(0), positionZ: makeParam(0),
      forwardX: makeParam(0), forwardY: makeParam(0), forwardZ: makeParam(-1),
      upX: makeParam(0), upY: makeParam(1), upZ: makeParam(0),
    },
    createGain() {
      const g = { ...makeNode(), gain: makeParam(1) };
      gains.push(g);
      return g;
    },
    createPanner() { return panner; },
    createBiquadFilter() {
      return { ...makeNode(), type: 'bandpass', frequency: makeParam(1000), Q: makeParam(1) };
    },
    createBuffer(ch, len) {
      const arr = new Float32Array(len);
      return { getChannelData: () => arr };
    },
    createOscillator() {
      const osc = {
        ...makeNode(),
        type: 'sine',
        frequency: makeParam(440),
        started: false,
        stopped: false,
        onended: null,
        start() { this.started = true; },
        stop() { this.stopped = true; },
      };
      createdSources.push(osc);
      return osc;
    },
    createBufferSource() {
      const src = {
        ...makeNode(),
        buffer: null,
        loop: false,
        started: false,
        stopped: false,
        onended: null,
        start() { this.started = true; },
        stop() { this.stopped = true; },
      };
      createdSources.push(src);
      return src;
    },
    close() { this.closed = true; return Promise.resolve(); },
    _panner: panner,
    _gains: gains,
    _sources: createdSources,
  };
  return ctx;
}

const mockCtx = createMockAudioContext();
const hrtf = new HrtfSpatialAudioSynth({ audioContextFactory: () => mockCtx, eagerInit: true });
assert.equal(hrtf.degraded, false);
assert.equal(hrtf.backend, 'webaudio-hrtf');
assert.equal(mockCtx._panner.panningModel, 'HRTF');

hrtf.setNormalizedScreenPosition(0.85, 0.25);
assert.ok(mockCtx._panner.positionX.value > 1.0);
assert.ok(mockCtx._panner.positionY.value > 0.3);

assert.equal(hrtf.triggerFeatherSweep(), true);
assert.equal(hrtf.triggerDrawBlade(), true);
assert.equal(hrtf.triggerImpact(), true);
assert.equal(hrtf.triggerPalmSettle(), true);
assert.equal(hrtf.triggerComboSlash(2), true);
assert.ok(hrtf.getActiveVoiceCount() >= 5);
assert.ok(mockCtx._sources.length >= 10);

const busBeforeCancel = hrtf.stageBusGain;
hrtf.cancel();
assert.equal(busBeforeCancel.gain.value, 0, 'cancel() must zero stage bus gain immediately');
assert.equal(busBeforeCancel.disconnected, true, 'cancel() must disconnect active stage bus');
assert.equal(hrtf.getActiveVoiceCount(), 0, 'cancel() must clear 100% of active voices');
for (const s of mockCtx._sources) {
  assert.equal(s.stopped, true, 'cancel() must call stop() on every active source');
  assert.equal(s.disconnected, true, 'cancel() must disconnect every active source');
}

// Mute switch silences masterGain and blocks spawning new voices
hrtf.setMuted(true);
assert.equal(hrtf.masterGain.gain.value, 0);
assert.equal(hrtf.triggerImpact(), false);
assert.equal(hrtf.getActiveVoiceCount(), 0);

hrtf.dispose();
assert.equal(mockCtx.closed, true);

console.log(JSON.stringify({
  ok: true,
  frameCount: exp1.frameCount,
  impactFloorFrame: exp1.impactFloorFrame,
  impactCeilFrame: exp1.impactCeilFrame,
  impactDispatchedFrame: exp1.impactDispatchedFrame,
  impactAudioSampleOffset: exp1.impactAudioSampleOffset,
  digest: exp1.frameDigest,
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
        Assert(proc.WaitForExit(15_000), "Node 纯逻辑校验超时");
        AssertEq(0, proc.ExitCode, $"Node 纯逻辑校验失败 (exit={proc.ExitCode})\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");

        string lastLine = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
        using var doc = JsonDocument.Parse(lastLine);
        var root = doc.RootElement;
        Assert(root.GetProperty("ok").GetBoolean(), "Node 校验结果 ok 不为 true");
        AssertEq(csReport.FrameCount, root.GetProperty("frameCount").GetInt32(), "JS 与 C# 60fps 帧数不一致");
        AssertEq(csReport.ImpactFloorFrame!.Value, root.GetProperty("impactFloorFrame").GetInt32(), "JS 与 C# 2.92s 下界帧不一致");
        AssertEq(csReport.ImpactCeilFrame!.Value, root.GetProperty("impactCeilFrame").GetInt32(), "JS 与 C# 2.92s 上界帧不一致");
        AssertEq(csReport.ImpactDispatchedFrame!.Value, root.GetProperty("impactDispatchedFrame").GetInt32(), "JS 与 C# 2.92s 补发帧不一致");
        AssertEq(csReport.ImpactAudioSampleOffset!.Value, root.GetProperty("impactAudioSampleOffset").GetInt64(), "JS 与 C# 48kHz 采样偏移不一致");

        Console.WriteLine($"STAGE_DAWN_NODE_LOGIC_OK | frames={csReport.FrameCount} | impact=175..176@140160 | digest={root.GetProperty("digest").GetString()}");
    }

    internal static void TestLiveWebView2DawnPerformanceComboReducedFlashCancelAndS3Cleanup()
    {
        string tmpUdf = Path.Combine(Path.GetTempPath(), "ftc-stage-dawn-udf-" + Guid.NewGuid().ToString("N")[..8]);
        string tmpCreator = Path.Combine(Path.GetTempPath(), "ftc-stage-dawn-creator-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpCreator);

        string? modelsDir = TryLocateRepoDir("assets", "models");
        string? webDistDir = LocateRepoDir("src", "FtcSwitcher.StageHost", "web", "dist");
        string? sampleVrm = modelsDir is not null && File.Exists(Path.Combine(modelsDir, "Sendagaya_Shibu.vrm"))
            ? "Sendagaya_Shibu.vrm"
            : null;

        uint capturedBrowserPid = 0;
        int capturedChildPid = 0;
        List<int> preS3Tree = [];

        try
        {
            var initialOpts = new StageRenderOptions(
                NprEnabled: true,
                OutlineEnabled: true,
                SdfFaceShadowEnabled: true,
                SteppedAnimationEnabled: true,
                SteppedAnimationFps: 12,
                ModelRelativePath: sampleVrm);

            using var backend = new WebView2StageBackend(new WebView2StageHostOptions(
                UserDataFolder: tmpUdf,
                CreatorAssetsDirectory: tmpCreator,
                ModelsDirectory: modelsDir,
                WebDistDirectory: webDistDir,
                ForceHwndFallback: false,
                InitialRenderOptions: initialOpts));

            bool started = backend.StartAsync(new Rectangle(180, 120, 420, 520), IntPtr.Zero, timeoutMs: 20_000)
                .GetAwaiter().GetResult();
            Assert(started, $"WebView2StageBackend 启动失败：{backend.LastError}");
            Assert(backend.IsReady, "启动后 IsReady 必须为 true");
            Assert(backend.IsDeElevated && backend.IsJobBound, "子宿主必须降权并绑定 Job Object");
            Assert(backend.ChildPid is > 0 && backend.BrowserPid > 0, "必须上报有效子宿主与浏览器 PID");

            capturedChildPid = backend.ChildPid!.Value;
            capturedBrowserPid = backend.BrowserPid;

            // Wait for async VRM load + initial shader compilation to settle before frame-rate measurements.
            if (sampleVrm is not null)
            {
                var vrmSw = Stopwatch.StartNew();
                bool loaded = backend.LastReady?.VrmLoaded == true;
                string? lastErr = null;
                while (!loaded && vrmSw.ElapsedMilliseconds < 6000)
                {
                    var probeTel = backend.RequestTelemetryAsync(2000).GetAwaiter().GetResult();
                    if (probeTel is not null)
                    {
                        lastErr = probeTel.ErrorCategory;
                        if (probeTel.VrmLoaded)
                        {
                            loaded = true;
                            break;
                        }
                    }
                    Thread.Sleep(150);
                }
                Assert(loaded, $"样本 VRM ({sampleVrm}) 未能在 6s 内加载完成 (err={lastErr ?? "none"})");
            }

            // 1. Trigger 《一羽破晓》 (Quality tier + T-14 Smear + 12fps stepped skeleton compatibility)
            var dawnAck = backend.SendControlAsync(new StageControlCommand(
                RequestId: "dawn-r-start-1",
                PlayInstanceId: "dawn-inst-1",
                WorkVersion: "tier=Quality;smear=1;muted=1",
                MotionId: "dawn_r",
                StartTimeUs: 2_640_000,
                Cancel: false)).GetAwaiter().GetResult();
            Assert(dawnAck is { Accepted: true, Deduplicated: false, Cancelled: false }, $"触发《一羽破晓》失败：{dawnAck}");

            Thread.Sleep(350);
            var tel1 = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Thread.Sleep(750);
            var tel2 = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Assert(tel1 is not null && tel2 is not null, "获取《一羽破晓》运行期遥测失败");
            long dRender = tel2!.RenderFrameCount - tel1!.RenderFrameCount;
            long dBones = tel2.BoneStepCount - tel1.BoneStepCount;
            Assert(dRender > 0,
                $"《一羽破晓》运行期间渲染帧数必须持续推进 (t1={tel1.RenderFrameCount}, t2={tel2.RenderFrameCount})");
            Assert(dBones > 0,
                $"12fps 抽帧与涂抹帧联调期间骨骼步进必须推进 (t1={tel1.BoneStepCount}, t2={tel2.BoneStepCount})");
            if (dRender >= 20)
            {
                Assert(dBones < dRender, $"12fps 骨骼抽帧与涂抹帧联调期间骨骼步数应低于渲染帧数：dRender={dRender}, dBones={dBones}");
            }
            Assert(string.IsNullOrEmpty(tel2.ErrorCategory), $"《一羽破晓》运行期间不得出现错误：{tel2.ErrorCategory}");

            // 2. Deterministic seek to 2.92s impact + pause + resume
            var seekAck = backend.SendControlAsync(new StageControlCommand(
                RequestId: "dawn-r-seek-292",
                PlayInstanceId: "dawn-inst-1",
                WorkVersion: "ftcskill/v2",
                MotionId: "dawn_r:seek",
                StartTimeUs: 2_920_000,
                Cancel: false)).GetAwaiter().GetResult();
            Assert(seekAck is { Accepted: true, Cancelled: false }, $"seekUs(2.92s) 失败：{seekAck}");

            var pauseAck = backend.SendControlAsync(new StageControlCommand(
                RequestId: "dawn-r-pause-1",
                PlayInstanceId: "dawn-inst-1",
                WorkVersion: "ftcskill/v2",
                MotionId: "dawn_r:pause",
                StartTimeUs: 2_920_000,
                Cancel: false)).GetAwaiter().GetResult();
            Assert(pauseAck is { Accepted: true }, $"pause 失败：{pauseAck}");
            Thread.Sleep(150);

            // 3. Reduced-flash 《一羽破晓》 in PowerSave tier
            var reducedAck = backend.SendControlAsync(new StageControlCommand(
                RequestId: "dawn-r-reduced-1",
                PlayInstanceId: "dawn-inst-2",
                WorkVersion: "tier=PowerSave;reducedFlash=1;muted=1",
                MotionId: "dawn_r",
                StartTimeUs: 2_900_000,
                Cancel: false)).GetAwaiter().GetResult();
            Assert(reducedAck is { Accepted: true, Cancelled: false }, $"减闪《一羽破晓》触发失败：{reducedAck}");
            Thread.Sleep(250);

            // 4. Q 3-hit combo rapid queueing (3 strikes queued via distinct RequestIds)
            for (int q = 1; q <= 3; q++)
            {
                var qAck = backend.SendControlAsync(new StageControlCommand(
                    RequestId: $"dawn-q-strike-{q}",
                    PlayInstanceId: "dawn-combo-1",
                    WorkVersion: "tier=Balanced;smear=1;muted=1",
                    MotionId: "dawn_q",
                    StartTimeUs: 0,
                    Cancel: false)).GetAwaiter().GetResult();
                Assert(qAck is { Accepted: true, Deduplicated: false, Cancelled: false },
                    $"Q 连击第 {q} 式触发/排队失败：{qAck}");
                Thread.Sleep(80);
            }

            // 5. Cancel Q combo (clears queue + 100% silence + smear reset)
            var cancelAck = backend.SendControlAsync(new StageControlCommand(
                RequestId: "dawn-q-cancel-1",
                PlayInstanceId: "dawn-combo-1",
                WorkVersion: "ftcskill/v2",
                MotionId: "dawn_q",
                StartTimeUs: 0,
                Cancel: true)).GetAwaiter().GetResult();
            Assert(cancelAck is { Accepted: true, Cancelled: true }, $"取消演出指令失败：{cancelAck}");

            // 6. Static tier check & verify async 64x64 hit mask + frame progression still healthy
            var staticAck = backend.SendControlAsync(new StageControlCommand(
                RequestId: "dawn-tier-static-1",
                PlayInstanceId: "dawn-static-1",
                WorkVersion: "tier=Static",
                MotionId: "dawn_r",
                StartTimeUs: 0,
                Cancel: false)).GetAwaiter().GetResult();
            Assert(staticAck is { Accepted: true }, $"Static 档位切换失败：{staticAck}");

            Thread.Sleep(260);
            var telAfter = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Assert(telAfter is not null && telAfter.RenderFrameCount > tel2.RenderFrameCount,
                $"连击/减闪/取消后舞台渲染帧必须持续健康推进 (before={tel2.RenderFrameCount}, after={telAfter?.RenderFrameCount})");

            var maskSw = Stopwatch.StartNew();
            while (maskSw.ElapsedMilliseconds < 3000 && backend.LatestHitMask is null)
                Thread.Sleep(40);
            Assert(backend.LatestHitMask is { Width: 64, Height: 64 }, "单采样 Z-Buffer 异步 64x64 掩码缺失");

            // 7. S3 hibernation complete teardown: 0 leftover StageHost / msedgewebview2.exe
            preS3Tree = WebView2StageBackend.FindProcessTreePids([capturedBrowserPid, (uint)capturedChildPid]);
            Assert(preS3Tree.Count >= 2, $"S3 休眠前应存在活跃 StageHost + msedgewebview2 进程树，实际 {preS3Tree.Count}");

            backend.SetRunState(StageRunState.S3Hibernated);
            Assert(!backend.IsReady, "S3 休眠后 IsReady 必须为 false");
            AssertEq(0, backend.LastTerminationRemainingProcesses, "S3 休眠后残留进程数必须为 0");

            var postS3Tree = WebView2StageBackend.FindProcessTreePids([capturedBrowserPid, (uint)capturedChildPid]);
            AssertEq(0, postS3Tree.Count, $"S3 休眠后仍存在子进程：{string.Join(",", postS3Tree)}");

            int aliveFromSnapshot = CountAliveStageProcesses(preS3Tree);
            AssertEq(0, aliveFromSnapshot, $"S3 休眠后仍有 {aliveFromSnapshot} 个 StageHost/msedgewebview2 残留");

            Console.WriteLine(
                $"STAGE_DAWN_LIVE_OK | path={backend.DisplayPath} | renderer={backend.LastReady?.Renderer} | " +
                $"frames={telAfter!.RenderFrameCount} | hitMaskSeq={backend.LatestHitMask!.Sequence} | " +
                $"preS3Procs={preS3Tree.Count} | remainingAfterS3=0");
        }
        finally
        {
            TryDeleteDir(tmpUdf);
            TryDeleteDir(tmpCreator);
        }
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
        for (int i = 0; i < 3; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(120);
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
        return TryLocateRepoDir(relativeParts)
            ?? throw new DirectoryNotFoundException($"无法定位仓库目录：{Path.Combine(relativeParts)}");
    }

    private static string? TryLocateRepoDir(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (Directory.Exists(candidate)) return candidate;
        }
        string fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relativeParts).ToArray());
        return Directory.Exists(fromCwd) ? fromCwd : null;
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
