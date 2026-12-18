using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal enum StreamHostMsgKind : byte
{
    Start = 1,
    Stop = 2,
    RequestKeyFrame = 3,
    Quit = 4,
    InjectMouse = 5,
    InjectKey = 6,
    InjectText = 7,

    Ready = 100,
    StartAck = 101,
    VideoFrame = 102,
    Stats = 103,
    Log = 104
}

internal sealed record StreamHostStartAck(bool Success, string Message);

internal sealed record StreamHostMouseCmd(string Action, double NormX, double NormY, string Button, int WheelDelta);

internal sealed record StreamHostKeyCmd(ushort Vk, bool Ctrl, bool Alt, bool Shift, bool Win);

internal static class StreamHostIpc
{
    public const int MaxPayloadBytes = 16 * 1024 * 1024;

    public static void WriteMessage(Stream stream, StreamHostMsgKind kind, ReadOnlySpan<byte> payload)
    {
        int total = 5 + payload.Length;
        byte[] packet = new byte[total];
        packet[0] = (byte)kind;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(1, 4), payload.Length);
        if (payload.Length > 0)
            payload.CopyTo(packet.AsSpan(5));
        stream.Write(packet, 0, total);
    }

    public static void WriteJson<T>(Stream stream, StreamHostMsgKind kind, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonRead.Compact);
        WriteMessage(stream, kind, bytes);
    }

    public static bool TryReadMessage(Stream stream, out StreamHostMsgKind kind, out byte[] payload)
    {
        kind = 0;
        payload = Array.Empty<byte>();
        Span<byte> header = stackalloc byte[5];
        if (!ReadExact(stream, header)) return false;

        kind = (StreamHostMsgKind)header[0];
        int len = BinaryPrimitives.ReadInt32LittleEndian(header[1..]);
        if (len < 0 || len > MaxPayloadBytes) return false;
        if (len == 0) return true;

        payload = new byte[len];
        return ReadExact(stream, payload);
    }

    private static bool ReadExact(Stream stream, Span<byte> dest)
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
}

/// <summary>
/// Isolated screen streaming subprocess entry point (<c>FtcSwitcher.exe --stream-host</c>).
/// Hosts <see cref="MobileScreenStreamService"/> (DXGI / WGC / Media Foundation MFT) completely outside
/// the main tray process so the main process never loads <c>d3d11.dll</c> / <c>dxgi.dll</c> / <c>mfplat.dll</c>.
/// Communicates with <see cref="StreamHostClientBridge"/> over a length-prefixed NamedPipe.
/// </summary>
internal static class StreamHostProcess
{
    public static int Run(string[] args)
    {
        string pipeName = string.Empty;
        int parentPid = 0;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            if (string.Equals(a, "--pipe", StringComparison.OrdinalIgnoreCase))
                pipeName = Next() ?? string.Empty;
            else if (string.Equals(a, "--parent-pid", StringComparison.OrdinalIgnoreCase) && int.TryParse(Next(), out var pid))
                parentPid = pid;
        }

        if (string.IsNullOrWhiteSpace(pipeName))
            return 2;

        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect(5000);
        }
        catch
        {
            return 3;
        }

        var writeLock = new object();
        int quitRequested = 0;
        using var quitEvent = new ManualResetEventSlim(false);

        void SignalQuit()
        {
            if (Interlocked.Exchange(ref quitRequested, 1) == 0)
            {
                try { quitEvent.Set(); } catch (ObjectDisposedException) { }
            }
        }

        void SafeSend(StreamHostMsgKind kind, ReadOnlySpan<byte> payload)
        {
            if (Volatile.Read(ref quitRequested) != 0) return;
            lock (writeLock)
            {
                if (Volatile.Read(ref quitRequested) != 0 || !pipe.IsConnected) return;
                try
                {
                    StreamHostIpc.WriteMessage(pipe, kind, payload);
                }
                catch
                {
                    SignalQuit();
                }
            }
        }

        void SafeSendJson<T>(StreamHostMsgKind kind, T value)
        {
            if (Volatile.Read(ref quitRequested) != 0) return;
            try
            {
                SafeSend(kind, JsonSerializer.SerializeToUtf8Bytes(value, JsonRead.Compact));
            }
            catch { }
        }

        using var service = new MobileScreenStreamService();
        service.FrameEncoded += packet => SafeSend(StreamHostMsgKind.VideoFrame, packet);
        service.StatsUpdated += stats => SafeSendJson(StreamHostMsgKind.Stats, stats);
        service.LogEmitted += line =>
        {
            if (!string.IsNullOrEmpty(line))
                SafeSend(StreamHostMsgKind.Log, Encoding.UTF8.GetBytes(line));
        };

        var readerThread = new Thread(() =>
        {
            try
            {
                while (Volatile.Read(ref quitRequested) == 0 && StreamHostIpc.TryReadMessage(pipe, out var kind, out var payload))
                {
                    switch (kind)
                    {
                        case StreamHostMsgKind.Start:
                            var opts = payload.Length > 0
                                ? (JsonSerializer.Deserialize<ScreenStreamOptions>(payload, JsonRead.Compact) ?? new ScreenStreamOptions())
                                : new ScreenStreamOptions();
                            var (ok, msg) = service.Start(opts);
                            SafeSendJson(StreamHostMsgKind.StartAck, new StreamHostStartAck(ok, msg));
                            SafeSendJson(StreamHostMsgKind.Stats, service.GetStats());
                            break;

                        case StreamHostMsgKind.Stop:
                            service.Stop();
                            break;

                        case StreamHostMsgKind.RequestKeyFrame:
                            service.RequestKeyFrame();
                            break;

                        case StreamHostMsgKind.InjectMouse when payload.Length > 0:
                            var m = JsonSerializer.Deserialize<StreamHostMouseCmd>(payload, JsonRead.Compact);
                            if (m is not null)
                                service.InjectMouse(m.Action, m.NormX, m.NormY, m.Button, m.WheelDelta);
                            break;

                        case StreamHostMsgKind.InjectKey when payload.Length > 0:
                            var k = JsonSerializer.Deserialize<StreamHostKeyCmd>(payload, JsonRead.Compact);
                            if (k is not null)
                                service.InjectKey(k.Vk, k.Ctrl, k.Alt, k.Shift, k.Win);
                            break;

                        case StreamHostMsgKind.InjectText when payload.Length > 0:
                            service.InjectUnicodeText(Encoding.UTF8.GetString(payload));
                            break;

                        case StreamHostMsgKind.Quit:
                            SignalQuit();
                            return;
                    }
                }
            }
            catch { }
            finally
            {
                SignalQuit();
            }
        })
        { IsBackground = true, Name = "StreamHostPipeReader" };

        readerThread.Start();
        SafeSend(StreamHostMsgKind.Ready, ReadOnlySpan<byte>.Empty);

        try
        {
            while (Volatile.Read(ref quitRequested) == 0)
            {
                if (quitEvent.Wait(500))
                    break;
                if (parentPid > 0 && !IsProcessAlive(parentPid))
                {
                    SignalQuit();
                    break;
                }
            }
        }
        finally
        {
            SignalQuit();
            try { service.Stop(); } catch { }
            try { pipe.Dispose(); } catch { }
            try { readerThread.Join(300); } catch { }
        }

        return 0;
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return true;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5 /*ERROR_ACCESS_DENIED*/)
        {
            // When parent is elevated and this child is de-elevated (Medium-IL), access denied implies parent still exists.
            return true;
        }
        catch
        {
            return false;
        }
    }
}
