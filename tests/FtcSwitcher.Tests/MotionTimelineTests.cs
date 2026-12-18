using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class MotionTimelineTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("MOTION_TIMELINE_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"MOTION_TIMELINE_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        TestNineTrackHalfOpenClockOncePerInstanceSeekAndPause();
        TestNineTrackTimeCurveHitStopAndMasterClockContinuity();
        TestFtcs1ReadOnlyUpgradeFtcs2AndDawnDeterministic60Fps();
        TestCriticallyDampedSpringAndInertializerContinuity();
        TestMotionFsmEightActionsAndSitStandHoldLowerSitSequence();
        TestSkillPackageValidatorSecurityAndRedaction();
    }

    private static void TestNineTrackHalfOpenClockOncePerInstanceSeekAndPause()
    {
        var work = new NineTrackWork(
            Schema: NineTrackWork.CurrentSchema,
            WorkId: "test_clock",
            Title: "时钟校验",
            CharacterId: "dawn",
            DurationUs: 10_000,
            MarkersUs: new Dictionary<string, long>
            {
                ["start"] = 0,
                ["mid"] = 1_000,
                ["late"] = 5_000
            },
            Motion: [new MotionTrackClip("m0", 0, 10_000, "builtin:idle_breath")],
            Expression: [],
            Weapon: [],
            Vfx: [],
            Camera: [new CameraTrackSegment("c0", 0, 10_000, "wide", 0, 0, 1, ShakeIntensity: 0.8f, IsCut: false)],
            Lighting: [new LightingTrackSegment("l0", 1_000, 2_000, "#FFF", "#FFF", StageOnly: true, IsFlash: true)],
            Time: [],
            DesktopInteraction: [],
            Audio: [new AudioTrackCue("a0", 1_000, 3_000, "builtin:hit", AudioBusKind.Impact, MarkerRef: "mid")]);

        var player = new NineTrackClockPlayer(work, "inst-1");

        // Zero / negative advance does nothing.
        Assert(player.Advance(0).Count == 0 && player.PositionUs == 0, "Advance(0) 不得推进或触发事件");
        Assert(player.Advance(-500).Count == 0 && player.PositionUs == 0, "负数 Advance 不得推进或触发事件");

        // [0, 1000): includes 0, strictly excludes 1000 (half-open).
        var f1 = player.Advance(1_000);
        Assert(player.PositionUs == 1_000, "推进后位置应为 1000 us");
        Assert(f1.Any(e => e.EventId == "marker:start"), "左闭边界 0 应触发");
        Assert(!f1.Any(e => e.EventId == "marker:mid"), "右开边界 1000 不得触发");
        Assert(!f1.Any(e => e.EventId == "audio:cue:a0"), "右开边界 1000 音频不得触发");

        // Pause freezes all advancement and events.
        player.Pause();
        var fPaused = player.Advance(5_000);
        Assert(fPaused.Count == 0 && player.PositionUs == 1_000 && player.Paused, "暂停必须冻结时钟与事件");
        player.Resume();

        // [1000, 1001): fires events at exact 1000 us.
        var f2 = player.Advance(1);
        Assert(f2.Any(e => e.EventId == "marker:mid"), "跨过 1000 应触发 marker:mid");
        Assert(f2.Any(e => e.EventId == "audio:cue:a0"), "跨过 1000 应触发 audio:cue:a0");
        Assert(f2.Any(e => e.EventId == "lighting:flash:l0"), "跨过 1000 应触发 lighting:flash:l0");

        // Reduced motion / flash flags suppress shake & flash in Sample.
        var normalSample = player.Sample(reducedMotion: false, reducedFlash: false);
        var calmSample = player.Sample(reducedMotion: true, reducedFlash: true);
        Assert(normalSample.EffectiveCameraShake > 0.5f && calmSample.EffectiveCameraShake == 0f, "减弱动态应关闭震动");
        Assert(normalSample.EffectiveLightingFlash && !calmSample.EffectiveLightingFlash, "减弱闪光应关闭闪屏");

        // Seek backwards does NOT fire events, mutes audio, requests physics reset, and re-playing does NOT re-fire.
        player.Seek(0);
        Assert(player.PositionUs == 0 && player.IsScrubbingMuted && player.RequiresPhysicsReset, "Seek 应静音并标记物理重置");
        Assert(player.Sample().ActiveAudio.Count == 0, "Seek 拖动静音期间 Sample 不应输出音频");
        var fReplay = player.Advance(2_000);
        Assert(fReplay.Count == 0, $"同一播放实例重播已触发区间不得重发，实际 {fReplay.Count}");

        // Seek forward across "late" (5000) does NOT fire it; continuing past 5000 does NOT trigger it either.
        player.Seek(6_000);
        Assert(!player.HasFired("marker:late"), "向前 Seek 跳过事件不得触发");
        var fAfterSkip = player.Advance(2_000);
        Assert(!fAfterSkip.Any(e => e.EventId == "marker:late"), "Seek 之后推进不得补发已跳过事件");

        // Restart creates a new playback instance where events can fire once again.
        player.Restart("inst-2");
        Assert(player.PlayInstanceId == "inst-2" && player.FiredEventCount == 0, "Restart 应重置播放实例");
        var fNew = player.Advance(10_000);
        Assert(fNew.Count(e => e.EventId == "marker:mid") == 1, "新播放实例应恰好触发一次 marker:mid");
        Assert(fNew.Count(e => e.EventId == "marker:late") == 1, "新播放实例应恰好触发一次 marker:late");
        Assert(player.IsCompleted, "推进到总时长应标记完成");

        // Cancel stops audio and freezes further advances.
        player.Restart("inst-3");
        player.Advance(500);
        player.Cancel();
        Assert(player.IsCancelled && player.StopAllAudioRequested && player.Sample().AudioMuted, "Cancel 应请求停止全部声部");
        Assert(player.Advance(9_500).Count == 0 && player.PositionUs == 500, "Cancel 后不得继续推进或发事件");
    }

    private static void TestNineTrackTimeCurveHitStopAndMasterClockContinuity()
    {
        var dawn = FtcsUpgradeMapper.CreateDawnUltimateWork();
        Assert(dawn.DurationUs == 5_200_000L, "《一羽破晓》总时长必须为 5_200_000 us");
        Assert(dawn.MarkersUs["impact"] == 2_920_000L, "《一羽破晓》命中标记必须为 2_920_000 us");

        // Before hit-stop: 1:1
        Assert(dawn.EvaluateLocalTrackTimeUs(FtcsUpgradeMapper.DawnMotionTrackId, 2_920_000) == 2_920_000, "顿帧前局部时间应与主时钟一致");
        // During hit-stop [2_920_000, 3_060_000): motion freezes while master clock & untargeted tracks continue!
        Assert(dawn.EvaluateLocalTrackTimeUs(FtcsUpgradeMapper.DawnMotionTrackId, 2_990_000) == 2_920_000, "顿帧中目标动作应冻结在 2_920_000 us");
        Assert(dawn.EvaluateLocalTrackTimeUs(FtcsUpgradeMapper.DawnMotionTrackId, 3_060_000) == 2_920_000, "顿帧结束瞬间目标动作应仍为 2_920_000 us");
        Assert(dawn.EvaluateLocalTrackTimeUs("other_untargeted_track", 2_990_000) == 2_990_000, "未选中轨道不得受顿帧影响");
        // After hit-stop: resumes smoothly with exact 140_000 us offset.
        Assert(dawn.EvaluateLocalTrackTimeUs(FtcsUpgradeMapper.DawnMotionTrackId, 3_200_000) == 3_060_000, "顿帧后应精确减去 140_000 us 恢复");

        // Slow-motion (0.5x = 500_000 ppm) exact integer integration
        var slowWork = dawn with
        {
            Time = [new TimeTrackSegment("slow", 1_000_000, 3_000_000, "clip_a", RatePpm: 500_000)]
        };
        Assert(slowWork.EvaluateLocalTrackTimeUs("clip_a", 3_000_000) == 2_000_000, "2s 区间 0.5x 慢动作应精确前进 1s");
        Assert(slowWork.EvaluateLocalTrackTimeUs("clip_a", 4_000_000) == 3_000_000, "慢动作结束后应恢复 1.0x");
    }

    private static void TestFtcs1ReadOnlyUpgradeFtcs2AndDawnDeterministic60Fps()
    {
        // 1. Dawn ultimate FTCS1 -> FTCS2 / StageWorkManifest
        var dawnSkill = AnimeSkillCatalog.GetByIdOrDefault("dawn").UltimateSkill;
        string dawnFtcs1 = AnimeSkillCatalog.EncodeSkillCode(dawnSkill);
        Assert(FtcsUpgradeMapper.TryUpgradeFromFtcs1(dawnFtcs1, out var upDawn, out var err, manualEquipOrder: 3) && upDawn is not null,
            $"Dawn FTCS1 升级失败：{err}");
        Assert(upDawn!.OriginalFtcs1Code == dawnFtcs1, "升级必须原样保留 FTCS1 原码");
        Assert(upDawn.ManualEquipOrder == 3, "升级必须保留用户手动装备顺序");
        Assert(upDawn.IsReadOnlyUpgrade && upDawn.UseLegacyPlayerByDefault, "旧技能升级应默认为只读且兼容旧播放器");
        Assert(upDawn.Work.DurationUs == 5_200_000L, $"Dawn 升级时长应为 5_200_000，实际 {upDawn.Work.DurationUs}");
        Assert(upDawn.Work.MarkersUs["impact"] == 2_920_000L, $"Dawn 升级命中应为 2_920_000，实际 {upDawn.Work.MarkersUs["impact"]}");
        Assert(upDawn.Manifest.DurationUs == 5_200_000L && upDawn.Manifest.MarkersUs["impact"] == 2_920_000L, "StageWorkManifest 时间戳不一致");
        Assert(upDawn.Manifest.CharacterId == "dawn", $"Dawn 角色 ID 应为 dawn，实际 {upDawn.Manifest.CharacterId}");
        Assert(upDawn.Work.Lighting.All(l => l.StageOnly), "光照轨必须仅作用于舞台");
        Assert(upDawn.Work.DesktopInteraction.All(d => d.SyntheticOnly), "桌面交互轨必须仅使用合成素材");

        // 2. Custom FTCS1 (matching PerformanceTests: rei 9.25s, impact norm 0.48 -> 4.44s)
        var customLegacy = AnimeSkillCatalog.GetByIdOrDefault("rei").UltimateSkill with { DurationSec = 9.25f, ImpactNormTime = 0.48f };
        string customCode = AnimeSkillCatalog.EncodeSkillCode(customLegacy);
        Assert(FtcsUpgradeMapper.TryUpgradeFromFtcs1(customCode, out var upCustom, out _) && upCustom is not null, "自定义 FTCS1 升级失败");
        Assert(upCustom!.Work.DurationUs == 9_250_000L, $"自定义时长应为 9_250_000，实际 {upCustom.Work.DurationUs}");
        Assert(upCustom.Work.MarkersUs["impact"] == 4_440_000L, $"自定义命中应为 4_440_000，实际 {upCustom.Work.MarkersUs["impact"]}");

        // Reject non-FTCS1 input
        Assert(!FtcsUpgradeMapper.TryUpgradeFromFtcs1("INVALID:abc", out _, out _), "非法前缀应被拒绝");

        // 3. FTCS2 encode/decode round-trip + downgrade loss report
        var canonicalDawn = FtcsUpgradeMapper.CreateDawnUltimateWork();
        string ftcs2 = FtcsUpgradeMapper.EncodeFtcs2(canonicalDawn);
        Assert(ftcs2.StartsWith("FTCS2:", StringComparison.Ordinal), "FTCS2 必须带 FTCS2: 前缀");
        Assert(FtcsUpgradeMapper.TryDecodeFtcs2(ftcs2, out var decodedV2, out var err2) && decodedV2 is not null, $"FTCS2 解码失败：{err2}");
        Assert(decodedV2!.DurationUs == 5_200_000L && decodedV2.Camera.Count == 8 && decodedV2.Expression.Count == 3, "FTCS2 往返轨道数不一致");

        var losses = FtcsUpgradeMapper.AnalyzeDowngradeToFtcs1(canonicalDawn);
        Assert(losses.Any(l => l.StartsWith("expression:", StringComparison.Ordinal)), "降级报告应标明丢失表情轨");
        Assert(losses.Any(l => l.StartsWith("camera:", StringComparison.Ordinal)), "降级报告应标明丢失分镜轨");
        Assert(losses.Any(l => l.StartsWith("audio:", StringComparison.Ordinal)), "降级报告应标明丢失多声部音频轨");

        // 4. Deterministic 60fps 312-frame & 48kHz verification for 《一羽破晓》
        var r1 = FtcsUpgradeMapper.VerifyOfflineExport(canonicalDawn, fps: 60, audioSampleRateHz: 48_000);
        var r2 = FtcsUpgradeMapper.VerifyOfflineExport(canonicalDawn, fps: 60, audioSampleRateHz: 48_000);
        Assert(r1.FrameCount == 312, $"5.20s @ 60fps 应正好 312 帧，实际 {r1.FrameCount}");
        Assert(r1.ImpactFloorFrame == 175 && r1.ImpactCeilFrame == 176,
            $"2.92s 应位于第 175 与 176 帧采样点之间，实际 ({r1.ImpactFloorFrame}, {r1.ImpactCeilFrame})");
        Assert(r1.ImpactDispatchedFrame == 175, $"2.92s 命中事件应在第 175 帧区间 [175,176) 补发，实际 {r1.ImpactDispatchedFrame}");
        Assert(r1.ImpactAudioSampleOffset == 140_160L, $"48kHz 下 2.92s 采样偏移应为 140,160，实际 {r1.ImpactAudioSampleOffset}");
        Assert(r1.DuplicateEventCount == 0, "离线导出不得出现重复事件");
        Assert(r1.TotalUniqueFiredEvents == canonicalDawn.CompileOneShotEvents().Count,
            "312 帧应完整补发全部合法区间内的一次性事件");
        Assert(r1.FrameDigestSha256 == r2.FrameDigestSha256, "两次离线确定性复核摘要必须完全一致");
    }

    private static void TestCriticallyDampedSpringAndInertializerContinuity()
    {
        // Exact half-life from rest (50% displacement, zero overshoot)
        float x = 1.0f, v = 0.0f;
        CriticallyDampedSpring.Step(ref x, ref v, 0.0f, halfLifeSec: 0.25f, dtSec: 0.25f);
        Assert(MathF.Abs(x - 0.5f) < 1e-4f, $"静止释放经过一个半衰期应恰好剩余 0.5，实际 {x}");

        // Zero overshoot check across dense steps
        float sx = 1.0f, sv = 0.0f;
        for (int i = 0; i < 600; i++)
        {
            float prev = sx;
            CriticallyDampedSpring.Step(ref sx, ref sv, 0.0f, 0.10f, 1f / 120f);
            Assert(sx >= -1e-6f && sx <= prev + 1e-6f, $"临界阻尼弹簧静止释放不得过冲或反弹：prev={prev}, cur={sx}");
        }
        Assert(sx < 1e-6f, $"长时间后应收敛至目标，实际 {sx}");

        // Unconditional stability for huge dt and zero half-life
        float bigX = 10f, bigV = 500f;
        CriticallyDampedSpring.Step(ref bigX, ref bigV, 2f, 0.05f, 1000f);
        Assert(float.IsFinite(bigX) && float.IsFinite(bigV) && MathF.Abs(bigX - 2f) < 1e-4f, "极大 dt 下必须无条件稳定");

        float snapX = 10f, snapV = 3f;
        CriticallyDampedSpring.Step(ref snapX, ref snapV, -4f, 0f, 0.016f);
        Assert(snapX == -4f && snapV == 0f, "半衰期为 0 应直接贴合目标");

        // Quaternion shortest-arc (antipodal -q equals q)
        var qGoal = Quaternion.CreateFromYawPitchRoll(0.3f, -0.2f, 0.1f);
        var qAnti = new Quaternion(-qGoal.X, -qGoal.Y, -qGoal.Z, -qGoal.W);
        var qCur = qAnti;
        var qVel = Vector3.Zero;
        CriticallyDampedSpring.Step(ref qCur, ref qVel, qGoal, 0.1f, 0.016f);
        Assert(CriticallyDampedSpring.AngularDistanceRad(qCur, qGoal) < 1e-4f, "四元数阻尼必须走最短弧");

        // Inertializer exact zero-pop C0 & C1 continuity on abrupt transition
        var src = new MotionPose { RootPosition = new Vector3(0.2f, -0.34f, 0.1f), RootYawRad = 0.4f, SignRaise01 = 0.9f };
        src.SetJointEulerDeg(8, -50f, 30f, -90f);
        var srcVel = new MotionPoseVelocity { RootVelocity = new Vector3(0.1f, 0.5f, 0f), SignVelocity = 1.2f };
        srcVel.JointAngularVelocities[8] = new Vector3(0.5f, -0.3f, 0.8f);

        var dst = new MotionPose { RootPosition = new Vector3(-0.5f, 0.8f, -0.2f), RootYawRad = -1.2f, SignRaise01 = 0.0f };
        dst.SetJointEulerDeg(8, 70f, -60f, 85f);
        var dstVel = new MotionPoseVelocity { RootVelocity = new Vector3(-0.4f, 0f, 0.2f), SignVelocity = -0.5f };

        var inert = new MotionPoseInertializer();
        inert.TransitionFrom(src, srcVel, dst, dstVel, halfLifeSec: 0.10f);
        inert.DecayAndApply(dst, dstVel, 0f, out var out0, out var vel0);

        Assert(Vector3.Distance(src.RootPosition, out0.RootPosition) < 1e-5f, "惯性融合切换瞬间根位移必须零突变");
        Assert(MathF.Abs(src.SignRaise01 - out0.SignRaise01) < 1e-5f, "惯性融合切换瞬间道具通道必须零突变");
        Assert(MotionPose.MaxJointAngleDeltaRad(src, out0) < 1e-4f, "惯性融合切换瞬间关节旋转必须零突变");
        Assert(Vector3.Distance(srcVel.RootVelocity, vel0.RootVelocity) < 1e-4f, "惯性融合切换瞬间根速度必须 C1 连续");
        Assert(MathF.Abs(srcVel.SignVelocity - vel0.SignVelocity) < 1e-4f, "惯性融合切换瞬间道具速度必须 C1 连续");

        // Decays cleanly to near zero after ~12 half-lives
        for (int i = 0; i < 120; i++)
            inert.DecayAndApply(dst, new MotionPoseVelocity(), 1f / 60f, out _, out _);
        Assert(inert.MaxOffsetMagnitude() < 1e-3f, $"惯性偏置应在足够时间后收敛至 0，实际 {inert.MaxOffsetMagnitude()}");
    }

    private static void TestMotionFsmEightActionsAndSitStandHoldLowerSitSequence()
    {
        // Verify exactly 8 distinct canonical motions matching P0 asset inventory IDs
        Assert(BasicMotionCatalog.All.Count == 8, $"首批基础动作应为 8 段，实际 {BasicMotionCatalog.All.Count}");
        string[] expectedIds = ["idle_base", "sit_down", "stand_up", "walk_stop", "turn_around", "hold_sign", "wave_hand", "draw_blade"];
        foreach (var id in expectedIds)
            Assert(BasicMotionCatalog.TryGetById(id, out _), $"缺少基础动作定义：{id}");

        // Full canonical sequence: 坐下 -> 起身 -> 举牌 -> 落手 -> 坐回
        var fsm = new MotionFsmInertializer(BasicMotionState.Idle);
        const float dt = 1f / 60f;
        float maxRootStep = 0f;
        float maxJointStep = 0f;
        var prevPose = fsm.CurrentPose.Clone();

        void StepSeconds(float sec)
        {
            int steps = (int)MathF.Ceiling(sec / dt);
            for (int i = 0; i < steps; i++)
            {
                var p = fsm.Update(dt);
                float dr = Vector3.Distance(prevPose.RootPosition, p.RootPosition);
                float dj = MotionPose.MaxJointAngleDeltaRad(prevPose, p);
                if (dr > maxRootStep) maxRootStep = dr;
                if (dj > maxJointStep) maxJointStep = dj;
                Assert(float.IsFinite(dr) && float.IsFinite(dj), "姿态采样出现 NaN/Infinity");
                prevPose = p.Clone();
            }
        }

        void AssertNoPopOnCall(Action act, string label)
        {
            var before = fsm.CurrentPose.Clone();
            act();
            var after = fsm.CurrentPose;
            float dr = Vector3.Distance(before.RootPosition, after.RootPosition);
            float dj = MotionPose.MaxJointAngleDeltaRad(before, after);
            Assert(dr < 1e-4f && dj < 1e-4f, $"{label} 切换瞬间发生突变：dr={dr}, dj={dj}");
        }

        // 1. 坐下
        AssertNoPopOnCall(() => Assert(fsm.Request(BasicMotionState.SitDown, "sit_start"), "请求坐下"), "Idle->SitDown");
        StepSeconds(1.1f);
        Assert(fsm.IsSeated && fsm.CurrentState == BasicMotionState.SitDown, "坐下完成后应处于坐姿");
        Assert(fsm.CurrentPose.RootPosition.Y < -0.30f && fsm.CurrentPose.SeatContact01 > 0.99f, "坐下后臀部与坐沿接触应到位");

        // Posture safety check: direct SitDown -> HoldSign is forbidden without bridging StandUp
        Assert(!MotionFsmInertializer.IsDirectTransitionAllowed(BasicMotionState.SitDown, PostureKind.Sitting, BasicMotionState.HoldSign),
            "坐姿不得直接跳过起身进入举牌");

        // 2. 请求举牌 -> 自动桥接起身 -> 举牌抬手 -> 保持举牌
        AssertNoPopOnCall(() => Assert(fsm.Request(BasicMotionState.HoldSign, "approval_pending"), "坐姿请求举牌"), "SitDown->StandUp");
        Assert(fsm.CurrentState == BasicMotionState.StandUp && fsm.PendingState == BasicMotionState.HoldSign,
            "坐姿请求举牌必须先自动过渡到 StandUp 并排队 HoldSign");
        StepSeconds(1.6f); // StandUp (0.80s) + Raising (0.40s) + settle
        Assert(!fsm.IsSeated && fsm.CurrentState == BasicMotionState.HoldSign && fsm.SignPhase == HoldSignPhase.Holding,
            $"应完成起身并进入 HoldSign:Holding，实际 {fsm.CurrentState}:{fsm.SignPhase}");
        Assert(fsm.CurrentPose.SignRaise01 > 0.95f, $"举牌保持阶段 SignRaise01 应接近 1，实际 {fsm.CurrentPose.SignRaise01}");

        // 3. 落手 -> 坐回
        AssertNoPopOnCall(() => Assert(fsm.Request(BasicMotionState.SitDown, "approval_resolved"), "举牌时请求坐回"), "HoldSign->Lowering");
        Assert(fsm.CurrentState == BasicMotionState.HoldSign && fsm.SignPhase == HoldSignPhase.Lowering,
            "举牌后切坐回必须先经历 Lowering 落手");
        StepSeconds(1.7f); // Lowering (0.38s) + SitDown (0.85s) + settle
        Assert(fsm.IsSeated && fsm.CurrentState == BasicMotionState.SitDown, $"落手后应坐回 SitDown，实际 {fsm.CurrentState}");
        Assert(fsm.CurrentPose.SignRaise01 < 0.05f, $"落手坐回后牌子应完全放下，实际 {fsm.CurrentPose.SignRaise01}");

        // Verify exact ordered phase tags in transition log
        var tags = fsm.TransitionLog.Select(r => r.PhaseTag).ToArray();
        string[] expectedSequence = ["SitDown", "StandUp", "HoldSign:Raising", "HoldSign:Holding", "HoldSign:Lowering", "SitDown"];
        Assert(tags.SequenceEqual(expectedSequence),
            $"过渡序列不匹配：期望 [{string.Join(" -> ", expectedSequence)}]，实际 [{string.Join(" -> ", tags)}]");

        // Smoothness across entire 60fps sequence (no frame-to-frame spike)
        Assert(maxRootStep < 0.04f, $"60fps 单帧根位移步进过大：{maxRootStep}");
        Assert(maxJointStep < 0.12f, $"60fps 单帧关节角度步进过大：{maxJointStep} rad");

        // 4. Exercise seated WaveHand (returns to seated SitDown, not standing Idle)
        AssertNoPopOnCall(() => Assert(fsm.Request(BasicMotionState.WaveHand, "greet"), "坐姿挥手"), "SitDown->WaveHand");
        StepSeconds(1.5f);
        Assert(fsm.IsSeated && fsm.CurrentState == BasicMotionState.SitDown, "坐姿挥手完成后应保持坐姿");

        // 5. Exercise remaining actions (WalkStop, TurnAround, DrawBlade) and mid-transition Cancel with zero pop
        AssertNoPopOnCall(() => fsm.Request(BasicMotionState.WalkStop, "walk"), "Sit->WalkStop");
        StepSeconds(2.3f);
        Assert(fsm.CurrentState == BasicMotionState.Idle, "WalkStop 完成后应回 Idle");

        AssertNoPopOnCall(() => fsm.Request(BasicMotionState.TurnAround, "turn"), "Idle->TurnAround");
        StepSeconds(0.25f);
        AssertNoPopOnCall(() => fsm.Request(BasicMotionState.DrawBlade, "interrupt_draw"), "TurnAround->DrawBlade (mid-blend)");
        StepSeconds(0.20f);
        AssertNoPopOnCall(() => fsm.Cancel("user_cancel"), "DrawBlade->Cancel");
        Assert(fsm.CurrentState == BasicMotionState.Idle && fsm.PendingState is null, "Cancel 应立即切回 Idle 并清空队列");
    }

    private static void TestSkillPackageValidatorSecurityAndRedaction()
    {
        byte[] clipBytes = Encoding.UTF8.GetBytes("MOCK-VRMA-BINARY-PAYLOAD-001");
        byte[] audioBytes = "RIFF\x24\x00\x00\x00WAVEfmt "u8.ToArray();
        string clipSha = Sha256(clipBytes);
        string audioSha = Sha256(audioBytes);

        string validManifest = $$"""
        {
          "schema": "ftcskill/v2",
          "workId": "dawn_r",
          "title": "一羽破晓",
          "characterId": "dawn",
          "durationUs": 5200000,
          "markers": { "impact": 2920000 },
          "tracks": {
            "motion": [{ "id": "m0", "startUs": 0, "endUs": 5200000, "clip": "clips/dawn.vrma", "contactAt": "impact" }],
            "vfx": [{ "id": "v0", "startUs": 2920000, "endUs": 3200000, "asset": "builtin:arc", "anchor": "blade.tip", "at": "impact", "maxParticles": 1200 }],
            "lighting": [{ "id": "l0", "startUs": 0, "endUs": 5200000, "stageOnly": true }],
            "desktopInteraction": [{ "id": "d0", "startUs": 2920000, "endUs": 5200000, "anchor": "desktop.plane", "syntheticOnly": true }],
            "audio": [{ "id": "a0", "startUs": 2920000, "endUs": 3600000, "cue": "audio/hit.wav", "at": "impact" }]
          },
          "checksums": {
            "clips/dawn.vrma": "{{clipSha}}",
            "audio/hit.wav": "{{audioSha}}"
          }
        }
        """;

        byte[] validZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(validManifest)), ("clips/dawn.vrma", clipBytes), ("audio/hit.wav", audioBytes));
        string validPkgSha = Sha256(validZip);

        var ok = SkillPackageValidator.ValidateBytes(validZip, SkillPackageValidationOptions.Default, validPkgSha);
        Assert(ok.IsValid, $"合法 .ftcskill 应通过校验，问题：{FormatIssues(ok)}");
        Assert(ok.PackageSha256 == validPkgSha && ok.FileCount == 3 && ok.Manifest is { DurationUs: 5_200_000L }, "合法包元数据不完整");

        // Wrong package SHA-256
        AssertHasCode(SkillPackageValidator.ValidateBytes(validZip, null, new string('0', 64)), SkillPackageErrorCode.PackageHashMismatch, "错整包哈希");

        // Tampered entry SHA-256
        byte[] tamperedZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(validManifest)), ("clips/dawn.vrma", "TAMPERED"u8.ToArray()), ("audio/hit.wav", audioBytes));
        AssertHasCode(SkillPackageValidator.ValidateBytes(tamperedZip), SkillPackageErrorCode.EntryHashMismatch, "篡改文件哈希");

        // Undeclared extra file
        byte[] extraZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(validManifest)), ("clips/dawn.vrma", clipBytes), ("audio/hit.wav", audioBytes), ("notes.txt", "hi"u8.ToArray()));
        AssertHasCode(SkillPackageValidator.ValidateBytes(extraZip), SkillPackageErrorCode.UndeclaredEntry, "未声明额外文件");

        // File count limit
        var strictCount = new SkillPackageValidationOptions { MaxFileCount = 2 };
        AssertHasCode(SkillPackageValidator.ValidateBytes(validZip, strictCount), SkillPackageErrorCode.FileCountExceeded, "文件数超限");

        // Total uncompressed size limit
        var strictSize = new SkillPackageValidationOptions { MaxTotalUncompressedBytes = 200 };
        AssertHasCode(SkillPackageValidator.ValidateBytes(validZip, strictSize), SkillPackageErrorCode.SizeLimitExceeded, "总解压大小超限");

        // Zip-bomb compression ratio (1 MiB of zeros compresses to ~1 KiB -> ~1000x ratio)
        byte[] zeros = new byte[1024 * 1024];
        string bombManifest = BuildSingleFileManifest("clips/z.vrma", Sha256(zeros));
        byte[] bombZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(bombManifest)), ("clips/z.vrma", zeros));
        AssertHasCode(SkillPackageValidator.ValidateBytes(bombZip), SkillPackageErrorCode.CompressionRatioExceeded, "高压缩比炸弹");

        // Zip-Slip & unsafe entry paths
        foreach (var badPath in new[] { "../evil.txt", "clips/../../evil.vrma", "/etc/passwd.txt", "C:\\evil.txt", "clips/a:ads.txt", "nul.txt" })
        {
            byte[] badZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(validManifest)), (badPath, "x"u8.ToArray()));
            AssertHasCode(SkillPackageValidator.ValidateBytes(badZip), SkillPackageErrorCode.UnsafeEntryPath, $"危险路径 {badPath}");
        }

        // Unix symlink entry
        byte[] symZip = BuildZipWithSymlink(validManifest, "clips/link.vrma");
        AssertHasCode(SkillPackageValidator.ValidateBytes(symZip), SkillPackageErrorCode.SymlinkEntry, "符号链接条目");

        // Disallowed script / executable / raw video / private files
        foreach (var badFile in new[] { "run.js", "hack.ps1", "bin.exe", "icon.svg", "raw.mp4", "evil.dll" })
        {
            byte[] badZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(validManifest)), (badFile, "x"u8.ToArray()));
            AssertHasCode(SkillPackageValidator.ValidateBytes(badZip), SkillPackageErrorCode.ForbiddenFileType, $"禁用扩展名 {badFile}");
        }
        foreach (var privFile in new[] { "stage-calibration.json", "auth.json", "vault/secret.txt" })
        {
            byte[] badZip = BuildZip(("manifest.json", Encoding.UTF8.GetBytes(validManifest)), (privFile, "x"u8.ToArray()));
            AssertHasCode(SkillPackageValidator.ValidateBytes(badZip), SkillPackageErrorCode.ForbiddenFileName, $"禁用私密文件 {privFile}");
        }

        // Manifest rules: external URL, absolute path, script, out-of-bounds time, unknown marker, unknown anchor, unsafe flags
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"cover":"https://evil.example/c.png"}""", SkillPackageErrorCode.ExternalUrlForbidden);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"cover":"file:///C:/secret.png"}""", SkillPackageErrorCode.ExternalUrlForbidden);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"motion":[{"clip":"C:\\Users\\alice\\a.vrma"}]}}""", SkillPackageErrorCode.AbsolutePathForbidden);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"motion":[{"clip":"/Users/bob/a.vrma"}]}}""", SkillPackageErrorCode.AbsolutePathForbidden);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"title":"<script>alert(1)</script>"}""", SkillPackageErrorCode.ScriptContentForbidden);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"markers":{"late":1001}}""", SkillPackageErrorCode.TimeOutOfBounds);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"motion":[{"startUs":600,"endUs":400}]}}""", SkillPackageErrorCode.TimeOutOfBounds);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"audio":[{"atUs":1000,"cue":"a"}]}}""", SkillPackageErrorCode.TimeOutOfBounds);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"vfx":[{"at":"missing_marker","anchor":"blade.tip"}]}}""", SkillPackageErrorCode.UnknownMarker);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"vfx":[{"anchor":"unknown.socket"}]}}""", SkillPackageErrorCode.UnknownAnchor);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"vfx":[{"anchor":"blade.tip","maxParticles":9999}]}}""", SkillPackageErrorCode.BudgetExceeded);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"lighting":[{"stageOnly":false}]}}""", SkillPackageErrorCode.UnsafeTrackFlag);
        AssertManifestHasCode("""{"schema":"ftcskill/v2","durationUs":1000,"tracks":{"desktopInteraction":[{"syntheticOnly":false}]}}""", SkillPackageErrorCode.UnsafeTrackFlag);

        // Redaction reverse-check (02 §6): canary embedded in PNG UTF-8 metadata, WAV UTF-16LE, and API key
        var canaryOpts = new SkillPackageValidationOptions
        {
            ForbiddenCanaryTokens = ["CANARY_ACC_9981", "CanaryUserAlice"]
        };

        byte[] pngWithCanary = [0x89, 0x50, 0x4E, 0x47, .. Encoding.UTF8.GetBytes("tEXtAuthor\0canary_acc_9981")];
        string pngManifest = BuildSingleFileManifest("cover.png", Sha256(pngWithCanary));
        AssertHasCode(SkillPackageValidator.ValidateBytes(BuildZip(("manifest.json", Encoding.UTF8.GetBytes(pngManifest)), ("cover.png", pngWithCanary)), canaryOpts),
            SkillPackageErrorCode.SensitiveDataLeak, "PNG 元数据 UTF-8 金丝雀泄漏");

        byte[] wavWithUtf16Canary = [0x52, 0x49, 0x46, 0x46, .. Encoding.Unicode.GetBytes("INFO:CanaryUserAlice")];
        string wavManifest = BuildSingleFileManifest("audio/hit.wav", Sha256(wavWithUtf16Canary));
        AssertHasCode(SkillPackageValidator.ValidateBytes(BuildZip(("manifest.json", Encoding.UTF8.GetBytes(wavManifest)), ("audio/hit.wav", wavWithUtf16Canary)), canaryOpts),
            SkillPackageErrorCode.SensitiveDataLeak, "WAV 元数据 UTF-16LE 金丝雀泄漏");

        string syntheticKeyText = "token " + "sk-ant-" + "api03-" + "1234567890abcdef123456";
        byte[] keyNote = Encoding.UTF8.GetBytes(syntheticKeyText);
        string keyManifest = BuildSingleFileManifest("readme.txt", Sha256(keyNote));
        AssertHasCode(SkillPackageValidator.ValidateBytes(BuildZip(("manifest.json", Encoding.UTF8.GetBytes(keyManifest)), ("readme.txt", keyNote))),
            SkillPackageErrorCode.SensitiveDataLeak, "API Key 密钥泄漏");
    }

    private static string BuildSingleFileManifest(string entryPath, string sha256) =>
        "{\"schema\":\"ftcskill/v2\",\"durationUs\":1000,\"checksums\":{\"" + entryPath + "\":\"" + sha256 + "\"}}";

    private static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var s = entry.Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static byte[] BuildZipWithSymlink(string manifestJson, string linkName)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var m = zip.CreateEntry("manifest.json");
            using (var s = m.Open()) s.Write(Encoding.UTF8.GetBytes(manifestJson));

            var link = zip.CreateEntry(linkName);
            link.ExternalAttributes = 0xA1FF << 16; // S_IFLNK | 0777
            using (var s = link.Open()) s.Write("/etc/passwd"u8.ToArray());
        }
        return ms.ToArray();
    }

    private static string Sha256(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string FormatIssues(SkillPackageValidationResult res) =>
        string.Join("; ", res.Issues.Select(i => $"{i.Code}@{i.EntryPath}:{i.Message}"));

    private static void AssertHasCode(SkillPackageValidationResult res, SkillPackageErrorCode expected, string label)
    {
        Assert(!res.IsValid && res.Issues.Any(i => i.Code == expected),
            $"{label} 应触发 {expected}，实际 IsValid={res.IsValid}, Issues=[{FormatIssues(res)}]");
    }

    private static void AssertManifestHasCode(string json, SkillPackageErrorCode expected)
    {
        var issues = SkillPackageValidator.ValidateManifestJson(json, new SkillPackageValidationOptions { RequireSha256Manifest = false });
        Assert(issues.Any(i => i.Code == expected),
            $"清单校验应触发 {expected}，实际 [{string.Join("; ", issues.Select(i => $"{i.Code}:{i.Message}"))}]");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
