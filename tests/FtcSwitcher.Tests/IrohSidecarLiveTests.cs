using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FtcSwitcher.Remote;
using FtcSwitcher.Sync;

namespace FtcSwitcher.Tests;

internal static class IrohSidecarLiveTests
{
    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("IROH_SIDECAR_LIVE_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"IROH_SIDECAR_LIVE_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        RunAsync().GetAwaiter().GetResult();
    }

    private static async Task RunAsync()
    {
        string sidecarExe = LocateSidecarReleaseBinary();
        Console.WriteLine($"[INFO] Sidecar binary: {sidecarExe}");

        var (_, pubA) = MobileEd25519.GenerateKeyPair();
        var (_, pubB) = MobileEd25519.GenerateKeyPair();

        var opts = new IrohSidecarOptions(
            BinaryPathOverride: sidecarExe,
            Alpn: "ftc-switcher/remote/1",
            DerpRelayUrls: new[] { "https://derp-loopback.example.invalid" },
            StartupTimeoutMs: 5000,
            MaxDatagramBytes: IrohDatagramFrameFragmenter.DefaultMaxDatagramBytes,
            SearchDefaultLocations: false);

        IrohSidecarBridge? bridgeA = null;
        IrohSidecarBridge? bridgeB = null;
        IrohSidecarLiveSession? sessionA = null;
        IrohSidecarLiveSession? sessionB = null;
        int? pidA = null;
        int? pidB = null;

        try
        {
            // 1. Launch two real de-elevated sidecar processes (Node A & Node B)
            bridgeA = new IrohSidecarBridge(pubA, opts);
            bridgeB = new IrohSidecarBridge(pubB, opts);

            var startA = bridgeA.StartOrFallback();
            var startB = bridgeB.StartOrFallback();
            Assert(startA.Started && !startA.IsFallback && startA.ProcessId is > 0,
                $"Node A 侧车启动失败：{startA.Message}");
            Assert(startB.Started && !startB.IsFallback && startB.ProcessId is > 0,
                $"Node B 侧车启动失败：{startB.Message}");
            Assert(startA.IsDeElevated && startB.IsDeElevated,
                $"两个侧车必须以降权模式启动（A={startA.IsDeElevated}, B={startB.IsDeElevated}）");
            Assert(startA.IsJobAssigned && startB.IsJobAssigned,
                $"两个侧车必须绑定 KillOnJobClose Job Object（A={startA.IsJobAssigned}, B={startB.IsJobAssigned}）");

            pidA = startA.ProcessId;
            pidB = startB.ProcessId;

            sessionA = bridgeA.OpenLiveSession();
            sessionB = bridgeB.OpenLiveSession();

            using var handshakeCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var helloA = await sessionA.HandshakeHelloAsync(handshakeCts.Token);
            var helloB = await sessionB.HandshakeHelloAsync(handshakeCts.Token);

            Assert(helloA.NodeId == bridgeA.LocalNodeId && helloB.NodeId == bridgeB.LocalNodeId,
                "侧车 hello 返回的 NodeId 与本地 Ed25519 NodeId 不一致");
            Assert(helloA.ProtocolVersion == 1 && helloB.ProtocolVersion == 1,
                "侧车协议版本应为 1");
            Assert(IPEndPoint.TryParse(helloA.UdpEndpoint, out var epA) && epA.Port > 0,
                $"Node A UDP 端点无效：{helloA.UdpEndpoint}");
            Assert(IPEndPoint.TryParse(helloB.UdpEndpoint, out var epB) && epB.Port > 0,
                $"Node B UDP 端点无效：{helloB.UdpEndpoint}");
            Assert(helloA.UdpEndpoint != helloB.UdpEndpoint,
                $"Node A 与 Node B 必须拥有两个独立真实 UDP 端口（均返回 {helloA.UdpEndpoint}）");

            var pongA = await sessionA.PingAsync(handshakeCts.Token);
            var pongB = await sessionB.PingAsync(handshakeCts.Token);
            Assert(pongA.UdpEndpoint == helloA.UdpEndpoint && pongB.UdpEndpoint == helloB.UdpEndpoint,
                "Ping/Pong 上报的 UDP 端点与 hello 不一致");
            Console.WriteLine($"  [PASS] 1. Real de-elevated launch & hello/ping: NodeA(PID={pidA}, UDP={helloA.UdpEndpoint}) NodeB(PID={pidB}, UDP={helloB.UdpEndpoint}) DeElevated=true JobAssigned=true");

            // Bind logical sessions in migration state machines
            var initPathB = new IrohNetworkPath("udp-init-b", IrohPathKind.DirectUdp, IrohNetworkInterfaceKind.Wifi, helloB.UdpEndpoint, RttMs: 2);
            var snapB0 = bridgeB.Migration.Connect(bridgeA.LocalNodeId, initPathB);
            string logicalSessionIdB = snapB0.SessionId;
            Assert(snapB0.IsLogicalSessionAlive && !string.IsNullOrEmpty(logicalSessionIdB),
                "Node B 逻辑会话初始化失败");

            // 2. Cross-language multi-fragment 40 KiB FTV1 keyframe over real UDP -> C# IrohDatagramFrameReassembler
            var keyFramePayload = BuildSimulatedFtv1Frame(40 * 1024, frameIndex: 1001, isKeyFrame: true);
            using var txCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sendRes1 = await sessionA.SendVideoFrameOverUdpAsync(
                targetUdpEndpoint: helloB.UdpEndpoint,
                frameSeq: 1001,
                payload: keyFramePayload,
                isKeyFrame: true,
                timestampUs: 987_654_321,
                ct: txCts.Token);
            Assert(sendRes1.FragmentCount >= 30,
                $"40 KiB 关键帧应按 MTU 拆分为多个分片（实际 {sendRes1.FragmentCount} 片）");

            var reassembled1 = await sessionB.ReadNextReassembledFrameAsync(txCts.Token);
            Assert(reassembled1.FrameSeq == 1001 && reassembled1.IsKeyFrame,
                $"重组帧元数据异常：seq={reassembled1.FrameSeq}, key={reassembled1.IsKeyFrame}");
            Assert(reassembled1.TimestampUs == 987_654_321,
                $"重组帧时间戳不匹配：{reassembled1.TimestampUs}");
            Assert(reassembled1.FragmentCount == sendRes1.FragmentCount,
                $"分片计数不匹配：发送 {sendRes1.FragmentCount}，重组 {reassembled1.FragmentCount}");
            Assert(reassembled1.Payload.AsSpan().SequenceEqual(keyFramePayload),
                "Rust 侧分片经真实 UDP 发送 -> C# IrohDatagramFrameReassembler 重组后载荷存在字节差异");

            var rxStats1 = bridgeB.VideoReassembler.GetStats();
            Assert(rxStats1.DeliveredFrames == 1 && rxStats1.KeyFramesDelivered == 1 && rxStats1.MalformedDatagrams == 0,
                $"Node B 重组统计异常：{rxStats1}");
            Console.WriteLine($"  [PASS] 2. Cross-language UDP FTDG 40 KiB FTV1 keyframe: {sendRes1.FragmentCount} fragments ({sendRes1.TotalBytesSent} B) -> C# reassembled 100% byte-exact");

            // 3. Live UDP path migration on Node B -> logical session preserved, next frame arrives cleanly on new UDP port
            var migRes = await sessionB.MigrateUdpPathAsync(
                newBindAddr: "127.0.0.1:0",
                interfaceKind: IrohNetworkInterfaceKind.Cellular5G,
                reason: "live_wifi_to_5g_handover",
                measuredRttMs: 14,
                ct: txCts.Token);

            Assert(migRes.OldUdpEndpoint == helloB.UdpEndpoint,
                $"迁移旧端点不匹配：期望 {helloB.UdpEndpoint}，实际 {migRes.OldUdpEndpoint}");
            Assert(IPEndPoint.TryParse(migRes.NewUdpEndpoint, out var newEpB) && newEpB.Port > 0,
                $"迁移新 UDP 端点无效：{migRes.NewUdpEndpoint}");
            Assert(migRes.NewUdpEndpoint != migRes.OldUdpEndpoint,
                $"真实 UDP 路径迁移必须切换到新端口（旧={migRes.OldUdpEndpoint}, 新={migRes.NewUdpEndpoint}）");
            Assert(migRes.SidecarMigrationCount == 1,
                $"侧车迁移计数应为 1，实际 {migRes.SidecarMigrationCount}");

            var snapB1 = bridgeB.Migration.GetSnapshot();
            Assert(snapB1.SessionId == logicalSessionIdB && snapB1.IsLogicalSessionAlive,
                $"迁移期间逻辑会话不得断开（before={logicalSessionIdB}, after={snapB1.SessionId}, alive={snapB1.IsLogicalSessionAlive}）");
            Assert(snapB1.MigrationCount == 1 && snapB1.DroppedSessionCount == 0,
                $"状态机迁移统计异常：MigrationCount={snapB1.MigrationCount}, Dropped={snapB1.DroppedSessionCount}");

            var deltaFramePayload = BuildSimulatedFtv1Frame(24 * 1024, frameIndex: 1002, isKeyFrame: false);
            var sendRes2 = await sessionA.SendVideoFrameOverUdpAsync(
                targetUdpEndpoint: migRes.NewUdpEndpoint,
                frameSeq: 1002,
                payload: deltaFramePayload,
                isKeyFrame: false,
                timestampUs: 987_670_987,
                ct: txCts.Token);

            var reassembled2 = await sessionB.ReadNextReassembledFrameAsync(txCts.Token);
            Assert(reassembled2.FrameSeq == 1002 && !reassembled2.IsKeyFrame,
                $"迁移后首帧元数据异常：seq={reassembled2.FrameSeq}, key={reassembled2.IsKeyFrame}");
            Assert(reassembled2.Payload.AsSpan().SequenceEqual(deltaFramePayload),
                "UDP 路径迁移后首帧载荷未 100% 无损还原");
            Console.WriteLine($"  [PASS] 3. Live UDP path migration: {migRes.OldUdpEndpoint} -> {migRes.NewUdpEndpoint} (SessionId={snapB1.SessionId}, MigrationCount={snapB1.MigrationCount}), post-migration frame {sendRes2.FragmentCount} fragments byte-exact");

            // 4. SidecarCasCompressor wired into CasChunkStore (FastCDC + BLAKE3 + AES-256-GCM)
            var vrmAssetBytes = BuildCompressibleVrmMetadataAsset(256 * 1024);
            var masterKey = RandomNumberGenerator.GetBytes(CloudSyncCrypto.KeySizeBytes);
            var sidecarCompressor = new SidecarCasCompressor(sessionA, compressionLevel: 3, allowFallbackToBrotli: false);
            var mockProvider = new InMemoryCasProvider();

            using (var store = new CasChunkStore(mockProvider, new CasStoreOptions
            {
                Compressor = sidecarCompressor,
                EncryptionKey = masterKey,
                SkipCompressionIfLarger = true,
                Chunking = new FastCdcOptions(MinSize: 16 * 1024, AvgSize: 64 * 1024, MaxSize: 128 * 1024, NormalizationLevel: 2)
            }))
            {
                var upload = await store.UploadBytesAsync("avatars/vrm-meta-256k.json", vrmAssetBytes);
                Assert(upload.Recipe.CompressionAlgorithm == SidecarCasCompressor.Id,
                    $"配方压缩算法应为 {SidecarCasCompressor.Id}，实际 {upload.Recipe.CompressionAlgorithm}");
                Assert(upload.Recipe.Encrypted, "CAS 块必须启用 AES-256-GCM 加密");
                Assert(upload.TotalChunks >= 2, $"256 KiB 资产应切出多个 FastCDC 块，实际 {upload.TotalChunks}");
                Assert(sidecarCompressor.SidecarCompressCount >= upload.UploadedChunks && sidecarCompressor.FallbackCompressCount == 0,
                    $"应全部通过 Rust 侧车压缩（sidecar={sidecarCompressor.SidecarCompressCount}, fallback={sidecarCompressor.FallbackCompressCount}）");
                Assert(upload.UploadedStoredRatio < 0.40,
                    $"Rust 侧车压缩率应严格 < 40%，实际 {upload.UploadedStoredRatio:P2} ({upload.UploadedStoredBytes}/{upload.RawBytes} B)");

                var restored = await store.DownloadBytesAsync(upload.Recipe);
                Assert(sidecarCompressor.SidecarDecompressCount >= upload.TotalChunks,
                    $"下载应经 Rust 侧车解压（count={sidecarCompressor.SidecarDecompressCount}）");
                Assert(restored.AsSpan().SequenceEqual(vrmAssetBytes),
                    "CAS 侧车压缩 + AES-256-GCM 解密还原后字节不一致");

                // Also verify existing Brotli chunks still coexist cleanly inside the same encrypted CAS store
                using var brotliStore = new CasChunkStore(mockProvider, new CasStoreOptions
                {
                    Compressor = new BrotliCasChunkCompressor(),
                    EncryptionKey = masterKey,
                    AdditionalDecompressors = new[] { sidecarCompressor }
                });
                var brotliSample = Encoding.UTF8.GetBytes("{\"legacyBrotliChunk\":true,\"note\":\"still readable alongside zstd-sidecar\"}");
                var brotliUp = await brotliStore.UploadBytesAsync("legacy/brotli.json", brotliSample);
                var brotliDownFromSidecarStore = await store.DownloadBytesAsync(brotliUp.Recipe);
                Assert(brotliDownFromSidecarStore.AsSpan().SequenceEqual(brotliSample),
                    "引入 SidecarCasCompressor 后不得破坏既有 Brotli CAS 块读取链路");

                Console.WriteLine($"  [PASS] 4. CAS + SidecarCasCompressor (AES-256-GCM + BLAKE3): 256 KiB -> {upload.UploadedStoredBytes} B ({upload.UploadedStoredRatio:P2} < 40%), chunks={upload.TotalChunks}, byte-exact decrypt OK");
            }

            // Verify SidecarCasCompressor safe Brotli fallback when no sidecar session is running
            var offlineFallbackCompressor = new SidecarCasCompressor((IrohSidecarLiveSession?)null, allowFallbackToBrotli: true);
            var fallbackProvider = new InMemoryCasProvider();
            using (var fbStore = new CasChunkStore(fallbackProvider, new CasStoreOptions
            {
                Compressor = offlineFallbackCompressor,
                EncryptionKey = masterKey
            }))
            {
                var fbSample = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("offline-sidecar-safe-fallback-test-", 200)));
                var fbUp = await fbStore.UploadBytesAsync("fallback/doc.txt", fbSample);
                var fbDown = await fbStore.DownloadBytesAsync(fbUp.Recipe);
                Assert(offlineFallbackCompressor.FallbackCompressCount > 0 && offlineFallbackCompressor.FallbackDecompressCount > 0,
                    "离线侧车回退计数器应大于 0");
                Assert(fbDown.AsSpan().SequenceEqual(fbSample), "侧车离线回退 Brotli 往返应 100% 一致");
            }

            // 5. Graceful shutdown + Dispose -> verify 0 lingering ftc-iroh-sidecar processes
            bool byeA = await sessionA.ShutdownAsync(TimeSpan.FromSeconds(2));
            bool byeB = await sessionB.ShutdownAsync(TimeSpan.FromSeconds(2));
            Assert(byeA && byeB, $"两个侧车应响应 shutdown -> bye（A={byeA}, B={byeB}）");

            sessionA.Dispose(); sessionA = null;
            sessionB.Dispose(); sessionB = null;
            bridgeA.Dispose(); bridgeA = null;
            bridgeB.Dispose(); bridgeB = null;

            int remaining = WaitForZeroSidecarProcesses(TimeSpan.FromSeconds(3));
            Assert(remaining == 0, $"销毁 Bridge 后残留 {remaining} 个 ftc-iroh-sidecar 进程（必须严格为 0）");
            Console.WriteLine($"  [PASS] 5. Clean shutdown & Dispose: byeA={byeA}, byeB={byeB}, remaining ftc-iroh-sidecar processes={remaining}");

            // 6. Missing binary graceful WebSocket fallback check (zero regression)
            var missingPath = Path.Combine(Path.GetTempPath(), "ftc-missing-sidecar-" + Guid.NewGuid().ToString("N"), IrohSidecarBridge.DefaultBinaryName);
            using var fallbackBridge = new IrohSidecarBridge(pubA, new IrohSidecarOptions(BinaryPathOverride: missingPath, SearchDefaultLocations: false));
            var fbStart = fallbackBridge.StartOrFallback();
            Assert(!fbStart.Started && fbStart.IsFallback && fbStart.Mode == TransportFallbackMode.WebSocketFallback && fbStart.ProcessId is null,
                $"缺失侧车二进制必须无感回退 WebSocketFallback，实际：{fbStart}");
            Assert(fallbackBridge.State == IrohSidecarState.FallbackWebSocket && fallbackBridge.CurrentMode == TransportFallbackMode.WebSocketFallback,
                "缺失侧车桥接状态应为 FallbackWebSocket");
            Console.WriteLine("  [PASS] 6. Missing binary graceful WebSocketFallback verified");
        }
        finally
        {
            try { sessionA?.Dispose(); } catch { }
            try { sessionB?.Dispose(); } catch { }
            try { bridgeA?.Dispose(); } catch { }
            try { bridgeB?.Dispose(); } catch { }
        }
    }

    private static string LocateSidecarReleaseBinary()
    {
        string[] relParts = ["tools", "iroh-sidecar", "target", "release", IrohSidecarBridge.DefaultBinaryName];
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(relParts).ToArray());
            if (File.Exists(candidate))
                return candidate;
        }

        var fromCwd = Path.Combine(new[] { Environment.CurrentDirectory }.Concat(relParts).ToArray());
        if (File.Exists(fromCwd))
            return fromCwd;

        throw new FileNotFoundException(
            $"未找到已编译的 Rust 侧车二进制：{Path.Combine(relParts)}。请先执行：cargo build --release --manifest-path tools/iroh-sidecar/Cargo.toml",
            fromCwd);
    }

    private static int WaitForZeroSidecarProcesses(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var procs = Process.GetProcessesByName("ftc-iroh-sidecar");
            int count = procs.Length;
            foreach (var p in procs)
            {
                try { p.Dispose(); } catch { }
            }
            if (count == 0 || sw.Elapsed >= timeout)
                return count;
            Thread.Sleep(50);
        }
    }

    private static byte[] BuildSimulatedFtv1Frame(int totalBytes, int frameIndex, bool isKeyFrame)
    {
        var buf = new byte[totalBytes];
        // FTV1 16-byte simulated video frame header + deterministic patterned NAL body
        buf[0] = (byte)'F';
        buf[1] = (byte)'T';
        buf[2] = (byte)'V';
        buf[3] = (byte)'1';
        buf[4] = isKeyFrame ? (byte)1 : (byte)0;
        buf[5] = (byte)(frameIndex & 0xFF);
        buf[6] = (byte)((frameIndex >> 8) & 0xFF);
        for (int i = 7; i < totalBytes; i++)
            buf[i] = (byte)((frameIndex * 13 + i * 29 + (i >> 5)) & 0xFF);
        return buf;
    }

    private static byte[] BuildCompressibleVrmMetadataAsset(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 512);
        sb.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"FTC-VRM-1.0\"},\"springBones\":[");
        int i = 0;
        while (sb.Length < targetBytes)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"joint\":\"J_Bip_C_Hair_");
            sb.Append(i % 24);
            sb.Append("\",\"stiffness\":0.85,\"dragForce\":0.32,\"gravityPower\":0.15,\"hitRadius\":0.035,\"blendShapes\":{\"joy\":1.0,\"blink\":0.0,\"angry\":0.0,\"sorrow\":0.0},\"scriptTag\":\"ftc-avatar-preset-standard\",\"seq\":");
            sb.Append(i);
            sb.Append('}');
            i++;
        }
        sb.Append("]}");
        var utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        if (utf8.Length == targetBytes) return utf8;
        var exact = new byte[targetBytes];
        Buffer.BlockCopy(utf8, 0, exact, 0, targetBytes);
        return exact;
    }

    private static void Assert(bool condition, string message) => P0FoundationTests.Assert(condition, message);

    private sealed class InMemoryCasProvider : ICloudStorageProvider
    {
        private readonly ConcurrentDictionary<string, byte[]> _store = new(StringComparer.OrdinalIgnoreCase);
        public string ProviderName => "InMemorySidecarCas";

        public Task<string> EnsureRootAsync(CancellationToken ct = default) => Task.FromResult("mem-root");

        public Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
            => Task.FromResult(_store.TryGetValue(relPath, out var data) ? (byte[])data.Clone() : null);

        public Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default)
        {
            _store[relPath] = (byte[])bytes.Clone();
            return Task.FromResult(new RemoteFileRef(relPath, relPath, bytes.Length, DateTime.UtcNow, SkippedIdenticalRemote: false));
        }

        public Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
            => Task.FromResult(_store.TryRemove(relPath, out _));
    }
}
