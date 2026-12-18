using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher.True3D;

internal enum Gpu3DMsgKind : byte
{
    SetRecipe = 1,
    UpdateState = 2,
    SetBounds = 3,
    RequestSnapshot = 4,
    Quit = 5,
    Ready = 100,
    SnapshotResult = 101
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Gpu3DStatePacket
{
    public float YawDeg;
    public float PitchDeg;
    public float Zoom;
    public float TargetY;
    public float SwayX;
    public float SwayZ;
    public float WingFlap;
    public float HoverBounce;
    public float QuotaRatio;
    public float EnergyPulse;
    public float BlinkT;
    public float GazeX;
    public float GazeY;
    public float SmileDelta;
    public uint BgArgb;      // 0 = transparent (DirectComposition alpha), >0 = opaque studio backdrop
    public uint Flags;       // bit0=IsAiThinking, bit1=AutoSpin, bit2=Visible, bit3=ActiveMotion
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Gpu3DBoundsPacket
{
    public int X;
    public int Y;
    public int Width;
    public int Height;
    public long OwnerHwnd;
    public int Flags;        // bit0=Visible, bit1=TopMost
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Gpu3DSnapshotReqPacket
{
    public int RequestId;
    public int Width;
    public int Height;
    public float YawDeg;
    public float PitchDeg;
    public float Zoom;
    public float TargetY;
    public float QuotaRatio;
    public float SmileDelta;
    public uint BgArgb;
    public int FaceAtlasSize;
}

internal static class Gpu3DIpcProtocol
{
    public const int MaxPayloadBytes = 32 * 1024 * 1024; // 32 MB cap for safety

    public static void WriteMessage(Stream stream, Gpu3DMsgKind kind, ReadOnlySpan<byte> payload)
    {
        // Single coalesced write without FlushFileBuffers (which blocks NamedPipe callers until remote reads!)
        int total = 5 + payload.Length;
        byte[] packet = new byte[total];
        packet[0] = (byte)kind;
        BitConverter.TryWriteBytes(packet.AsSpan(1, 4), payload.Length);
        if (payload.Length > 0)
            payload.CopyTo(packet.AsSpan(5));
        stream.Write(packet, 0, total);
    }

    public static void WriteStruct<T>(Stream stream, Gpu3DMsgKind kind, in T value) where T : unmanaged
    {
        int size = Marshal.SizeOf<T>();
        byte[] buf = new byte[size];
        MemoryMarshal.Write(buf, in value);
        WriteMessage(stream, kind, buf);
    }

    public static bool TryReadMessage(Stream stream, out Gpu3DMsgKind kind, out byte[] payload)
    {
        kind = 0;
        payload = Array.Empty<byte>();
        Span<byte> header = stackalloc byte[5];
        if (!ReadExact(stream, header)) return false;

        kind = (Gpu3DMsgKind)header[0];
        int len = BitConverter.ToInt32(header[1..]);
        if (len < 0 || len > MaxPayloadBytes) return false;
        if (len == 0) return true;

        payload = new byte[len];
        return ReadExact(stream, payload);
    }

    public static bool ReadExact(Stream stream, Span<byte> dest)
    {
        int total = 0;
        while (total < dest.Length)
        {
            int n = stream.Read(dest[total..]);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    public static byte[] EncodeRecipePayload(string recipeJson, int faceAtlasSize)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(recipeJson);
        var buf = new byte[4 + jsonBytes.Length];
        BitConverter.TryWriteBytes(buf.AsSpan(0, 4), faceAtlasSize);
        Buffer.BlockCopy(jsonBytes, 0, buf, 4, jsonBytes.Length);
        return buf;
    }

    public static (string RecipeJson, int FaceAtlasSize) DecodeRecipePayload(byte[] payload)
    {
        int atlas = payload.Length >= 4 ? BitConverter.ToInt32(payload, 0) : 512;
        string json = payload.Length > 4 ? Encoding.UTF8.GetString(payload, 4, payload.Length - 4) : "{}";
        return (json, Math.Clamp(atlas, 256, 1024));
    }

    public static byte[] EncodeReadyPayload(bool isWarp, int totalTriangles)
    {
        var buf = new byte[8];
        BitConverter.TryWriteBytes(buf.AsSpan(0, 4), isWarp ? 1 : 0);
        BitConverter.TryWriteBytes(buf.AsSpan(4, 4), totalTriangles);
        return buf;
    }

    public static byte[] EncodeSnapshotResult(int reqId, int width, int height, byte[] bgraPremul)
    {
        var buf = new byte[12 + bgraPremul.Length];
        BitConverter.TryWriteBytes(buf.AsSpan(0, 4), reqId);
        BitConverter.TryWriteBytes(buf.AsSpan(4, 4), width);
        BitConverter.TryWriteBytes(buf.AsSpan(8, 4), height);
        Buffer.BlockCopy(bgraPremul, 0, buf, 12, bgraPremul.Length);
        return buf;
    }
}
