using System.Collections.Concurrent;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using FtcSwitcher.Sync;

namespace FtcSwitcher.Tests;

internal static class CasSyncSr2Tests
{
    private const string OfficialBlake3Key = "whats the Elvish word for friend";
    private const string OfficialBlake3Context = "BLAKE3 2019-12-27 16:29:52 test vectors context";

    public static int RunCli()
    {
        try
        {
            Run();
            Console.WriteLine("CAS_SYNC_SR2_TESTS_PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"CAS_SYNC_SR2_TESTS_FAIL: {ex}");
            return 1;
        }
    }

    public static void Run()
    {
        RunCase("BLAKE3 官方测试向量（0/1/63/64/65/1024/1025/2048/3072/4096/31744/65536/102400B、XOF、Keyed MAC、KDF 与流式切分）", TestBlake3OfficialVectors);
        RunCase("FastCDC 两级掩码、跨流边界一致性与 20 MB 伪 VRM 改 1B/插字节新增上传 <1%", TestFastCdcAndLargeBinaryDeltaUnderOnePercent);
        RunCase("CasChunkStore 跨文件/文件内去重、异步流安全与中途失败断点续传", TestCasDeduplicationAsyncSafetyAndResumableUpload);
        RunCase("CasChunkStore 块级压缩、可插拔解压器、AES-256-GCM 认证加密往返与全维度篡改拦截", TestCasCompressionEncryptionAndTamperRejection);
        RunCase("CasChunkStore 配方持久化与引用计数 GC（dry-run/保留活块/仅删孤儿块）", TestCasReferenceCountedGarbageCollection);
        RunCase("LocalSyncChangeWatcher 高频写入防抖、原子重命名、游标持久化与 stage-calibration.json 绝对排除", TestLocalSyncChangeWatcherDebounceCursorAndExclusion);
    }

    private static void RunCase(string name, Action body)
    {
        body();
        Console.WriteLine($"  [PASS] {name}");
    }

    // ==================== 1. Official BLAKE3 Test Vectors ====================

    private static void TestBlake3OfficialVectors()
    {
        var key = Encoding.ASCII.GetBytes(OfficialBlake3Key);
        AssertEq(32, key.Length);

        // Verified against BLAKE3-team/BLAKE3 test_vectors/test_vectors.json (input[i] = i % 251)
        // plus 65536B cross-checked against the recursive BLAKE3 specification reference.
        var vectors = new (int Len, string Hash64, string Keyed32, string Derive32)[]
        {
            (0,
                "af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262e00f03e7b69af26b7faaf09fcd333050338ddfe085b8cc869ca98b206c08243a",
                "92b2b75604ed3c761f9d6f62392c8a9227ad0ea3f09573e783f1498a4ed60d26",
                "2cc39783c223154fea8dfb7c1b1660f2ac2dcbd1c1de8277b0b0dd39b7e50d7d"),
            (1,
                "2d3adedff11b61f14c886e35afa036736dcd87a74d27b5c1510225d0f592e213c3a6cb8bf623e20cdb535f8d1a5ffb86342d9c0b64aca3bce1d31f60adfa137b",
                "6d7878dfff2f485635d39013278ae14f1454b8c0a3a2d34bc1ab38228a80c95b",
                "b3e2e340a117a499c6cf2398a19ee0d29cca2bb7404c73063382693bf66cb06c"),
            (63,
                "e9bc37a594daad83be9470df7f7b3798297c3d834ce80ba85d6e207627b7db7b1197012b1e7d9af4d7cb7bdd1f3bb49a90a9b5dec3ea2bbc6eaebce77f4e470c",
                "bb1eb5d4afa793c1ebdd9fb08def6c36d10096986ae0cfe148cd101170ce37ae",
                "b6451e30b953c206e34644c6803724e9d2725e0893039cfc49584f991f451af3"),
            (64,
                "4eed7141ea4a5cd4b788606bd23f46e212af9cacebacdc7d1f4c6dc7f2511b98fc9cc56cb831ffe33ea8e7e1d1df09b26efd2767670066aa82d023b1dfe8ab1b",
                "ba8ced36f327700d213f120b1a207a3b8c04330528586f414d09f2f7d9ccb7e6",
                "a5c4a7053fa86b64746d4bb688d06ad1f02a18fce9afd3e818fefaa7126bf73e"),
            (65,
                "de1e5fa0be70df6d2be8fffd0e99ceaa8eb6e8c93a63f2d8d1c30ecb6b263dee0e16e0a4749d6811dd1d6d1265c29729b1b75a9ac346cf93f0e1d7296dfcfd43",
                "c0a4edefa2d2accb9277c371ac12fcdbb52988a86edc54f0716e1591b4326e72",
                "51fd05c3c1cfbc8ed67d139ad76f5cf8236cd2acd26627a30c104dfd9d3ff8a8"),
            (1024,
                "42214739f095a406f3fc83deb889744ac00df831c10daa55189b5d121c855af71cf8107265ecdaf8505b95d8fcec83a98a6a96ea5109d2c179c47a387ffbb404",
                "75c46f6f3d9eb4f55ecaaee480db732e6c2105546f1e675003687c31719c7ba4",
                "7356cd7720d5b66b6d0697eb3177d9f8d73a4a5c5e968896eb6a689684302706"),
            (1025,
                "d00278ae47eb27b34faecf67b4fe263f82d5412916c1ffd97c8cb7fb814b8444f4c4a22b4b399155358a994e52bf255de60035742ec71bd08ac275a1b51cc6bf",
                "357dc55de0c7e382c900fd6e320acc04146be01db6a8ce7210b7189bd664ea69",
                "effaa245f065fbf82ac186839a249707c3bddf6d3fdda22d1b95a3c970379bcb"),
            (2048,
                "e776b6028c7cd22a4d0ba182a8bf62205d2ef576467e838ed6f2529b85fba24a9a60bf80001410ec9eea6698cd537939fad4749edd484cb541aced55cd9bf547",
                "879cf1fa2ea0e79126cb1063617a05b6ad9d0b696d0d757cf053439f60a99dd1",
                "7b2945cb4fef70885cc5d78a87bf6f6207dd901ff239201351ffac04e1088a23"),
            (3072,
                "b98cb0ff3623be03326b373de6b9095218513e64f1ee2edd2525c7ad1e5cffd29a3f6b0b978d6608335c09dc94ccf682f9951cdfc501bfe47b9c9189a6fc7b40",
                "044a0e7b172a312dc02a4c9a818c036ffa2776368d7f528268d2e6b5df191770",
                "050df97f8c2ead654d9bb3ab8c9178edcd902a32f8495949feadcc1e0480c46b"),
            (4096,
                "015094013f57a5277b59d8475c0501042c0b642e531b0a1c8f58d2163229e9690289e9409ddb1b99768eafe1623da896faf7e1114bebeadc1be30829b6f8af70",
                "befc660aea2f1718884cd8deb9902811d332f4fc4a38cf7c7300d597a081bfc0",
                "1e0d7f3db8c414c97c6307cbda6cd27ac3b030949da8e23be1a1a924ad2f25b9"),
            (31744,
                "62b6960e1a44bcc1eb1a611a8d6235b6b4b78f32e7abc4fb4c6cdcce94895c47860cc51f2b0c28a7b77304bd55fe73af663c02d3f52ea053ba43431ca5bab7bf",
                "efa53b389ab67c593dba624d898d0f7353ab99e4ac9d42302ee64cbf9939a419",
                "39772aef80e0ebe60596361e45b061e8f417429d529171b6764468c22928e28e"),
            (65536,
                "68d647e619a930e7b1082f74f334b0c65a315725569bdc123f0ee11881717bfe8fac26c37377907a14c02ebeb2c99745c2e6c5602092e0efa50e31245104cad4",
                "160fb7538a11d83b9b311825a6baef08484d6aabb8276900a1fb08648085cca2",
                "18a76cadb7e87ef4ed8faa11a9f79a0561dfc2b49e00d2c654405f479bcf34c8"),
            (102400,
                "bc3e3d41a1146b069abffad3c0d44860cf664390afce4d9661f7902e7943e085e01c59dab908c04c3342b816941a26d69c2605ebee5ec5291cc55e15b76146e6",
                "1c35d1a5811083fd7119f5d5d1ba027b4d01c0c6c49fb6ff2cf75393ea5db4a7",
                "4652cff7a3f385a6103b5c260fc1593e13c778dbe608efb092fe7ee69df6e9c6"),
        };

        var maxInput = BuildBlake3Pattern(102400);
        foreach (var (len, hash64, keyed32, derive32) in vectors)
        {
            var slice = maxInput.AsSpan(0, len);
            AssertEq(hash64[..64], Blake3Hash.HashHex(slice), $"BLAKE3 hash(32) len={len}");
            AssertEq(hash64, ToHex(Blake3Hash.Hash(slice, 64)), $"BLAKE3 hash(64) len={len}");
            AssertEq(keyed32, ToHex(Blake3Hash.KeyedHash(key, slice, 32)), $"BLAKE3 keyed len={len}");
            AssertEq(derive32, ToHex(Blake3Hash.DeriveKey(OfficialBlake3Context, slice, 32)), $"BLAKE3 derive len={len}");

            using var ms = new MemoryStream(maxInput, 0, len, writable: false);
            AssertEq(hash64[..64], Blake3Hash.HashStreamHex(ms), $"BLAKE3 HashStreamHex len={len}");
        }

        // Official 131-byte XOF outputs (crosses 3 root output blocks: 64 + 64 + 3)
        AssertEq(
            "af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262e00f03e7b69af26b7faaf09fcd333050338ddfe085b8cc869ca98b206c08243a26f5487789e8f660afe6c99ef9e0c52b92e7393024a80459cf91f476f9ffdbda7001c22e159b402631f277ca96f2defdf1078282314e763699a31c5363165421cce14d",
            ToHex(Blake3Hash.Hash(ReadOnlySpan<byte>.Empty, 131)),
            "BLAKE3 XOF(131) len=0");
        AssertEq(
            "d00278ae47eb27b34faecf67b4fe263f82d5412916c1ffd97c8cb7fb814b8444f4c4a22b4b399155358a994e52bf255de60035742ec71bd08ac275a1b51cc6bfe332b0ef84b409108cda080e6269ed4b3e2c3f7d722aa4cdc98d16deb554e5627be8f955c98e1d5f9565a9194cad0c4285f93700062d9595adb992ae68ff12800ab67a",
            ToHex(Blake3Hash.Hash(maxInput.AsSpan(0, 1025), 131)),
            "BLAKE3 XOF(131) len=1025");
        AssertEq(
            "bc3e3d41a1146b069abffad3c0d44860cf664390afce4d9661f7902e7943e085e01c59dab908c04c3342b816941a26d69c2605ebee5ec5291cc55e15b76146e6745f0601156c3596cb75065a9c57f35585a52e1ac70f69131c23d611ce11ee4ab1ec2c009012d236648e77be9295dd0426f29b764d65de58eb7d01dd42248204f45f8e",
            ToHex(Blake3Hash.Hash(maxInput, 131)),
            "BLAKE3 XOF(131) len=102400");

        // Incremental streaming with arbitrary step sizes + non-destructive mid-stream Finalize + Reset
        var steps = new[] { 1, 7, 13, 63, 64, 65, 511, 1024, 1025, 4099 };
        var hasher = Blake3Hash.CreateHasher();
        foreach (int step in steps)
        {
            hasher.Reset();
            int pos = 0;
            while (pos < 8197)
            {
                int take = Math.Min(step, 8197 - pos);
                hasher.Update(maxInput, pos, take);
                pos += take;
                if (pos == 1024 || pos == 2048 || pos == 3072)
                {
                    var midHex = hasher.FinalizeHex();
                    AssertEq(Blake3Hash.HashHex(maxInput.AsSpan(0, pos)), midHex, $"mid-stream Finalize pos={pos} step={step}");
                }
            }
            AssertEq(Blake3Hash.HashHex(maxInput.AsSpan(0, 8197)), hasher.FinalizeHex(), $"streaming step={step}");
        }

        AssertEq(0, Blake3Hash.Hash(maxInput.AsSpan(0, 10), 0).Length, "0-length output");
        AssertThrows<ArgumentException>(() => Blake3Hash.CreateKeyedHasher(new byte[31]), "31-byte key rejected");
        AssertThrows<ArgumentException>(() => Blake3Hash.CreateKeyedHasher(new byte[33]), "33-byte key rejected");
    }

    // ==================== 2. FastCDC & 16+ MB Pseudo-VRM Delta < 1% ====================

    private static void TestFastCdcAndLargeBinaryDeltaUnderOnePercent()
    {
        var chunker = new FastCdcChunker();
        Assert(BitOperations.PopCount(chunker.MaskS) > BitOperations.PopCount(chunker.MaskL), "MaskS 应严格严于 MaskL");
        Assert(chunker.NormalSize >= chunker.Options.MinSize && chunker.NormalSize <= chunker.Options.MaxSize, "NormalSize 应在 [MinSize, MaxSize]");
        AssertThrows<ArgumentOutOfRangeException>(() => new FastCdcChunker(new FastCdcOptions(MinSize: 32)), "MinSize < 64 应拒绝");
        AssertThrows<ArgumentOutOfRangeException>(() => new FastCdcChunker(new FastCdcOptions(MinSize: 1024, AvgSize: 512, MaxSize: 2048)), "AvgSize < MinSize 应拒绝");
        AssertThrows<ArgumentOutOfRangeException>(() => new FastCdcChunker(new FastCdcOptions(MinSize: 1024, AvgSize: 2048, MaxSize: 1024)), "MaxSize < AvgSize 应拒绝");
        AssertThrows<ArgumentOutOfRangeException>(() => new FastCdcChunker(new FastCdcOptions(NormalizationLevel: 4)), "NormalizationLevel > 3 应拒绝");

        // Consistency across ChunkBytes, ChunkStream (with uneven reads), IndexStream, and ChunkStreamAsync
        var sample = BuildPseudoRandomBytes(1_500_000, seed: 0x51A7);
        var fromBytes = chunker.ChunkBytes(sample);
        Assert(fromBytes.Count > 5, "1.5 MB 样本应切出多个块");
        long offset = 0;
        for (int i = 0; i < fromBytes.Count; i++)
        {
            var c = fromBytes[i];
            AssertEq(offset, c.Offset, $"chunk[{i}] offset");
            Assert(c.Length <= chunker.Options.MaxSize, $"chunk[{i}] length <= MaxSize");
            if (i < fromBytes.Count - 1)
                Assert(c.Length >= chunker.Options.MinSize, $"non-final chunk[{i}] length >= MinSize");
            AssertEq(Blake3Hash.HashHex(sample.AsSpan((int)c.Offset, c.Length)), c.Blake3Hex, $"chunk[{i}] hash");
            offset += c.Length;
        }
        AssertEq(sample.Length, offset, "块总长度应等于原输入长度");

        var fromStream = new List<FastCdcChunk>();
        FastCdcStreamSummary syncSummary;
        using (var trickle = new TrickleStream(sample, maxReadBytes: 4093))
            syncSummary = chunker.ChunkStream(trickle, fromStream.Add);

        var fromAsync = new List<FastCdcChunk>();
        FastCdcStreamSummary asyncSummary;
        using (var trickleAsync = new TrickleStream(sample, maxReadBytes: 1733))
            asyncSummary = chunker.ChunkStreamAsync(trickleAsync, (c, _) => { fromAsync.Add(c); return Task.CompletedTask; }).GetAwaiter().GetResult();

        AssertEq(fromBytes.Count, fromStream.Count, "ChunkStream 块数一致");
        AssertEq(fromBytes.Count, fromAsync.Count, "ChunkStreamAsync 块数一致");
        AssertEq(Blake3Hash.HashHex(sample), syncSummary.FileBlake3Hex, "ChunkStream 整文件 BLAKE3");
        AssertEq(syncSummary.FileBlake3Hex, asyncSummary.FileBlake3Hex, "ChunkStreamAsync 整文件 BLAKE3");
        for (int i = 0; i < fromBytes.Count; i++)
        {
            AssertEq(fromBytes[i].Blake3Hex, fromStream[i].Blake3Hex, $"sync chunk[{i}] hash");
            AssertEq(fromBytes[i].Blake3Hex, fromAsync[i].Blake3Hex, $"async chunk[{i}] hash");
        }

        // 20 MiB pseudo-VRM binary (glTF-like header + incompressible mesh/texture payload)
        const int vrmSize = 20 * 1024 * 1024;
        var vrmV1 = BuildPseudoRandomBytes(vrmSize, seed: 0x20261218);
        var headerJson = Encoding.UTF8.GetBytes("glTF\x02\x00\x00\x00{\"asset\":{\"version\":\"2.0\",\"generator\":\"FTC-VRM-Test\"},\"meta\":{\"title\":\"AvatarAlpha\",\"rev\":1}}");
        Buffer.BlockCopy(headerJson, 0, vrmV1, 0, headerJson.Length);

        var provider = new MockCasCloudProvider();
        var masterKey = BuildPseudoRandomBytes(32, seed: 0xAA11);
        using var store = new CasChunkStore(provider, new CasStoreOptions
        {
            EncryptionKey = masterKey,
            SkipCompressionIfLarger = true
        });

        var r1 = store.UploadBytesAsync("avatars/alpha.vrm", vrmV1).GetAwaiter().GetResult();
        AssertEq(vrmSize, r1.RawBytes, "VRM v1 总字节");
        Assert(r1.UploadedChunks == r1.TotalChunks && r1.TotalChunks >= 150, $"VRM v1 块数={r1.TotalChunks}");

        // Case A1: flip 1 byte inside header metadata (offset 96)
        var vrmFlipHead = (byte[])vrmV1.Clone();
        vrmFlipHead[96] ^= 0x01;
        var rFlipHead = store.UploadBytesAsync("avatars/alpha.vrm", vrmFlipHead).GetAwaiter().GetResult();
        Assert(rFlipHead.UploadedRawRatio < 0.01, $"头部改 1 字节新增原始上传占比应 <1%，实际 {rFlipHead.UploadedRawRatio:P3} ({rFlipHead.UploadedChunks}/{rFlipHead.TotalChunks} 块)");
        Assert(rFlipHead.UploadedStoredRatio < 0.01, $"头部改 1 字节新增存储上传占比应 <1%，实际 {rFlipHead.UploadedStoredRatio:P3}");

        // Case A2: flip 1 byte in the middle (offset 10 MiB + 123)
        var vrmFlipMid = (byte[])vrmV1.Clone();
        vrmFlipMid[10 * 1024 * 1024 + 123] ^= 0x80;
        var rFlipMid = store.UploadBytesAsync("avatars/alpha.vrm", vrmFlipMid).GetAwaiter().GetResult();
        Assert(rFlipMid.UploadedRawRatio < 0.01, $"中部改 1 字节新增原始上传占比应 <1%，实际 {rFlipMid.UploadedRawRatio:P3} ({rFlipMid.UploadedChunks}/{rFlipMid.TotalChunks} 块)");
        Assert(rFlipMid.UploadedStoredRatio < 0.01, $"中部改 1 字节新增存储上传占比应 <1%，实际 {rFlipMid.UploadedStoredRatio:P3}");

        // Case B: insert 37 bytes near the beginning (shifts entire remaining ~20 MiB)
        const int insertPos = 512;
        var insertedPayload = Encoding.UTF8.GetBytes(",\"comment\":\"added-37-byte-meta-tag!!\"");
        AssertEq(37, insertedPayload.Length);
        var vrmInserted = new byte[vrmV1.Length + insertedPayload.Length];
        Buffer.BlockCopy(vrmV1, 0, vrmInserted, 0, insertPos);
        Buffer.BlockCopy(insertedPayload, 0, vrmInserted, insertPos, insertedPayload.Length);
        Buffer.BlockCopy(vrmV1, insertPos, vrmInserted, insertPos + insertedPayload.Length, vrmV1.Length - insertPos);

        var rIns = store.UploadBytesAsync("avatars/alpha.vrm", vrmInserted).GetAwaiter().GetResult();
        Assert(rIns.UploadedRawRatio < 0.01, $"前部插入 37 字节新增原始上传占比应 <1%，实际 {rIns.UploadedRawRatio:P3} ({rIns.UploadedChunks}/{rIns.TotalChunks} 块)");
        Assert(rIns.UploadedStoredRatio < 0.01, $"前部插入 37 字节新增存储上传占比应 <1%，实际 {rIns.UploadedStoredRatio:P3}");
        Console.WriteLine($"    (20 MiB VRM: total={r1.TotalChunks} chunks; flipHead={rFlipHead.UploadedRawRatio:P3}/{rFlipHead.UploadedChunks}c, flipMid={rFlipMid.UploadedRawRatio:P3}/{rFlipMid.UploadedChunks}c, insert37B={rIns.UploadedRawRatio:P3}/{rIns.UploadedChunks}c)");

        // Verify byte-exact download reconstruction for the inserted 20 MiB file + empty 0-byte file
        var restoredInserted = store.DownloadBytesAsync(rIns.Recipe).GetAwaiter().GetResult();
        Assert(restoredInserted.AsSpan().SequenceEqual(vrmInserted), "插入字节后的 20 MiB VRM 下载重组必须逐字节一致");

        var rEmpty = store.UploadBytesAsync("avatars/empty.dat", []).GetAwaiter().GetResult();
        AssertEq(0, rEmpty.TotalChunks);
        AssertEq("af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262", rEmpty.Recipe.FileBlake3);
        AssertEq(0, store.DownloadBytesAsync(rEmpty.Recipe).GetAwaiter().GetResult().Length);
    }

    // ==================== 3. Dedup, Async Safety & Resumable Upload ====================

    private static void TestCasDeduplicationAsyncSafetyAndResumableUpload()
    {
        using var tmp = new TempDir();
        var smallCdc = new FastCdcOptions(MinSize: 4096, AvgSize: 16384, MaxSize: 65536, NormalizationLevel: 2);
        var provider = new MockCasCloudProvider { ForceAsyncYield = true };

        // Intra-file deduplication with repeated 128 KiB block
        var unit = BuildPseudoRandomBytes(128 * 1024, seed: 0x3333);
        var repeated = new byte[unit.Length * 6];
        for (int i = 0; i < 6; i++)
            Buffer.BlockCopy(unit, 0, repeated, i * unit.Length, unit.Length);

        using (var store = new CasChunkStore(provider, new CasStoreOptions { Chunking = smallCdc }))
        {
            // Also exercises UploadBytesAsync on a genuinely asynchronously yielding provider (no premature MemoryStream dispose)
            var resA = store.UploadBytesAsync("files/a.dat", repeated).GetAwaiter().GetResult();
            Assert(resA.DeduplicatedChunks > 0, "重复内容文件应触发文件内去重");
            Assert(resA.UploadedChunks < resA.TotalChunks, "文件内去重后上传块数应小于总块数");

            // Cross-file exact duplicate
            var resB = store.UploadBytesAsync("files/b-copy.dat", repeated).GetAwaiter().GetResult();
            AssertEq(0, resB.UploadedChunks, "完全相同跨文件应 0 上传");
            AssertEq(0L, resB.UploadedRawBytes);
            AssertEq(resA.TotalChunks, resB.DeduplicatedChunks);
            AssertEq(resA.Recipe.FileBlake3, resB.Recipe.FileBlake3);

            // Cross-file partial overlap (same prefix + unique 200 KiB tail)
            var tail = BuildPseudoRandomBytes(200 * 1024, seed: 0x4444);
            var combined = new byte[repeated.Length + tail.Length];
            Buffer.BlockCopy(repeated, 0, combined, 0, repeated.Length);
            Buffer.BlockCopy(tail, 0, combined, repeated.Length, tail.Length);
            var resC = store.UploadBytesAsync("files/c-extended.dat", combined).GetAwaiter().GetResult();
            Assert(resC.DeduplicatedChunks >= resA.TotalChunks - 1, "跨文件共享前缀应复用绝大部分块");
            Assert(resC.UploadedChunks > 0 && resC.UploadedChunks < resC.TotalChunks, "仅上传新增尾部块");
            Assert(store.DownloadBytesAsync(resC.Recipe).GetAwaiter().GetResult().AsSpan().SequenceEqual(combined), "部分去重文件下载还原");
        }

        // Fresh store without local index loads remote catalog -> 0 chunk uploads
        int putsBeforeFresh = provider.ChunkUploadCalls;
        using (var freshRemoteOnly = new CasChunkStore(provider, new CasStoreOptions { Chunking = smallCdc }))
        {
            var resFresh = freshRemoteOnly.UploadBytesAsync("files/d-fresh.dat", repeated).GetAwaiter().GetResult();
            AssertEq(0, resFresh.UploadedChunks, "新实例加载远端 catalog 后应 0 块上传");
            AssertEq(putsBeforeFresh, provider.ChunkUploadCalls, "不应发出任何块 PUT 请求");
        }

        // Mid-upload interruption & resumable upload via local checkpoint (even when remote catalog write also fails during outage)
        var resumeProvider = new MockCasCloudProvider { ForceAsyncYield = true };
        var localIndexPath = Path.Combine(tmp.Root, "cas-checkpoint.json");
        var payload = BuildPseudoRandomBytes(2 * 1024 * 1024, seed: 0x7777);
        var expectedChunks = new FastCdcChunker(smallCdc).ChunkBytes(payload).Count;
        Assert(expectedChunks >= 20, $"断点续传测试应至少 20 块，实际 {expectedChunks}");

        const int failOnChunkNumber = 12;
        resumeProvider.FailOnChunkUploadNumber = failOnChunkNumber;
        resumeProvider.FailCatalogUploadOnceWhenOutage = true;

        using (var interruptedStore = new CasChunkStore(resumeProvider, new CasStoreOptions
        {
            Chunking = smallCdc,
            LocalIndexPath = localIndexPath,
            LocalCheckpointIntervalChunks = 5,
            RemoteCheckpointIntervalChunks = 1000
        }))
        {
            AssertThrows<IOException>(() => interruptedStore.UploadBytesAsync("assets/big.vrm", payload).GetAwaiter().GetResult(),
                "中途故障应向上抛出 IOException");
        }

        Assert(File.Exists(localIndexPath), "中断后必须落盘本地 checkpoint catalog");
        AssertEq(failOnChunkNumber - 1, resumeProvider.StoredChunkCount, "故障前 11 块已落远端");

        // Recover with brand-new store instance after outage clears
        resumeProvider.FailOnChunkUploadNumber = null;
        resumeProvider.FailCatalogUploadOnceWhenOutage = false;
        int chunkPutsBeforeResume = resumeProvider.ChunkUploadCalls; // includes the 1 failed attempt

        using (var resumedStore = new CasChunkStore(resumeProvider, new CasStoreOptions
        {
            Chunking = smallCdc,
            LocalIndexPath = localIndexPath,
            LocalCheckpointIntervalChunks = 5,
            RemoteCheckpointIntervalChunks = 1000
        }))
        {
            var resumed = resumedStore.UploadBytesAsync("assets/big.vrm", payload).GetAwaiter().GetResult();
            AssertEq(expectedChunks, resumed.TotalChunks);
            AssertEq(failOnChunkNumber - 1, resumed.DeduplicatedChunks, "已上传的 11 块必须直接复用跳过");
            AssertEq(expectedChunks - (failOnChunkNumber - 1), resumed.UploadedChunks, "仅补传剩余块");
            AssertEq(chunkPutsBeforeResume + resumed.UploadedChunks, resumeProvider.ChunkUploadCalls, "断点续传不得重复 PUT 已完成块");

            var downloaded = resumedStore.DownloadBytesAsync(resumed.Recipe).GetAwaiter().GetResult();
            Assert(downloaded.AsSpan().SequenceEqual(payload), "断点续传完成后下载还原必须逐字节一致");
        }
    }

    // ==================== 4. Compression, Encryption & Tamper Rejection ====================

    private static void TestCasCompressionEncryptionAndTamperRejection()
    {
        using var tmp = new TempDir();
        var keyA = BuildPseudoRandomBytes(32, seed: 0x1001);
        var keyB = BuildPseudoRandomBytes(32, seed: 0x1002);
        var provider = new MockCasCloudProvider();

        using var encStore = new CasChunkStore(provider, new CasStoreOptions
        {
            EncryptionKey = keyA,
            SkipCompressionIfLarger = true
        });
        using var wrongKeyStore = new CasChunkStore(provider, new CasStoreOptions { EncryptionKey = keyB });
        using var plainStore = new CasChunkStore(provider, new CasStoreOptions { EncryptionKey = null });

        // 4a. Invalid key length rejected
        AssertThrows<ArgumentException>(() => new CasChunkStore(provider, new CasStoreOptions { EncryptionKey = new byte[16] }), "16 字节密钥应拒绝");

        // 4b. Compressible text chunk -> Brotli + AES-256-GCM; ciphertext hides plaintext
        const string secretMarker = "SECRET-OAUTH-MARKER-9F8E7D";
        var sb = new StringBuilder();
        for (int i = 0; i < 400; i++)
            sb.Append("{\"id\":").Append(i).Append(",\"token\":\"").Append(secretMarker).Append("\"}\n");
        var textBytes = Encoding.UTF8.GetBytes(sb.ToString());
        var textRes = encStore.UploadBytesAsync("secrets/vault.json", textBytes).GetAwaiter().GetResult();
        AssertEq(1, textRes.Recipe.Chunks.Count);
        var textChunkRef = textRes.Recipe.Chunks[0];
        AssertEq(BrotliCasChunkCompressor.Id, textChunkRef.Compression, "高可压缩文本应选用 brotli");
        Assert(textChunkRef.Encrypted, "块应标记为已加密");
        Assert(textChunkRef.StoredSize < textChunkRef.RawSize / 2, $"Brotli 压缩后体积应显著小于原文 ({textChunkRef.StoredSize} vs {textChunkRef.RawSize})");

        var chunkRelPath = encStore.GetChunkRelPath(textChunkRef.Hash);
        var rawEnvelope = provider.GetRawBytes(chunkRelPath)!;
        Assert(rawEnvelope.AsSpan().IndexOf(Encoding.ASCII.GetBytes(secretMarker)) < 0, "密文信封中绝不能出现明文标记");
        Assert(encStore.DownloadBytesAsync(textRes.Recipe).GetAwaiter().GetResult().SequenceEqual(textBytes), "压缩+加密往返一致");

        // 4c. Incompressible random chunk -> falls back to "none"
        var randBytes = BuildPseudoRandomBytes(12000, seed: 0x9988);
        var randRes = encStore.UploadBytesAsync("textures/noise.ktx2", randBytes).GetAwaiter().GetResult();
        AssertEq(NoOpCasChunkCompressor.Id, randRes.Recipe.Chunks[0].Compression, "不可压缩随机数据应自动回退 none");
        Assert(encStore.DownloadBytesAsync(randRes.Recipe).GetAwaiter().GetResult().SequenceEqual(randBytes), "随机块往返下载应逐字节一致");

        // 4d. Distinct chunks get distinct keys & nonces; same plaintext with different Brotli payload gets distinct nonces
        var randHash = randRes.Recipe.Chunks[0].Hash;
        CasChunkStore.DeriveChunkKeyAndNonce(keyA, textChunkRef.Hash, "brotli", textBytes.Length, out var k1, out var n1, "a1");
        CasChunkStore.DeriveChunkKeyAndNonce(keyA, randHash, "none", randBytes.Length, out var k2, out var n2, "a2");
        Assert(!k1.SequenceEqual(k2), "不同块必须派生不同 256-bit 子密钥");
        Assert(!n1.SequenceEqual(n2), "不同块必须派生不同 96-bit Nonce");

        using var q1Store = new CasChunkStore(new MockCasCloudProvider(), new CasStoreOptions { EncryptionKey = keyA, Compressor = new BrotliCasChunkCompressor(quality: 1) });
        using var q9Store = new CasChunkStore(new MockCasCloudProvider(), new CasStoreOptions { EncryptionKey = keyA, Compressor = new BrotliCasChunkCompressor(quality: 9) });
        var (envQ1, codecQ1) = q1Store.EncodeChunkEnvelope(textChunkRef.Hash, textBytes);
        var (envQ9, codecQ9) = q9Store.EncodeChunkEnvelope(textChunkRef.Hash, textBytes);
        if (codecQ1 == "brotli" && codecQ9 == "brotli")
        {
            var hQ1 = CasChunkStore.ParseEnvelopeHeader(envQ1, out int offQ1);
            var hQ9 = CasChunkStore.ParseEnvelopeHeader(envQ9, out int offQ9);
            if (!envQ1.AsSpan(offQ1).SequenceEqual(envQ9.AsSpan(offQ9)))
                Assert(!hQ1.Nonce!.SequenceEqual(hQ9.Nonce!), "同明文不同压缩输出不得复用 AES-GCM Nonce");
        }
        Assert(encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, envQ1, textBytes.Length).SequenceEqual(textBytes), "Brotli quality=1 信封解码应一致");
        Assert(encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, envQ9, textBytes.Length).SequenceEqual(textBytes), "Brotli quality=9 信封解码应一致");

        // 4e. Pluggable compressor contract (custom codec ID)
        var customCodec = new XorMockCompressor();
        using var customWriter = new CasChunkStore(new MockCasCloudProvider(), new CasStoreOptions
        {
            EncryptionKey = keyA,
            Compressor = customCodec,
            SkipCompressionIfLarger = false
        });
        var customRes = customWriter.UploadBytesAsync("custom/item.dat", randBytes).GetAwaiter().GetResult();
        AssertEq("mock-zstd", customRes.Recipe.Chunks[0].Compression);
        Assert(customWriter.DownloadBytesAsync(customRes.Recipe).GetAwaiter().GetResult().SequenceEqual(randBytes), "自定义压缩器往返下载应逐字节一致");

        // 4f. Tamper rejection matrix
        var header = CasChunkStore.ParseEnvelopeHeader(rawEnvelope, out int payloadOffset);
        Assert(header.Encrypted && header.Compression == BrotliCasChunkCompressor.Id && header.RawSize == textBytes.Length, "信封头字段应与实际块一致");
        int tagOffset = payloadOffset - CloudSyncCrypto.TagSizeBytes;
        int nonceOffset = tagOffset - CloudSyncCrypto.NonceSizeBytes;

        // Flip ciphertext byte
        var badCipher = (byte[])rawEnvelope.Clone();
        badCipher[payloadOffset + 3] ^= 0x01;
        AssertThrows<CryptographicException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, badCipher, textBytes.Length), "密文篡改");

        // Flip GCM tag byte
        var badTag = (byte[])rawEnvelope.Clone();
        badTag[tagOffset + 5] ^= 0x04;
        AssertThrows<CryptographicException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, badTag, textBytes.Length), "GCM Tag 篡改");

        // Flip nonce byte
        var badNonce = (byte[])rawEnvelope.Clone();
        badNonce[nonceOffset + 2] ^= 0x10;
        AssertThrows<CryptographicException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, badNonce, textBytes.Length), "Nonce 篡改");

        // Flip unknown header flag bit
        var badFlags = (byte[])rawEnvelope.Clone();
        badFlags[5] ^= 0x80;
        AssertThrows<InvalidDataException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, badFlags, textBytes.Length), "未知标志位篡改");

        // Flip magic byte
        var badMagic = (byte[])rawEnvelope.Clone();
        badMagic[0] ^= 0xFF;
        AssertThrows<InvalidDataException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, badMagic, textBytes.Length), "魔数篡改");

        // Truncated envelope
        AssertThrows<InvalidDataException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, rawEnvelope[..^1], textBytes.Length), "截断载荷");

        // Wrong master key
        AssertThrows<CryptographicException>(() => wrongKeyStore.DownloadBytesAsync(textRes.Recipe).GetAwaiter().GetResult(), "错误主密钥");

        // Chunk-swap attack (valid encrypted randEnvelope decoded under textChunkRef.Hash)
        var randEnvelope = provider.GetRawBytes(encStore.GetChunkRelPath(randHash))!;
        AssertThrows<CryptographicException>(() => encStore.DecodeAndVerifyChunkEnvelope(textChunkRef.Hash, randEnvelope, randBytes.Length), "块替换攻击");

        // Downgrade attack (valid plaintext envelope presented to encrypted store)
        var (plainEnv, _) = plainStore.EncodeChunkEnvelope(randHash, randBytes);
        AssertThrows<CryptographicException>(() => encStore.DecodeAndVerifyChunkEnvelope(randHash, plainEnv, randBytes.Length), "未加密降级攻击");

        // Missing key (encrypted envelope presented to unencrypted store)
        AssertThrows<CryptographicException>(() => plainStore.DecodeAndVerifyChunkEnvelope(randHash, randEnvelope, randBytes.Length), "缺少解密密钥");

        // Plaintext store detects bit-flip via BLAKE3 integrity check
        CasChunkStore.ParseEnvelopeHeader(plainEnv, out int plainPayloadOffset);
        var badPlain = (byte[])plainEnv.Clone();
        badPlain[plainPayloadOffset + 10] ^= 0x01;
        AssertThrows<InvalidDataException>(() => plainStore.DecodeAndVerifyChunkEnvelope(randHash, badPlain, randBytes.Length), "明文块 BLAKE3 篡改拦截");

        // DownloadToFileAsync round-trip + atomic replacement
        var outFile = Path.Combine(tmp.Root, "restored", "vault.json");
        encStore.DownloadToFileAsync(textRes.Recipe, outFile).GetAwaiter().GetResult();
        Assert(File.ReadAllBytes(outFile).SequenceEqual(textBytes), "DownloadToFileAsync 落盘内容一致");
    }

    // ==================== 5. Recipe Persistence & Reference-Counted GC ====================

    private static void TestCasReferenceCountedGarbageCollection()
    {
        using var tmp = new TempDir();
        var localIndex = Path.Combine(tmp.Root, "gc-index.json");
        var provider = new MockCasCloudProvider();
        var cdc = new FastCdcOptions(MinSize: 4096, AvgSize: 16384, MaxSize: 65536, NormalizationLevel: 2);

        var shared = BuildPseudoRandomBytes(160 * 1024, seed: 0xC001);
        var unique1 = BuildPseudoRandomBytes(120 * 1024, seed: 0xC002);
        var unique2 = BuildPseudoRandomBytes(120 * 1024, seed: 0xC003);

        var file1 = Concat(shared, unique1);
        var file2 = Concat(shared, unique2);

        CasFileRecipe recipe1;
        CasFileRecipe recipe2;

        using (var store = new CasChunkStore(provider, new CasStoreOptions { Chunking = cdc, LocalIndexPath = localIndex }))
        {
            recipe1 = store.UploadBytesAsync("v1/model.vrm", file1).GetAwaiter().GetResult().Recipe;
            recipe2 = store.UploadBytesAsync("v2/model.vrm", file2).GetAwaiter().GetResult().Recipe;

            // Recipe save/load & JSON round-trip
            store.SaveRecipeAsync("models/v1", recipe1).GetAwaiter().GetResult();
            var loadedRecipe1 = store.LoadRecipeAsync("models/v1").GetAwaiter().GetResult();
            Assert(loadedRecipe1 is not null && loadedRecipe1.FileBlake3 == recipe1.FileBlake3 && loadedRecipe1.Chunks.Count == recipe1.Chunks.Count, "Recipe 持久化往返一致");
            AssertEq(recipe1.FileBlake3, CasFileRecipe.FromJson(recipe1.ToJson(indented: false)).FileBlake3);

            var r1Set = recipe1.Chunks.Select(c => c.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var r2Set = recipe2.Chunks.Select(c => c.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sharedHashes = r1Set.Intersect(r2Set, StringComparer.OrdinalIgnoreCase).ToList();
            var onlyR1Hashes = r1Set.Except(r2Set, StringComparer.OrdinalIgnoreCase).ToList();
            Assert(sharedHashes.Count > 0 && onlyR1Hashes.Count > 0, "file1 与 file2 应既有共享块又有独有块");

            // Dry-run GC with both live recipes -> 0 orphans
            var dryAll = store.CollectGarbageAsync([recipe1, recipe2], dryRun: true).GetAwaiter().GetResult();
            AssertEq(2, dryAll.LiveRecipeCount);
            AssertEq(0, dryAll.OrphanChunkCount);
            AssertEq(0, dryAll.DeletedChunkCount);
            foreach (var h in sharedHashes)
                Assert(dryAll.ChunkReferenceCounts[h] >= 2, $"共享块 {h} 引用计数应 >= 2");

            // Dry-run GC with only recipe2 -> reports onlyR1 as orphans, deletes nothing
            int countBefore = provider.StoredChunkCount;
            var dryDropR1 = store.CollectGarbageAsync([recipe2], dryRun: true).GetAwaiter().GetResult();
            AssertEq(onlyR1Hashes.Count, dryDropR1.OrphanChunkCount);
            AssertEq(0, dryDropR1.DeletedChunkCount);
            AssertEq(countBefore, provider.StoredChunkCount, "dry-run 不得删除任何块");

            // Live GC with only recipe2 -> deletes onlyR1, retains shared + unique2
            var gcDropR1 = store.CollectGarbageAsync([recipe2], dryRun: false).GetAwaiter().GetResult();
            AssertEq(onlyR1Hashes.Count, gcDropR1.DeletedChunkCount);
            AssertEq(r2Set.Count, gcDropR1.LiveChunkCount);
            Assert(gcDropR1.ReclaimedRawBytes > 0 && gcDropR1.ReclaimedStoredBytes > 0, "GC 应统计回收字节数");
            AssertEq(r2Set.Count, provider.StoredChunkCount, "远端仅保留 recipe2 活块");
            foreach (var h in onlyR1Hashes)
                Assert(provider.GetRawBytes(store.GetChunkRelPath(h)) is null, $"孤儿块 {h} 必须已被删除");
            foreach (var h in r2Set)
                Assert(provider.GetRawBytes(store.GetChunkRelPath(h)) is not null, $"活块 {h} 必须保留");

            Assert(store.DownloadBytesAsync(recipe2).GetAwaiter().GetResult().SequenceEqual(file2), "GC 后 recipe2 仍可完整下载");
            AssertThrows<FileNotFoundException>(() => store.DownloadBytesAsync(recipe1).GetAwaiter().GetResult(), "GC 后已回收的 recipe1 应报块缺失");
        }

        // Reload fresh store to verify persisted catalog reflects GC, then GC everything
        using (var reloaded = new CasChunkStore(provider, new CasStoreOptions { Chunking = cdc, LocalIndexPath = localIndex }))
        {
            reloaded.InitializeAsync().GetAwaiter().GetResult();
            AssertEq(provider.StoredChunkCount, reloaded.KnownChunkCount, "重启后 catalog 块数应与 GC 后一致");

            var gcAll = reloaded.CollectGarbageAsync([], dryRun: false).GetAwaiter().GetResult();
            AssertEq(0, gcAll.LiveChunkCount);
            AssertEq(0, provider.StoredChunkCount, "空活配方 GC 后应清空全部孤儿块");
            AssertEq(0, reloaded.KnownChunkCount);
        }
    }

    // ==================== 6. LocalSyncChangeWatcher ====================

    private static void TestLocalSyncChangeWatcherDebounceCursorAndExclusion()
    {
        using var tmp = new TempDir();
        var watchDir = Path.Combine(tmp.Root, "watched");
        var cursorPath = Path.Combine(tmp.Root, "state", "sync-cursor.json");
        Directory.CreateDirectory(watchDir);

        // Pre-verify static exclusion rules
        Assert(LocalSyncChangeWatcher.ShouldExcludePath(watchDir, Path.Combine(watchDir, "stage-calibration.json"), 128, 1024 * 1024, null, out _, out _), "根目录 stage-calibration.json 必须排除");
        Assert(LocalSyncChangeWatcher.ShouldExcludePath(watchDir, Path.Combine(watchDir, "nested", "Stage-Calibration.JSON"), 128, 1024 * 1024, null, out _, out _), "子目录大小写混合 stage-calibration.json 必须排除");
        Assert(LocalSyncChangeWatcher.ShouldExcludePath(watchDir, Path.Combine(watchDir, "node_modules", "a.js"), 10, 1024 * 1024, null, out _, out _), "node_modules 必须排除");
        Assert(LocalSyncChangeWatcher.ShouldExcludePath(watchDir, Path.Combine(watchDir, "foo.json.tmp.abc123"), 10, 1024 * 1024, null, out _, out _), ".tmp. 临时文件必须排除");
        Assert(LocalSyncChangeWatcher.ShouldExcludePath(watchDir, Path.Combine(watchDir, "huge.txt"), 2048, 1024, null, out _, out _), "超大文件必须排除");
        Assert(!LocalSyncChangeWatcher.ShouldExcludePath(watchDir, Path.Combine(watchDir, "avatars", "pet.vrm"), 1024, 1024 * 1024, null, out _, out var vrmRel), "合法 .vrm 不应排除");
        AssertEq("avatars/pet.vrm", vrmRel);

        var allBatches = new ConcurrentQueue<LocalSyncChangeBatch>();
        using var batchSignal = new ManualResetEventSlim(false);
        const long maxSize = 64 * 1024;

        using (var watcher = new LocalSyncChangeWatcher(watchDir, TimeSpan.FromMilliseconds(200), maxSize, cursorFilePath: cursorPath))
        {
            watcher.ChangesDetected += batch =>
            {
                allBatches.Enqueue(batch);
                batchSignal.Set();
            };
            Assert(watcher.Start(), "Watcher 应成功启动");

            // 6a. Rapid 15x writes coalesced into a single debounced Upserted entry
            var notesPath = Path.Combine(watchDir, "notes.md");
            for (int i = 0; i < 15; i++)
            {
                File.WriteAllText(notesPath, $"revision-{i}-" + new string('x', i * 3), AtomicIo.Utf8NoBom);
                Thread.Sleep(15);
            }

            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "高频写入应在防抖窗口后触发批次");
            Thread.Sleep(350);
            var burstChanges = DrainChanges(allBatches);
            var notesHits = burstChanges.Where(c => c.RelPath.Equals("notes.md", StringComparison.OrdinalIgnoreCase)).ToList();
            AssertEq(1, notesHits.Count, $"15 次高频写入应合并为 1 条 notes.md 变更，实际 {notesHits.Count}");
            AssertEq(LocalSyncChangeKind.Upserted, notesHits[0].Kind);

            // 6b. Atomic temp-file rename (create & overwrite) -> only target.json, zero .tmp.* leakage
            batchSignal.Reset();
            var settingsPath = Path.Combine(watchDir, "settings.json");
            AtomicIo.WriteText(settingsPath, "{\"theme\":\"dark\",\"v\":1}");
            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "原子写入新建应触发批次");
            Thread.Sleep(300);
            var atomicCreate = DrainChanges(allBatches);
            Assert(atomicCreate.Any(c => c.RelPath == "settings.json" && c.Kind == LocalSyncChangeKind.Upserted), "应检测到 settings.json Upserted");
            Assert(!atomicCreate.Any(c => c.RelPath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase)), "绝不能暴露 .tmp. 临时文件名");

            batchSignal.Reset();
            AtomicIo.WriteText(settingsPath, "{\"theme\":\"light\",\"v\":2}");
            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "原子写入覆盖应触发批次");
            Thread.Sleep(300);
            var atomicOverwrite = DrainChanges(allBatches);
            Assert(atomicOverwrite.Any(c => c.RelPath == "settings.json" && c.Kind == LocalSyncChangeKind.Upserted), "原子覆盖后应检测到 settings.json Upserted");
            Assert(!atomicOverwrite.Any(c => c.RelPath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase)), "原子覆盖绝不能暴露 .tmp. 临时文件名");

            // 6c. Direct rename A -> B, then rename B -> stage-calibration.json (treated as Deleted(B))
            batchSignal.Reset();
            var alphaPath = Path.Combine(watchDir, "alpha.txt");
            var betaPath = Path.Combine(watchDir, "beta.txt");
            File.WriteAllText(alphaPath, "hello", AtomicIo.Utf8NoBom);
            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "alpha.txt 创建");
            Thread.Sleep(250);
            DrainChanges(allBatches);

            batchSignal.Reset();
            File.Move(alphaPath, betaPath);
            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "alpha -> beta 重命名");
            Thread.Sleep(250);
            var renameChanges = DrainChanges(allBatches);
            Assert(renameChanges.Any(c => c.RelPath == "beta.txt" && c.Kind == LocalSyncChangeKind.Renamed && c.PreviousRelPath == "alpha.txt"), "应记录 Renamed(alpha.txt -> beta.txt)");

            batchSignal.Reset();
            File.Move(betaPath, Path.Combine(watchDir, "stage-calibration.json"), overwrite: true);
            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "beta -> stage-calibration.json 重命名");
            Thread.Sleep(250);
            var renameToExcluded = DrainChanges(allBatches);
            Assert(renameToExcluded.Any(c => c.RelPath == "beta.txt" && c.Kind == LocalSyncChangeKind.Deleted), "移入排除文件名应转化为 Deleted(beta.txt)");
            Assert(!renameToExcluded.Any(c => c.RelPath.Contains("stage-calibration", StringComparison.OrdinalIgnoreCase)), "stage-calibration.json 绝不能进入同步队列");

            // 6d. Absolute exclusion of stage-calibration.json & filtered files/dirs + sentinel flush check
            batchSignal.Reset();
            AtomicIo.WriteText(Path.Combine(watchDir, "stage-calibration.json"), "{\"monitor\":\"local-only\"}");
            AtomicIo.WriteText(Path.Combine(watchDir, "sub1", "stage-calibration.json"), "{\"dpi\":150}");
            AtomicIo.WriteText(Path.Combine(watchDir, "sub2", "Stage-Calibration.JSON"), "{\"dpi\":200}");
            Directory.CreateDirectory(Path.Combine(watchDir, "node_modules", "pkg"));
            File.WriteAllText(Path.Combine(watchDir, "node_modules", "pkg", "index.js"), "module.exports={};");
            Directory.CreateDirectory(Path.Combine(watchDir, ".git"));
            File.WriteAllText(Path.Combine(watchDir, ".git", "HEAD"), "ref: refs/heads/main");
            File.WriteAllText(Path.Combine(watchDir, "runtime.log"), "noise");
            File.WriteAllText(Path.Combine(watchDir, "partial.part"), "noise");
            File.WriteAllBytes(Path.Combine(watchDir, "oversized.txt"), new byte[maxSize + 10]);

            var sentinelPath = Path.Combine(watchDir, "sentinel.txt");
            File.WriteAllText(sentinelPath, "ok", AtomicIo.Utf8NoBom);
            Assert(batchSignal.Wait(TimeSpan.FromSeconds(5)), "sentinel.txt 应触发批次");
            Thread.Sleep(350);
            var filteredBatch = DrainChanges(allBatches);
            AssertEq(1, filteredBatch.Count, $"除 sentinel.txt 外所有排除项必须被拦截，实际收到：{string.Join(", ", filteredBatch.Select(c => $"{c.Kind}:{c.RelPath}"))}");
            AssertEq("sentinel.txt", filteredBatch[0].RelPath);

            // 6e. Persist remote cursor state
            watcher.UpdateRemoteCursor("page-42", "\"etag-7\"", remoteGeneration: 7);
            watcher.Stop();
        }

        Assert(File.Exists(cursorPath), "游标文件必须已持久化到磁盘");

        // 6f. Offline edits while watcher is stopped, including excluded stage-calibration.json
        File.WriteAllText(Path.Combine(watchDir, "offline-added.txt"), "created-while-offline", AtomicIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(watchDir, "notes.md"), "modified-while-offline-with-longer-payload-1234567890", AtomicIo.Utf8NoBom);
        File.Delete(Path.Combine(watchDir, "sentinel.txt"));
        AtomicIo.WriteText(Path.Combine(watchDir, "offline", "stage-calibration.json"), "{\"local\":true}");
        Directory.CreateDirectory(Path.Combine(watchDir, "cache"));
        File.WriteAllText(Path.Combine(watchDir, "cache", "temp.json"), "{}");

        long seqBeforeOffline;
        using (var reopened = new LocalSyncChangeWatcher(watchDir, TimeSpan.FromMilliseconds(200), maxSize, cursorFilePath: cursorPath))
        {
            var snap = reopened.GetCursorSnapshot();
            AssertEq("page-42", snap.RemotePageToken);
            AssertEq("\"etag-7\"", snap.RemoteManifestETag);
            AssertEq(7L, snap.RemoteGeneration);
            Assert(snap.LocalSequence > 0, "LocalSequence 应已持久化");
            Assert(!snap.KnownLocalFiles.Keys.Any(k => k.Contains("stage-calibration", StringComparison.OrdinalIgnoreCase)), "游标 KnownLocalFiles 绝不能收录 stage-calibration.json");
            seqBeforeOffline = snap.LocalSequence;

            var offlineDelta = reopened.ScanOfflineDelta(advanceCursor: true);
            Assert(offlineDelta.Any(c => c.RelPath == "offline-added.txt" && c.Kind == LocalSyncChangeKind.Upserted), "离线新增应检出");
            Assert(offlineDelta.Any(c => c.RelPath == "notes.md" && c.Kind == LocalSyncChangeKind.Upserted), "离线修改应检出");
            Assert(offlineDelta.Any(c => c.RelPath == "sentinel.txt" && c.Kind == LocalSyncChangeKind.Deleted), "离线删除应检出");
            Assert(!offlineDelta.Any(c => c.RelPath.Contains("stage-calibration", StringComparison.OrdinalIgnoreCase)), "离线扫描绝不能收录 stage-calibration.json");
            Assert(!offlineDelta.Any(c => c.RelPath.StartsWith("cache/", StringComparison.OrdinalIgnoreCase)), "离线扫描绝不能收录 cache/");

            AssertEq(0, reopened.ScanOfflineDelta(advanceCursor: false).Count, "推进游标后再次离线扫描应无差异");
        }

        var persisted = SyncDeltaCursor.Load(cursorPath);
        AssertEq(seqBeforeOffline + 1, persisted.LocalSequence, "离线推进后的 LocalSequence 应持久化");
        Assert(persisted.KnownLocalFiles.ContainsKey("offline-added.txt"), "持久化游标应包含 offline-added.txt");
        Assert(!persisted.KnownLocalFiles.ContainsKey("sentinel.txt"), "持久化游标应移除已删除的 sentinel.txt");
    }

    // ==================== Helpers & Fakes ====================

    private static List<LocalSyncChange> DrainChanges(ConcurrentQueue<LocalSyncChangeBatch> queue)
    {
        var result = new List<LocalSyncChange>();
        while (queue.TryDequeue(out var batch))
            result.AddRange(batch.Changes);
        return result;
    }

    private static byte[] BuildBlake3Pattern(int length)
    {
        var buf = new byte[length];
        for (int i = 0; i < length; i++)
            buf[i] = (byte)(i % 251);
        return buf;
    }

    private static byte[] BuildPseudoRandomBytes(int length, int seed)
    {
        var buf = new byte[length];
        new Random(seed).NextBytes(buf);
        return buf;
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var res = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, res, 0, a.Length);
        Buffer.BlockCopy(b, 0, res, a.Length, b.Length);
        return res;
    }

    private static string ToHex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private static void AssertEq<T>(T expected, T actual, string? context = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(context is null ? $"期望 {expected}，实际 {actual}" : $"{context}：期望 {expected}，实际 {actual}");
    }

    private static void AssertThrows<TException>(Action action, string context) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{context}：期望抛出 {typeof(TException).Name}，实际抛出 {ex.GetType().Name}: {ex.Message}");
        }

        throw new InvalidOperationException($"{context}：期望抛出 {typeof(TException).Name}，但未抛出任何异常");
    }

    private sealed class XorMockCompressor : ICasChunkCompressor
    {
        public string AlgorithmId => "mock-zstd";

        public byte[] Compress(ReadOnlySpan<byte> input)
        {
            var outBuf = new byte[input.Length];
            for (int i = 0; i < input.Length; i++)
                outBuf[i] = (byte)(input[i] ^ 0x5A);
            return outBuf;
        }

        public byte[] Decompress(ReadOnlySpan<byte> input, int expectedRawLength)
        {
            if (input.Length != expectedRawLength)
                throw new InvalidDataException("mock-zstd length mismatch");
            return Compress(input);
        }
    }

    private sealed class TrickleStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _maxReadBytes;
        private int _pos;

        public TrickleStream(byte[] data, int maxReadBytes)
        {
            _data = data;
            _maxReadBytes = maxReadBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, _maxReadBytes), _data.Length - _pos);
            if (take <= 0) return 0;
            Buffer.BlockCopy(_data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            int take = Math.Min(Math.Min(buffer.Length, _maxReadBytes), _data.Length - _pos);
            if (take <= 0) return 0;
            _data.AsSpan(_pos, take).CopyTo(buffer.Span);
            _pos += take;
            return take;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class MockCasCloudProvider : ICloudStorageProvider
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private int _chunkUploadCalls;

        public string ProviderName => "MockCAS";
        public bool ForceAsyncYield { get; set; }
        public int? FailOnChunkUploadNumber { get; set; }
        public bool FailCatalogUploadOnceWhenOutage { get; set; }

        public int ChunkUploadCalls => Volatile.Read(ref _chunkUploadCalls);
        public int StoredChunkCount => _files.Keys.Count(k => k.EndsWith(".blk", StringComparison.OrdinalIgnoreCase));

        public byte[]? GetRawBytes(string relPath) => _files.TryGetValue(relPath, out var bytes) ? bytes : null;

        public async Task<string> EnsureRootAsync(CancellationToken ct = default)
        {
            if (ForceAsyncYield) await Task.Yield();
            return "mock-root";
        }

        public async Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            if (ForceAsyncYield) await Task.Yield();
            return _files.TryGetValue(relPath, out var bytes) ? (byte[])bytes.Clone() : null;
        }

        public async Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default)
        {
            if (ForceAsyncYield) await Task.Yield();
            if (relPath.EndsWith(".blk", StringComparison.OrdinalIgnoreCase))
            {
                int callNo = Interlocked.Increment(ref _chunkUploadCalls);
                if (FailOnChunkUploadNumber.HasValue && callNo == FailOnChunkUploadNumber.Value)
                    throw new IOException($"Simulated chunk upload outage at #{callNo}");
            }
            else if (FailCatalogUploadOnceWhenOutage && relPath.EndsWith("/index.json", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Simulated remote catalog outage");
            }

            _files[relPath] = (byte[])bytes.Clone();
            return new RemoteFileRef(relPath, relPath, bytes.Length, DateTime.UtcNow, SkippedIdenticalRemote: false);
        }

        public async Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
        {
            if (ForceAsyncYield) await Task.Yield();
            return _files.TryRemove(relPath, out _);
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ftc-sr2-cas-test-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch { }
        }
    }
}
