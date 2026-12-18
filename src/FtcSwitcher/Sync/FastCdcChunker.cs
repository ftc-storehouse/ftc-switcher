using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FtcSwitcher.Sync;

internal sealed record FastCdcOptions(
    int MinSize = FastCdcOptions.DefaultMinSize,
    int AvgSize = FastCdcOptions.DefaultAvgSize,
    int MaxSize = FastCdcOptions.DefaultMaxSize,
    int NormalizationLevel = FastCdcOptions.DefaultNormalizationLevel)
{
    public const int DefaultMinSize = 16 * 1024;   // 16 KiB
    public const int DefaultAvgSize = 64 * 1024;   // 64 KiB
    public const int DefaultMaxSize = 256 * 1024;  // 256 KiB
    public const int DefaultNormalizationLevel = 2;

    public static FastCdcOptions Default { get; } = new();

    public void Validate()
    {
        if (MinSize < 64)
            throw new ArgumentOutOfRangeException(nameof(MinSize), "FastCDC MinSize must be at least 64 bytes.");
        if (AvgSize < MinSize)
            throw new ArgumentOutOfRangeException(nameof(AvgSize), "FastCDC AvgSize must be >= MinSize.");
        if (MaxSize < AvgSize)
            throw new ArgumentOutOfRangeException(nameof(MaxSize), "FastCDC MaxSize must be >= AvgSize.");
        if (NormalizationLevel < 0 || NormalizationLevel > 3)
            throw new ArgumentOutOfRangeException(nameof(NormalizationLevel), "FastCDC NormalizationLevel must be between 0 and 3.");
    }
}

internal sealed record FastCdcChunkInfo(
    long Offset,
    int Length,
    string Blake3Hex);

internal sealed record FastCdcChunk(
    long Offset,
    int Length,
    string Blake3Hex,
    byte[] Data);

internal sealed record FastCdcStreamSummary(
    long TotalBytes,
    int ChunkCount,
    string FileBlake3Hex);

/// <summary>
/// Pure zero-dependency Gear-Hash FastCDC variable-length content-defined chunker with
/// two-level normalized chunking masks (<c>MaskS</c> / <c>MaskL</c>).
/// Streams arbitrarily large VRM / KTX2 / SQLite files in constant memory (&lt; 1 MiB working buffer).
/// </summary>
internal sealed class FastCdcChunker
{
    private static readonly ulong[] GearTable = BuildDeterministicGearTable();

    private readonly ulong _maskS;
    private readonly ulong _maskL;
    private readonly int _normalSize;

    public FastCdcOptions Options { get; }
    internal ulong MaskS => _maskS;
    internal ulong MaskL => _maskL;
    internal int NormalSize => _normalSize;

    public FastCdcChunker(FastCdcOptions? options = null)
    {
        Options = options ?? FastCdcOptions.Default;
        Options.Validate();

        int avgBits = Math.Clamp((int)Math.Round(Math.Log2(Options.AvgSize)), 6, 30);
        int nc = Options.NormalizationLevel;
        int maskSBits = Math.Clamp(avgBits + nc, 1, 48);
        int maskLBits = Math.Clamp(avgBits - nc, 1, 48);

        _maskS = BuildUpperMask(maskSBits);
        _maskL = BuildUpperMask(maskLBits);
        _normalSize = Math.Clamp(Options.AvgSize - (Options.MinSize / 2), Options.MinSize, Options.MaxSize);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public int FindCutPoint(ReadOnlySpan<byte> data)
    {
        int length = data.Length;
        if (length <= Options.MinSize)
            return length;

        int maxEnd = Math.Min(length, Options.MaxSize);
        int normalEnd = Math.Min(maxEnd, _normalSize);
        ulong[] gear = GearTable;
        ulong fp = 0;

        // Warm up the 64-byte Gear rolling window leading into MinSize - 1
        int warmupStart = Math.Max(0, Options.MinSize - 64);
        for (int w = warmupStart; w < Options.MinSize - 1; w++)
            fp = (fp << 1) + gear[data[w]];

        // Normalized phase 1 (MinSize .. NormalSize): stricter MaskS suppresses tiny chunks
        ulong maskS = _maskS;
        for (int i = Options.MinSize - 1; i < normalEnd; i++)
        {
            fp = (fp << 1) + gear[data[i]];
            if ((fp & maskS) == 0)
                return i + 1;
        }

        // Normalized phase 2 (NormalSize .. MaxSize): looser MaskL prevents overly large chunks
        ulong maskL = _maskL;
        for (int i = normalEnd; i < maxEnd; i++)
        {
            fp = (fp << 1) + gear[data[i]];
            if ((fp & maskL) == 0)
                return i + 1;
        }

        return maxEnd;
    }

    public IReadOnlyList<FastCdcChunk> ChunkBytes(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return [];

        var chunks = new List<FastCdcChunk>(Math.Max(1, data.Length / Options.AvgSize + 1));
        int pos = 0;
        while (pos < data.Length)
        {
            var slice = data[pos..];
            int cut = FindCutPoint(slice);
            var chunkSpan = slice[..cut];
            var chunkData = chunkSpan.ToArray();
            var hashHex = Blake3Hash.HashHex(chunkSpan);
            chunks.Add(new FastCdcChunk(pos, cut, hashHex, chunkData));
            pos += cut;
        }
        return chunks;
    }

    public (IReadOnlyList<FastCdcChunkInfo> Chunks, FastCdcStreamSummary Summary) IndexStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var infos = new List<FastCdcChunkInfo>();
        var summary = ChunkStream(stream, copyChunkPayload: false, (offset, span, hashHex, _) =>
        {
            infos.Add(new FastCdcChunkInfo(offset, span.Length, hashHex));
        });
        return (infos, summary);
    }

    public FastCdcStreamSummary ChunkStream(Stream stream, Action<FastCdcChunk> onChunk)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(onChunk);

        return ChunkStream(stream, copyChunkPayload: true, (offset, _, hashHex, copied) =>
        {
            onChunk(new FastCdcChunk(offset, copied!.Length, hashHex, copied));
        });
    }

    public async Task<FastCdcStreamSummary> ChunkStreamAsync(
        Stream stream,
        Func<FastCdcChunk, CancellationToken, Task> onChunkAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(onChunkAsync);

        int bufferSize = Math.Max(Options.MaxSize * 2, 512 * 1024);
        var buffer = new byte[bufferSize];
        int head = 0;
        int tail = 0;
        bool eof = false;
        long fileOffset = 0;
        int chunkCount = 0;
        var fileHasher = Blake3Hash.CreateHasher();

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            while (!eof && (tail - head) < Options.MaxSize)
            {
                if (head > 0 && (buffer.Length - tail) < Options.MaxSize)
                {
                    int remaining = tail - head;
                    if (remaining > 0)
                        Buffer.BlockCopy(buffer, head, buffer, 0, remaining);
                    head = 0;
                    tail = remaining;
                }

                int read = await stream.ReadAsync(buffer.AsMemory(tail, buffer.Length - tail), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    eof = true;
                    break;
                }
                tail += read;
            }

            int available = tail - head;
            if (available == 0)
                break;

            var window = buffer.AsSpan(head, available);
            int cut = FindCutPoint(window);
            var chunkSpan = window[..cut];
            fileHasher.Update(chunkSpan);
            string hashHex = Blake3Hash.HashHex(chunkSpan);
            var payload = chunkSpan.ToArray();

            await onChunkAsync(new FastCdcChunk(fileOffset, cut, hashHex, payload), ct).ConfigureAwait(false);

            head += cut;
            fileOffset += cut;
            chunkCount++;

            if (head == tail)
            {
                head = 0;
                tail = 0;
            }
        }

        return new FastCdcStreamSummary(fileOffset, chunkCount, fileHasher.FinalizeHex());
    }

    private FastCdcStreamSummary ChunkStream(
        Stream stream,
        bool copyChunkPayload,
        Action<long, ReadOnlySpan<byte>, string, byte[]?> onSlice)
    {
        int bufferSize = Math.Max(Options.MaxSize * 2, 512 * 1024);
        var buffer = new byte[bufferSize];
        int head = 0;
        int tail = 0;
        bool eof = false;
        long fileOffset = 0;
        int chunkCount = 0;
        var fileHasher = Blake3Hash.CreateHasher();

        while (true)
        {
            while (!eof && (tail - head) < Options.MaxSize)
            {
                if (head > 0 && (buffer.Length - tail) < Options.MaxSize)
                {
                    int remaining = tail - head;
                    if (remaining > 0)
                        Buffer.BlockCopy(buffer, head, buffer, 0, remaining);
                    head = 0;
                    tail = remaining;
                }

                int read = stream.Read(buffer, tail, buffer.Length - tail);
                if (read == 0)
                {
                    eof = true;
                    break;
                }
                tail += read;
            }

            int available = tail - head;
            if (available == 0)
                break;

            var window = buffer.AsSpan(head, available);
            int cut = FindCutPoint(window);
            var chunkSpan = window[..cut];
            fileHasher.Update(chunkSpan);
            string hashHex = Blake3Hash.HashHex(chunkSpan);
            byte[]? payload = copyChunkPayload ? chunkSpan.ToArray() : null;

            onSlice(fileOffset, chunkSpan, hashHex, payload);

            head += cut;
            fileOffset += cut;
            chunkCount++;

            if (head == tail)
            {
                head = 0;
                tail = 0;
            }
        }

        return new FastCdcStreamSummary(fileOffset, chunkCount, fileHasher.FinalizeHex());
    }

    private static ulong BuildUpperMask(int bitCount)
    {
        if (bitCount <= 0) return 0UL;
        if (bitCount >= 64) return ~0UL;
        return (~0UL) << (64 - bitCount);
    }

    private static ulong[] BuildDeterministicGearTable()
    {
        var raw = Blake3Hash.DeriveKey("FTC-SWITCHER-FASTCDC-GEAR-TABLE-V1", ReadOnlySpan<byte>.Empty, 256 * sizeof(ulong));
        var table = new ulong[256];
        for (int i = 0; i < 256; i++)
            table[i] = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(i * sizeof(ulong), sizeof(ulong)));
        return table;
    }
}
