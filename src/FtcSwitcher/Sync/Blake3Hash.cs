using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace FtcSwitcher.Sync;

/// <summary>
/// Pure zero-dependency C# implementation of the official BLAKE3 cryptographic hash specification:
/// - Supports single-chunk (&lt;= 1024 B), arbitrary-size Merkle tree hashing, streaming incremental
///   <see cref="Blake3Hasher.Update(ReadOnlySpan{byte})"/> / <see cref="Blake3Hasher.Finalize(Span{byte})"/>,
///   extended output (XOF), keyed MAC mode, and key derivation mode (KDF).
/// </summary>
internal static class Blake3Hash
{
    public const int DefaultHashLength = 32;
    public const int KeyLength = 32;
    public const int BlockLength = 64;
    public const int ChunkLength = 1024;

    internal const uint FlagChunkStart = 1u << 0;
    internal const uint FlagChunkEnd = 1u << 1;
    internal const uint FlagParent = 1u << 2;
    internal const uint FlagRoot = 1u << 3;
    internal const uint FlagKeyedHash = 1u << 4;
    internal const uint FlagDeriveKeyContext = 1u << 5;
    internal const uint FlagDeriveKeyMaterial = 1u << 6;

    internal static readonly uint[] Iv =
    [
        0x6A09E667u, 0xBB67AE85u, 0x3C6EF372u, 0xA54FF53Au,
        0x510E527Fu, 0x9B05688Cu, 0x1F83D9ABu, 0x5BE0CD19u
    ];

    public static Blake3Hasher CreateHasher() => new(Iv, 0u);

    public static Blake3Hasher CreateKeyedHasher(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeyLength)
            throw new ArgumentException($"BLAKE3 keyed hash requires a {KeyLength}-byte key.", nameof(key));

        Span<uint> keyWords = stackalloc uint[8];
        WordsFromLittleEndianBytes(key, keyWords);
        return new Blake3Hasher(keyWords, FlagKeyedHash);
    }

    public static Blake3Hasher CreateDeriveKeyHasher(string context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var contextBytes = Encoding.UTF8.GetBytes(context);
        var contextHasher = new Blake3Hasher(Iv, FlagDeriveKeyContext);
        contextHasher.Update(contextBytes);
        Span<byte> contextKey = stackalloc byte[KeyLength];
        contextHasher.Finalize(contextKey);

        Span<uint> contextKeyWords = stackalloc uint[8];
        WordsFromLittleEndianBytes(contextKey, contextKeyWords);
        return new Blake3Hasher(contextKeyWords, FlagDeriveKeyMaterial);
    }

    public static byte[] Hash(ReadOnlySpan<byte> data, int outputLength = DefaultHashLength)
    {
        if (outputLength < 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        var output = new byte[outputLength];
        Hash(data, output);
        return output;
    }

    public static void Hash(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        var hasher = CreateHasher();
        hasher.Update(data);
        hasher.Finalize(destination);
    }

    public static string HashHex(ReadOnlySpan<byte> data)
    {
        Span<byte> digest = stackalloc byte[DefaultHashLength];
        Hash(data, digest);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    public static byte[] HashStream(Stream stream, int outputLength = DefaultHashLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (outputLength < 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));

        var hasher = CreateHasher();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            hasher.Update(buffer.AsSpan(0, read));

        var output = new byte[outputLength];
        hasher.Finalize(output);
        return output;
    }

    public static string HashStreamHex(Stream stream) =>
        Convert.ToHexString(HashStream(stream, DefaultHashLength)).ToLowerInvariant();

    public static byte[] KeyedHash(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, int outputLength = DefaultHashLength)
    {
        if (outputLength < 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        var output = new byte[outputLength];
        KeyedHash(key, data, output);
        return output;
    }

    public static void KeyedHash(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> destination)
    {
        var hasher = CreateKeyedHasher(key);
        hasher.Update(data);
        hasher.Finalize(destination);
    }

    public static byte[] DeriveKey(string context, ReadOnlySpan<byte> keyMaterial, int outputLength = DefaultHashLength)
    {
        if (outputLength < 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        var output = new byte[outputLength];
        DeriveKey(context, keyMaterial, output);
        return output;
    }

    public static void DeriveKey(string context, ReadOnlySpan<byte> keyMaterial, Span<byte> destination)
    {
        var hasher = CreateDeriveKeyHasher(context);
        hasher.Update(keyMaterial);
        hasher.Finalize(destination);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void WordsFromLittleEndianBytes(ReadOnlySpan<byte> bytes, Span<uint> words)
    {
        for (int i = 0; i < words.Length; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(i * 4, 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void Compress(
        ReadOnlySpan<uint> chainingValue,
        ReadOnlySpan<uint> blockWords,
        ulong counter,
        uint blockLen,
        uint flags,
        Span<uint> stateOut)
    {
        uint s0 = chainingValue[0];
        uint s1 = chainingValue[1];
        uint s2 = chainingValue[2];
        uint s3 = chainingValue[3];
        uint s4 = chainingValue[4];
        uint s5 = chainingValue[5];
        uint s6 = chainingValue[6];
        uint s7 = chainingValue[7];
        uint s8 = 0x6A09E667u;
        uint s9 = 0xBB67AE85u;
        uint s10 = 0x3C6EF372u;
        uint s11 = 0xA54FF53Au;
        uint s12 = (uint)counter;
        uint s13 = (uint)(counter >> 32);
        uint s14 = blockLen;
        uint s15 = flags;

        uint m0 = blockWords[0];
        uint m1 = blockWords[1];
        uint m2 = blockWords[2];
        uint m3 = blockWords[3];
        uint m4 = blockWords[4];
        uint m5 = blockWords[5];
        uint m6 = blockWords[6];
        uint m7 = blockWords[7];
        uint m8 = blockWords[8];
        uint m9 = blockWords[9];
        uint m10 = blockWords[10];
        uint m11 = blockWords[11];
        uint m12 = blockWords[12];
        uint m13 = blockWords[13];
        uint m14 = blockWords[14];
        uint m15 = blockWords[15];

        // Round 1
        Round(ref s0, ref s1, ref s2, ref s3, ref s4, ref s5, ref s6, ref s7,
            ref s8, ref s9, ref s10, ref s11, ref s12, ref s13, ref s14, ref s15,
            m0, m1, m2, m3, m4, m5, m6, m7, m8, m9, m10, m11, m12, m13, m14, m15);

        // Rounds 2..7 with official MSG_PERMUTATION = [2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8]
        for (int r = 0; r < 6; r++)
        {
            (m0, m1, m2, m3, m4, m5, m6, m7, m8, m9, m10, m11, m12, m13, m14, m15) =
                (m2, m6, m3, m10, m7, m0, m4, m13, m1, m11, m12, m5, m9, m14, m15, m8);

            Round(ref s0, ref s1, ref s2, ref s3, ref s4, ref s5, ref s6, ref s7,
                ref s8, ref s9, ref s10, ref s11, ref s12, ref s13, ref s14, ref s15,
                m0, m1, m2, m3, m4, m5, m6, m7, m8, m9, m10, m11, m12, m13, m14, m15);
        }

        stateOut[0] = s0 ^ s8;
        stateOut[1] = s1 ^ s9;
        stateOut[2] = s2 ^ s10;
        stateOut[3] = s3 ^ s11;
        stateOut[4] = s4 ^ s12;
        stateOut[5] = s5 ^ s13;
        stateOut[6] = s6 ^ s14;
        stateOut[7] = s7 ^ s15;

        if (stateOut.Length >= 16)
        {
            stateOut[8] = s8 ^ chainingValue[0];
            stateOut[9] = s9 ^ chainingValue[1];
            stateOut[10] = s10 ^ chainingValue[2];
            stateOut[11] = s11 ^ chainingValue[3];
            stateOut[12] = s12 ^ chainingValue[4];
            stateOut[13] = s13 ^ chainingValue[5];
            stateOut[14] = s14 ^ chainingValue[6];
            stateOut[15] = s15 ^ chainingValue[7];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Round(
        ref uint s0, ref uint s1, ref uint s2, ref uint s3,
        ref uint s4, ref uint s5, ref uint s6, ref uint s7,
        ref uint s8, ref uint s9, ref uint s10, ref uint s11,
        ref uint s12, ref uint s13, ref uint s14, ref uint s15,
        uint m0, uint m1, uint m2, uint m3, uint m4, uint m5, uint m6, uint m7,
        uint m8, uint m9, uint m10, uint m11, uint m12, uint m13, uint m14, uint m15)
    {
        // Column step
        G(ref s0, ref s4, ref s8, ref s12, m0, m1);
        G(ref s1, ref s5, ref s9, ref s13, m2, m3);
        G(ref s2, ref s6, ref s10, ref s14, m4, m5);
        G(ref s3, ref s7, ref s11, ref s15, m6, m7);

        // Diagonal step
        G(ref s0, ref s5, ref s10, ref s15, m8, m9);
        G(ref s1, ref s6, ref s11, ref s12, m10, m11);
        G(ref s2, ref s7, ref s8, ref s13, m12, m13);
        G(ref s3, ref s4, ref s9, ref s14, m14, m15);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(ref uint a, ref uint b, ref uint c, ref uint d, uint mx, uint my)
    {
        a = a + b + mx;
        d = BitOperations.RotateRight(d ^ a, 16);
        c += d;
        b = BitOperations.RotateRight(b ^ c, 12);
        a = a + b + my;
        d = BitOperations.RotateRight(d ^ a, 8);
        c += d;
        b = BitOperations.RotateRight(b ^ c, 7);
    }
}

/// <summary>
/// Incremental streaming BLAKE3 hasher implementing the binary Merkle tree reduction stack
/// (up to 54 subtree chaining values, covering inputs up to 2^64 - 1 bytes).
/// </summary>
internal sealed class Blake3Hasher
{
    private const int MaxTreeDepth = 54;

    private readonly uint[] _keyWords = new uint[8];
    private readonly uint[] _cvStack = new uint[MaxTreeDepth * 8];
    private readonly uint[] _chunkCv = new uint[8];
    private readonly byte[] _block = new byte[Blake3Hash.BlockLength];
    private readonly uint _flags;

    private ulong _chunkCounter;
    private int _blockLen;
    private int _blocksCompressed;
    private int _cvStackLen;

    internal Blake3Hasher(ReadOnlySpan<uint> keyWords, uint flags)
    {
        if (keyWords.Length != 8)
            throw new ArgumentException("BLAKE3 key words must contain 8 uint32 values.", nameof(keyWords));

        keyWords.CopyTo(_keyWords);
        _flags = flags;
        Reset();
    }

    public void Reset()
    {
        _keyWords.AsSpan().CopyTo(_chunkCv);
        _chunkCounter = 0;
        _blockLen = 0;
        _blocksCompressed = 0;
        _cvStackLen = 0;
        Array.Clear(_block);
    }

    public void Update(byte[] input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Update(input.AsSpan());
    }

    public void Update(byte[] input, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(input);
        Update(input.AsSpan(offset, count));
    }

    public void Update(ReadOnlySpan<byte> input)
    {
        Span<uint> blockWords = stackalloc uint[16];
        Span<uint> compressed = stackalloc uint[8];

        while (!input.IsEmpty)
        {
            if (CurrentChunkLength == Blake3Hash.ChunkLength)
            {
                ComputeCurrentChunkCv(blockWords, compressed);
                ulong totalChunks = _chunkCounter + 1;
                AddChunkChainingValue(compressed, totalChunks);

                _keyWords.AsSpan().CopyTo(_chunkCv);
                _chunkCounter = totalChunks;
                _blockLen = 0;
                _blocksCompressed = 0;
            }

            int want = Blake3Hash.ChunkLength - CurrentChunkLength;
            int take = Math.Min(want, input.Length);
            UpdateChunk(input[..take], blockWords, compressed);
            input = input[take..];
        }
    }

    public byte[] Finalize(int outputLength = Blake3Hash.DefaultHashLength)
    {
        if (outputLength < 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        var output = new byte[outputLength];
        Finalize(output);
        return output;
    }

    public string FinalizeHex()
    {
        Span<byte> digest = stackalloc byte[Blake3Hash.DefaultHashLength];
        Finalize(digest);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    public void Finalize(Span<byte> output)
    {
        if (output.IsEmpty)
            return;

        Span<uint> inputCv = stackalloc uint[8];
        Span<uint> blockWords = stackalloc uint[16];
        Span<uint> rightCv = stackalloc uint[8];

        // Start from the current (rightmost) chunk output node without mutating hasher state
        _chunkCv.AsSpan().CopyTo(inputCv);
        BuildPaddedCurrentBlockWords(blockWords);
        ulong counter = _chunkCounter;
        uint blockLen = (uint)_blockLen;
        uint flags = _flags | (_blocksCompressed == 0 ? Blake3Hash.FlagChunkStart : 0u) | Blake3Hash.FlagChunkEnd;

        int parentNodesRemaining = _cvStackLen;
        while (parentNodesRemaining > 0)
        {
            parentNodesRemaining--;
            Blake3Hash.Compress(inputCv, blockWords, counter, blockLen, flags, rightCv);

            // Build parent block: left CV (stack top) || right CV
            _cvStack.AsSpan(parentNodesRemaining * 8, 8).CopyTo(blockWords[..8]);
            rightCv.CopyTo(blockWords[8..]);
            _keyWords.AsSpan().CopyTo(inputCv);
            counter = 0;
            blockLen = Blake3Hash.BlockLength;
            flags = _flags | Blake3Hash.FlagParent;
        }

        WriteRootOutputBytes(inputCv, blockWords, blockLen, flags, output);
    }

    private int CurrentChunkLength => (_blocksCompressed * Blake3Hash.BlockLength) + _blockLen;

    private void UpdateChunk(ReadOnlySpan<byte> input, Span<uint> blockWords, Span<uint> compressed)
    {
        while (!input.IsEmpty)
        {
            if (_blockLen == Blake3Hash.BlockLength)
            {
                Blake3Hash.WordsFromLittleEndianBytes(_block, blockWords);
                uint startFlag = _blocksCompressed == 0 ? Blake3Hash.FlagChunkStart : 0u;
                Blake3Hash.Compress(_chunkCv, blockWords, _chunkCounter, Blake3Hash.BlockLength, _flags | startFlag, compressed);
                compressed.CopyTo(_chunkCv);
                _blocksCompressed++;
                _blockLen = 0;
            }

            int want = Blake3Hash.BlockLength - _blockLen;
            int take = Math.Min(want, input.Length);
            input[..take].CopyTo(_block.AsSpan(_blockLen));
            _blockLen += take;
            input = input[take..];
        }
    }

    private void ComputeCurrentChunkCv(Span<uint> blockWords, Span<uint> cvOut)
    {
        BuildPaddedCurrentBlockWords(blockWords);
        uint startFlag = _blocksCompressed == 0 ? Blake3Hash.FlagChunkStart : 0u;
        Blake3Hash.Compress(
            _chunkCv,
            blockWords,
            _chunkCounter,
            (uint)_blockLen,
            _flags | startFlag | Blake3Hash.FlagChunkEnd,
            cvOut);
    }

    private void BuildPaddedCurrentBlockWords(Span<uint> blockWords)
    {
        Span<byte> padded = stackalloc byte[Blake3Hash.BlockLength];
        if (_blockLen > 0)
            _block.AsSpan(0, _blockLen).CopyTo(padded);
        Blake3Hash.WordsFromLittleEndianBytes(padded, blockWords);
    }

    private void AddChunkChainingValue(ReadOnlySpan<uint> newCv, ulong totalChunks)
    {
        Span<uint> cv = stackalloc uint[8];
        Span<uint> parentBlock = stackalloc uint[16];
        Span<uint> parentCv = stackalloc uint[8];
        newCv.CopyTo(cv);

        while ((totalChunks & 1UL) == 0)
        {
            _cvStackLen--;
            _cvStack.AsSpan(_cvStackLen * 8, 8).CopyTo(parentBlock[..8]);
            cv.CopyTo(parentBlock[8..]);
            Blake3Hash.Compress(_keyWords, parentBlock, 0UL, Blake3Hash.BlockLength, _flags | Blake3Hash.FlagParent, parentCv);
            parentCv.CopyTo(cv);
            totalChunks >>= 1;
        }

        cv.CopyTo(_cvStack.AsSpan(_cvStackLen * 8, 8));
        _cvStackLen++;
    }

    private static void WriteRootOutputBytes(
        ReadOnlySpan<uint> inputCv,
        ReadOnlySpan<uint> blockWords,
        uint blockLen,
        uint flags,
        Span<byte> output)
    {
        Span<uint> words = stackalloc uint[16];
        Span<byte> blockBytes = stackalloc byte[64];
        ulong outputBlockCounter = 0;
        uint rootFlags = flags | Blake3Hash.FlagRoot;

        int written = 0;
        while (written < output.Length)
        {
            Blake3Hash.Compress(inputCv, blockWords, outputBlockCounter, blockLen, rootFlags, words);
            for (int i = 0; i < 16; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(blockBytes.Slice(i * 4, 4), words[i]);

            int take = Math.Min(64, output.Length - written);
            blockBytes[..take].CopyTo(output.Slice(written, take));
            written += take;
            outputBlockCounter++;
        }
    }
}
