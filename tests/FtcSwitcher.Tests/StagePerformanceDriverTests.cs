using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FtcSwitcher.Companion;
using FtcSwitcher.Forge;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class StagePerformanceDriverTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("STAGE_PERFORMANCE_DRIVER_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"STAGE_PERFORMANCE_DRIVER_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        Test1_RealBuiltInVrmLoadingAndCapabilityAudit();
        Test2_DawnUltimate60Fps312FramesSyncAndDeterminism();
        Test3_QThreeHitComboImpactsAndInertialSmoothness();
        Test4_ForgeToStageHotLoadRoundTripAndSecurityRejection();
        Test5_FiftyRoundRandomCancelStressZeroPopAndLatency();
        Test6_RouterMeetingAndAntiCheatS3ImmediateAbortNoBacklogReplay();
        Test7_IdempotentDisposeCleanup();
    }

    // ==================== 1. Real built-in VRMs loading & read-only capability audit ====================

    private static void Test1_RealBuiltInVrmLoadingAndCapabilityAudit()
    {
        string modelsDir = ResolveModelsDirectory();
        string[] expectedFiles =
        [
            "Sendagaya_Shibu.vrm",
            "Sendagaya_Shino.vrm",
            "Vita.vrm"
        ];

        var spyBackend = new SpyStageBackend();
        spyBackend.StartAsync(new Rectangle(0, 0, 320, 384), IntPtr.Zero).GetAwaiter().GetResult();

        using var driver = new StagePerformanceDriver(directBackend: spyBackend);

        foreach (string fileName in expectedFiles)
        {
            string fullPath = Path.Combine(modelsDir, fileName);
            Assert(File.Exists(fullPath), $"缺少内置真实 VRM：{fileName}");
            string shaBefore = ComputeFileSha256Hex(fullPath);

            var binding = driver.LoadAndAuditCharacter(fullPath);

            Assert(binding.ReadOnlyVerified, $"{fileName} ReadOnlyVerified 应为 true");
            Assert(binding.SourceLabel == fileName && !binding.SourceLabel.Contains('\\') && !binding.SourceLabel.Contains('/'),
                $"{fileName} SourceLabel 仅允许保留文件名，不得泄漏本机路径：{binding.SourceLabel}");
            Assert(binding.BoneWeightAudit is not null, $"{fileName} 必须产出 BoneWeightAudit");
            Assert(binding.WeightedBoneOverflowCount == 0 && binding.BoneWeightAudit!.OverflowedWeightedJointCount == 0,
                $"{fileName} 实权骨溢出必须为 0，实际 {binding.WeightedBoneOverflowCount}");
            Assert(binding.BoneWeightAudit!.FitsWithoutWeightedLoss, $"{fileName} 应无损装入 128 槽 GPU 调色板");
            Assert(binding.HasHumanoidSkeleton && binding.CapabilityReport.Humanoid.Passed, $"{fileName} 应通过人形骨骼审计");
            Assert(binding.HasExpressionCapability && binding.CapabilityReport.Expression.Passed, $"{fileName} 应通过表情能力审计");
            Assert(binding.RecommendedTier == CharacterCapabilityTier.Expression,
                $"{fileName} 推荐能力等级应为 Expression，实际 {binding.RecommendedTier}");
            Assert(binding.HasSpringBones && binding.SpringBoneChainCount > 0 && binding.SecondaryChains.Count > 0,
                $"{fileName} 应检测到真实 VRM SpringBone 链并映射次级物理");
            Assert(binding.OrientationCheck.IsUpright && binding.OrientationCheck.IsLeftRightConsistent,
                $"{fileName} 骨架静止朝向审计异常：{string.Join("; ", binding.OrientationCheck.Notes)}");
            Assert(binding.RetargetHipHeightScale is > 0.5f and < 2.0f,
                $"{fileName} 重定向髋高基准比例异常：{binding.RetargetHipHeightScale:F3}");
            Assert(binding.BaselineFootDriftPassed && binding.BaselineFootDriftMeters <= MotionRetargetingService.DefaultMaxFootDriftMeters,
                $"{fileName} 基线站姿支撑脚漂移超标：{binding.BaselineFootDriftMeters * 100f:F2} cm");
            Assert(binding.DegradationStrategies.Any(s => s.StartsWith("arkit52_degraded_map:", StringComparison.Ordinal)),
                $"{fileName} 应记录 52 通道精细面捕降级策略");
            Assert(ReferenceEquals(driver.ActiveCharacter, binding), $"{fileName} 加载后应成为 ActiveCharacter");

            // Smoke-step 5 frames bound to this real VRM to verify retargeting + 5-layer pose blending.
            for (int f = 0; f < 5; f++)
            {
                var step = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
                Assert(step.BackendPushed, $"{fileName} 帧 {f} 应成功推帧");
                Assert(step.PoseSnapshot.PrimaryBonesImmutableAfterLayer3, $"{fileName} Layer 4 严禁反向改写主骨");
                Assert(step.PoseSnapshot.SecondaryChainCount == binding.SecondaryChains.Count,
                    $"{fileName} 次级物理链数量应与绑定一致");
            }

            string shaAfter = ComputeFileSha256Hex(fullPath);
            Assert(shaBefore == shaAfter, $"{fileName} 加载与审计严禁修改磁盘 .vrm 原件！");

            Console.WriteLine(
                $"  [T1 VRM] {fileName}: tier={binding.RecommendedTier} weighted={binding.BoneWeightAudit.UniqueWeightedJointCount}/{binding.BoneWeightAudit.MaxGpuBones} " +
                $"overflow={binding.WeightedBoneOverflowCount} springs={binding.SpringBoneChainCount} hipScale={binding.RetargetHipHeightScale:F3} drift={binding.BaselineFootDriftMeters * 100f:F2}cm");
        }
    }

    // ==================== 2. 60fps 312-frame 《一羽破晓》 sync & determinism ====================

    private static void Test2_DawnUltimate60Fps312FramesSyncAndDeterminism()
    {
        string shibuPath = Path.Combine(ResolveModelsDirectory(), "Sendagaya_Shibu.vrm");

        StagePlaybackDigest RunFullDawn(out SpyStageBackend spy, out List<StageFrameDispatchResult> frames)
        {
            spy = new SpyStageBackend();
            spy.StartAsync(new Rectangle(0, 0, 320, 384), IntPtr.Zero).GetAwaiter().GetResult();

            using var driver = new StagePerformanceDriver(directBackend: spy);
            driver.LoadAndAuditCharacter(shibuPath);

            var start = driver.PlayBuiltInDawnSkill();
            Assert(start.Succeeded && start.WorkId == "dawn_r" && start.DurationUs == FtcsUpgradeMapper.DawnDurationUs,
                $"启动《一羽破晓》失败：{start.BlockReason}");

            frames = new List<StageFrameDispatchResult>(312);
            for (int i = 0; i < 312; i++)
            {
                frames.Add(driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs));
            }

            Assert(driver.IsPerformanceCompleted, "312 帧后《一羽破晓》应精确完成");
            return driver.ComputePlaybackDigest();
        }

        var digest1 = RunFullDawn(out var spy1, out var frames1);
        var digest2 = RunFullDawn(out var spy2, out var frames2);

        Assert(frames1.Count == 312 && frames2.Count == 312, "应准确步进 312 帧");
        Assert(spy1.PushCount == 312 && spy2.PushCount == 312, $"312 帧应同步推帧 312 次，实际 {spy1.PushCount}");
        Assert(frames1[^1].WorkPositionUs == FtcsUpgradeMapper.DawnDurationUs && frames1[^1].IsPerformanceCompleted,
            $"第 312 帧应停在 5_200_000 us 并标记完成，实际 {frames1[^1].WorkPositionUs}");

        // Verify 2_920_000 us impact events fired strictly once, in the exact same frame, with 0 us drift!
        var allFired = frames1.SelectMany(f => f.FiredEvents.Select(ev => (f.FrameIndex, Event: ev))).ToList();
        var impactMarkers = allFired.Where(x => x.Event.EventId == "marker:impact").ToList();
        var impactVfx = allFired.Where(x => x.Event.EventId == "vfx:cue:dawn_impact_arc").ToList();
        var impactAudio = allFired.Where(x => x.Event.EventId == "audio:cue:dawn_hit_sfx").ToList();
        var impactFlash = allFired.Where(x => x.Event.EventId == "lighting:flash:dawn_light_impact").ToList();

        Assert(impactMarkers.Count == 1, $"marker:impact 整场必须仅触发一次，实际 {impactMarkers.Count}");
        Assert(impactVfx.Count == 1, $"vfx:cue:dawn_impact_arc 整场必须仅触发一次，实际 {impactVfx.Count}");
        Assert(impactAudio.Count == 1, $"audio:cue:dawn_hit_sfx 整场必须仅触发一次，实际 {impactAudio.Count}");
        Assert(impactFlash.Count == 1, $"lighting:flash:dawn_light_impact 整场必须仅触发一次，实际 {impactFlash.Count}");

        Assert(impactMarkers[0].Event.TimeUs == FtcsUpgradeMapper.DawnImpactUs
            && impactVfx[0].Event.TimeUs == FtcsUpgradeMapper.DawnImpactUs
            && impactAudio[0].Event.TimeUs == FtcsUpgradeMapper.DawnImpactUs
            && impactFlash[0].Event.TimeUs == FtcsUpgradeMapper.DawnImpactUs,
            "命中标记/特效/音效/光照闪屏时间戳必须全部精确等于 2_920_000 us（零漂移）");

        int impactFrame = impactMarkers[0].FrameIndex;
        Assert(impactFrame == 175, $"2.92s 命中事件应落在第 175 帧，实际 {impactFrame}");
        Assert(impactVfx[0].FrameIndex == impactFrame
            && impactAudio[0].FrameIndex == impactFrame
            && impactFlash[0].FrameIndex == impactFrame,
            "动作命中/特效/音效/闪屏必须在同一帧同步触发（零帧漂移）");

        // Verify hit-stop freezes local motion time at 2_920_000 us across [2_920_000, 3_060_000) while master clock advances.
        var hitStopFrames = frames1.Where(f => f.WorkPositionUs is >= 2_930_000L and <= 3_055_000L).ToList();
        Assert(hitStopFrames.Count >= 5, "应捕获顿帧区间样本");
        foreach (var hf in hitStopFrames)
        {
            Assert(hf.LocalMotionTimeUs == FtcsUpgradeMapper.DawnImpactUs,
                $"顿帧区间内 LocalMotionTimeUs 应冻结在 2_920_000 us，实际 {hf.LocalMotionTimeUs}");
        }

        // Verify total unique events == compiled events and zero duplicates.
        int expectedCompiledEvents = FtcsUpgradeMapper.CreateDawnUltimateWork().CompileOneShotEvents().Count;
        Assert(digest1.DuplicateEventCount == 0, $"不得出现重复事件，实际 {digest1.DuplicateEventCount}");
        Assert(digest1.TotalUniqueEventsFired == expectedCompiledEvents,
            $"312 帧应完整派发全部 {expectedCompiledEvents} 个事件，实际 {digest1.TotalUniqueEventsFired}");
        Assert(digest1.FiredMarkersUs["impact"] == FtcsUpgradeMapper.DawnImpactUs, "摘要应精确记录 impact=2_920_000");

        // Two independent runs must produce 100% identical digest SHA-256 & event timeline!
        Assert(digest1.DigestSha256 == digest2.DigestSha256,
            $"两次独立运行 ComputePlaybackDigest() 必须 100% 一致：{digest1.DigestSha256} vs {digest2.DigestSha256}");
        Assert(digest1.EventTimeline.SequenceEqual(digest2.EventTimeline),
            "两次独立运行事件时间线必须逐条完全一致");

        Console.WriteLine(
            $"  [T2 Dawn312] frames={digest1.TotalFramesStepped} impactFrame={impactFrame} impactUs={digest1.FiredMarkersUs["impact"]} " +
            $"uniqueEvents={digest1.TotalUniqueEventsFired} dup={digest1.DuplicateEventCount} sha={digest1.DigestSha256[..16]}...");
    }

    // ==================== 3. Q 3-hit combo (0.30 / 1.02 / 2.08s) & inertial continuity ====================

    private static void Test3_QThreeHitComboImpactsAndInertialSmoothness()
    {
        string shinoPath = Path.Combine(ResolveModelsDirectory(), "Sendagaya_Shino.vrm");
        var spy = new SpyStageBackend();
        spy.StartAsync(new Rectangle(0, 0, 320, 384), IntPtr.Zero).GetAwaiter().GetResult();

        using var driver = new StagePerformanceDriver(directBackend: spy);
        driver.LoadAndAuditCharacter(shinoPath);

        // Warm-up idle + FSM transition check (SitDown -> StandUp -> Idle)
        for (int i = 0; i < 6; i++)
            driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);

        var start = driver.PlayBuiltInQCombo(unlockedSteps: 1);
        Assert(start.Succeeded && start.WorkId == StagePerformanceDriver.DawnQComboWorkId, "启动 Q 连击第 1 段失败");

        // Step 12 frames (~200 ms), then queue step 2 & step 3 seamlessly without restarting clock
        var comboFrames = new List<StageFrameDispatchResult>(200);
        for (int i = 0; i < 12; i++)
            comboFrames.Add(driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs));

        Assert(driver.QueueNextQComboStep(), "应允许在连击中入队第 2 段");
        Assert(driver.QueueNextQComboStep(), "应允许在连击中入队第 3 段");
        Assert(!driver.QueueNextQComboStep(), "超过 3 段不得继续入队");

        // Step remaining frames to complete 2.55s (total 153 frames @ 16_667 us) + 30 settle frames back to Idle
        for (int i = 12; i < 183; i++)
            comboFrames.Add(driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs));

        var digest = driver.ComputePlaybackDigest();
        Assert(digest.DuplicateEventCount == 0, "Q 三连击不得出现重复事件");
        Assert(digest.FiredMarkersUs["impact_1"] == StagePerformanceDriver.DawnQComboImpact1Us,
            $"impact_1 应为 300_000 us，实际 {digest.FiredMarkersUs["impact_1"]}");
        Assert(digest.FiredMarkersUs["impact_2"] == StagePerformanceDriver.DawnQComboImpact2Us,
            $"impact_2 应为 1_020_000 us，实际 {digest.FiredMarkersUs["impact_2"]}");
        Assert(digest.FiredMarkersUs["impact_3"] == StagePerformanceDriver.DawnQComboImpact3Us,
            $"impact_3 应为 2_080_000 us，实际 {digest.FiredMarkersUs["impact_3"]}");

        // Verify audio & VFX cues synchronize at exact 0.30 / 1.02 / 2.08s with 0 us drift
        foreach (var (idx, expectedUs) in new[]
        {
            (1, StagePerformanceDriver.DawnQComboImpact1Us),
            (2, StagePerformanceDriver.DawnQComboImpact2Us),
            (3, StagePerformanceDriver.DawnQComboImpact3Us)
        })
        {
            var mEv = digest.EventTimeline.Single(e => e.EventId == $"marker:impact_{idx}");
            var vEv = digest.EventTimeline.Single(e => e.EventId == $"vfx:cue:combo_vfx_{idx}");
            var aEv = digest.EventTimeline.Single(e => e.EventId == $"audio:cue:combo_slash_{idx}");
            Assert(mEv.EventTimeUs == expectedUs && vEv.EventTimeUs == expectedUs && aEv.EventTimeUs == expectedUs,
                $"Q 第 {idx} 击标记/特效/音频时间戳必须均为 {expectedUs} us");
            Assert(mEv.FrameIndex == vEv.FrameIndex && vEv.FrameIndex == aEv.FrameIndex,
                $"Q 第 {idx} 击标记/特效/音频必须在同一帧同步触发");
        }

        // Verify strike-3 hit-stop [2_080_000, 2_145_000) freezes dawn_3 local motion time
        var strike3HitStop = comboFrames.Where(f => f.WorkPositionUs is >= 2_090_000L and <= 2_140_000L).ToList();
        Assert(strike3HitStop.Count >= 2, "应捕获 Q 第 3 击顿帧区间");
        foreach (var f in strike3HitStop)
        {
            Assert(f.LocalMotionTimeUs == StagePerformanceDriver.DawnQComboImpact3Us,
                $"Q 第 3 击顿帧期间动作局部时间应冻结在 2_080_000 us，实际 {f.LocalMotionTimeUs}");
        }

        // Verify smooth continuous pose across all beat transitions (dawn_1 -> dawn_2 -> dawn_3 -> Idle), zero NaN/pop
        float maxFrameDelta = 0f;
        int maxFrameIdx = -1;
        float maxBoundaryDelta = 0f;
        int[] transitionFrames = [0, 39, 86, 153];
        for (int i = 0; i < comboFrames.Count; i++)
        {
            var f = comboFrames[i];
            Assert(float.IsFinite(f.PoseSnapshot.MaxJointAngleDeltaRad), "关节角步进不得出现 NaN/Inf");
            Assert(f.PoseSnapshot.PrimaryBonesImmutableAfterLayer3, "Layer 4 不得改写主骨");
            if (f.PoseSnapshot.MaxJointAngleDeltaRad > maxFrameDelta)
            {
                maxFrameDelta = f.PoseSnapshot.MaxJointAngleDeltaRad;
                maxFrameIdx = i;
            }
            if (Array.IndexOf(transitionFrames, i) >= 0 && f.PoseSnapshot.MaxJointAngleDeltaRad > maxBoundaryDelta)
                maxBoundaryDelta = f.PoseSnapshot.MaxJointAngleDeltaRad;
        }
        // Beat transition boundaries (Idle->dawn_1->dawn_2->dawn_3->Idle) must inertialize smoothly without pop;
        // authored Curve.Strike katana swing peaks stay strictly finite and well below any 180-deg flip.
        Assert(maxBoundaryDelta < 0.35f,
            $"Q 三连击段落切换边界存在姿态突变弹跳：maxBoundaryDelta={maxBoundaryDelta:F4} rad");
        Assert(maxFrameDelta < 1.35f,
            $"Q 三连击单帧最大关节角步进异常（帧 {maxFrameIdx}）：{maxFrameDelta:F4} rad");

        // After 30 settle frames post-combo, character is back in Idle with zero residual trail/audio
        var tail = comboFrames[^1];
        Assert(tail.FsmState == BasicMotionState.Idle && !tail.IsPerformanceActive && !tail.HasResidualEffectsOrAudio,
            "Q 三连击结束后应平滑回归 Idle 且零残余特效/音频");

        // Also exercise FSM posture bridge (SitDown -> StandUp -> DrawBlade) verifying smooth continuity
        float fsmMaxStep = 0f;
        driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs, new StageDriverInput(RequestedMotionState: BasicMotionState.SitDown));
        for (int i = 0; i < 55; i++)
            fsmMaxStep = MathF.Max(fsmMaxStep, driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs).PoseSnapshot.MaxJointAngleDeltaRad);
        Assert(driver.CurrentFsmPosture == PostureKind.Sitting, "坐下动作完成后应处于 Sitting 姿态");

        driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs, new StageDriverInput(RequestedMotionState: BasicMotionState.DrawBlade));
        Assert(driver.CurrentFsmState == BasicMotionState.StandUp, "坐姿请求拔刀必须先自动桥接 StandUp");
        for (int i = 0; i < 60; i++)
            fsmMaxStep = MathF.Max(fsmMaxStep, driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs).PoseSnapshot.MaxJointAngleDeltaRad);
        Assert(fsmMaxStep < 0.35f, $"FSM 姿态桥接单帧角步进应平滑，实际 {fsmMaxStep:F4} rad");

        Console.WriteLine(
            $"  [T3 QCombo] hits=({digest.FiredMarkersUs["impact_1"]},{digest.FiredMarkersUs["impact_2"]},{digest.FiredMarkersUs["impact_3"]}) " +
            $"maxBoundaryStep={maxBoundaryDelta:F4}rad maxStrikeStep={maxFrameDelta:F4}rad@f{maxFrameIdx} maxFsmStep={fsmMaxStep:F4}rad");
    }

    // ==================== 4. Forge -> Stage hot-load E2E & security rejection ====================

    private static void Test4_ForgeToStageHotLoadRoundTripAndSecurityRejection()
    {
        var store = new ForgeProjectStore();
        const string skillId = "forge_e2e_blade_v1";
        var session = store.CreateProject(
            projectId: skillId,
            title: "工坊三轨热载演武",
            characterId: "dawn",
            durationUs: 2_000_000L,
            markersUs: new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["impact"] = 1_000_000L,
                ["finisher"] = 1_600_000L
            });

        // Edit all 3 Forge-editable tracks (Motion, Vfx, Camera)
        Assert(session.Execute(new ReplaceMotionTrackCommand(
        [
            new MotionTrackClip("forge_m1", 0L, 1_000_000L, "builtin:dawn_1", ContactMarker: "impact"),
            new MotionTrackClip("forge_m2", 1_000_000L, 2_000_000L, "builtin:dawn_2", ContactMarker: "finisher")
        ])).Success, "工坊编辑动作轨失败");

        Assert(session.Execute(new AddVfxCueCommand(
            new VfxTrackCue(
                Id: "forge_vfx_impact",
                StartUs: 1_000_000L,
                EndUs: 1_450_000L,
                AssetRef: "builtin:dawn_slash_arc",
                Anchor: "blade.tip",
                MarkerRef: "impact",
                FallbackAssetRef: "builtin:dawn_slash_atlas",
                OcclusionMode: VfxOcclusionMode.DepthTested,
                MaxParticles: 480))).Success, "工坊编辑特效轨失败");

        Assert(session.Execute(new AddCameraSegmentCommand(
            new CameraTrackSegment(
                Id: "forge_cam_cut",
                StartUs: 1_000_000L,
                EndUs: 2_000_000L,
                Framing: "impact_closeup",
                YawDeg: 20f,
                PitchDeg: -4f,
                Zoom: 1.40f,
                ShakeIntensity: 0.30f,
                IsCut: true))).Success, "工坊编辑镜头轨失败");

        var saved = store.SaveProject(skillId, "三轨联调完稿");
        Assert(saved.Version == 2 && saved.AffectedTracks.Count == 3, "工坊保存快照应涵盖 Motion/Vfx/Camera 三轨");

        // A. Run Forge Preview directly on session.CurrentWork
        using var forgePreviewDriver = new StagePerformanceDriver();
        var prevStart = forgePreviewDriver.PlayWork(session.CurrentWork);
        Assert(prevStart.Succeeded, "工坊预览启动失败");
        for (int i = 0; i < 120; i++)
            forgePreviewDriver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
        Assert(forgePreviewDriver.IsPerformanceCompleted, "工坊预览 120 帧应完成 2.0s 作品");
        var previewDigest = forgePreviewDriver.ComputePlaybackDigest();

        // B. Export redacted .ftcskill package via ForgeSkillExporter
        var export = ForgeSkillExporter.Export(session);
        Assert(export.Success && export.PackageBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(export.PackageSha256),
            $"工坊脱敏导出失败：{string.Join("; ", export.BlockingReasons.Select(b => b.Message))}");

        // C. Hot-load onto Desktop Stage Driver and play identically
        var spyBackend = new SpyStageBackend();
        spyBackend.StartAsync(new Rectangle(0, 0, 320, 384), IntPtr.Zero).GetAwaiter().GetResult();
        using var stageDriver = new StagePerformanceDriver(directBackend: spyBackend);
        stageDriver.LoadAndAuditCharacter(Path.Combine(ResolveModelsDirectory(), "Vita.vrm"));

        var hotLoad = stageDriver.HotLoadForgeSkillPackage(
            export.PackageBytes!,
            expectedSkillId: skillId,
            expectedPackageSha256: export.PackageSha256);

        Assert(hotLoad.Succeeded && hotLoad.ValidationResult is { IsValid: true },
            $"舞台热载工坊作品包失败：{hotLoad.Message}");
        Assert(hotLoad.WorkId == skillId && hotLoad.LoadedWork is not null, "热载 WorkId 应一致");

        for (int i = 0; i < 120; i++)
            stageDriver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
        Assert(stageDriver.IsPerformanceCompleted, "舞台热载作品 120 帧应完成播放");
        var stageDigest = stageDriver.ComputePlaybackDigest();

        // Single source of truth verification: Forge preview vs Desktop Stage 100% identical digest & 0 us drift!
        Assert(previewDigest.DigestSha256 == stageDigest.DigestSha256,
            $"工坊预览与桌面舞台回放摘要必须 100% 一致：{previewDigest.DigestSha256} vs {stageDigest.DigestSha256}");
        Assert(stageDigest.FiredMarkersUs["impact"] == 1_000_000L && stageDigest.FiredMarkersUs["finisher"] == 1_600_000L,
            "热载作品关键命中标记时间戳必须误差 0 us");
        Assert(stageDigest.EventTimeline.Any(e => e.EventId == "vfx:cue:forge_vfx_impact" && e.EventTimeUs == 1_000_000L),
            "热载作品应精准触发工坊编辑的 VFX 事件");
        Assert(stageDigest.EventTimeline.Any(e => e.EventId == "camera:cut:forge_cam_cut" && e.EventTimeUs == 1_000_000L),
            "热载作品应精准触发工坊编辑的镜头硬切事件");
        Assert(stageDigest.EventTimeline.Any(e => e.EventId == "audio:cue:tpl_audio_impact" && e.EventTimeUs == 1_000_000L),
            "热载作品应精准触发模板音频事件");

        // D. Security rejections: mismatch expectedSkillId, Zip-Slip traversal, tampered checksum, plaintext secret & unsafe flag!
        var wrongId = stageDriver.HotLoadForgeSkillPackage(export.PackageBytes!, expectedSkillId: "other_skill_id");
        Assert(!wrongId.Succeeded, "expectedSkillId 不匹配必须被拦截");

        byte[] zipSlipPkg = BuildRawZip(
            ("manifest.json", export.ManifestJson!),
            ("../escape.txt", "evil"));
        var slipRes = stageDriver.HotLoadForgeSkillPackage(zipSlipPkg);
        Assert(!slipRes.Succeeded && slipRes.ValidationResult is not null
            && slipRes.ValidationResult.Issues.Any(i => i.Code == SkillPackageErrorCode.UnsafeEntryPath),
            $"路径穿越技能包必须被拦截：{slipRes.Message}");

        byte[] tamperedPkg = TamperZipAddUndeclaredOrBadChecksum(export.ManifestJson!);
        var tamperRes = stageDriver.HotLoadForgeSkillPackage(tamperedPkg);
        Assert(!tamperRes.Succeeded && tamperRes.ValidationResult is not null
            && tamperRes.ValidationResult.Issues.Any(i => i.Code == SkillPackageErrorCode.EntryHashMismatch),
            $"篡改校验和技能包必须被拦截：{tamperRes.Message}");

        var secretNode = JsonNode.Parse(export.ManifestJson!)!.AsObject();
        secretNode["metadata"] = new JsonObject { ["token"] = "sk-proj-1234567890abcdefghijklmnopqrstuvwxyz1234" };
        byte[] secretPkg = BuildRawZip(("manifest.json", secretNode.ToJsonString()));
        var secretRes = stageDriver.HotLoadForgeSkillPackage(secretPkg);
        Assert(!secretRes.Succeeded && secretRes.ValidationResult is not null
            && secretRes.ValidationResult.Issues.Any(i => i.Code == SkillPackageErrorCode.SensitiveDataLeak),
            $"含明文凭据的技能包必须被拦截：{secretRes.Message}");

        var unsafeNode = JsonNode.Parse(export.ManifestJson!)!.AsObject();
        unsafeNode["tracks"]!["lighting"]![0]!["stageOnly"] = false;
        byte[] unsafeFlagPkg = BuildRawZip(("manifest.json", unsafeNode.ToJsonString()));
        var unsafeRes = stageDriver.HotLoadForgeSkillPackage(unsafeFlagPkg);
        Assert(!unsafeRes.Succeeded && unsafeRes.ValidationResult is not null
            && unsafeRes.ValidationResult.Issues.Any(i => i.Code == SkillPackageErrorCode.UnsafeTrackFlag),
            $"含非法标志 stageOnly=false 的技能包必须被拦截：{unsafeRes.Message}");

        Console.WriteLine(
            $"  [T4 Forge->Stage] workId={hotLoad.WorkId} digestMatch=100% ({stageDigest.DigestSha256[..16]}...) " +
            $"blocked=[wrongId, zipSlip, checksumTamper, plaintextSecret, unsafeFlag]");
    }

    // ==================== 5. 50-round random mid-performance cancel stress test ====================

    private static void Test5_FiftyRoundRandomCancelStressZeroPopAndLatency()
    {
        string shibuPath = Path.Combine(ResolveModelsDirectory(), "Sendagaya_Shibu.vrm");
        var spy = new SpyStageBackend();
        spy.StartAsync(new Rectangle(0, 0, 320, 384), IntPtr.Zero).GetAwaiter().GetResult();

        var observedCancels = new List<StageControlCommand>(50);
        using var driver = new StagePerformanceDriver(
            directBackend: spy,
            options: new StagePerformanceDriverOptions(
                OnControlCommandDispatched: cmd =>
                {
                    if (cmd.Cancel) observedCancels.Add(cmd);
                }));
        driver.LoadAndAuditCharacter(shibuPath);

        var rng = new Random(20261218);
        float worstInstantDeltaRad = 0f;
        float worstPostCancelStepRad = 0f;

        for (int round = 0; round < 50; round++)
        {
            bool useDawn = (round % 2) == 0;
            var started = useDawn ? driver.PlayBuiltInDawnSkill() : driver.PlayBuiltInQCombo(3);
            Assert(started.Succeeded, $"第 {round} 轮启动演出失败");

            // Random cancel point covering pre-swing, strike peak, hit-stop, wings, and settle.
            int stepsBeforeCancel = useDawn ? rng.Next(4, 295) : rng.Next(3, 140);
            for (int s = 0; s < stepsBeforeCancel; s++)
                driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);

            var cancelRes = driver.CancelActivePerformance($"stress_cancel_{round}");

            Assert(cancelRes.HadActivePerformance, $"第 {round} 轮取消时应处于活跃演出状态");
            Assert(cancelRes.InstantMaxJointAngleDeltaRad < 1e-4f,
                $"第 {round} 轮取消瞬间精确角距不得 >= 1e-4 rad，实际 {cancelRes.InstantMaxJointAngleDeltaRad:E3} rad");
            Assert(cancelRes.ResidualAudioCleared && cancelRes.ResidualTrailCleared
                && cancelRes.ResidualCameraOffsetCleared && !cancelRes.HasResidualEffectsOrAudio,
                $"第 {round} 轮取消后残余音效/拖尾/镜头偏移必须清零");
            Assert(cancelRes.CancelCommand.Cancel, $"第 {round} 轮必须发出 Cancel=true 控制指令");
            Assert(cancelRes.ResultingFsmState == BasicMotionState.Idle, $"第 {round} 轮取消后应立即切换至惯性 Idle");
            Assert(!driver.IsPerformanceActive && !driver.HasResidualEffectsOrAudio, $"第 {round} 轮驱动状态应无残余演出或特效");

            if (cancelRes.InstantMaxJointAngleDeltaRad > worstInstantDeltaRad)
                worstInstantDeltaRad = cancelRes.InstantMaxJointAngleDeltaRad;

            // Step 3 post-cancel frames verifying zero residual audio/trail and smooth spring decay.
            for (int post = 0; post < 3; post++)
            {
                var pf = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
                Assert(!pf.IsPerformanceActive && !pf.HasResidualEffectsOrAudio
                    && pf.ActiveAudioCueIds.Count == 0 && pf.ActiveVfxCueIds.Count == 0 && pf.ActiveBladeTrail01 == 0f,
                    $"第 {round} 轮取消后第 {post} 帧不得泄漏任何残余特效或音频");
                Assert(pf.FiredEvents.Count == 0, $"第 {round} 轮取消后不得继续触发旧演出事件");
                if (pf.PoseSnapshot.MaxJointAngleDeltaRad > worstPostCancelStepRad)
                    worstPostCancelStepRad = pf.PoseSnapshot.MaxJointAngleDeltaRad;
            }
        }

        var stats = driver.GetCancelLatencyStats();
        Assert(stats.SampleCount == 50, $"应记录 50 轮取消延迟样本，实际 {stats.SampleCount}");
        Assert(observedCancels.Count == 50, $"应派发 50 次 Cancel 控制指令，实际 {observedCancels.Count}");
        Assert(stats.P95Ms < 50.0, $"50 轮取消延迟 P95 必须 < 50 ms，实际 {stats.P95Ms:F3} ms");
        Assert(worstPostCancelStepRad < 0.45f, $"取消后平滑回归单帧角步进异常：{worstPostCancelStepRad:F4} rad");

        Console.WriteLine(
            $"  [T5 Cancel50] rounds=50 worstInstantDelta={worstInstantDeltaRad:E2}rad (<1e-4) " +
            $"p95={stats.P95Ms:F3}ms max={stats.MaxMs:F3}ms mean={stats.MeanMs:F3}ms");
    }

    // ==================== 6. Router meeting / anti-cheat S3 guard & zero backlog replay ====================

    private static void Test6_RouterMeetingAndAntiCheatS3ImmediateAbortNoBacklogReplay()
    {
        var spyBackend = new SpyStageBackend();
        using var router = new StageBackendRouter(new StageBackendRouterOptions(
            InitialCompanionMode: CompanionMode.InteractiveCompanion,
            InitialPreference: StageBackendPreference.WebView2,
            BackendFactory: _ => spyBackend));

        var routeRes = router.StartOrEnsureActiveBackendAsync(new Rectangle(100, 100, 320, 384)).GetAwaiter().GetResult();
        Assert(routeRes.Succeeded && spyBackend.IsReady && router.RunState == StageRunState.S0Active,
            $"路由器启动后端失败：{routeRes.Message}");

        using var driver = new StagePerformanceDriver(router: router);
        driver.LoadAndAuditCharacter(Path.Combine(ResolveModelsDirectory(), "Sendagaya_Shibu.vrm"));

        // --- Scenario A: Meeting mode ---
        Assert(driver.PlayBuiltInDawnSkill().Succeeded, "S0 正常状态下应可启动《一羽破晓》");
        for (int i = 0; i < 40; i++)
        {
            var f = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
            Assert(f.BackendPushed && !f.IsSuppressed, "正常状态下应持续推帧");
        }
        Assert(driver.IsPerformanceActive && spyBackend.PushCount == 40, "进入会议前应处于活跃演出且已推 40 帧");

        // Enter meeting mode -> S3Hibernated -> immediate abort, zero residual, zero push!
        var meetingSnap = router.EnterMeetingMode("team_screen_share");
        Assert(meetingSnap.IsActive && router.RunState == StageRunState.S3Hibernated, "会议模式必须立即进入 S3Hibernated");
        Assert(!driver.IsPerformanceActive && !driver.HasResidualEffectsOrAudio && driver.IsSuppressed,
            "进入会议模式瞬间必须立即中止演出且清零残余特效/音频");

        int pushCountAtMeeting = spyBackend.PushCount;
        for (int i = 0; i < 30; i++)
        {
            var sf = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
            Assert(sf.IsSuppressed && !sf.BackendPushed && sf.FiredEvents.Count == 0 && !sf.HasResidualEffectsOrAudio,
                $"会议模式第 {i} 帧必须严格零推帧、零事件、零残余");
        }
        Assert(spyBackend.PushCount == pushCountAtMeeting,
            $"会议模式期间后端推帧计数不得增长：{pushCountAtMeeting} -> {spyBackend.PushCount}");

        // Trying to trigger a skill during meeting mode must be refused and never queued!
        var blockedStart = driver.PlayBuiltInDawnSkill();
        Assert(!blockedStart.Succeeded, "会议模式期间不得启动演出或排队积压");

        // Exit meeting mode -> must NOT replay aborted performance or backlogged events!
        var exitSummary = router.ExitMeetingMode();
        Assert(exitSummary.ReplayedBacklogCount == 0, "退出会议不得回放积压事件");
        Assert(router.RunState == StageRunState.S0Active, $"退出会议应恢复 S0Active，实际 {router.RunState}");

        for (int i = 0; i < 20; i++)
        {
            var afterMeeting = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
            Assert(!afterMeeting.IsSuppressed && afterMeeting.BackendPushed, "退出会议后应恢复正常待机推帧");
            Assert(!afterMeeting.IsPerformanceActive && afterMeeting.FiredEvents.Count == 0
                && afterMeeting.FsmState == BasicMotionState.Idle && !afterMeeting.HasResidualEffectsOrAudio,
                $"退出会议后第 {i} 帧绝不可连播积压演出或事件");
        }

        // --- Scenario B: Anti-cheat detection ---
        Assert(driver.PlayBuiltInQCombo(3).Succeeded, "恢复后应可启动 Q 三连击");
        for (int i = 0; i < 10; i++)
            driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
        Assert(driver.IsPerformanceActive, "反作弊命中前 Q 连击应活跃");

        var acDecision = router.EvaluateAntiCheat(["explorer.exe", "vgc.exe"]);
        Assert(acDecision.IsDetected && router.IsAntiCheatActive && router.RunState == StageRunState.S3Hibernated,
            "检测到反作弊进程必须立即进入 S3Hibernated");
        Assert(!driver.IsPerformanceActive && !driver.HasResidualEffectsOrAudio,
            "反作弊命中瞬间必须立即中止演出且零残余");

        int pushCountAtAc = spyBackend.PushCount;
        for (int i = 0; i < 20; i++)
        {
            var af = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
            Assert(af.IsSuppressed && !af.BackendPushed && af.FiredEvents.Count == 0 && !af.HasResidualEffectsOrAudio,
                $"反作弊激活期间第 {i} 帧必须严格零推帧、零事件、零残余");
        }
        Assert(spyBackend.PushCount == pushCountAtAc, "反作弊激活期间后端推帧计数不得增长");

        // Clear anti-cheat & restore S0 -> still no replayed backlog events
        var acClear = router.EvaluateAntiCheat(["explorer.exe"]);
        Assert(!acClear.IsDetected && !router.IsAntiCheatActive, "反作弊进程退出后应解除标记");
        router.EvaluateRunState(new StageRunStateInput(HasRecentInteractionOrSkill: true));
        for (int i = 0; i < 10; i++)
        {
            var rf = driver.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
            Assert(!rf.IsPerformanceActive && rf.FiredEvents.Count == 0 && !rf.HasResidualEffectsOrAudio,
                "反作弊解除后不得补播已中止的连击事件");
        }

        Console.WriteLine(
            $"  [T6 RouterS3] meetingPushHeld={pushCountAtMeeting} acPushHeld={pushCountAtAc} " +
            $"exitReplayed={exitSummary.ReplayedBacklogCount} totalPushes={spyBackend.PushCount}");
    }

    // ==================== 7. Idempotent Dispose cleanup ====================

    private static void Test7_IdempotentDisposeCleanup()
    {
        var ownedBackend = new SpyStageBackend();
        ownedBackend.StartAsync(new Rectangle(0, 0, 320, 384), IntPtr.Zero).GetAwaiter().GetResult();

        var driverOwned = new StagePerformanceDriver(
            directBackend: ownedBackend,
            options: new StagePerformanceDriverOptions(OwnsDirectBackend: true));
        Assert(driverOwned.PlayBuiltInDawnSkill().Succeeded, "启动演出失败");
        driverOwned.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);

        // Multiple Dispose() calls must be strictly idempotent and dispose owned backend only once.
        driverOwned.Dispose();
        driverOwned.Dispose();
        driverOwned.Dispose();

        Assert(driverOwned.IsDisposed, "Dispose 后 IsDisposed 应为 true");
        Assert(!driverOwned.IsPerformanceActive && !driverOwned.HasResidualEffectsOrAudio, "Dispose 后应无活跃演出与残余特效");
        Assert(ownedBackend.DisposeCount == 1, $"托管后端应仅被释放一次，实际 {ownedBackend.DisposeCount}");

        int pushesAfterDispose = ownedBackend.PushCount;
        var postStep = driverOwned.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
        Assert(postStep.IsSuppressed && !postStep.BackendPushed && postStep.FiredEvents.Count == 0,
            "Dispose 后 StepFrame 必须安全空转且零推帧");
        var postCancel = driverOwned.CancelActivePerformance("after_dispose");
        Assert(!postCancel.HadActivePerformance && !postCancel.HasResidualEffectsOrAudio,
            "Dispose 后 CancelActivePerformance 必须幂等安全");
        Assert(ownedBackend.PushCount == pushesAfterDispose, "Dispose 后严禁再向后端推送任何帧包");

        // External non-owned router must remain alive and detached after driver.Dispose()
        var routerBackend = new SpyStageBackend();
        using var router = new StageBackendRouter(new StageBackendRouterOptions(
            InitialCompanionMode: CompanionMode.InteractiveCompanion,
            BackendFactory: _ => routerBackend));
        router.StartOrEnsureActiveBackendAsync(new Rectangle(0, 0, 320, 384)).GetAwaiter().GetResult();

        int callbackCount = 0;
        var driverExternal = new StagePerformanceDriver(
            router: router,
            options: new StagePerformanceDriverOptions(
                OwnsRouter: false,
                OnControlCommandDispatched: _ => callbackCount++));
        driverExternal.PlayBuiltInDawnSkill();
        driverExternal.StepFrame(StagePerformanceDriver.DefaultFrameDeltaUs);
        int callbacksBeforeDispose = callbackCount;

        driverExternal.Dispose();
        driverExternal.Dispose();

        // Trigger router status changes after driver disposal: router works normally, disposed driver receives no events.
        router.EnterMeetingMode("post_dispose_check");
        router.ExitMeetingMode();
        Assert(callbackCount == callbacksBeforeDispose, "Dispose 后必须已退订 StageBackendRouter.StatusChanged 事件");

        Console.WriteLine($"  [T7 Dispose] ownedBackendDisposes={ownedBackend.DisposeCount} detachedCallbacksDelta={callbackCount - callbacksBeforeDispose}");
    }

    // ==================== Test Utilities ====================

    private static string ResolveModelsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir.FullName, "assets", "models");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Sendagaya_Shibu.vrm")))
                return candidate;
            dir = dir.Parent;
        }

        string localModels = Path.Combine(AppContext.BaseDirectory, "models");
        if (Directory.Exists(localModels) && File.Exists(Path.Combine(localModels, "Sendagaya_Shibu.vrm")))
            return localModels;

        throw new DirectoryNotFoundException("未找到内置 assets/models/*.vrm 目录。");
    }

    private static string ComputeFileSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static byte[] BuildRawZip(params (string EntryName, string TextContent)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
                sw.Write(content);
            }
        }
        return ms.ToArray();
    }

    private static byte[] TamperZipAddUndeclaredOrBadChecksum(string validManifestJson)
    {
        var obj = JsonNode.Parse(validManifestJson)!.AsObject();
        obj["checksums"] = new JsonObject
        {
            ["assets/note.txt"] = new string('0', 64)
        };
        return BuildRawZip(
            ("manifest.json", obj.ToJsonString(new JsonSerializerOptions { WriteIndented = false })),
            ("assets/note.txt", "tampered_payload_bytes"));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class SpyStageBackend : IStageBackend
    {
        private readonly object _sync = new();
        private bool _ready;
        private bool _disposed;
        private StageRunState _runState = StageRunState.S0Active;
        private int _pushCount;
        private int _hideCount;
        private int _disposeCount;
        private Gpu3DStatePacket _lastPacket;

        public StageCapabilities Capabilities { get; } = new(
            Kind: StageBackendKind.WebView2,
            Version: StageProtocolVersion.Current,
            SupportsVrm10: true,
            SupportsDepthVfx: true,
            SupportsLive2DSlot: false,
            SupportsPngTuber: false,
            SupportsRive: false,
            SupportsCompositionHosting: true,
            SupportsSteppedAnimation: true);

        public bool IsReady { get { lock (_sync) return !_disposed && _ready && _runState != StageRunState.S3Hibernated; } }
        public StageRunState RunState { get { lock (_sync) return _runState; } }
        public int PushCount { get { lock (_sync) return _pushCount; } }
        public int HideCount { get { lock (_sync) return _hideCount; } }
        public int DisposeCount { get { lock (_sync) return _disposeCount; } }
        public Gpu3DStatePacket LastPacket { get { lock (_sync) return _lastPacket; } }

        public Task<bool> StartAsync(Rectangle initialBounds, IntPtr ownerHwnd, int timeoutMs = 6000)
        {
            lock (_sync)
            {
                if (_disposed) return Task.FromResult(false);
                _ready = true;
                _runState = StageRunState.S0Active;
                return Task.FromResult(true);
            }
        }

        public void ApplyBounds(Rectangle bounds, IntPtr ownerHwnd, bool visible, bool topMost) { }

        public void PushState(in Gpu3DStatePacket state)
        {
            lock (_sync)
            {
                if (_disposed || _runState == StageRunState.S3Hibernated) return;
                _lastPacket = state;
                _pushCount++;
            }
        }

        public void RequestHideImmediate()
        {
            lock (_sync) _hideCount++;
        }

        public void SetRunState(StageRunState state)
        {
            lock (_sync)
            {
                if (_disposed) return;
                _runState = state;
                if (state == StageRunState.S3Hibernated)
                    _ready = false;
                else if (state is StageRunState.S0Active or StageRunState.S1Idle)
                    _ready = true;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _ready = false;
                _disposeCount++;
            }
        }
    }
}
