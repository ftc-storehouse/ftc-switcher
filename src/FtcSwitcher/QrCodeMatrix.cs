using System.Drawing.Drawing2D;
using System.Text;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency ISO/IEC 18004 QR Code encoder (Byte mode, Versions 1..10, ECC M with L fallback)
/// for rendering scannable pairing QR codes directly in WinForms without external NuGet packages.
/// </summary>
internal sealed class QrCodeMatrix
{
    private readonly record struct VersionSpec(int Version, int DataCodewords, int EccPerBlock, int G1Blocks, int G1Data, int G2Blocks, int G2Data);

    private static readonly VersionSpec[] SpecsM =
    [
        new(1, 16, 10, 1, 16, 0, 0),
        new(2, 28, 16, 1, 28, 0, 0),
        new(3, 44, 26, 1, 44, 0, 0),
        new(4, 64, 18, 2, 32, 0, 0),
        new(5, 86, 24, 2, 43, 0, 0),
        new(6, 108, 16, 4, 27, 0, 0),
        new(7, 124, 18, 4, 31, 0, 0),
        new(8, 154, 22, 2, 38, 2, 39),
        new(9, 182, 22, 3, 36, 2, 37),
        new(10, 216, 26, 4, 43, 1, 44)
    ];

    private static readonly VersionSpec[] SpecsL =
    [
        new(1, 19, 7, 1, 19, 0, 0),
        new(2, 34, 10, 1, 34, 0, 0),
        new(3, 55, 15, 1, 55, 0, 0),
        new(4, 80, 20, 1, 80, 0, 0),
        new(5, 108, 26, 1, 108, 0, 0),
        new(6, 136, 18, 2, 68, 0, 0),
        new(7, 156, 20, 2, 78, 0, 0),
        new(8, 194, 24, 2, 97, 0, 0),
        new(9, 232, 30, 2, 116, 0, 0),
        new(10, 274, 18, 2, 68, 2, 69)
    ];

    private static readonly int[][] AlignmentCoords =
    [
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
        [6, 22, 38],
        [6, 24, 42],
        [6, 26, 46],
        [6, 28, 50]
    ];

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeMatrix()
    {
        int x = 1;
        for (var i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0) x ^= 0x11D;
        }
        for (var i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
    }

    private readonly bool[,] _modules;

    private QrCodeMatrix(int version, bool[,] modules)
    {
        Version = version;
        Size = modules.GetLength(0);
        _modules = modules;
    }

    public int Version { get; }
    public int Size { get; }
    public bool this[int row, int col] => _modules[row, col];

    public static QrCodeMatrix Encode(string text)
    {
        var payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
        var (spec, ecFormatBits) = SelectSpec(payload.Length);
        var dataCodewords = BuildDataCodewords(payload, spec);
        var finalBytes = InterleaveBlocks(dataCodewords, spec);

        var size = spec.Version * 4 + 17;
        var baseModules = new bool[size, size];
        var isFunction = new bool[size, size];
        DrawFunctionPatterns(baseModules, isFunction, spec.Version);
        PlaceDataBits(baseModules, isFunction, finalBytes);

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        bool[,]? bestGrid = null;

        for (var mask = 0; mask < 8; mask++)
        {
            var cand = (bool[,])baseModules.Clone();
            ApplyMask(cand, isFunction, mask);
            DrawFormatBits(cand, ecFormatBits, mask);
            var pen = ComputePenalty(cand);
            if (pen < bestPenalty)
            {
                bestPenalty = pen;
                bestMask = mask;
                bestGrid = cand;
            }
        }

        if (bestGrid is null)
        {
            bestGrid = baseModules;
            DrawFormatBits(bestGrid, ecFormatBits, bestMask);
        }

        return new QrCodeMatrix(spec.Version, bestGrid);
    }

    public Bitmap RenderBitmap(int targetPixelSize, Color? darkColor = null, Color? lightColor = null, int quietZoneModules = 4)
    {
        var totalModules = Size + quietZoneModules * 2;
        var scale = Math.Max(2, targetPixelSize / totalModules);
        var imgSize = totalModules * scale;
        var bmp = new Bitmap(imgSize, imgSize);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.SmoothingMode = SmoothingMode.None;
        g.Clear(lightColor ?? Color.White);
        using var darkBrush = new SolidBrush(darkColor ?? Color.FromArgb(15, 23, 42));
        for (var r = 0; r < Size; r++)
        {
            for (var c = 0; c < Size; c++)
            {
                if (_modules[r, c])
                    g.FillRectangle(darkBrush, (c + quietZoneModules) * scale, (r + quietZoneModules) * scale, scale, scale);
            }
        }
        return bmp;
    }

    private static (VersionSpec Spec, int EcFormatBits) SelectSpec(int byteLen)
    {
        foreach (var s in SpecsM)
        {
            var maxBytes = s.Version <= 9 ? s.DataCodewords - 2 : s.DataCodewords - 3;
            if (byteLen <= maxBytes) return (s, 0b00); // Level M
        }
        foreach (var s in SpecsL)
        {
            var maxBytes = s.Version <= 9 ? s.DataCodewords - 2 : s.DataCodewords - 3;
            if (byteLen <= maxBytes) return (s, 0b01); // Level L
        }
        throw new ArgumentException($"二维码内容过长（{byteLen} 字节，最大支持 271 字节）。");
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        var bits = new List<bool>(spec.DataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, spec.Version <= 9 ? 8 : 16);
        foreach (var b in payload) AppendBits(bits, b, 8);

        var capacityBits = spec.DataCodewords * 8;
        var termBits = Math.Min(4, capacityBits - bits.Count);
        for (var i = 0; i < termBits; i++) bits.Add(false);
        while (bits.Count % 8 != 0) bits.Add(false);

        var result = new byte[spec.DataCodewords];
        var written = bits.Count / 8;
        for (var i = 0; i < written; i++)
        {
            int val = 0;
            for (var b = 0; b < 8; b++) val = (val << 1) | (bits[i * 8 + b] ? 1 : 0);
            result[i] = (byte)val;
        }

        byte[] pads = [0xEC, 0x11];
        for (var i = written; i < result.Length; i++) result[i] = pads[(i - written) & 1];
        return result;
    }

    private static void AppendBits(List<bool> bits, int value, int count)
    {
        for (var i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
    }

    private static byte[] InterleaveBlocks(byte[] data, VersionSpec spec)
    {
        var totalBlocks = spec.G1Blocks + spec.G2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var eccBlocks = new byte[totalBlocks][];
        var gen = BuildRsGenerator(spec.EccPerBlock);

        int offset = 0;
        for (var i = 0; i < totalBlocks; i++)
        {
            var len = i < spec.G1Blocks ? spec.G1Data : spec.G2Data;
            var block = new byte[len];
            Buffer.BlockCopy(data, offset, block, 0, len);
            offset += len;
            dataBlocks[i] = block;
            eccBlocks[i] = ComputeRsRemainder(block, gen);
        }

        var maxDataLen = Math.Max(spec.G1Data, spec.G2Data);
        var output = new List<byte>(spec.DataCodewords + totalBlocks * spec.EccPerBlock);
        for (var col = 0; col < maxDataLen; col++)
            for (var b = 0; b < totalBlocks; b++)
                if (col < dataBlocks[b].Length) output.Add(dataBlocks[b][col]);

        for (var col = 0; col < spec.EccPerBlock; col++)
            for (var b = 0; b < totalBlocks; b++)
                output.Add(eccBlocks[b][col]);

        return output.ToArray();
    }

    private static byte GfMul(byte a, byte b) => (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static byte[] BuildRsGenerator(int degree)
    {
        var poly = new byte[degree];
        poly[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                poly[j] = GfMul(poly[j], root);
                if (j + 1 < degree) poly[j] ^= poly[j + 1];
            }
            root = GfMul(root, 0x02);
        }
        return poly;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] gen)
    {
        var rem = new byte[gen.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (var i = 0; i < gen.Length; i++) rem[i] ^= GfMul(gen[i], factor);
        }
        return rem;
    }

    private static void DrawFunctionPatterns(bool[,] m, bool[,] fn, int version)
    {
        var size = m.GetLength(0);
        void SetFn(int r, int c, bool dark)
        {
            if (r >= 0 && r < size && c >= 0 && c < size) { m[r, c] = dark; fn[r, c] = true; }
        }

        // Finder patterns + separators
        void DrawFinder(int top, int left)
        {
            for (var dr = -1; dr <= 7; dr++)
            {
                for (var dc = -1; dc <= 7; dc++)
                {
                    var dist = Math.Max(Math.Abs(dr - 3), Math.Abs(dc - 3));
                    SetFn(top + dr, left + dc, dist is 0 or 1 or 3);
                }
            }
        }
        DrawFinder(0, 0);
        DrawFinder(0, size - 7);
        DrawFinder(size - 7, 0);

        // Timing patterns
        for (var i = 8; i < size - 8; i++)
        {
            SetFn(6, i, (i & 1) == 0);
            SetFn(i, 6, (i & 1) == 0);
        }

        // Alignment patterns
        var coords = AlignmentCoords[version - 1];
        for (var i = 0; i < coords.Length; i++)
        {
            for (var j = 0; j < coords.Length; j++)
            {
                var r = coords[i];
                var c = coords[j];
                if ((i == 0 && j == 0) || (i == 0 && j == coords.Length - 1) || (i == coords.Length - 1 && j == 0))
                    continue;
                for (var dr = -2; dr <= 2; dr++)
                    for (var dc = -2; dc <= 2; dc++)
                        SetFn(r + dr, c + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
            }
        }

        // Reserve format info areas + dark module
        for (var i = 0; i <= 8; i++) { SetFn(8, i, false); SetFn(i, 8, false); }
        for (var i = size - 8; i < size; i++) { SetFn(8, i, false); SetFn(i, 8, false); }
        SetFn(size - 8, 8, true);

        // Version info (V >= 7)
        if (version >= 7)
        {
            int rem = version << 12;
            for (var i = 17; i >= 12; i--)
                if (((rem >> i) & 1) != 0) rem ^= 0x1F25 << (i - 12);
            int verBits = (version << 12) | rem;
            for (var i = 0; i < 18; i++)
            {
                var dark = ((verBits >> i) & 1) != 0;
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFn(a, b, dark);
                SetFn(b, a, dark);
            }
        }
    }

    private static void PlaceDataBits(bool[,] m, bool[,] fn, byte[] bytes)
    {
        var size = m.GetLength(0);
        int bitIdx = 0;
        int totalBits = bytes.Length * 8;
        bool upward = true;

        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var step = 0; step < size; step++)
            {
                int row = upward ? size - 1 - step : step;
                for (var j = 0; j < 2; j++)
                {
                    int col = right - j;
                    if (fn[row, col]) continue;
                    bool dark = false;
                    if (bitIdx < totalBits)
                        dark = ((bytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                    m[row, col] = dark;
                    bitIdx++;
                }
            }
            upward = !upward;
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] fn, int mask)
    {
        var size = m.GetLength(0);
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c < size; c++)
            {
                if (fn[r, c]) continue;
                bool invert = mask switch
                {
                    0 => ((r + c) & 1) == 0,
                    1 => (r & 1) == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => (((r / 2) + (c / 3)) & 1) == 0,
                    5 => ((r * c) % 2) + ((r * c) % 3) == 0,
                    6 => ((((r * c) % 2) + ((r * c) % 3)) & 1) == 0,
                    _ => ((((r + c) % 2) + ((r * c) % 3)) & 1) == 0
                };
                if (invert) m[r, c] = !m[r, c];
            }
        }
    }

    private static void DrawFormatBits(bool[,] m, int ecFormatBits, int mask)
    {
        var size = m.GetLength(0);
        int data = (ecFormatBits << 3) | mask;
        int rem = data << 10;
        for (var i = 14; i >= 10; i--)
            if (((rem >> i) & 1) != 0) rem ^= 0x537 << (i - 10);
        int fmt = ((data << 10) | rem) ^ 0x5412;

        bool Bit(int idx) => ((fmt >> idx) & 1) != 0;

        int[] tlCols = [0, 1, 2, 3, 4, 5, 7, 8];
        for (var i = 0; i < 8; i++) m[8, tlCols[i]] = Bit(14 - i);
        int[] tlRows = [7, 5, 4, 3, 2, 1, 0];
        for (var i = 0; i < 7; i++) m[tlRows[i], 8] = Bit(6 - i);

        for (var i = 0; i < 7; i++) m[size - 1 - i, 8] = Bit(14 - i);
        m[size - 8, 8] = true;
        for (var i = 0; i < 8; i++) m[8, size - 8 + i] = Bit(7 - i);
    }

    private static int ComputePenalty(bool[,] m)
    {
        var size = m.GetLength(0);
        int penalty = 0;

        // Rule 1: runs of 5+ identical modules
        for (var r = 0; r < size; r++)
        {
            int runRow = 1, runCol = 1;
            for (var c = 1; c < size; c++)
            {
                if (m[r, c] == m[r, c - 1]) runRow++;
                else { if (runRow >= 5) penalty += 3 + (runRow - 5); runRow = 1; }
                if (m[c, r] == m[c - 1, r]) runCol++;
                else { if (runCol >= 5) penalty += 3 + (runCol - 5); runCol = 1; }
            }
            if (runRow >= 5) penalty += 3 + (runRow - 5);
            if (runCol >= 5) penalty += 3 + (runCol - 5);
        }

        // Rule 2: 2x2 blocks
        for (var r = 0; r < size - 1; r++)
            for (var c = 0; c < size - 1; c++)
                if (m[r, c] == m[r, c + 1] && m[r, c] == m[r + 1, c] && m[r, c] == m[r + 1, c + 1])
                    penalty += 3;

        // Rule 4: dark ratio balance
        int dark = 0;
        for (var r = 0; r < size; r++)
            for (var c = 0; c < size; c++)
                if (m[r, c]) dark++;
        int k = Math.Abs(dark * 20 - size * size * 10) / (size * size);
        penalty += k * 10;

        return penalty;
    }
}
