using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.Sync;

/// <summary>
/// Pluggable chunk compressor contract for <see cref="CasChunkStore"/>.
/// Ships with native .NET <see cref="BrotliCasChunkCompressor"/> and reserves clean extension points
/// for future Zstd sidecar / dictionary compressors.
/// </summary>
internal interface ICasChunkCompressor
{
    string AlgorithmId { get; }
    byte[] Compress(ReadOnlySpan<byte> input);
    byte[] Decompress(ReadOnlySpan<byte> input, int expectedRawLength);
}

internal sealed class NoOpCasChunkCompressor : ICasChunkCompressor
{
    public const string Id = "none";
    public static NoOpCasChunkCompressor Instance { get; } = new();

    public string AlgorithmId => Id;

    public byte[] Compress(ReadOnlySpan<byte> input) => input.ToArray();

    public byte[] Decompress(ReadOnlySpan<byte> input, int expectedRawLength)
    {
        if (input.Length != expectedRawLength)
            throw new InvalidDataException($"未压缩块长度不匹配：期望 {expectedRawLength} 字节，实际 {input.Length} 字节。");
        return input.ToArray();
    }
}

internal sealed class BrotliCasChunkCompressor : ICasChunkCompressor
{
    public const string Id = "brotli";
    private readonly int _quality;
    private readonly int _window;

    public BrotliCasChunkCompressor(int quality = 4, int window = 22)
    {
        _quality = Math.Clamp(quality, 0, 11);
        _window = Math.Clamp(window, 10, 24);
    }

    public string AlgorithmId => Id;

    public byte[] Compress(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
            return [];

        int maxLen = BrotliEncoder.GetMaxCompressedLength(input.Length);
        var buf = new byte[maxLen];
        if (BrotliEncoder.TryCompress(input, buf, out int written, _quality, _window))
        {
            var result = new byte[written];
            Buffer.BlockCopy(buf, 0, result, 0, written);
            return result;
        }

        using var ms = new MemoryStream();
        using (var brotli = new BrotliStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            brotli.Write(input);
        return ms.ToArray();
    }

    public byte[] Decompress(ReadOnlySpan<byte> input, int expectedRawLength)
    {
        if (expectedRawLength < 0)
            throw new InvalidDataException("无效的块原始长度。");
        if (expectedRawLength == 0)
        {
            if (!input.IsEmpty)
                throw new InvalidDataException("空块的压缩载荷应为空。");
            return [];
        }

        var output = new byte[expectedRawLength];
        if (!BrotliDecoder.TryDecompress(input, output, out int bytesWritten) || bytesWritten != expectedRawLength)
            throw new InvalidDataException($"Brotli 块解压失败或长度不匹配（期望 {expectedRawLength}，实际 {bytesWritten}）。");
        return output;
    }
}

internal sealed class CasChunkRef
{
    public string Hash { get; set; } = string.Empty;
    public long Offset { get; set; }
    public int RawSize { get; set; }
    public int StoredSize { get; set; }
    public string Compression { get; set; } = NoOpCasChunkCompressor.Id;
    public bool Encrypted { get; set; }
}

internal sealed class CasFileRecipe
{
    public int SchemaVersion { get; set; } = 1;
    public string LogicalPath { get; set; } = string.Empty;
    public long TotalSize { get; set; }
    public string FileBlake3 { get; set; } = string.Empty;
    public int ChunkMinSize { get; set; }
    public int ChunkAvgSize { get; set; }
    public int ChunkMaxSize { get; set; }
    public string CompressionAlgorithm { get; set; } = BrotliCasChunkCompressor.Id;
    public bool Encrypted { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<CasChunkRef> Chunks { get; set; } = [];

    public string ToJson(bool indented = true) =>
        JsonSerializer.Serialize(this, indented ? JsonRead.Indented : JsonRead.Compact);

    public static CasFileRecipe FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("CAS 配方清单内容为空。");

        var recipe = JsonSerializer.Deserialize<CasFileRecipe>(json, JsonRead.Indented)
            ?? throw new InvalidDataException("无法反序列化 CAS 配方清单。");
        recipe.Chunks ??= [];
        return recipe;
    }
}

internal sealed class CasCatalogEntry
{
    public string Hash { get; set; } = string.Empty;
    public string RelPath { get; set; } = string.Empty;
    public int RawSize { get; set; }
    public int StoredSize { get; set; }
    public string Compression { get; set; } = NoOpCasChunkCompressor.Id;
    public bool Encrypted { get; set; }
    public string? RemoteFileId { get; set; }
    public DateTime UploadedUtc { get; set; } = DateTime.UtcNow;
}

internal sealed class CasChunkCatalog
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public Dictionary<string, CasCatalogEntry> Chunks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record CasUploadResult(
    CasFileRecipe Recipe,
    int TotalChunks,
    int UploadedChunks,
    int DeduplicatedChunks,
    long RawBytes,
    long UploadedRawBytes,
    long UploadedStoredBytes,
    long DeduplicatedRawBytes)
{
    public double UploadedRawRatio => RawBytes == 0 ? 0.0 : (double)UploadedRawBytes / RawBytes;
    public double UploadedStoredRatio => RawBytes == 0 ? 0.0 : (double)UploadedStoredBytes / RawBytes;
}

internal sealed record CasGcReport(
    int LiveRecipeCount,
    int LiveChunkCount,
    int TotalChunkReferences,
    int OrphanChunkCount,
    int DeletedChunkCount,
    long ReclaimedRawBytes,
    long ReclaimedStoredBytes,
    IReadOnlyList<string> DeletedChunkHashes,
    IReadOnlyDictionary<string, int> ChunkReferenceCounts);

internal sealed record CasChunkEnvelopeHeader(
    byte Version,
    bool Encrypted,
    string Compression,
    int RawSize,
    int StoredPayloadSize,
    byte[]? Nonce,
    byte[]? Tag);

internal sealed class CasStoreOptions
{
    public string RootPrefix { get; init; } = "cas";
    public FastCdcOptions Chunking { get; init; } = FastCdcOptions.Default;
    public ICasChunkCompressor? Compressor { get; init; }
    public IReadOnlyList<ICasChunkCompressor>? AdditionalDecompressors { get; init; }
    public byte[]? EncryptionKey { get; init; }
    public bool SkipCompressionIfLarger { get; init; } = true;
    public string? LocalIndexPath { get; init; }
    public int LocalCheckpointIntervalChunks { get; init; } = 16;
    public int RemoteCheckpointIntervalChunks { get; init; } = 64;
    public int MaxAllowedChunkRawBytes { get; init; } = 16 * 1024 * 1024;
}

/// <summary>
/// Immutable Content-Addressed Storage (CAS) chunk repository layered on <see cref="ICloudStorageProvider"/> (S-03):
/// - FastCDC variable-length chunking + BLAKE3 content addressing
/// - Cross-file and intra-file deduplication + crash/interruption resumable chunk uploads
/// - Native Brotli compression with pluggable <see cref="ICasChunkCompressor"/> (Zstd sidecar ready)
/// - AES-256-GCM per-chunk authenticated encryption with per-chunk derived unique key/nonce and chunk-hash AAD
/// - Recipe serialization and reference-counted orphan garbage collection
/// </summary>
internal sealed class CasChunkStore : IDisposable
{
    private static readonly byte[] EnvelopeMagic = [(byte)'F', (byte)'T', (byte)'C', (byte)'C'];
    private const byte EnvelopeVersion = 1;
    private const byte FlagEncrypted = 0x01;
    private const int MinEnvelopeHeaderBytes = 4 + 1 + 1 + 1 + 4 + 4;

    private readonly ICloudStorageProvider _provider;
    private readonly FastCdcChunker _chunker;
    private readonly ICasChunkCompressor _compressor;
    private readonly Dictionary<string, ICasChunkCompressor> _decompressors = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[]? _masterKey;
    private readonly string _rootPrefix;
    private readonly string? _localIndexPath;
    private readonly bool _skipCompressionIfLarger;
    private readonly int _localCheckpointInterval;
    private readonly int _remoteCheckpointInterval;
    private readonly int _maxAllowedChunkRawBytes;

    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CasCatalogEntry> _knownChunks = new(StringComparer.OrdinalIgnoreCase);
    private bool _catalogLoaded;
    private bool _disposed;

    public CasChunkStore(ICloudStorageProvider provider, CasStoreOptions? options = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        var opt = options ?? new CasStoreOptions();

        _chunker = new FastCdcChunker(opt.Chunking);
        _compressor = opt.Compressor ?? new BrotliCasChunkCompressor();
        _rootPrefix = NormalizeRelPath(string.IsNullOrWhiteSpace(opt.RootPrefix) ? "cas" : opt.RootPrefix);
        _localIndexPath = string.IsNullOrWhiteSpace(opt.LocalIndexPath) ? null : opt.LocalIndexPath;
        _skipCompressionIfLarger = opt.SkipCompressionIfLarger;
        _localCheckpointInterval = Math.Max(1, opt.LocalCheckpointIntervalChunks);
        _remoteCheckpointInterval = Math.Max(1, opt.RemoteCheckpointIntervalChunks);
        _maxAllowedChunkRawBytes = Math.Max(_chunker.Options.MaxSize, opt.MaxAllowedChunkRawBytes);

        RegisterCompressor(NoOpCasChunkCompressor.Instance);
        RegisterCompressor(new BrotliCasChunkCompressor());
        RegisterCompressor(_compressor);
        if (opt.AdditionalDecompressors is not null)
        {
            foreach (var extra in opt.AdditionalDecompressors)
            {
                if (extra is not null)
                    RegisterCompressor(extra);
            }
        }

        if (opt.EncryptionKey is not null)
        {
            if (opt.EncryptionKey.Length != CloudSyncCrypto.KeySizeBytes)
                throw new ArgumentException($"CAS 块加密密钥长度必须为 {CloudSyncCrypto.KeySizeBytes} 字节（AES-256）。", nameof(options));
            _masterKey = (byte[])opt.EncryptionKey.Clone();
        }
    }

    public bool EncryptionEnabled => _masterKey is not null;
    public string RootPrefix => _rootPrefix;
    public string CatalogRelPath => $"{_rootPrefix}/index.json";
    public FastCdcChunker Chunker => _chunker;
    public ICasChunkCompressor Compressor => _compressor;
    public int KnownChunkCount => _knownChunks.Count;

    public string GetChunkRelPath(string chunkBlake3Hex)
    {
        var norm = ValidateBlake3Hex(chunkBlake3Hex);
        return $"{_rootPrefix}/chunks/{norm[..2]}/{norm}.blk";
    }

    public string GetRecipeRelPath(string recipeId)
    {
        if (string.IsNullOrWhiteSpace(recipeId))
            throw new ArgumentException("配方 ID 不能为空。", nameof(recipeId));
        var safe = NormalizeRelPath(recipeId).Replace("..", "_", StringComparison.Ordinal);
        return safe.EndsWith(".recipe.json", StringComparison.OrdinalIgnoreCase)
            ? $"{_rootPrefix}/recipes/{safe}"
            : $"{_rootPrefix}/recipes/{safe}.recipe.json";
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
    }

    public async Task<CasUploadResult> UploadBytesAsync(string logicalPath, byte[] bytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var ms = new MemoryStream(bytes, writable: false);
        return await UploadStreamAsync(logicalPath, ms, ct).ConfigureAwait(false);
    }

    public async Task<CasUploadResult> UploadLocalFileAsync(string logicalPath, string localFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localFilePath))
            throw new ArgumentException("本地文件路径不能为空。", nameof(localFilePath));

        using var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
        return await UploadStreamAsync(logicalPath, fs, ct).ConfigureAwait(false);
    }

    public async Task<CasUploadResult> UploadStreamAsync(string logicalPath, Stream contentStream, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(contentStream);

        await _provider.EnsureRootAsync(ct).ConfigureAwait(false);
        await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);

        var chunkRefs = new List<CasChunkRef>();
        int uploadedChunks = 0;
        int deduplicatedChunks = 0;
        long uploadedRawBytes = 0;
        long uploadedStoredBytes = 0;
        long deduplicatedRawBytes = 0;
        int unsavedLocalCount = 0;
        int unsavedRemoteCount = 0;
        bool completedNormally = false;

        try
        {
            var summary = await _chunker.ChunkStreamAsync(contentStream, async (chunk, token) =>
            {
                if (_knownChunks.TryGetValue(chunk.Blake3Hex, out var existing)
                    && existing.Encrypted == EncryptionEnabled
                    && existing.RawSize == chunk.Length)
                {
                    deduplicatedChunks++;
                    deduplicatedRawBytes += chunk.Length;
                    chunkRefs.Add(new CasChunkRef
                    {
                        Hash = existing.Hash,
                        Offset = chunk.Offset,
                        RawSize = existing.RawSize,
                        StoredSize = existing.StoredSize,
                        Compression = existing.Compression,
                        Encrypted = existing.Encrypted
                    });
                    return;
                }

                var (envelopeBytes, usedCodec) = EncodeChunkEnvelope(chunk.Blake3Hex, chunk.Data);
                var relPath = GetChunkRelPath(chunk.Blake3Hex);
                var remoteRef = await _provider.UploadByRelPathAsync(
                    relPath,
                    envelopeBytes,
                    "application/octet-stream",
                    existingFileId: null,
                    ct: token).ConfigureAwait(false);

                var entry = new CasCatalogEntry
                {
                    Hash = chunk.Blake3Hex,
                    RelPath = relPath,
                    RawSize = chunk.Length,
                    StoredSize = envelopeBytes.Length,
                    Compression = usedCodec,
                    Encrypted = EncryptionEnabled,
                    RemoteFileId = remoteRef.FileId,
                    UploadedUtc = DateTime.UtcNow
                };

                _knownChunks[chunk.Blake3Hex] = entry;
                unsavedLocalCount++;
                if (unsavedLocalCount >= _localCheckpointInterval)
                {
                    SaveLocalCatalogSnapshotBestEffort();
                    unsavedLocalCount = 0;
                }

                if (remoteRef.SkippedIdenticalRemote)
                {
                    deduplicatedChunks++;
                    deduplicatedRawBytes += chunk.Length;
                }
                else
                {
                    uploadedChunks++;
                    uploadedRawBytes += chunk.Length;
                    uploadedStoredBytes += envelopeBytes.Length;
                }

                unsavedRemoteCount++;
                if (unsavedRemoteCount >= _remoteCheckpointInterval)
                {
                    await PersistCatalogAsync(token).ConfigureAwait(false);
                    unsavedRemoteCount = 0;
                    unsavedLocalCount = 0;
                }

                chunkRefs.Add(new CasChunkRef
                {
                    Hash = entry.Hash,
                    Offset = chunk.Offset,
                    RawSize = entry.RawSize,
                    StoredSize = entry.StoredSize,
                    Compression = entry.Compression,
                    Encrypted = entry.Encrypted
                });
            }, ct).ConfigureAwait(false);

            if (unsavedRemoteCount > 0)
            {
                await PersistCatalogAsync(ct).ConfigureAwait(false);
                unsavedRemoteCount = 0;
                unsavedLocalCount = 0;
            }
            else if (unsavedLocalCount > 0)
            {
                SaveLocalCatalogSnapshotBestEffort();
                unsavedLocalCount = 0;
            }

            completedNormally = true;

            var recipe = new CasFileRecipe
            {
                SchemaVersion = 1,
                LogicalPath = NormalizeRelPath(logicalPath),
                TotalSize = summary.TotalBytes,
                FileBlake3 = summary.FileBlake3Hex,
                ChunkMinSize = _chunker.Options.MinSize,
                ChunkAvgSize = _chunker.Options.AvgSize,
                ChunkMaxSize = _chunker.Options.MaxSize,
                CompressionAlgorithm = _compressor.AlgorithmId,
                Encrypted = EncryptionEnabled,
                CreatedUtc = DateTime.UtcNow,
                Chunks = chunkRefs
            };

            return new CasUploadResult(
                recipe,
                chunkRefs.Count,
                uploadedChunks,
                deduplicatedChunks,
                summary.TotalBytes,
                uploadedRawBytes,
                uploadedStoredBytes,
                deduplicatedRawBytes);
        }
        finally
        {
            if (!completedNormally && (unsavedLocalCount > 0 || unsavedRemoteCount > 0))
            {
                SaveLocalCatalogSnapshotBestEffort();
                try
                {
                    await PersistCatalogAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Preserve original interruption/network error; local checkpoint already captured progress.
                }
            }
        }
    }

    public async Task<byte[]> DownloadBytesAsync(CasFileRecipe recipe, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        using var ms = new MemoryStream(recipe.TotalSize is > 0 and < int.MaxValue ? (int)recipe.TotalSize : 0);
        await DownloadToStreamAsync(recipe, ms, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    public async Task DownloadToFileAsync(CasFileRecipe recipe, string localFilePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (string.IsNullOrWhiteSpace(localFilePath))
            throw new ArgumentException("目标文件路径不能为空。", nameof(localFilePath));

        var dir = Path.GetDirectoryName(localFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = localFilePath + ".cas.tmp." + Guid.NewGuid().ToString("N");
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                await DownloadToStreamAsync(recipe, fs, ct).ConfigureAwait(false);
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(tempPath, localFilePath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public async Task DownloadToStreamAsync(CasFileRecipe recipe, Stream destination, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(destination);

        await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);

        var fileHasher = Blake3Hash.CreateHasher();
        long writtenBytes = 0;

        foreach (var chunkRef in recipe.Chunks)
        {
            ct.ThrowIfCancellationRequested();

            var chunkHash = ValidateBlake3Hex(chunkRef.Hash);
            if (chunkRef.Offset != writtenBytes)
                throw new InvalidDataException($"CAS 配方偏移不连续：块 {chunkHash} 期望偏移 {writtenBytes}，实际 {chunkRef.Offset}。");

            var relPath = GetChunkRelPath(chunkHash);
            string? knownFileId = _knownChunks.TryGetValue(chunkHash, out var catEntry) ? catEntry.RemoteFileId : null;
            var envelopeBytes = await _provider.DownloadByRelPathAsync(relPath, knownFileId, ct).ConfigureAwait(false);
            if (envelopeBytes is null)
                throw new FileNotFoundException($"远端 CAS 块缺失：{relPath}", relPath);

            var rawChunk = DecodeAndVerifyChunkEnvelope(chunkHash, envelopeBytes, chunkRef.RawSize);
            fileHasher.Update(rawChunk);
            await destination.WriteAsync(rawChunk, ct).ConfigureAwait(false);
            writtenBytes += rawChunk.Length;
        }

        if (writtenBytes != recipe.TotalSize)
            throw new InvalidDataException($"CAS 重组文件大小不匹配：期望 {recipe.TotalSize} 字节，实际 {writtenBytes} 字节。");

        var actualFileHash = fileHasher.FinalizeHex();
        if (!string.Equals(actualFileHash, recipe.FileBlake3, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"CAS 重组文件整体 BLAKE3 校验失败：期望 {recipe.FileBlake3}，实际 {actualFileHash}。");
    }

    public async Task<RemoteFileRef> SaveRecipeAsync(string recipeId, CasFileRecipe recipe, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(recipe);
        await _provider.EnsureRootAsync(ct).ConfigureAwait(false);
        var relPath = GetRecipeRelPath(recipeId);
        var bytes = AtomicIo.Utf8NoBom.GetBytes(recipe.ToJson(indented: true));
        return await _provider.UploadByRelPathAsync(relPath, bytes, "application/json", null, ct).ConfigureAwait(false);
    }

    public async Task<CasFileRecipe?> LoadRecipeAsync(string recipeId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var relPath = GetRecipeRelPath(recipeId);
        var bytes = await _provider.DownloadByRelPathAsync(relPath, null, ct).ConfigureAwait(false);
        if (bytes is null)
            return null;
        return CasFileRecipe.FromJson(AtomicIo.Utf8NoBom.GetString(bytes));
    }

    /// <summary>
    /// Reference-counted garbage collection: retains every chunk referenced by at least one live recipe
    /// and deletes only 0-reference orphan chunks from storage and catalog.
    /// </summary>
    public async Task<CasGcReport> CollectGarbageAsync(
        IEnumerable<CasFileRecipe> liveRecipes,
        bool dryRun = false,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(liveRecipes);

        await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);

        var refCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int liveRecipeCount = 0;
        int totalReferences = 0;

        foreach (var recipe in liveRecipes)
        {
            if (recipe is null) continue;
            liveRecipeCount++;
            foreach (var chunk in recipe.Chunks)
            {
                var hash = ValidateBlake3Hex(chunk.Hash);
                refCounts[hash] = refCounts.TryGetValue(hash, out int current) ? current + 1 : 1;
                totalReferences++;
            }
        }

        var snapshot = _knownChunks.Values.ToList();
        var orphans = new List<CasCatalogEntry>();
        int liveChunks = 0;

        foreach (var entry in snapshot)
        {
            if (refCounts.TryGetValue(entry.Hash, out int rc) && rc > 0)
                liveChunks++;
            else
                orphans.Add(entry);
        }

        var deletedHashes = new List<string>(orphans.Count);
        long reclaimedRaw = 0;
        long reclaimedStored = 0;

        if (!dryRun && orphans.Count > 0)
        {
            bool catalogPersisted = false;
            try
            {
                foreach (var orphan in orphans)
                {
                    ct.ThrowIfCancellationRequested();
                    await _provider.DeleteByRelPathAsync(orphan.RelPath, orphan.RemoteFileId, ct).ConfigureAwait(false);
                    _knownChunks.TryRemove(orphan.Hash, out _);
                    deletedHashes.Add(orphan.Hash);
                    reclaimedRaw += orphan.RawSize;
                    reclaimedStored += orphan.StoredSize;
                }

                await PersistCatalogAsync(ct).ConfigureAwait(false);
                catalogPersisted = true;
            }
            finally
            {
                if (!catalogPersisted && deletedHashes.Count > 0)
                {
                    SaveLocalCatalogSnapshotBestEffort();
                    try { await PersistCatalogAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch { }
                }
            }
        }

        return new CasGcReport(
            liveRecipeCount,
            liveChunks,
            totalReferences,
            orphans.Count,
            deletedHashes.Count,
            reclaimedRaw,
            reclaimedStored,
            deletedHashes,
            refCounts);
    }

    internal (byte[] EnvelopeBytes, string UsedCodec) EncodeChunkEnvelope(string chunkBlake3Hex, ReadOnlySpan<byte> rawChunk)
    {
        var normHash = ValidateBlake3Hex(chunkBlake3Hex);
        string codecId = _compressor.AlgorithmId;
        byte[] payload;

        if (string.Equals(codecId, NoOpCasChunkCompressor.Id, StringComparison.OrdinalIgnoreCase))
        {
            payload = rawChunk.ToArray();
        }
        else
        {
            var compressed = _compressor.Compress(rawChunk);
            if (_skipCompressionIfLarger && compressed.Length >= rawChunk.Length)
            {
                codecId = NoOpCasChunkCompressor.Id;
                payload = rawChunk.ToArray();
            }
            else
            {
                payload = compressed;
            }
        }

        var codecBytes = Encoding.UTF8.GetBytes(codecId);
        if (codecBytes.Length == 0 || codecBytes.Length > byte.MaxValue)
            throw new InvalidOperationException($"无效的压缩算法标识：{codecId}");

        bool encrypt = _masterKey is not null;
        byte flags = encrypt ? FlagEncrypted : (byte)0;
        int headerLen = 4 + 1 + 1 + 1 + codecBytes.Length + 4 + 4;
        int cryptoOverhead = encrypt ? (CloudSyncCrypto.NonceSizeBytes + CloudSyncCrypto.TagSizeBytes) : 0;
        var envelope = new byte[headerLen + cryptoOverhead + payload.Length];

        int pos = 0;
        EnvelopeMagic.CopyTo(envelope, pos); pos += 4;
        envelope[pos++] = EnvelopeVersion;
        envelope[pos++] = flags;
        envelope[pos++] = (byte)codecBytes.Length;
        Buffer.BlockCopy(codecBytes, 0, envelope, pos, codecBytes.Length); pos += codecBytes.Length;
        BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(pos, 4), rawChunk.Length); pos += 4;
        BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(pos, 4), payload.Length); pos += 4;

        if (encrypt)
        {
            var payloadHashHex = string.Equals(codecId, NoOpCasChunkCompressor.Id, StringComparison.OrdinalIgnoreCase)
                ? normHash
                : Blake3Hash.HashHex(payload);
            DeriveChunkKeyAndNonce(_masterKey!, normHash, codecId, rawChunk.Length, out var chunkKey, out var nonce, payloadHashHex);
            try
            {
                var aad = BuildChunkAad(normHash, codecId, rawChunk.Length, payload.Length);
                var tag = new byte[CloudSyncCrypto.TagSizeBytes];
                var ciphertext = new byte[payload.Length];

                using (var gcm = new AesGcm(chunkKey, CloudSyncCrypto.TagSizeBytes))
                    gcm.Encrypt(nonce, payload, ciphertext, tag, aad);

                Buffer.BlockCopy(nonce, 0, envelope, pos, CloudSyncCrypto.NonceSizeBytes); pos += CloudSyncCrypto.NonceSizeBytes;
                Buffer.BlockCopy(tag, 0, envelope, pos, CloudSyncCrypto.TagSizeBytes); pos += CloudSyncCrypto.TagSizeBytes;
                Buffer.BlockCopy(ciphertext, 0, envelope, pos, ciphertext.Length);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunkKey);
            }
        }
        else
        {
            Buffer.BlockCopy(payload, 0, envelope, pos, payload.Length);
        }

        return (envelope, codecId);
    }

    internal byte[] DecodeAndVerifyChunkEnvelope(string expectedChunkBlake3Hex, ReadOnlySpan<byte> envelope, int? expectedRawSize = null)
    {
        var normHash = ValidateBlake3Hex(expectedChunkBlake3Hex);
        var header = ParseEnvelopeHeader(envelope, out int payloadOffset);

        if (header.RawSize < 0 || header.RawSize > _maxAllowedChunkRawBytes)
            throw new InvalidDataException($"CAS 块声明的原始长度超出安全上限：{header.RawSize}");
        if (expectedRawSize.HasValue && header.RawSize != expectedRawSize.Value)
            throw new InvalidDataException($"CAS 块 {normHash} 原始长度与配方不匹配：期望 {expectedRawSize.Value}，块头 {header.RawSize}。");

        if (EncryptionEnabled && !header.Encrypted)
            throw new CryptographicException($"拒绝降级读取未加密 CAS 块：{normHash}。");
        if (!EncryptionEnabled && header.Encrypted)
            throw new CryptographicException($"CAS 块 {normHash} 已加密，但当前存储未配置解密密钥。");

        var storedPayloadSpan = envelope.Slice(payloadOffset);
        if (storedPayloadSpan.Length != header.StoredPayloadSize)
            throw new InvalidDataException($"CAS 块 {normHash} 载荷截断或长度异常：期望 {header.StoredPayloadSize}，实际 {storedPayloadSpan.Length}。");

        byte[] compressedPayload;
        if (header.Encrypted)
        {
            DeriveChunkKeyAndNonce(_masterKey!, normHash, header.Compression, header.RawSize, out var chunkKey, out _);
            try
            {
                var aad = BuildChunkAad(normHash, header.Compression, header.RawSize, header.StoredPayloadSize);
                compressedPayload = new byte[header.StoredPayloadSize];
                using var gcm = new AesGcm(chunkKey, CloudSyncCrypto.TagSizeBytes);
                gcm.Decrypt(header.Nonce!, storedPayloadSpan, header.Tag!, compressedPayload, aad);
            }
            catch (AuthenticationTagMismatchException ex)
            {
                throw new CryptographicException($"CAS 块 {normHash} AES-256-GCM 认证校验失败（密文被篡改、密钥不匹配或发生块替换攻击）。", ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunkKey);
            }
        }
        else
        {
            compressedPayload = storedPayloadSpan.ToArray();
        }

        if (!_decompressors.TryGetValue(header.Compression, out var decompressor))
            throw new NotSupportedException($"未注册 CAS 块解压器：{header.Compression}");

        var rawChunk = decompressor.Decompress(compressedPayload, header.RawSize);
        var actualHash = Blake3Hash.HashHex(rawChunk);
        if (!string.Equals(actualHash, normHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"CAS 块内容 BLAKE3 完整性校验失败：期望 {normHash}，实际 {actualHash}。");

        return rawChunk;
    }

    internal static CasChunkEnvelopeHeader ParseEnvelopeHeader(ReadOnlySpan<byte> envelope, out int payloadOffset)
    {
        if (envelope.Length < MinEnvelopeHeaderBytes)
            throw new InvalidDataException("CAS 块封装过短，缺少完整头部。");

        if (!envelope[..4].SequenceEqual(EnvelopeMagic))
            throw new InvalidDataException("CAS 块魔数无效（非 FTCC 格式）。");

        byte version = envelope[4];
        if (version != EnvelopeVersion)
            throw new InvalidDataException($"不支持的 CAS 块封装版本：{version}");

        byte flags = envelope[5];
        if ((flags & ~FlagEncrypted) != 0)
            throw new InvalidDataException($"CAS 块包含未知标志位：0x{flags:X2}");
        bool encrypted = (flags & FlagEncrypted) != 0;
        byte codecLen = envelope[6];
        int headerEnd = 7 + codecLen + 8;
        if (codecLen == 0 || envelope.Length < headerEnd)
            throw new InvalidDataException("CAS 块压缩算法头损坏。");

        string codec = Encoding.UTF8.GetString(envelope.Slice(7, codecLen));
        int rawSize = BinaryPrimitives.ReadInt32LittleEndian(envelope.Slice(7 + codecLen, 4));
        int storedSize = BinaryPrimitives.ReadInt32LittleEndian(envelope.Slice(7 + codecLen + 4, 4));
        if (rawSize < 0 || storedSize < 0)
            throw new InvalidDataException("CAS 块头包含非法负长度。");

        int pos = headerEnd;
        byte[]? nonce = null;
        byte[]? tag = null;
        if (encrypted)
        {
            if (envelope.Length < pos + CloudSyncCrypto.NonceSizeBytes + CloudSyncCrypto.TagSizeBytes)
                throw new InvalidDataException("加密 CAS 块缺少完整的 Nonce 或 GCM Tag。");
            nonce = envelope.Slice(pos, CloudSyncCrypto.NonceSizeBytes).ToArray();
            pos += CloudSyncCrypto.NonceSizeBytes;
            tag = envelope.Slice(pos, CloudSyncCrypto.TagSizeBytes).ToArray();
            pos += CloudSyncCrypto.TagSizeBytes;
        }

        payloadOffset = pos;
        return new CasChunkEnvelopeHeader(version, encrypted, codec, rawSize, storedSize, nonce, tag);
    }

    /// <summary>
    /// Derives a unique 256-bit chunk subkey and unique 96-bit GCM nonce per chunk hash using keyed BLAKE3.
    /// </summary>
    internal static void DeriveChunkKeyAndNonce(
        ReadOnlySpan<byte> masterKey,
        string chunkBlake3Hex,
        string codecId,
        int rawSize,
        out byte[] chunkKey,
        out byte[] nonce,
        string? payloadBlake3Hex = null)
    {
        var keyMaterial = Encoding.UTF8.GetBytes($"ftc-cas-key-v1|{chunkBlake3Hex}");
        chunkKey = Blake3Hash.KeyedHash(masterKey, keyMaterial, CloudSyncCrypto.KeySizeBytes);

        var nonceMaterial = Encoding.UTF8.GetBytes(payloadBlake3Hex is null
            ? $"ftc-cas-nonce-v1|{chunkBlake3Hex}|{codecId}|{rawSize}"
            : $"ftc-cas-nonce-v1|{chunkBlake3Hex}|{codecId}|{rawSize}|{payloadBlake3Hex}");
        nonce = Blake3Hash.KeyedHash(masterKey, nonceMaterial, CloudSyncCrypto.NonceSizeBytes);
    }

    private static byte[] BuildChunkAad(string chunkBlake3Hex, string codecId, int rawSize, int storedPayloadSize) =>
        Encoding.UTF8.GetBytes($"ftc-cas-chunk-v1|{chunkBlake3Hex}|{codecId}|{rawSize}|{storedPayloadSize}");

    private void RegisterCompressor(ICasChunkCompressor compressor)
    {
        if (string.IsNullOrWhiteSpace(compressor.AlgorithmId))
            throw new ArgumentException("压缩器 AlgorithmId 不能为空。", nameof(compressor));
        _decompressors[compressor.AlgorithmId] = compressor;
    }

    private async Task EnsureCatalogLoadedAsync(CancellationToken ct)
    {
        if (_catalogLoaded)
            return;

        await _catalogLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_catalogLoaded)
                return;

            // 1. Load local checkpoint catalog first (survives abrupt crash or network drop mid-upload)
            if (!string.IsNullOrWhiteSpace(_localIndexPath) && File.Exists(_localIndexPath))
            {
                try
                {
                    var localJson = AtomicIo.ReadTextShared(_localIndexPath);
                    var localCatalog = JsonSerializer.Deserialize<CasChunkCatalog>(localJson, JsonRead.Indented);
                    if (localCatalog?.Chunks is not null)
                    {
                        foreach (var kv in localCatalog.Chunks)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                                _knownChunks[kv.Key] = kv.Value;
                        }
                    }
                }
                catch { }
            }

            // 2. Load remote catalog and merge
            var remoteBytes = await _provider.DownloadByRelPathAsync(CatalogRelPath, null, ct).ConfigureAwait(false);
            if (remoteBytes is not null && remoteBytes.Length > 0)
            {
                try
                {
                    var remoteCatalog = JsonSerializer.Deserialize<CasChunkCatalog>(remoteBytes, JsonRead.Indented);
                    if (remoteCatalog?.Chunks is not null)
                    {
                        foreach (var kv in remoteCatalog.Chunks)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                                _knownChunks[kv.Key] = kv.Value;
                        }
                    }
                }
                catch { }
            }

            _catalogLoaded = true;
        }
        finally
        {
            _catalogLock.Release();
        }
    }

    private async Task PersistCatalogAsync(CancellationToken ct)
    {
        await _catalogLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var catalog = BuildCatalogSnapshot();
            var json = JsonSerializer.Serialize(catalog, JsonRead.Compact);
            if (!string.IsNullOrWhiteSpace(_localIndexPath))
                AtomicIo.WriteText(_localIndexPath, json);

            var bytes = AtomicIo.Utf8NoBom.GetBytes(json);
            await _provider.UploadByRelPathAsync(CatalogRelPath, bytes, "application/json", null, ct).ConfigureAwait(false);
        }
        finally
        {
            _catalogLock.Release();
        }
    }

    private void SaveLocalCatalogSnapshotBestEffort()
    {
        if (string.IsNullOrWhiteSpace(_localIndexPath))
            return;

        try
        {
            var json = JsonSerializer.Serialize(BuildCatalogSnapshot(), JsonRead.Compact);
            AtomicIo.WriteText(_localIndexPath, json);
        }
        catch { }
    }

    private CasChunkCatalog BuildCatalogSnapshot()
    {
        var copy = new Dictionary<string, CasCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _knownChunks)
            copy[kv.Key] = kv.Value;

        return new CasChunkCatalog
        {
            SchemaVersion = 1,
            UpdatedUtc = DateTime.UtcNow,
            Chunks = copy
        };
    }

    private static string ValidateBlake3Hex(string hash)
    {
        if (string.IsNullOrWhiteSpace(hash) || hash.Length != Blake3Hash.DefaultHashLength * 2)
            throw new ArgumentException($"无效的 BLAKE3 块哈希：{hash}", nameof(hash));

        for (int i = 0; i < hash.Length; i++)
        {
            char c = hash[i];
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex)
                throw new ArgumentException($"BLAKE3 块哈希包含非法字符：{hash}", nameof(hash));
        }

        return hash.ToLowerInvariant();
    }

    private static string NormalizeRelPath(string relPath) =>
        (relPath ?? string.Empty).Replace('\\', '/').Trim('/');

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_masterKey is not null)
            CryptographicOperations.ZeroMemory(_masterKey);
        _catalogLock.Dispose();
    }
}
