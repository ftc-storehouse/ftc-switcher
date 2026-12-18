using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FtcSwitcher.Tests;

internal static class StreamHostSr1Tests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("STREAM_HOST_SR1_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"STREAM_HOST_SR1_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        // Must run FIRST in a pristine process before anything could touch native graphics/MF modules.
        TestIsolatedStreamHostLifecycleZeroDllAndUnder10MiB();
        TestFrameChangeDetectorAndZeroFpsIdleLoop();
        TestCodecProbeOrderFallbackAndFtv1Compat();
        TestWgcWindowCapturerInvalidAndFallback();
        TestRealWindowWgcViaStreamHost();
        AssertNoForbiddenModulesLoaded("测试结束复核");
    }

    private static void TestIsolatedStreamHostLifecycleZeroDllAndUnder10MiB()
    {
        AssertNoForbiddenModulesLoaded("启动前基线");

        // Static security contract: de-elevation + KillOnJobClose Job Object, zero native GPU/MF imports in bridge.
        string bridgeSrc = File.ReadAllText(P0FoundationTests.LocateRepoFile("src", "FtcSwitcher", "StreamHostClientBridge.cs"));
        Assert(bridgeSrc.Contains("StartupElevationService.TryStartDeElevated", StringComparison.Ordinal),
            "StreamHostClientBridge 必须经 StartupElevationService.TryStartDeElevated 降权启动");
        Assert(bridgeSrc.Contains("HiddenChildProcessJob", StringComparison.Ordinal),
            "StreamHostClientBridge 必须绑定 KillOnJobClose Job Object (HiddenChildProcessJob)");
        Assert(!bridgeSrc.Contains("DllImport(\"d3d11.dll\"", StringComparison.OrdinalIgnoreCase)
            && !bridgeSrc.Contains("DllImport(\"dxgi.dll\"", StringComparison.OrdinalIgnoreCase)
            && !bridgeSrc.Contains("DllImport(\"mfplat.dll\"", StringComparison.OrdinalIgnoreCase),
            "StreamHostClientBridge 不得直接导入 d3d11.dll/dxgi.dll/mfplat.dll");

        string? hostExe = StreamHostClientBridge.ResolveHostExecutablePath();
        Assert(!string.IsNullOrWhiteSpace(hostExe) && File.Exists(hostExe),
            "无法定位 FtcSwitcher.exe（请先构建 src/FtcSwitcher）");

        string lastCap = "unknown";
        string lastEnc = "unknown";
        byte lastCodec = 0;
        int lastPid = 0;
        long totalFrames = 0;

        for (int round = 1; round <= 2; round++)
        {
            using var bridge = new StreamHostClientBridge();
            var firstFrameReady = new ManualResetEventSlim(false);
            var keyFrameReady = new ManualResetEventSlim(false);
            long framesInRound = 0;
            byte[]? firstPacket = null;
            ScreenStreamStats? activeStats = null;
            var logs = new ConcurrentQueue<string>();

            bridge.FrameEncoded += pkt =>
            {
                if (pkt.Length > MobileScreenStreamService.PacketHeaderSize
                    && pkt[0] == (byte)'F' && pkt[1] == (byte)'T' && pkt[2] == (byte)'V' && pkt[3] == (byte)'1')
                {
                    long count = Interlocked.Increment(ref framesInRound);
                    if (firstPacket is null)
                    {
                        firstPacket = pkt;
                        firstFrameReady.Set();
                    }
                    else if (count >= 2)
                    {
                        keyFrameReady.Set();
                    }
                }
            };
            bridge.StatsUpdated += st =>
            {
                if (st.IsStreaming && !string.Equals(st.EncoderBackend, "idle", StringComparison.OrdinalIgnoreCase))
                    activeStats = st;
            };
            bridge.LogEmitted += logs.Enqueue;

            var (ok, msg) = bridge.Start(new ScreenStreamOptions(Mode: "desktop", TargetHwnd: 0, TargetFps: 15, MaxWidth: 640, BitrateKbps: 1000));
            Assert(ok, $"第 {round} 轮启动 --stream-host 失败：{msg} | logs={string.Join(" ; ", logs)}");
            Assert(bridge.IsDeElevated, "子进程必须标记为降权启动");
            int childPid = bridge.ChildPid ?? 0;
            Assert(childPid > 0, "启动后应获取到有效 --stream-host 子进程 PID");
            lastPid = childPid;

            Assert(firstFrameReady.Wait(8000), $"第 {round} 轮未在 8s 内收到 FTV1 帧 | logs={string.Join(" ; ", logs)}");
            Assert(firstPacket is not null, "首帧数据为空");
            byte codec = firstPacket![5];
            ushort w = BinaryPrimitives.ReadUInt16LittleEndian(firstPacket.AsSpan(8, 2));
            ushort h = BinaryPrimitives.ReadUInt16LittleEndian(firstPacket.AsSpan(10, 2));
            Assert(codec is MobileScreenStreamService.CodecH264 or MobileScreenStreamService.CodecJpeg
                or MobileScreenStreamService.CodecHevc or MobileScreenStreamService.CodecAv1,
                $"收到未知 FTV1 codec id: {codec}");
            Assert(w >= 320 && h >= 180, $"FTV1 帧尺寸异常：{w}x{h}");

            bridge.RequestKeyFrame();
            _ = keyFrameReady.Wait(1500);

            var snapStats = activeStats ?? bridge.GetStats();
            lastCap = snapStats.CaptureBackend;
            lastEnc = snapStats.EncoderBackend;
            lastCodec = codec;
            Assert(!string.IsNullOrWhiteSpace(lastEnc) && !string.Equals(lastEnc, "idle", StringComparison.OrdinalIgnoreCase),
                "应回传有效的 ScreenStreamStats.EncoderBackend");
            totalFrames += Volatile.Read(ref framesInRound);

            bridge.Stop();
            Assert(!bridge.IsStreaming, "Stop 后 IsStreaming 必须为 false");
            Assert(bridge.ChildPid is null, "Stop 后 ChildPid 必须清空");
            Assert(WaitForProcessExit(childPid, 2500), $"Stop 后 --stream-host 子进程 PID={childPid} 未退出");
            AssertNoForbiddenModulesLoaded($"第 {round} 轮 Stop 后");

            firstFrameReady.Dispose();
            keyFrameReady.Dispose();
        }

        // Invalid window hwnd must fail cleanly without leaving an orphan child process.
        using (var badBridge = new StreamHostClientBridge())
        {
            var (badOk, _) = badBridge.Start(new ScreenStreamOptions(Mode: "window", TargetHwnd: 0x7FFF, TargetFps: 15, MaxWidth: 640, BitrateKbps: 1000));
            Assert(!badOk, "无效窗口句柄应拒绝启动");
            Assert(badBridge.ChildPid is null, "启动失败后不得残留 --stream-host 子进程");
        }

        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        ProcessMemoryTrimmer.TrimIdleMemory(force: true, minCooldownMs: 0);
        double wsMb = ProcessMemoryTrimmer.GetCurrentWorkingSetBytes() / (1024.0 * 1024.0);
        double privWsMb = ProcessMemoryTrimmer.GetCurrentPrivateWorkingSetBytes() / (1024.0 * 1024.0);
        AssertNoForbiddenModulesLoaded("TrimIdleMemory 后");
        Assert(wsMb < 10.0, $"子进程退出后主进程工作集必须 < 10.0 MiB，实测 {wsMb:F2} MiB (PrivWS={privWsMb:F2} MiB)");

        Console.WriteLine($"[PASS] Isolation: exe={Path.GetFileName(hostExe)} lastPid={lastPid} cap=\"{lastCap}\" enc=\"{lastEnc}\" codec={lastCodec} frames={totalFrames} WS={wsMb:F2}MiB PrivWS={privWsMb:F2}MiB d3d11=false dxgi=false mfplat=false");
    }

    private static void TestFrameChangeDetectorAndZeroFpsIdleLoop()
    {
        // 1. Unit-test exact BGRA FrameChangeDetector
        var det = new MobileScreenStreamService.FrameChangeDetector();
        var frameA = new byte[64 * 4];
        Array.Fill<byte>(frameA, 0x2A);
        var frameASame = (byte[])frameA.Clone();
        var frameBDiff = (byte[])frameA.Clone();
        frameBDiff[^1] = 0x2B;

        Assert(det.ShouldEmitFrame(frameA, capturerReportedDirty: true, out bool forced1) && forced1, "首帧必须发送且为强制关键帧");
        Assert(!det.ShouldEmitFrame(frameASame, capturerReportedDirty: false, out _), "无脏区时必须跳过发送");
        Assert(!det.ShouldEmitFrame(frameASame, capturerReportedDirty: true, out _), "像素未变化时即使 capturer 报 dirty 也必须跳过");
        Assert(det.ShouldEmitFrame(frameBDiff, capturerReportedDirty: true, out bool forcedDiff) && !forcedDiff, "单字节变化必须触发发送");
        det.RequestKeyFrame();
        Assert(det.ShouldEmitFrame(frameBDiff, capturerReportedDirty: false, out bool forcedWake) && forcedWake, "RequestKeyFrame 必须立即唤醒并标记强制关键帧");
        Assert(!det.ShouldEmitFrame(frameBDiff, capturerReportedDirty: false, out _), "唤醒后静止画面应再次进入 0 FPS 跳过");

        // 2. End-to-end loop test with mock capturer (always reports dirty=true) + mock encoder
        var capturer = new MockCapturer(320, 180, alwaysReportDirty: true);
        var encoder = new MockEncoder(MobileScreenStreamService.CodecAv1, "Mock AV1 HW", needsNv12: false, emitFrame: true);
        var frames = new ConcurrentQueue<byte[]>();
        using var frameEvent = new AutoResetEvent(false);
        ScreenStreamStats? zeroFpsStats = null;

        using var svc = new MobileScreenStreamService(
            _ => capturer,
            (_, _, _, _, _) => (encoder, MobileScreenStreamService.DefaultCodecProbeOrder.Count));
        svc.FrameEncoded += pkt =>
        {
            frames.Enqueue(pkt);
            frameEvent.Set();
        };
        svc.StatsUpdated += st =>
        {
            if (st.IsStreaming && st.FramesSent >= 1 && st.ActualFps == 0.0)
                zeroFpsStats = st;
        };

        var (ok, msg) = svc.Start(new ScreenStreamOptions(Mode: "desktop", TargetHwnd: 0, TargetFps: 30, MaxWidth: 640, BitrateKbps: 1000));
        Assert(ok, $"Mock 串流启动失败：{msg}");
        Assert(frameEvent.WaitOne(2000), "Mock 串流未发出首帧");
        Assert(frames.TryDequeue(out var pkt1) && pkt1 is not null, "应读取到首帧");
        Assert((pkt1![4] & MobileScreenStreamService.FlagKeyFrame) != 0, "首帧应带 FlagKeyFrame");

        // Hold static for >2.2s (two 1s stats windows so second window has 0 frames even with first frame in window 1)
        long countAfterFirst = svc.GetStats().FramesSent;
        Assert(countAfterFirst == 1, $"静止首帧后应仅发送 1 帧，实际 {countAfterFirst}");
        Thread.Sleep(2200);
        long countAfterIdle = svc.GetStats().FramesSent;
        Assert(countAfterIdle == 1, $"静止期间应为 0 FPS（不再发送任何帧），实际增至 {countAfterIdle}");
        Assert(zeroFpsStats is not null || svc.GetStats().ActualFps == 0.0,
            $"静止期间 ActualFps 应归零，实际 {svc.GetStats().ActualFps}");

        // RequestKeyFrame must wake immediately while still static
        var wakeSw = Stopwatch.StartNew();
        svc.RequestKeyFrame();
        Assert(frameEvent.WaitOne(500), "RequestKeyFrame 未在 500ms 内立即唤醒发帧");
        wakeSw.Stop();
        Assert(frames.TryDequeue(out var pkt2) && pkt2 is not null, "应收到唤醒关键帧");
        Assert((pkt2![4] & MobileScreenStreamService.FlagKeyFrame) != 0, "唤醒帧应带 FlagKeyFrame");
        Assert(svc.GetStats().FramesSent == 2, $"唤醒后应为 2 帧，实际 {svc.GetStats().FramesSent}");

        // Mutating 1 pixel must trigger another frame
        capturer.MutatePixel(0xFE);
        Assert(frameEvent.WaitOne(500), "像素变化后未触发新帧");
        Assert(svc.GetStats().FramesSent == 3, $"像素变化后应为 3 帧，实际 {svc.GetStats().FramesSent}");

        svc.Stop();
        Console.WriteLine($"[PASS] ZeroFpsIdle: staticFrames=0 over 2.2s, actualFps=0.0, keyFrameWake={wakeSw.ElapsedMilliseconds}ms");
    }

    private static void TestCodecProbeOrderFallbackAndFtv1Compat()
    {
        Assert(MobileScreenStreamService.PacketHeaderSize == 24, "FTV1 包头长度必须保持 24 字节");
        Assert(MobileScreenStreamService.CodecH264 == 1, "CodecH264 必须保持 1");
        Assert(MobileScreenStreamService.CodecJpeg == 2, "CodecJpeg 必须保持 2");
        Assert(MobileScreenStreamService.CodecHevc == 3, "CodecHevc 应为 3");
        Assert(MobileScreenStreamService.CodecAv1 == 4, "CodecAv1 应为 4");

        var order = MobileScreenStreamService.DefaultCodecProbeOrder;
        Assert(order.Count == 4, $"期望 4 级 MF 探测顺序，实际 {order.Count}");
        Assert(order[0].CodecId == MobileScreenStreamService.CodecAv1 && order[0].HardwareOnly, "第 1 顺位必须为 AV1 硬件 MFT");
        Assert(order[1].CodecId == MobileScreenStreamService.CodecHevc && order[1].HardwareOnly, "第 2 顺位必须为 HEVC 硬件 MFT");
        Assert(order[2].CodecId == MobileScreenStreamService.CodecH264 && order[2].HardwareOnly, "第 3 顺位必须为 H.264 硬件 MFT");
        Assert(order[3].CodecId == MobileScreenStreamService.CodecH264 && !order[3].HardwareOnly, "第 4 顺位必须为 H.264 软件/通用 MFT");

        // Probe selection matrix: AV1 -> HEVC -> H.264 HW -> H.264 SW -> JPEG
        static (byte Codec, string Name, int ProbedCount) SimulateSelect(params int[] acceptIndices)
        {
            var probed = new List<string>();
            int idx = 0;
            var (enc, _) = MobileScreenStreamService.SelectEncoderWithFallback(
                MobileScreenStreamService.DefaultCodecProbeOrder,
                0,
                spec =>
                {
                    int cur = idx++;
                    probed.Add(spec.CodecLabel);
                    return acceptIndices.Contains(cur)
                        ? new MockEncoder(spec.CodecId, $"Mock {(spec.HardwareOnly ? "HW" : "SW")} {spec.CodecLabel}", false, true)
                        : null;
                },
                () => new MockEncoder(MobileScreenStreamService.CodecJpeg, "Mock JPEG", false, true));
            using (enc) return (enc.CodecId, enc.BackendName, probed.Count);
        }

        var r0 = SimulateSelect(0, 1, 2, 3);
        Assert(r0.Codec == MobileScreenStreamService.CodecAv1 && r0.ProbedCount == 1, "AV1 可用时应优先选中 AV1 并停止探测");
        var r1 = SimulateSelect(1, 2, 3);
        Assert(r1.Codec == MobileScreenStreamService.CodecHevc && r1.ProbedCount == 2, "AV1 不可用时应回退 HEVC");
        var r2 = SimulateSelect(2, 3);
        Assert(r2.Codec == MobileScreenStreamService.CodecH264 && r2.Name.Contains("HW") && r2.ProbedCount == 3, "AV1/HEVC 不可用时应回退 H.264 硬件");
        var r3 = SimulateSelect(3);
        Assert(r3.Codec == MobileScreenStreamService.CodecH264 && r3.Name.Contains("SW") && r3.ProbedCount == 4, "硬件均不可用时应回退 H.264 软件");
        var r4 = SimulateSelect();
        Assert(r4.Codec == MobileScreenStreamService.CodecJpeg && r4.ProbedCount == 4, "全部 MF 失败时应回退 JPEG");

        Assert(MobileScreenStreamService.MfH264HardwareEncoder.FormatBackendName("NVIDIA AV1 Encoder MFT", order[0]) == "NVIDIA AV1 Encoder MFT",
            "已有编码标签时应保留原始友好名");
        Assert(MobileScreenStreamService.MfH264HardwareEncoder.FormatBackendName("Vendor Enc", order[1]) == "Vendor Enc (HEVC)",
            "缺少编码标签时应补充编码名");

        // Runtime step-down fallback: AV1 emits null -> HEVC emits null -> H.264 emits valid frame
        var capturer = new MockCapturer(320, 180, alwaysReportDirty: false);
        byte[]? emitted = null;
        using var emittedEv = new ManualResetEventSlim(false);
        using var svc = new MobileScreenStreamService(
            _ => capturer,
            (startIdx, _, _, _, _) => startIdx switch
            {
                0 => (new MockEncoder(MobileScreenStreamService.CodecAv1, "Stalled AV1 HW", false, emitFrame: false), 1),
                1 => (new MockEncoder(MobileScreenStreamService.CodecHevc, "Stalled HEVC HW", false, emitFrame: false), 2),
                _ => (new MockEncoder(MobileScreenStreamService.CodecH264, "Healthy H.264 HW", false, emitFrame: true), 3)
            });
        svc.FrameEncoded += pkt =>
        {
            if (emitted is null)
            {
                emitted = pkt;
                emittedEv.Set();
            }
        };
        var (ok, msg) = svc.Start(new ScreenStreamOptions(Mode: "desktop", TargetHwnd: 0, TargetFps: 60, MaxWidth: 640, BitrateKbps: 1000));
        Assert(ok, msg);
        Assert(emittedEv.Wait(4000), "运行时编码器阶梯回退未在 4s 内出流");
        Assert(emitted is not null && emitted[5] == MobileScreenStreamService.CodecH264,
            $"运行时回退后应输出 H.264，实际 codec={emitted?[5]}");
        Assert(svc.GetStats().EncoderBackend == "Healthy H.264 HW",
            $"运行时回退后应记录实际编码器名，实际 {svc.GetStats().EncoderBackend}");
        svc.Stop();

        // FTV1 backward-compatible header check
        byte[] payload = [0xDE, 0xAD, 0xBE, 0xEF];
        foreach (byte c in new[] { MobileScreenStreamService.CodecH264, MobileScreenStreamService.CodecJpeg, MobileScreenStreamService.CodecHevc, MobileScreenStreamService.CodecAv1 })
        {
            var pkt = MobileScreenStreamService.PackVideoFrame(MobileScreenStreamService.FlagKeyFrame, c, 60, 1280, 720, 42, 123456, payload);
            Assert(pkt.Length == 28, "FTV1 包长度应为 24 + payload");
            Assert(pkt[0] == 'F' && pkt[1] == 'T' && pkt[2] == 'V' && pkt[3] == '1', "FTV1 magic 必须不变");
            Assert(pkt[4] == MobileScreenStreamService.FlagKeyFrame && pkt[5] == c, "flags/codec 字段不匹配");
            Assert(BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(6, 2)) == 60, "fps 字段不匹配");
            Assert(BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(8, 2)) == 1280, "width 字段不匹配");
            Assert(BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(10, 2)) == 720, "height 字段不匹配");
            Assert(BinaryPrimitives.ReadUInt32LittleEndian(pkt.AsSpan(12, 4)) == 42, "seq 字段不匹配");
            Assert(BinaryPrimitives.ReadInt64LittleEndian(pkt.AsSpan(16, 8)) == 123456, "tsUs 字段不匹配");
            Assert(pkt.AsSpan(24).SequenceEqual(payload), "payload 不匹配");
        }

        Console.WriteLine("[PASS] CodecFallback: AV1->HEVC->H.264(HW)->H.264(SW)->JPEG + runtime step-down + FTV1 compat");
    }

    private static void TestWgcWindowCapturerInvalidAndFallback()
    {
        var c0 = WgcWindowCapturer.TryCreate(IntPtr.Zero, out var reason0);
        Assert(c0 is null && !string.IsNullOrWhiteSpace(reason0), "空句柄调用 WGC 必须返回 null 并给出原因");
        var cBad = WgcWindowCapturer.TryCreate(new IntPtr(0x7FFF), out var reasonBad);
        Assert(cBad is null && !string.IsNullOrWhiteSpace(reasonBad), "无效句柄调用 WGC 必须返回 null 并给出原因");

        using var okCap = MobileScreenStreamService.CreateWindowCapturer(
            new IntPtr(1234),
            _ => new MockCapturer(320, 180, false, "MockWGC"),
            _ => new MockCapturer(320, 180, false, "MockFallback"));
        Assert(okCap.BackendName == "MockWGC", "WGC 成功时应优先使用 WGC");

        using var nullFallback = MobileScreenStreamService.CreateWindowCapturer(
            new IntPtr(1234),
            _ => null,
            _ => new MockCapturer(320, 180, false, "MockFallback"));
        Assert(nullFallback.BackendName == "MockFallback", "WGC 返回 null 时必须回退");

        using var throwFallback = MobileScreenStreamService.CreateWindowCapturer(
            new IntPtr(1234),
            _ => throw new COMException("simulated WGC failure"),
            _ => new MockCapturer(320, 180, false, "MockFallback"));
        Assert(throwFallback.BackendName == "MockFallback", "WGC 抛异常时必须回退");

        using var defaultFallback = MobileScreenStreamService.CreateWindowCapturer(IntPtr.Zero);
        Assert(defaultFallback is MobileScreenStreamService.SingleWindowPrivacyCapturer,
            "默认回退必须为 SingleWindowPrivacyCapturer");

        Console.WriteLine("[PASS] WgcFallback: invalid hwnd + null/exception fallback -> SingleWindowPrivacyCapturer");
    }

    private static void TestRealWindowWgcViaStreamHost()
    {
        IntPtr hwnd = IntPtr.Zero;
        using var ready = new ManualResetEventSlim(false);
        using var closeReq = new ManualResetEventSlim(false);
        Form? testForm = null;

        var uiThread = new Thread(() =>
        {
            testForm = new Form
            {
                Text = "FtcSwitcher SR-1 WGC Probe",
                FormBorderStyle = FormBorderStyle.FixedSingle,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(80, 80),
                ClientSize = new Size(320, 200),
                BackColor = Color.FromArgb(24, 92, 168),
                ShowInTaskbar = true,
                TopMost = false
            };
            testForm.Shown += (_, _) =>
            {
                hwnd = testForm.Handle;
                ready.Set();
            };
            using var timer = new System.Windows.Forms.Timer { Interval = 30 };
            timer.Tick += (_, _) =>
            {
                if (closeReq.IsSet)
                {
                    timer.Stop();
                    testForm.Close();
                }
            };
            timer.Start();
            Application.Run(testForm);
        });
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.IsBackground = true;
        uiThread.Start();

        try
        {
            Assert(ready.Wait(3000) && hwnd != IntPtr.Zero, "未能创建测试目标窗口");

            using var bridge = new StreamHostClientBridge();
            using var gotFrame = new ManualResetEventSlim(false);
            byte[]? pkt = null;
            ScreenStreamStats? activeStats = null;
            var logs = new ConcurrentQueue<string>();

            bridge.FrameEncoded += data =>
            {
                if (pkt is null && data.Length > MobileScreenStreamService.PacketHeaderSize
                    && data[0] == (byte)'F' && data[1] == (byte)'T' && data[2] == (byte)'V' && data[3] == (byte)'1')
                {
                    pkt = data;
                    gotFrame.Set();
                }
            };
            bridge.StatsUpdated += st =>
            {
                if (st.IsStreaming && !string.Equals(st.CaptureBackend, "idle", StringComparison.OrdinalIgnoreCase))
                    activeStats = st;
            };
            bridge.LogEmitted += logs.Enqueue;

            var (ok, msg) = bridge.Start(new ScreenStreamOptions(Mode: "window", TargetHwnd: hwnd.ToInt64(), TargetFps: 15, MaxWidth: 640, BitrateKbps: 1000));
            Assert(ok, $"单窗串流启动失败：{msg} | logs={string.Join(" ; ", logs)}");
            int childPid = bridge.ChildPid ?? 0;
            Assert(childPid > 0, "单窗串流未获得子进程 PID");
            Assert(gotFrame.Wait(8000), $"单窗串流 8s 内未收到 FTV1 帧 | logs={string.Join(" ; ", logs)}");
            Assert(pkt is not null && (pkt[4] & MobileScreenStreamService.FlagPrivacyWindow) != 0,
                "单窗串流 FTV1 包应带 FlagPrivacyWindow 标志");

            var snap = activeStats ?? bridge.GetStats();
            Assert(snap.CaptureBackend.Contains("WGC", StringComparison.OrdinalIgnoreCase)
                || snap.CaptureBackend.Contains("PrintWindow", StringComparison.OrdinalIgnoreCase),
                $"单窗采集后端异常：{snap.CaptureBackend}");

            bridge.Stop();
            Assert(WaitForProcessExit(childPid, 2500), $"单窗串流 Stop 后子进程 PID={childPid} 未退出");
            Console.WriteLine($"[PASS] WindowCapture: cap=\"{snap.CaptureBackend}\" enc=\"{snap.EncoderBackend}\" codec={pkt![5]}");
        }
        finally
        {
            closeReq.Set();
            uiThread.Join(2000);
        }
    }

    private static void AssertNoForbiddenModulesLoaded(string stage)
    {
        using var proc = Process.GetCurrentProcess();
        var loaded = new List<string>();
        foreach (ProcessModule m in proc.Modules)
        {
            if (m.ModuleName.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)
                || m.ModuleName.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase)
                || m.ModuleName.Equals("mfplat.dll", StringComparison.OrdinalIgnoreCase))
            {
                loaded.Add(m.ModuleName);
            }
        }
        Assert(loaded.Count == 0, $"{stage} 违规：主进程加载了原生图形/编解码模块 {string.Join(", ", loaded)}");
    }

    private static bool WaitForProcessExit(int pid, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return true;
                if (p.WaitForExit(Math.Min(150, Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds))))
                    return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
        return false;
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private sealed class MockCapturer : MobileScreenStreamService.IDesktopFrameCapturer
    {
        private readonly int _w;
        private readonly int _h;
        private readonly bool _alwaysReportDirty;
        private volatile byte _fill = 0x11;
        private volatile bool _dirty = true;

        public string BackendName { get; }

        public MockCapturer(int w, int h, bool alwaysReportDirty, string name = "MockCapturer")
        {
            _w = w; _h = h; _alwaysReportDirty = alwaysReportDirty; BackendName = name;
        }

        public void MutatePixel(byte val)
        {
            _fill = val;
            _dirty = true;
        }

        public bool TryGetSourceSize(out int width, out int height) { width = _w; height = _h; return true; }

        public bool CaptureBgraFrame(byte[] dstBgra, int dstW, int dstH, out bool changed)
        {
            bool wasDirty = _dirty;
            if (wasDirty)
            {
                _dirty = false;
                Array.Fill(dstBgra, _fill);
            }
            else if (_alwaysReportDirty)
            {
                Array.Fill(dstBgra, _fill);
            }
            changed = _alwaysReportDirty || wasDirty;
            return true;
        }

        public void Dispose() { }
    }

    private sealed class MockEncoder : MobileScreenStreamService.IMfVideoEncoder
    {
        private readonly bool _emitFrame;

        public string BackendName { get; }
        public byte CodecId { get; }
        public bool NeedsNv12 { get; }

        public MockEncoder(byte codecId, string name, bool needsNv12, bool emitFrame)
        {
            CodecId = codecId; BackendName = name; NeedsNv12 = needsNv12; _emitFrame = emitFrame;
        }

        public byte[]? EncodeFrame(byte[] inputFrame, long timestampUs, bool forceKeyFrame, out bool isKeyFrame)
        {
            isKeyFrame = forceKeyFrame;
            return _emitFrame ? [0x01, 0x02, 0x03, 0x04] : null;
        }

        public void Dispose() { }
    }
}
