using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FtcSwitcher;

/// <summary>
/// Shared atomic file I/O, JSON readers, and cached process snapshots used across all services.
/// Eliminates duplicate boilerplate and removes redundant disk/OS polling overhead.
/// </summary>
internal static class AtomicIo
{
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteText(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, content, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    public static void WriteBytes(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    public static void CopyFile(string src, string dst) => WriteBytes(dst, ReadBytesShared(src));

    public static byte[] ReadBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream(fs.CanSeek && fs.Length < int.MaxValue ? (int)fs.Length : 4096);
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    public static string ReadTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd().TrimStart('\uFEFF');
    }

    public static byte[] ReadNormalizedUtf8BytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(
            fs,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true);
        return Utf8NoBom.GetBytes(sr.ReadToEnd().TrimStart('\uFEFF'));
    }

    public static bool TryGetStamp(string path, out long ticks, out long length)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists)
            {
                ticks = fi.LastWriteTimeUtc.Ticks;
                length = fi.Length;
                return true;
            }
        }
        catch { }

        ticks = 0;
        length = 0;
        return false;
    }
}

internal static class JsonRead
{
    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string? Str(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }

        return null;
    }

    public static long? Long(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v))
                return v;
        }

        return null;
    }

    public static double? Double(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v))
                return v;
        }

        return null;
    }

    public static bool? Bool(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return el.GetBoolean();
        }

        return null;
    }

    public static List<string> StrList(JsonElement obj, string propName)
    {
        var list = new List<string>();
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s) && !list.Contains(s, StringComparer.OrdinalIgnoreCase))
                    list.Add(s);
            }
        }

        return list;
    }

    public static long? UnixSeconds(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (!obj.TryGetProperty(n, out var el)) continue;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var num))
                return num > 10_000_000_000L ? num / 1000L : num;
            if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString()?.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                if (long.TryParse(s, out var p)) return p > 10_000_000_000L ? p / 1000L : p;
                if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    return dto.ToUnixTimeSeconds();
            }
        }

        return null;
    }
}

internal readonly record struct CachedProcInfo(int Id, string Name, IntPtr MainWindowHandle);

internal static class ProcessSnapshotCache
{
    private const long TtlTicks = TimeSpan.TicksPerMillisecond * 750;
    private static readonly object Gate = new();
    private static CachedProcInfo[] _snapshot = [];
    private static long _capturedTicks;

    public static CachedProcInfo[] GetSnapshot(bool forceRefresh = false)
    {
        var now = Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
        if (!forceRefresh && Volatile.Read(ref _capturedTicks) is var ts && ts > 0 && (now - ts) < TtlTicks)
            return _snapshot;

        lock (Gate)
        {
            now = Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
            if (!forceRefresh && _capturedTicks > 0 && (now - _capturedTicks) < TtlTicks)
                return _snapshot;

            var procs = Process.GetProcesses();
            var list = new List<CachedProcInfo>(procs.Length);
            foreach (var p in procs)
            {
                try
                {
                    list.Add(new CachedProcInfo(p.Id, p.ProcessName, p.MainWindowHandle));
                }
                catch { }
                finally { p.Dispose(); }
            }

            _snapshot = list.ToArray();
            Volatile.Write(ref _capturedTicks, now);
            return _snapshot;
        }
    }

    public static void Invalidate() => Volatile.Write(ref _capturedTicks, 0);

    public static bool HasAnyName(params string[] names)
    {
        var snap = GetSnapshot();
        for (var i = 0; i < snap.Length; i++)
        {
            var pn = snap[i].Name;
            for (var j = 0; j < names.Length; j++)
            {
                if (pn.Equals(names[j], StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }
}
