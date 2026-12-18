using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Companion;

internal enum SkillAssetKind
{
    Motion = 0,
    Vfx = 1,
    Audio = 2,
    Weapon = 3,
    Expression = 4,
    DesktopPlane = 5
}

internal sealed record SkillAssetEntry(
    string AssetId,
    SkillAssetKind Kind,
    long? DurationUs = null,
    int? MaxParticles = null,
    string? DefaultFallbackAssetId = null);

/// <summary>
/// Read-only allowlist of local asset IDs exposed to the AI skill draft compiler (<c>02 §4</c>).
/// </summary>
internal sealed class SkillAssetCatalog
{
    private readonly Dictionary<string, SkillAssetEntry> _entries;

    public SkillAssetCatalog(IEnumerable<SkillAssetEntry>? entries = null)
    {
        _entries = new Dictionary<string, SkillAssetEntry>(StringComparer.Ordinal);
        if (entries is null) return;
        foreach (var entry in entries)
        {
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.AssetId))
                _entries[entry.AssetId.Trim()] = entry;
        }
    }

    public int Count => _entries.Count;

    public bool TryGet(string? assetId, out SkillAssetEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(assetId) && _entries.TryGetValue(assetId.Trim(), out var found))
        {
            entry = found;
            return true;
        }
        entry = default!;
        return false;
    }

    public bool Contains(string? assetId) => TryGet(assetId, out _);

    public IReadOnlyCollection<SkillAssetEntry> Entries => _entries.Values;
}

internal sealed record SkillDraftBudget
{
    public static SkillDraftBudget Default { get; } = new();

    public long MaxDurationUs { get; init; } = 30_000_000L;
    public int MaxEventCount { get; init; } = 128;
    public int MaxPeakParticles { get; init; } = 3000;
    public int MaxParticlesPerCue { get; init; } = 2000;
    public int MaxTrackItems { get; init; } = 64;
    public int MaxDraftJsonBytes { get; init; } = 256 * 1024;
    public IReadOnlySet<string>? AllowedAnchors { get; init; }
}

internal enum DraftCompileErrorCode
{
    InvalidJson = 0,
    UnsupportedSchema = 1,
    ScriptOrExecutableForbidden = 2,
    ExternalUrlForbidden = 3,
    AbsolutePathOrTraversalForbidden = 4,
    TimeOutOfBounds = 5,
    UnknownMarker = 6,
    MissingAsset = 7,
    AssetKindMismatch = 8,
    UnknownAnchor = 9,
    BudgetExceeded = 10,
    UnsafeTrackFlag = 11,
    UnknownTrack = 12,
    ForbiddenPrivilegeRequest = 13,
    InvalidTrackField = 14
}

internal sealed record DraftCompileIssue(
    DraftCompileErrorCode Code,
    string JsonPath,
    string Message);

internal sealed record MissingSkillAsset(
    string AssetId,
    SkillAssetKind ExpectedKind,
    string TrackName,
    string JsonPath,
    string Reason);

internal enum SkillDraftChangeKind
{
    Added = 0,
    Removed = 1,
    Modified = 2
}

internal sealed record SkillDraftChangeDiff(
    NineTrackKind? Track,
    SkillDraftChangeKind Kind,
    string ItemKey,
    string Summary);

/// <summary>
/// Immutable, read-only permission boundary enforced on every compiled AI draft (<c>02 §4</c>).
/// None of the privileged flags can be turned on by draft JSON or callers.
/// </summary>
internal sealed record DraftPermissionBoundary
{
    public static DraftPermissionBoundary ReadOnlyPreviewOnly { get; } = new();

    public bool CanAutoEquip => false;
    public bool CanBindHotkeys => false;
    public bool CanPublish => false;
    public bool CanAccessAccounts => false;
    public bool CanWriteFiles => false;
    public bool CanExecuteTerminal => false;
    public bool CanRemoteControl => false;
    public bool CanPreviewInIsolatedStage => true;
}

internal sealed record CompiledSkillDraft(
    string DraftId,
    string SourceSchema,
    NineTrackWork Work,
    StageWorkManifest Manifest,
    NineTrackWork? BaselineWork,
    IReadOnlyList<SkillDraftChangeDiff> ChangeDiff,
    int TotalEventCount,
    int PeakParticleCount)
{
    public bool RequiresExplicitUserConfirmation => true;
    public bool IsEquipped => false;
    public bool HasBoundHotkeys => false;
    public bool IsPublished => false;
    public bool IsUndoable => true;
    public DraftPermissionBoundary Permissions => DraftPermissionBoundary.ReadOnlyPreviewOnly;

    /// <summary>
    /// Undoes the compiled draft and returns the untouched baseline work (or an empty work if none existed).
    /// </summary>
    public NineTrackWork RevertToBaseline() => BaselineWork ?? new NineTrackWork(
        Schema: NineTrackWork.CurrentSchema,
        WorkId: Work.WorkId,
        Title: Work.Title,
        CharacterId: Work.CharacterId,
        DurationUs: 0,
        MarkersUs: new Dictionary<string, long>(StringComparer.Ordinal),
        Motion: Array.Empty<MotionTrackClip>(),
        Expression: Array.Empty<ExpressionTrackSegment>(),
        Weapon: Array.Empty<WeaponTrackSegment>(),
        Vfx: Array.Empty<VfxTrackCue>(),
        Camera: Array.Empty<CameraTrackSegment>(),
        Lighting: Array.Empty<LightingTrackSegment>(),
        Time: Array.Empty<TimeTrackSegment>(),
        DesktopInteraction: Array.Empty<DesktopInteractionSegment>(),
        Audio: Array.Empty<AudioTrackCue>());
}

internal sealed record SkillDraftCompileResult(
    bool Success,
    CompiledSkillDraft? Draft,
    IReadOnlyList<DraftCompileIssue> Issues,
    IReadOnlyList<MissingSkillAsset> MissingAssets);

/// <summary>
/// Strict compiler for <c>ftcskill/v2-draft</c> AI-generated skill JSON (<c>02-角色与演出制作规范 §4</c>).
/// Rejects scripts/executables, external URLs, absolute paths/traversal, out-of-bounds/negative times,
/// missing assets (reporting <see cref="SkillDraftCompileResult.MissingAssets"/> for replacement retry),
/// unknown anchors, unsafe track flags, privilege-escalation fields, and over-budget parameters.
/// Produces an undoable, preview-only <see cref="CompiledSkillDraft"/> that never auto-equips,
/// binds hotkeys, publishes, writes files, or touches accounts/terminal/remote control.
/// </summary>
internal static class AiSkillDraftCompiler
{
    public const string DraftSchema = "ftcskill/v2-draft";

    private const long DefaultVfxDurationUs = 500_000L;
    private const long DefaultAudioDurationUs = 500_000L;
    private const int DefaultVfxParticles = 1200;

    private static readonly Dictionary<string, string> AnchorAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hand.l"] = "hand.left",
        ["hand.r"] = "hand.right",
        ["foot.l"] = "foot.left",
        ["foot.r"] = "foot.right",
        ["eye.l"] = "eye.left",
        ["eye.r"] = "eye.right",
        ["shoulder.l"] = "shoulder.left",
        ["shoulder.r"] = "shoulder.right",
        ["wing.l"] = "back.wings",
        ["wing.r"] = "back.wings",
        ["wings"] = "back.wings"
    };

    public static IReadOnlySet<string> DefaultAllowedAnchors { get; } = BuildDefaultAnchors();

    private static readonly HashSet<string> AllowedTrackNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "motion", "expression", "weapon", "vfx", "camera",
        "lighting", "time", "desktopInteraction", "audio"
    };

    private static readonly HashSet<string> ForbiddenScriptKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "scripts", "inlineScript", "code", "sourceCode",
        "command", "cmd", "shell", "exec", "eval", "hook", "hooks",
        "onEnter", "onExit", "onImpact", "onClick", "callback"
    };

    private static readonly HashSet<string> ForbiddenPrivilegeKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "autoEquip", "equip", "bindHotkey", "hotkey", "hotkeys",
        "publish", "autoPublish", "share", "upload",
        "writeFile", "deleteFile", "fileWrite", "runCommand", "terminal",
        "remoteControl", "account", "accountId", "credentials", "token", "apiKey"
    };

    private static readonly HashSet<string> PathLikeKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "path", "file", "uri", "url", "src", "href",
        "asset", "assetRef", "fallback", "fallbackAssetRef",
        "clip", "clipRef", "cue", "cueRef",
        "syntheticPlaneId", "plane", "workId", "characterId"
    };

    private static readonly Regex ExternalUrlRx = new(
        @"(?i)\b(?:https?|ftps?|wss?|file|javascript|vbscript|data|blob|gopher|ldaps?|mailto|smb|ssh)\s*:",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex ScriptContentRx = new(
        @"(?i)(?:<\s*script\b|</\s*script\s*>|\beval\s*\(|\bexec\s*\(|\bnew\s+Function\s*\(|\bFunction\s*\(|\bimport\s*\(|\brequire\s*\(|\bpowershell(?:\.exe)?\b|\bpwsh(?:\.exe)?\b|\bcmd(?:\.exe)?\b|\b(?:wscript|cscript|mshta|rundll32|regsvr32)(?:\.exe)?\b|\bos\.system\s*\(|\bsubprocess\b|__proto__|constructor\.prototype|\bon(?:error|load|click|mouseover)\s*=)",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex ScriptExtensionRx = new(
        @"(?i)(?:^|[\s""'/\\:])[^\s""'/\\:]*\.(?:m?js|cjs|tsx?|ps[md]?1|py[cow]?|bat|cmd|bash|zsh|sh|vbs|vbe|wsf|wsh|hta|exe|dll|com|msi|msp|scr|sys|so|dylib|wasm|jar|class|php|rb|pl|lua)(?:$|[\s""'?#;,)])",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex AbsolutePathRx = new(
        @"(?:[A-Za-z]:[/\\]|\\\\\?\\|\\\\[^\\/\s]+\\[^\\/\s]+|/(?:Users|home|etc|var|tmp|root|Volumes|opt|bin|usr|proc|sys)/|%USERPROFILE%|%APPDATA%|%LOCALAPPDATA%|%SYSTEMROOT%|%TEMP%|~[/\\])",
        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));

    private static readonly Regex TraversalRx = new(
        @"(?i)(?:(?:^|[/\\])\.\.(?:$|[/\\])|%2e%2e|%252e)",
        RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private static readonly Regex HexColorRx = new(
        @"^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$",
        RegexOptions.None, TimeSpan.FromMilliseconds(100));

    public static SkillDraftCompileResult Compile(
        string draftJson,
        SkillAssetCatalog catalog,
        SkillDraftBudget? budget = null,
        NineTrackWork? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        budget ??= SkillDraftBudget.Default;

        var issues = new List<DraftCompileIssue>();
        var missingAssets = new List<MissingSkillAsset>();

        if (string.IsNullOrWhiteSpace(draftJson))
        {
            issues.Add(new(DraftCompileErrorCode.InvalidJson, "$", "草稿 JSON 为空。"));
            return Fail(issues, missingAssets);
        }

        int byteLen = Encoding.UTF8.GetByteCount(draftJson);
        if (byteLen > budget.MaxDraftJsonBytes)
        {
            issues.Add(new(DraftCompileErrorCode.BudgetExceeded, "$",
                $"草稿 JSON 体积超限（{byteLen} > {budget.MaxDraftJsonBytes} 字节）。"));
            return Fail(issues, missingAssets);
        }

        if (draftJson.IndexOf('\0') >= 0)
        {
            issues.Add(new(DraftCompileErrorCode.InvalidJson, "$", "草稿 JSON 包含非法 NUL 字符。"));
            return Fail(issues, missingAssets);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(draftJson, new JsonDocumentOptions
            {
                MaxDepth = 32,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
        }
        catch (JsonException ex)
        {
            issues.Add(new(DraftCompileErrorCode.InvalidJson, "$", $"草稿 JSON 解析失败：{ex.Message}"));
            return Fail(issues, missingAssets);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new(DraftCompileErrorCode.InvalidJson, "$", "草稿根节点必须为 JSON 对象。"));
                return Fail(issues, missingAssets);
            }

            // 1. Recursive security scan across all keys and string values.
            ScanElementSecurity(root, "$", string.Empty, issues);

            // 2. Schema (strictly ftcskill/v2-draft).
            string schema = TryGetString(root, "schema") ?? string.Empty;
            if (!string.Equals(schema, DraftSchema, StringComparison.Ordinal))
            {
                issues.Add(new(DraftCompileErrorCode.UnsupportedSchema, "$.schema",
                    $"仅接受 {DraftSchema} 草稿 schema，实际为：{schema}"));
            }

            // 3. Duration check.
            long durationUs = 0;
            if (!TryGetPropertyCI(root, "durationUs", out var durEl))
            {
                issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, "$.durationUs", "缺少 durationUs 字段。"));
            }
            else if (durEl.ValueKind != JsonValueKind.Number || !durEl.TryGetInt64(out durationUs))
            {
                issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, "$.durationUs", "durationUs 必须为整数微秒。"));
                durationUs = 0;
            }
            else if (durationUs <= 0)
            {
                issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, "$.durationUs",
                    $"durationUs 必须大于 0（实际 {durationUs}）。"));
                durationUs = 0;
            }
            else if (durationUs > budget.MaxDurationUs)
            {
                issues.Add(new(DraftCompileErrorCode.BudgetExceeded, "$.durationUs",
                    $"durationUs 超出预算（{durationUs} > {budget.MaxDurationUs} 微秒）。"));
            }

            // 4. Markers ("markers" or "markersUs").
            var markers = ParseMarkers(root, durationUs, issues);

            // 5. Tracks container.
            JsonElement tracksContainer = root;
            bool hasNestedTracks = TryGetPropertyCI(root, "tracks", out var tEl);
            if (hasNestedTracks)
            {
                if (tEl.ValueKind != JsonValueKind.Object)
                {
                    issues.Add(new(DraftCompileErrorCode.InvalidTrackField, "$.tracks", "tracks 必须为 JSON 对象。"));
                    return Fail(issues, missingAssets);
                }
                tracksContainer = tEl;

                foreach (var prop in tEl.EnumerateObject())
                {
                    if (!AllowedTrackNames.Contains(prop.Name) && !ForbiddenScriptKeys.Contains(prop.Name))
                    {
                        issues.Add(new(DraftCompileErrorCode.UnknownTrack, $"$.tracks.{prop.Name}",
                            $"不支持的未知轨道：{prop.Name}"));
                    }
                }
            }

            var allowedAnchors = budget.AllowedAnchors ?? DefaultAllowedAnchors;
            bool useAliases = budget.AllowedAnchors is null;

            var motion = new List<MotionTrackClip>();
            var expression = new List<ExpressionTrackSegment>();
            var weapon = new List<WeaponTrackSegment>();
            var vfx = new List<VfxTrackCue>();
            var camera = new List<CameraTrackSegment>();
            var lighting = new List<LightingTrackSegment>();
            var time = new List<TimeTrackSegment>();
            var desktop = new List<DesktopInteractionSegment>();
            var audio = new List<AudioTrackCue>();

            string prefix = hasNestedTracks ? "$.tracks" : "$";
            ParseMotionTrack(tracksContainer, prefix, durationUs, markers, catalog, motion, issues, missingAssets);
            ParseExpressionTrack(tracksContainer, prefix, durationUs, markers, expression, issues);
            ParseWeaponTrack(tracksContainer, prefix, durationUs, markers, allowedAnchors, useAliases, weapon, issues);
            ParseVfxTrack(tracksContainer, prefix, durationUs, markers, catalog, budget, allowedAnchors, useAliases, vfx, issues, missingAssets);
            ParseCameraTrack(tracksContainer, prefix, durationUs, markers, camera, issues);
            ParseLightingTrack(tracksContainer, prefix, durationUs, markers, lighting, issues);
            ParseTimeTrack(tracksContainer, prefix, durationUs, markers, time, issues);
            ParseDesktopTrack(tracksContainer, prefix, durationUs, markers, allowedAnchors, useAliases, desktop, issues);
            ParseAudioTrack(tracksContainer, prefix, durationUs, markers, catalog, audio, issues, missingAssets);

            // 6. Track item count budget.
            int totalItems = motion.Count + expression.Count + weapon.Count + vfx.Count
                + camera.Count + lighting.Count + time.Count + desktop.Count + audio.Count;
            if (totalItems > budget.MaxTrackItems)
            {
                issues.Add(new(DraftCompileErrorCode.BudgetExceeded, prefix,
                    $"轨道条目总数超出预算（{totalItems} > {budget.MaxTrackItems}）。"));
            }

            // 7. Peak concurrent particle budget (sweep-line over half-open [start, end)).
            long peakParticlesLong = ComputePeakParticles(vfx);
            if (peakParticlesLong > budget.MaxPeakParticles)
            {
                issues.Add(new(DraftCompileErrorCode.BudgetExceeded, $"{prefix}.vfx",
                    $"并发粒子峰值超出预算（{peakParticlesLong} > {budget.MaxPeakParticles}）。"));
            }

            // 8. Defense-in-depth validation via existing SkillPackageValidator.ValidateManifestJson.
            RunManifestValidatorCrossCheck(draftJson, budget, allowedAnchors, issues);

            if (issues.Count > 0 || missingAssets.Count > 0)
                return Fail(issues, missingAssets);

            // 9. Build NineTrackWork and check compiled one-shot event budget.
            string workId = SanitizeLabel(TryGetString(root, "workId"), baseline?.WorkId ?? "draft_work");
            string title = SanitizeLabel(TryGetString(root, "title"), baseline?.Title ?? "AI 编排草稿");
            string characterId = SanitizeLabel(TryGetString(root, "characterId"), baseline?.CharacterId ?? "dawn");

            var work = new NineTrackWork(
                Schema: NineTrackWork.CurrentSchema,
                WorkId: workId,
                Title: title,
                CharacterId: characterId,
                DurationUs: durationUs,
                MarkersUs: markers,
                Motion: motion,
                Expression: expression,
                Weapon: weapon,
                Vfx: vfx,
                Camera: camera,
                Lighting: lighting,
                Time: time,
                DesktopInteraction: desktop,
                Audio: audio,
                LegacySourceCode: baseline?.LegacySourceCode,
                IsReadOnlyUpgrade: false,
                ManualEquipOrder: null);

            var events = work.CompileOneShotEvents();
            if (events.Count > budget.MaxEventCount)
            {
                issues.Add(new(DraftCompileErrorCode.BudgetExceeded, "$",
                    $"编译后事件总数超出预算（{events.Count} > {budget.MaxEventCount}）。"));
                return Fail(issues, missingAssets);
            }

            var diff = ComputeDiff(baseline, work);
            string draftId = "draft_" + ComputeShortSha256(draftJson);

            var compiled = new CompiledSkillDraft(
                DraftId: draftId,
                SourceSchema: DraftSchema,
                Work: work,
                Manifest: work.ToStageWorkManifest(),
                BaselineWork: baseline,
                ChangeDiff: diff,
                TotalEventCount: events.Count,
                PeakParticleCount: (int)peakParticlesLong);

            return new SkillDraftCompileResult(true, compiled, Array.Empty<DraftCompileIssue>(), Array.Empty<MissingSkillAsset>());
        }
    }

    private static void ScanElementSecurity(JsonElement el, string path, string keyName, List<DraftCompileIssue> issues)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                {
                    string childPath = $"{path}.{prop.Name}";
                    if (ForbiddenScriptKeys.Contains(prop.Name))
                    {
                        issues.Add(new(DraftCompileErrorCode.ScriptOrExecutableForbidden, childPath,
                            $"禁止在草稿中使用脚本/执行字段：{prop.Name}"));
                    }
                    else if (ForbiddenPrivilegeKeys.Contains(prop.Name))
                    {
                        issues.Add(new(DraftCompileErrorCode.ForbiddenPrivilegeRequest, childPath,
                            $"AI 草稿无权声明越权/自动执行字段：{prop.Name}"));
                    }

                    ScanElementSecurity(prop.Value, childPath, prop.Name, issues);
                }
                break;

            case JsonValueKind.Array:
                int i = 0;
                foreach (var item in el.EnumerateArray())
                    ScanElementSecurity(item, $"{path}[{i++}]", keyName, issues);
                break;

            case JsonValueKind.String:
                string val = el.GetString() ?? string.Empty;
                if (val.Length == 0) break;

                if (val.Any(ch => char.IsControl(ch) && ch is not '\n' and not '\r' and not '\t'))
                {
                    issues.Add(new(DraftCompileErrorCode.InvalidJson, path, "字符串包含非法控制字符。"));
                }

                if (ExternalUrlRx.IsMatch(val) || val.StartsWith("//", StringComparison.Ordinal))
                {
                    issues.Add(new(DraftCompileErrorCode.ExternalUrlForbidden, path,
                        $"禁止包含外部 URL 或危险协议：{path}"));
                }

                if (AbsolutePathRx.IsMatch(val)
                    || TraversalRx.IsMatch(val)
                    || (PathLikeKeys.Contains(keyName) && (val.StartsWith('/') || val.StartsWith('\\'))))
                {
                    issues.Add(new(DraftCompileErrorCode.AbsolutePathOrTraversalForbidden, path,
                        $"禁止包含绝对路径或路径穿越：{path}"));
                }

                if (ScriptContentRx.IsMatch(val) || ScriptExtensionRx.IsMatch(val))
                {
                    issues.Add(new(DraftCompileErrorCode.ScriptOrExecutableForbidden, path,
                        $"禁止包含脚本代码或可执行文件引用：{path}"));
                }
                break;
        }
    }

    private static Dictionary<string, long> ParseMarkers(JsonElement root, long durationUs, List<DraftCompileIssue> issues)
    {
        var markers = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!TryGetPropertyCI(root, "markersUs", out var el) && !TryGetPropertyCI(root, "markers", out el))
            return markers;

        if (el.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new(DraftCompileErrorCode.InvalidTrackField, "$.markers", "markers 必须为 JSON 对象。"));
            return markers;
        }

        foreach (var prop in el.EnumerateObject())
        {
            string p = $"$.markers.{prop.Name}";
            if (string.IsNullOrWhiteSpace(prop.Name))
            {
                issues.Add(new(DraftCompileErrorCode.InvalidTrackField, p, "标记名称不能为空。"));
                continue;
            }
            if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt64(out long mUs))
            {
                issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, p, $"标记 {prop.Name} 必须为整数微秒。"));
                continue;
            }
            if (mUs < 0 || (durationUs > 0 && mUs > durationUs))
            {
                issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, p,
                    $"标记 {prop.Name}={mUs} 超出 [0, {durationUs}]。"));
                continue;
            }
            markers[prop.Name] = mUs;
        }

        return markers;
    }

    private static void ParseMotionTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        SkillAssetCatalog catalog, List<MotionTrackClip> dst, List<DraftCompileIssue> issues, List<MissingSkillAsset> missing)
    {
        if (!TryGetTrackArray(container, "motion", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.motion[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"motion_{idx}", seenIds, ctx, issues);
            string? clipRef = (TryGetString(item, "clipRef") ?? TryGetString(item, "clip"))?.Trim();
            SkillAssetEntry? entry = null;
            if (string.IsNullOrWhiteSpace(clipRef))
            {
                issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx} 缺少 clip/clipRef。"));
            }
            else if (TryResolveAsset(clipRef, SkillAssetKind.Motion, "motion", $"{ctx}.clip", catalog, issues, missing, out var found))
            {
                entry = found;
            }

            string? contactMarker = ValidateOptionalMarkerRef(item, "contactAt", ctx, markers, issues);
            long? defaultDur = entry?.DurationUs ?? (workDurationUs > 0 ? workDurationUs : null);
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, defaultDur, allowAtAsStart: true, issues, out _);

            long blendIn = ReadNonNegativeInt64(item, "blendInUs", 100_000L, ctx, issues);
            long blendOut = ReadNonNegativeInt64(item, "blendOutUs", 120_000L, ctx, issues);
            string boneMask = TryGetString(item, "boneMask")?.Trim() is { Length: > 0 } bm ? bm : "full_body";
            bool loop = ReadOptionalBool(item, "loop", false, ctx, issues);
            int layer = (int)ReadOptionalInt64(item, "layerPriority", 0, ctx, issues);

            if (okRange && !string.IsNullOrWhiteSpace(clipRef))
            {
                dst.Add(new MotionTrackClip(id, startUs, endUs, clipRef, boneMask, blendIn, blendOut, contactMarker, loop, layer));
            }
            idx++;
        }
    }

    private static void ParseExpressionTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        List<ExpressionTrackSegment> dst, List<DraftCompileIssue> issues)
    {
        if (!TryGetTrackArray(container, "expression", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.expression[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"expr_{idx}", seenIds, ctx, issues);
            string? channel = TryGetString(item, "channel")?.Trim();
            if (string.IsNullOrWhiteSpace(channel))
                issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx} 缺少 channel。"));

            float value = Math.Clamp(ReadOptionalFloat(item, "value", 1f, ctx, issues), 0f, 1f);
            var blendMode = ReadOptionalEnum(item, "blendMode", ExpressionBlendMode.Override, ctx, issues);
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, 300_000L, allowAtAsStart: true, issues, out _);

            if (okRange && !string.IsNullOrWhiteSpace(channel))
                dst.Add(new ExpressionTrackSegment(id, startUs, endUs, channel, value, blendMode));
            idx++;
        }
    }

    private static void ParseWeaponTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        IReadOnlySet<string> allowedAnchors, bool useAliases,
        List<WeaponTrackSegment> dst, List<DraftCompileIssue> issues)
    {
        if (!TryGetTrackArray(container, "weapon", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.weapon[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"weapon_{idx}", seenIds, ctx, issues);
            string? rawSlot = TryGetString(item, "slot") ?? TryGetString(item, "anchor");
            string slot = rawSlot is null
                ? "hand.right"
                : ResolveAnchor(rawSlot, $"{ctx}.slot", allowedAnchors, useAliases, issues);

            var kind = ReadOptionalEnum(item, "weaponKind", SummonWeaponKind.Katana, ctx, issues);
            bool visible = ReadOptionalBool(item, "visible", true, ctx, issues);
            string? morph = TryGetString(item, "morphVariant")?.Trim();
            bool trail = ReadOptionalBool(item, "emitBladeTrail", false, ctx, issues);
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, workDurationUs > 0 ? workDurationUs : null, allowAtAsStart: true, issues, out _);

            if (okRange && slot.Length > 0)
                dst.Add(new WeaponTrackSegment(id, startUs, endUs, slot, kind, visible, morph, trail));
            idx++;
        }
    }

    private static void ParseVfxTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        SkillAssetCatalog catalog, SkillDraftBudget budget, IReadOnlySet<string> allowedAnchors, bool useAliases,
        List<VfxTrackCue> dst, List<DraftCompileIssue> issues, List<MissingSkillAsset> missing)
    {
        if (!TryGetTrackArray(container, "vfx", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.vfx[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"vfx_{idx}", seenIds, ctx, issues);
            string? assetRef = (TryGetString(item, "assetRef") ?? TryGetString(item, "asset"))?.Trim();
            SkillAssetEntry? entry = null;
            if (string.IsNullOrWhiteSpace(assetRef))
            {
                issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx} 缺少 asset/assetRef。"));
            }
            else if (TryResolveAsset(assetRef, SkillAssetKind.Vfx, "vfx", $"{ctx}.asset", catalog, issues, missing, out var found))
            {
                entry = found;
            }

            string? fallbackRef = (TryGetString(item, "fallbackAssetRef") ?? TryGetString(item, "fallback"))?.Trim();
            if (!string.IsNullOrWhiteSpace(fallbackRef))
            {
                _ = TryResolveAsset(fallbackRef, SkillAssetKind.Vfx, "vfx", $"{ctx}.fallback", catalog, issues, missing, out _);
            }
            else
            {
                fallbackRef = entry?.DefaultFallbackAssetId;
            }

            string? rawAnchor = TryGetPropertyCI(item, "anchor", out var anchorEl)
                ? (anchorEl.ValueKind == JsonValueKind.String ? anchorEl.GetString() : string.Empty)
                : null;
            string anchor = rawAnchor is null
                ? "root"
                : ResolveAnchor(rawAnchor, $"{ctx}.anchor", allowedAnchors, useAliases, issues);

            var occlusion = ReadOptionalEnum(item, "occlusionMode", VfxOcclusionMode.DepthTested, ctx, issues);

            int maxParticles = entry?.MaxParticles is int cap ? Math.Min(cap, budget.MaxParticlesPerCue) : Math.Min(DefaultVfxParticles, budget.MaxParticlesPerCue);
            if (TryGetPropertyCI(item, "maxParticles", out var pEl) || TryGetPropertyCI(item, "particleCount", out pEl))
            {
                if (pEl.ValueKind != JsonValueKind.Number || !pEl.TryGetInt64(out long pVal))
                {
                    issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx} 粒子数必须为整数。"));
                }
                else if (pVal < 0 || pVal > budget.MaxParticlesPerCue)
                {
                    issues.Add(new(DraftCompileErrorCode.BudgetExceeded, ctx,
                        $"{ctx} 单条粒子数超出预算（{pVal}，允许 0..{budget.MaxParticlesPerCue}）。"));
                }
                else if (entry?.MaxParticles is int assetCap && pVal > assetCap)
                {
                    issues.Add(new(DraftCompileErrorCode.BudgetExceeded, ctx,
                        $"{ctx} 粒子数超出素材上限（{pVal} > {assetCap}）。"));
                }
                else
                {
                    maxParticles = (int)pVal;
                }
            }

            string? explicitMarker = ValidateOptionalMarkerRef(item, "markerRef", ctx, markers, issues);
            long defaultDur = entry?.DurationUs ?? DefaultVfxDurationUs;
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, defaultDur, allowAtAsStart: true, issues, out var atMarker);
            string? markerRef = explicitMarker ?? atMarker;

            if (okRange && !string.IsNullOrWhiteSpace(assetRef) && anchor.Length > 0)
            {
                dst.Add(new VfxTrackCue(id, startUs, endUs, assetRef, anchor, markerRef, fallbackRef, occlusion, maxParticles));
            }
            idx++;
        }
    }

    private static void ParseCameraTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        List<CameraTrackSegment> dst, List<DraftCompileIssue> issues)
    {
        if (!TryGetTrackArray(container, "camera", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.camera[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"cam_{idx}", seenIds, ctx, issues);
            string framing = TryGetString(item, "framing")?.Trim() is { Length: > 0 } f ? f : "default";
            float yaw = ReadOptionalFloat(item, "yawDeg", 0f, ctx, issues);
            float pitch = ReadOptionalFloat(item, "pitchDeg", 0f, ctx, issues);
            float zoom = ReadOptionalFloat(item, "zoom", 1f, ctx, issues);
            if (zoom <= 0f)
                issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx}.zoom 必须大于 0。"));
            float targetY = ReadOptionalFloat(item, "targetY", 0f, ctx, issues);
            float offsetX = ReadOptionalFloat(item, "offsetX", 0f, ctx, issues);
            float roll = ReadOptionalFloat(item, "rollDeg", 0f, ctx, issues);
            float shake = Math.Max(0f, ReadOptionalFloat(item, "shakeIntensity", 0f, ctx, issues));
            bool disableShake = ReadOptionalBool(item, "disableShakeWhenReducedMotion", true, ctx, issues);
            bool isCut = ReadOptionalBool(item, "isCut", true, ctx, issues);
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, workDurationUs > 0 ? workDurationUs : null, allowAtAsStart: true, issues, out _);

            if (okRange && zoom > 0f)
                dst.Add(new CameraTrackSegment(id, startUs, endUs, framing, yaw, pitch, zoom, targetY, offsetX, roll, shake, disableShake, isCut));
            idx++;
        }
    }

    private static void ParseLightingTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        List<LightingTrackSegment> dst, List<DraftCompileIssue> issues)
    {
        if (!TryGetTrackArray(container, "lighting", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.lighting[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"light_{idx}", seenIds, ctx, issues);
            if (TryGetPropertyCI(item, "stageOnly", out var soEl) && soEl.ValueKind == JsonValueKind.False)
            {
                issues.Add(new(DraftCompileErrorCode.UnsafeTrackFlag, $"{ctx}.stageOnly",
                    $"{ctx}.stageOnly 不得为 false（禁止修改系统亮度）。"));
            }

            string keyHex = ReadHexColor(item, "keyLightHex", "#FFFFFF", ctx, issues);
            string rimHex = ReadHexColor(item, "rimLightHex", "#E8F0FF", ctx, issues);
            float exposure = Math.Clamp(ReadOptionalFloat(item, "exposure", 1f, ctx, issues), 0.1f, 3f);
            float backdrop = Math.Clamp(ReadOptionalFloat(item, "backdropBrightness", 1f, ctx, issues), 0f, 2f);
            bool isFlash = ReadOptionalBool(item, "isFlash", false, ctx, issues);
            bool disableFlash = ReadOptionalBool(item, "disableFlashWhenReducedMotion", true, ctx, issues);
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, workDurationUs > 0 ? workDurationUs : null, allowAtAsStart: true, issues, out _);

            if (okRange)
                dst.Add(new LightingTrackSegment(id, startUs, endUs, keyHex, rimHex, exposure, backdrop, StageOnly: true, isFlash, disableFlash));
            idx++;
        }
    }

    private static void ParseTimeTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        List<TimeTrackSegment> dst, List<DraftCompileIssue> issues)
    {
        if (!TryGetTrackArray(container, "time", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.time[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"time_{idx}", seenIds, ctx, issues);
            string targetId = TryGetString(item, "targetId")?.Trim() is { Length: > 0 } tid ? tid : "*";
            long ratePpm = ReadNonNegativeInt64(item, "ratePpm", NineTrackWork.RateOneX, ctx, issues);
            if (ratePpm > 4_000_000L)
                issues.Add(new(DraftCompileErrorCode.BudgetExceeded, $"{ctx}.ratePpm", $"{ctx}.ratePpm 超出安全上限（4.0x）。"));
            bool isHitStop = ReadOptionalBool(item, "isHitStop", ratePpm == 0, ctx, issues);
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, 100_000L, allowAtAsStart: true, issues, out _);

            if (okRange && ratePpm <= 4_000_000L)
                dst.Add(new TimeTrackSegment(id, startUs, endUs, targetId, ratePpm, isHitStop));
            idx++;
        }
    }

    private static void ParseDesktopTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        IReadOnlySet<string> allowedAnchors, bool useAliases,
        List<DesktopInteractionSegment> dst, List<DraftCompileIssue> issues)
    {
        if (!TryGetTrackArray(container, "desktopInteraction", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.desktopInteraction[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"desktop_{idx}", seenIds, ctx, issues);
            if (TryGetPropertyCI(item, "syntheticOnly", out var synEl) && synEl.ValueKind == JsonValueKind.False)
            {
                issues.Add(new(DraftCompileErrorCode.UnsafeTrackFlag, $"{ctx}.syntheticOnly",
                    $"{ctx}.syntheticOnly 不得为 false（禁止操作真实桌面文件或窗口）。"));
            }

            var mode = ReadOptionalEnum(item, "mode", FileDestructionMode.None, ctx, issues);
            string planeId = TryGetString(item, "syntheticPlaneId")?.Trim() is { Length: > 0 } pid ? pid : "synthetic:plane";
            string? rawAnchor = TryGetString(item, "anchor");
            string anchor = rawAnchor is null
                ? "desktop.plane"
                : ResolveAnchor(rawAnchor, $"{ctx}.anchor", allowedAnchors, useAliases, issues);

            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, 500_000L, allowAtAsStart: true, issues, out _);
            long? restoreAt = null;
            if (TryGetPropertyCI(item, "restoreAtUs", out var rEl) && rEl.ValueKind != JsonValueKind.Null)
            {
                if (rEl.ValueKind != JsonValueKind.Number || !rEl.TryGetInt64(out long rv))
                    issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.restoreAtUs", $"{ctx}.restoreAtUs 必须为整数微秒。"));
                else if (rv < 0 || (workDurationUs > 0 && rv > workDurationUs) || (okRange && rv < startUs))
                    issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.restoreAtUs", $"{ctx}.restoreAtUs={rv} 越界。"));
                else
                    restoreAt = rv;
            }

            if (okRange && anchor.Length > 0)
                dst.Add(new DesktopInteractionSegment(id, startUs, endUs, mode, planeId, anchor, restoreAt, SyntheticOnly: true));
            idx++;
        }
    }

    private static void ParseAudioTrack(
        JsonElement container, string prefix, long workDurationUs, Dictionary<string, long> markers,
        SkillAssetCatalog catalog, List<AudioTrackCue> dst, List<DraftCompileIssue> issues, List<MissingSkillAsset> missing)
    {
        if (!TryGetTrackArray(container, "audio", prefix, issues, out var arr)) return;
        int idx = 0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            string ctx = $"{prefix}.audio[{idx}]";
            if (!EnsureObject(item, ctx, issues)) { idx++; continue; }

            string id = ResolveItemId(item, $"audio_{idx}", seenIds, ctx, issues);
            string? cueRef = (TryGetString(item, "cueRef") ?? TryGetString(item, "cue"))?.Trim();
            SkillAssetEntry? entry = null;
            if (string.IsNullOrWhiteSpace(cueRef))
            {
                issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx} 缺少 cue/cueRef。"));
            }
            else if (TryResolveAsset(cueRef, SkillAssetKind.Audio, "audio", $"{ctx}.cue", catalog, issues, missing, out var found))
            {
                entry = found;
            }

            var bus = ReadOptionalEnum(item, "bus", AudioBusKind.Impact, ctx, issues);
            float volume = Math.Clamp(ReadOptionalFloat(item, "volume01", 1f, ctx, issues), 0f, 1f);
            long fadeIn = ReadNonNegativeInt64(item, "fadeInUs", 0, ctx, issues);
            long fadeOut = ReadNonNegativeInt64(item, "fadeOutUs", 0, ctx, issues);
            bool stopOnCancel = ReadOptionalBool(item, "stopOnCancel", true, ctx, issues);
            string? explicitMarker = ValidateOptionalMarkerRef(item, "markerRef", ctx, markers, issues);
            long defaultDur = entry?.DurationUs ?? DefaultAudioDurationUs;
            var (okRange, startUs, endUs) = ResolveRange(item, ctx, workDurationUs, markers, defaultDur, allowAtAsStart: true, issues, out var atMarker);
            string? markerRef = explicitMarker ?? atMarker;

            if (okRange && !string.IsNullOrWhiteSpace(cueRef))
                dst.Add(new AudioTrackCue(id, startUs, endUs, cueRef, bus, markerRef, volume, fadeIn, fadeOut, stopOnCancel));
            idx++;
        }
    }

    private static bool TryResolveAsset(
        string assetId,
        SkillAssetKind expectedKind,
        string trackName,
        string jsonPath,
        SkillAssetCatalog catalog,
        List<DraftCompileIssue> issues,
        List<MissingSkillAsset> missing,
        out SkillAssetEntry entry)
    {
        if (!catalog.TryGet(assetId, out entry))
        {
            if (ExternalUrlRx.IsMatch(assetId)
                || assetId.StartsWith("//", StringComparison.Ordinal)
                || AbsolutePathRx.IsMatch(assetId)
                || TraversalRx.IsMatch(assetId)
                || assetId.StartsWith('/')
                || assetId.StartsWith('\\')
                || ScriptContentRx.IsMatch(assetId)
                || ScriptExtensionRx.IsMatch(assetId))
            {
                return false;
            }

            string reason = $"素材目录中不存在 {assetId}（期望类型：{expectedKind}），请替换后重试。";
            missing.Add(new MissingSkillAsset(assetId, expectedKind, trackName, jsonPath, reason));
            issues.Add(new(DraftCompileErrorCode.MissingAsset, jsonPath, reason));
            return false;
        }

        if (entry.Kind != expectedKind)
        {
            issues.Add(new(DraftCompileErrorCode.AssetKindMismatch, jsonPath,
                $"素材 {assetId} 类型不匹配（期望 {expectedKind}，实际 {entry.Kind}）。"));
            return false;
        }

        return true;
    }

    private static string ResolveAnchor(
        string rawAnchor,
        string jsonPath,
        IReadOnlySet<string> allowedAnchors,
        bool useAliases,
        List<DraftCompileIssue> issues)
    {
        string trimmed = rawAnchor.Trim();
        if (trimmed.Length == 0 || !allowedAnchors.Contains(trimmed))
        {
            issues.Add(new(DraftCompileErrorCode.UnknownAnchor, jsonPath, $"未知挂点：{rawAnchor}"));
            return string.Empty;
        }

        if (useAliases && AnchorAliases.TryGetValue(trimmed, out var canonical))
            return canonical;

        return trimmed;
    }

    private static string? ValidateOptionalMarkerRef(
        JsonElement item,
        string fieldName,
        string ctx,
        Dictionary<string, long> markers,
        List<DraftCompileIssue> issues)
    {
        if (!TryGetPropertyCI(item, fieldName, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;

        if (el.ValueKind == JsonValueKind.String)
        {
            string name = (el.GetString() ?? string.Empty).Trim();
            if (name.Length == 0) return null;
            if (!markers.ContainsKey(name))
            {
                issues.Add(new(DraftCompileErrorCode.UnknownMarker, $"{ctx}.{fieldName}",
                    $"{ctx}.{fieldName} 引用了未知标记：{name}"));
                return null;
            }
            return name;
        }

        issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.{fieldName}",
            $"{ctx}.{fieldName} 必须为标记名称字符串。"));
        return null;
    }

    private static (bool Ok, long StartUs, long EndUs) ResolveRange(
        JsonElement item,
        string ctx,
        long workDurationUs,
        Dictionary<string, long> markers,
        long? defaultDurationUs,
        bool allowAtAsStart,
        List<DraftCompileIssue> issues,
        out string? atMarkerName)
    {
        atMarkerName = null;
        bool ok = true;

        bool hasStart = TryReadOptionalInt64(item, "startUs", ctx, issues, out long startUs, ref ok);
        bool hasEnd = TryReadOptionalInt64(item, "endUs", ctx, issues, out long endUs, ref ok);
        bool hasItemDur = TryReadOptionalInt64(item, "durationUs", ctx, issues, out long itemDur, ref ok);

        if (hasItemDur && itemDur <= 0)
        {
            issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.durationUs",
                $"{ctx}.durationUs 必须大于 0（实际 {itemDur}）。"));
            ok = false;
        }

        bool hasAt = false;
        long atUs = 0;
        if (allowAtAsStart)
        {
            if (TryGetPropertyCI(item, "atUs", out var atUsEl) && atUsEl.ValueKind != JsonValueKind.Null)
            {
                if (atUsEl.ValueKind == JsonValueKind.Number && atUsEl.TryGetInt64(out atUs))
                    hasAt = true;
                else
                {
                    issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.atUs", $"{ctx}.atUs 必须为整数微秒。"));
                    ok = false;
                }
            }
            else if (TryGetPropertyCI(item, "timeUs", out var timeUsEl) && timeUsEl.ValueKind != JsonValueKind.Null)
            {
                if (timeUsEl.ValueKind == JsonValueKind.Number && timeUsEl.TryGetInt64(out atUs))
                    hasAt = true;
                else
                {
                    issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.timeUs", $"{ctx}.timeUs 必须为整数微秒。"));
                    ok = false;
                }
            }
            else if (TryGetPropertyCI(item, "at", out var atEl) && atEl.ValueKind != JsonValueKind.Null)
            {
                if (atEl.ValueKind == JsonValueKind.String)
                {
                    string name = (atEl.GetString() ?? string.Empty).Trim();
                    if (markers.TryGetValue(name, out atUs))
                    {
                        hasAt = true;
                        atMarkerName = name;
                    }
                    else
                    {
                        issues.Add(new(DraftCompileErrorCode.UnknownMarker, $"{ctx}.at", $"{ctx}.at 引用了未知标记：{name}"));
                        ok = false;
                    }
                }
                else if (atEl.ValueKind == JsonValueKind.Number && atEl.TryGetInt64(out atUs))
                {
                    hasAt = true;
                }
                else
                {
                    issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.at", $"{ctx}.at 必须为标记名或整数微秒。"));
                    ok = false;
                }
            }
        }

        if (hasAt && (atUs < 0 || (workDurationUs > 0 && atUs >= workDurationUs)))
        {
            issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.at",
                $"{ctx} 触发时间 {atUs} 超出 [0, {workDurationUs})。"));
            ok = false;
        }

        if (!hasStart)
            startUs = hasAt ? atUs : 0L;

        if (startUs < 0 || (workDurationUs > 0 && startUs >= workDurationUs))
        {
            issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.startUs",
                $"{ctx}.startUs={startUs} 超出 [0, {workDurationUs})。"));
            ok = false;
        }

        if (!hasEnd)
        {
            if (hasItemDur && itemDur > 0)
            {
                try { endUs = checked(startUs + itemDur); }
                catch (OverflowException)
                {
                    issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.durationUs", $"{ctx} 结束时间溢出。"));
                    return (false, 0, 0);
                }
            }
            else
            {
                long dur = defaultDurationUs.HasValue && defaultDurationUs.Value > 0
                    ? defaultDurationUs.Value
                    : Math.Max(1L, workDurationUs - startUs);
                endUs = workDurationUs > 0 ? Math.Min(workDurationUs, startUs + dur) : startUs + dur;
            }
        }

        if (endUs <= startUs)
        {
            issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.endUs",
                $"{ctx}.endUs ({endUs}) 必须大于 startUs ({startUs})。"));
            ok = false;
        }
        else if (workDurationUs > 0 && endUs > workDurationUs)
        {
            issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.endUs",
                $"{ctx}.endUs ({endUs}) 超出总时长 ({workDurationUs})。"));
            ok = false;
        }

        return (ok && workDurationUs > 0, startUs, endUs);
    }

    private static long ComputePeakParticles(List<VfxTrackCue> cues)
    {
        if (cues.Count == 0) return 0;
        var deltas = new List<(long TimeUs, long Delta)>(cues.Count * 2);
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            if (c.MaxParticles <= 0 || c.EndUs <= c.StartUs) continue;
            deltas.Add((c.StartUs, c.MaxParticles));
            deltas.Add((c.EndUs, -c.MaxParticles));
        }

        // Half-open [start, end): process ends (-delta) before starts (+delta) at equal timestamps.
        deltas.Sort(static (a, b) =>
        {
            int cmp = a.TimeUs.CompareTo(b.TimeUs);
            return cmp != 0 ? cmp : a.Delta.CompareTo(b.Delta);
        });

        long cur = 0;
        long peak = 0;
        for (int i = 0; i < deltas.Count; i++)
        {
            cur += deltas[i].Delta;
            if (cur > peak) peak = cur;
        }
        return peak;
    }

    private static void RunManifestValidatorCrossCheck(
        string draftJson,
        SkillDraftBudget budget,
        IReadOnlySet<string> allowedAnchors,
        List<DraftCompileIssue> issues)
    {
        var opts = new SkillPackageValidationOptions
        {
            MaxDurationUs = Math.Max(1L, budget.MaxDurationUs),
            MaxParticlesPerCue = Math.Max(0, budget.MaxParticlesPerCue),
            AllowedAnchors = allowedAnchors
        };

        var pkgIssues = SkillPackageValidator.ValidateManifestJson(draftJson, opts);
        if (pkgIssues.Count == 0) return;

        var existingCodes = new HashSet<DraftCompileErrorCode>(issues.Select(i => i.Code));
        for (int i = 0; i < pkgIssues.Count; i++)
        {
            var pi = pkgIssues[i];
            var mapped = MapPackageError(pi.Code);
            // Avoid double-reporting BudgetExceeded as TimeOutOfBounds when durationUs exceeded budget.
            if (mapped == DraftCompileErrorCode.TimeOutOfBounds && existingCodes.Contains(DraftCompileErrorCode.BudgetExceeded)
                && pi.Message.Contains("durationUs", StringComparison.Ordinal))
            {
                continue;
            }
            if (existingCodes.Add(mapped))
            {
                issues.Add(new DraftCompileIssue(mapped, pi.EntryPath, pi.Message));
            }
        }
    }

    private static DraftCompileErrorCode MapPackageError(SkillPackageErrorCode code) => code switch
    {
        SkillPackageErrorCode.ExternalUrlForbidden => DraftCompileErrorCode.ExternalUrlForbidden,
        SkillPackageErrorCode.AbsolutePathForbidden or SkillPackageErrorCode.UnsafeEntryPath =>
            DraftCompileErrorCode.AbsolutePathOrTraversalForbidden,
        SkillPackageErrorCode.ScriptContentForbidden => DraftCompileErrorCode.ScriptOrExecutableForbidden,
        SkillPackageErrorCode.TimeOutOfBounds => DraftCompileErrorCode.TimeOutOfBounds,
        SkillPackageErrorCode.UnknownMarker => DraftCompileErrorCode.UnknownMarker,
        SkillPackageErrorCode.UnknownAnchor => DraftCompileErrorCode.UnknownAnchor,
        SkillPackageErrorCode.BudgetExceeded => DraftCompileErrorCode.BudgetExceeded,
        SkillPackageErrorCode.UnsafeTrackFlag => DraftCompileErrorCode.UnsafeTrackFlag,
        _ => DraftCompileErrorCode.InvalidTrackField
    };

    private static IReadOnlyList<SkillDraftChangeDiff> ComputeDiff(NineTrackWork? baseline, NineTrackWork compiled)
    {
        var diffs = new List<SkillDraftChangeDiff>();

        if (baseline is null)
        {
            diffs.Add(new(null, SkillDraftChangeKind.Added, "durationUs", $"设置总时长为 {compiled.DurationUs} us"));
            foreach (var kv in compiled.MarkersUs.OrderBy(k => k.Key, StringComparer.Ordinal))
                diffs.Add(new(null, SkillDraftChangeKind.Added, $"marker:{kv.Key}", $"新增标记 {kv.Key}={kv.Value} us"));
        }
        else
        {
            if (baseline.DurationUs != compiled.DurationUs)
                diffs.Add(new(null, SkillDraftChangeKind.Modified, "durationUs", $"总时长 {baseline.DurationUs} -> {compiled.DurationUs} us"));
            if (!string.Equals(baseline.Title, compiled.Title, StringComparison.Ordinal))
                diffs.Add(new(null, SkillDraftChangeKind.Modified, "title", $"标题 {baseline.Title} -> {compiled.Title}"));
            if (!string.Equals(baseline.CharacterId, compiled.CharacterId, StringComparison.Ordinal))
                diffs.Add(new(null, SkillDraftChangeKind.Modified, "characterId", $"角色 {baseline.CharacterId} -> {compiled.CharacterId}"));

            foreach (var kv in compiled.MarkersUs.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!baseline.MarkersUs.TryGetValue(kv.Key, out long oldVal))
                    diffs.Add(new(null, SkillDraftChangeKind.Added, $"marker:{kv.Key}", $"新增标记 {kv.Key}={kv.Value} us"));
                else if (oldVal != kv.Value)
                    diffs.Add(new(null, SkillDraftChangeKind.Modified, $"marker:{kv.Key}", $"标记 {kv.Key}: {oldVal} -> {kv.Value} us"));
            }
            foreach (var kv in baseline.MarkersUs.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!compiled.MarkersUs.ContainsKey(kv.Key))
                    diffs.Add(new(null, SkillDraftChangeKind.Removed, $"marker:{kv.Key}", $"移除标记 {kv.Key}"));
            }
        }

        DiffTrack(NineTrackKind.Motion, baseline?.Motion, compiled.Motion, x => x.Id, x => x.ClipRef, diffs);
        DiffTrack(NineTrackKind.Expression, baseline?.Expression, compiled.Expression, x => x.Id, x => x.Channel, diffs);
        DiffTrack(NineTrackKind.Weapon, baseline?.Weapon, compiled.Weapon, x => x.Id, x => x.WeaponKind.ToString(), diffs);
        DiffTrack(NineTrackKind.Vfx, baseline?.Vfx, compiled.Vfx, x => x.Id, x => x.AssetRef, diffs);
        DiffTrack(NineTrackKind.Camera, baseline?.Camera, compiled.Camera, x => x.Id, x => x.Framing, diffs);
        DiffTrack(NineTrackKind.Lighting, baseline?.Lighting, compiled.Lighting, x => x.Id, x => x.KeyLightHex, diffs);
        DiffTrack(NineTrackKind.Time, baseline?.Time, compiled.Time, x => x.Id, x => x.TargetId, diffs);
        DiffTrack(NineTrackKind.DesktopInteraction, baseline?.DesktopInteraction, compiled.DesktopInteraction, x => x.Id, x => x.Mode.ToString(), diffs);
        DiffTrack(NineTrackKind.Audio, baseline?.Audio, compiled.Audio, x => x.Id, x => x.CueRef, diffs);

        return diffs;
    }

    private static void DiffTrack<T>(
        NineTrackKind track,
        IReadOnlyList<T>? before,
        IReadOnlyList<T> after,
        Func<T, string> getId,
        Func<T, string> describe,
        List<SkillDraftChangeDiff> diffs) where T : class
    {
        var oldMap = new Dictionary<string, T>(StringComparer.Ordinal);
        if (before is not null)
        {
            for (int i = 0; i < before.Count; i++)
                oldMap[getId(before[i])] = before[i];
        }

        var newMap = new Dictionary<string, T>(StringComparer.Ordinal);
        for (int i = 0; i < after.Count; i++)
        {
            var item = after[i];
            string id = getId(item);
            newMap[id] = item;
            if (!oldMap.TryGetValue(id, out var prev))
                diffs.Add(new(track, SkillDraftChangeKind.Added, id, $"新增 {track}: {id} ({describe(item)})"));
            else if (!EqualityComparer<T>.Default.Equals(prev, item))
                diffs.Add(new(track, SkillDraftChangeKind.Modified, id, $"修改 {track}: {id} ({describe(item)})"));
        }

        if (before is not null)
        {
            for (int i = 0; i < before.Count; i++)
            {
                var item = before[i];
                string id = getId(item);
                if (!newMap.ContainsKey(id))
                    diffs.Add(new(track, SkillDraftChangeKind.Removed, id, $"移除 {track}: {id} ({describe(item)})"));
            }
        }
    }

    private static bool TryGetTrackArray(JsonElement container, string name, string prefix, List<DraftCompileIssue> issues, out JsonElement arr)
    {
        if (!TryGetPropertyCI(container, name, out arr))
            return false;
        if (arr.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{prefix}.{name}", $"轨道 {name} 必须为数组。"));
            return false;
        }
        return true;
    }

    private static bool EnsureObject(JsonElement el, string ctx, List<DraftCompileIssue> issues)
    {
        if (el.ValueKind == JsonValueKind.Object) return true;
        issues.Add(new(DraftCompileErrorCode.InvalidTrackField, ctx, $"{ctx} 必须为 JSON 对象。"));
        return false;
    }

    private static string ResolveItemId(JsonElement item, string fallback, HashSet<string> seen, string ctx, List<DraftCompileIssue> issues)
    {
        string id = TryGetString(item, "id")?.Trim() is { Length: > 0 } raw ? raw : fallback;
        if (!seen.Add(id))
            issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.id", $"{ctx}.id 存在重复 ID：{id}"));
        return id;
    }

    private static bool TryReadOptionalInt64(JsonElement item, string name, string ctx, List<DraftCompileIssue> issues, out long value, ref bool ok)
    {
        value = 0;
        if (!TryGetPropertyCI(item, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return false;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value))
            return true;
        issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.{name}", $"{ctx}.{name} 必须为整数微秒。"));
        ok = false;
        return false;
    }

    private static long ReadNonNegativeInt64(JsonElement item, string name, long defaultValue, string ctx, List<DraftCompileIssue> issues)
    {
        if (!TryGetPropertyCI(item, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt64(out long val) || val < 0)
        {
            issues.Add(new(DraftCompileErrorCode.TimeOutOfBounds, $"{ctx}.{name}", $"{ctx}.{name} 必须为非负整数。"));
            return defaultValue;
        }
        return val;
    }

    private static long ReadOptionalInt64(JsonElement item, string name, long defaultValue, string ctx, List<DraftCompileIssue> issues)
    {
        if (!TryGetPropertyCI(item, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long val))
            return val;
        issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.{name}", $"{ctx}.{name} 必须为整数。"));
        return defaultValue;
    }

    private static float ReadOptionalFloat(JsonElement item, string name, float defaultValue, string ctx, List<DraftCompileIssue> issues)
    {
        if (!TryGetPropertyCI(item, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double val) && double.IsFinite(val))
            return (float)val;
        issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.{name}", $"{ctx}.{name} 必须为有限数值。"));
        return defaultValue;
    }

    private static bool ReadOptionalBool(JsonElement item, string name, bool defaultValue, string ctx, List<DraftCompileIssue> issues)
    {
        if (!TryGetPropertyCI(item, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.{name}", $"{ctx}.{name} 必须为布尔值。"));
        return defaultValue;
    }

    private static TEnum ReadOptionalEnum<TEnum>(JsonElement item, string name, TEnum defaultValue, string ctx, List<DraftCompileIssue> issues)
        where TEnum : struct, Enum
    {
        if (!TryGetPropertyCI(item, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (el.ValueKind == JsonValueKind.String
            && Enum.TryParse<TEnum>(el.GetString(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }
        issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.{name}", $"{ctx}.{name} 取值无效。"));
        return defaultValue;
    }

    private static string ReadHexColor(JsonElement item, string name, string defaultValue, string ctx, List<DraftCompileIssue> issues)
    {
        string? raw = TryGetString(item, name)?.Trim();
        if (string.IsNullOrEmpty(raw)) return defaultValue;
        if (!HexColorRx.IsMatch(raw))
        {
            issues.Add(new(DraftCompileErrorCode.InvalidTrackField, $"{ctx}.{name}", $"{ctx}.{name} 必须为 #RRGGBB 或 #RRGGBBAA 颜色值。"));
            return defaultValue;
        }
        return raw;
    }

    private static string SanitizeLabel(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string trimmed = raw.Trim();
        return trimmed.Length > 128 ? trimmed[..128] : trimmed;
    }

    private static bool TryGetPropertyCI(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        TryGetPropertyCI(obj, name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static string ComputeShortSha256(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static HashSet<string> BuildDefaultAnchors()
    {
        var set = new HashSet<string>(SkillPackageValidationOptions.DefaultAllowedAnchors, StringComparer.OrdinalIgnoreCase);
        foreach (var alias in AnchorAliases.Keys)
            set.Add(alias);
        return set;
    }

    private static SkillDraftCompileResult Fail(List<DraftCompileIssue> issues, List<MissingSkillAsset> missing) =>
        new(false, null, issues, missing);
}
