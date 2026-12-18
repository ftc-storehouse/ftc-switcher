using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Forge;

internal enum ForgeEditErrorCode
{
    None = 0,
    LockedTrackReadOnly = 1,
    InvalidTimeRange = 2,
    InvalidIdentifier = 3,
    DuplicateItemId = 4,
    ItemNotFound = 5,
    EmptyCompositeCommand = 6,
    NothingToUndo = 7,
    NothingToRedo = 8,
    ProjectNotFound = 9,
    InvalidImportPayload = 10
}

/// <summary>
/// Explicit read-only template for the 6 locked tracks in the Forge first-edition 3-track editor
/// (per 02-角色与演出制作规范 §4 and 06-执行补丁与合并决议 P-03).
/// Only Motion, Vfx, and Camera are editable; Expression, Weapon, Lighting, Time,
/// DesktopInteraction, and Audio are populated from this immutable template.
/// </summary>
internal sealed record ForgeLockedTrackTemplate(
    string TemplateId,
    string DisplayName,
    string Description,
    IReadOnlyList<ExpressionTrackSegment> Expression,
    IReadOnlyList<WeaponTrackSegment> Weapon,
    IReadOnlyList<LightingTrackSegment> Lighting,
    IReadOnlyList<TimeTrackSegment> Time,
    IReadOnlyList<DesktopInteractionSegment> DesktopInteraction,
    IReadOnlyList<AudioTrackCue> Audio)
{
    public ForgeLockedTrackTemplate Snapshot() => new(
        TemplateId: TemplateId,
        DisplayName: DisplayName,
        Description: Description,
        Expression: Expression.ToArray(),
        Weapon: Weapon.ToArray(),
        Lighting: Lighting.ToArray(),
        Time: Time.ToArray(),
        DesktopInteraction: DesktopInteraction.ToArray(),
        Audio: Audio.ToArray());
}

internal static class ForgeLockedTrackTemplateCatalog
{
    public static readonly IReadOnlySet<NineTrackKind> EditableTracks = NineTrackWork.ForgeFirstEditionEditableTracks;

    public static readonly IReadOnlySet<NineTrackKind> LockedTracks = new HashSet<NineTrackKind>
    {
        NineTrackKind.Expression,
        NineTrackKind.Weapon,
        NineTrackKind.Lighting,
        NineTrackKind.Time,
        NineTrackKind.DesktopInteraction,
        NineTrackKind.Audio
    };

    public static bool IsTrackEditable(NineTrackKind track) => EditableTracks.Contains(track);

    public static ForgeLockedTrackTemplate CreateDawnCanonicalTemplate()
    {
        var dawn = FtcsUpgradeMapper.CreateDawnUltimateWork();
        return new ForgeLockedTrackTemplate(
            TemplateId: "template:dawn_canonical",
            DisplayName: "《一羽破晓》标准六轨只读模板",
            Description: "锁定表情、白羽化刀、舞台光照、2.92s 顿帧、合成天空平面与环境/命中双声部音频。",
            Expression: dawn.Expression.ToArray(),
            Weapon: dawn.Weapon.ToArray(),
            Lighting: dawn.Lighting.ToArray(),
            Time: dawn.Time.ToArray(),
            DesktopInteraction: dawn.DesktopInteraction.ToArray(),
            Audio: dawn.Audio.ToArray());
    }

    public static ForgeLockedTrackTemplate CreateMinimalSafeTemplate(
        long durationUs,
        long? impactUs = null,
        string keyLightHex = "#63D9E7",
        string rimLightHex = "#E9C782")
    {
        long safeDuration = Math.Max(1L, durationUs);
        long resolvedImpact = impactUs is long imp
            ? Math.Clamp(imp, 0L, Math.Max(0L, safeDuration - 1L))
            : safeDuration / 2L;

        var expressions = safeDuration >= 400_000L
            ? new[]
            {
                new ExpressionTrackSegment(
                    "tpl_blink",
                    Math.Min(150_000L, safeDuration - 1L),
                    Math.Min(330_000L, safeDuration),
                    "blink",
                    1f,
                    ExpressionBlendMode.Override)
            }
            : Array.Empty<ExpressionTrackSegment>();

        var lighting = new[]
        {
            new LightingTrackSegment(
                "tpl_light_stage",
                0L,
                safeDuration,
                string.IsNullOrWhiteSpace(keyLightHex) ? "#63D9E7" : keyLightHex.Trim(),
                string.IsNullOrWhiteSpace(rimLightHex) ? "#E9C782" : rimLightHex.Trim(),
                Exposure: 1f,
                BackdropBrightness: 0.95f,
                StageOnly: true,
                IsFlash: false,
                DisableFlashWhenReducedMotion: true)
        };

        var audio = new[]
        {
            new AudioTrackCue(
                "tpl_audio_impact",
                resolvedImpact,
                safeDuration,
                "builtin:KatanaSlash",
                AudioBusKind.Impact,
                MarkerRef: "impact",
                Volume01: 0.9f,
                StopOnCancel: true)
        };

        return new ForgeLockedTrackTemplate(
            TemplateId: "template:minimal_safe",
            DisplayName: "轻量安全六轨只读模板",
            Description: "提供基础眨眼、仅舞台光照与单次命中音效；无武器/顿帧/桌面交互覆盖。",
            Expression: expressions,
            Weapon: Array.Empty<WeaponTrackSegment>(),
            Lighting: lighting,
            Time: Array.Empty<TimeTrackSegment>(),
            DesktopInteraction: Array.Empty<DesktopInteractionSegment>(),
            Audio: audio);
    }

    public static ForgeLockedTrackTemplate FromExistingWork(
        NineTrackWork work,
        string templateId,
        string displayName,
        string description)
    {
        ArgumentNullException.ThrowIfNull(work);
        return new ForgeLockedTrackTemplate(
            TemplateId: string.IsNullOrWhiteSpace(templateId) ? "template:imported" : templateId.Trim(),
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? "导入锁定六轨模板" : displayName.Trim(),
            Description: description ?? string.Empty,
            Expression: work.Expression.ToArray(),
            Weapon: work.Weapon.ToArray(),
            Lighting: work.Lighting.ToArray(),
            Time: work.Time.ToArray(),
            DesktopInteraction: work.DesktopInteraction.ToArray(),
            Audio: work.Audio.ToArray());
    }
}

internal abstract record ForgeEditCommand
{
    public abstract string Description { get; }
    public abstract IReadOnlySet<NineTrackKind> TargetTracks { get; }
}

internal sealed record AddMotionClipCommand(MotionTrackClip Clip, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Motion };
    public override string Description => Summary ?? $"添加动作片段 {Clip.Id}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record UpdateMotionClipCommand(string ClipId, MotionTrackClip UpdatedClip, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Motion };
    public override string Description => Summary ?? $"更新动作片段 {ClipId}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record RemoveMotionClipCommand(string ClipId, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Motion };
    public override string Description => Summary ?? $"删除动作片段 {ClipId}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record ReplaceMotionTrackCommand(IReadOnlyList<MotionTrackClip> Clips, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Motion };
    public override string Description => Summary ?? $"替换动作轨（{Clips.Count} 段）";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record AddVfxCueCommand(VfxTrackCue Cue, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Vfx };
    public override string Description => Summary ?? $"添加特效片段 {Cue.Id}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record UpdateVfxCueCommand(string CueId, VfxTrackCue UpdatedCue, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Vfx };
    public override string Description => Summary ?? $"更新特效片段 {CueId}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record RemoveVfxCueCommand(string CueId, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Vfx };
    public override string Description => Summary ?? $"删除特效片段 {CueId}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record ReplaceVfxTrackCommand(IReadOnlyList<VfxTrackCue> Cues, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Vfx };
    public override string Description => Summary ?? $"替换特效轨（{Cues.Count} 段）";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record AddCameraSegmentCommand(CameraTrackSegment Segment, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Camera };
    public override string Description => Summary ?? $"添加镜头分镜 {Segment.Id}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record UpdateCameraSegmentCommand(string SegmentId, CameraTrackSegment UpdatedSegment, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Camera };
    public override string Description => Summary ?? $"更新镜头分镜 {SegmentId}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record RemoveCameraSegmentCommand(string SegmentId, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Camera };
    public override string Description => Summary ?? $"删除镜头分镜 {SegmentId}";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record ReplaceCameraTrackCommand(IReadOnlyList<CameraTrackSegment> Segments, string? Summary = null) : ForgeEditCommand
{
    private static readonly IReadOnlySet<NineTrackKind> Tracks = new HashSet<NineTrackKind> { NineTrackKind.Camera };
    public override string Description => Summary ?? $"替换镜头轨（{Segments.Count} 段）";
    public override IReadOnlySet<NineTrackKind> TargetTracks => Tracks;
}

internal sealed record CompositeForgeCommand(IReadOnlyList<ForgeEditCommand> Commands, string? Summary = null) : ForgeEditCommand
{
    public override string Description => Summary ?? $"批量编辑（{Commands.Count} 项）";

    public override IReadOnlySet<NineTrackKind> TargetTracks
    {
        get
        {
            var set = new HashSet<NineTrackKind>();
            if (Commands is not null)
            {
                for (int i = 0; i < Commands.Count; i++)
                {
                    if (Commands[i] is null) continue;
                    foreach (var track in Commands[i].TargetTracks)
                        set.Add(track);
                }
            }
            return set;
        }
    }
}

/// <summary>
/// Explicit command representing an attempt to mutate one of the 6 locked tracks
/// (Expression/Weapon/Lighting/Time/DesktopInteraction/Audio). Always rejected by the
/// first-edition 3-track Forge engine without altering project state.
/// </summary>
internal sealed record LockedTrackMutationAttemptCommand(
    NineTrackKind TargetTrack,
    string OperationDetail,
    string? Summary = null) : ForgeEditCommand
{
    public override string Description => Summary ?? $"尝试修改锁定轨道 {TargetTrack}（{OperationDetail}）";
    public override IReadOnlySet<NineTrackKind> TargetTracks => new HashSet<NineTrackKind> { TargetTrack };
}

internal sealed record ForgeHistoryEntry(
    ForgeEditCommand Command,
    NineTrackWork BeforeWork,
    NineTrackWork AfterWork,
    IReadOnlyList<NineTrackKind> AffectedTracks,
    DateTime AppliedUtc);

internal sealed record ForgeEditResult(
    bool Success,
    ForgeEditErrorCode ErrorCode,
    string Message,
    IReadOnlyList<NineTrackKind> AffectedTracks,
    NineTrackWork CurrentWork,
    int UndoDepth,
    int RedoDepth,
    bool HasUnsavedChanges);

internal sealed record ForgeDowngradeLossItem(
    NineTrackKind? Track,
    string Code,
    string Reason);

internal sealed record ForgeDowngradePreview(
    bool CanLosslesslyDowngrade,
    string? OriginalFtcs1Code,
    int? ManualEquipOrder,
    IReadOnlyList<NineTrackKind> LostTracks,
    IReadOnlyList<ForgeDowngradeLossItem> Losses,
    IReadOnlyList<string> SummaryLines);

internal sealed record ForgeSavedSnapshot(
    string ProjectId,
    int Version,
    int PreviousVersion,
    DateTime SavedUtc,
    string? SaveSummary,
    string LockedTemplateId,
    IReadOnlyList<NineTrackKind> AffectedTracks,
    string WorkDigestSha256,
    NineTrackWork Work,
    ForgeDowngradePreview DowngradeToFtcs1Preview);

/// <summary>
/// Mutable editing session backed by strictly immutable <see cref="NineTrackWork"/> snapshots
/// and immutable <see cref="ImmutableStack{T}"/> Undo/Redo command stacks.
/// Enforces the 3-track editable boundary (Motion / Vfx / Camera) and read-only locked-track template invariants.
/// </summary>
internal sealed class ForgeProjectSession
{
    private readonly List<ForgeSavedSnapshot> _snapshots = new();
    private ImmutableStack<ForgeHistoryEntry> _undoStack = ImmutableStack<ForgeHistoryEntry>.Empty;
    private ImmutableStack<ForgeHistoryEntry> _redoStack = ImmutableStack<ForgeHistoryEntry>.Empty;
    private int _undoDepth;
    private int _redoDepth;

    public string ProjectId { get; }
    public ForgeLockedTrackTemplate LockedTemplate { get; }
    public NineTrackWork CurrentWork { get; private set; }
    public NineTrackWork LastSavedWork { get; private set; }
    public int SavedVersion { get; private set; }
    public string? OriginalFtcs1Code { get; }
    public int? ManualEquipOrder { get; }
    public bool ImportedFromFtcs1 { get; }
    public bool UseLegacyPlayerByDefault { get; private set; }

    public IReadOnlySet<NineTrackKind> EditableTracks => ForgeLockedTrackTemplateCatalog.EditableTracks;
    public IReadOnlySet<NineTrackKind> LockedTracks => ForgeLockedTrackTemplateCatalog.LockedTracks;
    public ImmutableStack<ForgeHistoryEntry> UndoStack => _undoStack;
    public ImmutableStack<ForgeHistoryEntry> RedoStack => _redoStack;
    public int UndoDepth => _undoDepth;
    public int RedoDepth => _redoDepth;
    public bool CanUndo => _undoDepth > 0;
    public bool CanRedo => _redoDepth > 0;
    public IReadOnlyList<ForgeSavedSnapshot> SavedSnapshots => _snapshots.AsReadOnly();
    public IReadOnlyList<NineTrackKind> PendingAffectedTracks => ForgeProjectStore.ComputeChangedTracks(LastSavedWork, CurrentWork);
    public bool HasUnsavedChanges => PendingAffectedTracks.Count > 0;

    internal ForgeProjectSession(
        string projectId,
        NineTrackWork initialWork,
        ForgeLockedTrackTemplate lockedTemplate,
        string? originalFtcs1Code = null,
        int? manualEquipOrder = null,
        bool importedFromFtcs1 = false,
        bool useLegacyPlayerByDefault = false,
        int initialVersion = 1,
        string? initialSaveSummary = "初始版本")
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("项目 ID 不能为空。", nameof(projectId));
        ArgumentNullException.ThrowIfNull(initialWork);
        ArgumentNullException.ThrowIfNull(lockedTemplate);

        ProjectId = projectId.Trim();
        LockedTemplate = lockedTemplate.Snapshot();
        OriginalFtcs1Code = string.IsNullOrWhiteSpace(originalFtcs1Code) ? initialWork.LegacySourceCode : originalFtcs1Code.Trim();
        ManualEquipOrder = manualEquipOrder ?? initialWork.ManualEquipOrder;
        ImportedFromFtcs1 = importedFromFtcs1;
        UseLegacyPlayerByDefault = useLegacyPlayerByDefault;

        var boundWork = ForgeProjectStore.BindLockedTemplate(initialWork, LockedTemplate, OriginalFtcs1Code, ManualEquipOrder);
        CurrentWork = boundWork;
        LastSavedWork = boundWork;
        SavedVersion = Math.Max(1, initialVersion);

        var initialSnapshot = new ForgeSavedSnapshot(
            ProjectId: ProjectId,
            Version: SavedVersion,
            PreviousVersion: 0,
            SavedUtc: DateTime.UtcNow,
            SaveSummary: initialSaveSummary,
            LockedTemplateId: LockedTemplate.TemplateId,
            AffectedTracks: Array.Empty<NineTrackKind>(),
            WorkDigestSha256: ForgeProjectStore.ComputeWorkDigestSha256(boundWork),
            Work: boundWork,
            DowngradeToFtcs1Preview: ForgeProjectStore.AnalyzeDowngradeToFtcs1(boundWork, OriginalFtcs1Code, ManualEquipOrder));
        _snapshots.Add(initialSnapshot);
    }

    public bool IsTrackEditable(NineTrackKind track) => ForgeLockedTrackTemplateCatalog.IsTrackEditable(track);

    public ForgeEditResult Execute(ForgeEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var blockedTracks = command.TargetTracks
            .Where(t => !ForgeLockedTrackTemplateCatalog.IsTrackEditable(t))
            .OrderBy(t => (int)t)
            .ToArray();

        if (blockedTracks.Length > 0)
        {
            string names = string.Join(", ", blockedTracks);
            return new ForgeEditResult(
                Success: false,
                ErrorCode: ForgeEditErrorCode.LockedTrackReadOnly,
                Message: $"工坊首版仅开放动作(Motion)、特效(Vfx)、镜头(Camera)三轨编辑；锁定轨道 [{names}] 由只读模板 {LockedTemplate.TemplateId} 填充，拒绝越界修改。",
                AffectedTracks: Array.Empty<NineTrackKind>(),
                CurrentWork: CurrentWork,
                UndoDepth: _undoDepth,
                RedoDepth: _redoDepth,
                HasUnsavedChanges: HasUnsavedChanges);
        }

        if (command is LockedTrackMutationAttemptCommand)
        {
            return new ForgeEditResult(
                Success: false,
                ErrorCode: ForgeEditErrorCode.LockedTrackReadOnly,
                Message: $"拒绝越界修改轨道：请通过标准三轨编辑命令修改可编辑轨道。",
                AffectedTracks: Array.Empty<NineTrackKind>(),
                CurrentWork: CurrentWork,
                UndoDepth: _undoDepth,
                RedoDepth: _redoDepth,
                HasUnsavedChanges: HasUnsavedChanges);
        }

        var before = CurrentWork;
        if (!TryApplyCommand(before, command, out var after, out var errCode, out var errMessage))
        {
            return new ForgeEditResult(
                Success: false,
                ErrorCode: errCode,
                Message: errMessage,
                AffectedTracks: Array.Empty<NineTrackKind>(),
                CurrentWork: CurrentWork,
                UndoDepth: _undoDepth,
                RedoDepth: _redoDepth,
                HasUnsavedChanges: HasUnsavedChanges);
        }

        // Defense-in-depth: guarantee the 6 locked tracks never drifted from the read-only template.
        if (!ForgeProjectStore.AreLockedTracksIdentical(before, after)
            || !ForgeProjectStore.MatchesLockedTemplate(after, LockedTemplate))
        {
            return new ForgeEditResult(
                Success: false,
                ErrorCode: ForgeEditErrorCode.LockedTrackReadOnly,
                Message: "检测到锁定轨道越界变更，已阻断并保留原状态。",
                AffectedTracks: Array.Empty<NineTrackKind>(),
                CurrentWork: CurrentWork,
                UndoDepth: _undoDepth,
                RedoDepth: _redoDepth,
                HasUnsavedChanges: HasUnsavedChanges);
        }

        var affected = ForgeProjectStore.ComputeChangedTracks(before, after);
        var entry = new ForgeHistoryEntry(command, before, after, affected, DateTime.UtcNow);
        _undoStack = _undoStack.Push(entry);
        _undoDepth++;
        _redoStack = ImmutableStack<ForgeHistoryEntry>.Empty;
        _redoDepth = 0;
        CurrentWork = after;

        return new ForgeEditResult(
            Success: true,
            ErrorCode: ForgeEditErrorCode.None,
            Message: $"已执行：{command.Description}",
            AffectedTracks: affected,
            CurrentWork: CurrentWork,
            UndoDepth: _undoDepth,
            RedoDepth: _redoDepth,
            HasUnsavedChanges: HasUnsavedChanges);
    }

    public ForgeEditResult Undo()
    {
        if (_undoStack.IsEmpty)
        {
            return new ForgeEditResult(
                Success: false,
                ErrorCode: ForgeEditErrorCode.NothingToUndo,
                Message: "当前没有可撤销的编辑操作。",
                AffectedTracks: Array.Empty<NineTrackKind>(),
                CurrentWork: CurrentWork,
                UndoDepth: _undoDepth,
                RedoDepth: _redoDepth,
                HasUnsavedChanges: HasUnsavedChanges);
        }

        _undoStack = _undoStack.Pop(out var entry);
        _undoDepth--;
        _redoStack = _redoStack.Push(entry);
        _redoDepth++;

        var prev = CurrentWork;
        CurrentWork = entry.BeforeWork;
        var revertedTracks = ForgeProjectStore.ComputeChangedTracks(prev, CurrentWork);

        return new ForgeEditResult(
            Success: true,
            ErrorCode: ForgeEditErrorCode.None,
            Message: $"已撤销：{entry.Command.Description}",
            AffectedTracks: revertedTracks,
            CurrentWork: CurrentWork,
            UndoDepth: _undoDepth,
            RedoDepth: _redoDepth,
            HasUnsavedChanges: HasUnsavedChanges);
    }

    public ForgeEditResult Redo()
    {
        if (_redoStack.IsEmpty)
        {
            return new ForgeEditResult(
                Success: false,
                ErrorCode: ForgeEditErrorCode.NothingToRedo,
                Message: "当前没有可重做的编辑操作。",
                AffectedTracks: Array.Empty<NineTrackKind>(),
                CurrentWork: CurrentWork,
                UndoDepth: _undoDepth,
                RedoDepth: _redoDepth,
                HasUnsavedChanges: HasUnsavedChanges);
        }

        _redoStack = _redoStack.Pop(out var entry);
        _redoDepth--;
        _undoStack = _undoStack.Push(entry);
        _undoDepth++;

        var prev = CurrentWork;
        CurrentWork = entry.AfterWork;
        var reappliedTracks = ForgeProjectStore.ComputeChangedTracks(prev, CurrentWork);

        return new ForgeEditResult(
            Success: true,
            ErrorCode: ForgeEditErrorCode.None,
            Message: $"已重做：{entry.Command.Description}",
            AffectedTracks: reappliedTracks,
            CurrentWork: CurrentWork,
            UndoDepth: _undoDepth,
            RedoDepth: _redoDepth,
            HasUnsavedChanges: HasUnsavedChanges);
    }

    /// <summary>
    /// Persists an immutable version-incremented snapshot and returns the exact list of tracks
    /// modified since the previous saved version (per 02-角色与演出制作规范 §4).
    /// </summary>
    public ForgeSavedSnapshot Save(string? summary = null)
    {
        var affected = ForgeProjectStore.ComputeChangedTracks(LastSavedWork, CurrentWork);
        int previousVersion = SavedVersion;
        int nextVersion = SavedVersion + 1;

        var finalizedWork = ForgeProjectStore.CloneWorkImmutable(CurrentWork) with
        {
            IsReadOnlyUpgrade = false,
            LegacySourceCode = OriginalFtcs1Code,
            ManualEquipOrder = ManualEquipOrder
        };

        if (affected.Count > 0)
            UseLegacyPlayerByDefault = false;

        CurrentWork = finalizedWork;
        LastSavedWork = finalizedWork;
        SavedVersion = nextVersion;

        var snapshot = new ForgeSavedSnapshot(
            ProjectId: ProjectId,
            Version: nextVersion,
            PreviousVersion: previousVersion,
            SavedUtc: DateTime.UtcNow,
            SaveSummary: summary,
            LockedTemplateId: LockedTemplate.TemplateId,
            AffectedTracks: affected,
            WorkDigestSha256: ForgeProjectStore.ComputeWorkDigestSha256(finalizedWork),
            Work: finalizedWork,
            DowngradeToFtcs1Preview: ForgeProjectStore.AnalyzeDowngradeToFtcs1(finalizedWork, OriginalFtcs1Code, ManualEquipOrder));

        _snapshots.Add(snapshot);
        return snapshot;
    }

    public ForgeDowngradePreview PreviewDowngradeToFtcs1() =>
        ForgeProjectStore.AnalyzeDowngradeToFtcs1(CurrentWork, OriginalFtcs1Code, ManualEquipOrder);

    public ForgeSavedSnapshot? GetSnapshot(int version) =>
        _snapshots.FirstOrDefault(s => s.Version == version);

    public IReadOnlyList<NineTrackKind> DiffTracksSinceVersion(int fromVersion)
    {
        var snap = GetSnapshot(fromVersion);
        if (snap is null) return Array.Empty<NineTrackKind>();
        return ForgeProjectStore.ComputeChangedTracks(snap.Work, CurrentWork);
    }

    private bool TryApplyCommand(
        NineTrackWork current,
        ForgeEditCommand command,
        out NineTrackWork next,
        out ForgeEditErrorCode errorCode,
        out string errorMessage)
    {
        next = current;
        errorCode = ForgeEditErrorCode.None;
        errorMessage = string.Empty;

        switch (command)
        {
            case AddMotionClipCommand add:
            {
                if (!ValidateMotionClip(add.Clip, current.DurationUs, out errorCode, out errorMessage))
                    return false;
                if (current.Motion.Any(c => string.Equals(c.Id, add.Clip.Id, StringComparison.Ordinal)))
                {
                    errorCode = ForgeEditErrorCode.DuplicateItemId;
                    errorMessage = $"动作片段 ID 已存在：{add.Clip.Id}";
                    return false;
                }
                var list = current.Motion.Concat([add.Clip]).OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Motion = list };
                return true;
            }

            case UpdateMotionClipCommand upd:
            {
                if (string.IsNullOrWhiteSpace(upd.ClipId))
                {
                    errorCode = ForgeEditErrorCode.InvalidIdentifier;
                    errorMessage = "待更新的动作片段 ID 不能为空。";
                    return false;
                }
                if (!ValidateMotionClip(upd.UpdatedClip, current.DurationUs, out errorCode, out errorMessage))
                    return false;
                int idx = FindIndex(current.Motion, c => string.Equals(c.Id, upd.ClipId, StringComparison.Ordinal));
                if (idx < 0)
                {
                    errorCode = ForgeEditErrorCode.ItemNotFound;
                    errorMessage = $"未找到动作片段：{upd.ClipId}";
                    return false;
                }
                if (!string.Equals(upd.ClipId, upd.UpdatedClip.Id, StringComparison.Ordinal)
                    && current.Motion.Any(c => string.Equals(c.Id, upd.UpdatedClip.Id, StringComparison.Ordinal)))
                {
                    errorCode = ForgeEditErrorCode.DuplicateItemId;
                    errorMessage = $"更新后的动作片段 ID 冲突：{upd.UpdatedClip.Id}";
                    return false;
                }
                var list = current.Motion.ToList();
                list[idx] = upd.UpdatedClip;
                list.Sort((a, b) => a.StartUs != b.StartUs ? a.StartUs.CompareTo(b.StartUs) : StringComparer.Ordinal.Compare(a.Id, b.Id));
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Motion = list.ToArray() };
                return true;
            }

            case RemoveMotionClipCommand rem:
            {
                int idx = FindIndex(current.Motion, c => string.Equals(c.Id, rem.ClipId, StringComparison.Ordinal));
                if (idx < 0)
                {
                    errorCode = ForgeEditErrorCode.ItemNotFound;
                    errorMessage = $"未找到动作片段：{rem.ClipId}";
                    return false;
                }
                var list = current.Motion.Where((_, i) => i != idx).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Motion = list };
                return true;
            }

            case ReplaceMotionTrackCommand rep:
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var clip in rep.Clips)
                {
                    if (!ValidateMotionClip(clip, current.DurationUs, out errorCode, out errorMessage))
                        return false;
                    if (!seen.Add(clip.Id))
                    {
                        errorCode = ForgeEditErrorCode.DuplicateItemId;
                        errorMessage = $"动作轨存在重复片段 ID：{clip.Id}";
                        return false;
                    }
                }
                var ordered = rep.Clips.OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Motion = ordered };
                return true;
            }

            case AddVfxCueCommand add:
            {
                if (!ValidateVfxCue(add.Cue, current.DurationUs, out errorCode, out errorMessage))
                    return false;
                if (current.Vfx.Any(c => string.Equals(c.Id, add.Cue.Id, StringComparison.Ordinal)))
                {
                    errorCode = ForgeEditErrorCode.DuplicateItemId;
                    errorMessage = $"特效片段 ID 已存在：{add.Cue.Id}";
                    return false;
                }
                var list = current.Vfx.Concat([add.Cue]).OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Vfx = list };
                return true;
            }

            case UpdateVfxCueCommand upd:
            {
                if (string.IsNullOrWhiteSpace(upd.CueId))
                {
                    errorCode = ForgeEditErrorCode.InvalidIdentifier;
                    errorMessage = "待更新的特效片段 ID 不能为空。";
                    return false;
                }
                if (!ValidateVfxCue(upd.UpdatedCue, current.DurationUs, out errorCode, out errorMessage))
                    return false;
                int idx = FindIndex(current.Vfx, c => string.Equals(c.Id, upd.CueId, StringComparison.Ordinal));
                if (idx < 0)
                {
                    errorCode = ForgeEditErrorCode.ItemNotFound;
                    errorMessage = $"未找到特效片段：{upd.CueId}";
                    return false;
                }
                if (!string.Equals(upd.CueId, upd.UpdatedCue.Id, StringComparison.Ordinal)
                    && current.Vfx.Any(c => string.Equals(c.Id, upd.UpdatedCue.Id, StringComparison.Ordinal)))
                {
                    errorCode = ForgeEditErrorCode.DuplicateItemId;
                    errorMessage = $"更新后的特效片段 ID 冲突：{upd.UpdatedCue.Id}";
                    return false;
                }
                var list = current.Vfx.ToList();
                list[idx] = upd.UpdatedCue;
                list.Sort((a, b) => a.StartUs != b.StartUs ? a.StartUs.CompareTo(b.StartUs) : StringComparer.Ordinal.Compare(a.Id, b.Id));
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Vfx = list.ToArray() };
                return true;
            }

            case RemoveVfxCueCommand rem:
            {
                int idx = FindIndex(current.Vfx, c => string.Equals(c.Id, rem.CueId, StringComparison.Ordinal));
                if (idx < 0)
                {
                    errorCode = ForgeEditErrorCode.ItemNotFound;
                    errorMessage = $"未找到特效片段：{rem.CueId}";
                    return false;
                }
                var list = current.Vfx.Where((_, i) => i != idx).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Vfx = list };
                return true;
            }

            case ReplaceVfxTrackCommand rep:
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cue in rep.Cues)
                {
                    if (!ValidateVfxCue(cue, current.DurationUs, out errorCode, out errorMessage))
                        return false;
                    if (!seen.Add(cue.Id))
                    {
                        errorCode = ForgeEditErrorCode.DuplicateItemId;
                        errorMessage = $"特效轨存在重复片段 ID：{cue.Id}";
                        return false;
                    }
                }
                var ordered = rep.Cues.OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Vfx = ordered };
                return true;
            }

            case AddCameraSegmentCommand add:
            {
                if (!ValidateCameraSegment(add.Segment, current.DurationUs, out errorCode, out errorMessage))
                    return false;
                if (current.Camera.Any(c => string.Equals(c.Id, add.Segment.Id, StringComparison.Ordinal)))
                {
                    errorCode = ForgeEditErrorCode.DuplicateItemId;
                    errorMessage = $"镜头分镜 ID 已存在：{add.Segment.Id}";
                    return false;
                }
                var list = current.Camera.Concat([add.Segment]).OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Camera = list };
                return true;
            }

            case UpdateCameraSegmentCommand upd:
            {
                if (string.IsNullOrWhiteSpace(upd.SegmentId))
                {
                    errorCode = ForgeEditErrorCode.InvalidIdentifier;
                    errorMessage = "待更新的镜头分镜 ID 不能为空。";
                    return false;
                }
                if (!ValidateCameraSegment(upd.UpdatedSegment, current.DurationUs, out errorCode, out errorMessage))
                    return false;
                int idx = FindIndex(current.Camera, c => string.Equals(c.Id, upd.SegmentId, StringComparison.Ordinal));
                if (idx < 0)
                {
                    errorCode = ForgeEditErrorCode.ItemNotFound;
                    errorMessage = $"未找到镜头分镜：{upd.SegmentId}";
                    return false;
                }
                if (!string.Equals(upd.SegmentId, upd.UpdatedSegment.Id, StringComparison.Ordinal)
                    && current.Camera.Any(c => string.Equals(c.Id, upd.UpdatedSegment.Id, StringComparison.Ordinal)))
                {
                    errorCode = ForgeEditErrorCode.DuplicateItemId;
                    errorMessage = $"更新后的镜头分镜 ID 冲突：{upd.UpdatedSegment.Id}";
                    return false;
                }
                var list = current.Camera.ToList();
                list[idx] = upd.UpdatedSegment;
                list.Sort((a, b) => a.StartUs != b.StartUs ? a.StartUs.CompareTo(b.StartUs) : StringComparer.Ordinal.Compare(a.Id, b.Id));
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Camera = list.ToArray() };
                return true;
            }

            case RemoveCameraSegmentCommand rem:
            {
                int idx = FindIndex(current.Camera, c => string.Equals(c.Id, rem.SegmentId, StringComparison.Ordinal));
                if (idx < 0)
                {
                    errorCode = ForgeEditErrorCode.ItemNotFound;
                    errorMessage = $"未找到镜头分镜：{rem.SegmentId}";
                    return false;
                }
                var list = current.Camera.Where((_, i) => i != idx).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Camera = list };
                return true;
            }

            case ReplaceCameraTrackCommand rep:
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var seg in rep.Segments)
                {
                    if (!ValidateCameraSegment(seg, current.DurationUs, out errorCode, out errorMessage))
                        return false;
                    if (!seen.Add(seg.Id))
                    {
                        errorCode = ForgeEditErrorCode.DuplicateItemId;
                        errorMessage = $"镜头轨存在重复分镜 ID：{seg.Id}";
                        return false;
                    }
                }
                var ordered = rep.Segments.OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                next = ForgeProjectStore.CloneWorkImmutable(current) with { Camera = ordered };
                return true;
            }

            case CompositeForgeCommand comp:
            {
                if (comp.Commands is null || comp.Commands.Count == 0)
                {
                    errorCode = ForgeEditErrorCode.EmptyCompositeCommand;
                    errorMessage = "批量编辑命令不能为空。";
                    return false;
                }
                var working = current;
                for (int i = 0; i < comp.Commands.Count; i++)
                {
                    var sub = comp.Commands[i];
                    if (sub is null)
                    {
                        errorCode = ForgeEditErrorCode.EmptyCompositeCommand;
                        errorMessage = $"批量命令第 {i} 项为空。";
                        return false;
                    }
                    if (sub.TargetTracks.Any(t => !ForgeLockedTrackTemplateCatalog.IsTrackEditable(t)))
                    {
                        errorCode = ForgeEditErrorCode.LockedTrackReadOnly;
                        errorMessage = $"批量命令第 {i} 项尝试越界修改锁定轨道，整批事务已回滚。";
                        return false;
                    }
                    if (!TryApplyCommand(working, sub, out working, out errorCode, out errorMessage))
                        return false;
                }
                next = working;
                return true;
            }

            default:
                errorCode = ForgeEditErrorCode.LockedTrackReadOnly;
                errorMessage = $"未知或不受支持的编辑命令：{command.GetType().Name}";
                return false;
        }
    }

    private static bool ValidateTimeRange(long startUs, long endUs, long durationUs, string label, out ForgeEditErrorCode code, out string msg)
    {
        if (startUs < 0 || endUs <= startUs || endUs > durationUs)
        {
            code = ForgeEditErrorCode.InvalidTimeRange;
            msg = $"{label} 时间区间 [{startUs}, {endUs}) 非法，必须在 [0, {durationUs}] 且 EndUs > StartUs。";
            return false;
        }
        code = ForgeEditErrorCode.None;
        msg = string.Empty;
        return true;
    }

    private static bool ValidateMotionClip(MotionTrackClip clip, long durationUs, out ForgeEditErrorCode code, out string msg)
    {
        if (clip is null || string.IsNullOrWhiteSpace(clip.Id) || string.IsNullOrWhiteSpace(clip.ClipRef))
        {
            code = ForgeEditErrorCode.InvalidIdentifier;
            msg = "动作片段 ID 与 ClipRef 不能为空。";
            return false;
        }
        if (clip.BlendInUs < 0 || clip.BlendOutUs < 0)
        {
            code = ForgeEditErrorCode.InvalidTimeRange;
            msg = $"动作片段 {clip.Id} 淡入/淡出微秒不得为负。";
            return false;
        }
        return ValidateTimeRange(clip.StartUs, clip.EndUs, durationUs, $"动作片段 {clip.Id}", out code, out msg);
    }

    private static bool ValidateVfxCue(VfxTrackCue cue, long durationUs, out ForgeEditErrorCode code, out string msg)
    {
        if (cue is null || string.IsNullOrWhiteSpace(cue.Id) || string.IsNullOrWhiteSpace(cue.AssetRef) || string.IsNullOrWhiteSpace(cue.Anchor))
        {
            code = ForgeEditErrorCode.InvalidIdentifier;
            msg = "特效片段 ID、AssetRef 与 Anchor 不能为空。";
            return false;
        }
        if (cue.MaxParticles < 0)
        {
            code = ForgeEditErrorCode.InvalidTimeRange;
            msg = $"特效片段 {cue.Id} 粒子上限不得为负。";
            return false;
        }
        return ValidateTimeRange(cue.StartUs, cue.EndUs, durationUs, $"特效片段 {cue.Id}", out code, out msg);
    }

    private static bool ValidateCameraSegment(CameraTrackSegment seg, long durationUs, out ForgeEditErrorCode code, out string msg)
    {
        if (seg is null || string.IsNullOrWhiteSpace(seg.Id) || string.IsNullOrWhiteSpace(seg.Framing))
        {
            code = ForgeEditErrorCode.InvalidIdentifier;
            msg = "镜头分镜 ID 与 Framing 不能为空。";
            return false;
        }
        if (!float.IsFinite(seg.Zoom) || seg.Zoom <= 0f || !float.IsFinite(seg.ShakeIntensity) || seg.ShakeIntensity < 0f)
        {
            code = ForgeEditErrorCode.InvalidTimeRange;
            msg = $"镜头分镜 {seg.Id} 焦距/震动参数非法。";
            return false;
        }
        return ValidateTimeRange(seg.StartUs, seg.EndUs, durationUs, $"镜头分镜 {seg.Id}", out code, out msg);
    }

    private static int FindIndex<T>(IReadOnlyList<T> items, Predicate<T> match)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (match(items[i])) return i;
        }
        return -1;
    }
}

/// <summary>
/// P3 Forge project repository managing 3-track editable projects, read-only locked templates,
/// versioned snapshots, optional atomic JSON persistence, and lossless <c>FTCS1:</c> upgrade/downgrade analysis.
/// </summary>
internal sealed class ForgeProjectStore
{
    private readonly Dictionary<string, ForgeProjectSession> _projects = new(StringComparer.Ordinal);
    private readonly string? _storageDirectory;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly JsonSerializerOptions DigestJsonOpts = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string? StorageDirectory => _storageDirectory;

    public ForgeProjectStore(string? storageDirectory = null)
    {
        _storageDirectory = string.IsNullOrWhiteSpace(storageDirectory) ? null : Path.GetFullPath(storageDirectory.Trim());
    }

    public ForgeProjectSession CreateProject(
        string projectId,
        string title,
        string characterId,
        long durationUs,
        Dictionary<string, long>? markersUs = null,
        ForgeLockedTrackTemplate? lockedTemplate = null,
        IReadOnlyList<MotionTrackClip>? initialMotion = null,
        IReadOnlyList<VfxTrackCue>? initialVfx = null,
        IReadOnlyList<CameraTrackSegment>? initialCamera = null)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("项目 ID 不能为空。", nameof(projectId));
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("作品标题不能为空。", nameof(title));
        if (durationUs <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationUs), "作品总时长必须大于 0 微秒。");

        string trimmedId = projectId.Trim();
        var resolvedMarkers = markersUs is not null
            ? new Dictionary<string, long>(markersUs, StringComparer.Ordinal)
            : new Dictionary<string, long>(StringComparer.Ordinal) { ["impact"] = durationUs / 2L };

        long? impactUs = resolvedMarkers.TryGetValue("impact", out var imp) ? imp : null;
        var template = (lockedTemplate ?? ForgeLockedTrackTemplateCatalog.CreateMinimalSafeTemplate(durationUs, impactUs)).Snapshot();

        var motion = initialMotion is { Count: > 0 }
            ? initialMotion.ToArray()
            : [new MotionTrackClip($"{trimmedId}_motion_0", 0L, durationUs, "builtin:idle_base", ContactMarker: impactUs.HasValue ? "impact" : null)];

        var vfx = initialVfx is { Count: > 0 } ? initialVfx.ToArray() : Array.Empty<VfxTrackCue>();
        var camera = initialCamera is { Count: > 0 }
            ? initialCamera.ToArray()
            : [new CameraTrackSegment($"{trimmedId}_cam_0", 0L, durationUs, "widget_default", 0f, 0f, 1f, IsCut: false)];

        var work = new NineTrackWork(
            Schema: NineTrackWork.CurrentSchema,
            WorkId: trimmedId,
            Title: title.Trim(),
            CharacterId: string.IsNullOrWhiteSpace(characterId) ? "dawn" : characterId.Trim(),
            DurationUs: durationUs,
            MarkersUs: resolvedMarkers,
            Motion: motion,
            Expression: template.Expression,
            Weapon: template.Weapon,
            Vfx: vfx,
            Camera: camera,
            Lighting: template.Lighting,
            Time: template.Time,
            DesktopInteraction: template.DesktopInteraction,
            Audio: template.Audio,
            IsReadOnlyUpgrade: false);

        var session = new ForgeProjectSession(trimmedId, work, template);
        _projects[trimmedId] = session;
        return session;
    }

    public ForgeProjectSession CreateDawnProject(string projectId = "dawn_r")
    {
        var dawn = FtcsUpgradeMapper.CreateDawnUltimateWork();
        var template = ForgeLockedTrackTemplateCatalog.CreateDawnCanonicalTemplate();
        string trimmedId = string.IsNullOrWhiteSpace(projectId) ? dawn.WorkId : projectId.Trim();
        var work = CloneWorkImmutable(dawn) with { WorkId = trimmedId };
        var session = new ForgeProjectSession(trimmedId, work, template, initialSaveSummary: "《一羽破晓》标准三轨工坊模板初始化");
        _projects[trimmedId] = session;
        return session;
    }

    /// <summary>
    /// Losslessly upgrades a legacy <c>FTCS1:</c> code into a 3-track Forge project:
    /// preserves the original <c>FTCS1:</c> code, manual equip order, exact microsecond duration &amp; impact marker,
    /// and freezes the 6 non-editable tracks into an explicit read-only template.
    /// </summary>
    public bool TryImportFromFtcs1(
        string? ftcs1Code,
        out ForgeProjectSession? session,
        out string error,
        string? projectId = null,
        string? characterId = null,
        int? manualEquipOrder = null)
    {
        session = null;
        if (!FtcsUpgradeMapper.TryUpgradeFromFtcs1(ftcs1Code, out var upgraded, out error, characterId, manualEquipOrder)
            || upgraded is null)
        {
            return false;
        }

        string resolvedId = !string.IsNullOrWhiteSpace(projectId)
            ? projectId.Trim()
            : $"forge_{upgraded.Work.WorkId}";

        var lockedTemplate = ForgeLockedTrackTemplateCatalog.FromExistingWork(
            upgraded.Work,
            templateId: $"template:ftcs1:{upgraded.Work.WorkId}",
            displayName: $"FTCS1 无损升级只读六轨（{upgraded.Work.Title}）",
            description: "由 FTCS1 技能码无损升级生成的锁定轨道模板，原码与手动装备顺序完整保留。");

        var work = CloneWorkImmutable(upgraded.Work) with { WorkId = resolvedId };
        session = new ForgeProjectSession(
            projectId: resolvedId,
            initialWork: work,
            lockedTemplate: lockedTemplate,
            originalFtcs1Code: upgraded.OriginalFtcs1Code,
            manualEquipOrder: upgraded.ManualEquipOrder,
            importedFromFtcs1: true,
            useLegacyPlayerByDefault: upgraded.UseLegacyPlayerByDefault,
            initialVersion: 1,
            initialSaveSummary: "从 FTCS1 无损升级导入");

        _projects[resolvedId] = session;
        return true;
    }

    public bool TryImportFromFtcs2(
        string? ftcs2Code,
        out ForgeProjectSession? session,
        out string error,
        string? projectId = null)
    {
        session = null;
        if (!FtcsUpgradeMapper.TryDecodeFtcs2(ftcs2Code, out var decoded, out error) || decoded is null)
            return false;

        string resolvedId = !string.IsNullOrWhiteSpace(projectId)
            ? projectId.Trim()
            : (string.IsNullOrWhiteSpace(decoded.WorkId) ? "forge_v2" : decoded.WorkId.Trim());

        var lockedTemplate = ForgeLockedTrackTemplateCatalog.FromExistingWork(
            decoded,
            templateId: $"template:ftcs2:{resolvedId}",
            displayName: $"FTCS2 导入只读六轨（{decoded.Title}）",
            description: "由 FTCS2 轻量码导入并冻结的六轨只读模板。");

        var work = CloneWorkImmutable(decoded) with { WorkId = resolvedId };
        session = new ForgeProjectSession(
            projectId: resolvedId,
            initialWork: work,
            lockedTemplate: lockedTemplate,
            originalFtcs1Code: decoded.LegacySourceCode,
            manualEquipOrder: decoded.ManualEquipOrder,
            importedFromFtcs1: !string.IsNullOrWhiteSpace(decoded.LegacySourceCode),
            useLegacyPlayerByDefault: false,
            initialVersion: 1,
            initialSaveSummary: "从 FTCS2 轻量码导入");

        _projects[resolvedId] = session;
        return true;
    }

    public bool TryGetProject(string projectId, out ForgeProjectSession? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(projectId)) return false;
        return _projects.TryGetValue(projectId.Trim(), out session);
    }

    public IReadOnlyList<ForgeProjectSession> ListProjects() =>
        _projects.Values.OrderBy(p => p.ProjectId, StringComparer.Ordinal).ToArray();

    public ForgeSavedSnapshot SaveProject(string projectId, string? summary = null)
    {
        if (!TryGetProject(projectId, out var session) || session is null)
            throw new KeyNotFoundException($"未找到工坊项目：{projectId}");

        var snapshot = session.Save(summary);
        if (_storageDirectory is not null)
            PersistSession(session);
        return snapshot;
    }

    public bool TryLoadPersistedProject(string projectId, out ForgeProjectSession? session, out string error)
    {
        session = null;
        error = string.Empty;
        if (_storageDirectory is null)
        {
            error = "未配置持久化目录。";
            return false;
        }
        if (!TryResolvePersistedPath(projectId, out var path, out error))
            return false;
        if (!File.Exists(path))
        {
            error = $"项目持久化文件不存在：{Path.GetFileName(path)}";
            return false;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var dto = JsonSerializer.Deserialize<PersistedForgeProject>(json, JsonOpts);
            if (dto is null || dto.Work is null || dto.LockedTemplate is null)
            {
                error = "项目文件结构损坏。";
                return false;
            }
            if (!MatchesLockedTemplate(dto.Work, dto.LockedTemplate))
            {
                error = "项目文件校验失败：锁定轨道内容与只读模板不一致。";
                return false;
            }

            session = new ForgeProjectSession(
                projectId: dto.ProjectId,
                initialWork: dto.Work,
                lockedTemplate: dto.LockedTemplate,
                originalFtcs1Code: dto.OriginalFtcs1Code,
                manualEquipOrder: dto.ManualEquipOrder,
                importedFromFtcs1: dto.ImportedFromFtcs1,
                useLegacyPlayerByDefault: dto.UseLegacyPlayerByDefault,
                initialVersion: dto.SavedVersion,
                initialSaveSummary: "从本地快照加载");
            _projects[session.ProjectId] = session;
            return true;
        }
        catch (Exception ex)
        {
            error = $"读取工坊项目失败：{ex.Message}";
            return false;
        }
    }

    private void PersistSession(ForgeProjectSession session)
    {
        if (!TryResolvePersistedPath(session.ProjectId, out var path, out var err))
            throw new InvalidOperationException(err);

        Directory.CreateDirectory(_storageDirectory!);
        var dto = new PersistedForgeProject(
            ProjectId: session.ProjectId,
            SavedVersion: session.SavedVersion,
            OriginalFtcs1Code: session.OriginalFtcs1Code,
            ManualEquipOrder: session.ManualEquipOrder,
            ImportedFromFtcs1: session.ImportedFromFtcs1,
            UseLegacyPlayerByDefault: session.UseLegacyPlayerByDefault,
            LockedTemplate: session.LockedTemplate,
            Work: session.LastSavedWork);

        string json = JsonSerializer.Serialize(dto, JsonOpts);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    private bool TryResolvePersistedPath(string projectId, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(projectId))
        {
            error = "项目 ID 不能为空。";
            return false;
        }
        string trimmed = projectId.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..") || trimmed.Contains(':'))
        {
            error = $"非法项目 ID（禁止路径分隔符或穿越）：{trimmed}";
            return false;
        }
        string candidate = Path.GetFullPath(Path.Combine(_storageDirectory!, $"{trimmed}.forge.json"));
        string rootPrefix = _storageDirectory!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"项目路径越界：{trimmed}";
            return false;
        }
        fullPath = candidate;
        return true;
    }

    /// <summary>
    /// Builds a structured downgrade-loss report listing every track and v2-only feature
    /// that would be lost if the work were downgraded back to legacy <c>FTCS1:</c>.
    /// </summary>
    public static ForgeDowngradePreview AnalyzeDowngradeToFtcs1(
        NineTrackWork work,
        string? originalFtcs1Code = null,
        int? manualEquipOrder = null)
    {
        ArgumentNullException.ThrowIfNull(work);

        var losses = new List<ForgeDowngradeLossItem>();
        var baselineSummaries = FtcsUpgradeMapper.AnalyzeDowngradeToFtcs1(work);
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);

        void AddLoss(NineTrackKind? track, string code, string reason)
        {
            if (seenCodes.Add(code))
                losses.Add(new ForgeDowngradeLossItem(track, code, reason));
        }

        foreach (var line in baselineSummaries)
        {
            int sep = line.IndexOf(':');
            string prefix = sep > 0 ? line[..sep] : string.Empty;
            string reason = sep > 0 ? line[(sep + 1)..] : line;
            NineTrackKind? track = prefix switch
            {
                "motion" => NineTrackKind.Motion,
                "expression" => NineTrackKind.Expression,
                "weapon" => NineTrackKind.Weapon,
                "vfx" => NineTrackKind.Vfx,
                "camera" => NineTrackKind.Camera,
                "lighting" => NineTrackKind.Lighting,
                "time" => NineTrackKind.Time,
                "desktopInteraction" => NineTrackKind.DesktopInteraction,
                "audio" => NineTrackKind.Audio,
                _ => null
            };
            AddLoss(track, $"ftcs1_loss:{prefix}", reason);
        }

        // Additional v2-only detail checks on the 3 Forge-editable tracks when segment count == 1.
        if (work.Motion.Count == 1)
        {
            var m = work.Motion[0];
            if (!string.Equals(m.BoneMask, "full_body", StringComparison.Ordinal)
                || m.Loop
                || m.StartUs > 0
                || m.EndUs < work.DurationUs)
            {
                AddLoss(NineTrackKind.Motion, "ftcs1_loss:motion_v2_params",
                    "动作轨道的局部时间裁剪、骨骼遮罩或循环配置将丢失");
            }
        }

        if (work.Vfx.Count == 1)
        {
            var v = work.Vfx[0];
            if (!v.AssetRef.StartsWith("builtin:", StringComparison.Ordinal)
                || v.OcclusionMode is VfxOcclusionMode.DepthTested or VfxOcclusionMode.OverlayFront or VfxOcclusionMode.BackdropBehind)
            {
                AddLoss(NineTrackKind.Vfx, "ftcs1_loss:vfx_v2_params",
                    "特效轨道的自定义资产引用或深度遮挡模式将丢失");
            }
        }

        if (work.Camera.Count == 1)
        {
            var c = work.Camera[0];
            bool hasCustomAngle = MathF.Abs(c.YawDeg) > 1e-4f
                || MathF.Abs(c.PitchDeg) > 1e-4f
                || MathF.Abs(c.RollDeg) > 1e-4f
                || MathF.Abs(c.Zoom - 1f) > 1e-4f
                || MathF.Abs(c.TargetY) > 1e-4f
                || MathF.Abs(c.OffsetX) > 1e-4f
                || c.IsCut;
            if (hasCustomAngle)
            {
                AddLoss(NineTrackKind.Camera, "ftcs1_loss:camera_v2_params",
                    "镜头轨道的自定义机位角度、焦距或硬切标记将丢失");
            }
        }

        var lostTracks = losses
            .Where(l => l.Track.HasValue)
            .Select(l => l.Track!.Value)
            .Distinct()
            .OrderBy(t => (int)t)
            .ToArray();

        var summaryLines = losses
            .Select(l => l.Track is NineTrackKind tk ? $"{TrackWireName(tk)}:{l.Reason}" : $"markers:{l.Reason}")
            .ToArray();

        return new ForgeDowngradePreview(
            CanLosslesslyDowngrade: losses.Count == 0,
            OriginalFtcs1Code: originalFtcs1Code ?? work.LegacySourceCode,
            ManualEquipOrder: manualEquipOrder ?? work.ManualEquipOrder,
            LostTracks: lostTracks,
            Losses: losses,
            SummaryLines: summaryLines);
    }

    public static IReadOnlyList<NineTrackKind> ComputeChangedTracks(NineTrackWork before, NineTrackWork after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changed = new List<NineTrackKind>(9);
        if (!before.Motion.SequenceEqual(after.Motion)) changed.Add(NineTrackKind.Motion);
        if (!before.Expression.SequenceEqual(after.Expression)) changed.Add(NineTrackKind.Expression);
        if (!before.Weapon.SequenceEqual(after.Weapon)) changed.Add(NineTrackKind.Weapon);
        if (!before.Vfx.SequenceEqual(after.Vfx)) changed.Add(NineTrackKind.Vfx);
        if (!before.Camera.SequenceEqual(after.Camera)) changed.Add(NineTrackKind.Camera);
        if (!before.Lighting.SequenceEqual(after.Lighting)) changed.Add(NineTrackKind.Lighting);
        if (!before.Time.SequenceEqual(after.Time)) changed.Add(NineTrackKind.Time);
        if (!before.DesktopInteraction.SequenceEqual(after.DesktopInteraction)) changed.Add(NineTrackKind.DesktopInteraction);
        if (!before.Audio.SequenceEqual(after.Audio)) changed.Add(NineTrackKind.Audio);
        return changed;
    }

    internal static bool AreLockedTracksIdentical(NineTrackWork a, NineTrackWork b) =>
        a.Expression.SequenceEqual(b.Expression)
        && a.Weapon.SequenceEqual(b.Weapon)
        && a.Lighting.SequenceEqual(b.Lighting)
        && a.Time.SequenceEqual(b.Time)
        && a.DesktopInteraction.SequenceEqual(b.DesktopInteraction)
        && a.Audio.SequenceEqual(b.Audio);

    internal static bool MatchesLockedTemplate(NineTrackWork work, ForgeLockedTrackTemplate template) =>
        work.Expression.SequenceEqual(template.Expression)
        && work.Weapon.SequenceEqual(template.Weapon)
        && work.Lighting.SequenceEqual(template.Lighting)
        && work.Time.SequenceEqual(template.Time)
        && work.DesktopInteraction.SequenceEqual(template.DesktopInteraction)
        && work.Audio.SequenceEqual(template.Audio);

    internal static NineTrackWork BindLockedTemplate(
        NineTrackWork work,
        ForgeLockedTrackTemplate template,
        string? legacySourceCode,
        int? manualEquipOrder) =>
        CloneWorkImmutable(work) with
        {
            Expression = template.Expression.ToArray(),
            Weapon = template.Weapon.ToArray(),
            Lighting = template.Lighting.ToArray(),
            Time = template.Time.ToArray(),
            DesktopInteraction = template.DesktopInteraction.ToArray(),
            Audio = template.Audio.ToArray(),
            LegacySourceCode = legacySourceCode,
            ManualEquipOrder = manualEquipOrder
        };

    internal static NineTrackWork CloneWorkImmutable(NineTrackWork src) => new(
        Schema: src.Schema,
        WorkId: src.WorkId,
        Title: src.Title,
        CharacterId: src.CharacterId,
        DurationUs: src.DurationUs,
        MarkersUs: new Dictionary<string, long>(src.MarkersUs, StringComparer.Ordinal),
        Motion: src.Motion.ToArray(),
        Expression: src.Expression.ToArray(),
        Weapon: src.Weapon.ToArray(),
        Vfx: src.Vfx.ToArray(),
        Camera: src.Camera.ToArray(),
        Lighting: src.Lighting.ToArray(),
        Time: src.Time.ToArray(),
        DesktopInteraction: src.DesktopInteraction.ToArray(),
        Audio: src.Audio.ToArray(),
        LegacySourceCode: src.LegacySourceCode,
        IsReadOnlyUpgrade: src.IsReadOnlyUpgrade,
        ManualEquipOrder: src.ManualEquipOrder);

    internal static string ComputeWorkDigestSha256(NineTrackWork work)
    {
        var json = JsonSerializer.Serialize(work, DigestJsonOpts);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static string TrackWireName(NineTrackKind track) => track switch
    {
        NineTrackKind.Motion => "motion",
        NineTrackKind.Expression => "expression",
        NineTrackKind.Weapon => "weapon",
        NineTrackKind.Vfx => "vfx",
        NineTrackKind.Camera => "camera",
        NineTrackKind.Lighting => "lighting",
        NineTrackKind.Time => "time",
        NineTrackKind.DesktopInteraction => "desktopInteraction",
        NineTrackKind.Audio => "audio",
        _ => track.ToString().ToLowerInvariant()
    };

    private sealed record PersistedForgeProject(
        string ProjectId,
        int SavedVersion,
        string? OriginalFtcs1Code,
        int? ManualEquipOrder,
        bool ImportedFromFtcs1,
        bool UseLegacyPlayerByDefault,
        ForgeLockedTrackTemplate LockedTemplate,
        NineTrackWork Work);
}
