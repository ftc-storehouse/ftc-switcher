using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FtcSwitcher.Forge;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class ForgeCoreTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("FORGE_CORE_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FORGE_CORE_TESTS_FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    public static void Run()
    {
        TestThreeTrackEditingLockedTrackProtectionUndoRedoAndSnapshots();
        TestFtcs1LosslessImportAndDowngradeDiffPreview();
        TestForgeSkillExporterRoundTripAndRedactionGates();
        TestComfyUiDagClientPoliciesPatchingAndMockHttpListener();
    }

    // ==================== 1. Three-track model, locked-track protection, Undo/Redo, snapshots ====================

    private static void TestThreeTrackEditingLockedTrackProtectionUndoRedoAndSnapshots()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-forge-store-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ForgeProjectStore(tempDir);
            var session = store.CreateDawnProject("dawn_forge_v1");

            // Verify exact 3 editable tracks vs 6 locked read-only template tracks (02 §4 & P-03)
            Assert(session.EditableTracks.Count == 3
                && session.IsTrackEditable(NineTrackKind.Motion)
                && session.IsTrackEditable(NineTrackKind.Vfx)
                && session.IsTrackEditable(NineTrackKind.Camera),
                "工坊首版应仅开放 Motion / Vfx / Camera 三条可编辑轨道");

            NineTrackKind[] lockedKinds =
            [
                NineTrackKind.Expression,
                NineTrackKind.Weapon,
                NineTrackKind.Lighting,
                NineTrackKind.Time,
                NineTrackKind.DesktopInteraction,
                NineTrackKind.Audio
            ];
            foreach (var locked in lockedKinds)
            {
                Assert(!session.IsTrackEditable(locked) && session.LockedTracks.Contains(locked),
                    $"轨道 {locked} 应为只读锁定模板轨道");
            }

            Assert(session.SavedVersion == 1 && session.SavedSnapshots.Count == 1, "初始保存版本应为 v1");
            Assert(!session.HasUnsavedChanges && !session.CanUndo && !session.CanRedo, "初始状态不应有未保存更改或撤销历史");

            // Attempt to mutate EVERY ONE of the 6 locked tracks -> must be rejected cleanly with state unchanged
            var beforeLockedAttack = session.CurrentWork;
            foreach (var locked in lockedKinds)
            {
                var rej = session.Execute(new LockedTrackMutationAttemptCommand(locked, "override_segment"));
                Assert(!rej.Success && rej.ErrorCode == ForgeEditErrorCode.LockedTrackReadOnly,
                    $"尝试修改锁定轨道 {locked} 必须返回 LockedTrackReadOnly，实际 {rej.ErrorCode}");
                Assert(rej.UndoDepth == 0 && rej.AffectedTracks.Count == 0,
                    $"锁定轨道越界修改被拒后不得污染命令栈或受影响轨道");
            }

            // Composite batch containing one valid Motion edit + one locked Audio edit -> atomic reject!
            var badBatch = new CompositeForgeCommand(
            [
                new AddMotionClipCommand(new MotionTrackClip("m_bad_batch", 0, 500_000, "builtin:walk_stop")),
                new LockedTrackMutationAttemptCommand(NineTrackKind.Audio, "replace_audio")
            ]);
            var badBatchRes = session.Execute(badBatch);
            Assert(!badBatchRes.Success && badBatchRes.ErrorCode == ForgeEditErrorCode.LockedTrackReadOnly,
                "包含锁定轨修改的批量命令必须整体拒绝");
            Assert(session.CurrentWork.Motion.SequenceEqual(beforeLockedAttack.Motion),
                "批量命令拒绝后动作轨不得残留部分写入");

            // Invalid time bounds & duplicate ID rejection
            var badTime = session.Execute(new AddMotionClipCommand(new MotionTrackClip("m_oob", 5_000_000, 6_000_000, "builtin:idle_base")));
            Assert(!badTime.Success && badTime.ErrorCode == ForgeEditErrorCode.InvalidTimeRange, "越界动作时间应被拒绝");
            var dupId = session.Execute(new AddMotionClipCommand(new MotionTrackClip(FtcsUpgradeMapper.DawnMotionTrackId, 0, 1_000_000, "builtin:idle_base")));
            Assert(!dupId.Success && dupId.ErrorCode == ForgeEditErrorCode.DuplicateItemId, "重复动作 ID 应被拒绝");

            // 1) Edit Motion track -> Save v2 -> AffectedTracks must be strictly [Motion]
            var stackBeforeEdit1 = session.UndoStack;
            var addMotion = session.Execute(new AddMotionClipCommand(
                new MotionTrackClip("dawn_flourish", 4_200_000, 5_200_000, "builtin:wave_hand", BoneMask: "upper_body")));
            Assert(addMotion.Success && addMotion.AffectedTracks.SequenceEqual([NineTrackKind.Motion]), "添加动作片段应成功并仅影响 Motion");
            Assert(stackBeforeEdit1.IsEmpty && !session.UndoStack.IsEmpty, "不可变命令栈历史快照不得被后续执行原地篡改");
            Assert(session.UndoDepth == 1 && session.CanUndo && !session.CanRedo && session.HasUnsavedChanges, "命令栈状态不正确");

            var snapV2 = store.SaveProject(session.ProjectId, "新增收尾动作");
            Assert(snapV2.Version == 2 && snapV2.PreviousVersion == 1, $"保存后版本应递增至 v2，实际 v{snapV2.Version}");
            Assert(snapV2.AffectedTracks.SequenceEqual([NineTrackKind.Motion]),
                $"v2 保存受影响轨道应仅为 [Motion]，实际 [{string.Join(",", snapV2.AffectedTracks)}]");
            Assert(!session.HasUnsavedChanges, "保存后 HasUnsavedChanges 应重置为 false");

            // 2) Edit Vfx + Camera, then Undo Camera -> Save v3 -> AffectedTracks must be strictly [Vfx]
            var addVfx = session.Execute(new AddVfxCueCommand(
                new VfxTrackCue("dawn_feather_burst", 2_920_000, 3_400_000, "builtin:feather_single", "blade.tip",
                    MarkerRef: "impact", FallbackAssetRef: "builtin:feather_atlas", MaxParticles: 480)));
            Assert(addVfx.Success && addVfx.AffectedTracks.SequenceEqual([NineTrackKind.Vfx]), "添加特效片段应成功");

            var addCam = session.Execute(new AddCameraSegmentCommand(
                new CameraTrackSegment("shot_extra", 3_060_000, 3_600_000, "hero_low_angle", 22f, -8f, 1.35f, IsCut: true)));
            Assert(addCam.Success && addCam.AffectedTracks.SequenceEqual([NineTrackKind.Camera]), "添加镜头分镜应成功");
            Assert(session.PendingAffectedTracks.SequenceEqual([NineTrackKind.Vfx, NineTrackKind.Camera]),
                "保存前待提交轨道应为 [Vfx, Camera]");

            // Undo Camera edit -> Redo stack gets Camera, PendingAffectedTracks drops back to [Vfx]
            var undoCam = session.Undo();
            Assert(undoCam.Success && undoCam.AffectedTracks.SequenceEqual([NineTrackKind.Camera]), "Undo 应准确撤销镜头修改");
            Assert(session.CanRedo && session.RedoDepth == 1 && session.UndoDepth == 2, "Undo 后 Redo 深度应为 1");
            Assert(session.PendingAffectedTracks.SequenceEqual([NineTrackKind.Vfx]), "Undo 镜头后待保存受影响轨道应仅剩 [Vfx]");

            var snapV3 = store.SaveProject(session.ProjectId, "仅保存特效改动");
            Assert(snapV3.Version == 3 && snapV3.AffectedTracks.SequenceEqual([NineTrackKind.Vfx]),
                $"v3 保存受影响轨道应仅为 [Vfx]，实际 [{string.Join(",", snapV3.AffectedTracks)}]");

            // Redo Camera edit -> Save v4 -> AffectedTracks must be [Camera]
            var redoCam = session.Redo();
            Assert(redoCam.Success && redoCam.AffectedTracks.SequenceEqual([NineTrackKind.Camera]), "Redo 应恢复镜头分镜");
            Assert(!session.CanRedo && session.UndoDepth == 3, "Redo 后 Redo 栈应为空");

            var snapV4 = store.SaveProject(session.ProjectId, "恢复并保存镜头分镜");
            Assert(snapV4.Version == 4 && snapV4.AffectedTracks.SequenceEqual([NineTrackKind.Camera]),
                $"v4 保存受影响轨道应仅为 [Camera]，实际 [{string.Join(",", snapV4.AffectedTracks)}]");

            // Verify new command clears Redo stack after an Undo
            var undoForBranch = session.Undo();
            Assert(undoForBranch.Success && session.CanRedo, "撤销后应可重做");
            var updateCam = session.Execute(new UpdateCameraSegmentCommand(
                "shot_0_feather",
                session.CurrentWork.Camera[0] with { Zoom = 1.40f }));
            Assert(updateCam.Success && !session.CanRedo && session.RedoDepth == 0, "执行新命令后 Redo 栈必须清空");

            // Undo everything down to empty stack, verify NothingToUndo / NothingToRedo boundaries
            while (session.CanUndo)
                Assert(session.Undo().Success, "连续 Undo 应全部成功");
            Assert(session.Undo().ErrorCode == ForgeEditErrorCode.NothingToUndo, "空栈 Undo 应返回 NothingToUndo");
            while (session.CanRedo)
                Assert(session.Redo().Success, "连续 Redo 应全部成功");
            Assert(session.Redo().ErrorCode == ForgeEditErrorCode.NothingToRedo, "空栈 Redo 应返回 NothingToRedo");

            // Locked tracks must still exactly match the read-only template after all edits/undo/redo
            Assert(ForgeProjectStore.MatchesLockedTemplate(session.CurrentWork, session.LockedTemplate),
                "全程编辑/撤销/重做后 6 条锁定轨道必须与只读模板保持完全一致");

            // Persistence round-trip in a fresh store instance
            var snapV5 = store.SaveProject(session.ProjectId, "最终落盘");
            var reloadedStore = new ForgeProjectStore(tempDir);
            Assert(reloadedStore.TryLoadPersistedProject(session.ProjectId, out var loaded, out var loadErr) && loaded is not null,
                $"持久化加载失败：{loadErr}");
            Assert(loaded!.SavedVersion == snapV5.Version
                && loaded.CurrentWork.Motion.SequenceEqual(snapV5.Work.Motion)
                && loaded.CurrentWork.Vfx.SequenceEqual(snapV5.Work.Vfx)
                && loaded.CurrentWork.Camera.SequenceEqual(snapV5.Work.Camera)
                && ForgeProjectStore.MatchesLockedTemplate(loaded.CurrentWork, loaded.LockedTemplate),
                "持久化重加载后的三轨与锁定模板状态应与保存快照完全一致");

            // Tampering with locked track on disk must be rejected on load
            string persistedFile = Path.Combine(tempDir, $"{session.ProjectId}.forge.json");
            var diskObj = JsonNode.Parse(File.ReadAllText(persistedFile, Encoding.UTF8))!.AsObject();
            diskObj["work"]!["audio"] = new JsonArray();
            File.WriteAllText(persistedFile, diskObj.ToJsonString(), new UTF8Encoding(false));
            Assert(!reloadedStore.TryLoadPersistedProject(session.ProjectId, out _, out var tamperErr)
                && tamperErr.Contains("锁定轨道", StringComparison.Ordinal),
                $"篡改落盘锁定轨道必须被加载器拒绝，实际错误：{tamperErr}");

            // Custom project creation via explicit minimal safe template & FTCS2 import round-trip
            var customProj = store.CreateProject("custom_min", "轻量测试作品", "dawn", 3_000_000);
            Assert(customProj.LockedTemplate.TemplateId == "template:minimal_safe", "默认应绑定轻量安全只读模板");
            string ftcs2Round = FtcsUpgradeMapper.EncodeFtcs2(customProj.CurrentWork);
            Assert(store.TryImportFromFtcs2(ftcs2Round, out var importedV2, out var v2Err, "custom_min_v2") && importedV2 is not null,
                $"FTCS2 导入工坊失败：{v2Err}");
            Assert(importedV2!.CurrentWork.DurationUs == 3_000_000 && !importedV2.IsTrackEditable(NineTrackKind.Lighting),
                "FTCS2 导入后仍须冻结六条锁定轨道");
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    // ==================== 2. FTCS1 lossless import & downgrade difference preview ====================

    private static void TestFtcs1LosslessImportAndDowngradeDiffPreview()
    {
        var store = new ForgeProjectStore();
        var legacyRei = AnimeSkillCatalog.GetByIdOrDefault("rei").UltimateSkill with
        {
            DurationSec = 9.25f,
            ImpactNormTime = 0.48f
        };
        string ftcs1Code = AnimeSkillCatalog.EncodeSkillCode(legacyRei);

        Assert(store.TryImportFromFtcs1(ftcs1Code, out var session, out var err, projectId: "rei_upgraded", manualEquipOrder: 5)
            && session is not null,
            $"FTCS1 无损升级导入失败：{err}");

        Assert(session!.ImportedFromFtcs1, "应标记为 FTCS1 导入项目");
        Assert(session.OriginalFtcs1Code == ftcs1Code, "必须原样保留 FTCS1 原码");
        Assert(session.ManualEquipOrder == 5, "必须保留用户手动装备顺序");
        Assert(session.UseLegacyPlayerByDefault, "未编辑的旧技能升级应默认允许继续使用旧播放器");
        Assert(session.CurrentWork.DurationUs == 9_250_000L, $"升级时长应为 9_250_000 us，实际 {session.CurrentWork.DurationUs}");
        Assert(session.CurrentWork.MarkersUs["impact"] == 4_440_000L, $"升级命中标记应为 4_440_000 us，实际 {session.CurrentWork.MarkersUs["impact"]}");

        // Before any v2 edits, downgrading back to FTCS1 is lossless
        var initialDowngrade = session.PreviewDowngradeToFtcs1();
        Assert(initialDowngrade.CanLosslesslyDowngrade && initialDowngrade.Losses.Count == 0,
            $"未编辑的 FTCS1 升级项目应可无损降级，实际损失：[{string.Join("; ", initialDowngrade.SummaryLines)}]");

        // Edit the 3 open tracks to introduce v2-only features -> downgrade preview must list lost tracks clearly
        var batch = new CompositeForgeCommand(
        [
            new AddMotionClipCommand(new MotionTrackClip("rei_followup", 4_440_000, 9_250_000, "builtin:draw_blade", BoneMask: "upper_body")),
            new AddVfxCueCommand(new VfxTrackCue("rei_vfx_extra", 4_440_000, 5_100_000, "builtin:dawn_slash_arc", "blade.tip", MarkerRef: "impact", MaxParticles: 600)),
            new AddCameraSegmentCommand(new CameraTrackSegment("rei_cam_cut", 4_440_000, 6_000_000, "closeup_cut", 28f, -5f, 1.8f, IsCut: true))
        ]);
        var editRes = session.Execute(batch);
        Assert(editRes.Success && editRes.AffectedTracks.SequenceEqual([NineTrackKind.Motion, NineTrackKind.Vfx, NineTrackKind.Camera]),
            $"三轨批量编辑应成功，实际：{editRes.Message}");

        var saved = session.Save("升级为三轨 v2 演出");
        Assert(!session.UseLegacyPlayerByDefault, "编辑并另存新版本后不应再默认走旧播放器");
        Assert(saved.Work.LegacySourceCode == ftcs1Code && saved.Work.ManualEquipOrder == 5,
            "另存新版本后仍须保留原 FTCS1 码与装备顺序");

        var downgrade = saved.DowngradeToFtcs1Preview;
        Assert(!downgrade.CanLosslesslyDowngrade, "增加多段三轨内容后降级回 FTCS1 不得声明为无损");
        Assert(downgrade.LostTracks.Contains(NineTrackKind.Motion)
            && downgrade.LostTracks.Contains(NineTrackKind.Vfx)
            && downgrade.LostTracks.Contains(NineTrackKind.Camera),
            $"降级清单应列出 Motion/Vfx/Camera 丢失，实际 [{string.Join(",", downgrade.LostTracks)}]");
        Assert(downgrade.SummaryLines.Any(l => l.StartsWith("motion:", StringComparison.Ordinal))
            && downgrade.SummaryLines.Any(l => l.StartsWith("vfx:", StringComparison.Ordinal))
            && downgrade.SummaryLines.Any(l => l.StartsWith("camera:", StringComparison.Ordinal)),
            "降级摘要行应明确标注每条丢失轨道");

        // Reject invalid FTCS1 code cleanly
        Assert(!store.TryImportFromFtcs1("NOT_FTCS1:payload", out _, out _), "非法 FTCS1 码应导入失败");
    }

    // ==================== 3. .ftcskill export + SkillPackageValidator round-trip + redaction & rights gates ====================

    private static void TestForgeSkillExporterRoundTripAndRedactionGates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ftc-forge-export-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var store = new ForgeProjectStore();
            var session = store.CreateDawnProject("dawn_export_demo");

            byte[] vrmaBytes = Encoding.UTF8.GetBytes("CLEAN-VRMA-ANIMATION-PAYLOAD-V1");
            byte[] vfxBytes = Encoding.UTF8.GetBytes("CLEAN-EFKEFC-EFFECT-PAYLOAD-V1");
            byte[] coverPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.UTF8.GetBytes("tEXtTitle\0DawnUltimateCover")];
            byte[] thumbPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.UTF8.GetBytes("tEXtTitle\0DawnThumb")];
            string vrmaOrigSha = Sha256(Encoding.UTF8.GetBytes("ORIGINAL-SOURCE-VRMA-001"));
            string vfxOrigSha = Sha256(Encoding.UTF8.GetBytes("ORIGINAL-SOURCE-EFK-001"));

            // Reference our custom bundled VRMA & VFX in the editable tracks
            Assert(session.Execute(new AddMotionClipCommand(
                new MotionTrackClip("dawn_custom_clip", 4_200_000, 5_200_000, "clips/dawn_custom.vrma", ContactMarker: "impact"))).Success,
                "应成功添加自定义动作引用");
            Assert(session.Execute(new AddVfxCueCommand(
                new VfxTrackCue("dawn_custom_vfx", 2_920_000, 3_300_000, "vfx/dawn_arc.efkefc", "blade.tip",
                    MarkerRef: "impact", FallbackAssetRef: "builtin:dawn_slash_atlas", MaxParticles: 900))).Success,
                "应成功添加自定义特效引用");
            var saved = session.Save("准备打包导出");

            var approvedRights = new AssetUsageRights(
                AllowLocalUse: true,
                AllowModification: true,
                AllowRecordedVideoOutput: true,
                AllowRawRedistribution: true,
                AllowCommercialUse: false);

            ForgePackageAssetInput[] validAssets =
            [
                new ForgePackageAssetInput(
                    AssetId: "clips/dawn_custom.vrma",
                    PackagePath: "clips/dawn_custom.vrma",
                    ContentBytes: vrmaBytes,
                    SourceOrigin: "creator-original-mocap",
                    SourceProof: "author-signed-record-2026-12-18",
                    LicenseSpdxOrId: "CC0-1.0",
                    LicenseStatus: AssetLicenseStatus.ApprovedForRedistribution,
                    AllowRedistribution: true,
                    UsageRights: approvedRights,
                    FormatCompatibilityStatus: AssetAuditStatus.Passed,
                    QualityAcceptanceStatus: AssetAuditStatus.Passed,
                    ProcessingRecord: new ForgeAssetProcessingRecord(
                        OriginalSha256: vrmaOrigSha,
                        ToolVersion: "forge-core-1.0",
                        Parameters: "resample=60fps;quat=shortest_arc",
                        DerivedVersion: "v1",
                        Reviewer: "qa-reviewer-a",
                        ReviewDate: "2026-12-18")),
                new ForgePackageAssetInput(
                    AssetId: "vfx/dawn_arc.efkefc",
                    PackagePath: "vfx/dawn_arc.efkefc",
                    ContentBytes: vfxBytes,
                    SourceOrigin: "creator-original-vfx",
                    SourceProof: "author-vfx-declaration-2026-12-18",
                    LicenseSpdxOrId: "MIT",
                    LicenseStatus: AssetLicenseStatus.ApprovedForRedistribution,
                    AllowRedistribution: true,
                    UsageRights: approvedRights,
                    FormatCompatibilityStatus: AssetAuditStatus.Passed,
                    QualityAcceptanceStatus: AssetAuditStatus.Passed,
                    ProcessingRecord: new ForgeAssetProcessingRecord(
                        OriginalSha256: vfxOrigSha,
                        ToolVersion: "effekseer-1.70e",
                        Parameters: "maxParticles=900;atlasFallback=true",
                        DerivedVersion: "v1-balanced",
                        Reviewer: "qa-reviewer-a",
                        ReviewDate: "2026-12-18"),
                    Anchor: "blade.tip",
                    FallbackAssetRef: "builtin:dawn_slash_atlas"),
                new ForgePackageAssetInput(
                    AssetId: "local:favorite_bgm",
                    PackagePath: null,
                    ContentBytes: null,
                    SourceOrigin: "local-collection-non-redistributable",
                    SourceProof: null,
                    LicenseSpdxOrId: null,
                    LicenseStatus: AssetLicenseStatus.LocalOnly,
                    AllowRedistribution: false,
                    UsageRights: new AssetUsageRights(AllowLocalUse: true, AllowRawRedistribution: false),
                    IsReferenceOnly: true,
                    ApprovedReplacementRef: "builtin:dawn_ambience")
            ];

            var canaryProfile = new ForgeRedactionCanaryProfile(
                CanaryAccountTokens: ["CANARY_ACCT_7741", "canary.acct@example.invalid"],
                CanaryUsernames: ["CanaryCreatorZ"],
                CanaryPaths: [@"C:\Users\CanaryCreatorZ", "/Users/CanaryCreatorZ"],
                IncludeLocalProfilePathCanary: true);

            var validReq = new ForgeExportRequest(
                Work: saved.Work,
                ProjectVersion: saved.Version,
                Assets: validAssets,
                CoverImage: new ForgeBinaryAttachment("cover.png", coverPng),
                ThumbnailImage: new ForgeBinaryAttachment("thumbnails/thumb.png", thumbPng),
                Metadata: new Dictionary<string, string>
                {
                    ["creatorHandle"] = "forge_author_demo",
                    ["notes"] = "三轨工坊导出验收样本"
                },
                ExportLogs: ["[INFO] forge export precheck started", "[INFO] deterministic zip packaging completed"],
                CanaryProfile: canaryProfile);

            string outFile = Path.Combine(tempDir, "dawn_export_demo.ftcskill");
            var exported = ForgeSkillExporter.ExportToFile(validReq, outFile);
            Assert(exported.Success && exported.PackageBytes is not null && exported.Ftcs2Code is not null,
                $"合法项目导出应成功，阻断理由：[{FormatBlocks(exported)}]");
            Assert(File.Exists(outFile) && exported.OutputFilePath == outFile, "导出的 .ftcskill 文件必须成功落盘");
            Assert(exported.ValidatorResult is { IsValid: true }, "导出结果必须携带通过的 SkillPackageValidator 结果");

            // Deterministic packaging: second export yields identical SHA-256
            var exported2 = ForgeSkillExporter.Export(validReq);
            Assert(exported2.Success && exported2.PackageSha256 == exported.PackageSha256,
                "两次相同输入导出的 .ftcskill SHA-256 必须确定性一致");

            // Independent full round-trip through SkillPackageValidator.ValidateFile
            var verifyOpts = new SkillPackageValidationOptions
            {
                ForbiddenCanaryTokens = canaryProfile.BuildEffectiveCanaryTokens()
            };
            var roundTrip = SkillPackageValidator.ValidateFile(outFile, verifyOpts, exported.PackageSha256);
            Assert(roundTrip.IsValid && roundTrip.Manifest is { DurationUs: 5_200_000L },
                $"独立 SkillPackageValidator.ValidateFile 往返必须通过：{string.Join("; ", roundTrip.Issues.Select(i => i.Message))}");

            // FTCS2 lightweight code round-trip
            Assert(exported.Ftcs2Code!.StartsWith("FTCS2:", StringComparison.Ordinal), "轻量码必须带 FTCS2: 前缀");
            Assert(FtcsUpgradeMapper.TryDecodeFtcs2(exported.Ftcs2Code, out var decodedV2, out var ftcs2Err) && decodedV2 is not null,
                $"FTCS2 轻量码往返解码失败：{ftcs2Err}");
            Assert(decodedV2!.DurationUs == 5_200_000L && decodedV2.Motion.Count == saved.Work.Motion.Count,
                "FTCS2 解码后内容与工坊项目不一致");

            // Inspect manifest.json inside ZIP for SHA-256, originalSha256, licenseStatus, allowRedistribution
            using (var zip = ZipFile.OpenRead(outFile))
            {
                var manifestEntry = zip.GetEntry("manifest.json");
                Assert(manifestEntry is not null, "ZIP 根目录缺少 manifest.json");
                Assert(zip.GetEntry("clips/dawn_custom.vrma") is not null, "ZIP 应包含已授权动作文件");
                Assert(zip.GetEntry("vfx/dawn_arc.efkefc") is not null, "ZIP 应包含已授权特效文件");
                Assert(zip.GetEntry("cover.png") is not null && zip.GetEntry("thumbnails/thumb.png") is not null, "ZIP 应包含封面与缩略图");

                using var sr = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
                using var mDoc = JsonDocument.Parse(sr.ReadToEnd());
                var assetsEl = mDoc.RootElement.GetProperty("assets");
                Assert(assetsEl.GetArrayLength() == 3, "manifest.assets 应完整登记 3 份素材权利审核记录");

                var firstAsset = assetsEl[0];
                Assert(firstAsset.GetProperty("sha256").GetString() == Sha256(vrmaBytes), "manifest.assets 必须记录实际打包 SHA-256");
                Assert(firstAsset.GetProperty("originalSha256").GetString() == vrmaOrigSha, "manifest.assets 必须记录原件哈希");
                Assert(firstAsset.GetProperty("licenseStatus").GetString() == "approvedForRedistribution", "必须记录 LicenseStatus");
                Assert(firstAsset.GetProperty("allowRedistribution").GetBoolean(), "完整授权素材应标记 allowRedistribution=true");

                var refOnlyAsset = assetsEl[2];
                Assert(refOnlyAsset.GetProperty("isReferenceOnly").GetBoolean(), "仅列依赖素材应标记 isReferenceOnly=true");
                Assert(!refOnlyAsset.GetProperty("allowRedistribution").GetBoolean(), "仅本地素材不得标记 allowRedistribution=true");
                Assert(refOnlyAsset.GetProperty("publishDecision").GetString() == "reference_only", "仅列依赖素材应标记 reference_only");
            }

            // ---- Negative security, rights, budget, and redaction reverse-check gates ----

            // 1) Unauthorized redistribution (PendingReview / AllowRedistribution=false)
            string blockedOutFile = Path.Combine(tempDir, "should_not_exist.ftcskill");
            var unapprovedAsset = validAssets[0] with { LicenseStatus = AssetLicenseStatus.PendingReview, AllowRedistribution = false };
            var unapprovedRes = ForgeSkillExporter.ExportToFile(validReq with { Assets = [unapprovedAsset, validAssets[1]] }, blockedOutFile);
            Assert(!unapprovedRes.Success && !File.Exists(blockedOutFile), "未授权随包分发素材必须阻断导出且不得写出文件");
            Assert(unapprovedRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.UnauthorizedRedistribution),
                $"应回报 UnauthorizedRedistribution，实际 [{FormatBlocks(unapprovedRes)}]");

            // 2) Missing license evidence while attempting AllowRedistribution=true -> blocked & forced false in audit record
            var missingProofAsset = validAssets[0] with { SourceProof = null, LicenseSpdxOrId = null, ProcessingRecord = null, AllowRedistribution = true };
            var missingProofRes = ForgeSkillExporter.Export(validReq with { Assets = [missingProofAsset, validAssets[1]] });
            Assert(!missingProofRes.Success, "缺授权依据与原件哈希必须阻断导出");
            Assert(missingProofRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.MissingLicenseEvidence),
                $"应回报 MissingLicenseEvidence，实际 [{FormatBlocks(missingProofRes)}]");
            Assert(missingProofRes.AuditedAssets.Count > 0 && !missingProofRes.AuditedAssets[0].AllowRedistribution,
                "缺授权依据时严禁将素材标记为可公开随包分发");

            // 3) Canary account token leaked in cover PNG metadata
            byte[] leakedCover = [0x89, 0x50, 0x4E, 0x47, .. Encoding.UTF8.GetBytes("tEXtAuthor\0canary_acct_7741")];
            var coverLeakRes = ForgeSkillExporter.Export(validReq with { CoverImage = new ForgeBinaryAttachment("cover.png", leakedCover) });
            Assert(!coverLeakRes.Success && coverLeakRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.SensitiveDataLeak),
                $"封面 PNG 含虚构账号标记必须被拦截，实际 [{FormatBlocks(coverLeakRes)}]");

            // 4) Canary username leaked in thumbnail PNG as UTF-16LE
            byte[] leakedThumb = [0x89, 0x50, 0x4E, 0x47, .. Encoding.Unicode.GetBytes("Creator:CanaryCreatorZ")];
            var thumbLeakRes = ForgeSkillExporter.Export(validReq with { ThumbnailImage = new ForgeBinaryAttachment("thumbnails/thumb.png", leakedThumb) });
            Assert(!thumbLeakRes.Success && thumbLeakRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.SensitiveDataLeak),
                $"缩略图含 UTF-16LE 虚构用户名必须被拦截，实际 [{FormatBlocks(thumbLeakRes)}]");

            // 5) Synthetic API key credential leaked in export log
            string syntheticSecretLog = "Uploading preview with header " + "sk-ant-" + "api03-" + "abcdef1234567890abcdef";
            var logLeakRes = ForgeSkillExporter.Export(validReq with { ExportLogs = [syntheticSecretLog] });
            Assert(!logLeakRes.Success && logLeakRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.SensitiveDataLeak),
                $"导出日志含凭据必须被拦截，实际 [{FormatBlocks(logLeakRes)}]");

            // 6) Local absolute path leaked in metadata
            var absPathMetaRes = ForgeSkillExporter.Export(validReq with
            {
                Metadata = new Dictionary<string, string> { ["sourceProject"] = @"C:\Users\CanaryCreatorZ\Projects\secret.blend" }
            });
            Assert(!absPathMetaRes.Success && absPathMetaRes.BlockingReasons.Any(r => r.Code is ForgeExportBlockCode.AbsolutePathDetected or ForgeExportBlockCode.SensitiveDataLeak),
                $"元数据含本机绝对路径必须被拦截，实际 [{FormatBlocks(absPathMetaRes)}]");

            // 7) Private file attachment (auth.json / logs/debug.txt)
            var privAttachRes = ForgeSkillExporter.Export(validReq with
            {
                ExtraAttachments = [new ForgeBinaryAttachment("auth.json", Encoding.UTF8.GetBytes("{\"tokens\":{}}"))]
            });
            Assert(!privAttachRes.Success && privAttachRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.ForbiddenPrivateFile),
                $"私密文件 auth.json 必须被拦截，实际 [{FormatBlocks(privAttachRes)}]");

            // 8) Over-budget VFX particles (> 3000) & unknown anchor
            var overBudgetWork = saved.Work with
            {
                Vfx = saved.Work.Vfx.Concat([new VfxTrackCue("vfx_over_budget", 1_000_000, 1_500_000, "builtin:feather_single", "blade.tip", MaxParticles: 9999)]).ToArray()
            };
            var overBudgetRes = ForgeSkillExporter.Export(validReq with { Work = overBudgetWork });
            Assert(!overBudgetRes.Success && overBudgetRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.BudgetExceeded),
                $"超粒子预算必须被拦截，实际 [{FormatBlocks(overBudgetRes)}]");

            var badAnchorWork = saved.Work with
            {
                Vfx = saved.Work.Vfx.Concat([new VfxTrackCue("vfx_bad_anchor", 1_000_000, 1_500_000, "builtin:feather_single", "unknown.socket", MaxParticles: 100)]).ToArray()
            };
            var badAnchorRes = ForgeSkillExporter.Export(validReq with { Work = badAnchorWork });
            Assert(!badAnchorRes.Success && badAnchorRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.TimelineInvalid),
                $"未知挂点必须被拦截，实际 [{FormatBlocks(badAnchorRes)}]");

            // 9) Missing referenced asset in track
            var missingAssetWork = saved.Work with
            {
                Motion = saved.Work.Motion.Concat([new MotionTrackClip("m_missing_ref", 0, 500_000, "clips/nonexistent.vrma")]).ToArray()
            };
            var missingAssetRes = ForgeSkillExporter.Export(validReq with { Work = missingAssetWork });
            Assert(!missingAssetRes.Success && missingAssetRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.MissingAssetReference),
                $"缺失素材引用必须被拦截并回报缺件，实际 [{FormatBlocks(missingAssetRes)}]");

            // 10) Incomplete format/quality audit & reference-only claiming AllowRedistribution without proof
            var pendingQualityAsset = validAssets[0] with { QualityAcceptanceStatus = AssetAuditStatus.Pending };
            var pendingQualityRes = ForgeSkillExporter.Export(validReq with { Assets = [pendingQualityAsset, validAssets[1]] });
            Assert(!pendingQualityRes.Success && pendingQualityRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.AuditIncomplete),
                $"画质验收待核素材必须暂缓随包发布，实际 [{FormatBlocks(pendingQualityRes)}]");

            var falseClaimRefOnly = validAssets[2] with { AllowRedistribution = true };
            var falseClaimRes = ForgeSkillExporter.Export(validReq with { Assets = [validAssets[0], validAssets[1], falseClaimRefOnly] });
            Assert(!falseClaimRes.Success && falseClaimRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.MissingLicenseEvidence),
                $"缺授权依据的仅依赖素材也不得标记为 AllowRedistribution=true，实际 [{FormatBlocks(falseClaimRes)}]");

            // 11) Canary token hidden inside bundled asset binary payload
            byte[] leakedVrma = Encoding.UTF8.GetBytes("VRMA-HDR-EXPORTED-BY-C:\\Users\\CanaryCreatorZ\\model.blend");
            var leakedAssetRes = ForgeSkillExporter.Export(validReq with { Assets = [validAssets[0] with { ContentBytes = leakedVrma }, validAssets[1]] });
            Assert(!leakedAssetRes.Success && leakedAssetRes.BlockingReasons.Any(r => r.Code == ForgeExportBlockCode.SensitiveDataLeak),
                $"素材二进制内含本机路径/金丝雀必须被脱敏反查拦截，实际 [{FormatBlocks(leakedAssetRes)}]");
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    // ==================== 4. ComfyUI Headless DAG Client (T-15) + Dynamic Loopback HttpListener Mock ====================

    private static void TestComfyUiDagClientPoliciesPatchingAndMockHttpListener()
    {
        // A. Default disabled -> zero network activity + graceful manual import fallback
        using (var defaultClient = new ComfyUiDagClient())
        {
            Assert(!defaultClient.Options.Enabled, "ComfyUI 客户端必须默认关闭");
            var rSubmit = defaultClient.SubmitWorkflowAsync("""{"1":{"class_type":"Trellis2ImageTo3D","inputs":{}}}""").GetAwaiter().GetResult();
            var rQueue = defaultClient.GetQueueStatusAsync().GetAwaiter().GetResult();
            var rHist = defaultClient.GetPromptHistoryAsync("p1").GetAwaiter().GetResult();
            var rInt = defaultClient.InterruptAsync().GetAwaiter().GetResult();

            Assert(!rSubmit.Success && rSubmit.FailureKind == ComfyUiFailureKind.ClientDisabled && rSubmit.Fallback is { ManualImportAvailable: true },
                "默认关闭状态下 Submit 应拒绝并回报手工导入降级");
            Assert(!rQueue.Success && rQueue.FailureKind == ComfyUiFailureKind.ClientDisabled, "默认关闭状态下 Queue 应拒绝");
            Assert(!rHist.Success && rHist.FailureKind == ComfyUiFailureKind.ClientDisabled, "默认关闭状态下 History 应拒绝");
            Assert(!rInt.Success && rInt.FailureKind == ComfyUiFailureKind.ClientDisabled, "默认关闭状态下 Interrupt 应拒绝");
            Assert(defaultClient.TotalHttpRequestsSent == 0, $"默认关闭状态严禁发起任何 HTTP 请求，实际 {defaultClient.TotalHttpRequestsSent}");
        }

        // B. Loopback-only guard vs explicit allowRemoteEndpoint: true
        using (var remoteBlocked = new ComfyUiDagClient(new ComfyUiClientOptions(Enabled: true, EndpointUrl: "http://192.168.50.10:8188", AllowRemoteEndpoint: false)))
        {
            var res = remoteBlocked.GetQueueStatusAsync().GetAwaiter().GetResult();
            Assert(!res.Success && res.FailureKind == ComfyUiFailureKind.RemoteEndpointNotAuthorized && res.Fallback is { ManualImportAvailable: true },
                "未授权远端地址必须被拦截并提示手工导入降级");
            Assert(remoteBlocked.TotalHttpRequestsSent == 0, "未授权远端地址不得发起任何网络请求");
        }

        Assert(ComfyUiDagClient.ValidateEndpoint(
            new ComfyUiClientOptions(Enabled: true, EndpointUrl: "https://comfy.remote.example:8443", AllowRemoteEndpoint: true),
            out var remoteUri, out var remoteIsLoopback, out _, out _) && remoteUri is not null && !remoteIsLoopback,
            "显式 allowRemoteEndpoint: true 时应放行合法远端地址");
        Assert(ComfyUiDagClient.ValidateEndpoint(
            new ComfyUiClientOptions(Enabled: true, EndpointUrl: "http://localhost:8188"),
            out _, out var localIsLoopback, out _, out _) && localIsLoopback,
            "localhost 应被识别为合法回环地址");
        Assert(!ComfyUiDagClient.ValidateEndpoint(
            new ComfyUiClientOptions(Enabled: true, EndpointUrl: "http://user:pass@127.0.0.1:8188"),
            out _, out _, out var credFail, out _) && credFail == ComfyUiFailureKind.InvalidEndpoint,
            "URL 内嵌凭据必须被拒绝");
        Assert(!ComfyUiDagClient.ValidateEndpoint(
            new ComfyUiClientOptions(Enabled: true, EndpointUrl: "http://0.0.0.0:8188", AllowRemoteEndpoint: false),
            out _, out _, out var anyAddrFail, out _) && anyAddrFail == ComfyUiFailureKind.RemoteEndpointNotAuthorized,
            "0.0.0.0 不是回环地址，默认必须拒绝");

        // C. Workflow JSON parameter injection helpers for TRELLIS.2, UniRig, and HY-Motion
        string trellisWorkflow = """
        {
          "1": { "class_type": "LoadImage", "inputs": { "image": "old.png" } },
          "2": { "class_type": "Trellis2ImageTo3D", "inputs": { "image": ["1", 0], "seed": 1, "ss_sampling_steps": 12, "ss_guidance_strength": 5.0, "texture_size": 512, "simplify": 0.90 } }
        }
        """;
        var trellisPatched = ComfyUiWorkflowPatcher.InjectTrellis2Parameters(trellisWorkflow, new Trellis2WorkflowParameters(
            InputImage: "dawn_wings_ref.png",
            Seed: 20261218,
            SparseStructureSteps: 24,
            GuidanceStrength: 7.5,
            TextureSize: 1024,
            MeshSimplifyRatio: 0.95));
        Assert(trellisPatched.Success && trellisPatched.PatchedWorkflowJson is not null, $"TRELLIS.2 参数注入失败：{trellisPatched.Error}");
        var trellisDoc = JsonNode.Parse(trellisPatched.PatchedWorkflowJson!)!.AsObject();
        Assert(trellisDoc["1"]!["inputs"]!["image"]!.GetValue<string>() == "dawn_wings_ref.png", "TRELLIS.2 应沿连线替换上游 LoadImage.inputs.image");
        Assert(trellisDoc["2"]!["inputs"]!["image"] is JsonArray, "TRELLIS.2 DAG 连线本身不得被破坏");
        Assert(trellisDoc["2"]!["inputs"]!["seed"]!.GetValue<long>() == 20261218, "TRELLIS.2 seed 注入不匹配");
        Assert(trellisDoc["2"]!["inputs"]!["ss_sampling_steps"]!.GetValue<int>() == 24, "TRELLIS.2 steps 注入不匹配");
        Assert(trellisDoc["2"]!["inputs"]!["texture_size"]!.GetValue<int>() == 1024, "TRELLIS.2 texture_size 注入不匹配");

        string uniRigWorkflow = """
        {
          "10": { "class_type": "UniRigAutoRig", "inputs": { "mesh": "raw.glb", "skeleton_preset": "generic", "include_secondary_bones": false, "max_influences": 2, "output_format": "glb" } }
        }
        """;
        var uniRigPatched = ComfyUiWorkflowPatcher.InjectUniRigParameters(uniRigWorkflow, new UniRigWorkflowParameters(
            InputMesh: "dawn_blade.glb",
            SkeletonPreset: "vrm_humanoid_anime",
            IncludeSecondaryBones: true,
            MaxBoneInfluences: 4,
            OutputFormat: "vrm"));
        Assert(uniRigPatched.Success && uniRigPatched.PatchedWorkflowJson is not null, $"UniRig 参数注入失败：{uniRigPatched.Error}");
        var uniRigDoc = JsonNode.Parse(uniRigPatched.PatchedWorkflowJson!)!.AsObject();
        Assert(uniRigDoc["10"]!["inputs"]!["skeleton_preset"]!.GetValue<string>() == "vrm_humanoid_anime"
            && uniRigDoc["10"]!["inputs"]!["include_secondary_bones"]!.GetValue<bool>()
            && uniRigDoc["10"]!["inputs"]!["max_influences"]!.GetValue<int>() == 4
            && uniRigDoc["10"]!["inputs"]!["output_format"]!.GetValue<string>() == "vrm",
            "UniRig 标准参数注入不匹配");

        string hyMotionWorkflow = """
        {
          "20": { "class_type": "HYMotionTextToMotion", "inputs": { "prompt": "walk", "duration_sec": 2.0, "fps": 30, "seed": 1, "guidance_scale": 3.0, "skeleton_format": "smpl_h" } }
        }
        """;
        var hyPatched = ComfyUiWorkflowPatcher.InjectHyMotionParameters(hyMotionWorkflow, new HyMotionWorkflowParameters(
            MotionPrompt: "white feather transforms into katana slash",
            DurationSec: 5.2,
            Fps: 60,
            Seed: 4242,
            GuidanceScale: 6.0,
            SkeletonFormat: "vrma"));
        Assert(hyPatched.Success && hyPatched.PatchedWorkflowJson is not null, $"HY-Motion 参数注入失败：{hyPatched.Error}");
        var hyDoc = JsonNode.Parse(hyPatched.PatchedWorkflowJson!)!.AsObject();
        Assert(hyDoc["20"]!["inputs"]!["prompt"]!.GetValue<string>() == "white feather transforms into katana slash"
            && Math.Abs(hyDoc["20"]!["inputs"]!["duration_sec"]!.GetValue<double>() - 5.2) < 1e-6
            && hyDoc["20"]!["inputs"]!["fps"]!.GetValue<int>() == 60
            && hyDoc["20"]!["inputs"]!["skeleton_format"]!.GetValue<string>() == "vrma",
            "HY-Motion 标准参数注入不匹配");

        // Missing required target node must fail explicitly
        var missingPatch = ComfyUiWorkflowPatcher.InjectUniRigParameters(hyMotionWorkflow, new UniRigWorkflowParameters(SkeletonPreset: "vrm"));
        Assert(!missingPatch.Success && missingPatch.MissingTargets.Count > 0, "未匹配必需节点时参数注入应失败");

        // D. Live dynamic free loopback port HttpListener Mock ComfyUI: submit / queue / history / interrupt
        string closedEndpointUrl;
        using (var mockServer = new MockComfyUiServer())
        {
            closedEndpointUrl = mockServer.BaseUrl;
            using var client = new ComfyUiDagClient(new ComfyUiClientOptions(
                Enabled: true,
                EndpointUrl: mockServer.BaseUrl,
                AllowRemoteEndpoint: false,
                RequestTimeout: TimeSpan.FromSeconds(5),
                ClientId: "forge-test-suite"));

            // 1. Submit patched HY-Motion workflow via POST /prompt
            var sub1 = client.SubmitWorkflowAsync(hyPatched.PatchedWorkflowJson!).GetAwaiter().GetResult();
            Assert(sub1.Success && sub1.PromptId == "prompt-forge-1" && sub1.QueueNumber == 1,
                $"POST /prompt 提交失败：{sub1.Message}");
            Assert(mockServer.LastSubmittedPromptText == "white feather transforms into katana slash",
                $"Mock ComfyUI 应收到注入后的 HY-Motion prompt，实际：{mockServer.LastSubmittedPromptText}");

            // 2. Query GET /queue & combined execution status while running
            var queue1 = client.GetQueueStatusAsync().GetAwaiter().GetResult();
            Assert(queue1.Success && queue1.IsPromptRunning("prompt-forge-1") && queue1.Pending.Count == 0,
                "运行期间 GET /queue 应返回任务处于 queue_running");

            var pollRunning = client.QueryExecutionStatusAsync("prompt-forge-1").GetAwaiter().GetResult();
            Assert(pollRunning.Success && pollRunning.ExecutionState == ComfyUiPromptExecutionState.Running,
                $"运行期间组合查询应为 Running，实际 {pollRunning.ExecutionState}");

            // 3. Complete job on mock server -> GET /history/{promptId} returns Completed + artifacts
            mockServer.CompletePrompt("prompt-forge-1", "dawn_slash.vrma", "forge_motions");
            var hist1 = client.GetPromptHistoryAsync("prompt-forge-1").GetAwaiter().GetResult();
            Assert(hist1.Success && hist1.FoundInHistory && hist1.Completed && hist1.ExecutionState == ComfyUiPromptExecutionState.Completed,
                $"完成后 GET /history 应为 Completed，实际 {hist1.ExecutionState}");
            Assert(hist1.Outputs.Count == 1
                && hist1.Outputs[0].FileName == "dawn_slash.vrma"
                && hist1.Outputs[0].Subfolder == "forge_motions",
                "历史输出产物解析不匹配");

            // 4. Submit 2nd job & cancel explicitly via POST /interrupt
            var sub2 = client.SubmitWorkflowAsync(trellisPatched.PatchedWorkflowJson!).GetAwaiter().GetResult();
            Assert(sub2.Success && sub2.PromptId == "prompt-forge-2", $"第二次提交失败：{sub2.Message}");

            var interruptRes = client.InterruptAsync("prompt-forge-2").GetAwaiter().GetResult();
            Assert(interruptRes.Success && interruptRes.Interrupted && mockServer.InterruptCallCount == 1,
                $"POST /interrupt 取消失败：{interruptRes.Message}");

            var hist2 = client.GetPromptHistoryAsync("prompt-forge-2").GetAwaiter().GetResult();
            Assert(hist2.Success && hist2.ExecutionState == ComfyUiPromptExecutionState.Interrupted,
                $"中断后历史状态应为 Interrupted，实际 {hist2.ExecutionState}");
        }

        // E. Unreachable ComfyUI server (closed loopback port) -> graceful manual-import fallback, zero unhandled crash
        using (var unreachableClient = new ComfyUiDagClient(new ComfyUiClientOptions(
            Enabled: true,
            EndpointUrl: closedEndpointUrl,
            AllowRemoteEndpoint: false,
            RequestTimeout: TimeSpan.FromSeconds(2))))
        {
            var failSubmit = unreachableClient.SubmitWorkflowAsync(hyPatched.PatchedWorkflowJson!).GetAwaiter().GetResult();
            Assert(!failSubmit.Success
                && failSubmit.FailureKind is ComfyUiFailureKind.EndpointUnreachable or ComfyUiFailureKind.Timeout
                && failSubmit.Fallback is { ManualImportAvailable: true }
                && failSubmit.Fallback.SupportedManualExtensions.Contains(".vrma"),
                $"不可达 ComfyUI 应优雅降级为手工导入回报，实际 FailureKind={failSubmit.FailureKind}, Message={failSubmit.Message}");

            var failQueue = unreachableClient.GetQueueStatusAsync().GetAwaiter().GetResult();
            Assert(!failQueue.Success
                && failQueue.FailureKind is ComfyUiFailureKind.EndpointUnreachable or ComfyUiFailureKind.Timeout
                && failQueue.Fallback is { ManualImportAvailable: true },
                $"不可达 ComfyUI 查询队列应优雅降级，实际 FailureKind={failQueue.FailureKind}");
        }
    }

    // ==================== Helpers & Mock ComfyUI HttpListener ====================

    private sealed class MockComfyUiServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private readonly object _sync = new();
        private readonly List<(int Num, string PromptId)> _running = new();
        private readonly Dictionary<string, string> _historyJson = new(StringComparer.Ordinal);
        private int _nextSeq;

        public string BaseUrl { get; }
        public string? LastSubmittedPromptText { get; private set; }
        public int InterruptCallCount { get; private set; }

        public MockComfyUiServer()
        {
            (_listener, int port) = StartLoopbackHttpListener();
            BaseUrl = $"http://127.0.0.1:{port}";
            _loopTask = Task.Run(ServeLoopAsync);
        }

        public void CompletePrompt(string promptId, string outputFileName, string subfolder)
        {
            lock (_sync)
            {
                _running.RemoveAll(r => string.Equals(r.PromptId, promptId, StringComparison.Ordinal));
                _historyJson[promptId] = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    [promptId] = new
                    {
                        status = new { status_str = "success", completed = true, messages = new object[] { new object[] { "execution_success", new { prompt_id = promptId } } } },
                        outputs = new Dictionary<string, object>
                        {
                            ["20"] = new
                            {
                                motions = new[] { new { filename = outputFileName, subfolder, type = "output" } }
                            }
                        }
                    }
                });
            }
        }

        private async Task ServeLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                try
                {
                    await HandleRequestAsync(ctx).ConfigureAwait(false);
                }
                catch
                {
                    try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            string method = ctx.Request.HttpMethod;
            string path = ctx.Request.Url?.AbsolutePath ?? "/";

            if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/prompt", StringComparison.Ordinal))
            {
                using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = await sr.ReadToEndAsync().ConfigureAwait(false);
                var doc = JsonNode.Parse(body)?.AsObject();
                var promptNode = doc?["prompt"]?.AsObject();
                if (promptNode is not null && promptNode["20"] is JsonObject hyNode)
                    LastSubmittedPromptText = hyNode["inputs"]?["prompt"]?.GetValue<string>();

                int seq;
                string pid;
                lock (_sync)
                {
                    seq = ++_nextSeq;
                    pid = $"prompt-forge-{seq}";
                    _running.Add((seq, pid));
                }

                string respJson = JsonSerializer.Serialize(new { prompt_id = pid, number = seq, node_errors = new { } });
                await WriteJsonAsync(ctx.Response, 200, respJson).ConfigureAwait(false);
                return;
            }

            if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) && path.Equals("/queue", StringComparison.Ordinal))
            {
                object[] runningArr;
                lock (_sync)
                    runningArr = _running.Select(r => (object)new object[] { r.Num, r.PromptId }).ToArray();

                string respJson = JsonSerializer.Serialize(new { queue_running = runningArr, queue_pending = Array.Empty<object>() });
                await WriteJsonAsync(ctx.Response, 200, respJson).ConfigureAwait(false);
                return;
            }

            if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) && path.StartsWith("/history/", StringComparison.Ordinal))
            {
                string pid = Uri.UnescapeDataString(path["/history/".Length..]);
                string respJson;
                lock (_sync)
                    respJson = _historyJson.TryGetValue(pid, out var h) ? h : "{}";

                await WriteJsonAsync(ctx.Response, 200, respJson).ConfigureAwait(false);
                return;
            }

            if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/interrupt", StringComparison.Ordinal))
            {
                using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = await sr.ReadToEndAsync().ConfigureAwait(false);
                string? targetPid = null;
                if (!string.IsNullOrWhiteSpace(body))
                {
                    var obj = JsonNode.Parse(body)?.AsObject();
                    targetPid = obj?["prompt_id"]?.GetValue<string>();
                }

                lock (_sync)
                {
                    InterruptCallCount++;
                    var affected = string.IsNullOrWhiteSpace(targetPid)
                        ? _running.Select(r => r.PromptId).ToArray()
                        : _running.Where(r => string.Equals(r.PromptId, targetPid, StringComparison.Ordinal)).Select(r => r.PromptId).ToArray();
                    _running.RemoveAll(r => affected.Contains(r.PromptId, StringComparer.Ordinal));
                    foreach (var pid in affected)
                    {
                        _historyJson[pid] = JsonSerializer.Serialize(new Dictionary<string, object>
                        {
                            [pid] = new
                            {
                                status = new { status_str = "interrupted", completed = false, messages = new object[] { new object[] { "execution_interrupted", new { prompt_id = pid } } } },
                                outputs = new { }
                            }
                        });
                    }
                }

                await WriteJsonAsync(ctx.Response, 200, "{}").ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(ctx.Response, 404, """{"error":"not_found"}""").ConfigureAwait(false);
        }

        private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.ContentLength64 = bytes.Length;
            await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            resp.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            try { _loopTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    private static (HttpListener Listener, int Port) StartLoopbackHttpListener()
    {
        Exception? lastErr = null;
        for (int i = 0; i < 8; i++)
        {
            int port;
            using (var tcp = new TcpListener(IPAddress.Loopback, 0))
            {
                tcp.Start();
                port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            }

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (Exception ex)
            {
                lastErr = ex;
                try { listener.Close(); } catch { }
            }
        }
        throw new InvalidOperationException($"无法绑定动态空闲回环端口：{lastErr?.Message}");
    }

    private static string Sha256(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string FormatBlocks(ForgeExportResult res) =>
        string.Join("; ", res.BlockingReasons.Select(r => $"{r.Code}@{r.Target}:{r.Message}"));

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
        if (!condition) throw new InvalidOperationException(message);
    }
}
