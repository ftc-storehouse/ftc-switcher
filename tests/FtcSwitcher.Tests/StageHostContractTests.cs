using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class StageHostContractTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("STAGE_HOST_CONTRACT_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"STAGE_HOST_CONTRACT_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        TestStaticHardConstraintsAndDependencyPinning();
        TestBucketLayoutAndHysteresis();
        TestHitMaskPackingExpiryAndEdges();
        TestSecurityPolicyAndSubPathSandbox();
        TestWireProtocolAndControlDeduplicator();
        TestLiveHandshakeVersionMismatchRejected();
        TestLiveWebView2StageHostLifecycleAndS3Cleanup();
        TestMainProcessZeroGpuOrWebViewModulesLoaded();
    }

    internal static void TestStaticHardConstraintsAndDependencyPinning()
    {
        // P-08 #1: Main project remains strictly 0 external NuGet; StageHost owns Microsoft.Web.WebView2.
        string mainCsproj = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "FtcSwitcher.csproj"));
        Assert(!mainCsproj.Contains("<PackageReference", StringComparison.OrdinalIgnoreCase),
            "主工程 FtcSwitcher.csproj 必须保持 0 外部 NuGet 引用 (P-08 #1)");

        string hostCsproj = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "StageHost.csproj"));
        Assert(hostCsproj.Contains("Microsoft.Web.WebView2", StringComparison.Ordinal),
            "StageHost.csproj 必须引用官方 Microsoft.Web.WebView2");

        // Main-process backend and protocol must never reference WebView2 or GPU/DComp DLLs or bypass TryStartDeElevated.
        string backendSrc = StripLineComments(File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "True3D", "WebView2StageBackend.cs")));
        string protoSrc = StripLineComments(File.ReadAllText(LocateRepoFile("src", "FtcSwitcher", "True3D", "StageHostProtocol.cs")));
        foreach (string banned in new[] { "Microsoft.Web.WebView2", "d3d11.dll", "dxgi.dll", "dcomp.dll", "WebView2Loader.dll" })
        {
            Assert(!backendSrc.Contains(banned, StringComparison.OrdinalIgnoreCase),
                $"WebView2StageBackend.cs 不得引用隔离库：{banned}");
            Assert(!protoSrc.Contains(banned, StringComparison.OrdinalIgnoreCase),
                $"StageHostProtocol.cs 不得引用隔离库：{banned}");
        }
        var mainAsmRefs = typeof(WebView2StageBackend).Assembly.GetReferencedAssemblies();
        Assert(!mainAsmRefs.Any(a => a.Name is not null && a.Name.Contains("WebView2", StringComparison.OrdinalIgnoreCase)),
            "主程序集 FtcSwitcher 不得引用任何 WebView2 程序集");
        Assert(backendSrc.Contains("StartupElevationService.TryStartDeElevated(", StringComparison.Ordinal),
            "WebView2StageBackend 必须经 TryStartDeElevated 降权启动子进程");
        Assert(!backendSrc.Contains("Process.Start(", StringComparison.Ordinal),
            "WebView2StageBackend 严禁绕过降权直接调用 Process.Start");
        Assert(backendSrc.Contains("JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE", StringComparison.Ordinal),
            "WebView2StageBackend 必须绑定 KillOnJobClose Job Object");

        // Web dependency exact pinning (P-07 / Phase 1).
        string pkgJson = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "package.json"));
        using (var doc = JsonDocument.Parse(pkgJson))
        {
            var deps = doc.RootElement.GetProperty("dependencies");
            var devDeps = doc.RootElement.GetProperty("devDependencies");
            AssertEq("0.187.0", deps.GetProperty("three").GetString(), "three 版本必须精确锁定为 0.187.0");
            AssertEq("3.6.1", deps.GetProperty("@pixiv/three-vrm").GetString(), "@pixiv/three-vrm 版本必须精确锁定为 3.6.1");
            AssertEq("0.28.2", devDeps.GetProperty("esbuild").GetString(), "esbuild 版本必须精确锁定为 0.28.2");
        }

        // .gitignore ignores StageHost web node_modules/ and dist/.
        string gitignore = File.ReadAllText(LocateRepoFile(".gitignore"));
        Assert(gitignore.Contains("src/FtcSwitcher.StageHost/web/node_modules/", StringComparison.Ordinal),
            ".gitignore 必须忽略 src/FtcSwitcher.StageHost/web/node_modules/");
        Assert(gitignore.Contains("src/FtcSwitcher.StageHost/web/dist/", StringComparison.Ordinal),
            ".gitignore 必须忽略 src/FtcSwitcher.StageHost/web/dist/");

        // P-08 #3, #4, #7 & T-02 web source assertions.
        string indexHtml = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "index.html"));
        Assert(indexHtml.Contains("default-src 'self' https://stage.local", StringComparison.Ordinal), "CSP 缺少 default-src 单源限制");
        Assert(indexHtml.Contains(StageHostSecurityPolicy.RequiredConnectSrc, StringComparison.Ordinal), "CSP 缺少 connect-src 单源 + blob 限制");
        Assert(indexHtml.Contains("object-src 'none'", StringComparison.Ordinal), "CSP 缺少 object-src 'none'");

        string mainJs = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "main.js"));
        Assert(mainJs.Contains("antialias: false", StringComparison.Ordinal), "WebGLRenderer 必须禁用 MSAA (antialias: false)");
        Assert(mainJs.Contains("premultipliedAlpha: true", StringComparison.Ordinal), "WebGLRenderer 必须启用 premultipliedAlpha: true");
        Assert(mainJs.Contains("samples: 0", StringComparison.Ordinal), "RenderTarget 必须锁定单采样 Z-Buffer (samples: 0)");
        Assert(mainJs.Contains("steppedAnimationEnabled", StringComparison.Ordinal), "main.js 必须实现 12fps 骨骼抽帧开关 (T-02)");

        string hitMaskJs = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "hitMask.js"));
        Assert(hitMaskJs.Contains("PIXEL_PACK_BUFFER", StringComparison.Ordinal)
            && hitMaskJs.Contains("fenceSync", StringComparison.Ordinal)
            && hitMaskJs.Contains("clientWaitSync", StringComparison.Ordinal)
            && hitMaskJs.Contains("getBufferSubData", StringComparison.Ordinal),
            "hitMask.js 必须使用 WebGL2 双 PBO + fenceSync 异步回读 (P-08 #4)");

        string nprJs = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "npr.js"));
        Assert(nprJs.Contains("aSmoothNormal", StringComparison.Ordinal) && nprJs.Contains("uOutlineWidth", StringComparison.Ordinal),
            "npr.js 必须实现平滑法线外扩描边 (T-02)");
        Assert(nprJs.Contains("uFaceSdfMap", StringComparison.Ordinal) && nprJs.Contains("applyStageFaceSdf", StringComparison.Ordinal),
            "npr.js 必须实现 SDF 脸影支持 (T-02)");

        string shadersJs = File.ReadAllText(LocateRepoFile("src", "FtcSwitcher.StageHost", "web", "src", "shaders.js"));
        Assert(shadersJs.Contains("uFxaaEnabled", StringComparison.Ordinal)
            && shadersJs.Contains("uLumaToAlpha", StringComparison.Ordinal)
            && shadersJs.Contains("uDarkUnderlayEnabled", StringComparison.Ordinal),
            "shaders.js 必须包含 FXAA + Luminance-to-Alpha + 白底暗衬保护 (P-08 #3)");
    }

    internal static void TestBucketLayoutAndHysteresis()
    {
        AssertEq(3, StageBucketLayout.Buckets.Length, "P-08 #5 必须定义 3 档固定透明留白窗口");
        Assert(StageBucketLayout.SelectBucket(240, 300) == StageWindowBucket.Compact, "小尺寸应落入 Compact");
        Assert(StageBucketLayout.SelectBucket(420, 520) == StageWindowBucket.Standard, "常规尺寸应落入 Standard");
        Assert(StageBucketLayout.SelectBucket(640, 720) == StageWindowBucket.Expanded, "大尺寸应落入 Expanded");

        // Same-bucket movement is translate-only (Resized == false).
        var r1 = StageBucketLayout.ResolveWindowRect(100, 100, 420, 520, StageWindowBucket.Standard);
        Assert(!r1.Resized && r1.Bucket == StageWindowBucket.Standard && r1.Width == 512 && r1.Height == 608,
            $"同档平移不得触发 Resize，实际 {r1}");

        // Growing past Standard immediately promotes to Expanded.
        var rGrow = StageBucketLayout.ResolveWindowRect(100, 100, 520, 520, StageWindowBucket.Standard);
        Assert(rGrow.Resized && rGrow.Bucket == StageWindowBucket.Expanded && rGrow.Width == 768 && rGrow.Height == 896,
            $"超档应立即扩容至 Expanded，实际 {rGrow}");

        // Hysteresis prevents shrink oscillation right below boundary (320x384).
        var noShrink = StageBucketLayout.SelectBucket(310, 370, StageWindowBucket.Standard);
        Assert(noShrink == StageWindowBucket.Standard, $"未越过 24px 滞回带不应缩档，实际 {noShrink}");

        var shrinkOk = StageBucketLayout.SelectBucket(320 - StageBucketLayout.HysteresisPx, 384 - StageBucketLayout.HysteresisPx, StageWindowBucket.Standard);
        Assert(shrinkOk == StageWindowBucket.Compact, $"越过 24px 滞回带应缩至 Compact，实际 {shrinkOk}");
    }

    internal static void TestHitMaskPackingExpiryAndEdges()
    {
        int w = StageHitMask.DefaultSize, h = StageHitMask.DefaultSize;
        var rgba = new byte[w * h * 4];
        // Fill a 10x10 opaque square at [20..29, 20..29].
        for (int y = 20; y < 30; y++)
        {
            for (int x = 20; x < 30; x++)
            {
                rgba[(y * w + x) * 4 + 3] = 255;
            }
        }

        byte[] packed = StageHitMask.PackAlphaGrid(rgba, w, h, threshold: 16);
        AssertEq(StageHitMask.PackedByteLength, packed.Length, "64x64 1-bit 掩码长度应为 512 字节");

        var t0 = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var msg = new StageHitMaskMessage(
            Seq: 7,
            Width: w,
            Height: h,
            TtlMs: 400,
            AlphaThreshold: 16,
            ObservedUnixMs: new DateTimeOffset(t0).ToUnixTimeMilliseconds(),
            BitsBase64: Convert.ToBase64String(packed));

        var mask = StageHitMask.FromMessage(msg);
        Assert(mask is not null && mask.Sequence == 7, "掩码 Base64 反序列化失败");

        // Interior pixel -> opaque, not boundary edge.
        bool interiorHit = mask!.HitTestNormalized(25.5f / w, 25.5f / h, isDragging: false, t0.AddMilliseconds(100), out bool interiorEdge);
        Assert(interiorHit && !interiorEdge, "实心内部像素应命中且非边界");

        // Border pixel -> opaque AND flagged as boundary edge.
        bool borderHit = mask.HitTestNormalized(20.5f / w, 25.5f / h, isDragging: false, t0.AddMilliseconds(100), out bool borderEdge);
        Assert(borderHit && borderEdge, "轮廓边缘像素应命中并标记 isBoundaryEdge=true");

        // Transparent exterior -> pass-through.
        bool outsideHit = mask.HitTestNormalized(5.5f / w, 5.5f / h, isDragging: false, t0.AddMilliseconds(100), out _);
        Assert(!outsideHit, "透明区应放行穿透");

        // Expired mask fails open for non-drag input, but keeps capturing during active drag.
        bool expiredNonDrag = mask.HitTestNormalized(25.5f / w, 25.5f / h, isDragging: false, t0.AddMilliseconds(500), out _);
        Assert(!expiredNonDrag, "过期掩码对非拖拽输入必须放行 (P-08 #4)");
        bool expiredDrag = mask.HitTestNormalized(5.5f / w, 5.5f / h, isDragging: true, t0.AddMilliseconds(500), out _);
        Assert(expiredDrag, "拖拽过程中必须维持命中");
    }

    internal static void TestSecurityPolicyAndSubPathSandbox()
    {
        Assert(StageHostSecurityPolicy.IsAllowedNavigationUri("https://stage.local/index.html"), "允许 stage.local 主文档");
        Assert(!StageHostSecurityPolicy.IsAllowedNavigationUri("http://stage.local/index.html"), "拒绝明文 HTTP");
        Assert(!StageHostSecurityPolicy.IsAllowedNavigationUri("https://stage.local:8443/index.html"), "拒绝非默认端口");
        Assert(!StageHostSecurityPolicy.IsAllowedNavigationUri("https://example.com/"), "拒绝外部域名导航");
        Assert(!StageHostSecurityPolicy.IsAllowedNavigationUri("file:///C:/Windows/win.ini"), "拒绝 file:// 协议");
        Assert(!StageHostSecurityPolicy.IsAllowedNavigationUri("javascript:alert(1)"), "拒绝 javascript: 伪协议");

        Assert(StageHostSecurityPolicy.IsAllowedResourceUri("https://stage.local/models/hero.vrm"), "允许虚拟主机只读模型");
        Assert(StageHostSecurityPolicy.IsAllowedResourceUri("blob:https://stage.local/1234-5678"), "允许 stage.local 内嵌贴图 blob:");
        Assert(StageHostSecurityPolicy.IsAllowedResourceUri("data:image/png;base64,AA=="), "允许 data:image/");
        Assert(!StageHostSecurityPolicy.IsAllowedResourceUri("https://cdn.example.com/lib.js"), "拒绝外网资源");
        Assert(!StageHostSecurityPolicy.IsAllowedResourceUri("blob:https://evil.com/1234"), "拒绝外部来源 blob:");

        string tmpRoot = Path.Combine(Path.GetTempPath(), "ftc-stage-sec-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(tmpRoot, "sub"));
        string allowedFile = Path.Combine(tmpRoot, "sub", "face.png");
        File.WriteAllBytes(allowedFile, [0x89, 0x50, 0x4E, 0x47]);
        try
        {
            Assert(StageHostSecurityPolicy.TryResolveSafeSubPath(tmpRoot, "sub/face.png", out string resolved)
                && string.Equals(resolved, Path.GetFullPath(allowedFile), StringComparison.OrdinalIgnoreCase),
                "合法子路径应解析成功");
            Assert(!StageHostSecurityPolicy.TryResolveSafeSubPath(tmpRoot, "../escape.txt", out _), "必须拦截 .. 路径穿越");
            Assert(!StageHostSecurityPolicy.TryResolveSafeSubPath(tmpRoot, @"sub\..\..\escape.txt", out _), "必须拦截反斜杠路径穿越");
            Assert(!StageHostSecurityPolicy.TryResolveSafeSubPath(tmpRoot, "C:/Windows/win.ini", out _), "必须拦截盘符绝对路径");
            Assert(!StageHostSecurityPolicy.TryResolveSafeSubPath(tmpRoot, "sub/a\0b.png", out _), "必须拦截空字节注入");
            Assert(!StageHostSecurityPolicy.TryResolveSafeSubPath(tmpRoot, "", out _), "必须拦截空路径");
        }
        finally
        {
            try { Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }

    internal static void TestWireProtocolAndControlDeduplicator()
    {
        Assert(StageHostWire.IsVersionCompatible(1, 0), "1.0 应兼容");
        Assert(StageHostWire.IsVersionCompatible(1, 9), "同主版本 1.9 应兼容");
        Assert(!StageHostWire.IsVersionCompatible(2, 0), "跨主版本 2.0 必须拒绝");
        AssertEq(64, Marshal.SizeOf<StageStateWire>(), "StageStateWire 必须是 64 字节紧凑布局");

        // JSON + Binary struct framing round-trip.
        using var ms = new MemoryStream();
        var hs = new StageHandshakeMessage(1, 0, Environment.ProcessId, StageWindowBucket.Standard, false, StageRenderOptions.Default);
        StageHostWire.WriteJson(ms, StageWireKind.Handshake, hs);
        var state = new StageStateWire { YawDeg = 12.5f, Zoom = 1.25f, SmileDelta = 0.4f, Flags = 7 };
        StageHostWire.WriteStruct(ms, StageWireKind.UpdateState, in state);
        StageHostWire.WriteEmpty(ms, StageWireKind.HideImmediate);

        ms.Position = 0;
        Assert(StageHostWire.TryReadFrame(ms, out var k1, out var p1) && k1 == StageWireKind.Handshake, "读取 Handshake 帧失败");
        var hsBack = StageHostWire.ReadJson<StageHandshakeMessage>(p1);
        Assert(hsBack is { Major: 1, Minor: 0, InitialBucket: StageWindowBucket.Standard }, "Handshake JSON 往返失败");

        Assert(StageHostWire.TryReadFrame(ms, out var k2, out var p2) && k2 == StageWireKind.UpdateState, "读取 UpdateState 帧失败");
        Assert(StageHostWire.TryReadStruct<StageStateWire>(p2, out var stBack) && Math.Abs(stBack.YawDeg - 12.5f) < 0.001f && stBack.Flags == 7,
            "UpdateState 二进制往返失败");

        Assert(StageHostWire.TryReadFrame(ms, out var k3, out var p3) && k3 == StageWireKind.HideImmediate && p3.Length == 0,
            "读取空帧 HideImmediate 失败");

        // Control deduplicator idempotency + cancel precedence.
        var dedup = new StageControlDeduplicator(capacity: 32);
        var (dupEmpty, ackEmpty) = dedup.Process(new StageControlMessage("", "p1", "1.0", "wave", 100, false));
        Assert(!dupEmpty && !ackEmpty.Accepted, "空 RequestId 必须拒绝");

        var (dup1, ack1) = dedup.Process(new StageControlMessage("req-1", "play-1", "1.0", "wave", 100, false));
        Assert(!dup1 && ack1.Accepted && !ack1.Deduplicated && dedup.ActivePlayInstanceId == "play-1", "首次控制指令应接收");

        var (dup1Again, ack1Again) = dedup.Process(new StageControlMessage("req-1", "play-1", "1.0", "wave", 100, false));
        Assert(dup1Again && ack1Again.Accepted && ack1Again.Deduplicated, "重复 RequestId 必须幂等去重");

        var (dupCancel, ackCancel) = dedup.Process(new StageControlMessage("req-2", "play-1", "1.0", "wave", 200, true));
        Assert(!dupCancel && ackCancel.Accepted && ackCancel.Cancelled && dedup.ActiveCancelled && dedup.ActivePlayInstanceId is null,
            "Cancel 指令必须覆盖活跃播放实例");

        _ = dedup.Process(new StageControlMessage("req-3", "play-2", "1.0", "idle", 300, false));
        dedup.MarkHiddenImmediate();
        Assert(dedup.ActiveCancelled && dedup.ActivePlayInstanceId is null, "HideImmediate 必须立即取消活跃加载");
    }

    internal static void TestLiveHandshakeVersionMismatchRejected()
    {
        string tmpUdf = Path.Combine(Path.GetTempPath(), "ftc-stagehost-ver-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var backend = new WebView2StageBackend(new WebView2StageHostOptions(
                UserDataFolder: tmpUdf,
                ProtocolVersionOverride: new StageProtocolVersion(2, 0)));

            bool started = backend.StartAsync(new Rectangle(120, 120, 420, 520), IntPtr.Zero, timeoutMs: 10_000)
                .GetAwaiter().GetResult();

            Assert(!started, "主版本 2.0 握手必须被 1.0 宿主拒绝");
            Assert(backend.LastHandshakeAck is { Accepted: false, Major: 1, Minor: 0 },
                $"应收到明确拒绝回执 (1.0)，实际 ack={backend.LastHandshakeAck}, err={backend.LastError}");
            AssertEq(0, backend.LastTerminationRemainingProcesses, "握手拒绝退出后不得残留子进程");
        }
        finally
        {
            TryDeleteDir(tmpUdf);
        }
    }

    internal static void TestLiveWebView2StageHostLifecycleAndS3Cleanup()
    {
        string tmpUdf = Path.Combine(Path.GetTempPath(), "ftc-stagehost-e2e-" + Guid.NewGuid().ToString("N")[..8]);
        string tmpCreator = Path.Combine(Path.GetTempPath(), "ftc-stagehost-creator-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpCreator);

        string? modelsDir = TryLocateRepoDir("assets", "models");
        string? sampleVrm = modelsDir is not null && File.Exists(Path.Combine(modelsDir, "Sendagaya_Shibu.vrm"))
            ? "Sendagaya_Shibu.vrm"
            : null;

        uint capturedBrowserPid = 0;
        int capturedChildPid = 0;
        List<int> preS3Tree = [];

        try
        {
            var initialOpts = new StageRenderOptions(
                NprEnabled: false,
                SteppedAnimationEnabled: false,
                SteppedAnimationFps: 12,
                ModelRelativePath: sampleVrm);

            using var backend = new WebView2StageBackend(new WebView2StageHostOptions(
                UserDataFolder: tmpUdf,
                CreatorAssetsDirectory: tmpCreator,
                ModelsDirectory: modelsDir,
                ForceHwndFallback: false,
                InitialRenderOptions: initialOpts));

            bool started = backend.StartAsync(new Rectangle(160, 120, 420, 520), IntPtr.Zero, timeoutMs: 20_000)
                .GetAwaiter().GetResult();
            Assert(started, $"WebView2StageBackend 启动失败：{backend.LastError}");
            Assert(backend.IsReady, "启动成功后 IsReady 必须为 true");
            Assert(backend.IsDeElevated, "子宿主必须经 TryStartDeElevated 降权启动");
            Assert(backend.IsJobBound, "子宿主必须绑定 KillOnJobClose Job Object");
            Assert(backend.ChildPid is > 0 && backend.BrowserPid > 0,
                $"必须上报有效子宿主与浏览器 PID，实际 child={backend.ChildPid}, browser={backend.BrowserPid}");

            capturedChildPid = backend.ChildPid!.Value;
            capturedBrowserPid = backend.BrowserPid;

            var caps = backend.Capabilities;
            Assert(caps.Kind == StageBackendKind.WebView2
                && caps.Version == StageProtocolVersion.Current
                && caps.SupportsVrm10
                && caps.SupportsDepthVfx
                && caps.SupportsSteppedAnimation,
                $"WebView2 能力位不完整：{caps}");
            Assert(backend.DisplayPath is "composition" or "hwnd", $"未知显示路径：{backend.DisplayPath}");
            Assert(backend.LastReady is { FirstFramePresented: true }, "首帧 ready 回执缺失");

            Console.WriteLine(
                $"STAGE_HOST_LIVE_READY | path={backend.DisplayPath} | comp={caps.SupportsCompositionHosting} | fallback={backend.CompositionFallbackReason ?? "none"} | " +
                $"renderer={backend.LastReady!.Renderer} | swiftShader={backend.LastReady.IsSwiftShader} | firstFrameMs={backend.LastReady.FirstFrameMs:F1}");

            // Ordered control command + idempotent deduplication + cancel.
            var c1 = backend.SendControlAsync(new StageControlCommand("live-req-1", "live-play-1", "1.0", "wave", 1000, false))
                .GetAwaiter().GetResult();
            Assert(c1 is { Accepted: true, Deduplicated: false, Cancelled: false }, $"控制指令 live-req-1 失败：{c1}");

            var c1Dup = backend.SendControlAsync(new StageControlCommand("live-req-1", "live-play-1", "1.0", "wave", 1000, false))
                .GetAwaiter().GetResult();
            Assert(c1Dup is { Accepted: true, Deduplicated: true }, $"重复控制指令必须去重：{c1Dup}");

            var cCancel = backend.SendControlAsync(new StageControlCommand("live-req-2", "live-play-1", "1.0", "wave", 2000, true))
                .GetAwaiter().GetResult();
            Assert(cCancel is { Accepted: true, Cancelled: true }, $"取消指令必须生效：{cCancel}");

            // P-08 #5: 3 translate-only moves within Standard bucket -> 0 resizes, >= 3 translates.
            backend.ApplyBounds(new Rectangle(180, 130, 420, 520), IntPtr.Zero, visible: true, topMost: true);
            backend.ApplyBounds(new Rectangle(200, 140, 430, 525), IntPtr.Zero, visible: true, topMost: true);
            backend.ApplyBounds(new Rectangle(220, 150, 440, 530), IntPtr.Zero, visible: true, topMost: true);
            Thread.Sleep(180);

            var telTranslate = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Assert(telTranslate is not null, "获取平移遥测失败");
            AssertEq(0, telTranslate!.ResizeCount, $"同桶平移不得触发 Resize，实际 ResizeCount={telTranslate.ResizeCount}");
            Assert(telTranslate.TranslateCount >= 3, $"同桶平移应累计 >=3 次，实际 {telTranslate.TranslateCount}");
            Assert(telTranslate.Bucket == StageWindowBucket.Standard && telTranslate.BucketWidth == 512 && telTranslate.BucketHeight == 608,
                $"桶尺寸不匹配：{telTranslate.Bucket} ({telTranslate.BucketWidth}x{telTranslate.BucketHeight})");

            // Crossing into Expanded triggers exactly 1 bucket resize (768x896).
            backend.ApplyBounds(new Rectangle(220, 150, 680, 780), IntPtr.Zero, visible: true, topMost: true);
            Thread.Sleep(180);

            var telExpanded = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Assert(telExpanded is not null, "获取扩容遥测失败");
            AssertEq(1, telExpanded!.ResizeCount, $"跨桶至 Expanded 应只触发 1 次 Resize，实际 {telExpanded.ResizeCount}");
            Assert(telExpanded.Bucket == StageWindowBucket.Expanded && telExpanded.BucketWidth == 768 && telExpanded.BucketHeight == 896,
                $"扩容桶应为 Expanded(768x896)，实际 {telExpanded.Bucket} ({telExpanded.BucketWidth}x{telExpanded.BucketHeight})");

            // Push high-frequency binary state packets.
            for (int i = 0; i < 6; i++)
            {
                var pkt = new Gpu3DStatePacket
                {
                    YawDeg = i * 4f,
                    Zoom = 1.0f,
                    TargetY = 0.86f,
                    HoverBounce = i * 0.005f,
                    QuotaRatio = 0.85f
                };
                backend.PushState(in pkt);
                Thread.Sleep(15);
            }

            // P-08 #4: Wait for WebGL2 double-PBO + fenceSync async 64x64 hit mask over pipe.
            var maskSw = Stopwatch.StartNew();
            while (maskSw.ElapsedMilliseconds < 4000 && backend.LatestHitMask is null)
                Thread.Sleep(40);
            Assert(backend.LatestHitMask is { Width: 64, Height: 64 },
                "未收到 WebGL2 双 PBO 异步 64x64 点击掩码");

            // If a sample VRM exists in assets/models, wait for async VRM load to settle before T-02 measurement.
            if (sampleVrm is not null)
            {
                var vrmSw = Stopwatch.StartNew();
                bool loaded = backend.LastReady?.VrmLoaded == true;
                string? lastErr = null;
                while (!loaded && vrmSw.ElapsedMilliseconds < 6000)
                {
                    var probeTel = backend.RequestTelemetryAsync(2000).GetAwaiter().GetResult();
                    if (probeTel is not null)
                    {
                        lastErr = probeTel.ErrorCategory;
                        if (probeTel.VrmLoaded)
                        {
                            loaded = true;
                            break;
                        }
                    }
                    Thread.Sleep(150);
                }
                Assert(loaded, $"样本 VRM ({sampleVrm}) 未能在 6s 内通过虚拟主机只读沙箱加载完成 (err={lastErr ?? "none"})");
            }

            // T-02: Enable NPR smooth-normal outline + SDF face shadow + 12fps stepped skeleton.
            Assert(backend.SetRenderOptions(initialOpts with
            {
                NprEnabled = true,
                OutlineEnabled = true,
                SdfFaceShadowEnabled = true,
                SteppedAnimationEnabled = true,
                SteppedAnimationFps = 12
            }), "发送 T-02 渲染开关失败");

            Thread.Sleep(400);
            var telT1 = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Thread.Sleep(900);
            var telT2 = backend.RequestTelemetryAsync(3000).GetAwaiter().GetResult();
            Assert(telT1 is not null && telT2 is not null, "获取 T-02 抽帧对比遥测失败");
            Assert(telT2!.NprEnabled && telT2.SteppedAnimationEnabled && telT2.SteppedAnimationFps == 12,
                $"T-02 渲染选项未回传生效：npr={telT2.NprEnabled}, stepped={telT2.SteppedAnimationEnabled}, fps={telT2.SteppedAnimationFps}");

            long dRender = telT2.RenderFrameCount - telT1!.RenderFrameCount;
            long dBones = telT2.BoneStepCount - telT1.BoneStepCount;
            Assert(dRender > 0 && dBones > 0, $"渲染或骨骼计数未推进：dRender={dRender}, dBones={dBones}");
            if (dRender >= 20)
            {
                Assert(dBones < dRender, $"12fps 骨骼抽帧应明显低于渲染帧数：dRender={dRender}, dBones={dBones}");
            }

            Console.WriteLine(
                $"STAGE_HOST_LIVE_TELEMETRY | privWsMb={telT2.PrivateWorkingSetMb:F2} | procs={telT2.ProcessCount} | " +
                $"dRender={dRender} | dBones={dBones} | hitMaskSeq={backend.LatestHitMask!.Sequence} | vrmLoaded={telT2.VrmLoaded}");

            // S1 -> S2 -> HideImmediate transitions.
            backend.SetRunState(StageRunState.S1Idle);
            Thread.Sleep(120);
            backend.SetRunState(StageRunState.S2Frozen);
            Thread.Sleep(120);
            backend.RequestHideImmediate();
            Thread.Sleep(80);

            // Snapshot live process tree BEFORE S3 hibernation.
            preS3Tree = WebView2StageBackend.FindProcessTreePids([capturedBrowserPid, (uint)capturedChildPid]);
            Assert(preS3Tree.Count >= 2, $"S3 休眠前应存在活跃 StageHost + msedgewebview2.exe 进程树，实际 {preS3Tree.Count}");

            // P-02: S3Hibernated must genuinely terminate the entire msedgewebview2.exe process tree!
            backend.SetRunState(StageRunState.S3Hibernated);
            Assert(!backend.IsReady, "S3 休眠后 IsReady 必须为 false");
            Assert(backend.RunState == StageRunState.S3Hibernated, "RunState 必须为 S3Hibernated");
            Assert(backend.ChildPid is null, "S3 休眠后 ChildPid 必须清空");
            AssertEq(0, backend.LastTerminationRemainingProcesses,
                $"S3 休眠后残留进程数必须为 0，实际 {backend.LastTerminationRemainingProcesses}");

            var postS3Tree = WebView2StageBackend.FindProcessTreePids([capturedBrowserPid, (uint)capturedChildPid]);
            AssertEq(0, postS3Tree.Count, $"S3 休眠后仍检测到存活子进程树：{string.Join(",", postS3Tree)}");

            int leakedFromSnapshot = CountAliveStageProcesses(preS3Tree);
            AssertEq(0, leakedFromSnapshot, $"S3 休眠前快照中仍有 {leakedFromSnapshot} 个 StageHost/msedgewebview2.exe 进程存活");
            Console.WriteLine($"STAGE_HOST_S3_CLEANUP_OK | preS3Procs={preS3Tree.Count} | remainingAfterS3=0");
        }
        finally
        {
            TryDeleteDir(tmpUdf);
            TryDeleteDir(tmpCreator);
        }
    }

    internal static void TestMainProcessZeroGpuOrWebViewModulesLoaded()
    {
        using var proc = Process.GetCurrentProcess();
        var loaded = new List<string>();
        foreach (ProcessModule m in proc.Modules)
        {
            string name = m.ModuleName ?? string.Empty;
            if (name.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("dcomp.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("WebView2Loader.dll", StringComparison.OrdinalIgnoreCase))
            {
                loaded.Add(name);
            }
        }
        Assert(loaded.Count == 0, $"主进程不得加载 GPU/WebView2 模块，实际加载了：{string.Join(", ", loaded)}");
    }

    private static int CountAliveStageProcesses(IEnumerable<int> pids)
    {
        int alive = 0;
        foreach (int pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) continue;
                string name = p.ProcessName;
                if (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("FtcSwitcher.StageHost", StringComparison.OrdinalIgnoreCase))
                {
                    alive++;
                }
            }
            catch { }
        }
        return alive;
    }

    private static void TryDeleteDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(120);
            }
        }
    }

    private static string LocateRepoFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        string fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relativeParts).ToArray());
        if (File.Exists(fromCwd)) return fromCwd;
        throw new FileNotFoundException($"无法定位仓库文件：{Path.Combine(relativeParts)}");
    }

    private static string? TryLocateRepoDir(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (Directory.Exists(candidate)) return candidate;
        }
        string fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relativeParts).ToArray());
        return Directory.Exists(fromCwd) ? fromCwd : null;
    }

    private static string StripLineComments(string source)
    {
        var lines = source.Split('\n');
        var sb = new System.Text.StringBuilder(source.Length);
        foreach (string line in lines)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal))
                continue;
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private static void AssertEq<T>(T expected, T actual, string msg)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{msg} (expected={expected}, actual={actual})");
    }
}
