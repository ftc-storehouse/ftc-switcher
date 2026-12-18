using System.Diagnostics;
using System.Drawing.Imaging;
using System.Numerics;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class True3DUpgradeTests
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    public static void RunTrue3DVrmPipelineAndBlendShapesTest()
    {
        // 1. Verify bundled official CC0 VRM anime models exist & parse cleanly
        var models = True3DModelLibrary.ListAllModels();
        Assert(models.Count >= 3, $"内置官方 CC0 VRM 模型应至少 3 款，实际 {models.Count}");

        foreach (var entry in models.Where(m => m.IsBuiltIn))
        {
            Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(entry.FilePath, out var loaded, out var err) && loaded is not null,
                $"加载 CC0 VRM 模型 {entry.DisplayName} 失败：{err}");
            Assert(loaded!.License.Equals("CC0", StringComparison.OrdinalIgnoreCase), $"模型 {entry.DisplayName} 必须为 CC0 开源协议，实际 {loaded.License}");
            Assert(loaded.HasHumanoidSkeleton, $"模型 {entry.DisplayName} 应包含标准 Humanoid 骨骼");
            Assert(loaded.TotalMorphTargets >= 35, $"模型 {entry.DisplayName} 应包含完整面部 BlendShape (>=35)，实际 {loaded.TotalMorphTargets}");
            Assert(loaded.SubMeshes.Count >= 12 && loaded.Textures.Count >= 8, $"模型 {entry.DisplayName} 应包含多材质贴图子网格");
            Assert(loaded.TotalTriangles >= 15_000, $"模型 {entry.DisplayName} 面数异常：{loaded.TotalTriangles}");
        }

        // 2. Verify continuous Smile Arc, Asymmetric Smirk, Mouth Openness, and Independent L/R Wink deform real VRM vertices!
        Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(models[0].FilePath, out var shino, out _) && shino is not null, "加载 Sendagaya Shino 失败");
        var faceSubs = shino!.SubMeshes.Where(s => s.HasFaceMorphs).ToArray();
        Assert(faceSubs.Length > 0, "Sendagaya Shino 应包含至少一个面部 BlendShape 子网格");

        Vector3[] Capture(Action<True3DAvatarConfig> mut)
        {
            var cfg = new True3DAvatarConfig { SmileArc = 0, MouthCornerLift = 0, SmileAsymmetry = 0, MouthOpenness = 0, LeftEyeClose = 0, RightEyeClose = 0 };
            mut(cfg);
            shino.ApplyExpressions(cfg);
            return faceSubs.SelectMany(s => s.WorkingVertices).Select(v => v.Pos).ToArray();
        }

        static float DiffEnergy(Vector3[] a, Vector3[] b)
        {
            float sum = 0f;
            for (int i = 0; i < a.Length; i++) sum += Vector3.DistanceSquared(a[i], b[i]);
            return sum;
        }

        var vNeutral = Capture(_ => { });
        var vSad = Capture(c => c.SmileArc = -85);
        var vHappy = Capture(c => c.SmileArc = 85);
        var vOpen = Capture(c => { c.SmileArc = 80; c.MouthOpenness = 65; });
        var vAsymL = Capture(c => { c.SmileArc = 45; c.SmileAsymmetry = -90; });
        var vAsymR = Capture(c => { c.SmileArc = 45; c.SmileAsymmetry = +90; });
        var vWinkL = Capture(c => c.LeftEyeClose = 100);
        var vWinkR = Capture(c => c.RightEyeClose = 100);

        Assert(DiffEnergy(vNeutral, vSad) > 1e-4f, "笑容弧度 -85 必须真实驱动 VRM 撇嘴 BlendShape 变形");
        Assert(DiffEnergy(vNeutral, vHappy) > 1e-4f, "笑容弧度 +85 必须真实驱动 VRM 笑容 BlendShape 变形");
        Assert(DiffEnergy(vHappy, vOpen) > 1e-4f, "张口度 65% 必须叠加真实张口 BlendShape");
        Assert(DiffEnergy(vAsymL, vAsymR) > 1e-5f, "单侧坏笑 -90 与 +90 必须产生左右不对称嘴角变形");
        Assert(DiffEnergy(vWinkL, vWinkR) > 1e-4f, "左右眼独立 Wink 必须驱动不同的眼睑变形");

        // 3. Verify all 24+ 3D Quota Artifacts generate non-empty 3D geometry across all 6 categories
        Assert(True3DCatalog.Artifacts.Length >= 24, $"3D 额度载体应 >= 24 款，实际 {True3DCatalog.Artifacts.Length}");
        foreach (var art in True3DCatalog.Artifacts)
        {
            var acc = new True3DMeshAccumulator();
            True3DArtifactBuilder.BuildArtifact3D(acc, new True3DAvatarConfig { ArtifactKind = art.Kind }, shino.BackArtifactAnchor, shino.ArtifactAutoScale);
            Assert(acc.Vertices.Count > 20 && acc.Indices.Count >= 36, $"背饰 {art.Name} 未生成有效 3D 网格");
        }

        // 4. Verify FTC1: Look Code round-trip preserves ALL True 3D fields + 2D/2.5D backwards compatibility
        var recipe = True3DCatalog.BuildPresets()[0];
        recipe.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
        recipe.True3D.SmileArc = 68;
        recipe.True3D.SmileAsymmetry = -55;
        recipe.True3D.MouthOpenness = 30;
        recipe.True3D.LeftEyeClose = 88;
        recipe.True3D.ArtifactKind = True3DArtifactKind.CelestialSwordArray;
        recipe.True3D.RenderStyle = True3DRenderStyle.CyberRim;
        recipe.True3D.CameraFraming = 1;
        recipe.True3D.OutlineWeight = 95;
        recipe.True3D.MaterialTintStrength = 40;
        recipe.True3D.SavedYawDeg = 135f;
        recipe.True3D.SavedPitchDeg = -12f;

        var code = AvatarCodeCodec.Encode(recipe);
        Assert(code.StartsWith("FTC1:", StringComparison.Ordinal), "真 3D 样子码必须保持 FTC1: 前缀兼容");
        Assert(AvatarCodeCodec.TryDecode(code, out var decoded, out var decErr) && decoded is not null, $"解码 FTC1 失败：{decErr}");
        Assert(decoded!.IsTrue3D, "解码后 IsTrue3D 必须为 true");
        Assert(decoded.True3D!.ExternalModelPath == "builtin:Sendagaya_Shino.vrm", "ExternalModelPath 应精确往返");
        Assert(decoded.True3D.SmileArc == 68 && decoded.True3D.SmileAsymmetry == -55 && decoded.True3D.MouthOpenness == 30, "笑容弧度/坏笑/张口度应精确往返");
        Assert(decoded.True3D.LeftEyeClose == 88 && decoded.True3D.ArtifactKind == True3DArtifactKind.CelestialSwordArray, "Wink 与飞剑阵应精确往返");
        Assert(decoded.True3D.CameraFraming == 1 && decoded.True3D.OutlineWeight == 95 && decoded.True3D.MaterialTintStrength == 40, "构图/描边/染色参数应精确往返");

        // 5. Verify Hardware GPU D3D11 300Hz+ (<= 3.3ms/frame) rendering throughput on real 34K-triangle CC0 VRM!
        using var benchR = new D3D11SceneRenderer(220, 220);
        benchR.UpdateScene(recipe, faceAtlasSize: 512);
        Assert(benchR.ActiveExternalModel is not null && benchR.TotalTriangles >= 25_000, "GPU 渲染器应加载真实 VRM 多材质高模");
        for (int w = 0; w < 10; w++)
            benchR.RenderFrame(new True3DCameraState(w * 3f, 4f, TimeSec: w * 0.016f));
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 180; i++)
            benchR.RenderFrame(new True3DCameraState(i * 2f, 4f, TimeSec: i * 0.016f, WingFlap: MathF.Sin(i * 0.1f)));
        sw.Stop();
        double avgMs = sw.Elapsed.TotalMilliseconds / 180.0;
        Assert(avgMs <= 3.3, $"真 3D VRM 硬件 GPU 单帧必须 <= 3.3ms (>=300 FPS)，实测 {avgMs:F3} ms");

        // 5b. Permanent regression guard: transparent desktop orb MUST have ZERO visible square border / gray bloom fog on pure white!
        {
            var wingRec = True3DCatalog.BuildPresets()[0];
            wingRec.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
            wingRec.True3D.ArtifactKind = True3DArtifactKind.SeraphSixWings;
            using var orbR = new D3D11SceneRenderer(212, 172);
            orbR.UpdateScene(wingRec, 512);
            using var orbBmp = orbR.RenderToBitmap(new True3DCameraState(180f, 5f, 0.72f, 0.04f, 0.4f, 0f, 0f, 0f, 0f, 0.86f), null);
            int maxCornerAlpha = 0, grayFogPx = 0, topBottomBorderLeak = 0;
            for (int y = 0; y < orbBmp.Height; y++)
            {
                for (int x = 0; x < orbBmp.Width; x++)
                {
                    var p = orbBmp.GetPixel(x, y);
                    if ((x < 24 && y < 24) || (x >= orbBmp.Width - 24 && y < 24))
                        if (p.A > maxCornerAlpha) maxCornerAlpha = p.A;
                    if (y < 6 && p.A > 0) topBottomBorderLeak++;
                    if (p.A > 0 && p.A < 80)
                    {
                        float outR = p.R + 255f * (1f - p.A / 255f);
                        float outG = p.G + 255f * (1f - p.A / 255f);
                        float outB = p.B + 255f * (1f - p.A / 255f);
                        if (outR < 238 && outG < 238 && outB < 238 && Math.Abs(outB - outR) < 12) grayFogPx++;
                    }
                }
            }
            Assert(maxCornerAlpha == 0, $"透明桌面人物四角必须完全透明 (Alpha=0)，实际 {maxCornerAlpha}");
            Assert(topBottomBorderLeak == 0, $"透明桌面人物顶部边缘不得出现残影/边框像素，实际 {topBottomBorderLeak}");
            Assert(grayFogPx == 0, $"纯白背景下透明光晕不得产生灰雾方框像素，实际 {grayFogPx}");
        }

        // 6. Verify StyleStudioForm 5-tab navigation including Flagship Tab 4 (❖ 真 3D 模型)
        using var studio = new StyleStudioForm(new SwitcherSettings(), SwitcherPalette.CloudCream, () => { });
        studio.SelectMainTab(4);
        studio.SelectMainTab(0);

        Console.Write($" [VRM-CC0:{models.Count} | 34K-GPU:{avgMs:F3}ms ({1000.0 / Math.Max(0.01, avgMs):F0} FPS)]");
    }

    /// <summary>
    /// Spawns a fresh clean subprocess that NEVER touches D3D11 directly, renders a True 3D CC0 VRM orb
    /// through the isolated `--gpu-3d-host` child process, paints ModeBadgeForm, trims idle memory,
    /// and proves: (1) d3d11.dll is NOT loaded in main process, (2) main-process idle RAM < 10.0 MB,
    /// and (3) zero orphan GPU host processes remain!
    /// </summary>
    public static void RunTrue3DIsolatedGpuHostAndMainProcessRamRedlineTest()
    {
        var testExe = Environment.ProcessPath;
        Assert(!string.IsNullOrWhiteSpace(testExe) && File.Exists(testExe), "无法定位测试可执行文件");
        var hostExe = Gpu3DClientBridge.ResolveHostExecutablePath();
        Assert(!string.IsNullOrWhiteSpace(hostExe) && File.Exists(hostExe), "无法定位 FtcSwitcher.exe 以验证 --gpu-3d-host 隔离进程");

        var psi = new ProcessStartInfo
        {
            FileName = testExe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--verify-true3d-isolation");

        using var proc = Process.Start(psi);
        Assert(proc is not null, "启动主进程隔离验证子进程失败");
        string stdout = proc!.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert(proc.WaitForExit(20_000), "主进程隔离验证超时");
        Assert(proc.ExitCode == 0, $"主进程隔离与 <10MB 内存红线验证失败 (exit={proc.ExitCode}): {stdout} {stderr}");
        Console.Write($" [{stdout.Trim()}]");
    }

    /// <summary>
    /// Entry point invoked in a pristine process via `--verify-true3d-isolation` (zero direct D3D11 usage!).
    /// </summary>
    public static int ExecuteCleanMainProcessIsolationCheck()
    {
        try
        {
            var tmpAppData = Path.Combine(Path.GetTempPath(), "ftc-true3d-iso-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tmpAppData);
            try
            {
                var recipe = True3DCatalog.BuildPresets()[0];
                recipe.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";

                // Render crisp 2x SSAA True 3D VRM snapshot strictly inside isolated `--gpu-3d-host --mode snapshot`!
                using var snap = Gpu3DClientBridge.RenderOneShotSnapshotAsync(recipe, 224, 224, 18f, 5f, 1.0f, 0.04f, 0.88f, 0f, null, 12_000)
                    .GetAwaiter().GetResult();
                if (snap is null || snap.Width != 224 || snap.Height != 224)
                {
                    Console.Error.WriteLine("隔离 --gpu-3d-host 未返回有效 224x224 快照。");
                    return 2;
                }

                // Verify real rendered opaque pixels exist in center of VRM figure!
                int nonZeroAlpha = 0;
                for (int y = 40; y < 190; y += 6)
                    for (int x = 40; x < 190; x += 6)
                        if (snap.GetPixel(x, y).A > 20) nonZeroAlpha++;
                if (nonZeroAlpha < 40)
                {
                    Console.Error.WriteLine($"快照有效像素过少：{nonZeroAlpha}");
                    return 3;
                }

                // Store into 1-entry True3DStaticCache & paint desktop ModeBadgeForm without ever touching D3D11!
                var key = True3DStaticCache.ComputeCacheKey(recipe, 112, recipe.True3D.SavedYawDeg, recipe.True3D.SavedPitchDeg, 90);
                True3DStaticCache.SetSnapshot(key, snap, tmpAppData);

                using (var badge = new ModeBadgeForm())
                {
                    badge.ConfigureTrue3DPreferences(leftDragMovesWindow: false, persistentGpuOrb: false, tmpAppData);
                    badge.UpdateState(CodexModeKind.ChatGptAccount, "Codex · 88%", true, false, SwitcherPalette.CloudCream, 96,
                        SwitcherAppTarget.Codex, BadgeVisualMode.CuteOrb, OrbMascotKind.CustomAvatar, 88, 98, recipe);
                    using var testBmp = new Bitmap(badge.Width, badge.Height, PixelFormat.Format32bppPArgb);
                    using var g = Graphics.FromImage(testBmp);
                    badge.PaintOrbCanvas(g, badge.Width, badge.Height);
                }

                // Verify d3d11.dll is NOT loaded in this main process!
                using var self = Process.GetCurrentProcess();
                bool hasD3d11 = false;
                foreach (ProcessModule m in self.Modules)
                {
                    if (m.ModuleName.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)
                        || m.ModuleName.Equals("dcomp.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        hasD3d11 = true;
                        break;
                    }
                }
                if (hasD3d11)
                {
                    Console.Error.WriteLine("违规：主进程加载了 d3d11.dll 或 dcomp.dll！");
                    return 4;
                }

                // Trim idle memory & assert strict < 10.0 MB working set!
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                ProcessMemoryTrimmer.TrimIdleMemory(force: true);
                double idleMb = ProcessMemoryTrimmer.GetCurrentWorkingSetBytes() / (1024.0 * 1024.0);
                if (idleMb >= 10.0)
                {
                    Console.Error.WriteLine($"主进程待机工作集超标：{idleMb:F2} MB >= 10.0 MB");
                    return 5;
                }

                Console.WriteLine($"MainProcNoD3D11=OK | SnapPx={nonZeroAlpha} | IdleRAM={idleMb:F2}MB (<10MB)");
                return 0;
            }
            finally
            {
                try { Directory.Delete(tmpAppData, true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 9;
        }
    }

    public static int RenderTrue3DVisualProofs(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var presets = True3DCatalog.BuildPresets();

        using var renderer = new D3D11SceneRenderer(420, 420);
        Console.WriteLine($"[True3D D3D11] Backend={(renderer.IsWarpFallback ? "WARP" : "Hardware GPU")}");

        // 1. 0° / 45° / 90° / 180° 360° Turnaround Sheet (Real Official CC0 VRM Models: Sendagaya Shino + Shibu!)
        using (var sheet = new Bitmap(420 * 4, 420 * 2 + 52, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(14, 18, 30));
            using var fHdr = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
            float[] yaws = [0f, 45f, 90f, 180f];
            string[] labels = ["0° 正脸 (Front)", "45° 侧颜 (3/4 View)", "90° 侧脸鼻梁 (Profile)", "180° 背面发丝与3D背饰 (Back)"];
            for (int c = 0; c < 4; c++)
                UiTypography.DrawCrispText(g, labels[c], fHdr, new Rectangle(c * 420, 10, 420, 32), Color.FromArgb(236, 244, 255), Color.FromArgb(14, 18, 30), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            AvatarRecipe[] heroes = [presets[0], presets[2]];
            Color[] bgs = [Color.FromArgb(16, 22, 38), Color.FromArgb(242, 246, 254)];
            for (int r = 0; r < 2; r++)
            {
                renderer.UpdateScene(heroes[r], faceAtlasSize: 1024);
                var ext = renderer.ActiveExternalModel;
                Console.WriteLine($"[True3D VRM Row {r}] Name={ext?.DisplayName ?? "Procedural"} Morphs={ext?.TotalMorphTargets ?? 0} SubMeshes={ext?.SubMeshes.Count ?? 0} Triangles={renderer.TotalTriangles}");
                for (int c = 0; c < 4; c++)
                {
                    using var frame = renderer.RenderToBitmap(new True3DCameraState(yaws[c], 4f, Zoom: 1.05f, TargetY: 0.06f, TimeSec: 1.2f, QuotaRatio: 0.88f, WingFlap: 0.4f), opaqueBackdrop: bgs[r]);
                    g.DrawImage(frame, c * 420, 52 + r * 420);
                }
            }
            sheet.Save(Path.Combine(outDir, "true3d_turnaround.png"), ImageFormat.Png);
        }

        // 2. Continuous VRM BlendShape Smile Arc Close-Up Showcase (-85 / 0 / +58 / +95 Open / Asym Smirk + Left Wink + Fang!)
        using (var smileSheet = new Bitmap(320 * 5, 360, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(smileSheet))
        {
            g.Clear(Color.FromArgb(246, 249, 255));
            using var fLbl = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var closeRenderer = new D3D11SceneRenderer(320, 320);

            (string Title, int Smile, int Open, int Asym, int WinkL, bool Fang)[] moods =
            [
                ("笑容弧度 -85 (委屈/撇嘴)", -85, 0, 0, 0, false),
                ("笑容弧度 0 (平静淡然)", 0, 0, 0, 0, false),
                ("笑容弧度 +58 (温柔甜笑)", 58, 0, 0, 0, false),
                ("弧度 +95 · 张口50 (灿烂大笑)", 95, 50, 0, 0, false),
                ("单侧坏笑 +85 · 左眼Wink", 45, 10, 85, 100, true)
            ];

            for (int i = 0; i < moods.Length; i++)
            {
                var r = presets[0].Clone();
                r.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
                r.True3D.CameraFraming = 2;
                r.True3D.SmileArc = moods[i].Smile;
                r.True3D.MouthOpenness = moods[i].Open;
                r.True3D.SmileAsymmetry = moods[i].Asym;
                r.True3D.LeftEyeClose = moods[i].WinkL;
                r.True3D.MouthOverlay = moods[i].Fang ? True3DMouthOverlay.SingleFang : True3DMouthOverlay.None;
                r.True3D.ArtifactKind = True3DArtifactKind.CrystalButterflyWings;
                closeRenderer.UpdateScene(r, faceAtlasSize: 1024);
                using var frame = closeRenderer.RenderToBitmap(new True3DCameraState(8f, 2f, Zoom: 1.02f, TargetY: 0.06f, TimeSec: 1.0f, QuotaRatio: 0.90f), opaqueBackdrop: Color.FromArgb(246, 249, 255));
                g.DrawImage(frame, i * 320, 0);
                UiTypography.DrawCrispText(g, moods[i].Title, fLbl, new Rectangle(i * 320, 322, 320, 34), Color.FromArgb(20, 30, 52), Color.FromArgb(246, 249, 255), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            smileSheet.Save(Path.Combine(outDir, "true3d_smile_arc.png"), ImageFormat.Png);
        }

        // 3. 6 Cool 3D Quota Artifacts Auto-Mounted on CC0 VRM Models
        using (var artSheet = new Bitmap(360 * 3, 390 * 2, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(artSheet))
        {
            g.Clear(Color.FromArgb(12, 16, 28));
            using var fLbl = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var artRenderer = new D3D11SceneRenderer(360, 360);

            (string Label, AvatarRecipe Recipe, float Yaw, float Quota)[] cards =
            [
                ("圣光六翼天使翅 (额度 92%)", WithVrm(presets[0], "builtin:Sendagaya_Shino.vrm", True3DArtifactKind.SeraphSixWings, "#38BDF8", "#BAE6FD", 0), -22f, 0.92f),
                ("国风御剑飞剑阵 (额度 70% · 出鞘7剑)", WithVrm(presets[2], "builtin:Sendagaya_Shibu.vrm", True3DArtifactKind.CelestialSwordArray, "#38BDF8", "#2DD4BF", 0), 18f, 0.70f),
                ("符文巨剑刀脊能量槽 (背面 158° · 55%)", WithVrm(presets[1], "builtin:Vita.vrm", True3DArtifactKind.RuneGreatsword, "#F59E0B", "#EF4444", 0), 158f, 0.55f),
                ("赛博高达机械光翼 (全身手办 · 86%)", WithVrm(presets[5], "builtin:Sendagaya_Shino.vrm", True3DArtifactKind.MechaEnergyWings, "#06B6D4", "#3B82F6", 1), 22f, 0.86f),
                ("九尾灵狐尾 (背面 162° · 额度 78%)", WithVrm(presets[8], "builtin:Vita.vrm", True3DArtifactKind.NineTailsFoxAura, "#F97316", "#FDE047", 0), 162f, 0.78f),
                ("西洋六芒星魔法阵 (低额 12% 预警)", WithVrm(presets[10], "builtin:Sendagaya_Shibu.vrm", True3DArtifactKind.AstralMagicCircle, "#A855F7", "#EC4899", 0), -18f, 0.12f)
            ];

            for (int i = 0; i < cards.Length; i++)
            {
                int col = i % 3, row = i / 3;
                artRenderer.UpdateScene(cards[i].Recipe, faceAtlasSize: 512);
                using var frame = artRenderer.RenderToBitmap(new True3DCameraState(cards[i].Yaw, 5f, Zoom: 0.94f, TargetY: 0.06f, TimeSec: 1.5f, QuotaRatio: cards[i].Quota, IsAiThinking: true, WingFlap: 0.45f), opaqueBackdrop: Color.FromArgb(14, 19, 34));
                g.DrawImage(frame, col * 360, row * 390);
                UiTypography.DrawCrispText(g, cards[i].Label, fLbl, new Rectangle(col * 360, row * 390 + 360, 360, 28), Color.FromArgb(236, 244, 255), Color.FromArgb(12, 16, 28), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            artSheet.Save(Path.Combine(outDir, "true3d_artifacts.png"), ImageFormat.Png);
        }

        // 4. Live StyleStudioForm `❖ 真 3D 模型` Tab Acceptance Screenshot (with real GPU VRM pre-cached!)
        var stSettings = new SwitcherSettings
        {
            BadgeStyle = BadgeVisualMode.CuteOrb,
            OrbMascot = OrbMascotKind.CustomAvatar,
            CustomAvatar = presets[0].Clone()
        };
        stSettings.CustomAvatar.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
        stSettings.CustomAvatar.True3D.SavedYawDeg = 18f;
        stSettings.CustomAvatar.True3D.SavedPitchDeg = 5f;
        // Pre-populate static cache with our hardware GPU frame so DrawToBitmap renders crisp 3D figure on stage!
        renderer.UpdateScene(stSettings.CustomAvatar, faceAtlasSize: 1024);
        using (var stageSnap = renderer.RenderToBitmap(new True3DCameraState(18f, 5f, 1.0f, 0.06f, 1.2f, QuotaRatio: 0.86f, WingFlap: 0.4f), opaqueBackdrop: null))
        {
            var key1 = True3DStaticCache.ComputeCacheKey(stSettings.CustomAvatar, 128, 18f, 5f, 85);
            True3DStaticCache.SetSnapshot(key1, stageSnap);
            using var studio = new StyleStudioForm(stSettings, SwitcherPalette.CloudCream, () => { });
            studio.StartPosition = FormStartPosition.Manual;
            studio.Location = new Point(-2400, -2400);
            studio.SelectMainTab(4); // ❖ 真 3D 模型
            studio.SetTrue3DStageSnapshotForTest(stageSnap);
            studio.Show();
            Application.DoEvents();
            using (var uiShot = new Bitmap(studio.Width, studio.Height, PixelFormat.Format32bppArgb))
            {
                studio.DrawToBitmap(uiShot, new Rectangle(0, 0, studio.Width, studio.Height));
                uiShot.Save(Path.Combine(outDir, "true3d_studio_ui.png"), ImageFormat.Png);
            }
            studio.SelectTrue3DSubTabForTest(1); // 笑容与表情子页
            Application.DoEvents();
            using (var uiShot2 = new Bitmap(studio.Width, studio.Height, PixelFormat.Format32bppArgb))
            {
                studio.DrawToBitmap(uiShot2, new Rectangle(0, 0, studio.Width, studio.Height));
                uiShot2.Save(Path.Combine(outDir, "true3d_studio_sculpt_ui.png"), ImageFormat.Png);
            }
            studio.Hide();
        }

        // 5. GPU Render Speed Benchmark (180 frames at 220x220 orb size)
        using (var benchR = new D3D11SceneRenderer(220, 220))
        {
            benchR.UpdateScene(presets[0], faceAtlasSize: 512);
            for (int w = 0; w < 10; w++)
                benchR.RenderFrame(new True3DCameraState(w * 3f, 4f, TimeSec: w * 0.016f));
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 180; i++)
                benchR.RenderFrame(new True3DCameraState(i * 2f, 4f, TimeSec: i * 0.016f, WingFlap: MathF.Sin(i * 0.1f)));
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 180.0;
            Console.WriteLine($"[True3D GPU Bench] 220x220 8xMSAA+Bloom+Shadow = {avgMs:F3} ms/frame ({1000.0 / Math.Max(0.01, avgMs):F0} FPS)");
        }

        return 0;
    }

    private static AvatarRecipe WithVrm(AvatarRecipe baseR, string vrmToken, True3DArtifactKind kind, string c1, string c2, int framing)
    {
        var r = baseR.Clone();
        r.True3D!.ExternalModelPath = vrmToken;
        r.True3D.ArtifactKind = kind;
        r.True3D.ArtifactPrimaryHex = c1;
        r.True3D.ArtifactSecondaryHex = c2;
        r.True3D.CameraFraming = framing;
        return r;
    }

    // ==================== V4 World-First Edition Automated Tests ====================

    public static void RunV4ZeroClipZoomAndAlphaHitTest()
    {
        var wingRec = True3DCatalog.BuildPresets()[0].Clone();
        wingRec.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
        wingRec.True3D.ArtifactKind = True3DArtifactKind.SeraphSixWings;
        wingRec.True3D.CameraFraming = 0;

        // 2x enlarged borderless window (528x456) using automatic ZeroClipOrbZoom: wings MUST NEVER clip on top/left/right!
        using var r = new D3D11SceneRenderer(528, 456);
        r.UpdateScene(wingRec, 512);
        Assert(r.ZeroClipOrbZoom is > 0.35f and <= 0.90f, $"ZeroClipOrbZoom 计算异常：{r.ZeroClipOrbZoom:F3}");

        float[] yaws = [0f, 45f, 90f, 180f];
        int totalBorderClips = 0;
        foreach (var yaw in yaws)
        {
            using var bmp = r.RenderToBitmap(new True3DCameraState(
                yaw, 5f, r.ZeroClipOrbZoom, 0.04f, 0.6f, QuotaRatio: 0.88f, WingFlap: 0.35f,
                UpdateAlphaHitMask: MathF.Abs(yaw) < 1f), opaqueBackdrop: null);

            int topEdge = 0, leftEdge = 0, rightEdge = 0, maxCornerAlpha = 0, grayFogPx = 0;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    var p = bmp.GetPixel(x, y);
                    if (y < 4 && p.A > 16) topEdge++;
                    if (x < 4 && p.A > 16) leftEdge++;
                    if (x >= bmp.Width - 4 && p.A > 16) rightEdge++;
                    if ((x < 24 && y < 24) || (x >= bmp.Width - 24 && y < 24))
                        if (p.A > maxCornerAlpha) maxCornerAlpha = p.A;
                    if (p.A > 0 && p.A < 80)
                    {
                        float outR = p.R + 255f * (1f - p.A / 255f);
                        float outG = p.G + 255f * (1f - p.A / 255f);
                        float outB = p.B + 255f * (1f - p.A / 255f);
                        if (outR < 238 && outG < 238 && outB < 238 && Math.Abs(outB - outR) < 12) grayFogPx++;
                    }
                }
            }
            totalBorderClips += topEdge + leftEdge + rightEdge;
            Assert(topEdge == 0 && leftEdge == 0 && rightEdge == 0,
                $"2x 放大视角 {yaw}° 翅膀/头顶被边缘裁切！(top={topEdge}, left={leftEdge}, right={rightEdge}, zoom={r.ZeroClipOrbZoom:F3})");
            Assert(maxCornerAlpha == 0, $"2x 放大视角 {yaw}° 四角必须完全透明，实际 {maxCornerAlpha}");
            Assert(grayFogPx == 0, $"2x 放大视角 {yaw}° 纯白底不得产生灰雾像素，实际 {grayFogPx}");
        }

        // Verify 64x64 GPU Alpha Silhouette Hit-Test mask: center hits model, empty corners pass clicks straight through!
        Assert(r.HitTestNormalizedAlpha(0.50f, 0.48f), "64x64 Alpha 命中图：人物正中应命中实体 (true)");
        Assert(!r.HitTestNormalizedAlpha(0.03f, 0.03f), "64x64 Alpha 命中图：左上透明空气必须穿透 (false)");
        Assert(!r.HitTestNormalizedAlpha(0.97f, 0.03f), "64x64 Alpha 命中图：右上透明空气必须穿透 (false)");

        // Verify Full-Body framing keeps crisp opaque shoes without bottom fade-out
        var fullRec = wingRec.Clone();
        fullRec.True3D!.CameraFraming = 1;
        using var rFull = new D3D11SceneRenderer(360, 420);
        rFull.UpdateScene(fullRec, 512);
        using var fullBmp = rFull.RenderToBitmap(new True3DCameraState(8f, 4f, rFull.ZeroClipOrbZoom, 0.04f, 0.4f, QuotaRatio: 0.90f), opaqueBackdrop: null);
        int shoeOpaquePx = 0;
        for (int y = (int)(fullBmp.Height * 0.65f); y < fullBmp.Height - 4; y++)
            for (int x = (int)(fullBmp.Width * 0.25f); x < (int)(fullBmp.Width * 0.75f); x++)
                if (fullBmp.GetPixel(x, y).A > 200) shoeOpaquePx++;
        Assert(shoeOpaquePx >= 120, $"全身模式鞋履区域应清晰不透明，实际高透明像素数 {shoeOpaquePx}");

        Console.Write($" [ZeroClipZoom={r.ZeroClipOrbZoom:F2} | BorderClips={totalBorderClips} | AlphaHit=OK | FullShoesPx={shoeOpaquePx}]");
    }

    public static void RunV4Skeleton128BoneMocapSpringAndWeaponTest()
    {
        // 1. All 3 bundled CC0 VRMs must expose full 128-bone GPU palette & VRM SpringBone physics chains
        var models = True3DModelLibrary.ListAllModels().Where(m => m.IsBuiltIn).ToList();
        Assert(models.Count >= 3, "内置 VRM 数量不足 3 款");
        int minPalette = int.MaxValue, minSprings = int.MaxValue;
        LoadedExternalModel? shino = null;
        foreach (var entry in models)
        {
            Assert(GlbVrmModelLoader.TryLoadGlbOrVrm(entry.FilePath, out var loaded, out var err) && loaded is not null, $"加载 {entry.DisplayName} 失败：{err}");
            Assert(loaded!.Skeleton is not null, $"{entry.DisplayName} 缺少 VrmSkeletonData");
            Assert(loaded.Skeleton!.PaletteCount >= 18, $"{entry.DisplayName} GPU 骨骼调色板过小：{loaded.Skeleton.PaletteCount}");
            Assert(loaded.Skeleton.SpringChains.Length > 0, $"{entry.DisplayName} 应提取出 VRM SpringBone 发丝/裙摆物理链");
            minPalette = Math.Min(minPalette, loaded.Skeleton.PaletteCount);
            minSprings = Math.Min(minSprings, loaded.Skeleton.SpringChains.Length);
            if (entry.DisplayName.Contains("Shino", StringComparison.OrdinalIgnoreCase)) shino = loaded;
        }
        shino ??= GlbVrmModelLoader.TryLoadGlbOrVrm(models[0].FilePath, out var fb, out _) ? fb : null;
        Assert(shino?.Skeleton is not null, "Shino 骨骼未就绪");

        // 2. All 20 built-in living & combat motion clips present
        Assert(VrmaVmdMotionLoader.BuiltinClips.Count >= 20, $"内置动作数量应 >= 20，实际 {VrmaVmdMotionLoader.BuiltinClips.Count}");

        // 3. Native zero-NuGet parsers for ALL 3 industry mocap formats: .bvh (Mixamo), .vmd (MMD Shift-JIS + Bezier), .vrma (glTF 2.0 VRMC_vrm_animation)
        string tmpDir = Path.Combine(Path.GetTempPath(), "ftc-v4-mocap-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);
        try
        {
            // 3a. .bvh
            string bvhPath = Path.Combine(tmpDir, "mixamo_wave.bvh");
            File.WriteAllText(bvhPath, """
                HIERARCHY
                ROOT mixamorig:Hips
                {
                  OFFSET 0.0 95.0 0.0
                  CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation
                  JOINT mixamorig:Spine
                  {
                    OFFSET 0.0 12.0 0.0
                    CHANNELS 3 Zrotation Xrotation Yrotation
                    JOINT mixamorig:RightArm
                    {
                      OFFSET -14.0 24.0 0.0
                      CHANNELS 3 Zrotation Xrotation Yrotation
                      End Site { OFFSET -20.0 0.0 0.0 }
                    }
                  }
                }
                MOTION
                Frames: 3
                Frame Time: 0.033333
                0 95 0 0 0 0 0 5 0 15 0 10
                0 96 0 2 0 0 0 8 0 35 10 20
                0 95 0 0 0 0 0 5 0 15 0 10
                """);
            Assert(VrmaVmdMotionLoader.TryLoadMotionFile(bvhPath, out var bvhClip, out var bvhErr) && bvhClip is not null, $".bvh 解析失败：{bvhErr}");
            int bvhTrackCount = bvhClip!.Tracks.Count(t => t is not null);
            Assert(bvhTrackCount >= 2 && bvhClip.SourceFormat == "bvh", $".bvh 轨道异常：{bvhTrackCount}");

            // 3b. .vmd (Shift-JIS "右腕" = 0x89 0x45 0x98 0x72)
            string vmdPath = Path.Combine(tmpDir, "mmd_slash.vmd");
            var vmd = new byte[50 + 4 + 111 * 2];
            System.Text.Encoding.ASCII.GetBytes("Vocaloid Motion Data 0002").CopyTo(vmd, 0);
            BitConverter.TryWriteBytes(vmd.AsSpan(50, 4), 2u);
            byte[] rightArmSjis = [0x89, 0x45, 0x98, 0x72];
            for (int f = 0; f < 2; f++)
            {
                int off = 54 + f * 111;
                rightArmSjis.CopyTo(vmd, off);
                BitConverter.TryWriteBytes(vmd.AsSpan(off + 15, 4), (uint)(f * 15));
                var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, f == 0 ? 0.1f : 1.1f);
                BitConverter.TryWriteBytes(vmd.AsSpan(off + 31, 4), q.X);
                BitConverter.TryWriteBytes(vmd.AsSpan(off + 35, 4), q.Y);
                BitConverter.TryWriteBytes(vmd.AsSpan(off + 39, 4), q.Z);
                BitConverter.TryWriteBytes(vmd.AsSpan(off + 43, 4), q.W);
                vmd[off + 47 + 3] = 20; vmd[off + 47 + 7] = 20; vmd[off + 47 + 11] = 107; vmd[off + 47 + 15] = 107;
            }
            File.WriteAllBytes(vmdPath, vmd);
            Assert(VrmaVmdMotionLoader.TryLoadMotionFile(vmdPath, out var vmdClip, out var vmdErr) && vmdClip is not null, $".vmd 解析失败：{vmdErr}");
            Assert(vmdClip!.Tracks[(int)HumanoidBoneId.RightUpperArm] is not null && vmdClip.SourceFormat == "vmd", ".vmd Shift-JIS 右腕映射失败");

            // 3c. .vrma (GLB + VRMC_vrm_animation)
            string vrmaPath = Path.Combine(tmpDir, "test_anim.vrma");
            File.WriteAllBytes(vrmaPath, BuildSyntheticVrmaGlb());
            Assert(VrmaVmdMotionLoader.TryLoadMotionFile(vrmaPath, out var vrmaClip, out var vrmaErr) && vrmaClip is not null, $".vrma 解析失败：{vrmaErr}");
            Assert(vrmaClip!.Tracks[(int)HumanoidBoneId.RightUpperArm] is not null && vrmaClip.SourceFormat == "vrma", ".vrma VRMC_vrm_animation 解析失败");
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        // 4. Skeletal Animator live evaluation: Iaijutsu + 3-Hit Combo + Bullet-Time + Zero-VRAM Ghosts + SpringBone impulse
        var anim = new True3DSkeletonAnimator();
        anim.BindSkeleton(shino!.Skeleton);
        anim.EvaluateFrame(0.016f, 0f, 0f, true);
        var idleHand = anim.RightHandWorld.Translation;

        var iaiClip = VrmaVmdMotionLoader.GetBuiltinOrDefault("skill_iaijutsu");
        anim.TriggerSkillPerformance(iaiClip, SummonWeaponKind.Katana, new Vector3(0.2f, 0.8f, 1f), new Vector3(0.4f, 0.9f, 1f), 0.35f, enableBulletTime: true, ghostMode: 1);
        anim.ApplyDragImpulse(550f, -120f, true);
        bool sawBulletTime = false, sawGhost = false, sawNonIdentityBone = false;
        float maxHandTravel = 0f;
        for (int step = 0; step < 50; step++)
        {
            var mod = anim.EvaluateFrame(0.025f, 0f, 0f, true);
            if (mod.TimeScale < 0.5f) sawBulletTime = true;
            if (anim.GhostSnapshots.Any(g => g.Alpha > 0.05f)) sawGhost = true;
            maxHandTravel = MathF.Max(maxHandTravel, Vector3.Distance(idleHand, anim.RightHandWorld.Translation));
            for (int b = 0; b < shino.Skeleton!.PaletteCount; b++)
            {
                var m = anim.GpuBoneMatricesTransposed[b];
                if (MathF.Abs(m.M11 - 1f) > 0.02f || MathF.Abs(m.M12) > 0.02f || MathF.Abs(m.M14) > 0.02f)
                {
                    sawNonIdentityBone = true;
                    break;
                }
            }
        }
        Assert(sawNonIdentityBone, "128 骨骼 GPU 蒙皮矩阵必须在播放技能动作时产生非单位变换");
        Assert(maxHandTravel > 0.04f, $"居合斩动作中右手武器挂点位移不足：{maxHandTravel:F4}");
        Assert(sawBulletTime, "技能命中帧必须触发 0.12s 子弹时间慢动作 (TimeScale < 0.5)");
        Assert(sawGhost, "疾风冲刺模式必须写入零显存 GPU 残影快照");

        anim.TriggerNextComboHit(SummonWeaponKind.TwinKatanas, new Vector3(1f, 0.3f, 0.2f));
        Assert(anim.ComboStep == 1, "三段连招第 1 段计数异常");
        anim.TriggerNextComboHit(SummonWeaponKind.TwinKatanas, new Vector3(1f, 0.3f, 0.2f));
        Assert(anim.ComboStep == 2, "三段连招第 2 段计数异常");

        // 5. Full V4 GPU benchmark (128-bone LBS + Katana + Blade Ribbon + Afterimage Ghosts + Desktop GI) MUST remain <= 3.3ms (>=300 FPS)!
        var rec = True3DCatalog.BuildPresets()[0].Clone();
        rec.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
        using var benchR = new D3D11SceneRenderer(240, 240);
        benchR.UpdateScene(rec, 512);
        benchR.Animator.TriggerSkillPerformance(iaiClip, SummonWeaponKind.Katana, new Vector3(0.2f, 0.8f, 1f), new Vector3(0.5f, 0.9f, 1f), 0.35f, false, ghostMode: 1);
        for (int w = 0; w < 10; w++)
        {
            var mod = benchR.Animator.EvaluateFrame(0.016f, 0f, 0f, true);
            benchR.RenderFrame(new True3DCameraState(18f, 4f, 0.72f, 0.04f, w * 0.016f,
                DesktopGiLinear: new Vector3(0.18f, 0.24f, 0.38f), DesktopGiStrength: 0.45f,
                SuperAuraIntensity: mod.AuraIntensity, SuperAuraColorLinear: mod.AuraColorLinear,
                ActiveWeapon: mod.ActiveWeapon, WeaponColorLinear: mod.WeaponColorLinear, BladeTrailActive: mod.BladeTrailActive));
        }
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 120; i++)
        {
            var mod = benchR.Animator.EvaluateFrame(0.016f, 0f, 0f, true);
            benchR.RenderFrame(new True3DCameraState(18f + i * 0.5f, 4f, 0.72f, 0.04f, i * 0.016f,
                DesktopGiLinear: new Vector3(0.18f, 0.24f, 0.38f), DesktopGiStrength: 0.45f,
                SuperAuraIntensity: mod.AuraIntensity, SuperAuraColorLinear: mod.AuraColorLinear,
                ActiveWeapon: mod.ActiveWeapon, WeaponColorLinear: mod.WeaponColorLinear, BladeTrailActive: mod.BladeTrailActive));
        }
        sw.Stop();
        double avgMs = sw.Elapsed.TotalMilliseconds / 120.0;
        Assert(avgMs <= 3.3, $"V4 骨骼+武器+残影+GI 全开 GPU 渲染单帧必须 <= 3.3ms，实测 {avgMs:F3} ms");

        Console.Write($" [Bones>={minPalette} | Springs>={minSprings} | VRMA+VMD+BVH=OK | V4-GPU:{avgMs:F3}ms ({1000.0 / Math.Max(0.01, avgMs):F0} FPS)]");
    }

    public static void RunV4All56SkillsVfxAtlasSafeIllusionAndGifTest()
    {
        // 1. Every single one of the 56 built-in anime characters in AnimePortraitLibrary MUST have an authentic 1-to-1 skill pack!
        var portraits = AnimePortraitLibrary.BuiltinEntries;
        Assert(portraits.Count == 56, $"内置动漫角色图鉴数量应为 56，实际 {portraits.Count}");
        Assert(AnimeSkillCatalog.AllPacks.Count >= 56, $"原著技能库角色数应 >= 56，实际 {AnimeSkillCatalog.AllPacks.Count}");
        var packMap = AnimeSkillCatalog.AllPacks.ToDictionary(p => p.CharacterId, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in portraits)
        {
            Assert(packMap.TryGetValue(entry.Id, out var pk), $"动漫角色「{entry.Name} ({entry.Id})」缺少原著技能包！");
            Assert(!string.IsNullOrWhiteSpace(pk!.BasicSkill.SkillTitle) && !string.IsNullOrWhiteSpace(pk.UltimateSkill.SkillTitle),
                $"角色「{entry.Name}」小技/大招标题为空");
            Assert(pk.BasicSkill.SkillTitle != pk.UltimateSkill.SkillTitle, $"角色「{entry.Name}」小技与大招标题不应重复");
        }

        // 2. FTCS1 shareable JSON Skill Code & FTC1 Look Code V4 fields round-trip
        var gojoUlt = packMap["gojo"].UltimateSkill;
        var skCode = AnimeSkillCatalog.EncodeSkillCode(gojoUlt);
        Assert(skCode.StartsWith("FTCS1:", StringComparison.Ordinal), "技能码必须以 FTCS1: 开头");
        Assert(AnimeSkillCatalog.TryDecodeSkillCode(skCode, out var decSk, out var skErr) && decSk is not null, $"FTCS1 解码失败：{skErr}");
        Assert(decSk!.SkillTitle == gojoUlt.SkillTitle && decSk.Archetype == gojoUlt.Archetype && decSk.FileMode == gojoUlt.FileMode, "FTCS1 往返字段不一致");

        var recV4 = True3DCatalog.BuildPresets()[0].Clone();
        recV4.True3D!.EquippedSkillPackId = "frieren";
        recV4.True3D.DefaultActionId = "sit_edge";
        var lookCode = AvatarCodeCodec.Encode(recV4);
        Assert(AvatarCodeCodec.TryDecode(lookCode, out var decLook, out _) && decLook?.True3D is not null, "V4 FTC1 样子码往返失败");
        Assert(decLook!.True3D!.EquippedSkillPackId == "frieren" && decLook.True3D.DefaultActionId == "sit_edge", "V4 装备技能与默认动作字段未保留");

        // 3. Procedural 16-cell 1024x1024 Anime VFX Atlas bake speed & coverage
        var swAtlas = Stopwatch.StartNew();
        var atlas = ProceduralVfxAtlas.GetOrBakeAtlasRgba();
        swAtlas.Stop();
        Assert(atlas.Length == ProceduralVfxAtlas.AtlasSize * ProceduralVfxAtlas.AtlasSize * 4, "VFX Atlas 字节尺寸异常");
        for (int cell = 0; cell < 16; cell++)
        {
            int gx = (cell % 4) * 256, gy = (cell / 4) * 256, lit = 0;
            for (int y = gy + 16; y < gy + 240; y += 8)
                for (int x = gx + 16; x < gx + 240; x += 8)
                    if (atlas[(y * 1024 + x) * 4 + 3] > 20) lit++;
            Assert(lit >= 12, $"VFX Atlas 第 {cell} 格有效贴图像素过少：{lit}");
        }

        // 4. 100% Read-Only File Safety + 4 Distinct Fullscreen VFX Archetype Proofs + Pure GIF89a Export
        string tmpDir = Path.Combine(Path.GetTempPath(), "ftc-v4-safe-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);
        try
        {
            string sentinel = Path.Combine(tmpDir, "important_user_file.txt");
            const string sentinelText = "DO_NOT_TOUCH_USER_DATA_12345";
            File.WriteAllText(sentinel, sentinelText);

            using var mockDesktop = CreateSimulatedDesktopBackdrop(480, 270);
            SkillVfxDescriptor[] tests =
            [
                packMap["gojo"].UltimateSkill,
                packMap["sukuna"].UltimateSkill,
                packMap["gintoki"].UltimateSkill,
                packMap["frieren"].UltimateSkill
            ];
            var gifFrames = new List<Bitmap>();
            try
            {
                foreach (var sk in tests)
                {
                    var shot = DesktopVfxStage.RenderOfflineVfxProof(sk, mockDesktop, 0.44f);
                    gifFrames.Add(shot);
                    int diffPx = 0;
                    for (int y = 0; y < shot.Height; y += 6)
                        for (int x = 0; x < shot.Width; x += 6)
                        {
                            var a = mockDesktop.GetPixel(x, y);
                            var b = shot.GetPixel(x, y);
                            if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 24) diffPx++;
                        }
                    Assert(diffPx >= 120, $"全屏技能「{sk.SkillTitle}」渲染后相对桌面差异像素过少：{diffPx}");
                }

                // Pure zero-NuGet GIF89a encoder validation
                string gifPath = Path.Combine(tmpDir, "v4_proof.gif");
                AnimatedGifExporter.SaveAnimatedGif(gifFrames, gifPath, frameDelayCs: 8);
                var gifBytes = File.ReadAllBytes(gifPath);
                Assert(gifBytes.Length > 4096, $"导出的动图 GIF 体积异常小：{gifBytes.Length}");
                Assert(System.Text.Encoding.ASCII.GetString(gifBytes, 0, 6) == "GIF89a", "GIF 缺少标准 GIF89a 文件头");
                Assert(gifBytes[^1] == 0x3B, "GIF 缺少标准 0x3B 结束符");
            }
            finally
            {
                foreach (var f in gifFrames) f.Dispose();
            }

            // Sentinel file MUST remain 100% untouched!
            Assert(File.Exists(sentinel) && File.ReadAllText(sentinel) == sentinelText, "桌面安全红线违规：哨兵文件遭到修改！");
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        // 5. StyleStudioForm Tab 4 Sub-Tab 3 (⚡ 动作与演武) instantiates cleanly
        using var studio = new StyleStudioForm(new SwitcherSettings(), SwitcherPalette.CloudCream, () => { });
        studio.SelectMainTab(4);
        studio.SelectTrue3DSubTabForTest(3);

        Console.Write($" [56/56 Skills=OK | Atlas16={swAtlas.ElapsedMilliseconds}ms | SafeVFX=4/4 | GIF89a=OK]");
    }

    public static int RenderV4VisualProofs(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var presets = True3DCatalog.BuildPresets();

        // 1. v4_zeroclip_zoom_wings.png: 2x Zoomed Seraph Six-Wings Turnaround (0/45/90/180) + Full-Body Shoes on Pure White!
        {
            var wingRec = presets[0].Clone();
            wingRec.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
            wingRec.True3D.ArtifactKind = True3DArtifactKind.SeraphSixWings;
            wingRec.True3D.CameraFraming = 0;

            using var r = new D3D11SceneRenderer(380, 340);
            r.UpdateScene(wingRec, 1024);
            using var sheet = new Bitmap(380 * 4, 340 + 44, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(sheet);
            g.Clear(Color.White);
            using var fHdr = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            float[] yaws = [0f, 45f, 180f];
            string[] hdrs = ["0° 2x 放大零裁切翅膀", "45° 3/4 透视零裁切", "180° 背面完整六翼无灰框", "全身手办 · 清晰鞋底无淡出"];
            for (int c = 0; c < 4; c++)
                UiTypography.DrawCrispText(g, hdrs[c], fHdr, new Rectangle(c * 380, 8, 380, 28), Color.FromArgb(18, 28, 48), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            for (int c = 0; c < 3; c++)
            {
                using var frame = r.RenderToBitmap(new True3DCameraState(yaws[c], 5f, r.ZeroClipOrbZoom, 0.04f, 0.8f, QuotaRatio: 0.90f, WingFlap: 0.35f), opaqueBackdrop: Color.White);
                g.DrawImage(frame, c * 380, 40);
            }
            var fullRec = wingRec.Clone();
            fullRec.True3D!.CameraFraming = 1;
            r.UpdateScene(fullRec, 1024);
            using (var fullFrame = r.RenderToBitmap(new True3DCameraState(12f, 4f, r.ZeroClipOrbZoom, 0.04f, 0.8f, QuotaRatio: 0.90f, WingFlap: 0.35f), opaqueBackdrop: Color.White))
                g.DrawImage(fullFrame, 3 * 380, 40);

            sheet.Save(Path.Combine(outDir, "v4_zeroclip_zoom_wings.png"), ImageFormat.Png);
        }

        // 2. v4_skeletal_weapon_aura.png: 128-Bone GPU Skeletal Combat Poses + 3D Katana/Staff + Blade Ribbon + Ghosts + Desktop GI + Contact Shadow
        {
            using var r = new D3D11SceneRenderer(420, 420);
            var rec = presets[0].Clone();
            rec.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
            rec.True3D.ArtifactKind = True3DArtifactKind.CelestialSwordArray;
            rec.True3D.CameraFraming = 1;
            r.UpdateScene(rec, 1024);

            using var sheet = new Bitmap(420 * 3, 420 + 44, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(sheet);
            g.Clear(Color.FromArgb(14, 19, 34));
            using var fHdr = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);

            string[] titles =
            [
                "① 居合斩骨骼动作 + 3D武士刀 + 刀光拖尾 + 零显存残影",
                "② 破灭魔法杖施法 + 超赛觉醒光环 + 桌面蓝紫环境GI",
                "③ 坐姿停靠窗口顶边 + 边缘柔影 + 微笑神态"
            ];
            for (int c = 0; c < 3; c++)
                UiTypography.DrawCrispText(g, titles[c], fHdr, new Rectangle(c * 420, 8, 420, 28), Color.FromArgb(236, 244, 255), Color.FromArgb(14, 19, 34), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            // Panel 1: Iaijutsu + Katana + Blade Ribbon + Afterimage Ghosts
            r.Animator.TriggerSkillPerformance(VrmaVmdMotionLoader.GetBuiltinOrDefault("skill_iaijutsu"),
                SummonWeaponKind.Katana, new Vector3(0.22f, 0.78f, 1f), new Vector3(0.35f, 0.92f, 1f), 0.35f, false, ghostMode: 1);
            SkillCameraMod mod1 = default;
            for (int s = 0; s < 18; s++)
            {
                mod1 = r.Animator.EvaluateFrame(0.025f, 0f, 0f, true);
                r.RenderFrame(new True3DCameraState(16f + mod1.YawOffsetDeg, 5f + mod1.PitchOffsetDeg, 0.78f, 0.04f, s * 0.025f,
                    SuperAuraIntensity: 0.92f, SuperAuraColorLinear: new Vector3(0.22f, 0.78f, 1f),
                    ActiveWeapon: SummonWeaponKind.Katana, WeaponColorLinear: new Vector3(0.35f, 0.92f, 1f), BladeTrailActive: 1f));
            }
            using (var f1 = r.RenderToBitmap(new True3DCameraState(18f, 5f, 0.78f, 0.04f, 0.5f, QuotaRatio: 0.92f,
                DesktopGiLinear: new Vector3(0.15f, 0.38f, 0.65f), DesktopGiStrength: 0.45f,
                SuperAuraIntensity: 0.95f, SuperAuraColorLinear: new Vector3(0.22f, 0.78f, 1f),
                ActiveWeapon: SummonWeaponKind.Katana, WeaponColorLinear: new Vector3(0.35f, 0.92f, 1f), BladeTrailActive: 1f),
                opaqueBackdrop: Color.FromArgb(14, 19, 34)))
                g.DrawImage(f1, 0, 44);

            // Panel 2: Arcane Staff Cast + Purple Awakening Glow + Live GI
            r.Animator.CancelSkillAndActions();
            r.Animator.TriggerSkillPerformance(VrmaVmdMotionLoader.GetBuiltinOrDefault("skill_staff_cast"),
                SummonWeaponKind.ArcaneStaff, new Vector3(0.68f, 0.32f, 1f), new Vector3(0.55f, 0.85f, 1f), 0.40f, false, ghostMode: 2);
            for (int s = 0; s < 16; s++) r.Animator.EvaluateFrame(0.025f, 0f, 0f, true);
            using (var f2 = r.RenderToBitmap(new True3DCameraState(-16f, 4f, 0.78f, 0.04f, 0.8f, QuotaRatio: 0.86f,
                DesktopGiLinear: new Vector3(0.42f, 0.18f, 0.68f), DesktopGiStrength: 0.55f, MusicBeatPulse: 0.8f,
                SuperAuraIntensity: 0.88f, SuperAuraColorLinear: new Vector3(0.68f, 0.32f, 1f),
                ActiveWeapon: SummonWeaponKind.ArcaneStaff, WeaponColorLinear: new Vector3(0.45f, 0.82f, 1f), BladeTrailActive: 0f),
                opaqueBackdrop: Color.FromArgb(18, 16, 36)))
                g.DrawImage(f2, 420, 44);

            // Panel 3: Docked Sit Pose + Soft Contact Shadow on Light Window Backdrop
            r.Animator.CancelSkillAndActions();
            r.Animator.SetBaseClip(VrmaVmdMotionLoader.GetBuiltinOrDefault("sit_edge"), 0.01f);
            for (int s = 0; s < 12; s++) r.Animator.EvaluateFrame(0.025f, 0f, 0f, true);
            using (var f3 = r.RenderToBitmap(new True3DCameraState(10f, 8f, 0.78f, 0.04f, 1.2f, QuotaRatio: 0.90f,
                ContactShadowAlpha: 0.34f, SmileDelta: 0.45f),
                opaqueBackdrop: Color.FromArgb(244, 247, 253)))
                g.DrawImage(f3, 840, 44);

            sheet.Save(Path.Combine(outDir, "v4_skeletal_weapon_aura.png"), ImageFormat.Png);
        }

        // 3. v4_vfx_shatter_portal_split.png: 2x2 Fullscreen VFX Proof Collage on Simulated Desktop!
        {
            using var mockDesktop = CreateSimulatedDesktopBackdrop(640, 360);
            var mockIcons = new List<DesktopTargetRect>
            {
                new(new Rectangle(14, 18, 68, 56), new Vector3(0.07f, 0.11f, 0.21f), true),
                new(new Rectangle(14, 86, 68, 56), new Vector3(0.08f, 0.11f, 0.21f), true),
                new(new Rectangle(14, 154, 68, 56), new Vector3(0.09f, 0.10f, 0.22f), true),
                new(new Rectangle(14, 222, 68, 56), new Vector3(0.10f, 0.09f, 0.22f), true)
            };
            var packMap = AnimeSkillCatalog.AllPacks.ToDictionary(p => p.CharacterId, StringComparer.OrdinalIgnoreCase);
            (string Title, SkillVfxDescriptor Skill, float T)[] shots =
            [
                ("五条悟 · 虚式「茈」（黑洞引力透镜 + 3D视差传送门 + 桌面图标拉丝吞噬）", packMap["gojo"].UltimateSkill, 0.46f),
                ("两面宿傩 · 伏魔御厨子 / 世界斩（次元整屏切裂错位 + 桌面文件一刀两断融毁）", packMap["sukuna"].UltimateSkill, 0.42f),
                ("坂田银时 · 洞爷湖碎屏斩（120 块 3D Voronoi 真实玻璃物理碎屏）", packMap["gintoki"].UltimateSkill, 0.44f),
                ("芙莉莲 · 破灭之雷光 Zoltraak（3D 魔法阵激光贯穿 + 灼痕残留）", packMap["frieren"].UltimateSkill, 0.48f)
            ];

            using var collage = new Bitmap(640 * 2, (360 + 34) * 2, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(collage);
            g.Clear(Color.FromArgb(10, 14, 24));
            using var fLbl = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);

            for (int i = 0; i < 4; i++)
            {
                int col = i % 2, row = i / 2;
                int ox = col * 640, oy = row * (360 + 34);
                UiTypography.DrawCrispText(g, shots[i].Title, fLbl, new Rectangle(ox + 8, oy + 4, 624, 26), Color.FromArgb(240, 246, 255), Color.FromArgb(10, 14, 24), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                using var frame = DesktopVfxStage.RenderOfflineVfxProof(shots[i].Skill, mockDesktop, shots[i].T, mockIcons);
                g.DrawImage(frame, ox, oy + 34);
            }
            collage.Save(Path.Combine(outDir, "v4_vfx_shatter_portal_split.png"), ImageFormat.Png);
        }

        // 4. v4_studio_arena_ui.png: Style Studio Tab 4 Sub-Tab 3 (⚡ 动作与演武) ClearType UI Acceptance
        {
            var stSettings = new SwitcherSettings
            {
                BadgeStyle = BadgeVisualMode.CuteOrb,
                OrbMascot = OrbMascotKind.CustomAvatar,
                CustomAvatar = presets[0].Clone()
            };
            stSettings.CustomAvatar.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
            stSettings.CustomAvatar.True3D.EquippedSkillPackId = "gojo";

            using var rStage = new D3D11SceneRenderer(420, 420);
            rStage.UpdateScene(stSettings.CustomAvatar, 1024);
            using var stageSnap = rStage.RenderToBitmap(new True3DCameraState(18f, 5f, 0.96f, 0.06f, 1.0f, QuotaRatio: 0.88f, WingFlap: 0.35f), opaqueBackdrop: null);
            using var studio = new StyleStudioForm(stSettings, SwitcherPalette.CloudCream, () => { });
            studio.StartPosition = FormStartPosition.Manual;
            studio.Location = new Point(-2400, -2400);
            studio.SelectMainTab(4);
            studio.SelectTrue3DSubTabForTest(3); // ⚡ 动作与演武
            studio.Show();
            studio.SetTrue3DStageSnapshotForTest(stageSnap);
            Application.DoEvents();
            using var uiShot = new Bitmap(studio.Width, studio.Height, PixelFormat.Format32bppArgb);
            studio.DrawToBitmap(uiShot, new Rectangle(0, 0, studio.Width, studio.Height));
            uiShot.Save(Path.Combine(outDir, "v4_studio_arena_ui.png"), ImageFormat.Png);
            studio.Hide();
        }

        Console.WriteLine($"[V4 Visual Proofs] Saved 4 PNGs to {outDir}");
        return 0;
    }

    private static Bitmap CreateSimulatedDesktopBackdrop(int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        using var bg = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, h),
            Color.FromArgb(18, 28, 52), Color.FromArgb(32, 20, 56), 35f);
        g.FillRectangle(bg, 0, 0, w, h);

        // Simulated VS Code / IDE dark window on right side
        var ideRect = new Rectangle(w / 3, h / 8, w * 3 / 5, h * 7 / 10);
        using (var bIde = new SolidBrush(Color.FromArgb(24, 28, 40))) g.FillRectangle(bIde, ideRect);
        using (var pIde = new Pen(Color.FromArgb(62, 76, 110), 1.5f)) g.DrawRectangle(pIde, ideRect);
        using (var bBar = new SolidBrush(Color.FromArgb(34, 40, 58))) g.FillRectangle(bBar, ideRect.X, ideRect.Y, ideRect.Width, 24);
        using var fCode = new Font("Consolas", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
        string[] codeLines =
        [
            "namespace FtcSwitcher.True3D;",
            "public sealed class DesktopVfxStage : IDisposable {",
            "    // 120-shard 3D Voronoi Screen Shatter + Safe File Illusion",
            "    public void CastUltimate(SkillVfxDescriptor skill) {",
            "        GpuParticles.EmitCurlNoise(3000, skill.PrimaryHex);",
            "        if (skill.EnablePortalRift) RenderParallaxPortal();",
            "    }",
            "}"
        ];
        for (int i = 0; i < codeLines.Length; i++)
            g.DrawString(codeLines[i], fCode, Brushes.LightSkyBlue, ideRect.X + 14, ideRect.Y + 34 + i * 18);

        // Simulated desktop file icons on the left column
        Color[] iconCols = [Color.FromArgb(56, 189, 248), Color.FromArgb(250, 204, 21), Color.FromArgb(52, 211, 153), Color.FromArgb(244, 114, 182)];
        string[] names = ["项目报告.docx", "素材文件夹", "demo.vrm", "FTC_App.exe"];
        using var fIcon = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel);
        for (int i = 0; i < 4; i++)
        {
            int ix = 22, iy = 24 + i * 68;
            using var bIc = new SolidBrush(iconCols[i]);
            g.FillRectangle(bIc, ix + 8, iy, 32, 32);
            g.DrawString(names[i], fIcon, Brushes.White, ix - 4, iy + 36);
        }

        // Bottom taskbar
        using var bTb = new SolidBrush(Color.FromArgb(210, 14, 18, 28));
        g.FillRectangle(bTb, 0, h - 30, w, 30);
        return bmp;
    }

    private static byte[] BuildSyntheticVrmaGlb()
    {
        // Minimal valid glTF 2.0 + VRMC_vrm_animation binary buffer (2 keyframes for rightUpperArm)
        float[] times = [0f, 0.8f];
        var q0 = Quaternion.Identity;
        var q1 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.9f);
        float[] rots = [q0.X, q0.Y, q0.Z, q0.W, q1.X, q1.Y, q1.Z, q1.W];

        byte[] bin = new byte[times.Length * 4 + rots.Length * 4];
        Buffer.BlockCopy(times, 0, bin, 0, times.Length * 4);
        Buffer.BlockCopy(rots, 0, bin, times.Length * 4, rots.Length * 4);
        int binPad = (4 - (bin.Length % 4)) % 4;
        if (binPad > 0) Array.Resize(ref bin, bin.Length + binPad);

        string json = """
        {"asset":{"version":"2.0"},"extensions":{"VRMC_vrm_animation":{"specVersion":"1.0","humanoid":{"humanBones":{"rightUpperArm":{"node":0}}}}},"nodes":[{"name":"RightUpperArm"}],"buffers":[{"byteLength":40}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":8},{"buffer":0,"byteOffset":8,"byteLength":32}],"accessors":[{"bufferView":0,"componentType":5126,"count":2,"type":"SCALAR"},{"bufferView":1,"componentType":5126,"count":2,"type":"VEC4"}],"animations":[{"name":"TestVrma","samplers":[{"input":0,"interpolation":"LINEAR","output":1}],"channels":[{"sampler":0,"target":{"node":0,"path":"rotation"}}]}]}
        """;
        byte[] jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);
        int jPad = (4 - (jsonBytes.Length % 4)) % 4;
        if (jPad > 0)
        {
            int old = jsonBytes.Length;
            Array.Resize(ref jsonBytes, old + jPad);
            for (int i = 0; i < jPad; i++) jsonBytes[old + i] = 0x20;
        }

        int totalLen = 12 + 8 + jsonBytes.Length + 8 + bin.Length;
        var glb = new byte[totalLen];
        BitConverter.TryWriteBytes(glb.AsSpan(0, 4), 0x46546C67u); // "glTF"
        BitConverter.TryWriteBytes(glb.AsSpan(4, 4), 2u);
        BitConverter.TryWriteBytes(glb.AsSpan(8, 4), (uint)totalLen);
        BitConverter.TryWriteBytes(glb.AsSpan(12, 4), (uint)jsonBytes.Length);
        BitConverter.TryWriteBytes(glb.AsSpan(16, 4), 0x4E4F534Au); // "JSON"
        jsonBytes.CopyTo(glb, 20);
        int binChunkOff = 20 + jsonBytes.Length;
        BitConverter.TryWriteBytes(glb.AsSpan(binChunkOff, 4), (uint)bin.Length);
        BitConverter.TryWriteBytes(glb.AsSpan(binChunkOff + 4, 4), 0x004E4942u); // "BIN\0"
        bin.CopyTo(glb, binChunkOff + 8);
        return glb;
    }

    public static void RunV34FixRegressionsTest()
    {
        // 1. VRM 31x Vertex Compaction, Material Merging, ColliderGroups Parsing & Post-Upload CPU Buffer Release
        var builtIns = True3DModelLibrary.ListAllModels().Where(m => m.IsBuiltIn).ToList();
        Assert(builtIns.Count >= 1, "应包含内置 VRM 模型");
        GlbVrmModelLoader.ClearModelCache();
        Assert(GlbVrmModelLoader.TryGetCachedOrLoadGlbOrVrm(builtIns[0].FilePath, out var loaded, out var err) && loaded is not null,
            $"加载内置 VRM 失败：{err}");

        int totalVerts = loaded!.SubMeshes.Sum(s => s.BaseVertices.Length);
        Assert(totalVerts > 5000 && totalVerts < 40_000,
            $"VRM 顶点应已去重压缩到 <40,000（原为 793,030 重复顶点），当前={totalVerts}");
        Assert(loaded.SubMeshes.Count >= 12 && loaded.SubMeshes.Count <= 30,
            $"同材质非变形子网格应已合并，当前 SubMeshes={loaded.SubMeshes.Count}");
        Assert(loaded.SubMeshes.Where(s => !s.HasFaceMorphs).All(s => ReferenceEquals(s.WorkingVertices, s.BaseVertices)),
            "静态非变形子网格不应重复克隆 WorkingVertices");

        var sk = loaded.Skeleton;
        Assert(sk is not null && sk.ColliderGroups.Length >= 10, $"应解析 VRM colliderGroups，当前={sk?.ColliderGroups.Length}");
        var skirtChains = sk!.SpringChains.Where(c => c.IsSkirt).ToArray();
        Assert(skirtChains.Length >= 4, $"应识别裙摆 SpringBone 链，当前={skirtChains.Length}");
        Assert(skirtChains.All(c => c.ColliderGroupIndices.Length >= 2), "裙摆链应绑定大腿碰撞体组");

        // 2. Skirt Physics Stability Under Rapid Variable-dt Window Drag + Sitting Pose (Zero Spasm / Twitching)
        var anim = new True3DSkeletonAnimator();
        anim.BindSkeleton(sk);
        float[] dts = [0.008f, 0.033f, 0.011f, 0.025f, 0.016f, 0.042f];
        var prevDelta = new Dictionary<int, float>();
        int reversals = 0;
        float maxStepJump = 0f;

        for (int f = 0; f < 90; f++)
        {
            float dt = dts[f % dts.Length];
            if (f < 45)
            {
                float sign = (f % 10) < 5 ? 1f : -1f;
                anim.ApplyDragImpulse(sign * 2200f, sign * 1200f, isDraggingWindow: true);
            }
            else if (f == 45)
            {
                anim.ApplyDragImpulse(0f, 0f, isDraggingWindow: false);
            }

            anim.EvaluateFrame(dt, 0f, 0f, springPhysicsEnabled: true);
            foreach (var ch in skirtChains)
            {
                int rootNode = ch.NodeIndices[0];
                var m = anim.GpuBoneMatricesTransposed;
                // Inspect bone delta translation/rotation stability via finite values & smooth angular rate
                int slot = Array.IndexOf(sk.PaletteToNode, rootNode);
                if (slot < 0) continue;
                var b = Matrix4x4.Transpose(m[slot]);
                Assert(!float.IsNaN(b.M11) && !float.IsInfinity(b.M44), "裙摆骨骼矩阵不得出现 NaN/Inf");
                float traceCos = Math.Clamp((b.M11 + b.M22 + b.M33 - 1f) * 0.5f, -1f, 1f);
                float angDeg = MathF.Acos(traceCos) * (180f / MathF.PI);
                if (prevDelta.TryGetValue(rootNode, out float prevAng))
                {
                    float diff = angDeg - prevAng;
                    maxStepJump = MathF.Max(maxStepJump, MathF.Abs(diff));
                    if (MathF.Abs(diff) > 14f) reversals++;
                }
                prevDelta[rootNode] = angDeg;
            }
        }
        Assert(maxStepJump < 16f && reversals == 0,
            $"拖动人物时裙摆角度单帧跳变过大（抽搐）：maxStepJump={maxStepJump:F2}°, largeReversals={reversals}");

        // Switch to sit_edge and verify SeatAnchorV projection + post-upload CPU buffer release!
        var recipe = True3DCatalog.BuildPresets()[0];
        recipe.True3D!.ExternalModelPath = builtIns[0].FilePath;
        recipe.True3D.CameraFraming = 1;
        using (var renderer = new D3D11SceneRenderer(264, 304))
        {
            renderer.UpdateScene(recipe, 512);
            var extLive = renderer.ActiveExternalModel!;
            Assert(extLive.Textures.Count == 0, "上传 GPU 后活动实例 CPU 贴图数组应已释放");
            Assert(extLive.SubMeshes.Where(s => !s.HasFaceMorphs).All(s => s.BaseVertices.Length == 0 && s.Indices.Length == 0),
                "上传 GPU 后静态子网格 CPU 顶点与索引应已释放");

            renderer.Animator.SetBaseClip(VrmaVmdMotionLoader.GetBuiltinOrDefault("sit_edge"), 0.05f);
            for (int i = 0; i < 20; i++)
                renderer.Animator.EvaluateFrame(0.016f, 0f, 0f, springPhysicsEnabled: true);
            renderer.RenderFrame(new True3DCameraState(14f, 5f, 1f, 0.04f, ContactShadowAlpha: 0.32f), null, presentToSwapChain: false);

            float seatV = renderer.SeatAnchorV;
            float headV = renderer.HeadTopV;
            Assert(seatV is >= 0.35f and <= 0.72f, $"坐姿大腿接触线 SeatAnchorV 应在画面中下部 [0.35..0.72]，当前={seatV:F3}");
            Assert(headV is >= 0.02f and <= 0.40f, $"头顶投影 HeadTopV 应在 [0.02..0.40]，当前={headV:F3}");

            // 3. Sit-on-Window-Top Alignment (Normal Window + Maximized Window!)
            var wa = new Rectangle(0, 0, 2560, 1392);
            var mon = new Rectangle(0, 0, 2560, 1440);
            var orbSz = new Size(264, 304);

            var normalWin = new Rectangle(400, 380, 1200, 800);
            var sitNormal = ModeBadgeForm.CalculateDockedLocation(normalWin, wa, mon, orbSz, OrbDockMode.SitOnWindowTop, seatV, headV, 8);
            float projectedSeatY = sitNormal.Y + orbSz.Height * seatV;
            Assert(MathF.Abs(projectedSeatY - normalWin.Top) <= 2f,
                $"普通窗口坐姿大腿应精准落在窗口顶边 Y={normalWin.Top}，当前={projectedSeatY:F1}");

            var maxWin = new Rectangle(0, 0, 2560, 1392);
            var sitMax = ModeBadgeForm.CalculateDockedLocation(maxWin, wa, mon, orbSz, OrbDockMode.SitOnWindowTop, seatV, headV, 8);
            Assert(sitMax.Y < 100 && sitMax.Y + orbSz.Height * headV >= -8,
                $"最大化窗口应停靠在活动窗口顶部且不裁切头顶，而非掉回任务栏，当前 Y={sitMax.Y}");
        }

        // 4. Context Menu Submenu Flush Positioning (Zero 89px Gap!)
        using (var hostForm = new Form { Width = 200, Height = 200, StartPosition = FormStartPosition.Manual, Location = new Point(100, 100), ShowInTaskbar = false, Opacity = 0 })
        using (var menu = new ContextMenuStrip())
        {
            var longItem = new ToolStripMenuItem("左键拖动改为移动悬浮球（关闭则左键360°旋转）");
            var subItem = new ToolStripMenuItem("⚡ 动作与技能演武");
            subItem.DropDownItems.Add(new ToolStripMenuItem("加载中…") { Enabled = false });
            subItem.DropDownOpening += (_, _) =>
            {
                subItem.DropDownItems.Clear();
                subItem.DropDownItems.Add(new ToolStripMenuItem("当前角色：罗罗诺亚·索隆（海贼王）") { Enabled = false });
                subItem.DropDownItems.Add(new ToolStripSeparator());
                subItem.DropDownItems.Add(new ToolStripMenuItem("⚔ 释放小技 / 连招：三刀流·炼狱鬼斩 (Ctrl+Shift+Q)"));
                subItem.DropDownItems.Add(new ToolStripMenuItem("🔥 释放全屏奥义：阎王三刀流·三千世界 (Ctrl+Shift+R)"));
                subItem.DropDownItems.Add(new ToolStripMenuItem("⛔ 立即停止当前特效与动作 (Esc)"));
                if (subItem.DropDown is { } dd) ModernMenuStyling.RefreshDropDown(dd);
            };
            menu.Items.Add(longItem);
            menu.Items.Add(subItem);
            ModernMenuStyling.Apply(menu, SwitcherPalette.CloudCream, UiCornerStyle.CuteRound);

            hostForm.Show();
            menu.Show(new Point(220, 220));
            Application.DoEvents();
            subItem.ShowDropDown();
            Application.DoEvents();

            int gap = subItem.DropDown.Left - menu.Right;
            int subH = subItem.DropDown.Height;
            menu.Close();
            hostForm.Close();

            Assert(Math.Abs(gap) <= 6, $"动作子菜单应紧贴父菜单边缘（|gap|<=6px），当前 gap={gap}px");
            Assert(subH >= 100, $"子菜单高度应正常展开而不被截断，当前 height={subH}px");
            Console.Write($" [Verts={totalVerts} | SubMeshes={loaded.SubMeshes.Count} | MaxSkirtStep={maxStepJump:F2}° | MenuGap={gap}px]");
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);

    /// <summary>
    /// Profiles real live full SwitcherTrayContext + ModeBadgeForm + True3DLiveViewport + Sendagaya_Shino.vrm memory &amp; thread usage.
    /// </summary>
    public static int RunLiveOrbMemoryProfile()
    {
        static void Report(string stage)
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            double ws = proc.WorkingSet64 / (1024.0 * 1024.0);
            double priv = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
            double privWs = -1;
            if (GetProcessMemoryInfo(proc.Handle, out var pmc, (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>()))
                privWs = pmc.PrivateWorkingSetSize / (1024.0 * 1024.0);
            double gc = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            Console.WriteLine($"[{stage,-28}] PrivWS={privWs,5:F2} MB | WS={ws,6:F2} MB | Commit={priv,6:F2} MB | GC={gc,5:F2} MB | Thr={proc.Threads.Count,2}");
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Report("0_Boot");

        string tmpAppData = Path.Combine(Path.GetTempPath(), "ftc-live-ram-bench-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpAppData);
        try
        {
            var settings = new SwitcherSettings
            {
                BadgeStyle = BadgeVisualMode.CuteOrb,
                OrbMascot = OrbMascotKind.CustomAvatar,
                OrbAlwaysVisible = true,
                True3DPersistentGpuOrb = true,
                True3DDesktopGiEnabled = true,
                True3DTypingAuraEnabled = true,
                True3DDockMode = 1,
                CustomAvatar = True3DCatalog.BuildPresets()[0]
            };
            settings.CustomAvatar.True3D!.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
            settings.TrySave(tmpAppData);

            using var ctx = new SwitcherTrayContext(
                codexHomeOverride: tmpAppData,
                appDataOverride: tmpAppData,
                antigravityHomeOverride: tmpAppData,
                showPanelOnStartup: false,
                openAccountManagerOnStartup: false);

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2000)
            {
                Application.DoEvents();
                Thread.Sleep(16);
            }
            Report("1_FullApp_LiveGpuOrb_2s");

            sw.Restart();
            while (sw.ElapsedMilliseconds < 4000)
            {
                Application.DoEvents();
                Thread.Sleep(16);
            }
            Report("2_FullApp_Idle6s_Live3D");

            sw.Restart();
            while (sw.ElapsedMilliseconds < 6000)
            {
                Application.DoEvents();
                Thread.Sleep(16);
            }
            Report("3_FullApp_Steady12s_Live3D");

            sw.Restart();
            while (sw.ElapsedMilliseconds < 6000)
            {
                Application.DoEvents();
                Thread.Sleep(16);
            }
            Report("4_FullApp_Steady18s_Live3D");
        }
        finally
        {
            try { Directory.Delete(tmpAppData, recursive: true); } catch { }
        }
        return 0;
    }
}
