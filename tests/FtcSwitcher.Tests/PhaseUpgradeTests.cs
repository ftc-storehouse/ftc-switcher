using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text.Json;

namespace FtcSwitcher.Tests;

internal static class PhaseUpgradeTests
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    public static int RunCleanIdleMemoryBenchmarkSubprocess()
    {
        // Simulates real FTC Switcher background idle state: 1 active 3D NakedEyeHalo3D desktop orb rendered + caches trimmed.
        var gojo = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0]);
        gojo.Portrait3DStyle = AvatarPortrait3DStyle.NakedEyeHalo3D;
        AnimePortraitLibrary.SetActiveBackgroundPortrait(gojo.PortraitId);

        using (var bmp = new Bitmap(92, 96, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(bmp))
        {
            for (var i = 0; i < 6; i++)
            {
                g.Clear(Color.Transparent);
                AvatarRenderer.PaintAvatarOrb(
                    g, new RectangleF(14f, 16f, 62f, 62f), gojo, 86, "86%",
                    SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream,
                    healthy: true, busy: false, hovered: false, dpi: 96,
                    showOuterRing: true, tiltX: 0.1f, tiltY: -0.05f, animTimeSec: 0.5f);
            }
        }

        AnimePortraitLibrary.TrimToActivePortraitOnly(gojo.PortraitId);
        AnimePortrait3DEngine.TrimToActiveOnly(gojo.PortraitId);
        UiPaintCache.TrimTransientResources();
        ProcessMemoryTrimmer.TrimIdleMemory(force: true);
        Thread.Sleep(80);

        using var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine($"IDLE_WS_MB={wsMb.ToString("F2", CultureInfo.InvariantCulture)}");
        return wsMb < 10.0 ? 0 : 2;
    }

    public static void RunPhase1NakedEyeHalo300FpsAndMemoryTest()
    {
        // 1. Verify NakedEyeHalo3D + all 4 classic 3D styles render cleanly on both cutout (Gojo) & scenic (Tanjiro)
        var gojoEntry = AnimePortraitLibrary.BuiltinEntries.First(e => e.Id == "gojo");
        var tanjiroEntry = AnimePortraitLibrary.BuiltinEntries.First(e => e.Id == "tanjiro");

        var gojo = AnimePortraitLibrary.CreateRecipeFromBuiltin(gojoEntry);
        var tanjiro = AnimePortraitLibrary.CreateRecipeFromBuiltin(tanjiroEntry);
        Assert(gojo.Portrait3DStyle == AvatarPortrait3DStyle.NakedEyeHalo3D, "新角色默认应启用裸眼3D功德神环模式");

        // Verify FTC1 Look Code backwards-compatible round-trip with NakedEyeHalo3D + theme bundling
        gojo.BundledThemePreset = "cloud_cream";
        gojo.BundledCustomAccentHex = "#0EA5E9";
        gojo.BundledCornerStyle = UiCornerStyle.CuteRound;
        var code = AvatarCodeCodec.Encode(gojo);
        Assert(code.StartsWith("FTC1:", StringComparison.Ordinal), "样子码应保持 FTC1: 前缀兼容");
        Assert(AvatarCodeCodec.TryDecode(code, out var decoded, out var err) && decoded is not null, $"样子码解码失败：{err}");
        Assert(decoded!.Portrait3DStyle == AvatarPortrait3DStyle.NakedEyeHalo3D, "解码后应保留 NakedEyeHalo3D");
        Assert(decoded.BundledThemePreset == "cloud_cream", "解码后应保留主题绑定");

        // Verify all 5 styles render non-blank pixels
        var allStyles = Enum.GetValues<AvatarPortrait3DStyle>();
        Assert(allStyles.Length == 5, $"应保留原有 4 种 + 新增 1 种共 5 种 3D 模式，实际 {allStyles.Length}");
        using (var testBmp = new Bitmap(160, 160, PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(testBmp))
        {
            foreach (var st in allStyles)
            {
                var r = gojo.Clone();
                r.Portrait3DStyle = st;
                g.Clear(Color.Transparent);
                AvatarRenderer.PaintAvatarOrb(
                    g, new RectangleF(16f, 16f, 128f, 128f), r, 86, "86%",
                    SwitcherPalette.CloudCream.AccentAntigravity, SwitcherPalette.CloudCream,
                    healthy: true, busy: false, hovered: true, dpi: 96,
                    tiltX: 0.25f, tiltY: -0.15f, animTimeSec: 1.2f);
                var nonTransparent = CountNonTransparentPixels(testBmp);
                Assert(nonTransparent > 3500, $"3D 模式 {st} 应有效绘制像素，实际非透明像素 {nonTransparent}");
            }
        }

        // 2. Verify Adaptive Display Refresh Rate detection
        Assert(UiMotionClock.DetectedDisplayRefreshHz >= 60, $"显示器刷新率检测异常：{UiMotionClock.DetectedDisplayRefreshHz}Hz");

        // 3. Hard 300 FPS (<= 3.3ms/frame) Release Rendering Benchmark
        double MeasureAvgMs(AvatarRecipe r, int canvasW, int canvasH, RectangleF orbRect, int frames = 120)
        {
            using var bmp = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            for (var w = 0; w < 12; w++)
            {
                g.Clear(Color.Transparent);
                AvatarRenderer.PaintAvatarOrb(g, orbRect, r, 84, "84%",
                    SwitcherPalette.ObsidianAurora.AccentAntigravity, SwitcherPalette.ObsidianAurora,
                    healthy: true, busy: false, hovered: true, dpi: 96,
                    tiltX: MathF.Sin(w * 0.2f) * 0.35f, tiltY: MathF.Cos(w * 0.2f) * 0.25f, animTimeSec: w * 0.016f);
            }
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < frames; i++)
            {
                g.Clear(Color.Transparent);
                AvatarRenderer.PaintAvatarOrb(g, orbRect, r, 84, "84%",
                    SwitcherPalette.ObsidianAurora.AccentAntigravity, SwitcherPalette.ObsidianAurora,
                    healthy: true, busy: false, hovered: true, dpi: 96,
                    tiltX: MathF.Sin(i * 0.1f) * 0.45f, tiltY: MathF.Cos(i * 0.1f) * 0.30f, animTimeSec: i * 0.016f);
            }
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds / frames;
        }

        var gojoOrbMs = MeasureAvgMs(gojo, 92, 96, new RectangleF(14f, 16f, 62f, 62f));
        var tanjiroOrbMs = MeasureAvgMs(tanjiro, 92, 96, new RectangleF(14f, 16f, 62f, 62f));
        var studioStageMs = MeasureAvgMs(gojo, 180, 180, new RectangleF(26f, 28f, 128f, 128f));

        Console.Write($" [Orb62:{gojoOrbMs:F2}ms/{1000.0 / gojoOrbMs:F0}FPS, Scenic62:{tanjiroOrbMs:F2}ms/{1000.0 / tanjiroOrbMs:F0}FPS, Studio128:{studioStageMs:F2}ms/{1000.0 / studioStageMs:F0}FPS");

#if !DEBUG
        Assert(gojoOrbMs <= 3.3, $"桌面悬浮球单帧耗时超标：{gojoOrbMs:F2}ms > 3.3ms (要求 >= 300 FPS)");
        Assert(tanjiroOrbMs <= 3.3, $"带背景角色桌面悬浮球单帧耗时超标：{tanjiroOrbMs:F2}ms > 3.3ms (要求 >= 300 FPS)");
        Assert(studioStageMs <= 3.3, $"样式工坊大预览单帧耗时超标：{studioStageMs:F2}ms > 3.3ms (要求 >= 300 FPS)");
#endif

        // 4. Clean subprocess < 10 MB background idle working set hard assertion!
        var exePath = Process.GetCurrentProcess().MainModule?.FileName;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath) && exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--bench-idle-ram",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var sub = Process.Start(psi)!;
            var outTxt = sub.StandardOutput.ReadToEnd().Trim();
            sub.WaitForExit(15000);
            var parsedMb = 999.0;
            foreach (var line in outTxt.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Trim().StartsWith("IDLE_WS_MB=", StringComparison.Ordinal))
                    double.TryParse(line.Trim()["IDLE_WS_MB=".Length..], CultureInfo.InvariantCulture, out parsedMb);
            }
            Console.Write($", IdleRAM:{parsedMb:F2}MB]");
            Assert(sub.ExitCode == 0 && parsedMb < 10.0, $"后台待机工作集超标：{parsedMb:F2} MB >= 10.0 MB (raw: {outTxt})");
        }
        else
        {
            Console.Write("]");
        }
    }

    public static void RunPhase2CompanionStateMachineAndRadialWheelTest()
    {
        // 1. CompanionStateEngine state machine transitions
        var engine = new CompanionStateEngine();
        var t0 = new DateTime(2026, 12, 17, 14, 0, 0, DateTimeKind.Utc);
        var localDay = new DateTime(2026, 12, 17, 14, 0, 0, DateTimeKind.Local);
        var accent = Color.FromArgb(14, 165, 233);

        // Start AI thinking
        var n0 = engine.EvaluateTick(true, false, false, 80, true, false, "builtin:gojo", "五条悟", accent, t0, localDay);
        Assert(n0 is null && engine.CurrentState == CompanionLiveState.AiThinking, "检测到 Codex 活跃应切入 AiThinking");

        // Keep running for 8 seconds
        var n1 = engine.EvaluateTick(true, false, false, 80, true, false, "builtin:gojo", "五条悟", accent, t0.AddSeconds(8), localDay.AddSeconds(8));
        Assert(n1 is null && engine.CurrentState == CompanionLiveState.AiThinking, "持续运行中应维持 AiThinking");

        // Stop & wait 4 seconds -> silence must return quietly to Idle (never fabricate TaskCompleted)
        var n2 = engine.EvaluateTick(false, false, false, 80, true, false, "builtin:gojo", "五条悟", accent, t0.AddSeconds(12.2), localDay.AddSeconds(12.2));
        Assert(n2 is null, "静默超时不得误报任务完成气泡");
        Assert(engine.CurrentState == CompanionLiveState.Idle, "静默超时后状态应回到 Idle");

        // Explicit Succeeded snapshot -> triggers TaskCompleted celebration bubble!
        var explicitDone = new CompanionAggregatedSnapshot(
            EffectiveStatus: CompanionTaskStatus.Succeeded,
            PrimaryTool: "codex",
            PrimarySessionId: "s-explicit",
            PrimaryWorkspaceAlias: "ws",
            PrimarySummary: "done",
            PendingApprovalCount: 0,
            ActiveSessionCount: 0,
            HasExplicitNewCompletion: true,
            CompletedSessionId: "s-explicit");
        var n2Explicit = engine.EvaluateSnapshot(in explicitDone, 80, true, false, "builtin:gojo", "五条悟", accent, t0.AddSeconds(13), localDay.AddSeconds(13));
        Assert(n2Explicit.HasValue && n2Explicit.Value.State == CompanionLiveState.TaskCompleted && n2Explicit.Value.Text.Contains("完成"),
            "显式 Succeeded 事件应弹出任务完成气泡");
        Assert(engine.CurrentState == CompanionLiveState.Idle, "任务完成通知后状态应回到 Idle");

        // Awaiting approval trigger
        var n3 = engine.EvaluateTick(false, false, true, 80, true, false, "builtin:gojo", "五条悟", accent, t0.AddSeconds(20), localDay.AddSeconds(20));
        Assert(n3.HasValue && n3.Value.State == CompanionLiveState.AwaitingApproval && n3.Value.Text.Contains("确认"), "等待确认状态应弹出确认气泡");

        // Quota critical alert
        var n4 = engine.EvaluateTick(false, false, false, 8, true, false, "builtin:gojo", "五条悟", accent, t0.AddSeconds(30), localDay.AddSeconds(30));
        Assert(n4.HasValue && n4.Value.State == CompanionLiveState.QuotaCritical && n4.Value.Text.Contains("8%"), "低额度 <= 10% 应触发低额警告气泡");

        // Failover alert factory
        var failNotif = CompanionStateEngine.CreateFailoverNotification("backup-pro@example.com", switched: true);
        Assert(failNotif.State == CompanionLiveState.FailoverAlert && failNotif.FlashHalo && failNotif.Text.Contains("自动续命"), "自动切号续命通知应带光环瞬闪");

        // Character-authentic care lines + late night switch
        var gojoLate = CompanionStateEngine.PickCharacterCareLine("builtin:gojo", "五条悟", lateNight: true);
        var frierenDay = CompanionStateEngine.PickCharacterCareLine("builtin:frieren", "芙莉莲", lateNight: false);
        var anyaDay = CompanionStateEngine.PickCharacterCareLine("builtin:anya", "阿尼亚", lateNight: false);
        Assert(gojoLate.Contains("无下限"), $"五条悟深夜台词异常：{gojoLate}");
        Assert(frierenDay.Length > 6 && anyaDay.Contains("花生"), $"角色台词匹配异常：{frierenDay} / {anyaDay}");

        // Care lines respect explicit toggle (off -> no care line even at 23:30)
        var engineNoCare = new CompanionStateEngine();
        var lateLocal = new DateTime(2026, 12, 17, 23, 30, 0, DateTimeKind.Local);
        var suppressed = engineNoCare.EvaluateTick(false, false, false, 90, true, careLinesEnabled: false, "builtin:gojo", "五条悟", accent, t0, lateLocal);
        Assert(suppressed is null, "关闭角色性格关怀台词开关后不应触发关怀台词");
        var enabledCare = engineNoCare.EvaluateTick(false, false, false, 90, true, careLinesEnabled: true, "builtin:gojo", "五条悟", accent, t0.AddSeconds(5), lateLocal.AddSeconds(5));
        Assert(enabledCare.HasValue && enabledCare.Value.Text.Contains("无下限"), "开启关怀台词且深夜应触发角色专属关怀台词");

        // 2. OrbRadialWheelForm 6-sector hit testing & canvas rendering
        Assert(OrbRadialWheelForm.DefaultSectors.Length == 6, "轮盘应包含 6 个核心功能扇区");
        Assert(OrbRadialWheelForm.DefaultSectors.Select(s => s.Action).Distinct().Count() == 6, "轮盘 6 个扇区动作应互不重复");
        Assert(OrbRadialWheelForm.HitTestSectorIndex(0f, 0f, 34f) == -1, "中心死区应取消选择 (-1)");
        Assert(OrbRadialWheelForm.HitTestSectorIndex(12f, -15f, 34f) == -1, "中心死区内部应返回 -1");

        var hitSectors = new HashSet<int>();
        for (int i = 0; i < 6; i++)
        {
            float angleRad = (-90f + i * 60f) * (MathF.PI / 180f);
            int idx = OrbRadialWheelForm.HitTestSectorIndex(MathF.Cos(angleRad) * 90f, MathF.Sin(angleRad) * 90f, 34f);
            Assert(idx == i, $"角度 {-90 + i * 60}° 应命中扇区 {i}，实际 {idx}");
            hitSectors.Add(idx);
        }
        Assert(hitSectors.Count == 6, "6 个方向应均匀命中全部 6 个扇区");

        using var wheel = new OrbRadialWheelForm(SwitcherPalette.ObsidianAurora, new Point(500, 500), _ => { }, holdToReleaseMode: false);
        using var wheelBmp = new Bitmap(288, 288, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(wheelBmp))
        {
            g.Clear(Color.Transparent);
            wheel.PaintWheelCanvas(g, 288, 288, 96, forceActiveSector: 1, forceOpenT: 1f);
        }
        Assert(CountNonTransparentPixels(wheelBmp) > 20000, "6 扇区毛玻璃轮盘渲染应有完整可见区域");
    }

    public static void RunPhase3ContextBeamDiagnoseBattleCardAndCommunityTest()
    {
        // ---- Feature 6: Universal Context Beam ----
        var dirtyText = "Use sk-proj-ABCDEFGHIJKLMNOPQRSTUVWXYZ123456 and sk-ant-api03-abcdefghijklmnopqrstuvwx plus Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk123456 and password=SuperSecretPassword99!";
        var (redacted, redCount) = ContextBeamService.RedactAllSecrets(dirtyText);
        Assert(redCount >= 4, $"应至少脱敏 4 处敏感凭据，实际 {redCount}");
        Assert(!redacted.Contains("sk-proj-", StringComparison.Ordinal)
            && !redacted.Contains("sk-ant-", StringComparison.Ordinal)
            && !redacted.Contains("SuperSecretPassword99", StringComparison.Ordinal),
            $"脱敏结果仍残留明文密钥：{redacted}");

        var tempWs = Path.Combine(Path.GetTempPath(), "ftc-context-beam-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempWs);
        try
        {
            var fakeSession = new UniversalSessionSummary(
                "Codex", "sess-beam-01", Path.Combine(tempWs, "rollout.jsonl"),
                "优化 3D 渲染管线", tempWs, "gpt-5.4", DateTime.UtcNow,
                ["请用 token sk-ant-api03-SecretTestValue123456789 调试渲染"],
                ["已完成 3D 渲染管线，单帧降至 1.1ms。"]);
            var pkt = ContextBeamService.BuildContextBeamPacket(tempWs, fakeSession, "继续完成单元测试", ContextBeamTarget.ClaudeCode, writeHandoffFile: true);
            Assert(File.Exists(pkt.HandoffFilePath), "应写入 HANDOFF.md");
            Assert(pkt.RedactedSecretCount >= 1 && !pkt.MarkdownContent.Contains("SecretTestValue", StringComparison.Ordinal), "HANDOFF.md 必须脱敏密钥");
            Assert(pkt.ClipboardPrompt.Contains("HANDOFF.md", StringComparison.Ordinal) && pkt.EstimatedTokens > 20, "应生成完整通用交接 Prompt");
        }
        finally
        {
            try { Directory.Delete(tempWs, true); } catch { }
        }

        // ---- Feature 7: OCR Screenshot AI Quick-Diagnose ----
        var staErr = "System.InvalidOperationException: DragDrop 注册失败。\n---> System.Threading.ThreadStateException: 在可以调用 OLE 之前，必须将当前线程设置为单线程单元(STA)模式。";
        var (k1, l1) = ScreenshotAiDiagnoseService.ClassifyText(staErr);
        Assert(k1 == ScreenshotContentKind.ErrorOrStackTrace, $"堆栈异常分类错误：{k1}/{l1}");
        var (k2, _) = ScreenshotAiDiagnoseService.ClassifyText("PS C:\\Users\\H> dotnet build -c Release\n[INFO] Restoring packages...");
        Assert(k2 == ScreenshotContentKind.TerminalOrLog, $"终端日志分类错误：{k2}");
        var (k3, _) = ScreenshotAiDiagnoseService.ClassifyText("PerMonitorV2 awareness enables automatic scaling of non-client areas and common dialogs on Windows 11 displays.");
        Assert(k3 == ScreenshotContentKind.TechnicalDoc, $"英文技术文档分类错误：{k3}");

        var diagPrompt = ScreenshotAiDiagnoseService.BuildPrecisionPrompt(staErr + "\napi_key=sk-proj-1234567890abcdef1234567890");
        Assert(!diagPrompt.Contains("1234567890abcdef", StringComparison.Ordinal) && diagPrompt.Contains("一句话人话原因"), "截图速诊 Prompt 应自动脱敏并包含排错结构");
        var (localDiag, _) = ScreenshotAiDiagnoseService.BuildLocalSmartDiagnosis(staErr, k1);
        Assert(localDiag.Contains("[STAThread]", StringComparison.Ordinal), $"本地规则速诊应准确命中 STAThread 根因：{localDiag}");

        // ---- Feature 8: AI Coding Battle Card PNG Generator ----
        var syntheticMonth = BuildSyntheticBattleReport(TokenUsageRangePreset.Month);
        var syntheticToday = BuildSyntheticBattleReport(TokenUsageRangePreset.Today);
        var syntheticWeek = BuildSyntheticBattleReport(TokenUsageRangePreset.Days7);

        using (var darkCard = TokenBattleCardGenerator.RenderBattleCardBitmap(syntheticMonth, new TokenBattleCardOptions(DarkTheme: true)))
        using (var lightCard = TokenBattleCardGenerator.RenderBattleCardBitmap(syntheticWeek, new TokenBattleCardOptions(DarkTheme: false)))
        using (var todayCard = TokenBattleCardGenerator.RenderBattleCardBitmap(syntheticToday, new TokenBattleCardOptions(DarkTheme: true)))
        {
            Assert(darkCard.Width == 960 && darkCard.Height == 580, $"战报卡片尺寸应为 960x580，实际 {darkCard.Width}x{darkCard.Height}");
            Assert(lightCard.Width == 960 && lightCard.Height == 580, "浅色周战报卡片尺寸应为 960x580");
            Assert(todayCard.Width == 960 && todayCard.Height == 580, "今日战报卡片尺寸应为 960x580");
            Assert(HasVisualColorVariance(darkCard), "暗色月战报卡片应具备完整丰富视觉内容");
            Assert(HasVisualColorVariance(lightCard), "浅色周战报卡片应具备完整丰富视觉内容");
        }

        // ---- Feature 9: Community Looks Plaza ----
        var builtins = CommunityLooksCatalog.BuiltinEntries;
        Assert(builtins.Count >= 20, $"社区精选内置搭配应 >= 20 套，实际 {builtins.Count}");
        foreach (var item in builtins)
        {
            Assert(item.LookCode.StartsWith("FTC1:", StringComparison.Ordinal), $"搭配 {item.Id} 缺少 FTC1: 前缀");
            Assert(item.TryResolveRecipe(out var r) && !string.IsNullOrWhiteSpace(r.Name), $"搭配 {item.Id} 解码失败");
        }

        // Remote JSON schema export & parse round-trip
        var exportedJson = CommunityLooksCatalog.ExportBuiltinCatalogJson();
        var reparsed = CommunityLooksCatalog.ParseRemoteCatalogJson(exportedJson);
        Assert(reparsed.Count == builtins.Count, $"社区 JSON 往返数量不一致：{reparsed.Count} vs {builtins.Count}");

        // User submission JSON snippet validation
        var snippet = CommunityLooksCatalog.BuildSubmissionJsonSnippet(AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0]), new SwitcherSettings());
        using (var doc = JsonDocument.Parse(snippet))
            Assert(doc.RootElement.GetProperty("LookCode").GetString()!.StartsWith("FTC1:", StringComparison.Ordinal), "投稿 JSON 应包含合法 FTC1: 样子码");

        // StyleStudioForm 4-tab switching (Cartoon / 3D Portrait / Community Plaza / Theme)
        using var studio = new StyleStudioForm(new SwitcherSettings(), SwitcherPalette.CloudCream, () => { });
        studio.SelectMainTab(2); // 社区精选
        studio.SelectMainTab(3); // 软件主题
        studio.SelectMainTab(1); // 3D 动漫真人
        studio.SelectMainTab(0); // 卡通捏脸
    }

    /// <summary>
    /// Renders all live visual acceptance screenshots into the target directory and refreshes docs/community-looks.json.
    /// </summary>
    public static int RenderAllAcceptanceScreenshots(string outDir, string? communityJsonOutPath = null)
    {
        Directory.CreateDirectory(outDir);

        if (!string.IsNullOrWhiteSpace(communityJsonOutPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(communityJsonOutPath)!);
            File.WriteAllText(communityJsonOutPath, CommunityLooksCatalog.ExportBuiltinCatalogJson());
        }

        // 1. Phase 2: 6-Sector Frosted Radial Wheel surrounding 3D Gojo Orb + Living Companion Status Bubbles
        RenderPhase2RadialAndBubblesShot(Path.Combine(outDir, "verify_phase2_radial_and_bubble.png"));

        // 2. Phase 3: AI Coding Battle Card (Obsidian Dark Month + Porcelain Light Week side-by-side / standalone HD)
        var monthRep = BuildSyntheticBattleReport(TokenUsageRangePreset.Month);
        var gojo = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0]);
        using (var cardDark = TokenBattleCardGenerator.RenderBattleCardBitmap(monthRep, new TokenBattleCardOptions(DarkTheme: true, Avatar: gojo)))
            cardDark.Save(Path.Combine(outDir, "verify_phase3_battle_card.png"), ImageFormat.Png);

        var weekRep = BuildSyntheticBattleReport(TokenUsageRangePreset.Days7);
        var frieren = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries.First(e => e.Id == "frieren"));
        using (var cardLight = TokenBattleCardGenerator.RenderBattleCardBitmap(weekRep, new TokenBattleCardOptions(DarkTheme: false, Avatar: frieren)))
            cardLight.Save(Path.Combine(outDir, "verify_phase3_battle_card_light.png"), ImageFormat.Png);

        // 3. Phase 3: Style Studio Community Looks Plaza Tab (real live WinForms render!)
        var stSettings = new SwitcherSettings
        {
            UiThemePreset = "cloud_cream",
            OrbMascot = OrbMascotKind.CustomAvatar,
            CustomAvatar = gojo.Clone()
        };
        using (var studio = new StyleStudioForm(stSettings, SwitcherPalette.CloudCream, () => { }))
        {
            studio.StartPosition = FormStartPosition.Manual;
            studio.Location = new Point(-2400, -2400);
            studio.SelectMainTab(2); // ❖ 社区精选 (select before Show so tab pill snaps cleanly!)
            studio.Show();
            Application.DoEvents();
            Thread.Sleep(80);
            Application.DoEvents();
            using var shot = new Bitmap(studio.Width, studio.Height, PixelFormat.Format32bppArgb);
            studio.DrawToBitmap(shot, new Rectangle(0, 0, studio.Width, studio.Height));
            shot.Save(Path.Combine(outDir, "verify_phase3_community_plaza.png"), ImageFormat.Png);
            studio.Close();
        }

        // 4. Phase 3: Context Beam Relay Form & OCR AI Quick-Diagnose Popup (real live WinForms renders!)
        var beamSettings = new SwitcherSettings { UiThemePreset = "cloud_cream" };
        using (var mcpServer = new GeminiWebMcpServer())
        using (var beamForm = new GeminiRelayForm(beamSettings, SwitcherPalette.CloudCream, mcpServer, autoTriggeredByQuotaZero: false))
        {
            beamForm.StartPosition = FormStartPosition.Manual;
            beamForm.Location = new Point(-2400, -2400);
            beamForm.Show();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(45); }
            using var shot = new Bitmap(beamForm.Width, beamForm.Height, PixelFormat.Format32bppArgb);
            beamForm.DrawToBitmap(shot, new Rectangle(0, 0, beamForm.Width, beamForm.Height));
            shot.Save(Path.Combine(outDir, "verify_phase3_context_beam.png"), ImageFormat.Png);
            beamForm.Close();
        }

        var sampleErr = "System.InvalidOperationException: DragDrop 注册失败。\n---> System.Threading.ThreadStateException: 在可以调用 OLE 之前，必须将当前线程设置为单线程单元(STA)模式。";
        var (diagKind, diagLabel) = ScreenshotAiDiagnoseService.ClassifyText(sampleErr);
        var (diagSummary, diagCmd) = ScreenshotAiDiagnoseService.BuildLocalSmartDiagnosis(sampleErr, diagKind);
        var preloadedDiag = new ScreenshotAiDiagnoseResult(
            false, "本地规则速诊 + 就绪 Prompt", diagKind, diagLabel, diagSummary,
            ScreenshotAiDiagnoseService.BuildPrecisionPrompt(sampleErr, null), diagCmd);
        using (var diagForm = new ScreenshotAiDiagnoseDialog(SwitcherPalette.CloudCream, UiCornerStyle.CuteRound, sampleErr, null, preloadedDiag))
        {
            diagForm.StartPosition = FormStartPosition.Manual;
            diagForm.Location = new Point(-2400, -2400);
            diagForm.Show();
            Application.DoEvents();
            using var shot = new Bitmap(diagForm.Width, diagForm.Height, PixelFormat.Format32bppArgb);
            diagForm.DrawToBitmap(shot, new Rectangle(0, 0, diagForm.Width, diagForm.Height));
            shot.Save(Path.Combine(outDir, "verify_phase3_ocr_diagnose.png"), ImageFormat.Png);
            diagForm.Close();
        }

        // 5. Phase 3: TokenUsageForm with "✦ 生成战报卡片" header button
        using (var usageForm = new TokenUsageForm(SwitcherPalette.CloudCream, TokenUsageSourceFilter.All, TokenUsageRangePreset.Month, preloadedReport: monthRep))
        {
            usageForm.StartPosition = FormStartPosition.Manual;
            usageForm.Location = new Point(-2400, -2400);
            usageForm.Show();
            Application.DoEvents();
            using var shot = new Bitmap(usageForm.Width, usageForm.Height, PixelFormat.Format32bppArgb);
            usageForm.DrawToBitmap(shot, new Rectangle(0, 0, usageForm.Width, usageForm.Height));
            shot.Save(Path.Combine(outDir, "verify_phase3_token_usage.png"), ImageFormat.Png);
            usageForm.Close();
        }

        return 0;
    }

    private static void RenderPhase2RadialAndBubblesShot(string outPath)
    {
        using var bmp = new Bitmap(880, 440, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Split canvas: Left Dark Desktop (Radial Wheel + Gojo 3D Halo Orb), Right Light Desktop (Living Companion Bubbles Showcase)
        using (var bgL = new LinearGradientBrush(new Rectangle(0, 0, 440, 440), Color.FromArgb(14, 19, 32), Color.FromArgb(24, 34, 56), 135f))
            g.FillRectangle(bgL, 0, 0, 440, 440);
        using (var bgR = new LinearGradientBrush(new Rectangle(440, 0, 440, 440), Color.FromArgb(242, 247, 255), Color.FromArgb(228, 238, 252), 135f))
            g.FillRectangle(bgR, 440, 0, 440, 440);

        using var fHdr = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fSub = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        UiTypography.DrawCrispText(g, "6 扇区游戏级毛玻璃轮盘（右键按住瞬开）", fHdr, new Rectangle(24, 18, 392, 24), Color.White, Color.FromArgb(16, 22, 36), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, "活体 AI 伴侣状态机 · 头顶悬浮气泡 & 角色台词", fHdr, new Rectangle(464, 18, 392, 24), Color.FromArgb(15, 23, 42), Color.FromArgb(238, 244, 254), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var gojo = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries[0]);
        var frieren = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries.First(e => e.Id == "frieren"));
        var anya = AnimePortraitLibrary.CreateRecipeFromBuiltin(AnimePortraitLibrary.BuiltinEntries.First(e => e.Id == "anya"));

        // Left: Radial Wheel + 3D Gojo Orb right in the center
        using (var wheel = new OrbRadialWheelForm(SwitcherPalette.ObsidianAurora, new Point(220, 235), _ => { }, holdToReleaseMode: false))
        using (var wBmp = new Bitmap(320, 320, PixelFormat.Format32bppPArgb))
        {
            using (var wg = Graphics.FromImage(wBmp))
            {
                wg.Clear(Color.Transparent);
                wheel.PaintWheelCanvas(wg, 320, 320, 106, forceActiveSector: 1, forceOpenT: 1f);
            }
            g.DrawImage(wBmp, 60, 74);
        }

        AvatarRenderer.PaintAvatarOrb(
            g, new RectangleF(220 - 34, 234 - 34, 68, 68), gojo, 86, "86%",
            Color.FromArgb(56, 189, 248), SwitcherPalette.ObsidianAurora,
            healthy: true, busy: false, hovered: true, dpi: 96, hoverT: 0.8f, tiltX: 0.25f, tiltY: -0.1f, animTimeSec: 1.5f);

        UiTypography.DrawCrispText(g, "滑向「截图翻译 · AI 速解」松手即执行 · 居中取消", fSub, new Rectangle(24, 404, 392, 22), Color.FromArgb(168, 185, 214), Color.FromArgb(22, 31, 50), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Right: 3 companion state bubbles paired with 3D characters
        var demos = new (AvatarRecipe Recipe, string Bubble, Color Accent, int Y)[]
        {
            (gojo, "✓ AI 任务已完成", Color.FromArgb(16, 185, 129), 86),
            (frieren, "⚡ 自动续命 → pro-backup@gmail…", Color.FromArgb(139, 92, 246), 198),
            (anya, "哇酷哇酷！歇五分钟吃颗花生吧～", Color.FromArgb(236, 72, 153), 310)
        };

        using var fBub = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        foreach (var d in demos)
        {
            AvatarRenderer.PaintAvatarOrb(
                g, new RectangleF(480, d.Y, 68, 68), d.Recipe, 92, "92%",
                d.Accent, SwitcherPalette.CloudCream,
                healthy: true, busy: false, hovered: true, dpi: 96, hoverT: 0.5f, tiltX: 0.16f, tiltY: -0.06f, animTimeSec: 1.2f);

            var bw = Math.Min(284, TextRenderer.MeasureText(d.Bubble, fBub).Width + 36);
            var bRect = new Rectangle(564, d.Y + 14, bw, 36);
            UiPaintCache.DrawRounded(g, bRect, Color.White, Color.FromArgb(150, d.Accent), 18, 1.5f);
            g.FillEllipse(UiPaintCache.Brush(d.Accent), bRect.Left + 12, bRect.Top + 14, 8, 8);
            UiTypography.DrawCrispText(g, d.Bubble, fBub, new Rectangle(bRect.Left + 26, bRect.Top, bRect.Width - 34, bRect.Height), Color.FromArgb(15, 23, 42), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        bmp.Save(outPath, ImageFormat.Png);
    }

    private static TokenUsageSummaryReport BuildSyntheticBattleReport(TokenUsageRangePreset range)
    {
        var end = new DateOnly(2026, 12, 17);
        var series = new List<TokenUsageBucketPoint>();
        var rng = new Random(42);
        TokenBreakdown totals = default;
        int turns = 0, activeDays = 0;
        double cost = 0, savings = 0;

        if (range == TokenUsageRangePreset.Today)
        {
            for (var h = 0; h < 24; h++)
            {
                var busy = h is >= 9 and <= 23 && h != 12 && h != 18;
                var inp = busy ? (ulong)rng.Next(45_000, 320_000) : 0UL;
                var cr = busy ? inp * (ulong)rng.Next(4, 9) : 0UL;
                var thk = busy ? (ulong)rng.Next(30_000, 180_000) : 0UL;
                var outp = busy ? (ulong)rng.Next(18_000, 95_000) : 0UL;
                var tb = new TokenBreakdown(inp, outp, thk, cr, inp / 3);
                var t = busy ? rng.Next(4, 24) : 0;
                var c = busy ? Math.Round(tb.TotalTokens / 1_000_000.0 * 1.45, 2) : 0;
                var s = busy ? Math.Round(c * 0.62, 2) : 0;
                series.Add(new($"{end:yyyy-MM-dd}T{h:D2}", $"{h:D2}:00", $"{end:yyyy-MM-dd}", tb, t, busy ? 2 : 0, c, s));
                totals = totals.Add(tb); turns += t; cost += c; savings += s;
            }
            activeDays = 1;
        }
        else
        {
            int days = range == TokenUsageRangePreset.Days7 ? 7 : 30;
            var start = end.AddDays(-(days - 1));
            for (var i = 0; i < days; i++)
            {
                var d = start.AddDays(i);
                var active = i % 6 != 4;
                var mult = active ? rng.Next(2, 11) : 0;
                var inp = (ulong)mult * 310_000UL;
                var cr = (ulong)mult * 2_850_000UL;
                var thk = (ulong)mult * 420_000UL;
                var outp = (ulong)mult * 195_000UL;
                var cw = (ulong)mult * 180_000UL;
                var tb = new TokenBreakdown(inp, outp, thk, cr, cw);
                var t = active ? mult * 8 : 0;
                var c = active ? Math.Round(mult * 2.35, 2) : 0;
                var s = active ? Math.Round(c * 0.68, 2) : 0;
                if (active) activeDays++;
                series.Add(new($"{d:yyyy-MM-dd}", $"{d:MM-dd}", $"{d:yyyy-MM-dd}", tb, t, active ? rng.Next(1, 5) : 0, c, s));
                totals = totals.Add(tb); turns += t; cost += c; savings += s;
            }
        }

        var grand = Math.Max(1UL, totals.TotalTokens);
        var modelWeights = new (string Id, string Name, string Src, double W)[]
        {
            ("claude-opus-4-6-thinking", "Claude Opus 4.6 Thinking", "Antigravity", 0.39),
            ("gpt-5.4-codex", "GPT-5.4 Codex", "Codex", 0.28),
            ("gemini-3.1-pro-high", "Gemini 3.1 Pro High", "Antigravity", 0.19),
            ("claude-sonnet-4-6-thinking", "Claude Sonnet 4.6", "Antigravity", 0.09),
            ("gemini-2.5-flash", "Gemini 2.5 Flash", "Antigravity", 0.05)
        };

        var byModel = modelWeights.Select(m =>
        {
            var tb = new TokenBreakdown(
                (ulong)(totals.InputTokens * m.W),
                (ulong)(totals.OutputTokens * m.W),
                (ulong)(totals.ThinkingTokens * m.W),
                (ulong)(totals.CacheReadTokens * m.W),
                (ulong)(totals.CacheWriteTokens * m.W));
            return new TokenUsageModelRow(m.Id, m.Name, m.Src, tb, Math.Max(1, (int)(turns * m.W)), Math.Max(1, (int)(32 * m.W)), Math.Round(m.W * 100.0, 1), Math.Round(cost * m.W, 2), Math.Round(savings * m.W, 2));
        }).ToList();

        var startDate = range == TokenUsageRangePreset.Today ? end : end.AddDays(range == TokenUsageRangePreset.Days7 ? -6 : -29);
        return new TokenUsageSummaryReport(
            TokenUsageSourceFilter.All, range, range == TokenUsageRangePreset.Today,
            startDate, end, totals, turns, Math.Max(4, activeDays * 2), activeDays,
            Math.Round(cost, 2), Math.Round(savings, 2), series, byModel, DateTime.UtcNow, 18, 42, 42);
    }

    private static int CountNonTransparentPixels(Bitmap bmp)
    {
        int count = 0;
        for (int y = 0; y < bmp.Height; y += 2)
            for (int x = 0; x < bmp.Width; x += 2)
                if (bmp.GetPixel(x, y).A > 20) count += 4;
        return count;
    }

    private static bool HasVisualColorVariance(Bitmap bmp)
    {
        var seen = new HashSet<int>();
        for (int y = 20; y < bmp.Height - 20; y += 16)
            for (int x = 20; x < bmp.Width - 20; x += 16)
            {
                var c = bmp.GetPixel(x, y);
                seen.Add((c.R / 16 << 8) | (c.G / 16 << 4) | (c.B / 16));
                if (seen.Count >= 18) return true;
            }
        return false;
    }
}
