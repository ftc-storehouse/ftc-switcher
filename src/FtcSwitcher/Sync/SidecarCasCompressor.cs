using FtcSwitcher.Remote;

namespace FtcSwitcher.Sync;

/// <summary>
/// Pluggable <see cref="ICasChunkCompressor"/> (<c>AlgorithmId = "zstd-sidecar"</c>) backed by the
/// out-of-process Rust <c>ftc-iroh-sidecar</c> via <see cref="IrohSidecarLiveSession"/>.
/// Produces RFC 8878 Zstd-magic (<c>28 B5 2F FD</c>) LZ77/RLE + XXH64 frames when the sidecar is active,
/// and optionally falls back safely to native <see cref="BrotliCasChunkCompressor"/> (<c>FTBR</c>-tagged)
/// when the sidecar is unavailable, without breaking existing <see cref="CasChunkStore"/> Brotli chunks.
/// </summary>
internal sealed class SidecarCasCompressor : ICasChunkCompressor
{
    public const string Id = "zstd-sidecar";
    private static readonly byte[] ZstdMagic = [0x28, 0xB5, 0x2F, 0xFD];
    private static readonly byte[] BrotliFallbackMagic = [(byte)'F', (byte)'T', (byte)'B', (byte)'R'];

    private readonly Func<IrohSidecarLiveSession?> _sessionProvider;
    private readonly BrotliCasChunkCompressor _brotliFallback = new();
    private readonly int _compressionLevel;
    private readonly TimeSpan _rpcTimeout;

    private long _sidecarCompressCount;
    private long _sidecarDecompressCount;
    private long _fallbackCompressCount;
    private long _fallbackDecompressCount;
    private long _totalRawBytesCompressed;
    private long _totalStoredBytesCompressed;

    public SidecarCasCompressor(
        IrohSidecarLiveSession? session,
        int compressionLevel = 3,
        bool allowFallbackToBrotli = true,
        TimeSpan? rpcTimeout = null)
        : this(() => session, compressionLevel, allowFallbackToBrotli, rpcTimeout)
    {
    }

    public SidecarCasCompressor(
        Func<IrohSidecarLiveSession?> sessionProvider,
        int compressionLevel = 3,
        bool allowFallbackToBrotli = true,
        TimeSpan? rpcTimeout = null)
    {
        _sessionProvider = sessionProvider ?? throw new ArgumentNullException(nameof(sessionProvider));
        _compressionLevel = Math.Clamp(compressionLevel, 1, 9);
        AllowFallbackToBrotli = allowFallbackToBrotli;
        _rpcTimeout = rpcTimeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(10);
    }

    public string AlgorithmId => Id;
    public bool AllowFallbackToBrotli { get; }
    public bool IsSidecarAvailable => _sessionProvider() is { IsConnected: true };

    public long SidecarCompressCount => Volatile.Read(ref _sidecarCompressCount);
    public long SidecarDecompressCount => Volatile.Read(ref _sidecarDecompressCount);
    public long FallbackCompressCount => Volatile.Read(ref _fallbackCompressCount);
    public long FallbackDecompressCount => Volatile.Read(ref _fallbackDecompressCount);
    public long TotalRawBytesCompressed => Volatile.Read(ref _totalRawBytesCompressed);
    public long TotalStoredBytesCompressed => Volatile.Read(ref _totalStoredBytesCompressed);
    public double AverageCompressionRatio
    {
        get
        {
            long raw = TotalRawBytesCompressed;
            return raw == 0 ? 0.0 : (double)TotalStoredBytesCompressed / raw;
        }
    }

    public byte[] Compress(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
            return [];

        var session = _sessionProvider();
        if (session is { IsConnected: true })
        {
            var rawCopy = input.ToArray();
            try
            {
                // Offload wait onto ThreadPool to avoid any SynchronizationContext deadlock when called from UI threads.
                var res = Task.Run(async () =>
                {
                    using var cts = new CancellationTokenSource(_rpcTimeout);
                    return await session.CompressChunkAsync(rawCopy, _compressionLevel, cts.Token).ConfigureAwait(false);
                }).GetAwaiter().GetResult();

                Interlocked.Increment(ref _sidecarCompressCount);
                Interlocked.Add(ref _totalRawBytesCompressed, rawCopy.Length);
                Interlocked.Add(ref _totalStoredBytesCompressed, res.Data.Length);
                return res.Data;
            }
            catch (Exception ex) when (AllowFallbackToBrotli && ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Sidecar dropped mid-flight; fall back safely below.
            }
            catch when (!AllowFallbackToBrotli)
            {
                throw;
            }
        }

        if (!AllowFallbackToBrotli)
            throw new InvalidOperationException("Iroh 侧车压缩会话不可用，且当前已禁用 Brotli 回退。");

        var brotliBytes = _brotliFallback.Compress(input);
        var tagged = new byte[BrotliFallbackMagic.Length + brotliBytes.Length];
        Buffer.BlockCopy(BrotliFallbackMagic, 0, tagged, 0, BrotliFallbackMagic.Length);
        Buffer.BlockCopy(brotliBytes, 0, tagged, BrotliFallbackMagic.Length, brotliBytes.Length);

        Interlocked.Increment(ref _fallbackCompressCount);
        Interlocked.Add(ref _totalRawBytesCompressed, input.Length);
        Interlocked.Add(ref _totalStoredBytesCompressed, tagged.Length);
        return tagged;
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
        if (input.Length < 4)
            throw new InvalidDataException("zstd-sidecar 压缩块过短，缺少魔数头。");

        if (input[..4].SequenceEqual(BrotliFallbackMagic))
        {
            var raw = _brotliFallback.Decompress(input[4..], expectedRawLength);
            Interlocked.Increment(ref _fallbackDecompressCount);
            return raw;
        }

        if (input[..4].SequenceEqual(ZstdMagic))
        {
            var session = _sessionProvider();
            if (session is not { IsConnected: true })
                throw new InvalidOperationException("无法解压 Rust 侧车 zstd-sidecar 数据块：Iroh 侧车进程未运行或 IPC 管道已断开。");

            var compressedCopy = input.ToArray();
            var raw = Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(_rpcTimeout);
                return await session.DecompressChunkAsync(compressedCopy, expectedRawLength, cts.Token).ConfigureAwait(false);
            }).GetAwaiter().GetResult();

            Interlocked.Increment(ref _sidecarDecompressCount);
            return raw;
        }

        throw new InvalidDataException(
            $"zstd-sidecar 块魔数无效：0x{input[0]:X2} 0x{input[1]:X2} 0x{input[2]:X2} 0x{input[3]:X2}。");
    }
}
