using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class GovernorAndSignalsTests
{
    public static int RunCli()
    {
        var cases = new (string Name, Action Test)[]
        {
            ("自动选档：显存 84/85/94/95% 边界与连续紧急减负安全档位更新", TestVramBoundariesAndConsecutiveEmergencySafeTier),
            ("自动选档：日常/互动/全屏分桶 3×2s 过载降档（CPU/GPU 取较紧不相加）与签名隔离", TestBucketedOverloadTighterMetricAndSignatures),
            ("自动选档：30s 稳定试升、15s 冷却、UserMaxTier 优先、预算异常禁升与试升失败回退", TestTrialUpgradeCooldownUserMaxAndRollback),
            ("四态切换：4s→S1、45s→S2、5m/锁屏/会议/暂停/设备失效/反作弊→S3 与校准摘要", TestFourRunStatesAndStatusSummary),
            ("反作弊隐匿守卫：Vanguard/EAC/ACE/BattlEye 纯函数离线识别、防误报与 S3 联动", TestAntiCheatVisibilityGuardOffline),
            ("本地 OTLP/Hook 接收器：默认关闭、仅 127.0.0.1、JSON Hook 与 OTLP Span 映射回放", TestLocalOtlpEventReceiverLoopbackAndReplay),
            ("Git 仓库活动监听：HEAD/COMMIT_EDITMSG/index 原子重命名与线程安全防抖", TestGitRepoActivityWatcherAtomicRenameAndDebounce),
            ("SMTC 媒体监听：原生 WinRT COM 零崩溃读取、异常静默降级与 0 录音/0 截屏校验", TestSmtcMediaMonitorSafeDegradation)
        };

        int passed = 0;
        int failed = 0;
        foreach (var (name, test) in cases)
        {
            try
            {
                test();
                passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        Console.WriteLine($"GOVERNOR_AND_SIGNALS_SUMMARY: passed={passed}, failed={failed}");
        if (failed == 0)
        {
            Console.WriteLine("GOVERNOR_AND_SIGNALS_TESTS_PASS");
            return 0;
        }
        return 1;
    }

    private static void TestVramBoundariesAndConsecutiveEmergencySafeTier()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        const ulong budget = 4_000_000_000UL; // 4 GB (exact integer percentages)

        // 84% -> NO downgrade
        var g84 = new StageQualityGovernor(StageQualityTier.Quality, utcNow: () => now);
        var d84 = g84.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 60, 8, 8, usagePct: 84, budget: budget));
        Assert(d84.Action == StageGovernorAction.None && g84.CurrentTier == StageQualityTier.Quality,
            $"84% 显存不应降档，实际 {d84}");

        // 85% -> downgrade 1 tier (non-emergency)
        var d85 = g84.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 60, 8, 8, usagePct: 85, budget: budget));
        Assert(d85.Action == StageGovernorAction.Downgrade
            && d85.PreviousTier == StageQualityTier.Quality
            && d85.CurrentTier == StageQualityTier.Balanced
            && !d85.ShouldReleaseTransientResources
            && !d85.ShouldStopLoading
            && g84.LastVerifiedSafeTier == StageQualityTier.Balanced,
            $"85% 显存应降一级并更新安全档位，实际 {d85}, safe={g84.LastVerifiedSafeTier}");
        Assert(!string.IsNullOrWhiteSpace(g84.LastDowngradeReason) && g84.LastDowngradeReason!.Contains("显存", StringComparison.Ordinal),
            $"降档原因应记录显存压力，实际 {g84.LastDowngradeReason}");

        // 94% -> normal downgrade 1 tier (strictly < 95%, NOT EmergencyRelief)
        var g94 = new StageQualityGovernor(StageQualityTier.Quality, utcNow: () => now);
        var d94 = g94.EvaluateSample(MakeSample(StageWorkloadBucket.Interactive, now, 60, 8, 8, usagePct: 94, budget: budget));
        Assert(d94.Action == StageGovernorAction.Downgrade
            && d94.CurrentTier == StageQualityTier.Balanced
            && !d94.ShouldReleaseTransientResources
            && !d94.ShouldStopLoading,
            $"94% 显存应触发普通降档而非紧急减负，实际 {d94}");

        // 95% -> EmergencyRelief + consecutive 95% downgrades MUST keep updating LastVerifiedSafeTier!
        var g95 = new StageQualityGovernor(StageQualityTier.Quality, utcNow: () => now);
        var e1 = g95.EvaluateSample(MakeSample(StageWorkloadBucket.Fullscreen, now, 60, 8, 8, usagePct: 95, budget: budget));
        Assert(e1.Action == StageGovernorAction.EmergencyRelief
            && e1.CurrentTier == StageQualityTier.Balanced
            && e1.ShouldReleaseTransientResources
            && e1.ShouldStopLoading
            && g95.LastVerifiedSafeTier == StageQualityTier.Balanced,
            $"首次 95% 显存应紧急减负并同步下调安全档位至 Balanced，实际 {e1}, safe={g95.LastVerifiedSafeTier}");

        now = now.AddSeconds(2);
        var e2 = g95.EvaluateSample(MakeSample(StageWorkloadBucket.Fullscreen, now, 60, 8, 8, usagePct: 96, budget: budget));
        Assert(e2.Action == StageGovernorAction.EmergencyRelief
            && e2.CurrentTier == StageQualityTier.PowerSaver
            && g95.LastVerifiedSafeTier == StageQualityTier.PowerSaver,
            $"连续第二次 ≥95% 显存应继续降档并更新安全档位至 PowerSaver，实际 {e2}, safe={g95.LastVerifiedSafeTier}");

        now = now.AddSeconds(2);
        var e3 = g95.EvaluateSample(MakeSample(StageWorkloadBucket.Fullscreen, now, 60, 8, 8, usagePct: 98, budget: budget));
        Assert(e3.Action == StageGovernorAction.EmergencyRelief
            && e3.CurrentTier == StageQualityTier.Static
            && g95.LastVerifiedSafeTier == StageQualityTier.Static,
            $"连续第三次 ≥95% 显存应降至 Static 且安全档位同步为 Static，实际 {e3}, safe={g95.LastVerifiedSafeTier}");
    }

    private static void TestBucketedOverloadTighterMetricAndSignatures()
    {
        var now = new DateTime(2026, 12, 18, 12, 10, 0, DateTimeKind.Utc);
        var gov = new StageQualityGovernor(StageQualityTier.Quality, utcNow: () => now);
        // TargetFps = 50 -> B = 20.0 ms, 1.15B = 23.0 ms, 0.75B = 15.0 ms

        // 1. CPU & GPU tighter metric (never sum): 14ms + 14ms = 28ms (>23ms), but tighter=14ms <= 15ms -> NOT overloaded!
        for (int i = 0; i < 4; i++)
        {
            now = now.AddSeconds(2);
            var d = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 14.0, gpuMs: 14.0, usagePct: 50));
            Assert(d.Action == StageGovernorAction.None && gov.CurrentTier == StageQualityTier.Quality,
                $"CPU/GPU 耗时应取较紧者而非相加，实际 {d}");
        }

        // 2. Sub-2s overload window does not count toward consecutive 2s overload streak
        now = now.AddSeconds(1);
        var shortOver = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 25.0, gpuMs: 8.0, usagePct: 50, windowSeconds: 1));
        Assert(shortOver.Action == StageGovernorAction.None && gov.CurrentTier == StageQualityTier.Quality,
            "不足 2 秒窗口不应累计降档窗口");

        // 3. Bucket isolation: 2 Daily + 2 Interactive + 2 Fullscreen overloads must NOT combine across buckets
        for (int i = 0; i < 2; i++)
        {
            now = now.AddSeconds(2);
            Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 24.0, gpuMs: 5.0, usagePct: 50)).Action == StageGovernorAction.None, "Daily 前 2 窗不降档");
            Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Interactive, now, 50, cpuMs: 5.0, gpuMs: 24.5, usagePct: 50)).Action == StageGovernorAction.None, "Interactive 前 2 窗不降档");
            Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Fullscreen, now, 50, cpuMs: 25.0, gpuMs: 10.0, usagePct: 50, signature: "dawn-720p")).Action == StageGovernorAction.None, "Fullscreen 前 2 窗不降档");
        }
        Assert(gov.CurrentTier == StageQualityTier.Quality, "分桶各 2 窗均未达 3 窗时不应降档");

        // 4. Config signature change resets Fullscreen bucket streak
        now = now.AddSeconds(2);
        var sigChange = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Fullscreen, now, 50, cpuMs: 25.0, gpuMs: 10.0, usagePct: 50, signature: "slash-720p"));
        Assert(sigChange.Action == StageGovernorAction.None && gov.CurrentTier == StageQualityTier.Quality,
            "短技能签名切换应重置计数，不应合并不同配置窗口");

        // 5. 3rd consecutive overload window in Interactive (GPU bottleneck) triggers downgrade!
        now = now.AddSeconds(2);
        var d3 = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Interactive, now, 50, cpuMs: 5.0, gpuMs: 24.5, usagePct: 50));
        Assert(d3.Action == StageGovernorAction.Downgrade
            && d3.PreviousTier == StageQualityTier.Quality
            && d3.CurrentTier == StageQualityTier.Balanced
            && (d3.Reason?.Contains("互动", StringComparison.Ordinal) ?? false)
            && (d3.Reason?.Contains("GPU", StringComparison.Ordinal) ?? false),
            $"互动桶第 3 个 2 秒窗口 GPU 超 1.15B 应降一级，实际 {d3}");

        // 6. Healthy 2s window resets overload streak (2 overload + 1 ok + 2 overload => NO downgrade)
        now = now.AddSeconds(2);
        Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 25.0, gpuMs: 5.0, usagePct: 50)).Action == StageGovernorAction.None, "第1窗过载");
        now = now.AddSeconds(2);
        Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 25.0, gpuMs: 5.0, usagePct: 50)).Action == StageGovernorAction.None, "第2窗过载");
        now = now.AddSeconds(2);
        Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 18.0, gpuMs: 18.0, usagePct: 50)).Action == StageGovernorAction.None, "正常窗清空过载连续计数");
        now = now.AddSeconds(2);
        Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 25.0, gpuMs: 5.0, usagePct: 50)).Action == StageGovernorAction.None, "重新第1窗过载");
        now = now.AddSeconds(2);
        Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, cpuMs: 25.0, gpuMs: 5.0, usagePct: 50)).Action == StageGovernorAction.None, "重新第2窗过载不降档");
        Assert(gov.CurrentTier == StageQualityTier.Balanced, "中断后 2 窗不应降档");
    }

    private static void TestTrialUpgradeCooldownUserMaxAndRollback()
    {
        var now = new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc);
        // TargetFps = 50 -> B = 20ms, 0.75B = 15ms, 1.25B = 25ms

        // 1. Blocked conditions: VRAM=70%, budget=0, unattributed VRAM, stale sample, invalid sample, present drop, software rendering
        var blockedGov = new StageQualityGovernor(StageQualityTier.PowerSaver, utcNow: () => now);
        now = now.AddSeconds(30);
        var dVram70 = blockedGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 70, windowSeconds: 30));
        Assert(dVram70.Action == StageGovernorAction.None && dVram70.AutoUpgradeBlocked, "显存 70%（非严格 <70%）应禁止升档");

        now = now.AddSeconds(30);
        var dBudget0 = blockedGov.EvaluateSample(new StageGovernorSample(
            StageWorkloadBucket.Daily, 50, 10, 10, 0, 0, true, now, TimeSpan.FromSeconds(30)));
        Assert(dBudget0.Action == StageGovernorAction.None && dBudget0.AutoUpgradeBlocked, "显存预算为 0 应禁止自动升档");

        now = now.AddSeconds(30);
        var dUnattr = blockedGov.EvaluateSample(new StageGovernorSample(
            StageWorkloadBucket.Daily, 50, 10, 10, 100, 1000, IsVramAttributed: false, now, TimeSpan.FromSeconds(30)));
        Assert(dUnattr.Action == StageGovernorAction.None && dUnattr.AutoUpgradeBlocked, "显存无法明确归属应禁止自动升档");

        now = now.AddSeconds(30);
        var dStale = blockedGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now.AddSeconds(-10), 50, 10, 10, usagePct: 40, windowSeconds: 30));
        Assert(dStale.Action == StageGovernorAction.None && dStale.AutoUpgradeBlocked, "过期样本应禁止自动升档");

        now = now.AddSeconds(30);
        var dPresentDrop = blockedGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 40, windowSeconds: 30, presentMs: 28.0));
        Assert(dPresentDrop.Action == StageGovernorAction.None && dPresentDrop.AutoUpgradeBlocked, "可见呈现未达标（>1.25B）应禁止盲升");

        // ResourceCreationFailed MUST still downgrade even with missing/zero VRAM budget!
        var dResFail = blockedGov.EvaluateSample(new StageGovernorSample(
            StageWorkloadBucket.Daily, 50, 10, 10, 0, 0, false, now, TimeSpan.FromSeconds(2), ResourceCreationFailed: true));
        Assert(dResFail.Action == StageGovernorAction.Downgrade && blockedGov.CurrentTier == StageQualityTier.Static,
            $"预算缺失时资源创建失败仍应允许降档，实际 {dResFail}");

        // Software rendering starts at Static and never auto-upgrades
        var swGov = new StageQualityGovernor(StageQualityTier.Quality, isSoftwareRendering: true, utcNow: () => now);
        Assert(swGov.CurrentTier == StageQualityTier.Static, "软渲染应强制从 Static 起测");
        now = now.AddSeconds(30);
        var dSw = swGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 5, 5, usagePct: 20, windowSeconds: 30));
        Assert(dSw.Action == StageGovernorAction.None && swGov.CurrentTier == StageQualityTier.Static, "软渲染禁止自动升档");

        // 2. Full 30s accumulation (15 x 2s windows) -> TrialUpgrade -> Trial failure rolls back to pre-trial tier & resets timer!
        var gov = new StageQualityGovernor(StageQualityTier.PowerSaver, userMaxTier: StageQualityTier.Balanced, utcNow: () => now);
        for (int i = 0; i < 14; i++)
        {
            now = now.AddSeconds(2);
            var step = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 14.5, 14.5, usagePct: 65));
            Assert(step.Action == StageGovernorAction.None && gov.CurrentTier == StageQualityTier.PowerSaver,
                $"累计 {(i + 1) * 2}s (<30s) 不应提前升档");
        }

        now = now.AddSeconds(2);
        var up1 = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 15.0, 15.0, usagePct: 69));
        Assert(up1.Action == StageGovernorAction.TrialUpgrade
            && up1.PreviousTier == StageQualityTier.PowerSaver
            && up1.CurrentTier == StageQualityTier.Balanced
            && gov.IsTrialUpgradeActive
            && gov.LastVerifiedSafeTier == StageQualityTier.PowerSaver,
            $"连续 30s ≤0.75B 且显存 <70% 应试升一级至 Balanced，实际 {up1}");

        // Simulate trial failure via 3 consecutive 2s overload windows -> rollback to PowerSaver!
        for (int i = 0; i < 2; i++)
        {
            now = now.AddSeconds(2);
            Assert(gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 24.0, 10.0, usagePct: 60)).Action == StageGovernorAction.None,
                "试升失败前 2 窗暂不回退");
        }
        now = now.AddSeconds(2);
        var rb = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 24.0, 10.0, usagePct: 60));
        Assert(rb.Action == StageGovernorAction.Downgrade
            && rb.PreviousTier == StageQualityTier.Balanced
            && rb.CurrentTier == StageQualityTier.PowerSaver
            && !gov.IsTrialUpgradeActive
            && gov.LastVerifiedSafeTier == StageQualityTier.PowerSaver
            && (rb.Reason?.Contains("试升", StringComparison.Ordinal) ?? false),
            $"试升失败应回退上一个合格档 PowerSaver 并记录原因，实际 {rb}");

        // Must re-accumulate 30s from scratch (28s is NOT enough!)
        now = now.AddSeconds(28);
        var notYet = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10.0, 10.0, usagePct: 50, windowSeconds: 28));
        Assert(notYet.Action == StageGovernorAction.None && gov.CurrentTier == StageQualityTier.PowerSaver,
            "试升回退后必须重新累计满 30 秒");

        now = now.AddSeconds(2);
        var up2 = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10.0, 10.0, usagePct: 50, windowSeconds: 2));
        Assert(up2.Action == StageGovernorAction.TrialUpgrade && gov.CurrentTier == StageQualityTier.Balanced,
            "重新累计满 30 秒且已过 15 秒冷却后应再次试升至 Balanced");

        // Confirm trial passes after 3 healthy 2s windows -> LastVerifiedSafeTier updates to Balanced
        for (int i = 0; i < 3; i++)
        {
            now = now.AddSeconds(2);
            gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 12.0, 12.0, usagePct: 55));
        }
        Assert(!gov.IsTrialUpgradeActive && gov.LastVerifiedSafeTier == StageQualityTier.Balanced,
            $"3 个健康窗口后应确认试升成功并更新安全档位为 Balanced，实际 trial={gov.IsTrialUpgradeActive}, safe={gov.LastVerifiedSafeTier}");

        // UserMaxTier = Balanced MUST block upgrading to Quality even after 30s stable
        now = now.AddSeconds(30);
        var capped = gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 8.0, 8.0, usagePct: 40, windowSeconds: 30));
        Assert(capped.Action == StageGovernorAction.None && capped.AutoUpgradeBlocked && gov.CurrentTier == StageQualityTier.Balanced,
            $"UserMaxTier=Balanced 必须优先阻止继续升档，实际 {capped}");

        // Lowering UserMaxTier below current immediately clamps down
        var clamp = gov.SetUserMaxTier(StageQualityTier.PowerSaver);
        Assert(clamp.Action == StageGovernorAction.ClampedToUserMax && gov.CurrentTier == StageQualityTier.PowerSaver,
            $"下调 UserMaxTier 应立即将当前档位限制至目标上限，实际 {clamp}");

        // 3. Explicit 15-second upgrade cooldown check
        var coolGov = new StageQualityGovernor(
            StageQualityTier.PowerSaver,
            userMaxTier: StageQualityTier.Ultra,
            utcNow: () => now,
            options: new StageQualityGovernorOptions
            {
                UpgradeStableDuration = TimeSpan.FromSeconds(6),
                UpgradeCooldown = TimeSpan.FromSeconds(15)
            });

        now = now.AddSeconds(6);
        var cUp1 = coolGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 50, windowSeconds: 6));
        Assert(cUp1.Action == StageGovernorAction.TrialUpgrade && coolGov.CurrentTier == StageQualityTier.Balanced, "首次升档应成功");

        // Advance only 10s (<15s cooldown) with 6s stable window -> MUST be blocked by 15s cooldown!
        now = now.AddSeconds(10);
        var cBlocked = coolGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 50, windowSeconds: 6));
        Assert(cBlocked.Action == StageGovernorAction.None
            && cBlocked.AutoUpgradeBlocked
            && coolGov.CurrentTier == StageQualityTier.Balanced
            && (cBlocked.UpgradeBlockedReason?.Contains("冷却", StringComparison.Ordinal) ?? false),
            $"距上次升档仅 10s (<15s) 必须受冷却拦截，实际 {cBlocked}");

        // Advance another 5s (total 15s since last upgrade) -> cooldown satisfied -> TrialUpgrade!
        now = now.AddSeconds(5);
        var cUp2 = coolGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 50, windowSeconds: 2));
        Assert(cUp2.Action == StageGovernorAction.TrialUpgrade && coolGov.CurrentTier == StageQualityTier.Quality,
            $"满 15s 冷却后应允许再次试升一级，实际 {cUp2}");

        // Trial upgrade with persistent visible present drop (3 x 2s) rolls back to Balanced!
        for (int i = 0; i < 2; i++)
        {
            now = now.AddSeconds(2);
            Assert(coolGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 50, presentMs: 30.0)).Action == StageGovernorAction.None,
                "试升期间前 2 窗掉帧暂不回退");
        }
        now = now.AddSeconds(2);
        var presentRb = coolGov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 50, 10, 10, usagePct: 50, presentMs: 30.0));
        Assert(presentRb.Action == StageGovernorAction.Downgrade
            && presentRb.CurrentTier == StageQualityTier.Balanced
            && !coolGov.IsTrialUpgradeActive
            && coolGov.LastVerifiedSafeTier == StageQualityTier.Balanced,
            $"试升期间连续 3 窗呈现未达标应回退至上一个合格档 Balanced，实际 {presentRb}");
    }

    private static void TestFourRunStatesAndStatusSummary()
    {
        var now = new DateTime(2026, 12, 18, 14, 0, 0, DateTimeKind.Utc);
        var gov = new StageQualityGovernor(StageQualityTier.Quality, utcNow: () => now);
        Assert(gov.RunState == StageRunState.S0Active, "初始应为 S0Active");

        // 3s -> still S0
        now = now.AddSeconds(3);
        var s3 = gov.EvaluateRunState(new StageRunStateInput());
        Assert(s3.CurrentState == StageRunState.S0Active && !s3.Changed, $"3s 应维持 S0，实际 {s3}");

        // 4s -> S1Idle
        now = now.AddSeconds(1);
        var s4 = gov.EvaluateRunState(new StageRunStateInput());
        Assert(s4.CurrentState == StageRunState.S1Idle && s4.Changed, $"4s 应切 S1Idle，实际 {s4}");

        // 45s -> S2Frozen
        now = now.AddSeconds(41);
        var s45 = gov.EvaluateRunState(new StageRunStateInput());
        Assert(s45.CurrentState == StageRunState.S2Frozen && s45.Changed && s45.ShouldStopCapture,
            $"45s 应切 S2Frozen 并停采集，实际 {s45}");

        // 5m -> S3Hibernated
        now = now.AddSeconds(255);
        var s300 = gov.EvaluateRunState(new StageRunStateInput());
        Assert(s300.CurrentState == StageRunState.S3Hibernated && s300.Changed && s300.ShouldHideTopMost && s300.ShouldStopCapture,
            $"5 分钟应切 S3Hibernated 并隐藏置顶/停采集，实际 {s300}");

        // Interaction wakes back to S0
        now = now.AddSeconds(1);
        var wake = gov.EvaluateRunState(new StageRunStateInput(HasRecentInteractionOrSkill: true));
        Assert(wake.CurrentState == StageRunState.S0Active && wake.Changed, "互动应恢复 S0");

        // Lock screen / Meeting mode / User pause / DeviceLost / AntiCheat override immediately even if pinned
        var lockDecision = gov.EvaluateRunState(new StageRunStateInput(IsSessionLocked: true, IsPinnedActive: true));
        Assert(lockDecision.CurrentState == StageRunState.S3Hibernated && lockDecision.ShouldHideTopMost, "锁屏应立即进入 S3");

        gov.RecordInteraction();
        var meetDecision = gov.EvaluateRunState(new StageRunStateInput(IsMeetingMode: true, HasRecentInteractionOrSkill: true));
        Assert(meetDecision.CurrentState == StageRunState.S3Hibernated && meetDecision.ShouldHideTopMost && meetDecision.ShouldStopCapture,
            "会议模式应优先于互动并立即进入 S3");

        // Calibration export + status summary formatting
        var baseline = LocalDeviceCalibration.RecommendInitialTier("NVIDIA GeForce RTX 5070 Ti", 0x10DE, 16UL << 30, 120);
        gov.EvaluateSample(MakeSample(StageWorkloadBucket.Daily, now, 60, 8, 8, usagePct: 86));
        var updated = gov.ToUpdatedCalibration(baseline);
        Assert(updated.CurrentTier == StageQualityTier.Balanced && !string.IsNullOrWhiteSpace(updated.LastDowngradeReason),
            $"ToUpdatedCalibration 应写入降档后档位与原因，实际 {updated}");
        var summary = gov.FormatStatusSummary();
        Assert(summary.Contains("自动 · 均衡", StringComparison.Ordinal) && summary.Contains("下次在空闲时复测", StringComparison.Ordinal),
            $"状态摘要格式不符合预期：{summary}");
    }

    private static void TestAntiCheatVisibilityGuardOffline()
    {
        // Clean desktop processes -> clear
        var clean = AntiCheatVisibilityGuard.Evaluate(["explorer.exe", "Code.exe", "devenv", "space.exe", "trace.exe", "svchost"]);
        Assert(!clean.IsDetected && clean.ForcedRunState is null && !clean.ShouldHideAllTopMostWindows && !clean.ShouldPauseInputHooks && clean.Matches.Count == 0,
            $"普通进程（含 space/trace）不应误报反作弊，实际 {clean}");

        // Vanguard (vgc / vgtray), EAC, ACE, BattlEye (BEService) — including relative/quoted paths
        var cases = new (string Process, string ExpectedFamily)[]
        {
            ("\"Riot Vanguard\\vgc.exe\"", "Vanguard"),
            ("vgtray.exe", "Vanguard"),
            ("EasyAntiCheat_EOS.exe", "EAC"),
            ("EAC", "EAC"),
            ("ACE.exe", "ACE"),
            ("SGuard64.exe", "ACE"),
            ("BEService.exe", "BattlEye"),
            ("BEService_x64", "BattlEye")
        };

        foreach (var (proc, family) in cases)
        {
            var res = AntiCheatVisibilityGuard.Evaluate(["explorer.exe", proc]);
            Assert(res.IsDetected
                && res.ForcedRunState == StageRunState.S3Hibernated
                && res.ShouldHideAllTopMostWindows
                && res.ShouldPauseInputHooks
                && res.Matches.Any(m => m.Family == family),
                $"应识别反作弊进程 {proc} -> {family} 并强制 S3 + 隐藏 TOPMOST，实际 {res}");
        }

        // Extra custom process name
        var custom = AntiCheatVisibilityGuard.Evaluate(["my_custom_ac.exe"], extraProcessNames: ["my_custom_ac"]);
        Assert(custom.IsDetected && custom.ForcedRunState == StageRunState.S3Hibernated && custom.Matches[0].Family == "Custom",
            $"自定义反作弊进程列表应命中，实际 {custom}");

        // Linkage into StageQualityGovernor
        var gov = new StageQualityGovernor(StageQualityTier.Quality);
        var acHit = AntiCheatVisibilityGuard.Evaluate(["vgc.exe", "BEService.exe"]);
        var stateDecision = gov.EvaluateRunState(new StageRunStateInput(IsAntiCheatActive: acHit.IsDetected, IsPinnedActive: true));
        Assert(stateDecision.CurrentState == StageRunState.S3Hibernated && stateDecision.ShouldHideTopMost && stateDecision.ShouldStopCapture,
            $"反作弊命中联动状态机应立即进入 S3Hibernated 并隐藏全部 TOPMOST 窗口，实际 {stateDecision}");
    }

    private static void TestLocalOtlpEventReceiverLoopbackAndReplay()
    {
        var now = new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);
        var aggregator = new CompanionEventAggregator();
        var received = new ConcurrentQueue<CompanionTaskEvent>();

        using var receiver = new LocalOtlpEventReceiver(aggregator, utcNow: () => now);
        Assert(!receiver.IsRunning && receiver.BoundPort == 0, "LocalOtlpEventReceiver 默认必须处于关闭状态");
        receiver.EventReceived += ev => received.Enqueue(ev);

        Assert(receiver.Start(port: 0, out var startMsg), $"动态空闲回环端口启动失败：{startMsg}");
        Assert(receiver.IsRunning && receiver.BoundPort > 0 && receiver.BaseUrl.StartsWith("http://127.0.0.1:", StringComparison.Ordinal),
            $"接收器必须仅绑定 127.0.0.1，实际 {receiver.BaseUrl}");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        // 1. Health endpoint
        var healthResp = http.GetAsync(receiver.BaseUrl + "health").GetAwaiter().GetResult();
        Assert(healthResp.StatusCode == HttpStatusCode.OK, $"GET /health 应返回 200，实际 {healthResp.StatusCode}");

        // 2. JSON Hook: PermissionRequest on session A (verify reserved fields + path sanitization)
        const string hookApprovalJson = """
        {
          "hook_event_name": "PermissionRequest",
          "tool": "claude-code",
          "cwd": "repos/demo-workspace/my-secret-repo",
          "session_id": "sess-a",
          "turn_id": "turn-1",
          "tool_name": "Bash",
          "trace_id": "4bf92f3577b34da6a3ce929d0e0e4736",
          "span_id": "00f067aa0ba902b7",
          "source_protocol": "claude-hook",
          "summary": "请求执行 git status"
        }
        """;
        var r1 = PostJson(http, receiver.BaseUrl + "hooks", hookApprovalJson);
        Assert(r1.Status == HttpStatusCode.OK && r1.Body.Contains("\"ingested\":1", StringComparison.Ordinal),
            $"Hook PermissionRequest 应成功入队，实际 {r1.Status} {r1.Body}");

        Assert(received.TryDequeue(out var hookEv), "应收到 Hook 映射事件");
        Assert(hookEv.Status == CompanionTaskStatus.AwaitingApproval
            && hookEv.SourceProtocol == "claude-hook"
            && hookEv.ToolName == "Bash"
            && hookEv.TraceId == "4bf92f3577b34da6a3ce929d0e0e4736"
            && hookEv.SpanId == "00f067aa0ba902b7"
            && hookEv.WorkspaceAlias == "my-secret-repo"
            && !hookEv.WorkspaceAlias.Contains('\\'),
            $"Hook 预留字段与安全工作区别名映射有误：{hookEv}");

        // 3. OTLP/HTTP JSON span: error span on session B + tool span on session C
        const string otlpTracesJson = """
        {
          "resourceSpans": [
            {
              "resource": {
                "attributes": [
                  { "key": "service.name", "value": { "stringValue": "codex-cli" } },
                  { "key": "workspace.alias", "value": { "stringValue": "demo-app" } }
                ]
              },
              "scopeSpans": [
                {
                  "scope": { "name": "codex.agent" },
                  "spans": [
                    {
                      "traceId": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                      "spanId": "1111111111111111",
                      "name": "tool.execute",
                      "status": { "code": 2, "message": "dotnet test failed" },
                      "attributes": [
                        { "key": "gen_ai.tool.name", "value": { "stringValue": "run_command" } },
                        { "key": "session.id", "value": { "stringValue": "sess-b" } },
                        { "key": "turn.id", "value": { "stringValue": "turn-2" } }
                      ]
                    },
                    {
                      "traceId": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                      "spanId": "2222222222222222",
                      "name": "tool.read_file",
                      "status": { "code": 1 },
                      "attributes": [
                        { "key": "gen_ai.tool.name", "value": { "stringValue": "read_file" } },
                        { "key": "session.id", "value": { "stringValue": "sess-c" } },
                        { "key": "turn.id", "value": { "stringValue": "turn-3" } }
                      ]
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;
        var r2 = PostJson(http, receiver.BaseUrl + "v1/traces", otlpTracesJson);
        Assert(r2.Status == HttpStatusCode.OK && r2.Body.Contains("\"ingested\":2", StringComparison.Ordinal),
            $"OTLP /v1/traces 应成功映射并入队 2 条事件，实际 {r2.Status} {r2.Body}");

        Assert(received.TryDequeue(out var otlpErrEv), "应收到第 1 条 OTLP 事件");
        Assert(received.TryDequeue(out var otlpToolEv), "应收到第 2 条 OTLP 事件");
        Assert(otlpErrEv.Status == CompanionTaskStatus.Failed
            && otlpErrEv.SourceProtocol == "otlp/http-json"
            && otlpErrEv.ToolName == "run_command"
            && otlpErrEv.TraceId == "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            && otlpErrEv.SpanId == "1111111111111111",
            $"OTLP 错误 span 映射有误：{otlpErrEv}");
        Assert(otlpToolEv.Status == CompanionTaskStatus.Running
            && otlpToolEv.ToolName == "read_file",
            $"单个工具 span 结束不得误报整轮 Succeeded，应为 Running，实际 {otlpToolEv}");

        // Verify aggregator arbitration: sess-a (AwaitingApproval) stays primary over sess-b (Failed) & sess-c (Running)
        var snap1 = aggregator.Snapshot(now.AddSeconds(1));
        Assert(snap1.EffectiveStatus == CompanionTaskStatus.AwaitingApproval
            && snap1.PrimarySessionId == "sess-a"
            && snap1.PendingApprovalCount == 1
            && snap1.ActiveSessionCount == 3
            && !snap1.HasExplicitNewCompletion,
            $"聚合快照应以待审批会话 A 为主且无误报完成，实际 {snap1}");

        // Expire sess-a -> sess-b (Failed) becomes primary!
        aggregator.ExpireSession("claude-code", "sess-a");
        var snap2 = aggregator.Snapshot(now.AddSeconds(2));
        Assert(snap2.EffectiveStatus == CompanionTaskStatus.Failed && snap2.PrimarySessionId == "sess-b",
            $"A 释放后应展示失败会话 B，实际 {snap2}");

        // Explicit turn completion via OTLP -> triggers HasExplicitNewCompletion once
        const string otlpDoneJson = """
        {
          "resourceSpans": [{
            "resource": { "attributes": [{ "key": "service.name", "value": { "stringValue": "codex-cli" } }] },
            "scopeSpans": [{
              "spans": [{
                "traceId": "cccccccccccccccccccccccccccccccc",
                "spanId": "3333333333333333",
                "name": "agent.turn",
                "status": { "code": 1 },
                "attributes": [
                  { "key": "session.id", "value": { "stringValue": "sess-c" } },
                  { "key": "turn.id", "value": { "stringValue": "turn-3" } }
                ]
              }]
            }]
          }]
        }
        """;
        var r3 = PostJson(http, receiver.BaseUrl + "v1/traces", otlpDoneJson);
        Assert(r3.Status == HttpStatusCode.OK && r3.Body.Contains("\"ingested\":1", StringComparison.Ordinal), "显式完成 span 应入队");
        var snap3 = aggregator.Snapshot(now.AddSeconds(3));
        Assert(snap3.HasExplicitNewCompletion && snap3.CompletedSessionId == "sess-c",
            $"显式完成 span 应触发一次完成信号，实际 {snap3}");

        // Invalid JSON -> 400; Unknown path -> 404
        var badJson = PostJson(http, receiver.BaseUrl + "hooks", "{invalid-json");
        Assert(badJson.Status == HttpStatusCode.BadRequest, $"非法 JSON 应返回 400，实际 {badJson.Status}");
        var notFound = PostJson(http, receiver.BaseUrl + "unknown", "{}");
        Assert(notFound.Status == HttpStatusCode.NotFound, $"未知路由应返回 404，实际 {notFound.Status}");

        receiver.Stop();
        Assert(!receiver.IsRunning, "Stop 后接收器必须停止运行");
    }

    private static void TestGitRepoActivityWatcherAtomicRenameAndDebounce()
    {
        // 1. Pure parser unit checks
        Assert(GitRepoActivityWatcher.TryMapWatchedFileName("HEAD", out var k1) && k1 == GitRepoActivityKind.HeadChanged, "应识别 HEAD");
        Assert(GitRepoActivityWatcher.TryMapWatchedFileName("COMMIT_EDITMSG", out var k2) && k2 == GitRepoActivityKind.CommitMessageUpdated, "应识别 COMMIT_EDITMSG");
        Assert(GitRepoActivityWatcher.TryMapWatchedFileName("index", out var k3) && k3 == GitRepoActivityKind.IndexUpdated, "应识别 index");
        Assert(!GitRepoActivityWatcher.TryMapWatchedFileName("HEAD.lock", out _), "应忽略 HEAD.lock");
        Assert(!GitRepoActivityWatcher.TryMapWatchedFileName("index.lock", out _), "应忽略 index.lock");
        Assert(!GitRepoActivityWatcher.TryMapWatchedFileName("config", out _), "应忽略 config");

        Assert(GitRepoActivityWatcher.ParseHeadContent("ref: refs/heads/feat/p1-governor-signals\n") == "feat/p1-governor-signals", "分支名解析错误");
        Assert(GitRepoActivityWatcher.ParseHeadContent("a1b2c3d4e5f678901234567890abcdef12345678\n") == "detached@a1b2c3d", "游离 HEAD 解析错误");
        Assert(GitRepoActivityWatcher.ParseCommitSubject("# comment\n\nfeat(signals): add watcher\n# body") == "feat(signals): add watcher", "提交标题解析错误");

        // 2. Real temp repo with atomic lockfile renames + debounce
        var tempRoot = Path.Combine(Path.GetTempPath(), "ftc-git-watch-" + Guid.NewGuid().ToString("N")[..8]);
        var gitDir = Path.Combine(tempRoot, ".git");
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(gitDir, "HEAD"), "ref: refs/heads/main\n", new UTF8Encoding(false));

        try
        {
            var events = new ConcurrentQueue<GitRepoActivityEvent>();
            using var signal = new ManualResetEventSlim(false);

            using var watcher = new GitRepoActivityWatcher(tempRoot, debounceInterval: TimeSpan.FromMilliseconds(120), repoAlias: "demo-repo");
            watcher.ActivityDetected += ev =>
            {
                events.Enqueue(ev);
                signal.Set();
            };

            Assert(watcher.Start() && watcher.IsWatching, "GitRepoActivityWatcher 应成功启动");

            // Unrelated file writes should produce 0 events
            File.WriteAllText(Path.Combine(gitDir, "FETCH_HEAD"), "ignored\n");
            File.WriteAllText(Path.Combine(gitDir, "HEAD.lock"), "ref: refs/heads/temp\n");
            Thread.Sleep(240);
            Assert(events.IsEmpty, $"无关文件或 .lock 文件不应触发活动事件，实际收到 {events.Count} 条");

            // Burst of 4 atomic renames onto HEAD within 20ms -> debounced to 1 HeadChanged with final branch!
            for (int i = 1; i <= 4; i++)
            {
                var tmp = Path.Combine(gitDir, "HEAD.lock");
                File.WriteAllText(tmp, $"ref: refs/heads/feat/branch-{i}\n", new UTF8Encoding(false));
                File.Move(tmp, Path.Combine(gitDir, "HEAD"), overwrite: true);
            }
            Assert(signal.Wait(TimeSpan.FromSeconds(3)), "等待 HEAD 原子重命名防抖事件超时");
            Thread.Sleep(220);

            var headEvents = Drain(events);
            Assert(headEvents.Count == 1
                && headEvents[0].Kind == GitRepoActivityKind.HeadChanged
                && headEvents[0].RepoAlias == "demo-repo"
                && headEvents[0].BranchOrRef == "feat/branch-4",
                $"4 次连续 HEAD 原子重命名应防抖合并为 1 条且指向最终分支，实际 {headEvents.Count}: {string.Join(", ", headEvents)}");

            // COMMIT_EDITMSG write -> CommitMessageUpdated
            signal.Reset();
            File.WriteAllText(Path.Combine(gitDir, "COMMIT_EDITMSG"), "# please enter message\nfix(governor): clamp safe tier\n", new UTF8Encoding(false));
            Assert(signal.Wait(TimeSpan.FromSeconds(3)), "等待 COMMIT_EDITMSG 事件超时");
            Thread.Sleep(220);

            var commitEvents = Drain(events);
            Assert(commitEvents.Count == 1
                && commitEvents[0].Kind == GitRepoActivityKind.CommitMessageUpdated
                && commitEvents[0].CommitSubject == "fix(governor): clamp safe tier",
                $"COMMIT_EDITMSG 应输出清洗后的提交标题，实际 {string.Join(", ", commitEvents)}");

            // Burst of 4 atomic renames onto index -> debounced to 1 IndexUpdated!
            signal.Reset();
            for (int i = 1; i <= 4; i++)
            {
                var idxLock = Path.Combine(gitDir, "index.lock");
                File.WriteAllBytes(idxLock, [(byte)'D', (byte)'I', (byte)'R', (byte)'C', (byte)i]);
                File.Move(idxLock, Path.Combine(gitDir, "index"), overwrite: true);
            }
            Assert(signal.Wait(TimeSpan.FromSeconds(3)), "等待 index 原子重命名防抖事件超时");
            Thread.Sleep(220);

            var idxEvents = Drain(events);
            Assert(idxEvents.Count == 1 && idxEvents[0].Kind == GitRepoActivityKind.IndexUpdated,
                $"4 次连续 index 原子重命名应防抖合并为 1 条 IndexUpdated，实际 {idxEvents.Count}: {string.Join(", ", idxEvents)}");

            // Worktree .git file resolution test
            var wtRoot = Path.Combine(tempRoot, "wt-sub");
            Directory.CreateDirectory(wtRoot);
            File.WriteAllText(Path.Combine(wtRoot, ".git"), $"gitdir: {gitDir}\n", new UTF8Encoding(false));
            using var wtWatcher = new GitRepoActivityWatcher(wtRoot);
            Assert(string.Equals(Path.GetFullPath(wtWatcher.GitDirectory), Path.GetFullPath(gitDir), StringComparison.OrdinalIgnoreCase),
                $"应正确解析 worktree .git 文件指向，实际 {wtWatcher.GitDirectory}");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestSmtcMediaMonitorSafeDegradation()
    {
        var now = new DateTime(2026, 12, 18, 16, 0, 0, DateTimeKind.Utc);

        // 1. Live native WinRT COM query on real Windows host must NEVER throw (returns snapshot or null cleanly)
        var liveMonitor = new SmtcMediaMonitor(queryTimeoutMs: 1200, utcNow: () => now);
        var liveSync = liveMonitor.TryGetCurrentSnapshot();
        var liveAsync = liveMonitor.GetCurrentSnapshotAsync().GetAwaiter().GetResult();
        Assert(liveMonitor.ConsecutiveFailures == 0, $"原生 WinRT SMTC 读取不应抛出异常，failures={liveMonitor.ConsecutiveFailures}");
        if (liveSync is { } snap)
        {
            Assert(snap.ProgressRatio is >= 0.0 and <= 1.0, $"媒体进度比例越界：{snap.ProgressRatio}");
        }
        _ = liveAsync;

        // 2. COMException / DllNotFoundException / TimeoutException -> silent degradation to null
        var comFail = new SmtcMediaMonitor(
            (_, _) => throw new COMException("REGDB_E_CLASSNOTREG", unchecked((int)0x80040154)),
            utcNow: () => now);
        Assert(comFail.TryGetCurrentSnapshot() is null && comFail.ConsecutiveFailures == 1, "COMException 应静默降级返回 null");
        Assert(comFail.GetCurrentSnapshotAsync().GetAwaiter().GetResult() is null && comFail.ConsecutiveFailures == 2,
            "异步路径 COMException 应静默降级返回 null");

        var dllFail = new SmtcMediaMonitor((_, _) => throw new DllNotFoundException("combase.dll"), utcNow: () => now);
        Assert(dllFail.TryGetCurrentSnapshot() is null && dllFail.ConsecutiveFailures == 1, "DllNotFoundException 应静默降级返回 null");

        // 3. Empty/no-session and Closed empty session -> null cleanly with 0 failures
        var emptyMon = new SmtcMediaMonitor((_, _) => null, utcNow: () => now);
        Assert(emptyMon.TryGetCurrentSnapshot() is null && emptyMon.ConsecutiveFailures == 0, "无会话时应返回 null 且不计错误");

        var closedEmpty = new SmtcMediaMonitor(
            (_, _) => new SmtcMediaSnapshot("app", "", "", "", SmtcPlaybackStatus.Closed, TimeSpan.Zero, TimeSpan.Zero, now),
            utcNow: () => now);
        Assert(closedEmpty.TryGetCurrentSnapshot() is null, "Closed 空会话应归一化为 null");

        // 4. Valid playing snapshot + IsEnabled=false short-circuit
        int probeCalls = 0;
        var playingMon = new SmtcMediaMonitor(
            (_, _) =>
            {
                Interlocked.Increment(ref probeCalls);
                return new SmtcMediaSnapshot(
                    "Spotify.exe",
                    "Dawn Feather",
                    "Aether Sound",
                    "Single",
                    SmtcPlaybackStatus.Playing,
                    TimeSpan.FromSeconds(45),
                    TimeSpan.FromSeconds(180),
                    now);
            },
            utcNow: () => now);

        var active = playingMon.TryGetCurrentSnapshot();
        Assert(active is { IsPlaying: true, Title: "Dawn Feather", Artist: "Aether Sound" }
            && Math.Abs(active.Value.ProgressRatio - 0.25) < 1e-6,
            $"有效播放快照解析有误：{active}");

        playingMon.IsEnabled = false;
        int callsBefore = probeCalls;
        Assert(playingMon.TryGetCurrentSnapshot() is null && probeCalls == callsBefore, "禁用状态不得触发 WinRT 探测");

        // 5. Static privacy check: 0 audio recording & 0 screen capture APIs in SmtcMediaMonitor.cs
        var smtcPath = LocateRepoFile("src", "FtcSwitcher", "SmtcMediaMonitor.cs");
        var smtcSrc = File.ReadAllText(smtcPath);
        string[] forbidden = ["waveInOpen", "IAudioCaptureClient", "IMMDeviceEnumerator", "CopyFromScreen", "BitBlt", "DuplicateOutput"];
        foreach (var token in forbidden)
            Assert(!smtcSrc.Contains(token, StringComparison.Ordinal), $"SmtcMediaMonitor.cs 不得包含录音或截屏 API：{token}");
    }

    private static StageGovernorSample MakeSample(
        StageWorkloadBucket bucket,
        DateTime observedUtc,
        double targetFps,
        double cpuMs,
        double gpuMs,
        ulong usagePct,
        ulong budget = 4_000_000_000UL,
        double windowSeconds = 2.0,
        double? presentMs = null,
        string? signature = null)
    {
        ulong usage = (ulong)((UInt128)budget * usagePct / 100);
        return new StageGovernorSample(
            Bucket: bucket,
            TargetFps: targetFps,
            CpuFrameMsP95: cpuMs,
            GpuFrameMsP95: gpuMs,
            VramCurrentUsageBytes: usage,
            VramBudgetBytes: budget,
            IsVramAttributed: true,
            SampleObservedUtc: observedUtc,
            WindowDuration: TimeSpan.FromSeconds(windowSeconds),
            PresentIntervalMsP95: presentMs,
            IsValid: true,
            ConfigSignature: signature,
            PresentTargetMet: true,
            ResourceCreationFailed: false);
    }

    private static (HttpStatusCode Status, string Body) PostJson(HttpClient http, string url, string json)
    {
        using var content = new StringContent(json, new UTF8Encoding(false), "application/json");
        using var resp = http.PostAsync(url, content).GetAwaiter().GetResult();
        var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        return (resp.StatusCode, body);
    }

    private static List<T> Drain<T>(ConcurrentQueue<T> queue)
    {
        var list = new List<T>();
        while (queue.TryDequeue(out var item))
            list.Add(item);
        return list;
    }

    private static string LocateRepoFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine([dir.FullName, .. relativeParts]);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"未在仓库目录树找到 {Path.Combine(relativeParts)}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
