using System.Drawing.Imaging;

namespace FtcSwitcher.True3D;

/// <summary>
/// Pure zero-NuGet Animated GIF89a Encoder (6-6-6 Web-Safe+Grayscale 256-color palette + fast LZW + Netscape 2.0 Loop).
/// The caller can stream frames directly from the GPU readback without keeping the entire film in memory.
/// </summary>
internal static class AnimatedGifExporter
{
    public static void SaveAnimatedGif(IReadOnlyList<Bitmap> frames, string outputPath, int frameDelayCs = 5)
    {
        if (frames.Count == 0) throw new ArgumentException("至少需要 1 帧图像。", nameof(frames));
        int w = frames[0].Width;
        int h = frames[0].Height;
        WriteFrames(frames,w,h,outputPath,frameDelayCs);
    }

    internal static void WriteFrames(IEnumerable<Bitmap> frames,int w,int h,string outputPath,int frameDelayCs)
    {
        var palette = Build256Palette();

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);

        // GIF89a Header
        bw.Write("GIF89a"u8);
        bw.Write((ushort)w);
        bw.Write((ushort)h);
        bw.Write((byte)0xF7); // Global Color Table = 256 colors (2^(7+1)), 8-bit color res
        bw.Write((byte)0);    // Background color index
        bw.Write((byte)0);    // Pixel aspect ratio
        bw.Write(palette);

        // Netscape 2.0 Infinite Loop Application Extension
        bw.Write((byte)0x21);
        bw.Write((byte)0xFF);
        bw.Write((byte)11);
        bw.Write("NETSCAPE2.0"u8);
        bw.Write((byte)3);
        bw.Write((byte)1);
        bw.Write((ushort)0); // 0 = loop forever
        bw.Write((byte)0);

        var indices = new byte[w * h];
        ushort delay = (ushort)Math.Clamp(frameDelayCs, 2, 100);

        foreach (var bmp in frames)
        {
            QuantizeFrameTo256(bmp, w, h, indices);

            // Graphic Control Extension
            bw.Write((byte)0x21);
            bw.Write((byte)0xF9);
            bw.Write((byte)4);
            bw.Write((byte)0x04); // dispose = do not dispose
            bw.Write(delay);
            bw.Write((byte)0);
            bw.Write((byte)0);

            // Image Descriptor
            bw.Write((byte)0x2C);
            bw.Write((ushort)0);
            bw.Write((ushort)0);
            bw.Write((ushort)w);
            bw.Write((ushort)h);
            bw.Write((byte)0); // use global color table

            // LZW-encoded pixel indices (minCodeSize = 8)
            WriteLzwCompressed(bw, indices, 8);
        }

        // GIF Trailer
        bw.Write((byte)0x3B);
    }

    // 216 uniform 6x6x6 RGB cube + 40 fine grayscale ramp = 256 rich anime colors with O(1) quantization!
    private static byte[] Build256Palette()
    {
        var pal = new byte[256 * 3];
        int p = 0;
        for (int r = 0; r < 6; r++)
        {
            for (int g = 0; g < 6; g++)
            {
                for (int b = 0; b < 6; b++)
                {
                    pal[p++] = (byte)(r * 51);
                    pal[p++] = (byte)(g * 51);
                    pal[p++] = (byte)(b * 51);
                }
            }
        }
        for (int i = 0; i < 40; i++)
        {
            byte v = (byte)Math.Clamp((i * 255) / 39, 0, 255);
            pal[p++] = v;
            pal[p++] = v;
            pal[p++] = v;
        }
        return pal;
    }

    private static unsafe void QuantizeFrameTo256(Bitmap src, int w, int h, byte[] dstIndices)
    {
        Bitmap? resized = null;
        Bitmap target = src;
        if (src.Width != w || src.Height != h || src.PixelFormat != PixelFormat.Format32bppArgb)
        {
            resized = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(resized);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(src, 0, 0, w, h);
            target = resized;
        }
        try
        {
            var bd = target.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* basePtr = (byte*)bd.Scan0;
                for (int y = 0; y < h; y++)
                {
                    byte* row = basePtr + y * bd.Stride;
                    int dstRow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int b = row[x * 4];
                        int g = row[x * 4 + 1];
                        int r = row[x * 4 + 2];
                        int maxC = Math.Max(r, Math.Max(g, b));
                        int minC = Math.Min(r, Math.Min(g, b));
                        if (maxC - minC <= 10)
                        {
                            int grayIdx = ((r + g + b) * 39) / (3 * 255);
                            dstIndices[dstRow + x] = (byte)(216 + Math.Clamp(grayIdx, 0, 39));
                        }
                        else
                        {
                            // Screen-space ordered dither preserves the fine dawn gradient without temporal noise.
                            int bias=(int)(246*((x*.754877666+y*.569840296)%1))+4;
                            int ri = (r * 5 + bias) / 255;
                            int gi = (g * 5 + bias) / 255;
                            int bi = (b * 5 + bias) / 255;
                            dstIndices[dstRow + x] = (byte)(ri * 36 + gi * 6 + bi);
                        }
                    }
                }
            }
            finally { target.UnlockBits(bd); }
        }
        finally { resized?.Dispose(); }
    }

    private static void WriteLzwCompressed(BinaryWriter bw, byte[] data, int minCodeSize)
    {
        bw.Write((byte)minCodeSize);
        int clearCode = 1 << minCodeSize;
        int eoiCode = clearCode + 1;
        int nextCode = eoiCode + 1;
        int codeSize = minCodeSize + 1;
        const int maxDict = 4096;

        // Open-addressing hash table for blazing-fast O(1) LZW compression (zero GC per frame!)
        var keys = new int[8192];
        var vals = new short[8192];
        Array.Fill(keys, -1);

        var subBlock = new byte[255];
        int subLen = 0;
        int bitBuf = 0;
        int bitCnt = 0;

        void FlushSub()
        {
            if (subLen > 0)
            {
                bw.Write((byte)subLen);
                bw.Write(subBlock, 0, subLen);
                subLen = 0;
            }
        }

        void EmitCode(int code)
        {
            bitBuf |= code << bitCnt;
            bitCnt += codeSize;
            while (bitCnt >= 8)
            {
                subBlock[subLen++] = (byte)(bitBuf & 0xFF);
                if (subLen == 255) FlushSub();
                bitBuf >>= 8;
                bitCnt -= 8;
            }
        }

        EmitCode(clearCode);
        if (data.Length > 0)
        {
            int prefix = data[0];
            for (int i = 1; i < data.Length; i++)
            {
                int k = data[i];
                int key = (prefix << 8) | k;
                int slot = ((key * 2654435761u) >> 19) is var h ? (int)(h & 8191) : 0;
                int found = -1;
                while (keys[slot] != -1)
                {
                    if (keys[slot] == key) { found = vals[slot]; break; }
                    slot = (slot + 1) & 8191;
                }
                if (found >= 0)
                {
                    prefix = found;
                }
                else
                {
                    EmitCode(prefix);
                    if (nextCode < maxDict)
                    {
                        keys[slot] = key;
                        vals[slot] = (short)nextCode++;
                        if (nextCode > (1 << codeSize) && codeSize < 12) codeSize++;
                    }
                    else
                    {
                        EmitCode(clearCode);
                        Array.Fill(keys, -1);
                        nextCode = eoiCode + 1;
                        codeSize = minCodeSize + 1;
                    }
                    prefix = k;
                }
            }
            EmitCode(prefix);
        }

        EmitCode(eoiCode);
        if (bitCnt > 0)
        {
            subBlock[subLen++] = (byte)(bitBuf & 0xFF);
            if (subLen == 255) FlushSub();
        }
        FlushSub();
        bw.Write((byte)0); // Block terminator
    }
}
