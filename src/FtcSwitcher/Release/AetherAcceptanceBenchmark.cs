using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Release;

/// <summary>
/// Nearest-rank percentile summary (<c>ceil(p * N) - 1</c>) matching 03 §3 telemetry reporting.
/// </summary>
internal sealed record PercentileStats(
    int Count,
    double Min,
    double Mean,
    double P50,
    double P95,
    double P99,
    double Max)
{
    public bool HasSamples => Count > 0;

    public static PercentileStats Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Strictly separated four-column test outcome counts (00 §7.3, 03 §1).
/// <see cref="Skipped"/> is NEVER folded into <see cref="Passed"/>.
/// </summary>
internal readonly record struct TestOutcomeCounts
{
    public int Passed { get; }
    public int Failed { get; }
    public int Skipped { get; }
    public int NotRun { get; }

    public TestOutcomeCounts(int passed, int failed, int skipped, int notRun)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(passed);
        ArgumentOutOfRangeException.ThrowIfNegative(failed);
        ArgumentOutOfRangeException.ThrowIfNegative(skipped);
        ArgumentOutOfRangeException.ThrowIfNegative(notRun);
        Passed = passed;
        Failed = failed;
        Skipped = skipped;
        NotRun = notRun;
    }

    public int Total => Passed + Failed + Skipped + NotRun;
    public int Executed => Passed + Failed;
    public bool HasFailures => Failed > 0;
    public bool AllPassedStrict => Failed == 0 && Skipped == 0 && NotRun == 0 && Passed > 0;

    public double PassRateOverTotal => Total == 0 ? 0.0 : (double)Passed / Total;
    public double PassRateOverExecuted => Executed == 0 ? 0.0 : (double)Passed / Executed;

    public TestOutcomeCounts Add(TestOutcomeCounts other) =>
        new(Passed + other.Passed, Failed + other.Failed, Skipped + other.Skipped, NotRun + other.NotRun);

    public string FormatSummary() =>
        $"{Passed} 通过 / {Failed} 失败 / {Skipped} 跳过 / {NotRun} 未执行";
}

internal enum MachineRole
{
    Home = 0,
    Office = 1,
    Other = 2
}

internal enum MachineVerificationStatus
{
    Passed = 0,
    Failed = 1,
    PendingRetest = 2,
    NotRun = 3,
    SoftwareFallbackBlocked = 4
}

internal sealed record MachineAcceptanceReport(
    MachineRole Role,
    string MachineLabel,
    string GpuModel,
    string EnvironmentSummary,
    MachineVerificationStatus Status,
    TestOutcomeCounts TestCounts,
    bool IsSoftwareRendering = false,
    bool IsRealHardwareEvidence = true,
    double? AverageVisibleFps = null,
    PercentileStats? FrameIntervalMs = null,
    double? PrivateWorkingSetP95MiB = null,
    double? PeakVramMiB = null,
    double? ColdStartFirstFrameMs = null,
    PercentileStats? CancelLatencyMs = null,
    string? EvidencePath = null,
    string? Notes = null);

internal sealed record DualMachineSignOffResult(
    bool DualMachineSignOffEligible,
    bool HomePassed,
    bool OfficePassed,
    string HomeStatusLabel,
    string OfficeStatusLabel,
    string Summary,
    IReadOnlyList<string> BlockingReasons);

internal sealed record DeterministicEnduranceReport(
    int WarmupRounds,
    int MeasuredRounds,
    int Fps,
    int AudioSampleRateHz,
    int TimelineFrameCount,
    long TimelineDurationUs,
    long TimelineImpactUs,
    int? TimelineImpactDispatchedFrame,
    string TimelineFrameDigestSha256,
    int TimelineDigestMismatches,
    int TimelineDuplicateEvents,
    PercentileStats TimelineRoundDurationMs,
    int MotionRoundsCompleted,
    int MotionPopCount,
    int MotionStateDriftCount,
    float MotionMaxTransitionPopRad,
    float MotionMaxFrameJointDeltaRad,
    float MotionMaxFrameRootDelta,
    float MotionMaxEndPoseDriftRad,
    int GovernorDowngradeCount,
    int GovernorTrialUpgradeCount,
    int GovernorEmergencyReliefCount,
    int GovernorHistoryCount,
    int GovernorMaxObservedHistoryCount,
    int GovernorMaxHistoryEntries,
    int GovernorHistoryLeakCount,
    int GovernorUnexpectedDecisionCount,
    PercentileStats CancelLatencyMs,
    string CancelMeasurementOrigin,
    bool AllCancelledStoppedAudio,
    long ManagedMemoryDeltaBytes,
    bool EndurancePassed,
    IReadOnlyList<string> FailureReasons);

/// <summary>
/// Strictly 8-column acceptance table row aligned with <c>03-原型验证与发布验收.md §5</c>.
/// </summary>
internal sealed record AcceptanceTableRow(
    string VersionAndRound,
    string GroupAndScene,
    string InputHashAndEnvironment,
    string VisibleFpsAndFrameInterval,
    string PrivateWorkingSetAndPeakVram,
    string FirstFrameAndCancelP95,
    string ProofAndLogPath,
    string ConclusionAndNextStep);

internal sealed record AcceptanceBenchmarkReport(
    string VersionAndRound,
    string GeneratedAtUtc,
    TestOutcomeCounts TestCounts,
    DualMachineSignOffResult DualMachineSignOff,
    DeterministicEnduranceReport Endurance,
    IReadOnlyList<AcceptanceTableRow> MarkdownRows);

/// <summary>
/// Automated acceptance metrics, dual-machine sign-off gate, fast deterministic 50-round endurance
/// benchmark, and 03 §5 Markdown/JSON report generator.
/// </summary>
internal static class AetherAcceptanceBenchmark
{
    public const string OfficePendingRetestLabel = "待回公司补测";
    public const string DefaultCancelMeasurementOrigin = "programmatic_clock_and_fsm_cancel";
    public const double CancelLatencyP95TargetMs = 50.0;

    private const float InstantTransitionPopLimitRad = 1e-4f;
    private const float InstantTransitionRootPopLimit = 1e-4f;
    private const float FrameJointDeltaLimitRad = 0.25f;
    private const float FrameRootDeltaLimit = 0.05f;
    private const float EndPoseDriftLimitRad = 0.01f;
    private const float EndResidualLimit = 0.01f;
    private const int DeterministicCancelSeed = 20261218;

    private static readonly string[] MarkdownHeaderColumns =
    [
        "版本与轮次",
        "组别与场景",
        "输入哈希与环境",
        "可见 FPS / 帧间隔 P95、P99",
        "私有工作集 P95 / 显存峰值",
        "首帧 / 取消 P95",
        "审片与日志路径",
        "结论和下一步"
    ];

    private static readonly JsonSerializerOptions JsonPrettyOpts = CreateJsonOptions(indented: true);
    private static readonly JsonSerializerOptions JsonCompactOpts = CreateJsonOptions(indented: false);

    private static JsonSerializerOptions CreateJsonOptions(bool indented) => new()
    {
        WriteIndented = indented,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// Computes <c>Min / Mean / P50 / P95 / P99 / Max</c> using nearest-rank indexing without mutating input.
    /// Non-finite values (<c>NaN</c> / <c>Infinity</c>) are rejected.
    /// </summary>
    public static PercentileStats ComputePercentiles(IReadOnlyList<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int n = samples.Count;
        if (n == 0)
            return PercentileStats.Empty;

        var sorted = new double[n];
        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            double v = samples[i];
            if (!double.IsFinite(v))
                throw new ArgumentException($"样本包含非有限数值（索引 {i}）。", nameof(samples));
            sorted[i] = v;
            sum += v;
        }

        Array.Sort(sorted);
        return new PercentileStats(
            Count: n,
            Min: sorted[0],
            Mean: sum / n,
            P50: NearestRank(sorted, 0.50),
            P95: NearestRank(sorted, 0.95),
            P99: NearestRank(sorted, 0.99),
            Max: sorted[n - 1]);
    }

    public static PercentileStats ComputePercentiles(IEnumerable<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples is IReadOnlyList<double> list)
            return ComputePercentiles(list);
        return ComputePercentiles(samples.ToArray());
    }

    /// <summary>
    /// Evaluates strict dual-machine sign-off eligibility (00 §3, §7.3; 03 §3, §5; 06 P-07).
    /// Never allows claiming dual-machine pass when either Home (<c>RTX 5070 Ti</c>) or
    /// Office (<c>GT 730</c>) real-hardware evidence is missing, pending, failed, or software-rendered.
    /// </summary>
    public static DualMachineSignOffResult EvaluateDualMachineSignOff(
        MachineAcceptanceReport? homeReport,
        MachineAcceptanceReport? officeReport)
    {
        var blocks = new List<string>();

        bool homePassed = EvaluateSingleMachine(homeReport, isOffice: false, out string homeLabel, blocks);
        bool officePassed = EvaluateSingleMachine(officeReport, isOffice: true, out string officeLabel, blocks);

        bool eligible = homePassed && officePassed;
        string summary = eligible
            ? "双机（家用 RTX 5070 Ti + 公司 GT 730）真机验收均已通过，满足双机签收条件"
            : homePassed && officeLabel == OfficePendingRetestLabel
                ? $"仅家用机有通过证据，公司机{OfficePendingRetestLabel}；未达成双机签收（家用结果不替代公司签收）"
                : $"未达成双机签收（家用：{homeLabel}；公司：{officeLabel}）";

        return new DualMachineSignOffResult(
            DualMachineSignOffEligible: eligible,
            HomePassed: homePassed,
            OfficePassed: officePassed,
            HomeStatusLabel: homeLabel,
            OfficeStatusLabel: officeLabel,
            Summary: summary,
            BlockingReasons: blocks);
    }

    public static DualMachineSignOffResult EvaluateDualMachineSignOff(IEnumerable<MachineAcceptanceReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        MachineAcceptanceReport? home = null;
        MachineAcceptanceReport? office = null;
        foreach (var r in reports)
        {
            if (r.Role == MachineRole.Home) home = r;
            else if (r.Role == MachineRole.Office) office = r;
        }
        return EvaluateDualMachineSignOff(home, office);
    }

    /// <summary>
    /// Runs the fast reproducible deterministic endurance suite (default: 5 warmup + 50 measured rounds):
    /// 1) <see cref="NineTrackTimeline"/> 《一羽破晓》 312-frame / 2.92s impact digest consistency;
    /// 2) <see cref="MotionFsmInertializer"/> “坐下→起身→举牌→落手→坐回” zero-pop &amp; zero state-drift loop;
    /// 3) <see cref="StageQualityGovernor"/> overload downgrade → stable trial upgrade → emergency relief replay with bounded history;
    /// 4) Deterministic-timestamp cancel latency P95 across 50 rounds.
    /// </summary>
    public static DeterministicEnduranceReport RunDeterministicEnduranceSuite(
        int warmupRounds = 5,
        int measuredRounds = 50,
        int fps = 60,
        int audioSampleRateHz = 48_000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(warmupRounds);
        ArgumentOutOfRangeException.ThrowIfLessThan(measuredRounds, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(audioSampleRateHz, 1);

        var work = FtcsUpgradeMapper.CreateDawnUltimateWork();
        int expectedFrames = FtcsUpgradeMapper.ComputeFrameCount(work.DurationUs, fps);
        long impactUs = work.MarkersUs["impact"];

        // 1. Initialize persistent MotionFsmInertializer and settle from Idle -> SitDown before loop.
        var fsm = new MotionFsmInertializer(BasicMotionState.Idle);
        float maxInitPopRad = 0f;
        int initPops = 0;
        SettleInitialSeat(fsm, ref initPops, ref maxInitPopRad);

        // 2. Initialize persistent StageQualityGovernor with deterministic injected UTC clock.
        var simNow = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var govOpts = StageQualityGovernorOptions.Default;
        var governor = new StageQualityGovernor(
            StageQualityTier.Quality,
            userMaxTier: StageQualityTier.Ultra,
            isSoftwareRendering: false,
            utcNow: () => simNow,
            options: govOpts);

        // 3. Dedicated clock player + cancel FSM for cancel latency rounds.
        var cancelRng = new Random(DeterministicCancelSeed);
        var cancelPlayer = new NineTrackClockPlayer(work, "bench-cancel");
        var cancelFsm = new MotionFsmInertializer(BasicMotionState.Idle);

        // Measured accumulators
        string baselineDigest = string.Empty;
        int? baselineImpactFrame = null;
        int reportedFrameCount = expectedFrames;
        int timelineDigestMismatches = 0;
        int timelineDuplicateEvents = 0;
        var timelineDurationsMs = new double[measuredRounds];

        int motionRoundsCompleted = 0;
        int motionPopCount = initPops;
        int motionStateDriftCount = 0;
        float maxTransitionPopRad = maxInitPopRad;
        float maxFrameJointDeltaRad = 0f;
        float maxFrameRootDelta = 0f;
        float maxEndPoseDriftRad = 0f;
        MotionPose? baselineEndPose = null;

        int govDowngrades = 0;
        int govTrialUpgrades = 0;
        int govEmergencies = 0;
        int govMaxObservedHistory = 0;
        int govHistoryLeaks = 0;
        int govUnexpected = 0;

        var cancelLatenciesMs = new double[measuredRounds];
        bool allCancelledStoppedAudio = true;

        long memBefore = 0;
        int totalRounds = warmupRounds + measuredRounds;
        for (int r = 0; r < totalRounds; r++)
        {
            bool isMeasured = r >= warmupRounds;
            int measuredIdx = r - warmupRounds;

            if (r == warmupRounds)
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
                memBefore = GC.GetTotalMemory(false);
            }

            // (a) NineTrackTimeline deterministic digest
            long t0 = Stopwatch.GetTimestamp();
            var export = FtcsUpgradeMapper.VerifyOfflineExport(work, fps, audioSampleRateHz, "impact");
            long t1 = Stopwatch.GetTimestamp();
            double elapsedMs = (t1 - t0) * 1000.0 / Stopwatch.Frequency;

            if (isMeasured)
            {
                timelineDurationsMs[measuredIdx] = elapsedMs;
                reportedFrameCount = export.FrameCount;
                timelineDuplicateEvents += export.DuplicateEventCount;
                if (measuredIdx == 0)
                {
                    baselineDigest = export.FrameDigestSha256;
                    baselineImpactFrame = export.ImpactDispatchedFrame;
                }
                else if (!string.Equals(export.FrameDigestSha256, baselineDigest, StringComparison.Ordinal)
                    || export.ImpactDispatchedFrame != baselineImpactFrame
                    || export.FrameCount != expectedFrames)
                {
                    timelineDigestMismatches++;
                }
            }

            // (b) MotionFsmInertializer cycle: SitDown -> StandUp -> HoldSign -> LowerSign -> SitDown
            int roundPops = 0;
            int roundDrift = 0;
            float roundMaxTransPop = 0f;
            float roundMaxFrameJoint = 0f;
            float roundMaxFrameRoot = 0f;
            RunMotionSeatSignCycle(
                fsm,
                ref roundPops,
                ref roundDrift,
                ref roundMaxTransPop,
                ref roundMaxFrameJoint,
                ref roundMaxFrameRoot);

            if (isMeasured)
            {
                motionRoundsCompleted++;
                motionPopCount += roundPops;
                motionStateDriftCount += roundDrift;
                if (roundMaxTransPop > maxTransitionPopRad) maxTransitionPopRad = roundMaxTransPop;
                if (roundMaxFrameJoint > maxFrameJointDeltaRad) maxFrameJointDeltaRad = roundMaxFrameJoint;
                if (roundMaxFrameRoot > maxFrameRootDelta) maxFrameRootDelta = roundMaxFrameRoot;

                if (baselineEndPose is null)
                {
                    baselineEndPose = fsm.CurrentPose.Clone();
                }
                else
                {
                    float endJointDrift = MotionPose.MaxJointAngleDeltaRad(baselineEndPose, fsm.CurrentPose);
                    float endRootDrift = Vector3.Distance(baselineEndPose.RootPosition, fsm.CurrentPose.RootPosition);
                    float combinedDrift = MathF.Max(endJointDrift, endRootDrift);
                    if (combinedDrift > maxEndPoseDriftRad) maxEndPoseDriftRad = combinedDrift;
                    if (combinedDrift > EndPoseDriftLimitRad)
                        motionStateDriftCount++;
                }
            }

            // (c) StageQualityGovernor cycle: Overload Downgrade -> Stable TrialUpgrade -> EmergencyRelief -> Recover
            int rDown = 0, rUp = 0, rEmerg = 0, rUnexp = 0, rMaxHist = 0;
            RunGovernorEnduranceCycle(governor, ref simNow, govOpts.MaxHistoryEntries, ref rDown, ref rUp, ref rEmerg, ref rUnexp, ref rMaxHist);
            if (isMeasured)
            {
                govDowngrades += rDown;
                govTrialUpgrades += rUp;
                govEmergencies += rEmerg;
                govUnexpected += rUnexp;
                if (rMaxHist > govMaxObservedHistory) govMaxObservedHistory = rMaxHist;
                if (rMaxHist > govOpts.MaxHistoryEntries) govHistoryLeaks++;
            }

            // (d) Cancel latency at deterministic timestamp inside [0, DurationUs)
            long cancelAtUs = cancelRng.NextInt64(0, work.DurationUs);
            cancelPlayer.Restart($"bench-cancel-{r}");
            if (cancelAtUs > 0)
                cancelPlayer.Advance(cancelAtUs);
            cancelFsm.Request(BasicMotionState.DrawBlade, "bench_cancel_arm");
            cancelFsm.Update(1f / 60f);

            long c0 = Stopwatch.GetTimestamp();
            cancelPlayer.Cancel();
            cancelFsm.Cancel("bench_cancel_trigger");
            var cancelledSample = cancelPlayer.Sample();
            long c1 = Stopwatch.GetTimestamp();
            double cancelMs = (c1 - c0) * 1000.0 / Stopwatch.Frequency;

            if (isMeasured)
            {
                cancelLatenciesMs[measuredIdx] = cancelMs;
                if (!cancelPlayer.IsCancelled
                    || !cancelPlayer.Paused
                    || !cancelPlayer.StopAllAudioRequested
                    || !cancelledSample.AudioMuted
                    || cancelledSample.ActiveAudio.Count != 0)
                {
                    allCancelledStoppedAudio = false;
                }
            }
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        long memAfter = GC.GetTotalMemory(false);
        long memDelta = memAfter - memBefore;

        int finalGovHistory = governor.GetHistory().Count;
        if (finalGovHistory > govMaxObservedHistory) govMaxObservedHistory = finalGovHistory;
        if (finalGovHistory > govOpts.MaxHistoryEntries) govHistoryLeaks++;

        var timelineStats = ComputePercentiles(timelineDurationsMs);
        var cancelStats = ComputePercentiles(cancelLatenciesMs);

        var failures = new List<string>();
        if (reportedFrameCount != expectedFrames)
            failures.Add($"时间轴帧数不匹配：期望 {expectedFrames}，实际 {reportedFrameCount}");
        if (!baselineImpactFrame.HasValue)
            failures.Add("时间轴未触发 impact 命中事件");
        if (timelineDigestMismatches != 0)
            failures.Add($"时间轴摘要出现 {timelineDigestMismatches} 次不一致");
        if (timelineDuplicateEvents != 0)
            failures.Add($"时间轴出现 {timelineDuplicateEvents} 次重复事件派发");
        if (motionPopCount != 0)
            failures.Add(string.Format(CultureInfo.InvariantCulture, "动作状态机出现 {0} 次姿态突变（maxTransPop={1:E4} rad, maxFrameJ={2:F4} rad, maxFrameR={3:F4}）", motionPopCount, maxTransitionPopRad, maxFrameJointDeltaRad, maxFrameRootDelta));
        if (motionStateDriftCount != 0)
            failures.Add($"动作状态机出现 {motionStateDriftCount} 次状态/终态漂移");
        if (govHistoryLeaks != 0 || finalGovHistory > govOpts.MaxHistoryEntries)
            failures.Add($"质量控制器历史超出上限：{finalGovHistory} > {govOpts.MaxHistoryEntries}");
        if (govUnexpected != 0)
            failures.Add($"质量控制器出现 {govUnexpected} 次非预期决策");
        if (cancelStats.P95 > CancelLatencyP95TargetMs)
            failures.Add(string.Format(CultureInfo.InvariantCulture, "取消延迟 P95={0:F3} ms 超出 {1:F1} ms 目标", cancelStats.P95, CancelLatencyP95TargetMs));
        if (!allCancelledStoppedAudio)
            failures.Add("存在取消后未静音或未停音的样本");

        return new DeterministicEnduranceReport(
            WarmupRounds: warmupRounds,
            MeasuredRounds: measuredRounds,
            Fps: fps,
            AudioSampleRateHz: audioSampleRateHz,
            TimelineFrameCount: reportedFrameCount,
            TimelineDurationUs: work.DurationUs,
            TimelineImpactUs: impactUs,
            TimelineImpactDispatchedFrame: baselineImpactFrame,
            TimelineFrameDigestSha256: baselineDigest,
            TimelineDigestMismatches: timelineDigestMismatches,
            TimelineDuplicateEvents: timelineDuplicateEvents,
            TimelineRoundDurationMs: timelineStats,
            MotionRoundsCompleted: motionRoundsCompleted,
            MotionPopCount: motionPopCount,
            MotionStateDriftCount: motionStateDriftCount,
            MotionMaxTransitionPopRad: maxTransitionPopRad,
            MotionMaxFrameJointDeltaRad: maxFrameJointDeltaRad,
            MotionMaxFrameRootDelta: maxFrameRootDelta,
            MotionMaxEndPoseDriftRad: maxEndPoseDriftRad,
            GovernorDowngradeCount: govDowngrades,
            GovernorTrialUpgradeCount: govTrialUpgrades,
            GovernorEmergencyReliefCount: govEmergencies,
            GovernorHistoryCount: finalGovHistory,
            GovernorMaxObservedHistoryCount: govMaxObservedHistory,
            GovernorMaxHistoryEntries: govOpts.MaxHistoryEntries,
            GovernorHistoryLeakCount: govHistoryLeaks,
            GovernorUnexpectedDecisionCount: govUnexpected,
            CancelLatencyMs: cancelStats,
            CancelMeasurementOrigin: DefaultCancelMeasurementOrigin,
            AllCancelledStoppedAudio: allCancelledStoppedAudio,
            ManagedMemoryDeltaBytes: memDelta,
            EndurancePassed: failures.Count == 0,
            FailureReasons: failures);
    }

    public static string FormatMarkdownTableHeader()
    {
        string header = "| " + string.Join(" | ", MarkdownHeaderColumns) + " |";
        string sep = "|" + string.Concat(Enumerable.Repeat("---|", MarkdownHeaderColumns.Length));
        return header + "\n" + sep;
    }

    public static IReadOnlyList<string> GetMarkdownHeaderColumns() => MarkdownHeaderColumns;

    /// <summary>
    /// Formats a strictly 8-column Markdown acceptance row matching <c>03 §5</c>, escaping embedded pipes
    /// and collapsing newlines so column count is always exactly 8.
    /// </summary>
    public static string FormatMarkdownAcceptanceRow(AcceptanceTableRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        string[] cells =
        [
            EscapeMarkdownCell(row.VersionAndRound),
            EscapeMarkdownCell(row.GroupAndScene),
            EscapeMarkdownCell(row.InputHashAndEnvironment),
            EscapeMarkdownCell(row.VisibleFpsAndFrameInterval),
            EscapeMarkdownCell(row.PrivateWorkingSetAndPeakVram),
            EscapeMarkdownCell(row.FirstFrameAndCancelP95),
            EscapeMarkdownCell(row.ProofAndLogPath),
            EscapeMarkdownCell(row.ConclusionAndNextStep)
        ];
        return "| " + string.Join(" | ", cells) + " |";
    }

    public static AcceptanceTableRow BuildAcceptanceRow(
        string versionAndRound,
        string groupAndScene,
        MachineAcceptanceReport report,
        DualMachineSignOffResult? signOff = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        string fpsCol;
        if (report.Status is MachineVerificationStatus.PendingRetest or MachineVerificationStatus.NotRun)
        {
            fpsCol = "未测";
        }
        else
        {
            string fpsPart = report.AverageVisibleFps.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "平均 `{0:F2} FPS`", report.AverageVisibleFps.Value)
                : "可见 FPS 未采";
            string framePart = report.FrameIntervalMs is { HasSamples: true } fi
                ? string.Format(CultureInfo.InvariantCulture, "P95 `{0:F2} ms`、P99 `{1:F2} ms`", fi.P95, fi.P99)
                : "P95/P99 未采";
            fpsCol = $"{fpsPart}（{framePart}）";
        }

        string memCol;
        if (report.Status is MachineVerificationStatus.PendingRetest or MachineVerificationStatus.NotRun)
        {
            memCol = "未测";
        }
        else
        {
            string wsPart = report.PrivateWorkingSetP95MiB.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "`{0:F2} MiB`", report.PrivateWorkingSetP95MiB.Value)
                : "未采";
            string vramPart = report.PeakVramMiB.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "`{0:F2} MiB`", report.PeakVramMiB.Value)
                : "显存峰值未采";
            memCol = $"{wsPart} / {vramPart}";
        }

        string latencyCol;
        if (report.Status is MachineVerificationStatus.PendingRetest or MachineVerificationStatus.NotRun)
        {
            latencyCol = "未测";
        }
        else
        {
            string firstPart = report.ColdStartFirstFrameMs.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "`{0:F2} ms`", report.ColdStartFirstFrameMs.Value)
                : "未采";
            string cancelPart = report.CancelLatencyMs is { HasSamples: true } cl
                ? string.Format(CultureInfo.InvariantCulture, "取消 P95 `{0:F3} ms`", cl.P95)
                : "取消 P95 未采";
            latencyCol = $"{firstPart} / {cancelPart}";
        }

        string evidenceCol = string.IsNullOrWhiteSpace(report.EvidencePath)
            ? (report.Role == MachineRole.Office ? $"{OfficePendingRetestLabel}后补充" : "—")
            : report.EvidencePath;

        string statusLabel = report.Status switch
        {
            MachineVerificationStatus.PendingRetest when report.Role == MachineRole.Office => OfficePendingRetestLabel,
            MachineVerificationStatus.PendingRetest => "待补测",
            MachineVerificationStatus.NotRun => "未测",
            MachineVerificationStatus.Passed => $"{report.MachineLabel}通过",
            MachineVerificationStatus.SoftwareFallbackBlocked => "命中软渲染阻断",
            _ => $"{report.MachineLabel}失败"
        };

        var conclusionParts = new List<string> { statusLabel };
        if (report.TestCounts.Total > 0)
            conclusionParts.Add(report.TestCounts.FormatSummary());
        if (signOff is not null && !signOff.DualMachineSignOffEligible)
            conclusionParts.Add(signOff.Summary);
        if (!string.IsNullOrWhiteSpace(report.Notes))
            conclusionParts.Add(report.Notes.Trim());

        return new AcceptanceTableRow(
            VersionAndRound: versionAndRound,
            GroupAndScene: groupAndScene,
            InputHashAndEnvironment: string.IsNullOrWhiteSpace(report.EnvironmentSummary) ? report.GpuModel : report.EnvironmentSummary,
            VisibleFpsAndFrameInterval: fpsCol,
            PrivateWorkingSetAndPeakVram: memCol,
            FirstFrameAndCancelP95: latencyCol,
            ProofAndLogPath: evidenceCol,
            ConclusionAndNextStep: string.Join("；", conclusionParts));
    }

    public static string ToJsonSummary(AcceptanceBenchmarkReport report, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, indented ? JsonPrettyOpts : JsonCompactOpts);
    }

    public static string ToJsonSummary(DeterministicEnduranceReport endurance, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(endurance);
        return JsonSerializer.Serialize(endurance, indented ? JsonPrettyOpts : JsonCompactOpts);
    }

    private static bool EvaluateSingleMachine(
        MachineAcceptanceReport? report,
        bool isOffice,
        out string statusLabel,
        List<string> blocks)
    {
        string roleName = isOffice ? "公司机 GT 730" : "家用机 RTX 5070 Ti";
        if (report is null)
        {
            statusLabel = isOffice ? OfficePendingRetestLabel : "缺少家用机报告";
            blocks.Add(isOffice
                ? $"缺少{roleName}真机验收报告，{OfficePendingRetestLabel}；禁止仅凭家用机结果宣称双机达标"
                : $"缺少{roleName}真机验收报告；禁止宣称双机达标");
            return false;
        }

        if (report.Status == MachineVerificationStatus.PendingRetest || report.Status == MachineVerificationStatus.NotRun)
        {
            statusLabel = isOffice ? OfficePendingRetestLabel : "待补测";
            blocks.Add($"{roleName}当前状态为 {statusLabel}；未完成真机签收前禁止宣称双机达标");
            return false;
        }

        if (!report.IsRealHardwareEvidence)
        {
            statusLabel = "非真机样本（不可签收）";
            blocks.Add($"{roleName}报告为人工注入/模拟样本，不能替代真机验收（03 §3）");
            return false;
        }

        if (report.IsSoftwareRendering || report.Status == MachineVerificationStatus.SoftwareFallbackBlocked)
        {
            statusLabel = "软渲染回退（不可签收）";
            blocks.Add($"{roleName}命中软件渲染路径，禁止用软渲染样本代替硬件结果（03 §2）");
            return false;
        }

        if (report.Status != MachineVerificationStatus.Passed)
        {
            statusLabel = "未通过";
            blocks.Add($"{roleName}验收状态为失败");
            return false;
        }

        if (report.TestCounts.Failed > 0 || report.TestCounts.NotRun > 0)
        {
            statusLabel = $"存在失败或未执行项（{report.TestCounts.FormatSummary()}）";
            blocks.Add($"{roleName}测试计数存在失败或未执行项：{report.TestCounts.FormatSummary()}");
            return false;
        }

        statusLabel = "通过";
        return true;
    }

    private static void SettleInitialSeat(MotionFsmInertializer fsm, ref int popCount, ref float maxPopRad)
    {
        const float dt = 1f / 60f;
        var before = fsm.CurrentPose.Clone();
        fsm.Request(BasicMotionState.SitDown, "bench_init_sit");
        CheckInstantTransitionPop(before, fsm.CurrentPose, ref popCount, ref maxPopRad);

        for (int i = 0; i < 180; i++)
        {
            fsm.Update(dt);
            if (fsm.CurrentState == BasicMotionState.SitDown && fsm.IsSeated && fsm.ResidualOffsetMagnitude < 1e-3f)
                break;
        }
    }

    private static void RunMotionSeatSignCycle(
        MotionFsmInertializer fsm,
        ref int popCount,
        ref int driftCount,
        ref float maxTransPopRad,
        ref float maxFrameJointRad,
        ref float maxFrameRoot)
    {
        const float dt = 1f / 60f;
        if (fsm.CurrentState != BasicMotionState.SitDown || !fsm.IsSeated)
            driftCount++;

        bool sawStandUp = false;
        bool sawRaising = false;
        bool sawHolding = false;
        bool sawLowering = false;
        bool sawSitDown = false;

        void Observe()
        {
            if (fsm.CurrentState == BasicMotionState.StandUp) sawStandUp = true;
            else if (fsm.CurrentState == BasicMotionState.HoldSign && fsm.SignPhase == HoldSignPhase.Raising) sawRaising = true;
            else if (fsm.CurrentState == BasicMotionState.HoldSign && fsm.SignPhase == HoldSignPhase.Holding) sawHolding = true;
            else if (fsm.CurrentState == BasicMotionState.HoldSign && fsm.SignPhase == HoldSignPhase.Lowering) sawLowering = true;
            else if (fsm.CurrentState == BasicMotionState.SitDown) sawSitDown = true;
        }

        void Step(ref int pops, ref int drift, ref float maxJ, ref float maxR)
        {
            var prev = fsm.CurrentPose.Clone();
            var cur = fsm.Update(dt);
            Observe();
            if (!IsPoseFinite(cur))
            {
                drift++;
                return;
            }
            float jd = MotionPose.MaxJointAngleDeltaRad(prev, cur);
            float rd = Vector3.Distance(prev.RootPosition, cur.RootPosition);
            if (jd > maxJ) maxJ = jd;
            if (rd > maxR) maxR = rd;
            if (jd > FrameJointDeltaLimitRad || rd > FrameRootDeltaLimit)
                pops++;
        }

        // Seated -> Request HoldSign (bridges via StandUp -> HoldSign:Raising -> HoldSign:Holding)
        var beforeRaise = fsm.CurrentPose.Clone();
        fsm.Request(BasicMotionState.HoldSign, "bench_hold_sign");
        CheckInstantTransitionPop(beforeRaise, fsm.CurrentPose, ref popCount, ref maxTransPopRad);
        Observe();

        for (int i = 0; i < 240; i++)
        {
            Step(ref popCount, ref driftCount, ref maxFrameJointRad, ref maxFrameRoot);
            if (fsm.CurrentState == BasicMotionState.HoldSign && fsm.SignPhase == HoldSignPhase.Holding)
                break;
        }

        // Brief hold
        for (int i = 0; i < 12; i++)
            Step(ref popCount, ref driftCount, ref maxFrameJointRad, ref maxFrameRoot);

        // Lower sign -> return to SitDown
        var beforeLower = fsm.CurrentPose.Clone();
        fsm.LowerSign(BasicMotionState.SitDown, "bench_lower_to_sit");
        CheckInstantTransitionPop(beforeLower, fsm.CurrentPose, ref popCount, ref maxTransPopRad);
        Observe();

        for (int i = 0; i < 240; i++)
        {
            Step(ref popCount, ref driftCount, ref maxFrameJointRad, ref maxFrameRoot);
            if (fsm.CurrentState == BasicMotionState.SitDown
                && fsm.IsSeated
                && fsm.SignPhase == HoldSignPhase.None
                && fsm.PendingState is null
                && fsm.ResidualOffsetMagnitude < 1e-3f)
            {
                break;
            }
        }

        if (!sawStandUp || !sawRaising || !sawHolding || !sawLowering || !sawSitDown)
            driftCount++;
        if (fsm.CurrentState != BasicMotionState.SitDown
            || fsm.Posture != PostureKind.Sitting
            || fsm.SignPhase != HoldSignPhase.None
            || fsm.PendingState is not null
            || MathF.Abs(fsm.CurrentPose.SignRaise01) > EndResidualLimit
            || MathF.Abs(fsm.CurrentPose.SeatContact01 - 1f) > EndResidualLimit
            || fsm.ResidualOffsetMagnitude > EndResidualLimit
            || !IsPoseFinite(fsm.CurrentPose))
        {
            driftCount++;
        }
    }

    private static void CheckInstantTransitionPop(MotionPose before, MotionPose after, ref int popCount, ref float maxPopRad)
    {
        float jd = ComputePreciseMaxJointAngleDeltaRad(before, after);
        float rd = Vector3.Distance(before.RootPosition, after.RootPosition);
        if (jd > maxPopRad) maxPopRad = jd;
        if (!float.IsFinite(jd) || !float.IsFinite(rd) || jd > InstantTransitionPopLimitRad || rd > InstantTransitionRootPopLimit)
            popCount++;
    }

    private static float ComputePreciseMaxJointAngleDeltaRad(MotionPose a, MotionPose b)
    {
        // Use 2*atan2(||q_rel.xyz||, |q_rel.w|) via ToRotationVector to avoid float32 Acos(1-1ULP)=6.9e-4 rad loss.
        float max = 0f;
        for (int i = 0; i < MotionPose.BoneCount; i++)
        {
            var qa = CriticallyDampedSpring.NormalizeSafe(a.Joints[i]);
            var qb = CriticallyDampedSpring.NormalizeSafe(b.Joints[i]);
            var rel = qa * Quaternion.Conjugate(qb);
            float d = CriticallyDampedSpring.ToRotationVector(rel).Length();
            if (d > max) max = d;
        }
        return max;
    }

    private static bool IsPoseFinite(MotionPose pose)
    {
        if (!float.IsFinite(pose.RootPosition.X) || !float.IsFinite(pose.RootPosition.Y) || !float.IsFinite(pose.RootPosition.Z)
            || !float.IsFinite(pose.RootYawRad) || !float.IsFinite(pose.SignRaise01)
            || !float.IsFinite(pose.WeaponDrawn01) || !float.IsFinite(pose.SeatContact01))
        {
            return false;
        }
        for (int i = 0; i < MotionPose.BoneCount; i++)
        {
            var q = pose.Joints[i];
            if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
                return false;
        }
        return true;
    }

    private static void RunGovernorEnduranceCycle(
        StageQualityGovernor governor,
        ref DateTime simNow,
        int maxHistoryEntries,
        ref int downgrades,
        ref int trialUpgrades,
        ref int emergencies,
        ref int unexpected,
        ref int maxObservedHistory)
    {
        const ulong budget = 16UL << 30;
        const ulong vramNormal = 8UL << 30;   // 50%
        const ulong vramLow = 7UL << 30;      // 43.75% (< 70%)
        const ulong vramEmerg = (budget * 96UL / 100UL) + 1UL; // >= 95%
        var win = TimeSpan.FromSeconds(2);
        const string sig = "bench:1080p:60:dawn";

        StageGovernorDecision Eval(ref DateTime now, double cpuMs, double gpuMs, double presentMs, ulong vram)
        {
            now = now.AddSeconds(2);
            var sample = new StageGovernorSample(
                Bucket: StageWorkloadBucket.Fullscreen,
                TargetFps: 60.0,
                CpuFrameMsP95: cpuMs,
                GpuFrameMsP95: gpuMs,
                VramCurrentUsageBytes: vram,
                VramBudgetBytes: budget,
                IsVramAttributed: true,
                SampleObservedUtc: now,
                WindowDuration: win,
                PresentIntervalMsP95: presentMs,
                IsValid: true,
                ConfigSignature: sig,
                PresentTargetMet: presentMs <= (1000.0 / 60.0) * 1.25);
            return governor.EvaluateSample(in sample);
        }

        void TrackHistory(ref int maxH)
        {
            int count = governor.GetHistory().Count;
            if (count > maxH) maxH = count;
        }

        // Phase 1: 3 consecutive overload windows -> Downgrade (Quality -> Balanced)
        for (int i = 0; i < 3; i++)
        {
            var d = Eval(ref simNow, 10.0, 22.0, 24.0, vramNormal);
            if (i < 2 && d.Action != StageGovernorAction.None) unexpected++;
            if (i == 2)
            {
                if (d.Action == StageGovernorAction.Downgrade && d.CurrentTier == StageQualityTier.Balanced) downgrades++;
                else unexpected++;
            }
        }
        TrackHistory(ref maxObservedHistory);

        // Phase 2: 15 consecutive healthy windows (30s) -> TrialUpgrade (Balanced -> Quality)
        for (int i = 0; i < 15; i++)
        {
            var d = Eval(ref simNow, 8.0, 9.0, 16.6, vramLow);
            if (i < 14 && d.Action != StageGovernorAction.None) unexpected++;
            if (i == 14)
            {
                if (d.Action == StageGovernorAction.TrialUpgrade && d.CurrentTier == StageQualityTier.Quality) trialUpgrades++;
                else unexpected++;
            }
        }
        TrackHistory(ref maxObservedHistory);

        // Phase 3: VRAM >= 95% -> EmergencyRelief (Quality -> Balanced)
        var emerg = Eval(ref simNow, 8.0, 9.0, 16.6, vramEmerg);
        if (emerg.Action == StageGovernorAction.EmergencyRelief
            && emerg.ShouldReleaseTransientResources
            && emerg.ShouldStopLoading
            && emerg.CurrentTier == StageQualityTier.Balanced)
        {
            emergencies++;
        }
        else
        {
            unexpected++;
        }
        TrackHistory(ref maxObservedHistory);

        // Phase 4: 15 healthy windows (30s; cooldown 15s satisfied) -> TrialUpgrade back to Quality
        for (int i = 0; i < 15; i++)
        {
            var d = Eval(ref simNow, 8.0, 9.0, 16.6, vramLow);
            if (i < 14 && d.Action != StageGovernorAction.None) unexpected++;
            if (i == 14)
            {
                if (d.Action == StageGovernorAction.TrialUpgrade && d.CurrentTier == StageQualityTier.Quality) trialUpgrades++;
                else unexpected++;
            }
        }

        // Phase 5: 3 healthy verification windows to commit Quality as verified safe tier
        for (int i = 0; i < 3; i++)
        {
            var d = Eval(ref simNow, 8.0, 9.0, 16.6, vramLow);
            if (d.Action != StageGovernorAction.None) unexpected++;
        }
        TrackHistory(ref maxObservedHistory);

        if (governor.CurrentTier != StageQualityTier.Quality || governor.IsTrialUpgradeActive || maxObservedHistory > maxHistoryEntries)
            unexpected++;
    }

    private static double NearestRank(double[] sorted, double percentile01)
    {
        int n = sorted.Length;
        if (n == 0) return 0.0;
        if (percentile01 <= 0.0) return sorted[0];
        if (percentile01 >= 1.0) return sorted[n - 1];
        int rank = (int)Math.Ceiling(percentile01 * n);
        int idx = Math.Clamp(rank - 1, 0, n - 1);
        return sorted[idx];
    }

    private static string EscapeMarkdownCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "—";
        string cleaned = value
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Trim();
        return cleaned.Length == 0 ? "—" : cleaned;
    }
}
