using FtcSwitcher.True3D;

namespace FtcSwitcher.Companion;

/// <summary>
/// Four progressive operating modes defined in <c>00-FTC-Switcher-终极方案 §2</c>.
/// New users always start in <see cref="PureTool"/>; upgrading users retain their prior choice.
/// </summary>
internal enum CompanionMode
{
    PureTool = 0,
    QuietCompanion = 1,
    InteractiveCompanion = 2,
    Creator = 3
}

/// <summary>
/// Granular runtime capabilities gated by <see cref="CompanionModePolicy"/>.
/// </summary>
internal enum CompanionCapability
{
    CoreWorkflow = 0,
    TextSummary = 1,
    Stage3D = 2,
    GpuBenchmark = 3,
    CompanionInference = 4,
    Perception = 5,
    Voice = 6,
    AutoVoice = 7,
    StatusAndExpressions = 8,
    BasicLocalMotion = 9,
    FullscreenPerformance = 10,
    ScreenSampling = 11,
    UserTriggeredAction = 12,
    OutfitCustomization = 13,
    WorkIntegration = 14,
    SensorInput = 15,
    ToolWrite = 16,
    DataEgress = 17,
    ForgeImportEditExport = 18,
    CloudGeneration = 19,
    CommunityPublish = 20
}

/// <summary>
/// Explicit, opt-in per-capability consents. Every flag defaults to <see langword="false"/>.
/// </summary>
internal readonly record struct CompanionExplicitConsents(
    bool SensorsConsented = false,
    bool ScreenSamplingConsented = false,
    bool VoiceInputConsented = false,
    bool ToolWriteConsented = false,
    bool DataEgressConsented = false,
    bool CloudGenerationEnabled = false,
    bool CommunityPublishEnabled = false)
{
    public static CompanionExplicitConsents None => default;
}

internal readonly record struct CapabilityDecision(
    CompanionCapability Capability,
    bool IsAllowed,
    bool RequiresExplicitConsent,
    string? DenyReason);

internal readonly record struct CompanionModeMigrationInput(
    bool IsExistingUser,
    CompanionMode? PersistedMode = null,
    string? PersistedModeName = null,
    bool LegacyOrbEnabled = false,
    bool LegacyTrue3DPersistent = false,
    bool LegacyCareLinesOrInteractive = false,
    bool LegacyCreatorUsed = false);

internal sealed record CompanionModeMigrationResult(
    CompanionMode ResolvedMode,
    bool IsNewUserDefault,
    bool PreservedExistingChoice,
    bool MigratedFromLegacyFlags,
    string Reason);

/// <summary>
/// Central policy evaluator for the 4-mode capability matrix (<c>00 §2</c>),
/// new-vs-upgrade mode migration, and the <see cref="StageSettingsViewModel"/> builder (<c>00 §3.3</c>).
/// </summary>
internal static class CompanionModePolicy
{
    /// <summary>
    /// Existing remote control keeps its own independent master switch (<c>00 §2</c>).
    /// </summary>
    public const bool RemoteControlHasIndependentSwitch = true;

    public const CompanionMode NewUserDefaultMode = CompanionMode.PureTool;

    private static readonly CompanionCapability[] AllCapabilities = Enum.GetValues<CompanionCapability>();

    public static string FormatModeName(CompanionMode mode) => mode switch
    {
        CompanionMode.PureTool => "纯工具",
        CompanionMode.QuietCompanion => "安静伴侣",
        CompanionMode.InteractiveCompanion => "互动伴侣",
        CompanionMode.Creator => "创作",
        _ => mode.ToString()
    };

    public static bool IsAllowed(
        CompanionMode mode,
        CompanionCapability capability,
        CompanionExplicitConsents consents = default,
        bool isMeetingMode = false) =>
        Evaluate(mode, capability, consents, isMeetingMode).IsAllowed;

    public static CapabilityDecision Evaluate(
        CompanionMode mode,
        CompanionCapability capability,
        CompanionExplicitConsents consents = default,
        bool isMeetingMode = false)
    {
        // Core workflow and text summaries remain available in every mode (including meeting mode).
        if (capability is CompanionCapability.CoreWorkflow or CompanionCapability.TextSummary)
            return Allow(capability);

        if (isMeetingMode && IsBlockedDuringMeeting(capability))
        {
            return Deny(capability, requiresConsent: false, "会议/演示模式已开启，已即时隐藏舞台并暂停采集与语音。");
        }

        return mode switch
        {
            CompanionMode.PureTool => EvaluatePureTool(capability),
            CompanionMode.QuietCompanion => EvaluateQuietCompanion(capability),
            CompanionMode.InteractiveCompanion => EvaluateInteractiveCompanion(capability, consents),
            CompanionMode.Creator => EvaluateCreator(capability, consents),
            _ => Deny(capability, requiresConsent: false, "未知运行模式，已按最小权限拒绝。")
        };
    }

    public static IReadOnlyDictionary<CompanionCapability, CapabilityDecision> BuildCapabilityMatrix(
        CompanionMode mode,
        CompanionExplicitConsents consents = default,
        bool isMeetingMode = false)
    {
        var dict = new Dictionary<CompanionCapability, CapabilityDecision>(AllCapabilities.Length);
        for (int i = 0; i < AllCapabilities.Length; i++)
        {
            var cap = AllCapabilities[i];
            dict[cap] = Evaluate(mode, cap, consents, isMeetingMode);
        }
        return dict;
    }

    /// <summary>
    /// Resolves the startup mode: new users always receive <see cref="CompanionMode.PureTool"/>,
    /// while upgrading users keep their persisted selection (or inferred legacy preference).
    /// </summary>
    public static CompanionModeMigrationResult ResolveInitialMode(in CompanionModeMigrationInput input)
    {
        if (!input.IsExistingUser)
        {
            return new CompanionModeMigrationResult(
                ResolvedMode: NewUserDefaultMode,
                IsNewUserDefault: true,
                PreservedExistingChoice: false,
                MigratedFromLegacyFlags: false,
                Reason: "新用户默认进入纯工具模式，不启动 3D 舞台、推理、感知或语音。");
        }

        if (input.PersistedMode.HasValue && Enum.IsDefined(input.PersistedMode.Value))
        {
            var chosen = input.PersistedMode.Value;
            return new CompanionModeMigrationResult(
                ResolvedMode: chosen,
                IsNewUserDefault: false,
                PreservedExistingChoice: true,
                MigratedFromLegacyFlags: false,
                Reason: $"升级用户保留原模式选择：{FormatModeName(chosen)}。");
        }

        if (TryParseModeName(input.PersistedModeName, out var parsed))
        {
            return new CompanionModeMigrationResult(
                ResolvedMode: parsed,
                IsNewUserDefault: false,
                PreservedExistingChoice: true,
                MigratedFromLegacyFlags: false,
                Reason: $"升级用户保留已保存的模式选择：{FormatModeName(parsed)}。");
        }

        if (input.LegacyCreatorUsed)
        {
            return new CompanionModeMigrationResult(
                ResolvedMode: CompanionMode.Creator,
                IsNewUserDefault: false,
                PreservedExistingChoice: true,
                MigratedFromLegacyFlags: true,
                Reason: "升级用户曾使用创作工坊，已迁移保留为创作模式。");
        }

        if (input.LegacyOrbEnabled)
        {
            var inferred = (input.LegacyTrue3DPersistent || input.LegacyCareLinesOrInteractive)
                ? CompanionMode.InteractiveCompanion
                : CompanionMode.QuietCompanion;
            return new CompanionModeMigrationResult(
                ResolvedMode: inferred,
                IsNewUserDefault: false,
                PreservedExistingChoice: true,
                MigratedFromLegacyFlags: true,
                Reason: $"升级用户原已启用悬浮伴侣，已迁移保留为{FormatModeName(inferred)}模式。");
        }

        return new CompanionModeMigrationResult(
            ResolvedMode: CompanionMode.PureTool,
            IsNewUserDefault: false,
            PreservedExistingChoice: true,
            MigratedFromLegacyFlags: true,
            Reason: "升级用户原为胶囊工具样式，保留为纯工具模式。");
    }

    public static CompanionModeMigrationResult ResolveInitialMode(
        SwitcherSettings? existingSettings,
        bool isExistingUser,
        CompanionMode? persistedMode = null,
        string? persistedModeName = null,
        bool legacyCreatorUsed = false)
    {
        bool orbEnabled = existingSettings is not null
            && existingSettings.BadgeStyle == BadgeVisualMode.CuteOrb
            && existingSettings.OrbAlwaysVisible;
        bool true3dPersistent = orbEnabled
            && existingSettings!.True3DPersistentGpuOrb
            && !existingSettings.True3DLowRamStaticMode;
        bool interactive = orbEnabled && existingSettings!.CompanionCareLinesEnabled;

        return ResolveInitialMode(new CompanionModeMigrationInput(
            IsExistingUser: isExistingUser,
            PersistedMode: persistedMode,
            PersistedModeName: persistedModeName,
            LegacyOrbEnabled: orbEnabled,
            LegacyTrue3DPersistent: true3dPersistent,
            LegacyCareLinesOrInteractive: interactive,
            LegacyCreatorUsed: legacyCreatorUsed));
    }

    public static bool TryParseModeName(string? raw, out CompanionMode mode)
    {
        mode = CompanionMode.PureTool;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        if (Enum.TryParse<CompanionMode>(trimmed, ignoreCase: true, out var parsed)
            && !int.TryParse(trimmed, out _)
            && Enum.IsDefined(parsed))
        {
            mode = parsed;
            return true;
        }

        switch (trimmed)
        {
            case "纯工具":
                mode = CompanionMode.PureTool;
                return true;
            case "安静伴侣":
                mode = CompanionMode.QuietCompanion;
                return true;
            case "互动伴侣":
                mode = CompanionMode.InteractiveCompanion;
                return true;
            case "创作":
                mode = CompanionMode.Creator;
                return true;
            default:
                return false;
        }
    }

    public static StageSettingsViewModel BuildStageSettingsViewModel(
        StageQualityGovernor governor,
        CompanionMode companionMode,
        bool isCompanionPaused = false,
        bool isMeetingMode = false,
        bool isRedetecting = false,
        bool isVramBudgetUnknown = false,
        bool isRemoteControlEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(governor);
        return BuildStageSettingsViewModel(new StageSettingsInput(
            CurrentTier: governor.CurrentTier,
            UserMaxTier: governor.UserMaxTier,
            RunState: governor.RunState,
            LastDowngradeReason: governor.LastDowngradeReason,
            IsSoftwareRendering: governor.IsSoftwareRendering,
            CompanionMode: companionMode,
            IsCompanionPaused: isCompanionPaused,
            IsMeetingMode: isMeetingMode,
            IsRedetecting: isRedetecting,
            IsVramBudgetUnknown: isVramBudgetUnknown,
            IsRemoteControlEnabled: isRemoteControlEnabled));
    }

    public static StageSettingsViewModel BuildStageSettingsViewModel(in StageSettingsInput input)
    {
        bool isPureTool = input.CompanionMode == CompanionMode.PureTool;
        bool isStaticFirst = input.IsSoftwareRendering || input.UserMaxTier == StageQualityTier.Static;
        bool isAutoMode = !isPureTool && !isStaticFirst;
        bool isPaused = input.IsCompanionPaused || input.IsMeetingMode;

        string tierName = StageQualityGovernor.FormatTierName(input.CurrentTier);
        string modeBadge = isPureTool
            ? "纯工具"
            : input.IsMeetingMode
                ? "会议隐藏"
                : input.IsCompanionPaused
                    ? "已暂停"
                    : isStaticFirst
                        ? "静态优先"
                        : "自动";

        string? lastAdjustment = FormatAdjustmentText(input.LastDowngradeReason);
        bool canAutoRetest = isAutoMode && !isPaused && !string.IsNullOrWhiteSpace(lastAdjustment);
        string? nextRetestHint = canAutoRetest ? "下次在空闲时复测" : null;

        string head = isPureTool
            ? "纯工具 · 舞台未启动"
            : $"{modeBadge} · {tierName}";

        string primarySummary = !string.IsNullOrWhiteSpace(lastAdjustment) && !isPureTool
            ? $"{head} / {lastAdjustment}"
            : head;

        string fullSummary = nextRetestHint is not null
            ? $"{primarySummary} / {nextRetestHint}"
            : primarySummary;

        string capDetail = input.IsSoftwareRendering
            ? "静态（软件渲染锁定）"
            : input.UserMaxTier.HasValue
                ? StageQualityGovernor.FormatTierName(input.UserMaxTier.Value)
                : "不限";

        StageSettingsActionState[] actions =
        [
            new StageSettingsActionState(
                StageSettingsActionKind.StaticFirst,
                "静态优先",
                IsEnabled: !isPureTool && !input.IsSoftwareRendering,
                IsActive: !isPureTool && isStaticFirst,
                Detail: input.IsSoftwareRendering ? "软件渲染强制静态" : null),
            new StageSettingsActionState(
                StageSettingsActionKind.Auto,
                "自动",
                IsEnabled: !isPureTool && !input.IsSoftwareRendering,
                IsActive: isAutoMode,
                Detail: isAutoMode ? tierName : null),
            new StageSettingsActionState(
                StageSettingsActionKind.QualityCap,
                "画质上限",
                IsEnabled: !isPureTool && !input.IsSoftwareRendering,
                IsActive: !isPureTool && input.UserMaxTier.HasValue,
                Detail: capDetail),
            new StageSettingsActionState(
                StageSettingsActionKind.Redetect,
                "重新检测",
                IsEnabled: !isPureTool && !input.IsRedetecting && !input.IsMeetingMode,
                IsActive: input.IsRedetecting,
                Detail: input.IsRedetecting ? "检测中" : (input.IsMeetingMode ? "会议模式暂停" : null)),
            new StageSettingsActionState(
                StageSettingsActionKind.PauseCompanion,
                "暂停伴侣",
                IsEnabled: !isPureTool && !input.IsMeetingMode,
                IsActive: !isPureTool && isPaused,
                Detail: input.IsMeetingMode ? "会议模式已自动暂停" : (input.IsCompanionPaused ? "已暂停" : null))
        ];

        return new StageSettingsViewModel(
            ModeBadge: modeBadge,
            CurrentTierName: tierName,
            PrimarySummary: primarySummary,
            FullSummary: fullSummary,
            LastAdjustmentText: lastAdjustment,
            RawDowngradeReason: input.LastDowngradeReason,
            NextRetestHint: nextRetestHint,
            VramBudgetLabel: input.IsVramBudgetUnknown ? "预算未知" : "已归属",
            CurrentTier: input.CurrentTier,
            UserMaxTier: input.UserMaxTier,
            RunState: input.RunState,
            CompanionMode: input.CompanionMode,
            IsAutoMode: isAutoMode,
            IsStaticFirst: !isPureTool && isStaticFirst,
            IsPaused: isPaused,
            IsMeetingMode: input.IsMeetingMode,
            IsSoftwareRendering: input.IsSoftwareRendering,
            IsRedetecting: input.IsRedetecting,
            IsRemoteControlEnabled: input.IsRemoteControlEnabled,
            RemoteControlIndependentSwitch: RemoteControlHasIndependentSwitch,
            Actions: actions);
    }

    private static string? FormatAdjustmentText(string? rawReason)
    {
        if (string.IsNullOrWhiteSpace(rawReason))
            return null;

        string trimmed = rawReason.Trim();
        if (trimmed.Contains("因显存压力调低一档", StringComparison.Ordinal))
            return "上次因显存压力调低一档";

        if (trimmed.StartsWith("上次", StringComparison.Ordinal))
            return trimmed;

        return "上次" + trimmed;
    }

    private static bool IsBlockedDuringMeeting(CompanionCapability capability) => capability is
        CompanionCapability.Stage3D or
        CompanionCapability.GpuBenchmark or
        CompanionCapability.Perception or
        CompanionCapability.Voice or
        CompanionCapability.AutoVoice or
        CompanionCapability.StatusAndExpressions or
        CompanionCapability.BasicLocalMotion or
        CompanionCapability.FullscreenPerformance or
        CompanionCapability.ScreenSampling or
        CompanionCapability.UserTriggeredAction or
        CompanionCapability.SensorInput or
        CompanionCapability.ForgeImportEditExport;

    private static CapabilityDecision EvaluatePureTool(CompanionCapability capability) => capability switch
    {
        CompanionCapability.Stage3D or CompanionCapability.GpuBenchmark =>
            Deny(capability, false, "纯工具模式禁用 3D 舞台与显卡测速。"),
        CompanionCapability.CompanionInference =>
            Deny(capability, false, "纯工具模式禁用伴侣推理。"),
        CompanionCapability.Perception or CompanionCapability.SensorInput or CompanionCapability.ScreenSampling =>
            Deny(capability, false, "纯工具模式禁用桌面与传感器感知。"),
        CompanionCapability.Voice or CompanionCapability.AutoVoice =>
            Deny(capability, false, "纯工具模式禁用语音功能。"),
        _ => Deny(capability, false, "纯工具模式仅保留原有工作流、文字摘要与手动操作。")
    };

    private static CapabilityDecision EvaluateQuietCompanion(CompanionCapability capability) => capability switch
    {
        CompanionCapability.Stage3D or
        CompanionCapability.GpuBenchmark or
        CompanionCapability.StatusAndExpressions or
        CompanionCapability.BasicLocalMotion or
        CompanionCapability.WorkIntegration => Allow(capability),

        CompanionCapability.AutoVoice or CompanionCapability.Voice =>
            Deny(capability, false, "安静伴侣模式禁用自动语音与语音播报。"),
        CompanionCapability.FullscreenPerformance =>
            Deny(capability, false, "安静伴侣模式禁用全屏演出。"),
        CompanionCapability.ScreenSampling or CompanionCapability.Perception or CompanionCapability.SensorInput =>
            Deny(capability, false, "安静伴侣模式禁用屏幕采样与传感器感知。"),
        CompanionCapability.CompanionInference =>
            Deny(capability, false, "安静伴侣模式仅保留状态、表情与少量本地动作，不启动伴侣推理。"),
        CompanionCapability.ToolWrite =>
            Deny(capability, false, "安静伴侣模式禁用工具写入。"),
        CompanionCapability.DataEgress =>
            Deny(capability, false, "安静伴侣模式禁用资料外发。"),
        CompanionCapability.ForgeImportEditExport or
        CompanionCapability.CloudGeneration or
        CompanionCapability.CommunityPublish =>
            Deny(capability, false, "安静伴侣模式不启动创作与发布组件。"),
        _ => Deny(capability, false, "安静伴侣模式仅保留状态、表情与少量本地动作。")
    };

    private static CapabilityDecision EvaluateInteractiveCompanion(
        CompanionCapability capability,
        CompanionExplicitConsents consents) => capability switch
    {
        CompanionCapability.Stage3D or
        CompanionCapability.GpuBenchmark or
        CompanionCapability.CompanionInference or
        CompanionCapability.StatusAndExpressions or
        CompanionCapability.BasicLocalMotion or
        CompanionCapability.FullscreenPerformance or
        CompanionCapability.AutoVoice or
        CompanionCapability.UserTriggeredAction or
        CompanionCapability.OutfitCustomization or
        CompanionCapability.WorkIntegration => Allow(capability),

        CompanionCapability.SensorInput or CompanionCapability.Perception =>
            consents.SensorsConsented
                ? Allow(capability)
                : Deny(capability, true, "互动伴侣模式禁止未单独同意的传感器与感知能力。"),
        CompanionCapability.ScreenSampling =>
            consents.ScreenSamplingConsented
                ? Allow(capability)
                : Deny(capability, true, "屏幕采样需要单独显式授权单窗陪看。"),
        CompanionCapability.Voice =>
            consents.VoiceInputConsented
                ? Allow(capability)
                : Deny(capability, true, "语音输入需要单独授权麦克风。"),
        CompanionCapability.ToolWrite =>
            consents.ToolWriteConsented
                ? Allow(capability)
                : Deny(capability, true, "互动伴侣模式禁止未单独同意的工具写入。"),
        CompanionCapability.DataEgress =>
            consents.DataEgressConsented
                ? Allow(capability)
                : Deny(capability, true, "互动伴侣模式禁止未单独同意的资料外发。"),
        CompanionCapability.ForgeImportEditExport or
        CompanionCapability.CloudGeneration or
        CompanionCapability.CommunityPublish =>
            Deny(capability, false, "请切换到创作模式以使用导入、编辑、导出或发布能力。"),
        _ => Deny(capability, false, "当前模式未开放该能力。")
    };

    private static CapabilityDecision EvaluateCreator(
        CompanionCapability capability,
        CompanionExplicitConsents consents) => capability switch
    {
        CompanionCapability.ForgeImportEditExport => Allow(capability),
        CompanionCapability.CloudGeneration =>
            consents.CloudGenerationEnabled
                ? Allow(capability)
                : Deny(capability, true, "创作模式禁止未明确启用的云端生成。"),
        CompanionCapability.CommunityPublish =>
            consents.CommunityPublishEnabled
                ? Allow(capability)
                : Deny(capability, true, "创作模式禁止未明确启用的社区发布。"),
        _ => EvaluateInteractiveCompanion(capability, consents)
    };

    private static CapabilityDecision Allow(CompanionCapability capability) =>
        new(capability, IsAllowed: true, RequiresExplicitConsent: false, DenyReason: null);

    private static CapabilityDecision Deny(CompanionCapability capability, bool requiresConsent, string reason) =>
        new(capability, IsAllowed: false, RequiresExplicitConsent: requiresConsent, DenyReason: reason);
}

internal enum StageSettingsActionKind
{
    StaticFirst = 0,
    Auto = 1,
    QualityCap = 2,
    Redetect = 3,
    PauseCompanion = 4
}

internal sealed record StageSettingsActionState(
    StageSettingsActionKind Kind,
    string Label,
    bool IsEnabled,
    bool IsActive,
    string? Detail = null);

internal readonly record struct StageSettingsInput(
    StageQualityTier CurrentTier,
    StageQualityTier? UserMaxTier,
    StageRunState RunState,
    string? LastDowngradeReason,
    bool IsSoftwareRendering = false,
    CompanionMode CompanionMode = CompanionMode.InteractiveCompanion,
    bool IsCompanionPaused = false,
    bool IsMeetingMode = false,
    bool IsRedetecting = false,
    bool IsVramBudgetUnknown = false,
    bool IsRemoteControlEnabled = false);

internal sealed record StageSettingsViewModel(
    string ModeBadge,
    string CurrentTierName,
    string PrimarySummary,
    string FullSummary,
    string? LastAdjustmentText,
    string? RawDowngradeReason,
    string? NextRetestHint,
    string VramBudgetLabel,
    StageQualityTier CurrentTier,
    StageQualityTier? UserMaxTier,
    StageRunState RunState,
    CompanionMode CompanionMode,
    bool IsAutoMode,
    bool IsStaticFirst,
    bool IsPaused,
    bool IsMeetingMode,
    bool IsSoftwareRendering,
    bool IsRedetecting,
    bool IsRemoteControlEnabled,
    bool RemoteControlIndependentSwitch,
    IReadOnlyList<StageSettingsActionState> Actions)
{
    public StageSettingsActionState GetAction(StageSettingsActionKind kind)
    {
        for (int i = 0; i < Actions.Count; i++)
        {
            if (Actions[i].Kind == kind)
                return Actions[i];
        }
        throw new KeyNotFoundException($"Missing stage settings action: {kind}");
    }
}

internal enum MeetingEventDisposition
{
    PassThrough = 0,
    IgnoredStale = 1,
    SuppressedAndDiscarded = 2,
    SuppressedAndTrackedPendingApproval = 3
}

internal readonly record struct MeetingEventReceipt(
    MeetingEventDisposition Disposition,
    bool ShouldDeliverImmediately,
    bool IsSuppressed,
    bool IsDiscarded,
    int SuppressedCountInMeeting);

internal readonly record struct MeetingModeSnapshot(
    bool IsActive,
    bool HideCharacter,
    bool HideForgeOverlay,
    bool HideSensitiveBubbles,
    bool StopCompanionCapture,
    bool StopVoice,
    bool RemoteControlEnabled,
    bool RemoteControlControlledSeparately,
    DateTime? EnteredUtc,
    int SuppressedEventCount,
    int DiscardedEventCount,
    string? Reason);

internal sealed record PendingApprovalSummary(
    string Tool,
    string WorkspaceAlias,
    string SessionId,
    string TurnId,
    long Seq,
    string? ToolName,
    string? Summary,
    DateTime ObservedUtc,
    DateTime? ExpiresAtUtc);

internal sealed record MeetingExitSummary(
    bool WasActive,
    DateTime ExitedUtc,
    int SuppressedEventCount,
    int DiscardedEventCount,
    int ReplayedBacklogCount,
    int PendingApprovalCount,
    PendingApprovalSummary? LatestPendingApproval,
    IReadOnlyList<PendingApprovalSummary> PendingApprovals);

/// <summary>
/// Meeting / presentation mode controller (<c>00 §2</c>).
/// Immediately hides character, Forge overlays, and sensitive bubbles, and stops companion
/// capture and voice without altering the independent remote control switch.
/// Events arriving during a meeting are suppressed/discarded and never replayed in a burst on exit;
/// only the latest still-pending, unexpired external approval summary is surfaced upon exit.
/// </summary>
internal sealed class MeetingModeController
{
    private readonly record struct SessionKey(string Tool, string SessionId);
    private readonly record struct TurnKey(string Tool, string SessionId, string TurnId);

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly Dictionary<SessionKey, PendingApprovalSummary> _pendingApprovals = new();
    private readonly Dictionary<TurnKey, long> _lastSeqByTurn = new();

    private bool _isActive;
    private bool _remoteControlEnabled;
    private DateTime? _enteredUtc;
    private string? _reason;
    private int _suppressedCount;
    private int _discardedCount;

    public MeetingModeController(Func<DateTime>? utcNow = null, bool initialRemoteControlEnabled = false)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _remoteControlEnabled = initialRemoteControlEnabled;
    }

    public event Action<MeetingModeSnapshot>? StateChanged;

    public bool IsActive
    {
        get { lock (_gate) return _isActive; }
    }

    public bool RemoteControlEnabled
    {
        get { lock (_gate) return _remoteControlEnabled; }
    }

    public MeetingModeSnapshot GetSnapshot()
    {
        lock (_gate)
            return BuildSnapshotLocked();
    }

    /// <summary>
    /// Updates the independent remote control master switch indicator without toggling meeting mode.
    /// </summary>
    public MeetingModeSnapshot SetRemoteControlEnabled(bool enabled)
    {
        MeetingModeSnapshot snapshot;
        bool changed;
        lock (_gate)
        {
            changed = _remoteControlEnabled != enabled;
            _remoteControlEnabled = enabled;
            snapshot = BuildSnapshotLocked();
        }
        if (changed)
            StateChanged?.Invoke(snapshot);
        return snapshot;
    }

    public MeetingModeSnapshot Enter(string? reason = null, DateTime? nowUtc = null)
    {
        DateTime ts = nowUtc ?? _utcNow();
        MeetingModeSnapshot snapshot;
        bool changed;
        lock (_gate)
        {
            if (_isActive)
                return BuildSnapshotLocked();

            _isActive = true;
            _enteredUtc = ts;
            _reason = string.IsNullOrWhiteSpace(reason) ? "用户开启会议/演示模式" : reason.Trim();
            _suppressedCount = 0;
            _discardedCount = 0;
            changed = true;
            snapshot = BuildSnapshotLocked();
        }

        if (changed)
            StateChanged?.Invoke(snapshot);
        return snapshot;
    }

    public MeetingExitSummary Exit(DateTime? nowUtc = null)
    {
        DateTime ts = nowUtc ?? _utcNow();
        MeetingModeSnapshot snapshot;
        MeetingExitSummary summary;
        bool changed;

        lock (_gate)
        {
            PruneExpiredApprovalsLocked(ts);
            var pending = _pendingApprovals.Values
                .OrderByDescending(p => p.ObservedUtc)
                .ThenByDescending(p => p.Seq)
                .ToArray();

            if (!_isActive)
            {
                return new MeetingExitSummary(
                    WasActive: false,
                    ExitedUtc: ts,
                    SuppressedEventCount: 0,
                    DiscardedEventCount: 0,
                    ReplayedBacklogCount: 0,
                    PendingApprovalCount: pending.Length,
                    LatestPendingApproval: pending.Length > 0 ? pending[0] : null,
                    PendingApprovals: pending);
            }

            summary = new MeetingExitSummary(
                WasActive: true,
                ExitedUtc: ts,
                SuppressedEventCount: _suppressedCount,
                DiscardedEventCount: _discardedCount,
                ReplayedBacklogCount: 0,
                PendingApprovalCount: pending.Length,
                LatestPendingApproval: pending.Length > 0 ? pending[0] : null,
                PendingApprovals: pending);

            _isActive = false;
            _enteredUtc = null;
            _reason = null;
            _suppressedCount = 0;
            _discardedCount = 0;
            changed = true;
            snapshot = BuildSnapshotLocked();
        }

        if (changed)
            StateChanged?.Invoke(snapshot);
        return summary;
    }

    /// <summary>
    /// Filters an incoming trusted task event. During a meeting every event is suppressed from
    /// immediate delivery and never queued for replay; only still-unresolved external approvals
    /// update the latest pending approval slot so exit shows only what still needs user action.
    /// </summary>
    public MeetingEventReceipt SubmitEvent(in CompanionTaskEvent ev, DateTime? nowUtc = null)
    {
        DateTime ts = nowUtc ?? _utcNow();
        string normTool = NormalizeKey(ev.Tool);
        string normSession = NormalizeKey(ev.SessionId);
        string normTurn = NormalizeKey(ev.TurnId);

        lock (_gate)
        {
            if (normTool.Length > 0 && normSession.Length > 0)
            {
                var turnKey = new TurnKey(normTool, normSession, normTurn);
                if (_lastSeqByTurn.TryGetValue(turnKey, out long lastSeq) && ev.Seq <= lastSeq)
                {
                    return new MeetingEventReceipt(
                        Disposition: MeetingEventDisposition.IgnoredStale,
                        ShouldDeliverImmediately: false,
                        IsSuppressed: _isActive,
                        IsDiscarded: true,
                        SuppressedCountInMeeting: _suppressedCount);
                }

                _lastSeqByTurn[turnKey] = ev.Seq;
                TrimSeqTableLocked(turnKey);

                var sessionKey = new SessionKey(normTool, normSession);
                if (ev.Status == CompanionTaskStatus.AwaitingApproval)
                {
                    bool alreadyExpired = ev.ExpiresAtUtc.HasValue && ev.ExpiresAtUtc.Value <= ts;
                    if (alreadyExpired)
                    {
                        _pendingApprovals.Remove(sessionKey);
                    }
                    else
                    {
                        _pendingApprovals[sessionKey] = new PendingApprovalSummary(
                            Tool: ev.Tool.Trim(),
                            WorkspaceAlias: string.IsNullOrWhiteSpace(ev.WorkspaceAlias) ? "default" : ev.WorkspaceAlias.Trim(),
                            SessionId: ev.SessionId.Trim(),
                            TurnId: (ev.TurnId ?? string.Empty).Trim(),
                            Seq: ev.Seq,
                            ToolName: ev.ToolName,
                            Summary: ev.Summary,
                            ObservedUtc: ev.ObservedUtc,
                            ExpiresAtUtc: ev.ExpiresAtUtc);
                    }
                }
                else
                {
                    // Any non-approval status update (Running/Succeeded/Failed/Idle/Unknown) clears prior approval wait.
                    _pendingApprovals.Remove(sessionKey);
                }
            }

            if (!_isActive)
            {
                return new MeetingEventReceipt(
                    Disposition: MeetingEventDisposition.PassThrough,
                    ShouldDeliverImmediately: true,
                    IsSuppressed: false,
                    IsDiscarded: false,
                    SuppressedCountInMeeting: 0);
            }

            _suppressedCount++;
            if (ev.Status == CompanionTaskStatus.AwaitingApproval
                && normTool.Length > 0
                && normSession.Length > 0
                && !(ev.ExpiresAtUtc.HasValue && ev.ExpiresAtUtc.Value <= ts))
            {
                return new MeetingEventReceipt(
                    Disposition: MeetingEventDisposition.SuppressedAndTrackedPendingApproval,
                    ShouldDeliverImmediately: false,
                    IsSuppressed: true,
                    IsDiscarded: false,
                    SuppressedCountInMeeting: _suppressedCount);
            }

            _discardedCount++;
            return new MeetingEventReceipt(
                Disposition: MeetingEventDisposition.SuppressedAndDiscarded,
                ShouldDeliverImmediately: false,
                IsSuppressed: true,
                IsDiscarded: true,
                SuppressedCountInMeeting: _suppressedCount);
        }
    }

    public bool MarkApprovalResolved(string tool, string sessionId)
    {
        var key = new SessionKey(NormalizeKey(tool), NormalizeKey(sessionId));
        lock (_gate)
            return _pendingApprovals.Remove(key);
    }

    public IReadOnlyList<PendingApprovalSummary> GetPendingApprovals(DateTime? nowUtc = null)
    {
        DateTime ts = nowUtc ?? _utcNow();
        lock (_gate)
        {
            PruneExpiredApprovalsLocked(ts);
            return _pendingApprovals.Values
                .OrderByDescending(p => p.ObservedUtc)
                .ThenByDescending(p => p.Seq)
                .ToArray();
        }
    }

    private void PruneExpiredApprovalsLocked(DateTime nowUtc)
    {
        if (_pendingApprovals.Count == 0)
            return;

        List<SessionKey>? expired = null;
        foreach (var kv in _pendingApprovals)
        {
            if (kv.Value.ExpiresAtUtc.HasValue && kv.Value.ExpiresAtUtc.Value <= nowUtc)
            {
                expired ??= new List<SessionKey>(2);
                expired.Add(kv.Key);
            }
        }

        if (expired is not null)
        {
            for (int i = 0; i < expired.Count; i++)
                _pendingApprovals.Remove(expired[i]);
        }
    }

    private void TrimSeqTableLocked(TurnKey keep)
    {
        const int maxEntries = 512;
        if (_lastSeqByTurn.Count <= maxEntries)
            return;

        var activeSessions = new HashSet<SessionKey>(_pendingApprovals.Keys);
        var toRemove = _lastSeqByTurn.Keys
            .Where(k => !activeSessions.Contains(new SessionKey(k.Tool, k.SessionId)) && k != keep)
            .Take(maxEntries / 2)
            .ToArray();

        for (int i = 0; i < toRemove.Length; i++)
            _lastSeqByTurn.Remove(toRemove[i]);
    }

    private MeetingModeSnapshot BuildSnapshotLocked() => new(
        IsActive: _isActive,
        HideCharacter: _isActive,
        HideForgeOverlay: _isActive,
        HideSensitiveBubbles: _isActive,
        StopCompanionCapture: _isActive,
        StopVoice: _isActive,
        RemoteControlEnabled: _remoteControlEnabled,
        RemoteControlControlledSeparately: CompanionModePolicy.RemoteControlHasIndependentSwitch,
        EnteredUtc: _enteredUtc,
        SuppressedEventCount: _suppressedCount,
        DiscardedEventCount: _discardedCount,
        Reason: _reason);

    private static string NormalizeKey(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();
}
