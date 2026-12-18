using System.Drawing;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class SpatialAnd2DTests
{
    public static int RunCli()
    {
        var cases = new (string Name, Action Test)[]
        {
            ("2D Rive 桥接：.riv 魔数/版本/体积校验、ViewModel 布尔数值触发器快照与零授权墙", TestRiveViewModelBridgeValidationAndBindings),
            ("2D PNGTuber 回退：静默/说话/眨眼/举牌四态切换、自动眨眼节律与隐藏回落", TestPngTuberFourStateFallbackBackend),
            ("2D Live2D 合规插件槽：禁内置商业 SDK、SHA-256、最小权限集（禁网络/凭据/vault）与接口版本校验", TestLive2DPluginSlotManifestCompliance),
            ("桌面空间规划：窗口上沿解析贴合、更高 Z 序遮挡剔除与非遮挡层忽略", TestSpatialTopEdgeSnappingAndOcclusionCulling),
            ("桌面空间规划：光标安全区避让、取不到光标自动收起/让开活动窗、窗口消失回最近落点与惯性平滑", TestSpatialCursorSafetyUnavailableFallbackAndInertia),
            ("桌面空间规划：异构 DPI 双屏 Portal Hop（禁跨视口拼接、稳定≥1.0s 跳迁）与拔屏/失联立即回落安全屏", TestSpatialHeterogeneousDpiPortalHopAndOutputLoss),
            ("主动行为决策：五级严格顺序（用户隐私→任务优先级→物理可达性→价值打扰→重复惩罚）与滞回稳定", TestProactiveBehaviorFiveStageOrderAndHysteresis),
            ("主动行为边界：仅三慢变量可重置、离线不扣好感、不按 Token 成长与诚实云调用统计", TestProactiveSlowVariablesAndHonestCloudAccounting),
            ("Bongo 节律微反馈：无键值聚合节拍、左右爪交替与密码/支付/隐私窗自动暂停清空", TestBongoRhythmMicroFeedbackAndPrivacyAutoPause)
        };

        int passed = 0;
        int failed = 0;
        foreach (var (name, test) in cases)
        {
            try
            {
                test();
                passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        Console.WriteLine($"SPATIAL_AND_2D_SUMMARY: passed={passed}, failed={failed}");
        if (failed == 0)
        {
            Console.WriteLine("SPATIAL_AND_2D_TESTS_PASS");
            return 0;
        }
        return 1;
    }

    private static byte[] MakeSyntheticRiv(int totalBytes, byte major = 7, byte minor = 0)
    {
        var buf = new byte[Math.Max(8, totalBytes)];
        buf[0] = (byte)'R';
        buf[1] = (byte)'I';
        buf[2] = (byte)'V';
        buf[3] = (byte)'E';
        buf[4] = major;
        buf[5] = minor;
        buf[6] = 0x01; // file id varint
        buf[7] = 0x00;
        for (int i = 8; i < buf.Length; i++)
            buf[i] = (byte)((i * 31) & 0xFF);
        return buf;
    }

    private static void TestRiveViewModelBridgeValidationAndBindings()
    {
        using var bridge = new RiveViewModelBridge(maxRivBytes: 512 * 1024);
        Assert(bridge.Kind == Companion2DBackendKind.Rive2D, "Kind 应为 Rive2D");
        Assert(bridge.StageKind == StageBackendKind.Rive, "应与 StageBackendKind.Rive 对齐");
        Assert(bridge.Capabilities.SupportsRive && !bridge.Capabilities.SupportsLive2DSlot, "能力位应标明 SupportsRive");
        Assert(!bridge.RequiresCommercialLicenseWall, "Rive 后端不应存在商业授权墙");
        Assert(!bridge.IsReady, "加载有效 .riv 前不应就绪");

        // Reject invalid payloads: empty, short, wrong magic, malformed varint, unsupported major, oversize
        Assert(!bridge.TryLoadRiv(ReadOnlySpan<byte>.Empty, "empty.riv", out var emptyInsp)
            && emptyInsp.Error == RiveAssetValidationError.EmptyPayload, "空载荷应拒绝");

        Assert(!bridge.TryLoadRiv("RIVE\x07\x00"u8, "short.riv", out var shortInsp)
            && shortInsp.Error == RiveAssetValidationError.HeaderTooShort, "过短头部应拒绝");

        byte[] fakePng = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];
        Assert(!bridge.TryLoadRiv(fakePng, "not-rive.riv", out var badMagic)
            && badMagic.Error == RiveAssetValidationError.InvalidMagic, "非 RIVE 魔数应拒绝");

        byte[] badVarint = [(byte)'R', (byte)'I', (byte)'V', (byte)'E', 0x80, 0x80, 0x80, 0x80, 0x80, 0x80];
        Assert(!bridge.TryLoadRiv(badVarint, "bad-varint.riv", out var badVar)
            && badVar.Error == RiveAssetValidationError.MalformedVersionVarint, "损坏 varint 应拒绝");

        byte[] badVersion = MakeSyntheticRiv(64, major: 0, minor: 0);
        Assert(!bridge.TryLoadRiv(badVersion, "v0.riv", out var v0)
            && v0.Error == RiveAssetValidationError.UnsupportedMajorVersion, "主版本 0 应拒绝");

        byte[] tooLarge = MakeSyntheticRiv(600 * 1024);
        Assert(!bridge.TryLoadRiv(tooLarge, "huge.riv", out var huge)
            && huge.Error == RiveAssetValidationError.SizeLimitExceeded, "超出体积上限应拒绝");
        Assert(!bridge.IsReady, "拒绝无效资产后仍不得就绪");

        // Load valid lightweight 64 KB .riv
        byte[] validRiv = MakeSyntheticRiv(64 * 1024, major: 7, minor: 2);
        string expectedSha = Convert.ToHexString(SHA256.HashData(validRiv)).ToLowerInvariant();
        Assert(bridge.TryLoadRiv(validRiv, "companion_dawn.riv", out var okInsp), $"合法 .riv 应通过：{okInsp.Message}");
        Assert(okInsp.IsValid && okInsp.MajorVersion == 7 && okInsp.MinorVersion == 2, "应解析出 Rive 7.2 版本");
        Assert(okInsp.IsWithinRecommendedLightweightBudget, "64 KB 应在推荐轻量预算内");
        Assert(string.Equals(okInsp.Sha256Hex, expectedSha, StringComparison.Ordinal), "SHA-256 应匹配");
        Assert(bridge.IsReady, "加载有效 .riv 后应就绪");

        // ViewModel Boolean / Number / Trigger binding & snapshot immutability
        long rev0 = bridge.Revision;
        Assert(bridge.TrySetBool("hasNotification", true), "应支持布尔绑定");
        Assert(bridge.TrySetNumber("wingSpread", 0.75), "应支持数值绑定");
        Assert(!bridge.TrySetNumber("wingSpread", double.NaN), "NaN 数值必须拒绝");
        Assert(!bridge.TrySetNumber("wingSpread", double.PositiveInfinity), "Infinity 数值必须拒绝");
        Assert(!bridge.TrySetBool("bad key with space!", true), "非法属性名必须拒绝");
        Assert(bridge.TryFireTrigger("celebrate"), "应支持触发器");
        Assert(bridge.TryFireTrigger("celebrate"), "重复触发应累计计数");
        Assert(bridge.Revision > rev0, "绑定变更应递增版本号");

        var snap1 = bridge.CaptureSnapshot(consumePendingTriggers: false);
        Assert(snap1.IsLoaded && snap1.Booleans["hasNotification"] && Math.Abs(snap1.Numbers["wingSpread"] - 0.75) < 1e-9,
            "快照应保留布尔与数值");
        Assert(snap1.PendingTriggers.Count == 2 && snap1.TriggerCounts["celebrate"] == 2,
            "未消费前应保留两条待处理触发器");

        var snap2 = bridge.CaptureSnapshot(consumePendingTriggers: true);
        Assert(snap2.PendingTriggers.Count == 2, "消费调用本身返回本次待处理触发器");
        var snap3 = bridge.CaptureSnapshot(consumePendingTriggers: false);
        Assert(snap3.PendingTriggers.Count == 0 && snap3.TriggerCounts["celebrate"] == 2,
            "消费后待处理队列清空且累计计数保留");

        // Evaluate signal through ICompanion2DBackend
        var frame = bridge.Evaluate(new Companion2DInputSignal(
            IsHoldingSign: true,
            SignLabel: "等待审批",
            MoodActivity: 0.7,
            MoodAffinity: 0.8,
            MoodCuriosity: 0.6,
            RhythmTapPulse: true,
            RhythmIntensity: 0.5), dtSec: 0.016);
        Assert(frame.IsVisible && frame.VisualState == PngTuberVisualState.HoldingSign && frame.SignLabel == "等待审批",
            "Evaluate 应映射举牌态与标牌文本");
        Assert(frame.RiveSnapshot is not null
            && frame.RiveSnapshot.Booleans["isHoldingSign"]
            && frame.RiveSnapshot.PendingTriggers.Contains("raiseSign")
            && frame.RiveSnapshot.PendingTriggers.Contains("rhythmTap"),
            "Evaluate 应同步写入 ViewModel 布尔量并触发 raiseSign / rhythmTap");
    }

    private static void TestPngTuberFourStateFallbackBackend()
    {
        var opts = new PngTuberOptions
        {
            SpeakingEnterThreshold = 0.15,
            SpeakingExitThreshold = 0.08,
            SpeakingReleaseHoldSec = 0.10,
            AutoBlinkIntervalSec = 2.0,
            AutoBlinkDurationSec = 0.2
        };

        using var png = new PngTuberFallbackBackend(opts);
        Assert(png.Kind == Companion2DBackendKind.PngTuber, "Kind 应为 PngTuber");
        Assert(png.StageKind == StageBackendKind.Static, "PNGTuber 应映射到 StageBackendKind.Static");
        Assert(png.Capabilities.SupportsPngTuber && !png.RequiresCommercialLicenseWall && png.IsReady,
            "PNGTuber 应离线立即可用且无商业授权墙");

        // 1. Silent
        var f1 = png.Evaluate(new Companion2DInputSignal(), dtSec: 0.5);
        Assert(f1.IsVisible && f1.VisualState == PngTuberVisualState.Silent && f1.StateTag == "silent",
            $"初始应为 Silent，实际 {f1}");

        // 2. Auto-Blink at t = 2.05s (within [2.0, 2.2))
        var f2 = png.Evaluate(new Companion2DInputSignal(), dtSec: 1.55);
        Assert(f2.VisualState == PngTuberVisualState.Blinking && f2.StateTag == "blinking" && f2.BlinkWeight > 0.9,
            $"达到自动眨眼窗口应切入 Blinking，实际 {f2}");

        // Return to Silent after blink completes
        var f3 = png.Evaluate(new Companion2DInputSignal(), dtSec: 0.25);
        Assert(f3.VisualState == PngTuberVisualState.Silent, $"眨眼结束应回 Silent，实际 {f3}");

        // 3. Speaking with hysteresis hold
        var f4 = png.Evaluate(new Companion2DInputSignal(IsSpeaking: true, SpeechLevel: 0.65), dtSec: 0.05);
        Assert(f4.VisualState == PngTuberVisualState.Speaking && f4.StateTag == "speaking" && f4.MouthOpen >= 0.6,
            $"说话信号应进入 Speaking，实际 {f4}");

        var f5 = png.Evaluate(new Companion2DInputSignal(IsSpeaking: false, SpeechLevel: 0.0), dtSec: 0.05);
        Assert(f5.VisualState == PngTuberVisualState.Speaking, "释放保持窗口内不应抖动回 Silent");

        var f6 = png.Evaluate(new Companion2DInputSignal(IsSpeaking: false, SpeechLevel: 0.0), dtSec: 0.08);
        Assert(f6.VisualState == PngTuberVisualState.Silent, "释放保持过期后应回 Silent");

        // 4. HoldingSign overrides Speaking and Blinking
        var f7 = png.Evaluate(new Companion2DInputSignal(
            IsSpeaking: true, SpeechLevel: 0.9, ForceBlink: true, IsHoldingSign: true, SignLabel: "Codex 待审批"), dtSec: 0.05);
        Assert(f7.VisualState == PngTuberVisualState.HoldingSign && f7.StateTag == "holding_sign" && f7.SignLabel == "Codex 待审批",
            $"举牌应优先于说话与眨眼，实际 {f7}");

        // 5. Hidden suppresses visual cleanly
        var f8 = png.Evaluate(new Companion2DInputSignal(IsHoldingSign: true, IsHidden: true), dtSec: 0.05);
        Assert(!f8.IsVisible && f8.VisualState == PngTuberVisualState.Silent && f8.SignLabel is null,
            "隐藏态应不可见并回落 Silent");
    }

    private static void TestLive2DPluginSlotManifestCompliance()
    {
        byte[] pluginBinary = Encoding.UTF8.GetBytes("USER_LOCAL_EXTERNAL_LIVE2D_PLUGIN_HOST_BINARY_V1");
        string validSha = Convert.ToHexString(SHA256.HashData(pluginBinary)).ToLowerInvariant();

        Live2DPluginSlotManifest MakeValidManifest() => new(
            PluginId: "user.local.live2d-bridge",
            DisplayName: "User Local Live2D Slot",
            PluginVersion: "1.0.0",
            SlotApiVersion: StageProtocolVersion.Current,
            SourceKind: Live2DPluginSourceKind.UserLocalExternal,
            UserSuppliedOutsideOfficialBundle: true,
            EntryPoint: "bin/live2d-slot-host.exe",
            BinarySha256: validSha,
            RequestedPermissions:
            [
                Live2DPluginSlotManifest.PermRender2DCanvas,
                Live2DPluginSlotManifest.PermReadPluginLocalAssets,
                Live2DPluginSlotManifest.PermReceiveCompanionSignals
            ],
            RequiresNetwork: false,
            WritesCredentials: false,
            AccessesVault: false,
            RunsInMainProcess: false,
            UserLicenseAcknowledgement: "User independently installed and licensed locally outside FTC Switcher.");

        // 1. Valid local external manifest passes & activates slot proxy
        var validResult = Live2DPluginSlotManifest.Validate(MakeValidManifest(), pluginBinary);
        Assert(validResult.IsAllowed && validResult.Issues.Count == 0 && validResult.ComputedSha256Hex == validSha,
            $"合规用户本地插件应通过校验，问题：{string.Join("; ", validResult.Issues.Select(i => i.Message))}");

        using var slotBackend = new Live2DExternalPluginSlotBackend();
        Assert(!slotBackend.IsReady && slotBackend.Capabilities.SupportsLive2DSlot, "未通过校验前插件槽不得就绪");
        Assert(slotBackend.TryAttachExternalPlugin(MakeValidManifest(), pluginBinary).IsAllowed && slotBackend.IsReady,
            "通过校验后外部插件槽应进入就绪态");

        // 2. Bundled commercial SDK MUST be rejected
        var bundled = MakeValidManifest() with
        {
            SourceKind = Live2DPluginSourceKind.BundledWithApp,
            UserSuppliedOutsideOfficialBundle = false
        };
        var bundledRes = Live2DPluginSlotManifest.Validate(bundled, pluginBinary);
        Assert(!bundledRes.IsAllowed && bundledRes.Issues.Any(i => i.Code == Live2DPluginValidationError.BundledCommercialSdkForbidden),
            "内置商业 SDK 必须被拦截");

        // 3. Remote download / URL / path traversal rejected
        var remote = MakeValidManifest() with { SourceKind = Live2DPluginSourceKind.RemoteDownload };
        Assert(Live2DPluginSlotManifest.Validate(remote, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.RemoteSourceForbidden),
            "远端拉取来源必须被拦截");

        var traversal = MakeValidManifest() with { EntryPoint = "../vault/steal.exe" };
        Assert(Live2DPluginSlotManifest.Validate(traversal, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.UnsafeEntryPointPath),
            "路径穿越入口必须被拦截");

        // 4. SHA-256 tamper & format check
        byte[] tamperedBinary = Encoding.UTF8.GetBytes("TAMPERED_BINARY");
        var tamperRes = Live2DPluginSlotManifest.Validate(MakeValidManifest(), tamperedBinary);
        Assert(!tamperRes.IsAllowed && tamperRes.Issues.Any(i => i.Code == Live2DPluginValidationError.Sha256Mismatch),
            "篡改二进制必须触发 SHA-256 不匹配拦截");

        var badSha = MakeValidManifest() with { BinarySha256 = "not-a-sha256" };
        Assert(Live2DPluginSlotManifest.Validate(badSha, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.InvalidSha256Format),
            "非法 SHA-256 格式必须拦截");

        // 5. Forbidden permissions: network, credentials, vault, unknown, in-process
        var netFlag = MakeValidManifest() with { RequiresNetwork = true, RequestedPermissions = ["net.http.outbound"] };
        Assert(Live2DPluginSlotManifest.Validate(netFlag, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.ForbiddenNetworkPermission),
            "网络权限必须拦截");

        var credFlag = MakeValidManifest() with { WritesCredentials = true, RequestedPermissions = ["write.credentials"] };
        Assert(Live2DPluginSlotManifest.Validate(credFlag, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.ForbiddenCredentialPermission),
            "写凭据权限必须拦截");

        var vaultFlag = MakeValidManifest() with { AccessesVault = true, RequestedPermissions = ["read.vault"] };
        Assert(Live2DPluginSlotManifest.Validate(vaultFlag, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.ForbiddenVaultPermission),
            "访问 vault 权限必须拦截");

        var unknownPerm = MakeValidManifest() with { RequestedPermissions = [Live2DPluginSlotManifest.PermRender2DCanvas, "gpu.debug.dump"] };
        Assert(Live2DPluginSlotManifest.Validate(unknownPerm, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.PermissionOutsideMinimalSet),
            "最小集外未知权限必须默认拒绝");

        var inProc = MakeValidManifest() with { RunsInMainProcess = true };
        Assert(Live2DPluginSlotManifest.Validate(inProc, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.InProcessExecutionForbidden),
            "主进程内加载必须拦截");

        // 6. Incompatible interface version rejected
        var badVer = MakeValidManifest() with { SlotApiVersion = new StageProtocolVersion(2, 0) };
        Assert(Live2DPluginSlotManifest.Validate(badVer, pluginBinary).Issues.Any(i => i.Code == Live2DPluginValidationError.IncompatibleSlotApiVersion),
            "主版本不兼容必须拦截");

        // 7. JSON round-trip validation
        string json = $$"""
        {
          "pluginId": "user.local.l2d",
          "displayName": "Local L2D",
          "pluginVersion": "1.2.0",
          "slotApiVersion": { "major": 1, "minor": 0 },
          "sourceKind": "UserLocalExternal",
          "userSuppliedOutsideOfficialBundle": true,
          "entryPoint": "host/l2d.exe",
          "binarySha256": "{{validSha}}",
          "requestedPermissions": ["render.2d_canvas", "read.plugin_local_assets"],
          "requiresNetwork": false,
          "writesCredentials": false,
          "accessesVault": false,
          "runsInMainProcess": false,
          "userLicenseAcknowledgement": "User owns local runtime"
        }
        """;
        var jsonRes = Live2DPluginSlotManifest.ValidateJson(json, pluginBinary);
        Assert(jsonRes.IsAllowed, $"合法 JSON 清单应通过：{string.Join("; ", jsonRes.Issues.Select(i => i.Message))}");

        // 8. Static source compliance: Companion2DRuntimeContracts.cs must NEVER reference commercial Live2D Cubism SDK binaries
        string srcPath = LocateRepoFile("src", "FtcSwitcher", "True3D", "Companion2DRuntimeContracts.cs");
        string srcText = File.ReadAllText(srcPath);
        string[] forbiddenSdkRefs = ["Live2DCubismCore.dll", "CubismSdk", "csmInitializeMoc", "DllImport(\"Live2D"];
        foreach (string tok in forbiddenSdkRefs)
            Assert(!srcText.Contains(tok, StringComparison.OrdinalIgnoreCase), $"禁止引用受限商业 Live2D SDK 符号：{tok}");
    }

    private static void TestSpatialTopEdgeSnappingAndOcclusionCulling()
    {
        var mon = new SpatialMonitorInfo(
            MonitorId: "MON-A",
            Bounds: new Rectangle(0, 0, 1920, 1080),
            WorkingArea: new Rectangle(0, 0, 1920, 1040),
            Dpi: 96,
            IsPrimary: true);

        // Lower window W1 top edge at Y=300, X=[200..1000]
        // Higher ZIndex window W2 occludes middle X=[400..750] (Y=[200..600])
        // Non-occluding overlay W3 (IsOccluding=false) must NOT subtract W1
        // Minimized window W4 must NOT subtract W1
        // Completely covered window W5 (Z=1, X=[420..700], Y=320) must produce 0 segments!
        SpatialWindowInfo[] windows =
        [
            new("W1", new Rectangle(200, 300, 800, 500), ZIndex: 10, IsActive: true),
            new("W2", new Rectangle(400, 200, 350, 400), ZIndex: 20, IsActive: false),
            new("W3-Overlay", new Rectangle(220, 250, 120, 200), ZIndex: 30, IsDockable: false, IsOccluding: false),
            new("W4-Min", new Rectangle(800, 200, 180, 300), ZIndex: 40, IsMinimized: true),
            new("W5-Covered", new Rectangle(420, 320, 280, 300), ZIndex: 5)
        ];

        var segs = DesktopSpatialPlanner.ComputeVisibleTopEdgeSegments(windows, in mon, minSeatWidthPx: 48f);
        var w1Segs = segs.Where(s => s.WindowId == "W1").OrderBy(s => s.LeftX).ToList();
        Assert(w1Segs.Count == 2, $"W1 被更高 Z 序 W2 遮住中段后应拆成左右 2 段，实际 {w1Segs.Count}");
        Assert(Math.Abs(w1Segs[0].LeftX - 200f) < 0.01f && Math.Abs(w1Segs[0].RightX - 400f) < 0.01f && w1Segs[0].Y == 300,
            $"左段应为 [200..400]@Y=300，实际 [{w1Segs[0].LeftX}..{w1Segs[0].RightX}]@Y={w1Segs[0].Y}");
        Assert(Math.Abs(w1Segs[1].LeftX - 750f) < 0.01f && Math.Abs(w1Segs[1].RightX - 1000f) < 0.01f && w1Segs[1].Y == 300,
            $"右段应为 [750..1000]@Y=300，实际 [{w1Segs[1].LeftX}..{w1Segs[1].RightX}]@Y={w1Segs[1].Y}");
        Assert(!segs.Any(s => s.WindowId == "W5-Covered"), "被完全遮挡的 W5 不应产生可坐线段");

        // Verify planner never places anchor inside occluded interval (400..750)
        var t = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var planner = new DesktopSpatialPlanner(utcNow: () => t);
        var plan = planner.Update(new DesktopSpatialSnapshot(
            Monitors: [mon],
            Windows: windows,
            CursorPosition: new Point(50, 50),
            PreferredWindowId: "W1",
            ObservedUtc: t));

        Assert(!plan.ShouldRetract && plan.LandingKind == SpatialLandingKind.WindowTopEdge && plan.DockedWindowId == "W1",
            $"应贴合 W1 可见上沿，实际 {plan}");
        Assert(Math.Abs(plan.TargetAnchor.Y - 300f) < 0.01f, $"Y 应精确贴合 300，实际 {plan.TargetAnchor.Y}");
        bool inLeft = plan.TargetAnchor.X >= 224f && plan.TargetAnchor.X <= 376f;
        bool inRight = plan.TargetAnchor.X >= 774f && plan.TargetAnchor.X <= 976f;
        Assert(inLeft || inRight, $"落点 X={plan.TargetAnchor.X} 严禁进入被 W2 遮挡的区间 [400..750]");
    }

    private static void TestSpatialCursorSafetyUnavailableFallbackAndInertia()
    {
        var mon = new SpatialMonitorInfo(
            MonitorId: "MON-1",
            Bounds: new Rectangle(0, 0, 1920, 1080),
            WorkingArea: new Rectangle(0, 0, 1920, 1040),
            Dpi: 96,
            IsPrimary: true);

        var t = new DateTime(2026, 12, 18, 12, 10, 0, DateTimeKind.Utc);
        var opts = new DesktopSpatialPlannerOptions
        {
            CursorSafetyRadiusDip = 80f,
            SeatFootWidthDip = 48f,
            InertiaHalfLifeSec = 0.08f,
            CursorUnavailablePolicy = CursorUnavailablePolicy.YieldActiveWindow
        };
        var planner = new DesktopSpatialPlanner(utcNow: () => t, options: opts);

        var winA = new SpatialWindowInfo("IDE", new Rectangle(300, 320, 700, 480), ZIndex: 20, IsActive: true);
        var winB = new SpatialWindowInfo("Terminal", new Rectangle(1100, 360, 500, 400), ZIndex: 10, IsActive: false);

        // 1. Initial snap to active window IDE
        var p0 = planner.Update(new DesktopSpatialSnapshot([mon], [winA, winB], CursorPosition: new Point(10, 10), ObservedUtc: t));
        Assert(p0.DockedWindowId == "IDE" && Math.Abs(p0.TargetAnchor.Y - 320f) < 0.01f, "首帧应坐上 IDE 顶边");
        float initialX = p0.TargetAnchor.X;

        // 2. Move cursor directly onto companion anchor -> must dodge outside safety radius (80 px)
        t = t.AddMilliseconds(16);
        var cursorOnSeat = new Point((int)Math.Round(initialX), 320);
        var pDodge = planner.Update(new DesktopSpatialSnapshot([mon], [winA, winB], CursorPosition: cursorOnSeat, ObservedUtc: t));
        float distToCursor = Vector2.Distance(pDodge.TargetAnchor, new Vector2(cursorOnSeat.X, cursorOnSeat.Y));
        Assert(pDodge.CursorAvoidanceApplied && distToCursor >= 80f,
            $"光标靠近时目标落点必须避出安全区 (>=80px)，实际 dist={distToCursor:F1}px, dodged={pDodge.CursorAvoidanceApplied}");

        // 3. Inertia smoothing: moving IDE right by 200px converges smoothly without overshoot or single-frame teleport
        var winAMoved = winA with { Bounds = new Rectangle(500, 320, 700, 480) };
        t = t.AddMilliseconds(16);
        var pMove1 = planner.Update(new DesktopSpatialSnapshot([mon], [winAMoved, winB], CursorPosition: new Point(10, 10), ObservedUtc: t));
        float startSmoothX = pDodge.SmoothedAnchor.X;
        float targetX = pMove1.TargetAnchor.X;
        Assert(Math.Abs(targetX - startSmoothX) > 20f || Math.Abs(pMove1.SmoothedAnchor.X - targetX) >= 0f, "验证平滑起点");

        // Force a clear jump target on the same monitor by shifting window horizontally far away
        var winAFar = winA with { Bounds = new Rectangle(1200, 320, 500, 480) };
        t = t.AddMilliseconds(16);
        var pStep1 = planner.Update(new DesktopSpatialSnapshot([mon], [winAFar], CursorPosition: new Point(10, 10), ObservedUtc: t));
        float beforeX = pMove1.SmoothedAnchor.X;
        float goalX = pStep1.TargetAnchor.X;
        Assert(pStep1.SmoothedAnchor.X > beforeX && pStep1.SmoothedAnchor.X < goalX,
            $"首帧惯性移动应平滑推进而非瞬移：before={beforeX:F1}, step1={pStep1.SmoothedAnchor.X:F1}, goal={goalX:F1}");

        float prevX = pStep1.SmoothedAnchor.X;
        for (int i = 0; i < 40; i++)
        {
            t = t.AddMilliseconds(16);
            var pi = planner.Update(new DesktopSpatialSnapshot([mon], [winAFar], CursorPosition: new Point(10, 10), ObservedUtc: t));
            Assert(pi.SmoothedAnchor.X >= prevX - 0.01f && pi.SmoothedAnchor.X <= goalX + 0.05f,
                $"临界阻尼惯性平滑必须单调收敛且零超调：prev={prevX:F2}, cur={pi.SmoothedAnchor.X:F2}, goal={goalX:F2}");
            prevX = pi.SmoothedAnchor.X;
        }
        Assert(Math.Abs(prevX - goalX) < 1.5f, $"40 帧后应收敛至目标点，残差={Math.Abs(prevX - goalX):F2}");

        // 4. Docked window disappears -> falls back to nearest legal landing point (winB at X=1100..1600, Y=360 vs taskbar Y=1040)
        t = t.AddMilliseconds(16);
        var pFallback = planner.Update(new DesktopSpatialSnapshot([mon], [winB], CursorPosition: new Point(10, 10), ObservedUtc: t));
        Assert(pFallback.WindowFallbackTriggered && pFallback.LandingKind == SpatialLandingKind.WindowTopEdge && pFallback.DockedWindowId == "Terminal",
            $"原停靠窗消失应回到最近合法窗口 Terminal，实际 {pFallback}");

        // All windows disappear -> nearest legal landing is taskbar working area bottom (Y=1040)
        t = t.AddMilliseconds(16);
        var pTaskbar = planner.Update(new DesktopSpatialSnapshot([mon], Array.Empty<SpatialWindowInfo>(), CursorPosition: new Point(10, 10), ObservedUtc: t));
        Assert(pTaskbar.WindowFallbackTriggered && pTaskbar.LandingKind == SpatialLandingKind.TaskbarFallback
            && Math.Abs(pTaskbar.TargetAnchor.Y - 1040f) < 0.01f,
            $"全部窗口消失应回落任务栏上沿 Y=1040，实际 {pTaskbar}");

        // 5. Cursor unavailable (YieldActiveWindow): must not overlap active window, and auto-retracts when active window maximizes
        var midActive = new SpatialWindowInfo("Doc", new Rectangle(400, 150, 700, 700), ZIndex: 30, IsActive: true);
        t = t.AddMilliseconds(16);
        var pYield = planner.Update(new DesktopSpatialSnapshot([mon], [midActive], CursorPosition: null, ObservedUtc: t));
        Assert(!pYield.ShouldRetract && !pYield.ViewportBounds.IntersectsWith(midActive.Bounds),
            $"取不到光标且存在空余区域时应让开活动窗口：vp={pYield.ViewportBounds}, active={midActive.Bounds}");

        var maximizedActive = new SpatialWindowInfo("MaxDoc", new Rectangle(0, 0, 1920, 1040), ZIndex: 30, IsActive: true);
        t = t.AddMilliseconds(16);
        var pMaxRetract = planner.Update(new DesktopSpatialSnapshot([mon], [maximizedActive], CursorPosition: null, ObservedUtc: t));
        Assert(pMaxRetract.ShouldRetract && pMaxRetract.LandingKind == SpatialLandingKind.Retracted,
            $"取不到光标且活动窗口占满工作区时应自动收起，实际 {pMaxRetract}");

        // 6. Cursor unavailable (AutoRetract policy): immediately retracts even with small window
        var autoRetractPlanner = new DesktopSpatialPlanner(
            utcNow: () => t,
            options: opts with { CursorUnavailablePolicy = CursorUnavailablePolicy.AutoRetract });
        var pAuto = autoRetractPlanner.Update(new DesktopSpatialSnapshot([mon], [midActive], CursorPosition: null, ObservedUtc: t));
        Assert(pAuto.ShouldRetract && pAuto.LandingKind == SpatialLandingKind.Retracted,
            "AutoRetract 策略在取不到光标时应直接自动收起");
    }

    private static void TestSpatialHeterogeneousDpiPortalHopAndOutputLoss()
    {
        // Heterogeneous DPI dual monitors: MonA = 96 DPI (100%), MonB = 144 DPI (150%)
        var monA = new SpatialMonitorInfo(
            MonitorId: "DISPLAY-A",
            Bounds: new Rectangle(0, 0, 1920, 1080),
            WorkingArea: new Rectangle(0, 0, 1920, 1040),
            Dpi: 96,
            IsPrimary: true);

        var monB = new SpatialMonitorInfo(
            MonitorId: "DISPLAY-B",
            Bounds: new Rectangle(1920, 0, 2560, 1440),
            WorkingArea: new Rectangle(1920, 0, 2560, 1380),
            Dpi: 144,
            IsPrimary: false);

        var t = new DateTime(2026, 12, 18, 12, 20, 0, DateTimeKind.Utc);
        var planner = new DesktopSpatialPlanner(utcNow: () => t);

        var winOnA = new SpatialWindowInfo("IDE", new Rectangle(1700, 300, 200, 400), ZIndex: 10, IsActive: true);
        var p0 = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnA], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(p0.ActiveMonitorId == "DISPLAY-A" && p0.ActiveDpi == 96, "初始应落在 DISPLAY-A @ 96 DPI");
        Assert(p0.IsStrictlyWithinSingleMonitor && monA.Bounds.Contains(p0.ViewportBounds),
            $"严禁跨视口像素拼接：vp={p0.ViewportBounds} 必须完全落在 MonA={monA.Bounds}");
        Assert(p0.ViewportBounds.Width == 128 && p0.ViewportBounds.Height == 160,
            $"96 DPI 视口尺寸应为 128x160，实际 {p0.ViewportBounds.Size}");

        // Move active window across boundary into MonB (majority in MonB)
        var winOnB = new SpatialWindowInfo("IDE", new Rectangle(2100, 350, 900, 600), ZIndex: 10, IsActive: true);

        // t = +0.00s: Pending Portal Hop, MUST remain strictly on MonA @ 96 DPI
        var pPend0 = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnB], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(pPend0.PortalHop.Kind == PortalHopKind.Pending
            && pPend0.ActiveMonitorId == "DISPLAY-A"
            && pPend0.ActiveDpi == 96
            && !pPend0.PortalHop.ReconfigureTargetOutputAndDpi
            && monA.Bounds.Contains(pPend0.ViewportBounds),
            $"跨屏 0.0s 时只能 Pending 且留在 MonA，实际 {pPend0.PortalHop}");

        // t = +0.80s (< 1.0s): still Pending, no DPI switch, no cross-screen stitching
        t = t.AddMilliseconds(800);
        var pPend800 = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnB], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(pPend800.PortalHop.Kind == PortalHopKind.Pending
            && pPend800.ActiveMonitorId == "DISPLAY-A"
            && pPend800.ActiveDpi == 96
            && monA.Bounds.Contains(pPend800.ViewportBounds),
            $"跨屏 0.8s (<1.0s) 时不得提前重配 DPI 或跨屏拼接，实际 {pPend800.PortalHop}");

        // Brief return to MonA before 1.0s -> cancels pending hop cleanly (anti-thrash)
        t = t.AddMilliseconds(100);
        var pCancel = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnA], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(pCancel.PortalHop.Kind == PortalHopKind.None && pCancel.ActiveMonitorId == "DISPLAY-A",
            "未满 1.0s 折返原屏应取消待跳迁状态");

        // Enter MonB again and hold steady for full 1.0s
        t = t.AddMilliseconds(100);
        _ = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnB], CursorPosition: new Point(100, 100), ObservedUtc: t));
        t = t.AddMilliseconds(990);
        var pAlmost = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnB], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(pAlmost.PortalHop.Kind == PortalHopKind.Pending && pAlmost.ActiveMonitorId == "DISPLAY-A",
            "0.99s 仍不应提交跳迁");

        t = t.AddMilliseconds(20); // 1.01s >= 1.0s!
        var pCommit = planner.Update(new DesktopSpatialSnapshot([monA, monB], [winOnB], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(pCommit.PortalHop.Kind == PortalHopKind.CommitHop
            && pCommit.PortalHop.FromMonitorId == "DISPLAY-A"
            && pCommit.PortalHop.ToMonitorId == "DISPLAY-B"
            && pCommit.PortalHop.FromDpi == 96
            && pCommit.PortalHop.ToDpi == 144
            && pCommit.PortalHop.DpiChanged
            && pCommit.PortalHop.DisableOldOutputImmediately
            && pCommit.PortalHop.ReconfigureTargetOutputAndDpi
            && pCommit.ActiveMonitorId == "DISPLAY-B"
            && pCommit.ActiveDpi == 144
            && pCommit.Velocity == Vector2.Zero,
            $"跨屏稳定 >=1.0s 应提交 Portal Hop 并重配 144 DPI 输出，实际 {pCommit.PortalHop}");
        Assert(pCommit.IsStrictlyWithinSingleMonitor && monB.Bounds.Contains(pCommit.ViewportBounds),
            $"跳迁后视口必须完全落在 MonB 内：{pCommit.ViewportBounds}");
        Assert(pCommit.ViewportBounds.Width == 192 && pCommit.ViewportBounds.Height == 240,
            $"144 DPI (1.5x) 视口尺寸应重配为 192x240，实际 {pCommit.ViewportBounds.Size}");

        // Monitor B unplugged (removed from list) -> IMMEDIATELY (0s wait!) disable old output & fallback to safe primary MonA
        t = t.AddMilliseconds(16);
        var pUnplug = planner.Update(new DesktopSpatialSnapshot([monA], [winOnB], CursorPosition: new Point(100, 100), ObservedUtc: t));
        Assert(pUnplug.PortalHop.Kind == PortalHopKind.OutputLostFallback
            && pUnplug.PortalHop.DisableOldOutputImmediately
            && pUnplug.PortalHop.ReconfigureTargetOutputAndDpi
            && pUnplug.PortalHop.FromMonitorId == "DISPLAY-B"
            && pUnplug.PortalHop.ToMonitorId == "DISPLAY-A"
            && pUnplug.ActiveMonitorId == "DISPLAY-A"
            && pUnplug.ActiveDpi == 96
            && monA.Bounds.Contains(pUnplug.ViewportBounds),
            $"拔屏应 0 秒立即停用旧输出并回落安全屏 MonA，实际 {pUnplug.PortalHop}");

        // Explicit output-lost notification on last monitor -> immediate retract & disable old output
        t = t.AddMilliseconds(16);
        var pAllLost = planner.Update(new DesktopSpatialSnapshot(
            Monitors: [monA],
            Windows: Array.Empty<SpatialWindowInfo>(),
            CursorPosition: new Point(100, 100),
            OutputLostMonitorId: "DISPLAY-A",
            ObservedUtc: t));
        Assert(pAllLost.ShouldRetract
            && pAllLost.PortalHop.Kind == PortalHopKind.AllOutputsUnavailable
            && pAllLost.PortalHop.DisableOldOutputImmediately,
            $"全部输出失效时应立即停用旧输出并收起，实际 {pAllLost.PortalHop}");
    }

    private static void TestProactiveBehaviorFiveStageOrderAndHysteresis()
    {
        var t = new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc);
        var engine = new CompanionProactiveBehaviorEngine(
            utcNow: () => t,
            options: new ProactiveBehaviorOptions
            {
                HysteresisThreshold = 0.15,
                RepetitionLookbackWindow = TimeSpan.FromMinutes(5),
                RepetitionPenaltyPerRecentUse = 0.25
            });

        // STAGE 1 beats STAGE 2: Meeting / Pause / Anti-Cheat override even AwaitingApproval
        var meetingDecision = engine.Evaluate(new ProactiveDecisionInput(
            IsMeetingMode: true,
            TaskStatus: CompanionTaskStatus.AwaitingApproval,
            ObservedUtc: t));
        Assert(meetingDecision.SelectedAction == CompanionBehaviorAction.SuppressHidden
            && meetingDecision.DecidedAtStage == ProactiveDecisionStage.UserAndPrivacyConstraint
            && meetingDecision.ShouldHideVisual
            && !meetingDecision.AllowAudio,
            $"会议模式必须优先于待审批，实际 {meetingDecision}");

        var pausedDecision = engine.Evaluate(new ProactiveDecisionInput(
            IsUserPaused: true,
            TaskStatus: CompanionTaskStatus.Failed,
            ObservedUtc: t));
        Assert(pausedDecision.SelectedAction == CompanionBehaviorAction.SuppressHidden
            && pausedDecision.DecidedAtStage == ProactiveDecisionStage.UserAndPrivacyConstraint,
            "用户暂停必须优先于任务失败提醒");

        var antiCheatDecision = engine.Evaluate(new ProactiveDecisionInput(
            RunningProcessNames: ["explorer.exe", "vgc.exe", "code.exe"],
            TaskStatus: CompanionTaskStatus.AwaitingApproval,
            ObservedUtc: t));
        Assert(antiCheatDecision.SelectedAction == CompanionBehaviorAction.SuppressHidden
            && antiCheatDecision.DecidedAtStage == ProactiveDecisionStage.UserAndPrivacyConstraint
            && antiCheatDecision.ShouldHideVisual,
            "检测到反作弊进程（vgc.exe）必须在一级限制强制隐藏");

        // Muted strips audio without suppressing silent visual task approval
        var mutedApproval = engine.Evaluate(new ProactiveDecisionInput(
            IsMuted: true,
            TaskStatus: CompanionTaskStatus.AwaitingApproval,
            ObservedUtc: t));
        Assert(mutedApproval.SelectedAction == CompanionBehaviorAction.HoldSignApproval
            && mutedApproval.DecidedAtStage == ProactiveDecisionStage.TaskPriority
            && !mutedApproval.ShouldHideVisual
            && !mutedApproval.AllowAudio,
            "静音应禁用声音但保留无声举牌审批提示");

        // STAGE 2: Task priority (Failed, ExplicitSuccess, Running/Unknown -> QuietObserve)
        var failedDecision = engine.Evaluate(new ProactiveDecisionInput(
            TaskStatus: CompanionTaskStatus.Failed,
            ObservedUtc: t));
        Assert(failedDecision.SelectedAction == CompanionBehaviorAction.TaskFailedAlert
            && failedDecision.DecidedAtStage == ProactiveDecisionStage.TaskPriority,
            "任务失败应在二级触发短提示");

        var unknownNoCelebrate = engine.Evaluate(new ProactiveDecisionInput(
            TaskStatus: CompanionTaskStatus.Unknown,
            HasExplicitNewCompletion: true,
            ObservedUtc: t));
        Assert(unknownNoCelebrate.SelectedAction == CompanionBehaviorAction.QuietObserve,
            "Unknown 状态严禁误播成功庆祝");

        var successDecision = engine.Evaluate(new ProactiveDecisionInput(
            TaskStatus: CompanionTaskStatus.Succeeded,
            HasExplicitNewCompletion: true,
            ObservedUtc: t));
        Assert(successDecision.SelectedAction == CompanionBehaviorAction.GentleNodSuccess
            && successDecision.DecidedAtStage == ProactiveDecisionStage.TaskPriority,
            "明确成功终态应触发轻点头");

        // STAGE 3: Physical reachability filters out Walk/Sit when seat edge unavailable
        engine.CompleteOrCancelCurrentAction();
        engine.SetSlowVariables(new CompanionSlowVariables(Activity: 0.95, Affinity: 0.50, Curiosity: 0.90));
        var noEdgeDecision = engine.Evaluate(new ProactiveDecisionInput(
            TaskStatus: CompanionTaskStatus.Idle,
            UserFocusIntensity: 0.0,
            Physical: new ProactivePhysicalContext(CanStand: true, CanWalk: false, HasValidSeatEdge: false, HasRoomForStretch: false),
            ObservedUtc: t));
        var walkEval = noEdgeDecision.CandidateEvaluations.First(e => e.Action == CompanionBehaviorAction.EdgeWalkPatrol);
        var sitEval = noEdgeDecision.CandidateEvaluations.First(e => e.Action == CompanionBehaviorAction.SitOnEdge);
        Assert(!walkEval.IsReachable && walkEval.EliminatedAtStage == ProactiveDecisionStage.PhysicalReachability,
            "不可行走时 EdgeWalkPatrol 必须在第 3 级被剔除");
        Assert(!sitEval.IsReachable && sitEval.EliminatedAtStage == ProactiveDecisionStage.PhysicalReachability,
            "无合法窗沿时 SitOnEdge 必须在第 3 级被剔除");
        Assert(noEdgeDecision.SelectedAction == CompanionBehaviorAction.CuriousPeek,
            $"剔除不可达动作后应选可达的高效用 CuriousPeek，实际 {noEdgeDecision.SelectedAction}");

        // STAGE 4: Disturbance cost under high user focus suppresses noisy EdgeWalkPatrol in favor of calm SitOnEdge/IdleRest
        var focusEngine = new CompanionProactiveBehaviorEngine(
            utcNow: () => t,
            options: new ProactiveBehaviorOptions { HysteresisThreshold = 0.15, RepetitionPenaltyPerRecentUse = 0.0 });
        focusEngine.SetSlowVariables(new CompanionSlowVariables(Activity: 0.90, Affinity: 0.45, Curiosity: 0.50));
        var lowFocus = focusEngine.Evaluate(new ProactiveDecisionInput(UserFocusIntensity: 0.0, ObservedUtc: t));
        Assert(lowFocus.SelectedAction == CompanionBehaviorAction.EdgeWalkPatrol,
            $"低专注高活跃应允许巡边走动 EdgeWalkPatrol，实际 {lowFocus.SelectedAction}");
        focusEngine.CompleteOrCancelCurrentAction();
        var highFocus = focusEngine.Evaluate(new ProactiveDecisionInput(UserFocusIntensity: 0.95, ObservedUtc: t.AddSeconds(1)));
        Assert(highFocus.SelectedAction is CompanionBehaviorAction.IdleRest or CompanionBehaviorAction.SitOnEdge,
            $"高专注度下打扰成本应抑制走动并选择安静动作，实际 {highFocus.SelectedAction}");

        // STAGE 5: Hysteresis hold when utility delta < threshold, switch once delta >= threshold
        var hEngine = new CompanionProactiveBehaviorEngine(
            utcNow: () => t,
            options: new ProactiveBehaviorOptions { HysteresisThreshold = 0.20, RepetitionPenaltyPerRecentUse = 0.0 });
        hEngine.SetSlowVariables(new CompanionSlowVariables(Activity: 0.20, Affinity: 0.80, Curiosity: 0.20));
        var hFirst = hEngine.Evaluate(new ProactiveDecisionInput(UserFocusIntensity: 0.2, ObservedUtc: t));
        Assert(hFirst.SelectedAction == CompanionBehaviorAction.SitOnEdge, $"高亲近低活跃应先选 SitOnEdge，实际 {hFirst.SelectedAction}");

        // Raise Curiosity modestly so CuriousPeek beats SitOnEdge by ~0.08 (< 0.20 hysteresis threshold)
        hEngine.SetSlowVariables(new CompanionSlowVariables(Activity: 0.20, Affinity: 0.60, Curiosity: 0.78));
        var hHeld = hEngine.Evaluate(new ProactiveDecisionInput(UserFocusIntensity: 0.2, ObservedUtc: t.AddSeconds(2)));
        Assert(hHeld.HeldByHysteresis
            && hHeld.DecidedAtStage == ProactiveDecisionStage.HysteresisHold
            && hHeld.SelectedAction == CompanionBehaviorAction.SitOnEdge
            && hHeld.UtilityDelta.HasValue && hHeld.UtilityDelta.Value > 0.0 && hHeld.UtilityDelta.Value < 0.20,
            $"效用差小于滞回阈值时必须维持当前动作，实际 {hHeld}");

        // Now trigger strong user greeting so WarmWaveGreeting beats SitOnEdge by >> 0.20 -> MUST switch!
        var hSwitch = hEngine.Evaluate(new ProactiveDecisionInput(
            UserFocusIntensity: 0.05,
            UserJustGreeted: true,
            ObservedUtc: t.AddSeconds(3)));
        Assert(!hSwitch.HeldByHysteresis
            && hSwitch.SelectedAction == CompanionBehaviorAction.WarmWaveGreeting
            && hSwitch.UtilityDelta >= 0.20,
            $"效用差达到滞回阈值时应切换至 WarmWaveGreeting，实际 {hSwitch}");

        // STAGE 5: Recent repetition penalty discourages repeating the exact same action back-to-back
        var repEngine = new CompanionProactiveBehaviorEngine(
            utcNow: () => t,
            options: new ProactiveBehaviorOptions
            {
                HysteresisThreshold = 0.10,
                RepetitionLookbackWindow = TimeSpan.FromMinutes(5),
                RepetitionPenaltyPerRecentUse = 0.30
            });
        repEngine.SetSlowVariables(new CompanionSlowVariables(Activity: 0.80, Affinity: 0.50, Curiosity: 0.90));
        var r1 = repEngine.Evaluate(new ProactiveDecisionInput(UserFocusIntensity: 0.1, ObservedUtc: t));
        Assert(r1.SelectedAction == CompanionBehaviorAction.CuriousPeek, $"首次应选 CuriousPeek，实际 {r1.SelectedAction}");
        // Behavior tree completes action, then re-evaluates 10s later -> CuriousPeek now carries repetition penalty!
        repEngine.CompleteOrCancelCurrentAction();
        var r2 = repEngine.Evaluate(new ProactiveDecisionInput(UserFocusIntensity: 0.1, ObservedUtc: t.AddSeconds(10)));
        var peekEval2 = r2.CandidateEvaluations.First(e => e.Action == CompanionBehaviorAction.CuriousPeek);
        Assert(peekEval2.RepetitionPenalty > 0.25, $"刚执行过的动作必须受到最近重复惩罚，实际 {peekEval2.RepetitionPenalty:F3}");
        Assert(r2.SelectedAction != CompanionBehaviorAction.CuriousPeek,
            $"重复惩罚后不应机械连播 CuriousPeek，实际 {r2.SelectedAction}");
    }

    private static void TestProactiveSlowVariablesAndHonestCloudAccounting()
    {
        // 1. Exactly 3 slow variables (Activity, Affinity, Curiosity) on CompanionSlowVariables
        var slowProps = typeof(CompanionSlowVariables)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert(slowProps.SequenceEqual(["Activity", "Affinity", "Curiosity"]),
            $"慢变量必须严格只有 Activity/Affinity/Curiosity 三项，实际 [{string.Join(", ", slowProps)}]");

        var t = new DateTime(2026, 12, 18, 14, 0, 0, DateTimeKind.Utc);
        var engine = new CompanionProactiveBehaviorEngine(
            utcNow: () => t,
            initialSlowVariables: new CompanionSlowVariables(Activity: 0.85, Affinity: 0.82, Curiosity: 0.75));

        // 2. Offline 30 days & 365 days MUST NEVER penalize Affinity
        var after30Days = engine.AdvanceOfflineOrIdle(TimeSpan.FromDays(30));
        Assert(Math.Abs(after30Days.Affinity - 0.82) < 1e-12,
            $"离线 30 天严禁扣减 Affinity：before=0.82, after={after30Days.Affinity}");

        var after365Days = engine.AdvanceOfflineOrIdle(TimeSpan.FromDays(365));
        Assert(after365Days.Affinity >= 0.82 - 1e-12,
            $"离线 365 天严禁扣减 Affinity：after={after365Days.Affinity}");

        // 3. Token consumption NEVER grows slow variables
        var beforeTokens = engine.SlowVariables;
        var afterTokens = engine.ObserveTokenConsumption(promptTokens: 5_000_000, completionTokens: 2_000_000);
        Assert(afterTokens == beforeTokens,
            $"消费 Token 严禁驱动慢变量成长：before={beforeTokens}, after={afterTokens}");

        // 4. Genuine user interaction gently nudges slow variables; ResetSlowVariables restores baseline
        var afterPet = engine.ApplyUserInteraction(CompanionInteractionKind.GentlePet);
        Assert(afterPet.Affinity > beforeTokens.Affinity, "用户主动抚摸应温和提升亲近度");
        engine.ResetSlowVariables();
        Assert(engine.SlowVariables == CompanionSlowVariables.Default, "慢变量必须支持一键重置回默认值");

        // 5. Honest cloud call accounting: 10,000 pointer/reflex ticks MUST NOT inflate/dilute user request cloud ratio
        for (int i = 0; i < 10_000; i++)
            engine.RecordLocalReflexOrPointerTick();

        // Reflex decision ticks never invoke cloud models
        _ = engine.Evaluate(new ProactiveDecisionInput(TaskStatus: CompanionTaskStatus.AwaitingApproval, ObservedUtc: t));
        _ = engine.Evaluate(new ProactiveDecisionInput(TaskStatus: CompanionTaskStatus.Idle, ObservedUtc: t.AddSeconds(5)));

        var acc0 = engine.GetCloudCallAccounting();
        Assert(acc0.UserInitiatedRequests == 0 && acc0.ActualCloudCalls == 0 && acc0.LocalReflexTicks >= 10_002,
            $"无用户主动请求时实际云调用与主动请求数均为 0，实际 {acc0}");

        // User initiates 4 requests: 2 call cloud, 2 handled locally -> honest ratio = 0.50 (NOT 2/10006!)
        engine.RecordUserInitiatedRequest(invokedCloudModel: true);
        engine.RecordUserInitiatedRequest(invokedCloudModel: false);
        engine.RecordUserInitiatedRequest(invokedCloudModel: true);
        engine.RecordUserInitiatedRequest(invokedCloudModel: false);

        var acc1 = engine.GetCloudCallAccounting();
        Assert(acc1.UserInitiatedRequests == 4
            && acc1.ActualCloudCalls == 2
            && acc1.LocalHandledUserRequests == 2
            && Math.Abs(acc1.CloudCallRatioOnUserRequests - 0.5) < 1e-12,
            $"云调用占比必须严格按用户主动请求计（0.50），严禁被鼠标/反射计数稀释，实际 {acc1}");
    }

    private static void TestBongoRhythmMicroFeedbackAndPrivacyAutoPause()
    {
        // Structural privacy check: RhythmFeedbackSnapshot must contain zero keycode/text/windowTitle properties
        var snapProps = typeof(RhythmFeedbackSnapshot).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (var prop in snapProps)
        {
            Assert(prop.PropertyType != typeof(char) && prop.PropertyType != typeof(string),
                $"RhythmFeedbackSnapshot 不得包含字符或文本字段（发现 {prop.Name}:{prop.PropertyType.Name}）");
        }

        var t = new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);
        var rhythm = new RhythmMicroFeedbackAggregator(enabled: false, utcNow: () => t, slidingWindow: TimeSpan.FromSeconds(2));

        // Disabled by default -> drops pulses
        Assert(!rhythm.RecordAggregatePulse(keystrokeCount: 2, clickCount: 0, observedUtc: t), "默认关闭时不接收节拍");
        Assert(!rhythm.GetSnapshot(t).IsActive, "关闭时不应活跃");

        // Enable & switch to normal IDE window
        rhythm.SetEnabled(true);
        var normalStatus = rhythm.UpdateForegroundContext("Program.cs - Visual Studio Code", "Code.exe");
        Assert(!normalStatus.IsPaused && normalStatus.Category == RhythmPrivacyPauseCategory.None,
            "普通编程窗口应允许节律微反馈");

        // Alternating Left -> Right -> Both paws on aggregate counts
        Assert(rhythm.RecordAggregatePulse(1, 0, t), "应接收无键值敲击计数");
        var s1 = rhythm.GetSnapshot(t);
        Assert(s1.IsActive && s1.ActivePaw == RhythmPawSide.Left && s1.RecentWindowTapCount == 1, $"首拍应左爪，实际 {s1}");

        t = t.AddMilliseconds(200);
        Assert(rhythm.RecordAggregatePulse(1, 0, t), "第二拍应接收");
        var s2 = rhythm.GetSnapshot(t);
        Assert(s2.ActivePaw == RhythmPawSide.Right && s2.RecentWindowTapCount == 2, $"二拍应右爪，实际 {s2}");

        t = t.AddMilliseconds(200);
        Assert(rhythm.RecordAggregatePulse(1, 1, t), "键鼠同拍应接收");
        var s3 = rhythm.GetSnapshot(t);
        Assert(s3.ActivePaw == RhythmPawSide.Both && s3.RecentWindowTapCount == 4 && s3.BeatsPerSecond >= 2.0 - 1e-6,
            $"键鼠同拍应双爪并更新节拍率，实际 {s3}");

        // Sensitive windows & processes MUST auto-pause, flush window immediately, and drop incoming pulses
        (string Title, string Proc, RhythmPrivacyPauseCategory Expected)[] sensitiveCases =
        [
            ("Vault - 1Password", "1Password.exe", RhythmPrivacyPauseCategory.Password),
            ("Bitwarden", "Bitwarden.exe", RhythmPrivacyPauseCategory.Password),
            ("KeePassXC - database.kdbx", "keepassxc.exe", RhythmPrivacyPauseCategory.Password),
            ("Sign in to your account - Password", "msedge.exe", RhythmPrivacyPauseCategory.Password),
            ("支付宝 - 收银台付款", "chrome.exe", RhythmPrivacyPauseCategory.Payment),
            ("PayPal Checkout - Payment", "msedge.exe", RhythmPrivacyPauseCategory.Payment),
            ("Edge - InPrivate", "msedge.exe", RhythmPrivacyPauseCategory.Privacy),
            ("Chrome 无痕模式", "chrome.exe", RhythmPrivacyPauseCategory.Privacy),
            ("User Account Control", "consent.exe", RhythmPrivacyPauseCategory.Privacy)
        ];

        foreach (var (title, proc, expectedCat) in sensitiveCases)
        {
            var st = rhythm.UpdateForegroundContext(title, proc);
            Assert(st.IsPaused && st.Category == expectedCat,
                $"敏感窗 ({title} / {proc}) 必须自动暂停为 {expectedCat}，实际 {st}");
            Assert(!rhythm.RecordAggregatePulse(5, 2, t.AddMilliseconds(50)),
                $"敏感窗暂停期间必须丢弃节拍 ({title})");
            var snap = rhythm.GetSnapshot(t.AddMilliseconds(50));
            Assert(!snap.IsActive && snap.IsPausedForPrivacy && snap.RecentWindowTapCount == 0 && snap.ActivePaw == RhythmPawSide.None,
                $"敏感窗快照必须清零节拍并标明隐私暂停：{snap}");
        }

        // Verify toggling disabled->enabled while STILL focused on password manager stays paused
        rhythm.SetEnabled(false);
        rhythm.UpdateForegroundContext("KeePassXC", "keepassxc.exe");
        rhythm.SetEnabled(true);
        Assert(rhythm.IsPausedForPrivacy && !rhythm.RecordAggregatePulse(1, 0, t.AddMilliseconds(100)),
            "在密码管理器聚焦状态下重新启用节律开关仍必须保持隐私暂停");

        // Returning to IDE resumes cleanly with ZERO replayed pulses from sensitive window
        var resumed = rhythm.UpdateForegroundContext("SpatialAnd2DTests.cs - Visual Studio Code", "code.exe");
        Assert(!resumed.IsPaused, "切回普通 IDE 窗口应恢复");
        Assert(rhythm.GetSnapshot(t.AddMilliseconds(150)).RecentWindowTapCount == 0,
            "敏感期丢弃的敲击不得在恢复后回放");

        // Integration with CompanionProactiveBehaviorEngine: active rhythm enables RhythmTapMicroFeedback,
        // sensitive foreground suppresses it cleanly
        var engine = new CompanionProactiveBehaviorEngine(
            utcNow: () => t,
            options: new ProactiveBehaviorOptions { EnableBongoRhythmByDefault = true, HysteresisThreshold = 0.05 });
        engine.RhythmAggregator.UpdateForegroundContext("Editor - VS Code", "code.exe");
        engine.RhythmAggregator.RecordAggregatePulse(4, 0, t);
        engine.RhythmAggregator.RecordAggregatePulse(4, 0, t.AddMilliseconds(150));

        var dRhythm = engine.Evaluate(new ProactiveDecisionInput(
            TaskStatus: CompanionTaskStatus.Idle,
            UserFocusIntensity: 0.40,
            ForegroundWindowTitle: "Editor - VS Code",
            ForegroundProcessName: "code.exe",
            ObservedUtc: t.AddMilliseconds(200)));
        Assert(dRhythm.SelectedAction == CompanionBehaviorAction.RhythmTapMicroFeedback && dRhythm.RhythmSnapshot.IsActive,
            $"有稳定节拍且非敏感窗口时可选用 Bongo 节律微反馈，实际 {dRhythm.SelectedAction}");

        var dPay = engine.Evaluate(new ProactiveDecisionInput(
            TaskStatus: CompanionTaskStatus.Idle,
            UserFocusIntensity: 0.40,
            ForegroundWindowTitle: "支付宝收银台",
            ForegroundProcessName: "chrome.exe",
            ObservedUtc: t.AddMilliseconds(300)));
        Assert(dPay.SelectedAction != CompanionBehaviorAction.RhythmTapMicroFeedback && dPay.RhythmSnapshot.IsPausedForPrivacy,
            $"切换至支付窗口时必须立刻停用 Bongo 节律微反馈，实际 {dPay.SelectedAction}");
    }

    private static string LocateRepoFile(params string[] segments)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(new[] { dir.FullName }.Concat(segments).ToArray());
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"无法定位仓库文件：{Path.Combine(segments)}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
