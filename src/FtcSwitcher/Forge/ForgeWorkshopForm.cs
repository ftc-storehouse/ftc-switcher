using System.Drawing.Drawing2D;
using System.Text;
using FtcSwitcher.Companion;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Forge;

internal enum ForgeWorkspaceTab
{
    ModelInspection = 0,
    AiModeling = 1,
    Motion = 2,
    Vfx = 3,
    SkillDirector = 4,
    PersonaAndExport = 5
}

internal sealed record ForgeSampleEditCycleResult(
    ForgeEditResult EditResult,
    ForgeEditResult UndoResult,
    int UndoDepthAfterEdit,
    int UndoDepthAfterUndo,
    int RedoDepthAfterUndo);

/// <summary>
/// Project AETHER P3 Forge visual WinForms workbench (per 02-角色与演出制作规范 §4 &amp; §6).
/// Hosts all 6 unified workspaces sharing a single versioned 3-track project session:
/// 1. 模型体检 (CharacterCapabilityInspector)
/// 2. AI 建模 (ComfyUiDagClient + TRELLIS.2 / UniRig / HY-Motion)
/// 3. 动作 (BasicMotionCatalog + Sit-Stand-Sign choreography + foot-drift thresholds)
/// 4. 特效 (Low/High quality substitution + depth occlusion + reduced-flash/particle audit)
/// 5. 技能导演 (ForgeTimelineControl + ForgeProjectStore + FTCS1 upgrade + AiSkillDraftCompiler preview)
/// 6. 人格与导出 (Local persona + ForgeSkillExporter + SkillPackageValidator + redaction blocking).
/// </summary>
internal sealed class ForgeWorkshopForm : ModernFormBase
{
    private const string CanonicalDraftSampleJson = """
{
  "schema": "ftcskill/v2-draft",
  "title": "一羽破晓 · AI 编排草稿",
  "durationUs": 5200000,
  "markers": { "impact": 2920000 },
  "tracks": {
    "motion": [{ "clip": "builtin:dawn_ultimate", "contactAt": "impact" }],
    "vfx": [{ "asset": "draft:arc", "anchor": "blade.tip", "at": "impact", "fallback": "draft:arc-atlas", "maxParticles": 1200 }],
    "camera": [{ "framing": "impact_silhouette", "startUs": 2920000, "endUs": 3400000, "yawDeg": 18, "pitchDeg": -6, "zoom": 1.32, "isCut": true }],
    "audio": [{ "cue": "draft:hit", "at": "impact" }]
  }
}
""";

    private const string SampleTrellisWorkflowJson = """
{
  "1": { "class_type": "LoadImage", "inputs": { "image": "ref.png" } },
  "2": { "class_type": "Trellis2ImageTo3D", "inputs": { "image": ["1", 0], "seed": 1, "ss_sampling_steps": 16, "ss_guidance_strength": 6.5, "texture_size": 1024, "simplify": 0.92, "filename_prefix": "forge_prop" } }
}
""";

    private const string SampleUniRigWorkflowJson = """
{
  "10": { "class_type": "UniRigAutoRig", "inputs": { "mesh": "prop.glb", "skeleton_preset": "vrm_humanoid_anime", "include_secondary_bones": true, "max_influences": 4, "seed": 42, "output_format": "vrm", "filename_prefix": "forge_rig" } }
}
""";

    private const string SampleHyMotionWorkflowJson = """
{
  "20": { "class_type": "HYMotionTextToMotion", "inputs": { "prompt": "raise sign calmly", "duration_sec": 2.4, "fps": 60, "seed": 42, "guidance_scale": 5.0, "skeleton_format": "vrma", "filename_prefix": "forge_motion" } }
}
""";

    private readonly ForgeProjectStore _projectStore;
    private readonly SkillAssetCatalog _draftCatalog;
    private ForgeProjectSession _session;
    private ComfyUiDagClient _comfyClient = new(ComfyUiClientOptions.DisabledDefault);
    private CancellationTokenSource? _comfyCts;
    private ForgeWorkspaceTab _activeWorkspace = ForgeWorkspaceTab.SkillDirector;

    private CharacterCapabilityReport? _lastInspectionReport;
    private string _lastInspectionError = string.Empty;
    private SkillDraftCompileResult? _lastDraftResult;
    private ForgeExportResult? _lastExportResult;
    private string _lastLockedTrackNotice = string.Empty;
    private string _lastAffectedTracksText = "初始版本 v1（尚未编辑）";
    private string _lastExportBlockText = string.Empty;
    private bool _exportBlockedBannerVisible;
    private int _editSequenceCounter;

    // Shell layout
    private readonly Panel _navRail = new();
    private readonly Panel _contentHost = new();
    private readonly Panel _statusBar = new();
    private readonly Label _statusLabel = new();
    private readonly Label _projectBadgeLabel = new();
    private readonly ModernRoundedButton[] _navButtons = new ModernRoundedButton[6];
    private readonly Panel[] _workspacePages = new Panel[6];
    private readonly ModernRoundedButton _themeToggleBtn;

    // Workspace 0: Model Inspection
    private readonly Panel _modelDropCard = new();
    private readonly Label _modelSummaryLabel = new();
    private readonly ListView _tierMatrixList = new();
    private readonly TextBox _boneAndExprSummaryBox = new();
    private readonly ListView _arkit52List = new();
    private readonly Label _arkitFooterLabel = new();

    // Workspace 1: AI Modeling (ComfyUI)
    private readonly Label _comfyStatusBadge = new();
    private readonly CheckBox _comfyEnabledCheck = new();
    private readonly TextBox _comfyEndpointBox = new();
    private readonly CheckBox _comfyAllowRemoteCheck = new();
    private readonly ComboBox _comfyPipelineCombo = new();
    private readonly TextBox _trellisImageBox = new();
    private readonly NumericUpDown _trellisStepsUpDown = new();
    private readonly NumericUpDown _trellisTexUpDown = new();
    private readonly TextBox _uniRigMeshBox = new();
    private readonly TextBox _uniRigPresetBox = new();
    private readonly CheckBox _uniRigSecondaryCheck = new();
    private readonly TextBox _hyPromptBox = new();
    private readonly NumericUpDown _hyDurationUpDown = new();
    private readonly NumericUpDown _hyFpsUpDown = new();
    private readonly Label _comfyFallbackBanner = new();
    private readonly TextBox _comfyOutputBox = new();

    // Workspace 2: Motion
    private readonly ListView _motionCatalogList = new();
    private readonly TextBox _motionSequenceBox = new();
    private readonly TextBox _motionRetargetSpecBox = new();

    // Workspace 3: VFX
    private readonly CheckBox _vfxReducedFlashCheck = new();
    private readonly CheckBox _vfxReducedMotionCheck = new();
    private readonly Label _vfxAuditSummaryLabel = new();
    private readonly ListView _vfxCuesList = new();
    private readonly ListView _vfxTierMatrixList = new();

    // Workspace 4: Skill Director (Core)
    private readonly ForgeTimelineControl _timeline;
    private readonly Label _directorProjectInfoLabel = new();
    private readonly Label _directorAffectedTracksLabel = new();
    private readonly Label _directorLockedNoticeLabel = new();
    private readonly ModernRoundedButton _undoBtn;
    private readonly ModernRoundedButton _redoBtn;
    private readonly ModernRoundedButton _saveBtn;
    private readonly ModernRoundedButton _applyDraftBtn;
    private readonly TextBox _ftcs1InputBox = new();
    private readonly TextBox _ftcs1PreviewBox = new();
    private readonly TextBox _draftJsonBox = new();
    private readonly Label _draftSafetyBanner = new();
    private readonly TextBox _draftOutputBox = new();

    // Workspace 5: Persona & Export
    private readonly TextBox _personaNameBox = new();
    private readonly ComboBox _personaToneCombo = new();
    private readonly TextBox _canaryAccountBox = new();
    private readonly TextBox _canaryUserBox = new();
    private readonly TextBox _canaryPathBox = new();
    private readonly TextBox _exportMetaNoteBox = new();
    private readonly CheckBox _injectDemoUnauthorizedCheck = new();
    private readonly CheckBox _injectDemoLeakCheck = new();
    private readonly Panel _exportBlockBanner = new();
    private readonly Label _exportBlockBannerLabel = new();
    private readonly ListView _exportAssetAuditList = new();
    private readonly ListView _exportReasonsList = new();
    private readonly TextBox _exportOutputBox = new();

    internal ForgeWorkspaceTab ActiveWorkspace => _activeWorkspace;
    internal ForgeTimelineControl TimelineControl => _timeline;
    internal ForgeProjectStore ProjectStore => _projectStore;
    internal ForgeProjectSession CurrentSession => _session;
    internal CharacterCapabilityReport? LastInspectionReport => _lastInspectionReport;
    internal string LastInspectionError => _lastInspectionError;
    internal SkillDraftCompileResult? LastDraftCompileResult => _lastDraftResult;
    internal ForgeExportResult? LastExportResult => _lastExportResult;
    internal string LastLockedTrackNotice => _lastLockedTrackNotice;
    internal string LastAffectedTracksDisplay => _lastAffectedTracksText;
    internal string LastExportBlockBannerText => _lastExportBlockText;
    internal bool IsExportBlockedVisible => _exportBlockedBannerVisible;
    internal ComfyUiClientOptions CurrentComfyUiOptions => BuildComfyUiOptionsFromControls();

    public ForgeWorkshopForm(SwitcherPalette? palette = null, string? projectStorageDirectory = null)
        : base(palette ?? GlobalPalette)
    {
        AnimateEntrance = false;
        AllowDrop = true;
        ShowInTaskbar = true;
        DragHeaderHeight = 56;
        Text = "FTC Switcher · Project AETHER P3 创作工坊";
        Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);
        ClientSize = new Size(ScalePx(1200), ScalePx(790));
        MinimumSize = new Size(ScalePx(1000), ScalePx(660));

        _projectStore = new ForgeProjectStore(projectStorageDirectory);
        _draftCatalog = BuildDefaultDraftCatalog();
        _timeline = new ForgeTimelineControl(Palette);
        _session = _projectStore.CreateDawnProject("dawn_r");

        _themeToggleBtn = MakeFlatButton("◐ 切换明暗主题");
        _undoBtn = MakeFlatButton("↶ 撤销 (0)");
        _redoBtn = MakeFlatButton("↷ 重做 (0)");
        _saveBtn = MakeFlatButton("💾 保存版本", primary: true, Palette.AccentAccount);
        _applyDraftBtn = MakeFlatButton("✓ 用户显式确认应用三轨草稿", primary: true, Palette.AccentAntigravity);
        _applyDraftBtn.Enabled = false;

        BuildShellLayout();
        BuildWorkspace0ModelInspection();
        BuildWorkspace1AiModeling();
        BuildWorkspace2Motion();
        BuildWorkspace3Vfx();
        BuildWorkspace4SkillDirector();
        BuildWorkspace5PersonaAndExport();

        WireTimelineCallbacks();
        WireDragAndDrop();

        LoadCanonicalDawnProject();
        SwitchWorkspace(ForgeWorkspaceTab.SkillDirector);
        ApplyThemeToCustomWidgets();
    }

    // ==================== Public / Internal Testable Workflow Helpers ====================

    internal void SwitchWorkspace(ForgeWorkspaceTab tab)
    {
        _activeWorkspace = tab;
        int idx = (int)tab;
        for (int i = 0; i < _workspacePages.Length; i++)
        {
            _workspacePages[i].Visible = (i == idx);
            if (_navButtons[i] is not null)
            {
                _navButtons[i].IsPrimary = (i == idx);
                _navButtons[i].AccentOverride = (i == idx) ? Palette.AccentAntigravity : null;
            }
        }

        if (tab == ForgeWorkspaceTab.Vfx)
            RefreshVfxWorkspace();
        else if (tab == ForgeWorkspaceTab.PersonaAndExport)
            RefreshExportAssetAuditTable();

        UpdateStatusBar($"已切换工作区：{GetWorkspaceDisplayName(tab)}");
    }

    internal ForgeProjectSession LoadCanonicalDawnProject()
    {
        _session = _projectStore.CreateDawnProject("dawn_r");
        _lastLockedTrackNotice = string.Empty;
        _lastAffectedTracksText = "v1（《一羽破晓》标准 3 可编辑轨 + 6 锁定模板轨）";
        _timeline.SetWork(_session.CurrentWork, preservePlayhead: false);
        _timeline.SeekSilent(FtcsUpgradeMapper.DawnImpactUs);
        RefreshDirectorBindings();
        RefreshVfxWorkspace();
        RefreshExportAssetAuditTable();
        UpdateStatusBar("已载入标准样片《一羽破晓》（5.20s / 2.92s 命中红线）。");
        return _session;
    }

    internal CharacterCapabilityReport? InspectModelFile(string path)
    {
        _lastInspectionError = string.Empty;
        if (!CharacterCapabilityInspector.TryInspectFile(path, out var report, out var err) || report is null)
        {
            _lastInspectionReport = null;
            _lastInspectionError = err;
            _modelSummaryLabel.Text = $"体检失败：{err}";
            _boneAndExprSummaryBox.Text = err;
            _tierMatrixList.Items.Clear();
            _arkit52List.Items.Clear();
            _arkitFooterLabel.Text = "未加载有效 .vrm / .glb 模型。";
            UpdateStatusBar($"模型体检失败：{err}");
            return null;
        }

        _lastInspectionReport = report;
        RenderInspectionReport(report);
        UpdateStatusBar($"模型只读体检完成：{report.DisplayName}（最高等级 {report.HighestPassedTier}，零修改原件）");
        return report;
    }

    internal static string? ResolveBuiltInModelPath(string fileName = "Sendagaya_Shibu.vrm")
    {
        var dir = True3DModelLibrary.ResolveBuiltInModelsDir();
        if (dir is not null)
        {
            var direct = Path.Combine(dir, fileName);
            if (File.Exists(direct))
                return direct;
        }

        // Also search upward from working directory & base directory for repo assets/models/
        string[] roots = [AppContext.BaseDirectory, Environment.CurrentDirectory];
        foreach (var root in roots)
        {
            try
            {
                var info = new DirectoryInfo(root);
                for (int i = 0; i < 8 && info is not null; i++, info = info.Parent)
                {
                    var cand = Path.Combine(info.FullName, "assets", "models", fileName);
                    if (File.Exists(cand))
                        return cand;
                }
            }
            catch { }
        }
        return null;
    }

    internal ForgeSampleEditCycleResult ApplySampleMotionEditAndUndo()
    {
        string clipId = $"sample_wave_{++_editSequenceCounter}";
        long dur = _session.CurrentWork.DurationUs;
        long startUs = Math.Max(0L, dur - Math.Min(1_000_000L, dur / 2L));
        long endUs = dur;
        var editRes = ExecuteTrackEdit(new AddMotionClipCommand(
            new MotionTrackClip(clipId, startUs, endUs, "builtin:wave_hand", BoneMask: "upper_body"),
            Summary: $"添加示例动作 {clipId}"));
        int undoDepthAfterEdit = _session.UndoDepth;

        var undoRes = UndoLastEdit();
        return new ForgeSampleEditCycleResult(
            EditResult: editRes,
            UndoResult: undoRes,
            UndoDepthAfterEdit: undoDepthAfterEdit,
            UndoDepthAfterUndo: _session.UndoDepth,
            RedoDepthAfterUndo: _session.RedoDepth);
    }

    internal ForgeEditResult ExecuteTrackEdit(ForgeEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var result = _session.Execute(command);
        if (!result.Success && result.ErrorCode == ForgeEditErrorCode.LockedTrackReadOnly)
        {
            _lastLockedTrackNotice = $"{ForgeTimelineControl.LockedTrackNoticePrefix}：{result.Message}";
            _directorLockedNoticeLabel.Text = _lastLockedTrackNotice;
            _directorLockedNoticeLabel.Visible = true;
            UpdateStatusBar(_lastLockedTrackNotice);
            return result;
        }

        if (result.Success)
        {
            _lastLockedTrackNotice = string.Empty;
            _timeline.SetWork(_session.CurrentWork, preservePlayhead: true);
            RefreshDirectorBindings();
            RefreshVfxWorkspace();
            UpdateStatusBar(result.Message);
        }
        else
        {
            UpdateStatusBar($"编辑被拒绝：{result.Message}");
        }
        return result;
    }

    internal ForgeEditResult UndoLastEdit()
    {
        var result = _session.Undo();
        if (result.Success)
        {
            _timeline.SetWork(_session.CurrentWork, preservePlayhead: true);
            RefreshDirectorBindings();
            RefreshVfxWorkspace();
        }
        UpdateStatusBar(result.Message);
        return result;
    }

    internal ForgeEditResult RedoLastEdit()
    {
        var result = _session.Redo();
        if (result.Success)
        {
            _timeline.SetWork(_session.CurrentWork, preservePlayhead: true);
            RefreshDirectorBindings();
            RefreshVfxWorkspace();
        }
        UpdateStatusBar(result.Message);
        return result;
    }

    internal ForgeSavedSnapshot SaveCurrentProject(string? summary = null)
    {
        var snap = _projectStore.SaveProject(_session.ProjectId, summary ?? $"工坊保存 v{_session.SavedVersion + 1}");
        string tracksText = snap.AffectedTracks.Count == 0
            ? "无轨道变更"
            : string.Join(", ", snap.AffectedTracks.Select(ForgeTimelineControl.GetTrackDisplayName));
        _lastAffectedTracksText = $"已保存 v{snap.Version} · 受影响轨道：[{tracksText}]";
        RefreshDirectorBindings();
        UpdateStatusBar(_lastAffectedTracksText);
        return snap;
    }

    internal bool TryImportFtcs1Code(string ftcs1Code, out string error, int? manualEquipOrder = null)
    {
        _ftcs1InputBox.Text = ftcs1Code ?? string.Empty;
        if (!_projectStore.TryImportFromFtcs1(ftcs1Code, out var imported, out error, manualEquipOrder: manualEquipOrder)
            || imported is null)
        {
            _ftcs1PreviewBox.Text = $"FTCS1 导入失败：{error}";
            UpdateStatusBar($"FTCS1 导入失败：{error}");
            return false;
        }

        _session = imported;
        _lastAffectedTracksText = $"v{_session.SavedVersion}（从 FTCS1 无损升级导入，6 轨已冻结为只读模板）";
        _timeline.SetWork(_session.CurrentWork, preservePlayhead: false);
        if (_session.CurrentWork.MarkersUs.TryGetValue("impact", out long impUs))
            _timeline.SeekSilent(impUs);
        RefreshDirectorBindings();
        RefreshVfxWorkspace();
        RefreshExportAssetAuditTable();
        UpdateStatusBar($"已从 FTCS1 无损升级导入：{_session.CurrentWork.Title}");
        return true;
    }

    internal SkillDraftCompileResult CompileDraftJson(string json)
    {
        _draftJsonBox.Text = json ?? string.Empty;
        var result = AiSkillDraftCompiler.Compile(
            json ?? string.Empty,
            _draftCatalog,
            SkillDraftBudget.Default,
            _session.CurrentWork);
        _lastDraftResult = result;
        RenderDraftCompileResult(result);
        return result;
    }

    internal ForgeEditResult? ApplyCompiledDraftExplicitly()
    {
        if (_lastDraftResult is not { Success: true, Draft: not null })
        {
            UpdateStatusBar("请先编译合法的 AI 草稿后再显式确认应用。");
            return null;
        }

        var draftWork = _lastDraftResult.Draft.Work;
        var commands = new List<ForgeEditCommand>();
        if (draftWork.Motion.Count > 0)
            commands.Add(new ReplaceMotionTrackCommand(draftWork.Motion, "应用已确认 AI 草稿动作轨"));
        if (draftWork.Vfx.Count > 0)
            commands.Add(new ReplaceVfxTrackCommand(draftWork.Vfx, "应用已确认 AI 草稿特效轨"));
        if (draftWork.Camera.Count > 0)
            commands.Add(new ReplaceCameraTrackCommand(draftWork.Camera, "应用已确认 AI 草稿镜头轨"));

        if (commands.Count == 0)
        {
            UpdateStatusBar("草稿未包含可编辑三轨变更。");
            return null;
        }

        var res = ExecuteTrackEdit(new CompositeForgeCommand(commands, "用户显式确认应用 AI 草稿（仅三轨，未自动装备/未绑热键）"));
        return res;
    }

    internal ForgeExportResult RunExportPrecheck(ForgeExportRequest? requestOverride = null)
    {
        var req = requestOverride ?? BuildDefaultExportRequest();
        var result = ForgeSkillExporter.Export(req);
        _lastExportResult = result;
        RenderExportResult(result);
        return result;
    }

    internal ForgeExportResult ExportCurrentProjectTo(string path) =>
        ExportCurrentProjectTo(path, requestOverride: null);

    internal ForgeExportResult ExportCurrentProjectTo(string path, ForgeExportRequest? requestOverride)
    {
        var req = requestOverride ?? BuildDefaultExportRequest();
        var result = ForgeSkillExporter.ExportToFile(req, path);
        _lastExportResult = result;
        RenderExportResult(result);
        return result;
    }

    internal ComfyUiWorkflowPatchResult BuildPatchedComfyUiWorkflow(string? pipelineKind = null)
    {
        string kind = string.IsNullOrWhiteSpace(pipelineKind)
            ? (_comfyPipelineCombo.SelectedItem as string ?? "TRELLIS.2")
            : pipelineKind.Trim();

        ComfyUiWorkflowPatchResult res = kind.ToUpperInvariant() switch
        {
            "UNIRIG" => ComfyUiWorkflowPatcher.InjectUniRigParameters(
                SampleUniRigWorkflowJson,
                new UniRigWorkflowParameters(
                    InputMesh: string.IsNullOrWhiteSpace(_uniRigMeshBox.Text) ? "dawn_prop.glb" : _uniRigMeshBox.Text.Trim(),
                    SkeletonPreset: string.IsNullOrWhiteSpace(_uniRigPresetBox.Text) ? "vrm_humanoid_anime" : _uniRigPresetBox.Text.Trim(),
                    IncludeSecondaryBones: _uniRigSecondaryCheck.Checked,
                    MaxBoneInfluences: 4,
                    OutputFormat: "vrm",
                    OutputPrefix: "forge_rig")),
            "HY-MOTION" => ComfyUiWorkflowPatcher.InjectHyMotionParameters(
                SampleHyMotionWorkflowJson,
                new HyMotionWorkflowParameters(
                    MotionPrompt: string.IsNullOrWhiteSpace(_hyPromptBox.Text) ? "calm bow and wave hand" : _hyPromptBox.Text.Trim(),
                    DurationSec: (double)_hyDurationUpDown.Value,
                    Fps: (int)_hyFpsUpDown.Value,
                    Seed: 20261218,
                    GuidanceScale: 5.5,
                    SkeletonFormat: "vrma",
                    OutputPrefix: "forge_motion")),
            _ => ComfyUiWorkflowPatcher.InjectTrellis2Parameters(
                SampleTrellisWorkflowJson,
                new Trellis2WorkflowParameters(
                    InputImage: string.IsNullOrWhiteSpace(_trellisImageBox.Text) ? "dawn_wing_ref.png" : _trellisImageBox.Text.Trim(),
                    Seed: 20261218,
                    SparseStructureSteps: (int)_trellisStepsUpDown.Value,
                    GuidanceStrength: 7.5,
                    TextureSize: (int)_trellisTexUpDown.Value,
                    MeshSimplifyRatio: 0.94,
                    OutputPrefix: "forge_trellis"))
        };

        _comfyOutputBox.Text = res.Success
            ? $"[{kind}] 参数注入成功（命中节点：{string.Join(", ", res.MatchedNodeIds)}，修改字段：{res.AppliedPatchCount}）\r\n\r\n{res.PatchedWorkflowJson}"
            : $"[{kind}] 参数注入失败：{res.Error}";
        return res;
    }

    internal async Task<ComfyUiSubmitResult> SubmitCurrentComfyUiTaskAsync(CancellationToken ct = default)
    {
        RebuildComfyClient();
        var patched = BuildPatchedComfyUiWorkflow();
        if (!patched.Success || patched.PatchedWorkflowJson is null)
        {
            var errMsg = patched.Error ?? "Workflow 参数注入失败。";
            var fallback = ComfyUiManualImportFallback.Create(ComfyUiFailureKind.InvalidWorkflowJson, errMsg);
            RenderComfyFallback(fallback);
            return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), null,
                ComfyUiFailureKind.InvalidWorkflowJson, errMsg, fallback);
        }

        _comfyCts?.Cancel();
        _comfyCts?.Dispose();
        _comfyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var submitRes = await _comfyClient.SubmitWorkflowAsync(patched.PatchedWorkflowJson, ct: _comfyCts.Token).ConfigureAwait(true);
        if (submitRes.Success)
        {
            _comfyFallbackBanner.Text = $"ComfyUI 任务已入队：prompt_id={submitRes.PromptId}（队列序号 {submitRes.QueueNumber}）。随时可点击“显式取消/中断”。";
            _comfyOutputBox.Text = $"提交成功：{submitRes.Message}\r\nPromptId: {submitRes.PromptId}\r\nHTTP: {submitRes.HttpStatusCode}";
        }
        else
        {
            if (submitRes.Fallback is not null)
                RenderComfyFallback(submitRes.Fallback);
            _comfyOutputBox.Text = $"未执行远端/本地生成（{submitRes.FailureKind}）：{submitRes.Message}\r\n" +
                $"优雅降级建议：{submitRes.Fallback?.SuggestedAction ?? "请改用手工导入本地素材。"}";
        }

        UpdateStatusBar(submitRes.Message);
        return submitRes;
    }

    internal async Task<ComfyUiInterruptResult> CancelCurrentComfyUiTaskAsync(CancellationToken ct = default)
    {
        _comfyCts?.Cancel();
        RebuildComfyClient();
        var res = await _comfyClient.InterruptAsync(promptId: null, ct: ct).ConfigureAwait(true);
        if (res.Fallback is not null)
            RenderComfyFallback(res.Fallback);
        _comfyOutputBox.Text = $"显式取消结果（{res.FailureKind}）：{res.Message}";
        UpdateStatusBar(res.Message);
        return res;
    }

    internal string SimulateSitStandHoldSignSequence()
    {
        var fsm = new MotionFsmInertializer(BasicMotionState.SitDown);
        var sb = new StringBuilder();
        sb.AppendLine("【连续姿态编排演练：坐下 → 起身 → 举牌 → 落手 → 坐回】");
        sb.AppendLine($"初始状态：{fsm.CurrentState}（Posture={fsm.Posture}）");

        fsm.Request(BasicMotionState.HoldSign, "approval_event");
        for (int i = 0; i < 80; i++) fsm.Update(1f / 60f);
        sb.AppendLine($"触发举牌后 (1.33s)：State={fsm.CurrentState}, SignPhase={fsm.SignPhase}, Posture={fsm.Posture}, SignRaise01={fsm.CurrentPose.SignRaise01:0.00}");

        fsm.LowerSign(BasicMotionState.SitDown, "user_returned_session");
        for (int i = 0; i < 110; i++) fsm.Update(1f / 60f);
        sb.AppendLine($"落手并坐回后 (3.17s)：State={fsm.CurrentState}, Posture={fsm.Posture}, SeatContact01={fsm.CurrentPose.SeatContact01:0.00}, 残余偏移={fsm.ResidualOffsetMagnitude:0.0000}");
        sb.AppendLine("状态迁移轨迹：");
        foreach (var rec in fsm.TransitionLog)
            sb.AppendLine($"  t={rec.AtTimeSec:0.00}s  {rec.FromState} -> {rec.PhaseTag}  (reason={rec.Reason}, halfLife={rec.HalfLifeSec:0.00}s)");

        string text = sb.ToString();
        _motionSequenceBox.Text = text;
        return text;
    }

    public override void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        base.ApplyStyleUpdate(palette, cornerStyle, opacityPercent);
        ApplyThemeToCustomWidgets();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _comfyCts?.Cancel(); } catch { }
            _comfyCts?.Dispose();
            _comfyCts = null;
            _comfyClient.Dispose();
        }
        base.Dispose(disposing);
    }

    // ==================== Shell & Navigation ====================

    private void BuildShellLayout()
    {
        var header = CreateModernHeader(
            "Project AETHER · P3 创作工坊",
            "六大统一工作区 · 三轨可编辑时间轴（Motion/VFX/Camera）· 6 轨只读模板 · 脱敏发布门禁",
            Palette.AccentAntigravity,
            heightDip: 56,
            showDivider: true);
        header.Dock = DockStyle.Top;
        Controls.Add(header);

        _statusBar.Dock = DockStyle.Bottom;
        _statusBar.Height = ScalePx(28);
        _statusBar.BackColor = Palette.CardBackground;
        _statusBar.Tag = "themed_card";
        _statusBar.Padding = new Padding(ScalePx(12), 0, ScalePx(12), 0);
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
        _statusLabel.ForeColor = Palette.TextSecondary;
        _statusLabel.Tag = "themed_sub";
        _statusBar.Controls.Add(_statusLabel);
        Controls.Add(_statusBar);

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Palette.Surface,
            Tag = "themed_surface"
        };
        Controls.Add(body);
        body.BringToFront();

        _navRail.Dock = DockStyle.Left;
        _navRail.Width = ScalePx(194);
        _navRail.BackColor = Palette.CardBackground;
        _navRail.Tag = "themed_card";
        _navRail.Padding = new Padding(ScalePx(10), ScalePx(12), ScalePx(10), ScalePx(12));
        body.Controls.Add(_navRail);

        _contentHost.Dock = DockStyle.Fill;
        _contentHost.BackColor = Palette.Surface;
        _contentHost.Tag = "themed_surface";
        _contentHost.Padding = new Padding(ScalePx(12));
        body.Controls.Add(_contentHost);
        _contentHost.BringToFront();

        var navList = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 7,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        navList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var navTitle = new Label
        {
            Text = "六区导航（02 §4）",
            Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            Tag = "themed_sub",
            Height = ScalePx(24),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        navList.Controls.Add(navTitle, 0, 0);

        (ForgeWorkspaceTab Tab, string Label)[] tabs =
        [
            (ForgeWorkspaceTab.ModelInspection, "1. 模型体检"),
            (ForgeWorkspaceTab.AiModeling, "2. AI 建模 (ComfyUI)"),
            (ForgeWorkspaceTab.Motion, "3. 动作"),
            (ForgeWorkspaceTab.Vfx, "4. 特效"),
            (ForgeWorkspaceTab.SkillDirector, "5. 技能导演 ★"),
            (ForgeWorkspaceTab.PersonaAndExport, "6. 人格与导出")
        ];

        for (int i = 0; i < tabs.Length; i++)
        {
            var captured = tabs[i].Tab;
            var btn = MakeFlatButton(tabs[i].Label, primary: captured == ForgeWorkspaceTab.SkillDirector);
            btn.Dock = DockStyle.Fill;
            btn.Height = ScalePx(36);
            btn.Margin = new Padding(0, ScalePx(4), 0, 0);
            btn.Click += (_, _) => SwitchWorkspace(captured);
            _navButtons[i] = btn;
            navList.Controls.Add(btn, 0, i + 1);

            var page = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Palette.Surface,
                Tag = "themed_surface",
                Visible = false
            };
            _workspacePages[i] = page;
            _contentHost.Controls.Add(page);
        }

        _navRail.Controls.Add(navList);

        var railFooter = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = ScalePx(148),
            BackColor = Color.Transparent
        };
        _projectBadgeLabel.Dock = DockStyle.Top;
        _projectBadgeLabel.Height = ScalePx(98);
        _projectBadgeLabel.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _projectBadgeLabel.ForeColor = Palette.TextSecondary;
        _projectBadgeLabel.Tag = "themed_sub";
        railFooter.Controls.Add(_projectBadgeLabel);

        _themeToggleBtn.Dock = DockStyle.Bottom;
        _themeToggleBtn.Height = ScalePx(34);
        _themeToggleBtn.Click += (_, _) =>
        {
            var next = Palette.IsDark ? SwitcherPalette.CloudCream : SwitcherPalette.ObsidianAurora;
            ApplyStyleUpdate(next, CornerStyle, GlobalOpacityPercent);
            UpdateStatusBar(next.IsDark ? "已切换暗色工坊主题。" : "已切换浅色工坊主题。");
        };
        railFooter.Controls.Add(_themeToggleBtn);
        _navRail.Controls.Add(railFooter);
    }

    // ==================== Workspace 0: 模型体检 ====================

    private void BuildWorkspace0ModelInspection()
    {
        var page = _workspacePages[(int)ForgeWorkspaceTab.ModelInspection];
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(92)));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(225)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        page.Controls.Add(root);

        _modelDropCard.Dock = DockStyle.Fill;
        _modelDropCard.BackColor = Palette.CardBackground;
        _modelDropCard.Tag = "themed_card";
        _modelDropCard.AllowDrop = true;
        _modelDropCard.Padding = new Padding(ScalePx(10));
        _modelDropCard.DragEnter += OnModelDragEnter;
        _modelDropCard.DragDrop += OnModelDragDrop;

        var topFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = ScalePx(38),
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent
        };

        void AddBuiltInInspectButton(string caption, string fileName, bool primary = false)
        {
            var b = MakeFlatButton(caption, primary: primary);
            b.Size = new Size(ScalePx(176), ScalePx(32));
            b.Margin = new Padding(0, 0, ScalePx(8), 0);
            b.Click += (_, _) =>
            {
                var p = ResolveBuiltInModelPath(fileName);
                if (p is null) UpdateStatusBar($"未找到内置模型：{fileName}");
                else InspectModelFile(p);
            };
            topFlow.Controls.Add(b);
        }

        AddBuiltInInspectButton("一键体检 Sendagaya_Shibu", "Sendagaya_Shibu.vrm", primary: true);
        AddBuiltInInspectButton("体检 Sendagaya_Shino", "Sendagaya_Shino.vrm");
        AddBuiltInInspectButton("体检 Vita.vrm", "Vita.vrm");

        var browseBtn = MakeFlatButton("选择本地 .vrm / .glb...");
        browseBtn.Size = new Size(ScalePx(164), ScalePx(32));
        browseBtn.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择本地 .vrm 或 .glb 模型（只读体检，不修改原件）",
                Filter = "3D 模型 (*.vrm;*.glb)|*.vrm;*.glb|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                InspectModelFile(dlg.FileName);
        };
        topFlow.Controls.Add(browseBtn);
        _modelDropCard.Controls.Add(topFlow);

        _modelSummaryLabel.Dock = DockStyle.Bottom;
        _modelSummaryLabel.Height = ScalePx(28);
        _modelSummaryLabel.TextAlign = ContentAlignment.MiddleLeft;
        _modelSummaryLabel.Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi);
        _modelSummaryLabel.ForeColor = Palette.TextPrimary;
        _modelSummaryLabel.Tag = "themed_title";
        _modelSummaryLabel.Text = "拖放本地 .vrm / .glb 到此处，或点击上方一键只读体检内置模型（绝不修改原件）。";
        _modelDropCard.Controls.Add(_modelSummaryLabel);
        root.Controls.Add(_modelDropCard, 0, 0);

        // Middle 2-column matrix & bone/expression audit
        var midSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, ScalePx(8), 0, ScalePx(8)),
            BackColor = Color.Transparent
        };
        midSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56f));
        midSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44f));
        midSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(midSplit, 0, 1);

        var matrixCard = CreateSectionCard("4 级能力矩阵（造型 / 人形 / 表情 / 精细面捕）");
        ConfigureListView(_tierMatrixList,
            ("能力等级", 128), ("状态", 72), ("核心指标", 175), ("缺失降级策略", 210));
        matrixCard.Controls.Add(_tierMatrixList);
        _tierMatrixList.BringToFront();
        midSplit.Controls.Add(matrixCard, 0, 0);

        var boneCard = CreateSectionCard("实权骨 ≤128 零溢出 & 15 表情组 / 41 形变目标分离统计");
        boneCard.Margin = new Padding(ScalePx(8), 0, 0, 0);
        ConfigureReadOnlyTextBox(_boneAndExprSummaryBox, mono: true);
        _boneAndExprSummaryBox.Text = "等待体检：将分别核验 MaxGpuBones=128 实权骨紧缩溢出数、15 组 VRM 表情组与单图元 41 形变目标。";
        boneCard.Controls.Add(_boneAndExprSummaryBox);
        _boneAndExprSummaryBox.BringToFront();
        midSplit.Controls.Add(boneCard, 1, 0);

        // Bottom 52-channel ARKit mapping table
        var arkitCard = CreateSectionCard("52 通道 ARKit 精细面捕标定与缺失/降级映射表");
        ConfigureListView(_arkit52List,
            ("ARKit 通道", 145), ("区域", 82), ("支持状态", 95), ("互斥组", 135), ("目标绑定 / 降级说明", 360));
        _arkitFooterLabel.Dock = DockStyle.Bottom;
        _arkitFooterLabel.Height = ScalePx(22);
        _arkitFooterLabel.TextAlign = ContentAlignment.MiddleLeft;
        _arkitFooterLabel.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _arkitFooterLabel.ForeColor = Palette.TextSecondary;
        _arkitFooterLabel.Tag = "themed_sub";
        _arkitFooterLabel.Text = "共 52 个 ARKit 标准输入通道；缺失项将明确报告为“未支持”或给出降级映射，绝不伪通过。";
        arkitCard.Controls.Add(_arkit52List);
        arkitCard.Controls.Add(_arkitFooterLabel);
        _arkit52List.BringToFront();
        root.Controls.Add(arkitCard, 0, 2);
    }

    private void RenderInspectionReport(CharacterCapabilityReport r)
    {
        var audit = r.Humanoid.BoneWeightAudit;
        string overflowStatus = audit is null
            ? "无蒙皮"
            : (audit.FitsWithoutWeightedLoss ? "0 溢出（通过 ≤128）" : $"溢出 {audit.OverflowedWeightedJointCount} 骨");

        _modelSummaryLabel.Text =
            $"模型：{r.DisplayName}（{r.SourceLabel}） | 只读校验={r.ReadOnlyVerified} | 最高通过等级：{r.HighestPassedTier} | 实权骨：{audit?.UniqueWeightedJointCount ?? 0}/128（{overflowStatus}）";

        _tierMatrixList.BeginUpdate();
        _tierMatrixList.Items.Clear();
        AddListRow(_tierMatrixList,
            "1. 造型 Appearance",
            r.Appearance.Passed ? "通过" : "未通过",
            $"网格 {r.Appearance.MeshCount} / 三角面 {r.Appearance.TriangleCount:N0} / 材质 {r.Appearance.MaterialCount}",
            r.Appearance.FallbackGuidance);
        AddListRow(_tierMatrixList,
            "2. 人形 Humanoid",
            r.Humanoid.Passed ? "通过" : "未通过",
            $"核心骨 {r.Humanoid.MappedRequiredBones.Count}/{CharacterCapabilityInspector.RequiredHumanoidBones.Length} · 实权骨 {audit?.UniqueWeightedJointCount ?? 0}/128",
            r.Humanoid.FallbackGuidance);
        AddListRow(_tierMatrixList,
            "3. 表情 Expression",
            r.Expression.Passed ? "通过" : "降级",
            $"VRM 表情组 {r.Expression.VrmExpressionGroupCount} / 单图元形变目标 {r.Expression.MaxMorphTargetsPerPrimitive}",
            r.Expression.FallbackGuidance);
        AddListRow(_tierMatrixList,
            "4. 精细面捕 ARKit52",
            r.FineFaceCapture.Passed ? "通过" : "部分/降级",
            $"精确 {r.FineFaceCapture.ExactSupportedCount} / 降级 {r.FineFaceCapture.DegradedFallbackCount} / 未支持 {r.FineFaceCapture.UnsupportedCount}",
            r.FineFaceCapture.FallbackGuidance);
        _tierMatrixList.EndUpdate();

        var sb = new StringBuilder();
        sb.AppendLine($"模型格式：{(r.Appearance.IsVrm0 ? "VRM 0.x" : r.Appearance.IsVrm1 ? "VRM 1.0" : "标准 GLB")} | 只读未改原件={r.ReadOnlyVerified}");
        sb.AppendLine($"估算身高：{r.Humanoid.EstimatedHeightMeters:0.00} m | 髋高：{r.Humanoid.EstimatedHipHeightMeters:0.00} m");
        if (audit is not null)
        {
            sb.AppendLine($"蒙皮 Skin 数：{audit.SkinCount} | 单 Skin 最大关节：{audit.MaxSkinJointCount}");
            sb.AppendLine($"唯一实权骨：{audit.UniqueWeightedJointCount} / {audit.MaxGpuBones}（剔除未受权骨 {audit.UnweightedSkinJointCount}）");
            sb.AppendLine($"调色板分配：{audit.PaletteAllocatedCount}/{audit.MaxGpuBones} | 溢出实权骨：{audit.OverflowedWeightedJointCount} | 零溢出校验：{(audit.FitsWithoutWeightedLoss ? "PASS" : "WARN")}");
        }
        sb.AppendLine($"VRM 表情组：{r.Expression.VrmExpressionGroupCount} 组 | 单图元最大形变目标：{r.Expression.MaxMorphTargetsPerPrimitive} | 唯一目标：{r.Expression.UniqueMorphTargetCount}");
        sb.AppendLine($"基础表情通道：眨眼={r.Expression.HasBlink} / 情绪={r.Expression.HasEmotion} / 口型={r.Expression.HasLipSync}");
        sb.AppendLine($"必检校准动作：{string.Join(" / ", r.Humanoid.RequiredCalibrationChecks)}");
        sb.AppendLine($"挂点插槽绑定：{r.AttachmentSlots.Count(s => s.IsBound)}/{r.AttachmentSlots.Count}（{string.Join(", ", r.AttachmentSlots.Select(s => s.SlotId))}）");
        _boneAndExprSummaryBox.Text = sb.ToString();

        _arkit52List.BeginUpdate();
        _arkit52List.Items.Clear();
        foreach (var ch in r.FineFaceCapture.Calibrations)
        {
            string st = ch.SupportStatus switch
            {
                FaceCaptureSupportStatus.ExactTarget => "精确支持",
                FaceCaptureSupportStatus.DegradedFallback => "降级映射",
                _ => "未支持"
            };
            string detail = ch.Bindings.Count > 0
                ? $"[{string.Join("+", ch.Bindings.Select(b => b.TargetName))}] {ch.FallbackNote}"
                : ch.FallbackNote;
            var item = AddListRow(_arkit52List, ch.ChannelName, ch.Region.ToString(), st, ch.MutexGroup, detail);
            if (ch.SupportStatus == FaceCaptureSupportStatus.Unsupported)
                item.ForeColor = Color.FromArgb(239, 68, 68);
            else if (ch.SupportStatus == FaceCaptureSupportStatus.DegradedFallback)
                item.ForeColor = Palette.WarningDot;
            else
                item.ForeColor = Palette.HealthyDot;
        }
        _arkit52List.EndUpdate();

        _arkitFooterLabel.Text =
            $"52 通道合计：{r.FineFaceCapture.TotalInputChannelCount} | 精确 {r.FineFaceCapture.ExactSupportedCount} · 降级映射 {r.FineFaceCapture.DegradedFallbackCount} · 未支持 {r.FineFaceCapture.UnsupportedCount} | 缺失诊断项：{r.MissingItems.Count}";
    }

    // ==================== Workspace 1: AI 建模 (ComfyUI) ====================

    private void BuildWorkspace1AiModeling()
    {
        var page = _workspacePages[(int)ForgeWorkspaceTab.AiModeling];
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(122)));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(225)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        page.Controls.Add(root);

        var connCard = CreateSectionCard("ComfyUI 无头 DAG 引擎配置（T-15：默认关闭、零后台探测、默认仅回环）");
        var connTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };
        connTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        connTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(24)));
        connTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(32)));
        connTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(36)));

        _comfyStatusBadge.Dock = DockStyle.Fill;
        _comfyStatusBadge.TextAlign = ContentAlignment.MiddleLeft;
        _comfyStatusBadge.Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi);
        _comfyStatusBadge.ForeColor = Palette.WarningDot;
        _comfyStatusBadge.Text = "状态：默认关闭（ComfyUiClientOptions.DisabledDefault · 零后台端口探测）";
        connTable.Controls.Add(_comfyStatusBadge, 0, 0);

        var optFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        _comfyEnabledCheck.Text = "显式启用 ComfyUI";
        _comfyEnabledCheck.AutoSize = true;
        _comfyEnabledCheck.Checked = false;
        _comfyEnabledCheck.Margin = new Padding(0, ScalePx(5), ScalePx(12), 0);
        _comfyEnabledCheck.CheckedChanged += (_, _) => UpdateComfyStatusBadge();

        var epLbl = new Label { Text = "回环地址:", AutoSize = true, Margin = new Padding(0, ScalePx(6), ScalePx(4), 0), Tag = "themed_sub" };
        _comfyEndpointBox.Text = "http://127.0.0.1:8188";
        _comfyEndpointBox.Width = ScalePx(220);
        _comfyEndpointBox.TextChanged += (_, _) => UpdateComfyStatusBadge();

        _comfyAllowRemoteCheck.Text = "允许远端地址(默认禁)";
        _comfyAllowRemoteCheck.AutoSize = true;
        _comfyAllowRemoteCheck.Checked = false;
        _comfyAllowRemoteCheck.Margin = new Padding(ScalePx(10), ScalePx(5), ScalePx(12), 0);
        _comfyAllowRemoteCheck.CheckedChanged += (_, _) => UpdateComfyStatusBadge();

        var pipeLbl = new Label { Text = "流水线:", AutoSize = true, Margin = new Padding(0, ScalePx(6), ScalePx(4), 0), Tag = "themed_sub" };
        _comfyPipelineCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _comfyPipelineCombo.Items.AddRange(["TRELLIS.2", "UniRig", "HY-Motion"]);
        _comfyPipelineCombo.SelectedIndex = 0;
        _comfyPipelineCombo.Width = ScalePx(118);

        optFlow.Controls.AddRange([_comfyEnabledCheck, epLbl, _comfyEndpointBox, _comfyAllowRemoteCheck, pipeLbl, _comfyPipelineCombo]);
        connTable.Controls.Add(optFlow, 0, 1);

        var btnFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        var patchBtn = MakeFlatButton("预览注入 DAG JSON");
        patchBtn.Size = new Size(ScalePx(148), ScalePx(30));
        patchBtn.Click += (_, _) => BuildPatchedComfyUiWorkflow();

        var submitBtn = MakeFlatButton("提交 ComfyUI 任务", primary: true, Palette.AccentAntigravity);
        submitBtn.Size = new Size(ScalePx(150), ScalePx(30));
        submitBtn.Click += async (_, _) => await SubmitCurrentComfyUiTaskAsync();

        var cancelBtn = MakeFlatButton("显式取消 / 中断", danger: true);
        cancelBtn.Size = new Size(ScalePx(134), ScalePx(30));
        cancelBtn.Click += async (_, _) => await CancelCurrentComfyUiTaskAsync();

        var manualBtn = MakeFlatButton("手工导入本地素材（优雅降级）");
        manualBtn.Size = new Size(ScalePx(204), ScalePx(30));
        manualBtn.Click += (_, _) =>
        {
            SwitchWorkspace(ForgeWorkspaceTab.ModelInspection);
            UpdateStatusBar("已切换到模型体检：支持手工导入 .vrm / .glb 等本地素材。");
        };

        btnFlow.Controls.AddRange([patchBtn, submitBtn, cancelBtn, manualBtn]);
        connTable.Controls.Add(btnFlow, 0, 2);
        connCard.Controls.Add(connTable);
        connTable.BringToFront();
        root.Controls.Add(connCard, 0, 0);

        // Middle 3 pipeline parameter cards
        var paramGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, ScalePx(8), 0, ScalePx(8)),
            BackColor = Color.Transparent
        };
        paramGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        paramGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        paramGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));
        paramGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(paramGrid, 0, 1);

        // TRELLIS.2 card
        var trellisCard = CreateSectionCard("TRELLIS.2 · 配件/武器 3D 生成");
        var tTbl = CreateFormGrid(3);
        _trellisImageBox.Text = "dawn_wing_ref.png";
        _trellisStepsUpDown.Minimum = 4; _trellisStepsUpDown.Maximum = 64; _trellisStepsUpDown.Value = 24;
        _trellisTexUpDown.Minimum = 256; _trellisTexUpDown.Maximum = 2048; _trellisTexUpDown.Increment = 256; _trellisTexUpDown.Value = 1024;
        AddFormRow(tTbl, 0, "参考图:", _trellisImageBox);
        AddFormRow(tTbl, 1, "稀疏步数:", _trellisStepsUpDown);
        AddFormRow(tTbl, 2, "纹理尺寸:", _trellisTexUpDown);
        trellisCard.Controls.Add(tTbl);
        tTbl.BringToFront();
        paramGrid.Controls.Add(trellisCard, 0, 0);

        // UniRig card
        var uniCard = CreateSectionCard("UniRig · 自动绑骨与蒙皮");
        uniCard.Margin = new Padding(ScalePx(8), 0, 0, 0);
        var uTbl = CreateFormGrid(3);
        _uniRigMeshBox.Text = "dawn_blade.glb";
        _uniRigPresetBox.Text = "vrm_humanoid_anime";
        _uniRigSecondaryCheck.Text = "含发梢/裙摆次级骨";
        _uniRigSecondaryCheck.Checked = true;
        _uniRigSecondaryCheck.AutoSize = true;
        AddFormRow(uTbl, 0, "源网格:", _uniRigMeshBox);
        AddFormRow(uTbl, 1, "骨架预设:", _uniRigPresetBox);
        AddFormRow(uTbl, 2, "次级骨:", _uniRigSecondaryCheck);
        uniCard.Controls.Add(uTbl);
        uTbl.BringToFront();
        paramGrid.Controls.Add(uniCard, 1, 0);

        // HY-Motion card
        var hyCard = CreateSectionCard("HY-Motion · 文本生成人形动作");
        hyCard.Margin = new Padding(ScalePx(8), 0, 0, 0);
        var hTbl = CreateFormGrid(3);
        _hyPromptBox.Text = "white feather turns into blade and slashes dawn sky";
        _hyDurationUpDown.DecimalPlaces = 2; _hyDurationUpDown.Minimum = 0.5m; _hyDurationUpDown.Maximum = 12.0m; _hyDurationUpDown.Increment = 0.2m; _hyDurationUpDown.Value = 5.20m;
        _hyFpsUpDown.Minimum = 24; _hyFpsUpDown.Maximum = 120; _hyFpsUpDown.Value = 60;
        AddFormRow(hTbl, 0, "动作提示:", _hyPromptBox);
        AddFormRow(hTbl, 1, "时长(s):", _hyDurationUpDown);
        AddFormRow(hTbl, 2, "采样 FPS:", _hyFpsUpDown);
        hyCard.Controls.Add(hTbl);
        hTbl.BringToFront();
        paramGrid.Controls.Add(hyCard, 2, 0);

        // Bottom graceful fallback + DAG preview output
        var outCard = CreateSectionCard("优雅降级指引（无服务时手工导入）与 DAG 输出");
        _comfyFallbackBanner.Dock = DockStyle.Top;
        _comfyFallbackBanner.Height = ScalePx(42);
        _comfyFallbackBanner.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
        _comfyFallbackBanner.ForeColor = Palette.TextSecondary;
        _comfyFallbackBanner.Tag = "themed_sub";
        RenderComfyFallback(ComfyUiManualImportFallback.Create(
            ComfyUiFailureKind.ClientDisabled,
            "ComfyUI 无头 DAG 客户端默认关闭。"));

        ConfigureReadOnlyTextBox(_comfyOutputBox, mono: true);
        _comfyOutputBox.Text =
            "AI 建模顺序规范（02 §2）：先生成武器、翅膀、配件，再开放标准身体换装；任意头部嫁接置于实验区，仅通过转头、低头、张口与耸肩四组检查后导出。\r\n" +
            $"手工导入支持格式：{string.Join(" ", ComfyUiManualImportFallback.DefaultSupportedExtensions)}";

        outCard.Controls.Add(_comfyOutputBox);
        outCard.Controls.Add(_comfyFallbackBanner);
        _comfyOutputBox.BringToFront();
        root.Controls.Add(outCard, 0, 2);
    }

    private ComfyUiClientOptions BuildComfyUiOptionsFromControls() => new(
        Enabled: _comfyEnabledCheck.Checked,
        EndpointUrl: _comfyEndpointBox.Text?.Trim(),
        AllowRemoteEndpoint: _comfyAllowRemoteCheck.Checked,
        RequestTimeout: TimeSpan.FromSeconds(5),
        ClientId: "ftc-forge-workshop-ui");

    private void RebuildComfyClient()
    {
        _comfyClient.Dispose();
        _comfyClient = new ComfyUiDagClient(BuildComfyUiOptionsFromControls());
    }

    private void UpdateComfyStatusBadge()
    {
        var opts = BuildComfyUiOptionsFromControls();
        if (ComfyUiDagClient.ValidateEndpoint(opts, out var uri, out var isLoopback, out var failKind, out var msg))
        {
            _comfyStatusBadge.ForeColor = Palette.HealthyDot;
            _comfyStatusBadge.Text = $"状态：已显式启用 · {(isLoopback ? "本机回环" : "已授权远端")} {uri}";
        }
        else
        {
            _comfyStatusBadge.ForeColor = failKind == ComfyUiFailureKind.ClientDisabled ? Palette.WarningDot : Color.FromArgb(239, 68, 68);
            _comfyStatusBadge.Text = $"状态：{msg}";
            RenderComfyFallback(ComfyUiManualImportFallback.Create(failKind, msg));
        }
    }

    private void RenderComfyFallback(ComfyUiManualImportFallback fallback)
    {
        _comfyFallbackBanner.Text =
            $"[手工导入优雅降级] {fallback.SuggestedAction}（支持：{string.Join(", ", fallback.SupportedManualExtensions)}）";
    }

    // ==================== Workspace 2: 动作 ====================

    private void BuildWorkspace2Motion()
    {
        var page = _workspacePages[(int)ForgeWorkspaceTab.Motion];
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        page.Controls.Add(split);

        var leftCard = CreateSectionCard($"首批 8 段基础动作目录（BasicMotionCatalog · 共 {BasicMotionCatalog.All.Count} 段）");
        ConfigureListView(_motionCatalogList,
            ("动作 ID", 104), ("中文名", 68), ("时长(s)", 62), ("循环", 48), ("需站立", 58), ("落座", 48), ("半衰期(s)", 74), ("内置回退片段", 110));

        foreach (var def in BasicMotionCatalog.All)
        {
            AddListRow(_motionCatalogList,
                def.MotionId,
                def.DisplayName,
                $"{def.DurationSec:0.00}",
                def.Loop ? "是" : "否",
                def.RequiresStanding ? "是" : "否",
                def.EndsSeated ? "是" : "否",
                $"{def.DefaultBlendHalfLifeSec:0.00}",
                def.FallbackBuiltinClipId);
        }

        var leftActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = ScalePx(38),
            BackColor = Color.Transparent,
            Padding = new Padding(0, ScalePx(4), 0, 0)
        };
        var insertMotionBtn = MakeFlatButton("+ 将选中基础动作插入技能导演动作轨", primary: true);
        insertMotionBtn.Size = new Size(ScalePx(255), ScalePx(30));
        insertMotionBtn.Click += (_, _) =>
        {
            int idx = _motionCatalogList.SelectedIndices.Count > 0 ? _motionCatalogList.SelectedIndices[0] : 0;
            var def = BasicMotionCatalog.All[Math.Clamp(idx, 0, BasicMotionCatalog.All.Count - 1)];
            long durUs = Math.Min(_session.CurrentWork.DurationUs, (long)Math.Round(def.DurationSec * 1_000_000.0));
            long startUs = Math.Clamp(_timeline.PlayheadUs, 0L, Math.Max(0L, _session.CurrentWork.DurationUs - durUs));
            var clipId = $"{def.MotionId}_{++_editSequenceCounter}";
            var res = ExecuteTrackEdit(new AddMotionClipCommand(
                new MotionTrackClip(clipId, startUs, startUs + Math.Max(1L, durUs), $"builtin:{def.MotionId}", Loop: def.Loop)));
            if (res.Success) SwitchWorkspace(ForgeWorkspaceTab.SkillDirector);
        };
        leftActions.Controls.Add(insertMotionBtn);

        leftCard.Controls.Add(_motionCatalogList);
        leftCard.Controls.Add(leftActions);
        _motionCatalogList.BringToFront();
        split.Controls.Add(leftCard, 0, 0);

        var rightStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(ScalePx(8), 0, 0, 0),
            BackColor = Color.Transparent
        };
        rightStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 54f));
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 46f));
        split.Controls.Add(rightStack, 1, 0);

        var seqCard = CreateSectionCard("“坐下 → 起身 → 举牌 → 落手 → 坐回”姿态规范与惯性化演练");
        ConfigureReadOnlyTextBox(_motionSequenceBox, mono: true);
        var simBtn = MakeFlatButton("▶ 运行惯性化状态机演练 (MotionFsmInertializer)");
        simBtn.Dock = DockStyle.Bottom;
        simBtn.Height = ScalePx(32);
        simBtn.Click += (_, _) => SimulateSitStandHoldSignSequence();
        seqCard.Controls.Add(_motionSequenceBox);
        seqCard.Controls.Add(simBtn);
        _motionSequenceBox.BringToFront();
        rightStack.Controls.Add(seqCard, 0, 0);

        var retargetCard = CreateSectionCard("动作重定向、足底漂移阈值与五层求值规范（02 §3）");
        retargetCard.Margin = new Padding(0, ScalePx(8), 0, 0);
        ConfigureReadOnlyTextBox(_motionRetargetSpecBox, mono: false);
        var defaultRetarget = new RetargetOptions();
        _motionRetargetSpecBox.Text =
            $"• 足底漂移硬阈值（MaxDriftThresholdMeters）：≤ {defaultRetarget.MaxDriftThresholdMeters:0.00} m（{defaultRetarget.MaxDriftThresholdMeters * 100:0.0} cm）\r\n" +
            $"• 触地判定高度：{defaultRetarget.FootContactHeightThresholdMeters:0.000} m | 触地速度上限：{defaultRetarget.FootContactSpeedThresholdMetersPerSec:0.00} m/s | 渐退：{defaultRetarget.ContactFadeSec * 1000:0} ms\r\n" +
            "• 重定向规则：提取源静止姿势旋转增量 → 应用目标局部/全局静止旋转，按有效髋高缩放位移并分离原地与根位移；四元数短弧插值重采样，保留触地/离地/命中关键帧。\r\n" +
            "• 五层求值顺序：1 基础动作 → 2 情绪与姿态 → 3 接触约束（双脚/坐沿/握刀） → 4 次级物理（禁止反向改写主骨） → 5 面部与注意力。\r\n" +
            "• 来源标注：显式区分手工动画/视频估计/光学动捕/本机 VMC 录制，禁止仅凭扩展名判断光学动捕。";
        retargetCard.Controls.Add(_motionRetargetSpecBox);
        _motionRetargetSpecBox.BringToFront();
        rightStack.Controls.Add(retargetCard, 0, 1);

        SimulateSitStandHoldSignSequence();
    }

    // ==================== Workspace 3: 特效 ====================

    private void BuildWorkspace3Vfx()
    {
        var page = _workspacePages[(int)ForgeWorkspaceTab.Vfx];
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(92)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 54f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 46f));
        page.Controls.Add(root);

        var auditCard = CreateSectionCard("深度遮挡与减闪 / 粒子预算实时检查（02 §1 & §4）");
        var chkFlow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = ScalePx(28), WrapContents = false, BackColor = Color.Transparent };
        _vfxReducedFlashCheck.Text = "启用减弱闪光 (ReducedFlash)";
        _vfxReducedFlashCheck.AutoSize = true;
        _vfxReducedFlashCheck.Checked = true;
        _vfxReducedFlashCheck.CheckedChanged += (_, _) => RefreshVfxWorkspace();

        _vfxReducedMotionCheck.Text = "启用减弱动态 (ReducedMotion · 取消镜头震动)";
        _vfxReducedMotionCheck.AutoSize = true;
        _vfxReducedMotionCheck.Margin = new Padding(ScalePx(16), 0, 0, 0);
        _vfxReducedMotionCheck.Checked = true;
        _vfxReducedMotionCheck.CheckedChanged += (_, _) => RefreshVfxWorkspace();

        chkFlow.Controls.AddRange([_vfxReducedFlashCheck, _vfxReducedMotionCheck]);
        _vfxAuditSummaryLabel.Dock = DockStyle.Fill;
        _vfxAuditSummaryLabel.TextAlign = ContentAlignment.MiddleLeft;
        _vfxAuditSummaryLabel.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
        _vfxAuditSummaryLabel.ForeColor = Palette.TextPrimary;
        _vfxAuditSummaryLabel.Tag = "themed_title";
        auditCard.Controls.Add(_vfxAuditSummaryLabel);
        auditCard.Controls.Add(chkFlow);
        _vfxAuditSummaryLabel.BringToFront();
        root.Controls.Add(auditCard, 0, 0);

        var cuesCard = CreateSectionCard("当前作品特效轨 · 主特效 / 低配图集替代 / 深度遮挡 / 粒子上限");
        cuesCard.Margin = new Padding(0, ScalePx(8), 0, ScalePx(8));
        ConfigureListView(_vfxCuesList,
            ("片段 ID", 125), ("主特效 AssetRef", 160), ("低配替代 Fallback", 160), ("挂点 Anchor", 96), ("深度遮挡模式", 112), ("粒子上限", 76), ("时间区间 (us)", 175));
        cuesCard.Controls.Add(_vfxCuesList);
        _vfxCuesList.BringToFront();
        root.Controls.Add(cuesCard, 0, 1);

        var tierCard = CreateSectionCard("节能档（GT 730）vs 画质/旗舰档（RTX 5070 Ti）低高画质替代映射表（02 §1）");
        ConfigureListView(_vfxTierMatrixList,
            ("演出要素", 90), ("节能版 / 低配替代", 250), ("画质版与旗舰版", 250), ("跨端禁止变化项", 240));
        AddListRow(_vfxTierMatrixList, "剑气 / 特效", "骨骼采样刀光 + 前后两层图集 (SplitFrontBack)", "深度测试 3D 网格 (DepthTested) + 粒子 + 局部辉光", "刀尖轨迹、2.92s 命中标记与发力方向");
        AddListRow(_vfxTierMatrixList, "人物材质", "合并小材质、精简背面羽片，眼和手单独保清晰", "更细发束、羽片与布料层次，加强局部阴影", "主色、领结、角色轮廓、三对羽翼与持刀侧");
        AddListRow(_vfxTierMatrixList, "镜头 / 光照", "控制透明覆盖，减闪关闭突变，减动取消震动", "保留景深与受控镜头运动（仅改舞台，不改系统亮度）", "视线目标、关键构图、音频与总片长");
        AddListRow(_vfxTierMatrixList, "深度遮挡", "OverlayFront / SplitFrontBack 明确标注，不冒充真深度", "DepthTested 真实深度测试前后遮挡验证", "锚点绑定（柄随手、刃随刀）");
        tierCard.Controls.Add(_vfxTierMatrixList);
        _vfxTierMatrixList.BringToFront();
        root.Controls.Add(tierCard, 0, 2);
    }

    private void RefreshVfxWorkspace()
    {
        var work = _session.CurrentWork;
        _vfxCuesList.BeginUpdate();
        _vfxCuesList.Items.Clear();
        int missingFallbackCount = 0;
        int maxCueParticles = 0;
        foreach (var cue in work.Vfx)
        {
            if (string.IsNullOrWhiteSpace(cue.FallbackAssetRef)) missingFallbackCount++;
            if (cue.MaxParticles > maxCueParticles) maxCueParticles = cue.MaxParticles;
            AddListRow(_vfxCuesList,
                cue.Id,
                cue.AssetRef,
                string.IsNullOrWhiteSpace(cue.FallbackAssetRef) ? "⚠ 缺失低配替代" : cue.FallbackAssetRef,
                cue.Anchor,
                cue.OcclusionMode.ToString(),
                cue.MaxParticles.ToString(),
                $"[{cue.StartUs:N0}, {cue.EndUs:N0})");
        }
        _vfxCuesList.EndUpdate();

        long impactUs = work.MarkersUs.TryGetValue("impact", out var imp) ? imp : FtcsUpgradeMapper.DawnImpactUs;
        var sample = work.Sample(impactUs, reducedMotion: _vfxReducedMotionCheck.Checked, reducedFlash: _vfxReducedFlashCheck.Checked);
        int peakParticles = ComputePeakConcurrentParticles(work.Vfx);
        bool budgetOk = peakParticles <= SkillDraftBudget.Default.MaxPeakParticles && maxCueParticles <= SkillPackageValidationOptions.Default.MaxParticlesPerCue;

        _vfxAuditSummaryLabel.Text =
            $"并发峰值粒子：{peakParticles}/{SkillDraftBudget.Default.MaxPeakParticles}（单条最高 {maxCueParticles} · {(budgetOk ? "预算通过" : "超预算")}） | " +
            $"低配替代缺失：{missingFallbackCount} 项 | 命中时刻实测：闪光={sample.EffectiveLightingFlash}，震动={sample.EffectiveCameraShake:0.00}";
    }

    private static int ComputePeakConcurrentParticles(IReadOnlyList<VfxTrackCue> cues)
    {
        if (cues.Count == 0) return 0;
        var deltas = new List<(long TimeUs, int Delta)>(cues.Count * 2);
        foreach (var c in cues)
        {
            if (c.MaxParticles <= 0 || c.EndUs <= c.StartUs) continue;
            deltas.Add((c.StartUs, c.MaxParticles));
            deltas.Add((c.EndUs, -c.MaxParticles));
        }
        deltas.Sort((a, b) => a.TimeUs != b.TimeUs ? a.TimeUs.CompareTo(b.TimeUs) : a.Delta.CompareTo(b.Delta));
        int cur = 0, peak = 0;
        foreach (var (_, d) in deltas)
        {
            cur += d;
            if (cur > peak) peak = cur;
        }
        return peak;
    }

    // ==================== Workspace 4: 技能导演（核心页） ====================

    private void BuildWorkspace4SkillDirector()
    {
        var page = _workspacePages[(int)ForgeWorkspaceTab.SkillDirector];
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(92)));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(315)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        page.Controls.Add(root);

        // Row 0: Toolbar + affected tracks & locked-track status bar
        var topPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Palette.CardBackground,
            Tag = "themed_card",
            Padding = new Padding(ScalePx(8), ScalePx(6), ScalePx(8), ScalePx(4))
        };

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = ScalePx(34),
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent
        };

        ModernRoundedButton AddToolBtn(string label, int widthDip, Action onClick, bool primary = false)
        {
            var b = MakeFlatButton(label, primary);
            b.Size = new Size(ScalePx(widthDip), ScalePx(28));
            b.Margin = new Padding(0, 0, ScalePx(6), 0);
            b.Click += (_, _) => onClick();
            toolbar.Controls.Add(b);
            return b;
        }

        AddToolBtn("重置《一羽破晓》", 122, () => LoadCanonicalDawnProject());
        AddToolBtn("+ 动作片段", 88, AddQuickMotionClip);
        AddToolBtn("+ 特效片段", 88, AddQuickVfxCue);
        AddToolBtn("+ 镜头分镜", 88, AddQuickCameraSegment);
        AddToolBtn("微调选中(+100ms)", 122, NudgeSelectedSegment);
        AddToolBtn("删除选中", 78, DeleteSelectedSegment);

        _undoBtn.Size = new Size(ScalePx(88), ScalePx(28));
        _undoBtn.Margin = new Padding(0, 0, ScalePx(6), 0);
        _undoBtn.Click += (_, _) => UndoLastEdit();
        toolbar.Controls.Add(_undoBtn);

        _redoBtn.Size = new Size(ScalePx(88), ScalePx(28));
        _redoBtn.Margin = new Padding(0, 0, ScalePx(6), 0);
        _redoBtn.Click += (_, _) => RedoLastEdit();
        toolbar.Controls.Add(_redoBtn);

        _saveBtn.Size = new Size(ScalePx(94), ScalePx(28));
        _saveBtn.Margin = new Padding(0, 0, ScalePx(6), 0);
        _saveBtn.Click += (_, _) => SaveCurrentProject();
        toolbar.Controls.Add(_saveBtn);

        AddToolBtn("定位 2.92s", 84, () => _timeline.SeekSilent(FtcsUpgradeMapper.DawnImpactUs));

        var infoRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Color.Transparent
        };
        infoRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        infoRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
        infoRow.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        infoRow.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        _directorProjectInfoLabel.Dock = DockStyle.Fill;
        _directorProjectInfoLabel.TextAlign = ContentAlignment.MiddleLeft;
        _directorProjectInfoLabel.Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi);
        _directorProjectInfoLabel.ForeColor = Palette.TextPrimary;
        _directorProjectInfoLabel.Tag = "themed_title";

        _directorAffectedTracksLabel.Dock = DockStyle.Fill;
        _directorAffectedTracksLabel.TextAlign = ContentAlignment.MiddleRight;
        _directorAffectedTracksLabel.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        _directorAffectedTracksLabel.ForeColor = Palette.AccentAccount;

        _directorLockedNoticeLabel.Dock = DockStyle.Fill;
        _directorLockedNoticeLabel.TextAlign = ContentAlignment.MiddleLeft;
        _directorLockedNoticeLabel.Font = UiPaintCache.PixelFont(10.5, true, DeviceDpi);
        _directorLockedNoticeLabel.ForeColor = Color.FromArgb(239, 68, 68);
        _directorLockedNoticeLabel.Text = "提示：仅动作(Motion)、特效(VFX)、镜头(Camera)三轨开放编辑；其余 6 轨为 P3 首版锁定模板轨。";

        infoRow.Controls.Add(_directorProjectInfoLabel, 0, 0);
        infoRow.Controls.Add(_directorAffectedTracksLabel, 1, 0);
        infoRow.Controls.Add(_directorLockedNoticeLabel, 0, 1);
        infoRow.SetColumnSpan(_directorLockedNoticeLabel, 2);

        topPanel.Controls.Add(infoRow);
        topPanel.Controls.Add(toolbar);
        infoRow.BringToFront();
        root.Controls.Add(topPanel, 0, 0);

        // Row 1: Custom 9-track timeline control
        _timeline.Dock = DockStyle.Fill;
        _timeline.Margin = new Padding(0, ScalePx(8), 0, ScalePx(8));
        root.Controls.Add(_timeline, 0, 1);

        // Row 2: Bottom split (FTCS1 lossless upgrade + AI Skill Draft Compiler preview)
        var bottomSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        bottomSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41f));
        bottomSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 59f));
        bottomSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(bottomSplit, 0, 2);

        // Left: FTCS1 lossless upgrade & downgrade loss preview
        var ftcsCard = CreateSectionCard("FTCS1: 无损升级导入 & 降级丢失轨道提示");
        var ftcsTop = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = ScalePx(32),
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        ftcsTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        ftcsTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScalePx(88)));
        ftcsTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScalePx(94)));
        _ftcs1InputBox.Dock = DockStyle.Fill;
        _ftcs1InputBox.PlaceholderText = "粘贴 FTCS1:... 技能码";
        var sampleFtcsBtn = MakeFlatButton("示例 FTCS1");
        sampleFtcsBtn.Dock = DockStyle.Fill;
        sampleFtcsBtn.Margin = new Padding(ScalePx(4), 0, 0, 0);
        sampleFtcsBtn.Click += (_, _) =>
        {
            var sampleSkill = AnimeSkillCatalog.GetByIdOrDefault("dawn").UltimateSkill;
            _ftcs1InputBox.Text = AnimeSkillCatalog.EncodeSkillCode(sampleSkill);
        };
        var importFtcsBtn = MakeFlatButton("无损升级", primary: true);
        importFtcsBtn.Dock = DockStyle.Fill;
        importFtcsBtn.Margin = new Padding(ScalePx(4), 0, 0, 0);
        importFtcsBtn.Click += (_, _) => TryImportFtcs1Code(_ftcs1InputBox.Text, out _);

        ftcsTop.Controls.Add(_ftcs1InputBox, 0, 0);
        ftcsTop.Controls.Add(sampleFtcsBtn, 1, 0);
        ftcsTop.Controls.Add(importFtcsBtn, 2, 0);

        ConfigureReadOnlyTextBox(_ftcs1PreviewBox, mono: true);
        ftcsCard.Controls.Add(_ftcs1PreviewBox);
        ftcsCard.Controls.Add(ftcsTop);
        _ftcs1PreviewBox.BringToFront();
        bottomSplit.Controls.Add(ftcsCard, 0, 0);

        // Right: AI Skill Draft Compiler Preview
        var draftCard = CreateSectionCard("AI 草稿编译预览区（AiSkillDraftCompiler · ftcskill/v2-draft）");
        draftCard.Margin = new Padding(ScalePx(8), 0, 0, 0);

        _draftSafetyBanner.Dock = DockStyle.Top;
        _draftSafetyBanner.Height = ScalePx(22);
        _draftSafetyBanner.Font = UiPaintCache.PixelFont(10.5, true, DeviceDpi);
        _draftSafetyBanner.ForeColor = Palette.WarningDot;
        _draftSafetyBanner.Text = "🔒 权限边界：仅限隔离舞台预览，须用户显式确认，绝不自动装备、绑定热键、写文件或发布。";

        var draftBtns = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = ScalePx(32),
            WrapContents = false,
            BackColor = Color.Transparent
        };
        var loadSampleDraftBtn = MakeFlatButton("填入标准草稿");
        loadSampleDraftBtn.Size = new Size(ScalePx(104), ScalePx(26));
        loadSampleDraftBtn.Click += (_, _) => _draftJsonBox.Text = CanonicalDraftSampleJson;

        var compileDraftBtn = MakeFlatButton("编译并预览草稿", primary: true);
        compileDraftBtn.Size = new Size(ScalePx(120), ScalePx(26));
        compileDraftBtn.Click += (_, _) => CompileDraftJson(_draftJsonBox.Text);

        _applyDraftBtn.Size = new Size(ScalePx(188), ScalePx(26));
        _applyDraftBtn.Click += (_, _) => ApplyCompiledDraftExplicitly();

        draftBtns.Controls.AddRange([loadSampleDraftBtn, compileDraftBtn, _applyDraftBtn]);

        var draftBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        draftBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        draftBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        draftBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _draftJsonBox.Dock = DockStyle.Fill;
        _draftJsonBox.Multiline = true;
        _draftJsonBox.ScrollBars = ScrollBars.Both;
        _draftJsonBox.WordWrap = false;
        _draftJsonBox.AcceptsTab = true;
        _draftJsonBox.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi, mono: true);
        _draftJsonBox.Text = CanonicalDraftSampleJson;

        ConfigureReadOnlyTextBox(_draftOutputBox, mono: true);
        _draftOutputBox.Margin = new Padding(ScalePx(6), 0, 0, 0);
        _draftOutputBox.Text = "点击“编译并预览草稿”以查看 ChangeDiff、MissingAssets 与安全拦截结果。";

        draftBody.Controls.Add(_draftJsonBox, 0, 0);
        draftBody.Controls.Add(_draftOutputBox, 1, 0);

        draftCard.Controls.Add(draftBody);
        draftCard.Controls.Add(draftBtns);
        draftCard.Controls.Add(_draftSafetyBanner);
        draftBody.BringToFront();
        bottomSplit.Controls.Add(draftCard, 1, 0);
    }

    private void WireTimelineCallbacks()
    {
        _timeline.PlayheadChanged += args =>
        {
            UpdateStatusBar($"静音定位主时钟：{args.PositionUs / 1_000_000.0:0.000}s ({args.PositionUs:N0} us)，已触发一次性事件数={args.FiredEventCount}（拖动不重发）");
        };

        _timeline.SegmentSelected += seg =>
        {
            if (seg is not null)
                UpdateStatusBar($"已选中 [{ForgeTimelineControl.GetTrackDisplayName(seg.Track)}] {seg.ItemId} [{seg.StartUs:N0}, {seg.EndUs:N0}) us");
        };

        _timeline.SegmentMoved += args =>
        {
            ForgeEditCommand? cmd = args.Track switch
            {
                NineTrackKind.Motion when _session.CurrentWork.Motion.FirstOrDefault(m => m.Id == args.ItemId) is { } m =>
                    new UpdateMotionClipCommand(m.Id, m with { StartUs = args.NewStartUs, EndUs = args.NewEndUs },
                        $"拖动动作 {m.Id} 至 {args.NewStartUs / 1_000_000.0:0.00}s"),
                NineTrackKind.Vfx when _session.CurrentWork.Vfx.FirstOrDefault(v => v.Id == args.ItemId) is { } v =>
                    new UpdateVfxCueCommand(v.Id, v with { StartUs = args.NewStartUs, EndUs = args.NewEndUs },
                        $"拖动特效 {v.Id} 至 {args.NewStartUs / 1_000_000.0:0.00}s"),
                NineTrackKind.Camera when _session.CurrentWork.Camera.FirstOrDefault(c => c.Id == args.ItemId) is { } c =>
                    new UpdateCameraSegmentCommand(c.Id, c with { StartUs = args.NewStartUs, EndUs = args.NewEndUs },
                        $"拖动镜头 {c.Id} 至 {args.NewStartUs / 1_000_000.0:0.00}s"),
                _ => null
            };

            if (cmd is not null)
                ExecuteTrackEdit(cmd);
        };

        _timeline.LockedTrackClicked += args =>
        {
            _lastLockedTrackNotice = args.Message;
            _directorLockedNoticeLabel.Text = args.Message;
            UpdateStatusBar(args.Message);
        };
    }

    private void AddQuickMotionClip()
    {
        long dur = _session.CurrentWork.DurationUs;
        long startUs = Math.Clamp(_timeline.PlayheadUs, 0L, Math.Max(0L, dur - 400_000L));
        long endUs = Math.Min(dur, startUs + Math.Min(800_000L, Math.Max(100_000L, dur - startUs)));
        string id = $"motion_custom_{++_editSequenceCounter}";
        ExecuteTrackEdit(new AddMotionClipCommand(
            new MotionTrackClip(id, startUs, endUs, "builtin:wave_hand", BoneMask: "upper_body")));
    }

    private void AddQuickVfxCue()
    {
        long dur = _session.CurrentWork.DurationUs;
        long startUs = Math.Clamp(_timeline.PlayheadUs, 0L, Math.Max(0L, dur - 300_000L));
        long endUs = Math.Min(dur, startUs + Math.Min(500_000L, Math.Max(100_000L, dur - startUs)));
        string id = $"vfx_custom_{++_editSequenceCounter}";
        ExecuteTrackEdit(new AddVfxCueCommand(
            new VfxTrackCue(id, startUs, endUs, "builtin:feather_single", "blade.tip",
                MarkerRef: _session.CurrentWork.MarkersUs.ContainsKey("impact") ? "impact" : null,
                FallbackAssetRef: "builtin:feather_atlas",
                OcclusionMode: VfxOcclusionMode.SplitFrontBack,
                MaxParticles: 320)));
    }

    private void AddQuickCameraSegment()
    {
        long dur = _session.CurrentWork.DurationUs;
        long startUs = Math.Clamp(_timeline.PlayheadUs, 0L, Math.Max(0L, dur - 300_000L));
        long endUs = Math.Min(dur, startUs + Math.Min(600_000L, Math.Max(100_000L, dur - startUs)));
        string id = $"cam_custom_{++_editSequenceCounter}";
        ExecuteTrackEdit(new AddCameraSegmentCommand(
            new CameraTrackSegment(id, startUs, endUs, "hero_closeup", 16f, -4f, 1.35f, IsCut: true)));
    }

    private void NudgeSelectedSegment()
    {
        var seg = _timeline.SelectedSegment;
        if (seg is null)
        {
            UpdateStatusBar("请先在动作 / 特效 / 镜头三轨中点击选中一个片段。");
            return;
        }
        _timeline.SimulateSegmentDrag(seg.Track, seg.ItemId, deltaUs: 100_000L);
    }

    private void DeleteSelectedSegment()
    {
        var seg = _timeline.SelectedSegment;
        if (seg is null)
        {
            UpdateStatusBar("请先选中要删除的三轨片段。");
            return;
        }

        ForgeEditCommand? cmd = seg.Track switch
        {
            NineTrackKind.Motion => new RemoveMotionClipCommand(seg.ItemId),
            NineTrackKind.Vfx => new RemoveVfxCueCommand(seg.ItemId),
            NineTrackKind.Camera => new RemoveCameraSegmentCommand(seg.ItemId),
            _ => new LockedTrackMutationAttemptCommand(seg.Track, "delete")
        };
        ExecuteTrackEdit(cmd);
    }

    private void RefreshDirectorBindings()
    {
        var w = _session.CurrentWork;
        var pending = _session.PendingAffectedTracks;
        string pendingText = pending.Count == 0
            ? "无未保存修改"
            : $"待保存轨道：[{string.Join(", ", pending.Select(ForgeTimelineControl.GetTrackDisplayName))}]";

        _directorProjectInfoLabel.Text =
            $"作品：{w.Title} ({_session.ProjectId}) | v{_session.SavedVersion} | 模板：{_session.LockedTemplate.TemplateId}";
        _directorAffectedTracksLabel.Text = _session.HasUnsavedChanges ? pendingText : _lastAffectedTracksText;

        _undoBtn.Text = $"↶ 撤销 ({_session.UndoDepth})";
        _undoBtn.Enabled = _session.CanUndo;
        _redoBtn.Text = $"↷ 重做 ({_session.RedoDepth})";
        _redoBtn.Enabled = _session.CanRedo;
        _saveBtn.Text = _session.HasUnsavedChanges ? "💾 保存*" : "💾 保存版本";

        _projectBadgeLabel.Text =
            $"当前工程：{w.Title}\r\n" +
            $"版本：v{_session.SavedVersion}（{(_session.HasUnsavedChanges ? "有改动" : "已保存")}）\r\n" +
            $"时长：{w.DurationUs / 1_000_000.0:0.00}s ({w.DurationUs:N0} us)\r\n" +
            $"Undo/Redo：{_session.UndoDepth} / {_session.RedoDepth}\r\n" +
            $"三轨段数：M={w.Motion.Count} V={w.Vfx.Count} C={w.Camera.Count}";

        var downgrade = _session.PreviewDowngradeToFtcs1();
        var sb = new StringBuilder();
        sb.AppendLine($"FTCS1 来源：{(_session.ImportedFromFtcs1 ? "已从 FTCS1 无损升级" : "标准 v2 工程")}");
        sb.AppendLine($"保留原码：{(!string.IsNullOrWhiteSpace(_session.OriginalFtcs1Code) ? "已完整保留" : "无")} | 手动装备序：{(_session.ManualEquipOrder?.ToString() ?? "-")} | 旧播放器默认={_session.UseLegacyPlayerByDefault}");
        sb.AppendLine($"降级回 FTCS1：{(downgrade.CanLosslesslyDowngrade ? "可无损降级" : $"将丢失 {downgrade.LostTracks.Count} 条轨道（{string.Join(", ", downgrade.LostTracks)}）")}");
        foreach (var line in downgrade.SummaryLines)
            sb.AppendLine($"  - {line}");
        _ftcs1PreviewBox.Text = sb.ToString();
    }

    private void RenderDraftCompileResult(SkillDraftCompileResult result)
    {
        var sb = new StringBuilder();
        if (result.Success && result.Draft is not null)
        {
            var d = result.Draft;
            _applyDraftBtn.Enabled = true;
            _draftSafetyBanner.ForeColor = Palette.HealthyDot;
            _draftSafetyBanner.Text =
                "✓ 草稿编译通过（隔离预览态）· 需用户显式确认，绝不自动装备(IsEquipped=false)或绑热键(HasBoundHotkeys=false)。";

            sb.AppendLine($"[编译成功] DraftId={d.DraftId} | Schema={d.SourceSchema} -> {d.Work.Schema}");
            sb.AppendLine($"权限边界：RequiresExplicitUserConfirmation={d.RequiresExplicitUserConfirmation}, IsEquipped={d.IsEquipped}, HasBoundHotkeys={d.HasBoundHotkeys}, CanAutoEquip={d.Permissions.CanAutoEquip}, CanBindHotkeys={d.Permissions.CanBindHotkeys}, CanWriteFiles={d.Permissions.CanWriteFiles}");
            sb.AppendLine($"总时长：{d.Work.DurationUs:N0} us | 事件数：{d.TotalEventCount} | 峰值粒子：{d.PeakParticleCount}");
            sb.AppendLine($"改动清单 ChangeDiff（{d.ChangeDiff.Count} 项）：");
            foreach (var diff in d.ChangeDiff)
                sb.AppendLine($"  [{diff.Kind}] {diff.Track?.ToString() ?? "Meta"} · {diff.ItemKey}：{diff.Summary}");
            sb.AppendLine("缺失素材 MissingAssets：0 项");
            UpdateStatusBar($"AI 草稿编译通过（ChangeDiff={d.ChangeDiff.Count} 项），等待用户显式确认。");
        }
        else
        {
            _applyDraftBtn.Enabled = false;
            _draftSafetyBanner.ForeColor = Color.FromArgb(239, 68, 68);
            _draftSafetyBanner.Text =
                $"⛔ AI 草稿编译阻断（错误 {result.Issues.Count} 项 / 缺失素材 {result.MissingAssets.Count} 项）· 绝不应用或装备。";

            sb.AppendLine($"[编译被阻断] Issues={result.Issues.Count}, MissingAssets={result.MissingAssets.Count}");
            if (result.Issues.Count > 0)
            {
                sb.AppendLine("安全/结构拦截项：");
                foreach (var iss in result.Issues)
                    sb.AppendLine($"  ⛔ [{iss.Code}] {iss.JsonPath}：{iss.Message}");
            }
            if (result.MissingAssets.Count > 0)
            {
                sb.AppendLine("缺失素材清单 MissingAssets（请替换素材 ID 后重试）：");
                foreach (var ma in result.MissingAssets)
                    sb.AppendLine($"  ⚠ [{ma.ExpectedKind}] {ma.AssetId} @ {ma.JsonPath}：{ma.Reason}");
            }
            UpdateStatusBar($"AI 草稿被安全门禁拦截（{result.Issues.Count} 项错误，{result.MissingAssets.Count} 项缺失素材）。");
        }
        _draftOutputBox.Text = sb.ToString();
    }

    // ==================== Workspace 5: 人格与导出 ====================

    private void BuildWorkspace5PersonaAndExport()
    {
        var page = _workspacePages[(int)ForgeWorkspaceTab.PersonaAndExport];
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(150)));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(40)));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(148)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        page.Controls.Add(root);

        // Row 0: Local Persona + Redaction Canary + Actions
        var topSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        topSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        topSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        topSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(topSplit, 0, 0);

        var personaCard = CreateSectionCard("本地角色人格表现（仅本机生效，严禁进入导出包）");
        var pGrid = CreateFormGrid(3);
        _personaNameBox.Text = "黎明守望者 · 本地伴侣配置";
        _personaToneCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _personaToneCombo.Items.AddRange(["安静伴侣（仅提示待审批）", "元气鼓励（低打扰）", "极简工具（零语音）"]);
        _personaToneCombo.SelectedIndex = 0;
        var privacyNote = new Label
        {
            Text = "个人记忆、密钥、原视频与本机路径默认全部隔离在导出包之外。",
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = Palette.TextSecondary,
            Tag = "themed_sub"
        };
        AddFormRow(pGrid, 0, "本地角色:", _personaNameBox);
        AddFormRow(pGrid, 1, "表现风格:", _personaToneCombo);
        AddFormRow(pGrid, 2, "隐私边界:", privacyNote);
        personaCard.Controls.Add(pGrid);
        pGrid.BringToFront();
        topSplit.Controls.Add(personaCard, 0, 0);

        var exportCtrlCard = CreateSectionCard("导出前 SkillPackageValidator + 脱敏金丝雀反查与打包");
        exportCtrlCard.Margin = new Padding(ScalePx(8), 0, 0, 0);
        var eGrid = CreateFormGrid(3);
        _canaryAccountBox.Text = "CANARY_ACCT_0001";
        _canaryUserBox.Text = "CanaryDemoUser";
        _canaryPathBox.Text = "CANARY_LOCAL_PATH_0001";
        _exportMetaNoteBox.Text = "三轨工坊标准导出样本";

        var canaryFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        _canaryAccountBox.Width = ScalePx(132);
        _canaryUserBox.Width = ScalePx(112);
        _canaryPathBox.Width = ScalePx(136);
        canaryFlow.Controls.AddRange([_canaryAccountBox, _canaryUserBox, _canaryPathBox]);

        var metaFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        _exportMetaNoteBox.Width = ScalePx(165);
        _injectDemoUnauthorizedCheck.Text = "模拟未授权素材";
        _injectDemoUnauthorizedCheck.AutoSize = true;
        _injectDemoUnauthorizedCheck.Margin = new Padding(ScalePx(8), ScalePx(4), 0, 0);
        _injectDemoLeakCheck.Text = "模拟路径/凭据泄漏";
        _injectDemoLeakCheck.AutoSize = true;
        _injectDemoLeakCheck.Margin = new Padding(ScalePx(8), ScalePx(4), 0, 0);
        metaFlow.Controls.AddRange([_exportMetaNoteBox, _injectDemoUnauthorizedCheck, _injectDemoLeakCheck]);

        var expBtns = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        var checkBtn = MakeFlatButton("导出前体检与脱敏反查");
        checkBtn.Size = new Size(ScalePx(156), ScalePx(28));
        checkBtn.Click += (_, _) => RunExportPrecheck();

        var exportFileBtn = MakeFlatButton("导出 .ftcskill 包", primary: true, Palette.AccentAccount);
        exportFileBtn.Size = new Size(ScalePx(134), ScalePx(28));
        exportFileBtn.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = "导出脱敏 .ftcskill 作品包",
                Filter = "FTC 技能作品包 (*.ftcskill)|*.ftcskill",
                FileName = $"{_session.ProjectId}_v{_session.SavedVersion}.ftcskill"
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                ExportCurrentProjectTo(dlg.FileName);
        };

        var copyFtcs2Btn = MakeFlatButton("生成并复制 FTCS2:");
        copyFtcs2Btn.Size = new Size(ScalePx(132), ScalePx(28));
        copyFtcs2Btn.Click += (_, _) =>
        {
            var res = RunExportPrecheck();
            if (res.Success && !string.IsNullOrWhiteSpace(res.Ftcs2Code))
            {
                try { Clipboard.SetText(res.Ftcs2Code); } catch { }
                UpdateStatusBar("已生成并通过校验的 FTCS2: 轻量码（已复制）。");
            }
        };

        expBtns.Controls.AddRange([checkBtn, exportFileBtn, copyFtcs2Btn]);
        AddFormRow(eGrid, 0, "反查金丝雀:", canaryFlow);
        AddFormRow(eGrid, 1, "备注/演练:", metaFlow);
        AddFormRow(eGrid, 2, "导出操作:", expBtns);
        exportCtrlCard.Controls.Add(eGrid);
        eGrid.BringToFront();
        topSplit.Controls.Add(exportCtrlCard, 1, 0);

        // Row 1: Red blocking / Green pass banner
        _exportBlockBanner.Dock = DockStyle.Fill;
        _exportBlockBanner.Margin = new Padding(0, ScalePx(6), 0, ScalePx(6));
        _exportBlockBanner.BackColor = SwitcherPalette.BlendColor(Palette.CardBackground, Palette.HealthyDot, 0.16);
        _exportBlockBanner.Padding = new Padding(ScalePx(10), 0, ScalePx(10), 0);
        _exportBlockBannerLabel.Dock = DockStyle.Fill;
        _exportBlockBannerLabel.TextAlign = ContentAlignment.MiddleLeft;
        _exportBlockBannerLabel.Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi);
        _exportBlockBannerLabel.ForeColor = Palette.TextPrimary;
        _exportBlockBannerLabel.Text = "导出门禁就绪：点击“导出前体检与脱敏反查”或“导出 .ftcskill 包”执行全量校验。";
        _exportBlockBanner.Controls.Add(_exportBlockBannerLabel);
        root.Controls.Add(_exportBlockBanner, 0, 1);

        // Row 2: Asset rights & audit table (02 §6)
        var assetCard = CreateSectionCard("随包素材权利与验收登记（02 §6：原件哈希 / 授权状态 / 格式与画质分项验收）");
        ConfigureListView(_exportAssetAuditList,
            ("素材 ID", 170), ("授权状态", 128), ("随包再分发", 82), ("格式兼容", 74), ("画质验收", 74), ("发布决定", 132), ("说明 / 替代品", 210));
        assetCard.Controls.Add(_exportAssetAuditList);
        _exportAssetAuditList.BringToFront();
        root.Controls.Add(assetCard, 0, 2);

        // Row 3: Blocking reasons list + FTCS2 / SHA-256 output
        var bottomSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, ScalePx(8), 0, 0),
            BackColor = Color.Transparent
        };
        bottomSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        bottomSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
        bottomSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(bottomSplit, 0, 3);

        var reasonsCard = CreateSectionCard("脱敏反查与安全门禁结果（红色阻断明细）");
        ConfigureListView(_exportReasonsList,
            ("阻断码", 145), ("目标字段/条目", 130), ("原因说明", 320));
        reasonsCard.Controls.Add(_exportReasonsList);
        _exportReasonsList.BringToFront();
        bottomSplit.Controls.Add(reasonsCard, 0, 0);

        var outCard = CreateSectionCard(".ftcskill 校验摘要与 FTCS2: 轻量码");
        outCard.Margin = new Padding(ScalePx(8), 0, 0, 0);
        ConfigureReadOnlyTextBox(_exportOutputBox, mono: true);
        _exportOutputBox.Text = "尚未执行导出。通过 SkillPackageValidator 与脱敏反查后将展示 SHA-256、文件校验清单与 FTCS2: 轻量码。";
        outCard.Controls.Add(_exportOutputBox);
        _exportOutputBox.BringToFront();
        bottomSplit.Controls.Add(outCard, 1, 0);
    }

    private ForgeExportRequest BuildDefaultExportRequest()
    {
        var assets = new List<ForgePackageAssetInput>
        {
            new(
                AssetId: "local:creator_reference_bgm",
                PackagePath: null,
                ContentBytes: null,
                SourceOrigin: "local-only-collection",
                SourceProof: null,
                LicenseSpdxOrId: null,
                LicenseStatus: AssetLicenseStatus.LocalOnly,
                AllowRedistribution: false,
                UsageRights: new AssetUsageRights(AllowLocalUse: true, AllowRawRedistribution: false),
                IsReferenceOnly: true,
                ApprovedReplacementRef: "builtin:dawn_ambience")
        };

        if (_injectDemoUnauthorizedCheck.Checked)
        {
            byte[] unapprovedBytes = Encoding.UTF8.GetBytes("UNAPPROVED-DEMO-ASSET");
            assets.Add(new ForgePackageAssetInput(
                AssetId: "clips/unapproved_demo.vrma",
                PackagePath: "clips/unapproved_demo.vrma",
                ContentBytes: unapprovedBytes,
                SourceOrigin: "unverified-third-party",
                SourceProof: null,
                LicenseSpdxOrId: null,
                LicenseStatus: AssetLicenseStatus.PendingReview,
                AllowRedistribution: false,
                UsageRights: new AssetUsageRights(AllowLocalUse: true, AllowRawRedistribution: false)));
        }

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["notes"] = string.IsNullOrWhiteSpace(_exportMetaNoteBox.Text) ? "forge-export" : _exportMetaNoteBox.Text.Trim()
        };
        var logs = new List<string> { "[INFO] forge pre-export verification started" };

        if (_injectDemoLeakCheck.Checked)
        {
            string demoCanary = string.IsNullOrWhiteSpace(_canaryPathBox.Text) ? "CANARY_LOCAL_PATH_0001" : _canaryPathBox.Text.Trim();
            string demoAcct = string.IsNullOrWhiteSpace(_canaryAccountBox.Text) ? "CANARY_ACCT_0001" : _canaryAccountBox.Text.Trim();
            metadata["leakedCanaryPath"] = demoCanary;
            logs.Add($"[DEMO-LEAK] account={demoAcct} user={_canaryUserBox.Text?.Trim()}");
        }

        var canary = new ForgeRedactionCanaryProfile(
            CanaryAccountTokens: string.IsNullOrWhiteSpace(_canaryAccountBox.Text) ? null : [_canaryAccountBox.Text.Trim()],
            CanaryUsernames: string.IsNullOrWhiteSpace(_canaryUserBox.Text) ? null : [_canaryUserBox.Text.Trim()],
            CanaryPaths: string.IsNullOrWhiteSpace(_canaryPathBox.Text) ? null : [_canaryPathBox.Text.Trim()],
            IncludeLocalProfilePathCanary: true);

        byte[] cleanCover = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.UTF8.GetBytes("tEXtTitle\0ForgeCleanCover")];

        return new ForgeExportRequest(
            Work: _session.CurrentWork,
            ProjectVersion: _session.SavedVersion,
            Assets: assets,
            CoverImage: new ForgeBinaryAttachment("cover.png", cleanCover),
            Metadata: metadata,
            ExportLogs: logs,
            CanaryProfile: canary);
    }

    private void RefreshExportAssetAuditTable()
    {
        if (_lastExportResult is not null)
            PopulateExportAssets(_lastExportResult.AuditedAssets);
        else
        {
            _exportAssetAuditList.BeginUpdate();
            _exportAssetAuditList.Items.Clear();
            AddListRow(_exportAssetAuditList, "builtin:dawn_ultimate", "BuiltIn", "随内置库", "Passed", "Passed", "builtin_ref", "内置样片动作");
            AddListRow(_exportAssetAuditList, "local:creator_reference_bgm", "LocalOnly", "否(仅引用)", "Pending", "Pending", "reference_only", "替代：builtin:dawn_ambience");
            _exportAssetAuditList.EndUpdate();
        }
    }

    private void PopulateExportAssets(IReadOnlyList<ForgeManifestAssetAuditRecord> records)
    {
        _exportAssetAuditList.BeginUpdate();
        _exportAssetAuditList.Items.Clear();
        foreach (var a in records)
        {
            var item = AddListRow(_exportAssetAuditList,
                a.AssetId,
                a.LicenseStatus.ToString(),
                a.AllowRedistribution ? "允许" : "禁止",
                a.FormatCompatibilityStatus.ToString(),
                a.QualityAcceptanceStatus.ToString(),
                a.PublishDecision,
                a.ApprovedReplacementRef ?? a.SourceOrigin);
            if (a.PublishDecision == "blocked_pending_review")
                item.ForeColor = Color.FromArgb(239, 68, 68);
        }
        _exportAssetAuditList.EndUpdate();
    }

    private void RenderExportResult(ForgeExportResult result)
    {
        PopulateExportAssets(result.AuditedAssets);

        _exportReasonsList.BeginUpdate();
        _exportReasonsList.Items.Clear();

        if (result.Success)
        {
            _exportBlockedBannerVisible = false;
            _lastExportBlockText = string.Empty;
            _exportBlockBanner.BackColor = SwitcherPalette.BlendColor(Palette.CardBackground, Palette.HealthyDot, Palette.IsDark ? 0.25 : 0.16);
            _exportBlockBannerLabel.ForeColor = Palette.HealthyDot;
            _exportBlockBannerLabel.Text =
                $"✓ 导出门禁全部通过（SkillPackageValidator=PASS · 脱敏反查 0 泄漏 · SHA-256={result.PackageSha256?[..16]}...）";

            var okRow = AddListRow(_exportReasonsList, "PASS", "manifest.json + ZIP", "已通过预解压体积/路径/脚本/URL/哈希/金丝雀全量脱敏校验。");
            okRow.ForeColor = Palette.HealthyDot;

            var sb = new StringBuilder();
            sb.AppendLine($"状态：通过（Success=true）");
            if (!string.IsNullOrWhiteSpace(result.OutputFilePath))
                sb.AppendLine($"已写入文件：{Path.GetFileName(result.OutputFilePath)}");
            sb.AppendLine($"包 SHA-256：{result.PackageSha256}");
            sb.AppendLine($"包体积：{result.PackageBytes?.Length ?? 0:N0} bytes | 文件数：{result.ValidatorResult?.FileCount ?? 0} | 校验和条目：{result.Checksums.Count}");
            sb.AppendLine($"FTCS1 降级提示：{(result.DowngradeToFtcs1Preview.CanLosslesslyDowngrade ? "可无损降级" : $"将丢失 {result.DowngradeToFtcs1Preview.LostTracks.Count} 轨")}");
            sb.AppendLine();
            sb.AppendLine("FTCS2 轻量码：");
            sb.AppendLine(result.Ftcs2Code ?? string.Empty);
            _exportOutputBox.Text = sb.ToString();
            UpdateStatusBar("导出与脱敏反查通过。");
        }
        else
        {
            _exportBlockedBannerVisible = true;
            _lastExportBlockText = $"⛔ 导出已红色阻断：共发现 {result.BlockingReasons.Count} 项违规/未授权/脱敏风险（未写出任何文件）";
            _exportBlockBanner.BackColor = SwitcherPalette.BlendColor(Palette.CardBackground, Color.FromArgb(239, 68, 68), Palette.IsDark ? 0.34 : 0.20);
            _exportBlockBannerLabel.ForeColor = Color.FromArgb(239, 68, 68);
            _exportBlockBannerLabel.Text = _lastExportBlockText;

            var sb = new StringBuilder();
            sb.AppendLine(_lastExportBlockText);
            foreach (var r in result.BlockingReasons)
            {
                var row = AddListRow(_exportReasonsList, r.Code.ToString(), r.Target, r.Message);
                row.ForeColor = Color.FromArgb(239, 68, 68);
                sb.AppendLine($"  • [{r.Code}] {r.Target}: {r.Message}");
            }
            _exportOutputBox.Text = sb.ToString();
            UpdateStatusBar(_lastExportBlockText);
        }

        _exportReasonsList.EndUpdate();
    }

    // ==================== Drag-and-Drop & Theme Helpers ====================

    private void WireDragAndDrop()
    {
        DragEnter += OnModelDragEnter;
        DragDrop += OnModelDragDrop;
    }

    private void OnModelDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private void OnModelDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            var modelFile = files.FirstOrDefault(True3DModelLibrary.IsSupportedModelFile);
            if (modelFile is not null)
            {
                SwitchWorkspace(ForgeWorkspaceTab.ModelInspection);
                InspectModelFile(modelFile);
            }
            else
            {
                UpdateStatusBar("拖放文件不是 .vrm 或 .glb 模型。");
            }
        }
    }

    private void ApplyThemeToCustomWidgets()
    {
        _timeline.ApplyPalette(Palette);
        _navRail.BackColor = Palette.CardBackground;
        _contentHost.BackColor = Palette.Surface;
        _statusBar.BackColor = Palette.CardBackground;
        _modelDropCard.BackColor = Palette.CardBackground;

        foreach (var page in _workspacePages)
        {
            if (page is not null) page.BackColor = Palette.Surface;
        }

        ApplyListViewTheme(_tierMatrixList);
        ApplyListViewTheme(_arkit52List);
        ApplyListViewTheme(_motionCatalogList);
        ApplyListViewTheme(_vfxCuesList);
        ApplyListViewTheme(_vfxTierMatrixList);
        ApplyListViewTheme(_exportAssetAuditList);
        ApplyListViewTheme(_exportReasonsList);

        foreach (NumericUpDown nud in new[] { _trellisStepsUpDown, _trellisTexUpDown, _hyDurationUpDown, _hyFpsUpDown })
        {
            nud.BackColor = Palette.CardBackground;
            nud.ForeColor = Palette.TextPrimary;
        }

        if (!_exportBlockedBannerVisible)
        {
            _exportBlockBanner.BackColor = SwitcherPalette.BlendColor(Palette.CardBackground, Palette.HealthyDot, Palette.IsDark ? 0.22 : 0.14);
            _exportBlockBannerLabel.ForeColor = Palette.TextPrimary;
        }

        SwitchWorkspace(_activeWorkspace);
    }

    private void ApplyListViewTheme(ListView lv)
    {
        lv.BackColor = Palette.CardBackground;
        lv.ForeColor = Palette.TextPrimary;
    }

    private Panel CreateSectionCard(string title)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Palette.CardBackground,
            Tag = "themed_card",
            Padding = new Padding(ScalePx(10), ScalePx(6), ScalePx(10), ScalePx(8))
        };
        card.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiPaintCache.DrawRounded(e.Graphics, new Rectangle(0, 0, card.Width - 1, card.Height - 1),
                Color.Transparent, Palette.Border, ScalePx(8));
        };
        var lbl = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = ScalePx(22),
            Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Tag = "themed_title",
            TextAlign = ContentAlignment.MiddleLeft
        };
        card.Controls.Add(lbl);
        return card;
    }

    private TableLayoutPanel CreateFormGrid(int rows)
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = rows,
            BackColor = Color.Transparent
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScalePx(86)));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int i = 0; i < rows; i++)
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));
        return t;
    }

    private void AddFormRow(TableLayoutPanel table, int row, string caption, Control editor)
    {
        var lbl = new Label
        {
            Text = caption,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            Tag = "themed_sub"
        };
        editor.Dock = DockStyle.Fill;
        table.Controls.Add(lbl, 0, row);
        table.Controls.Add(editor, 1, row);
    }

    private void ConfigureListView(ListView lv, params (string Title, int WidthDip)[] columns)
    {
        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.GridLines = true;
        lv.HideSelection = false;
        lv.BorderStyle = BorderStyle.None;
        lv.BackColor = Palette.CardBackground;
        lv.ForeColor = Palette.TextPrimary;
        lv.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi);
        lv.Columns.Clear();
        foreach (var (title, w) in columns)
            lv.Columns.Add(title, ScalePx(w));
    }

    private void ConfigureReadOnlyTextBox(TextBox box, bool mono)
    {
        box.Dock = DockStyle.Fill;
        box.Multiline = true;
        box.ReadOnly = true;
        box.ScrollBars = ScrollBars.Vertical;
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Palette.CardBackground;
        box.ForeColor = Palette.TextPrimary;
        box.Font = UiPaintCache.PixelFont(10.8, false, DeviceDpi, mono: mono);
    }

    private static ListViewItem AddListRow(ListView lv, params string[] cols)
    {
        var item = new ListViewItem(cols.Length > 0 ? cols[0] : string.Empty);
        for (int i = 1; i < cols.Length; i++)
            item.SubItems.Add(cols[i]);
        lv.Items.Add(item);
        return item;
    }

    private void UpdateStatusBar(string message)
    {
        _statusLabel.Text = $"[{GetWorkspaceDisplayName(_activeWorkspace)}] {message}";
    }

    private static string GetWorkspaceDisplayName(ForgeWorkspaceTab tab) => tab switch
    {
        ForgeWorkspaceTab.ModelInspection => "模型体检",
        ForgeWorkspaceTab.AiModeling => "AI 建模 (ComfyUI)",
        ForgeWorkspaceTab.Motion => "动作",
        ForgeWorkspaceTab.Vfx => "特效",
        ForgeWorkspaceTab.SkillDirector => "技能导演",
        ForgeWorkspaceTab.PersonaAndExport => "人格与导出",
        _ => tab.ToString()
    };

    private static SkillAssetCatalog BuildDefaultDraftCatalog()
    {
        var entries = new List<SkillAssetEntry>
        {
            new("builtin:dawn_ultimate", SkillAssetKind.Motion, DurationUs: FtcsUpgradeMapper.DawnDurationUs),
            new("builtin:dawn_1", SkillAssetKind.Motion, DurationUs: 650_000),
            new("draft:arc", SkillAssetKind.Vfx, DurationUs: 600_000, MaxParticles: 1500, DefaultFallbackAssetId: "draft:arc-atlas"),
            new("draft:arc-atlas", SkillAssetKind.Vfx, DurationUs: 600_000, MaxParticles: 256),
            new("draft:feather", SkillAssetKind.Vfx, DurationUs: 1_000_000, MaxParticles: 800, DefaultFallbackAssetId: "builtin:feather_atlas"),
            new("builtin:feather_single", SkillAssetKind.Vfx, DurationUs: 600_000, MaxParticles: 512, DefaultFallbackAssetId: "builtin:feather_atlas"),
            new("builtin:feather_atlas", SkillAssetKind.Vfx, DurationUs: 600_000, MaxParticles: 128),
            new("builtin:wind_arc", SkillAssetKind.Vfx, DurationUs: 950_000, MaxParticles: 600, DefaultFallbackAssetId: "builtin:wind_arc_atlas"),
            new("builtin:wind_arc_atlas", SkillAssetKind.Vfx, DurationUs: 950_000, MaxParticles: 180),
            new("builtin:dawn_slash_arc", SkillAssetKind.Vfx, DurationUs: 800_000, MaxParticles: 1500, DefaultFallbackAssetId: "builtin:dawn_slash_atlas"),
            new("builtin:dawn_slash_atlas", SkillAssetKind.Vfx, DurationUs: 800_000, MaxParticles: 240),
            new("draft:hit", SkillAssetKind.Audio, DurationUs: 700_000),
            new("builtin:dawn_ambience", SkillAssetKind.Audio, DurationUs: FtcsUpgradeMapper.DawnDurationUs),
            new("builtin:KatanaSlash", SkillAssetKind.Audio, DurationUs: 700_000)
        };

        foreach (var def in BasicMotionCatalog.All)
        {
            entries.Add(new SkillAssetEntry(
                $"builtin:{def.MotionId}",
                SkillAssetKind.Motion,
                DurationUs: (long)Math.Round(def.DurationSec * 1_000_000.0)));
        }

        return new SkillAssetCatalog(entries);
    }
}
