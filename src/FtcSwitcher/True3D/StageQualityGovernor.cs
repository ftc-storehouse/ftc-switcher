using System.Globalization;

namespace FtcSwitcher.True3D;

internal enum StageWorkloadBucket
{
    Daily = 0,
    Interactive = 1,
    Fullscreen = 2
}

internal enum StageGovernorAction
{
    None = 0,
    Downgrade = 1,
    EmergencyRelief = 2,
    TrialUpgrade = 3,
    ClampedToUserMax = 4
}

internal sealed record StageQualityGovernorOptions
{
    public static StageQualityGovernorOptions Default { get; } = new();

    public ulong VramDowngradePercent { get; init; } = 85;
    public ulong VramEmergencyPercent { get; init; } = 95;
    public ulong VramUpgradeCeilingPercent { get; init; } = 70;
    public double OverloadBudgetFactor { get; init; } = 1.15;
    public double UpgradeBudgetFactor { get; init; } = 0.75;
    public double PresentBudgetFactor { get; init; } = 1.25;
    public int ConsecutiveOverloadWindowsRequired { get; init; } = 3;
    public TimeSpan MinOverloadWindowDuration { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan UpgradeStableDuration { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan UpgradeCooldown { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan SampleMaxAge { get; init; } = TimeSpan.FromSeconds(5);
    public int TrialVerificationWindows { get; init; } = 3;
    public TimeSpan S1IdleDelay { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan S2FrozenDelay { get; init; } = TimeSpan.FromSeconds(45);
    public TimeSpan S3AwayDelay { get; init; } = TimeSpan.FromMinutes(5);
    public int MaxHistoryEntries { get; init; } = 64;
}

internal readonly record struct StageGovernorSample(
    StageWorkloadBucket Bucket,
    double TargetFps,
    double CpuFrameMsP95,
    double GpuFrameMsP95,
    ulong VramCurrentUsageBytes,
    ulong VramBudgetBytes,
    bool IsVramAttributed,
    DateTime SampleObservedUtc,
    TimeSpan WindowDuration,
    double? PresentIntervalMsP95 = null,
    bool IsValid = true,
    string? ConfigSignature = null,
    bool PresentTargetMet = true,
    bool ResourceCreationFailed = false);

internal readonly record struct StageGovernorDecision(
    StageGovernorAction Action,
    StageQualityTier PreviousTier,
    StageQualityTier CurrentTier,
    bool ShouldReleaseTransientResources,
    bool ShouldStopLoading,
    bool AutoUpgradeBlocked,
    string? Reason,
    string? UpgradeBlockedReason = null,
    double? VramUsageRatio = null);

internal readonly record struct StageGovernorTransition(
    DateTime TimestampUtc,
    StageWorkloadBucket? Bucket,
    StageGovernorAction Action,
    StageQualityTier PreviousTier,
    StageQualityTier NewTier,
    string Reason,
    double? TargetFps = null,
    double? CpuFrameMsP95 = null,
    double? GpuFrameMsP95 = null,
    double? VramUsageRatio = null);

internal readonly record struct StageRunStateInput(
    bool HasRecentInteractionOrSkill = false,
    bool IsUserPaused = false,
    bool IsMeetingMode = false,
    bool IsSessionLocked = false,
    bool IsDeviceLost = false,
    bool IsAntiCheatActive = false,
    bool IsSpecifiedGameRunning = false,
    bool IsPinnedActive = false,
    DateTime? LastInteractionUtc = null);

internal readonly record struct StageRunStateDecision(
    StageRunState PreviousState,
    StageRunState CurrentState,
    bool Changed,
    bool ShouldHideTopMost,
    bool ShouldStopCapture,
    string? Reason);

/// <summary>
/// Pure, deterministic 5-tier x 4-state adaptive stage quality governor (00 §3.2-3.3, 03 §3).
/// Supports injectable clock and telemetry samples for offline replay without touching GPU APIs.
/// </summary>
internal sealed class StageQualityGovernor
{
    private const double Epsilon = 1e-9;

    private sealed class BucketState
    {
        public int ConsecutiveOverloadWindows;
        public int ConsecutivePresentDropWindows;
        public int ConsecutiveHealthyTrialWindows;
        public TimeSpan StableDuration;
        public string? LastConfigSignature;
        public bool HasSignature;

        public void Reset()
        {
            ConsecutiveOverloadWindows = 0;
            ConsecutivePresentDropWindows = 0;
            ConsecutiveHealthyTrialWindows = 0;
            StableDuration = TimeSpan.Zero;
        }
    }

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly StageQualityGovernorOptions _options;
    private readonly bool _isSoftwareRendering;
    private readonly Dictionary<StageWorkloadBucket, BucketState> _buckets = new()
    {
        [StageWorkloadBucket.Daily] = new BucketState(),
        [StageWorkloadBucket.Interactive] = new BucketState(),
        [StageWorkloadBucket.Fullscreen] = new BucketState()
    };
    private readonly List<StageGovernorTransition> _history = new();

    private StageQualityTier _currentTier;
    private StageQualityTier _lastVerifiedSafeTier;
    private StageQualityTier? _userMaxTier;
    private StageRunState _runState = StageRunState.S0Active;
    private bool _trialUpgradeActive;
    private StageQualityTier _preTrialTier;
    private DateTime? _lastUpgradeUtc;
    private DateTime _lastInteractionUtc;
    private string? _lastDowngradeReason;
    private string? _lastStateChangeReason;

    public StageQualityGovernor(
        StageQualityTier initialTier,
        StageQualityTier? userMaxTier = null,
        bool isSoftwareRendering = false,
        Func<DateTime>? utcNow = null,
        StageQualityGovernorOptions? options = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _options = options ?? StageQualityGovernorOptions.Default;
        _isSoftwareRendering = isSoftwareRendering;
        _userMaxTier = userMaxTier;

        var startTier = isSoftwareRendering ? StageQualityTier.Static : initialTier;
        if (userMaxTier.HasValue && startTier > userMaxTier.Value)
            startTier = userMaxTier.Value;

        _currentTier = startTier;
        _lastVerifiedSafeTier = startTier;
        _preTrialTier = startTier;
        _lastInteractionUtc = _utcNow();
    }

    public static StageQualityGovernor FromCalibration(
        LocalDeviceCalibration calibration,
        bool isSoftwareRendering = false,
        Func<DateTime>? utcNow = null,
        StageQualityGovernorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        var effectiveTier = calibration.CurrentTier;
        if (calibration.Backend == StageBackendKind.Static && calibration.UserMaxTier == StageQualityTier.Static)
            effectiveTier = StageQualityTier.Static;

        return new StageQualityGovernor(
            effectiveTier,
            calibration.UserMaxTier,
            isSoftwareRendering,
            utcNow,
            options);
    }

    public StageQualityTier CurrentTier
    {
        get { lock (_gate) return _currentTier; }
    }

    public StageQualityTier LastVerifiedSafeTier
    {
        get { lock (_gate) return _lastVerifiedSafeTier; }
    }

    public bool IsTrialUpgradeActive
    {
        get { lock (_gate) return _trialUpgradeActive; }
    }

    public StageQualityTier? UserMaxTier
    {
        get { lock (_gate) return _userMaxTier; }
    }

    public StageQualityTier EffectiveMaxTier
    {
        get { lock (_gate) return GetEffectiveMaxTierLocked(); }
    }

    public StageRunState RunState
    {
        get { lock (_gate) return _runState; }
    }

    public string? LastDowngradeReason
    {
        get { lock (_gate) return _lastDowngradeReason; }
    }

    public string? LastStateChangeReason
    {
        get { lock (_gate) return _lastStateChangeReason; }
    }

    public bool IsSoftwareRendering => _isSoftwareRendering;

    public IReadOnlyList<StageGovernorTransition> GetHistory()
    {
        lock (_gate)
            return _history.ToArray();
    }

    public StageGovernorDecision SetUserMaxTier(StageQualityTier? maxTier)
    {
        lock (_gate)
        {
            var now = _utcNow();
            _userMaxTier = maxTier;
            var prev = _currentTier;
            var effectiveMax = GetEffectiveMaxTierLocked();
            if (_currentTier > effectiveMax)
            {
                _currentTier = effectiveMax;
                _trialUpgradeActive = false;
                if (_lastVerifiedSafeTier > effectiveMax)
                    _lastVerifiedSafeTier = effectiveMax;
                if (_preTrialTier > effectiveMax)
                    _preTrialTier = effectiveMax;
                ResetAllBucketsLocked();
                var reason = $"手动画质上限调整为{FormatTierName(effectiveMax)}，已下调至目标档位";
                _lastDowngradeReason = reason;
                RecordTransitionLocked(new StageGovernorTransition(
                    now, null, StageGovernorAction.ClampedToUserMax, prev, _currentTier, reason));
                return new StageGovernorDecision(
                    StageGovernorAction.ClampedToUserMax, prev, _currentTier,
                    ShouldReleaseTransientResources: false,
                    ShouldStopLoading: false,
                    AutoUpgradeBlocked: _currentTier >= effectiveMax,
                    Reason: reason);
            }

            return new StageGovernorDecision(
                StageGovernorAction.None, prev, _currentTier,
                ShouldReleaseTransientResources: false,
                ShouldStopLoading: false,
                AutoUpgradeBlocked: _currentTier >= effectiveMax,
                Reason: null);
        }
    }

    public void RecordInteraction()
    {
        lock (_gate)
        {
            var now = _utcNow();
            _lastInteractionUtc = now;
            if (_runState != StageRunState.S0Active)
            {
                _runState = StageRunState.S0Active;
                _lastStateChangeReason = "收到用户交互，恢复活跃状态 S0";
            }
        }
    }

    public void InvalidateBucket(StageWorkloadBucket bucket)
    {
        lock (_gate)
        {
            if (_buckets.TryGetValue(bucket, out var state))
                state.Reset();
        }
    }

    public void ResetForDeviceChange(StageQualityTier? newInitialTier = null, string? reason = null)
    {
        lock (_gate)
        {
            ResetAllBucketsLocked();
            _trialUpgradeActive = false;
            _lastUpgradeUtc = null;

            if (newInitialTier.HasValue)
            {
                var prev = _currentTier;
                var target = _isSoftwareRendering ? StageQualityTier.Static : newInitialTier.Value;
                var effectiveMax = GetEffectiveMaxTierLocked();
                if (target > effectiveMax)
                    target = effectiveMax;

                _currentTier = target;
                _lastVerifiedSafeTier = target;
                _preTrialTier = target;

                if (prev != target)
                {
                    var text = string.IsNullOrWhiteSpace(reason) ? "显示或图形设备变更，重置校准档位" : reason.Trim();
                    if (target < prev)
                        _lastDowngradeReason = text;
                    RecordTransitionLocked(new StageGovernorTransition(
                        _utcNow(), null,
                        target < prev ? StageGovernorAction.Downgrade : StageGovernorAction.None,
                        prev, target, text));
                }
            }
        }
    }

    public StageGovernorDecision EvaluateSample(in StageGovernorSample sample)
    {
        lock (_gate)
        {
            var now = _utcNow();
            var prev = _currentTier;
            var effectiveMax = GetEffectiveMaxTierLocked();

            if (_currentTier > effectiveMax)
            {
                var clamped = SetUserMaxTierLocked(effectiveMax, now, sample.Bucket);
                prev = clamped.CurrentTier;
            }

            if (!_buckets.TryGetValue(sample.Bucket, out var bucketState))
            {
                bucketState = new BucketState();
                _buckets[sample.Bucket] = bucketState;
            }

            if (!bucketState.HasSignature
                || !string.Equals(bucketState.LastConfigSignature, sample.ConfigSignature, StringComparison.Ordinal))
            {
                bucketState.Reset();
                bucketState.LastConfigSignature = sample.ConfigSignature;
                bucketState.HasSignature = true;
            }

            bool isStale = sample.SampleObservedUtc == default
                || (now - sample.SampleObservedUtc) > _options.SampleMaxAge;
            bool hasValidFps = sample.TargetFps > 0 && double.IsFinite(sample.TargetFps);
            bool hasValidFrameTimes = double.IsFinite(sample.CpuFrameMsP95)
                && sample.CpuFrameMsP95 >= 0
                && double.IsFinite(sample.GpuFrameMsP95)
                && sample.GpuFrameMsP95 >= 0;
            bool hasValidVram = sample.IsValid
                && !isStale
                && sample.IsVramAttributed
                && sample.VramBudgetBytes > 0;
            double? vramRatio = hasValidVram
                ? (double)sample.VramCurrentUsageBytes / sample.VramBudgetBytes
                : null;

            // Resource creation failure can ALWAYS downgrade, even when budget/sample data is missing or stale.
            if (sample.ResourceCreationFailed)
            {
                return ApplyDowngradeLocked(
                    now, sample, prev, StageGovernorAction.Downgrade,
                    shouldRelease: true, shouldStopLoading: true,
                    reason: $"{FormatBucketName(sample.Bucket)}资源创建失败，降级一档",
                    vramRatio: vramRatio);
            }

            // 1. VRAM emergency relief (>= 95%) takes immediate precedence over normal downgrade.
            if (hasValidVram && IsRatioAtLeastPercent(sample.VramCurrentUsageBytes, sample.VramBudgetBytes, _options.VramEmergencyPercent))
            {
                var pct = (vramRatio!.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture);
                return ApplyDowngradeLocked(
                    now, sample, prev, StageGovernorAction.EmergencyRelief,
                    shouldRelease: true, shouldStopLoading: true,
                    reason: $"显存占用达 {pct}%（≥{_options.VramEmergencyPercent}%），触发紧急减负并释放高开销临时资源",
                    vramRatio: vramRatio,
                    revertToVerifiedIfLower: true);
            }

            // 2. VRAM pressure (>= 85%) downgrades one tier immediately.
            if (hasValidVram && IsRatioAtLeastPercent(sample.VramCurrentUsageBytes, sample.VramBudgetBytes, _options.VramDowngradePercent))
            {
                var pct = (vramRatio!.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture);
                return ApplyDowngradeLocked(
                    now, sample, prev, StageGovernorAction.Downgrade,
                    shouldRelease: false, shouldStopLoading: false,
                    reason: $"显存占用达 {pct}%（≥{_options.VramDowngradePercent}%），因显存压力调低一档",
                    vramRatio: vramRatio);
            }

            // Stale, invalid, or non-comparable samples never advance overload streaks or permit auto-upgrade.
            if (!sample.IsValid || isStale || !hasValidFps || !hasValidFrameTimes || sample.WindowDuration < TimeSpan.Zero)
            {
                bucketState.StableDuration = TimeSpan.Zero;
                bucketState.ConsecutiveOverloadWindows = 0;
                bucketState.ConsecutivePresentDropWindows = 0;
                bucketState.ConsecutiveHealthyTrialWindows = 0;
                var blockReason = !sample.IsValid || sample.WindowDuration < TimeSpan.Zero ? "样本无效或不可比，禁止自动升档"
                    : isStale ? "性能样本已过期，禁止自动升档"
                    : "帧预算或耗时数据缺失，禁止自动升档";
                return new StageGovernorDecision(
                    StageGovernorAction.None, prev, _currentTier,
                    ShouldReleaseTransientResources: false,
                    ShouldStopLoading: false,
                    AutoUpgradeBlocked: true,
                    Reason: null,
                    UpgradeBlockedReason: blockReason,
                    VramUsageRatio: vramRatio);
            }

            double budgetMs = 1000.0 / sample.TargetFps;
            // Tighter of CPU and GPU (never sum, never count vsync wait as GPU work).
            bool cpuTighter = sample.CpuFrameMsP95 >= sample.GpuFrameMsP95;
            double tighterMs = cpuTighter ? sample.CpuFrameMsP95 : sample.GpuFrameMsP95;
            bool isFullOverloadWindow = sample.WindowDuration >= _options.MinOverloadWindowDuration;
            bool isOverloaded = tighterMs > budgetMs * _options.OverloadBudgetFactor + Epsilon;
            bool presentMet = sample.PresentTargetMet
                && (!sample.PresentIntervalMsP95.HasValue
                    || (double.IsFinite(sample.PresentIntervalMsP95.Value)
                        && sample.PresentIntervalMsP95.Value <= budgetMs * _options.PresentBudgetFactor + Epsilon));

            if (isOverloaded)
            {
                bucketState.StableDuration = TimeSpan.Zero;
                bucketState.ConsecutiveHealthyTrialWindows = 0;

                if (isFullOverloadWindow)
                {
                    bucketState.ConsecutiveOverloadWindows++;
                    if (bucketState.ConsecutiveOverloadWindows >= _options.ConsecutiveOverloadWindowsRequired)
                    {
                        string bottleneck = cpuTighter ? "CPU" : "GPU";
                        string reason = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}场景连续 {1} 个有效窗口 {2} P95 达 {3:F1} ms（超出 1.15B={4:F1} ms），调低一档",
                            FormatBucketName(sample.Bucket),
                            bucketState.ConsecutiveOverloadWindows,
                            bottleneck,
                            tighterMs,
                            budgetMs * _options.OverloadBudgetFactor);
                        return ApplyDowngradeLocked(
                            now, sample, prev, StageGovernorAction.Downgrade,
                            shouldRelease: false, shouldStopLoading: false,
                            reason: reason,
                            vramRatio: vramRatio);
                    }
                }

                return new StageGovernorDecision(
                    StageGovernorAction.None, prev, _currentTier,
                    ShouldReleaseTransientResources: false,
                    ShouldStopLoading: false,
                    AutoUpgradeBlocked: true,
                    Reason: null,
                    UpgradeBlockedReason: "当前窗口耗时超出 1.15B，暂不升档",
                    VramUsageRatio: vramRatio);
            }

            // Not overloaded in this valid sample.
            if (isFullOverloadWindow)
            {
                bucketState.ConsecutiveOverloadWindows = 0;
                if (_trialUpgradeActive)
                {
                    if (presentMet && hasValidVram)
                    {
                        bucketState.ConsecutivePresentDropWindows = 0;
                        bucketState.ConsecutiveHealthyTrialWindows++;
                        if (bucketState.ConsecutiveHealthyTrialWindows >= _options.TrialVerificationWindows)
                        {
                            _trialUpgradeActive = false;
                            _lastVerifiedSafeTier = _currentTier;
                        }
                    }
                    else
                    {
                        bucketState.ConsecutiveHealthyTrialWindows = 0;
                        if (!presentMet)
                        {
                            bucketState.ConsecutivePresentDropWindows++;
                            if (bucketState.ConsecutivePresentDropWindows >= _options.ConsecutiveOverloadWindowsRequired)
                            {
                                return ApplyDowngradeLocked(
                                    now, sample, prev, StageGovernorAction.Downgrade,
                                    shouldRelease: false, shouldStopLoading: false,
                                    reason: $"{FormatBucketName(sample.Bucket)}场景可见呈现连续 {bucketState.ConsecutivePresentDropWindows} 个有效窗口未达标",
                                    vramRatio: vramRatio);
                            }
                        }
                    }
                }
                else if (presentMet)
                {
                    bucketState.ConsecutivePresentDropWindows = 0;
                }
            }

            // 3. Evaluate auto-upgrade eligibility.
            string? upgradeBlock = null;

            if (_isSoftwareRendering)
            {
                upgradeBlock = "当前为软件渲染路径，禁止自动升档";
                bucketState.StableDuration = TimeSpan.Zero;
            }
            else if (!hasValidVram)
            {
                upgradeBlock = sample.VramBudgetBytes == 0
                    ? "显存预算为 0，禁止自动升档"
                    : "显存预算无法明确归属，禁止自动升档";
                bucketState.StableDuration = TimeSpan.Zero;
            }
            else if (!IsRatioStrictlyBelowPercent(sample.VramCurrentUsageBytes, sample.VramBudgetBytes, _options.VramUpgradeCeilingPercent))
            {
                upgradeBlock = $"显存占用未低于 {_options.VramUpgradeCeilingPercent}%，禁止自动升档";
                bucketState.StableDuration = TimeSpan.Zero;
            }
            else if (!presentMet)
            {
                upgradeBlock = "可见呈现间隔未达标，禁止盲升";
                bucketState.StableDuration = TimeSpan.Zero;
            }
            else if (sample.CpuFrameMsP95 > budgetMs * _options.UpgradeBudgetFactor + Epsilon
                     || sample.GpuFrameMsP95 > budgetMs * _options.UpgradeBudgetFactor + Epsilon)
            {
                upgradeBlock = "CPU/GPU 耗时余量不足（需均 ≤0.75B）";
                bucketState.StableDuration = TimeSpan.Zero;
            }
            else
            {
                if (sample.WindowDuration > TimeSpan.Zero)
                {
                    bucketState.StableDuration += sample.WindowDuration;
                    if (bucketState.StableDuration > _options.UpgradeStableDuration)
                        bucketState.StableDuration = _options.UpgradeStableDuration;
                }

                if (bucketState.StableDuration >= _options.UpgradeStableDuration)
                {
                    if (_trialUpgradeActive)
                    {
                        _trialUpgradeActive = false;
                        _lastVerifiedSafeTier = _currentTier;
                    }

                    if (_currentTier >= effectiveMax)
                    {
                        upgradeBlock = $"已达画质上限（{FormatTierName(effectiveMax)}）";
                    }
                    else if (_lastUpgradeUtc.HasValue && (now - _lastUpgradeUtc.Value) < _options.UpgradeCooldown)
                    {
                        upgradeBlock = $"升档冷却中（需间隔 {(int)_options.UpgradeCooldown.TotalSeconds} 秒）";
                    }
                    else
                    {
                        _preTrialTier = _currentTier;
                        _lastVerifiedSafeTier = _currentTier;
                        _trialUpgradeActive = true;
                        _currentTier = (StageQualityTier)((int)_currentTier + 1);
                        _lastUpgradeUtc = now;
                        ResetAllBucketsLocked();
                        string reason = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}场景连续有效稳定 {1:F0} 秒且显存 <{2}%，试升一级至{3}",
                            FormatBucketName(sample.Bucket),
                            _options.UpgradeStableDuration.TotalSeconds,
                            _options.VramUpgradeCeilingPercent,
                            FormatTierName(_currentTier));
                        RecordTransitionLocked(new StageGovernorTransition(
                            now, sample.Bucket, StageGovernorAction.TrialUpgrade, prev, _currentTier, reason,
                            sample.TargetFps, sample.CpuFrameMsP95, sample.GpuFrameMsP95, vramRatio));
                        return new StageGovernorDecision(
                            StageGovernorAction.TrialUpgrade, prev, _currentTier,
                            ShouldReleaseTransientResources: false,
                            ShouldStopLoading: false,
                            AutoUpgradeBlocked: false,
                            Reason: reason,
                            VramUsageRatio: vramRatio);
                    }
                }
            }

            return new StageGovernorDecision(
                StageGovernorAction.None, prev, _currentTier,
                ShouldReleaseTransientResources: false,
                ShouldStopLoading: false,
                AutoUpgradeBlocked: upgradeBlock is not null,
                Reason: null,
                UpgradeBlockedReason: upgradeBlock,
                VramUsageRatio: vramRatio);
        }
    }

    public StageRunStateDecision EvaluateRunState(in StageRunStateInput input)
    {
        lock (_gate)
        {
            var now = _utcNow();
            var prev = _runState;
            StageRunState next;
            string? reason = null;
            bool hideTopMost = false;
            bool stopCapture = false;

            if (input.IsUserPaused)
            {
                next = StageRunState.S3Hibernated;
                reason = "用户主动暂停伴侣，立即进入 S3 休眠";
                hideTopMost = true;
                stopCapture = true;
            }
            else if (input.IsMeetingMode)
            {
                next = StageRunState.S3Hibernated;
                reason = "会议/演示隐藏模式开启，立即进入 S3 休眠";
                hideTopMost = true;
                stopCapture = true;
            }
            else if (input.IsSessionLocked)
            {
                next = StageRunState.S3Hibernated;
                reason = "系统已锁屏，立即进入 S3 休眠";
                hideTopMost = true;
                stopCapture = true;
            }
            else if (input.IsDeviceLost)
            {
                next = StageRunState.S3Hibernated;
                reason = "图形设备失效，立即进入 S3 休眠";
                hideTopMost = true;
                stopCapture = true;
            }
            else if (input.IsAntiCheatActive)
            {
                next = StageRunState.S3Hibernated;
                reason = "检测到反作弊进程，立即进入 S3 休眠并隐藏全部置顶窗口";
                hideTopMost = true;
                stopCapture = true;
            }
            else if (input.IsSpecifiedGameRunning)
            {
                next = StageRunState.S3Hibernated;
                reason = "检测到指定游戏运行，立即进入 S3 休眠";
                hideTopMost = true;
                stopCapture = true;
            }
            else if (input.HasRecentInteractionOrSkill)
            {
                _lastInteractionUtc = now;
                next = StageRunState.S0Active;
                if (prev != next)
                    reason = "检测到交互或演出，切换至 S0 活跃";
            }
            else
            {
                var referenceUtc = input.LastInteractionUtc ?? _lastInteractionUtc;
                var idle = now > referenceUtc ? now - referenceUtc : TimeSpan.Zero;

                if (input.IsPinnedActive)
                {
                    next = StageRunState.S0Active;
                    if (prev != next)
                        reason = "手动固定活跃，维持 S0";
                }
                else if (idle >= _options.S3AwayDelay)
                {
                    next = StageRunState.S3Hibernated;
                    hideTopMost = true;
                    stopCapture = true;
                    if (prev != next)
                        reason = $"连续离开满 {(int)_options.S3AwayDelay.TotalMinutes} 分钟，进入 S3 休眠";
                }
                else if (idle >= _options.S2FrozenDelay)
                {
                    next = StageRunState.S2Frozen;
                    stopCapture = true;
                    if (prev != next)
                        reason = $"持续专注满 {(int)_options.S2FrozenDelay.TotalSeconds} 秒，进入 S2 静帧";
                }
                else if (idle >= _options.S1IdleDelay)
                {
                    next = StageRunState.S1Idle;
                    if (prev != next)
                        reason = $"无互动满 {(int)_options.S1IdleDelay.TotalSeconds} 秒，进入 S1 低频陪伴";
                }
                else
                {
                    next = StageRunState.S0Active;
                    if (prev != next)
                        reason = "恢复 S0 活跃";
                }
            }

            _runState = next;
            if (reason is not null && (prev != next || next == StageRunState.S3Hibernated))
                _lastStateChangeReason = reason;

            return new StageRunStateDecision(
                PreviousState: prev,
                CurrentState: next,
                Changed: prev != next,
                ShouldHideTopMost: hideTopMost,
                ShouldStopCapture: stopCapture,
                Reason: reason);
        }
    }

    public LocalDeviceCalibration ToUpdatedCalibration(LocalDeviceCalibration baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        lock (_gate)
        {
            return baseline with
            {
                CurrentTier = _currentTier,
                UserMaxTier = _userMaxTier,
                LastDowngradeReason = _lastDowngradeReason,
                UpdatedUtc = _utcNow()
            };
        }
    }

    public string FormatStatusSummary()
    {
        lock (_gate)
        {
            string mode = _userMaxTier == StageQualityTier.Static ? "静态优先" : "自动";
            string tier = FormatTierName(_currentTier);
            if (!string.IsNullOrWhiteSpace(_lastDowngradeReason))
                return $"{mode} · {tier} / 上次{_lastDowngradeReason} / 下次在空闲时复测";
            return $"{mode} · {tier}";
        }
    }

    public static string FormatTierName(StageQualityTier tier) => tier switch
    {
        StageQualityTier.Static => "静态",
        StageQualityTier.PowerSaver => "节能",
        StageQualityTier.Balanced => "均衡",
        StageQualityTier.Quality => "画质",
        StageQualityTier.Ultra => "旗舰",
        _ => tier.ToString()
    };

    public static string FormatBucketName(StageWorkloadBucket bucket) => bucket switch
    {
        StageWorkloadBucket.Daily => "日常",
        StageWorkloadBucket.Interactive => "互动",
        StageWorkloadBucket.Fullscreen => "全屏",
        _ => bucket.ToString()
    };

    private StageGovernorDecision ApplyDowngradeLocked(
        DateTime now,
        in StageGovernorSample sample,
        StageQualityTier prev,
        StageGovernorAction action,
        bool shouldRelease,
        bool shouldStopLoading,
        string reason,
        double? vramRatio,
        bool revertToVerifiedIfLower = false)
    {
        StageQualityTier target;
        if (_trialUpgradeActive)
        {
            target = _preTrialTier < prev ? _preTrialTier : StepDown(prev);
            _trialUpgradeActive = false;
            reason = $"试升{FormatTierName(prev)}未通过：{reason}，回退至{FormatTierName(target)}";
        }
        else if (revertToVerifiedIfLower && _lastVerifiedSafeTier < StepDown(prev))
        {
            target = _lastVerifiedSafeTier;
        }
        else
        {
            target = StepDown(prev);
        }

        _currentTier = target;
        if (_lastVerifiedSafeTier > target)
            _lastVerifiedSafeTier = target;
        if (_preTrialTier > target)
            _preTrialTier = target;

        ResetAllBucketsLocked();
        _lastDowngradeReason = reason;

        if (prev != target || action == StageGovernorAction.EmergencyRelief)
        {
            RecordTransitionLocked(new StageGovernorTransition(
                now, sample.Bucket, action, prev, target, reason,
                sample.TargetFps > 0 && double.IsFinite(sample.TargetFps) ? sample.TargetFps : null,
                double.IsFinite(sample.CpuFrameMsP95) ? sample.CpuFrameMsP95 : null,
                double.IsFinite(sample.GpuFrameMsP95) ? sample.GpuFrameMsP95 : null,
                vramRatio));
        }

        return new StageGovernorDecision(
            Action: action,
            PreviousTier: prev,
            CurrentTier: target,
            ShouldReleaseTransientResources: shouldRelease,
            ShouldStopLoading: shouldStopLoading,
            AutoUpgradeBlocked: true,
            Reason: reason,
            VramUsageRatio: vramRatio);
    }

    private StageGovernorDecision SetUserMaxTierLocked(StageQualityTier effectiveMax, DateTime now, StageWorkloadBucket bucket)
    {
        var prev = _currentTier;
        _currentTier = effectiveMax;
        _trialUpgradeActive = false;
        if (_lastVerifiedSafeTier > effectiveMax)
            _lastVerifiedSafeTier = effectiveMax;
        if (_preTrialTier > effectiveMax)
            _preTrialTier = effectiveMax;
        ResetAllBucketsLocked();
        var reason = $"手动画质上限为{FormatTierName(effectiveMax)}，已下调至上限档位";
        _lastDowngradeReason = reason;
        RecordTransitionLocked(new StageGovernorTransition(
            now, bucket, StageGovernorAction.ClampedToUserMax, prev, _currentTier, reason));
        return new StageGovernorDecision(
            StageGovernorAction.ClampedToUserMax, prev, _currentTier,
            false, false, true, reason);
    }

    private StageQualityTier GetEffectiveMaxTierLocked()
    {
        if (_isSoftwareRendering)
            return StageQualityTier.Static;
        return _userMaxTier ?? StageQualityTier.Ultra;
    }

    private void ResetAllBucketsLocked()
    {
        foreach (var state in _buckets.Values)
            state.Reset();
    }

    private void RecordTransitionLocked(StageGovernorTransition transition)
    {
        _history.Add(transition);
        int cap = Math.Max(1, _options.MaxHistoryEntries);
        while (_history.Count > cap)
            _history.RemoveAt(0);
    }

    private static StageQualityTier StepDown(StageQualityTier tier) =>
        tier > StageQualityTier.Static ? (StageQualityTier)((int)tier - 1) : StageQualityTier.Static;

    private static bool IsRatioAtLeastPercent(ulong usage, ulong budget, ulong percent) =>
        budget > 0 && (UInt128)usage * 100 >= (UInt128)budget * percent;

    private static bool IsRatioStrictlyBelowPercent(ulong usage, ulong budget, ulong percent) =>
        budget > 0 && (UInt128)usage * 100 < (UInt128)budget * percent;
}
