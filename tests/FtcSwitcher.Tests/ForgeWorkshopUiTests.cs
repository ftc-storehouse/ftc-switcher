using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using FtcSwitcher.Companion;
using FtcSwitcher.Forge;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class ForgeWorkshopUiTests
{
    private const uint GrGdiObjects = 0;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    public static int RunCli()
    {
        try
        {
            RunOnStaThread(Run);
            Console.WriteLine("FORGE_WORKSHOP_UI_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FORGE_WORKSHOP_UI_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        Assert(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "ForgeWorkshopUiTests 必须在 STA 线程运行");

        TestTimelineOffscreenRenderZeroGdiLeakSilentSeekAndLockedTrackIntercept();
        TestWorkshopFormSixWorkspacesRealVrmEditDraftExportAndDispose();
        TestRepeatedWorkshopLifecycleNoGdiLeak();
    }

    private static void RunOnStaThread(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            action();
            return;
        }

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
            throw new InvalidOperationException($"STA 线程执行失败：{captured.Message}", captured);
    }

    private static uint CurrentGdiObjects() => GetGuiResources(Process.GetCurrentProcess().Handle, GrGdiObjects);

    // ==================== 1. Timeline control: handleless offscreen paint, 0 GDI leak, silent Seek, locked tracks ====================

    private static void TestTimelineOffscreenRenderZeroGdiLeakSilentSeekAndLockedTrackIntercept()
    {
        var dawnWork = FtcsUpgradeMapper.CreateDawnUltimateWork();
        using var timeline = new ForgeTimelineControl(SwitcherPalette.ObsidianAurora)
        {
            Size = new Size(920, 320)
        };
        timeline.SetWork(dawnWork, preservePlayhead: false);

        // A. Handleless offscreen painting (zero native HWND required)
        Assert(!timeline.IsHandleCreated, "离屏绘制测试前不应强制要求句柄");
        var offscreenRect = new Rectangle(0, 0, 920, 320);
        using (var bmp = new Bitmap(920, 320))
        using (var g = Graphics.FromImage(bmp))
        {
            timeline.RenderToGraphics(g, offscreenRect);
            Assert(timeline.PaintCount >= 1, "RenderToGraphics 应成功完成离屏绘制");
            Color cTop = bmp.GetPixel(10, 10);
            Color cMid = bmp.GetPixel(460, 160);
            Assert(cTop.A == 255 && cMid.A == 255, "离屏绘制输出应为不透明有效像素");
        }

        // B. Strict zero GDI handle leak across 40 consecutive repaints (dark & light)
        using (var bmp = new Bitmap(920, 320))
        using (var g = Graphics.FromImage(bmp))
        {
            // Warm up control-owned DPI fonts once
            timeline.RenderToGraphics(g, offscreenRect);
            uint gdiBefore = CurrentGdiObjects();

            for (int i = 0; i < 40; i++)
            {
                timeline.ApplyPalette(i % 2 == 0 ? SwitcherPalette.ObsidianAurora : SwitcherPalette.CloudCream);
                timeline.SeekSilent((i * 130_000L) % dawnWork.DurationUs);
                timeline.RenderToGraphics(g, offscreenRect);
            }

            uint gdiAfter = CurrentGdiObjects();
            Assert(gdiAfter == gdiBefore,
                $"ForgeTimelineControl 连续 40 次自绘不得泄漏任何 GDI 句柄（前={gdiBefore}，后={gdiAfter}）");
        }

        // C. Silent Seek to 2.92s impact line without re-firing one-shot events
        int playheadCallbackCount = 0;
        TimelinePlayheadEventArgs? lastPlayhead = null;
        timeline.PlayheadChanged += args =>
        {
            playheadCallbackCount++;
            lastPlayhead = args;
        };

        timeline.SeekSilent(FtcsUpgradeMapper.DawnImpactUs);
        Assert(playheadCallbackCount == 1 && lastPlayhead is not null, "SeekSilent 应触发 PlayheadChanged");
        Assert(timeline.PlayheadUs == 2_920_000L, $"PlayheadUs 应定位至 2,920,000 us，实际 {timeline.PlayheadUs}");
        Assert(timeline.ClockPlayer is { IsScrubbingMuted: true, FiredEventCount: 0 },
            "拖动/Seek 必须保持静音且不触发或重发一次性事件");

        // Ruler click seeks silently
        var rulerRect = timeline.GetRulerRect(offscreenRect);
        timeline.SimulateClickAt(new Point(rulerRect.Left + rulerRect.Width / 2, rulerRect.Top + rulerRect.Height / 2), offscreenRect);
        Assert(timeline.PlayheadUs > 2_000_000L && timeline.PlayheadUs < 3_200_000L, "点击标尺应正确静音 Seek");
        Assert(timeline.ClockPlayer is { IsScrubbingMuted: true, FiredEventCount: 0 }, "点击标尺 Seek 不得重发事件");

        // D. All 6 locked template tracks intercept clicks with "P3 首版锁定模板轨"
        NineTrackKind[] lockedTracks =
        [
            NineTrackKind.Expression,
            NineTrackKind.Weapon,
            NineTrackKind.Lighting,
            NineTrackKind.Time,
            NineTrackKind.DesktopInteraction,
            NineTrackKind.Audio
        ];
        var interceptedTracks = new HashSet<NineTrackKind>();
        timeline.LockedTrackClicked += args =>
        {
            Assert(args.Message.Contains(ForgeTimelineControl.LockedTrackNoticePrefix, StringComparison.Ordinal),
                $"锁定轨提示必须包含“{ForgeTimelineControl.LockedTrackNoticePrefix}”，实际：{args.Message}");
            interceptedTracks.Add(args.Track);
        };

        foreach (var locked in lockedTracks)
        {
            var row = timeline.GetTrackRowRect(locked, offscreenRect);
            Assert(!row.IsEmpty, $"锁定轨 {locked} 应具有有效绘制区域");
            timeline.SimulateClickAt(new Point(row.Left + row.Width / 2, row.Top + row.Height / 2), offscreenRect);
        }
        Assert(interceptedTracks.Count == 6, $"全部 6 条锁定模板轨都必须拦截点击，实际拦截 {interceptedTracks.Count} 条");

        // E. Editable track segment selection + drag move callback
        TimelineSegmentMoveEventArgs? moveArgs = null;
        timeline.SegmentMoved += m => moveArgs = m;
        var vfxRect = timeline.GetSegmentRect(NineTrackKind.Vfx, "dawn_impact_arc", offscreenRect);
        Assert(!vfxRect.IsEmpty, "特效片段 dawn_impact_arc 应具有有效片段矩形");
        timeline.SimulateClickAt(new Point(vfxRect.Left + vfxRect.Width / 2, vfxRect.Top + vfxRect.Height / 2), offscreenRect);
        Assert(timeline.SelectedSegment is { Track: NineTrackKind.Vfx, ItemId: "dawn_impact_arc" },
            "点击可编辑 VFX 片段应正确选中");
        Assert(timeline.SimulateSegmentDrag(NineTrackKind.Vfx, "dawn_impact_arc", 100_000L), "拖动可编辑片段应触发回调");
        Assert(moveArgs is { Track: NineTrackKind.Vfx, ItemId: "dawn_impact_arc", NewStartUs: 3_020_000L, NewEndUs: 3_300_000L },
            $"拖动后区间应为 [3_020_000, 3_300_000)，实际 [{moveArgs?.NewStartUs}, {moveArgs?.NewEndUs})");

        // Attempting to drag a locked track must be rejected
        Assert(!timeline.SimulateSegmentDrag(NineTrackKind.Audio, "dawn_hit_sfx", 100_000L), "锁定轨片段不得允许拖动");

        // F. Force real Win32 handle creation & DrawToBitmap paint
        timeline.CreateControl();
        Assert(timeline.IsHandleCreated, "CreateControl 应成功创建 ForgeTimelineControl 句柄");
        using (var hwndBmp = new Bitmap(timeline.Width, timeline.Height))
            timeline.DrawToBitmap(hwndBmp, new Rectangle(0, 0, timeline.Width, timeline.Height));
    }

    // ==================== 2. ForgeWorkshopForm full 6-workspace E2E verification ====================

    private static void TestWorkshopFormSixWorkspacesRealVrmEditDraftExportAndDispose()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-forge-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        ForgeWorkshopForm? form = null;
        try
        {
            form = new ForgeWorkshopForm(SwitcherPalette.ObsidianAurora, tempDir);
            _ = form.Handle;
            form.CreateControl();
            form.PerformLayout();
            Assert(form.IsHandleCreated, "ForgeWorkshopForm 必须成功创建窗口句柄");

            // Force handle & paint on embedded timeline control and full form
            _ = form.TimelineControl.Handle;
            form.TimelineControl.CreateControl();
            Assert(form.TimelineControl.IsHandleCreated, "内嵌 ForgeTimelineControl 必须成功创建句柄");
            using (var tlBmp = new Bitmap(Math.Max(420, form.TimelineControl.Width), Math.Max(260, form.TimelineControl.Height)))
                form.TimelineControl.DrawToBitmap(tlBmp, new Rectangle(0, 0, tlBmp.Width, tlBmp.Height));
            using (var formBmp = new Bitmap(form.Width, form.Height))
                form.DrawToBitmap(formBmp, new Rectangle(0, 0, form.Width, form.Height));

            // 1. Switch across all 6 workspaces and verify theme switching (Dark -> Light -> Dark)
            foreach (var tab in Enum.GetValues<ForgeWorkspaceTab>())
            {
                form.SwitchWorkspace(tab);
                form.PerformLayout();
                Assert(form.ActiveWorkspace == tab, $"应成功切换至工作区 {tab}");
            }
            form.ApplyStyleUpdate(SwitcherPalette.CloudCream, UiCornerStyle.CuteRound, 100);
            form.ApplyStyleUpdate(SwitcherPalette.ObsidianAurora, UiCornerStyle.CuteRound, 100);

            // 2. Model Inspection workspace: inspect real built-in Sendagaya_Shibu.vrm (read-only, 96 weighted bones, 0 overflow)
            form.SwitchWorkspace(ForgeWorkspaceTab.ModelInspection);
            string? shibuPath = ForgeWorkshopForm.ResolveBuiltInModelPath("Sendagaya_Shibu.vrm");
            Assert(shibuPath is not null && File.Exists(shibuPath), "必须找到仓库内置 Sendagaya_Shibu.vrm");
            string shibuShaBefore = ComputeFileSha256(shibuPath!);

            var report = form.InspectModelFile(shibuPath!);
            Assert(report is not null, $"体检 Sendagaya_Shibu.vrm 失败：{form.LastInspectionError}");
            Assert(report!.ReadOnlyVerified, "体检必须标记 ReadOnlyVerified=true");
            Assert(report.Appearance.Passed && report.Humanoid.Passed && report.Expression.Passed,
                "Sendagaya_Shibu.vrm 应通过造型/人形/表情三级");
            Assert(report.HighestPassedTier == CharacterCapabilityTier.Expression,
                $"Sendagaya_Shibu.vrm 最高通过等级应为 Expression，实际 {report.HighestPassedTier}");
            Assert(report.Humanoid.BoneWeightAudit is { UniqueWeightedJointCount: 96, OverflowedWeightedJointCount: 0, FitsWithoutWeightedLoss: true },
                $"Sendagaya_Shibu.vrm 实权骨应为 96 且 0 溢出，实际 weighted={report.Humanoid.BoneWeightAudit?.UniqueWeightedJointCount}, overflow={report.Humanoid.BoneWeightAudit?.OverflowedWeightedJointCount}");
            Assert(report.Humanoid.BoneWeightAudit!.PaletteAllocatedCount <= 128, "调色板槽位必须 <= 128");
            Assert(report.Expression.VrmExpressionGroupCount == 15 && report.Expression.MaxMorphTargetsPerPrimitive == 41,
                $"表情组/形变目标应分别统计为 15/41，实际 {report.Expression.VrmExpressionGroupCount}/{report.Expression.MaxMorphTargetsPerPrimitive}");
            Assert(report.FineFaceCapture.TotalInputChannelCount == 52
                && report.FineFaceCapture.ExactSupportedCount + report.FineFaceCapture.DegradedFallbackCount + report.FineFaceCapture.UnsupportedCount == 52,
                "ARKit 52 通道映射表计数之和必须等于 52");

            string shibuShaAfter = ComputeFileSha256(shibuPath!);
            Assert(shibuShaBefore == shibuShaAfter, "只读体检绝不得修改内置 Sendagaya_Shibu.vrm 原件");

            // 3. AI Modeling (ComfyUI) workspace: default off, parameter injection, graceful fallback on submit & cancel
            form.SwitchWorkspace(ForgeWorkspaceTab.AiModeling);
            Assert(!form.CurrentComfyUiOptions.Enabled, "ComfyUI 工作区必须保持默认关闭");
            Assert(form.BuildPatchedComfyUiWorkflow("TRELLIS.2").Success, "TRELLIS.2 参数注入应成功");
            Assert(form.BuildPatchedComfyUiWorkflow("UniRig").Success, "UniRig 参数注入应成功");
            Assert(form.BuildPatchedComfyUiWorkflow("HY-Motion").Success, "HY-Motion 参数注入应成功");
            var comfySubmit = form.SubmitCurrentComfyUiTaskAsync().GetAwaiter().GetResult();
            Assert(!comfySubmit.Success && comfySubmit.FailureKind == ComfyUiFailureKind.ClientDisabled
                && comfySubmit.Fallback is { ManualImportAvailable: true },
                "默认关闭状态下提交 ComfyUI 应优雅降级为手工导入");
            var comfyCancel = form.CancelCurrentComfyUiTaskAsync().GetAwaiter().GetResult();
            Assert(!comfyCancel.Success && comfyCancel.FailureKind == ComfyUiFailureKind.ClientDisabled,
                "默认关闭状态下显式取消应安全返回 ClientDisabled 且无异常");

            // 4. Motion & VFX workspaces
            form.SwitchWorkspace(ForgeWorkspaceTab.Motion);
            string seqSummary = form.SimulateSitStandHoldSignSequence();
            Assert(seqSummary.Contains("StandUp", StringComparison.Ordinal)
                && seqSummary.Contains("HoldSign", StringComparison.Ordinal)
                && seqSummary.Contains("SitDown", StringComparison.Ordinal),
                "动作区应完整演练 坐下→起身→举牌→落手→坐回 状态链");

            form.SwitchWorkspace(ForgeWorkspaceTab.Vfx);
            form.PerformLayout();

            // 5. Skill Director: three-track edit, Undo, Redo, affected tracks output, locked-track interception
            form.SwitchWorkspace(ForgeWorkspaceTab.SkillDirector);
            form.LoadCanonicalDawnProject();

            var cycle = form.ApplySampleMotionEditAndUndo();
            Assert(cycle.EditResult.Success && cycle.EditResult.AffectedTracks.SequenceEqual([NineTrackKind.Motion]),
                "示例动作编辑应成功且仅影响 Motion 轨");
            Assert(cycle.UndoDepthAfterEdit == 1, "编辑后 Undo 深度应为 1");
            Assert(cycle.UndoResult.Success && cycle.UndoDepthAfterUndo == 0 && cycle.RedoDepthAfterUndo == 1,
                "Undo 后应恢复 Undo=0 / Redo=1");

            var redoRes = form.RedoLastEdit();
            Assert(redoRes.Success && redoRes.AffectedTracks.SequenceEqual([NineTrackKind.Motion]), "Redo 应恢复动作编辑");

            // Drag VFX cue through embedded timeline control -> routes to ForgeProjectSession
            Assert(form.TimelineControl.SimulateSegmentDrag(NineTrackKind.Vfx, "dawn_impact_arc", 100_000L),
                "拖动内嵌时间轴 VFX 片段应成功");
            Assert(form.CurrentSession.CurrentWork.Vfx.Any(v => v.Id == "dawn_impact_arc" && v.StartUs == 3_020_000L),
                "拖动 VFX 片段应更新工程会话数据");

            var savedSnap = form.SaveCurrentProject("UI 联调三轨保存");
            Assert(savedSnap.Version == 2, $"保存后版本应递增至 v2，实际 v{savedSnap.Version}");
            Assert(savedSnap.AffectedTracks.SequenceEqual([NineTrackKind.Motion, NineTrackKind.Vfx]),
                $"保存受影响轨道应为 [Motion, Vfx]，实际 [{string.Join(",", savedSnap.AffectedTracks)}]");
            Assert(form.LastAffectedTracksDisplay.Contains("v2", StringComparison.Ordinal)
                && form.LastAffectedTracksDisplay.Contains("Motion", StringComparison.Ordinal)
                && form.LastAffectedTracksDisplay.Contains("VFX", StringComparison.Ordinal),
                $"UI 受影响轨道清单应包含 v2 与 Motion/VFX，实际：{form.LastAffectedTracksDisplay}");

            // Locked track click interception inside form
            var audioRow = form.TimelineControl.GetTrackRowRect(NineTrackKind.Audio);
            form.TimelineControl.SimulateClickAt(new Point(audioRow.Left + audioRow.Width / 2, audioRow.Top + audioRow.Height / 2));
            Assert(form.LastLockedTrackNotice.Contains(ForgeTimelineControl.LockedTrackNoticePrefix, StringComparison.Ordinal),
                $"点击锁定音频轨应展示“{ForgeTimelineControl.LockedTrackNoticePrefix}”，实际：{form.LastLockedTrackNotice}");

            var lockedCmdRes = form.ExecuteTrackEdit(new LockedTrackMutationAttemptCommand(NineTrackKind.Lighting, "ui_override"));
            Assert(!lockedCmdRes.Success && lockedCmdRes.ErrorCode == ForgeEditErrorCode.LockedTrackReadOnly,
                "直接尝试修改锁定光照轨必须被拒绝");

            // FTCS1 lossless upgrade import & downgrade loss preview
            var legacyRei = AnimeSkillCatalog.GetByIdOrDefault("rei").UltimateSkill with { DurationSec = 6.0f, ImpactNormTime = 0.5f };
            string ftcs1Code = AnimeSkillCatalog.EncodeSkillCode(legacyRei);
            Assert(form.TryImportFtcs1Code(ftcs1Code, out var ftcs1Err, manualEquipOrder: 3), $"FTCS1 导入失败：{ftcs1Err}");
            Assert(form.CurrentSession.ImportedFromFtcs1 && form.CurrentSession.OriginalFtcs1Code == ftcs1Code
                && form.CurrentSession.ManualEquipOrder == 3, "FTCS1 原码与手动装备顺序必须完整保留");
            Assert(form.CurrentSession.PreviewDowngradeToFtcs1().CanLosslesslyDowngrade, "未编辑前应可无损降级");
            Assert(form.ExecuteTrackEdit(new AddCameraSegmentCommand(
                new CameraTrackSegment("cam_extra_ui", 3_000_000, 4_000_000, "closeup_cut", 20f, -5f, 1.5f, IsCut: true))).Success,
                "应允许在导入后的镜头轨新增分镜");
            Assert(form.CurrentSession.PreviewDowngradeToFtcs1().LostTracks.Contains(NineTrackKind.Camera),
                "增加镜头分镜后降级预览应列明 Camera 轨将丢失");

            // Reload canonical Dawn work for AI draft & export tests
            form.LoadCanonicalDawnProject();

            // 6. AI Skill Draft Compiler preview: valid draft + malicious script draft blocking
            const string validDraftJson = """
            {
              "schema": "ftcskill/v2-draft",
              "durationUs": 5200000,
              "markers": { "impact": 2920000 },
              "tracks": {
                "motion": [{ "clip": "builtin:dawn_ultimate", "contactAt": "impact" }],
                "vfx": [{ "asset": "draft:arc", "anchor": "blade.tip", "at": "impact", "fallback": "draft:arc-atlas" }],
                "audio": [{ "cue": "draft:hit", "at": "impact" }]
              }
            }
            """;
            var validDraft = form.CompileDraftJson(validDraftJson);
            Assert(validDraft.Success && validDraft.Draft is not null, "合法 AI 草稿必须编译成功");
            Assert(validDraft.Draft!.ChangeDiff.Count > 0, "合法 AI 草稿应生成非空 ChangeDiff");
            Assert(validDraft.Draft.RequiresExplicitUserConfirmation
                && !validDraft.Draft.IsEquipped
                && !validDraft.Draft.HasBoundHotkeys
                && !validDraft.Draft.Permissions.CanAutoEquip
                && !validDraft.Draft.Permissions.CanBindHotkeys,
                "合法 AI 草稿必须强制用户显式确认，绝不自动装备或绑热键");

            const string maliciousDraftJson = """
            {
              "schema": "ftcskill/v2-draft",
              "title": "<script>alert(1)</script>",
              "durationUs": 2000000,
              "autoEquip": true,
              "hotkey": "Ctrl+Alt+R",
              "tracks": {
                "motion": [{ "clip": "evil_payload.ps1" }],
                "vfx": [{ "asset": "https://evil.example/a", "anchor": "blade.tip" }]
              }
            }
            """;
            var badDraft = form.CompileDraftJson(maliciousDraftJson);
            Assert(!badDraft.Success && badDraft.Draft is null, "恶意脚本与越权 AI 草稿必须阻断");
            Assert(badDraft.Issues.Any(i => i.Code == DraftCompileErrorCode.ScriptOrExecutableForbidden),
                "恶意草稿必须触发 ScriptOrExecutableForbidden");
            Assert(badDraft.Issues.Any(i => i.Code == DraftCompileErrorCode.ForbiddenPrivilegeRequest),
                "自动装备/绑热键字段必须触发 ForbiddenPrivilegeRequest");
            Assert(badDraft.Issues.Any(i => i.Code == DraftCompileErrorCode.ExternalUrlForbidden),
                "外部 URL 必须触发 ExternalUrlForbidden");

            // 7. Persona & Export: .ftcskill export round-trip through SkillPackageValidator + red blocking check
            form.SwitchWorkspace(ForgeWorkspaceTab.PersonaAndExport);
            string okExportPath = Path.Combine(tempDir, "dawn_ui_export.ftcskill");
            var exportRes = form.ExportCurrentProjectTo(okExportPath);
            Assert(exportRes.Success && File.Exists(okExportPath) && !form.IsExportBlockedVisible,
                $"合法作品导出应通过，阻断理由：{string.Join("; ", exportRes.BlockingReasons.Select(r => r.Message))}");
            Assert(exportRes.Ftcs2Code is not null && exportRes.Ftcs2Code.StartsWith("FTCS2:", StringComparison.Ordinal),
                "导出结果应生成有效 FTCS2: 码");

            var validatorRoundTrip = SkillPackageValidator.ValidateFile(okExportPath, null, exportRes.PackageSha256);
            Assert(validatorRoundTrip.IsValid && validatorRoundTrip.Manifest is { DurationUs: 5_200_000L },
                $"导出的 .ftcskill 必须独立往返通过 SkillPackageValidator：{string.Join("; ", validatorRoundTrip.Issues.Select(i => i.Message))}");
            Assert(FtcsUpgradeMapper.TryDecodeFtcs2(exportRes.Ftcs2Code, out var decodedV2, out var ftcs2Err)
                && decodedV2 is { DurationUs: 5_200_000L }, $"FTCS2 往返解码失败：{ftcs2Err}");

            // Red-block unauthorized + absolute-path + synthetic-secret export
            string blockedExportPath = Path.Combine(tempDir, "blocked_ui_export.ftcskill");
            var blockedReq = new ForgeExportRequest(
                Work: form.CurrentSession.CurrentWork,
                ProjectVersion: form.CurrentSession.SavedVersion,
                Assets:
                [
                    new ForgePackageAssetInput(
                        AssetId: "clips/unapproved.vrma",
                        PackagePath: "clips/unapproved.vrma",
                        ContentBytes: Encoding.UTF8.GetBytes("UNAPPROVED"),
                        SourceOrigin: "unknown",
                        LicenseStatus: AssetLicenseStatus.PendingReview,
                        AllowRedistribution: false)
                ],
                Metadata: new Dictionary<string, string>
                {
                    ["badPath"] = @"C:\Users\CanaryDemo\secret.blend"
                },
                ExportLogs: ["header " + "sk-ant-" + "api03-" + "synthetic_demo_0000000000"],
                CanaryProfile: new ForgeRedactionCanaryProfile(CanaryUsernames: ["CanaryDemo"]));

            var blockedRes = form.ExportCurrentProjectTo(blockedExportPath, blockedReq);
            Assert(!blockedRes.Success && !File.Exists(blockedExportPath), "未授权/含绝对路径/含凭据导出必须阻断且不写出文件");
            Assert(form.IsExportBlockedVisible && form.LastExportBlockBannerText.Contains("阻断", StringComparison.Ordinal),
                "导出阻断时必须显示红色阻断告警");
            Assert(blockedRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.UnauthorizedRedistribution),
                "阻断清单应包含 UnauthorizedRedistribution");
            Assert(blockedRes.BlockingReasons.Any(r => r.Code is ForgeExportBlockCode.AbsolutePathDetected or ForgeExportBlockCode.SensitiveDataLeak),
                "阻断清单应包含绝对路径/凭据脱敏拦截");

            // 8. Clean Dispose
            var tlRef = form.TimelineControl;
            form.Close();
            form.Dispose();
            Assert(form.IsDisposed && tlRef.IsDisposed, "关闭释放后主窗体与时间轴控件必须完整 Disposed");
            form = null;
        }
        finally
        {
            if (form is not null && !form.IsDisposed)
            {
                try { form.Dispose(); } catch { }
            }
            TryDeleteDirectory(tempDir);
        }
    }

    // ==================== 3. Repeated form create/paint/dispose zero GDI leak check ====================

    private static void TestRepeatedWorkshopLifecycleNoGdiLeak()
    {
        // Warm up static WinForms / UiPaintCache one-time allocations
        RunOneFormCycle(SwitcherPalette.ObsidianAurora);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        uint gdiAfterWarmup = CurrentGdiObjects();

        for (int i = 0; i < 4; i++)
        {
            RunOneFormCycle(i % 2 == 0 ? SwitcherPalette.CloudCream : SwitcherPalette.ObsidianAurora);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        uint gdiAfterCycles = CurrentGdiObjects();
        int delta = (int)gdiAfterCycles - (int)gdiAfterWarmup;
        Assert(delta <= 4,
            $"重复创建/绘制/销毁 ForgeWorkshopForm 4 轮后不应存在 GDI 泄漏（热身后={gdiAfterWarmup}，4 轮后={gdiAfterCycles}，增量={delta}）");
    }

    private static void RunOneFormCycle(SwitcherPalette palette)
    {
        using var form = new ForgeWorkshopForm(palette);
        _ = form.Handle;
        form.CreateControl();
        form.PerformLayout();
        _ = form.TimelineControl.Handle;
        form.TimelineControl.CreateControl();
        using var bmp = new Bitmap(640, 280);
        using var g = Graphics.FromImage(bmp);
        form.TimelineControl.RenderToGraphics(g, new Rectangle(0, 0, 640, 280));
        form.SwitchWorkspace(ForgeWorkspaceTab.ModelInspection);
        form.SwitchWorkspace(ForgeWorkspaceTab.PersonaAndExport);
        form.Close();
    }

    private static string ComputeFileSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
