using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FtcSwitcher;

internal enum Argon2Variant : uint
{
    Argon2d = 0,
    Argon2i = 1,
    Argon2id = 2
}

/// <summary>
/// Pure C#, zero-dependency RFC 9106 Argon2id (with BLAKE2b per RFC 7693) implementation.
/// Supports password, salt, optional secret key (K), and associated data (X) for 2SKD key derivation.
/// </summary>
internal static class Argon2idKdf
{
    public const uint Version = 0x13;
    public const int DefaultMemorySizeKiB = 32_768;
    public const int DefaultIterations = 3;
    public const int DefaultParallelism = 4;
    public const int DefaultTagLength = 32;

    private const int SyncPoints = 4;
    private const int BlockSizeBytes = 1024;
    private const int QWordsInBlock = BlockSizeBytes / 8; // 128
    private const int AddressesInBlock = 128;

    public static byte[] DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int tagLength = DefaultTagLength,
        int memorySizeKiB = DefaultMemorySizeKiB,
        int iterations = DefaultIterations,
        int parallelism = DefaultParallelism,
        ReadOnlySpan<byte> secret = default,
        ReadOnlySpan<byte> associatedData = default) =>
        Hash(Argon2Variant.Argon2id, password, salt, tagLength, memorySizeKiB, iterations, parallelism, secret, associatedData);

    public static byte[] Hash(
        Argon2Variant variant,
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int tagLength,
        int memorySizeKiB,
        int iterations,
        int parallelism,
        ReadOnlySpan<byte> secret = default,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (variant is not (Argon2Variant.Argon2d or Argon2Variant.Argon2i or Argon2Variant.Argon2id))
            throw new ArgumentOutOfRangeException(nameof(variant));
        if (parallelism < 1 || parallelism > 0x00FF_FFFF)
            throw new ArgumentOutOfRangeException(nameof(parallelism), "Argon2 parallelism must be in [1, 2^24 - 1].");
        if (tagLength < 4)
            throw new ArgumentOutOfRangeException(nameof(tagLength), "Argon2 tag length must be at least 4 bytes.");
        if (iterations < 1)
            throw new ArgumentOutOfRangeException(nameof(iterations), "Argon2 iterations must be at least 1.");
        if (salt.Length < 8)
            throw new ArgumentException("Argon2 salt must be at least 8 bytes.", nameof(salt));
        if (memorySizeKiB < 8 * parallelism)
            throw new ArgumentOutOfRangeException(nameof(memorySizeKiB), "Argon2 memory must be at least 8 * parallelism KiB.");

        int laneLength = (memorySizeKiB / (SyncPoints * parallelism)) * SyncPoints;
        int segmentLength = laneLength / SyncPoints;
        int memoryBlocks = laneLength * parallelism;

        byte[] h0 = new byte[64];
        byte[]? h0Ext = new byte[72];
        byte[]? blockBytes = new byte[BlockSizeBytes];
        ulong[]? memory = null;
        byte[] finalBlockBytes = new byte[BlockSizeBytes];

        try
        {
            ComputeInitialHash(variant, password, salt, secret, associatedData,
                (uint)parallelism, (uint)tagLength, (uint)memorySizeKiB, (uint)iterations, h0);

            h0.CopyTo(h0Ext, 0);
            memory = new ulong[(long)memoryBlocks * QWordsInBlock];

            // Initialize first two blocks of each lane: B[i][0] and B[i][1]
            for (int lane = 0; lane < parallelism; lane++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(h0Ext.AsSpan(64, 4), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(h0Ext.AsSpan(68, 4), (uint)lane);
                Blake2bLong(h0Ext, blockBytes);
                ReadBlockLittleEndian(blockBytes, memory.AsSpan((lane * laneLength) * QWordsInBlock, QWordsInBlock));

                BinaryPrimitives.WriteUInt32LittleEndian(h0Ext.AsSpan(64, 4), 1);
                Blake2bLong(h0Ext, blockBytes);
                ReadBlockLittleEndian(blockBytes, memory.AsSpan((lane * laneLength + 1) * QWordsInBlock, QWordsInBlock));
            }

            CryptographicOperations.ZeroMemory(h0);
            CryptographicOperations.ZeroMemory(h0Ext);
            CryptographicOperations.ZeroMemory(blockBytes);

            // Fill memory across passes and sync-point slices
            ulong[] memRef = memory;
            for (int pass = 0; pass < iterations; pass++)
            {
                for (int slice = 0; slice < SyncPoints; slice++)
                {
                    if (parallelism == 1)
                    {
                        FillSegment(memRef, variant, pass, 0, slice, memoryBlocks, iterations, parallelism, laneLength, segmentLength);
                    }
                    else
                    {
                        int pPass = pass;
                        int pSlice = slice;
                        Parallel.For(0, parallelism, lane =>
                            FillSegment(memRef, variant, pPass, lane, pSlice, memoryBlocks, iterations, parallelism, laneLength, segmentLength));
                    }
                }
            }

            // Final block C = XOR of last block in each lane
            Span<ulong> finalBlock = stackalloc ulong[QWordsInBlock];
            finalBlock.Clear();
            for (int lane = 0; lane < parallelism; lane++)
            {
                var last = memory.AsSpan(((lane + 1) * laneLength - 1) * QWordsInBlock, QWordsInBlock);
                for (int i = 0; i < QWordsInBlock; i++)
                    finalBlock[i] ^= last[i];
            }

            WriteBlockLittleEndian(finalBlock, finalBlockBytes);
            finalBlock.Clear();

            byte[] tag = new byte[tagLength];
            Blake2bLong(finalBlockBytes, tag);
            return tag;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(h0);
            CryptographicOperations.ZeroMemory(h0Ext);
            CryptographicOperations.ZeroMemory(blockBytes);
            CryptographicOperations.ZeroMemory(finalBlockBytes);
            if (memory is not null)
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(memory.AsSpan()));
        }
    }

    private static void ComputeInitialHash(
        Argon2Variant variant,
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> secret,
        ReadOnlySpan<byte> associatedData,
        uint parallelism,
        uint tagLength,
        uint memorySizeKiB,
        uint iterations,
        Span<byte> output64)
    {
        var b2 = new Blake2bState(64);
        b2.UpdateUInt32LE(parallelism);
        b2.UpdateUInt32LE(tagLength);
        b2.UpdateUInt32LE(memorySizeKiB);
        b2.UpdateUInt32LE(iterations);
        b2.UpdateUInt32LE(Version);
        b2.UpdateUInt32LE((uint)variant);

        b2.UpdateUInt32LE((uint)password.Length);
        b2.Update(password);
        b2.UpdateUInt32LE((uint)salt.Length);
        b2.Update(salt);
        b2.UpdateUInt32LE((uint)secret.Length);
        b2.Update(secret);
        b2.UpdateUInt32LE((uint)associatedData.Length);
        b2.Update(associatedData);

        b2.Final(output64);
    }

    /// <summary>RFC 9106 Section 3.2 variable-length hash H'.</summary>
    private static void Blake2bLong(ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lenBytes, (uint)output.Length);

        if (output.Length <= 64)
        {
            var b2 = new Blake2bState(output.Length);
            b2.Update(lenBytes);
            b2.Update(input);
            b2.Final(output);
            return;
        }

        Span<byte> outBuffer = stackalloc byte[64];
        Span<byte> inBuffer = stackalloc byte[64];

        var first = new Blake2bState(64);
        first.Update(lenBytes);
        first.Update(input);
        first.Final(outBuffer);

        outBuffer[..32].CopyTo(output);
        int written = 32;
        int remaining = output.Length - 32;

        while (remaining > 64)
        {
            outBuffer.CopyTo(inBuffer);
            var mid = new Blake2bState(64);
            mid.Update(inBuffer);
            mid.Final(outBuffer);

            outBuffer[..32].CopyTo(output.Slice(written, 32));
            written += 32;
            remaining -= 32;
        }

        var last = new Blake2bState(remaining);
        last.Update(outBuffer);
        last.Final(output.Slice(written, remaining));

        outBuffer.Clear();
        inBuffer.Clear();
    }

    internal static void Blake2bHash(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var b2 = new Blake2bState(output.Length);
        b2.Update(input);
        b2.Final(output);
    }

    private static void FillSegment(
        ulong[] memory,
        Argon2Variant variant,
        int pass,
        int lane,
        int slice,
        int memoryBlocks,
        int iterations,
        int parallelism,
        int laneLength,
        int segmentLength)
    {
        bool dataIndependent = variant == Argon2Variant.Argon2i
                               || (variant == Argon2Variant.Argon2id && pass == 0 && slice < SyncPoints / 2);

        Span<ulong> zeroBlock = stackalloc ulong[QWordsInBlock];
        Span<ulong> inputBlock = stackalloc ulong[QWordsInBlock];
        Span<ulong> addressBlock = stackalloc ulong[QWordsInBlock];

        if (dataIndependent)
        {
            zeroBlock.Clear();
            inputBlock.Clear();
            addressBlock.Clear();
            inputBlock[0] = (ulong)pass;
            inputBlock[1] = (ulong)lane;
            inputBlock[2] = (ulong)slice;
            inputBlock[3] = (ulong)memoryBlocks;
            inputBlock[4] = (ulong)iterations;
            inputBlock[5] = (ulong)variant;
        }

        int startingIndex = 0;
        if (pass == 0 && slice == 0)
        {
            startingIndex = 2;
            if (dataIndependent)
                NextAddresses(addressBlock, inputBlock, zeroBlock);
        }

        int laneBase = lane * laneLength;
        bool withXor = pass > 0;

        for (int index = startingIndex; index < segmentLength; index++)
        {
            int currCol = slice * segmentLength + index;
            int prevCol = currCol == 0 ? laneLength - 1 : currCol - 1;

            int currOffset = (laneBase + currCol) * QWordsInBlock;
            int prevOffset = (laneBase + prevCol) * QWordsInBlock;

            ulong pseudoRand;
            if (dataIndependent)
            {
                int addrIdx = index % AddressesInBlock;
                if (addrIdx == 0)
                    NextAddresses(addressBlock, inputBlock, zeroBlock);
                pseudoRand = addressBlock[addrIdx];
            }
            else
            {
                pseudoRand = memory[prevOffset];
            }

            uint j1 = (uint)(pseudoRand & 0xFFFF_FFFFUL);
            uint j2 = (uint)(pseudoRand >> 32);

            int refLane = (pass == 0 && slice == 0) ? lane : (int)(j2 % (uint)parallelism);
            bool sameLane = refLane == lane;

            uint refIndex = IndexAlpha(pass, slice, index, j1, sameLane, laneLength, segmentLength);
            int refOffset = (refLane * laneLength + (int)refIndex) * QWordsInBlock;

            FillBlock(
                memory.AsSpan(prevOffset, QWordsInBlock),
                memory.AsSpan(refOffset, QWordsInBlock),
                memory.AsSpan(currOffset, QWordsInBlock),
                withXor);
        }

        if (dataIndependent)
        {
            inputBlock.Clear();
            addressBlock.Clear();
        }
    }

    private static void NextAddresses(Span<ulong> addressBlock, Span<ulong> inputBlock, ReadOnlySpan<ulong> zeroBlock)
    {
        inputBlock[6]++;
        FillBlock(zeroBlock, inputBlock, addressBlock, withXor: false);
        FillBlock(zeroBlock, addressBlock, addressBlock, withXor: false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint IndexAlpha(int pass, int slice, int index, uint pseudoRand, bool sameLane, int laneLength, int segmentLength)
    {
        uint referenceAreaSize;
        if (pass == 0)
        {
            if (slice == 0)
                referenceAreaSize = (uint)(index - 1);
            else if (sameLane)
                referenceAreaSize = (uint)(slice * segmentLength + index - 1);
            else
                referenceAreaSize = (uint)(slice * segmentLength + (index == 0 ? -1 : 0));
        }
        else
        {
            if (sameLane)
                referenceAreaSize = (uint)(laneLength - segmentLength + index - 1);
            else
                referenceAreaSize = (uint)(laneLength - segmentLength + (index == 0 ? -1 : 0));
        }

        ulong x = ((ulong)pseudoRand * pseudoRand) >> 32;
        ulong y = (referenceAreaSize * x) >> 32;
        uint relativePosition = referenceAreaSize - 1 - (uint)y;

        uint startPosition = (pass != 0 && slice != SyncPoints - 1) ? (uint)((slice + 1) * segmentLength) : 0;
        return (startPosition + relativePosition) % (uint)laneLength;
    }

    private static void FillBlock(ReadOnlySpan<ulong> prev, ReadOnlySpan<ulong> refBlock, Span<ulong> next, bool withXor)
    {
        Span<ulong> r = stackalloc ulong[QWordsInBlock];
        Span<ulong> z = stackalloc ulong[QWordsInBlock];

        for (int i = 0; i < QWordsInBlock; i++)
        {
            ulong v = prev[i] ^ refBlock[i];
            r[i] = v;
            z[i] = v;
        }

        // Row-wise permutation P on 8 rows of 16 64-bit words
        for (int i = 0; i < 8; i++)
        {
            int o = i * 16;
            PermuteP(
                ref z[o + 0], ref z[o + 1], ref z[o + 2], ref z[o + 3],
                ref z[o + 4], ref z[o + 5], ref z[o + 6], ref z[o + 7],
                ref z[o + 8], ref z[o + 9], ref z[o + 10], ref z[o + 11],
                ref z[o + 12], ref z[o + 13], ref z[o + 14], ref z[o + 15]);
        }

        // Column-wise permutation P on 8 columns of 16 64-bit words (paired 128-bit registers)
        for (int i = 0; i < 8; i++)
        {
            int o = i * 2;
            PermuteP(
                ref z[o + 0], ref z[o + 1], ref z[o + 16], ref z[o + 17],
                ref z[o + 32], ref z[o + 33], ref z[o + 48], ref z[o + 49],
                ref z[o + 64], ref z[o + 65], ref z[o + 80], ref z[o + 81],
                ref z[o + 96], ref z[o + 97], ref z[o + 112], ref z[o + 113]);
        }

        if (withXor)
        {
            for (int i = 0; i < QWordsInBlock; i++)
                next[i] ^= r[i] ^ z[i];
        }
        else
        {
            for (int i = 0; i < QWordsInBlock; i++)
                next[i] = r[i] ^ z[i];
        }

        r.Clear();
        z.Clear();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PermuteP(
        ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3,
        ref ulong v4, ref ulong v5, ref ulong v6, ref ulong v7,
        ref ulong v8, ref ulong v9, ref ulong v10, ref ulong v11,
        ref ulong v12, ref ulong v13, ref ulong v14, ref ulong v15)
    {
        Gb(ref v0, ref v4, ref v8, ref v12);
        Gb(ref v1, ref v5, ref v9, ref v13);
        Gb(ref v2, ref v6, ref v10, ref v14);
        Gb(ref v3, ref v7, ref v11, ref v15);
        Gb(ref v0, ref v5, ref v10, ref v15);
        Gb(ref v1, ref v6, ref v11, ref v12);
        Gb(ref v2, ref v7, ref v8, ref v13);
        Gb(ref v3, ref v4, ref v9, ref v14);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Gb(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
    {
        a = a + b + 2UL * (uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 32);
        c = c + d + 2UL * (uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 24);
        a = a + b + 2UL * (uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 16);
        c = c + d + 2UL * (uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 63);
    }

    private static void ReadBlockLittleEndian(ReadOnlySpan<byte> src, Span<ulong> dst)
    {
        for (int i = 0; i < QWordsInBlock; i++)
            dst[i] = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(i * 8, 8));
    }

    private static void WriteBlockLittleEndian(ReadOnlySpan<ulong> src, Span<byte> dst)
    {
        for (int i = 0; i < QWordsInBlock; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(i * 8, 8), src[i]);
    }

    /// <summary>Minimal unkeyed RFC 7693 BLAKE2b state.</summary>
    private struct Blake2bState
    {
        private static readonly ulong[] Iv =
        [
            0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL, 0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
            0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL, 0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL
        ];

        private static readonly byte[] Sigma =
        [
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
            11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
            7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
            9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
            2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
            12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
            13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
            6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
            10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0
        ];

        private ulong _h0, _h1, _h2, _h3, _h4, _h5, _h6, _h7;
        private ulong _t0, _t1;
        private readonly int _outLen;
        private int _bufLen;
        private readonly byte[] _buf;

        public Blake2bState(int outLen)
        {
            if (outLen < 1 || outLen > 64)
                throw new ArgumentOutOfRangeException(nameof(outLen));
            _outLen = outLen;
            _buf = new byte[128];
            _bufLen = 0;
            _t0 = 0;
            _t1 = 0;
            _h0 = Iv[0] ^ (0x0101_0000UL | (uint)outLen);
            _h1 = Iv[1];
            _h2 = Iv[2];
            _h3 = Iv[3];
            _h4 = Iv[4];
            _h5 = Iv[5];
            _h6 = Iv[6];
            _h7 = Iv[7];
        }

        public void UpdateUInt32LE(uint value)
        {
            Span<byte> tmp = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(tmp, value);
            Update(tmp);
        }

        public void Update(ReadOnlySpan<byte> data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                if (_bufLen == 128)
                {
                    IncrementCounter(128);
                    Compress(_buf, isLast: false);
                    _bufLen = 0;
                }

                int take = Math.Min(128 - _bufLen, data.Length - offset);
                data.Slice(offset, take).CopyTo(_buf.AsSpan(_bufLen, take));
                _bufLen += take;
                offset += take;
            }
        }

        public void Final(Span<byte> output)
        {
            if (output.Length != _outLen)
                throw new ArgumentException("Output span length must match configured BLAKE2b digest size.", nameof(output));

            IncrementCounter((ulong)_bufLen);
            _buf.AsSpan(_bufLen, 128 - _bufLen).Clear();
            Compress(_buf, isLast: true);

            Span<byte> raw = stackalloc byte[64];
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(0, 8), _h0);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(8, 8), _h1);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(16, 8), _h2);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(24, 8), _h3);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(32, 8), _h4);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(40, 8), _h5);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(48, 8), _h6);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.Slice(56, 8), _h7);
            raw[.._outLen].CopyTo(output);

            raw.Clear();
            CryptographicOperations.ZeroMemory(_buf);
            _h0 = _h1 = _h2 = _h3 = _h4 = _h5 = _h6 = _h7 = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void IncrementCounter(ulong inc)
        {
            _t0 += inc;
            if (_t0 < inc) _t1++;
        }

        private void Compress(ReadOnlySpan<byte> block, bool isLast)
        {
            Span<ulong> m = stackalloc ulong[16];
            for (int i = 0; i < 16; i++)
                m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(i * 8, 8));

            ulong v0 = _h0, v1 = _h1, v2 = _h2, v3 = _h3;
            ulong v4 = _h4, v5 = _h5, v6 = _h6, v7 = _h7;
            ulong v8 = Iv[0], v9 = Iv[1], v10 = Iv[2], v11 = Iv[3];
            ulong v12 = Iv[4] ^ _t0;
            ulong v13 = Iv[5] ^ _t1;
            ulong v14 = isLast ? ~Iv[6] : Iv[6];
            ulong v15 = Iv[7];

            for (int r = 0; r < 12; r++)
            {
                int s = (r % 10) * 16;
                G(ref v0, ref v4, ref v8, ref v12, m[Sigma[s + 0]], m[Sigma[s + 1]]);
                G(ref v1, ref v5, ref v9, ref v13, m[Sigma[s + 2]], m[Sigma[s + 3]]);
                G(ref v2, ref v6, ref v10, ref v14, m[Sigma[s + 4]], m[Sigma[s + 5]]);
                G(ref v3, ref v7, ref v11, ref v15, m[Sigma[s + 6]], m[Sigma[s + 7]]);
                G(ref v0, ref v5, ref v10, ref v15, m[Sigma[s + 8]], m[Sigma[s + 9]]);
                G(ref v1, ref v6, ref v11, ref v12, m[Sigma[s + 10]], m[Sigma[s + 11]]);
                G(ref v2, ref v7, ref v8, ref v13, m[Sigma[s + 12]], m[Sigma[s + 13]]);
                G(ref v3, ref v4, ref v9, ref v14, m[Sigma[s + 14]], m[Sigma[s + 15]]);
            }

            _h0 ^= v0 ^ v8;
            _h1 ^= v1 ^ v9;
            _h2 ^= v2 ^ v10;
            _h3 ^= v3 ^ v11;
            _h4 ^= v4 ^ v12;
            _h5 ^= v5 ^ v13;
            _h6 ^= v6 ^ v14;
            _h7 ^= v7 ^ v15;
            m.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void G(ref ulong a, ref ulong b, ref ulong c, ref ulong d, ulong x, ulong y)
        {
            a = a + b + x;
            d = BitOperations.RotateRight(d ^ a, 32);
            c = c + d;
            b = BitOperations.RotateRight(b ^ c, 24);
            a = a + b + y;
            d = BitOperations.RotateRight(d ^ a, 16);
            c = c + d;
            b = BitOperations.RotateRight(b ^ c, 63);
        }
    }
}
