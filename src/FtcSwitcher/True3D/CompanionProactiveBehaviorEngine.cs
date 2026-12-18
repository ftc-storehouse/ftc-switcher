namespace FtcSwitcher.True3D;

internal enum ProactiveDecisionStage
{
    UserAndPrivacyConstraint = 1,
    TaskPriority = 2,
    PhysicalReachability = 3,
    UtilityAndRepetition = 4,
    HysteresisHold = 5
}

internal enum CompanionBehaviorAction
{
    SuppressHidden = 0,
    HoldSignApproval = 1,
    TaskFailedAlert = 2,
    GentleNodSuccess = 3,
    QuietObserve = 4,
    IdleRest = 5,
    SitOnEdge = 6,
    EdgeWalkPatrol = 7,
    CuriousPeek = 8,
    GentleStretch = 9,
    WarmWaveGreeting = 10,
    RhythmTapMicroFeedback = 11,
    SoftVoiceChime = 12
}

internal enum CompanionInteractionKind
{
    GentlePet = 0,
    UserWave = 1,
    ManualSkillTrigger = 2,
    UserInitiatedDialogue = 3
}

internal enum RhythmPawSide
{
    None = 0,
    Left = 1,
    Right = 2,
    Both = 3
}

internal enum RhythmPrivacyPauseCategory
{
    None = 0,
    Disabled = 1,
    Password = 2,
    Payment = 3,
    Privacy = 4,
    AntiCheat = 5,
    Meeting = 6
}

/// <summary>
/// Strictly three resettable slow variables per 00 §5.2 (Activity, Affinity, Curiosity).
/// Never penalized by offline/busy durations and never scaled by token consumption.
/// </summary>
internal readonly record struct CompanionSlowVariables(
    double Activity,
    double Affinity,
    double Curiosity)
{
    public static CompanionSlowVariables Default => new(0.50, 0.50, 0.50);

    public CompanionSlowVariables Clamped() => new(
        Math.Clamp(double.IsFinite(Activity) ? Activity : 0.50, 0.0, 1.0),
        Math.Clamp(double.IsFinite(Affinity) ? Affinity : 0.50, 0.0, 1.0),
        Math.Clamp(double.IsFinite(Curiosity) ? Curiosity : 0.50, 0.0, 1.0));
}

/// <summary>
/// Honest cloud-call accounting (00 §5.2): records actual cloud calls strictly against
/// user-initiated requests without diluting the denominator with mouse moves or local reflexes.
/// </summary>
internal readonly record struct CloudCallAccountingSnapshot(
    long UserInitiatedRequests,
    long ActualCloudCalls,
    long LocalHandledUserRequests,
    long LocalReflexTicks,
    double CloudCallRatioOnUserRequests);

internal readonly record struct RhythmPrivacyStatus(
    bool IsPaused,
    RhythmPrivacyPauseCategory Category);

/// <summary>
/// Aggregate-only Bongo-style rhythm snapshot. Contains ZERO key codes, text, or window titles.
/// </summary>
internal readonly record struct RhythmFeedbackSnapshot(
    bool IsEnabled,
    bool IsActive,
    bool IsPausedForPrivacy,
    RhythmPrivacyPauseCategory PauseCategory,
    int RecentWindowTapCount,
    double BeatsPerSecond,
    RhythmPawSide ActivePaw,
    double BounceIntensity);

/// <summary>
/// Optional Bongo-style keypress/click rhythm micro-feedback aggregator (06 P-04).
/// Accepts ONLY keycode-free aggregate tap counts (never stores key codes, characters, or text)
/// and automatically pauses + flushes its sliding window whenever foreground context hits
/// password managers, payment flows, privacy windows, meeting mode, or anti-cheat.
/// </summary>
internal sealed class RhythmMicroFeedbackAggregator
{
    private readonly record struct RhythmSample(DateTime TimestampUtc, int KeyCount, int ClickCount);

    private static readonly string[] PasswordProcessTokens =
    [
        "1password", "bitwarden", "keepass", "keepassxc", "lastpass", "dashlane",
        "enpass", "nordpass", "roboform", "protonpass", "authy", "yubico",
        "credentialuibroker", "keychain", "vaultwarden"
    ];

    private static readonly string[] PasswordTitleTokens =
    [
        "1password", "bitwarden", "keepass", "lastpass", "dashlane", "proton pass",
        "password", "passkey", "credential manager", "凭据管理器", "密码", "口令",
        "sign in", "log in", "login", "登录", "两步验证", "双重验证", "2fa", "one-time", "otp", "authenticator"
    ];

    private static readonly string[] PaymentProcessTokens =
    [
        "alipay", "wechatpay", "unionpay"
    ];

    private static readonly string[] PaymentTitleTokens =
    [
        "alipay", "支付宝", "wechat pay", "微信支付", "paypal", "stripe", "checkout",
        "payment", "收银台", "支付", "付款", "网银", "银行", "banking", "billing", "钱包", "wallet"
    ];

    private static readonly string[] PrivacyProcessTokens =
    [
        "consent", "lockapp", "logonui", "tor", "signal"
    ];

    private static readonly string[] PrivacyTitleTokens =
    [
        "inprivate", "incognito", "无痕", "隐私", "private browsing", "tor browser",
        "user account control", "用户帐户控制", ".env", "private key", "id_rsa", "secret", "vault"
    ];

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _slidingWindow;
    private readonly Queue<RhythmSample> _samples = new();
    private readonly HashSet<string> _extraSensitiveTokens = new(StringComparer.OrdinalIgnoreCase);

    private bool _enabled;
    private RhythmPrivacyPauseCategory _detectedPrivacyCategory = RhythmPrivacyPauseCategory.None;
    private bool _nextLeftPaw = true;
    private RhythmPawSide _lastPaw = RhythmPawSide.None;

    public RhythmMicroFeedbackAggregator(
        bool enabled = false,
        Func<DateTime>? utcNow = null,
        TimeSpan? slidingWindow = null,
        IEnumerable<string>? extraSensitiveTokens = null)
    {
        _enabled = enabled;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _slidingWindow = slidingWindow.HasValue && slidingWindow.Value > TimeSpan.Zero
            ? slidingWindow.Value
            : TimeSpan.FromSeconds(2.0);

        if (extraSensitiveTokens is not null)
        {
            foreach (string raw in extraSensitiveTokens)
            {
                string trimmed = (raw ?? string.Empty).Trim();
                if (trimmed.Length > 0)
                    _extraSensitiveTokens.Add(trimmed);
            }
        }
    }

    public bool IsEnabled
    {
        get { lock (_gate) return _enabled; }
    }

    public bool IsPausedForPrivacy
    {
        get
        {
            lock (_gate)
                return _detectedPrivacyCategory != RhythmPrivacyPauseCategory.None;
        }
    }

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            _enabled = enabled;
            if (!enabled || _detectedPrivacyCategory != RhythmPrivacyPauseCategory.None)
            {
                _samples.Clear();
                _lastPaw = RhythmPawSide.None;
            }
        }
    }

    /// <summary>
    /// Classifies foreground window title / process name for privacy auto-pause without retaining the raw strings.
    /// </summary>
    public RhythmPrivacyStatus UpdateForegroundContext(
        string? windowTitle,
        string? processName,
        bool isAntiCheatActive = false,
        bool isMeetingMode = false)
    {
        RhythmPrivacyPauseCategory detected = ClassifyContext(windowTitle, processName, isAntiCheatActive, isMeetingMode);
        lock (_gate)
        {
            _detectedPrivacyCategory = detected;
            if (!_enabled)
            {
                _samples.Clear();
                _lastPaw = RhythmPawSide.None;
                return new RhythmPrivacyStatus(
                    true,
                    detected != RhythmPrivacyPauseCategory.None ? detected : RhythmPrivacyPauseCategory.Disabled);
            }

            if (detected != RhythmPrivacyPauseCategory.None)
            {
                // Flush immediately so no prior cadence leaks across sensitive windows
                _samples.Clear();
                _lastPaw = RhythmPawSide.None;
                return new RhythmPrivacyStatus(true, detected);
            }

            return new RhythmPrivacyStatus(false, RhythmPrivacyPauseCategory.None);
        }
    }

    /// <summary>
    /// Records keycode-free aggregate keystroke and pointer-click counts.
    /// Returns false and discards counts whenever disabled or paused for privacy/security.
    /// </summary>
    public bool RecordAggregatePulse(int keystrokeCount, int clickCount, DateTime? observedUtc = null)
    {
        int keys = Math.Max(0, keystrokeCount);
        int clicks = Math.Max(0, clickCount);
        if (keys == 0 && clicks == 0)
            return false;

        DateTime nowUtc = observedUtc ?? _utcNow();
        lock (_gate)
        {
            if (!_enabled || _detectedPrivacyCategory != RhythmPrivacyPauseCategory.None)
                return false;

            PruneExpiredLocked(nowUtc);
            _samples.Enqueue(new RhythmSample(nowUtc, keys, clicks));

            if (keys > 0 && clicks > 0)
            {
                _lastPaw = RhythmPawSide.Both;
            }
            else if (keys + clicks >= 3)
            {
                _lastPaw = RhythmPawSide.Both;
            }
            else
            {
                _lastPaw = _nextLeftPaw ? RhythmPawSide.Left : RhythmPawSide.Right;
                _nextLeftPaw = !_nextLeftPaw;
            }

            return true;
        }
    }

    public RhythmFeedbackSnapshot GetSnapshot(DateTime? nowUtc = null)
    {
        DateTime ts = nowUtc ?? _utcNow();
        lock (_gate)
        {
            bool pausedPrivacy = _detectedPrivacyCategory != RhythmPrivacyPauseCategory.None;
            RhythmPrivacyPauseCategory effectiveCategory = pausedPrivacy
                ? _detectedPrivacyCategory
                : (_enabled ? RhythmPrivacyPauseCategory.None : RhythmPrivacyPauseCategory.Disabled);

            if (!_enabled || pausedPrivacy)
            {
                return new RhythmFeedbackSnapshot(
                    IsEnabled: _enabled,
                    IsActive: false,
                    IsPausedForPrivacy: pausedPrivacy,
                    PauseCategory: effectiveCategory,
                    RecentWindowTapCount: 0,
                    BeatsPerSecond: 0.0,
                    ActivePaw: RhythmPawSide.None,
                    BounceIntensity: 0.0);
            }

            PruneExpiredLocked(ts);
            int totalTaps = 0;
            foreach (var sample in _samples)
                totalTaps += sample.KeyCount + sample.ClickCount;

            if (totalTaps == 0)
            {
                _lastPaw = RhythmPawSide.None;
                return new RhythmFeedbackSnapshot(
                    IsEnabled: true,
                    IsActive: false,
                    IsPausedForPrivacy: false,
                    PauseCategory: RhythmPrivacyPauseCategory.None,
                    RecentWindowTapCount: 0,
                    BeatsPerSecond: 0.0,
                    ActivePaw: RhythmPawSide.None,
                    BounceIntensity: 0.0);
            }

            double bps = Math.Min(12.0, totalTaps / _slidingWindow.TotalSeconds);
            double intensity = Math.Clamp(bps / 8.0, 0.12, 1.0);
            return new RhythmFeedbackSnapshot(
                IsEnabled: true,
                IsActive: true,
                IsPausedForPrivacy: false,
                PauseCategory: RhythmPrivacyPauseCategory.None,
                RecentWindowTapCount: totalTaps,
                BeatsPerSecond: bps,
                ActivePaw: _lastPaw,
                BounceIntensity: intensity);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _samples.Clear();
            _lastPaw = RhythmPawSide.None;
        }
    }

    private void PruneExpiredLocked(DateTime nowUtc)
    {
        DateTime cutoff = nowUtc - _slidingWindow;
        while (_samples.Count > 0 && _samples.Peek().TimestampUtc < cutoff)
            _samples.Dequeue();
    }

    private RhythmPrivacyPauseCategory ClassifyContext(
        string? windowTitle,
        string? processName,
        bool isAntiCheatActive,
        bool isMeetingMode)
    {
        if (isAntiCheatActive)
            return RhythmPrivacyPauseCategory.AntiCheat;
        if (isMeetingMode)
            return RhythmPrivacyPauseCategory.Meeting;

        string proc = AntiCheatVisibilityGuard.NormalizeProcessName(processName).ToLowerInvariant();
        string title = string.IsNullOrWhiteSpace(windowTitle) ? string.Empty : windowTitle.Trim().ToLowerInvariant();

        if (ContainsAny(proc, PasswordProcessTokens) || ContainsAny(title, PasswordTitleTokens))
            return RhythmPrivacyPauseCategory.Password;
        if (ContainsAny(proc, PaymentProcessTokens) || ContainsAny(title, PaymentTitleTokens))
            return RhythmPrivacyPauseCategory.Payment;
        if (ContainsAny(proc, PrivacyProcessTokens) || ContainsAny(title, PrivacyTitleTokens))
            return RhythmPrivacyPauseCategory.Privacy;

        if (_extraSensitiveTokens.Count > 0)
        {
            foreach (string tok in _extraSensitiveTokens)
            {
                if (proc.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || title.Contains(tok, StringComparison.OrdinalIgnoreCase))
                {
                    return RhythmPrivacyPauseCategory.Privacy;
                }
            }
        }

        return RhythmPrivacyPauseCategory.None;
    }

    private static bool ContainsAny(string haystack, string[] needles)
    {
        if (haystack.Length == 0)
            return false;
        for (int i = 0; i < needles.Length; i++)
        {
            if (haystack.Contains(needles[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

internal readonly record struct ProactivePhysicalContext(
    bool CanStand = true,
    bool CanWalk = true,
    bool HasValidSeatEdge = true,
    bool IsSpatialRetracted = false,
    bool HasRoomForStretch = true,
    bool SupportsAudioOutput = true)
{
    public static ProactivePhysicalContext Default => new(
        CanStand: true,
        CanWalk: true,
        HasValidSeatEdge: true,
        IsSpatialRetracted: false,
        HasRoomForStretch: true,
        SupportsAudioOutput: true);

    public ProactivePhysicalContext()
        : this(CanStand: true, CanWalk: true, HasValidSeatEdge: true, IsSpatialRetracted: false, HasRoomForStretch: true, SupportsAudioOutput: true)
    {
    }
}

internal readonly record struct ProactiveDecisionInput(
    bool IsCompanionDisabled = false,
    bool IsMeetingMode = false,
    bool IsUserPaused = false,
    bool IsAntiCheatActive = false,
    bool IsMuted = false,
    bool IsFullscreenBusy = false,
    bool IsQuietMode = false,
    IEnumerable<string>? RunningProcessNames = null,
    CompanionTaskStatus TaskStatus = CompanionTaskStatus.Idle,
    bool HasExplicitNewCompletion = false,
    ProactivePhysicalContext? Physical = null,
    double UserFocusIntensity = 0.35,
    double IdleDurationSec = 0.0,
    bool UserJustGreeted = false,
    string? ForegroundWindowTitle = null,
    string? ForegroundProcessName = null,
    DateTime? ObservedUtc = null);

internal readonly record struct ProactiveCandidateEvaluation(
    CompanionBehaviorAction Action,
    bool IsReachable,
    ProactiveDecisionStage? EliminatedAtStage,
    double BehaviorValue,
    double DisturbanceCost,
    double RepetitionPenalty,
    double EffectiveUtility,
    string Note);

internal readonly record struct ProactiveDecisionResult(
    CompanionBehaviorAction SelectedAction,
    ProactiveDecisionStage DecidedAtStage,
    bool HeldByHysteresis,
    bool ShouldHideVisual,
    bool AllowAudio,
    double SelectedUtility,
    double? CurrentActionUtility,
    double? UtilityDelta,
    CompanionSlowVariables SlowVariables,
    RhythmFeedbackSnapshot RhythmSnapshot,
    IReadOnlyList<ProactiveCandidateEvaluation> CandidateEvaluations,
    string Reason);

internal sealed record ProactiveBehaviorOptions
{
    public static ProactiveBehaviorOptions Default { get; } = new();

    public double HysteresisThreshold { get; init; } = 0.15;
    public TimeSpan RepetitionLookbackWindow { get; init; } = TimeSpan.FromMinutes(5);
    public double RepetitionPenaltyPerRecentUse { get; init; } = 0.22;
    public double MaxRepetitionPenalty { get; init; } = 0.85;
    public int MaxHistoryEntries { get; init; } = 128;
    public bool EnableBongoRhythmByDefault { get; init; } = false;
}

/// <summary>
/// Deterministic proactive companion behavior engine implementing 00 §5.2 and 06 P-04:
/// <list type="number">
///   <item>User &amp; privacy constraints (meeting / pause / anti-cheat / mute / pure-tool mode).</item>
///   <item>Current task priority (<c>AwaitingApproval &gt; Failed &gt; ExplicitSuccess &gt; Running/Unknown</c>).</item>
///   <item>Physical reachability filtering.</item>
///   <item>Behavior value minus disturbance cost (driven strictly by 3 resettable slow variables: Activity, Affinity, Curiosity).</item>
///   <item>Recent repetition penalty and hysteresis stability threshold.</item>
/// </list>
/// Guarantees zero offline Affinity decay, zero token-spend leveling, honest user-request cloud call accounting,
/// and built-in opt-in keycode-free Bongo rhythm micro-feedback with sensitive-window auto-pause.
/// </summary>
internal sealed class CompanionProactiveBehaviorEngine
{
    private readonly record struct ActionHistoryEntry(CompanionBehaviorAction Action, DateTime ExecutedUtc);

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly ProactiveBehaviorOptions _options;
    private readonly List<ActionHistoryEntry> _recentActions = new();
    private readonly RhythmMicroFeedbackAggregator _rhythmAggregator;

    private CompanionSlowVariables _slow;
    private CompanionBehaviorAction _currentAction = CompanionBehaviorAction.IdleRest;
    private bool _hasActiveProactiveAction;

    private long _userInitiatedRequests;
    private long _actualCloudCalls;
    private long _localHandledUserRequests;
    private long _localReflexTicks;

    public CompanionProactiveBehaviorEngine(
        Func<DateTime>? utcNow = null,
        ProactiveBehaviorOptions? options = null,
        CompanionSlowVariables? initialSlowVariables = null,
        RhythmMicroFeedbackAggregator? rhythmAggregator = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _options = options ?? ProactiveBehaviorOptions.Default;
        _slow = (initialSlowVariables ?? CompanionSlowVariables.Default).Clamped();
        _rhythmAggregator = rhythmAggregator ?? new RhythmMicroFeedbackAggregator(
            enabled: _options.EnableBongoRhythmByDefault,
            utcNow: _utcNow);
    }

    public RhythmMicroFeedbackAggregator RhythmAggregator => _rhythmAggregator;

    public CompanionSlowVariables SlowVariables
    {
        get { lock (_gate) return _slow; }
    }

    public CompanionBehaviorAction CurrentAction
    {
        get { lock (_gate) return _currentAction; }
    }

    public void SetSlowVariables(CompanionSlowVariables values)
    {
        lock (_gate)
            _slow = values.Clamped();
    }

    public void ResetSlowVariables()
    {
        lock (_gate)
            _slow = CompanionSlowVariables.Default;
    }

    /// <summary>
    /// Advances offline or idle elapsed time.
    /// Hard invariant (00 §5.2, 06 P-10): Affinity NEVER decreases when the user is busy or offline.
    /// </summary>
    public CompanionSlowVariables AdvanceOfflineOrIdle(TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero)
            return SlowVariables;

        lock (_gate)
        {
            double hours = elapsed.TotalHours;
            double relaxFactor = 1.0 - Math.Exp(-hours / 6.0);

            // Activity settles gently toward calm baseline (0.35); Curiosity drifts toward neutral (0.50).
            // Affinity is STRICTLY preserved (never punished for being offline/busy).
            double nextActivity = _slow.Activity + (0.35 - _slow.Activity) * relaxFactor;
            double nextCuriosity = _slow.Curiosity + (0.50 - _slow.Curiosity) * relaxFactor;
            double nextAffinity = _slow.Affinity;

            _slow = new CompanionSlowVariables(nextActivity, nextAffinity, nextCuriosity).Clamped();
            return _slow;
        }
    }

    /// <summary>
    /// Applies gentle organic nudges from genuine direct user interactions.
    /// </summary>
    public CompanionSlowVariables ApplyUserInteraction(CompanionInteractionKind kind)
    {
        lock (_gate)
        {
            _slow = kind switch
            {
                CompanionInteractionKind.GentlePet =>
                    new CompanionSlowVariables(_slow.Activity + 0.04, _slow.Affinity + 0.06, _slow.Curiosity + 0.02).Clamped(),
                CompanionInteractionKind.UserWave =>
                    new CompanionSlowVariables(_slow.Activity + 0.06, _slow.Affinity + 0.03, _slow.Curiosity + 0.05).Clamped(),
                CompanionInteractionKind.ManualSkillTrigger =>
                    new CompanionSlowVariables(_slow.Activity + 0.10, _slow.Affinity + 0.02, _slow.Curiosity + 0.04).Clamped(),
                CompanionInteractionKind.UserInitiatedDialogue =>
                    new CompanionSlowVariables(_slow.Activity + 0.03, _slow.Affinity + 0.05, _slow.Curiosity + 0.06).Clamped(),
                _ => _slow
            };
            return _slow;
        }
    }

    /// <summary>
    /// Explicitly ignores token consumption metrics for companion growth (00 §5.2, 06 P-10).
    /// Spending more tokens NEVER levels up Activity, Affinity, or Curiosity.
    /// </summary>
    public CompanionSlowVariables ObserveTokenConsumption(long promptTokens, long completionTokens)
    {
        _ = promptTokens;
        _ = completionTokens;
        return SlowVariables;
    }

    /// <summary>
    /// Records a local reflex or pointer movement tick strictly as a separate diagnostic counter.
    /// NEVER mixed into the user-initiated cloud-call ratio denominator.
    /// </summary>
    public void RecordLocalReflexOrPointerTick()
    {
        lock (_gate)
            _localReflexTicks++;
    }

    /// <summary>
    /// Records an explicit user-initiated request (e.g. deep dialogue / summary) and whether it called a cloud model.
    /// </summary>
    public void RecordUserInitiatedRequest(bool invokedCloudModel)
    {
        lock (_gate)
        {
            _userInitiatedRequests++;
            if (invokedCloudModel)
                _actualCloudCalls++;
            else
                _localHandledUserRequests++;
        }
    }

    public CloudCallAccountingSnapshot GetCloudCallAccounting()
    {
        lock (_gate)
        {
            double ratio = _userInitiatedRequests <= 0
                ? 0.0
                : (double)_actualCloudCalls / _userInitiatedRequests;

            return new CloudCallAccountingSnapshot(
                UserInitiatedRequests: _userInitiatedRequests,
                ActualCloudCalls: _actualCloudCalls,
                LocalHandledUserRequests: _localHandledUserRequests,
                LocalReflexTicks: _localReflexTicks,
                CloudCallRatioOnUserRequests: ratio);
        }
    }

    /// <summary>
    /// Notifies the decision engine that the behavior tree completed or cancelled the current proactive action,
    /// clearing hysteresis hold so the next evaluation chooses freely.
    /// </summary>
    public void CompleteOrCancelCurrentAction()
    {
        lock (_gate)
        {
            _currentAction = CompanionBehaviorAction.IdleRest;
            _hasActiveProactiveAction = false;
        }
    }

    /// <summary>
    /// Evaluates the next companion behavior strictly following the 5-stage decision order:
    /// 1. User &amp; privacy constraints -> 2. Task priority -> 3. Physical reachability ->
    /// 4. Behavior value - disturbance cost -> 5. Repetition penalty &amp; hysteresis hold.
    /// Never invokes any cloud model.
    /// </summary>
    public ProactiveDecisionResult Evaluate(in ProactiveDecisionInput input)
    {
        DateTime nowUtc = input.ObservedUtc ?? _utcNow();
        var physical = input.Physical ?? ProactivePhysicalContext.Default;

        bool antiCheatDetected = input.IsAntiCheatActive;
        if (!antiCheatDetected && input.RunningProcessNames is not null)
        {
            var ac = AntiCheatVisibilityGuard.Evaluate(input.RunningProcessNames);
            antiCheatDetected = ac.IsDetected;
        }

        // Keep rhythm aggregator privacy context synchronized on every decision tick
        if (input.ForegroundWindowTitle is not null || input.ForegroundProcessName is not null
            || antiCheatDetected || input.IsMeetingMode)
        {
            _rhythmAggregator.UpdateForegroundContext(
                input.ForegroundWindowTitle,
                input.ForegroundProcessName,
                isAntiCheatActive: antiCheatDetected,
                isMeetingMode: input.IsMeetingMode);
        }

        lock (_gate)
        {
            _localReflexTicks++;
            PruneHistoryLocked(nowUtc);

            // =========================================================================
            // STAGE 1: User & Privacy Constraints (Meeting / Pause / Anti-Cheat / Mute)
            // =========================================================================
            if (input.IsCompanionDisabled || input.IsMeetingMode || input.IsUserPaused || antiCheatDetected)
            {
                _rhythmAggregator.Clear();
                _currentAction = CompanionBehaviorAction.SuppressHidden;
                _hasActiveProactiveAction = false;
                string reason = antiCheatDetected
                    ? "Stage1_AntiCheatSuppressHidden"
                    : input.IsMeetingMode
                        ? "Stage1_MeetingModeSuppressHidden"
                        : input.IsUserPaused
                            ? "Stage1_UserPausedSuppressHidden"
                            : "Stage1_CompanionDisabled";

                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.SuppressHidden,
                    DecidedAtStage: ProactiveDecisionStage.UserAndPrivacyConstraint,
                    HeldByHysteresis: false,
                    ShouldHideVisual: true,
                    AllowAudio: false,
                    SelectedUtility: 0.0,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: _rhythmAggregator.GetSnapshot(nowUtc),
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: reason);
            }

            bool allowAudio = !input.IsMuted && physical.SupportsAudioOutput && !input.IsQuietMode;
            var rhythmSnap = _rhythmAggregator.GetSnapshot(nowUtc);

            // =========================================================================
            // STAGE 2: Current Task Priority (AwaitingApproval > Failed > Success > Running/Unknown)
            // =========================================================================
            if (input.TaskStatus == CompanionTaskStatus.AwaitingApproval)
            {
                _currentAction = CompanionBehaviorAction.HoldSignApproval;
                _hasActiveProactiveAction = false;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.HoldSignApproval,
                    DecidedAtStage: ProactiveDecisionStage.TaskPriority,
                    HeldByHysteresis: false,
                    ShouldHideVisual: false,
                    AllowAudio: false, // 00 §2: silent non-focus-stealing sign alert
                    SelectedUtility: 1.0,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: "Stage2_TaskAwaitingApproval_HoldSign");
            }

            if (input.TaskStatus == CompanionTaskStatus.Failed)
            {
                _currentAction = CompanionBehaviorAction.TaskFailedAlert;
                _hasActiveProactiveAction = false;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.TaskFailedAlert,
                    DecidedAtStage: ProactiveDecisionStage.TaskPriority,
                    HeldByHysteresis: false,
                    ShouldHideVisual: false,
                    AllowAudio: false,
                    SelectedUtility: 0.95,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: "Stage2_TaskFailed_ShortAlert");
            }

            if (input.HasExplicitNewCompletion && input.TaskStatus == CompanionTaskStatus.Succeeded)
            {
                _currentAction = CompanionBehaviorAction.GentleNodSuccess;
                _hasActiveProactiveAction = false;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.GentleNodSuccess,
                    DecidedAtStage: ProactiveDecisionStage.TaskPriority,
                    HeldByHysteresis: false,
                    ShouldHideVisual: false,
                    AllowAudio: false,
                    SelectedUtility: 0.80,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: "Stage2_ExplicitSuccess_GentleNod");
            }

            if (input.TaskStatus is CompanionTaskStatus.Running or CompanionTaskStatus.Unknown)
            {
                _currentAction = CompanionBehaviorAction.QuietObserve;
                _hasActiveProactiveAction = false;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.QuietObserve,
                    DecidedAtStage: ProactiveDecisionStage.TaskPriority,
                    HeldByHysteresis: false,
                    ShouldHideVisual: false,
                    AllowAudio: false,
                    SelectedUtility: 0.60,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: input.TaskStatus == CompanionTaskStatus.Running
                        ? "Stage2_TaskRunning_QuietObserve"
                        : "Stage2_TaskUnknown_QuietObserve");
            }

            // Fullscreen game/video yields non-urgent proactive behavior cleanly
            if (input.IsFullscreenBusy)
            {
                _currentAction = CompanionBehaviorAction.SuppressHidden;
                _hasActiveProactiveAction = false;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.SuppressHidden,
                    DecidedAtStage: ProactiveDecisionStage.UserAndPrivacyConstraint,
                    HeldByHysteresis: false,
                    ShouldHideVisual: true,
                    AllowAudio: false,
                    SelectedUtility: 0.0,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: "Stage1_FullscreenAppBusy_Yield");
            }

            // =========================================================================
            // STAGE 3: Physical Reachability Filtering
            // =========================================================================
            if (physical.IsSpatialRetracted)
            {
                _currentAction = CompanionBehaviorAction.SuppressHidden;
                _hasActiveProactiveAction = false;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.SuppressHidden,
                    DecidedAtStage: ProactiveDecisionStage.PhysicalReachability,
                    HeldByHysteresis: false,
                    ShouldHideVisual: true,
                    AllowAudio: false,
                    SelectedUtility: 0.0,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: Array.Empty<ProactiveCandidateEvaluation>(),
                    Reason: "Stage3_SpatialRetracted_NoReachableVisualAction");
            }

            double focus = Math.Clamp(double.IsFinite(input.UserFocusIntensity) ? input.UserFocusIntensity : 0.35, 0.0, 1.0);
            double idleSec = Math.Max(0.0, double.IsFinite(input.IdleDurationSec) ? input.IdleDurationSec : 0.0);

            ReadOnlySpan<CompanionBehaviorAction> proactiveCandidates =
            [
                CompanionBehaviorAction.IdleRest,
                CompanionBehaviorAction.SitOnEdge,
                CompanionBehaviorAction.EdgeWalkPatrol,
                CompanionBehaviorAction.CuriousPeek,
                CompanionBehaviorAction.GentleStretch,
                CompanionBehaviorAction.WarmWaveGreeting,
                CompanionBehaviorAction.RhythmTapMicroFeedback,
                CompanionBehaviorAction.SoftVoiceChime
            ];

            var evaluations = new List<ProactiveCandidateEvaluation>(proactiveCandidates.Length);
            ProactiveCandidateEvaluation? best = null;
            ProactiveCandidateEvaluation? currentEval = null;

            // =========================================================================
            // STAGES 3, 4 & 5: Reachability -> Value - Disturbance -> Repetition Penalty
            // =========================================================================
            foreach (var action in proactiveCandidates)
            {
                if (!CheckPhysicalAndConstraintReachability(action, in physical, in input, in rhythmSnap, allowAudio, out var elimStage, out string elimReason))
                {
                    evaluations.Add(new ProactiveCandidateEvaluation(
                        Action: action,
                        IsReachable: false,
                        EliminatedAtStage: elimStage,
                        BehaviorValue: 0.0,
                        DisturbanceCost: 0.0,
                        RepetitionPenalty: 0.0,
                        EffectiveUtility: double.NegativeInfinity,
                        Note: elimReason));
                    continue;
                }

                // Stage 4: Behavior Value & Disturbance Cost
                (double value, double cost) = ScoreValueAndDisturbance(
                    action, in _slow, focus, idleSec, input.IsQuietMode, input.UserJustGreeted, in rhythmSnap);

                // Stage 5a: Recent Repetition Penalty
                double repPenalty = ComputeRepetitionPenaltyLocked(action, nowUtc);
                double effective = value - cost - repPenalty;

                var eval = new ProactiveCandidateEvaluation(
                    Action: action,
                    IsReachable: true,
                    EliminatedAtStage: null,
                    BehaviorValue: value,
                    DisturbanceCost: cost,
                    RepetitionPenalty: repPenalty,
                    EffectiveUtility: effective,
                    Note: "Eligible");
                evaluations.Add(eval);

                if (action == _currentAction)
                    currentEval = eval;

                if (!best.HasValue || eval.EffectiveUtility > best.Value.EffectiveUtility + 1e-12)
                    best = eval;
            }

            if (!best.HasValue)
            {
                _currentAction = CompanionBehaviorAction.IdleRest;
                return new ProactiveDecisionResult(
                    SelectedAction: CompanionBehaviorAction.IdleRest,
                    DecidedAtStage: ProactiveDecisionStage.PhysicalReachability,
                    HeldByHysteresis: false,
                    ShouldHideVisual: false,
                    AllowAudio: false,
                    SelectedUtility: 0.0,
                    CurrentActionUtility: null,
                    UtilityDelta: null,
                    SlowVariables: _slow,
                    RhythmSnapshot: rhythmSnap,
                    CandidateEvaluations: evaluations,
                    Reason: "Stage3_FallbackIdleRest");
            }

            // =========================================================================
            // STAGE 5b: Hysteresis Check (hold current action if utility delta < threshold)
            // =========================================================================
            if (_hasActiveProactiveAction && currentEval.HasValue && best.Value.Action != _currentAction)
            {
                double delta = best.Value.EffectiveUtility - currentEval.Value.EffectiveUtility;
                if (delta < _options.HysteresisThreshold)
                {
                    return new ProactiveDecisionResult(
                        SelectedAction: _currentAction,
                        DecidedAtStage: ProactiveDecisionStage.HysteresisHold,
                        HeldByHysteresis: true,
                        ShouldHideVisual: false,
                        AllowAudio: _currentAction == CompanionBehaviorAction.SoftVoiceChime && allowAudio,
                        SelectedUtility: currentEval.Value.EffectiveUtility,
                        CurrentActionUtility: currentEval.Value.EffectiveUtility,
                        UtilityDelta: delta,
                        SlowVariables: _slow,
                        RhythmSnapshot: rhythmSnap,
                        CandidateEvaluations: evaluations,
                        Reason: $"Stage5_HysteresisHold:{_currentAction}(delta={delta:F3}<{_options.HysteresisThreshold:F3})");
                }
            }

            bool switched = !_hasActiveProactiveAction || best.Value.Action != _currentAction;
            double? switchDelta = (_hasActiveProactiveAction && currentEval.HasValue)
                ? best.Value.EffectiveUtility - currentEval.Value.EffectiveUtility
                : null;

            _currentAction = best.Value.Action;
            _hasActiveProactiveAction = true;
            if (switched && best.Value.Action != CompanionBehaviorAction.IdleRest)
                RecordActionExecutionLocked(best.Value.Action, nowUtc);

            return new ProactiveDecisionResult(
                SelectedAction: best.Value.Action,
                DecidedAtStage: ProactiveDecisionStage.UtilityAndRepetition,
                HeldByHysteresis: false,
                ShouldHideVisual: false,
                AllowAudio: best.Value.Action == CompanionBehaviorAction.SoftVoiceChime && allowAudio,
                SelectedUtility: best.Value.EffectiveUtility,
                CurrentActionUtility: currentEval?.EffectiveUtility,
                UtilityDelta: switchDelta,
                SlowVariables: _slow,
                RhythmSnapshot: rhythmSnap,
                CandidateEvaluations: evaluations,
                Reason: switched
                    ? $"Stage4_5_SwitchedTo:{best.Value.Action}(utility={best.Value.EffectiveUtility:F3})"
                    : $"Stage4_5_RetainedBest:{best.Value.Action}(utility={best.Value.EffectiveUtility:F3})");
        }
    }

    private static bool CheckPhysicalAndConstraintReachability(
        CompanionBehaviorAction action,
        in ProactivePhysicalContext physical,
        in ProactiveDecisionInput input,
        in RhythmFeedbackSnapshot rhythmSnap,
        bool allowAudio,
        out ProactiveDecisionStage? elimStage,
        out string reason)
    {
        elimStage = null;
        reason = string.Empty;

        switch (action)
        {
            case CompanionBehaviorAction.IdleRest:
                return true;

            case CompanionBehaviorAction.SitOnEdge:
                if (!physical.HasValidSeatEdge)
                {
                    elimStage = ProactiveDecisionStage.PhysicalReachability;
                    reason = "NoValidSeatEdge";
                    return false;
                }
                return true;

            case CompanionBehaviorAction.EdgeWalkPatrol:
                if (!physical.CanWalk || !physical.HasValidSeatEdge)
                {
                    elimStage = ProactiveDecisionStage.PhysicalReachability;
                    reason = "CannotWalkOrNoSeatEdge";
                    return false;
                }
                if (input.IsQuietMode)
                {
                    elimStage = ProactiveDecisionStage.UserAndPrivacyConstraint;
                    reason = "SuppressedInQuietMode";
                    return false;
                }
                return true;

            case CompanionBehaviorAction.CuriousPeek:
                if (!physical.CanStand)
                {
                    elimStage = ProactiveDecisionStage.PhysicalReachability;
                    reason = "CannotStand";
                    return false;
                }
                return true;

            case CompanionBehaviorAction.GentleStretch:
                if (!physical.CanStand || !physical.HasRoomForStretch)
                {
                    elimStage = ProactiveDecisionStage.PhysicalReachability;
                    reason = "InsufficientSpaceForStretch";
                    return false;
                }
                return true;

            case CompanionBehaviorAction.WarmWaveGreeting:
                if (!physical.CanStand)
                {
                    elimStage = ProactiveDecisionStage.PhysicalReachability;
                    reason = "CannotStand";
                    return false;
                }
                if (input.IsQuietMode)
                {
                    elimStage = ProactiveDecisionStage.UserAndPrivacyConstraint;
                    reason = "SuppressedInQuietMode";
                    return false;
                }
                return true;

            case CompanionBehaviorAction.RhythmTapMicroFeedback:
                if (!rhythmSnap.IsEnabled || rhythmSnap.IsPausedForPrivacy || !rhythmSnap.IsActive)
                {
                    elimStage = rhythmSnap.IsPausedForPrivacy
                        ? ProactiveDecisionStage.UserAndPrivacyConstraint
                        : ProactiveDecisionStage.PhysicalReachability;
                    reason = rhythmSnap.IsPausedForPrivacy ? "PausedForPrivacy" : "NoActiveRhythmCadence";
                    return false;
                }
                return true;

            case CompanionBehaviorAction.SoftVoiceChime:
                if (!allowAudio)
                {
                    elimStage = input.IsMuted || input.IsQuietMode
                        ? ProactiveDecisionStage.UserAndPrivacyConstraint
                        : ProactiveDecisionStage.PhysicalReachability;
                    reason = input.IsMuted ? "Muted" : (input.IsQuietMode ? "QuietMode" : "AudioOutputUnavailable");
                    return false;
                }
                return true;

            default:
                elimStage = ProactiveDecisionStage.PhysicalReachability;
                reason = "UnsupportedProactiveAction";
                return false;
        }
    }

    private static (double Value, double DisturbanceCost) ScoreValueAndDisturbance(
        CompanionBehaviorAction action,
        in CompanionSlowVariables slow,
        double focusIntensity,
        double idleDurationSec,
        bool isQuietMode,
        bool userJustGreeted,
        in RhythmFeedbackSnapshot rhythmSnap)
    {
        double quietPenalty = isQuietMode ? 0.25 : 0.0;

        return action switch
        {
            CompanionBehaviorAction.IdleRest => (
                0.36 + (1.0 - slow.Activity) * 0.14 + focusIntensity * 0.12,
                0.02),

            CompanionBehaviorAction.SitOnEdge => (
                0.38 + slow.Affinity * 0.22 + (1.0 - slow.Activity) * 0.08,
                0.04 + focusIntensity * 0.04),

            CompanionBehaviorAction.EdgeWalkPatrol => (
                0.22 + slow.Activity * 0.56 + slow.Curiosity * 0.18,
                0.16 + focusIntensity * 0.42 + quietPenalty),

            CompanionBehaviorAction.CuriousPeek => (
                0.26 + slow.Curiosity * 0.56 + slow.Affinity * 0.10,
                0.09 + focusIntensity * 0.24 + quietPenalty * 0.5),

            CompanionBehaviorAction.GentleStretch => (
                0.20 + Math.Min(1.0, idleDurationSec / 60.0) * 0.46 + slow.Activity * 0.22,
                0.08 + focusIntensity * 0.22 + quietPenalty * 0.5),

            CompanionBehaviorAction.WarmWaveGreeting => (
                (userJustGreeted ? 0.72 : 0.14) + slow.Affinity * 0.34,
                (userJustGreeted ? 0.05 : 0.14) + focusIntensity * 0.28 + quietPenalty),

            CompanionBehaviorAction.RhythmTapMicroFeedback => (
                0.48 + rhythmSnap.BounceIntensity * 0.36 + slow.Activity * 0.12,
                0.04 + focusIntensity * 0.08),

            CompanionBehaviorAction.SoftVoiceChime => (
                0.24 + slow.Affinity * 0.30 + slow.Curiosity * 0.18,
                0.24 + focusIntensity * 0.48 + quietPenalty),

            _ => (0.0, 1.0)
        };
    }

    private double ComputeRepetitionPenaltyLocked(CompanionBehaviorAction action, DateTime nowUtc)
    {
        if (action == CompanionBehaviorAction.IdleRest || _options.RepetitionPenaltyPerRecentUse <= 0.0)
            return 0.0;

        double windowSec = Math.Max(1.0, _options.RepetitionLookbackWindow.TotalSeconds);
        double penalty = 0.0;
        for (int i = 0; i < _recentActions.Count; i++)
        {
            var entry = _recentActions[i];
            if (entry.Action != action)
                continue;

            double ageSec = Math.Max(0.0, (nowUtc - entry.ExecutedUtc).TotalSeconds);
            if (ageSec >= windowSec)
                continue;

            double freshness = 1.0 - (ageSec / windowSec);
            penalty += _options.RepetitionPenaltyPerRecentUse * freshness;
        }

        return Math.Min(_options.MaxRepetitionPenalty, penalty);
    }

    private void RecordActionExecutionLocked(CompanionBehaviorAction action, DateTime nowUtc)
    {
        _recentActions.Add(new ActionHistoryEntry(action, nowUtc));
        int maxEntries = Math.Max(16, _options.MaxHistoryEntries);
        if (_recentActions.Count > maxEntries)
            _recentActions.RemoveRange(0, _recentActions.Count - maxEntries);
    }

    private void PruneHistoryLocked(DateTime nowUtc)
    {
        DateTime cutoff = nowUtc - _options.RepetitionLookbackWindow;
        for (int i = _recentActions.Count - 1; i >= 0; i--)
        {
            if (_recentActions[i].ExecutedUtc < cutoff)
                _recentActions.RemoveAt(i);
        }
    }
}
